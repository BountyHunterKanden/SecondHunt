using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using MphRead.Entities;
using MphRead.Formats;
using MphRecomp.Arenas;
using OpenTK.Mathematics;

namespace MphRead
{
    // Bot paths plan "cook, check, ship, play" (docs/BOT_MATCH_BEHAVIOUR_PLAN.md), build-order step 1, read-only, PC only
    // ([bot-cook-check] 12-06): an imported arena's bot graph rebuilt the way the import builds it (EchoesArena Nav():
    // spawns + the placement file's spawns as anchors, cannons + placed pads, water, stand marks, the human scan for the
    // Prime rooms and Main Quarry), checked byte for byte against the import's node file, then each stage of ArenaNav's
    // scan shown for the floor above a height: the floor samples and why columns found none, the fine graph with every
    // part kept, the part the spawns keep (StrongComponentOf + the pocket pass), the thinned rebuild. Then each placed
    // pickup: on kept floor, on floor the scan found and dropped (and why), or on no floor (and why). No game code changes:
    // ArenaNav's private stages are called by reflection.
    //
    //   -navcook rooms=<room name>;... [above=<y>] [fhroot=<an -importcheck arenas --out dir>]
    //   -navcook bridge rooms=<room> fhroot=<dir> out=<dir> [write] [cap=<s>]: step 3, ArenaCook.Search (write: <out>/<archive>.tsv,
    //     the shipped list for Arenas/BotBridges; the import must have been made with NAVCOOK_SAVE=1)
    //   -navcook check [rooms=...] fhroot=<dir>: step 2, the seeds' check list on every imported arena (CHECK; / CHECKSUM; lines)
    internal static partial class NavCookTest
    {
        const BindingFlags Priv = BindingFlags.NonPublic | BindingFlags.Static;
        static readonly MethodInfo BuildScanM = typeof(ArenaNav).GetMethod("BuildScan", Priv)!;
        static readonly MethodInfo ThinM = typeof(ArenaNav).GetMethod("Thin", Priv)!;
        static readonly MethodInfo FootingM = typeof(ArenaNav).GetMethod("Footing", Priv)!;
        static readonly FieldInfo HumanF = typeof(ArenaNav).GetField("_human", Priv)!;
        static readonly MethodInfo GrateTrisM = typeof(EchoesArena).GetMethod("GrateTris", Priv)!;

        static string F(Vector3 v) => $"({v.X:0.0} {v.Y:0.0} {v.Z:0.0})";

        public static void Run(string[] args)
        {
            string rooms = args.Skip(1).FirstOrDefault(a => a.StartsWith("rooms="))?[6..] ?? "PRIME MAIN QUARRY";
            float? aboveArg = args.Skip(1).FirstOrDefault(a => a.StartsWith("above=")) is { } ab
                ? Single.Parse(ab[6..], System.Globalization.CultureInfo.InvariantCulture) : null;
            if (!ToolPaths.UseDesktopExtraction()) return;
            int reg = EchoesArena.Register(Paths.FileSystem);
            // fhroot=<dir>: an -importcheck arenas import (the release check's), registered over the dev archives
            if (args.Skip(1).FirstOrDefault(a => a.StartsWith("fhroot=")) is { } fr)
            {
                EchoesArena.ImportRoot = fr[7..];
                Console.WriteLine($"import root {fr[7..]}: {EchoesArena.RegisterImported(fr[7..])} arenas registered from it");
            }
            Console.WriteLine($"files {Paths.FileSystem}, {reg} arenas registered");
            // bridge: build-order step 3 ([bot-bridge-search] 12-06), the bridge search for islands holding a seed, and for
            // nodes a dead link strands (NavCookTest.Bridge.cs); one arena per run (the solve plays a match)
            if (args.Skip(1).Contains("bridge"))
            {
                System.Diagnostics.Trace.Listeners.Clear();
                string outDir = args.Skip(1).FirstOrDefault(x => x.StartsWith("out="))?[4..] ?? Path.GetTempPath();
                int cap = args.Skip(1).FirstOrDefault(x => x.StartsWith("cap=")) is { } cp ? Int32.Parse(cp[4..]) : 0;
                foreach (string room in rooms.Split(';', StringSplitOptions.RemoveEmptyEntries)) Bridge(room, outDir, cap, args.Skip(1).Contains("write"));
                return;
            }
            // check: build-order step 2, the seeds' list on every imported arena (rooms= narrows it)
            if (args.Skip(1).Contains("check"))
            {
                IEnumerable<string> list = args.Skip(1).Any(x => x.StartsWith("rooms=")) ? rooms.Split(';', StringSplitOptions.RemoveEmptyEntries)
                    : EchoesArena.All.Select(d => d.Room).Where(r => Metadata.GetRoomByName(r).Item1 != null);
                foreach (string room in list) Check(room);
                return;
            }
            foreach (string room in rooms.Split(';', StringSplitOptions.RemoveEmptyEntries)) Room(room, aboveArg);
        }

        sealed class Arena
        {
            public string Room = "";
            public ArenaRaycaster Ray = null!;
            public EchoesArena.Info Info = null!;
            public List<Vector3> Anchors = new();
            public List<(Vector3, Vector3)> Jumps = new();
            public int HeavyFrom;
            public List<(Vector3, Vector3)> Water = new();
            public List<Vector3> Stands = new();
            public PickupPlacement.FileData? Placed;
            public bool Human;
            public byte[]? NodeFile;
            public string? NodePath;
            public List<(Vector3 Min, Vector3 Max)>? NoBots;
            public List<(string Kind, string Name, Vector3 Pos)> EntitySeeds = new();
            public int GrateCount;
            public List<(List<Vector3> Pts, Formats.Collision.CollisionFlags Flags)> Polys = new();
            public List<ArenaRaycaster>? StateRays;
            // the rays Nav() builds sets over (EchoesArena.cs:749), or null for one Build
            public List<ArenaRaycaster>? Sets => StateRays ?? (!Human && HeavyFrom < Jumps.Count ? new List<ArenaRaycaster> { Ray } : null);
            // the graph exactly as Nav() calls it
            public ArenaNav.Graph Real() => Sets is { } sets ? ArenaNav.BuildSets(sets, Anchors, Info.KillHeight, Jumps, Water, HeavyFrom, stand: Stands, human: Human)
                : ArenaNav.Build(Ray, Anchors, Info.KillHeight, Jumps, Water, noBots: NoBots, human: Human, stand: Stands);
        }

