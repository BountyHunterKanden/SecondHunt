using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using MphRead.Entities;
using MphRead.Formats;
using MphRecomp.Campaign;
using MphRecomp.Multiplayer;
using MphRecomp.Replay;
using OpenTK.Mathematics;

namespace MphRead
{
    // -trueefficiencytest (2026-12-12): RESULTS efficiency counts "true" hits (owner 12-12: "i think we should fix it
    // to give "true" efficiency. can we do this without changing math or values but just "fix" how its presented or counted?").
    // Each shot carries an allowance (what it added to BeamDamageMax, BeamShotCredit.cs); a hit adds at most what is left of it.
    // Headless, real Spawn and hit paths, in Combat Hall: seat 0 Samus (local, still) and seat 2 Kanden are targets, seat 1
    // Sylux owns the shots. Each case zeroes the shooter's counters, fires, steps, and checks BeamDamageMax (fired) and
    // BeamDamageDealt exactly:
    //   a miss then a headshot (zoomed Imperialist: credits its counted 72, not its 200: 50%, the old count read 100%)
    //   Shock Coil misses then a lock-on burn (the +4 ramp counted only as each shot's allowance)
    //   splash-only hit; splash on two players (one allowance for the whole shot)
    //   Judicator bounce that hits / misses (counted once as fired, the bounce shares the shot's allowance)
    //   charged Judicator ice wave on two players (one allowance)
    //   Weavel Halfturret beam (adds 0; never counted as fired)
    //   online claimed hit on a shot the host's copy missed (adds the shot's allowance) and a claimed headshot upgrade (adds nothing)
    //   falloff-to-0 direct hit (counts, owner ruling 12-12), spawn-protected target (miss)
    //   the allowance rides along in a snapshot (SimSnapshot: the walk replay checkpoints and keyframes use; shared references kept)
    //   teammate hit, friendly fire on and off (never counts), in a Teams match
    internal static class TrueEfficiencyTest
    {
        private static readonly List<string> _errors = new();
        private static readonly List<BeamProjectileEntity> _spawned = new();

        public static void Run(string[] args)
        {
            Trace.Listeners.Clear(); // MphRead's Debug.Asserts would end this Debug process (as ShockCoilHeadTest)
            if (!ToolPaths.UseDesktopExtraction())
            {
                return;
            }
            Action<BeamProjectileEntity>? before = BeamProjectileEntity.HostSpawned;
            BeamProjectileEntity.HostSpawned = b => { before?.Invoke(b); _spawned.Add(b); };
            try
            {
                Battle();
                Teams(friendlyFire: true);
                Teams(friendlyFire: false);
            }
            finally
            {
                BeamProjectileEntity.HostSpawned = before;
            }
            foreach (string e in _errors)
            {
                Console.WriteLine($"  FAIL: {e}");
            }
            Console.WriteLine(_errors.Count == 0 ? "PASS trueefficiencytest" : $"FAIL trueefficiencytest ({_errors.Count})");
        }

        private static void Check(string what, bool ok, string detail)
        {
            Console.WriteLine($"  [{(ok ? "ok" : "FAIL")}] {what}: {detail}");
            if (!ok)
            {
                _errors.Add($"{what}: {detail}");
            }
        }

        private static T GetField<T>(object o, string name) =>
            (T)o.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(o)!;

        private static void SetField(object o, string name, object value) =>
            o.GetType().GetField(name, BindingFlags.NonPublic | BindingFlags.Instance)!.SetValue(o, value);

        private sealed class Rig
        {
            public CampaignHost Host = null!;
            public PlayerEntity Shooter = null!;
            public int Seat => Shooter.SlotIndex;
            public int Max => GameState.BeamDamageMax[Seat];
            public int Dealt => GameState.BeamDamageDealt[Seat];

            public void Step(int frames = 1)
            {
                for (int i = 0; i < frames && !Host.Ended; i++)
                {
                    Host.Step(default);
                }
            }

            public void Zero()
            {
                GameState.BeamDamageMax[Seat] = 0;
                GameState.BeamDamageDealt[Seat] = 0;
                _spawned.Clear();
            }

