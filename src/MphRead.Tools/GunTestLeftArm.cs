using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using MphRead.Entities;
using MphRecomp.Campaign;
using MphRecomp.Framing;
using MphRecomp.Import.Guns;
using OpenTK.Mathematics;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace MphRead
{
    // -guntest arm <imported gun folder> [stills folder]: the idle fidgets that show Samus's left arm (Core
    // PrimeLeftArm.cs), for a Prime 1 / Echoes gun imported with it.
    //   every fidget played whole in a match: the arm shows with the clip, for its length, then goes; the gun is back at rest
    //   every fidget broken off by a shot and by walking: the arm goes back within its blend, the shot's clip isn't lost
    //   a folder without arm.bin / arm.cfg: the same gun, no arm, those fidgets passed over
    //   cost of a step with the arm showing and without
    // Stills: each fidget at 15 / 40 / 65 / 90% of the arm's clip, the gun grey and the arm blue.
    internal static partial class GunTest
    {
        static readonly (bool Major, int Set)[] ArmFidgets = { (false, 1), (true, 0), (true, 1), (true, 2), (true, 3), (true, 4), (true, 5) };

        static List<Tri> ArmTriangles(PrimeLeftArm arm, Matrix4 model)
        {
            var tris = new List<Tri>();
            var pal = new float[32 * 16];
            for (int m = 0; m < arm.Rig.Materials.Length; m++)
            {
                HdGun.Material mat = arm.Rig.Materials[m];
                arm.FillPalette(m, pal);
                for (int v = 0; v + 2 < mat.VertexCount; v += 3)
                {
                    var t = new Tri { Colour = new Rgba32(90, 150, 235) };
                    for (int k = 0; k < 3; k++)
                    {
                        int o = (v + k) * HdGun.FloatsPerVertex;
                        var pos = new Vector4(mat.Vertices[o], mat.Vertices[o + 1], mat.Vertices[o + 2], 1);
                        Vector4 sum = Vector4.Zero;
                        for (int j = 0; j < 4; j++)
                        {
                            float w = mat.Vertices[o + 15 + j];
                            if (w <= 0) continue;
                            int b = (int)mat.Vertices[o + 11 + j] * 16;
                            var bone = new Matrix4(pal[b], pal[b + 1], pal[b + 2], pal[b + 3], pal[b + 4], pal[b + 5], pal[b + 6], pal[b + 7],
                                pal[b + 8], pal[b + 9], pal[b + 10], pal[b + 11], pal[b + 12], pal[b + 13], pal[b + 14], pal[b + 15]);
                            sum += pos * bone * w;
                        }
                        t.V[k] = Vector3.TransformPosition(sum.Xyz, model);
                    }
                    tris.Add(t);
                }
            }
            return tris;
        }

        private static int LeftArm(string dir, string outDir)
        {
            int fails = 0;
            void Check(bool ok, string what)
            {
                if (!ok) fails++;
                Console.WriteLine($"  {(ok ? "PASS" : "FAIL")} {what}");
            }
            HdGun gun = HdGun.Load(Path.Combine(dir, "gun.bin"));
            HdGun.PrimeRules? rules = gun.Prime;
            Check(rules?.LeftArm != null, $"{Path.GetFileName(dir)}: the gun carries its game's rules and the left arm");
            if (rules?.LeftArm == null) return fails;

            using CampaignHost host = CampaignHost.StartMatch(MphRecomp.Multiplayer.MatchSettings.Quick(GameMode.Battle, MphRecomp.Multiplayer.MatchArenas.Find("Combat Hall")!.Name, Hunter.Samus, 1),
                collectDrawItems: true, viewWidth: 1920, viewHeight: 1080);
            CampaignInput In(CampaignButtons b = CampaignButtons.None, float forward = 0)
                => new CampaignInput { Buttons = b, SelectWeapon = BeamType.None, Move = new System.Numerics.Vector2(0, forward) };
            PlayerEntity player = host.Player;
            for (int i = 0, alive = 0; i < 3000 && !host.Ended && alive < 90; i++)
            {
                host.Step(In());
                alive = player.Health > 0 ? alive + 1 : 0;
            }
            Features.NoIdleSway = true; // (MPH's own lowering would cut in)

            var vm = new GunViewmodel(gun);
            PrimeGunDriver driver = vm.Driver!;
            PrimeLeftArm arm = driver.Arm!;
            driver.CampaignIdle = true;
            void Step(CampaignInput input)
            {
                host.Step(input);
                if (player.Health > 0) player.Health = Math.Max(player.Health, 99);
                vm.Update(player, 1 / 60f);
            }
            bool Start(bool major, int set)
            {
                for (int i = 0; i < 600; i++)
                {
                    Step(In());
                    if (!arm.Active && driver.TryFidget(major, set)) return true;
                }
                return false;
            }
            string restClip = rules.Clips["base"][^1];
            // at rest by the pose, not the clip's name: a shot's clip stays on its last frame, which is the rest pose
            for (int i = 0; i < 120; i++) Step(In());
            Matrix4[] rest = vm.World.ToArray();
            float FromRest()
            {
                float worst = 0;
                for (int b = 0; b < rest.Length; b++) worst = MathF.Max(worst, (vm.World[b].Row3.Xyz - rest[b].Row3.Xyz).Length);
                return worst;
            }
            foreach ((bool major, int set) in ArmFidgets)
            {
                string name = $"{(major ? "major" : "minor")} {set}";
                string clip = rules.Fidgets.First(f => f.Rig == "arm" && f.Type == (major ? 1 : 0) && f.Set == set).Clip;
                float length = arm.Rig.Anims[clip].Duration;
                bool byGun = major && set < 4;
                // whole
                bool ok = Start(major, set);
                int shown = 0, together = 0, total = 0;
                bool other = true;
                while (ok && total < 900 && (total < 3 || driver.FidgetState.Length > 0 || arm.Active))
                {
                    Step(In());
                    total++;
                    if (arm.Playing == clip) shown++;
                    if (arm.Active && (byGun ? vm.Playing.StartsWith(clip, StringComparison.Ordinal) : driver.MotionPlaying.Contains("Fidget"))) together++;
                    if (driver.FidgetState.Length > 0 && !byGun && FromRest() > 0.001f) other = false;
                }
                for (int i = 0; i < 30; i++) Step(In());
                Check(ok && MathF.Abs(shown / 60f - length) < 0.06f && together >= shown - 2 && other && !arm.Active && FromRest() < 0.001f,
                    $"{name} {clip}: arm shown {shown / 60f:0.00} s (clip {length:0.00} s), the {(byGun ? "gun's" : "arm-motion rig's")} clip with it {together / 60f:0.00} s, then gone and the gun {FromRest():0.0000} from its rest pose");
                // broken off by a shot, then by walking
                foreach (bool shot in new[] { true, false })
                {
                    ok = Start(major, set);
                    for (int i = 0; i < 90; i++) Step(In());
                    ok &= arm.Active;
                    int back = 0;
                    bool fired = false;
                    while (back < 200 && arm.Active)
                    {
                        Step(shot ? In(back < 2 ? CampaignButtons.Shoot : CampaignButtons.None) : In(forward: 1));
                        if (back < 12) fired |= vm.Playing == rules.Clips["shoot"][0];
                        back++;
                    }
                    for (int i = 0; i < 120; i++) Step(In());
                    Check(ok && back / 60f < 0.7f && (!shot || fired) && FromRest() < 0.001f,
                        $"{name} broken off by {(shot ? "a shot" : "walking")}: arm gone after {back / 60f:0.00} s{(shot ? $", shot clip {(fired ? "played" : "NOT played")}" : "")}, the gun {FromRest():0.0000} from its rest pose after");
                }
            }

            // cost of a step, the arm showing and not
            {
                double Time(bool show)
                {
                    var best = double.MaxValue;
                    for (int round = 0; round < 5; round++)
                    {
                        long ticks = 0;
                        const int n = 2000;
                        for (int i = 0; i < n; i++)
                        {
                            if (show && !arm.Active) arm.Play(true, 5);
                            if (!show && arm.Active) arm.Hide();
                            long t0 = Stopwatch.GetTimestamp();
                            vm.Update(player, 1 / 60f);
                            ticks += Stopwatch.GetTimestamp() - t0;
                        }
                        best = Math.Min(best, Stopwatch.GetElapsedTime(0, ticks).TotalMilliseconds * 1000 / n);
                    }
                    return best;
                }
                double off = Time(false), on = Time(true);
                arm.Hide();
                Check(on - off < 1000, $"cost of a step: {off:0.0} microseconds without the arm, {on:0.0} with it (PC)");
            }

            // imported before the arm was read
            {
                string old = Path.Combine(Path.GetTempPath(), "guntest-arm-" + Environment.ProcessId);
                Directory.CreateDirectory(old);
                try
                {
                    foreach (string f in new[] { "gun.bin", "gun.cfg", "motion.bin" }) File.Copy(Path.Combine(dir, f), Path.Combine(old, f), true);
                    HdGun g = HdGun.Load(Path.Combine(old, "gun.bin"));
                    var v = new GunViewmodel(g);
                    bool passed = v.Driver != null && v.Driver.Arm == null;
                    for (int i = 0; i < 60; i++)
                    {
                        host.Step(In());
                        v.Update(player, 1 / 60f);
                    }
                    foreach ((bool major, int set) in ArmFidgets) passed &= !v.Driver!.TryFidget(major, set);
                    Check(passed, "the same gun without arm.bin / arm.cfg: its rules load, no arm, those fidgets passed over");
                }
                finally
                {
                    Directory.Delete(old, true);
                }
            }

            if (outDir.Length > 0)
            {
                Directory.CreateDirectory(outDir);
                (W, H) = (480, 270);
                Matrix4 view = host.Scene.ViewMatrix;
                Vector3 muzzle = Vector3.TransformPosition(new Vector3(0, 0, Fixed.ToFloat(player.Values.MuzzleOffset)), player.GunDrawTransform * view);
                float depth = -muzzle.Z / driver.RestMuzzleAhead(vm.RestMuzzle());
                Matrix4 vp = view * ViewFraming.VanillaProjection(host.Scene.PerspectiveMatrix, driver.FovY, W / (float)H);
                using var img = new Image<Rgba32>(W * 4, H * ArmFidgets.Length, new Rgba32(24, 26, 32));
                for (int row = 0; row < ArmFidgets.Length; row++)
                {
                    (bool major, int set) = ArmFidgets[row];
                    float length = arm.Rig.Anims[rules.Fidgets.First(f => f.Rig == "arm" && f.Type == (major ? 1 : 0) && f.Set == set).Clip].Duration;
                    using var line = new Image<Rgba32>(W * 4, H, new Rgba32(24, 26, 32));
                    for (int col = 0; col < 4; col++)
                    {
                        driver.PoseFidget(major, set, length * (0.15f + 0.25f * col));
                        List<Tri> tris = SkinnedTriangles(vm, driver.ModelMatrix(view, depth));
                        tris.AddRange(ArmTriangles(arm, driver.ArmMatrix(view, depth)));
                        Raster(line, col * W, tris, vp);
                    }
                    for (int y = 0; y < H; y++) for (int x = 0; x < W * 4; x++) img[x, row * H + y] = line[x, y];
                }
                string file = Path.Combine(outDir, $"arm_{Path.GetFileName(dir)}.png");
                img.SaveAsPng(file);
                Console.WriteLine($"  stills: {file} (rows: minor 1, major 0-5)");
            }
            Console.WriteLine($"  -guntest arm {Path.GetFileName(dir)}: {(fails == 0 ? "PASS" : fails + " FAILED")}");
            return fails == 0 ? 0 : 1;
        }
    }
}
