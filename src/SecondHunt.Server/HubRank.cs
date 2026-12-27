using System;
using System.Text.Json;
using System.Text.Json.Nodes;
using MphRecomp.Online;

namespace SecondHunt.Server
{
    // Online rank kept by the hub (0.13.6; docs/PROFILE_SYNC.md §19, StoreRank.cs). Every card the hub hands out carries the
    // hub's online numbers over what the device uploaded, so another player, the Gaming Hub and this player's own other
    // devices all see the same rank. Cards other players see show only numbers the hub checked (owner's default 2026-12-15:
    // "cards other players see show only hub-verified numbers, offline/LAN-only totals stay visible to yourself"): the LAN
    // and offline totals are left off and kills are the Gaming Hub's own count. Disconnects stays the device's (owner
    // 2026-11-08: the connection rate is left alone), and so do favourites and unlocks.
    //   WelcomeMsg.RankOwned (an app that sends HelloMsg.RankSigned, not kept off the Gaming Hub) tells the app the hub keeps
    // its rank: its license upload asks for verdicts (SetLicenseReq.Verdicts) and the answer (LicenseRankMsg) carries the
    // hub's numbers and what became of each change it sent. An older app gets OkMsg as before and keeps its own rank.
    public sealed partial class Hub
    {
        // the card's JSON with the hub's online numbers in it; for another viewer, only what the hub checked
        private string? RankedLicense(Store.Player p, string viewer)
        {
            if (p.License == null)
            {
                return null;
            }
            Store.OnlineRank? r = _store.Rank(p.Code);
            bool other = viewer != p.Code;
            if (r == null && !other)
            {
                return p.License;
            }
            try
            {
                if (JsonNode.Parse(p.License) is not JsonObject o)
                {
                    return p.License;
                }
                if (r != null)
                {
                    o["RankPoints"] = r.Points;
                    o["RankLevel"] = r.Level;
                    o["WifiWins"] = r.WifiWins;
                    o["OnlineMatches"] = r.OnlineMatches;
                    o["WifiSeconds"] = r.WifiSeconds;
                    o["WifiBestWinStreak"] = r.BestWin;
                    o["WifiBestKillStreak"] = r.BestKill;
                    o["ServerRank"] = true;
                }
                if (other && !_store.HubHidden(p.Code))
                {
                    // (what only the player's own devices know: LAN and offline play; kills from the hub's own count)
                    (long kills, long headshots, long alt) = _store.VerifiedKills(p.Code);
                    o["WirelessWins"] = 0;
                    o["LocalMatches"] = 0;
                    o["WirelessSeconds"] = 0;
                    o["WirelessBestWinStreak"] = 0;
                    o["WirelessBestKillStreak"] = 0;
                    o["TotalSeconds"] = r?.WifiSeconds ?? 0;
                    o["BipedKills"] = Math.Max(0, kills - alt);
                    o["AltFormKills"] = Math.Max(0, alt);
                    o["HeadshotKills"] = Math.Max(0, headshots);
                    o["Verified"] = true;
                    if (r == null)
                    {
                        // (no hub copy yet: the device's online numbers aren't checked either)
                        o["RankPoints"] = 0;
                        o["RankLevel"] = 0;
                        o["WifiWins"] = 0;
                        o["OnlineMatches"] = 0;
                        o["WifiSeconds"] = 0;
                        o["WifiBestWinStreak"] = 0;
                        o["WifiBestKillStreak"] = 0;
                    }
                }
                return o.ToJsonString();
            }
            catch (JsonException)
            {
                return p.License;
            }
        }

        // a license upload: stored as before; the first one from a player on the Gaming Hub starts the hub's copy of their rank
        // (StoreRank.cs), and an app that asks for verdicts (0.13.6) gets the hub's numbers and each change's fate back
        private OnlineMsg TakeLicense(string me, SetLicenseReq r)
        {
            string? before = _store.Get(me)?.License;
            _store.SetLicense(me, r.License);
            var verdicts = _store.TakeRankChanges(me, before, r.License, r.Rank ?? new(), olderApp: !r.Verdicts);
            if (!r.Verdicts)
            {
                return new OkMsg { Done = true };
            }
            var reply = new LicenseRankMsg();
            if (verdicts is { } v)
            {
                reply.Taken = v.Taken;
                reply.Refused = v.Refused;
                reply.Waiting = v.Waiting;
            }
            if (_store.Rank(me) is Store.OnlineRank o)
            {
                reply.Rank = new HubRankInfo
                {
                    Points = o.Points, Level = o.Level, WifiWins = o.WifiWins, OnlineMatches = o.OnlineMatches,
                    WifiSeconds = o.WifiSeconds, BestWin = o.BestWin, BestKill = o.BestKill,
                };
            }
            if (reply.Taken.Count + reply.Refused.Count > 0)
            {
                Console.WriteLine($"rank: {me} {reply.Taken.Count} taken, {reply.Refused.Count} refused, {reply.Waiting.Count} waiting");
            }
            return reply;
        }

        // the test hub's switch: a file named count_dev_apps beside the db counts dev builds on the Gaming Hub (so the owner
        // can try hub rank with a dev build); never on the live hub
        public bool CountDevApps { get; set; }

        private bool HubCounts(string? app)
            => HubCountedApps.Contains(app ?? "") || (CountDevApps && app is "android-dev" or "desktop-dev");
    }
}
