using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using MphRecomp.Online;

namespace SecondHunt.Server
{
    // The map list we host (server 0.13.0; docs/MAP_EDITOR.md 9.3 L1 + L2; the protocol: Core Online/MapList.cs). Players'
    // public copies and texture packs wait in the maps folder beside the database (maps/<token>.shmap,
    // maps/packs/<sha256>.shpack) for anyone to find and download in the game. Uploads are open to any online profile
    // (owner 2026-11-28: no per-map approval, the takedown process instead), with the automatic refusals the plan names:
    //  - size: a copy at most MapListRules.MaxMapBytes, a pack MaxPackBytes; the folder at most MapCapBytes (--map-cap-mb)
    //  - the copy is what the game would take: its token is its hash, its creator's signature holds, its creator id is the
    //    signing key's (MapCopyCheck), a newer version of a map id comes only from the same creator key
    //  - nothing on the takedown list (its map id, token or pack hash: HubMapBlocks.cs)
    //  - id Software's own levels by name (MapIdLevels on the credit lines, as the editor's PUBLISH refuses them)
    //  - rate: UploadsPerDay per profile, MapsEach listed per profile; a profile with TakedownsToRefuse maps taken down can't
    //    upload any more (repeat uploader). A ban (key + device) ends the uploads with the profile
    // Takedown (9.3 L2): `secondhunt-admin takedown <report id|token|map id> [note]` (MapTakedown below): off the list, files
    // deleted, the map id, every token and the pack hash on the takedown list; the running hub sees the list change within
    // 20 s, pushes it to every app online (ev_map_blocks) and takes off the list any map it names (a hand-made block-map too).
    public sealed partial class Hub
    {
        private sealed record MapTicket(string Token, string Code, string Kind, DateTime Until);

        private const string PutMapKind = "put", PutPackKind = "putpack", GetMapKind = "get", GetPackKind = "getpack";
        private const int MapTicketsEach = 8;

        private readonly ConcurrentDictionary<string, MapTicket> _mapTickets = new();
        private Timer? _mapTimer;
        private string _mapDir = "";
        private int _mapBlockChanges, _mapBlockSeen = -1;
        private long _mapPurgeAt;

        public long MapCapBytes { get; set; } = 4096L << 20;

        // the maps folder (set at start; "" = no map list: every request refused)
        public string MapDir
        {
            get => _mapDir;
            set
            {
                _mapDir = value;
                _mapTimer?.Dispose();
                _mapTimer = null;
                if (value.Length == 0) return;
                Directory.CreateDirectory(Path.Combine(value, "packs"));
                _mapTimer = new Timer(_ => MapTickSafe(), null, TimeSpan.Zero, TimeSpan.FromSeconds(20));
            }
        }

        public static string MapPath(string dir, string token) => Path.Combine(dir, token + ".shmap");
        public static string PackPath(string dir, string pack) => Path.Combine(dir, "packs", pack + ".shpack");

        private void RequireMaps()
        {
            if (_mapDir.Length == 0) throw new OnlineException("no_maps", "this server has no map list");
        }

        // (Handle's map requests)
        private OnlineMsg HandleMap(string me, OnlineMsg msg) => msg switch
        {
            MapUploadReq r => MapUpload(me, r),
            MapListReq r => MapListPage(me, r),
            MapFetchReq r => MapFetch(me, r.Token),
            MapUnlistReq r => MapUnlist(me, r.Token),
            MapReportReq r => MapReport(me, r),
            _ => throw new OnlineException("unknown", $"not a request: {msg.GetType().Name}"),
        };

        public static bool IsMapRequest(OnlineMsg msg) => msg is MapUploadReq or MapListReq or MapFetchReq or MapUnlistReq or MapReportReq;

        private static bool IsTokenName(string? token) => token != null && MapBlockNames.Normal(token) == token && token.Length == MapBlockNames.TokenPrefix.Length + 12
            && MapBlockNames.IsToken(token);

        // any of these names on the takedown list
        private bool MapBlocked(params string?[] names)
        {
            RefreshMapBlocks();
            lock (_mapBlockLock)
            {
                return names.Any(n => MapBlockNames.Normal(n) is string e && _mapBlocks.Contains(e));
            }
        }

