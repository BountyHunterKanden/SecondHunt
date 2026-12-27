using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using MphRecomp.Import.Brawl;
using MphRecomp.Render;
using Edge = MphRecomp.Import.BrawlBody.PaintField.Edge;

namespace MphRecomp.Import.BrawlBody
{
    // The HD alt forms' own textures, painted on the user's device from the DS alt form's textures (their MPH ROM) and the
    // trophy's (their Brawl disc). Each painter is the PC script that made the accepted look (brawl_extract/rig_work/hd_alt:
    // hdalt_build.py, lj_build.py, dl_build.py style r, turret_tex.py) with that script's final numbers.
    public static class AltTextures
    {
        public sealed record Picture(string Name, int W, int H, byte[] Rgba);

        // form: a recipe's "form" (HdAltMaterials)
        public static IEnumerable<Picture> Paint(string form, Func<string, BrawlTexture> trophy) => form switch
        {
            "Kanden" => Kanden(true),
            "KandenBomb" => Kanden(false),
            "Noxus" => Noxus(trophy),
            "Spire" => Spire(trophy),
            "Sylux" => Sylux(),
            "WeavelTurret" => Gun(trophy, "weavel_t", Textures("WeavelAlt_Turret_lod0").MaxBy(d => d.W)!, null),
            "WeavelBody" => WeavelGun(trophy),
            _ => Enumerable.Empty<Picture>(),
        };

        // a DS texture, 0..1
        sealed class Ds
        {
            public readonly int H, W;
            public readonly PaintField R, G, B, A;
            public readonly GeometryBaker.Batch Batch;
            public Ds(GeometryBaker.Batch b)
            {
                Batch = b; H = b.H; W = b.W;
                int[] px = b.Pixels!;
                PaintField Of(int shift) => new(H, W, i => ((px[i] >> shift) & 255) / 255.0);
                R = Of(0); G = Of(8); B = Of(16); A = Of(24);
            }
            public PaintField Lum => new(H, W, i => 0.3 * R.V[i] + 0.59 * G.V[i] + 0.11 * B.V[i]);
        }

        static List<Ds> Textures(string model)
        {
            MphRead.Model m = MphRead.Read.GetModelInstance(model, noCache: true).Model;
            return GeometryBaker.Bake(m, new float[3], out _, useAnimation: false, useMatrixStack: true, skinned: true)
                .OrderByDescending(b => b.Verts.Count).Where(b => b.Pixels != null).Select(b => new Ds(b)).ToList();
        }

        static byte Byte(double v) => (byte)Math.Round(Math.Clamp(v, 0, 1) * 255);
        static Picture Rgb(string name, PaintField r, PaintField g, PaintField b, PaintField? a = null, bool cut = false)
        {
            var px = new byte[r.V.Length * 4];
            Parallel.For(0, r.V.Length, i =>
            {
                byte B(double v) => cut ? (byte)(Math.Clamp(v, 0, 1) * 255) : Byte(v);   // cut: numpy's astype, the fraction dropped
                px[i * 4] = B(r.V[i]); px[i * 4 + 1] = B(g.V[i]); px[i * 4 + 2] = B(b.V[i]); px[i * 4 + 3] = a == null ? (byte)255 : B(a.V[i]);
            });
            return new Picture(name, r.W, r.H, px);
        }
        static Picture Grey(string name, PaintField f, bool cut = false) => Rgb(name, f, f, f, null, cut);
        static bool[] Where(PaintField f, Func<double, bool> on) => Array.ConvertAll(f.V, v => on(v));
        static bool[] Not(bool[] b) => Array.ConvertAll(b, x => !x);
        static IEnumerable<double> In(PaintField f, bool[] w) => f.V.Where((_, i) => w[i]);
        static double Median(IEnumerable<double> v) => PaintField.Percentile(v, 50);