        // the import's Nav() inputs, from the imported files and the shipped placement file (EchoesArena.cs:702-758)
        static Arena Load(string room)
        {
            RoomMetadata meta = Metadata.GetRoomByName(room).Item1 ?? throw new ArgumentException($"no room {room}");
            var col = Formats.Collision.Collision.GetCollision(meta, roomLayerMask: -1);
            var cinfo = (Formats.Collision.MphCollisionInfo)col.Info;
            var tris = new List<(Vector3, Vector3, Vector3)>();
            var polys = new List<(List<Vector3> Pts, Formats.Collision.CollisionFlags Flags)>();
            foreach (Formats.Collision.CollisionData data in cinfo.Data)
            {
                var pts = Enumerable.Range(0, data.PointIndexCount).Select(i => cinfo.Points[cinfo.PointIndices[data.PointStartIndex + i]]).ToList();
                for (int j = 1; j + 1 < pts.Count; j++) tris.Add((pts[0], pts[j], pts[j + 1]));
                polys.Add((pts, data.Flags));
            }
            var a = new Arena { Room = room, Polys = polys };
            string archive = Path.GetDirectoryName(Path.Combine(Paths.FileSystem, meta.CollisionPath))!;
            a.Info = System.Text.Json.JsonSerializer.Deserialize<EchoesArena.Info>(File.ReadAllText(Path.Combine(archive, "arena.json")))!;
            // ([bot-bridge-search] 12-06) as Nav(): the grates are solid for bots (EchoesArena.cs:707), and Mining Plaza's
            // pillar/gate states are a ray each (EchoesArena.cs:715-721)
            var grates = (a.Info.Breakables ?? new()).Where(b => b.Kind == "grate").SelectMany(b => (IEnumerable<(Vector3, Vector3, Vector3)>)GrateTrisM.Invoke(null, new object[] { b })!).ToList();
            a.GrateCount = grates.Count / 12;
            var baseTris = tris.Concat(grates).ToList();
            a.Ray = new ArenaRaycaster(baseTris);
            if (a.Info.Pillars is { Count: > 0 and <= 3 } pillars)
            {
                MiningPlazaGate.GateSpot? gate = a.Info.Gate is { Tris.Length: > 0 } g ? g : null;
                int bits = pillars.Count + (gate != null ? 1 : 0);
                a.StateRays = Enumerable.Range(0, 1 << bits)
                    .Select(st => new ArenaRaycaster(baseTris.Concat(MiningPlazaPillars.StateTris(pillars, st & ((1 << pillars.Count) - 1)))
                        .Concat(gate != null ? MiningPlazaGate.StateTris(gate, (st >> pillars.Count & 1) != 0) : Enumerable.Empty<(Vector3, Vector3, Vector3)>()).ToList())).ToList();
            }
            var ents = Read.GetEntities(meta.EntityPath!, -1, firstHunt: false);
            a.Anchors = ents.Where(e => e.Type == EntityType.PlayerSpawn).Select(e => e.Position).ToList();
            a.EntitySeeds = ents.Where(e => e.Type is EntityType.PlayerSpawn or EntityType.ItemSpawn or EntityType.OctolithFlag or EntityType.FlagBase or EntityType.NodeDefense)
                .Select(e => (e.Type == EntityType.PlayerSpawn ? "spawn" : e.Type == EntityType.ItemSpawn ? "pickup" : "mode", $"arena {e.Type}", e.Position)).ToList();
            // a Prime 1 room's lava floor (Prime1Room.NoBots, set only during the import): from the note, as BotProbePrimeNav's
            var lava = a.Info.Notes.Select(t => System.Text.RegularExpressions.Regex.Match(t, @"lava floor \(MPH Lava terrain\) at (-?[0-9.]+)"))
                .Where(m => m.Success).Select(m => Single.Parse(m.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture)).ToList();
            if (lava.Count > 0)
            {
                ArenaRaycaster r0 = a.Ray;
                a.NoBots = lava.Select(y => (new Vector3(r0.Min.X - 1, r0.Min.Y - 1, r0.Min.Z - 1), new Vector3(r0.Max.X + 1, y + 0.1f, r0.Max.Z + 1))).ToList();
            }
            a.Water = (a.Info.Fluids ?? new()).Where(f => f.Kind == "water")
                .Select(f => (new Vector3(f.Min[0], f.Min[1], f.Min[2]), new Vector3(f.Max[0], f.Max[1], f.Max[2]))).ToList();
            var jumps = a.Info.Cannons.Where(c => !c.Dropped).Select(c => (c.PadV, c.TargetV)).ToList();
            var heavy = new List<(Vector3, Vector3)>();
            a.Placed = PlacedPickups.Files.Values.FirstOrDefault(f => f.Room == room);
            if (a.Placed is { } placed)
            {
                static Vector3 P(float[] v) => new Vector3(v[0], v[1], v[2]);
                heavy.AddRange(jumps.Where(j => PickupPlacement.ArenaHeavy(placed, j.Item1)));
                jumps.RemoveAll(j => PickupPlacement.ArenaHeavy(placed, j.Item1));
                foreach (PickupPlacement.JumpPadSpotData j in placed.JumpPads.Where(j => j.Pos is { Length: 3 } && j.Target is { Length: 3 }))
                {
                    (j.Carry == true ? jumps : heavy).Add((P(j.Pos), P(j.Target)));
                }
                if (Environment.GetEnvironmentVariable("NAVCOOK_NOPLACED") != "1") a.Anchors.AddRange(placed.Spawns.Where(sp => sp.Pos is { Length: 3 }).Select(sp => P(sp.Pos)));
            }
            a.HeavyFrom = jumps.Count;
            jumps.AddRange(heavy);
            a.Jumps = jumps;
            a.Stands = BotMarks.Stands(a.Placed);
            a.Human = Environment.GetEnvironmentVariable("NAVCOOK_HUMAN") is { Length: > 0 } hv ? hv == "1" : room.StartsWith("PRIME ") || EchoesArena.HumanEverywhere;
            if (meta.NodePath != null && Path.Combine(Paths.FileSystem, meta.NodePath) is { } np && File.Exists(np)) { a.NodeFile = File.ReadAllBytes(np); a.NodePath = meta.NodePath; }
            return a;
        }

