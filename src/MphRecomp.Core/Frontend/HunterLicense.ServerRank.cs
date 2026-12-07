using System;
using System.Collections.Generic;
using System.Linq;
using MphRecomp.Online;

namespace MphRecomp.Frontend
{
    // The online rank kept by the server (server 0.13.1; docs/PROFILE_SYNC.md Phase 3, §12). The rule stays vanilla's and runs
    // here after every match, LAN and online alike (AfterMatch; owner 2026-12-03 "I want to have it be whatever vanilla mph is
    // for now"). Every change this device makes to the online numbers (a match, a quit penalty, a save import or its undo) is
    // kept here (UnsentRank, one per change, each with its own id) until a license upload hands it to the server, which adds
    // each id once. When the hub keeps this player's rank (WelcomeMsg.RankOwned), each fresh login takes its card's online
    // numbers plus this device's changes it hasn't got yet (TakeServerRank), so every device of this player shows the same
    // rank, nothing this device counted is undone, and a profile copied between devices can't add numbers up twice. Profiles
    // the hub keeps off the Gaming Hub (dev builds, test tools) and older hubs: the device keeps its own rank, and the
    // changes are dropped once a login shows nobody needs them.
    public sealed partial class HunterLicense
    {
        // when the server's online numbers were last taken (UTC; default = never): a profile merge takes the newer side's
        public DateTime ServerRankAt { get; set; }
        // the changes made here that the server hasn't taken yet, oldest first
        public List<PendingRank> UnsentRank { get; set; } = new();

        public const int MaxUnsentRank = 1000;

        public sealed class PendingRank
        {
            public string Id { get; set; } = "";
            public int Points { get; set; }
            public int Wins { get; set; }
            public int Matches { get; set; }
            public double Seconds { get; set; }
            // this device's best streaks after the change (the server keeps the larger)
            public int BestWin { get; set; }
            public int BestKill { get; set; }
            // went up with an upload at least once (the server may have it: never folded into another)
            public bool Sent { get; set; }
        }

        // (AfterMatch, ChargeQuitPenalty, ImportCart, UndoImport) what that moved since `before`, for the server
        private void AddRankChange(ServerNumbers before)
        {
            int points = RankPoints - before.Points, wins = WifiWins - before.Wins, matches = OnlineMatches - before.Matches;
            double seconds = WifiSeconds - before.Seconds;
            bool bests = WifiBestWinStreak > before.BestWin || WifiBestKillStreak > before.BestKill;
            if (points == 0 && wins == 0 && matches == 0 && seconds == 0 && !bests) return;
            UnsentRank ??= new();
            UnsentRank.Add(new PendingRank
            {
                Id = Guid.NewGuid().ToString("N"), Points = points, Wins = wins, Matches = matches, Seconds = seconds,
                BestWin = WifiBestWinStreak, BestKill = WifiBestKillStreak,
            });
            FoldRank();
        }

        // past MaxUnsentRank (a very long time offline): the two oldest changes no upload has carried become one with a new
        // id (the server can't have either), so the list stays bounded and nothing is lost
        private void FoldRank()
        {
            while (UnsentRank.Count > MaxUnsentRank)
            {
                int a = UnsentRank.FindIndex(e => !e.Sent);
                int b = a < 0 ? -1 : UnsentRank.FindIndex(a + 1, e => !e.Sent);
                if (b < 0)
                {
                    UnsentRank.RemoveAt(0); // (every one went up and none came back: the oldest)
                    continue;
                }
                PendingRank x = UnsentRank[a], y = UnsentRank[b];
                UnsentRank[a] = new PendingRank
                {
                    Id = Guid.NewGuid().ToString("N"), Points = x.Points + y.Points, Wins = x.Wins + y.Wins,
                    Matches = x.Matches + y.Matches, Seconds = x.Seconds + y.Seconds,
                    BestWin = Math.Max(x.BestWin, y.BestWin), BestKill = Math.Max(x.BestKill, y.BestKill),
                };
                UnsentRank.RemoveAt(b);
            }
        }

        // the changes for a license upload (the oldest RankChange.MaxPerUpload; the rest go with the next one); empty = none
        public List<RankChange> RankChanges()
        {
            UnsentRank ??= new();
            var send = new List<RankChange>();
            foreach (PendingRank e in UnsentRank.Take(RankChange.MaxPerUpload))
            {
                e.Sent = true;
                send.Add(new RankChange
                {
                    Id = e.Id, Points = e.Points, Wins = e.Wins, Matches = e.Matches, Seconds = (long)Math.Round(e.Seconds),
                    BestWin = e.BestWin, BestKill = e.BestKill,
                });
            }
            return send;
        }

