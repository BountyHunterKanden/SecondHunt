using System;
using System.Collections.Generic;
using MphRead.Formats;
using OpenTK.Mathematics;

namespace MphRead.Entities
{
    public partial class PlayerEntity
    {
        // recomp (HostBotPadThrow, 12-03 owner "i want the 11-16 fix to continue"): a bot riding a jump pad on her route plans
        // the stick and the jump that land her on the ledge the route goes to, on the throw's own arc. Hand rules (the guard in
        // PlayerAiPadThrow.cs) still missed 19 of 923 Oubliette rides, and the owner's Main Gyro Chamber pads need a push
        // along the flight (pad 44.6,1.8,-181.7 lands on the lip with no stick) or a jump late in the flight (pad
        // 38.9,-20.6,-152.5 tops out under its ledge). Each plan: the flight as MPH flies it (the push kept apart from her own
        // speed, the air's friction, the speed cap, the control lock's held gravity; an Echoes same-arc pad's sideways drift),
        // for every stick way (the eight the buttons give, and none), when it starts and stops, and a jump at some frame; the
        // ones whose way down crosses the ledge's height over its node are checked against the room's collision along the
        // way, best first. No plan that lands: the guard's rules, as before. Only geometry and the route, nothing per arena.
        // the rides since the start: plans made, plans that land, plans with none that land, jumps pressed (Tools -botprobe)
        public static readonly int[] HostPadRideCounts = new int[4];
        // the plans' time (Stopwatch ticks): all of them, the longest one (Tools -botprobe, the frame cost check)
        public static long HostPadRideTicks, HostPadRideTicksMax;
        public static readonly long[] HostPadRidePhaseTicks = new long[2]; // (the flights without the room, the room checks)
        // Tools -botprobe padlog=2: a line per throw (its ledge, or why it isn't a route ride) and per plan
        public static Action<PlayerEntity, string>? HostPadRideLog { get; set; }

        public partial class PlayerAiData
        {
            private NodeData3? _rideTarget = null; // the route's ledge this throw is for (null: not a route ride)
            private int _rideSince = Int32.MaxValue; // _timeSinceJumpPad when last seen (lower now = a new throw)
            private int _ridePlanAge = 0;
            private bool _ridePlanned = false;
            private Vector2 _rideWay; // the planned stick as a world way (zero: none)
            private int _rideDelay, _rideHold, _rideJump, _rideT;
            private bool _rideGate; // the stick only once her feet are over the ledge's height
            // the plan she is on, as a candidate from this step (its stick, delay, hold and jump moved on by the time since)
            private (int F, int S) _keepCmb;
            private int _keepDelay, _keepHold, _keepJump, _keepId = -1;
            private string _rideWhy = ""; // (padlog=2) why the best candidate's check failed

            private const int RidePlanEvery = 4; // frames between plans (each holds the last one's stick between)
            private const float RideFeet = 0.5f; // her position over her feet
            private const float RideReach = 2.5f; // how far from the ledge's node a landing still counts (she walks the rest)
            // a jump only where no ride without one lands (owner 10-29: pad arcs stay vanilla, no jumps off them; 12-03: the
            // Gyro pad 3 ride can't land without one)
            private const float RideJumpCost = 5;
            private const float RideEarlyCost = 1;
            private const float RideShort = 0.96f; // the throw's level speed in the margin check
            private const int RideMarginChecks = 12; // (Gyro pad 80's rides with a margin rank past the best six)
            private const int RideFindChecks = 12; // (none landing in the best six: pad 133's throw under its overhang)
            private const int RideStepBudget = 300; // the room checks' steps a plan (a few checks; the worst plans took 40 ms)
            private const float RideKeepBonus = 0.05f; // the plan she is on, over a new one that lands as near // candidates checked against the room per plan, without a jump and with one

            // (fwd, right) of the eight ways and none, as the buttons press them (X/B forward/back, A/Y right/left)
            private static readonly (int F, int S)[] _rideCombos =
                [(0, 0), (1, 0), (1, 1), (0, 1), (-1, 1), (-1, 0), (-1, -1), (0, -1), (1, -1)];
            private static readonly (int Delay, int Hold, bool Gate)[] _rideShapes =
                [(0, 999, false), (0, 6, false), (0, 16, false), (8, 999, false), (20, 999, false), (0, 999, true), (0, 10, true)];
            private static readonly int[] _rideJumps = [-1, 0, 10, 25, 45, 70];