        // ---- Kanden's Stinglarva and its tail bomb: the DS yellow as clean x8 stripes over the trophy's chrome
        static IEnumerable<Picture> Kanden(bool eye)
        {
            const int Up = 8;
            Ds main = Textures("KandenAlt_lod0").MaxBy(d => d.H)!;
            int h = main.H, w = main.W;
            var least = new PaintField(h, w, i => Math.Min(main.R.V[i], main.G.V[i]));
            var yellow = new PaintField(h, w, i => least.V[i] - main.B.V[i]);
            PaintField head = yellow.Cut(0.12, Up, 3, 1.3, Edge.Mirror), rest = yellow.Cut(0.18, Up, 2, 0.75, Edge.Mirror);
            yield return Grey("alt_mask", new PaintField(h * Up, w * Up, i => i % (w * Up) + 0.5 < 0.5 * w * Up ? head.V[i] : rest.V[i]));
            bool[] on = Where(yellow, v => v >= 0.18);
            PaintField lum = main.Lum.Spread(Not(on));
            PaintField Detail(double lo) => new PaintField(h, w, i => 0.5 * (lo + (1.6 - lo) * Math.Clamp((lum.V[i] - 0.035) / 0.3, 0, 1))).Blur(0.5, Edge.Mirror).Zoom(Up, Edge.Mirror);
            yield return Grey("alt_detail", Detail(0.8), cut: true);
            double top = PaintField.Percentile(In(least, on), 97);
            PaintField shade = new PaintField(h, w, i => on[i] ? Math.Clamp(least.V[i] / top, 0, 1) : 0).Spread(on).Blur(0.6, Edge.Mirror).Zoom(Up, Edge.Mirror).Clip(0, 1);
            yield return Rgb("alt_grad", shade.Map(v => v * 0.9647059), shade, new PaintField(h * Up, w * Up), null, cut: true);
            if (!eye) yield break;
            // the eye cap: the head's stripes inside the cap's own outline (the DS model's first six triangles)
            var inside = new bool[head.V.Length];
            const int S = GeometryBaker.StrideSkinned;
            for (int t = 0; t < 6; t++)
            {
                var p = new (int X, int Y)[3];
                for (int k = 0; k < 3; k++) { int o = (t * 3 + k) * S; p[k] = ((int)((double)main.Batch.Verts[o + 6] * w * Up), (int)((double)main.Batch.Verts[o + 7] * h * Up)); }
                Fill(inside, w * Up, h * Up, p);
            }
            yield return Grey("alt_eye_mask", new PaintField(h * Up, w * Up, i => inside[i] ? head.V[i] : 0));
            yield return Grey("alt_eye_detail", Detail(0.35), cut: true);
        }

        static void Fill(bool[] to, int w, int h, (int X, int Y)[] p)
        {
            for (int y = Math.Max(0, p.Min(q => q.Y)); y <= Math.Min(h - 1, p.Max(q => q.Y)); y++)
            {
                double lo = double.MaxValue, hi = double.MinValue;
                for (int k = 0; k < p.Length; k++)
                {
                    var (a, b) = (p[k], p[(k + 1) % p.Length]);
                    if (y < Math.Min(a.Y, b.Y) || y > Math.Max(a.Y, b.Y)) continue;
                    if (a.Y == b.Y) { lo = Math.Min(lo, Math.Min(a.X, b.X)); hi = Math.Max(hi, Math.Max(a.X, b.X)); continue; }
                    double x = a.X + (double)(y - a.Y) * (b.X - a.X) / (b.Y - a.Y);
                    lo = Math.Min(lo, x); hi = Math.Max(hi, x);
                }
                for (int x = Math.Max(0, (int)Math.Floor(lo + 0.5)); x <= Math.Min(w - 1, (int)Math.Ceiling(hi - 0.5)); x++) to[y * w + x] = true;
            }
        }

