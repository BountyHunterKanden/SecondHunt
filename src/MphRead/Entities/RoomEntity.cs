using System;
using System.Buffers;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MphRead.Formats;
using MphRead.Formats.Collision;
using MphRead.Formats.Culling;
using OpenTK.Mathematics;

namespace MphRead.Entities
{
    public class RoomEntity : EntityBase
    {
        private readonly List<CollisionInstance> _roomCollision = new List<CollisionInstance>();
        public IReadOnlyList<CollisionInstance> RoomCollision => _roomCollision;
        private readonly List<Portal> _portals = new List<Portal>();
        private readonly List<List<(Portal Portal, bool OtherSide)>> _portalSides = new List<List<(Portal, bool)>>();
        private readonly List<PortalNodeRef> _forceFields = new List<PortalNodeRef>();
        private IReadOnlyList<Node> Nodes => _models[0].Model.Nodes;
        private int _nextRoomPartId = 0;
        private int _doorPortalCount = 0;
        private RoomMetadata _meta = null!;
        private NodeData? _nodeData;
        public NodeData? NodeData => _nodeData;
        private readonly List<ModelInstance> _connectorModels = new List<ModelInstance>();
        // recomp (map maker sky): another room's sky nodes drawn behind a host room (RoomMetadata.HostSkyRoom)
        private ModelInstance? _skyInst;
        private readonly List<Node> _skyNodes = new List<Node>();
        // recomp (map maker elements): pieces of other rooms drawn in a host room (RoomMetadata.HostElements)
        private readonly List<(ModelInstance Inst, List<Node> Roots, IReadOnlyList<string> Skip, Matrix4 Transform)> _elements = new();
        private readonly float[] _emptyMatrixStack = Array.Empty<float>();

        protected override bool UseNodeTransform => false; // default -- will use transform if setting is enabled
        public int RoomId { get; private set; }
        public RoomMetadata Meta => _meta;

        private readonly Dictionary<Node, Node> _nodePairs = new Dictionary<Node, Node>();
        private readonly HashSet<Node> _excludedNodes = new HashSet<Node>();
        private readonly List<Node> _morphCameraExcludeNodes = new List<Node>();

        // 1. move some/most of the setup from the constructor to a public method
        // 2. have scenesetup.load call that method with the room entity it creates
        // 3. have the room transition function call it with this instances
        // 4. --> the things that it updates should all be skipped in processing during room transition
        public RoomEntity(Scene scene) : base(EntityType.Room, scene)
        {
            for (int i = 0; i < _roomPartMax; i++)
            {
                _partVisInfo[i] = new RoomPartVisInfo();
            }
            for (int i = 0; i < _roomFrustumItems.Length; i++) // recomp: _hostFrustumMax
            {
                _roomFrustumItems[i] = new RoomFrustumItem();
            }
        }

        public void Setup(string name, RoomMetadata meta, CollisionInstance collision, int layerMask, int roomId)
        {
            // todo: unlock the corresponding multiplayer arena when visiting a new planet
            _portals.Clear();
            _portalSides.Clear();
            _forceFields.Clear();
            _nodePairs.Clear();
            _morphCameraExcludeNodes.Clear();
            _nextRoomPartId = 0;
            _doorPortalCount = 0;
            ModelInstance inst = Read.GetRoomModelInstance(name);
            if (_models.Count == 0)
            {
                _models.Add(inst);
                _scene.LoadModel(inst.Model, isRoom: true);
                inst.SetAnimation(0);
            }
            else
            {
                // todo?: unload collision, etc.
                _unloadModel = _models[0].Model;
                if (_unloadModel == inst.Model)
                {
                    _unloadModel = null;
                }
                _models[0] = inst;
            }
            inst.Model.FilterNodes(layerMask);
            if (meta.Name == "UNIT2_C6") // Tetra Vista
            {
                // manually disable a decal that isn't rendered in-game because it's not on a surface
                Nodes[46].Enabled = false;
            }
            else if (meta.Name == "UNIT1_RM4" || meta.Name == "MP3 PROVING GROUND") // Combat Hall
            {
                // depending on active partial rooms, either of these may be drawn,
                // but we have a rendering issue when both are, while the game looks the same either way
                _nodePairs.Add(Nodes[16], Nodes[26]); // after drawing skyLayer0, don't draw skyLayer3
                _nodePairs.Add(Nodes[25], Nodes[17]); // ...and vice versa
                _nodePairs.Add(Nodes[17], Nodes[25]); // after drawing skyLayer01, don't draw skyLayer04
                _nodePairs.Add(Nodes[26], Nodes[16]); // ...and vice versa
            }
            else if (meta.Name == "UNIT3_C2") // Cortex CPU
            {
                // hide a wall that mysteriously isn't visible when it renders in front of the morph camera
                _morphCameraExcludeNodes.Add(Nodes[16]);
            }
            _meta = meta;
            SetUpHostSky(meta);
            SetUpHostElements(meta);
            Model model = inst.Model;
            // portals are already filtered by layer mask
            _portals.AddRange(collision.Info.Portals);
            if (_portals.Count > 0)
            {
                IEnumerable<string> parts = _portals.Select(p => p.NodeName1).Concat(_portals.Select(p => p.NodeName2)).Distinct();
                for (int i = 0; i < inst.Model.Nodes.Count; i++)
                {
                    Node node = inst.Model.Nodes[i];
                    if (parts.Contains(node.Name))
                    {
                        node.RoomPartId = _nextRoomPartId++;
                        _portalSides.Add(new List<(Portal, bool)>());
                    }
                }
                for (int i = 0; i < _portals.Count; i++)
                {
                    Portal portal = _portals[i];
                    for (int j = 0; j < model.Nodes.Count; j++)
                    {
                        Node node = model.Nodes[j];
                        if (node.Name == portal.NodeName1)
                        {
                            Debug.Assert(node.RoomPartId >= 0);
                            Debug.Assert(node.ChildIndex != -1);
                            portal.NodeRef1 = new NodeRef(node.RoomPartId, node.ChildIndex, modelIndex: 0);
                            _portalSides[node.RoomPartId].Add((portal, false));
                        }
                        if (node.Name == portal.NodeName2)
                        {
                            Debug.Assert(node.RoomPartId >= 0);
                            Debug.Assert(node.ChildIndex != -1);
                            portal.NodeRef2 = new NodeRef(node.RoomPartId, node.ChildIndex, modelIndex: 0);
                            _portalSides[node.RoomPartId].Add((portal, true));
                        }
                    }
                }
                int pmagCount = 0;
                for (int i = 0; i < _portals.Count; i++)
                {
                    Portal portal = _portals[i];
                    if (!portal.Name.StartsWith("pmag"))
                    {
                        continue;
                    }
                    pmagCount++;
                    for (int j = 0; j < model.Nodes.Count; j++)
                    {
                        if (model.Nodes[j].Name == $"geo{portal.Name[1..]}")
                        {
                            _forceFields.Add(new PortalNodeRef(portal, j));
                            break;
                        }
                    }
                }
                // biodefense chamber 04 and 07 don't have the red portal geometry nodes
                Debug.Assert(_forceFields.Count == pmagCount
                    || model.Name == "biodefense chamber 04" || model.Name == "biodefense chamber 07");
            }
            else if (meta.RoomNodeName != null
                && model.Nodes.TryFind(n => n.Name == meta.RoomNodeName && n.ChildIndex != -1, out Node? roomNode))
            {
                roomNode.RoomPartId = _nextRoomPartId;
                _nextRoomPartId++;
            }
            else
            {
                foreach (Node node in model.Nodes)
                {
                    if (node.Name.StartsWith("rm"))
                    {
                        node.RoomPartId = _nextRoomPartId;
                        _nextRoomPartId++;
                        break;
                    }
                }
            }
            Debug.Assert(model.Nodes.Any(n => n.RoomPartId >= 0));
            collision.Translation = Vector3.Zero;
            if (_roomCollision.Count == 0)
            {
                _roomCollision.Add(collision);
            }
            else
            {
                _roomCollision[0] = collision;
            }
            RoomId = roomId;
            _scene.RoomId = roomId;
        }

        public void SetNodeData(NodeData? nodeData)
        {
            _nodeData = nodeData;
            if (nodeData != null && _models.Count < 2)
            {
                // using cached instance messes with placeholders since the room entity doesn't update its instances normally
                _models.Add(Read.GetModelInstance("pick_wpn_missile", noCache: true));
            }
        }

        public Portal? GetPortalByName(string name)
        {
            for (int i = 0; i < _portals.Count; i++)
            {
                Portal portal = _portals[i];
                if (portal.Name == name)
                {
                    return portal;
                }
            }
            return null;
        }

        private NodeRef AddDoorPortal(DoorEntity door)
        {
            // workaround for unintended modes
            if (!GameState.SinglePlayer)
            {
                return NodeRef.None;
            }
            _doorPortalCount++;
            string roomNodeName = "";
            int roomPartId = -1;
            int roomNodeIndex = -1;
            IReadOnlyList<Node> roomNodes = _models[0].Model.Nodes;
            for (int i = 0; i < roomNodes.Count; i++)
            {
                Node node = roomNodes[i];
                if (node.ChildIndex == door.NodeRef.NodeIndex && node.RoomPartId == door.NodeRef.PartIndex)
                {
                    roomNodeName = node.Name;
                    roomPartId = node.RoomPartId;
                    roomNodeIndex = node.ChildIndex;
                }
            }
            if (roomPartId == -1)
            {
                throw new ProgramException("Connector did not match room part node.");
            }
            RoomMetadata? meta = Metadata.GetRoomById((int)door.Data.ConnectorId);
            Debug.Assert(meta != null);
            ModelInstance conInst = Read.GetRoomModelInstance(meta.Name); // cached
            IReadOnlyList<Node> conNodes = conInst.Model.Nodes;
            for (int i = 0; i < conNodes.Count; i++)
            {
                Node node = conNodes[i];
                if (node.Name.StartsWith("rm"))
                {
                    node.RoomPartId = _nextRoomPartId++;
                    var sides = new List<(Portal, bool)>();
                    Portal portal = door.SetUpPort(roomNodeName, node.Name);
                    portal.NodeRef1 = new NodeRef(roomPartId, roomNodeIndex, modelIndex: 0);
                    portal.NodeRef2 = new NodeRef(node.RoomPartId, node.ChildIndex, modelIndex: _doorPortalCount);
                    if (_portalSides.Count == 0)
                    {
                        Debug.Assert(roomPartId == 0);
                        _portalSides.Add(new List<(Portal, bool)>());
                    }
                    _portalSides[roomPartId].Add((portal, false));
                    sides.Add((portal, true));
                    _portalSides.Add(sides);
                    _portals.Add(portal);
                    return portal.NodeRef2;
                }
            }
            return NodeRef.None;
        }