            // every AI step of a jump pad's throw on foot (PadThrowGuard): true = she rides on the plan (buttons set)
            private bool PadRide()
            {
                PlayerEntity p = _player;
                int since = p._timeSinceJumpPad;
                if (since < _rideSince)
                {
                    RideStart();
                }
                _rideSince = since;
                if (_rideTarget == null || p.Flags1.TestFlag(PlayerFlags1.Standing) && since > 2)
                {
                    return false;
                }
                _rideT++;
                if (++_ridePlanAge >= RidePlanEvery)
                {
                    _ridePlanAge = 0;
                    long at = System.Diagnostics.Stopwatch.GetTimestamp();
                    RidePlan();
                    at = System.Diagnostics.Stopwatch.GetTimestamp() - at;
                    HostPadRideTicks += at;
                    if (HostPadRideCounts[0] > 20)
                    {
                        HostPadRideTicksMax = Math.Max(HostPadRideTicksMax, at); // (after the first plans' JIT)
                    }
                }
                // at the ledge's height and within reach of its node, no longer rising: straight for the node, whatever the
                // plan (on pad 145's lip the plans' landings slid back off the edge: Trace with the stick let go at the
                // top, Spire steering the throw's way past it)
                Vector2 toLedge = _rideTarget.Position.Xz - p.Position.Xz;
                float feet = p.Position.Y - RideFeet;
                if (p.Speed.Y <= 0.05f && feet >= _rideTarget.Position.Y - 0.4f && feet <= _rideTarget.Position.Y + 0.6f
                    && toLedge.LengthSquared <= RideReach * RideReach && toLedge.LengthSquared > 0.2f * 0.2f)
                {
                    (int lf, int ls) = RideCombo(toLedge.Normalized());
                    _buttons.X.IsDown = lf > 0;
                    _buttons.B.IsDown = lf < 0;
                    _buttons.A.IsDown = ls > 0;
                    _buttons.Y.IsDown = ls < 0;
                    _buttons.L.IsDown = false;
                    _touchButtons.Morph.IsDown = false;
                    return true;
                }
                if (!_ridePlanned)
                {
                    // nothing lands by a plan from here: on her way down with her feet over the ledge's height, straight for
                    // it (a ceiling at the top of pad 133's throw stopped the plans, and the fight's own stick took Spire
                    // back over the pad); else the guard's rules
                    Vector2 way = _rideTarget.Position.Xz - p.Position.Xz;
                    if (p.Speed.Y > 0 || p.Position.Y - RideFeet <= _rideTarget.Position.Y + 0.3f || way.LengthSquared < 0.01f)
                    {
                        return false;
                    }
                    (int wf, int ws) = RideCombo(way.Normalized());
                    _buttons.X.IsDown = wf > 0;
                    _buttons.B.IsDown = wf < 0;
                    _buttons.A.IsDown = ws > 0;
                    _buttons.Y.IsDown = ws < 0;
                    _buttons.L.IsDown = false;
                    _touchButtons.Morph.IsDown = false;
                    return true;
                }
                int t = _rideT;
                bool stick = t >= _rideDelay && t < _rideDelay + _rideHold
                    && (!_rideGate || p.Position.Y - RideFeet > _rideTarget.Position.Y + 0.3f);
                (int f, int s) = stick ? RideCombo(_rideWay) : (0, 0);
                _buttons.X.IsDown = f > 0;
                _buttons.B.IsDown = f < 0;
                _buttons.A.IsDown = s > 0;
                _buttons.Y.IsDown = s < 0;
                bool jump = _rideJump >= 0 && t >= _rideJump && t < _rideJump + 3;
                if (jump && !_buttons.L.IsDown && t == _rideJump)
                {
                    HostPadRideCounts[3]++;
                }
                _buttons.L.IsDown = jump;
                _touchButtons.Morph.IsDown = false;
                return true;
            }

            // a new throw: the route's ledge it's for, fixed for the flight (the guard moves _node40 on as she rises; a ball's
            // throw fixes it at the launch too, PadThrowGuard, and rides it from the top of the throw out of the ball)
            private void RideStart()
            {
                _rideTarget = RideTarget();
                HostPadRideLog?.Invoke(_player, $"throw at {_player.Position} pad {_player._lastJumpPad?.Position} n40 {_node40?.Id} n44 {_node44?.Id} "
                    + $"n48 {_node48?.Id} n3C {_node3C?.Id} -> ledge {_rideTarget?.Id}");
                _ridePlanned = false;
                _ridePlanAge = RidePlanEvery;
                if (_rideTarget != null)
                {
                    RideRoom(_player.Position, _rideTarget.Position); // (the room around the whole throw, gathered once)
                }
                _rideSince = _player._timeSinceJumpPad;
            }

            // the route's ledge for this throw: on from the pad's node past the throw's aerial nodes. Only a throw by the pad
            // the route takes (its node the one she is on or just left); a pad she stepped on off her route keeps the guard's rules
            private NodeData3? RideTarget()
            {
                // the pad that threw her: the player's own record, or (cleared once a pad's control lock is over, at once for
                // Oubliette's lifts) the pad under her at the launch
                JumpPadEntity? pad = _player._lastJumpPad;
                float near = 3 * 3;
                if (pad == null)
                {
                    foreach (JumpPadEntity jp in _scene.GetJumpPadEntities())
                    {
                        float d = (jp.Position - _player.Position).Xz.LengthSquared;
                        float dy = _player.Position.Y - jp.Position.Y;
                        if (d < near && dy > -1 && dy < 4)
                        {
                            near = d;
                            pad = jp;
                        }
                    }
                }
                if (pad == null || _node40 == null || _node3C == null)
                {
                    return null;
                }
                // the pad's node: the graph's node on the pad (a placed pad has no ClosestNode until the AI looks one up)
                NodeData3? padNode = pad.ClosestNode;
                float best = 2.5f * 2.5f;
                for (int i = 0; pad.ClosestNode == null && i < _nodeList.Count; i++)
                {
                    NodeData3 n = _nodeList[i];
                    float d = (n.Position - pad.Position).Xz.LengthSquared;
                    if (d < best && MathF.Abs(n.Position.Y - pad.Position.Y) < 2)
                    {
                        best = d;
                        padNode = n;
                    }
                }
                if (padNode == null)
                {
                    return null;
                }
                // (or the route already past it at the launch: her node the route's next from the pad's, Gyro pad 82 -> 83)
                if (_node40 != padNode && _node44 != padNode && _node48 != padNode && RideNext(padNode) != _node40)
                {
                    return null;
                }
                NodeData3? t = _node40;
                for (int i = 0; i < 6 && t != null && (t == padNode || t.NodeType == NodeType.Aerial); i++)
                {
                    t = t == _node3C ? null : RideNext(t);
                }
                if (t == null || t == padNode || t.NodeType == NodeType.Aerial)
                {
                    return null;
                }
                return t;
            }

            // the route's next node from this one toward her goal (Func213A1A8 from any node)
            private NodeData3? RideNext(NodeData3 from)
            {
                if (_node3C == null || from.Values.Count == 0)
                {
                    return null;
                }
                int index = 0;
                int maxId = _node3C.Id;
                int valueTotal = 0;
                if (from.Values[from.Index1] <= maxId)
                {
                    int value2;
                    do
                    {
                        int value = from.Values[from.Index1 + index];
                        valueTotal += value;
                        index += 2;
                        if (from.Index1 + index + 1 >= from.Values.Count)
                        {
                            return null;
                        }
                        value2 = valueTotal + from.Values[from.Index1 + index];
                    }
                    while (value2 <= maxId);
                }
                if (from.Index1 + index + 1 >= from.Values.Count)
                {
                    return null;
                }
                int next = from.Values[from.Index1 + index + 1];
                return next >= 0 && next < _nodeList.Count ? _nodeList[next] : null;
            }

