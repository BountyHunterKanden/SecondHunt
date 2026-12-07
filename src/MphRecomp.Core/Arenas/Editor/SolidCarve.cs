using System;
using System.Collections.Generic;
using System.Linq;
using OpenTK.Mathematics;

namespace MphRecomp.Arenas.Editor
{
    // MAP MAKER brush tools B3 "carve solids" (docs/MAP_EDITOR.md 4c, owner GO 2026-11-27 [8a1962b7]): a cutting free solid
    // subtracts from a free solid it overlaps, the classic Quake brush subtract. Each of the cutter's faces in turn takes
    // off the part of what is left that lies outside it (one convex piece), and what is left at the end (the overlap) goes:
    // a box cutter leaves up to 6 pieces, a cutter of N faces up to N. The upright faces go first and the level ones last,
    // so a doorway through a wall comes out as two full-height sides and a lintel over them.
    // - Paint: the target's faces keep theirs. A hole wall (a cutter face) takes that cutter face's paint; an unpainted
    //   cutter face takes the target's own texture when it has one (face Tex 0 = the solid's own), else the face paint that
    //   covers most of the target's area (owner 11-27). Surface / grip: the cutter face's own, else the target's.
    // - Refused (nothing changes): a piece thinner than SolidMesher.MinThick anywhere (B2's every-face check,
    //   SolidDrag.PushRefused, so slice, drag and carve agree), a piece with more than SolidMesher.FacesMax faces.
    // - A target that sits inside the cutter leaves no pieces (it is removed; owner 11-27).
    // Everything here is in the target's own frame; CutterIn turns the cutter's faces into it.
    public static class SolidCarve
    {
        const double Eps = 1e-4;
        const double OverlapMin = 1e-5;   // less shared volume than this is touching, not overlapping

        public enum Result { Miss, Carved, Refused }

        // the cutter's faces in the target's frame
        public static List<SolidFace> CutterIn(MapMarker cutter, MapMarker target)
        {
            var list = new List<SolidFace>(cutter.Faces!.Count);
            foreach (SolidFace f in cutter.Faces)
            {
                SolidFace g = f.Clone();
                for (int k = 0; k < 3; k++)
                {
                    var p = new Vector3(f.P[k * 3], f.P[k * 3 + 1], f.P[k * 3 + 2]);
                    Vector3 q = SolidMesher.ToLocal(target, SolidMesher.ToWorld(cutter, p));
                    (g.P[k * 3], g.P[k * 3 + 1], g.P[k * 3 + 2]) = (q.X, q.Y, q.Z);
                }
                list.Add(g);
            }
            return list;
        }

        // the part of the target inside the cutter (its polygons), or null when they only touch or miss
        public static List<(List<Vector3d> Poly, int Face)>? Overlap(IReadOnlyList<SolidFace> target, IReadOnlyList<SolidFace> cutter)
        {
            var both = target.Concat(cutter).ToList();
            List<(List<Vector3d> Poly, int Face)> polys = SolidMesher.Polygons(both);
            if (polys.Count < 4 || SolidMesher.Volume(polys) < OverlapMin) return null;
            return polys;
        }

        // the faces that bound the solid (a piece's faces cut away by the others dropped), null = not a closed solid
        public static List<SolidFace>? Trim(IReadOnlyList<SolidFace> faces)
        {
            if (!SolidMesher.Valid(faces, out var polys)) return null;
            var used = polys.Select(p => p.Face).ToHashSet();
            return faces.Where((f, i) => used.Contains(i)).ToList();
        }

        // why a piece (trimmed) is no good, or null: closed, every face at least MinThick deep (B2's check), FacesMax
        public static string? PieceRefused(List<SolidFace>? trimmed)
        {
            if (trimmed == null || trimmed.Count < 4) return $"a piece would be thinner than {SolidMesher.MinThick}";
            if (trimmed.Count > SolidMesher.FacesMax) return $"a piece would have more than {SolidMesher.FacesMax} faces";
            return SolidDrag.PushRefused(trimmed, 0) is null ? null : $"a piece would be thinner than {SolidMesher.MinThick} (let the cutter reach right through or stop {SolidMesher.MinThick} short; a small round one leaves thin corners: make it bigger)";
        }

        // the texture a hole wall takes when its cutter face is unpainted: 0 (the solid's own) when the target has its own
        // texture or no face is painted, else the face paint covering most of the target's area
        public static int HoleTex(IReadOnlyList<SolidFace> target, int targetTex) => HolePaint(target, targetTex).Tex;

        // HoleTex with that face paint's tiling and nudge (B4: a solid carved out of blocks keeps the blocks' Tile / Uv)
        public static (int Tex, int Tile, int Uv) HolePaint(IReadOnlyList<SolidFace> target, int targetTex)
        {
            if (targetTex != 0) return (0, 0, 0);
            var area = new Dictionary<(int, int, int), double>();
            foreach ((List<Vector3d> poly, int fi) in SolidMesher.Polygons(target))
            {
                SolidFace f = target[fi];
                if (f.Tex == 0 && f.Tile == 0 && f.Uv == 0) continue;
                Vector3d sum = Vector3d.Zero;
                for (int k = 1; k + 1 < poly.Count; k++) sum += Vector3d.Cross(poly[k] - poly[0], poly[k + 1] - poly[0]);
                var key = (f.Tex, f.Tile, f.Uv);
                area[key] = area.GetValueOrDefault(key) + sum.Length / 2;
            }
            // a paint covering less than the unpainted faces still wins: unpainted faces show the solid's own, which is 0 here
            return area.Count == 0 ? (0, 0, 0) : area.MaxBy(a => a.Value).Key;
        }

