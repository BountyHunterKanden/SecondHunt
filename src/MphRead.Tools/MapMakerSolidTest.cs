using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using MphRecomp.Arenas.Editor;
using OpenTK.Mathematics;

namespace MphRead
{
    // -mmsurvey solid: brush tools B1 (docs/MAP_EDITOR.md 4c) free solids in Core: slices keep the volume and give closed,
    // convex pieces; a pushed face stays one flat face; refusals give their reason; save / load and publish give the same
    // faces, and the published collision lies on them; the project-only "needs map maker N" number both ways; copies are
    // deep; the live mirror's copy of every shape kind is the mirror image of the original. The editor-side checks (Object
    // snap per kind, undo / redo through .shundo) run in the editor: --mmscript with the solidcheck action.
    internal static class MapSolidTest
    {
        static int _fails;

        static void Check(bool ok, string what)
        {
            Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what);
            if (!ok) _fails++;
        }

        internal static MapMarker Solid(Vector3 at, Vector3 size, float yawDeg = 0, float pitchDeg = 0, float rollDeg = 0)
        {
            var m = new MapMarker
            {
                Kind = MapMarker.Shape, ItemType = MapMarker.ShapeSolid, X = at.X, Y = at.Y, Z = at.Z,
                Yaw = MathHelper.DegreesToRadians(yawDeg), Pitch = MathHelper.DegreesToRadians(pitchDeg), Roll = MathHelper.DegreesToRadians(rollDeg),
                Faces = SolidMesher.Box(size),
            };
            SolidMesher.Normalize(m);
            return m;
        }

        static double Volume(IReadOnlyList<SolidFace> faces) => SolidMesher.Valid(faces, out var polys) ? SolidMesher.Volume(polys) : 0;

        // every edge in two polygons (closed), every corner behind every face (convex), each polygon on its own plane (flat)
        internal static string? Closed(IReadOnlyList<SolidFace> faces)
        {
            if (!SolidMesher.Valid(faces, out var polys)) return "not valid";
            var corners = SolidMesher.Corners(polys).ToList();
            foreach ((List<Vector3d> poly, int f) in polys)
            {
                (Vector3d n, double d) = SolidMesher.Plane(faces[f]);
                if (poly.Any(p => Math.Abs(Vector3d.Dot(n, p) - d) > 1e-4)) return $"face {f} not flat";
                if (corners.Any(c => Vector3d.Dot(n, c) - d > 1e-4)) return $"a corner outside face {f}";
            }
            string Key(Vector3d p) => $"{Math.Round(p.X, 3) + 0.0},{Math.Round(p.Y, 3) + 0.0},{Math.Round(p.Z, 3) + 0.0}";   // + 0.0: -0 prints "-0" (B3 [8a1962b7])
            var edges = new Dictionary<string, int>();
            foreach ((List<Vector3d> poly, _) in polys)
            {
                for (int k = 0; k < poly.Count; k++)
                {
                    string a = Key(poly[k]), b = Key(poly[(k + 1) % poly.Count]);
                    if (a == b) continue;
                    string e = string.CompareOrdinal(a, b) < 0 ? a + "|" + b : b + "|" + a;
                    edges[e] = edges.GetValueOrDefault(e) + 1;
                }
            }
            int open = edges.Count(e => e.Value != 2);
            return open == 0 ? null : $"{open} edges not shared by two faces";
        }

        internal static List<BlockMesher.Tri> Tris(MapMarker m)
        {
            var t = new List<BlockMesher.Tri>();
            ShapeMesher.Add(t, m, 0, null);
            return t;
        }

        // area by plane (normal and distance rounded): what two triangle sets cover, compared without caring how each face
        // was cut into triangles
        static Dictionary<string, double> Areas(IEnumerable<(Vector3 A, Vector3 B, Vector3 C)> tris)
        {
            var area = new Dictionary<string, double>();
            foreach ((Vector3 a, Vector3 b, Vector3 c) in tris)
            {
                Vector3 x = Vector3.Cross(b - a, c - a);
                float len = x.Length;
                if (len < 1e-6f) continue;
                Vector3 n = x / len;
                string key = $"{MathF.Round(n.X, 2) + 0f},{MathF.Round(n.Y, 2) + 0f},{MathF.Round(n.Z, 2) + 0f}@{MathF.Round(Vector3.Dot(n, a), 1) + 0f}";
                area[key] = area.GetValueOrDefault(key) + len / 2;
            }
            return area;
        }

        static string? SameAreas(Dictionary<string, double> a, Dictionary<string, double> b)
        {
            var bad = new List<string>();
            foreach (string k in a.Keys.Union(b.Keys))
            {
                double x = a.GetValueOrDefault(k), y = b.GetValueOrDefault(k);
                if (Math.Abs(x - y) > 1e-3 * Math.Max(1, Math.Max(x, y))) bad.Add($"plane {k}: {x:0.####} vs {y:0.####}");
            }
            return bad.Count == 0 ? null : string.Join("; ", bad);
        }

