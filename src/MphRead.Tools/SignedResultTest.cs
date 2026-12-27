using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using MphRead.Formats;
using MphRecomp.Frontend;
using MphRecomp.Multiplayer;
using MphRecomp.Multiplayer.Net;
using MphRecomp.Online;
using MphRecomp.Replay;

namespace MphRead
{
    // -signedresulttest [server=ws://127.0.0.1:8080/v1/ws]: signed match results (server 0.13.6, docs/PROFILE_SYNC.md §19,
    // 2026-12-15). Offline: the statement every seat signs is the same whatever the rows' order and changes
    // with any place; a LAN-only key is invisible to "went online" and becomes the online identity at first login; three
    // devices swap signatures over the replay link (a hunter who has never been online included) and every one ends with the
    // full set; a guest whose RESULTS differ doesn't sign and an older guest never answers: the host sends the result unsigned
    // after ResultSwap.WaitMs, its rows only hunters who have been online; a forged, missing or altered signature fails.
    // With server= (a local SecondHuntServer or the TEST hub only; throwaway "desktop" profiles, deleted after): the host's
    // signed set counts once, a guest's copy is "already", a set missing a signature is refused, and a result naming a hunter
    // who has never logged in waits and counts at that hunter's first login. No ROM needed.
    internal static class SignedResultTest
    {
        private static int s_fails;

        private static void Check(bool ok, string what)
        {
            Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {what}");
            if (!ok) s_fails++;
        }

        public static void Run(string[] args)
        {
            Statement();
            LanKey();
            Swap();
            Refusals();
            LanJoin();
            Held();
            string? server = args.FirstOrDefault(a => a.StartsWith("server=", StringComparison.Ordinal))?[7..];
            if (server != null) Hub(new Uri(server)).GetAwaiter().GetResult();
            Console.WriteLine(s_fails == 0 ? "signedresulttest: PASS" : $"signedresulttest: FAIL ({s_fails})");
            Environment.ExitCode = s_fails == 0 ? 0 : 1;
        }

        private static MatchResults.Player P(int seat, int place, int team = 0, bool bot = false) =>
            new(seat, Hunter.Samus, "P" + seat, bot, team, place, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0);

        private static MatchResults Results(int localSeat, params MatchResults.Player[] rows) =>
            new() { Mode = GameMode.Battle, LocalSeat = localSeat, Rows = rows, Seconds = 300, Arena = "MP3 PROVING GROUND" };

        private static void Statement()
        {
            var rows = new List<ResultRow>
            {
                new() { Code = "111122223333", Place = 0, Team = -1, Seat = 0 },
                new() { Code = "444455556666", Place = 1, Team = -1, Seat = 2 },
            };
            byte[] a = ResultSigning.Statement("k", "", true, false, rows);
            byte[] b = ResultSigning.Statement("k", "", true, false, rows.AsEnumerable().Reverse());
            rows[1].Place = 2;
            byte[] c = ResultSigning.Statement("k", "", true, false, rows);
            Check(a.AsSpan().SequenceEqual(b) && !a.AsSpan().SequenceEqual(c), "the signed statement doesn't depend on row order and changes with a place");
        }

        private static void LanKey()
        {
            string dir = Path.Combine(Path.GetTempPath(), "signedresulttest-" + Guid.NewGuid().ToString("N")[..8]);
            try
            {
                OnlineIdentity lan = OnlineIdentity.ForLan(dir);
                Check(OnlineIdentity.Load(dir) == null && OnlineIdentity.IsLanOnly(dir) && OnlineIdentity.ForLan(dir).FriendCode == lan.FriendCode,
                    "a LAN-only key: kept, but nothing that asks \"went online?\" sees it");
                OnlineIdentity online = OnlineIdentity.LoadOrCreate(dir);
                Check(online.FriendCode == lan.FriendCode && OnlineIdentity.Load(dir)?.FriendCode == lan.FriendCode && !OnlineIdentity.IsLanOnly(dir),
                    "the first online connect takes it as the online identity (the LAN results it signed are that hunter's)");
            }
            finally
            {
                if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            }
        }

