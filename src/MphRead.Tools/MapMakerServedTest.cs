using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using MphRecomp.Arenas;
using MphRecomp.Arenas.Editor;
using MphRecomp.Multiplayer;
using MphRecomp.Multiplayer.Net;

namespace MphRead
{
    // -mmsurvey served / servedfuzz / servedcaps: 9.3 S1 (docs/MAP_EDITOR.md 9.3 "S1 as built"), custom maps in served
    // matches.
    //   served: a real NetMatchSession match host (no seat of its own, as SecondHunt.MatchHost runs it) and two joiners over
    //     an in-memory relay: the owner has a packed map, the guest has nothing. The match host fetches the map from the
    //     owner over PEER messages, the guest gets the map from the match host and is sent to the owner for the pack (PACK
    //     AT), the owner's LACKING reports name "the server" then the guest then nobody, a refusal reaches the owner's START
    //     box, a map over the server's size cap is never kept, and the server's takedown list stops a blocked token.
    //   servedfuzz: a published map broken thousands of ways (bytes flipped, cut short, entries swapped, a zip bomb, too many
    //     entries): MapPublish.Load either reads it or throws InvalidDataException (what every caller catches), and any that
    //     loads compiles headless (no texture library) or throws inside the match host's catch, each within the caps.
    //   servedcaps: the headless check build (MapPublish.Load + Compile, bots on, no textures) of the T1 worst-case terrain
    //     (60,816 drawn triangles), timed and its memory measured, to set ServedMaps' caps.
    internal static class MapServedTest
    {
        private static int s_fails;

        private static void Check(bool ok, string what)
        {
            Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what);
            if (!ok) s_fails++;
        }

        private static bool Until(Func<bool> done, int ms)
        {
            long end = Environment.TickCount64 + ms;
            while (Environment.TickCount64 < end)
            {
                if (done()) return true;
                Thread.Sleep(20);
            }
            return done();
        }

