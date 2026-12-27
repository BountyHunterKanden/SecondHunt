using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using MphRecomp.Campaign;
using MphRecomp.Multiplayer;
using MphRecomp.Multiplayer.Net;
using MphRecomp.Online;

namespace MphRead
{
    // -onlinetest served=hub (docs/DEDICATED_SERVERS.md D3): the whole served path. The local server runs with --matchhost
    // (SecondHuntMatchHost, built to SecondHunt.MatchHost/bin/Served/net9.0, or SECONDHUNT_MATCHHOST); joiner 1 opens a
    // served game and owns its lobby (-onlinejoin owner=: rules + bots by OWNER SETTINGS, then START once everyone's in),
    // joiners 2..players= join it; the match runs in the match host process. PASS = every device played to the end with
    // the same scoreboard, the server says the game was served and took the match host's result.
    internal static partial class OnlineMatchTool
    {
        internal static string MatchHostExe() => Environment.GetEnvironmentVariable("SECONDHUNT_MATCHHOST") is { Length: > 0 } exe
            ? Path.GetFullPath(exe)
            : Path.GetFullPath(Path.Combine(typeof(OnlineMatchTool).Assembly.Location, "..", "..", "..", "..", "..",
                "SecondHunt.MatchHost", "bin", "Served", "net9.0", OperatingSystem.IsWindows() ? "SecondHuntMatchHost.exe" : "SecondHuntMatchHost"));

        // the match host's game files: this folder's paths.txt, or SECONDHUNT_MATCHHOST_DATA (a folder with its own paths.txt,
        // e.g. the pruned copy deploy.ps1 -GameData uploads)
        internal static string MatchHostData() => Environment.GetEnvironmentVariable("SECONDHUNT_MATCHHOST_DATA") is { Length: > 0 } dir
            ? Path.GetFullPath(dir) : Directory.GetCurrentDirectory();

        // SECONDHUNT_IMPORTS=<dir> (an in-app import's folder: arenas/<Key>/ + import/mp2.json, e.g. -importcheck arenas all
        // --out <dir>): this test, its joiners and the local server's match host all play the imported Echoes arenas from it,
        // as devices and the live server do, instead of the PC's staged copies
        private static string? Imports() => Environment.GetEnvironmentVariable("SECONDHUNT_IMPORTS") is { Length: > 0 } dir ? Path.GetFullPath(dir) : null;

        internal static void UseImports()
        {
            if (Imports() is string dir)
            {
                MphRecomp.Arenas.EchoesArena.ImportRoot = dir;
            }
        }

        // SECONDHUNT_HOST_IMPORTS=<dir>: the match host plays another import than the joiners (a player who updated the app but not
        // the arenas: 0.7.0 release sweep 12-25)
        internal static string ImportsArg() => (Environment.GetEnvironmentVariable("SECONDHUNT_HOST_IMPORTS") is { Length: > 0 } host ? Path.GetFullPath(host)
            : Imports()) is string dir ? $" --matchhost-args \"--imports {dir}\"" : "";