        private static readonly IReadOnlyList<Vector3> _connectorSizes = new Vector3[27]
        {
            new Vector3(10, 0, 0),
            new Vector3(10, 0, 0),
            new Vector3(0, 0, 10),
            new Vector3(0, 0, 10),
            new Vector3(10, 0, 0),
            new Vector3(10, 0, 0),
            new Vector3(0, 0, 10),
            new Vector3(0, 0, 10),
            new Vector3(Fixed.ToFloat(0xA60F), 0, 0),
            new Vector3(Fixed.ToFloat(0xA60F), 0, 0),
            new Vector3(0, 0, Fixed.ToFloat(0xA60F)),
            new Vector3(0, 0, Fixed.ToFloat(0xA60F)),
            new Vector3(10, 0, 0),
            new Vector3(10, 0, 0),
            new Vector3(0, 0, 10),
            new Vector3(0, 0, 10),
            new Vector3(10, 0, 0),
            new Vector3(10, 0, 0),
            new Vector3(0, 0, 10),
            new Vector3(0, 0, 10),
            new Vector3(0, Fixed.ToFloat(0x24B9), Fixed.ToFloat(0x16A77)),
            new Vector3(0, Fixed.ToFloat(-7659), Fixed.ToFloat(0x16A76)),
            new Vector3(10, 0, 0),
            new Vector3(10, 0, 0),
            new Vector3(0, 0, 20),
            new Vector3(0, 0, 10),
            new Vector3(0, 0, 10)
        };

        public void AddConnector(DoorEntity door)
        {
            int connectorId = (int)door.Data.ConnectorId;
            Debug.Assert(connectorId >= 0 && connectorId < _connectorSizes.Count);
            Vector3 size = _connectorSizes[connectorId];
            Vector3 doorFacing = door.FacingVector;
            if (doorFacing.X > Fixed.ToFloat(2896) || doorFacing.Z > Fixed.ToFloat(2896))
            {
                size *= -1;
            }
            RoomMetadata? meta = Metadata.GetRoomById(connectorId);
            Debug.Assert(meta != null);
            ModelInstance conInst = Read.GetRoomModelInstance(meta.Name);
            _scene.LoadModel(conInst.Model);
            _connectorModels.Add(conInst);
            CollisionInstance collision = Collision.GetCollision(meta, roomLayerMask: -1);
            collision.Translation = door.Position + size / 2;
            _roomCollision.Add(collision);
            conInst.Active = false;
            collision.Active = false;
            if (!GameState.InRoomTransition)
            {
                // hack -- keep track of which connectors belong to the current room
                conInst.NodeAnimIgnoreRoot = true;
            }
            door.ConnectorModel = conInst;
            door.ConnectorCollision = collision;
            // todo?: update visited connectors
            var header = new EntityDataHeader((ushort)EntityType.Door, entityId: -1,
                door.Position + size, door.UpVector, -doorFacing);
            var data = new DoorEntityData(header, nodeName: null, door.Data.PaletteId, door.Data.DoorType,
                connectorId: 255, targetLayerId: 0, locked: 0, outConnectorId: 255,
                outLoaderId: door.Data.OutLoaderId, entityFilename: null, roomName: null);
            IReadOnlyList<Node> nodes = conInst.Model.Nodes;
            string nodeName = "rmMain";
            for (int i = 0; i < nodes.Count; i++)
            {
                Node node = nodes[i];
                if (node.Name.StartsWith("rm"))
                {
                    nodeName = node.Name;
                    break;
                }
            }
            int layerId = door.Data.TargetLayerId == 255 ? -1 : door.Data.TargetLayerId;
            var newDoor = new DoorEntity(data, nodeName, _scene, door.TargetRoomId, layerId);
            _scene.AddEntity(newDoor);
            newDoor.ConnectorInactive = true;
            door.LoaderDoor = newDoor;
            newDoor.ConnectorDoor = door;
            if (!GameState.InRoomTransition)
            {
                newDoor.NodeRef = AddDoorPortal(door);
            }
        }

        public void ActivateConnector(DoorEntity door)
        {
            Debug.Assert(door.ConnectorModel != null);
            Debug.Assert(door.ConnectorCollision != null);
            for (int i = 0; i < _connectorModels.Count; i++)
            {
                ModelInstance conInst = _connectorModels[i];
                CollisionInstance conCol = _roomCollision[i + 1];
                conInst.Active = false;
                conCol.Active = false;
            }
            door.ConnectorModel.Active = true;
            door.ConnectorCollision.Active = true;
            Debug.Assert(door.LoaderDoor != null);
            foreach (DoorEntity other in _scene.GetDoorEntities())
            {
                if (other.LoaderDoor != null)
                {
                    other.LoaderDoor.ConnectorInactive = true;
                }
            }
            door.LoaderDoor.ConnectorInactive = false;
        }

        public void UpdateTransition()
        {
            if (GameState.TransitionState == TransitionState.Start)
            {
                StartTransition(fromDoor: true);
            }
            else if (GameState.TransitionState == TransitionState.Process)
            {
                _scene.InitLoadedEntity(count: 1); // todo: revisit this count?
            }
            else if (GameState.TransitionState == TransitionState.End)
            {
                EndTransition();
            }
        }

        private static readonly ImmutableArray<bool> _keepEntities =
        [
            false, false, false, false, false, false, false, false, false, false, false, false, false,
            false, false, false, false, false, false, false, false, true, true, false, true, true, true
        ];

        public DoorEntity? LoaderDoor { get; set; }
        public int LoadEntityId { get; set; } = -1;

        public void LoadRoom(bool resume)
        {
            PlayerEntity? player = PlayerEntity.Main;
            player.StopAllSfx();
            Hunter hunter = player.Hunter;
            int recolor = player.Recolor;
            if (GameState.TransitionRoomId == -1)
            {
                GameState.TransitionRoomId = _scene.RoomId;
            }
            _scene.ResetFrameCount();
            Rng.SetRng2(0);
            StartTransition(fromDoor: false, resume);
            _scene.ClearEffects();
            if (!resume)
            {
                PlayerEntity.Reset();
                PlayerEntity.Construct(_scene);
                player = PlayerEntity.Create(hunter, recolor);
                Debug.Assert(player != null);
                // todo: revisit flags
                player.LoadFlags |= LoadFlags.SlotActive;
                player.LoadFlags |= LoadFlags.Active;
                player.LoadFlags |= LoadFlags.Initial;
                PlayerEntity.PlayerCount++;
            }
            ProcessTransition(CancellationToken.None);
            EndTransition();
            Music.TryPlayRoomMusic(_scene.RoomId, GameState.SinglePlayer && (((int)GameState.StorySave.BossFlags >> (2 * _scene.AreaId)) & 3) != 0 ? 1 : 0);
            if (!resume)
            {
                _scene.InsertEntity(player);
            }
            player.ReloadInit = resume;
            player.Initialize();
            if (!resume)
            {
                _scene.InitEntity(player);
                _scene.InitEntity(player.Halfturret);
            }
        }

        private void StartTransition(bool fromDoor, bool resume = false)
        {
            Debug.Assert(GameState.TransitionRoomId != -1);
            GameState.TransitionState = TransitionState.Process;
            Music.UpdateEncounterMusic(-1);
            foreach (EntityBase entity in _scene.Entities)
            {
                if (entity.Type == EntityType.Room || entity.Type == EntityType.Model
                    || entity.Type == EntityType.Player && resume)
                {
                    continue;
                }
                if (LoaderDoor != null && entity.Type == EntityType.Door)
                {
                    var door = (DoorEntity)entity;
                    if (door == LoaderDoor || door.LoaderDoor == LoaderDoor)
                    {
                        _scene.RemoveEntityFromMap(door);
                    }
                    else
                    {
                        _scene.RemoveEntity(door);
                        door.Destroy();
                    }
                }
                else if (LoaderDoor != null && _keepEntities[(int)entity.Type])
                {
                    // todo: MP1P
                    if (entity.Type == EntityType.Player && entity != PlayerEntity.Main
                        || entity.Type == EntityType.Halfturret && entity != PlayerEntity.Main.Halfturret)
                    {
                        _scene.RemoveEntity(entity);
                        entity.Destroy();
                    }
                    else if (entity.Type == EntityType.BeamProjectile)
                    {
                        var beam = (BeamProjectileEntity)entity;
                        if (beam.Owner != PlayerEntity.Main)
                        {
                            _scene.RemoveEntity(beam);
                            beam.Destroy();
                        }
                    }
                }
                else
                {
                    _scene.RemoveEntity(entity);
                    entity.Destroy();
                }
            }
            _scene.ClearNonPersistentEffects();
            CamSeqEntity.Current = null;
            CameraSequence.Current = null;
            _scene.ClearMessageQueue();
            // todo?: unload more stuff
            if (GameState.EscapeTimer != -1 && GameState.EscapeState != EscapeState.Escape)
            {
                GameState.ResetEscapeState(updateSounds: false);
            }
            for (int i = 0; i < PlayerEntity.Players.Count; i++)
            {
                PlayerEntity player = PlayerEntity.Players[i];
                player.ResetReferences();
            }
            _scene.AreaId = Metadata.GetAreaInfo(GameState.TransitionRoomId);
            if (fromDoor)
            {
                Task.Run(() =>
                {
                    try
                    {
                        ProcessTransition(_cts.Token);
                    }
                    catch (Exception ex)
                    {
                        // recomp: an exception here used to vanish with the task, leaving the transition (and the
                        // shot door) waiting forever. Hosts read this to report it.
                        TransitionFailure = ex;
                        Console.Error.WriteLine($"room load failed: {ex}");
                    }
                }, _cts.Token);
            }
        }

        // recomp: the last exception a door's background room load threw (null = none)
        public static Exception? TransitionFailure { get; set; }

        // recomp: hosts can time EndTransition, the frame a room swaps in (its model's textures decoded, the doors and
        // entities handed over, a forced compacting GC), and skip that GC, which blocks the host's frame (Android: part
        // of a 100-190 ms room-arrival hitch). null / true = MphRead's own behavior.
        public static Action<string>? HostTransitionTrace { get; set; }
        public static bool HostTransitionGc { get; set; } = true;
        // recomp: a door's room load on its worker: the host's own work for the incoming room started beside it, and waited
        // for (on the worker, cancellable) before the room swaps in, so the swap's frame finds it done and the time goes to
        // the shut door's load as vanilla's own does (HOLIDAY MODE's snow: Core Holiday/HolidaySnow.cs PrepareCrossing and
        // WaitCrossing). null = nothing.
        public static Action<RoomMetadata>? HostTransitionLoadStart { get; set; }
        public static Action<CancellationToken>? HostTransitionLoadWait { get; set; }
        // recomp: a host's own model in room space drawn with the room, after it (HOLIDAY MODE's snow on the ground,
        // MphRecomp.Core Holiday/HolidayGround.cs); draw only, never in the room's collision. null = nothing extra.
        public static Func<RoomEntity, ModelInstance?>? HostOverlay { get; set; }
        // recomp: the same for something that moves (the snow on Monitor Station's sinking platform): its model and the
        // move from where it was built to where it is now (world units, after the model's scale)
        public static Func<RoomEntity, (ModelInstance Overlay, Matrix4 Move)?>? HostMovingOverlay { get; set; }
        // recomp: several of those (the snow on Celestial Gateway's two lifts beside Samus's ship). null = none
        public static Func<RoomEntity, IReadOnlyList<(ModelInstance Overlay, Matrix4 Move)>?>? HostMovingOverlays { get; set; }

        private readonly CancellationTokenSource _cts = new CancellationTokenSource();

        public void CancelTransition()
        {
            _cts.Cancel();
        }

