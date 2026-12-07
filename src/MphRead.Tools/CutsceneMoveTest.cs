using System;
using MphRead.Entities;
using MphRead.Formats;
using MphRecomp.Campaign;

namespace MphRead
{
    // -cutscenemovetest [room]: the player must not move while a cutscene blocks input (CamSeqFlags.BlockInput), whether
    // the move comes from the keys / d-pad or from the stick's 360-degree push (PlayerStickPush.cs, STICK CURVE MODERN).
    // Lands in a ship landing room (its arrival cutscene blocks input), holds forward the whole time and measures how far
    // the player gets while the cutscene runs, against a run with no input (what the cutscene itself does to the player)
    // (owner 2026-11-25: "in campaign you can move during cutscenes"; the reporter was on mouse/keyboard on Linux).
    // The keys runs feed input the way the desktop does (App CampaignRenderer.CampaignInputFor): KeyboardMouseInput.AddTo
    // puts whole presses into Move, then MODERN runs StickCurve.Apply on it, which gives the keys a MoveDir too (the
    // same 360 path as a stick); CLASSIC skips Apply. "slow" adds the slow move key's push cap (ApplySlowMove).
    internal static class CutsceneMoveTest
    {
        private readonly record struct Case(string Name, float X, float Y, bool Modern, byte SlowPush = 0, float AimX = 0);

        public static void Run(string[] args)
        {
            if (!ToolPaths.UseDesktopExtraction()) return;
            if (args.Length >= 2 && args[1] == "alt")
            {
                Alt(args.Length >= 3 ? args[2] : "UNIT1_C0");
                return;
            }
            string room = args.Length >= 2 ? args[1] : "UNIT1_LAND";
            byte slow = MphRecomp.Input.StickCurve.Level(0.4f); // the slow move key's default 40%
            Case[] runs =
            {
                new("no input", 0, 0, Modern: false),
                new("keys W, MODERN", 0, 1, Modern: true),
                new("keys W+D, MODERN", 1, 1, Modern: true),
                new("keys W + slow, MODERN", 0, 1, Modern: true, SlowPush: slow),
                new("keys W, CLASSIC", 0, 1, Modern: false),
                new("keys W+D, CLASSIC", 1, 1, Modern: false),
                new("stick (0.3,1), MODERN", 0.3f, 1, Modern: true),
                new("mouse / stick / gyro aim (AimDelta 20 a frame)", 0, 0, Modern: true, AimX: 20),
            };
            bool pass = true;
            float baseline = 0, baseTurn = 0;
            foreach (Case run in runs)
            {
                using CampaignHost host = CampaignHost.Start(room, arriving: true);
                PlayerEntity me = host.Player;
                int blocked = 0, analog = 0;
                float moved = 0, turned = 0, movedFree = 0, turnedFree = 0;
                OpenTK.Mathematics.Vector3 last = me.Position, lastFacing = me.FacingVector;
                for (int f = 0; f < 1500; f++)
                {
                    var input = new CampaignInput { Move = new System.Numerics.Vector2(run.X, run.Y), AimDelta = new System.Numerics.Vector2(run.AimX, 0) };
                    if (run.Modern)
                    {
                        MphRecomp.Input.StickCurve.Apply(ref input);
                    }
                    if (run.SlowPush != 0 && input.Move != System.Numerics.Vector2.Zero
                        && (input.MovePush == 0 || input.MovePush > run.SlowPush))
                    {
                        input.MovePush = run.SlowPush; // KeyboardMouseInput.ApplySlowMove
                    }
                    if (input.MoveDir != 0) analog++;
                    bool block = CameraSequence.Current?.BlockInput == true;
                    host.Step(input);
                    if (block && CameraSequence.Current?.BlockInput == true)
                    {
                        blocked++;
                        moved += (me.Position - last).Xz.Length;
                        turned += (me.FacingVector - lastFacing).Length;
                    }
                    else if (!block && CameraSequence.Current == null)
                    {
                        // (after the cutscene: the same input must move / turn her, or the check above proves nothing)
                        movedFree += (me.Position - last).Xz.Length;
                        turnedFree += (me.FacingVector - lastFacing).Length;
                    }
                    last = me.Position;
                    lastFacing = me.FacingVector;
                }
                if (run.X == 0 && run.Y == 0 && run.AimX == 0)
                {
                    baseline = moved;
                    baseTurn = turned;
                    Console.WriteLine($"[cutscene] {room} no input: {blocked} frames blocked by a cutscene, which itself moved the player {moved:0.000}");
                    pass &= blocked > 0;
                    continue;
                }
                bool ok = blocked > 0 && MathF.Abs(moved - baseline) < 0.05f && MathF.Abs(turned - baseTurn) < 0.05f
                    && (run.AimX != 0 ? turnedFree > 0.5f : movedFree > 1);
                Console.WriteLine($"[cutscene] {room} {run.Name}: {blocked} frames blocked, moved {moved:0.000}, turned {turned:0.000} while blocked"
                    + $" (after it: moved {movedFree:0.000}, turned {turnedFree:0.000})"
                    + $" (no input: {baseline:0.000}, {baseTurn:0.000}); 360 path (MoveDir set) {analog} of 1500 frames {(ok ? "ok" : "FAIL")}");
                pass &= ok;
            }
            Console.WriteLine(pass ? "PASS cutscenemovetest" : "FAIL cutscenemovetest");
        }

