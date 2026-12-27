using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using MphRecomp.Online;

namespace SecondHunt.Server
{
    // Head to head on the server (T3, 0.7.0; docs/ONLINE_PLAY.md section 5). Each device used to count its own record as it
    // reached RESULTS (by names matched to seats), so two players' licenses disagreed. Now the host reports a finished match's
    // places once (MatchResultReq) and every pair of human opponents in it moves on together; licenses read the record back
    // on the player card (PlayerCard.Record). An online match is checked against who was in its game when it started
    // (RoundStarted, from StartGame); a LAN match the server never saw takes the host's word, a few an hour, each once.
    public sealed partial class Hub
    {
        public const int MaxLanReportsPerHour = 20;
        private static readonly TimeSpan RoundKeep = TimeSpan.FromHours(6);

        // the newest started match of each game (under _gamesLock): who was in it, when, and whether it was reported
        private sealed class Round
        {
            public HashSet<string> Members { get; } = new();
            public DateTime At { get; } = DateTime.UtcNow;
            public bool Reported { get; set; }
            // a served game's match: the match host reports it (HubServed.cs), the players' reports aren't taken
            public bool Served { get; set; }
            // the game's match before this one: its players' replays can still come from the match host (a recording that
            // didn't reach a guest goes to their mailbox when the next match starts: HubReplays.ServedReplay)
            public HashSet<string> Earlier { get; } = new();
        }

        private readonly Dictionary<string, Round> _rounds = new();
        // LAN reports already counted (reporter + its MatchKey) and when, for the hourly cap and repeats (under _recordsLock)
        private readonly object _recordsLock = new();
        private readonly Dictionary<string, DateTime> _lanReports = new();

        // StartGame (under _gamesLock): a match of this game starts with these players
        private void RoundStarted(Game g)
        {
            DateTime old = DateTime.UtcNow - RoundKeep;
            foreach (string id in _rounds.Where(r => r.Value.At < old).Select(r => r.Key).ToList())
            {
                _rounds.Remove(id);
            }
            var round = new Round { Served = g.MatchHost != null };
            round.Members.UnionWith(g.Slots.Values);
            if (_rounds.TryGetValue(g.Id, out Round? before)) round.Earlier.UnionWith(before.Members);
            _rounds[g.Id] = round;
        }

        private OnlineMsg MatchResult(string me, MatchResultReq r)
        {
            List<ResultRow> rows = r.Rows ?? new List<ResultRow>();
            // (0.13.6: every human's signature over it: a hunter who has never logged in may be in it, their key makes their code)
            bool signed = r.Sigs != null && r.Sigs.Count <= MatchResultReq.MaxRows && rows.Count is >= 2 and <= MatchResultReq.MaxRows
                && ResultSigning.Complete(r, _store.KeyOf);
            if (rows.Count < 2 || rows.Count > MatchResultReq.MaxRows || r.MatchKey.Length is 0 or > 64
                || rows.Select(x => x.Code).Distinct().Count() != rows.Count
                || rows.Any(x => x.Place is < 0 or >= MatchResultReq.MaxRows || x.Team is < -1 or > 3 || (!signed && _store.Get(x.Code) == null)))
            {
                if (r.Sigs != null)
                {
                    return new ResultVerdictMsg { Verdict = ResultVerdictMsg.Refused, Why = "not a match result, or a signature is missing" };
                }
                throw new OnlineException("bad_result", "not a match result");
            }
            if (signed)
            {
                return SignedResult(me, r);
            }
            if (r.Copy)
            {
                // (a guest's copy whose signatures don't all check: the host's own report counts the match, not this)
                return new ResultVerdictMsg { Verdict = ResultVerdictMsg.Refused, Why = "a signature is missing or wrong" };
            }
            OkMsg plain = PlainResult(me, r, rows);
            return r.Sigs != null ? new ResultVerdictMsg { Verdict = ResultVerdictMsg.Refused, Why = "a signature is missing or wrong" } : plain;
        }