            // her forward and right ways on the ground plane (as the movement code reads the buttons)
            private (Vector2 Fwd, Vector2 Right) RideAxes()
            {
                return (new Vector2(_player._field70, _player._field74), new Vector2(-_player._field78, -_player._field7C));
            }

            // the button combo closest to a planned world way, facing as she is now
            private (int, int) RideCombo(Vector2 way)
            {
                if (way.LengthSquared < 0.0001f)
                {
                    return (0, 0);
                }
                (Vector2 fwd, Vector2 right) = RideAxes();
                float best = -2;
                (int, int) pick = (0, 0);
                for (int i = 1; i < _rideCombos.Length; i++)
                {
                    Vector2 w = fwd * _rideCombos[i].F + right * _rideCombos[i].S;
                    if (w.LengthSquared < 0.0001f)
                    {
                        continue;
                    }
                    float d = Vector2.Dot(w.Normalized(), way);
                    if (d > best)
                    {
                        best = d;
                        pick = (_rideCombos[i].F, _rideCombos[i].S);
                    }
                }
                return pick;
            }

            private struct RideFlight
            {
                public Vector3 Pos;
                public Vector2 H; // her whole level speed (her own + the push)
                public Vector2 Push;
                public float Vy;
                public int Lock, LockMin;
                public bool Used, Above, Gated;
                public float Cap;
            }

            private void RidePlan()
            {
                HostPadRideCounts[0]++;
                PlayerEntity p = _player;
                NodeData3 target = _rideTarget!;
                (Vector2 fwd, Vector2 right) = RideAxes();
                var start = new RideFlight
                {
                    Pos = p.Position,
                    H = new Vector2(p.Speed.X, p.Speed.Z),
                    Push = new Vector2(p._jumpPadAccel.X, p._jumpPadAccel.Z),
                    Vy = p.Speed.Y,
                    Lock = p._jumpPadControlLock,
                    LockMin = p._jumpPadControlLockMin,
                    Used = p.Flags1.TestFlag(PlayerFlags1.UsedJump),
                    Cap = p._hSpeedCap,
                };
                // (level with the ledge already counts: on her way down at its height over its node she lands with no help, and
                // read as "never got over it" only a jump passed, which threw Spire off pad 145's ledge as she touched it)
                start.Above = start.Pos.Y - RideFeet > target.Position.Y - 0.3f;
                // the candidates' landings, no collision yet; then the best few checked along their way. Those without a jump
                // first, and only if none lands those with one (a jump costs more than any ride without, so the order is the
                // same as sorting them all; the jumps' flights, five in six of the candidates, mostly go unflown)
                // (one more: the plan she is on, see RideKeep)
                Span<float> cost = stackalloc float[_rideCombos.Length * _rideShapes.Length * _rideJumps.Length + 1];
                int keepPass = RideKeep(cost.Length - 1);
                _rideSteps = 0;
                // the plan she is on first: still landing near the ledge's node, the throw a little shorter too, it stays and
                // the rest goes unflown (most replans; the search's room checks cost ~20 us a step, its worst plans 15-20 ms)
                if (keepPass >= 0)
                {
                    _rideBumps = 0;
                    _rideWhy = "";
                    long at0 = System.Diagnostics.Stopwatch.GetTimestamp();
                    bool kept = RideSimId(start, _keepId, fwd, right, target, _scene, out Vector3 keptDown)
                        && (keptDown.Xz - target.Position.Xz).LengthSquared <= RideReach * RideReach;
                    if (kept)
                    {
                        RideFlight shorter = start;
                        shorter.H *= RideShort;
                        shorter.Push *= RideShort;
                        kept = RideSimId(shorter, _keepId, fwd, right, target, _scene, out _);
                    }
                    HostPadRidePhaseTicks[1] += System.Diagnostics.Stopwatch.GetTimestamp() - at0;
                    if (kept)
                    {
                        RideTake(_keepId, fwd, right, 0, 0, " (kept first)");
                        return;
                    }
                }
                Span<int> order = stackalloc int[cost.Length];
                Span<bool> loose = stackalloc bool[cost.Length];
                int count = 0;
                for (int pass = 0; pass < 2; pass++)
                {
                    if (pass == 1 && (start.Used || p.IsAltForm))
                    {
                        break;
                    }
                    long at = System.Diagnostics.Stopwatch.GetTimestamp();
                    count = 0;
                    for (int c = 0; c < _rideCombos.Length; c++)
                    {
                        for (int sh = 0; sh < _rideShapes.Length; sh++)
                        {
                            if (c == 0 && sh > 0)
                            {
                                continue; // (no stick: one shape)
                            }
                            for (int j = pass == 0 ? 0 : 1; j < (pass == 0 ? 1 : _rideJumps.Length); j++)
                            {
                                int id = (c * _rideShapes.Length + sh) * _rideJumps.Length + j;
                                bool flies = pass == 0 ? RideBase(start, fwd, right, c, sh, target, out Vector3 cross)
                                    : RideJump(start, fwd, right, c, sh, j, target, out cross);
                                if (flies)
                                {
                                    float d = (cross.Xz - target.Position.Xz).Length;
                                    // (out to RideLand only if the room check then lands her within reach: a bump on the
                                    // way, which this flight can't see, can bring her down nearer. Gyro pad 80's ride
                                    // brushes an overhang coming down, crosses the ledge's height 3+ out and lands 1 off)
                                    loose[id] = d > RideReach;
                                    if (d <= RideLand)
                                    {
                                        // (a stick from under the ledge's height costs more than one held until she's over it:
                                        // the sim's eight ways and her turning facing drift in the game, and Kanden steered
                                        // early into pad 145's ledge face and lost the rise)
                                        bool early = c != 0 && !_rideShapes[sh].Gate && !start.Above;
                                        cost[id] = d + (c == 0 ? 0 : 0.15f) + (early ? RideEarlyCost : 0)
                                            + (_rideJumps[j] >= 0 ? RideJumpCost : 0) + sh * 0.01f;
                                        order[count++] = id;
                                    }
                                }
                            }
                        }
                    }
                    if (pass == keepPass)
                    {
                        int id = _keepId;
                        if (RideSim(start, fwd, right, _keepCmb, _keepDelay, _keepHold, _rideGate, _keepJump, target, null, out Vector3 cross))
                        {
                            float d = (cross.Xz - target.Position.Xz).Length;
                            loose[id] = d > RideReach;
                            if (d <= RideLand)
                            {
                                bool early = _keepCmb != (0, 0) && !_rideGate && !start.Above;
                                cost[id] = d + (_keepCmb == (0, 0) ? 0 : 0.15f) + (early ? RideEarlyCost : 0)
                                    + (_keepJump >= 0 ? RideJumpCost : 0) - RideKeepBonus;
                                order[count++] = id;
                            }
                        }
                    }
                    // best first (few: a plain insertion sort)
                    for (int i = 1; i < count; i++)
                    {
                        int v = order[i];
                        int k = i - 1;
                        while (k >= 0 && cost[order[k]] > cost[v])
                        {
                            order[k + 1] = order[k];
                            k--;
                        }
                        order[k + 1] = v;
                    }
                    HostPadRidePhaseTicks[0] += System.Diagnostics.Stopwatch.GetTimestamp() - at;
                    at = System.Diagnostics.Stopwatch.GetTimestamp();
                    // the best few checked against the room (a throw whose plain ride hits a ceiling at its top can need a
                    // jump that cuts the rise under it: Gyro pad 82 -> 83). One that still lands with the throw a little
                    // shorter first (the sim's small misses: Gyro pad 80's ride with no stick just caught the lip, and one
                    // unit short in the game it fell), else the best that lands at all
                    int fallback = -1;
                    for (int i = 0; i < count && i < RideFindChecks; i++)
                    {
                        if (fallback >= 0 && i >= RideMarginChecks)
                        {
                            break; // (once one lands, on past the best few only for one with a margin)
                        }
                        if (_rideSteps >= RideStepBudget)
                        {
                            break;
                        }
                        int id = order[i];
                        _rideBumps = 0;
                        _rideWhy = "";
                        if (RideSimId(start, id, fwd, right, target, _scene, out Vector3 down)
                            && (!loose[id] || (down.Xz - target.Position.Xz).LengthSquared <= RideReach * RideReach))
                        {
                            RideFlight shorter = start;
                            shorter.H *= RideShort;
                            shorter.Push *= RideShort;
                            if (RideSimId(shorter, id, fwd, right, target, _scene, out _))
                            {
                                HostPadRidePhaseTicks[1] += System.Diagnostics.Stopwatch.GetTimestamp() - at;
                                RideTake(id, fwd, right, cost[id], count, "");
                                return;
                            }
                            if (fallback < 0)
                            {
                                fallback = id;
                            }
                        }
                    }
                    HostPadRidePhaseTicks[1] += System.Diagnostics.Stopwatch.GetTimestamp() - at;
                    if (fallback >= 0)
                    {
                        RideTake(fallback, fwd, right, cost[fallback], count, " (no margin)");
                        return;
                    }
                }
                // nothing lands from here: the last plan is off too (kept, it steered Trace into pad 145's shaft wall and cut the
                // rise), the guard's rules until a plan lands again
                if (_ridePlanned)
                {
                    HostPadRideCounts[2]++;
                }
                _ridePlanned = false;
                HostPadRideLog?.Invoke(_player, $"no plan at {_player.Position.X:0.0} {_player.Position.Y:0.0} {_player.Position.Z:0.0} "
                    + $"vy {_player.Speed.Y:0.00} ({count} land before collision; best {(count > 0 ? cost[order[0]] : 0):0.00} {_rideWhy})");
            }

