using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using MphRecomp.Arenas.Editor;
using MphRecomp.Render;
using OpenTK.Mathematics;

namespace MphRead
{
    // -mmsurvey guard: the E10a game-room guard (MapGuard) on imports made from the game's own rooms (whole, one chunk, moved,
    // turned and scaled: each must be refused, naming that room), on Combat Hall copied every way Copies tries (turned 90,
    // on its side, scaled, halves, split per texture like a Quake import, inside an original scene: each refused), and on
    // made-up originals including the shapes that falsely matched before 11-28 (a flat strip, an item box, stairs: each
    // must pass). -mmsurvey guardcopies runs Copies on seven rooms with the smallest share still refused.
    internal static class MapGuardTest
    {
        public static void Run()
        {
            var rooms = MapElements.Rooms();
            var pick = new[] { 0, 3, rooms.Count / 2, rooms.Count - 1 }.Where(i => i < rooms.Count).Distinct().Select(i => rooms[i].Name).ToList();
            int extra = 0;
            if (rooms.FirstOrDefault(r => MapElements.RoomLabel(r).Contains("MP3 PROVING GROUND")) is { } hall) extra += Copies(hall.Name, new Random(5), sweep: false);
            extra += Originals(new Random(9));
            var rng = new Random(77);
            int fails = 0;
            foreach (string room in pick)
            {
                MapElements.Piece? piece = MapElements.Get(room, null);
                if (piece == null) { Console.WriteLine($"{room}: can't read, skipped"); continue; }
                List<float> pos = Positions(piece);
                Matrix4 move = Matrix4.CreateScale(0.4f + (float)rng.NextDouble() * 2) * Matrix4.CreateRotationY((float)rng.NextDouble() * 6)
                    * Matrix4.CreateRotationX((float)rng.NextDouble() * 0.5f) * Matrix4.CreateTranslation(rng.Next(-50, 50), rng.Next(-5, 5), rng.Next(-50, 50));
                fails += Expect(room + " whole, moved", Moved(pos, move), refuse: true, room);
                // one chunk: the triangles on one side of the room's middle
                float mid = (piece.Min.X + piece.Max.X) / 2;
                var chunk = new List<float>();
                for (int i = 0; i + 9 <= pos.Count; i += 9) if (pos[i] < mid) chunk.AddRange(pos.Skip(i).Take(9));
                fails += Expect(room + " half, moved", Moved(chunk, move), refuse: true, room);
            }
            fails += extra;
            Console.WriteLine(fails == 0 ? "map guard: all pass" : $"map guard: {fails} FAIL");
            Environment.ExitCode = fails == 0 ? 0 : 1;
        }

        // -mmsurvey guardcopies: the full copy sweep (every case in Copies on seven rooms of different shapes, plus the
        // smallest part still refused) and the made-up originals; the before / after numbers in docs/MAP_EDITOR.md 9.2
        public static void CopySweep()
        {
            int fails = 0;
            foreach (string room in SweepRooms()) fails += Copies(room, new Random(5), sweep: true);
            fails += Originals(new Random(9));
            Console.WriteLine(fails == 0 ? "guardcopies: all pass" : $"guardcopies: {fails} FAIL");
            Environment.ExitCode = fails == 0 ? 0 : 1;
        }

        // Combat Hall, the flattest MP arena, and others of different shapes (open, tall, small, campaign)
        static List<string> SweepRooms()
        {
            var rooms = MapElements.Rooms();
            var names = new List<string>();
            void Add(string label)
            {
                var r = rooms.FirstOrDefault(x => MapElements.RoomLabel(x).Contains(label));
                if (r != null && !names.Contains(r.Name)) names.Add(r.Name);
            }
            Add("MP3 PROVING GROUND"); Add("MP14 OUTER REACH"); Add("MP13 ACCELERATOR"); Add("MP9 CRYOCHASM"); Add("UNIT1_C1"); Add("UNIT2_RM8");
            string? flat = null;
            float best = 0;
            foreach (var r in rooms.Where(r => r.Multiplayer))
            {
                MapElements.Piece? piece = MapElements.Get(r.Name, null);
                if (piece == null) continue;
                float f = FlatShare(Positions(piece));
                if (f > best) (best, flat) = (f, r.Name);
            }
            if (flat != null && !names.Contains(flat)) names.Insert(1, flat);
            Console.WriteLine($"flattest MP arena: {MapElements.RoomLabel(flat ?? "?")} ({best * 100:0}% of its area in one plane)");
            return names;
        }

