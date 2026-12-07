using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using MphRead;
using MphRead.Formats;
using OpenTK.Mathematics;

namespace MphRecomp.Arenas
{
    // The bot paths plan "cook, check, ship, play" (docs/BOT_MATCH_BEHAVIOUR_PLAN.md), steps 2-3 in the import
    // (12-07 [bot-cook-ship], owner GO "as long as this still fits in our plan and doesnt convolute things go").
    //   - Seeds: every spawn, placed pickup, mode marker and "bots can stand here" mark (BotStands). ArenaNav.Build keeps the
    //     parts holding one, puts a node on the floor under one no grid column landed beside, and lists each seed its kept
    //     part leaves out (Graph.Listed: the check's list, printed by the import).
    //   - Bridges: a part holding a seed joins when the move solver proves a way in AND a way out (Search, below: the bridge
    //     search of NavCookTest.Bridge, 12-06 [bot-bridge-search], moved here). A device can't run the solver at import
    //     (BotMoveSolver.AtImportOn is off), so the proven links ship with the app like the stored-move tables:
    //     Arenas/BotBridges/<archive>.tsv, embedded as botbridges/, read by the import (Shipped) and added to the graph
    //     before its one part is kept (ArenaNav.AddBridges).
    // The PC cook is one command (12-07, owner "just get us back on plan"): Tools `-importcheck arenas all --out <dir> --cook`
    // (ImportCheckCook.cs) imports with SaveCook on and UseShipped off (the graph with no proven links, and its
    // nav_cook.txt), solves each table (its dead links), runs Search and writes Arenas/BotBridges/<archive>.tsv in the
    // tree, imports again reading those lists (BridgesDir), solves again, copies the tables to Arenas/BotMoves and prints
    // the check list per arena. A rebuild of the app then ships both.
    public static class ArenaCook
    {
        // the PC cook's first import (Tools, NAVCOOK_SAVE=1 in its environment; never set on a device): the import's cook
        // graph (Graph.Cook) is written beside arena.json, and the shipped links are left out
        public static bool SaveCook = Environment.GetEnvironmentVariable("NAVCOOK_SAVE") == "1";
        public static bool UseShipped = !SaveCook;
        // the PC cook (Tools -importcheck arenas --cook): the folder its bridge lists are read from (null: the app's own)
        public static string? BridgesDir;
        public const string CookFile = "nav_cook.txt";
        const string ShippedPrefix = "botbridges/";

        static string F(float v) => v.ToString("R", CultureInfo.InvariantCulture);
        static float P(string s) => Single.Parse(s, CultureInfo.InvariantCulture);
        static string At(Vector3 p) => $"{p.X:0.0} {p.Y:0.0} {p.Z:0.0}";

        // the seeds (one list for the import and the cook): the arena's spawns, item spawns and mode markers, the shipped
        // placement file's spawns, pickups and modes, and the stand marks; one per kind within half a metre
        public static List<(string Kind, string Name, Vector3 Pos)> Seeds(IEnumerable<(EntityType Type, Vector3 Pos)> ents,
            PickupPlacement.FileData? placed, IReadOnlyList<Vector3> stands)
        {
            // (a file with spawns replaces all the room's own in every match, PlacedPickups.Extra: the room's then never exist
            // in a match, so they aren't seeds. Mining Plaza's 3 at z -3.5..-7.9, 12-07 [cook-fixes])
            bool fileSpawns = placed?.Spawns.Any(q => q.Pos is { Length: 3 }) == true;
            var seeds = ents.Where(e => e.Type is EntityType.ItemSpawn or EntityType.OctolithFlag or EntityType.FlagBase or EntityType.NodeDefense
                    || e.Type == EntityType.PlayerSpawn && !fileSpawns)
                .Select(e => (Kind: e.Type == EntityType.PlayerSpawn ? "spawn" : e.Type == EntityType.ItemSpawn ? "pickup" : "mode", Name: $"arena {e.Type}", Pos: e.Pos)).ToList();
            static Vector3 V(float[] v) => new Vector3(v[0], v[1], v[2]);
            if (placed != null)
            {
                seeds.AddRange(placed.Spawns.Where(q => q.Pos is { Length: 3 }).Select(q => ("spawn", "placed spawn", V(q.Pos))));
                seeds.AddRange(placed.Pickups.Where(q => q.Pos is { Length: 3 }).Select(q => ("pickup", $"placed {q.Item}", V(q.Pos))));
                seeds.AddRange(placed.Modes.Where(q => q.Pos is { Length: 3 }).Select(q => ("mode", $"placed {q.Kind} team {q.Team}", V(q.Pos))));
            }
            seeds.AddRange(stands.Select(p => ("stand", "stand mark", p)));
            var uniq = new List<(string Kind, string Name, Vector3 Pos)>();
            foreach (var sd in seeds) if (!uniq.Any(u => u.Kind == sd.Kind && (u.Pos - sd.Pos).LengthSquared < 0.25f)) uniq.Add(sd);
            return uniq;
        }

