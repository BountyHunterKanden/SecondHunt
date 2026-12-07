using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using MphRecomp.Arenas.Editor;
using MphRecomp.Multiplayer.Net;

namespace SecondHunt.MatchHost
{
    // 9.3 S1 (docs/MAP_EDITOR.md, "S1 as built"): a served game on a custom map (a published public copy, arena = its SHMAP_
    // token). The server keeps no maps: this match host fetches the map file from the lobby's owner over the relay
    // (MapShareLink's PEER messages), never its texture pack (a guest gets that from the owner). The file is kept in this
    // process's own folder (MapShare.RootOverride, deleted at exit) only after the checks a device makes (MapShare.Store:
    // its token's hash, its signature, the takedown list from the server's --blocked-maps file), plus the server's caps:
    // at most MaxMapBytes, and a check build of the match room (MapPublish.Compile, bots on) before START may use it:
    //   - over SoftBuildSeconds, or the room's build throws: the map is refused (the owner's START box says why; the lobby
    //     stays open for another arena),
    //   - over HardBuildSeconds, or the process grows past MaxBuildGrowth while it builds: this match host leaves
    //     ("!bye the custom map was too big for the server"), so a hostile file costs only its own game.
    // START waits while the map is on its way, checked, or lacked by a guest (ControlMode).
    internal static class ServedMaps
    {
        // the caps (measured 2026-11-28 on the PC, docs/MAP_EDITOR.md "S1 as built", -mmsurvey servedcaps): T1's worst-case
        // terrain loads + builds (bots on) in 2.3-2.6 s and adds 12-57 MB; the small test map 0.9-1.2 s, +37-40 MB. The
        // 1-CPU server is slower, so 20 s soft / 45 s hard leave ~3x room; 256 MB keeps a check build inside the 2 GB box
        // beside 5 matches (~284 MB each at peak, dedicated servers memory file)
        public const int MaxMapBytes = 8 * 1024 * 1024;           // = ReplayFile.MaxAttachmentBytes: a bigger map can't ride its replays
        public const double SoftBuildSeconds = 20, HardBuildSeconds = 45;
        public const long MaxBuildGrowth = 256L << 20;            // process memory added while the check build runs

        private static string? s_root;
        private static string? s_blockedFrom;
        private static long s_blockedStamp = -1;
        private static readonly object s_lock = new();
        private static readonly HashSet<string> s_ok = new();
        private static readonly Dictionary<string, string> s_refused = new();
        private static Thread? s_check;
        private static string? s_checking;
        private static long s_checkStart, s_checkBase;
        private static volatile bool s_checkDone;
        private static long s_linkAt;
        private static string? s_store;
        private static readonly HashSet<string> s_storeTried = new();

        public static MapShareLink? Link { get; private set; }

