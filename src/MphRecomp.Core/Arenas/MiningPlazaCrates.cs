using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using MphRead;
using MphRead.Entities;
using MphRead.Formats;
using MphRead.Formats.Collision;
using MphRecomp.Multiplayer;
using OpenTK.Mathematics;

namespace MphRecomp.Arenas
{
    // Mining Plaza's seven SAND CRATEs, the shootable plants (thread 3d373d stage 3, owner 2026-10-31: "imported exactly:
    // their own animated model, the hit flash and flinch, their own debris burst, effects and sound. The plants regrow 30 s
    // after being destroyed"). Each is Echoes' own actor: its animation set's ready loop and flinch baked as placed passes
    // (MiningPlaza.Crates, at crate 0's transform; each crate drawn through its own Delta), its DCLN as entity collision
    // (players stand on it, beams hit it: BeamCollideWith), its generator's DebrisExtended pieces flown by the app
    // (CampaignRenderer.SandCrateFx.cs) with the pillar look's effects and sounds. Health and damage are EchoesBreakables'
    // (6 points; a power shot breaks it). Its drops follow Echoes' two pickup rules (RULE 1bb549fb health/missiles,
    // ec6568a0 the beams' ammo, here our UA) on the attacker's needs. It regrows 30 s after it broke, held while a player
    // stands in its spot, either growing up from the ground or fading in (FadeIn, switchable live). LAN/online guests
    // mirror the host's (Net/NetWorld.cs); the bots shoot it like the Echoes arenas' crates (PlayerEntity.HostCrateList).
    public static class MiningPlazaCrates
    {
        public sealed class CrateSpot
        {
            public uint Id { get; set; }
            // the passes of the ready loop's and the flinch's frames, at Fps
            public int[] Ready { get; set; } = Array.Empty<int>();
            public int[] Flinch { get; set; } = Array.Empty<int>();
            public float Fps { get; set; } = 12;
            // the baked frames' place (crate 0's) to this crate's (MPH, row vectors: 16 floats)
            public float[] Delta { get; set; } = Array.Empty<float>();
            // MPH: the actor's origin (its foot), its model's middle, the spot's radius and top (for the regrow hold)
            public float[] Origin { get; set; } = Array.Empty<float>();
            public float[] Center { get; set; } = Array.Empty<float>();
            public float Radius { get; set; }
            public float Top { get; set; }
            public float[] Tris { get; set; } = Array.Empty<float>();
            public float[]? Ambient { get; set; }
            public List<float[]>? Lights { get; set; }
            // its generator's pieces (EchoesTurret.GrateDebris), their placed passes, how many it makes of how many slots
            public List<TurretFx> Debris { get; set; } = new();
            public Dictionary<uint, int> DebrisPasses { get; set; } = new();
            public int DebrisCount { get; set; }
            public int DebrisSlots { get; set; }
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public float[]? DebrisAxes { get; set; }
            // its collision's terrain (footsteps, hit sparks): sand, or metal for Main Quarry's crates
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
            public bool Metal { get; set; }
            // the crates resting on this one (Prime 1: its Dead sends them Deactivate): they break with it and don't regrow
            // while it is down (owner 2026-11-20: no floating crates)
            [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
            public uint[]? Above { get; set; }
        }

        public const int Health = 6 * EchoesBreakables.Unit;

