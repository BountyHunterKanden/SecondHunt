using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using MphRecomp.Import.Brawl;

namespace MphRecomp.Import.Disc
{
    // A Wii disc's own title picture, for IMPORT GAMES' card (owner 2026-12-25: Corruption, Trilogy and Brawl "don't have the
    // title cards that [Prime 1 and 2] do"): opening.bnr, what the Wii menu shows for the disc. It isn't a picture like the
    // GameCube's but a small scene (panes with textures, moved by an animation), so it is put together here as it stands once
    // its opening animation has ended, and the part with the game's logo is cut out:
    //   opening.bnr = padding, "IMET" header, a U8 archive (meta/banner.bin, icon.bin, sound.bin); banner.bin = "IMD5" header,
    //   LZ77, another U8 archive: arc/blyt/banner.brlyt (the panes), arc/anim/*.brlan, arc/timg/*.tpl
    public static class WiiBanner
    {
        public const int Width = 480, Height = 160;

        // the logo's part of the banner's 608 x 456, per game (the ID's first three letters): its middle and width (3:1)
        static (float X, float Y, float W) Window(string gameId) => (gameId.Length >= 3 ? gameId[..3] : "") switch
        {
            "RSB" => (2, 43, 828),
            "RM3" => (-6, 64, 636),
            "R3M" => (0, 72, 570),
            _ => (0, 64, 608),
        };

        // Width x Height RGBA, or null when it isn't a Wii banner
        public static byte[]? Decode(byte[] bnr, string gameId)
        {
            if (Part(bnr, "meta/banner.bin") is not { } files) return null;
            string? layout = files.Keys.FirstOrDefault(k => k.EndsWith("/banner.brlyt", StringComparison.OrdinalIgnoreCase));
            if (layout == null) return null;
            // the opening (banner_Start), not the loop after it; a banner with one animation has it all in that
            string? anim = files.Keys.Where(k => k.EndsWith(".brlan", StringComparison.OrdinalIgnoreCase))
                .OrderBy(k => k.Contains("Start", StringComparison.OrdinalIgnoreCase) ? 0 : k.Contains("Loop", StringComparison.OrdinalIgnoreCase) ? 2 : 1).FirstOrDefault();
            return Compose(files, files[layout], anim == null ? null : new Animation(files[anim]), Window(gameId));
        }

        // one of the pictures the banner's small icon is made of, by its file's name
        public static (byte[] Rgba, int W, int H)? IconPicture(byte[] bnr, string name)
        {
            if (Part(bnr, "meta/icon.bin") is not { } files) return null;
            byte[]? tpl = files.FirstOrDefault(f => f.Key.EndsWith("/" + name, StringComparison.OrdinalIgnoreCase)).Value;
            return tpl != null && Tpl(tpl) is Texture t ? (t.Rgba, t.W, t.H) : null;
        }

        // the files of one part of opening.bnr
        static Dictionary<string, byte[]>? Part(byte[] bnr, string part)
        {
            int u8 = -1;
            for (int i = 0; i + 4 <= Math.Min(bnr.Length, 0x1000) && u8 < 0; i += 0x20) if (Be32(bnr, i) == 0x55AA382D) u8 = i;
            if (u8 < 0 || !Archive(bnr.AsSpan(u8).ToArray()).TryGetValue(part, out byte[]? bin)) return null;
            return Archive(Unpack(Tag(bin, 0) == "IMD5" ? bin[0x20..] : bin));
        }

        static uint Be32(byte[] b, int at) => BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(at));
        static int I32(byte[] b, int at) => BinaryPrimitives.ReadInt32BigEndian(b.AsSpan(at));
        static int U16(byte[] b, int at) => BinaryPrimitives.ReadUInt16BigEndian(b.AsSpan(at));
        static float F32(byte[] b, int at) => BinaryPrimitives.ReadSingleBigEndian(b.AsSpan(at));
        static string Tag(byte[] b, int at) => Encoding.ASCII.GetString(b, at, 4);