        static ArenaNav.Graph Scan(Arena a, float spacing, bool keepAll, bool hops, List<Vector3>? given = null, object? forced = null)
        {
            object? was = HumanF.GetValue(null);
            HumanF.SetValue(null, a.Human);
            try
            {
                return (ArenaNav.Graph)BuildScanM.Invoke(null, new object?[] { a.Ray, a.Anchors, a.Info.KillHeight, a.Jumps, a.Water, null, true, 0f,
                    a.HeavyFrom < a.Jumps.Count ? a.HeavyFrom : int.MaxValue, false, a.NoBots, spacing, keepAll, hops, given, forced, a.Stands, null, null })!;
            }
            finally { HumanF.SetValue(null, was); }
        }

        static (List<Vector3> Nodes, object Ways) Thin(Arena a, ArenaNav.Graph fine)
        {
            object res = ThinM.Invoke(null, new object?[] { fine, a.Jumps, ArenaNav.Spacing / 1.5f, a.Stands })!;
            var t = res.GetType();
            return ((List<Vector3>)t.GetField("Item1")!.GetValue(res)!, t.GetField("Item2")!.GetValue(res)!);
        }

        static int Nearest(List<Vector3> nodes, Vector3 p)
        {
            int best = -1; float bd = Single.MaxValue;
            for (int i = 0; i < nodes.Count; i++) { float d = (nodes[i] - p).LengthSquared; if (d < bd) { bd = d; best = i; } }
            return best;
        }

        static bool[] Flood(int n, IEnumerable<int> start, Func<int, IEnumerable<int>> next)
        {
            var seen = new bool[n];
            var stack = new Stack<int>();
            foreach (int s in start) if (!seen[s]) { seen[s] = true; stack.Push(s); }
            while (stack.Count > 0) foreach (int v in next(stack.Pop())) if (!seen[v]) { seen[v] = true; stack.Push(v); }
            return seen;
        }

        // ArenaNav.StrongComponentOf over a whole graph: the kept component (most anchors, then size)
        static bool[] Kept(ArenaNav.Graph g, List<int> anchors, out List<int>[] rev)
        {
            int n = g.Nodes.Count;
            var r = new List<int>[n];
            for (int i = 0; i < n; i++) r[i] = new List<int>();
            for (int i = 0; i < n; i++) foreach ((int j, _) in g.Edges[i]) r[j].Add(i);
            rev = r;
            var keep = new bool[n];
            int bestA = 0, bestS = 0;
            var done = new bool[n];
            foreach (int a in anchors)
            {
                if (done[a]) continue;
                bool[] fwd = Flood(n, new[] { a }, i => g.Edges[i].Select(e => e.To));
                bool[] back = Flood(n, new[] { a }, i => r[i]);
                var comp = new bool[n];
                int size = 0;
                for (int i = 0; i < n; i++) if (comp[i] = fwd[i] && back[i]) { size++; done[i] = true; }
                int count = anchors.Count(k => comp[k]);
                if (count > bestA || count == bestA && size > bestS) { bestA = count; bestS = size; keep = comp; }
            }
            return keep;
        }

        // a pickup's floor node in a graph: within 2.25 m across (half the grid's 4.5) and 1.5 up or down, else -1
        static int FloorNode(List<Vector3> nodes, Vector3 p, float across)
        {
            int best = -1; float bd = Single.MaxValue;
            for (int i = 0; i < nodes.Count; i++)
            {
                Vector3 q = nodes[i];
                if (MathF.Abs(q.Y - p.Y) > 1.5f) continue;
                float d = (q.Xz - p.Xz).LengthSquared;
                if (d <= across * across && d < bd) { bd = d; best = i; }
            }
            return best;
        }

