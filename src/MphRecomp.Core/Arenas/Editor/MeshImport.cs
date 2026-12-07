using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using MphRead;
using OpenTK.Mathematics;

namespace MphRecomp.Arenas.Editor
{
    // MAP MAKER E7a WHOLE-MAP IMPORT (docs/MAP_EDITOR.md section 4): a map made in Blender (or anything that writes glTF,
    // OBJ or Collada, or a Quake .map or .bsp) read into pieces, one per object and material. A piece is only its triangles (Y up, the file's own
    // origin and units) and its material's name; the map holds them in its meshes.bin entry and places each with a "mesh"
    // marker (Part = the piece's key). Materials never bring their pictures (owner 2026-11-06: no custom textures): their
    // names pick a library texture and a surface (Material below). The readers are ours and take only what a map needs:
    // positions, the node transforms and the material names.
    public static partial class MeshImport
    {
        public const int PieceMax = 256;
        public const int TriangleMax = 60000;   // one import, all pieces (the collision format holds 65,535 with the blocks)
        public static readonly string[] Extensions = { ".gltf", ".glb", ".obj", ".dae", ".map", ".bsp" };

        public sealed class Piece
        {
            public string Key = "";        // the content's hash: the same piece imported twice is the same key
            public string Name = "";       // "object" or "object / material"
            public string Material = "";
            public float[] Pos = Array.Empty<float>();   // x y z per triangle corner, counter-clockwise from the front
            public Vector3 Min, Max;
            public int Tris => Pos.Length / 9;
            // 9.3 T1: the piece's own picture (a MapTexturePack source key) and its u v per corner (2 per corner, in repeats,
            // v down). T2: the importers fill them (MeshImport.Images.cs) and meshes.bin version 2 keeps them. A picture that
            // is one of the game's textures is "lib:<id>" (a library texture) or "game:<room>|<tex>|<pal>" (any other room
            // texture of the player's import): a reference, never pixels
            public string? Image;
            public float[]? Uv;
            // T2: the file's vertex colours, r g b per corner (0..1, display space); null = all white
            public float[]? Col;
        }

        // every piece read or loaded this run, by key (a map's markers name them; undo snapshots keep only the names)
        static readonly Dictionary<string, Piece> Store = new();

        public static Piece? Get(string? key) => key != null && Store.TryGetValue(key, out Piece? p) ? p : null;

        public static Piece? Get(MapMarker m) => m.Kind == MapMarker.Mesh ? Get(m.Part) : null;

        public static void Register(Piece p) => Store[p.Key] = p;

        // ---- reading a file ----

        // the file's pieces (Y up, units as the file says, metres for glTF / OBJ); throws InvalidDataException when it can't be read
        public static List<Piece> Load(string path)
        {
            string ext = Path.GetExtension(path).ToLowerInvariant();
            var raw = new List<(string Obj, string Mat, List<Vector3> Pos)>();
            Things.Clear();
            ThingsLeftOut = 0;
            ClearNames();
            ClearImages();
            _faceArea = _hiddenArea = 0;
            switch (ext)
            {
            case ".obj": Obj(path, raw); break;
            case ".gltf":
            case ".glb": Gltf(path, raw); break;
            case ".dae": Dae(path, raw); break;
            case ".map": QuakeMap(path, raw); break;
            case ".bsp": QuakeBsp(path, raw); break;
            default: throw new InvalidDataException($"{ext}: not a mesh file (glTF, GLB, OBJ, Collada, or a Quake .map or .bsp)");
            }
            // survey batch 3: Blender object names as markers (and Blender lamps as lights), then every Thing's re-import key
            if (ext is not (".map" or ".bsp")) NameThings(raw);
            KeyThings();
            // one piece per object and material; an object with one material is named for the object alone
            // (a Quake map with more than a piece's worth of brush entities x textures folds its entities into the world)
            if (ext is ".map" or ".bsp" && raw.Select(r => (r.Obj, r.Mat)).Distinct().Count() > PieceMax)
            {
                for (int i = 0; i < raw.Count; i++) raw[i] = ("world", raw[i].Mat, raw[i].Pos);
            }
            var pieces = new List<Piece>();
            // 9.3 T2: a part's picture splits its object x material too (two pictures under one material name)
            foreach (var group in raw.Where(r => r.Pos.Count >= 3).GroupBy(r => (r.Obj, r.Mat, Img: ImageOf(r.Pos))))
            {
                var pos = new List<float>();
                static bool Keep(List<Vector3> p, int i) => Vector3.Cross(p[i + 1] - p[i], p[i + 2] - p[i]).LengthSquared >= 1e-12f;
                foreach (var r in group)
                {
                    for (int i = 0; i + 2 < r.Pos.Count; i += 3)
                    {
                        if (!Keep(r.Pos, i)) continue;
                        Vector3 a = r.Pos[i], b = r.Pos[i + 1], c = r.Pos[i + 2];
                        pos.Add(a.X); pos.Add(a.Y); pos.Add(a.Z); pos.Add(b.X); pos.Add(b.Y); pos.Add(b.Z); pos.Add(c.X); pos.Add(c.Y); pos.Add(c.Z);
                    }
                }
                if (pos.Count == 0) continue;
                (float[]? uv, float[]? col) = Gather(group.Select(r => r.Pos), Keep);
                string? image = group.Key.Img;
                if (image == null) uv = null;   // UVs only matter with a picture
                bool many = raw.Where(r => r.Obj == group.Key.Obj).Select(r => (r.Mat, ImageOf(r.Pos))).Distinct().Count() > 1;
                bool sameMat = raw.Where(r => r.Obj == group.Key.Obj && r.Mat == group.Key.Mat).Select(r => ImageOf(r.Pos)).Distinct().Count() > 1;
                string name = many ? $"{group.Key.Obj} / {group.Key.Mat}" : group.Key.Obj;
                if (sameMat && image != null) name += $" ({MapTexturePack.Get(image)?.Name ?? image})";
                pieces.Add(Make(name, group.Key.Mat, pos.ToArray(), uv, col, image));
            }
            if (pieces.Count == 0) throw new InvalidDataException("no triangles in the file");
            if (pieces.Count > PieceMax) throw new InvalidDataException($"{pieces.Count} pieces: at most {PieceMax} (join some objects in Blender)");
            int tris = pieces.Sum(p => p.Tris);
            if (tris > TriangleMax) throw new InvalidDataException($"{tris} triangles: at most {TriangleMax} (decimate in Blender)");
            return pieces;
        }

        public static Piece Make(string name, string material, float[] pos) => Make(name, material, pos, null, null, null);

        // 9.3 T2: with the file's texture coordinates, vertex colours and picture (a piece with none of them keys as before)
        public static Piece Make(string name, string material, float[] pos, float[]? uv, float[]? col, string? image)
        {
            if (uv != null && uv.Length != pos.Length / 3 * 2) uv = null;
            if (col != null && col.Length != pos.Length) col = null;
            // vertex colours are kept as meshes.bin stores them (bytes), so a piece keys the same after a save and load
            if (col != null)
            {
                var q = new float[col.Length];
                for (int i = 0; i < q.Length; i++) q[i] = Math.Clamp((int)MathF.Round(col[i] * 255), 0, 255) / 255f;
                col = q;
            }
            var p = new Piece { Name = name, Material = material, Pos = pos, Uv = uv, Col = col, Image = image };
            Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
            for (int i = 0; i + 2 < pos.Length; i += 3)
            {
                var v = new Vector3(pos[i], pos[i + 1], pos[i + 2]);
                lo = Vector3.ComponentMin(lo, v);
                hi = Vector3.ComponentMax(hi, v);
            }
            (p.Min, p.Max) = (lo, hi);
            using var sha = System.Security.Cryptography.SHA1.Create();
            var bytes = new byte[pos.Length * 4];
            Buffer.BlockCopy(pos, 0, bytes, 0, bytes.Length);
            byte[] names = Encoding.UTF8.GetBytes(name + "\n" + material + "\n");
            sha.TransformBlock(names, 0, names.Length, null, 0);
            if (uv != null || col != null || image != null)
            {
                byte[] img = Encoding.UTF8.GetBytes("\n" + (image ?? "") + "\n");
                sha.TransformBlock(img, 0, img.Length, null, 0);
                foreach (float[]? a in new[] { uv, col })
                {
                    if (a == null) continue;
                    var ab = new byte[a.Length * 4];
                    Buffer.BlockCopy(a, 0, ab, 0, ab.Length);
                    sha.TransformBlock(ab, 0, ab.Length, null, 0);
                }
            }
            sha.TransformFinalBlock(bytes, 0, bytes.Length);
            p.Key = Convert.ToHexString(sha.Hash!, 0, 8).ToLowerInvariant();
            return p;
        }

        static float F(string s) => float.Parse(s, NumberStyles.Float, CultureInfo.InvariantCulture);