        internal static IEnumerable<(Vector3, Vector3, Vector3)> Of(IEnumerable<BlockMesher.Tri> t) => t.Select(x => (x.A, x.B, x.C));

        // the volume inside a closed triangle set (divergence theorem)
        internal static double MeshVolume(IEnumerable<BlockMesher.Tri> tris) => tris.Sum(t => Vector3.Dot(t.A, Vector3.Cross(t.B, t.C)) / 6.0);

        public static void Run()
        {
            _fails = 0;
            Slices();
            Pushes();
            FromShapes();
            Files();
            Copies();
            Mirrors();
            Portals();
            Console.WriteLine(_fails == 0 ? "solid: all ok" : $"solid: {_fails} FAILED");
        }

        static void Slices()
        {
            Console.WriteLine("== slices");
            var box = SolidMesher.Box(new Vector3(4, 3, 2));
            double whole = Volume(box);
            Check(Math.Abs(whole - 24) < 1e-6 && Closed(box) == null, $"a 4 x 3 x 2 box: volume {whole}, {Closed(box) ?? "closed and convex"}");
            (string Name, Vector3d A, Vector3d B, Vector3d C)[] cuts =
            {
                ("level at 1", new(0, 1, 0), new(0, 1, 1), new(1, 1, 0)),
                ("upright across X", new(0.5, 0, 0), new(0.5, 1, 0), new(0.5, 0, 1)),
                ("diagonal ramp", new(-2, 0, -1), new(2, 0, -1), new(-2, 3, 1)),
                ("corner to corner", new(-2, 0, -1), new(2, 3, 1), new(2, 0, -1)),
                ("slanted 3 ways", new(-1.2, 0.3, -1), new(1.7, 2.2, 0.4), new(0.1, 2.9, -0.7)),
            };
            foreach ((string name, Vector3d a, Vector3d b, Vector3d c) in cuts)
            {
                var r = SolidMesher.Split(box, a, b, c, out string? why);
                if (r is not var (pa, pb))
                {
                    Check(false, $"{name}: refused ({why})");
                    continue;
                }
                double va = Volume(pa), vb = Volume(pb);
                Check(Math.Abs(va + vb - whole) < 1e-4, $"{name}: pieces {va:0.####} + {vb:0.####} = {va + vb:0.####} (whole {whole})");
                Check(Closed(pa) == null && Closed(pb) == null, $"{name}: both pieces closed, convex, flat faces ({Closed(pa) ?? "ok"} / {Closed(pb) ?? "ok"})");
                // the two pieces' cut faces are the same polygon from both sides
                double cutA = SolidMesher.Polygons(pa).Where(p => p.Face == pa.Count - 1).Sum(p => PolyArea(p.Poly));
                double cutB = SolidMesher.Polygons(pb).Where(p => p.Face == pb.Count - 1).Sum(p => PolyArea(p.Poly));
                Check(cutA > 0.1 && Math.Abs(cutA - cutB) < 1e-4, $"{name}: the cut face is the same on both pieces ({cutA:0.###} / {cutB:0.###})");
                // slicing a piece again (pieces of pieces add up too)
                if (SolidMesher.Split(pa, new(0, 0.5, 0), new(0, 0.5, 1), new(1, 0.5, 0), out _) is var (qa, qb))
                    Check(Math.Abs(Volume(qa) + Volume(qb) - va) < 1e-4 && Closed(qa) == null && Closed(qb) == null, $"{name}: a piece sliced again keeps its volume");
            }
            // refusals
            Check(SolidMesher.Split(box, new(0, 5, 0), new(0, 5, 1), new(1, 5, 0), out string? miss) == null && miss == "the cut misses it", $"a cut over it is refused: {miss}");
            Check(SolidMesher.Split(box, new(0, 2.98, 0), new(0, 2.98, 1), new(1, 2.98, 0), out string? thin) == null && thin?.Contains($"thinner than {SolidMesher.MinThick}") == true,
                $"a cut 0.02 under its top is refused: {thin}");
            Check(SolidMesher.Split(box, new(0, 2.95, 0), new(0, 2.95, 1), new(1, 2.95, 0), out _) != null, $"a cut {SolidMesher.MinThick} under its top is allowed (the smallest piece)");
            Check(SolidMesher.Split(box, new(0, 2.9, 0), new(0, 2.9, 1), new(1, 2.9, 0), out _) != null, "a cut 0.1 under its top is allowed (refused while MinThick was 0.25)");
            Check(SolidMesher.Split(box, new(0, 1, 0), new(0, 1, 0), new(1, 1, 0), out string? flat) == null && flat?.Contains("no direction") == true, $"a cut with no direction: {flat}");
            // the face cap
            List<SolidFace> many = box;
            int made = 0;
            for (int k = 0; k < 40; k++)
            {
                double t = Math.Tau * k / 40;
                Vector3d n = new(Math.Cos(t), 0.2, Math.Sin(t));
                Vector3d p = n.Normalized() * 0.98 + new Vector3d(0, 1.5, 0);
                SolidFace f = SolidMesher.FaceOn(p, n);
                (Vector3d fn, double fd) = SolidMesher.Plane(f);
                Vector3d u = Vector3d.Cross(fn, Vector3d.UnitY).Normalized(), v = Vector3d.Cross(u, fn);
                if (SolidMesher.Split(many, p, p + v, p + u, out string? w) is var (ka, _)) { many = ka; made++; }
                else if (w?.Contains("at most") == true) break;
            }
            Check(many.Count <= SolidMesher.FacesMax && Closed(many) == null, $"chipped {made} times: {many.Count} faces (cap {SolidMesher.FacesMax}), still closed");
        }

