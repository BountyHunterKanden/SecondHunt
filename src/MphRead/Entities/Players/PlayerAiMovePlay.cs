using System.Collections.Generic;
using MphRead.Formats;
using OpenTK.Mathematics;

namespace MphRead.Entities
{
    // recomp (HostBotMovePlay, MatchSettings.BotMovePlay; replays before format 107 play without it): bot move solver step 2
    // (docs/BOT_MOVE_SOLVER.md). On an arena with a generated graph (ArenaNav: Echoes, Prime 1, First Hunt rooms) the move
    // solver has tried every link with the real player physics and stored the move that got across (arena.json NavMoves).
    // While a bot follows a link it already chose, this plays that move back: when to jump, a second press at the top, a
    // run-up, letting go of the stick on the node, a wait for a lift. Nothing else changes: its route, targets, aim and
    // fights are vanilla's, and its stick is the travel driver's own (the moves only time the jump button, stop the stick or
    // step it back). Links the solver walked, or found no move for, play as before. Backstop on the stuck fix's clock, in
    // place of its climbs: step aside, replay the move, the next-best stored move, then the node is marked bad for 5 s and
    // she replans (marked, never dropped: it is hers again after).
    public partial class PlayerEntity
    {
        public static bool HostBotMovePlay { get; set; }
        // a stored walk off a ledge keeps the stick at the node through the fall (MovePlayTick, 12-05); off: as
        // before (Tools -botprobe moveair=off)
        public static bool HostBotMoveAirSteer { get; set; } = true;
        // a stored run-up's jump waits until she runs forward along the link (MovePlayTick, 12-05); off: as before
        // (Tools -botprobe moverunfwd=off)
        public static bool HostBotMoveRunFwd { get; set; } = true;
        // on a link the kind trigger leads (kind 1/2), a stored ledge jump takes over at the edge: on the ground with no floor
        // ahead (MovePlayEdge, 12-05); off: as before (Tools -botprobe moveedge=off)
        public static bool HostBotMoveEdge { get; set; } = true;
        // this room's stored moves: (from node id, to node id) -> (best, next-best) menu index (BotMoveNone: none). null = none
        public static IReadOnlyDictionary<(int, int), (byte Best, byte Next)>? HostNavMoves { get; set; }
        // moves begun, jumps pressed, second presses, run-ups, coasts, waits, asides, replays, next-best, marks since the start
        // (Tools -botprobe prints them)
        public static readonly int[] HostMovePlayCounts = new int[10];

        public const byte BotMoveNone = 255;

        // The solver's menu, cheapest first (Tools BotProbeLinkSolve.cs tries it in this order). arena.json stores the index:
        // append only, never reorder or remove. Jump: 0 none, 1 at the ledge (no floor ahead), 2 at a point along the link
        // (JumpAt, 0 = at its start), 3 at the ledge else at the link's start (after a run-up), 4 stopped against a face
        // (no ground made for MoveStallFrames steps with the stick held). Still: the stick let go while she rises below
        // the link's end height, then held at it (the stuck fix's climb, BotClimb: pressing into a face under a lip takes
        // the second jump's rise away, Monitor Station 32->41, 12-05)
        public sealed record BotMove(string Name, string Param, bool Alt = false, float RunUp = 0, int Jump = 0,
            float JumpAt = 0, bool Climb = false, int Wait = 0, bool Coast = false, bool Boost = false, int Hold = 8,
            bool Echoes = false, bool Late = false, bool Still = false)
        {
            public override string ToString() => $"{Name}/{Param}";
        }

