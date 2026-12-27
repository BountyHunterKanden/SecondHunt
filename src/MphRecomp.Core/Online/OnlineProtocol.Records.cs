using System.Collections.Generic;

namespace MphRecomp.Online
{
    // Head to head on the server (T3, server 0.7.0; docs/ONLINE_PLAY.md section 5): one record per pair of players, counted
    // once per finished match from the host's results, so both players' licenses show the same numbers (before, each device
    // counted its own and they drifted apart). Vanilla's license fields: rounds against, victories against, the last result.

    // a finished match's places, from the host's RESULTS. Online: GameId = the game it was played in (the server checks every
    // code against who was in that game when the match started; one report per match). LAN: GameId empty and Lan set (a LAN
    // match the server never saw: it trusts the host's word, a few an hour). MatchKey = the host's own id for this match (a
    // queued report sent again is counted once). Rows: every human seat with an online identity (bots and seats without one
    // left out); a team mode compares across teams only. The reply is an OkMsg (Done = counted now, false = already counted).
    // Errors: bad_result, not_in_game, too_many. An older server drops a connection that sends it (ServerAtLeast(SinceServer)).
    public sealed class MatchResultReq : OnlineMsg
    {
        public const string SinceServer = "0.7.0";
        public const int MaxRows = 8;
        public string GameId { get; set; } = "";
        public bool Lan { get; set; }
        public string MatchKey { get; set; } = "";
        public bool Teams { get; set; }
        public List<ResultRow> Rows { get; set; } = new();
        // the Gaming Hub (server 0.10.0, docs/GAMING_HUB.md; an older server ignores these): the mode and arena keys
        // (ContentKeys) and how long the match ran
        public string? Mode { get; set; }
        public string? Arena { get; set; }
        public int Seconds { get; set; }
        // server 0.13.6 (docs/PROFILE_SYNC.md §19): every human seat's signature over this result (ResultSigning.Statement:
        // the key, the game, teams and each row's seat, code, place and team). With one from every row the hub counts the
        // match's rank once, whoever sends it; without, it moves no rank (head to head as before). Copy = a guest's copy of
        // the set (sent only to a 0.13.6+ hub, which counts a match once; an older one would count it again per sender)
        public List<ResultSig>? Sigs { get; set; }
        public bool Copy { get; set; }
    }

    // one seat's signature (ResultSigning): its friend code, its public key (base64, 65 bytes: the code is made from it) and
    // the P-256 signature over the statement (base64, 64 bytes)
    public sealed class ResultSig
    {
        public string Code { get; set; } = "";
        public string Key { get; set; } = "";
        public string Sig { get; set; } = "";
    }

    // server 0.13.6: the answer to a signed result: Verdict = counted (rank moved now), already (counted before), waiting (a
    // player in it has never logged in: counted at their first login), refused (Why: a signature missing or wrong, ...)
    public sealed class ResultVerdictMsg : OnlineMsg
    {
        public const string Counted = "counted", Already = "already", Waiting = "waiting", Refused = "refused";
        public string Verdict { get; set; } = "";
        public string Why { get; set; } = "";
    }

    public sealed class ResultRow
    {
        public string Code { get; set; } = "";
        // 0 = first; equal places tie
        public int Place { get; set; }
        public int Team { get; set; } = -1;
        // the seat it played in (0.13.6, part of the signed statement; -1 from an older client)
        public int Seat { get; set; } = -1;
        // the Gaming Hub's numbers for this seat (null from an older client)
        public ResultStats? Stats { get; set; }
    }

    // one seat's match numbers for the Gaming Hub (ContentKeys for the hunter and the weapon keys)
    public sealed class ResultStats
    {
        public string Hunter { get; set; } = "";
        public int Kills { get; set; }
        public int Deaths { get; set; }
        public int Headshots { get; set; }
        public int AltKills { get; set; }
        public int BestStreak { get; set; }
        public int Shots { get; set; } // shots fired (0 from a client before SHOTS FIRED)
        // kills per weapon key (alt_form included)
        public Dictionary<string, int> Weapons { get; set; } = new();
    }

    // the viewer's record against a player (PlayerCard.Record): Last = HeadToHeadInfo.Victory / Defeat / Tie from the viewer's
    // side
    public sealed class HeadToHeadInfo
    {
        public const string Victory = "victory", Defeat = "defeat", Tie = "tie";
        public int Rounds { get; set; }
        public int Victories { get; set; }
        public string Last { get; set; } = "";
    }
}
