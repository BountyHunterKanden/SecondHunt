using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MphRead.Entities;

namespace MphRecomp.Arenas
{
    // Bot move solver step 2/4 (docs/BOT_MOVE_SOLVER.md): an arena's stored moves, one per route link the solver got across
    // with something other than nothing (MphRead PlayerAiMovePlay.cs plays them). Stamped with the graph it was made for
    // (Stamp: the files a match in the arena runs on), so a re-import that changes the graph leaves the old table behind.
    // Two places (owner 12-04 "Shipped tables"): the tables solved on the PC ship with the app
    // (Arenas/BotMoves/<archive>.tsv, embedded as botmoves/: link numbers and move names, no map data) and are used when
    // the device's import gave the same graph; else the device's own solve keeps bot_moves.tsv beside the arena.json.
    //   # bot moves 1 <graph stamp> <done|partial> <solver note>
    //   <from>\t<to>\t<best name/param>\t<next-best name/param or ->
    public static class BotMoveTable
    {
        public const string FileName = "bot_moves.tsv";
        const string Header = "# bot moves 1 ";

        static readonly Dictionary<string, (DateTime Stamp, Dictionary<(int, int), (byte, byte)>? Table)> _cache = new();

        // the folder holding a registered arena's arena.json (null: not an imported arena)
        public static string? ArenaDir(int roomId)
        {
            EchoesArena.Def? def = EchoesArena.All.FirstOrDefault(d => d.Id == roomId);
            if (def == null || EchoesArena.HdDir(def.Room) is not string hd) return null;
            if (File.Exists(Path.Combine(hd, "arena.json"))) return hd;
            string? up = Path.GetDirectoryName(hd);
            return up != null && File.Exists(Path.Combine(up, "arena.json")) ? up : null;
        }

        // Part of every stamp: raise it when the move menu, the solver's grading or the player's movement changes, and
        // every table (shipped ones too) stops counting until it's solved again
        // (3, 12-06 [bot-bridge-search]: the solver finds a pad's node where the scene gave none, BotMoveSolver padNodes)
        // (4, 12-07 [cook-fixes]: the solver's in-range check takes the match AI's pad throw rule, PadThrowReached)
        public const int SolveVersion = 4;

        // The graph a table is for, the same on every device whose import gave the same files: arena.json (pads,
        // platforms, crates and the route links are in it), the arena's objects, collision and node files, and the
        // shipped placement file (as data: a checkout's line endings don't count).
        // Left out of arena.json, and nothing else (a field nobody listed here still counts, so a new one can only make a
        // table stop matching, never match wrongly; `movetable=check` shows it):
        //   - Notes and layout;
        //   - fields that are null or an empty list (an import from before a field existed has none: Crane, 12-04 Odin);
        //   - a pad's measured test landings (Landed, Miss, AltLanded, AltMiss): what its tuning run saw, read by nothing
        //     in a match, and not the same from one import to the next (in-app vs Tools import on one PC, 12-04)
        static readonly string[] _padTestFields = { "Landed", "Miss", "AltLanded", "AltMiss" };

        static System.Text.Json.Nodes.JsonObject? Info(string arenaDir)
        {
            if (System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(Path.Combine(arenaDir, "arena.json"))) is not System.Text.Json.Nodes.JsonObject info) return null;
            info.Remove("Notes");
            foreach (string name in info.Where(f => f.Value == null || f.Value is System.Text.Json.Nodes.JsonArray { Count: 0 }).Select(f => f.Key).ToList())
            {
                info.Remove(name);
            }
            if (info["Cannons"] is System.Text.Json.Nodes.JsonArray pads)
            {
                foreach (System.Text.Json.Nodes.JsonObject pad in pads.OfType<System.Text.Json.Nodes.JsonObject>())
                {
                    foreach (string name in _padTestFields) pad.Remove(name);
                }
            }
            // a sand crate's Delta: its draw matrix only (MiningPlazaCrates.AddPieces and the renderer), an inverse times a
            // frame, whose last digits differ between the Odin's import and the PC's (Mining Plaza, 12-04: the one inner
            // field that differed). Its collision, Origin, Center, Radius and Top still count
            if (info["SandCrates"] is System.Text.Json.Nodes.JsonArray crates)
            {
                foreach (System.Text.Json.Nodes.JsonObject crate in crates.OfType<System.Text.Json.Nodes.JsonObject>()) crate.Remove("Delta");
            }
            return info;
        }

        public static string Stamp(string arenaDir)
        {
            using var sha = System.Security.Cryptography.IncrementalHash.CreateHash(System.Security.Cryptography.HashAlgorithmName.SHA1);
            void Text(string t) => sha.AppendData(System.Text.Encoding.UTF8.GetBytes(t + "\n"));
            Text($"bot moves graph {SolveVersion}");
            foreach ((string what, byte[]? data) in Parts(arenaDir))
            {
                if (what is "info" or "placed")
                {
                    if (data != null) sha.AppendData(data);
                    continue;
                }
                if (data == null)
                {
                    Text(what + " missing");
                    continue;
                }
                Text(what);
                sha.AppendData(data);
                Text("");
            }
            return Convert.ToHexString(sha.GetHashAndReset()).ToLowerInvariant();
        }