            // the plan she is on as one more candidate (id): its world way as a combo facing as she is now, its timings from
            // this step. Replanning from the menu alone restarted its timings every few steps, so a jump 25 steps out came
            // at 45, 25, 10 and 0 in turn and late under pad 133's overhang. The pass it belongs to (0 without a jump, 1
            // with), -1 for none
            private int RideKeep(int id)
            {
                _keepId = id;
                if (!_ridePlanned)
                {
                    return -1;
                }
                int t = _rideT;
                _keepCmb = t < _rideDelay + _rideHold ? RideCombo(_rideWay) : (0, 0);
                _keepDelay = Math.Max(0, _rideDelay - t);
                _keepHold = _rideHold - Math.Max(0, t - _rideDelay);
                _keepJump = _rideJump >= t && !_player.Flags1.TestFlag(PlayerFlags1.UsedJump) ? _rideJump - t : -1;
                return _keepJump >= 0 ? 1 : 0;
            }

            private bool RideSimId(RideFlight s, int id, Vector2 fwd, Vector2 right, NodeData3 target, Scene? scene, out Vector3 cross)
            {
                if (id == _keepId)
                {
                    return RideSim(s, fwd, right, _keepCmb, _keepDelay, _keepHold, _rideGate, _keepJump, target, scene, out cross);
                }
                int j = id % _rideJumps.Length;
                int sh = id / _rideJumps.Length % _rideShapes.Length;
                int c = id / _rideJumps.Length / _rideShapes.Length;
                return RideSim(s, fwd, right, c, sh, _rideJumps[j], target, scene, out cross);
            }

