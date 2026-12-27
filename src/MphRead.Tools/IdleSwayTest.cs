using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Reflection;
using MphRead.Entities;
using MphRecomp.Campaign;
using MphRecomp.Multiplayer;
using OpenTK.Mathematics;

namespace MphRead
{
    // -idleswaytest: the idle view sway (PlayerProcess.cs) when the pitch comes back inside its window (-60..60) after the sway
    // should have started, as gyro noise moved it on the owner's Odin 12-05 (facing NaN: black and silent till a respawn).
    // Samus looks down past -60 in a real Combat Hall match and stands idle; then drift too small to count as input brings it in.
    //   first:  her first idle: facing stays a unit vector near where she looked
    //   stale:  she idled and swayed looking elsewhere first: the view stays where she looks now, no jump back
    //   usual:  idle inside the window all along sways as before (moves, stays a unit vector)
    internal static class IdleSwayTest
    {
        private static readonly FieldInfo _aimY = typeof(PlayerEntity).GetField("_aimY", BindingFlags.Instance | BindingFlags.NonPublic)!;
        private static readonly FieldInfo _idle = typeof(PlayerEntity).GetField("_timeSinceInput", BindingFlags.Instance | BindingFlags.NonPublic)!;

        public static void Run(string[] args)
        {
            Trace.Listeners.Clear(); // MphRead's Debug.Asserts would end this Debug process (as ReplayTest)
            if (!ToolPaths.UseDesktopExtraction()) return;
            var errors = new List<string>();
            LateStart(errors, "first", swayBefore: false);
            LateStart(errors, "stale", swayBefore: true);
            Usual(errors);
            foreach (string e in errors) Console.WriteLine("  FAIL " + e);
            Console.WriteLine(errors.Count == 0 ? "PASS idleswaytest" : $"FAIL idleswaytest ({errors.Count})");
        }

        private static CampaignHost Start(out PlayerEntity me)
        {
            var s = new MatchSettings { Mode = GameMode.Battle, Arena = MatchArenas.Find("Combat Hall")!.Name };
            s.Players.Add(new MatchPlayer { Hunter = Hunter.Samus, Nickname = "Player1" });
            s.Players.Add(new MatchPlayer { Hunter = Hunter.Kanden, Nickname = "Player2" });
            Rng.SetRng1(Rng.Rng1StartValue); // (each case the same whatever ran before)
            Rng.SetRng2(Rng.Rng2StartValue);
            CampaignHost host = CampaignHost.StartMatch(s);
            me = PlayerEntity.Players[0];
            // spawned and past the spawn invulnerability; looking about all along, so no idle has started yet
            for (int f = 0; f < 900; f++) host.Step(Aim(f % 2 == 0 ? 1 : -1, 0));
            return host;
        }

        // frames of standing still until the sway starts (PlayerProcess.cs swayStart)
        private static int SwayStart(PlayerEntity me) => me.Values.SwayStartTime * 2 * (Features.DelayedIdleSway ? 4 : 1);

        private static void Idle(CampaignHost host, PlayerEntity me, int until)
        {
            for (int f = 0; f < 5000 && (ushort)_idle.GetValue(me)! < until; f++) host.Step(Aim(0, 0));
        }

        private static void LateStart(List<string> errors, string label, bool swayBefore)
        {
            using CampaignHost host = Start(out PlayerEntity me);
            int start = SwayStart(me);
            if (swayBefore) Idle(host, me, start + 200);
            // turn a quarter round and look down past the window, as a player does
            Vector3 old = me.FacingVector;
            for (int f = 0; f < 2000 && Vector3.Dot(me.FacingVector, old) > 0.1f; f++) host.Step(Aim(2, 0));
            float sign = PitchSign(host, me);
            for (int f = 0; f < 2000 && Pitch(me) > -60.3f; f++) host.Step(Aim(0, -0.5f * sign));
            Idle(host, me, start + 60);
            int idle = (ushort)_idle.GetValue(me)!;
            float from = Pitch(me);
            // the gyro's drift, under what counts as input, until the pitch is in the window; then still. Watched all through:
            // the old code's jump was in the very frame the pitch came in
            Vector3 last = me.FacingVector;
            float jump = 0; // the biggest turn in one frame
            bool bad = !Unit(last);
            int idleIn = 0;
            for (int f = 0; f < 3600 && !bad && (idleIn == 0 || (ushort)_idle.GetValue(me)! < idleIn + 600); f++)
            {
                host.Step(Aim(0, idleIn == 0 ? 0.04f * sign : 0));
                if (idleIn == 0 && Pitch(me) > -60) idleIn = (ushort)_idle.GetValue(me)!;
                if (!Unit(me.FacingVector)) bad = true;
                else jump = MathF.Max(jump, (me.FacingVector - last).Length);
                last = me.FacingVector;
            }
            jump = MathHelper.RadiansToDegrees(jump);
            Console.WriteLine($"[{label}] idle {idle} of {start} at pitch {from:0.00}, drifted in at idle {idleIn} (pitch {Pitch(me):0.00}): facing "
                + (bad ? $"{me.FacingVector} NOT A UNIT VECTOR (black screen)" : $"turns at most {jump:0.000} degrees in a frame"));
            // the case must really have been set up, or a pass means nothing
            if (from > -60 || idle <= start || idleIn <= idle || Pitch(me) <= -60) errors.Add($"{label}: the test didn't reach the late start");
            if (bad) errors.Add($"{label}: facing broke");
            else if (jump > 0.5f) errors.Add($"{label}: the view jumped {jump:0.0} degrees in a frame");
        }

        private static bool Unit(Vector3 v) => float.IsFinite(v.X + v.Y + v.Z) && MathF.Abs(v.Length - 1) < 0.01f;

        private static float Pitch(PlayerEntity me) => (float)_aimY.GetValue(me)!;

        // which way AimDelta.Y raises the pitch
        private static float PitchSign(CampaignHost host, PlayerEntity me)
        {
            float before = Pitch(me);
            for (int f = 0; f < 5; f++) host.Step(Aim(0, 1));
            return Pitch(me) > before ? 1 : -1;
        }

        // (SelectWeapon's default is the Power Beam, held: a player holding it is never idle)
        private static CampaignInput Aim(float x, float y) => new CampaignInput
        {
            SelectWeapon = BeamType.None, AimDelta = new System.Numerics.Vector2(x, y)
        };

        private static void Usual(List<string> errors)
        {
            using CampaignHost host = Start(out PlayerEntity me);
            Idle(host, me, SwayStart(me) - 2);
            Vector3 look = me.FacingVector;
            Vector3 last = look;
            float most = 0, jump = 0;
            for (int f = 0; f < 600; f++)
            {
                host.Step(Aim(0, 0));
                Vector3 v = me.FacingVector;
                if (!float.IsFinite(v.X + v.Y + v.Z)) { errors.Add("usual: facing broke"); return; }
                most = MathF.Max(most, (v - look).Length);
                jump = MathF.Max(jump, (v - last).Length);
                last = v;
            }
            Console.WriteLine($"[usual] sways up to {MathHelper.RadiansToDegrees(most):0.0000} degrees, at most {MathHelper.RadiansToDegrees(jump):0.0000} in a frame, ends at {last}");
            if (most <= 0.0001f) errors.Add("usual: the view doesn't sway");
            if (MathHelper.RadiansToDegrees(jump) > 0.5f) errors.Add("usual: the view jumps");
        }
    }
}
