using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using MphRecomp.Online;

namespace SecondHunt.Server
{
    // Online rank kept by the server (server 0.13.1; docs/PROFILE_SYNC.md Phase 3, §12). The rule stays vanilla's, worked out
    // on the device after every match, LAN and online alike (owner 2026-12-03: "I want to have it be whatever vanilla mph is
    // for now"; this replaces 0.13.0's "online only", which recounted only the matches the hub saw and so undid the rest at
    // the next login). Each device reports every change it made (SetLicenseReq.Rank: a match, a quit penalty, a save import)
    // and the server adds each one once (rank_taken), so the server's copy is every device's play together and a profile
    // copied to a new device (Windows to Linux, CLOUD SAVE, RESTORE) can't add them up twice or roll a loss back.
    //   rank_own: the server's copy of a player's online numbers. It starts at the player's first upload from an app that
    //   reports its changes (SetLicenseReq.RankLedger), from the higher of each number on that card, the card stored
    //   before it and the Gaming Hub's own count (owner 2026-12-03 "avoid losing anything": not at the server's start,
    //   which missed what devices gained after their last login). That card already holds the changes it carries, so
    //   those are only marked taken. After that only changes move it; a license upload never does.
    // Profiles kept off the Gaming Hub (dev builds, test tools: hub_hidden) keep their device's own rank (Rank = null).
    // Players whose app doesn't report changes yet keep theirs too, and the Gaming Hub counts their star points from match
    // results as before (StoreStats.AddMatchStats); an owned player's star points are this copy's.
    public sealed partial class Store
    {
        public sealed record OnlineRank(int Points, int Level, int WifiWins, int OnlineMatches, long WifiSeconds, int BestWin, int BestKill);

        private const long MaxSeedSeconds = 100L * 365 * 86400;
        private const int MaxChangeCount = 1_000_000; // (a change's wins or matches: a save import adds a cart's at once)
        private static readonly long RankTakenKeep = 400L * 86400; // (a change id is remembered this long: a copy sent later is still known)

        private void CreateRankTables()
        {
            Exec(@"DROP TABLE IF EXISTS rank_seed;
                   CREATE TABLE IF NOT EXISTS rank_own(
                     code TEXT PRIMARY KEY, points INTEGER NOT NULL, wins INTEGER NOT NULL, games INTEGER NOT NULL,
                     seconds INTEGER NOT NULL, best_win INTEGER NOT NULL, best_kill INTEGER NOT NULL, at INTEGER NOT NULL);
                   CREATE TABLE IF NOT EXISTS rank_taken(code TEXT NOT NULL, id TEXT NOT NULL, at INTEGER NOT NULL, PRIMARY KEY(code, id));");
            // (rank_seed: 0.13.0's head start, on the test hub only; the live hub never had it)
            Exec("DELETE FROM rank_taken WHERE at < $t", ("$t", Now - RankTakenKeep));
        }

        // a license upload from an app that reports its rank changes: the first one starts the server's copy (`before` = the
        // card stored until now, `card` = this upload's), later ones add each change not taken yet. A profile kept off the
        // Gaming Hub: nothing (its rank stays the device's). Returns how many changes moved the server's copy
        public int TakeRankChanges(string code, string? before, string card, IReadOnlyList<RankChange> changes)
        {
            lock (_lock)
            {
                if (_hubHidden.Contains(code))
                {
                    return 0;
                }
                using var tx = _db.BeginTransaction();
                bool owned = HasRankOwn(code);
                if (!owned)
                {
                    SeedLocked(code, before, card); // (this card holds the changes it carries: marked taken below, not added)
                }
                int moved = 0;
                foreach (RankChange c in changes.Take(RankChange.MaxPerUpload))
                {
                    if (c.Id is not { Length: > 0 and <= 64 } id || RankTaken(code, id))
                    {
                        continue;
                    }
                    if (owned)
                    {
                        AddChangeLocked(code, c);
                        moved++;
                    }
                    Exec("INSERT OR IGNORE INTO rank_taken(code, id, at) VALUES($c, $i, $n)", ("$c", code), ("$i", id), ("$n", Now));
                }
                tx.Commit();
                return moved;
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

        // (under _lock) the server's copy starts: each number the highest of the new card, the card stored before it and the
        // Gaming Hub's own count, so nobody loses anything the server or any of their devices knew of
        private void SeedLocked(string code, string? before, string card)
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

        // (under _lock) one change onto the server's copy: points kept within vanilla's 0-849, counts never under 0, bests the larger
        private void AddChangeLocked(string code, RankChange c)
        {
            int Count(int n) => Math.Clamp(n, -MaxChangeCount, MaxChangeCount);
            Exec(@"UPDATE rank_own SET points = MAX(0, MIN($max, points + $p)), wins = MAX(0, wins + $w), games = MAX(0, games + $g),
                     seconds = MAX(0, seconds + $s), best_win = MAX(best_win, $bw), best_kill = MAX(best_kill, $bk), at = $n
                   WHERE code = $c",
                ("$c", code), ("$max", HubRules.MaxPoints), ("$p", Math.Clamp(c.Points, -HubRules.MaxPoints, HubRules.MaxPoints)),
                ("$w", Count(c.Wins)), ("$g", Count(c.Matches)), ("$s", Math.Clamp(c.Seconds, -MaxSeedSeconds, MaxSeedSeconds)),
                ("$bw", Math.Clamp(c.BestWin, 0, MaxChangeCount)), ("$bk", Math.Clamp(c.BestKill, 0, MaxChangeCount)), ("$n", Now));
            using var cmd = Command("SELECT points FROM rank_own WHERE code = $c", new (string, object?)[] { ("$c", code) });
            SetTotal(code, HubCategory.RankPoints, Convert.ToInt64(cmd.ExecuteScalar()));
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

        // the server's online numbers for this player; null = the device's own (no copy yet, or kept off the Gaming Hub)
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
    }
}