            private void RideTake(int id, Vector2 fwd, Vector2 right, float cost, int count, string note)
            {
                if (id == _keepId)
                {
                    _rideDelay = _keepDelay;
                    _rideHold = _keepHold;
                    _rideJump = _keepJump;
                    _rideT = 0;
                    HostPadRideCounts[1]++;
                    HostPadRideLog?.Invoke(_player, $"keep at {_player.Position.X:0.0} {_player.Position.Y:0.0} {_player.Position.Z:0.0} "
                        + $"vy {_player.Speed.Y:0.00}: delay {_rideDelay} hold {_rideHold} jump {_rideJump} cost {cost:0.00} ({count} land){note}");
                    return;
                }
                int j = id % _rideJumps.Length;
                int sh = id / _rideJumps.Length % _rideShapes.Length;
                int c = id / _rideJumps.Length / _rideShapes.Length;
                _ridePlanned = true;
                Vector2 way = fwd * _rideCombos[c].F + right * _rideCombos[c].S;
                _rideWay = way.LengthSquared < 0.0001f ? Vector2.Zero : way.Normalized();
                _rideDelay = _rideShapes[sh].Delay;
                _rideHold = _rideShapes[sh].Hold;
                _rideGate = _rideShapes[sh].Gate;
                _rideJump = _rideJumps[j];
                _rideT = 0;
                HostPadRideCounts[1]++;
                HostPadRideLog?.Invoke(_player, $"plan at {_player.Position.X:0.0} {_player.Position.Y:0.0} {_player.Position.Z:0.0} "
                    + $"vy {_player.Speed.Y:0.00}: combo {c} shape {sh} jump {_rideJumps[j]} cost {cost:0.00} ({count} land){note}");
            }

            // one candidate's flight, frame by frame as MPH flies it (PlayerInput: the stick's traction, the cap, the push kept
            // apart from her own speed, the air friction, gravity once the lock is over). scene null: no collision, true when her
            // way down crosses the ledge's height (cross = where). With a scene: true when the way there hits nothing but the
            // ledge's floor, and that floor is under the crossing
            private bool RideSim(RideFlight s, Vector2 fwd, Vector2 right, int combo, int shape, int jumpAt, NodeData3 target,
                Scene? scene, out Vector3 cross)
            {
                (int delay, int hold, bool gate) = _rideShapes[shape];
                return RideSim(s, fwd, right, _rideCombos[combo], delay, hold, gate, jumpAt, target, scene, out cross);
            }

            private bool RideSim(RideFlight s, Vector2 fwd, Vector2 right, (int F, int S) cmb, int delay, int hold, bool gate,
                int jumpAt, NodeData3 target, Scene? scene, out Vector3 cross)
            {
                return RideSimFast(s, fwd, right, cmb, delay, hold, gate, jumpAt, target, scene, out cross);
            }