        // the check's list as the import prints it
        public static IEnumerable<string> CheckLines(string name, List<(string Kind, string Name, Vector3 Pos)> seeds, ArenaNav.Graph nav, int shipped)
        {
            foreach ((int k, string why) in nav.Listed) yield return $"import {name}: bot check: {seeds[k].Kind} {seeds[k].Name} ({At(seeds[k].Pos)}): {why}";
            foreach ((int k, int state) in nav.LaterState) yield return $"import {name}: bot check: {seeds[k].Kind} {seeds[k].Name} ({At(seeds[k].Pos)}): reached in room state {state} (node data set {state}), not as the match starts";
            yield return $"import {name}: bot check: {nav.Listed.Count} of {seeds.Count} seeds listed, {shipped} shipped proven links";
        }

        // the proven links shipped for an arena (null: none, or UseShipped off)
        //   # bot bridges 1 <room> <note>
        //   <from x y z>\t<to x y z>\t<move>
        public static List<(Vector3 From, Vector3 To, bool Walk)>? Shipped(string archive)
        {
            if (!UseShipped) return null;
            // (the PC cook's second import reads the lists its bridge search just wrote, not the ones built into the app)
            string? file = BridgesDir == null ? null : Path.Combine(BridgesDir, archive + ".tsv");
            if (BridgesDir != null && !File.Exists(file)) return null;
            using Stream? s = file != null ? File.OpenRead(file) : typeof(ArenaCook).Assembly.GetManifestResourceStream(ShippedPrefix + archive + ".tsv");
            if (s == null) return null;
            using var reader = new StreamReader(s);
            var list = new List<(Vector3, Vector3, bool)>();
            while (reader.ReadLine() is string line)
            {
                if (line.Length == 0 || line[0] == '#') continue;
                string[] c = line.Split('\t');
                if (c.Length < 3) continue;
                list.Add((Parse(c[0]), Parse(c[1]), c[2].StartsWith("walk", StringComparison.Ordinal)));
            }
            return list;
        }

        static Vector3 Parse(string xyz)
        {
            string[] v = xyz.Split(' ');
            return new Vector3(P(v[0]), P(v[1]), P(v[2]));
        }

        // the cook graph beside arena.json (Tools only)
        public static void WriteCook(string dir, ArenaNav.Graph cook)
        {
            using var w = new StreamWriter(Path.Combine(dir, CookFile));
            w.WriteLine($"# nav cook 1 {cook.Nodes.Count} nodes");
            foreach (Vector3 p in cook.Nodes) w.WriteLine($"n {F(p.X)} {F(p.Y)} {F(p.Z)}");
            for (int i = 0; i < cook.Edges.Count; i++) foreach ((int j, float c) in cook.Edges[i]) w.WriteLine($"e {i} {j} {F(c)}");
        }

        public static ArenaNav.Graph? ReadCook(string dir)
        {
            string file = Path.Combine(dir, CookFile);
            if (!File.Exists(file)) return null;
            var g = new ArenaNav.Graph();
            foreach (string line in File.ReadLines(file))
            {
                string[] c = line.Split(' ');
                if (c[0] == "n")
                {
                    g.Nodes.Add(new Vector3(P(c[1]), P(c[2]), P(c[3])));
                    g.Edges.Add(new List<(int, float)>());
                }
                else if (c[0] == "e") g.Edges[Int32.Parse(c[1])].Add((Int32.Parse(c[2]), P(c[3])));
            }
            return g;
        }

