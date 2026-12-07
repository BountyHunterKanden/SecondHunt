using System;
using MphRead.Formats;
using OpenTK.Mathematics;

namespace MphRead.Entities
{
    public partial class PlayerEntity
    {
        // recomp: a jump pad's throw carries a bot up to the ledge it's for (owner report 2026-11-10, Oubliette: "some bots
        // struggle taking the pads"; 37 of 924 route rides came down short in 20 x 300 s). Three things cut the throw:
        //  - a jump pressed while the throw still rises faster than a jump would: the jump sets her upward speed, so it cuts
        //    the rise (pad 145: 0.58 to 0.26, a peak of 14.8 for the ledge at 18.2; she fell back on the pad). No AI jump
        //    while thrown up past a jump's speed; the pad-launch jump (PlayerAiEdgeJump.cs) presses only coming down
        //  - steering at her node over the ledge while the ledge's face is still in front of her: she runs into its face or
        //    lip and loses the rise (pad 145's 18.2 ledge, pad 133's 33.9 one). No stick while rising with a wall a step
        //    ahead toward her node; she steers once she's over it
        //  - the pad throwing her from just outside its node's reach: the node never counted as reached in the air, so she
        //    steered back at the pad the whole throw (PadThrowReached)
        // Off = before (MatchSettings.BotPadThrow; replays before format 97 play without it)
        public static bool HostBotPadThrow { get; set; }
        // the pad-throw guard since the start: jumps dropped, steps of steering held (Tools -botprobe prints them)
        public static readonly int[] HostPadThrowCounts = new int[2];

