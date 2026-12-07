using System;
using System.Collections.Generic;
using System.Linq;
using MphRead.Formats.Collision;
using MphRead.Utility;
using OpenTK.Mathematics;

namespace MphRecomp.Arenas.Editor
{
    // E10a PUBLISH, the rest of 9.1's passes: faces nobody can see dropped (the open air flooded from where hunters can be,
    // checked by sight rays), T-junctions split (no pixel cracks where a long edge runs past a corner), and two more proofs
    // for the collision merge: a hunter's capsule dropped and walked over both copies, and the bots' map built on both.
    public static partial class MapOptimizer
    {
        // what the passes need from the map's markers (MapPublish fills it)
        public sealed class Context
        {
            public List<Vector3> Seeds = new();    // where a hunter can be: spawns, pickups, pads and their landings, mode markers
            public List<Vector3> Spawns = new();   // the bots' map anchors
            public List<(Vector3 Min, Vector3 Max)> NoBots = new();

            public static Context From(IReadOnlyList<MapMarker> markers)
            {
                var c = new Context();
                foreach (MapMarker m in markers)
                {
                    var at = new Vector3(m.X, m.Y, m.Z);
                    switch (m.Kind)
                    {
                    case MapMarker.Spawn:
                        c.Seeds.Add(at);
                        c.Spawns.Add(at + new Vector3(0, 0.05f, 0));
                        break;
                    case MapMarker.Pad or MapMarker.Tele:
                        c.Seeds.Add(at);
                        c.Seeds.Add(new Vector3(m.TX, m.TY, m.TZ));
                        break;
                    case MapMarker.Object:
                        // a platform rides from X Y Z to TX TY TZ; other objects sit where they stand
                        c.Seeds.Add(at);
                        if (m.ItemType == MapMarker.ObjPlatform) c.Seeds.Add(new Vector3(m.TX, m.TY, m.TZ));
                        break;
                    case MapMarker.Item or MapMarker.Flag or MapMarker.Octo or MapMarker.Drop or MapMarker.Node or MapMarker.Defend:
                        c.Seeds.Add(at);
                        break;
                    case MapMarker.Volume when m.SX > 0 && m.SY > 0 && m.SZ > 0 && m.ItemType is MapMarker.VolNoBots or MapMarker.VolKill:
                        c.NoBots.Add(m.VolumeBox());
                        break;
                    }
                }
                return c;
            }
        }

        // ---- a bounding volume tree over triangles: first hit along a ray, nearest distance to a point ----

        sealed class Bvh
        {
            readonly Vector3[] _a, _b, _c;
            readonly int[] _order;
            readonly List<(Vector3 Min, Vector3 Max, int Left, int Right, int Start, int Count)> _nodes = new();

            public int Count => _a.Length;

            public Bvh(IReadOnlyList<(Vector3 A, Vector3 B, Vector3 C)> tris)
            {
                int n = tris.Count;
                _a = new Vector3[n]; _b = new Vector3[n]; _c = new Vector3[n];
                var mid = new Vector3[n];
                for (int i = 0; i < n; i++)
                {
                    (_a[i], _b[i], _c[i]) = tris[i];
                    mid[i] = (_a[i] + _b[i] + _c[i]) / 3;
                }
                _order = Enumerable.Range(0, n).ToArray();
                if (n > 0) Build(0, n, mid);
            }

            int Build(int start, int count, Vector3[] mid)
            {
                Vector3 lo = new(float.MaxValue), hi = new(float.MinValue), clo = new(float.MaxValue), chi = new(float.MinValue);
                for (int k = start; k < start + count; k++)
                {
                    int i = _order[k];
                    lo = Vector3.ComponentMin(lo, Vector3.ComponentMin(_a[i], Vector3.ComponentMin(_b[i], _c[i])));
                    hi = Vector3.ComponentMax(hi, Vector3.ComponentMax(_a[i], Vector3.ComponentMax(_b[i], _c[i])));
                    clo = Vector3.ComponentMin(clo, mid[i]);
                    chi = Vector3.ComponentMax(chi, mid[i]);
                }
                int node = _nodes.Count;
                _nodes.Add((lo, hi, -1, -1, start, count));
                if (count <= 4) return node;
                Vector3 span = chi - clo;
                int axis = span.X >= span.Y && span.X >= span.Z ? 0 : span.Y >= span.Z ? 1 : 2;
                if (span[axis] <= 0) return node;
                Array.Sort(_order, start, count, Comparer<int>.Create((x, y) => mid[x][axis].CompareTo(mid[y][axis])));
                int half = count / 2;
                int left = Build(start, half, mid);
                int right = Build(start + half, count - half, mid);
                _nodes[node] = (lo, hi, left, right, start, count);
                return node;
            }