        // auto room portals (RoomParts) next to free solids. Owner 11-26: a sliced ramp played black past its middle (the
        // two pieces' cut faces, back to back, made each piece's inside look like open space, and the back piece's inside
        // was taken for a doorway). A real doorway between two rooms must still split the map
        static void Portals()
        {
            Console.WriteLine("== auto room portals beside solids");
            static List<(Vector3, Vector3, Vector3)> All(params MapMarker[] ms) => ms.SelectMany(m => Of(Tris(m))).ToList();
            static RoomParts.Result? Parts(List<(Vector3, Vector3, Vector3)> walls)
            {
                Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
                foreach ((Vector3 a, Vector3 b, Vector3 c) in walls)
                {
                    lo = Vector3.ComponentMin(lo, Vector3.ComponentMin(a, Vector3.ComponentMin(b, c)));
                    hi = Vector3.ComponentMax(hi, Vector3.ComponentMax(a, Vector3.ComponentMax(b, c)));
                }
                return RoomParts.Build(walls, new List<(Vector3, Vector3)>(), true, lo, hi, new List<MphRecomp.Arenas.ArenaModelWriter.Corner>(), out _);
            }
            // the owner's map: a 4 x 2 x 6 wedge made a free solid, sliced upright across its middle, on a floor
            var wedge = new MapMarker { Kind = MapMarker.Shape, ItemType = MapMarker.ShapeWedge, SX = 4, SY = 2, SZ = 6 };
            List<SolidFace> faces = SolidMesher.FromShape(wedge)!;
            if (SolidMesher.Split(faces, new(0, 0, 0), new(0, 1, 0), new(1, 0, 0), out string? why) is not var (pa, pb))
            {
                Check(false, $"slice the wedge: refused ({why})");
                return;
            }
            MapMarker Piece(List<SolidFace> f) { var m = new MapMarker { Kind = MapMarker.Shape, ItemType = MapMarker.ShapeSolid, Faces = f.Select(x => x.Clone()).ToList() }; SolidMesher.Normalize(m); return m; }
            MapMarker floor = Solid(new Vector3(0, -1, 0), new Vector3(20, 1, 20));
            RoomParts.Result? sliced = Parts(All(floor, Piece(pa), Piece(pb)));
            Check(sliced == null || sliced.Portals.Count == 0, $"a sliced ramp on a floor: one room part ({sliced?.Portals.Count ?? 0} portals; was 1 through the high piece)");
            RoomParts.Result? whole = Parts(All(floor, Piece(faces)));
            Check(whole == null || whole.Portals.Count == 0, $"the whole ramp: one room part ({whole?.Portals.Count ?? 0} portals)");
            // two rooms (x 0..8 and 9..17, 4 high) through a 2 wide, 3 high doorway in the wall between, built of touching boxes
            MapMarker[] rooms =
            {
                Solid(new Vector3(8.5f, -1, 4), new Vector3(19, 1, 10)), Solid(new Vector3(8.5f, 4, 4), new Vector3(19, 1, 10)),
                Solid(new Vector3(-0.5f, 0, 4), new Vector3(1, 4, 10)), Solid(new Vector3(17.5f, 0, 4), new Vector3(1, 4, 10)),
                Solid(new Vector3(8.5f, 0, -0.5f), new Vector3(17, 4, 1)), Solid(new Vector3(8.5f, 0, 8.5f), new Vector3(17, 4, 1)),
                Solid(new Vector3(8.5f, 0, 1.5f), new Vector3(1, 4, 3)), Solid(new Vector3(8.5f, 0, 6.5f), new Vector3(1, 4, 3)),
                Solid(new Vector3(8.5f, 3, 4), new Vector3(1, 1, 2)),
            };
            RoomParts.Result? two = Parts(All(rooms));
            Vector3 at = two?.Portals.Count == 1 ? two.Portals[0].Points.Aggregate(Vector3.Zero, (s, p) => s + p) / 4 : Vector3.Zero;
            Check(two != null && two.Count == 2 && two.Portals.Count == 1 && MathF.Abs(at.X - 8.5f) < 0.6f && MathF.Abs(at.Z - 4) < 0.6f,
                $"two rooms and a doorway: {two?.Count ?? 1} room parts, {two?.Portals.Count ?? 0} portals, at ({at.X:0.##}, {at.Y:0.##}, {at.Z:0.##})");
            // the same rooms with a sliced ramp standing in one of them: still the doorway's portal only
            MapMarker p1 = Piece(pa), p2 = Piece(pb);
            p1.X += 4; p2.X += 4; p1.Z += 4; p2.Z += 4;
            RoomParts.Result? withRamp = Parts(All(rooms.Append(p1).Append(p2).ToArray()));
            // (the nook between the ramp's high end and the wall may get its own portal: open air, a doorway by the rule)
            static Vector3 Mid(MphRead.Formats.Collision.Portal q) => q.Points.Aggregate(Vector3.Zero, (s, p) => s + p) / q.Points.Count;
            bool door = withRamp?.Portals.Any(q => MathF.Abs(Mid(q).X - 8.5f) < 0.6f && MathF.Abs(Mid(q).Z - 4) < 0.6f) == true;
            bool through = withRamp?.Portals.Any(q => Mid(q) is var c && c.X > 2 && c.X < 6 && c.Y < 2 && c.Z > 1 && c.Z < 7) == true;
            Check(door && !through, $"the rooms with a sliced ramp in one: the doorway kept, no portal through the ramp ({withRamp?.Portals.Count ?? 0} portals:"
                + string.Concat(withRamp?.Portals.Select(q => $" at ({Mid(q).X:0.##}, {Mid(q).Y:0.##}, {Mid(q).Z:0.##})") ?? Array.Empty<string>()) + ")");

            // blocks (BlockMesher, as PLAY builds them). Owner's map.shproj 11-26: 7 portals inside its floor slab and a
            // solid tower. A big block's face is drawn whole when a smaller block covers only part of it, so the covered
            // part's front lies inside that block; one front point per face made the block's inside open air, and its
            // shape (two chambers and a neck) a doorway. Here: a solid "dumbbell" of 1-unit blocks (chambers 5 x 4 x 3, a
            // neck 2 x 3 x 2) standing on a floor of 2-unit blocks, whose top faces it covers in part
            // (tex: the dumbbell's blocks alternate two textures, so they stay 1-unit blocks and its inside has no faces)
            static void Block(BlockWorld w, float x, float y, float z, int units = 1, int tex = 0) => w.SetSolid(new Vector3i((int)((x - BlockWorld.Origin.X) / BlockWorld.Unit),
                (int)((y - BlockWorld.Origin.Y) / BlockWorld.Unit), (int)((z - BlockWorld.Origin.Z) / BlockWorld.Unit)), units * 4, true, merge: false, tex: tex);
            static List<(Vector3, Vector3, Vector3)> Faces(BlockWorld w) { w.MergeAll(); return Of(BlockMesher.Build(w)).ToList(); }
            var bell = new BlockWorld();
            for (int x = -2; x < 10; x += 2) for (int z = -2; z < 10; z += 2) Block(bell, x, -2, z, 2, 1 + (x + z) / 2 % 2 + 2);
            for (int x = 1; x < 6; x++)
            for (int y = 0; y < 4; y++)
            for (int z = 0; z < 8; z++)
            {
                bool neck = z == 3 || z == 4;
                if (!neck || (x >= 3 && x < 5 && y < 3)) Block(bell, x, y, z, 1, 1 + (x + y + z) % 2);
            }
            RoomParts.Result? bellParts = Parts(Faces(bell));
            Check(bellParts == null || bellParts.Portals.Count == 0, $"a solid of blocks standing on bigger floor blocks: no portal through its inside ({bellParts?.Portals.Count ?? 0} portals:"
                + string.Concat(bellParts?.Portals.Select(q => $" at ({Mid(q).X:0.##}, {Mid(q).Y:0.##}, {Mid(q).Z:0.##})") ?? Array.Empty<string>()) + "; was 1 through the neck)");
            // two rooms of blocks (x 0..8 and 9..17, 4 high) through a 2 wide, 3 high doorway, on a floor of big blocks that
            // the walls cover in part: the doorway's portal still splits them
            var blocks = new BlockWorld();
            for (int x = -8; x < 24; x += 8) for (int z = -8; z < 16; z += 8) Block(blocks, x, -8, z, 8);
            for (int x = -1; x < 19; x++)
            for (int y = 0; y < 5; y++)
            for (int z = -1; z < 10; z++)
            {
                bool shell = x == -1 || x == 18 || z == -1 || z == 9 || y == 4;
                bool wall = x == 8 && !(z >= 3 && z < 5 && y < 3);
                if (shell || wall) Block(blocks, x, y, z);
            }
            RoomParts.Result? blockRooms = Parts(Faces(blocks));
            Vector3 bat = blockRooms?.Portals.Count == 1 ? Mid(blockRooms.Portals[0]) : Vector3.Zero;
            Check(blockRooms != null && blockRooms.Count == 2 && blockRooms.Portals.Count == 1 && MathF.Abs(bat.X - 8.5f) < 0.6f && MathF.Abs(bat.Z - 4) < 0.6f,
                $"two block rooms and a doorway on big floor blocks: {blockRooms?.Count ?? 1} room parts, {blockRooms?.Portals.Count ?? 0} portals:"
                + string.Concat(blockRooms?.Portals.Select(q => $" at ({Mid(q).X:0.##}, {Mid(q).Y:0.##}, {Mid(q).Z:0.##})") ?? Array.Empty<string>()));
        }

