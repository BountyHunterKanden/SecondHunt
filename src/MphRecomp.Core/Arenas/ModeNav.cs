using System;
using System.Collections.Generic;
using System.Linq;
using MphRead;
using MphRead.Entities;
using MphRead.Formats;
using OpenTK.Mathematics;

namespace MphRecomp.Arenas
{
    // The bots' routes with the jump pads a match's mode switches off (the placer's "Off in a mode", owner 2026-12-03:
    // "remove some jump pads in main gyro chamber for capture only"). The import's node file (ArenaNav.Write) holds only
    // each node's next hop to every other; a pad's node leaves only by its flight. When the room loads in a mode whose
    // shipped placement file switches pads off (PlacedPickups.Extra drops the pads themselves), each such pad's flight is
    // cut here (SceneSetup.HostNodeData) and only the routes that took it are found again, over the ways the table still
    // shows (each node's hops), by length; every other route stays the import's, hop for hop. The pad's node gets back
    // the level walks that led onto it, so a bot standing there walks off. Done as the room loads, from the same shipped
    // file and the match's mode on every device (host, guests, replays), so an edit needs no re-import.
    // Only our own node files (ArenaNav: one list per set, no neighbour lists); a vanilla arena's file is left as it is.
    public static class ModeNav
    {
        // the last load's note (Tools checks print it)
        public static string LastNote { get; private set; } = "";

        // SceneSetup.HostNodeData: a multiplayer match (not the solo placer run: PlacedPickups.SpawnsEnabled, as Extra)
        public static NodeData Apply(int roomId, GameMode mode, NodeData data)
        {
            LastNote = "";
            if (!GameState.Multiplayer || !PlacedPickups.SpawnsEnabled) return data;
            // (and not for the menus' arena backdrop: nobody plays there, so no bot reads a route. Monitor Station's
            // routes took 157-230 ms of its 348-404 ms room load on PC, and the menus' first frame after a campaign quit
            // waited for that load on the Odin, 2026-12-12. Only the backdrop sets HostNoHunterResources)
            if (SceneSetup.HostNoHunterResources) return data;
            // (and the glass this mode puts back, Main Gyro Chamber's Capture pane: the hops through it shut, ModeGlass.cs)
            IReadOnlyList<ModeGlass.Pane> glass = ModeGlass.For(roomId, mode);
            PickupPlacement.FileData? file = PlacedPickups.At(roomId);
            // (and the links the move solver found no move for, with the stored moves on: BotMoveTable.Dead. A solve itself
            // runs with them off, BotMoveSolver.Settings, so it always sees every link)
            IReadOnlySet<(int, int)>? dead = PlayerEntity.HostBotMovePlay ? BotMoveTable.Dead(roomId) : null;
            IReadOnlyList<(Vector3, float)> unstandable = Unstandable(roomId);
            if (file == null && glass.Count == 0 && dead == null && unstandable.Count == 0) return data;
            List<Vector3> pads = file != null ? OffPads(file, mode) : new();
            // (and the owner's "no bots here" marks, the placer's Bot paths: every mode, BotMarks.cs)
            List<(Vector3, float)> noBots = file != null ? BotMarks.NoBots(file) : new();
            noBots.AddRange(unstandable);
            float? ceiling = file != null ? BotMarks.Ceiling(file) : null; // (and its bot height limit, owner 12-04)
            if (pads.Count == 0 && noBots.Count == 0 && ceiling == null && glass.Count == 0 && dead == null) return data;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            NodeData result = Cut(data, pads, ArenaNav.Links(roomId), out string note, noBots, ceiling,
                glass.Count > 0 ? (a, b) => ModeGlass.Blocks(glass, a, b) : null, dead);
            LastNote = note;
            Console.WriteLine($"mode nav: room {roomId} {mode}: {note} ({sw.Elapsed.TotalMilliseconds:0.0} ms)");
            return result;
        }

