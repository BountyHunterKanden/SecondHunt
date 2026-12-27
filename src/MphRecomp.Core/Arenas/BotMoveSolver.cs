using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using MphRead;
using MphRead.Entities;
using MphRead.Formats;
using MphRecomp.Campaign;
using MphRecomp.Multiplayer;
using OpenTK.Mathematics;
using BotMove = MphRead.Entities.PlayerEntity.BotMove;

namespace MphRecomp.Arenas
{
    // Bot move solver (docs/BOT_MOVE_SOLVER.md; P1 in Tools BotProbeLinkSolve.cs, moved here 12-03 for step 4 so
    // the player's own device can run it on their import: no map data ships). For every link of an arena's route graph,
    // the cheapest move off the runtime's menu (PlayerEntity.BotMoveMenu: walk, coast in, jumps, run-ups, roll, lift
    // waits) that gets a player from the link's start to its end, tried from a few start spots. Nothing in the game
    // changes while it runs: it plays a headless match of its own, drives the human seat through the same CampaignInput a
    // pad gives it (same physics as a bot's), and "got there" is the AI's own in-range check (IsNodeInRange) redone here.
    // The bot seat is kept only for its route graph and taken out of play. MphRead runs one scene at a time, so on the
    // device this runs in its own process (the :replayprep service; the desktop app run again), never beside the menus.
    public static class BotMoveSolver
    {
        public const int TrySeconds = 8; // a try's time to get there (plus its wait and run-up)
        public static int StallFrames = 90; // a try ends once on the ground and no closer for this long (0 = never: the P1 solver)

        public sealed class Options
        {
            public int CapSeconds; // stop a link's menu after this much play time (0 = no cap; a link nothing crosses costs the most)
            public Func<int, bool>? Only; // link numbers to solve (null = all)
            public Func<int, bool>? Debug; // links that print every frame of every try
            public Action<string>? Log;
            public Func<bool>? Cancel;
            // links solved before (a resumed solve): reported as they were, not tried again
            public IReadOnlyDictionary<(int, int), (string Best, string Next)>? Done;
            public bool PrintNodes; // N/L lines (node and link numbers) first
        }

        // one link: Best null = nothing on the menu got there from any start spot (the owner's list)
        public sealed record LinkResult(int Number, NodeData3 From, NodeData3 To, BotMove? Best, BotMove? Next, int Pass,
            int Valid, float Seconds, float Closest, string Via, string Flags, string WalkEnd, bool Resumed);

