using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using MphRecomp.Arenas;
using MphRecomp.Arenas.Editor;
using MphRecomp.Campaign;
using MphRecomp.Multiplayer;
using MphRecomp.Multiplayer.Net;
using MphRecomp.Replay;

namespace MphRead
{
    // -mmsurvey sharepack: 9.3 T3 (docs/MAP_EDITOR.md 9.3 "T3 as built"). A map with a texture pack, end to end without a
    // second device: the link carries the map and then its pack over a lossy fake channel and says HAVE only once both are
    // here (the lobby's progress line on the way); a host without the pack says so and an older host that never answers is
    // given up on (both: the joiner plays the library look); the real files: a pack before its map, a changed pack, the pack
    // kept beside the received copy, JOIN's arena list leaving out a map whose pack is missing, a newer version replacing
    // the older one's pack, the match start drawing the pack; a real LAN loopback pair whose START waits for map + pack;
    // a replay of the packed map carrying the map only and playing back exactly on a device without the pack (library
    // look), then textured once that device has it
    internal static class MapSharePackTest
    {
        public static void Run(string root)
        {
            int fails = 0;
            void Check(bool ok, string what)
            {
                Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what);
                if (!ok) fails++;
            }
            string dir = Path.GetFullPath(Path.Combine(root, "sharepack"));
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            string hostDir = Path.Combine(dir, "host"), guestDir = Path.Combine(dir, "guest"), viewer = Path.Combine(dir, "viewer");
            Directory.CreateDirectory(Path.Combine(hostDir, "public"));
            TextureLibrary? tex = TextureLibrary.Load();
            MapShare.RootOverride = hostDir;
            MapShare.Forget();

            // ---- the host's packed map ----
            (MapDocument doc, List<MeshImport.Piece> pieces) = MapPackTest.Map("Share Pack Test");
            MapTexturePack.Source ground = MapPackTest.Picture(3, 256, 256), crate = MapPackTest.Picture(4, 64, 64);
            MapTexturePack.Register(ground);
            MapTexturePack.Register(crate);
            pieces[0].Image = ground.Key; pieces[0].Uv = MapPackTest.PlanarUv(pieces[0].Pos, 3);
            pieces[1].Image = crate.Key; pieces[1].Uv = MapPackTest.PlanarUv(pieces[1].Pos, 4);
            MapPublish.Result r = MapPublish.Publish(doc, tex, Path.Combine(hostDir, "public"));
            byte[] map = File.ReadAllBytes(r.Path);
            byte[] pack = File.ReadAllBytes(r.PackPath ?? throw new InvalidOperationException("no pack written"));
            string token = MapShare.Token(map), hash = MapTexturePack.Hash(pack);
            Console.WriteLine($"published {token}: map {map.Length} bytes + pack {pack.Length} bytes ({hash[..12]})");
            MapShare.Register(force: true);
            Check(MapShare.Get(token)?.Pack == hash && MapShare.PackOf(token) == hash, "the list knows the map's pack");
            Check(!MapShare.PackMissing(token) && MapShare.HasAll(token), "the host has map + pack");
            Check(MapShare.PackBytes(token) is byte[] pb && pb.AsSpan().SequenceEqual(pack), "the pack's bytes the host sends");

