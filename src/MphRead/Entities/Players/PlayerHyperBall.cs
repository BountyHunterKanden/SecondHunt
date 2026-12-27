using System;
using System.Buffers;
using System.Diagnostics;
using MphRead.Formats;
using MphRead.Formats.Collision;
using OpenTK.Mathematics;

namespace MphRead.Entities
{
    // recomp: Dark Samus's morph ball (docs/DARK_SAMUS_HYPER.md H1, owner 2026-10-12). Host-guarded: off unless the match
    // host sets the flags for her seat (MatchStart).
    // - HostBallJump: the jump button hops the ball off the floor as high as a bomb jump (Values.BombJumpSpeed, the speed
    //   a bomb gives its owner in CheckHitByBomb), at once and without a blast (newer Prime games' morph ball jump; the
    //   owner wants it in the campaign too, so it's its own flag).
    // - HostHyperBall: no bombs; holding the bomb button is Corruption's Hyper Ball: phazon spikes lock on to the nearest
    //   enemies in range and hurt them while it lasts, paid from Universal Ammo (a start cost, then every frame).
    // Sim: both change how a match plays (replay format 32, Settings.HyperBall). The stand-in look is drawn here (phazon
    // lightning from MPH's trail texture); the host's own look (Corruption's PhazonBallSpikes, H4) sets HostOwnHyperBallLook.
    public partial class PlayerEntity
    {
        public bool HostBallJump { get; set; }
        public bool HostHyperBall { get; set; }
        // the host draws the Hyper Ball itself (Corruption's effects): no stand-in lightning
        public bool HostOwnHyperBallLook { get; set; }
        // ... and Corruption's sounds (its hum, hits): MphRead's stand-in sounds are then not played
        public bool HostOwnHyperBallSfx { get; set; }
        // the dev launcher's solo run (MatchSettings.Solo: alone, no UA pickups to grab first): every life starts with full
        // UA, and it fills up again _hyperSoloRefillFrames after the Hyper Ball stops (for judging the drain)
        public bool HostSoloUa { get; set; }
        // Corruption's own rules (owner 2026-10-12 "Match corruption", read from MP3 main.dol + TweakBall,
        // docs/MP3_HYPER_EFFECTS_FORMATS.md section 3; replay format 34, Settings.HyperBallCorruption): every enemy in
        // reach is zapped in turn (one a frame, each then waits _corZapWait), and arcs to the surfaces around the ball kick
        // it about (every third one). Off = the starting rules above (older replays)
        public bool HostHyperBallCorruption { get; set; }

        // starting numbers (owner 2026-10-12 "start with your numbers"; 60 Hz frames)
        private const int _hyperStartCost = 15;     // UA to start (owner 12-23 "much more forgiving than that but still high cost"; was 30, then 4 a frame)
        private const int _hyperTwoFrameCost = 3;   // UA per 2 frames held: 90 a second, a full 599 lasts 6.5 s (owner 12-23: 1 a frame "too slow ... closer to the slow drain but still significantly sped up")
        private const float _hyperRange = 5f;       // lock-on reach from the ball's centre
        private const int _hyperMaxTargets = 2;
        private const int _hyperTickFrames = 15;    // a target is hurt every this many frames...
        private const int _hyperTickDamage = 12;    // ...for this much (~48 per second per target)
        private const int _hyperEmptyCooldown = 60; // ran out of UA: 1 s before it starts again
        private const int _hyperReleaseCooldown = 10;
        private const int _hyperBotReserve = 60;    // a bot starts it only with this much UA
        private const int _hyperSoloRefillFrames = 90; // HostSoloUa: full UA again 1.5 s after it stops
        // Corruption's numbers, its units turned into MPH's by Dark Samus's height (3 there, 1.7 here)
        private const float _corUnit = 1.7f / 3f;
        private const float _corRange = 7.5f * _corUnit;   // TweakBall's red-arc DamageInfo radius
        private const float _corZapWait = 0.032f;           // seconds a zapped target waits (TweakBall +0x270)
        private const int _corZapDamage = 2;                // that DamageInfo's damage (no knockback)
        private const float _corArcBox = 2 * _corUnit;      // the surfaces: triangles touching a box this far around the ball
        private const int _corArcCap = 16;                  // PhazonBallSpikes SCNT: the most arcs alive
        private const float _corArcAreaPer = 60;            // surface (Corruption units squared) a try costs: 1 / (GRAT 1 x dt)

