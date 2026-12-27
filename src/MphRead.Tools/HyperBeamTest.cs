using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using MphRead.Entities;
using MphRecomp.Campaign;
using MphRecomp.Multiplayer;
using OpenTK.Mathematics;

namespace MphRead
{
    // -hyperbeamtest: the Hyper Beam (MphRead Metadata/HyperBeam.cs + PlayerHyperBeam.cs, docs/DARK_SAMUS_HYPER.md H2), in
    // real matches on Combat Hall.
    //   setup:   Dark Samus's affinity weapon is the Hyper Beam on her affinity row; Samus picking it up gets the plain row;
    //            HyperBeam = false (replays before format 60) gives nobody it; a public build gives it as a dev one does
    //   press:   one press: one bolt, 10 damage, 4 UA, for both rows, living Corruption's 128 frames
    //   orb:     anyone else's full charge let go (owner 12-23, our own design; BeamHyperOrb.cs): ONE shot, straight, 1 u a
    //            tick, 64 damage, 25 UA, no stream; a Prime Hunter's too; let go sooner, one more plain bolt
    //   stream:  Dark Samus's full charge let go (Corruption's, main.dol 11-13): the press's bolt, then a stream of 75 shots (the release
    //            and 74 more) every 2 frames (StreamGap 1 DS frame, Corruption's every other frame) for 150 frames, 3 damage
    //            each, 1 UA a shot, one charged-fire sound for it all; fire held through it charges nothing and fires
    //            nothing more; no homing
//   curl:    each charged shot flies Corruption's PhazonBurst curl (BeamHyperWind.cs): off its line, for its PSLT 50-80
//            frames unless it hits first, walls ending it; its seed and its keys as the WPSC's
    //   partial: let go just past MinCharge: a short stream (max(0.1, charge) x StreamTime) for about 10 UA
    //   empty:   a full stream from exactly its UA runs to its end before the empty weapon switch
    //   online:  another device's charged shot, handed over as its shot event (as a match host gets a joiner's, and a client's
    //            copy of a player gets the host's), fires one orb shot along the event's line, and no stream; and still the
    //            stream when that player is Dark Samus
    //   replay:  format 60 records the Hyper Beam as played (on in every build, off where the settings say so)
    //   bots:    a Dark Samus bot given it fires streams at players, over eight matches (a Samus bot's use of it shoots is counted too)
    //   ring:    with it on, the weapon ring has 8 slots (owner 2026-11-14 Ring A): the Hyper Beam straight up, the vanilla six
    //            then the blaster clockwise, the Judicator straight down; a ring pick up equips it once held; off: 7 slots
    //   pool:    in the beam pool as the Pirate Blaster is (Settings.HyperBeamPool, owner 2026-12-23): Dark Samus touching a real
    //            affinity pickup holds it, the direct pick brings it back after another weapon (off: it doesn't), it leaves a held
    //            Omega Cannon in its slot, its HUD icon is its own, and a replay says so (format 135; 129 with it off or no
    //            Hyper Beam)
    // -hyperbeamtest <part>...: only those parts (Run's list)
    // -hyperbeamtest probe <fx dir> <folded part id> [emit frames]: no test, one imported Corruption system flown as a bolt,
    //   its billboards a line a frame (Probe)
    internal static class HyperBeamTest
    {
        public static void Run(string[] args)
        {
            Trace.Listeners.Clear(); // MphRead's Debug.Asserts would end this Debug process (as ReplayTest)
            if (args.Length >= 4 && args[1] == "probe")
            {
                Probe(args[2], Convert.ToUInt32(args[3], 16), args.Length >= 5 ? int.Parse(args[4]) : 12);
                return;
            }
            if (!ToolPaths.UseDesktopExtraction()) return;
            var errors = new List<string>();
            // (-hyperbeamtest <part>...: those parts only, so the slow ones can run side by side in processes of their own)
            var parts = new (string Name, Action<List<string>> Run)[]
            {
                ("setup", Setup), ("press", Press), ("orb", Orb), ("orbpartial", OrbPartial), ("stream", Stream), ("curl", Curl),
                ("copies", Copies), ("partial", Partial), ("empty", Empty), ("online", Online), ("replay", Replay), ("bots", Bots), ("ring", Ring),
                ("pool", Pool), ("missile", Missile), ("placed", Placed),
            };
            string[] only = args.Skip(1).ToArray();
            foreach (string name in only.Where(n => parts.All(p => p.Name != n))) errors.Add($"no part called {name}");
            foreach (var part in parts)
            {
                if (only.Length == 0 || only.Contains(part.Name)) part.Run(errors);
            }
            foreach (string e in errors) Console.WriteLine("  FAIL " + e);
            Console.WriteLine(errors.Count == 0 ? "PASS hyperbeamtest" + (only.Length == 0 ? "" : $" ({string.Join(" ", only)} only)") : $"FAIL hyperbeamtest ({errors.Count})");
        }

        // probe <fx dir> <part id> [emit frames]: an imported Corruption system (Corruption's rules) riding a frame that flies
        // 2.5 m a frame along +Y (as a PhazonBeam bolt), a line a frame: its billboards' count, size, colour and spread
        private static void Probe(string fx, uint id, int emit)
        {
            string swhc = System.IO.Path.Combine(fx, $"{id:x8}.swhc");
            if (System.IO.File.Exists(swhc))
            {
                // a swoosh (path mode, as a bolt's): its points newest first, a line a frame (y, radius, alpha)
                var w = new RetroSwoosh(MphRecomp.Import.Retro.Part.Swoosh.Load(System.IO.File.ReadAllBytes(swhc), mp3: true), 1) { Path = true };
                var spine = new List<(Vector3 Pos, float Radius, Vector4 Color)>();
                var tris = new List<RetroSwoosh.Vertex>();
                for (int f = 0; f < emit + 20; f++)
                {
                    if (f == emit) w.Emitting = false;
                    w.Place(Matrix4.CreateTranslation(0, 2.5f * Math.Min(f, emit), 0));
                    w.Step();
                    spine.Clear();
                    w.Spine(Matrix4.Identity, spine);
                    tris.Clear();
                    w.Triangles(Matrix4.Identity, tris, new Vector3(0, -5, 1));
                    var sb = new System.Text.StringBuilder($"  f{f,2}: {tris.Count / 3} tris{(w.Done ? " (done)" : "")}:");
                    foreach (var (pos, r, c) in spine) sb.Append(r < 0 ? " -" : $" {pos.Y:0.0}/{r:0.00}/{c.W:0.00}");
                    Console.WriteLine(sb.ToString());
                }
                return;
            }
            RetroParticles lib = RetroParticles.Load(fx, mp3: true);
            lib.RetroRules = true;
            var sys = new RetroParticleSystem(lib, id, Matrix4.Identity, follow: true);
            var bb = new List<RetroBillboard>();
            var models = new List<RetroModelParticle>();
            if (emit < 0)
            {
                // still (a charge orb): every 5th frame, what's drawn grouped by texture and blend (lines apart), with each
                // group's count, largest size / line length, spread from the centre and brightest alpha
                for (int f = 0; f < -emit; f++)
                {
                    sys.Step();
                    if (f % 5 != 0) continue;
                    bb.Clear();
                    sys.Collect(bb);
                    models.Clear();
                    sys.CollectModels(models);
                    var sb = new System.Text.StringBuilder($"  f{f,3}:");
                    foreach (var g in bb.GroupBy(b => (b.Texture, b.Mode, Line: b.LineEnd != Vector3.Zero, b.Sorted, b.AlphaFrom)))
                    {
                        float size = g.Max(b => g.Key.Line ? (b.LineEnd - b.Position).Length : b.Size);
                        sb.Append($" [{g.Key.Texture:x8} {g.Key.Mode}{(g.Key.Line ? " line" : "")}{(g.Key.Sorted ? " sort" : "")}"
                            + $"{(g.Key.AlphaFrom != 0 ? $" a{g.Key.AlphaFrom}" : "")} n{g.Count()} sz{size:0.000}"
                            + $" r{g.Min(b => b.Position.Length):0.000}-{g.Max(b => b.Position.Length):0.000} a{g.Max(b => b.Color.W):0.00} w{g.Max(b => b.LineWidthPx):0.0}"
                            + (g.Key.Sorted ? " {" + String.Join(" ", g.Select(b => $"{b.Size:0.00}/{b.Color.X:0.00},{b.Color.Y:0.00},{b.Color.Z:0.00},{b.Color.W:0.00}")) + "}" : "") + "]");
                    }
                    foreach (var g in models.GroupBy(m => (m.Texture, m.Additive)))
                    {
                        sb.Append($" [sq {g.Key.Texture:x8} add {g.Key.Additive} af{g.First().AlphaFrom} n{g.Count()} sc{g.Max(m => m.Transform.Row0.Xyz.Length):0.000}"
                            + $" r{g.Max(m => m.Transform.Row3.Xyz.Length):0.000} a{g.Max(m => m.Color.W):0.00} uv{g.Select(m => m.Uv).Distinct().Count()}:{g.First().Uv}"
                            + $" amed {g.Select(m => m.Color.W).OrderBy(x => x).ElementAt(g.Count() / 2):0.00} a>0.9 {g.Count(m => m.Color.W > 0.9f)} a<0.5 {g.Count(m => m.Color.W < 0.5f)}"
                            + $" rgb {String.Join(" ", g.Take(6).Select(m => $"{m.Color.X:0.00},{m.Color.Y:0.00},{m.Color.Z:0.00},{m.Color.W:0.00}"))}]");
                    }
                    Console.WriteLine(sb.ToString());
                }
                return;
            }
            for (int f = 0; f < emit + 20; f++)
            {
                if (f == emit) sys.Emitting = false;
                sys.Transform = Matrix4.CreateTranslation(0, 2.5f * Math.Min(f, emit), 0);
                sys.Step();
                bb.Clear();
                sys.Collect(bb);
                models.Clear();
                sys.CollectModels(models);
                if (models.Count > 0)
                {
                    float big = models.Max(m => m.Transform.Row0.Xyz.Length), bright = models.Max(m => m.Color.W);
                    Vector3 o = sys.Transform.Row3.Xyz;
                    float far = models.Max(m => (m.Transform.Row3.Xyz - o).Length), near = models.Min(m => (m.Transform.Row3.Xyz - o).Length);
                    Console.Write($"  dist {near:0.000}..{far:0.000} n0 {models[0].Transform.Row1.Xyz.Normalized()}");
                    Console.WriteLine($"  f{f,2}: {models.Count} squares/models, scale <= {big:0.000}, alpha <= {bright:0.00}, tex {models[0].Texture:x}, model {models[0].Model:x}, add {models[0].Additive}");
                }
                if (bb.Count == 0) { Console.WriteLine($"  f{f,2}: none{(sys.Done ? " (done)" : "")}"); continue; }
                float minY = float.MaxValue, maxY = float.MinValue, maxS = 0, maxA = 0;
                foreach (RetroBillboard b in bb)
                {
                    minY = Math.Min(minY, b.Position.Y);
                    maxY = Math.Max(maxY, b.Position.Y);
                    maxS = Math.Max(maxS, b.Size);
                    maxA = Math.Max(maxA, b.Color.W);
                }
                Console.WriteLine($"  f{f,2}: {bb.Count} boards, y {minY:0.0}..{maxY:0.0} (head {2.5f * Math.Min(f, emit):0.0}), size <= {maxS:0.00}, alpha <= {maxA:0.00}, tex {bb[0].Texture:x}, {bb[0].Mode} glow {bb[0].Glow}");
            }
        }