            // ---- 1. the link over a lossy channel: the map, then its pack; HAVE only once both are here ----
            {
                var hostNet = new FakeNet(true, 0.2, 1);
                var joinNet = new FakeNet(false, 0.2, 2);
                hostNet.Peer = joinNet;
                joinNet.Peer = hostNet;
                var gotMap = new Dictionary<string, byte[]>();
                var gotPack = new Dictionary<string, byte[]>();
                string? added = null;
                bool addedEarly = false;
                var host = new MapShareLink(() => hostNet, _ => token, MapShare.Has, (_, _) => null, MapShare.Bytes,
                    (_, seat, t) => { lock (gotPack) addedEarly |= !gotPack.ContainsKey(t); added ??= $"{seat}:{t}"; }, MapShare.Title,
                    packBytes: MapShare.PackBytes);
                var join = new MapShareLink(() => joinNet, _ => token, t => { lock (gotMap) return gotMap.ContainsKey(t); },
                    (bytes, t) => { if (MapShare.Token(bytes) != t) return null; lock (gotMap) gotMap[t] = bytes; return t; }, _ => null, (_, _, _) => { },
                    packMissing: t => { lock (gotPack) return !gotPack.ContainsKey(t); },
                    storePack: (bytes, t) => { if (MapTexturePack.Hash(bytes) != hash) return null; lock (gotPack) gotPack[t] = bytes; return hash; });
                var lines = new List<string>();
                var sent = new List<string>();
                var clock = System.Diagnostics.Stopwatch.StartNew();
                while (clock.ElapsedMilliseconds < 60000 && added == null)
                {
                    host.Tick();
                    join.Tick();
                    if (join.Line() is string l && (lines.Count == 0 || lines[^1] != l)) lines.Add(l);
                    if (host.Sending(token) is string s && (sent.Count == 0 || sent[^1] != s)) sent.Add(s);
                    Thread.Sleep(MapShareLink.TickMs);
                }
                Check(gotMap.TryGetValue(token, out byte[]? m1) && m1.AsSpan().SequenceEqual(map)
                    && gotPack.TryGetValue(token, out byte[]? p1) && p1.AsSpan().SequenceEqual(pack),
                    $"the joiner got map + pack whole in {clock.Elapsed.TotalSeconds:0.0} s ({hostNet.Sent} packets from the host, {hostNet.Dropped} lost)");
                Check(added == "1:" + token && !addedEarly, "the host was told only once the pack was in (" + (added ?? "nothing") + ")");
                Check(lines.Any(l => l.StartsWith("getting the map ", StringComparison.Ordinal)) && lines.Any(l => l.StartsWith("getting the map's textures ", StringComparison.Ordinal))
                    && join.Line() == null, $"the joiner's progress line: {lines.Count} steps, {lines.FirstOrDefault()} ... {lines.LastOrDefault()}");
                Check(sent.Any(s => s.StartsWith("the map ", StringComparison.Ordinal)) && sent.Any(s => s.StartsWith("the map's textures", StringComparison.Ordinal)) && host.Sending(token) == null,
                    $"the host's wait text: {sent.FirstOrDefault()} ... {sent.LastOrDefault()}");
            }

            // ---- 2. a host that has the map but not its pack: NO PACK, the joiner goes ahead ----
            {
                var hostNet = new FakeNet(true, 0, 3);
                var joinNet = new FakeNet(false, 0, 4);
                hostNet.Peer = joinNet;
                joinNet.Peer = hostNet;
                string? added = null;
                var host = new MapShareLink(() => hostNet, _ => token, MapShare.Has, (_, _) => null, MapShare.Bytes, (_, seat, t) => added ??= t, packBytes: _ => null);
                var join = new MapShareLink(() => joinNet, _ => token, _ => true, (_, _) => null, _ => null, (_, _, _) => { },
                    packMissing: _ => true, storePack: (_, _) => null);
                var clock = System.Diagnostics.Stopwatch.StartNew();
                while (clock.ElapsedMilliseconds < 15000 && added == null)
                {
                    host.Tick();
                    join.Tick();
                    Thread.Sleep(MapShareLink.TickMs);
                }
                Check(added == token && clock.ElapsedMilliseconds < 3000, $"a host without the pack: the joiner goes ahead in {clock.Elapsed.TotalSeconds:0.0} s (library look)");
            }

            // ---- 3. an older host that never answers the pack's asks: given up on ----
            {
                var hostNet = new FakeNet(true, 0, 5);
                var joinNet = new FakeNet(false, 0, 6) { Drop = p => p[0] == 13 };   // (the pack's WANT never reaches it)
                hostNet.Peer = joinNet;
                joinNet.Peer = hostNet;
                string? added = null;
                var host = new MapShareLink(() => hostNet, _ => token, MapShare.Has, (_, _) => null, MapShare.Bytes, (_, seat, t) => added ??= t);
                var join = new MapShareLink(() => joinNet, _ => token, _ => true, (_, _) => null, _ => null, (_, _, _) => { },
                    packMissing: _ => true, storePack: (_, _) => null);
                var clock = System.Diagnostics.Stopwatch.StartNew();
                while (clock.ElapsedMilliseconds < 20000 && added == null)
                {
                    host.Tick();
                    join.Tick();
                    Thread.Sleep(MapShareLink.TickMs);
                }
                Check(added == token && clock.ElapsedMilliseconds >= MapShareLink.PackSilentMs - 100 && clock.ElapsedMilliseconds < MapShareLink.PackSilentMs + 3000,
                    $"an older host: given up on after {clock.Elapsed.TotalSeconds:0.0} s (library look)");
            }