        private static void RunServedHub(Options o, Uri uri, List<(Process, List<string>)> joiners)
        {
            string dll = typeof(OnlineMatchTool).Assembly.Location;
            string? ownerCode = null; // (invite=1: the last joiner befriends the owner by it)
            string Args(int i, string game) => $"\"{dll}\" -onlinejoin server={uri} index={i} hunter={JoinerHunters[(i - 1) % JoinerHunters.Length]} "
                + $"time={o.Time.ToString(CultureInfo.InvariantCulture)} leave={(i == o.Players ? o.Leave : 0).ToString(CultureInfo.InvariantCulture)}"
                + (i == 1 ? $" owner={o.Players} bots={o.Bots} level={o.Level} mode=\"{o.Mode}\" arena=\"{o.Arena}\"" : $" game={game}")
                + (o.Maps != null ? $" maps=\"{(i == 1 ? o.Maps : Path.Combine(o.Maps, "guest" + i))}\"" : "")
                + (o.Loss > 0 ? $" loss={(o.Loss * 100).ToString(CultureInfo.InvariantCulture)}" : "")
                + (o.Jitter > 0 ? $" jitter={o.Jitter}" : "")
                + (o.Replays != false ? " replays=1" + (o.Live == false ? " live=0" : "") : "")
                + (o.Ball ? " ball=1" : "") + (o.AltFixOff ? " altfix=0" : "") + (o.SmoothOff ? " smooth=0" : "") + o.Fwd
                + (!MphRecomp.Multiplayer.Net.ClientPrediction.ClientPushes ? " clientpush=0" : "")
                + (o.Duel ? (i == 1 ? " duel=runner" : " duel=shooter") + (o.Push ? " push=1" : "") : "") // (the match host's recording to each joiner, OnlineServedReplay.cs)
                + (o.Matches > 1 ? $" matches={o.Matches}" + (o.OwnerLeave ? " ownerleave=1" : "") : "")
                + (o.Invite && i == 1 ? " invite=1" : "") + (o.Invite && i == o.Players ? $" inviter={ownerCode}" : "")
                // chars=1: joiners 2-5 play the extra characters (Trooper, Dark Samus, Zero Suit, Sylux) on the server's match host
                + (o.Chars && i >= 2 && i <= Characters.All.Count ? $" hunter={Characters.All[i - 1].Base} character={Characters.All[i - 1].Id}" : "")
                // rejoin=: the last joiner vanishes mid-match and comes back as a restarted app (a held seat on the server)
                + (o.Rejoin > 0 && i == o.Players ? $" rejoin={o.Rejoin.ToString(CultureInfo.InvariantCulture)} rejoinwait="
                    + o.RejoinWait.ToString(CultureInfo.InvariantCulture) : "");
            var ownerOut = new List<string>();
            joiners.Add((Start(Environment.ProcessPath!, Args(1, ""), ownerOut), ownerOut));
            string? game = null;
            var clock = Stopwatch.StartNew();
            while (game == null && clock.ElapsedMilliseconds < 30000)
            {
                lock (ownerOut)
                {
                    game = ownerOut.FirstOrDefault(l => l.StartsWith("OWNERGAME ", StringComparison.Ordinal))?[10..].Trim();
                    ownerCode = ownerOut.FirstOrDefault(l => l.StartsWith("OWNERCODE ", StringComparison.Ordinal))?[10..].Trim();
                }
                Thread.Sleep(50);
            }
            if (game == null)
            {
                Console.WriteLine("served: the owner opened no served game");
                return;
            }
            Console.WriteLine($"served: game {game}, owned by joiner 1");
            for (int i = 2; i <= o.Players; i++)
            {
                var output = new List<string>();
                joiners.Add((Start(Environment.ProcessPath!, Args(i, game), output), output));
            }
        }

        // -onlinejoin owner=: open a served game (the server must serve it) and say its id; invite=1: one seat short (the last
        // joiner comes by invite), and a friend request is answered with a friend link and an invite
        private static GameMsg OwnServedGame(Options o, OnlineClient online)
        {
            if (o.Invite)
            {
                online.EventReceived += m =>
                {
                    if (m is RequestEvent { Kind: LinkKind.Friend } asked)
                    {
                        string code = asked.From.Code;
                        _ = System.Threading.Tasks.Task.Run(async () =>
                        {
                            await online.RequestAsync<OkMsg>(new AddReq { Code = code });
                            await online.RequestAsync<OkMsg>(new InviteReq { Code = code });
                            Console.WriteLine($"joiner {o.Index}: invited {code}");
                        });
                    }
                };
            }
            GameMsg game = Wait(online.RequestAsync<GameMsg>(new HostGameReq
            {
                Info = new GameInfo
                {
                    Mode = o.Mode.Replace(" ", ""), Arena = o.Arena, MaxPlayers = o.Invite ? o.Owner - 1 : o.Owner, Public = true, Version = VersionKey,
                    Rules = $"{o.Time:0} s", Served = true,
                },
            }));
            Console.WriteLine($"joiner {o.Index}: {online.Me} opened game {game.Game.Id}, served {game.Game.Info.Served}, relay slot {game.Relay.Slot}");
            if (!game.Game.Info.Served)
            {
                throw new InvalidOperationException("the server didn't serve the game");
            }
            Console.WriteLine($"OWNERCODE {online.Me.Code}");
            Console.WriteLine($"OWNERGAME {game.Game.Id}");
            return game;
        }

        // 9.3 S1 maps=: this joiner's map link, as the app's (MapShareLink.Default follows OnlineMatch.Current, which a
        // tool joiner has none of)
        private static MphRecomp.Arenas.Editor.MapShareLink? s_mapLink;

