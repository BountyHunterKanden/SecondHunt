using System;
using System.Collections.Generic;
using System.Linq;
using MphRead.Entities;
using MphRead.Formats;
using MphRecomp.Campaign;
using OpenTK.Mathematics;

namespace MphRead
{
    // Oubliette stalls + jump pads (owner 11-10: "bots getting stuck or going back and forth in one spot in Oubliette and
    // some bots struggle taking the pads"). Per bot seat, alive, match in progress, every arena the live probe plays:
    //   swings     5 s+ within 2.5 units of one spot while walking 12+ units (back and forth); "fight" when it had a
    //              target player most of the time (a strafe), "nav" otherwise (the owner's symptom)
    //   flips      its next node going A -> B -> A -> B within 6 s while it stays within 4 units
    //   pad stalls 2 s+ heading for a jump pad's node within 4 units of the pad, not launched
    //   pad misses a route ride (heading for the pad's node when thrown) that comes down 1.5+ under the route's landing
    //              node (the first non-aerial node after the pad's), or back on the pad with none; rides = route rides
    // A line per event; "STALL TOTAL" at the end of the run (the sweep's grep line: a fix = all zero).
    internal static partial class BotProbe
    {
        private sealed class StallTrack
        {
            public readonly Queue<(Vector3 Pos, bool Fight)> Win = new();
            public float Path; // xz path over the window
            public long SwingFrom = -1;
            public Vector3 SwingAt;
            public string SwingNodes = "";
            public bool SwingFight;
            public readonly List<(long Frame, int Id, Vector3 Pos)> Hops = new();
            public long FlipAt = -1000;
            public long PadFrom = -1;
            public JumpPadEntity? PadAt;
            public bool WasPad;
            public JumpPadEntity? Ride;
            public long RideFrom = -1;
            public NodeData3? RideGoal;
            public bool RideMeant; // heading for the pad's node when it threw her (a route ride, not a stray one)
            public bool RideFight;
            public int LastNode = -1;
            public Vector3 Top; // the ride's highest point
                public bool TopAlt;
            public bool AerialGoal; // reached a route's aerial end node on the throw
            public int RideHealth; // her health at the throw (a hit in the flight: lower at its end)
            public bool RideBump; // another hunter within a body's reach in the flight (their bump moves her)
        }

        private static bool PadLog;
        private static readonly Dictionary<object, StallTrack> StallTracks = new();
        // per arena: swings nav/fight, flips, pad stalls, pad misses, pad rides
        private static readonly int[] StallCounts = new int[6];
        private static readonly int[] StallTotals = new int[6];
        private static readonly Dictionary<string, int> StallWhere = new();

        private static void StallCount(string key)
        {
            StallWhere[key] = StallWhere.GetValueOrDefault(key) + 1;
        }