        private bool _hyperBallHeld;      // the bomb button held this frame in the ball (HyperBallInput)
        private bool _hyperBallActive;
        private ushort _hyperBallFrames;  // frames active (the stand-in's flicker)
        private ushort _hyperBallCooldown;
        private ushort _hyperSoloRefill;
        private readonly PlayerEntity?[] _hyperTargets = new PlayerEntity?[_hyperMaxTargets];
        private readonly byte[] _hyperTargetTicks = new byte[PlayerEntity.SlotCapacity];
        private byte _hyperNetFrames;     // a client's puppet: frames the host's state still holds (NetApplyHyperBall)
        private bool _hyperBotHeld;
        private bool _hyperBotJump;
        private readonly float[] _hyperZapWait = new float[PlayerEntity.SlotCapacity];
        private readonly PlayerEntity?[] _hyperInReach = new PlayerEntity?[PlayerEntity.SlotCapacity];
        private readonly byte[] _hyperArcLife = new byte[_corArcCap];
        private readonly HyperArc[] _hyperNewArcs = new HyperArc[_corArcCap];
        private readonly System.Collections.Generic.HashSet<(MphCollisionInfo, int)> _hyperSeenTris = new();
        private int _hyperArcsLive;
        private int _hyperKickCount = 3;
        private float _hyperArea;
        private uint _hyperRng = 1;
        private ModelInstance? _hyperTrail = null;
        private int _hyperBinding = 0;

        // for tests and the draw side (H4)
        public bool HyperBallActive => _hyperBallActive;
        public PlayerEntity? HyperBallTarget(int i) => i >= 0 && i < _hyperMaxTargets ? _hyperTargets[i] : null;
        public int HyperBallDealt { get; private set; }
        // Corruption's rules, this frame (the draw side's arcs; HyperBallSimFx = the simulation chose them here): the
        // target zapped, and the arcs added to the surfaces (End and Normal in the world, Vel = the arc's start velocity
        // in Corruption units a second, world axes; Life in frames)
        public readonly record struct HyperArc(Vector3 End, Vector3 Normal, Vector3 Vel, int Life);
        public PlayerEntity? HyperBallZapped { get; private set; }
        public int HyperBallNewArcs { get; private set; }
        public HyperArc HyperBallNewArc(int i) => _hyperNewArcs[i];
        public bool HyperBallSimFx => HostHyperBallCorruption; // (a client's puppet runs them too, for its look: NetApplyHyperBall)
        public const int HyperBallTickFrames = _hyperTickFrames; // (the draw side times its lock-on arcs by it)
        public int BallJumps { get; private set; }
        // the HUD shows the ammo bar in the ball: the UA the Hyper Ball uses (owner 2026-12-23: "so the user can see what theyre
        // using"), from the morph's start to its end; not with unlimited UA (-1: nothing to count)
        public bool HostHyperBallAmmo => HostHyperBall && (IsAltForm || IsMorphing || IsUnmorphing || _scene.HostHudStandInAlt) && _ammo[UA] >= 0;
        public int HyperBallUa { get => _ammo[UA]; set => _ammo[UA] = value; } // (tests)
        public int HyperBallBombAmmo => _bombAmmo;

        // the alt form's input (PlayerInput, Samus's branch): the hop and the button held
        private void HyperBallInput()
        {
            if (HostBallJump && (Controls.Jump.IsPressed || TouchJumpPressed) && Flags1.TestFlag(PlayerFlags1.Standing))
            {
                float ySpeed = Fixed.ToFloat(Values.BombJumpSpeed);
                if (Speed.Y < ySpeed)
                {
                    Speed = Speed.WithY(ySpeed);
                    BallJumps++;
                    _soundSource.PlaySfx(Metadata.HunterSfx[(int)Hunter, (int)HunterSfx.Bounce]);
                }
            }
            if (HostHyperBall)
            {
                _hyperBallHeld = Controls.AltAttack.IsDown;
            }
        }

        // every frame of an active player (ProcessPlayer)
        private void HyperBallProcess()
        {
            if (!HostHyperBall)
            {
                return;
            }
            bool held = _hyperBallHeld;
            _hyperBallHeld = false;
            _hyperLegClock++;
            HyperBallZapped = null;
            HyperBallZappedEnemy = null;
            HyperBallNewArcs = 0;
            if (_hyperNetFrames > 0)
            {
                // a client's puppet shows the host's state (NetApplyHyperBall): on or off as the host says, and by
                // Corruption's rules its arcs and zaps chosen here as on the host, for the look only (the host hurts, and
                // its pose carries the kicks): every target in reach on this screen, not just the two the host names
                _hyperNetFrames--;
                if (_hyperBallActive)
                {
                    _hyperBallFrames++;
                    if (HostHyperBallCorruption)
                    {
                        HyperBallZap(hurt: false);
                        HyperBallSurfaceArcs(kick: false);
                    }
                }
                return;
            }
            if (HostSoloUa)
            {
                HyperBallSoloRefill();
            }
            if (_hyperBallCooldown > 0)
            {
                _hyperBallCooldown--;
            }
            bool can = _health > 0 && IsAltForm && !IsMorphing;
            if (!_hyperBallActive)
            {
                if (held && can && _hyperBallCooldown == 0 && HyperBallPayStart())
                {
                    HyperBallStart();
                }
                else
                {
                    return;
                }
            }
            else if (!held || !can)
            {
                HyperBallStop(_hyperReleaseCooldown);
                return;
            }
            else if (!HyperBallPayFrame())
            {
                HyperBallStop(_hyperEmptyCooldown);
                return;
            }
            _hyperBallFrames++;
            HyperBallFindTargets(_hyperTargets);
            if (HostHyperBallCorruption)
            {
                HyperBallZap(hurt: true);
                HyperBallZapEnemies(); // (the campaign's: PlayerHyperBallStory.cs)
                HyperBallSurfaceArcs(kick: true);
                return;
            }
            HyperLegsOldRules();
            for (int i = 0; i < _hyperTargets.Length; i++)
            {
                PlayerEntity? target = _hyperTargets[i];
                if (target == null)
                {
                    continue;
                }
                // each target's own clock: hurt on lock-on, then every _hyperTickFrames while it stays locked
                ref byte tick = ref _hyperTargetTicks[target.SlotIndex];
                if (tick == 0)
                {
                    int damage = _hyperTickDamage * (_doubleDmgTimer > 0 ? 2 : 1);
                    Vector3 dir = target.Volume.SpherePosition - Volume.SpherePosition;
                    dir = dir.LengthSquared < 1e-6f ? Vector3.Zero : dir.Normalized() * 0.1f;
                    target.TakeDamage(damage, DamageFlags.NoDmgInvuln, dir, this);
                    HyperBallDealt += damage;
                    if (!HostOwnHyperBallSfx)
                    {
                        _soundSource.PlaySfx(SfxId.ELECTRICITY);
                    }
                    tick = _hyperTickFrames;
                }
                tick--;
            }
            for (int s = 0; s < _hyperTargetTicks.Length; s++)
            {
                if (!HyperBallLocked(s))
                {
                    _hyperTargetTicks[s] = 0; // (a target that comes back is hurt at once)
                }
            }
        }