        // a result one device reports (every app before 0.13.6, or a match whose signatures didn't all come): head to head and
        // the Gaming Hub's online stats as before, no rank
        private OkMsg PlainResult(string me, MatchResultReq r, List<ResultRow> rows)
        {
            // (the same match's signed set came first: it counted head to head and the stats; a host's unsigned report of it,
            // sent after the app closed mid-swap, counts nothing more)
            if (_store.ResultSeen(r.MatchKey))
            {
                return new OkMsg { Done = false };
            }
            if (r.Lan)
            {
                if (rows.All(x => x.Code != me))
                {
                    throw new OnlineException("bad_result", "a LAN result names its reporter");
                }
                lock (_recordsLock)
                {
                    DateTime now = DateTime.UtcNow;
                    foreach (string k in _lanReports.Where(e => e.Value < now - TimeSpan.FromDays(1)).Select(e => e.Key).ToList())
                    {
                        _lanReports.Remove(k);
                    }
                    string key = me + "|" + r.MatchKey;
                    if (_lanReports.ContainsKey(key))
                    {
                        return new OkMsg { Done = false }; // (sent again from the device's queue: counted already)
                    }
                    if (_lanReports.Count(e => e.Key.StartsWith(me + "|", StringComparison.Ordinal) && e.Value > now - TimeSpan.FromHours(1))
                        >= MaxLanReportsPerHour)
                    {
                        throw new OnlineException("too_many", "too many LAN results this hour");
                    }
                    _lanReports[key] = now;
                }
            }
            else
            {
                DateTime started;
                lock (_gamesLock)
                {
                    if (!_rounds.TryGetValue(r.GameId ?? "", out Round? round) || !round.Members.Contains(me))
                    {
                        throw new OnlineException("not_in_game", "no such match of yours");
                    }
                    if (rows.Any(x => !round.Members.Contains(x.Code)))
                    {
                        throw new OnlineException("bad_result", "a player who wasn't in the match");
                    }
                    if (round.Reported || round.Served)
                    {
                        return new OkMsg { Done = false };
                    }
                    round.Reported = true;
                    started = round.At;
                }
                CountHubStats(rows, r.Teams, r.Mode, r.Arena, r.Seconds, started); // (the Gaming Hub: online only, HubStats.cs)
            }
            return new OkMsg { Done = CountHeadToHead(rows, r.Teams) > 0 };
        }