        // OBJ: o / g name the object, usemtl the material; faces fanned into triangles (Blender writes Y up)
        // 9.3 T2: vt (texture coordinates, v up in OBJ), vertex colours ("v x y z r g b", Blender's colour attribute
        // export) and the .mtl's map_Kd picture (its -s / -o scale and offset applied); map_d or d < 1 keeps the
        // picture's alpha, else it is opaque
        static void Obj(string path, List<(string, string, List<Vector3>)> raw)
        {
            var verts = new List<Vector3>();
            var cols = new List<Vector3?>();
            var uvs = new List<Vector2>();
            string dir = Path.GetDirectoryName(path) ?? ".";
            var mtl = new Dictionary<string, (string? Image, Vector2 Scale, Vector2 Offset)>();
            string obj = Path.GetFileNameWithoutExtension(path), mat = "";
            List<Vector3>? cur = null;
            foreach (string line in File.ReadLines(path))
            {
                string[] w = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (w.Length == 0 || w[0].StartsWith('#')) continue;
                switch (w[0])
                {
                case "v" when w.Length >= 4:
                    verts.Add(new Vector3(F(w[1]), F(w[2]), F(w[3])));
                    cols.Add(w.Length >= 7 ? new Vector3(F(w[4]), F(w[5]), F(w[6])) : null);
                    break;
                case "vt" when w.Length >= 2: uvs.Add(new Vector2(F(w[1]), w.Length >= 3 ? F(w[2]) : 0)); break;
                case "mtllib" when w.Length > 1: ObjMtl(dir, line.Trim()[6..].Trim(), mtl); break;
                case "o":
                case "g": obj = w.Length > 1 ? string.Join(' ', w.Skip(1)) : obj; cur = null; break;
                case "usemtl": mat = w.Length > 1 ? string.Join(' ', w.Skip(1)) : ""; cur = null; break;
                case "f" when w.Length >= 4:
                {
                    if (cur == null)
                    {
                        cur = new List<Vector3>();
                        raw.Add((obj, mat, cur));
                        if (mtl.TryGetValue(mat, out var m) && m.Image != null) Ex(cur).Image = m.Image;
                    }
                    var idx = new int[w.Length - 1];
                    var tdx = new int[w.Length - 1];
                    for (int i = 1; i < w.Length; i++)
                    {
                        string[] parts = w[i].Split('/');
                        int k = int.Parse(parts[0], CultureInfo.InvariantCulture);
                        idx[i - 1] = k < 0 ? verts.Count + k : k - 1;
                        if (idx[i - 1] < 0 || idx[i - 1] >= verts.Count) throw new InvalidDataException($"OBJ: bad vertex {w[i]}");
                        tdx[i - 1] = -1;
                        if (parts.Length > 1 && parts[1].Length > 0 && int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int t))
                        {
                            t = t < 0 ? uvs.Count + t : t - 1;
                            if (t >= 0 && t < uvs.Count) tdx[i - 1] = t;
                        }
                    }
                    mtl.TryGetValue(mat, out var mm);
                    Vector2 scale = mm.Image != null ? mm.Scale : Vector2.One, offset = mm.Image != null ? mm.Offset : Vector2.Zero;
                    Extra? ex = null;
                    void Corner(int c)
                    {
                        cur!.Add(verts[idx[c]]);
                        if (tdx.Any(q => q >= 0) || cols[idx[c]] != null)
                        {
                            ex ??= Ex(cur);
                            // a part's earlier corners had none: pad them, so the lists stay one per corner
                            while (ex.Uv.Count < cur.Count - 1) ex.Uv.Add(Vector2.Zero);
                            Vector2 tc = tdx[c] >= 0 ? uvs[tdx[c]] : Vector2.Zero;
                            ex.Uv.Add(new Vector2(tc.X * scale.X + offset.X, 1 - (tc.Y * scale.Y + offset.Y)));
                            if (cols[idx[c]] is Vector3 vc)
                            {
                                ex.Col ??= new List<Vector3>();
                                while (ex.Col.Count < cur.Count - 1) ex.Col.Add(Vector3.One);
                                ex.Col.Add(vc);
                            }
                            else ex.Col?.Add(Vector3.One);
                        }
                        else if (Extras.TryGetValue(cur, out Extra? had))
                        {
                            had.Uv.Add(Vector2.Zero);
                            had.Col?.Add(Vector3.One);
                        }
                    }
                    for (int i = 1; i + 1 < idx.Length; i++) { Corner(0); Corner(i); Corner(i + 1); }
                    break;
                }
                }
            }
        }