        private bool HyperBallLocked(int slot)
        {
            for (int i = 0; i < _hyperTargets.Length; i++)
            {
                if (_hyperTargets[i]?.SlotIndex == slot)
                {
                    return true;
                }
            }
            return false;
        }

        // the start: any UA at all is enough, so the ball can spend the pool to 0 (owner 12-23; under the start cost it never
        // started). Near empty the start cost gives way, so what's left burns by the frame: a start always has min(UA, 15) of it
        private bool HyperBallPayStart()
        {
            if (HyperBallFree) return true;
            return _ammo[UA] != 0 && HyperBallPay(Math.Clamp(_ammo[UA] - _hyperStartCost, 0, _hyperStartCost));
        }

        // a held frame's share of _hyperTwoFrameCost (2, 1, 2, 1...), or what's left when that's less: false only at 0 UA, so an
        // odd pool still burns to 0
        private bool HyperBallPayFrame()
        {
            if (HyperBallFree) return true;
            int cost = (_hyperBallFrames + 1) * _hyperTwoFrameCost / 2 - _hyperBallFrames * _hyperTwoFrameCost / 2;
            return _ammo[UA] != 0 && HyperBallPay(_ammo[UA] == -1 ? cost : Math.Min(cost, _ammo[UA]));
        }

        // UA: the start cost or a frame's; false (nothing paid) when there isn't enough. -1 = unlimited
        private bool HyperBallPay(int cost)
        {
            if (_ammo[UA] == -1)
            {
                return true;
            }
            if (_ammo[UA] < cost)
            {
                return false;
            }
            _ammo[UA] -= cost;
            return true;
        }

        private void HyperBallStart()
        {
            _hyperBallActive = true;
            _hyperBallFrames = 0;
            Array.Clear(_hyperTargetTicks);
            if (!HostOwnHyperBallSfx)
            {
                // the stand-in without Corruption's: the electric hum alone (owner 2026-12-25: no upsweep at the start; it was
                // DOUBLE_DAMAGE_POWER_UP)
                _soundSource.PlaySfx(SfxId.ENERGY_BALL, loop: true);
            }
        }

        private void HyperBallStop(int cooldown)
        {
            _hyperBallActive = false;
            _hyperBallCooldown = (ushort)cooldown;
            Array.Clear(_hyperTargets);
            Array.Clear(_hyperTargetTicks);
            Array.Clear(_hyperZapWait);
            _hyperArea = 0;
            if (!HostOwnHyperBallSfx)
            {
                // (ends in silence, as Corruption's does: owner 2026-12-25, no sound on letting go; it was CLOAK_OFF)
                _soundSource.StopSfx(SfxId.ENERGY_BALL);
            }
        }

        // every spawn: off, no wait
        private void HyperBallReset()
        {
            if (_hyperBallActive && !HostOwnHyperBallSfx)
            {
                _soundSource.StopSfx(SfxId.ENERGY_BALL);
            }
            _hyperBallActive = false;
            _hyperBallHeld = false;
            _hyperBallCooldown = 0;
            _hyperNetFrames = 0;
            _hyperSoloRefill = 0;
            if (HostSoloUa && _ammoMax[UA] > 0)
            {
                _ammo[UA] = _ammoMax[UA];
            }
            Array.Clear(_hyperTargets);
            Array.Clear(_hyperTargetTicks);
            Array.Clear(_hyperZapWait);
            HyperBallEnemiesReset();
            Array.Clear(_hyperArcLife);
            _hyperArcsLive = 0;
            _hyperKickCount = 3;
            _hyperArea = 0;
            _hyperRng = 0x9E3779B9u * (uint)(SlotIndex + 1); // its own stream: the match's RNG isn't touched
        }