        static void Room(string room, float? aboveArg)
        {
            Arena a = Load(room);
            ArenaRaycaster ray = a.Ray;
            Console.WriteLine($"=== {room}: box {F(ray.Min)}..{F(ray.Max)}, kill {a.Info.KillHeight:0.0}, {a.Anchors.Count} anchors (spawns incl. placed), "
                + $"{a.Jumps.Count} pads (heavy from {a.HeavyFrom}), {a.Water.Count} water, {a.Stands.Count} stand marks, human {a.Human}, "
                + $"placed {(a.Placed == null ? "none" : $"{a.Placed.Pickups.Count} pickups, {a.Placed.Spawns.Count} spawns")}");
            // 0. the import's build, and is it the imported node file?
            ArenaNav.Graph real = ArenaNav.Build(ray, a.Anchors, a.Info.KillHeight, a.Jumps, a.Water, noBots: a.NoBots, human: a.Human, stand: a.Stands);
            bool same = a.NodeFile != null && ArenaNav.Write(real).AsSpan().SequenceEqual(a.NodeFile);
            float maxY = real.Nodes.Max(p => p.Y);
            float above = aboveArg ?? maxY;
            Console.WriteLine($"import's build: {real.Nodes.Count} nodes, top y {maxY:0.00}; {(same ? "SAME bytes as the imported node file" : a.NodeFile == null ? "no node file" : "DIFFERENT from the imported node file")}");
            Console.WriteLine($"looking above y {above:0.00}");
            List<Vector3> imp = real.Nodes;
            if (!same && a.NodePath != null)
            {
                NodeData nd = ReadNodeData.ReadData(a.NodePath);
                imp = nd.Data.SelectMany(s => s).SelectMany(s => s).Select(q => q.Position).Distinct().ToList();
                Console.WriteLine($"the imported node file ({a.NodePath}, {a.NodeFile!.Length} bytes): {imp.Count} nodes, top y {imp.Max(p => p.Y):0.00}, {imp.Count(p => p.Y > above)} above y {above:0.0}; "
                    + $"of them in today's build {imp.Count(p => real.Nodes.Any(q => (q - p).LengthSquared < 0.01f))}");
            }
            if (!a.Human)
            {
                Console.WriteLine("(not the human scan: the stage split below is written for it; stopping)");
                return;
            }

            // 1. floor samples: every surface a ray down each fine column meets above the line, and the first test it fails
            const float fine = 1.5f, height = 1.6f, stand = 0.51f;
            float x0 = ray.Min.X + fine / 2, z0 = ray.Min.Z + fine / 2;
            var why = new SortedDictionary<string, int>();
            var rejects = new List<(Vector3 P, string Why)>();
            int passed = 0;
            object? was = HumanF.GetValue(null);
            HumanF.SetValue(null, true);
            try
            {
                for (float x = x0; x < ray.Max.X; x += fine)
                {
                    for (float z = z0; z < ray.Max.Z; z += fine)
                    {
                        float top = ray.Max.Y + 1;
                        while (top > ray.Min.Y)
                        {
                            if (ray.Cast(new Vector3(x, top, z), new Vector3(x, ray.Min.Y - 1, z)) is not { } h) break;
                            float y = top - (top - (ray.Min.Y - 1)) * h.T;
                            var floor = new Vector3(x, y, z);
                            top = y - 0.05f;
                            if (y <= above) continue;
                            string? r = h.Normal.Y < stand ? "too steep (normal.y < 0.51: wall or underside)"
                                : y <= a.Info.KillHeight + 0.5f ? "under the kill height"
                                : ray.Cast(floor + Vector3.UnitY * 0.05f, floor + Vector3.UnitY * (height + 0.3f)) != null ? "no headroom (1.9 m)"
                                : DeadlyBeside(ray, floor, a.Info.KillHeight) ? "deadly drop within 0.8 m"
                                : !(bool)FootingM.Invoke(null, new object[] { ray, floor })! ? "no footing (fewer than 3 of 4 points at 0.35)"
                                : null;
                            if (r == null) { passed++; continue; }
                            why[r] = why.GetValueOrDefault(r) + 1;
                            rejects.Add((floor, r));
                        }
                    }
                }
            }
            finally { HumanF.SetValue(null, was); }
            Console.WriteLine($"STAGE a (floor samples, grid 1.5, above {above:0.0}): {passed} pass; rejected: {String.Join("; ", why.Select(kv => $"{kv.Key} {kv.Value}"))}");

            // 2. the fine graph, every part kept, and as the build keeps it (spawns' component + pockets)
            ArenaNav.Graph fineAll = Scan(a, fine, keepAll: true, hops: false);
            ArenaNav.Graph fineKept = Scan(a, fine, keepAll: false, hops: false);
            int n = fineAll.Nodes.Count;
            var upper = Enumerable.Range(0, n).Where(i => fineAll.Nodes[i].Y > above).ToList();
            var anchorsFine = a.Anchors.Select(p => Nearest(fineAll.Nodes, p)).Where(k => k >= 0).Distinct().ToList();
            bool[] keep = Kept(fineAll, anchorsFine, out List<int>[] rev);
            bool[] fromMain = Flood(n, Enumerable.Range(0, n).Where(i => keep[i]), i => fineAll.Edges[i].Select(e => e.To));
            bool[] toMain = Flood(n, Enumerable.Range(0, n).Where(i => keep[i]), i => rev[i]);
            var keptSet = new HashSet<Vector3>(fineKept.Nodes);
            int upKeptNoPockets = upper.Count(i => keep[i]), upKeptBuild = upper.Count(i => keptSet.Contains(fineAll.Nodes[i]));
            int inOnly = upper.Count(i => !keep[i] && fromMain[i] && !toMain[i]), outOnly = upper.Count(i => !keep[i] && !fromMain[i] && toMain[i]);
            int apart = upper.Count(i => !keep[i] && !fromMain[i] && !toMain[i]);
            int linkedAny = upper.Count(i => fineAll.Edges[i].Count > 0 || rev[i].Count > 0);
            Console.WriteLine($"STAGE b (fine graph, all parts): {n} nodes, {upper.Count} above; with any link {linkedAny}, with none {upper.Count - linkedAny}");
            Console.WriteLine($"STAGE c (spawns' component, {anchorsFine.Count} anchor nodes): above kept {upKeptNoPockets} before pockets, {upKeptBuild} after "
                + $"(build: {fineKept.Nodes.Count} kept of {n}); dropped above: reached from main only (no way back) {inOnly}, reach main only (no way in) {outOnly}, apart {apart}");
            // anchors that map to a node far from their spawn (a spawn up high mapped onto low floor)
            foreach (Vector3 s in a.Anchors.Where(s => s.Y > above))
            {
                int k = Nearest(fineAll.Nodes, s);
                Console.WriteLine($"  anchor {F(s)} -> fine node {F(fineAll.Nodes[k])} {(keep[k] ? "kept" : "dropped")} ({(fineAll.Nodes[k] - s).Length:0.0} away)");
            }
            // the upper parts (strongly connected), with their links to and from the kept part
            int[] comp = Tarjan(n, fineAll.Edges);
            foreach (var part in upper.GroupBy(i => comp[i]).OrderByDescending(p => p.Count()).Take(20))
            {
                var all = Enumerable.Range(0, n).Where(i => comp[i] == part.Key).ToList();
                var pts = all.Select(i => fineAll.Nodes[i]).ToList();
                Vector3 lo = pts.Aggregate(Vector3.ComponentMin), hi = pts.Aggregate(Vector3.ComponentMax);
                int outLinks = all.Sum(i => fineAll.Edges[i].Count(e => comp[e.To] != part.Key));
                int inLinks = all.Sum(i => rev[i].Count(j => comp[j] != part.Key));
                bool k0 = keep[all[0]];
                string state = k0 ? "KEPT" : fromMain[all[0]] && toMain[all[0]] ? "between" : fromMain[all[0]] ? "reached from main, no way back"
                    : toMain[all[0]] ? "reaches main, no way in" : "apart";
                Console.WriteLine($"  part {part.Key}: {all.Count} nodes, y {lo.Y:0.0}..{hi.Y:0.0}, x {lo.X:0.0}..{hi.X:0.0}, z {lo.Z:0.0}..{hi.Z:0.0}; "
                    + $"links out {outLinks}, in {inLinks}; {state}; in build {all.Count(i => keptSet.Contains(fineAll.Nodes[i]))}");
            }

            // 3. thin + rebuild (the build's own path: from the kept fine graph), and from every fine part for a look
            (List<Vector3> tn, object tw) = Thin(a, fineKept);
            ArenaNav.Graph rebuilt = Scan(a, ArenaNav.Spacing, keepAll: false, hops: true, given: tn, forced: tw);
            (List<Vector3> tnAll, object twAll) = Thin(a, fineAll);
            ArenaNav.Graph rebuiltAll = Scan(a, ArenaNav.Spacing, keepAll: true, hops: false, given: tnAll, forced: twAll);
            bool rebuiltSame = ArenaNav.Write(rebuilt).AsSpan().SequenceEqual(ArenaNav.Write(real));
            Console.WriteLine($"STAGE d (thin + rebuild): from the kept fine graph {tn.Count} thinned -> {rebuilt.Nodes.Count} kept, {rebuilt.Nodes.Count(p => p.Y > above)} above "
                + $"({(rebuiltSame ? "= the import's build" : "NOT the import's build")}); from every fine part {tnAll.Count} thinned, {rebuiltAll.Nodes.Count(p => p.Y > above)} above");

            // 4. the placed pickups (and spawns)
            if (a.Placed == null) return;
            var groups = new SortedDictionary<string, List<string>>();
            void Put(string g, string line) { if (!groups.TryGetValue(g, out var l)) groups[g] = l = new(); l.Add(line); }
            foreach ((string what, Vector3 p) in a.Placed.Pickups.Where(q => q.Pos is { Length: 3 }).Select(q => (q.Item, new Vector3(q.Pos[0], q.Pos[1], q.Pos[2])))
                .Concat(a.Placed.Spawns.Where(q => q.Pos is { Length: 3 }).Select(q => ("spawn", new Vector3(q.Pos[0], q.Pos[1], q.Pos[2])))))
            {
                int kr = FloorNode(real.Nodes, p, 3.2f);
                int kf = FloorNode(fineAll.Nodes, p, 1.1f);
                // the imported file's own nodes, by the match test's REACH rule (nearest node; beside = 3.5 across, 3 up or down)
                int ki = Nearest(imp, p);
                bool besideImp = (imp[ki].Xz - p.Xz).Length <= 3.5f && MathF.Abs(imp[ki].Y - p.Y) <= 3f;
                string line = $"{what} {F(p)} [import file: {(besideImp ? "node beside" : $"NO node beside, nearest {F(imp[ki])}")}]";
                if (kr >= 0) { Put("1 on kept floor", line + $" node {F(real.Nodes[kr])}"); continue; }
                if (kf >= 0)
                {
                    string st = keep[kf] ? "kept in the fine graph, lost in thin/rebuild" : fromMain[kf] && toMain[kf] ? "between"
                        : fromMain[kf] ? "dropped: reached from the kept part, no way back" : toMain[kf] ? "dropped: reaches the kept part, no way in" : "dropped: no link either way";
                    int part = comp[kf], size = comp.Count(c => c == part);
                    Put("2 floor found, dropped", line + $" fine {F(fineAll.Nodes[kf])} part {part} ({size} nodes): {st}");
                    continue;
                }
                // no floor node: what the column under it holds
                string col = "";
                if (ray.Cast(p + Vector3.UnitY * 1f, p - Vector3.UnitY * 3f) is { } h)
                {
                    float y = p.Y + 1f - 4f * h.T;
                    var near = rejects.Where(r => (r.P.Xz - p.Xz).Length < 1.1f && MathF.Abs(r.P.Y - y) < 0.3f).Select(r => r.Why).Distinct();
                    col = $"surface y {y:0.00} normal.y {h.Normal.Y:0.00}; samples near: {(near.Any() ? String.Join(", ", near) : "none rejected (between columns?)")}";
                }
                else col = "no surface within 3 m under it";
                Put("3 no floor", line + $": {col}");
            }
            foreach (var kv in groups)
            {
                Console.WriteLine($"PICKUPS {kv.Key}: {kv.Value.Count}");
                foreach (string l in kv.Value) Console.WriteLine($"  {l}");
            }
            // why the dropped parts that hold a placed spot have no way in: the lowest climbs from kept floor in reach, walked
            // with the human double jump (4.75) and as a gap jump (ArenaNav.WalkableProbe's trace)
            var held = a.Placed.Pickups.Select(q => q.Pos).Concat(a.Placed.Spawns.Select(q => q.Pos)).Where(v => v is { Length: 3 })
                .Select(v => new Vector3(v[0], v[1], v[2])).Where(v => FloorNode(real.Nodes, v, 3.2f) < 0)
                .Select(v => FloorNode(fineAll.Nodes, v, 1.1f)).Where(k => k >= 0 && !keep[k]).Select(k => comp[k]).Distinct();
            foreach (int part in held)
            {
                var tries = (from j in Enumerable.Range(0, n) where comp[j] == part from i in Enumerable.Range(0, n) where keep[i]
                             let u = fineAll.Nodes[i] let b = fineAll.Nodes[j] let rise = b.Y - u.Y let hz = (u.Xz - b.Xz).Length
                             where rise > -1 && rise < 8 && hz <= 6.75f orderby rise, hz select (u, b)).Take(4).ToList();
                Console.WriteLine($"WHY part {part}: {(tries.Count == 0 ? "no kept floor within 6.75 across and under 8 below" : $"{tries.Count} lowest climbs from kept floor")}");
                foreach ((Vector3 u, Vector3 b) in tries)
                {
                    var trace = new List<string>();
                    object? hw = HumanF.GetValue(null);
                    ArenaNav.Trace = trace.Add;
                    bool? ok = ArenaNav.WalkableProbe(ray, u, b, 4.75f, gap: false, human: true);
                    bool? okGap = ArenaNav.WalkableProbe(ray, u, b, 1.9f, gap: true, human: true);
                    ArenaNav.Trace = null;
                    HumanF.SetValue(null, hw);
                    Console.WriteLine($"  {F(u)} -> {F(b)} rise {b.Y - u.Y:0.00} across {(u.Xz - b.Xz).Length:0.0}: double {(ok == null ? "no" : ok == true ? "jump" : "walk")}, "
                        + $"gap {(okGap == null ? "no" : "yes")}; {String.Join(" | ", trace.Take(6))}");
                }
            }
        }

