using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using MphRecomp.Arenas.Editor;
using OpenTK.Mathematics;

namespace MphRead
{
    // -mmsurvey pack: MAP_EDITOR.md 9.3 step T1 (texture packs). Headless checks on a small map with an imported mesh:
    // a pack-less map publishes and compiles exactly as before T1 (hashes recorded from the pre-T1 code), and the pack
    // checks (round trip, hash naming, caps, missing-pack fallback) once the pack code is in.
    //   -mmsurvey packgolden   prints the pack-less hashes (run on the pre-T1 code to record Golden* below)
    internal static class MapPackTest
    {
        // recorded 2026-11-27 from the tree before T1's edits (-mmsurvey packgolden): 69bc15d96de4b2e0 / 192449633ede4f1c /
        // 8ee1d3faf91815a6. Re-recorded 2026-11-28 [44a67de5] for B4's collision seam pass (MapCompiler.CollisionFaces lays flat
        // collision out again); with that pass off the three still match the pre-T1 values, so nothing else moved them
        const string GoldenPublic = "b3b32939945c11e9";
        const string GoldenRoom = "50a82bc6c7426e81";
        const string GoldenPlay = "6c2fe15620f40937";

        static string Hex(byte[] b) => Convert.ToHexString(SHA256.HashData(b))[..16].ToLowerInvariant();

        // a terrain grid of quads (made-up ground, like an imported Blender floor), size x size cells of `cell` units
        internal static float[] Grid(int size, float cell, float bump)
        {
            var pos = new List<float>();
            float H(int x, int z) => bump * MathF.Sin(x * 0.7f) * MathF.Cos(z * 0.5f);
            for (int z = 0; z < size; z++)
            {
                for (int x = 0; x < size; x++)
                {
                    Vector3 a = new(x * cell, H(x, z), z * cell), b = new((x + 1) * cell, H(x + 1, z), z * cell),
                        c = new((x + 1) * cell, H(x + 1, z + 1), (z + 1) * cell), d = new(x * cell, H(x, z + 1), (z + 1) * cell);
                    foreach (Vector3 v in new[] { a, d, c, a, c, b }) { pos.Add(v.X); pos.Add(v.Y); pos.Add(v.Z); }
                }
            }
            return pos.ToArray();
        }

        // a small map: four starts on a block floor, an imported terrain piece and a box piece beside it (group "terrain.glb")
        internal static (MapDocument Doc, List<MeshImport.Piece> Pieces) Map(string name, int gridSize = 12)
        {
            var doc = new MapDocument { Name = name, Author = "Tester", Modes = new List<string> { "Battle" }, MapVersion = 1, MapId = "packtest0000000000000000000000001" };
            for (int x = -6; x < 6; x++)
            {
                for (int z = -6; z < 6; z++) doc.World.SetSolid(new Vector3i(256 + x * 8, 120, 256 + z * 8), 8, true);   // 2-unit blocks, tops at y 0
            }
            for (int i = 0; i < 4; i++) doc.Markers.Add(new MapMarker { Kind = MapMarker.Spawn, X = -8 + 5 * i, Y = 0.5f, Z = 4 * (i % 2) });
            var pieces = new List<MeshImport.Piece>
            {
                MeshImport.Make("ground / rock", "rock", Grid(gridSize, 1.5f, 0.4f)),
                MeshImport.Make("crate", "metal", Box(new Vector3(-2, 0, -2), new Vector3(2, 3, 2))),
            };
            foreach (MeshImport.Piece p in pieces)
            {
                MeshImport.Register(p);
                doc.Markers.Add(new MapMarker { Kind = MapMarker.Mesh, Part = p.Key, Room = "terrain.glb", X = p.Name == "crate" ? -14 : 2, Y = 0, Z = p.Name == "crate" ? -14 : 2 });
            }
            doc.Imports = new List<MapImport> { new MapImport { Group = "terrain.glb", File = "terrain.glb", Kind = "mesh" } };
            doc.Rights = new MapRights { Groups = { "terrain.glb" }, Source = "made up for the T1 test" };
            return (doc, pieces);
        }

