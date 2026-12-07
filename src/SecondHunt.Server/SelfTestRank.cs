using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.Data.Sqlite;
using MphRecomp.Online;

namespace SecondHunt.Server
{
    // 0.13.1: the online rank the server keeps from every device's changes (StoreRank.cs, HubRank.cs, docs/PROFILE_SYNC.md
    // Phase 3): an older app's upload starts nothing, the first upload that reports changes starts the server's copy from
    // the highest of that card, the stored card and the hub's count (its own changes only marked taken), later uploads add
    // each change once and can't move it otherwise, the hub stops recounting a kept player's star points (an older app's
    // still recounted), points stay within 0-850, a dev build's profile keeps its own, it survives a restart, and
    // delete_profile takes it away
    public static partial class SelfTest
    {
        private static string Card(int points, int wins, int games, double seconds, int bestWin = 0, int bestKill = 0, int kills = 0)
            => JsonSerializer.Serialize(new
            {
                V = 1, RankPoints = points, WifiWins = wins, OnlineMatches = games, WifiSeconds = seconds, WifiBestWinStreak = bestWin,
                WifiBestKillStreak = bestKill, BipedKills = kills, Disconnects = 3,
            });

        private static (int Points, int Level, int Wins, int Games, double Seconds, int BestWin, int BestKill, int Kills, bool Server) Read(string? license)
        {
            if (license == null)
            {
                return default;
            }
            using var doc = JsonDocument.Parse(license);
            JsonElement r = doc.RootElement;
            int I(string n) => r.TryGetProperty(n, out JsonElement e) ? e.GetInt32() : -1;
            return (I("RankPoints"), I("RankLevel"), I("WifiWins"), I("OnlineMatches"),
                r.TryGetProperty("WifiSeconds", out JsonElement s) ? s.GetDouble() : -1, I("WifiBestWinStreak"), I("WifiBestKillStreak"),
                I("BipedKills"), r.TryGetProperty("ServerRank", out JsonElement sr) && sr.GetBoolean());
        }

        private static RankChange Change(string id, int points = 0, int wins = 0, int matches = 0, long seconds = 0, int bestWin = 0, int bestKill = 0)
            => new() { Id = id, Points = points, Wins = wins, Matches = matches, Seconds = seconds, BestWin = bestWin, BestKill = bestKill };

