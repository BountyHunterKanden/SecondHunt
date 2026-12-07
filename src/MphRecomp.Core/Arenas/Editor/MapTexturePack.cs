using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using MphRead;
using MphRead.Formats;

namespace MphRecomp.Arenas.Editor
{
    // MAP_EDITOR.md 9.3 Layer 1, step T1: an imported map's own textures, as a pack file beside its public copy.
    //   <sha256 hex>.shpack   "SHTP", version, then a deflated body: per texture its name, DS format (8-bit or 4-bit palette),
    //                         size, opaque flag, palette (15-bit colours) and one palette index per texel
    // The public copy names the pack by that hash (MapPublish.Info.Pack) and carries packfaces.bin (which faces use which pack
    // texture, with their own UVs); its faces.bin keeps the library texture each packed face falls back to, so a device
    // without the pack (or an older build) draws today's library look. The pack is baked on the maker's PC at PUBLISH from the
    // source images (resized to the cap, put into a palette); a receiving device only reads bytes at match start.
    // In a bake (MapCompiler.Bake with packs on) a packed face carries Tex = Base + its slot; a slot is one source image with
    // the library texture it falls back to.
    public static class MapTexturePack
    {
        // caps (measured T1 2026-11-27, see MAP_EDITOR.md 9.3 "T1 as built")
        public const int MaxTextures = 64;
        public const int MaxSide = 256;
        public const int MaxBytes = 8 * 1024 * 1024;
        public const int Base = 0x10000;            // packed faces' Tex in a bake: Base + slot (library ids are far below)
        public const string Extension = ".shpack";
        const uint Magic = 0x50544853;              // "SHTP"
        const int Version = 1;

        public static bool IsPacked(int tex) => tex >= Base;

        // ---- source images (the importer's, T2; the -mmsurvey pack test registers made-up ones) ----

        public sealed class Source
        {
            public string Key = "";
            public string Name = "";
            public int Width, Height;
            public byte[] Rgba = Array.Empty<byte>();
        }

        static readonly Dictionary<string, Source> Sources = new();

        public static void Register(Source s)
        {
            lock (Sources) Sources[s.Key] = s;
        }

        public static Source? Get(string? key)
        {
            if (key == null) return null;
            lock (Sources)
            {
                if (Sources.TryGetValue(key, out Source? s)) return s;
            }
            // 9.3 T2: a game texture the import guard kept as a reference: read from the player's own import
            if (!key.StartsWith(MeshImport.GamePrefix, StringComparison.Ordinal)) return null;
            Source? game = MeshImport.GameTextures.Resolve(key);
            if (game != null) Register(game);
            return game;
        }

        // one source image as a face group uses it, and the library texture its faces fall back to (0 = by slope)
        public readonly record struct Slot(string Image, int Fallback);

        // ---- baked textures ----

        public sealed class PackTexture
        {
            public string Name = "";
            public TextureFormat Format = TextureFormat.Palette8Bit;
            public int Width, Height;
            public bool Opaque = true;                  // false: palette index 0 is see-through
            public ushort[] Palette = Array.Empty<ushort>();
            public byte[] Indices = Array.Empty<byte>(); // one per texel, row by row

            // the material ArenaModelWriter copies into the room model
            public ArenaModelWriter.TexMaterial Material(int index)
            {
                var data = new TextureData[Indices.Length];
                for (int i = 0; i < Indices.Length; i++) data[i] = new TextureData(Indices[i], (byte)(Opaque || Indices[i] != 0 ? 255 : 0));
                return new ArenaModelWriter.TexMaterial
                {
                    Name = $"mmpack{index}", Texture = MakeTexture(Format, Width, Height, Opaque), Data = data,
                    Palette = Palette.Select(c => new PaletteData(c)).ToArray(),
                    RenderMode = Opaque ? RenderMode.Normal : RenderMode.Translucent,
                };
            }

            public int Bytes => Indices.Length + Palette.Length * 2;
        }