        private void HyperBallSoloRefill()
        {
            if (_hyperBallActive || _ammo[UA] == -1 || _ammo[UA] >= _ammoMax[UA])
            {
                _hyperSoloRefill = 0;
                return;
            }
            if (++_hyperSoloRefill >= _hyperSoloRefillFrames)
            {
                _ammo[UA] = _ammoMax[UA];
                _hyperSoloRefill = 0;
            }
        }

        // the nearest enemies (alive, not a teammate) within reach with nothing solid in between (Corruption's rules: walls
        // or not); nearest first, ties by slot
        private void HyperBallFindTargets(PlayerEntity?[] into)
        {
            Array.Clear(into);
            Span<float> dist = stackalloc float[into.Length];
            Vector3 center = Volume.SpherePosition;
            float range = HostHyperBallCorruption ? _corRange : _hyperRange;
            foreach (PlayerEntity player in _scene.GetPlayerEntities())
            {
                if (player == this || player.Health == 0 || !player.LoadFlags.TestFlag(LoadFlags.Active)
                    || GameState.Teams && player.TeamIndex == TeamIndex)
                {
                    continue;
                }
                Vector3 to = player.Volume.SpherePosition;
                float d;
                if (HostHyperBallCorruption)
                {
                    // Corruption (its red pick, 0x80101b10 / 0x80317008): in reach when the target's touch box comes within
                    // the reach of the ball's centre, and nearest = the smallest gap between the ball's box and the
                    // target's (0 when they overlap; ties keep the players' order). A player's volume here is a sphere,
                    // so its box is the sphere's
                    var half = new Vector3(player.Volume.SphereRadius);
                    if (HyperBoxOut(center, to - half, to + half).LengthSquared > range * range)
                    {
                        continue;
                    }
                    var mine = new Vector3(Volume.SphereRadius);
                    d = HyperBoxGap(center - mine, center + mine, to - half, to + half);
                }
                else
                {
                    d = Vector3.DistanceSquared(center, to);
                    if (d > range * range)
                    {
                        continue;
                    }
                }
                CollisionResult res = default;
                // (Corruption's own picks no line of sight: walls don't shield a target)
                if (!HostHyperBallCorruption && CollisionDetection.CheckBetweenPoints(center, to, TestFlags.Beams, _scene, ref res))
                {
                    continue;
                }
                for (int i = 0; i < into.Length; i++)
                {
                    if (into[i] == null || d < dist[i])
                    {
                        for (int j = into.Length - 1; j > i; j--)
                        {
                            into[j] = into[j - 1];
                            dist[j] = dist[j - 1];
                        }
                        into[i] = player;
                        dist[i] = d;
                        break;
                    }
                }
            }
        }

        // how far a point is outside a box, per axis (0 inside)
        private static Vector3 HyperBoxOut(Vector3 p, Vector3 min, Vector3 max)
        {
            return Vector3.ComponentMax(Vector3.ComponentMax(min - p, p - max), Vector3.Zero);
        }

        // the gap between two boxes (Corruption's 0x80317008: the length of the per-axis gaps, 0 when they overlap)
        private static float HyperBoxGap(Vector3 minA, Vector3 maxA, Vector3 minB, Vector3 maxB)
        {
            Vector3 gap = Vector3.ComponentMax(Vector3.ComponentMax(minB - maxA, minA - maxB), Vector3.Zero);
            return gap.Length;
        }

        // Corruption's red: each frame every target's wait runs down by the frame, then the nearest enemy in reach that
        // isn't waiting is zapped (one a frame), and waits _corZapWait: a lone target about every 2 frames
        private void HyperBallZap(bool hurt)
        {
            for (int s = 0; s < _hyperZapWait.Length; s++)
            {
                _hyperZapWait[s] -= 1 / 60f;
            }
            HyperBallFindTargets(_hyperInReach);
            for (int i = 0; i < _hyperInReach.Length; i++)
            {
                PlayerEntity? target = _hyperInReach[i];
                if (target == null || _hyperZapWait[target.SlotIndex] > 0)
                {
                    continue;
                }
                if (hurt)
                {
                    int damage = _corZapDamage * (_doubleDmgTimer > 0 ? 2 : 1);
                    target.TakeDamage(damage, DamageFlags.NoDmgInvuln, Vector3.Zero, this);
                    HyperBallDealt += damage;
                }
                if (!HostOwnHyperBallSfx)
                {
                    _soundSource.PlaySfx(SfxId.ELECTRICITY);
                }
                _hyperZapWait[target.SlotIndex] = _corZapWait;
                HyperBallZapped = target;
                HyperLegToTarget(target);
                break;
            }
        }