        private static MatchSettings Settings(bool dark, bool? hyperBeam)
        {
            var s = new MatchSettings { Mode = GameMode.Battle, Arena = MatchArenas.Find("Combat Hall")!.Name, HyperBeam = hyperBeam };
            s.Players.Add(dark
                ? new MatchPlayer { Hunter = Hunter.Samus, Character = Characters.DarkSamus.Id, Nickname = "Player1" }
                : new MatchPlayer { Hunter = Hunter.Samus, Nickname = "Player1" });
            s.Players.Add(new MatchPlayer { Hunter = Hunter.Kanden, Bot = true, BotLevel = 0 });
            return s;
        }

        private static CampaignHost Start(bool dark, bool? hyperBeam, out PlayerEntity me, out PlayerEntity other)
        {
            CampaignHost host = CampaignHost.StartMatch(Settings(dark, hyperBeam));
            me = PlayerEntity.Players[0];
            other = PlayerEntity.Players[1];
            for (int f = 0; f < 900; f++)
            {
                host.Step(default); // (spawned, past the spawn invulnerability)
            }
            return host;
        }

        private static void Ring(List<string> errors)
        {
            CampaignHost.StartMatch(Settings(dark: false, hyperBeam: false));
            if (PlayerEntity.WeaponSlotCount != 7) errors.Add($"ring: {PlayerEntity.WeaponSlotCount} slots with the Hyper Beam off");
            CampaignHost host = Start(dark: false, hyperBeam: null, out PlayerEntity me, out _);
            if (PlayerEntity.WeaponSlotCount != 8) errors.Add($"ring: {PlayerEntity.WeaponSlotCount} slots with the Hyper Beam on");
            BeamType[] order = Enumerable.Range(0, 8).Select(CampaignHost.WheelWeapon).ToArray();
            if (!order.SequenceEqual(new[] { BeamType.VoltDriver, BeamType.Battlehammer, BeamType.Imperialist, BeamType.Judicator,
                BeamType.Magmaul, BeamType.ShockCoil, BeamType.PirateBlaster, BeamType.HyperBeam }))
            {
                errors.Add($"ring: slot order {string.Join(",", order)}");
            }
            if (!Enumerable.Range(0, 8).All(i => CampaignHost.WheelSector(CampaignHost.WheelDirection(i)) == i))
            {
                errors.Add("ring: a sector's middle doesn't map back to it");
            }
            BeamType At(float x, float y) => CampaignHost.WheelWeapon(CampaignHost.WheelSector(new(x, y)));
            if (At(0, 1) != BeamType.HyperBeam || At(0, -1) != BeamType.Judicator || At(-0.7f, 0.7f) != BeamType.PirateBlaster
                || At(0.7f, 0.7f) != BeamType.VoltDriver || At(1, 0) != BeamType.Battlehammer || At(-1, 0) != BeamType.ShockCoil)
            {
                errors.Add("ring: up isn't the Hyper Beam, down the Judicator, or the diagonals / sides are off");
            }
            me.HostPickUpWeapon(ItemType.Magmaul);
            me.HostPickUpWeapon(ItemType.HyperBeam);
            var ring = new WeaponRingInput();
            BeamType Pick(System.Numerics.Vector2 stick)
            {
                for (int i = 0; i < 10; i++)
                {
                    System.Numerics.Vector2 wheel = ring.Step(true, stick, me);
                    host.Step(new CampaignInput { Buttons = CampaignButtons.WeaponMenu, WeaponWheel = wheel });
                }
                ring.Step(false, System.Numerics.Vector2.Zero, me);
                for (int i = 0; i < 30; i++) host.Step(default);
                return me.CurrentWeapon;
            }
            BeamType mag = Pick(CampaignHost.WheelDirection(4));
            BeamType hyper = Pick(new System.Numerics.Vector2(0, 1));
            BeamType none = Pick(CampaignHost.WheelDirection(3)); // the Judicator: not held, so the pick stays
            Console.WriteLine($"ring (8 slots): Magmaul sector -> {mag}, up -> {hyper}, Judicator sector (not held) -> {none}");
            if (mag != BeamType.Magmaul || hyper != BeamType.HyperBeam || none != BeamType.HyperBeam)
            {
                errors.Add("ring: the picks didn't equip as expected");
            }
        }

        // turn until a beam has a clear line `reach` units ahead (the target goes on it)
        private static void FaceClear(CampaignHost host, PlayerEntity me, float reach)
        {
            for (int f = 0; f < 600; f++)
            {
                Vector3 a = me.Volume.SpherePosition;
                Vector3 ahead = Flat(me);
                Formats.CollisionResult res = default;
                if (!Formats.CollisionDetection.CheckBetweenPoints(a, a + ahead * reach, Formats.TestFlags.Beams, host.Scene, ref res))
                {
                    return;
                }
                host.Step(new CampaignInput { AimDelta = new System.Numerics.Vector2(4, 0) });
            }
        }

        private static Vector3 Flat(PlayerEntity me) => new Vector3(me.FacingVector.X, 0, me.FacingVector.Z).Normalized();

        // one frame with the target held 3 units ahead at 150 health; returns the damage it took
        private static int Step(CampaignHost host, PlayerEntity me, PlayerEntity other, bool shoot)
        {
            other.Position = me.Position + Flat(me) * 3;
            other.Speed = Vector3.Zero;
            other.Health = 150;
            me.Health = 150; // (the bot shoots back)
            host.Step(new CampaignInput { Buttons = shoot ? CampaignButtons.Shoot : CampaignButtons.None });
            return 150 - other.Health;
        }

