using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace MphRecomp.Arenas.Editor
{
    // 9.2 (docs/MAP_EDITOR.md, owner 2026-11-27 [48a0a7d1]; built): licence safeguards for maps with imported
    // geometry. The source is public, so a fork can strip any check: what this gives is the maker's signed statement,
    // credits and licence lines players can see on the map's card, and a blocklist for maps taken down after a report.
    //   A  the rights statement at PUBLISH (only for maps with imports), with a required source / permission line; it
    //      covers the import groups it was made for, so a new import asks again (MapRights.Groups)
    //   B  provenance that survives convert-to-blocks (MapImport.Converted): ImportGroups reads the records too
    //   C  ALLOW REMIX on a map with imports needs a second statement (MapRights.RemixGroups)
    //   F  a licence line per import (a same-name .txt beside the file, or typed), capped, control characters removed
    //   H  id Software's own levels: Quake 1 base-game levels from a .map publish with the GPL notice (remix on); id
    //      levels from a .bsp and every Quake 2 / Quake 3 / mission pack level are refused by file name + title
    //   E  (owner 2026-11-28 [927d4f94]) a game element converted to blocks (MapDocument.ConvertedElements) is refused
    // The blocklist (D) is MapBlocklist below.
    public sealed class MapRights
    {
        // the import groups (MapImport.Group) the rights statement was made for
        public List<string> Groups { get; set; } = new();
        // the required source / permission line ("my own work", "CC BY 4.0 from <site>", "permission from <maker> by email")
        public string Source { get; set; } = "";
        // the import groups the second statement (C: the source's licence lets others change and reshare it) covers
        public List<string> RemixGroups { get; set; } = new();
    }

    public static class MapLicence
    {
        public const string Statement = "I made this or have permission to share it. A credit is not permission.";
        public const string RemixStatement = "The licence of what I imported lets others change and reshare it (GPL, share-alike).";
        public const string GplNotice = "Quake level (C) 1996 id Software, released under the GNU GPL (John Romero's 2006 .map source release); no textures";
        public const int LineMax = 160;     // a licence line (F) or the source / permission line (A)
        public const int CreditMax = 120;   // a file's own credit text (glTF copyright, Collada author, Quake title / author)
        public const int TxtBytesMax = 4096;

        // control characters out, runs of spaces as one, at most max characters; "" for nothing
        public static string Clean(string? text, int max)
        {
            if (string.IsNullOrEmpty(text)) return "";
            var sb = new StringBuilder(Math.Min(text.Length, max + 8));
            bool space = false;
            foreach (char c in text)
            {
                if (char.IsControl(c) || char.IsWhiteSpace(c) || char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.Format
                    or System.Globalization.UnicodeCategory.Surrogate or System.Globalization.UnicodeCategory.PrivateUse
                    or System.Globalization.UnicodeCategory.OtherNotAssigned)
                {
                    space = sb.Length > 0;
                    continue;
                }
                if (space) sb.Append(' ');
                space = false;
                sb.Append(c);
                if (sb.Length >= max) break;
            }
            string s = sb.ToString().Trim();
            return s.Length > max ? s[..max].TrimEnd() : s;
        }

        // F: the licence line beside an imported file: <name>.txt (castle.glb -> castle.txt), else <name>.<ext>.txt; the
        // first line with text in its first 4 KB, cleaned and capped. "" when there is none
        public static string LicenceBeside(string path)
        {
            string dir = Path.GetDirectoryName(path) ?? "", stem = Path.GetFileNameWithoutExtension(path);
            foreach (string txt in new[] { Path.Combine(dir, stem + ".txt"), path + ".txt" })
            {
                try
                {
                    if (!File.Exists(txt)) continue;
                    using FileStream f = File.OpenRead(txt);
                    byte[] buf = new byte[Math.Min(TxtBytesMax, (int)Math.Min(f.Length, TxtBytesMax))];
                    int n = f.Read(buf, 0, buf.Length);
                    string text = Encoding.UTF8.GetString(buf, 0, n);
                    foreach (string line in text.Split('\n'))
                    {
                        string clean = Clean(line, LineMax);
                        if (clean.Length > 0) return clean;
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            return "";
        }

        // B: the import groups holding imported geometry: any mesh marker (shown or hidden), plus every record that was
        // converted to blocks (the blocks carry its geometry even after its pieces are deleted)
        public static List<string> ImportGroups(MapDocument doc)
        {
            var groups = new List<string>();
            foreach (MapMarker m in doc.Markers)
            {
                if (m.Kind == MapMarker.Mesh && m.Room != null && !groups.Contains(m.Room)) groups.Add(m.Room);
            }
            foreach (MapImport i in doc.Imports ?? new List<MapImport>())
            {
                if (i.Kind == "mesh" && i.Converted && !groups.Contains(i.Group)) groups.Add(i.Group);
            }
            return groups;
        }

        public static bool HasImports(MapDocument doc) => ImportGroups(doc).Count > 0;

        public static MapImport? Record(MapDocument doc, string group) => doc.Imports?.FirstOrDefault(i => i.Group == group);

        // A: the statement covers every import group and the source line is there
        public static bool RightsCovered(MapDocument doc) =>
            doc.Rights is MapRights r && Clean(r.Source, LineMax).Length > 0 && ImportGroups(doc).All(r.Groups.Contains);

        // C: the second statement covers every import group
        public static bool RemixCovered(MapDocument doc) => doc.Rights is MapRights r && ImportGroups(doc).All(r.RemixGroups.Contains);

        // F + H: one licence line per import group that has one ("castle.glb: CC BY 4.0 ..."), the GPL notice for an id
        // Quake 1 level from its .map source, then the lines a remix inherited (locked)
        public static List<string> LicenceLines(MapDocument doc)
        {
            var lines = new List<string>();
            foreach (string g in ImportGroups(doc))
            {
                MapImport? rec = Record(doc, g);
                string file = rec?.File ?? FileOf(g);
                string own = Clean(rec?.Licence, LineMax);
                if (IdLevel(file, rec?.Title ?? rec?.Credit) is IdLevelInfo id && id.Game == 1 && file.EndsWith(".map", StringComparison.OrdinalIgnoreCase))
                {
                    own = own.Length > 0 && own.Contains("GPL", StringComparison.OrdinalIgnoreCase) ? own : GplNotice;
                }
                if (own.Length == 0) continue;
                string line = Clean($"{file}: {own}", LineMax + 64);
                if (!lines.Contains(line)) lines.Add(line);
            }
            foreach (string l in doc.InheritedLicence ?? new List<string>())
            {
                if (!lines.Contains(l)) lines.Add(l);
            }
            return lines;
        }

        static string FileOf(string group)
        {
            int hash = group.LastIndexOf(" #", StringComparison.Ordinal);
            return hash > 0 ? group[..hash] : group;
        }

        // A, C, H at PUBLISH: why this map can't be published (null = it can). Checked before the bake, so a refusal is quick
        public static string? Refusal(MapDocument doc)
        {
            // a game element converted to blocks (MapDocument.ConvertedElements; owner 2026-11-28 [927d4f94]): the game's
            // own geometry, now baked into blocks, can't go in a public copy (as an element it's only a reference)
            if (doc.ConvertedElements is { Count: > 0 } converted)
            {
                string more = converted.Count > 1 ? $" (and {converted.Count - 1} more)" : "";
                return $"the map has blocks converted from the game's {converted[^1]}{more}: the game's own geometry can't go in a "
                    + "public copy. Ctrl+Z back past the convert (Ctrl+H lists the steps) to publish. You can still play it yourself (PLAY)";
            }
            List<string> groups = ImportGroups(doc);
            if (groups.Count == 0) return null;
            bool gpl = false;
            foreach (string g in groups)
            {
                MapImport? rec = Record(doc, g);
                string file = rec?.File ?? FileOf(g);
                if (IdLevel(file, rec?.Title ?? rec?.Credit) is not IdLevelInfo id) continue;
                bool fromMap = file.EndsWith(".map", StringComparison.OrdinalIgnoreCase);
                if (id.Game == 1 && fromMap)
                {
                    gpl = true;
                    continue;
                }
                string why = id.Game == 1 ? "id Software's own Quake level, taken from a compiled .bsp (only the GPL .map source may be published)"
                    : id.Game == 0 ? "a Quake mission pack level (not in id's GPL release)"
                    : $"id Software's own Quake {id.Game} level (not released under a free licence)";
                return $"the import {file} is {id.Name.ToUpperInvariant()}, {why}. You can still play it yourself (PLAY)";
            }
            if (!RightsCovered(doc))
            {
                return doc.Rights == null || ImportGroups(doc).Any(g => !doc.Rights.Groups.Contains(g))
                    ? "the map holds imported geometry: in FILE & PLAY > PUBLISH, tick \"I made this or have permission\" (asked again for each new import)"
                    : "the map holds imported geometry: type where it comes from in FILE & PLAY > PUBLISH > Source / permission";
            }
            if (doc.AllowRemix && !RemixCovered(doc))
            {
                return "ALLOW REMIX on a map with imports needs the second statement (the licence lets others change and reshare it): tick it, or turn remix off";
            }
            if (gpl && !doc.AllowRemix)
            {
                return "an id Quake level from the GPL source is shared with its source: turn ALLOW REMIX on (after the second statement)";
            }
            return null;
        }

        // ---- F: the map info card ----

        // two lines with no long word: the GitHub issues URL is wider than the message box and doesn't wrap
        public const string ReportLine = "report: SecondHunt GitHub issues\nor secondhuntgame@gmail.com";
        // the card fits the front end's message box (MenuPopup.Inform: about 14 wrapped lines, about 36 characters each at
        // its width; measured with -feflow at 1920x1137, 9.2 F): every line is cut to one wrapped line, and the
        // longest card is 14 lines (title, by, credits 1+3, licence 1+2, maker, source, remix, report 2)
        public const int CardCredits = 3, CardLicence = 2, CardLineMax = 34, CardAuthorMax = 18;

        // the card a received (or own) public copy shows in the lobby / pause: title, author and version, credits,
        // licence lines, the maker's statement and source line, remix, and where to report it. A long list ends with
        // "+ n more"
        public static List<string> Card(MapPublish.Info info)
        {
            static string Short(string s, int max = CardLineMax)
            {
                s = Clean(s, LineMax);
                return s.Length > max ? s[..(max - 3)].TrimEnd() + "..." : s;
            }
            var lines = new List<string>();
            string title = Short(info.Settings.Name);
            string author = Short(info.Settings.Author, CardAuthorMax);
            lines.Add(title.Length > 0 ? title : "custom map");
            lines.Add($"by {(author.Length > 0 ? author : "unknown")} - v{info.MapVersion}");
            void List(string head, IReadOnlyList<string>? items, int max)
            {
                if (items == null || items.Count == 0) return;
                lines.Add(head);
                int show = items.Count > max ? max - 1 : items.Count;
                // ("imported: " is said by the heading; the file name and its credit stay)
                foreach (string c in items.Take(show)) lines.Add(Short(c.StartsWith("imported: ", StringComparison.OrdinalIgnoreCase) ? c["imported: ".Length..] : c));
                if (items.Count > show) lines.Add($"+ {items.Count - show} more");
            }
            List("credits:", info.Credits, CardCredits);
            List("licence:", info.Licence, CardLicence);
            if (info.Rights != null)
            {
                lines.Add("maker: made it or has permission");
                if (Clean(info.RightsSource, LineMax) is { Length: > 0 } src) lines.Add(Short("source: " + src));
            }
            lines.Add(info.AllowRemix ? "remix: allowed" : "remix: not allowed");
            lines.Add(ReportLine);
            return lines;
        }

        // ---- H: id Software's own levels ----

        public sealed record IdLevelInfo(string Name, int Game);   // Game: 1 = Quake base game, 0 = a Quake mission pack, 2, 3

        // (the table of id's levels and the match are shared with our server's map list: Online/MapIdLevels.cs)
        public static IdLevelInfo? IdLevel(string? file, string? title)
            => MphRecomp.Online.MapIdLevels.Find(file, title) is (string name, int game) ? new IdLevelInfo(name, game) : null;
    }

    // 9.2 D: map ids and tokens taken down after a report. The list comes from our online server's welcome
    // (WelcomeMsg.BlockedMaps; the server keeps it in its blocked_maps.txt) and is kept on the device in
    // mapmaker/blocked.txt, so it holds offline too. A blocked map is left out of the lobby's list (MapShare.Scan),
    // isn't kept when a host sends it (Store) and isn't taken from a replay (FromReplay); the server refuses a lobby on a
    // blocked token. Replays keep carrying the map (owner 11-27): a blocked one just isn't taken from them.
    public static class MapBlocklist
    {
        public const int MaxEntries = MphRecomp.Online.MapBlockNames.MaxEntries;
        private static readonly object s_lock = new();
        private static HashSet<string> s_set = new(StringComparer.Ordinal);
        private static string? s_from;
        private static long s_stamp = -1;

        public static string? FilePath => MapShare.Root is string r ? Path.Combine(r, "blocked.txt") : null;

        // a token as SHMAP_ + upper-case hex, a map id lower case; null for anything else (the server reads its list the same way)
        public static string? Normal(string? entry) => MphRecomp.Online.MapBlockNames.Normal(entry);

        public static IReadOnlyCollection<string> Entries
        {
            get { Refresh(); lock (s_lock) return s_set.ToList(); }
        }

        // 9.3 L2: a takedown blocks the map id, its tokens and its texture pack's hash (a pack's pictures are what a
        // rights report is usually about, and the same pack can ride on another map id)
        public static bool Blocked(string? token, string? mapId = null, string? pack = null)
        {
            Refresh();
            lock (s_lock)
            {
                if (s_set.Count == 0) return false;
                return (Normal(token) is string t && s_set.Contains(t)) || (Normal(mapId) is string m && s_set.Contains(m))
                    || (Normal(pack) is string p && s_set.Contains(p));
            }
        }

        // the server's list replaces this device's (saved to mapmaker/blocked.txt); true when it changed. A changed list
        // makes the lobby list rescan (MapShare.Rescan)
        public static bool Set(IEnumerable<string>? entries)
        {
            if (entries == null) return false;
            var set = new HashSet<string>(entries.Select(Normal).OfType<string>().Take(MaxEntries), StringComparer.Ordinal);
            Refresh();
            bool changed;
            lock (s_lock)
            {
                changed = !s_set.SetEquals(set);
                if (!changed) return false;
                s_set = set;
            }
            if (FilePath is string path)
            {
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    string temp = path + ".tmp";
                    File.WriteAllLines(temp, new[] { "# maps taken down after a report (from the SECOND HUNT server; replaced at each online login)" }
                        .Concat(set.OrderBy(s => s, StringComparer.Ordinal)));
                    File.Move(temp, path, overwrite: true);
                    lock (s_lock) (s_from, s_stamp) = (path, new FileInfo(path).LastWriteTimeUtc.Ticks);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Console.WriteLine("map share: can't save the blocklist: " + ex.Message);
                }
            }
            Console.WriteLine($"map share: blocklist now {set.Count} entr{(set.Count == 1 ? "y" : "ies")}");
            MapShare.Rescan();
            return true;
        }

        // (re)reads mapmaker/blocked.txt when the folder or the file's time changed
        private static void Refresh()
        {
            string? path = FilePath;
            long stamp = -1;
            try { if (path != null && File.Exists(path)) stamp = new FileInfo(path).LastWriteTimeUtc.Ticks; }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            lock (s_lock)
            {
                if (path == s_from && stamp == s_stamp) return;
                (s_from, s_stamp) = (path, stamp);
            }
            var set = new HashSet<string>(StringComparer.Ordinal);
            if (stamp >= 0)
            {
                try
                {
                    foreach (string line in File.ReadLines(path!).Take(MaxEntries + 8))
                    {
                        if (Normal(line) is string e) set.Add(e);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            lock (s_lock) s_set = set;
        }
    }
}
