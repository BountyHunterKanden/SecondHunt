using System;

namespace MphRead
{
    // -backdropclocktest [arena]: the menu backdrop's room has no match clock (CampaignHost.StartMenuBackdrop). It loads
    // as a Battle, whose clock (7:00, or the last match's time limit) used to run out behind the menus and end the
    // "match": the room stopped stepping while it kept drawing (owner 2026-12-10, Odin: map frozen, holiday bells off,
    // exactly 7 minutes after the backdrop loaded). The control puts a clock back and shows that freeze.
    internal static class MenuBackdropClockTest
    {
        public static void Run(string[] args)
        {
            if (!ToolPaths.UseDesktopExtraction())
            {
                return;
            }
            string arena = args.Length > 1 ? args[1] : "MP3 PROVING GROUND";
            bool pass = true;
            void Check(string what, bool ok)
            {
                Console.WriteLine($"  {(ok ? "PASS" : "FAIL")}  {what}");
                pass &= ok;
            }
            var host = MphRecomp.Campaign.CampaignHost.StartMenuBackdrop(arena, 640, 360);
            try
            {
                Check($"{arena}: no match clock after load (MatchTime {GameState.MatchTime})", GameState.MatchTime < 0);
                const int Steps = 1200; // 20 s of backdrop
                for (int i = 0; i < Steps; i++) host.StepBackdrop();
                Check($"after {Steps / 60} s of steps: still in progress (state {GameState.MatchState}), clock {GameState.MatchTime}",
                    GameState.MatchState == MatchState.InProgress && GameState.MatchTime < 0);
                // control: a clock with a second left (as the old backdrop had after 6:59) ends it, which froze the room
                GameState.MatchTime = 1;
                for (int i = 0; i < 120; i++) host.StepBackdrop();
                Check($"control: with a 1 s clock the match ends (state {GameState.MatchState}) = the freeze this fixes",
                    GameState.MatchState != MatchState.InProgress);
            }
            finally
            {
                host.Dispose();
            }
            Console.WriteLine(pass ? "BACKDROPCLOCKTEST PASS" : "BACKDROPCLOCKTEST FAIL");
            Environment.ExitCode = pass ? 0 : 1;
        }
    }
}
