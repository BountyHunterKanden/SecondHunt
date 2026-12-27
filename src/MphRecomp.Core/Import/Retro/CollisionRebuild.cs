using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MphRecomp.Import.Retro
{
    // An Echoes room's collision as the USA disc has it, rebuilt from a later disc's copy (all-region import,
    // owner 12-11 "yes allow both": a table of references into the later disc's own room, triangle order and
    // flags, plus Spires' few small offsets). Japan, Trilogy and Europe ship a re-cut Sidehopper Station and Spires; the
    // table turns their collision into the USA one, bit for bit, so every disc makes the same map (matches + replays).
    //
    //   recipes/rebuilds/mp2/collision.json (two folders deep, so RecipeStore and the editions skip it):
    //   { "<arena key>": { "from": [ later sha1, ... ], "usa": sha1, "order": "0-182 +3 185-215 ...", "added": [
    //       { "flags": "0000000080000005", "corners": [ "c12", "g5203", "x:c335.x~1 y:c249.y z:c249.z" ] } ] } }
    //
    // order: the USA triangles in turn, each a later-disc triangle index ("a-b" for a run) or "+n" = the next n "added"
    // ones. A corner is a later collision vertex ("c<i>"), a later render-mesh vertex ("g<i>"), or one reference per
    // axis: "<c|g><i>.<x|y|z>", then "~<n>" moves it n float steps (raw bit pattern), "+<hex>" adds the float with that
    // bit pattern. No coordinates are stored. Collision hashes (Hash) cover every triangle's corners and flags in order.
    public static class CollisionRebuild
    {
        public const string Folder = "rebuilds", File = "collision.json";
        public static string? RecipesDir;   // the repo's recipes folder on PC (ImportService sets it); else built in

        public sealed class Added
        {
            public ulong Flags;
            public string[] Corners = Array.Empty<string>();
        }

        public sealed class Table
        {
            public string[] From = Array.Empty<string>();
            public string Usa = "";
            public string Order = "";
            public List<Added> Added = new();
        }

        public static string Hash(Mrea.Collision c)
        {
            var b = new byte[c.TriangleCount * 44];
            for (int t = 0; t < c.TriangleCount; t++)
            {
                int o = t * 44;
                for (int k = 0; k < 3; k++)
                {
                    int i = c.Triangles[3 * t + k];
                    for (int a = 0; a < 3; a++) BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(o + 12 * k + 4 * a), BitConverter.SingleToInt32Bits(c.Vertices[3 * i + a]));
                }
                BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(o + 36), c.TriangleFlags[t]);
            }
            return Convert.ToHexString(SHA1.HashData(b)).ToLowerInvariant();
        }

        // the USA collision for this arena when the room's collision is a later disc's that the table knows, else null
        public static Mrea.Collision? ToUsa(string arenaKey, Mrea.Collision later, Func<float[]> geometry, Action<string>? log = null)
        {
            if (!Load().TryGetValue(arenaKey, out Table? tab)) return null;
            string h = Hash(later);
            if (h == tab.Usa || !tab.From.Contains(h)) return null;
            Mrea.Collision usa = Apply(tab, later, geometry());
            if (Hash(usa) != tab.Usa) throw new InvalidDataException($"{arenaKey}: the USA collision rebuild did not come out the same");
            log?.Invoke($"{arenaKey}: collision rebuilt as the USA disc's ({later.TriangleCount} -> {usa.TriangleCount} triangles)");
            return usa;
        }

        public static Mrea.Collision Apply(Table tab, Mrea.Collision later, float[] geo)
        {
            var verts = new List<float>();
            var flags = new List<ulong>();
            int next = 0;
            foreach (string tok in tab.Order.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (tok[0] == '+')
                {
                    int n = Int(tok.Substring(1));
                    for (int q = 0; q < n; q++)
                    {
                        Added a = tab.Added[next++];
                        foreach (string c in a.Corners) Corner(c, later, geo, verts);
                        flags.Add(a.Flags);
                    }
                    continue;
                }
                int dash = tok.IndexOf('-');
                int lo = Int(dash < 0 ? tok : tok.Substring(0, dash)), hi = dash < 0 ? lo : Int(tok.Substring(dash + 1));
                for (int t = lo; t <= hi; t++)
                {
                    for (int k = 0; k < 3; k++)
                    {
                        int i = later.Triangles[3 * t + k];
                        verts.Add(later.Vertices[3 * i]); verts.Add(later.Vertices[3 * i + 1]); verts.Add(later.Vertices[3 * i + 2]);
                    }
                    flags.Add(later.TriangleFlags[t]);
                }
            }
            if (next != tab.Added.Count) throw new InvalidDataException("collision rebuild: order does not use every added triangle");
            return new Mrea.Collision { Vertices = verts.ToArray(), Triangles = Enumerable.Range(0, verts.Count / 3).ToArray(), TriangleFlags = flags.ToArray() };
        }

        static int Int(string s) => int.Parse(s, NumberStyles.None, CultureInfo.InvariantCulture);

        static void Corner(string spec, Mrea.Collision later, float[] geo, List<float> verts)
        {
            if (!spec.Contains(' '))
            {
                float[] src = spec[0] == 'c' ? later.Vertices : spec[0] == 'g' ? geo : throw new InvalidDataException("collision rebuild: bad corner " + spec);
                int i = Int(spec.Substring(1));
                verts.Add(src[3 * i]); verts.Add(src[3 * i + 1]); verts.Add(src[3 * i + 2]);
                return;
            }
            string[] axes = spec.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (axes.Length != 3) throw new InvalidDataException("collision rebuild: bad corner " + spec);
            for (int a = 0; a < 3; a++)
            {
                if (axes[a].Length < 2 || axes[a][0] != "xyz"[a] || axes[a][1] != ':') throw new InvalidDataException("collision rebuild: bad corner " + spec);
                verts.Add(Component(axes[a].Substring(2), later, geo));
            }
        }

        // "<c|g><i>.<x|y|z>[~<n>][+<hex>]"
        static float Component(string s, Mrea.Collision later, float[] geo)
        {
            float[] src = s[0] == 'c' ? later.Vertices : s[0] == 'g' ? geo : throw new InvalidDataException("collision rebuild: bad value " + s);
            int dot = s.IndexOf('.');
            int i = Int(s.Substring(1, dot - 1));
            int axis = "xyz".IndexOf(s[dot + 1]);
            if (axis < 0) throw new InvalidDataException("collision rebuild: bad value " + s);
            float v = src[3 * i + axis];
            int p = dot + 2;
            if (p < s.Length && s[p] == '~')
            {
                int e = s.IndexOf('+', p);
                if (e < 0) e = s.Length;
                v = BitConverter.Int32BitsToSingle(BitConverter.SingleToInt32Bits(v) + int.Parse(s.Substring(p + 1, e - p - 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture));
                p = e;
            }
            if (p < s.Length && s[p] == '+')
                v = (float)(v + BitConverter.Int32BitsToSingle(int.Parse(s.Substring(p + 1), NumberStyles.HexNumber, CultureInfo.InvariantCulture)));
            return v;
        }

        // ---- the table file ----

        static Dictionary<string, Table>? _loaded;
        static string? _loadedFrom;

        public static Dictionary<string, Table> Load()
        {
            string? dir = RecipesDir;
            if (_loaded != null && _loadedFrom == dir) return _loaded;
            string? text = null;
            string path = dir == null ? "" : Path.Combine(dir, Folder, "mp2", File);
            if (dir != null && System.IO.File.Exists(path)) text = System.IO.File.ReadAllText(path);
            else if (dir == null)
            {
                Assembly asm = typeof(CollisionRebuild).Assembly;
                string? res = asm.GetManifestResourceNames().FirstOrDefault(n => n.Replace('\\', '/') == $"recipes/{Folder}/mp2/{File}");
                if (res != null)
                {
                    using Stream st = asm.GetManifestResourceStream(res)!;
                    using var rd = new StreamReader(st, Encoding.UTF8);
                    text = rd.ReadToEnd();
                }
            }
            _loaded = text == null ? new Dictionary<string, Table>() : Parse(text);
            _loadedFrom = dir;
            return _loaded;
        }

        public static Dictionary<string, Table> Parse(string text)
        {
            var d = new Dictionary<string, Table>(StringComparer.Ordinal);
            using JsonDocument doc = JsonDocument.Parse(text);
            foreach (JsonProperty p in doc.RootElement.EnumerateObject())
            {
                var t = new Table
                {
                    From = p.Value.GetProperty("from").EnumerateArray().Select(x => x.GetString() ?? "").ToArray(),
                    Usa = p.Value.GetProperty("usa").GetString() ?? "",
                    Order = p.Value.GetProperty("order").GetString() ?? "",
                };
                foreach (JsonElement a in p.Value.GetProperty("added").EnumerateArray())
                    t.Added.Add(new Added
                    {
                        Flags = ulong.Parse(a.GetProperty("flags").GetString() ?? "0", NumberStyles.HexNumber, CultureInfo.InvariantCulture),
                        Corners = a.GetProperty("corners").EnumerateArray().Select(x => x.GetString() ?? "").ToArray(),
                    });
                d[p.Name] = t;
            }
            return d;
        }

        public static string Write(IEnumerable<(string Key, Table T)> tables)
        {
            var sb = new StringBuilder("{\n");
            sb.Append(string.Join(",\n", tables.OrderBy(x => x.Key, StringComparer.Ordinal).Select(x =>
                $"  \"{x.Key}\": {{\n    \"from\": [ {string.Join(", ", x.T.From.Select(f => $"\"{f}\""))} ],\n    \"usa\": \"{x.T.Usa}\",\n" +
                $"    \"order\": \"{x.T.Order}\",\n    \"added\": [\n" +
                string.Join(",\n", x.T.Added.Select(a => $"      {{ \"flags\": \"{a.Flags:x16}\", \"corners\": [ {string.Join(", ", a.Corners.Select(c => $"\"{c}\""))} ] }}")) +
                "\n    ]\n  }")));
            sb.Append("\n}\n");
            return sb.ToString();
        }

        // ---- making a table (Tools: -importeditions rebuilds) ----

        public static Table Make(Mrea.Collision usa, Mrea.Collision later, float[] geo)
        {
            static string Key(Mrea.Collision c, int t)
            {
                var sb = new StringBuilder();
                for (int k = 0; k < 3; k++)
                {
                    int i = c.Triangles[3 * t + k];
                    for (int a = 0; a < 3; a++) sb.Append(BitConverter.SingleToInt32Bits(c.Vertices[3 * i + a])).Append(',');
                }
                return sb.Append(c.TriangleFlags[t]).ToString();
            }
            var laterTris = new Dictionary<string, Queue<int>>();
            for (int t = 0; t < later.TriangleCount; t++)
            {
                string k = Key(later, t);
                if (!laterTris.TryGetValue(k, out var q)) laterTris[k] = q = new Queue<int>();
                q.Enqueue(t);
            }
            // value pools: a point or one float -> its first place in the later room (collision first, then render mesh)
            static string PK(float[] v, int i) => $"{BitConverter.SingleToInt32Bits(v[3 * i])},{BitConverter.SingleToInt32Bits(v[3 * i + 1])},{BitConverter.SingleToInt32Bits(v[3 * i + 2])}";
            var points = new Dictionary<string, string>();
            for (int i = 0; i < later.Vertices.Length / 3; i++) points.TryAdd(PK(later.Vertices, i), "c" + i);
            for (int i = 0; i < geo.Length / 3; i++) points.TryAdd(PK(geo, i), "g" + i);
            var values = new Dictionary<int, string>[3];
            for (int a = 0; a < 3; a++)
            {
                values[a] = new Dictionary<int, string>();
                for (int i = 0; i < later.Vertices.Length / 3; i++) values[a].TryAdd(BitConverter.SingleToInt32Bits(later.Vertices[3 * i + a]), $"c{i}.{"xyz"[a]}");
                for (int i = 0; i < geo.Length / 3; i++) values[a].TryAdd(BitConverter.SingleToInt32Bits(geo[3 * i + a]), $"g{i}.{"xyz"[a]}");
            }
            var any = new Dictionary<int, string>();
            for (int a = 0; a < 3; a++) foreach (var kv in values[a]) any.TryAdd(kv.Key, kv.Value);

            string Value(float f, int axis, int usaIndex)
            {
                int bits = BitConverter.SingleToInt32Bits(f);
                if (values[axis].TryGetValue(bits, out string? r) || any.TryGetValue(bits, out r)) return r;
                for (int n = 1; n <= 2; n++)
                    foreach (int s in new[] { -n, n })
                        if (values[axis].TryGetValue(bits - s, out r)) return r + "~" + s.ToString(CultureInfo.InvariantCulture);
                // an offset from the later room's vertex at the same index (Spires' moved pillar corners), else the nearest
                int bi = usaIndex < later.Vertices.Length / 3 ? usaIndex : 0;
                for (int pass = 0; pass < 2; pass++)
                {
                    if (pass == 1)
                    {
                        double best = double.MaxValue;
                        for (int i = 0; i < later.Vertices.Length / 3; i++)
                        {
                            double d = Math.Abs(later.Vertices[3 * i + axis] - f);
                            if (d < best) { best = d; bi = i; }
                        }
                    }
                    float b = later.Vertices[3 * bi + axis];
                    float add = f - b;
                    if (BitConverter.SingleToInt32Bits((float)(b + add)) == bits)
                        return $"c{bi}.{"xyz"[axis]}+{BitConverter.SingleToInt32Bits(add):x8}";
                }
                throw new InvalidDataException($"collision rebuild: no reference for {f:R}");
            }

            var tab = new Table { Usa = Hash(usa), From = new[] { Hash(later) } };
            var order = new List<string>();
            int runLo = -1, runHi = -1, adds = 0;
            void Flush()
            {
                if (runLo >= 0) order.Add(runLo == runHi ? runLo.ToString(CultureInfo.InvariantCulture) : $"{runLo}-{runHi}");
                if (adds > 0) order.Add("+" + adds.ToString(CultureInfo.InvariantCulture));
                runLo = runHi = -1; adds = 0;
            }
            for (int t = 0; t < usa.TriangleCount; t++)
            {
                if (laterTris.TryGetValue(Key(usa, t), out var q) && q.Count > 0)
                {
                    int lt = q.Dequeue();
                    if (adds > 0 || runLo < 0 || lt != runHi + 1) { Flush(); runLo = lt; }
                    runHi = lt;
                    continue;
                }
                if (runLo >= 0) Flush();
                var corners = new string[3];
                for (int k = 0; k < 3; k++)
                {
                    int i = usa.Triangles[3 * t + k];
                    if (points.TryGetValue(PK(usa.Vertices, i), out string? p)) { corners[k] = p; continue; }
                    corners[k] = string.Join(" ", Enumerable.Range(0, 3).Select(a => $"{"xyz"[a]}:{Value(usa.Vertices[3 * i + a], a, i)}"));
                }
                tab.Added.Add(new Added { Flags = usa.TriangleFlags[t], Corners = corners });
                adds++;
            }
            Flush();
            tab.Order = string.Join(" ", order);
            return tab;
        }
    }
}
