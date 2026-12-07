using System.Collections.Generic;
using MphRead.Formats;
using MphRead.Formats.Collision;
using OpenTK.Mathematics;

namespace MphRead.Entities
{
    // recomp (HostBotHazardEscape, MatchSettings.BotHazardEscape; replays before format 101 play without it): bots get off
    // a floor that hurts them (owner 2026-12-01: Trace stood in Monitor Station's lava against a platform until it died, and
    // sat in Shooting Gallery's Dark Water as an invisible Triskelion for 14 s). Vanilla's AI knows only MPH lava (its
    // escape state, Func2_213D9B8, walks at its node and jumps only while UsedJump is clear; a morph or unmorph while
    // standing leaves UsedJump on, PlayerCollision clears it only on a fresh landing, so its presses did nothing), and never
    // acid, Damaging floors or Echoes' Dark Water; ArenaNav graphs can also put a node in a pool, where a bot then lurks.
    // So, on every arena (vanilla, imported, custom), from geometry alone:
    //  - standing on a floor that hurts it for HazardDelay steps, a bot picks the nearest floor that doesn't (rays down
    //    around it, weighted toward its node), unmorphs, walks there and jumps when the floor is higher or a wall holds it;
    //  - a node whose floor hurts counts as reached from safe floor beside it (IsNodeInRange), so a route still crosses a
    //    pool but no bot walks in to stand on such a node.
    // Hurting = PlayerProcess's burn rule (OnAcid, OnLava except Spire) or an IHurtFluid (EchoesFluidEntity) under its feet.
    public partial class PlayerEntity
    {
        public static bool HostBotHazardEscape { get; set; }
        public static int HostHazardEscapes { get; set; } // dev count: escapes started (BotProbe)
        public static int HostHazardHops { get; set; } // dev count: hops over a hazard strip (BotProbe)
        public static int HostHazardFences { get; set; } // dev count: turns back from a hazard too wide to hop (BotProbe)
        public static int HostHazardFenceGiveUps { get; set; } // dev count: nodes given up at a hazard (BotProbe)

        // recomp: a scene entity that hurts a player standing in it outside the collision's own flags (Echoes' Dark Water)
        public interface IHurtFluid
        {
            bool HurtsPlayer(PlayerEntity player); // its feet are in it now
            bool HurtsFloor(Vector3 floor); // a player standing on this floor point would be
        }

        public partial class PlayerAiData
        {
            private const int HazardDelay = 6; // steps standing on it before the escape (a crossing keeps its way: the pick leans to its node)
            private const float HazardRise = 1.9f; // highest floor a jump out reaches, at least (HazardRiseMax: the hunter's own)
            // (12-02: out to 20, Monitor Station's lava channel runs 16.5 m from its walled far end to the shore)
            private static readonly float[] _hazardRadii = { 1, 1.75f, 2.5f, 3.5f, 4.5f, 6, 8, 10, 12, 14, 16, 18, 20 };
            private const float HazardNodeReach = 16; // a node on a hurting floor counts as reached from safe floor this near

            // the highest floor this hunter's jump lands on: its apex (JumpSpeed^2 / 2g, as PlayerAiEdgeJump) less a margin,
            // never under HazardRise (Monitor Station's lava shore is a 2.2 m step that a standing jump clears)
            private float HazardRiseMax
            {
                get
                {
                    float g = System.MathF.Abs(Fixed.ToFloat(_player.Values.BipedGravity));
                    float jump = Fixed.ToFloat(_player.Values.JumpSpeed);
                    return g > 0 ? MathHelper.Max(HazardRise, jump * jump / (2 * g) - 0.25f) : HazardRise;
                }
            }
            private static readonly Vector2[] _hazardDirs = HazardDirs();

            private int _hazardOn = 0; // steps standing on a hurting floor (a short hop doesn't reset it)
            private int _hazardOff = 0;
            private int _hazardPick = 0; // steps until the spot is picked again
            private int _hazardJump = 0; // steps of the jump press left
            private int _hazardHop = 0; // steps of a hop's jump press left (HazardHop)
            private Vector3? _hazardSpot = null; // the safe floor it heads for
            private Scene? _hazardScene = null;
            private readonly List<IHurtFluid> _hazardFluids = new();
            private readonly Dictionary<NodeData3, byte> _hazardNodes = new(); // as it first found each node: 1 lava, 2 acid / Damaging / fluid, 3 no floor, 0 safe
            private readonly List<Vector3> _hazardFailed = new(); // spots reached that still hurt (this escape)

            private static Vector2[] HazardDirs()
            {
                // 16 ways, exact constants (same on every device)
                float[] c = { 1, 0.9238795f, 0.70710677f, 0.38268343f, 0, -0.38268343f, -0.70710677f, -0.9238795f,
                    -1, -0.9238795f, -0.70710677f, -0.38268343f, 0, 0.38268343f, 0.70710677f, 0.9238795f };
                var dirs = new Vector2[16];
                for (int i = 0; i < 16; i++)
                {
                    dirs[i] = new Vector2(c[i], c[(i + 12) % 16]);
                }
                return dirs;
            }