            static float BoxEnter(Vector3 lo, Vector3 hi, Vector3 o, Vector3 inv, float max)
            {
                float t0 = 0, t1 = max;
                for (int k = 0; k < 3; k++)
                {
                    float a = (lo[k] - o[k]) * inv[k], b = (hi[k] - o[k]) * inv[k];
                    if (float.IsNaN(a) || float.IsNaN(b)) { if (o[k] < lo[k] || o[k] > hi[k]) return -1; continue; }
                    if (a > b) (a, b) = (b, a);
                    t0 = MathF.Max(t0, a);
                    t1 = MathF.Min(t1, b);
                    if (t0 > t1 + 1e-6f) return -1;
                }
                return t0;
            }

            // the nearest triangle the ray hits within max (both sides), or (-1, -1)
            public (float T, int Tri) First(Vector3 o, Vector3 d, float max = float.MaxValue)
            {
                if (_nodes.Count == 0) return (-1, -1);
                var inv = new Vector3(1 / d.X, 1 / d.Y, 1 / d.Z);
                float best = max;
                int hit = -1;
                var stack = new Stack<int>();
                stack.Push(0);
                while (stack.Count > 0)
                {
                    var nd = _nodes[stack.Pop()];
                    float enter = BoxEnter(nd.Min - new Vector3(1e-4f), nd.Max + new Vector3(1e-4f), o, inv, best);
                    if (enter < 0) continue;
                    if (nd.Left < 0)
                    {
                        for (int k = nd.Start; k < nd.Start + nd.Count; k++)
                        {
                            int i = _order[k];
                            float t = Caster.HitOf(o, d, _a[i], _b[i], _c[i]);
                            if (t >= 0 && t < best) { best = t; hit = i; }
                        }
                        continue;
                    }
                    stack.Push(nd.Left);
                    stack.Push(nd.Right);
                }
                return hit < 0 ? (-1, -1) : (best, hit);
            }

            // the distance from p to the nearest triangle (float.MaxValue past max)
            public float Nearest(Vector3 p, float max = float.MaxValue)
            {
                float best = max * max;
                var stack = new Stack<int>();
                if (_nodes.Count > 0) stack.Push(0);
                while (stack.Count > 0)
                {
                    var nd = _nodes[stack.Pop()];
                    Vector3 q = Vector3.Clamp(p, nd.Min, nd.Max);
                    if ((q - p).LengthSquared >= best) continue;
                    if (nd.Left < 0)
                    {
                        for (int k = nd.Start; k < nd.Start + nd.Count; k++)
                        {
                            int i = _order[k];
                            float d2 = (Closest(p, _a[i], _b[i], _c[i]) - p).LengthSquared;
                            if (d2 < best) best = d2;
                        }
                        continue;
                    }
                    stack.Push(nd.Left);
                    stack.Push(nd.Right);
                }
                return best >= max * max ? float.MaxValue : MathF.Sqrt(best);
            }

            // the closest point of triangle abc to p (Ericson, Real-Time Collision Detection 5.1.5)
            static Vector3 Closest(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
            {
                Vector3 ab = b - a, ac = c - a, ap = p - a;
                float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
                if (d1 <= 0 && d2 <= 0) return a;
                Vector3 bp = p - b;
                float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
                if (d3 >= 0 && d4 <= d3) return b;
                float vc = d1 * d4 - d3 * d2;
                if (vc <= 0 && d1 >= 0 && d3 <= 0) return a + ab * (d1 / (d1 - d3));
                Vector3 cp = p - c;
                float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
                if (d6 >= 0 && d5 <= d6) return c;
                float vb = d5 * d2 - d1 * d6;
                if (vb <= 0 && d2 >= 0 && d6 <= 0) return a + ac * (d2 / (d2 - d6));
                float va = d3 * d6 - d5 * d4;
                if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0) return b + (c - b) * ((d4 - d3) / (d4 - d3 + (d5 - d6)));
                float den = 1 / (va + vb + vc);
                return a + ab * (vb * den) + ac * (vc * den);
            }
        }