        private void ProcessTransition(CancellationToken token)
        {
            Debug.Assert(GameState.TransitionRoomId != -1);
            RoomMetadata? roomMeta = Metadata.GetRoomById(GameState.TransitionRoomId);
            Debug.Assert(roomMeta != null);
            if (LoaderDoor != null)
            {
                HostTransitionLoadStart?.Invoke(roomMeta); // recomp: the host's own work for the room, begun beside its load
            }
            int entityLayer = -1;
            if (LoaderDoor != null)
            {
                // after the game creates a connector door, it overwrites the pointer to its init data struct
                // so that it points to the original door's. when door.data.targetLayerId is accessed here, it points
                // to the original door's value. we use a separate field instead, and so do not access the struct.
                entityLayer = LoaderDoor.TargetLayerId;
            }
            else
            {
                Rng.SetRng2(Rng.Rng2StartValue);
            }
            (_, IReadOnlyList<EntityBase> entities) = SceneSetup.SetUpRoom(GameState.Mode, playerCount: 0,
                BossFlags.Unspecified, nodeLayerMask: 0, entityLayer, roomMeta, room: this, _scene, isRoomTransition: true);
            if (token.IsCancellationRequested)
            {
                return;
            }
            SceneSetup.InitHunterSpawns(_scene, entities, initialize: true); // see: "probably revisit this"
            if (token.IsCancellationRequested)
            {
                return;
            }
            if (Scene.HostPredecodeTextures && LoaderDoor != null)
            {
                // recomp: the room's and the incoming entities' textures, decoded here instead of on the GL thread
                _scene.PredecodeTextures(_models[0].Model);
                for (int i = 0; i < entities.Count && !token.IsCancellationRequested; i++)
                {
                    foreach (ModelInstance model in entities[i].GetModels())
                    {
                        _scene.PredecodeTextures(model.Model);
                    }
                }
                if (token.IsCancellationRequested)
                {
                    return;
                }
            }
            AiPersonality.LoadAll(GameState.Mode);
            if (token.IsCancellationRequested)
            {
                return;
            }
            SetNodeData(SceneSetup.LoadNodeData(roomMeta.NodePath, roomMeta.Id, GameState.Mode, entities));
            PlayerEntity.PlayerAiData.InitializeGlobals();
            if (token.IsCancellationRequested)
            {
                return;
            }
            for (int i = 0; i < entities.Count; i++)
            {
                EntityBase entity = entities[i];
                entity.Initialized = false;
                _scene.InsertEntity(entity);
                _scene.LoadedEntities.Enqueue(entity);
                if (token.IsCancellationRequested)
                {
                    return;
                }
            }
            if (LoaderDoor == null)
            {
                _scene.InitLoadedEntity(count: -1);
            }
            else
            {
                while (!_scene.LoadedEntities.IsEmpty)
                {
                    Thread.Sleep(10);
                    if (token.IsCancellationRequested)
                    {
                        return;
                    }
                }
            }
            foreach (DoorEntity door in _scene.GetDoorEntities())
            {
                if (door.Data.ConnectorId == 255 || door.Portal != null)
                {
                    continue;
                }
                Debug.Assert(door.LoaderDoor != null);
                door.LoaderDoor.NodeRef = AddDoorPortal(door);
                if (token.IsCancellationRequested)
                {
                    return;
                }
            }
            if (LoaderDoor != null && HostTransitionLoadWait != null)
            {
                HostTransitionLoadWait(token); // recomp: that work done before the room swaps in (the door stays shut meanwhile)
                if (token.IsCancellationRequested)
                {
                    return;
                }
            }
            GameState.TransitionState = TransitionState.End;
        }

        private Model? _unloadModel = null;

        private static double Ms(long from, long to) => (to - from) * 1000.0 / Stopwatch.Frequency;

        private void EndTransition()
        {
            RoomMetadata? roomMeta = Metadata.GetRoomById(GameState.TransitionRoomId);
            Debug.Assert(roomMeta != null);
            long traceStart = Stopwatch.GetTimestamp();
            ModelInstance inst = _models[0];
            _scene.LoadModel(inst.Model, isRoom: true);
            long traceModel = Stopwatch.GetTimestamp();
            inst.SetAnimation(0);
            _scene.SetRoomValues(roomMeta);
            for (int i = 0; i < _connectorModels.Count; i++)
            {
                ModelInstance conInst = _connectorModels[i];
                CollisionInstance conCol = _roomCollision[i + 1];
                if (conInst.NodeAnimIgnoreRoot)
                {
                    _connectorModels.RemoveAt(i);
                    _roomCollision.RemoveAt(i + 1);
                    i--;
                }
                else
                {
                    conInst.NodeAnimIgnoreRoot = true;
                }
            }
            if (_roomCollision.Count > 0)
            {
                _roomCollision[0].Active = true;
            }
            Vector3 offset = Vector3.Zero;
            DoorEntity? prevConnector = null;
            DoorEntity? newLoader = null;
            NodeRef nodeRef = NodeRef.None;
            foreach (EntityBase entity in _scene.Entities)
            {
                entity.Initialized = true;
                if (LoaderDoor != null && entity.Type == EntityType.Door)
                {
                    var door = (DoorEntity)entity;
                    if (door == LoaderDoor || door.LoaderDoor == LoaderDoor)
                    {
                        if (door.LoaderDoor == LoaderDoor)
                        {
                            prevConnector = door;
                        }
                        _scene.RemoveEntity(door);
                        door.Destroy();
                    }
                    else if (door.Data.OutConnectorId == LoaderDoor.Data.OutLoaderId)
                    {
                        // new connector replacing the loader
                        Debug.Assert(door.Portal != null);
                        door.Flags |= DoorFlags.ShotOpen;
                        door.Flags &= ~DoorFlags.Locked;
                        door.SetAnimationFrame(LoaderDoor.GetAnimationFrame());
                        ActivateConnector(door);
                        offset = door.Position - LoaderDoor.Position;
                        nodeRef = door.Portal.NodeRef2;
                        Debug.Assert(door.LoaderDoor != null);
                        newLoader = door.LoaderDoor;
                        prevConnector ??= LoaderDoor.ConnectorDoor;
                        Debug.Assert(prevConnector != null);
                        // new loader replacing the connector
                        newLoader.SetAnimationFrame(prevConnector.GetAnimationFrame());
                        if (prevConnector.Flags.TestFlag(DoorFlags.ShotOpen) &&
                            !newLoader.Flags.TestFlag(DoorFlags.Locked))
                        {
                            newLoader.Flags |= DoorFlags.ShotOpen;
                        }
                    }
                }
            }
            if (LoaderDoor != null)
            {
                Debug.Assert(nodeRef != NodeRef.None);
                foreach (EntityBase entity in _scene.Entities)
                {
                    if (entity.Type == EntityType.Player)
                    {
                        var player = (PlayerEntity)entity;
                        player.Reposition(offset, nodeRef);
                    }
                    else if (entity.Type == EntityType.Bomb)
                    {
                        var bomb = (BombEntity)entity;
                        bomb.Reposition(offset);
                    }
                    else if (entity.Type == EntityType.BeamEffect)
                    {
                        var beamEffect = (BeamEffectEntity)entity;
                        beamEffect.Reposition(offset);
                    }
                }
            }
            for (int i = 0; i < PlayerEntity.Players.Count; i++)
            {
                PlayerEntity player = PlayerEntity.Players[i];
                if (player.IsBot)
                {
                    player.AiData.InitializeAtLoad();
                }
            }
            if (newLoader?.ConnectorDoor != null)
            {
                DoorEntity targetDoor = newLoader.ConnectorDoor;
                foreach (EnemySpawnEntity spawner in _scene.GetEnemySpawnEntities())
                {
                    if (spawner.Data.EnemyType != EnemyType.Cretaphid && spawner.Data.EnemyType != EnemyType.Slench)
                    {
                        continue;
                    }
                    if (GameState.StorySave.GetRoomState(_scene.RoomId, spawner.Id) != 0)
                    {
                        Movie movieId;
                        if (spawner.Data.EnemyType == EnemyType.Cretaphid)
                        {
                            movieId = spawner.Data.Fields.S05.EnemySubtype switch
                            {
                                3 => Movie.CretaphidArcterra2Intro,
                                2 => Movie.CretaphidAlinso2Intro,
                                1 => Movie.CretaphidVDO1Intro,
                                _ => Movie.CretaphidCA1Intro // 0
                            };
                        }
                        else // if (spawner.Data.EnemyType == EnemyType.Slench)
                        {
                            movieId = _scene.RoomId switch
                            {
                                76 => Movie.SlenchVDO2Intro,
                                64 => Movie.SlenchCA2Intro,
                                82 => Movie.SlenchArcterra1Intro,
                                _ => Movie.SlenchAlinos1Intro // 35
                            };
                        }
                        Vector3 newPosition = (targetDoor.Position + targetDoor.FacingVector * 0.75f)
                            .AddY(Fixed.ToFloat(-PlayerEntity.Main.Values.MinPickupHeight));
                        // todo?: faster loading makes this transition kind of abrupt
                        _scene.StartMovie(movieId, FadeType.FadeOutInBlack, 0, FadeType.FadeOutInBlack, 5 / 30f, newPosition, targetDoor.FacingVector);
                    }
                    break;
                }
            }
            if (GameState.GetAreaState(_scene.AreaId) == AreaState.Clear && PlayerEntity.PlayerCount > 1)
            {
                foreach (DoorEntity entity in _scene.GetDoorEntities())
                {
                    if (entity.Type != EntityType.Door)
                    {
                        continue;
                    }
                    DoorEntity door = entity;
                    if (door.Id != -1 && door.Data.ConnectorId != 255)
                    {
                        if (door.LoaderDoor != null && door.LoaderDoor == newLoader)
                        {
                            door = door.LoaderDoor;
                        }
                        door.Lock(updateState: false);
                        door.Flags |= DoorFlags.ShowLock;
                    }
                }
            }
            GameState.StorySave.SetVisitedRoom(RoomId);
            if (_unloadModel != null)
            {
                _scene.UnloadModel(_unloadModel);
            }
            _unloadModel = null;
            LoaderDoor = null;
            _scene.ClearPredecodedTextures();
            long traceHandOver = Stopwatch.GetTimestamp();
            if (HostTransitionGc)
            {
                GC.Collect(generation: 2, GCCollectionMode.Forced, blocking: false, compacting: true);
            }
            if (HostTransitionTrace != null)
            {
                HostTransitionTrace($"room {_scene.RoomId} swapped in: room model {Ms(traceStart, traceModel):0} ms "
                    + $"({inst.Model.Name}), doors + entities {Ms(traceModel, traceHandOver):0} ms, "
                    + (HostTransitionGc ? $"forced GC {Stopwatch.GetElapsedTime(traceHandOver).TotalMilliseconds:0} ms" : "no forced GC"));
            }
            GameState.TransitionState = TransitionState.None;
            if (GameEvents.Any) GameEvents.Raise("room_enter", roomMeta.Name, roomMeta.Id); // recomp: mod event (GameEvents.cs)
            GameState.TransitionRoomId = -1;
        }

        protected override void GetCollisionDrawInfo()
        {
            for (int i = 0; i < _roomCollision.Count; i++)
            {
                CollisionInstance inst = _roomCollision[i];
                CollisionInfo info = inst.Info;
                info.GetDrawInfo(info.Points, inst.Translation, Type, _scene);
            }
        }

        private const int _roomPartMax = 32;

        private readonly bool[] _activeRoomParts = new bool[_roomPartMax];
        private readonly bool[] _audibleRoomParts = new bool[_roomPartMax];

        private int _visNodeRefRecursionDepth = 0;
        private int _audNodeRefRecursionDepth = 0;

        private RoomPartVisInfo? _partVisInfoHead = null;
        private readonly RoomPartVisInfo[] _partVisInfo = new RoomPartVisInfo[_roomPartMax];

