using System;
using System.Collections.Generic;
using System.Linq;
using MphRecomp.Online;

namespace MphRecomp.Frontend
{
    // The online rank kept by the hub (server 0.13.6; docs/PROFILE_SYNC.md §19; owner 2026-12-15 "yes this design": a device
    // is never the authority for a number other players see). The rule stays vanilla's and runs here after every match, LAN
    // and online alike, so the rank moves at once (AfterMatch; owner 2026-12-03 "I want to have it be whatever vanilla mph
    // is for now"). Every change this device makes to the online numbers (a match, a quit penalty) is kept here (UnsentRank,
    // one per change, each with its own id, what made it and, for a match, its signed result's key) until the hub decides
    // it. A license upload carries them; the hub answers with its own numbers and each change's fate (LicenseRankMsg:
    // taken = in its numbers now, refused = never will be, waiting = not yet). This device then shows the hub's numbers
    // (Hub) plus the changes still waiting, so a change shows as soon as it's made, is never shown as lost while the hub
    // waits on it, and is never counted twice: a decided id is remembered (RankDecided) and a profile merge (pack / CLOUD
    // SAVE) drops it from the other copy too. That was the double count of 12-15: a change copied to another device by a
    // merge, sent from both, added on top of a card that had it already (-serverranktest DoubleCount).
    //   Profiles the hub keeps off the Gaming Hub (dev builds, test tools) and hubs before 0.13.6: the device keeps its own
    // rank and the changes are dropped once a login shows nobody needs them (RankSent).
    //   A save import (ImportCart) leaves no change: the hub can't check a DS save. Imported after the hub's numbers came, its
    // online numbers stay on this device's own card on top of the hub's (ImportExtra); other players see the hub's.
    public sealed partial class HunterLicense
    {
        // when the hub's numbers were last taken (UTC; default = never): a profile merge takes the newer side's
        public DateTime ServerRankAt { get; set; }
        // the hub's numbers as last taken (null = never: this device's own rank)
        public HubNumbers? Hub { get; set; }
        // the changes made here that the hub hasn't decided yet, oldest first
        public List<PendingRank> UnsentRank { get; set; } = new();
        // the ids the hub decided (taken or refused), newest last: a merged copy that still carries one doesn't bring it back
        public List<string> RankDecided { get; set; } = new();

        public const int MaxUnsentRank = 1000, MaxRankDecided = 512;
        // a match change still waiting this long (its signed result never came, an opponent never logged in) is let go
        public static readonly TimeSpan WaitingKeep = TimeSpan.FromDays(45);

        public sealed class HubNumbers
        {
            public int Points { get; set; }
            public int Wins { get; set; }
            public int Matches { get; set; }
            public double Seconds { get; set; }
            public int BestWin { get; set; }
            public int BestKill { get; set; }
        }

        public sealed class PendingRank
        {
            public string Id { get; set; } = "";
            public int Points { get; set; }
            public int Wins { get; set; }
            public int Matches { get; set; }
            public double Seconds { get; set; }
            // this device's best streaks after the change (the hub keeps its own)
            public int BestWin { get; set; }
            public int BestKill { get; set; }
            // went up with an upload at least once (the hub may have decided it: never folded into another)
            public bool Sent { get; set; }
            // RankChange.MatchKind / Quit / Served (null: made by an app before 0.13.6)
            public string? Kind { get; set; }
            // a match's signed result key (ResultSigning; null = not every player signed: the hub refuses it)
            public string? Match { get; set; }
            public DateTime Made { get; set; }
        }

        // (AfterMatch, ChargeQuitPenalty) what that moved since `before`, for the hub
        private void AddRankChange(ServerNumbers before, string kind)
        {
            int points = RankPoints - before.Points, wins = WifiWins - before.Wins, matches = OnlineMatches - before.Matches;
            double seconds = WifiSeconds - before.Seconds;
            bool bests = WifiBestWinStreak > before.BestWin || WifiBestKillStreak > before.BestKill;
            if (points == 0 && wins == 0 && matches == 0 && seconds == 0 && !bests) return;
            UnsentRank ??= new();
            UnsentRank.Add(new PendingRank
            {
                Id = Guid.NewGuid().ToString("N"), Points = points, Wins = wins, Matches = matches, Seconds = seconds,
                BestWin = WifiBestWinStreak, BestKill = WifiBestKillStreak, Kind = kind, Made = DateTime.UtcNow,
            });
            FoldRank();
        }

