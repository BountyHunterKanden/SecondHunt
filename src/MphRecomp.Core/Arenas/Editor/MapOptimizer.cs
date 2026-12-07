using System;
using System.Collections.Generic;
using System.Linq;
using MphRead.Formats.Collision;
using MphRead.Utility;
using OpenTK.Mathematics;

namespace MphRecomp.Arenas.Editor
{
    // E10a PUBLISH (docs/MAP_EDITOR.md 9.1): the baked map made smaller without changing how it looks or plays.
    //  - collision: coplanar faces with the same flags joined into convex polygons of up to 8 points (the format takes 10)
    //  - drawn: coplanar faces with the same texture whose colours and texture coordinates follow one straight-line
    //    (affine) rule rejoined (the light cut splits them), so any triangulation draws the same pixels
    // Each pass proves itself (collision: rays cast at both copies must hit the same faces at the same distance; drawn:
    // the joined pieces cover the same area and give every old corner the same colour/uv) and keeps the old faces where
    // the proof fails. MapOptimizer.Passes.cs: unseen faces dropped, T-junctions split, the capsule and bots' map proofs.
    public static partial class MapOptimizer
    {
        public sealed class Report
        {
            public int DrawnBefore, DrawnAfter, CollisionBefore, CollisionAfter, Rays, RayMisses, DrawnGroupsKept;
            public int CapsuleChecks, CapsuleMisses, BotNodes, BotLinks, SightRays, UnseenRemoved, UnseenPutBack, TJunctionsFixed, TJunctionsKept;
            public float FloodCell;
            public string? Guard;   // what the vanilla-room guard checked (MapGuard)
            public string? BotMismatch, ProofFailed;   // the first proof the collision merge failed (null = it passed)
            public bool CollisionProved = true;
            public override string ToString() => $"drawn {DrawnBefore} -> {DrawnAfter} triangles, collision {CollisionBefore} -> {CollisionAfter} polygons"
                + $" ({Rays} proof rays, {CapsuleChecks} capsule checks, bots' map {BotNodes} nodes / {BotLinks} jumps: "
                + (CollisionProved ? "all the same" : $"{ProofFailed}, collision kept as it was")
                + $"; {UnseenRemoved} unseen faces dropped (air cell {FloodCell:0.###}, {SightRays} sight rays, {UnseenPutBack} put back)"
                + $"; {TJunctionsFixed} T-junctions split" + (TJunctionsKept > 0 ? $" ({TJunctionsKept} faces kept)" : "")
                + (DrawnGroupsKept > 0 ? $"; {DrawnGroupsKept} drawn groups kept as they were" : "") + ")"
                + (Guard != null ? $"; game-room guard: {Guard}" : "");
        }

        public const int MaxCollisionPoints = 8;

        public static Report Optimize(MapCompiler.Baked baked, TextureLibrary? textures, Context? ctx = null)
        {
            ctx ??= new Context();
            var report = new Report { DrawnBefore = baked.Drawn.Count, CollisionBefore = baked.Collision.Count };
            (List<CollisionDataEditor> col, List<bool> wall) = MergeCollision(baked.Collision, baked.Wall);
            // three proofs, each must pass: sight rays, a hunter's capsule dropped and walked, the bots' map
            if (!Prove(baked.Collision, col, baked.Min, baked.Max, report)) report.ProofFailed = $"{report.RayMisses} proof rays different";
            else if (!ProveCapsule(baked.Collision, col, baked.Min, baked.Max, report)) report.ProofFailed = $"{report.CapsuleMisses} capsule checks different";
            else if (!ProveBots(baked.Collision, col, baked.Min, ctx, report)) report.ProofFailed = report.BotMismatch;
            if (report.ProofFailed == null)
            {
                baked.Collision = col;
                baked.Wall = wall;
            }
            else report.CollisionProved = false;
            baked.Drawn = RemoveUnseen(baked, textures, ctx, report);
            baked.Drawn = MergeDrawn(baked.Drawn, textures, report);
            baked.Drawn = RepairTJunctions(baked.Drawn, report);
            report.DrawnAfter = baked.Drawn.Count;
            report.CollisionAfter = baked.Collision.Count;
            return report;
        }

        // ---- shared: welded points, polygons joined across shared edges ----

        const float Weld = 1e-4f;