        // nodes no body can stand on, left out like a no-bot mark (no way leads onto them; their ids and ways out stay, so the
        // stored move tables still match). Owner 12-05 "Just node 287": Monitor Station's node 287 sits on a lip; a
        // hunter put on it slides 0.7 m off and drops, so the stored runup/2 to 285 jumped short and Kanden fell (stuck 30 s);
        // ~80 Monitor nodes slide like it in the solver's put test but play fine, so only the ones the owner picked. Owner
        // 12-05 "Mark 426 too": node 426 is the same kind of lip (Samus wedged beside it 11 s, then fell into the pit
        // under 457 and stuck 30 s)
        static IReadOnlyList<(Vector3, float)> Unstandable(int roomId) =>
            EchoesArena.All.FirstOrDefault(d => d.Id == roomId)?.Key == Prime1Room.MonitorStationKey
                ? new[] { (new Vector3(102.7f, 18.3f, 176.3f), 0.5f), (new Vector3(128.2f, 31.0f, 149.3f), 0.5f) }
                : Array.Empty<(Vector3, float)>();

        // the pads (where they stand) the file switches off in this mode: its own placed ones and the arena's
        public static List<Vector3> OffPads(PickupPlacement.FileData file, GameMode mode)
        {
            var list = new List<Vector3>();
            foreach (PickupPlacement.JumpPadSpotData jp in file.JumpPads)
            {
                if (PickupPlacement.Off(jp.Skip, mode) && jp.Pos is { Length: 3 } p) list.Add(new Vector3(p[0], p[1], p[2]));
            }
            foreach (PickupPlacement.ModeOffData m in file.ModeOff ?? new())
            {
                if (m.Kind == PickupPlacement.ModeOffPad && PickupPlacement.Off(m.Skip, mode) && m.Pos is { Length: 3 } p) list.Add(new Vector3(p[0], p[1], p[2]));
            }
            return list;
        }

        // how near a pad its node must be (the import puts it on the pad's spot)
        const float PadNodeReach = 1f;
        // a walk onto the pad's node turned round only when it's about level (a drop onto it isn't a way back up)
        const float WalkBackRise = 1f;