        private static async Task RankTests(string dir)
        {
            string db = Path.Combine(dir, "rank.db");
            (WebApplication app, Uri uri) = await Start(db);
            OnlineIdentity va = OnlineIdentity.Create(), ne = OnlineIdentity.Create(), dv = OnlineIdentity.Create(), fl = OnlineIdentity.Create();
            OnlineClient a = await Connect(uri, va, "Veteran");
            Check(!a.RankOwned && a.ServerAtLeast(RankChange.SinceServer), "rank: no server rank before the first license upload");
            // an older app's upload (no RankLedger): stored as before, no server copy
            await a.RequestAsync<OkMsg>(new SetLicenseReq { License = Card(300, 40, 100, 30000, 5, 6) });
            await a.DisposeAsync();
            a = await Connect(uri, va, "Veteran");
            Check(!a.RankOwned && Read(a.Me.License) is { Points: 300, Server: false }, "rank: an older app's upload starts no server copy");

            // the first upload that reports changes: each number the higher of this card and the stored one; the changes it
            // carries are in the card already (taken, not added)
            await a.RequestAsync<OkMsg>(new SetLicenseReq
            {
                License = Card(250, 50, 120, 36000, 7, 9, kills: 40), RankLedger = true, Rank = new() { Change("c0", points: 5, wins: 1) },
            });
            await a.DisposeAsync();
            a = await Connect(uri, va, "Veteran");
            var mine = Read(a.Me.License);
            Check(a.RankOwned && mine is { Points: 300, Level: 2, Wins: 50, Games: 120, Seconds: 36000, BestWin: 7, BestKill: 9, Server: true },
                $"rank: the first reporting upload starts the copy from the higher numbers, the welcome says so ({a.Me.License})");

            // a later upload (another device's older copy, an edited file) moves the rest of the card, not the online numbers;
            // a change already taken isn't added again
            await a.RequestAsync<OkMsg>(new SetLicenseReq { License = Card(850, 9999, 9999, 9e6, 99, 99, kills: 41), RankLedger = true, Rank = new() { Change("c0", points: 5, wins: 1) } });
            await a.DisposeAsync();
            a = await Connect(uri, va, "Veteran");
            mine = Read(a.Me.License);
            Check(mine is { Points: 300, Wins: 50, Games: 120, Seconds: 36000, BestWin: 7, BestKill: 9, Kills: 41 },
                $"rank: a later upload can't move the online numbers, the rest of the card goes up ({a.Me.License})");

            // the device's changes: an online match (+10, a win), a LAN match (-3: LAN moves rank, as vanilla), each id once
            await a.RequestAsync<OkMsg>(new SetLicenseReq
            {
                License = Card(0, 0, 0, 0), RankLedger = true,
                Rank = new() { Change("c1", 10, 1, 1, 240, 7, 12), Change("c1", 10, 1, 1, 240, 7, 12), Change("c2", -3) },
            });
            await a.RequestAsync<OkMsg>(new SetLicenseReq { License = Card(0, 0, 0, 0), RankLedger = true, Rank = new() { Change("c1", 10, 1, 1, 240, 7, 12) } });
            OnlineClient b = await Connect(uri, ne, "Newcomer");
            PlayerCard? seen = (await b.RequestAsync<PlayersMsg>(new SearchReq { Query = a.Me.Code })).Players.FirstOrDefault();
            Check(Read(seen?.License) is { Points: 307, Wins: 51, Games: 121, Seconds: 36240, BestWin: 7, BestKill: 12, Server: true },
                $"rank: each change is added once, another player's view of the card carries it ({seen?.License})");

            // an online match the hub counts: the kept player's star points aren't recounted (their device reports the match),
            // an older app's player is (level 0 beats level 2: +7)
            await b.RequestAsync<OkMsg>(new SetLicenseReq { License = Card(0, 0, 0, 0) });
            var info = new GameInfo { Mode = "Battle", Arena = "Combat Hall", MaxPlayers = 4, Public = true, Version = "rom1/sim3" };
            string id = (await a.RequestAsync<GameMsg>(new HostGameReq { Info = info })).Game.Id;
            await b.RequestAsync<GameMsg>(new JoinGameReq { GameId = id, Version = "rom1/sim3" });
            await a.RequestAsync<OkMsg>(new StartGameReq { Started = true });
            MatchResultReq match = Result(id, (a, 1), (b, 0));
            match.Seconds = 240;
            await a.RequestAsync<OkMsg>(match);
            StatsMsg aStats = await b.RequestAsync<StatsMsg>(new StatsReq { Code = a.Me.Code });
            StatsMsg bStats = await a.RequestAsync<StatsMsg>(new StatsReq { Code = b.Me.Code });
            seen = (await b.RequestAsync<PlayersMsg>(new SearchReq { Query = a.Me.Code })).Players.FirstOrDefault();
            Check(aStats.Totals[HubCategory.RankPoints] == 307 && bStats.Totals[HubCategory.RankPoints] == 7 && Read(seen?.License) is { Points: 307, Games: 121 },
                $"rank: the hub recounts only an older app's star points ({aStats.Totals[HubCategory.RankPoints]}, {bStats.Totals[HubCategory.RankPoints]})");

            // that player's first reporting upload: the hub's count (7) is higher than their card (2): nothing lost
            await b.RequestAsync<OkMsg>(new SetLicenseReq { License = Card(2, 0, 0, 0), RankLedger = true, Rank = new() });
            await b.DisposeAsync();
            b = await Connect(uri, ne, "Newcomer");
            Check(b.RankOwned && Read(b.Me.License) is { Points: 7, Wins: 1, Games: 1, Seconds: 240 },
                $"rank: the copy starts from the hub's count when it's higher ({b.Me.License})");

            // a quit penalty is a change like any other; points stay within 0-850
            await a.RequestAsync<OkMsg>(new SetLicenseReq { License = Card(0, 0, 0, 0), RankLedger = true, Rank = new() { Change("q1", -4) } });
            OnlineClient f = await Connect(uri, fl, "Floor");
            await f.RequestAsync<OkMsg>(new SetLicenseReq { License = Card(10, 0, 0, 0), RankLedger = true });
            await f.RequestAsync<OkMsg>(new SetLicenseReq { License = Card(10, 0, 0, 0), RankLedger = true, Rank = new() { Change("f1", -50, wins: -5) } });
            int afterQuit = Read((await b.RequestAsync<PlayersMsg>(new SearchReq { Query = a.Me.Code })).Players.First().License).Points;
            var floor = Read((await b.RequestAsync<PlayersMsg>(new SearchReq { Query = f.Me.Code })).Players.First().License);
            await f.RequestAsync<OkMsg>(new SetLicenseReq { License = Card(10, 0, 0, 0), RankLedger = true, Rank = new() { Change("f2", 9999) } });
            var cap = Read((await b.RequestAsync<PlayersMsg>(new SearchReq { Query = f.Me.Code })).Players.First().License);
            Check(afterQuit == 303 && floor is { Points: 0, Wins: 0 } && cap is { Points: 850, Level: 4 },
                $"rank: a quit penalty comes off once, points stay within 0-850 ({afterQuit}, {floor.Points}, {cap.Points})");

            // a dev build's profile is off the Gaming Hub: its own license, no server rank, its changes taken as nothing
            OnlineClient d = await Connect(uri, dv, "DevBuild", app: "android-dev");
            await d.RequestAsync<OkMsg>(new SetLicenseReq { License = Card(500, 5, 6, 60), RankLedger = true, Rank = new() { Change("d1", 20) } });
            await d.DisposeAsync();
            d = await Connect(uri, dv, "DevBuild", app: "android-dev");
            Check(!d.RankOwned && Read(d.Me.License) is { Points: 500, Wins: 5, Server: false }, "rank: a dev build's profile keeps its own rank");

            // a restart keeps it
            string aCode = a.Me.Code;
            foreach (OnlineClient c in new[] { a, b, d, f })
            {
                await c.DisposeAsync();
            }
            await app.StopAsync();
            await app.DisposeAsync();
            (app, uri) = await Start(db);
            a = await Connect(uri, va, "Veteran");
            Check(a.RankOwned && Read(a.Me.License).Points == 303, "rank: the server's copy survives a restart");

            // delete_profile takes the server rank with it
            await a.RequestAsync<OkMsg>(new DeleteProfileReq());
            await a.DisposeAsync();
            await app.StopAsync();
            await app.DisposeAsync();
            using (var conn = new SqliteConnection($"Data Source={db}"))
            {
                conn.Open();
                using SqliteCommand cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT (SELECT COUNT(*) FROM rank_own WHERE code = $c) + (SELECT COUNT(*) FROM rank_taken WHERE code = $c)";
                cmd.Parameters.AddWithValue("$c", aCode);
                Check((long)cmd.ExecuteScalar()! == 0, "rank: delete_profile removes the server rank");
            }
            SqliteConnection.ClearAllPools();
        }
    }
}
