using System;
using System.Collections.Generic;
using System.Linq;
using MphRecomp.Arenas.Editor;
using OpenTK.Mathematics;

namespace MphRead
{
    // -mmsurvey solid, part 2: brush tools B2 "free corners" (docs/MAP_EDITOR.md 4c) in Core (SolidDrag). A dragged corner,
    // edge or face gives a closed, convex solid with flat faces; a corner lands exactly where it was dragged; a denting drag,
    // a swallowed corner, a flattened or too thin solid is refused with its reason; corners dragged onto others merge (a box
    // into a wedge); paint stays with the faces it was on; a drag and its way back give the box again; a turned solid's drag
    // lands where the world says; copies, the file and the drawn / collided triangles agree. The editor side (handles, snap,
    // undo) runs in the editor: --mmscript with the dragcheck action.
    internal static class MapSolidDragTest
    {
        static int _fails;

        static void Check(bool ok, string what)
        {
            Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what);
            if (!ok) _fails++;
        }

        public static int Run()
        {
            _fails = 0;
            Console.WriteLine("solid drag (B2):");
            Topology();
            Corners();
            Refusals();
            Merges();
            Faces();
            Paint();
            BackAgain();
            Turned();
            FileAndTris();
            Chains();
            Console.WriteLine(_fails == 0 ? "solid drag: all ok" : $"solid drag: {_fails} FAILED");
            return _fails;
        }

        static List<SolidFace> Box(float x, float y, float z) => SolidMesher.Box(new Vector3(x, y, z));

        static int Corner(SolidDrag.Topo t, Vector3d p) => t.Corners.FindIndex(c => (c - p).Length < 1e-4);

        static double Volume(IReadOnlyList<SolidFace> f) => SolidMesher.Valid(f, out var polys) ? SolidMesher.Volume(polys) : 0;

        // closed (every edge in two faces), convex (every corner behind every face), flat (each polygon on its plane)
        static string? Sound(IReadOnlyList<SolidFace> faces)
        {
            if (!SolidMesher.Valid(faces, out var polys)) return "not valid";
            if (polys.Count != faces.Count) return $"{faces.Count - polys.Count} faces don't bound it";
            var corners = SolidMesher.Corners(polys).ToList();
            foreach ((List<Vector3d> poly, int f) in polys)
            {
                (Vector3d n, double d) = SolidMesher.Plane(faces[f]);
                if (poly.Any(p => Math.Abs(Vector3d.Dot(n, p) - d) > 1e-4)) return $"face {f} not flat";
                if (corners.Any(c => Vector3d.Dot(n, c) - d > 1e-4)) return $"a corner outside face {f}";
            }
            SolidDrag.Topo? t = SolidDrag.Topology(faces);
            if (t == null) return "no topology";
            var uses = new Dictionary<(int, int), int>();
            foreach ((_, List<int> loop) in t.Faces)
            {
                for (int q = 0; q < loop.Count; q++)
                {
                    int a = loop[q], b = loop[(q + 1) % loop.Count];
                    var e = (Math.Min(a, b), Math.Max(a, b));
                    uses[e] = uses.GetValueOrDefault(e) + 1;
                }
            }
            int open = uses.Count(u => u.Value != 2);
            // Euler: corners - edges + faces = 2
            int euler = t.Corners.Count - t.Edges.Count + t.Faces.Count;
            return open != 0 ? $"{open} edges not in two faces" : euler != 2 ? $"Euler {euler}, not 2" : null;
        }

        static void Topology()
        {
            SolidDrag.Topo t = SolidDrag.Topology(Box(2, 2, 2))!;
            Check(t.Corners.Count == 8 && t.Edges.Count == 12 && t.Faces.Count == 6, $"a box: 8 corners, 12 edges, 6 faces ({t.Corners.Count}, {t.Edges.Count}, {t.Faces.Count})");
            SolidDrag.Topo w = SolidDrag.Topology(SolidMesher.FromShape(new MapMarker { Kind = MapMarker.Shape, ItemType = MapMarker.ShapeWedge, SX = 2, SY = 2, SZ = 2 })!)!;
            Check(w.Corners.Count == 6 && w.Edges.Count == 9 && w.Faces.Count == 5, $"a wedge: 6 corners, 9 edges, 5 faces ({w.Corners.Count}, {w.Edges.Count}, {w.Faces.Count})");
        }