        public partial class PlayerAiData
        {
            // every AI step, after everything that presses her buttons (Process)
            private void PadThrowGuard()
            {
                if (HostBotPadThrow && !_player.Flags1.TestFlag(PlayerFlags1.UsedJumpPad) && _player.Health > 0)
                {
                    PadAltApproach();
                    _padAltLogged = false;
                }
                else if (HostBotPadThrow && _player.IsAltForm && _player.Health > 0)
                {
                    // thrown as a ball by her route's pad: out of it on the way up, onto the biped's arc and the ride's plan
                    // (Trace onto pad 137 as a ball from too near to unmorph first: the ball's throw topped out at 15.0-15.6,
                    // under ledge 125's 17.4)
                    if (!_padAltLogged)
                    {
                        _padAltLogged = true;
                        RideStart();
                        _padAltRoute = _rideTarget != null;
                        HostPadRideLog?.Invoke(_player, $"thrown in alt at {_player.Position} n40 {_node40?.Id} n44 {_node44?.Id} "
                            + $"routepad {_padAltPad?.Position} wait {_padAltWait} route {_padAltRoute}");
                    }
                    // (at the top of the ball's throw, not on the way up: out of it while rising she keeps the alt forms' 3x
                    // gravity until she stops (AltFormGravity) and loses the alt throw's longer lock, so Kanden out of the ball
                    // at pad 133's launch topped out at 31.8, under ledge 121's 32.8, where the ball's own throw tops 34.5)
                    // and the stick let go on the way up: the ball on the pad's own line (Kanden at pad 145, the fight's stick
                    // drifting the ball 1.7 across in the rise, met the ledge's underside at 17.7 with vy 0.51 left)
                    if (_padAltRoute && _player.Speed.Y > 0.01f)
                    {
                        _buttons.X.IsDown = false;
                        _buttons.B.IsDown = false;
                        _buttons.A.IsDown = false;
                        _buttons.Y.IsDown = false;
                        _buttons.Up.IsDown = false; // (the rolling forms' own steering)
                        _buttons.Down.IsDown = false;
                        _buttons.Left.IsDown = false;
                        _buttons.Right.IsDown = false;
                    }
                    if (_padAltRoute && _player.Speed.Y <= 0.01f && !_player.IsMorphing && !_player.Flags1.TestFlag(PlayerFlags1.NoUnmorph))
                    {
                        _touchButtons.Morph.IsDown = false;
                        CheckUnmorph();
                    }
                }
                if (!HostBotPadThrow || !_player.Flags1.TestFlag(PlayerFlags1.UsedJumpPad) || _player.IsAltForm
                    || _player.IsMorphing || _player.Health == 0)
                {
                    return;
                }
                // no morphing in a throw (the fight's morph at the top dropped Spire short of pad 144's ledge as a ball)
                _touchButtons.Morph.IsDown = false;
                float jump = _player.IsPrimeHunter ? 0.35f : Fixed.ToFloat(_player.Values.JumpSpeed); // as PlayerInput's jump
                if (_buttons.L.IsDown && _player.Speed.Y > jump)
                {
                    _buttons.L.IsDown = false;
                    HostPadThrowCounts[0]++;
                }
                // at the throw's top by its aerial node: on to the route's next node, fighting or not (the arrival check is the
                // nav leaf's, and a fight's leaf never makes it: pad 144, Trace at 30.2 over node 151 strafed at it until she
                // fell past it under the 126 ledge)
                if (_node40 != null && _node3C != null && _node40 != _node3C && PadThrowAtTop(_node40))
                {
                    _node48 = _node44 = _node40;
                    _field4C[0] = _node40 = Func213A1A8();
                }
                // on the way up past an aerial node straight over her (the throw's own top) once she's over the floor of the
                // ledge after it: on to the ledge now, while the throw still rises, not from the top (any lower and steering
                // for the ledge runs her into its face: pad 144 -> 126 topped out at 26.3-27.1 against 29.4-30.2)
                if (_node40 != null && _node3C != null && _node40 != _node3C && _node40.NodeType == NodeType.Aerial
                    && _player.Speed.Y > 0 && (_node40.Position - _player.Position).Xz.LengthSquared < 1.5f * 1.5f)
                {
                    NodeData3? next = Func213A1A8();
                    if (next != null && next != _node40 && next.NodeType != NodeType.Aerial && next.Position.Y < _player.Position.Y - 0.5f)
                    {
                        _node48 = _node44 = _node40;
                        _field4C[0] = _node40 = next;
                    }
                }
                // a route's ride: the stick and the jump that land her on the ledge, planned on the throw's own arc (below)
                if (PadRide())
                {
                    return;
                }
                if (_node40 == null || _player.Speed.Y <= 0 || _node40.Position.Y < _player.Position.Y - 0.5f)
                {
                    return;
                }
                // no morphing on the way up: the throw's rise is cut in alt form (pad 147: 25.4 as Triskelion, 27.6 on foot)
                if (_touchButtons.Morph.IsDown && !_player.IsAltForm)
                {
                    _touchButtons.Morph.IsDown = false;
                    HostPadThrowCounts[0]++;
                }
                Vector2 to = (_node40.Position - _player.Position).Xz;
                // and her stick at her node, not a fight's strafe: that takes her off the throw's line into the rim of the
                // hole it throws her up through (pad 133 -> node 121: strafing away from the ledge, the rise stopped at 31.3
                // under the 32.8 ledge), or keeps her over the pad (133 -> 14: tops at 34.4, seven across from the ledge)
                // (under the ledge she lets go: steering at it from below runs her into the rim; over it, at it)
                if (to.LengthSquared >= 0.5f * 0.5f && PadThrowOffLine(to.Normalized()))
                {
                    if (_node40.NodeType != NodeType.Aerial && _player.Position.Y > _node40.Position.Y + 0.5f)
                    {
                        PadThrowSteer(to.Normalized());
                    }
                    else
                    {
                        _buttons.X.IsDown = false;
                        _buttons.B.IsDown = false;
                        _buttons.Y.IsDown = false;
                        _buttons.A.IsDown = false;
                    }
                    HostPadThrowCounts[1]++;
                }
                // an aerial node about straight over her is the throw's own top: the pad carries her there, and steering at it
                // only drifts her into what's beside the shaft (pad 145 -> node 149: an overhang leaning in from one side
                // stopped the rise at 14.5 of 18.4). She steers once she's past the top, for the route's next node
                bool overhead = _node40.NodeType == NodeType.Aerial && to.LengthSquared < 1.5f * 1.5f;
                if (overhead || to.LengthSquared >= 0.5f * 0.5f && PadThrowWallAhead(to.Normalized()))
                {
                    _buttons.X.IsDown = false;
                    _buttons.B.IsDown = false;
                    _buttons.Y.IsDown = false;
                    _buttons.A.IsDown = false;
                    HostPadThrowCounts[1]++;
                }
            }