        public const int DeadEndNodes = 5;
        public static NodeData Cut(NodeData data, IReadOnlyList<Vector3> pads, IReadOnlyDictionary<(int, int), int>? kinds, out string note,
            IReadOnlyList<(Vector3 Pos, float Radius)>? noBots = null, float? ceiling = null, Func<Vector3, Vector3, bool>? blocked = null,
            IReadOnlySet<(int, int)>? dead = null)
        {
            int sets = data.Data.Count;
            if (sets == 0 || data.Data.Any(s => s.Count != 1))
            {
                note = "not an imported arena's node file (several lists): routes unchanged";
                return data;
            }
            var newSets = new List<IReadOnlyList<IReadOnlyList<NodeData3>>>(sets);
            int cutPads = 0, rerouted = 0, lost = 0, dropped = 0, shutHops = 0, deadCut = 0, apart = 0, nearRouted = 0;
            var noWay = new List<(int, int)>();
            var pocketList = new List<int>();
            string shutList = "";
            var lostTo = new SortedSet<int>();
            for (int s = 0; s < sets; s++)
            {
                IReadOnlyList<NodeData3> list = data.Data[s][0];
                int n = list.Count;
                for (int i = 0; i < n; i++)
                {
                    if (list[i].Id != i || list[i].Count2 != 0)
                    {
                        note = "not an imported arena's node file (ids or neighbour lists): routes unchanged";
                        return data;
                    }
                }
                // the table: next[src * n + dst]
                var next = new ushort[n * n];
                for (int src = 0; src < n; src++)
                {
                    NodeData3 node = list[src];
                    int at = node.Index1, dst = 0;
                    while (dst < n)
                    {
                        int run = node.Values[at], hop = node.Values[at + 1];
                        if (run <= 0) break;
                        for (int k = 0; k < run && dst < n; k++) next[src * n + dst++] = (ushort)hop;
                        at += 2;
                    }
                    for (; dst < n; dst++) next[src * n + dst] = (ushort)src;
                }
                // the pads' nodes
                var cut = new bool[n];
                foreach (Vector3 pad in pads)
                {
                    int best = -1;
                    float bestD = PadNodeReach * PadNodeReach;
                    for (int i = 0; i < n; i++)
                    {
                        float d = (list[i].Position - pad).LengthSquared;
                        if (d <= bestD) { bestD = d; best = i; }
                    }
                    if (best >= 0 && !cut[best]) { cut[best] = true; if (s == 0) cutPads++; }
                }
                // the ways the table shows: each node's hops
                var edges = new List<int>[n];
                for (int u = 0; u < n; u++)
                {
                    var e = new List<int>();
                    for (int d = 0; d < n; d++)
                    {
                        int h = next[u * n + d];
                        if (h != u && !e.Contains(h)) e.Add(h);
                    }
                    edges[u] = e;
                }
                // a cut pad's node: no flight; the level walks onto it turned round
                for (int p = 0; p < n; p++)
                {
                    if (!cut[p]) continue;
                    var back = new List<int>();
                    for (int x = 0; x < n; x++)
                    {
                        if (x == p || cut[x] || !edges[x].Contains(p)) continue;
                        if (kinds != null && kinds.ContainsKey((x, p))) continue;
                        if (MathF.Abs(list[x].Position.Y - list[p].Position.Y) > WalkBackRise) continue;
                        back.Add(x);
                    }
                    edges[p] = back;
                }
                // the owner's no-bot marks (BotMarks.cs): no way leads onto a node inside one (its own ways out stay, so a
                // bot that ends up there walks off)
                var drop = new bool[n];
                if (noBots is { Count: > 0 } || ceiling != null)
                {
                    for (int i = 0; i < n; i++)
                    {
                        drop[i] = noBots != null && BotMarks.Inside(noBots, list[i].Position) || BotMarks.Above(ceiling, list[i].Position); // (the height limit: owner 12-04)
                        if (drop[i] && s == 0) dropped++;
                    }
                }
                // the hops a mode's glass shuts (ModeGlass: Main Gyro Chamber's Capture pane): gone both as ways and as the
                // routes that took them. A node whose ways all led through the glass (the ledge inside Gyro's window: its
                // only way on was the hop out through it) is left out like a no-bot mark's, so no route ends on it
                var shut = new HashSet<(int, int)>();
                if (blocked != null)
                {
                    for (int u = 0; u < n; u++)
                    {
                        foreach (int v in edges[u])
                        {
                            if (blocked(list[u].Position, list[v].Position)) shut.Add((u, v));
                        }
                    }
                    if (shut.Count > 0)
                    {
                        // which nodes reach the far side of a shut hop, with the hops and without
                        bool[] Reach(bool without)
                        {
                            var seen = new bool[n];
                            var todo = new Stack<int>();
                            foreach ((int _, int v) in shut) { if (!seen[v]) { seen[v] = true; todo.Push(v); } }
                            while (todo.Count > 0)
                            {
                                int v = todo.Pop();
                                for (int u = 0; u < n; u++)
                                {
                                    if (seen[u] || !edges[u].Contains(v) || without && shut.Contains((u, v))) continue;
                                    seen[u] = true;
                                    todo.Push(u);
                                }
                            }
                            return seen;
                        }
                        bool[] before = Reach(false), after = Reach(true);
                        var stranded = Enumerable.Range(0, n).Where(u => before[u] && !after[u] && !cut[u] && !drop[u]).ToList();
                        // (a pane that parts the room in two real halves strands nobody: both halves keep their routes)
                        bool pocket = stranded.Count <= n / 4;
                        if (pocket) foreach (int u in stranded) drop[u] = true;
                        if (s == 0)
                        {
                            shutHops = shut.Count;
                            static string At(Vector3 v) => FormattableString.Invariant($"({v.X:0.0} {v.Y:0.0} {v.Z:0.0})");
                            shutList = string.Join(", ", shut.Take(8).Select(e => $"{e.Item1} {At(list[e.Item1].Position)} -> {e.Item2} {At(list[e.Item2].Position)}"))
                                + (stranded.Count == 0 ? "" : pocket ? $"; nodes left out behind it: {string.Join(" ", stranded.Take(12))}"
                                    : $"; {stranded.Count} nodes behind it kept (not a pocket)");
                        }
                    }
                    for (int u = 0; u < n; u++) edges[u].RemoveAll(v => shut.Contains((u, v)));
                }
                // the solver's dead links (BotMoveTable.Dead; only with the stored moves on): gone as ways and as the routes
                // that took them, like a shut hop
                if (dead != null)
                {
                    // (owner 12-05 "If you genuinely think cutting the dead links is the way to go then do it": cut
                    // whether or not it is the only way between two parts; the live bot failed 50 of Monitor Station's 122
                    // kept ones too. The solver gives a pad's own links the walk, so none of those is in the list)
                    for (int u = 0; u < n; u++)
                    {
                        foreach (int v in edges[u])
                        {
                            if (dead.Contains((u, v)) && !drop[v]) { shut.Add((u, v)); if (s == 0) deadCut++; }
                        }
                        edges[u].RemoveAll(v => shut.Contains((u, v)));
                    }
                    // a dead end: a node whose ways on now reach fewer than DeadEndNodes others (the four under Monitor
                    // Station's node 267, whose only way on was a dead link: the live bot stuck there 30 s). Left out like a
                    // no-bot mark's, so no route ends on it or leads into it. Not a whole part of the room nothing leads out
                    // of (that rule left out 141 of Monitor Station's nodes: tried and dropped, 12-05)
                    var seen = new int[n];
                    var todo = new Stack<int>();
                    var ends = new List<int>();
                    for (int u = 0; u < n; u++)
                    {
                        if (drop[u] || cut[u]) continue;
                        int count = 0;
                        seen[u] = u + 1;
                        todo.Push(u);
                        while (todo.Count > 0 && count < DeadEndNodes)
                        {
                            foreach (int v in edges[todo.Pop()])
                            {
                                if (drop[v] || seen[v] == u + 1) continue;
                                seen[v] = u + 1;
                                count++;
                                todo.Push(v);
                            }
                        }
                        todo.Clear();
                        if (count < DeadEndNodes) ends.Add(u);
                    }
                    foreach (int u in ends) drop[u] = true;
                    if (s == 0) { apart = ends.Count; pocketList.AddRange(ends); }
                }
                if (drop.Any(d => d))
                {
                    for (int u = 0; u < n; u++) edges[u].RemoveAll(v => drop[v]);
                }
                var rev = new List<(int From, float Cost)>[n];
                for (int i = 0; i < n; i++) rev[i] = new();
                for (int u = 0; u < n; u++)
                {
                    foreach (int v in edges[u]) rev[v].Add((u, (list[v].Position - list[u].Position).Length));
                }
                // per destination: the routes that pass a cut pad's node found again
                var state = new byte[n];   // 0 unknown, 1 takes a cut pad, 2 doesn't
                var path = new List<int>();
                var dist = new float[n];
                for (int dst = 0; dst < n; dst++)
                {
                    if (drop[dst]) continue;   // (below: routes to a dropped node go to the nearest one left)
                    Array.Clear(state);
                    state[dst] = 2;
                    bool any = false;
                    for (int src = 0; src < n; src++)
                    {
                        if (state[src] != 0) { any |= state[src] == 1; continue; }
                        path.Clear();
                        int u = src;
                        byte result = 2;
                        while (true)
                        {
                            if (state[u] != 0) { result = state[u]; break; }
                            if (cut[u] || drop[u]) { result = 1; break; }
                            path.Add(u);
                            int h = next[u * n + dst];
                            if (h == u || path.Count > n) { result = 2; break; }   // no route (or a broken table): left as it is
                            if (shut.Contains((u, h))) { result = 1; break; }   // (through a shut hop: found again below)
                            u = h;
                        }
                        if (result == 1 && state[u] == 0) state[u] = 1;
                        foreach (int x in path) state[x] = result;
                        any |= result == 1;
                    }
                    if (!any) continue;
                    Array.Fill(dist, float.MaxValue);
                    dist[dst] = 0;
                    var pq = new PriorityQueue<int, float>();
                    pq.Enqueue(dst, 0);
                    while (pq.TryDequeue(out int u, out float du))
                    {
                        if (du > dist[u]) continue;
                        foreach ((int v, float c) in rev[u])
                        {
                            if (du + c < dist[v]) { dist[v] = du + c; pq.Enqueue(v, dist[v]); }
                        }
                    }
                    for (int src = 0; src < n; src++)
                    {
                        if (state[src] != 1) continue;
                        int hop = src;
                        float best = float.MaxValue;
                        foreach (int v in edges[src])
                        {
                            float c = (list[v].Position - list[src].Position).Length;
                            if (dist[v] < float.MaxValue && c + dist[v] < best) { best = c + dist[v]; hop = v; }
                        }
                        next[src * n + dst] = (ushort)hop;
                        if (s == 0) { if (hop == src) { lost++; lostTo.Add(dst); } else rerouted++; }
                        if (hop == src && dead != null) noWay.Add((src, dst));
                    }
                }
                // with the dead links cut the room can be in parts that only lead one way, so a goal can have no route at
                // all, and MPH's bot then gets its own node as the next hop and dithers on it (ArenaNav.StrongComponentOf,
                // owner 10-09 "rapidly moving back and forth"). Such a route goes to the node nearest the goal that the
                // start still reaches, as a route to a left-out node does below
                if (noWay.Count > 0)
                {
                    int[] part = Parts(edges, drop);
                    var reach = new Dictionary<int, List<int>>();   // by part (a left-out start: its own, -1 - node)
                    var nearest = new Dictionary<(int, int), int>();
                    var mark = new bool[n];
                    var todo = new Stack<int>();
                    foreach ((int src, int dst) in noWay)
                    {
                        int key = part[src] >= 0 ? part[src] : -1 - src;
                        if (!nearest.TryGetValue((key, dst), out int q))
                        {
                            if (!reach.TryGetValue(key, out List<int>? can))
                            {
                                can = new List<int>();
                                Array.Clear(mark);
                                mark[src] = true;
                                todo.Push(src);
                                while (todo.Count > 0)
                                {
                                    foreach (int v in edges[todo.Pop()])
                                    {
                                        if (mark[v]) continue;
                                        mark[v] = true;
                                        can.Add(v);
                                        todo.Push(v);
                                    }
                                }
                                reach[key] = can;
                            }
                            q = -1;
                            float bestQ = float.MaxValue;
                            foreach (int v in can)
                            {
                                float d = (list[v].Position - list[dst].Position).LengthSquared;
                                if (d < bestQ) { bestQ = d; q = v; }
                            }
                            nearest[(key, dst)] = q;
                        }
                        // (q is in the start's part or past it: the start has a route to it; -1 = the start leads nowhere)
                        if (q >= 0 && q != src && next[src * n + q] != src)
                        {
                            next[src * n + dst] = next[src * n + q];
                            if (s == 0) nearRouted++;
                        }
                    }
                    noWay.Clear();
                }
                // a route whose goal is a dropped node goes to the nearest node left instead (as ArenaNav.BuildSets does for a
                // node a room state lacks); from that node, it's there
                for (int dst = 0; dst < n; dst++)
                {
                    if (!drop[dst]) continue;
                    int q = -1;
                    float bestQ = float.MaxValue;
                    for (int v = 0; v < n; v++)
                    {
                        if (drop[v] || cut[v]) continue;
                        float d = (list[v].Position - list[dst].Position).LengthSquared;
                        if (d < bestQ) { bestQ = d; q = v; }
                    }
                    if (q < 0) continue;
                    for (int src = 0; src < n; src++)
                    {
                        next[src * n + dst] = src == dst || src == q ? (ushort)src : next[src * n + q];
                    }
                }
                // written back as the import writes it: runs of one hop
                var values = new List<ushort>();
                var nodes = new List<NodeData3>(n);
                for (int src = 0; src < n; src++)
                {
                    int index1 = values.Count, dst = 0;
                    while (dst < n)
                    {
                        ushort hop = next[src * n + dst];
                        int run = 1;
                        while (dst + run < n && next[src * n + dst + run] == hop) run++;
                        values.Add((ushort)run);
                        values.Add(hop);
                        dst += run;
                    }
                    nodes.Add(new NodeData3(list[src], index1, values));
                }
                newSets.Add(new List<IReadOnlyList<NodeData3>> { nodes });
            }
            note = (dead != null ? $"{deadCut} links with no move cut, {apart} dead-end nodes left out{(apart > 0 ? $" ({string.Join(" ", pocketList.Take(16))})" : "")}, " : "") + (blocked != null ? $"{shutHops} hops shut by the mode's glass{(shutList.Length > 0 ? " [" + shutList + "]" : "")}, " : "") + $"{cutPads} of {pads.Count} pads cut, {dropped} nodes in {noBots?.Count ?? 0} no-bot marks{(ceiling is float lim ? " or above the height limit " + lim.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture) : "")}, from {sets} set(s); {rerouted} routes found again, {lost} left with none{(nearRouted > 0 ? $" ({nearRouted} of them now go as near as the start can get)" : "")}{(lostTo.Count > 0 ? " (to nodes " + string.Join(" ", lostTo.Take(12)) + ")" : "")}";
            return new NodeData(data.Header, data.SetIndices, newSets);
        }