        // the share of the area in its biggest plane
        static float FlatShare(List<float> pos)
        {
            var planes = new Dictionary<(int, int, int, int), float>();
            float total = 0;
            for (int i = 0; i + 9 <= pos.Count; i += 9)
            {
                Vector3 a = new(pos[i], pos[i + 1], pos[i + 2]), b = new(pos[i + 3], pos[i + 4], pos[i + 5]), c = new(pos[i + 6], pos[i + 7], pos[i + 8]);
                Vector3 n = Vector3.Cross(b - a, c - a);
                float area = n.Length / 2;
                if (area < 1e-7f) continue;
                n.Normalize();
                if (n.X < -1e-4f || (MathF.Abs(n.X) <= 1e-4f && (n.Y < -1e-4f || (MathF.Abs(n.Y) <= 1e-4f && n.Z < 0)))) n = -n;
                var k = ((int)MathF.Round(n.X * 20), (int)MathF.Round(n.Y * 20), (int)MathF.Round(n.Z * 20), (int)MathF.Round(Vector3.Dot(n, a) * 4));
                planes[k] = planes.GetValueOrDefault(k) + area;
                total += area;
            }
            return total > 0 ? planes.Values.Max() / total : 0;
        }

        // the triangles of a room, one list per batch (a batch is one material: what a Quake import's per-texture pieces are)
        static List<List<float>> ByTexture(MapElements.Piece piece)
        {
            var o = new List<List<float>>();
            foreach (GeometryBaker.Batch b in piece.Batches)
            {
                if (b.Additive) continue;
                var pos = new List<float>();
                for (int v = 0; v + b.Stride <= b.Verts.Count; v += b.Stride) pos.AddRange(b.Verts.Skip(v).Take(3));
                if (pos.Count >= 9) o.Add(pos);
            }
            return o;
        }

        // a share of the room's triangles: the first by X (a slab), or scattered (each triangle kept at random). By count,
        // not area: a few huge floor triangles can hold 40% of a room's area
        static List<float> Part(List<float> pos, float share, bool slab, Random rng)
        {
            var tris = new List<(float X, int I)>();
            for (int i = 0; i + 9 <= pos.Count; i += 9) tris.Add(((pos[i] + pos[i + 3] + pos[i + 6]) / 3, i));
            var o = new List<float>();
            if (slab) foreach (var t in tris.OrderBy(t => t.X).Take((int)MathF.Round(share * tris.Count))) o.AddRange(pos.Skip(t.I).Take(9));
            else foreach (var t in tris) if (rng.NextDouble() < share) o.AddRange(pos.Skip(t.I).Take(9));
            return o;
        }

