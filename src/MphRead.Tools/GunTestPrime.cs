using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MphRead.Entities;
using MphRecomp.Campaign;
using MphRecomp.Framing;
using OpenTK.Mathematics;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace MphRead
{
    // -guntest prime <gun dir> [out dir] [hunter=Samus] [arena="MP3 PROVING GROUND"]
    // A Prime suit's arm cannon run by its own game's rules (Core PrimeGunDriver.cs, the gun.cfg lines and motion.bin its
    // import wrote), headless:
    //   - the rules as loaded, and each action's clip lengths
    //   - the gun as the game frames it (its tweak position, its field of view) measured on a 16:9 and a 4:3 screen
    //     against MPH's own gun: screen area covered, the box it fills, where the muzzle shows, how close it comes to the
    //     near plane. The fit decision (CampaignGun.Fit) is made from these numbers, not by eye.
    //   - what the driver plays through a match: a shot, missiles out, a missile, missiles away, a charge, a walk
    //   - with an out dir: stills, left MPH's gun, right the Prime gun (flat shaded; the device draws the real materials)
    internal static partial class GunTest
    {
        // -guntest pas <disc> <pak on the disc> <ancs id, hex> [character]: the animation set's characters and, for the
        // named one (or each), every action-table entry: state, parameter values, the animation's number and name
        // -guntest pas3 <disc> <pak> [char id hex]: Corruption. The pak's named resources and CHARs; for one CHAR its
        // animation list and the entries of its animation-state table
        static void Pas3(string disc, string pakPath, string want)
        {
            using MphRecomp.Import.IFileSource src = MphRecomp.Import.Disc.DiscImage.Open(disc);
            var pak = new MphRecomp.Import.Retro3.Pak3(src.ReadFile(pakPath), pakPath);
            foreach (var kv in pak.Names) Console.WriteLine($"  named {kv.Value.Type} {kv.Key:x16} {kv.Value.Name}");
            foreach (ulong id in pak.Order.Where(i => pak.Resources[i].Type is "CHAR" or "FSM2" or "FSMC" or "AFSM"))
            {
                Console.WriteLine($"  {pak.Resources[id].Type} {id:x16}");
            }
            // GUNTEST_DUMP=<folder>: the pak's CHAR / FSM2 resources and the game's tweak file, written there to read
            string? dump = Environment.GetEnvironmentVariable("GUNTEST_DUMP");
            if (dump != null)
            {
                System.IO.Directory.CreateDirectory(dump);
                foreach (ulong id in pak.Order.Where(i => pak.Resources[i].Type is "CHAR" or "FSM2"))
                {
                    System.IO.File.WriteAllBytes(System.IO.Path.Combine(dump, $"{id:x16}.{pak.Resources[id].Type}"), pak.Get(id));
                }
                string ntwk = pakPath[..(pakPath.LastIndexOf('/') + 1)] + "Standard.ntwk";
                foreach (string p in new[] { ntwk, "fe/Standard.ntwk", "Standard.ntwk" })
                {
                    if (src.Contains(p)) System.IO.File.WriteAllBytes(System.IO.Path.Combine(dump, p.Replace('/', '_')), src.ReadFile(p));
                    Console.WriteLine($"  {p}: {(src.Contains(p) ? "on the disc" : "not on the disc")}");
                }
            }
            if (want.Length == 0) return;
            byte[] c = pak.Get(Convert.ToUInt64(want, 16));
            var anims = MphRecomp.Import.Retro3.Char3.Animations(c, i => pak.Contains(i) && pak.TypeOf(i) == "ANIM");
            for (int i = 0; i < anims.Count; i++) Console.WriteLine($"    anim {i,3} {anims[i].Name} = {MphRecomp.Import.Retro3.Char3.Describe(anims[i].Anim)}");
            for (int o = 0; o + 4 <= c.Length; o++)
            {
                if (c[o] != 'P' || c[o + 1] != 'A' || c[o + 2] != 'S' || c[o + 3] != '4') continue;
                Console.WriteLine($"  PAS4 at {o:x} of {c.Length:x}");
                try
                {
                    foreach (var e in MphRecomp.Import.Retro.Ancs.PasTable(c, o, out int end))
                    {
                        Console.WriteLine($"    state {e.State,3} ({String.Join(", ", e.Parms.Select(p => p.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)))}) -> {e.Anim,3} {(e.Anim < anims.Count ? anims[(int)e.Anim].Name : "?")}");
                    }
                }
                catch (Exception ex) { Console.WriteLine($"    not read: {ex.Message}"); }
            }
        }

        static void Pas(string disc, string pakPath, uint ancsId, string want)
        {
            using MphRecomp.Import.IFileSource src = MphRecomp.Import.Disc.DiscImage.Open(disc);
            var pak = new MphRecomp.Import.Retro.Pak(src.ReadFile(pakPath), pakPath);
            foreach (var kv in pak.Names.Where(n => n.Value.Type == "ANCS")) Console.WriteLine($"  named ANCS {kv.Key:x8} {kv.Value.Name}");
            // ancs 0: the pak's other named resources instead; with a name, that resource written to GUNTEST_RES for reading
            if (ancsId == 0)
            {
                foreach (var kv in pak.Names.Where(n => n.Value.Type != "ANCS")) Console.WriteLine($"  named {kv.Value.Type} {kv.Key:x8} {kv.Value.Name}");
                string? to = Environment.GetEnvironmentVariable("GUNTEST_RES");
                foreach (var kv in pak.Names.Where(n => n.Value.Name == want && to != null))
                {
                    System.IO.File.WriteAllBytes(to!, pak.Get(kv.Key));
                    Console.WriteLine($"  wrote {kv.Value.Name} to {to}");
                }
                return;
            }
            MphRecomp.Import.Retro.Ancs ancs = MphRecomp.Import.Retro.Ancs.Parse(pak.Get(ancsId));
            foreach (MphRecomp.Import.Retro.Ancs.Character c in ancs.Characters)
            {
                Console.WriteLine($"character {c.Id} \"{c.Name}\" v{c.Version}: {c.AnimNames.Count} animations, {c.PasStates.Count} states, {c.PasAnims.Count} entries");
                if (want.Length > 0 && c.Name != want) continue;
                var names = c.AnimNames.ToDictionary(a => a.Index, a => a.Name);
                foreach (var st in c.PasStates) Console.WriteLine($"  state {st.Id}: {st.Parms} parameters, {st.Anims} animations");
                foreach (var e in c.PasAnims)
                {
                    Console.WriteLine($"    state {e.State,3} ({String.Join(", ", e.Parms.Select(p => p.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)))}) -> {e.Anim,3} {(names.TryGetValue(e.Anim, out string? n) ? n : "?")}");
                }
            }
        }

        // -guntest stale <earlier gun import folder> <today's gun import folder>: a suit's gun imported before its recipe
        // got its game rules. In a scratch profile: IMPORT GAMES calls it out of date (the red badge), the match still
        // shows it (drawn the earlier way), and the same folder imported today is up to date and gets the game's rules.
        static int Stale(string earlierDir, string todayDir)
        {
            string name = Path.GetFileName(Path.TrimEndingDirectorySeparator(todayDir));
            MphRecomp.Import.RecipeStore store = MphRecomp.Import.RecipeStore.Embedded();
            MphRecomp.Import.ImportRecipe r = store.All.First(x => x.Id == "guns/" + name);
            string root = Path.Combine(Path.GetTempPath(), "guntest_stale_" + Environment.ProcessId);
            string guns = Path.Combine(root, "guns"), state = Path.Combine(root, "import", r.Game + ".json");
            int fails = 0, tick = 0;
            void Check(string what, bool got, bool want)
            {
                Console.WriteLine($"{(got == want ? "PASS" : "FAIL")} {what}: {got} (want {want})");
                if (got != want) fails++;
            }
            void Put(string from, string sha1, int importer)
            {
                string to = Path.Combine(guns, name);
                if (Directory.Exists(to)) Directory.Delete(to, true);
                Directory.CreateDirectory(to);
                foreach (string f in Directory.GetFiles(from)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)));
                File.WriteAllText(state, $"{{\"items\":{{\"{r.Id}\":{{\"status\":\"complete\",\"recipeSha1\":\"{sha1}\",\"importer\":{importer}}}}}}}");
                File.SetLastWriteTimeUtc(state, DateTime.UtcNow.AddSeconds(++tick * 2));
            }
            MphRecomp.Import.ItemImportStatus Status() =>
                new MphRecomp.Import.ImportService(root, store).Games.First(g => g.Id == r.Game).Items.First(i => i.Id == r.Id).Status;
            bool saved = MphRecomp.Config.RecompSettings.PublicBuild;
            try
            {
                Directory.CreateDirectory(Path.Combine(root, "import"));
                int ver = MphRecomp.Import.ImporterVersions.For("guns");
                Console.WriteLine($"recipe {r.Id}: {r.Sha1}, importer {ver}");
                MphRecomp.Config.RecompSettings.PublicBuild = true;

                Put(earlierDir, "0000000000000000000000000000000000000000", ver);
                Check("earlier import: IMPORT GAMES status is Stale", Status() == MphRecomp.Import.ItemImportStatus.Stale, true);
                Check("earlier import: up to date by the usual rule", MphRecomp.Import.ImportedContent.Usable(guns, name), false);
                Check("earlier import: still shown in a match (public build)", MphRecomp.Import.ImportedContent.Usable(guns, name, anyRecipe: true), true);
                HdGun was = HdGun.Load(Path.Combine(guns, name, "gun.bin"));
                Check("earlier import: loads, drawn the earlier way (no game rules)", was.Prime == null, true);
                Put(earlierDir, "0000000000000000000000000000000000000000", ver - 1);
                Check("an import by an earlier importer version: not shown", MphRecomp.Import.ImportedContent.Usable(guns, name, anyRecipe: true), false);

                Put(todayDir, r.Sha1, ver);
                Check("today's import: IMPORT GAMES status is Complete", Status() == MphRecomp.Import.ItemImportStatus.Complete, true);
                Check("today's import: shown in a match", MphRecomp.Import.ImportedContent.Usable(guns, name, anyRecipe: true), true);
                HdGun now = HdGun.Load(Path.Combine(guns, name, "gun.bin"));
                Check("today's import: has the game's rules", now.Prime != null, true);
            }
            finally
            {
                MphRecomp.Config.RecompSettings.PublicBuild = saved;
                try { Directory.Delete(root, true); } catch (IOException) { }
            }
            Console.WriteLine(fails == 0 ? "guntest stale: all passed" : $"guntest stale: {fails} FAILED");
            return fails;
        }

        private static void Prime(string dir, string outDir, Hunter hunter, string arena)
        {
            W = 960;
            H = 540;
            HdGun gun = HdGun.Load(Path.Combine(dir, "gun.bin"));
            if (gun.Prime == null)
            {
                Console.WriteLine($"  {dir}: no game rules in this import (gun.cfg has no complete 'game / clip / motion / gunpos / fov' set or motion.bin is missing): it draws by the older MPH mapping");
                return;
            }
            HdGun.PrimeRules rules = gun.Prime;
            var vm = new GunViewmodel(gun);
            PrimeGunDriver driver = vm.Driver!;
            Console.WriteLine($"  rules: game {rules.Game}; gun position (Retro) {rules.GunPos}; fov {rules.Fov}; holster {rules.HolsterTime} s / idle {rules.NotFiringTime} s / {rules.HolsterAngle} deg; extend {rules.Extend}");
            foreach (string action in HdGun.PrimeRules.Actions)
            {
                Console.WriteLine($"    {action,-14} {String.Join(" -> ", rules.Clips[action].Select(c => $"{c} {gun.Anims[c].Duration:0.000} s"))}");
            }
            HdGun motion = rules.Motion!;
            Console.WriteLine($"    arm motion: {motion.BoneCount} bones, {motion.Anims.Count} clips; idle {rules.Idle} {motion.Anims[rules.Idle].Duration:0.000} s; wander {String.Join(", ", rules.Wander.Select(c => $"{c} {motion.Anims[c].Duration:0.000} s"))}; base {rules.Base}");
            Console.WriteLine($"    blends: gun default {rules.BlendTime("gun", "?", "?"):0.###} s, base -> shoot {rules.BlendTime("gun", rules.Clips["base"][0], rules.Clips["shoot"][0]):0.###} s, "
                + $"missile open -> missile shot {rules.BlendTime("gun", rules.Clips["toMissile"][^1], rules.Clips["missileShoot"][0]):0.###} s, motion default {rules.BlendTime("motion", "?", "?"):0.###} s");

            var settings = MphRecomp.Multiplayer.MatchSettings.Quick(GameMode.Battle, arena, hunter, 1);
            settings.Players[1].BotLevel = 0;
            using CampaignHost host = CampaignHost.StartMatch(settings, collectDrawItems: true, viewWidth: 1920, viewHeight: 1080);
            var input = new CampaignInput { SelectWeapon = BeamType.None };
            int alive = 0;
            for (int i = 0; i < 3000 && !host.Ended && alive < 90; i++)
            {
                host.Step(input);
                alive = host.Player.Health > 0 ? alive + 1 : 0;
            }
            PlayerEntity player = host.Player;
            Scene scene = host.Scene;
            string mphGun = Metadata.HunterModels[player.Hunter][3];
            Vector3 restMuzzle = vm.RestMuzzle();
            driver.PoseClips(rules.Clips["base"][0], 0, null, 0);

            // the frame as the app draws it (CampaignRenderer.PrimeGunPlace.cs)
            Matrix4 view = scene.ViewMatrix;
            Vector3 mphMuzzleView = Vector3.TransformPosition(new Vector3(0, 0, Fixed.ToFloat(player.Values.MuzzleOffset)), player.GunDrawTransform * view);
            float ahead = driver.RestMuzzleAhead(restMuzzle);
            float depth = -mphMuzzleView.Z / ahead;
            Matrix4 sp = scene.PerspectiveMatrix;
            float near = sp.M43 / (sp.M33 - 1), far = sp.M43 / (sp.M33 + 1);
            Console.WriteLine($"  placement: MPH muzzle {-mphMuzzleView.Z:0.####} ahead of the eye; the Prime muzzle {ahead:0.####} (Retro units) -> the arrangement at {depth:0.####} of its size; near plane {near:0.####}, far {far:0.#}");

            List<Tri> mphTris = MphGunTriangles(scene, player, world: true, gunModel: mphGun);
            Console.WriteLine($"  on screen (ndc: x -1 left .. 1 right, y -1 bottom .. 1 top; area = share of the screen the gun covers):");
            foreach ((string name, float aspect) in new[] { ("16:9", 16f / 9), ("4:3", 4f / 3) })
            {
                Matrix4 mphProj = ViewFraming.VanillaProjection(sp, player.CameraInfo.Fov, aspect);
                Matrix4 primeProj = ViewFraming.VanillaProjection(sp, driver.FovY, aspect);
                Measure($"{name} MPH {mphGun} (fov {player.CameraInfo.Fov:0.#})", mphTris, view * mphProj, aspect, null, near, view);
                List<Tri> rest = SkinnedTriangles(vm, driver.ModelMatrix(view, depth));
                Vector3 muzzle = Vector3.TransformPosition(vm.BonePosition(vm.MuzzleBone), driver.ModelMatrix(view, depth));
                Measure($"{name} Prime (fov {driver.FovY:0.#})", rest, view * primeProj, aspect, muzzle, near, view);
            }
            {
                Matrix4 mphProj = ViewFraming.VanillaProjection(sp, player.CameraInfo.Fov, 16f / 9);
                Vector4 c = new Vector4(Vector3.TransformPosition(new Vector3(0, 0, Fixed.ToFloat(player.Values.MuzzleOffset)), player.GunDrawTransform), 1) * view * mphProj;
                Console.WriteLine($"    MPH muzzle point shows at ndc ({c.X / c.W:0.###}, {c.Y / c.W:0.###}) on 16:9");
            }

            if (outDir.Length > 0)
            {
                Directory.CreateDirectory(outDir);
                float aspect = W / (float)H;
                Matrix4 mphVp = view * ViewFraming.VanillaProjection(sp, player.CameraInfo.Fov, aspect);
                Matrix4 primeVp = view * ViewFraming.VanillaProjection(sp, driver.FovY, aspect);
                string C(string action, int part = 0) => rules.Clips[action][part];
                float D(string action) => gun.Anims[C(action)].Duration;
                var stills = new List<(string Name, string Clip, float T, string? Motion, float Tm, float Lift)>
                {
                    ("rest", C("base"), 0, null, 0, 0),
                    ("shoot_early", C("shoot"), D("shoot") * 0.15f, null, 0, 0),
                    ("shoot_mid", C("shoot"), D("shoot") * 0.5f, null, 0, 0),
                    ("to_missile_mid", C("toMissile"), D("toMissile") * 0.5f, null, 0, 0),
                    ("to_missile_end", C("toMissile"), D("toMissile"), null, 0, 0),
                    ("missile_shoot_mid", C("missileShoot"), D("missileShoot") * 0.3f, null, 0, 0),
                    ("missile_reload_mid", C("missileReload"), D("missileReload") * 0.5f, null, 0, 0),
                    ("from_missile_mid", C("fromMissile"), D("fromMissile") * 0.5f, null, 0, 0),
                    ("charge_loop", C("chargeLoop"), D("chargeLoop") * 0.5f, null, 0, 0),
                    ("charge_shoot_early", C("chargeShoot"), D("chargeShoot") * 0.2f, null, 0, 0),
                    ("idle_motion_mid", C("base"), 0, rules.Idle, motion.Anims[rules.Idle].Duration * 0.5f, 0),
                    ("draw_half", C("base"), 0, null, 0, 0.5f),
                };
                // (Corruption's arm has no wander clips)
                if (rules.Wander.Length > 0) stills.Add(("wander_motion_mid", C("base"), 0, rules.Wander[0], motion.Anims[rules.Wander[0]].Duration * 0.5f, 0));
                foreach ((string name, string clip, float t, string? mclip, float tm, float lift) in stills)
                {
                    driver.PoseClips(clip, t, mclip, tm, lift);
                    using var img = new Image<Rgba32>(W * 2, H, new Rgba32(24, 26, 32));
                    Raster(img, 0, mphTris, mphVp);
                    Raster(img, W, SkinnedTriangles(vm, driver.ModelMatrix(view, depth)), primeVp);
                    Crosshair(img, 0);
                    Crosshair(img, W);
                    img.SaveAsPng(Path.Combine(outDir, $"prime_{name}.png"));
                }
                Console.WriteLine($"  stills: {stills.Count} in {outDir} (left MPH's gun, right the Prime gun)");
                driver.PoseClips(C("base"), 0, null, 0);
            }

            // cost of a step's gun update, against the older MPH mapping on the same gun (GUNTEST_OLD = a folder without rules)
            {
                string oldDir = Environment.GetEnvironmentVariable("GUNTEST_OLD") ?? "";
                var runs = new List<(string Name, GunViewmodel Vm)> { ("by the game's rules", new GunViewmodel(gun)) };
                if (oldDir.Length > 0 && File.Exists(Path.Combine(oldDir, "gun.bin"))) runs.Add(("older MPH mapping", new GunViewmodel(HdGun.Load(Path.Combine(oldDir, "gun.bin")))));
                foreach ((string name, GunViewmodel v) in runs)
                {
                    for (int i = 0; i < 2000; i++) v.Update(player, 1 / 60f);
                    long bytes = GC.GetAllocatedBytesForCurrentThread();
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    const int n = 20000;
                    for (int i = 0; i < n; i++) v.Update(player, 1 / 60f);
                    sw.Stop();
                    bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
                    Console.WriteLine($"  cost, {name}: {sw.Elapsed.TotalMilliseconds * 1000 / n:0.00} microseconds a step, {bytes / (double)n:0.0} bytes of garbage a step (PC, Debug build, standing)");
                }
            }

            // the arm's slow clips against the disc's own keys: eased by half a stored step at most (Echoes), else untouched
            {
                HdGun disc = HdGun.Load(Path.Combine(dir, "motion.bin"));
                float off = 0, turned = 0, before = 0, after = 0;
                int row = disc.BoneCount * disc.KeyStride;
                foreach ((string name, HdGun.Anim d) in disc.Anims)
                {
                    float[] ours = motion.Anims[name].Frames;
                    for (int i = 0; i < ours.Length; i++)
                    {
                        float diff = MathF.Abs(ours[i] - d.Frames[i]);
                        if (i % disc.KeyStride is >= 4 and <= 6) off = MathF.Max(off, diff); else turned = MathF.Max(turned, diff);
                    }
                    if (name != "commonFidgetSubtleBob") continue;
                    for (int i = 2 * row; i < ours.Length; i++)
                    {
                        if (i % disc.KeyStride is < 4 or > 6) continue;
                        before += MathF.Abs(d.Frames[i] - 2 * d.Frames[i - row] + d.Frames[i - 2 * row]);
                        after += MathF.Abs(ours[i] - 2 * ours[i - row] + ours[i - 2 * row]);
                    }
                }
                bool echoes = rules.Game == "mp2";
                bool ok = turned == 0 && (echoes ? off > 0 && off <= HdGun.EchoesStep / 2 + 1e-6f && after < before / 2 : off == 0);
                Console.WriteLine($"  {(ok ? "PASS" : "FAIL")} arm clips against the disc: positions off by {off:0.000000} at most (disc step {HdGun.EchoesStep}), turns {turned:0.000000}; subtle bob's shake over the clip {before:0.0000} -> {after:0.0000}");
            }

            // through a match: what the driver plays for what MPH's gun does
            Console.WriteLine("  through a match (step at 60 a second: MPH gun state -> gun clip | arm motion):");
            var live = new GunViewmodel(gun);
            // GUNTEST_CAMPAIGN=1: the campaign's idle rules in this match (Echoes has no fidgets in multiplayer);
            // GUNTEST_NOSWAY=1: MPH never lowers its own gun, so the game's own 105 s lowering shows
            if (Environment.GetEnvironmentVariable("GUNTEST_CAMPAIGN") == "1" && live.Driver != null) live.Driver.CampaignIdle = true;
            if (Environment.GetEnvironmentVariable("GUNTEST_NOSWAY") == "1") Features.NoIdleSway = true;
            string last = "", lastClips = "";
            int step = 0;
            // how far the gun's points move in a step (the game's units): at a clip change this is the jump a blend smooths
            var points = new Vector3[gun.BoneCount];
            float changeJump = 0, jumps = 0;
            int changes = 0;
            void Run(int steps, string what, Func<int, CampaignInput> make)
            {
                Console.WriteLine($"    -- {what}");
                for (int i = 0; i < steps && !host.Ended; i++, step++)
                {
                    host.Step(make(i));
                    // the long standing stretches need the player left alone: the bot's hits are healed each step
                    if (player.Health > 0) player.Health = Math.Max(player.Health, 99);
                    live.Update(player, 1 / 60f);
                    string now = $"{player.CurrentWeapon,-10} {player.GunAnimation,-17} -> {live.Playing,-28} | {live.Driver!.MotionPlaying}{(live.Driver.Lift > 0 ? $" | lift {live.Driver.Lift:0.00}" : "")}{(live.Driver.FidgetState.Length > 0 ? " | " + live.Driver.FidgetState : "")}{(live.Driver.NotCalm != 0 ? " | not calm " + live.Driver.NotCalm : "")}{(player.Health <= 0 ? " | DEAD" : "")} hp {player.Health}";
                    float moved = 0;
                    for (int b = 0; b < points.Length; b++)
                    {
                        Vector3 at = live.Driver.CameraPoint(b);
                        if (step > 0) moved = MathF.Max(moved, (at - points[b]).Length);
                        points[b] = at;
                    }
                    string clips = live.Playing + "/" + live.Driver.MotionPlaying;
                    if (clips != lastClips && lastClips.Length > 0)
                    {
                        changes++; jumps += moved; changeJump = MathF.Max(changeJump, moved);
                        now += $" | moved {moved:0.0000}";
                    }
                    lastClips = clips;
                    string key = $"{player.CurrentWeapon}/{player.GunAnimation}/{live.Playing}/{live.Driver.MotionPlaying}/{live.Driver.Lift > 0}/{live.Driver.FidgetState}/{live.Driver.NotCalm}/{player.Health <= 0}";
                    if (key != last)
                    {
                        Console.WriteLine($"    {step,5} {step / 60f,6:0.00} s  {now}");
                        last = key;
                    }
                }
            }
            CampaignInput In(CampaignButtons buttons = CampaignButtons.None, BeamType select = BeamType.None, float forward = 0)
                => new CampaignInput { Buttons = buttons, SelectWeapon = select, Move = new System.Numerics.Vector2(0, forward) };
            Run(60, "standing", _ => In());
            Run(90, "one shot", i => In(i < 2 ? CampaignButtons.Shoot : CampaignButtons.None));
            Run(90, "missiles selected", i => In(select: i < 4 ? BeamType.Missile : BeamType.None));
            Run(150, "one missile", i => In(i < 2 ? CampaignButtons.Shoot : CampaignButtons.None));
            Run(120, "a second missile, then a third 0.5 s later", i => In(i < 2 || i is >= 30 and < 32 ? CampaignButtons.Shoot : CampaignButtons.None));
            Run(120, "power beam selected", i => In(select: i < 4 ? BeamType.PowerBeam : BeamType.None));
            Run(240, "charge held 2 s, then let go", i => In(i < 120 ? CampaignButtons.Shoot : CampaignButtons.None));
            Run(600, "walking forward 10 s", _ => In(forward: 1));
            Run(120, "standing again", _ => In());
            Run(130 * 60, "standing 130 s (the idle fidgets, then the gun lowered at 105 s)", _ => In());
            Run(120, "one shot from the lowered gun", i => In(i < 2 ? CampaignButtons.Shoot : CampaignButtons.None));
            Run(90, "missiles selected", i => In(select: i < 4 ? BeamType.Missile : BeamType.None));
            Run(110 * 60, "standing 110 s with missiles (lowered again)", _ => In());
            Run(240, "walking forward 2 s, then standing", i => In(forward: i < 120 ? 1 : 0));
            Run(120, "one missile from the lowered gun", i => In(i < 2 ? CampaignButtons.Shoot : CampaignButtons.None));
            Run(120, "power beam selected", i => In(select: i < 4 ? BeamType.PowerBeam : BeamType.None));
            Run(90, "volt driver selected (a beam change)", i => In(select: i < 4 ? BeamType.VoltDriver : BeamType.None));
            Console.WriteLine($"  clip changes: {changes}; the gun's furthest point moves {jumps / Math.Max(changes, 1):0.0000} on average in that step, {changeJump:0.0000} at most");
        }

        // a gun's triangles on a screen: the box it fills, the share of the screen it covers, and its closest point
        private static void Measure(string name, List<Tri> tris, Matrix4 viewProj, float aspect, Vector3? muzzle, float near, Matrix4 view)
        {
            const int gw = 640;
            int gh = (int)MathF.Round(gw / aspect);
            var hit = new bool[gw * gh];
            float x0 = Single.MaxValue, x1 = Single.MinValue, y0 = Single.MaxValue, y1 = Single.MinValue, closest = Single.MaxValue;
            var s = new Vector2[3];
            int cut = 0;
            foreach (Tri t in tris)
            {
                bool ok = true;
                for (int k = 0; k < 3; k++)
                {
                    Vector4 c = new Vector4(t.V[k], 1) * viewProj;
                    float vz = -Vector3.TransformPosition(t.V[k], view).Z;
                    closest = MathF.Min(closest, vz);
                    if (c.W < 1e-4f) { ok = false; break; }
                    float nx = c.X / c.W, ny = c.Y / c.W;
                    if (vz < near && MathF.Abs(nx) <= 1 && MathF.Abs(ny) <= 1) cut++;
                    x0 = MathF.Min(x0, nx); x1 = MathF.Max(x1, nx); y0 = MathF.Min(y0, ny); y1 = MathF.Max(y1, ny);
                    s[k] = new Vector2((nx * 0.5f + 0.5f) * gw, (0.5f - ny * 0.5f) * gh);
                }
                if (!ok) continue;
                float area = (s[1].X - s[0].X) * (s[2].Y - s[0].Y) - (s[1].Y - s[0].Y) * (s[2].X - s[0].X);
                if (MathF.Abs(area) < 1e-6f) continue;
                int px0 = Math.Max(0, (int)MathF.Floor(MathF.Min(s[0].X, MathF.Min(s[1].X, s[2].X)))), px1 = Math.Min(gw - 1, (int)MathF.Ceiling(MathF.Max(s[0].X, MathF.Max(s[1].X, s[2].X))));
                int py0 = Math.Max(0, (int)MathF.Floor(MathF.Min(s[0].Y, MathF.Min(s[1].Y, s[2].Y)))), py1 = Math.Min(gh - 1, (int)MathF.Ceiling(MathF.Max(s[0].Y, MathF.Max(s[1].Y, s[2].Y))));
                for (int y = py0; y <= py1; y++)
                {
                    for (int x = px0; x <= px1; x++)
                    {
                        float px = x + 0.5f, py = y + 0.5f;
                        float w0 = ((s[1].X - px) * (s[2].Y - py) - (s[1].Y - py) * (s[2].X - px)) / area;
                        float w1 = ((s[2].X - px) * (s[0].Y - py) - (s[2].Y - py) * (s[0].X - px)) / area;
                        if (w0 >= 0 && w1 >= 0 && 1 - w0 - w1 >= 0) hit[y * gw + x] = true;
                    }
                }
            }
            float covered = hit.Count(h => h) / (float)hit.Length;
            // the visible part's box (clamped to the screen)
            float vx0 = MathF.Max(x0, -1), vx1 = MathF.Min(x1, 1), vy0 = MathF.Max(y0, -1), vy1 = MathF.Min(y1, 1);
            string m = "";
            if (muzzle is Vector3 mz)
            {
                Vector4 c = new Vector4(mz, 1) * viewProj;
                m = $"; muzzle at ({c.X / c.W:0.###}, {c.Y / c.W:0.###})";
            }
            Console.WriteLine($"    {name,-34} area {covered * 100,5:0.00}%  box x [{x0:0.###}, {x1:0.###}] y [{y0:0.###}, {y1:0.###}]  seen {(vx1 - vx0) / 2 * 100:0.#}% wide x {(vy1 - vy0) / 2 * 100:0.#}% tall"
                + $"; closest point {closest:0.####} (near plane {near:0.####}), {cut} on-screen points nearer than it{m}");
        }
    }
}