            // on her way to a route's pad as a ball: on foot before it throws her. A pad throws the alt forms lower (pad 147: 25.4
            // as Triskelion, the 27.4 ledge; 137 -> 125 tops 15.8-17.1 of 17.4) and the throw's ride is planned on foot
            // (PlayerAiPadRide.cs). Short of the pad she stops and unmorphs, and doesn't morph again until it has thrown her.
            // Never more than PadAltWaitMax frames a pad (a ceiling too low to stand under: she rides as she is)
            private int _padAltWait;
            private bool _padAltLogged, _padAltRoute;
            private JumpPadEntity? _padAltPad;
            private const int PadAltWaitMax = 40 * 2; // todo: FPS stuff

            private void PadAltApproach()
            {
                // (the route's node on it, or just left for the aerial node over it: pad 137's, reached as a ball short of it)
                JumpPadEntity? pad = _node40 == null ? null : RoutePad(_node40);
                if (pad == null && _node40?.NodeType == NodeType.Aerial && _node44 != null)
                {
                    pad = RoutePad(_node44);
                }
                if (pad != _padAltPad)
                {
                    _padAltPad = pad;
                    _padAltWait = 0;
                }
                if (pad == null)
                {
                    return;
                }
                float d = (pad.Position - _player.Position).Xz.Length;
                if (d > 4.5f || MathF.Abs(pad.Position.Y - _player.Position.Y) > 2.5f)
                {
                    return;
                }
                if (!_player.IsAltForm && !_player.IsMorphing)
                {
                    _touchButtons.Morph.IsDown = false; // (on foot to the pad)
                    // and onto it: the AI wanting the ball holds no stick on foot until it has it (Trace stood a unit short
                    // of pad 145, her node counted reached, waiting to morph)
                    if (!_buttons.X.IsDown && !_buttons.B.IsDown && !_buttons.A.IsDown && !_buttons.Y.IsDown && d > 0.3f)
                    {
                        (int f, int sd) = RideCombo((pad.Position.Xz - _player.Position.Xz).Normalized());
                        _buttons.X.IsDown = f > 0;
                        _buttons.B.IsDown = f < 0;
                        _buttons.A.IsDown = sd > 0;
                        _buttons.Y.IsDown = sd < 0;
                    }
                    return;
                }
                if (d < 2.2f || _padAltWait >= PadAltWaitMax || _player.Flags1.TestFlag(PlayerFlags1.NoUnmorph))
                {
                    return; // (on it already, or can't stand up here: as she is)
                }
                if (_padAltWait == 0 || _padAltWait == PadAltWaitMax - 1)
                {
                    HostPadRideLog?.Invoke(_player, $"alt approach d {d:0.0} speed {_player.Speed.Xz.Length:0.00} wait {_padAltWait}");
                }
                _padAltWait++;
                _buttons.X.IsDown = false;
                _buttons.B.IsDown = false;
                _buttons.Y.IsDown = false;
                _buttons.A.IsDown = false;
                _touchButtons.Morph.IsDown = false;
                if (!_player.IsMorphing)
                {
                    CheckUnmorph(); // (the AI's own unmorph press)
                }
            }

            // the jump pad on a route node (the graph's node on it, within 2.5 across and 2 up or down)
            private JumpPadEntity? RoutePad(NodeData3 node)
            {
                foreach (JumpPadEntity jp in _scene.GetJumpPadEntities())
                {
                    if (jp.ClosestNode == node || (jp.Position - node.Position).Xz.LengthSquared < 2.5f * 2.5f
                        && MathF.Abs(jp.Position.Y - node.Position.Y) < 2)
                    {
                        return jp;
                    }
                }
                return null;
            }