        private static Timer StartMapLink(NetMatchSession net)
        {
            var link = new MphRecomp.Arenas.Editor.MapShareLink(() => net, MphRecomp.Arenas.Editor.MapShareLink.LobbyArena,
                MphRecomp.Arenas.Editor.MapShare.Has, (bytes, token) => MphRecomp.Arenas.Editor.MapShare.Store(bytes, token),
                MphRecomp.Arenas.Editor.MapShare.Bytes, MphRecomp.Arenas.Editor.MapShareLink.AddArena, MphRecomp.Arenas.Editor.MapShare.Title,
                MphRecomp.Arenas.Editor.MapShare.Learn, MphRecomp.Arenas.Editor.MapShare.PackMissing, MphRecomp.Arenas.Editor.MapShare.PackBytes,
                MphRecomp.Arenas.Editor.MapShare.StorePack);
            s_mapLink = link;
            return new Timer(_ => link.Tick(), null, MphRecomp.Arenas.Editor.MapShareLink.TickMs, MphRecomp.Arenas.Editor.MapShareLink.TickMs);
        }

        // the owner's lobby: its rules and bots (one SETTINGS), then START once owner= players are in (90 s at most)
        private static bool OwnerSetup(Options o, NetMatchSession net)
        {
            GameMode mode = Enum.Parse<GameMode>(o.Mode.Replace(" ", ""), ignoreCase: true);
            // (9.3 S1: a custom map is its SHMAP_ token)
            string arena = MphRecomp.Arenas.Editor.MapShare.IsToken(o.Arena) ? o.Arena : MatchArenas.Find(o.Arena)!.Name;
            MatchSettings rules = MatchSettings.Quick(mode, arena, Hunter.Samus, o.Bots, o.Level);
            rules.TimeLimitSeconds = o.Time;
            var clock = Stopwatch.StartNew();
            bool sent = false;
            string? lastWait = null;
            while (clock.ElapsedMilliseconds < 90000)
            {
                MatchSettings? lobby = net.OwnerLobby();
                if (lobby != null && !sent)
                {
                    net.OwnerRules(rules, bots: true);
                    sent = true;
                }
                if (lobby != null && sent && lobby.Players.Count(p => !p.Bot) >= o.Owner
                    && lobby.Players.Count(p => p.Bot) == Math.Min(o.Bots, MatchSettings.MaxSeats - o.Owner)
                    && lobby.Mode == mode && lobby.TimeLimitSeconds == o.Time)
                {
                    // 9.3 S1: as the app's START (OnlineMenus.TryStart): wait while the match host says someone (or itself)
                    // still gets the custom map
                    if (MphRecomp.Arenas.Editor.MapShare.IsToken(arena)
                        && s_mapLink?.ServedLacking(arena) is { Count: > 0 } lacking)
                    {
                        string wait = MphRecomp.Arenas.Editor.MapShareLink.WaitText(arena, lacking, s_mapLink)?.Replace('\n', ' ') ?? "";
                        if (wait != lastWait) Console.WriteLine($"joiner {o.Index}: START waits: {wait}");
                        lastWait = wait;
                        if (s_mapLink.ServedRefusal(arena) != null) return false;
                        Thread.Sleep(50);
                        continue;
                    }
                    // teams= (issue 18, 12-03): the owner's TEAM on each seat (OwnerEdit), START once the lobby shows them
                    if (o.Teams != null && Enumerable.Range(0, Math.Min(o.Teams.Length, lobby.Players.Count))
                        .Any(i => lobby.TeamAssignment()[i] != o.Teams[i]))
                    {
                        if (clock.ElapsedMilliseconds % 1000 < 60)
                        {
                            // (one seat per round, as the app's TEAM presses: each owner edit sends the whole lobby it has)
                            int[] now = lobby.TeamAssignment();
                            int seat = Enumerable.Range(0, Math.Min(o.Teams.Length, lobby.Players.Count)).First(i => now[i] != o.Teams[i]);
                            net.SetTeam(seat, o.Teams[seat]);
                            if (clock.ElapsedMilliseconds % 5000 < 60) Console.WriteLine($"joiner {o.Index}: teams now {string.Join(",", lobby.TeamAssignment())} (set {string.Join(",", lobby.Players.Select(p => p.Team))}), asking {string.Join(",", o.Teams)}");
                        }
                        Thread.Sleep(50);
                        continue;
                    }
                    if (o.Teams != null) Console.WriteLine($"joiner {o.Index}: teams {string.Join(",", lobby.TeamAssignment())}");
                    Console.WriteLine($"joiner {o.Index}: lobby ready ({lobby.Players.Count} seats: "
                        + string.Join(", ", lobby.Players.Select(p => $"{p.Hunter}{(p.Bot ? $" bot{p.BotLevel}" : "")}")) + "), START");
                    net.SendStart();
                    return true;
                }
                if (lobby != null && sent && clock.ElapsedMilliseconds % 3000 < 60)
                {
                    net.OwnerRules(rules, bots: true); // (UDP: again until the LOBBY shows it)
                }
                Thread.Sleep(50);
            }
            Console.WriteLine($"joiner {o.Index}: FAIL the lobby never filled ({net.Status})");
            return false;
        }

