using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using MphRecomp.Online;
using MphRecomp.Online;

namespace SecondHunt.Server
{
    // 0.11.3: custom maps taken down after a report (HubMapBlocks.cs; docs/MAP_EDITOR.md 9.2 D). The admin tool's block-map /
    // unblock-map edit the file; a lobby on a blocked token is refused at host_game and update_game (others aren't); a login
    // gets the list in its welcome; taking a map off the list lets it host again with no restart.
    public static partial class SelfTest
    {
        private const string BlockedToken = "SHMAP_0123456789AB", OtherToken = "SHMAP_BA9876543210";

        private static GameInfo MapInfo(string arena) => new()
        {
            Mode = "Battle", Arena = arena, MaxPlayers = 4, Friends = true, Rivals = true, Public = true, Version = "rom1/sim3", Mods = GameInfo.NoMods,
        };

        private static async Task MapBlockTests(string dir)
        {
            string db = Path.Combine(dir, "mapblock.db");
            (WebApplication app, Uri uri) = await Start(db);
            Hub hub = app.Services.GetRequiredService<Hub>();
            string file = SecondHunt.Server.Admin.BlockedMapsPath(db);
            Check(hub.BlockedMapsFile == file, $"map blocks: the list sits beside the database ({Path.GetFileName(hub.BlockedMapsFile)})");

            var output = new StringWriter();
            int rc = SecondHunt.Server.Admin.Run(new[] { "--db", db, "block-map", BlockedToken.ToLowerInvariant(), "report", "#7" }, output);
            int rcBad = SecondHunt.Server.Admin.Run(new[] { "--db", db, "block-map", "../etc/passwd" }, new StringWriter());
            string text = File.ReadAllText(file);
            Check(rc == 0 && rcBad == 1 && text.Contains(BlockedToken) && !text.Contains("passwd"),
                $"map blocks: block-map writes the token upper-cased with its note, refuses a non-token ({rc}/{rcBad})");

            OnlineClient a = await Connect(uri, OnlineIdentity.Create(), "BlockHost");
            Check(a.BlockedMaps?.Contains(BlockedToken) == true, "map blocks: the login's welcome carries the list (WelcomeMsg.BlockedMaps)");
            string? host = await ErrorOf(() => a.RequestAsync<GameMsg>(new HostGameReq { Info = MapInfo(BlockedToken) }));
            Check(host == Hub.MapBlockedCode, $"map blocks: hosting on a blocked map is refused ({host ?? "ok"})");
            string? other = await ErrorOf(() => a.RequestAsync<GameMsg>(new HostGameReq { Info = MapInfo(OtherToken) }));
            Check(other == null, $"map blocks: another custom map hosts ({other ?? "ok"})");
            string? update = await ErrorOf(() => a.RequestAsync<GameMsg>(new UpdateGameReq { Info = MapInfo(BlockedToken) }));
            Check(update == Hub.MapBlockedCode, $"map blocks: switching the lobby to a blocked map is refused ({update ?? "ok"})");
            string? builtIn = await ErrorOf(() => a.RequestAsync<GameMsg>(new UpdateGameReq { Info = MapInfo("Combat Hall") }));
            Check(builtIn == null, $"map blocks: a built-in arena is never checked ({builtIn ?? "ok"})");
            await a.RequestAsync<OkMsg>(new LeaveGameReq());

            rc = SecondHunt.Server.Admin.Run(new[] { "--db", db, "unblock-map", BlockedToken }, new StringWriter());
            File.SetLastWriteTimeUtc(file, DateTime.UtcNow.AddSeconds(5)); // (a coarse file clock can't hide the change)
            string? again = await ErrorOf(() => a.RequestAsync<GameMsg>(new HostGameReq { Info = MapInfo(BlockedToken) }));
            Check(rc == 0 && again == null, $"map blocks: unblock-map lets it host again with no restart ({again ?? "ok"})");
            OnlineClient b = await Connect(uri, OnlineIdentity.Create(), "BlockLook");
            Check(b.BlockedMaps is { Count: 0 }, "map blocks: an emptied list reaches the next login as empty (the app clears its own)");
            await a.DisposeAsync();
            await b.DisposeAsync();
            await app.StopAsync();
        }
    }
}
