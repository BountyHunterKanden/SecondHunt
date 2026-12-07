using System;
using System.Collections.Generic;
using System.Linq;
using OpenTK.Mathematics;

namespace MphRecomp.Arenas.Editor
{
    // MAP MAKER "Merge solids back" (docs/MAP_EDITOR.md 4c; owner 2026-11-27 [c5ab3209] "Merge solids first"): the picked free
    // solids become one, the convex shape wrapped round all of them (their corners' hull), in the first one's frame. When
    // the pieces fill that shape exactly (sliced halves, two same-size boxes side by side) nothing is added; when they
    // don't (a carved doorway's three pieces: the doorway is empty), joining fills the space between them, and Fill says
    // how much, so the editor can warn first. Each face keeps the paint of a picked face lying on the same plane (the
    // biggest one), else the joined solid's own.
    public static class SolidJoin
    {
        public const int CornersMax = 128;   // unique corners in all (the hull tries every three: 128 is ~0.1 s)
        const double Same = SolidDrag.Same;

        public sealed class Result
        {
            public MapMarker? Joined;   // a normalized copy of the first solid with the joined faces; null = refused
            public string? Why;         // why not
            public double Volume;       // the joined solid's
            public double Fill;         // the empty space it fills (0 = an exact join)
            public bool Exact => Joined != null && Fill <= Tolerance(Volume);
        }

        // how much empty space still counts as none (float corners, a turned solid's frame)
        public static double Tolerance(double volume) => 1e-3 + 1e-5 * volume;

        public static Result Join(IReadOnlyList<MapMarker> solids)
        {
            var r = new Result();
            if (solids.Count < 2 || solids.Any(s => !s.IsSolid || s.Faces == null))
            {
                r.Why = "pick two or more free solids";
                return r;
            }
            MapMarker first = solids[0];
            // every solid's corners and faces in the first one's frame
            var uniq = new List<Vector3d>();
            var faces = new List<(Vector3d N, double D, double Area, MapMarker From, SolidFace Face)>();
            double sum = 0;
            foreach (MapMarker s in solids)
            {
                List<(List<Vector3d> Poly, int Face)> polys = SolidMesher.Polygons(s.Faces!);
                if (polys.Count < 4)
                {
                    r.Why = "one of them isn't a whole solid";
                    return r;
                }
                sum += SolidMesher.Volume(polys);
                foreach ((List<Vector3d> poly, int fi) in polys)
                {
                    List<Vector3d> pts = poly.Select(p => InFirst(first, s, p)).ToList();
                    foreach (Vector3d p in pts)
                    {
                        if (!uniq.Any(u => (u - p).Length < Same)) uniq.Add(p);
                    }
                    // Newell's normal: the polygon's area and its outward direction
                    Vector3d n = Vector3d.Zero;
                    for (int k = 0; k < pts.Count; k++)
                    {
                        Vector3d a = pts[k], b = pts[(k + 1) % pts.Count];
                        n += new Vector3d((a.Y - b.Y) * (a.Z + b.Z), (a.Z - b.Z) * (a.X + b.X), (a.X - b.X) * (a.Y + b.Y));
                    }
                    double area = n.Length / 2;
                    if (area < 1e-9) continue;
                    n.Normalize();
                    faces.Add((n, Vector3d.Dot(n, pts[0]), area, s, s.Faces![fi]));
                }
            }
            if (uniq.Count > CornersMax)
            {
                r.Why = $"too many corners together ({uniq.Count}; at most {CornersMax}): join fewer at a time";
                return r;
            }
            List<(Vector3d N, double D, List<int> On)>? hull = SolidDrag.Hull(uniq);
            if (hull == null || hull.Count < 4)
            {
                r.Why = "together they're flat";
                return r;
            }
            if (hull.Count > SolidMesher.FacesMax)
            {
                r.Why = $"the joined solid would have {hull.Count} faces (at most {SolidMesher.FacesMax})";
                return r;
            }
            var made = new List<SolidFace>();
            foreach ((Vector3d n, double d, List<int> on) in hull)
            {
                SolidFace f = Spread(on.Select(u => uniq[u]).ToList(), n);
                // the paint of the biggest picked face on this plane, facing the same way
                var src = faces.Where(x => Vector3d.Dot(x.N, n) > 1 - 1e-6 && Math.Abs(x.D - d) < Same).OrderByDescending(x => x.Area).FirstOrDefault();
                if (src.From != null)
                {
                    int tex = src.Face.Tex != 0 ? src.Face.Tex : src.From.Tex;
                    int surf = src.Face.Surf ?? src.From.Surf, grip = src.Face.Grip ?? src.From.Grip;
                    f.Tex = tex == first.Tex ? 0 : tex;
                    f.Surf = surf == first.Surf ? null : surf;
                    f.Grip = grip == first.Grip ? null : grip;
                    (f.Tile, f.Uv) = (src.Face.Tile, src.Face.Uv);   // B4: tiling and nudge (world-planar, so they carry as they are)
                }
                made.Add(f);
            }
            MapMarker joined = first.Clone();
            joined.Faces = made;
            joined.Bend = null;
            if (!SolidMesher.Normalize(joined) || joined.Faces!.Count != hull.Count)
            {
                r.Why = "together they're too flat to make one solid";
                return r;
            }
            r.Volume = SolidMesher.Volume(SolidMesher.Polygons(joined.Faces!));
            // the space the pieces fill: their volumes less where they overlap each other (two at a time; three overlapping
            // in one spot count that spot short, which only makes the join warn when it needn't)
            double overlap = 0;
            for (int i = 0; i < solids.Count; i++)
            {
                for (int j = i + 1; j < solids.Count; j++)
                {
                    if (!SolidCarve.BoxesMeet(solids[i], solids[j])) continue;
                    if (SolidCarve.Overlap(solids[i].Faces!, SolidCarve.CutterIn(solids[j], solids[i])) is { } o) overlap += SolidMesher.Volume(o);
                }
            }
            r.Fill = Math.Max(0, r.Volume - (sum - overlap));
            r.Joined = joined;
            return r;
        }

        // a point of solid s's own frame in the first solid's frame (through the world)
        static Vector3d InFirst(MapMarker first, MapMarker s, Vector3d p)
        {
            if (s == first) return p;
            if (s.Yaw == first.Yaw && s.Pitch == first.Pitch && s.Roll == first.Roll)
            {
                // the same turn: only the spots differ (exact in doubles for unturned solids on the grid)
                Vector3d by = new Vector3d(s.X - first.X, s.Y - first.Y, s.Z - first.Z);
                if (s.Yaw == 0 && s.Pitch == 0 && s.Roll == 0) return p + by;
            }
            return SolidMesher.D(SolidMesher.ToLocal(first, SolidMesher.ToWorld(s, SolidMesher.F(p))));
        }

        // three points of a face, far apart (the plane stays exact in floats), wound so their normal points out along n
        // (as SolidDrag's for a corner drag)
        static SolidFace Spread(List<Vector3d> on, Vector3d n)
        {
            Vector3d a = on[0];
            Vector3d b = on.MaxBy(p => (p - a).LengthSquared);
            Vector3d c = on.MaxBy(p => Vector3d.Cross(b - a, p - a).LengthSquared);
            return Vector3d.Dot(Vector3d.Cross(b - a, c - a), n) >= 0 ? SolidMesher.FromPoints(a, b, c) : SolidMesher.FromPoints(a, c, b);
        }
    }
}