        sealed class Island
        {
            public int Id;
            public bool Stranded; // nodes of the import's graph a dead link's cut leaves out (else: a seed's part)
            public List<int> Nodes = new(); // test-graph indices
            public List<string> Seeds = new();
            public string Note = "";
        }

        sealed class Cand
        {
            public Island Isl = null!;
            public bool In; // main -> island (else island -> main)
            public int From, To;
            public bool Scan; // a link the cook graph had (else offered here)
            public string? Move;
            public bool Solved;
            public bool Dead; // the stored table lists this very link as dead: never counts toward a join
            public string Via = "";
        }

        const int PerKind = 4, PerNode = 3, Rounds = 3;
        const float CandAcross = 15f, CandRise = 6.5f, CandDrop = 30f, SameSpot = 0.1f;

        // The bridge search (plan step 3; NavCookTest.Bridge 12-06, moved here 12-07). On an imported arena (the room's files
        // under Paths.FileSystem, its nav_cook.txt, and its finished stored-move table for the dead links): the islands are
        // the cook graph's parts that hold a seed and aren't the import's, plus the groups of import nodes the dead-link cut
        // strands (ModeNav.cs:35, owner 12-04 "Drop it, list it"). Candidate links in from the main part and out to it (the
        // cook graph's own, and the nearest pairs within 15 across, 6.5 up, 30 down) are played by the move solver on a test
        // node file (the import's nodes, ids kept, then the islands', swapped in through Paths.Redirects). An island joins
        // with a proven way in and a proven way out; up to three rounds (a joined island is main for the next). Returns the
        // proven links of the joined islands (what Arenas/BotBridges/<archive>.tsv holds); log gets the report lines.
        public static List<(Vector3 From, Vector3 To, string Move)> Search(string room, string outDir, Action<string> log, int capSeconds = 0)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            RoomMetadata meta = Metadata.GetRoomByName(room).Item1 ?? throw new ArgumentException($"no room {room}");
            string arenaDir = BotMoveTable.ArenaDir(meta.Id) ?? throw new InvalidOperationException($"{room}: not an imported arena");
            ArenaNav.Graph all = ReadCook(arenaDir) ?? throw new InvalidOperationException($"{room}: no {CookFile} (import with ArenaCook.SaveCook on)");
            NodeData nd = ReadNodeData.ReadData(meta.NodePath!);
            IReadOnlyList<NodeData3> list = nd.Data[0][0];
            int N = list.Count;
            var idIndex = new Dictionary<int, int>();
            for (int i = 0; i < N; i++) idIndex[list[i].Id] = i;
            // the import's links (set 0): each node's distinct next hops, as the AI reads them (Func213A0A4)
            var nodes = list.Select(q => q.Position).ToList();
            var links = new List<HashSet<int>>();
            for (int src = 0; src < N; src++)
            {
                NodeData3 h = list[src];
                var set = new HashSet<int>();
                int i = 0, idx = 0;
                while (i < N)
                {
                    int run = h.Values[h.Index1 + idx];
                    int hop = h.Values[h.Index1 + idx + 1];
                    if (run <= 0 || hop >= N) throw new InvalidOperationException("route table");
                    if (hop != src) set.Add(hop);
                    i += run;
                    idx += 2;
                }
                links.Add(set);
            }
            // the seeds, as the import reads them
            PickupPlacement.FileData? placed = PlacedPickups.Files.GetValueOrDefault(meta.Id);
            var ents = Read.GetEntities(meta.EntityPath!, -1, firstHunt: false);
            List<(string Kind, string Name, Vector3 Pos)> seeds = Seeds(ents.Select(e => (e.Type, e.Position)), placed, BotMarks.Stands(placed));
            var anchors = ents.Where(e => e.Type == EntityType.PlayerSpawn).Select(e => e.Position).Concat(seeds.Where(s => s.Name == "placed spawn").Select(s => s.Pos)).ToList();
            // the dead links of the arena's stored table, cut as ModeNav cuts them with moves on
            IReadOnlySet<(int, int)>? deadIds = BotMoveTable.Dead(meta.Id);
            var dead = new HashSet<(int, int)>((deadIds ?? new HashSet<(int, int)>()).Where(d => idIndex.ContainsKey(d.Item1) && idIndex.ContainsKey(d.Item2))
                .Select(d => (idIndex[d.Item1], idIndex[d.Item2])));
            var cutGraph = new ArenaNav.Graph();
            cutGraph.Nodes.AddRange(nodes);
            for (int i = 0; i < N; i++) cutGraph.Edges.Add(links[i].Where(j => !dead.Contains((i, j))).Select(j => (j, 1f)).ToList());
            var anchorNodes = anchors.Select(p => ArenaNav.Nearest(nodes, p)).Where(k => k >= 0).Distinct().ToList();
            bool[] keptCut = ArenaNav.StrongComponentOf(cutGraph, anchorNodes);
            log($"BRIDGEIN;{room};import graph {N} nodes, {links.Sum(l => l.Count)} links; cook graph {all.Nodes.Count} nodes; "
                + $"stored table dead links {(deadIds == null ? "none (no finished table)" : $"{dead.Count}")}; after the cut the main part keeps {keptCut.Count(b => b)}");

