using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using OpenTK.Mathematics;

namespace MphRecomp.Arenas.Editor
{
    // 9.3 T2 (docs/MAP_EDITOR.md 9.3): the pictures of a Quake import and their texture axes.
    //  - Quake 1 .bsp: the miptex the compiler embedded, in the Quake palette: palette.lmp or gfx/palette.lmp beside the
    //    file or a folder or two up, or inside a .pak there (the game's own pak0.pak), or gfx.wad's PALETTE. None found:
    //    the faces fall back to library textures (no palette is built in).
    //  - Half-Life .bsp (BSP30): embedded miptex carry their own palette; textures kept outside go by the worldspawn "wad"
    //    list, looked up by file name in the import folder (WAD3).
    //  - Quake 2 .bsp / .map: loose .png / .tga / .jpg pictures by the texture's path (textures/e1u1/floor1_3.png) beside
    //    the file or a folder up; .wal files (they need Quake 2's palette) are not read.
    //  - Quake 3 .bsp / .map: loose pictures by the shader's name, its texture coordinates from the file; shader scripts
    //    (.shader) aren't read, so a shader whose picture has another name falls back.
    //  - Quake / Half-Life .map: the maker's .wad files in the import folder (and any the worldspawn "wad" names), WAD2
    //    (Quake palette as above) or WAD3, then loose pictures by name.
    // A '{' texture keeps palette index 255 see-through (Half-Life's and the Quake engines' masked textures).
    public static partial class MeshImport
    {
        // per Load: the import folder's palette, wads and paks, the texture pictures found by name
        static byte[]? _qPalette;
        static bool _qPaletteTried;
        static Dictionary<string, (int W, int H, byte[] Data, int At, bool Hl)>? _qWad;   // miptex lumps by lower-case name
        static readonly Dictionary<string, (string? Key, int W, int H)> _qByName = new(StringComparer.OrdinalIgnoreCase);
        static readonly List<string> _qWadNames = new();
        // the picture keys' sizes before the pack's shrink (texture axes are in the picture's own texels)
        static readonly Dictionary<string, (int W, int H)> ImageSizes = new(StringComparer.Ordinal);

        // a .map face's texture name carries its axes' index past this mark through the brush cutting (QuakeMap)
        const char QTag = '\u0001';
        static readonly List<QTexAxes?> _qFaceAxes = new();