        public static void Run(string root)
        {
            s_fails = 0;
            string dir = Path.GetFullPath(Path.Combine(root, "served"));
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            string ownerDir = Path.Combine(dir, "owner");
            Directory.CreateDirectory(Path.Combine(ownerDir, "public"));
            _ = Paths.AllPaths;
            TextureLibrary? tex = TextureLibrary.Load();
            MapShare.RootOverride = ownerDir;
            MapShare.Forget();

            // ---- the owner's packed map ----
            (MapDocument doc, List<MeshImport.Piece> pieces) = MapPackTest.Map("Served Test");
            MapTexturePack.Source ground = MapPackTest.Picture(5, 256, 256), crate = MapPackTest.Picture(6, 64, 64);
            MapTexturePack.Register(ground);
            MapTexturePack.Register(crate);
            pieces[0].Image = ground.Key; pieces[0].Uv = MapPackTest.PlanarUv(pieces[0].Pos, 3);
            pieces[1].Image = crate.Key; pieces[1].Uv = MapPackTest.PlanarUv(pieces[1].Pos, 4);
            MapPublish.Result r = MapPublish.Publish(doc, tex, Path.Combine(ownerDir, "public"));
            byte[] map = File.ReadAllBytes(r.Path);
            byte[] pack = File.ReadAllBytes(r.PackPath ?? throw new InvalidOperationException("no pack written"));
            string token = MapShare.Token(map), hash = MapTexturePack.Hash(pack);
            Console.WriteLine($"published {token}: map {map.Length} bytes + pack {pack.Length} bytes");
            MapShare.Register(force: true);
            Check(MapShare.HasAll(token), "the owner has map + pack");

            // ---- 1. a served lobby: match host (slot 0), owner (slot 1), guest (slot 2) ----
            {
                var room = new Room();
                Port p0 = room.Slot(0), p1 = room.Slot(1), p2 = room.Slot(2);
                MatchSettings template = MatchSettings.Quick(GameMode.Battle, token, Hunter.Samus, 0);
                template.Players.RemoveAll(p => !p.Bot);
                template.ServedHost = true;
                using NetMatchSession host = NetMatchSession.Host(p0, template, "rom", 4);
                host.OwnerSlot = 1;
                host.SetSeats(null, 4);
                using NetMatchSession owner = NetMatchSession.Client(p1, "rom");
                using NetMatchSession guest = NetMatchSession.Client(p2, "rom");
                Check(owner.Join(Hunter.Kanden, "OWNER", 1), "the owner joins the served lobby");
                owner.IsOwner = true;
                Check(guest.Join(Hunter.Spire, "GUEST", 2), "the guest joins");
                Check(Until(() => owner.Settings?.Arena == token && guest.Settings?.Arena == token, 3000), "both see the custom map as the lobby's arena");

                // the match host's link as ServedMaps makes it, with its files in memory: kept (fetched), then ok once "checked"
                var hostMaps = new Dictionary<string, byte[]>();
                var hostOk = new HashSet<string>();
                var hostRefused = new Dictionary<string, string>();
                long fetchedAt = 0;
                int stores = 0;
                var hostAdded = new List<int>();
                var guestMaps = new Dictionary<string, byte[]>();
                var guestPacks = new Dictionary<string, byte[]>();
                bool guestHasAll() { lock (guestMaps) return guestMaps.ContainsKey(token) && guestPacks.ContainsKey(token); }
                var hostLink = new MapShareLink(() => host, MapShareLink.LobbyArena, t => { lock (hostOk) return hostOk.Contains(t); },
                    (bytes, t) =>
                    {
                        Interlocked.Increment(ref stores);
                        if (MapShare.Token(bytes) != t) return null;
                        lock (hostOk) { hostMaps[t] = bytes; fetchedAt = Environment.TickCount64; }
                        return t;
                    },
                    t => { lock (hostOk) return hostOk.Contains(t) ? hostMaps[t] : null; },
                    (net, seat, t) => { lock (hostAdded) hostAdded.Add(seat); MapShareLink.AddArena(net, seat, t); }, _ => "Served Test")
                {
                    FetchFrom = n => ((NetMatchSession)n).OwnerSlot,
                    PackAt = (n, seat) => ((NetMatchSession)n) is var s && s.OwnerSlot >= 0 && s.SideSlot(seat) != s.OwnerSlot ? s.OwnerSlot : -1,
                    // (in one process both joiners list the same arenas, so who lacks it is the guest's own files here)
                    LackingNames = (_, _) => guestHasAll() ? Array.Empty<string>() : new[] { "GUEST" },
                    OwnerSeat = n => ((NetMatchSession)n) is var s && s.OwnerSlot >= 0 ? s.SideSeatOfSlot(s.OwnerSlot) : -1,
                    Refused = t => { lock (hostOk) return hostRefused.TryGetValue(t, out string? why) ? why : null; },
                    Fetched = t => { lock (hostOk) return hostMaps.ContainsKey(t); },
                    Checking = t => { lock (hostOk) return hostMaps.ContainsKey(t) && !hostOk.Contains(t); },
                    MaxMapBytes = 8 * 1024 * 1024,
                };
                var ownerLink = new MapShareLink(() => owner, MapShareLink.LobbyArena, MapShare.Has, (_, _) => null, MapShare.Bytes, (_, _, _) => { },
                    MapShare.Title, packMissing: MapShare.PackMissing, packBytes: MapShare.PackBytes);
                var guestLink = new MapShareLink(() => guest, MapShareLink.LobbyArena, t => { lock (guestMaps) return guestMaps.ContainsKey(t); },
                    (bytes, t) => { if (MapShare.Token(bytes) != t) return null; lock (guestMaps) guestMaps[t] = bytes; return t; }, _ => null, (_, _, _) => { },
                    packMissing: t => { lock (guestMaps) return !guestPacks.ContainsKey(t); },
                    storePack: (bytes, t) => { if (MapTexturePack.Hash(bytes) != hash) return null; lock (guestMaps) guestPacks[t] = bytes; return hash; });

                var seen = new List<string>();
                using var stop = new CancellationTokenSource();
                var ticker = new Thread(() =>
                {
                    while (!stop.IsCancellationRequested)
                    {
                        hostLink.Tick(); ownerLink.Tick(); guestLink.Tick();
                        // the check build, 400 ms after the file came
                        lock (hostOk) if (fetchedAt != 0 && !hostOk.Contains(token) && Environment.TickCount64 - fetchedAt > 400) hostOk.Add(token);
                        if (ownerLink.ServedLacking(token) is IReadOnlyList<string> l)
                        {
                            string line = (l.Count == 0 ? "(nobody)" : string.Join(",", l)) + " | " + (MapShareLink.WaitText(token, l, ownerLink)?.Replace("\n", " ") ?? "");
                            lock (seen) if (seen.Count == 0 || seen[^1] != line) seen.Add(line);
                        }
                        Thread.Sleep(MapShareLink.TickMs);
                    }
                }) { IsBackground = true };
                ticker.Start();

                Check(Until(() => { lock (hostOk) return hostMaps.TryGetValue(token, out byte[]? b) && b.AsSpan().SequenceEqual(map); }, 30000),
                    "the match host fetches the map from the owner over PEER messages");
                Check(Until(guestHasAll, 30000), "the guest gets the map (from the match host) and the pack (sent to the owner: PACK AT)");
                lock (guestMaps) Check(guestPacks.TryGetValue(token, out byte[]? gp) && gp.AsSpan().SequenceEqual(pack), "the guest's pack is the owner's, byte for byte");
                Check(Until(() => { lock (hostAdded) return hostAdded.Count > 0; }, 5000), "the guest's HAVE reaches the match host (its arenas)");
                Check(Until(() => ownerLink.ServedLacking(token) is { Count: 0 }, 5000), "the owner's report: nobody lacks it now (START may go)");
                lock (seen)
                {
                    foreach (string s in seen) Console.WriteLine("    owner's box: " + s);
                    Check(seen.Any(s => s.StartsWith(MapShareLink.ServerName, StringComparison.Ordinal)), "the owner's box named the server while it fetched");
                    Check(seen.Any(s => s.StartsWith("GUEST", StringComparison.Ordinal)), "the owner's box named the guest while it fetched");
                }
                Check(stores == 1, $"the match host kept the file once ({stores} stores)");

                // a refusal (the check build failed): the owner's START box says why
                lock (hostOk) { hostRefused[token] = "its room didn't build (test)"; hostOk.Remove(token); }
                Check(Until(() => ownerLink.ServedRefusal(token) == "its room didn't build (test)", 5000), "a refusal reaches the owner");
                string? text = MapShareLink.WaitText(token, ownerLink.ServedLacking(token) ?? Array.Empty<string>(), ownerLink);
                Console.WriteLine("    owner's box: " + text?.Replace("\n", " "));
                Check(text != null && text.Contains("can't play") && text.Contains("its room didn't build (test)"), "the owner's box says the server can't play it and why");
                stop.Cancel();
                ticker.Join();
            }

            // ---- 2. a map over the server's cap is never kept, and the owner stops sending it (a 2 MB map, so the stop shows) ----
            {
                MapPublish.Result bigR = MapPublish.Publish(MapPackTest.BigTerrain("Served Big", packed: false, allSolid: false), tex, Path.Combine(ownerDir, "public"));
                byte[] big = File.ReadAllBytes(bigR.Path);
                string bigToken = MapShare.Token(big);
                MapShare.Register(force: true);
                Console.WriteLine($"published {bigToken}: map {big.Length} bytes");
                var room = new Room();
                Port p0 = room.Slot(0), p1 = room.Slot(1);
                MatchSettings template = MatchSettings.Quick(GameMode.Battle, bigToken, Hunter.Samus, 0);
                template.Players.RemoveAll(p => !p.Bot);
                template.ServedHost = true;
                using NetMatchSession host = NetMatchSession.Host(p0, template, "rom", 4);
                host.OwnerSlot = 1;
                using NetMatchSession owner = NetMatchSession.Client(p1, "rom");
                Check(owner.Join(Hunter.Kanden, "OWNER", 1), "cap: the owner joins");
                owner.IsOwner = true;
                int stores = 0;
                string? tooBig = null;
                var hostLink = new MapShareLink(() => host, MapShareLink.LobbyArena, _ => false, (_, _) => { Interlocked.Increment(ref stores); return null; },
                    _ => null, (_, _, _) => { })
                {
                    FetchFrom = n => ((NetMatchSession)n).OwnerSlot, MaxMapBytes = big.Length - 1,
                    TooBig = (t, size) => tooBig = $"{t} {size}", Refused = t => tooBig != null ? "too big (test)" : null,
                    LackingNames = (_, _) => Array.Empty<string>(),
                    OwnerSeat = n => ((NetMatchSession)n) is var s && s.OwnerSlot >= 0 ? s.SideSeatOfSlot(s.OwnerSlot) : -1,
                };
                var ownerLink = new MapShareLink(() => owner, MapShareLink.LobbyArena, MapShare.Has, (_, _) => null, MapShare.Bytes, (_, _, _) => { });
                long end = Environment.TickCount64 + 6000;
                while (Environment.TickCount64 < end) { hostLink.Tick(); ownerLink.Tick(); Thread.Sleep(MapShareLink.TickMs); }
                Check(tooBig == $"{bigToken} {big.Length}", $"the match host refuses it as too big ({tooBig})");
                Check(ownerLink.ServedRefusal(bigToken) == "too big (test)", "the owner hears why");
                Check(stores == 0 && p1.SentBytes < big.Length / 3, $"a map over the server's cap ({big.Length - 1} bytes) isn't taken and the owner stops: {stores} stores, the owner sent {p1.SentBytes} of {big.Length} bytes");
            }

            // ---- 3. the server's takedown list: MapShare.Store refuses a blocked token ----
            {
                string server = Path.Combine(dir, "server");
                Directory.CreateDirectory(server);
                MapShare.RootOverride = server;
                MapShare.Forget();
                File.WriteAllLines(Path.Combine(server, "blocked.txt"), new[] { token });
                Check(MapBlocklist.Blocked(token) && MapShare.Store(map, token) == null, "a blocked token isn't kept by the server");
                File.WriteAllLines(Path.Combine(server, "blocked.txt"), Array.Empty<string>());
                Check(!MapBlocklist.Blocked(token) && MapShare.Store(map, token) != null, "the same map is kept once it isn't blocked");
                MapShare.RootOverride = null;
                MapShare.Forget();
            }

            Console.WriteLine(s_fails == 0 ? "PASS mmsurvey served" : $"FAIL mmsurvey served: {s_fails} failed");
        }