        private RoomPartVisInfo GetPartVisInfo(NodeRef nodeRef)
        {
            RoomPartVisInfo visInfo = _partVisInfo[nodeRef.PartIndex];
            if (!_activeRoomParts[nodeRef.PartIndex])
            {
                visInfo.NodeRef = nodeRef;
                visInfo.ViewMinX = 1;
                visInfo.ViewMaxX = 0;
                visInfo.ViewMinY = 1;
                visInfo.ViewMaxY = 0;
                visInfo.Next = _partVisInfoHead;
                _partVisInfoHead = visInfo;
            }
            return visInfo;
        }

        private int _roomFrustumIndex = 0;
        private readonly RoomFrustumItem[] _roomFrustumItems = new RoomFrustumItem[_hostFrustumMax];
        private readonly RoomFrustumItem?[] _roomFrustumLinks = new RoomFrustumItem[_roomPartMax];

        // recomp: the draw-only walks (_hostDrawWalk) get a bigger frustum pool and never take one doorway twice in a chain
        // (a line of sight crosses a doorway's plane once, so such a chain sees nothing). A map maker map's auto doorways
        // all open off its big outside part and the walk re-enters the camera's part from every part it reaches: the widened
        // draw walk filled the vanilla pool of 32 on the doorways listed first and skipped the rest, so a room in plain view
        // went undrawn as the aim turned (owner 2026-11-28, a Quake map's house). The step's walk, which the game's logic
        // reads, keeps the vanilla pool and rules (replays and online unchanged)
        private const int _hostFrustumMax = 256;
        private bool _hostDrawWalk;
        private bool[] _hostPortalOnChain = Array.Empty<bool>();

        private void BeginHostDrawWalk()
        {
            if (_hostPortalOnChain.Length != _portals.Count) _hostPortalOnChain = new bool[_portals.Count];
            else Array.Clear(_hostPortalOnChain);
            _hostDrawWalk = true;
        }

        private RoomFrustumItem GetRoomFrustumItem()
        {
            Debug.Assert(_roomFrustumIndex != (_hostDrawWalk ? _hostFrustumMax : _roomPartMax));
            return _roomFrustumItems[_roomFrustumIndex];
        }

        // recomp: Scene.HostDrawCullWiden's frustum and projection while the draw list's visibility is found
        private FrustumInfo? _hostCullFrustum;
        private Matrix4 _hostCullPerspective;
        private readonly bool[] _hostDrawParts = new bool[_roomPartMax]; // the widened frustum's parts, for entity draws
        private bool _hostDrawPartsOn;
        private readonly bool[] _hostStepParts = new bool[_roomPartMax]; // the step's own parts while the widened walk runs
        private readonly bool[] _hostStepAudible = new bool[_roomPartMax];

        // recomp: a third-person camera (Scene.HostCameraOffset) behind the eye can be in another room part than the eye:
        // the doorway walk from the eye's part skipped the doorways behind it, so the part the camera was in (and what it
        // sees through that part's other doorways) wasn't drawn (owner 2026-11-12). The draw-only walks start from the
        // camera's own part instead; the step's walk, which the game's logic reads, is unchanged
        private NodeRef _hostDrawStart = NodeRef.None;
        private bool _hostCamWalkOn;

        private NodeRef HostCameraNodeRef()
        {
            Vector3 offset = _scene.HostCameraOffset;
            if (offset == Vector3.Zero || _scene.HostView != null || PlayerEntity.SideViewOn || PlayerEntity.HostNoViewer)
            {
                return NodeRef.None;
            }
            CameraInfo camera = PlayerEntity.Main.CameraInfo;
            NodeRef nodeRef = camera.NodeRef;
            if (nodeRef.PartIndex == -1)
            {
                return NodeRef.None;
            }
            Vector3 eye = camera.Position;
            Vector3 camPos = eye + offset;
            // the eye-to-camera line through each doorway it crosses (a few, near a corner)
            for (int i = 0; i < 4; i++)
            {
                NodeRef next = UpdateNodeRef(nodeRef, eye, camPos);
                if (next == nodeRef)
                {
                    break;
                }
                nodeRef = next;
            }
            return nodeRef == camera.NodeRef ? NodeRef.None : nodeRef;
        }

        // recomp: in a match, a far force-field ("pmag") doorway: the step's walk stops at one once the camera is 8 or more
        // units from it, which hid a player you could see through it, all but his shadow (owner 2026-11-11, Harvester's
        // doorways). The players' draws (Scene.HostDrawPlayerVisibility) read a walk that keeps those doorways open; the
        // step's own walk, which the game's logic reads, is unchanged
        private readonly bool[] _hostPlayerParts = new bool[_roomPartMax];
        private bool _hostPlayerPartsOn;
        private bool _hostOpenForceFields;

        private void ClearRoomPartState()
        {
            for (int i = 0; i < _roomPartMax; i++)
            {
                _activeRoomParts[i] = false;
                _roomFrustumLinks[i] = null;
                _audibleRoomParts[i] = false;
            }
            _visNodeRefRecursionDepth = 0;
            _audNodeRefRecursionDepth = 0;
            _roomFrustumIndex = 0;
            _partVisInfoHead = null;
        }

        private void UpdateRoomParts()
        {
            NodeRef curNodeRef = PlayerEntity.Main.CameraInfo.NodeRef;
            if (_hostDrawStart.PartIndex != -1) // recomp: the third-person camera's own part (HostCameraNodeRef), draw walks only
            {
                curNodeRef = _hostDrawStart;
            }
            // recomp: a HostView (replay spectator camera) sees from the room part it's in (the frustum is already its own)
            if (_scene.HostView is { } hostView && curNodeRef.PartIndex != -1 // recomp: side view culls from the stage's middle (PlayerEntity.SideViewCullAt)
                && HostViewNodeRef(PlayerEntity.SideViewOn ? PlayerEntity.SideViewCullAt : hostView.Position) is { PartIndex: not -1 } viewNodeRef)
            {
                curNodeRef = viewNodeRef;
            }
            if (_scene.CameraMode != CameraMode.Player || curNodeRef.PartIndex == -1)
            {
                return;
            }
            Debug.Assert(curNodeRef.NodeIndex != -1);
            RoomPartVisInfo curVisInfo = GetPartVisInfo(curNodeRef);
            curVisInfo.ViewMinX = 0;
            curVisInfo.ViewMaxX = 1;
            curVisInfo.ViewMinY = 0;
            curVisInfo.ViewMaxY = 1;
            _activeRoomParts[curNodeRef.PartIndex] = true;
            RoomFrustumItem curRoomFrustum = GetRoomFrustumItem();
            _roomFrustumIndex++;
            FrustumInfo frustum = _hostCullFrustum ?? _scene.FrustumInfo; // recomp: HostDrawCullWiden
            curRoomFrustum.Info.Count = frustum.Count; // always 5
            curRoomFrustum.Info.Index = frustum.Index; // always 1
            for (int i = 0; i < curRoomFrustum.Info.Planes.Length; i++)
            {
                curRoomFrustum.Info.Planes[i] = frustum.Planes[i];
            }
            curRoomFrustum.NodeRef = curNodeRef;
            RoomFrustumItem? link = _roomFrustumLinks[curNodeRef.PartIndex];
            curRoomFrustum.Next = link;
            _roomFrustumLinks[curNodeRef.PartIndex] = curRoomFrustum;
            FindVisibleRoomParts(curRoomFrustum, curNodeRef);
            FindAudibleRoomParts(curNodeRef, curNodeRef);
        }

        private static readonly Vector3[] _startPointList = new Vector3[14];
        private static readonly Vector3[] _destPointList = new Vector3[14];

        private void FindVisibleRoomParts(RoomFrustumItem frustumItem, NodeRef mainNodeRef)
        {
            bool otherSide = false;
            for (int i = 0; i < _portals.Count; i++)
            {
                Portal portal = _portals[i];
                if (!portal.Active)
                {
                    continue;
                }
                if (portal.NodeRef1 == frustumItem.NodeRef)
                {
                    otherSide = false;
                }
                else if (portal.NodeRef2 == frustumItem.NodeRef)
                {
                    otherSide = true;
                }
                else
                {
                    continue;
                }
                Debug.Assert(portal.NodeRef1 != NodeRef.None);
                Debug.Assert(portal.NodeRef2 != NodeRef.None);
                Debug.Assert(portal.NodeRef1 != portal.NodeRef2);
                float minX = 1;
                float maxX = 0;
                float minY = 1;
                float maxY = 0;
                float dist = GetDistanceToPortal(_scene.CameraPosition, portal.Plane, otherSide);
                if (dist < 0)
                {
                    continue;
                }
                // todo?: link this portal into the draw list
                if (portal.IsForceField && !_hostOpenForceFields
                    && GetPortalAlpha(portal.Position, _hostDrawWalk ? HostPortalEye : _scene.CameraPosition) == 1) // recomp: HostPortalEye (draw walks)
                {
                    continue;
                }
                if (_roomFrustumIndex >= (_hostDrawWalk ? _hostFrustumMax : _roomPartMax)) // recomp: the frustum pool is full (more doorways open: _hostOpenForceFields)
                {
                    continue;
                }
                if (_hostDrawWalk && _hostPortalOnChain[i]) // recomp: this doorway is already on the chain (_hostDrawWalk)
                {
                    continue;
                }
                bool adjacent = false;
                if (dist < 0.5f)
                {
                    adjacent = true;
                    for (int j = 0; j < portal.Planes.Count; j++)
                    {
                        Vector4 plane = portal.Planes[j];
                        if (Vector3.Dot(_scene.CameraPosition, plane.Xyz) - plane.W < Fixed.ToFloat(-4224))
                        {
                            adjacent = false;
                            break;
                        }
                    }
                }
                int v28;
                RoomFrustumItem nextFrustumItem = GetRoomFrustumItem();
                if (adjacent)
                {
                    // even if facing away, we're close enough to the portal that should consider its part visible
                    minX = 0;
                    maxX = 1;
                    minY = 0;
                    maxY = 1;
                    v28 = 4;
                    nextFrustumItem.Info.Index = frustumItem.Info.Index;
                    nextFrustumItem.Info.Count = frustumItem.Info.Count;
                    for (int j = 0; j < frustumItem.Info.Count; j++)
                    {
                        nextFrustumItem.Info.Planes[j] = frustumItem.Info.Planes[j];
                    }
                }
                else
                {
                    for (int j = 0; j < portal.Points.Count; j++)
                    {
                        _startPointList[j] = portal.Points[j];
                    }
                    v28 = Func21180A8(frustumItem.Info, _startPointList, portal.Points.Count, _destPointList);
                    if (v28 >= 3)
                    {
                        // recomp: (was Debug.Assert(Index + v28 <= 10)) a doorway seen through several others can clip to more
                        // corners than the 10 planes hold (a third-person camera: IndexOutOfRange). The planes past the 10th
                        // are left off (a wider view: draws more, never less); below that, as before
                        // not entirely sure what it means for the index to be 0 or not
                        // --> basically we've got an "current count" (index) and a "new count" after adding v28?
                        // --> so not really the same usage as with the main frustum?
                        int index = frustumItem.Info.Index;
                        nextFrustumItem.Info.Index = index;
                        for (int j = 0; j < frustumItem.Info.Index; j++)
                        {
                            nextFrustumItem.Info.Planes[j] = frustumItem.Info.Planes[j];
                        }
                        // todo: names/purposes
                        nextFrustumItem.Info.Count = index;
                        for (int j = 0; j < v28; j++)
                        {
                            Vector3 point1 = _destPointList[j];
                            Vector3 point2 = _destPointList[j == v28 - 1 ? 0 : j + 1];
                            if (MathF.Abs(point1.X - point2.X) >= 1 / 4096f || MathF.Abs(point1.Y - point2.Y) >= 1 / 4096f
                                || MathF.Abs(point1.Z - point2.Z) >= 1 / 4096f)
                            {
                                Vector3 normal;
                                Vector3 vec1 = point1 - _scene.CameraPosition;
                                Vector3 vec2 = point2 - _scene.CameraPosition;
                                if (otherSide)
                                {
                                    normal = Vector3.Cross(vec1, vec2).Normalized();
                                }
                                else
                                {
                                    normal = Vector3.Cross(vec2, vec1).Normalized();
                                }
                                var plane = new Vector4(normal, Vector3.Dot(normal, _scene.CameraPosition));
                                bool roomForPlane = index + j < nextFrustumItem.Info.Planes.Length; // recomp: (above)
                                if (roomForPlane)
                                {
                                    nextFrustumItem.Info.Planes[index + j] = Scene.SetBoundsIndices(plane);
                                }
                                Vector3 destPoint = _startPointList[j];
                                if (Func2117F84(point1, ref destPoint) >= 0)
                                {
                                    minX = MathF.Min(minX, destPoint.X);
                                    maxX = MathF.Max(maxX, destPoint.X);
                                    minY = MathF.Min(minY, destPoint.Y);
                                    maxY = MathF.Max(maxY, destPoint.Y);
                                }
                                if (roomForPlane)
                                {
                                    nextFrustumItem.Info.Count++;
                                }
                            }
                        }
                    }
                }
                if (v28 >= 3)
                {
                    minX = MathF.Max(minX, 0);
                    maxX = MathF.Min(maxX, 1);
                    minY = MathF.Max(minY, 0);
                    maxY = MathF.Min(maxY, 1);
                    // todo?: base these values on the aspect ratio or something?
                    if (minX < maxX - 1 / 800f && minY < maxY - 1 / 600f)
                    {
                        // todo?: link this portal into the draw list
                        NodeRef nextNodeRef = otherSide ? portal.NodeRef1 : portal.NodeRef2;
                        // todo: couldn't we bail a lot earlier for either condition?
                        if (nextNodeRef.PartIndex == mainNodeRef.PartIndex || _visNodeRefRecursionDepth < 6)
                        {
                            _visNodeRefRecursionDepth++;
                            RoomPartVisInfo nextVisInfo = GetPartVisInfo(nextNodeRef);
                            nextVisInfo.ViewMinX = MathF.Min(nextVisInfo.ViewMinX, minX);
                            nextVisInfo.ViewMaxX = MathF.Max(nextVisInfo.ViewMaxX, maxX);
                            nextVisInfo.ViewMinY = MathF.Min(nextVisInfo.ViewMinY, minY);
                            nextVisInfo.ViewMaxY = MathF.Max(nextVisInfo.ViewMaxY, maxY);
                            _activeRoomParts[nextNodeRef.PartIndex] = true;
                            _roomFrustumIndex++;
                            nextFrustumItem.NodeRef = nextNodeRef;
                            RoomFrustumItem? link = _roomFrustumLinks[nextNodeRef.PartIndex];
                            nextFrustumItem.Next = link;
                            _roomFrustumLinks[nextNodeRef.PartIndex] = nextFrustumItem;
                            if (_hostDrawWalk) _hostPortalOnChain[i] = true;
                            FindVisibleRoomParts(nextFrustumItem, mainNodeRef);
                            if (_hostDrawWalk) _hostPortalOnChain[i] = false;
                            _visNodeRefRecursionDepth--;
                        }
                    }
                }
            }
        }

