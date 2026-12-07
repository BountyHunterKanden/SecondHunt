using System.Collections.Generic;
using System.Runtime.CompilerServices;
using MphRead.Formats;

namespace MphRead.Entities
{
    // recomp (HostBotGoalReach, MatchSettings.BotGoalReach; replays before format 111 play without it): on an imported
    // arena a bot never picks a goal its own route table can't take it to (owner 12-06: "make sure a bot never even tries
    // to do something it cant"; docs/BOT_MATCH_BEHAVIOUR_PLAN.md Phase 3, option A widened).
    // MPH's brain assumes three things every vanilla map keeps: every route point reaches every other, every pickup has
    // a route point beside it, every link can be crossed. Our generated graphs (Core Arenas/ArenaNav, ModeNav) break the
    // first two: Monitor Station's upper deck has no route from the main part, Main Gyro Chamber has 23 points nothing
    // leads to, Spider Complex's Health at (-17.5 17.6 0) has its route point 11 under it. A bot sent there walked as
    // near as the table took it and stood (owner's Odin match 12-06: Noxus parked 69 s under a Missile 18 up).
    // The check runs when the goal is picked, from the node the bot's route starts at (_node40):
    //   - a pickup is passed over (Func21377FC, the "not this item" every item pick asks) when the table has no route
    //     from her node to the pickup's node, or the pickup is more than 3 above or below its node (GoalFloorRise: all
    //     but 2 of the 428 vanilla pickups are within it)
    //   - any other goal (a player to chase, a mode objective, a spot to roam to: everything the brain stores in _node3C)
    //     with no route is swapped for a spot she can reach and get back from, picked at random and kept until she is
    //     there or the goal has a route again: she roams, as she does with nothing to chase
    // Nothing here recovers from being stuck: no timer, no give-up. Imported arenas only (HostBotUnstick: MPH's own
    // arenas never run it; every pair of their nodes has a route, and their bots play exactly as before).
    public partial class PlayerEntity
    {
        public static bool HostBotGoalReach { get; set; }
        // since the start (Tools -botprobe prints them): item looks passed over for no route / for the other floor,
        // node goals swapped for a roam spot, roam spots picked
        public static int HostGoalNoRouteItemCount;
        public static int HostGoalFloorItemCount;
        public static int HostGoalSwapCount;
        public static int HostGoalRoamCount;

        public partial class PlayerAiData
        {
            private const float GoalFloorRise = 3;

            // "node a's route gets to node b", for every pair of one node list
            private sealed class GoalReachTable
            {
                public int Count;
                public bool All; // every pair has a route (or the table can't be read): nothing to check
                public ulong[] Bits = System.Array.Empty<ulong>();

                public bool Reach(int from, int to)
                {
                    long bit = (long)from * Count + to;
                    return (Bits[bit >> 6] & 1UL << (int)(bit & 63)) != 0;
                }
            }

            private static readonly ConditionalWeakTable<IReadOnlyList<NodeData3>, GoalReachTable> _goalReachTables = new();

            private NodeData3? _goalNode3C = null; // _node3C's value
            private NodeData3? _goalRoam = null; // the spot she roams to in place of a goal with no route
            private readonly Dictionary<ItemInstanceEntity, NodeData3> _goalItemNode = new();
            private int _goalItemNodeAt = -1;

            private bool GoalReachOn => HostBotGoalReach && HostBotUnstick && _auditGoal == null;

            // the table read as the AI reads it (Func213A1A8: runs of (count, next node index) from Index1, by the goal's id)
            private static GoalReachTable BuildGoalReach(IReadOnlyList<NodeData3> list)
            {
                int n = list.Count;
                var table = new GoalReachTable { Count = n, All = true };
                if (n < 2)
                {
                    return table;
                }
                var next = new ushort[n * n];
                for (int src = 0; src < n; src++)
                {
                    NodeData3 node = list[src];
                    if (node.Id != src)
                    {
                        return table; // (not a list whose ids are its indices: left alone)
                    }
                    int at = node.Index1;
                    int dst = 0;
                    while (dst < n && at + 1 < node.Values.Count)
                    {
                        int run = node.Values[at];
                        int hop = node.Values[at + 1];
                        if (run <= 0 || hop >= n)
                        {
                            return table;
                        }
                        for (int k = 0; k < run && dst < n; k++)
                        {
                            next[src * n + dst++] = (ushort)hop;
                        }
                        at += 2;
                    }
                    if (dst < n)
                    {
                        return table;
                    }
                }
                var bits = new ulong[((long)n * n + 63) / 64];
                var state = new byte[n]; // 1 gets there, 2 doesn't, 3 on this walk
                var path = new List<int>();
                bool all = true;
                for (int dst = 0; dst < n; dst++)
                {
                    System.Array.Clear(state);
                    state[dst] = 1;
                    for (int src = 0; src < n; src++)
                    {
                        if (state[src] != 0)
                        {
                            continue;
                        }
                        path.Clear();
                        int u = src;
                        byte result;
                        while (true)
                        {
                            if (state[u] != 0)
                            {
                                result = state[u];
                                break;
                            }
                            path.Add(u);
                            state[u] = 3;
                            int hop = next[u * n + dst];
                            if (hop == u || state[hop] == 3)
                            {
                                result = 2; // she is handed her own node, or sent round a loop
                                break;
                            }
                            u = hop;
                        }
                        foreach (int x in path)
                        {
                            state[x] = result;
                        }
                    }
                    for (int src = 0; src < n; src++)
                    {
                        if (state[src] == 1)
                        {
                            long bit = (long)src * n + dst;
                            bits[bit >> 6] |= 1UL << (int)(bit & 63);
                        }
                        else
                        {
                            all = false;
                        }
                    }
                }
                table.Bits = bits;
                table.All = all;
                return table;
            }

