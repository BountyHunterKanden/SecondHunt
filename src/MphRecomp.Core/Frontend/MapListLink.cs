using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using MphRecomp.Arenas.Editor;
using MphRecomp.Online;

namespace MphRecomp.Frontend
{
    // The app's way to the map list we host (docs/MAP_EDITOR.md 9.3 L1 + L2; server 0.13.0, MphRecomp.Online.MapList):
    // each request opens its own short connection (HelloMsg.MapsOnly, as CLOUD SAVE's cloudOnly one), so it works from
    // anywhere (a map card in a match's pause, the editor's PUBLISH, the online hub's MAP LIST page) and never logs the
    // player's hub session out. It is set up beside CLOUD SAVE (FrontendSession) and only does anything when a player asks
    // (a report, an upload, a page of the list, a download): nothing runs on its own, in a match or out of one.
    //
    // 9.3 L2's report button: every map card (the lobby's GAME panel card, the pause card, the MAP LIST page's card, a
    // received map's) is a YES / NO box whose YES reports the map (ShowCard / Report): a reason, then map_report over the
    // connection, tied to this device's online identity (the server's daily cap and repeat check, as REPORT A HUNTER).
    // Without a way online (no profile folder yet, or an older server) the card says where to report it instead.
    public static class MapListLink
    {
        private static string? s_profileDir;
        private static Func<string?>? s_name;
        private static Func<Uri>? s_server;
        private static string s_app = "";

        public static bool Configured => s_profileDir != null && s_server != null && MapShare.On;

        public static void Configure(string profileDir, Func<string?> name, Func<Uri> server, string app)
        {
            s_profileDir = profileDir;
            s_name = name;
            s_server = server;
            s_app = app;
        }

        public static Uri Server => s_server?.Invoke() ?? throw new OnlineException("offline", "online play isn't set up");

        // a short connection that only talks to the map list; its welcome's takedown list replaces this device's
        public static async Task<T> RunAsync<T>(Func<OnlineClient, Uri, Task<T>> work, CancellationToken ct = default)
        {
            if (!Configured) throw new OnlineException("offline", "online play isn't set up");
            OnlineIdentity id = OnlineIdentity.LoadOrCreate(s_profileDir!);
            Uri server = Server;
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(15));
            await using OnlineClient c = await OnlineClient.ConnectAsync(server, id, OnlineNames.Clean(s_name?.Invoke()), s_app, timeout.Token,
                mapsOnly: true);
            MapBlocklist.Set(c.BlockedMaps);
            if (!MapList.Supported(c)) throw new OnlineException("old_server", "the server has no map list yet");
            return await work(c, server);
        }

        // a failure as the player reads it (one line)
        public static string Why(Exception ex) => ex switch
        {
            OnlineException o when o.Code is "old_server" => "the server has no map list yet",
            OnlineException o when o.Code is "offline" => "online play isn't set up on this device",
            OnlineException o => o.Message.Length > 0 ? o.Message : o.Code,
            OperationCanceledException => "the server didn't answer",
            _ => "can't reach the server",
        };

        // ---- 9.3 L2: the report button ----

        public const string ReportYes = "YES: report this map   NO: close";

        // a custom map's card with its report button (YES); null text = not a custom map (nothing shown)
        public static void ShowCard(MenuPopup? popup, string? token, string where)
        {
            if (popup == null || MapShare.CardText(token) is not string card) return;
            if (!Configured)
            {
                popup.Inform(card);
                return;
            }
            popup.Ask(card.Replace(MapLicence.ReportLine, ReportYes), yes =>
            {
                if (yes) Report(popup, Facts(token!, where));
            });
        }

        // what a report says about a map this device knows only by its token (the copy's public.json when it is here)
        public static MapReportReq Facts(string token, string where)
        {
            var r = new MapReportReq { Token = token, Where = where, Title = MapShare.Label(token) };
            if (MapShare.Get(token) is MapShare.Entry e)
            {
                r.MapId = e.MapId;
                if (e.Title.Trim().Length > 0) r.Title = e.Title.Trim();
                try
                {
                    MapPublish.Info info = MapPublish.Load(e.Path).Info;
                    r.Author = info.Settings.Author ?? "";
                    r.Creator = info.Creator;
                }
                catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException
                    or System.Security.Cryptography.CryptographicException or FormatException)
                {
                }
            }
            return r;
        }

        // the reason, then the report (a busy box while it goes, then what came of it)
        public static void Report(MenuPopup popup, MapReportReq report)
        {
            popup.Ask("why report this map?\n\nYES: it uses someone else's work without permission (art, models, music, a level: copyright or trademark)\n\nNO: another reason",
                rights =>
                {
                    if (rights) Send(popup, report, MapReportReason.Rights);
                    else popup.Ask("is it hateful, sexual or otherwise not OK?\n\nYES: offensive\nNO: something else", bad =>
                        Send(popup, report, bad ? MapReportReason.Offensive : MapReportReason.Other));
                });
        }

        private static void Send(MenuPopup popup, MapReportReq report, string reason)
        {
            report.Reason = reason;
            Task<bool> task = Task.Run(() => RunAsync((c, _) => MapList.ReportAsync(c, report)));
            popup.BusyWhile("sending the report...", () => task.IsCompleted ? null : "sending the report...", () =>
            {
                if (task.IsCompletedSuccessfully)
                {
                    Console.WriteLine($"map list: reported {report.Token} {report.MapId} ({reason}, {(task.Result ? "kept" : "a repeat")})");
                    popup.Inform(task.Result
                        ? "thanks: the report reached us.\n\na map we take down leaves the map list and every player's device."
                          + (reason == MapReportReason.Rights ? "\n\nfor a formal notice as the rights holder: secondhuntgame@gmail.com" : "")
                        : "you reported this map today already: thanks, it's with us.");
                    return;
                }
                Exception ex = task.Exception?.GetBaseException() ?? new OperationCanceledException();
                Console.WriteLine($"map list: the report on {report.Token} didn't go: {ex.Message}");
                popup.Inform($"the report couldn't be sent ({Why(ex)}).\n\n{MapLicence.ReportLine}");
            }, () => { });
        }
    }
}