        // matches= (PLAY AGAIN): the lobby again (this player's LOOK says it's back), then the next match; whoever owns the
        // lobby now STARTs it once the others have had a few seconds to come back
        private static bool PlayAgain(Options o, NetMatchSession net, int match)
        {
            net.EndMatch();
            net.SetLook(o.Hunter, o.Character, o.Skin, choosing: false);
            var clock = Stopwatch.StartNew();
            long startAt = -1;
            while (!net.Started && !net.HostLeft && clock.ElapsedMilliseconds < 90000)
            {
                net.LobbyTick(inLobby: true);
                if (net.IsOwner && startAt < 0)
                {
                    startAt = clock.ElapsedMilliseconds + 8000;
                }
                if (net.IsOwner && clock.ElapsedMilliseconds >= startAt)
                {
                    Console.WriteLine($"joiner {o.Index}: match {match}: START ({net.OwnerLobby()?.Players.Count ?? 0} seats)");
                    net.SendStart();
                    startAt = clock.ElapsedMilliseconds + 5000;
                }
                Thread.Sleep(20);
            }
            if (!net.Started)
            {
                Console.WriteLine($"joiner {o.Index}: match {match}: no START ({net.Status})");
                return false;
            }
            CampaignHost host = CampaignHost.StartMatch(net.Settings!);
            var driver = new MatchNetDriver(net, host);
            RealTime(host, () => driver.Step(Brain(host)), o.Time + 25);
            Console.WriteLine($"joiner {o.Index}: match {match}: {host.Frame} frames as seat {net.Settings!.LocalSeat}, ended {host.Ended}");
            Console.WriteLine($"joiner {o.Index} match {match} scoreboard:\n" + MatchStatus.Scoreboard());
            host.Dispose();
            return true;
        }