            // the flight in plain floats (12-06, Mining Plaza's 22-25 ms Odin steps): the same sums as the old Vector2
            // flight in the same order, so the same bits (verified call by call, then removed), without OpenTK's Vector2 calls in
            // the loop. The Odin's AOT code didn't inline them (a plan's 57-342 flights of ~100 frames took 10-25 ms there; the PC took 11 ms until the JIT's later tier)
            [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
            private bool RideSimFast(RideFlight s, Vector2 fwd, Vector2 right, (int F, int S) cmb, int delay, int hold, bool gate,
                int jumpAt, NodeData3 target, Scene? scene, out Vector3 cross)
            {
                var st = new RideState
                {
                    PX = s.Pos.X, PY = s.Pos.Y, PZ = s.Pos.Z, HX = s.H.X, HY = s.H.Y, UX = s.Push.X, UY = s.Push.Y, Vy = s.Vy, Cap = s.Cap,
                    Lck = s.Lock, LckMin = s.LockMin, Used = s.Used, Above = s.Above,
                };
                return RideFly(ref st, 0, fwd, right, cmb, delay, hold, gate, jumpAt, target, scene, out cross, default, out _);
            }

            // a flight's state at the top of a frame (RideFly's locals), to fly on from there
            private struct RideState
            {
                public float PX, PY, PZ, HX, HY, UX, UY, Vy, Cap;
                public int Lck, LckMin;
                public bool Used, Above;
            }

            // the flight from frame t0 of state st. snaps (from t0 0): its state at the top of each jump frame of _rideJumps
            // past the first (-1: none) that it reaches; tEnd: the frame it ended in (300: ran out)
            [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.AggressiveOptimization)]
            private bool RideFly(ref RideState st, int t0, Vector2 fwd, Vector2 right, (int F, int S) cmb, int delay, int hold, bool gate,
                int jumpAt, NodeData3 target, Scene? scene, out Vector3 cross, Span<RideState> snaps, out int tEnd)
            {
                cross = Vector3.Zero;
                tEnd = 300;
                PlayerEntity p = _player;
                PlayerValues v = p.Values;
                float walkT = Fixed.ToFloat(v.WalkBipedTraction), strafeT = Fixed.ToFloat(v.StrafeBipedTraction);
                float slide = Fixed.ToFloat(v.JumpPadSlideFactor);
                float walkCap = p.IsPrimeHunter ? 0.4f : Fixed.ToFloat(v.WalkSpeedCap);
                float strafeCap = p.IsPrimeHunter ? 0.4f : Fixed.ToFloat(v.StrafeSpeedCap);
                float friction = (1 + Fixed.ToFloat(v.AirSpeedFactor)) / 2;
                float g = Fixed.ToFloat(v.BipedGravity);
                float jumpV = p.IsPrimeHunter ? 0.35f : Fixed.ToFloat(v.JumpSpeed);
                bool sameArc = p._jumpPadSameArc && JumpPadEntity.HostSameArcSteer;
                float ledge = target.Position.Y;
                bool anyStick = cmb.F != 0 || cmb.S != 0;
                float fX = fwd.X, fY = fwd.Y, rX = right.X, rY = right.Y;
                float pX = st.PX, pY = st.PY, pZ = st.PZ;
                float hX = st.HX, hY = st.HY, uX = st.UX, uY = st.UY, vy = st.Vy, cap = st.Cap;
                int lck = st.Lck, lckMin = st.LckMin;
                bool used = st.Used, above = st.Above;
                bool why = HostPadRideLog != null; // (the why lines only for a log: a string or two a room check, on every plan)
                int snapK = 0, snapT = snaps.Length > 0 ? _rideJumps[1] : -1;
                for (int t = t0; t < 300; t++) // (5 s: Gyro's long pad rides take ~4)
                {
                    if (t == snapT)
                    {
                        snaps[snapK] = new RideState
                        {
                            PX = pX, PY = pY, PZ = pZ, HX = hX, HY = hY, UX = uX, UY = uY, Vy = vy, Cap = cap,
                            Lck = lck, LckMin = lckMin, Used = used, Above = above,
                        };
                        snapK++;
                        snapT = snapK + 1 < _rideJumps.Length ? _rideJumps[snapK + 1] : -1;
                    }
                    bool stick = anyStick && t >= delay && t < delay + hold && (!gate || pY - RideFeet > ledge + 0.3f);
                    float dX = 0, dY = 0;
                    if (stick)
                    {
                        float k = lckMin > 0 ? slide : 1;
                        float kf = cmb.F * walkT * k, ks = cmb.S * strafeT * k;
                        dX = fX * kf + rX * ks;
                        dY = fY * kf + rY * ks;
                    }
                    if (t == jumpAt && lckMin == 0 && !used)
                    {
                        vy = jumpV;
                        used = true;
                    }
                    // (12-07 [padride-exact]: each square root once a frame, and the speed's two only when they can matter: the
                    // Odin's AOT code makes a runtime call of every MathF.Sqrt. The push's length is the same in both sameArc
                    // blocks, as nothing between them changes the push)
                    bool arc = sameArc && uX * uX + uY * uY >= 0.0001f;
                    float uLen = arc ? MathF.Sqrt(uX * uX + uY * uY) : 0;
                    if (arc)
                    {
                        // (SameArcSteer) the stick's sideways part drifts across the push up to the strafe cap; its
                        // forward/back part goes on to MPH's cap below
                        float sc = 1.0f / uLen;
                        float aX = uX * sc, aY = uY * sc;
                        float dfw = dX * fX + dY * fY;
                        float fbX = fX * dfw, fbY = fY * dfw;
                        float sX = dX - fbX, sY = dY - fbY;
                        float dsa = sX * aX + sY * aY;
                        sX -= aX * dsa;
                        sY -= aY * dsa;
                        float oX = hX + sX - uX, oY = hY + sY - uY;
                        float a = oX * aX + oY * aY;
                        float cX = oX - aX * a, cY = oY - aY * a;
                        float cLen = MathF.Sqrt(cX * cX + cY * cY);
                        if (cLen > strafeCap)
                        {
                            float cs = strafeCap / cLen;
                            cX *= cs;
                            cY *= cs;
                        }
                        hX = uX + cX + aX * a;
                        hY = uY + cY + aY * a;
                        dX = fbX;
                        dY = fbY;
                    }
                    float beforeSq = hX * hX + hY * hY;
                    float nhX = hX + dX, nhY = hY + dY;
                    float afterSq = nhX * nhX + nhY * nhY;
                    // (after > before needs afterSq > beforeSq: a correctly rounded square root never turns a smaller or
                    // equal square into a larger root. No stick: the same speed, no roots at all)
                    if (afterSq > beforeSq)
                    {
                        float before = MathF.Sqrt(beforeSq);
                        float after = MathF.Sqrt(afterSq);
                        if (after > before && after > cap)
                        {
                            float cs = (before <= cap ? cap : before) / after;
                            nhX *= cs;
                            nhY *= cs;
                        }
                    }
                    // the push kept apart: her own speed takes the friction
                    float mX, mY;
                    if (arc)
                    {
                        float sc = 1.0f / uLen;
                        float aX = uX * sc, aY = uY * sc;
                        mX = nhX - uX;
                        mY = nhY - uY;
                        float a = mX * aX + mY * aY;
                        if (a < 0 && uLen + a > 0)
                        {
                            float a2 = a / 2;
                            uX += aX * a2;
                            uY += aY * a2;
                            mX -= aX * a;
                            mY -= aY * a;
                        }
                    }
                    else
                    {
                        mX = nhX - uX;
                        mY = nhY - uY;
                        if (nhX <= 0 && mX > 0 || nhX > 0 && mX < 0)
                        {
                            uX += mX / 2;
                            mX = 0;
                        }
                        if (nhY <= 0 && mY > 0 || nhY > 0 && mY < 0)
                        {
                            uY += mY / 2;
                            mY = 0;
                        }
                    }
                    hX = mX * friction + uX;
                    hY = mY * friction + uY;
                    float gStep = 0;
                    if (lck > 0)
                    {
                        lck--;
                    }
                    else
                    {
                        gStep = g / 2;
                        vy += gStep;
                    }
                    if (lckMin > 0)
                    {
                        lckMin--;
                    }
                    cap = cmb.S != 0 && stick ? strafeCap : walkCap;
                    float nX = pX + hX / 2, nY = pY + vy / 2 + gStep / 4, nZ = pZ + hY / 2;
                    if (scene != null)
                    {
                        _rideSteps++;
                        // her body against the room this step, answered as PlayerCollision answers it: pushed out of each face
                        // (a ceiling four times, capped), the speed into it taken off (she slides along it, a ceiling's bonk)
                        // (12-07 [padride-exact]: the vectors' fields set, AddY's sum written out: the Odin's AOT code made a
                        // call of each Vector3 constructor and AddY)
                        Vector3 next = default, from = default, to = default;
                        next.X = nX;
                        next.Y = nY;
                        next.Z = nZ;
                        from.X = pX;
                        from.Y = pY + _rideMid;
                        from.Z = pZ;
                        to.X = nX;
                        to.Y = nY + _rideMid;
                        to.Z = nZ;
                        int n = CollisionDetection.CheckSphereBetweenPoints(from, to,
                            _rideRadius, limit: _rideHits.Length, includeOffset: true, TestFlags.Players, scene, _rideHits);
                        bool floor = false;
                        for (int i = 0; i < n; i++)
                        {
                            CollisionResult r = _rideHits[i];
                            float depth = RideContact(next, r, out Vector3 nrm, out bool top);
                            if (depth <= 0)
                            {
                                continue;
                            }
                            next.X += nrm.X * depth;
                            next.Z += nrm.Z * depth;
                            float factor = nrm.Y > 0 && nrm.Y < 0.9f && (r.Field0 != 0 || nrm.Y <= 0.5f) ? 0.25f : nrm.Y < 0 ? 4 : 1;
                            float push = depth * factor;
                            if (factor > 1)
                            {
                                push = MathF.Min(push, MathF.Max(depth, 0.85f / -nrm.Y));
                            }
                            next.Y += nrm.Y * push;
                            var vel = new Vector3(hX, vy, hY);
                            float into = Vector3.Dot(vel, nrm);
                            if (into < 0)
                            {
                                vel -= nrm * into;
                                // and a face (not an edge, not over her middle) met head-on across scales her whole speed, the
                                // rise too (PlayerCollision ~1160): steering into a lift's shaft wall stops the lift
                                float hMag = vel.Xz.Length;
                                if (!top && r.Field0 != 1 && hMag > 0)
                                {
                                    float div = (nrm.X * vel.X + nrm.Z * vel.Z) / hMag;
                                    if (div < 0)
                                    {
                                        vel *= div + 1;
                                    }
                                }
                                hX = vel.X;
                                hY = vel.Z;
                                vy = vel.Y;
                            }
                            if (nrm.Y > 0.5f)
                            {
                                floor = true;
                            }
                            if (_rideBumps++ == 0)
                            {
                                if (why)
                                {
                                    _rideWhy = $"t{t} first bump ({next.X:0.0} {next.Y:0.0} {next.Z:0.0}) n ({nrm.X:0.00} {nrm.Y:0.00} {nrm.Z:0.00})";
                                }
                            }
                        }
                        pX = next.X;
                        pY = next.Y;
                        pZ = next.Z;
                        if (next.Y - RideFeet > ledge + 0.1f)
                        {
                            above = true;
                        }
                        if (floor && vy <= 0)
                        {
                            // down on a floor: the ledge's (its height, by its node) or not
                            cross = next;
                            bool ok = MathF.Abs(next.Y - RideFeet - ledge) < 0.7f
                                && (next.Xz - target.Position.Xz).LengthSquared < RideLand * RideLand;
                            if (why)
                            {
                                _rideWhy = $"t{t} down at ({next.X:0.0} {next.Y:0.0} {next.Z:0.0}): {ok} ({_rideWhy})";
                            }
                            tEnd = t;
                            return ok;
                        }
                        if (vy < 0 && next.Y - RideFeet < ledge - 3)
                        {
                            if (why)
                            {
                                _rideWhy = $"t{t} below at ({next.X:0.0} {next.Y:0.0} {next.Z:0.0}) ({_rideWhy})";
                            }
                            tEnd = t;
                            return false;
                        }
                        continue;
                    }
                    if (nY - RideFeet > ledge + 0.1f)
                    {
                        above = true;
                    }
                    if (above && vy < 0 && nY - RideFeet <= ledge + 0.05f)
                    {
                        float u = (pY - RideFeet - ledge) / Math.Max(0.0001f, pY - nY);
                        cross = Vector3.Lerp(new Vector3(pX, pY, pZ), new Vector3(nX, nY, nZ), Math.Clamp(u, 0, 1));
                        tEnd = t;
                        return true;
                    }
                    pX = nX;
                    pY = nY;
                    pZ = nZ;
                    if (!above && vy < 0 || nY < ledge - 20)
                    {
                        tEnd = t;
                        return false; // coming down without ever getting over the ledge's height
                    }
                }
                if (why)
                {
                    _rideWhy = $"timeout ({_rideWhy})";
                }
                return false;
            }

