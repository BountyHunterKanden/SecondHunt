using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using MphRecomp.Online;

namespace SecondHunt.Server
{
    // Online rank kept by the hub (server 0.13.6; docs/PROFILE_SYNC.md §12 for 0.13.1's start, §19 for this). Owner 2026-12-15
    // "yes bring hub rank back" + "yes this design": a device is never the authority for a number other players see. The hub
    // keeps each player's rank and online numbers (rank_own) and moves them only from what it can check:
    //   - a served match (the hub's own match host reports it: StoreStats.AddMatchStats' caller, HubServed.cs);
    //   - a LAN or player-hosted online match whose result every human in it signed (HubRecords.cs, ResultSigning);
    //   - a quit penalty a device reports for itself (RankChange.Quit: it can only lower the player's own rank).
    // The rank rule is vanilla's (HubRules.After, the same table the device uses), worked out here from the hub's own levels.
    // A device still moves its own rank at once after every match, LAN too (owner 2026-12-03, vanilla); the license upload's
    // answer tells it which of its changes the hub took, refused, or is still waiting on (LicenseRankMsg).
    //   rank_own starts once per player, from the higher of each number on their first upload, the card stored before it and
    //   the Gaming Hub's own count (owner 2026-12-03 "avoid losing anything": what a device knew before this hub is kept).
    //   rank_taken: a quit change's id, added once (400 days).
    //   rank_result: per player and match key, whether the hub counted that match for them, refused it or waits.
    //   rank_parked: a signed result naming a hunter who has never logged in (owner's default 2026-12-15: it counts once
    //   they have); counted at that hunter's first login, dropped after ParkDays.
    //   rank_pairs: LAN matches that moved rank per pair of hunters per UTC day (owner's default: the first 5 a day count).
    // Profiles kept off the Gaming Hub (dev builds, test tools: hub_hidden) get no copy (Rank = null): their device keeps its own.
    public sealed partial class Store
    {
        public sealed record OnlineRank(int Points, int Level, int WifiWins, int OnlineMatches, long WifiSeconds, int BestWin, int BestKill);

        public const int LanPairPerDay = 5;
        public const int ParkDays = 60;
        private const long MaxSeedSeconds = 100L * 365 * 86400;
        private static readonly long RankTakenKeep = 400L * 86400; // (a change id is remembered this long: a copy sent later is still known)

        public const string ResultCounted = "counted", ResultRefused = "refused", ResultParked = "parked";