        // the server took these (or, with no server rank, won't need them: this device's own rank has them). Returns
        // whether any went
        public bool RankSent(IEnumerable<string> ids)
        {
            var gone = ids.ToHashSet();
            return (UnsentRank ??= new()).RemoveAll(e => gone.Contains(e.Id)) > 0;
        }

        // the server's card (OnlineMenus.ParseLicense of WelcomeMsg.Me.License) taken: its online numbers plus this device's
        // changes the card doesn't have yet (the ones this login's upload carried, `sent`, which the server takes after the
        // card was made, and the ones still here). Returns whether anything changed
        public bool TakeServerRank(HunterLicense card, IReadOnlyCollection<RankChange>? sent = null)
        {
            var mine = new Dictionary<string, PendingRank>();
            foreach (RankChange c in sent ?? Array.Empty<RankChange>())
            {
                mine[c.Id] = new PendingRank { Id = c.Id, Points = c.Points, Wins = c.Wins, Matches = c.Matches, Seconds = c.Seconds,
                    BestWin = c.BestWin, BestKill = c.BestKill };
            }
            foreach (PendingRank e in UnsentRank ?? new()) mine[e.Id] = e;
            ServerNumbers at = new(DateTime.UtcNow, card.RankPoints, card.WifiWins, card.OnlineMatches, card.WifiSeconds,
                card.WifiBestWinStreak, card.WifiBestKillStreak);
            ServerNumbers was = OnlineNumbers();
            SetOnline(Plus(at, mine.Values));
            ServerNumbers now = OnlineNumbers();
            return now with { At = was.At } != was;
        }

        private sealed record ServerNumbers(DateTime At, int Points, int Wins, int Matches, double Seconds, int BestWin, int BestKill);

        private ServerNumbers OnlineNumbers() => new(ServerRankAt, RankPoints, WifiWins, OnlineMatches, WifiSeconds, WifiBestWinStreak, WifiBestKillStreak);

        // numbers with changes added (`sign` -1: taken back out), each kept in range
        private static ServerNumbers Plus(ServerNumbers n, IEnumerable<PendingRank> changes, int sign = 1)
        {
            long points = n.Points, wins = n.Wins, matches = n.Matches;
            double seconds = n.Seconds;
            int bestWin = n.BestWin, bestKill = n.BestKill;
            foreach (PendingRank e in changes)
            {
                (points, wins, matches, seconds) = (points + sign * e.Points, wins + sign * e.Wins, matches + sign * e.Matches, seconds + sign * e.Seconds);
                if (sign > 0) (bestWin, bestKill) = (Math.Max(bestWin, e.BestWin), Math.Max(bestKill, e.BestKill));
            }
            static int Count(long v) => (int)Math.Clamp(v, 0, int.MaxValue - 1);
            return new ServerNumbers(n.At, (int)Math.Clamp(points, 0, RankThresholds[4] - 1), Count(wins), Count(matches),
                double.IsFinite(seconds) ? Math.Max(0, seconds) : 0, Math.Max(0, bestWin), Math.Max(0, bestKill));
        }

        private void SetOnline(ServerNumbers n)
        {
            (RankPoints, WifiWins, OnlineMatches, WifiSeconds) = (n.Points, n.Wins, n.Matches, n.Seconds);
            (WifiBestWinStreak, WifiBestKillStreak, ServerRankAt) = (n.BestWin, n.BestKill, n.At);
            RankLevel = RankThresholds.Count(t => RankPoints >= t);
        }

        // (MergeProfile; `mine` / `minePending` = this license's before the merge) both sides' changes not on the server yet
        // are kept (each id once: the other device may still send its own, the server takes it once). Once either side has
        // the server's numbers, the online numbers are the newer server copy's plus every change kept, not a sum or the larger
        private void MergeServerRank(HunterLicense other, ServerNumbers mine, List<PendingRank> minePending)
        {
            var union = new Dictionary<string, PendingRank>();
            foreach (PendingRank e in minePending.Concat(other.UnsentRank ?? new()))
            {
                if (string.IsNullOrEmpty(e.Id)) continue;
                if (union.TryGetValue(e.Id, out PendingRank? had)) had.Sent |= e.Sent;
                else union[e.Id] = e;
            }
            UnsentRank = union.Values.ToList();
            FoldRank();
            if (mine.At == default && other.ServerRankAt == default) return;
            ServerNumbers from = other.ServerRankAt > mine.At
                ? Plus(other.OnlineNumbers(), other.UnsentRank ?? new(), -1)
                : Plus(mine, minePending, -1);
            SetOnline(Plus(from, UnsentRank));
        }
    }
}