        // the format's texture header (Texture's constructor always says opaque)
        static Texture MakeTexture(TextureFormat format, int width, int height, bool opaque)
        {
            var b = new byte[40];
            b[0] = (byte)format;
            BitConverter.TryWriteBytes(b.AsSpan(2), (ushort)width);
            BitConverter.TryWriteBytes(b.AsSpan(4), (ushort)height);
            BitConverter.TryWriteBytes(b.AsSpan(28), opaque ? 1u : 0u);
            return MphRead.Read.ReadStruct<Texture>(b);
        }

        // a power of two from 8 up to cap, the nearest to n
        static int Side(int n, int cap)
        {
            int best = 8;
            for (int p = 16; p <= cap; p *= 2)
            {
                if (Math.Abs(p - n) <= Math.Abs(best - n)) best = p;
            }
            return best;
        }

        // a source image -> a DS palette texture: resized to powers of two up to maxSide a side (each texel averages its
        // footprint), its colours cut to 256 (16 when it has that few) in the DS's 15-bit colour, alpha under half = see-through
        public static PackTexture Convert(Source s, int maxSide = MaxSide)
        {
            byte[] px = Resized(s, maxSide, out int w, out int h);
            return Palettize(s.Name, px, w, h);
        }

        // 9.3 T2: the image at the size its pack texture will have (the importer keeps this copy in meshes.bin, so a map
        // holds at most 256 x 256 a picture and Convert of it later copies the texels as they are)
        public static Source Resize(Source s, int maxSide = MaxSide)
        {
            byte[] px = Resized(s, maxSide, out int w, out int h);
            return new Source { Key = s.Key, Name = s.Name, Width = w, Height = h, Rgba = px };
        }