        // (0.13.6) a result every human in it signed: counted once whoever sends it (the host, or a guest's copy), and only
        // then does it move rank (StoreRank.AddMatchRank). A hunter in it who has never logged in: kept until they do
        // (owner's default 2026-12-15). An online one must still be a match of a game here, its players those in it
        private ResultVerdictMsg SignedResult(string me, MatchResultReq r, bool parked = false)
        {
            List<ResultRow> rows = r.Rows;
            if (!parked && rows.All(x => x.Code != me))
            {
                return new ResultVerdictMsg { Verdict = ResultVerdictMsg.Refused, Why = "a result names its sender" };
            }
            if (_store.ResultKnown(r.MatchKey))
            {
                return new ResultVerdictMsg { Verdict = ResultVerdictMsg.Already };
            }
            DateTime started = DateTime.UtcNow;
            bool countStats = false;
            // (the host's unsigned report of this match came first, when its app closed mid-swap: head to head is counted;
            // the signed set still moves rank)
            bool plainFirst;
            lock (_recordsLock) plainFirst = r.Lan && _lanReports.Keys.Any(k => k.EndsWith("|" + r.MatchKey, StringComparison.Ordinal));
            if (!r.Lan)
            {
                lock (_gamesLock)
                {
                    if (!_rounds.TryGetValue(r.GameId ?? "", out Round? round) || rows.Any(x => !round.Members.Contains(x.Code)))
                    {
                        return new ResultVerdictMsg { Verdict = ResultVerdictMsg.Refused, Why = "not a match of a game on this hub" };
                    }
                    if (round.Served)
                    {
                        return new ResultVerdictMsg { Verdict = ResultVerdictMsg.Already }; // (the match host's report counts it)
                    }
                    countStats = !round.Reported;
                    plainFirst = round.Reported;
                    round.Reported = true;
                    started = round.At;
                }
            }
            if (rows.Any(x => _store.Get(x.Code) == null))
            {
                // (only LAN can name a hunter the hub has never seen: an online game's players all logged in)
                _store.Park(r.MatchKey, JsonSerializer.Serialize(r, OnlineProtocol.Json), rows.Select(x => x.Code).Where(c => _store.Get(c) != null));
                return new ResultVerdictMsg { Verdict = ResultVerdictMsg.Waiting, Why = "a player in it has never logged in" };
            }
            if (countStats)
            {
                CountHubStats(rows, r.Teams, r.Mode, r.Arena, r.Seconds, started); // (online only, as a plain report would)
            }
            if (!plainFirst) CountHeadToHead(rows, r.Teams);
            string verdict = CountMatchRank(rows, r.Teams, r.Lan, r.Seconds, r.MatchKey);
            Console.WriteLine($"signed result {r.MatchKey} ({(r.Lan ? "LAN" : "online " + r.GameId)}, {rows.Count} players): {verdict}");
            return new ResultVerdictMsg
            {
                Verdict = verdict,
                Why = verdict == ResultVerdictMsg.Refused ? "a player in it is kept off the Gaming Hub" : "",
            };
        }

        // the match's rank, from the hub's own numbers (StoreRank.AddMatchRank); key: a signed result's (null for a served one)
        private string CountMatchRank(List<ResultRow> rows, bool teams, bool lan, int seconds, string? key)
        {
            var lines = rows.Select(x => new Store.RankLine(x.Code, x.Place, teams ? x.Team : -1, Math.Clamp(x.Stats?.BestStreak ?? 0, 0, 99))).ToList();
            List<string> moved = _store.AddMatchRank(lines, teams, lan, Math.Clamp(seconds, 0, MaxMatchSeconds));
            string verdict = moved.Count > 0 ? ResultVerdictMsg.Counted : ResultVerdictMsg.Refused;
            if (key != null)
            {
                _store.MarkResult(rows.Select(x => x.Code), key, moved.Count > 0 ? Store.ResultCounted : Store.ResultRefused,
                    moved.Count > 0 ? (lan ? "lan" : "online") : "kept off the Gaming Hub");
            }
            return verdict;
        }

        // a hunter's first login: the signed results kept for them count now (each still needs every player known)
        private void CountParked(string code)
        {
            foreach (string json in _store.TakeParked(code))
            {
                MatchResultReq? r;
                try
                {
                    r = JsonSerializer.Deserialize<MatchResultReq>(json, OnlineProtocol.Json);
                }
                catch (JsonException)
                {
                    continue;
                }
                if (r?.Rows != null && ResultSigning.Complete(r, _store.KeyOf))
                {
                    ResultVerdictMsg v = SignedResult(code, r, parked: true);
                    Console.WriteLine($"parked result {r.MatchKey} at {code}'s first login: {v.Verdict}");
                }
            }
        }

        // every pair of opponents in a finished match moves on together (teammates aren't opponents); the pairs counted
        private int CountHeadToHead(List<ResultRow> rows, bool teams)
        {
            int pairs = 0;
            for (int i = 0; i < rows.Count; i++)
            {
                for (int j = i + 1; j < rows.Count; j++)
                {
                    ResultRow a = rows[i], b = rows[j];
                    if (teams && a.Team >= 0 && a.Team == b.Team)
                    {
                        continue; // (teammates aren't opponents)
                    }
                    _store.AddHeadToHead(a.Code, b.Code, a.Place, b.Place);
                    pairs++;
                }
            }
            return pairs;
        }
    }
}
