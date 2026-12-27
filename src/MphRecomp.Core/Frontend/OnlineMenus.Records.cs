using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using MphRecomp.Multiplayer.Net;
using MphRecomp.Online;
using MphRecomp.Replay;

// Head to head on the server (T3, owner note N30 2026-10-10: "for fesuasda and Ana there are discrepancies for head to head
// on either device"). Before, each device counted its own record as it reached RESULTS, by names matched to seats, and only
// online; a quit, a missed name or a LAN match left the two devices apart. Now the HOST of a network match (online or LAN)
// reports the finished match once: every human seat with an online identity (its friend code from the replay link's seat
// identities, ReplayLink.Latest), its place (a team mode: its team's best place) and team. The server (0.7.0) counts each pair
// of opponents once and every license reads the same record back (PlayerCard.Record). A report goes into
// online_pending_results.json first and leaves it once the server took it: online at once through the match's connection,
// a LAN match's (or one that couldn't reach the server) as the next online connection comes in. Local counting
// (CountHeadToHead) stays only for older servers; the server's numbers replace the device's as a license opens.
namespace MphRecomp.Frontend
{
    public sealed partial class RecompMenus
    {
        private const string PendingResultsFile = "online_pending_results.json";
        private const int MaxPendingResults = 50;
        private static MatchResults? s_resultReported;
        private static readonly object s_pendingLock = new();

        // RESULTS (any network match this device hosted): the report, queued, then sent when there's a connection. 0.13.6:
        // every human seat signs it first (ResultSwap, over the match's replay link) and the signed set moves the hub's rank;
        // a guest checks the host's result against its own RESULTS and signs. A served match's hub counts it itself
        private void ReportMatchResult()
        {
            MatchResults? r = MatchResults.Last;
            ReplayLink? link = ReplayLink.Latest;
            HookResultSwap();
            if (r == null || link == null || ReferenceEquals(r, s_resultReported)) return;
            s_resultReported = r;
            string? dir = ProfileDir;
            OnlineMatch? online = MultiplayerMenu.OnlineResults ? Kept : null;
            if (online?.Served == true) return; // (no device hosts a served match: its match host reports it)
            if (!link.IsHost)
            {
                link.Swap.Results(r, online?.Game.Id); // (the host's result, when it comes, is checked against this)
                return;
            }
            string? me = OnlineIdentity.Load(dir)?.FriendCode; // (null: never went online)
            var codes = new Dictionary<int, string>();
            foreach (ReplaySeatIdentity id in link.Identities)
            {
                if (id.FriendCode is string c && FriendCodes.Parse(c) is string code) codes[id.Seat] = code;
            }
            // the signed result also names hunters who have never been online (their LAN-only keys: OnlineIdentity.ForLan)
            var signing = new Dictionary<int, string>(codes);
            foreach (KeyValuePair<int, string> lan in link.LanCodes) signing.TryAdd(lan.Key, lan.Value);
            if ((me ?? ResultSwap.Identity?.Invoke()?.FriendCode) is not string signer) return;
            signing[r.LocalSeat] = signer;
            if (me != null) codes[r.LocalSeat] = me;
            else codes.Remove(r.LocalSeat);
            string key = Guid.NewGuid().ToString("N");
            MatchResultReq? plain = me == null ? null : ResultReport(r, codes, online, key); // (as before 0.13.6)
            MatchResultReq? full = ResultReport(r, signing, online, key);
            // the unsigned report goes on disk at once, held back from the hub while the signatures come (in memory only):
            // the app closed in that second, it goes up at the next login as before 0.13.6; the swap's end puts the signed
            // set (or the same report) in its place (owner 2026-12-15 "if thats feasible and wont break anything sure")
            if (full != null && plain != null) QueueHeld(dir, plain, ResultSwap.WaitMs + 5000);
            if (full != null && link.Swap.Begin(full, plain, r.LocalSeat))
            {
                Console.WriteLine($"online: head to head report for {full.Rows.Count} hunters waits for their signatures");
                return;
            }
            if (plain != null) ReleaseHeld(plain.MatchKey);
            if (plain == null) return; // (only bots or players who never went online against this one)
            Console.WriteLine($"online: head to head report for {plain.Rows.Count} hunters ({(plain.Lan ? "LAN" : "online " + plain.GameId)})");
            QueueResult(dir, plain);
            OnlineClient? client = online?.Client ?? Conn;
            if (client != null) _ = FlushResults(client, dir);
        }

