using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using MphRecomp.Arenas;
using MphRecomp.Arenas.Editor;
using MphRecomp.Multiplayer;
using MphRecomp.Multiplayer.Net;

namespace MphRead
{
    // -mmsurvey share: E10b SHARING (docs/MAP_EDITOR.md 9) end to end without a network. A small map published into a scratch
    // map maker folder (MapShare.RootOverride) must show up as one lobby arena (its token: placeholder room, census, the
    // extra-arena checks), a tampered copy must be refused, a newer version of the same map id must replace the older one in
    // received/ (9.1), the link must carry the file from a host to a joiner over a lossy fake side channel and tell the host,
    // a real LAN pair (loopback) must carry it the same way and clear the host's START check, and the match start must build
    // the real room from it
    internal static class MapShareTest
    {
        public static void Run(string root)
        {
            int fails = 0;
            void Check(bool ok, string what)
            {
                Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what);
                if (!ok) fails++;
            }
            string dir = Path.GetFullPath(Path.Combine(root, "share"));
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            string pub = Path.Combine(dir, "public");
            Directory.CreateDirectory(pub);
            MapShare.RootOverride = dir;

            // a LAN joiner seated before the map exists (its JOIN names the arenas it has: not this one)
            RoomMetadata hall = MatchArenas.Find("Combat Hall") ?? throw new InvalidOperationException("no Combat Hall");
            LanSession lanHost = LanSession.Host(MatchSettings.Quick(GameMode.Battle, hall.Name, Hunter.Samus, 0), Paths.MphKey, "PC host", 2, port: 0);
            LanSession lanGuest = LanSession.Browse(Paths.MphKey);
            Check(lanGuest.Join(new IPEndPoint(IPAddress.Loopback, lanHost.Port), Hunter.Noxus, "Guest", timeoutMs: 3000), "LAN joiner in: " + lanGuest.Status);

            var doc = new MapDocument { Name = "Share Test" };
            for (int i = 0; i < 4; i++)
            {
                doc.Markers.Add(new MapMarker { Kind = MapMarker.Spawn, X = -12 + 8 * i, Y = 0.5f, Z = 6 * (i % 2) });
            }
            doc.Markers.Add(new MapMarker { Kind = MapMarker.Node, X = 0, Y = 0.5f, Z = -10 });
            doc.Modes = new List<string> { "Battle", "Survival", "Nodes" };
            TextureLibrary? textures = TextureLibrary.Load();
            doc.MapVersion = 1;
            MapPublish.Result first = MapPublish.Publish(doc, textures, pub);
            byte[] v1 = File.ReadAllBytes(first.Path);
            string token = MapShare.Token(v1);
            Console.WriteLine($"published v1: {first.Path} ({v1.Length} bytes) = {token}");

            // the list
            MapShare.Register(force: true);
            MapShare.Entry? e = MapShare.Get(token);
            Check(e != null && MapShare.Maps.Count == 1, "one map on the list");
            RoomMetadata? room = Metadata.HostRooms.FirstOrDefault(r => r.Name == token);
            Check(room != null && room.InGameName == "SHARE TEST" && room.Multiplayer, $"placeholder room {room?.Id} \"{room?.InGameName}\"");
            Check(room != null && room.Id >= MapShare.FirstId && room.Id < MapShare.FirstId + MapShare.IdRange, "placeholder id in its range");
            if (room != null)
            {
                ArenaCensus battle = MatchArenas.Census(room, GameMode.Battle);
                ArenaCensus nodes = MatchArenas.Census(room, GameMode.Nodes);
                ArenaCensus capture = MatchArenas.Census(room, GameMode.Capture);
                Check(battle.Spawns == 4 && battle.Supports(GameMode.Battle), $"census battle: {battle}");
                Check(nodes.Nodes == 1 && nodes.Supports(GameMode.Nodes), $"census nodes: {nodes}");
                Check(!capture.Supports(GameMode.Capture), $"census capture (not in its modes): {capture}");
            }
            Check(ExtraArenas.IsExtra(token), "an extra arena");
            Check(ExtraArenas.CanJoin(token), "can join (the link fetches it)");
            Check(ExtraArenas.Refusal(new HashSet<string>(), token) == null, "no refusal for a joiner without it");
            Check(MapShare.Bytes(token) is byte[] b && b.Length == v1.Length, "the host's bytes");

