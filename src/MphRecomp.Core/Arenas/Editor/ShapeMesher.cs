using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using Tri = MphRecomp.Arenas.Editor.BlockMesher.Tri;

namespace MphRecomp.Arenas.Editor
{
    // MAP MAKER Q5 SHAPES (docs/MAP_EDITOR.md 4b): shape markers -> triangles, the same Tri the blocks give, so the compiler
    // draws, lights and collides them like block faces. Each preset is a prism: a 2D profile (convex pieces for its caps and
    // the outline loop for its sides) pushed out along one axis, in a unit box (X and Z -0.5..0.5, Y 0..1) that the marker
    // scales by SX SY SZ, turns by Roll, Pitch, Yaw about the bottom middle and moves to X Y Z.
    //   wedge:    a right triangle in Z/Y (high at +Z), across X
    //   cylinder: a Segments-sided polygon in X/Z, up Y
    //   arch:     a wall in X/Y with a half-oval doorway out of its bottom (Segments pieces round it), through Z
    //   stairs:   Segments steps in Z/Y climbing toward +Z, across X
    // Shape triangles carry Min = (-1, -1, -1) and Size = the marker's index in the list, so nothing takes them for a leaf.
    public static class ShapeMesher
    {
        public static readonly Vector3i ShapeMin = new(-1, -1, -1);
        const float ArchHalfWidth = 0.3f, ArchHeight = 0.75f;   // the doorway, in the unit box

        public static List<Tri> Build(IReadOnlyList<MapMarker> markers, TextureLibrary? textures)
        {
            var tris = new List<Tri>();
            for (int i = 0; i < markers.Count; i++)
            {
                if (markers[i].Kind == MapMarker.Shape) Add(tris, markers[i], i, textures);
            }
            return tris;
        }

        // one shape's triangles (index = its place in the marker list, kept in Tri.Size)
        public static void Add(List<Tri> tris, MapMarker m, int index, TextureLibrary? textures)
        {
            if (m.ItemType == MapMarker.ShapeSolid)
            {
                SolidMesher.Add(tris, m, index, textures);   // brush tools B1: a free solid's own faces
                return;
            }
            if (m.SX <= 0 || m.SY <= 0 || m.SZ <= 0) return;
            var unit = new List<(Vector3 A, Vector3 B, Vector3 C)>();
            int n = m.ShapeSegmentCount();
            switch (m.ItemType)
            {
            case MapMarker.ShapeCylinder: Cylinder(unit, n); break;
            case MapMarker.ShapeArch: Arch(unit, n); break;
            case MapMarker.ShapeStairs: Stairs(unit, n); break;
            default: Wedge(unit); break;
            }
            Quaternion turn = Turn(m);
            var size = new Vector3(m.SX, m.SY, m.SZ);
            var at = new Vector3(m.X, m.Y, m.Z);
            foreach ((Vector3 ua, Vector3 ub, Vector3 uc) in unit)
            {
                Vector3 a = Vector3.Transform(Bent(m, ua) * size, turn) + at, b = Vector3.Transform(Bent(m, ub) * size, turn) + at,
                    c = Vector3.Transform(Bent(m, uc) * size, turn) + at;
                Emit(tris, a, b, c, index, textures, m.Tex, m.Surf, m.Grip);
            }
        }

        // one world triangle of shape `index` (tex 0 = automatic by its facing), the way every shape face is made
        // tile / nudge: a free solid face's own (SolidFace.Tile / Uv, B4), drawn the block way; 0 = none
        internal static void Emit(List<Tri> tris, Vector3 a, Vector3 b, Vector3 c, int index, TextureLibrary? textures, int tex, int surfI, int gripI,
            int tile = 0, int nudge = 0)
        {
            Vector3 nrm = Vector3.Cross(b - a, c - a);
            if (nrm.LengthSquared < 1e-10f) return;
            nrm.Normalize();
            Vector3 abs = new(MathF.Abs(nrm.X), MathF.Abs(nrm.Y), MathF.Abs(nrm.Z));
            int axis = abs.Y >= abs.X && abs.Y >= abs.Z ? 1 : abs.X >= abs.Z ? 0 : 2;
            int side = nrm[axis] > 0 ? 1 : 0;
            TextureLibrary.Entry? entry = textures?.Get(tex != 0 ? tex : TextureLibrary.AutoFor(nrm));
            byte surf = (byte)surfI, grip = (byte)gripI;
            if (entry == null)
            {
                tris.Add(new Tri(a, b, c, nrm, BlockMesher.Shade(nrm, (a + b + c) / 3), ShapeMin, index, axis, side, surf: surf, grip: grip));
                return;
            }
            tris.Add(new Tri(a, b, c, nrm, new Vector3(BlockMesher.Light(nrm)), ShapeMin, index, axis, side, entry.Id,
                BlockMesher.Uv(a, axis, entry, tile, nudge), BlockMesher.Uv(b, axis, entry, tile, nudge), BlockMesher.Uv(c, axis, entry, tile, nudge), surf, grip));
        }