            public EquipInfo Equip(WeaponInfo w) =>
                new EquipInfo { Weapon = w, InfiniteAmmo = true, Beams = SceneSetup.CreateBeamList(16, Host.Scene) };

            public void Fire(EquipInfo equip, Vector3 start, Vector3 target, EntityBase? owner = null, PlayerEntity? node = null,
                BeamSpawnFlags flags = BeamSpawnFlags.None)
            {
                BeamProjectileEntity.Spawn(owner ?? Shooter, equip, start, (target - start).Normalized(), flags,
                    (node ?? Shooter).NodeRef, Host.Scene);
            }
        }

        private static Vector3 Middle(PlayerEntity p)
        {
            p.GetPosition(out Vector3 m);
            return m;
        }

        private static CampaignHost Start(MatchSettings settings, out PlayerEntity me)
        {
            CampaignHost host = CampaignHost.StartMatch(settings);
            me = PlayerEntity.Players[0];
            for (int f = 0; f < 600 && me.Health == 0; f++)
            {
                host.Step(new CampaignInput { Buttons = f % 2 == 0 ? CampaignButtons.Shoot : 0 });
            }
            for (int f = 0; f < 300; f++)
            {
                host.Step(default); // past spawn protection
            }
            return host;
        }

        private static void Battle()
        {
            var settings = new MatchSettings { Mode = GameMode.Battle, Arena = MatchArenas.Find("Combat Hall")!.Name, TimeLimitSeconds = 600 };
            settings.Players.Add(new MatchPlayer { Hunter = Hunter.Samus, Nickname = "Target" });
            settings.Players.Add(new MatchPlayer { Hunter = Hunter.Sylux, Nickname = "Shooter" });
            settings.Players.Add(new MatchPlayer { Hunter = Hunter.Kanden, Nickname = "Target2" });
            using CampaignHost host = Start(settings, out PlayerEntity me);
            var rig = new Rig { Host = host, Shooter = PlayerEntity.Players[1] };
            PlayerEntity two = PlayerEntity.Players[2];
            // shots come from `face` (a level direction with 7 clear in front of her middle and feet), seat 2 stands 1.6 to her
            // `side` (clear too): splash and ice wave on two players
            bool Clear(Vector3 a, Vector3 b)
            {
                CollisionResult res = default;
                return !CollisionDetection.CheckBetweenPoints(a, b, TestFlags.Beams, host.Scene, ref res);
            }
            Vector3 face = Vector3.Zero, side = Vector3.Zero;
            for (int i = 0; i < 16 && face == Vector3.Zero; i++)
            {
                float t = MathF.PI * 2 * i / 16;
                var d = new Vector3(MathF.Cos(t), 0, MathF.Sin(t));
                var s1 = Vector3.Cross(d, Vector3.UnitY).Normalized();
                foreach (Vector3 s in new[] { s1, -s1 })
                {
                    if (face == Vector3.Zero && Clear(Middle(me), Middle(me) + d * 7) && Clear(me.Position + Vector3.UnitY * 0.2f,
                        me.Position + Vector3.UnitY * 0.2f + d * 7) && Clear(Middle(me), Middle(me) + s * 2.5f)
                        && Clear(Middle(me) + d * 4, Middle(me) + d * 4 + s * 4))
                    {
                        face = d;
                        side = s;
                    }
                }
            }
            if (face == Vector3.Zero)
            {
                Check("setup", false, $"no open direction around {me.Position}");
                return;
            }
            two.Spawn(me.Position + side * 1.6f, -face, Vector3.UnitY, me.NodeRef, respawn: true);
            rig.Step(240); // past seat 2's spawn protection
            Console.WriteLine($"Battle, Combat Hall: target {me.Position} hp {me.Health}, target2 {two.Position} hp {two.Health}, "
                + $"shooter seat {rig.Seat}; damage level x{Metadata.DamageLevels[GameState.DamageLevel]}");
            bool levelOne = Metadata.DamageLevels[GameState.DamageLevel] == 1;
            void Heal()
            {
                me.Health = 900;
                two.Health = 900;
            }
            Vector3 BodyStart(PlayerEntity p) => Middle(p) + face * 4;
            Vector3 HeadStart(PlayerEntity p) => Middle(p) + Vector3.UnitY * 4 + face * 1.5f;
            Vector3 Away(Vector3 start) => start + face * 4 - side * 2; // a shot from BodyStart flying away from the targets
            int Allowance(BeamProjectileEntity b) => b.HostShotCredit?.Left ?? 0;

            WeaponInfo W(BeamType beam) => Weapons.Current.First(w => w.Beam == beam);

            // ---- plain body hit, then a miss ----
            {
                EquipInfo power = rig.Equip(W(BeamType.PowerBeam));
                rig.Zero();
                Heal();
                rig.Fire(power, BodyStart(me), Middle(me));
                int allowance = Allowance(_spawned[0]);
                rig.Step(30);
                int lost = 900 - me.Health;
                Check("body hit", lost > 0 && rig.Max == allowance && rig.Dealt == allowance,
                    $"lost {lost}, fired {rig.Max}, dealt {rig.Dealt}, allowance {allowance}");
            }

            // the old count (each hit's real damage, kept to the fired total so far) for a run of hits, from the health lost
            // per hit (damage level x1, effectiveness 1.0 in these cases: the same number the counter saw)
            int oldDealt = 0;
            void OldHit(int lostNow) => oldDealt = Math.Min(oldDealt + lostNow, rig.Max);

            // ---- a zoomed Imperialist miss, then a headshot ----
            {
                EquipInfo imp = rig.Equip(W(BeamType.Imperialist));
                imp.Zoomed = true;
                rig.Zero();
                Heal();
                oldDealt = 0;
                rig.Fire(imp, BodyStart(me), Away(BodyStart(me)));
                int allowance = Allowance(_spawned[0]);
                rig.Step(10);
                bool missed = 900 - me.Health == 0;
                _spawned.Clear();
                rig.Fire(imp, HeadStart(me), Middle(me));
                float headDamage = _spawned[0].HeadshotDamage;
                rig.Step(10);
                int lost = 900 - me.Health;
                OldHit(lost);
                bool head = me.NetLastFlags.TestFlag(DamageFlags.Headshot);
                Check("Imperialist miss then headshot", missed && head && lost > allowance && rig.Max == 2 * allowance && rig.Dealt == allowance,
                    $"headshot {head}, lost {lost} (head damage {headDamage}), fired {rig.Max}, dealt {rig.Dealt} = "
                    + $"{100 * rig.Dealt / Math.Max(rig.Max, 1)}% (allowance {allowance} each; the old count: {oldDealt} = "
                    + $"{100 * oldDealt / Math.Max(rig.Max, 1)}%)");
            }

            // ---- Shock Coil misses, then a lock-on burn ----
            {
                EquipInfo coil = rig.Equip(W(BeamType.ShockCoil));
                rig.Zero();
                Heal();
                oldDealt = 0;
                int expected = 0;
                float bodyDamage = 0;
                int hitFrames = 0;
                for (int f = 0; f < 300 && !host.Ended; f++)
                {
                    bool aimAt = f >= 60;
                    Vector3 start = BodyStart(me);
                    _spawned.Clear();
                    rig.Fire(coil, start, aimAt ? Middle(me) : Away(start));
                    int allowance = _spawned.Sum(Allowance);
                    float dmg = _spawned.Sum(b => b.Damage);
                    int hp = me.Health;
                    rig.Step();
                    if (me.Health < hp)
                    {
                        expected += allowance;
                        bodyDamage += dmg;
                        hitFrames++;
                        OldHit(hp - me.Health);
                    }
                }
                rig.Step(10);
                Check("Shock Coil misses then lock-on", hitFrames > 0 && bodyDamage > expected && rig.Dealt == expected && rig.Max > expected,
                    $"{hitFrames} hit frames, shot damage with the ramp {bodyDamage}, allowances of the hits {expected}, "
                    + $"fired {rig.Max}, dealt {rig.Dealt} = {100 * rig.Dealt / Math.Max(rig.Max, 1)}% (the old count: {oldDealt} = "
                    + $"{100 * oldDealt / Math.Max(rig.Max, 1)}%)");
            }

            // ---- splash ----
            {
                foreach (WeaponInfo w in Weapons.Current.Where(w => w.SplashDamage > 0))
                {
                    Console.WriteLine($"  (splash: {w.Description} {w.Beam}, splash {w.SplashDamage}, radius {w.UnchargedSplashRadius / 4096f})");
                }
                // the Battlehammer (no homing, unlike the missile, which would turn into her: a direct hit)
                WeaponInfo splashWeapon = W(BeamType.Battlehammer);
                float radius = splashWeapon.UnchargedSplashRadius / 4096f;
                EquipInfo splash = rig.Equip(splashWeapon);
                Console.WriteLine($"splash weapon: {splashWeapon.Description} ({splashWeapon.Beam}), damage {splashWeapon.UnchargedDamage}, "
                    + $"splash {splashWeapon.SplashDamage}, radius {radius}");
                // into the floor beside seat 0 only (seat 2 is on the far side), then between both
                Vector3 floor1 = me.Position - side * 0.8f; // 0.8 from her, 2.4 from seat 2
                rig.Zero();
                Heal();
                rig.Fire(splash, floor1 + Vector3.UnitY * 3 + face * 0.5f, floor1);
                int allowance = Allowance(_spawned[0]);
                rig.Step(60);
                int lost = 900 - me.Health, lost2 = 900 - two.Health;
                Check("splash-only hit", lost > 0 && lost2 == 0 && rig.Max == allowance && rig.Dealt > 0 && rig.Dealt <= allowance
                    && (!levelOne || rig.Dealt == Math.Min(lost, allowance)),
                    $"lost {lost} (target2 {lost2}), fired {rig.Max}, dealt {rig.Dealt}, allowance {allowance}");
                Vector3 floor2 = (me.Position + two.Position) / 2 + face * 0.9f; // 1.2 from each, off both bodies
                rig.Zero();
                Heal();
                rig.Fire(splash, floor2 + Vector3.UnitY * 3 + face * 0.3f, floor2);
                allowance = Allowance(_spawned[0]);
                rig.Step(60);
                lost = 900 - me.Health;
                lost2 = 900 - two.Health;
                Check("splash on two players", lost > 0 && lost2 > 0 && lost + lost2 > allowance && rig.Max == allowance && rig.Dealt <= allowance
                    && (!levelOne || rig.Dealt == Math.Min(lost + lost2, allowance)),
                    $"lost {lost} + {lost2}, fired {rig.Max}, dealt {rig.Dealt}, allowance {allowance}");
            }

            // ---- Judicator bounce off the floor ----
            {
                WeaponInfo jud = W(BeamType.Judicator);
                Console.WriteLine($"Judicator: {jud.Description}, damage {jud.UnchargedDamage}, splash {jud.SplashDamage}, "
                    + $"bounce weapon {jud.UnchargedRicochetWeapon?.Description ?? "none"} (damage {jud.UnchargedRicochetWeapon?.UnchargedDamage})");
                EquipInfo equip = rig.Equip(jud);
                // a floor point 2.5 in front of seat 0, fired at from its mirror so the bounce flies into her middle
                Vector3 m = Middle(me);
                Vector3 f = me.Position + face * 2.5f;
                Vector3 a = new Vector3(f.X - (m.X - f.X), f.Y + (m.Y - f.Y), f.Z - (m.Z - f.Z));
                rig.Zero();
                Heal();
                rig.Fire(equip, a, f);
                int allowance = Allowance(_spawned[0]);
                ShotCredit? credit = _spawned[0].HostShotCredit;
                rig.Step(60);
                int lost = 900 - me.Health;
                bool bounced = _spawned.Count >= 2 && _spawned.Skip(1).All(b => ReferenceEquals(b.HostShotCredit, credit));
                Check("Judicator floor bounce hits (the beam itself)", lost > 0 && rig.Max == allowance && rig.Dealt == allowance,
                    $"{_spawned.Count} beams, lost {lost}, fired {rig.Max}, dealt {rig.Dealt}, allowance {allowance}");
                // the bounce weapon's re-Spawn (OnCollision: at the end of the shot's life, or off a non-bouncing surface): a
                // shot flying away from her, made to collide 3 out with its face toward her, so the bounce flies back into her
                rig.Zero();
                Heal();
                Vector3 from = Middle(me) + face * 2.5f;
                rig.Fire(equip, from, from + face);
                allowance = Allowance(_spawned[0]);
                credit = _spawned[0].HostShotCredit;
                var wall = new CollisionResult { Position = Middle(me) + face * 3, Plane = new Vector4(-face, Vector3.Dot(-face, Middle(me) + face * 3)) };
                _spawned[0].OnCollision(wall, colWith: null);
                rig.Step(60);
                lost = 900 - me.Health;
                bounced = _spawned.Count >= 2 && _spawned.Skip(1).All(b => ReferenceEquals(b.HostShotCredit, credit));
                Check("Judicator bounce hits", bounced && lost > 0 && rig.Max == allowance && rig.Dealt == allowance,
                    $"{_spawned.Count} beams (the bounce shares the shot's allowance: {bounced}), lost {lost}, fired {rig.Max} (once), "
                    + $"dealt {rig.Dealt}, allowance {allowance}");
                // the same off the floor behind the shooter's line, flying away from everyone
                Vector3 f2 = me.Position + face * 5.5f;
                Vector3 a2 = me.Position + face * 3 + Vector3.UnitY * 1.5f;
                rig.Zero();
                Heal();
                rig.Fire(equip, a2, f2);
                allowance = Allowance(_spawned[0]);
                rig.Step(60);
                lost = 900 - me.Health + 900 - two.Health;
                Check("Judicator bounce misses", _spawned.Count >= 2 && lost == 0 && rig.Max == allowance && rig.Dealt == 0,
                    $"{_spawned.Count} beams, lost {lost}, fired {rig.Max} (once), dealt {rig.Dealt}");

                // ---- charged Judicator: the ice wave on both targets ----
                WeaponInfo? ice = Weapons.Current.FirstOrDefault(w => w.Beam == BeamType.Judicator && w.Flags.TestFlag(WeaponFlags.AoeCharged));
                if (ice != null)
                {
                    Console.WriteLine($"ice wave: {ice.Description}, charged damage {ice.ChargedDamage}");
                    equip = rig.Equip(ice);
                    equip.ChargeLevel = (ushort)(ice.FullCharge * 2);
                    Vector3 mid = (Middle(me) + Middle(two)) / 2;
                    rig.Zero();
                    Heal();
                    rig.Fire(equip, mid + face * 2.5f, mid, flags: BeamSpawnFlags.Charged);
                    allowance = rig.Max; // (the ice wave's beam is never spawned: what it added to fired)
                    rig.Step(5);
                    lost = 900 - me.Health;
                    int lost2 = 900 - two.Health;
                    Check("ice wave on two players", lost > 0 && lost2 > 0 && rig.Max == allowance && rig.Dealt == allowance,
                        $"lost {lost} + {lost2}, fired {rig.Max}, dealt {rig.Dealt}, allowance {allowance}");
                    equip.ChargeLevel = 0;
                }
                else
                {
                    Check("ice wave on two players", false, "no Judicator with the charged ice wave in this list");
                }
            }

            // ---- a Halfturret's beam ----
            {
                var turret = new HalfturretEntity(rig.Shooter, host.Scene);
                EquipInfo power = rig.Equip(W(BeamType.PowerBeam));
                rig.Zero();
                Heal();
                rig.Fire(power, BodyStart(me), Middle(me), owner: turret);
                rig.Step(30);
                int lost = 900 - me.Health;
                Check("Halfturret hit", lost > 0 && rig.Max == 0 && rig.Dealt == 0,
                    $"lost {lost}, fired {rig.Max}, dealt {rig.Dealt} (Halfturret shots were never counted as fired)");
            }

            // ---- online hit claims: a claimed hit on a shot the host's copy missed, and a claimed headshot upgrade ----
            {
                bool claimsBefore = PlayerEntity.HostHitClaims;
                PlayerEntity.HostHitClaims = true;
                rig.Shooter.HostRemote = true;
                try
                {
                    EquipInfo power = rig.Equip(W(BeamType.PowerBeam));
                    int Claimed(Vector3 start, Vector3 target)
                    {
                        _spawned.Clear();
                        SetField(rig.Shooter, "_hitClaimFiring", true);
                        rig.Fire(power, start, target);
                        SetField(rig.Shooter, "_hitClaimFiring", false);
                        SetField(rig.Shooter, "_hitClaimShotNumber", GetField<int>(rig.Shooter, "_hitClaimShotNumber") + 1);
                        return _spawned[0].HostShotNumber;
                    }
                    rig.Zero();
                    Heal();
                    int number = Claimed(BodyStart(me), Away(BodyStart(me)));
                    int allowance = Allowance(_spawned[0]);
                    rig.Step(30);
                    bool applied = PlayerEntity.HostApplyClaimedHit(rig.Seat, number, me.SlotIndex, Middle(me), head: false);
                    rig.Step();
                    int lost = 900 - me.Health;
                    Check("claimed hit (host's copy missed)", number > 0 && applied && lost > 0 && rig.Max == allowance && rig.Dealt == allowance,
                        $"shot {number}, applied {applied}, lost {lost}, fired {rig.Max}, dealt {rig.Dealt}, allowance {allowance}");

                    rig.Zero();
                    Heal();
                    number = Claimed(BodyStart(me), Middle(me));
                    allowance = Allowance(_spawned[0]);
                    rig.Step(30);
                    int bodyLost = 900 - me.Health;
                    int dealtBody = rig.Dealt;
                    applied = PlayerEntity.HostApplyClaimedHit(rig.Seat, number, me.SlotIndex, Middle(me) + Vector3.UnitY * 0.8f,
                        head: true, upgrade: true);
                    rig.Step();
                    int upgradeLost = 900 - me.Health - bodyLost;
                    Check("claimed headshot upgrade", applied && bodyLost > 0 && upgradeLost > 0 && dealtBody == allowance && rig.Dealt == allowance,
                        $"body hit lost {bodyLost} (dealt {dealtBody}), upgrade applied {applied} lost {upgradeLost} more, dealt after {rig.Dealt}, "
                        + $"allowance {allowance}");
                }
                finally
                {
                    PlayerEntity.HostHitClaims = claimsBefore;
                    rig.Shooter.HostRemote = false;
                }
            }

            // ---- falloff to 0: a direct hit that does no damage still counts ----
            {
                // every match weapon with a range uses falloff type 3 (all or nothing: 0 only past the range, GetInterpolatedValue)
                // and a shot's collisions stop at its range (Process), so no match weapon hits for 0 today (a claimed hit past the
                // range can, BeamHitClaims). To run the hit site's 0 path this Power Beam shot (counted 6) is made to deal 0.5,
                // which truncates to 0 as a falloff would
                foreach (WeaponInfo w in Weapons.Current.Where(w => w.UnchargedDistance > 0))
                {
                    Console.WriteLine($"  (range: {w.Description}, range {w.UnchargedDistance / 4096f}, falloff type {w.DamageInterpolations[0]}, "
                        + $"speed {w.UnchargedSpeed / 4096f}, lifespan {w.UnchargedLifespan})");
                }
                EquipInfo power = rig.Equip(W(BeamType.PowerBeam));
                rig.Zero();
                Heal();
                rig.Fire(power, BodyStart(me), Middle(me));
                int allowance = Allowance(_spawned[0]);
                _spawned[0].Damage = 0.5f;
                _spawned[0].HeadshotDamage = 0.5f;
                rig.Step(30);
                int lost = 900 - me.Health;
                Check("falloff-to-0 hit", allowance > 0 && lost == 0 && rig.Max == allowance && rig.Dealt == allowance,
                    $"allowance {allowance}, lost {lost}, fired {rig.Max}, dealt {rig.Dealt}");
                // the same on a spawn-protected target stays a miss
                rig.Zero();
                SetField(me, "_spawnInvulnTimer", (ushort)200);
                rig.Fire(power, BodyStart(me), Middle(me));
                _spawned[0].Damage = 0.5f;
                _spawned[0].HeadshotDamage = 0.5f;
                rig.Step(30);
                SetField(me, "_spawnInvulnTimer", (ushort)0);
                Check("falloff-to-0 hit, spawn-protected", rig.Max > 0 && rig.Dealt == 0, $"fired {rig.Max}, dealt {rig.Dealt}");
            }

            // ---- spawn protection: a miss ----
            {
                EquipInfo power = rig.Equip(W(BeamType.PowerBeam));
                rig.Zero();
                Heal();
                SetField(me, "_spawnInvulnTimer", (ushort)200);
                rig.Fire(power, BodyStart(me), Middle(me));
                rig.Step(10);
                SetField(me, "_spawnInvulnTimer", (ushort)0);
                int lost = 900 - me.Health;
                Check("spawn-protected target", lost == 0 && rig.Max > 0 && rig.Dealt == 0, $"lost {lost}, fired {rig.Max}, dealt {rig.Dealt}");
            }

            // ---- the allowance rides along in a snapshot (the walk replay checkpoints and keyframes use) ----
            {
                ReplayCheckpoints.SetUpOnce();
                WeaponInfo jud = W(BeamType.Judicator);
                EquipInfo equip = rig.Equip(jud);
                rig.Zero();
                Heal();
                Vector3 from = Middle(me) + face * 2.5f;
                rig.Fire(equip, from, from + face);
                BeamProjectileEntity parent = _spawned[0];
                int allowance = Allowance(parent);
                var wall = new CollisionResult { Position = Middle(me) + face * 3, Plane = new Vector4(-face, Vector3.Dot(-face, Middle(me) + face * 3)) };
                parent.OnCollision(wall, colWith: null);
                BeamProjectileEntity? child = _spawned.Count >= 2 ? _spawned[1] : null;
                SimSnapshot snap = SimSnapshot.Take((int)host.Frame, ReplayCheckpoints.Roots(host));
                ShotCredit? credit = parent.HostShotCredit;
                if (credit != null && child != null)
                {
                    credit.Left = 0; // spoil it after the snapshot: the allowance spent, the bounce on its own, dealt changed
                    child.HostShotCredit = new ShotCredit(99);
                    GameState.BeamDamageDealt[rig.Seat] = 77;
                }
                snap.Restore();
                bool shared = child != null && ReferenceEquals(child.HostShotCredit, parent.HostShotCredit);
                int left = parent.HostShotCredit?.Left ?? -1;
                int dealtBack = rig.Dealt;
                rig.Step(60);
                int lost = 900 - me.Health;
                Check("allowance in a snapshot", child != null && shared && left == allowance && dealtBack == 0 && lost > 0
                    && rig.Dealt == allowance && rig.Max == allowance,
                    $"restored: left {left} of {allowance}, bounce shares it {shared}, dealt {dealtBack}; then the bounce hit: lost {lost}, "
                    + $"fired {rig.Max}, dealt {rig.Dealt}");
            }
        }