        private static void Setup(List<string> errors)
        {
            MatchSettings on = Settings(dark: true, hyperBeam: null);
            MatchSettings off = Settings(dark: true, hyperBeam: false);
            if (Characters.AffinityBeamFor(on, on.Players[0]) != BeamType.HyperBeam) errors.Add("setup: Dark Samus's affinity isn't the Hyper Beam");
            if (Characters.AffinityBeamFor(off, off.Players[0]) != null) errors.Add("setup: HyperBeam = false still gives her the Hyper Beam");
            if (Characters.AffinityBeamFor(on, on.Players[1]) != null) errors.Add("setup: Kanden got an app affinity weapon");
            bool saved = MphRecomp.Config.RecompSettings.PublicBuild;
            try
            {
                MphRecomp.Config.RecompSettings.PublicBuild = true;
                if (Characters.AffinityBeamFor(on, on.Players[0]) != BeamType.HyperBeam) errors.Add("setup: a public build doesn't give her the Hyper Beam");
            }
            finally
            {
                MphRecomp.Config.RecompSettings.PublicBuild = saved;
            }
            foreach ((bool dark, bool? hb, ItemType item, WeaponInfo? row, string label) in new (bool, bool?, ItemType, WeaponInfo?, string)[]
            {
                (true, null, ItemType.AffinityWeapon, HyperBeam.WeaponMPAffinity, "Dark Samus, affinity pickup"),
                (true, false, ItemType.AffinityWeapon, null, "Dark Samus, served/old replay"),
                (false, null, ItemType.HyperBeam, HyperBeam.WeaponMP, "Samus, Hyper Beam pickup"),
                (false, null, ItemType.AffinityWeapon, null, "Samus, affinity pickup"),
            })
            {
                using CampaignHost host = Start(dark, hb, out PlayerEntity me, out _);
                me.HostPickUpWeapon(item);
                Console.WriteLine($"[setup] {label}: holds {me.CurrentWeapon} ({me.EquipInfo.Weapon.Description})");
                if (row == null ? me.CurrentWeapon == BeamType.HyperBeam : me.EquipInfo.Weapon != row)
                {
                    errors.Add($"setup: {label} holds {me.EquipInfo.Weapon.Description}");
                }
            }
        }

        private static void Press(List<string> errors)
        {
            foreach (bool dark in new[] { false, true })
            {
                // (the same dice for both matches: with the first one's left over, the target, a live bot, can dodge the shot)
                Rng.SetRng1(Rng.Rng1StartValue);
                Rng.SetRng2(Rng.Rng2StartValue);
                using CampaignHost host = Start(dark, null, out PlayerEntity me, out PlayerEntity other);
                FaceClear(host, me, 4);
                me.HostPickUpWeapon(dark ? ItemType.AffinityWeapon : ItemType.HyperBeam);
                me.HostRefillUa();
                int ua = me.HostAmmo(0), dealt = 0;
                float life = 0; // (the most left on a shot of hers: its life less the frame it was made on)
                for (int f = 0; f < 30; f++)
                {
                    dealt += Step(host, me, other, shoot: f < 2);
                    life = Math.Max(life, me.EquipInfo.Beams.Take(PlayerEntity.BeamPool).Max(bm => bm.Lifespan));
                }
                int spent = ua - me.HostAmmo(0);
                string who = dark ? "Dark Samus" : "Samus";
                Console.WriteLine($"[press] {who}: dealt {dealt}, spent {spent} UA, {life * 60:0.0} frames of life seen");
                if (life * 60 < 126 || life * 60 > 128.1f) errors.Add($"press: {who}'s bolt lives {life * 60:0.0} frames, expected 128 (PSLT)");
                if (dealt != 10 || spent != 4) errors.Add($"press: {who} dealt {dealt} / spent {spent}, expected 10 / 4");
            }
        }

        private sealed record Shots(int Press, int Charge, List<(int Frame, int Damage)> Hits, int Spent, int StreamShots,
            int HeldCharge, bool Streaming, int Sounds, bool LastCharged);

        // hold fire `hold` frames (a press's bolt, then the charge), let go and watch `watch` frames; from `again` frames
        // after letting go fire is held again (-1: never). Hits are (frame after letting go, damage)
        private static bool _targetBall; // the target was morphed as the last Fire's release flew

        private static Shots Fire(CampaignHost host, PlayerEntity me, PlayerEntity other, int hold, int again = -1, int watch = 240)
        {
            int ua = me.HostAmmo(0), sounds = me.HostHyperBeamShots, press = 0, held = 0;
            for (int f = 0; f < hold; f++) press += Step(host, me, other, shoot: true);
            int charge = me.EquipInfo.ChargeLevel;
            var hits = new List<(int Frame, int Damage)>();
            _targetBall = false;
            for (int f = 0; f < watch; f++)
            {
                int d = Step(host, me, other, shoot: again >= 0 && f >= again);
                if (d > 0) hits.Add((f, d));
                if (f < 6) _targetBall |= other.IsAltForm || other.IsMorphing || other.IsUnmorphing;
                if (me.HyperBeamStreaming) held = Math.Max(held, me.EquipInfo.ChargeLevel);
            }
            return new Shots(press, charge, hits, ua - me.HostAmmo(0), me.HostHyperBeamStreamShots, held, me.HyperBeamStreaming,
                me.HostHyperBeamShots - sounds, me.HostHyperBeamLastCharged);
        }

        // the stream's shots for a release at `charge` (PlayerHyperBeam: the release's, then one each StreamGap)
        private static int StreamShotsFor(int charge)
        {
            int length = (int)(Math.Clamp(charge / (float)(HyperBeam.FullCharge * 2), 0.1f, 1f) * HyperBeam.StreamTime * 2);
            return 1 + (length - 1) / (HyperBeam.StreamGap * 2);
        }

        private static string Hits(Shots s) => string.Join(" ", s.Hits.ConvertAll(h => $"{h.Frame}:{h.Damage}"));

        // the release's hits: `count` of `damage`, each StreamGap x2 frames after the one before
        private static void CheckStream(List<string> errors, string who, Shots s, int count, int damage)
        {
            if (s.Hits.Count != count) errors.Add($"{who}: {s.Hits.Count} hits, expected {count}");
            for (int i = 0; i < s.Hits.Count; i++)
            {
                // (its curl can rise into the head: the charged headshot, one more; and lands a frame either side)
                if (s.Hits[i].Damage != damage && s.Hits[i].Damage != damage + 1)
                {
                    errors.Add($"{who}: hit {i} dealt {s.Hits[i].Damage}, expected {damage} (or the headshot's {damage + 1})");
                    break;
                }
                if (i > 0 && Math.Abs(s.Hits[i].Frame - s.Hits[i - 1].Frame - HyperBeam.StreamGap * 2) > 1)
                {
                    errors.Add($"{who}: hits {i - 1}->{i} {s.Hits[i].Frame - s.Hits[i - 1].Frame} frames apart, expected {HyperBeam.StreamGap * 2} +-1");
                    break;
                }
            }
            if (s.StreamShots != count) errors.Add($"{who}: {s.StreamShots} stream shots, expected {count}");
            if (s.Streaming) errors.Add($"{who}: still streaming {s.Hits.Count} hits later");
        }