        // Build-order step 2 (report only): every seed (spawns, pickups and mode markers, the arena's own and the shipped
        // placement file's, and the "bots can stand here" marks) checked against the graph the import wrote (its node file:
        // one strongly connected part, ArenaNav.cs:574/603/606, so a node beside a seed is reached both ways). A seed with no
        // node beside it (the match test's REACH rule: nearest node, 3.5 across, 3 up or down) is listed with the reason,
        // from the same scan with every part kept (ArenaNav.Build keepAll): no floor there (and why), or floor in a part
        // left out (no way in, no way out, neither; with the lowest climb in from the kept part). Nothing is changed.
        static void Check(string room)
        {
            Arena a = Load(room);
            ArenaRaycaster ray = a.Ray;
            NodeData nd = ReadNodeData.ReadData(a.NodePath!);
            List<Vector3> imp = nd.Data.SelectMany(s => s).SelectMany(s => s).Where(q => q.NodeType != NodeType.Hazard).Select(q => q.Position).Distinct().ToList();
            bool sets = a.Sets != null;
            ArenaNav.Graph real = a.Real();
            bool same = ArenaNav.Write(real).AsSpan().SequenceEqual(a.NodeFile!);
            // ([bot-bridge-search] 12-06) how near this rebuild is to the import's graph: nodes at the same spot (0.1 m)
            var impAt = new HashSet<(int, int, int)>(imp.Select(q => ((int)MathF.Round(q.X * 10), (int)MathF.Round(q.Y * 10), (int)MathF.Round(q.Z * 10))));
            int realSame = real.Nodes.Count(q => impAt.Contains(((int)MathF.Round(q.X * 10), (int)MathF.Round(q.Y * 10), (int)MathF.Round(q.Z * 10))));
            Console.WriteLine($"FIDELITY;{room};import {imp.Count} nodes;rebuild here {real.Nodes.Count} nodes ({(sets ? $"{a.Sets!.Count} ray set(s)" : "one build")}, {a.GrateCount} grates);{realSame} at an import node's spot;{(same ? "SAME bytes" : "bytes differ")}");
            ArenaNav.Graph all = ArenaNav.Build(ray, a.Anchors, a.Info.KillHeight, a.Jumps, a.Water, noBots: a.NoBots, keepAll: true, human: a.Human, stand: a.Stands);
            int n = all.Nodes.Count;
            var spawnNodes = a.Anchors.Select(p => Nearest(all.Nodes, p)).Where(k => k >= 0).Distinct().ToList();
            bool[] mainScan = Kept(all, spawnNodes, out List<int>[] rev);
            // (keepAll skips the pocket pass, so its own spawns' part is short of what the build keeps: the main part here is
            // every node at a spot the import's graph or this build kept)
            var keptAt = new HashSet<(int, int, int)>(imp.Concat(real.Nodes).Select(q => ((int)MathF.Round(q.X * 10), (int)MathF.Round(q.Y * 10), (int)MathF.Round(q.Z * 10))));
            bool[] main = Enumerable.Range(0, n).Select(i => mainScan[i] || keptAt.Contains(((int)MathF.Round(all.Nodes[i].X * 10), (int)MathF.Round(all.Nodes[i].Y * 10), (int)MathF.Round(all.Nodes[i].Z * 10)))).ToArray();
            bool[] fromMain = Flood(n, Enumerable.Range(0, n).Where(i => main[i]), i => all.Edges[i].Select(e => e.To));
            bool[] toMain = Flood(n, Enumerable.Range(0, n).Where(i => main[i]), i => rev[i]);
            int[] comp = Tarjan(n, all.Edges);

            // the seeds, the same spot of the same kind once
            var seeds = new List<(string Kind, string Name, Vector3 Pos)>(a.EntitySeeds);
            static Vector3 P(float[] v) => new Vector3(v[0], v[1], v[2]);
            if (a.Placed is { } pf)
            {
                seeds.AddRange(pf.Spawns.Where(q => q.Pos is { Length: 3 }).Select(q => ("spawn", "placed spawn", P(q.Pos))));
                seeds.AddRange(pf.Pickups.Where(q => q.Pos is { Length: 3 }).Select(q => ("pickup", $"placed {q.Item}", P(q.Pos))));
                seeds.AddRange(pf.Modes.Where(q => q.Pos is { Length: 3 }).Select(q => ("mode", $"placed {q.Kind} team {q.Team}", P(q.Pos))));
            }
            seeds.AddRange(a.Stands.Select(p => ("stand", "stand mark", p)));
            var uniq = new List<(string Kind, string Name, Vector3 Pos)>();
            foreach (var sd in seeds) if (!uniq.Any(u => u.Kind == sd.Kind && (u.Pos - sd.Pos).LengthSquared < 0.25f)) uniq.Add(sd);

            // with every seed an anchor, which part would the build keep (StrongComponentOf: the one with the most anchors)
            var seedNodes = uniq.Select(sd => Nearest(all.Nodes, sd.Pos)).Where(k => k >= 0).Distinct().ToList();
            bool[] mainSeeds = Kept(all, seedNodes, out _);
            Console.WriteLine($"=== CHECK {room}: import graph {imp.Count} nodes ({(same ? "rebuilt here byte for byte" : sets ? "room-state sets: rebuilt here on one set, reasons approximate" : "not rebuilt byte for byte here: the collision file is packed; reasons approximate")}); "
                + $"every-part scan {n} nodes, spawns' part {mainScan.Count(b => b)} (no pockets), {mainSeeds.Count(b => b)} with every seed an anchor"
                + $"{(mainScan.SequenceEqual(mainSeeds) ? " (same part)" : " (A DIFFERENT PART)")}, main (kept spots) {main.Count(b => b)}; {uniq.Count} seeds");
            var reasons = new SortedDictionary<string, int>();
            int ok = 0;
            foreach ((string kind, string name, Vector3 p) in uniq)
            {
                int ki = Nearest(imp, p);
                float across = (imp[ki].Xz - p.Xz).Length, up = p.Y - imp[ki].Y;
                if (across <= 3.5f && MathF.Abs(up) <= 3f) { ok++; continue; }
                string why, cls;
                int k = -1; float bd = Single.MaxValue;
                for (int i = 0; i < n; i++)
                {
                    Vector3 q = all.Nodes[i];
                    float d = (q.Xz - p.Xz).LengthSquared;
                    if (MathF.Abs(q.Y - p.Y) <= 3f && d <= 3.5f * 3.5f && d < bd) { bd = d; k = i; }
                }
                if (k < 0)
                {
                    cls = "no floor";
                    why = "no floor: " + Column(a, p);
                }
                else if (main[k])
                {
                    cls = "floor in the main part, no node kept beside it";
                    why = $"{cls} (every-part node {F(all.Nodes[k])})";
                }
                else
                {
                    int part = comp[k], size = comp.Count(c => c == part);
                    cls = fromMain[k] && toMain[k] ? "between parts" : fromMain[k] ? "only a way in, no way out" : toMain[k] ? "only a way out, no way in" : "no way in or out";
                    why = $"{cls}: part of {size} nodes at {F(all.Nodes[k])}";
                    if (!fromMain[k])
                    {
                        // the lowest climb in from the main part, within a double jump's reach across
                        var best = (from j in Enumerable.Range(0, n) where comp[j] == part from i in Enumerable.Range(0, n) where main[i]
                                    let u = all.Nodes[i] let b = all.Nodes[j] let hz = (u.Xz - b.Xz).Length where hz <= 6.75f
                                    orderby b.Y - u.Y, hz select (u, b)).FirstOrDefault();
                        why += best.u == default && best.b == default ? "; no main-part floor within 6.75 across"
                            : $"; lowest climb in {F(best.u)} -> {F(best.b)}, {best.b.Y - best.u.Y:+0.0;-0.0} up, {(best.u.Xz - best.b.Xz).Length:0.0} across";
                    }
                }
                reasons[cls] = reasons.GetValueOrDefault(cls) + 1;
                Console.WriteLine($"CHECK;{room};{kind};{name};{F(p)};nearest node {F(imp[ki])} {across:0.0} across {up:+0.0;-0.0} up;{why}");
            }
            Console.WriteLine($"CHECKSUM;{room};{uniq.Count} seeds;{ok} ok;{uniq.Count - ok} listed;{String.Join(", ", reasons.Select(r => $"{r.Key} {r.Value}"))}");
        }

