using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using OpenTK.Mathematics;

namespace MphRead
{
    public class ModelInstance
    {
        public Model Model { get; private set; }
        public AnimationInfo AnimInfo { get; } = new AnimationInfo();
        public bool IsPlaceholder { get; set; }
        public bool Active { get; set; } = true;
        public bool NodeAnimIgnoreRoot { get; set; }

        public ModelInstance(Model model)
        {
            Model = model;
        }

        // should only be needed by the player entity
        public void SetModel(Model model)
        {
            Model = model;
        }

        // these overloads could almost share code, but the precedence for the frame count is different
        // -- anim2 is node > mat > tex > uv, anim1 is node > tex > uv > mat
        public void SetAnimation(int index, AnimFlags animFlags = AnimFlags.None)
        {
            if (Model.AnimationGroups.Any && index >= 0)
            {
                AnimInfo.Step[0] = 1;
                AnimInfo.Flags[0] = animFlags;
                AnimInfo.PrevIndex[0] = AnimInfo.Index[0];
                AnimInfo.Index[0] = index;
                AnimInfo.Material.Slot = 0;
                AnimInfo.Texture.Slot = 0;
                AnimInfo.Texcoord.Slot = 0;
                AnimInfo.Node.Slot = 0;
                AnimInfo.Material.Group = Model.AnimationGroups.Material[index];
                AnimInfo.Texture.Group = Model.AnimationGroups.Texture[index];
                AnimInfo.Texcoord.Group = Model.AnimationGroups.Texcoord[index];
                AnimInfo.Node.Group = Model.AnimationGroups.Node[index];
                if (AnimInfo.Node.Group.Count > 0)
                {
                    AnimInfo.FrameCount[0] = AnimInfo.Node.Group.FrameCount;
                }
                else if (AnimInfo.Material.Group.Count > 0)
                {
                    AnimInfo.FrameCount[0] = AnimInfo.Material.Group.FrameCount;
                }
                else if (AnimInfo.Texture.Group.Count > 0)
                {
                    AnimInfo.FrameCount[0] = AnimInfo.Texture.Group.FrameCount;
                }
                else if (AnimInfo.Texcoord.Group.Count > 0)
                {
                    AnimInfo.FrameCount[0] = AnimInfo.Texcoord.Group.FrameCount;
                }
                AnimInfo.Frame[0] = animFlags.TestFlag(AnimFlags.Reverse) ? AnimInfo.FrameCount[0] - 1 : 0;
            }
            else
            {
                AnimInfo.Material.Group = null;
                AnimInfo.Texture.Group = null;
                AnimInfo.Texcoord.Group = null;
                AnimInfo.Node.Group = null;
            }
        }

        public void SetAnimation(int index, int slot, SetFlags setFlags, AnimFlags animFlags = AnimFlags.None)
        {
            if (Model.AnimationGroups.Any && index >= 0)
            {
                AnimInfo.Step[slot] = 1;
                AnimInfo.Flags[slot] = animFlags;
                AnimInfo.PrevIndex[slot] = AnimInfo.Index[slot];
                AnimInfo.Index[slot] = index;
                if (setFlags.TestFlag(SetFlags.Material))
                {
                    AnimInfo.Material.Slot = slot;
                    AnimInfo.Material.Group = Model.AnimationGroups.Material[index];
                    if (AnimInfo.Material.Group.Count > 0)
                    {
                        AnimInfo.FrameCount[slot] = AnimInfo.Material.Group.FrameCount;
                    }
                }
                if (setFlags.TestFlag(SetFlags.Texcoord))
                {
                    AnimInfo.Texcoord.Slot = slot;
                    AnimInfo.Texcoord.Group = Model.AnimationGroups.Texcoord[index];
                    if (AnimInfo.Texcoord.Group.Count > 0)
                    {
                        AnimInfo.FrameCount[slot] = AnimInfo.Texcoord.Group.FrameCount;
                    }
                }
                if (setFlags.TestFlag(SetFlags.Texture))
                {
                    AnimInfo.Texture.Slot = slot;
                    AnimInfo.Texture.Group = Model.AnimationGroups.Texture[index];
                    if (AnimInfo.Texture.Group.Count > 0)
                    {
                        AnimInfo.FrameCount[slot] = AnimInfo.Texture.Group.FrameCount;
                    }
                }
                if (setFlags.TestFlag(SetFlags.Node))
                {
                    AnimInfo.Node.Slot = slot;
                    AnimInfo.Node.Group = Model.AnimationGroups.Node[index];
                    if (AnimInfo.Node.Group.Count > 0)
                    {
                        AnimInfo.FrameCount[slot] = AnimInfo.Node.Group.FrameCount;
                    }
                }
                AnimInfo.Frame[slot] = animFlags.TestFlag(AnimFlags.Reverse) ? AnimInfo.FrameCount[slot] - 1 : 0;
            }
            else
            {
                AnimInfo.Material.Group = null;
                AnimInfo.Texture.Group = null;
                AnimInfo.Texcoord.Group = null;
                AnimInfo.Node.Group = null;
            }
        }

        public void UpdateAnimFrames()
        {
            if (AnimInfo.Node.Slot == 0 || AnimInfo.Material.Slot == 0 || AnimInfo.Texcoord.Slot == 0 || AnimInfo.Texture.Slot == 0)
            {
                UpdateAnimFrames(slot: 0);
            }
            if (AnimInfo.Node.Slot == 1 || AnimInfo.Material.Slot == 1 || AnimInfo.Texcoord.Slot == 1 || AnimInfo.Texture.Slot == 1)
            {
                UpdateAnimFrames(slot: 1);
            }
        }