        private static void Stream(List<string> errors)
        {
            if (HyperBeam.WeaponMPAffinity.ChargedHoming != 0 || HyperBeam.StreamMPAffinity.ChargedHoming != 0) errors.Add("stream: the stream homes");
            int full = StreamShotsFor(HyperBeam.FullCharge * 2);
            if (full != 75) errors.Add($"stream: a full charge buys {full} shots, expected 75 (2.5 s at 30 a second)");
            // the most shots any 80 frames can hold (a shot flies at most its PSLT; streams only ever come further apart)
            int alive = 1 + BeamProjectileEntity.HyperWindLifeMax / (HyperBeam.StreamGap * 2);
            if (alive > HyperBeam.StreamPool) errors.Add($"stream: up to {alive} shots alive, only {HyperBeam.StreamPool} stream slots");
            using CampaignHost host = Start(dark: true, null, out PlayerEntity me, out PlayerEntity other);
            FaceClear(host, me, 4);
            me.HostPickUpWeapon(ItemType.AffinityWeapon);
            me.HostRefillUa();
            PlayerEntity.HostOwnHyperBeamSfx = true; // (shots are counted only when the app sounds them)
            // fire is pressed and held again 10 frames into the stream, through it
            Shots s = Fire(host, me, other, hold: 170, again: 10);
            PlayerEntity.HostOwnHyperBeamSfx = false;
            const string who = "stream: Dark Samus";
            Console.WriteLine($"[{who[8..]}] the press dealt {s.Press}, charge {s.Charge}, then {s.Hits.Count} hits, {s.StreamShots} stream shots,"
                + $" spent {s.Spent} UA, {s.Sounds} shot sound(s) (last charged {s.LastCharged}), charge held through it {s.HeldCharge}; hits {Hits(s)}");
            if (s.Press != 10) errors.Add($"{who}: the press dealt {s.Press}, expected 10");
            if (s.Charge != HyperBeam.FullCharge * 2) errors.Add($"{who}: charge {s.Charge}, expected {HyperBeam.FullCharge * 2}");
            CheckStream(errors, who, s, full, 3);
            if (s.Spent != 4 + full) errors.Add($"{who}: spent {s.Spent} UA, expected {4 + full} (the press 4, the stream 1 a shot)");
            if (s.Sounds != 2 || !s.LastCharged) errors.Add($"{who}: {s.Sounds} shot sounds (last charged {s.LastCharged}), expected 2 (the press, the release)");
            if (s.HeldCharge != 0) errors.Add($"{who}: fire held through the stream charged to {s.HeldCharge}");
        }

        // anyone but Dark Samus: a full charge let go is one shot (BeamHyperOrb.cs), at a target and down the arena; hunters
        // and a Prime Hunter alike
        private static void Orb(List<string> errors)
        {
            foreach ((Hunter hunter, bool prime) in new[] { (Hunter.Samus, false), (Hunter.Trace, false), (Hunter.Samus, true) })
            {
                string who = $"orb: {(prime ? "Prime Hunter " : "")}{hunter}";
                CampaignHost Begin(out PlayerEntity me, out PlayerEntity other)
                {
                    MatchSettings set = Settings(dark: false, hyperBeam: null);
                    set.Players[0].Hunter = hunter;
                    CampaignHost h = CampaignHost.StartMatch(set);
                    me = PlayerEntity.Players[0];
                    other = PlayerEntity.Players[1];
                    for (int f = 0; f < 900; f++) h.Step(default);
                    return h;
                }
                using (CampaignHost host = Begin(out PlayerEntity me, out PlayerEntity other))
                {
                    if (prime) GameState.PrimeHunter = me.SlotIndex;
                    FaceClear(host, me, 4);
                    me.HostPickUpWeapon(ItemType.HyperBeam);
                    me.HostRefillUa();
                    PlayerEntity.HostOwnHyperBeamSfx = true;
                    int streamed = me.HostHyperBeamStreamShots;
                    Shots s = Fire(host, me, other, hold: 170);
                    PlayerEntity.HostOwnHyperBeamSfx = false;
                    if (prime && !me.IsPrimeHunter) errors.Add($"{who}: isn't the Prime Hunter");
                    if (prime) GameState.PrimeHunter = -1;
                    Console.WriteLine($"[{who}] the press dealt {s.Press}, charge {s.Charge}, then {s.Hits.Count} hit(s) ({Hits(s)}), spent {s.Spent} UA,"
                        + $" {s.Sounds} shot sounds (last charged {s.LastCharged}), {s.StreamShots - streamed} stream shots");
                    // (a Prime Hunter's damage is the mode's own multiple, checked only for one hit)
                    if (s.Hits.Count != 1 || !prime && s.Hits[0].Damage != 64) errors.Add($"{who}: hits {Hits(s)}, expected one of 64");
                    if (s.Charge != HyperBeam.FullCharge * 2) errors.Add($"{who}: charge {s.Charge}");
                    if (s.Spent != 4 + 25) errors.Add($"{who}: spent {s.Spent} UA, expected 29 (the press 4, the shot 25)");
                    if (s.Sounds != 2 || !s.LastCharged) errors.Add($"{who}: {s.Sounds} shot sounds (last charged {s.LastCharged}), expected 2");
                    if (s.Streaming || s.StreamShots != streamed) errors.Add($"{who}: it streamed");
                }
                if (prime) continue;
                using (CampaignHost host = Begin(out PlayerEntity me, out PlayerEntity other))
                {
                    FaceClear(host, me, 20);
                    me.HostPickUpWeapon(ItemType.HyperBeam);
                    me.HostRefillUa();
                    int spawned = 0, frames = 0, late = 0;
                    float off = 0, slow = float.MaxValue, fast = 0;
                    bool streaming = false, hit = false, pool = true, orb = true;
                    BeamProjectileEntity? shot = null;
                    for (int f = 0; f < 170 + 260; f++)
                    {
                        other.Position = me.Position - Flat(me) * 3; // (behind)
                        other.Health = 150;
                        me.Health = 150;
                        host.Step(new CampaignInput { Buttons = f < 170 ? CampaignButtons.Shoot : CampaignButtons.None });
                        streaming |= me.HyperBeamStreaming;
                        for (int i = 0; i < me.EquipInfo.Beams.Length; i++)
                        {
                            BeamProjectileEntity b = me.EquipInfo.Beams[i];
                            if (b.Lifespan <= 0 || !b.Flags.TestFlag(BeamFlags.Charged)) continue;
                            if (b != shot)
                            {
                                shot = b;
                                spawned++;
                                pool &= i < PlayerEntity.BeamPool;
                                orb &= b.HyperOrb && !b.HyperWind;
                            }
                            if (f > 170 + 200) late++;
                            if (b.Flags.TestFlag(BeamFlags.Collided)) { hit = true; continue; }
                            frames++;
                            Vector3 d = b.Position - b.SpawnPosition, line = b.Direction.Normalized();
                            off = Math.Max(off, (d - line * Vector3.Dot(d, line)).Length);
                            slow = Math.Min(slow, b.Velocity.Length);
                            fast = Math.Max(fast, b.Velocity.Length);
                        }
                    }
                    Console.WriteLine($"[{who}] down the arena: {spawned} charged shot(s), {frames} frames, off its line <= {off:0.00000}, {slow:0.000}-{fast:0.000} u a tick, hit a wall {hit}");
                    if (spawned != 1 || !orb) errors.Add($"{who}: {spawned} charged shots (orb {orb}), expected one orb shot");
                    if (off > 0.001f || frames < 10) errors.Add($"{who}: flew {off} off its line over {frames} frames");
                    if (MathF.Abs(slow - 1) > 0.001f || MathF.Abs(fast - 1) > 0.001f) errors.Add($"{who}: flew {slow}-{fast} u a tick, expected 1");
                    if (!pool) errors.Add($"{who}: it took a stream slot");
                    if (streaming) errors.Add($"{who}: it streamed");
                    if (!hit && late > 0) errors.Add($"{who}: still flying past its life");
                }
            }
        }

        // a part charge is no orb (owner 12-25 "make it require a full charge up"): let go sooner, up to a tick short of full, it's
        // one more plain bolt for its 4 UA (none under MinCharge)
        private static void OrbPartial(List<string> errors)
        {
            using CampaignHost host = Start(dark: false, null, out PlayerEntity me, out PlayerEntity other);
            FaceClear(host, me, 4);
            const int full = HyperBeam.FullCharge * 2;
            bool under = false, part = false, last = false, whole = false;
            int balls = 0;
            foreach (int hold in new[] { 20, 46, 80, 120, 146, 147, 148, 149, 150, 151, 152, 153, 170 })
            {
                me.HostPickUpWeapon(ItemType.HyperBeam);
                me.HostRefillUa();
                Shots s = Fire(host, me, other, hold, watch: 120);
                // (the target is a bot: morphed, a bolt aimed at its body flies over it, so only the cost counts)
                bool ball = _targetBall;
                balls += ball ? 1 : 0;
                bool orb = s.Charge >= full, bolt = !orb && s.Charge >= HyperBeam.MinCharge * 2;
                under |= !orb && !bolt;
                part |= bolt;
                last |= s.Charge == full - 1;
                whole |= orb;
                int cost = orb ? 25 : bolt ? 4 : 0;
                Console.WriteLine($"[orb: part] held {hold}, charge {s.Charge}: hits {Hits(s)}, spent {s.Spent - 4} UA (expected {(orb ? "the orb" : bolt ? "a plain bolt" : "nothing")}, {cost}){(ball ? ", target morphed" : "")}");
                bool right = orb ? s.Hits.Count == 1 && (s.Hits[0].Damage is 64 or 85)
                    : bolt ? s.Hits.Count == 1 && (s.Hits[0].Damage is 10 or 14) : s.Hits.All(h => h.Damage is 10 or 14);
                if (!right && !(ball && s.Hits.Count == 0)) errors.Add($"orb: a charge of {s.Charge} hit {Hits(s)}");
                if (s.Spent - 4 != cost) errors.Add($"orb: a charge of {s.Charge} cost {s.Spent - 4} UA, expected {cost}");
            }
            if (balls > 6) errors.Add($"orb: the target was morphed for {balls} of the shots");
            if (!under || !part || !last || !whole) errors.Add($"orb: charges not covered (under {under}, part {part}, a tick short {last}, full {whole})");
        }