        private static void MeasureStall(CampaignHost host, object seat, PlayerEntity p, int index)
        {
            if (!StallTracks.TryGetValue(seat, out StallTrack? t))
            {
                StallTracks[seat] = t = new StallTrack();
            }
            long frame = host.Frame;
            bool live = p.LoadFlags.TestFlag(LoadFlags.Active) && p.Health > 0 && !p.NetFrozen
                && GameState.MatchState == MatchState.InProgress;
            if (!live)
            {
                EndSwing(t, p, index, frame);
                t.Win.Clear();
                t.Path = 0;
                t.Hops.Clear();
                t.PadFrom = -1;
                t.PadAt = null;
                t.Ride = null;
                t.WasPad = false;
                return;
            }
            NodeData3? node = p.AiData.AuditTarget;
            bool fight = p.AiData.AuditFighting;
            // swings
            if (t.Win.Count > 0)
            {
                float step = (p.Position - t.Win.Last().Pos).Xz.Length;
                if (step < 3) t.Path += step;
            }
            t.Win.Enqueue((p.Position, fight));
            if (t.Win.Count > 300)
            {
                (Vector3 old, _) = t.Win.Dequeue();
                float step = (t.Win.Peek().Pos - old).Xz.Length;
                if (step < 3) t.Path -= step;
            }
            if (node != null && node.Id != t.LastNode)
            {
                t.LastNode = node.Id;
                if (t.SwingFrom >= 0 && !t.SwingNodes.EndsWith(" " + node.Id) && t.SwingNodes.Length < 60)
                {
                    t.SwingNodes += " " + node.Id;
                }
                // flips
                t.Hops.Add((frame, node.Id, p.Position));
                if (t.Hops.Count > 4) t.Hops.RemoveAt(0);
                if (t.Hops.Count == 4 && t.Hops[0].Id == t.Hops[2].Id && t.Hops[1].Id == t.Hops[3].Id && t.Hops[0].Id != t.Hops[1].Id
                    && frame - t.Hops[0].Frame < 360 && t.Hops.All(h => (h.Pos - p.Position).Xz.Length < 4) && frame - t.FlipAt > 360)
                {
                    t.FlipAt = frame;
                    StallCounts[2]++;
                    StallCount($"flip {t.Hops[0].Id}<->{t.Hops[1].Id}");
                    Console.WriteLine($"  f{frame,6} seat {index} {p.Hunter} node flip {t.Hops[0].Id} <-> {t.Hops[1].Id} at {Fmt(p.Position)} fight {(fight ? 1 : 0)} [{p.AiData.HostState}]");
                }
            }
            if (t.Win.Count == 300 && frame % 30 == 0)
            {
                Vector3 mid = Vector3.Zero;
                int fights = 0;
                foreach ((Vector3 q, bool f) in t.Win)
                {
                    mid += q;
                    if (f) fights++;
                }
                mid /= t.Win.Count;
                float radius = t.Win.Max(w => (w.Pos - mid).Xz.Length);
                bool swing = radius < 2.5f && t.Path > 12;
                if (swing && t.SwingFrom < 0)
                {
                    t.SwingFrom = frame - 300;
                    t.SwingAt = mid;
                    t.SwingFight = fights > t.Win.Count / 2;
                    t.SwingNodes = node == null ? "" : " " + node.Id;
                }
                else if (!swing)
                {
                    EndSwing(t, p, index, frame);
                }
            }
            // pad stalls
            JumpPadEntity? near = null;
            if (node != null && !p.Flags1.TestFlag(PlayerFlags1.UsedJumpPad))
            {
                foreach (JumpPadEntity pad in host.Scene.GetJumpPadEntities())
                {
                    if (pad.Active && pad.ClosestNode == node && (pad.Position - p.Position).Xz.Length < 4)
                    {
                        near = pad;
                    }
                }
            }
            if (near == null || near != t.PadAt)
            {
                t.PadAt = near;
                t.PadFrom = near == null ? -1 : frame;
            }
            else if (frame - t.PadFrom == 120)
            {
                StallCounts[3]++;
                StallCount($"pad stall node {node!.Id}");
                Console.WriteLine($"  f{frame,6} seat {index} {p.Hunter} pad stall at {Fmt(p.Position)} pad {Fmt(near.Position)} node {node.Id} "
                    + $"alt {(p.IsAltForm ? 1 : 0)} fight {(fight ? 1 : 0)} gnd {(p.Flags1.TestFlag(PlayerFlags1.Grounded) ? 1 : 0)} [{p.AiData.HostState}]");
            }
            // pad rides and misses
            bool onPad = p.Flags1.TestFlag(PlayerFlags1.UsedJumpPad);
            if (onPad && !t.WasPad)
            {
                JumpPadEntity? from = null;
                foreach (JumpPadEntity pad in host.Scene.GetJumpPadEntities())
                {
                    if (from == null || (pad.Position - p.Position).LengthSquared < (from.Position - p.Position).LengthSquared)
                    {
                        from = pad;
                    }
                }
                t.Ride = from;
                t.RideFrom = frame;
                t.RideGoal = null;
                t.RideMeant = from != null && (node == from.ClosestNode || p.AiData.AuditPrev == from.ClosestNode);
                t.RideFight = fight;
                t.Top = p.Position;
                t.TopAlt = p.IsAltForm;
                t.AerialGoal = false;
                t.RideHealth = p.Health;
                t.RideBump = false;
                if (t.RideMeant)
                {
                    StallCounts[5]++;
                }
                StallCount($"ride {(t.RideMeant ? "meant" : "stray")} fight {(fight ? 1 : 0)}");
            }
            t.WasPad = onPad;
            if (t.Ride != null)
            {
                if (p.Position.Y > t.Top.Y)
                {
                    t.Top = p.Position;
                    t.TopAlt = p.IsAltForm;
                }
                for (int i = 0; i < PlayerEntity.MaxPlayers && !t.RideBump && !p.Flags1.TestFlag(PlayerFlags1.Grounded); i++)
                {
                    PlayerEntity o = PlayerEntity.Players[i];
                    t.RideBump = o != p && o.LoadFlags.TestFlag(LoadFlags.Active) && o.Health > 0
                        && (o.Position - p.Position).Xz.LengthSquared < 1.5f * 1.5f && MathF.Abs(o.Position.Y - p.Position.Y) < 2.5f;
                }
                // the floor the route lands on: past the pad's node and any aerial node (a point on the throw's own arc)
                if (t.RideGoal == null && node != null && node != t.Ride.ClosestNode && node.NodeType != NodeType.Aerial)
                {
                    t.RideGoal = node;
                }
                // a route that ends at an aerial node (a fight's goal on the throw's arc): the throw's top by it is the goal
                NodeData3? end = p.AiData.AuditGoal;
                if (end != null && end.NodeType == NodeType.Aerial && (end.Position - p.Position).Xz.LengthSquared < 2.5f * 2.5f
                    && MathF.Abs(end.Position.Y - p.Position.Y) < 3)
                {
                    t.AerialGoal = true;
                }
                if (p.Flags1.TestFlag(PlayerFlags1.Grounded) && frame - t.RideFrom > 20)
                {
                    NodeData3? goal = t.RideGoal;
                    bool back = (p.Position - t.Ride.Position).Xz.Length < 3 && MathF.Abs(p.Position.Y - t.Ride.Position.Y) < 1.5f;
                    // short: down on a floor 1.5+ under the route's landing node (or back on the pad, no landing node yet)
                    bool miss = t.RideMeant && !t.AerialGoal && (goal == null ? back : goal.Position.Y - p.Position.Y > 1.5f);
                    if (miss)
                    {
                        StallCounts[4]++;
                        StallCount($"pad miss {t.Ride.ClosestNode?.Id}->{goal?.Id}");
                        Console.WriteLine($"  f{frame,6} seat {index} {p.Hunter} pad miss: pad {Fmt(t.Ride.Position)} node {t.Ride.ClosestNode?.Id} -> "
                            + $"{goal?.Id} {(goal == null ? "-" : Fmt(goal.Position))} landed {Fmt(p.Position)} after {(frame - t.RideFrom) / 60f:0.0} s{(back ? " (back on the pad)" : "")} fight {(t.RideFight ? 1 : 0)}/{(fight ? 1 : 0)} alt {(p.IsAltForm ? 1 : 0)} top {Fmt(t.Top)}{(goal == null ? "" : $" top-goal dy {t.Top.Y - goal.Position.Y:0.0} across {(goal.Position - t.Top).Xz.Length:0.0}")} topalt {(t.TopAlt ? 1 : 0)}"
                            + $"{(p.Health < t.RideHealth ? " hit" : "")}{(t.RideBump ? " bumped" : "")}");
                    }
                    else if (PadLog && t.RideMeant)
                    {
                        Console.WriteLine($"  f{frame,6} seat {index} {p.Hunter} pad ride: node {t.Ride.ClosestNode?.Id} -> {goal?.Id} landed {Fmt(p.Position)} top {Fmt(t.Top)} topalt {(t.TopAlt ? 1 : 0)} aerialgoal {(t.AerialGoal ? 1 : 0)}");
                    }
                    t.Ride = null;
                }
                else if (frame - t.RideFrom > 600)
                {
                    t.Ride = null;
                }
            }
        }