        private void CreateRankTables()
        {
            Exec(@"DROP TABLE IF EXISTS rank_seed;
                   CREATE TABLE IF NOT EXISTS rank_own(
                     code TEXT PRIMARY KEY, points INTEGER NOT NULL, wins INTEGER NOT NULL, games INTEGER NOT NULL,
                     seconds INTEGER NOT NULL, best_win INTEGER NOT NULL, best_kill INTEGER NOT NULL, at INTEGER NOT NULL);
                   CREATE TABLE IF NOT EXISTS rank_taken(code TEXT NOT NULL, id TEXT NOT NULL, at INTEGER NOT NULL, PRIMARY KEY(code, id));
                   CREATE TABLE IF NOT EXISTS rank_result(code TEXT NOT NULL, match TEXT NOT NULL, state TEXT NOT NULL, why TEXT NOT NULL,
                     at INTEGER NOT NULL, PRIMARY KEY(code, match));
                   CREATE TABLE IF NOT EXISTS rank_parked(match TEXT PRIMARY KEY, json TEXT NOT NULL, at INTEGER NOT NULL);
                   CREATE TABLE IF NOT EXISTS rank_pairs(a TEXT NOT NULL, b TEXT NOT NULL, day INTEGER NOT NULL, n INTEGER NOT NULL,
                     PRIMARY KEY(a, b, day));
                   CREATE TABLE IF NOT EXISTS rank_start(code TEXT PRIMARY KEY, at INTEGER NOT NULL);");
            // (rank_seed: 0.13.0's head start, on the test hub only; the live hub never had it)
            Exec("DELETE FROM rank_taken WHERE at < $t", ("$t", Now - RankTakenKeep));
            Exec("DELETE FROM rank_result WHERE at < $t", ("$t", Now - RankTakenKeep));
            Exec("DELETE FROM rank_parked WHERE at < $t", ("$t", Now - ParkDays * 86400L));
            Exec("DELETE FROM rank_pairs WHERE day < $d", ("$d", Now / 86400 - 3));
            SeedEveryone();
        }

        // (hub start) every player with a stored card and no copy yet gets one now, by the same rule as their first upload,
        // so other players see their rank, not 0, before they next log in (found 12-15 by [cloud-walk2]; owner "Fix it first").
        // rank_start marks these: their first upload raises each number to that card's once, as a first upload's seed would
        private void SeedEveryone()
        {
            var codes = new List<(string Code, string License)>();
            using (var cmd = Command("SELECT code, license FROM players WHERE license IS NOT NULL AND code NOT IN (SELECT code FROM rank_own)",
                Array.Empty<(string, object?)>()))
            using (var r = cmd.ExecuteReader())
            {
                while (r.Read())
                {
                    if (!_hubHidden.Contains(r.GetString(0))) codes.Add((r.GetString(0), r.GetString(1)));
                }
            }
            if (codes.Count == 0)
            {
                return;
            }
            using var tx = _db.BeginTransaction();
            foreach ((string code, string license) in codes)
            {
                SeedLocked(code, license, null);
                Exec("INSERT OR IGNORE INTO rank_start(code, at) VALUES($c, $n)", ("$c", code), ("$n", Now));
            }
            tx.Commit();
            Console.WriteLine($"store: the hub's rank copy started for {codes.Count} player(s) from their stored cards (0.13.6)");
        }

        // (under _lock) a copy started at hub start: the first upload's card raises each number once (what that player's
        // devices knew before this hub), then never again. True = this was that first upload.
        // An app from before 0.13.6 (0.6.2 and older) keeps its own rank, so its uploads raise the copy and leave the mark: the
        // first upload after its update still brings what was won until then (owner 2026-12-27 "keep their points")
        private bool RaiseStartSeedLocked(string code, string? card, bool olderApp)
        {
            using (var cmd = Command(olderApp ? "UPDATE rank_start SET at = at WHERE code = $c" : "DELETE FROM rank_start WHERE code = $c",
                new (string, object?)[] { ("$c", code) }))
            {
                if (cmd.ExecuteNonQuery() == 0)
                {
                    return false;
                }
            }
            var a = CardNumbers(card);
            Exec(@"UPDATE rank_own SET points = MAX(points, $p), wins = MAX(wins, $w), games = MAX(games, $g), seconds = MAX(seconds, $s),
                   best_win = MAX(best_win, $bw), best_kill = MAX(best_kill, $bk), at = $n WHERE code = $c",
                ("$c", code), ("$p", a.Points), ("$w", a.Wins), ("$g", a.Games), ("$s", a.Seconds), ("$bw", a.BestWin), ("$bk", a.BestKill),
                ("$n", Now));
            using var q = Command("SELECT points FROM rank_own WHERE code = $c", new (string, object?)[] { ("$c", code) });
            SetTotal(code, HubCategory.RankPoints, Convert.ToInt64(q.ExecuteScalar() ?? 0L));
            return true;
        }

        // a license upload: the player's copy starts if it hasn't (from this card, the one stored before it and the hub's
        // count), then each change gets its verdict. A profile kept off the Gaming Hub: nothing, null
        public (List<string> Taken, List<string> Refused, List<string> Waiting)? TakeRankChanges(string code, string? before, string card,
            IReadOnlyList<RankChange> changes, bool olderApp = false)
        {
            lock (_lock)
            {
                if (_hubHidden.Contains(code))
                {
                    return null;
                }
                var taken = new List<string>();
                var refused = new List<string>();
                var waiting = new List<string>();
                using var tx = _db.BeginTransaction();
                bool owned = HasRankOwn(code);
                if (!owned)
                {
                    SeedLocked(code, before, card);
                    if (olderApp) Exec("INSERT OR IGNORE INTO rank_start(code, at) VALUES($c, $n)", ("$c", code), ("$n", Now));
                }
                else if (RaiseStartSeedLocked(code, card, olderApp))
                {
                    // (a copy the hub started at its start: this first upload's card, once, and then as a first upload's seed:
                    // a quit already on that card isn't taken off again)
                    owned = false;
                }
                foreach (RankChange c in changes.Take(RankChange.MaxPerUpload))
                {
                    if (c.Id is not { Length: > 0 and <= 64 } id)
                    {
                        continue;
                    }
                    if (c.Kind == RankChange.Quit)
                    {
                        // (a quit penalty: it can only lower this player's own rank; anything else on it is ignored)
                        if (!RankTaken(code, id))
                        {
                            if (owned) AddPointsLocked(code, Math.Min(0, Math.Max(c.Points, -HubRules.MaxPoints)));
                            Exec("INSERT OR IGNORE INTO rank_taken(code, id, at) VALUES($c, $i, $n)", ("$c", code), ("$i", id), ("$n", Now));
                        }
                        taken.Add(id);
                    }
                    else if (c.Kind == RankChange.Served)
                    {
                        taken.Add(id); // (the hub's own match host reported it: already in the hub's numbers)
                    }
                    else if (c.Kind == RankChange.MatchKind && c.Match is { Length: > 0 and <= 64 } match)
                    {
                        switch (ResultState(code, match))
                        {
                        case ResultCounted: taken.Add(id); break;
                        case ResultRefused: refused.Add(id); break;
                        default: waiting.Add(id); break; // (parked, or its signed result hasn't come yet)
                        }
                    }
                    else
                    {
                        refused.Add(id); // (an older app's change, or a match with no full set of signatures: the hub can't check it)
                    }
                }
                tx.Commit();
                return (taken, refused, waiting);
            }
        }

        // (under _lock)
        private bool HasRankOwn(string code)
        {
            using var cmd = Command("SELECT 1 FROM rank_own WHERE code = $c", new (string, object?)[] { ("$c", code) });
            return cmd.ExecuteScalar() != null;
        }

        // (under _lock)
        private bool RankTaken(string code, string id)
        {
            using var cmd = Command("SELECT 1 FROM rank_taken WHERE code = $c AND id = $i", new (string, object?)[] { ("$c", code), ("$i", id) });
            return cmd.ExecuteScalar() != null;
        }

        // (under _lock) counted / refused / parked, or null (nothing known of this match for this player)
        private string? ResultState(string code, string match)
        {
            using var cmd = Command("SELECT state FROM rank_result WHERE code = $c AND match = $m", new (string, object?)[] { ("$c", code), ("$m", match) });
            return cmd.ExecuteScalar() as string;
        }

        public string? RankResult(string code, string match)
        {
            lock (_lock)
            {
                return ResultState(code, match);
            }
        }

        // whether a signed result with this key was handled already (counted or refused for anyone in it)
        // a signed result for this match came at all, counted, refused or parked (a plain report of it then counts nothing)
        public bool ResultSeen(string match)
        {
            lock (_lock)
            {
                using var cmd = Command("SELECT 1 FROM rank_result WHERE match = $m LIMIT 1", new (string, object?)[] { ("$m", match) });
                return cmd.ExecuteScalar() != null;
            }
        }

        public bool ResultKnown(string match)
        {
            lock (_lock)
            {
                using var cmd = Command("SELECT 1 FROM rank_result WHERE match = $m AND state != $p LIMIT 1",
                    new (string, object?)[] { ("$m", match), ("$p", ResultParked) });
                return cmd.ExecuteScalar() != null;
            }
        }

        public void MarkResult(IEnumerable<string> codes, string match, string state, string why)
        {
            lock (_lock)
            {
                foreach (string code in codes)
                {
                    Exec(@"INSERT INTO rank_result(code, match, state, why, at) VALUES($c, $m, $s, $w, $n)
                           ON CONFLICT(code, match) DO UPDATE SET state = $s, why = $w, at = $n",
                        ("$c", code), ("$m", match), ("$s", state), ("$w", why), ("$n", Now));
                }
            }
        }

        // a signed result that names a hunter who has never logged in: kept until they do
        public void Park(string match, string json, IEnumerable<string> knownCodes)
        {
            lock (_lock)
            {
                Exec("INSERT OR IGNORE INTO rank_parked(match, json, at) VALUES($m, $j, $n)", ("$m", match), ("$j", json), ("$n", Now));
            }
            MarkResult(knownCodes, match, ResultParked, "a player in it has never logged in");
        }

        // the parked results that name this code (its first login): taken off the list for the hub to count
        public List<string> TakeParked(string code)
        {
            lock (_lock)
            {
                var found = new List<(string Match, string Json)>();
                using (var cmd = Command("SELECT match, json FROM rank_parked", Array.Empty<(string, object?)>()))
                using (var r = cmd.ExecuteReader())
                {
                    while (r.Read())
                    {
                        string json = r.GetString(1);
                        if (json.Contains("\"" + code + "\"", StringComparison.Ordinal)) found.Add((r.GetString(0), json));
                    }
                }
                foreach ((string match, _) in found)
                {
                    Exec("DELETE FROM rank_parked WHERE match = $m", ("$m", match));
                }
                return found.Select(f => f.Json).ToList();
            }
        }

        // a player's public key as stored (null = never logged in)
        public byte[]? KeyOf(string code)
        {
            lock (_lock)
            {
                using var cmd = Command("SELECT pubkey FROM players WHERE code = $c", new (string, object?)[] { ("$c", code) });
                return cmd.ExecuteScalar() as byte[];
            }
        }

        // the card's numbers, clamped as a card shows them (OnlineMenus.ParseLicense); nothing readable = zeros
        private static (int Points, int Wins, int Games, long Seconds, int BestWin, int BestKill) CardNumbers(string? license)
        {
            int points = 0, wins = 0, games = 0, bestWin = 0, bestKill = 0;
            long seconds = 0;
            try
            {
                using var doc = JsonDocument.Parse(license ?? "");
                JsonElement root = doc.RootElement;
                int I(string name) => root.TryGetProperty(name, out JsonElement e) && e.ValueKind == JsonValueKind.Number
                    && e.TryGetInt64(out long v) ? (int)Math.Clamp(v, 0, int.MaxValue - 1) : 0;
                points = Math.Clamp(I("RankPoints"), 0, HubRules.MaxPoints);
                wins = I("WifiWins");
                games = I("OnlineMatches");
                bestWin = I("WifiBestWinStreak");
                bestKill = I("WifiBestKillStreak");
                if (root.TryGetProperty("WifiSeconds", out JsonElement s) && s.ValueKind == JsonValueKind.Number
                    && s.TryGetDouble(out double d) && double.IsFinite(d))
                {
                    seconds = (long)Math.Clamp(d, 0, MaxSeedSeconds);
                }
            }
            catch (JsonException)
            {
            }
            catch (InvalidOperationException)
            {
            }
            return (points, wins, games, seconds, bestWin, bestKill);
        }

        // (under _lock) the hub's copy starts: each number the highest of the new card, the card stored before it and the
        // Gaming Hub's own count, so nobody loses anything the hub or any of their devices knew of before this hub
        private void SeedLocked(string code, string? before, string? card)
        {
            var a = CardNumbers(card);
            var b = CardNumbers(before);
            var hub = HubNumbers(code);
            int points = Math.Max(a.Points, Math.Max(b.Points, hub.Points));
            Exec(@"INSERT OR IGNORE INTO rank_own(code, points, wins, games, seconds, best_win, best_kill, at)
                   VALUES($c, $p, $w, $g, $s, $bw, $bk, $n)",
                ("$c", code), ("$p", points), ("$w", Math.Max(a.Wins, Math.Max(b.Wins, hub.Wins))),
                ("$g", Math.Max(a.Games, Math.Max(b.Games, hub.Games))), ("$s", Math.Max(a.Seconds, Math.Max(b.Seconds, hub.Seconds))),
                ("$bw", Math.Max(a.BestWin, Math.Max(b.BestWin, hub.BestWin))), ("$bk", Math.Max(a.BestKill, Math.Max(b.BestKill, hub.BestKill))),
                ("$n", Now));
            SetTotal(code, HubCategory.RankPoints, points); // (the Gaming Hub's stars are this copy's from now on)
        }

        // (under _lock) a player's copy, started from their stored card and the hub's count if it hasn't been yet
        private int PointsLocked(string code)
        {
            if (!HasRankOwn(code))
            {
                SeedLocked(code, Players($"SELECT {PlayerColumns} FROM players WHERE code = $c", ("$c", code)).FirstOrDefault()?.License, null);
            }
            using var cmd = Command("SELECT points FROM rank_own WHERE code = $c", new (string, object?)[] { ("$c", code) });
            return (int)Math.Clamp(Convert.ToInt64(cmd.ExecuteScalar() ?? 0L), 0, HubRules.MaxPoints);
        }

        // (under _lock) points onto the copy, kept within vanilla's 0-849, mirrored to the Gaming Hub's stars
        private void AddPointsLocked(string code, int points)
        {
            Exec("UPDATE rank_own SET points = MAX(0, MIN($max, points + $p)), at = $n WHERE code = $c",
                ("$c", code), ("$max", HubRules.MaxPoints), ("$p", points), ("$n", Now));
            using var cmd = Command("SELECT points FROM rank_own WHERE code = $c", new (string, object?)[] { ("$c", code) });
            SetTotal(code, HubCategory.RankPoints, Convert.ToInt64(cmd.ExecuteScalar() ?? 0L));
        }

        // one seat of a match the hub counts for rank (Kills: its best kill streak, for the online best)
        public sealed record RankLine(string Code, int Place, int Team, int BestKill);

        // a match the hub counts for rank: vanilla's rule against every opponent not on the player's team, from everyone's
        // points before the match (the hub's own); online (served or signed) also counts the online numbers. LAN: a pair of
        // hunters moves each other's rank in only LanPairPerDay matches a UTC day; the pairs that counted are returned.
        // Returns the codes whose rank this match moved or could have moved (every player in it), or none when a profile
        // kept off the Gaming Hub is in it
        public List<string> AddMatchRank(IReadOnlyList<RankLine> lines, bool teams, bool lan, int seconds)
        {
            lock (_lock)
            {
                if (lines.Count < 2 || lines.Any(l => _hubHidden.Contains(l.Code)))
                {
                    return new();
                }
                using var tx = _db.BeginTransaction();
                long day = Now / 86400;
                var before = lines.ToDictionary(l => l.Code, l => PointsLocked(l.Code));
                // (a LAN pair over today's limit: neither moves the other's rank this match)
                var over = new HashSet<(string, string)>();
                if (lan)
                {
                    foreach (RankLine a in lines)
                    {
                        foreach (RankLine b in lines)
                        {
                            if (string.CompareOrdinal(a.Code, b.Code) < 0 && PairCount(a.Code, b.Code, day) >= LanPairPerDay) over.Add((a.Code, b.Code));
                        }
                    }
                }
                bool Over(string x, string y) => over.Contains(string.CompareOrdinal(x, y) < 0 ? (x, y) : (y, x));
                foreach (RankLine l in lines)
                {
                    var opponents = lines.Where(o => o.Code != l.Code && !Over(l.Code, o.Code)).Select(o => (before[o.Code], o.Place, o.Team));
                    int after = HubRules.After(before[l.Code], l.Place, l.Team, teams, opponents);
                    AddPointsLocked(l.Code, after - before[l.Code]);
                    if (!lan)
                    {
                        bool won = l.Place == 0;
                        long run = Stat(l.Code, StatTotal, WinRun); // (AddMatchStats ran first for a served or signed online match)
                        Exec(@"UPDATE rank_own SET wins = wins + $w, games = games + 1, seconds = seconds + $s,
                                 best_win = MAX(best_win, $bw), best_kill = MAX(best_kill, $bk), at = $n WHERE code = $c",
                            ("$c", l.Code), ("$w", won ? 1 : 0), ("$s", Math.Clamp(seconds, 0, 86400)), ("$bw", won ? run : 0),
                            ("$bk", Math.Max(0, l.BestKill)), ("$n", Now));
                    }
                }
                if (lan)
                {
                    foreach (RankLine a in lines)
                    {
                        foreach (RankLine b in lines)
                        {
                            if (string.CompareOrdinal(a.Code, b.Code) < 0 && !over.Contains((a.Code, b.Code))
                                && !(teams && a.Team >= 0 && a.Team == b.Team))
                            {
                                Exec(@"INSERT INTO rank_pairs(a, b, day, n) VALUES($a, $b, $d, 1)
                                       ON CONFLICT(a, b, day) DO UPDATE SET n = n + 1", ("$a", a.Code), ("$b", b.Code), ("$d", day));
                            }
                        }
                    }
                }
                tx.Commit();
                return lines.Select(l => l.Code).ToList();
            }
        }

        // (under _lock) LAN matches this pair counted for rank on that UTC day
        private int PairCount(string a, string b, long day)
        {
            using var cmd = Command("SELECT n FROM rank_pairs WHERE a = $a AND b = $b AND day = $d",
                new (string, object?)[] { ("$a", a), ("$b", b), ("$d", day) });
            return (int)Convert.ToInt64(cmd.ExecuteScalar() ?? 0L);
        }

        public int LanPairToday(string a, string b)
        {
            lock (_lock)
            {
                return string.CompareOrdinal(a, b) < 0 ? PairCount(a, b, Now / 86400) : PairCount(b, a, Now / 86400);
            }
        }

        // (under _lock) the Gaming Hub's own counts of this player
        private (int Points, int Wins, int Games, long Seconds, int BestWin, int BestKill) HubNumbers(string code)
        {
            var v = new Dictionary<string, long>();
            using (var cmd = Command(@"SELECT key, value FROM stats WHERE code = $c AND cat = $t AND key IN ($p, $w, $g, $s, $bw, $bk)",
                new (string, object?)[] { ("$c", code), ("$t", StatTotal), ("$p", HubCategory.RankPoints), ("$w", Wins),
                    ("$g", HubCategory.Games), ("$s", Seconds), ("$bw", HubCategory.WinStreak), ("$bk", HubCategory.KillStreak) }))
            using (var r = cmd.ExecuteReader())
            {
                while (r.Read())
                {
                    v[r.GetString(0)] = r.GetInt64(1);
                }
            }
            int N(string key) => (int)Math.Clamp(v.GetValueOrDefault(key), 0, int.MaxValue - 1);
            return (Math.Clamp(N(HubCategory.RankPoints), 0, HubRules.MaxPoints), N(Wins), N(HubCategory.Games),
                Math.Max(0, v.GetValueOrDefault(Seconds)), N(HubCategory.WinStreak), N(HubCategory.KillStreak));
        }

        // (under _lock)
        private void SetTotal(string code, string key, long n) => Exec(@"INSERT INTO stats(code, cat, key, value) VALUES($c, $t, $k, $n)
                   ON CONFLICT(code, cat, key) DO UPDATE SET value = $n", ("$c", code), ("$t", StatTotal), ("$k", key), ("$n", n));

        // the hub's online numbers for this player; null = the device's own (no copy yet, or kept off the Gaming Hub)
        public OnlineRank? Rank(string code)
        {
            lock (_lock)
            {
                if (_hubHidden.Contains(code))
                {
                    return null;
                }
                using var cmd = Command("SELECT points, wins, games, seconds, best_win, best_kill FROM rank_own WHERE code = $c",
                    new (string, object?)[] { ("$c", code) });
                using var r = cmd.ExecuteReader();
                if (!r.Read())
                {
                    return null;
                }
                static int I(long n) => (int)Math.Clamp(n, 0, int.MaxValue - 1);
                int points = (int)Math.Clamp(r.GetInt64(0), 0, HubRules.MaxPoints);
                return new OnlineRank(points, HubRules.Level(points), I(r.GetInt64(1)), I(r.GetInt64(2)), Math.Max(0, r.GetInt64(3)),
                    I(r.GetInt64(4)), I(r.GetInt64(5)));
            }
        }

        // the hub's verified totals for a card other players see: kills from the Gaming Hub's counts (online and served)
        public (long Kills, long Headshots, long AltKills) VerifiedKills(string code)
        {
            lock (_lock)
            {
                return (Stat(code, StatTotal, Kills), Stat(code, StatTotal, HubCategory.Headshots), Stat(code, StatTotal, HubCategory.AltKills));
            }
        }

        // the test hub's switch (count_dev_apps beside the db): profiles hidden only for being a dev build count again
        public int UnhideDevBuilds()
        {
            lock (_lock)
            {
                var codes = new List<string>();
                using (var cmd = Command("SELECT code FROM hub_hidden WHERE why IN ('app android-dev', 'app desktop-dev')", Array.Empty<(string, object?)>()))
                using (var r = cmd.ExecuteReader())
                {
                    while (r.Read()) codes.Add(r.GetString(0));
                }
                foreach (string c in codes)
                {
                    Exec("DELETE FROM hub_hidden WHERE code = $c", ("$c", c));
                    _hubHidden.Remove(c);
                }
                return codes.Count;
            }
        }
    }
}
