using System.Collections.Generic;
using System.Runtime.CompilerServices;
using MphRead.Formats;

namespace MphRead.Entities
{
    // recomp (HostBotItemShut, MatchSettings.BotItemShut; replays before format 1665 play without it): a pickup the room as
    // it stands now has no route to, but has one in another of its states, is passed over (Mining Plaza's Deathalt behind the
    // shut Luminoth gate, owner 2026-12-26 "Yes, for 0.6.3"). HostBotItemWalled looks for the gate between the pickup and its
    // closest node; since the 12-07 path cook every pickup has a node of its own, behind the gate with it, so that look never
    // crossed the gate and bots stood at it. The routes know: the import writes a node set per room state (Core
    // ArenaNav.BuildSets), and in the shut set no way leads onto the nodes behind the gate. Once it is open the set
    // switches (Room.NodeData.SetSelector) and the pickup is a goal again at the next look (30 ticks).
    // A spot to roam to behind the gate is the same walk to it (a lone Spire stood there with no pickup in mind): it is
    // swapped for another at random as it is stored (_node3C's setter).
    // Not the goal reach rule (HostBotGoalReach): what no state has a route to is left as it was.
    public partial class PlayerEntity
    {
        public static bool HostBotItemShut { get; set; }
        // looks that passed a pickup over, since the start (Tools -botprobe prints it)
        public static int HostItemShutCount;
        public static int HostGoalShutCount; // roam spots picked in place of one that is shut off
        public int HostDeathaltTimer => _deathaltTimer; // Tools -botprobe

        public partial class PlayerAiData
        {
            // per node list: is each node shut off (0 not looked at yet, 1 no: most of the
            // room has a route to it, 2 yes, 3 no state has one). The lists never change once loaded, so
            // a node is worked out once per room state, for every bot
            private static readonly ConditionalWeakTable<IReadOnlyList<NodeData3>, byte[]> _nodeShut = new();
            private NodeData3? _shutRoam = null; // the spot she roams to in place of a shut-off one

            private bool ItemShut(ItemInstanceEntity item)
            {
                if (!NodeShut(item.ClosestNode ?? FindClosestNonHazardNodeToPosition(item.Position)))
                {
                    return false;
                }
                HostItemShutCount++;
                return true;
            }

            // most of the room has no route to the node as the room is now, and has one in another of its states. (Not asked
            // from the bot's own node: right at the gate the closest one is behind it, and from there the way looks open)
            private bool NodeShut(NodeData3 node) => NodeLook(node) == 2;

            private int NodeLook(NodeData3 node)
            {
                IReadOnlyList<NodeData3> list = _nodeList;
                if (node.Id >= list.Count || list[node.Id].Position != node.Position)
                {
                    return 3; // (not one of this room's: left alone. A pickup keeps the node of the set it came up in, same id)
                }
                byte[] known = _nodeShut.GetValue(list, l => new byte[l.Count]);
                if (known[node.Id] == 0)
                {
                    byte look = 1;
                    if (!MostRoutesGet(list, node.Id))
                    {
                        look = 3;
                        foreach (IReadOnlyList<IReadOnlyList<NodeData3>> set in _nodeData.Data)
                        {
                            if (set.Count == 1 && set[0] != list && set[0].Count == list.Count && MostRoutesGet(set[0], node.Id))
                            {
                                look = 2;
                                break;
                            }
                        }
                    }
                    known[node.Id] = look;
                }
                return known[node.Id];
            }

            // whether at least half the list's nodes have a route to the node, by 16 of them spread over the list (all 209 of
            // Mining Plaza's gave the same answers and took milliseconds)
            private static bool MostRoutesGet(IReadOnlyList<NodeData3> list, int to)
            {
                int n = list.Count;
                var state = new byte[n]; // 1 gets there, 2 doesn't, 3 on this walk
                state[to] = 1;
                var path = new List<int>();
                int from = System.Math.Min(n, 16);
                int count = 0;
                for (int i = 0; i < from; i++)
                {
                    int src = i * n / from;
                    path.Clear();
                    int at = src;
                    while (state[at] == 0)
                    {
                        state[at] = 3;
                        path.Add(at);
                        int hop = ItemNextHop(list[at], to);
                        if (hop < 0 || hop >= n)
                        {
                            break;
                        }
                        at = hop; // (her own node, or a loop: state 3)
                    }
                    byte result = (byte)(state[at] == 1 ? 1 : 2);
                    foreach (int x in path)
                    {
                        state[x] = result;
                    }
                    if (state[src] == 1)
                    {
                        if (++count * 2 >= from) return true;
                    }
                }
                return false;
            }

            // every goal the brain stores in _node3C: a shut-off one becomes another spot, kept until she is there or it opens
            private NodeData3? GoalNodeShut(NodeData3? goal)
            {
                if (goal == null || _nodeList == null || !HostBotUnstick || !NodeShut(goal))
                {
                    return goal;
                }
                // (whom she is after stands this side of the gate, the closest node to them behind it: she goes to them)
                if (_targetPlayer != null && _targetPlayer.Health > 0 && (_targetPlayer.Position - goal.Position).LengthSquared < 8 * 8)
                {
                    return goal;
                }
                if (_shutRoam != null && _shutRoam != _node40 && _shutRoam.Id < _nodeList.Count && _nodeList[_shutRoam.Id] == _shutRoam)
                {
                    return _shutRoam;
                }
                for (int i = 0; i < 16; i++)
                {
                    NodeData3 node = _nodeList[(int)Rng.GetRandomInt2(_nodeList.Count)];
                    if (node != _node40 && node.NodeType != NodeType.Hazard && NodeLook(node) == 1)
                    {
                        HostGoalShutCount++;
                        return _shutRoam = node;
                    }
                }
                return goal;
            }

            // the table as the AI reads it (Func213A1A8): runs of (count, next node index) from Index1, by the goal's id
            private static int ItemNextHop(NodeData3 node, int to)
            {
                int dst = 0;
                for (int at = node.Index1; at + 1 < node.Values.Count; at += 2)
                {
                    int run = node.Values[at];
                    if (run <= 0)
                    {
                        break;
                    }
                    dst += run;
                    if (to < dst)
                    {
                        return node.Values[at + 1];
                    }
                }
                return -1;
            }
        }
    }
}