        // three devices: host (seat 0, online), a guest who has been online (seat 1), a guest who never has (seat 2)
        private static void Swap()
        {
            OnlineIdentity host = OnlineIdentity.Create(), one = OnlineIdentity.Create(), lanOnly = OnlineIdentity.Create();
            var star = new Star(guests: new[] { 1, 2 });
            using var hostLink = new ReplayLink(star.Host);
            using var oneLink = new ReplayLink(star.Guest(1));
            using var twoLink = new ReplayLink(star.Guest(2));
            var done = new ConcurrentDictionary<string, (MatchResultReq Req, bool Signed)>();
            Setup(hostLink, host, "host", done);
            Setup(oneLink, one, "one", done);
            Setup(twoLink, lanOnly, "two", done);
            oneLink.SendIdentity(new ReplaySeatIdentity(1, one.FriendCode, "ONE", null), wantReplay: false);
            twoLink.SendIdentity(new ReplaySeatIdentity(2, null, "TWO", null), wantReplay: false, lanCode: lanOnly.FriendCode);
            Wait(() => hostLink.Identities.Count == 2, 5000);
            Check(hostLink.LanCodes.TryGetValue(2, out string? c2) && c2 == lanOnly.FriendCode && !hostLink.LanCodes.ContainsKey(1)
                && hostLink.Identities.First(i => i.Seat == 2).FriendCode == null,
                "a never-online guest's LAN code reaches the host apart from its identity (an older host's report never names it)");

            MatchResults.Player[] rows = { P(1, 0), P(0, 1), P(2, 2), P(3, 3, bot: true) };
            (MatchResultReq full, MatchResultReq? plain) = Reports(hostLink, Results(0, rows), host.FriendCode);
            Check(full.Rows.Count == 3 && plain?.Rows.Count == 2 && plain.Rows.All(r => r.Code != lanOnly.FriendCode),
                "the host's result: every human seat; the unsigned fallback only the hunters who have been online");
            var clock = System.Diagnostics.Stopwatch.StartNew();
            Check(hostLink.Swap.Begin(full, plain, 0), "the host asks the guests to sign");
            oneLink.Swap.Results(Results(1, rows), null);
            twoLink.Swap.Results(Results(2, rows), null);
            Wait(() => done.Count == 3, 10000);
            bool hostSigned = done.TryGetValue("host", out var h) && h.Signed && !h.Req.Copy && ResultSigning.Complete(h.Req);
            bool copies = done.TryGetValue("one", out var o) && o.Req.Copy && ResultSigning.Complete(o.Req)
                && done.TryGetValue("two", out var t) && t.Req.Copy && ResultSigning.Complete(t.Req) && t.Req.MatchKey == full.MatchKey;
            Check(hostSigned && copies && clock.ElapsedMilliseconds < ResultSwap.WaitMs,
                $"signed by all three in {clock.ElapsedMilliseconds} ms: the host's set and each guest's copy check (whoever logs in first sends it)");
            Check(!hostLink.Swap.IsBusy && !oneLink.Swap.IsBusy && !twoLink.Swap.IsBusy, "nobody holds the link after");

            // a guest whose RESULTS differ (another place) doesn't sign; the host sends it unsigned once out of time
            var star2 = new Star(guests: new[] { 1 });
            using var h2 = new ReplayLink(star2.Host);
            using var g2 = new ReplayLink(star2.Guest(1));
            var done2 = new ConcurrentDictionary<string, (MatchResultReq Req, bool Signed)>();
            Setup(h2, host, "host", done2);
            Setup(g2, one, "one", done2);
            g2.SendIdentity(new ReplaySeatIdentity(1, one.FriendCode, "ONE", null), wantReplay: false);
            Wait(() => h2.Identities.Count == 1, 5000);
            MatchResults.Player[] two = { P(0, 0), P(1, 1) };
            (MatchResultReq f2, MatchResultReq? p2) = Reports(h2, Results(0, two), host.FriendCode);
            clock.Restart();
            h2.Swap.Begin(f2, p2, 0);
            g2.Swap.Results(Results(1, P(1, 0), P(0, 1)), null);
            Wait(() => done2.ContainsKey("host"), ResultSwap.WaitMs + 3000);
            Check(done2.TryGetValue("host", out var u) && !u.Signed && u.Req.Sigs == null && !done2.ContainsKey("one")
                && clock.ElapsedMilliseconds >= ResultSwap.WaitMs - 200,
                $"a guest that saw another result doesn't sign: sent unsigned after {clock.ElapsedMilliseconds} ms (no rank on the hub)");

            // an older guest: nothing on its end takes the result (no swap), the host waits it out the same way
            var star3 = new Star(guests: new[] { 1 });
            using var h3 = new ReplayLink(star3.Host);
            var done3 = new ConcurrentDictionary<string, (MatchResultReq Req, bool Signed)>();
            Setup(h3, host, "host", done3);
            var codes = new Dictionary<int, string> { [0] = host.FriendCode, [1] = one.FriendCode };
            MatchResultReq f3 = RecompMenus.ResultReport(Results(0, two), codes, null, Guid.NewGuid().ToString("N"))!;
            MatchResultReq p3 = RecompMenus.ResultReport(Results(0, two), codes, null, f3.MatchKey)!;
            h3.Swap.Begin(f3, p3, 0);
            Wait(() => done3.ContainsKey("host"), ResultSwap.WaitMs + 3000);
            Check(done3.TryGetValue("host", out var v) && !v.Signed && v.Req.Rows.Count == 2, "an older guest never answers: the host's report goes unsigned, as before");
        }