        static (long, long, long) Key(Vector3 p) => ((long)MathF.Round(p.X / Weld), (long)MathF.Round(p.Y / Weld), (long)MathF.Round(p.Z / Weld));

        sealed class Points
        {
            public readonly List<Vector3> At = new();
            readonly Dictionary<(long, long, long), int> _ids = new();
            public int Id(Vector3 p)
            {
                var k = Key(p);
                if (!_ids.TryGetValue(k, out int id)) { id = At.Count; _ids[k] = id; At.Add(p); }
                return id;
            }
        }

        // joins the polygons (vertex id lists, all wound the same way round n) along shared edges while the result stays
        // convex; canJoin says whether two polygons may join; simplify drops collinear points (collision only)
        static List<List<int>> Join(List<List<int>> polys, List<Vector3> at, Vector3 n, Func<int, int, bool> canJoin, bool simplify, int maxPoints,
            List<List<int>> members)
        {
            var dead = new bool[polys.Count];
            var edges = new Dictionary<(int, int), int>();
            void Add(int p) { List<int> v = polys[p]; for (int i = 0; i < v.Count; i++) edges[(v[i], v[(i + 1) % v.Count])] = p; }
            void Remove(int p) { List<int> v = polys[p]; for (int i = 0; i < v.Count; i++) edges.Remove((v[i], v[(i + 1) % v.Count])); }
            for (int p = 0; p < polys.Count; p++) Add(p);
            for (int p = 0; p < polys.Count; p++)
            {
                if (dead[p]) continue;
            again:
                List<int> pv = polys[p];
                for (int i = 0; i < pv.Count; i++)
                {
                    int a = pv[i], b = pv[(i + 1) % pv.Count];
                    if (!edges.TryGetValue((b, a), out int q) || q == p || dead[q] || !canJoin(p, q)) continue;
                    List<int>? merged = Merge(pv, polys[q], a, b, at, n, simplify, maxPoints);
                    if (merged == null) continue;
                    Remove(p); Remove(q);
                    polys[p] = merged;
                    dead[q] = true;
                    members[p].AddRange(members[q]);
                    Add(p);
                    goto again;
                }
            }
            var result = new List<List<int>>();
            var kept = new List<List<int>>();
            for (int p = 0; p < polys.Count; p++)
            {
                if (dead[p]) continue;
                result.Add(polys[p]);
                kept.Add(members[p]);
            }
            members.Clear();
            members.AddRange(kept);
            return result;
        }

        static List<int>? Merge(List<int> p, List<int> q, int a, int b, List<Vector3> at, Vector3 n, bool simplify, int maxPoints)
        {
            // p walked from b round to a, then q from a round to b without its ends
            var m = new List<int>(p.Count + q.Count);
            int ib = p.IndexOf(b);
            for (int k = 0; k < p.Count; k++) m.Add(p[(ib + k) % p.Count]);
            int ia = q.IndexOf(a);
            for (int k = 1; k < q.Count - 1; k++) m.Add(q[(ia + k) % q.Count]);
            if (m.Distinct().Count() != m.Count) return null;   // the polygons touch along more than one edge (a hole)
            if (simplify) m = DropCollinear(m, at, n);
            if (m.Count < 3 || m.Count > maxPoints) return null;
            return Convex(m, at, n) ? m : null;
        }

        static float Turn(Vector3 a, Vector3 b, Vector3 c, Vector3 n) => Vector3.Dot(Vector3.Cross(b - a, c - b), n);

        static bool Straight(Vector3 a, Vector3 b, Vector3 c) =>
            Vector3.Cross(b - a, c - b).Length <= 1e-5f * MathF.Max(1, (b - a).Length * (c - b).Length);

        static bool Convex(List<int> m, List<Vector3> at, Vector3 n)
        {
            for (int i = 0; i < m.Count; i++)
            {
                Vector3 a = at[m[i]], b = at[m[(i + 1) % m.Count]], c = at[m[(i + 2) % m.Count]];
                if (!Straight(a, b, c) && Turn(a, b, c, n) < 0) return false;
                // a straight run must keep going forward, not fold back
                if (Straight(a, b, c) && Vector3.Dot(b - a, c - b) < 0) return false;
            }
            return true;
        }

