using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using OpenTK.Mathematics;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using SixLabors.ImageSharp.Processing;

namespace MphRecomp.Holiday
{
    // HOLIDAY MODE's presents: Limoki's five present models (owner 2026-12-18: "i just downloaded 5 presents for the
    // holiday mode made by limoki can you wire them in and replace the current coded ones"), shipped in this library as
    // .glb files (Holiday/Presents/Present_1..5.glb) and drawn in the crates' places by the App's ArenaHdDraw.DrawPresents.
    // Read once on a worker when holiday mode turns on (Preload from HolidaySnow.Apply), so a match never waits for them;
    // until they are read (or if one fails) the old drawn present stands in.
    public static class HolidayPresentModels
    {
        public const int Count = 5;
        // each present was made for one crate, to the crate sizes gave (the owner's list, 2026-12-18), so a crate
        // gets its own present as made, never refitted ("there should be nothing you need to change"):
        public const int PrimeCrate = 0;      // Present_1: Prime 1's regular crate (Main Quarry, Monitor Station)
        public const int EchoesCrate = 1;     // Present_2: Echoes' weapon crate
        public const int TallCrate = 2;       // Present_3: Main Quarry's tall crates with blue lights
        public const int ExplodingCrate = 3;  // Present_4: Main Quarry's exploding crate (the "!" one)
        public const int PlantCrate = 4;      // Present_5: Mining Plaza's sand plants
        // the files' unit: each box is a 2-unit cube scaled by its crate's size, so half of it is the crate's size in the game
        public const float Scale = 0.5f;
        const int TextureMax = 512;   // the 1200 px wrappings shrunk: a present is a small thing on screen

        public sealed class Part
        {
            public float[] Verts = Array.Empty<float>();   // x y z, nx ny nz, u v per triangle corner (model space, Y up)
            public Vector3 Color = Vector3.One;           // the material's base colour (sRGB), times the picture
            public int TexW, TexH;
            public byte[]? Rgba;                           // the material's picture, rows top down (null: plain colour)
        }

        public sealed class Model
        {
            public string Name = "";
            public readonly List<Part> Parts = new();
            public Vector3 BoxLo, BoxHi;   // the wrapped box itself (the textured parts): what is fitted to the crate
            public Vector3 Lo, Hi;         // everything, bows and all
            public Vector3 Paper, Ribbon;  // the wrapping's mean colour and the bow's: the bits it bursts into
        }

        static Task<Model?[]>? _load;

        public static void Preload()
        {
            if (_load == null) _load = Task.Run(LoadAll);
        }

        // the models once read (null before, or when none could be read); asking starts the read
        public static Model?[]? Ready
        {
            get
            {
                Preload();
                return _load!.IsCompletedSuccessfully ? _load.Result : null;
            }
        }

