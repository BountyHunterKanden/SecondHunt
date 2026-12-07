using System;
using System.Diagnostics;
using MphRead.Entities;
using MphRecomp.Campaign;
using MphRecomp.Multiplayer;

namespace MphRead
{
    // -rankstarstest: the match scoreboard's rank stars (GameState.Stars, drawn by PlayerHud / PlayerScoreboard8) follow each
    // seat's Hunter License level as the lobby carried it (rank audit 2026-12-03, Discord: everyone showed one star because
    // nothing set them). A headless 5-seat match: levels 3, 1, a bot, 4, and an unknown (-1). Needs the desktop extraction
    internal static class RankStarsTest
    {
        public static void Run()
        {
            Trace.Listeners.Clear(); // MphRead's Debug.Asserts would end this Debug process (as ReplayTest)
            if (!ToolPaths.UseDesktopExtraction())
            {
                return;
            }
            var settings = new MatchSettings { Mode = GameMode.Battle, Arena = MatchArenas.Find("Combat Hall")!.Name,TimeLimitSeconds = 60, LocalSeat = 0 };
            settings.Players.Add(new MatchPlayer { Hunter = Hunter.Samus, Nickname = "P1", RankLevel = 3 });
            settings.Players.Add(new MatchPlayer { Hunter = Hunter.Kanden, Nickname = "P2", RankLevel = 1, Remote = true });
            settings.Players.Add(new MatchPlayer { Hunter = Hunter.Trace, Bot = true, BotLevel = 0, RankLevel = -1 });
            settings.Players.Add(new MatchPlayer { Hunter = Hunter.Sylux, Nickname = "P4", RankLevel = 4, Remote = true });
            settings.Players.Add(new MatchPlayer { Hunter = Hunter.Noxus, Nickname = "P5", RankLevel = -1, Remote = true });
            int[] want = { 3, 1, 0, 4, 0 };
            Array.Fill(GameState.Stars, 9); // (anything left from before shows up)
            using CampaignHost host = CampaignHost.StartMatch(settings);
            int fails = 0;
            for (int i = 0; i < want.Length; i++)
            {
                bool ok = GameState.Stars[i] == want[i];
                if (!ok) fails++;
                Console.WriteLine($"{(ok ? "PASS" : "FAIL")} seat {i} ({settings.Players[i].Nickname ?? "bot"}, level {settings.Players[i].RankLevel}): stars {GameState.Stars[i]} (want {want[i]})");
            }
            Console.WriteLine(fails == 0 ? "rankstarstest PASS" : $"rankstarstest FAIL ({fails})");
            Environment.ExitCode = fails == 0 ? 0 : 1;
        }
    }
}