        public static readonly BotMove[] BotMoveMenu =
        {
            new("walk", "-"),
            new("coast", "-", Coast: true),
            new("ledgejump", "-", Jump: 1),
            new("jump", "0", Jump: 2, JumpAt: 0),
            new("jump", "0.3", Jump: 2, JumpAt: 0.3f),
            new("jump", "0.6", Jump: 2, JumpAt: 0.6f),
            new("runup", "1", RunUp: 1, Jump: 3),
            new("runup", "2", RunUp: 2, Jump: 3),
            new("runup", "3", RunUp: 3, Jump: 3),
            new("climb", "ledge", Jump: 1, Climb: true),
            new("climb", "0", Jump: 2, JumpAt: 0, Climb: true),
            new("roll", "-", Alt: true),
            new("roll", "boost", Alt: true, Boost: true),
            new("wait", "1", Wait: 1), new("wait", "2", Wait: 2), new("wait", "3", Wait: 3), new("wait", "4", Wait: 4),
            new("wait", "5", Wait: 5), new("wait", "6", Wait: 6), new("wait", "7", Wait: 7), new("wait", "8", Wait: 8),
            new("waitjump", "2", Wait: 2, Jump: 1), new("waitjump", "4", Wait: 4, Jump: 1), new("waitjump", "6", Wait: 6, Jump: 1),
            // Echoes arenas only (HostEchoesMoves): "climb" above is already the double jump there (second press at the top)
            new("double", "runup2", RunUp: 2, Jump: 3, Climb: true, Echoes: true),
            new("double", "0.6", Jump: 2, JumpAt: 0.6f, Climb: true, Echoes: true),
            new("gboost", "0", Jump: 2, JumpAt: 0, Climb: true, Hold: 90, Echoes: true),
            new("gboost", "ledge", Jump: 1, Climb: true, Hold: 90, Echoes: true),
            // a long jump: the second press late, falling back past the take-off height
            new("long", "ledge", Jump: 1, Climb: true, Late: true, Echoes: true),
            new("long", "runup2", RunUp: 2, Jump: 3, Climb: true, Late: true, Echoes: true),
            // straight up off the face, then over the lip (12-05)
            new("still", "wall", Jump: 4, Climb: true, Still: true),
            new("still", "0", Jump: 2, JumpAt: 0, Climb: true, Still: true),
        };
        public const int MoveStallFrames = 6, MoveStallAfter = 12;
        public const float MoveStallStep = 0.02f;

        public static int BotMoveIndex(string name, string param)
        {
            for (int i = 0; i < BotMoveMenu.Length; i++)
            {
                if (BotMoveMenu[i].Name == name && BotMoveMenu[i].Param == param) return i;
            }
            return BotMoveNone;
        }

        public partial class PlayerAiData
        {
            private const int MoveRungFrames = 20 * 2; // the backstop's step (MPH's stuck fix cadence) // todo: FPS stuff
            private const int MoveRunUpFrames = 60 * 2; // the most a run-up backs off for // todo: FPS stuff

            // on for this room: the switch and a stored table
            private bool MovePlayOn => HostBotUnstick && HostBotMovePlay && HostNavMoves != null;

            private BotMove? _mpMove = null; // the move playing on this link (null: none, or played as before)
            private byte _mpNext = BotMoveNone; // its next-best
            private int _mpFrame = 0; // steps since the link began
            private int _mpWait = 0; // steps waited at the link's start
            private int _mpBack = 0; // run-up: steps backing off (0 = not yet, -1 = done)
            private int _mpJump = -1; // the step the first press began (-1 = not yet)
            private int _mpSecond = -1; // the step the second press began
            private float _mpTakeOff = 0;
            private bool _mpAir = false; // off the ground since the jump
            private bool _mpDone = false; // jumped and landed: the move is spent on this link (the backstop can re-arm it)
            private bool _mpGround = true; // on the ground last step (the air steer's take-off)
            private bool _mpWalkOff = false; // off the ground without a jump: walked off a ledge (the air steer's only case)
            private int _mpRung = 0; // the backstop's next rung in this spot
            private int _mpStall = 0; // steps in a row on the ground with no ground made (Jump 4)
            private Vector3 _mpPrev;
            // the stored move leads the link: on a link the graph walks (kind 0), or once the backstop has taken over. On a
            // jump/double/gap/boost link the kind triggers go first, as with the switch off (they already cross most of
            // them; the stored move first broke 3 of Gyro's node-17 lip jumps, 12-03), and the stored move is the backstop
            private bool _mpLead = false;

            // a new link (BotLinkTick): its stored move, or none. true = a stored move plays it (the kind triggers stand down)
            private bool MovePlayBegin()
            {
                _mpMove = null;
                _mpNext = BotMoveNone;
                _mpLead = false;
                MovePlayArm();
                _mpRung = 0;
                if (!MovePlayOn || _navFrom == null || _node40 == null
                    || !HostNavMoves!.TryGetValue((_navFrom.Id, _node40.Id), out (byte Best, byte Next) m) || m.Best >= BotMoveMenu.Length)
                {
                    return false;
                }
                BotMove move = BotMoveMenu[m.Best];
                if (move.Echoes && !HostEchoesMoves)
                {
                    return false;
                }
                _mpMove = move;
                _mpNext = m.Next;
                _mpLead = _navKind is 0 or NavKindBridge; // a cooked bridge is played by its proven move (12-07 [bot-cook-ship])
                HostMovePlayCounts[0]++;
                return true;
            }

