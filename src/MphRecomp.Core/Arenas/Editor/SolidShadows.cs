using System;
using System.Collections.Generic;
using OpenTK.Mathematics;

namespace MphRecomp.Arenas.Editor
{
    // MAP MAKER baked light (docs/MAP_EDITOR.md 4c "Plan: free solids cast baked shadows", owner build GO 2026-11-28: "the
    // FULL plan: free solids plus wedges and cylinders" on the condition "the shadows must look the same as vanilla
    // shadows"). The free solids (carved pieces and B4's converted rims included), wedges and cylinders shade the baked
    // corner colours the same way the blocks do: MapLighting.Shadowed asks these pieces first, then runs the block march
    // unchanged. Each piece is convex, kept as its world planes and a world box, and a ray is clipped exactly against it
    // (the stretch of the ray inside every plane), so a wall 0.02 thick shades as fully as one a block thick, where a march
    // in fifths of a unit would step over it. Arches and stairs (not convex), bent shapes, elements and imported meshes cast
    // nothing, as before.
    //
    // A ray that lies exactly in a face's plane (a sun straight down the seam between two pieces, or a piece and a block)
    // is inside the piece when the face looks toward -x (else -y, else -z) and outside when it looks the other way: the
    // same half-open rule as a block cell [lo, hi), so a seam shared by two pieces (whose faces there look opposite ways)
    // belongs to exactly one of them and lets no line of light through.
    public sealed class SolidShadows
    {
        // a convex piece: its planes (outward normal, d: inside is n . p < d; Own: a ray in this plane counts as inside)
        readonly record struct Piece(Vector3[] N, float[] D, bool[] Own, Vector3 Lo, Vector3 Hi);

        // the box tree over the pieces: a leaf holds Count pieces from First, a branch its two children at First, First + 1
        readonly record struct Node(Vector3 Lo, Vector3 Hi, int First, int Count);

        const float OnPlane = 1e-5f;   // a ray this close to a plane, along it, lies in it
        const float Pad = 1e-4f;       // the tree's boxes, a little loose (the planes decide)
        const int LeafMax = 4;

        readonly List<Piece> _pieces = new();
        Piece[] _sorted = Array.Empty<Piece>();
        Node[] _nodes = Array.Empty<Node>();

        public int Count => _pieces.Count;

        // the faces a shape casts with (own frame): a free solid's, a wedge's or a cylinder's; null = casts nothing
        public static IReadOnlyList<SolidFace>? FacesOf(MapMarker m)
        {
            if (m.Kind != MapMarker.Shape) return null;
            if (m.ItemType == MapMarker.ShapeSolid) return m.IsSolid ? m.Faces : null;
            if (m.ItemType is not (MapMarker.ShapeWedge or MapMarker.ShapeCylinder) || m.SX <= 0 || m.SY <= 0 || m.SZ <= 0) return null;
            // a cylinder may have up to SegmentsMax sides: its shadow takes every one (not the solids' face cap)
            return SolidMesher.FromShape(m, MapMarker.SegmentsMax + 2);
        }

        // a face in this plane owns a ray lying in it (the low side of a cell, as the blocks count it)
        public static bool Owns(Vector3 n)
        {
            if (MathF.Abs(n.X) > 1e-6f) return n.X < 0;
            if (MathF.Abs(n.Y) > 1e-6f) return n.Y < 0;
            return n.Z < 0;
        }

        // the pieces of these markers (null when none casts, so a map without them skips the test)
        public static SolidShadows? Of(IEnumerable<MapMarker> markers)
        {
            SolidShadows? s = null;
            foreach (MapMarker m in markers)
            {
                IReadOnlyList<SolidFace>? faces = FacesOf(m);
                if (faces == null) continue;
                List<(List<Vector3d> Poly, int Face)> polys = SolidMesher.Polygons(faces);
                if (polys.Count < 4) continue;
                Quaternion turn = SolidMesher.Turn(m);
                var at = new Vector3(m.X, m.Y, m.Z);
                var lo = new Vector3(float.MaxValue);
                var hi = new Vector3(float.MinValue);
                foreach ((List<Vector3d> poly, _) in polys)
                {
                    foreach (Vector3d p in poly)
                    {
                        Vector3 w = Vector3.Transform(SolidMesher.F(p), turn) + at;
                        lo = Vector3.ComponentMin(lo, w);
                        hi = Vector3.ComponentMax(hi, w);
                    }
                }
                // the planes that bound it (one per polygon's face), turned into the world
                var used = new HashSet<int>();
                var ns = new List<Vector3>();
                var ds = new List<float>();
                foreach ((_, int fi) in polys)
                {
                    if (!used.Add(fi)) continue;
                    (Vector3d n, double d) = SolidMesher.Plane(faces[fi]);
                    if (n == Vector3d.Zero) continue;
                    Vector3 wn = Vector3.Normalize(Vector3.Transform(SolidMesher.F(n), turn));
                    // a point of the plane, into the world: d = n . p there
                    Vector3 wp = Vector3.Transform(SolidMesher.F(n * d), turn) + at;
                    ns.Add(wn);
                    ds.Add(Vector3.Dot(wn, wp));
                }
                if (ns.Count < 4) continue;
                s ??= new SolidShadows();
                s._pieces.Add(new Piece(ns.ToArray(), ds.ToArray(), ns.ConvertAll(Owns).ToArray(), lo, hi));
            }
            s?.MakeTree();
            return s;
        }

