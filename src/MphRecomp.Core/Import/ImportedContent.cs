using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using MphRecomp.Config;

namespace MphRecomp.Import
{
    // Whether an item folder under the import root (<root>/<kind>/<name>/: hd, guns, bodies, arenas, music) may be used.
    // Every reader of those folders asks here instead of only checking that the folder exists (ship-safe audit
    // 2026-10-10, docs/SHIP_SAFE_AUDIT_2026-10-10.md; MR1 V1, docs/MULTIPLAYER_RELIABILITY.md section 2):
    //   - a recipe item: usable when <root>/import/<game>.json records it complete, made from today's recipe by today's
    //     importer (ImporterVersions); a stale one is not used until it's imported again (owner decision D3), except one a
    //     released version made that still works (ImportRecipe.StillPlays); an import that failed over a working one
    //     leaves that one in use ("keptRecipeSha1", ImportService.WriteState);
    //   - public builds (RecompSettings.PublicBuild) use nothing else: no folder the in-app importer didn't make (owner
    //     2026-10-10: no Brawl trophies, rig work folders, hand-made rigs or other hand-dropped models in a public build);
    //   - dev builds also use folders with no import record (models pushed to a test device by hand, the Brawl trophies).
    public static class ImportedContent
    {
        // the built-in recipes by kind and name (the first of a name, as they're listed)
        static readonly Lazy<Dictionary<(string Kind, string Name), ImportRecipe>> Store = new(() =>
        {
            var by = new Dictionary<(string, string), ImportRecipe>();
            foreach (ImportRecipe r in RecipeStore.Embedded().All) by.TryAdd((r.Kind, r.Name.ToUpperInvariant()), r);
            return by;
        });

        // the recipes read now, on the caller's thread (a worker's, at launch): the menus' first lists wait for them
        public static void WarmUp() => _ = Store.Value;

        static readonly Dictionary<string, (DateTime Time, Dictionary<string, (string Status, string Sha1, int Importer)> Items)> States = new();
        static readonly object Gate = new();

        // While one of these is open on a thread, that thread's checks look at each folder and each game's import record
        // once: the front end builds its song pages with thousands of checks, two looks at the disk each (Android's shared
        // storage is slow at those). Open it only around work that must see one state anyway
        public static IDisposable OneLook()
        {
            var look = new Look(_look);
            _look = look;
            return look;
        }

        [ThreadStatic] static Look? _look;

        sealed class Look(Look? before) : IDisposable
        {
            readonly Dictionary<string, (HashSet<string> Exact, HashSet<string> AnyCase)?> _folders = new(StringComparer.Ordinal);
            public readonly Dictionary<string, Dictionary<string, (string Status, string Sha1, int Importer)>> States = new(StringComparer.Ordinal);

            public bool Exists(string folder, string name)
            {
                if (name.AsSpan().IndexOfAny('/', '\\') >= 0 || name is "." or "..") return Directory.Exists(Path.Combine(folder, name));
                if (!_folders.TryGetValue(folder, out var names))
                {
                    try
                    {
                        var exact = new HashSet<string>(StringComparer.Ordinal);
                        foreach (string dir in Directory.EnumerateDirectories(folder)) exact.Add(Path.GetFileName(dir));
                        names = (exact, new HashSet<string>(exact, StringComparer.OrdinalIgnoreCase));
                    }
                    catch (DirectoryNotFoundException)
                    {
                        names = (new HashSet<string>(), new HashSet<string>());
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        names = null; // (can't be listed: asked one by one)
                    }
                    _folders[folder] = names;
                }
                if (names is not { } n) return Directory.Exists(Path.Combine(folder, name));
                // (a name there in other capitals: the file system's own rule decides)
                return n.Exact.Contains(name) || n.AnyCase.Contains(name) && Directory.Exists(Path.Combine(folder, name));
            }

            public void Dispose() => _look = before;
        }

        // kindRoot = <root>/<kind> (the folder the readers already hold: hdRoot, bodiesRoot, the guns folder, ...)
        // anyRecipe: an import made from an earlier text of its recipe counts too (the importer's own version still has
        // to match). For a kind whose earlier imports still load and draw as they did (the guns): IMPORT GAMES marks the
        // item out of date, and until it is imported again the game keeps what the release before showed.
        public static bool Usable(string? kindRoot, string name, bool anyRecipe = false)
        {
            if (String.IsNullOrEmpty(kindRoot) || String.IsNullOrEmpty(name)) return false;
            string kind = Path.GetFileName(Path.TrimEndingDirectorySeparator(kindRoot));
            string root = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(kindRoot)) ?? "";
            return Usable(root, kind, name, anyRecipe);
        }

        public static bool Usable(string root, string kind, string name, bool anyRecipe = false)
        {
            if (!(_look is { } look ? look.Exists(Path.Combine(root, kind), name) : Directory.Exists(Path.Combine(root, kind, name)))) return false;
            if (!Store.Value.TryGetValue((kind, name.ToUpperInvariant()), out ImportRecipe? r)) return !RecompSettings.PublicBuild;
            if (!State(Path.Combine(root, "import", r.Game + ".json")).TryGetValue(r.Id, out var s)) return !RecompSettings.PublicBuild;
            return s.Status is "complete" or "kept" && (anyRecipe || r.Plays(s.Sha1)) && ImporterVersions.Matches(kind, s.Importer);
        }


        // a public build lists only imported items; a dev build everything there
        public static IEnumerable<string> UsableNames(string? kindRoot, IEnumerable<string> names) =>
            names.Where(n => Usable(kindRoot, n));

        static Dictionary<string, (string Status, string Sha1, int Importer)> State(string path)
        {
            if (_look is not { } look) return ReadState(path);
            if (!look.States.TryGetValue(path, out var items)) look.States[path] = items = ReadState(path);
            return items;
        }

        static Dictionary<string, (string Status, string Sha1, int Importer)> ReadState(string path)
        {
            DateTime time = File.GetLastWriteTimeUtc(path); // (one look at the disk; no file reads as 1601)
            if (time.Year <= 1601) time = DateTime.MinValue;
            lock (Gate)
            {
                if (States.TryGetValue(path, out var c) && c.Time == time) return c.Items;
                var items = new Dictionary<string, (string, string, int)>(StringComparer.Ordinal);
                if (time != DateTime.MinValue)
                {
                    try
                    {
                        using var doc = JsonDocument.Parse(File.ReadAllText(path, Encoding.UTF8));
                        if (doc.RootElement.TryGetProperty("items", out JsonElement all))
                        {
                            foreach (JsonProperty p in all.EnumerateObject())
                            {
                                string S(string k) => p.Value.TryGetProperty(k, out JsonElement e) && e.ValueKind == JsonValueKind.String ? e.GetString() ?? "" : "";
                                int importer = p.Value.TryGetProperty("importer", out JsonElement iv) && iv.ValueKind == JsonValueKind.Number ? iv.GetInt32() : 1;
                                items[p.Name] = (S("status"), S("recipeSha1"), importer);
                                // the last try failed and the import before it is still there: that one counts
                                if (S("status") is "failed" or "hash-mismatch" && S("keptRecipeSha1") is { Length: > 0 } kept)
                                {
                                    items[p.Name] = ("kept", kept, p.Value.TryGetProperty("keptImporter", out JsonElement ki) && ki.ValueKind == JsonValueKind.Number ? ki.GetInt32() : 1);
                                }
                            }
                        }
                    }
                    catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException)
                    {
                        // a damaged or unreadable state file reads as "nothing imported"
                    }
                }
                States[path] = (time, items);
                return items;
            }
        }
    }
}
