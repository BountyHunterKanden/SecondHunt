using System;
using System.Collections.Generic;
using System.Linq;
using OpenTK.Mathematics;

namespace MphRecomp.Arenas.Editor
{
    // B4 [44a67de5]: faces that lie back to back (a block flush against a free solid, two solids flush, a carve's pieces
    // against the blocks around them) have matter on both sides. The collision used to keep both, and the pair's top edge
    // pushed Samus sideways when she ran along the seam (carvewalk: 0.24 off on foot, 0.71 as the ball, 2026-11-28). Here
    // each such face keeps only the part no opposite face covers: wholly covered faces leave the collision, partly covered
    // ones are cut down to the uncovered part. Only closed pieces (blocks and shapes / solids) take part: an imported mesh
    // may be a thin two-sided wall whose two faces are both real. Faces players pass (hologram, shoot-through) never cover
    // or get covered. The drawn faces are not touched (MapOptimizer drops the unseen ones).
    public static class CollisionSeams
    {
        const double PlaneEps = 1e-3;       // two faces in one plane: |d1 + d2| (world units)
        const double NormalDot = -0.99999;  // and opposite normals
        const double MinArea = 1e-5;        // pieces smaller than this are left out (a 3 mm square)

        // tris[0..closed) are the closed pieces' faces; the rest are passed through unchanged after them. kept: how many
        // faces the closed part has now (the caller's wall test counts with it).
        public static List<BlockMesher.Tri> Trim(List<BlockMesher.Tri> tris, int closed, Func<BlockMesher.Tri, bool> stops,
            out int kept, out int dropped, out int cut)
        {
            kept = closed; dropped = 0; cut = 0;
            var planes = new Vector4d[closed];
            var buckets = new Dictionary<(int, int, int, int), List<int>>();
            for (int i = 0; i < closed; i++)
            {
                BlockMesher.Tri t = tris[i];
                if (!stops(t)) continue;
                Vector3d n = Normal(t);
                if (n == Vector3d.Zero) continue;
                double d = Vector3d.Dot(n, (Vector3d)t.A);
                planes[i] = new Vector4d(n, d);
                (int, int, int, int) key = Key(n, d);
                if (!buckets.TryGetValue(key, out List<int>? list)) buckets[key] = list = new List<int>();
                list.Add(i);
            }
            if (buckets.Count < 2) return tris;
            var output = new List<BlockMesher.Tri>(tris.Count);
            var against = new List<int>();
            for (int i = 0; i < closed; i++)
            {
                BlockMesher.Tri t = tris[i];
                Vector4d p = planes[i];
                if (p.Xyz == Vector3d.Zero) { output.Add(t); continue; }
                against.Clear();
                (int kx, int ky, int kz, int kd) = Key(p.Xyz, p.W);
                for (int dd = -1; dd <= 1; dd++)
                {
                    if (!buckets.TryGetValue((-kx, -ky, -kz, -kd + dd), out List<int>? list)) continue;
                    foreach (int j in list)
                    {
                        Vector4d q = planes[j];
                        if (Vector3d.Dot(p.Xyz, q.Xyz) < NormalDot && Math.Abs(p.W + q.W) < PlaneEps) against.Add(j);
                    }
                }
                if (against.Count == 0) { output.Add(t); continue; }
                // in the face's plane: drop its biggest normal axis
                int axis = Math.Abs(p.X) >= Math.Abs(p.Y) && Math.Abs(p.X) >= Math.Abs(p.Z) ? 0 : Math.Abs(p.Y) >= Math.Abs(p.Z) ? 1 : 2;
                List<Vector2d> own = Ccw(new List<Vector2d> { Flat(t.A, axis), Flat(t.B, axis), Flat(t.C, axis) });
                double area = Area(own);
                var left = new List<List<Vector2d>> { own };
                bool touched = false;
                foreach (int j in against)
                {
                    BlockMesher.Tri o = tris[j];
                    List<Vector2d> cover = Ccw(new List<Vector2d> { Flat(o.A, axis), Flat(o.B, axis), Flat(o.C, axis) });
                    var next = new List<List<Vector2d>>();
                    foreach (List<Vector2d> poly in left)
                    {
                        if (!BoxesMeet(poly, cover)) { next.Add(poly); continue; }
                        List<List<Vector2d>> pieces = Subtract(poly, cover);
                        if (pieces.Count != 1 || pieces[0] != poly) touched = true;
                        next.AddRange(pieces);
                    }
                    left = next;
                    if (left.Count == 0) break;
                }
                double rest = 0;
                foreach (List<Vector2d> poly in left) rest += Area(poly);
                if (!touched || rest > area - MinArea) { output.Add(t); continue; }
                if (rest < MinArea) { dropped++; kept--; continue; }
                cut++;
                kept--;
                bool flip = Vector3.Dot(Vector3.Cross(t.B - t.A, t.C - t.A), t.Normal) < 0;
                foreach (List<Vector2d> poly in left)
                {
                    if (Area(poly) < MinArea) continue;
                    for (int k = 1; k + 1 < poly.Count; k++)
                    {
                        Vector3 a = Lift(poly[0], axis, p), b = Lift(poly[k], axis, p), c = Lift(poly[k + 1], axis, p);
                        if ((Vector3.Dot(Vector3.Cross(b - a, c - a), t.Normal) < 0) != flip) (b, c) = (c, b);
                        output.Add(new BlockMesher.Tri(t, a, b, c, t.UvA, t.UvA, t.UvA, t.ColorA, t.ColorA, t.ColorA));
                        kept++;
                    }
                }
            }
            for (int i = closed; i < tris.Count; i++) output.Add(tris[i]);
            return output;
        }