            // received copies: the hash, then 9.1
            byte[] bad = (byte[])v1.Clone();
            bad[bad.Length / 2] ^= 0x55;
            Check(MapShare.Store(bad, token) == null, "a tampered copy refused");
            Check(MapShare.Store(v1, token) == token, "v1 received");
            string received = MapShare.Received!;
            Check(Directory.GetFiles(received, "*" + MapDocument.PublicExtension).Length == 1, "v1 in received/");
            string spare = Path.Combine(dir, "spare");
            Directory.CreateDirectory(spare);
            doc.MapVersion = 2;
            doc.Name = "Share Test";
            MapPublish.Result second = MapPublish.Publish(doc, textures, spare);
            byte[] v2 = File.ReadAllBytes(second.Path);
            string token2 = MapShare.Token(v2);
            Check(MapShare.Store(v2, token2) == token2, "v2 received");
            string[] kept = Directory.GetFiles(received, "*" + MapDocument.PublicExtension);
            Check(kept.Length == 1 && kept[0].EndsWith("_v2" + MapDocument.PublicExtension, StringComparison.Ordinal),
                "v2 replaced v1 in received/: " + string.Join(", ", kept.Select(Path.GetFileName)));
            Check(MapShare.Dirty, "dirty until the next Register");
            MapShare.Register();
            Check(!MapShare.Dirty && MapShare.Maps.Count == 2, "own v1 + received v2 listed");
            Check(Metadata.HostRooms.Any(r => r.Name == token2 && r.InGameName == "SHARE TEST V2")
                && Metadata.HostRooms.Any(r => r.Name == token && r.InGameName == "SHARE TEST V1"), "two versions named apart");

            // the saved summaries (owner 12-04): a new start lists both maps without reading either copy; a copy that changed
            // is read again; a damaged summary file is passed over
            string indexFile = Path.Combine(dir, "share_index.json");
            Check(File.Exists(indexFile), "summaries saved");
            string[] before = MapShare.Maps.Select(m => $"{m.Token} {m.Title} {m.Version} {m.Spawns} {m.Nodes} {string.Join("+", m.Modes ?? new())}").OrderBy(s => s).ToArray();
            MapShare.Forget();
            var readClock = System.Diagnostics.Stopwatch.StartNew();
            var readOut = new StringWriter();
            TextWriter stdout = Console.Out;
            Console.SetOut(readOut);
            MapShare.Register(force: true);
            Console.SetOut(stdout);
            readClock.Stop();
            string[] after = MapShare.Maps.Select(m => $"{m.Token} {m.Title} {m.Version} {m.Spawns} {m.Nodes} {string.Join("+", m.Modes ?? new())}").OrderBy(s => s).ToArray();
            Check(before.SequenceEqual(after), $"same list from the summaries in {readClock.Elapsed.TotalMilliseconds:0.0} ms: " + string.Join(" | ", after));
            Check(readOut.ToString().Contains("2 saved summaries read"), "read from the summaries: " + readOut.ToString().Trim().Replace(Environment.NewLine, " / "));
            Check(Metadata.HostRooms.Any(r => r.Name == token2 && r.InGameName == "SHARE TEST V2"), "rooms back from the summaries");
            string ownCopy = first.Path;
            File.SetLastWriteTimeUtc(ownCopy, DateTime.UtcNow.AddMinutes(1));
            MapShare.Forget();
            readOut = new StringWriter();
            Console.SetOut(readOut);
            MapShare.Register(force: true);
            Console.SetOut(stdout);
            Check(readOut.ToString().Contains("2 saved summaries read") && MapShare.Get(token) != null, "a touched copy read again and still listed");
            File.WriteAllText(indexFile, "{ not json");
            MapShare.Forget();
            readOut = new StringWriter();
            Console.SetOut(readOut);
            MapShare.Register(force: true);
            Console.SetOut(stdout);
            Check(readOut.ToString().Contains("saved summaries not used") && MapShare.Maps.Count == 2, "a damaged summary file passed over, both listed");
            Check(File.ReadAllText(indexFile).Contains(token2), "summaries written again");
            // the menus' warm-up (owner 12-04: "players never got the hitch"): copies with no summary read on a background
            // thread at the menus' start, so the list then needs no whole read
            File.Delete(indexFile);
            MapShare.Forget();
            var warmClock = System.Diagnostics.Stopwatch.StartNew();
            MapShare.WarmUp();
            while (MapShare.Warming && warmClock.ElapsedMilliseconds < 20000) Thread.Sleep(5);
            Check(!MapShare.Warming && File.Exists(indexFile) && File.ReadAllText(indexFile).Contains(token2), $"warm-up made the summaries in the background ({warmClock.ElapsedMilliseconds} ms)");
            var listClock = System.Diagnostics.Stopwatch.StartNew();
            MapShare.Register(force: true);
            Check(MapShare.Maps.Count == 2, $"the list after the warm-up: {MapShare.Maps.Count} maps in {listClock.Elapsed.TotalMilliseconds:0.0} ms");