            // ---- 4. the real files on the guest ----
            Directory.CreateDirectory(guestDir);
            MapShare.RootOverride = guestDir;
            MapShare.Forget();
            MapShare.Register(force: true);
            Check(!MapShare.Has(token) && !MapShare.HasAll(token), "the guest has neither");
            Check(MapShare.StorePack(pack, token) == null, "a pack before its map is refused");
            Check(MapShare.Store(map, token) == token, "the map received");
            Check(MapShare.PackOf(token) == hash && MapShare.PackMissing(token) && !MapShare.HasAll(token), "the received map names its pack, not here yet");
            MapShare.Register();
            Check(!JoinArenas().Contains(token), "JOIN's arena list leaves out a map whose pack is missing (so START waits)");
            byte[] changed = (byte[])pack.Clone();
            changed[changed.Length / 2] ^= 0x5A;
            Check(MapShare.StorePack(changed, token) == null && MapShare.PackMissing(token), "a changed pack is refused");
            Check(MapShare.StorePack(pack[..(pack.Length - 7)], token) == null, "a cut pack is refused");
            Check(MapShare.StorePack(pack, token) == hash && File.Exists(Path.Combine(MapShare.Received!, MapTexturePack.FileName(hash))), "the pack kept beside the received copy");
            Check(!MapShare.PackMissing(token) && MapShare.HasAll(token), "the guest has map + pack");
            Check(JoinArenas().Contains(token), "JOIN's arena list names it now");
            Check(Directory.GetFiles(MapShare.Received!, "*.part").Length == 0, "no part files left");
            try
            {
                MapShare.Prepare(token, bots: false);
                Check(MapPackTest.ModelHas(Path.Combine(guestDir, "play"), "mmpack0"), "the guest's match start draws the pack");
            }
            catch (Exception ex)
            {
                Check(false, "Prepare: " + ex.Message);
            }
            // a newer version of the map with another picture: it and its pack replace v1 and v1's pack
            doc.MapVersion = 2;
            MapTexturePack.Source ground2 = MapPackTest.Picture(5, 128, 128);
            MapTexturePack.Register(ground2);
            pieces[0].Image = ground2.Key;
            MapPublish.Result r2 = MapPublish.Publish(doc, tex, Path.Combine(dir, "spare"));
            byte[] map2 = File.ReadAllBytes(r2.Path), pack2 = File.ReadAllBytes(r2.PackPath!);
            string token2 = MapShare.Token(map2), hash2 = MapTexturePack.Hash(pack2);
            Check(MapShare.Store(map2, token2) == token2 && MapShare.StorePack(pack2, token2) == hash2, "v2 + its pack received");
            string[] packs = Directory.GetFiles(MapShare.Received!, "*" + MapTexturePack.Extension);
            Check(Directory.GetFiles(MapShare.Received!, "*" + MapDocument.PublicExtension).Length == 1 && packs.Length == 1 && Path.GetFileName(packs[0]) == MapTexturePack.FileName(hash2),
                "v2 replaced v1 and v1's pack: " + string.Join(", ", packs.Select(Path.GetFileName)));

