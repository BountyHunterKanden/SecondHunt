using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Threading;
using System.Threading.Tasks;

namespace MphRecomp.Online
{
    // The map list we host (docs/MAP_EDITOR.md 9.3 L1 + L2; server 0.13.0, SecondHunt.Server HubMaps.cs). Players' public
    // copies (.shmap) and their texture packs (.shpack) wait on our server for anyone to find and download in the game.
    //  - Upload (map_upload): open to any online profile (owner 2026-11-28: no per-map approval, the takedown process instead).
    //    The editor's PUBLISH panel announces the copy (its token, size, the pack it names); the server answers with one-use
    //    tickets, and the files go up over HTTPS: PUT /v1/maps/{token}?t= then PUT /v1/maps/{token}/pack?t=. The server
    //    checks what it gets as the game would (MapCopyCheck: the token is the file's hash, the creator's signature, the
    //    facts in public.json; MapIdLevels: id's own levels; the pack's hash is the one the copy names) and lists it once
    //    both are in. A newer version of the same map id (the same creator key only) replaces the older one.
    //  - Browse (get_maps): a page of listings, newest first or most downloaded, with a search over title / author / map id.
    //  - Download (map_fetch): tickets for GET /v1/maps/{token}?t= and /v1/maps/{token}/pack?t=; the app keeps them as a
    //    host's copy (MapShare.Store / StorePack: hash and signature again).
    //  - Report (map_report, 9.3 L2): any map card (the list, a received map, the lobby / pause card) files a report tied to
    //    the reporter's profile (rate limited like player reports). The owner takes a map down with secondhunt-admin
    //    (takedown): off the list, its files deleted, its map id, tokens and pack hash on the takedown list, which reaches
    //    every app (the welcome, and ev_map_blocks pushed at once to apps whose hello set MapBlocks).
    // An older server drops a connection that sends any of these: check ServerAtLeast(MapListRules.SinceServer).
    public static class MapListRules
    {
        public const string SinceServer = "0.13.0";
        public const long MaxMapBytes = 8L << 20;      // (9.3 S1's served cap: what a match host takes)
        public const long MaxPackBytes = 8L << 20;     // (MapTexturePack.MaxBytes)
        public const int UploadsPerDay = 10;           // per profile
        public const int MapsEach = 50;                // listed maps per profile
        public const int PageSize = 20;
        public const int QueryMax = 40;
        public const int TakedownsToRefuse = 3;        // a profile with this many maps taken down can't upload more (repeat uploader)
        public const string SortNew = "new", SortTop = "top";
    }

    // what the list shows of a map (the server reads it from the copy's own signed public.json: MapCopyCheck.Facts)
    public sealed class MapListing
    {
        public string Token { get; set; } = "";
        public string MapId { get; set; } = "";
        public int Version { get; set; }
        public string Title { get; set; } = "";
        public string Author { get; set; } = "";
        public string Creator { get; set; } = "";       // the creator key's fingerprint (the same on every version)
        public List<string> Credits { get; set; } = new();
        public List<string> Licence { get; set; } = new();
        public bool Rights { get; set; }                // the maker's 9.2 statement: made it or has permission
        public string? RightsSource { get; set; }
        public bool AllowRemix { get; set; }
        public List<string> Modes { get; set; } = new();
        public string? Pack { get; set; }               // the texture pack's SHA-256 (null = library textures only)
        public long Bytes { get; set; }
        public long PackBytes { get; set; }
        public PlayerCard Uploader { get; set; } = new();
        public long At { get; set; }                    // unix seconds, listed
        public int Downloads { get; set; }
        public bool Own { get; set; }                   // the viewer uploaded it
    }

    // announce an upload; the reply is a MapUploadMsg (or an ErrorMsg: refused, and why)
    public sealed class MapUploadReq : OnlineMsg
    {
        public string Token { get; set; } = "";
        public long Bytes { get; set; }
        public string? Pack { get; set; }
        public long PackBytes { get; set; }
    }

