using System;
using System.Collections.Generic;
using System.Linq;
using MphRead;
using MphRead.Entities;
using MphRead.Formats.Collision;
using MphRead.Formats.Culling;
using OpenTK.Mathematics;

namespace MphRecomp.Arenas
{
    // Monitor Station's sinking round platform (owner 2026-12-01: "there is a platform that should go down
    // when a player is on it this was missed in the code and should be ported"). Prime's own script (Metroid6.pak MREA
    // 0c57a641, Tools -mp1scly dump): Platform 00090115 "Platform - Round" (DCLN b2d50628) follows Waypoint Top 00090118 (its
    // rest place) and Waypoint Bottom 00090116 (5 m lower: 1 m under the lava's surface), 1.25 m/s each, each one's Arrived ->
    // Next to the other. Trigger "Bob" 00090117 (fixed in place: an 8.871 x 8.871 x 1 m box around the platform's top, players
    // only) activates Bottom and deactivates Top on Entered, the reverse on Exited. A platform takes its next waypoint when it
    // arrives (an active one; at rest, as soon as one is), so it never turns back mid-way: stepped on, it sinks the whole 5 m
    // into the lava, rises again once nobody is in the box, and goes on bobbing while someone rides it. "In the box" is any
    // living player's standing body (MinPickupHeight to MaxPickupHeight, about Samus's 2.7 m box in Prime) overlapping it;
    // Prime's trigger only ever has Samus. Host sim, deterministic (replays play it on the same frames); LAN/online guests
    // mirror the host's moves (Net/NetWorld.cs: the moves count). Replay rule Settings.SinkPlatform (formats 103-104 on;
    // older files keep it still, as it was). Imports before 12-01 have it baked into the room (still and solid): no entity.
    // The holiday snow on it: Prime1PlatformEntity.Model (its rest place to where it is now).
    // Owner 2026-12-07 ("rise when no one is on it"): it sinks only while someone is on it and rises the moment nobody
    // is, turning back mid-way both ways, at the same speeds (Rise). "On it" is Prime's trigger box stretched down to the
    // platform as it sinks (from its bottom carried down to its fixed top): Prime's box alone would have a rider hover where
    // their body leaves it (about 3 m down), and a box only carried down would leave one standing in the lava above it once
    // it's under the surface; either way the platform turned every frame. A player who stays on it ends at Prime's bottom,
    // 1 m under the lava (standing in the lava), and it rises once they're out of the column. Replay
    // rule Settings.PlatformRise (formats 117-122; older files keep Prime's whole sink). Guests mirror its place + heading
    // (NetState: the Hit bit says so; an older host's moves count still mirrors as before).
    public static class Prime1Platform
    {
        public sealed class PlatformSpot
        {
            public uint Id { get; set; }
            public string Name { get; set; } = "";
            // its placed pass in arena.bin (drawn at its rest place, moved by Model)
            public int Pass { get; set; } = -1;
            // collision at its rest place, MPH world triangles facing out (9 floats each)
            public float[] Tris { get; set; } = Array.Empty<float>();
            // MPH units: how far it sinks; MPH units per second down (Bottom's speed) and up (Top's)
            public float Drop { get; set; }
            public float SpeedDown { get; set; }
            public float SpeedUp { get; set; }
            // the trigger box (MPH world, fixed) and the platform's top middle at rest (MPH)
            public float[] BoxMin { get; set; } = Array.Empty<float>();
            public float[] BoxMax { get; set; } = Array.Empty<float>();
            public float[] Center { get; set; } = Array.Empty<float>();
            public float[]? Ambient { get; set; }
            public List<float[]>? Lights { get; set; }
        }

        // the replay rule (MatchStart: Settings.SinkPlatform, on unless an older replay says off)
        public static bool Sink { get; set; } = true;
        // the replay rule (MatchStart: Settings.PlatformRise, on unless an older replay says off): sinks only while ridden
        public static bool Rise { get; set; } = true;

        static readonly Dictionary<int, PlatformSpot> _rooms = new();

        internal static void SetRoom(int roomId, EchoesArena.Info? info)
        {
            lock (_rooms)
            {
                if (info?.Platform is { Tris.Length: > 0, Drop: > 0 } p) _rooms[roomId] = p;
                else _rooms.Remove(roomId);
            }
        }