            private void HazardScene()
            {
                _hazardEntsOk = false; // (each way in: what's near a node is looked at as it is now)
                if (_hazardScene == _scene)
                {
                    return;
                }
                _hazardScene = _scene;
                _hazardFluids.Clear();
                _hazardNodes.Clear();
                _hazardSafeOf = null;
                foreach (EntityBase e in _scene.Entities)
                {
                    if (e is IHurtFluid f)
                    {
                        _hazardFluids.Add(f);
                    }
                }
                if (!_hazardShares.TryGetValue(_scene, out HazardShare? share))
                {
                    share = new HazardShare();
                    _hazardShares.Add(_scene, share);
                    share.Hazards = HazardRoomHurts();
                }
                _hazardShare = share;
            }

            // the floor under it hurts it this step
            private bool HazardHurting()
            {
                if (_player.Health == 0 || !_player.Flags1.TestFlag(PlayerFlags1.Standing))
                {
                    return false;
                }
                if (_player.Flags1.TestFlag(PlayerFlags1.OnAcid)
                    || _player.Flags1.TestFlag(PlayerFlags1.OnLava) && _player.Hunter != Hunter.Spire)
                {
                    return true;
                }
                foreach (IHurtFluid f in _hazardFluids)
                {
                    if (f.HurtsPlayer(_player))
                    {
                        return true;
                    }
                }
                return false;
            }

            // what the floor hit hurts: 1 lava, 2 acid / Damaging / a fluid, 0 nothing
            private byte HazardFloor(in CollisionResult result)
            {
                if (result.Flags.TestFlag(CollisionFlags.Damaging))
                {
                    return 2;
                }
                foreach (IHurtFluid f in _hazardFluids)
                {
                    if (f.HurtsFloor(result.Position))
                    {
                        return 2;
                    }
                }
                return result.Terrain == Terrain.Lava ? (byte)1 : (byte)0;
            }

            private bool HazardHurts(byte kind)
            {
                return kind == 2 || kind == 1 && _player.Hunter != Hunter.Spire;
            }

            // floor under a point that a player stands on: a ray from up above to down below; PlayerCollision's solid landing
            // (normal over 0.5, not EchoesSteep: 12-02, Monitor Station's slanted pipes out of the lava, Bit12 at 0.4-0.81,
            // looked like a ramp out; bots slid off them back in for 55 s)
            private bool HazardFloorAt(Vector3 at, float up, float down, out CollisionResult result)
            {
                result = new CollisionResult();
                return CollisionDetection.CheckBetweenPoints(at.AddY(up), at.AddY(-down), TestFlags.Players, _scene, ref result)
                    && result.Plane.Y > 0.5f && !_player.EchoesSteep(result);
            }

            // (12-06) a bot still keeps each node's kind as it first found it, but the floor rays behind it are cast
            // once a match: ~18 rays a node, and a bot's first look at every node (its first escape pick, HazardRetarget,
            // HazardAvoidPick) took ~11k rays in one step, 22 ms on PC on Monitor Station, ~10x that on the Odin, once a bot.
            // A node's kind can change only where an entity's collision (a platform, an object, an Echoes breakable: Shooting
            // Gallery's box over Dark Water) is near it, so the shared table holds kinds found with none near, and a node with
            // one near is found by the bot itself, as before: every bot gets the kind it always got. One table a body rule:
            // other hunters, Spire, Spire's ball (lava doesn't hurt Spire, its ball stands on steep faces). In a room with a
            // hazard the tables also fill a few nodes a step from the start (HazardWarm), so no step does many at once
            private sealed class HazardTable
            {
                public readonly Dictionary<NodeData3, byte> Kinds = new(); // 1 lava, 2 acid / Damaging / fluid, 3 no floor, 0 safe
                public int WarmNext = 0;
                public ulong WarmFrame = ulong.MaxValue;
            }

            private sealed class HazardShare
            {
                public readonly HazardTable[] Tables = { new(), new(), new() };
                public NodeData? WarmOf = null;
                public readonly List<NodeData3> Warm = new();
                public bool Hazards = false;
            }

            private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Scene, HazardShare> _hazardShares = new();
            private HazardShare? _hazardShare = null;
            private const int HazardWarmNodes = 4; // a step (~72 floor rays at most)

            private HazardTable HazardOwnTable => _hazardShare!.Tables[_player.Hunter != Hunter.Spire ? 0 : _player.IsAltForm ? 2 : 1];

            private bool HazardNode(NodeData3 node)
            {
                if (!_hazardNodes.TryGetValue(node, out byte kind))
                {
                    kind = HazardKindNow(node);
                    _hazardNodes[node] = kind;
                }
                return HazardHurts(kind);
            }

            // the node's kind as its rays find it now
            private byte HazardKindNow(NodeData3 node)
            {
                if (HazardEntityNear(node.Position))
                {
                    return HazardNodeKind(node);
                }
                Dictionary<NodeData3, byte> kinds = HazardOwnTable.Kinds;
                if (!kinds.TryGetValue(node, out byte kind))
                {
                    kind = HazardNodeKind(node);
                    kinds[node] = kind;
                }
                return kind;
            }

            private byte HazardNodeKind(NodeData3 node)
            {
                bool floor = HazardFloorAt(node.Position, 1, 2.5f, out CollisionResult result);
                byte kind = floor ? HazardFloor(result) : (byte)0;
                // (12-02) or a floor at the hazard's level beside one: Monitor Station's west lava channel ends in a sliver
                // of rock between the lava and the wall with a node on it (ArenaNav's lava box leaves its edge), where
                // bots bounced in the lava under it until they died
                if (kind == 0)
                {
                    // (no floor a player stands on under it at all, the foot of a wall or a slope a player slides down, as
                    // Monitor Station's east bank: a hazard down to 1.5 m under that node's own point)
                    kind = floor ? HazardEdgeKind(result.Position) : HazardEdgeKind(node.Position, 1.5f);
                    // (12-02) nothing to stand on under it at all is no place to get out to either (3: not a hazard, not
                    // safe): Monitor Station's node on a steep pipe at the south end of the lake (143.2 15.5 186.8) kept
                    // vanilla's lava state walking a bot back off the rock island it had got out onto, 62 s until it died
                    if (!floor && kind == 0)
                    {
                        kind = 3;
                    }
                }
                return kind;
            }

