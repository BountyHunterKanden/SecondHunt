using System;
using System.IO;
using System.Linq;
using MphRecomp.Arenas;

namespace MphRead
{
    // Bot paths plan "cook, check, ship, play" (docs/BOT_MATCH_BEHAVIOUR_PLAN.md), step 3: the bridge search. It was here
    // ([bot-bridge-search] 12-06) and now is the cook's own step in Core, ArenaCook.Search (12-07 [bot-cook-ship]); this runs
    // it on one imported arena (made with NAVCOOK_SAVE=1, so it has its nav_cook.txt, and a finished stored-move table for
    // its dead links) and, with write, writes the proven links as <out>/<archive>.tsv for Arenas/BotBridges.
    internal static partial class NavCookTest
    {
        static void Bridge(string room, string outDir, int cap, bool write)
        {
            var proven = ArenaCook.Search(room, outDir, Console.WriteLine, cap);
            if (!write) return;
            EchoesArena.Def def = EchoesArena.All.First(d => d.Room == room);
            string file = Path.Combine(outDir, def.Archive + ".tsv");
            ArenaCook.WriteShipped(file, room, proven, $"PC Tools {DateTime.Now:yyyy-MM-dd HH:mm}");
            Console.WriteLine($"BRIDGEWRITE;{room};{proven.Count} links;{file}");
        }
    }
}