        static double PolyArea(List<Vector3d> poly)
        {
            Vector3d s = Vector3d.Zero;
            for (int k = 1; k + 1 < poly.Count; k++) s += Vector3d.Cross(poly[k] - poly[0], poly[k + 1] - poly[0]);
            return s.Length / 2;
        }

        // the wheel's push (MapEditorScreen.SolidWheel): the face's three points moved one step along its main axis
        static List<SolidFace> Push(List<SolidFace> faces, int fi, double step)
        {
            var copy = faces.Select(f => f.Clone()).ToList();
            (Vector3d n, _) = SolidMesher.Plane(copy[fi]);
            Vector3d abs = new(Math.Abs(n.X), Math.Abs(n.Y), Math.Abs(n.Z));
            int k = abs.Y >= abs.X && abs.Y >= abs.Z ? 1 : abs.X >= abs.Z ? 0 : 2;
            for (int q = 0; q < 3; q++) copy[fi].P[q * 3 + k] += (float)(step * Math.Sign(n[k]));
            return copy;
        }

        static void Pushes()
        {
            Console.WriteLine("== face pushes");
            var box = SolidMesher.Box(new Vector3(4, 3, 2));
            var r = SolidMesher.Split(box, new(-2, 0, -1), new(2, 0, -1), new(-2, 3, 1), out _)!.Value;
            List<SolidFace> ramp = r.B;   // the piece under the slope
            int slope = ramp.Count - 1;
            (Vector3d n0, _) = SolidMesher.Plane(ramp[slope]);
            List<SolidFace> pushed = Push(ramp, slope, 0.5);
            (Vector3d n1, double d1) = SolidMesher.Plane(pushed[slope]);
            Check(Vector3d.Dot(n0, n1) > 1 - 1e-9, $"the slanted face keeps its slant ({n0} -> {n1})");
            Check(Closed(pushed) == null, $"pushed out: still closed and convex, every face flat ({Closed(pushed) ?? "ok"})");
            var poly = SolidMesher.Polygons(pushed).First(p => p.Face == slope).Poly;
            Check(poly.All(p => Math.Abs(Vector3d.Dot(n1, p) - d1) < 1e-5), $"the pushed face is one flat face ({poly.Count} corners on its plane)");
            Check(Volume(pushed) > Volume(ramp), $"it grew: {Volume(ramp):0.###} -> {Volume(pushed):0.###}");
            // a push through the far side fails Valid (the editor refuses it)
            List<SolidFace> through = Push(SolidMesher.Box(new Vector3(2, 2, 2)), 1, -2.5);
            Check(!SolidMesher.Valid(through, out _), "a top pushed below the bottom is no solid (refused)");
        }