        // -cutscenemovetest alt [room]: the same in the morph ball, with the inputs that aren't keybinds (so Controls.ClearAll
        // doesn't reach them): ALT HOP (PlayerAltHop.cs; on by default, Samus too, X on the keyboard) and MOUSE ROLL / the
        // touch drag (PlayerTouch.cs; the mouse rolls the ball). Morphs, then holds a cutscene that blocks input (a
        // cockpit camseq set to BlockInput + Loop, as -campaignspawn does) and compares each input with no input
        private static void Alt(string room)
        {
            (string Name, Func<int, CampaignInput> Input)[] runs =
            {
                ("no input", f => default),
                ("keys W, MODERN", f =>
                {
                    var i = new CampaignInput { Move = new System.Numerics.Vector2(0, 1) };
                    MphRecomp.Input.StickCurve.Apply(ref i);
                    return i;
                }),
                ("ALT HOP presses", f => new CampaignInput { Buttons = f % 40 < 20 ? CampaignButtons.AltHop : CampaignButtons.None }),
                ("mouse roll", f => new CampaignInput { TouchDown = true, TouchDx = 0, TouchDy = -20 }),
                ("mouse / stick aim", f => new CampaignInput { AimDelta = new System.Numerics.Vector2(20, 0) }),
            };
            bool pass = true;
            float baseMoved = 0, baseRise = 0, baseTurn = 0;
            foreach (var run in runs)
            {
                using CampaignHost host = CampaignHost.Start(room, arriving: false);
                for (int f = 0; f < 240; f++) host.Step(default);
                PlayerEntity me = PlayerEntity.Players[0];
                host.Step(new CampaignInput { Buttons = CampaignButtons.Morph });
                for (int f = 0; f < 360 && !(me.IsAltForm && !me.IsMorphing); f++) host.Step(default);
                for (int f = 0; f < 60; f++) host.Step(default);
                if (!me.IsAltForm)
                {
                    Console.WriteLine($"[cutscene-alt] {room} {run.Name}: didn't morph FAIL");
                    pass = false;
                    continue;
                }
                var seq = CameraSequence.Load(MphRecomp.Campaign.ShipNavigation.CockpitSeqs(MphRecomp.Campaign.Planet.Alinos).Loop, host.Scene);
                seq.Initialize();
                seq.SetUp(me.CameraInfo, 0);
                seq.Flags |= CamSeqFlags.BlockInput | CamSeqFlags.Loop;
                int blocked = 0, hops0 = me.AltHops;
                float moved = 0, y0 = me.Position.Y, rise = 0, turned = 0;
                OpenTK.Mathematics.Vector3 last = me.Position, lastFacing = me.FacingVector;
                for (int f = 0; f < 300; f++)
                {
                    if (CameraSequence.Current == seq) seq.Process();
                    bool block = CameraSequence.Current?.BlockInput == true;
                    host.Step(run.Input(f));
                    if (block && CameraSequence.Current?.BlockInput == true)
                    {
                        blocked++;
                        moved += (me.Position - last).Xz.Length;
                        rise = MathF.Max(rise, me.Position.Y - y0);
                        turned += (me.FacingVector - lastFacing).Length;
                    }
                    last = me.Position;
                    lastFacing = me.FacingVector;
                }
                bool alt = me.IsAltForm;
                seq.End();
                int hops = me.AltHops - hops0;
                if (run.Name == "no input")
                {
                    baseMoved = moved;
                    baseRise = rise;
                    baseTurn = turned;
                    Console.WriteLine($"[cutscene-alt] {room} no input: {blocked} frames blocked, moved {moved:0.000}, rose {rise:0.000}");
                    pass &= blocked > 0;
                    continue;
                }
                bool ok = blocked > 0 && alt && hops == 0 && MathF.Abs(moved - baseMoved) < 0.05f && MathF.Abs(rise - baseRise) < 0.05f && MathF.Abs(turned - baseTurn) < 0.05f;
                Console.WriteLine($"[cutscene-alt] {room} {run.Name}: {blocked} frames blocked, moved {moved:0.000}, rose {rise:0.000}, turned {turned:0.000},"
                    + $" hops {hops} (no input: {baseMoved:0.000}, {baseRise:0.000}, {baseTurn:0.000}){(alt ? "" : " (unmorphed)")} {(ok ? "ok" : "FAIL")}");
                pass &= ok;
            }
            Console.WriteLine(pass ? "PASS cutscenemovetest alt" : "FAIL cutscenemovetest alt");
        }
    }
}