        // todo: name/purpose
        private float Func2117F84(Vector3 point, ref Vector3 dest)
        {
            Matrix4 matrix = _scene.ViewMatrix * (_hostCullFrustum != null ? _hostCullPerspective : _scene.PerspectiveMatrix); // todo: no need to do this multiple times
            float v4 = point.X * matrix.Row0.W + point.Y * matrix.Row1.W + point.Z * matrix.Row2.W + matrix.Row3.W;
            if (v4 <= 0)
            {
                return v4;
            }
            dest = Matrix.Vec3MultMtx4(point, matrix);
            dest.X = (dest.X * 400 / v4 + 400) / 800;
            dest.Y = (dest.Y * 300 / v4 + 300) / 600;
            dest.Z /= v4;
            return 1 / v4;
        }

        private readonly Vector3[] _clipTemp1 = new Vector3[14];
        private readonly Vector3[] _clipTemp2 = new Vector3[14];

        // todo: name/purpose
        private int Func21180A8(FrustumInfo frustumInfo, Vector3[] pointList, int pointCount, Vector3[] destList)
        {
            Debug.Assert(frustumInfo.Count > 0);
            // recomp: kept between calls (two new arrays per portal per step were ~400 KB/s of a match's garbage, 2026-12-04 GC hitch)
            Vector3[] temp1 = _clipTemp1;
            Vector3[] temp2 = _clipTemp2;
            for (int i = 0; i < frustumInfo.Count; i++)
            {
                // first iteration: pointList is the list of points from the portal
                // next iterations: pointList is the list we built in temp1/temp2 in the last iteration
                int newPointCount = 0;
                Vector3[] newList;
                if (i == frustumInfo.Count - 1)
                {
                    newList = destList;
                }
                else
                {
                    newList = i % 2 == 0 ? temp1 : temp2;
                }
                Vector4 plane = frustumInfo.Planes[i].Plane;
                float dist1 = Vector3.Dot(pointList[0], plane.Xyz) - plane.W;
                bool v5 = dist1 >= 0;
                Debug.Assert(pointCount > 0);
                for (int j = 0; j < pointCount; j++)
                {
                    // each iteration, dist1 is the distance from point1 to the frustum plane,
                    // and dist2 is the distance from point2 to the portal, as we test successive edges
                    Vector3 point1 = pointList[j];
                    Vector3 point2 = pointList[j == pointCount - 1 ? 0 : j + 1];
                    if (v5)
                    {
                        newList[newPointCount++] = point1;
                    }
                    float dist2 = Vector3.Dot(point2, plane.Xyz) - plane.W;
                    bool v6 = dist2 >= 0;
                    if (v5 != v6)
                    {
                        float div = -dist1 / (dist2 - dist1);
                        newList[newPointCount++] = point1 + (point2 - point1) * div;
                    }
                    dist1 = dist2;
                    v5 = v6;
                }
                if (newPointCount == 0)
                {
                    return 0;
                }
                pointList = newList;
                pointCount = newPointCount;
            }
            return pointCount;
        }

        private float GetDistanceToPortal(Vector3 pos, Vector4 plane, bool otherSide)
        {
            float dist = Vector3.Dot(pos, plane.Xyz) - plane.W;
            if (otherSide)
            {
                dist *= -1;
            }
            return dist;
        }

        private void FindAudibleRoomParts(NodeRef nodeRef, NodeRef mainNodeRef)
        {
            _audibleRoomParts[nodeRef.PartIndex] = true;
            bool otherSide = false;
            for (int i = 0; i < _portals.Count; i++)
            {
                Portal portal = _portals[i];
                if (!portal.Active)
                {
                    continue;
                }
                if (portal.NodeRef1 == nodeRef)
                {
                    otherSide = false;
                }
                else if (portal.NodeRef2 == nodeRef)
                {
                    otherSide = true;
                }
                else
                {
                    continue;
                }
                if (portal.IsForceField && GetPortalAlpha(portal.Position, _scene.CameraPosition) == 1)
                {
                    continue;
                }
                Debug.Assert(portal.NodeRef1 != NodeRef.None);
                Debug.Assert(portal.NodeRef2 != NodeRef.None);
                Debug.Assert(portal.NodeRef1 != portal.NodeRef2);
                float dist = GetDistanceToPortal(_scene.CameraPosition, portal.Plane, otherSide);
                if (dist > Fixed.ToFloat(100000) || dist < Fixed.ToFloat(-100000))
                {
                    continue;
                }
                NodeRef nextNodeRef = otherSide ? portal.NodeRef1 : portal.NodeRef2;
                if (nextNodeRef.PartIndex == mainNodeRef.PartIndex || _audNodeRefRecursionDepth < 2)
                {
                    _audNodeRefRecursionDepth++;
                    FindAudibleRoomParts(nextNodeRef, mainNodeRef);
                    _audNodeRefRecursionDepth--;
                }
            }
        }

        public NodeRef GetNodeRefByName(string nodeName)
        {
            Model model = _models[0].Model;
            for (int i = 0; i < model.Nodes.Count; i++)
            {
                Node node = model.Nodes[i];
                if (node.Name == nodeName)
                {
                    Debug.Assert(node.RoomPartId >= 0);
                    Debug.Assert(node.ChildIndex != -1);
                    return new NodeRef(node.RoomPartId, node.ChildIndex, modelIndex: 0);
                }
            }
            return NodeRef.None;
        }

        public NodeRef GetNodeRefByPosition(Vector3 position)
        {
            for (int i = 0; i < _portalSides.Count; i++)
            {
                NodeRef result = NodeRef.None;
                bool allInside = true;
                List<(Portal Portal, bool OtherSide)> partSides = _portalSides[i];
                for (int j = 0; j < partSides.Count; j++)
                {
                    (Portal portal, bool otherSide) = partSides[j];
                    float dist = Vector3.Dot(position, portal.Plane.Xyz) - portal.Plane.W;
                    if (otherSide)
                    {
                        dist *= -1;
                    }
                    if (dist < 0)
                    {
                        allInside = false;
                        break;
                    }
                    result = otherSide ? portal.NodeRef2 : portal.NodeRef1;
                }
                if (allInside)
                {
                    return result;
                }
            }
            return NodeRef.None;
        }

        // recomp: the room part whose own geometry is around a spot, the smallest node box (the planes lookup above as a
        // tie-break and a fallback). GetNodeRefByPosition's portal planes run on forever, so in a room like Council
        // Chamber a spot can pass a far part's test; a network snap or spawn placed with that part draws the room black
        // (online joiner, 10-10). Same logic as MphRecomp PickupPlacement.NodeAt. Still not exact where parts' geometry
        // overlaps (Council Chamber spawns 51/56/57): a spawn uses the spawn point's own part (PlayerEntity.NetSpawnNodeRef).
        public NodeRef GetNodeRefContaining(Vector3 position)
        {
            NodeRef planes = GetNodeRefByPosition(position);
            if (_models.Count == 0)
            {
                return planes;
            }
            Model model = _models[0].Model;
            NodeRef best = NodeRef.None;
            float bestSize = Single.MaxValue;
            var stack = new Stack<int>();
            foreach (Node part in model.Nodes)
            {
                if (part.RoomPartId < 0 || part.ChildIndex == -1)
                {
                    continue;
                }
                stack.Push(part.ChildIndex);
                while (stack.Count > 0)
                {
                    for (int i = stack.Pop(); i != -1; i = model.Nodes[i].NextIndex)
                    {
                        Node node = model.Nodes[i];
                        if (node.ChildIndex != -1)
                        {
                            stack.Push(node.ChildIndex);
                        }
                        if (node.MeshCount == 0)
                        {
                            continue;
                        }
                        Vector3 min = node.MinBounds;
                        Vector3 max = node.MaxBounds;
                        if (position.X < min.X - 0.5f || position.X > max.X + 0.5f || position.Z < min.Z - 0.5f
                            || position.Z > max.Z + 0.5f || position.Y < min.Y - 1.5f || position.Y > max.Y + 1.5f)
                        {
                            continue;
                        }
                        float size = (max.X - min.X + 1) * (max.Y - min.Y + 1) * (max.Z - min.Z + 1);
                        if (part.RoomPartId != planes.PartIndex)
                        {
                            size *= 1000;
                        }
                        if (size < bestSize)
                        {
                            bestSize = size;
                            best = new NodeRef(part.RoomPartId, part.ChildIndex, modelIndex: 0);
                        }
                    }
                }
            }
            if (best.PartIndex == -1 && planes.PartIndex == -1 && _portals.Count == 0 && _nextRoomPartId == 1)
            {
                // a one-part room without portals: every spot is in that part, even above or beside its geometry's box
                // (an open map with no ceiling put a standing camera above it, part -1, and culled every other player)
                Node? only = model.Nodes.FirstOrDefault(n => n.RoomPartId == 0 && n.ChildIndex != -1);
                if (only != null) return new NodeRef(0, only.ChildIndex, modelIndex: 0);
            }
            return best.PartIndex != -1 ? best : planes;
        }