        private static void Refusals()
        {
            OnlineIdentity a = OnlineIdentity.Create(), b = OnlineIdentity.Create(), x = OnlineIdentity.Create();
            MatchResultReq r = SignedPair(a, b);
            Check(ResultSigning.Complete(r), "a set with both signatures checks");
            MatchResultReq missing = SignedPair(a, b);
            missing.Sigs!.RemoveAt(1);
            Check(!ResultSigning.Complete(missing), "a missing signature fails");
            MatchResultReq altered = SignedPair(a, b);
            altered.Rows[0].Place = 1;
            altered.Rows[1].Place = 0;
            Check(!ResultSigning.Complete(altered), "places swapped after signing fail");
            MatchResultReq forged = SignedPair(a, b);
            ResultSig fake = ResultSigning.Sign(x, ResultSigning.Statement(forged));
            forged.Sigs![1] = new ResultSig { Code = b.FriendCode, Key = fake.Key, Sig = fake.Sig };
            Check(!ResultSigning.Complete(forged), "another hunter's key signing for a code fails (a key makes its code)");
            Check(!ResultSigning.Complete(r, code => code == b.FriendCode ? x.PublicKey : null), "a key other than the one the hub has for that code fails");
            string? why = ResultSwap.Disagrees(r, Results(1, P(0, 0), P(1, 1)), null, b.FriendCode);
            Check(why == null, "a guest whose RESULTS match agrees");
            Check(ResultSwap.Disagrees(r, Results(0, P(0, 0), P(1, 1)), null, b.FriendCode) != null, "a guest named at another seat refuses");
            Check(ResultSwap.Disagrees(r, Results(1, P(0, 0), P(1, 1)), "game1", b.FriendCode) != null, "an online match's guest refuses a LAN result");
        }