            // thrown by the pad on her node: she's reached it, on to the route's next node. The pad can throw her from just
            // outside the node's reach, and past the throw's first frames a pad's node never counts as reached (IsNodeInRange),
            // so she kept steering at the pad's spot the whole throw and came down on it again (pad 145, 11-16)
            private bool PadThrowReached(NodeData3 node)
            {
                if (!HostBotPadThrow || !_player.Flags1.TestFlag(PlayerFlags1.UsedJumpPad) || _player.Health == 0)
                {
                    return false;
                }
                float across = (node.Position - _player.Position).Xz.LengthSquared;
                if (across < 3 * 3 && IsJumpPadNode(node))
                {
                    return true;
                }
                // an aerial node on the throw, at the throw's top: the pad has taken her as close as it will, on to the floor
                // the route lands on (pad 144 -> node 151: the top at 26.8, 1.4 under the node and a step short of it, so she
                // steered back at it, away from her landing at node 126 two steps on, and fell back to the pad)
                return PadThrowAtTop(node);
            }

            private bool PadThrowAtTop(NodeData3 node)
            {
                return node.NodeType == NodeType.Aerial && _player.Speed.Y < 0.1f
                    && (node.Position - _player.Position).Xz.LengthSquared < 2.5f * 2.5f
                    && MathF.Abs(node.Position.Y - _player.Position.Y) < 3;
            }

            // the stick she holds moves her away from her node's way (more than 60 degrees off it)
            private bool PadThrowOffLine(Vector2 dir)
            {
                Vector2 face = _player._facingVector.Xz;
                if (face.LengthSquared < 0.0001f)
                {
                    return false;
                }
                face.Normalize();
                Vector2 right = new Vector2(-face.Y, face.X);
                Vector2 move = Vector2.Zero;
                if (_buttons.X.IsDown) move += face;
                if (_buttons.B.IsDown) move -= face;
                if (_buttons.A.IsDown) move += right;
                if (_buttons.Y.IsDown) move -= right;
                return move.LengthSquared > 0.0001f && Vector2.Dot(move.Normalized(), dir) < 0.5f;
            }

            // the stick (of the eight ways the buttons give) closest to her node's way, facing as she is
            private void PadThrowSteer(Vector2 dir)
            {
                Vector2 face = _player._facingVector.Xz.Normalized();
                Vector2 right = new Vector2(-face.Y, face.X);
                float fwd = Vector2.Dot(dir, face), side = Vector2.Dot(dir, right);
                _buttons.X.IsDown = fwd > 0.38f;
                _buttons.B.IsDown = fwd < -0.38f;
                _buttons.A.IsDown = side > 0.38f;
                _buttons.Y.IsDown = side < -0.38f;
            }

            // a face that isn't a floor a step ahead toward her node, at her feet or her middle, or anything over her head
            private bool PadThrowWallAhead(Vector2 dir)
            {
                var result = new CollisionResult();
                Vector3 ahead = new Vector3(dir.X, 0, dir.Y) * 1.2f;
                foreach (float dy in (float[])[-0.45f, 0.2f])
                {
                    Vector3 from = _player.Position.AddY(dy);
                    if (CollisionDetection.CheckBetweenPoints(from, from + ahead, TestFlags.Players, _scene, ref result)
                        && result.Plane.Y < 0.5f)
                    {
                        return true;
                    }
                }
                // her head the next few steps of the rise, a little toward her node: the rim of the hole a pad throws her up
                // through (pad 133: steering at node 14 from the launch caught the rim, and the throw topped out at 33.1 of 34.6)
                Vector3 head = _player.Position.AddY(1);
                Vector3 rise = new Vector3(dir.X * 0.6f, _player.Speed.Y * 8, dir.Y * 0.6f);
                if (CollisionDetection.CheckBetweenPoints(head, head + rise, TestFlags.Players, _scene, ref result))
                {
                    return true;
                }
                // and where the drift she has carries her by an aerial node over her, the throw's top: a ceiling beside the
                // shaft (pad 144 -> node 151: steering at 151 from the launch drifted her 3 across, under an overhang that
                // stopped the rise at 26.1, under the 126 ledge)
                if (_node40!.NodeType != NodeType.Aerial || _node40.Position.Y < head.Y)
                {
                    return false;
                }
                Vector3 drift = new Vector3(_player.Speed.X * 12 + dir.X * 0.6f, 0, _player.Speed.Z * 12 + dir.Y * 0.6f);
                Vector3 top = head + drift;
                top.Y = _node40.Position.Y + 1;
                return CollisionDetection.CheckBetweenPoints(head, top, TestFlags.Players, _scene, ref result);
            }
        }
    }
}
