using System;
using System.Collections.Generic;

namespace MphRead
{
    // The server an online test talks to. These tests sign in made-up hunters and open real games, so they never pick the
    // live server by themselves: no server= used to mean live, and twice (2026-12) a batch of tests ran against it
    // unnoticed. Name it to use it: server=ws://127.0.0.1:<port>/v1/ws (a local SecondHunt.Server), the test hub's, or, with
    // the owner's OK, the live one's.
    internal static class ToolServer
    {
        public static Uri Of(Dictionary<string, string> args)
        {
            if (args.TryGetValue("server", out string? server) && server.Length > 0)
            {
                var uri = new Uri(server);
                MphRecomp.Frontend.RecompMenus.OnlineServerOverride = uri.ToString(); // (the menus too, not just the tool's own client)
                return uri;
            }
            Console.WriteLine("FAIL: this test needs server=<address>, e.g. server=ws://127.0.0.1:8080/v1/ws (a local SecondHunt.Server). "
                + "It never picks the live server by itself.");
            Environment.Exit(2);
            throw new InvalidOperationException();
        }
    }
}