        // ---- the capsule proof: a hunter dropped on a grid of columns and walked out from where it lands ----

        const float CapsuleRadius = 0.5f, CapsuleHeight = 1.6f;

        static List<(Vector3, Vector3, Vector3)> Solid(List<CollisionDataEditor> faces) =>
            faces.Where(f => (f.Flags & CollisionFlags.IgnorePlayers) == 0).SelectMany(f => MapCompiler.Fan(f.Points)).ToList();

        static bool ProveCapsule(List<CollisionDataEditor> before, List<CollisionDataEditor> after, Vector3 min, Vector3 max, Report report)
        {
            var a = new Bvh(Solid(before));
            var b = new Bvh(Solid(after));
            Vector3 size = Vector3.ComponentMax(max - min, new Vector3(1));
            float top = max.Y + 2, bottom = min.Y - 2;
            // the capsule as three balls, the lowest at the feet
            float Gap(Bvh t, Vector3 feet)
            {
                float g = float.MaxValue;
                for (int k = 0; k < 3; k++)
                    g = MathF.Min(g, t.Nearest(feet + new Vector3(0, CapsuleRadius + k * (CapsuleHeight - 2 * CapsuleRadius) / 2, 0), 64) - CapsuleRadius);
                return g;
            }
            // sphere-traced straight down: where the feet stop (NaN = falls out of the map)
            float Land(Bvh t, Vector3 from)
            {
                Vector3 p = from;
                for (int step = 0; step < 400 && p.Y > bottom; step++)
                {
                    float g = Gap(t, p);
                    if (g < 1e-4f) return p.Y;
                    p.Y -= MathF.Min(g, 64);
                }
                return float.NaN;
            }
            const int grid = 40;
            int checks = 0, misses = 0;
            var dirs = Enumerable.Range(0, 8).Select(k => new Vector3(MathF.Cos(k * MathF.PI / 4), 0, MathF.Sin(k * MathF.PI / 4))).ToArray();
            for (int x = 0; x < grid; x++)
            {
                for (int z = 0; z < grid; z++)
                {
                    var from = new Vector3(min.X + (x + 0.437f) / grid * size.X, top, min.Z + (z + 0.563f) / grid * size.Z);
                    float la = Land(a, from), lb = Land(b, from);
                    checks++;
                    if (float.IsNaN(la) != float.IsNaN(lb) || (!float.IsNaN(la) && MathF.Abs(la - lb) > 2e-3f)) { misses++; continue; }
                    if (float.IsNaN(la)) continue;
                    var feet = new Vector3(from.X, la + 0.02f, from.Z);
                    foreach (Vector3 d in dirs)
                    {
                        for (int s = 1; s <= 12; s++)
                        {
                            Vector3 p = feet + d * (s * 0.25f);
                            float ga = Gap(a, p), gb = Gap(b, p);
                            checks++;
                            if (MathF.Abs(ga - gb) > 1e-3f && MathF.Min(ga, gb) < 32) misses++;
                        }
                    }
                }
            }
            report.CapsuleChecks = checks;
            report.CapsuleMisses = misses;
            return misses == 0;
        }

        // ---- the bot proof: the bots' map built over both copies must come out the same ----

        static bool ProveBots(List<CollisionDataEditor> before, List<CollisionDataEditor> after, Vector3 min, Context ctx, Report report)
        {
            if (ctx.Spawns.Count == 0) return true;
            ArenaNav.Graph Nav(List<CollisionDataEditor> faces) =>
                ArenaNav.Build(new ArenaRaycaster(Solid(faces)), ctx.Spawns, MapCompiler.AutoKillHeight(min.Y), echoesMoves: false, noBots: ctx.NoBots);
            ArenaNav.Graph a = Nav(before), b = Nav(after);
            report.BotNodes = a.Nodes.Count;
            report.BotLinks = a.Links.Count;
            int edgesA = a.Edges.Sum(e => e.Count), edgesB = b.Edges.Sum(e => e.Count);
            bool same = a.Nodes.Count == b.Nodes.Count && a.Links.Count == b.Links.Count && edgesA == edgesB;
            if (same)
            {
                for (int i = 0; i < a.Nodes.Count && same; i++) same = (a.Nodes[i] - b.Nodes[i]).Length <= 1e-2f;
            }
            if (!same) report.BotMismatch = $"bots' map {a.Nodes.Count} nodes / {edgesA} paths before, {b.Nodes.Count} / {edgesB} after";
            return same;
        }