        // a copy of one room in every way below; each must be refused naming the room. sweep: also the smallest slab and
        // scattered share still refused
        static int Copies(string room, Random rng, bool sweep)
        {
            MapElements.Piece? piece = MapElements.Get(room, null);
            if (piece == null) { Console.WriteLine($"{room}: can't read, skipped"); return 0; }
            List<float> pos = Positions(piece);
            string label = MapElements.RoomLabel(room);
            Console.WriteLine($"-- {label}: {pos.Count / 9} tris, {ByTexture(piece).Count} textures, {FlatShare(pos) * 100:0}% in one plane");
            Matrix4 move = Matrix4.CreateRotationY(0.7f + (float)rng.NextDouble()) * Matrix4.CreateTranslation(rng.Next(-50, 50), rng.Next(-5, 5), rng.Next(-50, 50));
            Matrix4 turn90 = Matrix4.CreateRotationY(MathF.PI / 2) * Matrix4.CreateTranslation(30, 0, -12);
            Matrix4 side = Matrix4.CreateRotationX(MathF.PI / 2) * Matrix4.CreateTranslation(0, 40, 0);
            int fails = 0;
            List<float[]> Split(List<List<float>> parts, Matrix4 m) => parts.Select(x => Moved(x, m)).ToList();
            fails += Expect(room + " whole, moved", Moved(pos, move), true, room);
            fails += Expect(room + " whole, turned 90", Moved(pos, turn90), true, room);
            fails += Expect(room + " whole, on its side", Moved(pos, side), true, room);
            fails += Expect(room + " whole, scaled x3", Moved(pos, Matrix4.CreateScale(3) * move), true, room);
            fails += Expect(room + " whole, scaled x0.2", Moved(pos, Matrix4.CreateScale(0.2f) * move), true, room);
            fails += Expect(room + " half (slab), moved", Moved(Part(pos, 0.5f, true, rng), move), true, room);
            fails += Expect(room + " half (scattered), moved", Moved(Part(pos, 0.5f, false, rng), move), true, room);
            fails += ExpectPieces(room + " split per texture, turned 90", Split(ByTexture(piece), turn90), true, room);
            fails += ExpectPieces(room + " split per texture, half (slab)",
                Split(ByTexture(piece).Select(t => Part(t, 0.5f, true, rng)).Where(t => t.Count >= 9).ToList(), move), true, room);
            // the copy inside a bigger original scene: made-up terrain and boxes around it, as other pieces
            fails += ExpectPieces(room + " inside an original scene", new List<float[]> { Moved(pos, move), Terrain(60, rng), Boxes(80, rng) }, true, room);
            if (sweep)
            {
                foreach (bool slab in new[] { true, false })
                {
                    float smallest = float.NaN;
                    foreach (float f in new[] { 0.6f, 0.5f, 0.4f, 0.3f, 0.25f, 0.2f, 0.15f, 0.1f, 0.05f, 0.02f })
                    {
                        float[] part = Moved(Part(pos, f, slab, rng), move);
                        if (Refused(new List<float[]> { part }, out _)) { smallest = f; continue; }
                        MapGuard.Found b = MapGuard.Survey(new[] { MeshImport.Make("part", "rock", part) }).FirstOrDefault();
                        Console.WriteLine($"   {(slab ? "slab" : "scattered")} {f * 100:0}% ({part.Length / 9} tris) passes: best {b.Room} covers {b.Cover * 100:0}% "
                            + $"(area {b.AreaCover * 100:0}%, triangles {b.CountCover * 100:0}%), {b.Flat * 100:0}% in one plane");
                        break;
                    }
                    Console.WriteLine($"   smallest {(slab ? "slab" : "scattered")} share refused: {(float.IsNaN(smallest) ? "none of 60%" : $"{smallest * 100:0}%")}");
                }
            }
            return fails;
        }

        // made-up originals shaped like what real Quake maps and Blender files are made of; each must pass
        static int Originals(Random rng)
        {
            int fails = 0;
            fails += Expect("made-up terrain", Terrain(60, rng), refuse: false, null);
            fails += Expect("made-up sphere", Sphere(24, 48), refuse: false, null);
            fails += Expect("made-up boxes", Boxes(80, rng), refuse: false, null);
            // a Quake liquid / floor face cut into a strip of squares (lq_e0m4's lava strip scored 86% on Combat Hall)
            fails += Expect("flat strip of 16 squares", Grid(16, 1, 0.95f), refuse: false, null);
            fails += Expect("flat floor 12x12 squares", Grid(12, 12, 1), refuse: false, null);
            fails += Expect("flat floor 40x30 rectangles", Grid(40, 30, 1.6f), refuse: false, null);
            // a Quake item box (the ammo boxes scored 53-76%) and a plain room, steps, per texture like a Quake import
            fails += ExpectPieces("item box per texture", BoxPieces(new Vector3(0.6f), 3), refuse: false, null);
            fails += ExpectPieces("box room per texture", RoomPieces(24, 6, 18), refuse: false, null);
            fails += ExpectPieces("stairs + walls per texture", Stairs(), refuse: false, null);
            return fails;
        }

