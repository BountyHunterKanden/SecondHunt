using System;
using System.Collections.Generic;
using System.Linq;
using MphRead.Entities;
using MphRead.Formats;
using MphRecomp.Campaign;
using OpenTK.Mathematics;

namespace MphRead
{
    // The match test (docs/BOT_MATCH_BEHAVIOUR_PLAN.md Phase 1, 12-06 [bot-match-test]; owner: "bots should NEVER just be
    // going around in circles or back and forth in once spot. they should always be navigating and maybe sometimes stop
    // to aim ONLY as they do in vanilla"). Built on BotProbeStall.cs's swings and flips, but judged over a whole match and
    // with no excuse for a target that is merely set. Every alive bot, every step, is one of:
    //   engaged     it sees its target player, the target is within MtRange, and it fired in the last second or its aim
    //               is within MtAim degrees of the target
    //   idle        not engaged for most of a window, and the window is one of (first that fits, in this order):
    //     parked      4 s within 1.5 of one spot
    //     pacing      6 s within 3 of one spot while walking 8+ (back and forth, circles)
    //     flipping    6 s within 6 of one spot with its next route node changing 5+ times among 4 or fewer nodes
    //     island      15 s within 8 of one spot while its goal is 10+ away
    //     noprogress  10 s with one fixed goal (an item or a route's end node), 3+ away, never 2 nearer than at the start
    //   travelling  everything else
    // It reads only (plus the AI's own sight test, which the probe's aim measure already calls), so it runs on a live probe
    // match (-botprobe, every match) and on a replay (-replaymatchtest <file> [sidecar]). Per life the samples are kept
    // and judged when it ends; MtReport prints each idle stretch (time, place, goal), idle seconds per bot and kind, and
    // the game's recoveries per bot-minute (the counters PlayerAiUnstick / PlayerAiMovePlay / PlayerAiEdgeJump already keep).
    internal static partial class BotProbe
    {
        private const float MtRange = 40;
        private const float MtAim = 15;
        private static readonly string[] MtKinds = { "parked", "pacing", "flipping", "island", "noprogress", "snipercamp" }; // (the last isn't idle: vanilla's sniper camp, AI states 4/97)
        internal static bool MtLog = true; // a line per idle stretch
        internal static float MtMinLine = 0; // only stretches this long (s) get a line

        private struct MtSample
        {
            public Vector3 Pos;
            public bool Engaged;
            public int Node; // next route node id (-1: none)
            public int GoalKey; // 0: none; an item (negative) or a route end node (id + 1)
            public Vector3 Goal;
            public short GoalItem; // the item's type (-1: a node)
            public int End; // the route's end node id (-1: none)
            public short State; // the AI's leaf state
        }

        private sealed class MtBot
        {
            public readonly List<MtSample> Life = new();
            public long LifeFrom;
            public bool Sees;
            public string Name = "";
            public int Level;
            public int Alive, EngagedFrames;
            public readonly int[] Idle = new int[6];
            public short State; // the AI's leaf state, sampled every 15 steps
            public readonly List<string> Lines = new();
        }

        // stays: radii (island, pacing, parked) and their limits in steps (not engaged, whatever it does); mtlimits=
        private static readonly float[] MtRadii = { 8, 4, 1.5f };
        internal static readonly int[,] MtLimits = { { 900, 1800 }, { 360, 720 }, { 240, 480 } };
        // every stay of 2 s+ in the run, per radius: (steps, engaged steps, label)
        private static readonly List<(int Len, int Eng, string Label)>[] MtStays = { new(), new(), new() };
        private static readonly List<(int T, int Len, int Eng)> MtStaysNow = new();

        private static void MtStay(int t, int len, int engaged)
        {
            MtStaysNow.Add((t, len, engaged));
        }

