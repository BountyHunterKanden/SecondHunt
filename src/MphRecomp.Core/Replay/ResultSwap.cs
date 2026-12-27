using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using MphRecomp.Frontend;
using MphRecomp.Online;

namespace MphRecomp.Replay
{
    // Signing a network match's result (server 0.13.6; docs/PROFILE_SYNC.md §19; owner 2026-12-15 "yes this design"): at
    // RESULTS of a LAN or player-hosted online match, every human device signs the same result with its hunter's key and the
    // set goes to the hub, which counts the match's rank only with every signature (ResultSigning). It rides the match's
    // replay link (ReplayLink kinds Result / Sign / Sigs), so LAN needs no hub to swap them:
    //   host:  its result (the head to head report's rows, each with its seat) goes to every guest that has a row, the host
    //          signs it too; with every row's signature it sends the set back to the guests and queues it; after WaitMs
    //          without them (an older guest never answers) it queues the result unsigned, as before (no rank on the hub).
    //   guest: checks every row against its own RESULTS (each seat's place and team, its own code at its own seat, the
    //          match it played), signs and sends its signature; the full set comes back and it queues its own copy, so the
    //          result reaches the hub from whichever device logs in first (the hub counts it once).
    // A served match's host never sends a result (its match host reports to the hub itself), nor does an older host.
    public sealed class ResultSwap
    {
        public const int WaitMs = 8000;
        private const int GuestWaitMs = 14000;

        // the menus: this device's hunter (one is made for a player who has never been online: OnlineIdentity.ForLan)
        public static Func<OnlineIdentity?>? Identity { get; set; }
        // the menus: a result to queue for the hub (signed: every row's signature on it; a guest's copy has Copy set)
        public static event Action<MatchResultReq, bool>? Done;
        // the latest link's swap (one match at a time on a device)
        public static ResultSwap? Current { get; private set; }

        // (tests: two ends in one process) this end's own hunter and result handler in place of the static ones
        public Func<OnlineIdentity?>? OwnIdentity { get; set; }
        public Action<MatchResultReq, bool>? OwnDone { get; set; }

        private readonly object _lock = new();
        private readonly ReplayLink _link;
        // host
        private MatchResultReq? _req, _plain;
        private byte[]? _statement;
        private readonly Dictionary<string, ResultSig> _sigs = new();
        private bool _hostOpen;
        private long _hostUntil;
        // guest
        private MatchResultReq? _offer;
        private (MatchResults Results, string? GameId)? _mine;
        private bool _guestSigned, _guestDone;
        private long _guestUntil = Environment.TickCount64 + 60 * 60 * 1000L; // (until RESULTS says; the link's own stall ends a hold)

        // the key of the last result this device saw signed by everyone (taken by the license's change: CountMatch)
        private static readonly object s_keyLock = new();
        private static string? s_signedKey;
        private static long s_signedAt;

        // (ReplayLink's constructor) a new match's link: what the last one swapped is done with
        public ResultSwap(ReplayLink link)
        {
            _link = link;
            Current = this;
            link.ResultReceived += OnOffer;
            link.SignReceived += OnSign;
            link.SigsReceived += OnSigs;
        }

        private OnlineIdentity? Me => (OwnIdentity ?? Identity)?.Invoke();

        private void Finish(MatchResultReq req, bool signed)
        {
            if (OwnDone != null) OwnDone(req, signed);
            else Done?.Invoke(req, signed);
        }

        // the link's side channel holds on while a swap is under way (MatchReplay's ReplayLinkHold, LanSession.KeepOpen)
        public static bool Busy => Current?.IsBusy == true;

        public bool IsBusy
        {
            get
            {
                lock (_lock)
                {
                    long now = Environment.TickCount64;
                    return _hostOpen && now < _hostUntil || !_link.IsHost && !_guestDone && now < _guestUntil;
                }
            }
        }