        static string Name(byte[] b, int at, int most)
        {
            int n = 0;
            while (n < most && at + n < b.Length && b[at + n] != 0) n++;
            return Encoding.ASCII.GetString(b, at, n);
        }

        // a U8 archive's files by path
        static Dictionary<string, byte[]> Archive(byte[] b)
        {
            var files = new Dictionary<string, byte[]>(StringComparer.OrdinalIgnoreCase);
            if (b.Length < 0x20 || Be32(b, 0) != 0x55AA382D) return files;
            int root = I32(b, 4), count = I32(b, root + 8), names = root + count * 12;
            var dirs = new Stack<(int End, string Path)>();
            dirs.Push((count, ""));
            for (int i = 1; i < count; i++)
            {
                while (dirs.Count > 1 && i >= dirs.Peek().End) dirs.Pop();
                int node = root + i * 12, type = I32(b, node), at = I32(b, node + 4), size = I32(b, node + 8);
                string path = dirs.Peek().Path + Name(b, names + (type & 0xFFFFFF), 256);
                if (type >> 24 != 0) dirs.Push((size, path == "." ? "" : path + "/"));
                else files[path] = b.AsSpan(at, size).ToArray();
            }
            return files;
        }

        // LZ77 (type 0x10, with or without its "LZ77" tag); anything else as it is
        internal static byte[] Unpack(byte[] b)
        {
            int p = Tag(b, 0) == "LZ77" ? 4 : 0;
            if (b[p] != 0x10) return b;
            var o = new byte[b[p + 1] | b[p + 2] << 8 | b[p + 3] << 16];
            p += 4;
            for (int n = 0; n < o.Length;)
            {
                int flags = b[p++];
                for (int k = 0; k < 8 && n < o.Length; k++)
                {
                    if ((flags & 0x80 >> k) == 0) { o[n++] = b[p++]; continue; }
                    int v = b[p] << 8 | b[p + 1], from = n - (v & 0xFFF) - 1;
                    p += 2;
                    if (from < 0) throw new InvalidDataException("a banner's LZ77 data is damaged");
                    for (int c = (v >> 12) + 3; c > 0 && n < o.Length; c--) o[n++] = o[from++];
                }
            }
            return o;
        }

        // an animation's values at its end, by pane, what they move ("RLPA" place, "RLVC" colour, "RLVI" shown; "RLMC": by
        // material, its two colours) and which
        sealed class Animation
        {
            readonly Dictionary<(string, string, int), float> _last = new();

            public Animation(byte[] b)
            {
                int p = U16(b, 12);
                for (int s = U16(b, 14); s > 0; s--, p += I32(b, p + 4))
                {
                    if (Tag(b, p) != "pai1") continue;
                    int list = p + I32(b, p + 16);
                    for (int e = U16(b, p + 14) - 1; e >= 0; e--)
                    {
                        int q = p + I32(b, list + e * 4);
                        string pane = Name(b, q, 20);
                        for (int a = b[q + 20] - 1; a >= 0; a--)
                        {
                            int r = q + I32(b, q + 24 + a * 4);
                            for (int x = b[r + 4] - 1; x >= 0; x--)
                            {
                                int u = r + I32(b, r + 8 + x * 4), keys = U16(b, u + 4), at = u + I32(b, u + 8);
                                if (keys == 0) continue;
                                bool curve = b[u + 2] == 2; // (frame, value, slope); else (frame, whole number)
                                int last = at + (keys - 1) * (curve ? 12 : 8);
                                _last[(pane, Tag(b, r), b[u + 1])] = curve ? F32(b, last + 4) : U16(b, last + 4);
                            }
                        }
                    }
                }
            }

            public float Get(string pane, string tag, int which, float still) => _last.TryGetValue((pane, tag, which), out float v) ? v : still;
        }