            // (12-06) pass 1's candidates from pass 0's flights: a jump at frame J flies as the same stick without one up
            // to J, so each flies on from that flight's state at J (RideFly's snaps); and where that flight ended before J, or
            // the jump can't come at J (the pad's lock, her jump used), it IS that flight. Same frames as flying each from the
            // start, so the same answers (Tools -replaysteptime probe ... verify compares them); Gyro's plans fly pass 1 in most
            // (five in six of their flights)
            private RideState[]? _rideSnaps;
            private bool[]? _rideBaseOk;
            private Vector3[]? _rideBaseCross;
            private int[]? _rideBaseEnd;

            private bool RideBase(RideFlight s, Vector2 fwd, Vector2 right, int combo, int shape, NodeData3 target, out Vector3 cross)
            {
                int b = combo * _rideShapes.Length + shape;
                int per = _rideJumps.Length - 1;
                _rideSnaps ??= new RideState[_rideCombos.Length * _rideShapes.Length * per];
                _rideBaseOk ??= new bool[_rideCombos.Length * _rideShapes.Length];
                _rideBaseCross ??= new Vector3[_rideCombos.Length * _rideShapes.Length];
                _rideBaseEnd ??= new int[_rideCombos.Length * _rideShapes.Length];
                var st = new RideState
                {
                    PX = s.Pos.X, PY = s.Pos.Y, PZ = s.Pos.Z, HX = s.H.X, HY = s.H.Y, UX = s.Push.X, UY = s.Push.Y, Vy = s.Vy, Cap = s.Cap,
                    Lck = s.Lock, LckMin = s.LockMin, Used = s.Used, Above = s.Above,
                };
                (int delay, int hold, bool gate) = _rideShapes[shape];
                bool ok = RideFly(ref st, 0, fwd, right, _rideCombos[combo], delay, hold, gate, _rideJumps[0], target, null, out cross,
                    _rideSnaps.AsSpan(b * per, per), out int tEnd);
                _rideBaseOk[b] = ok;
                _rideBaseCross[b] = cross;
                _rideBaseEnd[b] = tEnd;
                return ok;
            }