        // the match just counted (CountMatch): its change was a served match's (the hub counts it from its own match host),
        // or its signed result's key came (every player signed: ResultSwap). Returns whether a change took it
        public bool MarkMatchChange(string? kind = null, string? match = null, TimeSpan? within = null)
        {
            DateTime after = DateTime.UtcNow - (within ?? TimeSpan.FromMinutes(10));
            // (only the newest match's change: an older one never takes a later match's key)
            PendingRank? e = (UnsentRank ?? new()).LastOrDefault(x => x.Kind is RankChange.MatchKind or RankChange.Served);
            if (e == null || e.Kind != RankChange.MatchKind || e.Match != null || e.Sent || e.Made < after) return false;
            if (kind != null) e.Kind = kind;
            if (match != null) e.Match = match;
            return true;
        }

        // past MaxUnsentRank (a very long time offline): the two oldest changes no upload has carried become one with a new
        // id (the hub can't have either), so the list stays bounded and nothing is lost. Only two of one kind and key fold
        private void FoldRank()
        {
            while (UnsentRank.Count > MaxUnsentRank)
            {
                int a = UnsentRank.FindIndex(e => !e.Sent);
                int b = a < 0 ? -1 : UnsentRank.FindIndex(a + 1, e => !e.Sent && e.Kind == UnsentRank[a].Kind && e.Match == UnsentRank[a].Match);
                if (b < 0)
                {
                    UnsentRank.RemoveAt(a < 0 ? 0 : a); // (nothing to fold it with: the oldest goes)
                    continue;
                }
                PendingRank x = UnsentRank[a], y = UnsentRank[b];
                UnsentRank[a] = new PendingRank
                {
                    Id = Guid.NewGuid().ToString("N"), Points = x.Points + y.Points, Wins = x.Wins + y.Wins,
                    Matches = x.Matches + y.Matches, Seconds = x.Seconds + y.Seconds,
                    BestWin = Math.Max(x.BestWin, y.BestWin), BestKill = Math.Max(x.BestKill, y.BestKill),
                    Kind = x.Kind, Match = x.Match, Made = y.Made,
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
                    BestWin = e.BestWin, BestKill = e.BestKill, Kind = e.Kind, Match = e.Match,
                });
            }
            return send;
        }

        // no hub keeps this rank (an older hub, a profile kept off the Gaming Hub): this device's own rank has these, nobody
        // needs them. Returns whether any went
        public bool RankSent(IEnumerable<string> ids)
        {
            var gone = ids.ToHashSet();
            return (UnsentRank ??= new()).RemoveAll(e => gone.Contains(e.Id)) > 0;
        }

        // the hub's answer to a license upload (LicenseRankMsg): its numbers, the changes it decided off the list (and
        // remembered), long-waiting ones let go; the online numbers are then the hub's plus what still waits. Returns whether
        // anything changed
        public bool TakeHubRank(HubRankInfo? rank, IEnumerable<string> taken, IEnumerable<string> refused)
        {
            ServerNumbers was = OnlineNumbers();
            HubNumbers? hubWas = Hub;
            var decided = taken.Concat(refused).Where(id => !string.IsNullOrEmpty(id)).ToHashSet();
            DateTime old = DateTime.UtcNow - WaitingKeep;
            foreach (PendingRank e in (UnsentRank ??= new()).Where(e => e.Kind == RankChange.MatchKind && e.Made != default && e.Made < old))
            {
                decided.Add(e.Id);
            }
            UnsentRank.RemoveAll(e => decided.Contains(e.Id));
            Decided(decided);
            if (rank != null)
            {
                Hub = new HubNumbers
                {
                    Points = Math.Clamp(rank.Points, 0, RankThresholds[4] - 1), Wins = Math.Max(0, rank.WifiWins),
                    Matches = Math.Max(0, rank.OnlineMatches), Seconds = Math.Max(0, rank.WifiSeconds), BestWin = Math.Max(0, rank.BestWin),
                    BestKill = Math.Max(0, rank.BestKill),
                };
                ServerRankAt = DateTime.UtcNow;
            }
            if (Hub != null) ShowHub();
            return OnlineNumbers() with { At = was.At } != was || hubWas == null && Hub != null;
        }

