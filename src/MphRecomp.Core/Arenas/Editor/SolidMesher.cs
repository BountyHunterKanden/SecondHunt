using System;
using System.Collections.Generic;
using System.Linq;
using OpenTK.Mathematics;
using Tri = MphRecomp.Arenas.Editor.BlockMesher.Tri;

namespace MphRecomp.Arenas.Editor
{
    // MAP MAKER brush tools B1 (docs/MAP_EDITOR.md 4c): a free solid is a convex shape kept as its faces' planes (SolidFace:
    // three points each, like a Quake brush), not tied to the grid. Its polygons come from MeshImport.BrushFaces (the
    // Quake import's planes-to-polygons), in the solid's own frame; the marker's Yaw / Pitch / Roll turn them about its X
    // Y Z (the middle of its box's bottom, kept there by Normalize, which also keeps SX SY SZ = its box, so the shape
    // code's box, outline and bounds work unchanged). Triangles go out through ShapeMesher.Emit, so a solid draws, lights,
    // collides, compiles and publishes like every other shape.
    public static class SolidMesher
    {
        public const int FacesMax = 32;          // faces one solid may have
        // the thinnest piece a slice, a drag / face push or a carve may leave. Was 0.25 (the finest grid step) to 11-27; 0.05
        // since (owner [8a1962b7] "what is wrong with being able to have a wall that thin?" -> "Yes, test it"): -mmsurvey
        // thinwall ran every hunter, on foot and boosting in alt form, into published walls 0.1 / 0.05 / 0.02 thick and Samus
        // onto floors and into a ceiling that thin, and nothing got through. It still stops near-zero slivers
        public const float MinThick = 0.05f;
        const double Eps = 1e-4;

        public static Vector3d D(Vector3 v) => new(v.X, v.Y, v.Z);
        public static Vector3 F(Vector3d v) => new((float)v.X, (float)v.Y, (float)v.Z);
        static Vector3d Pt(SolidFace f, int k) => new(f.P[k * 3], f.P[k * 3 + 1], f.P[k * 3 + 2]);

        // the face's plane: outward unit normal n and d (points p on it have n . p = d); n zero for a broken face
        public static (Vector3d N, double D) Plane(SolidFace f)
        {
            Vector3d a = Pt(f, 0), n = Vector3d.Cross(Pt(f, 1) - a, Pt(f, 2) - a);
            if (n.Length < 1e-9) return (Vector3d.Zero, 0);
            n.Normalize();
            return (n, Vector3d.Dot(n, a));
        }

        // a face on the plane through p with outward normal n; its points run along the axes when n does (exact on the grid)
        public static SolidFace FaceOn(Vector3d p, Vector3d n, int tex = 0)
        {
            n.Normalize();
            Vector3d up = Math.Abs(n.Y) < 0.9 ? Vector3d.UnitY : Vector3d.UnitX;
            Vector3d u = Vector3d.Cross(up, n).Normalized(), v = Vector3d.Cross(n, u);
            return FromPoints(p, p + u, p + v, tex);
        }

        public static SolidFace FromPoints(Vector3d a, Vector3d b, Vector3d c, int tex = 0) => new()
        {
            P = new[] { (float)a.X, (float)a.Y, (float)a.Z, (float)b.X, (float)b.Y, (float)b.Z, (float)c.X, (float)c.Y, (float)c.Z },
            Tex = tex,
        };

