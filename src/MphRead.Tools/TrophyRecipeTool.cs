using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text;
using MphRecomp.Import.Brawl;
using MphRecomp.Import.BrawlBody;

namespace MphRead
{
    // -trophyrecipe <accepted body folder> --out <folder> [--brres <trophy.brres>] [--ds <DS model,...>] [--obj <folder>]
    // Makes recipes/bodies/<Name>.trophy (Core Import/BrawlBody/TrophyRecipe.cs) from an accepted HD hunter body (body.bin +
    // body.cfg, KandenProof -hdbody) and the trophy it was made from, then builds the body back from the two and compares it
    // with the accepted one. Also says what the recipe is worth without the trophy (--obj writes both as .obj to look at).
    internal static class TrophyRecipeTool
    {
        sealed class Body
        {
            public bool Alt;   // MPHGUN2
            public List<(string Name, int Parent, Vector3 Position)> Bones = new();
            public List<float[]> Matrices = new();
            public List<(int[] Palette, float[] Verts)> Groups = new();
        }

        const int Stride = 19;

        static Body ReadBody(byte[] data)
        {
            using var r = new BinaryReader(new MemoryStream(data));
            string magic = Encoding.ASCII.GetString(r.ReadBytes(8));
            if (magic != "MPHGUN1\0" && magic != "MPHGUN2\0") throw new InvalidDataException("not a body.bin");
            var b = new Body { Alt = magic == "MPHGUN2\0" };
            int bones = r.ReadInt32();
            for (int i = 0; i < bones; i++)
            {
                int parent = r.ReadInt32();
                Vector3 p = default;
                if (b.Alt) b.Matrices.Add(Enumerable.Range(0, 16).Select(_ => r.ReadSingle()).ToArray());
                else p = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                b.Bones.Add((Encoding.Latin1.GetString(r.ReadBytes(r.ReadByte())), parent, p));
            }
            int groups = r.ReadInt32();
            for (int g = 0; g < groups; g++)
            {
                var pal = new int[r.ReadInt32()];
                for (int i = 0; i < pal.Length; i++) pal[i] = r.ReadInt32();
                var v = new float[r.ReadInt32() * Stride];
                for (int i = 0; i < v.Length; i++) v[i] = r.ReadSingle();
                b.Groups.Add((pal, v));
            }
            return b;
        }

        static Vector4 Colour(float[] v, int o)
        {
            float b = MathF.Floor(v[o + 10]), a = (v[o + 10] - b) / 0.999f;
            return new Vector4(v[o + 8], v[o + 9], b / 255f, a);
        }

        // the least-squares turn, scale and move taking a to b (Horn's quaternion; Jacobi on the 4x4)
        static (Quaternion Turn, float Scale, Vector3 Move) Fit(List<Vector3> a, List<Vector3> b)
        {
            Vector3 ca = a.Aggregate(Vector3.Zero, (s, p) => s + p) / a.Count, cb = b.Aggregate(Vector3.Zero, (s, p) => s + p) / b.Count;
            var m = new double[3, 3];
            double sa = 0, sb = 0;
            for (int i = 0; i < a.Count; i++)
            {
                Vector3 p = a[i] - ca, q = b[i] - cb;
                sa += p.LengthSquared(); sb += q.LengthSquared();
                for (int x = 0; x < 3; x++) for (int y = 0; y < 3; y++) m[x, y] += (double)p[x] * q[y];
            }
            double[,] n =
            {
                { m[0, 0] + m[1, 1] + m[2, 2], m[1, 2] - m[2, 1], m[2, 0] - m[0, 2], m[0, 1] - m[1, 0] },
                { m[1, 2] - m[2, 1], m[0, 0] - m[1, 1] - m[2, 2], m[0, 1] + m[1, 0], m[2, 0] + m[0, 2] },
                { m[2, 0] - m[0, 2], m[0, 1] + m[1, 0], m[1, 1] - m[0, 0] - m[2, 2], m[1, 2] + m[2, 1] },
                { m[0, 1] - m[1, 0], m[2, 0] + m[0, 2], m[1, 2] + m[2, 1], m[2, 2] - m[0, 0] - m[1, 1] },
            };
            var e = new double[4, 4];
            for (int i = 0; i < 4; i++) e[i, i] = 1;
            for (int sweep = 0; sweep < 60; sweep++)
            {
                for (int p = 0; p < 3; p++)
                {
                    for (int q = p + 1; q < 4; q++)
                    {
                        if (Math.Abs(n[p, q]) < 1e-300) continue;
                        double th = (n[q, q] - n[p, p]) / (2 * n[p, q]), t = (th >= 0 ? 1 : -1) / (Math.Abs(th) + Math.Sqrt(th * th + 1));
                        double c = 1 / Math.Sqrt(t * t + 1), s = t * c;
                        for (int k = 0; k < 4; k++) { double x = n[k, p], y = n[k, q]; n[k, p] = c * x - s * y; n[k, q] = s * x + c * y; }
                        for (int k = 0; k < 4; k++) { double x = n[p, k], y = n[q, k]; n[p, k] = c * x - s * y; n[q, k] = s * x + c * y; }
                        for (int k = 0; k < 4; k++) { double x = e[k, p], y = e[k, q]; e[k, p] = c * x - s * y; e[k, q] = s * x + c * y; }
                    }
                }
            }
            int best = Enumerable.Range(0, 4).MaxBy(i => n[i, i]);
            var turn = Quaternion.Normalize(new Quaternion((float)e[1, best], (float)e[2, best], (float)e[3, best], (float)e[0, best]));
            float scale = (float)Math.Sqrt(sb / Math.Max(sa, 1e-30));
            return (turn, scale, cb - Vector3.Transform(ca * scale, turn));
        }

