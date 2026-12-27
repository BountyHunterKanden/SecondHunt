using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace MphRecomp.Online
{
    // Signed match results (server 0.13.6; docs/PROFILE_SYNC.md §19; owner 2026-12-15 "yes this design"). A device is never
    // the authority for a number other players see: a LAN or player-hosted online match moves the hub's rank only when every
    // human player in it vouched for the same result with their hunter's own signing key (OnlineIdentity, the P-256 key the
    // login already uses). The statement is plain text both sides build the same way from the result's fields; each seat
    // signs it, the host collects the set (over the match's replay link: Replay/ResultSwap.cs) and every device keeps a copy
    // to send. The hub checks each signature against the key the code was made from (FriendCodes.FromKey) and, for a hunter
    // it knows, the key it has stored. Compiled into the server too (SecondHunt.Server links Online/*.cs).
    public static class ResultSigning
    {
        // the hub that checks signatures and keeps rank from them
        public const string SinceServer = "0.13.6";
        private const string Head = "SHRESULT1";

        // the text every seat signs: the match key, where it was played (an online game's id; "lan"), teams, then each row by
        // seat: seat, code, place, team
        public static byte[] Statement(string matchKey, string gameId, bool lan, bool teams, IEnumerable<ResultRow> rows)
        {
            var sb = new StringBuilder();
            sb.Append(Head).Append('\n').Append(matchKey).Append('\n').Append(lan ? "lan" : "online " + gameId).Append('\n')
                .Append(teams ? '1' : '0');
            foreach (ResultRow r in rows.OrderBy(r => r.Seat).ThenBy(r => r.Code, StringComparer.Ordinal))
            {
                sb.Append('\n').Append(r.Seat).Append(' ').Append(r.Code).Append(' ').Append(r.Place).Append(' ').Append(r.Team);
            }
            return Encoding.UTF8.GetBytes(sb.ToString());
        }

        public static byte[] Statement(MatchResultReq r) => Statement(r.MatchKey, r.GameId ?? "", r.Lan, r.Teams, r.Rows ?? new());

        public static ResultSig Sign(OnlineIdentity id, byte[] statement) => new()
        {
            Code = id.FriendCode,
            Key = Convert.ToBase64String(id.PublicKey),
            Sig = Convert.ToBase64String(id.Sign(statement)),
        };

        // the signature is this code's (its key makes the code) and signs the statement; storedKey: the key the hub has for
        // this code (null = a hunter it hasn't seen log in yet)
        public static bool Check(ResultSig? s, byte[] statement, byte[]? storedKey = null)
        {
            if (s == null || string.IsNullOrEmpty(s.Code)) return false;
            byte[] key, sig;
            try
            {
                key = Convert.FromBase64String(s.Key ?? "");
                sig = Convert.FromBase64String(s.Sig ?? "");
            }
            catch (FormatException)
            {
                return false;
            }
            if (key.Length != 65 || sig.Length != 64 || FriendCodes.FromKey(key) != s.Code) return false;
            if (storedKey != null && !storedKey.AsSpan().SequenceEqual(key)) return false;
            return OnlineIdentity.Verify(key, statement, sig);
        }

        // every row signed, each by its own code and over this statement (storedKey: the hub's key per code, or null)
        public static bool Complete(MatchResultReq r, Func<string, byte[]?>? storedKey = null)
        {
            if (r.Rows is not { Count: >= 2 } rows || r.Sigs == null) return false;
            byte[] statement = Statement(r);
            foreach (ResultRow row in rows)
            {
                ResultSig? s = r.Sigs.FirstOrDefault(x => x.Code == row.Code);
                if (!Check(s, statement, storedKey?.Invoke(row.Code))) return false;
            }
            return true;
        }

        // the LAN join's proof (LanSession: the host's challenge, the joiner's answer): the hunter at this seat holds the
        // key its code was made from
        public static byte[] JoinProof(byte[] nonce, string romKey) =>
            Encoding.UTF8.GetBytes("SHLANJOIN1\n" + Convert.ToHexString(nonce) + "\n" + romKey);
    }
}
