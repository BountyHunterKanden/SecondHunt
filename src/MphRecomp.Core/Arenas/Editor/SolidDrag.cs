using System;
using System.Collections.Generic;
using System.Linq;
using OpenTK.Mathematics;

namespace MphRecomp.Arenas.Editor
{
    // MAP MAKER brush tools B2 "free corners" (docs/MAP_EDITOR.md 4c, owner 2026-11-26): a free solid's corner, edge or face
    // dragged. All in the solid's own frame (the editor turns world drags into it).
    // - A face moves its plane (the faces round it keep theirs, so they stretch or shrink: Hammer's face drag); refused like
    //   the wheel's face push (SolidPushRefused): every face must still bound it, and it keeps SolidMesher.MinThick.
    // - A corner or an edge moves its corners; the solid becomes the convex hull of the corners again, so a face that is no
    //   longer flat splits into flat ones (a box's top with one corner raised is two triangles). It must stay convex (owner
    //   2026-11-26 [20691a0e] "Refuse it"): a move that would bend it inward (a moved corner no longer a corner of the hull)
    //   or swallow another corner is refused, as is one that leaves it flat, thinner than MinThick or with more than
    //   SolidMesher.FacesMax faces. A corner moved exactly onto another merges with it (a box's top edge dragged down onto
    //   the bottom one makes a wedge).
    // - Each face of the result keeps the paint (texture, surface, grip) of the old face it grew from: the one sharing the
    //   most corners, facing the same way.
    public static class SolidDrag
    {
        public const double Same = 1e-3;      // corners closer than this are one corner
        const double OnPlane = 2e-5;          // how near a plane a corner may be and still be on it
        const double Exact = 1e-4;            // how near a kept drag's corner must be to where it was dragged
        public const int CornersMax = 64;

        // a solid's corners, edges (corner index pairs, low first) and faces (the face's index in the list and its corners
        // in order round it, counter-clockwise seen from outside)
        public sealed class Topo
        {
            public readonly List<Vector3d> Corners = new();
            public readonly List<(int A, int B)> Edges = new();
            public readonly List<(int Face, List<int> Loop)> Faces = new();
        }

        public static Topo? Topology(IReadOnlyList<SolidFace> faces)
        {
            if (!SolidMesher.Valid(faces, out var polys)) return null;
            var t = new Topo();
            var edges = new HashSet<(int, int)>();
            foreach ((List<Vector3d> poly, int f) in polys)
            {
                var loop = new List<int>();
                foreach (Vector3d p in poly)
                {
                    int k = t.Corners.FindIndex(c => (c - p).Length < Same);
                    if (k < 0)
                    {
                        k = t.Corners.Count;
                        t.Corners.Add(p);
                    }
                    if (loop.Count == 0 || loop[^1] != k) loop.Add(k);
                }
                if (loop.Count > 1 && loop[0] == loop[^1]) loop.RemoveAt(loop.Count - 1);
                if (loop.Count < 3) continue;
                t.Faces.Add((f, loop));
                for (int q = 0; q < loop.Count; q++)
                {
                    int a = loop[q], b = loop[(q + 1) % loop.Count];
                    if (edges.Add((Math.Min(a, b), Math.Max(a, b)))) t.Edges.Add((Math.Min(a, b), Math.Max(a, b)));
                }
            }
            return t;
        }

        // ---- a face moves its plane ----

        // face fi's plane moved by `offset` (any direction; only the part along its normal matters)
        public static List<SolidFace>? MoveFace(IReadOnlyList<SolidFace> faces, int fi, Vector3d offset, out string? why)
        {
            List<SolidFace> moved = faces.Select(f => f.Clone()).ToList();
            SolidFace f = moved[fi];
            for (int q = 0; q < 3; q++)
            {
                f.P[q * 3] += (float)offset.X; f.P[q * 3 + 1] += (float)offset.Y; f.P[q * 3 + 2] += (float)offset.Z;
            }
            why = PushRefused(moved, fi);
            return why == null ? moved : null;
        }