        // what the stamp is made of, in order (null: not there)
        static IEnumerable<(string What, byte[]? Data)> Parts(string arenaDir)
        {
            System.Text.Json.Nodes.JsonObject? info = Info(arenaDir);
            yield return ("info", System.Text.Encoding.UTF8.GetBytes((info?.ToJsonString() ?? "") + "\n"));
            EchoesArena.Def? def = EchoesArena.All.FirstOrDefault(d => ArenaDir(d.Id) == arenaDir);
            MphRead.RoomMetadata? meta = def == null ? null : MphRecomp.Multiplayer.MatchArenas.All.FirstOrDefault(r => r.Id == def.Id);
            foreach ((string what, string? rel) in new[] { ("objects", meta?.EntityPath), ("collision", meta?.CollisionPath), ("nodes", meta?.NodePath) })
            {
                string? file = rel == null ? null : MphRead.Paths.Combine(MphRead.Paths.FileSystem, rel);
                yield return (what, file != null && File.Exists(file) ? File.ReadAllBytes(file) : null);
            }
            yield return ("placed", def != null && PlacedPickups.At(def.Id) is { } placed
                ? System.Text.Encoding.UTF8.GetBytes("placed " + System.Text.Json.JsonSerializer.Serialize(placed) + "\n") : null);
        }