        sealed record Texture(int W, int H, byte[] Rgba);
        sealed record Material(float[] Low, float[] High, int Texture, bool RepeatS, bool RepeatT);

        static byte[] Compose(Dictionary<string, byte[]> files, byte[] b, Animation? anim, (float X, float Y, float W) window)
        {
            var rgba = new byte[Width * Height * 4];
            for (int i = 3; i < rgba.Length; i += 4) rgba[i] = 255; // (the Wii menu's black behind it)
            var names = new List<string>();
            var materials = new List<Material>();
            var made = new Dictionary<int, Texture?>();
            HashSet<string> hidden = OtherLanguages(b);
            var parents = new Stack<(Matrix3x2 To, float Alpha)>();
            (Matrix3x2 To, float Alpha) pane = (new Matrix3x2(1, 0, 0, 1, 0, 0), 1);
            parents.Push(pane);
            int p = U16(b, 12);
            for (int s = U16(b, 14); s > 0; s--, p += I32(b, p + 4))
            {
                switch (Tag(b, p))
                {
                case "txl1":
                    for (int i = 0; i < U16(b, p + 8); i++) names.Add(Name(b, p + 12 + I32(b, p + 12 + i * 8), 128));
                    break;
                case "mat1":
                    for (int i = 0; i < U16(b, p + 8); i++)
                    {
                        int q = p + I32(b, p + 12 + i * 4), maps = I32(b, q + 60) & 15;
                        string material = Name(b, q, 20);
                        // a colour as the animation leaves it (Japan's logo is see-through until it fades in)
                        float[] Colour(int at, int first) => Enumerable.Range(0, 4).Select(c =>
                        {
                            float still = BinaryPrimitives.ReadInt16BigEndian(b.AsSpan(at + c * 2));
                            return (anim?.Get(material, "RLMC", first + c, still) ?? still) / 255f;
                        }).ToArray();
                        materials.Add(new Material(Colour(q + 20, 4), Colour(q + 28, 8), maps > 0 ? U16(b, q + 64) : -1, maps > 0 && b[q + 66] != 0, maps > 0 && b[q + 67] != 0));
                    }
                    break;
                case "pas1": parents.Push(pane); break;
                case "pae1": if (parents.Count > 1) parents.Pop(); break;
                case "pan1": case "bnd1": case "txt1": case "wnd1": case "pic1":
                {
                    string name = Name(b, p + 12, 16);
                    float V(int i) => anim?.Get(name, "RLPA", i, F32(b, p + 36 + i * 4)) ?? F32(b, p + 36 + i * 4); // move 3, turn 3, scale 2, size 2
                    float alpha = (anim?.Get(name, "RLVC", 16, b[p + 10]) ?? b[p + 10]) / 255f;
                    bool shown = (anim?.Get(name, "RLVI", 0, b[p + 8] & 1) ?? b[p + 8] & 1) > 0.5f && !hidden.Contains(name) && !Maker(name);
                    float turn = V(5) * MathF.PI / 180, sx = V(6) * MathF.Cos(V(4) * MathF.PI / 180), sy = V(7) * MathF.Cos(V(3) * MathF.PI / 180);
                    var own = new Matrix3x2(MathF.Cos(turn) * sx, MathF.Sin(turn) * sx, -MathF.Sin(turn) * sy, MathF.Cos(turn) * sy, V(0), V(1));
                    pane = (Then(own, parents.Peek().To), shown ? parents.Peek().Alpha * alpha : 0);
                    float w = V(8), h = V(9);
                    if (Tag(b, p) != "pic1" || pane.Alpha <= 0 || w <= 0 || h <= 0 || U16(b, p + 92) >= materials.Count) break;
                    Material m = materials[U16(b, p + 92)];
                    Texture? tex = null;
                    if (m.Texture >= 0 && m.Texture < names.Count && b[p + 94] > 0)
                    {
                        if (!made.TryGetValue(m.Texture, out tex))
                        {
                            byte[]? tpl = files.FirstOrDefault(f => f.Key.EndsWith("/" + names[m.Texture], StringComparison.OrdinalIgnoreCase)).Value;
                            made[m.Texture] = tex = tpl == null ? null : Tpl(tpl);
                        }
                        if (tex == null) break;
                    }
                    var corner = new float[16]; // left top, right top, left bottom, right bottom
                    for (int c = 0; c < 16; c++) corner[c] = (anim?.Get(name, "RLVC", c, b[p + 76 + c]) ?? b[p + 76 + c]) / 255f;
                    int origin = b[p + 9];
                    Picture(rgba, window, pane.To, pane.Alpha, -w * (origin % 3) / 2, h * (origin / 3) / 2, w, h, corner, m, tex,
                        tex == null ? null : Enumerable.Range(0, 8).Select(i => F32(b, p + 96 + i * 4)).ToArray());
                    break;
                }
                }
            }
            return rgba;
        }

