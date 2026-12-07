using System;
using System.Collections.Generic;
using System.Linq;
using MphRead.Entities;
using MphRead.Formats;
using MphRecomp.Campaign;
using MphRecomp.Multiplayer;
using OpenTK.Mathematics;
using MphRecomp.Arenas;

namespace MphRead
{
    // Bot move solver P1 (docs/BOT_MOVE_SOLVER.md): for every link of an arena's route graph, the cheapest move off a short
    // menu (walk, coast in, jumps, run-ups, roll, lift waits) that gets a player from the link's start to its end, tried from
    // a few start spots. No game change: the player driven is the human seat, through the same CampaignInput a pad gives it
    // (same physics as a bot's), and "got there" is the AI's own in-range check (IsNodeInRange) redone here. The bot seat
    // is kept only for its route graph and taken out of play.
    //
    //   -botprobe linksolve arena=vanilla hunters=samus [linklist=<tsv: arena, link#>] [linkdebug=<n,..>] [out=<path>]
    //
    // One line per link: S arena hunter link# from to fromType toType len dy move param pass valid frames.
    // move "none" = nothing on the menu got there from any start spot (the owner's list).
    internal static partial class BotProbe
    {
        private static string? SolveList; // linklist=: only these links (arena<TAB>link#; a links_on.tsv works)

        private static string? SolveTable; // movetable=write: the arena's bot_moves.tsv (BotMoveTable) from this solve
        private static int SolveCapSeconds; // solvecap=<s>: stop a link's menu after this much play time (0 = no cap)
        private static string? SolvePart; // linkpart=k/n: only links with number % n == k
        private static int SolveWorkerIndex; // worker=k (movetable=worker)
        private static int SolveWorkers = 6; // workers=N (movetable=parallel)