            // ---- 5. a real LAN loopback pair: START waits for the map and its pack ----
            // (the joiner joins from an empty map maker folder: its JOIN names no custom map; then this process is the host's)
            string lanGuestDir = Path.Combine(dir, "languest");
            Directory.CreateDirectory(lanGuestDir);
            MapShare.RootOverride = lanGuestDir;
            MapShare.Forget();
            MapShare.Register(force: true);
            Thread.Sleep(1100);   // (ExtraArenas.Owned is looked up again after a second)
            {
                RoomMetadata hall = MatchArenas.Find("Combat Hall") ?? throw new InvalidOperationException("no Combat Hall");
                LanSession lanHost = LanSession.Host(MatchSettings.Quick(GameMode.Battle, hall.Name, Hunter.Samus, 0), Paths.MphKey, "PC host", 2, port: 0);
                LanSession lanGuest = LanSession.Browse(Paths.MphKey);
                Check(lanGuest.Join(new IPEndPoint(IPAddress.Loopback, lanHost.Port), Hunter.Noxus, "Guest", timeoutMs: 3000), "LAN joiner in: " + lanGuest.Status);
                MapShare.RootOverride = hostDir;
                MapShare.Forget();
                MapShare.Register(force: true);
                Check(lanHost.Lacking(token).Count == 1 && MapShareLink.WaitText(token, lanHost.Lacking(token)) is string w && w.StartsWith("waiting for guest", StringComparison.Ordinal),
                    "LAN: START waits: " + MapShareLink.WaitText(token, lanHost.Lacking(token))?.Split('\n')[0]);
                var gotMap = new Dictionary<string, byte[]>();
                var gotPack = new Dictionary<string, byte[]>();
                var hostLink = new MapShareLink(() => lanHost, _ => token, MapShare.Has, (_, _) => null, MapShare.Bytes, (_, seat, t) => lanHost.AddArena(seat, t),
                    packBytes: MapShare.PackBytes);
                var joinLink = new MapShareLink(() => lanGuest, _ => token, t => { lock (gotMap) return gotMap.ContainsKey(t); },
                    (bytes, t) => { if (MapShare.Token(bytes) != t) return null; lock (gotMap) gotMap[t] = bytes; return t; }, _ => null, (_, _, _) => { },
                    packMissing: t => { lock (gotPack) return !gotPack.ContainsKey(t); },
                    storePack: (bytes, t) => { if (MapTexturePack.Hash(bytes) != hash) return null; lock (gotPack) gotPack[t] = bytes; return hash; });
                bool startedEarly = false;
                var clock = System.Diagnostics.Stopwatch.StartNew();
                while (clock.ElapsedMilliseconds < 60000 && lanHost.Lacking(token).Count > 0)
                {
                    hostLink.Tick();
                    joinLink.Tick();
                    lock (gotPack) if (!gotPack.ContainsKey(token) && lanHost.Lacking(token).Count == 0) startedEarly = true;
                    Thread.Sleep(MapShareLink.TickMs);
                }
                Check(gotMap.ContainsKey(token) && gotPack.TryGetValue(token, out byte[]? lp) && lp.AsSpan().SequenceEqual(pack) && !startedEarly,
                    $"LAN: the joiner got map + pack in {clock.Elapsed.TotalSeconds:0.0} s, START held until the pack");
                Check(lanHost.Lacking(token).Count == 0 && MapShareLink.WaitText(token, lanHost.Lacking(token)) == null, "LAN: START goes ahead");
                lanGuest.Dispose();
                lanHost.Dispose();
            }

            // ---- 6. a replay of the packed map on a device without the pack ----
            MatchSettings settings = MatchSettings.Quick(GameMode.Battle, token, Hunter.Samus, 3, botLevel: 2);
            var rec = new ReplayRecorder(settings, "sharepack");
            CampaignHost match = CampaignHost.StartMatch(settings);
            rec.Started(match.Scene);
            while (!match.Ended && match.Frame < 900)
            {
                var input = new CampaignInput();
                match.Step(input);
                rec.Step(input, match.Scene);
            }
            rec.End(match.Ended);
            Check(MapPackTest.ModelHas(Path.Combine(hostDir, "play"), "mmpack0"), "the recorder's match drew the pack");
            Check(rec.File.Attachments.Count == 1 && rec.File.Attachments[0].Name == token && rec.File.Attachments[0].Bytes.AsSpan().SequenceEqual(map),
                $"the replay carries the map only ({rec.File.Attachments.Sum(a => a.Bytes.Length)} bytes; the pack's {pack.Length} stay on the device)");
            string replayPath = Path.Combine(dir, "packed.mphreplay");
            rec.File.Save(replayPath);
            Directory.CreateDirectory(viewer);
            MapShare.RootOverride = viewer;
            MapShare.Forget();
            MapShare.Register(force: true);
            Check(!MapShare.Known(token), "the viewer has neither map nor pack");
            string? why = PlayBack(replayPath, out int steps, out int total);
            Check(why == null, $"plays back exactly without the pack ({steps} of {total} steps)" + (why != null ? ": " + why : ""));
            Check(MapShare.Has(token) && MapShare.PackMissing(token), "the viewer kept the map from the replay, no pack");
            Check(!MapPackTest.ModelHas(Path.Combine(viewer, "play"), "mmpack"), "and drew the library look");
            // the viewer gets the pack later (a lobby with that host): the same replay draws it
            Check(MapShare.StorePack(pack, token) == hash, "the viewer gets the pack later");
            why = PlayBack(replayPath, out steps, out total);
            Check(why == null && MapPackTest.ModelHas(Path.Combine(viewer, "play"), "mmpack0"), $"the same replay plays back exactly with the pack drawn ({steps} of {total} steps)" + (why != null ? ": " + why : ""));