            // the link: host has v1, the joiner nothing; a fifth of the packets lost each way
            var hostNet = new FakeNet(true, 0.2, 1);
            var joinNet = new FakeNet(false, 0.2, 2);
            hostNet.Peer = joinNet;
            joinNet.Peer = hostNet;
            var got = new Dictionary<string, byte[]>();
            string? added = null, learned = null;
            var host = new MapShareLink(() => hostNet, _ => token, MapShare.Has, (_, _) => null, MapShare.Bytes, (_, seat, t) => added = $"{seat}:{t}", MapShare.Title);
            var join = new MapShareLink(() => joinNet, _ => token, t => { lock (got) return got.ContainsKey(t); },
                (bytes, t) => { if (MapShare.Token(bytes) != t) return null; lock (got) got[t] = bytes; return t; }, _ => null, (_, _, _) => { },
                learn: (t, title) => learned ??= $"{t}:{title}");
            var clock = System.Diagnostics.Stopwatch.StartNew();
            while (clock.ElapsedMilliseconds < 30000 && added == null)
            {
                host.Tick();
                join.Tick();
                Thread.Sleep(MapShareLink.TickMs);
            }
            Check(got.TryGetValue(token, out byte[]? fetched) && fetched.AsSpan().SequenceEqual(v1),
                $"the joiner got v1 whole in {clock.Elapsed.TotalSeconds:0.0} s ({hostNet.Sent} packets sent by the host, {hostNet.Dropped} lost)");
            Check(added == "1:" + token, "the host was told (" + (added ?? "nothing") + ")");
            Check(learned == token + ":Share Test", "the joiner heard the title (" + (learned ?? "nothing") + ")");

            // the name screens show for a token: the list's, else the host's word, else a stand-in (never the token)
            const string unknown = MapShare.Prefix + "0123456789AB";
            Check(MapShare.Label(token) == "SHARE TEST V1", "label of a listed map: " + MapShare.Label(token));
            Check(MapShare.Label(unknown) == "CUSTOM MAP", "label before the title comes: " + MapShare.Label(unknown));
            MapShare.Learn(unknown, "  Far\nAway Hall ");
            Check(MapShare.Label(unknown) == "FARAWAY HALL", "label from the host's title: " + MapShare.Label(unknown));
            Check(ExtraArenas.Label(unknown) == "faraway hall", "ExtraArenas.Label: " + ExtraArenas.Label(unknown));

            // the same over the real LAN session: the host's link adds the arena to that joiner (LanSession.AddArena)
            Check(lanHost.Lacking(token).Count == 1, "LAN: START waits for the joiner (" + string.Join(", ", lanHost.Lacking(token)) + ")");
            var lanGot = new Dictionary<string, byte[]>();
            var lanHostLink = new MapShareLink(() => lanHost, _ => token, MapShare.Has, (_, _) => null, MapShare.Bytes, (_, seat, t) => lanHost.AddArena(seat, t));
            var lanJoinLink = new MapShareLink(() => lanGuest, _ => token, t => { lock (lanGot) return lanGot.ContainsKey(t); },
                (bytes, t) => { if (MapShare.Token(bytes) != t) return null; lock (lanGot) lanGot[t] = bytes; return t; }, _ => null, (_, _, _) => { });
            clock.Restart();
            while (clock.ElapsedMilliseconds < 30000 && lanHost.Lacking(token).Count > 0)
            {
                lanHostLink.Tick();
                lanJoinLink.Tick();
                Thread.Sleep(MapShareLink.TickMs);
            }
            Check(lanGot.TryGetValue(token, out byte[]? lanFetched) && lanFetched.AsSpan().SequenceEqual(v1), $"LAN: the joiner got v1 whole in {clock.Elapsed.TotalSeconds:0.0} s");
            Check(lanHost.Lacking(token).Count == 0, "LAN: START goes ahead");
            lanGuest.Dispose();
            lanHost.Dispose();