        // a .mtl's materials: map_Kd (the base colour picture, with -s / -o), map_d or d < 1 (the picture's alpha is used)
        static void ObjMtl(string dir, string file, Dictionary<string, (string? Image, Vector2 Scale, Vector2 Offset)> into)
        {
            string? path = FindImageLike(dir, file);
            if (path == null)
            {
                Note($"material library not found: {file}");
                return;
            }
            var found = new List<(string Name, string? Map, bool Alpha, Vector2 Scale, Vector2 Offset)>();
            foreach (string line in File.ReadLines(path))
            {
                string t = line.Trim();
                string[] w = t.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (w.Length == 0 || w[0].StartsWith('#')) continue;
                string key = w[0].ToLowerInvariant();
                if (key == "newmtl") { found.Add((t[6..].Trim(), null, false, Vector2.One, Vector2.Zero)); continue; }
                if (found.Count == 0) continue;
                var m = found[^1];
                if (key == "map_kd")
                {
                    // options first (-s u v [w], -o u v [w], -bm n, -clamp on ...), then the file (may hold spaces)
                    int i = 1;
                    Vector2 s = Vector2.One, o = Vector2.Zero;
                    while (i < w.Length && w[i].StartsWith('-') && w[i].Length > 1 && !char.IsDigit(w[i][1]))
                    {
                        string opt = w[i++].ToLowerInvariant();
                        int nums = opt is "-s" or "-o" or "-t" ? 3 : opt == "-mm" ? 2 : 1;
                        var vals = new List<float>();
                        for (int k = 0; k < nums && i < w.Length && float.TryParse(w[i], NumberStyles.Float, CultureInfo.InvariantCulture, out float f); k++, i++) vals.Add(f);
                        if (opt is "-clamp" or "-blendu" or "-blendv" or "-imfchan" or "-type" && vals.Count == 0 && i < w.Length) i++;
                        if (opt == "-s" && vals.Count >= 2) s = new Vector2(vals[0], vals[1]);
                        if (opt == "-o" && vals.Count >= 2) o = new Vector2(vals[0], vals[1]);
                    }
                    if (i < w.Length) found[^1] = (m.Name, string.Join(' ', w.Skip(i)), m.Alpha, s, o);
                }
                else if (key == "map_d") found[^1] = (m.Name, m.Map, true, m.Scale, m.Offset);
                else if (key == "d" && w.Length > 1 && float.TryParse(w[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float d) && d < 0.999f)
                    found[^1] = (m.Name, m.Map, true, m.Scale, m.Offset);
            }
            foreach (var m in found)
            {
                string? image = m.Map != null ? ImageFile(dir, m.Map, opaque: !m.Alpha) : null;
                into[m.Name] = (image, m.Scale, m.Offset);
            }
        }

        // a file the import names (a .mtl, a .wad): beside the import or anywhere under its folder
        static string? FindImageLike(string dir, string reference) => FindImage(dir, reference);

        // ---- Quake .map (E8): brushes straight from the level editor's file, no Blender step ----

        // Quake units to Hunters units: Quake's eye is 46 units over the feet, the hunter's 1.2 (PlayerController.EyeHeight)
        public const float QuakeScale = 1 / 40f;

        // Quake / Half-Life (Valve 220) / Quake 2 / Quake 3 (plain and brushDef) / Doom 3 (brushDef3) .map files: every
        // brush is cut into its faces (each face's plane clipped by the brush's other planes), Z up turned Y up. Pieces are
        // one per entity x texture: "world" for worldspawn, "func_door #2" for brush entities; trigger_* entities and the
        // tool faces (trigger, skip, hint, origin) are dropped; clip, sky, caulk and nodraw become invisible walls; liquids
        // (*name) water, *lava lava, *slime acid; func_illusionary noclip. Patches (curved Quake 3 surfaces) are skipped.
        // Faces hidden inside another brush of the same entity are cut away (MergeBrushFaces), like the Quake compilers do.
        static void QuakeMap(string path, List<(string, string, List<Vector3>)> raw)
        {
            List<(string Text, bool Quoted)> tok = QuakeTokens(File.ReadAllText(path));
            int at = 0;
            (string Text, bool Quoted) Next() => at < tok.Count ? tok[at++] : throw new InvalidDataException("Quake map: the file ends inside an entity");
            string Peek() => at < tok.Count ? tok[at].Text : "";
            void SkipBlock()   // a { ... } whose { was just read
            {
                for (int depth = 1; depth > 0;)
                {
                    string t = Next().Text;
                    if (t == "{") depth++;
                    else if (t == "}") depth--;
                }
            }
            var groups = new Dictionary<(string, string, string?), List<Vector3>>();
            var kinds = new Dictionary<string, int>();
            var ents = new List<QuakeEnt>();
            string dir = Path.GetDirectoryName(path) ?? ".";
            _qFaceAxes.Clear();
            if (Peek() == "Version") at += 2;   // Doom 3 / Quake 4 files open with "Version 2"
            while (at < tok.Count)
            {
                if (Next().Text != "{") throw new InvalidDataException("Quake map: expected { to open an entity");
                var keys = new Dictionary<string, string>();
                var brushes = new List<List<(Vector3d N, double D, string Tex)>>();
                while (Peek() != "}")
                {
                    (string text, bool quoted) = Next();
                    if (quoted) { keys[text] = Next().Text; continue; }
                    if (text != "{") throw new InvalidDataException($"Quake map: unexpected '{text}'");
                    // a brush: plain faces, or brushDef { faces } / brushDef3 { faces }; a patch is skipped whole
                    bool def = false;
                    if (Peek() is "patchDef2" or "patchDef3" or "patchDefWS")
                    {
                        SkipBlock();
                        continue;
                    }
                    if (Peek() is "brushDef" or "brushDef3")
                    {
                        Next();
                        if (Next().Text != "{") throw new InvalidDataException("Quake map: expected { after brushDef");
                        def = true;
                    }
                    var faces = new List<(Vector3d, double, string)>();
                    while (Peek() != "}")
                    {
                        var nums = new List<double>();
                        if (Next().Text != "(") throw new InvalidDataException("Quake map: expected ( to start a face");
                        for (string t; (t = Next().Text) != ")";) nums.Add(double.Parse(t, NumberStyles.Float, CultureInfo.InvariantCulture));
                        Vector3d n;
                        double d;
                        if (nums.Count == 4)   // Doom 3: the plane's equation a x + b y + c z + d = 0
                        {
                            n = new Vector3d(nums[0], nums[1], nums[2]);
                            d = -nums[3];
                        }
                        else
                        {
                            for (int k = 0; k < 2; k++)
                            {
                                if (Next().Text != "(") throw new InvalidDataException("Quake map: a face needs three points");
                                for (string t; (t = Next().Text) != ")";) nums.Add(double.Parse(t, NumberStyles.Float, CultureInfo.InvariantCulture));
                            }
                            if (nums.Count != 9) throw new InvalidDataException("Quake map: a face point needs three numbers");
                            var p0 = new Vector3d(nums[0], nums[1], nums[2]);
                            var p1 = new Vector3d(nums[3], nums[4], nums[5]);
                            var p2 = new Vector3d(nums[6], nums[7], nums[8]);
                            n = Vector3d.Cross(p0 - p1, p2 - p1);
                            d = 0;
                            if (n.LengthSquared > 1e-12) d = Vector3d.Dot(p0, n.Normalized());
                        }
                        double[]? matrix = null;
                        if (Peek() == "(")   // brushDef / brushDef3's texture matrix ( ( a b c ) ( d e f ) )
                        {
                            var mnums = new List<double>();
                            for (int depth = 0; ;)
                            {
                                string t = Next().Text;
                                if (t == "(") depth++;
                                else if (t == ")" && --depth == 0) break;
                                else if (t != ")" && double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out double mv)) mnums.Add(mv);
                            }
                            matrix = mnums.ToArray();
                        }
                        string tex = Next().Text;
                        // the rest of the face: offsets, rotation, scales, Valve 220 [ axes ], Quake 2/3 flags
                        var rest = new List<string>();
                        while (Peek() is not ("(" or "}" or "")) rest.Add(Next().Text);
                        if (n.LengthSquared > 1e-12)
                        {
                            // 9.3 T2: the face's texture axes ride on its texture name ("name\u0001index") through the
                            // brush cutting; QuakeMaterial ignores the tag
                            _qFaceAxes.Add(QuakeFaceAxes(n.Normalized(), matrix, rest));
                            faces.Add((n.Normalized(), d, tex + QTag + (_qFaceAxes.Count - 1).ToString(CultureInfo.InvariantCulture)));
                        }
                    }
                    Next();   // the brush's }
                    if (def && Next().Text != "}") throw new InvalidDataException("Quake map: expected } to close brushDef");
                    if (faces.Count >= 4) brushes.Add(faces);
                }
                Next();   // the entity's }
                string cls = keys.TryGetValue("classname", out string? c) ? c : "";
                var ent = new QuakeEnt(keys);
                ents.Add(ent);
                if (brushes.Count == 0) continue;
                if (cls.StartsWith("trigger_", StringComparison.OrdinalIgnoreCase) || QuakeReplaced(cls))
                {
                    // no brushes, only the box round them (a trigger's reach, a door's size) for its marker
                    foreach (var faces in brushes)
                    {
                        List<(List<Vector3d>, string)> polys = BrushFaces(faces, 1);
                        if (polys.Count < 4) polys = BrushFaces(faces, -1);
                        foreach ((List<Vector3d> poly, _) in polys) foreach (Vector3d p in poly) ent.Add(p);
                    }
                    continue;
                }
                if (cls is "" or "worldspawn" && keys.TryGetValue("wad", out string? wads))
                    _qWadNames.AddRange(wads.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
                string obj = cls is "" or "worldspawn" ? "world" : $"{cls} #{(kinds[cls] = kinds.GetValueOrDefault(cls) + 1)}";
                bool noclip = cls.Equals("func_illusionary", StringComparison.OrdinalIgnoreCase);
                var solids = new List<Brush>();
                foreach (var faces in brushes)
                {
                    // the planes face out of the brush (inside = behind every plane); a file with the other winding is
                    // caught per brush: its faces all clip away, so it's tried again turned round
                    int sign = 1;
                    List<(List<Vector3d>, string)> polys = BrushFaces(faces, 1);
                    if (polys.Count < 4) polys = BrushFaces(faces, sign = -1);
                    solids.Add(new Brush(faces.Select(f => (f.N * sign, f.D * sign)).ToList(), polys));
                }
                foreach ((List<Vector3d> poly, string tex) in MergeBrushFaces(solids))
                {
                    string? mat = QuakeMaterial(tex);
                    if (mat == null) continue;
                    if (noclip && !mat.Contains("invisible")) mat += " (noclip)";
                    // 9.3 T2: the face's picture (the folder's .wad files, loose pictures) and its axes
                    (string texName, QTexAxes? ax) = QuakeFaceTex(tex);
                    (string? pic, int tw, int th) = ax != null && !mat.Contains("invisible") ? QuakeTexture(dir, texName) : (null, 0, 0);
                    if (pic == null) ax = null;
                    if (!groups.TryGetValue((obj, mat, pic), out List<Vector3>? list))
                    {
                        groups[(obj, mat, pic)] = list = new List<Vector3>();
                        raw.Add((obj, mat, list));
                        if (pic != null) Ex(list).Image = pic;
                    }
                    // Z up -> Y up (x, y, z) -> (x, z, -y): a turn, so the winding stays counter-clockwise from the front
                    Vector3 V(Vector3d p) => new Vector3((float)p.X, (float)p.Z, (float)-p.Y) * QuakeScale;
                    for (int i = 1; i + 1 < poly.Count; i++)
                    {
                        list.Add(V(poly[0])); list.Add(V(poly[i])); list.Add(V(poly[i + 1]));
                        if (ax is QTexAxes a)
                        {
                            List<Vector2> uv = Extras[list].Uv;
                            uv.Add(a.Uv(poly[0], tw, th)); uv.Add(a.Uv(poly[i], tw, th)); uv.Add(a.Uv(poly[i + 1], tw, th));
                        }
                    }
                }
            }
            QuakeThings(ents, raw);
        }

        sealed class Brush
        {
            public readonly List<(Vector3d N, double D)> Planes;
            public readonly List<(List<Vector3d> Poly, string Tex)> Faces;
            public readonly Vector3d Min, Max;
            public readonly bool Cuts;   // every face plain solid: liquids, clip, sky and tool brushes hide nothing
            public Brush(List<(Vector3d, double)> planes, List<(List<Vector3d>, string)> faces)
            {
                Planes = planes;
                Faces = faces;
                Min = new Vector3d(double.MaxValue);
                Max = new Vector3d(double.MinValue);
                foreach ((List<Vector3d> poly, _) in faces)
                {
                    foreach (Vector3d p in poly)
                    {
                        Min = Vector3d.ComponentMin(Min, p);
                        Max = Vector3d.ComponentMax(Max, p);
                    }
                }
                Cuts = faces.Count >= 4 && faces.All(f => QuakeMaterial(f.Item2) is string m && !m.Contains('('));
            }
        }

        // how much of the last Quake map's brush face area MergeBrushFaces cut away, in percent (cut faces split into
        // more triangles, so a triangle count can't show it)
        public static int HiddenPercent => _faceArea > 0 ? (int)Math.Round(_hiddenArea * 100 / _faceArea) : 0;
        static double _faceArea, _hiddenArea;

        // the faces of an entity's brushes with the parts inside another solid brush cut away (the Quake compilers' CSG):
        // a face is split by each cutter brush's planes and the piece inside it dropped. A piece on one of the cutter's
        // planes facing the other way (two brushes touching) is inside too; two faces on one plane facing the same way
        // keep the earlier brush's copy. Touching walls, floors under walls and overlapping brushes lose their hidden
        // faces, about half a typical map's triangles.
        static List<(List<Vector3d>, string)> MergeBrushFaces(List<Brush> brushes)
        {
            const double Eps = 1e-3;
            var result = new List<(List<Vector3d>, string)>();
            for (int i = 0; i < brushes.Count; i++)
            {
                Brush b = brushes[i];
                foreach ((List<Vector3d> face, string tex) in b.Faces)
                {
                    var pieces = new List<List<Vector3d>> { face };
                    for (int j = 0; j < brushes.Count && pieces.Count > 0; j++)
                    {
                        Brush c = brushes[j];
                        if (j == i || !c.Cuts || c.Min.X > b.Max.X + Eps || c.Max.X < b.Min.X - Eps || c.Min.Y > b.Max.Y + Eps
                            || c.Max.Y < b.Min.Y - Eps || c.Min.Z > b.Max.Z + Eps || c.Max.Z < b.Min.Z - Eps) continue;
                        var next = new List<List<Vector3d>>();
                        foreach (List<Vector3d> piece in pieces) CutByBrush(piece, c, j > i, next);
                        pieces = next;
                    }
                    foreach (List<Vector3d> piece in pieces)
                    {
                        if (Area(piece) > 1e-4) result.Add((piece, tex));
                    }
                }
            }
            double before = brushes.Sum(b => b.Faces.Sum(f => Area(f.Poly))), after = result.Sum(f => Area(f.Item1));
            _faceArea += before;
            _hiddenArea += Math.Max(before - after, 0);
            return result;

            // the parts of poly outside brush c go to kept; keepSame: a face on one of c's planes facing the same way stays
            static void CutByBrush(List<Vector3d> poly, Brush c, bool keepSame, List<List<Vector3d>> kept)
            {
                List<Vector3d> rest = poly;
                foreach ((Vector3d n, double d) in c.Planes)
                {
                    bool front = false, back = false;
                    foreach (Vector3d p in rest)
                    {
                        double dist = Vector3d.Dot(n, p) - d;
                        if (dist > Eps) front = true;
                        else if (dist < -Eps) back = true;
                    }
                    if (!front && !back)   // on the plane
                    {
                        if (keepSame && Vector3d.Dot(Normal(rest), n) > 0)
                        {
                            kept.Add(rest);
                            return;
                        }
                        continue;
                    }
                    if (!back)   // wholly outside this plane, so outside the brush
                    {
                        kept.Add(rest);
                        return;
                    }
                    if (!front) continue;
                    var f = new List<Vector3d>(rest.Count + 1);
                    var k = new List<Vector3d>(rest.Count + 1);
                    for (int i = 0; i < rest.Count; i++)
                    {
                        Vector3d a = rest[i], b = rest[(i + 1) % rest.Count];
                        double da = Vector3d.Dot(n, a) - d, db = Vector3d.Dot(n, b) - d;
                        if (da >= -Eps) f.Add(a);
                        if (da <= Eps) k.Add(a);
                        if ((da < -Eps && db > Eps) || (da > Eps && db < -Eps))
                        {
                            Vector3d x = a + (b - a) * (da / (da - db));
                            f.Add(x);
                            k.Add(x);
                        }
                    }
                    if (f.Count >= 3) kept.Add(f);
                    if (k.Count < 3) return;
                    rest = k;
                }
                // inside every plane: hidden
            }
        }

        static Vector3d Normal(List<Vector3d> poly)
        {
            Vector3d a = Vector3d.Zero;
            for (int k = 0; k < poly.Count; k++) a += Vector3d.Cross(poly[k], poly[(k + 1) % poly.Count]);
            return a;
        }

        static double Area(List<Vector3d> poly) => Normal(poly).Length / 2;

        // each face's polygon: a big square on its plane cut by the brush's other planes (kept behind them), wound
        // counter-clockwise seen from outside; sign -1 reads the planes the other way round
        // (internal: brush tools B1's SolidMesher builds free solids' faces with it too, with a tighter `eps`: a point that
        // near a plane counts as on it, which moves a corner where two faces meet at a shallow angle by up to eps / sin of
        // that angle (11-27))
        internal static List<(List<Vector3d>, string)> BrushFaces(List<(Vector3d N, double D, string Tex)> faces, int sign, double eps = 1e-3)
        {
            const double Big = 1 << 18, Eps = 1e-3;
            var result = new List<(List<Vector3d>, string)>();
            for (int i = 0; i < faces.Count; i++)
            {
                Vector3d n = faces[i].N * sign;
                double d = faces[i].D * sign;
                Vector3d up = Math.Abs(n.Z) > 0.9 ? Vector3d.UnitX : Vector3d.UnitZ;
                Vector3d u = Vector3d.Cross(up, n).Normalized(), v = Vector3d.Cross(n, u);
                Vector3d mid = n * d;
                var poly = new List<Vector3d> { mid + (u + v) * Big, mid + (v - u) * Big, mid - (u + v) * Big, mid + (u - v) * Big };
                for (int j = 0; j < faces.Count && poly.Count >= 3; j++)
                {
                    if (j == i) continue;
                    Vector3d cn = faces[j].N * sign;
                    double cd = faces[j].D * sign;
                    if (Vector3d.Dot(cn, n) > 1 - 1e-9 && Math.Abs(cd - d) < Eps) continue;   // the same plane twice
                    var kept = new List<Vector3d>(poly.Count + 1);
                    for (int k = 0; k < poly.Count; k++)
                    {
                        Vector3d a = poly[k], b = poly[(k + 1) % poly.Count];
                        double da = Vector3d.Dot(cn, a) - cd, db = Vector3d.Dot(cn, b) - cd;
                        if (da <= eps) kept.Add(a);
                        if ((da < -eps && db > eps) || (da > eps && db < -eps)) kept.Add(a + (b - a) * (da / (da - db)));
                    }
                    poly = kept;
                }
                if (poly.Count < 3) continue;
                Vector3d area = Vector3d.Zero;
                for (int k = 0; k < poly.Count; k++) area += Vector3d.Cross(poly[k], poly[(k + 1) % poly.Count]);
                if (area.Length < 1e-6) continue;
                if (Vector3d.Dot(area, n) < 0) poly.Reverse();
                result.Add((poly, faces[i].Tex));
            }
            return result;
        }

        // the texture's name -> a material name for Material(): null drops the face (tool textures that only steer the
        // compiler); the name is kept so a word in it ("metal1_2", "rock3_8", "ice") can still pick a texture
        static string? QuakeMaterial(string tex)
        {
            int tag = tex.IndexOf(QTag);
            if (tag >= 0) tex = tex[..tag];
            string low = tex.ToLowerInvariant().Replace('\\', '/');
            string name = low[(low.LastIndexOf('/') + 1)..];
            if (name is "trigger" or "aaatrigger" or "skip" or "hint" or "hintskip" or "origin" or "areaportal" or "null" or "bbox"
                || low.StartsWith("common/trigger")) return null;
            if (name.Contains("clip") || name.StartsWith("sky") || name.EndsWith("sky") || name is "caulk" or "nodraw" or "black")
                return $"{name} (invisible)";
            if (name.StartsWith('*') || name.StartsWith('!'))
                return name.Contains("lava") ? $"{name} (lava)" : name.Contains("slime") ? $"{name} (acid)" : $"{name} (water)";
            return name;
        }

        static List<(string, bool)> QuakeTokens(string s)
        {
            var list = new List<(string, bool)>();
            for (int i = 0; i < s.Length;)
            {
                char ch = s[i];
                if (char.IsWhiteSpace(ch)) { i++; continue; }
                if (ch == '/' && i + 1 < s.Length && s[i + 1] == '/')
                {
                    while (i < s.Length && s[i] != '\n') i++;
                    continue;
                }
                if (ch == '"')
                {
                    int end = s.IndexOf('"', i + 1);
                    if (end < 0) throw new InvalidDataException("Quake map: a \" isn't closed");
                    list.Add((s[(i + 1)..end], true));
                    i = end + 1;
                    continue;
                }
                if (ch is '{' or '}' or '(' or ')')
                {
                    list.Add((ch.ToString(), false));
                    i++;
                    continue;
                }
                int start = i;
                while (i < s.Length && !char.IsWhiteSpace(s[i]) && s[i] is not ('{' or '}' or '(' or ')' or '"')) i++;
                list.Add((s[start..i], false));
            }
            return list;
        }

        // glTF 2.0 (.gltf with its .bin or embedded buffers, or .glb): every mesh node of the default scene through its
        // transforms (glTF is Y up, metres)
        static void Gltf(string path, List<(string, string, List<Vector3>)> raw)
        {
            byte[] file = File.ReadAllBytes(path);
            byte[]? glbBin = null;
            JsonDocument json;
            if (file.Length >= 12 && BitConverter.ToUInt32(file, 0) == 0x46546C67)   // "glTF"
            {
                int at = 12;
                JsonDocument? j = null;
                while (at + 8 <= file.Length)
                {
                    int len = BitConverter.ToInt32(file, at), type = BitConverter.ToInt32(file, at + 4);
                    if (type == 0x4E4F534A) j = JsonDocument.Parse(new ReadOnlyMemory<byte>(file, at + 8, len));
                    else if (type == 0x004E4942) glbBin = file.AsSpan(at + 8, len).ToArray();
                    at += 8 + len;
                }
                json = j ?? throw new InvalidDataException("GLB: no JSON chunk");
            }
            else json = JsonDocument.Parse(file);
            using (json)
            {
                JsonElement root = json.RootElement;
                string dir = Path.GetDirectoryName(path) ?? ".";
                if (root.TryGetProperty("asset", out JsonElement asset) && asset.TryGetProperty("copyright", out JsonElement copy))
                    Credit = (copy.GetString() ?? "").Trim();
                // survey batch 3: Blender's lamps (KHR_lights_punctual)
                JsonElement[] lamps = root.TryGetProperty("extensions", out JsonElement rx) && rx.TryGetProperty("KHR_lights_punctual", out JsonElement rl)
                    ? Arr(rl, "lights").ToArray() : Array.Empty<JsonElement>();
                var buffers = new List<byte[]>();
                foreach (JsonElement b in Arr(root, "buffers"))
                {
                    if (!b.TryGetProperty("uri", out JsonElement uri)) { buffers.Add(glbBin ?? Array.Empty<byte>()); continue; }
                    string u = uri.GetString() ?? "";
                    int comma = u.IndexOf(',');
                    buffers.Add(u.StartsWith("data:") && comma > 0 ? Convert.FromBase64String(u[(comma + 1)..])
                        : File.ReadAllBytes(Path.Combine(dir, Uri.UnescapeDataString(u))));
                }
                JsonElement[] views = Arr(root, "bufferViews").ToArray(), accessors = Arr(root, "accessors").ToArray();
                JsonElement[] meshes = Arr(root, "meshes").ToArray(), nodes = Arr(root, "nodes").ToArray(), mats = Arr(root, "materials").ToArray();

                // an accessor's items as floats (count x components)
                (float[] Data, int Comps, int Count) Read(int index)
                {
                    JsonElement a = accessors[index];
                    int count = a.GetProperty("count").GetInt32(), ct = a.GetProperty("componentType").GetInt32();
                    int comps = a.GetProperty("type").GetString() switch { "SCALAR" => 1, "VEC2" => 2, "VEC3" => 3, "VEC4" => 4, _ => 1 };
                    var data = new float[count * comps];
                    if (!a.TryGetProperty("bufferView", out JsonElement bvi)) return (data, comps, count);
                    JsonElement bv = views[bvi.GetInt32()];
                    byte[] buf = buffers[bv.GetProperty("buffer").GetInt32()];
                    int size = ct switch { 5120 or 5121 => 1, 5122 or 5123 => 2, _ => 4 };
                    int start = Int(bv, "byteOffset") + Int(a, "byteOffset"), stride = Int(bv, "byteStride");
                    if (stride == 0) stride = size * comps;
                    for (int i = 0; i < count; i++)
                    {
                        for (int c = 0; c < comps; c++)
                        {
                            int o = start + i * stride + c * size;
                            data[i * comps + c] = ct switch
                            {
                                5126 => BitConverter.ToSingle(buf, o),
                                5125 => BitConverter.ToUInt32(buf, o),
                                5123 => BitConverter.ToUInt16(buf, o),
                                5121 => buf[o],
                                5122 => BitConverter.ToInt16(buf, o),
                                _ => (sbyte)buf[o],
                            };
                        }
                    }
                    return (data, comps, count);
                }

                // 9.3 T2: a material's base colour picture (an image's uri beside the file, a data: uri or a bufferView of
                // the .glb), which TEXCOORD_n it uses, KHR_texture_transform, and the base colour factor (multiplied into
                // the corners when there is a picture: without one the material's name rule decides as before)
                JsonElement[] images = Arr(root, "images").ToArray(), textures = Arr(root, "textures").ToArray();
                var matImage = new Dictionary<int, (string? Image, int Set, Matrix3 Uv, Vector3 Tint)>();
                (string? Image, int Set, Matrix3 Uv, Vector3 Tint) MatImage(int m)
                {
                    if (matImage.TryGetValue(m, out var known)) return known;
                    (string? Image, int Set, Matrix3 Uv, Vector3 Tint) r = (null, 0, Matrix3.Identity, Vector3.One);
                    if (m >= 0 && m < mats.Length && mats[m].TryGetProperty("pbrMetallicRoughness", out JsonElement pbr))
                    {
                        float[]? f = Floats(pbr, "baseColorFactor");
                        bool opaque = !(mats[m].TryGetProperty("alphaMode", out JsonElement am) && am.GetString() is "MASK" or "BLEND");
                        if (pbr.TryGetProperty("baseColorTexture", out JsonElement bt) && bt.TryGetProperty("index", out JsonElement ti)
                            && ti.GetInt32() is int tex && tex >= 0 && tex < textures.Length && textures[tex].TryGetProperty("source", out JsonElement si)
                            && si.GetInt32() is int img && img >= 0 && img < images.Length)
                        {
                            JsonElement im = images[img];
                            string name = im.TryGetProperty("name", out JsonElement inm) ? inm.GetString() ?? $"image {img}" : $"image {img}";
                            string? key = null;
                            if (im.TryGetProperty("uri", out JsonElement iu))
                            {
                                string u = iu.GetString() ?? "";
                                int comma = u.IndexOf(',');
                                if (u.StartsWith("data:") && comma > 0)
                                {
                                    key = ImageBytes(Convert.FromBase64String(u[(comma + 1)..]), name, opaque);
                                    if (key == null) ImagesMissing++;
                                }
                                else key = ImageFile(dir, u, opaque);
                            }
                            else if (im.TryGetProperty("bufferView", out JsonElement ib))
                            {
                                JsonElement bv = views[ib.GetInt32()];
                                byte[] buf = buffers[bv.GetProperty("buffer").GetInt32()];
                                int off = Int(bv, "byteOffset"), len = bv.GetProperty("byteLength").GetInt32();
                                if (off >= 0 && len > 0 && off + len <= buf.Length) key = ImageBytes(buf.AsSpan(off, len).ToArray(), name, opaque);
                                if (key == null) ImagesMissing++;
                            }
                            int set = Int(bt, "texCoord");
                            Matrix3 uvm = Matrix3.Identity;
                            if (bt.TryGetProperty("extensions", out JsonElement te) && te.TryGetProperty("KHR_texture_transform", out JsonElement tt))
                            {
                                float[] o = Floats(tt, "offset") ?? new[] { 0f, 0 }, sc = Floats(tt, "scale") ?? new[] { 1f, 1 };
                                float rot = tt.TryGetProperty("rotation", out JsonElement rr) ? rr.GetSingle() : 0;
                                if (tt.TryGetProperty("texCoord", out JsonElement tc)) set = tc.GetInt32();
                                // the extension's T * R * S on column vectors (u, v, 1), as rows for OpenTK's row vectors:
                                // u' = sx cos u + sy sin v + ox, v' = -sx sin u + sy cos v + oy
                                float cs = MathF.Cos(rot), sn = MathF.Sin(rot);
                                uvm = new Matrix3(sc[0] * cs, -sc[0] * sn, 0, sc[1] * sn, sc[1] * cs, 0, o[0], o[1], 1);
                            }
                            Vector3 tint = f is { Length: >= 3 } ? new Vector3(ToSrgb(f[0]), ToSrgb(f[1]), ToSrgb(f[2])) : Vector3.One;
                            r = (key, set, uvm, tint);
                        }
                    }
                    matImage[m] = r;
                    return r;
                }

                // an accessor's items, its integers normalised to 0..1 (vertex colours and texture coordinates may be stored so)
                float[] ReadNorm(int index, out int comps)
                {
                    (float[] d, int cp, _) = Read(index);
                    comps = cp;
                    int ct = accessors[index].GetProperty("componentType").GetInt32();
                    float div = ct switch { 5121 => 255, 5123 => 65535, 5120 => 127, 5122 => 32767, _ => 1 };
                    if (div != 1)
                        for (int i = 0; i < d.Length; i++) d[i] = Math.Max(d[i] / div, -1);
                    return d;
                }

                void Node(int index, Matrix4 parent, int depth)
                {
                    if (depth > 64) return;
                    JsonElement n = nodes[index];
                    Matrix4 local = Matrix4.Identity;
                    if (n.TryGetProperty("matrix", out JsonElement mx))
                    {
                        float[] v = mx.EnumerateArray().Select(e => e.GetSingle()).ToArray();
                        // column-major column-vector = row-major row-vector (OpenTK's)
                        local = new Matrix4(v[0], v[1], v[2], v[3], v[4], v[5], v[6], v[7], v[8], v[9], v[10], v[11], v[12], v[13], v[14], v[15]);
                    }
                    else
                    {
                        float[] s = Floats(n, "scale") ?? new[] { 1f, 1, 1 }, r = Floats(n, "rotation") ?? new[] { 0f, 0, 0, 1 }, t = Floats(n, "translation") ?? new[] { 0f, 0, 0 };
                        local = Matrix4.CreateScale(s[0], s[1], s[2]) * Matrix4.CreateFromQuaternion(new Quaternion(r[0], r[1], r[2], r[3]))
                            * Matrix4.CreateTranslation(t[0], t[1], t[2]);
                    }
                    Matrix4 world = local * parent;
                    string nodeName = n.TryGetProperty("name", out JsonElement nameEl) ? nameEl.GetString() ?? "" : "";
                    if (n.TryGetProperty("extensions", out JsonElement nx) && nx.TryGetProperty("KHR_lights_punctual", out JsonElement nl)
                        && nl.TryGetProperty("light", out JsonElement li) && li.GetInt32() is int lampAt && lampAt >= 0 && lampAt < lamps.Length)
                    {
                        // a glTF light shines down its node's -Z
                        JsonElement lamp = lamps[lampAt];
                        int type = lamp.TryGetProperty("type", out JsonElement lt) ? lt.GetString() switch
                        {
                            "spot" => MapLighting.SpotType, "directional" => MapLighting.SunType, _ => MapLighting.PointType,
                        } : MapLighting.PointType;
                        float[] col = Floats(lamp, "color") ?? new[] { 1f, 1, 1 };
                        float range = lamp.TryGetProperty("range", out JsonElement lr) ? lr.GetSingle() : 0;
                        float cone = lamp.TryGetProperty("spot", out JsonElement sp) && sp.TryGetProperty("outerConeAngle", out JsonElement oc)
                            ? MathHelper.RadiansToDegrees(oc.GetSingle()) : type == MapLighting.SpotType ? 45 : 0;
                        AddLamp(nodeName, world, -Vector3.UnitZ, type, new Vector3(col[0], col[1], col[2]), range, cone);
                    }
                    else if (!n.TryGetProperty("mesh", out _) && !n.TryGetProperty("camera", out _) && nodeName.Length > 0)
                    {
                        AddEmpty(nodeName, world, Vector3.UnitZ);   // an Empty: Blender's -Y (its front) is glTF's +Z
                    }
                    if (n.TryGetProperty("mesh", out JsonElement mi))
                    {
                        JsonElement mesh = meshes[mi.GetInt32()];
                        string obj = n.TryGetProperty("name", out JsonElement nn) ? nn.GetString() ?? "" : "";
                        if (obj == "") obj = mesh.TryGetProperty("name", out JsonElement mn) ? mn.GetString() ?? $"mesh {mi.GetInt32()}" : $"mesh {mi.GetInt32()}";
                        bool flip = world.Determinant < 0;
                        foreach (JsonElement prim in Arr(mesh, "primitives"))
                        {
                            if (prim.TryGetProperty("mode", out JsonElement mode) && mode.GetInt32() != 4) continue;   // triangles only
                            if (!prim.GetProperty("attributes").TryGetProperty("POSITION", out JsonElement pa)) continue;
                            (float[] p, _, int count) = Read(pa.GetInt32());
                            int[] idx = prim.TryGetProperty("indices", out JsonElement ii) ? Read(ii.GetInt32()).Data.Select(f => (int)f).ToArray()
                                : Enumerable.Range(0, count).ToArray();
                            int matAt = prim.TryGetProperty("material", out JsonElement ma) ? ma.GetInt32() : -1;
                            string mat = matAt >= 0 && matAt < mats.Length && mats[matAt].TryGetProperty("name", out JsonElement nm)
                                ? nm.GetString() ?? "" : "";
                            var list = new List<Vector3>(idx.Length);
                            // 9.3 T2: the picture's texture coordinates and the vertex colours (linear in glTF: to sRGB),
                            // times the base colour factor when there is a picture
                            JsonElement attrs = prim.GetProperty("attributes");
                            var pic = MatImage(matAt);
                            float[]? tuv = null, tcol = null;
                            int ucomps = 2, ccomps = 3;
                            if (pic.Image != null && attrs.TryGetProperty($"TEXCOORD_{pic.Set}", out JsonElement ta)) tuv = ReadNorm(ta.GetInt32(), out ucomps);
                            if (attrs.TryGetProperty("COLOR_0", out JsonElement ca)) tcol = ReadNorm(ca.GetInt32(), out ccomps);
                            Extra? ex = pic.Image != null || tcol != null ? Ex(list) : null;
                            if (ex != null)
                            {
                                ex.Image = tuv != null ? pic.Image : null;
                                if (tcol != null || (tuv != null && pic.Tint != Vector3.One)) ex.Col = new List<Vector3>(idx.Length);
                            }
                            for (int i = 0; i + 2 < idx.Length; i += 3)
                            {
                                for (int k = 0; k < 3; k++)
                                {
                                    int v = idx[i + (flip ? 2 - k : k)];
                                    list.Add(Vector3.TransformPosition(new Vector3(p[v * 3], p[v * 3 + 1], p[v * 3 + 2]), world));
                                    if (ex == null) continue;
                                    if (tuv != null)
                                    {
                                        // glTF's v runs down the picture already, as the maker's does
                                        Vector3 t = v * ucomps + 1 < tuv.Length ? new Vector3(tuv[v * ucomps], tuv[v * ucomps + 1], 1) * pic.Uv : Vector3.Zero;
                                        ex.Uv.Add(t.Xy);
                                    }
                                    if (ex.Col != null)
                                    {
                                        Vector3 c = tcol != null && v * ccomps + 2 < tcol.Length
                                            ? new Vector3(ToSrgb(tcol[v * ccomps]), ToSrgb(tcol[v * ccomps + 1]), ToSrgb(tcol[v * ccomps + 2])) : Vector3.One;
                                        ex.Col.Add(tuv != null ? c * pic.Tint : c);
                                    }
                                }
                            }
                            raw.Add((obj, mat, list));
                        }
                    }
                    if (n.TryGetProperty("children", out JsonElement ch))
                        foreach (JsonElement c in ch.EnumerateArray()) Node(c.GetInt32(), world, depth + 1);
                }

                int scene = root.TryGetProperty("scene", out JsonElement sc) ? sc.GetInt32() : 0;
                JsonElement[] scenes = Arr(root, "scenes").ToArray();
                IEnumerable<int> roots = scenes.Length > scene ? Arr(scenes[scene], "nodes").Select(e => e.GetInt32())
                    : Enumerable.Range(0, nodes.Length).Except(nodes.SelectMany(n => Arr(n, "children").Select(e => e.GetInt32())));
                foreach (int r in roots) Node(r, Matrix4.Identity, 0);
            }
        }

        static IEnumerable<JsonElement> Arr(JsonElement e, string name) =>
            e.TryGetProperty(name, out JsonElement a) && a.ValueKind == JsonValueKind.Array ? a.EnumerateArray() : Enumerable.Empty<JsonElement>();

        static int Int(JsonElement e, string name) => e.TryGetProperty(name, out JsonElement v) ? v.GetInt32() : 0;

        static float[]? Floats(JsonElement e, string name) =>
            e.TryGetProperty(name, out JsonElement v) ? v.EnumerateArray().Select(x => x.GetSingle()).ToArray() : null;

        // Collada: the visual scene's geometry instances through their node transforms; triangles, polylists and polygons;
        // Z-up files (Blender's) turned Y up, the file's unit scaled to metres
        static void Dae(string path, List<(string, string, List<Vector3>)> raw)
        {
            XDocument doc = XDocument.Load(path);
            XNamespace c = doc.Root!.Name.Namespace;
            XElement? asset = doc.Root.Element(c + "asset");
            bool zUp = (asset?.Element(c + "up_axis")?.Value.Trim() ?? "Y_UP") == "Z_UP";
            float unit = float.TryParse((string?)asset?.Element(c + "unit")?.Attribute("meter"), NumberStyles.Float, CultureInfo.InvariantCulture, out float u) ? u : 1;
            Matrix4 fix = Matrix4.CreateScale(unit) * (zUp ? new Matrix4(1, 0, 0, 0, 0, 0, -1, 0, 0, 1, 0, 0, 0, 0, 0, 1) : Matrix4.Identity);
            // survey batch 3: the file's credit (contributor author / copyright) and its lamps (library_lights)
            XElement? contributor = asset?.Element(c + "contributor");
            string daeAuthor = contributor?.Element(c + "author")?.Value.Trim() ?? "", daeCopy = contributor?.Element(c + "copyright")?.Value.Trim() ?? "";
            Credit = daeCopy.Length > 0 ? daeCopy : daeAuthor.Length > 0 ? $"by {daeAuthor}" : "";
            var daeLights = doc.Descendants(c + "light").Where(l => l.Attribute("id") != null).ToDictionary(l => (string)l.Attribute("id")!);
            Vector3 forward = zUp ? -Vector3.UnitY : Vector3.UnitZ;   // Blender's front (-Y) before the Y-up turn
            var geoms = doc.Descendants(c + "geometry").Where(g => g.Attribute("id") != null).ToDictionary(g => (string)g.Attribute("id")!);
            var matNames = doc.Descendants(c + "material").Where(m => m.Attribute("id") != null)
                .ToDictionary(m => (string)m.Attribute("id")!, m => (string?)m.Attribute("name") ?? (string)m.Attribute("id")!);
            static float[] Nums(string s) => s.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Select(F).ToArray();

            // 9.3 T2: a material's diffuse picture: material -> instance_effect -> the effect's diffuse <texture> -> its
            // sampler2D newparam -> surface newparam (or, Collada 1.5 and some exporters, the image straight) -> the
            // image's init_from, a file beside the .dae. The picture's own alpha decides (Collada rarely says)
            string daeDir = Path.GetDirectoryName(path) ?? ".";
            var daeImages = doc.Descendants(c + "image").Where(i => i.Attribute("id") != null)
                .GroupBy(i => (string)i.Attribute("id")!).ToDictionary(gr => gr.Key, gr => gr.First());
            var daeEffects = doc.Descendants(c + "effect").Where(e => e.Attribute("id") != null)
                .GroupBy(e => (string)e.Attribute("id")!).ToDictionary(gr => gr.Key, gr => gr.First());
            var daeMats = doc.Descendants(c + "material").Where(m => m.Attribute("id") != null)
                .GroupBy(m => (string)m.Attribute("id")!).ToDictionary(gr => gr.Key, gr => gr.First());
            var matPics = new Dictionary<string, (string? Image, string? Set)>();
            (string? Image, string? Set) MatPic(string matId)
            {
                if (matPics.TryGetValue(matId, out var known)) return known;
                (string? Image, string? Set) r = (null, null);
                string? effId = ((string?)(daeMats.TryGetValue(matId, out XElement? me) ? me : null)?.Element(c + "instance_effect")?.Attribute("url"))?.TrimStart('#');
                if (effId != null && daeEffects.TryGetValue(effId, out XElement? eff))
                {
                    XElement? tex = eff.Descendants(c + "diffuse").Elements(c + "texture").FirstOrDefault();
                    if (tex != null)
                    {
                        string id = (string?)tex.Attribute("texture") ?? "";
                        XElement? Param(string sid) => eff.Descendants(c + "newparam").FirstOrDefault(n => (string?)n.Attribute("sid") == sid);
                        string? imageId = null;
                        for (int hop = 0; hop < 4 && imageId == null; hop++)
                        {
                            if (daeImages.ContainsKey(id)) { imageId = id; break; }
                            XElement? np = Param(id);
                            if (np == null) break;
                            XElement? sampler = np.Element(c + "sampler2D");
                            XElement? surface = np.Element(c + "surface");
                            if (sampler != null)
                            {
                                string? inst = ((string?)sampler.Element(c + "instance_image")?.Attribute("url"))?.TrimStart('#');
                                id = inst ?? sampler.Element(c + "source")?.Value.Trim() ?? "";
                            }
                            else if (surface != null) id = surface.Element(c + "init_from")?.Value.Trim() ?? "";
                            else break;
                        }
                        if (imageId != null)
                        {
                            XElement img = daeImages[imageId];
                            XElement? from = img.Element(c + "init_from");
                            string file = (from?.Element(c + "ref")?.Value ?? from?.Value ?? "").Trim();
                            string name = (string?)img.Attribute("name") ?? imageId;
                            if (file.Length > 0) r = (ImageFile(daeDir, file, opaque: false), (string?)tex.Attribute("texcoord"));
                            else
                            {
                                ImagesMissing++;
                                Note($"picture {name} has no file");
                            }
                        }
                    }
                }
                matPics[matId] = r;
                return r;
            }

            void Geometry(XElement g, Matrix4 world, string obj, Dictionary<string, string> bind, Dictionary<string, Dictionary<string, string>> sets)
            {
                XElement? mesh = g.Element(c + "mesh");
                if (mesh == null) return;
                var sources = mesh.Elements(c + "source").Where(s => s.Attribute("id") != null && s.Element(c + "float_array") != null)
                    .ToDictionary(s => (string)s.Attribute("id")!, s => Nums(s.Element(c + "float_array")!.Value));
                var strides = mesh.Elements(c + "source").Where(s => s.Attribute("id") != null)
                    .ToDictionary(s => (string)s.Attribute("id")!, s => (int?)s.Element(c + "technique_common")?.Element(c + "accessor")?.Attribute("stride") ?? 0);
                // inputs at the <vertices> level go by the position's index
                var vertInputs = mesh.Element(c + "vertices")?.Elements(c + "input").ToList() ?? new List<XElement>();
                string? posId = mesh.Element(c + "vertices")?.Elements(c + "input").FirstOrDefault(i => (string?)i.Attribute("semantic") == "POSITION")
                    ?.Attribute("source")?.Value.TrimStart('#');
                if (posId == null || !sources.TryGetValue(posId, out float[]? pos)) return;
                bool flip = world.Determinant < 0;
                foreach (XElement part in mesh.Elements().Where(e => e.Name == c + "triangles" || e.Name == c + "polylist" || e.Name == c + "polygons"))
                {
                    var inputs = part.Elements(c + "input").ToList();
                    if (inputs.Count == 0) continue;
                    int stride = inputs.Max(i => (int?)i.Attribute("offset") ?? 0) + 1;
                    int vOff = (int?)inputs.FirstOrDefault(i => (string?)i.Attribute("semantic") == "VERTEX")?.Attribute("offset") ?? 0;
                    string sym = (string?)part.Attribute("material") ?? "";
                    string matId = bind.TryGetValue(sym, out string? target) ? target : sym;
                    string mat = matNames.TryGetValue(matId, out string? mn) ? mn : matNames.TryGetValue(sym, out string? mn2) ? mn2 : sym;
                    var list = new List<Vector3>();
                    // 9.3 T2: the picture's texture coordinates (the set the material binds, else the first) and COLOR
                    // (MphRead's own export writes material="#id": the picture is found through the bare id; the material
                    // name above stays what it was, so pieces key as before)
                    string picSym = bind.ContainsKey(sym) ? sym : sym.TrimStart('#');
                    var pic = MatPic(bind.TryGetValue(picSym, out string? picTarget) ? picTarget : picSym);
                    (float[] Data, int Stride, int Off, bool Vert)? Src(string semantic, string? set)
                    {
                        var all = inputs.Where(i => (string?)i.Attribute("semantic") == semantic).Select(i => (i, vert: false))
                            .Concat(vertInputs.Where(i => (string?)i.Attribute("semantic") == semantic).Select(i => (i, vert: true))).ToList();
                        if (all.Count == 0) return null;
                        var pick = set != null ? all.FirstOrDefault(a => (string?)a.i.Attribute("set") == set) : default;
                        if (pick.i == null) pick = all[0];
                        string id = ((string?)pick.i.Attribute("source") ?? "").TrimStart('#');
                        if (!sources.TryGetValue(id, out float[]? data)) return null;
                        int st = strides.TryGetValue(id, out int sd) && sd > 0 ? sd : semantic == "TEXCOORD" ? 2 : 3;
                        return (data, st, (int?)pick.i.Attribute("offset") ?? 0, pick.vert);
                    }
                    string? bindSet = pic.Set != null && sets.TryGetValue(picSym, out var bs) && bs.TryGetValue(pic.Set, out string? set0) ? set0 : null;
                    var uvSrc = pic.Image != null ? Src("TEXCOORD", bindSet) : null;
                    var colSrc = Src("COLOR", null);
                    Extra? ex = uvSrc != null || colSrc != null ? Ex(list) : null;
                    if (ex != null)
                    {
                        if (uvSrc != null) ex.Image = pic.Image;
                        if (colSrc != null) ex.Col = new List<Vector3>();
                    }
                    void Extras_(int[] p, int corner)
                    {
                        if (ex == null) return;
                        int k = p[corner * stride + vOff];
                        if (uvSrc is (float[] ud, int us, int uo, bool uvert))
                        {
                            int at = (uvert ? k : p[corner * stride + uo]) * us;
                            ex.Uv.Add(at >= 0 && at + 1 < ud.Length ? new Vector2(ud[at], 1 - ud[at + 1]) : Vector2.Zero);   // Collada's v runs up
                        }
                        if (colSrc is (float[] cd, int cs, int co, bool cvert))
                        {
                            int at = (cvert ? k : p[corner * stride + co]) * cs;
                            ex.Col!.Add(at >= 0 && at + 2 < cd.Length ? new Vector3(cd[at], cd[at + 1], cd[at + 2]) : Vector3.One);
                        }
                    }
                    Vector3 V(int[] p, int corner)
                    {
                        int k = p[corner * stride + vOff];
                        return Vector3.TransformPosition(new Vector3(pos[k * 3], pos[k * 3 + 1], pos[k * 3 + 2]), world);
                    }
                    void Fan(int[] p, int first, int n)
                    {
                        for (int i = 1; i + 1 < n; i++)
                        {
                            int ia = first, ib = first + i, id = first + i + 1;
                            if (flip) (ib, id) = (id, ib);
                            list.Add(V(p, ia)); list.Add(V(p, ib)); list.Add(V(p, id));
                            Extras_(p, ia); Extras_(p, ib); Extras_(p, id);
                        }
                    }
                    IEnumerable<int[]> ps = part.Elements(c + "p").Select(e => e.Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                        .Select(t => int.Parse(t, CultureInfo.InvariantCulture)).ToArray());
                    if (part.Name == c + "triangles")
                    {
                        foreach (int[] p in ps) for (int t = 0; (t + 3) * stride <= p.Length; t += 3) Fan(p, t, 3);
                    }
                    else if (part.Name == c + "polylist")
                    {
                        int[] counts = part.Element(c + "vcount")?.Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
                            .Select(t => int.Parse(t, CultureInfo.InvariantCulture)).ToArray() ?? Array.Empty<int>();
                        int[] p = ps.FirstOrDefault() ?? Array.Empty<int>();
                        int at = 0;
                        foreach (int n in counts)
                        {
                            if ((at + n) * stride > p.Length) break;
                            Fan(p, at, n);
                            at += n;
                        }
                    }
                    else
                    {
                        foreach (int[] p in ps) Fan(p, 0, p.Length / stride);
                    }
                    raw.Add((obj, mat, list));
                }
            }

            void Node(XElement n, Matrix4 parent, int depth)
            {
                if (depth > 64) return;
                Matrix4 local = Matrix4.Identity;
                foreach (XElement t in n.Elements())
                {
                    Matrix4 m;
                    if (t.Name == c + "matrix")
                    {
                        float[] v = Nums(t.Value);
                        if (v.Length < 16) continue;
                        // Collada writes it row by row for column vectors: transposed for OpenTK's row vectors
                        m = Matrix4.Transpose(new Matrix4(v[0], v[1], v[2], v[3], v[4], v[5], v[6], v[7], v[8], v[9], v[10], v[11], v[12], v[13], v[14], v[15]));
                    }
                    else if (t.Name == c + "translate") { float[] v = Nums(t.Value); m = Matrix4.CreateTranslation(v[0], v[1], v[2]); }
                    else if (t.Name == c + "scale") { float[] v = Nums(t.Value); m = Matrix4.CreateScale(v[0], v[1], v[2]); }
                    else if (t.Name == c + "rotate")
                    {
                        float[] v = Nums(t.Value);
                        m = Matrix4.CreateFromAxisAngle(new Vector3(v[0], v[1], v[2]), MathHelper.DegreesToRadians(v[3]));
                    }
                    else continue;
                    local = m * local;   // listed outermost first: the later ones apply to the point first
                }
                Matrix4 world = local * parent;
                string obj = (string?)n.Attribute("name") ?? (string?)n.Attribute("id") ?? "object";
                foreach (XElement il in n.Elements(c + "instance_light"))
                {
                    if (!daeLights.TryGetValue(((string?)il.Attribute("url") ?? "").TrimStart('#'), out XElement? light)) continue;
                    XElement? tc = light.Element(c + "technique_common")?.Elements().FirstOrDefault();
                    if (tc == null || tc.Name.LocalName == "ambient") continue;
                    float[] col = Nums(tc.Element(c + "color")?.Value ?? "1 1 1");
                    int type = tc.Name.LocalName switch { "spot" => MapLighting.SpotType, "directional" => MapLighting.SunType, _ => MapLighting.PointType };
                    float cone = float.TryParse(tc.Element(c + "falloff_angle")?.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out float fa) ? fa / 2 : 0;
                    AddLamp(obj, world, -Vector3.UnitZ, type, col.Length >= 3 ? new Vector3(col[0], col[1], col[2]) : Vector3.One, 0, cone);   // Collada lights shine down -Z
                }
                if (!n.Elements().Any(e => e.Name.LocalName is "instance_geometry" or "instance_light" or "instance_camera" or "instance_controller"))
                    AddEmpty(obj, world, forward);
                foreach (XElement ig in n.Elements(c + "instance_geometry"))
                {
                    string url = ((string?)ig.Attribute("url") ?? "").TrimStart('#');
                    if (!geoms.TryGetValue(url, out XElement? g)) continue;
                    var ims = ig.Descendants(c + "instance_material").Where(im => im.Attribute("symbol") != null)
                        .GroupBy(im => (string)im.Attribute("symbol")!).Select(gr => gr.First()).ToList();
                    var bind = ims.ToDictionary(im => (string)im.Attribute("symbol")!, im => ((string?)im.Attribute("target") ?? "").TrimStart('#'));
                    // bind_vertex_input: the texcoord name a material's texture uses -> the TEXCOORD set
                    var sets = ims.ToDictionary(im => (string)im.Attribute("symbol")!, im => im.Elements(c + "bind_vertex_input")
                        .Where(b => b.Attribute("semantic") != null).GroupBy(b => (string)b.Attribute("semantic")!)
                        .ToDictionary(gr => gr.Key, gr => (string?)gr.First().Attribute("input_set") ?? "0"));
                    Geometry(g, world, obj, bind, sets);
                }
                foreach (XElement child in n.Elements(c + "node")) Node(child, world, depth + 1);
            }

            XElement? scene = doc.Descendants(c + "visual_scene").FirstOrDefault();
            if (scene != null)
            {
                foreach (XElement n in scene.Elements(c + "node")) Node(n, fix, 0);
            }
            else
            {
                foreach (XElement g in geoms.Values) Geometry(g, fix, (string?)g.Attribute("name") ?? "object", new(), new());
            }
        }

        // ---- the material's name -> texture and surface ----

        public const int FlagInvisible = 1, FlagNoClip = 2, FlagWater = 4;

        static readonly (string Word, int Tex, Terrain? Terrain)[] Words =
        {
            ("lava", 8, Terrain.Lava), ("ice", 10, Terrain.Ice), ("snow", 11, Terrain.Snow), ("sand", 44, Terrain.Sand),
            ("rock", 4, Terrain.Rock), ("stone", 4, Terrain.Rock), ("metal", 35, Terrain.Metal), ("acid", 0, Terrain.Acid),
            ("water", 0, null), ("glass", 61, null),
        };

        // "tex12" picks library texture 12; a library texture's name ("Wall panel", "wall_panel") picks it; else the first
        // word above that names one (lava, ice ..., also with a number after it: metal1), else 0 = automatic by the face's slope. The surface: the words
        // lava ice snow sand rock metal acid set the type, nobeams lets shots through; invisible = solid but not drawn,
        // noclip = drawn but not solid, water = drawn, not solid and swimmable (its box). Anything else: plain solid.
        public static (int Tex, byte Surf, int Flags) Material(string name, TextureLibrary? textures)
        {
            string low = name.ToLowerInvariant();
            // Blender adds .001 to duplicate material names
            int dot = low.LastIndexOf('.');
            if (dot > 0 && low[(dot + 1)..].All(char.IsDigit)) low = low[..dot];
            string[] words = new string(low.Select(ch => char.IsLetterOrDigit(ch) ? ch : ' ').ToArray()).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            string joined = string.Concat(words);
            int tex = 0, flags = 0;
            Terrain? terrain = null;
            bool shots = false;
            foreach (string w in words)
            {
                if (w.Length > 3 && w.StartsWith("tex") && int.TryParse(w[3..], NumberStyles.None, CultureInfo.InvariantCulture, out int id)
                    && textures?.Get(id) != null) tex = id;
                switch (w)
                {
                case "invisible": flags |= FlagInvisible; break;
                case "noclip": flags |= FlagNoClip; break;
                case "water": flags |= FlagWater; break;
                case "nobeams": shots = true; break;
                }
            }
            if (tex == 0 && textures != null)
            {
                foreach (TextureLibrary.Entry e in textures.Entries)
                {
                    string en = string.Concat(e.Name.ToLowerInvariant().Where(char.IsLetterOrDigit));
                    if (en.Length > 0 && (joined == en || Prefix(words, en))) { tex = e.Id; break; }
                }
            }
            foreach (string w in words)
            {
                foreach ((string word, int t, Terrain? tr) in Words)
                {
                    // "metal1", "rock3" (Quake texture names) count too
                    if (w != word && !(w.StartsWith(word) && w[word.Length..].All(char.IsDigit))) continue;
                    if (tex == 0 && t != 0) tex = t;
                    terrain ??= tr;
                }
            }
            byte surf = (byte)(terrain is Terrain tt ? (int)tt + 1 : 0);
            if (shots) surf |= BlockWorld.SurfShootThrough;
            return (tex, surf, flags);
        }

        // the first few words joined make the library name ("wall_panel_nobeams" -> "wallpanel")
        static bool Prefix(string[] words, string name)
        {
            string s = "";
            foreach (string w in words)
            {
                s += w;
                if (s == name) return true;
                if (s.Length >= name.Length) return false;
            }
            return false;
        }

        public static string FlagsName(int flags) =>
            (flags & FlagWater) != 0 ? "water (swim, not solid)" : (flags & FlagInvisible) != 0 ? "invisible (solid, not drawn)"
            : (flags & FlagNoClip) != 0 ? "noclip (drawn, not solid)" : "solid";

        // ---- meshes.bin ----

        const uint Magic = 0x424D4853;   // "SHMB"

        // version 1: name, material, corners per piece. Version 2 (9.3 T2, written only when a piece has texture coordinates,
        // vertex colours or a picture, so other maps stay byte for byte as they were): after each piece's corners a flags
        // byte (1 uv, 2 colours, 4 picture), its uv floats, its colours (a byte a channel), its picture key; then the pictures
        // (key, name, width, height, RGBA) of the pieces' own pictures. pixels false (the master a public copy carries for
        // remixing) leaves the pictures out: pixels travel only in the texture pack
        public static void Write(Stream s, IEnumerable<Piece> pieces, bool pixels = true)
        {
            using var w = new BinaryWriter(s, Encoding.UTF8, leaveOpen: true);
            List<Piece> list = pieces.ToList();
            bool v2 = list.Any(p => p.Uv != null || p.Col != null || p.Image != null);
            w.Write(Magic);
            w.Write(v2 ? 2 : 1);
            w.Write(list.Count);
            foreach (Piece p in list)
            {
                w.Write(p.Name);
                w.Write(p.Material);
                w.Write(p.Pos.Length);
                foreach (float f in p.Pos) w.Write(f);
                if (!v2) continue;
                bool uv = p.Uv != null && p.Uv.Length == p.Pos.Length / 3 * 2, col = p.Col != null && p.Col.Length == p.Pos.Length;
                w.Write((byte)((uv ? 1 : 0) | (col ? 2 : 0) | (p.Image != null ? 4 : 0)));
                if (uv) foreach (float f in p.Uv!) w.Write(f);
                if (col) foreach (float f in p.Col!) w.Write((byte)Math.Clamp((int)MathF.Round(f * 255), 0, 255));
                if (p.Image != null) w.Write(p.Image);
            }
            if (!v2) return;
            var images = pixels ? list.Select(p => p.Image).OfType<string>().Distinct().Select(MapTexturePack.Get).OfType<MapTexturePack.Source>()
                .Where(i => i.Key.StartsWith("img", StringComparison.Ordinal)).ToList() : new List<MapTexturePack.Source>();
            w.Write(images.Count);
            foreach (MapTexturePack.Source i in images)
            {
                w.Write(i.Key);
                w.Write(i.Name);
                w.Write(i.Width);
                w.Write(i.Height);
                w.Write(i.Rgba, 0, i.Width * i.Height * 4);
            }
        }

        // the pieces read (and registered); throws InvalidDataException for a bad entry
        public static List<Piece> Read(Stream s)
        {
            using var r = new BinaryReader(s, Encoding.UTF8, leaveOpen: true);
            if (r.ReadUInt32() != Magic) throw new InvalidDataException("meshes.bin: not a mesh list");
            int version = r.ReadInt32(), count = r.ReadInt32();
            if (version is not (1 or 2) || count < 0 || count > PieceMax * 4) throw new InvalidDataException("meshes.bin: unknown version");
            var list = new List<Piece>(count);
            for (int i = 0; i < count; i++)
            {
                string name = r.ReadString(), mat = r.ReadString();
                int n = r.ReadInt32();
                if (n < 0 || n % 9 != 0 || n > TriangleMax * 9 * 2) throw new InvalidDataException("meshes.bin: bad piece");
                var pos = new float[n];
                for (int k = 0; k < n; k++) pos[k] = r.ReadSingle();
                float[]? uv = null, col = null;
                string? image = null;
                if (version == 2)
                {
                    byte flags = r.ReadByte();
                    if ((flags & 1) != 0)
                    {
                        uv = new float[n / 3 * 2];
                        for (int k = 0; k < uv.Length; k++) uv[k] = r.ReadSingle();
                    }
                    if ((flags & 2) != 0)
                    {
                        col = new float[n];
                        for (int k = 0; k < n; k++) col[k] = r.ReadByte() / 255f;
                    }
                    if ((flags & 4) != 0) image = r.ReadString();
                }
                Piece p = Make(name, mat, pos, uv, col, image);
                Register(p);
                list.Add(p);
            }
            if (version == 2)
            {
                int images = r.ReadInt32();
                if (images < 0 || images > MapTexturePack.MaxTextures * 4) throw new InvalidDataException("meshes.bin: bad picture list");
                for (int i = 0; i < images; i++)
                {
                    string key = r.ReadString(), name = r.ReadString();
                    int w = r.ReadInt32(), h = r.ReadInt32();
                    if (w <= 0 || h <= 0 || w > MapTexturePack.MaxSide || h > MapTexturePack.MaxSide) throw new InvalidDataException("meshes.bin: bad picture");
                    byte[] rgba = r.ReadBytes(w * h * 4);
                    if (rgba.Length != w * h * 4) throw new InvalidDataException("meshes.bin: a picture is cut short");
                    MapTexturePack.Register(new MapTexturePack.Source { Key = key, Name = name, Width = w, Height = h, Rgba = rgba });
                }
            }
            return list;
        }
    }
}