        // ---- unseen faces: the open air flooded from where hunters can be; a face touching no reached air is dropped ----

        static List<BlockMesher.Tri> RemoveUnseen(MapCompiler.Baked baked, TextureLibrary? textures, Context ctx, Report report)
        {
            List<BlockMesher.Tri> tris = baked.Drawn;
            if (ctx.Seeds.Count == 0 || tris.Count == 0) return tris;
            Vector3 size = Vector3.ComponentMax(baked.Max - baked.Min, new Vector3(1));
            float h = 0.25f;
            int nx, ny, nz;
            while (true)
            {
                nx = (int)MathF.Ceiling(size.X / h) + 6; ny = (int)MathF.Ceiling(size.Y / h) + 6; nz = (int)MathF.Ceiling(size.Z / h) + 6;
                if ((long)nx * ny * nz <= 24_000_000) break;
                h *= 1.1f;
            }
            var g = new RoomParts.Grid(baked.Min - new Vector3(3 * h), h, nx, ny, nz);
            for (int i = 0; i < baked.Collision.Count; i++)
            {
                if (!baked.Wall[i]) continue;
                foreach ((Vector3 a, Vector3 b, Vector3 c) in MapCompiler.Fan(baked.Collision[i].Points)) g.Raster(a, b, c, g.Wall, 1);
            }
            foreach ((Vector3 a, Vector3 b, Vector3 c) in baked.ExtraWalls) g.Raster(a, b, c, g.Wall, 1);

            // the flood: 6-connected from every seed (a seed in a wall cell takes the nearest free cell close by)
            var reach = new bool[g.Wall.Length];
            var queue = new Queue<int>();
            void Seed(Vector3 p)
            {
                Vector3i c = g.CellOf(p);
                for (int r = 0; r <= 4; r++)
                {
                    for (int z = c.Z - r; z <= c.Z + r; z++)
                    for (int y = c.Y - r; y <= c.Y + r; y++)
                    for (int x = c.X - r; x <= c.X + r; x++)
                    {
                        if (!g.In(x, y, z)) continue;
                        int i = g.Index(x, y, z);
                        if (g.Wall[i] != 0) continue;
                        if (!reach[i]) { reach[i] = true; queue.Enqueue(i); }
                        return;
                    }
                }
            }
            foreach (Vector3 s in ctx.Seeds)
            {
                Seed(s + new Vector3(0, 0.5f, 0));
                Seed(s + new Vector3(0, 1.0f, 0));
            }
            if (queue.Count == 0) return tris;
            int plane = nx * ny;
            while (queue.Count > 0)
            {
                int i = queue.Dequeue();
                int x = i % nx, y = i / nx % ny, z = i / plane;
                void Go(int j) { if (g.Wall[j] == 0 && !reach[j]) { reach[j] = true; queue.Enqueue(j); } }
                if (x > 0) Go(i - 1);
                if (x < nx - 1) Go(i + 1);
                if (y > 0) Go(i - nx);
                if (y < ny - 1) Go(i + nx);
                if (z > 0) Go(i - plane);
                if (z < nz - 1) Go(i + plane);
            }
            bool NearAir(Vector3 p)
            {
                Vector3i c = g.CellOf(p);
                for (int z = c.Z - 1; z <= c.Z + 1; z++)
                for (int y = c.Y - 1; y <= c.Y + 1; y++)
                for (int x = c.X - 1; x <= c.X + 1; x++)
                    if (g.In(x, y, z) && reach[g.Index(x, y, z)]) return true;
                return false;
            }

            // a face is seen when either side (drawn faces show both) touches reached air somewhere over it
            bool Opaque(in BlockMesher.Tri t) => !(t.Tex != 0 && textures?.Get(t.Tex) is { } e && (e.Blended || e.Translucent))
                && !(MapTexturePack.IsPacked(t.Tex) && !baked.PackOpaque(t.Tex));   // 9.3 T1: see-through pack texels
            var unseen = new bool[tris.Count];
            int removed = 0;
            for (int i = 0; i < tris.Count; i++)
            {
                BlockMesher.Tri t = tris[i];
                if (!Opaque(t)) continue;
                Vector3 n = Vector3.Cross(t.B - t.A, t.C - t.A);
                if (n.LengthSquared < 1e-12f) continue;
                n.Normalize();
                float edge = MathF.Max((t.B - t.A).Length, MathF.Max((t.C - t.B).Length, (t.A - t.C).Length));
                int k = Math.Clamp((int)MathF.Ceiling(edge / h), 1, 24);
                Vector3 mid = (t.A + t.B + t.C) / 3;
                bool seen = false;
                for (int u = 0; u <= k && !seen; u++)
                {
                    for (int v = 0; u + v <= k && !seen; v++)
                    {
                        Vector3 q = t.A + (t.B - t.A) * ((float)u / k) + (t.C - t.A) * ((float)v / k);
                        q = mid + (q - mid) * 0.98f;
                        foreach (float off in Offsets)
                        {
                            if (NearAir(q + n * (off * h)) || NearAir(q - n * (off * h))) { seen = true; break; }
                        }
                    }
                }
                if (!seen) { unseen[i] = true; removed++; }
            }
            if (removed == 0) return tris;

            // the check: sight rays from the seeds and from reached air all over the map; a ray whose first hit is a dropped
            // face puts back every dropped face on that face's plane
            var opaque = Enumerable.Range(0, tris.Count).Where(i => Opaque(tris[i])).ToList();
            var bvh = new Bvh(opaque.Select(i => (tris[i].A, tris[i].B, tris[i].C)).ToList());
            var rng = new Random(9101);
            var eyes = new List<Vector3>();
            foreach (Vector3 s in ctx.Seeds) { eyes.Add(s + new Vector3(0, 0.5f, 0)); eyes.Add(s + new Vector3(0, 1.4f, 0)); }
            var reached = new List<int>();
            for (int i = 0; i < reach.Length; i++) if (reach[i]) reached.Add(i);
            for (int e = 0; e < 400 && reached.Count > 0; e++)
            {
                int i = reached[rng.Next(reached.Count)];
                eyes.Add(g.Center(i % nx, i / nx % ny, i / plane));
            }
            var restore = new HashSet<(long, long, long, long)>();
            (long, long, long, long) PlaneOf(in BlockMesher.Tri t)
            {
                Vector3 n = Vector3.Cross(t.B - t.A, t.C - t.A).Normalized();
                return PlaneKey(n, Vector3.Dot(n, t.A));
            }
            foreach (Vector3 eye in eyes)
            {
                for (int r = 0; r < 200; r++)
                {
                    Vector3 d;
                    do d = new Vector3((float)rng.NextDouble() * 2 - 1, (float)rng.NextDouble() * 2 - 1, (float)rng.NextDouble() * 2 - 1);
                    while (d.LengthSquared < 0.01f || d.LengthSquared > 1);
                    (float _, int hit) = bvh.First(eye, d.Normalized());
                    report.SightRays++;
                    if (hit >= 0 && unseen[opaque[hit]]) restore.Add(PlaneOf(tris[opaque[hit]]));
                }
            }
            if (restore.Count > 0)
            {
                for (int i = 0; i < tris.Count; i++)
                {
                    if (!unseen[i] || !restore.Contains(PlaneOf(tris[i]))) continue;
                    unseen[i] = false;
                    removed--;
                    report.UnseenPutBack++;
                }
            }
            report.UnseenRemoved = removed;
            report.FloodCell = h;
            return Enumerable.Range(0, tris.Count).Where(i => !unseen[i]).Select(i => tris[i]).ToList();
        }

