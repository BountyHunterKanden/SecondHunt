using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using MphRecomp.Frontend;
using MphRecomp.Online;

namespace MphRead
{
    // -serverranktest [server=ws://127.0.0.1:8080/v1/ws]: the online rank the hub keeps (docs/PROFILE_SYNC.md §19, server
    // 0.13.6, 2026-12-15), the app's side. Offline: every match (LAN and online, as vanilla: owner 2026-12-03)
    // and quit penalty leaves a change for the hub, bot-only play and a save import none; the hub's numbers are shown plus
    // the changes it hasn't decided, a taken or refused one comes off and is remembered; changes survive a save signed and
    // fold past the cap without losing points; a profile merge keeps both sides' undecided changes on the newer hub numbers;
    // a change copied to another device by CLOUD SAVE counts once (DoubleCount, the 12-15 bug). With server= (a local
    // SecondHuntServer or the TEST hub only: it makes and deletes a throwaway "desktop" profile there): the first upload
    // starts the hub's copy, an unsigned match's change is refused, a quit change counts once, the app takes the answer.
    // No ROM needed.
    internal static class ServerRankTest
    {
        private static int s_fails;

        private static void Check(bool ok, string what)
        {
            Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {what}");
            if (!ok) s_fails++;
        }

        public static void Run(string[] args)
        {
            Offline();
            DoubleCount();
            string? server = args.FirstOrDefault(a => a.StartsWith("server=", StringComparison.Ordinal))?[7..];
            if (server != null) Online(new Uri(server)).GetAwaiter().GetResult();
            Console.WriteLine(s_fails == 0 ? "serverranktest: PASS" : $"serverranktest: FAIL ({s_fails})");
            Environment.ExitCode = s_fails == 0 ? 0 : 1;
        }

        private static HunterLicense.MatchRecord Match(bool wifi, params HunterLicense.Opponent[] others) =>
            new(wifi, GameMode.Battle, 95, 60, Hunter.Kanden, 0, false, 0, others);

        private static HubRankInfo HubCard(int points, int wins, int matches, long seconds = 0, int bestWin = 0, int bestKill = 0) =>
            new() { Points = points, WifiWins = wins, OnlineMatches = matches, WifiSeconds = seconds, BestWin = bestWin, BestKill = bestKill };

        private static readonly string[] None = Array.Empty<string>();

