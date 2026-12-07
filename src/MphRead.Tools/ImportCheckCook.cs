using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using MphRecomp.Arenas;
using MphRecomp.Import;

namespace MphRead
{
    // -importcheck arenas [Key|all] --out <dir> --cook [--mp2 disc] [--mp1 disc] [workers=N]
    // The bot paths cook in one pass (docs/BOT_MATCH_BEHAVIOUR_PLAN.md "cook, check, ship, play"; 12-07 [bot-cook-ship],
    // owner "just get us back on plan we need to stay on plan and not drift"). It replaces the nine steps done by hand:
    //   1. import (the in-app importer, as -importcheck) with no proven links, keeping each arena's cook graph
    //   2. solve each arena's stored-move table (its dead links), over worker processes as the device would
    //   3. the bridge search (ArenaCook.Search) per arena: its proven links go straight to the tree's Arenas/BotBridges
    //   4. import again, reading those lists (ArenaCook.BridgesDir), then solve again
    //   5. copy each table solved here to the tree's Arenas/BotMoves, and print each arena's check list
    // A rebuild of the app then ships both. Nothing else is written in the tree.
    internal static partial class ImportCheck
    {
        static void CookArenas(string[] args, string repo, string outRoot, List<ImportRecipe> recipes, string disc, string disc1, RecipeStore store)
        {
            var clock = Stopwatch.StartNew();
            string arenasDir = Path.Combine(repo, "src", "MphRecomp.Core", "Arenas");
            string bridgesDir = Path.Combine(arenasDir, "BotBridges"), movesDir = Path.Combine(arenasDir, "BotMoves");
            int workers = args.FirstOrDefault(a => a.StartsWith("workers=")) is { } w ? Int32.Parse(w[8..]) : 6;
            List<EchoesArena.Def> defs = recipes.Where(r => r.Kind == EchoesArena.ImportKind).Select(r => EchoesArena.All.First(d => d.Key == r.Name)).ToList();
            List<ImportRecipe> arenaRecipes = recipes.Where(r => r.Kind == EchoesArena.ImportKind).ToList();
            string scratch = Path.Combine(outRoot, "_cook");
            Directory.CreateDirectory(scratch);
            System.Diagnostics.Trace.Listeners.Clear();
            Console.WriteLine($"COOK; {defs.Count} arenas; out {outRoot}; tree {arenasDir}; {workers} workers");

            void Import(string pass)
            {
                var svc = new ImportService(outRoot, store);
                var progress = new HdProgress();
                var sw = Stopwatch.StartNew();
                List<ImportRecipe> p1 = arenaRecipes.Where(r => r.Game == "mp1").ToList(), p2 = arenaRecipes.Where(r => r.Game != "mp1").ToList();
                var items = new List<ImportItemInfo>();
                if (p1.Count > 0) items.AddRange(svc.Import("mp1", disc1, progress, default, p1.Select(r => r.Id).ToList()).Items);
                if (p2.Count > 0) items.AddRange(svc.Import("mp2", disc, progress, default, p2.Select(r => r.Id).ToList()).Items);
                Console.WriteLine($"COOK; {pass}: {items.Count(i => i.Status == ItemImportStatus.Complete)}/{items.Count} imported in {sw.Elapsed.TotalSeconds:0} s"
                    + string.Concat(items.Where(i => i.Status != ItemImportStatus.Complete).Select(i => $"; {i.Id} {i.Status} {i.Message}")));
                EchoesArena.ImportRoot = outRoot;
                EchoesArena.RegisterImported(outRoot);
            }

            // the table over worker processes (this tool's own linksolve worker, as -botprobe linksolve movetable=parallel)
            string[] self = Environment.GetCommandLineArgs();
            bool Solve(EchoesArena.Def d, string pass)
            {
                if (!BotMoveTable.NeedsSolve(d.Id)) { Console.WriteLine($"COOK; {pass} solve {d.InGameName}: table already done for this graph"); return false; }
                BotMoveSolver.StartWorker = (room, k) =>
                {
                    var psi = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = false, RedirectStandardOutput = true };
                    if (self[0].EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) psi.ArgumentList.Add(self[0]);
                    foreach (string a in new[] { "-botprobe", "linksolve", "bots=1", $"arena={d.InGameName}", "hunters=samus", "movetable=worker", $"worker={k}", $"fhroot={outRoot}" })
                    {
                        psi.ArgumentList.Add(a);
                    }
                    var p = Process.Start(psi)!;
                    p.OutputDataReceived += (_, e) => { };
                    p.BeginOutputReadLine();
                };
                var sw = Stopwatch.StartNew();
                string? why = BotMoveSolver.SolveParallel(d.Id, workers, Console.WriteLine);
                Console.WriteLine($"COOK; {pass} solve {d.InGameName}: {why ?? "done"} in {sw.Elapsed.TotalSeconds:0} s");
                return why == null;
            }

