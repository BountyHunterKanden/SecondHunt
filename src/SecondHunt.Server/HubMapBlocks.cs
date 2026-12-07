using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MphRecomp.Online;

namespace SecondHunt.Server
{
    // Custom maps taken down after a report (server 0.11.3; docs/MAP_EDITOR.md 9.2 D, owner 2026-11-27 [48a0a7d1] "App +
    // server"). The list is blocked_maps.txt beside the database (or --blocked-maps <file>), one SHMAP_ token or map id a
    // line, "#" starts a note; `secondhunt-admin block-map <token|id> [note]` / `unblock-map` / `blocked-maps` edit it, and
    // the running server re-reads it when the file changes (no restart). With it:
    //  - host_game / update_game on a blocked token is refused (ErrorMsg map_blocked),
    //  - every login gets the list (WelcomeMsg.BlockedMaps), so the app leaves the map out of its lobby list, won't store a
    //    copy of it and won't take it from a replay (Core MapBlocklist, MapShare.Scan / Store / FromReplay).
    // A lobby already open on the map plays on; the next lobby on it is refused. Room for 9.3's pack hashes: the entries
    // are any short [A-Za-z0-9_-] word (MapBlocklist.Normal), so a hash list can share the file (0.13.0: a takedown adds the
    // map's texture pack hashes, HubMaps.cs MapTakedown).
    public sealed partial class Hub
    {
        public const string MapBlockedCode = "map_blocked";

        private readonly object _mapBlockLock = new();
        private HashSet<string> _mapBlocks = new(StringComparer.Ordinal);
        private List<string> _mapBlockList = new();
        private string _mapBlockFrom = "";
        private long _mapBlockStamp = -1;

        // ServerApp.Build: beside the database; Program.cs --blocked-maps replaces it ("" = no list)
        public string BlockedMapsFile { get; set; } = "";

        // the list as the welcome sends it (an empty list clears the app's own: a map taken off the list comes back)
        private List<string> BlockedMapsList()
        {
            RefreshMapBlocks();
            lock (_mapBlockLock)
            {
                return _mapBlockList.ToList();
            }
        }

        private void CheckMapBlocked(GameInfo info, string me, string what)
        {
            if (!MapBlockNames.IsToken(info.Arena))
            {
                return;
            }
            RefreshMapBlocks();
            bool blocked;
            lock (_mapBlockLock)
            {
                blocked = MapBlockNames.Normal(info.Arena) is string t && _mapBlocks.Contains(t);
            }
            if (blocked)
            {
                Console.WriteLine($"{what} from {me}: refused, custom map {info.Arena} was taken down"); // (0.11.4: logged)
                throw new OnlineException(MapBlockedCode, "this custom map was taken down after a report: pick another arena");
            }
        }

        // re-reads the file when its path or time changed (a stat per lobby open or login: cheap next to the rest)
        private void RefreshMapBlocks()
        {
            string path = BlockedMapsFile;
            long stamp = -1;
            try
            {
                if (path.Length > 0 && File.Exists(path)) stamp = File.GetLastWriteTimeUtc(path).Ticks;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            lock (_mapBlockLock)
            {
                if (path == _mapBlockFrom && stamp == _mapBlockStamp)
                {
                    return;
                }
            }
            var set = new HashSet<string>(StringComparer.Ordinal);
            if (stamp >= 0)
            {
                try
                {
                    foreach (string line in File.ReadLines(path).Take(MapBlockNames.MaxEntries + 64))
                    {
                        if (MapBlockNames.Normal(line) is string e && set.Count < MapBlockNames.MaxEntries) set.Add(e);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Console.WriteLine("blocked maps: can't read " + path + ": " + ex.Message);
                    return; // (keep the last list; try again next time)
                }
            }
            lock (_mapBlockLock)
            {
                bool changed = !set.SetEquals(_mapBlocks);
                (_mapBlocks, _mapBlockList, _mapBlockFrom, _mapBlockStamp) = (set, set.OrderBy(s => s, StringComparer.Ordinal).ToList(), path, stamp);
                if (changed)
                {
                    _mapBlockChanges++; // (0.13.0: HubMaps.cs pushes the new list to apps online)
                    Console.WriteLine($"blocked maps: {set.Count} entr{(set.Count == 1 ? "y" : "ies")} ({path})");
                }
            }
        }
    }

    public static partial class Admin
    {
        public static string BlockedMapsPath(string db) => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(db)) ?? ".", "blocked_maps.txt");

        // block-map <token|id> [note] / unblock-map <token|id> / blocked-maps: the takedown list (HubMapBlocks.cs)
        private static int MapBlocks(string file, List<string> a, TextWriter o)
        {
            List<string> lines = File.Exists(file) ? File.ReadAllLines(file).ToList() : new List<string>();
            if (a[0] == "blocked-maps")
            {
                List<string> entries = lines.Where(l => MapBlockNames.Normal(l) != null).ToList();
                o.WriteLine(entries.Count == 0 ? "no maps are blocked" : string.Join("\n", entries));
                return 0;
            }
            if (a.Count < 2 || MapBlockNames.Normal(a[1]) is not string entry)
            {
                o.WriteLine($"usage: {a[0]} <SHMAP_ token or map id>{(a[0] == "block-map" ? " [note]" : "")}");
                return 1;
            }
            bool has = lines.Any(l => MapBlockNames.Normal(l) == entry);
            if (a[0] == "block-map")
            {
                if (has)
                {
                    o.WriteLine($"{entry} is already blocked");
                    return 0;
                }
                string note = string.Join(" ", a.Skip(2)).Replace("\r", " ").Replace("\n", " ").Trim();
                lines.Add($"{entry} # {DateTime.UtcNow:yyyy-MM-dd}{(note.Length > 0 ? " " + note : "")}");
                Write(file, lines);
                o.WriteLine($"blocked {entry}: new lobbies on it are refused now, and apps drop it at their next login");
                return 0;
            }
            if (!has)
            {
                o.WriteLine($"{entry} isn't blocked");
                return 0;
            }
            Write(file, lines.Where(l => MapBlockNames.Normal(l) != entry).ToList());
            o.WriteLine($"unblocked {entry}: apps take it back at their next login");
            return 0;
        }

        private static void Write(string file, List<string> lines)
        {
            string temp = file + ".tmp";
            File.WriteAllLines(temp, lines);
            File.Move(temp, file, overwrite: true);
        }
    }
}
