using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using MphRead;
using OpenTK.Mathematics;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace MphRecomp.Arenas.Editor
{
    // MAP_EDITOR.md 9.3 step T2: what an import brings besides its corners. Each reader adds, beside a part's corner list,
    // the corners' texture coordinates (in repeats of the picture, v down), their vertex colours (0..1, as the maker saw
    // them in their editor) and the part's picture. A picture is read once, shrunk at once to the size its pack texture
    // will have (MapTexturePack.Resize, at most 256 a side) and kept under a key made from its pixels. Then the game-texture
    // guard: a picture that is one of the player's own game textures is kept as a reference (a library id, or a room
    // texture of the player's import), never as pixels, so Nintendo's art never goes into meshes.bin or a texture pack.
    public static partial class MeshImport
    {
        sealed class Extra
        {
            public readonly List<Vector2> Uv = new();
            public List<Vector3>? Col;
            public string? Image;
        }

        // the extras of the parts the reader of the current Load has made, by their corner list
        static readonly Dictionary<List<Vector3>, Extra> Extras = new(ReferenceEqualityComparer.Instance);
        // the pictures read by the current Load, by their file (null: the file couldn't be read)
        static readonly Dictionary<string, string?> ImagesByFile = new(StringComparer.OrdinalIgnoreCase);

        static Extra Ex(List<Vector3> part)
        {
            if (!Extras.TryGetValue(part, out Extra? e)) Extras[part] = e = new Extra();
            return e;
        }

        // what the last Load found about pictures, for the import line
        public static int ImagesRead { get; private set; }
        public static int ImagesMissing { get; private set; }
        public static int ImagesGuarded { get; private set; }   // game textures kept as a reference, not as pixels
        public static readonly List<string> ImageNotes = new();
        public static string ImageLine => ImagesRead + ImagesGuarded + ImagesMissing == 0 ? ""
            : $"{ImagesRead} pictures" + (ImagesGuarded > 0 ? $", {ImagesGuarded} game textures kept as the game's own" : "")
              + (ImagesMissing > 0 ? $", {ImagesMissing} not found (library textures there)" : "");

        static void ClearImages()
        {
            Extras.Clear();
            ImagesByFile.Clear();
            ImagesRead = ImagesMissing = ImagesGuarded = 0;
            FlippedGuard.Clear();
            ClearQuake();
            ImageNotes.Clear();
        }

        static void Note(string s)
        {
            if (ImageNotes.Count < 32 && !ImageNotes.Contains(s)) ImageNotes.Add(s);
        }

        // ---- reading pictures ----

        // a picture the file names: as written beside the file (relative), as written (absolute), by its file name beside
        // the file, in a textures / Textures folder there, or anywhere under the import folder (Blender often writes the
        // maker's own absolute paths). opaque: alpha is dropped (the material doesn't use it)
        static string? ImageFile(string dir, string reference, bool opaque)
        {
            string? path = FindImage(dir, reference);
            if (path == null)
            {
                ImagesMissing++;
                Note($"picture not found: {reference}");
                return null;
            }
            string cacheKey = path + (opaque ? "|o" : "|a");
            if (ImagesByFile.TryGetValue(cacheKey, out string? known)) return known;
            string? key = null;
            try
            {
                key = ImageBytes(File.ReadAllBytes(path), Path.GetFileNameWithoutExtension(path), opaque);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Note($"picture {Path.GetFileName(path)} not read: {ex.Message}");
            }
            if (key == null) ImagesMissing++;
            ImagesByFile[cacheKey] = key;
            return key;
        }

        static readonly string[] ImageExtensions = { ".png", ".tga", ".jpg", ".jpeg", ".bmp", ".gif", ".webp" };

        static string? FindImage(string dir, string reference)
        {
            string r = reference.Trim().Trim('"').Replace('\\', '/');
            if (r.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) r = Uri.UnescapeDataString(r[5..].TrimStart('/'));
            else r = Uri.UnescapeDataString(r);
            if (r.Length == 0) return null;
            if (r.StartsWith("//")) r = r[2..];   // Blender's "relative to the .blend" prefix
            var tries = new List<string>();
            if (!Path.IsPathRooted(r)) tries.Add(Path.Combine(dir, r));
            else tries.Add(r);
            string name = r[(r.LastIndexOf('/') + 1)..];
            tries.Add(Path.Combine(dir, name));
            tries.Add(Path.Combine(dir, "textures", name));
            tries.Add(Path.Combine(dir, "Textures", name));
            foreach (string t in tries)
            {
                try
                {
                    if (File.Exists(t)) return Path.GetFullPath(t);
                }
                catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException) { }
            }
            try
            {
                return Directory.EnumerateFiles(dir, "*", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 4, IgnoreInaccessible = true })
                    .Take(20000).FirstOrDefault(f => string.Equals(Path.GetFileName(f), name, StringComparison.OrdinalIgnoreCase));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        // a picture named without its extension (Quake 2 / 3 textures, a .map's texture without a .wad): the first of the
        // usual picture files under the import folder
        static string? ImageByName(string dir, string name, bool opaque)
        {
            string n = name.Replace('\\', '/').TrimStart('/');
            foreach (string ext in ImageExtensions)
            {
                foreach (string t in new[] { Path.Combine(dir, n + ext), Path.Combine(dir, "textures", n + ext), Path.Combine(dir, n[(n.LastIndexOf('/') + 1)..] + ext) })
                {
                    if (File.Exists(t)) return ImageFile(dir, t, opaque);
                }
            }
            return null;
        }

        // an encoded picture (PNG, JPEG, TGA, BMP, GIF, WebP) -> its key; null when it can't be decoded
        static string? ImageBytes(byte[] data, string name, bool opaque)
        {
            try
            {
                using Image<Rgba32> img = SixLabors.ImageSharp.Image.Load<Rgba32>(data);
                var rgba = new byte[img.Width * img.Height * 4];
                img.CopyPixelDataTo(rgba);
                string? key = AddImage(name, img.Width, img.Height, rgba, opaque);
                if (key != null) ImageSizes[key] = (img.Width, img.Height);
                return key;
            }
            catch (Exception ex) when (ex is UnknownImageFormatException or InvalidImageContentException or NotSupportedException or ImageFormatException)
            {
                Note($"picture {name} not read: {ex.Message}");
                return null;
            }
        }

        // pixels (RGBA, rows top down) -> a key: shrunk to the pack's size, checked against the game's textures, registered
        public static string? AddImage(string name, int width, int height, byte[] rgba, bool opaque)
        {
            if (width <= 0 || height <= 0 || rgba.Length < width * height * 4) return null;
            if (opaque)
            {
                rgba = (byte[])rgba.Clone();
                for (int i = 3; i < rgba.Length; i += 4) rgba[i] = 255;
            }
            MapTexturePack.Source src = MapTexturePack.Resize(new MapTexturePack.Source { Name = name, Width = width, Height = height, Rgba = rgba });
            if (GameTextureOf(src) is string game)
            {
                ImagesGuarded++;
                Note($"{name}: the game's own texture ({game}), drawn from each player's import");
                return game;
            }
            byte[] hash = SHA1.HashData(src.Rgba.Concat(BitConverter.GetBytes(src.Width)).Concat(BitConverter.GetBytes(src.Height)).ToArray());
            src.Key = "img" + Convert.ToHexString(hash, 0, 8).ToLowerInvariant();
            MapTexturePack.Register(src);
            ImagesRead++;
            return src.Key;
        }

        // ---- the game-texture guard (9.3: no Nintendo art in a pack) ----

        // set by the caller of Load (the editor, the Tools tests): the player's own texture library and, for the rest of
        // the game's room textures, a lookup over the import (GameTextures)
        public static TextureLibrary? GuardLibrary;

        // "lib:<id>" for a library texture, "game:<room>|<texture>|<palette>" for another room texture of the import
        public const string LibPrefix = "lib:", GamePrefix = "game:";

        public static int LibraryId(string? image) =>
            image != null && image.StartsWith(LibPrefix, StringComparison.Ordinal) && int.TryParse(image.AsSpan(LibPrefix.Length), out int id) ? id : 0;

        // the guard keys matched upside down this Load: MphRead's Collada export (and other tools) save the DS texture
        // flipped for v-up texture coordinates, so the game's own pixels are drawn with v turned back (Gather)
        static readonly HashSet<string> FlippedGuard = new(StringComparer.Ordinal);

        static string? GameTextureOf(MapTexturePack.Source src)
        {
            if (PictureSpread(src) < FlatSpread) return null;
            MapTexturePack.Source flipped = FlipV(src);
            foreach (bool flip in new[] { false, true })
            {
                MapTexturePack.Source s = flip ? flipped : src;
                float[] ts = Thumb(s.Width, s.Height, s.Rgba);
                (float ms, float ss) = Spread(ts);
                string? hit = null;
                foreach (Cand c in LibraryCands())
                {
                    if (Same(s, ts, ms, ss, c)) { hit = c.Key; break; }
                }
                if (hit == null)
                {
                    foreach (Cand c in GameCands())
                    {
                        if (Same(s, ts, ms, ss, c)) { hit = c.Key; break; }
                    }
                }
                if (hit != null)
                {
                    if (flip) FlippedGuard.Add(hit);
                    else FlippedGuard.Remove(hit);
                    return hit;
                }
            }
            return null;
        }

        // a guard candidate, worked out once a run: the texture shrunk the way an import's picture is (the pack's size)
        // and its thumbnail (each picture used to resize every game texture again: 20+ s for a Quake map's 30 pictures)
        sealed class Cand
        {
            public string Key = "";
            public MapTexturePack.Source Sized = new();
            public int W, H;
            public float[] Thumb = Array.Empty<float>();
            public float Mean, Spread;
        }

        static TextureLibrary? _candLib;
        static List<Cand>? _libCands, _gameCands;

        static Cand CandOf(string key, int w, int h, byte[] px)
        {
            var b = new MapTexturePack.Source { Width = w, Height = h, Rgba = px };
            float[] t = Thumb(w, h, px);
            (float m, float sp) = Spread(t);
            return new Cand { Key = key, Sized = MapTexturePack.Resize(b), W = w, H = h, Thumb = t, Mean = m, Spread = sp };
        }

        static List<Cand> LibraryCands()
        {
            if (GuardLibrary == null) return new List<Cand>();
            if (_libCands != null && ReferenceEquals(_candLib, GuardLibrary)) return _libCands;
            _candLib = GuardLibrary;
            return _libCands = GuardLibrary.Entries.Where(e => e.Rgba.Length == e.Width * e.Height * 4)
                .Select(e => CandOf(LibPrefix + e.Id, e.Width, e.Height, e.Rgba)).ToList();
        }

        static List<Cand> GameCands() => _gameCands ??= GameTextures.All().Select(t => CandOf(t.Key, t.W, t.H, t.Px)).ToList();

        static MapTexturePack.Source FlipV(MapTexturePack.Source s)
        {
            var px = new byte[s.Rgba.Length];
            int row = s.Width * 4;
            for (int y = 0; y < s.Height; y++) Buffer.BlockCopy(s.Rgba, y * row, px, (s.Height - 1 - y) * row, row);
            return new MapTexturePack.Source { Name = s.Name, Width = s.Width, Height = s.Height, Rgba = px };
        }

        // the same picture: the same size (after the pack's shrink) and every texel within one DS colour step (8 of 255) on
        // each channel, alpha on / off the same; or, for a picture the maker scaled or saved as JPEG, its 8 x 8 thumbnail
        // within 6 of 255 on average with the same shape
        static bool Same(MapTexturePack.Source a, float[] ta, float ma, float sa, Cand c)
        {
            MapTexturePack.Source b = c.Sized;
            if (b.Width == a.Width && b.Height == a.Height)
            {
                bool all = true;
                for (int i = 0; i < a.Rgba.Length && all; i += 4)
                {
                    bool oa = a.Rgba[i + 3] >= 128, ob = b.Rgba[i + 3] >= 128;
                    if (oa != ob) all = false;
                    else if (oa && (Math.Abs(a.Rgba[i] - b.Rgba[i]) > 8 || Math.Abs(a.Rgba[i + 1] - b.Rgba[i + 1]) > 8 || Math.Abs(a.Rgba[i + 2] - b.Rgba[i + 2]) > 8)) all = false;
                }
                if (all) return true;
            }
            if (c.W * a.Height != c.H * a.Width) return false;
            // the thumbnail route only for pictures with real detail, and the same pattern (not just the same average
            // colours: plain dark bricks from a Quake map came out "within 6" of unrelated game textures)
            if (sa < 12 || c.Spread < 12) return false;
            float[] tb = c.Thumb;
            float diff = 0, cov = 0;
            for (int i = 0; i < ta.Length; i++)
            {
                diff += Math.Abs(ta[i] - tb[i]);
                cov += (ta[i] - ma) * (tb[i] - c.Mean);
            }
            return diff / ta.Length < 6 && cov / ta.Length / (sa * c.Spread) > 0.95f;
        }

        static (float Mean, float Spread) Spread(float[] t)
        {
            float m = t.Average(), v = 0;
            foreach (float f in t) v += (f - m) * (f - m);
            return (m, MathF.Sqrt(v / t.Length));
        }

        // how much a picture varies (the standard deviation of its opaque texels' channels, 0..255): below FlatSpread it's a
        // plain colour, not art, and the guard leaves it alone (a plain black or grey texture would "match" any game one)
        public const float FlatSpread = 4;

        static float PictureSpread(MapTexturePack.Source s)
        {
            double sum = 0, sq = 0;
            long n = 0;
            for (int i = 0; i + 3 < s.Rgba.Length; i += 4)
            {
                if (s.Rgba[i + 3] < 128) continue;
                for (int k = 0; k < 3; k++) { sum += s.Rgba[i + k]; sq += s.Rgba[i + k] * s.Rgba[i + k]; n++; }
            }
            if (n == 0) return 0;
            double mean = sum / n;
            return (float)Math.Sqrt(Math.Max(0, sq / n - mean * mean));
        }

        static float[] Thumb(int w, int h, byte[] px)
        {
            const int N = 8;
            var t = new float[N * N * 3];
            var n = new int[N * N];
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int c = y * N / h * N + x * N / w, i = (y * w + x) * 4;
                    t[c * 3] += px[i]; t[c * 3 + 1] += px[i + 1]; t[c * 3 + 2] += px[i + 2];
                    n[c]++;
                }
            }
            for (int c = 0; c < N * N; c++)
            {
                if (n[c] == 0) continue;
                t[c * 3] /= n[c]; t[c * 3 + 1] /= n[c]; t[c * 3 + 2] /= n[c];
            }
            return t;
        }

        // every texture of every room in the player's import, read once a run (only when a picture wasn't a library one);
        // the guard's second list. Object models (items, hunters) aren't read.
        public static class GameTextures
        {
            static List<(string Key, int W, int H, byte[] Px)>? _all;
            public static Func<IEnumerable<(string Key, int W, int H, byte[] Px)>>? Source;   // tests can stand in
            public static int Rooms { get; private set; }

            public static IReadOnlyList<(string Key, int W, int H, byte[] Px)> All()
            {
                if (_all != null) return _all;
                var list = new List<(string, int, int, byte[])>();
                var seen = new HashSet<string>();
                try
                {
                    foreach (var t in Source?.Invoke() ?? Rooms_())
                    {
                        if (seen.Add(t.Key)) list.Add(t);
                    }
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or ProgramException or KeyNotFoundException)
                {
                    Console.WriteLine($"Map maker: game textures for the import guard: {ex.Message}");
                }
                return _all = list;
            }

            static IEnumerable<(string, int, int, byte[])> Rooms_()
            {
                foreach (string room in Metadata.RoomMetadata.Keys.ToList())
                {
                    Model model;
                    try
                    {
                        model = MphRead.Read.GetRoomModelInstance(room).Model;
                    }
                    catch (Exception)
                    {
                        continue;   // not in this import (First Hunt, Echoes rooms the player hasn't got)
                    }
                    Rooms++;
                    var pairs = model.Materials.Where(m => m.TextureId >= 0).Select(m => (m.TextureId, m.PaletteId)).Distinct().ToList();
                    foreach ((int tex, int pal) in pairs)
                    {
                        IReadOnlyList<ColorRgba> px;
                        int w, h;
                        try
                        {
                            px = model.GetPixels(tex, pal, 0);
                            w = model.Recolors[0].Textures[tex].Width;
                            h = model.Recolors[0].Textures[tex].Height;
                        }
                        catch (Exception)
                        {
                            continue;
                        }
                        var rgba = new byte[px.Count * 4];
                        for (int i = 0; i < px.Count; i++) { rgba[i * 4] = px[i].Red; rgba[i * 4 + 1] = px[i].Green; rgba[i * 4 + 2] = px[i].Blue; rgba[i * 4 + 3] = px[i].Alpha; }
                        yield return ($"{GamePrefix}{room}|{tex}|{pal}", w, h, rgba);
                    }
                }
            }

            // a "game:" key's pixels from the import (for the bake on the maker's PC and on each player's device)
            public static MapTexturePack.Source? Resolve(string key)
            {
                if (!key.StartsWith(GamePrefix, StringComparison.Ordinal)) return null;
                string[] p = key[GamePrefix.Length..].Split('|');
                if (p.Length != 3 || !int.TryParse(p[1], out int tex) || !int.TryParse(p[2], out int pal)) return null;
                if (Source != null)
                {
                    var hit = All().FirstOrDefault(t => t.Key == key);
                    return hit.Key == null ? null : new MapTexturePack.Source { Key = key, Name = key, Width = hit.W, Height = hit.H, Rgba = hit.Px };
                }
                try
                {
                    Model model = MphRead.Read.GetRoomModelInstance(p[0]).Model;
                    IReadOnlyList<ColorRgba> px = model.GetPixels(tex, pal, 0);
                    Texture t = model.Recolors[0].Textures[tex];
                    var rgba = new byte[px.Count * 4];
                    for (int i = 0; i < px.Count; i++) { rgba[i * 4] = px[i].Red; rgba[i * 4 + 1] = px[i].Green; rgba[i * 4 + 2] = px[i].Blue; rgba[i * 4 + 3] = px[i].Alpha; }
                    return new MapTexturePack.Source { Key = key, Name = key, Width = t.Width, Height = t.Height, Rgba = rgba };
                }
                catch (Exception)
                {
                    return null;
                }
            }

            public static void Reset()
            {
                _all = null;
                _gameCands = null;
                Rooms = 0;
            }
        }

        // ---- grouping: a piece's extras from its parts ----

        // the parts' corners, texture coordinates and colours as one piece's arrays (null when no part had them)
        static (float[]? Uv, float[]? Col) Gather(IEnumerable<List<Vector3>> parts, Func<List<Vector3>, int, bool> keep)
        {
            var uv = new List<float>();
            var col = new List<float>();
            bool anyUv = false, anyCol = false;
            foreach (List<Vector3> part in parts)
            {
                Extras.TryGetValue(part, out Extra? e);
                bool hasUv = e != null && e.Uv.Count == part.Count, hasCol = e?.Col != null && e.Col.Count == part.Count;
                bool flipV = e?.Image != null && FlippedGuard.Contains(e.Image);
                anyUv |= hasUv;
                anyCol |= hasCol;
                for (int i = 0; i + 2 < part.Count; i += 3)
                {
                    if (!keep(part, i)) continue;
                    for (int k = 0; k < 3; k++)
                    {
                        Vector2 t = hasUv ? e!.Uv[i + k] : Vector2.Zero;
                        uv.Add(t.X); uv.Add(flipV ? 1 - t.Y : t.Y);
                        Vector3 c = hasCol ? e!.Col![i + k] : Vector3.One;
                        col.Add(c.X); col.Add(c.Y); col.Add(c.Z);
                    }
                }
            }
            return (anyUv ? uv.ToArray() : null, anyCol && col.Any(v => v < 0.999f) ? col.ToArray() : null);
        }

        static string? ImageOf(List<Vector3> part) => Extras.TryGetValue(part, out Extra? e) ? e.Image : null;

        // sRGB <-> linear (glTF stores vertex colours and base colour factors linear; the DS multiplies in display space)
        static float ToSrgb(float v) => v <= 0.0031308f ? v * 12.92f : 1.055f * MathF.Pow(v, 1 / 2.4f) - 0.055f;
    }
}