        // what a ray down the seed's column meets, and the first floor test it fails (ArenaNav.cs:405-407)
        static string Column(Arena a, Vector3 p)
        {
            ArenaRaycaster ray = a.Ray;
            float stand = a.Human ? 0.51f : 0.7f;
            var hits = new List<string>();
            float top = p.Y + 2f;
            for (int s = 0; s < 3 && top > p.Y - 6f; s++)
            {
                if (ray.Cast(new Vector3(p.X, top, p.Z), new Vector3(p.X, p.Y - 6f, p.Z)) is not { } h) break;
                float y = top - (top - (p.Y - 6f)) * h.T;
                var floor = new Vector3(p.X, y, p.Z);
                top = y - 0.05f;
                bool barred = a.NoBots?.Any(b => floor.X >= b.Min.X && floor.X <= b.Max.X && floor.Z >= b.Min.Z && floor.Z <= b.Max.Z && floor.Y >= b.Min.Y - 0.5f && floor.Y <= b.Max.Y) == true;
                object? was = HumanF.GetValue(null);
                HumanF.SetValue(null, a.Human);
                string r = h.Normal.Y < stand ? $"too steep (normal.y {h.Normal.Y:0.00})"
                    : y <= a.Info.KillHeight + 0.5f ? "under the kill height"
                    : ray.Cast(floor + Vector3.UnitY * 0.05f, floor + Vector3.UnitY * 1.9f) != null ? "no headroom"
                    : barred ? "no-bot floor (lava)"
                    : DeadlyBeside(ray, floor, a.Info.KillHeight) ? "deadly drop within 0.8 m"
                    : a.Human && !(bool)FootingM.Invoke(null, new object[] { ray, floor })! ? "no footing"
                    : "passes here (between grid columns, or no link to it)";
                HumanF.SetValue(null, was);
                hits.Add($"y {y:0.0} {r}");
            }
            // ([bot-bridge-search] 12-06) the nearest collision surface any way, and whether it is a spider ball track
            float bd = Single.MaxValue; Formats.Collision.CollisionFlags bf = default; Vector3 bq = default;
            foreach ((List<Vector3> pts, Formats.Collision.CollisionFlags fl) in a.Polys)
            {
                for (int j = 1; j + 1 < pts.Count; j++)
                {
                    Vector3 q = ClosestOnTri(p, pts[0], pts[j], pts[j + 1]);
                    float d = (q - p).LengthSquared;
                    if (d < bd) { bd = d; bf = fl; bq = q; }
                }
            }
            int spider = a.Polys.Count(t => (t.Flags & Formats.Collision.CollisionFlags.SpiderTrack) != 0
                && t.Pts.Any(v => (v - p).LengthSquared < 4f * 4f));
            string near = $"; nearest surface {MathF.Sqrt(bd):0.0} m at {F(bq)}{((bf & Formats.Collision.CollisionFlags.SpiderTrack) != 0 ? " (spider ball track)" : "")}, {spider} spider-track polygons within 4 m";
            return (hits.Count == 0 ? "no surface within 6 m under it" : String.Join(", ", hits)) + near;
        }