        // the stamp's parts one by one ("info=1a2b3c4d objects=... nodes=missing"): which file differs between two devices
        public static string StampParts(string arenaDir) => String.Join(' ', Parts(arenaDir).Select(p => p.What + "="
            + (p.Data == null ? "missing" : Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(p.Data))[..8].ToLowerInvariant())));

        // arena.json field by field ("Scale=1a2b3c NavLinks=4d5e6f Crane=null Cannons=[]"): which fields differ between two
        // imports (the check modes print it)
        public static string InfoParts(string arenaDir)
        {
            if (Info(arenaDir) is not System.Text.Json.Nodes.JsonObject info) return "";
            static string Hash(string text) => Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(text)))[..6].ToLowerInvariant();
            var parts = info.Select(f => f.Key + "=" + (f.Value?.ToJsonString() switch
            {
                null => "null",
                "[]" => "[]",
                string text => Hash(text)
            })).ToList();
            // one level down (12-04: Mining Plaza's SandCrates differ between the Odin's import and the PC's): for a field
            // that is an object or a list of objects, each inner field over all entries
            foreach (var f in info)
            {
                var entries = f.Value is System.Text.Json.Nodes.JsonArray list ? list.OfType<System.Text.Json.Nodes.JsonObject>().ToList()
                    : f.Value is System.Text.Json.Nodes.JsonObject one ? new List<System.Text.Json.Nodes.JsonObject> { one } : null;
                if (entries == null || entries.Count == 0) continue;
                foreach (string name in entries.SelectMany(e => e.Select(p => p.Key)).Distinct())
                {
                    parts.Add($"{f.Key}.{name}={Hash(String.Join('|', entries.Select(e => e[name]?.ToJsonString() ?? "null")))}");
                }
            }
            return String.Join(' ', parts);
        }

        // ---- the tables shipped with the app, by the stamp in their first line ----
        static Dictionary<string, string>? _shipped;

        static string[]? ShippedLines(string stamp)
        {
            System.Reflection.Assembly asm = typeof(BotMoveTable).Assembly;
            lock (_cache)
            {
                if (_shipped == null)
                {
                    _shipped = new Dictionary<string, string>();
                    foreach (string res in asm.GetManifestResourceNames())
                    {
                        string n = res.Replace('\\', '/');
                        if (!n.StartsWith("botmoves/", StringComparison.Ordinal)) continue;
                        using var first = new StreamReader(asm.GetManifestResourceStream(res)!);
                        string[] h = Head(first.ReadLine());
                        if (h.Length >= 2 && h[1] == "done") _shipped[h[0]] = res;
                    }
                }
                if (!_shipped.TryGetValue(stamp, out string? name)) return null;
                using var reader = new StreamReader(asm.GetManifestResourceStream(name)!);
                return reader.ReadToEnd().Split('\n').Select(l => l.TrimEnd('\r')).Where(l => l.Length > 0).ToArray();
            }
        }

        // the app ships a table for this arena's graph (the release check: Tools movetable=check)
        public static bool HasShipped(string arenaDir) => ShippedLines(Stamp(arenaDir)) != null;

        // a first line's words after the header: stamp, done|partial, note... (none: not a table)
        static string[] Head(string? line) => line != null && line.StartsWith(Header, StringComparison.Ordinal)
            ? line.Substring(Header.Length).Split(' ') : Array.Empty<string>();

        // The table for this arena's graph, first line included: a finished one made here, else the shipped one, else an
        // unfinished one made here. null = none for this graph. Where = "here" or "shipped"
        public static (string Where, bool Complete, IReadOnlyList<string> Lines)? Lines(string arenaDir)
        {
            string stamp = Stamp(arenaDir);
            string path = Path.Combine(arenaDir, FileName);
            string[]? here = null;
            if (File.Exists(path))
            {
                here = File.ReadAllLines(path);
                string[] h = here.Length > 0 ? Head(here[0]) : Array.Empty<string>();
                if (h.Length < 2 || h[0] != stamp) here = null;
                else if (h[1] == "done") return ("here", true, here);
            }
            if (ShippedLines(stamp) is string[] shipped) return ("shipped", true, shipped);
            return here != null ? ("here", false, here) : null;
        }

        // this room's table, or null (none made, or made for another graph)
        public static IReadOnlyDictionary<(int, int), (byte Best, byte Next)>? For(int roomId)
        {
            string? dir = ArenaDir(roomId);
            if (dir == null) return null;
            string path = Path.Combine(dir, FileName);
            string key = PlacedPickups.OldLayout(roomId) ? path + "|old" : path; // (a replay on the room's 0.6.2 placements: that file's table)
            try
            {
                // (a file that isn't there has the same time every call: the cache holds for the shipped table too)
                DateTime at = File.GetLastWriteTimeUtc(path).Max(File.GetLastWriteTimeUtc(Path.Combine(dir, "arena.json")));
                lock (_cache)
                {
                    if (_cache.TryGetValue(key, out var c) && c.Stamp == at) return c.Table;
                }
                Dictionary<(int, int), (byte, byte)>? table = Lines(dir) is { } found ? Read(found.Lines) : null;
                lock (_cache) _cache[key] = (at, table);
                return table;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or FormatException or System.Text.Json.JsonException)
            {
                return null;
            }
        }

        static DateTime Max(this DateTime a, DateTime b) => a > b ? a : b;

        static Dictionary<(int, int), (byte, byte)> Read(IReadOnlyList<string> lines)
        {
            var table = new Dictionary<(int, int), (byte, byte)>();
            foreach (string line in lines.Skip(1))
            {
                string[] c = line.Split('\t');
                if (c.Length < 4 || !int.TryParse(c[0], out int from) || !int.TryParse(c[1], out int to)) continue;
                byte best = Index(c[2]), next = Index(c[3]);
                if (best == PlayerEntity.BotMoveNone) continue;
                table[(from, to)] = (best, next);
            }
            return table;
        }

        static byte Index(string move)
        {
            int slash = move.IndexOf('/');
            return slash < 0 ? PlayerEntity.BotMoveNone : (byte)PlayerEntity.BotMoveIndex(move[..slash], move[(slash + 1)..]);
        }

        // writes the table for the arena in arenaDir (rows: from, to, best, next-best; null best = none, kept so a resumed
        // solve doesn't try it again). complete false = a solve still going (BotMoveSolver.SolveArena picks it up)
        public static void Write(string arenaDir, IEnumerable<(int From, int To, string? Best, string? Next)> rows, string note, bool complete = true)
        {
            string path = Path.Combine(arenaDir, FileName);
            var lines = new List<string> { Header + Stamp(arenaDir) + (complete ? " done " : " partial ") + note.Replace('\n', ' ') };
            lines.AddRange(rows.Select(r => $"{r.From}\t{r.To}\t{r.Best ?? "none"}\t{r.Next ?? "-"}"));
            File.WriteAllLines(path + ".tmp", lines);
            File.Move(path + ".tmp", path, true);
            lock (_cache) _cache.Remove(path);
        }

        // the table as written for this graph: every link solved so far (none included) and whether the solve finished.
        // null = none, or made for another graph. (The shipped table for this graph counts as finished.)
        public static (bool Complete, IReadOnlyDictionary<(int, int), (string, string)> Rows)? Solved(string arenaDir)
        {
            try
            {
                if (Lines(arenaDir) is not { } found) return null;
                var rows = new Dictionary<(int, int), (string, string)>();
                foreach (string line in found.Lines.Skip(1))
                {
                    string[] c = line.Split('\t');
                    if (c.Length >= 4 && int.TryParse(c[0], out int from) && int.TryParse(c[1], out int to)) rows[(from, to)] = (c[2], c[3]);
                }
                return (found.Complete, rows);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
            {
                return null;
            }
        }

        // the links of this room's finished table that the solver found no move for (plan step C, owner 12-04 "Drop it,
        // list it": ModeNav takes them out of the routes as the room loads). null = no finished table for this graph
        public static IReadOnlySet<(int, int)>? Dead(int roomId)
        {
            if (ArenaDir(roomId) is not string dir || Solved(dir) is not { Complete: true } solved) return null;
            return solved.Rows.Where(r => r.Value.Item1 == "none").Select(r => r.Key).ToHashSet();
        }

        // an imported arena with a graph whose table is missing, made for an older graph, or not finished
        public static bool NeedsSolve(int roomId) => ArenaDir(roomId) is string dir && Solved(dir) is not { Complete: true };
    }
}