        // B4 [44a67de5]: the game pushes a hunter away from the edge of a polygon next to the one under her (the edge test in
        // CollisionDetection.CheckInRadius, vanilla), so a flat floor made of thin strips (0.25 / 0.5 wide: blocks round an
        // off-grid cut, fine blocks, a carve's rim beside the blocks) pushes her sideways as she walks along it (carvewalk:
        // 0.24 on foot, 0.71 as the ball, where one big polygon pushes nothing). Each flat region of axis-aligned rectangles
        // with the same plane and collision paint (texture, surface, grip) is laid out again as few big rectangles: the
        // greedy rows or columns, whichever cuts less edge, and only when that cuts less than the strips did. Faces that
        // aren't a rectangle's two halves (turned solids, trimmed pieces), and faces eligible says no to (volume boxes over
        // them), keep their own polygons. The area covered is the same, so how far anything is from the floor doesn't change
        public static List<BlockMesher.Tri> Regrid(List<BlockMesher.Tri> tris, int closed, Func<BlockMesher.Tri, bool> eligible,
            out int kept, out int before, out int after)
        {
            kept = closed; before = 0; after = 0;
            var groups = new Dictionary<(int Axis, int Sign, long D, int Tex, byte Surf, byte Grip), List<int>>();
            for (int i = 0; i < closed; i++)
            {
                BlockMesher.Tri t = tris[i];
                Vector3 n = t.Normal;
                int axis = MathF.Abs(n.X) > 0.99999f ? 0 : MathF.Abs(n.Y) > 0.99999f ? 1 : MathF.Abs(n.Z) > 0.99999f ? 2 : -1;
                if (axis < 0) continue;
                float d = t.A[axis];
                if (MathF.Abs(t.B[axis] - d) > 1e-4f || MathF.Abs(t.C[axis] - d) > 1e-4f || !eligible(t)) continue;
                var key = (axis, n[axis] > 0 ? 1 : -1, (long)MathF.Round(d * 4096), t.Tex, t.Surf, t.Grip);
                if (!groups.TryGetValue(key, out List<int>? list)) groups[key] = list = new List<int>();
                list.Add(i);
            }
            var replaced = new HashSet<int>();
            var added = new List<BlockMesher.Tri>();
            foreach (((int axis, int sign, long _, int _, byte _, byte _), List<int> group) in groups)
            {
                if (group.Count < 4) continue;
                int ua = (axis + 1) % 3, va = (axis + 2) % 3;
                static long W(float f) => (long)MathF.Round(f * 4096);
                // the rectangles: two right triangles with the same box and between them all four of its corners
                var halves = new Dictionary<(long, long, long, long), List<int>>();
                foreach (int i in group)
                {
                    BlockMesher.Tri t = tris[i];
                    long u0 = Math.Min(W(t.A[ua]), Math.Min(W(t.B[ua]), W(t.C[ua]))), u1 = Math.Max(W(t.A[ua]), Math.Max(W(t.B[ua]), W(t.C[ua])));
                    long v0 = Math.Min(W(t.A[va]), Math.Min(W(t.B[va]), W(t.C[va]))), v1 = Math.Max(W(t.A[va]), Math.Max(W(t.B[va]), W(t.C[va])));
                    if (u1 <= u0 || v1 <= v0) continue;
                    bool Corner(Vector3 p) => (W(p[ua]) == u0 || W(p[ua]) == u1) && (W(p[va]) == v0 || W(p[va]) == v1);
                    if (!Corner(t.A) || !Corner(t.B) || !Corner(t.C)) continue;
                    var box = (u0, u1, v0, v1);
                    if (!halves.TryGetValue(box, out List<int>? h)) halves[box] = h = new List<int>();
                    h.Add(i);
                }
                var rects = new List<(long U0, long U1, long V0, long V1)>();
                var members = new List<int>();
                foreach (((long, long, long, long) box, List<int> h) in halves)
                {
                    if (h.Count != 2) continue;
                    var corners = new HashSet<(long, long)>();
                    foreach (int i in h)
                        foreach (Vector3 p in new[] { tris[i].A, tris[i].B, tris[i].C }) corners.Add((W(p[ua]), W(p[va])));
                    if (corners.Count != 4) continue;
                    rects.Add(box);
                    members.AddRange(h);
                }
                if (rects.Count < 2) continue;
                long[] us = rects.SelectMany(r => new[] { r.U0, r.U1 }).Distinct().OrderBy(x => x).ToArray();
                long[] vs = rects.SelectMany(r => new[] { r.V0, r.V1 }).Distinct().OrderBy(x => x).ToArray();
                int nu = us.Length - 1, nv = vs.Length - 1;
                if ((long)nu * nv > 4_000_000) continue;
                var cover = new bool[nu, nv];
                foreach ((long u0, long u1, long v0, long v1) in rects)
                {
                    int iu0 = Array.BinarySearch(us, u0), iu1 = Array.BinarySearch(us, u1), iv0 = Array.BinarySearch(vs, v0), iv1 = Array.BinarySearch(vs, v1);
                    for (int x = iu0; x < iu1; x++)
                        for (int y = iv0; y < iv1; y++) cover[x, y] = true;
                }
                List<(int, int, int, int)> rows = Greedy(cover, nu, nv, rowsFirst: true), cols = Greedy(cover, nu, nv, rowsFirst: false);
                double Edge(IEnumerable<(long, long, long, long)> rs) => rs.Sum(r => 2.0 * (r.Item2 - r.Item1 + r.Item4 - r.Item3));
                IEnumerable<(long, long, long, long)> Real(List<(int X0, int X1, int Y0, int Y1)> g) => g.Select(r => (us[r.X0], us[r.X1], vs[r.Y0], vs[r.Y1]));
                List<(int, int, int, int)> best = Edge(Real(rows)) <= Edge(Real(cols)) ? rows : cols;
                if (Edge(Real(best)) >= Edge(rects) - 1e-6) continue;
                before += rects.Count;
                after += best.Count;
                BlockMesher.Tri t0 = tris[members[0]];
                bool flip = Vector3.Dot(Vector3.Cross(t0.B - t0.A, t0.C - t0.A), t0.Normal) < 0;
                float d0 = t0.A[axis];
                Vector3 P(long u, long v)
                {
                    var p = new Vector3();
                    p[axis] = d0;
                    p[ua] = u / 4096f;
                    p[va] = v / 4096f;
                    return p;
                }
                foreach ((long u0, long u1, long v0, long v1) in Real(best))
                {
                    Vector3 a = P(u0, v0), b = P(u1, v0), c = P(u1, v1), e = P(u0, v1);
                    foreach ((Vector3 x, Vector3 y, Vector3 z) in new[] { (a, b, c), (a, c, e) })
                    {
                        (Vector3 q, Vector3 r) = (y, z);
                        if ((Vector3.Dot(Vector3.Cross(q - x, r - x), t0.Normal) < 0) != flip) (q, r) = (r, q);
                        added.Add(new BlockMesher.Tri(t0, x, q, r, t0.UvA, t0.UvA, t0.UvA, t0.ColorA, t0.ColorA, t0.ColorA));
                    }
                }
                foreach (int i in members) replaced.Add(i);
            }
            if (replaced.Count == 0) return tris;
            var output = new List<BlockMesher.Tri>(tris.Count);
            for (int i = 0; i < closed; i++)
                if (!replaced.Contains(i)) output.Add(tris[i]);
            output.AddRange(added);
            kept = output.Count;
            for (int i = closed; i < tris.Count; i++) output.Add(tris[i]);
            return output;
        }