        static void Corners()
        {
            List<SolidFace> box = Box(2, 2, 2);
            SolidDrag.Topo t = SolidDrag.Topology(box)!;
            int top = Corner(t, new Vector3d(1, 2, 1));
            var want = new Vector3d(1, 3, 1);
            List<SolidFace>? up = SolidDrag.MoveCorners(box, t, new[] { top }, want - t.Corners[top], out string? why);
            Check(up != null, $"a top corner raised 1: kept ({why ?? "ok"})");
            if (up == null) return;
            SolidDrag.Topo ut = SolidDrag.Topology(up)!;
            Check(Sound(up) == null, $"  closed, convex, flat faces ({Sound(up) ?? "yes"})");
            Check(Corner(ut, want) >= 0 && ut.Corners.Count == 8, $"  the corner is exactly where it was dragged, still 8 corners ({ut.Corners.Count})");
            // the top bends: it splits into two flat triangles; the two sides at that corner just grow (still flat)
            Check(up.Count == 7, $"  the bent top splits into two flat triangles, the sides grow: 7 faces ({up.Count})");
            // the cube plus a pyramid over its top, its tip 1 over the corner: 8 + 4/3
            Check(Math.Abs(Volume(up) - (8 + 4.0 / 3)) < 1e-3, $"  volume 9 1/3 ({Volume(up):0.####})");

            // an edge: both corners move, the faces beside it tilt
            int e = t.Edges.FindIndex(x => (t.Corners[x.A].Y > 1.5 && t.Corners[x.B].Y > 1.5 && t.Corners[x.A].Z > 0.5 && t.Corners[x.B].Z > 0.5));
            List<SolidFace>? lean = SolidDrag.MoveCorners(box, t, new[] { t.Edges[e].A, t.Edges[e].B }, new Vector3d(0, 0, 1), out why);
            Check(lean != null && Sound(lean) == null && lean.Count == 6 && Math.Abs(Volume(lean) - 10) < 1e-3,
                $"the top front edge pushed out 1: an overhang, still 6 flat faces, volume 10 ({why ?? Sound(lean!) ?? Volume(lean!).ToString("0.###")})");

            // fine steps: 1/24 of a 0.25 grid on a big solid is still its own corner, not lost in rounding
            List<SolidFace> big = Box(16, 16, 16);
            SolidDrag.Topo bt = SolidDrag.Topology(big)!;
            int bc = Corner(bt, new Vector3d(8, 16, 8));
            double fine = 0.25 / 24;
            List<SolidFace>? tiny = SolidDrag.MoveCorners(big, bt, new[] { bc }, new Vector3d(0, fine, 0), out why);
            Check(tiny != null && tiny.Count == 7 && Corner(SolidDrag.Topology(tiny)!, new Vector3d(8, 16 + fine, 8)) >= 0,
                $"a 16-unit solid's corner raised 1/24 of the finest grid ({fine:0.####}): kept as its own corner, 7 faces ({why ?? tiny?.Count.ToString()})");
        }

        static void Refusals()
        {
            List<SolidFace> box = Box(2, 2, 2);
            SolidDrag.Topo t = SolidDrag.Topology(box)!;
            int top = Corner(t, new Vector3d(1, 2, 1));
            List<SolidFace>? dent = SolidDrag.MoveCorners(box, t, new[] { top }, new Vector3d(0, 1, 0) - t.Corners[top], out string? why);
            Check(dent == null && why?.Contains("inward") == true, $"a top corner pushed into the middle: refused, it would bend inward ({why})");
            // just short of the far triangle's plane (x + z - y = 0 through the other top corners' neighbours) stays convex
            List<SolidFace>? edge = SolidDrag.MoveCorners(box, t, new[] { top }, new Vector3d(-0.4, -0.4, -0.4), out why);
            Check(edge != null && Sound(edge) == null, $"the same corner pushed in only 0.4 each way: kept (a flatter corner) ({why ?? "ok"})");
            List<SolidFace>? swallow = SolidDrag.MoveCorners(box, t, new[] { top }, new Vector3d(4, 0, -4), out why);
            Check(swallow == null && why?.Contains("swallow") == true, $"a top corner dragged far out past its neighbour: refused, it would swallow that corner ({why})");
            // every top corner down onto the bottom: flat
            int[] tops = Enumerable.Range(0, t.Corners.Count).Where(k => t.Corners[k].Y > 1).ToArray();
            List<SolidFace>? flat = SolidDrag.MoveCorners(box, t, tops, new Vector3d(0, -2, 0), out why);
            Check(flat == null && why?.Contains("flat") == true, $"the whole top dragged onto the bottom: refused, flat ({why})");
            // the top face dragged to 0.02 over the bottom: thinner than MinThick
            int topFace = t.Faces.First(f => t.Corners[f.Loop[0]].Y > 1.5 && f.Loop.All(k => t.Corners[k].Y > 1.5)).Face;
            List<SolidFace>? thin = SolidDrag.MoveFace(box, topFace, new Vector3d(0, -1.98, 0), out why);
            Check(thin == null && why?.Contains("thinner") == true, $"the top face dragged down to 0.02 over the bottom: refused, thinner than {SolidMesher.MinThick} ({why})");
            List<SolidFace>? through = SolidDrag.MoveFace(box, topFace, new Vector3d(0, -3, 0), out why);
            Check(through == null && why != null, $"the top face dragged through the bottom: refused ({why})");
            // a refusal leaves the faces it was given as they were
            Check(Sound(box) == null && Math.Abs(Volume(box) - 8) < 1e-6, "the refused drags left the solid as it was");
        }

        static void Merges()
        {
            // the top front edge dragged down onto the bottom front edge: those corners merge, the box is a wedge
            List<SolidFace> box = Box(2, 2, 2);
            SolidDrag.Topo t = SolidDrag.Topology(box)!;
            int[] front = Enumerable.Range(0, 8).Where(k => t.Corners[k].Y > 1 && t.Corners[k].Z > 0).ToArray();
            List<SolidFace>? wedge = SolidDrag.MoveCorners(box, t, front, new Vector3d(0, -2, 0), out string? why);
            SolidDrag.Topo? wt = wedge == null ? null : SolidDrag.Topology(wedge);
            Check(wedge != null && Sound(wedge) == null && wt!.Corners.Count == 6 && wedge.Count == 5 && Math.Abs(Volume(wedge) - 4) < 1e-3,
                $"the top front edge dragged onto the bottom front edge: merged into a wedge (6 corners, 5 faces, volume 4) ({why ?? $"{wt?.Corners.Count} corners, {wedge?.Count} faces, {Volume(wedge!):0.###}"})");
            // and a top corner onto the one below it: 7 corners
            int c = Corner(t, new Vector3d(1, 2, 1));
            List<SolidFace>? cut = SolidDrag.MoveCorners(box, t, new[] { c }, new Vector3d(0, -2, 0), out why);
            Check(cut != null && Sound(cut) == null && SolidDrag.Topology(cut)!.Corners.Count == 7 && Math.Abs(Volume(cut) - (8 - 4.0 / 3)) < 1e-3,
                $"a top corner dragged onto the bottom corner below it: merged, 7 corners, volume 6 2/3 ({why ?? Volume(cut!).ToString("0.###")})");
        }

        static void Faces()
        {
            List<SolidFace> box = Box(2, 2, 2);
            SolidDrag.Topo t = SolidDrag.Topology(box)!;
            int topFace = t.Faces.First(f => f.Loop.All(k => t.Corners[k].Y > 1.5)).Face;
            List<SolidFace>? up = SolidDrag.MoveFace(box, topFace, new Vector3d(0, 1, 0), out string? why);
            Check(up != null && Sound(up) == null && up.Count == 6 && Math.Abs(Volume(up) - 12) < 1e-4, $"the top face dragged up 1: a 2 x 3 x 2 box, volume 12 ({why ?? Volume(up!).ToString("0.###")})");
            // a slanted face (a wedge's slope) moves parallel; the bottom and sides keep their angle
            List<SolidFace> w = SolidMesher.FromShape(new MapMarker { Kind = MapMarker.Shape, ItemType = MapMarker.ShapeWedge, SX = 2, SY = 2, SZ = 2 })!;
            int slope = w.FindIndex(f => { (Vector3d n, _) = SolidMesher.Plane(f); return n.Y > 0.5 && n.Z < -0.5; });
            (Vector3d sn, _) = SolidMesher.Plane(w[slope]);
            List<SolidFace>? out1 = SolidDrag.MoveFace(w, slope, sn * 0.5, out why);
            (Vector3d sn2, _) = out1 == null ? (Vector3d.Zero, 0) : SolidMesher.Plane(out1[slope]);
            Check(out1 != null && Sound(out1) == null && Vector3d.Dot(sn, sn2) > 0.99999 && Volume(out1) > Volume(w),
                $"a wedge's slope dragged out 0.5: moved parallel, bigger, still sound ({why ?? Volume(out1!).ToString("0.###")})");
        }

        static void Paint()
        {
            List<SolidFace> box = Box(2, 2, 2);
            SolidDrag.Topo t = SolidDrag.Topology(box)!;
            int topFace = t.Faces.First(f => f.Loop.All(k => t.Corners[k].Y > 1.5)).Face;
            int side = t.Faces.First(f => f.Loop.All(k => t.Corners[k].X > 0.5)).Face;
            box[topFace].Tex = 5;
            box[side].Tex = 7;
            box[side].Surf = 3;
            box[side].Grip = 2;
            int c = Corner(t, new Vector3d(1, 2, 1));
            List<SolidFace> up = SolidDrag.MoveCorners(box, t, new[] { c }, new Vector3d(0, 1, 0), out _)!;
            var tops = up.Where(f => { (Vector3d n, _) = SolidMesher.Plane(f); return n.Y > 0.3; }).ToList();
            var sides = up.Where(f => { (Vector3d n, _) = SolidMesher.Plane(f); return n.X > 0.3 && n.Y < 0.3; }).ToList();
            Check(tops.Count == 2 && tops.All(f => f.Tex == 5), $"the painted top, split in two by a raised corner: both halves keep its texture ({string.Join(" ", tops.Select(f => f.Tex))})");
            Check(sides.Count >= 1 && sides.All(f => f.Tex == 7 && f.Surf == 3 && f.Grip == 2), $"the painted side: its pieces keep its texture, surface and grip ({string.Join(" ", sides.Select(f => $"{f.Tex}/{f.Surf}/{f.Grip}"))})");
            Check(up.Count(f => f.Tex == 0) == up.Count - tops.Count - sides.Count, "the other faces stay unpainted");
        }

        static void BackAgain()
        {
            // a corner up and back down (each drag a fresh start, as the editor does): the box again, 6 faces
            var m = new MapMarker { Kind = MapMarker.Shape, ItemType = MapMarker.ShapeSolid, Faces = Box(2, 2, 2) };
            SolidMesher.Normalize(m);
            SolidDrag.Topo t = SolidDrag.Topology(m.Faces)!;
            int c = Corner(t, new Vector3d(1, 2, 1));
            m.Faces = SolidDrag.MoveCorners(m.Faces, t, new[] { c }, new Vector3d(0, 0.75, 0), out _)!;
            SolidMesher.Normalize(m);
            t = SolidDrag.Topology(m.Faces)!;
            c = t.Corners.FindIndex(p => p.Y > 2.5);
            List<SolidFace>? back = SolidDrag.MoveCorners(m.Faces, t, new[] { c }, new Vector3d(0, -0.75, 0), out string? why);
            Check(back != null && back.Count == 6 && Sound(back) == null && Math.Abs(Volume(back) - 8) < 1e-4,
                $"a corner up 0.75 and back down: the box again, 6 flat faces, volume 8 ({why ?? $"{back?.Count} faces"})");
        }

        static void Turned()
        {
            // a solid turned 90 degrees and pitched 30: the editor turns a world move into the solid's frame; the corner lands
            // on the world spot
            var m = new MapMarker { Kind = MapMarker.Shape, ItemType = MapMarker.ShapeSolid, X = 5, Y = 1, Z = -3, Yaw = MathHelper.PiOver2, Pitch = MathHelper.DegreesToRadians(30), Faces = Box(2, 2, 2) };
            SolidMesher.Normalize(m);
            SolidDrag.Topo t = SolidDrag.Topology(m.Faces)!;
            int top = Enumerable.Range(0, t.Corners.Count).MaxBy(k => SolidMesher.ToWorld(m, SolidMesher.F(t.Corners[k])).Y);
            Vector3 world = SolidMesher.ToWorld(m, SolidMesher.F(t.Corners[top]));
            Vector3 to = world + new Vector3(0, 1, 0);
            Vector3d local = SolidMesher.D(SolidMesher.DirToLocal(m, to - world));
            List<SolidFace>? moved = SolidDrag.MoveCorners(m.Faces, t, new[] { top }, local, out string? why);
            bool landed = false;
            if (moved != null)
            {
                m.Faces = moved;
                SolidMesher.Normalize(m);
                landed = SolidDrag.Topology(m.Faces)!.Corners.Any(c => (SolidMesher.ToWorld(m, SolidMesher.F(c)) - to).Length < 1e-3f);
            }
            Check(landed, $"a solid turned 90 and pitched 30: its top corner dragged up 1 lands on that world spot ({why ?? (landed ? "yes" : "no")})");
        }

        static void FileAndTris()
        {
            var m = new MapMarker { Kind = MapMarker.Shape, ItemType = MapMarker.ShapeSolid, X = 2, Y = 0, Z = 2, Faces = Box(2, 2, 2) };
            SolidMesher.Normalize(m);
            SolidDrag.Topo t = SolidDrag.Topology(m.Faces)!;
            m.Faces = SolidDrag.MoveCorners(m.Faces, t, new[] { Corner(t, new Vector3d(1, 2, 1)) }, new Vector3d(0.5, 1, 0.5), out _)!;
            SolidMesher.Normalize(m);
            string json = System.Text.Json.JsonSerializer.Serialize(m);
            MapMarker back = System.Text.Json.JsonSerializer.Deserialize<MapMarker>(json)!;
            static List<BlockMesher.Tri> Tris(MapMarker x)
            {
                var l = new List<BlockMesher.Tri>();
                ShapeMesher.Add(l, x, 0, null);
                return l;
            }
            List<BlockMesher.Tri> a = Tris(m), b = Tris(back), c = Tris(m.Clone());
            static bool Same(List<BlockMesher.Tri> p, List<BlockMesher.Tri> q) => p.Count == q.Count && p.Zip(q).All(z => (z.First.A - z.Second.A).Length < 1e-4f && (z.First.B - z.Second.B).Length < 1e-4f && (z.First.C - z.Second.C).Length < 1e-4f);
            Check(a.Count > 0 && Same(a, b), $"a dragged solid saved and loaded draws the same triangles ({a.Count})");
            Check(Same(a, c), "its copy (Clone) draws the same triangles");
            // the drawn triangles lie on the solid's faces and cover its surface (area = the polygons' area)
            SolidMesher.Valid(m.Faces, out var polys);
            double area = polys.Sum(p => { double s = 0; for (int k = 1; k + 1 < p.Poly.Count; k++) s += Vector3d.Cross(p.Poly[k] - p.Poly[0], p.Poly[k + 1] - p.Poly[0]).Length / 2; return s; });
            double triArea = a.Sum(x => Vector3.Cross(x.B - x.A, x.C - x.A).Length / 2);
            Check(Math.Abs(area - triArea) < 1e-3, $"its triangles cover its faces (area {triArea:0.###} = {area:0.###})");
        }

        // ---- chained drags (review 11-27 [167bcf20]): drag after drag, Normalize after each as the editor does ----

        // a free solid at a world spot, as the editor holds it (no turn: world drags are local ones)
        static MapMarker Placed(float x, float y, float z, Vector3 size)
        {
            var m = new MapMarker { Kind = MapMarker.Shape, ItemType = MapMarker.ShapeSolid, X = x, Y = y, Z = z, Faces = SolidMesher.Box(size) };
            SolidMesher.Normalize(m);
            return m;
        }

        static Vector3d At(MapMarker m) => new(m.X, m.Y, m.Z);

        static List<Vector3d> WorldCorners(MapMarker m) => SolidDrag.Topology(m.Faces!)?.Corners.Select(c => c + At(m)).ToList() ?? new();

        // the corners at these world spots dragged by delta, as TrySolidMove does: null = refused; else what went wrong
        // with the kept result ("" = it has exactly the dragged corners, on the grid `grid`)
        static string? DragWorld(MapMarker m, IEnumerable<Vector3d> spots, Vector3d delta, double grid, out string? why)
        {
            why = null;
            SolidDrag.Topo t = SolidDrag.Topology(m.Faces!)!;
            Vector3d at = At(m);
            var moved = spots.Select(p => t.Corners.FindIndex(c => (c + at - p).Length < 1e-3)).ToList();
            if (moved.Any(k => k < 0)) return "no corner there";
            List<SolidFace>? faces = SolidDrag.MoveCorners(m.Faces!, t, moved, delta, out why);
            if (faces == null) return null;
            // the corners it should have: the old ones, the dragged ones moved, those landing on each other one corner
            var want = new List<Vector3d>();
            for (int k = 0; k < t.Corners.Count; k++)
            {
                Vector3d p = t.Corners[k] + at + (moved.Contains(k) ? delta : Vector3d.Zero);
                if (!want.Any(w => (w - p).Length < SolidDrag.Same)) want.Add(p);
            }
            m.Faces = faces;
            SolidMesher.Normalize(m);
            List<Vector3d> got = WorldCorners(m);
            string? sound = Sound(m.Faces!);
            if (sound != null) return sound;
            if (got.Count != want.Count) return $"{got.Count} corners, not {want.Count}";
            double off = want.Max(w => got.Min(g => (g - w).Length));
            if (off > 1e-4) return $"a corner {off:0.#####} from where it was dragged";
            double ongrid = got.Max(g => Math.Max(Math.Abs(g.X / grid - Math.Round(g.X / grid)), Math.Max(Math.Abs(g.Y / grid - Math.Round(g.Y / grid)), Math.Abs(g.Z / grid - Math.Round(g.Z / grid)))) * grid);
            if (ongrid > 1e-4) return $"a corner {ongrid:0.#####} off the grid";
            return "";
        }

        static void Chains()
        {
            // the review's shortest repro: four drags on a 4x2x4 box, the last left extra corners and refused every drag after
            MapMarker m = Placed(4, 1, -6, new Vector3(4, 2, 4));
            var steps = new (Vector3d[] Spots, Vector3d Delta)[]
            {
                (new[] { new Vector3d(2, 3, -4) }, new Vector3d(1.5, 0.25, -1)),
                (new[] { new Vector3d(6, 1, -8) }, new Vector3d(-0.5, -1, -1)),
                (new[] { new Vector3d(5.5, 0, -9), new Vector3d(6, 3, -8) }, new Vector3d(0, 0, -1)),
                (new[] { new Vector3d(6, 3, -9), new Vector3d(2, 3, -8) }, new Vector3d(1.25, 0.75, -1.5)),
            };
            var said = new List<string>();
            foreach ((Vector3d[] spots, Vector3d delta) in steps) said.Add(DragWorld(m, spots, delta, 0.25, out string? why) ?? $"refused: {why}");
            Check(said.All(x => x == ""), $"the review's four chained drags on a 4x2x4 box: each kept with exactly the dragged corners ({string.Join(" / ", said.Select(x => x == "" ? "ok" : x))})");
            // after it, small corner drags work again
            var rng = new Random(11);
            int tried = 0, kept = 0;
            for (int q = 0; q < 40; q++)
            {
                List<Vector3d> cs = WorldCorners(m);
                var probe = new MapMarker { Kind = m.Kind, ItemType = m.ItemType, X = m.X, Y = m.Y, Z = m.Z, Faces = m.Faces!.Select(f => f.Clone()).ToList() };
                Vector3d d = new Vector3d(rng.Next(-1, 2), rng.Next(-1, 2), rng.Next(-1, 2)) * 0.25;
                if (d == Vector3d.Zero) continue;
                tried++;
                if (DragWorld(probe, new[] { cs[rng.Next(cs.Count)] }, d, 0.25, out _) != null) kept++;
            }
            Check(kept * 4 >= tried, $"  then small corner drags on it are kept again ({kept} of {tried})");

            // seeded fuzzes like the review's: chains of up to 12 random corner / edge drags; every kept drag must give exactly
            // the dragged corners, on the grid. Grid steps on a 4x2x4 box (the review's), and Shift's fine steps (1/24 of the
            // 0.25 grid) on an 8x1x8 slab, where faces meet at much shallower angles
            Fuzz("0.25-grid", 20261127, 3000, new Vector3(4, 2, 4), 0.25, 6);
            Fuzz("fine-step (0.25 / 24)", 24, 1000, new Vector3(8, 1, 8), 0.25 / BlockWorld.Steps, 30);
        }

        static void Fuzz(string what, int seed, int chains, Vector3 size, double grid, int far)
        {
            var rng = new Random(seed);
            int accepted = 0, bad = 0, flat = 0;
            string? first = null;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            for (int c = 0; c < chains; c++)
            {
                MapMarker s = Placed(4, 1, -6, size);
                int len = rng.Next(1, 13);
                for (int k = 0; k < len; k++)
                {
                    SolidDrag.Topo t = SolidDrag.Topology(s.Faces!)!;
                    Vector3d at = At(s);
                    Vector3d[] spots;
                    if (rng.Next(2) == 0) spots = new[] { t.Corners[rng.Next(t.Corners.Count)] + at };
                    else
                    {
                        (int ea, int eb) = t.Edges[rng.Next(t.Edges.Count)];
                        spots = new[] { t.Corners[ea] + at, t.Corners[eb] + at };
                    }
                    var delta = new Vector3d(rng.Next(-far, far + 1), rng.Next(-far, far + 1), rng.Next(-far, far + 1)) * grid;
                    if (delta == Vector3d.Zero) continue;
                    var before = s.Faces!.Select(f => f.Clone()).ToList();
                    (float bx, float by, float bz) = (s.X, s.Y, s.Z);
                    string? r = DragWorld(s, spots, delta, grid, out string? why);
                    if (r == null)
                    {
                        if (why?.Contains("too flat") == true) flat++;
                        continue;
                    }
                    accepted++;
                    if (r == "") continue;
                    bad++;
                    first ??= $"chain {c} drag {k}: {r}";
                    (s.Faces, s.X, s.Y, s.Z) = (before, bx, by, bz);   // go on from the last good shape
                }
            }
            Check(bad == 0, $"{chains} seeded chains of up to 12 random {what} corner / edge drags: every kept drag has exactly the dragged corners, on the grid ({bad} of {accepted} wrong{(first == null ? "" : "; first: " + first)}; {flat} refused as meeting too flat; {sw.ElapsedMilliseconds} ms)");
        }
    }
}