            var islands = new List<Island>();
            // 1. the nodes the cut strands, a group per strongly connected part of what is left
            int[] cutComp = ArenaNav.Components(N, cutGraph.Edges, out _);
            foreach (var grp in Enumerable.Range(0, N).Where(i => !keptCut[i]).GroupBy(i => cutComp[i]))
            {
                var isl = new Island { Id = islands.Count, Stranded = true, Nodes = grp.ToList() };
                var deadIn = dead.Where(d => isl.Nodes.Contains(d.Item2) && !isl.Nodes.Contains(d.Item1)).Select(d => $"{d.Item1}>{d.Item2}");
                var deadOut = dead.Where(d => isl.Nodes.Contains(d.Item1) && !isl.Nodes.Contains(d.Item2)).Select(d => $"{d.Item1}>{d.Item2}");
                isl.Note = $"dead in [{String.Join(" ", deadIn)}] out [{String.Join(" ", deadOut)}]";
                islands.Add(isl);
            }
            // 2. the seeds' islands: the cook graph's parts with no node of the import's graph
            int n = all.Nodes.Count;
            int[] allComp = ArenaNav.Components(n, all.Edges, out _);
            int AtImport(Vector3 p)
            {
                int k = ArenaNav.Nearest(nodes, p);
                return k >= 0 && (nodes[k] - p).Length <= SameSpot ? k : -1;
            }
            int[] allAt = all.Nodes.Select(AtImport).ToArray();
            var partHasMain = new HashSet<int>(Enumerable.Range(0, n).Where(i => allAt[i] >= 0).Select(i => allComp[i]));
            var testNodes = new List<Vector3>(nodes);
            var allToTest = new Dictionary<int, int>();
            var partIsland = new Dictionary<int, Island>();
            var testEdges = new List<List<(int To, float Cost)>>();
            for (int i = 0; i < N; i++) testEdges.Add(links[i].Select(j => (j, (nodes[j] - nodes[i]).Length)).ToList());
            var stayed = new List<string>();
            static bool Beside(Vector3 q, Vector3 p) => (q.Xz - p.Xz).Length <= 3.5f && MathF.Abs(p.Y - q.Y) <= 3f;
            int listedBefore = 0, strandedSeeds = 0;
            foreach ((string kind, string name, Vector3 p) in seeds)
            {
                string label = $"{kind} {name} ({At(p)})";
                var beside = Enumerable.Range(0, N).Where(i => Beside(nodes[i], p)).ToList();
                if (beside.Count > 0)
                {
                    // ok today; but if every node beside it is one the dead-link cut strands, the cut strands the seed too
                    if (beside.All(i => !keptCut[i]))
                    {
                        islands.First(s => s.Stranded && s.Nodes.Contains(beside[0])).Seeds.Add(label + " (ok before the cut)");
                        strandedSeeds++;
                    }
                    continue;
                }
                listedBefore++;
                int k = Enumerable.Range(0, n).Where(i => Beside(all.Nodes[i], p)).OrderBy(i => (all.Nodes[i].Xz - p.Xz).LengthSquared).DefaultIfEmpty(-1).First();
                Island? isl = null;
                if (k >= 0 && !partHasMain.Contains(allComp[k]))
                {
                    if (!partIsland.TryGetValue(allComp[k], out isl))
                    {
                        isl = new Island { Id = islands.Count, Note = $"cook graph part of {allComp.Count(c => c == allComp[k])} nodes" };
                        foreach (int i in Enumerable.Range(0, n).Where(i => allComp[i] == allComp[k]))
                        {
                            allToTest[i] = testNodes.Count;
                            isl.Nodes.Add(testNodes.Count);
                            testNodes.Add(all.Nodes[i]);
                            testEdges.Add(new List<(int, float)>());
                        }
                        islands.Add(isl);
                        partIsland[allComp[k]] = isl;
                    }
                }
                else if (k >= 0 && Enumerable.Range(0, n).Where(i => allComp[i] == allComp[k] && allAt[i] >= 0).Select(i => allAt[i]).ToList() is { } atNodes
                    && atNodes.All(i => !keptCut[i]))
                {
                    // floor in a part whose import nodes the dead-link cut strands: the seed goes with that group
                    isl = islands.First(s => s.Stranded && s.Nodes.Contains(atNodes[0]));
                }
                else if (k >= 0) stayed.Add($"{label}: floor in a part with import nodes, no node beside it");
                else stayed.Add($"{label}: no floor node beside it (the import's check says why)");
                isl?.Seeds.Add(label);
            }
            // the islands' own links (cook graph); links between parts stay plain links (hops), unproven
            var cands = new List<Cand>();
            foreach ((int ai, int ti) in allToTest)
            {
                foreach ((int aj, float c) in all.Edges[ai]) if (allToTest.TryGetValue(aj, out int tj)) testEdges[ti].Add((tj, c));
            }
            int TestOf(int ai) => allToTest.TryGetValue(ai, out int t) ? t : allAt[ai];
            var islandOf = new Dictionary<int, Island>();
            foreach (Island isl in islands) foreach (int i in isl.Nodes) islandOf[i] = isl;
            var mainNodes = new HashSet<int>(Enumerable.Range(0, N).Where(i => keptCut[i]));
            var joined = new HashSet<Island>();
            List<int> fresh = mainNodes.ToList(); // main-part nodes new this round
            var load = new Dictionary<int, int>();
            ArenaRaycaster? ray = null;
            int roofed = 0, rounds = 0;
            bool Proven(Cand c) => c.Solved && c.Move != "none" && !c.Dead;
            bool Joined(Island isl) => cands.Any(c => c.Isl == isl && c.In && Proven(c) && mainNodes.Contains(c.From))
                && cands.Any(c => c.Isl == isl && !c.In && Proven(c) && mainNodes.Contains(c.To));
            for (int round = 1; round <= Rounds; round++)
            {
                var targets = islands.Where(i => !joined.Contains(i)).ToList();
                var freshSet = new HashSet<int>(fresh);
                int before = cands.Count;
                // the cook graph's own links between a target island and the (new) main part
                for (int ai = 0; ai < n; ai++)
                {
                    foreach ((int aj, _) in all.Edges[ai])
                    {
                        int ti = TestOf(ai), tj = TestOf(aj);
                        if (ti < 0 || tj < 0) continue;
                        if (islandOf.TryGetValue(tj, out Island? into) && targets.Contains(into) && freshSet.Contains(ti))
                            cands.Add(new Cand { Isl = into, In = true, From = ti, To = tj, Scan = true });
                        else if (islandOf.TryGetValue(ti, out Island? from) && targets.Contains(from) && freshSet.Contains(tj))
                            cands.Add(new Cand { Isl = from, In = false, From = ti, To = tj, Scan = true });
                    }
                }
                // offered candidates: the nearest pairs by a jump's cost, in three kinds (up, level, down: PerKind each, so
                // drops don't crowd out climbs), a main-part node once per island and way and at most PerNode overall. A drop
                // only where the landing is open from above at the start's height (a walkway right over a ledge is its roof)
                foreach (Island isl in targets)
                {
                    foreach (bool inWay in new[] { true, false })
                    {
                        var pairs = new List<(int Kind, float Score, int From, int To)>();
                        foreach (int v in isl.Nodes)
                        {
                            foreach (int u in fresh)
                            {
                                Vector3 from = inWay ? testNodes[u] : testNodes[v], to = inWay ? testNodes[v] : testNodes[u];
                                float h = (to.Xz - from.Xz).Length, dy = to.Y - from.Y;
                                if (h > CandAcross || dy > CandRise || dy < -CandDrop) continue;
                                int kind = dy > 0.5f ? 0 : dy < -0.5f ? 2 : 1;
                                pairs.Add((kind, h + MathF.Max(0, dy) * 2 + MathF.Max(0, -dy) * 0.25f, inWay ? u : v, inWay ? v : u));
                            }
                        }
                        var taken = cands.Skip(before).Where(c => c.Isl == isl && c.In == inWay).ToList();
                        foreach (var byKind in pairs.GroupBy(q => q.Kind))
                        {
                            int got = 0;
                            foreach ((int kind, _, int f, int t) in byKind.OrderBy(q => q.Score))
                            {
                                if (got >= PerKind) break;
                                int start = inWay ? f : t; // the main-part end
                                if (taken.Any(c => (inWay ? c.From : c.To) == start)) continue;
                                if (taken.Any(c => (testNodes[c.From] - testNodes[f]).Length < 2f && (testNodes[c.To] - testNodes[t]).Length < 2f)) continue;
                                if (load.GetValueOrDefault(start) >= PerNode) continue;
                                Vector3 tf = testNodes[f], tt = testNodes[t];
                                ray ??= Ray(meta);
                                // (or open along the way from the start: a drop into a ledge under an overhang, from across, comes in
                                // from the side; its arc runs above that line. Spider Complex's two y 16.9 ledges under the top's
                                // overhang, 12-07 [cook-fixes]. A walkway right over a ledge still has its own floor in the way)
                                if (kind == 2 && ray.Cast(new Vector3(tt.X, tf.Y + 1f, tt.Z), tt + Vector3.UnitY * 2f) != null
                                    && ray.Cast(tf + Vector3.UnitY * 1f, tt + Vector3.UnitY * 1f) != null) { roofed++; continue; }
                                load[start] = load.GetValueOrDefault(start) + 1;
                                var cand = new Cand { Isl = isl, In = inWay, From = f, To = t };
                                cands.Add(cand);
                                taken.Add(cand);
                                got++;
                            }
                        }
                        if (round == 1 && !pairs.Any())
                        {
                            Vector3 c0 = isl.Nodes.Select(i => testNodes[i]).Aggregate((x, y) => x + y) / isl.Nodes.Count;
                            string Near(Func<Vector3, bool> pick) => fresh.Where(u => pick(testNodes[u])).OrderBy(u => (testNodes[u].Xz - c0.Xz).Length)
                                .Select(u => $"({At(testNodes[u])}) {(testNodes[u].Xz - c0.Xz).Length:0.0} across").FirstOrDefault() ?? "none";
                            isl.Note += $"; no {(inWay ? "way-in" : "way-out")} pair within {CandAcross} across, +{CandRise} up, -{CandDrop} down (main floor above: {Near(q => q.Y > c0.Y + 0.5f)}; below: {Near(q => q.Y < c0.Y - 0.5f)})";
                        }
                    }
                }
                foreach (Cand c in cands.Skip(before)) c.Dead = dead.Contains((c.From, c.To));
                if (cands.Count == before) break;
                rounds = round;
                Solve(round);
                var now = targets.Where(Joined).ToList();
                if (now.Count == 0) break;
                fresh = now.SelectMany(i => i.Nodes).ToList();
                foreach (Island isl in now) { joined.Add(isl); mainNodes.UnionWith(isl.Nodes); }
            }