        static float[] Grid(int nx, int nz, float ratio)
        {
            var o = new List<float>();
            for (int z = 0; z < nz; z++) for (int x = 0; x < nx; x++)
                Quad(o, new(x * ratio, 0, z), new((x + 1) * ratio, 0, z), new((x + 1) * ratio, 0, z + 1), new(x * ratio, 0, z + 1));
            return o.ToArray();
        }

        // a box with every face split n x n, one piece per pair of faces (top + bottom, sides, ends)
        static List<float[]> BoxPieces(Vector3 size, int n)
        {
            var top = new List<float>();
            var sides = new List<float>();
            var ends = new List<float>();
            for (int i = 0; i < n; i++) for (int j = 0; j < n; j++)
            {
                float u0 = (float)i / n, u1 = (float)(i + 1) / n, v0 = (float)j / n, v1 = (float)(j + 1) / n;
                foreach (float y in new[] { 0f, size.Y })
                    Quad(top, new(u0 * size.X, y, v0 * size.Z), new(u1 * size.X, y, v0 * size.Z), new(u1 * size.X, y, v1 * size.Z), new(u0 * size.X, y, v1 * size.Z));
                foreach (float x in new[] { 0f, size.X })
                    Quad(sides, new(x, u0 * size.Y, v0 * size.Z), new(x, u1 * size.Y, v0 * size.Z), new(x, u1 * size.Y, v1 * size.Z), new(x, u0 * size.Y, v1 * size.Z));
                foreach (float z in new[] { 0f, size.Z })
                    Quad(ends, new(u0 * size.X, v0 * size.Y, z), new(u1 * size.X, v0 * size.Y, z), new(u1 * size.X, v1 * size.Y, z), new(u0 * size.X, v1 * size.Y, z));
            }
            return new List<float[]> { top.ToArray(), sides.ToArray(), ends.ToArray() };
        }