        // Corruption's blue arcs (its SpawnSurfaceArcs): every surface triangle touching a box around the ball adds its area
        // to a running sum, which buys tries at an arc to a random point on it, each kept with the odds for its distance
        // (HyperArcOdds). Every third arc kicks the ball away from the arc's start velocity (the morph ball's jitter:
        // CPhysicsActor::ApplyImpulseWR, -800 x life x velocity on a mass of 200). Its random numbers start over each frame
        // from the seat and the frames the ball has been on, so a client's own player rolls the same kicks as the host's
        // copy of it (a client that rejoined, or a puppet, too)
        private void HyperBallSurfaceArcs(bool kick)
        {
            uint h = (uint)(SlotIndex + 1) * 0x9E3779B9u ^ (uint)_hyperBallFrames * 0x85EBCA6Bu;
            h ^= h >> 16;
            h *= 0x7FEB352Du;
            h ^= h >> 15;
            _hyperRng = h == 0 ? 1 : h;
            int live = 0;
            for (int k = 0; k < _hyperArcsLive; k++)
            {
                if (--_hyperArcLife[k] > 0)
                {
                    _hyperArcLife[live++] = _hyperArcLife[k];
                }
            }
            _hyperArcsLive = live;
            Vector3 center = Volume.SpherePosition;
            var box = new Vector3(_corArcBox);
            Vector3 lo = center - box, hi = center + box;
            System.Collections.Generic.IReadOnlyList<CollisionCandidate> cands
                = CollisionDetection.GetCandidatesForLimits(null, Vector3.Zero, 0, lo, hi, includeEntities: false, _scene);
            _hyperSeenTris.Clear();
            foreach (CollisionCandidate cand in cands)
            {
                if (cand.Collision.Info is not MphCollisionInfo info || cand.EntityCollision != null)
                {
                    continue;
                }
                Vector3 off = cand.Collision.Translation;
                for (int j = 0; j < cand.Entry.DataCount; j++)
                {
                    int index = info.DataIndices[cand.Entry.DataStartIndex + j];
                    if (!_hyperSeenTris.Add((info, index)))
                    {
                        continue;
                    }
                    CollisionData data = info.Data[index];
                    Vector3 normal = info.Planes[data.PlaneIndex].Xyz;
                    Vector3 a = info.Points[info.PointIndices[data.PointStartIndex]] + off;
                    for (int k = 1; k + 1 < data.PointIndexCount; k++)
                    {
                        Vector3 b = info.Points[info.PointIndices[data.PointStartIndex + k]] + off;
                        Vector3 c = info.Points[info.PointIndices[data.PointStartIndex + k + 1]] + off;
                        Vector3 max = Vector3.ComponentMax(Vector3.ComponentMax(a, b), c);
                        Vector3 min = Vector3.ComponentMin(Vector3.ComponentMin(a, b), c);
                        if (max.X < lo.X || min.X > hi.X || max.Y < lo.Y || min.Y > hi.Y || max.Z < lo.Z || min.Z > hi.Z)
                        {
                            continue;
                        }
                        _hyperArea += Vector3.Cross(b - a, c - a).Length / 2 / (_corUnit * _corUnit);
                        int n = (int)(HyperRand() * 2 * _hyperArea / _corArcAreaPer);
                        for (int m = 0; m < n; m++)
                        {
                            if (_hyperArcsLive >= _corArcCap)
                            {
                                _hyperArea = 0;
                                return;
                            }
                            _hyperArea -= _corArcAreaPer;
                            float u = HyperRand(), v = HyperRand();
                            Vector3 at = a * u + b * ((1 - u) * v) + c * ((1 - u) * (1 - v));
                            if (HyperRand() > HyperArcOdds((at - center).Length / _corUnit))
                            {
                                continue;
                            }
                            HyperBallAddArc(center, at, normal, kick);
                        }
                    }
                }
            }
        }

        // one arc: its life (PhazonBallSpikes SLIF 3-16 frames) and start velocity (IEMT: a direction from two random
        // angles, -4 to 4 units a second, turned to face the arc's end), then every third kicks the ball
        private void HyperBallAddArc(Vector3 center, Vector3 at, Vector3 normal, bool kick)
        {
            int life = 3 + (int)(HyperRand() * 14);
            float x = HyperRand() * MathF.Tau, y = HyperRand() * MathF.Tau;
            (float sx, float cx) = DetMathF.SinCos(x);
            (float sy, float cy) = DetMathF.SinCos(y);
            // Retro's look-at frame: +Y toward the end, Z up
            Vector3 fwd = at - center;
            fwd = fwd.LengthSquared > 1e-8f ? fwd.Normalized() : Vector3.UnitZ;
            Vector3 right = Vector3.Cross(fwd, Vector3.UnitY);
            right = right.LengthSquared > 1e-8f ? right.Normalized() : Vector3.UnitX;
            Vector3 up = Vector3.Cross(right, fwd);
            float speed = -4 + 8 * HyperRand();
            Vector3 vel = (right * (-sy * cx) + fwd * sx + up * (cx * cy)) * speed;
            _hyperArcLife[_hyperArcsLive++] = (byte)life;
            _hyperNewArcs[HyperBallNewArcs++] = new HyperArc(at, normal, vel, life);
            HyperLegAdd(at, normal, vel, life, -1);
            if (--_hyperKickCount == 0)
            {
                _hyperKickCount = 3;
                if (!kick)
                {
                    return;
                }
                // dv = -800 x life (s) x vel / mass 200, Corruption units a second -> MPH units a 30 Hz frame
                Speed += vel * (-4f * life / 60f * _corUnit / 30f);
            }
        }