        static List<int> DropCollinear(List<int> m, List<Vector3> at, Vector3 n, Func<int, bool>? keep = null)
        {
            bool changed = true;
            while (changed && m.Count > 3)
            {
                changed = false;
                for (int i = 0; i < m.Count && m.Count > 3; i++)
                {
                    int prev = m[(i + m.Count - 1) % m.Count], cur = m[i], next = m[(i + 1) % m.Count];
                    if (keep != null && keep(cur)) continue;
                    Vector3 a = at[prev], b = at[cur], c = at[next];
                    if (Straight(a, b, c) && Vector3.Dot(b - a, c - b) > 0) { m.RemoveAt(i); changed = true; i--; }
                }
            }
            return m;
        }

        static (long, long, long, long) PlaneKey(Vector3 n, float d) =>
            ((long)MathF.Round(n.X * 1e4f), (long)MathF.Round(n.Y * 1e4f), (long)MathF.Round(n.Z * 1e4f), (long)MathF.Round(d * 1e3f));

        // ---- collision ----

        public static (List<CollisionDataEditor>, List<bool>) MergeCollision(List<CollisionDataEditor> faces, List<bool> walls)
        {
            var groups = new Dictionary<((long, long, long, long), ushort, ushort, bool), List<int>>();
            for (int i = 0; i < faces.Count; i++)
            {
                CollisionDataEditor f = faces[i];
                var key = (PlaneKey(f.Plane.Xyz, f.Plane.W), (ushort)f.Flags, f.LayerMask, walls[i]);
                if (!groups.TryGetValue(key, out List<int>? list)) groups[key] = list = new List<int>();
                list.Add(i);
            }
            var outFaces = new List<CollisionDataEditor>();
            var outWalls = new List<bool>();
            foreach (List<int> group in groups.Values)
            {
                CollisionDataEditor first = faces[group[0]];
                if (group.Count == 1) { outFaces.Add(first); outWalls.Add(walls[group[0]]); continue; }
                var pts = new Points();
                var polys = group.Select(i => faces[i].Points.Select(pts.Id).ToList()).ToList();
                // the winding's own normal (the joins walk shared edges the other way round)
                Vector3 n = Vector3.Cross(first.Points[1] - first.Points[0], first.Points[2] - first.Points[0]).Normalized();
                var members = Enumerable.Range(0, polys.Count).Select(k => new List<int> { k }).ToList();
                foreach (List<int> poly in Join(polys, pts.At, n, (_, _) => true, simplify: true, MaxCollisionPoints, members))
                {
                    var ed = new CollisionDataEditor { Plane = first.Plane, LayerMask = first.LayerMask, Flags = first.Flags };
                    foreach (int id in poly) ed.Points.Add(pts.At[id]);
                    outFaces.Add(ed);
                    outWalls.Add(walls[group[0]]);
                }
            }
            return (outFaces, outWalls);
        }

        // the proof: rays from all over the map (and straight down on a grid, the way hunters stand) must hit the same
        // distance on both copies, with a face of the same flags among the nearest hits
        static bool Prove(List<CollisionDataEditor> before, List<CollisionDataEditor> after, Vector3 min, Vector3 max, Report report)
        {
            var a = new Caster(before);
            var b = new Caster(after);
            var rng = new Random(9100);
            Vector3 size = Vector3.ComponentMax(max - min, new Vector3(1));
            Vector3 lo = min - size * 0.05f, span = size * 1.1f;
            int random = Math.Clamp(40_000_000 / Math.Max(1, before.Count), 500, 8000);
            var rays = new List<(Vector3, Vector3)>(random + 64 * 64);
            for (int i = 0; i < random; i++)
            {
                var o = lo + new Vector3((float)rng.NextDouble() * span.X, (float)rng.NextDouble() * span.Y, (float)rng.NextDouble() * span.Z);
                Vector3 d;
                do d = new Vector3((float)rng.NextDouble() * 2 - 1, (float)rng.NextDouble() * 2 - 1, (float)rng.NextDouble() * 2 - 1);
                while (d.LengthSquared < 0.01f || d.LengthSquared > 1);
                rays.Add((o, d.Normalized()));
            }
            // the drop grid is offset off the block grid so it never runs down a face's edge
            for (int x = 0; x < 64; x++)
            {
                for (int z = 0; z < 64; z++)
                {
                    var o = new Vector3(min.X + (x + 0.371f) / 64 * size.X, max.Y + 1, min.Z + (z + 0.629f) / 64 * size.Z);
                    rays.Add((o, -Vector3.UnitY));
                }
            }
            report.Rays = rays.Count;
            foreach ((Vector3 o, Vector3 d) in rays)
            {
                (float ta, HashSet<ushort>? fa) = a.Cast(o, d);
                (float tb, HashSet<ushort>? fb) = b.Cast(o, d);
                bool same = fa == null ? fb == null : fb != null && MathF.Abs(ta - tb) <= 1e-3f + 1e-5f * ta && fa.Overlaps(fb);
                if (!same) report.RayMisses++;
            }
            return report.RayMisses == 0;
        }