        static void FromShapes()
        {
            Console.WriteLine("== wedge / cylinder made free solids");
            foreach ((int type, string name) in new[] { (MapMarker.ShapeWedge, "wedge"), (MapMarker.ShapeCylinder, "cylinder") })
            {
                var preset = new MapMarker { Kind = MapMarker.Shape, ItemType = type, X = 3, Y = 1, Z = -2, SX = 3, SY = 2, SZ = 4,
                    Yaw = MathHelper.DegreesToRadians(30), Pitch = MathHelper.DegreesToRadians(15) };
                List<BlockMesher.Tri> before = Tris(preset);
                MapMarker solid = preset.Clone();
                solid.Faces = SolidMesher.FromShape(solid);
                Check(solid.Faces != null, $"{name}: made a solid");
                if (solid.Faces == null) continue;
                solid.ItemType = MapMarker.ShapeSolid;
                SolidMesher.Normalize(solid);
                List<BlockMesher.Tri> after = Tris(solid);
                Check(Math.Abs(MeshVolume(before) - MeshVolume(after)) < 1e-3, $"{name}: same volume ({MeshVolume(before):0.###} / {MeshVolume(after):0.###})");
                Check(SameAreas(Areas(Of(before)), Areas(Of(after))) is not string bad, $"{name}: the same faces in the same places ({SameAreas(Areas(Of(before)), Areas(Of(after))) ?? "ok"})");
            }
            var arch = new MapMarker { Kind = MapMarker.Shape, ItemType = MapMarker.ShapeArch, SX = 4, SY = 4, SZ = 1 };
            Check(SolidMesher.FromShape(arch) == null, "an arch isn't one convex piece (no Make it a free solid)");
        }