            // a node on a floor that doesn't hurt it: one to get out to
            private bool HazardSafeNode(NodeData3 node)
            {
                return !HazardNode(node) && _hazardNodes[node] == 0;
            }

            private readonly List<(Vector3 Min, Vector3 Max)> _hazardEnts = new();
            private bool _hazardEntsOk = false;

            // an entity's collision that a node's rays could meet now (CollisionDetection.GetEntityCandidates' own entities
            // and bounds, against the box all of HazardNodeKind's rays stay in: 1.4 m around the node, 3.1 under to 1.8 over,
            // with room to spare)
            private bool HazardEntityNear(Vector3 at)
            {
                if (!_hazardEntsOk)
                {
                    _hazardEntsOk = true;
                    _hazardEnts.Clear();
                    foreach (EntityBase entity in _scene.Entities)
                    {
                        if (entity.Type != EntityType.Object && entity.Type != EntityType.Platform && entity.Type != EntityType.FhPlatform
                            && (entity.Type != EntityType.EnemyInstance || CollisionDetection.HostEntityCollision == null
                            || !CollisionDetection.HostEntityCollision(entity)))
                        {
                            continue;
                        }
                        for (int i = 0; i < 2; i++)
                        {
                            EntityCollision? entCol = entity.EntityCollision[i];
                            if (entCol?.Collision == null || !entCol.Collision.Active || entCol.Collision.Info.FirstHunt)
                            {
                                continue;
                            }
                            var reach = new Vector3(entCol.MaxDistance);
                            _hazardEnts.Add((entCol.CurrentCenter - reach, entCol.CurrentCenter + reach));
                        }
                    }
                }
                Vector3 min = at + new Vector3(-2, -4, -2);
                Vector3 max = at + new Vector3(2, 2.5f, 2);
                foreach ((Vector3 entMin, Vector3 entMax) in _hazardEnts)
                {
                    if (entMin.X <= max.X && entMax.X >= min.X && entMin.Y <= max.Y && entMax.Y >= min.Y
                        && entMin.Z <= max.Z && entMax.Z >= min.Z)
                    {
                        return true;
                    }
                }
                return false;
            }

            // (12-06) a few of its table's nodes a step, in a room with a hazard, once per step for all bots that share it
            private void HazardWarm()
            {
                HazardShare share = _hazardShare!;
                HazardTable table = HazardOwnTable;
                if (!share.Hazards || _nodeData == null || table.WarmFrame == _scene.FrameCount)
                {
                    return;
                }
                table.WarmFrame = _scene.FrameCount;
                if (share.WarmOf != _nodeData)
                {
                    share.WarmOf = _nodeData;
                    share.Warm.Clear();
                    foreach (HazardTable t in share.Tables)
                    {
                        t.WarmNext = 0;
                    }
                    foreach (IReadOnlyList<IReadOnlyList<NodeData3>> set in _nodeData.Data)
                    {
                        foreach (IReadOnlyList<NodeData3> list in set)
                        {
                            share.Warm.AddRange(list);
                        }
                    }
                }
                for (int done = 0; done < HazardWarmNodes && table.WarmNext < share.Warm.Count; table.WarmNext++)
                {
                    NodeData3 node = share.Warm[table.WarmNext];
                    if (!table.Kinds.ContainsKey(node) && !HazardEntityNear(node.Position))
                    {
                        table.Kinds[node] = HazardNodeKind(node);
                        done++;
                    }
                }
            }

            // the room can hurt a player standing somewhere: a lava or acid face, a Damaging face, or a hurting fluid
            private bool HazardRoomHurts()
            {
                if (_hazardFluids.Count > 0)
                {
                    return true;
                }
                if (_scene.Room is RoomEntity room)
                {
                    foreach (CollisionInstance inst in room.RoomCollision)
                    {
                        if (inst.Info is not MphCollisionInfo info)
                        {
                            continue;
                        }
                        foreach (CollisionData data in info.Data)
                        {
                            if (data.Terrain is Terrain.Lava or Terrain.Acid || data.Flags.TestFlag(CollisionFlags.Damaging))
                            {
                                return true;
                            }
                        }
                    }
                }
                return false;
            }

            // (IsNodeInRange) a node on a hurting floor is reached from safe floor beside it
            private bool HazardNodeReached(NodeData3 node)
            {
                // (grounded too: a lake's steep bank isn't standing ground, and Noxus on Monitor Station's east bank slid on
                // down to its node in the lava, seed 18)
                if (!HostBotHazardEscape || _player.Health == 0
                    || !_player.Flags1.TestFlag(PlayerFlags1.Standing) && !_player.Flags1.TestFlag(PlayerFlags1.Grounded))
                {
                    return false;
                }
                HazardScene();
                if (!HazardNode(node) || HazardHurting())
                {
                    return false;
                }
                // (12-02) from anywhere near on safe floor, not only beside it: an arena's nav can lay a run of nodes along a lava
                // channel (Monitor Station's west one, built at load by ArenaNav), and a bot out on the shore walked back in for
                // the next one, to the channel's far end, where it burned to death
                Vector3 between = node.Position - _player.Position;
                float reach = MathHelper.Max(node.MaxDistance, HazardNodeReach);
                return between.Xz.LengthSquared < reach * reach && between.Y < 4 && between.Y > -4;
            }