        private static readonly Dictionary<int, MtBot> MtBots = new();
        private static readonly long[] MtRecovBase = new long[13];
        private static bool MtStarted;
        // totals over the run: bot frames, engaged frames, idle frames per kind, recoveries
        private static long MtAllAlive, MtAllEngaged;
        private static readonly long[] MtAllIdle = new long[6];
        private static readonly long[] MtAllRecov = new long[13];
        private static readonly string[] MtRecovNames = { "unmorphs", "climbs", "give-ups", "drifts", "link jumps", "item give-ups",
            "item no-gain", "out of reach", "move replays", "move next-best", "move marks", "lift escapes", "walled items" };

        internal static bool MtRecovLines;
        private static readonly long[] MtRecovNow = new long[13], MtRecovLast = new long[13];
        private static void MtRecov(long[] into)
        {
            int[] uc = PlayerEntity.HostUnstickCounts;
            int[] mc = PlayerEntity.HostMovePlayCounts;
            for (int i = 0; i < 6; i++) into[i] = uc[i];
            into[6] = PlayerEntity.HostItemNoGainCount;
            into[7] = PlayerEntity.HostOutOfReachCount;
            into[8] = mc[7];
            into[9] = mc[8];
            into[10] = mc[9];
            into[11] = PlayerEntity.HostLiftEscapeCount;
            into[12] = PlayerEntity.HostItemWalledCount;
        }

        // every step, live match or replay
        internal static void MatchTestStep(CampaignHost host)
        {
            if (!MtStarted)
            {
                MtStarted = true;
                MtRecov(MtRecovBase);
            }
            long frame = host.Frame;
            if (MtRecovLines) // mtrecov=on: a line each time a recovery fires, with where the bots are
            {
                MtRecov(MtRecovNow);
                for (int i = 0; i < 13; i++)
                {
                    if (MtRecovNow[i] != MtRecovLast[i] && i != 12)
                    {
                        Console.WriteLine($"RECOV {MtTime(frame)} {MtRecovNames[i]} +{MtRecovNow[i] - MtRecovLast[i]} | " + String.Join(" ", Enumerable.Range(0, PlayerEntity.MaxPlayers)
                            .Where(q => PlayerEntity.Players[q].IsBot && PlayerEntity.Players[q].LoadFlags.TestFlag(LoadFlags.Active))
                            .Select(q => $"s{q} {Fmt(PlayerEntity.Players[q].Position)} n{PlayerEntity.Players[q].AiData.AuditTarget?.Id ?? -1}")));
                    }
                    MtRecovLast[i] = MtRecovNow[i];
                }
            }
            for (int i = 0; i < PlayerEntity.MaxPlayers; i++)
            {
                PlayerEntity p = PlayerEntity.Players[i];
                if (!p.IsBot || !p.LoadFlags.TestFlag(LoadFlags.Active))
                {
                    continue;
                }
                if (!MtBots.TryGetValue(i, out MtBot? b))
                {
                    MtBots[i] = b = new MtBot { Name = p.Hunter.ToString(), Level = p.BotLevel };
                }
                bool live = p.Health > 0 && !p.NetFrozen && GameState.MatchState == MatchState.InProgress;
                if (!live)
                {
                    MtEndLife(b, i);
                    continue;
                }
                if (b.Life.Count == 0)
                {
                    b.LifeFrom = frame;
                    b.Sees = false;
                }
                PlayerEntity? target = p.AiData.HostTargetPlayer;
                bool engaged = false;
                if (target != null && target.Health > 0)
                {
                    if (frame % 4 == 0 || b.Life.Count == 0)
                    {
                        b.Sees = p.AiData.HostSees(target);
                    }
                    Vector3 to = target.Position.AddY(target.IsAltForm ? 0.5f : 1) - p.CameraInfo.Position;
                    float dist = to.Length;
                    if (b.Sees && dist <= MtRange)
                    {
                        float aim = dist < 0.01f ? 0 : MathHelper.RadiansToDegrees(MathF.Acos(Math.Clamp(
                            Vector3.Dot(p.CameraInfo.Facing.Normalized(), to / dist), -1, 1)));
                        engaged = p.TimeSinceShot < 60 || aim <= MtAim;
                    }
                }
                else
                {
                    b.Sees = false;
                }
                if (frame % 15 == 0 || b.Life.Count == 0)
                {
                    string st = p.AiData.HostState;
                    b.State = Int16.TryParse(st.AsSpan(st.LastIndexOf('/') + 1), out short leaf) ? leaf : (short)-1;
                }
                var s = new MtSample { State = b.State, Pos = p.Position, Engaged = engaged, Node = p.AiData.AuditTarget?.Id ?? -1, GoalItem = -1, End = p.AiData.AuditGoal?.Id ?? -1 };
                if (MtNodes == null && !MtRoutesTried) MtBuildRoutes(host, p);
                if (p.AiData.HostTargetItem is ItemInstanceEntity item)
                {
                    s.GoalKey = -1 - System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(item) % 1000000;
                    s.Goal = item.Position;
                    s.GoalItem = (short)item.ItemType;
                }
                else if (p.AiData.AuditGoal is NodeData3 end)
                {
                    s.GoalKey = end.Id + 1;
                    s.Goal = end.Position;
                }
                b.Life.Add(s);
            }
        }