            // one solve over the candidates not yet solved, on the test graph as it stands
            void Solve(int round)
            {
                // the test graph: candidates cheap, so each is its start's next hop toward its end (the AI's links are next hops)
                var edges = testEdges.Select(l => l.ToList()).ToList();
                foreach (Cand c in cands) if (!edges[c.From].Any(e => e.To == c.To)) edges[c.From].Add((c.To, 0.01f));
                int tn = testNodes.Count;
                var g = new ArenaNav.Graph { Nodes = testNodes, Edges = edges };
                g.Next = ArenaNav.Hops(tn, edges);
                // the import's set layout kept (Gyro, Mining Plaza: more than one set, so the file is not "Simple" and the
                // scene gives no jump pad a node, SceneSetup.cs:120: the solver must see pads here as it does on the import)
                if (!nd.Simple)
                {
                    g.Sets = Enumerable.Range(0, nd.Data.Count).Select(_ => g.Next).ToList();
                    g.Carrier = nd.SetIndices.Any(x => (x & 0x8000) != 0);
                }
                for (int s = 0; s < tn; s++)
                {
                    var hops = new HashSet<int>();
                    for (int d = 0; d < tn; d++) if (g.Next[s, d] != s) hops.Add(g.Next[s, d]);
                    foreach (Cand c in cands.Where(c => c.From == s && c.Move == null && !hops.Contains(c.To))) c.Move = "not a next hop";
                }
                Directory.CreateDirectory(outDir);
                string file = Path.GetFullPath(Path.Combine(outDir, $"bridge_{meta.Id}_Node.bin"));
                File.WriteAllBytes(file, ArenaNav.Write(g));
                log($"BRIDGEIN;{room};round {round}: test graph {tn} nodes ({tn - N} island nodes), {islands.Count} islands ({islands.Count(i => i.Stranded)} stranded by the cut, {joined.Count} joined so far), "
                    + $"{cands.Count} candidates ({cands.Count(c => c.Scan)} the cook graph's own; {roofed} drops under a roof left out); sets {nd.Data.Count}; {file}");
                if (!cands.Any(c => c.Move == null)) return;
                Paths.Redirects[Paths.RedirectKey(Paths.Combine("", meta.NodePath!))] = file;
                Paths.Redirects[Paths.RedirectKey(meta.NodePath!)] = file;
                try
                {
                    var byPair = cands.Where(c => c.Move == null).GroupBy(c => (c.From, c.To)).ToDictionary(q => q.Key, q => q.ToList());
                    var numbers = new HashSet<int>();
                    int printed = 0;
                    var options = new BotMoveSolver.Options
                    {
                        PrintNodes = true,
                        Only = k => numbers.Contains(k),
                        Log = line =>
                        {
                            string[] c = line.Split('\t');
                            if (c.Length == 4 && c[0] == "L") { if (byPair.ContainsKey((Int32.Parse(c[2]), Int32.Parse(c[3])))) numbers.Add(Int32.Parse(c[1])); }
                            else if (c.Length >= 2 && c[0] == "N") printed++;
                            else log($"  solver: {line}");
                        },
                        CapSeconds = capSeconds,
                    };
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    BotMoveSolver.Solve(BotMoveSolver.Settings(meta.Name), options, link =>
                    {
                        if (!byPair.TryGetValue((link.From.Id, link.To.Id), out var cs)) return;
                        foreach (Cand c in cs) { c.Move = link.Best?.ToString() ?? "none"; c.Solved = true; c.Via = $"via {link.Via} flags {link.Flags} walk {link.WalkEnd} closest {link.Closest:0.0}"; }
                    });
                    log($"BRIDGEIN;{room};round {round}: solver saw {printed} nodes ({(printed == tn ? "the test graph" : "NOT the test graph")}), solved {numbers.Count} candidate links in {sw.Elapsed.TotalSeconds:0} s");
                }
                finally
                {
                    Paths.Redirects.TryRemove(Paths.RedirectKey(Paths.Combine("", meta.NodePath!)), out _);
                    Paths.Redirects.TryRemove(Paths.RedirectKey(meta.NodePath!), out _);
                }
            }