        private static readonly System.Reflection.FieldInfo PadTimeField = typeof(PlayerEntity).GetField("_timeSinceJumpPad",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!; // (PadSolve)

        private static Dictionary<string, HashSet<int>>? _solveListed;

        private static int _checkArenas, _checkShipped;

        private static void LinkSolve(MatchSettings settings, RoomMetadata arena, List<string> lines)
        {
            // movetable=check: which table this arena's graph has (made here, shipped with the app, or none); no solve
            if (SolveTable == "check")
            {
                string? at = BotMoveTable.ArenaDir(arena.Id);
                var found = at == null ? null : BotMoveTable.Lines(at);
                Console.WriteLine($"MOVETABLE\t{arena.InGameName}\t{(at == null ? "-" : BotMoveTable.Stamp(at))}\t{found?.Where ?? "none"}\t{(found?.Complete == true ? "done" : "-")}"
                    + $"\t{(found?.Lines.Count ?? 1) - 1} links\t{BotMoveTable.For(arena.Id)?.Count ?? 0} moves\tneeds solve {BotMoveTable.NeedsSolve(arena.Id)}\t{(at == null ? "" : BotMoveTable.StampParts(at))}\t{(at == null ? "" : BotMoveTable.InfoParts(at))}");
                // the release check: every imported arena has a shipped table for today's import (exit code 3 if not)
                if (at != null)
                {
                    _checkArenas++;
                    bool shipped = BotMoveTable.HasShipped(at);
                    if (shipped) _checkShipped++;
                    Console.WriteLine($"MOVETABLE SHIPPED so far {_checkShipped}/{_checkArenas}"
                        + (shipped ? "" : $": NONE for {arena.InGameName} (solve it again and copy the table, docs/BOT_MOVE_SOLVER.md Ship rule)"));
                    Environment.ExitCode = _checkShipped == _checkArenas ? 0 : 3;
                }
                return;
            }
            if (SolveList != null && _solveListed == null)
            {
                _solveListed = new Dictionary<string, HashSet<int>>();
                foreach (string row in System.IO.File.ReadLines(SolveList))
                {
                    string[] c = row.Split('\t');
                    if (c.Length >= 2 && Int32.TryParse(c[1], out int n) && (c.Length < 5 || c[4] == "failing"))
                    {
                        if (!_solveListed.TryGetValue(c[0], out HashSet<int>? set))
                        {
                            _solveListed[c[0]] = set = new HashSet<int>();
                        }
                        set.Add(n);
                    }
                }
            }
            HashSet<int>? listed = null;
            if (_solveListed != null && !_solveListed.TryGetValue(arena.InGameName, out listed))
            {
                return; // nothing listed in this arena
            }
            // the solve itself is Core's (MphRecomp.Arenas.BotMoveSolver, 12-03: the device runs the same one on its
            // own import); this prints its S lines and, with movetable=write, keeps the arena's table
            if (SolveTable == "parallel" || SolveTable == "worker")
            {
                // any-map plan A5 (12-04): the import's split solve, PC side. parallel = this process starts N
                // copies of itself as workers (movetable=worker worker=k) and merges; worker = one of them
                var sw = System.Diagnostics.Stopwatch.StartNew();
                string? why;
                if (SolveTable == "worker")
                {
                    why = BotMoveSolver.SolveWorker(arena.Id, SolveWorkerIndex, Console.WriteLine, capSeconds: SolveCapSeconds);
                }
                else
                {
                    string[] args = Environment.GetCommandLineArgs();
                    BotMoveSolver.StartWorker = (room, k) =>
                    {
                        var psi = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false };
                        if (args[0].EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) psi.ArgumentList.Add(args[0]);
                        foreach (string a in args.Skip(1).Where(a => !a.StartsWith("movetable=") && !a.StartsWith("workers="))) psi.ArgumentList.Add(a);
                        psi.ArgumentList.Add("movetable=worker");
                        psi.ArgumentList.Add($"worker={k}");
                        psi.RedirectStandardOutput = true;
                        var p = System.Diagnostics.Process.Start(psi)!;
                        p.OutputDataReceived += (_, e) => { if (e.Data != null && e.Data.Contains(" worker ")) Console.WriteLine($"  [w{k}] {e.Data}"); };
                        p.BeginOutputReadLine();
                    };
                    why = BotMoveSolver.SolveParallel(arena.Id, SolveWorkers, Console.WriteLine, capSeconds: SolveCapSeconds);
                }
                Console.WriteLine($"  {SolveTable} solve {arena.InGameName}: {why ?? "done"} in {sw.Elapsed.TotalSeconds:0.0} s, {BotMoveSolver.FramesPlayed} frames here, peak working set {System.Diagnostics.Process.GetCurrentProcess().PeakWorkingSet64 / 1048576} MB");
                return;
            }
            if (SolveTable == "device")
            {
                // the device's own entry (SolveArena: resumable, written as it goes), timed here
                var sw = System.Diagnostics.Stopwatch.StartNew();
                string? why = BotMoveSolver.SolveArena(arena.Id, Console.WriteLine, capSeconds: SolveCapSeconds);
                Console.WriteLine($"  device solve: {why ?? "done"} in {sw.Elapsed.TotalSeconds:0.0} s, peak working set {System.Diagnostics.Process.GetCurrentProcess().PeakWorkingSet64 / 1048576} MB");
                return;
            }
            if (Environment.GetEnvironmentVariable("MPH_SOLVE_STATS") == "1")
            {
                BotMoveSolver.Stats = true;
            }
            if (Int32.TryParse(Environment.GetEnvironmentVariable("MPH_SOLVE_TRYRESET"), out int tryReset))
            {
                BotMoveSolver.TryReset = tryReset; // 0 off, 1 part (default), 2 whole match
            }
            int total = 0, solved = 0, tried = 0;
            var byMove = new Dictionary<string, int>();
            var table = new List<(int, int, string?, string?)>();
            var clock = System.Diagnostics.Stopwatch.StartNew();
            var options = new BotMoveSolver.Options
            {
                CapSeconds = SolveCapSeconds,
                Only = listed == null && LinkDebugSet.Count == 0 && SolvePart == null ? null
                    : n => (listed == null || listed.Contains(n)) && (LinkDebugSet.Count == 0 || LinkDebugSet.Contains(n))
                        && (SolvePart == null || n % Int32.Parse(SolvePart.Split('/')[1]) == Int32.Parse(SolvePart.Split('/')[0])),
                Debug = n => LinkDebugSet.Contains(n),
                Log = Console.WriteLine,
                PrintNodes = Environment.GetEnvironmentVariable("MPH_SOLVE_NODES") == "1",
            };
            string hunter = "Samus";
            double lapAt = 0; // wall time per link (12-04: where the solve time goes)
            BotMoveSolver.Solve(settings, options, link =>
            {
                double lap = clock.Elapsed.TotalSeconds - lapAt;
                lapAt = clock.Elapsed.TotalSeconds;
                total = Math.Max(total, link.Number);
                tried++;
                hunter = PlayerEntity.Players[0].Hunter.ToString();
                string moveName = link.Best?.Name ?? "none";
                if (link.Best != null)
                {
                    solved++;
                }
                byMove[moveName] = byMove.GetValueOrDefault(moveName) + 1;
                table.Add((link.From.Id, link.To.Id, link.Best?.ToString(), link.Next?.ToString()));
                NodeData3 from = link.From, to = link.To;
                lines.Add($"S\t{arena.InGameName}\t{hunter}\t{link.Number}\t{from.Id}\t{to.Id}\t{from.NodeType}\t{to.NodeType}"
                    + $"\t{(to.Position - from.Position).Length:0.0}\t{to.Position.Y - from.Position.Y:0.0}"
                    + $"\t{moveName}\t{link.Best?.Param ?? "-"}\t{link.Pass}\t{link.Valid}\t{link.Seconds:0.00}\t{link.Closest:0.0}\t{to.MaxDistance:0.0}\t{link.Via}"
                    + $"\t{link.Flags}\t{link.WalkEnd}\t{link.Next?.ToString() ?? "-"}\t{lap:0.000}");
            });
            lines.Add($"{arena.InGameName,-21} | {hunter,-8} links {total}, tried {tried}, solved {solved}: "
                + String.Join(" ", byMove.OrderBy(k => k.Key).Select(k => $"{k.Key} {k.Value}")));
            Console.WriteLine(lines[^1]);
            Console.WriteLine($"  solve time {clock.Elapsed.TotalSeconds:0.0} s, managed memory {GC.GetTotalMemory(false) / 1048576} MB, peak working set {System.Diagnostics.Process.GetCurrentProcess().PeakWorkingSet64 / 1048576} MB"
                + (BotMoveSolver.FreshLinks ? $", restoring {BotMoveSolver.RestoreMs / 1000:0.0} s" : ""));
            if (SolveTable == "write" && options.Only == null)
            {
                string? dir = BotMoveTable.ArenaDir(arena.Id);
                if (dir == null)
                {
                    Console.WriteLine($"  movetable: {arena.InGameName} has no arena.json (not an imported arena), not written");
                }
                else
                {
                    BotMoveTable.Write(dir, table, $"{table.Count} links, {solved} solved, cap {SolveCapSeconds} s, PC Tools {DateTime.Now:yyyy-MM-dd HH:mm}");
                    Console.WriteLine($"  movetable: wrote {table.Count} links ({solved} moves) to {dir}");
                }
            }
        }
    }
}