            private void MovePlayArm()
            {
                _mpFrame = 0;
                _mpWait = 0;
                _mpBack = 0;
                _mpJump = -1;
                _mpSecond = -1;
                _mpAir = false;
                _mpDone = false;
                _mpStall = 0;
                _mpGround = true;
                _mpWalkOff = false;
            }

            // a link with a stored entry (walked links too): the backstop's rungs are the move's
            private bool MovePlayHas => MovePlayOn && _navFrom != null && _node40 != null && HostNavMoves!.ContainsKey((_navFrom.Id, _node40.Id));

            // the backstop is the move's (its rungs, then marked): only a stored jump or run-up. Walked links and links nothing
            // crossed keep the stuck fix as it was (the rungs on every link doubled Gyro's give-ups in matches, 12-03)
            private bool MovePlayBackstop => MovePlayHas && _mpMove is { } m && (m.Jump > 0 || m.RunUp > 0);

            // the stored move plays the link (the kind triggers stand down)
            private bool MovePlayLeads => _mpLead && MovePlayHas;

            // (HostBotMoveEdge) a jump-up link (kind 1/2) the kind trigger leads, with a stored ledge jump: at the edge (on the
            // ground, no floor ahead) the stored move takes over and jumps there. The kind trigger jumps only near the node
            // (BotLinkTick), so where a drop or a pit comes first she walked off it: Spire's 179->178 on Monitor Station (2.4 m
            // down over lava), Phendrana Shorelines' pool exits (a pit before the ledge), 12-05
            private bool MovePlayEdge()
            {
                if (!HostBotMoveEdge || _mpLead || _navKind is not (1 or 2) || _mpMove is not { Jump: 1, Wait: 0, Alt: false }
                    || !MovePlayHas || _node40 == null || _player.IsAltForm || _player.IsMorphing || !UnstickGrounded)
                {
                    return false;
                }
                Vector2 toNode = (_node40.Position - _player.Position).Xz;
                if (toNode.LengthSquared < 0.09f || MoveFloorAhead(toNode.Normalized()))
                {
                    return false;
                }
                _mpLead = true;
                return true;
            }

