using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MphRecomp.Arenas.Editor;
using OpenTK.Mathematics;

namespace MphRead
{
    // -mmsurvey solid, part 3: brush tools B3 "carve solids" (docs/MAP_EDITOR.md 4c, owner GO 2026-11-27 [8a1962b7]) in Core
    // (SolidCarve). A doorway through a wall leaves 3 pieces, a cutter inside a block 6; the pieces are closed and convex,
    // don't overlap and add up to the target less the overlap; a miss, a touch, a sliver and too many faces are refused or
    // missed; a target inside the cutter is removed; paint follows the owner's rule; turned solids and a round cutter; the
    // pieces save and load; a carved doorway between two rooms gives one portal and none inside the pieces. The editor side
    // (the tool, targets, all-or-nothing, undo) runs in the editor: --mmscript with the carvecheck action.
    internal static class MapSolidCarveTest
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
            Console.WriteLine("solid carve (B3):");
            Doorway();
            Inside();
            Misses();
            Slivers();
            Paint();
            Turned();
            Round();
            Slice();
            Files();
            Portals();
            Console.WriteLine(_fails == 0 ? "solid carve: all ok" : $"solid carve: {_fails} FAILED");
            return _fails;
        }

        static MapMarker Solid(Vector3 at, Vector3 size, float yaw = 0, float pitch = 0, float roll = 0) => MapSolidTest.Solid(at, size, yaw, pitch, roll);

        // world volume of a solid (its triangles)
        static double Vol(MapMarker m) => MapSolidTest.MeshVolume(MapSolidTest.Tris(m));

        // the world volume two solids share
        static double Shared(MapMarker a, MapMarker b)
        {
            var polys = SolidCarve.Overlap(a.Faces!, SolidCarve.CutterIn(b, a));
            return polys == null ? 0 : SolidMesher.Volume(polys);
        }

        // closed + convex, no two pieces overlapping, volumes adding up
        static void Sound(string what, MapMarker target, MapMarker cutter, List<MapMarker> pieces)
        {
            string? bad = pieces.Select(p => MapSolidTest.Closed(p.Faces!)).FirstOrDefault(s => s != null);
            Check(bad == null, $"{what}: every piece closed, convex and flat{(bad != null ? $" ({bad})" : "")}");
            if (bad != null && Environment.GetEnvironmentVariable("MM_CARVE_DEBUG") == "1")
                foreach (MapMarker p in pieces.Where(p => MapSolidTest.Closed(p.Faces!) != null))
                    foreach ((List<Vector3d> poly, int f) in SolidMesher.Polygons(p.Faces!)) Console.WriteLine($"    face {f}: " + string.Join(" ", poly.Select(v => $"({v.X:0.#####},{v.Y:0.#####},{v.Z:0.#####})")));
            double most = 0;
            for (int i = 0; i < pieces.Count; i++)
                for (int j = i + 1; j < pieces.Count; j++) most = Math.Max(most, Shared(pieces[i], pieces[j]));
            Check(most < 1e-4, $"{what}: no two pieces overlap (most shared {most:0.######})");
            double want = Vol(target) - Shared(target, cutter), got = pieces.Sum(Vol);
            Check(Math.Abs(want - got) < 1e-3 * Math.Max(1, want), $"{what}: pieces add up to the target less the overlap ({got:0.####} vs {want:0.####})");
            double cut = pieces.Max(p => Shared(p, cutter));
            Check(cut < 1e-4, $"{what}: nothing of a piece is inside the cutter (most {cut:0.######})");
        }

        static List<MapMarker> Carve(MapMarker cutter, MapMarker target, out SolidCarve.Result r, out string? why)
        {
            r = SolidCarve.Carve(cutter, target, out List<MapMarker> pieces, out why);
            return pieces;
        }

        // a wall 8 wide, 4 high, 1 deep; a 2 x 3 door cutter reaching through it and below the floor
        static void Doorway()
        {
            Console.WriteLine("== a doorway through a wall");
            MapMarker wall = Solid(new Vector3(0, 0, 0), new Vector3(8, 4, 1));
            MapMarker door = Solid(new Vector3(0, -0.5f, 0), new Vector3(2, 3.5f, 2));
            List<MapMarker> pieces = Carve(door, wall, out var r, out string? why);
            Check(r == SolidCarve.Result.Carved && pieces.Count == 3, $"3 pieces ({r}, {pieces.Count}{(why != null ? ", " + why : "")})");
            if (pieces.Count != 3) return;
            Sound("doorway", wall, door, pieces);
            // two full-height sides and a lintel (upright faces first)
            var sizes = pieces.Select(p => $"{p.SX:0.##}x{p.SY:0.##}x{p.SZ:0.##}").OrderBy(s => s).ToList();
            Check(sizes.SequenceEqual(new[] { "2x1x1", "3x4x1", "3x4x1" }), $"two 3 x 4 sides and a 2 x 1 lintel ({string.Join(", ", sizes)})");
            // the second carve with the same cutter: nothing left to cut (the pieces only touch it)
            Check(pieces.All(p => SolidCarve.Carve(door, p, out _, out _) == SolidCarve.Result.Miss), "carving the pieces again with the same cutter: a miss (they only touch it)");
            // the cutter moved over: carves the side piece again (a second carve)
            MapMarker moved = door.Clone();
            moved.X += 2.5f;
            MapMarker side = pieces.First(p => p.X > 0 && p.SY > 3);
            List<MapMarker> again = Carve(moved, side, out var r2, out _);
            // the side is x 1..4, the moved cutter x 1.5..3.5 up to 3: a 0.5 post each side and a top over them
            Check(r2 == SolidCarve.Result.Carved && again.Count == 3, $"the cutter moved over carves the right side again: 3 pieces ({r2}, {again.Count})");
            if (again.Count == 3) Sound("second carve", side, moved, again);
        }

        // a 2 x 2 x 2 cutter inside an 8 x 8 x 8 block: 6 pieces; the cutter swallowing a small solid: removed
        static void Inside()
        {
            Console.WriteLine("== a cutter inside, a solid inside the cutter");
            MapMarker big = Solid(Vector3.Zero, new Vector3(8, 8, 8));
            MapMarker cutter = Solid(new Vector3(0, 3, 0), new Vector3(2, 2, 2));
            List<MapMarker> pieces = Carve(cutter, big, out var r, out _);
            Check(r == SolidCarve.Result.Carved && pieces.Count == 6, $"6 pieces ({r}, {pieces.Count})");
            if (pieces.Count == 6) Sound("inside", big, cutter, pieces);
            MapMarker small = Solid(new Vector3(0, 3.5f, 0), new Vector3(1, 1, 1));
            List<MapMarker> none = Carve(cutter, small, out var r2, out _);
            Check(r2 == SolidCarve.Result.Carved && none.Count == 0, $"a solid inside the cutter: carved to nothing (removed) ({r2}, {none.Count})");
            List<MapMarker> same = Carve(cutter, cutter.Clone(), out var r3, out _);
            Check(r3 == SolidCarve.Result.Carved && same.Count == 0, $"a copy in the same spot: removed ({r3}, {same.Count})");
        }

        static void Misses()
        {
            Console.WriteLine("== misses");
            MapMarker wall = Solid(Vector3.Zero, new Vector3(4, 4, 1));
            Check(SolidCarve.Carve(Solid(new Vector3(10, 0, 0), new Vector3(2, 2, 2)), wall, out _, out _) == SolidCarve.Result.Miss, "apart: a miss");
            Check(SolidCarve.Carve(Solid(new Vector3(0, 0, 1.5f), new Vector3(2, 2, 2)), wall, out _, out _) == SolidCarve.Result.Miss, "touching face to face: a miss");
            Check(SolidCarve.Carve(Solid(new Vector3(3, 0, 1.5f), new Vector3(2, 2, 2)), wall, out _, out _) == SolidCarve.Result.Miss, "touching on an edge: a miss");
            Check(!SolidCarve.BoxesMeet(Solid(new Vector3(0, 0, 1.5f), new Vector3(2, 2, 2)), wall), "the box pre-check: touching boxes don't meet");
            Check(SolidCarve.BoxesMeet(Solid(new Vector3(0, 0, 0.5f), new Vector3(2, 2, 2)), wall), "the box pre-check: overlapping boxes meet");
        }

        static void Slivers()
        {
            Console.WriteLine("== slivers and faces");
            MapMarker wall = Solid(Vector3.Zero, new Vector3(8, 4, 1));
            // the cutter's top 0.02 under the wall's: a 0.02 skin over the door (under MinThick 0.05)
            Carve(Solid(new Vector3(0, -0.5f, 0), new Vector3(2, 4.48f, 2)), wall, out var r, out string? why);
            Check(r == SolidCarve.Result.Refused && why!.Contains("thinner"), $"a 0.02 skin above the cut: refused ({r}: {why})");
            // the door 0.02 from the wall's end: a 0.02 post
            Carve(Solid(new Vector3(2.98f, -0.5f, 0), new Vector3(2, 3, 2)), wall, out r, out why);
            Check(r == SolidCarve.Result.Refused, $"a 0.02 post at the wall's end: refused ({r}: {why})");
            // a 0.1 skin (refused while MinThick was 0.25): allowed now
            List<MapMarker> skin = Carve(Solid(new Vector3(0, -0.5f, 0), new Vector3(2, 4.4f, 2)), wall, out r, out why);
            Check(r == SolidCarve.Result.Carved && skin.Count == 3, $"a 0.1 skin above the cut: carved ({r}, {skin.Count}{(why != null ? ", " + why : "")})");
            // exactly MinThick left: allowed
            List<MapMarker> ok = Carve(Solid(new Vector3(0, -0.5f, 0), new Vector3(2, 4.5f - SolidMesher.MinThick, 2)), wall, out r, out why);
            Check(r == SolidCarve.Result.Carved && ok.Count == 3, $"exactly {SolidMesher.MinThick} left over the door: carved ({r}, {ok.Count}{(why != null ? ", " + why : "")})");
            // a notch only 0.1 deep into the wall's face: the wall left 0.9 deep there, no sliver
            List<MapMarker> notch = Carve(Solid(new Vector3(0, 1, 0.9f), new Vector3(2, 2, 1)), wall, out r, out why);
            Check(r == SolidCarve.Result.Carved && notch.Count == 5, $"a shallow 0.1 notch in the face: 5 pieces (sides, over, under, behind), none thin ({r}, {notch.Count}{(why != null ? ", " + why : "")})");
            // a target with 30 faces, a slanted cutter adding more
            var target = new MapMarker { Kind = MapMarker.Shape, ItemType = MapMarker.ShapeCylinder, SX = 6, SY = 2, SZ = 6, Segments = 28 };
            target.ItemType = MapMarker.ShapeSolid;
            target.Faces = SolidMesher.FromShape(new MapMarker { Kind = MapMarker.Shape, ItemType = MapMarker.ShapeCylinder, SX = 6, SY = 2, SZ = 6, Segments = 30 });
            if (target.Faces == null) { Check(false, "a 30-sided cylinder solid"); return; }
            SolidMesher.Normalize(target);
            MapMarker slant = Solid(new Vector3(0, 1.5f, 0), new Vector3(1, 1, 1), 20, 30, 10);
            List<MapMarker> many = Carve(slant, target, out r, out why);
            Check(r == SolidCarve.Result.Refused ? why!.Contains("faces") || why.Contains("thinner") : many.All(p => p.Faces!.Count <= SolidMesher.FacesMax),
                $"a {target.Faces.Count}-face solid carved by a turned box: every piece within {SolidMesher.FacesMax} faces or refused ({r}{(why != null ? ": " + why : "")})");
        }

        static void Paint()
        {
            Console.WriteLine("== paint on the hole walls");
            // a wall with its own texture; the door cutter's +X face painted 5, the rest unpainted
            MapMarker wall = Solid(Vector3.Zero, new Vector3(8, 4, 1));
            wall.Tex = 9;
            wall.Faces![0].Tex = 3;   // the bottom face painted: kept
            MapMarker door = Solid(new Vector3(0, -0.5f, 0), new Vector3(2, 3.5f, 2));
            int px = door.Faces!.FindIndex(f => SolidMesher.Plane(f).N.X > 0.9);
            door.Faces[px].Tex = 5;
            door.Faces[px].Surf = 2;
            List<MapMarker> pieces = Carve(door, wall, out _, out _);
            SolidFace? Facing(MapMarker p, Vector3d n) => p.Faces!.FirstOrDefault(f => Vector3d.Dot(SolidMesher.Plane(f).N, n) > 0.99);
            MapMarker right = pieces.First(p => p.X > 1), left = pieces.First(p => p.X < -1), top = pieces.First(p => p.SY < 2);
            Check(Facing(right, -Vector3d.UnitX)?.Tex == 5 && Facing(right, -Vector3d.UnitX)?.Surf == 2, $"the hole wall from the painted cutter face: texture 5, surface 2 ({Facing(right, -Vector3d.UnitX)?.Tex}, {Facing(right, -Vector3d.UnitX)?.Surf})");
            Check(Facing(left, Vector3d.UnitX)?.Tex == 0, $"an unpainted cutter face on a wall with its own texture: the wall's own (face 0; got {Facing(left, Vector3d.UnitX)?.Tex})");
            Check(Facing(top, -Vector3d.UnitY)?.Tex == 0 && top.Tex == 9, "the lintel's underside: the wall's own texture (9)");
            Check(Facing(left, -Vector3d.UnitY)?.Tex == 3 && Facing(right, -Vector3d.UnitY)?.Tex == 3, "the wall's own painted faces keep their paint (bottom 3)");
            Check(pieces.All(p => p.Tex == 9), "every piece keeps the wall's own texture");
            // a wall painted face by face, no texture of its own: front + back 7 (most area), ends 4, top 6
            MapMarker painted = Solid(Vector3.Zero, new Vector3(8, 4, 1));
            foreach (SolidFace f in painted.Faces!)
            {
                Vector3d n = SolidMesher.Plane(f).N;
                f.Tex = Math.Abs(n.Z) > 0.9 ? 7 : Math.Abs(n.X) > 0.9 ? 4 : n.Y > 0.9 ? 6 : 0;
            }
            List<MapMarker> pp = Carve(Solid(new Vector3(0, -0.5f, 0), new Vector3(2, 3.5f, 2)), painted, out _, out _);
            MapMarker l2 = pp.First(p => p.X < -1), t2 = pp.First(p => p.SY < 2);
            Check(Facing(l2, Vector3d.UnitX)?.Tex == 7 && Facing(t2, -Vector3d.UnitY)?.Tex == 7,
                $"a wall painted face by face: the hole walls take the paint covering most of it (7; got {Facing(l2, Vector3d.UnitX)?.Tex}, {Facing(t2, -Vector3d.UnitY)?.Tex})");
            Check(Facing(l2, -Vector3d.UnitX)?.Tex == 4 && Facing(l2, Vector3d.UnitZ)?.Tex == 7, "its own faces keep theirs (end 4, front 7)");
        }

        static void Turned()
        {
            Console.WriteLine("== turned solids");
            MapMarker wall = Solid(new Vector3(3, 1, -2), new Vector3(8, 4, 1), 30);
            // a door cutter turned with the wall, put on the wall's middle
            Vector3 mid = SolidMesher.ToWorld(wall, new Vector3(0, -0.5f, 0));
            MapMarker door = Solid(mid, new Vector3(2, 3.5f, 2), 30);
            List<MapMarker> pieces = Carve(door, wall, out var r, out string? why);
            Check(r == SolidCarve.Result.Carved && pieces.Count == 3, $"a wall and door both turned 30 degrees: 3 pieces ({r}, {pieces.Count}{(why != null ? ", " + why : "")})");
            if (pieces.Count == 3) Sound("turned both", wall, door, pieces);
            // a level wall carved by a cutter turned 45 degrees about Y (a slanted doorway)
            MapMarker flat = Solid(Vector3.Zero, new Vector3(8, 4, 1));
            MapMarker slant = Solid(new Vector3(0, -0.5f, 0), new Vector3(1.5f, 3.5f, 1.5f), 45);
            List<MapMarker> sp = Carve(slant, flat, out r, out why);
            Check(r == SolidCarve.Result.Carved && sp.Count >= 3, $"a cutter turned 45 degrees: carved ({r}, {sp.Count} pieces{(why != null ? ", " + why : "")})");
            if (sp.Count >= 3) Sound("turned cutter", flat, slant, sp);
        }

        static void Round()
        {
            Console.WriteLine("== a round cutter (a cylinder made a free solid)");
            MapMarker wall = Solid(Vector3.Zero, new Vector3(8, 6, 1));
            // A 12-sided window leaves a small three-sided piece in each corner between two slanted cutter faces; its
            // depth grows with the window: 0.22 at 3 wide, 0.30 at 4 wide (both over MinThick 0.05; 3 was refused under the
            // old 0.25), so a small one is refused like a drag or slice would be
            foreach ((float size, bool ok) in new[] { (4f, true), (3f, true), (0.5f, false) })
            {
                MapMarker cyl = Cylinder(size, new Vector3(0, 3, 0));
                List<MapMarker> pieces = Carve(cyl, wall, out var r, out string? why);
                if (ok)
                {
                    Check(r == SolidCarve.Result.Carved && pieces.Count >= 4 && pieces.Count <= cyl.Faces!.Count,
                        $"a round window {size} wide: {pieces.Count} pieces, at most one per cutter face ({cyl.Faces!.Count}) ({r}{(why != null ? ", " + why : "")})");
                    if (pieces.Count > 0) Sound("round window", wall, cyl, pieces);
                }
                else
                    Check(r == SolidCarve.Result.Refused && why != null && why.Contains("thinner"),
                        $"a round window {size} wide: refused, its corner pieces would be thinner than {SolidMesher.MinThick} ({r}, {why})");
            }
        }

        // a 12-sided cylinder lying along Z (through a wall), made a free solid, centred on c
        static MapMarker Cylinder(float size, Vector3 c)
        {
            var cyl = new MapMarker { Kind = MapMarker.Shape, ItemType = MapMarker.ShapeCylinder, SX = size, SY = 3, SZ = size, Pitch = MathHelper.DegreesToRadians(90), Segments = 12 };
            cyl.Faces = SolidMesher.FromShape(cyl);
            cyl.ItemType = MapMarker.ShapeSolid;
            SolidMesher.Normalize(cyl);
            (Vector3 lo, Vector3 hi) = ShapeMesher.Bounds(cyl);
            Vector3 shift = c - (lo + hi) / 2;
            cyl.X += shift.X; cyl.Y += shift.Y; cyl.Z += shift.Z;
            return cyl;
        }

        // owner point 5: slice refuses the same thin pieces drag and carve do (every face, not only along the cut)
        static void Slice()
        {
            Console.WriteLine("== slice, drag and carve agree on thin pieces");
            List<SolidFace> box = SolidMesher.Box(new Vector3(4, 4, 4));
            // a slanted cut near a corner leaving a wedge 0.02 thick at one end and nothing at the other: refused (Split's own
            // depth check catches it before SolidCarve.PieceRefused, B2's every-face check, would); the slice must say no
            var cut = SolidMesher.Split(box, new(1.98, 0, -2), new(1.98, 4, -2), new(2.0, 0, 2), out string? why);
            bool thin = cut is var (a, b) && (SolidCarve.PieceRefused(SolidCarve.Trim(a)) != null || SolidCarve.PieceRefused(SolidCarve.Trim(b)) != null);
            Check(cut == null && !thin, $"a slice leaving a 0.02 wedge (under MinThick {SolidMesher.MinThick}): refused ({why})");
            var fine = SolidMesher.Split(box, new(0, 0, -2), new(0, 4, -2), new(0.5, 0, 2), out why);
            Check(fine != null, $"a slanted slice through the middle: kept ({why})");
        }

        static void Files()
        {
            Console.WriteLine("== carved pieces save and load");
            string dir = Path.Combine(Path.GetTempPath(), "mmcarve-" + Environment.ProcessId);
            Directory.CreateDirectory(dir);
            try
            {
                MapMarker wall = Solid(Vector3.Zero, new Vector3(8, 4, 1), 15);
                MapMarker door = Solid(SolidMesher.ToWorld(wall, new Vector3(0, -0.5f, 0)), new Vector3(2, 3.5f, 2), 15);
                door.Faces![2].Tex = 5;
                List<MapMarker> pieces = Carve(door, wall, out _, out _);
                var doc = new MapDocument { Name = "carve test" };
                doc.Markers.AddRange(pieces);
                doc.Markers.Add(door);
                string path = Path.Combine(dir, "carve.shproj");
                doc.Save(path);
                MapDocument back = MapDocument.Load(path)!;
                static string Text(IEnumerable<MapMarker> ms) => string.Join("|", ms.Select(m => $"{m.X:0.###},{m.Y:0.###},{m.Z:0.###},{m.Yaw:0.###}:" + string.Join(";", m.Faces!.Select(f => string.Join(",", f.P.Select(v => v.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture))) + $"/{f.Tex}/{f.Surf}/{f.Grip}"))));
                Check(Text(back.Markers) == Text(doc.Markers), $"save + load: {pieces.Count} pieces and the cutter, every face the same");
                // copies are independent of the target they came from
                pieces[0].Faces![0].Tex = 11;
                Check(pieces.Skip(1).All(p => p.Faces!.All(f => f.Tex != 11)) && wall.Faces!.All(f => f.Tex != 11), "the pieces' faces are their own (painting one paints no other)");
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch (IOException) { }
            }
        }

        // two rooms built of free solids with a solid wall between, a doorway carved through it: one portal, in the doorway;
        // none inside the pieces (their faces back to back: RoomParts.BackToBack)
        static void Portals()
        {
            Console.WriteLine("== auto room portals through a carved doorway");
            static RoomParts.Result? Parts(IEnumerable<MapMarker> ms)
            {
                var walls = ms.SelectMany(m => MapSolidTest.Of(MapSolidTest.Tris(m))).ToList();
                Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
                foreach ((Vector3 a, Vector3 b, Vector3 c) in walls)
                {
                    lo = Vector3.ComponentMin(lo, Vector3.ComponentMin(a, Vector3.ComponentMin(b, c)));
                    hi = Vector3.ComponentMax(hi, Vector3.ComponentMax(a, Vector3.ComponentMax(b, c)));
                }
                return RoomParts.Build(walls, new List<(Vector3, Vector3)>(), true, lo, hi, new List<MphRecomp.Arenas.ArenaModelWriter.Corner>(), out _);
            }
            static Vector3 Mid(MphRead.Formats.Collision.Portal q) => q.Points.Aggregate(Vector3.Zero, (s, p) => s + p) / q.Points.Count;
            var rooms = new List<MapMarker>
            {
                Solid(new Vector3(8.5f, -1, 4), new Vector3(19, 1, 10)), Solid(new Vector3(8.5f, 4, 4), new Vector3(19, 1, 10)),
                Solid(new Vector3(-0.5f, 0, 4), new Vector3(1, 4, 10)), Solid(new Vector3(17.5f, 0, 4), new Vector3(1, 4, 10)),
                Solid(new Vector3(8.5f, 0, -0.5f), new Vector3(17, 4, 1)), Solid(new Vector3(8.5f, 0, 8.5f), new Vector3(17, 4, 1)),
            };
            MapMarker wall = Solid(new Vector3(8.5f, 0, 4), new Vector3(1, 4, 8));
            RoomParts.Result? closed = Parts(rooms.Append(wall));
            Check(closed == null || closed.Portals.Count == 0, $"two rooms, a whole wall between: no portal ({closed?.Portals.Count ?? 0})");
            MapMarker door = Solid(new Vector3(8.5f, -0.5f, 4), new Vector3(2, 3.5f, 2));
            List<MapMarker> pieces = Carve(door, wall, out var r, out _);
            Check(r == SolidCarve.Result.Carved && pieces.Count == 3, $"the doorway carved: 3 pieces ({pieces.Count})");
            RoomParts.Result? two = Parts(rooms.Concat(pieces));
            bool door1 = two?.Portals.Count == 1 && Mid(two.Portals[0]) is var c && MathF.Abs(c.X - 8.5f) < 0.6f && MathF.Abs(c.Z - 4) < 0.6f;
            Check(two != null && two.Count == 2 && door1, $"a carved doorway: 2 room parts, 1 portal in the doorway ({two?.Count ?? 1} parts, {two?.Portals.Count ?? 0} portals:"
                + string.Concat(two?.Portals.Select(q => $" at ({Mid(q).X:0.##}, {Mid(q).Y:0.##}, {Mid(q).Z:0.##})") ?? Array.Empty<string>()) + ")");
            // a floor carved by a pit cutter into 4 pieces round a hole, standing in one room: no portal under the floor
            MapMarker slab = Solid(new Vector3(4, 0, 4), new Vector3(6, 1, 6));
            List<MapMarker> pit = Carve(Solid(new Vector3(4, -0.5f, 4), new Vector3(2, 2, 2)), slab, out _, out _);
            RoomParts.Result? floor = Parts(rooms.Concat(pieces).Concat(pit));
            bool under = floor?.Portals.Any(q => Mid(q) is var m && m.Y < 1 && m.X > 1 && m.X < 7 && m.Z > 1 && m.Z < 7) == true;
            Check(pit.Count == 4 && !under, $"a floor slab with a pit carved (4 pieces, {pit.Count}): no portal inside the slab ({floor?.Portals.Count ?? 0} portals)");
        }
    }
}