        private void UpdateAnimFrames(int slot)
        {
            AnimFlags flags = AnimInfo.Flags[slot];
            int frame = AnimInfo.Frame[slot];
            int step = AnimInfo.Step[slot];
            int frameCount = AnimInfo.FrameCount[slot];
            if (!flags.TestFlag(AnimFlags.Paused) && !flags.TestFlag(AnimFlags.Ended))
            {
                if (flags.TestFlag(AnimFlags.PingPong))
                {
                    if (flags.TestFlag(AnimFlags.Reverse))
                    {
                        if (frame <= step)
                        {
                            AnimInfo.Frame[slot] = step - frame;
                            AnimInfo.Flags[slot] ^= AnimFlags.Reverse;
                        }
                        else
                        {
                            AnimInfo.Frame[slot] = frame - step;
                        }
                    }
                    else
                    {
                        frame += step;
                        AnimInfo.Frame[slot] = frame;
                        if (frame >= frameCount - 1)
                        {
                            AnimInfo.Frame[slot] = 2 * frameCount - frame - 2;
                            AnimInfo.Flags[slot] ^= AnimFlags.Reverse;
                        }
                    }
                }
                else if (flags.TestFlag(AnimFlags.Reverse))
                {
                    if (frame > step)
                    {
                        AnimInfo.Frame[slot] = frame - step;
                    }
                    else if (flags.TestFlag(AnimFlags.NoLoop))
                    {
                        AnimInfo.Frame[slot] = 0;
                        AnimInfo.Flags[slot] |= AnimFlags.Ended;
                    }
                    else if (frame == step)
                    {
                        AnimInfo.Frame[slot] = 0;
                    }
                    else
                    {
                        AnimInfo.Frame[slot] = frameCount - (step - frame);
                    }
                }
                else
                {
                    frame += step;
                    AnimInfo.Frame[slot] = frame;
                    if (frame >= frameCount - 1)
                    {
                        if (flags.TestFlag(AnimFlags.NoLoop))
                        {
                            AnimInfo.Frame[slot] = frameCount - 1;
                            AnimInfo.Flags[slot] |= AnimFlags.Ended;
                        }
                        else if (frame >= frameCount)
                        {
                            AnimInfo.Frame[slot] = frame - frameCount;
                        }
                    }
                }
            }
        }

        // viewer manipulation only
        public void SetNodeAnim(int index)
        {
            if (index <= -1 || index >= Model.AnimationGroups.Node.Count)
            {
                AnimInfo.Index[AnimInfo.Node.Slot] = -1;
                AnimInfo.Node.Group = null;
            }
            else
            {
                SetAnimation(index, AnimInfo.Node.Slot, SetFlags.Node);
            }
        }

        public void SetMaterialAnim(int index)
        {
            if (index <= -1 || index >= Model.AnimationGroups.Material.Count)
            {
                AnimInfo.Index[AnimInfo.Material.Slot] = -1;
                AnimInfo.Material.Group = null;
            }
            else
            {
                SetAnimation(index, AnimInfo.Material.Slot, SetFlags.Material);
            }
        }
    }

    public class AnimationGroups
    {
        public bool Any { get; }
        public IReadOnlyList<NodeAnimationGroup> Node { get; }
        public IReadOnlyList<MaterialAnimationGroup> Material { get; }
        public IReadOnlyList<TexcoordAnimationGroup> Texcoord { get; }
        public IReadOnlyList<TextureAnimationGroup> Texture { get; }
        public AnimationOffsets Offsets { get; }

        public AnimationGroups(AnimationResults animations)
        {
            Node = animations.NodeAnimationGroups;
            Material = animations.MaterialAnimationGroups;
            Texcoord = animations.TexcoordAnimationGroups;
            Texture = animations.TextureAnimationGroups;
            Any = Node.Count > 0 || Material.Count > 0 || Texcoord.Count > 0 || Texture.Count > 0;
            Offsets = new AnimationOffsets(animations);
            Debug.Assert(Offsets.Node.Count >= Node.Count);
            Debug.Assert(Offsets.Material.Count >= Material.Count);
            Debug.Assert(Offsets.Texcoord.Count >= Texcoord.Count);
            Debug.Assert(Offsets.Texture.Count >= Texture.Count);
        }
    }

    public class AnimationOffsets
    {
        public IReadOnlyList<uint> Node { get; }
        public IReadOnlyList<uint> Material { get; }
        public IReadOnlyList<uint> Texcoord { get; }
        public IReadOnlyList<uint> Texture { get; }

        public AnimationOffsets(AnimationResults animations)
        {
            Node = animations.NodeGroupOffsets;
            Material = animations.MaterialGroupOffsets;
            Texcoord = animations.TexcoordGroupOffsets;
            Texture = animations.TextureGroupOffsets;
        }
    }

    [Flags]
    public enum AnimFlags : ushort
    {
        None = 0x0,
        PingPong = 0x1,
        Reverse = 0x2,
        Paused = 0x4,
        NoLoop = 0x8,
        Ended = 0x10
    }

    [Flags]
    public enum SetFlags : ushort
    {
        None = 0x0,
        Node = 0x2,
        Unused = 0x4, // presumably
        Material = 0x8,
        Texcoord = 0x10,
        Texture = 0x20,
        All = Node | Unused | Material | Texcoord | Texture
    }

    public class AnimationInfo
    {
        public int[] Index { get; } = new int[2] { -1, -1 };
        public int[] PrevIndex { get; } = new int[2] { -1, -1 };
        public int[] Frame { get; } = new int[2] { 0, 0 };
        public int[] FrameCount { get; } = new int[2] { 0, 0 };
        public AnimFlags[] Flags { get; } = new AnimFlags[2] { AnimFlags.None, AnimFlags.None };
        public int[] Step { get; } = new int[2] { 1, 1 };
        public NodeAnimationInfo Node { get; } = new NodeAnimationInfo();
        public MaterialAnimationInfo Material { get; } = new MaterialAnimationInfo();
        public TexcoordAnimationInfo Texcoord { get; } = new TexcoordAnimationInfo();
        public TextureAnimationInfo Texture { get; } = new TextureAnimationInfo();
        public int NodeFrame => Frame[Node.Slot];
        public int MaterialFrame => Frame[Material.Slot];
        public int TextureFrame => Frame[Texture.Slot];
        public int TexcoordFrame => Frame[Texcoord.Slot];
        public int NodeIndex => Index[Node.Slot];
        public int MaterialIndex => Index[Material.Slot];
        public int TextureIndex => Index[Texture.Slot];
        public int TexcoordIndex => Index[Texcoord.Slot];
    }