        private void Decided(IEnumerable<string> ids)
        {
            RankDecided ??= new();
            foreach (string id in ids)
            {
                if (!RankDecided.Contains(id)) RankDecided.Add(id);
            }
            if (RankDecided.Count > MaxRankDecided) RankDecided.RemoveRange(0, RankDecided.Count - MaxRankDecided);
        }

        // the online numbers this device shows: the hub's, plus every change still waiting, plus a save import's made after the
        // hub's numbers came (this device's own card only)
        private void ShowHub()
        {
            if (Hub is not HubNumbers h) return;
            ServerNumbers n = Plus(new ServerNumbers(ServerRankAt, h.Points, h.Wins, h.Matches, h.Seconds, h.BestWin, h.BestKill), UnsentRank ?? new());
            if (Imported is { AfterHub: true } r)
            {
                n = Plus(n, new[] { new PendingRank { Points = r.PointsAfter - r.PointsBefore, Wins = r.WifiWins, Matches = r.OnlineMatches,
                    Seconds = r.WifiSeconds, BestWin = r.BestsAfter.ElementAtOrDefault(0), BestKill = r.BestsAfter.ElementAtOrDefault(1) } });
            }
            SetOnline(n);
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

        // (Load) a license from the 0.13.1 ledger has the hub's time but not its numbers: they are its numbers less its changes
        private void LoadHub()
        {
            RankDecided = (RankDecided ?? new()).Where(id => !string.IsNullOrEmpty(id) && id.Length <= 64).Distinct().TakeLast(MaxRankDecided).ToList();
            if (Hub == null && ServerRankAt != default)
            {
                ServerNumbers h = Plus(OnlineNumbers(), UnsentRank ?? new(), -1);
                Hub = new HubNumbers { Points = h.Points, Wins = h.Wins, Matches = h.Matches, Seconds = h.Seconds, BestWin = h.BestWin, BestKill = h.BestKill };
            }
            if (Hub is HubNumbers n)
            {
                n.Points = Math.Clamp(n.Points, 0, RankThresholds[4] - 1);
                (n.Wins, n.Matches, n.BestWin, n.BestKill) = (Math.Max(0, n.Wins), Math.Max(0, n.Matches), Math.Max(0, n.BestWin), Math.Max(0, n.BestKill));
                n.Seconds = double.IsFinite(n.Seconds) ? Math.Max(0, n.Seconds) : 0;
            }
        }

        // (MergeProfile; `mine` / `minePending` / `mineHub` = this license's before the merge) both sides' changes the hub
        // hasn't decided are kept (each id once: the other device may still send its own, the hub decides it once), less any
        // either side knows was decided. Once either side has the hub's numbers, the online numbers are the newer side's hub
        // numbers plus every change kept, not a sum or the larger
        private void MergeServerRank(HunterLicense other, ServerNumbers mine, List<PendingRank> minePending, HubNumbers? mineHub)
        {
            Decided(other.RankDecided ?? new());
            var decided = RankDecided.ToHashSet();
            var union = new Dictionary<string, PendingRank>();
            foreach (PendingRank e in minePending.Concat(other.UnsentRank ?? new()))
            {
                if (string.IsNullOrEmpty(e.Id) || decided.Contains(e.Id)) continue;
                if (union.TryGetValue(e.Id, out PendingRank? had))
                {
                    had.Sent |= e.Sent;
                    had.Match ??= e.Match;
                }
                else union[e.Id] = e;
            }
            UnsentRank = union.Values.ToList();
            FoldRank();
            other.LoadHub();
            if (mineHub == null && other.Hub == null) return;
            bool theirs = other.Hub != null && (mineHub == null || other.ServerRankAt > mine.At);
            Hub = theirs ? other.Hub : mineHub;
            ServerRankAt = theirs ? other.ServerRankAt : mine.At;
            ShowHub();
        }
    }
}