        // ---- servedfuzz ----
        public static void Fuzz(string root, int cases)
        {
            s_fails = 0;
            string dir = Path.GetFullPath(Path.Combine(root, "servedfuzz"));
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            Directory.CreateDirectory(Path.Combine(dir, "public"));
            _ = Paths.AllPaths;
            TextureLibrary? tex = TextureLibrary.Load();
            (MapDocument doc, List<MeshImport.Piece> pieces) = MapPackTest.Map("Fuzz Test");
            MapPublish.Result r = MapPublish.Publish(doc, tex, Path.Combine(dir, "public"));
            byte[] good = File.ReadAllBytes(r.Path);
            string room = Path.Combine(dir, "room");
            var rng = new Random(1128);
            int loaded = 0, refused = 0, compiled = 0, compileThrew = 0, escaped = 0, hung = 0;
            double worstLoad = 0, worstCompile = 0;
            string worstLoadCase = "", worstBuildCase = "";
            var escapes = new Dictionary<string, int>();
            string file = Path.Combine(dir, "case.shmap");
            long baseMem = Environment.WorkingSet;
            long worstMem = 0;
            var buildThrows = new Dictionary<string, int>();
            for (int i = 0; i < cases; i++)
            {
                byte[] bytes = i % 4 == 0 ? Mutate(good, rng, i / 4, out string how) : Signed(good, doc.CreatorKey!, rng, out how);
                File.WriteAllBytes(file, bytes);
                var clock = Stopwatch.StartNew();
                MapPublish.Loaded? m = null;
                try
                {
                    m = MapPublish.Load(file);
                    loaded++;
                }
                catch (InvalidDataException) { refused++; }
                catch (Exception ex)
                {
                    escaped++;
                    string k = ex.GetType().Name + " (" + how + ")";
                    escapes[k] = escapes.GetValueOrDefault(k) + 1;
                    if (escapes[k] == 1) Console.WriteLine($"    case {i} ({how}): {ex.GetType().Name}: {ex.Message}");
                }
                if (clock.Elapsed.TotalSeconds > worstLoad) (worstLoad, worstLoadCase) = (clock.Elapsed.TotalSeconds, $"case {i} ({how})");
                if (m != null && m.Info.Settings.Markers.Any(k => k.Kind == MapMarker.Spawn))
                {
                    clock.Restart();
                    string caseRoom = room + i;
                    Exception? thrown = null;
                    var build = new Thread(() =>
                    {
                        try
                        {
                            Directory.CreateDirectory(caseRoom);
                            MapPublish.Compile(m, caseRoom, null, bots: true);
                        }
                        catch (Exception ex) { thrown = ex; }
                    }) { IsBackground = true };
                    build.Start();
                    if (!build.Join(TimeSpan.FromSeconds(30)))
                    {
                        hung++;
                        Console.WriteLine($"    case {i} ({how}) build: still running after 30 s (left behind)");
                        File.Copy(file, Path.Combine(dir, $"hung{i}.shmap"), overwrite: true);
                        worstCompile = Math.Max(worstCompile, clock.Elapsed.TotalSeconds);
                        if (hung >= 3) break;
                        continue;
                    }
                    if (thrown == null) compiled++;
                    else
                    {
                        compileThrew++;
                        string k = thrown.GetType().Name;
                        buildThrows[k] = buildThrows.GetValueOrDefault(k) + 1;
                        if (buildThrows[k] == 1) Console.WriteLine($"    case {i} ({how}) build: {thrown.GetType().Name}: {thrown.Message}");
                    }
                    if (clock.Elapsed.TotalSeconds > worstCompile) (worstCompile, worstBuildCase) = (clock.Elapsed.TotalSeconds, $"case {i} ({how})");
                    try { Directory.Delete(caseRoom, recursive: true); } catch (IOException) { }
                }
                worstMem = Math.Max(worstMem, Environment.WorkingSet - baseMem);
                if (i % 500 == 499) Console.WriteLine($"    {i + 1} cases ...");
            }
            Console.WriteLine($"  {cases} broken files: {loaded} loaded ({compiled} compiled, {compileThrew} threw in the build), {refused} refused, {escaped} escaped, {hung} builds hung");
            Console.WriteLine($"  slowest load {worstLoad:0.000} s ({worstLoadCase}), slowest build {worstCompile:0.000} s ({worstBuildCase}), working set at most +{worstMem >> 20} MB");
            if (buildThrows.Count > 0) Console.WriteLine("  the builds threw: " + string.Join(", ", buildThrows.Select(kv => $"{kv.Key} x{kv.Value}")));
            Check(hung == 0, $"no build of a loaded broken file runs on ({hung} still running after 30 s)");
            Check(escaped == 0, "every broken file is read or refused with InvalidDataException (what MapShare.Store catches)");
            Check(worstLoad < 5, $"no load takes long ({worstLoad:0.000} s)");
            Check(worstCompile < 20, $"no build of a loaded broken file passes the soft cap ({worstCompile:0.000} s)");

            // a zip bomb and too many entries: refused, quickly, without the memory
            foreach ((string name, byte[] bomb) in new[] { ("zip bomb (1 GB of zeros)", Bomb(good, 1L << 30)), ("10,000 entries", ManyEntries(good, 10000)) })
            {
                File.WriteAllBytes(file, bomb);
                GC.Collect();
                long before = Environment.WorkingSet, peak = before;
                using var stopWatch = new CancellationTokenSource();
                var watch = new Thread(() =>
                {
                    while (!stopWatch.IsCancellationRequested)
                    {
                        peak = Math.Max(peak, Environment.WorkingSet);
                        Thread.Sleep(5);
                    }
                }) { IsBackground = true };
                watch.Start();
                var clock = Stopwatch.StartNew();
                string got;
                try { MapPublish.Load(file); got = "loaded"; }
                catch (InvalidDataException ex) { got = "refused: " + ex.Message; }
                catch (Exception ex) { got = ex.GetType().Name; }
                stopWatch.Cancel();
                watch.Join();
                long grew = Math.Max(0, peak - before);
                Check(got.StartsWith("refused", StringComparison.Ordinal) && clock.Elapsed.TotalSeconds < 10 && grew < (300L << 20),
                    $"{name} ({bomb.Length / 1024} KB file): {got}, {clock.Elapsed.TotalSeconds:0.00} s, +{grew >> 20} MB");
            }
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
            Console.WriteLine(s_fails == 0 ? "PASS mmsurvey servedfuzz" : $"FAIL mmsurvey servedfuzz: {s_fails} failed");
        }