        private static string MtTime(long frame)
        {
            float t = frame / 60f;
            return $"{(int)t / 60}:{t % 60:00.0}";
        }

        private static void MtEndLife(MtBot b, int seat)
        {
            List<MtSample> life = b.Life;
            int n = life.Count;
            if (n == 0)
            {
                return;
            }
            var kind = new sbyte[n];
            Array.Fill(kind, (sbyte)-1);
            // prefix sums for the engaged share and the walked path
            var eng = new int[n + 1];
            var path = new float[n + 1];
            for (int i = 0; i < n; i++)
            {
                eng[i + 1] = eng[i] + (life[i].Engaged ? 1 : 0);
                float step = i == 0 ? 0 : (life[i].Pos - life[i - 1].Pos).Xz.Length;
                path[i + 1] = path[i] + (step < 3 ? step : 0);
            }
            bool Quiet(int a, int z) => (eng[z] - eng[a]) * 4 < z - a; // engaged under a quarter of it
            void Mark(int a, int z, int k)
            {
                for (int i = a; i < z; i++) kind[i] = (sbyte)k;
            }
            // lowest priority first: a later mark overwrites
            for (int z = 600; z <= n; z += 15) // noprogress
            {
                int a = z - 600;
                if (!Quiet(a, z) || life[a].GoalKey == 0) continue;
                int key = life[a].GoalKey;
                float start = (life[a].Goal - life[a].Pos).Length, best = start;
                bool same = true;
                for (int i = a; i < z && same; i++)
                {
                    same = life[i].GoalKey == key;
                    best = MathF.Min(best, (life[i].Goal - life[i].Pos).Length);
                }
                if (same && (life[z - 1].Goal - life[z - 1].Pos).Length > 3 && best > start - 2) Mark(a, z, 4);
            }
            for (int z = 360; z <= n; z += 15) // flipping
            {
                int a = z - 360;
                if (!Quiet(a, z)) continue;
                int changes = 0;
                var ids = new HashSet<int>();
                for (int i = a; i < z; i++)
                {
                    if (life[i].Node < 0) continue;
                    ids.Add(life[i].Node);
                    if (i > a && life[i - 1].Node >= 0 && life[i].Node != life[i - 1].Node) changes++;
                }
                if (changes >= 5 && ids.Count <= 4) Mark(a, z, 2);
            }
            // stays: the longest stretch ending at each step that fits a box of diagonal 2r (r = 8 island, 4 pacing, 1.5
            // parked). One of MtLimits[.., 1] steps is idle whatever the bot does (longer than a vanilla bot stays put,
            // shooting or not); one of MtLimits[.., 0] steps is idle when the bot isn't engaged for it
            var far = new int[n + 1];
            for (int i = 0; i < n; i++)
            {
                far[i + 1] = far[i] + (life[i].GoalKey != 0 && (life[i].Goal - life[i].Pos).Length > 10 ? 1 : 0);
            }
            for (int t = 0; t < 3; t++)
            {
                float diag = 2 * MtRadii[t];
                int quietLen = MtLimits[t, 0], anyLen = MtLimits[t, 1], k = 3 - t * 2 + (t == 2 ? 1 : 0); // 3 island, 1 pacing, 0 parked
                var mins = new LinkedList<int>[3];
                var maxs = new LinkedList<int>[3];
                for (int c = 0; c < 3; c++) { mins[c] = new LinkedList<int>(); maxs[c] = new LinkedList<int>(); }
                float C(int i, int c) => c == 0 ? life[i].Pos.X : c == 1 ? life[i].Pos.Y : life[i].Pos.Z;
                int a = 0;
                bool grew = false; // (the stretch grew at the last step: its end is one stay)
                for (int z = 0; z < n; z++)
                {
                    for (int c = 0; c < 3; c++)
                    {
                        while (mins[c].Count > 0 && C(mins[c].Last!.Value, c) >= C(z, c)) mins[c].RemoveLast();
                        mins[c].AddLast(z);
                        while (maxs[c].Count > 0 && C(maxs[c].Last!.Value, c) <= C(z, c)) maxs[c].RemoveLast();
                        maxs[c].AddLast(z);
                    }
                    bool moved = false;
                    while (true)
                    {
                        float dx = C(maxs[0].First!.Value, 0) - C(mins[0].First!.Value, 0), dy = C(maxs[1].First!.Value, 1) - C(mins[1].First!.Value, 1),
                            dz = C(maxs[2].First!.Value, 2) - C(mins[2].First!.Value, 2);
                        if (dx * dx + dy * dy + dz * dz < diag * diag) break;
                        if (!moved && grew && z - a >= 120) MtStay(t, z - a, eng[z] - eng[a]); // the stay [a, z) ends here
                        moved = true;
                        a++;
                        for (int c = 0; c < 3; c++)
                        {
                            if (mins[c].First!.Value < a) mins[c].RemoveFirst();
                            if (maxs[c].First!.Value < a) maxs[c].RemoveFirst();
                        }
                    }
                    grew = !moved;
                    int len = z + 1 - a;
                    if (z == n - 1 && len >= 120) MtStay(t, len, eng[z + 1] - eng[a]);
                    bool goalFar(int from) => t != 0 || (far[z + 1] - far[from]) * 4 >= (z + 1 - from) * 3;
                    if (len >= anyLen && goalFar(a)) Mark(a, z + 1, k);
                    else if (len >= quietLen && Quiet(z + 1 - quietLen, z + 1) && goalFar(z + 1 - quietLen)) Mark(z + 1 - quietLen, z + 1, k);
                }
            }
            b.Alive += n;
            b.EngagedFrames += eng[n];
            for (int i = 0; i < n;)
            {
                int k = kind[i];
                int j = i;
                while (j < n && kind[j] == k) j++;
                if (k >= 0)
                {
                    int idle = j - i, engIn = 0, camp = 0; // (all of it: not engaged for it, or put longer than a vanilla bot stays)
                    for (int q = i; q < j; q++)
                    {
                        if (life[q].Engaged) engIn++;
                        if (life[q].State == 4 || life[q].State == 97) camp++;
                    }
                    if (k <= 1 && camp * 2 >= idle) k = 5; // vanilla's sniper camp (33 s unseen), not idle
                    b.Idle[k] += idle;
                    if (MtLog && (j - i) / 60f >= MtMinLine)
                    {
                        MtSample s = life[i + (j - i) / 2];
                        Vector3 mid = Vector3.Zero;
                        for (int q = i; q < j; q++) mid += life[q].Pos / (j - i);
                        string goal = s.GoalKey == 0 ? "none" : (s.GoalItem >= 0 ? ((ItemType)s.GoalItem).ToString() : $"node {s.GoalKey - 1}")
                            + $" {Fmt(s.Goal)} dist {(s.Goal - s.Pos).Length:0.0}";
                        var nodes = new List<int>();
                        for (int q = i; q < j && nodes.Count < 8; q++)
                        {
                            if (life[q].Node >= 0 && !nodes.Contains(life[q].Node)) nodes.Add(life[q].Node);
                        }
                        b.Lines.Add($"IDLE s{seat} {b.Name} L{b.Level} {MtKinds[k],-10} {MtTime(b.LifeFrom + i)}-{MtTime(b.LifeFrom + j)} ({(j - i) / 60f:0.0} s, engaged {engIn / 60f:0.0}) "
                            + $"at {Fmt(mid)} goal {goal} nodes {String.Join(" ", nodes)} st {s.State} | {MtRouteText(s.Node, s.End)}");
                    }
                }
                i = j;
            }
            life.Clear();
        }