        // recomp: a HostView's part. A seat's own camera there (eyes, ball cam) has its part already; else the part walked
        // through the portals from the nearest player to the view, while that part has geometry there; else the lookup.
        // GetNodeRefContaining alone was wrong where Council Chamber's parts overlap (Trace culled in a replay's ball cam,
        // 10-15: rmTop2 part 7 read as part 1)
        private NodeRef HostViewNodeRef(Vector3 position)
        {
            PlayerEntity? nearest = null;
            float best = Single.MaxValue;
            foreach (PlayerEntity p in PlayerEntity.Players)
            {
                if (!p.LoadFlags.TestFlag(LoadFlags.Active) || p.NodeRef.PartIndex == -1) continue;
                if (p.CameraInfo.NodeRef.PartIndex != -1 && (p.CameraInfo.Position - position).LengthSquared < 0.05f * 0.05f)
                {
                    return p.CameraInfo.NodeRef;
                }
                float dist = (p.Position - position).LengthSquared;
                if (dist < best)
                {
                    best = dist;
                    nearest = p;
                }
            }
            if (nearest != null)
            {
                NodeRef walked = UpdateNodeRef(nearest.NodeRef, nearest.Position, position);
                if (PartHasGeometryAt(walked.PartIndex, position)) return walked;
            }
            return GetNodeRefContaining(position);
        }

        // recomp: whether part partIndex has geometry around a spot (GetNodeRefContaining's box test and margins): a network
        // snap keeps the part it walked into when that part is still there (PlayerEntity.NetSnapNodeRef)
        private readonly Stack<int> _partStack = new Stack<int>();

        public bool PartHasGeometryAt(int partIndex, Vector3 position)
        {
            if (_models.Count == 0 || partIndex < 0)
            {
                return false;
            }
            Model model = _models[0].Model;
            // (one stack kept, and no enumerator: a free or death camera asks every frame)
            Stack<int> stack = _partStack;
            stack.Clear();
            IReadOnlyList<Node> nodes = model.Nodes;
            for (int n = 0; n < nodes.Count; n++)
            {
                Node part = nodes[n];
                if (part.RoomPartId != partIndex || part.ChildIndex == -1)
                {
                    continue;
                }
                stack.Push(part.ChildIndex);
                while (stack.Count > 0)
                {
                    for (int i = stack.Pop(); i != -1; i = model.Nodes[i].NextIndex)
                    {
                        Node node = model.Nodes[i];
                        if (node.ChildIndex != -1)
                        {
                            stack.Push(node.ChildIndex);
                        }
                        if (node.MeshCount == 0)
                        {
                            continue;
                        }
                        Vector3 min = node.MinBounds;
                        Vector3 max = node.MaxBounds;
                        if (position.X >= min.X - 0.5f && position.X <= max.X + 0.5f && position.Z >= min.Z - 0.5f
                            && position.Z <= max.Z + 0.5f && position.Y >= min.Y - 1.5f && position.Y <= max.Y + 1.5f)
                        {
                            return true;
                        }
                    }
                }
            }
            return false;
        }

        // recomp: whether a spot is in part partIndex by both lookups' tests: the part has geometry around it
        // (PartHasGeometryAt) and it is on the part's side of every one of the part's portals (GetNodeRefByPosition's
        // planes). Either alone passes wrong parts where parts overlap: Harvester's parts 0/1/2 all have geometry boxes over
        // each spawn, Council Chamber's planes run on to far parts. PlayerEntity.NetSnapNodeRef
        public bool PartHoldsSpot(int partIndex, Vector3 position, float slack = 0)
        {
            if (!PartHasGeometryAt(partIndex, position))
            {
                return false;
            }
            if (partIndex >= _portalSides.Count)
            {
                return true;
            }
            foreach ((Portal portal, bool otherSide) in _portalSides[partIndex])
            {
                float dist = Vector3.Dot(position, portal.Plane.Xyz) - portal.Plane.W;
                if (otherSide ? dist > slack : dist < -slack)
                {
                    return false;
                }
            }
            return true;
        }

        public NodeRef UpdateNodeRef(NodeRef current, Vector3 prevPos, Vector3 curPos)
        {
            Debug.Assert(current.PartIndex != -1);
            for (int i = 0; i < _portals.Count; i++)
            {
                Portal portal = _portals[i];
                if (!portal.Active)
                {
                    continue;
                }
                if (portal.NodeRef1.PartIndex == current.PartIndex)
                {
                    if (CollisionDetection.CheckPortBetweenPoints(portal, prevPos, curPos, otherSide: false))
                    {
                        return portal.NodeRef2;
                    }
                }
                if (portal.NodeRef2.PartIndex == current.PartIndex)
                {
                    if (CollisionDetection.CheckPortBetweenPoints(portal, prevPos, curPos, otherSide: true))
                    {
                        return portal.NodeRef1;
                    }
                }
            }
            return current;
        }

        public bool IsNodeRefAudible(NodeRef nodeRef)
        {
            if (nodeRef.PartIndex == -1)
            {
                return true;
            }
            return _audibleRoomParts[nodeRef.PartIndex];
        }

        public bool IsNodeRefVisible(NodeRef nodeRef, bool step = false)
        {
            // workaround for unintended modes
            if (nodeRef.PartIndex == -1)
            {
                return false;
            }
            // recomp: a replay's free cam (HostNoViewer) draws everyone and everything, wherever they are (GetDrawInfo)
            if (!step && PlayerEntity.HostNoViewer && (_scene.HostDrawVisibility || _scene.HostDrawPlayerVisibility))
            {
                return true;
            }
            if (!step && PlayerEntity.SideViewOn && _scene.HostDrawPlayerVisibility) return true; // recomp: side view draws every player (its bubbles)
            if (!step && _hostPlayerPartsOn && _scene.HostDrawPlayerVisibility) // recomp: _hostPlayerParts
            {
                return _hostPlayerParts[nodeRef.PartIndex];
            }
            if (!step && _hostDrawPartsOn && _scene.HostDrawVisibility) // recomp: HostDrawCullWiden
            {
                return _hostDrawParts[nodeRef.PartIndex];
            }
            if (!step && _hostCamWalkOn && _scene.HostDrawPlayerVisibility) // recomp: _hostDrawStart (and the eye's own walk)
            {
                return _hostDrawParts[nodeRef.PartIndex] || _activeRoomParts[nodeRef.PartIndex];
            }
            return _activeRoomParts[nodeRef.PartIndex];
        }

        private readonly HashSet<NodeData3> _drawnNodeData = [];

        // Headless without a draw list GetDrawInfo never runs, but entity logic reads room-part visibility and
        // audibility (scan targets, enemies, sounds): update just those, under the same conditions GetDrawInfo does
        public void UpdateVisibility()
        {
            if (!Hidden ? !GameState.InRoomTransition && _scene.ProcessFrame : _scene.ProcessFrame)
            {
                ClearRoomPartState();
                UpdateRoomParts();
            }
        }