        private MapUploadMsg MapUpload(string me, MapUploadReq r)
        {
            RequireMaps();
            if (!IsTokenName(r.Token)) throw new OnlineException("bad_request", "not a map token");
            if (r.Bytes <= 0 || r.Bytes > MapListRules.MaxMapBytes) throw new OnlineException("too_big", $"a map on the list is at most {MapListRules.MaxMapBytes >> 20} MB");
            if (r.Pack != null && (!MapCopyCheck.IsPackHash(r.Pack) || r.PackBytes <= 0 || r.PackBytes > MapListRules.MaxPackBytes))
            {
                throw new OnlineException("too_big", $"a texture pack on the list is at most {MapListRules.MaxPackBytes >> 20} MB");
            }
            if (MapBlocked(r.Token, r.Pack)) throw new OnlineException(MapBlockedCode, "this map was taken down after a report");
            if (_store.Map(r.Token) is { State: Store.MapListed }) throw new OnlineException("already_listed", "this copy of the map is on the list already");
            if (_store.TakedownsOf(me) >= MapListRules.TakedownsToRefuse)
            {
                throw new OnlineException("upload_refused", "maps you uploaded were taken down after reports: you can't upload more");
            }
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            if (_store.MapUploadsSince(me, now - 86400) >= MapListRules.UploadsPerDay)
            {
                throw new OnlineException("slow_down", "you've uploaded a lot of maps today: try again tomorrow");
            }
            if (_store.MapsListedBy(me) >= MapListRules.MapsEach)
            {
                throw new OnlineException("too_many", $"you have {MapListRules.MapsEach} maps on the list: take one off first");
            }
            bool packHere = r.Pack != null && File.Exists(PackPath(_mapDir, r.Pack));
            if (_store.MapBytes() + r.Bytes + (packHere ? 0 : r.PackBytes) > MapCapBytes)
            {
                throw new OnlineException("server_full", "the map list is full right now: try again later");
            }
            _store.AddMapUpload(r.Token, me, r.Bytes, r.Pack, r.Pack == null ? 0 : r.PackBytes);
            return new MapUploadMsg
            {
                Token = r.Token,
                Ticket = NewMapTicket(r.Token, me, PutMapKind),
                PackTicket = r.Pack != null && !packHere ? NewMapTicket(r.Token, me, PutPackKind) : "",
            };
        }

        private string NewMapTicket(string token, string code, string kind)
        {
            string t = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
            _mapTickets[t] = new MapTicket(token, code, kind, DateTime.UtcNow + TicketLife);
            return t;
        }

        private MapTicket? TakeMapTicket(string token, string? ticket, string kind)
        {
            if (string.IsNullOrEmpty(ticket) || !_mapTickets.TryRemove(ticket, out MapTicket? t)) return null;
            return t.Token == token && t.Kind == kind && t.Until > DateTime.UtcNow ? t : null;
        }

        private static async Task<byte[]?> ReadBody(Stream body, long most, CancellationToken ct)
        {
            var bytes = new MemoryStream();
            byte[] buffer = new byte[1 << 16];
            int n;
            while ((n = await body.ReadAsync(buffer, ct)) > 0)
            {
                bytes.Write(buffer, 0, n);
                if (bytes.Length > most) return null;
            }
            return bytes.ToArray();
        }

