using MphRead.Formats;
using MphRead.Formats.Collision;
using OpenTK.Mathematics;

namespace MphRead.Entities
{
    // recomp (HostBotTunnelRoll, MatchSettings.BotTunnelRoll; replays before format 101 play without it): a bot rolling out
    // of a morph node toward a plain node stays rolled while a standing hunter wouldn't fit where it is or just ahead
    // (owner 2026-12-01: Head Shot 0:32, Sylux walked against a morph tunnel for 4.6 s). Vanilla picks the form from the
    // next node's type alone: Head Shot's tunnels have a morph node at one mouth and a plain node at the far end, so a bot
    // reaching the mouth node unmorphs there (headroom at the mouth), walks into the tunnel, falls back on its jump state and
    // re-routes seconds later; it gets through only when it reaches the mouth node far enough in that the roof blocks the
    // unmorph. The headroom test is the game's own (PlayerCollision's NoUnmorph sphere), here and 1.5 / 3 m along its way.
    public partial class PlayerEntity
    {
        public static bool HostBotTunnelRoll { get; set; }
        public static int HostTunnelRolls { get; set; } // dev count: steps it stayed rolled (BotProbe)

        public partial class PlayerAiData
        {
            private static readonly float[] _tunnelAhead = { 0, 1.5f, 3 };
            private readonly CollisionResult[] _tunnelResults = new CollisionResult[1];

            // (the node-following step, after vanilla's form pick) true: stay in alt form for now
            private bool TunnelRoll()
            {
                if (!HostBotTunnelRoll || !_player.IsAltForm || _player.GuardianNoAlt
                    || _node44 == null || _node44.NodeType != NodeType.AltForm || _node40 == null)
                {
                    return false;
                }
                Vector3 way = (_node40.Position - _player.Position).WithY(0);
                if (way.LengthSquared < 0.01f)
                {
                    return false;
                }
                way = way.Normalized();
                float radius = Fixed.ToFloat(_player.Values.BipedColRadius) - 0.15f;
                CollisionVolume altVolume = PlayerVolumes[(int)_player.Hunter, 2];
                float yOffset = Fixed.ToFloat(_player.Values.AltColYPos) + Fixed.ToFloat(_player.Values.MaxPickupHeight)
                    - Fixed.ToFloat(_player.Values.MinPickupHeight) - altVolume.SphereRadius - radius;
                float left = (_node40.Position - _player.Position).WithY(0).Length;
                foreach (float ahead in _tunnelAhead)
                {
                    if (ahead > left)
                    {
                        break;
                    }
                    Vector3 at = _player.Position + way * ahead;
                    if (CollisionDetection.CheckSphereBetweenPoints(at.AddY(radius), at.AddY(yOffset), radius, limit: 1,
                        includeOffset: false, TestFlags.Players, _scene, _tunnelResults) > 0)
                    {
                        HostTunnelRolls++;
                        return true;
                    }
                }
                return false;
            }
        }
    }
}