        static Vector3 ClosestOnTri(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
        {
            Vector3 ab = b - a, ac = c - a, ap = p - a;
            float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
            if (d1 <= 0 && d2 <= 0) return a;
            Vector3 bp = p - b; float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
            if (d3 >= 0 && d4 <= d3) return b;
            float vc = d1 * d4 - d3 * d2;
            if (vc <= 0 && d1 >= 0 && d3 <= 0) return a + ab * (d1 / (d1 - d3));
            Vector3 cp = p - c; float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
            if (d6 >= 0 && d5 <= d6) return c;
            float vb = d5 * d2 - d1 * d6;
            if (vb <= 0 && d2 >= 0 && d6 <= 0) return a + ac * (d2 / (d2 - d6));
            float va = d3 * d6 - d5 * d4;
            if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0) return b + (c - b) * ((d4 - d3) / (d4 - d3 + (d5 - d6)));
            float den = 1 / (va + vb + vc);
            return a + ab * (vb * den) + ac * (vc * den);
        }

        // ArenaNav's DeadlyBeside (ArenaNav.cs:380), copied for the reason count
        static bool DeadlyBeside(ArenaRaycaster ray, Vector3 f, float killHeight)
        {
            for (int i = 0; i < 16; i++)
            {
                float a = (i % 8) * MathF.PI / 4, d = i < 8 ? 0.4f : 0.8f;
                var top = new Vector3(f.X + MathF.Cos(a) * d, f.Y + 0.8f, f.Z + MathF.Sin(a) * d);
                if (ray.Cast(f + Vector3.UnitY * 0.8f, top) is null && ray.Cast(top, new Vector3(top.X, killHeight, top.Z)) is null) return true;
            }
            return false;
        }