        // a plain ray caster over the polygons' fans, bucketed by column (XZ cells) for the drop rays
        sealed class Caster
        {
            readonly List<(Vector3 A, Vector3 B, Vector3 C, ushort Flags, Vector3 Min, Vector3 Max)> _tris = new();

            public Caster(List<CollisionDataEditor> faces)
            {
                foreach (CollisionDataEditor f in faces)
                {
                    foreach ((Vector3 a, Vector3 b, Vector3 c) in MapCompiler.Fan(f.Points))
                        _tris.Add((a, b, c, (ushort)f.Flags, Vector3.ComponentMin(a, Vector3.ComponentMin(b, c)), Vector3.ComponentMax(a, Vector3.ComponentMax(b, c))));
                }
            }

            public (float, HashSet<ushort>?) Cast(Vector3 o, Vector3 d)
            {
                bool down = d.X == 0 && d.Z == 0;
                var hits = new List<(float T, ushort Flags)>();
                foreach (var t in _tris)
                {
                    if (down && (o.X < t.Min.X - 1e-4f || o.X > t.Max.X + 1e-4f || o.Z < t.Min.Z - 1e-4f || o.Z > t.Max.Z + 1e-4f)) continue;
                    float hit = HitOf(o, d, t.A, t.B, t.C);
                    if (hit >= 0) hits.Add((hit, t.Flags));
                }
                if (hits.Count == 0) return (-1, null);
                float near = hits.Min(h => h.T);
                return (near, hits.Where(h => h.T <= near + 1e-3f).Select(h => h.Flags).ToHashSet());
            }

            // Möller-Trumbore, both sides, edges counted (a ray down a shared edge hits on both copies)
            internal static float HitOf(Vector3 o, Vector3 d, Vector3 a, Vector3 b, Vector3 c)
            {
                Vector3 e1 = b - a, e2 = c - a, p = Vector3.Cross(d, e2);
                float det = Vector3.Dot(e1, p);
                if (MathF.Abs(det) < 1e-12f) return -1;
                float inv = 1 / det;
                Vector3 s = o - a;
                float u = Vector3.Dot(s, p) * inv;
                if (u < -1e-5f || u > 1 + 1e-5f) return -1;
                Vector3 q = Vector3.Cross(s, e1);
                float v = Vector3.Dot(d, q) * inv;
                if (v < -1e-5f || u + v > 1 + 1e-5f) return -1;
                float t = Vector3.Dot(e2, q) * inv;
                return t >= 0 ? t : -1;
            }
        }

        // ---- drawn ----

        static readonly float ColorTolerance = 0.25f / 31, UvTolerance = 1e-3f;