        // a full stream let go with nobody ahead: every charged shot's flight
        private static void Curl(List<string> errors)
        {
            if (BeamProjectileEntity.HyperReleaseSeed(0, 0, 0) == BeamProjectileEntity.HyperReleaseSeed(0, 1, 0)
                || BeamProjectileEntity.HyperReleaseSeed(0, 0, 0) == BeamProjectileEntity.HyperReleaseSeed(0, 0, 1)
                || BeamProjectileEntity.HyperReleaseSeed(0, 0, 0) == BeamProjectileEntity.HyperReleaseSeed(1, 0, 0))
            {
                errors.Add("curl: two seats, lives or releases seed the same");
            }
            if (BeamProjectileEntity.HyperStreamSeed(7, 3) == BeamProjectileEntity.HyperStreamSeed(7, 4))
            {
                errors.Add("curl: two stream shots seed the same");
            }
            float[] y = BeamProjectileEntity.HyperWindKeysY, z = BeamProjectileEntity.HyperWindKeysZ;
            if (y.Length != 101 || z.Length != 101 || y[100] != 10 || y[20] != 6 || z[0] != 0.5f || z[7] != -0.538f || z[10] != 0)
            {
                errors.Add("curl: the WIND keys aren't the WPSC's");
            }
            if (BeamProjectileEntity.HyperWindKey(y, 10.5f) != (3f + 3.449f) / 2) errors.Add("curl: KEYP doesn't lerp");
            using CampaignHost host = Start(dark: true, null, out PlayerEntity me, out PlayerEntity other);
            FaceClear(host, me, 20);
            me.HostPickUpWeapon(ItemType.AffinityWeapon);
            me.HostRefillUa();
            var shots = new Dictionary<BeamProjectileEntity, (Vector3 Start, Vector3 Line, int Frames, float Off, bool Wind)>();
            var done = new List<(int Frames, float Off, bool Hit, bool Wind)>();
            int peak = 0, full = 0; // the stream's shot slots (HyperBeam.StreamPool): most live at once, frames they were full
            for (int f = 0; f < 170 + 260; f++)
            {
                other.Position = me.Position - Flat(me) * 3; // (behind: nothing ahead but the walls)
                other.Health = 150;
                me.Health = 150;
                host.Step(new CampaignInput { Buttons = f < 170 ? CampaignButtons.Shoot : CampaignButtons.None });
                int live = me.EquipInfo.Beams.Skip(PlayerEntity.BeamPool).Count(bm => bm.Lifespan > 0);
                peak = Math.Max(peak, live);
                if (live == HyperBeam.StreamPool) full++;
                var seen = new HashSet<BeamProjectileEntity>();
                foreach (EntityBase e in host.Scene.Entities)
                {
                    if (e is not BeamProjectileEntity b || b.Owner != me || !b.Flags.TestFlag(BeamFlags.Charged) || b.Lifespan <= 0) continue;
                    if (b.Flags.TestFlag(BeamFlags.Collided))
                    {
                        if (shots.TryGetValue(b, out var c)) { done.Add((c.Frames, c.Off, true, c.Wind)); shots.Remove(b); }
                        continue; // (a hit lingers a few frames, still)
                    }
                    seen.Add(b);
                    // (a charged shot sits on the muzzle its first frame, as Corruption's, sim 21: its line is its first move's)
                    if (!shots.ContainsKey(b) && b.HyperWind && b.Position == b.SpawnPosition) continue;
                    if (!shots.TryGetValue(b, out var t)) t = (b.Position - b.Velocity, b.Velocity.Normalized(), 0, 0f, b.HyperWind);
                    Vector3 d = b.Position - t.Start;
                    float off = (d - t.Line * Vector3.Dot(d, t.Line)).Length;
                    shots[b] = (t.Start, t.Line, t.Frames + 1, Math.Max(t.Off, off), t.Wind && b.HyperWind);
                }
                foreach (var b in shots.Keys.Where(b => !seen.Contains(b)).ToList())
                {
                    var t = shots[b];
                    done.Add((t.Frames, t.Off, false, t.Wind));
                    shots.Remove(b);
                }
            }
            int hits = done.Count(t => t.Hit), curled = done.Count(t => t.Off > 1);
            int longest = done.Count == 0 ? 0 : done.Max(t => t.Frames);
            Console.WriteLine($"[curl] {done.Count} charged shots: {curled} off their line > 1 unit, {hits} ended by a hit, longest {longest} frames,"
                + $" off <= {(done.Count == 0 ? 0 : done.Max(t => t.Off)):0.0}; stream slots: {peak} of {HyperBeam.StreamPool} live at most,"
                + $" full {full} frames");
            // full slots hand the next shot the last one (BeamProjectileEntity.ChooseBeamSlot), cutting a live shot short
            if (full > 0) errors.Add($"curl: the stream's slots were full {full} frames (a stream shot cut a live one short)");
            if (done.Count < 75) errors.Add($"curl: {done.Count} charged shots flew, expected the stream's 75");
            if (done.Any(t => !t.Wind)) errors.Add("curl: a charged shot flew straight");
            if (longest > BeamProjectileEntity.HyperWindLifeMax + 1) errors.Add($"curl: a shot flew {longest} frames, past its PSLT");
            if (curled < done.Count / 2) errors.Add($"curl: only {curled} of {done.Count} shots left their line");
            if (hits == 0) errors.Add("curl: no shot hit a wall");
        }

        // owner 11-14 "send the seed with each shot ... i may need you to confirm it works": two copies of one seat (the
        // shooter's device and a client's puppet: the muzzle a step apart, as an online copy's is) fly every charged shot
        // of a release and its stream the same; the seat's next life flies them differently
        private static void Online(List<string> errors)
        {
            foreach ((bool client, bool dark, int charge) in new[] { (false, false, 150), (true, false, 150), (true, false, 60), (true, true, 150) })
            {
                string who = $"online: {(client ? "a client's copy" : "the host's copy")} of {(dark ? "Dark Samus" : "Samus")}, charge {charge}";
                using CampaignHost host = Start(dark, null, out PlayerEntity me, out PlayerEntity other);
                FaceClear(host, me, 20);
                me.HostPickUpWeapon(dark ? ItemType.AffinityWeapon : ItemType.HyperBeam);
                me.HostRefillUa();
                for (int f = 0; f < 60; f++) host.Step(default);
                PlayerEntity.ResetNetShotEvents();
                int streamed = me.HostHyperBeamStreamShots, orbs = 0;
                float off = 0;
                bool remote = me.HostRemote, was = PlayerEntity.NetClient;
                var seen = new HashSet<BeamProjectileEntity>();
                Vector3 dir = Flat(me), from = me.Position + new Vector3(0, 0.6f, 0) + dir * 0.8f;
                try
                {
                    me.HostRemote = true;
                    me.NetShotEventsDriven = true;
                    PlayerEntity.NetClient = client;
                    me.NetQueueShotEvent(new NetShotEvent(1, 0, (sbyte)BeamType.HyperBeam, (ushort)charge, from, dir));
                    for (int f = 0; f < 240; f++)
                    {
                        other.Position = me.Position - dir * 3; // (behind)
                        other.Health = 150;
                        me.Health = 150;
                        host.Step(default);
                        foreach (BeamProjectileEntity b in me.EquipInfo.Beams)
                        {
                            if (b.Lifespan <= 0 || !b.HyperOrb || b.Flags.TestFlag(BeamFlags.Collided)) continue;
                            if (seen.Add(b)) orbs++;
                            Vector3 d = b.Position - from;
                            off = Math.Max(off, (d - dir * Vector3.Dot(d, dir)).Length);
                        }
                    }
                }
                finally
                {
                    me.HostRemote = remote;
                    me.NetShotEventsDriven = false;
                    PlayerEntity.NetClient = was;
                }
                int stream = me.HostHyperBeamStreamShots - streamed;
                Console.WriteLine($"[{who}] {PlayerEntity.NetShotEventsFired[me.SlotIndex]} event fired: {orbs} orb shot(s), {off:0.00000} off its line, {stream} stream shots");
                if (PlayerEntity.NetShotEventsFired[me.SlotIndex] != 1) errors.Add($"{who}: the event didn't fire");
                if (dark ? orbs != 0 || stream < 70 : orbs != (charge >= HyperBeam.FullCharge * 2 ? 1 : 0) || stream != 0) // (a part charge is a plain bolt)
                    errors.Add($"{who}: {orbs} orb shots and {stream} stream shots");
                if (off > 0.001f) errors.Add($"{who}: the orb shot flew {off} off the event's line");
            }
        }