    // none of these setters should be called outside of ModelInstance
    public class NodeAnimationInfo
    {
        public int Slot { get; set; }
        public NodeAnimationGroup? Group { get; set; }
    }

    public class MaterialAnimationInfo
    {
        public int Slot { get; set; }
        public MaterialAnimationGroup? Group { get; set; }
    }

    public class TexcoordAnimationInfo
    {
        public int Slot { get; set; }
        public TexcoordAnimationGroup? Group { get; set; }
    }

    public class TextureAnimationInfo
    {
        public int Slot { get; set; }
        public TextureAnimationGroup? Group { get; set; }
    }

    public class Model
    {
        private static int _nextId = 0;
        public int Id { get; } = System.Threading.Interlocked.Increment(ref _nextId) - 1; // (models are read on workers too: no two alike)

        public string Name { get; }
        public bool FirstHunt { get; }
        public Header Header { get; }
        public IReadOnlyList<Node> Nodes { get; }
        private readonly Node[] _nodes; // recomp: the same nodes, for the walks below that run on every draw
        public IReadOnlyList<Mesh> Meshes { get; }
        public IReadOnlyList<Material> Materials { get; }
        public IReadOnlyList<DisplayList> DisplayLists { get; }
        public IReadOnlyList<Matrix4> TextureMatrices { get; }
        public IReadOnlyList<IReadOnlyList<RenderInstruction>> RenderInstructionLists { get; } // count and order match dlists
        public IReadOnlyList<Recolor> Recolors { get; }
        public IReadOnlyList<int> NodeMatrixIds { get; }
        private readonly float[] _matrixStackValues;
        public IReadOnlyList<float> MatrixStackValues => _matrixStackValues;
        public AnimationGroups AnimationGroups { get; }

        public IReadOnlyList<RawNode> RawNodes { get; }
        public IReadOnlyList<Vector3Fx> NodePos { get; }
        public IReadOnlyList<Vector3Fx> NodeInitPos { get; }
        public IReadOnlyList<int> NodePosCounts { get; }
        public IReadOnlyList<Fixed> NodePosScales { get; }

        public Vector3 Scale { get; }

        // recomp: what the meshes and materials were made from (HostCopy), and what this model's node maps are kept under
        // (NodeAnimationGroup.NodeMap: a copy has the same nodes, so it shares the first one's)
        private readonly IReadOnlyList<RawMesh> _rawMeshes;
        private readonly IReadOnlyList<RawMaterial> _rawMaterials;
        internal object NodeKey { get; private set; }

        // recomp: another copy of this model as it was loaded, for work that poses it apart from the scene's: its own nodes,
        // meshes, materials and matrix stack, and the same textures, display lists and animations (none change after loading)
        public Model HostCopy()
        {
            return new Model(Name, FirstHunt, Header, RawNodes, _rawMeshes, _rawMaterials, DisplayLists, RenderInstructionLists,
                AnimationGroups, TextureMatrices, Recolors, NodeMatrixIds, NodePos, NodeInitPos, NodePosCounts, NodePosScales)
            {
                NodeKey = NodeKey
            };
        }

        public Model(string name, bool firstHunt, Header header, IEnumerable<RawNode> nodes, IEnumerable<RawMesh> meshes,
            IEnumerable<RawMaterial> materials, IReadOnlyList<DisplayList> dlists,
            IReadOnlyList<IReadOnlyList<RenderInstruction>> renderInstructions, AnimationResults animations,
            IReadOnlyList<Matrix4> textureMatrices, IReadOnlyList<Recolor> recolors, IReadOnlyList<int> nodeWeights,
            IReadOnlyList<Vector3Fx> nodePos, IReadOnlyList<Vector3Fx> nodeInitPos, IReadOnlyList<int> posCounts, IReadOnlyList<Fixed> posScales)
            : this(name, firstHunt, header, nodes, meshes, materials, dlists, renderInstructions, new AnimationGroups(animations),
                textureMatrices, recolors, nodeWeights, nodePos, nodeInitPos, posCounts, posScales)
        {
        }

        private Model(string name, bool firstHunt, Header header, IEnumerable<RawNode> nodes, IEnumerable<RawMesh> meshes,
            IEnumerable<RawMaterial> materials, IReadOnlyList<DisplayList> dlists,
            IReadOnlyList<IReadOnlyList<RenderInstruction>> renderInstructions, AnimationGroups animations,
            IReadOnlyList<Matrix4> textureMatrices, IReadOnlyList<Recolor> recolors, IReadOnlyList<int> nodeWeights,
            IReadOnlyList<Vector3Fx> nodePos, IReadOnlyList<Vector3Fx> nodeInitPos, IReadOnlyList<int> posCounts, IReadOnlyList<Fixed> posScales)
        {
            NodeKey = this;
            _rawMeshes = meshes as IReadOnlyList<RawMesh> ?? meshes.ToArray();
            _rawMaterials = materials as IReadOnlyList<RawMaterial> ?? materials.ToArray();
            Name = name;
            FirstHunt = firstHunt;
            Header = header;
            Nodes = nodes.Select(n => new Node(n)).ToList();
            _nodes = Nodes.ToArray();
            RawNodes = nodes.ToList();
            NodePos = nodePos;
            NodeInitPos = nodeInitPos;
            NodePosCounts = posCounts;
            NodePosScales = posScales;
            Meshes = _rawMeshes.Select(m => new Mesh(m)).ToList();
            Materials = _rawMaterials.Select(m => new Material(m)).ToList();
            DisplayLists = dlists;
            RenderInstructionLists = renderInstructions;
            TextureMatrices = textureMatrices;
            Recolors = recolors;
            Debug.Assert(header.NodeWeightCount == nodeWeights.Count || name == "doubleDamage_img");
            Debug.Assert(nodeWeights.Count <= 31);
            NodeMatrixIds = nodeWeights;
            if (header.NodeWeightCount > 0)
            {
                _matrixStackValues = new float[header.NodeWeightCount * 16];
                for (int i = 0; i < header.NodeWeightCount; i++)
                {
                    SetMatrixStackValues(i, Matrix4.Identity);
                }
            }
            else
            {
                _matrixStackValues = Array.Empty<float>();
            }
            AnimationGroups = animations;
            float scale = Header.ScaleBase.FloatValue * (1 << (int)Header.ScaleFactor);
            Scale = new Vector3(scale, scale, scale);
        }