            // after the AI and the other recomp steps: off a hurting floor
            private void HazardStep()
            {
                if (!HostBotHazardEscape)
                {
                    return;
                }
                HazardScene();
                HazardWarm();
                bool hurt = HazardHurting();
                if (hurt)
                {
                    if (_player.Flags1.TestFlag(PlayerFlags1.OnLava))
                    {
                        // (12-02) lava from the first touch: it throws a bot up 40 steps each touch, and vanilla's lava state
                        // steered that first hop to its own node, which on an arena's nav built at load can lie in the lava
                        // (Monitor Station's east lake, 138.7 12.4 167.3: Noxus bounced over it 1.5 s a touch, seed 18)
                        _hazardOn = System.Math.Max(_hazardOn + 1, HazardDelay);
                    }
                    else if (_hazardOff > 0)
                    {
                        // (12-02) back on it after a hop: an MPH lava burn throws a bot up each touch, one step on the lava and
                        // 40 in the air, so the second touch starts the escape as HazardDelay steps standing would
                        _hazardOn = System.Math.Max(_hazardOn + 1, _hazardOn > 0 ? HazardDelay : 1);
                    }
                    else
                    {
                        _hazardOn++;
                    }
                    _hazardOff = 0;
                }
                else if (HazardSafeStand() || ++_hazardOff > 120 * 2 || _player.Health == 0)
                {
                    // on safe floor (or 4 s off any floor): done. A jump's air time doesn't end it (12-02: vanilla's lava escape
                    // jumps at a wall every landing, one step on the lava then 40+ in the air, so 40 steps' grace never let the
                    // count reach HazardDelay; Monitor Station seed 15, Samus burned 74 s)
                    if (_player.Flags1.TestFlag(PlayerFlags1.Standing))
                    {
                        HazardRetarget(_player.Position);
                    }
                    _hazardOn = 0;
                    _hazardOff = 0;
                    _hazardSpot = null;
                    _hazardJump = 0;
                    _hazardPick = 0;
                    _hazardFailed.Clear();
                    HazardHop();
                    return;
                }
                if (!hurt && _hazardOn == 0)
                {
                    // off standing ground with no escape on (a slope, a jump): the guard on a bank still holds
                    _hazardHop = 0;
                    HazardHop();
                    return;
                }
                _hazardHop = 0;
                _hazardFence = 0;
                if (_hazardOn < HazardDelay || _player.Health == 0 || _player.NetFrozen)
                {
                    return;
                }
                if (_hazardSpot is Vector3 at && (at - _player.Position).Xz.LengthSquared < 0.5f * 0.5f
                    && (hurt && _hazardOn % 10 == 0 || at.Y - _player.Position.Y > 1 && _hazardPick < 60 * 2 - 20))
                {
                    // (12-02: or right under it 20 steps after the pick, a ledge over its head: Weavel wedged against Monitor
                    // Station's east lake edge 2 m under its spot, 138.5 12.7 155, not standing so never "hurting", seed 2)
                    // there and still hurting (the floor's edge holds it up over the hazard): somewhere else
                    if (_hazardFailed.Count < 8)
                    {
                        _hazardFailed.Add(at);
                    }
                    _hazardPick = 0;
                }
                if (_hazardPick <= 0)
                {
                    // (again every 2 s while still in it: the first way may be blocked). A spot it came no nearer to in those
                    // 2 s is out (12-02: Monitor Station's west channel end, a sliver of slope between the lava and the wall
                    // 0.8 m off, that Samus bounced under for 48 s and never stood on)
                    if (_hazardSpot is Vector3 was && (was - _player.Position).Xz.Length > _hazardPickDist - 1 && _hazardFailed.Count < 8)
                    {
                        _hazardFailed.Add(was);
                    }
                    _hazardSpot = HazardPick();
                    _hazardPick = _hazardSpot == null ? 15 * 2 : 60 * 2; // (none yet: again in half a second, from where a hop took it)
                    _hazardPickDist = _hazardSpot is Vector3 to ? (to - _player.Position).Xz.Length : 0;
                    HostHazardEscapes++;
                }
                else
                {
                    _hazardPick--;
                }
                if (_hazardSpot is not Vector3 spot)
                {
                    return; // no safe floor in reach: vanilla's moves
                }
                HazardRetarget(spot);
                if (_player.IsAltForm)
                {
                    // unmorph, and roll there meanwhile (under a low roof it can't unmorph: NoUnmorph)
                    _buttons.L.IsDown = false; // (the alt attack)
                    CheckUnmorph();
                    _buttons.X.IsDown = false;
                    _buttons.B.IsDown = false;
                    _buttons.Y.IsDown = false;
                    _buttons.A.IsDown = false;
                    _buttons.Up.IsDown = false;
                    _buttons.Down.IsDown = false;
                    _buttons.Left.IsDown = false;
                    _buttons.Right.IsDown = false;
                    if (_player.Values.AltFormStrafe != 0)
                    {
                        Func2142AE8(spot);
                    }
                    else
                    {
                        Func21418D8(spot);
                    }
                    return;
                }
                if (_player.IsMorphing)
                {
                    return;
                }
                if (hurt && _player.Flags1.TestFlag(PlayerFlags1.UsedJump) && _player.Flags1.TestFlag(PlayerFlags1.StandingPrevious))
                {
                    // a morph or unmorph on the floor left the jump used (PlayerCollision clears it only on a fresh landing;
                    // PlayerEchoesSeat's errand does the same)
                    _player.Flags1 &= ~PlayerFlags1.UsedJump;
                }
                _buttons.X.IsDown = false;
                _buttons.B.IsDown = false;
                _buttons.Y.IsDown = false;
                _buttons.A.IsDown = false;
                Func2142AE8(spot);
                float rise = spot.Y - _hazardFeet;
                if (_hazardJump > 0)
                {
                    _hazardJump--;
                    _buttons.L.IsDown = true;
                }
                // (12-02: not only standing on it: against a shore's lip on the lava's edge a bot is grounded but not standing)
                else if (_player.Flags1.TestFlag(PlayerFlags1.Grounded) && _buttons.L.FramesUp > 4 * 2
                    && (rise > 0.3f || _player._horizColTimer > 3 * 2))
                {
                    _hazardJump = 4 * 2;
                    _buttons.L.IsDown = true;
                }
                else
                {
                    _buttons.L.IsDown = false;
                }
            }