        // Main Quarry's EXPLODING CRATE (Platform 000202c9, the small 1.5 m one with the symbol; its health is the other crates' 6).
        // Its Dead also fires RadialDamage 000202cf (Plasma, damage 10, radius 10 m, knockback 5) and CameraShaker 000202cb
        // (0.3 for 0.65 s), as no other crate's does (Prime's SCLY, Metroid5.pak MREA 643d038f). Here: 10 damage to each
        // living player within the radius (Prime's 10 m at the room's scale) with a clear line from the crate's middle,
        // credited to the player who broke it, and the shake on the viewer's camera near it (as the crane's wall:
        // MainQuarryCraneEntity). Its look and sounds are the app's (CampaignRenderer.Prime1Fx.cs). Picked at load time by
        // its id (old imports have it): Main Quarry's crates are the metal ones. Blast: MatchSettings.CrateBlast, set per
        // match by MatchStart; replays before it play without it (owner 12-01: "the explosion should damage nearby players")
        public const uint ExplodingCrate = 0x000202c9;
        public const int BlastDamage = 10, BlastShakeFrames = 39;
        public const float BlastRadius = 10 * EchoesArena.DefaultScale, BlastShake = 0.3f;
        public static bool Blast { get; set; }
        // Main Quarry's two tall crates with blue lights (Platform "Platform Small Crate" 000201b6, model 9670888b, and 00020215,
        // model 4a06ab37: an 8.33 m cube at scale (0.5, 0.5, 0.75) = 4.2 x 4.2 x 6.2 m; owner 12-05, checked in Prime:
        // "the taller crates with blue lights have bigger explosion and hurt"). Prime's SCLY (Metroid5.pak MREA 643d038f): 000201b6's
        // Dead fires RadialDamage 00020212 (Plasma, 20, radius 10 m, knockback 8) and 000202c5 (AI, 15, 10 m, knockback 5), so 35;
        // 00020215's fires 000202c6 (AI, 15, 10 m, knockback 5). Each also starts Effect_Explosion (PART 63fea929 at scale 3, about
        // the crate's middle: MainQuarryCrane.Fx "tall_blast") beside every crate's Effect Explode; no shaker, no flash. Hurts as
        // the exploding crate's (flat within the radius, clear line; knockback not ported, as its). TallBlast: MatchSettings.
        // TallCrateBlast, set per match by MatchStart; replays before format 109 play without it
        public static readonly IReadOnlyDictionary<uint, int> TallCrates = new Dictionary<uint, int> { [0x000201b6] = 35, [0x00020215] = 15 };
        public static bool TallBlast { get; set; }
        // each one's Effect_Explosion (00020211, 00020213) from the crate's origin, Prime metres in MPH axes (x, z, -y); 00020215
        // stands upside down (rotation -179.5 about x), so its effect is under its origin
        public static readonly IReadOnlyDictionary<uint, Vector3> TallFxOffset = new Dictionary<uint, Vector3>
        {
            [0x000201b6] = new Vector3(-0.236f, 2.830f, -0.190f), [0x00020215] = new Vector3(-0.300f, -4.265f, -2.727f),
        };
        public const float TallFxScale = 3;
        // the blast damage a Main Quarry crate does as it breaks (0: none)
        public static int BlastDamageOf(CrateSpot spot) => !spot.Metal ? 0
            : spot.Id == ExplodingCrate ? (Blast ? BlastDamage : 0)
            : TallBlast && TallCrates.TryGetValue(spot.Id, out int d) ? d : 0;
        public const int RegrowFrames = 30 * 60, GrowFrames = 60, FlashFrames = 10;

        // the regrow's look (owner: "build both a grow-up-from-the-ground look and a fade-in look, switchable live")
        public static bool FadeIn { get; set; }

        static readonly Dictionary<int, List<CrateSpot>> _rooms = new();

        internal static void SetRoom(int roomId, EchoesArena.Info? info)
        {
            lock (_rooms)
            {
                if (info?.SandCrates is { Count: > 0 } p) _rooms[roomId] = p;
                else _rooms.Remove(roomId);
            }
        }

        public static Matrix4 M(float[] a) => a.Length < 16 ? Matrix4.Identity
            : new Matrix4(a[0], a[1], a[2], a[3], a[4], a[5], a[6], a[7], a[8], a[9], a[10], a[11], a[12], a[13], a[14], a[15]);

        public static float[] F(Matrix4 m) => new[]
        {
            m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24, m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44,
        };

        public static Vector3 V(float[] a) => a.Length >= 3 ? new Vector3(a[0], a[1], a[2]) : Vector3.Zero;

        // the drops' pickups: Echoes health 10 / 30 / 50 / 100, missiles 5 / 10, beam ammo small / normal+large
        static readonly ItemType[] Drops =
        {
            ItemType.HealthSmall, ItemType.HealthMedium, ItemType.HealthBig, ItemType.MissileSmall, ItemType.MissileBig, ItemType.UASmall, ItemType.UABig,
        };