        // before the template (it may be in a custom map: its placeholder room comes once the file is here)
        public static void Init(string? blockedMaps, string? mapStore = null)
        {
            s_store = mapStore;
            s_root = Path.Combine(Path.GetTempPath(), $"shmh-{Environment.ProcessId}");
            try { if (Directory.Exists(s_root)) Directory.Delete(s_root, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            Directory.CreateDirectory(s_root);
            MapShare.RootOverride = s_root;
            MapShare.NoTextures = true;
            NetMatchSession.CustomMaps = true; // (the owner's SETTINGS may name a custom map)
            s_blockedFrom = blockedMaps;
            CopyBlocklist();
        }

        // at exit: this process's maps and rooms go
        public static void Cleanup()
        {
            if (s_root == null) return;
            try { Directory.Delete(s_root, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        // the server's takedown list (any line: a token or map id, "#" starts a note) as MapBlocklist reads it, when it changed
        private static void CopyBlocklist()
        {
            if (s_root == null) return;
            string target = Path.Combine(s_root, "blocked.txt");
            try
            {
                long stamp = s_blockedFrom != null && File.Exists(s_blockedFrom) ? new FileInfo(s_blockedFrom).LastWriteTimeUtc.Ticks : -1;
                if (stamp == s_blockedStamp) return;
                s_blockedStamp = stamp;
                IEnumerable<string> lines = stamp < 0 ? Array.Empty<string>()
                    : File.ReadLines(s_blockedFrom!).Take(MapBlocklist.MaxEntries + 64).Select(l => (l.Split('#', 2)[0]).Trim()).Where(l => l.Length > 0).ToList();
                File.WriteAllLines(target + ".tmp", lines);
                File.Move(target + ".tmp", target, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Program.Log("custom maps: the takedown list can't be read: " + ex.Message);
            }
        }

        // the link for this game's session (ControlMode: after the session is made)
        public static MapShareLink Start(NetMatchSession net)
        {
            Link = new MapShareLink(() => net, MapShareLink.LobbyArena, Ok, Store, t => Ok(t) ? MapShare.Bytes(t) : null, MapShareLink.AddArena,
                MapShare.Title)
            {
                FetchFrom = n => ((NetMatchSession)n).OwnerSlot,
                // (the owner itself without the pack: NO PACK, it plays the library look)
                PackAt = (n, seat) => ((NetMatchSession)n) is var s && s.OwnerSlot >= 0 && s.SideSlot(seat) != s.OwnerSlot ? s.OwnerSlot : -1,
                LackingNames = (n, arena) => ((NetMatchSession)n).Lacking(arena),
                OwnerSeat = n => ((NetMatchSession)n) is var s && s.OwnerSlot >= 0 ? s.SideSeatOfSlot(s.OwnerSlot) : -1,
                Refused = Refusal,
                Fetched = MapShare.Has,
                Checking = t => { lock (s_lock) return s_checking == t; },
                MaxMapBytes = MaxMapBytes,
                TooBig = (t, size) => Refuse(t, $"the map's file is {size >> 20} MB, over the server's {MaxMapBytes >> 20} MB"),
            };
            return Link;
        }

        // the map is here, checked and playable on this server
        public static bool Ok(string token)
        {
            lock (s_lock) return s_ok.Contains(token);
        }

        public static string? Refusal(string token)
        {
            lock (s_lock) return s_refused.TryGetValue(token, out string? why) ? why : null;
        }

        // why START can't go ahead in this arena yet (null = it can: not a custom map, or checked)
        public static string? NotReady(string arena)
        {
            if (!MapShare.IsToken(arena)) return null;
            if (Refusal(arena) is string why) return $"the server can't play it: {why}";
            if (Ok(arena)) return null;
            return MapShare.Has(arena) ? "the server is checking the map" : "the server is getting the map";
        }

        // (the network's thread) a whole map from the owner: the device's checks, then this server's
        private static string? Store(byte[] bytes, string token)
        {
            if (bytes.Length > MaxMapBytes)
            {
                Refuse(token, $"the map's file is over {MaxMapBytes >> 20} MB");
                return null;
            }
            CopyBlocklist();
            var clock = Stopwatch.StartNew();
            string? kept = MapShare.Store(bytes, token);
            if (kept == null)
            {
                Refuse(token, MapBlocklist.Blocked(token) ? "it was taken down after a report" : "its file didn't pass the checks");
                return null;
            }
            Program.Log($"custom maps: {token} received ({bytes.Length / 1024} KB, kept in {clock.Elapsed.TotalSeconds:0.00} s)");
            return kept;
        }

        private static void Refuse(string token, string why)
        {
            lock (s_lock) s_refused[token] = why;
            Program.Log($"custom maps: {token} refused: {why}");
        }

        // ControlMode's loop (every 20 ms, the game's thread): the list of maps here, the check build of the lobby's map, and
        // its watch
        public static void Tick(NetMatchSession net)
        {
            if (MapShare.Dirty) MapShare.Register();
            FromStore(MapShareLink.LobbyArena(net));
            long now = Environment.TickCount64;
            if (now - s_linkAt >= MapShareLink.TickMs)
            {
                s_linkAt = now;
                Link?.Tick();
            }
            Watch();
            string? arena = MapShareLink.LobbyArena(net);
            if (!MapShare.IsToken(arena) || Ok(arena!) || Refusal(arena!) != null || !MapShare.Has(arena!)) return;
            lock (s_lock)
            {
                if (s_check != null) return;
                s_checking = arena;
            }
            MapShare.Register(force: true);
            if (MapShare.Get(arena) is not MapShare.Entry e)
            {
                Refuse(arena!, "its file didn't pass the checks");
                lock (s_lock) s_checking = null;
                return;
            }
            string folder = Path.Combine(s_root!, "check");
            s_checkStart = Environment.TickCount64;
            s_checkBase = Environment.WorkingSet;
            s_checkDone = false;
            string path = e.Path, token = arena!;
            var thread = new Thread(() => Check(token, path, folder)) { IsBackground = true, Name = "map check" };
            lock (s_lock) s_check = thread;
            thread.Start();
        }

        // 9.3 L1: a map on our map list is read from the server's own store (--map-store, HubMaps.cs MapPath) once, before
        // the link would ask the owner for it; it gets the same checks as a map from the owner (Store). Lobby time only: the
        // arena can't change in a match
        private static void FromStore(string? arena)
        {
            if (s_store == null || !MapShare.IsToken(arena) || MapShare.Has(arena!) || Refusal(arena!) != null || !s_storeTried.Add(arena!)) return;
            string path = Path.Combine(s_store, arena + ".shmap");
            try
            {
                var file = new FileInfo(path);
                if (!file.Exists) return;
                if (file.Length > MaxMapBytes)
                {
                    Refuse(arena!, $"the map's file is over {MaxMapBytes >> 20} MB");
                    return;
                }
                var clock = Stopwatch.StartNew();
                byte[] bytes = File.ReadAllBytes(path);
                if (Store(bytes, arena!) != null) Program.Log($"custom maps: {arena} came from the map list ({clock.Elapsed.TotalMilliseconds:0} ms)");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Program.Log($"custom maps: {arena} can't be read from the map list: {ex.Message}");
            }
        }

        // the check build: the match room as the match start makes it (bots on: their routes too)
        private static void Check(string token, string path, string folder)
        {
            string? why = null;
            double seconds = 0;
            long peak = 0;
            try
            {
                var clock = Stopwatch.StartNew();
                Directory.CreateDirectory(folder);
                MapPublish.Loaded map = MapPublish.Load(path);
                MapPublish.Compile(map, folder, null, bots: true);
                seconds = clock.Elapsed.TotalSeconds;
                peak = Math.Max(0, Environment.WorkingSet - s_checkBase);
                if (seconds > SoftBuildSeconds) why = $"its room takes {seconds:0} s to build (at most {SoftBuildSeconds:0} s)";
            }
            catch (Exception ex) when (ex is not ThreadInterruptedException)
            {
                why = $"its room didn't build ({ex.GetType().Name})";
                Program.Log($"custom maps: {token}'s check build failed: {ex}");
            }
            try { Directory.Delete(folder, recursive: true); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            lock (s_lock)
            {
                if (why == null) s_ok.Add(token);
                s_checking = null;
                s_check = null;
            }
            s_checkDone = true;
            if (why != null) Refuse(token, why);
            else Program.Log($"custom maps: {token} checked: room built in {seconds:0.00} s, +{peak >> 20} MB (caps {SoftBuildSeconds:0} s, {MaxBuildGrowth >> 20} MB)");
        }

        // the watch over a running check build: past the hard caps this process leaves (its game closes, the others play on)
        private static void Watch()
        {
            Thread? t;
            lock (s_lock) t = s_check;
            if (t == null || s_checkDone) return;
            double seconds = (Environment.TickCount64 - s_checkStart) / 1000.0;
            long growth = Environment.WorkingSet - s_checkBase;
            if (seconds <= HardBuildSeconds && growth <= MaxBuildGrowth) return;
            string why = seconds > HardBuildSeconds ? $"its room was still building after {HardBuildSeconds:0} s" : $"its room's build passed {MaxBuildGrowth >> 20} MB";
            Program.Log($"custom maps: {s_checking}: {why}: leaving");
            Program.ServerLine?.Invoke("bye the custom map was too big for the server");
            Cleanup();
            Environment.Exit(5);
        }
    }
}