        // recomp: the per-scene state a scene writes on a cached model (node transforms and switches, mesh display lists,
        // material colours and texture bindings, the matrix stack), as parsed. Read keeps the hunters' models across
        // scenes (Read.ClearCache) and puts this back at each new scene, so a kept model starts where a fresh parse would
        private object[]? _parsedState;

        // a kept model's decoded textures (texture, palette, recolor), shared by the scenes that draw it headless
        // (Scene.BindTexture with CollectDrawItems: decoding them was the rest of the hunters' load); null = not kept
        public System.Collections.Concurrent.ConcurrentDictionary<(int, int, int), (ColorRgba[] Pixels, bool Opaque)>? HostPixels
            { get; private set; }

        public void SaveParsedState()
        {
            var state = new object[Nodes.Count + Meshes.Count + Materials.Count + 1];
            int i = 0;
            foreach (Node n in Nodes)
            {
                state[i++] = (n.Enabled, n.AnimIgnoreParent, n.AnimIgnoreChild, n.Scale, n.Angle, n.Position, n.Transform,
                    n.BeforeTransform, n.AfterTransform, n.Animation, n.RoomPartId, n.RoomPartActive, (float[])n.Bounds.Clone());
            }
            foreach (Mesh m in Meshes)
            {
                state[i++] = (m.ListId, m.Visible, m.PlaceholderColor, m.Selection);
            }
            foreach (Material t in Materials)
            {
                state[i++] = new object[] { t.Lighting, t.Alpha, t.CurrentAlpha, t.TextureBindingId, t.CurrentTextureId,
                    t.CurrentPaletteId, t.Diffuse, t.Ambient, t.CurrentDiffuse, t.CurrentAmbient, t.CurrentSpecular,
                    t.PolygonMode, t.RenderMode, t.AnimationFlags, t.TexgenMode, t.TexcoordAnimationId, t.MatrixId };
            }
            state[i] = _matrixStackValues.Clone();
            _parsedState = state;
            HostPixels ??= new();
        }

        public void RestoreParsedState()
        {
            object[]? state = _parsedState;
            if (state == null) return;
            int i = 0;
            foreach (Node n in Nodes)
            {
                var s = ((bool, bool, bool, Vector3, Vector3, Vector3, Matrix4, Matrix4?, Matrix4?, Matrix4, int, bool, float[]))state[i++];
                (n.Enabled, n.AnimIgnoreParent, n.AnimIgnoreChild, n.Scale, n.Angle, n.Position, n.Transform,
                    n.BeforeTransform, n.AfterTransform, n.Animation, n.RoomPartId, n.RoomPartActive) =
                    (s.Item1, s.Item2, s.Item3, s.Item4, s.Item5, s.Item6, s.Item7, s.Item8, s.Item9, s.Item10, s.Item11, s.Item12);
                Array.Copy(s.Item13, n.Bounds, n.Bounds.Length);
            }
            foreach (Mesh m in Meshes)
            {
                var s = ((int, bool, Vector4?, SelectionType))state[i++];
                (m.ListId, m.Visible, m.PlaceholderColor, m.Selection) = s;
            }
            foreach (Material t in Materials)
            {
                var s = (object[])state[i++];
                t.Lighting = (byte)s[0];
                t.Alpha = (byte)s[1];
                t.CurrentAlpha = (float)s[2];
                t.TextureBindingId = (int)s[3];
                t.CurrentTextureId = (int)s[4];
                t.CurrentPaletteId = (int)s[5];
                t.Diffuse = (ColorRgb)s[6];
                t.Ambient = (ColorRgb)s[7];
                t.CurrentDiffuse = (Vector3)s[8];
                t.CurrentAmbient = (Vector3)s[9];
                t.CurrentSpecular = (Vector3)s[10];
                t.PolygonMode = (PolygonMode)s[11];
                t.RenderMode = (RenderMode)s[12];
                t.AnimationFlags = (MatAnimFlags)s[13];
                t.TexgenMode = (TexgenMode)s[14];
                t.TexcoordAnimationId = (int)s[15];
                t.MatrixId = (int)s[16];
            }
            Array.Copy((float[])state[i], _matrixStackValues, _matrixStackValues.Length);
        }

        public void FilterNodes(int layerMask)
        {
            foreach (Node node in Nodes)
            {
                node.Enabled = true;
                if (!node.Name.StartsWith("_"))
                {
                    continue;
                }
                // todo: refactor this
                int flags = 0;
                // we actually have to step through 4 characters at a time rather than using Contains,
                // based on the game's behavior with e.g. "_ml_s010blocks", which is not visible in SP or MP;
                // while it presumably would be in SP since it contains "_s01", that isn't picked up
                for (int i = 0; node.Name.Length - i >= 4; i += 4)
                {
                    string chunk = node.Name.Substring(i, 4);
                    if (chunk.StartsWith("_s") && Int32.TryParse(chunk[2..], out int id))
                    {
                        flags = (int)((uint)flags & 0xC03F | (((uint)flags << 18 >> 24) | (uint)(1 << id)) << 6);
                    }
                    else if (chunk == "_ml0")
                    {
                        flags |= (int)NodeLayer.MultiplayerLod0;
                    }
                    else if (chunk == "_ml1")
                    {
                        flags |= (int)NodeLayer.MultiplayerLod1;
                    }
                    else if (chunk == "_mpu")
                    {
                        flags |= (int)NodeLayer.MultiplayerU;
                    }
                    else if (chunk == "_ctf")
                    {
                        flags |= (int)NodeLayer.CaptureTheFlag;
                    }
                }
                if ((flags & layerMask) == 0)
                {
                    node.Enabled = false;
                }
            }
        }

        public void ComputeNodeMatrices(int index)
        {
            if (_nodes.Length == 0 || index == -1)
            {
                return;
            }
            ComputeNodeMatrices(index, made: (byte)(MathF.HostDeterministic ? 2 : 1));
        }