        // the team as every version reports it: in Capture its side (an app from before 2026-12-23 knows no colours there)
        public static int ReportTeam(MatchResults r, int team) => r.Mode == MphRead.GameMode.Capture ? MphRead.CaptureTeams.SideOf(team) : team;

        // the report's rows: every human seat with a code, its place (a team mode: its team's best place), team and seat
        internal static MatchResultReq? ResultReport(MatchResults r, Dictionary<int, string> codes, OnlineMatch? online, string key)
        {
            var rows = new List<ResultRow>();
            foreach (MatchResults.Player p in r.Rows)
            {
                if (p.Bot || !codes.TryGetValue(p.Seat, out string? code) || rows.Any(x => x.Code == code)) continue;
                // a team mode is the team's result: its best place (the server compares across teams only)
                int place = r.Teams ? r.Rows.Where(x => x.Team == p.Team).Min(x => x.Place) : p.Place;
                rows.Add(new ResultRow { Code = code, Place = Math.Clamp(place, 0, MatchResultReq.MaxRows - 1), Team = r.Teams ? ReportTeam(r, p.Team) : -1,
                    Stats = MatchResults.HubStats(p), Seat = p.Seat });
            }
            if (rows.Count < 2) return null;
            return new MatchResultReq
            {
                GameId = online?.Game.Id ?? "",
                Lan = online == null,
                MatchKey = key,
                Teams = r.Teams,
                Rows = rows.Take(MatchResultReq.MaxRows).ToList(),
                Mode = r.ModeKey,
                Arena = r.ArenaKey,
                Seconds = r.Seconds,
            };
        }

        // match keys whose unsigned report waits on disk for its swap to end (memory only: a new run sends it), with when the
        // hold lapses (a swap ends within ResultSwap.WaitMs; the margin covers a slow tick)
        private static readonly Dictionary<string, long> s_heldReports = new();

        internal static void QueueHeld(string? dir, MatchResultReq report, int ms)
        {
            lock (s_pendingLock) s_heldReports[report.MatchKey] = Environment.TickCount64 + ms;
            QueueResult(dir, report);
        }

        internal static void ReleaseHeld(string matchKey)
        {
            lock (s_pendingLock) s_heldReports.Remove(matchKey);
        }

        // (tests: a new run of the app, the holds gone)
        internal static void ForgetHolds()
        {
            lock (s_pendingLock) s_heldReports.Clear();
        }

        // what a flush would send now: every queued report but a host's own one still held for its swap
        internal static List<MatchResultReq> Sendable(string? dir)
        {
            lock (s_pendingLock)
            {
                long now = Environment.TickCount64;
                return LoadPending(dir).Where(x => x.Copy || !s_heldReports.TryGetValue(x.MatchKey, out long until) || now >= until).ToList();
            }
        }

        // the swap's end: the signed set, or the host's unsigned report when not everyone signed, in the held one's place
        internal static void SwapEnded(string? dir, MatchResultReq report)
        {
            QueueResult(dir, report);
            if (!report.Copy) ReleaseHeld(report.MatchKey);
        }

        internal static List<MatchResultReq> Queued(string? dir)
        {
            lock (s_pendingLock) return LoadPending(dir);
        }

        private static void QueueResult(string? dir, MatchResultReq report)
        {
            lock (s_pendingLock)
            {
                List<MatchResultReq> pending = LoadPending(dir);
                pending.RemoveAll(x => x.MatchKey == report.MatchKey && x.Copy == report.Copy);
                pending.Add(report);
                SavePending(dir, pending.TakeLast(MaxPendingResults).ToList());
            }
        }

        // the swap's end (any thread): the result queued for the hub (signed, or the host's unsigned one when not everyone
        // signed), and this device's license change for the match marked with its key so the hub can give it a verdict
        private static RecompMenus? s_swapMenus;

        private void HookResultSwap()
        {
            if (s_swapMenus == null)
            {
                ResultSwap.Done += OnResultSwapped;
            }
            s_swapMenus = this;
            string? dir = ProfileDir;
            OnlineIdentity? memo = null; // (no profile folder, the PC tools: one key for the run)
            ResultSwap.Identity = () => OnlineIdentity.Load(dir) ?? (dir == null ? memo ??= OnlineIdentity.Create() : OnlineIdentity.ForLan(dir));
        }