            // the report
            foreach (Cand c in cands)
            {
                Vector3 f = testNodes[c.From], t = testNodes[c.To];
                log($"CAND;{room};island {c.Isl.Id};{(c.In ? "in" : "out")};{c.From} ({At(f)}) -> {c.To} ({At(t)});rise {t.Y - f.Y:+0.0;-0.0};across {(t.Xz - f.Xz).Length:0.0};{(c.Scan ? "scan" : "offered")};{c.Move ?? "not solved"}{(c.Dead ? " (stored table: none)" : "")};{c.Via}");
            }
            int joinedSeeds = 0, strandedBefore = 0, strandedAfter = 0, strandedSeedsAfter = 0;
            foreach (Island isl in islands)
            {
                bool ok = joined.Contains(isl);
                Cand? Best(bool inWay) => cands.Where(c => c.Isl == isl && c.In == inWay && Proven(c) && (inWay ? mainNodes.Contains(c.From) : mainNodes.Contains(c.To)))
                    .OrderBy(c => (testNodes[c.To] - testNodes[c.From]).Length).FirstOrDefault();
                string Way(Cand? c) => c == null ? "none proven" : $"{c.From}>{c.To} {c.Move} (rise {testNodes[c.To].Y - testNodes[c.From].Y:+0.0;-0.0}, {(testNodes[c.To].Xz - testNodes[c.From].Xz).Length:0.0} across)";
                Vector3 lo = isl.Nodes.Select(i => testNodes[i]).Aggregate(Vector3.ComponentMin), hi = isl.Nodes.Select(i => testNodes[i]).Aggregate(Vector3.ComponentMax);
                log($"BRIDGE;{room};island {isl.Id};{(isl.Stranded ? "stranded by the cut" : "seed island")};{isl.Nodes.Count} nodes y {lo.Y:0.0}..{hi.Y:0.0} x {lo.X:0.0}..{hi.X:0.0} z {lo.Z:0.0}..{hi.Z:0.0};{isl.Note};"
                    + $"in {cands.Count(c => c.Isl == isl && c.In)} tried, way in {Way(Best(true))};out {cands.Count(c => c.Isl == isl && !c.In)} tried, way out {Way(Best(false))};{(ok ? "JOINED" : "STILL LISTED")};seeds {(isl.Seeds.Count == 0 ? "-" : String.Join(" | ", isl.Seeds))}");
                if (isl.Stranded)
                {
                    strandedBefore += isl.Nodes.Count;
                    if (!ok) { strandedAfter += isl.Nodes.Count; strandedSeedsAfter += isl.Seeds.Count(x => x.EndsWith("(ok before the cut)")); }
                }
                if (ok) joinedSeeds += isl.Seeds.Count(x => !x.EndsWith("(ok before the cut)"));
            }
            foreach (string s in stayed) log($"STAY;{room};{s}");
            // what ships: every proven candidate of a joined island (its ways in and out)
            var proven = cands.Where(c => joined.Contains(c.Isl) && Proven(c)).GroupBy(c => (c.From, c.To)).Select(q => q.First())
                .Select(c => (testNodes[c.From], testNodes[c.To], c.Move!)).ToList();
            log($"BRIDGESUM;{room};listed seeds before {listedBefore};after {listedBefore - joinedSeeds};seed islands {islands.Count(i => !i.Stranded)}, joined {islands.Count(i => !i.Stranded && joined.Contains(i))};"
                + $"seeds with no island {stayed.Count};dead-link cut: nodes stranded before {strandedBefore}, after {strandedAfter}; ok seeds it strands before {strandedSeeds}, after {strandedSeedsAfter};"
                + $"proven links to ship {proven.Count};{rounds} rounds;{clock.Elapsed.TotalSeconds:0} s");
            return proven;
        }