        // ---- Noxus's Vhoscythe: the blade's trail (the DS ArmTracer) in the trophy's own light gradient
        static IEnumerable<Picture> Noxus(Func<string, BrawlTexture> trophy)
        {
            List<Ds> all = Textures("NoxAlt_lod0");
            Ds main = all.MaxBy(d => d.H)!;
            Ds trail = all.Where(d => d != main).MinBy(d => d.G.V.Zip(d.R.V).Average(p => p.First - p.Second))!;
            BrawlTexture light = trophy("NoxusLight02");
            PaintField lum = trail.Lum;
            bool[] seen = Where(trail.A, a => a > 0.05);
            double top = Math.Max(In(lum, seen).DefaultIfEmpty(1).Max(), 1e-3);
            PaintField t = lum.Map(v => v / top).Spread(seen);
            PaintField Channel(int k) => t.Map(v =>
            {
                double x = (1 - Math.Clamp(v, 0, 1)) * (light.Height - 1);
                int i = (int)x, j = Math.Min(i + 1, light.Height - 1);
                double At(int row) => light.Rgba[(row * light.Width + light.Width / 2) * 4 + k] / 255.0;
                return At(i) * (1 - (x - i)) + At(j) * (x - i);
            }).Zoom(8, Edge.Hold);
            yield return Rgb("alt_trail", Channel(0), Channel(1), Channel(2), trail.A.Zoom(8, Edge.Hold));
        }

        // ---- Sylux's Lockjaw: the DS green lights in the trophy's green, its paint over the trophy's grey
        static IEnumerable<Picture> Sylux()
        {
            const int Up = 8;
            List<Ds> all = Textures("SyluxAlt_lod0");
            Ds plates = all.MaxBy(d => d.H * d.W)!, beam = all.Where(d => d != plates).MaxBy(d => (double)d.W / d.H)!;
            int h = plates.H, w = plates.W;
            double[] R = plates.R.V, G = plates.G.V, B = plates.B.V;
            var green = new PaintField(h, w, i => G[i] - Math.Max(R[i], B[i]));
            var mean = new PaintField(h, w, i => (R[i] + G[i] + B[i]) / 3);
            bool[] lit = Where(green, v => v >= 0.25), dull = Not(lit);
            yield return Grey("alt_mask", green.Cut(0.25, Up, 1, 0.08, Edge.Mirror));
            double top = Math.Max(PaintField.Percentile(In(plates.G, lit), 97), 1e-3);
            PaintField glow = new PaintField(h, w, i => lit[i] ? Math.Clamp(G[i] / top, 0, 1) : 0).Spread(lit).Blur(0.6, Edge.Mirror).Zoom(Up, Edge.Mirror).Clip(0, 1);
            var none = new PaintField(h * Up, w * Up);
            yield return Rgb("alt_grad", none, glow.Map(v => 0.55 + 0.45 * v), none);
            double mid = Median(mean.V.Where((v, i) => dull[i] && v >= 0.16));
            PaintField paint = mean.Spread(dull);
            PaintField dark = paint.Map(v => -v).Cut(-0.16, Up, 1, 0.08, Edge.Mirror);
            PaintField detail = paint.Map(v => Math.Clamp(v / mid, 0.45, 1.5)).Blur(0.5, Edge.Mirror).Map(v => v / 2).Zoom(Up, Edge.Mirror).Clip(0, 1);
            PaintField Navy(double ratio) => new(h * Up, w * Up, i => detail.V[i] * (1 - dark.V[i]) + ratio / 2 * Math.Clamp(detail.V[i] * 2, 0.6, 1.2) * dark.V[i]);
            yield return Rgb("alt_detail", Navy(0.153 / 0.221), Navy(0.134 / 0.412), Navy(0.200 / 0.410));
            PaintField Arc(PaintField f) => f.Zoom(Up, Edge.Hold, Edge.Wrap);
            yield return Rgb("alt_beam", Arc(beam.R), Arc(beam.G), Arc(beam.B), Arc(beam.A));
            // (the orb's streaks, turned off by the owner: a clear picture)
            var white = new PaintField(512, 1024, _ => 1);
            yield return Rgb("alt_core", white, white, white, new PaintField(512, 1024));
        }