            MapShare.RootOverride = null;
            MapShare.Forget();
            Directory.Delete(dir, recursive: true);
            Console.WriteLine(fails == 0 ? "map share pack: all pass" : $"map share pack: {fails} FAIL");
            Environment.ExitCode = fails == 0 ? 0 : 1;
        }

        // the extra arenas this device's JOIN names (ExtraArenas.Write; its list is looked up again after a second)
        static HashSet<string> JoinArenas()
        {
            Thread.Sleep(1100);
            using var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms, System.Text.Encoding.UTF8, leaveOpen: true)) ExtraArenas.Write(w);
            ms.Position = 0;
            using var rd = new BinaryReader(ms);
            return ExtraArenas.Read(rd) ?? new HashSet<string>();
        }

        static string? PlayBack(string path, out int steps, out int total)
        {
            steps = 0;
            ReplayFile file = ReplayFile.Load(path);
            total = file.Steps.Count;
            string? why = ReplayPlayer.CheckBeforeStart(file);
            if (why != null) return why;
            var player = new ReplayPlayer(file);
            CampaignHost replay = player.Start();
            why = player.CheckAfterStart();
            while (why == null && !replay.Ended && player.TryNext(out CampaignInput input))
            {
                replay.Step(input);
                if (!player.Check(replay.Scene)) return player.Failure ?? $"failed at step {player.FailedAt}";
                steps++;
            }
            return why ?? (steps != total ? $"stopped after {steps} of {total} steps" : null);
        }

        // one side of a side channel, delivering straight to its peer, losing some packets (and any Drop picks)
        private sealed class FakeNet : IMatchNet
        {
            private readonly Random _rng;
            private readonly double _loss;
            public FakeNet? Peer;
            public Func<byte[], bool>? Drop;
            public int Sent, Dropped;

            public FakeNet(bool host, double loss, int seed)
            {
                IsHost = host;
                _loss = loss;
                _rng = new Random(seed);
            }

            public bool IsHost { get; }
            public string Kind => "test";
            public IReadOnlyList<int> RemoteSeats => new[] { 1 };
            public bool TryTakeInput(int seat, out NetInput input) { input = default; return false; }
            public int InputsFrom(int seat) => 0;
            public int InputsReceived => 0;
            public long SilentMs(int seat) => 0;
            public void SendSnapshot(Snapshot snap) { }
            public bool TryTakeSnapshot(out Snapshot snap) { snap = null!; return false; }
            public int SnapshotsReceived => 0;
            public void SendInput(in NetInput input) { }
            public bool PeerAlive => true;
            public event Action<int, byte[]>? SideReceived;

            public void SendSide(int seat, ReadOnlySpan<byte> payload)
            {
                Sent++;
                if (payload.Length > 1400) throw new InvalidOperationException($"a side packet of {payload.Length} bytes");
                byte[] copy = payload.ToArray();
                if (_rng.NextDouble() < _loss || Drop?.Invoke(copy) == true) { Dropped++; return; }
                Peer!.SideReceived?.Invoke(IsHost ? 0 : 1, copy);
            }
        }
    }
}
