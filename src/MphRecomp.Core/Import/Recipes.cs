using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MphRecomp.Import
{
    // A ship-safe import recipe: recipes/<kind>/<Name>.json in the repo (embedded in this library, so the app carries
    // them). Only ids, names, parameters and the hash of the source file it was authored against -- never game data
    // (docs/IMPORT_PIPELINE.md section 3). Every recipe names its game ("game": "mp1"); the rest is the kind's own.
    public sealed class ImportRecipe
    {
        public string Kind = "";   // "guns" -- also the output folder under the import root
        public string Name = "";   // "MP1PowerSuit" -- the item's own folder
        public string Game = "";   // "mp1", "mp2"
        public string Text = "";
        public string Sha1 = "";   // of the recipe text: an edited recipe makes its earlier output stale
        public JsonElement Root;

        public string Id => Kind + "/" + Name;

        // an import stamped with this hash is up to date: today's, or an earlier one whose recipe text differs only where
        // the import doesn't read (SameImport)
        public bool IsCurrent(string? stamped) => stamped != null && (stamped == Sha1 || SameImport.TryGetValue(Sha1, out string? was) && stamped == was);

        // recipe hash now -> the hash of the earlier text that makes the same import. 0.6.0-beta was built from six arena
        // recipes whose notes still held session tags, taken out before 0.6.1-beta was built from the published source
        // (notes only, nothing an importer reads): 0.6.1 called those arenas stale and a public build hid them until
        // they were imported again (owner 12-08). Keyed by today's hash, so an entry stops counting when its recipe changes.
        static readonly Dictionary<string, string> SameImport = new(StringComparer.Ordinal)
        {
            ["989b66b26027ad0b6601d099baecbc7f39877c1c"] = "cecd09eab5478729e4fddf17e8caa371bd7e3cd3", // M02_Spires
            ["8f500e5df5d2493449769fdd62528b7b6ddea6f3"] = "e08ed296679f620d3c26f8354a507dda42834050", // M07_MiningPlaza
            ["0ccad79c2491732c075c68189f88d82642385596"] = "b0717a7e88820012f52c4bd97f52b3cb1b8223ad", // M08_MainGyroChamber
            ["b0b1b3f7b809bd8b80255f1ec2809aa98652b52c"] = "2dbe3f78abbdcb44ec29ccf524cf7782eac72d8b", // P1_MainQuarry
            ["971bad6654f28a1c6ba58291591b8fd80bffd5cd"] = "a9a3498544a0814ca7d88b3a9588eeff0d53ab56", // P1_MonitorStation
            ["b9594a2c38e3e8a3b392c6d4cd698856a8c4b0ae"] = "ecdd9605540ea6ec42acdb40dccb8dd37c0925ac", // P1_PhendranaShorelines
        };

        public string Str(string key) => Root.GetProperty(key).GetString() ?? throw new InvalidDataException($"{Id}: {key} is null");
        public string? OptStr(string key) => Root.TryGetProperty(key, out JsonElement e) && e.ValueKind == JsonValueKind.String ? e.GetString() : null;
        public int Int(string key, int def = 0) => Root.TryGetProperty(key, out JsonElement e) ? e.GetInt32() : def;
        public bool Bool(string key, bool def = false) => Root.TryGetProperty(key, out JsonElement e) ? e.GetBoolean() : def;
        public uint Hex(string key) => UInt32.Parse(Str(key), System.Globalization.NumberStyles.HexNumber);

        public int[] Ints(string key)
        {
            if (!Root.TryGetProperty(key, out JsonElement e)) return Array.Empty<int>();
            var l = new List<int>();
            foreach (JsonElement x in e.EnumerateArray()) l.Add(x.GetInt32());
            return l.ToArray();
        }

        public static ImportRecipe Parse(string kind, string name, string text)
        {
            using var doc = JsonDocument.Parse(text);
            var r = new ImportRecipe
            {
                Kind = kind, Name = name, Text = text, Root = doc.RootElement.Clone(),
                // line endings don't count: a CRLF checkout (git autocrlf) must not make every import stale (2026-10-11)
                Sha1 = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(text.Replace("\r\n", "\n")))).ToLowerInvariant(),
            };
            r.Game = r.Str("game");
            // an arena's shipped "bots can stand here" marks are part of its import (ArenaNav): folded into the SHA-1 when
            // there are any, so the import shows stale (BotMarks.StampRecipe; no marks = the text's own SHA-1)
            if (kind == "arenas") r.Sha1 = MphRecomp.Arenas.BotMarks.StampRecipe(name, r.Sha1);
            return r;
        }
    }

    public sealed class RecipeStore
    {
        public readonly List<ImportRecipe> All = new();
        public string Origin = "";

        public IEnumerable<ImportRecipe> ForGame(string game)
        {
            foreach (ImportRecipe r in All)
            {
                if (r.Game == game) yield return r;
            }
        }

        // recipes/<kind>/<Name>.json under a directory (the repo's, on the PC)
        public static RecipeStore FromDirectory(string dir)
        {
            var s = new RecipeStore { Origin = dir };
            foreach (string kindDir in Directory.GetDirectories(dir))
            {
                string kind = Path.GetFileName(kindDir);
                string[] files = Directory.GetFiles(kindDir, "*.json");
                Array.Sort(files, StringComparer.Ordinal);
                foreach (string f in files)
                {
                    s.All.Add(ImportRecipe.Parse(kind, Path.GetFileNameWithoutExtension(f), File.ReadAllText(f)));
                }
            }
            return s;
        }

        // the recipes built into this library (EmbeddedResource "recipes/<kind>/<Name>.json")
        public static RecipeStore Embedded()
        {
            var s = new RecipeStore { Origin = "embedded" };
            Assembly asm = typeof(RecipeStore).Assembly;
            string[] names = asm.GetManifestResourceNames();
            Array.Sort(names, StringComparer.Ordinal);
            foreach (string res in names)
            {
                string n = res.Replace('\\', '/');
                if (!n.StartsWith("recipes/", StringComparison.Ordinal) || !n.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) continue;
                string[] parts = n["recipes/".Length..].Split('/');
                if (parts.Length != 2) continue;
                using Stream st = asm.GetManifestResourceStream(res)!;
                using var rd = new StreamReader(st, Encoding.UTF8);
                s.All.Add(ImportRecipe.Parse(parts[0], Path.GetFileNameWithoutExtension(parts[1]), rd.ReadToEnd()));
            }
            return s;
        }
    }
}