        // the target less the cutter (both in the target's frame): Miss (no shared volume), Carved (pieces: empty = the target
        // is inside the cutter), or Refused with why
        public static Result Subtract(IReadOnlyList<SolidFace> target, int targetTex, IReadOnlyList<SolidFace> cutter,
            out List<List<SolidFace>> pieces, out string? why)
        {
            pieces = new List<List<SolidFace>>();
            why = null;
            if (!SolidMesher.Valid(target, out var tpolys) || Overlap(target, cutter) == null) return Result.Miss;
            (int, int, int) hole = HolePaint(target, targetTex);
            var planes = new List<(Vector3d N, double D, SolidFace F)>();
            foreach (SolidFace f in cutter)
            {
                (Vector3d n, double d) = SolidMesher.Plane(f);
                if (n != Vector3d.Zero) planes.Add((n, d, f));
            }
            // The order the cutter's faces cut in decides the pieces, and a poor order leaves slivers that a better one
            // doesn't (a shallow notch cut front face first leaves 0.1 thin strips over and under it). So each step takes
            // the face whose piece is thickest (ties: upright faces first, so a doorway is two full-height sides and a
            // lintel), and when a later step can only leave a sliver it goes back and tries the next face (a bounded search)
            int budget = 4000;
            string? thin = null;
            List<List<SolidFace>>? found = Search(target.Select(f => f.Clone()).ToList(), planes, new bool[planes.Count], hole, ref budget, ref thin);
            if (found == null)
            {
                why = thin ?? PieceRefused(null);
                return Result.Refused;
            }
            if (!Adds(target, tpolys, cutter, found))
            {
                why = $"a piece would be thinner than {SolidMesher.MinThick} (a face of the cutter lies a hair off a face of the solid: move the cutter a little)";
                return Result.Refused;
            }
            pieces = found;
            return Result.Carved;
        }

        // a check on the search's pieces (B4 [44a67de5]: a round cutter moved so one face sat 0.0007 off a parallel hole wall
        // it had made gave pieces that overlapped): each closed and convex, together the target less what the cutter takes
        static bool Adds(IReadOnlyList<SolidFace> target, List<(List<Vector3d> Poly, int Face)> tpolys, IReadOnlyList<SolidFace> cutter, List<List<SolidFace>> found)
        {
            double sum = 0;
            foreach (List<SolidFace> p in found)
            {
                if (!SolidMesher.Valid(p, out var polys)) return false;
                var corners = SolidMesher.Corners(polys).ToList();
                foreach (SolidFace f in p)
                {
                    (Vector3d n, double d) = SolidMesher.Plane(f);
                    if (corners.Any(c => Vector3d.Dot(n, c) - d > 1e-4)) return false;
                }
                sum += SolidMesher.Volume(polys);
            }
            double tv = SolidMesher.Volume(tpolys);
            return Math.Abs(tv - SharedVolume(target, cutter) - sum) <= 1e-4 + 1e-5 * tv;
        }

        // the volume target and cutter share: Overlap's polygons, with a cutter face in the same plane as a target face (the
        // same way out) dropped first, as both would get that face's polygon and Volume would count it twice
        public static double SharedVolume(IReadOnlyList<SolidFace> target, IReadOnlyList<SolidFace> cutter)
        {
            var both = new List<SolidFace>(target);
            var planes = target.Select(SolidMesher.Plane).ToList();
            foreach (SolidFace f in cutter)
            {
                (Vector3d n, double d) = SolidMesher.Plane(f);
                if (n == Vector3d.Zero || planes.Any(p => Vector3d.Dot(p.N, n) > 1 - 1e-9 && Math.Abs(p.D - d) < 1e-5)) continue;
                planes.Add((n, d));
                both.Add(f);
            }
            var polys = SolidMesher.Polygons(both);
            return polys.Count < 4 ? 0 : Math.Max(0, SolidMesher.Volume(polys));
        }