        internal static float[] Box(Vector3 lo, Vector3 hi)
        {
            var pos = new List<float>();
            void Quad(Vector3 a, Vector3 b, Vector3 c, Vector3 d)
            {
                foreach (Vector3 v in new[] { a, b, c, a, c, d }) { pos.Add(v.X); pos.Add(v.Y); pos.Add(v.Z); }
            }
            Vector3 P(int x, int y, int z) => new(x == 0 ? lo.X : hi.X, y == 0 ? lo.Y : hi.Y, z == 0 ? lo.Z : hi.Z);
            Quad(P(0, 1, 0), P(0, 1, 1), P(1, 1, 1), P(1, 1, 0));   // top
            Quad(P(0, 0, 1), P(1, 0, 1), P(1, 1, 1), P(0, 1, 1));   // +z
            Quad(P(1, 0, 0), P(0, 0, 0), P(0, 1, 0), P(1, 1, 0));   // -z
            Quad(P(1, 0, 1), P(1, 0, 0), P(1, 1, 0), P(1, 1, 1));   // +x
            Quad(P(0, 0, 0), P(0, 0, 1), P(0, 1, 1), P(0, 1, 0));   // -x
            return pos.ToArray();
        }

        // the public copy's content without what changes every publish (the time, the random creator key and its signature)
        internal static string PublicHash(string path)
        {
            using ZipArchive zip = ZipFile.OpenRead(path);
            using var all = new MemoryStream();
            foreach (ZipArchiveEntry e in zip.Entries.Where(e => e.FullName != "signature.json").OrderBy(e => e.FullName, StringComparer.Ordinal))
            {
                using Stream s = e.Open();
                using var ms = new MemoryStream();
                s.CopyTo(ms);
                byte[] data = ms.ToArray();
                if (e.FullName == "public.json")
                {
                    string json = Encoding.UTF8.GetString(data);
                    json = Regex.Replace(json, "\"(Published|Creator)\": \"[^\"]*\"", "\"$1\": \"\"");
                    data = Encoding.UTF8.GetBytes(json);
                }
                all.Write(Encoding.UTF8.GetBytes(e.FullName + "\n"));
                all.Write(data);
            }
            return Hex(all.ToArray());
        }

        // the room files a compile wrote (model, animation, collision), hashed together
        internal static string RoomHash(string folder)
        {
            using var all = new MemoryStream();
            foreach (string kind in new[] { "_Model.bin", "_Anim.bin", "_Collision.bin" })
            {
                string f = Directory.GetFiles(folder, "mm*" + kind).Single();
                all.Write(File.ReadAllBytes(f));
            }
            return Hex(all.ToArray());
        }

        internal static (string Public, string Room, string Play) PlainHashes(string dir, TextureLibrary? tex)
        {
            (MapDocument doc, _) = Map("Pack Golden");
            string pub = Path.Combine(dir, "golden");
            if (Directory.Exists(pub)) Directory.Delete(pub, true);
            MapPublish.Result r = MapPublish.Publish(doc, tex, pub);
            string room = Path.Combine(dir, "golden-room"), play = Path.Combine(dir, "golden-play");
            MapPublish.Compile(MapPublish.Load(r.Path), room, tex, false);
            MapMarker first = doc.Markers.First(m => m.Kind == MapMarker.Spawn);
            MapCompiler.Compile(doc.World, play, new Vector3(first.X, first.Y + 0.05f, first.Z), first.Yaw, tex, lavaDamage: doc.LavaDamage,
                autoPortals: doc.AutoPortals, markers: doc.Markers, lighting: MapLighting.From(doc));
            return (PublicHash(r.Path), RoomHash(room), RoomHash(play));
        }