        private static void Copies(List<string> errors)
        {
            var (a, sa) = Flights(0, 0);
            var (b, sb) = Flights(0.4f, 0);
            var (c, sc) = Flights(0, 1);
            int same = 0, frames = 0;
            float worst = 0;
            for (int i = 0; i < Math.Min(a.Count, b.Count); i++)
            {
                int n = Math.Min(a[i].Count, b[i].Count);
                float off = 0;
                for (int f = 0; f < n; f++) off = Math.Max(off, (a[i][f] - b[i][f]).Length);
                frames += n;
                worst = Math.Max(worst, off);
                if (off < 0.001f) same++;
            }
            int seeds = sa.Zip(sb).Count(p => p.First == p.Second), lifeSame = sa.Zip(sc).Count(p => p.First == p.Second);
            Console.WriteLine($"[copies] {a.Count}/{b.Count} charged shots on two copies a step apart: {seeds} seeded the same, {same} flew"
                + $" within 0.001 over {frames} frames (worst {worst:0.0000}: its own muzzle and aim); the next life: {lifeSame} of {sc.Count} seeded the same");
            if (a.Count < 75 || b.Count != a.Count) errors.Add($"copies: {a.Count} and {b.Count} charged shots, expected 75 each");
            if (seeds != a.Count) errors.Add($"copies: only {seeds} of {a.Count} shots seeded the same");
            if (worst > 0.1f) errors.Add($"copies: a shot flew {worst} off its other copy");
            if (lifeSame > 0) errors.Add($"copies: {lifeSame} shots seeded the same in the next life");
        }

        // one full release and its stream from a fresh scene (the shooter moved sideways by shift, on its life): each charged
        // shot's path from where it was first seen, in spawn order, till it hits or bursts
        private static (List<List<Vector3>>, List<uint>) Flights(float shift, int life)
        {
            using CampaignHost host = Start(dark: true, null, out PlayerEntity me, out PlayerEntity other);
            FaceClear(host, me, 20);
            Vector3 flat = Flat(me);
            me.Position += new Vector3(-flat.Z, 0, flat.X) * shift;
            GameState.Deaths[me.SlotIndex] = life;
            me.HostPickUpWeapon(ItemType.AffinityWeapon);
            me.HostRefillUa();
            // (beams are pooled: a beam not live last frame is a new shot)
            var paths = new List<List<Vector3>>();
            var seeds = new List<uint>();
            var live = new Dictionary<BeamProjectileEntity, (Vector3 Start, int Index, bool Done)>();
            for (int f = 0; f < 170 + 260; f++)
            {
                other.Position = me.Position - flat * 3;
                other.Health = 150;
                me.Health = 150;
                host.Step(new CampaignInput { Buttons = f < 170 ? CampaignButtons.Shoot : CampaignButtons.None });
                var now = new Dictionary<BeamProjectileEntity, (Vector3 Start, int Index, bool Done)>();
                foreach (EntityBase e in host.Scene.Entities)
                {
                    if (e is not BeamProjectileEntity bm || bm.Owner != me || !bm.Flags.TestFlag(BeamFlags.Charged) || bm.Lifespan <= 0) continue;
                    if (!live.TryGetValue(bm, out var t))
                    {
                        t = (bm.Position - bm.Velocity, paths.Count, false);
                        paths.Add(new List<Vector3>());
                        seeds.Add(bm.HyperWindSeed);
                    }
                    if (bm.Flags.TestFlag(BeamFlags.Collided)) t.Done = true;
                    if (!t.Done) paths[t.Index].Add(bm.Position - t.Start);
                    now[bm] = t;
                }
                live = now;
            }
            GameState.Deaths[me.SlotIndex] = 0;
            return (paths, seeds);
        }

        private static void Partial(List<string> errors)
        {
            using CampaignHost host = Start(dark: true, null, out PlayerEntity me, out PlayerEntity other);
            FaceClear(host, me, 4);
            me.HostPickUpWeapon(ItemType.AffinityWeapon);
            me.HostRefillUa();
            Shots s = Fire(host, me, other, hold: HyperBeam.MinCharge * 2 + 6, watch: 120);
            int expect = StreamShotsFor(s.Charge);
            Console.WriteLine($"[partial] charge {s.Charge}: {s.Hits.Count} hits, {s.StreamShots} stream shots (expected {expect}), spent {s.Spent} UA; hits {Hits(s)}");
            if (s.Charge < HyperBeam.MinCharge * 2) errors.Add($"partial: charge {s.Charge} is below MinCharge");
            if (expect < 2 || expect > 30) errors.Add($"partial: a release at {s.Charge} buys {expect} shots");
            CheckStream(errors, "partial", s, expect, 3);
            if (s.Spent - 4 != expect) errors.Add($"partial: the stream cost {s.Spent - 4} UA, expected {expect} (1 a shot)");
        }

        // from a press and 25 shots' UA: the stream stops at 25 shots with nothing left (owner 2026-12-23: it ran on for 75),
        // then vanilla's empty switch
        private static void Empty(List<string> errors)
        {
            using CampaignHost host = Start(dark: true, null, out PlayerEntity me, out PlayerEntity other);
            FaceClear(host, me, 4);
            me.HostPickUpWeapon(ItemType.AffinityWeapon);
            me.HostRefillUa();
            me.EquipInfo.Ammo = 4 + 25;
            Shots s = Fire(host, me, other, hold: 170);
            int ua = me.HostAmmo(0);
            Console.WriteLine($"[empty] from 29 UA: charge {s.Charge}, {s.Hits.Count} hits, {s.StreamShots} stream shots, {ua} UA left, now holds {me.CurrentWeapon}");
            CheckStream(errors, "empty", s, 25, 3);
            if (ua != 0 || me.CurrentWeapon == BeamType.HyperBeam) errors.Add($"empty: {ua} UA left, holds {me.CurrentWeapon}");
        }

        // eight 60 s matches (four seeds, two arenas): what the bots pick is partly random, and in about one match in four the
        // Dark Samus bot never holds a charge to its release (12-23: 6 of 23 seeded matches), so one match can't say she's broken
        private const int BotMatches = 8, BotMatchesWithStream = 2;

        private static void Bots(List<string> errors)
        {
            int with = 0, orbs = 0;
            for (int i = 0; i < BotMatches; i++)
            {
                if (BotMatch(i % 2 == 0 ? "Combat Hall" : "Data Shrine", (uint)(i / 2), ref orbs) > 0) with++;
            }
            Console.WriteLine($"  bots: the Dark Samus bot fired streams in {with} of {BotMatches} matches (at least {BotMatchesWithStream})");
            if (with < BotMatchesWithStream) errors.Add($"bots: the Dark Samus bot fired streams in only {with} of {BotMatches} matches");
            Console.WriteLine($"  bots: the Samus bot fired {orbs} orb shots");
            if (orbs == 0) errors.Add("bots: the Samus bot never fired the orb shot");
        }