            private bool RideJump(RideFlight s, Vector2 fwd, Vector2 right, int combo, int shape, int j, NodeData3 target, out Vector3 cross)
            {
                int b = combo * _rideShapes.Length + shape;
                int per = _rideJumps.Length - 1;
                int at = _rideJumps[j];
                (int delay, int hold, bool gate) = _rideShapes[shape];
                bool ok;
                if (at > _rideBaseEnd![b])
                {
                    ok = _rideBaseOk![b];
                    cross = _rideBaseCross![b];
                }
                else
                {
                    RideState st = _rideSnaps![b * per + j - 1];
                    if (st.LckMin != 0 || st.Used)
                    {
                        ok = _rideBaseOk![b];
                        cross = _rideBaseCross![b];
                        if (_rideBaseEnd[b] == 300)
                        {
                            if (HostPadRideLog != null)
                            {
                                _rideWhy = $"timeout ({_rideWhy})"; // (as its own flight ran out)
                            }
                        }
                    }
                    else
                    {
                        ok = RideFly(ref st, at, fwd, right, _rideCombos[combo], delay, hold, gate, at, target, null, out cross, default, out _);
                    }
                }
                return ok;
            }

            // the room checks' hits (shared: each check uses them at once)
            private static readonly CollisionResult[] _rideHits = new CollisionResult[16];
            private float _rideMid, _rideRadius;
            private int _rideBumps, _rideSteps;
            private const float RideLand = 6; // how far from the ledge's node a landing on its floor counts

            // PlayerCollision.HandleCollision's biped contact (its face and edge cases, PlayerCollision.cs ~866-1015): the push-out
            // depth (0 or less: none) and the way it pushes, for her standing capsule at pos. Keep in step with that code
            private float RideContact(Vector3 pos, CollisionResult r, out Vector3 normal, out bool top)
            {
                PlayerValues v = _player.Values;
                normal = r.Plane.Xyz;
                top = false;
                float maxH = Fixed.ToFloat(v.MaxPickupHeight), minH = Fixed.ToFloat(v.MinPickupHeight);
                float radius = Fixed.ToFloat(v.BipedColRadius);
                if (r.Field0 == 0)
                {
                    Vector3 vec1 = pos.AddY(maxH - radius);
                    Vector3 vec2 = pos.AddY(minH + radius);
                    float dot1 = radius + r.Plane.W - Vector3.Dot(vec1, normal);
                    float dot2 = radius + r.Plane.W - Vector3.Dot(vec2, normal);
                    top = dot2 <= dot1;
                    return top ? dot1 : dot2;
                }
                if (r.Field0 != 1)
                {
                    return 0;
                }
                float v11 = 0, v162 = 1;
                Vector3 edge = r.EdgePoint2 - r.EdgePoint1;
                if (edge == Vector3.Zero)
                {
                    return 0;
                }
                float yTop = pos.Y + maxH, yBot = pos.Y + minH, yBotAdd = yBot + 0.5f;
                if (r.EdgePoint1.Y >= yBot)
                {
                    if (r.EdgePoint1.Y > yTop)
                    {
                        if (edge.Y == 0)
                        {
                            return 0;
                        }
                        v11 = (yTop - r.EdgePoint1.Y) / edge.Y;
                    }
                }
                else if (edge.Y != 0)
                {
                    v11 = (yBot - r.EdgePoint1.Y) / edge.Y;
                }
                else
                {
                    if (r.EdgePoint1.Y <= yBotAdd)
                    {
                        return 0;
                    }
                    float bx = pos.X - r.EdgePoint1.X, bz = pos.Z - r.EdgePoint1.Z;
                    float div = Math.Clamp((bx * edge.X + bz * edge.Z) / (edge.X * edge.X + edge.Z * edge.Z), 0, 1);
                    var between = new Vector3(pos.X - r.EdgePoint1.X + edge.X * div, yBotAdd - r.EdgePoint1.Y,
                        pos.Z - r.EdgePoint1.Z + edge.Z * div);
                    float magSqr = between.LengthSquared;
                    if (magSqr >= 0.25f)
                    {
                        return 0;
                    }
                    float mag = MathF.Sqrt(magSqr);
                    normal = between / mag;
                    return 0.5f - mag;
                }
                if (r.EdgePoint2.Y >= yBot)
                {
                    if (r.EdgePoint2.Y > yTop)
                    {
                        v162 = (yTop - r.EdgePoint1.Y) / edge.Y;
                    }
                }
                else
                {
                    v162 = (yBot - r.EdgePoint1.Y) / edge.Y;
                }
                if (MathF.Abs(v11 - v162) < 1 / 4096f)
                {
                    return 0;
                }
                var b2 = new Vector3(pos.X - r.EdgePoint1.X, yTop - r.EdgePoint1.Y, pos.Z - r.EdgePoint1.Z);
                float d = Vector3.Dot(b2, edge) / Vector3.Dot(edge, edge);
                if (d >= v11)
                {
                    v11 = d <= v162 ? d : v162;
                }
                float by = r.EdgePoint1.Y + edge.Y * v11;
                if (by > yTop + Fixed.ToFloat(2) || by < yBot - Fixed.ToFloat(2))
                {
                    return 0;
                }
                if (by <= yBotAdd)
                {
                    var between = new Vector3(pos.X - (r.EdgePoint1.X + edge.X * v11), yBotAdd - by, pos.Z - (r.EdgePoint1.Z + edge.Z * v11));
                    float magSqr = between.LengthSquared;
                    if (magSqr >= 0.25f)
                    {
                        return 0;
                    }
                    float mag = MathF.Sqrt(magSqr);
                    normal = between / mag;
                    return 0.5f - mag;
                }
                float ex = pos.X - (r.EdgePoint1.X + edge.X * v11), ez = pos.Z - (r.EdgePoint1.Z + edge.Z * v11);
                float v31 = ex * ex + ez * ez;
                if (v31 >= radius * radius)
                {
                    return 0;
                }
                float v32 = MathF.Sqrt(v31);
                normal = new Vector3(ex / v32, 0, ez / v32);
                top = by > pos.Y;
                return radius - v32;
            }

            // her body's sweep sphere (the room itself is looked up per step, from the collision grid as the game's own sweep
            // does: a room gathered for the whole throw cost 8.7 ms a plan on PC)
            private void RideRoom(Vector3 from, Vector3 to)
            {
                float min = Fixed.ToFloat(_player.Values.MinPickupHeight), max = Fixed.ToFloat(_player.Values.MaxPickupHeight);
                _rideMid = (min + max) / 2;
                _rideRadius = (max - min) / 2;
            }
        }
    }
}
