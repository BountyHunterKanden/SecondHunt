using System;
using System.Globalization;
using MphRead.Entities;
using MphRecomp.Campaign;
using OpenTK.Mathematics;

namespace MphRead
{
    // -spireclimbtest mouth: Spire's ball through Cortex CPU's two morph tunnels (UNIT3_C2), both ways and from awkward sides
    // (Discord 12-15: Spire couldn't get into the lower one and struggled at the upper one). Each route is a list of x,z points, the stick re-aimed at the next one every step from
    // the camera's axes, as a player steers. PASS when the last point is reached within MOUTH_STEPS (default 900), so nobody
    // hangs at a mouth. CLIMBWEDGE_OFF=1 runs without Spire's rules (ClimbMouth, ClimbWedged). MOUTH_TRACE=1 prints positions;
    // MOUTH_ROOM + MOUTH_ROUTE "x,y,z x,z x,z" run one route instead, MOUTH_HUNTER another hunter (Trace, Sylux and Weavel steer by
    // facing, so this stick doesn't drive them; Samus and Noxus need a hop over the lower mouth's lip)
    internal static class SpireMouthTest
    {
        private static readonly (string Name, string Room, string Route)[] _routes =
        {
            ("lower tunnel in", "UNIT3_C2", "8.7,-1,14 8.65,26 8.5,40"),
            ("lower tunnel in, off centre", "UNIT3_C2", "9.6,-1,14 9.0,25 8.5,40"),
            ("lower tunnel out", "UNIT3_C2", "8.4,1.2,38 8.65,28 8.65,20"),
            ("upper tunnel in", "UNIT3_C2", "8.6,6.6,2.5 8.6,5.4 5.5,5.3 0,5.3 -5,6 -9,9 -10.8,14 -11,24"),
            ("upper tunnel in, from the far side", "UNIT3_C2", "8.6,6.6,9.5 8.6,5.8 5.5,5.3 0,5.3 -5,6 -9,9 -10.8,14 -11,24"),
            ("upper tunnel in, along the near side", "UNIT3_C2", "8.6,6.6,2.5 8.8,4.9 6.6,4.7 5.5,5.3 0,5.3 -5,6 -9,9 -10.8,14 -11,24"),
            ("upper tunnel in, along the far side", "UNIT3_C2", "8.6,6.6,9.5 8.8,6.3 6.8,6.1 5.5,5.3 0,5.3 -5,6 -9,9 -10.8,14 -11,24"),
            ("upper tunnel in, slantwise", "UNIT3_C2", "8.6,6.6,2.5 5.5,5.3 0,5.3 -5,6 -9,9 -10.8,14 -11,24"),
            ("upper tunnel out", "UNIT3_C2", "-11,6.4,24 -10.8,14 -9,9 -5,6 0,5.3 5.5,5.3 8.6,5.4"),
        };

        public static void Run()
        {
            float[] P(string t) => Array.ConvertAll(t.Split(','), x => Single.Parse(x, CultureInfo.InvariantCulture));
            int steps = Int32.TryParse(Environment.GetEnvironmentVariable("MOUTH_STEPS"), out int st) ? st : 900;
            bool trace = Environment.GetEnvironmentVariable("MOUTH_TRACE") == "1";
            string? one = Environment.GetEnvironmentVariable("MOUTH_ROUTE");
            var routes = one == null ? _routes : new[] { ("route", Environment.GetEnvironmentVariable("MOUTH_ROOM") ?? "UNIT3_C2", one) };
            if (!Enum.TryParse(Environment.GetEnvironmentVariable("MOUTH_HUNTER"), out Hunter hunter)) hunter = Hunter.Spire;
            bool pass = true;
            foreach ((string name, string room, string route) in routes)
            {
                string[] parts = route.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                float[] s = P(parts[0]);
                var at = new Vector3(s[0], s[1], s[2]);
                {
                    using CampaignHost host = CampaignHost.Start(room, hunter: hunter, arriving: false);
                    PlayerEntity me = PlayerEntity.Players[0];
                    void Wait(int n) { for (int f = 0; f < n; f++) host.Step(default); }
                    void Place()
                    {
                        float[] to = P(parts[1]);
                        me.Teleport(at, new Vector3(to[0] - at.X, 0, to[1] - at.Z).Normalized(), host.Scene.GetNodeRefContaining(at));
                        me.PrevPosition = at;
                    }
                    // the ball has to be made first (a tunnel is too low to stand in), somewhere with headroom, then placed
                    Wait(120);
                    host.Step(new CampaignInput { Buttons = CampaignButtons.Morph });
                    for (int f = 0; f < 300 && !(me.IsAltForm && !me.IsMorphing); f++) host.Step(default);
                    Place();
                    Wait(20);
                    int next = 1, took = -1;
                    for (int f = 0; f < steps && took < 0; f++)
                    {
                        float[] to = P(parts[next]);
                        var d = new Vector3(to[0] - me.Position.X, 0, to[1] - me.Position.Z);
                        if (d.Length < 0.8f)
                        {
                            if (++next == parts.Length) took = f;
                            continue;
                        }
                        d = d.Normalized();
                        var fwd = new Vector3(me.CameraInfo.Field48, 0, me.CameraInfo.Field4C);
                        var right = -new Vector3(me.CameraInfo.Field50, 0, me.CameraInfo.Field54);
                        var move = new System.Numerics.Vector2(Vector3.Dot(d, right), Vector3.Dot(d, fwd));
                        if (move.Length() > 1) move /= move.Length();
                        host.Step(new CampaignInput { Move = move });
                        if (trace && f % 15 == 0) Console.WriteLine(String.Create(CultureInfo.InvariantCulture, $"[mouth] {hunter} f{f} {me.Position.X:0.00},{me.Position.Y:0.00},{me.Position.Z:0.00} speed {me.Speed.X:0.00},{me.Speed.Y:0.00},{me.Speed.Z:0.00} to {parts[next]} alt {me.IsAltForm}"));
                    }
                    bool ok = took >= 0 && me.IsAltForm;
                    pass &= ok;
                    Console.WriteLine(String.Create(CultureInfo.InvariantCulture, $"[mouth] {name} {hunter}: {(ok ? $"through in {took} steps PASS" : $"NOT through, at {me.Position.X:0.00},{me.Position.Y:0.00},{me.Position.Z:0.00}, next {parts[Math.Min(next, parts.Length - 1)]} FAIL")}"));
                }
            }
            Console.WriteLine($"[mouth] {(pass ? "PASS" : "FAIL")}");
        }
    }
}
