using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using MphRecomp.Arenas.Editor;
using OpenTK.Mathematics;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace MphRead
{
    // -mmsurvey import2: MAP_EDITOR.md 9.3 step T2 (the importers' own UVs, vertex colours and pictures). Headless checks on
    // small files written here: OBJ + MTL, glTF (embedded picture), Collada, a Quake .map with a .wad, plus the tile split,
    // the vertex colours, the game-texture guard (and its publish: no pixels, resolved on load), meshes.bin v2 and the
    // remix copy without pixels. -mmsurvey import2file file=<path> reports one real file (pieces, pictures, triangles).
    internal static class MapImportT2Test
    {
        static int _fails;

        static void Check(bool ok, string what)
        {
            Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what);
            if (!ok) _fails++;
        }

        static void Png(string path, int w, int h, Func<int, int, Rgba32> px)
        {
            using var img = new Image<Rgba32>(w, h);
            for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) img[x, y] = px(x, y);
            img.SaveAsPng(path);
        }

        static byte[] PngBytes(int w, int h, Func<int, int, Rgba32> px)
        {
            using var img = new Image<Rgba32>(w, h);
            for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) img[x, y] = px(x, y);
            using var ms = new MemoryStream();
            img.SaveAsPng(ms);
            return ms.ToArray();
        }

        static Rgba32 Checker(int x, int y) => ((x / 8 + y / 8) & 1) == 0 ? new Rgba32(200, 60, 40, 255) : new Rgba32(30, 90, 200, 255);

        public static void Run(string root)
        {
            _fails = 0;
            string dir = Path.GetFullPath(Path.Combine(root, "import2"));
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.CreateDirectory(dir);
            TextureLibrary? tex = TextureLibrary.Load();
            Check(tex != null, "the texture library (the player's own import)");
            MeshImport.GuardLibrary = tex;
            // the guard's room list: a stand-in (reading every room is the real thing's job; tested by import2file)
            var fakeGame = new MapTexturePack.Source { Width = 32, Height = 32, Rgba = new byte[32 * 32 * 4] };
            for (int y = 0; y < 32; y++)
            {
                for (int x = 0; x < 32; x++)
                {
                    int i = (y * 32 + x) * 4;
                    fakeGame.Rgba[i] = (byte)(x * 8); fakeGame.Rgba[i + 1] = (byte)(y * 8); fakeGame.Rgba[i + 2] = (byte)((x ^ y) * 8); fakeGame.Rgba[i + 3] = 255;
                }
            }
            MeshImport.GameTextures.Source = () => new[] { ("game:unit_room|3|1", 32, 32, fakeGame.Rgba) };
            MeshImport.GameTextures.Reset();

            Obj(dir, tex);
            Gltf(dir, tex);
            Dae(dir, tex);
            QuakeMap(dir);
            Split(dir, tex);
            Colours(tex);
            Guard(dir, tex);
            Bin();

            MeshImport.GameTextures.Source = null;
            MeshImport.GameTextures.Reset();
            Console.WriteLine(_fails == 0 ? "import2: all ok" : $"import2: {_fails} FAILED");
            if (_fails > 0) Environment.ExitCode = 1;
        }

        // ---- OBJ + MTL: vt (v flipped), v x y z r g b, map_Kd with -s, a lava material keeps its surface ----
        static void Obj(string dir, TextureLibrary? tex)
        {
            Console.WriteLine("OBJ + MTL");
            string d = Path.Combine(dir, "obj");
            Directory.CreateDirectory(Path.Combine(d, "tex"));
            Png(Path.Combine(d, "tex", "floor.png"), 64, 64, Checker);
            File.WriteAllText(Path.Combine(d, "room.mtl"), "newmtl floor\nKd 1 1 1\nmap_Kd -s 2 2 1 tex/floor.png\nnewmtl lava_glow\nmap_Kd tex\\floor.png\nnewmtl plain\nKd 0.5 0.5 0.5\n");
            File.WriteAllText(Path.Combine(d, "room.obj"), string.Join("\n",
                "mtllib room.mtl",
                "v 0 0 0 1 0 0", "v 4 0 0 0 1 0", "v 4 0 4 0 0 1", "v 0 0 4 1 1 1",
                "vt 0 0", "vt 1 0", "vt 1 1", "vt 0 1",
                "o floor", "usemtl floor", "f 1/1 4/4 3/3 2/2",
                "o pool", "usemtl lava_glow", "f 1/1 4/4 3/3",
                "o box", "usemtl plain", "f 1 4 3") + "\n");
            List<MeshImport.Piece> ps = MeshImport.Load(Path.Combine(d, "room.obj"));
            MeshImport.Piece? floor = ps.FirstOrDefault(p => p.Material == "floor"), pool = ps.FirstOrDefault(p => p.Material == "lava_glow"),
                plain = ps.FirstOrDefault(p => p.Material == "plain");
            Check(floor?.Image != null && floor.Uv?.Length == floor.Pos.Length / 3 * 2, $"the floor has its picture and one UV per corner ({MeshImport.ImageLine})");
            // corner 0 is v1 (vt 0 0): with -s 2 -> (0, 0) -> v flipped = 1 - 0 = 1; corner 2 is v3 (vt 1 1) -> (2, 2) -> v = 1 - 2 = -1
            Check(floor?.Uv != null && Math.Abs(floor.Uv[0]) < 1e-5 && Math.Abs(floor.Uv[1] - 1) < 1e-5 && Math.Abs(floor.Uv[4] - 2) < 1e-5 && Math.Abs(floor.Uv[5] + 1) < 1e-5,
                $"vt with -s 2: v runs down the picture ({string.Join(" ", floor?.Uv?.Take(6).Select(f => f.ToString("0.##", CultureInfo.InvariantCulture)) ?? Array.Empty<string>())})");
            Check(floor?.Col != null && Math.Abs(floor.Col[0] - 1) < 1e-5 && floor.Col[1] < 1e-5, "the vertex colours come in (v x y z r g b)");
            Check(pool?.Image != null && pool.Image == floor?.Image, "a backslash path finds the same picture (one key)");
            Check(MeshImport.Material(pool!.Material, tex).Surf == MeshImport.Material("lava", tex).Surf && MeshImport.Material(pool.Material, tex).Surf != 0,
                "the word lava still makes a lava surface with a picture");
            Check(plain != null && plain.Image == null && plain.Uv == null, "a material with no picture: no UVs, the name rule as before");
            File.WriteAllText(Path.Combine(d, "plain.obj"), "mtllib room.mtl\nv 0 0 0\nv 4 0 0\nv 4 0 4\nvt 0 0\nvt 1 0\nvt 1 1\no box\nusemtl plain\nf 1/1 2/2 3/3\n");
            MeshImport.Piece? bare = MeshImport.Load(Path.Combine(d, "plain.obj")).FirstOrDefault();
            Check(bare != null && bare.Uv == null && bare.Key == MeshImport.Make(bare.Name, bare.Material, bare.Pos).Key,
                "no picture, no colours: UVs dropped and the piece key is what it was before T2");
            File.WriteAllText(Path.Combine(d, "missing.mtl"), "newmtl gone\nmap_Kd nowhere/gone.png\n");
            File.WriteAllText(Path.Combine(d, "missing.obj"), "mtllib missing.mtl\nv 0 0 0\nv 1 0 0\nv 1 0 1\nvt 0 0\nvt 1 0\nvt 1 1\nusemtl gone\nf 1/1 2/2 3/3\n");
            List<MeshImport.Piece> mp = MeshImport.Load(Path.Combine(d, "missing.obj"));
            Check(mp.Count == 1 && mp[0].Image == null && MeshImport.ImagesMissing == 1 && MeshImport.ImageLine.Contains("not found"),
                $"a picture that isn't there: the piece falls back, the line says so ({MeshImport.ImageLine})");
        }

        // ---- glTF: an embedded picture (data: uri), TEXCOORD_0, COLOR_0 (linear -> sRGB), baseColorFactor ----
        static void Gltf(string dir, TextureLibrary? tex)
        {
            Console.WriteLine("glTF");
            string d = Path.Combine(dir, "gltf");
            Directory.CreateDirectory(d);
            float[] pos = { 0, 0, 0, 0, 0, 4, 4, 0, 4 };
            float[] uv = { 0, 0, 0, 10, 10, 10 };
            float[] col = { 1, 0, 0, 1, 0.2140411f, 0.2140411f, 0.2140411f, 1, 1, 1, 1, 1 };   // linear 0.214 = sRGB 0.5
            byte[] bin = pos.Concat(uv).Concat(col).SelectMany(BitConverter.GetBytes).ToArray();
            string png = Convert.ToBase64String(PngBytes(16, 16, Checker));
            string json = "{\"asset\":{\"version\":\"2.0\"},\"scene\":0,\"scenes\":[{\"nodes\":[0]}],\"nodes\":[{\"mesh\":0,\"name\":\"floor\"}],"
                + "\"meshes\":[{\"primitives\":[{\"attributes\":{\"POSITION\":0,\"TEXCOORD_0\":1,\"COLOR_0\":2},\"material\":0}]}],"
                + "\"materials\":[{\"name\":\"tiles ice\",\"pbrMetallicRoughness\":{\"baseColorFactor\":[1,1,1,1],\"baseColorTexture\":{\"index\":0}}}],"
                + "\"textures\":[{\"source\":0}],\"images\":[{\"uri\":\"data:image/png;base64," + png + "\"}],"
                + $"\"buffers\":[{{\"byteLength\":{bin.Length},\"uri\":\"data:application/octet-stream;base64,{Convert.ToBase64String(bin)}\"}}],"
                + "\"bufferViews\":[{\"buffer\":0,\"byteOffset\":0,\"byteLength\":36},{\"buffer\":0,\"byteOffset\":36,\"byteLength\":24},{\"buffer\":0,\"byteOffset\":60,\"byteLength\":48}],"
                + "\"accessors\":[{\"bufferView\":0,\"componentType\":5126,\"count\":3,\"type\":\"VEC3\"},{\"bufferView\":1,\"componentType\":5126,\"count\":3,\"type\":\"VEC2\"},"
                + "{\"bufferView\":2,\"componentType\":5126,\"count\":3,\"type\":\"VEC4\"}]}";
            File.WriteAllText(Path.Combine(d, "floor.gltf"), json);
            List<MeshImport.Piece> ps = MeshImport.Load(Path.Combine(d, "floor.gltf"));
            MeshImport.Piece? p = ps.FirstOrDefault();
            Check(ps.Count == 1 && p?.Image != null && p.Uv?.Length == 6, $"the embedded picture and its UVs ({MeshImport.ImageLine})");
            Check(p?.Uv != null && p.Uv.Max() > 9.9f, "UVs as the file gives them (10 repeats; glTF's v already runs down)");
            Check(p?.Col != null && Math.Abs(p.Col[3] - 0.5f) < 0.01f && Math.Abs(p.Col[0] - 1) < 1e-4f, "COLOR_0 turned from linear to the DS's sRGB");
            Check(MeshImport.Material(p!.Material, tex).Surf == MeshImport.Material("ice", tex).Surf, "the word ice still sets the surface");
        }

        // ---- Collada: library_images -> effect -> sampler -> surface; TEXCOORD (v flipped), COLOR ----
        static void Dae(string dir, TextureLibrary? tex)
        {
            Console.WriteLine("Collada");
            string d = Path.Combine(dir, "dae");
            Directory.CreateDirectory(d);
            Png(Path.Combine(d, "wall.png"), 32, 32, Checker);
            string dae = @"<?xml version=""1.0""?>
<COLLADA xmlns=""http://www.collada.org/2005/11/COLLADASchema"" version=""1.4.1"">
<asset><up_axis>Y_UP</up_axis><unit meter=""1""/></asset>
<library_images><image id=""wall_png""><init_from>wall.png</init_from></image></library_images>
<library_effects><effect id=""wall-fx""><profile_COMMON>
 <newparam sid=""wall-surface""><surface type=""2D""><init_from>wall_png</init_from></surface></newparam>
 <newparam sid=""wall-sampler""><sampler2D><source>wall-surface</source></sampler2D></newparam>
 <technique sid=""common""><phong><diffuse><texture texture=""wall-sampler"" texcoord=""UVMap""/></diffuse></phong></technique>
</profile_COMMON></effect></library_effects>
<library_materials><material id=""wall-mat"" name=""wall""><instance_effect url=""#wall-fx""/></material></library_materials>
<library_geometries><geometry id=""g""><mesh>
 <source id=""g-pos""><float_array id=""g-pos-a"" count=""9"">0 0 0 0 0 4 4 0 4</float_array><technique_common><accessor source=""#g-pos-a"" count=""3"" stride=""3""/></technique_common></source>
 <source id=""g-uv""><float_array id=""g-uv-a"" count=""6"">0 0 0 1 1 1</float_array><technique_common><accessor source=""#g-uv-a"" count=""3"" stride=""2""/></technique_common></source>
 <source id=""g-col""><float_array id=""g-col-a"" count=""12"">1 0 0 1 0 1 0 1 0 0 1 1</float_array><technique_common><accessor source=""#g-col-a"" count=""3"" stride=""4""/></technique_common></source>
 <vertices id=""g-v""><input semantic=""POSITION"" source=""#g-pos""/></vertices>
 <triangles material=""wall-sym"" count=""1""><input semantic=""VERTEX"" source=""#g-v"" offset=""0""/><input semantic=""TEXCOORD"" source=""#g-uv"" offset=""1"" set=""1""/><input semantic=""COLOR"" source=""#g-col"" offset=""2""/><p>0 0 0 1 1 1 2 2 2</p></triangles>
</mesh></geometry></library_geometries>
<library_visual_scenes><visual_scene id=""s""><node name=""wall""><instance_geometry url=""#g""><bind_material><technique_common>
 <instance_material symbol=""wall-sym"" target=""#wall-mat""><bind_vertex_input semantic=""UVMap"" input_semantic=""TEXCOORD"" input_set=""0""/></instance_material>
</technique_common></bind_material></instance_geometry></node></visual_scene></library_visual_scenes>
<scene><instance_visual_scene url=""#s""/></scene>
</COLLADA>";
            File.WriteAllText(Path.Combine(d, "wall.dae"), dae);
            List<MeshImport.Piece> ps = MeshImport.Load(Path.Combine(d, "wall.dae"));
            MeshImport.Piece? p = ps.FirstOrDefault();
            Check(ps.Count == 1 && p?.Image != null && p.Material == "wall", $"the effect's picture through sampler and surface ({MeshImport.ImageLine})");
            Check(p?.Uv != null && p.Uv.Length == 6 && Math.Abs(p.Uv[1] - 1) < 1e-5 && Math.Abs(p.Uv[3]) < 1e-5,
                "TEXCOORD (set 1 under a bind for set 0: the first one) with v flipped");
            Check(p?.Col != null && p.Col[0] == 1 && p.Col[1] == 0 && p.Col[4] == 1, "COLOR comes in");
        }

        // ---- a Quake .map with a WAD2 and palette.lmp beside it: standard and Valve 220 faces get UVs ----
        static void QuakeMap(string dir)
        {
            Console.WriteLine("Quake .map + .wad");
            string d = Path.Combine(dir, "quake");
            Directory.CreateDirectory(d);
            var pal = new byte[768];
            for (int i = 0; i < 256; i++) { pal[i * 3] = (byte)i; pal[i * 3 + 1] = (byte)(255 - i); pal[i * 3 + 2] = (byte)(i * 7); }
            File.WriteAllBytes(Path.Combine(d, "palette.lmp"), pal);
            // WAD2 with one 64 x 32 miptex "floor1"
            byte[] Mip(string name, int w, int h)
            {
                using var ms = new MemoryStream();
                using var bw = new BinaryWriter(ms);
                var n = new byte[16];
                Encoding.ASCII.GetBytes(name).CopyTo(n, 0);
                bw.Write(n); bw.Write(w); bw.Write(h);
                int o = 40;
                bw.Write(o); bw.Write(o + w * h); bw.Write(o + w * h + w * h / 4); bw.Write(o + w * h + w * h / 4 + w * h / 16);
                for (int i = 0; i < w * h * 85 / 64; i++) bw.Write((byte)(i % w * 4 % 256));
                bw.Flush();
                return ms.ToArray();
            }
            byte[] mip = Mip("floor1", 64, 32);
            using (var ms = new MemoryStream())
            {
                using var bw = new BinaryWriter(ms);
                bw.Write(Encoding.ASCII.GetBytes("WAD2")); bw.Write(1); bw.Write(12 + mip.Length);
                bw.Write(mip);
                bw.Write(12); bw.Write(mip.Length); bw.Write(mip.Length); bw.Write((byte)0x44); bw.Write((byte)0); bw.Write((short)0);
                var n = new byte[16];
                Encoding.ASCII.GetBytes("floor1").CopyTo(n, 0);
                bw.Write(n);
                bw.Flush();
                File.WriteAllBytes(Path.Combine(d, "test.wad"), ms.ToArray());
            }
            // one 128 x 128 x 16 box: top face (standard, offset 0, scale 1) and the rest Valve 220
            string Face(string a, string b, string c, string texField) => $"( {a} ) ( {b} ) ( {c} ) {texField}\n";
            string map = "{\n\"classname\" \"worldspawn\"\n{\n"
                + Face("0 0 16", "0 128 16", "128 128 16", "floor1 0 0 0 1 1")
                + Face("0 0 0", "128 0 0", "128 128 0", "floor1 [ 1 0 0 0 ] [ 0 -1 0 0 ] 0 2 2")
                + Face("0 0 0", "0 0 16", "128 0 16", "floor1 [ 1 0 0 0 ] [ 0 0 -1 0 ] 0 1 1")
                + Face("128 128 0", "128 128 16", "0 128 16", "floor1 [ 1 0 0 0 ] [ 0 0 -1 0 ] 0 1 1")
                + Face("0 128 0", "0 128 16", "0 0 16", "floor1 [ 0 1 0 0 ] [ 0 0 -1 0 ] 0 1 1")
                + Face("128 0 0", "128 0 16", "128 128 16", "floor1 [ 0 1 0 0 ] [ 0 0 -1 0 ] 0 1 1")
                + "}\n}\n";
            File.WriteAllText(Path.Combine(d, "box.map"), map);
            List<MeshImport.Piece> ps;
            try
            {
                ps = MeshImport.Load(Path.Combine(d, "box.map"));
            }
            catch (InvalidDataException ex)
            {
                Check(false, ".map read: " + ex.Message);
                return;
            }
            MeshImport.Piece? p = ps.FirstOrDefault(x => x.Image != null);
            Check(p != null && p.Uv != null, $"the .wad's miptex (palette.lmp) gives the faces a picture ({MeshImport.ImageLine}; {string.Join("; ", MeshImport.ImageNotes)})");
            if (p?.Uv != null)
            {
                // the top face spans x 0..128 = 2 repeats of a 64-wide picture, y 0..128 = 4 of a 32-high one
                float us = 0, vs = 0;
                for (int i = 0; i < p.Uv.Length; i += 2) { us = Math.Max(us, MathF.Abs(p.Uv[i])); vs = Math.Max(vs, MathF.Abs(p.Uv[i + 1])); }
                Check(Math.Abs(us - 2) < 1e-3 && Math.Abs(vs - 4) < 1e-3, $"standard axes: 128 units over a 64 x 32 picture = 2 x 4 repeats (got {us:0.###} x {vs:0.###})");
            }
            Check(ps.Sum(x => x.Tris) == 12, $"the box is still 12 triangles ({ps.Sum(x => x.Tris)})");
            File.Delete(Path.Combine(d, "palette.lmp"));
            List<MeshImport.Piece> nop = MeshImport.Load(Path.Combine(d, "box.map"));
            Check(nop.All(x => x.Image == null) && MeshImport.ImageNotes.Any(n => n.Contains("palette")), "no Quake palette: library textures, and the note says why");
        }

        // ---- the tile split: a floor that tiles a 64-texel picture 100 times ----
        static void Split(string dir, TextureLibrary? tex)
        {
            Console.WriteLine("tile split");
            (MapDocument doc, List<MeshImport.Piece> pieces) = MapPackTest.Map("T2 Split");
            MapTexturePack.Source pic = MapPackTest.Picture(7, 64, 64);
            MapTexturePack.Register(pic);
            Pictured(doc, pieces, 0, pic.Key, MapPackTest.PlanarUv(pieces[0].Pos, 0.02f));   // a 1.5-unit cell / 0.02 = 75 repeats = 4,800 texels
            var tri = new List<BlockMesher.Tri>();
            List<BlockMesher.Tri> one = new()
            {
                new BlockMesher.Tri(new Vector3(0, 0, 0), new Vector3(10, 0, 0), new Vector3(0, 0, 10), Vector3.UnitY, Vector3.One, Vector3i.Zero, 1, 1, 1,
                    MapTexturePack.Base, new Vector2(0, 0), new Vector2(100, 0), new Vector2(0, 100), 0, 0),
            };
            List<BlockMesher.Tri> cut = MapCompiler.TileSplit(one, _ => (64, 64));
            float span = cut.Max(t => Math.Max(Math.Max(t.UvA.X, t.UvB.X), t.UvC.X) - Math.Min(Math.Min(t.UvA.X, t.UvB.X), t.UvC.X)) * 64;
            float area(BlockMesher.Tri t) => Vector3.Cross(t.B - t.A, t.C - t.A).Length / 2;
            Check(cut.Count > 1 && span <= 2048, $"one triangle 6,400 texels across: {cut.Count} pieces, widest {span:0} texels");
            Check(Math.Abs(cut.Sum(area) - area(one[0])) < 1e-2, "the pieces cover the same area");
            Vector3 n0 = Vector3.Cross(one[0].B - one[0].A, one[0].C - one[0].A);
            Check(cut.All(t => Vector3.Dot(Vector3.Cross(t.B - t.A, t.C - t.A), n0) > 0), "and face the same way");
            // a whole map: collision the same as the twin without the picture, the drawn count reported
            MapPublish.Result r = MapPublish.Publish(doc, tex, Path.Combine(dir, "split"));
            (MapDocument twin, _) = MapPackTest.Map("T2 Split");
            MapPublish.Result tr = MapPublish.Publish(twin, tex, Path.Combine(dir, "split-twin"));
            Check(Entry(r.Path, "collision.bin").AsSpan().SequenceEqual(Entry(tr.Path, "collision.bin")), "collision is the same as without the picture (a look-only split)");
            string room = Path.Combine(dir, "split-room");
            MapPublish.Compile(MapPublish.Load(r.Path), room, tex, false);
            Check(MapCompiler.LastTileSplit.After > MapCompiler.LastTileSplit.Before,
                $"the room's drawn triangles {MapCompiler.LastTileSplit.Before} -> {MapCompiler.LastTileSplit.After} after the split");
            (int b0, int a0) = MapCompiler.LastTileSplit;
            MapPublish.Compile(MapPublish.Load(tr.Path), Path.Combine(dir, "split-twin-room"), tex, false);
            Check(MapCompiler.LastTileSplit.Before == MapCompiler.LastTileSplit.After, $"the twin needs no split ({MapCompiler.LastTileSplit.Before})");
        }

        // ---- vertex colours multiply into the corners, the editor's light on top ----
        static void Colours(TextureLibrary? tex)
        {
            Console.WriteLine("vertex colours");
            float[] pos = MapPackTest.Box(new Vector3(0, 0, 0), new Vector3(2, 2, 2));
            int corners = pos.Length / 3;
            float[] col = new float[corners * 3];
            for (int i = 0; i < corners; i++) { col[i * 3] = 1; col[i * 3 + 1] = 102 / 255f; col[i * 3 + 2] = 51 / 255f; }
            MeshImport.Piece plain = MeshImport.Make("c", "metal", pos), tinted = MeshImport.Make("c", "metal", pos, null, col, null);
            Check(plain.Key != tinted.Key, "the colours are part of the piece's key");
            MeshImport.Register(plain);
            MeshImport.Register(tinted);
            List<BlockMesher.Tri> a = MeshMesher.Build(new[] { new MapMarker { Kind = MapMarker.Mesh, Part = plain.Key } }, tex).Solid;
            List<BlockMesher.Tri> b = MeshMesher.Build(new[] { new MapMarker { Kind = MapMarker.Mesh, Part = tinted.Key } }, tex).Solid;
            bool ok = a.Count == b.Count && a.Count > 0;
            for (int i = 0; ok && i < a.Count; i++)
            {
                Vector3 want = a[i].Color * new Vector3(1, 102 / 255f, 51 / 255f);
                ok = (b[i].ColorA - want).Length < 1e-4 && (b[i].ColorC - want).Length < 1e-4;
            }
            Check(ok, "each corner = the face's light x the vertex colour");
            List<BlockMesher.Tri> lit = new MapLighting { Ambient = 0.5f }.Relight(b, BlockWorld.Starter());
            Check(lit.Count > 0 && lit.All(t => t.ColorA.Y < t.ColorA.X), "the map's lighting keeps the tint (green under red after Relight)");
        }

        // ---- the game-texture guard: a game picture is kept as the game's own, publish carries no pixels ----
        static void Guard(string dir, TextureLibrary? tex)
        {
            Console.WriteLine("game-texture guard");
            // a library texture's own pixels
            TextureLibrary.Entry? e = tex?.Browse.FirstOrDefault(x => x.Rgba.Length == x.Width * x.Height * 4 && x.Width >= 8);
            if (e != null)
            {
                string? key = MeshImport.AddImage("copied", e.Width, e.Height, e.Rgba, opaque: false);
                Check(key == MeshImport.LibPrefix + e.Id, $"a library texture's pixels -> {key} (its id, no pixels)");
            }
            string? game = MeshImport.AddImage("room tex", 32, 32, fakeGameRgba(), opaque: true);
            Check(game == "game:unit_room|3|1", $"another room texture of the import -> {game}");
            // flipped upside down (MphRead's Collada export saves them so): still the game's, with v turned back
            byte[] px = fakeGameRgba();
            var flipped = new byte[px.Length];
            for (int y = 0; y < 32; y++) Buffer.BlockCopy(px, y * 128, flipped, (31 - y) * 128, 128);
            string? gf = MeshImport.AddImage("room tex flipped", 32, 32, flipped, opaque: true);
            Check(gf == "game:unit_room|3|1", "the same picture flipped is caught too");
            // a picture of the maker's own: kept as pixels
            string? own = MeshImport.AddImage("mine", 32, 32, PicturePixels(), opaque: true);
            Check(own != null && own.StartsWith("img"), $"the maker's own picture is kept ({own})");

            // publish: the game picture is named, not packed; the maker's own goes in the pack
            (MapDocument doc, List<MeshImport.Piece> pieces) = MapPackTest.Map("T2 Guard");
            Pictured(doc, pieces, 0, game, MapPackTest.PlanarUv(pieces[0].Pos, 3));
            Pictured(doc, pieces, 1, own, MapPackTest.PlanarUv(pieces[1].Pos, 4));
            MapPublish.Result r = MapPublish.Publish(doc, tex, Path.Combine(dir, "guard"));
            MapPublish.Loaded l = MapPublish.Load(r.Path);
            Check(l.Info.GameTextures?.SequenceEqual(new[] { "unit_room|3|1" }) == true, $"public.json names the game texture: {string.Join(",", l.Info.GameTextures ?? new())}");
            List<MapTexturePack.PackTexture> pack = r.PackPath != null ? MapTexturePack.Read(File.ReadAllBytes(r.PackPath)) : new();
            Check(pack.Count == 1, $"the pack holds only the maker's picture ({pack.Count} textures, {r.PackBytes} bytes)");
            string room = Path.Combine(dir, "guard-room");
            MapPublish.Loaded l2 = MapPublish.Load(r.Path);
            string note = MapPublish.ApplyPack(l2);
            Check(note.Contains("1 of 1 game textures") && l2.Baked.PackTextures.Count == 2, $"on load the game texture comes from this device's import: \"{note}\"");
            MapPublish.Compile(MapPublish.Load(r.Path), room, tex, false);
            // a device without that room: its faces stay on the library fallback
            MeshImport.GameTextures.Source = () => Array.Empty<(string, int, int, byte[])>();
            MeshImport.GameTextures.Reset();
            MapPublish.Loaded l3 = MapPublish.Load(r.Path);
            string note3 = MapPublish.ApplyPack(l3);
            Check(note3.Contains("0 of 1") && l3.Baked.PackTextures.Count == 1, $"without it: the fallback, the rest still drawn: \"{note3}\"");
            MeshImport.GameTextures.Source = () => new[] { ("game:unit_room|3|1", 32, 32, fakeGameRgba()) };
            MeshImport.GameTextures.Reset();
            // only game pictures: no pack file at all
            (MapDocument doc2, List<MeshImport.Piece> p2) = MapPackTest.Map("T2 Guard Only");
            Pictured(doc2, p2, 0, game, MapPackTest.PlanarUv(p2[0].Pos, 3));
            MapPublish.Result r2 = MapPublish.Publish(doc2, tex, Path.Combine(dir, "guard-only"));
            Check(r2.PackPath == null && MapPublish.Load(r2.Path).Info.Pack == null && MapPublish.Load(r2.Path).Info.GameTextures != null,
                "a map with only game pictures writes no pack, only the names");
            // the remix copy: meshes.bin without pixels
            doc.AllowRemix = true;
            doc.Rights!.RemixGroups = new List<string>(doc.Rights.Groups);
            doc.MapVersion++;
            MapPublish.Result rr = MapPublish.Publish(doc, tex, Path.Combine(dir, "guard-remix"));
            byte[] meshes = Entry(rr.Path, "master/meshes.bin");
            Check(meshes.Length > 0 && meshes.AsSpan().IndexOf(Encoding.UTF8.GetBytes(own!)) >= 0, "the remix copy's meshes.bin names the picture");
            var ownRgba = PicturePixels();
            Check(meshes.AsSpan().IndexOf(ownRgba.AsSpan(0, 64)) < 0, $"but carries no pixels ({meshes.Length} bytes)");
        }

        // piece i of a test map given a picture: a new piece (its own key), the marker moved onto it
        static void Pictured(MapDocument doc, List<MeshImport.Piece> pieces, int i, string? image, float[] uv)
        {
            MeshImport.Piece old = pieces[i], p = MeshImport.Make(old.Name, old.Material, old.Pos, uv, null, image);
            MeshImport.Register(p);
            foreach (MapMarker m in doc.Markers) if (m.Kind == MapMarker.Mesh && m.Part == old.Key) m.Part = p.Key;
            pieces[i] = p;
        }

        static byte[] fakeGameRgba()
        {
            var px = new byte[32 * 32 * 4];
            for (int y = 0; y < 32; y++)
            {
                for (int x = 0; x < 32; x++)
                {
                    int i = (y * 32 + x) * 4;
                    px[i] = (byte)(x * 8); px[i + 1] = (byte)(y * 8); px[i + 2] = (byte)((x ^ y) * 8); px[i + 3] = 255;
                }
            }
            return px;
        }

        static byte[] PicturePixels() => MapPackTest.Picture(9, 32, 32).Rgba;

        // ---- meshes.bin v2 round trip ----
        static void Bin()
        {
            Console.WriteLine("meshes.bin v2");
            float[] pos = MapPackTest.Box(Vector3.Zero, Vector3.One);
            MapTexturePack.Source pic = MapPackTest.Picture(11, 16, 16);
            string key = MeshImport.AddImage("bin", 16, 16, pic.Rgba, opaque: true)!;
            float[] uv = MapPackTest.PlanarUv(pos, 1), col = Enumerable.Repeat(0.5f, pos.Length).ToArray();
            MeshImport.Piece p = MeshImport.Make("bin piece", "metal", pos, uv, col, key), q = MeshImport.Make("bin plain", "rock", pos);
            using var ms = new MemoryStream();
            MeshImport.Write(ms, new[] { p, q });
            ms.Position = 0;
            List<MeshImport.Piece> back = MeshImport.Read(ms);
            Check(back.Count == 2 && back[0].Key == p.Key && back[0].Image == key && back[0].Uv!.SequenceEqual(uv) && back[0].Col != null
                && back[1].Key == q.Key && back[1].Uv == null, "pieces with and without extras read back the same");
            Check(MapTexturePack.Get(key) != null, "and the picture is registered again from the file");
            using var plain = new MemoryStream();
            MeshImport.Write(plain, new[] { q });
            Check(BitConverter.ToInt32(plain.ToArray(), 4) == 1, "pieces without extras still write version 1");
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

        // -mmsurvey import2file file=<path>: one real file through the importer, with the real guard (every room of the import)
        // file=<path>[@x,y,z] (where the four starts go; default: over the middle of the pieces). Publishes the map ("T2 <name>")
        // and a twin without the pictures ("T2 <name> OFF") into <out>/real, compiles both and prints the split and the sizes
        public static void File1(string arg, string root)
        {
            string path = arg;
            Vector3? at = null;
            int sep = arg.LastIndexOf('@');
            if (sep > 0)
            {
                path = arg[..sep];
                float[] f = arg[(sep + 1)..].Split(',').Select(x => float.Parse(x, CultureInfo.InvariantCulture)).ToArray();
                at = new Vector3(f[0], f[1], f[2]);
            }
            File1Load(path, root, at);
        }

        static void File1Load(string path, string root, Vector3? at)
        {
            TextureLibrary? tex = TextureLibrary.Load();
            MeshImport.GuardLibrary = tex;
            MeshImport.GameTextures.Source = null;
            MeshImport.GameTextures.Reset();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            List<MeshImport.Piece> ps = MeshImport.Load(path);
            Console.WriteLine($"{Path.GetFileName(path)}: {ps.Count} pieces, {ps.Sum(p => p.Tris)} triangles, {ps.Count(p => p.Image != null)} with a picture, "
                + $"{ps.Count(p => p.Col != null)} with vertex colours in {clock.Elapsed.TotalSeconds:0.0} s; {MeshImport.ImageLine}; game rooms read {MeshImport.GameTextures.Rooms}");
            foreach (string n in MeshImport.ImageNotes) Console.WriteLine("  note: " + n);
            foreach (var g in ps.GroupBy(p => p.Image == null ? "(none)" : p.Image.StartsWith("img") ? "own picture" : p.Image).OrderBy(g => g.Key))
                Console.WriteLine($"  {g.Key}: {g.Count()} pieces, {g.Sum(p => p.Tris)} triangles");
            if (ps.Count == 0) return;
            string name = Path.GetFileNameWithoutExtension(path);
            Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
            foreach (MeshImport.Piece p in ps) { lo = Vector3.ComponentMin(lo, p.Min); hi = Vector3.ComponentMax(hi, p.Max); }
            Vector3 spawn = at ?? new Vector3((lo.X + hi.X) / 2, lo.Y + 1, (lo.Z + hi.Z) / 2);
            Console.WriteLine($"  bounds {lo} .. {hi}; starts at {spawn}");
            string dir = Path.GetFullPath(Path.Combine(root, "real"));
            Directory.CreateDirectory(dir);
            foreach (bool on in new[] { true, false })
            {
                string title = $"T2 {name}" + (on ? "" : " OFF");
                var doc = new MapDocument
                {
                    Name = title, Author = "Tester", Modes = new List<string> { "Battle" }, MapVersion = 1, World = new BlockWorld(),   // only the file's pieces
                    MapId = (on ? "t2real" : "t2roff") + Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(name))).ToLowerInvariant()[..26],
                };
                // a Quake map's own starts (MeshImport.Things), else four over the middle
                List<MapMarker> starts = at == null ? MeshImport.Things.Where(m => m.Kind == MapMarker.Spawn).Take(8).ToList() : new();
                if (starts.Count >= 2) doc.Markers.AddRange(starts.Select(m => new MapMarker { Kind = MapMarker.Spawn, X = m.X, Y = m.Y, Z = m.Z, Yaw = m.Yaw }));
                else for (int i = 0; i < 4; i++) doc.Markers.Add(new MapMarker { Kind = MapMarker.Spawn, X = spawn.X - 3 + 2 * i, Y = spawn.Y, Z = spawn.Z });
                foreach (MeshImport.Piece p0 in ps)
                {
                    MeshImport.Piece p = on ? p0 : MeshImport.Make(p0.Name, p0.Material, p0.Pos, null, p0.Col, null);
                    MeshImport.Register(p);
                    doc.Markers.Add(new MapMarker { Kind = MapMarker.Mesh, Part = p.Key, Room = Path.GetFileName(path) });
                }
                doc.Imports = new List<MapImport> { new MapImport { Group = Path.GetFileName(path), File = Path.GetFileName(path), Kind = "mesh" } };
                doc.Rights = new MapRights { Groups = { Path.GetFileName(path) }, Source = "test file for 9.3 T2 (not shared)" };
                var clockP = System.Diagnostics.Stopwatch.StartNew();
                MapPublish.Result r;
                try
                {
                    r = MapPublish.Publish(doc, tex!, Path.Combine(dir, on ? "on" : "off"));
                }
                catch (Exception ex) when (ex is MapGuard.Refused or InvalidDataException or InvalidOperationException)
                {
                    Console.WriteLine($"  {title}: PUBLISH refused: {ex.Message}");
                    continue;
                }
                MapPublish.Loaded l = MapPublish.Load(r.Path);
                MapPublish.Compile(l, Path.Combine(dir, (on ? "on" : "off") + "-room"), tex, false);
                Console.WriteLine($"  {title}: {MapShare.Token(File.ReadAllBytes(r.Path))} {r.Bytes / 1024} KB, pack {(r.PackPath == null ? "none" : $"{r.PackBytes / 1024} KB")}, "
                    + $"game textures {l.Info.GameTextures?.Count ?? 0}; drawn triangles {MapCompiler.LastTileSplit.Before:N0} -> {MapCompiler.LastTileSplit.After:N0} after the tile split; "
                    + $"collision.bin {Entry(r.Path, "collision.bin").Length:N0} bytes ({clockP.Elapsed.TotalSeconds:0.0} s) -> {r.Path}");
            }
        }
    }
}