        private static readonly System.Reflection.FieldInfo PadTimeField = typeof(PlayerEntity).GetField("_timeSinceJumpPad",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
        // the field read as a compiled getter (12-04: FieldInfo.GetValue every frame was 16% of the solve; the same
        // DynamicMethod route ReplaySnapshot uses, so it runs on the Odin too)
        private static readonly Func<PlayerEntity, ushort> PadTimeOf = PadTimeGetter();
        private static Func<PlayerEntity, ushort> PadTimeGetter()
        {
            var dm = new System.Reflection.Emit.DynamicMethod("SolverPadTime", typeof(ushort), new[] { typeof(PlayerEntity) },
                typeof(BotMoveSolver).Module, skipVisibility: true);
            System.Reflection.Emit.ILGenerator il = dm.GetILGenerator();
            il.Emit(System.Reflection.Emit.OpCodes.Ldarg_0);
            il.Emit(System.Reflection.Emit.OpCodes.Ldfld, PadTimeField);
            il.Emit(System.Reflection.Emit.OpCodes.Ret);
            return dm.CreateDelegate<Func<PlayerEntity, ushort>>();
        }

        // the match the solve plays: one human Samus (the driven seat) and one bot (its route graph), vanilla-parity bots,
        // no clock
        public static MatchSettings Settings(string arenaName)
        {
            MatchSettings settings = MatchSettings.Quick(GameMode.Battle, arenaName, Hunter.Samus, 1);
            settings.BotVanillaParity = true;
            settings.TimeLimitSeconds = 99999;
            settings.PointGoal = 999;
            return settings;
        }

        private static BotMove? Move(string? name)
        {
            if (name == null) return null;
            int slash = name.IndexOf('/');
            int i = slash < 0 ? PlayerEntity.BotMoveNone : PlayerEntity.BotMoveIndex(name[..slash], name[(slash + 1)..]);
            return i < PlayerEntity.BotMoveMenu.Length ? PlayerEntity.BotMoveMenu[i] : null;
        }

        private static string Fmt(Vector3 v) => FormattableString.Invariant($"({v.X:0.0} {v.Y:0.0} {v.Z:0.0})");

        // solves the arena the settings start; onLink gets each link as it is done. Returns false when cancelled
        public static bool Solve(MatchSettings settings, Options o, Action<LinkResult> onLink)
        {
            Action<string> log = o.Log ?? (_ => { });
            CampaignHost host = CampaignHost.StartMatch(settings);
            host.Scene.HostDrawFreeSim = true;
            PlayerEntity bot = PlayerEntity.Players[1];
            PlayerEntity me = PlayerEntity.Players[0];
            var input = new CampaignInput { SelectWeapon = BeamType.None };
            PlayerEntity.PlayerAiData.SkipInactive = true; // the deactivated bot only lends the graph: no AI for it
            try
            {
                for (int i = 0; i < 120; i++)
                {
                    host.Step(input);
                }
                IReadOnlyList<NodeData3> nodes = bot.AiData.AuditNodes;
                if (o.PrintNodes)
                {
                    foreach (NodeData3 n in nodes)
                    {
                        log(FormattableString.Invariant($"N\t{n.Id}\t{n.Position.X:F2}\t{n.Position.Y:F2}\t{n.Position.Z:F2}\t{n.NodeType}"));
                    }
                    int k = 0; // (the link numbers Only and Debug take)
                    foreach (NodeData3 n in nodes)
                    {
                        foreach (NodeData3 t in bot.AiData.AuditLinks(n))
                        {
                            log($"L\t{++k}\t{n.Id}\t{t.Id}");
                        }
                    }
                }
                var padNodes = new HashSet<NodeData3>();
                // (the nodes the scene itself gave a pad: the only ones the AI's in-range check knows, IsJumpPadNode)
                var aiPadNodes = new HashSet<NodeData3>();
                foreach (JumpPadEntity pad in host.Scene.GetJumpPadEntities())
                {
                    if (pad.ClosestNode != null)
                    {
                        padNodes.Add(pad.ClosestNode);
                        aiPadNodes.Add(pad.ClosestNode);
                        continue;
                    }
                    // a pad the scene gave no node: a placed pad, or any pad where the node file has more than one set
                    // (SceneSetup: only a "Simple" file gets them; Main Gyro Chamber, Mining Plaza). The node on the pad, by
                    // the rule a bot's pad ride uses (PlayerAiPadRide): else the pad's flights were graded "moved at start"
                    // and went into the table as "none" (12-06 [bot-bridge-search], Gyro 76>77 78>79 82>83 84>85). For a
                    // link's start. The in-range check below takes the pad's own node by the scene's rule (12-27: a fresh Echoes
                    // import has two node sets, and every link into a pad was graded "none")
                    if (ReadNodeData.FindClosestNode(nodes, pad.Position, useMaxDist: true) is { } aiNode)
                    {
                        aiPadNodes.Add(aiNode);
                    }
                    NodeData3? onPad = null;
                    float best = 2.5f * 2.5f;
                    foreach (NodeData3 n in nodes)
                    {
                        float d = (n.Position - pad.Position).Xz.LengthSquared;
                        if (d < best && MathF.Abs(n.Position.Y - pad.Position.Y) < 2)
                        {
                            best = d;
                            onPad = n;
                        }
                    }
                    if (onPad != null)
                    {
                        padNodes.Add(onPad);
                    }
                }
                // nodes that ride something moving (a platform's collision under them, or a floor that comes and goes): sampled
                // over 10 s of the match, for the report (a fixed move can't time a moving floor)
                var platNodes = new HashSet<NodeData3>();
                var floorSeen = new Dictionary<NodeData3, bool>();
                for (int sample = 0; sample < 20; sample++)
                {
                    for (int i = 0; i < 30; i++)
                    {
                        bot.LoadFlags &= ~LoadFlags.Active;
                        host.Step(input);
                    }
                    foreach (NodeData3 n in nodes)
                    {
                        var hit = new CollisionResult();
                        bool floor = CollisionDetection.CheckBetweenPoints(n.Position.AddY(0.5f), n.Position.AddY(-1.5f), TestFlags.None, host.Scene, ref hit);
                        if (floor && hit.EntityCollision != null || floorSeen.TryGetValue(n, out bool was) && was != floor)
                        {
                            platNodes.Add(n);
                        }
                        floorSeen[n] = floor;
                    }
                }
                // where the solve's frames and time go (Stats, 12-04): locals, so the per-link restore leaves them
                long stStep = 0, stRay = 0, stRays = 0, stSetup = FramesPlayed;
                string endKind = "?";
                var linkTries = new List<(string Move, string End, long Frames)>();
                var tryStats = new SortedDictionary<(string Class, string Move, string End), (long Tries, long Frames)>();
                var linkStats = new SortedDictionary<string, (long Links, long Frames, long Ticks)>();
                float closest = Single.MaxValue; // a link's closest approach over all its tries (distance past the node's range)
                float altLift = Fixed.ToFloat(me.Values.AltColRadius) - Fixed.ToFloat(me.Values.AltColYPos);
                int PadTime() => PadTimeOf(me);
                bool Grounded() => me.Flags1.TestFlag(PlayerFlags1.Grounded);
                // the AI's IsNodeInRange, with its own node (_node40) = the link's end
                bool InRange(NodeData3 node)
                {
                    // the match AI's pad throw rule first (PlayerAiPadThrow.PadThrowReached; HostBotPadThrow is on in matches,
                    // MatchStart.cs): thrown by a pad, within 3 m across of a pad's node = that node reached, and at the throw's
                    // top near an aerial node = that node reached. Without it every link INTO a pad node graded "none" (the
                    // throw starts before she is in range, and off the ground a pad node never counts), so floor reached
                    // only by a cannon dropped out of the cut graph (Spider Complex, Shooting Gallery, 12-07 [cook-fixes])
                    if (me.Flags1.TestFlag(PlayerFlags1.UsedJumpPad) && me.Health > 0)
                    {
                        Vector3 off = node.Position - me.Position;
                        if (off.Xz.LengthSquared < 3 * 3 && aiPadNodes.Contains(node)
                            || node.NodeType == NodeType.Aerial && me.Speed.Y < 0.1f && off.Xz.LengthSquared < 2.5f * 2.5f && MathF.Abs(off.Y) < 3)
                        {
                            return true;
                        }
                    }
                    // (vanilla: off the ground only an aerial node counts; the recomp's just-launched exception is left out)
                    if (!Grounded() && node.NodeType != NodeType.Aerial)
                    {
                        return false;
                    }
                    closest = MathF.Min(closest, ((node.Position - me.Position).AddY(me.IsAltForm ? altLift : 0.5f)).Length - node.MaxDistance);
                    if (PadTime() > 5 * 2 && aiPadNodes.Contains(node))
                    {
                        return false;
                    }
                    Vector3 between = (node.Position - me.Position).AddY(me.IsAltForm ? altLift : 0.5f);
                    return between.LengthSquared < node.MaxDistance * node.MaxDistance;
                }
                void Step(CampaignInput ci)
                {
                    bot.LoadFlags &= ~LoadFlags.Active;
                    long t = Stats ? Stopwatch.GetTimestamp() : 0;
                    host.Step(ci);
                    if (Stats) stStep += Stopwatch.GetTimestamp() - t;
                    FramesPlayed++;
                }
                void WaitAlive()
                {
                    if (me.Health > 0)
                    {
                        return; // (the put below settles her)
                    }
                    for (int w = 0; w < 900 && me.Health == 0; w++)
                    {
                        Step(new CampaignInput { SelectWeapon = BeamType.None, Buttons = w % 4 < 2 ? CampaignButtons.Jump : CampaignButtons.None });
                    }
                    for (int w = 0; w < 30; w++)
                    {
                        Step(input);
                    }
                }
                void SetForm(bool alt)
                {
                    if (!alt && me.IsAltForm)
                    {
                        me.ExitAltForm();
                        for (int m = 0; m < 60 && me.IsAltForm; m++)
                        {
                            Step(input);
                        }
                    }
                    else if (alt && !me.IsAltForm)
                    {
                        me.AuditMorph();
                        for (int m = 0; m < 180 && (me.AuditMorphing || !me.IsAltForm); m++)
                        {
                            Step(input);
                        }
                    }
                }
                bool FloorAt(Vector3 p, float down)
                {
                    var hit = new CollisionResult();
                    if (Stats)
                    {
                        long t = Stopwatch.GetTimestamp();
                        bool r = CollisionDetection.CheckBetweenPoints(p.AddY(0.5f), p.AddY(-down), TestFlags.None, host.Scene, ref hit);
                        stRay += Stopwatch.GetTimestamp() - t;
                        stRays++;
                        return r;
                    }
                    return CollisionDetection.CheckBetweenPoints(p.AddY(0.5f), p.AddY(-down), TestFlags.None, host.Scene, ref hit);
                }
                bool Clear(Vector3 a, Vector3 b)
                {
                    var hit = new CollisionResult();
                    return !CollisionDetection.CheckBetweenPoints(a.AddY(0.6f), b.AddY(0.6f), TestFlags.None, host.Scene, ref hit);
                }
                // AimDelta.X turning the player's flat facing onto dir (PlayerInput.UpdateAimX: aimX = -delta / 4 degrees,
                // positive turns (x, z) clockwise). Turning is instant here (up to 45 degrees a frame): a P2 assumption.
                float TurnTo(Vector3 dir)
                {
                    Vector3 c = me.FacingVector.WithY(0);
                    if (c.LengthSquared < 0.0001f || dir.LengthSquared < 0.0001f)
                    {
                        return 0;
                    }
                    c = c.Normalized();
                    float phi = MathF.Atan2(c.X * dir.Z - c.Z * dir.X, c.X * dir.X + c.Z * dir.Z);
                    float amount = Math.Clamp(MathHelper.RadiansToDegrees(-phi), -45, 45);
                    return -4 * amount;
                }
                int debugLink = -1;
                string lastEnd = "-";
                MphRecomp.Replay.SimSnapshot? fresh = null; // the match right after the setup (FreshLinks)
                int[]? tryPart = null; // its objects that play changes (TryReset 1)
                // (a restore puts back this class's statics too: the counters carry on)
                void Reset(int[]? part)
                {
                    long played = FramesPlayed;
                    double restoreMs = RestoreMs;
                    long t0 = Stopwatch.GetTimestamp();
                    if (part == null) fresh!.Restore();
                    else fresh!.Restore(part);
                    FramesPlayed = played;
                    RestoreMs = restoreMs + Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
                }
                // one try: put at path[0] (+ an offset), then through each node in turn; graded at the last. A plain link is
                // [from, to]; a chain (a link that starts in mid-air, met only on the way through) is a way in from a ground
                // node, then the link. Result: frames to get there, -1 = didn't (time up / died), -2 = not a valid start spot
                int Try(NodeData3[] path, BotMove mv, Vector2 offset)
                {
                    // every try from the same match state, so a try's result depends only on its link, move and start spot
                    // (not on the tries before it)
                    if (fresh != null && TryReset != 0)
                    {
                        Reset(TryReset == 2 ? null : tryPart);
                    }
                    if (!Stats) return TryCore(path, mv, offset);
                    long f0 = FramesPlayed;
                    endKind = "?";
                    int r = TryCore(path, mv, offset);
                    linkTries.Add((mv.ToString(), r > 0 ? "pass" : r == -2 ? "badstart" : endKind, FramesPlayed - f0));
                    return r;
                }
                int TryCore(NodeData3[] path, BotMove mv, Vector2 offset)
                {
                    NodeData3 from = path[0], to = path[1];
                    if (mv.Echoes && !PlayerEntity.HostEchoesMoves)
                    {
                        return -2; // no double jump or Gravity Boost outside an Echoes arena
                    }
                    WaitAlive();
                    bool alt = mv.Alt || from.NodeType == NodeType.AltForm;
                    if (alt != mv.Alt)
                    {
                        return -2; // a biped move from a morph-ball node
                    }
                    SetForm(alt);
                    Vector3 flat = (to.Position - from.Position).WithY(0);
                    Vector3 d = flat.LengthSquared > 0.01f ? flat.Normalized() : -Vector3.UnitX;
                    Vector3 side = new Vector3(-d.Z, 0, d.X);
                    Vector3 start = from.Position + d * (offset.Y - mv.RunUp) + side * offset.X;
                    if (start != from.Position && (!Clear(from.Position, start) || !FloorAt(start, 1.5f)))
                    {
                        return -2;
                    }
                    if (me.HostSeated)
                    {
                        me.HostSeatOff(me.Position, Vector3.Zero); // an earlier try left her in a manned turret (Shooting Gallery): out, or every start snaps back to the seat
                    }
                    me.AuditPut(from, to);
                    me.Reposition(start.AddY(alt ? 0.5f : 0), d, host.Scene.GetNodeRefContaining(start));
                    me.PrevPosition = me.Position;
                    me.Speed = Vector3.Zero;
                    me.Health = me.HealthMax;
                    for (int s = 0; s < 10; s++)
                    {
                        Step(input);
                    }
                    // (a start that throws you elsewhere, e.g. a teleporter under the node: the link can't be graded from there)
                    float putMoved = (me.Position - start).Length;
                    if (putMoved > 2 && !padNodes.Contains(from))
                    {
                        lastEnd = $"moved at start {putMoved:0.0} to {Fmt(me.Position)} hp {me.Health}";
                        return -2;
                    }
                    if (me.Health == 0 || !Grounded() || me.Position.Y < start.Y - 1
                        || start != from.Position && (me.Position - start).Xz.Length > 0.4f) // (the node itself always counts: a bot gets put there, settled or not)
                    {
                        if (debugLink >= 0)
                        {
                            log($"  {debugLink} {mv} off {offset.X:0.0},{offset.Y:0.0} bad start {Fmt(start)} -> {Fmt(me.Position)} gnd {Grounded()} alt {me.IsAltForm} hp {me.Health}");
                        }
                        return -2;
                    }
                    int limit = (TrySeconds + mv.Wait + (int)mv.RunUp) * 60;
                    int jumpFrame = -1, second = -1;
                    float takeOff = 0;
                    Vector3 dir = d;
                    float len = (to.Position - from.Position).Xz.Length;
                    int at = 1;
                    NodeData3 goal = to;
                    int stall = 0; // steps in a row on the ground with no ground made (Jump 4)
                    Vector3 prev = me.Position;
                    float near = Single.MaxValue; // her closest to the goal so far, and when (a try that stopped getting closer ends early)
                    int nearAt = 0;
                    for (int f = 0; f < limit; f++)
                    {
                        if (at < path.Length - 1)
                        {
                            float keep = closest;
                            if (InRange(goal))
                            {
                                // through a way-in node: on to the next (from here on, as a link of its own)
                                from = goal;
                                goal = path[++at];
                                d = (goal.Position - from.Position).WithY(0);
                                d = d.LengthSquared > 0.01f ? d.Normalized() : dir;
                                len = (goal.Position - from.Position).Xz.Length;
                                jumpFrame = -1;
                                second = -1;
                            }
                            closest = keep;
                        }
                        var ci = new CampaignInput { SelectWeapon = BeamType.None };
                        bool waiting = f < mv.Wait * 60;
                        Vector3 toFlat = (goal.Position - me.Position).WithY(0);
                        if (toFlat.LengthSquared > 0.09f)
                        {
                            dir = toFlat.Normalized();
                        }
                        ci.AimDelta = new System.Numerics.Vector2(TurnTo(dir), 0);
                        // (Still: straight up off the face until she is as high as the link's end)
                        bool still = mv.Still && jumpFrame >= 0 && !Grounded() && me.Position.Y < goal.Position.Y;
                        if (!waiting && !still && !(mv.Coast && toFlat.Length < 1.0f))
                        {
                            ci.Move = new System.Numerics.Vector2(0, 1);
                        }
                        stall = (me.Position - prev).WithY(0).LengthSquared < PlayerEntity.MoveStallStep * PlayerEntity.MoveStallStep ? stall + 1 : 0;
                        prev = me.Position;
                        if (!waiting && jumpFrame < 0 && Grounded())
                        {
                            // progress along the link from its start (negative on a run-up)
                            float along = len < 0.01f ? 1 : Vector3.Dot((me.Position - from.Position).WithY(0), d) / len;
                            // (the ledge ray only for the moves that ask it: it was cast every grounded frame of every
                            // move, ~5% of a solve, 12-04; a ray changes nothing in the match)
                            bool Ledge() => !FloorAt(me.Position + dir * 0.7f, 1.2f);
                            bool go = mv.Jump switch
                            {
                                1 => Ledge(),
                                2 => along >= mv.JumpAt,
                                3 => along >= 0 || Ledge(),
                                4 => f >= PlayerEntity.MoveStallAfter && stall >= PlayerEntity.MoveStallFrames,
                                _ => false,
                            };
                            if (go)
                            {
                                jumpFrame = f;
                                takeOff = me.Position.Y;
                            }
                        }
                        if (jumpFrame >= 0 && f - jumpFrame < 8)
                        {
                            ci.Buttons |= CampaignButtons.Jump;
                        }
                        if (mv.Climb && jumpFrame >= 0 && f - jumpFrame > 16 && second < 0 && me.Speed.Y < 0.05f
                            && (!mv.Late || me.Position.Y < takeOff))
                        {
                            second = f;
                        }
                        if (second >= 0 && f - second < mv.Hold)
                        {
                            ci.Buttons |= CampaignButtons.Jump;
                        }
                        if (mv.Boost && !waiting && f % 40 < 20)
                        {
                            ci.Buttons |= CampaignButtons.Boost;
                        }
                        Step(ci);
                        if (debugLink >= 0)
                        {
                            log($"  {debugLink} {mv} off {offset.X:0.0},{offset.Y:0.0} +{f} pos {Fmt(me.Position)} face {Fmt(me.FacingVector)} spd {Fmt(me.Speed)} gnd {Grounded()} alt {me.IsAltForm} hp {me.Health} pad {PadTime()} btn {ci.Buttons}");
                        }
                        if (me.Health == 0)
                        {
                            lastEnd = "died"; endKind = "died";
                            return -1;
                        }
                        if (me.HostSeated)
                        {
                            endKind = "seated";
                            lastEnd = "seated in a turret"; // (a bot crossing a link doesn't want the seat)
                            return -1;
                        }
                        if (at == path.Length - 1 && InRange(goal))
                        {
                            return f + 1;
                        }
                        float gap = (goal.Position - me.Position).Length;
                        if (gap < near - 0.1f)
                        {
                            near = gap;
                            nearAt = f;
                        }
                        else if (StallFrames > 0 && Grounded() && f - nearAt > StallFrames && f > (mv.Wait + (int)mv.RunUp) * 60 + StallFrames
                            && !platNodes.Contains(from) && !platNodes.Contains(goal))
                        {
                            // on the ground and no closer for 1.5 s (against a wall, under a ledge): it won't get there (saves the
                            // time left; the dearest part of a link nothing crosses). Not on a moving floor: that can carry her later
                            endKind = "stall";
                            lastEnd = $"stood {(goal.Position - me.Position).Xz.Length:0.0}/{me.Position.Y - goal.Position.Y:0.0}";
                            return -1;
                        }
                        // ended a jump-landing well below both ends: fell off (saves the time left)
                        if (Grounded() && me.Position.Y < Math.Min(from.Position.Y, goal.Position.Y) - 4)
                        {
                            endKind = "fell";
                            lastEnd = $"fell {(goal.Position - me.Position).Xz.Length:0.0}/{me.Position.Y - goal.Position.Y:0.0}";
                            return -1;
                        }
                    }
                    // time up: where it ended, flat distance / height from the target (a walk circling on a floor right above
                    // or below it = the straight line isn't the way)
                    endKind = "timeup";
                    lastEnd = $"{(Grounded() ? "stood" : "air")} {(goal.Position - me.Position).Xz.Length:0.0}/{me.Position.Y - goal.Position.Y:0.0}";
                    return -1;
                }
                var linksOf = nodes.ToDictionary(n => n, n => bot.AiData.AuditLinks(n));
                // ways into a mid-air node: back along the graph (up to 3 nodes) to a ground node; up to 3, shortest first
                List<NodeData3[]> WaysIn(NodeData3 from, NodeData3 to)
                {
                    var found = new List<NodeData3[]>();
                    var level = new List<List<NodeData3>> { new() { from } };
                    for (int depth = 0; depth < 3 && found.Count < 3; depth++)
                    {
                        var next = new List<List<NodeData3>>();
                        foreach (List<NodeData3> chain in level)
                        {
                            foreach (NodeData3 p in nodes.Where(p => !chain.Contains(p) && linksOf[p].Contains(chain[0]))
                                .OrderBy(p => (p.Position - chain[0].Position).LengthSquared))
                            {
                                var longer = new List<NodeData3> { p };
                                longer.AddRange(chain);
                                if (p.NodeType != NodeType.Aerial)
                                {
                                    if (found.Count < 3)
                                    {
                                        found.Add(longer.Append(to).ToArray());
                                    }
                                }
                                else
                                {
                                    next.Add(longer);
                                }
                            }
                        }
                        level = next;
                    }
                    if (found.Count == 0)
                    {
                        // nothing links in: a node only a jump pad throws you to (the AI's closest node in flight). In from the
                        // nearest pads' nodes
                        found.AddRange(padNodes.OrderBy(p => (p.Position - from.Position).LengthSquared).Take(3)
                            .Select(p => new[] { p, from, to }));
                    }
                    return found;
                }
                // tries the menu over the given starts (offsets, or ways in); best = the first move with the most passes
                bool moving = false; // this link starts or ends on something that moves (platNodes)
                (BotMove? Best, BotMove? Next, int Pass, int Valid, float Seconds) Menu(Func<BotMove, IEnumerable<int>> tries)
                {
                    BotMove? best = null;
                    int bestPass = 0, bestValid = 0;
                    float bestFrames = 0;
                    var passes = new List<(BotMove Move, int Pass)>(); // (for the next-best)
                    long linkFrames0 = FramesPlayed; // play time spent on this link (CapSeconds): frames really played (A4, 12-04
                    // a try the stall exit ended early used to count at its full limit, so a cap cut good moves)
                    foreach (BotMove mv in PlayerEntity.BotMoveMenu)
                    {
                        if (o.CapSeconds > 0 && FramesPlayed - linkFrames0 > o.CapSeconds * 60L)
                        {
                            break;
                        }
                        if (mv.Wait > 0 && !moving)
                        {
                            continue; // a wait is for a lift or a floor that comes round: only where one is (the menu's dearest tries)
                        }
                        int pass = 0, valid = 0;
                        long frames = 0;
                        foreach (int r in tries(mv))
                        {
                            if (r == -2)
                            {
                                continue;
                            }
                            valid++;
                            if (r > 0)
                            {
                                pass++;
                                frames += r;
                            }
                        }
                        if (pass > 0)
                        {
                            passes.Add((mv, pass));
                        }
                        bestValid = best == null ? Math.Max(bestValid, valid) : bestValid; // (nothing passed: the most start spots any move had)
                        if (pass > bestPass)
                        {
                            best = mv;
                            bestPass = pass;
                            bestValid = valid;
                            bestFrames = frames / 60f / pass;
                        }
                        if (pass > 0 && pass == valid)
                        {
                            break; // from every valid start spot: no cheaper move left to find
                        }
                    }
                    // next-best (the backstop's third rung): the other jump move that got there from the most start spots
                    BotMove? nextBest = passes.Where(p => p.Move != best && p.Move.Jump > 0)
                        .OrderByDescending(p => p.Pass).Select(p => p.Move).FirstOrDefault();
                    return (best, nextBest, bestPass, bestValid, bestFrames);
                }
                Vector2[] offsets = { new(0, 0), new(0, -0.8f), new(-0.6f, 0), new(0.6f, 0) };
                int number = 0;
                if (FreshLinks)
                {
                    MphRecomp.Replay.ReplayCheckpoints.SetUpOnce();
                    fresh = MphRecomp.Replay.SimSnapshot.Take(0, MphRecomp.Replay.ReplayCheckpoints.Roots(host));
                    log($"  fresh links: match state {fresh.ObjectCount} objects, {fresh.Bytes / 1048576.0:0.0} MB, taken in {fresh.TakeMs:0} ms");
                    if (TryReset == 1)
                    {
                        // which objects play changes: a fixed stretch of play (walk and jump, then the alt form with boosts),
                        // compared with the match before it. The same in every worker
                        for (int i = 0; i < 300; i++)
                        {
                            Step(new CampaignInput { SelectWeapon = BeamType.None, Move = new System.Numerics.Vector2(0, 1), Buttons = i % 90 < 8 ? CampaignButtons.Jump : CampaignButtons.None });
                        }
                        SetForm(true);
                        for (int i = 0; i < 200; i++)
                        {
                            Step(new CampaignInput { SelectWeapon = BeamType.None, Move = new System.Numerics.Vector2(0, 1), Buttons = i % 40 < 20 ? CampaignButtons.Boost : CampaignButtons.None });
                        }
                        SetForm(false);
                        var later = MphRecomp.Replay.SimSnapshot.Take(1, MphRecomp.Replay.ReplayCheckpoints.Roots(host), fresh);
                        tryPart = fresh.ChangedIn(later);
                        log($"  try reset: {tryPart.Length} of {fresh.ObjectCount} objects change in play");
                        Reset(null);
                    }
                }
                foreach (NodeData3 from in nodes)
                {
                    foreach (NodeData3 to in linksOf[from])
                    {
                        number++;
                        if (o.Only != null && !o.Only(number))
                        {
                            continue;
                        }
                        if (o.Cancel?.Invoke() == true)
                        {
                            return false;
                        }
                        moving = platNodes.Contains(from) || platNodes.Contains(to);
                        string flags = $"{(platNodes.Contains(from) ? "F" : "")}{(platNodes.Contains(to) ? "T" : "")}{(padNodes.Contains(to) ? "P" : "")}";
                        if (o.Done != null && o.Done.TryGetValue((from.Id, to.Id), out (string Best, string Next) was))
                        {
                            onLink(new LinkResult(number, from, to, Move(was.Best), Move(was.Next), 0, 0, 0, 0, "-", flags, "-", Resumed: true));
                            continue;
                        }
                        long linkT0 = Stopwatch.GetTimestamp(), linkF0 = FramesPlayed;
                        if (fresh != null)
                        {
                            Reset(null);
                        }
                        debugLink = o.Debug?.Invoke(number) == true ? number : -1;
                        if (debugLink >= 0)
                        {
                            log($"  {debugLink} from {from.Id} {Fmt(from.Position)} to {to.Id} {Fmt(to.Position)} md {to.MaxDistance:0.0}");
                        }
                        closest = Single.MaxValue;
                        string walkEnd = "-";
                        IEnumerable<int> Spots(BotMove mv)
                        {
                            foreach (Vector2 off in offsets)
                            {
                                // a run-up's start spot is its own (behind the link's start); only the straight-on one
                                if (mv.RunUp > 0 && off != Vector2.Zero)
                                {
                                    continue;
                                }
                                int r;
                                try
                                {
                                    r = Try(new[] { from, to }, mv, off);
                                }
                                catch (NullReferenceException ex)
                                {
                                    log($"  link {number} {from.Id}->{to.Id} {mv.Name} health {me.Health}: {ex}");
                                    r = -2;
                                }
                                if (mv == PlayerEntity.BotMoveMenu[0] && off == Vector2.Zero)
                                {
                                    walkEnd = r == -2 ? (lastEnd.StartsWith("moved") ? lastEnd : "bad start") : r > 0 ? "ok" : lastEnd;
                                }
                                yield return r;
                            }
                        }
                        var m = Menu(Spots);
                        // a link that starts in mid-air (put there, the player just drops): tried as a chain, in through it
                        // from each ground node that links to it (up to 3, closest first)
                        string via = "-";
                        if (m.Best == null && from.NodeType == NodeType.Aerial)
                        {
                            List<NodeData3[]> ins = WaysIn(from, to);
                            int bestValid = m.Valid;
                            m = Menu(mv => ins.Select(path => Try(path, mv, Vector2.Zero)));
                            m.Valid = Math.Max(m.Valid, bestValid);
                            via = m.Best == null ? $"in {ins.Count}" : "chain";
                        }
                        // a pad's own links (out of its node: the flight; two nodes on one spot: its pair) are the pad's, not
                        // a move's: she is thrown before any move starts, so none can pass. The walk, not "none" (ModeNav
                        // cuts every "none" link, 12-05)
                        if (m.Best == null && (padNodes.Contains(from) || (to.Position - from.Position).LengthSquared < 0.25f))
                        {
                            m.Best = PlayerEntity.BotMoveMenu[0];
                            via = "pad";
                        }
                        if (Stats)
                        {
                            string cls = m.Best == null ? "none" : m.Best.Name == "walk" ? "walk" : "other";
                            (long Links, long Frames, long Ticks) ls = linkStats.GetValueOrDefault(cls);
                            linkStats[cls] = (ls.Links + 1, ls.Frames + FramesPlayed - linkF0, ls.Ticks + Stopwatch.GetTimestamp() - linkT0);
                            foreach ((string Move, string End, long Frames) t in linkTries)
                            {
                                (long Tries, long Frames) ts = tryStats.GetValueOrDefault((cls, t.Move, t.End));
                                tryStats[(cls, t.Move, t.End)] = (ts.Tries + 1, ts.Frames + t.Frames);
                            }
                            linkTries.Clear();
                        }
                        onLink(new LinkResult(number, from, to, m.Best, m.Next, m.Pass, m.Valid, m.Seconds, closest, via, flags, walkEnd, Resumed: false));
                    }
                }
                if (Stats)
                {
                    double ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;
                    log(FormattableString.Invariant($"STAT frames {FramesPlayed} (setup {stSetup}); game step {ms(stStep):0} ms; solver rays {stRays} in {ms(stRay):0} ms; restore {RestoreMs:0} ms"));
                    foreach (var kv in linkStats)
                    {
                        log(FormattableString.Invariant($"STATL\t{kv.Key}\t{kv.Value.Links}\t{kv.Value.Frames}\t{ms(kv.Value.Ticks):0}"));
                    }
                    foreach (var kv in tryStats)
                    {
                        log(FormattableString.Invariant($"STATT\t{kv.Key.Class}\t{kv.Key.Move}\t{kv.Key.End}\t{kv.Value.Tries}\t{kv.Value.Frames}"));
                    }
                }
                return true;
            }
            finally
            {
                PlayerEntity.PlayerAiData.SkipInactive = false;
                host.Dispose();
            }
        }

        // the device's solve (its own process): solves the room's arena and keeps its bot_moves.tsv, written as it goes
        // (every WriteEvery links, marked partial) so a solve the system stops picks up where it left. null = done; else why not
        public const int WriteEvery = 25;

        public static string? SolveArena(int roomId, Action<string>? log = null, Func<bool>? cancel = null, int capSeconds = 0)
        {
            var clock = Stopwatch.StartNew();
            string? dir = BotMoveTable.ArenaDir(roomId);
            if (dir == null)
            {
                return "not an imported arena";
            }
            if (BotMoveTable.Solved(dir) is { Complete: true })
            {
                return null; // (already done for this graph)
            }
            RoomMetadata? room = MatchArenas.All.FirstOrDefault(r => r.Id == roomId);
            if (room == null)
            {
                return "no room " + roomId;
            }
            IReadOnlyDictionary<(int, int), (string, string)>? done = BotMoveTable.Solved(dir)?.Rows;
            var rows = new List<(int From, int To, string? Best, string? Next)>();
            if (done != null)
            {
                rows.AddRange(done.Select(kv => (kv.Key.Item1, kv.Key.Item2, kv.Value.Item1 == "none" ? null : kv.Value.Item1,
                    kv.Value.Item2 == "-" ? null : kv.Value.Item2)));
            }
            int solved = 0, fresh = 0;
            bool finished = Solve(Settings(room.Name), new Options { CapSeconds = capSeconds, Cancel = cancel, Log = log, Done = done }, link =>
            {
                if (link.Best != null) solved++;
                if (link.Resumed) return;
                rows.Add((link.From.Id, link.To.Id, link.Best?.ToString(), link.Next?.ToString()));
                if (++fresh % WriteEvery == 0)
                {
                    BotMoveTable.Write(dir, rows, $"{rows.Count} links so far", complete: false);
                }
            });
            string note = $"{rows.Count} links, {solved} solved, cap {capSeconds} s, last run {clock.Elapsed.TotalSeconds:0} s";
            BotMoveTable.Write(dir, rows, note, complete: finished);
            log?.Invoke($"{room.Name}: {(finished ? "done" : "stopped")}, {note}");
            return finished ? null : "cancelled";
        }

        // ---- one solve split over processes (any-map plan A5, 12-04) ----
        // MphRead plays one scene per process, so N solver processes (Android: MoveSolveService0..N-1; desktop: the app run
        // again; Tools: -botprobe linksolve movetable=worker) share a work folder beside the arena: each claims the next block
        // of Block links (a claim<b> file, first come; a block keeps a node's links together), appends its rows to
        // rows<k>.tsv, touches beat<k> per link and ends with done<k>. The caller (SolveParallel) merges the rows into
        // bot_moves.tsv. Blocks go to whoever is free, so a slow core (the Odin's little ones) just takes fewer.
        public const int Block = 6;
        public static long FramesPlayed; // frames this process has played (A's per-core speed: frames a second)
        // every link starts from the same match state (a SimSnapshot taken after the setup, restored before each link), so a
        // link's result doesn't depend on the links played before it in this process: the same table from 1 worker or 6, in
        // any claim order (12-04: without it two 6-worker runs gave Gyro 409 vs 414 solved)
        public static bool FreshLinks { get; set; } = true;
        public static double RestoreMs; // time spent restoring (FreshLinks)
        // every try of a link starts from the same match state too (owner 12-04 "Yes, reset per try"): 1 = only the
        // objects play changes are put back (cheap), 2 = the whole match (slow; the check for 1), 0 = off (tries carry state)
        public static int TryReset { get; set; } = 0;
        // STAT lines at the end of a solve: frames by link class, move and how each try ended, and where the time went
        // (Tools: MPH_SOLVE_STATS=1). Off: no timing calls
        public static bool Stats { get; set; }

        public static string WorkDir(string arenaDir) => Path.Combine(arenaDir, "bot_moves.work");

        static string WorkStamp(string arenaDir) => BotMoveTable.Stamp(arenaDir);

        // rows already in the work folder (a solve picked up again after a worker was killed)
        static Dictionary<(int, int), (string, string)> WorkRows(string work)
        {
            var rows = new Dictionary<(int, int), (string, string)>();
            foreach (string f in Directory.GetFiles(work, "rows*.tsv"))
            {
                foreach (string line in File.ReadLines(f))
                {
                    string[] c = line.Split('\t');
                    if (c.Length >= 4 && int.TryParse(c[0], out int a) && int.TryParse(c[1], out int b)) rows[(a, b)] = (c[2], c[3]);
                }
            }
            return rows;
        }

        // worker k of a parallel solve (its own process). null = finished its share; else why not
        public static string? SolveWorker(int roomId, int worker, Action<string>? log = null, Func<bool>? cancel = null, int capSeconds = 0)
        {
            var clock = Stopwatch.StartNew();
            string? dir = BotMoveTable.ArenaDir(roomId);
            RoomMetadata? room = MatchArenas.All.FirstOrDefault(r => r.Id == roomId);
            if (dir == null || room == null) return "not an imported arena: " + roomId;
            string work = WorkDir(dir);
            if (!Directory.Exists(work)) return "no work folder";
            var done = WorkRows(work);
            var mine = new Dictionary<int, bool>();
            int seen = 0; // links in the graph (Claim is asked about every one)
            bool Claim(int number)
            {
                seen = Math.Max(seen, number);
                int b = (number - 1) / Block;
                if (mine.TryGetValue(b, out bool m)) return m;
                string claim = Path.Combine(work, $"claim{b}");
                try
                {
                    using (var f = new FileStream(claim, FileMode.CreateNew, FileAccess.Write))
                    {
                        f.Write(System.Text.Encoding.ASCII.GetBytes(worker.ToString()));
                    }
                    m = true;
                }
                catch (IOException)
                {
                    try { m = File.ReadAllText(claim).Trim() == worker.ToString(); } catch (IOException) { m = false; } // (its own, from before a restart)
                }
                mine[b] = m;
                return m;
            }
            string rowsFile = Path.Combine(work, $"rows{worker}.tsv"), beat = Path.Combine(work, $"beat{worker}");
            int tried = 0, solved = 0;
            long frames0 = FramesPlayed;
            File.WriteAllText(beat, "start");
            bool cancelled() => cancel?.Invoke() == true || File.Exists(Path.Combine(work, "cancel"));
            bool finished = Solve(Settings(room.Name), new Options { CapSeconds = capSeconds, Cancel = cancelled, Log = log, Done = done, Only = Claim }, link =>
            {
                if (link.Resumed) return;
                tried++;
                if (link.Best != null) solved++;
                File.AppendAllText(rowsFile, $"{link.From.Id}\t{link.To.Id}\t{link.Best?.ToString() ?? "none"}\t{link.Next?.ToString() ?? "-"}\n");
                File.WriteAllText(beat, link.Number.ToString());
            });
            string stats = FormattableString.Invariant($"{seen}\t{tried}\t{solved}\t{clock.Elapsed.TotalSeconds:0.0}\t{FramesPlayed - frames0}");
            if (!finished) return "cancelled";
            File.WriteAllText(Path.Combine(work, $"done{worker}"), stats);
            log?.Invoke($"{room.Name} worker {worker}: {tried} links ({solved} solved) in {clock.Elapsed.TotalSeconds:0.0} s, {FramesPlayed - frames0} frames");
            return null;
        }

        // the platform's way to start worker k for a room in a process of its own (null: no other processes; the solve runs here)
        public static Action<int, int>? StartWorker { get; set; }
        // how many the platform runs at once (one per core but one, up to 6: MoveSolveService.Workers, DesktopPlatform)
        public static int Workers { get; set; } = 1;
        // the solve at import (EchoesArenaImportKind.After) is OFF until the owner has seen its Odin cost (any-map plan A's
        // bar, 12-04: 587 s for 10 arenas on today's graphs, 6 workers)
        // Owner 12-04: stays off until the map maker ships; the steps before turning it on are in
        // docs/BOT_MOVE_SOLVER.md, "Turn on when the map maker ships". The 11 shipped arenas use shipped tables.
        public const bool AtImportOn = false;

        // the import's after-step for an arena (EchoesArenaImportKind.After): the table solved over the workers (rows
        // tried so far reported as it goes). null = done; else why not (the next import picks it up again)
        public static string? AtImport(int roomId, Action<string>? log = null, Func<bool>? cancel = null, Action<int>? tried = null)
        {
            return SolveParallel(roomId, Workers, log, cancel, tried: tried);
        }

        // the whole room over N worker processes, merged into bot_moves.tsv (null = done; else why not). A worker silent for
        // 120 s (killed) is started again, twice at most; it picks up its own claimed blocks
        public static string? SolveParallel(int roomId, int workers, Action<string>? log = null, Func<bool>? cancel = null, int capSeconds = 0,
            Action<int>? tried = null)
        {
            var clock = Stopwatch.StartNew();
            string? dir = BotMoveTable.ArenaDir(roomId);
            if (dir == null) return "not an imported arena";
            if (BotMoveTable.Solved(dir) is { Complete: true }) return null;
            string work = WorkDir(dir);
            string stampFile = Path.Combine(work, "stamp");
            string stamp = WorkStamp(dir);
            if (Directory.Exists(work) && (!File.Exists(stampFile) || File.ReadAllText(stampFile) != stamp))
            {
                Directory.Delete(work, true); // (another graph's)
            }
            Directory.CreateDirectory(work);
            File.WriteAllText(stampFile, stamp);
            foreach (string f in Directory.GetFiles(work).Where(f => Path.GetFileName(f) is string n && (n.StartsWith("claim") || n.StartsWith("done") || n.StartsWith("beat") || n == "cancel")))
            {
                File.Delete(f); // (rows stay: a solve picked up again; the claims are made again)
            }
            if (StartWorker == null) workers = 1;
            int[] restarts = new int[workers];
            long lastTried = -1;
            for (int k = 0; k < workers; k++)
            {
                if (StartWorker != null) StartWorker(roomId, k);
            }
            if (StartWorker == null)
            {
                string? why = SolveWorker(roomId, 0, log, cancel, capSeconds);
                if (why != null) return why;
            }
            while (true)
            {
                if (cancel?.Invoke() == true)
                {
                    File.WriteAllText(Path.Combine(work, "cancel"), "");
                    return "cancelled";
                }
                bool all = true;
                for (int k = 0; k < workers; k++)
                {
                    if (File.Exists(Path.Combine(work, $"done{k}"))) continue;
                    all = false;
                    string beat = Path.Combine(work, $"beat{k}");
                    DateTime last = File.Exists(beat) ? File.GetLastWriteTimeUtc(beat) : DateTime.MinValue;
                    if (StartWorker != null && clock.Elapsed.TotalSeconds > 120 && (DateTime.UtcNow - last).TotalSeconds > 120)
                    {
                        if (restarts[k]++ >= 2) return $"worker {k} stopped";
                        log?.Invoke($"worker {k} silent for 120 s: started again");
                        File.WriteAllText(beat, "restart");
                        StartWorker(roomId, k);
                    }
                }
                if (all) break;
                if (tried != null && clock.ElapsedMilliseconds / 1000 != lastTried)
                {
                    lastTried = clock.ElapsedMilliseconds / 1000;
                    tried(Directory.GetFiles(work, "rows*.tsv").Sum(f => { try { return File.ReadLines(f).Count(); } catch (IOException) { return 0; } }));
                }
                System.Threading.Thread.Sleep(250);
            }
            // merge
            var rows = WorkRows(work);
            var stats = Enumerable.Range(0, workers).Select(k => File.ReadAllText(Path.Combine(work, $"done{k}")).Split('\t')).ToList();
            int solved = rows.Count(r => r.Value.Item1 != "none");
            int links = stats.Max(st => int.Parse(st[0]));
            string note = FormattableString.Invariant($"{rows.Count} links, {solved} solved, cap {capSeconds} s, {workers} workers, {clock.Elapsed.TotalSeconds:0} s");
            BotMoveTable.Write(dir, rows.Select(r => (r.Key.Item1, r.Key.Item2, r.Value.Item1 == "none" ? null : r.Value.Item1, r.Value.Item2 == "-" ? null : r.Value.Item2)), note, complete: rows.Count >= links);
            log?.Invoke($"merged: {note}; per worker (graph tried solved seconds frames): {string.Join(" | ", stats.Select(s => string.Join(" ", s)))}");
            Directory.Delete(work, true);
            return null;
        }
    }
}