        // the LAN join's proof (LanSession MsgProve): a joiner signs the host's challenge with its hunter's key; the host
        // refuses a second seat for a hunter already in the match (another joiner's, or its own); a joiner with no hunter key
        // (an older build) joins as before
        private static void LanJoin()
        {
            OnlineIdentity hostId = OnlineIdentity.Create(), a = OnlineIdentity.Create(), b = OnlineIdentity.Create();
            MatchSettings template = MatchSettings.Quick(GameMode.Battle, "Combat Hall", Hunter.Samus, 0);
            int port;
            using (var probe = new System.Net.Sockets.UdpClient(new System.Net.IPEndPoint(System.Net.IPAddress.Any, 0))) port = ((System.Net.IPEndPoint)probe.Client.LocalEndPoint!).Port;
            LanSession host = LanSession.Host(template, "test", "PC host", 8, port);
            host.Hunter = () => hostId;
            var to = new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, host.Port);
            var guests = new List<LanSession>();
            bool Join(OnlineIdentity? id, string name)
            {
                LanSession g = LanSession.Browse("test");
                g.Hunter = () => id;
                guests.Add(g);
                bool ok = g.Join(to, Hunter.Noxus, name, timeoutMs: 3000);
                Console.WriteLine($"      {name}: {g.Status}");
                return ok;
            }
            try
            {
                Check(Join(a, "HUNTERA") && host.Joiners.Count(j => !j.Left) == 1, "a joiner proves its hunter and gets a seat");
                Check(!Join(a, "HUNTERA2") && host.Joiners.Count(j => !j.Left) == 1, "the same hunter from a second device is refused");
                Check(!Join(hostId, "HOSTTWIN"), "the host's own hunter from another device is refused");
                // (12-15 on the owner's devices: a resent proven JOIN crossed the refusal and the joiner read "couldn't
                // prove" instead; the host keeps the challenge until it seats a joiner, the joiner keeps the first answer)
                LanSession.ProofResends = 3;
                try
                {
                    for (int k = 0; k < 3; k++)
                    {
                        Check(!Join(a, "RESEND" + k) && guests[^1].Status.Contains("already in this match"),
                            $"a resent proof still reads \"already in this match\" ({k + 1})");
                    }
                }
                finally { LanSession.ProofResends = 0; }
                Check(Join(b, "HUNTERB"), "another hunter gets a seat");
                Check(Join(null, "OLDAPP") && host.Joiners.Count(j => !j.Left) == 3, "a joiner with no hunter key (an older build) joins as before");
            }
            finally
            {
                foreach (LanSession g in guests) g.Dispose();
                host.Dispose();
            }
        }

        private static MatchResultReq SignedPair(OnlineIdentity a, OnlineIdentity b)
        {
            var r = new MatchResultReq
            {
                MatchKey = Guid.NewGuid().ToString("N"), Lan = true, GameId = "", Seconds = 300, Mode = "battle", Arena = "test",
                Rows = new()
                {
                    new ResultRow { Code = a.FriendCode, Place = 0, Team = -1, Seat = 0 },
                    new ResultRow { Code = b.FriendCode, Place = 1, Team = -1, Seat = 1 },
                },
            };
            byte[] s = ResultSigning.Statement(r);
            r.Sigs = new() { ResultSigning.Sign(a, s), ResultSigning.Sign(b, s) };
            return r;
        }