        // the host at RESULTS: its result, rows with their seats (head to head's report), and plain: what goes unsigned if not
        // everyone signs (the rows of hunters who have been online; null: nothing). false = no swap (no hunter here, fewer
        // than two rows, not this link's host): queue plain as before
        public bool Begin(MatchResultReq req, MatchResultReq? plain, int localSeat)
        {
            OnlineIdentity? me = Me;
            if (me == null || !_link.IsHost || req.Rows.Count < 2 || req.Rows.Any(r => r.Seat < 0)) return false;
            if (req.Rows.FirstOrDefault(r => r.Seat == localSeat)?.Code != me.FriendCode) return false;
            byte[] statement = ResultSigning.Statement(req);
            string offer = JsonSerializer.Serialize(req, OnlineProtocol.Json);
            lock (_lock)
            {
                if (_hostOpen || _req != null) return false;
                _req = req;
                _plain = plain;
                _statement = statement;
                _sigs[me.FriendCode] = ResultSigning.Sign(me, statement);
                _hostOpen = true;
                _hostUntil = Environment.TickCount64 + WaitMs + 2000;
            }
            foreach (ResultRow row in req.Rows.Where(r => r.Seat != localSeat))
            {
                _link.SendResult(row.Seat, Encoding.UTF8.GetBytes(offer));
            }
            Console.WriteLine($"result swap: asked {req.Rows.Count - 1} guest(s) to sign match {req.MatchKey}");
            _ = Task.Delay(WaitMs).ContinueWith(_ => HostFinish(timedOut: true));
            HostFinish(timedOut: false); // (no guests to wait for: done now)
            return true;
        }

        // RESULTS on a guest (its own results: the host's result is checked against these)
        public void Results(MatchResults r, string? gameId)
        {
            lock (_lock)
            {
                _mine = (r, gameId);
                _guestUntil = Environment.TickCount64 + GuestWaitMs;
            }
            if (!_link.IsHost) TrySign();
        }

        // the key of a result signed by everyone in the last few minutes, once
        public static string? TakeSignedKey()
        {
            lock (s_keyLock)
            {
                if (s_signedKey == null || Environment.TickCount64 - s_signedAt > 10 * 60 * 1000) return null;
                string key = s_signedKey;
                s_signedKey = null;
                return key;
            }
        }

        public static string? PeekSignedKey()
        {
            lock (s_keyLock) return s_signedKey;
        }

        private static void Signed(string key)
        {
            lock (s_keyLock)
            {
                s_signedKey = key;
                s_signedAt = Environment.TickCount64;
            }
        }

        // (host) a guest's signature
        private void OnSign(int seat, byte[] blob)
        {
            ResultSig? sig;
            try
            {
                sig = JsonSerializer.Deserialize<ResultSig>(blob, OnlineProtocol.Json);
            }
            catch (JsonException)
            {
                return;
            }
            lock (_lock)
            {
                if (!_hostOpen || _req == null || _statement == null || sig == null) return;
                ResultRow? row = _req.Rows.FirstOrDefault(r => r.Seat == seat);
                if (row == null || row.Code != sig.Code || !ResultSigning.Check(sig, _statement))
                {
                    Console.Error.WriteLine($"result swap: seat {seat}'s signature doesn't match its row");
                    return;
                }
                _sigs[sig.Code] = sig;
            }
            HostFinish(timedOut: false);
        }

        // (host) every row signed: the set to the guests and queued; out of time: queued unsigned
        private void HostFinish(bool timedOut)
        {
            MatchResultReq? done;
            bool signed;
            lock (_lock)
            {
                if (!_hostOpen || _req == null) return;
                signed = _req.Rows.All(r => _sigs.ContainsKey(r.Code));
                if (!signed && !timedOut) return;
                _hostOpen = false;
                done = signed ? _req : _plain;
                if (signed) done!.Sigs = _req.Rows.Select(r => _sigs[r.Code]).ToList();
            }
            if (signed)
            {
                byte[] set = Encoding.UTF8.GetBytes(JsonSerializer.Serialize(done, OnlineProtocol.Json));
                foreach (ResultRow row in done.Rows)
                {
                    if (row.Code != Me?.FriendCode) _link.SendSigs(row.Seat, set);
                }
                Signed(done.MatchKey);
                Console.WriteLine($"result swap: match {done.MatchKey} signed by all {done.Rows.Count}");
            }
            else
            {
                Console.WriteLine($"result swap: not every guest signed in {WaitMs / 1000} s: "
                    + (done == null ? "nothing to send" : $"match {done.MatchKey} sent unsigned (no rank on the hub)"));
                if (done == null) return;
            }
            Finish(done!, signed);
        }