        // after a match (or a replay): prints it, adds it to the run's totals, and clears for the next
        internal static void MatchTestReport(string label)
        {
            var now = new long[13];
            MtRecov(now);
            long alive = 0, engaged = 0;
            var idle = new long[6];
            foreach ((int seat, MtBot b) in MtBots.OrderBy(k => k.Key))
            {
                MtEndLife(b, seat);
                foreach (string line in b.Lines) Console.WriteLine($"{line} [{label}]");
                alive += b.Alive;
                engaged += b.EngagedFrames;
                for (int k = 0; k < 6; k++) idle[k] += b.Idle[k];
                Console.WriteLine($"MATCHTEST {label} s{seat} {b.Name} L{b.Level}: alive {b.Alive / 60f:0.0} s, engaged {b.EngagedFrames / 60f:0.0}, idle {b.Idle.Take(5).Sum() / 60f:0.0} ("
                    + String.Join(", ", MtKinds.Select((name, k) => $"{name} {b.Idle[k] / 60f:0.0}")) + ")");
            }
            double min = Math.Max(alive / 3600.0, 1e-9);
            // MT;label;bot-minutes;engaged s;idle s per kind (5);recoveries (13)
            Console.WriteLine($"MT;{label};{alive / 3600.0:0.00};{engaged / 60f:0.0};" + String.Join(";", idle.Select(v => $"{v / 60f:0.0}")) + ";"
                + String.Join(";", now.Select((v, i) => (v - MtRecovBase[i]).ToString())));
            // (PlayerAiGoalReach.cs) item looks passed over for no route / the other floor, goals swapped, roam spots picked
            Console.WriteLine($"GOALREACH;{label};{PlayerEntity.HostGoalNoRouteItemCount - MtGoalBase[0]};{PlayerEntity.HostGoalFloorItemCount - MtGoalBase[1]};"
                + $"{PlayerEntity.HostGoalSwapCount - MtGoalBase[2]};{PlayerEntity.HostGoalRoamCount - MtGoalBase[3]}");
            MtGoalBase[0] = PlayerEntity.HostGoalNoRouteItemCount; MtGoalBase[1] = PlayerEntity.HostGoalFloorItemCount;
            MtGoalBase[2] = PlayerEntity.HostGoalSwapCount; MtGoalBase[3] = PlayerEntity.HostGoalRoamCount;
            MtAllAlive += alive;
            MtAllEngaged += engaged;
            for (int k = 0; k < 6; k++) MtAllIdle[k] += idle[k];
            for (int i = 0; i < 13; i++) MtAllRecov[i] += now[i] - MtRecovBase[i];
            foreach ((int t, int len, int e) in MtStaysNow) MtStays[t].Add((len, e, label));
            MtStaysNow.Clear();
            MtBots.Clear();
            MtStarted = false;
            MtNodes = null;
            MtRoutesTried = false;
        }