        private static void OnResultSwapped(MatchResultReq report, bool signed)
        {
            RecompMenus? menus = s_swapMenus;
            if (menus == null) return;
            string? dir = menus.ProfileDir;
            SwapEnded(dir, report);
            menus.Post(() =>
            {
                if (signed && menus.Multiplayer?.MarkMatchChange(null, report.MatchKey) == true) ResultSwap.TakeSignedKey();
                OnlineClient? client = (MultiplayerMenu.OnlineResults ? Kept : null)?.Client ?? menus.Conn;
                if (client != null) _ = FlushResults(client, dir);
            });
        }

        // the queued reports to a server that takes them (each one leaves the queue once the server answered it, counted or
        // not: a refused one would be refused again)
        private static async Task FlushResults(OnlineClient client, string? dir)
        {
            if (!client.Connected || !client.ServerAtLeast(MatchResultReq.SinceServer)) return;
            List<MatchResultReq> pending = Sendable(dir); // (a report held for its swap waits for the swap's end)
            bool signs = client.ServerAtLeast(ResultSigning.SinceServer);
            foreach (MatchResultReq report in pending)
            {
                try
                {
                    if (report.Copy && !signs)
                    {
                        // (a guest's copy of a signed result: only a hub that checks signatures takes one; the host's own
                        // report counts the match on an older hub)
                    }
                    else if (report.Sigs != null && signs)
                    {
                        ResultVerdictMsg v = await client.RequestAsync<ResultVerdictMsg>(report);
                        Console.WriteLine($"online: signed result {report.MatchKey}: {v.Verdict}{(v.Why.Length > 0 ? " (" + v.Why + ")" : "")}");
                    }
                    else
                    {
                        OkMsg ok = await client.RequestAsync<OkMsg>(report);
                        Console.WriteLine($"online: head to head report {(ok.Done ? "counted" : "already counted")}");
                    }
                }
                catch (OnlineException ex) when (ex.Code is "slow_down" or "disconnected" or "timeout")
                {
                    return; // (0.10.3: the server's request limit, or no answer: kept for the next login; a repeat counts once)
                }
                catch (OnlineException ex)
                {
                    Console.Error.WriteLine($"online: head to head report refused: {ex.Code} {ex.Message}");
                }
                catch (Exception ex) when (ex is System.Net.WebSockets.WebSocketException or OperationCanceledException
                    or ObjectDisposedException or InvalidOperationException)
                {
                    return; // (the connection went: the rest wait for the next one)
                }
                lock (s_pendingLock)
                {
                    List<MatchResultReq> now = LoadPending(dir);
                    now.RemoveAll(x => x.MatchKey == report.MatchKey && x.Copy == report.Copy);
                    SavePending(dir, now);
                }
            }
        }

        private static List<MatchResultReq> LoadPending(string? dir)
        {
            string? path = dir == null ? null : Path.Combine(dir, PendingResultsFile);
            try
            {
                if (path != null && File.Exists(path))
                {
                    return JsonSerializer.Deserialize<List<MatchResultReq>>(File.ReadAllText(path), OnlineProtocol.Json) ?? new();
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
            {
                Console.Error.WriteLine($"online: {path}: {ex.Message}");
            }
            return path == null ? s_pendingMemory.ToList() : new List<MatchResultReq>();
        }

        // no profile folder (the PC tools): memory only
        private static List<MatchResultReq> s_pendingMemory = new();

        private static void SavePending(string? dir, List<MatchResultReq> pending)
        {
            if (dir == null)
            {
                s_pendingMemory = pending.ToList();
                return;
            }
            try
            {
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, PendingResultsFile), JsonSerializer.Serialize(pending, OnlineProtocol.Json));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"online: head to head reports not saved: {ex.Message}");
            }
        }

        // the server's record (0.7.0) as the license shows it; also kept on the device for when there's no connection
        private void KeepServerRecord(OnlineClient client, PlayerCard card)
        {
            if (!client.ServerAtLeast(MatchResultReq.SinceServer) || card.Code == MeCard?.Code) return;
            if (card.Record is HeadToHeadInfo h) HeadToHeads.Set(card.Code, new HeadToHead(h.Rounds, h.Victories, h.Last));
            else HeadToHeads.Remove(card.Code); // (the server's word: no finished match together yet)
        }

        // tools (-onlinerecordtest): queue and flush as the menus do
        internal void OnlineReportMatchResult() => ReportMatchResult();

        internal static int PendingResultCount(string? dir)
        {
            lock (s_pendingLock) return LoadPending(dir).Count;
        }
    }
}