            // every AI step on a stored link (BotLinkTick)
            private void MovePlayTick()
            {
                BotMove? mv = _mpMove;
                if (mv == null || _navFrom == null || _node40 == null || _player.Health == 0 || _player.IsMorphing)
                {
                    return;
                }
                if (_edgeAside > 0)
                {
                    BotEdgeAside(); // the backstop's step aside (PlayerAiEdgeJump.cs), its own steps
                    return;
                }
                if (_player.IsAltForm || mv.Alt)
                {
                    return; // rolls: the travel driver's own (the solver's roll is a plain roll along the link)
                }
                int f = _mpFrame++;
                bool grounded = UnstickGrounded;
                // (HostBotMoveAirSteer) how she left the ground: rising at under half a jump's speed is a walk off a ledge.
                // Her own hops (at an item over the node, in a fight) are vanilla's and keep vanilla's stick
                if (grounded)
                {
                    _mpWalkOff = false;
                }
                else if (_mpGround)
                {
                    _mpWalkOff = _player.Speed.Y < Fixed.ToFloat(_player.Values.JumpSpeed) / 2;
                }
                _mpGround = grounded;
                Vector3 from = _navFrom.Position, to = _node40.Position;
                Vector2 link = (to - from).Xz;
                float len = link.Length;
                Vector2 d = len > 0.1f ? link / len : Vector2.UnitX;
                Vector2 toNode = (to - _player.Position).Xz;
                Vector2 dir = toNode.LengthSquared > 0.09f ? toNode.Normalized() : d;
                float along = len < 0.01f ? 1 : Vector2.Dot((_player.Position - from).Xz, d) / len;
                if (_mpJump >= 0)
                {
                    // the jump: held, then the second press once she stops rising (a late one: once back below the take-off)
                    int since = f - _mpJump;
                    if (since < 8)
                    {
                        _buttons.L.IsDown = true;
                    }
                    if (!grounded)
                    {
                        _mpAir = true;
                    }
                    if (mv.Climb && _mpSecond < 0 && since > 16 && _player.Speed.Y < 0.05f && (!mv.Late || _player.Position.Y < _mpTakeOff))
                    {
                        _mpSecond = f;
                        HostMovePlayCounts[2]++;
                    }
                    if (_mpSecond >= 0 && f - _mpSecond < mv.Hold)
                    {
                        _buttons.L.IsDown = true;
                    }
                    _unstickFrames = 0; // (in the move's flight: not stuck)
                    if (mv.Still && !grounded && _player.Position.Y < to.Y)
                    {
                        MoveStickOff(); // (straight up, off the face, until she is as high as the link's end)
                    }
                    else if (!grounded && toNode.LengthSquared > 0.3f * 0.3f)
                    {
                        // the stick held at the node through the flight, as the solver's player does: the travel driver lets go
                        // once she is over the node's spot, and a jump up a step then hangs at the lip and drops back (Gyro
                        // 35->17, 12-03). Her own move buttons (not a set speed: that pins her on the lip)
                        MoveStickAt(toNode.Normalized());
                    }
                    if (_mpAir && grounded && since > 8)
                    {
                        _mpJump = -1;
                        _mpDone = true;
                    }
                    else if (since > 240 * 2) // todo: FPS stuff
                    {
                        _mpJump = -1;
                        _mpDone = true;
                    }
                    return;
                }
                if (_mpDone || !grounded)
                {
                    if (mv.Coast && toNode.Length < 1.0f)
                    {
                        MoveStickOff();
                    }
                    else if (HostBotMoveAirSteer && !grounded && _mpWalkOff && !_mpDone && mv.Jump == 0 && toNode.LengthSquared > 0.3f * 0.3f)
                    {
                        // (only a walk off: on every hop it held the stick at the node, so a bot at the route's end hopping
                        // at an item off its node was pulled back to the node each time: Spires node 52's HealthMedium,
                        // Sidehopper nodes 91/110's missiles, 12-06 [bot-match-gate])
                        // (HostBotMoveAirSteer) off a ledge on a walked link: the stick held at the node through the fall, as the
                        // solver's player does every step (BotMoveSolver TryCore). The travel driver lets go over the node's
                        // spot, and her run carried her past a narrow ledge: Phendrana Shorelines' 4 drops of 7.8 m to the 4.6
                        // ledges, Monitor Station 491->502 (12.7 m, stuck 30 s), 12-05
                        MoveStickAt(toNode.Normalized());
                    }
                    return;
                }
                // a wait at the link's start (a lift or a moving floor coming round): stick off, then the move
                if (mv.Wait > 0 && _mpWait < mv.Wait * 60 && (along < 0.25f || (_player.Position - from).Xz.LengthSquared < 1.5f * 1.5f))
                {
                    if (_mpWait++ == 0)
                    {
                        HostMovePlayCounts[5]++;
                    }
                    MoveStickOff();
                    _unstickFrames = 0;
                    return;
                }
                // a run-up: back off along the link from its start, then the travel driver runs her at it
                if (mv.RunUp > 0 && _mpBack >= 0 && (_mpBack > 0 || along < 0.3f && (_player.Position - from).Xz.LengthSquared < 2.5f * 2.5f))
                {
                    if (_mpBack++ == 0)
                    {
                        HostMovePlayCounts[3]++;
                    }
                    if (along * len > -mv.RunUp && _mpBack < MoveRunUpFrames && EdgeFloor(-d, 0.7f, _player.Position.Y - 1.2f))
                    {
                        BotEdgeSteer(-d * 2);  // (0.2 a step: a quick back-off)
                        _unstickFrames = 0;
                        return;
                    }
                    _mpBack = -1;
                }
                if (mv.Jump == 0)
                {
                    if (mv.Coast && toNode.Length < 1.0f)
                    {
                        MoveStickOff();
                    }
                    return;
                }
                _mpStall = (_player.Position - _mpPrev).Xz.LengthSquared < MoveStallStep * MoveStallStep ? _mpStall + 1 : 0;
                _mpPrev = _player.Position;
                bool ledge = mv.Jump != 4 && !MoveFloorAhead(dir);
                bool go = mv.Jump switch
                {
                    1 => ledge,
                    2 => along >= mv.JumpAt,
                    // (HostBotMoveRunFwd: after a run-up, only once she runs forward along the link. A back-off cut short (no
                    // floor behind the node) pressed the jump while she still slid back: Monitor Station 287->285 jumped off the
                    // node's back edge to the floor 5 m down, stuck 30 s (Kanden, Sylux), 12-05. The solver starts its
                    // run-up at rest at the run-up's start and runs forward)
                    3 => (mv.RunUp <= 0 || _mpBack < 0) && (ledge || along >= 0)
                        && (mv.RunUp <= 0 || !HostBotMoveRunFwd || Vector2.Dot(_player.Speed.Xz, d) > 0.05f),
                    4 => f >= MoveStallAfter && _mpStall >= MoveStallFrames,
                    _ => false,
                };
                // (a jump up a ledge whose node is in reach already: the travel driver's own; HostBotNoJumpAt as every jump)
                if (go && HostBotNoJumpAt?.Invoke(_player) != true)
                {
                    _mpJump = f;
                    _mpAir = false;
                    _mpTakeOff = _player.Position.Y;
                    _buttons.L.IsDown = true;
                    _unstickFrames = 0;
                    HostMovePlayCounts[1]++;
                }
            }