        private static int BotMatch(string arena, uint seed, ref int orbs)
        {
            var s = new MatchSettings { Mode = GameMode.Battle, Arena = MatchArenas.Find(arena)!.Name, HyperBeam = null };
            s.Players.Add(new MatchPlayer { Hunter = Hunter.Kanden, Nickname = "Player1" });
            s.Players.Add(new MatchPlayer { Hunter = Hunter.Samus, Character = Characters.DarkSamus.Id, Bot = true, BotLevel = 2 });
            s.Players.Add(new MatchPlayer { Hunter = Hunter.Samus, Bot = true, BotLevel = 2 });
            // (the game's RNG runs on from match to match, as vanilla's; from a set value the bots' weapon picks are the same
            // whichever tests ran first)
            Rng.SetRng1(Rng.Rng1StartValue + seed * 7919);
            Rng.SetRng2(Rng.Rng2StartValue + seed * 104729);
            CampaignHost host = CampaignHost.StartMatch(s);
            PlayerEntity.HostOwnHyperBeamSfx = true; // (shots are counted only when the app sounds them)
            PlayerEntity dark = PlayerEntity.Players[1];
            PlayerEntity samus = PlayerEntity.Players[2];
            int darkHeld = 0, samusHeld = 0, charged = 0, lastShots = 0, streams = 0, streamShots = 0, lastStream = 0;
            for (int f = 0; f < 60 * 60; f++)
            {
                if (f % 600 == 300)
                {
                    dark.HostPickUpWeapon(ItemType.AffinityWeapon); // (and UA)
                    samus.HostPickUpWeapon(ItemType.HyperBeam);
                }
                foreach (PlayerEntity p in new[] { PlayerEntity.Players[0], dark, samus })
                {
                    if (p.Health > 0) p.Health = 150;
                }
                host.Step(default);
                if (dark.CurrentWeapon == BeamType.HyperBeam) darkHeld++;
                if (samus.CurrentWeapon == BeamType.HyperBeam) samusHeld++;
                if (samus.HostHyperBeamShots != lastShots && samus.HostHyperBeamLastCharged) charged++;
                lastShots = samus.HostHyperBeamShots;
                int ss = dark.HostHyperBeamStreamShots; // (1 at each release, then up by one a shot)
                if (ss < lastStream || lastStream == 0 && ss > 0) streams++;
                streamShots += ss >= lastStream ? ss - lastStream : ss;
                lastStream = ss;
            }
            PlayerEntity.HostOwnHyperBeamSfx = false;
            Console.WriteLine($"  bots, {arena} seed {seed}: Dark Samus held it {darkHeld} f, {dark.HostHyperBeamShots} shots, {streams} streams of {streamShots} shots; "
                + $"Samus held it {samusHeld} f, {samus.HostHyperBeamShots} shots ({charged} charged)");
            orbs += charged;
            return streams;
        }

        private static void Pool(List<string> errors)
        {
            foreach (bool pool in new[] { true, false })
            {
                MatchSettings settings = Settings(dark: true, hyperBeam: null);
                settings.HyperBeamPool = pool ? null : false;
                settings.Players.Add(new MatchPlayer { Hunter = Hunter.Trace, Nickname = "Guest", Remote = true });
                using CampaignHost host = CampaignHost.StartMatch(settings);
                PlayerEntity me = PlayerEntity.Players[0], other = PlayerEntity.Players[1];
                for (int f = 0; f < 900; f++) host.Step(default);
                void Steps(int frames, BeamType select = BeamType.None)
                {
                    for (int f = 0; f < frames; f++)
                    {
                        other.Position = me.Position + Flat(me) * -3;
                        me.Health = 150;
                        host.Step(new CampaignInput { SelectWeapon = f < 2 ? select : BeamType.None });
                    }
                }
                string who = pool ? "pool on" : "pool off (an older replay)";
                // the Omega Cannon in the third slot first: her first Hyper Beam must leave it there (off: pushes it out)
                me.HostPickUpWeapon(ItemType.OmegaCannon);
                Steps(40);
                // a player on another device: its pick arrives in its input packet
                PlayerEntity guest = PlayerEntity.Players[2];
                ushort seq = 0;
                void GuestSteps(int frames, BeamType select, CampaignButtons buttons = CampaignButtons.None)
                {
                    for (int f = 0; f < frames; f++)
                    {
                        var packet = new MphRecomp.Multiplayer.Net.NetInput { Seq = ++seq, SelectWeapon = f < 2 ? select : BeamType.None,
                            Buttons = f % 30 == 0 ? buttons : CampaignButtons.None, AimEpoch = (byte)guest.NetAimEpoch };
                        byte[] wire = new byte[MphRecomp.Multiplayer.Net.NetInput.Size];
                        packet.Write(wire);
                        host.SetRemoteInput(2, MphRecomp.Multiplayer.Net.NetInput.Read(wire));
                        if (guest.Health > 0) guest.Health = 99;
                        Steps(1);
                    }
                }
                if (guest.Health == 0) GuestSteps(300, BeamType.None, CampaignButtons.Shoot);
                guest.HostPickUpWeapon(ItemType.HyperBeam);
                guest.HostRefillUa();
                GuestSteps(40, BeamType.PowerBeam);
                BeamType guestAway = guest.CurrentWeapon;
                GuestSteps(40, BeamType.HyperBeam);
                BeamType guestBack = guest.CurrentWeapon;
                Console.WriteLine($"[pool] {who}: a guest (health {guest.Health}) goes to {guestAway}, picks the Hyper Beam: {guestBack}");
                if (guest.Health == 0 || guestAway != BeamType.PowerBeam || guestBack != (pool ? BeamType.HyperBeam : BeamType.PowerBeam))
                    errors.Add($"pool: {who}: a guest's pick gave {guestBack} (from {guestAway}, health {guest.Health})");
                bool hadOmega = me.AvailableWeapons[BeamType.OmegaCannon] && !me.AvailableWeapons[BeamType.HyperBeam];
                // a real pickup where she stands, taken by walking into it
                ItemSpawnEntity.SpawnItem(ItemType.AffinityWeapon, me.Position.AddY(0.3f), me.NodeRef, 600, host.Scene);
                Steps(30);
                bool got = me.CurrentWeapon == BeamType.HyperBeam;
                bool omega = me.AvailableWeapons[BeamType.OmegaCannon];
                me.HostRefillUa();
                Steps(40, BeamType.PowerBeam);
                BeamType away = me.CurrentWeapon;
                Steps(40, BeamType.HyperBeam);
                BeamType back = me.CurrentWeapon;
                Console.WriteLine($"[pool] {who}: touched the affinity pickup, holds the Hyper Beam {got}; Power Beam {away}; direct pick {back}; "
                    + $"Omega Cannon held before {hadOmega}, after the pickup {omega}");
                if (!hadOmega) errors.Add($"pool: {who}: the Omega Cannon wasn't held (or she had the Hyper Beam) before the pickup");
                if (!got) errors.Add($"pool: {who}: the affinity pickup gave {me.CurrentWeapon}");
                if (away != BeamType.PowerBeam) errors.Add($"pool: {who}: couldn't switch away ({away})");
                if (back != (pool ? BeamType.HyperBeam : BeamType.PowerBeam)) errors.Add($"pool: {who}: the direct pick gave {back}");
                if (omega != pool) errors.Add($"pool: {who}: Omega Cannon kept {omega}");
            }
            (int w, int h, byte[] hyper) = MphRecomp.Frontend.WeaponIconArt.Build((int)BeamType.HyperBeam, false);
            (_, _, byte[] power) = MphRecomp.Frontend.WeaponIconArt.Build(0, false);
            int drawn = 0, blue = 0;
            for (int i = 0; i < hyper.Length; i += 4)
            {
                if (hyper[i + 3] == 0) continue;
                drawn++;
                if (hyper[i] == 33 && hyper[i + 1] == 132 && hyper[i + 2] == 255) blue++;
            }
            Console.WriteLine($"[pool] COMPACT / Hunter Hub icon: {w}x{h}, {drawn} pixels drawn, {blue} in the beam's blue, the Power Beam's art {hyper.SequenceEqual(power)}");
            if (hyper.SequenceEqual(power) || drawn == 0 || blue * 2 < drawn) errors.Add("pool: the icon isn't the Hyper Beam's own");
            foreach ((bool? on, bool? rule, int want) in new (bool?, bool?, int)[] { (true, null, 135), (true, false, 129), (false, null, 141) })
            {
                var file = new MphRecomp.Replay.ReplayFile { Settings = Settings(dark: true, hyperBeam: on) };
                file.Settings.CrateHealthPending = true;
                file.Settings.HyperBeamPool = rule;
                using var ms = new System.IO.MemoryStream();
                file.Write(ms);
                int format = VoltClickTest.RuleFormat(BitConverter.ToUInt16(ms.ToArray(), 8));
                ms.Position = 0;
                MatchSettings read = MphRecomp.Replay.ReplayFile.Read(ms).Settings;
                Console.WriteLine($"[pool] replay, Hyper Beam {on}, pool {rule != false}: format {format}, read back {read.HyperBeamPool != false}, crates' {read.CrateHealthPending}, move play {read.BotMovePlay}, click buffer {read.ClickBuffer != false}");
                if (format != want || read.HyperBeamPool != false != (want == 135) || read.CrateHealthPending != true || read.BotMovePlay != false
                    || read.ClickBuffer == false || read.BotGoalReach != false)
                {
                    errors.Add($"pool: replay format {format} (want {want}) or its rules read back wrong");
                }
            }
        }