            // (12-02) walking on safe floor at a strip of hazard with safe floor past it: a hop over. Vanilla's nav walks
            // straight across (Monitor Station's east lava, a metre of it between a rock and the node beyond), the burn threw
            // the bot back, vanilla's lava state walked it back to the rock, and it went at the strip again for 9 s
            private void HazardHop()
            {
                if (_hazardHop > 0)
                {
                    _hazardHop--;
                    _buttons.L.IsDown = true;
                    return;
                }
                if (_hazardFence > 0)
                {
                    _hazardFence--;
                    if (_hazardFenceDir != Vector2.Zero && !HazardSafeAhead(_player.Position, _hazardFenceDir))
                    {
                        // (each step: Monitor Station seed 2's spit of rock between two lavas, walked back off its far side)
                        _hazardFenceDir = Vector2.Zero;
                    }
                    HazardFenceWalk();
                    return;
                }
                // (on any floor, not only standing ground: a steep bank a player slides down is neither standing nor grounded,
                // and Monitor Station's lakes have them, where bots strafing in a fight slid into the lava, seed 2)
                var under = new CollisionResult();
                if (_player.IsAltForm || _player.IsMorphing || _player.Health == 0 || _player.NetFrozen
                    || !CollisionDetection.CheckBetweenPoints(_player.Position.AddY(0.5f), _player.Position.AddY(-2.5f), TestFlags.Players, _scene, ref under)
                    || !_player.Flags1.TestFlag(PlayerFlags1.Grounded) && under.Position.Y < _player.Position.Y - 0.4f)
                {
                    return;
                }
                Vector2 move = _player.Speed.Xz;
                float speed = move.Length;
                if (speed < 0.03f)
                {
                    return;
                }
                move /= speed;
                bool standing = _player.Flags1.TestFlag(PlayerFlags1.Standing) && HazardFloorAt(_player.Position, 0.5f, 2.5f, out _);
                Vector3 feet = _player.Position.WithY(under.Position.Y);
                bool ahead = false;
                foreach (float d in _hazardHopAhead)
                {
                    // (only at its own level: a drop to a hazard far below is a ledge, not a strip)
                    if (HazardFloorAt(feet + new Vector3(move.X * d, 0, move.Y * d), 0.8f, 1, out CollisionResult r) && HazardHurts(HazardFloor(r)))
                    {
                        ahead = true;
                        break;
                    }
                }
                if (ahead && standing && _buttons.L.FramesUp > 4 * 2 && HazardHopOver(feet, move, speed))
                {
                    return;
                }
                // (not over its own jump: an edge jump across a gap is the AI's way over)
                if (!ahead && !HazardDownSlope(feet, move, speed) || _buttons.L.IsDown)
                {
                    return;
                }
                HazardFence(feet, move);
            }

            // a landing past the strip its jump carries it to (as far as its jump carries it at this speed, up and back down to
            // the same level, a little short): the hop
            private bool HazardHopOver(Vector3 feet, Vector2 move, float speed)
            {
                float g = System.MathF.Abs(Fixed.ToFloat(_player.Values.BipedGravity));
                float carry = g > 0 ? speed * 2 * Fixed.ToFloat(_player.Values.JumpSpeed) / g * 0.85f : 0;
                float riseMax = HazardRiseMax - 0.3f;
                var block = new CollisionResult();
                foreach (float d in _hazardHopLand)
                {
                    if (d > carry)
                    {
                        break;
                    }
                    Vector3 at = feet + new Vector3(move.X * d, 0, move.Y * d);
                    Vector3 past = at + new Vector3(move.X * 0.6f, 0, move.Y * 0.6f);
                    if (!HazardFloorAt(at, riseMax + 0.7f, 1, out CollisionResult land) || HazardHurts(HazardFloor(land))
                        || !HazardFloorAt(past, riseMax + 0.7f, 1, out CollisionResult beyond) || HazardHurts(HazardFloor(beyond)))
                    {
                        continue;
                    }
                    float rise = land.Position.Y - feet.Y;
                    if (rise > riseMax || CollisionDetection.CheckBetweenPoints(feet.AddY(1), land.Position.AddY(1), TestFlags.Players, _scene, ref block))
                    {
                        continue;
                    }
                    _hazardHop = 4 * 2;
                    _buttons.L.IsDown = true;
                    HostHazardHops++;
                    return true;
                }
                return false;
            }