        // ---- Weavel's turret: the DS gun's light and shade in the trophy forearm's metal and gold, the trophy's grain
        // and his biped's DS gun the same way (hd_hunters/weavel_gun/gun_tex.py), its energy blade's strip in the free top right corner
        static IEnumerable<Picture> WeavelGun(Func<string, BrawlTexture> trophy)
        {
            List<Ds> all = Textures("Weavel_lod0");
            Ds gun = all.MaxBy(d => d.W)!, blade = all.MinBy(d => d.W)!;
            return Gun(trophy, "weavel_g", gun, blade);
        }
        static IEnumerable<Picture> Gun(Func<string, BrawlTexture> trophy, string name, Ds ds, Ds? blade)
        {
            const int S = 8;
            int h = ds.H * S, w = ds.W * S;
            BrawlTexture c = trophy("weavel_c");
            static double Lum(double r, double g, double b) => 0.299 * r + 0.587 * g + 0.114 * b;
            // the same to the last bit as the accepted pictures' (numpy's fused sum): texels as bright as each other rank by it
            static double Fused(double r, double g, double b) => Math.FusedMultiplyAdd(b, 0.114, Math.FusedMultiplyAdd(r, 0.299, g * 0.587));
            List<double[]> Part(double y0, double y1, double x0, double x1)
            {
                var l = new List<double[]>();
                for (int y = (int)(y0 * 512); y < (int)(y1 * 512); y++) for (int x = (int)(x0 * 512); x < (int)(x1 * 512); x++)
                    { int o = (y * c.Width + x) * 4; l.Add(new double[] { c.Rgba[o], c.Rgba[o + 1], c.Rgba[o + 2] }); }
                return l;
            }
            // its texels by brightness in 64 equal shares: each share's mean colour
            static double[][] Shares(IEnumerable<double[]> texels)
            {
                double[][] s = texels.OrderBy(p => Lum(p[0], p[1], p[2])).ToArray();
                var r = new double[64][];
                for (int i = 0, at = 0; i < 64; i++)
                {
                    int n = s.Length / 64 + (i < s.Length % 64 ? 1 : 0), from = at;
                    r[i] = Enumerable.Range(0, 3).Select(k => s.Skip(from).Take(n).Average(p => p[k])).ToArray();
                    at += n;
                }
                return r;
            }
            double[][] metal = Shares(Part(.415, .59, .40, .655)), gold = Shares(Part(.195, .265, .375, .445).Where(p => Lum(p[0], p[1], p[2]) > 60));
            static double Share(double[][] s, double x, int k) { double q = Math.Clamp(x, 0, 1) * 63; int i = Math.Min((int)q, 62); return s[i][k] + (s[i + 1][k] - s[i][k]) * (q - i); }
            PaintField r0 = ds.R.Map(v => Math.Round(v * 255)), g0 = ds.G.Map(v => Math.Round(v * 255)), b0 = ds.B.Map(v => Math.Round(v * 255));   // (whole: Rank compares them)
            PaintField r1 = Lanczos(r0, S), g1 = Lanczos(g0, S), b1 = Lanczos(b0, S);
            var lum = new PaintField(h, w, i => Fused(r1.V[i], g1.V[i], b1.V[i]));
            PaintField glow = Lanczos(new PaintField(ds.H, ds.W, i =>
            {
                double r = Math.Round(r0.V[i]), g = Math.Round(g0.V[i]), b = Math.Round(b0.V[i]);
                return (r > 150 && r > b * 1.6) || (r > 120 && g > 90 && b < 70) ? 255 : 0;
            }), S).Map(v => Math.Clamp((v / 255 - 0.5) * 4 + 0.5, 0, 1));
            double[] order = Enumerable.Range(0, ds.H * ds.W).Select(i => blade != null ? Lum(r0.V[i], g0.V[i], b0.V[i]) : Fused(r0.V[i], g0.V[i], b0.V[i])).OrderBy(x => x).ToArray();
            double Rank(double v) { int lo = 0, hi = order.Length; while (lo < hi) { int m = (lo + hi) / 2; if (order[m] < v) lo = m + 1; else hi = m; } return (double)lo / order.Length; }
            double least = lum.V.Min(), range = lum.V.Max() - least + 1e-9;
            // the grain: a patch of the trophy's metal less its own blur, tiled
            int gy = (int)(.43 * 512), gh = (int)(.58 * 512) - gy, gx = (int)(.585 * 512), gw = (int)(.65 * 512) - gx;
            PaintField Out(int k)
            {
                var patch = new PaintField(gh, gw, i => c.Rgba[((gy + i / gw) * c.Width + gx + i % gw) * 4 + k]);
                PaintField soft = SoftOne(patch);
                return new PaintField(h, w, i =>
                {
                    int p = i / w % gh * gw + i % w % gw;
                    double g = glow.V[i];
                    double v = Share(metal, Rank(lum.V[i]), k) * (1 - g) + Share(gold, (lum.V[i] - least) / range, k) * g + (patch.V[p] - soft.V[p]) * 0.3 * (1 - g);
                    return Math.Floor(Math.Clamp(v, 0, 255)) / 255;
                });
            }
            PaintField[] made = { Out(0), Out(1), Out(2) };
            if (blade != null)
            {
                PaintField l = new(blade.H, blade.W, i => Lum(blade.R.V[i] * 255, blade.G.V[i] * 255, blade.B.V[i] * 255));
                double low = l.V.Min(), wide = l.V.Max() - low + 1e-9;
                for (int k = 0; k < 3; k++)
                {
                    PaintField strip = Lanczos(l.Map(v => Math.Floor(Share(gold, (v - low) / wide, k))), S);
                    for (int i = 0; i < strip.V.Length; i++) made[k].V[i / strip.W * w + w - strip.W + i % strip.W] = strip.V[i] / 255;
                }
            }
            yield return Rgb(name, made[0], made[1], made[2]);
        }