        // PhazonBallParams (Corruption's curve by distance, a key a tenth of a unit; 1 and over = always)
        private static float HyperArcOdds(float dist)
        {
            int i = (int)(dist * 10);
            if (i <= 0 || i >= 50)
            {
                return 0;
            }
            return i switch
            {
                1 => 0.364f,
                2 => 0.753f,
                < 30 => 1,
                30 => 0.966f,
                31 => 0.678f,
                32 => 0.304f,
                _ => 0.195f - 0.01148f * (i - 33),
            };
        }

        // the Hyper Ball's own random numbers (xorshift, reset each spawn), so the match's RNG streams stay as they were
        private float HyperRand()
        {
            uint r = _hyperRng;
            r ^= r << 13;
            r ^= r >> 17;
            r ^= r << 5;
            _hyperRng = r;
            return (r >> 8) * (1f / 16777216f);
        }

        // a bot with the Hyper Ball (after its AI picked its buttons): no bombs, so its bomb press (an attack or a bomb jump)
        // becomes a hop when nothing is in reach, and it holds the bomb button while an enemy is
        public void HyperBallBotInput()
        {
            if (!HostHyperBall || !IsAltForm || IsMorphing)
            {
                _hyperBotHeld = false;
                _hyperBotJump = false;
                return;
            }
            bool bomb = Controls.AltAttack.IsDown;
            bool target = HyperBallAnyTarget();
            int ua = _ammo[UA];
            bool hold = target && (ua == -1 || (_hyperBallActive ? ua > 0 : ua >= _hyperBotReserve));
            Keybind alt = Controls.AltAttack;
            alt.IsPressed = hold && !_hyperBotHeld;
            alt.IsReleased = !hold && _hyperBotHeld;
            alt.IsDown = hold;
            _hyperBotHeld = hold;
            bool jump = HostBallJump && bomb && !target;
            Keybind j = Controls.Jump;
            j.IsPressed = jump && !_hyperBotJump;
            j.IsReleased = !jump && _hyperBotJump;
            j.IsDown = jump;
            _hyperBotJump = jump;
        }

        private readonly PlayerEntity?[] _hyperBotProbe = new PlayerEntity?[1];

        private bool HyperBallAnyTarget()
        {
            HyperBallFindTargets(_hyperBotProbe);
            return _hyperBotProbe[0] != null;
        }

        // network: active + the two targets' seats (+1, 0 = none), one byte each (Net/SeatAbilities)
        public byte NetHyperBall => (byte)(_hyperBallActive ? 1 : 0);
        public byte NetHyperTargets => (byte)(((_hyperTargets[0]?.SlotIndex + 1) ?? 0) | (((_hyperTargets[1]?.SlotIndex + 1) ?? 0) << 4));

        // a client: a puppet takes the host's state at once (and runs none of its own for a while); the local seat runs its
        // own (its UA and hurt come from the host anyway)
        public void NetApplyHyperBall(byte active, byte targets, bool pose)
        {
            if (!HostHyperBall || !pose)
            {
                return;
            }
            bool on = active != 0;
            if (on && !_hyperBallActive && !HostOwnHyperBallSfx)
            {
                _soundSource.PlaySfx(SfxId.ENERGY_BALL, loop: true);
            }
            else if (!on && _hyperBallActive && !HostOwnHyperBallSfx)
            {
                _soundSource.StopSfx(SfxId.ENERGY_BALL);
            }
            _hyperBallActive = on;
            int a = (targets & 0xF) - 1;
            int b = (targets >> 4) - 1;
            _hyperTargets[0] = on && a >= 0 && a < Players.Count ? Players[a] : null;
            _hyperTargets[1] = on && b >= 0 && b < Players.Count ? Players[b] : null;
            _hyperNetFrames = 30;
        }

        // Draw (alt form): the stand-in (the low poly Dark Samus; anyone without the Corruption import), in MPH's trail texture.
        // Shaped as Corruption's lightning (owner 2026-12-25: "branching, legs of electricity", it was short sparks): a leg for
        // each arc the rules above put on a surface and for each zap, those red, bent on its way (it leaves the ball with the
        // arc's velocity and comes in along the surface's normal), zigzagging, with branches off it. A leg keeps its shape for its
        // life (3-16 frames) and its ends stay on the ball and the target. Nothing here is read by the simulation
        private struct HyperLeg
        {
            public Vector3 End, Normal, Vel; // (Vel: Corruption units a second, as HyperArc's)
            public int Born, Life, Target;   // Target: the slot it holds on to, -1 = a surface, _hyperLegEnemy = Enemy
            public EnemyInstanceEntity? Enemy;
            public uint Seed;
        }