        private static void EndSwing(StallTrack t, PlayerEntity p, int index, long frame)
        {
            if (t.SwingFrom < 0)
            {
                return;
            }
            StallCounts[t.SwingFight ? 1 : 0]++;
            StallCount($"swing {(t.SwingFight ? "fight" : "nav")} {Fmt(t.SwingAt)}");
            Console.WriteLine($"  f{frame,6} seat {index} {p.Hunter} swing ({(t.SwingFight ? "fight" : "nav")}) {(frame - t.SwingFrom) / 60f:0.0} s at {Fmt(t.SwingAt)} nodes{t.SwingNodes}");
            t.SwingFrom = -1;
        }

        private static void StallReport(string arena)
        {
            Console.WriteLine($"STALL {arena}: swings nav {StallCounts[0]} fight {StallCounts[1]}, flips {StallCounts[2]}, pad stalls {StallCounts[3]}, pad misses {StallCounts[4]} of {StallCounts[5]} rides"
                + (StallWhere.Count == 0 ? "" : " | " + String.Join(", ", StallWhere.OrderByDescending(k => k.Value).Take(8).Select(k => $"{k.Key} x{k.Value}"))));
            for (int i = 0; i < StallCounts.Length; i++) StallTotals[i] += StallCounts[i];
            Array.Clear(StallCounts);
            StallWhere.Clear();
            StallTracks.Clear();
        }

        private static void StallTotal()
        {
            Console.WriteLine($"STALL TOTAL: swings nav {StallTotals[0]} fight {StallTotals[1]}, flips {StallTotals[2]}, pad stalls {StallTotals[3]}, pad misses {StallTotals[4]} of {StallTotals[5]} rides; pad-throw guard: jumps dropped {PlayerEntity.HostPadThrowCounts[0]}, steer steps held {PlayerEntity.HostPadThrowCounts[1]}; pad ride: plans {PlayerEntity.HostPadRideCounts[0]}, landing {PlayerEntity.HostPadRideCounts[1]}, none {PlayerEntity.HostPadRideCounts[2]}, jumps {PlayerEntity.HostPadRideCounts[3]}; plan time {PlayerEntity.HostPadRideTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency:0.0} ms all, {PlayerEntity.HostPadRideTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency / Math.Max(1, PlayerEntity.HostPadRideCounts[0]):0.000} ms a plan, {PlayerEntity.HostPadRideTicksMax * 1000.0 / System.Diagnostics.Stopwatch.Frequency:0.00} ms longest (flights {PlayerEntity.HostPadRidePhaseTicks[0] * 1000.0 / System.Diagnostics.Stopwatch.Frequency:0.0} ms, room checks {PlayerEntity.HostPadRidePhaseTicks[1] * 1000.0 / System.Diagnostics.Stopwatch.Frequency:0.0} ms)");
        }
    }
}
