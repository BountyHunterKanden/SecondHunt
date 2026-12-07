using System;
using System.Text.Json;
using System.Text.Json.Nodes;
using MphRecomp.Online;

namespace SecondHunt.Server
{
    // Online rank kept by the server (0.13.1; docs/PROFILE_SYNC.md Phase 3 §12, StoreRank.cs). Every card the hub hands out
    // carries the server's online numbers over what the device uploaded, so another player, the Gaming Hub and this player's
    // own next device all see the same rank; a license upload sets the rest of the card (kills, LAN numbers, favourites)
    // as before. WelcomeMsg.RankOwned tells the app to take these numbers into its license (HunterLicense.TakeServerRank)
    // (plus the changes it hasn't sent yet). Disconnects stays the device's (owner: the connection rate is left alone).
    public sealed partial class Hub
    {
        // the card's JSON with the server's online numbers in it; the device's own when the server doesn't own this rank
        private string? RankedLicense(Store.Player p)
        {
            if (p.License == null || _store.Rank(p.Code) is not Store.OnlineRank r)
            {
                return p.License;
            }
            try
            {
                if (JsonNode.Parse(p.License) is not JsonObject o)
                {
                    return p.License;
                }
                o["RankPoints"] = r.Points;
                o["RankLevel"] = r.Level;
                o["WifiWins"] = r.WifiWins;
                o["OnlineMatches"] = r.OnlineMatches;
                o["WifiSeconds"] = r.WifiSeconds;
                o["WifiBestWinStreak"] = r.BestWin;
                o["WifiBestKillStreak"] = r.BestKill;
                o["ServerRank"] = true;
                return o.ToJsonString();
            }
            catch (JsonException)
            {
                return p.License;
            }
        }

        // a license upload: stored as before; from an app that reports its rank changes (SetLicenseReq.RankLedger, 0.13.1),
        // the first one starts the server's copy of this player's rank and later ones add each change once (StoreRank.cs)
        private OkMsg TakeLicense(string me, SetLicenseReq r)
        {
            string? before = _store.Get(me)?.License;
            _store.SetLicense(me, r.License);
            if (r.RankLedger)
            {
                int moved = _store.TakeRankChanges(me, before, r.License, r.Rank ?? new());
                if (moved > 0)
                {
                    Console.WriteLine($"rank: {me} {moved} change(s) taken");
                }
            }
            return new OkMsg { Done = true };
        }
    }
}