        internal static void MatchTestTotal()
        {
            // how long bots stay put (the limits come from vanilla bots on vanilla arenas): stays per bot-minute at least
            // this long, any / not engaged (engaged under a quarter of it), and the longest
            double mins = Math.Max(MtAllAlive / 3600.0, 1e-9);
            int[] marks = { 2, 3, 4, 5, 6, 8, 10, 12, 15, 20, 30, 45, 60 };
            for (int t = 2; t >= 0; t--)
            {
                List<(int Len, int Eng, string Label)> list = MtStays[t];
                Console.WriteLine($"STAYS within {MtRadii[t]}: " + String.Join(" ", marks.Select(m =>
                    $"{m}s+ {list.Count(v => v.Len >= m * 60) / mins:0.000}/{list.Count(v => v.Len >= m * 60 && v.Eng * 4 < v.Len) / mins:0.000}"))
                    + " | longest any: " + String.Join(", ", list.OrderByDescending(v => v.Len).Take(4).Select(v => $"{v.Len / 60f:0.0}s (eng {100 * v.Eng / v.Len}%) {v.Label}"))
                    + " | longest not engaged: " + String.Join(", ", list.Where(v => v.Eng * 4 < v.Len).OrderByDescending(v => v.Len).Take(4).Select(v => $"{v.Len / 60f:0.0}s {v.Label}")));
            }
            double min = Math.Max(MtAllAlive / 3600.0, 1e-9);
            Console.WriteLine($"MATCHTEST TOTAL: {MtAllAlive / 3600.0:0.0} bot-minutes, engaged {100.0 * MtAllEngaged / Math.Max(1, MtAllAlive):0.0}%, idle s per bot-minute: "
                + String.Join(", ", MtKinds.Select((name, k) => $"{name} {MtAllIdle[k] / 60.0 / min:0.00}"))
                + $", all {MtAllIdle.Take(5).Sum() / 60.0 / min:0.00}; recoveries per bot-minute: "
                + String.Join(", ", MtRecovNames.Select((name, i) => $"{name} {MtAllRecov[i] / min:0.00}")));
        }

