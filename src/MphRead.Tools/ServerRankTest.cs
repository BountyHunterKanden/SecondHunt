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
    // -serverranktest [server=ws://127.0.0.1:8080/v1/ws]: the online rank the server keeps from every device's changes
    // (docs/PROFILE_SYNC.md Phase 3, server 0.13.1), the app's side. Offline: every match (LAN and online, as vanilla: owner
    // 2026-12-03), quit penalty and save import leaves a change for the server, bot-only play none; the server's card is
    // taken plus the changes it doesn't have yet (the ones on their way too); changes go up, come off once taken, survive a
    // save signed, and fold past the cap without losing points; a profile merge keeps both sides' changes on the newer
    // server copy. With server= (a local SecondHuntServer or the TEST hub only: it makes and deletes a throwaway "desktop"
    // profile there): the first reporting upload starts the copy, a resent change counts once, the app takes the card.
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
            string? server = args.FirstOrDefault(a => a.StartsWith("server=", StringComparison.Ordinal))?[7..];
            if (server != null) Online(new Uri(server)).GetAwaiter().GetResult();
            Console.WriteLine(s_fails == 0 ? "serverranktest: PASS" : $"serverranktest: FAIL ({s_fails})");
            Environment.ExitCode = s_fails == 0 ? 0 : 1;
        }

        private static HunterLicense.MatchRecord Match(bool wifi, params HunterLicense.Opponent[] others) =>
            new(wifi, GameMode.Battle, 95, 60, Hunter.Kanden, 0, false, 0, others);

        private static void Offline()
        {
            var mine = new HunterLicense { RankPoints = 500, WifiWins = 80, OnlineMatches = 200, WifiSeconds = 99999, WifiBestWinStreak = 9,
                WifiBestKillStreak = 30, BipedKills = 1234, LocalMatches = 7 };
            var card = new HunterLicense { RankPoints = 300, WifiWins = 50, OnlineMatches = 120, WifiSeconds = 36000, WifiBestWinStreak = 7,
                WifiBestKillStreak = 9, BipedKills = 5 };
            Check(mine.TakeServerRank(card) && mine.RankPoints == 300 && mine.RankLevel == 2 && mine.WifiWins == 50 && mine.OnlineMatches == 120
                && mine.WifiSeconds == 36000 && mine.WifiBestWinStreak == 7 && mine.WifiBestKillStreak == 9 && mine.ServerRankAt != default,
                "no changes waiting: the server's card is taken exactly (lower numbers too)");
            Check(mine.BipedKills == 1234 && mine.LocalMatches == 7, "the rest of the license stays this device's");
            Check(!mine.TakeServerRank(card), "taken again: nothing changes");

            // every match leaves a change, LAN too (vanilla; owner 2026-12-03), also once a hub keeps the rank
            HunterLicense.Opponent human = new(Hunter.Trace, 1, false, 1, 2), bot = new(Hunter.Trace, 1, true, 1, -1);
            var m = new HunterLicense { ServerRankAt = DateTime.UtcNow };
            m.AfterMatch(Match(false, human), null);
            Check(m.RankPoints == 7 && m.WirelessWins == 1 && m.UnsentRank is [{ Points: 7, Wins: 0, Matches: 0 }],
                $"a LAN win against a level 2: +7, and a change for the server ({m.RankPoints}, {m.UnsentRank.Count})");
            m.AfterMatch(Match(true, human), null);
            Check(m.RankPoints == 14 && m.WifiWins == 1 && m.OnlineMatches == 1 && m.UnsentRank.Count == 2
                && m.UnsentRank[1] is { Points: 7, Wins: 1, Matches: 1, Seconds: 60, BestWin: 1 } && m.UnsentRank[0].Id != m.UnsentRank[1].Id,
                "an internet win: +7, one win, one match, its time, its own id");
            m.AfterMatch(Match(false, bot), null);
            Check(m.UnsentRank.Count == 2 && m.LocalMatches == 2, "a LAN match against bots only: counted, no change for the server");

            // what's on its way is added to the server's card: the ones this login's upload carried (taken off the list by an
            // answer that came first) and the ones still here, each once
            List<RankChange> up = m.RankChanges();
            Check(up.Count == 2 && m.UnsentRank.All(e => e.Sent) && up[0].Id == m.UnsentRank[0].Id, "an upload carries them, marked sent");
            m.RankSent(new[] { up[0].Id });
            m.AfterMatch(Match(false, human), null); // (+7 more after the upload)
            Check(m.TakeServerRank(card, up) && m.RankPoints == 300 + 7 + 7 + 7 && m.WifiWins == 51 && m.OnlineMatches == 121 && m.WifiSeconds == 36060,
                $"the card plus the changes on their way and still here, each once ({m.RankPoints})");
            Check(!m.RankSent(new[] { "other" }) && m.UnsentRank.Count == 2 && m.RankSent(m.UnsentRank.Select(e => e.Id).ToList()) && m.UnsentRank.Count == 0,
                "another id takes nothing off, the server's answer takes them off");

            // a quit penalty is a change too, here at once
            var q = new HunterLicense { RankPoints = 150, RankLevel = 2 };
            q.ArmQuitPenalty(new[] { 0, 1 });
            Check(q.UnsentRank.Count == 0, "nothing to send before a charge");
            q.ChargeQuitPenalty();
            Check(q.RankPoints == 150 - 4 - 3 && q.UnsentRank is [{ Points: -7, Wins: 0 }], $"a quit charge comes off here and waits for the server ({q.RankPoints})");
            string dir = Path.Combine(Path.GetTempPath(), "serverranktest-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(dir);
            try
            {
                q.Save(dir);
                HunterLicense back = HunterLicense.Load(dir);
                Check(back.UnsentRank is [{ Points: -7 } e] && e.Id == q.UnsentRank[0].Id
                    && HunterLicense.Check(File.ReadAllText(Path.Combine(dir, HunterLicense.FileName))) == HunterLicense.FileCheck.Signed,
                    "a saved license keeps its changes, signed");
            }
            finally
            {
                Directory.Delete(dir, recursive: true);
            }

            // a save import and its undo: both changes for the server (else the next login would undo them)
            var imp = new HunterLicense { RankPoints = 100, WifiWins = 5, OnlineMatches = 9 };
            var cart = new MphRecomp.Campaign.CartUnlocks { License = new MphRecomp.Campaign.CartLicense { RankPoints = 400, WifiWins = 30, OnlineMatches = 50 } };
            imp.ImportCart(cart, name: false, merge: true);
            Check(imp.RankPoints == 400 && imp.WifiWins == 35 && imp.UnsentRank is [{ Points: 300, Wins: 30, Matches: 50 }],
                $"a save import's change ({imp.RankPoints}, {imp.WifiWins})");
            imp.UndoImport();
            Check(imp.RankPoints == 100 && imp.WifiWins == 5 && imp.UnsentRank.Count == 2 && imp.UnsentRank[1] is { Points: -300, Wins: -30, Matches: -50 },
                "its undo's change");

            // a long time offline: past the cap the oldest never-sent changes fold, nothing lost; a sent one never folds (internet
            // matches: each moves the match count, so each leaves a change even once the points sit at 850)
            var lan = new HunterLicense();
            lan.AfterMatch(Match(false, human), null);
            lan.RankChanges();
            for (int i = 0; i < HunterLicense.MaxUnsentRank + 5; i++) lan.AfterMatch(Match(true, human with { Place = i % 2 == 0 ? 1 : 0 }), null);
            int total = lan.UnsentRank.Sum(e => e.Points);
            Check(lan.UnsentRank.Count == HunterLicense.MaxUnsentRank && total == lan.RankPoints && lan.UnsentRank[0].Sent
                && lan.UnsentRank.Select(e => e.Id).Distinct().Count() == lan.UnsentRank.Count,
                $"past the cap: {lan.UnsentRank.Count} kept, points all there ({total} = {lan.RankPoints}), the sent one untouched");

            // a profile merge (pack / CLOUD SAVE): the newer server copy's numbers plus both sides' changes, each once
            var a = new HunterLicense { ProfileDevice = "aaaa", RankPoints = 300, WifiWins = 50, OnlineMatches = 120, WifiSeconds = 36000, BipedKills = 10,
                ServerRankAt = new DateTime(2026, 11, 28, 10, 0, 0, DateTimeKind.Utc) };
            a.AfterMatch(Match(false, human), null); // (a: 307, one change)
            var b = new HunterLicense { ProfileDevice = "bbbb", RankPoints = 290, WifiWins = 52, OnlineMatches = 125, WifiSeconds = 36600, BipedKills = 20,
                ServerRankAt = new DateTime(2026, 11, 28, 12, 0, 0, DateTimeKind.Utc) };
            b.AfterMatch(Match(false, human), null); // (b: 297, one change)
            b.UnsentRank.Add(new HunterLicense.PendingRank { Id = a.UnsentRank[0].Id, Points = 7 }); // (one both copies carry)
            b.RankPoints += 7;
            int kills = a.BipedKills + b.BipedKills;
            a.MergeProfile(b, signed: true);
            Check(a.RankPoints == 290 + 7 + 7 && a.UnsentRank.Count == 2 && a.WifiWins == 52 && a.OnlineMatches == 125 && a.BipedKills >= kills
                && a.ServerRankAt == b.ServerRankAt, $"a merge: the newer server copy plus both sides' changes, each once (rank {a.RankPoints})");
            var old = new HunterLicense { ProfileDevice = "cccc", RankPoints = 800, WifiWins = 999, OnlineMatches = 999 };
            a.MergeProfile(old, signed: true);
            Check(a.RankPoints == 304 && a.WifiWins == 52 && a.OnlineMatches == 125, "a copy with no server rank can't raise it");
            var fresh = new HunterLicense { ProfileDevice = "dddd" };
            fresh.MergeProfile(b, signed: true);
            Check(fresh.RankPoints == 304 && fresh.UnsentRank.Count == 2 && fresh.ServerRankAt == b.ServerRankAt, "a new device takes it from the copy, its changes too");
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
            // "desktop": a profile the hub counts (a test tool's would be kept off the Gaming Hub, with no server rank)
            OnlineClient c = await OnlineClient.ConnectAsync(server, id, "RANKTEST", "desktop", default, "");
            try
            {
                Console.WriteLine($"hub {c.ServerVersion}");
                Check(c.ServerAtLeast(RankChange.SinceServer), $"the hub takes rank changes (0.13.1+: {c.ServerVersion})");
                await c.RequestAsync<OkMsg>(new SetLicenseReq { License = Card(120), RankLedger = true,
                    Rank = new() { new RankChange { Id = "t0", Points = 5 } } }); // (in the card already: not added)
                await c.DisposeAsync();
                c = await OnlineClient.ConnectAsync(server, id, "RANKTEST", "desktop", default, "");
                Check(c.RankOwned && Read(c.Me.License) == (120, true), $"the first reporting upload starts the server's copy ({c.Me.License})");
                for (int i = 0; i < 2; i++)
                {
                    await c.RequestAsync<OkMsg>(new SetLicenseReq { License = Card(850), RankLedger = true,
                        Rank = new() { new RankChange { Id = "t1", Points = 7 }, new RankChange { Id = "t2", Points = -2 } } });
                }
                await c.DisposeAsync();
                c = await OnlineClient.ConnectAsync(server, id, "RANKTEST", "desktop", default, "");
                Check(Read(c.Me.License) == (125, true), $"an upload can't raise it, each change counts once (120 + 7 - 2: {c.Me.License})");
                var l = new HunterLicense { RankPoints = 600 };
                l.UnsentRank.Add(new HunterLicense.PendingRank { Id = "t3", Points = 4 });
                l.TakeServerRank(OnlineJson(c.Me.License!));
                Check(l.RankPoints == 129 && l.OnlineMatches == 4 && l.WifiWins == 3, $"the app takes the card's numbers plus its own change ({l.RankPoints})");
            }
            finally
            {
                await c.RequestAsync<OkMsg>(new DeleteProfileReq());
                await c.DisposeAsync();
            }

            static HunterLicense OnlineJson(string json) => JsonSerializer.Deserialize<HunterLicense>(json)!;
        }
    }
}