        static Model?[] LoadAll()
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var models = new Model?[Count];
            int read = 0;
            for (int i = 0; i < Count; i++)
            {
                string name = $"holiday/Present_{i + 1}.glb";
                try
                {
                    using Stream? s = typeof(HolidayPresentModels).Assembly.GetManifestResourceStream(name);
                    if (s == null) { Console.WriteLine($"Holiday presents: {name} is not built in"); continue; }
                    using var ms = new MemoryStream();
                    s.CopyTo(ms);
                    models[i] = Read(ms.ToArray(), $"Present_{i + 1}");
                    read++;
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"Holiday presents: {name} not read ({ex.Message})");
                }
            }
            Console.WriteLine($"Holiday presents: {read} of {Count} of Limoki's models read in {sw.ElapsedMilliseconds} ms");
            return models;
        }

        // a .glb: every mesh node of the default scene through its transforms, one part per primitive
        public static Model Read(byte[] file, string name)
        {
            if (file.Length < 20 || BitConverter.ToUInt32(file, 0) != 0x46546C67) throw new InvalidDataException("not a .glb");
            JsonDocument? json = null;
            byte[] bin = Array.Empty<byte>();
            for (int at = 12; at + 8 <= file.Length;)
            {
                int len = BitConverter.ToInt32(file, at), type = BitConverter.ToInt32(file, at + 4);
                if (type == 0x4E4F534A) json = JsonDocument.Parse(new ReadOnlyMemory<byte>(file, at + 8, len));
                else if (type == 0x004E4942) bin = file.AsSpan(at + 8, len).ToArray();
                at += 8 + len;
            }
            if (json == null) throw new InvalidDataException("no JSON chunk");
            using (json)
            {
                JsonElement root = json.RootElement;
                JsonElement[] views = Arr(root, "bufferViews"), accessors = Arr(root, "accessors"), meshes = Arr(root, "meshes"),
                    nodes = Arr(root, "nodes"), mats = Arr(root, "materials"), textures = Arr(root, "textures"), images = Arr(root, "images");

                float[] Floats(int index, out int comps)
                {
                    JsonElement a = accessors[index];
                    int count = a.GetProperty("count").GetInt32(), ct = a.GetProperty("componentType").GetInt32();
                    comps = a.GetProperty("type").GetString() switch { "SCALAR" => 1, "VEC2" => 2, "VEC3" => 3, "VEC4" => 4, _ => 1 };
                    var data = new float[count * comps];
                    if (!a.TryGetProperty("bufferView", out JsonElement bvi)) return data;
                    JsonElement bv = views[bvi.GetInt32()];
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
                                5126 => BitConverter.ToSingle(bin, o),
                                5125 => BitConverter.ToUInt32(bin, o),
                                5123 => BitConverter.ToUInt16(bin, o),
                                5121 => bin[o],
                                5122 => BitConverter.ToInt16(bin, o),
                                _ => (sbyte)bin[o],
                            };
                        }
                    }
                    return data;
                }

                // a material's picture (embedded in the .glb) and base colour, read once each
                var pictures = new Dictionary<int, (byte[]? Rgba, int W, int H, Vector3 Color)>();
                (byte[]? Rgba, int W, int H, Vector3 Color) Material(int m)
                {
                    if (pictures.TryGetValue(m, out var known)) return known;
                    (byte[]? Rgba, int W, int H, Vector3 Color) r = (null, 0, 0, Vector3.One);
                    if (m >= 0 && m < mats.Length && mats[m].TryGetProperty("pbrMetallicRoughness", out JsonElement pbr))
                    {
                        if (pbr.TryGetProperty("baseColorFactor", out JsonElement f) && f.GetArrayLength() >= 3)
                            r.Color = new Vector3(ToSrgb(f[0].GetSingle()), ToSrgb(f[1].GetSingle()), ToSrgb(f[2].GetSingle()));
                        if (pbr.TryGetProperty("baseColorTexture", out JsonElement bt) && bt.TryGetProperty("index", out JsonElement ti)
                            && ti.GetInt32() is int tex && tex >= 0 && tex < textures.Length && textures[tex].TryGetProperty("source", out JsonElement si)
                            && si.GetInt32() is int img && img >= 0 && img < images.Length && images[img].TryGetProperty("bufferView", out JsonElement ib))
                        {
                            JsonElement bv = views[ib.GetInt32()];
                            int off = Int(bv, "byteOffset"), len = bv.GetProperty("byteLength").GetInt32();
                            using Image<Rgba32> pic = Image.Load<Rgba32>(bin.AsSpan(off, len));
                            if (pic.Width > TextureMax || pic.Height > TextureMax)
                                pic.Mutate(x => x.Resize(Math.Min(pic.Width, TextureMax), Math.Min(pic.Height, TextureMax)));
                            var rgba = new byte[pic.Width * pic.Height * 4];
                            pic.CopyPixelDataTo(rgba);
                            r = (rgba, pic.Width, pic.Height, r.Color);
                        }
                    }
                    pictures[m] = r;
                    return r;
                }

                var model = new Model { Name = name };
                Vector3 lo = new(float.MaxValue), hi = new(float.MinValue), blo = lo, bhi = hi;
                void Node(int index, Matrix4 parent, int depth)
                {
                    if (depth > 32) return;
                    JsonElement n = nodes[index];
                    string nodeName = n.TryGetProperty("name", out JsonElement nn) ? nn.GetString() ?? "" : "";
                    float[] s = Vec(n, "scale") ?? new[] { 1f, 1, 1 }, r = Vec(n, "rotation") ?? new[] { 0f, 0, 0, 1 }, t = Vec(n, "translation") ?? new[] { 0f, 0, 0 };
                    Matrix4 world = Matrix4.CreateScale(s[0], s[1], s[2]) * Matrix4.CreateFromQuaternion(new Quaternion(r[0], r[1], r[2], r[3]))
                        * Matrix4.CreateTranslation(t[0], t[1], t[2]) * parent;
                    if (n.TryGetProperty("mesh", out JsonElement mi))
                    {
                        var nm = new Matrix3(world);
                        nm.Invert();
                        nm.Transpose();
                        bool flip = world.Determinant < 0;
                        foreach (JsonElement prim in Arr(meshes[mi.GetInt32()], "primitives"))
                        {
                            if (prim.TryGetProperty("mode", out JsonElement mode) && mode.GetInt32() != 4) continue;
                            JsonElement attrs = prim.GetProperty("attributes");
                            if (!attrs.TryGetProperty("POSITION", out JsonElement pa)) continue;
                            float[] p = Floats(pa.GetInt32(), out _);
                            float[]? nrm = attrs.TryGetProperty("NORMAL", out JsonElement na) ? Floats(na.GetInt32(), out _) : null;
                            float[]? uv = attrs.TryGetProperty("TEXCOORD_0", out JsonElement ua) ? Floats(ua.GetInt32(), out _) : null;
                            int corners = p.Length / 3;
                            float[] idx = prim.TryGetProperty("indices", out JsonElement ii) ? Floats(ii.GetInt32(), out _) : Range(corners);
                            var mat = Material(prim.TryGetProperty("material", out JsonElement ma) ? ma.GetInt32() : -1);
                            var v = new float[idx.Length / 3 * 3 * 8];
                            int o = 0;
                            for (int i = 0; i + 2 < idx.Length; i += 3)
                            {
                                Vector3 a = default, b = default, c = default;
                                for (int k = 0; k < 3; k++)
                                {
                                    int x = (int)idx[i + (flip ? 2 - k : k)];
                                    Vector3 pos = Vector3.TransformPosition(new Vector3(p[x * 3], p[x * 3 + 1], p[x * 3 + 2]), world);
                                    if (k == 0) a = pos; else if (k == 1) b = pos; else c = pos;
                                    lo = Vector3.ComponentMin(lo, pos); hi = Vector3.ComponentMax(hi, pos);
                                    if (mat.Rgba != null) { blo = Vector3.ComponentMin(blo, pos); bhi = Vector3.ComponentMax(bhi, pos); }
                                    v[o + k * 8] = pos.X; v[o + k * 8 + 1] = pos.Y; v[o + k * 8 + 2] = pos.Z;
                                    if (nrm != null)
                                    {
                                        Vector3 wn = (new Vector3(nrm[x * 3], nrm[x * 3 + 1], nrm[x * 3 + 2]) * nm).Normalized();
                                        v[o + k * 8 + 3] = wn.X; v[o + k * 8 + 4] = wn.Y; v[o + k * 8 + 5] = wn.Z;
                                    }
                                    if (uv != null) { v[o + k * 8 + 6] = uv[x * 2]; v[o + k * 8 + 7] = uv[x * 2 + 1]; }
                                }
                                if (nrm == null)
                                {
                                    Vector3 fn = Vector3.Cross(b - a, c - a).Normalized();
                                    for (int k = 0; k < 3; k++) { v[o + k * 8 + 3] = fn.X; v[o + k * 8 + 4] = fn.Y; v[o + k * 8 + 5] = fn.Z; }
                                }
                                o += 24;
                            }
                            model.Parts.Add(new Part { Verts = v, Color = mat.Color, Rgba = mat.Rgba, TexW = mat.W, TexH = mat.H });
                        }
                    }
                    if (n.TryGetProperty("children", out JsonElement ch))
                        foreach (JsonElement c in ch.EnumerateArray()) Node(c.GetInt32(), world, depth + 1);
                }
                int scene = root.TryGetProperty("scene", out JsonElement sc) ? sc.GetInt32() : 0;
                JsonElement[] scenes = Arr(root, "scenes");
                if (scenes.Length > scene)
                    foreach (JsonElement r in Arr(scenes[scene], "nodes")) Node(r.GetInt32(), Matrix4.Identity, 0);
                else
                    for (int i = 0; i < nodes.Length; i++) Node(i, Matrix4.Identity, 0);
                if (model.Parts.Count == 0) throw new InvalidDataException("no triangles");
                if (blo.X > bhi.X) (blo, bhi) = (lo, hi);   // no picture: the whole thing is the box
                (model.Lo, model.Hi, model.BoxLo, model.BoxHi) = (lo, hi, blo, bhi);
                // the bits' colours: the wrapping's mean, and the first plain part's (the bow)
                Vector3 paper = Vector3.Zero, ribbon = Vector3.One;
                bool gotPaper = false, gotRibbon = false;
                foreach (Part pt in model.Parts)
                {
                    if (pt.Rgba != null && !gotPaper)
                    {
                        double rr = 0, gg = 0, bb = 0;
                        int px = pt.Rgba.Length / 4;
                        for (int i = 0; i < pt.Rgba.Length; i += 4) { rr += pt.Rgba[i]; gg += pt.Rgba[i + 1]; bb += pt.Rgba[i + 2]; }
                        paper = new Vector3((float)(rr / px / 255), (float)(gg / px / 255), (float)(bb / px / 255)) * pt.Color;
                        gotPaper = true;
                    }
                    else if (pt.Rgba == null && !gotRibbon) { ribbon = pt.Color; gotRibbon = true; }
                }
                model.Paper = gotPaper ? paper : ribbon;
                model.Ribbon = ribbon;
                return model;
            }
        }

        static float ToSrgb(float v) => v <= 0.0031308f ? v * 12.92f : 1.055f * MathF.Pow(v, 1 / 2.4f) - 0.055f;

        static JsonElement[] Arr(JsonElement e, string name)
        {
            if (!e.TryGetProperty(name, out JsonElement a) || a.ValueKind != JsonValueKind.Array) return Array.Empty<JsonElement>();
            var list = new List<JsonElement>();
            foreach (JsonElement x in a.EnumerateArray()) list.Add(x);
            return list.ToArray();
        }

        static int Int(JsonElement e, string name) => e.TryGetProperty(name, out JsonElement v) ? v.GetInt32() : 0;

        static float[]? Vec(JsonElement e, string name)
        {
            if (!e.TryGetProperty(name, out JsonElement a) || a.ValueKind != JsonValueKind.Array) return null;
            var f = new float[a.GetArrayLength()];
            int i = 0;
            foreach (JsonElement x in a.EnumerateArray()) f[i++] = x.GetSingle();
            return f;
        }

        static float[] Range(int n)
        {
            var r = new float[n];
            for (int i = 0; i < n; i++) r[i] = i;
            return r;
        }
    }
}
