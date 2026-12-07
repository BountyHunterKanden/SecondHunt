using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using MphRecomp.Online;

namespace SecondHunt.Server
{
    // 0.13.0: the map list we host and map reports (HubMaps.cs; docs/MAP_EDITOR.md 9.3 L1 + L2). Signed test copies are made
    // here as the editor's PUBLISH makes them (public.json + entries + signature.json over MapCopyCheck.Message); the game's
    // own copies are checked against the same server by MphRead.Tools -mmsurvey listflow.
    public static partial class SelfTest
    {
        // a signed public copy (no room in it: the server never builds one)
        internal static byte[] TestCopy(ECDsa key, string mapId, int version, string title, string? pack = null, List<string>? credits = null,
            bool remix = false, bool rights = false, string? creator = null, bool tamper = false, string author = "Tester")
        {
            byte[] spki = key.ExportSubjectPublicKeyInfo();
            var info = new Dictionary<string, object?>
            {
                ["Format"] = 1, ["Kind"] = "map", ["MapId"] = mapId, ["MapVersion"] = version, ["Creator"] = creator ?? MapCopyCheck.KeyId(spki),
                ["AllowRemix"] = remix, ["Credits"] = credits ?? new List<string> { "Made by " + author },
                ["Settings"] = new Dictionary<string, object?> { ["Name"] = title, ["Author"] = author, ["Version"] = 21, ["Modes"] = new[] { "Battle" } },
            };
            if (pack != null) info["Pack"] = pack;
            if (rights)
            {
                info["Rights"] = "I made this or have permission";
                info["RightsSource"] = "my own work";
                info["Licence"] = new List<string> { "CC BY 4.0" };
            }
            var entries = new List<(string Name, byte[] Data)>
            {
                ("public.json", JsonSerializer.SerializeToUtf8Bytes(info)),
                ("faces.bin", RandomNumberGenerator.GetBytes(64)),
                ("collision.bin", RandomNumberGenerator.GetBytes(32)),
            };
            var sig = new MapCopyCheck.SignatureFile
            {
                Key = Convert.ToBase64String(spki),
                Value = Convert.ToBase64String(key.SignData(MapCopyCheck.Message(entries), HashAlgorithmName.SHA256)),
                Entries = entries.Select(e => e.Name).ToList(),
            };
            if (tamper) entries[1] = ("faces.bin", RandomNumberGenerator.GetBytes(64)); // (changed after signing)
            var ms = new MemoryStream();
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach ((string name, byte[] data) in entries.Append(("signature.json", JsonSerializer.SerializeToUtf8Bytes(sig))))
                {
                    using Stream s = zip.CreateEntry(name).Open();
                    s.Write(data);
                }
            }
            return ms.ToArray();
        }

        internal static byte[] TestPack(int seed) => MapCopyCheck.PackMagic.Concat(new byte[] { 1, 0, 0, 0 }).Concat(Encoding.ASCII.GetBytes($"pack {seed} "))
            .Concat(RandomNumberGenerator.GetBytes(256)).ToArray();

        private static async Task<string?> UploadError(OnlineClient c, Uri uri, byte[] map, byte[]? pack = null, string? token = null)
            => await ErrorOf(() => MapList.UploadAsync(c, uri, token ?? MapCopyCheck.Token(map), map, pack == null ? null : MapCopyCheck.PackHash(pack), pack));