        // why these faces (face fi just moved) are no good, or null: every face must still bound it, and it must keep
        // SolidMesher.MinThick across every face (B1's face push, the wheel)
        public static string? PushRefused(List<SolidFace> faces, int fi)
        {
            if (!SolidMesher.Valid(faces, out var polys)) return "that would push the face through the other side";
            if (!polys.Any(p => p.Face == fi)) return "that would push the face out of the solid";
            if (polys.Count < faces.Count) return "that would close off another face (push it back first, or slice)";
            return Thin(faces, SolidMesher.Corners(polys).ToList());
        }

        static string? Thin(IReadOnlyList<SolidFace> faces, List<Vector3d> corners)
        {
            foreach (SolidFace f in faces)
            {
                (Vector3d n, double d) = SolidMesher.Plane(f);
                double deep = corners.Max(c => d - Vector3d.Dot(n, c));
                if (deep < SolidMesher.MinThick - 1e-4) return $"it would be thinner than {SolidMesher.MinThick} there";
            }
            return null;
        }

        // ---- corners move, the solid is their hull again ----

        // the corners `moved` (indices into t.Corners) moved by delta: the new faces, or null and why
        public static List<SolidFace>? MoveCorners(IReadOnlyList<SolidFace> faces, Topo t, IReadOnlyCollection<int> moved, Vector3d delta, out string? why)
        {
            why = null;
            var pts = t.Corners.Select((c, k) => moved.Contains(k) ? c + delta : c).ToList();
            // corners that land on each other are one (the merge); each unique point remembers the old corners in it
            var uniq = new List<Vector3d>();
            var from = new List<List<int>>();
            for (int k = 0; k < pts.Count; k++)
            {
                int u = uniq.FindIndex(p => (p - pts[k]).Length < Same);
                if (u < 0)
                {
                    uniq.Add(pts[k]);
                    from.Add(new List<int> { k });
                }
                else from[u].Add(k);
            }
            if (uniq.Count > CornersMax)
            {
                why = $"a solid has at most {CornersMax} corners";
                return null;
            }
            List<(Vector3d N, double D, List<int> On)>? hull = Hull(uniq);
            if (hull == null || hull.Count < 4)
            {
                why = "that would flatten it";
                return null;
            }
            // every corner must still be a corner of the hull: not inside it, not on a face or along an edge
            for (int u = 0; u < uniq.Count; u++)
            {
                if (IsCorner(hull, u)) continue;
                why = from[u].Any(moved.Contains)
                    ? "that would bend it inward (a free solid stays convex: slice it first and drag the pieces)"
                    : "that would swallow another corner (move it less far, or right onto that corner to merge them)";
                return null;
            }
            if (hull.Count > SolidMesher.FacesMax)
            {
                why = $"that would give it more than {SolidMesher.FacesMax} faces";
                return null;
            }
            // the old faces' corners and normals, for the paint
            var oldCorners = new Dictionary<int, HashSet<int>>();
            foreach ((int f, List<int> loop) in t.Faces) oldCorners[f] = loop.ToHashSet();
            var made = new List<(int Old, SolidFace Face)>();
            foreach ((Vector3d n, double d, List<int> on) in hull)
            {
                var olds = on.SelectMany(u => from[u]).ToHashSet();
                int best = -1;
                double bestScore = double.MinValue;
                for (int f = 0; f < faces.Count; f++)
                {
                    (Vector3d fn, _) = SolidMesher.Plane(faces[f]);
                    double dot = Vector3d.Dot(fn, n);
                    int shared = oldCorners.TryGetValue(f, out HashSet<int>? c) ? c.Count(olds.Contains) : 0;
                    double score = dot > 0.2 ? shared * 10 + dot : dot - 100;
                    if (score > bestScore) (best, bestScore) = (f, score);
                }
                SolidFace face = Spread(on.Select(u => uniq[u]).ToList(), n);
                if (best >= 0) face.PaintFrom(faces[best]);   // texture, surface, grip, and B4's tiling / nudge
                made.Add((best, face));
            }
            List<SolidFace> result = made.OrderBy(x => x.Old).Select(x => x.Face).ToList();   // stable: faces keep their order
            if (!SolidMesher.Valid(result, out var polys) || polys.Count != result.Count)
            {
                why = "that would flatten it";
                return null;
            }
            // the solid as it will be drawn must have exactly the dragged corners: one at each, no others (11-27:
            // faces meeting at a shallow angle once grew extra corners beside the real ones, and every drag after was refused)
            var got = new List<Vector3d>();
            foreach (Vector3d p in SolidMesher.Corners(polys))
            {
                if (!got.Any(g => (g - p).Length < Same)) got.Add(p);
            }
            if (got.Count != uniq.Count || uniq.Any(u => !got.Any(g => (g - u).Length < Exact)))
            {
                why = "that would make two faces meet too flat to keep its corners exact (drag a little further, or less far)";
                return null;
            }
            why = Thin(result, SolidMesher.Corners(polys).ToList());
            return why == null ? result : null;
        }