        static MapDocument Doc(params MapMarker[] shapes)
        {
            var doc = new MapDocument { Name = "Solid Test", World = new BlockWorld() };   // no starter floor: only the solids
            doc.Markers.Add(new MapMarker { Kind = MapMarker.Spawn, X = 0, Y = 3.5f, Z = 0 });
            doc.Markers.AddRange(shapes);
            return doc;
        }

        static string FacesText(IEnumerable<MapMarker> ms) => string.Join(";", ms.Where(m => m.IsSolid).Select(m =>
            $"{m.X},{m.Y},{m.Z},{m.Yaw}:" + string.Join("/", m.Faces!.Select(f => string.Join(",", f.P) + $"#{f.Tex}.{f.Surf}.{f.Grip}"))));

        static void Files()
        {
            Console.WriteLine("== save / load, publish, needs map maker");
            string dir = Path.Combine(Path.GetTempPath(), "mmsolid-" + Environment.ProcessId);
            Directory.CreateDirectory(dir);
            try
            {
                MapMarker floor = Solid(new Vector3(0, 0, 0), new Vector3(16, 1, 16));
                MapMarker ramp = Solid(new Vector3(4, 1, 0), new Vector3(4, 3, 2), 30);
                var cut = SolidMesher.Split(ramp.Faces!, new(-2, 0, -1), new(2, 0, -1), new(-2, 3, 1), out _)!.Value;
                ramp.Faces = cut.B;
                SolidMesher.Normalize(ramp);
                ramp.Faces[^1].Tex = 7;
                ramp.Faces[0].Surf = 3;
                ramp.Faces[1].Grip = 2;
                MapDocument doc = Doc(floor, ramp);
                string path = Path.Combine(dir, "solid.shproj");
                doc.Save(path);
                MapDocument back = MapDocument.Load(path)!;
                Check(FacesText(back.Markers) == FacesText(doc.Markers), "save + load: every face's points, texture, surface and grip the same");
                Check(back.NeedsEditor == 1, $"the project says it needs map maker {back.NeedsEditor} (1: free solids, no face tiling / nudge)");
                // B4: a face with its own tiling or nudge needs map maker 2 (an older one would draw it wrong)
                MapDocument tiled = Doc(floor.Clone(), ramp.Clone());
                tiled.Markers[1].Faces![0].Tile = 3;
                tiled.Markers[1].Faces![1].Uv = 5 | 2 << 16;
                string tpath = Path.Combine(dir, "tiled.shproj");
                tiled.Save(tpath);
                MapDocument tback = MapDocument.Load(tpath)!;
                Check(tback.NeedsEditor == 2 && MapDocument.EditorLevel == 2 && tback.Markers[1].Faces![0].Tile == 3 && tback.Markers[1].Faces![1].Uv == (5 | 2 << 16),
                    $"a solid face with its own tiling / nudge: saved and read back, the project needs map maker {tback.NeedsEditor}");
                using (ZipArchive z = ZipFile.OpenRead(path))
                using (var sr = new StreamReader(z.GetEntry("map.json")!.Open()))
                {
                    string json = sr.ReadToEnd();
                    Check(json.Contains("\"Version\": " + MapDocument.CurrentVersion) && json.Contains("\"NeedsEditor\": 1"), $"map.json: map version {MapDocument.CurrentVersion} (unchanged), NeedsEditor 1");
                }
                // a project without solids doesn't carry the number
                string plain = Path.Combine(dir, "plain.shproj");
                Doc(new MapMarker { Kind = MapMarker.Shape, ItemType = MapMarker.ShapeWedge, SX = 2, SY = 2, SZ = 2 }).Save(plain);
                using (ZipArchive z = ZipFile.OpenRead(plain))
                using (var sr = new StreamReader(z.GetEntry("map.json")!.Open()))
                    Check(!sr.ReadToEnd().Contains("NeedsEditor"), "a project with no free solids has no NeedsEditor (older map makers read it as before)");
                // a project from a newer map maker is refused with the usual message
                string newer = Path.Combine(dir, "newer.shproj");
                File.Copy(path, newer);
                Rewrite(newer, "map.json", j => j.Replace("\"NeedsEditor\": 1", "\"NeedsEditor\": 3"));
                string? refused = null;
                try { MapDocument.Load(newer); } catch (InvalidDataException e) { refused = e.Message; }
                Check(refused?.StartsWith("made by a newer SECOND HUNT") == true, $"a project needing map maker 3 is refused: {refused}");

                // publish: the public copy plays from baked faces; its collision lies on the solids' faces
                doc.AllowRemix = true;
                TextureLibrary? textures = TextureLibrary.Load();
                MapPublish.Result pub = MapPublish.Publish(doc, textures, dir);
                MapPublish.Loaded loaded = MapPublish.Load(pub.Path);
                var want = new List<BlockMesher.Tri>();
                ShapeMesher.Add(want, floor, 0, null);
                ShapeMesher.Add(want, ramp, 1, null);
                Check(SameAreas(Areas(Of(want)), Areas(Of(loaded.Baked.Drawn))) is not string d1, $"published faces cover what the editor draws ({SameAreas(Areas(Of(want)), Areas(Of(loaded.Baked.Drawn))) ?? "same area on every plane"})");
                var col = loaded.Baked.Collision.SelectMany(c => Enumerable.Range(1, Math.Max(0, c.Points.Count - 2)).Select(k => (c.Points[0], c.Points[k], c.Points[k + 1]))).ToList();
                // B4 [44a67de5]: less the faces where two pieces touch (the ramp's bottom and the floor under it), which
                // MapCompiler.CollisionFaces leaves out of collision; laying flat faces out again keeps the area
                var wantCol = MapCompiler.CollisionFaces(want.ToList(), want.Count, doc.Markers, out _);
                Check(SameAreas(Areas(Of(wantCol)), Areas(col)) is not string d2, $"published collision = the drawn faces less where pieces touch ({SameAreas(Areas(Of(wantCol)), Areas(col)) ?? "same area on every plane"}; {col.Count} triangles)");
                Check(loaded.Info.Settings.NeedsEditor == 0 && !loaded.Info.Settings.Markers.Any(m => m.Kind == MapMarker.Shape),
                    "the public copy carries no shapes and no NeedsEditor (any build that plays maps plays it)");
                Check(loaded.Info.Settings.Version == MapDocument.CurrentVersion, $"the public copy's map version is {loaded.Info.Settings.Version} (unchanged)");
                MapDocument? master = MapPublish.ReadProject(pub.Path);
                Check(master != null && FacesText(master.Markers) == FacesText(doc.Markers) && master.NeedsEditor == 1, "the remix copy inside it keeps the solids and says map maker 1");
                // a remix copy from a newer map maker is refused too (the master/ prefix reads through MapDocument.Read)
                string fake = Path.Combine(dir, "master.zip");
                using (var z = ZipFile.Open(fake, ZipArchiveMode.Create))
                {
                    MapDocument m2 = Doc(ramp.Clone());
                    m2.Write(z, "master/");
                }
                Rewrite(fake, "master/map.json", j => j.Replace("\"NeedsEditor\": 1", "\"NeedsEditor\": 3"));
                refused = null;
                try { using ZipArchive z = ZipFile.OpenRead(fake); MapDocument.Read(z, "master/"); } catch (InvalidDataException e) { refused = e.Message; }
                Check(refused?.StartsWith("made by a newer SECOND HUNT") == true, $"a remix copy needing map maker 3 is refused: {refused}");
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch (IOException) { }
            }
        }