        // recomp: a node's matrix is only made again when something it comes from was set (Node.RestMade): every model is
        // asked for these on every step, and hardly any node's own values ever change
        private void ComputeNodeMatrices(int index, byte made)
        {
            Node[] nodes = _nodes;
            for (int i = index; i != -1;)
            {
                Node node = nodes[i];
                bool kept = node.RestMade == made && node.TransformVersion == node.RestVersion;
                if (node.RestMade != made)
                {
                    // the scale division isn't done by the game, which is why transforms on room nodes don't work,
                    // which is probably why they're disabled. they can be reenabled with a switch in the viewer
                    var position = new Vector3(
                        node.Position.X / Scale.X,
                        node.Position.Y / Scale.Y,
                        node.Position.Z / Scale.Z
                    );
                    node.Rest = ComputeNodeTransforms(node.Scale, node.Angle, position);
                    node.RestMade = made;
                }
                if (node.ParentIndex == -1)
                {
                    if (!kept)
                    {
                        node.Transform = node.Rest;
                        node.RestVersion = node.TransformVersion;
                    }
                }
                else
                {
                    Node parent = nodes[node.ParentIndex];
                    if (!kept || node.RestParentVersion != parent.TransformVersion)
                    {
                        Matrix4.Mult(in node.Rest, in parent.TransformRef, out Matrix4 transform);
                        node.Transform = transform;
                        node.RestVersion = node.TransformVersion;
                        node.RestParentVersion = parent.TransformVersion;
                    }
                }
                if (node.ChildIndex != -1)
                {
                    ComputeNodeMatrices(node.ChildIndex, made);
                }
                i = node.NextIndex;
            }
        }

        // todo: rename/relocate (and now also deduplicate)
        private Matrix4 ComputeNodeTransforms(Vector3 scale, Vector3 angle, Vector3 position)
        {
            MathF.SinAndCos(angle.X, out float sinAx, out float cosAx);
            MathF.SinAndCos(angle.Y, out float sinAy, out float cosAy);
            MathF.SinAndCos(angle.Z, out float sinAz, out float cosAz);

            float v18 = cosAx * cosAz;
            float v19 = cosAx * sinAz;
            float v20 = cosAx * cosAy;

            float v22 = sinAx * sinAy;

            float v17 = v19 * sinAy;

            Matrix4 transform = default;

            transform.M11 = scale.X * cosAy * cosAz;
            transform.M12 = scale.X * cosAy * sinAz;
            transform.M13 = scale.X * -sinAy;

            transform.M21 = scale.Y * ((v22 * cosAz) - v19);
            transform.M22 = scale.Y * ((v22 * sinAz) + v18);
            transform.M23 = scale.Y * sinAx * cosAy;

            transform.M31 = scale.Z * (v18 * sinAy + sinAx * sinAz);
            transform.M32 = scale.Z * (v17 + (v19 * sinAy) - (sinAx * cosAz));
            transform.M33 = scale.Z * v20;

            transform.M41 = position.X;
            transform.M42 = position.Y;
            transform.M43 = position.Z;

            transform.M14 = 0;
            transform.M24 = 0;
            transform.M34 = 0;
            transform.M44 = 1;

            return transform;
        }

        public void AnimateNodes(int index, bool useNodeTransform, Matrix4 parentTansform, Vector3 scale, AnimationInfo info)
        {
            AnimateNodes(index, useNodeTransform, in parentTansform, in scale, info, childrenFirst: true);
        }

        // todo: merge this into one that works for everything
        public void AnimateNodes2(int index, bool useNodeTransform, Matrix4 parentTansform, Vector3 scale, AnimationInfo info)
        {
            AnimateNodes(index, useNodeTransform, in parentTansform, in scale, info, childrenFirst: false);
        }

        private void AnimateNodes(int index, bool useNodeTransform, in Matrix4 parentTansform, in Vector3 scale, AnimationInfo info,
            bool childrenFirst)
        {
            NodeAnimationGroup? group = info.Node.Group;
            int[]? map = group?.NodeMap(this);
            int frame = group != null ? info.NodeFrame : 0;
            // what every node with no transform of its own ends up with
            Matrix4.Mult(in Matrix4.Identity, in parentTansform, out Matrix4 plain);
            AnimateNodes(index, useNodeTransform, in parentTansform, in plain, in scale, group, map, frame, childrenFirst);
        }

        // childrenFirst: a node's children come before its Before/AfterTransform (AnimateNodes), or after (AnimateNodes2)
        private void AnimateNodes(int index, bool useNodeTransform, in Matrix4 parentTansform, in Matrix4 plain, in Vector3 scale,
            NodeAnimationGroup? group, int[]? map, int frame, bool childrenFirst)
        {
            Node[] nodes = _nodes;
            for (int i = index; i != -1;)
            {
                Node node = nodes[i];
                ref Matrix4 animation = ref node.AnimationRef;
                int played = map != null ? map[i] : -1;
                if (played >= 0)
                {
                    AnimateNode(group!, in group!.Table[played], in scale, frame, out animation);
                    if (node.ParentIndex != -1 && !node.AnimIgnoreParent)
                    {
                        Matrix4.Mult(in animation, in nodes[node.ParentIndex].AnimationRef, out animation);
                    }
                }
                else if (useNodeTransform)
                {
                    animation = node.TransformRef;
                }
                else
                {
                    animation = Matrix4.Identity;
                }
                if (childrenFirst && node.ChildIndex != -1 && !node.AnimIgnoreChild)
                {
                    AnimateNodes(node.ChildIndex, useNodeTransform, in parentTansform, in plain, in scale, group, map, frame, childrenFirst);
                }
                bool changed = false;
                if (node.AfterTransform.HasValue)
                {
                    animation = node.AfterTransform.Value * animation * parentTansform;
                    changed = true;
                }
                else if (node.BeforeTransform.HasValue)
                {
                    animation = animation * parentTansform * node.BeforeTransform.Value;
                    changed = true;
                }
                if (!childrenFirst && node.ChildIndex != -1 && !node.AnimIgnoreChild)
                {
                    AnimateNodes(node.ChildIndex, useNodeTransform, in parentTansform, in plain, in scale, group, map, frame, childrenFirst);
                }
                if (played < 0 && !useNodeTransform && !changed)
                {
                    animation = plain;
                }
                else
                {
                    Matrix4.Mult(in animation, in parentTansform, out animation);
                }
                i = node.NextIndex;
            }
        }