        // ---- the bots' own route table (each node's next hop to every node), read as the AI reads it (PlayerAi.cs
        // Func213A0A4: runs of (count, next node index) from Index1), for "did this goal have a route" and the reach lists
        internal static string MtRoom = "replay";
        internal static bool MtReach; // reach=on: the REACH lines once per match
        private static IReadOnlyList<NodeData3>? MtNodes;
        private static bool MtRoutesTried;
        private static readonly int[] MtGoalBase = new int[4];
        private static ushort[] MtNext = Array.Empty<ushort>();
        private static readonly Dictionary<int, int> MtIdIndex = new();

        private static void MtBuildRoutes(CampaignHost host, PlayerEntity p)
        {
            MtRoutesTried = true;
            try
            {
                var field = typeof(PlayerEntity.PlayerAiData).GetField("_nodeList", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Static);
                if (field?.GetValue(field.IsStatic ? null : p.AiData) is not IReadOnlyList<NodeData3> list || list.Count == 0) { MtRoutesTried = false; return; }
                int n = list.Count;
                var next = new ushort[n * n];
                for (int src = 0; src < n; src++)
                {
                    NodeData3 h = list[src];
                    int i = 0, idx = 0;
                    while (i < n)
                    {
                        int run = h.Values[h.Index1 + idx];
                        ushort hop = h.Values[h.Index1 + idx + 1];
                        if (run <= 0 || hop >= n) throw new InvalidOperationException("route table");
                        for (int q = i; q < i + run && q < n; q++) next[src * n + q] = hop;
                        i += run;
                        idx += 2;
                    }
                }
                MtNext = next;
                MtIdIndex.Clear();
                for (int i = 0; i < n; i++) MtIdIndex[list[i].Id] = i;
                MtNodes = list;
                if (MtReach) MtReachReport(host);
            }
            catch (Exception ex) when (ex is InvalidOperationException or ArgumentOutOfRangeException or IndexOutOfRangeException)
            {
                Console.WriteLine($"REACH: the route table can't be read here ({ex.Message})");
            }
        }

        // hops from node index src to dst by the table (-1: none; end = where it stops)
        private static int MtRoute(int src, int dst, out int end)
        {
            int n = MtNodes!.Count, u = src, hops = 0;
            while (u != dst && hops <= n)
            {
                int h = MtNext[u * n + dst];
                if (h == u) break;
                u = h;
                hops++;
            }
            end = u;
            return u == dst ? hops : -1;
        }