        // SceneSetup.HostExtraEntities: a crate entity each after every other entity (any multiplayer match in the room);
        // the bots' crate list gets them after the Echoes crates' (EchoesCrates.Extra runs inside this one)
        public static IReadOnlyList<EntityBase> Extra(Scene scene, int roomId, IReadOnlyList<EntityBase> entities)
        {
            List<CrateSpot>? spots;
            lock (_rooms)
            {
                if (!GameState.Multiplayer || !_rooms.TryGetValue(roomId, out spots)) return entities;
            }
            var list = new List<EntityBase>(entities);
            int id = entities.Count == 0 ? 0 : entities.Max(e => e.Id) + 1;
            var mine = new List<EnemyInstanceEntity>();
            foreach (CrateSpot s in spots)
            {
                var e = new MiningPlazaCrateEntity(id++, s, MiningPlazaPillars.Light(s.Ambient, s.Lights), scene);
                list.Add(e);
                mine.Add(e);
            }
            foreach (MiningPlazaCrateEntity e in mine.Cast<MiningPlazaCrateEntity>())
            {
                if (e.Spot.Above == null) continue;
                foreach (uint up in e.Spot.Above)
                {
                    if (mine.FirstOrDefault(m => ((MiningPlazaCrateEntity)m).Spot.Id == up) is not MiningPlazaCrateEntity top) continue;
                    e.AboveMe.Add(top);
                    top.UnderMe.Add(e);
                }
            }
            PlayerEntity.HostCrateList = (PlayerEntity.HostCrateList ?? Array.Empty<EnemyInstanceEntity>()).Concat(mine).ToArray();
            foreach (ItemType t in Drops) scene.LoadModel(Metadata.Items[(int)t]);
            return list;
        }

        // ---- Echoes' drop rules on a player's needs ----

        // (11-20) the health crates dropped for a player and still lying there counts as theirs when the next crate rolls
        // (owner 2026-11-20: at low health, breaking crate after crate without picking anything up made every one a 100
        // health). MatchSettings.CrateHealthPending, set per match by MatchStart; replays before format 98 play without it
        public static bool PendingHealth { get; set; }
        static readonly ConditionalWeakTable<PlayerEntity, List<ItemInstanceEntity>> _pending = new();

        internal static void Dropped(PlayerEntity p, ItemInstanceEntity item)
        {
            if (Heals(item.ItemType) > 0) _pending.GetOrCreateValue(p).Add(item);
        }

        // what a health pickup heals in a match (PlayerProcess.cs _healthPickupAmounts)
        static int Heals(ItemType t) => t switch
        {
            ItemType.HealthMedium => 30,
            ItemType.HealthSmall => 60,
            ItemType.HealthBig => 100,
            _ => 0,
        };

        // the player's health with their uncollected crate health in it (taken or gone: DespawnTimer 0)
        static int WithPending(PlayerEntity p)
        {
            int hp = p.Health;
            if (_pending.TryGetValue(p, out List<ItemInstanceEntity>? list))
            {
                list.RemoveAll(i => i.DespawnTimer == 0);
                foreach (ItemInstanceEntity i in list) hp += Heals(i.ItemType);
            }
            return Math.Min(hp, p.HealthMax);
        }

        // RULE 1bb549fb (health and missiles): the first condition that holds rolls its chance; RULE ec6568a0 (the beams'
        // ammo, our UA) by the UA share: each line rolls its own chance and count
        internal static List<ItemType> PickDrops(PlayerEntity? p)
        {
            var got = new List<ItemType>();
            bool Roll(int pct) => Rng.GetRandomInt2(100) < (uint)pct;
            int Count(int lo, int hi) => lo + (int)Rng.GetRandomInt2((uint)(hi - lo + 1));
            if (p == null) return got;
            int health = PendingHealth ? WithPending(p) : p.Health;
            float hp = p.HealthMax > 0 ? 100f * health / p.HealthMax : 100;
            int cap = Math.Max(1, (int)p.Values.MpAmmoCap);
            int missiles = p.HostAmmo(1), ua = p.HostAmmo(0);
            bool needMsl = missiles < cap, needHlt = health < p.HealthMax;
            if (hp < 20) { if (Roll(75)) got.Add(ItemType.HealthBig); }
            else if (needMsl && missiles == 0) { if (Roll(80)) got.Add(ItemType.MissileBig); }
            else if (hp < 50) { if (Roll(50)) got.Add(ItemType.HealthMedium); }
            else if (hp < 75) { if (Roll(30)) got.Add(ItemType.HealthBig); }
            else if (needMsl) { if (Roll(30)) got.Add(ItemType.MissileSmall); }
            else if (needHlt) { if (Roll(60)) got.Add(ItemType.HealthSmall); }
            float uaPct = 100f * ua / cap;
            void Add(ItemType t, int pct, int lo, int hi)
            {
                if (!Roll(pct)) return;
                for (int n = Count(lo, hi); n > 0; n--) got.Add(t);
            }
            if (uaPct < 25)
            {
                Add(ItemType.UABig, 50, 1, 2);
                Add(ItemType.UABig, 50, 1, 1);
            }
            else if (uaPct < 50)
            {
                Add(ItemType.UABig, 50, 1, 1);
                Add(ItemType.UASmall, 80, 1, 2);
            }
            else Add(ItemType.UASmall, 25, 1, 1);
            // (11-01) one crate, one pickup: the first thing its rolls came up with (health or missiles, else beam ammo). Every roll
            // above still happens, so the random stream is the old one; on with format 78 so older replays keep their bundles
            if (PlayerEntity.HostBotLedgeLand && got.Count > 1) got.RemoveRange(1, got.Count - 1);
            return got;
        }
    }