        public override void GetDrawInfo()
        {
            if (!Hidden)
            {
                for (int i = 0; i < _connectorModels.Count; i++)
                {
                    ModelInstance conInst = _connectorModels[i];
                    if (!conInst.Active)
                    {
                        continue;
                    }
                    _scene.UpdateMaterials(conInst.Model, recolorId: 0);
                    if (GameState.InRoomTransition || _partVisInfoHead == null || _scene.ShowAllNodes
                        || PlayerEntity.HostNoViewer) // recomp: (below)
                    {
                        var transform = Matrix4.CreateScale(conInst.Model.Scale);
                        transform.Row3.Xyz = _roomCollision[i + 1].Translation;
                        IReadOnlyList<Node> nodes = conInst.Model.Nodes;
                        for (int j = 0; j < nodes.Count; j++)
                        {
                            nodes[j].Animation = transform;
                        }
                        DrawAllNodes(conInst, connector: true);
                    }
                }
                if (!GameState.InRoomTransition)
                {
                    ModelInstance inst = _models[0];
                    UpdateTransforms(inst, 0);
                    // recomp: HostDrawCullWiden: the step's own visibility for the game's logic (enemies, doors, sounds),
                    // then the widened frustum's walk left in place for drawing, so every picture until the next step (two
                    // a step on a 120 Hz screen) draws from it; re-found from the step's view after the step's picture,
                    // the pictures between steps dropped the edge walls again (owner 2026-11-02, Alinos Gateway pop-in)
                    if (_scene.ProcessFrame)
                    {
                        FrustumInfo? hostFrustum = _scene.HostDrawFrustum(out _hostCullPerspective);
                        NodeRef camNodeRef = HostCameraNodeRef(); // recomp: _hostDrawStart
                        _hostCamWalkOn = camNodeRef.PartIndex != -1;
                        // recomp: _hostPlayerParts first (the walks share one set of state: the last one run is what's drawn)
                        _hostPlayerPartsOn = GameState.Multiplayer && _forceFields.Count > 0;
                        if (_hostPlayerPartsOn)
                        {
                            ClearRoomPartState();
                            _hostOpenForceFields = true;
                            _hostDrawStart = camNodeRef;
                            BeginHostDrawWalk();
                            UpdateRoomParts();
                            _hostDrawWalk = false;
                            _hostDrawStart = NodeRef.None;
                            _hostOpenForceFields = false;
                            Array.Copy(_activeRoomParts, _hostPlayerParts, _roomPartMax);
                        }
                        ClearRoomPartState();
                        UpdateRoomParts();
                        if (_hostPlayerPartsOn)
                        {
                            for (int i = 0; i < _roomPartMax; i++)
                            {
                                _hostPlayerParts[i] |= _activeRoomParts[i];
                            }
                        }
                        _hostDrawPartsOn = hostFrustum != null || _hostCamWalkOn;
                        if (_hostDrawPartsOn)
                        {
                            Array.Copy(_activeRoomParts, _hostStepParts, _roomPartMax);
                            Array.Copy(_audibleRoomParts, _hostStepAudible, _roomPartMax);
                            ClearRoomPartState();
                            _hostCullFrustum = hostFrustum;
                            _hostDrawStart = camNodeRef;
                            BeginHostDrawWalk();
                            UpdateRoomParts();
                            _hostDrawWalk = false;
                            _hostDrawStart = NodeRef.None;
                            _hostCullFrustum = null;
                            Array.Copy(_activeRoomParts, _hostDrawParts, _roomPartMax);
                            if (_hostPlayerPartsOn)
                            {
                                for (int i = 0; i < _roomPartMax; i++)
                                {
                                    _hostPlayerParts[i] |= _hostDrawParts[i];
                                }
                            }
                            Array.Copy(_hostStepParts, _activeRoomParts, _roomPartMax);
                            Array.Copy(_hostStepAudible, _audibleRoomParts, _roomPartMax);
                        }
                    }
                    DrawHostSky();
                    DrawHostElements();
                    // recomp: a replay's free cam (HostNoViewer) is nobody's eyes: every room part drawn, not just the ones the
                    // doorway walk from a seat's room part reaches (rooms blinked as it went past doorways, owner 2026-11-11)
                    if (_partVisInfoHead == null || _scene.ShowAllNodes || PlayerEntity.HostNoViewer)
                    {
                        DrawAllNodes(inst);
                    }
                    else
                    {
                        DrawRoomParts(inst);
                    }
                    if (HostOverlay?.Invoke(this) is ModelInstance overlay) // recomp: (above)
                    {
                        UpdateTransforms(overlay, Matrix4.CreateScale(overlay.Model.Scale), recolor: 0);
                        GetItems(overlay, overlay.Model.Nodes[0]);
                    }
                    if (HostMovingOverlay?.Invoke(this) is (ModelInstance moving, Matrix4 move))
                    {
                        UpdateTransforms(moving, Matrix4.CreateScale(moving.Model.Scale) * move, recolor: 0);
                        GetItems(moving, moving.Model.Nodes[0]);
                    }
                    if (HostMovingOverlays?.Invoke(this) is { } movings) // recomp: (above)
                    {
                        foreach ((ModelInstance each, Matrix4 eachMove) in movings)
                        {
                            UpdateTransforms(each, Matrix4.CreateScale(each.Model.Scale) * eachMove, recolor: 0);
                            GetItems(each, each.Model.Nodes[0]);
                        }
                    }
                }
            }
            else if (_scene.ProcessFrame) // skdebug
            {
                ClearRoomPartState();
                UpdateRoomParts();
            }
            // recomp: an imported arena hides this stand-in room behind its HD mesh; the overlay still draws over that
            if (Hidden && !GameState.InRoomTransition && HostOverlay?.Invoke(this) is ModelInstance hiddenOverlay)
            {
                UpdateTransforms(hiddenOverlay, Matrix4.CreateScale(hiddenOverlay.Model.Scale), recolor: 0);
                GetItems(hiddenOverlay, hiddenOverlay.Model.Nodes[0]);
            }
            if (Hidden && !GameState.InRoomTransition && HostMovingOverlay?.Invoke(this) is (ModelInstance hiddenMoving, Matrix4 hiddenMove))
            {
                UpdateTransforms(hiddenMoving, Matrix4.CreateScale(hiddenMoving.Model.Scale) * hiddenMove, recolor: 0);
                GetItems(hiddenMoving, hiddenMoving.Model.Nodes[0]);
            }
            if (Hidden && !GameState.InRoomTransition && HostMovingOverlays?.Invoke(this) is { } hiddenMovings)
            {
                foreach ((ModelInstance each, Matrix4 eachMove) in hiddenMovings)
                {
                    UpdateTransforms(each, Matrix4.CreateScale(each.Model.Scale) * eachMove, recolor: 0);
                    GetItems(each, each.Model.Nodes[0]);
                }
            }
            if (_scene.ShowCollision && (_scene.ColEntDisplay == EntityType.All || _scene.ColEntDisplay == Type))
            {
                GetCollisionDrawInfo();
            }
            if (_nodeData != null && (_scene.ShowNodeData || _scene.ShowVolumes == VolumeDisplay.NodeData))
            {
                _drawnNodeData.Clear();
                Debug.Assert(_models.Count == 2);
                ModelInstance inst = _models[1];
                int polygonId = _scene.GetNextPolygonId();
                for (int i = 0; i < _nodeData.Data.Count; i++)
                {
                    IReadOnlyList<IReadOnlyList<NodeData3>> str1 = _nodeData.Data[i];
                    for (int j = 0; j < str1.Count; j++)
                    {
                        IReadOnlyList<NodeData3> str2 = str1[j];
                        for (int k = 0; k < str2.Count; k++)
                        {
                            NodeData3 str3 = str2[k];
                            if (!_drawnNodeData.Contains(str3))
                            {
                                GetNodeDataItem(inst, str3.Transform, str3.Color, polygonId);
                                _drawnNodeData.Add(str3);
                                if (_scene.ShowVolumes == VolumeDisplay.NodeData)
                                {
                                    var sphere = new CollisionVolume(str3.Position, str3.MaxDistance);
                                    AddVolumeItem(sphere, Vector3.UnitX);
                                }
                            }
                        }
                    }
                }
            }

            void GetNodeDataItem(ModelInstance inst, Matrix4 transform, Vector4 color, int polygonId)
            {
                Model model = inst.Model;
                Node node = model.Nodes[3];
                if (node.Enabled)
                {
                    int start = node.MeshId / 2;
                    for (int k = 0; k < node.MeshCount; k++)
                    {
                        Mesh mesh = model.Meshes[start + k];
                        if (!mesh.Visible)
                        {
                            continue;
                        }
                        Material material = model.Materials[mesh.MaterialId];
                        _scene.AddRenderItem(material, polygonId, 1, Vector3.Zero, GetLightInfo(), Matrix4.Identity,
                            transform, mesh.ListId, 0, _emptyMatrixStack, color, null, SelectionType.None, node.BillboardMode);
                    }
                }
            }
        }

        private bool IsNodeVisible(FrustumInfo frustumInfo, Node node, int mask, Vector3 offset)
        {
            float[] bounds = node.Bounds;
            for (int i = 0; i < frustumInfo.Count; i++)
            {
                Debug.Assert((mask & (1 << i)) != 0); // todo: if this never happens, we can just get rid of mask
                FrustumPlane frustumPlane = frustumInfo.Planes[i];
                // frustum planes have outward facing normals -- near plane = false if min bounds are on outer side,
                // right plane = false if min bounds are on outer side, left plane = false if max bounds are on outer side,
                // bottom plane = false if max bounds are on outer side, top plane = false if min bounds are on outer side
                Vector4 plane = frustumPlane.Plane;
                if (plane.X * (bounds[frustumPlane.XIndex2] + offset.X)
                    + plane.Y * (bounds[frustumPlane.YIndex2] + offset.Y)
                    + plane.Z * (bounds[frustumPlane.ZIndex2] + offset.Z) - plane.W < 0)
                {
                    return false;
                }
                if (plane.X * (bounds[frustumPlane.XIndex1] + offset.X)
                    + plane.Y * (bounds[frustumPlane.YIndex1] + offset.Y)
                    + plane.Z * (bounds[frustumPlane.ZIndex1] + offset.Z) - plane.W >= 0)
                {
                    mask &= ~(1 << i);
                }
            }
            return true;
        }

        private void DrawRoomParts(ModelInstance roomInst)
        {
            _excludedNodes.Clear();
            if (PlayerEntity.Main.MorphCamera != null && !PlayerEntity.HostNoViewer) // recomp: not from a replay's free cam (HostNoViewer)
            {
                for (int i = 0; i < _morphCameraExcludeNodes.Count; i++)
                {
                    _excludedNodes.Add(_morphCameraExcludeNodes[i]);
                }
            }
            RoomPartVisInfo? roomPart = _partVisInfoHead;
            while (roomPart != null)
            {
                RoomFrustumItem? frustumItem = _roomFrustumLinks[roomPart.NodeRef.PartIndex];
                int nodeIndex = roomPart.NodeRef.NodeIndex;
                int modelIndex = roomPart.NodeRef.ModelIndex;
                Debug.Assert(frustumItem != null);
                Debug.Assert(nodeIndex != -1);
                Debug.Assert(modelIndex != -1);
                Vector3 offset = Vector3.Zero;
                ModelInstance partInst;
                Matrix4 transform = Matrix4.Identity;
                if (modelIndex == 0)
                {
                    partInst = _models[0];
                }
                else
                {
                    partInst = _connectorModels[modelIndex - 1];
                    offset = _roomCollision[modelIndex].Translation;
                    transform = Matrix4.CreateScale(partInst.Model.Scale);
                    transform.Row3.Xyz = offset;
                }
                if (!partInst.Active)
                {
                    roomPart = roomPart.Next;
                    continue;
                }
                while (nodeIndex != -1)
                {
                    Node? node = partInst.Model.Nodes[nodeIndex];
                    Debug.Assert(node.ChildIndex == -1);
                    if (!node.Enabled || node.MeshCount == 0 || _excludedNodes.Contains(node))
                    {
                        nodeIndex = node.NextIndex;
                        continue;
                    }
                    RoomFrustumItem? frustumLink = frustumItem;
                    while (frustumLink != null)
                    {
                        if (IsNodeVisible(frustumLink.Info, node, 0x8FFF, offset))
                        {
                            if (offset != Vector3.Zero)
                            {
                                node.Animation = transform;
                            }
                            GetItems(partInst, node);
                            if (_nodePairs.TryGetValue(node, out Node? exclude))
                            {
                                _excludedNodes.Add(exclude);
                            }
                            break;
                        }
                        frustumLink = frustumLink.Next;
                    }
                    nodeIndex = node.NextIndex;
                }
                roomPart = roomPart.Next;
            }
            // todo: use visibility list for portals too
            if (_scene.ShowForceFields)
            {
                for (int i = 0; i < _forceFields.Count; i++)
                {
                    PortalNodeRef forceField = _forceFields[i];
                    Node pnode = Nodes[forceField.NodeIndex];
                    if (pnode.ChildIndex != -1)
                    {
                        Node node = Nodes[pnode.ChildIndex];
                        GetItems(roomInst, node, forceField.Portal);
                        int nextIndex = node.NextIndex;
                        while (nextIndex != -1)
                        {
                            node = Nodes[nextIndex];
                            GetItems(roomInst, node, forceField.Portal);
                            nextIndex = node.NextIndex;
                        }
                    }
                }
            }
        }

        private void DrawAllNodes(ModelInstance inst, bool connector = false)
        {
            _excludedNodes.Clear();
            IReadOnlyList<Node> nodes = inst.Model.Nodes;
            for (int i = 0; i < nodes.Count; i++)
            {
                Node pnode = nodes[i];
                if (!pnode.Enabled)
                {
                    continue;
                }
                if (_scene.ShowAllNodes || connector)
                {
                    GetItems(inst, pnode);
                }
                else if (pnode.RoomPartId >= 0)
                {
                    int nodeIndex = pnode.ChildIndex;
                    while (nodeIndex != -1)
                    {
                        Node node = nodes[nodeIndex];
                        if (!_excludedNodes.Contains(node))
                        {
                            GetItems(inst, node);
                            if (_nodePairs.TryGetValue(node, out Node? exclude))
                            {
                                _excludedNodes.Add(exclude);
                            }
                        }
                        nodeIndex = node.NextIndex;
                    }
                }
            }
            if (_scene.ShowForceFields && !connector)
            {
                for (int i = 0; i < _forceFields.Count; i++)
                {
                    PortalNodeRef forceField = _forceFields[i];
                    Node pnode = Nodes[forceField.NodeIndex];
                    if (pnode.ChildIndex != -1)
                    {
                        Node node = Nodes[pnode.ChildIndex];
                        GetItems(inst, node, forceField.Portal);
                        int nextIndex = node.NextIndex;
                        while (nextIndex != -1)
                        {
                            node = Nodes[nextIndex];
                            GetItems(inst, node, forceField.Portal);
                            nextIndex = node.NextIndex;
                        }
                    }
                }
            }
        }