        private static void AnimateNode(NodeAnimationGroup group, in NodeAnimation animation, in Vector3 modelScale, int currentFrame,
            out Matrix4 result)
        {
            float[] scales = group.Scales;
            float[] rotations = group.Rotations;
            float[] translations = group.Translations;
            int frameCount = group.FrameCount;
            float scaleX = Interpolate(scales, animation.ScaleLutIndexX, currentFrame,
                animation.ScaleBlendX, animation.ScaleLutLengthX, frameCount);
            float scaleY = Interpolate(scales, animation.ScaleLutIndexY, currentFrame,
                animation.ScaleBlendY, animation.ScaleLutLengthY, frameCount);
            float scaleZ = Interpolate(scales, animation.ScaleLutIndexZ, currentFrame,
                animation.ScaleBlendZ, animation.ScaleLutLengthZ, frameCount);
            float rotateX = Interpolate(rotations, animation.RotateLutIndexX, currentFrame,
                animation.RotateBlendX, animation.RotateLutLengthX, frameCount, isRotation: true);
            float rotateY = Interpolate(rotations, animation.RotateLutIndexY, currentFrame,
                animation.RotateBlendY, animation.RotateLutLengthY, frameCount, isRotation: true);
            float rotateZ = Interpolate(rotations, animation.RotateLutIndexZ, currentFrame,
                animation.RotateBlendZ, animation.RotateLutLengthZ, frameCount, isRotation: true);
            float moveX = Interpolate(translations, animation.TranslateLutIndexX, currentFrame,
                animation.TranslateBlendX, animation.TranslateLutLengthX, frameCount) / modelScale.X;
            float moveY = Interpolate(translations, animation.TranslateLutIndexY, currentFrame,
                animation.TranslateBlendY, animation.TranslateLutLengthY, frameCount) / modelScale.Y;
            float moveZ = Interpolate(translations, animation.TranslateLutIndexZ, currentFrame,
                animation.TranslateBlendZ, animation.TranslateLutLengthZ, frameCount) / modelScale.Z;
            if (!(scaleX > 0 && scaleY > 0 && scaleZ > 0
                && Single.IsFinite(scaleX + scaleY + scaleZ + rotateX + rotateY + rotateZ + moveX + moveY + moveZ)))
            {
                var nodeMatrix = Matrix4.CreateTranslation(moveX, moveY, moveZ);
                nodeMatrix = DetMatrix.CreateRotationX(rotateX) * DetMatrix.CreateRotationY(rotateY) * DetMatrix.CreateRotationZ(rotateZ) * nodeMatrix;
                result = Matrix4.CreateScale(scaleX, scaleY, scaleZ) * nodeMatrix;
                return;
            }
            // recomp: scale x rotation X x Y x Z x translation written out, without the products by 0 and 1 (four whole
            // matrix products a node otherwise). The same floats to the last bit: the terms left out only ever add a zero,
            // and the + 0f turns a -0 into the +0 those sums end in
            MathF.SinAndCos(rotateX, out float sinX, out float cosX);
            MathF.SinAndCos(rotateY, out float sinY, out float cosY);
            MathF.SinAndCos(rotateZ, out float sinZ, out float cosZ);
            float sinXsinY = sinX * sinY, cosXsinY = cosX * sinY;
            result.Row0.X = scaleX * (cosY * cosZ) + 0f;
            result.Row0.Y = scaleX * (cosY * sinZ) + 0f;
            result.Row0.Z = scaleX * -sinY + 0f;
            result.Row0.W = 0;
            result.Row1.X = scaleY * (sinXsinY * cosZ + cosX * -sinZ) + 0f;
            result.Row1.Y = scaleY * (sinXsinY * sinZ + cosX * cosZ) + 0f;
            result.Row1.Z = scaleY * (sinX * cosY) + 0f;
            result.Row1.W = 0;
            result.Row2.X = scaleZ * (cosXsinY * cosZ + -sinX * -sinZ) + 0f;
            result.Row2.Y = scaleZ * (cosXsinY * sinZ + -sinX * cosZ) + 0f;
            result.Row2.Z = scaleZ * (cosX * cosY) + 0f;
            result.Row2.W = 0;
            result.Row3.X = moveX + 0f;
            result.Row3.Y = moveY + 0f;
            result.Row3.Z = moveZ + 0f;
            result.Row3.W = 1;
        }