        void MakeTree()
        {
            _sorted = _pieces.ToArray();
            var nodes = new List<Node> { default };
            Split(nodes, 0, 0, _sorted.Length);
            _nodes = nodes.ToArray();
        }

        void Split(List<Node> nodes, int at, int first, int count)
        {
            var lo = new Vector3(float.MaxValue);
            var hi = new Vector3(float.MinValue);
            for (int i = first; i < first + count; i++)
            {
                lo = Vector3.ComponentMin(lo, _sorted[i].Lo);
                hi = Vector3.ComponentMax(hi, _sorted[i].Hi);
            }
            lo -= new Vector3(Pad);
            hi += new Vector3(Pad);
            if (count <= LeafMax)
            {
                nodes[at] = new Node(lo, hi, first, count);
                return;
            }
            // halve along the widest spread of the pieces' middles
            var clo = new Vector3(float.MaxValue);
            var chi = new Vector3(float.MinValue);
            for (int i = first; i < first + count; i++)
            {
                Vector3 c = (_sorted[i].Lo + _sorted[i].Hi) / 2;
                clo = Vector3.ComponentMin(clo, c);
                chi = Vector3.ComponentMax(chi, c);
            }
            Vector3 spread = chi - clo;
            int axis = spread.X >= spread.Y && spread.X >= spread.Z ? 0 : spread.Y >= spread.Z ? 1 : 2;
            Array.Sort(_sorted, first, count, Comparer<Piece>.Create((a, b) => (a.Lo[axis] + a.Hi[axis]).CompareTo(b.Lo[axis] + b.Hi[axis])));
            int kids = nodes.Count;
            nodes.Add(default);
            nodes.Add(default);
            nodes[at] = new Node(lo, hi, kids, 0);
            int half = count / 2;
            Split(nodes, kids, first, half);
            Split(nodes, kids + 1, first + half, count - half);
        }

        // a piece takes in some stretch of the ray from + dir t, t in [t0, t1) (dir unit length); the clip is exact, so a
        // ray that only touches a piece (through an edge, or along a face that doesn't own it) takes nothing
        public bool Blocks(Vector3 from, Vector3 dir, float t0, float t1)
        {
            if (t1 <= t0 || _nodes.Length == 0) return false;
            Span<int> stack = stackalloc int[64];
            int top = 0;
            stack[top++] = 0;
            while (top > 0)
            {
                Node node = _nodes[stack[--top]];
                if (!Meets(node.Lo, node.Hi, from, dir, t0, t1)) continue;
                if (node.Count > 0)
                {
                    for (int i = node.First; i < node.First + node.Count; i++)
                    {
                        if (Clip(_sorted[i], from, dir, t0, t1)) return true;
                    }
                }
                else
                {
                    stack[top++] = node.First;
                    stack[top++] = node.First + 1;
                }
            }
            return false;
        }

        // the ray's stretch t0..t1 meets the box (edges included: the planes decide)
        static bool Meets(Vector3 lo, Vector3 hi, Vector3 from, Vector3 dir, float t0, float t1)
        {
            for (int a = 0; a < 3; a++)
            {
                float f = from[a], d = dir[a];
                if (MathF.Abs(d) < 1e-12f)
                {
                    if (f < lo[a] || f > hi[a]) return false;
                    continue;
                }
                float inv = 1 / d, ta = (lo[a] - f) * inv, tb = (hi[a] - f) * inv;
                if (ta > tb) (ta, tb) = (tb, ta);
                if (ta > t0) t0 = ta;
                if (tb < t1) t1 = tb;
                if (t0 > t1) return false;
            }
            return true;
        }

        static bool Clip(in Piece p, Vector3 from, Vector3 dir, float enter, float exit)
        {
            for (int i = 0; i < p.N.Length; i++)
            {
                Vector3 n = p.N[i];
                float toward = Vector3.Dot(n, dir), room = p.D[i] - Vector3.Dot(n, from);   // room > 0: from is inside this plane
                if (MathF.Abs(toward) < 1e-9f)
                {
                    // along the plane: outside it, or in it on a face that doesn't own the ray
                    if (room < -OnPlane || (room < OnPlane && !p.Own[i])) return false;
                    continue;
                }
                float t = room / toward;
                if (toward > 0) exit = MathF.Min(exit, t);
                else enter = MathF.Max(enter, t);
                if (enter >= exit) return false;
            }
            return true;
        }
    }
}