        private static void Offline()
        {
            var mine = new HunterLicense { RankPoints = 500, WifiWins = 80, OnlineMatches = 200, WifiSeconds = 99999, WifiBestWinStreak = 9,
                WifiBestKillStreak = 30, BipedKills = 1234, LocalMatches = 7 };
            HubRankInfo card = HubCard(300, 50, 120, 36000, 7, 9);
            Check(mine.TakeHubRank(card, None, None) && mine.RankPoints == 300 && mine.RankLevel == 2 && mine.WifiWins == 50 && mine.OnlineMatches == 120
                && mine.WifiSeconds == 36000 && mine.WifiBestWinStreak == 7 && mine.WifiBestKillStreak == 9 && mine.ServerRankAt != default
                && mine.Hub is { Points: 300 }, "no changes waiting: the hub's numbers are taken exactly (lower numbers too)");
            Check(mine.BipedKills == 1234 && mine.LocalMatches == 7, "the rest of the license stays this device's");
            Check(!mine.TakeHubRank(card, None, None), "taken again: nothing changes");
            Check(!mine.TakeHubRank(null, None, None) && mine.RankPoints == 300, "an answer with no numbers keeps the last ones");

            // every match leaves a change, LAN too (vanilla; owner 2026-12-03)
            HunterLicense.Opponent human = new(Hunter.Trace, 1, false, 1, 2), bot = new(Hunter.Trace, 1, true, 1, -1);
            var m = new HunterLicense();
            m.TakeHubRank(HubCard(0, 50, 120, 36000), None, None);
            m.AfterMatch(Match(false, human), null);
            Check(m.RankPoints == 7 && m.WirelessWins == 1 && m.UnsentRank is [{ Points: 7, Wins: 0, Matches: 0, Kind: RankChange.MatchKind, Match: null }],
                $"a LAN win against a level 2: +7 at once, and a match change for the hub ({m.RankPoints}, {m.UnsentRank.Count})");
            m.AfterMatch(Match(true, human), null);
            Check(m.RankPoints == 14 && m.WifiWins == 51 && m.OnlineMatches == 121 && m.UnsentRank.Count == 2
                && m.UnsentRank[1] is { Points: 7, Wins: 1, Matches: 1, Seconds: 60, BestWin: 1 } && m.UnsentRank[0].Id != m.UnsentRank[1].Id,
                "an internet win: +7, one win, one match, its time, its own id");
            m.AfterMatch(Match(false, bot), null);
            Check(m.UnsentRank.Count == 2 && m.LocalMatches == 2, "a LAN match against bots only: counted, no change for the hub");
            Check(m.MarkMatchChange(match: "key1") && m.UnsentRank[1].Match == "key1" && !m.MarkMatchChange(match: "key2"),
                "the signed result's key goes on the newest match change, once");

            // an upload carries them; the hub takes one (in its numbers now), the other still waits: shown on top, once
            List<RankChange> up = m.RankChanges();
            Check(up.Count == 2 && m.UnsentRank.All(e => e.Sent) && up[1].Match == "key1" && up[1].Kind == RankChange.MatchKind,
                "an upload carries them with their kind and key, marked sent");
            m.AfterMatch(Match(false, human), null); // (+7 more after the upload)
            m.TakeHubRank(HubCard(7, 50, 120, 36000), new[] { up[0].Id }, None);
            Check(m.RankPoints == 7 + 7 + 7 && m.WifiWins == 51 && m.OnlineMatches == 121 && m.WifiSeconds == 36060 && m.UnsentRank.Count == 2,
                $"the hub's numbers plus what still waits (the internet win, the new LAN win), each once ({m.RankPoints})");
            Check(m.RankDecided.Contains(up[0].Id), "a decided change is remembered");
            m.TakeHubRank(null, None, new[] { up[1].Id });
            Check(m.RankPoints == 14 && m.WifiWins == 50 && m.OnlineMatches == 120 && m.UnsentRank.Count == 1,
                $"a refused change comes off: the rank goes back to the hub's ({m.RankPoints})");
            Check(!m.RankSent(new[] { "other" }) && m.RankSent(m.UnsentRank.Select(e => e.Id).ToList()) && m.UnsentRank.Count == 0,
                "another id takes nothing off; nobody keeping the rank takes them off");

            // a waiting match change is let go after WaitingKeep
            var w = new HunterLicense();
            w.TakeHubRank(HubCard(100, 0, 0), None, None);
            w.AfterMatch(Match(false, human), null);
            w.UnsentRank[0].Made = DateTime.UtcNow - HunterLicense.WaitingKeep - TimeSpan.FromDays(1);
            w.TakeHubRank(HubCard(100, 0, 0), None, None);
            Check(w.UnsentRank.Count == 0 && w.RankPoints == 100, "a match change waiting past 45 days is let go");

            // a quit penalty is a change too, here at once
            var q = new HunterLicense { RankPoints = 150, RankLevel = 2 };
            q.ArmQuitPenalty(new[] { 0, 1 });
            Check(q.UnsentRank.Count == 0, "nothing to send before a charge");
            q.ChargeQuitPenalty();
            Check(q.RankPoints == 150 - 4 - 3 && q.UnsentRank is [{ Points: -7, Wins: 0, Kind: RankChange.Quit }],
                $"a quit charge comes off here and waits for the hub ({q.RankPoints})");
            string dir = Path.Combine(Path.GetTempPath(), "serverranktest-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(dir);
            try
            {
                q.TakeHubRank(HubCard(150, 0, 0), None, None);
                q.Save(dir);
                HunterLicense back = HunterLicense.Load(dir);
                Check(back.UnsentRank is [{ Points: -7, Kind: RankChange.Quit } e] && e.Id == q.UnsentRank[0].Id && back.Hub is { Points: 150 }
                    && back.RankPoints == 143 && HunterLicense.Check(File.ReadAllText(Path.Combine(dir, HunterLicense.FileName))) == HunterLicense.FileCheck.Signed,
                    "a saved license keeps its changes and the hub's numbers, signed");
            }
            finally
            {
                Directory.Delete(dir, recursive: true);
            }

            // a save import: no change for the hub (it can't check a DS save); after the hub's numbers came it stays on this
            // device's own card on top of them, and its undo takes it off
            var imp = new HunterLicense { RankPoints = 100, WifiWins = 5, OnlineMatches = 9 };
            var cart = new MphRecomp.Campaign.CartUnlocks { License = new MphRecomp.Campaign.CartLicense { RankPoints = 400, WifiWins = 30, OnlineMatches = 50 } };
            imp.ImportCart(cart, name: false, merge: true);
            Check(imp.RankPoints == 400 && imp.WifiWins == 35 && imp.UnsentRank.Count == 0, $"a save import: no change for the hub ({imp.RankPoints}, {imp.WifiWins})");
            imp.UndoImport();
            Check(imp.RankPoints == 100 && imp.WifiWins == 5 && imp.UnsentRank.Count == 0, "its undo: none either");
            var hubImp = new HunterLicense();
            hubImp.TakeHubRank(HubCard(100, 5, 9), None, None);
            hubImp.ImportCart(cart, name: false, merge: true);
            hubImp.TakeHubRank(HubCard(120, 6, 10), None, None);
            Check(hubImp.RankPoints == 120 + 300 && hubImp.WifiWins == 6 + 30 && hubImp.UnsentRank.Count == 0,
                $"imported after the hub's numbers: kept on this card on top of the hub's ({hubImp.RankPoints})");
            hubImp.UndoImport();
            Check(hubImp.RankPoints == 120 && hubImp.WifiWins == 6, $"its undo: the hub's numbers ({hubImp.RankPoints})");

            // a long time offline: past the cap the oldest never-sent changes fold, nothing lost; a sent one never folds
            var lan = new HunterLicense();
            lan.AfterMatch(Match(false, human), null);
            lan.RankChanges();
            for (int i = 0; i < HunterLicense.MaxUnsentRank + 5; i++) lan.AfterMatch(Match(true, human with { Place = i % 2 == 0 ? 1 : 0 }), null);
            int total = lan.UnsentRank.Sum(e => e.Points);
            Check(lan.UnsentRank.Count == HunterLicense.MaxUnsentRank && total == lan.RankPoints && lan.UnsentRank[0].Sent
                && lan.UnsentRank.Select(e => e.Id).Distinct().Count() == lan.UnsentRank.Count,
                $"past the cap: {lan.UnsentRank.Count} kept, points all there ({total} = {lan.RankPoints}), the sent one untouched");

            // a profile merge (pack / CLOUD SAVE): the newer hub numbers plus both sides' undecided changes, each once
            static HunterLicense WithHub(string device, int points, int wins, int matches, DateTime at) => new()
            {
                ProfileDevice = device, RankPoints = points, WifiWins = wins, OnlineMatches = matches, BipedKills = 10, ServerRankAt = at,
                Hub = new HunterLicense.HubNumbers { Points = points, Wins = wins, Matches = matches },
            };
            HunterLicense a = WithHub("aaaa", 300, 50, 120, new DateTime(2026, 11, 28, 10, 0, 0, DateTimeKind.Utc));
            a.AfterMatch(Match(false, human), null); // (a: 307, one change)
            HunterLicense b = WithHub("bbbb", 290, 52, 125, new DateTime(2026, 11, 28, 12, 0, 0, DateTimeKind.Utc));
            b.BipedKills = 20;
            b.AfterMatch(Match(false, human), null); // (b: 297, one change)
            b.UnsentRank.Add(new HunterLicense.PendingRank { Id = a.UnsentRank[0].Id, Points = 7, Kind = RankChange.MatchKind }); // (one both carry)
            b.RankPoints += 7;
            int kills = a.BipedKills + b.BipedKills;
            a.MergeProfile(b, signed: true);
            Check(a.RankPoints == 290 + 7 + 7 && a.UnsentRank.Count == 2 && a.WifiWins == 52 && a.OnlineMatches == 125 && a.BipedKills >= kills
                && a.ServerRankAt == b.ServerRankAt, $"a merge: the newer hub numbers plus both sides' changes, each once (rank {a.RankPoints})");
            var old = new HunterLicense { ProfileDevice = "cccc", RankPoints = 800, WifiWins = 999, OnlineMatches = 999 };
            a.MergeProfile(old, signed: true);
            Check(a.RankPoints == 304 && a.WifiWins == 52 && a.OnlineMatches == 125, "a copy with no hub numbers can't raise it");
            var fresh = new HunterLicense { ProfileDevice = "dddd" };
            fresh.MergeProfile(b, signed: true);
            Check(fresh.RankPoints == 304 && fresh.UnsentRank.Count == 2 && fresh.ServerRankAt == b.ServerRankAt, "a new device takes it from the copy, its changes too");
            var stale = WithHub("eeee", 290, 52, 125, new DateTime(2026, 11, 28, 9, 0, 0, DateTimeKind.Utc));
            stale.UnsentRank.Add(new HunterLicense.PendingRank { Id = "decided", Points = 50, Kind = RankChange.MatchKind });
            stale.RankPoints += 50;
            a.RankDecided.Add("decided");
            a.MergeProfile(stale, signed: true);
            Check(a.RankPoints == 304 && a.UnsentRank.All(e => e.Id != "decided"), "a copy still carrying a decided change doesn't bring it back");
        }

        // the double count with cloud save (12-15): a change made on device B is copied into A's list by a
        // profile merge; B sends it and the hub takes it; A's next login sends it too. Before 0.13.6 A took the hub's card
        // (which had it already) plus the same change again: A 308 against the hub's 304. Now the hub's answer decides it and
        // A shows the hub's numbers plus only what it hasn't decided
        private static void DoubleCount()
        {
            var a = new HunterLicense { ProfileDevice = "aaaa" };
            var b = new HunterLicense { ProfileDevice = "bbbb" };
            a.TakeHubRank(HubCard(300, 50, 120), None, None);
            b.TakeHubRank(HubCard(300, 50, 120), None, None);
            HunterLicense.Opponent human = new(Hunter.Trace, 1, false, 1, 2);
            b.AfterMatch(Match(true, human), null); // (B: one change X)
            b.MarkMatchChange(match: "signed-x");
            int x = b.RankPoints - 300;
            a.MergeProfile(b, signed: true); // (cloud save: A takes B's license, X with it)
            Check(a.RankPoints == 300 + x && a.UnsentRank.Count == 1, $"the merge shows B's match on A once ({a.RankPoints})");
            List<RankChange> bUp = b.RankChanges(); // (B logs in: X goes up, the hub counts its signed result once)
            HubRankInfo hubAfter = HubCard(300 + x, 51, 121);
            b.TakeHubRank(hubAfter, bUp.Select(c => c.Id), None);
            List<RankChange> aUp = a.RankChanges(); // (A logs in: X again; the hub has decided it, its numbers count it)
            a.TakeHubRank(hubAfter, aUp.Select(c => c.Id), None);
            Check(b.RankPoints == 300 + x && a.RankPoints == 300 + x && a.OnlineMatches == 121 && a.UnsentRank.Count == 0 && b.UnsentRank.Count == 0,
                $"cloud save double count: a change copied to the other device counts once (A {a.RankPoints}, B {b.RankPoints}; hub {300 + x}; matches A {a.OnlineMatches})");
            a.MergeProfile(b, signed: true);
            Check(a.RankPoints == 300 + x && a.UnsentRank.Count == 0, "merged again afterwards: still once");
        }

        private static (int Points, bool Server) Read(string? license)
        {
            if (license == null) return (-1, false);
            using var doc = JsonDocument.Parse(license);
            return (doc.RootElement.GetProperty("RankPoints").GetInt32(),
                doc.RootElement.TryGetProperty("ServerRank", out JsonElement s) && s.GetBoolean());
        }

        private static async Task Online(Uri server)
        {
            OnlineIdentity id = OnlineIdentity.Create();
            static string Card(int points) => JsonSerializer.Serialize(new { V = 1, RankPoints = points, WifiWins = 3, OnlineMatches = 4, WifiSeconds = 600 });
            // "desktop": a profile the hub counts (a test tool's would be kept off the Gaming Hub, with no hub rank)
            OnlineClient c = await OnlineClient.ConnectAsync(server, id, "RANKTEST", "desktop", default, "");
            try
            {
                Console.WriteLine($"hub {c.ServerVersion}");
                Check(c.ServerAtLeast(ResultSigning.SinceServer) && c.RankOwned, $"the hub keeps rank from signed results (0.13.6+: {c.ServerVersion})");
                LicenseRankMsg first = await c.RequestAsync<LicenseRankMsg>(new SetLicenseReq { License = Card(120), RankLedger = true, Verdicts = true,
                    Rank = new() { new RankChange { Id = "t0", Points = 5, Kind = RankChange.Quit } } });
                Check(first.Rank is { Points: 120 } && first.Taken.Contains("t0"), $"the first upload starts the hub's copy from the card; a quit can't add ({first.Rank?.Points})");
                for (int i = 0; i < 2; i++)
                {
                    LicenseRankMsg again = await c.RequestAsync<LicenseRankMsg>(new SetLicenseReq { License = Card(850), RankLedger = true, Verdicts = true,
                        Rank = new() { new RankChange { Id = "t1", Points = 7, Kind = RankChange.MatchKind }, new RankChange { Id = "t2", Points = -2, Kind = RankChange.Quit } } });
                    Check(again.Rank is { Points: 118 } && again.Refused.Contains("t1") && again.Taken.Contains("t2"),
                        $"upload {i + 1}: the card can't raise it, an unsigned match is refused, the quit counts once ({again.Rank?.Points})");
                }
                await c.DisposeAsync();
                c = await OnlineClient.ConnectAsync(server, id, "RANKTEST", "desktop", default, "");
                Check(Read(c.Me.License) == (118, true), $"the card shows the hub's rank ({c.Me.License})");
                var l = new HunterLicense { RankPoints = 600 };
                l.UnsentRank.Add(new HunterLicense.PendingRank { Id = "t3", Points = -4, Kind = RankChange.Quit, Made = DateTime.UtcNow });
                List<RankChange> up = l.RankChanges();
                LicenseRankMsg answer = await c.RequestAsync<LicenseRankMsg>(new SetLicenseReq { License = Card(600), RankLedger = true, Verdicts = true, Rank = up });
                l.TakeHubRank(answer.Rank, answer.Taken, answer.Refused);
                Check(l.RankPoints == 114 && l.OnlineMatches == 4 && l.WifiWins == 3 && l.UnsentRank.Count == 0,
                    $"the app takes the hub's answer ({l.RankPoints})");
            }
            finally
            {
                await c.RequestAsync<OkMsg>(new DeleteProfileReq());
                await c.DisposeAsync();
            }
        }
    }
}