        // SceneSetup.HostExtraEntities: the platform after every other entity (any multiplayer match in the room), so every
        // id before it stays
        public static IReadOnlyList<EntityBase> Extra(Scene scene, int roomId, IReadOnlyList<EntityBase> entities)
        {
            PlatformSpot? spot;
            lock (_rooms)
            {
                if (!GameState.Multiplayer || !_rooms.TryGetValue(roomId, out spot)) return entities;
            }
            var list = new List<EntityBase>(entities);
            int id = entities.Count == 0 ? 0 : entities.Max(e => e.Id) + 1;
            list.Add(new Prime1PlatformEntity(id, spot, MiningPlazaGate.Light(spot.Ambient, spot.Lights), scene));
            return list;
        }

        internal static Vector3 V(float[] a) => a.Length >= 3 ? new Vector3(a[0], a[1], a[2]) : Vector3.Zero;
    }

    public sealed class Prime1PlatformEntity : EnemyInstanceEntity
    {
        public Prime1Platform.PlatformSpot Spot { get; }
        readonly CrateLight? _light;
        readonly Vector3 _boxMin, _boxMax;
        readonly int _downSteps, _upSteps;
        // moves started (odd: down, or at the bottom), steps (60 Hz) into the current one (-1 at rest)
        int _moves, _t = -1;
        // Rise (owner 12-07): how far down it is (1/4096 MPH units, integers so every device moves it alike), how far it goes
        // and moves a step each way, and which way it heads now. _moves counts its turns (logs, tests)
        const float PosUnit = 4096;
        readonly int _posMax, _posDown, _posUp;
        int _pos;
        bool _heading;
        // a guest whose host sends the moves count (an app from before Rise): Prime's whole sink, mirrored as before
        bool _netMoves;

        bool Rising => Prime1Platform.Rise && !_netMoves;
        public int Moves => _moves;
        public bool AtTop => Rising ? _pos == 0 : _t < 0 && (_moves & 1) == 0;
        // Rise: heading down (someone is on it)
        public bool HeadingDown => Rising ? _heading : (_moves & 1) != 0;
        // how far down it is now (MPH units, 0 at rest on top)
        public float Offset
        {
            get
            {
                if (Rising) return _pos / PosUnit;
                bool down = (_moves & 1) != 0;
                if (_t < 0) return down ? Spot.Drop : 0;
                float gone = MathF.Min(Spot.Drop, _t / 60f * (down ? Spot.SpeedDown : Spot.SpeedUp));
                return down ? gone : Spot.Drop - gone;
            }
        }

        // its rest place to where it is now (row vectors)
        public Matrix4 Model => Matrix4.CreateTranslation(0, -Offset, 0);

        public Prime1PlatformEntity(int id, Prime1Platform.PlatformSpot spot, CrateLight? light, Scene scene)
            : base(new EnemyInstanceEntityData(EnemyType.HitZone, null!), NodeRef.None, scene)
        {
            Id = id;
            Spot = spot;
            _light = light;
            _boxMin = Prime1Platform.V(spot.BoxMin);
            _boxMax = Prime1Platform.V(spot.BoxMax);
            // Prime moves a platform its speed each frame and lands on the waypoint the frame the rest is shorter
            _downSteps = Math.Max(1, (int)MathF.Ceiling(spot.Drop / MathF.Max(spot.SpeedDown, 0.01f) * 60));
            _upSteps = Math.Max(1, (int)MathF.Ceiling(spot.Drop / MathF.Max(spot.SpeedUp, 0.01f) * 60));
            _posMax = Math.Max(63, (int)MathF.Round(spot.Drop * PosUnit));
            _posDown = Math.Max(1, (int)MathF.Round(spot.SpeedDown / 60 * PosUnit));
            _posUp = Math.Max(1, (int)MathF.Round(spot.SpeedUp / 60 * PosUnit));
            Position = Prime1Platform.V(spot.Center);
        }

        protected override void EnemyInitialize()
        {
            NodeRef = _scene.GetNodeRefByName(ArenaModelWriter.RoomNode);
            Flags = EnemyFlags.NoMaxDistance | EnemyFlags.Static | EnemyFlags.Invincible;
            _hurtVolumeInit = _hurtVolume = new CollisionVolume(Position.AddY(-10000), 0);
            Transform = Matrix4.Identity;
            SetCollision(MiningPlazaPillars.Shape(Spot.Tris, $"p1_platform{Spot.Id:x8}", Terrain.Metal), 0);
            UpdateCollisionTransform(0, Matrix4.Identity);
            UpdateLinkedInverse(0);
        }