        // the makers' marks round the logo: cut in half by the card's shape
        static bool Maker(string pane) => pane.Contains("nintendo", StringComparison.OrdinalIgnoreCase) || pane.Contains("dolby", StringComparison.OrdinalIgnoreCase)
            || pane.StartsWith("HAL", StringComparison.OrdinalIgnoreCase);

        // a multi-language banner has a group of panes a language ("ENG", "FRE"...): all but one language's
        static HashSet<string> OtherLanguages(byte[] b)
        {
            string[] codes = { "ENG", "JPN", "GER", "FRA", "FRE", "SPA", "ITA", "NED", "DUT" };
            var groups = new Dictionary<string, List<string>>();
            int p = U16(b, 12);
            for (int s = U16(b, 14); s > 0; s--, p += I32(b, p + 4))
            {
                if (Tag(b, p) != "grp1") continue;
                string name = Name(b, p + 8, 16);
                if (codes.Contains(name)) groups[name] = Enumerable.Range(0, U16(b, p + 24)).Select(i => Name(b, p + 28 + i * 16, 16)).ToList();
            }
            var hidden = new HashSet<string>(StringComparer.Ordinal);
            if (codes.FirstOrDefault(c => groups.TryGetValue(c, out var g) && g.Count > 0) is not string own) return hidden;
            foreach (var (code, panes) in groups) if (code != own) hidden.UnionWith(panes);
            hidden.ExceptWith(groups[own]);
            return hidden;
        }

        // row vectors: x' = x*A + y*C + E, y' = x*B + y*D + F
        readonly record struct Matrix3x2(float A, float B, float C, float D, float E, float F);
        static Matrix3x2 Then(Matrix3x2 a, Matrix3x2 b) => new(a.A * b.A + a.B * b.C, a.A * b.B + a.B * b.D, a.C * b.A + a.D * b.C, a.C * b.B + a.D * b.D,
            a.E * b.A + a.F * b.C + b.E, a.E * b.B + a.F * b.D + b.F);