        // roll (about Z) first, then pitch (about X), then yaw (about Y)
        public static Quaternion Turn(MapMarker m) =>
            Quaternion.FromAxisAngle(Vector3.UnitY, m.Yaw) * Quaternion.FromAxisAngle(Vector3.UnitX, m.Pitch) * Quaternion.FromAxisAngle(Vector3.UnitZ, m.Roll);

        // unit box corner k (X high when k & 1, Y when k & 2, Z when k & 4), with its bend
        public static Vector3 Corner(MapMarker m, int k)
        {
            var u = new Vector3((k & 1) == 0 ? -0.5f : 0.5f, (k & 2) == 0 ? 0 : 1, (k & 4) == 0 ? -0.5f : 0.5f);
            float[]? b = m.Bend;
            return b == null || b.Length < 24 ? u : u + new Vector3(b[k * 3], b[k * 3 + 1], b[k * 3 + 2]);
        }

        // a unit box point moved by the shape's corner bends (each corner's offset blended through the box), so a bent edge
        // drags the faces meeting at it and everything between follows smoothly
        public static Vector3 Bent(MapMarker m, Vector3 u)
        {
            float[]? b = m.Bend;
            if (b == null || b.Length < 24) return u;
            float wx = u.X + 0.5f, wy = u.Y, wz = u.Z + 0.5f;
            Vector3 off = Vector3.Zero;
            for (int k = 0; k < 8; k++)
            {
                float w = ((k & 1) != 0 ? wx : 1 - wx) * ((k & 2) != 0 ? wy : 1 - wy) * ((k & 4) != 0 ? wz : 1 - wz);
                off += w * new Vector3(b[k * 3], b[k * 3 + 1], b[k * 3 + 2]);
            }
            return u + off;
        }

        // the shape's corners in the world (the editor's outline, picking box and checks)
        public static (Vector3 Min, Vector3 Max) Bounds(MapMarker m)
        {
            Quaternion turn = Turn(m);
            Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
            for (int k = 0; k < 8; k++)
            {
                Vector3 p = Vector3.Transform(Corner(m, k) * new Vector3(m.SX, m.SY, m.SZ), turn) + new Vector3(m.X, m.Y, m.Z);
                lo = Vector3.ComponentMin(lo, p);
                hi = Vector3.ComponentMax(hi, p);
            }
            return (lo, hi);
        }

        static void Wedge(List<(Vector3, Vector3, Vector3)> o)
        {
            var tri = new List<Vector2> { new(-0.5f, 0), new(0.5f, 0), new(0.5f, 1) };
            Prism(o, new() { tri }, tri, AcrossX);
        }

        static void Cylinder(List<(Vector3, Vector3, Vector3)> o, int n)
        {
            var ring = new List<Vector2>();
            for (int k = 0; k < n; k++)
            {
                // a flat side faces -Z when the count allows it (a square cylinder is a box)
                float t = MathF.Tau * (k + 0.5f) / n - MathF.PI / 2;
                ring.Add(new Vector2(0.5f * MathF.Cos(t), 0.5f * MathF.Sin(t)));
            }
            Prism(o, new() { ring }, ring, UpY);
        }

        static void Arch(List<(Vector3, Vector3, Vector3)> o, int n)
        {
            // the doorway's edge (right foot round to the left foot) and the wall's outside walked the same way, 3 units of
            // perimeter (right side, top, left side) shared out evenly; the box corners go in the pieces they fall in
            var inner = new Vector2[n + 1];
            var outer = new Vector2[n + 1];
            for (int k = 0; k <= n; k++)
            {
                float t = MathF.PI * k / n;
                inner[k] = new Vector2(ArchHalfWidth * MathF.Cos(t), ArchHeight * MathF.Sin(t));
                outer[k] = Perimeter(3f * k / n);
            }
            var pieces = new List<List<Vector2>>();
            for (int k = 0; k < n; k++)
            {
                var piece = new List<Vector2> { inner[k], outer[k] };
                float t0 = 3f * k / n, t1 = 3f * (k + 1) / n;
                if (t0 < 1 && t1 > 1) piece.Add(new Vector2(0.5f, 1));
                if (t0 < 2 && t1 > 2) piece.Add(new Vector2(-0.5f, 1));
                piece.Add(outer[k + 1]);
                piece.Add(inner[k + 1]);
                pieces.Add(piece);
            }
            // the outline: up the right side, across the top, down the left, then in under the doorway and back
            var loop = new List<Vector2> { new(0.5f, 0), new(0.5f, 1), new(-0.5f, 1), new(-0.5f, 0) };
            for (int k = n; k >= 0; k--) loop.Add(inner[k]);
            Prism(o, pieces, loop, ThroughZ);
        }