        // Pillow's LANCZOS enlargement (whole bytes after each direction)
        static PaintField Lanczos(PaintField f, int up)
        {
            static double Sinc(double x) => x == 0 ? 1 : Math.Sin(Math.PI * x) / (Math.PI * x);
            PaintField Across(PaintField a) => new(a.W * up, a.H, i =>   // (turned as it goes: twice = the right way round)
            {
                int x = i / a.H, y = i % a.H;
                double mid = (x + 0.5) / up, sum = 0, v = 0;
                for (int k = Math.Max(0, (int)(mid - 3 + 0.5)); k < Math.Min(a.W, (int)(mid + 3 + 0.5)); k++)
                {
                    double d = k + 0.5 - mid, q = Math.Abs(d) < 3 ? Sinc(d) * Sinc(d / 3) : 0;
                    sum += q; v += q * a.V[y * a.W + k];
                }
                return Math.Clamp(Math.Floor(v / sum + 0.5), 0, 255);
            });
            return Across(Across(f));
        }

        // Pillow's GaussianBlur(1): three box blurs a quarter texel wide each way, whole bytes after each
        static PaintField SoftOne(PaintField f)
        {
            for (int pass = 0; pass < 6; pass++)
            {
                PaintField a = f;
                int step = pass < 3 ? 1 : a.W;
                f = new PaintField(a.H, a.W, i =>
                {
                    int at = pass < 3 ? i % a.W : i / a.W, n = pass < 3 ? a.W : a.H;
                    return Math.Floor((4 * a.V[i] + a.V[at > 0 ? i - step : i] + a.V[at < n - 1 ? i + step : i] + 2) / 6);   // (halves go down)
                });
            }
            return f;
        }