        static (string Name, QTexAxes? Axes) QuakeFaceTex(string tagged)
        {
            int at = tagged.IndexOf(QTag);
            if (at < 0) return (tagged, null);
            return (tagged[..at], int.TryParse(tagged.AsSpan(at + 1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int i) && i >= 0 && i < _qFaceAxes.Count
                ? _qFaceAxes[i] : null);
        }

        static void ClearQuake()
        {
            _qFaceAxes.Clear();
            _qPalette = null;
            _qPaletteTried = false;
            _qWad = null;
            _qByName.Clear();
            _qWadNames.Clear();
            ImageSizes.Clear();
        }

        // the folders a Quake import's helper files are looked for in: its own, and two up (id1/maps/x.bsp -> id1, quake)
        static IEnumerable<string> QuakeDirs(string dir)
        {
            string? d = dir;
            for (int i = 0; i < 3 && d != null; i++, d = Path.GetDirectoryName(d)) yield return d;
        }

        static byte[]? QuakePalette(string dir)
        {
            if (_qPaletteTried) return _qPalette;
            _qPaletteTried = true;
            foreach (string d in QuakeDirs(dir))
            {
                foreach (string f in new[] { Path.Combine(d, "palette.lmp"), Path.Combine(d, "gfx", "palette.lmp") })
                {
                    if (File.Exists(f) && new FileInfo(f).Length >= 768) return _qPalette = File.ReadAllBytes(f)[..768];
                }
            }
            foreach (string d in QuakeDirs(dir))
            {
                foreach (string pak in SafeFiles(d, "*.pak"))
                {
                    if (PakFile(pak, "gfx/palette.lmp") is byte[] p && p.Length >= 768) return _qPalette = p[..768];
                }
                string gfx = Path.Combine(d, "gfx.wad");
                if (File.Exists(gfx) && WadLumps(File.ReadAllBytes(gfx)).FirstOrDefault(l => l.Name == "palette") is var pl && pl.Name != null && pl.Len >= 768)
                    return _qPalette = File.ReadAllBytes(gfx).AsSpan(pl.At, 768).ToArray();
            }
            Note("Quake palette not found (palette.lmp or the game's pak0.pak beside the map): its textures fall back to library ones");
            return null;
        }

        static IEnumerable<string> SafeFiles(string dir, string pattern)
        {
            try
            {
                return Directory.Exists(dir) ? Directory.GetFiles(dir, pattern) : Array.Empty<string>();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return Array.Empty<string>();
            }
        }

        // a file inside a Quake .pak ("PACK", directory of 64-byte entries: name[56], offset, length)
        static byte[]? PakFile(string pak, string name)
        {
            try
            {
                using FileStream fs = File.OpenRead(pak);
                var head = new byte[12];
                if (fs.Read(head, 0, 12) != 12 || Encoding.ASCII.GetString(head, 0, 4) != "PACK") return null;
                int dirOfs = BitConverter.ToInt32(head, 4), dirLen = BitConverter.ToInt32(head, 8);
                if (dirOfs < 0 || dirLen < 0 || dirOfs + (long)dirLen > fs.Length) return null;
                var dirb = new byte[dirLen];
                fs.Position = dirOfs;
                fs.ReadExactly(dirb);
                for (int i = 0; i + 64 <= dirLen; i += 64)
                {
                    int end = Array.IndexOf(dirb, (byte)0, i, 56);
                    string n = Encoding.ASCII.GetString(dirb, i, (end < 0 ? i + 56 : end) - i);
                    if (!n.Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
                    int at = BitConverter.ToInt32(dirb, i + 56), len = BitConverter.ToInt32(dirb, i + 60);
                    if (at < 0 || len < 0 || at + (long)len > fs.Length) return null;
                    var data = new byte[len];
                    fs.Position = at;
                    fs.ReadExactly(data);
                    return data;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or EndOfStreamException) { }
            return null;
        }

        // a WAD2 / WAD3's lumps: name (lower case), type, where its data is
        static List<(string Name, int Type, int At, int Len)> WadLumps(byte[] w)
        {
            var list = new List<(string, int, int, int)>();
            if (w.Length < 12) return list;
            string magic = Encoding.ASCII.GetString(w, 0, 4);
            if (magic is not ("WAD2" or "WAD3")) return list;
            int count = BitConverter.ToInt32(w, 4), table = BitConverter.ToInt32(w, 8);
            for (int i = 0; i < count && table + i * 32 + 32 <= w.Length && table >= 0; i++)
            {
                int o = table + i * 32;
                int at = BitConverter.ToInt32(w, o), len = BitConverter.ToInt32(w, o + 4);
                int type = w[o + 12], comp = w[o + 13];
                int end = Array.IndexOf(w, (byte)0, o + 16, 16);
                string name = Encoding.ASCII.GetString(w, o + 16, (end < 0 ? o + 32 : end) - (o + 16)).ToLowerInvariant();
                if (comp != 0 || at < 0 || len < 0 || at + (long)len > w.Length) continue;
                list.Add((name, type, at, len));
            }
            return list;
        }

        // the miptex textures of the import folder's .wad files (and of those the worldspawn "wad" key names)
        static Dictionary<string, (int W, int H, byte[] Data, int At, bool Hl)> QuakeWads(string dir)
        {
            if (_qWad != null) return _qWad;
            _qWad = new Dictionary<string, (int, int, byte[], int, bool)>();
            var files = new List<string>();
            foreach (string n in _qWadNames)
            {
                string? f = FindImage(dir, n);
                if (f != null && !files.Contains(f, StringComparer.OrdinalIgnoreCase)) files.Add(f);
            }
            foreach (string f in SafeFiles(dir, "*.wad"))
            {
                if (!files.Contains(f, StringComparer.OrdinalIgnoreCase)) files.Add(f);
            }
            foreach (string f in files)
            {
                byte[] w;
                try
                {
                    w = File.ReadAllBytes(f);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    continue;
                }
                bool hl = Encoding.ASCII.GetString(w, 0, Math.Min(4, w.Length)) == "WAD3";
                foreach ((string name, int type, int at, int len) in WadLumps(w))
                {
                    if (type is not (0x44 or 0x43) || len < 40) continue;   // miptex (WAD2 'D', WAD3 'C')
                    int mw = BitConverter.ToInt32(w, at + 16), mh = BitConverter.ToInt32(w, at + 20);
                    if (mw <= 0 || mh <= 0 || mw > 4096 || mh > 4096) continue;
                    _qWad.TryAdd(name, (mw, mh, w, at, hl));
                }
            }
            return _qWad;
        }

        // a miptex (name[16], width, height, 4 mip offsets, then the pixels; Half-Life's: then a 256-colour palette after
        // the last mip) at b[at..] -> a picture key; null when it can't be shown
        static string? QuakeMiptex(byte[] b, int at, int len, bool hl, string name, string dir)
        {
            if (at < 0 || len < 40 || at + len > b.Length) return null;
            int w = BitConverter.ToInt32(b, at + 16), h = BitConverter.ToInt32(b, at + 20), o0 = BitConverter.ToInt32(b, at + 24);
            if (w <= 0 || h <= 0 || w > 4096 || h > 4096 || o0 <= 0 || o0 + (long)w * h > len) return null;
            byte[]? pal = null;
            int palAt = 0;
            if (hl)
            {
                int o3 = BitConverter.ToInt32(b, at + 36);
                long p = at + (long)o3 + (w / 8) * (h / 8);
                if (o3 > 0 && p + 2 + 768 <= at + len && BitConverter.ToUInt16(b, (int)p) >= 256) { pal = b; palAt = (int)p + 2; }
            }
            if (pal == null)
            {
                pal = QuakePalette(dir);
                if (pal == null) return null;
            }
            bool masked = name.StartsWith('{');
            var rgba = new byte[w * h * 4];
            for (int i = 0; i < w * h; i++)
            {
                int c = b[at + o0 + i];
                rgba[i * 4] = pal[palAt + c * 3];
                rgba[i * 4 + 1] = pal[palAt + c * 3 + 1];
                rgba[i * 4 + 2] = pal[palAt + c * 3 + 2];
                rgba[i * 4 + 3] = masked && c == 255 ? (byte)0 : (byte)255;
            }
            string? key = AddImage(name.TrimStart('*', '+', '{', '!'), w, h, rgba, opaque: !masked);
            if (key != null) ImageSizes[key] = (w, h);
            return key;
        }

        // a .map's (or a .bsp's outside) texture by name: the import folder's wads, then loose pictures by its path
        static (string? Key, int W, int H) QuakeTexture(string dir, string name)
        {
            if (_qByName.TryGetValue(name, out var known)) return known;
            (string? Key, int W, int H) r = (null, 0, 0);
            string low = name.ToLowerInvariant().Replace('\\', '/');
            string bare = low[(low.LastIndexOf('/') + 1)..];
            if (QuakeWads(dir).TryGetValue(bare.Length > 15 ? bare[..15] : bare, out var mt))
            {
                string? key = QuakeMiptex(mt.Data, mt.At, mt.Data.Length - mt.At, mt.Hl, bare, dir);
                if (key != null) r = (key, mt.W, mt.H);
            }
            if (r.Key == null)
            {
                foreach (string d in QuakeDirs(dir).Take(2))
                {
                    foreach (string n in new[] { low, "textures/" + low })
                    {
                        string? key = ImageByName(d, n, opaque: !bare.StartsWith('{'));
                        if (key != null && ImageSizes.TryGetValue(key, out var sz)) { r = (key, sz.W, sz.H); break; }
                    }
                    if (r.Key != null) break;
                }
            }
            if (r.Key == null && !bare.StartsWith("sky") && QuakeMaterial(name) is string m && !m.Contains("invisible"))
            {
                ImagesMissing++;
                Note($"texture {name}: no picture in the folder's .wad files or as a .png / .tga / .jpg");
            }
            _qByName[name] = r;
            return r;
        }

        // ---- texture axes (Quake units, Z up) -> the maker's texture coordinates (in repeats, v down the picture) ----

        // Quake's TextureAxisFromPlane: the floor / ceiling, x-wall or y-wall axes nearest the face
        static readonly Vector3d[] QBaseAxis =
        {
            new(0, 0, 1), new(1, 0, 0), new(0, -1, 0),
            new(0, 0, -1), new(1, 0, 0), new(0, -1, 0),
            new(1, 0, 0), new(0, 1, 0), new(0, 0, -1),
            new(-1, 0, 0), new(0, 1, 0), new(0, 0, -1),
            new(0, 1, 0), new(1, 0, 0), new(0, 0, -1),
            new(0, -1, 0), new(1, 0, 0), new(0, 0, -1),
        };

        // a .map face's texture: s = dot(p, S.xyz) + S.w, t likewise, then / the picture's size (Valve 220 and the
        // standard format); brushDef's matrix is already in repeats (Scale false)
        internal readonly struct QTexAxes
        {
            public readonly Vector4d S, T;
            public readonly bool Texels;
            public QTexAxes(Vector4d s, Vector4d t, bool texels) { S = s; T = t; Texels = texels; }
            public Vector2 Uv(Vector3d p, int w, int h)
            {
                double s = Vector3d.Dot(p, S.Xyz) + S.W, t = Vector3d.Dot(p, T.Xyz) + T.W;
                return Texels ? new Vector2((float)(s / Math.Max(w, 1)), (float)(t / Math.Max(h, 1))) : new Vector2((float)s, (float)t);
            }
        }

        // the standard format: x offset, y offset, rotation (degrees), x scale, y scale
        static QTexAxes QuakeStandardAxes(Vector3d normal, double xoff, double yoff, double rot, double sx, double sy)
        {
            int best = 0;
            double bestDot = 0;
            for (int i = 0; i < 6; i++)
            {
                double d = Vector3d.Dot(normal, QBaseAxis[i * 3]);
                if (d > bestDot + 1e-9) { bestDot = d; best = i; }
            }
            Vector3d s = QBaseAxis[best * 3 + 1], t = QBaseAxis[best * 3 + 2];
            double a = rot * Math.PI / 180, sin = Math.Sin(a), cos = Math.Cos(a);
            if (rot == 0) (sin, cos) = (0, 1);
            else if (rot == 90) (sin, cos) = (1, 0);
            else if (rot == 180) (sin, cos) = (0, -1);
            else if (rot == 270) (sin, cos) = (-1, 0);
            int sv = s.X != 0 ? 0 : s.Y != 0 ? 1 : 2, tv = t.X != 0 ? 0 : t.Y != 0 ? 1 : 2;
            Vector3d Turn(Vector3d v)
            {
                double ns = cos * v[sv] - sin * v[tv], nt = sin * v[sv] + cos * v[tv];
                v[sv] = ns;
                v[tv] = nt;
                return v;
            }
            s = Turn(s) / (sx == 0 ? 1 : sx);
            t = Turn(t) / (sy == 0 ? 1 : sy);
            return new QTexAxes(new Vector4d(s, xoff), new Vector4d(t, yoff), true);
        }

        // Valve 220: [ ux uy uz uoff ] [ vx vy vz voff ] rotation sx sy (the axes already turned)
        static QTexAxes QuakeValveAxes(Vector3d u, double uoff, Vector3d v, double voff, double sx, double sy) =>
            new(new Vector4d(u / (sx == 0 ? 1 : sx), uoff), new Vector4d(v / (sy == 0 ? 1 : sy), voff), true);

        // brushDef (Quake 3, Radiant's ComputeAxisBase) and brushDef3 (Doom 3, the same base about the world origin): a
        // 2 x 3 matrix on the face's own axes, in repeats
        static QTexAxes QuakeBrushDefAxes(Vector3d normal, double[] m)
        {
            Vector3d n = normal;
            if (Math.Abs(n.X) < 1e-6) n.X = 0;
            if (Math.Abs(n.Y) < 1e-6) n.Y = 0;
            if (Math.Abs(n.Z) < 1e-6) n.Z = 0;
            double rotY = -Math.Atan2(n.Z, Math.Sqrt(n.Y * n.Y + n.X * n.X)), rotZ = Math.Atan2(n.Y, n.X);
            var texS = new Vector3d(-Math.Sin(rotZ), Math.Cos(rotZ), 0);
            var texT = new Vector3d(-Math.Sin(rotY) * Math.Cos(rotZ), -Math.Sin(rotY) * Math.Sin(rotZ), -Math.Cos(rotY));
            return new QTexAxes(new Vector4d(texS * m[0] + texT * m[1], m[2]), new Vector4d(texS * m[3] + texT * m[4], m[5]), false);
        }

        // a .map face's texture fields after its name -> its axes (null: not understood, the face keeps no picture)
        static QTexAxes? QuakeFaceAxes(Vector3d normal, double[]? matrix, List<string> rest)
        {
            static bool D(string s, out double v) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v);
            if (matrix != null) return matrix.Length == 6 ? QuakeBrushDefAxes(normal, matrix) : null;
            if (rest.Count >= 1 && rest[0] == "[")
            {
                // [ ux uy uz uoff ] [ vx vy vz voff ] rot sx sy
                var nums = new List<double>();
                foreach (string t in rest)
                {
                    if (t is "[" or "]") continue;
                    if (!D(t, out double v)) break;
                    nums.Add(v);
                }
                if (nums.Count < 11) return null;
                return QuakeValveAxes(new Vector3d(nums[0], nums[1], nums[2]), nums[3], new Vector3d(nums[4], nums[5], nums[6]), nums[7], nums[9], nums[10]);
            }
            var f = new double[5];
            for (int i = 0; i < 5; i++)
            {
                if (i >= rest.Count || !D(rest[i], out f[i])) return null;
            }
            return QuakeStandardAxes(normal, f[0], f[1], f[2], f[3], f[4]);
        }
    }
}
