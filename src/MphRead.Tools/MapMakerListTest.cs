using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using MphRecomp.Arenas.Editor;
using MphRecomp.Frontend;
using MphRecomp.Online;
using MphRecomp.Replay;

namespace MphRead
{
    // 9.3 L1 + L2: the map list end to end against a real local hub (SecondHunt.Server's build: SECONDHUNT_SERVER_DLL,
    // else its bin/Release, else bin/Debug), with the game's own code on both devices (MapListLink, MapList, MapShare):
    //   -mmsurvey list: a packed map published and uploaded (the editor's path), the automatic refusals, the list and its
    //     search, GET into another device's received/ through MapShare.Store / StorePack, a report, the owner's takedown
    //     (secondhunt admin), the takedown list pushed to a device's hub session (ev_map_blocks) and that device then
    //     refusing to list, receive or take the map from a replay; the times printed (list, download).
    //   -mmsurvey listfuzz [file=<cases>]: hostile uploads (bytes flipped, cut, entries added / renamed / huge): every one
    //     refused, nothing listed, the server still healthy.
    internal static class MapListTest
    {
        private static int s_fails;

        private static void Check(bool ok, string what)
        {
            Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what);
            if (!ok) s_fails++;
        }

        private static string ServerDll()
        {
            if (Environment.GetEnvironmentVariable("SECONDHUNT_SERVER_DLL") is { Length: > 0 } dll) return Path.GetFullPath(dll);
            string bin = Path.GetFullPath(Path.Combine(typeof(MapListTest).Assembly.Location, "..", "..", "..", "..", "..", "SecondHunt.Server", "bin"));
            string release = Path.Combine(bin, "Release", "net9.0", "SecondHuntServer.dll");
            return File.Exists(release) ? release : Path.Combine(bin, "Debug", "net9.0", "SecondHuntServer.dll");
        }

        private static int FreeTcpPort()
        {
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            int port = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            return port;
        }

        private static int FreeUdpPort()
        {
            using var u = new UdpClient(new IPEndPoint(IPAddress.Any, 0));
            return ((IPEndPoint)u.Client.LocalEndPoint!).Port;
        }

        private sealed class Hub : IDisposable
        {
            public readonly string Dir, Db, Dll;
            public readonly int Http;
            public readonly Uri Uri;
            private readonly Process _p;
            public readonly List<string> Out = new();

            public Hub(string dir)
            {
                Dir = dir;
                Db = Path.Combine(dir, "hub.db");
                Dll = ServerDll();
                Http = FreeTcpPort();
                Uri = new Uri($"ws://127.0.0.1:{Http}/v1/ws");
                var psi = new ProcessStartInfo(Environment.ProcessPath!, $"\"{Dll}\" --urls http://127.0.0.1:{Http} --db \"{Db}\" --relay-port {FreeUdpPort()} --words none.txt")
                {
                    UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = Path.GetDirectoryName(Dll)!,
                };
                _p = Process.Start(psi)!;
                _p.OutputDataReceived += (_, e) => { if (e.Data != null) lock (Out) Out.Add(e.Data); };
                _p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (Out) Out.Add("stderr: " + e.Data); };
                _p.BeginOutputReadLine();
                _p.BeginErrorReadLine();
            }