        static byte[] Resized(Source s, int maxSide, out int w, out int h)
        {
            if (s.Width <= 0 || s.Height <= 0 || s.Rgba.Length < s.Width * s.Height * 4) throw new InvalidDataException($"texture {s.Name}: bad image");
            w = Side(s.Width, maxSide);
            h = Side(s.Height, maxSide);
            var px = new byte[w * h * 4];
            const int taps = 4;
            // already the size it's kept at: the texels as they are (no blur on pixel art)
            if (w == s.Width && h == s.Height) Array.Copy(s.Rgba, px, px.Length);
            else for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    float r = 0, g = 0, bl = 0, a = 0;
                    for (int ty = 0; ty < taps; ty++)
                    {
                        for (int tx = 0; tx < taps; tx++)
                        {
                            float sx = (x + (tx + 0.5f) / taps) * s.Width / w - 0.5f, sy = (y + (ty + 0.5f) / taps) * s.Height / h - 0.5f;
                            int x0 = Math.Clamp((int)MathF.Floor(sx), 0, s.Width - 1), y0 = Math.Clamp((int)MathF.Floor(sy), 0, s.Height - 1);
                            int x1 = Math.Min(x0 + 1, s.Width - 1), y1 = Math.Min(y0 + 1, s.Height - 1);
                            float fx = Math.Clamp(sx - x0, 0, 1), fy = Math.Clamp(sy - y0, 0, 1);
                            for (int k = 0; k < 4; k++)
                            {
                                int xx = (k & 1) == 0 ? x0 : x1, yy = (k & 2) == 0 ? y0 : y1;
                                float wgt = ((k & 1) == 0 ? 1 - fx : fx) * ((k & 2) == 0 ? 1 - fy : fy);
                                int i = (yy * s.Width + xx) * 4;
                                r += s.Rgba[i] * wgt; g += s.Rgba[i + 1] * wgt; bl += s.Rgba[i + 2] * wgt; a += s.Rgba[i + 3] * wgt;
                            }
                        }
                    }
                    int o = (y * w + x) * 4;
                    const float n = taps * taps;
                    px[o] = (byte)MathF.Round(r / n); px[o + 1] = (byte)MathF.Round(g / n); px[o + 2] = (byte)MathF.Round(bl / n); px[o + 3] = (byte)MathF.Round(a / n);
                }
            }
            return px;
        }

        static PackTexture Palettize(string name, byte[] px, int w, int h)
        {
            bool opaque = true;
            var c15 = new int[w * h];
            var hist = new int[32768];
            for (int i = 0; i < w * h; i++)
            {
                if (px[i * 4 + 3] < 128) { opaque = false; c15[i] = -1; continue; }
                int c = Five(px[i * 4]) | Five(px[i * 4 + 1]) << 5 | Five(px[i * 4 + 2]) << 10;
                c15[i] = c;
                hist[c]++;
            }
            int first = opaque ? 0 : 1;   // index 0 is the see-through one
            int distinct = hist.Count(v => v > 0);
            TextureFormat format = distinct + first <= 16 ? TextureFormat.Palette4Bit : TextureFormat.Palette8Bit;
            int slots = (format == TextureFormat.Palette4Bit ? 16 : 256) - first;
            (ushort[] palette, int[] map) = MedianCut(hist, slots);
            var indices = new byte[w * h];
            for (int i = 0; i < indices.Length; i++) indices[i] = (byte)(c15[i] < 0 ? 0 : map[c15[i]] + first);
            var full = new ushort[palette.Length + first];
            Array.Copy(palette, 0, full, first, palette.Length);
            return new PackTexture { Name = name, Format = format, Width = w, Height = h, Opaque = opaque, Palette = full, Indices = indices };
        }

        static int Five(byte v) => Math.Clamp((int)MathF.Round(v / 255f * 31), 0, 31);

        // a 15-bit colour histogram -> at most `count` colours (median cut, weighted by texel count) and each colour's index
        static (ushort[] Palette, int[] Map) MedianCut(int[] hist, int count)
        {
            var map = new int[32768];
            var colours = new List<int>();
            for (int c = 0; c < hist.Length; c++)
            {
                if (hist[c] > 0) colours.Add(c);
            }
            if (colours.Count == 0) return (new ushort[] { 0 }, map);
            if (colours.Count <= count)
            {
                for (int i = 0; i < colours.Count; i++) map[colours[i]] = i;
                return (colours.Select(c => (ushort)c).ToArray(), map);
            }
            static int Ch(int c, int k) => (c >> (5 * k)) & 31;
            var boxes = new List<List<int>> { colours };
            while (boxes.Count < count)
            {
                // split the box with the widest channel range (weighted by its texels) at its weighted median
                int pick = -1, axis = 0;
                long score = -1;
                for (int b = 0; b < boxes.Count; b++)
                {
                    if (boxes[b].Count < 2) continue;
                    for (int k = 0; k < 3; k++)
                    {
                        int lo = 31, hi = 0;
                        long weight = 0;
                        foreach (int c in boxes[b]) { lo = Math.Min(lo, Ch(c, k)); hi = Math.Max(hi, Ch(c, k)); weight += hist[c]; }
                        long sc = (hi - lo) * (long)Math.Sqrt(weight);
                        if (hi > lo && sc > score) { score = sc; pick = b; axis = k; }
                    }
                }
                if (pick < 0) break;
                List<int> box = boxes[pick].OrderBy(c => Ch(c, axis)).ToList();
                long total = box.Sum(c => (long)hist[c]), run = 0;
                int cut = 1;
                for (int i = 0; i < box.Count - 1; i++)
                {
                    run += hist[box[i]];
                    cut = i + 1;
                    if (run * 2 >= total) break;
                }
                boxes[pick] = box.GetRange(0, cut);
                boxes.Add(box.GetRange(cut, box.Count - cut));
            }
            var palette = new ushort[boxes.Count];
            for (int b = 0; b < boxes.Count; b++)
            {
                double r = 0, g = 0, bl = 0, wsum = 0;
                foreach (int c in boxes[b])
                {
                    r += Ch(c, 0) * hist[c]; g += Ch(c, 1) * hist[c]; bl += Ch(c, 2) * hist[c]; wsum += hist[c];
                    map[c] = b;
                }
                palette[b] = (ushort)((int)Math.Round(r / wsum) | (int)Math.Round(g / wsum) << 5 | (int)Math.Round(bl / wsum) << 10);
            }
            return (palette, map);
        }

        // ---- the pack file ----

        public static byte[] Write(IReadOnlyList<PackTexture> textures)
        {
            using var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms, Encoding.UTF8, leaveOpen: true))
            {
                w.Write(Magic);
                w.Write(Version);
            }
            using (var z = new DeflateStream(ms, CompressionLevel.Optimal, leaveOpen: true))
            using (var w = new BinaryWriter(z, Encoding.UTF8))
            {
                w.Write(textures.Count);
                foreach (PackTexture t in textures)
                {
                    w.Write(t.Name.Length > 64 ? t.Name[..64] : t.Name);
                    w.Write((byte)t.Format);
                    w.Write((ushort)t.Width); w.Write((ushort)t.Height);
                    w.Write(t.Opaque);
                    w.Write((ushort)t.Palette.Length);
                    foreach (ushort c in t.Palette) w.Write(c);
                    w.Write(t.Indices);
                }
            }
            return ms.ToArray();
        }

        // throws InvalidDataException for anything that isn't a pack within the caps
        public static List<PackTexture> Read(byte[] bytes)
        {
            if (bytes.Length > MaxBytes) throw new InvalidDataException($"texture pack: {bytes.Length} bytes (at most {MaxBytes})");
            using var ms = new MemoryStream(bytes);
            using (var head = new BinaryReader(ms, Encoding.UTF8, leaveOpen: true))
            {
                if (head.ReadUInt32() != Magic) throw new InvalidDataException("texture pack: not SHTP");
                int version = head.ReadInt32();
                if (version != Version) throw new InvalidDataException($"texture pack: version {version}");
            }
            using var z = new DeflateStream(ms, CompressionMode.Decompress);
            using var r = new BinaryReader(z, Encoding.UTF8);
            int count = r.ReadInt32();
            if (count < 0 || count > MaxTextures) throw new InvalidDataException($"texture pack: {count} textures (at most {MaxTextures})");
            var list = new List<PackTexture>(count);
            for (int i = 0; i < count; i++)
            {
                var t = new PackTexture { Name = r.ReadString(), Format = (TextureFormat)r.ReadByte(), Width = r.ReadUInt16(), Height = r.ReadUInt16(), Opaque = r.ReadBoolean() };
                bool pow2(int v) => v >= 8 && v <= MaxSide && (v & (v - 1)) == 0;
                if (t.Format is not (TextureFormat.Palette8Bit or TextureFormat.Palette4Bit) || !pow2(t.Width) || !pow2(t.Height))
                    throw new InvalidDataException($"texture pack: texture {i} is {t.Format} {t.Width}x{t.Height}");
                int colours = r.ReadUInt16();
                int max = t.Format == TextureFormat.Palette4Bit ? 16 : 256;
                if (colours < 1 || colours > max) throw new InvalidDataException($"texture pack: texture {i} has {colours} colours");
                t.Palette = new ushort[colours];
                for (int k = 0; k < colours; k++) t.Palette[k] = r.ReadUInt16();
                t.Indices = r.ReadBytes(t.Width * t.Height);
                if (t.Indices.Length != t.Width * t.Height) throw new InvalidDataException($"texture pack: texture {i} is cut short");
                for (int k = 0; k < t.Indices.Length; k++)
                {
                    if (t.Indices[k] >= colours) t.Indices[k] = 0;
                }
                list.Add(t);
            }
            return list;
        }

        public static string Hash(byte[] bytes) => System.Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

        public static string FileName(string hash) => hash + Extension;

        // the pack named by hash in folder (beside the public copy), checked against its hash; null when it isn't there, doesn't
        // match or can't be read (the map then draws its library textures)
        public static List<PackTexture>? Find(string folder, string hash, out string note)
        {
            string path = Path.Combine(folder, FileName(hash));
            if (!File.Exists(path)) { note = $"no texture pack {hash[..12]} here"; return null; }
            try
            {
                byte[] bytes = File.ReadAllBytes(path);
                if (Hash(bytes) != hash) { note = $"texture pack {hash[..12]} doesn't match its hash"; return null; }
                List<PackTexture> list = Read(bytes);
                note = $"texture pack {hash[..12]}: {list.Count} textures, {bytes.Length / 1024} KB";
                return list;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or EndOfStreamException)
            {
                note = $"texture pack {hash[..12]} not read: {ex.Message}";
                return null;
            }
        }

        // the bake's slots -> its pack: the distinct images in slot order, converted (each slot's index into the textures)
        public static (List<PackTexture> Textures, List<int> SlotTexture) Bake(IReadOnlyList<Slot> slots, int maxSide = MaxSide)
        {
            var textures = new List<PackTexture>();
            var byImage = new Dictionary<string, int>();
            var slotTexture = new List<int>(slots.Count);
            foreach (Slot s in slots)
            {
                if (!byImage.TryGetValue(s.Image, out int index))
                {
                    Source src = Get(s.Image) ?? throw new InvalidDataException($"texture {s.Image}: the image isn't loaded");
                    index = textures.Count;
                    byImage[s.Image] = index;
                    textures.Add(Convert(src, maxSide));
                }
                slotTexture.Add(index);
            }
            return (textures, slotTexture);
        }

        // ---- packfaces.bin (in the public copy): the slots and the packed faces' own UVs ----

        public sealed class Faces
        {
            public List<(int Texture, int Fallback)> Slots = new();
            public List<(int Tri, int Slot, OpenTK.Mathematics.Vector2 A, OpenTK.Mathematics.Vector2 B, OpenTK.Mathematics.Vector2 C)> Tris = new();
        }

        public static byte[] WriteFaces(Faces f)
        {
            using var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true))
            {
                w.Write(Encoding.ASCII.GetBytes("SHP1"));
                w.Write(f.Slots.Count);
                foreach ((int tex, int fallback) in f.Slots) { w.Write(tex); w.Write(fallback); }
                w.Write(f.Tris.Count);
                foreach (var t in f.Tris)
                {
                    w.Write(t.Tri); w.Write((ushort)t.Slot);
                    w.Write(t.A.X); w.Write(t.A.Y); w.Write(t.B.X); w.Write(t.B.Y); w.Write(t.C.X); w.Write(t.C.Y);
                }
            }
            return ms.ToArray();
        }

        public static Faces ReadFaces(byte[] data, int triCount)
        {
            using var r = new BinaryReader(new MemoryStream(data));
            if (Encoding.ASCII.GetString(r.ReadBytes(4)) != "SHP1") throw new InvalidDataException("packfaces.bin: not SHP1");
            var f = new Faces();
            int slots = r.ReadInt32();
            if (slots < 0 || slots > 0xFFFF) throw new InvalidDataException($"packfaces.bin: {slots} slots");
            for (int i = 0; i < slots; i++) f.Slots.Add((r.ReadInt32(), r.ReadInt32()));
            int count = r.ReadInt32();
            if (count < 0 || count > triCount) throw new InvalidDataException($"packfaces.bin: {count} faces");
            for (int i = 0; i < count; i++)
            {
                int tri = r.ReadInt32(), slot = r.ReadUInt16();
                var a = new OpenTK.Mathematics.Vector2(r.ReadSingle(), r.ReadSingle());
                var b = new OpenTK.Mathematics.Vector2(r.ReadSingle(), r.ReadSingle());
                var c = new OpenTK.Mathematics.Vector2(r.ReadSingle(), r.ReadSingle());
                if (tri < 0 || tri >= triCount || slot >= slots) throw new InvalidDataException("packfaces.bin: a face out of range");
                f.Tris.Add((tri, slot, a, b, c));
            }
            return f;
        }
    }
}