            // (12-02) a slope down into the hazard along its motion: steep floor (one a player slides on) or floor falling away
            // from here to a hurting floor within 2.5 m down, with no level floor on the way that it could stop on
            private bool HazardDownSlope(Vector3 feet, Vector2 move, float speed)
            {
                float stop = 1.2f + speed * 4;
                for (float d = 0.5f; d <= 3.01f; d += 0.5f)
                {
                    Vector3 at = feet + new Vector3(move.X * d, 0, move.Y * d);
                    var r = new CollisionResult();
                    if (!CollisionDetection.CheckBetweenPoints(at.AddY(0.8f), at.AddY(-2.5f), TestFlags.Players, _scene, ref r))
                    {
                        // a drop: onto a hurting floor below, the same (Monitor Station seed 4: Weavel walked off the walkway at
                        // 105 23.5 164, for a node 2.5 m over it, and fell 10 m into the west lake)
                        r = new CollisionResult();
                        return d <= 1.5f && CollisionDetection.CheckBetweenPoints(at.AddY(-2.5f), at.AddY(-25), TestFlags.Players, _scene, ref r)
                            && HazardHurts(HazardFloor(r));
                    }
                    if (HazardHurts(HazardFloor(r)))
                    {
                        return true;
                    }
                    if (d >= stop && r.Plane.Y > 0.7f && !_player.EchoesSteep(r))
                    {
                        return false; // level ground before it
                    }
                }
                return false;
            }

            // (12-02) walking on safe floor into a hazard too wide to hop: turned back to safe floor, and after 3 turns at
            // one node that node is given up, as the stuck fix's give-up (5 s, PlayerAiUnstick.BotUnstick). Monitor Station
            // seed 4: Noxus's route ran across the west lake (nodes in the lava at 110.2 12.5 174.8 and 108.7 13.4 174.8),
            // and each time the escape got it out it walked straight back in, 9 s of burns
            private void HazardFence(Vector3 feet, Vector2 move)
            {
                // the way back: toward its node when the floor that way is safe and it isn't the way into the hazard, else back
                Vector2 back = -move;
                if (_node40 != null)
                {
                    Vector2 toNode = (_node40.Position - feet).Xz;
                    if (toNode.LengthSquared > 0.5f * 0.5f)
                    {
                        toNode.Normalize();
                        if (Vector2.Dot(toNode, move) < 0.3f && HazardSafeAhead(feet, toNode))
                        {
                            back = toNode;
                        }
                    }
                }
                // (12-02) on a slope: straight up it. A bank's way back along its motion can run on down it (Monitor Station's
                // bank between the west lake and the walkway, 116 13 166: Trace walked back along it into the lava, seed 14)
                var under = new CollisionResult();
                if (CollisionDetection.CheckBetweenPoints(feet.AddY(0.5f), feet.AddY(-1), TestFlags.Players, _scene, ref under)
                    && under.Plane.Y < 0.9f && under.Plane.Y > 0.1f)
                {
                    Vector2 up = -under.Plane.Xz.Normalized();
                    if (HazardSafeAhead(feet, up))
                    {
                        back = up;
                    }
                }
                if (!HazardSafeAhead(feet, back))
                {
                    // nothing safe right behind either (a spit of rock): stand still
                    back = Vector2.Zero;
                }
                _hazardFenceDir = back;
                _hazardFence = 10 * 2;
                HostHazardFences++;
                HazardFenceWalk();
                if (_node40 == null)
                {
                    return;
                }
                if (_hazardFenceNode != _node40)
                {
                    _hazardFenceNode = _node40;
                    _hazardFenceCount = 0;
                }
                if (++_hazardFenceCount < 3)
                {
                    return;
                }
                _hazardFenceCount = 0;
                HostHazardFenceGiveUps++;
                if (EdgeJumpOn)
                {
                    EdgeMarkBad(_node40.Id);
                }
                else if (_unstickAvoidCount < _unstickAvoid.Length && !UnstickAvoided(_node40.Id))
                {
                    _unstickAvoid[_unstickAvoidCount++] = _node40.Id;
                }
                _unstickSeenValid = false;
                _field7A[_field78] = _node40.Id;
                if (_field78 < 9)
                {
                    _field78++;
                }
                FindEntityRef(AiEntRefType.Type1);
                _node40 = UnstickSeen() ?? _entityRefs.Field1;
            }

            private bool HazardSafeAhead(Vector3 feet, Vector2 dir)
            {
                // (any floor that doesn't hurt, a bank's steep slope too: the way back up it)
                Vector3 at = feet + new Vector3(dir.X * 0.8f, 0, dir.Y * 0.8f);
                var r = new CollisionResult();
                return CollisionDetection.CheckBetweenPoints(at.AddY(1.2f), at.AddY(-1), TestFlags.Players, _scene, ref r) && !HazardHurts(HazardFloor(r));
            }

            private void HazardFenceWalk()
            {
                _buttons.X.IsDown = false;
                _buttons.B.IsDown = false;
                _buttons.Y.IsDown = false;
                _buttons.A.IsDown = false;
                _buttons.L.IsDown = false;
                if (_hazardFenceDir != Vector2.Zero)
                {
                    Helper01(new Vector3(_player._field70, 0, _player._field74), new Vector3(_hazardFenceDir.X, 0, _hazardFenceDir.Y),
                        _buttons.X, _buttons.B, _buttons.Y, _buttons.A);
                }
            }