            // the solver's ledge test: floor within 1.2 under a spot 0.7 ahead
            private bool MoveFloorAhead(Vector2 dir)
            {
                var result = new CollisionResult();
                Vector3 ahead = _player.Position + new Vector3(dir.X, 0, dir.Y) * 0.7f;
                return CollisionDetection.CheckBetweenPoints(ahead.AddY(0.5f), ahead.AddY(-1.2f), TestFlags.Players, _scene, ref result);
            }

            // the d-pad pressed toward dir (flat, normalized), as she faces: up/down for its forward part, right/left for its
            // side part, eight ways as vanilla's buttons go (X up, B down, A right, Y left: PlayerAi ProcessInput)
            private void MoveStickAt(Vector2 dir)
            {
                MoveStickOff();
                Vector2 face = _player.FacingVector.Xz;
                if (face.LengthSquared < 0.0001f)
                {
                    return;
                }
                face = face.Normalized();
                float forward = Vector2.Dot(dir, face);
                float right = Vector2.Dot(dir, new Vector2(-face.Y, face.X)); // (-_gunVec2: PlayerInput MoveRightLeft)
                const float press = 0.38f; // (past 22.5 degrees off an axis: the diagonal)
                _buttons.X.IsDown = forward > press;
                _buttons.B.IsDown = forward < -press;
                _buttons.A.IsDown = right > press;
                _buttons.Y.IsDown = right < -press;
            }

            private void MoveStickOff()
            {
                _buttons.A.IsDown = false;
                _buttons.B.IsDown = false;
                _buttons.X.IsDown = false;
                _buttons.Y.IsDown = false;
            }

            // the backstop's step on the stuck fix's clock (BotUnstickTick), in place of its climbs: step aside, replay the
            // move (re-armed from here), the next-best stored move; with no jump to replay, the stuck fix's own climb. Then
            // BotUnstick's give-up marks the node (EdgeMarkBad) instead of dropping it
            private void BotMoveRung()
            {
                int rung = _mpRung++;
                _mpLead = true; // (from here the backstop's)
                if (rung == 0)
                {
                    _edgeAside = 1;
                    HostMovePlayCounts[6]++;
                    BotEdgeAside();
                    return;
                }
                if (rung == 1 && _mpMove is { Jump: > 0 })
                {
                    MovePlayArm();
                    HostMovePlayCounts[7]++;
                    return;
                }
                if (rung == 2 && _mpNext < BotMoveMenu.Length && !(BotMoveMenu[_mpNext].Echoes && !HostEchoesMoves)
                    && BotMoveMenu[_mpNext].Jump > 0)
                {
                    _mpMove = BotMoveMenu[_mpNext];
                    _mpNext = BotMoveNone;
                    MovePlayArm();
                    HostMovePlayCounts[8]++;
                    return;
                }
                if (rung <= 2 && !LiftGuardBlocks())
                {
                    _unstickClimbs++;
                    _unstickClimb = 1;
                    HostUnstickCounts[1]++;
                    BotClimb();
                }
            }

            private bool MoveRungsDone => _mpRung >= 3 && _edgeAside == 0;

            private void MoveSpotReset()
            {
                _mpRung = 0;
                _edgeAside = 0;
            }
        }
    }
}