        private const int _hyperLegCap = 32;
        private const int _hyperLegPoints = 13;                  // (Corruption's SSEG: 12 segments)
        private const int _hyperBranchPoints = 6;
        private readonly HyperLeg[] _hyperLegs = new HyperLeg[_hyperLegCap];
        private int _hyperLegNext;
        private int _hyperLegClock;                              // frames, on or off
        private static readonly Vector3 _hyperLegBlue = new Vector3(0.35f, 0.75f, 1f); // phazon blue
        private static readonly Vector3 _hyperLegRed = new Vector3(1f, 0.16f, 0.12f);  // Corruption's lock-on

        private void HyperLegAdd(Vector3 end, Vector3 normal, Vector3 vel, int life, int target, EnemyInstanceEntity? enemy = null)
        {
            if (HostOwnHyperBallLook)
            {
                return;
            }
            ref HyperLeg leg = ref _hyperLegs[_hyperLegNext];
            leg.End = end;
            leg.Normal = normal;
            leg.Vel = vel;
            leg.Born = _hyperLegClock;
            leg.Life = life;
            leg.Target = target;
            leg.Enemy = enemy;
            leg.Seed = (uint)(SlotIndex * 7919 + _hyperLegClock) * 0x9E3779B9u + (uint)_hyperLegNext * 0x85EBCA6Bu;
            _hyperLegNext = (_hyperLegNext + 1) % _hyperLegCap;
        }

        // the lock-on: a red leg a zap (about every other frame on a lone target: 4 or so on it at once)
        private void HyperLegToTarget(PlayerEntity target)
        {
            uint seed = (uint)(_hyperLegClock * 31 + target.SlotIndex + 1) * 0x9E3779B9u;
            Vector3 vel = HyperLegDir(ref seed) * (4 * HyperRand(ref seed));
            HyperLegAdd(target.Volume.SpherePosition, Vector3.Zero, vel, 5 + (int)(HyperRand(ref seed) * 7), target.SlotIndex);
        }

        // older replays' rules have no arcs or zaps: legs into the air around the ball, and the targets'
        private void HyperLegsOldRules()
        {
            if ((_hyperBallFrames & 1) != 0)
            {
                return;
            }
            uint seed = (uint)(_hyperLegClock + SlotIndex * 7919) * 0x85EBCA6Bu;
            Vector3 dir = HyperLegDir(ref seed);
            dir.Y = MathF.Abs(dir.Y) * 0.8f - 0.2f;
            HyperLegAdd(Volume.SpherePosition + dir * (1 + HyperRand(ref seed) * 0.7f), dir, HyperLegDir(ref seed) * 3, 10, -1);
            for (int i = 0; i < _hyperTargets.Length; i++)
            {
                if (_hyperTargets[i] is PlayerEntity target)
                {
                    HyperLegToTarget(target);
                }
            }
        }

        private void DrawHyperBall()
        {
            if (HostOwnHyperBallLook)
            {
                return;
            }
            Vector3 center = Volume.SpherePosition;
            Span<Vector3> way = stackalloc Vector3[_hyperLegPoints];
            Span<Vector3> branch = stackalloc Vector3[_hyperBranchPoints];
            for (int i = 0; i < _hyperLegs.Length; i++)
            {
                HyperLeg leg = _hyperLegs[i];
                int age = _hyperLegClock - leg.Born;
                if (age < 0 || age >= leg.Life)
                {
                    continue;
                }
                Vector3 end = leg.End;
                Vector3 normal = leg.Normal;
                bool red = leg.Target != -1;
                if (leg.Enemy != null)
                {
                    end = leg.Enemy.HurtVolume.GetCenter();
                    normal = end - center;
                    normal = normal.LengthSquared > 1e-6f ? normal.Normalized() : Vector3.UnitY;
                }
                else if (red)
                {
                    if (leg.Target >= Players.Count || !Players[leg.Target].LoadFlags.TestFlag(LoadFlags.Active))
                    {
                        continue;
                    }
                    end = Players[leg.Target].Volume.SpherePosition;
                    normal = end - center;
                    normal = normal.LengthSquared > 1e-6f ? normal.Normalized() : Vector3.UnitY; // (past the target and back in)
                }
                if (Vector3.DistanceSquared(center, end) > 10 * 10)
                {
                    continue; // (the ball or the target respawned elsewhere)
                }
                uint seed = leg.Seed;
                HyperLegShape(way, center, end, leg.Vel * _corUnit, normal, ref seed);
                Vector3 color = red ? _hyperLegRed : _hyperLegBlue;
                float width = red ? 0.036f : 0.032f;
                DrawHyperRibbon(way, width, 0.6f * width, color);
                int branches = 1 + (int)(HyperRand(ref seed) * 2);
                float length = Vector3.Distance(center, end);
                for (int k = 0; k < branches; k++)
                {
                    // off a point on the leg's middle, on along it and out to a side
                    int at = 4 + (int)(HyperRand(ref seed) * (_hyperLegPoints - 7));
                    Vector3 along = way[at + 1] - way[at - 1];
                    along = along.LengthSquared > 1e-8f ? along.Normalized() : normal;
                    Vector3 to = along + HyperLegDir(ref seed) * 0.9f;
                    to = to.LengthSquared > 1e-4f ? to.Normalized() : along;
                    Vector3 from = way[at];
                    HyperLegShape(branch, from, from + to * (length * (0.25f + 0.25f * HyperRand(ref seed))), Vector3.Zero, Vector3.Zero, ref seed);
                    DrawHyperRibbon(branch, 0.6f * width, 0.25f * width, color);
                }
            }
        }