    // PUT the copy with Ticket, then the pack with PackTicket ("" = no pack, or the server has that pack already)
    public sealed class MapUploadMsg : OnlineMsg
    {
        public string Token { get; set; } = "";
        public string Ticket { get; set; } = "";
        public string PackTicket { get; set; } = "";
    }

    // a page of the list; the reply is a MapListMsg
    public sealed class MapListReq : OnlineMsg
    {
        public string Query { get; set; } = "";
        public string Sort { get; set; } = MapListRules.SortNew;
        public int Page { get; set; }
        public bool Mine { get; set; }                  // only the viewer's own uploads
    }

    public sealed class MapListMsg : OnlineMsg
    {
        public List<MapListing> Maps { get; set; } = new();
        public bool More { get; set; }
        public int Total { get; set; }
    }

    // DOWNLOAD: tickets to GET the copy and its pack; the reply is a MapTicketMsg
    public sealed class MapFetchReq : OnlineMsg
    {
        public string Token { get; set; } = "";
    }

    public sealed class MapTicketMsg : OnlineMsg
    {
        public string Token { get; set; } = "";
        public string Ticket { get; set; } = "";
        public string PackTicket { get; set; } = "";    // "" = the map has no pack
    }

    // take one of the viewer's own maps off the list; the reply is an OkMsg
    public sealed class MapUnlistReq : OnlineMsg
    {
        public string Token { get; set; } = "";
    }

    // 9.3 L2: a report on a custom map (from its card, wherever it is shown); the reply is an OkMsg (Done = false: a repeat).
    // Token and MapId name it (a map that was never on the list is reported too: one a host sent, one from a replay);
    // Title / Author / Creator are what the reporter's card showed, kept for the owner's review
    public sealed class MapReportReq : OnlineMsg
    {
        public string Token { get; set; } = "";
        public string MapId { get; set; } = "";
        public string Title { get; set; } = "";
        public string Author { get; set; } = "";
        public string Creator { get; set; } = "";
        public string Where { get; set; } = "";         // list, lobby, pause, received
        public string Reason { get; set; } = MapReportReason.Rights;
    }

    public static class MapReportReason
    {
        public const string Rights = "map_rights";       // someone else's work without permission (copyright, trademark)
        public const string Offensive = "map_offensive"; // hateful, sexual or otherwise not OK
        public const string Other = "map_other";

        public static bool Valid(string? r) => r is Rights or Offensive or Other;
    }

    // pushed (only to apps whose hello set MapBlocks) when the takedown list changes: the whole list (WelcomeMsg.BlockedMaps)
    public sealed class MapBlocksEvent : OnlineMsg
    {
        public List<string> Entries { get; set; } = new();
    }

    // The app's side: the requests above plus the files' trips over HTTPS (ReplayMail's pattern)
    public static class MapList
    {
        private static readonly HttpClient s_http = new() { Timeout = TimeSpan.FromMinutes(2) };

        public static bool Supported(OnlineClient client) => client.ServerAtLeast(MapListRules.SinceServer);

        private static Uri FileUri(Uri ws, string token, bool pack, string ticket) => new(ReplayMail.HttpBase(ws),
            $"v1/maps/{Uri.EscapeDataString(token)}{(pack ? "/pack" : "")}?t={Uri.EscapeDataString(ticket)}");

        private static void Require(OnlineClient client)
        {
            if (!Supported(client)) throw new OnlineException("old_server", "this server has no map list yet");
        }