        public static List<BlockMesher.Tri> MergeDrawn(List<BlockMesher.Tri> tris, TextureLibrary? textures, Report report)
        {
            // see-through textures keep their faces and order (they draw in order); opaque ones by plane + texture
            var groups = new Dictionary<((long, long, long, long), int), List<int>>();
            for (int i = 0; i < tris.Count; i++)
            {
                BlockMesher.Tri t = tris[i];
                if (t.Tex != 0 && textures?.Get(t.Tex) is { } e && (e.Blended || e.Translucent)) continue;
                Vector3 n = Vector3.Cross(t.B - t.A, t.C - t.A);
                if (n.LengthSquared < 1e-12f) continue;
                n.Normalize();
                var key = (PlaneKey(n, Vector3.Dot(n, t.A)), t.Tex);
                if (!groups.TryGetValue(key, out List<int>? list)) groups[key] = list = new List<int>();
                list.Add(i);
            }
            // every corner's users across the whole model: a corner another face uses stays (no new T-junction cracks)
            var all = new Points();
            var replaced = new Dictionary<int, List<BlockMesher.Tri>>();   // first source triangle -> its group's new triangles
            var skip = new HashSet<int>();
            var built = new List<(List<int> Group, List<List<int>> Polys, Points Pts, Vector3 N, List<List<int>> Members)>();
            foreach (List<int> group in groups.Values)
            {
                if (group.Count < 2) continue;
                BlockMesher.Tri t0 = tris[group[0]];
                Vector3 n = Vector3.Cross(t0.B - t0.A, t0.C - t0.A).Normalized();
                var pts = new Points();
                var polys = group.Select(i => new List<int> { pts.Id(tris[i].A), pts.Id(tris[i].B), pts.Id(tris[i].C) }).ToList();
                var members = Enumerable.Range(0, polys.Count).Select(k => new List<int> { k }).ToList();
                // two pieces join only when the polygon's straight-line rule (from its first piece) fits the other's corners
                bool Fits(int p, int q)
                {
                    BlockMesher.Tri r = tris[group[members[p][0]]];
                    foreach (int k in members[q])
                    {
                        BlockMesher.Tri s = tris[group[k]];
                        if (!Matches(r, s.A, s.ColorA, s.UvA) || !Matches(r, s.B, s.ColorB, s.UvB) || !Matches(r, s.C, s.ColorC, s.UvC)) return false;
                    }
                    return true;
                }
                List<List<int>> joined = Join(polys, pts.At, n, Fits, simplify: false, int.MaxValue, members);
                built.Add((group, joined, pts, n, members));
            }
            // corner use counts over the final polygons (and every face left as it was)
            var uses = new Dictionary<(long, long, long), int>();
            void Use(Vector3 p) { var k = Key(p); uses[k] = uses.TryGetValue(k, out int c) ? c + 1 : 1; }
            var grouped = new HashSet<int>(built.SelectMany(b => b.Group));
            for (int i = 0; i < tris.Count; i++)
            {
                if (grouped.Contains(i)) continue;
                Use(tris[i].A); Use(tris[i].B); Use(tris[i].C);
            }
            foreach (var b in built) foreach (List<int> poly in b.Polys) foreach (int id in poly) Use(b.Pts.At[id]);
            foreach ((List<int> group, List<List<int>> polys, Points pts, Vector3 n, List<List<int>> members) in built)
            {
                var output = new List<BlockMesher.Tri>();
                for (int p = 0; p < polys.Count; p++)
                {
                    var src = members[p].Select(k => tris[group[k]]).ToList();
                    if (src.Count == 1) { output.Add(src[0]); continue; }
                    List<int> poly = DropCollinear(new List<int>(polys[p]), pts.At, n, id => uses[Key(pts.At[id])] > 1);
                    List<BlockMesher.Tri>? made = Triangulate(poly, pts.At, n, src[0]);
                    if (made == null || made.Count >= src.Count) { output.AddRange(src); continue; }
                    if (!Covers(made, src, n)) { output.AddRange(src); report.DrawnGroupsKept++; continue; }
                    output.AddRange(made);
                }
                replaced[group[0]] = output;
                foreach (int i in group.Skip(1)) skip.Add(i);
            }
            var result = new List<BlockMesher.Tri>(tris.Count);
            for (int i = 0; i < tris.Count; i++)
            {
                if (replaced.TryGetValue(i, out List<BlockMesher.Tri>? list)) result.AddRange(list);
                else if (!skip.Contains(i)) result.Add(tris[i]);
            }
            return result;
        }

        // the straight-line (affine) colour and uv rule of triangle r, at point p
        static (Vector3 Color, Vector2 Uv) Eval(in BlockMesher.Tri r, Vector3 p)
        {
            Vector3 e1 = r.B - r.A, e2 = r.C - r.A, s = p - r.A;
            float d11 = Vector3.Dot(e1, e1), d12 = Vector3.Dot(e1, e2), d22 = Vector3.Dot(e2, e2);
            float s1 = Vector3.Dot(s, e1), s2 = Vector3.Dot(s, e2);
            float den = d11 * d22 - d12 * d12;
            float v = (d22 * s1 - d12 * s2) / den, w = (d11 * s2 - d12 * s1) / den, u = 1 - v - w;
            return (r.ColorA * u + r.ColorB * v + r.ColorC * w, r.UvA * u + r.UvB * v + r.UvC * w);
        }