        private static Vector3 HyperLegDir(ref uint seed)
        {
            var dir = new Vector3(HyperRand(ref seed) * 2 - 1, HyperRand(ref seed) * 2 - 1, HyperRand(ref seed) * 2 - 1);
            return dir.LengthSquared < 1e-4f ? Vector3.UnitY : dir.Normalized();
        }

        // points along a curve from a to b (its control points: the start's velocity from a, up the normal from b), each step a
        // little uneven, pushed to the sides by a midpoint fractal
        private static void HyperLegShape(Span<Vector3> way, Vector3 a, Vector3 b, Vector3 startVel, Vector3 normal, ref uint seed)
        {
            int last = way.Length - 1;
            float length = Vector3.Distance(a, b);
            Vector3 c0 = startVel == Vector3.Zero ? a + (b - a) / 3 : a + startVel;
            Vector3 c1 = normal == Vector3.Zero ? a + (b - a) * (2 / 3f)
                : b + (normal + HyperLegDir(ref seed) * 0.6f) * (_corUnit * (1.5f + HyperRand(ref seed)));
            way[0] = a;
            way[last] = b;
            for (int i = 1; i < last; i++)
            {
                float t = (i + HyperRand(ref seed) * 0.8f - 0.4f) / last, u = 1 - t;
                way[i] = a * (u * u * u) + c0 * (3 * u * u * t) + c1 * (3 * u * t * t) + b * (t * t * t);
            }
            Span<Vector3> push = stackalloc Vector3[way.Length];
            push[0] = push[last] = Vector3.Zero;
            HyperLegFractal(push, 0, last, 0.3f * MathF.Min(length, 2.5f), ref seed);
            for (int i = 1; i < last; i++)
            {
                way[i] += push[i];
            }
        }

        private static void HyperLegFractal(Span<Vector3> push, int from, int to, float size, ref uint seed)
        {
            if (to - from < 2)
            {
                return;
            }
            int mid = (from + to) / 2;
            push[mid] = (push[from] + push[to]) / 2
                + new Vector3(HyperRand(ref seed) - 0.5f, HyperRand(ref seed) - 0.5f, HyperRand(ref seed) - 0.5f) * size;
            HyperLegFractal(push, from, mid, size * 0.6f, ref seed);
            HyperLegFractal(push, mid, to, size * 0.6f, ref seed);
        }

        // the trail texture as one strip along the points, turned to the camera, from `head` to `tail` half wide
        private void DrawHyperRibbon(ReadOnlySpan<Vector3> way, float head, float tail, Vector3 color)
        {
            if (_hyperTrail == null)
            {
                _hyperTrail = Read.GetModelInstance("trail");
                Material m = _hyperTrail.Model.Materials[0];
                _hyperBinding = _scene.BindGetTexture(_hyperTrail.Model, m.TextureId, m.PaletteId, 0);
            }
            Texture texture = _hyperTrail.Model.Recolors[0].Textures[0];
            float uvS = (texture.Width - (1 / 16f)) / texture.Width;
            float uvT = (texture.Height - (1 / 16f)) / texture.Height;
            Material material = _hyperTrail.Model.Materials[0];
            int count = 4 * way.Length;
            Vector3[] uvsAndVerts = ArrayPool<Vector3>.Shared.Rent(count);
            Vector3 side = Vector3.UnitY;
            for (int i = 0; i < way.Length; i++)
            {
                Vector3 along = way[Math.Min(i + 1, way.Length - 1)] - way[Math.Max(i - 1, 0)];
                Vector3 across = Vector3.Cross(along, _scene.CameraPosition - way[i]);
                if (across.LengthSquared > 1e-8f)
                {
                    across.Normalize();
                    side = i > 0 && Vector3.Dot(across, side) < 0 ? -across : across;
                }
                float t = i / (way.Length - 1f);
                Vector3 off = side * (head + (tail - head) * t);
                Vector3 at = way[i] - way[0];
                float s = uvS * 0.45f * (1 - t); // (the texture fades along itself: its solid half, or a leg vanishes at the ball)
                uvsAndVerts[4 * i] = new Vector3(s, 0, 0);
                uvsAndVerts[4 * i + 1] = at - off;
                uvsAndVerts[4 * i + 2] = new Vector3(s, uvT, 0);
                uvsAndVerts[4 * i + 3] = at + off;
            }
            _scene.AddRenderItem(RenderItemType.TrailMulti, 1f, _scene.HostLateId, color, material.XRepeat, material.YRepeat,
                material.ScaleS, material.ScaleT, Matrix4.CreateTranslation(way[0]), uvsAndVerts, _hyperBinding, trailCount: count);
        }

        // drawing only: never the game's RNG (a draw must not change the sim)
        private static float HyperRand(ref uint seed)
        {
            seed = seed * 1664525 + 1013904223;
            return (seed >> 8) / 16777216f;
        }
    }
}