        // each kept node's part: the nodes that all reach each other over these ways (ways onto a dropped node don't count;
        // a dropped node has no part, -1)
        static int[] Parts(List<int>[] edges, bool[] drop)
        {
            int n = edges.Length;
            var back = new List<int>[n];
            for (int i = 0; i < n; i++) back[i] = new();
            for (int u = 0; u < n; u++)
            {
                if (drop[u]) continue;
                foreach (int v in edges[u]) { if (!drop[v]) back[v].Add(u); }
            }
            // (Kosaraju: finish order forward, then parts backward)
            var order = new List<int>(n);
            var seen = new bool[n];
            var stack = new Stack<(int Node, int At)>();
            for (int r = 0; r < n; r++)
            {
                if (seen[r] || drop[r]) continue;
                seen[r] = true;
                stack.Push((r, 0));
                while (stack.Count > 0)
                {
                    (int u, int at) = stack.Pop();
                    if (at < edges[u].Count)
                    {
                        stack.Push((u, at + 1));
                        int v = edges[u][at];
                        if (!seen[v] && !drop[v]) { seen[v] = true; stack.Push((v, 0)); }
                    }
                    else order.Add(u);
                }
            }
            var part = new int[n];
            Array.Fill(part, -1);
            int parts = 0;
            var todo = new Stack<int>();
            for (int i = order.Count - 1; i >= 0; i--)
            {
                int r = order[i];
                if (part[r] >= 0) continue;
                part[r] = parts;
                todo.Push(r);
                while (todo.Count > 0)
                {
                    int u = todo.Pop();
                    foreach (int v in back[u]) { if (part[v] < 0) { part[v] = parts; todo.Push(v); } }
                }
                parts++;
            }
            return part;
        }
    }
}