        static bool Matches(in BlockMesher.Tri r, Vector3 p, Vector3 color, Vector2 uv)
        {
            (Vector3 c, Vector2 t) = Eval(r, p);
            Vector3 dc = c - color;
            return MathF.Abs(dc.X) <= ColorTolerance && MathF.Abs(dc.Y) <= ColorTolerance && MathF.Abs(dc.Z) <= ColorTolerance
                && (t - uv).Length <= UvTolerance;
        }

        // a convex polygon -> a fan from a sharp corner when no corner lies on a straight run (n-2 triangles), else a fan
        // from the middle (n triangles, every kept corner still on an edge)
        static List<BlockMesher.Tri>? Triangulate(List<int> poly, List<Vector3> at, Vector3 n, in BlockMesher.Tri rule)
        {
            int count = poly.Count;
            if (count < 3) return null;
            var p = poly.Select(i => at[i]).ToList();
            bool straight = Enumerable.Range(0, count).Any(i => Straight(p[(i + count - 1) % count], p[i], p[(i + 1) % count]));
            var made = new List<BlockMesher.Tri>();
            BlockMesher.Tri Make(in BlockMesher.Tri r, Vector3 a, Vector3 b, Vector3 c)
            {
                (Vector3 ca, Vector2 ua) = Eval(r, a);
                (Vector3 cb, Vector2 ub) = Eval(r, b);
                (Vector3 cc, Vector2 uc) = Eval(r, c);
                return new BlockMesher.Tri(r, a, b, c, ua, ub, uc, ca, cb, cc);
            }
            if (!straight)
            {
                for (int i = 1; i + 1 < count; i++) made.Add(Make(rule, p[0], p[i], p[i + 1]));
            }
            else
            {
                Vector3 mid = Vector3.Zero;
                foreach (Vector3 v in p) mid += v;
                mid /= count;
                for (int i = 0; i < count; i++) made.Add(Make(rule, mid, p[i], p[(i + 1) % count]));
            }
            return made;
        }

        // the new pieces face the same way, cover the same area and give every old corner, edge middle and centre the
        // same colour and uv
        static bool Covers(List<BlockMesher.Tri> made, List<BlockMesher.Tri> src, Vector3 n)
        {
            float Area(Vector3 a, Vector3 b, Vector3 c) => Vector3.Dot(Vector3.Cross(b - a, c - a), n) / 2;
            float before = 0, after = 0;
            foreach (BlockMesher.Tri t in src) before += Area(t.A, t.B, t.C);
            foreach (BlockMesher.Tri t in made)
            {
                float a = Area(t.A, t.B, t.C);
                if (a <= 0) return false;
                after += a;
            }
            if (MathF.Abs(before - after) > 1e-4f * MathF.Max(1, before)) return false;
            foreach (BlockMesher.Tri s in src)
            {
                foreach ((Vector3 p, Vector3 c, Vector2 uv) in Samples(s))
                {
                    bool found = false;
                    foreach (BlockMesher.Tri t in made)
                    {
                        if (!Inside(t, p, n)) continue;
                        found = true;
                        if (!Matches(t, p, c, uv)) return false;
                        break;
                    }
                    if (!found) return false;
                }
            }
            return true;
        }

        static IEnumerable<(Vector3, Vector3, Vector2)> Samples(BlockMesher.Tri s)
        {
            yield return (s.A, s.ColorA, s.UvA);
            yield return (s.B, s.ColorB, s.UvB);
            yield return (s.C, s.ColorC, s.UvC);
            yield return ((s.A + s.B) / 2, (s.ColorA + s.ColorB) / 2, (s.UvA + s.UvB) / 2);
            yield return ((s.B + s.C) / 2, (s.ColorB + s.ColorC) / 2, (s.UvB + s.UvC) / 2);
            yield return ((s.C + s.A) / 2, (s.ColorC + s.ColorA) / 2, (s.UvC + s.UvA) / 2);
            yield return ((s.A + s.B + s.C) / 3, (s.ColorA + s.ColorB + s.ColorC) / 3, (s.UvA + s.UvB + s.UvC) / 3);
        }

        static bool Inside(in BlockMesher.Tri t, Vector3 p, Vector3 n)
        {
            const float eps = -1e-5f;
            return Turn2(t.A, t.B, p, n) >= eps && Turn2(t.B, t.C, p, n) >= eps && Turn2(t.C, t.A, p, n) >= eps;
        }

        static float Turn2(Vector3 a, Vector3 b, Vector3 p, Vector3 n) => Vector3.Dot(Vector3.Cross(b - a, p - a), n);
    }
}