        public static void Run(string[] args)
        {
            var ci = CultureInfo.InvariantCulture;
            string? Arg(string k) { int i = Array.IndexOf(args, k); return i > 0 && i + 1 < args.Length ? args[i + 1] : null; }
            string dir = Path.GetFullPath(args[1]), name = Path.GetFileName(dir.TrimEnd('/', '\\'));
            byte[] accepted = File.ReadAllBytes(Path.Combine(dir, "body.bin"));
            Body body = ReadBody(accepted);
            string[] cfg = File.ReadAllLines(Path.Combine(dir, "body.cfg"));
            string[] material = cfg.Where(l => l.StartsWith("material ", StringComparison.Ordinal)).Select(l => l.Split(' ', 3)[2]).ToArray();
            if (body.Alt)
            {
                using var gx = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "body.gx.json")));
                material = gx.RootElement.GetProperty("materials").EnumerateArray().Select(m => m.GetProperty("name").GetString()!).ToArray();
            }
            TrophyMesh tro = TrophyMesh.Read(BrawlResFile.Read(File.ReadAllBytes(Arg("--brres") ?? Path.Combine(dir, "body.brres"))));
            string[] ds = Arg("--ds")?.Split(',') ?? Array.Empty<string>();
            if (ds.Length > 0 && !ToolPaths.UseDesktopExtraction()) { Environment.ExitCode = 1; return; }
            foreach (string model in ds) tro.AddDs(model);
            Console.WriteLine($"{name}: accepted body {body.Bones.Count} bones, {body.Groups.Count} groups, {body.Groups.Sum(g => g.Verts.Length) / Stride / 3} triangles; trophy {tro.Triangles} triangles, {tro.Positions.Count} vertices, materials {string.Join(", ", tro.Materials)}");

            // the body's own vertices (one per place + bones + weights)
            var index = new Dictionary<(Vector3, int, int, int, int, Vector4), int>();
            var P = new List<Vector3>(); var B = new List<int>(); var W = new List<int>();
            var vert = body.Groups.Select(g => new int[g.Verts.Length / Stride]).ToArray();
            for (int g = 0; g < body.Groups.Count; g++)
            {
                (int[] pal, float[] v) = body.Groups[g];
                for (int i = 0; i < vert[g].Length; i++)
                {
                    int o = i * Stride;
                    var p = new Vector3(v[o], v[o + 1], v[o + 2]); var w = new Vector4(v[o + 15], v[o + 16], v[o + 17], v[o + 18]);
                    var b = new int[4];
                    for (int k = 0; k < 4; k++) b[k] = w[k] > 0 ? pal[(int)v[o + 11 + k]] : 0;
                    var key = (p, b[0], b[1], b[2], b[3], w);
                    if (!index.TryGetValue(key, out int id))
                    {
                        index[key] = id = P.Count;
                        P.Add(p); B.AddRange(b);
                        for (int k = 0; k < 4; k++) W.Add(w[k] > 0 ? Math.Max(1, (int)MathF.Round(w[k] / TrophyRecipe.WeightUnit)) : 0);
                    }
                    vert[g][i] = id;
                }
            }
            int[] ba = B.ToArray(), wa = W.ToArray();
            int[] strong = Enumerable.Range(0, P.Count).Select(v => TrophyRecipe.Strongest(ba.AsSpan(v * 4, 4), wa.AsSpan(v * 4, 4))).ToArray();

            // which trophy triangle (and turn) each body triangle is: the same uv and colour at every corner. One candidate
            // first; a bone's move from those then settles the rest by place
            Vector2 Uv(float[] v, int i) => new(v[i * Stride + 6], v[i * Stride + 7]);
            var cells = new Dictionary<(int, int, int), List<int>>();
            (int, int) Cell(Vector2 u) => ((int)MathF.Floor(u.X * 512), (int)MathF.Floor(u.Y * 512));
            for (int t = 0; t < tro.Triangles; t++)
            {
                Vector2 u = (tro.CornerUv[t * 3] + tro.CornerUv[t * 3 + 1] + tro.CornerUv[t * 3 + 2]) / 3;
                (int x, int y) = Cell(u);
                (cells.TryGetValue((tro.CornerMaterial[t * 3], x, y), out List<int>? l) ? l : cells[(tro.CornerMaterial[t * 3], x, y)] = new List<int>()).Add(t);
            }
            var match = vert.Select(v => Enumerable.Repeat(-1, v.Length / 3).ToArray()).ToArray();
            int[] matOf = material.Select(m => tro.Materials.IndexOf(m)).ToArray();
            // a match = trophy triangle * 6 + the turn (0-2), + 3 when wound the other way (the .dae the bodies came from is)
            static int Corner(int m, int k) => m / 6 * 3 + (m % 6 < 3 ? m % 3 + k : m % 3 + 3 - k) % 3;
            // a part the trophy gives no uv (Kanden's, Sylux's untextured ones): any of its triangles may be the one
            bool[] bare = Enumerable.Range(0, tro.Materials.Count).Select(m => Enumerable.Range(0, tro.CornerUv.Count).Where(c => tro.CornerMaterial[c] == m).Select(c => tro.CornerUv[c]).Distinct().Count() == 1).ToArray();
            int[][] trisOf = Enumerable.Range(0, tro.Materials.Count).Select(m => Enumerable.Range(0, tro.Triangles).Where(t => tro.CornerMaterial[t * 3] == m).ToArray()).ToArray();
            List<int> Candidates(int g, int t)
            {
                var r = new List<int>();
                if (matOf[g] < 0)
                {
                    // not a trophy material of that name: any triangle of the same uv, else a DS one by its shape
                    for (int m = 0; m < tro.Materials.Count; m++) if (!bare[m]) r.AddRange(ByUv(m, g, t));
                    if (r.Count == 0) for (int m = 0; m < tro.Materials.Count; m++) if (tro.Materials[m].StartsWith("ds:", StringComparison.Ordinal)) foreach (int s in trisOf[m]) for (int k = 0; k < 6; k++) r.Add(s * 6 + k);
                    return r;
                }
                if (bare[matOf[g]]) { foreach (int s in trisOf[matOf[g]]) for (int k = 0; k < 6; k++) r.Add(s * 6 + k); return r; }
                return ByUv(matOf[g], g, t);
            }
            List<int> ByUv(int mat, int g, int t)
            {
                var r = new List<int>();
                float[] v = body.Groups[g].Verts;
                Vector2 a = Uv(v, t * 3), b = Uv(v, t * 3 + 1), c = Uv(v, t * 3 + 2);
                (int x, int y) = Cell((a + b + c) / 3);
                static bool Near(Vector2 p, Vector2 q) => MathF.Abs(p.X - q.X) < 3e-5f && MathF.Abs(p.Y - q.Y) < 3e-5f;
                for (int dx = -1; dx <= 1; dx++)
                    for (int dy = -1; dy <= 1; dy++)
                        if (cells.TryGetValue((mat, x + dx, y + dy), out List<int>? l))
                            foreach (int s in l)
                                for (int k = 0; k < 6; k++)
                                    if (Near(a, tro.CornerUv[Corner(s * 6 + k, 0)]) && Near(b, tro.CornerUv[Corner(s * 6 + k, 1)]) && Near(c, tro.CornerUv[Corner(s * 6 + k, 2)])) r.Add(s * 6 + k);
                return r;
            }
            // the moves of each bone's parts: found one after another, each the rigid move most of what is left agrees on (from a
            // few neighbouring picks at a time; chance picks agree with nothing)
            float tall = P.Max(p => p.Y) - P.Min(p => p.Y);
            var moves = new List<TrophyRecipe.Move>[body.Bones.Count];
            void Fits(float near)
            {
                var pairs = Enumerable.Range(0, body.Bones.Count).Select(_ => new List<(Vector3 A, Vector3 B)>()).ToArray();
                for (int g = 0; g < match.Length; g++)
                    for (int t = 0; t < match[g].Length; t++)
                        if (match[g][t] >= 0)
                            for (int k = 0; k < 3; k++)
                            {
                                int v = vert[g][t * 3 + k];
                                pairs[strong[v]].Add((tro.Positions[tro.CornerPosition[Corner(match[g][t], k)]], P[v]));
                            }
                static TrophyRecipe.Move Of(IEnumerable<(Vector3 A, Vector3 B)> p) { var l = p.ToList(); var (turn, scale, by) = Fit(l.Select(q => q.A).ToList(), l.Select(q => q.B).ToList()); return new(turn, scale, by); }
                TrophyRecipe.Move all = pairs.Any(p => p.Count > 0) ? Of(pairs.SelectMany(p => p)) : new(Quaternion.Identity, 1, default);
                System.Threading.Tasks.Parallel.For(0, moves.Length, b =>
                {
                    var found = new List<TrophyRecipe.Move>(); moves[b] = found;
                    List<(Vector3 A, Vector3 B)> left = pairs[b].Distinct().ToList();
                    var rng = new Random(b + 1);
                    float lim = tall * near;
                    while (left.Count >= 6 && found.Count < 24)
                    {
                        TrophyRecipe.Move best = default; int most = 0;
                        List<(Vector3 A, Vector3 B)> some = left.Count > 3000 ? left.OrderBy(_ => rng.Next()).Take(3000).ToList() : left;
                        for (int k = 0; k < 40; k++)
                        {
                            Vector3 at = some[rng.Next(some.Count)].B;
                            var fit = Of(some.OrderBy(p => (p.B - at).LengthSquared()).Take(k % 2 == 0 ? 12 : 60));
                            if (!float.IsFinite(fit.Scale) || !float.IsFinite(fit.By.X)) continue;
                            int n = some.Count(p => (fit.Place(p.A) - p.B).Length() <= lim);
                            if (n > most) { most = n; best = fit; }
                        }
                        if (most < 6) break;
                        for (int k = 0; k < 4; k++)
                        {
                            var keep = left.Where(p => (best.Place(p.A) - p.B).Length() <= lim).ToList();
                            if (keep.Count < 6) break;
                            best = Of(keep);
                        }
                        int was = left.Count;
                        left.RemoveAll(p => (best.Place(p.A) - p.B).Length() <= lim * 1.5f);
                        if (left.Count == was) break;
                        found.Add(best);
                    }
                });
                bool[] own = moves.Select(m => m.Count > 0).ToArray();
                for (int b = 0; b < moves.Length; b++)
                {
                    if (own[b]) continue;
                    int p = b;
                    while (p >= 0 && !own[p]) p = body.Bones[p].Parent;
                    moves[b] = p >= 0 ? moves[p].ToList() : new() { all };
                }
                // an alt form's DS parts stand where the DS has them
                if (body.Alt && ds.Length > 0) foreach (var m in moves) m.Add(new(Quaternion.Identity, 1, default));
            }
            // the move of vertex v that brings trophy point p nearest to it
            (int Move, float Off) Best(int v, Vector3 p)
            {
                int best = 0; float d = Single.MaxValue; List<TrophyRecipe.Move> m = moves[strong[v]];
                for (int i = 0; i < m.Count; i++) { float q = (m[i].Place(p) - P[v]).LengthSquared(); if (q < d) { d = q; best = i; } }
                return (best, MathF.Sqrt(d));
            }
            // among triangles that share a uv (untextured parts: every uv the same) the shape tells: three sides in the trophy's
            // proportions, 1 % either way
            Vector3 Sides(Vector3 a, Vector3 b, Vector3 c) => new((b - a).Length(), (c - b).Length(), (a - c).Length());
            Vector3 TroSides(int m) => Sides(tro.Positions[tro.CornerPosition[Corner(m, 0)]], tro.Positions[tro.CornerPosition[Corner(m, 1)]], tro.Positions[tro.CornerPosition[Corner(m, 2)]]);
            Vector3 OwnSides(int g, int t) => Sides(P[vert[g][t * 3]], P[vert[g][t * 3 + 1]], P[vert[g][t * 3 + 2]]);
            static float Sum(Vector3 v) => v.X + v.Y + v.Z;
            var found = new List<(int G, int T, List<int> C, int Pick, float Size)>();
            for (int g = 0; g < match.Length; g++)
            {
                var part = new (List<int> C, int Pick, float Size)[match[g].Length]; int gi = g;
                System.Threading.Tasks.Parallel.For(0, part.Length, t =>
                {
                    List<int> c = Candidates(gi, t);
                    Vector3 own = OwnSides(gi, t);
                    // (wound the .dae's way; the best shape counts when the next best is clearly worse)
                    int pick = c.Count == 1 ? c[0] : -1;
                    if (c.Count > 1 && Sum(own) > 0)
                    {
                        float best = 1, next = 1;
                        foreach (int m in c)
                        {
                            if (m % 6 < 3) continue;
                            Vector3 q = TroSides(m); float y = Sum(q);
                            if (y <= 0) continue;
                            float d = (own / Sum(own) - q / y).Length();
                            if (d < best) { next = best; best = d; pick = m; } else if (d < next) next = d;
                        }
                        if (best > 0.004f || next < best * 4 + 0.0005f) pick = -1;
                    }
                    // (too many to try each by place: only those of about its shape)
                    if (c.Count > 60) c = c.Where(m => { Vector3 q = TroSides(m); float x = Sum(own), y = Sum(q); return x > 0 && y > 0 && (own / x - q / y).Length() < 0.08f; }).ToList();
                    part[t] = (c, pick, pick >= 0 ? Sum(own) / Sum(TroSides(pick)) : 0);
                });
                for (int t = 0; t < part.Length; t++) if (part[t].C.Count > 0) found.Add((g, t, part[t].C, part[t].Pick, part[t].Size));
            }
            float[] sizes = found.Where(f => f.Pick >= 0).Select(f => f.Size).OrderBy(x => x).ToArray();
            if (sizes.Length == 0 && !body.Alt) throw new InvalidDataException("no triangle found by its uv and shape alone");
            // a biped's size over the trophy's (the one most picks agree on): a pick of another size is chance. (An alt form's
            // parts and a DS part have sizes of their own: Fits sorts those)
            float size = sizes.Length == 0 ? 1 : sizes.MaxBy(x => sizes.Count(y => MathF.Abs(y / x - 1) < 0.01f));
            foreach (var f in found) if (f.Pick >= 0 && (body.Alt || matOf[f.G] < 0 || MathF.Abs(f.Size / size - 1) < 0.02f)) match[f.G][f.T] = f.Pick;
            int unique = match.Sum(m => m.Count(x => x >= 0));
            var open = found.Select(f => (f.G, f.T, f.C)).ToList();
            float Miss(int g, int t, int m)
            {
                float worst = 0;
                for (int k = 0; k < 3; k++) { int v = vert[g][t * 3 + k]; worst = Math.Max(worst, Best(v, tro.Positions[tro.CornerPosition[Corner(m, k)]]).Off); }
                return worst;
            }
            Fits(0.01f);
            for (int pass = 0; pass < 12; pass++)
            {
                int[][] was = match.Select(m => (int[])m.Clone()).ToArray();
                System.Threading.Tasks.Parallel.ForEach(open, f =>
                {
                    if (f.C.Count == 0) return;
                    int b = f.C.MinBy(m => Miss(f.G, f.T, m)); match[f.G][f.T] = Miss(f.G, f.T, b) < tall * 0.1f ? b : -1;
                });
                int changed = match.Select((m, g) => m.Where((x, t) => x != was[g][t]).Count()).Sum();
                Fits(pass < 2 ? 0.01f : 0.005f);
                Console.WriteLine($"  pass {pass + 1}: {changed} triangles changed their match");
                if (changed == 0) break;
            }
            // what no uv found (the author moved its uv): a trophy triangle that one of the bones' moves lands right on it
            int placed = 0;
            {
                float cell = tall * 0.004f, lim = tall * 0.002f;
                static (int, int, int) At(Vector3 p, float c) => ((int)MathF.Floor(p.X / c), (int)MathF.Floor(p.Y / c), (int)MathF.Floor(p.Z / c));
                var byBone = Enumerable.Range(0, moves.Length).Select(b => new Lazy<Dictionary<(int, int, int), List<int>>>(() =>
                {
                    var d = new Dictionary<(int, int, int), List<int>>();
                    foreach (TrophyRecipe.Move m in moves[b])
                        for (int t = 0; t < tro.Triangles; t++)
                        {
                            Vector3 c = (tro.Positions[tro.CornerPosition[t * 3]] + tro.Positions[tro.CornerPosition[t * 3 + 1]] + tro.Positions[tro.CornerPosition[t * 3 + 2]]) / 3;
                            (d.TryGetValue(At(m.Place(c), cell), out List<int>? l) ? l : d[At(m.Place(c), cell)] = new List<int>()).Add(t);
                        }
                    return d;
                })).ToArray();
                for (int g = 0; g < match.Length; g++)
                {
                    int gi = g;
                    System.Threading.Tasks.Parallel.For(0, match[g].Length, t =>
                    {
                        if (match[gi][t] >= 0 && Miss(gi, t, match[gi][t]) < tall * 0.02f) return;
                        (int x, int y, int z) = At((P[vert[gi][t * 3]] + P[vert[gi][t * 3 + 1]] + P[vert[gi][t * 3 + 2]]) / 3, cell);
                        int best = -1; float d = lim;
                        for (int i = 0; i < 27; i++)
                            if (byBone[strong[vert[gi][t * 3]]].Value.TryGetValue((x + i % 3 - 1, y + i / 3 % 3 - 1, z + i / 9 - 1), out List<int>? l))
                                foreach (int s in l) for (int k = 0; k < 6; k++) { float q = Miss(gi, t, s * 6 + k); if (q < d) { d = q; best = s * 6 + k; } }
                        if (best >= 0) { match[gi][t] = best; System.Threading.Interlocked.Increment(ref placed); }
                    });
                }
            }
            // a uv twin on another part isn't this triangle: far off = the author's
            for (int g = 0; g < match.Length; g++) for (int t = 0; t < match[g].Length; t++) if (match[g][t] >= 0 && Miss(g, t, match[g][t]) > tall * 0.15f) match[g][t] = -1;
            Fits(0.005f);

            // still nothing for a triangle that has a trophy triangle's three sides: a piece the author set down with a move of its
            // own (Noxus's small parts, some of them mirrored). The move those three corners give is the piece's when the body's
            // points around it land on the trophy's too; then every triangle that lands on one of the trophy's is that one.
            int pieces = 0, refound = 0;
            {
                float lim = tall * 0.0006f, grid = 0;
                var spot = new Dictionary<Vector3, int>();
                int[] same = tro.Positions.Select((q, i) => spot.TryGetValue(q, out int id) ? id : spot[q] = i).ToArray();
                float typical = sizes.Length > 0 ? size : 1;
                grid = lim / typical * 4;
                (int, int, int) CellOf(Vector3 q) => ((int)MathF.Floor(q.X / grid), (int)MathF.Floor(q.Y / grid), (int)MathF.Floor(q.Z / grid));
                var pointsIn = spot.Values.GroupBy(i => CellOf(tro.Positions[i])).ToDictionary(g => g.Key, g => g.ToArray());
                static (int, int, int) Key(int x, int y, int z) { int lo = Math.Min(x, Math.Min(y, z)), hi = Math.Max(x, Math.Max(y, z)); return (lo, x + y + z - lo - hi, hi); }
                var byCorners = Enumerable.Range(0, tro.Triangles).GroupBy(t => Key(same[tro.CornerPosition[t * 3]], same[tro.CornerPosition[t * 3 + 1]], same[tro.CornerPosition[t * 3 + 2]])).ToDictionary(g => g.Key, g => g.ToArray());
                // the trophy points under a move of the body point p (within lim), -1 = none
                int Under(TrophyRecipe.Move m, Vector3 p)
                {
                    Vector3 q = Vector3.Transform(p - m.By, Quaternion.Conjugate(m.Turn)) / m.Scale;
                    float r = lim / MathF.Abs(m.Scale), d = r * r; int best = -1;
                    (int x, int y, int z) = CellOf(q);
                    for (int i = 0; i < 27; i++) if (pointsIn.TryGetValue((x + i % 3 - 1, y + i / 3 % 3 - 1, z + i / 9 - 1), out int[]? l)) foreach (int k in l) { float e = (tro.Positions[k] - q).LengthSquared(); if (e < d) { d = e; best = k; } }
                    return best;
                }
                (Vector3 Side, int M)[] shapes = Enumerable.Range(0, tro.Triangles * 6).Select(m => (TroSides(m), m)).Where(x => x.Item1.X > 1e-6f && x.Item1.Y > 1e-6f && x.Item1.Z > 1e-6f).OrderBy(x => x.Item1.X).ToArray();
                float[] firstSide = shapes.Select(x => x.Side.X).ToArray();
                var tried = new HashSet<(int, int)>();
                int need = 8;   // then 3: a lone triangle shaped like one of the trophy's is written as that one too, never as a shape of its own
                for (int round = 0; round < 400; round++)
                {
                    var rest = Enumerable.Range(0, match.Length).SelectMany(g => Enumerable.Range(0, match[g].Length).Where(t => match[g][t] < 0).Select(t => (G: g, T: t))).ToArray();
                    int[] points = rest.SelectMany(r => new[] { vert[r.G][r.T * 3], vert[r.G][r.T * 3 + 1], vert[r.G][r.T * 3 + 2] }).Distinct().ToArray();
                    var seeds = rest.Where(r => !tried.Contains(r)).Take(256).ToArray();
                    if (seeds.Length == 0) { if (need == 3) break; need = 3; tried.Clear(); continue; }
                    var got = new (int Hits, TrophyRecipe.Move Move)[seeds.Length];
                    System.Threading.Tasks.Parallel.For(0, seeds.Length, n =>
                    {
                        (int g, int t) = seeds[n];
                        Vector3 q = OwnSides(g, t);
                        if (MathF.Min(q.X, MathF.Min(q.Y, q.Z)) < tall * 5e-4f) return;
                        var at = new List<Vector3> { P[vert[g][t * 3]], P[vert[g][t * 3 + 1]], P[vert[g][t * 3 + 2]] };
                        Vector3 mid = (at[0] + at[1] + at[2]) / 3;
                        Vector3[] around = points.Select(v => P[v]).OrderBy(p => (p - mid).LengthSquared()).Take(24).ToArray();
                        foreach (float scale in moves[strong[vert[g][t * 3]]].Select(m => MathF.Abs(m.Scale)).Append(typical).Distinct().Take(12))
                        {
                            int i = Array.BinarySearch(firstSide, q.X / scale * 0.995f); if (i < 0) i = ~i;
                            for (; i < shapes.Length && shapes[i].Side.X * scale < q.X * 1.005f; i++)
                            {
                                Vector3 y = shapes[i].Side * scale;
                                if (MathF.Abs(y.Y / q.Y - 1) > 0.005f || MathF.Abs(y.Z / q.Z - 1) > 0.005f) continue;
                                for (int mirror = 1; mirror >= -1; mirror -= 2)
                                {
                                    var from = Enumerable.Range(0, 3).Select(k => tro.Positions[tro.CornerPosition[Corner(shapes[i].M, k)]] * mirror).ToList();
                                    var f = Fit(from, at);
                                    var way = new TrophyRecipe.Move(f.Turn, f.Scale * mirror, f.Move);
                                    if (!float.IsFinite(f.Scale) || f.Scale <= 0 || !float.IsFinite(f.Move.X)) continue;
                                    int hits = around.Count(p => Under(way, p) >= 0);
                                    if (hits > got[n].Hits) got[n] = (hits, way);
                                }
                            }
                        }
                    });
                    foreach (var r in seeds) tried.Add(r);
                    foreach (var (hits, first) in got.OrderByDescending(x => x.Hits))
                    {
                        if (hits < need) break;
                        // the move over all the points it brings home, then the triangles between them
                        TrophyRecipe.Move way = first;
                        for (int again = 0; again < 3; again++)
                        {
                            var pair = points.Select(v => (V: v, U: Under(way, P[v]))).Where(x => x.U >= 0).ToList();
                            if (pair.Count < 6) break;
                            int sign = MathF.Sign(way.Scale);
                            var f = Fit(pair.Select(x => tro.Positions[x.U] * sign).ToList(), pair.Select(x => P[x.V]).ToList());
                            way = new TrophyRecipe.Move(f.Turn, f.Scale * sign, f.Move);
                        }
                        var bones = new HashSet<int>(); int mine = 0;
                        foreach (var (g, t) in rest)
                        {
                            if (match[g][t] >= 0) continue;
                            int a = Under(way, P[vert[g][t * 3]]), b = a < 0 ? -1 : Under(way, P[vert[g][t * 3 + 1]]), c = b < 0 ? -1 : Under(way, P[vert[g][t * 3 + 2]]);
                            if (c < 0 || a == b || b == c || a == c || !byCorners.TryGetValue(Key(a, b, c), out int[]? those)) continue;
                            int pick = -1;
                            foreach (int s in those.OrderBy(s => matOf[g] >= 0 && tro.CornerMaterial[s * 3] == matOf[g] ? 0 : 1))
                                for (int k = 0; k < 6 && pick < 0; k++) if (same[tro.CornerPosition[Corner(s * 6 + k, 0)]] == a && same[tro.CornerPosition[Corner(s * 6 + k, 1)]] == b && same[tro.CornerPosition[Corner(s * 6 + k, 2)]] == c) pick = s * 6 + k;
                            if (pick < 0) continue;
                            match[g][t] = pick; mine++;
                            for (int k = 0; k < 3; k++) bones.Add(strong[vert[g][t * 3 + k]]);
                        }
                        if (mine == 0) continue;
                        pieces++; refound += mine;
                        foreach (int b in bones) moves[b].Add(way);
                    }
                }
                Console.WriteLine($"pieces with a move of their own: {pieces}, {refound} triangles");
            }

            // a vertex's trophy vertex: its own, or for the author's the nearest one that has a place in the body
            var anchor = Enumerable.Repeat(-1, P.Count).ToArray();
            for (int g = 0; g < match.Length; g++) for (int t = 0; t < match[g].Length; t++) if (match[g][t] >= 0) for (int k = 0; k < 3; k++) anchor[vert[g][t * 3 + k]] = tro.CornerPosition[Corner(match[g][t], k)];
            int own = anchor.Count(a => a >= 0);
            int[] known = Enumerable.Range(0, P.Count).Where(v => anchor[v] >= 0).ToArray();
            var near = Enumerable.Repeat(-1, P.Count).ToArray();
            if (known.Length == 0) throw new InvalidDataException("nothing of the trophy found in this body");
            System.Threading.Tasks.Parallel.For(0, P.Count, v =>
            {
                if (anchor[v] >= 0) return;
                int best = known[0]; float d = Single.MaxValue;
                foreach (int k in known) { float q = (P[k] - P[v]).LengthSquared() + (strong[k] == strong[v] ? 0 : tall * tall * 1e-4f); if (q < d) { d = q; best = k; } }
                near[v] = best;
            });
            // the moves in one list; an author's vertex goes with its neighbour's
            var firstMove = new int[moves.Length]; for (int b = 1; b < moves.Length; b++) firstMove[b] = firstMove[b - 1] + moves[b - 1].Count;
            TrophyRecipe.Move[] move = moves.SelectMany(m => m).ToArray();
            var vmove = new int[P.Count];
            foreach (int v in known) vmove[v] = firstMove[strong[v]] + Best(v, tro.Positions[anchor[v]]).Move;
            for (int v = 0; v < anchor.Length; v++) if (near[v] >= 0) { anchor[v] = anchor[near[v]]; vmove[v] = vmove[near[v]]; }
            var off = new Vector3[P.Count];
            for (int v = 0; v < off.Length; v++) off[v] = P[v] - move[vmove[v]].Place(tro.Positions[anchor[v]]);

            float[]? Shift(string name, int i)
            {
                if (!body.Alt) return null;
                float[] d = body.Matrices[i].Zip(tro.Nodes[name]).Select(x => x.First - x.Second).ToArray();
                if (d.All(x => MathF.Abs(x) < 1e-5f)) return null;
                Console.WriteLine($"  {name}: a joint of the author's own, matrix moved by {String.Join(' ', d.Select(x => x.ToString("0.###", CultureInfo.InvariantCulture)))}");
                return d;
            }
            var rec = new TrophyRecipe
            {
                TrophyPositions = tro.Positions.Count, TrophyCorners = tro.CornerPosition.Count, PositionUnit = tall / 65536,
                Cfg = string.Join('\n', cfg) + "\n", Alt = body.Alt, Moves = move, Anchor = anchor, VertexMove = vmove, VertexBone = ba, Weight = wa,
                Bones = body.Bones.Select((b, i) => new TrophyRecipe.Bone(b.Name, b.Parent, b.Position, Shift(b.Name, i))).ToArray(),
            };
            rec.Offset = off.SelectMany(o => new[] { o.X, o.Y, o.Z }).Select(f => (int)MathF.Round(f / rec.PositionUnit)).ToArray();
            rec.Groups = body.Groups.Select((g, gi) => new TrophyRecipe.Group { Material = material[gi], Palette = g.Palette, Vertex = vert[gi], Corner = new int[vert[gi].Length],
                Normal = new int[vert[gi].Length * 3], Uv = new int[vert[gi].Length * 2], Colour = new int[vert[gi].Length * 4] }).ToArray();
            int[][] byMat = Enumerable.Range(0, tro.Materials.Count).Select(m => Enumerable.Range(0, tro.CornerPosition.Count).Where(c => tro.CornerMaterial[c] == m).ToArray()).ToArray();
            for (int g = 0; g < rec.Groups.Length; g++)
            {
                TrophyRecipe.Group G = rec.Groups[g]; float[] v = body.Groups[g].Verts; int gi = g;
                System.Threading.Tasks.Parallel.For(0, G.Vertex.Length, i =>
                {
                    int o = i * Stride; Quaternion turn = move[vmove[G.Vertex[i]]].Turn; int side = MathF.Sign(move[vmove[G.Vertex[i]]].Scale);
                    var n = new Vector3(v[o + 3], v[o + 4], v[o + 5]); Vector2 u = Uv(v, i); Vector4 col = Colour(v, o);
                    int m = match[gi][i / 3], c;
                    if (m >= 0) c = Corner(m, i % 3);
                    else
                    {
                        // the author's corner: the trophy corner of this material nearest in uv, then facing the same way
                        Vector3 back = Vector3.Transform(n, Quaternion.Conjugate(turn)) * side;
                        int[] from = matOf[gi] >= 0 ? byMat[matOf[gi]] : Enumerable.Range(0, tro.CornerPosition.Count).ToArray();
                        c = from[0]; float d = Single.MaxValue;
                        foreach (int k in from) { float q = (tro.CornerUv[k] - u).LengthSquared() + 1e-5f * (tro.CornerNormal[k] - back).LengthSquared(); if (q < d) { d = q; c = k; } }
                    }
                    G.Corner[i] = c;
                    Vector3 dn = (n - Vector3.Transform(tro.CornerNormal[c], turn) * side) / TrophyRecipe.NormalUnit; Vector2 du = (u - tro.CornerUv[c]) / TrophyRecipe.UvUnit; Vector4 dc = (col - tro.CornerColour[c]) / TrophyRecipe.ColourUnit;
                    for (int k = 0; k < 3; k++) G.Normal[i * 3 + k] = (int)MathF.Round(dn[k]);
                    for (int k = 0; k < 2; k++) G.Uv[i * 2 + k] = m >= 0 && MathF.Abs(du[k]) < 3 ? 0 : (int)MathF.Round(du[k]);
                    for (int k = 0; k < 4; k++) G.Colour[i * 4 + k] = (int)MathF.Round(dc[k]);
                });
            }

            string outDir = Path.GetFullPath(Arg("--out") ?? ".");
            Directory.CreateDirectory(outDir);
            string file = Path.Combine(outDir, name + ".trophy");
            using (var f = File.Create(file)) rec.Save(f);
            int tris = match.Sum(m => m.Length), matched = match.Sum(m => m.Count(x => x >= 0));
            Console.WriteLine($"triangles: {matched} are the trophy's own ({unique} by uv and shape alone, {placed} by place; {move.Length} moves), {tris - matched} the author's; vertices: {own} own, {P.Count - own} the author's");
            // the ship rule, on what ships: the body as the recipe alone gives it (every trophy point at zero: only the moves and the
            // offsets left). A triangle there with a trophy triangle's three sides (at one of its bone's sizes, 0.3 % each) would be
            // the trophy's shape in our file; the same at sizes that are wrong on purpose says how many are chance
            {
                static float[] Sorted(Vector3 q) { float[] f = { q.X, q.Y, q.Z }; Array.Sort(f); return f; }
                float[][] shapes = Enumerable.Range(0, tro.Triangles).Select(t => Sorted(TroSides(t * 6))).Where(f => f[0] > 1e-6f).OrderBy(f => f[2]).ToArray();
                float[] longest = shapes.Select(f => f[2]).ToArray();
                Vector3[] bare0 = Enumerable.Range(0, P.Count).Select(v => move[vmove[v]].By + new Vector3(rec.Offset[v * 3], rec.Offset[v * 3 + 1], rec.Offset[v * 3 + 2]) * rec.PositionUnit).ToArray();
                bool Like(int g, int t, float wrong)
                {
                    float[] q = Sorted(Sides(bare0[vert[g][t * 3]], bare0[vert[g][t * 3 + 1]], bare0[vert[g][t * 3 + 2]]));
                    if (q[0] < tall * 1e-3f) return false;   // (smaller: rounding decides the sides)
                    foreach (float scale in moves[strong[vert[g][t * 3]]].Select(m => MathF.Round(MathF.Abs(m.Scale) * wrong, 4)).Distinct())
                    {
                        int k = Array.BinarySearch(longest, q[2] / scale * 0.997f); if (k < 0) k = ~k;
                        for (; k < longest.Length && longest[k] * scale < q[2] * 1.003f; k++)
                            if (MathF.Abs(shapes[k][0] * scale / q[0] - 1) < 0.003f && MathF.Abs(shapes[k][1] * scale / q[1] - 1) < 0.003f) return true;
                    }
                    return false;
                }
                var all = Enumerable.Range(0, match.Length).SelectMany(g => Enumerable.Range(0, match[g].Length).Select(t => (G: g, T: t))).ToArray();
                int Count(float wrong) => all.AsParallel().Count(r => Like(r.G, r.T, wrong));
                Console.WriteLine($"ship rule: of {all.Length} triangles in the recipe without the trophy, {Count(1)} have a trophy triangle's shape and size; by chance (sizes off by 7 %, -7 %, 13 %): {Count(1.07f)}, {Count(0.93f)}, {Count(1.13f)}");
                foreach (var g in all.Where(r => Like(r.G, r.T, 1)).GroupBy(r => r.G)) Console.WriteLine($"  {material[g.Key]}: {g.Count()} ({g.Count(r => match[r.G][r.T] < 0)} of them the author's)");
            }
            float[] ownOff = Enumerable.Range(0, P.Count).Select(v => off[v].Length() / tall * 100).OrderBy(x => x).ToArray();
            Console.WriteLine(string.Create(ci, $"offsets left after the bones' moves: median {ownOff[ownOff.Length / 2]:F2} %, 90 % under {ownOff[ownOff.Length * 9 / 10]:F2} %, most {ownOff[^1]:F1} % of his height"));
            Console.WriteLine($"recipe: {new FileInfo(file).Length:N0} bytes -> {file}");

            // built back from the file and the trophy
            TrophyRecipe back2;
            using (var f = File.OpenRead(file)) back2 = TrophyRecipe.Load(f);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            byte[] built = back2.Build(tro);
            Console.WriteLine($"built in {sw.ElapsedMilliseconds} ms: {built.Length:N0} bytes (accepted {accepted.Length:N0})");
            Environment.ExitCode = Compare(body, ReadBody(built), tall) && built.Length == accepted.Length ? 0 : 1;
            if (Arg("--obj") is string objDir)
            {
                Directory.CreateDirectory(objDir);
                var none = new TrophyMesh();
                foreach (var (k, m) in tro.Nodes) none.Nodes[k] = m;
                none.Positions.AddRange(Enumerable.Repeat(Vector3.Zero, tro.Positions.Count));
                none.CornerPosition.AddRange(tro.CornerPosition);
                none.CornerNormal.AddRange(Enumerable.Repeat(Vector3.UnitY, tro.CornerPosition.Count));
                none.CornerUv.AddRange(Enumerable.Repeat(Vector2.Zero, tro.CornerPosition.Count));
                none.CornerColour.AddRange(Enumerable.Repeat(Vector4.One, tro.CornerPosition.Count));
                File.WriteAllBytes(Path.Combine(objDir, name + ".accepted.bin"), accepted);
                File.WriteAllBytes(Path.Combine(objDir, name + ".built.bin"), built);
                File.WriteAllBytes(Path.Combine(objDir, name + ".notrophy.bin"), back2.Build(none));
            }
        }

        internal static bool SameBody(byte[] accepted, byte[] made)
        {
            Body a = ReadBody(accepted);
            IEnumerable<float> y = a.Groups.SelectMany(g => Enumerable.Range(0, g.Verts.Length / Stride).Select(i => g.Verts[i * Stride + 1]));
            return Compare(a, ReadBody(made), y.Max() - y.Min());
        }

        static bool Compare(Body a, Body b, float tall)
        {
            var ci = CultureInfo.InvariantCulture;
            // (an alt's matrices: numpy's inverse there, .NET's here)
            float mat = a.Matrices.Count == b.Matrices.Count && a.Matrices.Count > 0 ? a.Matrices.Zip(b.Matrices).Max(m => m.First.Zip(m.Second).Max(x => MathF.Abs(x.First - x.Second))) : a.Matrices.Count == b.Matrices.Count ? 0 : 9;
            if (a.Alt) Console.WriteLine(string.Create(ci, $"bind matrices differ by {mat:G3} at most"));
            bool ok = a.Alt == b.Alt && mat < 1e-4f && a.Bones.SequenceEqual(b.Bones) && a.Groups.Count == b.Groups.Count;
            Console.WriteLine($"bones {(a.Bones.SequenceEqual(b.Bones) ? "the same" : "DIFFER")}, groups {a.Groups.Count} / {b.Groups.Count}");
            float pos = 0, ang = 0, uv = 0, col = 0, wt = 0; int skin = 0;
            for (int g = 0; ok && g < a.Groups.Count; g++)
            {
                (int[] pa, float[] x) = a.Groups[g]; (int[] pb, float[] y) = b.Groups[g];
                if (!pa.SequenceEqual(pb) || x.Length != y.Length) { Console.WriteLine($"group {g}: palette or size differs"); ok = false; break; }
                for (int o = 0; o < x.Length; o += Stride)
                {
                    pos = Math.Max(pos, (new Vector3(x[o], x[o + 1], x[o + 2]) - new Vector3(y[o], y[o + 1], y[o + 2])).Length());
                    ang = Math.Max(ang, 2 * MathF.Asin(Math.Min(1, (new Vector3(x[o + 3], x[o + 4], x[o + 5]) - new Vector3(y[o + 3], y[o + 4], y[o + 5])).Length() / 2)) * 57.29578f);
                    uv = Math.Max(uv, Math.Max(MathF.Abs(x[o + 6] - y[o + 6]), MathF.Abs(x[o + 7] - y[o + 7])));
                    Vector4 d = Vector4.Abs(Colour(x, o) - Colour(y, o));
                    col = Math.Max(col, Math.Max(Math.Max(d.X, d.Y), Math.Max(d.Z, d.W)));
                    for (int k = 0; k < 4; k++) { wt = Math.Max(wt, MathF.Abs(x[o + 15 + k] - y[o + 15 + k])); if (x[o + 15 + k] > 0 && x[o + 11 + k] != y[o + 11 + k]) skin++; }
                }
            }
            Console.WriteLine(string.Create(ci, $"most any corner differs: place {pos / tall * 100:F4} % of his height, facing {ang:F3} deg, uv {uv:F6}, colour {col * 255:F2} of 255, weight {wt:F6}; other bones {skin}"));
            ok &= pos < tall * 1e-4f && ang < 0.1f && uv < 1e-4f && col < 1.01f / 255 && wt < 1e-4f && skin == 0;
            Console.WriteLine(ok ? "PASS: the accepted body" : "FAIL");
            return ok;
        }
    }
}