        // upload a public copy (and the pack it names, when the server doesn't have it); a refusal comes back as an
        // OnlineException with the server's reason
        public static async Task<MapUploadMsg> UploadAsync(OnlineClient client, Uri server, string token, byte[] map, string? pack,
            byte[]? packBytes, CancellationToken ct = default)
        {
            Require(client);
            if (map.LongLength > MapListRules.MaxMapBytes) throw new OnlineException("too_big", $"the map is over {MapListRules.MaxMapBytes >> 20} MB");
            if (packBytes != null && packBytes.LongLength > MapListRules.MaxPackBytes) throw new OnlineException("too_big", "the texture pack is too big");
            MapUploadMsg reply = await client.RequestAsync<MapUploadMsg>(new MapUploadReq { Token = token, Bytes = map.LongLength,
                Pack = pack, PackBytes = packBytes?.LongLength ?? 0 }, ct);
            await PutAsync(FileUri(server, token, pack: false, reply.Ticket), map, ct);
            if (reply.PackTicket.Length > 0 && packBytes != null) await PutAsync(FileUri(server, token, pack: true, reply.PackTicket), packBytes, ct);
            return reply;
        }

        private static async Task PutAsync(Uri uri, byte[] bytes, CancellationToken ct)
        {
            using var body = new ByteArrayContent(bytes);
            body.Headers.ContentType = new MediaTypeHeaderValue("application/octet-stream");
            using HttpResponseMessage r = await s_http.PutAsync(uri, body, ct);
            if (!r.IsSuccessStatusCode)
            {
                string why = "";
                try { why = (await r.Content.ReadAsStringAsync(ct)).Trim(); } catch (HttpRequestException) { }
                if (why.Length > 200) why = why[..200];
                throw new OnlineException("upload_refused", why.Length > 0 ? why : $"the server didn't take the file ({(int)r.StatusCode})");
            }
        }

        public static async Task<MapListMsg> ListAsync(OnlineClient client, string query, string sort, int page, bool mine = false,
            CancellationToken ct = default)
        {
            Require(client);
            return await client.RequestAsync<MapListMsg>(new MapListReq { Query = query ?? "", Sort = sort, Page = page, Mine = mine }, ct);
        }

        // DOWNLOAD: the copy's bytes and its pack's (null = none)
        public static async Task<(byte[] Map, byte[]? Pack)> DownloadAsync(OnlineClient client, Uri server, string token, CancellationToken ct = default)
        {
            Require(client);
            MapTicketMsg t = await client.RequestAsync<MapTicketMsg>(new MapFetchReq { Token = token }, ct);
            byte[] map = await GetAsync(FileUri(server, t.Token, pack: false, t.Ticket), MapListRules.MaxMapBytes, ct);
            byte[]? pack = t.PackTicket.Length > 0 ? await GetAsync(FileUri(server, t.Token, pack: true, t.PackTicket), MapListRules.MaxPackBytes, ct) : null;
            return (map, pack);
        }

        private static async Task<byte[]> GetAsync(Uri uri, long max, CancellationToken ct)
        {
            using HttpResponseMessage r = await s_http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!r.IsSuccessStatusCode) throw new OnlineException("download_failed", $"the server didn't send the file ({(int)r.StatusCode})");
            await using Stream s = await r.Content.ReadAsStreamAsync(ct);
            var bytes = new MemoryStream();
            byte[] buffer = new byte[1 << 16];
            int n;
            while ((n = await s.ReadAsync(buffer, ct)) > 0)
            {
                bytes.Write(buffer, 0, n);
                if (bytes.Length > max) throw new OnlineException("too_big", "too big to be a map");
            }
            return bytes.ToArray();
        }

        public static async Task<bool> UnlistAsync(OnlineClient client, string token, CancellationToken ct = default)
        {
            Require(client);
            return (await client.RequestAsync<OkMsg>(new MapUnlistReq { Token = token }, ct)).Done;
        }

        // false = the same report again today (not kept twice)
        public static async Task<bool> ReportAsync(OnlineClient client, MapReportReq report, CancellationToken ct = default)
        {
            Require(client);
            return (await client.RequestAsync<OkMsg>(report, ct)).Done;
        }
    }
}