        // each face's polygon (own frame, wound counter-clockwise seen from outside) and the face's index; faces that
        // don't bound the solid (cut away by the others) have none.
        // The clip counts a point as on a plane within ClipEps of the solid's size, not the Quake import's 1e-3: two faces
        // meeting at a shallow angle (1.6 degrees in the 11-27 review repro) moved their shared corner by 1e-3 / sin of it
        // (0.036 there), so a dragged solid grew extra corners next to the real ones and refused every drag after (11-27
        // Points closer than that along a polygon are one.
        const double ClipEps = 1e-7;
        public static List<(List<Vector3d> Poly, int Face)> Polygons(IReadOnlyList<SolidFace> faces)
        {
            var planes = new List<(Vector3d N, double D, string Tex)>(faces.Count);
            double size = 1;
            for (int i = 0; i < faces.Count; i++)
            {
                (Vector3d n, double d) = Plane(faces[i]);
                if (n == Vector3d.Zero) continue;
                planes.Add((n, d, i.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                size = Math.Max(size, Math.Abs(d));
            }
            double eps = ClipEps * size;
            var result = new List<(List<Vector3d> Poly, int Face)>();
            foreach ((List<Vector3d> poly, string tex) in MeshImport.BrushFaces(planes, 1, eps))
            {
                var p = new List<Vector3d>(poly.Count);
                foreach (Vector3d v in poly)
                {
                    if (p.Count == 0 || (v - p[^1]).Length > eps * 10) p.Add(v);
                }
                while (p.Count > 1 && (p[0] - p[^1]).Length <= eps * 10) p.RemoveAt(p.Count - 1);
                if (p.Count >= 3) result.Add((p, int.Parse(tex, System.Globalization.CultureInfo.InvariantCulture)));
            }
            return result;
        }

        public static double Volume(List<(List<Vector3d> Poly, int Face)> polys)
        {
            double v = 0;
            foreach ((List<Vector3d> poly, _) in polys)
            {
                for (int k = 1; k + 1 < poly.Count; k++) v += Vector3d.Dot(poly[0], Vector3d.Cross(poly[k], poly[k + 1]));
            }
            return v / 6;
        }

        public static IEnumerable<Vector3d> Corners(List<(List<Vector3d> Poly, int Face)> polys) => polys.SelectMany(p => p.Poly);

        // a usable solid: closed (at least 4 faces with polygons), some volume
        public static bool Valid(IReadOnlyList<SolidFace> faces, out List<(List<Vector3d> Poly, int Face)> polys)
        {
            polys = Polygons(faces);
            return polys.Count >= 4 && Volume(polys) > MinThick * MinThick * MinThick * 0.5;
        }

        public static Quaternion Turn(MapMarker m) => ShapeMesher.Turn(m);
        public static Vector3 ToWorld(MapMarker m, Vector3 local) => Vector3.Transform(local, Turn(m)) + new Vector3(m.X, m.Y, m.Z);
        public static Vector3 ToLocal(MapMarker m, Vector3 world) => Vector3.Transform(world - new Vector3(m.X, m.Y, m.Z), Quaternion.Invert(Turn(m)));
        public static Vector3 DirToLocal(MapMarker m, Vector3 dir) => Vector3.Transform(dir, Quaternion.Invert(Turn(m)));

        // keeps only the faces that bound the solid (their order kept), moves its frame so X Y Z is the middle of its box's
        // bottom and sets SX SY SZ to the box; false = not a closed solid any more (left as it was)
        public static bool Normalize(MapMarker m)
        {
            if (m.Faces == null || !Valid(m.Faces, out var polys)) return false;
            var used = polys.Select(p => p.Face).ToHashSet();
            m.Faces = m.Faces.Where((f, i) => used.Contains(i)).ToList();
            Vector3d lo = new(double.MaxValue), hi = new(double.MinValue);
            foreach (Vector3d p in Corners(polys))
            {
                lo = Vector3d.ComponentMin(lo, p);
                hi = Vector3d.ComponentMax(hi, p);
            }
            var o = new Vector3d((lo.X + hi.X) / 2, lo.Y, (lo.Z + hi.Z) / 2);
            if (o.Length > 1e-7)
            {
                foreach (SolidFace f in m.Faces)
                {
                    for (int k = 0; k < 3; k++)
                    {
                        f.P[k * 3] = (float)(f.P[k * 3] - o.X);
                        f.P[k * 3 + 1] = (float)(f.P[k * 3 + 1] - o.Y);
                        f.P[k * 3 + 2] = (float)(f.P[k * 3 + 2] - o.Z);
                    }
                }
                Vector3 w = Vector3.Transform(F(o), Turn(m));
                m.X += w.X; m.Y += w.Y; m.Z += w.Z;
            }
            (m.SX, m.SY, m.SZ) = ((float)(hi.X - lo.X), (float)(hi.Y - lo.Y), (float)(hi.Z - lo.Z));
            m.Bend = null;
            m.Segments = 0;
            return true;
        }

        // a box of that size, the middle of its bottom at the frame's origin
        public static List<SolidFace> Box(Vector3 size)
        {
            double x = size.X / 2, y = size.Y, z = size.Z / 2;
            return new List<SolidFace>
            {
                FaceOn(new Vector3d(0, 0, 0), -Vector3d.UnitY), FaceOn(new Vector3d(0, y, 0), Vector3d.UnitY),
                FaceOn(new Vector3d(-x, 0, 0), -Vector3d.UnitX), FaceOn(new Vector3d(x, 0, 0), Vector3d.UnitX),
                FaceOn(new Vector3d(0, 0, -z), -Vector3d.UnitZ), FaceOn(new Vector3d(0, 0, z), Vector3d.UnitZ),
            };
        }

        // a wedge or a cylinder as a solid's faces (the same box and turn, so it looks the same); null for a preset that
        // isn't one convex piece (arch, stairs) or a bent shape. facesMax: a cylinder with more sides is null (the baked
        // shadows, SolidShadows, take every side a cylinder may have)
        public static List<SolidFace>? FromShape(MapMarker m, int facesMax = FacesMax)
        {
            if (m.Kind != MapMarker.Shape || m.Bend != null) return null;
            var size = new Vector3d(m.SX, m.SY, m.SZ);
            // a point inside it (a wedge's middle of the box is on its slope)
            var mid = (m.ItemType == MapMarker.ShapeWedge ? new Vector3d(0, 1.0 / 3, 1.0 / 6) : new Vector3d(0, 0.5, 0)) * size;
            var faces = new List<SolidFace>();
            void Add(Vector3d ua, Vector3d ub, Vector3d uc)
            {
                Vector3d a = ua * size, b = ub * size, c = uc * size;
                Vector3d n = Vector3d.Cross(b - a, c - a);
                faces.Add(Vector3d.Dot(n, mid - a) > 0 ? FromPoints(a, c, b) : FromPoints(a, b, c));   // wound outward
            }
            switch (m.ItemType)
            {
            case MapMarker.ShapeWedge:
                // a right triangle in Z/Y, high at +Z, across X
                Add(new(-0.5, 0, -0.5), new(0.5, 0, -0.5), new(-0.5, 0, 0.5));     // bottom
                Add(new(-0.5, 0, 0.5), new(0.5, 0, 0.5), new(-0.5, 1, 0.5));       // high end
                Add(new(-0.5, 0, -0.5), new(0.5, 0, -0.5), new(-0.5, 1, 0.5));     // slope
                Add(new(-0.5, 0, -0.5), new(-0.5, 0, 0.5), new(-0.5, 1, 0.5));     // sides
                Add(new(0.5, 0, -0.5), new(0.5, 0, 0.5), new(0.5, 1, 0.5));
                break;
            case MapMarker.ShapeCylinder:
            {
                int n = m.ShapeSegmentCount();
                if (n + 2 > facesMax) return null;
                Add(new(-0.5, 0, -0.5), new(0.5, 0, -0.5), new(-0.5, 0, 0.5));
                Add(new(-0.5, 1, -0.5), new(0.5, 1, -0.5), new(-0.5, 1, 0.5));
                for (int k = 0; k < n; k++)
                {
                    // ShapeMesher.Cylinder's ring
                    double t0 = Math.Tau * (k + 0.5) / n - Math.PI / 2, t1 = Math.Tau * (k + 1.5) / n - Math.PI / 2;
                    var p0 = new Vector3d(0.5 * Math.Cos(t0), 0, 0.5 * Math.Sin(t0));
                    var p1 = new Vector3d(0.5 * Math.Cos(t1), 0, 0.5 * Math.Sin(t1));
                    Add(p0, p1, p0 + Vector3d.UnitY);
                }
                break;
            }
            default:
                return null;
            }
            foreach (SolidFace f in faces) f.Tex = 0;
            return faces;
        }

        // the face nearest a world point on it with that world normal; -1 = none
        public static int FaceAt(MapMarker m, Vector3 world, Vector3 normal)
        {
            if (m.Faces == null) return -1;
            Vector3d p = D(ToLocal(m, world)), n = D(DirToLocal(m, normal));
            int best = -1;
            double bestGap = 0.05;
            for (int i = 0; i < m.Faces.Count; i++)
            {
                (Vector3d fn, double fd) = Plane(m.Faces[i]);
                if (Vector3d.Dot(fn, n) < 0.98) continue;
                double gap = Math.Abs(Vector3d.Dot(fn, p) - fd);
                if (gap < bestGap) (best, bestGap) = (i, gap);
            }
            return best;
        }

        // the two pieces of a cut by the plane through a, b, c (own frame; (b - a) x (c - a) points toward piece B's side
        // out of piece A). null + why: the plane misses the solid, or a piece would be thinner than MinThick, or it has too
        // many faces
        public static (List<SolidFace> A, List<SolidFace> B)? Split(IReadOnlyList<SolidFace> faces, Vector3d a, Vector3d b, Vector3d c, out string? why)
        {
            why = null;
            SolidFace cut = FromPoints(a, b, c);
            (Vector3d n, double d) = Plane(cut);
            if (n == Vector3d.Zero || !Valid(faces, out var polys))
            {
                why = "the cut has no direction (click two spots apart)";
                return null;
            }
            double lo = double.MaxValue, hi = double.MinValue;
            foreach (Vector3d p in Corners(polys))
            {
                double s = Vector3d.Dot(n, p) - d;
                lo = Math.Min(lo, s);
                hi = Math.Max(hi, s);
            }
            if (lo >= -Eps || hi <= Eps)
            {
                why = "the cut misses it";
                return null;
            }
            // (the 1e-4 as B2's PushRefused: 0.05 isn't exact in binary, and a piece exactly MinThick thick is allowed)
            if (-lo < MinThick - 1e-4 || hi < MinThick - 1e-4)
            {
                why = $"a piece would be thinner than {MinThick} (the smallest piece a slice may leave)";
                return null;
            }
            if (faces.Count + 1 > FacesMax)
            {
                why = $"a solid has at most {FacesMax} faces";
                return null;
            }
            var pa = faces.Select(f => f.Clone()).ToList();
            pa.Add(cut);
            var pb = faces.Select(f => f.Clone()).ToList();
            pb.Add(FromPoints(a, c, b));
            if (!Valid(pa, out _) || !Valid(pb, out _))
            {
                why = "a piece would be too thin";
                return null;
            }
            // B3 (owner 2026-11-27): the same every-face thinness check as B2's drag and B3's carve, so all three agree
            if (SolidCarve.PieceRefused(SolidCarve.Trim(pa)) != null || SolidCarve.PieceRefused(SolidCarve.Trim(pb)) != null)
            {
                why = $"a piece would be thinner than {MinThick} (the smallest piece a slice may leave)";
                return null;
            }
            return (pa, pb);
        }

        // the solid's world triangles (faces fanned from their polygons; per-face texture / surface / grip, else the solid's)
        public static void Add(List<Tri> tris, MapMarker m, int index, TextureLibrary? textures)
        {
            if (m.Faces == null) return;
            Quaternion turn = Turn(m);
            var at = new Vector3(m.X, m.Y, m.Z);
            foreach ((List<Vector3d> poly, int fi) in Polygons(m.Faces))
            {
                SolidFace f = m.Faces[fi];
                int tex = f.Tex != 0 ? f.Tex : m.Tex, surf = f.Surf ?? m.Surf, grip = f.Grip ?? m.Grip;
                Vector3 p0 = Vector3.Transform(F(poly[0]), turn) + at;
                for (int k = 1; k + 1 < poly.Count; k++)
                {
                    ShapeMesher.Emit(tris, p0, Vector3.Transform(F(poly[k]), turn) + at, Vector3.Transform(F(poly[k + 1]), turn) + at,
                        index, textures, tex, surf, grip, f.Tile, f.Uv);
                }
            }
        }

        // the solid's edges in the world (the editor's outline)
        public static List<(Vector3 A, Vector3 B)> Edges(MapMarker m)
        {
            var edges = new List<(Vector3, Vector3)>();
            if (m.Faces == null) return edges;
            foreach ((List<Vector3d> poly, _) in Polygons(m.Faces))
            {
                for (int k = 0; k < poly.Count; k++) edges.Add((ToWorld(m, F(poly[k])), ToWorld(m, F(poly[(k + 1) % poly.Count]))));
            }
            return edges;
        }

        // the editor's live mirror (MapEditorScreen.Mirror.cs): a shape's copy (its spot already moved) turned the way sym (a
        // linear map of x, z) does it. Every preset is the same
        // seen in a mirror across its own X (the cylinder's ring and the arch's pieces are left-right even), so a mirrored shape
        // is the shape turned by M R S (M the world mirror, S its own X mirror, a turn again); bends and a solid's faces are
        // flipped across its own X to match (a face's corners swapped back so it still faces out)
        public static void MirrorShape(MapMarker k, Func<Vector2, Vector2> sym)
        {
            Quaternion r = Turn(k);
            Vector2 ax = sym(Vector2.UnitX), az = sym(Vector2.UnitY);
            bool flip = ax.X * az.Y - ax.Y * az.X < 0;   // a mirror (FlipX, FlipZ), not a turn (Half, Quarter, Three)
            Vector3 W(Vector3 v)
            {
                Vector2 q = sym(new Vector2(v.X, v.Z));
                return new Vector3(q.X, v.Y, q.Y);
            }
            Vector3 ex = W(Vector3.Transform(flip ? -Vector3.UnitX : Vector3.UnitX, r));
            Vector3 ey = W(Vector3.Transform(Vector3.UnitY, r));
            Vector3 ez = W(Vector3.Transform(Vector3.UnitZ, r));
            (k.Yaw, k.Pitch, k.Roll) = Angles(ex, ey, ez);
            if (!flip) return;
            if (k.Bend != null && k.Bend.Length >= 24)
            {
                float[] b = new float[24];
                for (int c = 0; c < 8; c++)
                {
                    int o = c ^ 1;
                    (b[c * 3], b[c * 3 + 1], b[c * 3 + 2]) = (-k.Bend[o * 3], k.Bend[o * 3 + 1], k.Bend[o * 3 + 2]);
                }
                k.Bend = b;
            }
            if (k.Faces != null)
            {
                foreach (SolidFace f in k.Faces)
                {
                    float[] p = f.P;
                    f.P = new[] { -p[0], p[1], p[2], -p[6], p[7], p[8], -p[3], p[4], p[5] };
                }
                Normalize(k);
            }
        }

        // ShapeMesher.Turn's yaw, pitch, roll (Y * X * Z) for the turn taking the unit axes to ex, ey, ez; snapped to a hundredth
        // of a degree's worth so a copy of a 15 degree turn stays exactly on it
        public static (float Yaw, float Pitch, float Roll) Angles(Vector3 ex, Vector3 ey, Vector3 ez)
        {
            float pitch = MathF.Asin(Math.Clamp(-ez.Y, -1, 1)), yaw, roll;
            if (MathF.Abs(MathF.Cos(pitch)) > 1e-4f)
            {
                yaw = MathF.Atan2(ez.X, ez.Z);
                roll = MathF.Atan2(ex.Y, ey.Y);
            }
            else
            {
                yaw = MathF.Atan2(-ex.Z, ex.X);
                roll = 0;
            }
            static float Clean(float a)
            {
                float step = 15 * MathF.PI / 180, k = a / step;
                if (MathF.Abs(k - MathF.Round(k)) < 1e-3f) a = MathF.Round(k) * step;
                return (a % MathF.Tau + MathF.Tau) % MathF.Tau;
            }
            return (Clean(yaw), Clean(pitch), Clean(roll));
        }
    }
}