        // three points of a face, far apart (the plane stays exact in floats), wound so their normal points out along n
        static SolidFace Spread(List<Vector3d> on, Vector3d n)
        {
            Vector3d a = on[0];
            Vector3d b = on.MaxBy(p => (p - a).LengthSquared);
            Vector3d c = on.MaxBy(p => Vector3d.Cross(b - a, p - a).LengthSquared);
            return Vector3d.Dot(Vector3d.Cross(b - a, c - a), n) >= 0 ? SolidMesher.FromPoints(a, b, c) : SolidMesher.FromPoints(a, c, b);
        }

        // a corner of the hull: on at least three of its planes whose normals point three different ways
        static bool IsCorner(List<(Vector3d N, double D, List<int> On)> hull, int u)
        {
            var ns = hull.Where(h => h.On.Contains(u)).Select(h => h.N).ToList();
            for (int a = 0; a < ns.Count; a++)
            {
                for (int b = a + 1; b < ns.Count; b++)
                {
                    Vector3d ab = Vector3d.Cross(ns[a], ns[b]);
                    if (ab.Length < 1e-6) continue;
                    if (ns.Skip(b + 1).Any(c => Math.Abs(Vector3d.Dot(ab, c)) > 1e-6)) return true;
                }
            }
            return false;
        }

        // the convex hull's face planes (outward normal, distance, the points on each); null = all the points are in one
        // plane. Few points (a solid's corners), so every three are tried: a plane through three points with every other
        // point behind it is a face; planes are told apart by the points on them
        public static List<(Vector3d N, double D, List<int> On)>? Hull(List<Vector3d> pts)
        {
            var found = new Dictionary<string, (Vector3d N, double D, List<int> On)>();
            double size = 1;
            foreach (Vector3d p in pts) size = Math.Max(size, Math.Max(Math.Abs(p.X), Math.Max(Math.Abs(p.Y), Math.Abs(p.Z))));
            double eps = OnPlane * size;
            int n = pts.Count;
            for (int i = 0; i < n; i++)
            {
                for (int j = i + 1; j < n; j++)
                {
                    for (int k = j + 1; k < n; k++)
                    {
                        Vector3d nn = Vector3d.Cross(pts[j] - pts[i], pts[k] - pts[i]);
                        double len = nn.Length;
                        if (len < 1e-9 * size * size) continue;
                        nn /= len;
                        double d = Vector3d.Dot(nn, pts[i]);
                        int ahead = 0, behind = 0;
                        var on = new List<int>();
                        for (int q = 0; q < n; q++)
                        {
                            double s = Vector3d.Dot(nn, pts[q]) - d;
                            if (s > eps) ahead++;
                            else if (s < -eps) behind++;
                            else on.Add(q);
                        }
                        if (ahead > 0 && behind > 0) continue;
                        if (ahead == 0 && behind == 0) return null;   // everything in one plane
                        if (ahead > 0)
                        {
                            nn = -nn;
                            d = -d;
                        }
                        string key = string.Join(",", on);
                        if (!found.ContainsKey(key)) found[key] = (nn, d, on);
                    }
                }
            }
            // the key (the points on it) keeps one plane per face; a plane through three of a face's points nearly in line
            // can come out slightly tilted with only some of the face's points on it: dropped when another face holds them all
            List<(Vector3d N, double D, List<int> On)> all = found.Values.ToList();
            return all.Where(h => !all.Any(o => o.On.Count > h.On.Count && Vector3d.Dot(o.N, h.N) > 0.999 && h.On.All(o.On.Contains))).ToList();
        }
    }
}