        // the host's unsigned report goes on disk at RESULTS, held from the hub while the swap runs: the app closed mid-swap,
        // the next run sends it; the swap's end puts the signed set in its place
        private static void Held()
        {
            string dir = Path.Combine(Path.GetTempPath(), "sh-held-" + Guid.NewGuid().ToString("N"));
            try
            {
                OnlineIdentity a = OnlineIdentity.Create(), b = OnlineIdentity.Create();
                var codes = new Dictionary<int, string> { [0] = a.FriendCode, [1] = b.FriendCode };
                string key = Guid.NewGuid().ToString("N");
                MatchResultReq plain = RecompMenus.ResultReport(Results(0, P(0, 0), P(1, 1)), codes, null, key)!;
                MatchResultReq full = RecompMenus.ResultReport(Results(0, P(0, 0), P(1, 1)), codes, null, key)!;
                full.Sigs = new List<ResultSig>();
                RecompMenus.QueueHeld(dir, plain, 60000);
                Check(File.Exists(Path.Combine(dir, "online_pending_results.json")) && RecompMenus.Queued(dir).Any(x => x.MatchKey == key)
                    && RecompMenus.Sendable(dir).All(x => x.MatchKey != key), "the host's plain report is on disk at once, held from the hub during the swap");
                RecompMenus.ForgetHolds(); // (the app closed mid-swap: the next run)
                Check(RecompMenus.Sendable(dir).Any(x => x.MatchKey == key && x.Sigs == null), "the app closed mid-swap: the next run sends the plain report");
                RecompMenus.QueueHeld(dir, plain, 60000);
                RecompMenus.SwapEnded(dir, full);
                List<MatchResultReq> q = RecompMenus.Queued(dir).Where(x => x.MatchKey == key).ToList();
                Check(q.Count == 1 && q[0].Sigs != null && RecompMenus.Sendable(dir).Any(x => x.MatchKey == key),
                    "the swap's end puts the signed set in the plain report's place and lets it go");
                string late = Guid.NewGuid().ToString("N");
                MatchResultReq slow = RecompMenus.ResultReport(Results(0, P(0, 0), P(1, 1)), codes, null, late)!;
                RecompMenus.QueueHeld(dir, slow, 0);
                Check(RecompMenus.Sendable(dir).Any(x => x.MatchKey == late), "a hold lapses by itself (a swap that never ended)");
            }
            finally
            {
                RecompMenus.ForgetHolds();
                try { Directory.Delete(dir, true); } catch (IOException) { }
            }
        }

        // the host's two reports as the menus build them (OnlineMenus.Records.cs ReportMatchResult)
        private static (MatchResultReq Full, MatchResultReq? Plain) Reports(ReplayLink link, MatchResults r, string me)
        {
            var codes = new Dictionary<int, string>();
            foreach (ReplaySeatIdentity id in link.Identities)
            {
                if (id.FriendCode is string c) codes[id.Seat] = c;
            }
            var signing = new Dictionary<int, string>(codes);
            foreach (KeyValuePair<int, string> lan in link.LanCodes) signing.TryAdd(lan.Key, lan.Value);
            signing[r.LocalSeat] = codes[r.LocalSeat] = me;
            string key = Guid.NewGuid().ToString("N");
            return (RecompMenus.ResultReport(r, signing, null, key)!, RecompMenus.ResultReport(r, codes, null, key));
        }

        private static void Setup(ReplayLink link, OnlineIdentity id, string name, ConcurrentDictionary<string, (MatchResultReq, bool)> done)
        {
            link.Swap.OwnIdentity = () => id;
            link.Swap.OwnDone = (req, signed) => done[name] = (req, signed);
        }

