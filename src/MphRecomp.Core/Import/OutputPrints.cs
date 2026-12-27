using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MphRecomp.Import
{
    // Output prints (owner 2026-12-11: "all discs should produce the exact same results"; maps and hunters must come out the
    // same from every disc): the canonical import's (the USA 1.0 disc's; Prime 3: Trilogy USA) fingerprint of every map and
    // hunter item, shipped beside the recipes. After making such an item ImportService prints what it wrote and compares:
    // an item made from another disc (an edition) that came out different is refused, so a map or hunter is the USA one on
    // every device or not there at all. A print holds hashes only, never game data (docs/IMPORT_PIPELINE.md section 3).
    //   recipes/prints/<game>/outputs.json (two folders deep, so RecipeStore and the editions skip it):
    //   { "<item id>": { "stamp": "<recipe SHA-1>:<importer version>", "files": <count>, "print": "<SHA-1>" }, ... }
    // A print counts only at its stamp: once a recipe or its importer changes, the item's print is stale and isn't checked
    // until Tools `-importeditions prints --write` makes it again (`-importeditions prints` fails on stale prints).
    // And only on the platform that made it ("made", e.g. windows-x64): the importer's float maths (sin, cos, pow from each
    // system's own maths library) differs in last bits between Windows, Linux and Android (e.g.
    // Windows vs Linux arena.bin and Main Gyro Chamber collision), so elsewhere a print is logged, never used to refuse.
    // "also": [ "<SHA-1>" ] (optional): the print of a version other discs make that the owner accepted beside the USA one
    // (2026-12-25: Samus's Echoes Varia left arm, which Retro re-modelled for every later disc). Exactly that print passes.
    // The editions' source hashes (CheckSources) pin every input file on every device; the print is the second net.
    public sealed class OutputPrints
    {
        public sealed record Entry(string Stamp, int Files, string Print, string Made = "")
        {
            public string[] Also { get; init; } = Array.Empty<string>();   // other discs' accepted versions
            public bool Accepts(string print) => print == Print || Also.Contains(print);
        }

        // this process's platform, as prints name it: windows-x64, linux-x64, android-arm64, ...
        public static string Platform => (OperatingSystem.IsAndroid() ? "android" : OperatingSystem.IsWindows() ? "windows"
            : OperatingSystem.IsLinux() ? "linux" : OperatingSystem.IsMacOS() ? "macos" : "other") + "-"
            + System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();

        // text files are printed with \n line ends (Windows writes \r\n), so a print doesn't hang on how a system ends lines
        static readonly string[] TextExtensions = { ".json", ".txt", ".cfg", ".tsv", ".csv", ".view" };

        public readonly Dictionary<string, Entry> Items = new(StringComparer.Ordinal);

        // the item kinds printed: the maps and the hunters (their models, bodies and arm cannons)
        public static readonly string[] Kinds = { "arenas", "hd", "bodies", "guns" };

        public const string Folder = "prints", File = "outputs.json";

        // the print of what an import wrote into a folder: SHA-1 over "<path>\t<file SHA-1>\n" for every file under it,
        // paths relative with '/', in ordinal order
        public static (string Print, int Files) Of(string dir)
        {
            var sb = new StringBuilder();
            List<(string Path, string Sha1)> files = FileHashes(dir);
            foreach ((string f, string sha1) in files) sb.Append(f).Append('\t').Append(sha1).Append('\n');
            return (Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(sb.ToString()))).ToLowerInvariant(), files.Count);
        }

        // each file the print covers, with its SHA-1 as the print takes it (text with LF line ends): the log lists these
        // where a print differs, so another platform's output can be compared file by file (-importeditions prints --files)
        public static List<(string Path, string Sha1)> FileHashes(string dir)
        {
            var list = new List<(string, string)>();
            string[] files = Directory.GetFiles(dir, "*", SearchOption.AllDirectories)
                .Select(f => Path.GetRelativePath(dir, f).Replace('\\', '/')).OrderBy(f => f, StringComparer.Ordinal).ToArray();
            foreach (string f in files)
            {
                byte[] b = System.IO.File.ReadAllBytes(Path.Combine(dir, f));
                if (TextExtensions.Contains(Path.GetExtension(f).ToLowerInvariant())) b = Lf(b);
                list.Add((f, Convert.ToHexString(SHA1.HashData(b)).ToLowerInvariant()));
            }
            return list;
        }

        static byte[] Lf(byte[] b)
        {
            if (Array.IndexOf(b, (byte)'\r') < 0) return b;
            var o = new List<byte>(b.Length);
            for (int i = 0; i < b.Length; i++) if (!(b[i] == '\r' && i + 1 < b.Length && b[i + 1] == '\n')) o.Add(b[i]);
            return o.ToArray();
        }

        // the print to check this item against here: one made at this stamp on this platform, else null
        public Entry? For(string itemId, string stamp) =>
            Items.TryGetValue(itemId, out Entry? e) && e.Stamp == stamp && e.Made == Platform ? e : null;

        // null when the folder matches the shipped print or there is no print at this stamp to check here; else why not
        public string? Check(string itemId, string stamp, string print, int files)
        {
            if (For(itemId, stamp) is not Entry e) return null;
            return e.Accepts(print) ? null : $"{files} files, print {print[..8]}; the USA disc's: {e.Files} files, print {e.Print[..8]}";
        }

        public static OutputPrints Parse(string text)
        {
            var p = new OutputPrints();
            using JsonDocument doc = JsonDocument.Parse(text);
            foreach (JsonProperty it in doc.RootElement.EnumerateObject())
            {
                p.Items[it.Name] = new Entry(it.Value.GetProperty("stamp").GetString() ?? "", it.Value.GetProperty("files").GetInt32(),
                    it.Value.GetProperty("print").GetString() ?? "", it.Value.TryGetProperty("made", out JsonElement m) ? m.GetString() ?? "" : "")
                {
                    Also = it.Value.TryGetProperty("also", out JsonElement also) ? also.EnumerateArray().Select(a => a.GetString() ?? "").ToArray() : Array.Empty<string>(),
                };
            }
            return p;
        }

        public static string Write(IEnumerable<(string Id, Entry E)> items)
        {
            var sb = new StringBuilder("{\n");
            sb.Append(String.Join(",\n", items.OrderBy(i => i.Id, StringComparer.Ordinal)
                .Select(i => $"  \"{i.Id}\": {{ \"stamp\": \"{i.E.Stamp}\", \"files\": {i.E.Files}, \"print\": \"{i.E.Print}\", \"made\": \"{i.E.Made}\"{Also(i.E)} }}")));
            sb.Append("\n}\n");
            return sb.ToString();
        }

        static string Also(Entry e) => e.Also.Length == 0 ? "" : $", \"also\": [ {String.Join(", ", e.Also.Select(a => $"\"{a}\""))} ]";

        // every game's prints, from the repo's recipes folder (PC) or built into this library
        public static OutputPrints Load(string recipesOrigin)
        {
            var all = new OutputPrints();
            void Add(string text)
            {
                foreach ((string id, Entry e) in Parse(text).Items) all.Items[id] = e;
            }
            string dir = Path.Combine(recipesOrigin, Folder);
            if (Directory.Exists(recipesOrigin))
            {
                if (Directory.Exists(dir))
                {
                    foreach (string f in Directory.GetFiles(dir, File, SearchOption.AllDirectories).OrderBy(f => f, StringComparer.Ordinal)) Add(System.IO.File.ReadAllText(f));
                }
                return all;
            }
            Assembly asm = typeof(OutputPrints).Assembly;
            foreach (string res in asm.GetManifestResourceNames().OrderBy(n => n, StringComparer.Ordinal))
            {
                string n = res.Replace('\\', '/');
                if (!n.StartsWith("recipes/" + Folder + "/", StringComparison.Ordinal) || !n.EndsWith("/" + File, StringComparison.Ordinal)) continue;
                using Stream st = asm.GetManifestResourceStream(res)!;
                using var rd = new StreamReader(st, Encoding.UTF8);
                Add(rd.ReadToEnd());
            }
            return all;
        }
    }
}