        // a point t (0..3) along the wall's outside: up the right side, across the top, down the left side
        static Vector2 Perimeter(float t) =>
            t <= 1 ? new Vector2(0.5f, t) : t <= 2 ? new Vector2(0.5f - (t - 1), 1) : new Vector2(-0.5f, 1 - (t - 2));

        static void Stairs(List<(Vector3, Vector3, Vector3)> o, int n)
        {
            var columns = new List<List<Vector2>>();
            var loop = new List<Vector2> { new(0.5f, 0), new(0.5f, 1) };
            for (int k = n - 1; k >= 0; k--)
            {
                float z0 = -0.5f + (float)k / n, z1 = -0.5f + (float)(k + 1) / n, y = (float)(k + 1) / n;
                columns.Add(new() { new(z0, 0), new(z1, 0), new(z1, y), new(z0, y) });
                if (k < n - 1) loop.Add(new Vector2(z1, y));
                loop.Add(new Vector2(z0, y));
            }
            loop.Add(new Vector2(-0.5f, 0));
            Prism(o, columns, loop, AcrossX);
        }

        // a profile (u, v) pushed out along w = 0..1, into the unit box
        delegate Vector3 Map(float u, float v, float w);
        static readonly Map AcrossX = (u, v, w) => new Vector3(w - 0.5f, v, u);
        static readonly Map UpY = (u, v, w) => new Vector3(u, w, v);
        static readonly Map ThroughZ = (u, v, w) => new Vector3(u, v, w - 0.5f);

        // caps: convex pieces, drawn at both ends; loop: the profile's outline, one quad per edge round the sides
        static void Prism(List<(Vector3, Vector3, Vector3)> o, List<List<Vector2>> caps, List<Vector2> loop, Map map)
        {
            Vector3 endOut = map(0, 0, 1) - map(0, 0, 0);
            foreach (List<Vector2> cap in caps)
            {
                var near = new List<Vector3>();
                var far = new List<Vector3>();
                foreach (Vector2 p in cap)
                {
                    near.Add(map(p.X, p.Y, 0));
                    far.Add(map(p.X, p.Y, 1));
                }
                Poly(o, near, -endOut);
                Poly(o, far, endOut);
            }
            float area = 0;
            for (int k = 0; k < loop.Count; k++)
            {
                Vector2 p = loop[k], q = loop[(k + 1) % loop.Count];
                area += p.X * q.Y - q.X * p.Y;
            }
            float turn = area > 0 ? 1 : -1;   // the outline's way round: walking it anticlockwise, the outside is on the right
            for (int k = 0; k < loop.Count; k++)
            {
                Vector2 p = loop[k], q = loop[(k + 1) % loop.Count];
                if ((q - p).LengthSquared < 1e-10f) continue;
                Vector2 out2 = new Vector2(q.Y - p.Y, p.X - q.X) * turn;
                Vector3 outward = map(out2.X, out2.Y, 0) - map(0, 0, 0);
                Poly(o, new() { map(p.X, p.Y, 0), map(q.X, q.Y, 0), map(q.X, q.Y, 1), map(p.X, p.Y, 1) }, outward);
            }
        }

        // a flat convex polygon as a fan, wound to face outward
        static void Poly(List<(Vector3, Vector3, Vector3)> o, List<Vector3> pts, Vector3 outward)
        {
            for (int k = 1; k + 1 < pts.Count; k++)
            {
                Vector3 a = pts[0], b = pts[k], c = pts[k + 1];
                Vector3 n = Vector3.Cross(b - a, c - a);
                if (n.LengthSquared < 1e-12f) continue;
                o.Add(Vector3.Dot(n, outward) >= 0 ? (a, b, c) : (a, c, b));
            }
        }
    }
}