        public void AnimateMaterials(AnimationInfo info)
        {
            for (int i = 0; i < Materials.Count; i++)
            {
                Material material = Materials[i];
                material.CurrentDiffuse = material.Diffuse / 31.0f;
                material.CurrentAmbient = material.Ambient / 31.0f;
                material.CurrentSpecular = material.Specular / 31.0f;
                material.CurrentAlpha = material.Alpha / 31.0f;
                MaterialAnimationGroup? group = info.Material.Group;
                if (group != null && group.Animations.TryGetValue(material.Name, out MaterialAnimation animation))
                {
                    int currentFrame = info.MaterialFrame;
                    if (!material.AnimationFlags.TestFlag(MatAnimFlags.DisableColor))
                    {
                        float diffuseR = InterpolateAnimation(group.Colors, animation.DiffuseLutIndexR, currentFrame,
                            animation.DiffuseBlendR, animation.DiffuseLutLengthR, group.FrameCount);
                        float diffuseG = InterpolateAnimation(group.Colors, animation.DiffuseLutIndexG, currentFrame,
                            animation.DiffuseBlendG, animation.DiffuseLutLengthG, group.FrameCount);
                        float diffuseB = InterpolateAnimation(group.Colors, animation.DiffuseLutIndexB, currentFrame,
                            animation.DiffuseBlendB, animation.DiffuseLutLengthB, group.FrameCount);
                        float ambientR = InterpolateAnimation(group.Colors, animation.AmbientLutIndexR, currentFrame,
                            animation.AmbientBlendR, animation.AmbientLutLengthR, group.FrameCount);
                        float ambientG = InterpolateAnimation(group.Colors, animation.AmbientLutIndexG, currentFrame,
                            animation.AmbientBlendG, animation.AmbientLutLengthG, group.FrameCount);
                        float ambientB = InterpolateAnimation(group.Colors, animation.AmbientLutIndexB, currentFrame,
                            animation.AmbientBlendB, animation.AmbientLutLengthB, group.FrameCount);
                        float specularR = InterpolateAnimation(group.Colors, animation.SpecularLutIndexR, currentFrame,
                            animation.SpecularBlendR, animation.SpecularLutLengthR, group.FrameCount);
                        float specularG = InterpolateAnimation(group.Colors, animation.SpecularLutIndexG, currentFrame,
                            animation.SpecularBlendG, animation.SpecularLutLengthG, group.FrameCount);
                        float specularB = InterpolateAnimation(group.Colors, animation.SpecularLutIndexB, currentFrame,
                            animation.SpecularBlendB, animation.SpecularLutLengthB, group.FrameCount);
                        material.CurrentDiffuse = new Vector3(diffuseR / 31.0f, diffuseG / 31.0f, diffuseB / 31.0f);
                        material.CurrentAmbient = new Vector3(ambientR / 31.0f, ambientG / 31.0f, ambientB / 31.0f);
                        material.CurrentSpecular = new Vector3(specularR / 31.0f, specularG / 31.0f, specularB / 31.0f);
                    }
                    if (!material.AnimationFlags.TestFlag(MatAnimFlags.DisableAlpha))
                    {
                        material.CurrentAlpha = InterpolateAnimation(group.Colors, animation.AlphaLutIndex, currentFrame,
                            animation.AlphaBlend, animation.AlphaLutLength, group.FrameCount) / 31.0f;
                    }
                }
            }
        }

        public Matrix4 AnimateTexcoords(TexcoordAnimationGroup group, TexcoordAnimation animation, int currentFrame)
        {
            float scaleS = InterpolateAnimation(group.Scales, animation.ScaleLutIndexS, currentFrame,
                animation.ScaleBlendS, animation.ScaleLutLengthS, group.FrameCount);
            float scaleT = InterpolateAnimation(group.Scales, animation.ScaleLutIndexT, currentFrame,
                animation.ScaleBlendT, animation.ScaleLutLengthT, group.FrameCount);
            float rotate = InterpolateAnimation(group.Rotations, animation.RotateLutIndexZ, currentFrame,
                animation.RotateBlendZ, animation.RotateLutLengthZ, group.FrameCount, isRotation: true);
            float translateS = InterpolateAnimation(group.Translations, animation.TranslateLutIndexS, currentFrame,
                animation.TranslateBlendS, animation.TranslateLutLengthS, group.FrameCount);
            float translateT = InterpolateAnimation(group.Translations, animation.TranslateLutIndexT, currentFrame,
                animation.TranslateBlendT, animation.TranslateLutLengthT, group.FrameCount);
            var textureMatrix = Matrix4.CreateTranslation(translateS, translateT, 0.0f);
            if (rotate != 0)
            {
                textureMatrix = Matrix4.CreateTranslation(0.5f, 0.5f, 0.0f) * textureMatrix;
                textureMatrix = DetMatrix.CreateRotationZ(rotate) * textureMatrix;
                textureMatrix = Matrix4.CreateTranslation(-0.5f, -0.5f, 0.0f) * textureMatrix;
            }
            textureMatrix = Matrix4.CreateScale(scaleS, scaleT, 1) * textureMatrix;
            return textureMatrix;
        }

        public void AnimateTextures(AnimationInfo info)
        {
            for (int i = 0; i < Materials.Count; i++)
            {
                Material material = Materials[i];
                material.CurrentTextureId = material.TextureId;
                material.CurrentPaletteId = material.PaletteId;
                TextureAnimationGroup? group = info.Texture.Group;
                if (group != null && group.Animations.TryGetValue(material.Name, out TextureAnimation animation))
                {
                    for (int j = animation.StartIndex; j < animation.StartIndex + animation.Count; j++)
                    {
                        if (group.FrameIndices[j] == info.TextureFrame)
                        {
                            material.CurrentTextureId = group.TextureIds[j];
                            material.CurrentPaletteId = group.PaletteIds[j];
                            break;
                        }
                    }
                }
            }
        }

        public float InterpolateAnimation(float[] values, int start, int frame, int blend, int lutLength, int frameCount,
            bool isRotation = false)
        {
            return Interpolate(values, start, frame, blend, lutLength, frameCount, isRotation);
        }

        private static float Interpolate(float[] values, int start, int frame, int blend, int lutLength, int frameCount,
            bool isRotation = false)
        {
            if (lutLength == 1)
            {
                return values[start];
            }
            if (blend == 1)
            {
                return values[start + frame];
            }
            int limit = (frameCount - 1) >> (blend >> 1) << (blend >> 1);
            if (frame >= limit)
            {
                return values[start + lutLength - (frameCount - limit - (frame - limit))];
            }
            int index = Math.DivRem(frame, blend, out int remainder);
            if (remainder == 0)
            {
                return values[start + index];
            }
            float first = values[start + index];
            float second = values[start + index + 1];
            if (isRotation)
            {
                if (first - second > MathF.PI)
                {
                    second += MathF.PI * 2f;
                }
                else if (first - second < -MathF.PI)
                {
                    first += MathF.PI * 2f;
                }
            }
            float factor = 1.0f / blend * remainder;
            return first + (second - first) * factor;
        }

        public void UpdateMatrixStack()
        {
            for (int i = 0; i < NodeMatrixIds.Count; i++)
            {
                Node node = _nodes[NodeMatrixIds[i]];
                if (node.BillboardMode == BillboardMode.Sphere || node.BillboardMode == BillboardMode.Cylinder)
                {
                    SetMatrixStackValues(i, node.Animation.ClearRotation());
                }
                else
                {
                    SetMatrixStackValues(i, in node.AnimationRef);
                }
            }
        }