        // strongly connected components (iterative Tarjan), as BotProbePrimeNav's
        static int[] Tarjan(int n, List<List<(int To, float Cost)>> edges)
        {
            var index = new int[n]; var low = new int[n]; var comp = new int[n]; var on = new bool[n];
            Array.Fill(index, -1);
            var stack = new Stack<int>(); int next = 0, comps = 0;
            for (int r = 0; r < n; r++)
            {
                if (index[r] >= 0) continue;
                var work = new Stack<(int V, int E)>();
                work.Push((r, 0)); index[r] = low[r] = next++; stack.Push(r); on[r] = true;
                while (work.Count > 0)
                {
                    (int v, int e) = work.Pop();
                    if (e < edges[v].Count)
                    {
                        work.Push((v, e + 1));
                        int w = edges[v][e].To;
                        if (index[w] < 0) { index[w] = low[w] = next++; stack.Push(w); on[w] = true; work.Push((w, 0)); }
                        else if (on[w]) low[v] = Math.Min(low[v], index[w]);
                        continue;
                    }
                    if (low[v] == index[v])
                    {
                        int w;
                        do { w = stack.Pop(); on[w] = false; comp[w] = comps; } while (w != v);
                        comps++;
                    }
                    if (work.Count > 0) { int u = work.Peek().V; low[u] = Math.Min(low[u], low[v]); }
                }
            }
            return comp;
        }
    }
}