        // recomp (map maker sky): the sky nodes of the room the map maker picked (MphRecomp MapSkies), read from the player's
        // own files like any room; a missing or unreadable room just leaves the plain clear colour
        private void SetUpHostSky(RoomMetadata meta)
        {
            _skyInst = null;
            _skyNodes.Clear();
            if (meta.HostSkyRoom == null || meta.HostSkyNodes == null || meta.HostSkyNodes.Count == 0)
            {
                return;
            }
            try
            {
                ModelInstance sky = Read.GetRoomModelInstance(meta.HostSkyRoom);
                IReadOnlyList<Node> nodes = sky.Model.Nodes;
                for (int i = 0; i < nodes.Count; i++)
                {
                    if (meta.HostSkyNodes.Contains(nodes[i].Name))
                    {
                        nodes[i].Enabled = true;
                        _skyNodes.Add(nodes[i]);
                    }
                }
                if (_skyNodes.Count == 0)
                {
                    return;
                }
                _scene.LoadModel(sky.Model, isRoom: true);
                sky.SetAnimation(0);
                _skyInst = sky;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Host sky {meta.HostSkyRoom}: {ex.Message}");
            }
        }

        private void DrawHostSky()
        {
            if (_skyInst == null)
            {
                return;
            }
            UpdateTransforms(_skyInst, Matrix4.CreateScale(_skyInst.Model.Scale) * Matrix4.CreateTranslation(_meta.HostSkyOffset), recolor: 0);
            for (int i = 0; i < _skyNodes.Count; i++)
            {
                DrawSkyNode(_skyNodes[i]);
            }
        }

        // recomp (map maker elements): each piece's room read from the player's own files like the sky (one instance a room,
        // shared by its pieces); its nodes switched on but for the skipped ones (its sky); an unreadable room is left out
        private void SetUpHostElements(RoomMetadata meta)
        {
            _elements.Clear();
            if (meta.HostElements == null || meta.HostElements.Count == 0)
            {
                return;
            }
            var rooms = new Dictionary<string, ModelInstance?>();
            foreach ((string room, string? node, IReadOnlyList<string> skip, Matrix4 transform) in meta.HostElements)
            {
                if (!rooms.TryGetValue(room, out ModelInstance? inst))
                {
                    try
                    {
                        inst = Read.GetRoomModelInstance(room);
                        foreach (Node n in inst.Model.Nodes)
                        {
                            if (!skip.Contains(n.Name))
                            {
                                n.Enabled = true;
                            }
                        }
                        _scene.LoadModel(inst.Model, isRoom: true);
                        inst.SetAnimation(0);
                    }
                    catch (Exception ex)
                    {
                        Console.WriteLine($"Host element {room}: {ex.Message}");
                        inst = null;
                    }
                    rooms[room] = inst;
                }
                if (inst == null)
                {
                    continue;
                }
                IReadOnlyList<Node> nodes = inst.Model.Nodes;
                var roots = new List<Node>();
                for (int i = 0; i < nodes.Count; i++)
                {
                    if (node == null ? nodes[i].ParentIndex == -1 : nodes[i].Name == node)
                    {
                        roots.Add(nodes[i]);
                        if (node != null)
                        {
                            break;
                        }
                    }
                }
                if (roots.Count > 0)
                {
                    _elements.Add((inst, roots, skip, transform));
                }
            }
        }

        private void DrawHostElements()
        {
            for (int e = 0; e < _elements.Count; e++)
            {
                (ModelInstance inst, List<Node> roots, IReadOnlyList<string> skip, Matrix4 transform) = _elements[e];
                // the matrices are the room model's own (shared by its pieces): each piece's are set just before it's drawn
                UpdateTransforms(inst, Matrix4.CreateScale(inst.Model.Scale) * transform, recolor: 0);
                for (int i = 0; i < roots.Count; i++)
                {
                    DrawElementNode(inst, roots[i], skip);
                }
            }
        }

        private void DrawElementNode(ModelInstance inst, Node node, IReadOnlyList<string> skip)
        {
            if (skip.Contains(node.Name))
            {
                return;
            }
            GetItems(inst, node);
            IReadOnlyList<Node> nodes = inst.Model.Nodes;
            for (int i = node.ChildIndex; i != -1; i = nodes[i].NextIndex)
            {
                DrawElementNode(inst, nodes[i], skip);
            }
        }

        private void DrawSkyNode(Node node)
        {
            GetItems(_skyInst!, node);
            IReadOnlyList<Node> nodes = _skyInst!.Model.Nodes;
            for (int i = node.ChildIndex; i != -1; i = nodes[i].NextIndex)
            {
                DrawSkyNode(nodes[i]);
            }
        }

        private void GetItems(ModelInstance inst, Node node, Portal? portal = null)
        {
            if (!node.Enabled)
            {
                return;
            }
            Model model = inst.Model;
            int start = node.MeshId / 2;
            for (int k = 0; k < node.MeshCount; k++)
            {
                int polygonId = 0;
                Mesh mesh = model.Meshes[start + k];
                if (!mesh.Visible)
                {
                    continue;
                }
                Material material = model.Materials[mesh.MaterialId];
                float alpha = 1.0f;
                if (portal != null)
                {
                    polygonId = _scene.GetNextPolygonId();
                    alpha = GetPortalAlpha(portal.Position, HostPortalEye); // recomp: HostPortalEye
                }
                else if (material.RenderMode == RenderMode.Translucent)
                {
                    polygonId = _scene.GetNextPolygonId();
                }
                Matrix4 texcoordMatrix = GetTexcoordMatrix(inst, material, mesh.MaterialId, node);
                SelectionType selectionType = Selection.CheckSelection(this, inst, node, mesh);
                _scene.AddRenderItem(material, polygonId, alpha, emission: Vector3.Zero, GetLightInfo(),
                    texcoordMatrix, node.Animation, mesh.ListId, model.NodeMatrixIds.Count, model.MatrixStackValues,
                    overrideColor: null, paletteOverride: null, selectionType, node.BillboardMode);
            }
        }

        // recomp: the eye a force-field doorway's fade is measured from (Scene.HostPortalEye): a third-person camera
        // (HostCameraOffset) or a replay's view from behind a seat (HostView) fades it as the hunter's own eyes would
        private Vector3 HostPortalEye => _scene.CameraMode != CameraMode.Player ? _scene.CameraPosition
            : _scene.HostView != null
            ? _scene.HostPortalEye ?? _scene.CameraPosition
            : _scene.CameraPosition - _scene.HostCameraOffset;

        private float GetPortalAlpha(Vector3 portalPosition, Vector3 cameraPosition)
        {
            float between = (portalPosition - cameraPosition).Length;
            between /= 8;
            if (between < 1 / 4096f)
            {
                between = 0;
            }
            return MathF.Min(between, 1);
        }

        public override void GetDisplayVolumes()
        {
            if (_scene.ShowVolumes == VolumeDisplay.NodeBounds)
            {
                if (Selection.Node != null && Nodes.Contains(Selection.Node))
                {
                    Node node = Selection.Node;
                    float width = node.MaxBounds.X - node.MinBounds.X;
                    float height = node.MaxBounds.Y - node.MinBounds.Y;
                    float depth = node.MaxBounds.Z - node.MinBounds.Z;
                    var box = new CollisionVolume(Vector3.UnitX, Vector3.UnitY, -Vector3.UnitZ,
                        node.MinBounds.WithZ(node.MaxBounds.Z), width, height, depth);
                    AddVolumeItem(box, Vector3.UnitX);
                }
            }
            else if (_scene.ShowVolumes == VolumeDisplay.Portal)
            {
                for (int i = 0; i < _portals.Count; i++)
                {
                    Portal portal = _portals[i];
                    if (!portal.Active)
                    {
                        continue;
                    }
                    int count = portal.Points.Count;
                    Vector3[] verts = ArrayPool<Vector3>.Shared.Rent(count);
                    for (int j = 0; j < count; j++)
                    {
                        verts[j] = portal.Points[j];
                    }
                    float alpha = GetPortalAlpha(portal.Position, _scene.CameraPosition);
                    Vector4 color = portal.IsForceField
                        ? new Vector4(16 / 31f, 16 / 31f, 1f, alpha)
                        : new Vector4(16 / 31f, 1f, 16 / 31f, alpha);
                    _scene.AddRenderItem(CullingMode.Neither, _scene.GetNextPolygonId(), color, RenderItemType.Ngon, verts, count, noLines: true);
                }
            }
            else if (_scene.ShowVolumes == VolumeDisplay.KillPlane && !_meta.FirstHunt)
            {
                Vector3[] verts = ArrayPool<Vector3>.Shared.Rent(4);
                verts[0] = new Vector3(10000f, _scene.KillHeight, 10000f);
                verts[1] = new Vector3(10000f, _scene.KillHeight, -10000f);
                verts[2] = new Vector3(-10000f, _scene.KillHeight, -10000f);
                verts[3] = new Vector3(-10000f, _scene.KillHeight, 10000f);
                var color = new Vector4(1f, 0f, 1f, 0.5f);
                _scene.AddRenderItem(CullingMode.Neither, _scene.GetNextPolygonId(), color, RenderItemType.Quad, verts, noLines: true);
            }
            else if ((_scene.ShowVolumes == VolumeDisplay.CameraLimit || _scene.ShowVolumes == VolumeDisplay.PlayerLimit) && _meta.HasLimits)
            {
                Vector3 minLimit = _scene.ShowVolumes == VolumeDisplay.CameraLimit ? _meta.CameraMin : _meta.PlayerMin;
                Vector3 maxLimit = _scene.ShowVolumes == VolumeDisplay.CameraLimit ? _meta.CameraMax : _meta.PlayerMax;
                Vector3[] bverts = ArrayPool<Vector3>.Shared.Rent(8);
                Vector3 point0 = minLimit;
                var sideX = new Vector3(maxLimit.X - minLimit.X, 0, 0);
                var sideY = new Vector3(0, maxLimit.Y - minLimit.Y, 0);
                var sideZ = new Vector3(0, 0, maxLimit.Z - minLimit.Z);
                bverts[0] = point0;
                bverts[1] = point0 + sideZ;
                bverts[2] = point0 + sideX;
                bverts[3] = point0 + sideX + sideZ;
                bverts[4] = point0 + sideY;
                bverts[5] = point0 + sideY + sideZ;
                bverts[6] = point0 + sideX + sideY;
                bverts[7] = point0 + sideX + sideY + sideZ;
                Vector4 color = _scene.ShowVolumes == VolumeDisplay.CameraLimit ? new Vector4(1, 0, 0.69f, 0.5f) : new Vector4(1, 0, 0, 0.5f);
                _scene.AddRenderItem(CullingMode.Neither, _scene.GetNextPolygonId(), color, RenderItemType.Box, bverts, 8);
            }
        }

        private readonly struct PortalNodeRef
        {
            public readonly Portal Portal;
            public readonly int NodeIndex;

            public PortalNodeRef(Portal portal, int nodeIndex)
            {
                Portal = portal;
                NodeIndex = nodeIndex;
            }
        }
    }
}