        // the covered cells as rectangles: each one from the first free cell, as long as it goes along x (rows) or y
        // (columns), then as far the other way as the whole run stays free
        static List<(int X0, int X1, int Y0, int Y1)> Greedy(bool[,] cover, int nx, int ny, bool rowsFirst)
        {
            var used = new bool[nx, ny];
            var output = new List<(int, int, int, int)>();
            bool Free(int x, int y) => cover[x, y] && !used[x, y];
            int na = rowsFirst ? ny : nx, nb = rowsFirst ? nx : ny;
            bool F(int a, int b) => rowsFirst ? Free(b, a) : Free(a, b);
            for (int a = 0; a < na; a++)
            {
                for (int b = 0; b < nb; b++)
                {
                    if (!F(a, b)) continue;
                    int b1 = b + 1;
                    while (b1 < nb && F(a, b1)) b1++;
                    int a1 = a + 1;
                    while (a1 < na)
                    {
                        bool whole = true;
                        for (int k = b; k < b1 && whole; k++) whole = F(a1, k);
                        if (!whole) break;
                        a1++;
                    }
                    for (int i = a; i < a1; i++)
                        for (int k = b; k < b1; k++)
                        {
                            if (rowsFirst) used[k, i] = true;
                            else used[i, k] = true;
                        }
                    output.Add(rowsFirst ? (b, b1, a, a1) : (a, a1, b, b1));
                }
            }
            return output;
        }