    public sealed class MiningPlazaCrateEntity : EnemyInstanceEntity
    {
        public MiningPlazaCrates.CrateSpot Spot { get; }
        public CrateLight? Light { get; }
        public Vector3 Origin { get; }
        readonly Vector3 _center; // its middle; Position is zeroed by Transform = Identity in EnemyInitialize
        // (11-01) aim, bombs and drops at its middle: on with format 78 like PlayerEntity.HostBotLedgeLand, so older replays keep
        // the zeroed Position they were recorded with
        Vector3 Mid => PlayerEntity.HostBotLedgeLand ? _center : Position;
        readonly Matrix4 _delta;
        int _hp = MiningPlazaCrates.Health;
        // frames: until it regrows (broken), since it regrew (the grow / fade), since the last hit, the clips' time
        int _timer, _grow = MiningPlazaCrates.GrowFrames, _sinceHit = 1000, _anim, _flinch = -1;
        readonly List<BombEntity> _bombs = new(), _gone = new();

        public bool Up { get; private set; } = true;
        public int Breaks { get; private set; }
        // the crates resting on this one and the ones it rests on (CrateSpot.Above)
        internal readonly List<MiningPlazaCrateEntity> AboveMe = new(), UnderMe = new();
        public bool Flash => Up && _sinceHit < MiningPlazaCrates.FlashFrames;
        // Main Quarry's exploding crate or a tall one, with its blast rule on (MiningPlazaCrates.BlastDamageOf)
        public bool Exploding => MiningPlazaCrates.BlastDamageOf(Spot) > 0;
        int _shake;
        public bool Hit => _sinceHit == 0;

        public MiningPlazaCrateEntity(int id, MiningPlazaCrates.CrateSpot spot, CrateLight? light, Scene scene)
            : base(new EnemyInstanceEntityData(EnemyType.HitZone, null!), MphRead.Formats.Culling.NodeRef.None, scene)
        {
            Id = id;
            Spot = spot;
            Light = light;
            _delta = MiningPlazaCrates.M(spot.Delta);
            Origin = MiningPlazaCrates.V(spot.Origin);
            // its middle: the bots aim at it (PlayerAiCrates: GetPosition)
            Position = _center = spot.Center.Length == 3 ? MiningPlazaCrates.V(spot.Center) : Origin;
        }

        protected override void EnemyInitialize()
        {
            NodeRef = _scene.GetNodeRefByName(ArenaModelWriter.RoomNode);
            Flags = EnemyFlags.NoMaxDistance | EnemyFlags.Static | EnemyFlags.Invincible;
            _hurtVolumeInit = _hurtVolume = new CollisionVolume(Position.AddY(-10000), 0);
            Transform = Matrix4.Identity;
            SetCollision(MiningPlazaPillars.Shape(Spot.Tris, $"plaza_crate{Spot.Id:x8}", Spot.Metal ? Terrain.Metal : Terrain.Sand), 0);
            UpdateCollisionTransform(0, Matrix4.Identity);
            UpdateLinkedInverse(0);
        }

        public override bool GetTargetable() => Up;
        public override void GetPosition(out Vector3 position) => position = Mid;

        protected override bool EnemyGetDrawInfo() => true;