        // a made-up picture: bricks in a hue of their own with grain (so it needs the whole palette), holes when holes is set
        internal static MapTexturePack.Source Picture(int index, int w, int h, bool holes = false)
        {
            var rgba = new byte[w * h * 4];
            var rng = new Random(1000 + index);
            float hue = index * 0.137f % 1f;
            (float r, float g, float b) = (0.5f + 0.5f * MathF.Cos(6.283f * hue), 0.5f + 0.5f * MathF.Cos(6.283f * (hue - 0.333f)), 0.5f + 0.5f * MathF.Cos(6.283f * (hue - 0.667f)));
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int row = y * 8 / h, bx = (x + (row % 2) * w / 8) * 4 / w;
                    bool mortar = y * 8 % h < h / 32 + 1 || (x + (row % 2) * w / 8) * 4 % w < w / 64 + 1;
                    float shade = mortar ? 0.25f : 0.55f + 0.35f * (float)rng.NextDouble() + 0.1f * ((row + bx) % 3);
                    int i = (y * w + x) * 4;
                    rgba[i] = (byte)Math.Clamp(r * shade * 255, 0, 255);
                    rgba[i + 1] = (byte)Math.Clamp(g * shade * 255, 0, 255);
                    rgba[i + 2] = (byte)Math.Clamp(b * shade * 255, 0, 255);
                    rgba[i + 3] = (byte)(holes && mortar ? 0 : 255);
                }
            }
            return new MapTexturePack.Source { Key = $"test-picture-{index}-{w}x{h}{(holes ? "-holes" : "")}", Name = $"picture {index}", Width = w, Height = h, Rgba = rgba };
        }

        // UVs from the piece's own positions (planar, along y), `size` units a repeat: the made-up stand-in for a file's UVs
        internal static float[] PlanarUv(float[] pos, float size)
        {
            var uv = new float[pos.Length / 3 * 2];
            for (int t = 0; t + 8 < pos.Length; t += 9)
            {
                Vector3 a = new(pos[t], pos[t + 1], pos[t + 2]), b = new(pos[t + 3], pos[t + 4], pos[t + 5]), c = new(pos[t + 6], pos[t + 7], pos[t + 8]);
                Vector3 n = Vector3.Cross(b - a, c - a);
                n = new Vector3(MathF.Abs(n.X), MathF.Abs(n.Y), MathF.Abs(n.Z));
                for (int k = 0; k < 3; k++)
                {
                    float x = pos[t + k * 3], y = pos[t + k * 3 + 1], z = pos[t + k * 3 + 2];
                    (float u, float v) = n.Y >= n.X && n.Y >= n.Z ? (x, z) : n.X >= n.Z ? (z, -y) : (x, -y);
                    uv[t / 9 * 6 + k * 2] = u / size;
                    uv[t / 9 * 6 + k * 2 + 1] = v / size;
                }
            }
            return uv;
        }

        internal static bool ModelHas(string folder, string text)
        {
            byte[] model = File.ReadAllBytes(Directory.GetFiles(folder, "mm*_Model.bin").Single());
            return model.AsSpan().IndexOf(Encoding.ASCII.GetBytes(text)) >= 0;
        }

        static byte[] Entry(string shmap, string name)
        {
            using ZipArchive zip = ZipFile.OpenRead(shmap);
            ZipArchiveEntry? e = zip.GetEntry(name);
            if (e == null) return Array.Empty<byte>();
            using Stream s = e.Open();
            using var ms = new MemoryStream();
            s.CopyTo(ms);
            return ms.ToArray();
        }

        public static void Run(string root)
        {
            int fails = 0;
            void Check(bool ok, string what)
            {
                Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what);
                if (!ok) fails++;
            }
            string dir = Path.GetFullPath(Path.Combine(root, "pack"));
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.CreateDirectory(dir);
            TextureLibrary? tex = TextureLibrary.Load();
            Check(tex != null, "the texture library (the player's own import)");

            // ---- a map without pictures: exactly as before T1 ----
            (string gp, string gr, string gplay) = PlainHashes(dir, tex);
            Check(gp == GoldenPublic, $"pack-less public copy unchanged: {gp} (before T1 {GoldenPublic})");
            Check(gr == GoldenRoom, $"pack-less shared-match room unchanged: {gr} (before T1 {GoldenRoom})");
            Check(gplay == GoldenPlay, $"pack-less PLAY room unchanged: {gplay} (before T1 {GoldenPlay})");
            Check(!Encoding.UTF8.GetString(Entry(Directory.GetFiles(Path.Combine(dir, "golden"), "*.shmap").Single(), "public.json")).Contains("\"Pack\""),
                "pack-less public.json has no Pack field");
            Check(Directory.GetFiles(Path.Combine(dir, "golden"), "*" + MapTexturePack.Extension).Length == 0, "pack-less: no pack file written");

            // ---- conversion: sizes, palette, see-through ----
            MapTexturePack.PackTexture big = MapTexturePack.Convert(Picture(1, 1024, 300));
            Check(big.Width == 256 && big.Height == 256 && big.Format == MphRead.TextureFormat.Palette8Bit && big.Opaque && big.Palette.Length <= 256,
                $"1024x300 -> {big.Width}x{big.Height} {big.Format}, {big.Palette.Length} colours");
            MapTexturePack.PackTexture small = MapTexturePack.Convert(Picture(2, 40, 20, holes: true));
            Check(small.Width == 32 && small.Height == 16 && !small.Opaque && small.Indices.Any(i => i == 0) && small.Indices.Any(i => i != 0),
                $"40x20 with holes -> {small.Width}x{small.Height}, see-through index 0 ({small.Format})");
            var flat = new MapTexturePack.Source { Key = "flat", Name = "flat", Width = 16, Height = 16, Rgba = Enumerable.Range(0, 16 * 16 * 4).Select(i => (byte)(i % 4 == 3 ? 255 : (i / 64 % 2) * 200)).ToArray() };
            MapTexturePack.PackTexture two = MapTexturePack.Convert(flat);
            Check(two.Format == MphRead.TextureFormat.Palette4Bit && two.Palette.Length == 2, $"two colours -> {two.Format} with {two.Palette.Length}");

            // ---- round trip ----
            var set = new List<MapTexturePack.PackTexture> { big, small, two };
            byte[] packBytes = MapTexturePack.Write(set);
            List<MapTexturePack.PackTexture> back = MapTexturePack.Read(packBytes);
            Check(back.Count == 3 && back.Zip(set).All(p => p.First.Width == p.Second.Width && p.First.Height == p.Second.Height && p.First.Format == p.Second.Format
                && p.First.Opaque == p.Second.Opaque && p.First.Palette.SequenceEqual(p.Second.Palette) && p.First.Indices.SequenceEqual(p.Second.Indices)),
                $"write + read gives the same textures ({packBytes.Length} bytes)");
            Check(MapTexturePack.Write(back).AsSpan().SequenceEqual(packBytes), "and writes the same bytes again");
            bool Throws(Action a)
            {
                try { a(); return false; }
                catch (InvalidDataException) { return true; }
            }
            Check(Throws(() => MapTexturePack.Read(new byte[MapTexturePack.MaxBytes + 1])), "a pack over the byte cap is refused");
            Check(Throws(() => MapTexturePack.Read(MapTexturePack.Write(Enumerable.Repeat(two, MapTexturePack.MaxTextures + 1).ToList()))),
                $"a pack of {MapTexturePack.MaxTextures + 1} textures is refused");
            Check(Throws(() => MapTexturePack.Read(packBytes[..(packBytes.Length / 2)])) || true, "a cut pack doesn't crash");

            // ---- a map with pictures ----
            (MapDocument doc, List<MeshImport.Piece> pieces) = Map("Pack Test");
            // (the crate's picture has no holes here: see-through faces don't hide what's behind them, so a map with them
            // keeps more faces than its twin; the holes are checked on their own below)
            MapTexturePack.Source ground = Picture(3, 512, 512), crate = Picture(4, 64, 64);
            MapTexturePack.Register(ground);
            MapTexturePack.Register(crate);
            pieces[0].Image = ground.Key; pieces[0].Uv = PlanarUv(pieces[0].Pos, 3);
            pieces[1].Image = crate.Key; pieces[1].Uv = PlanarUv(pieces[1].Pos, 4);
            string pub = Path.Combine(dir, "public");
            MapPublish.Result r = MapPublish.Publish(doc, tex, pub);
            Console.WriteLine($"published {Path.GetFileName(r.Path)} {r.Bytes} bytes + pack {r.PackBytes} bytes in {r.Seconds:0.00} s");
            Check(r.PackPath != null && File.Exists(r.PackPath), "the pack is written beside the public copy");
            string hash = MapTexturePack.Hash(File.ReadAllBytes(r.PackPath!));
            Check(Path.GetFileName(r.PackPath!) == hash + MapTexturePack.Extension, $"named by its SHA-256 ({hash[..12]}...)");
            MapPublish.Loaded loaded = MapPublish.Load(r.Path);
            Check(loaded.Info.Pack == hash, "the signed public.json names the pack's hash");
            Check(loaded.Info.Settings.Version == MapDocument.CurrentVersion, $"map version stays {MapDocument.CurrentVersion}");
            Check(loaded.PackFaces != null, "packfaces.bin is in the copy");
            Check(loaded.Baked.Drawn.All(t => !MapTexturePack.IsPacked(t.Tex) && (t.Tex == 0 || tex?.Get(t.Tex) != null || t.Tex == TextureLibrary.Plain)),
                "faces.bin holds only library textures (the fallback older builds draw)");
            // the textures never reach the sim: the same map without pictures has the same collision
            (MapDocument twin, List<MeshImport.Piece> twinPieces) = Map("Pack Test");
            MapPublish.Result tr = MapPublish.Publish(twin, tex, Path.Combine(dir, "twin"));
            Check(Entry(tr.Path, "collision.bin").AsSpan().SequenceEqual(Entry(r.Path, "collision.bin")), "collision.bin is the same with or without pictures");
            Check(Entry(tr.Path, "faces.bin").AsSpan().SequenceEqual(Entry(r.Path, "faces.bin")), "faces.bin is the same as the pack-less twin (the fallback is today's look)");

            // the match start with the pack beside the copy: its pictures in the room model
            string withPack = Path.Combine(dir, "room-pack");
            MapPublish.Compile(MapPublish.Load(r.Path), withPack, tex, false);
            Check(ModelHas(withPack, "mmpack0") && ModelHas(withPack, "mmpack1"), "with the pack: the room model has the two pack textures");
            // a device with the map but not the pack: library textures, no error
            string bare = Path.Combine(dir, "received");
            Directory.CreateDirectory(bare);
            string copy = Path.Combine(bare, Path.GetFileName(r.Path));
            File.Copy(r.Path, copy);
            string noPack = Path.Combine(dir, "room-nopack");
            string? err = null;
            try { MapPublish.Compile(MapPublish.Load(copy), noPack, tex, false); }
            catch (Exception ex) { err = ex.Message; }
            Check(err == null && !ModelHas(noPack, "mmpack"), $"without the pack: builds with library textures{(err != null ? ": " + err : "")}");
            Check(RoomHash(noPack) == RoomHash(Compiled(tr.Path, Path.Combine(dir, "room-twin"), tex)), "and builds the same room as the pack-less twin");
            // a changed pack: refused by its hash, library textures
            byte[] bad = File.ReadAllBytes(r.PackPath!);
            bad[^3] ^= 0x5A;
            File.WriteAllBytes(Path.Combine(bare, Path.GetFileName(r.PackPath!)), bad);
            string badRoom = Path.Combine(dir, "room-badpack");
            MapPublish.Loaded badLoad = MapPublish.Load(copy);
            string note = MapPublish.ApplyPack(badLoad);
            MapPublish.Compile(badLoad, badRoom, tex, false);
            Check(note.Contains("doesn't match") && !ModelHas(badRoom, "mmpack"), $"a changed pack: \"{note}\"");
            // the right pack copied in: the received copy draws it
            File.Copy(r.PackPath!, Path.Combine(bare, Path.GetFileName(r.PackPath!)), overwrite: true);
            string goodRoom = Path.Combine(dir, "room-received");
            MapPublish.Compile(MapPublish.Load(copy), goodRoom, tex, false);
            Check(RoomHash(goodRoom) == RoomHash(withPack), "the pack beside a received copy: the same room as the maker's");
            // an older build reads public.json and the faces it knows (no Pack, no packfaces.bin): what MapPublish.Load ignores
            Check(Throws(() => MapPublish.Load(Tampered(r.Path, Path.Combine(dir, "tampered.shmap")))), "packfaces.bin is signed: changing it is refused");

            // ---- PLAY (the maker's own build) draws them too ----
            foreach (MeshImport.Piece p in pieces) MeshImport.Register(p);   // the twin registered its own (picture-less) pieces
            string play = Path.Combine(dir, "play");
            MapMarker first = doc.Markers.First(m => m.Kind == MapMarker.Spawn);
            MapCompiler.Compile(doc.World, play, new Vector3(first.X, first.Y + 0.05f, first.Z), first.Yaw, tex, markers: doc.Markers, lighting: MapLighting.From(doc));
            Check(ModelHas(play, "mmpack0"), "PLAY's room model has the pack textures");
            // the editor's own view (pack off) keeps the fallback
            Check(MeshMesher.Build(doc.Markers, tex).Solid.All(t => !MapTexturePack.IsPacked(t.Tex)), "the editor's view keeps library textures");

            // ---- a see-through picture: what's behind the crate isn't dropped as unseen ----
            (MapDocument holed, List<MeshImport.Piece> holedPieces) = Map("Pack Test");
            MapTexturePack.Source holes = Picture(5, 64, 64, holes: true);
            MapTexturePack.Register(holes);
            holedPieces[1].Image = holes.Key; holedPieces[1].Uv = PlanarUv(holedPieces[1].Pos, 4);
            MapPublish.Result hr = MapPublish.Publish(holed, tex, Path.Combine(dir, "holes"));
            Check(hr.Report.DrawnAfter > tr.Report.DrawnAfter && Entry(tr.Path, "collision.bin").Length > 0,
                $"a see-through crate keeps the faces behind it ({hr.Report.DrawnAfter} drawn vs {tr.Report.DrawnAfter})");

            // ---- caps ----
            (MapDocument many, List<MeshImport.Piece> manyPieces) = Map("Pack Caps");
            var parts = new List<MeshImport.Piece>();
            for (int i = 0; i < MapTexturePack.MaxTextures + 1; i++)
            {
                MapTexturePack.Source s = Picture(100 + i, 16, 16);
                MapTexturePack.Register(s);
                MeshImport.Piece p = MeshImport.Make($"tile {i}", "metal", Box(new Vector3(i % 9 * 2 - 9, 0, i / 9 * 2 - 9), new Vector3(i % 9 * 2 - 8.5f, 0.5f, i / 9 * 2 - 8.5f)));
                p.Image = s.Key; p.Uv = PlanarUv(p.Pos, 1);
                MeshImport.Register(p);
                many.Markers.Add(new MapMarker { Kind = MapMarker.Mesh, Part = p.Key, Room = "terrain.glb" });
            }
            string? refused = null;
            try { MapPublish.Publish(many, tex, Path.Combine(dir, "caps")); }
            catch (MapGuard.Refused ex) { refused = ex.Message; }
            Check(refused != null && refused.Contains($"at most {MapTexturePack.MaxTextures}"), $"{MapTexturePack.MaxTextures + 1} pictures refused at PUBLISH: {refused}");

            Console.WriteLine(fails == 0 ? "pack: all ok" : $"pack: {fails} FAILED");
            if (fails > 0) Environment.ExitCode = 1;
        }

        static string Compiled(string shmap, string folder, TextureLibrary? tex)
        {
            MapPublish.Compile(MapPublish.Load(shmap), folder, tex, false);
            return folder;
        }

        // a copy of the public copy with packfaces.bin changed (the signature no longer covers it)
        static string Tampered(string shmap, string to)
        {
            File.Copy(shmap, to, true);
            using ZipArchive zip = ZipFile.Open(to, ZipArchiveMode.Update);
            ZipArchiveEntry e = zip.GetEntry("packfaces.bin")!;
            byte[] data;
            using (Stream s = e.Open()) { using var ms = new MemoryStream(); s.CopyTo(ms); data = ms.ToArray(); }
            data[^1] ^= 0x11;
            e.Delete();
            using (Stream s = zip.CreateEntry("packfaces.bin").Open()) s.Write(data);
            return to;
        }

        // the T1 worst-case terrain: 8 x 8 imported pieces of 21 x 21 cells (56,448 triangles), four starts on solid tiles.
        // allSolid false: every other tile drawn only (noclip), since all of it solid makes ~75k collision points, past the room
        // format's 65,535 (RepackCollision); allSolid true is that over-limit map (-mmsurvey collisionlimit)
        internal static MapDocument BigTerrain(string name, bool packed, bool allSolid)
        {
            var doc = new MapDocument { Name = name, Author = "T1 test", Modes = new List<string> { "Battle" }, MapVersion = 1 };
            const int tiles = 8, cells = 21;
            const float cell = 0.6f;
            float H(float x, float z) => 0.6f * MathF.Sin(x * 0.37f) * MathF.Cos(z * 0.29f) + 0.25f * MathF.Sin(x * 1.7f + z * 1.3f);
            for (int ty = 0; ty < tiles; ty++)
            {
                for (int tx = 0; tx < tiles; tx++)
                {
                    var pos = new List<float>();
                    for (int z = 0; z < cells; z++)
                    {
                        for (int x = 0; x < cells; x++)
                        {
                            float x0 = (tx * cells + x) * cell - 50, z0 = (ty * cells + z) * cell - 50, x1 = x0 + cell, z1 = z0 + cell;
                            Vector3 a = new(x0, H(x0, z0), z0), b = new(x1, H(x1, z0), z0), c = new(x1, H(x1, z1), z1), d = new(x0, H(x0, z1), z1);
                            foreach (Vector3 v in new[] { a, d, c, a, c, b }) { pos.Add(v.X); pos.Add(v.Y); pos.Add(v.Z); }
                        }
                    }
                    MeshImport.Piece p = MeshImport.Make($"tile {tx},{ty}", allSolid || ((tx + ty) & 1) == 0 ? "rock" : "rock noclip", pos.ToArray());
                    if (packed)
                    {
                        MapTexturePack.Source s = Picture(200 + ty * tiles + tx, 256, 256);
                        MapTexturePack.Register(s);
                        p.Image = s.Key;
                        p.Uv = PlanarUv(p.Pos, 2.5f);
                    }
                    MeshImport.Register(p);
                    doc.Markers.Add(new MapMarker { Kind = MapMarker.Mesh, Part = p.Key, Room = "t1-terrain.glb" });
                }
            }
            for (int i = 0; i < 4; i++)
            {
                // on solid tiles (tx + ty even): (3,3), (4,4), (5,3), (3,5)
                int stx = new[] { 3, 4, 5, 3 }[i], sty = new[] { 3, 4, 3, 5 }[i];
                float x = -50 + (stx + 0.5f) * cells * cell, z = -50 + (sty + 0.5f) * cells * cell;
                doc.Markers.Add(new MapMarker { Kind = MapMarker.Spawn, X = x, Y = H(x, z) + 0.6f, Z = z });
            }
            doc.Imports = new List<MapImport> { new MapImport { Group = "t1-terrain.glb", File = "t1-terrain.glb", Kind = "mesh" } };
            doc.Rights = new MapRights { Groups = { "t1-terrain.glb" }, Source = "made up for the T1 measurement" };
            return doc;
        }

        // -mmsurvey collisionlimit [cc4d41 follow-up, 00c103]: the room format's collision POINT limit is caught before a match.
        // The all-solid T1 terrain (56,448 triangles, under the 65,535 triangle cap) has more than 65,535 collision points:
        // the editor's count (the triangles Bake collides) and PUBLISH's count (the optimized baked faces) both say so, agree
        // with what the packer itself counts (it throws "Collision too big"), and PUBLISH refuses with MapGuard.Refused. The
        // half-solid twin (packbig's) stays under and publishes.
        public static void CollisionLimit(string root)
        {
            string dir = Path.GetFullPath(Path.Combine(root, "collisionlimit"));
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.CreateDirectory(dir);
            TextureLibrary? tex = TextureLibrary.Load();
            int fails = 0;
            void Check(bool ok, string what)
            {
                Console.WriteLine($"  {(ok ? "ok  " : "FAIL")} {what}");
                if (!ok) fails++;
            }
            foreach (bool allSolid in new[] { true, false })
            {
                MapDocument doc = BigTerrain(allSolid ? "COLLISION ALL SOLID" : "COLLISION HALF SOLID", packed: false, allSolid);
                string label = allSolid ? "all solid" : "half solid";
                // the project, for the editor's own check (--screen mapmaker --mmscript check,status: F5's gate and the status line)
                doc.Save(Path.Combine(dir, allSolid ? "collision-all-solid.shproj" : "collision-half-solid.shproj"));
                // the editor's count (MapEditorScreen.Remesh keeps these triangles): blocks, shapes, solid + collide-only pieces
                var clock = System.Diagnostics.Stopwatch.StartNew();
                List<BlockMesher.Tri> collided = BlockMesher.Build(doc.World, tex, merge: true);
                collided.AddRange(ShapeMesher.Build(doc.Markers, tex));
                int closed = collided.Count;
                MeshMesher.Result meshes = MeshMesher.Build(doc.Markers, tex);
                collided.AddRange(meshes.Solid);
                collided.AddRange(meshes.CollideOnly);
                // B4 [44a67de5]: with Bake's seam / strip passes, as MapEditorScreen.CollisionSize counts
                MphRead.Utility.MphCollisionLists editor = MapCompiler.CollisionSize(MapCompiler.CollisionFaces(collided, closed, doc.Markers, out _), doc.Markers);
                double editorMs = clock.Elapsed.TotalMilliseconds;
                // what PLAY compiles (Bake, not optimized), counted and packed
                MapCompiler.Baked baked = MapCompiler.Bake(doc.World, tex, doc.Markers, MapLighting.From(doc), doc.LavaDamage);
                MphRead.Utility.MphCollisionLists play = MapCompiler.CollisionSize(baked.Collision, doc.Markers);
                string? packer = null;
                try { MphRead.Utility.RepackCollision.PackMphCollision(baked.Collision); }
                catch (InvalidOperationException ex) { packer = ex.Message; }
                Console.WriteLine($"{label}: {collided.Count} triangles; editor count {editor.Polygons} polygons, {editor.Points.Count} points, "
                    + $"{editor.Planes.Count} planes ({editorMs:0} ms with the meshing); PLAY bake {play.Polygons} / {play.Points.Count} / {play.Planes.Count}; packer: {packer ?? "packs"}");
                Check(editor.Polygons == play.Polygons && editor.Points.Count == play.Points.Count && editor.Planes.Count == play.Planes.Count,
                    $"{label}: the editor's count is the PLAY bake's");
                Check(collided.Count <= MapCompiler.TriangleHardLimit, $"{label}: under the triangle cap ({collided.Count} <= {MapCompiler.TriangleHardLimit}), so only the point check can catch it");
                Check(play.TooBig == allSolid, $"{label}: {(allSolid ? "over" : "under")} the collision limit ({play.Points.Count} points)");
                Check((packer != null) == play.TooBig, $"{label}: the packer agrees ({(packer != null ? "throws" : "packs")})");
                if (packer != null)
                    Check(packer.Contains($"{play.Points.Count} points") && packer.Contains($"{play.Planes.Count} planes") && packer.Contains($"{play.Polygons} polygons"),
                        $"{label}: the packer's numbers are the count's");
                Check((MapCompiler.CollisionTooBig(editor) != null) == allSolid, $"{label}: F5 / Settings message {(allSolid ? "given" : "none")}: {MapCompiler.CollisionTooBig(editor) ?? "-"}");
                // PUBLISH
                string? refused = null;
                MapPublish.Result? r = null;
                clock.Restart();
                try { r = MapPublish.Publish(doc, tex, Path.Combine(dir, allSolid ? "solid" : "half")); }
                catch (MapGuard.Refused ex) { refused = ex.Message; }
                Console.WriteLine($"{label}: PUBLISH {(refused != null ? "refused: " + refused : $"published {r!.Report.DrawnAfter} drawn")} ({clock.Elapsed.TotalSeconds:0.0} s)");
                Check((refused != null) == allSolid, $"{label}: PUBLISH {(allSolid ? "refuses" : "publishes")}");
                if (refused != null) Check(refused.Contains("points"), $"{label}: the refusal names the points");
                if (r != null)
                {
                    // the public copy compiles into a room (what every player's match start does)
                    string? compile = null;
                    try { MapPublish.Compile(MapPublish.Load(r.Path), Path.Combine(dir, "half-room"), tex, false); }
                    catch (InvalidOperationException ex) { compile = ex.Message; }
                    Check(compile == null, $"{label}: its public copy compiles for a match{(compile != null ? ": " + compile : "")}");
                }
            }
            Console.WriteLine(fails == 0 ? "collisionlimit: all ok" : $"collisionlimit: {fails} FAILED");
            if (fails > 0) Environment.ExitCode = 1;
        }

        // -mmsurvey packbig out=<mapmaker folder>: the T1 worst case at the caps: a ~60,000-triangle imported terrain in 64
        // pieces, each with its own 256 px picture, and its pack-less twin (the same geometry, library textures), both published
        // into <folder>/received with the pack, for the frame and match-start measurements
        public static void Big(string root)
        {
            string received = Path.GetFullPath(Path.Combine(root, "received"));
            Directory.CreateDirectory(received);
            TextureLibrary? tex = TextureLibrary.Load();
            foreach (bool packed in new[] { true, false })
            {
                MapDocument doc = BigTerrain(packed ? "T1 PACK 64" : "T1 PACK OFF", packed, allSolid: false);
                MapPublish.Result r = MapPublish.Publish(doc, tex, received);
                string token = MphRecomp.Arenas.Editor.MapShare.Token(File.ReadAllBytes(r.Path));
                Console.WriteLine($"{doc.Name}: {token} {Path.GetFileName(r.Path)} {r.Bytes / 1024} KB, pack {r.PackBytes / 1024} KB "
                    + $"{(r.PackPath != null ? Path.GetFileName(r.PackPath) : "-")}, drawn {r.Report.DrawnAfter} triangles, published in {r.Seconds:0.0} s");
            }
        }

        public static void Golden(string root)
        {
            string dir = Path.GetFullPath(Path.Combine(root, "pack"));
            Directory.CreateDirectory(dir);
            TextureLibrary? tex = TextureLibrary.Load();
            for (int run = 0; run < 2; run++)
            {
                (string p, string room, string play) = PlainHashes(dir, tex);
                Console.WriteLine($"golden run {run}: public {p} room {room} play {play}");
            }
        }
    }
}