        // ---- Spire's Dialanche: glossy red-brown rock in plates (our own, from noise), split along the DS rock's cracks
        static IEnumerable<Picture> Spire(Func<string, BrawlTexture> trophy)
        {
            const int Up = 16;
            // the trophy orange's own contrast
            BrawlTexture tc = trophy("Spire_torsoA_c");
            var orange = new List<double>();
            for (int i = 0; i < tc.Rgba.Length; i += 4)
            {
                double r = tc.Rgba[i] / 255.0, g = tc.Rgba[i + 1] / 255.0, b = tc.Rgba[i + 2] / 255.0, hi = Math.Max(r, Math.Max(g, b)), lo = Math.Min(r, Math.Min(g, b));
                if (r > b + 0.25 && (hi - lo) / Math.Max(hi, 1e-3) > 0.5) orange.Add(0.3 * r + 0.59 * g + 0.11 * b);
            }
            double contrast = PaintField.Percentile(orange, 90) / PaintField.Percentile(orange, 10);
            List<Ds> all = Textures("SpireAlt_lod0");
            Ds core = all.First(d => d.Batch.Texgen), trail = all.First(d => d != core && d.A.V.Min() < 0.5);
            const int S = GeometryBaker.StrideSkinned;
            static float FirstNode(Ds d) => Enumerable.Range(0, d.Batch.Verts.Count / S).Min(v => d.Batch.Verts[v * S + 11]);
            var noise = new PaintRandom(7);
            int n = 0;
            foreach (Ds rock in all.Where(d => d != core && d != trail).OrderBy(FirstNode))
            {
                PaintField lum = rock.Lum;
                bool[] crack = Where(lum, v => v < 0.22), face = Not(crack);
                PaintField soft = lum.Blur(0.7, Edge.Wrap);
                PaintField m = soft.Map(v => -v).Cut(-PaintField.Percentile(soft.V, 100.0 * crack.Count(x => x) / crack.Length), Up, 1.5, 0.08, Edge.Wrap);
                double[] lit = In(lum, face).ToArray();
                double g = Math.Log(contrast) / Math.Log(PaintField.Percentile(lit, 90) / PaintField.Percentile(lit, 10)), mid = Median(lit);
                PaintField df = lum.Spread(face).Map(v => Math.Clamp(Math.Pow(v / mid, g), 0.6, 1.3)).Blur(0.5, Edge.Wrap).Map(v => v / 2).Zoom(Up, Edge.Wrap).Map(v => Math.Clamp(v, 0, 1) * 2);
                foreach (Picture p in Rock(m, df, noise, new PaintRandom(11 + n), n == 0 ? "" : "2")) yield return p;
                n++;
            }
            PaintField Big(PaintField f) => f.Zoom(Up, Edge.Hold).Clip(0, 1);
            PaintField tr = Big(trail.R), tg = Big(trail.G), tb = Big(trail.B);
            var hot = new PaintField(tr.H, tr.W, i => 0.3 * tr.V[i] + 0.59 * tg.V[i] + 0.11 * tb.V[i]);
            double top = Math.Max(PaintField.Percentile(hot.V, 99), 1e-3);
            hot = hot.Map(v => Math.Pow(Math.Clamp(v / top, 0, 1), 1.5));
            yield return Rgb("alt_trail", hot.Map(_ => 1), hot.Map(v => 0.42 + (0.95 - 0.42) * v), hot.Map(v => 0.55 * v), Big(trail.A));
        }

        static readonly double[] RampAt = { 0, 0.3, 0.5, 0.68, 0.85, 1 };
        static readonly double[][] RampColour = { new[] { 0.22, 0.38, 0.55, 0.78, 0.86, 0.94 }, new[] { 0.045, 0.09, 0.18, 0.35, 0.62, 0.80 }, new[] { 0.015, 0.03, 0.05, 0.09, 0.40, 0.64 } };