        private static void Wait(Func<bool> until, int ms)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (!until() && clock.ElapsedMilliseconds < ms) Thread.Sleep(10);
        }

        private static async Task Hub(Uri server)
        {
            OnlineIdentity a = OnlineIdentity.Create(), b = OnlineIdentity.Create(), never = OnlineIdentity.Create();
            OnlineClient ca = await OnlineClient.ConnectAsync(server, a, "SIGNA", "desktop", default, "");
            OnlineClient cb = await OnlineClient.ConnectAsync(server, b, "SIGNB", "desktop", default, "");
            OnlineClient? cn = null;
            try
            {
                Console.WriteLine($"hub {ca.ServerVersion}");
                MatchResultReq r = SignedPair(a, b);
                ResultVerdictMsg first = await ca.RequestAsync<ResultVerdictMsg>(r);
                Check(first.Verdict == ResultVerdictMsg.Counted, $"the host's signed set counts ({first.Verdict} {first.Why})");
                r.Copy = true;
                ResultVerdictMsg copy = await cb.RequestAsync<ResultVerdictMsg>(r);
                Check(copy.Verdict == ResultVerdictMsg.Already, $"the guest's copy: already counted ({copy.Verdict})");
                MatchResultReq missing = SignedPair(a, b);
                missing.Sigs!.RemoveAt(1);
                ResultVerdictMsg refused = await ca.RequestAsync<ResultVerdictMsg>(missing);
                Check(refused.Verdict == ResultVerdictMsg.Refused, $"a set missing a signature is refused ({refused.Verdict}: {refused.Why})");
                MatchResultReq waiting = SignedPair(a, never);
                ResultVerdictMsg w = await ca.RequestAsync<ResultVerdictMsg>(waiting);
                Check(w.Verdict == ResultVerdictMsg.Waiting, $"a hunter who has never logged in: it waits ({w.Verdict})");
                long before = (await ca.RequestAsync<StatsMsg>(new StatsReq { Code = a.FriendCode })).Totals.GetValueOrDefault(HubCategory.RankPoints);
                cn = await OnlineClient.ConnectAsync(server, never, "SIGNNEW", "desktop", default, "");
                await Task.Delay(500);
                long after = (await ca.RequestAsync<StatsMsg>(new StatsReq { Code = a.FriendCode })).Totals.GetValueOrDefault(HubCategory.RankPoints);
                ResultVerdictMsg again = await ca.RequestAsync<ResultVerdictMsg>(waiting);
                Check(after > before && again.Verdict == ResultVerdictMsg.Already,
                    $"that hunter's first login counts it (the winner's stars {before} -> {after}; sent again: {again.Verdict})");
            }
            finally
            {
                foreach (OnlineClient? c in new[] { ca, cb, cn })
                {
                    if (c == null) continue;
                    try
                    {
                        await c.RequestAsync<OkMsg>(new DeleteProfileReq());
                    }
                    catch (OnlineException)
                    {
                    }
                    await c.DisposeAsync();
                }
            }
        }

        // a host and its guests in one process, every side packet delivered after a moment (a guest that has no link on
        // its end, an older build, simply never answers)
        private sealed class Star
        {
            private readonly Dictionary<int, End> _ends = new();
            public End Host { get; }

            public Star(int[] guests)
            {
                Host = new End(this, 0, host: true, guests);
                _ends[0] = Host;
                foreach (int g in guests) _ends[g] = new End(this, g, host: false, Array.Empty<int>());
            }

            public End Guest(int seat) => _ends[seat];

            private void Deliver(int from, int to, byte[] data)
            {
                if (_ends.TryGetValue(to, out End? end)) Task.Delay(2).ContinueWith(_ => end.Raise(from, data), TaskScheduler.Default);
            }

            public sealed class End : IMatchNet
            {
                private readonly Star _star;
                private readonly int _seat;
                private readonly int[] _remote;

                public End(Star star, int seat, bool host, int[] remote) => (_star, _seat, IsHost, _remote) = (star, seat, host, remote);

                public void Raise(int from, byte[] data) => SideReceived?.Invoke(from, data);
                public void SendSide(int seat, ReadOnlySpan<byte> payload) => _star.Deliver(_seat, IsHost ? seat : 0, payload.ToArray());
                public event Action<int, byte[]>? SideReceived;
                public bool IsHost { get; }
                public string Kind => "test";
                public IReadOnlyList<int> RemoteSeats => _remote;
                public bool TryTakeInput(int seat, out NetInput input) { input = default; return false; }
                public int InputsFrom(int seat) => 0;
                public int InputsReceived => 0;
                public long SilentMs(int seat) => 0;
                public void SendSnapshot(Snapshot snap) { }
                public bool TryTakeSnapshot(out Snapshot snap) { snap = null!; return false; }
                public int SnapshotsReceived => 0;
                public void SendInput(in NetInput input) { }
                public bool PeerAlive => true;
            }
        }
    }
}