        // (guest) the host's result
        private void OnOffer(byte[] blob)
        {
            MatchResultReq? req;
            try
            {
                req = JsonSerializer.Deserialize<MatchResultReq>(blob, OnlineProtocol.Json);
            }
            catch (JsonException)
            {
                return;
            }
            if (req?.Rows == null || req.Sigs != null) return;
            lock (_lock)
            {
                if (_offer != null) return;
                _offer = req;
            }
            TrySign();
        }

        // (guest) the host's result and this device's RESULTS both here: signed if they agree
        private void TrySign()
        {
            MatchResultReq? offer;
            (MatchResults Results, string? GameId)? mine;
            lock (_lock)
            {
                if (_guestSigned) return;
                offer = _offer;
                mine = _mine;
                if (offer == null || mine == null) return;
                _guestSigned = true;
            }
            OnlineIdentity? me = Me;
            string? why = me == null ? "no hunter here" : Disagrees(offer, mine.Value.Results, mine.Value.GameId, me.FriendCode);
            if (why != null)
            {
                Console.WriteLine($"result swap: not signing match {offer.MatchKey}: {why}");
                lock (_lock) _guestDone = true;
                return;
            }
            ResultSig sig = ResultSigning.Sign(me!, ResultSigning.Statement(offer));
            _link.SendSign(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(sig, OnlineProtocol.Json)));
            Console.WriteLine($"result swap: signed match {offer.MatchKey}");
        }

        // why this device won't sign the host's result (null = it agrees with RESULTS here)
        public static string? Disagrees(MatchResultReq offer, MatchResults mine, string? gameId, string myCode)
        {
            if (offer.Lan != (gameId == null) || !offer.Lan && offer.GameId != gameId) return "another match";
            if (offer.Teams != mine.Teams) return "teams differ";
            ResultRow? own = offer.Rows.FirstOrDefault(r => r.Code == myCode);
            if (own == null || own.Seat != mine.LocalSeat) return "this hunter isn't at this seat";
            if (offer.Rows.Select(r => r.Seat).Distinct().Count() != offer.Rows.Count) return "a seat twice";
            foreach (ResultRow row in offer.Rows)
            {
                MatchResults.Player? p = mine.Rows.FirstOrDefault(x => x.Seat == row.Seat);
                if (p == null || p.Bot) return $"seat {row.Seat} isn't a player here";
                int place = mine.Teams ? mine.Rows.Where(x => x.Team == p.Team).Min(x => x.Place) : p.Place;
                if (Math.Clamp(place, 0, MatchResultReq.MaxRows - 1) != row.Place || (mine.Teams ? p.Team : -1) != row.Team)
                {
                    return $"seat {row.Seat}'s place differs ({row.Place} there, {place} here)";
                }
            }
            return null;
        }

        // (guest) the full set from the host: kept as this device's copy
        private void OnSigs(byte[] blob)
        {
            MatchResultReq? set;
            try
            {
                set = JsonSerializer.Deserialize<MatchResultReq>(blob, OnlineProtocol.Json);
            }
            catch (JsonException)
            {
                return;
            }
            lock (_lock)
            {
                if (_guestDone || _offer == null || set == null || set.MatchKey != _offer.MatchKey) return;
                _guestDone = true;
            }
            if (!ResultSigning.Complete(set)) return;
            set.Copy = true;
            Signed(set.MatchKey);
            Console.WriteLine($"result swap: match {set.MatchKey}'s signed set came, kept for the hub");
            Finish(set, true);
        }
    }
}