        static Vector3d Normal(in BlockMesher.Tri t)
        {
            Vector3d n = (Vector3d)t.Normal;
            double len = n.Length;
            return len < 1e-9 ? Vector3d.Zero : n / len;
        }

        static (int, int, int, int) Key(Vector3d n, double d) =>
            ((int)Math.Round(n.X * 64), (int)Math.Round(n.Y * 64), (int)Math.Round(n.Z * 64), (int)Math.Round(d * 16));

        static Vector2d Flat(Vector3 v, int axis) => axis switch { 0 => new Vector2d(v.Y, v.Z), 1 => new Vector2d(v.Z, v.X), _ => new Vector2d(v.X, v.Y) };

        // back onto the face's own plane
        static Vector3 Lift(Vector2d f, int axis, Vector4d p)
        {
            switch (axis)
            {
            case 0: return new Vector3((float)((p.W - p.Y * f.X - p.Z * f.Y) / p.X), (float)f.X, (float)f.Y);
            case 1: return new Vector3((float)f.Y, (float)((p.W - p.Z * f.X - p.X * f.Y) / p.Y), (float)f.X);
            default: return new Vector3((float)f.X, (float)f.Y, (float)((p.W - p.X * f.X - p.Y * f.Y) / p.Z));
            }
        }

        static double Area(List<Vector2d> poly)
        {
            double s = 0;
            for (int i = 0; i < poly.Count; i++)
            {
                Vector2d a = poly[i], b = poly[(i + 1) % poly.Count];
                s += a.X * b.Y - a.Y * b.X;
            }
            return s / 2;
        }