        // a w x h x d room cut into 1-unit squares: floor, ceiling and walls as three pieces, with a doorway
        static List<float[]> RoomPieces(int w, int h, int d)
        {
            var floor = new List<float>();
            var ceil = new List<float>();
            var walls = new List<float>();
            for (int x = 0; x < w; x++) for (int z = 0; z < d; z++)
            {
                Quad(floor, new(x, 0, z), new(x + 1, 0, z), new(x + 1, 0, z + 1), new(x, 0, z + 1));
                Quad(ceil, new(x, h, z), new(x, h, z + 1), new(x + 1, h, z + 1), new(x + 1, h, z));
            }
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    if (!(y < 3 && x >= w / 2 - 1 && x <= w / 2)) Quad(walls, new(x, y, 0), new(x, y + 1, 0), new(x + 1, y + 1, 0), new(x + 1, y, 0));
                    Quad(walls, new(x, y, d), new(x + 1, y, d), new(x + 1, y + 1, d), new(x, y + 1, d));
                }
                for (int z = 0; z < d; z++)
                {
                    Quad(walls, new(0, y, z), new(0, y, z + 1), new(0, y + 1, z + 1), new(0, y + 1, z));
                    Quad(walls, new(w, y, z), new(w, y + 1, z), new(w, y + 1, z + 1), new(w, y, z + 1));
                }
            }
            return new List<float[]> { floor.ToArray(), ceil.ToArray(), walls.ToArray() };
        }

        // a flight of steps with side walls: treads, risers and walls as three pieces
        static List<float[]> Stairs()
        {
            var treads = new List<float>();
            var risers = new List<float>();
            var walls = new List<float>();
            float w = 4, run = 0.5f, rise = 0.25f;
            for (int i = 0; i < 24; i++)
            {
                float y = i * rise, z = i * run;
                Quad(risers, new(0, y, z), new(0, y + rise, z), new(w, y + rise, z), new(w, y, z));
                Quad(treads, new(0, y + rise, z), new(0, y + rise, z + run), new(w, y + rise, z + run), new(w, y + rise, z));
                foreach (float x in new[] { 0f, w }) Quad(walls, new(x, 0, z), new(x, 0, z + run), new(x, y + rise + 1, z + run), new(x, y + rise + 1, z));
            }
            return new List<float[]> { treads.ToArray(), risers.ToArray(), walls.ToArray() };
        }

        static bool Refused(List<float[]> pieces, out string said)
        {
            var markers = new List<MapMarker>();
            int k = 0;
            foreach (float[] pos in pieces)
            {
                MeshImport.Piece p = MeshImport.Make($"piece {k++}", "rock", pos);
                MeshImport.Register(p);
                markers.Add(new MapMarker { Kind = MapMarker.Mesh, Part = p.Key });
            }
            try { said = MapGuard.Check(markers); return false; }
            catch (MapGuard.Refused ex) { said = ex.Message; return true; }
        }

        static int ExpectPieces(string what, List<float[]> pieces, bool refuse, string? room)
        {
            var clock = Stopwatch.StartNew();
            bool refused = Refused(pieces, out string said);
            bool ok = refused == refuse;   // a copy may name a room built from the same geometry (Alimbic Gardens = Combat Hall)
            if (said.Length > 150) said = said[..150] + "...";
            Console.WriteLine($"{(ok ? refuse && !said.Contains(room!) ? "ok* " : "ok  " : "FAIL")} {what} ({pieces.Count} pieces, {pieces.Sum(p => p.Length) / 9} tris, {clock.Elapsed.TotalSeconds:0.00} s): {said}");
            return ok ? 0 : 1;
        }

        // -mmsurvey guardfile file=<a;b;c or a folder>: real import files through the guard (Check's verdict + time, and every
        // piece scoring 20%+ on a room)
        public static void Files(string arg)
        {
            var files = new List<string>();
            foreach (string f in arg.Split(';', StringSplitOptions.RemoveEmptyEntries))
                if (System.IO.Directory.Exists(f)) files.AddRange(System.IO.Directory.GetFiles(f).Where(x => !x.EndsWith(".lmp") && !x.EndsWith(".mtl") && !x.EndsWith(".png")).OrderBy(x => x));
                else files.Add(f);
            int refused = 0;
            foreach (string f in files)
            {
                List<MeshImport.Piece> ps = MeshImport.Load(f);
                foreach (MeshImport.Piece p in ps) MeshImport.Register(p);
                var markers = ps.Select(p => new MapMarker { Kind = MapMarker.Mesh, Part = p.Key }).ToList();
                var clock = Stopwatch.StartNew();
                string said;
                try { said = "PASS " + MapGuard.Check(markers); }
                catch (MapGuard.Refused ex) { said = "REFUSED " + ex.Message[..Math.Min(90, ex.Message.Length)]; refused++; }
                Console.WriteLine($"{System.IO.Path.GetFileName(f)} ({ps.Count} pieces, {ps.Sum(p => p.Pos.Length / 9)} tris, {clock.Elapsed.TotalSeconds:0.00} s): {said}");
                foreach (MapGuard.Found s in MapGuard.Survey(ps).Take(3))
                    Console.WriteLine($"    {s.Room}: covers {s.Cover * 100:0}% (area {s.AreaCover * 100:0}%, triangles {s.CountCover * 100:0}%, {s.Hits} hit), "
                        + $"{s.Flat * 100:0}% in one plane, {s.ImportShare * 100:0}% of the import landed; anchor {s.Piece}");
            }
            Console.WriteLine($"guardfile: {refused} of {files.Count} refused");
        }

        static List<float> Positions(MapElements.Piece piece)
        {
            var pos = new List<float>();
            foreach (GeometryBaker.Batch b in piece.Batches)
            {
                if (b.Additive) continue;
                for (int v = 0; v + b.Stride <= b.Verts.Count; v += b.Stride) pos.AddRange(b.Verts.Skip(v).Take(3));
            }
            return pos;
        }

        static float[] Moved(List<float> pos, Matrix4 m)
        {
            var o = new float[pos.Count];
            for (int i = 0; i + 3 <= pos.Count; i += 3)
            {
                Vector3 p = Vector3.TransformPosition(new Vector3(pos[i], pos[i + 1], pos[i + 2]), m);
                (o[i], o[i + 1], o[i + 2]) = (p.X, p.Y, p.Z);
            }
            return o;
        }

        static int Expect(string what, float[] pos, bool refuse, string? room)
        {
            MeshImport.Piece p = MeshImport.Make(what, "rock", pos);
            MeshImport.Register(p);
            var markers = new List<MapMarker> { new() { Kind = MapMarker.Mesh, Part = p.Key } };
            var clock = Stopwatch.StartNew();
            string? said;
            bool refused;
            try { said = MapGuard.Check(markers); refused = false; }
            catch (MapGuard.Refused ex) { said = ex.Message; refused = true; }
            bool ok = refused == refuse;   // a copy may name a room built from the same geometry (Alimbic Gardens = Combat Hall)
            Console.WriteLine($"{(ok ? refuse && !said.Contains(room!) ? "ok* " : "ok  " : "FAIL")} {what} ({pos.Length / 9} tris, {clock.Elapsed.TotalSeconds:0.00} s): {said}");
            return ok ? 0 : 1;
        }

        static void Quad(List<float> o, Vector3 a, Vector3 b, Vector3 c, Vector3 d)
        {
            foreach (Vector3 v in new[] { a, b, c, a, c, d }) { o.Add(v.X); o.Add(v.Y); o.Add(v.Z); }
        }

        static float[] Terrain(int n, Random rng)
        {
            var h = new float[n + 1, n + 1];
            for (int z = 0; z <= n; z++) for (int x = 0; x <= n; x++) h[x, z] = MathF.Sin(x * 0.3f) * 2 + MathF.Cos(z * 0.21f) * 3 + (float)rng.NextDouble() * 0.4f;
            var o = new List<float>();
            for (int z = 0; z < n; z++) for (int x = 0; x < n; x++)
                Quad(o, new(x, h[x, z], z), new(x + 1, h[x + 1, z], z), new(x + 1, h[x + 1, z + 1], z + 1), new(x, h[x, z + 1], z + 1));
            return o.ToArray();
        }

        static float[] Sphere(int rings, int segs)
        {
            Vector3 P(int r, int s) => new(MathF.Sin(MathF.PI * r / rings) * MathF.Cos(MathF.Tau * s / segs) * 5,
                MathF.Cos(MathF.PI * r / rings) * 5, MathF.Sin(MathF.PI * r / rings) * MathF.Sin(MathF.Tau * s / segs) * 5);
            var o = new List<float>();
            for (int r = 0; r < rings; r++) for (int s = 0; s < segs; s++) Quad(o, P(r, s), P(r + 1, s), P(r + 1, s + 1), P(r, s + 1));
            return o.ToArray();
        }

        // plain boxes of random sizes: the right triangles every room is full of, so the strictest made-up case
        static float[] Boxes(int count, Random rng)
        {
            var o = new List<float>();
            for (int k = 0; k < count; k++)
            {
                Vector3 lo = new(rng.Next(-40, 40), rng.Next(0, 10), rng.Next(-40, 40));
                Vector3 hi = lo + new Vector3(rng.Next(1, 8), rng.Next(1, 6), rng.Next(1, 8));
                Vector3 V(int i) => new((i & 1) != 0 ? hi.X : lo.X, (i & 2) != 0 ? hi.Y : lo.Y, (i & 4) != 0 ? hi.Z : lo.Z);
                Quad(o, V(0), V(1), V(3), V(2)); Quad(o, V(4), V(6), V(7), V(5)); Quad(o, V(0), V(4), V(5), V(1));
                Quad(o, V(2), V(3), V(7), V(6)); Quad(o, V(0), V(2), V(6), V(4)); Quad(o, V(1), V(5), V(7), V(3));
            }
            return o.ToArray();
        }
    }
}