            public bool Healthy(int ms = 15000)
            {
                using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(1) };
                var clock = Stopwatch.StartNew();
                do
                {
                    try
                    {
                        if (http.GetStringAsync($"http://127.0.0.1:{Http}/v1/health").GetAwaiter().GetResult().StartsWith("ok")) return true;
                    }
                    catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { }
                    Thread.Sleep(100);
                }
                while (clock.ElapsedMilliseconds < ms);
                return false;
            }

            // secondhunt admin (the owner's tool) on this hub's database
            public (int Code, string Text) Admin(params string[] args)
            {
                var psi = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
                foreach (string a in new[] { Dll, "admin", "--db", Db }.Concat(args)) psi.ArgumentList.Add(a);
                using Process p = Process.Start(psi)!;
                string text = p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd();
                p.WaitForExit();
                return (p.ExitCode, text.Trim());
            }

            public void Dump()
            {
                lock (Out) foreach (string l in Out.TakeLast(40)) Console.WriteLine("  [hub] " + l);
            }

            public void Dispose()
            {
                try { _p.Kill(entireProcessTree: true); _p.WaitForExit(5000); } catch (InvalidOperationException) { }
                _p.Dispose();
            }
        }

        private static T Wait<T>(Task<T> t) => t.GetAwaiter().GetResult();

        private static string? ErrorOf(Action a)
        {
            try { a(); return null; }
            catch (OnlineException ex) { return ex.Code; }
        }

        // a device: its own map maker folder and online profile; MapListLink as the game sets it up (FrontendSession)
        private static void Use(string device, string name, Uri hub, string app = "selftest")
        {
            Directory.CreateDirectory(Path.Combine(device, "profile"));
            MapShare.RootOverride = Path.Combine(device, "mapmaker");
            Directory.CreateDirectory(MapShare.RootOverride);
            MapShare.Forget();
            MapListLink.Configure(Path.Combine(device, "profile"), () => name, () => hub, app);
        }

        // listremote's profiles log in as an app the hub doesn't count (Hub.HubCountedApps), so they stay off the Gaming Hub
        private const string RemoteApp = "tools-maplist";

        // the live hub only with MAPLIST_LIVE=1 (owner 2026-11-28: a timing map on the live list, taken off right after with
        // listremoteclean; public builds can't see the list, MapShare.On); otherwise the test hub (:8790) or a local one
        private static bool RemoteAllowed(Uri uri, string server)
            => uri.Host.Length > 0 && (Environment.GetEnvironmentVariable("MAPLIST_LIVE") == "1" && uri.Scheme == "wss"
                || uri.Port is not (443 or -1) && (server.Contains(":8790") || uri.IsLoopback));

        // -mmsurvey listremoteclean file=<ws url> (same out=): deletes listremote's two profiles (delete_profile), which takes
        // their map off the list and deletes its files on the hub (Store.DeletePlayer, HubMaps.PurgeMaps)
        public static void RemoteClean(string root, string server)
        {
            s_fails = 0;
            var uri = new Uri(server);
            string dir = Path.GetFullPath(Path.Combine(root, "maplistremote"));
            if (!RemoteAllowed(uri, server) || !Directory.Exists(dir))
            {
                Check(false, "listremoteclean: needs the hub listremote used and its out= folder");
                return;
            }
            try
            {
                foreach ((string device, string name) in new[] { ("maker", "MAPTIMER"), ("player", "MAPTIMER2") })
                {
                    if (!Directory.Exists(Path.Combine(dir, device, "profile"))) continue; // (listremotesteps makes only the maker)
                    // a full login with the same key (a map list connection only takes map list requests)
                    OnlineIdentity id = OnlineIdentity.LoadOrCreate(Path.Combine(dir, device, "profile"));
                    Wait(Task.Run(async () =>
                    {
                        await using OnlineClient c = await OnlineClient.ConnectAsync(uri, id, name, RemoteApp);
                        await c.RequestAsync<OkMsg>(new DeleteProfileReq());
                        return 0;
                    }));
                    Console.WriteLine($"listremoteclean: {name} deleted");
                }
            }
            catch (Exception ex) when (ex is OnlineException or IOException or HttpRequestException or OperationCanceledException
                or System.Net.WebSockets.WebSocketException)
            {
                Check(false, $"listremoteclean: {ex.GetType().Name}: {ex.Message}");
            }
            finally
            {
                MapShare.RootOverride = null;
                MapShare.Forget();
            }
            Console.WriteLine(s_fails == 0 ? "MAP LIST REMOTE CLEAN PASS" : $"MAP LIST REMOTE CLEAN FAIL ({s_fails})");
        }

        // -mmsurvey listremotesteps file=<ws url> (live only with MAPLIST_LIVE=1; clean up with listremoteclean, same out=):
        // where an upload's time goes. Two uploads from this one fresh process, each step timed with its UTC time so it lines
        // up with the hub's log: upload 1 is cold (a new profile, the process's first TLS connections), upload 2 warm (the
        // same profile, a new connection). The steps are MapList.UploadAsync's own (connect + login with mapsOnly as
        // MapListLink does, map_upload for the tickets, PUT map, PUT pack), with the PUTs on one HttpClient as s_http is.
        public static void RemoteSteps(string root, string server)
        {
            s_fails = 0;
            var uri = new Uri(server);
            if (!RemoteAllowed(uri, server))
            {
                Check(false, "listremotesteps is for the test hub (:8790) or a local hub (the live one only with MAPLIST_LIVE=1)");
                return;
            }
            string dir = Path.GetFullPath(Path.Combine(root, "maplistremote"));
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            try
            {
                Use(Path.Combine(dir, "maker"), "MAPTIMER", uri, RemoteApp);
                OnlineIdentity id = OnlineIdentity.LoadOrCreate(Path.Combine(dir, "maker", "profile"));
                using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(2) };
                Uri baseUri = ReplayMail.HttpBase(uri);
                for (int run = 1; run <= 2; run++)
                {
                    (MapDocument doc, List<MeshImport.Piece> pieces) = MapPackTest.Map($"Map List Steps {run} " + DateTime.UtcNow.ToString("MMdd HHmm"));
                    doc.MapId = Guid.NewGuid().ToString("N");
                    MapTexturePack.Source ground = MapPackTest.Picture(5 + 2 * run, 256, 256), crate = MapPackTest.Picture(6 + 2 * run, 64, 64);
                    MapTexturePack.Register(ground);
                    MapTexturePack.Register(crate);
                    pieces[0].Image = ground.Key; pieces[0].Uv = MapPackTest.PlanarUv(pieces[0].Pos, 3);
                    pieces[1].Image = crate.Key; pieces[1].Uv = MapPackTest.PlanarUv(pieces[1].Pos, 4);
                    MapPublish.Result pub = MapPublish.Publish(doc, TextureLibrary.Load(), Path.Combine(MapShare.Root!, "public"));
                    byte[] map = File.ReadAllBytes(pub.Path), pack = File.ReadAllBytes(pub.PackPath!);
                    string token = MapShare.Token(map), hash = MapTexturePack.Hash(pack);
                    var steps = new List<string>();
                    var clock = Stopwatch.StartNew();
                    long last = 0;
                    void Step(string what)
                    {
                        long now = clock.ElapsedMilliseconds;
                        steps.Add($"{what} {now - last} ms (done {DateTime.UtcNow:HH:mm:ss.fff} UTC)");
                        last = now;
                    }
                    string started = DateTime.UtcNow.ToString("HH:mm:ss.fff");
                    Wait(Task.Run(async () =>
                    {
                        await using OnlineClient c = await OnlineClient.ConnectAsync(uri, id, OnlineNames.Clean("MAPTIMER"), RemoteApp, mapsOnly: true);
                        Step("connect + login");
                        MapUploadMsg reply = await c.RequestAsync<MapUploadMsg>(new MapUploadReq { Token = token, Bytes = map.LongLength,
                            Pack = hash, PackBytes = pack.LongLength });
                        Step("map_upload (tickets)");
                        await StepPut(http, new Uri(baseUri, $"v1/maps/{Uri.EscapeDataString(token)}?t={Uri.EscapeDataString(reply.Ticket)}"), map);
                        Step("PUT map");
                        if (reply.PackTicket.Length > 0)
                        {
                            await StepPut(http, new Uri(baseUri, $"v1/maps/{Uri.EscapeDataString(token)}/pack?t={Uri.EscapeDataString(reply.PackTicket)}"), pack);
                            Step("PUT pack");
                        }
                        return 0;
                    }));
                    Console.WriteLine($"listremotesteps upload {run} ({(run == 1 ? "cold" : "warm")}) {token}: started {started} UTC, total "
                        + $"{clock.ElapsedMilliseconds} ms: " + string.Join("; ", steps));
                }
                // one HTTPS request on a new HttpClient (its own new TLS connection) in the now-warm process
                using (var fresh = new HttpClient { Timeout = TimeSpan.FromSeconds(30) })
                {
                    var clock = Stopwatch.StartNew();
                    using HttpResponseMessage r = Wait(fresh.GetAsync(new Uri(baseUri, "v1/health")));
                    Console.WriteLine($"listremotesteps: a new connection's first request (health, {(int)r.StatusCode}) {clock.ElapsedMilliseconds} ms");
                    clock.Restart();
                    using HttpResponseMessage r2 = Wait(fresh.GetAsync(new Uri(baseUri, "v1/health")));
                    Console.WriteLine($"listremotesteps: the same connection again {clock.ElapsedMilliseconds} ms");
                }
            }
            catch (Exception ex) when (ex is OnlineException or IOException or HttpRequestException or OperationCanceledException
                or System.Net.WebSockets.WebSocketException)
            {
                Check(false, $"listremotesteps: {ex.GetType().Name}: {ex.Message}");
            }
            finally
            {
                MapShare.RootOverride = null;
                MapShare.Forget();
            }
            Console.WriteLine(s_fails == 0 ? "MAP LIST REMOTE STEPS PASS" : $"MAP LIST REMOTE STEPS FAIL ({s_fails})");
        }

        private static async Task StepPut(HttpClient http, Uri uri, byte[] bytes)
        {
            using var body = new ByteArrayContent(bytes);
            body.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/octet-stream");
            using HttpResponseMessage r = await http.PutAsync(uri, body);
            if (!r.IsSuccessStatusCode) throw new OnlineException("upload_refused", $"PUT {(int)r.StatusCode}: {(await r.Content.ReadAsStringAsync()).Trim()}");
        }

        public static void Run(string root)
        {
            s_fails = 0;
            string dir = Path.GetFullPath(Path.Combine(root, "maplist"));
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            Directory.CreateDirectory(dir);
            using var hub = new Hub(Path.Combine(dir, "hub"));
            Directory.CreateDirectory(hub.Dir);
            Console.WriteLine($"hub: {hub.Dll} on {hub.Uri}");
            if (!hub.Healthy())
            {
                Check(false, "the local hub started");
                hub.Dump();
                return;
            }
            try
            {
                Flow(dir, hub);
            }
            catch (Exception ex)
            {
                Check(false, $"the run threw {ex.GetType().Name}: {ex.Message}");
                Console.WriteLine(ex);
                hub.Dump();
            }
            finally
            {
                MapListLink.Configure(Path.Combine(dir, "none"), () => "", () => hub.Uri, "selftest");
                OnlineClient.MapBlocksReceived = null;
                MapShare.RootOverride = null;
                MapShare.Forget();
            }
            Console.WriteLine(s_fails == 0 ? "MAP LIST TEST PASS" : $"MAP LIST TEST FAIL ({s_fails})");
        }

        private static void Flow(string dir, Hub hub)
        {
            string maker = Path.Combine(dir, "maker"), player = Path.Combine(dir, "player");

            // ---- the maker publishes a packed map and uploads it (MapEditorScreen.Upload's path) ----
            Use(maker, "MAPMAKER", hub.Uri);
            TextureLibrary? tex = TextureLibrary.Load();
            (MapDocument doc, List<MeshImport.Piece> pieces) = MapPackTest.Map("List Test Keep");
            MapTexturePack.Source ground = MapPackTest.Picture(5, 256, 256), crate = MapPackTest.Picture(6, 64, 64);
            MapTexturePack.Register(ground);
            MapTexturePack.Register(crate);
            pieces[0].Image = ground.Key; pieces[0].Uv = MapPackTest.PlanarUv(pieces[0].Pos, 3);
            pieces[1].Image = crate.Key; pieces[1].Uv = MapPackTest.PlanarUv(pieces[1].Pos, 4);
            MapPublish.Result pub = MapPublish.Publish(doc, tex, Path.Combine(MapShare.Root!, "public"));
            byte[] map = File.ReadAllBytes(pub.Path), pack = File.ReadAllBytes(pub.PackPath ?? throw new InvalidOperationException("no pack"));
            string token = MapShare.Token(map), hash = MapTexturePack.Hash(pack);
            MapPublish.Info info = MapPublish.Load(pub.Path).Info;
            Console.WriteLine($"published {token} ({info.MapId} v{info.MapVersion}): {map.Length} + pack {pack.Length} bytes");
            var clock = Stopwatch.StartNew();
            MapUploadMsg up = Wait(MapListLink.RunAsync((c, s) => MapList.UploadAsync(c, s, token, map, hash, pack)));
            Console.WriteLine($"upload: {clock.ElapsedMilliseconds} ms (PC, loopback)");
            Check(up.Ticket.Length > 0 && up.PackTicket.Length > 0, "the editor's upload: the copy and its pack go up");
            Check(ErrorOf(() => Wait(MapListLink.RunAsync((c, s) => MapList.UploadAsync(c, s, token, map, hash, pack)))) == "already_listed",
                "the same copy again is refused");
            byte[] bad = (byte[])map.Clone();
            bad[bad.Length / 2] ^= 0x5A;
            Check(ErrorOf(() => Wait(MapListLink.RunAsync((c, s) => MapList.UploadAsync(c, s, MapShare.Token(bad), bad, hash, pack)))) == "upload_refused",
                "a copy changed after signing is refused");
            Check(ErrorOf(() => Wait(MapListLink.RunAsync((c, s) => MapList.UploadAsync(c, s, token[..^1] + (token[^1] == '0' ? '1' : '0'), map, hash, pack)))) == "upload_refused",
                "a copy under another token is refused");

            // ---- another device: the list, search, GET into received/ ----
            Use(player, "PLAYER", hub.Uri);
            MapBlocklist.Set(Array.Empty<string>());
            clock.Restart();
            MapListMsg list = Wait(MapListLink.RunAsync((c, _) => MapList.ListAsync(c, "", MapListRules.SortNew, 0)));
            long listMs = clock.ElapsedMilliseconds;
            MapListing? l = list.Maps.FirstOrDefault(m => m.Token == token);
            Check(l != null && l.Title == doc.Name && l.Pack == hash && l.Version == info.MapVersion && l.Uploader.Name.Length > 0 && !l.Own,
                $"the list shows the map with its card facts ({listMs} ms)");
            Check(l != null && l.Credits.SequenceEqual(info.Credits) && l.AllowRemix == info.AllowRemix && l.Rights == (info.Rights != null),
                "the listing's credits / remix / statement are the copy's own (signed public.json)");
            Check(Wait(MapListLink.RunAsync((c, _) => MapList.ListAsync(c, "keep", MapListRules.SortNew, 0))).Total == 1
                && Wait(MapListLink.RunAsync((c, _) => MapList.ListAsync(c, "nothing like it", MapListRules.SortNew, 0))).Total == 0, "search");
            clock.Restart();
            (byte[] got, byte[]? gotPack) = Wait(MapListLink.RunAsync((c, s) => MapList.DownloadAsync(c, s, token)));
            long getMs = clock.ElapsedMilliseconds;
            string? kept = MapShare.Store(got, token);
            string? packKept = MapShare.StorePack(gotPack ?? Array.Empty<byte>(), token);
            Console.WriteLine($"list {listMs} ms, download {getMs} ms, keep {clock.ElapsedMilliseconds - getMs} ms (PC, loopback)");
            MapShare.Register(force: true);
            Check(kept == token && packKept == hash && MapShare.HasAll(token)
                && Directory.GetFiles(MapShare.Received!, "*" + MapDocument.PublicExtension).Length == 1,
                "GET keeps the map and its pack in received/ (MapShare.Store / StorePack) and the lobby's list has it");

            // ---- L2: report, the owner's takedown, the takedown list on the device ----
            var pushed = new TaskCompletionSource<List<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
            OnlineClient.MapBlocksReceived = e =>
            {
                MapBlocklist.Set(e);
                pushed.TrySetResult(e);
            };
            OnlineIdentity hubId = OnlineIdentity.LoadOrCreate(Path.Combine(player, "profile"));
            OnlineClient session = Wait(OnlineClient.ConnectAsync(hub.Uri, hubId, "PLAYER", "selftest"));   // (the hub session, as ONLINE PLAY's)
            bool reported = Wait(MapListLink.RunAsync((c, _) => MapList.ReportAsync(c, MapListLink.Facts(token, "received") is var r
                ? Report(r, MapReportReason.Rights) : null!)));
            Check(reported, "REPORT from the map's card (MapListLink.Facts: token, map id, title, author, creator)");
            (int code, string text) = hub.Admin("reports");
            Check(code == 0 && text.Contains(info.MapId), "the owner's admin reports lists it");
            (code, text) = hub.Admin("takedown", token, "list test");
            Console.WriteLine("  " + text.Split('\n')[0].Trim());
            Check(code == 0, "admin takedown <token>");
            bool arrived = pushed.Task.Wait(30000);
            Check(arrived && MapBlocklist.Blocked(token) && MapBlocklist.Blocked(null, info.MapId) && MapBlocklist.Blocked(null, null, hash),
                "the takedown list reaches the device's hub session (ev_map_blocks: id, token, pack)");
            Wait(session.DisposeAsync().AsTask().ContinueWith(_ => 0));
            MapShare.Register(force: true);
            Check(MapShare.Get(token) == null, "the device leaves it out of the lobby's list");
            Check(MapShare.Store(got, token) == null, "the device refuses to receive it again");
            MapShare.FromReplay(new[] { new ReplayAttachment(token, got) });
            MapShare.Register(force: true);
            Check(MapShare.Get(token) == null, "and won't take it from a replay");
            Check(Wait(MapListLink.RunAsync((c, _) => MapList.ListAsync(c, "", MapListRules.SortNew, 0))).Maps.All(m => m.Token != token),
                "it's off the list");
            Check(ErrorOf(() => Wait(MapListLink.RunAsync((c, s) => MapList.DownloadAsync(c, s, token)))) == "not_found", "and can't be downloaded");
            Use(maker, "MAPMAKER", hub.Uri);
            Check(ErrorOf(() => Wait(MapListLink.RunAsync((c, s) => MapList.UploadAsync(c, s, token, map, hash, pack)))) is "map_blocked" or "upload_refused",
                "the maker can't upload it again");
            Check(hub.Healthy(2000), "the hub is still healthy");
        }

        private static MapReportReq Report(MapReportReq r, string reason)
        {
            r.Reason = reason;
            return r;
        }

        // -mmsurvey listremote file=<ws url>: times on a real hub (the test hub, never the live one: refused below). A packed
        // map is published under a new id and profile, uploaded, listed, searched and downloaded (best of 3 for list / GET),
        // then left on that hub's list so a device can GET it (its title and token are printed)
        public static void Remote(string root, string server)
        {
            s_fails = 0;
            var uri = new Uri(server);
            if (!RemoteAllowed(uri, server))
            {
                Check(false, "listremote is for the test hub (:8790) or a local hub (the live one only with MAPLIST_LIVE=1)");
                return;
            }
            string dir = Path.GetFullPath(Path.Combine(root, "maplistremote"));
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            try
            {
                Use(Path.Combine(dir, "maker"), "MAPTIMER", uri, RemoteApp);
                (MapDocument doc, List<MeshImport.Piece> pieces) = MapPackTest.Map("Map List Timing " + DateTime.UtcNow.ToString("MMdd HHmm"));
                doc.MapId = Guid.NewGuid().ToString("N");
                MapTexturePack.Source ground = MapPackTest.Picture(5, 256, 256), crate = MapPackTest.Picture(6, 64, 64);
                MapTexturePack.Register(ground);
                MapTexturePack.Register(crate);
                pieces[0].Image = ground.Key; pieces[0].Uv = MapPackTest.PlanarUv(pieces[0].Pos, 3);
                pieces[1].Image = crate.Key; pieces[1].Uv = MapPackTest.PlanarUv(pieces[1].Pos, 4);
                MapPublish.Result pub = MapPublish.Publish(doc, TextureLibrary.Load(), Path.Combine(MapShare.Root!, "public"));
                byte[] map = File.ReadAllBytes(pub.Path), pack = File.ReadAllBytes(pub.PackPath!);
                string token = MapShare.Token(map), hash = MapTexturePack.Hash(pack);
                var clock = Stopwatch.StartNew();
                Wait(MapListLink.RunAsync((c, s) => MapList.UploadAsync(c, s, token, map, hash, pack)));
                long upMs = clock.ElapsedMilliseconds;
                Use(Path.Combine(dir, "player"), "MAPTIMER2", uri, RemoteApp);
                long listMs = long.MaxValue, getMs = long.MaxValue, connMs = long.MaxValue;
                MapListMsg? list = null;
                for (int i = 0; i < 3; i++)
                {
                    clock.Restart();
                    Wait(MapListLink.RunAsync((c, _) => Task.FromResult(0)));
                    connMs = Math.Min(connMs, clock.ElapsedMilliseconds);
                    clock.Restart();
                    list = Wait(MapListLink.RunAsync((c, _) => MapList.ListAsync(c, "", MapListRules.SortNew, 0)));
                    listMs = Math.Min(listMs, clock.ElapsedMilliseconds);
                    clock.Restart();
                    Wait(MapListLink.RunAsync((c, s) => MapList.DownloadAsync(c, s, token)));
                    getMs = Math.Min(getMs, clock.ElapsedMilliseconds);
                }
                Check(list!.Maps.Any(m => m.Token == token), "the uploaded map is on the hub's list");
                Console.WriteLine($"listremote {uri.Host}:{uri.Port}: upload {map.Length / 1024} + {pack.Length / 1024} KB {upMs} ms; "
                    + $"connect {connMs} ms; list page {listMs} ms; GET {getMs} ms (each incl. its own connection; best of 3; PC)");
                Console.WriteLine($"left on the list for a device to GET: \"{doc.Name}\" {token}");
            }
            catch (Exception ex) when (ex is OnlineException or IOException or HttpRequestException or OperationCanceledException
                or System.Net.WebSockets.WebSocketException)
            {
                Check(false, $"listremote: {ex.GetType().Name}: {ex.Message}");
            }
            finally
            {
                MapShare.RootOverride = null;
                MapShare.Forget();
            }
            Console.WriteLine(s_fails == 0 ? "MAP LIST REMOTE PASS" : $"MAP LIST REMOTE FAIL ({s_fails})");
        }

        // ---- hostile uploads ----

        public static void Fuzz(string root, int cases)
        {
            s_fails = 0;
            string dir = Path.GetFullPath(Path.Combine(root, "maplistfuzz"));
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            Directory.CreateDirectory(dir);
            using var hub = new Hub(Path.Combine(dir, "hub"));
            Directory.CreateDirectory(hub.Dir);
            if (!hub.Healthy())
            {
                Check(false, "the local hub started");
                hub.Dump();
                return;
            }
            try
            {
                string device = Path.Combine(dir, "maker");
                MapShare.RootOverride = Path.Combine(device, "mapmaker");
                MapShare.Forget();
                (MapDocument doc, _) = MapPackTest.Map("Fuzz Base");
                MapPublish.Result pub = MapPublish.Publish(doc, TextureLibrary.Load(), Path.Combine(MapShare.Root!, "public"));
                byte[] good = File.ReadAllBytes(pub.Path);
                var rng = new Random(1128);
                var codes = new Dictionary<string, int>();
                int escaped = 0;
                OnlineClient? c = null;
                for (int i = 0; i < cases; i++)
                {
                    if (i % (MapListRules.UploadsPerDay - 1) == 0)
                    {
                        if (c != null) Wait(c.DisposeAsync().AsTask().ContinueWith(_ => 0));
                        c = Wait(OnlineClient.ConnectAsync(hub.Uri, OnlineIdentity.Create(), "FUZZ" + i, "selftest", default, null, mapsOnly: true));
                    }
                    byte[] bad = Mutate(good, rng, i);
                    string why;
                    try
                    {
                        Wait(MapList.UploadAsync(c!, hub.Uri, MapShare.Token(bad), bad, null, null));
                        why = "LISTED";
                        escaped++;
                        Console.WriteLine($"  FAIL case {i} ({Kind(i)}) was listed");
                    }
                    catch (OnlineException ex) { why = ex.Code; }
                    catch (HttpRequestException ex) { why = "http " + ex.Message; }
                    codes[why] = codes.GetValueOrDefault(why) + 1;
                }
                if (c != null) Wait(c.DisposeAsync().AsTask().ContinueWith(_ => 0));
                Console.WriteLine("  refusals: " + string.Join(", ", codes.OrderByDescending(k => k.Value).Select(k => $"{k.Key} {k.Value}")));
                Check(escaped == 0, $"{cases} hostile uploads: none listed");
                Check(!codes.Keys.Any(k => k.StartsWith("http") || k == "slow_down"), "each one refused by the checks (no server error, no rate limit)");
                OnlineClient last = Wait(OnlineClient.ConnectAsync(hub.Uri, OnlineIdentity.Create(), "AFTER", "selftest", default, null, mapsOnly: true));
                Check(Wait(MapList.ListAsync(last, "", MapListRules.SortNew, 0)).Total == 0 && hub.Healthy(2000), "nothing on the list, the hub healthy");
                lock (hub.Out) Check(!hub.Out.Any(l => l.Contains("Unhandled") || l.Contains("fail:")), "no unhandled errors in the hub's log");
            }
            catch (Exception ex)
            {
                Check(false, $"the fuzz threw {ex.GetType().Name}: {ex.Message}");
                hub.Dump();
            }
            finally
            {
                MapShare.RootOverride = null;
                MapShare.Forget();
            }
            Console.WriteLine(s_fails == 0 ? "MAP LIST FUZZ PASS" : $"MAP LIST FUZZ FAIL ({s_fails})");
        }

        private static string Kind(int i) => (i % 6) switch { 0 => "flip", 1 => "cut", 2 => "entry added", 3 => "entry renamed", 4 => "entry swapped", _ => "garbage" };

        private static byte[] Mutate(byte[] good, Random rng, int i)
        {
            byte[] b = (byte[])good.Clone();
            switch (i % 6)
            {
            case 0:
                for (int k = 0, n = 1 + rng.Next(8); k < n; k++) b[rng.Next(b.Length)] ^= (byte)(1 + rng.Next(255));
                return b;
            case 1:
                return b[..rng.Next(1, b.Length)];
            case 5:
                byte[] g = new byte[rng.Next(1, 1 << 16)];
                rng.NextBytes(g);
                return g;
            }
            // re-zip with a change to the entries (the signature then can't hold)
            var entries = new List<(string Name, byte[] Data)>();
            using (var zin = new ZipArchive(new MemoryStream(good), ZipArchiveMode.Read))
            {
                foreach (ZipArchiveEntry e in zin.Entries)
                {
                    using var s = e.Open();
                    var ms = new MemoryStream();
                    s.CopyTo(ms);
                    entries.Add((e.FullName, ms.ToArray()));
                }
            }
            if (i % 6 == 2) entries.Add(("../evil.txt", new byte[rng.Next(1, 4096)]));
            else if (i % 6 == 3) entries[rng.Next(entries.Count)] = ("renamed.bin", entries[0].Data);
            else
            {
                int a = rng.Next(entries.Count), c = rng.Next(entries.Count);
                (entries[a], entries[c]) = ((entries[a].Name, entries[c].Data), (entries[c].Name, entries[a].Data));
                if (a == c) entries[a] = (entries[a].Name, entries[a].Data.Concat(new byte[] { 1 }).ToArray());
            }
            var output = new MemoryStream();
            using (var zout = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach ((string name, byte[] data) in entries)
                {
                    using Stream s = zout.CreateEntry(name).Open();
                    s.Write(data);
                }
            }
            return output.ToArray();
        }
    }
}