        static List<Vector2d> Ccw(List<Vector2d> poly)
        {
            if (Area(poly) < 0) poly.Reverse();
            return poly;
        }

        static bool BoxesMeet(List<Vector2d> a, List<Vector2d> b)
        {
            (Vector2d alo, Vector2d ahi) = Box(a);
            (Vector2d blo, Vector2d bhi) = Box(b);
            return alo.X < bhi.X && blo.X < ahi.X && alo.Y < bhi.Y && blo.Y < ahi.Y;
        }

        static (Vector2d, Vector2d) Box(List<Vector2d> poly)
        {
            Vector2d lo = poly[0], hi = poly[0];
            foreach (Vector2d v in poly) { lo = Vector2d.ComponentMin(lo, v); hi = Vector2d.ComponentMax(hi, v); }
            return (lo, hi);
        }

        // convex poly minus convex cover (both counter-clockwise): the convex pieces outside cover, or poly itself (the same
        // list) when they don't overlap
        static List<List<Vector2d>> Subtract(List<Vector2d> poly, List<Vector2d> cover)
        {
            var pieces = new List<List<Vector2d>>();
            List<Vector2d> inside = poly;
            for (int e = 0; e < cover.Count; e++)
            {
                Vector2d a = cover[e], b = cover[(e + 1) % cover.Count];
                List<Vector2d> outside = Clip(inside, a, b, keepLeft: false);
                List<Vector2d> rest = Clip(inside, a, b, keepLeft: true);
                if (outside.Count >= 3 && Area(outside) >= MinArea / 16) pieces.Add(outside);
                inside = rest;
                if (inside.Count < 3 || Area(inside) < MinArea / 16) return pieces.Count == 1 && Area(pieces[0]) > Area(poly) - MinArea / 16
                    ? new List<List<Vector2d>> { poly } : pieces;
            }
            // what's left inside every edge is the covered part
            return pieces;
        }

        // the part of poly on one side of the line a -> b (left = counter-clockwise inside)
        static List<Vector2d> Clip(List<Vector2d> poly, Vector2d a, Vector2d b, bool keepLeft)
        {
            Vector2d dir = b - a;
            double len = dir.Length;
            var output = new List<Vector2d>(poly.Count + 1);
            if (len < 1e-12) return keepLeft ? new List<Vector2d>(poly) : output;
            double Side(Vector2d p)
            {
                double s = (dir.X * (p.Y - a.Y) - dir.Y * (p.X - a.X)) / len;
                if (Math.Abs(s) < 1e-7) s = 0;
                return keepLeft ? s : -s;
            }
            for (int i = 0; i < poly.Count; i++)
            {
                Vector2d p = poly[i], q = poly[(i + 1) % poly.Count];
                double sp = Side(p), sq = Side(q);
                if (sp >= 0) output.Add(p);
                if ((sp > 0 && sq < 0) || (sp < 0 && sq > 0)) output.Add(p + (q - p) * (sp / (sp - sq)));
            }
            return output;
        }
    }
}
