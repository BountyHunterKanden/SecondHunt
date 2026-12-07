using System;
using MphRead.Entities;
using MphRecomp.Campaign;

namespace MphRead
{
    // 12-01: -botprobe's "hazard" line: stretches a bot stood on a floor that hurt it (lava, acid, Dark Water), per
    // arena and in total (BotHazard.Tracker, ReplayTest.Hazard.cs); hazard=on|off picks MatchSettings.BotHazardEscape
    internal static partial class BotProbe
    {
        private static bool? Hazard = null;
        private static bool? Tunnel = null;
        private static BotHazard.Tracker HazardTracker = new();
        private static int HazardSitsAll, HazardLongAll, HazardFramesAll;

        private static int _htSeat = -1;
        private static float _htFrom, _htTo;

        private static void HazardTraceArg(string v)
        {
            _htSeat = Int32.Parse(v.Split('@')[0]);
            _htFrom = Single.Parse(v.Split('@')[1].Split('-')[0]);
            _htTo = Single.Parse(v.Split('-')[1]);
        }

        private static void HazardTraceStep(CampaignHost host)
        {
            float t = host.Frame / 60f;
            if (host.Frame == 2 && Environment.GetEnvironmentVariable("MPH_HMAP") is string hm) // dev: floor map x0,z0,x1,z1 (1 m cells)
            {
                float[] b = Array.ConvertAll(hm.Split(','), float.Parse);
                var res = new MphRead.Formats.CollisionResult();
                float st = b.Length > 5 ? b[5] : 1;
                for (float z = b[1]; z <= b[3]; z += st)
                {
                    var line = new System.Text.StringBuilder($"{z,6:0} ");
                    for (float x = b[0]; x <= b[2]; x += st)
                    {
                        res = new MphRead.Formats.CollisionResult();
                        bool hit = MphRead.Formats.CollisionDetection.CheckBetweenPoints(new OpenTK.Mathematics.Vector3(x, b.Length > 4 ? b[4] : 40, z), new OpenTK.Mathematics.Vector3(x, 0, z),
                            MphRead.Formats.TestFlags.Players, host.Scene, ref res) && res.Plane.Y > 0.5f;
                        char c = !hit ? ' ' : res.Terrain == MphRead.Terrain.Lava ? '~' : (char)('0' + Math.Clamp((int)MathF.Round((res.Position.Y - 12.8f) * (st < 1 ? 4 : 1)), 0, 9));
                        if (hit && res.Position.Y - 12.8f > 9.5f) c = '+';
                        line.Append(c);
                    }
                    Console.WriteLine(line.ToString());
                }
                Console.WriteLine($"  hmap: x {b[0]}..{b[2]} left to right; digit = floor metres above 12.8, ~ lava, + 10 m or more");
            }
            if (host.Frame == 2 && Environment.GetEnvironmentVariable("MPH_HRAY") is string hr) // dev: floor hits down from y 17 at x,z;x,z
            {
                foreach (string xz in hr.Split(';'))
                {
                    float[] q = Array.ConvertAll(xz.Split(','), float.Parse);
                    var r = new MphRead.Formats.CollisionResult();
                    bool hit = MphRead.Formats.CollisionDetection.CheckBetweenPoints(new OpenTK.Mathematics.Vector3(q[0], 17, q[1]), new OpenTK.Mathematics.Vector3(q[0], 0, q[1]),
                        MphRead.Formats.TestFlags.Players, host.Scene, ref r);
                    Console.WriteLine($"  hray {q[0]},{q[1]}: {(hit ? $"y {r.Position.Y:0.00} n {r.Plane.X:0.00} {r.Plane.Y:0.00} {r.Plane.Z:0.00} {r.Terrain} {r.Flags}" : "none")}");
                }
            }
            if (host.Frame % 600 == 1) // (the moving platforms, if any: where they are)
            {
                foreach (EntityBase e in host.Scene.Entities)
                {
                    if (e is MphRecomp.Arenas.Prime1PlatformEntity pf)
                    {
                        Console.WriteLine($"  platform f{host.Frame} centre {MphRecomp.Arenas.Prime1Platform.V(pf.Spot.Center)} down {pf.Offset:0.00} moves {pf.Moves}");
                    }
                }
            }
            if (_htSeat >= 0 && t >= _htFrom && t <= _htTo)
            {
                PlayerEntity p = PlayerEntity.Players[_htSeat];
                Console.WriteLine(PlayerEntity.HostBotTraceLine(p, (int)host.Frame) + " | " + BotHazard.Detail(p, host) + " | " + p.AiData.HazardDebug);
            }
        }

        private static void HazardLine(string arena)
        {
            Console.WriteLine($"hazard: {arena}: sits {HazardTracker.Sits} (0.5 s+), long {HazardTracker.Long} (2 s+), frames {HazardTracker.Frames}, escapes {PlayerEntity.HostHazardEscapes}, hops {PlayerEntity.HostHazardHops}, fences {PlayerEntity.HostHazardFences} give-ups {PlayerEntity.HostHazardFenceGiveUps}, tunnel roll steps {PlayerEntity.HostTunnelRolls}");
            foreach (string line in HazardTracker.Lines) Console.WriteLine(line);
            HazardSitsAll += HazardTracker.Sits;
            HazardLongAll += HazardTracker.Long;
            HazardFramesAll += HazardTracker.Frames;
            Console.WriteLine($"HAZARD TOTAL sits {HazardSitsAll} long {HazardLongAll} frames {HazardFramesAll}");
            HazardTracker = new BotHazard.Tracker();
            PlayerEntity.HostHazardEscapes = 0;
            PlayerEntity.HostHazardHops = 0;
            PlayerEntity.HostHazardFences = 0;
            PlayerEntity.HostHazardFenceGiveUps = 0;
            PlayerEntity.HostTunnelRolls = 0;
        }
    }
}