        public override bool Process()
        {
            _anim++;
            if (_sinceHit < 1000) _sinceHit++;
            if (_flinch >= 0 && ++_flinch >= Spot.Flinch.Length * 60 / Math.Max(1, Spot.Fps)) _flinch = -1;
            if (_grow < MiningPlazaCrates.GrowFrames) _grow++;
            if (_shake > 0)
            {
                // the blast's shake on the viewer's camera, full within the blast's reach (a guest's too: its own camera)
                _shake--;
                if (PlayerEntity.Main is { } me)
                {
                    float d2 = (me.Position - Mid).LengthSquared, near = MiningPlazaCrates.BlastRadius * MiningPlazaCrates.BlastRadius;
                    me.CameraInfo.SetShake(MiningPlazaCrates.BlastShake * MathF.Min(1, near / MathF.Max(d2, 1)));
                }
            }
            if (EchoesBreakables.Mirror)
            {
                _bombs.Clear();
                return base.Process();
            }
            if (Up)
            {
                foreach (BombEntity bomb in _scene.GetBombEntities())
                {
                    if (!bomb.Flags.TestFlag(BombFlags.Exploded) || _bombs.Contains(bomb)) continue;
                    _bombs.Add(bomb);
                    if (Vector3.Distance(bomb.Position, Mid) <= bomb.Radius + Spot.Radius) Damage(EchoesBreakables.BombDamage, bomb.Owner as PlayerEntity);
                }
            }
            _gone.Clear();
            foreach (BombEntity b in _bombs)
            {
                if (!b.Flags.TestFlag(BombFlags.Exploded)) _gone.Add(b);
            }
            foreach (BombEntity b in _gone) _bombs.Remove(b);
            if (!Up)
            {
                if (_timer > 0) _timer--;
                if (Occupied() || UnderMe.Any(u => !u.Up)) _timer = Math.Max(_timer, 1);
                if (_timer == 0) Restore();
            }
            return base.Process();
        }

        // a living player in the spot (its cylinder: radius, foot to top)
        bool Occupied()
        {
            float bottom = Origin.Y - 0.5f, top = Spot.Top;
            foreach (PlayerEntity p in _scene.GetPlayerEntities())
            {
                if (p.Health == 0) continue;
                Vector3 c = p.Volume.SpherePosition;
                float r = p.Volume.SphereRadius;
                float dx = c.X - Origin.X, dz = c.Z - Origin.Z;
                float reach = Spot.Radius + r;
                if (dx * dx + dz * dz <= reach * reach && c.Y - r <= top && c.Y + 1.6f >= bottom) return true;
            }
            return false;
        }

        void Damage(int damage, PlayerEntity? by)
        {
            if (!Up) return;
            _sinceHit = 0;
            _flinch = 0; // every shot restarts the flinch, as in Echoes: it answers each hit, not only the first
            _hp -= damage;
            if (_hp <= 0) Break(by);
        }

        // live: seen breaking (a guest's first snapshot of a crate already down isn't: no shake)
        void Break(PlayerEntity? by, bool live = true)
        {
            Up = false;
            Breaks++;
            _timer = MiningPlazaCrates.RegrowFrames;
            if (EntityCollision[0]?.Collision is { } c) c.Active = false;
            if (Exploding && live && Spot.Id == MiningPlazaCrates.ExplodingCrate) _shake = MiningPlazaCrates.BlastShakeFrames; // (only its CameraShaker)
            if (EchoesBreakables.Mirror) return;
            if (Exploding) Blast(by);
            // the drops: on the attacker's needs, else the nearest living player's
            PlayerEntity? need = by;
            if (need == null || need.Health == 0)
            {
                float best = float.MaxValue;
                foreach (PlayerEntity p in _scene.GetPlayerEntities())
                {
                    if (p.Health == 0) continue;
                    float d = Vector3.DistanceSquared(p.Position, Mid);
                    if (d < best)
                    {
                        best = d;
                        need = p;
                    }
                }
            }
            List<ItemType> drops = MiningPlazaCrates.PickDrops(need);
            for (int i = 0; i < drops.Count; i++)
            {
                // more than one: around the middle, a little apart
                Vector3 at = Mid;
                if (drops.Count > 1)
                {
                    float a = MathF.Tau * i / drops.Count;
                    at += new Vector3(MathF.Cos(a), 0, MathF.Sin(a)) * 0.6f;
                }
                ItemInstanceEntity? item = ItemSpawnEntity.SpawnItem(drops[i], at, NodeRef, EchoesCrateEntity.DropFrames, _scene);
                if (item != null && need != null && MiningPlazaCrates.PendingHealth) MiningPlazaCrates.Dropped(need, item);
            }
            // the crates resting on it go too (their own break: debris, sound, drops)
            foreach (MiningPlazaCrateEntity top in AboveMe)
            {
                if (top.Up) top.Break(by);
            }
        }

