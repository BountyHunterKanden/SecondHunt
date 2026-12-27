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
    // 0.13.6: the hub's own rank (StoreRank.cs, HubRank.cs, HubRecords.SignedResult; docs/PROFILE_SYNC.md §19). The copy
    // starts from the highest of card, stored card and hub count; afterwards an upload can't move it; a device's changes
    // only get verdicts (a quit penalty comes off once, an older app's change or an unsigned match's is refused, a match
    // waits for its signed result); a result every player signed moves rank once whoever sends it; a forged, missing or
    // altered signature moves nothing; a LAN pair counts 5 matches a day; a hunter who has never logged in parks the result
    // until they do; an online signed result counts the Gaming Hub's stats once; cards other players see carry only what
    // the hub checked; an older app keeps its own rank and its plain reports still count head to head; a dev build is off
    // the hub unless the test hub's count_dev_apps file says otherwise; a restart keeps it, delete_profile removes it
    public static partial class SelfTest
    {
        private static string Card(int points, int wins, int games, double seconds, int bestWin = 0, int bestKill = 0, int kills = 0,
            int lanWins = 0)
            => JsonSerializer.Serialize(new
            {
                V = 1, RankPoints = points, WifiWins = wins, OnlineMatches = games, WifiSeconds = seconds, WifiBestWinStreak = bestWin,
                WifiBestKillStreak = bestKill, BipedKills = kills, Disconnects = 3, WirelessWins = lanWins, LocalMatches = lanWins * 2,
            });

        private static JsonElement CardOf(string? license) => JsonDocument.Parse(license ?? "{}").RootElement.Clone();

        private static int Num(string? license, string name)
            => CardOf(license).TryGetProperty(name, out JsonElement e) && e.ValueKind == JsonValueKind.Number ? (int)e.GetDouble() : -1;

        private static RankChange Change(string id, string? kind, int points = 0, string? match = null)
            => new() { Id = id, Kind = kind, Points = points, Match = match };

        // the license upload a 0.13.6 app makes: the hub's numbers and the verdicts back
        private static Task<LicenseRankMsg> Upload(OnlineClient c, string card, params RankChange[] changes)
            => c.RequestAsync<LicenseRankMsg>(new SetLicenseReq { License = card, RankLedger = true, Verdicts = true, Rank = changes.ToList() });

        private static async Task<int> PointsOf(OnlineClient viewer, string code)
            => Num((await viewer.RequestAsync<PlayerMsg>(new GetPlayerReq { Code = code })).Player.License, "RankPoints");

        // a result every row signed (rows in seat order)
        private static MatchResultReq SignedResult(bool lan, string gameId, params (OnlineIdentity Id, int Place)[] rows)
        {
            var r = new MatchResultReq
            {
                GameId = gameId, Lan = lan, MatchKey = Guid.NewGuid().ToString("N"), Seconds = 300,
                Rows = rows.Select((x, i) => new ResultRow { Code = x.Id.FriendCode, Place = x.Place, Seat = i }).ToList(),
            };
            byte[] statement = ResultSigning.Statement(r);
            r.Sigs = rows.Select(x => ResultSigning.Sign(x.Id, statement)).ToList();
            return r;
        }

        private static int Expect(int me, int place, params (int Points, int Place)[] others)
            => HubRules.After(me, place, -1, false, others.Select(o => (o.Points, o.Place, -1)));

        private static async Task RankTests(string dir)
        {
            string db = Path.Combine(dir, "rank.db");
            (WebApplication app, Uri uri) = await Start(db);
            OnlineIdentity va = OnlineIdentity.Create(), ne = OnlineIdentity.Create(), ol = OnlineIdentity.Create(), dv = OnlineIdentity.Create(),
                nv = OnlineIdentity.Create(), fk = OnlineIdentity.Create(), on = OnlineIdentity.Create();

            // ---- the copy starts once, from the highest numbers; afterwards an upload can't move it ----
            OnlineClient a = await Connect(uri, va, "Veteran");
            Check(a.RankOwned && a.ServerAtLeast(ResultSigning.SinceServer), "rank: a 0.13.6 app is told the hub keeps its rank");
            LicenseRankMsg up = await Upload(a, Card(300, 40, 100, 30000, 5, 6, kills: 40, lanWins: 9));
            Check(up.Rank is { Points: 300, Level: 2, WifiWins: 40, OnlineMatches: 100, WifiSeconds: 30000, BestWin: 5, BestKill: 6 },
                $"rank: the first upload starts the hub's copy from the card ({JsonSerializer.Serialize(up.Rank)})");
            up = await Upload(a, Card(849, 9999, 9999, 9e6, 99, 99, kills: 41, lanWins: 9));
            Check(up.Rank is { Points: 300, WifiWins: 40, OnlineMatches: 100 }, "rank: a later upload (an edited file) can't move the hub's numbers");

            // ---- verdicts: an older app's change and an unsigned match's are refused, a quit penalty comes off once, a served
            //      match is in the numbers already, a match waits for its signed result ----
            up = await Upload(a, Card(849, 0, 0, 0, lanWins: 9), Change("old1", null, 20), Change("m0", RankChange.MatchKind, 15),
                Change("q1", RankChange.Quit, -4), Change("q1", RankChange.Quit, -4), Change("q2", RankChange.Quit, 50),
                Change("s1", RankChange.Served, 9), Change("w1", RankChange.MatchKind, 7, match: "no-such-match"));
            Check(up.Refused.Contains("old1") && up.Refused.Contains("m0") && up.Taken.Contains("q1") && up.Taken.Contains("q2")
                && up.Taken.Contains("s1") && up.Waiting.SequenceEqual(new[] { "w1" }) && up.Rank?.Points == 296,
                $"rank: verdicts (refused {string.Join(",", up.Refused)}; taken {string.Join(",", up.Taken)}; waiting {string.Join(",", up.Waiting)}; {up.Rank?.Points})");
            up = await Upload(a, Card(0, 0, 0, 0, lanWins: 9), Change("q1", RankChange.Quit, -4));
            Check(up.Rank?.Points == 296 && up.Taken.Contains("q1"), "rank: a quit penalty sent again comes off only once");

            // ---- an older app: its own rank, its plain LAN report still counts head to head ----
            OnlineClient o = await Connect(uri, ol, "OldApp", oldApp: true);
            Check(!o.RankOwned, "rank: an older app keeps its own rank (no RankOwned)");
            OkMsg oldUp = await o.RequestAsync<OkMsg>(new SetLicenseReq { License = Card(120, 3, 9, 900), RankLedger = true, Rank = new() { Change("x", null, 30) } });
            OkMsg plain = await o.RequestAsync<OkMsg>(new MatchResultReq
            {
                Lan = true, MatchKey = Guid.NewGuid().ToString("N"),
                Rows = new() { new ResultRow { Code = o.Me.Code, Place = 0 }, new ResultRow { Code = a.Me.Code, Place = 1 } },
            });
            Check(oldUp.Done && plain.Done && await PointsOf(a, o.Me.Code) == 120 && await PointsOf(o, a.Me.Code) == 296,
                "rank: an older app's upload and plain LAN report work as before and move no rank");

            // ---- a LAN result both signed: rank moves once, whoever sends it ----
            OnlineClient b = await Connect(uri, ne, "Newcomer");
            await Upload(b, Card(0, 0, 0, 0));
            MatchResultReq lan1 = SignedResult(true, "", (va, 1), (ne, 0));
            ResultVerdictMsg v1 = await b.RequestAsync<ResultVerdictMsg>(lan1);
            lan1.Copy = true;
            ResultVerdictMsg v1again = await a.RequestAsync<ResultVerdictMsg>(lan1);
            int aAfter = Expect(296, 1, (0, 0)), bAfter = Expect(0, 0, (296, 1));
            int aNow = await PointsOf(b, a.Me.Code), bNow = await PointsOf(a, b.Me.Code);
            HeadToHeadInfo? rec = (await a.RequestAsync<PlayerMsg>(new GetPlayerReq { Code = b.Me.Code })).Player.Record;
            Check(v1.Verdict == ResultVerdictMsg.Counted && v1again.Verdict == ResultVerdictMsg.Already && aNow == aAfter && bNow == bAfter
                && bNow > 0 && rec?.Rounds == 1,
                $"rank: a signed LAN result counts once ({v1.Verdict}/{v1again.Verdict}; {aNow}={aAfter}, {bNow}={bAfter}; rounds {rec?.Rounds})");
            up = await Upload(a, Card(0, 0, 0, 0), Change("lan1", RankChange.MatchKind, -9, match: lan1.MatchKey));
            Check(up.Taken.Contains("lan1") && up.Rank?.Points == aAfter, "rank: the device's change for a counted match is taken");

            // ---- the host's unsigned report and the signed set of one match, either order (the host's app closed mid-swap
            //      sends the plain one at the next login): head to head counts once, rank moves only from the signed set ----
            OnlineIdentity h1 = OnlineIdentity.Create(), h2 = OnlineIdentity.Create(), h3 = OnlineIdentity.Create();
            OnlineClient c1 = await Connect(uri, h1, "HostOne"), c2 = await Connect(uri, h2, "GuestTwo"), c3 = await Connect(uri, h3, "GuestThree");
            await Upload(c1, Card(0, 0, 0, 0));
            await Upload(c2, Card(0, 0, 0, 0));
            await Upload(c3, Card(0, 0, 0, 0));
            MatchResultReq first = SignedResult(true, "", (h1, 0), (h2, 1));
            MatchResultReq plainOf = Result("", (c1, 0), (c2, 1));
            plainOf.Lan = true;
            plainOf.MatchKey = first.MatchKey;
            OkMsg plainBefore = await c1.RequestAsync<OkMsg>(plainOf);
            ResultVerdictMsg signedAfter = await c1.RequestAsync<ResultVerdictMsg>(first);
            HeadToHeadInfo? r12 = (await c1.RequestAsync<PlayerMsg>(new GetPlayerReq { Code = c2.Me.Code })).Player.Record;
            int p1 = await PointsOf(c2, c1.Me.Code);
            Check(plainBefore.Done && signedAfter.Verdict == ResultVerdictMsg.Counted && r12?.Rounds == 1 && p1 == Expect(0, 0, (0, 1)),
                $"rank: the plain report then the signed set: head to head once, rank from the set ({signedAfter.Verdict}; rounds {r12?.Rounds}; {p1})");
            MatchResultReq second = SignedResult(true, "", (h1, 0), (h3, 1));
            MatchResultReq plainLate = Result("", (c1, 0), (c3, 1));
            plainLate.Lan = true;
            plainLate.MatchKey = second.MatchKey;
            ResultVerdictMsg signedFirst = await c1.RequestAsync<ResultVerdictMsg>(second);
            OkMsg plainLater = await c1.RequestAsync<OkMsg>(plainLate);
            HeadToHeadInfo? r13 = (await c1.RequestAsync<PlayerMsg>(new GetPlayerReq { Code = c3.Me.Code })).Player.Record;
            Check(signedFirst.Verdict == ResultVerdictMsg.Counted && !plainLater.Done && r13?.Rounds == 1,
                $"rank: the signed set then the plain report: the plain one counts nothing ({plainLater.Done}; rounds {r13?.Rounds})");

            // ---- forged, missing and altered signatures move nothing ----
            MatchResultReq forged = SignedResult(true, "", (va, 1), (ne, 0));
            byte[] st = ResultSigning.Statement(forged);
            forged.Rows[1].Place = 0;
            forged.Sigs![0] = ResultSigning.Sign(fk, st);
            forged.Sigs[0].Code = va.FriendCode; // (someone else's key claiming the Veteran's code)
            MatchResultReq missing = SignedResult(true, "", (va, 1), (ne, 0));
            missing.Sigs!.RemoveAt(0);
            MatchResultReq altered = SignedResult(true, "", (va, 1), (ne, 0));
            altered.Rows[0].Place = 0;
            altered.Rows[1].Place = 1; // (the places changed after both signed)
            var verdicts = new List<string>();
            foreach (MatchResultReq bad in new[] { forged, missing, altered })
            {
                verdicts.Add((await b.RequestAsync<ResultVerdictMsg>(bad)).Verdict);
            }
            Check(verdicts.All(x => x == ResultVerdictMsg.Refused) && await PointsOf(b, a.Me.Code) == aAfter && await PointsOf(a, b.Me.Code) == bAfter,
                $"rank: forged, missing and altered signatures are refused and move nothing ({string.Join(",", verdicts)})");

            // ---- LAN pair limit: the first 5 matches a day of a pair count, the rest don't ----
            for (int i = 0; i < Store.LanPairPerDay - 1; i++)
            {
                await a.RequestAsync<ResultVerdictMsg>(SignedResult(true, "", (va, 0), (ne, 1)));
            }
            int aFive = await PointsOf(b, a.Me.Code), bFive = await PointsOf(a, b.Me.Code);
            ResultVerdictMsg sixth = await a.RequestAsync<ResultVerdictMsg>(SignedResult(true, "", (va, 0), (ne, 1)));
            Check(sixth.Verdict == ResultVerdictMsg.Counted && await PointsOf(b, a.Me.Code) == aFive && await PointsOf(a, b.Me.Code) == bFive
                && aFive != aAfter,
                $"rank: a LAN pair's 6th match of the day moves no rank ({aAfter} -> {aFive}, then {await PointsOf(b, a.Me.Code)})");

            // ---- a hunter who has never been online: the result waits until their first login, then counts ----
            MatchResultReq withNew = SignedResult(true, "", (va, 1), (nv, 0));
            ResultVerdictMsg parked = await a.RequestAsync<ResultVerdictMsg>(withNew);
            up = await Upload(a, Card(0, 0, 0, 0), Change("p1", RankChange.MatchKind, -5, match: withNew.MatchKey));
            Check(parked.Verdict == ResultVerdictMsg.Waiting && up.Waiting.Contains("p1") && up.Rank?.Points == aFive,
                $"rank: a result with a never-online hunter waits ({parked.Verdict}, {up.Rank?.Points})");
            OnlineClient n = await Connect(uri, nv, "Neverland");
            up = await Upload(a, Card(0, 0, 0, 0), Change("p1", RankChange.MatchKind, -5, match: withNew.MatchKey));
            int aParked = Expect(aFive, 1, (0, 0));
            long nStars = (await a.RequestAsync<StatsMsg>(new StatsReq { Code = n.Me.Code })).Totals.GetValueOrDefault(HubCategory.RankPoints);
            Check(up.Taken.Contains("p1") && up.Rank?.Points == aParked && nStars == Expect(0, 0, (aFive, 1)),
                $"rank: at that hunter's first login it counts ({up.Rank?.Points}={aParked})");

            // ---- an online match all signed: rank + the Gaming Hub once; the guest's copy and the host's plain report don't
            //      count it again; an unsigned online report counts the hub's stats but no rank ----
            OnlineClient c = await Connect(uri, on, "Onliner");
            await Upload(c, Card(0, 0, 0, 0));
            var info = new GameInfo { Mode = "Battle", Arena = "Combat Hall", MaxPlayers = 4, Public = true, Version = "rom1/sim3" };
            string id = (await a.RequestAsync<GameMsg>(new HostGameReq { Info = info })).Game.Id;
            await c.RequestAsync<GameMsg>(new JoinGameReq { GameId = id, Version = "rom1/sim3" });
            await a.RequestAsync<OkMsg>(new StartGameReq { Started = true });
            int aOnline = await PointsOf(c, a.Me.Code);
            MatchResultReq online = SignedResult(false, id, (va, 0), (on, 1));
            online.Rows[0].Stats = new ResultStats { Hunter = "samus", Kills = 7, BestStreak = 4 };
            online.Rows[1].Stats = new ResultStats { Hunter = "kanden", Kills = 2 };
            byte[] onlineSt = ResultSigning.Statement(online); // (stats aren't signed: the places are)
            ResultVerdictMsg ov = await a.RequestAsync<ResultVerdictMsg>(online);
            online.Copy = true;
            ResultVerdictMsg ovCopy = await c.RequestAsync<ResultVerdictMsg>(online);
            online.Copy = false;
            online.Sigs = null;
            OkMsg ovPlain = await a.RequestAsync<OkMsg>(online);
            StatsMsg cs = await a.RequestAsync<StatsMsg>(new StatsReq { Code = c.Me.Code });
            up = await Upload(a, Card(0, 0, 0, 0));
            Check(ov.Verdict == ResultVerdictMsg.Counted && ovCopy.Verdict == ResultVerdictMsg.Already && !ovPlain.Done
                && cs.Totals.GetValueOrDefault(HubCategory.Games) == 1 && up.Rank is { OnlineMatches: 101, WifiWins: 41, BestKill: 6 }
                && up.Rank.Points == Expect(aOnline, 0, (0, 1)),
                $"rank: a signed online result counts rank, games and wins once ({ov.Verdict}/{ovCopy.Verdict}/{ovPlain.Done}; games {cs.Totals.GetValueOrDefault(HubCategory.Games)}; {JsonSerializer.Serialize(up.Rank)})");
            await a.RequestAsync<OkMsg>(new StartGameReq { Started = false });
            await a.RequestAsync<OkMsg>(new StartGameReq { Started = true });
            int before = (await Upload(a, Card(0, 0, 0, 0))).Rank!.Points;
            OkMsg unsigned = await a.RequestAsync<OkMsg>(Result(id, (a, 0), (c, 1)));
            cs = await a.RequestAsync<StatsMsg>(new StatsReq { Code = c.Me.Code });
            Check(unsigned.Done && cs.Totals.GetValueOrDefault(HubCategory.Games) == 2 && (await Upload(a, Card(0, 0, 0, 0))).Rank!.Points == before
                && cs.Totals.GetValueOrDefault(HubCategory.RankPoints) == await PointsOf(a, c.Me.Code),
                "rank: an unsigned online report counts the Gaming Hub's stats, not rank; the stars are the hub's rank");

            // ---- cards: another player sees only what the hub checked; the player's own card keeps their LAN numbers ----
            await a.RequestAsync<OkMsg>(new SetLicenseReq { License = Card(0, 0, 0, 0, kills: 500, lanWins: 9) });
            string? others = (await c.RequestAsync<PlayerMsg>(new GetPlayerReq { Code = a.Me.Code })).Player.License;
            string? own = (await a.RequestAsync<PlayerMsg>(new GetPlayerReq { Code = a.Me.Code })).Player.License;
            Check(Num(others, "WirelessWins") == 0 && Num(others, "LocalMatches") == 0 && Num(others, "BipedKills") == 7
                && Num(own, "WirelessWins") == 9 && Num(own, "BipedKills") == 500 && Num(others, "Disconnects") == 3,
                $"rank: others see only the hub's checked numbers, the player sees their own ({others})");

            // ---- a dev build is off the Gaming Hub: no hub rank, a signed match with it moves nobody's ----
            OnlineClient d = await Connect(uri, dv, "DevBuild", app: "android-dev");
            LicenseRankMsg dUp = await Upload(d, Card(500, 5, 6, 60));
            int aBeforeDev = await PointsOf(c, a.Me.Code);
            ResultVerdictMsg dv1 = await d.RequestAsync<ResultVerdictMsg>(SignedResult(true, "", (dv, 0), (va, 1)));
            Check(!d.RankOwned && dUp.Rank == null && dv1.Verdict == ResultVerdictMsg.Refused && await PointsOf(c, a.Me.Code) == aBeforeDev,
                $"rank: a dev build keeps its own rank and moves nobody's ({dv1.Verdict})");

            // ---- a restart keeps it ----
            string aCode = a.Me.Code;
            int aKept = (await Upload(a, Card(0, 0, 0, 0))).Rank!.Points;
            foreach (OnlineClient x in new[] { a, b, o, n, c, d })
            {
                await x.DisposeAsync();
            }
            await app.StopAsync();
            await app.DisposeAsync();
            (app, uri) = await Start(db);
            a = await Connect(uri, va, "Veteran");
            Check(a.RankOwned && Num(a.Me.License, "RankPoints") == aKept, "rank: the hub's copy survives a restart");

            // ---- delete_profile takes it away ----
            await a.RequestAsync<OkMsg>(new DeleteProfileReq());
            await a.DisposeAsync();
            await app.StopAsync();
            await app.DisposeAsync();
            using (var conn = new SqliteConnection($"Data Source={db}"))
            {
                conn.Open();
                using SqliteCommand cmd = conn.CreateCommand();
                cmd.CommandText = @"SELECT (SELECT COUNT(*) FROM rank_own WHERE code = $c) + (SELECT COUNT(*) FROM rank_taken WHERE code = $c)
                    + (SELECT COUNT(*) FROM rank_result WHERE code = $c) + (SELECT COUNT(*) FROM rank_pairs WHERE a = $c OR b = $c)";
                cmd.Parameters.AddWithValue("$c", aCode);
                Check((long)cmd.ExecuteScalar()! == 0, "rank: delete_profile removes the hub's rank");
            }
            SqliteConnection.ClearAllPools();

            // ---- a hub started on an older db: every stored card gets its copy at start (not rank 0 to others before that
            //      player logs in); the first upload raises it to that card once, later uploads don't move it ----
            string startDb = Path.Combine(dir, "start.db");
            OnlineIdentity sx = OnlineIdentity.Create(), sy = OnlineIdentity.Create(), sv = OnlineIdentity.Create(), sz = OnlineIdentity.Create();
            (app, uri) = await Start(startDb);
            OnlineClient x0 = await Connect(uri, sx, "StoredX", oldApp: true), y0 = await Connect(uri, sy, "StoredY", oldApp: true);
            await x0.RequestAsync<OkMsg>(new SetLicenseReq { License = Card(200, 4, 10, 1000) });
            await y0.RequestAsync<OkMsg>(new SetLicenseReq { License = Card(150, 2, 5, 500) });
            OnlineClient z0 = await Connect(uri, sz, "StoredZ", oldApp: true);
            await z0.RequestAsync<OkMsg>(new SetLicenseReq { License = Card(100, 1, 2, 200) });
            await z0.DisposeAsync();
            await x0.DisposeAsync();
            await y0.DisposeAsync();
            await app.StopAsync();
            await app.DisposeAsync();
            using (var conn = new SqliteConnection($"Data Source={startDb}"))
            {
                conn.Open();
                using SqliteCommand cmd = conn.CreateCommand();
                cmd.CommandText = "DELETE FROM rank_own; DELETE FROM rank_start;"; // (as a db from before 0.13.6 has it)
                cmd.ExecuteNonQuery();
            }
            SqliteConnection.ClearAllPools();
            (app, uri) = await Start(startDb);
            OnlineClient v0 = await Connect(uri, sv, "Viewer");
            int xSeen = await PointsOf(v0, sx.FriendCode), ySeen = await PointsOf(v0, sy.FriendCode);
            Check(xSeen == 200 && ySeen == 150, $"rank: a hub start gives every stored card its copy: others see it before that player logs in ({xSeen}, {ySeen})");
            OnlineClient x1 = await Connect(uri, sx, "StoredX");
            LicenseRankMsg xUp = await Upload(x1, Card(260, 6, 12, 1200));
            LicenseRankMsg xAgain = await Upload(x1, Card(400, 9, 20, 2000));
            Check(xUp.Rank is { Points: 260, WifiWins: 6, OnlineMatches: 12 } && xAgain.Rank?.Points == 260 && await PointsOf(v0, sy.FriendCode) == 150,
                $"rank: the first upload after the start raises the copy to that card once, later uploads don't ({xUp.Rank?.Points}, {xAgain.Rank?.Points})");
            // (Y quit a match on the device since its last upload: the card already shows the -10, as a first upload's seed takes it)
            OnlineClient y1 = await Connect(uri, sy, "StoredY");
            LicenseRankMsg yUp = await Upload(y1, Card(140, 2, 6, 520), Change("sq1", RankChange.Quit, -10));
            Check(yUp.Rank?.Points == 150 && yUp.Taken.Contains("sq1"),
                $"rank: a quit on the first upload after the start isn't taken off twice ({yUp.Rank?.Points})");
            // ---- 0.6.2 on this hub, then the update: what it won until then is kept, once (owner 2026-12-27 "keep their points"),
            //      for a player the hub knew at its start and for one whose first login here is with the older app ----
            OnlineIdentity sn = OnlineIdentity.Create();
            foreach ((OnlineIdentity who, string name, int from) in new[] { (sz, "StoredZ", 100), (sn, "NewOnOld", 0) })
            {
                OnlineClient old = await Connect(uri, who, name, oldApp: true);
                await old.RequestAsync<OkMsg>(new SetLicenseReq { License = Card(from + 10, 1, 3, 300) });
                await old.RequestAsync<OkMsg>(new SetLicenseReq { License = Card(from + 40, 4, 6, 600) });
                Check(await PointsOf(v0, who.FriendCode) == from + 40, $"rank: {name} on the older app: others see its last upload");
                await old.DisposeAsync(); // (more won on LAN, offline, then the app is updated)
                OnlineClient now = await Connect(uri, who, name);
                LicenseRankMsg upd = await Upload(now, Card(from + 70, 7, 9, 900), Change("oldlan-" + name, null, 30));
                LicenseRankMsg later = await Upload(now, Card(from + 300, 50, 90, 9000));
                Check(upd.Rank is { WifiWins: 7, OnlineMatches: 9 } && upd.Rank.Points == from + 70 && later.Rank?.Points == from + 70,
                    $"rank: {name} updates: the points won on the older app are kept, once ({upd.Rank?.Points}, {later.Rank?.Points})");
                // the older app again on another device: the hub's copy is settled now
                await now.DisposeAsync();
                OnlineClient back = await Connect(uri, who, name, oldApp: true);
                await back.RequestAsync<OkMsg>(new SetLicenseReq { License = Card(from + 500, 9, 9, 900) });
                Check(await PointsOf(v0, who.FriendCode) == from + 70, $"rank: {name}: an older app after the update moves nothing");
                await back.DisposeAsync();
            }
            foreach (OnlineClient q in new[] { v0, x1, y1 })
            {
                await q.DisposeAsync();
            }
            await app.StopAsync();
            await app.DisposeAsync();
            SqliteConnection.ClearAllPools();

            // ---- the test hub's count_dev_apps file: a dev build counts ----
            string devDir = Path.Combine(dir, "devapps");
            Directory.CreateDirectory(devDir);
            File.WriteAllText(Path.Combine(devDir, "count_dev_apps"), "");
            (app, uri) = await Start(Path.Combine(devDir, "rank.db"));
            d = await Connect(uri, dv, "DevBuild", app: "android-dev");
            dUp = await Upload(d, Card(500, 5, 6, 60));
            Check(d.RankOwned && dUp.Rank?.Points == 500, "rank: with count_dev_apps beside the db, a dev build gets the hub's rank");
            await d.DisposeAsync();
            await app.StopAsync();
            await app.DisposeAsync();
            SqliteConnection.ClearAllPools();
        }
    }
}