        static void Rewrite(string zipPath, string entry, Func<string, string> edit)
        {
            using ZipArchive z = ZipFile.Open(zipPath, ZipArchiveMode.Update);
            ZipArchiveEntry e = z.GetEntry(entry)!;
            string text;
            using (var sr = new StreamReader(e.Open())) text = sr.ReadToEnd();
            e.Delete();
            using var sw = new StreamWriter(z.CreateEntry(entry).Open());
            sw.Write(edit(text));
        }

        static void Copies()
        {
            Console.WriteLine("== copies are deep");
            MapMarker a = Solid(new Vector3(1, 0, 1), new Vector3(2, 2, 2));
            string before = FacesText(new[] { a });
            MapMarker b = a.Clone();
            b.Faces![1].P[1] += 1;   // push the copy's top
            b.Faces![0].Tex = 9;
            var cut = SolidMesher.Split(b.Faces, new(0, 0.5, 0), new(0, 0.5, 1), new(1, 0.5, 0), out _)!.Value;
            b.Faces = cut.A;
            Check(FacesText(new[] { a }) == before, "a copy (Ctrl+D, paste, undo snapshots all Clone) pushed, painted and sliced: the original unchanged");
            MapDocument d = Doc(a);
            MapDocument s = d.CloneSettings();
            s.Markers.First(m => m.IsSolid).Faces![2].P[0] -= 1;
            Check(FacesText(d.Markers) == before, "a settings copy (CloneSettings) changed: the original unchanged");
        }