        public override bool GetTargetable() => false;

        protected override bool EnemyGetDrawInfo() => true;

        public override bool Process()
        {
            if (Rising)
            {
                // down a step while someone is on it, up a step while nobody is (a guest: the host's heading, NetApply)
                if (!EchoesBreakables.Mirror)
                {
                    bool down = Prime1Platform.Sink && AnyoneIn();
                    if (down != _heading) _moves++;
                    _heading = down;
                }
                Advance();
                return base.Process();
            }
            if (_t >= 0)
            {
                _t++;
                if (_t >= ((_moves & 1) != 0 ? _downSteps : _upSteps)) _t = -1;
                Step();
            }
            // at rest (or just arrived): the next waypoint as soon as it's active (Bottom while someone is in the box, Top
            // while nobody is)
            if (_t < 0 && Prime1Platform.Sink && !EchoesBreakables.Mirror && AnyoneIn() == ((_moves & 1) == 0))
            {
                _moves++;
                _t = 0;
            }
            return base.Process();
        }

        // Rise: a step the way it heads (each frame; Tools -platformsinktest runs a guest's copy with it)
        public void Advance()
        {
            int was = _pos;
            _pos = _heading ? Math.Min(_posMax, _pos + _posDown) : Math.Max(0, _pos - _posUp);
            if (_pos != was) Step();
        }

        bool AnyoneIn()
        {
            // Rise: the box's bottom goes down with the platform, its top stays (anyone above it, up to Prime's box top)
            float sunk = Rising ? Offset : 0;
            foreach (PlayerEntity p in _scene.GetPlayerEntities())
            {
                if (p.Health == 0 || !p.LoadFlags.TestFlag(LoadFlags.Spawned)) continue;
                Vector3 q = p.Position;
                if (q.X < _boxMin.X || q.X > _boxMax.X || q.Z < _boxMin.Z || q.Z > _boxMax.Z) continue;
                float lo = q.Y + Fixed.ToFloat(p.Values.MinPickupHeight), hi = q.Y + Fixed.ToFloat(p.Values.MaxPickupHeight);
                if (hi >= _boxMin.Y - sunk && lo <= _boxMax.Y) return true;
            }
            return false;
        }

        void Step()
        {
            if (EntityCollision[0] == null) return;
            UpdateLinkedInverse(0);
            UpdateCollisionTransform(0, Model);
        }

        // a network client's platform: the host's moves (Net/NetWorld.cs). The first snapshot snaps to it; after that one
        // move more starts it moving, anything else snaps
        bool _netSeen;

        // the host's state for Net/NetWorld.cs, one byte: Rise = Up heading up, Hit set (says "place, not moves"), the 6 bits
        // its place (0 top .. 63 bottom, ~8 cm a step); before Rise: at top, the moves count
        public (bool Up, bool Hit, int Breaks) NetState => Rising
            ? (!_heading, true, (int)(((long)_pos * 63 + _posMax / 2) / _posMax))
            : (AtTop, false, _moves);

        public void NetApply(bool up, bool hit, int breaks)
        {
            _netMoves = !hit;
            if (Rising)
            {
                // a guest runs it the host's way; its own place stays unless over a step off the host's (then eased back),
                // or over 3 steps off (then put there: the first snapshot, a late join)
                if (_heading != !up) _moves++;
                _heading = !up;
                int host = (int)((long)(breaks & 63) * _posMax / 63), step = _posMax / 63, off = host - _pos;
                if (!_netSeen || Math.Abs(off) > 3 * step) _pos = host;
                else if (Math.Abs(off) > step) _pos += Math.Sign(off) * (Math.Abs(off) - step) / 2;
                Step();
                _netSeen = true;
                return;
            }
            int ahead = (breaks - (_moves & 63)) & 63;
            if (!_netSeen || ahead > 1)
            {
                _moves = breaks;
                _t = -1;
                Step();
            }
            else if (ahead == 1)
            {
                _moves = breaks;
                _t = 0;
            }
            _netSeen = true;
        }

        // what to draw now (added to the caller's list, fade 1)
        public void AddPieces(List<(Matrix4 Model, int Pass, CrateLight? Light, float Fade)> into)
        {
            if (Spot.Pass >= 0) into.Add((Model, Spot.Pass, _light, 1));
        }
    }
}