        private static void Teams(bool friendlyFire)
        {
            var settings = new MatchSettings { Mode = GameMode.BattleTeams, Arena = MatchArenas.Find("Combat Hall")!.Name,
                TimeLimitSeconds = 600, FriendlyFire = friendlyFire };
            settings.Players.Add(new MatchPlayer { Hunter = Hunter.Samus, Nickname = "Mate", Team = 0 });
            settings.Players.Add(new MatchPlayer { Hunter = Hunter.Sylux, Nickname = "Shooter", Team = 0 });
            settings.Players.Add(new MatchPlayer { Hunter = Hunter.Kanden, Nickname = "Opponent", Team = 1 });
            using CampaignHost host = Start(settings, out PlayerEntity mate);
            var rig = new Rig { Host = host, Shooter = PlayerEntity.Players[1] };
            Vector3 face = new Vector3(mate.FacingVector.X, 0, mate.FacingVector.Z).Normalized();
            EquipInfo power = rig.Equip(Weapons.Current.First(w => w.Beam == BeamType.PowerBeam));
            rig.Zero();
            mate.Health = 900;
            rig.Fire(power, Middle(mate) + face * 3, Middle(mate));
            rig.Step(30);
            int lost = 900 - mate.Health;
            Check($"teammate hit, friendly fire {(friendlyFire ? "on" : "off")}",
                mate.TeamIndex == rig.Shooter.TeamIndex && (friendlyFire ? lost > 0 : lost == 0) && rig.Max > 0 && rig.Dealt == 0,
                $"teams {mate.TeamIndex}/{rig.Shooter.TeamIndex}, lost {lost}, fired {rig.Max}, dealt {rig.Dealt}");
        }
    }
}