            private int _hazardFence = 0; // steps left walking back from a hazard (HazardFence)
            private Vector2 _hazardFenceDir = Vector2.Zero;
            private NodeData3? _hazardFenceNode = null;
            private int _hazardFenceCount = 0;

            private static readonly float[] _hazardHopAhead = { 0.7f, 1.2f };
            private static readonly float[] _hazardHopLand = { 1.5f, 2, 2.75f, 3.5f, 4.5f, 5.5f, 6.5f };

            // standing on a floor that's out of it: not hurting and no hazard beside it at its level (12-02: the escape ended on
            // the ditch along Monitor Station's east shore, rock at the lava's top under a 2 m step, and the bot fell back in)
            private bool HazardSafeStand()
            {
                if (!_player.Flags1.TestFlag(PlayerFlags1.Standing))
                {
                    return false;
                }
                if (_hazardOn == 0 && _hazardSpot == null)
                {
                    return true;
                }
                return !HazardFloorAt(_player.Position, 0.5f, 1.5f, out CollisionResult under) || !HazardEdge(under.Position);
            }

            private float _hazardFeet = 0;
            private float _hazardPickDist = 0; // how far the spot was when picked

            private bool HazardNearFailed(Vector3 floor)
            {
                foreach (Vector3 f in _hazardFailed)
                {
                    if ((f - floor).Xz.LengthSquared < 1.2f * 1.2f)
                    {
                        return true;
                    }
                }
                return false;
            }

            // a hurting floor at body width around it, level with it or just above (a floor under a hazard's edge: Prime
            // lava laid in 2 m cells leaves its room floor bare between a cell and a wall, where a bot stands held up by
            // the lava's edge)
            private bool HazardEdge(Vector3 floor)
            {
                return HazardHurts(HazardEdgeKind(floor));
            }

            // the hazard beside a floor: one within 1.4 m at its level (0.6 under it to 0.8 over); 12-02: out from 0.8 m and
            // 0.3 under, as an MPH lava burn throws a bot up and about, and the ditches along Monitor Station's lava (rock
            // 0.1 under the lava top, a metre wide) took a bot that "stood" there straight back into it
            private byte HazardEdgeKind(Vector3 floor, float below = 0.6f)
            {
                byte worst = 0;
                foreach (Vector2 dir in _hazardBody)
                {
                    Vector3 at = floor + new Vector3(dir.X, 0, dir.Y);
                    if (HazardFloorAt(at, 0.8f, below, out CollisionResult result))
                    {
                        byte kind = HazardFloor(result);
                        if (HazardHurts(kind))
                        {
                            return kind;
                        }
                        worst = System.Math.Max(worst, kind);
                    }
                }
                return worst;
            }

            private static readonly Vector2[] _hazardBody = HazardBody();

            private static Vector2[] HazardBody()
            {
                // 8 ways at 0.8 m and 1.4 m
                var body = new Vector2[16];
                for (int i = 0; i < 8; i++)
                {
                    body[i] = _hazardDirs[i * 2] * 0.8f;
                    body[i + 8] = _hazardDirs[i * 2] * 1.4f;
                }
                return body;
            }

            public string HazardDebug => $"hz on {_hazardOn} off {_hazardOff} pick {_hazardPick} jump {_hazardJump} spot {(_hazardSpot is Vector3 v ? $"{v.X:0.0} {v.Y:0.0} {v.Z:0.0}" : "-")} feet {_hazardFeet:0.0} {(_hazardLinkedPick ? "linked" : "loose")} fence {_hazardFence}/{_hazardFenceCount}"; // dev (BotProbe htrace)

            // the nearest floor around it that doesn't hurt it, can be walked or jumped onto, with nothing in the way; nearer
            // its node (when the node's own floor is safe) wins a tie, so a crossing goes on to the far side
            private Vector3? HazardPick()
            {
                _hazardFeet = HazardFloorAt(_player.Position, 0.5f, 2.5f, out CollisionResult own) ? own.Position.Y : _player.Position.Y;
                Vector3 feet = _player.Position.WithY(_hazardFeet);
                Vector3? node = _node40 != null && HazardSafeNode(_node40) ? _node40.Position : null;
                Vector3? best = null, loose = null;
                float bestScore = System.Single.MaxValue, looseScore = System.Single.MaxValue;
                var block = new CollisionResult();
                float riseMax = HazardRiseMax;
                HazardSafeNodes();
                foreach (float radius in _hazardRadii)
                {
                    if (best != null && radius * 2 > bestScore)
                    {
                        break; // nothing farther can win
                    }
                    foreach (Vector2 dir in _hazardDirs)
                    {
                        Vector3 at = feet + new Vector3(dir.X * radius, 0, dir.Y * radius);
                        if (!HazardFloorAt(at, riseMax + 0.7f, 4, out CollisionResult result) || HazardHurts(HazardFloor(result)))
                        {
                            continue;
                        }
                        float rise = result.Position.Y - _hazardFeet;
                        if (rise > riseMax || rise < -3.5f || HazardNearFailed(result.Position) || HazardEdge(result.Position))
                        {
                            continue;
                        }
                        // a way through at waist height (over a low lip to it)
                        if (CollisionDetection.CheckBetweenPoints(feet.AddY(1), result.Position.AddY(1), TestFlags.Players, _scene, ref block))
                        {
                            continue;
                        }
                        // (12-02: the node's way counts as much as the distance: Shooting Gallery, a bot crossing a 4 m Dark Water pool to its
                        // node was turned back to the near side, walked in again, and again, 5 s)
                        float score = radius * 2 + (rise > 0.5f ? 0.5f : 0) + (node is Vector3 n ? (n - result.Position).Xz.Length : 0);
                        // a little past the edge, so its whole body stands on it
                        Vector3 spot = result.Position + new Vector3(dir.X * 0.6f, 0, dir.Y * 0.6f);
                        if (score < bestScore && HazardLinked(result.Position))
                        {
                            bestScore = score;
                            best = spot;
                        }
                        else if (score < looseScore)
                        {
                            looseScore = score;
                            loose = spot;
                        }
                    }
                }
                _hazardLinkedPick = best != null;
                return best ?? loose;
            }

