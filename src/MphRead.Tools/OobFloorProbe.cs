using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using MphRecomp.Arenas;
using MphRecomp.Import.Disc;
using MphRecomp.Import.Retro;
using OpenTK.Mathematics;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace MphRead
{
    // -oobfloor [arena=P1_PhendranaShorelines] [mp1=<disc>] [png=<file>] [cell=0.5]: where an imported arena's drawn floor and
    // its collision floor disagree (thread 6d511f, owner 2026-12-02: "the collision doesnt match the geometry" out of bounds
    // in Phendrana Shorelines). Top view, one pixel a cell: grey = the drawn floor has collision within 0.3 of it, red = the
    // collision is under the drawn floor (you sink in), blue = over it (you float), black = no collision near (fall through),
    // dark = nothing drawn. Lists the mismatched patches (largest first) with their middle and height.
    public static class OobFloorProbe
    {
        static string? Arg(string[] args, string key) => args.FirstOrDefault(a => a.StartsWith(key + "=", StringComparison.Ordinal))?[(key.Length + 1)..];

        public static void Run(string[] args)
        {
            string key = Arg(args, "arena") ?? Prime1Room.ShorelinesKey;
            EchoesArena.Def def = EchoesArena.All.First(d => d.Key == key);
            string disc = Arg(args, "mp1") ?? Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "brawl_extract", "prime", "mp1.iso"));
            float cell = Arg(args, "cell") is string c ? float.Parse(c, CultureInfo.InvariantCulture) : 0.5f;
            using MphRecomp.Import.IFileSource src = DiscImage.Open(disc);
            var pak = new Pak(src.ReadFile(def.Pak), def.Pak);
            Mrea area = Mrea.Read(pak.Get(def.Mrea));
            float scale = EchoesArena.DefaultScale;
            Vector3 Map(float x, float y, float z) => new Vector3(x, z, -y) * scale;
            var colTris = new List<(Vector3 A, Vector3 B, Vector3 C)>();
            Mrea.Collision col = area.ReadCollision();
            for (int t = 0; t < col.TriangleCount; t++)
            {
                Vector3 V(int k) { int i = col.Triangles[3 * t + k]; return Map(col.Vertices[3 * i], col.Vertices[3 * i + 1], col.Vertices[3 * i + 2]); }
                colTris.Add((V(0), V(1), V(2)));
            }
            Cmdl geo = area.ReadGeometry();
            var drawn = new List<(Vector3 A, Vector3 B, Vector3 C)>();
            for (int t = 0; t < geo.TriangleCount; t++)
            {
                Vector3 P(int k) { Cmdl.Corner q = geo.Triangles[3 * t + k]; return Map(geo.Positions[3 * q.P], geo.Positions[3 * q.P + 1], geo.Positions[3 * q.P + 2]); }
                drawn.Add((P(0), P(1), P(2)));
            }
            // fixed=1: the collision as the import leaves it after DrawnFloor (Prime1Room.DrawnFloor's boxes)
            if (Arg(args, "fixed") == "1" && Prime1Room.Find(key)?.DrawnFloor is { Count: > 0 } boxes)
            {
                DrawnFloor.Result fix = DrawnFloor.Find(col, geo, Map, boxes);
                var kept = new List<(Vector3 A, Vector3 B, Vector3 C)>();
                for (int t = 0; t < colTris.Count; t++) if (!fix.Drop.Contains(t)) kept.Add(colTris[t]);
                foreach (var f in fix.Add) kept.Add((f.A, f.B, f.C));
                Console.WriteLine($"fixed: {fix.Drop.Count} collision floors dropped ({fix.Cells} cells), {fix.Add.Count} drawn triangles added ({fix.Add.FindAll(f => f.Steep).Count} steep)");
                foreach (int t in fix.Drop)
                {
                    var (ta, tb, tc) = colTris[t];
                    Vector3 lo3 = Vector3.ComponentMin(ta, Vector3.ComponentMin(tb, tc)), hi3 = Vector3.ComponentMax(ta, Vector3.ComponentMax(tb, tc));
                    bool inside = boxes.Any(bx => lo3.X >= bx.Min.X && lo3.Z >= bx.Min.Z && hi3.X <= bx.Max.X && hi3.Z <= bx.Max.Z && lo3.Y >= bx.Min.Y);
                    if (!inside) Console.WriteLine($"  dropped {t} reaches out of its box: ({lo3.X:0.0},{lo3.Y:0.0},{lo3.Z:0.0})..({hi3.X:0.0},{hi3.Y:0.0},{hi3.Z:0.0})");
                }
                colTris = kept;
            }
            Console.WriteLine($"{def.InGameName}: {colTris.Count} collision triangles, {drawn.Count} drawn");
            var colGrid = Heights(colTris, cell, 0.3f);
            var drawGrid = Heights(drawn, cell, 0.5f);
            var lo = new Vector3(float.MaxValue); var hi = new Vector3(float.MinValue);
            foreach (var t in colTris) { lo = Vector3.ComponentMin(lo, Vector3.ComponentMin(t.A, Vector3.ComponentMin(t.B, t.C))); hi = Vector3.ComponentMax(hi, Vector3.ComponentMax(t.A, Vector3.ComponentMax(t.B, t.C))); }
            int x0 = (int)MathF.Floor(lo.X / cell), z0 = (int)MathF.Floor(lo.Z / cell), x1 = (int)MathF.Floor(hi.X / cell), z1 = (int)MathF.Floor(hi.Z / cell);
            int w = x1 - x0 + 1, h = z1 - z0 + 1;
            Console.WriteLine($"bounds x {lo.X:0.0}..{hi.X:0.0} y {lo.Y:0.0}..{hi.Y:0.0} z {lo.Z:0.0}..{hi.Z:0.0}, map {w}x{h}");
            // per cell: the TOP drawn floor and the collision floor nearest it
            var kind = new int[w, h];       // 0 none drawn, 1 ok, 2 sink (collision lower), 3 float (higher), 4 nothing near
            var top = new float[w, h];
            var gap = new float[w, h];
            for (int ix = 0; ix < w; ix++)
                for (int iz = 0; iz < h; iz++)
                {
                    if (!drawGrid.TryGetValue((ix + x0, iz + z0), out List<float>? ds)) continue;
                    float d = ds.Max();
                    top[ix, iz] = d;
                    colGrid.TryGetValue((ix + x0, iz + z0), out List<float>? cs);
                    float best = float.MaxValue;
                    foreach (float y in cs ?? new List<float>()) if (MathF.Abs(y - d) < MathF.Abs(best - d)) best = y;
                    float diff = best - d;
                    gap[ix, iz] = diff;
                    kind[ix, iz] = MathF.Abs(diff) <= 0.3f ? 1 : MathF.Abs(diff) > 4f ? 4 : diff < 0 ? 2 : 3;
                }
            // patches of mismatch (4-connected, kinds 2-4)
            var seen = new bool[w, h];
            var patches = new List<(int Count, Vector3 Mid, float MaxGap, int[] Kinds, Vector3 Lo, Vector3 Hi)>();
            for (int ix = 0; ix < w; ix++)
                for (int iz = 0; iz < h; iz++)
                {
                    if (seen[ix, iz] || kind[ix, iz] < 2) continue;
                    var q = new Queue<(int, int)>(); q.Enqueue((ix, iz)); seen[ix, iz] = true;
                    int n = 0; var sum = Vector3.Zero; float mg = 0; var ks = new int[5];
                    var plo = new Vector3(float.MaxValue); var phi = new Vector3(float.MinValue);
                    while (q.Count > 0)
                    {
                        var (a, b) = q.Dequeue();
                        n++; var p = new Vector3((a + x0 + 0.5f) * cell, top[a, b], (b + z0 + 0.5f) * cell);
                        sum += p; plo = Vector3.ComponentMin(plo, p); phi = Vector3.ComponentMax(phi, p);
                        ks[kind[a, b]]++; if (kind[a, b] != 4) mg = MathF.Max(mg, MathF.Abs(gap[a, b]));
                        foreach (var (da, db) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
                        {
                            int na = a + da, nb = b + db;
                            if (na < 0 || nb < 0 || na >= w || nb >= h || seen[na, nb] || kind[na, nb] < 2) continue;
                            // same patch only along a connected floor (no jumping between levels)
                            if (MathF.Abs(top[na, nb] - top[a, b]) > 1.5f) continue;
                            seen[na, nb] = true; q.Enqueue((na, nb));
                        }
                    }
                    patches.Add((n, sum / n, mg, ks, plo, phi));
                }
            Vector3? near = Arg(args, "at") is string at ? Parse(at) : null;
            if (near is Vector3 pv)
            {
                // a cross-section round the spot: drawn and collision heights per cell, 1 unit apart
                // span=N step=S: a wider grid; only heights within -3..+8 of the spot's are listed
                int span = int.TryParse(Arg(args, "span"), out int sp) ? sp : 4, step = int.TryParse(Arg(args, "step"), out int st) ? st : 2;
                for (int dz = -span; dz <= span; dz += step)
                    for (int dx = -span; dx <= span; dx += step)
                    {
                        var k = ((int)MathF.Floor((pv.X + dx) / cell), (int)MathF.Floor((pv.Z + dz) / cell));
                        string D(Dictionary<(int, int), List<float>> g) => g.TryGetValue(k, out List<float>? l) ? string.Join(" ", l.Where(y => y > pv.Y - 3 && y < pv.Y + 8).OrderBy(y => y).Select(y => y.ToString("0.0", CultureInfo.InvariantCulture))) : "-";
                        Console.WriteLine($"  ({pv.X + dx:0.0}, {pv.Z + dz:0.0}): drawn {D(drawGrid)} | collision {D(colGrid)}");
                    }
            }
            IEnumerable<(int Count, Vector3 Mid, float MaxGap, int[] Kinds, Vector3 Lo, Vector3 Hi)> list = near is Vector3 nv
                ? patches.Where(p => p.Count >= 4).OrderBy(p => (p.Mid - nv).Length) : patches.OrderByDescending(p => p.Count);
            foreach (var p in list.Take(int.TryParse(Arg(args, "top"), out int tk) ? tk : 25))
            {
                Console.WriteLine($"  patch {p.Count * cell * cell,6:0.0} sq u  mid ({p.Mid.X:0.0}, {p.Mid.Y:0.0}, {p.Mid.Z:0.0})  box ({p.Lo.X:0.0},{p.Lo.Y:0.0},{p.Lo.Z:0.0})..({p.Hi.X:0.0},{p.Hi.Y:0.0},{p.Hi.Z:0.0})"
                    + $"  sink {p.Kinds[2]} float {p.Kinds[3]} none {p.Kinds[4]}  worst {p.MaxGap:0.00}");
            }
            if (Arg(args, "png") is string png)
            {
                int s = 4;
                using var img = new Image<Rgba32>(w * s, h * s);
                float ymin = lo.Y, ymax = hi.Y;
                for (int ix = 0; ix < w; ix++)
                    for (int iz = 0; iz < h; iz++)
                    {
                        float shade = kind[ix, iz] == 0 ? 0 : 0.35f + 0.65f * (top[ix, iz] - ymin) / MathF.Max(1, ymax - ymin);
                        Rgba32 px = kind[ix, iz] switch
                        {
                            0 => new Rgba32(20, 20, 30),
                            1 => new Rgba32((byte)(255 * shade), (byte)(255 * shade), (byte)(255 * shade)),
                            2 => new Rgba32(255, (byte)(80 * shade), 40),
                            3 => new Rgba32(40, 120, 255),
                            _ => new Rgba32(0, 0, 0),
                        };
                        for (int a = 0; a < s; a++) for (int b = 0; b < s; b++) img[ix * s + a, iz * s + b] = px;
                    }
                // marks: at= (yellow), and the extra points
                foreach (string mark in (Arg(args, "marks") ?? "").Split(';', StringSplitOptions.RemoveEmptyEntries).Concat(Arg(args, "at") is string a0 ? new[] { a0 } : Array.Empty<string>()))
                {
                    Vector3 m = Parse(mark);
                    int mx = (int)((m.X / cell - x0) * s), mz = (int)((m.Z / cell - z0) * s);
                    for (int a = -6; a <= 6; a++) for (int b = -1; b <= 1; b++)
                        {
                            if (mx + a >= 0 && mx + a < w * s && mz + b >= 0 && mz + b < h * s) img[mx + a, mz + b] = new Rgba32(255, 230, 0);
                            if (mx + b >= 0 && mx + b < w * s && mz + a >= 0 && mz + a < h * s) img[mx + b, mz + a] = new Rgba32(255, 230, 0);
                        }
                }
                img.SaveAsPng(png);
                Console.WriteLine($"map: {png} (x right = +x, down = +z, {s} px a cell of {cell})");
            }
        }

        static Vector3 Parse(string s)
        {
            float[] v = s.Split(',').Select(t => float.Parse(t, CultureInfo.InvariantCulture)).ToArray();
            return new Vector3(v[0], v[1], v[2]);
        }

        // (cell x, cell z) -> heights of the floor-facing triangles over the cell's middle
        static Dictionary<(int, int), List<float>> Heights(List<(Vector3 A, Vector3 B, Vector3 C)> tris, float cell, float minUp)
        {
            var grid = new Dictionary<(int, int), List<float>>();
            foreach (var (a, b, c) in tris)
            {
                Vector3 n = Vector3.Cross(b - a, c - a);
                if (n.LengthSquared < 1e-12f) continue;
                n.Normalize();
                if (MathF.Abs(n.Y) < minUp) continue;   // (either winding: Prime's render floors face up)
                float mnx = MathF.Min(a.X, MathF.Min(b.X, c.X)), mxx = MathF.Max(a.X, MathF.Max(b.X, c.X));
                float mnz = MathF.Min(a.Z, MathF.Min(b.Z, c.Z)), mxz = MathF.Max(a.Z, MathF.Max(b.Z, c.Z));
                if ((mxx - mnx) / cell * (mxz - mnz) / cell > 200000) continue;   // a sky dome
                for (int ix = (int)MathF.Floor(mnx / cell); ix <= (int)MathF.Floor(mxx / cell); ix++)
                    for (int iz = (int)MathF.Floor(mnz / cell); iz <= (int)MathF.Floor(mxz / cell); iz++)
                    {
                        float px = (ix + 0.5f) * cell, pz = (iz + 0.5f) * cell;
                        // barycentric in XZ
                        float d = (b.Z - c.Z) * (a.X - c.X) + (c.X - b.X) * (a.Z - c.Z);
                        if (MathF.Abs(d) < 1e-9f) continue;
                        float l1 = ((b.Z - c.Z) * (px - c.X) + (c.X - b.X) * (pz - c.Z)) / d;
                        float l2 = ((c.Z - a.Z) * (px - c.X) + (a.X - c.X) * (pz - c.Z)) / d;
                        float l3 = 1 - l1 - l2;
                        if (l1 < -1e-4f || l2 < -1e-4f || l3 < -1e-4f) continue;
                        float y = l1 * a.Y + l2 * b.Y + l3 * c.Y;
                        if (!grid.TryGetValue((ix, iz), out List<float>? l)) grid[(ix, iz)] = l = new List<float>();
                        l.Add(y);
                    }
            }
            return grid;
        }
    }
}