        static void Picture(byte[] rgba, (float X, float Y, float W) window, Matrix3x2 to, float alpha, float left, float top, float w, float h,
            float[] corner, Material m, Texture? tex, float[]? uv)
        {
            float det = to.A * to.D - to.B * to.C, unit = window.W / Width;
            if (MathF.Abs(det) < 1e-9f) return;
            float Mix(ReadOnlySpan<float> v, int step, int i, float s, float t) =>
                (v[i] * (1 - s) + v[step + i] * s) * (1 - t) + (v[step * 2 + i] * (1 - s) + v[step * 3 + i] * s) * t;
            // each point the mean of what its square covers of the texture (Taps x Taps looks): the logos are drawn smaller than they are
            const int Taps = 3;
            Span<float> sum = stackalloc float[4], c = stackalloc float[4];
            for (int y = 0; y < Height; y++)
            {
                for (int x = 0; x < Width; x++)
                {
                    sum.Clear();
                    for (int tap = 0; tap < Taps * Taps; tap++)
                    {
                        float px = window.X + (x + (tap % Taps + 0.5f) / Taps - Width / 2f) * unit - to.E;
                        float py = window.Y - (y + (tap / Taps + 0.5f) / Taps - Height / 2f) * unit - to.F;
                        float s = ((px * to.D - py * to.C) / det - left) / w, t = (top - (py * to.A - px * to.B) / det) / h;
                        if (s < 0 || s >= 1 || t < 0 || t >= 1) continue;
                        for (int i = 0; i < 4; i++) c[i] = Mix(corner, 4, i, s, t);
                        if (tex != null)
                        {
                            int tx = Texel(Mix(uv, 2, 0, s, t), tex.W, m.RepeatS), ty = Texel(Mix(uv, 2, 1, s, t), tex.H, m.RepeatT), o = (ty * tex.W + tx) * 4;
                            for (int i = 0; i < 4; i++)
                            {
                                float v = tex.Rgba[o + i] / 255f;
                                c[i] *= Math.Clamp(m.Low[i] * (1 - v) + m.High[i] * v, 0, 1);
                            }
                        }
                        for (int i = 0; i < 3; i++) sum[i] += c[i] * c[3];
                        sum[3] += c[3];
                    }
                    if (sum[3] <= 0) continue;
                    int at = (y * Width + x) * 4;
                    float over = alpha / (Taps * Taps);
                    for (int i = 0; i < 3; i++) rgba[at + i] = (byte)Math.Clamp(rgba[at + i] * (1 - sum[3] * over) + sum[i] * over * 255 + 0.5f, 0, 255);
                }
            }
        }

        static int Texel(float v, int size, bool repeat)
        {
            if (repeat) v -= MathF.Floor(v);
            return Math.Clamp((int)(v * size), 0, size - 1);
        }

        // a TPL's first picture
        static Texture? Tpl(byte[] b)
        {
            int entry = I32(b, 8), head = I32(b, entry), palette = I32(b, entry + 4);
            int h = U16(b, head), w = U16(b, head + 2), format = I32(b, head + 4), at = I32(b, head + 8);
            if (format != BrawlPixels.C8)
            {
                if (!BrawlPixels.CanDecode(format)) return null;
                byte[] rgba = BrawlPixels.Decode(b.AsSpan(at), format, w, h);
                if (BrawlPixels.IntensityOnly(format)) for (int i = 0; i < rgba.Length; i += 4) rgba[i + 3] = rgba[i];
                return new Texture(w, h, rgba);
            }
            // 8 x 4 tiles of palette numbers; the palette read as a picture one row high
            if (palette == 0) return null;
            int count = U16(b, palette), kind = I32(b, palette + 4), colours = I32(b, palette + 8), four = (count + 3) / 4 * 4;
            var pal = new byte[four / 4 * 32];
            for (int i = 0; i < count; i++) // (each run of 4 is a 4 x 4 tile's first row)
            {
                pal[i / 4 * 32 + i % 4 * 2] = b[colours + i * 2];
                pal[i / 4 * 32 + i % 4 * 2 + 1] = b[colours + i * 2 + 1];
            }
            byte[] look = BrawlPixels.Decode(pal, kind == 0 ? BrawlPixels.IA8 : kind == 1 ? BrawlPixels.RGB565 : BrawlPixels.RGB5A3, four, 4);
            var px = new byte[w * h * 4];
            for (int ty = 0; ty < h; ty += 4)
                for (int tx = 0; tx < w; tx += 8)
                    for (int i = 0; i < 32; i++, at++)
                    {
                        int x = tx + i % 8, y = ty + i / 8;
                        if (x < w && y < h && b[at] < count) Array.Copy(look, b[at] * 4, px, (y * w + x) * 4, 4);
                    }
            return new Texture(w, h, px);
        }
    }
}