        private static async Task MapListTests(string dir)
        {
            string db = Path.Combine(dir, "maps.db");
            (WebApplication app, Uri uri) = await Start(db);
            Hub hub = app.Services.GetRequiredService<Hub>();
            Check(hub.MapDir == MapTakedown.MapsPath(db) && Directory.Exists(Path.Combine(hub.MapDir, "packs")), "maps: the folder sits beside the database");

            using ECDsa keyA = ECDsa.Create(ECCurve.NamedCurves.nistP256), keyB = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            OnlineClient a = await Connect(uri, OnlineIdentity.Create(), "MapMaker");
            OnlineClient b = await Connect(uri, OnlineIdentity.Create(), "MapPlayer");
            Check(MapList.Supported(a), $"maps: the server says it has the list ({a.ServerVersion})");

            // ---- L1: upload, list, download ----
            byte[] pack1 = TestPack(1);
            byte[] castle = TestCopy(keyA, "castle-1", 1, "Castle Keep", MapCopyCheck.PackHash(pack1));
            MapUploadMsg up = await MapList.UploadAsync(a, uri, MapCopyCheck.Token(castle), castle, MapCopyCheck.PackHash(pack1), pack1);
            Check(up.Ticket.Length > 0 && up.PackTicket.Length > 0, "maps: an upload gets a ticket for the copy and its pack");
            MapListMsg list = await MapList.ListAsync(b, "", MapListRules.SortNew, 0);
            MapListing? l = list.Maps.FirstOrDefault();
            Check(list.Total == 1 && l != null && l.Title == "Castle Keep" && l.Author == "Tester" && l.Uploader.Code == a.Me.Code && l.Pack == MapCopyCheck.PackHash(pack1)
                && l.Version == 1 && !l.Own && l.Bytes == castle.Length && l.PackBytes == pack1.Length,
                $"maps: the list shows the copy's own card and its uploader ({list.Total}, {l?.Title}, {l?.Uploader.Name})");
            byte[] plain = TestCopy(keyB, "plain-room", 1, "Plain Room 50% off");
            Check(await UploadError(b, uri, plain) == null, "maps: a map without a pack lists at once");
            Check((await MapList.ListAsync(a, "plain 50%", MapListRules.SortNew, 0)).Maps.Select(m => m.MapId).SequenceEqual(new[] { "plain-room" })
                && (await MapList.ListAsync(a, "castle keep", MapListRules.SortNew, 0)).Total == 1
                && (await MapList.ListAsync(a, "nothing-like-it", MapListRules.SortNew, 0)).Total == 0,
                "maps: search finds every word in the title, author or map id (LIKE's own characters escaped)");
            Check((await MapList.ListAsync(b, "", MapListRules.SortNew, 0, mine: true)).Maps.All(m => m.Own && m.MapId == "plain-room"), "maps: MINE lists only the viewer's");
            (byte[] gotMap, byte[]? gotPack) = await MapList.DownloadAsync(b, uri, MapCopyCheck.Token(castle));
            Check(gotMap.SequenceEqual(castle) && gotPack != null && gotPack.SequenceEqual(pack1), "maps: a download brings the copy and its pack, byte for byte");
            Check((await MapList.ListAsync(b, "", MapListRules.SortTop, 0)).Maps[0].Downloads == 1, "maps: downloads are counted (TOP sorts by them)");
            Check(await ErrorOf(() => MapList.DownloadAsync(b, uri, "SHMAP_000000000000")) == "not_found", "maps: a map not on the list can't be fetched");

            // ---- L1: the automatic refusals ----
            Check(await UploadError(a, uri, castle) == "already_listed", "maps: the same copy again is refused");
            Check((await UploadError(a, uri, TestCopy(keyA, "tamper", 1, "Tampered", tamper: true))) == "upload_refused",
                "maps: a copy changed after signing is refused");
            Check(await UploadError(a, uri, TestCopy(keyA, "liar", 1, "Liar", creator: "0000000000000000")) == "upload_refused",
                "maps: a creator id that isn't the signing key's is refused");
            Check(await UploadError(b, uri, TestCopy(keyB, "castle-1", 2, "Stolen Castle")) == "upload_refused",
                "maps: another creator's map id is refused (a newer version comes only from the same key)");
            Check(await UploadError(a, uri, TestCopy(keyA, "castle-1", 1, "Castle Keep again")) == "upload_refused",
                "maps: the same version again (new bytes) is refused");
            Check(await UploadError(a, uri, TestCopy(keyA, "quake", 1, "Slipgate", credits: new() { "Imported: e1m1.bsp (the Slipgate Complex by id Software)" }, rights: true))
                == "upload_refused", "maps: id's own level from a .bsp is refused (9.2 H by name)");
            Check(await UploadError(a, uri, TestCopy(keyA, "quake2", 1, "Gpl map", credits: new() { "Imported: e1m1.map" }, rights: true, remix: false)) == "upload_refused"
                && await UploadError(a, uri, TestCopy(keyA, "quake3", 1, "Gpl map remix", credits: new() { "Imported: e1m1.map" }, rights: true, remix: true)) == null,
                "maps: id's GPL .map source lists only with remix on");
            Check(await UploadError(a, uri, TestCopy(keyA, "imports", 1, "No statement", credits: new() { "Imported: castle.glb (c) Jane" })) == "upload_refused",
                "maps: imported geometry with no maker's statement is refused");
            byte[] wrongPack = TestPack(2);
            byte[] packed = TestCopy(keyA, "packed", 1, "Packed", MapCopyCheck.PackHash(pack1));
            Check(await ErrorOf(() => MapList.UploadAsync(a, uri, MapCopyCheck.Token(packed), packed, MapCopyCheck.PackHash(wrongPack), wrongPack)) == "upload_refused",
                "maps: a copy that names another pack than announced is refused");
            byte[] big = new byte[(int)MapListRules.MaxMapBytes + 1];
            Check(await ErrorOf(() => a.RequestAsync<MapUploadMsg>(new MapUploadReq { Token = "SHMAP_0123456789AB", Bytes = big.Length })) == "too_big",
                "maps: a copy over the cap is refused before it is sent");
            Check(await ErrorOf(() => a.RequestAsync<MapUploadMsg>(new MapUploadReq { Token = "../../etc/passwd", Bytes = 10 })) == "bad_request",
                "maps: a token that isn't one is refused (no paths)");
            using (var http = new HttpClient())
            {
                var raw = new UriBuilder(uri) { Scheme = "http", Path = "/v1/maps/SHMAP_0123456789AB", Query = "t=nope" }.Uri;
                Check((int)(await http.PutAsync(raw, new ByteArrayContent(castle))).StatusCode == 403, "maps: a PUT without a good ticket is refused");
            }
            // hostile files: not a zip, a zip bomb's sizes, garbage json (each a 400, the server keeps going)
            foreach ((string what, byte[] file) in new[] { ("not a zip", RandomNumberGenerator.GetBytes(4096)), ("an empty file", new byte[1]),
                ("a zip with no public.json", Zip(("readme.txt", new byte[10]))), ("garbage json", Zip(("public.json", "{{{"u8.ToArray()), ("signature.json", "[]"u8.ToArray()))) })
            {
                Check(await UploadError(b, uri, file) == "upload_refused", $"maps: hostile upload refused: {what}");
            }

            // ---- L2: report and takedown ----
            OnlineClient.MapBlocksReceived = null;
            Check(await ErrorOf(() => MapList.ReportAsync(b, new MapReportReq { Token = MapCopyCheck.Token(castle), Reason = "nope" })) == "bad_reason",
                "maps: a report needs a reason");
            Check(await MapList.ReportAsync(b, new MapReportReq { Token = MapCopyCheck.Token(castle), MapId = "castle-1", Title = "Castle Keep", Where = "list",
                Reason = MapReportReason.Rights }), "maps: a report on a listed map is kept");
            Check(!await MapList.ReportAsync(b, new MapReportReq { Token = MapCopyCheck.Token(castle), MapId = "castle-1", Reason = MapReportReason.Rights }),
                "maps: the same report again today isn't kept twice");
            Check(await MapList.ReportAsync(b, new MapReportReq { MapId = "never-listed", Title = "A host's map", Where = "lobby", Reason = MapReportReason.Offensive }),
                "maps: a map that was never on the list (a host's, a replay's) is reported by its map id");
            Store.ReportRow? rep;
            using (var store = new Store(db))
            {
                rep = store.Reports(false).FirstOrDefault(r => r.Target == Store.MapTarget("castle-1"));
            }
            Check(rep != null && rep.Reporter == b.Me.Code && rep.Evidence?.Contains(a.Me.Code) == true && rep.Evidence.Contains(MapCopyCheck.Token(castle)),
                "maps: the report is tied to the reporter and names the map's uploader and token (admin show)");
            var adminOut = new StringWriter();
            int rc = SecondHunt.Server.Admin.Run(new[] { "--db", db, "maps" }, adminOut);
            Check(rc == 0 && adminOut.ToString().Contains("castle-1") && adminOut.ToString().Contains("OPEN REPORT"), "maps: admin maps lists the map with its open report");

            var pushed = new TaskCompletionSource<List<string>>(TaskCreationOptions.RunContinuationsAsynchronously);
            OnlineClient.MapBlocksReceived = e => pushed.TrySetResult(e);
            adminOut = new StringWriter();
            rc = SecondHunt.Server.Admin.Run(new[] { "--db", db, "takedown", rep!.Id.ToString(), "rights", "notice" }, adminOut);
            string blocked = File.ReadAllText(SecondHunt.Server.Admin.BlockedMapsPath(db));
            Check(rc == 0 && blocked.Contains("castle-1") && blocked.Contains(MapCopyCheck.Token(castle)) && blocked.Contains(MapCopyCheck.PackHash(pack1)),
                $"maps: takedown puts the map id, its token and its pack hash on the takedown list ({adminOut.ToString().Split('\n')[0].Trim()})");
            Check(!File.Exists(Hub.MapPath(hub.MapDir, MapCopyCheck.Token(castle))) && !File.Exists(Hub.PackPath(hub.MapDir, MapCopyCheck.PackHash(pack1))),
                "maps: takedown deletes the copy and its pack from the server");
            File.SetLastWriteTimeUtc(SecondHunt.Server.Admin.BlockedMapsPath(db), DateTime.UtcNow.AddSeconds(5));
            hub.MapTickNow();
            List<string>? got = await Task.WhenAny(pushed.Task, Task.Delay(3000)) == pushed.Task ? pushed.Task.Result : null;
            Check(got != null && got.Contains("castle-1") && got.Contains(MapCopyCheck.PackHash(pack1)) && b.BlockedMaps?.Contains("castle-1") == true,
                "maps: the takedown list reaches apps online at once (ev_map_blocks)");
            Check((await MapList.ListAsync(b, "", MapListRules.SortNew, 0)).Maps.All(m => m.MapId != "castle-1"), "maps: a map taken down is off the list");
            Check(await ErrorOf(() => MapList.DownloadAsync(b, uri, MapCopyCheck.Token(castle))) == "not_found", "maps: and can't be fetched");
            Check(await UploadError(a, uri, TestCopy(keyA, "castle-1", 3, "Castle Keep 2")) == "upload_refused", "maps: a new version of a map taken down is refused");
            Check(await UploadError(a, uri, TestCopy(keyA, "other-id", 1, "Same pack", MapCopyCheck.PackHash(pack1)), pack1) == Hub.MapBlockedCode,
                "maps: its pack is refused on another map id");
            string? hostBlocked = await ErrorOf(() => b.RequestAsync<GameMsg>(new HostGameReq { Info = MapInfo(MapCopyCheck.Token(castle)) }));
            Check(hostBlocked == Hub.MapBlockedCode, "maps: a lobby on its token is refused (9.2 D)");
            using (var store = new Store(db))
            {
                Check(store.Report(rep.Id)?.Handled == true && store.TakedownsOf(a.Me.Code) == 1, "maps: takedown resolves its reports and counts against the uploader");
            }
            OnlineClient c = await Connect(uri, OnlineIdentity.Create(), "MapLate");
            Check(c.BlockedMaps?.Contains(MapCopyCheck.Token(castle)) == true, "maps: a later login gets it in the welcome");

            // a hand-made block-map takes a listed map off the list too (the hub's tick)
            Check(SecondHunt.Server.Admin.Run(new[] { "--db", db, "block-map", "plain-room" }, new StringWriter()) == 0, "maps: block-map by map id");
            File.SetLastWriteTimeUtc(SecondHunt.Server.Admin.BlockedMapsPath(db), DateTime.UtcNow.AddSeconds(10));
            hub.MapTickNow();
            Check((await MapList.ListAsync(c, "", MapListRules.SortNew, 0)).Maps.All(m => m.MapId != "plain-room")
                && !File.Exists(Hub.MapPath(hub.MapDir, MapCopyCheck.Token(plain))), "maps: a hand-made block-map takes it off the list and deletes the file");

            // repeat uploader: TakedownsToRefuse maps taken down = no more uploads
            // (a fresh profile: a has used today's uploads)
            OnlineClient rep2 = await Connect(uri, OnlineIdentity.Create(), "MapRepeat");
            using ECDsa keyR = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            for (int i = 0; i < MapListRules.TakedownsToRefuse; i++)
            {
                byte[] m = TestCopy(keyR, $"repeat-{i}", 1, $"Repeat {i}");
                Check(await UploadError(rep2, uri, m) == null, $"maps: upload {i} lists");
                SecondHunt.Server.Admin.Run(new[] { "--db", db, "takedown", MapCopyCheck.Token(m) }, new StringWriter());
            }
            Check(await UploadError(rep2, uri, TestCopy(keyR, "repeat-last", 1, "One more")) == "upload_refused",
                $"maps: an uploader with {MapListRules.TakedownsToRefuse} maps taken down can't upload more");
            OnlineClient.MapBlocksReceived = null;

            // unlist own, the daily limit, a side connection
            byte[] mine = TestCopy(keyB, "mine-1", 1, "Mine");
            Check(await UploadError(c, uri, mine) == null && await MapList.UnlistAsync(c, MapCopyCheck.Token(mine))
                && !await MapList.UnlistAsync(b, MapCopyCheck.Token(castle)), "maps: an uploader takes their own map off the list (only their own)");
            OnlineClient side = await OnlineClient.ConnectAsync(uri, OnlineIdentity.Create(), "MapSide", "selftest", default, "", mapsOnly: true);
            Check(await ErrorOf(() => side.RequestAsync<RosterMsg>(new RosterReq())) == "maps_only"
                && (await MapList.ListAsync(side, "", MapListRules.SortNew, 0)).Maps != null, "maps: a map list connection only uses the map list");
            for (int i = 0; i < MapListRules.UploadsPerDay; i++) await UploadError(side, uri, TestCopy(keyB, $"day-{i}", 1, $"Day {i}"));
            Check(await UploadError(side, uri, TestCopy(keyB, "day-over", 1, "Over")) == "slow_down", $"maps: {MapListRules.UploadsPerDay} uploads a day per profile");
            await side.DisposeAsync();

            // delete_profile takes the profile's maps off the list (PRIVACY_NOTICE: "until you delete your profile")
            OnlineClient gone = await Connect(uri, OnlineIdentity.Create(), "MapGone");
            using ECDsa keyG = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            byte[] goneMap = TestCopy(keyG, "gone-1", 1, "Gone Keep");
            bool upGone = await UploadError(gone, uri, goneMap) == null;
            await gone.RequestAsync<OkMsg>(new DeleteProfileReq());
            await gone.DisposeAsync();
            Check(upGone && (await MapList.ListAsync(c, "gone keep", MapListRules.SortNew, 0)).Total == 0
                && await ErrorOf(() => MapList.DownloadAsync(c, uri, MapCopyCheck.Token(goneMap))) == "not_found",
                "maps: delete_profile takes the profile's maps off the list");
            await a.DisposeAsync();
            await b.DisposeAsync();
            await c.DisposeAsync();
            await rep2.DisposeAsync();
            await app.StopAsync();
        }

        private static byte[] Zip(params (string Name, byte[] Data)[] entries)
        {
            var ms = new MemoryStream();
            using (var zip = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach ((string name, byte[] data) in entries)
                {
                    using Stream s = zip.CreateEntry(name).Open();
                    s.Write(data);
                }
            }
            return ms.ToArray();
        }
    }
}