            // the match start
            try
            {
                string built = MapShare.Prepare(token, bots: true);
                Check(built == MapCompiler.RoomName && GameState.FreeRoomId == MapCompiler.RoomId, $"Prepare built {built}");
            }
            catch (Exception ex)
            {
                Check(false, "Prepare: " + ex);
            }
            Check(MapShare.Prepare("MP3 PROVING GROUND", bots: false) == "MP3 PROVING GROUND", "a ROM arena passes through");

            MapShare.RootOverride = null;
            Directory.Delete(dir, recursive: true);
            Console.WriteLine(fails == 0 ? "map share: all pass" : $"map share: {fails} FAIL");
            Environment.ExitCode = fails == 0 ? 0 : 1;
        }

        // -mmsurvey sharemaps: two maps to time the match start's build with on a device (a small one and a ~15k-triangle
        // perf field, docs/MAP_EDITOR.md E3 budgets), published into <out>/public/, each built here once (bots on) for the PC's time
        public static void TimingMaps(string root)
        {
            string dir = Path.GetFullPath(root);
            string pub = Path.Combine(dir, "public");
            if (Directory.Exists(pub)) Directory.Delete(pub, recursive: true);
            Directory.CreateDirectory(pub);
            MapShare.RootOverride = dir;
            TextureLibrary? textures = TextureLibrary.Load();
            var small = new MapDocument { Name = "Timing Small" };
            var big = new MapDocument { Name = "Timing Field", World = MapCompiler.PerfWorld(15000).World };
            foreach (MapDocument doc in new[] { small, big })
            {
                for (int i = 0; i < 4; i++) doc.Markers.Add(new MapMarker { Kind = MapMarker.Spawn, X = -12 + 8 * i, Y = 0.5f, Z = 6 * (i % 2) });
                doc.Modes = new List<string> { "Battle" };
                doc.MapVersion = 1;
                MapPublish.Result r = MapPublish.Publish(doc, textures, pub);
                Console.WriteLine($"published {doc.Name}: {Path.GetFileName(r.Path)} ({new FileInfo(r.Path).Length} bytes) = {MapShare.Token(File.ReadAllBytes(r.Path))}");
            }
            MapShare.Register(force: true);
            foreach (MapShare.Entry e in MapShare.Maps) MapShare.Prepare(e.Token, bots: true);
            Directory.Delete(Path.Combine(dir, "play"), recursive: true);
            MapShare.RootOverride = null;
        }

        // E10b two-device test: publish an existing project into a device's mapmaker/public, the way the editor does
        public static void PublishFile(string file, string root)
        {
            MapDocument doc = MapDocument.Load(file) ?? throw new ArgumentException($"can't read {file}");
            string pub = Path.Combine(Path.GetFullPath(root), "public");
            Directory.CreateDirectory(pub);
            MapPublish.Result r = MapPublish.Publish(doc, TextureLibrary.Load(), pub);
            Console.WriteLine($"published {doc.Name} v{doc.MapVersion}: {r.Path} ({new FileInfo(r.Path).Length} bytes) = {MapShare.Token(File.ReadAllBytes(r.Path))}");
        }

        // one side of a side channel, delivering straight to its peer, losing some packets
        private sealed class FakeNet : IMatchNet
        {
            private readonly Random _rng;
            private readonly double _loss;
            public FakeNet? Peer;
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
                if (_rng.NextDouble() < _loss) { Dropped++; return; }
                Peer!.SideReceived?.Invoke(IsHost ? 0 : 1, payload.ToArray());
            }
        }
    }
}