        private void SetMatrixStackValues(int index, in Matrix4 matrix)
        {
            // (a Matrix4 is its 16 floats in this order)
            System.Runtime.InteropServices.MemoryMarshal.Cast<float, Matrix4>(_matrixStackValues.AsSpan())[index] = matrix;
        }

        public bool NodeParentsEnabled(Node node)
        {
            int parentIndex = node.ParentIndex;
            while (parentIndex != -1)
            {
                Node parent = Nodes[parentIndex];
                if (!parent.Enabled)
                {
                    return false;
                }
                parentIndex = parent.ParentIndex;
            }
            return true;
        }

        public Node? GetNodeByName(string name)
        {
            for (int i = 0; i < Nodes.Count; i++)
            {
                Node node = Nodes[i];
                if (node.Name == name)
                {
                    return node;
                }
            }
            return null;
        }

        public int GetNodeIndexByName(string name)
        {
            for (int i = 0; i < Nodes.Count; i++)
            {
                Node node = Nodes[i];
                if (node.Name == name)
                {
                    return i;
                }
            }
            return -1;
        }

        public Material? GetMaterialByName(string name)
        {
            for (int i = 0; i < Materials.Count; i++)
            {
                Material material = Materials[i];
                if (material.Name == name)
                {
                    return material;
                }
            }
            return null;
        }

        public IReadOnlyList<ColorRgba> GetPixels(int textureId, int paletteId, int recolorId)
        {
            Recolor recolor = Recolors[recolorId];
            if (textureId < 0 || textureId >= recolor.TextureData.Count)
            {
                throw new ArgumentException(nameof(textureId));
            }
            return DecodePixels(recolor, textureId, paletteId);
        }

        // recomp: a texture's pixels in an array of the known size, its lists read once (not per pixel)
        internal static ColorRgba[] DecodePixels(Recolor recolor, int textureId, int paletteId)
        {
            ReadOnlySpan<TextureData> data = SpanOf(recolor.TextureData[textureId]);
            var pixels = new ColorRgba[data.Length];
            if (recolor.Textures[textureId].Format == TextureFormat.DirectRgb)
            {
                for (int i = 0; i < pixels.Length; i++)
                {
                    pixels[i] = new ColorRgba(data[i].Data, data[i].Alpha);
                }
                return pixels;
            }
            if (paletteId < 0 || paletteId >= recolor.PaletteData.Count)
            {
                throw new ArgumentException(nameof(paletteId));
            }
            ReadOnlySpan<PaletteData> palette = SpanOf(recolor.PaletteData[paletteId]);
            Span<ColorRgba> colors = stackalloc ColorRgba[256];
            int known = Math.Min(palette.Length, colors.Length);
            for (int i = 0; i < known; i++)
            {
                colors[i] = new ColorRgba(palette[i].Data);
            }
            for (int i = 0; i < pixels.Length; i++)
            {
                uint index = data[i].Data;
                if (index >= (uint)known)
                {
                    throw new ArgumentOutOfRangeException(nameof(textureId)); // (as reading the palette past its end)
                }
                pixels[i] = colors[(int)index].WithAlpha(data[i].Alpha);
            }
            return pixels;
        }

        private static ReadOnlySpan<T> SpanOf<T>(IReadOnlyList<T> list)
        {
            return list switch
            {
                List<T> l => CollectionsMarshal.AsSpan(l),
                T[] a => a,
                _ => list.ToArray()
            };
        }
    }

    public class Recolor
    {
        public string Name { get; }
        public IReadOnlyList<Texture> Textures { get; }
        public IReadOnlyList<Palette> Palettes { get; }
        public IReadOnlyList<IReadOnlyList<TextureData>> TextureData { get; }
        public IReadOnlyList<IReadOnlyList<PaletteData>> PaletteData { get; }

        public Recolor(string name, IReadOnlyList<Texture> textures, IReadOnlyList<Palette> palettes,
            IReadOnlyList<IReadOnlyList<TextureData>> textureData, IReadOnlyList<IReadOnlyList<PaletteData>> paletteData)
        {
            ThrowIfInvalidEnums(textures);
            Name = name;
            Textures = textures;
            Palettes = palettes;
            TextureData = textureData;
            PaletteData = paletteData;
            Debug.Assert(Textures.Count == TextureData.Count);
            Debug.Assert(Palettes.Count == PaletteData.Count);
        }

        public IReadOnlyList<ColorRgba> GetPixels(int textureId, int palettteId)
        {
            if (textureId < 0 || textureId >= TextureData.Count)
            {
                throw new ArgumentException(nameof(textureId));
            }
            return Model.DecodePixels(this, textureId, palettteId);
        }

        public IReadOnlyList<ColorRgba> GetPalettePixels(int palettteId)
        {
            if (palettteId < 0 || palettteId >= PaletteData.Count)
            {
                throw new ArgumentException(nameof(palettteId));
            }
            var pixels = new List<ColorRgba>();
            foreach (PaletteData paletteData in PaletteData[palettteId])
            {
                pixels.Add(ColorFromShort(paletteData.Data, 255));
            }
            return pixels;
        }

        // todo: just return float color early
        private ColorRgba ColorFromShort(uint value, byte alpha)
        {
            byte red = (byte)MathF.Round(((value >> 0) & 0x1F) / 31f * 255f);
            byte green = (byte)MathF.Round(((value >> 5) & 0x1F) / 31f * 255f);
            byte blue = (byte)MathF.Round(((value >> 10) & 0x1F) / 31f * 255f);
            return new ColorRgba(red, green, blue, alpha);
        }

        private static void ThrowIfInvalidEnums(IEnumerable<Texture> textures)
        {
            foreach (Texture texture in textures)
            {
                if (texture.Format is not (TextureFormat.Palette2Bit or TextureFormat.Palette4Bit or TextureFormat.Palette8Bit
                    or TextureFormat.PaletteA5I3 or TextureFormat.DirectRgb or TextureFormat.PaletteA3I5))
                {
                    throw new ProgramException($"Invalid texture format {texture.Format}.");
                }
            }
        }
    }
}