        private static void ServedVerdict(Options o, List<string> serverOut, List<List<string>> outputs)
        {
            var lines = new List<string>();
            // each match's board on each device that played it: leave= (the last joiner) quit mid-match 1, its board is from
            // then; ownerleave=1: joiner 1 left after match 1
            string Board(List<string> output, string header)
            {
                lock (output)
                {
                    int at = output.FindIndex(l => l.Contains(header, StringComparison.Ordinal));
                    return at < 0 ? "" : string.Join("\n", output.Skip(at + 1).TakeWhile(l => l.StartsWith('#') || l.StartsWith("Battle")
                        || l.StartsWith("Capture") || l.StartsWith("Bounty") || l.StartsWith("Defender") || l.StartsWith("Nodes")
                        || l.StartsWith("Survival") || l.StartsWith("Prime")));
                }
            }
            List<string> boards = [];
            for (int match = 1; match <= o.Matches; match++)
            {
                List<string> these = outputs.Where((_, i) => !(o.Leave > 0 && i == outputs.Count - 1) && !(match > 1 && o.OwnerLeave && i == 0))
                    .Select(output => Board(output, match == 1 ? " scoreboard:" : $" match {match} scoreboard:")).ToList();
                if (these.Any(b => b.Length == 0))
                {
                    lines.Add($"FAIL match {match}: {these.Count(b => b.Length == 0)} device(s) printed no scoreboard");
                }
                else if (these.Distinct().Count() != 1)
                {
                    lines.Add($"FAIL match {match}: the devices' scoreboards differ");
                }
                boards.Add(these.FirstOrDefault() ?? "");
            }
            List<string> server;
            lock (serverOut)
            {
                server = serverOut.ToList();
            }
            // (server=: the live server; its side is in its journal, so only the devices are checked here)
            if (o.Server == null && !server.Any(l => l.Contains("served games: on", StringComparison.Ordinal)))
            {
                lines.Add("FAIL served games are off on the server: " + (server.FirstOrDefault(l => l.Contains("served games")) ?? "?"));
            }
            if (o.Server == null && !server.Any(l => l.Contains(": match host ready", StringComparison.Ordinal)))
            {
                lines.Add("FAIL no match host came up");
            }
            int results = server.Count(l => l.Contains(": result for", StringComparison.Ordinal));
            if (o.Server == null && o.Leave == 0 && results != o.Matches)
            {
                lines.Add($"FAIL the server took {results} result(s) from the match host, {o.Matches} match(es) played");
            }
            // invite=1: the invited last joiner joined the full game and the match host grew PLAYERS for it (a bot making way at 8)
            if (o.Invite && o.Server == null && !server.Any(l => l.Contains($"seats: {o.Players}", StringComparison.Ordinal)))
            {
                lines.Add($"FAIL invite: the match host never grew to {o.Players} players");
            }
            if (o.Invite && !outputs[^1].ToList().Any(l => l.Contains("invited; the game is full", StringComparison.Ordinal)))
            {
                lines.Add("FAIL invite: the invited player didn't join a full game");
            }
            if (o.OwnerLeave && !outputs.Skip(1).Any(output => { lock (output) { return output.Any(l => l.Contains("owns the lobby now")); } }))
            {
                lines.Add("FAIL nobody heard they own the lobby after the owner left");
            }
            // replays (default on): every joiner but a rejoin got the match host's recording of match 1, exact (the leaver its
            // cut-short copy, asked for as it left)
            if (o.Replays != false)
            {
                for (int i = 0; i < outputs.Count; i++)
                {
                    bool rejoiner = o.Rejoin > 0 && i == outputs.Count - 1;
                    if (rejoiner && !o.AskRejoin) continue;
                    string? line;
                    lock (outputs[i])
                    {
                        // askrejoin=1 (11-22): the rejoiner's cut-short copy as it quit, then its restarted app's whole match
                        var all = outputs[i].Where(l => l.StartsWith("REPLAY joiner ", StringComparison.Ordinal)).ToList();
                        line = rejoiner ? (all.Count == 2 && all[0].Contains(": exact,", StringComparison.Ordinal) ? all[1]
                            : $"{all.Count} REPLAY line(s), wanted the cut-short copy then the whole match: "
                                + string.Join(" / ", all).Replace(": exact,", ": exact;", StringComparison.Ordinal))
                            : all.FirstOrDefault();
                    }
                    if (line == null || !line.Contains(": exact,", StringComparison.Ordinal))
                    {
                        lines.Add($"FAIL joiner {i + 1}'s replay: {line ?? "no REPLAY line"}");
                    }
                    else
                    {
                        Console.WriteLine(line);
                    }
                    if (o.Live == false) continue;
                    // live (instant seek always): the match host's stream came in whole, under the saved file's key
                    lock (outputs[i])
                    {
                        // (a rejoiner's restarted app's, the last)
                        line = rejoiner ? outputs[i].LastOrDefault(l => l.StartsWith("LIVE joiner ", StringComparison.Ordinal))
                            : outputs[i].FirstOrDefault(l => l.StartsWith("LIVE joiner ", StringComparison.Ordinal));
                    }
                    if (line == null || !line.Contains(": OK:", StringComparison.Ordinal))
                    {
                        lines.Add($"FAIL joiner {i + 1}'s live stream: {line ?? "no LIVE line"}");
                    }
                    else
                    {
                        Console.WriteLine(line);
                    }
                }
            }
            Console.WriteLine("server (served lines):");
            foreach (string l in server.Where(l => l.Contains("served") || l.Contains("[match ")).TakeLast(40))
            {
                Console.WriteLine("  " + l);
            }
            for (int match = 1; match <= boards.Count; match++)
            {
                Console.WriteLine($"match {match} scoreboard:\n" + boards[match - 1]);
            }
            Console.WriteLine(lines.Count == 0 ? $"PASS served onlinetest: {o.Players} players + {o.Bots} bots, {o.Matches} match(es) ran on the server"
                + (o.OwnerLeave ? ", the owner left after the first and the next player ran the lobby" : "")
                : string.Join("\n", lines));
        }
    }
}