            private bool _hazardLinkedPick = false;

            // (12-02) vanilla's lava state (Func2_213D9B8, Func24 123) walks at its node until it gets there; when that node's
            // floor hurts (Monitor Station's west sliver, beside the lava) a bot that got out walked straight back in: it heads
            // for the safe node nearest the floor it got to (or is heading for), the way vanilla's own rooms place theirs. The
            // node it picks is one a jump reaches from there
            private void HazardRetarget(Vector3 near)
            {
                // (or one too high to jump to from there: the ledge it fell from, 10 m over Monitor Station's west lava)
                if (_node40 != null && (HazardSafeNode(_node40) && _node40.Position.Y - near.Y < HazardRiseMax + 1 || !HazardLavaState()))
                {
                    return;
                }
                NodeData3? best = null;
                float bestDist = System.Single.MaxValue;
                float riseMax = HazardRiseMax + 1;
                foreach (NodeData3 n in _nodeList) // (the nav list it's on: another list's node has no way to it)
                {
                    if (!HazardSafeNode(n))
                    {
                        continue;
                    }
                    Vector3 between = n.Position - near;
                    if (between.Y > riseMax)
                    {
                        continue;
                    }
                    float dist = between.Xz.LengthSquared + between.Y * between.Y * 4;
                    if (dist < bestDist)
                    {
                        bestDist = dist;
                        best = n;
                    }
                }
                if (best != null)
                {
                    _node3C = _node40 = best;
                }
            }


            // (12-02, FindEntityRef Type1) the closest node it heads for first, not one on a hurting floor while a safe one is
            // near: Shooting Gallery's nav has nodes in its Dark Water pools, the closest to a bot fighting on the metal
            // beside one; it walked in, the escape took it out, it walked back in, 9 s and more of burns
            private NodeData3? HazardAvoidPick(NodeData3? node, Vector3 position)
            {
                if (node == null || _player.Health == 0)
                {
                    return node;
                }
                HazardScene();
                if (!HazardNode(node))
                {
                    return node;
                }
                NodeData3? best = null;
                float bestDist = HazardAvoidReach * HazardAvoidReach;
                float riseMax = HazardRiseMax + 1;
                for (int i = 0; i < _nodeList.Count; i++)
                {
                    NodeData3 n = _nodeList[i];
                    if (System.Array.IndexOf(_field7A, (ushort)i, 0, _field78) >= 0 || !HazardSafeNode(n))
                    {
                        continue; // (not one just visited: Func2138D28's own rule)
                    }
                    Vector3 between = n.Position - position;
                    float dist = between.LengthSquared;
                    if (between.Y < riseMax && dist < bestDist)
                    {
                        bestDist = dist;
                        best = n;
                    }
                }
                return best ?? node;
            }

            private const float HazardAvoidReach = 12;

            private bool HazardLavaState()
            {
                for (int i = 0; i < _maxContextDepth && _executionTree[i]?.Data1 != null; i++)
                {
                    if (_executionTree[i].Func24Id == 123)
                    {
                        return true;
                    }
                    if (_executionTree[i].Data1.Data1.Count == 0)
                    {
                        break;
                    }
                }
                return false;
            }

            // (12-02) a floor the arena's nav reaches: a safe node near it. An island in a lava lake (Monitor Station's rock
            // ramps out in its south lake, no nodes) was the nearest safe floor; a bot stood there, its node across the lava
            // walked it back in, and it burned to death between them. With no node near any spot, the nearest floor.
            private bool HazardLinked(Vector3 floor)
            {
                if (_hazardSafe.Count == 0)
                {
                    return true;
                }
                foreach (NodeData3 n in _hazardSafe)
                {
                    Vector3 between = n.Position - floor;
                    if (between.Xz.LengthSquared < 5.5f * 5.5f && between.Y < 2.5f && between.Y > -2.5f)
                    {
                        return true;
                    }
                }
                return false;
            }

            private readonly List<NodeData3> _hazardSafe = new();
            private NodeData? _hazardSafeOf = null;

            private void HazardSafeNodes()
            {
                if (_hazardSafeOf == _nodeData)
                {
                    return;
                }
                _hazardSafeOf = _nodeData;
                _hazardSafe.Clear();
                if (_nodeData == null)
                {
                    return;
                }
                foreach (IReadOnlyList<IReadOnlyList<NodeData3>> set in _nodeData.Data)
                {
                    foreach (IReadOnlyList<NodeData3> list in set)
                    {
                        foreach (NodeData3 n in list)
                        {
                            if (HazardSafeNode(n))
                            {
                                _hazardSafe.Add(n);
                            }
                        }
                    }
                }
            }
        }
    }
}