        static readonly float[] Offsets = { 1.5f, 3f };

        // ---- T-junctions: a corner of one face lying inside another face's edge splits that edge there ----

        static List<BlockMesher.Tri> RepairTJunctions(List<BlockMesher.Tri> tris, Report report)
        {
            // every corner, bucketed by unit cell
            var cells = new Dictionary<(int, int, int), List<Vector3>>();
            var seenAt = new HashSet<(long, long, long)>();
            (int, int, int) Cell(Vector3 p) => ((int)MathF.Floor(p.X), (int)MathF.Floor(p.Y), (int)MathF.Floor(p.Z));
            void Add(Vector3 p)
            {
                if (!seenAt.Add(Key(p))) return;
                var c = Cell(p);
                if (!cells.TryGetValue(c, out List<Vector3>? list)) cells[c] = list = new List<Vector3>();
                list.Add(p);
            }
            foreach (BlockMesher.Tri t in tris) { Add(t.A); Add(t.B); Add(t.C); }

            const float near = 2e-4f;
            var visited = new HashSet<(int, int, int)>();
            List<(float T, Vector3 P)> OnEdge(Vector3 a, Vector3 b)
            {
                var found = new List<(float, Vector3)>();
                Vector3 ab = b - a;
                float len = ab.Length;
                if (len < 4 * Weld) return found;
                Vector3 dir = ab / len;
                visited.Clear();
                for (float s = 0; ; s += 0.5f)
                {
                    var c = Cell(a + dir * MathF.Min(s, len));
                    for (int z = c.Item3 - 1; z <= c.Item3 + 1; z++)
                    for (int y = c.Item2 - 1; y <= c.Item2 + 1; y++)
                    for (int x = c.Item1 - 1; x <= c.Item1 + 1; x++)
                    {
                        if (!visited.Add((x, y, z)) || !cells.TryGetValue((x, y, z), out List<Vector3>? list)) continue;
                        foreach (Vector3 p in list)
                        {
                            float along = Vector3.Dot(p - a, dir);
                            if (along <= 2 * Weld || along >= len - 2 * Weld) continue;
                            if ((a + dir * along - p).Length > near) continue;
                            found.Add((along / len, p));
                        }
                    }
                    if (s >= len) break;
                }
                found.Sort((x, y) => x.Item1.CompareTo(y.Item1));
                return found;
            }

            var result = new List<BlockMesher.Tri>(tris.Count);
            foreach (BlockMesher.Tri t in tris)
            {
                List<(float, Vector3)> ab = OnEdge(t.A, t.B), bc = OnEdge(t.B, t.C), ca = OnEdge(t.C, t.A);
                if (ab.Count + bc.Count + ca.Count == 0) { result.Add(t); continue; }
                Vector3 n = Vector3.Cross(t.B - t.A, t.C - t.A);
                var made = new List<BlockMesher.Tri>();
                int edges = (ab.Count > 0 ? 1 : 0) + (bc.Count > 0 ? 1 : 0) + (ca.Count > 0 ? 1 : 0);
                if (edges == 1)
                {
                    // a fan from the corner across from the split edge
                    (Vector3 from, Vector3 to, Vector3 apex, List<(float, Vector3)> pts) = ab.Count > 0 ? (t.A, t.B, t.C, ab) : bc.Count > 0 ? (t.B, t.C, t.A, bc) : (t.C, t.A, t.B, ca);
                    Vector3 prev = from;
                    foreach ((float _, Vector3 p) in pts) { made.Add(Piece(t, prev, p, apex)); prev = p; }
                    made.Add(Piece(t, prev, to, apex));
                }
                else
                {
                    var loop = new List<Vector3> { t.A };
                    loop.AddRange(ab.Select(p => p.Item2));
                    loop.Add(t.B);
                    loop.AddRange(bc.Select(p => p.Item2));
                    loop.Add(t.C);
                    loop.AddRange(ca.Select(p => p.Item2));
                    Vector3 mid = (t.A + t.B + t.C) / 3;
                    for (int i = 0; i < loop.Count; i++) made.Add(Piece(t, mid, loop[i], loop[(i + 1) % loop.Count]));
                }
                // the proof: every piece faces the same way and together they cover the same area
                float area = n.Length, sum = 0;
                bool ok = area > 1e-12f;
                Vector3 unit = ok ? n / area : n;
                foreach (BlockMesher.Tri m in made)
                {
                    float a = Vector3.Dot(Vector3.Cross(m.B - m.A, m.C - m.A), unit);
                    if (a <= 0) { ok = false; break; }
                    sum += a;
                }
                if (!ok || MathF.Abs(sum - area) > 1e-4f * MathF.Max(1, area)) { result.Add(t); report.TJunctionsKept++; continue; }
                result.AddRange(made);
                report.TJunctionsFixed += ab.Count + bc.Count + ca.Count;
            }
            return result;
        }

        // a piece of triangle r with r's own colour and uv rule
        static BlockMesher.Tri Piece(in BlockMesher.Tri r, Vector3 a, Vector3 b, Vector3 c)
        {
            (Vector3 ca, Vector2 ua) = Eval(r, a);
            (Vector3 cb, Vector2 ub) = Eval(r, b);
            (Vector3 cc, Vector2 uc) = Eval(r, c);
            return new BlockMesher.Tri(r, a, b, c, ua, ub, uc, ca, cb, cc);
        }
    }
}