        private static string MtRouteText(int nodeId, int endId)
        {
            if (MtNodes == null || !MtIdIndex.TryGetValue(nodeId, out int a) || !MtIdIndex.TryGetValue(endId, out int z)) return "route ?";
            int hops = MtRoute(a, z, out int end);
            return hops >= 0 ? $"route {nodeId}->{endId} ok {hops} hops"
                : $"route {nodeId}->{endId} NONE (stops at node {MtNodes[end].Id} {Fmt(MtNodes[end].Position)}, {(MtNodes[end].Position - MtNodes[z].Position).Length:0.0} from the goal node)";
        }

        private static int MtNearest(Vector3 pos)
        {
            int best = 0;
            float bd = Single.MaxValue;
            for (int i = 0; i < MtNodes!.Count; i++)
            {
                if (MtNodes[i].NodeType == NodeType.Hazard) continue;
                float d = (MtNodes[i].Position - pos).LengthSquared;
                if (d < bd) { bd = d; best = i; }
            }
            return best;
        }

        private static void MtReachReport(CampaignHost host)
        {
            IReadOnlyList<NodeData3> list = MtNodes!;
            int n = list.Count;
            string room = $"{MtRoom} {GameState.Mode}";
            // reach[src, dst]
            var reach = new bool[n * n];
            var state = new byte[n];
            var path = new List<int>();
            for (int dst = 0; dst < n; dst++)
            {
                Array.Clear(state);
                state[dst] = 1;
                for (int src = 0; src < n; src++)
                {
                    if (state[src] != 0) continue;
                    path.Clear();
                    int u = src;
                    byte result;
                    while (true)
                    {
                        if (state[u] != 0) { result = state[u]; break; }
                        path.Add(u);
                        state[u] = 3; // on this walk
                        int h = MtNext[u * n + dst];
                        if (h == u || state[h] == 3) { result = 2; break; }
                        u = h;
                    }
                    foreach (int x in path) state[x] = result;
                }
                for (int src = 0; src < n; src++) reach[src * n + dst] = state[src] == 1;
            }
            // parts: nodes that reach each other both ways; the main part is the largest
            var part = new int[n];
            Array.Fill(part, -1);
            var sizes = new List<int>();
            for (int i = 0; i < n; i++)
            {
                if (part[i] >= 0) continue;
                int id = sizes.Count, size = 0;
                for (int j = i; j < n; j++)
                {
                    if (part[j] < 0 && reach[i * n + j] && reach[j * n + i]) { part[j] = id; size++; }
                }
                sizes.Add(size);
            }
            int main = sizes.IndexOf(sizes.Max());
            int m0 = Array.IndexOf(part, main);
            // 0 main, 1 one-way out (reaches the main part, can't be reached from it), 2 one-way in (reached from it, can't get back), 3 apart
            var cls = new int[n];
            for (int i = 0; i < n; i++)
            {
                cls[i] = part[i] == main ? 0 : reach[i * n + m0] ? 1 : reach[m0 * n + i] ? 2 : 3;
            }
            string[] clsName = { "main", "one-way out", "one-way in", "apart" };
            var pairs = new long[4, 4];
            long none = 0;
            for (int a = 0; a < n; a++)
            {
                for (int z = 0; z < n; z++)
                {
                    if (a != z && !reach[a * n + z]) { none++; pairs[cls[a], cls[z]]++; }
                }
            }
            var kinds = new List<string>();
            for (int a = 0; a < 4; a++)
            {
                for (int z = 0; z < 4; z++)
                {
                    if (pairs[a, z] > 0) kinds.Add($"{clsName[a]} -> {clsName[z]} {pairs[a, z]}");
                }
            }
            Console.WriteLine($"REACH {room}: {n} nodes, {none} of {(long)n * (n - 1)} pairs with no route ({100.0 * none / Math.Max(1, (long)n * (n - 1)):0.0}%); "
                + $"{sizes.Count} parts, largest {String.Join(" ", sizes.OrderByDescending(v => v).Take(6))}; main {sizes[main]}, "
                + $"one-way out {cls.Count(c => c == 1)}, one-way in {cls.Count(c => c == 2)}, apart {cls.Count(c => c == 3)} | no-route pairs: {String.Join(", ", kinds)}");
            // spawns
            var spawns = new List<int>();
            foreach (EntityBase e in host.Scene.Entities)
            {
                if (e is PlayerSpawnEntity sp) spawns.Add(MtNearest(sp.Position));
            }
            Console.WriteLine($"REACH {room}: {spawns.Count} spawns: by main {spawns.Count(v => cls[v] == 0)}, one-way out {spawns.Count(v => cls[v] == 1)}, one-way in {spawns.Count(v => cls[v] == 2)}, apart {spawns.Count(v => cls[v] == 3)}");
            // goals: pickups and objectives
            var goals = new List<(string Name, Vector3 Pos, NodeData3? Node)>();
            foreach (EntityBase e in host.Scene.Entities)
            {
                switch (e)
                {
                case ItemSpawnEntity it: goals.Add(($"pickup {it.Data.ItemType}", it.Position, it.ClosestNode)); break;
                case ItemInstanceEntity ii: goals.Add(($"pickup {ii.ItemType}", ii.Position, ii.ClosestNode)); break;
                case OctolithFlagEntity of: goals.Add(("octolith", of.Position, of.BaseClosestNode ?? of.ClosestNode)); break;
                case FlagBaseEntity fb: goals.Add(("flag base", fb.Position, fb.ClosestNode)); break;
                case NodeDefenseEntity nd: goals.Add(("node", nd.Position, nd.ClosestNode)); break;
                }
            }
            var seen = new List<Vector3>();
            int bad = 0, total = 0;
            foreach ((string name, Vector3 pos, NodeData3? node) in goals.OrderBy(g => g.Name))
            {
                if (seen.Any(v => (v - pos).LengthSquared < 1.5f * 1.5f)) continue; // (a spawner and its item)
                seen.Add(pos);
                total++;
                int g = node != null && MtIdIndex.TryGetValue(node.Id, out int gi) && list[gi] == node ? gi : MtNearest(pos);
                int fromAll = 0, fromMain = 0, mainCount = 0;
                for (int a = 0; a < n; a++)
                {
                    if (reach[a * n + g] || a == g) fromAll++;
                    if (cls[a] == 0) { mainCount++; if (reach[a * n + g] || a == g) fromMain++; }
                }
                int fromSpawns = spawns.Count(v => v == g || reach[v * n + g]);
                float across = (list[g].Position - pos).Xz.Length, up = pos.Y - list[g].Position.Y;
                bool farNode = across > 3.5f || MathF.Abs(up) > 3;
                bool noRoute = fromMain < mainCount || fromSpawns < spawns.Count;
                if (noRoute || farNode || cls[g] != 0) bad++;
                Console.WriteLine($"REACHGOAL {room}; {name}; {Fmt(pos)}; node {list[g].Id} {clsName[cls[g]]} {across:0.0} across {up:+0.0;-0.0} up; "
                    + $"from main {fromMain}/{mainCount}; from spawns {fromSpawns}/{spawns.Count}; from all {fromAll}/{n}; "
                    + (fromMain == 0 ? "NO ROUTE from the main part" : noRoute ? "no route from some" : farNode ? "no node beside it" : cls[g] == 2 ? "one-way in" : "ok"));
            }
            Console.WriteLine($"REACH {room}: {total} goals, {bad} not ok");
            // [bot-goal-reach] 12-06: the links this arena's stored move table has no move for (BotMoveTable.Dead; ModeNav
            // cuts them only with the stored moves on), with both ends' spots, to set against the idle spots
            var arena = MphRecomp.Multiplayer.MatchArenas.All.FirstOrDefault(r => r.InGameName == MtRoom);
            var dead = arena == null ? null : MphRecomp.Arenas.BotMoveTable.Dead(arena.Id);
            Console.WriteLine($"DEADLINKS;{MtRoom};{(dead == null ? "no table" : dead.Count.ToString())}");
            foreach ((int from, int to) in dead ?? new HashSet<(int, int)>())
            {
                if (from < n && to < n)
                {
                    Console.WriteLine($"DEADLINK;{MtRoom};{from};{to};{Fmt(list[from].Position)};{Fmt(list[to].Position)}");
                }
            }
        }
    }
}
