using System;
using System.IO;
using MphRead.Entities;
using MphRecomp.Campaign;
using MphRecomp.Multiplayer;

namespace MphRead
{
    // -p8scoreboard [seats=8] [mode=Battle] [arena=MP3 PROVING GROUND] [tag=] [points=37,0,...] [ping=45,120,999,...] [deaths=...]: the match's GAME OVER scoreboard
    // (PlayerHud DrawScoreboard, MatchState.Ending) with N seats (bots fill), software-rendered like -huddialog; points= sets
    // each seat's points at game over (seat order; teams 2v2: even seats team 1) and prints the result order
    // -> extract_out/p8_results/scoreboard_<mode>_<seats>p[_tag].png (milestone P8: 5-8 rows)
    // teams=0,0,2,2,1,1,3,3: each seat's team (issue 18, 4 teams); live=1: the board held up mid-match (Select, with the
    // clock) instead of GAME OVER (2026-12-06)
    // heads=a.png,,b.png: seats' HD portraits, composed as the app does (empty = the game's); names=A,B,...: seats' names;
    // view=1440x1080: the screen's size (12-25)
    internal static class P8ScoreboardTool
    {
        public static void Run(string[] args)
        {
            if (!ToolPaths.UseDesktopExtraction())
            {
                return;
            }
            int seats = 8;
            GameMode mode = GameMode.Battle;
            string arena = "MP3 PROVING GROUND", tag = "";
            int[]? points = null, pings = null, deaths = null, teams = null;
            bool live = false;
            string[] heads = Array.Empty<string>(), names = Array.Empty<string>();
            int viewW = 1920, viewH = 1080;
            foreach (string arg in args[1..])
            {
                if (arg.StartsWith("seats=")) seats = Int32.Parse(arg[6..]);
                else if (arg.StartsWith("mode=")) mode = Enum.Parse<GameMode>(arg[5..], ignoreCase: true);
                else if (arg.StartsWith("arena=")) arena = arg[6..];
                else if (arg.StartsWith("tag=")) tag = "_" + arg[4..];
                else if (arg.StartsWith("points=")) points = Array.ConvertAll(arg[7..].Split(','), Int32.Parse);
                else if (arg.StartsWith("ping=")) pings = Array.ConvertAll(arg[5..].Split(','), Int32.Parse); // per seat, ms (-1 none)
                else if (arg.StartsWith("deaths=")) deaths = Array.ConvertAll(arg[7..].Split(','), Int32.Parse);
                else if (arg.StartsWith("teams=")) teams = Array.ConvertAll(arg[6..].Split(','), Int32.Parse);
                else if (arg == "live=1") live = true;
                else if (arg.StartsWith("heads=")) heads = Array.ConvertAll(arg[6..].Split(','), h => h == "" ? "" : Path.GetFullPath(h));
                else if (arg.StartsWith("names=")) names = arg[6..].Split(',');
                else if (arg.StartsWith("view=")) (viewW, viewH) = (Int32.Parse(arg[5..].Split('x')[0]), Int32.Parse(arg[5..].Split('x')[1]));
            }
            string outDir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "extract_out", "p8_results"));
            Directory.CreateDirectory(outDir);
            MatchSettings settings = MatchSettings.Quick(mode, arena, Hunter.Samus, seats - 1, 2);
            settings.TimeLimitSeconds = live ? 300 : 20;
            for (int i = 0; teams != null && i < teams.Length && i < settings.Players.Count; i++) settings.Players[i].Team = teams[i];
            using CampaignHost host = CampaignHost.StartMatch(settings, collectDrawItems: true, viewWidth: viewW, viewHeight: viewH);
            var input = new CampaignInput { SelectWeapon = BeamType.None };
            int f = 0;
            for (; f < (live ? 600 : 60 * 60) && GameState.MatchState != MatchState.Ending; f++)
            {
                // (live: PRESS FIRE TO BEGIN tapped past, as -primehud does)
                input.Buttons = live && f % 20 < 2 && MphRead.Formats.CameraSequence.Current?.IsIntro == true ? CampaignButtons.Shoot : CampaignButtons.None;
                host.Step(input);
            }
            input.Buttons = CampaignButtons.None;
            if (live) PlayerEntity.HostScoreboardHeld = true;
            if (points != null)
            {
                for (int i = 0; i < points.Length && i < seats; i++) GameState.Points[i] = points[i];
                GameState.UpdateState(voices: false);
            }
            for (int i = 0; i < 30; i++) host.Step(input);
            for (int i = 0; deaths != null && i < deaths.Length && i < seats; i++) GameState.Deaths[i] = deaths[i];
            for (int i = 0; pings != null && i < pings.Length && i < seats; i++) PlayerEntity.HostSeatPingMs[i] = pings[i];
            if (pings != null || deaths != null) host.Step(input);
            if (points != null)
            {
                Console.WriteLine("  result order: " + String.Join(" ", Array.ConvertAll(GameState.ResultSlots[..GameState.ActivePlayers],
                    s => $"seat{s}(team{PlayerEntity.Players[s].TeamIndex + 1},{GameState.Points[s]})")));
            }
            for (int i = 0; i < names.Length && i < seats; i++) if (names[i] != "") GameState.Nicknames[i] = names[i];
            for (int i = 0; i < heads.Length && i < seats; i++)
            {
                if (heads[i] == "") continue;
                byte[] head = MphRecomp.Import.PngOut.Read(heads[i], out int w, out int h);
                PlayerEntity.Players[i].HostPortrait = MphRecomp.Frontend.HudPortraits.Compose(head, w, h);
            }
            if (live || heads.Length > 0 || names.Length > 0) host.Step(input);
            string file = Path.Combine(outDir, $"scoreboard_{mode}_{seats}p{tag}{(live ? "_live" : "")}.png");
            CampaignSim.RenderHud(host.Scene, viewW, viewH, file);
            Console.WriteLine($"  {mode} {seats} seats, ending at frame {f}, MaxPlayers {PlayerEntity.MaxPlayers}, {host.Scene.HudItemCount} HUD items -> {file}");
        }
    }
}
