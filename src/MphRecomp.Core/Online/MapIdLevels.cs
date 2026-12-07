using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace MphRecomp.Online
{
    // docs/MAP_EDITOR.md 9.2 H: id Software's own Quake levels, by file name and worldspawn title. The editor refuses to
    // publish one (MapLicence.Refusal, MapLicence.IdLevel is this), and our server's map list refuses to list one from the
    // public copy's credit lines (9.3 L1: "Imported: e1m1.bsp (the Slipgate Complex by ...)"), so a copy made by an older or
    // changed build is held to the same rule. Here in Online/ because the server compiles only these files.
    public static class MapIdLevels
    {
        // (name, title) for each id level; a title of "" = match by name only when the name is distinctive (ExMy, q3dm17).
        // Game: 1 = Quake base game, 0 = a Quake mission pack, 2, 3
        static readonly (string Name, string Title, int Game)[] Levels =
        {
            ("start", "Introduction", 1), ("end", "Shub-Niggurath's Pit", 1),
            ("e1m1", "the Slipgate Complex", 1), ("e1m2", "Castle of the Damned", 1), ("e1m3", "the Necropolis", 1), ("e1m4", "the Grisly Grotto", 1),
            ("e1m5", "Gloom Keep", 1), ("e1m6", "The Door To Chthon", 1), ("e1m7", "the House of Chthon", 1), ("e1m8", "Ziggurat Vertigo", 1),
            ("e2m1", "the Installation", 1), ("e2m2", "the Ogre Citadel", 1), ("e2m3", "the Crypt of Decay", 1), ("e2m4", "the Ebon Fortress", 1),
            ("e2m5", "the Wizard's Manse", 1), ("e2m6", "the Dismal Oubliette", 1), ("e2m7", "Underearth", 1), ("e2m10", "", 1),
            ("e3m1", "Termination Central", 1), ("e3m2", "the Vaults of Zin", 1), ("e3m3", "the Tomb of Terror", 1), ("e3m4", "Satan's Dark Delight", 1),
            ("e3m5", "the Wind Tunnels", 1), ("e3m6", "Chambers of Torment", 1), ("e3m7", "the Haunted Halls", 1),
            ("e4m1", "the Sewage System", 1), ("e4m2", "The Tower of Despair", 1), ("e4m3", "The Elder God Shrine", 1), ("e4m4", "the Palace of Hate", 1),
            ("e4m5", "Hell's Atrium", 1), ("e4m6", "the Pain Maze", 1), ("e4m7", "Azure Agony", 1), ("e4m8", "the Nameless City", 1),
            ("dm1", "Place of Two Deaths", 1), ("dm2", "Claustrophobopolis", 1), ("dm3", "The Abandoned Base", 1), ("dm4", "The Bad Place", 1),
            ("dm5", "The Cistern", 1), ("dm6", "The Dark Zone", 1),
            // Quake 2 (single player + deathmatch)
            ("base1", "Outer Base", 2), ("base2", "Installation", 2), ("base3", "Comm Center", 2), ("train", "Lost Station", 2), ("bunk1", "Ammo Depot", 2),
            ("ware1", "Supply Station", 2), ("ware2", "Warehouse", 2), ("jail1", "Main Gate", 2), ("jail2", "Detention Center", 2), ("jail3", "Security Complex", 2),
            ("jail4", "Torture Chambers", 2), ("jail5", "Guard House", 2), ("security", "Grid Control", 2), ("mintro", "Mine Entrance", 2), ("mine1", "Upper Mines", 2),
            ("mine2", "Borehole", 2), ("mine3", "Drilling Area", 2), ("mine4", "Lower Mines", 2), ("fact1", "Receiving Center", 2), ("fact2", "Processing Plant", 2),
            ("fact3", "Sudden Death", 2), ("power1", "Power Plant", 2), ("power2", "The Reactor", 2), ("cool1", "Cooling Facility", 2), ("waste1", "Toxic Waste Dump", 2),
            ("waste2", "Pumping Station 1", 2), ("waste3", "Pumping Station 2", 2), ("biggun", "Big Gun", 2), ("hangar1", "Outer Hangar", 2), ("hangar2", "Inner Hangar", 2),
            ("lab", "Research Lab", 2), ("command", "Launch Command", 2), ("strike", "Outlands", 2), ("space", "Comm Satellite", 2), ("city1", "Outer Courts", 2),
            ("city2", "Lower Palace", 2), ("city3", "Upper Palace", 2), ("boss1", "Inner Chamber", 2), ("boss2", "Final Showdown", 2),
            ("q2dm1", "The Edge", 2), ("q2dm2", "Tokay's Towers", 2), ("q2dm3", "The Frag Pipe", 2), ("q2dm4", "Lava Tomb", 2), ("q2dm5", "The Slimy Place", 2),
            ("q2dm6", "Lost Hallways", 2), ("q2dm7", "The Pit", 2), ("q2dm8", "Warehouse", 2),
            // Quake 3 Arena
            ("q3dm0", "Introduction", 3), ("q3dm1", "Arena Gate", 3), ("q3dm2", "House of Pain", 3), ("q3dm3", "Arena of Death", 3), ("q3dm4", "The Place of Many Deaths", 3),
            ("q3dm5", "The Forgotten Place", 3), ("q3dm6", "The Camping Grounds", 3), ("q3dm7", "Temple of Retribution", 3), ("q3dm8", "Brimstone Abbey", 3),
            ("q3dm9", "Hero's Keep", 3), ("q3dm10", "The Nameless Place", 3), ("q3dm11", "Deva Station", 3), ("q3dm12", "The Dredwerkz", 3), ("q3dm13", "Lost World", 3),
            ("q3dm14", "Grim Dungeons", 3), ("q3dm15", "Demon Keep", 3), ("q3dm16", "The Bouncy Map", 3), ("q3dm17", "The Longest Yard", 3), ("q3dm18", "Space Chamber", 3),
            ("q3dm19", "Apocalypse Void", 3), ("q3tourney1", "Powerstation 0218", 3), ("q3tourney2", "The Proving Grounds", 3), ("q3tourney3", "Hell's Gate", 3),
            ("q3tourney4", "Vertical Vengeance", 3), ("q3tourney5", "Fatal Instinct", 3), ("q3tourney6", "The Very End of You", 3), ("q3ctf1", "Dueling Keeps", 3),
            ("q3ctf2", "Troubled Waters", 3), ("q3ctf3", "The Stronghold", 3), ("q3ctf4", "Space CTF", 3),
        };

        // titles too plain to refuse a map by on their own (a community map may well be called that)
        static readonly HashSet<string> PlainTitles = new(StringComparer.Ordinal)
        {
            "introduction", "installation", "warehouse", "biggun", "lostworld", "pit", "underearth", "outlands", "innerchamber", "edge",
            "reactor", "powerplant", "maingate", "borehole", "cistern", "stronghold",
        };

        // file names that are id's on their own (a community map rarely takes them): ExMy, hipNmM, rNmM, q2dmN, q3dmN, q3tourneyN ...
        static readonly Regex Distinctive = new(
            @"^(e[1-4]m\d{1,2}|hip[1-3]m\d|hipend|hipdm1|r[12]m\d|q2dm\d|q3dm\d{1,2}|q3tourney\d|q3ctf\d|mpteam\d|mpterra\d|mpq3ctf\d|mpq3tourney\d|pro-q3dm\d+|pro-q3tourney\d+)$",
            RegexOptions.CultureInvariant);

        static string TitleKey(string? title)
        {
            if (string.IsNullOrWhiteSpace(title)) return "";
            string t = title.Trim();
            int by = t.LastIndexOf(" by ", StringComparison.OrdinalIgnoreCase);   // a record's Credit is "<title> by <author>"
            if (by > 0) t = t[..by];
            var sb = new StringBuilder();
            foreach (char c in t.ToLowerInvariant()) if (char.IsLetterOrDigit(c)) sb.Append(c);
            string k = sb.ToString();
            return k.StartsWith("the", StringComparison.Ordinal) && k.Length > 3 ? k[3..] : k;
        }

        // which id level a Quake import is, from its file name and its worldspawn title (message); null = not one of id's.
        // A distinctive name is enough; a plain one (start, dm3, lab) needs the title too; a title that isn't plain is enough
        // on its own (a renamed file). A mission pack (hip*, r1m*) is game 0
        public static (string Name, int Game)? Find(string? file, string? title)
        {
            string ext = Path.GetExtension(file ?? "").ToLowerInvariant();
            if (ext is not (".map" or ".bsp")) return null;
            string name = Path.GetFileNameWithoutExtension(file!).Trim().ToLowerInvariant();
            string key = TitleKey(title);
            if (name.StartsWith("b_", StringComparison.Ordinal)) return (name, 1);   // the item box maps in the GPL release
            if (Regex.IsMatch(name, @"^(hip[1-3]m\d|hipend|hipdm1|r[12]m\d)$")) return (name, 0);
            foreach ((string n, string t, int game) in Levels)
            {
                bool nameHit = n == name, titleHit = key.Length > 0 && TitleKey(t) == key;
                if (nameHit && (Distinctive.IsMatch(name) || titleHit)) return (n, game);
                if (titleHit && !PlainTitles.Contains(key)) return (n, game);
            }
            if (Distinctive.IsMatch(name)) return (name, name.StartsWith("q3", StringComparison.Ordinal) || name.StartsWith("mp", StringComparison.Ordinal)
                || name.StartsWith("pro-", StringComparison.Ordinal) ? 3 : name.StartsWith("q2", StringComparison.Ordinal) ? 2 : 1);
            return null;
        }

        // why one id level can't be published or listed (null = it can: the GPL Quake .map source, shared with remix on)
        public static string? Why(string file, (string Name, int Game) id, bool allowRemix)
        {
            bool fromMap = file.EndsWith(".map", StringComparison.OrdinalIgnoreCase);
            if (id.Game == 1 && fromMap)
            {
                return allowRemix ? null : $"{file} is {id.Name.ToUpperInvariant()}, id's Quake level from the GPL source: shared with remix on only";
            }
            string why = id.Game == 1 ? "id Software's own Quake level, taken from a compiled .bsp (only the GPL .map source may be published)"
                : id.Game == 0 ? "a Quake mission pack level (not in id's GPL release)"
                : $"id Software's own Quake {id.Game} level (not released under a free licence)";
            return $"{file} is {id.Name.ToUpperInvariant()}, {why}";
        }

        // the map list's check (9.3 L1) on a public copy's credit lines: the first "Imported: <file> (<credit>)" line that
        // is one of id's levels it may not carry, or null
        public static string? CreditRefusal(IEnumerable<string> credits, bool allowRemix)
        {
            const string head = "Imported: ";
            foreach (string line in credits)
            {
                if (!line.StartsWith(head, StringComparison.OrdinalIgnoreCase)) continue;
                string rest = line[head.Length..].Trim();
                string file = rest, credit = "";
                int open = rest.IndexOf(" (", StringComparison.Ordinal);
                if (open > 0 && rest.EndsWith(')'))
                {
                    file = rest[..open].Trim();
                    credit = rest[(open + 2)..^1];
                }
                if (Find(file, credit) is (string, int) id && Why(file, id, allowRemix) is string why) return why;
            }
            return null;
        }
    }
}