        static IEnumerable<Picture> Rock(PaintField m, PaintField df, PaintRandom noise, PaintRandom own, string k)
        {
            const double U = 2, Bevel = 22, Bump = 48;
            int h = m.H, w = m.W;
            PaintField New(Func<int, double> f) => new(h, w, f);
            PaintField Blur(PaintField f, double s) => f.Blur(s, Edge.Wrap);
            static double Std(PaintField f, out double mean) { double a = mean = f.V.Average(); return Math.Sqrt(f.V.Average(v => (v - a) * (v - a))); }
            PaintField Grain(double size, int octaves)
            {
                var sum = new PaintField(h, w);
                for (int o = 0; o < octaves; o++)
                {
                    double s = size / (1 << o), k = Math.Pow(0.55, o) * s;
                    PaintField b = Blur(noise.Normals(h, w), s);
                    for (int i = 0; i < sum.V.Length; i++) sum.V[i] += b.V[i] * k;
                }
                double std = Std(sum, out double mean) + 1e-9;
                return sum.Map(v => (v - mean) / std);
            }
            // each texel's nearest cell and how far it is from the edge between its two nearest, tiling
            (int[] Cell, PaintField Edge) Cells(double[] ys, double[] xs)
            {
                var cell = new int[h * w];
                PaintField e = New(i =>
                {
                    double d1 = 1e9, d2 = 1e9;
                    for (int q = 0; q < ys.Length; q++)
                    {
                        double dy = Math.Abs(i / w - ys[q]), dx = Math.Abs(i % w - xs[q]);
                        dy = Math.Min(dy, h - dy); dx = Math.Min(dx, w - dx);
                        double d = Math.Sqrt(dx * dx + dy * dy);
                        if (d < d1) { d2 = d1; d1 = d; cell[i] = q; } else if (d < d2) d2 = d;
                    }
                    return (d2 - d1) / 2;
                });
                return (cell, e);
            }
            const int Plates = 9;
            PaintField d = PaintField.Distance(Array.ConvertAll(m.V, v => v >= 0.5), h, w);
            var (plate, e) = Cells(own.Uniform(0, h, Plates), own.Uniform(0, w, Plates));
            e = Blur(e, U);
            double[] shades = { -0.28, -0.18, -0.08, 0.0, 0.08, 0.2, 0.32 };
            double[] bias = Enumerable.Range(0, Plates).Select(_ => own.Choice(shades)).ToArray();
            PaintField big = Grain(14 * U, 3), middle = Grain(5 * U, 3), tone = Blur(New(i => bias[plate[i]]), 3 * U);
            PaintField v = New(i => Math.Clamp(0.38 + 0.19 * big.V[i] + 0.04 * middle.V[i] + tone.V[i] + 0.15 * (df.V[i] - 1), 0, 1));
            double[] lift = own.Uniform(-0.15, 0.15, Plates);
            PaintField slab = New(i => 1 - Math.Pow(1 - Math.Clamp(d.V[i] / (Bevel * U), 0, 1), 2.2));
            PaintField seam = New(i => { double q = 1 - Math.Clamp(e.V[i] / (0.5 * Bevel * U), 0, 1); return 0.55 + 0.45 * (1 - q * q); });
            PaintField crackle = Cells(own.Uniform(0, h, 40), own.Uniform(0, w, 40)).Edge, broken = Grain(20 * U, 2);
            PaintField frac = Blur(New(i => { double q = crackle.V[i] / (1.1 * U); return broken.V[i] > 0.1 ? Math.Exp(-q * q) * slab.V[i] : 0; }), 0.6 * U);
            PaintField grain = Grain(10 * U, 4), fine = Grain(2 * U, 3), lump = Grain(22 * U, 2);
            PaintField pits = Blur(noise.Normals(h, w), 1.6 * U);
            double pitStd = Std(pits, out _);
            pits = pits.Map(p => Math.Max(p / pitStd - 1.9, 0));
            PaintField raised = Blur(New(i => lift[plate[i]]), 2 * U);
            PaintField hgt = New(i => slab.V[i] * seam.V[i] * (1 + raised.V[i]) + 0.12 * lump.V[i] * slab.V[i] + 0.05 * grain.V[i] + 0.02 * fine.V[i] - 0.14 * pits.V[i] * slab.V[i] - 0.22 * frac.V[i]);
            PaintField low = Blur(hgt, 6 * U);
            PaintField ao = New(i => Math.Clamp(1 - 3.5 * Math.Max(low.V[i] - hgt.V[i], 0) - 0.3 * (1 - seam.V[i]) - 0.5 * frac.V[i], 0.1, 1) * (0.3 + 0.7 * slab.V[i]));
            PaintField worn = Grain(4 * U, 2);
            PaintField wear = New(i =>
            {
                double edge = (Math.Min(d.V[i] / Bevel, e.V[i] / (0.5 * Bevel)) / U - 1) / 0.35;
                return 0.6 * Math.Exp(-edge * edge) * Math.Clamp(0.4 + 0.6 * (0.5 + 0.5 * worn.V[i]), 0, 1);
            });
            double[] rim = { 0.78, 0.52, 0.34 }, gap = { 0.13, 0.03, 0.012 }, tor = { 1.0, 0.62, 0.23 }, grainTint = { 1.0, 0.8, 0.6 }, sheen = { 1.0, 0.62, 0.35 };
            PaintField[] pc = Enumerable.Range(0, 3).Select(c => v.Map(x => Math.Pow(PaintField.Ramp(x, RampAt, RampColour[c]), 0.8))).ToArray();
            PaintField Colour(int c) => New(i =>
            {
                double p = pc[c].V[i] * 0.85 + tor[c] * ((pc[0].V[i] + pc[1].V[i] + pc[2].V[i]) / 3) / tor.Average() * 0.15;
                p = p * (1 + 0.08 * grain.V[i] * grainTint[c]) * ao.V[i];
                p = p * (1 - wear.V[i]) + rim[c] * wear.V[i];
                return p * (1 - m.V[i]) + Math.Pow(gap[c], 0.8) * m.V[i];
            });
            yield return Rgb("alt_c" + k, Colour(0), Colour(1), Colour(2));
            PaintField mottle = Grain(6 * U, 2);
            PaintField sp = New(i => Math.Clamp((0.3 + 0.35 * v.V[i] + 0.1 * mottle.V[i]) * ao.V[i] + 0.35 * wear.V[i] - 0.3 * Math.Min(pits.V[i], 1), 0.02, 1) * (1 - m.V[i]) + 0.02 * m.V[i]);
            yield return Rgb("alt_s" + k, sp.Map(x => x * sheen[0]), sp.Map(x => x * sheen[1]), sp.Map(x => x * sheen[2]));
            var nx = new PaintField(h, w); var ny = new PaintField(h, w); var nz = new PaintField(h, w);
            Parallel.For(0, h * w, i =>
            {
                int y = i / w, x = i % w;
                double a = -(hgt.V[y * w + (x + 1) % w] - hgt.V[y * w + (x + w - 1) % w]) / 2 * Bump * U, b = (hgt.V[(y + 1) % h * w + x] - hgt.V[(y + h - 1) % h * w + x]) / 2 * Bump * U, l = Math.Sqrt(a * a + b * b + 1);
                nx.V[i] = a / l * 0.5 + 0.5; ny.V[i] = b / l * 0.5 + 0.5; nz.V[i] = 1 / l * 0.5 + 0.5;
            });
            yield return Rgb("alt_n" + k, nx, ny, nz);
        }
    }
}