            // her list's table, when there is something to check: some pair has no route, and both nodes are this list's
            private GoalReachTable? GoalTable()
            {
                if (_nodeList == null || _nodeList.Count == 0)
                {
                    return null;
                }
                return _goalReachTables.GetValue(_nodeList, BuildGoalReach);
            }

            private bool GoalInList(NodeData3 node)
            {
                return node.Id < _nodeList.Count && _nodeList[node.Id] == node;
            }

            // every goal the brain stores in _node3C
            private NodeData3? GoalNodePick(NodeData3? goal)
            {
                NodeData3? from = _node40;
                if (goal == null || from == null || goal == from)
                {
                    return goal;
                }
                GoalReachTable? table = GoalTable();
                if (table == null || table.All || !GoalInList(from) || !GoalInList(goal))
                {
                    return goal;
                }
                if (table.Reach(from.Id, goal.Id))
                {
                    _goalRoam = null;
                    return goal;
                }
                HostGoalSwapCount++;
                if (_goalRoam != null && _goalRoam != from && GoalInList(_goalRoam) && table.Reach(from.Id, _goalRoam.Id))
                {
                    return _goalRoam;
                }
                // a spot she can reach and get back from; none: one she can reach; none: the goal as it was
                int n = table.Count;
                int both = 0;
                int oneWay = 0;
                for (int i = 0; i < n; i++)
                {
                    if (i == from.Id || _nodeList[i].NodeType == NodeType.Hazard || !table.Reach(from.Id, i))
                    {
                        continue;
                    }
                    oneWay++;
                    if (table.Reach(i, from.Id))
                    {
                        both++;
                    }
                }
                if (oneWay == 0)
                {
                    return goal;
                }
                bool back = both > 0;
                int pick = (int)Rng.GetRandomInt2(back ? both : oneWay);
                for (int i = 0; i < n; i++)
                {
                    if (i == from.Id || _nodeList[i].NodeType == NodeType.Hazard || !table.Reach(from.Id, i)
                        || back && !table.Reach(i, from.Id))
                    {
                        continue;
                    }
                    if (pick-- == 0)
                    {
                        _goalRoam = _nodeList[i];
                        HostGoalRoamCount++;
                        return _goalRoam;
                    }
                }
                return goal;
            }

            // Func21377FC: not a pickup her route can't take her to
            private bool GoalItemOff(ItemInstanceEntity item)
            {
                if (_nodeList == null || _nodeList.Count == 0)
                {
                    return false;
                }
                if (_goalItemNodeAt < 0 || _botTicks - _goalItemNodeAt >= 30 || _botTicks < _goalItemNodeAt)
                {
                    // (items come and go; her node list can change with the room's state)
                    _goalItemNode.Clear();
                    _goalItemNodeAt = _botTicks;
                }
                if (!_goalItemNode.TryGetValue(item, out NodeData3? node))
                {
                    node = item.ClosestNode ?? FindClosestNonHazardNodeToPosition(item.Position);
                    _goalItemNode[item] = node;
                }
                if (System.MathF.Abs(item.Position.Y - node.Position.Y) > GoalFloorRise)
                {
                    HostGoalFloorItemCount++;
                    return true;
                }
                NodeData3? from = _node40;
                if (from == null || from == node)
                {
                    return false;
                }
                GoalReachTable? table = GoalTable();
                if (table == null || table.All || !GoalInList(from) || !GoalInList(node) || table.Reach(from.Id, node.Id))
                {
                    return false;
                }
                HostGoalNoRouteItemCount++;
                return true;
            }
        }
    }
}
