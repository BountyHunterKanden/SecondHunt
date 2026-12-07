using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using MphRecomp.Arenas.Editor;
using MphRecomp.Frontend;
using MphRecomp.Online;

namespace MphRecomp.App;

// 9.3 L1 (docs/MAP_EDITOR.md): FILE & PLAY > PUBLISH > "Upload to the map list" puts the public copy (and the texture
// pack it names) on our server's map list, where anyone online finds it (the online hub's MAP LIST). Open to any online
// profile (owner 2026-11-28: no per-map approval; reports and takedowns instead). The server checks the copy as a device
// does (its hash, signature, id's own levels, imports with no maker's statement, the takedown list, the caps) and says
// why it refuses one. The first press says what an upload means; a second within 10 s sends it (its own short
// connection, MapListLink: the editor keeps running).
public sealed partial class MapEditorScreen
{
    volatile string? _uploadState;
    Task? _upload;
    double _uploadArmedUntil;
    string? _uploadArmedFor;

    public string UploadSummary => _uploadState ?? (!MapShare.On ? "off in this build" : MapListLink.Configured ? "not uploaded from here yet" : "online play isn't set up");

    public void UploadToList()
    {
        if (!MapShare.On)
        {
            Say("the map list is off in this build", 5);
            return;
        }
        if (_upload is { IsCompleted: false })
        {
            Say("the upload is still on its way", 4);
            return;
        }
        string path = PublicPath;
        if (!File.Exists(path))
        {
            Say("no public copy yet: Publish the map first", 6);
            return;
        }
        if (!MapListLink.Configured)
        {
            Say("can't upload: online play isn't set up on this device (open ONLINE PLAY once from the menus)", 6);
            return;
        }
        byte[] map;
        MapPublish.Info info;
        try
        {
            map = File.ReadAllBytes(path);
            info = MapPublish.Load(path).Info;
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException
            or System.Security.Cryptography.CryptographicException or FormatException)
        {
            Say("can't upload: the public copy doesn't read (" + ex.Message + "): Publish it again", 8);
            return;
        }
        if (map.LongLength > MapListRules.MaxMapBytes)
        {
            Say($"can't upload: the public copy is {map.Length >> 20} MB, the map list takes at most {MapListRules.MaxMapBytes >> 20} MB", 8);
            return;
        }
        string token = MapShare.Token(map);
        double now = _clock.Elapsed.TotalSeconds;
        if (_uploadArmedFor != token || now > _uploadArmedUntil)
        {
            _uploadArmedFor = token;
            _uploadArmedUntil = now + 10;
            Say($"upload v{info.MapVersion} to the map list? anyone online can download it, with its credits and licence lines. "
                + "a map reported as someone else's work (or offensive) is taken down. click again to upload", 10);
            return;
        }
        _uploadArmedFor = null;
        byte[]? pack = null;
        string? packHash = MapCopyCheck.IsPackHash(info.Pack) ? info.Pack : null;
        if (packHash != null)
        {
            string file = Path.Combine(Path.GetDirectoryName(path) ?? ".", MapTexturePack.FileName(packHash));
            try { pack = File.ReadAllBytes(file); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Say("can't upload: the texture pack beside the public copy is missing: Publish it again", 8);
                return;
            }
        }
        int version = info.MapVersion;
        _uploadState = $"uploading v{version}...";
        Say($"uploading v{version} to the map list...", 30);
        _upload = Task.Run(async () =>
        {
            var clock = Stopwatch.StartNew();
            try
            {
                await MapListLink.RunAsync((c, server) => MapList.UploadAsync(c, server, token, map, packHash, pack));
                Log.Info("MapMaker", $"map list: uploaded {token} ({info.MapId} v{version}, {map.Length} bytes, pack {(pack?.Length ?? 0)} bytes) in {clock.ElapsedMilliseconds} ms");
                _uploadState = $"v{version} is on the map list";
                Say($"v{version} is on the map list ({(map.Length + (pack?.Length ?? 0)) / 1024} KB, {clock.ElapsedMilliseconds} ms): anyone online can find it in ONLINE PLAY > MAP LIST", 10);
            }
            catch (Exception ex) when (ex is OnlineException or System.Net.WebSockets.WebSocketException or OperationCanceledException
                or ObjectDisposedException or InvalidOperationException or System.Net.Http.HttpRequestException or IOException)
            {
                Log.Info("MapMaker", $"map list: upload of {token} refused or failed: {ex.Message}");
                _uploadState = "not uploaded: " + MapListLink.Why(ex);
                Say("can't upload: " + MapListLink.Why(ex), 12);
            }
        });
    }
}