            // 1-3: no proven links in the graph; each table; the bridge search writes the tree's lists
            ArenaCook.UseShipped = false;
            ArenaCook.SaveCook = true;
            ArenaCook.BridgesDir = null;
            Import("import 1 (no proven links)");
            foreach (EchoesArena.Def d in defs) Solve(d, "1");
            foreach (EchoesArena.Def d in defs)
            {
                var proven = ArenaCook.Search(d.Room, scratch, Console.WriteLine);
                string file = Path.Combine(bridgesDir, d.Archive + ".tsv");
                if (proven.Count > 0) ArenaCook.WriteShipped(file, d.Room, proven, $"PC cook {DateTime.Now:yyyy-MM-dd HH:mm}");
                else if (File.Exists(file)) File.Delete(file);
                Console.WriteLine($"COOK; bridges {d.InGameName}: {proven.Count} proven links{(proven.Count > 0 ? $" -> {file}" : "")}");
            }

            // 4: import with the lists just written, its check list kept, then the tables again
            ArenaCook.SaveCook = false;
            ArenaCook.UseShipped = true;
            ArenaCook.BridgesDir = bridgesDir;
            var checks = new List<string>();
            TextWriter console = Console.Out;
            var tee = new LineTee(console, l => { if (l.Contains(": bot check: ")) checks.Add(l); });
            Console.SetOut(tee);
            try { Import("import 2 (with the proven links)"); }
            finally { Console.SetOut(console); }
            ArenaCook.BridgesDir = null;

            // 5: tables solved here go to the tree; the check list
            foreach (EchoesArena.Def d in defs)
            {
                // (a table already done in pass 1, when no proven link changed the graph, goes too: with a new solve version
                // it differs from the tree's; 12-07 [cook-fixes], Crossfire, Pipeline and Gallery were left out)
                Solve(d, "2");
                if (BotMoveTable.NeedsSolve(d.Id)) continue;
                string? dir = BotMoveTable.ArenaDir(d.Id);
                string local = dir == null ? "" : Path.Combine(dir, "bot_moves.tsv");
                if (File.Exists(local))
                {
                    File.Copy(local, Path.Combine(movesDir, d.Archive + ".tsv"), overwrite: true);
                    Console.WriteLine($"COOK; table {d.InGameName} -> {Path.Combine(movesDir, d.Archive + ".tsv")}");
                }
            }
            Directory.Delete(scratch, true);
            Console.WriteLine("COOK; the check list (empty = every spawn, pickup, mode marker and stand mark is on the paths both ways):");
            foreach (string l in checks) Console.WriteLine($"CHECK; {l}");
            Console.WriteLine($"COOK DONE in {clock.Elapsed.TotalMinutes:0.0} min: rebuild the app to ship the lists and tables, then movetable=check and -replaygolden");
        }

        // a console that hands each written line to a watcher too
        sealed class LineTee : TextWriter
        {
            readonly TextWriter _to;
            readonly Action<string> _line;
            readonly System.Text.StringBuilder _buf = new();
            public LineTee(TextWriter to, Action<string> line) { _to = to; _line = line; }
            public override System.Text.Encoding Encoding => _to.Encoding;
            public override void Write(char c)
            {
                _to.Write(c);
                if (c == '\n') { _line(_buf.ToString().TrimEnd('\r')); _buf.Clear(); }
                else _buf.Append(c);
            }
            public override void Write(string? s) { if (s != null) foreach (char c in s) Write(c); }
            public override void WriteLine(string? s) { Write(s); Write('\n'); }
        }
    }
}