        // what is left (`left`) cut by the faces not used yet: the pieces, or null when every order tried leaves a bad piece
        static List<List<SolidFace>>? Search(List<SolidFace> left, List<(Vector3d N, double D, SolidFace F)> planes, bool[] used, (int, int, int) hole,
            ref int budget, ref string? why)
        {
            if (!SolidMesher.Valid(left, out var polys)) return new List<List<SolidFace>>();   // nothing left (inside the cutter)
            var corners = SolidMesher.Corners(polys).ToList();
            var options = new List<(int I, double Thick, bool Level, List<SolidFace> Piece, bool All)>();
            for (int i = 0; i < planes.Count; i++)
            {
                if (used[i]) continue;
                (Vector3d n, double d, SolidFace cf) = planes[i];
                double lo = double.MaxValue, hi = double.MinValue;
                foreach (Vector3d p in corners)
                {
                    double s = Vector3d.Dot(n, p) - d;
                    lo = Math.Min(lo, s);
                    hi = Math.Max(hi, s);
                }
                if (hi <= Eps) continue;          // all of it inside this face: nothing to take off
                // the piece outside this face: what is left, closed by the hole wall (facing into the hole: -n)
                var piece = left.Select(f => f.Clone()).ToList();
                piece.Add(Wall(cf, n, d, -1, hole));
                List<SolidFace>? trimmed = Trim(piece);
                if (--budget < 0) return null;
                if (PieceRefused(trimmed) is string no)
                {
                    why ??= no;
                    continue;
                }
                options.Add((i, Thickness(trimmed!), Math.Abs(n.Y) > 0.7, trimmed!, lo >= -Eps));
            }
            if (options.Count == 0)
            {
                // nothing more to take off: what is left is inside the cutter (it goes). A face that cuts only into slivers
                // means no order works from here
                bool more = Enumerable.Range(0, planes.Count).Any(i => !used[i] && corners.Max(p => Vector3d.Dot(planes[i].N, p) - planes[i].D) > Eps);
                return more ? null : new List<List<SolidFace>>();
            }
            foreach (var o in options.OrderByDescending(o => Math.Round(o.Thick, 3)).ThenBy(o => o.Level).ThenBy(o => o.I))
            {
                if (o.All) return new List<List<SolidFace>> { o.Piece };   // all of it outside this face: one piece (they don't overlap)
                (Vector3d n, double d, SolidFace cf) = planes[o.I];
                var inside = left.Select(f => f.Clone()).ToList();
                inside.Add(Wall(cf, n, d, 1, hole));   // what is left is inside this face (a face hidden against that piece)
                used[o.I] = true;
                List<List<SolidFace>>? rest = Search(inside, planes, used, hole, ref budget, ref why);
                used[o.I] = false;
                if (rest != null)
                {
                    rest.Insert(0, o.Piece);
                    return rest;
                }
                if (budget < 0) return null;
            }
            return null;
        }

        // a piece's thinnest depth: for each face, how far its farthest corner lies behind it; the least of those
        static double Thickness(List<SolidFace> faces)
        {
            if (!SolidMesher.Valid(faces, out var polys)) return 0;
            var corners = SolidMesher.Corners(polys).ToList();
            double least = double.MaxValue;
            foreach (SolidFace f in faces)
            {
                (Vector3d n, double d) = SolidMesher.Plane(f);
                least = Math.Min(least, corners.Max(c => d - Vector3d.Dot(n, c)));
            }
            return least;
        }

        // the target solid less the cutter solid (both markers, any turn): Miss, Carved (the pieces as solids: copies of the
        // target with their own faces, normalized; none = the target is inside the cutter), Refused with why
        public static Result Carve(MapMarker cutter, MapMarker target, out List<MapMarker> pieces, out string? why)
        {
            pieces = new List<MapMarker>();
            Result r = Subtract(target.Faces!, target.Tex, CutterIn(cutter, target), out List<List<SolidFace>> faces, out why);
            if (r != Result.Carved) return r;
            foreach (List<SolidFace> f in faces)
            {
                MapMarker p = target.Clone();
                p.Faces = f;
                if (!SolidMesher.Normalize(p))
                {
                    why = $"a piece would be thinner than {SolidMesher.MinThick}";
                    pieces.Clear();
                    return Result.Refused;
                }
                pieces.Add(p);
            }
            return r;
        }

        // world boxes overlap (a quick test before the exact one)
        public static bool BoxesMeet(MapMarker a, MapMarker b)
        {
            (Vector3 alo, Vector3 ahi) = ShapeMesher.Bounds(a);
            (Vector3 blo, Vector3 bhi) = ShapeMesher.Bounds(b);
            const float e = 1e-3f;
            return alo.X < bhi.X - e && blo.X < ahi.X - e && alo.Y < bhi.Y - e && blo.Y < ahi.Y - e && alo.Z < bhi.Z - e && blo.Z < ahi.Z - e;
        }

        // a face on the cutter face's plane (its own three points, so the plane is exactly the cutter's), facing along dir *
        // its normal, with the hole-wall paint
        static SolidFace Wall(SolidFace cf, Vector3d n, double d, int dir, (int Tex, int Tile, int Uv) hole)
        {
            SolidFace w = cf.Clone();
            if (dir < 0)
            {
                float[] p = w.P;
                w.P = new[] { p[0], p[1], p[2], p[6], p[7], p[8], p[3], p[4], p[5] };
            }
            // a painted cutter face keeps its own tiling / nudge (the clone); an unpainted one takes the hole paint's
            if (cf.Tex == 0) (w.Tex, w.Tile, w.Uv) = hole;
            w.Surf = cf.Surf;
            w.Grip = cf.Grip;
            return w;
        }
    }
}
