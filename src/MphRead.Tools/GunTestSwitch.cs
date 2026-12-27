using System;
using System.IO;
using System.Linq;
using MphRead;
using MphRead.Entities;
using MphRecomp.Campaign;
using OpenTK.Mathematics;

namespace MphRead
{
    // The beam switch: MPH's own gun clip in numbers, beside what the Prime gun's missile clip moves
    internal static partial class GunTest
    {
        // -guntest chargefx <gun folder>: what each layer of the charge glow shows, step by step
        private static void ChargeFx(string dir)
        {
            PrimeGunEffects fx = PrimeGunEffects.Load(dir) ?? throw new ProgramException("no effects in " + dir);
            foreach (string line in File.ReadAllLines(Path.Combine(dir, MphRecomp.Import.Guns.GunFx.Dir, MphRecomp.Import.Guns.GunFx.Cfg))) Console.WriteLine(line);
            void Dump(MphRecomp.Import.Retro.Part.Elem? e, string pad)
            {
                if (e == null) return;
                Console.WriteLine($"{pad}{e.Cat} {e.Kind} f {e.F} i {e.I} b {e.B} id {e.Id:x8}{(e.Keys == null ? "" : $" percent {e.Percent} loop {e.Loop} {e.LoopStart}-{e.LoopEnd} keys " + String.Join(" ", e.Keys.Select(k => k.ToString("0.###"))))}");
                foreach (var k in e.Kids) Dump(k, pad + "  ");
            }
            foreach (string f in Directory.GetFiles(fx.Dir, "*.part"))
            {
                uint id = UInt32.Parse(Path.GetFileNameWithoutExtension(f), System.Globalization.NumberStyles.HexNumber);
                var part = fx.Lib.Get(id)!;
                Console.WriteLine($"== {id:x8} spawns {String.Join(" ", part.Spawns.Select(s => $"{s.Frame}:{s.Part:x8}"))}");
                foreach (var (tag, e) in part.Props)
                {
                    if (e == null || e.Kind == "CNST" && e.Kids.Length == 0 && e.F == 0 && e.I == 0 && e.Id == 0 && !e.B || e.Kind == "BOOL" && !e.B) continue;
                    Console.WriteLine(" " + tag);
                    Dump(e, "    ");
                }
            }
            var boards = new System.Collections.Generic.List<RetroBillboard>();
            var models = new System.Collections.Generic.List<RetroModelParticle>();
            for (int f = 0; f < 150; f++)
            {
                fx.Advance(charging: true, shot: false);
                boards.Clear();
                models.Clear();
                fx.Collect(Matrix4.Identity, boards, models);
                if (!fx.GlowOn) continue;
                var by = boards.GroupBy(b => b.Texture).Select(g => $"{g.Key:x8} n{g.Count()} size {g.Max(b => b.Size):0.000} light {g.Sum(b => b.Size * b.Size * b.Color.W * (b.Color.X + b.Color.Y + b.Color.Z) / 3):0.00000}")
                    .Concat(models.GroupBy(m => m.Model).Select(g => $"mdl {g.Key:x8} n{g.Count()} scale {g.Max(m => m.Transform.Row0.Length):0.000} a {g.Max(m => m.Color.W):0.00} rgb {g.First().Color.X:0.00}"));
                foreach (RetroBillboard b in boards.Where(b => b.LineWidthPx > 0).Take(f % 10 == 5 ? 4 : 0))
                {
                    Console.WriteLine($"    line {b.Position} -> {b.LineEnd} (long {(b.LineEnd - b.Position).Length:0.0000}) wide {b.LineWidthPx} px, {b.Color}, uv {b.Uv}");
                }
                Console.WriteLine($"{f,3} charge {fx.ChargeFactor:0.00} aux {(fx.AuxOn ? 1 : 0)} | {String.Join(" | ", by)}");
            }
            // letting go: the charged shot's flash, then an uncharged shot's
            for (int f = 0; f < 24; f++)
            {
                fx.Advance(charging: false, shot: f == 12, chargedShot: f == 0);
                boards.Clear();
                models.Clear();
                fx.Collect(Matrix4.Identity, boards, models);
                Console.WriteLine($"{(f < 12 ? "charged shot" : "shot")} +{f % 12} flash {fx.FlashOn} glow {fx.GlowOn} beams {fx.BeamsOn} | {String.Join(" | ", boards.GroupBy(b => b.Texture).Select(g => $"{g.Key:x8} n{g.Count()} size {g.Max(b => b.Size):0.000} a {g.Max(b => b.Color.W):0.00}"))}");
            }
        }

        // -guntest switchmotion <gun folder> [hunter]
        private static void SwitchMotion(string dir, Hunter hunter)
        {
            ModelInstance inst = Read.GetModelInstance(Metadata.HunterModels[hunter][3], noCache: true);
            Model model = inst.Model;
            Matrix4[][] Play(GunAnimation st)
            {
                inst.SetAnimation(Metadata.GunAnimationIds[(int)hunter, (int)st, 0], slot: 0, SetFlags.Node);
                AnimationInfo info = inst.AnimInfo;
                var all = new Matrix4[Math.Max(1, info.FrameCount[0])][];
                for (int f = 0; f < all.Length; f++)
                {
                    info.Frame[0] = f;
                    model.ComputeNodeMatrices(0);
                    model.AnimateNodes(0, false, Matrix4.Identity, model.Scale, info);
                    all[f] = model.Nodes.Select(x => x.Animation).ToArray();
                }
                return all;
            }
            Matrix4[] idle = Play(GunAnimation.Idle)[0];
            for (int i = 0; i < model.Nodes.Count; i++)
            {
                Console.WriteLine($"  node {i,2} {model.Nodes[i].Name,-18} parent {model.Nodes[i].ParentIndex,2} meshes {model.Nodes[i].MeshCount} idle at {idle[i].ExtractTranslation()}");
            }
            foreach (GunAnimation st in new[] { GunAnimation.Switch, GunAnimation.MissileOpen, GunAnimation.MissileClose, GunAnimation.Unknown9, GunAnimation.MissileShot, GunAnimation.ChargingMissile, GunAnimation.FullChargeMissile })
            {
                Matrix4[][] m = Play(st);
                Console.WriteLine($"  MPH {st}: {m.Length} frames; per node: move from idle (model axes) and turn (axis, degrees), its own part (the parent's taken out)");
                for (int i = 0; i < model.Nodes.Count; i++)
                {
                    int p = model.Nodes[i].ParentIndex;
                    Matrix4 Local(Matrix4[] w) => p >= 0 ? w[i] * w[p].Inverted() : w[i];
                    Matrix4 rest = Local(idle);
                    string line = "";
                    float far = 0;
                    for (int f = 0; f < m.Length; f++)
                    {
                        Matrix4 l = Local(m[f]);
                        Vector3 move = l.ExtractTranslation() - rest.ExtractTranslation();
                        (l.ExtractRotation() * rest.ExtractRotation().Inverted()).ToAxisAngle(out Vector3 axis, out float angle);
                        if (angle > MathF.PI) { angle = MathF.Tau - angle; axis = -axis; }
                        float deg = MathHelper.RadiansToDegrees(angle);
                        if (deg < 0.05f) axis = Vector3.Zero;
                        far = MathF.Max(far, move.Length + angle);
                        line += $"\n      {f,2}: {move.X,8:0.0000} {move.Y,8:0.0000} {move.Z,8:0.0000}  | {axis.X,5:0.00} {axis.Y,5:0.00} {axis.Z,5:0.00} {deg,6:0.0}  scale {l.ExtractScale().X:0.00} {l.ExtractScale().Y:0.00} {l.ExtractScale().Z:0.00}";
                    }
                    if (far > 0.002f) Console.WriteLine($"    {model.Nodes[i].Name}{line}");
                }
            }

            HdGun g = HdGun.Load(Path.Combine(dir, "gun.bin"));
            HdGun.Anim rb = g.Anims["powerBasePosition"];
            foreach (string clip in new[] { "powerMissleOpen", "powerMissleAway", "genericMissleShoot", "genericMissleReload", "powerChargeUp", "powerChargeLoop", "powerFidgetAdjustNozzle" })
            {
                HdGun.Anim? a = g.Anims.Values.FirstOrDefault(x => String.Equals(x.Name, clip, StringComparison.OrdinalIgnoreCase));
                if (a == null) { Console.WriteLine($"  no clip {clip}: {String.Join(" ", g.Anims.Keys)}"); continue; }
                Console.WriteLine($"  Prime {clip}: {a.Duration:0.000} s, {a.Keys} keys; bones that move (local)");
                for (int b = 0; b < g.BoneCount; b++)
                {
                    g.Sample(rb, 0, b, out Quaternion r0, out Vector3 t0);
                    string line = "";
                    float far = 0;
                    int steps = Math.Min(a.Keys - 1, 24);
                    for (int k = 0; k <= steps; k++)
                    {
                        g.Sample(a, a.Duration * k / steps, b, out Quaternion r, out Vector3 t);
                        (r * r0.Inverted()).ToAxisAngle(out Vector3 axis, out float angle);
                        if (angle > MathF.PI) { angle = MathF.Tau - angle; axis = -axis; }
                        far = MathF.Max(far, (t - t0).Length * 10 + angle);
                        line += $"\n      {a.Duration * k / steps:0.000}: {t.X - t0.X,8:0.0000} {t.Y - t0.Y,8:0.0000} {t.Z - t0.Z,8:0.0000} | {axis.X,5:0.00} {axis.Y,5:0.00} {axis.Z,5:0.00} {MathHelper.RadiansToDegrees(angle),6:0.0}";
                    }
                    if (far > 0.01f) Console.WriteLine($"    {b} {g.Names[b]} (parent {(g.Parent[b] >= 0 ? g.Names[g.Parent[b]] : "-")}, bind {g.Bind[b]}){line}");
                }
            }
            Console.WriteLine("  bones, with the vertices each holds (weight over half) and their span along the barrel:");
            for (int b = 0; b < g.BoneCount; b++) Console.WriteLine($"    {b,2} {g.Names[b],-22} parent {(g.Parent[b] >= 0 ? g.Names[g.Parent[b]] : "-"),-22} bind {g.Bind[b]}");
        }
    }
}