        // the exploding crate's or a tall crate's RadialDamage (MiningPlazaCrates.BlastDamageOf): host only, its own collision already off
        void Blast(PlayerEntity? by)
        {
            int damage = MiningPlazaCrates.BlastDamageOf(Spot);
            Vector3 at = Mid;
            foreach (PlayerEntity p in _scene.GetPlayerEntities())
            {
                if (p.Health == 0) continue;
                Vector3 to = p.Volume.SpherePosition;
                Vector3 dir = to - at;
                if (dir.Length >= MiningPlazaCrates.BlastRadius) continue;
                CollisionResult discard = default;
                if (CollisionDetection.CheckBetweenPoints(at, to, TestFlags.Beams, _scene, ref discard)) continue;
                p.TakeDamage(damage, DamageFlags.NoDmgInvuln, dir.LengthSquared > 1e-6f ? dir.Normalized() : null, by);
            }
        }

        void Restore()
        {
            Up = true;
            _hp = MiningPlazaCrates.Health;
            _grow = 0;
            _flinch = -1;
            _sinceHit = 1000;
            if (EntityCollision[0]?.Collision is { } c) c.Active = true;
        }

        public override void HandleMessage(MessageInfo info)
        {
            if (info.Message == Message.BeamCollideWith && Up && !EchoesBreakables.Mirror && info.Sender is BeamProjectileEntity beam
                && beam.Owner?.Type != EntityType.EnemyInstance)
            {
                Damage(EchoesBreakables.Damage(beam.Beam, beam.Damage, beam.Flags.TestFlag(BeamFlags.Charged)), beam.Owner as PlayerEntity);
            }
        }

        // a network client's crate: the host's state (Net/NetWorld.cs); down in the first snapshot: already down there
        int _netBreaks = -1;
        public void NetApply(bool up, bool hit, int breaks)
        {
            bool first = _netBreaks < 0;
            if (_netBreaks >= 0 && breaks != _netBreaks && Up) Break(null);
            _netBreaks = breaks;
            Breaks = breaks;
            if (up && !Up) Restore();
            else if (!up && Up)
            {
                Break(null, live: !first);
                Breaks = breaks;
            }
            // (the host sends its flash, several frames long: a new hit is its rising edge)
            if (hit && !_netHit && Up)
            {
                _sinceHit = 0;
                _flinch = 0;
            }
            _netHit = hit;
        }
        bool _netHit;

        // the regrow's share (1: whole)
        public float Grown => Math.Clamp(_grow / (float)MiningPlazaCrates.GrowFrames, 0, 1);

        // what to draw now: the frame's model (from the baked place), its pass, light and fade (negative: blended), added to
        // the caller's list (drawn twice a frame: no iterator garbage, frame dips 2026-11-01)
        public void AddPieces(List<(Matrix4 Model, int Pass, CrateLight? Light, float Fade)> into)
        {
            if (!Up) return;
            int[] clip = _flinch >= 0 && Spot.Flinch.Length > 0 ? Spot.Flinch : Spot.Ready;
            if (clip.Length == 0) return;
            int t = _flinch >= 0 ? _flinch : _anim;
            int frame = (int)(t * Spot.Fps / 60f);
            int pass = clip[_flinch >= 0 ? Math.Min(frame, clip.Length - 1) : frame % clip.Length];
            Matrix4 m = _delta;
            float fade = 1, g = Grown;
            if (g < 1)
            {
                // eased: quick at first, settling
                float k = 1 - (1 - g) * (1 - g);
                if (MiningPlazaCrates.FadeIn) fade = k >= 0.998f ? 1 : -Math.Max(0.01f, k);
                else
                {
                    float s = 0.05f + 0.95f * k;
                    m = m * Matrix4.CreateTranslation(-Origin) * Matrix4.CreateScale(s) * Matrix4.CreateTranslation(Origin);
                }
            }
            into.Add((m, pass, Light, fade));
        }
    }
}