        // a hostile author signs whatever they like with their own key: the entries changed, then signed again, so the
        // reading behind the signature check is what gets fuzzed (public.json's values, faces.bin, collision.bin)
        private static byte[] Signed(byte[] good, string creatorKey, Random rng, out string how)
        {
            var entries = new List<(string Name, byte[] Data)>();
            using (var zip = new ZipArchive(new MemoryStream(good), ZipArchiveMode.Read))
            {
                foreach (ZipArchiveEntry e in zip.Entries.Where(e => e.FullName != "signature.json"))
                {
                    using Stream st = e.Open();
                    var m = new MemoryStream();
                    st.CopyTo(m);
                    entries.Add((e.FullName, m.ToArray()));
                }
            }
            int k = rng.Next(entries.Count);
            (string name, byte[] data) = entries[k];
            if (name.EndsWith(".json", StringComparison.Ordinal))
            {
                JsonNode node = JsonNode.Parse(data)!;
                var leaves = new List<(JsonNode Parent, object Key)>();
                void Walk(JsonNode n)
                {
                    if (n is JsonObject o)
                    {
                        foreach (KeyValuePair<string, JsonNode?> kv in o.ToList())
                        {
                            leaves.Add((o, kv.Key));
                            if (kv.Value != null) Walk(kv.Value);
                        }
                    }
                    else if (n is JsonArray a)
                    {
                        for (int x = 0; x < a.Count; x++)
                        {
                            leaves.Add((a, x));
                            if (a[x] != null) Walk(a[x]!);
                        }
                    }
                }
                Walk(node);
                for (int c = rng.Next(1, 4); c > 0; c--)
                {
                    (JsonNode parent, object key) = leaves[rng.Next(leaves.Count)];
                    JsonNode? v = rng.Next(9) switch
                    {
                        0 => null,
                        1 => -1,
                        2 => int.MaxValue,
                        3 => 1e30,
                        4 => -1e30,
                        5 => new string('x', rng.Next(1, 5000)),
                        6 => new JsonArray(),
                        7 => new JsonObject(),
                        _ => 0,
                    };
                    try
                    {
                        if (parent is JsonObject o2 && key is string ks)
                        {
                            if (rng.Next(5) == 0) o2.Remove(ks);
                            else o2[ks] = v;
                        }
                        else if (parent is JsonArray a2 && key is int ki && ki < a2.Count)
                        {
                            if (rng.Next(5) == 0) a2.RemoveAt(ki);
                            else a2[ki] = v;
                        }
                    }
                    catch (InvalidOperationException) { }   // (a node an earlier change already moved)
                }
                data = Encoding.UTF8.GetBytes(node.ToJsonString());
                how = $"signed {name} values";
            }
            else
            {
                switch (rng.Next(4))
                {
                case 0:
                    for (int n = rng.Next(1, 32); n > 0 && data.Length > 0; n--) data[rng.Next(data.Length)] ^= (byte)rng.Next(1, 256);
                    how = $"signed {name} bytes flipped";
                    break;
                case 1:
                    data = data[..rng.Next(0, data.Length + 1)];
                    how = $"signed {name} cut";
                    break;
                case 2:
                    // a count near the start made huge or negative (the readers start with counts)
                    if (data.Length >= 8) BitConverter.TryWriteBytes(data.AsSpan(4 * rng.Next(2)), rng.Next(2) == 0 ? int.MaxValue : -rng.Next(1, 1000));
                    how = $"signed {name} count";
                    break;
                default:
                    byte[] more = new byte[rng.Next(1, 4096)];
                    rng.NextBytes(more);
                    data = data.Concat(more).ToArray();
                    how = $"signed {name} extra bytes";
                    break;
                }
            }
            entries[k] = (name, data);
            using var key2 = ECDsa.Create();
            key2.ImportPkcs8PrivateKey(Convert.FromBase64String(creatorKey), out _);
            var sb = new StringBuilder();
            foreach ((string n, byte[] d) in entries) sb.Append(n).Append('\n').Append(Convert.ToHexString(SHA256.HashData(d))).Append('\n');
            byte[] sig = key2.SignData(Encoding.UTF8.GetBytes(sb.ToString()), HashAlgorithmName.SHA256);
            string sigJson = JsonSerializer.Serialize(new
            {
                Key = Convert.ToBase64String(key2.ExportSubjectPublicKeyInfo()), Value = Convert.ToBase64String(sig), Entries = entries.Select(e => e.Name).ToList(),
            });
            using var ms = new MemoryStream();
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach ((string n, byte[] d) in entries)
                {
                    using Stream o = zip.CreateEntry(n).Open();
                    o.Write(d);
                }
                using Stream so = zip.CreateEntry("signature.json").Open();
                so.Write(Encoding.UTF8.GetBytes(sigJson));
            }
            return ms.ToArray();
        }

        private static byte[] Mutate(byte[] good, Random rng, int i, out string how)
        {
            byte[] b = (byte[])good.Clone();
            switch (i % 6)
            {
            case 0:
                how = "bytes flipped";
                for (int n = rng.Next(1, 16); n > 0; n--) b[rng.Next(b.Length)] ^= (byte)rng.Next(1, 256);
                return b;
            case 1:
                how = "cut short";
                return b[..rng.Next(0, b.Length)];
            case 2:
                how = "a run zeroed";
                { int at = rng.Next(b.Length), len = Math.Min(b.Length - at, rng.Next(1, 4096)); Array.Clear(b, at, len); }
                return b;
            case 3:
                how = "an entry rewritten";
                return Rewrite(good, rng, flip: true);
            case 4:
                how = "an entry cut";
                return Rewrite(good, rng, flip: false);
            default:
                how = "random bytes";
                { byte[] x = new byte[rng.Next(0, 4096)]; rng.NextBytes(x); if (x.Length >= 2 && rng.Next(2) == 0) { x[0] = (byte)'P'; x[1] = (byte)'K'; } return x; }
            }
        }

        // one entry of the zip, its content damaged (flip) or cut, the zip otherwise well formed: the loader's own checks
        private static byte[] Rewrite(byte[] good, Random rng, bool flip)
        {
            using var ms = new MemoryStream();
            ms.Write(good);
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Update, leaveOpen: true))
            {
                ZipArchiveEntry e = zip.Entries[rng.Next(zip.Entries.Count)];
                string name = e.FullName;
                byte[] data;
                using (Stream s = e.Open()) { var m = new MemoryStream(); s.CopyTo(m); data = m.ToArray(); }
                e.Delete();
                if (flip && data.Length > 0) for (int n = rng.Next(1, 8); n > 0; n--) data[rng.Next(data.Length)] ^= (byte)rng.Next(1, 256);
                else if (!flip) data = data[..rng.Next(0, data.Length + 1)];
                using Stream o = zip.CreateEntry(name).Open();
                o.Write(data);
            }
            return ms.ToArray();
        }

        private static byte[] Bomb(byte[] good, long zeros)
        {
            using var ms = new MemoryStream();
            ms.Write(good);
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Update, leaveOpen: true))
            {
                ZipArchiveEntry e = zip.Entries.First(x => x.FullName.EndsWith(".bin", StringComparison.Ordinal));
                string name = e.FullName;
                e.Delete();
                using Stream o = zip.CreateEntry(name, CompressionLevel.SmallestSize).Open();
                byte[] block = new byte[1 << 20];
                for (long n = 0; n < zeros; n += block.Length) o.Write(block);
            }
            return ms.ToArray();
        }

        private static byte[] ManyEntries(byte[] good, int count)
        {
            using var ms = new MemoryStream();
            ms.Write(good);
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Update, leaveOpen: true))
            {
                for (int i = 0; i < count; i++) zip.CreateEntry($"x/{i}.txt");
            }
            return ms.ToArray();
        }

        // ---- servedreplay: what a recording carries (file=<.mphreplay>) ----
        public static void ReplayProbe(string path)
        {
            var f = MphRecomp.Replay.ReplayFile.Load(path);
            Console.WriteLine($"{f.Settings.Arena}: {f.Attachments.Count} attachment(s): {string.Join(", ", f.Attachments.Select(a => $"{a.Name} {a.Bytes.Length}"))}; root {MapShare.Root ?? "(none)"}");
            MapShare.FromReplay(f.Attachments);
            Console.WriteLine($"known after FromReplay: {MapShare.Known(f.Settings.Arena)}");
        }

        // ---- servedcaps ----
        public static void Caps(string root)
        {
            s_fails = 0;
            string dir = Path.GetFullPath(Path.Combine(root, "servedcaps"));
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            Directory.CreateDirectory(Path.Combine(dir, "public"));
            _ = Paths.AllPaths;
            TextureLibrary? tex = TextureLibrary.Load();
            MapDocument doc = MapPackTest.BigTerrain("S1 Caps", packed: false, allSolid: false);
            MapPublish.Result r = MapPublish.Publish(doc, tex, Path.Combine(dir, "public"));
            long size = new FileInfo(r.Path).Length;
            Console.WriteLine($"  the T1 worst-case terrain: {size / 1024} KB public copy");
            for (int run = 0; run < 3; run++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                Process me = Process.GetCurrentProcess();
                me.Refresh();
                long baseSet = me.WorkingSet64, basePeak = me.PeakWorkingSet64;
                var clock = Stopwatch.StartNew();
                string room = Path.Combine(dir, "room" + run);
                Directory.CreateDirectory(room);
                long peak = 0;
                using var stop = new CancellationTokenSource();
                var watch = new Thread(() =>
                {
                    while (!stop.IsCancellationRequested) { long ws = Environment.WorkingSet; if (ws > peak) peak = ws; Thread.Sleep(10); }
                }) { IsBackground = true };
                watch.Start();
                MapPublish.Loaded m = MapPublish.Load(r.Path);
                double load = clock.Elapsed.TotalSeconds;
                MapPublish.Compile(m, room, null, bots: true);
                double all = clock.Elapsed.TotalSeconds;
                stop.Cancel();
                watch.Join();
                Console.WriteLine($"  run {run + 1}: load {load:0.00} s, load + build {all:0.00} s, working set {baseSet >> 20} MB -> peak {peak >> 20} MB (+{(peak - baseSet) >> 20} MB)");
                Directory.Delete(room, recursive: true);
                Check(all < 20 && peak - baseSet < (256L << 20), $"run {run + 1} is inside ServedMaps' soft time and memory caps");
            }
            try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
            Console.WriteLine(s_fails == 0 ? "PASS mmsurvey servedcaps" : $"FAIL mmsurvey servedcaps: {s_fails} failed");
        }

        private sealed class Room
        {
            public readonly Dictionary<int, Port> Ports = new();
            public Port Slot(int s) => Ports[s] = new Port(this, s);
        }

        // a relay slot: datagrams to one slot or to everyone else, delivered on the thread pool (as the relay's thread)
        private sealed class Port : IDatagramTransport
        {
            private readonly Room _room;
            public long SentBytes;
            public Port(Room room, int slot)
            {
                _room = room;
                LocalSlot = slot;
            }
            public int LocalSlot { get; }
            public int MaxPayload => 1400;
            public event DatagramHandler? Received;
            public void Send(int slot, ReadOnlySpan<byte> payload)
            {
                Interlocked.Add(ref SentBytes, payload.Length);
                byte[] copy = payload.ToArray();
                if (_room.Ports.TryGetValue(slot, out Port? p)) ThreadPool.QueueUserWorkItem(_ => p.Received?.Invoke(LocalSlot, copy));
            }
            public void SendAll(ReadOnlySpan<byte> payload)
            {
                Interlocked.Add(ref SentBytes, payload.Length);
                byte[] copy = payload.ToArray();
                foreach (Port p in _room.Ports.Values.Where(p => p != this)) ThreadPool.QueueUserWorkItem(_ => p.Received?.Invoke(LocalSlot, copy));
            }
            public void Dispose()
            {
            }
        }
    }
}