        // MapEditorScreen.Mirror's syms (where x, z from the middle go)
        static readonly (string Name, Func<Vector2, Vector2> P)[] Syms =
        {
            ("across X", p => new(-p.X, p.Y)), ("across Z", p => new(p.X, -p.Y)), ("half turn", p => new(-p.X, -p.Y)),
            ("quarter turn", p => new(-p.Y, p.X)), ("three quarters", p => new(p.Y, -p.X)),
        };

        static void Mirrors()
        {
            Console.WriteLine("== live mirror copies of shapes and solids");
            MapMarker sliced = Solid(new Vector3(5, 1, 3), new Vector3(4, 3, 2), 30, 15, 45);
            sliced.Faces = SolidMesher.Split(sliced.Faces!, new(-1.2, 0.3, -1), new(1.7, 2.2, 0.4), new(0.1, 2.9, -0.7), out _)!.Value.A;
            SolidMesher.Normalize(sliced);
            var bent = new MapMarker { Kind = MapMarker.Shape, ItemType = MapMarker.ShapeWedge, X = 4, Y = 0, Z = 6, SX = 2, SY = 2, SZ = 3,
                Yaw = MathHelper.DegreesToRadians(45), Bend = new float[24] };
            // as Alt+wheel bends one: the +X face's top edge (corners 3 and 7) out along X (the face stays flat)
            bent.Bend[3 * 3] = 0.3f;
            bent.Bend[7 * 3] = 0.3f;
            MapMarker[] shapes =
            {
                new() { Kind = MapMarker.Shape, ItemType = MapMarker.ShapeWedge, X = 3, Y = 0, Z = 5, SX = 2, SY = 2, SZ = 4, Yaw = MathHelper.DegreesToRadians(30), Pitch = MathHelper.DegreesToRadians(15), Roll = MathHelper.DegreesToRadians(45) },
                new() { Kind = MapMarker.Shape, ItemType = MapMarker.ShapeCylinder, X = -3, Y = 1, Z = 7, SX = 2, SY = 3, SZ = 2, Yaw = MathHelper.DegreesToRadians(15), Pitch = MathHelper.DegreesToRadians(30) },
                new() { Kind = MapMarker.Shape, ItemType = MapMarker.ShapeArch, X = 6, Y = 0, Z = -4, SX = 4, SY = 4, SZ = 1, Yaw = MathHelper.DegreesToRadians(60) },
                new() { Kind = MapMarker.Shape, ItemType = MapMarker.ShapeStairs, X = -5, Y = 0, Z = -6, SX = 2, SY = 2, SZ = 3, Yaw = MathHelper.DegreesToRadians(105), Roll = MathHelper.DegreesToRadians(15) },
                bent, sliced,
            };
            foreach (MapMarker m in shapes)
            {
                string name = m.IsSolid ? "free solid (sliced, turned 3 ways)" : MapMarker.ShapeNames[m.ItemType].ToLowerInvariant() + (m.Bend != null ? " (bent)" : "");
                List<BlockMesher.Tri> orig = Tris(m);
                foreach ((string sym, Func<Vector2, Vector2> p) in Syms)
                {
                    Vector3 W(Vector3 v)
                    {
                        Vector2 q = p(new Vector2(v.X, v.Z));
                        return new Vector3(q.X, v.Y, q.Y);
                    }
                    MapMarker k = m.Clone();
                    (k.X, k.Y, k.Z) = (W(new Vector3(m.X, m.Y, m.Z)).X, m.Y, W(new Vector3(m.X, m.Y, m.Z)).Z);
                    SolidMesher.MirrorShape(k, p);
                    var want = orig.Select(t => (W(t.A), W(t.B), W(t.C))).ToList();
                    List<BlockMesher.Tri> got = Tris(k);
                    string? bad = SameAreas(Areas(Of(got)), Flip(want, p));
                    Check(bad == null, $"{name}, {sym}: the copy is the mirror image ({bad ?? "same faces, facing out"})");
                }
            }
        }

        // the wanted triangles' areas by plane, turned to face out (a mirror reverses the corners' order)
        static Dictionary<string, double> Flip(List<(Vector3 A, Vector3 B, Vector3 C)> tris, Func<Vector2, Vector2> p)
        {
            Vector2 ax = p(Vector2.UnitX), az = p(Vector2.UnitY);
            bool mirror = ax.X * az.Y - ax.Y * az.X < 0;
            return Areas(mirror ? tris.Select(t => (t.A, t.C, t.B)) : tris);
        }
    }
}