        // PUT /v1/maps/{token}?t=: the uploader's copy, checked as the game checks it, then by the list's own rules. A refusal
        // is a 400 with the reason as text (the editor shows it)
        public async Task<(int Status, string Text)> PutMap(string token, string? ticket, Stream body, CancellationToken ct)
        {
            if (_mapDir.Length == 0) return (StatusCodes.Status404NotFound, "");
            if (TakeMapTicket(token, ticket, PutMapKind) is not MapTicket t || _store.Map(token) is not { State: Store.MapAnnounced } row || row.Uploader != t.Code)
            {
                return (StatusCodes.Status403Forbidden, "the upload ticket isn't good (try again)");
            }
            byte[]? bytes;
            try
            {
                bytes = await ReadBody(body, row.WantBytes, ct);
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or BadHttpRequestException)
            {
                _store.DeleteMap(token);
                return (StatusCodes.Status500InternalServerError, "");
            }
            string? why = bytes == null ? "the file is bigger than it said" : bytes.Length != row.WantBytes ? "the file is smaller than it said" : null;
            MapCopyCheck.Facts? f = null;
            if (why == null)
            {
                try
                {
                    f = MapCopyCheck.Check(bytes!);
                }
                catch (InvalidDataException ex)
                {
                    why = "the file didn't pass the checks: " + ex.Message;
                }
            }
            why ??= MapRefusal(f!, token, row);
            if (why != null)
            {
                _store.DeleteMap(token);
                Console.WriteLine($"maps: upload {token} from {t.Code} refused ({why})");
                return (StatusCodes.Status400BadRequest, why);
            }
            string path = MapPath(_mapDir, token);
            try
            {
                await File.WriteAllBytesAsync(path + ".part", bytes!, ct);
                File.Move(path + ".part", path, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
            {
                TryDelete(path + ".part");
                _store.DeleteMap(token);
                return (StatusCodes.Status500InternalServerError, "");
            }
            bool packIn = f!.Pack == null || File.Exists(PackPath(_mapDir, f.Pack));
            _store.SetMapFacts(token, f, CardJson(f), bytes!.Length, listed: packIn);
            if (packIn)
            {
                if (f.Pack != null) _store.SetMapListed(token, new FileInfo(PackPath(_mapDir, f.Pack)).Length);
                Listed(token);
            }
            return (StatusCodes.Status200OK, "");
        }

        // the list's own rules on a checked copy (null = it may go on the list)
        private string? MapRefusal(MapCopyCheck.Facts f, string token, Store.MapRow row)
        {
            if (f.Token != token) return "the file isn't the map it was announced as";
            if (f.Pack != row.Pack) return "the file names another texture pack than it was announced with";
            if (MapBlocked(f.Token, f.MapId, f.Pack)) return "this map was taken down after a report";
            if (MapIdLevels.CreditRefusal(f.Credits, f.AllowRemix) is string id) return id;
            if (f.Credits.Any(c => c.StartsWith("Imported: ", StringComparison.OrdinalIgnoreCase)) && !f.HasRights)
            {
                return "the map holds imported geometry with no maker's statement (made it or has permission)";
            }
            if (_store.MapCreator(f.MapId) is string creator && creator != f.Creator)
            {
                return "another creator's map has this map id";
            }
            if (_store.MapVersions(f.MapId).FirstOrDefault(m => m.State == Store.MapListed && m.Token != token) is Store.MapRow listed
                && listed.Version >= f.MapVersion)
            {
                return $"version {listed.Version} of this map is on the list already: publish a newer version";
            }
            return null;
        }

        // what the list shows of a copy, kept with its row (titles and credits through the word filter)
        private static string CardJson(MapCopyCheck.Facts f) => JsonSerializer.Serialize(new MapListing
        {
            Token = f.Token, MapId = f.MapId, Version = f.MapVersion, Title = WordFilter.Mask(f.Title), Author = WordFilter.Mask(f.Author),
            Creator = f.Creator, Credits = f.Credits.Select(WordFilter.Mask).ToList(), Licence = f.Licence.ToList(), Rights = f.HasRights,
            RightsSource = f.RightsSource == null ? null : WordFilter.Mask(f.RightsSource), AllowRemix = f.AllowRemix, Modes = f.Modes.ToList(),
            Pack = f.Pack,
        }, Store.MapJson);

        // PUT /v1/maps/{token}/pack?t=: the copy's texture pack (the copy is in: its signed public.json names the pack's hash)
        public async Task<(int Status, string Text)> PutPack(string token, string? ticket, Stream body, CancellationToken ct)
        {
            if (_mapDir.Length == 0) return (StatusCodes.Status404NotFound, "");
            if (TakeMapTicket(token, ticket, PutPackKind) is not MapTicket t || _store.Map(token) is not { State: Store.MapWaitingPack, Pack: string pack } row
                || row.Uploader != t.Code)
            {
                return (StatusCodes.Status403Forbidden, "the upload ticket isn't good (send the map first)");
            }
            byte[]? bytes;
            try
            {
                bytes = await ReadBody(body, row.WantPackBytes, ct);
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException or BadHttpRequestException)
            {
                return (StatusCodes.Status500InternalServerError, "");
            }
            string? why = bytes == null || bytes.Length > MapListRules.MaxPackBytes ? "the texture pack is bigger than it said"
                : bytes.Length < MapCopyCheck.PackMagic.Length || !bytes.AsSpan(0, MapCopyCheck.PackMagic.Length).SequenceEqual(MapCopyCheck.PackMagic) ? "not a texture pack"
                : MapCopyCheck.PackHash(bytes) != pack ? "the texture pack isn't the one the map names"
                : MapBlocked(pack) ? "this texture pack was taken down after a report"
                : null;
            if (why != null)
            {
                DeleteMapFiles(row);
                Console.WriteLine($"maps: pack for {token} from {t.Code} refused ({why})");
                return (StatusCodes.Status400BadRequest, why);
            }
            string path = PackPath(_mapDir, pack);
            try
            {
                await File.WriteAllBytesAsync(path + ".part", bytes!, ct);
                File.Move(path + ".part", path, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OperationCanceledException)
            {
                TryDelete(path + ".part");
                return (StatusCodes.Status500InternalServerError, "");
            }
            _store.SetMapListed(token, bytes!.Length);
            Listed(token);
            return (StatusCodes.Status200OK, "");
        }

        // a copy went on the list: the older versions of its map id go
        private void Listed(string token)
        {
            if (_store.Map(token) is not Store.MapRow row) return;
            foreach (Store.MapRow old in _store.MapVersions(row.MapId).Where(m => m.Token != token && m.State == Store.MapListed))
            {
                DeleteMapFiles(old);
            }
            Console.WriteLine($"maps: {row.Uploader} listed {row.MapId} v{row.Version} ({token}, {row.Bytes / 1024} KB"
                + (row.Pack != null ? $", pack {row.PackBytes / 1024} KB" : "") + ")");
        }

        // a row and its file go (its pack too when nothing else lists it)
        private void DeleteMapFiles(Store.MapRow row)
        {
            _store.DeleteMap(row.Token);
            TryDelete(MapPath(_mapDir, row.Token));
            if (row.Pack != null && !_store.MapPackUsed(row.Pack)) TryDelete(PackPath(_mapDir, row.Pack));
        }

        private MapListing Listing(Store.MapRow row, string viewer)
        {
            MapListing l = JsonSerializer.Deserialize<MapListing>(row.Card, Store.MapJson) ?? new MapListing();
            l.Token = row.Token;
            l.Bytes = row.Bytes;
            l.PackBytes = row.PackBytes;
            l.At = row.At;
            l.Downloads = row.Downloads;
            l.Own = row.Uploader == viewer;
            l.Uploader = _store.Get(row.Uploader) is Store.Player p ? new PlayerCard { Code = p.Code, Name = p.Name, Tag = p.Tag }
                : new PlayerCard { Code = row.Uploader, Name = "?" };
            return l;
        }

        private MapListMsg MapListPage(string me, MapListReq r)
        {
            RequireMaps();
            string query = (r.Query ?? "").Trim();
            if (query.Length > MapListRules.QueryMax) query = query[..MapListRules.QueryMax];
            int page = Math.Clamp(r.Page, 0, 1000);
            (List<Store.MapRow> rows, int total) = _store.ListMaps(query, r.Sort == MapListRules.SortTop, page, MapListRules.PageSize, r.Mine ? me : null);
            return new MapListMsg
            {
                Maps = rows.Where(m => !MapBlocked(m.Token, m.MapId, m.Pack)).Select(m => Listing(m, me)).ToList(),
                Total = total,
                More = (page + 1) * MapListRules.PageSize < total,
            };
        }

        private MapTicketMsg MapFetch(string me, string token)
        {
            RequireMaps();
            if (_store.Map(token) is not { State: Store.MapListed } row || MapBlocked(row.Token, row.MapId, row.Pack))
            {
                throw new OnlineException("not_found", "that map isn't on the list (any more)");
            }
            DateTime now = DateTime.UtcNow;
            if (_mapTickets.Values.Count(t => t.Code == me && t.Until > now) >= 2 * MapTicketsEach)
            {
                throw new OnlineException("slow_down", "too many downloads at once: try again in a few minutes");
            }
            return new MapTicketMsg
            {
                Token = token,
                Ticket = NewMapTicket(token, me, GetMapKind),
                PackTicket = row.Pack != null ? NewMapTicket(token, me, GetPackKind) : "",
            };
        }

        // GET /v1/maps/{token}[/pack]?t=: a download
        public async Task GetMap(HttpContext ctx, string token, string? ticket, bool pack)
        {
            Store.MapRow? row = _mapDir.Length == 0 ? null : _store.Map(token);
            string? path = row == null ? null : pack ? row.Pack == null ? null : PackPath(_mapDir, row.Pack) : MapPath(_mapDir, token);
            if (row is not { State: Store.MapListed } || path == null || TakeMapTicket(token, ticket, pack ? GetPackKind : GetMapKind) == null
                || MapBlocked(row.Token, row.MapId, row.Pack) || !File.Exists(path))
            {
                ctx.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }
            if (!pack) _store.AddMapDownload(token);
            ctx.Response.ContentType = "application/octet-stream";
            ctx.Response.ContentLength = new FileInfo(path).Length;
            await ctx.Response.SendFileAsync(path, ctx.RequestAborted);
        }

        private OkMsg MapUnlist(string me, string token)
        {
            RequireMaps();
            if (_store.Map(token) is not Store.MapRow row || row.Uploader != me) return new OkMsg { Done = false };
            DeleteMapFiles(row);
            Console.WriteLine($"maps: {me} took {row.MapId} v{row.Version} ({token}) off the list");
            return new OkMsg { Done = true };
        }

        // 9.3 L2: a report on a map card. Kept in the reports table (target "map:<map id>"), with what the reporter's card
        // showed and, for a listed map, who uploaded it; the owner's phone hears of it (AlertReport)
        private OkMsg MapReport(string me, MapReportReq r)
        {
            if (!MapReportReason.Valid(r.Reason)) throw new OnlineException("bad_reason", "not a report reason");
            string? token = IsTokenName(r.Token) ? r.Token : null;
            Store.MapRow? row = token == null ? null : _store.Map(token);
            string? mapId = row is { MapId.Length: > 0 } ? row.MapId : MapBlockNames.Normal(r.MapId) is string id && !MapBlockNames.IsToken(id) ? id : null;
            if (mapId == null && token == null) throw new OnlineException("not_found", "which map? (no map id or token)");
            static string Clip(string? s, int n) => new string((s ?? "").Where(c => !char.IsControl(c)).Take(n).ToArray()).Trim();
            string title = Clip(r.Title, 64);
            var evidence = new List<string>
            {
                $"map {mapId ?? "?"}  token {token ?? "?"}  seen in: {Clip(r.Where, 16)}",
                $"card: \"{title}\" by {Clip(r.Author, 40)}  creator key {Clip(r.Creator, 20)}",
            };
            if (row != null)
            {
                Store.Player? up = _store.Get(row.Uploader);
                evidence.Add($"on the list: v{row.Version}, uploaded by {(up == null ? row.Uploader : $"{OnlineNames.Display(up.Name, up.Tag)} ({up.Code})")}, "
                    + $"{row.Downloads} downloads{(row.Pack != null ? $", pack {row.Pack}" : "")}");
            }
            bool added = _store.AddMapReport(me, mapId ?? token!, title.Length > 0 ? title : "custom map", r.Reason, string.Join("\n", evidence));
            if (added)
            {
                AlertReport(r.Reason);
                Console.WriteLine($"maps: report {r.Reason} on {mapId ?? token} from {me}");
            }
            return new OkMsg { Done = added };
        }

        // (the selftest's: the 20 s tick now)
        internal void MapTickNow() => MapTickSafe();

        private readonly object _mapTickLock = new();

        private void MapTickSafe()
        {
            lock (_mapTickLock) MapTick();
        }

        private void MapTick()
        {
            try
            {
                RefreshMapBlocks();
                int changes;
                List<string> list;
                lock (_mapBlockLock)
                {
                    changes = _mapBlockChanges;
                    list = _mapBlockList.ToList();
                }
                if (changes != _mapBlockSeen)
                {
                    _mapBlockSeen = changes;
                    // a block-map or takedown: off the list here, and every app online hears at once
                    foreach (Store.MapRow row in _store.ListedMaps().Where(m => MapBlocked(m.Token, m.MapId, m.Pack)))
                    {
                        _store.AddTakedown(new Store.TakedownRow(row.MapId, row.Token, row.Pack, row.Uploader, row.Creator, row.Title,
                            DateTimeOffset.UtcNow.ToUnixTimeSeconds(), "on the takedown list"));
                        DeleteMapFiles(row);
                        Console.WriteLine($"maps: {row.MapId} ({row.Token}) taken off the list: it's on the takedown list");
                    }
                    var evt = new MapBlocksEvent { Entries = list };
                    int told = 0;
                    foreach (Session s in _online.Values.Where(s => s.MapBlocks))
                    {
                        _ = s.Push(evt);
                        told++;
                    }
                    if (told > 0) Console.WriteLine($"maps: the takedown list changed ({list.Count} entries): told {told} app(s) online");
                }
                long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                if (now >= _mapPurgeAt)
                {
                    _mapPurgeAt = now + 600;
                    PurgeMaps(now);
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("maps: tick failed: " + ex.Message);
            }
        }

        // uploads whose files never came, files nobody lists (a crash between the steps), old tickets and upload times
        private void PurgeMaps(long now)
        {
            int gone = 0;
            foreach (Store.MapRow row in _store.StaleMapUploads(now - 3600))
            {
                DeleteMapFiles(row);
                gone++;
            }
            HashSet<string> tokens = _store.MapTokens();
            foreach (string f in Directory.GetFiles(_mapDir))
            {
                string name = Path.GetFileName(f);
                string token = name.Split('.')[0];
                if (!tokens.Contains(token) && File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddHours(-1))
                {
                    TryDelete(f);
                    gone++;
                }
            }
            foreach (string f in Directory.GetFiles(Path.Combine(_mapDir, "packs")))
            {
                string pack = Path.GetFileName(f).Split('.')[0];
                if (!_store.MapPackUsed(pack) && File.GetLastWriteTimeUtc(f) < DateTime.UtcNow.AddHours(-1))
                {
                    TryDelete(f);
                    gone++;
                }
            }
            foreach (var (ticket, t) in _mapTickets)
            {
                if (t.Until < DateTime.UtcNow) _mapTickets.TryRemove(ticket, out _);
            }
            _store.PurgeMapUploads();
            if (gone > 0) Console.WriteLine($"maps: {gone} stale upload(s) or orphaned file(s) deleted");
        }
    }

    // 9.3 L2: a takedown, as the owner's admin tool does it (on the database and the folders beside it, so the running hub
    // needs no network command: it sees the takedown list change within 20 s)
    public static class MapTakedown
    {
        public static string MapsPath(string db) => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(db)) ?? ".", "maps");

        // what: a report id (#12 or 12), a SHMAP_ token or a map id. Returns the lines to print
        public static List<string> Run(Store store, string db, string what, string? note)
        {
            var o = new List<string>();
            string? mapId = null, token = null;
            List<Store.ReportRow> reports = new();
            string w = what.TrimStart('#');
            if (Int64.TryParse(w, out long reportId) && store.Report(reportId) is Store.ReportRow rep)
            {
                if (!rep.Target.StartsWith(Store.MapTargetPrefix, StringComparison.Ordinal))
                {
                    throw new OnlineException("usage", $"report #{reportId} is about a player, not a map (use ban)");
                }
                string target = rep.Target[Store.MapTargetPrefix.Length..];
                if (MapBlockNames.IsToken(target)) token = target; else mapId = target;
                // (the evidence names the token the reporter's card showed)
                if (token == null && rep.Evidence?.Split("token ", 2) is [_, string rest] && MapBlockNames.Normal(rest.Split(' ')[0]) is string t
                    && MapBlockNames.IsToken(t))
                {
                    token = t;
                }
            }
            else if (MapBlockNames.Normal(w) is string n)
            {
                if (MapBlockNames.IsToken(n)) token = n; else mapId = n;
            }
            else
            {
                throw new OnlineException("usage", "takedown <report id | SHMAP_ token | map id> [note]");
            }
            if (mapId == null && token != null && store.Map(token) is { MapId.Length: > 0 } byToken) mapId = byToken.MapId;
            List<Store.MapRow> rows = mapId != null ? store.MapVersions(mapId) : token != null && store.Map(token) is Store.MapRow one ? [one] : [];
            var block = new List<string>();
            if (mapId != null) block.Add(mapId);
            if (token != null) block.Add(token);
            block.AddRange(rows.Select(r => r.Token));
            block.AddRange(rows.Select(r => r.Pack).OfType<string>());
            block = block.Select(MapBlockNames.Normal).OfType<string>().Distinct().ToList();
            // the takedown list (HubMapBlocks.cs's file)
            string file = Admin.BlockedMapsPath(db);
            List<string> lines = File.Exists(file) ? File.ReadAllLines(file).ToList() : new List<string>();
            var have = lines.Select(MapBlockNames.Normal).OfType<string>().ToHashSet();
            string stamp = $"# {DateTime.UtcNow:yyyy-MM-dd} takedown{(string.IsNullOrWhiteSpace(note) ? "" : " " + note.Replace("\r", " ").Replace("\n", " ").Trim())}";
            int added = 0;
            foreach (string e in block.Where(e => !have.Contains(e)))
            {
                lines.Add($"{e} {stamp}");
                added++;
            }
            if (added > 0)
            {
                string temp = file + ".tmp";
                File.WriteAllLines(temp, lines);
                File.Move(temp, file, overwrite: true);
            }
            o.Add($"takedown list: {added} new entr{(added == 1 ? "y" : "ies")} ({string.Join(", ", block)})");
            // off the list, files deleted
            string dir = MapsPath(db);
            long now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            var uploaders = new HashSet<string>();
            foreach (Store.MapRow r in rows)
            {
                store.AddTakedown(new Store.TakedownRow(r.MapId, r.Token, r.Pack, r.Uploader, r.Creator, r.Title, now, note));
                store.DeleteMap(r.Token);
                Delete(Hub.MapPath(dir, r.Token));
                if (r.Pack != null && !store.MapPackUsed(r.Pack)) Delete(Hub.PackPath(dir, r.Pack));
                uploaders.Add(r.Uploader);
                o.Add($"off the list: {r.MapId} v{r.Version} \"{r.Title}\" ({r.Token}), uploaded by {r.Uploader}");
            }
            if (rows.Count == 0) o.Add("it wasn't on the list (blocked only: apps drop it, lobbies on it are refused)");
            // its reports, resolved
            int closed = 0;
            foreach (string target in new[] { mapId, token }.OfType<string>().Distinct())
            {
                foreach (Store.ReportRow r in store.ReportsAgainst(Store.MapTarget(target)).Where(x => !x.Handled))
                {
                    store.HandleReport(r.Id, "taken down" + (string.IsNullOrWhiteSpace(note) ? "" : ": " + note), keepEvidence: true);
                    closed++;
                }
            }
            o.Add($"{closed} open report(s) on it resolved");
            foreach (string u in uploaders)
            {
                int n = store.TakedownsOf(u);
                Store.Player? p = store.Get(u);
                string who = p == null ? u : $"{OnlineNames.Display(p.Name, p.Tag)} ({u})";
                o.Add(n >= MapListRules.TakedownsToRefuse
                    ? $"{who} has {n} maps taken down: their uploads are refused now (repeat uploader); ban them with: ban {u} <days|perm> <reason>"
                    : $"{who} has {n} map(s) taken down ({MapListRules.TakedownsToRefuse} = no more uploads)");
            }
            o.Add("the running server tells every app online within 20 s; apps offline get it at their next login");
            return o;
        }

        private static void Delete(string path)
        {
            try
            {
                File.Delete(path);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    public static partial class Admin
    {
        // maps [words] / map <token|id> / takedown <report|token|id> [note] / takedowns (0.13.0)
        private static int MapCommand(Store store, string db, List<string> a, TextWriter o)
        {
            switch (a[0])
            {
            case "maps":
            {
                (List<Store.MapRow> rows, int total) = store.ListMaps(Join(a.Skip(1)), top: false, page: 0, size: 100, uploader: null);
                o.WriteLine(total == 0 ? "no maps on the list" : $"{total} map(s) on the list{(total > rows.Count ? $" (newest {rows.Count})" : "")}");
                foreach (Store.MapRow m in rows)
                {
                    int reports = store.ReportsAgainst(Store.MapTarget(m.MapId)).Count(r => !r.Handled);
                    Store.Player? up = store.Get(m.Uploader);
                    o.WriteLine($"{m.Token}  {m.MapId} v{m.Version}  \"{m.Title}\" by {m.Author}  up {(up == null ? m.Uploader : OnlineNames.Display(up.Name, up.Tag))}"
                        + $"  {Ago(m.At)}  {m.Downloads} dl  {(m.Bytes + m.PackBytes) / 1024} KB{(reports > 0 ? $"  {reports} OPEN REPORT(S)" : "")}");
                }
                return 0;
            }
            case "map":
            {
                string? n = a.Count > 1 ? MapBlockNames.Normal(a[1]) : null;
                if (n == null) throw new OnlineException("usage", "map <SHMAP_ token | map id>");
                List<Store.MapRow> rows = MapBlockNames.IsToken(n) ? (store.Map(n) is Store.MapRow one ? store.MapVersions(one.MapId) : []) : store.MapVersions(n);
                string mapId = rows.FirstOrDefault()?.MapId ?? n;
                if (rows.Count == 0) o.WriteLine($"{n} isn't on the list");
                foreach (Store.MapRow m in rows)
                {
                    Store.Player? up = store.Get(m.Uploader);
                    o.WriteLine($"{m.Token}  {m.MapId} v{m.Version} {(m.State == Store.MapListed ? "listed" : "upload not finished")} {Ago(m.At)}, {m.Downloads} downloads");
                    o.WriteLine($"  uploaded by {(up == null ? m.Uploader : $"{OnlineNames.Display(up.Name, up.Tag)} ({up.Code})")}, creator key {m.Creator}");
                    o.WriteLine($"  copy {m.Bytes / 1024} KB{(m.Pack != null ? $", pack {m.Pack} {m.PackBytes / 1024} KB" : ", no pack")}");
                    o.WriteLine("  card: " + m.Card);
                }
                foreach (Store.ReportRow r in store.ReportsAgainst(Store.MapTarget(mapId)).Concat(MapBlockNames.IsToken(n) ? store.ReportsAgainst(Store.MapTarget(n)) : []))
                {
                    o.WriteLine($"  report #{r.Id} {r.Reason} {Ago(r.At)}{(r.Handled ? " (handled" + (r.Note != null ? ": " + r.Note : "") + ")" : "")}");
                }
                return 0;
            }
            case "takedown":
            {
                if (a.Count < 2) throw new OnlineException("usage", "takedown <report id | SHMAP_ token | map id> [note]");
                foreach (string line in MapTakedown.Run(store, db, a[1], a.Count > 2 ? Join(a.Skip(2)) : null)) o.WriteLine(line);
                return 0;
            }
            default: // takedowns
            {
                List<Store.TakedownRow> rows = store.Takedowns();
                if (rows.Count == 0) o.WriteLine("no maps taken down");
                foreach (Store.TakedownRow t in rows)
                {
                    o.WriteLine($"{When(t.At)}  {t.MapId}  {t.Token}  \"{t.Title}\"  up {t.Uploader}{(t.Pack != null ? $"  pack {t.Pack[..12]}.." : "")}{(t.Note != null ? "  " + t.Note : "")}");
                }
                return 0;
            }
            }
        }
    }
}