        // the room's collision for the drop test (the packed file: close enough for "is there a roof over the landing")
        static ArenaRaycaster Ray(RoomMetadata meta)
        {
            var col = MphRead.Formats.Collision.Collision.GetCollision(meta, roomLayerMask: -1);
            var info = (MphRead.Formats.Collision.MphCollisionInfo)col.Info;
            var tris = new List<(Vector3, Vector3, Vector3)>();
            foreach (MphRead.Formats.Collision.CollisionData data in info.Data)
            {
                var pts = Enumerable.Range(0, data.PointIndexCount).Select(i => info.Points[info.PointIndices[data.PointStartIndex + i]]).ToList();
                for (int j = 1; j + 1 < pts.Count; j++) tris.Add((pts[0], pts[j], pts[j + 1]));
            }
            return new ArenaRaycaster(tris);
        }

        // the shipped list's file (Arenas/BotBridges/<archive>.tsv)
        public static void WriteShipped(string file, string room, List<(Vector3 From, Vector3 To, string Move)> proven, string note)
        {
            using var w = new StreamWriter(file);
            w.WriteLine($"# bot bridges 1 {room} {proven.Count} links, {note}");
            foreach ((Vector3 a, Vector3 b, string move) in proven) w.WriteLine($"{F(a.X)} {F(a.Y)} {F(a.Z)}\t{F(b.X)} {F(b.Y)} {F(b.Z)}\t{move}");
        }
    }
}