        // placed: a Hyper Beam in an arena's shipped placements is in the match, in a public build too, and left out where
        // the match has the beam off
        private static void Placed(List<string> errors)
        {
            var file = MphRecomp.Arenas.PlacedPickups.Files.Values.First(f => f.RoomId < 1000 && f.Pickups.Any(s => s.Item == nameof(ItemType.PirateBlaster)));
            var spot = file.Pickups.First(s => s.Item == nameof(ItemType.PirateBlaster));
            string name = Metadata.GetRoomById(file.RoomId)!.Name;
            bool saved = MphRecomp.Config.RecompSettings.PublicBuild;
            try
            {
                spot.Item = nameof(ItemType.HyperBeam);
                int want = file.Pickups.Count(s => s.Item == nameof(ItemType.HyperBeam)); // (this one and the owner's own, 2026-12-27)
                foreach ((bool pub, bool? set) in new (bool, bool?)[] { (false, null), (true, null), (true, false) })
                {
                    MphRecomp.Config.RecompSettings.PublicBuild = pub;
                    MatchSettings settings = Settings(dark: false, hyperBeam: set);
                    settings.Arena = name;
                    using CampaignHost host = CampaignHost.StartMatch(settings);
                    for (int f = 0; f < 60; f++) host.Step(default);
                    int hyper = 0;
                    foreach (ItemSpawnEntity e in host.Scene.GetItemSpawnEntities()) if (e.Data.ItemType == ItemType.HyperBeam) hyper++;
                    Console.WriteLine($"[placed] {name}, public build {pub}, beam {set ?? true}: {hyper} Hyper Beam pickup(s)");
                    if (hyper != (set == false ? 0 : want)) errors.Add($"placed: public build {pub}: {hyper} Hyper Beam pickups");
                }
            }
            finally
            {
                spot.Item = nameof(ItemType.PirateBlaster);
                MphRecomp.Config.RecompSettings.PublicBuild = saved;
            }
            // the owner's own spots (2026-12-27): each of the game's arenas with one has it in a public build's match
            try
            {
                MphRecomp.Config.RecompSettings.PublicBuild = true;
                foreach (var f in MphRecomp.Arenas.PlacedPickups.Files.Values.Where(f => f.RoomId < 1000).OrderBy(f => f.RoomId))
                {
                    int want = f.Pickups.Count(s => s.Item == nameof(ItemType.HyperBeam));
                    if (want == 0) continue;
                    MatchSettings settings = Settings(dark: false, hyperBeam: null);
                    settings.Arena = Metadata.GetRoomById(f.RoomId)!.Name;
                    using CampaignHost host = CampaignHost.StartMatch(settings);
                    for (int k = 0; k < 60; k++) host.Step(default);
                    int hyper = 0;
                    foreach (ItemSpawnEntity e in host.Scene.GetItemSpawnEntities()) if (e.Data.ItemType == ItemType.HyperBeam) hyper++;
                    Console.WriteLine($"[placed] {f.Arena}: {hyper} of {want}");
                    if (hyper != want) errors.Add($"placed: {f.Arena}: {hyper} Hyper Beam pickups of {want}");
                }
            }
            finally
            {
                MphRecomp.Config.RecompSettings.PublicBuild = saved;
            }
        }

        // missile: a full charged missile past a target a little off its line: Samus's homes, Dark Samus's never does, with or
        // without the Hyper Beam for her affinity (owner 2026-12-23); a replay before format 141 keeps hers homing
        private static void Missile(List<string> errors)
        {
            foreach ((bool dark, bool? hyper, bool? extras, bool? plain, bool homes, int format, string who) in new (bool, bool?, bool?, bool?, bool, int, string)[]
            {
                (false, null, null, null, true, 135, "Samus"),
                (true, null, null, null, false, 135, "Dark Samus"),
                (true, false, null, null, false, 141, "Dark Samus, no Hyper Beam"),
                (true, null, false, null, false, 147, "Dark Samus, EXTRA PICKUPS off"),
                (true, false, null, false, true, 129, "Dark Samus, an older replay"),
            })
            {
                MatchSettings settings = Settings(dark, hyper);
                settings.PirateBlaster = extras;
                settings.DarkSamusPlainMissiles = plain;
                settings.CrateHealthPending = true;
                var file = new MphRecomp.Replay.ReplayFile { Settings = settings };
                using var ms = new System.IO.MemoryStream();
                file.Write(ms);
                int stamped = VoltClickTest.RuleFormat(BitConverter.ToUInt16(ms.ToArray(), 8));
                ms.Position = 0;
                MatchSettings read = MphRecomp.Replay.ReplayFile.Read(ms).Settings;
                // (played as the file says, so the rule's way through it is checked too)
                using CampaignHost host = CampaignHost.StartMatch(read);
                PlayerEntity me = PlayerEntity.Players[0], other = PlayerEntity.Players[1];
                for (int f = 0; f < 900; f++) host.Step(default);
                FaceClear(host, me, 12);
                for (int f = 0; f < 60; f++) host.Step(new CampaignInput { SelectWeapon = f < 2 ? BeamType.Missile : BeamType.None });
                bool homing = false, charged = false;
                float turned = 0;
                var starts = new Dictionary<BeamProjectileEntity, Vector3>();
                for (int f = 0; f < 200; f++)
                {
                    Vector3 flat = Flat(me);
                    other.Position = me.Position + flat * 9 + new Vector3(-flat.Z, 0, flat.X) * 1.6f;
                    other.Speed = Vector3.Zero;
                    other.Health = me.Health = 150;
                    host.Step(new CampaignInput { SelectWeapon = BeamType.None, Buttons = f < 120 ? CampaignButtons.Shoot : CampaignButtons.None });
                    foreach (BeamProjectileEntity b in me.EquipInfo.Beams)
                    {
                        if (b.Lifespan <= 0 || b.Beam != BeamType.Missile || !b.Flags.TestFlag(BeamFlags.Charged) || b.Flags.TestFlag(BeamFlags.Collided)) continue;
                        charged = true;
                        homing |= b.Flags.TestFlag(BeamFlags.Homing);
                        if (!starts.TryGetValue(b, out Vector3 dir)) starts[b] = dir = b.Velocity.Normalized();
                        turned = Math.Max(turned, MathHelper.RadiansToDegrees(MathF.Acos(Math.Clamp(Vector3.Dot(dir, b.Velocity.Normalized()), -1, 1))));
                    }
                }
                Console.WriteLine($"[missile] {who}: {me.EquipInfo.Weapon.Description}, charged shot {charged}, homing {homing}, turned {turned:0.0} degrees; replay format {stamped}");
                if (!charged || homing != homes || turned > 1 != homes) errors.Add($"missile: {who}: charged {charged}, homing {homing}, turned {turned:0.0}; should home: {homes}");
                if (stamped != format) errors.Add($"missile: {who}: replay format {stamped}, expected {format}");
            }
        }

        private static void Replay(List<string> errors)
        {
            bool saved = MphRecomp.Config.RecompSettings.PublicBuild;
            try
            {
                foreach ((bool pub, bool? set, bool expect, string label) in new (bool, bool?, bool, string)[]
                    { (false, null, true, "dev build"), (true, null, true, "public build"), (true, false, false, "beam off") })
                {
                    MphRecomp.Config.RecompSettings.PublicBuild = pub;
                    var file = new MphRecomp.Replay.ReplayFile { Settings = new MatchSettings { HyperBeam = set } };
                    using var ms = new System.IO.MemoryStream();
                    file.Write(ms);
                    ms.Position = 0;
                    bool? recorded = MphRecomp.Replay.ReplayFile.Read(ms).Settings.HyperBeam;
                    Console.WriteLine($"[replay] {label}: records {recorded}");
                    if (recorded != expect) errors.Add($"replay: {label} recorded {recorded}, expected {expect}");
                }
            }
            finally
            {
                MphRecomp.Config.RecompSettings.PublicBuild = saved;
            }
        }
    }
}
