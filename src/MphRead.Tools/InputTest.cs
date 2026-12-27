using System;
using System.IO;
using System.Numerics;
using MphRecomp.Config;
using MphRecomp.Input;
using MphRecomp.Sim;

namespace MphRead
{
    // Headless regression tests for the mph-recomp input-mapping layer (MphRecomp.Input). Run:
    // MphRead.Tools.dll -inputtest  (no ROM/device). Covers defaults, radial dead zone behaviour,
    // move/look mapping + sensitivity + invert, button bindings + rebinding, pressed-button
    // detection, and bindings JSON round-trip.
    internal static class InputTest
    {
        static int _pass, _fail;
        static void Check(string name, bool ok) { if (ok) _pass++; else _fail++; Console.WriteLine($"  [{(ok ? "PASS" : "FAIL")}] {name}"); }
        static bool Near(float a, float b, float e = 1e-4f) => Math.Abs(a - b) < e;

        public static void Run(string[] args)
        {
            var map = new InputMap();
            var raw = new RawInput();

            // 1) defaults
            Check("default: Jump bound to A", map.Bindings.Buttons[InputButtons.Jump] == RawButton.A);
            Check("default: Fire bound to R2", map.Bindings.Buttons[InputButtons.Fire] == RawButton.R2);
            Check("default: move stick = Left, look = Right",
                map.Bindings.MoveStick == Stick.Left && map.Bindings.LookStick == Stick.Right);

            // 2) radial dead zone: below dz -> zero; above -> magnitude rescaled; direction preserved
            Check("deadzone: below threshold -> zero", InputMap.RadialDeadZone(new Vector2(0.1f, 0f), 0.15f) == Vector2.Zero);
            var full = InputMap.RadialDeadZone(new Vector2(1f, 0f), 0.15f);
            Check("deadzone: full deflection -> magnitude ~1", Near(full.Length(), 1f));
            var diag = InputMap.RadialDeadZone(new Vector2(0.5f, 0.5f), 0.15f);
            Check("deadzone: direction preserved (x == y)", Near(diag.X, diag.Y));
            Check("deadzone: partial magnitude rescaled to (m-dz)/(1-dz)",
                Near(diag.Length(), (0.5f * MathF.Sqrt(2) - 0.15f) / 0.85f, 1e-3f));

            // 3) move mapping: stick up (raw -Y) = forward (+Y); +X = strafe right
            raw.Clear(); raw.Set(RawAxis.LeftY, -1f);
            Check("move: stick up -> forward (+Y)", map.Resolve(raw).Move.Y > 0.9f);
            raw.Clear(); raw.Set(RawAxis.LeftX, 1f);
            Check("move: stick right -> +X", map.Resolve(raw).Move.X > 0.9f);
            raw.Clear(); raw.Set(RawAxis.LeftX, 0.1f);
            Check("move: within dead zone -> no movement", map.Resolve(raw).Move == Vector2.Zero);

            // 4) look sensitivity + invert
            map.Bindings.LookSensitivity = 2f;
            raw.Clear(); raw.Set(RawAxis.RightX, 1f);
            Check("look: sensitivity scales X", Near(map.Resolve(raw).Look.X, 2f));
            raw.Clear(); raw.Set(RawAxis.RightY, -1f);
            float upNormal = map.Resolve(raw).Look.Y;
            map.Bindings.InvertLookY = true;
            float upInverted = map.Resolve(raw).Look.Y;
            Check("look: invert-Y flips the sign", Near(upNormal, -upInverted) && Math.Abs(upNormal) > 0.5f);
            map.Bindings.LookSensitivity = 1f; map.Bindings.InvertLookY = false;

            // 5) button bindings + rebinding
            raw.Clear(); raw.Set(RawButton.A, true); raw.Set(RawButton.R2, true);
            var st = map.Resolve(raw);
            Check("buttons: A -> Jump, R2 -> Fire", st.Down(InputButtons.Jump) && st.Down(InputButtons.Fire));
            Check("buttons: unpressed action not set", !st.Down(InputButtons.Boost));
            map.SetBind(InputButtons.Jump, RawButton.X);
            raw.Clear(); raw.Set(RawButton.X, true);
            Check("rebind: Jump now on X", map.Resolve(raw).Down(InputButtons.Jump));
            raw.Clear(); raw.Set(RawButton.A, true);
            Check("rebind: old button (A) no longer Jump", !map.Resolve(raw).Down(InputButtons.Jump));

            // 6) pressed-button detection (rebind UI)
            raw.Clear(); raw.Set(RawButton.B, true);
            Check("detect: reports first pressed button", InputMap.DetectPressedButton(raw) == RawButton.B);
            raw.Clear();
            Check("detect: none pressed -> null", InputMap.DetectPressedButton(raw) == null);

            // 7) bindings JSON round-trip
            string dir = Path.Combine(Path.GetTempPath(), "mphrecomp_inputtest_" + Guid.NewGuid().ToString("N"));
            string path = Path.Combine(dir, "bind.json");
            try
            {
                var b = InputBindings.Default();
                b.Buttons[InputButtons.Fire] = RawButton.X;
                b.MoveDeadZone = 0.22f; b.LookSensitivity = 1.5f; b.InvertLookY = true;
                InputMap.SaveBindings(b, path);
                var back = InputMap.LoadBindings(path);
                Check("json: custom bind preserved", back.Buttons[InputButtons.Fire] == RawButton.X);
                Check("json: tuning preserved", Near(back.MoveDeadZone, 0.22f) && Near(back.LookSensitivity, 1.5f) && back.InvertLookY);
                Check("json: missing file -> defaults", InputMap.LoadBindings(Path.Combine(dir, "nope.json")).Buttons[InputButtons.Jump] == RawButton.A);
            }
            finally { try { Directory.Delete(dir, recursive: true); } catch { } }

            // 8) STICK CURVE MODERN (Input/StickCurve.cs): the tilt becomes a d-pad direction and a push in 16ths
            var ci = new MphRecomp.Campaign.CampaignInput { Move = new Vector2(0, 1) };
            StickCurve.Apply(ref ci);
            Check("curve: full tilt -> whole push (0), straight up", ci.MovePush == 0 && ci.Move == new Vector2(0, 1));
            ci = new MphRecomp.Campaign.CampaignInput { Move = new Vector2(0.1f, 0.05f) };
            StickCurve.Apply(ref ci);
            Check("curve: inside the dead zone -> at rest", ci.Move == Vector2.Zero && ci.MovePush == 0);
            ci = new MphRecomp.Campaign.CampaignInput { Move = new Vector2(0.46f, 0.46f) }; // 0.65 tilt, 45 degrees
            StickCurve.Apply(ref ci);
            Check("curve: 0.65 diagonal -> (1,1) at 11/16 (the ramp)", ci.Move == new Vector2(1, 1) && ci.MovePush == 11);
            ci = new MphRecomp.Campaign.CampaignInput { Move = new Vector2(-0.2f, 0.05f) };
            StickCurve.Apply(ref ci);
            Check("curve: light tilt left -> (-1,0), a small push", ci.Move == new Vector2(-1, 0) && ci.MovePush is >= 1 and <= 4);
            // 360-degree steering: MoveDir is the stick's angle, each axis its part of the press (the d-pad's at 45 degrees)
            ci = new MphRecomp.Campaign.CampaignInput { Move = new Vector2(0, 1) };
            StickCurve.Apply(ref ci);
            bool any = StickCurve.Axes(ci.MoveDir, out float ar, out float af);
            Check("360: straight up -> dir 31, forward only", ci.MoveDir == 31 && any && ar == 0 && af == 1);
            ci = new MphRecomp.Campaign.CampaignInput { Move = new Vector2(-0.7f, -0.7f) };
            StickCurve.Apply(ref ci);
            StickCurve.Axes(ci.MoveDir, out ar, out af);
            Check("360: back-left diagonal -> both axes whole, like the d-pad", ci.Move == new Vector2(-1, -1) && ar == -1 && af == -1);
            ci = new MphRecomp.Campaign.CampaignInput { Move = new Vector2(MathF.Cos(MathF.PI / 8), MathF.Sin(MathF.PI / 8)) };
            StickCurve.Apply(ref ci);
            StickCurve.Axes(ci.MoveDir, out ar, out af);
            Check($"360: 22.5 degrees -> right whole, forward part ({ar:0.000}, {af:0.000})", ar == 1 && af > 0.38f && af < 0.45f);
            ci = new MphRecomp.Campaign.CampaignInput { Move = new Vector2(0.1f, 0.05f), MoveDir = 9 };
            StickCurve.Apply(ref ci);
            Check("360: inside the dead zone -> no direction", ci.MoveDir == 0 && !StickCurve.Axes(ci.MoveDir, out _, out _));
            bool square = true;
            for (byte d = 1; d <= StickCurve.DirSteps; d++)
            {
                StickCurve.Axes(d, out ar, out af);
                square &= MathF.Max(MathF.Abs(ar), MathF.Abs(af)) == 1;
            }
            Check("360: every direction presses its bigger axis whole (full tilt keeps vanilla's top speed)", square);
            bool rising = true;
            for (float t = 0.16f, last = 0; t <= 1; t += 0.01f) { float pu = StickCurve.Push(t); rising &= pu >= last; last = pu; }
            Check("curve: push rises with the tilt, whole from Edge", rising && StickCurve.Level(StickCurve.Push(StickCurve.Edge)) == 0);

            // CONTROLS > AIM > STICKS (StickShape.cs): the defaults are the old fixed numbers exactly
            var defaults = new MphRecomp.Config.RecompSettings();
            StickShape.Load(defaults);
            Check("sticks: default dead zones are the old 0.15f", StickShape.LeftDeadZone == 0.15f && StickShape.RightDeadZone == 0.15f && StickCurve.DeadZone == 0.15f);
            bool sameCut = true;
            for (int i = -1000; i <= 1000; i++)
            {
                float v = i / 1000f, old = Math.Abs(v) < 0.15f ? 0f : v;
                sameCut &= StickShape.Left(v) == old && StickShape.Right(v) == old;
            }
            sameCut &= StickShape.Left(0.15f) == 0.15f && StickShape.Left(0.14999999f) == 0 && StickShape.Right(-0.15f) == -0.15f;
            Check("sticks: default per-axis cut = the hosts' old Dead()", sameCut);
            Check("sticks: default aim curve is LINEAR, power 1", defaults.AimCurve == StickShape.Linear && StickShape.AimPower == 1);
            bool same = true;
            for (float ax = -1; ax <= 1; ax += 0.05f)
            {
                for (float ay = -1; ay <= 1; ay += 0.05f) { float x = ax, y = ay; StickShape.ShapeAim(ref x, ref y); same &= x == ax && y == ay; }
            }
            Check("sticks: LINEAR leaves the aim stick untouched", same);
            foreach (string curve in StickShape.AimCurves)
            {
                float p = StickShape.Power(curve), lastM = 0;
                bool mono = true;
                for (float m = 0.01f; m < 1; m += 0.01f) { float x = m * 0.6f, y = m * 0.8f; StickShape.ShapeAim(ref x, ref y, p); float n = MathF.Sqrt(x * x + y * y); mono &= n >= lastM && Near(x / y, 0.75f); lastM = n; }
                float fx = 0.6f, fy = 0.8f;
                StickShape.ShapeAim(ref fx, ref fy, p);
                Check($"sticks: {curve} rises with the tilt, keeps the direction and full tilt", mono && fx == 0.6f && fy == 0.8f);
            }
            var tuned = new MphRecomp.Config.RecompSettings { LeftStickDeadZone = 5, RightStickDeadZone = 25, AimCurve = "precise" };
            StickShape.Load(tuned);
            Check("sticks: own dead zones per stick", StickShape.Left(0.1f) == 0.1f && StickShape.Right(0.2f) == 0 && StickShape.Right(0.3f) == 0.3f && StickCurve.DeadZone == 0.05f);
            StickShape.Load(new MphRecomp.Config.RecompSettings { LeftStickDeadZone = 7, AimCurve = "bogus" });
            Check("sticks: hand-edited values play as the defaults", StickShape.LeftDeadZone == 0.15f && StickShape.AimPower == 1);
            StickShape.Load(defaults);

            // the hold-or-toggle rows (HoldToggle): HOLD passes the button through; TOGGLE flips on each press
            var latch = new HoldToggle();
            bool[] presses = { false, true, true, false, true, false, false, true, true, false };
            bool hold = true;
            foreach (bool down in presses) hold &= latch.Next(down, false) == down;
            Check("toggle: HOLD = the button as held", hold);
            latch = new HoldToggle();
            bool[] want = { false, true, true, true, false, false, false, true, true, true };
            bool tog = true;
            for (int i = 0; i < presses.Length; i++) tog &= latch.Next(presses[i], true) == want[i];
            Check("toggle: TOGGLE flips on each press, stays between", tog);
            latch.Clear();
            Check("toggle: cleared = off, a button still down must be pressed again", !latch.Next(true, true) && !latch.Next(false, true) && latch.Next(true, true));

            // the control customizer's rear buttons, M1 / M2 (owner 2026-12-24: their own buttons, not a copy of a front one)
            Check("rear buttons: M1 and M2 can be given out, alone and in a combo",
                ControlBinds.Allowed(false, "M1") && ControlBinds.Allowed(false, "M2") && ControlBinds.Allowed(false, "M1+M2"));
            Check("rear buttons: shown as M1 and M2", ControlBinds.Short("M1") == "M1" && ControlBinds.Short("M2") == "M2");
            Check("rear buttons: no function has them until the player says so",
                Array.TrueForAll(ControlBinds.PadFunctions, f => !Array.Exists(f.Defaults, b => b.Contains("M1") || b.Contains("M2"))));
            var rear = new RecompSettings();
            int others = ControlBinds.SetSlot(rear, false, ControlBinds.Fire, 1, "M1").Count + ControlBinds.SetSlot(rear, false, ControlBinds.Chat, 0, "M2+L1").Count;
            ControlBinds.Tidy(rear);
            Check("rear buttons: M1 = a second fire button, shared with nothing, kept by Tidy", others == 0
                && string.Join(",", ControlBinds.Get(rear, false, ControlBinds.Fire)) == ControlBinds.Get(new RecompSettings(), false, ControlBinds.Fire)[0] + ",M1");
            Check("rear buttons: M2 in a combo", string.Join(",", ControlBinds.Get(rear, false, ControlBinds.Chat)) == "L1+M2");

            // the keyboard's MAP row (Discord, Albino 2026-12-21): M by default, any key, blank or a combo (KeyboardMouseInput.MapPress)
            var mapKeys = new RecompSettings();
            Check("map key: a keyboard function, M by default", string.Join(",", ControlBinds.Get(mapKeys, true, ControlBinds.Map)) == "M");
            Check("map key: M can be given out, Esc and the arrows still can't", ControlBinds.Allowed(true, "M") && !ControlBinds.Allowed(true, "Escape") && !ControlBinds.Allowed(true, "Up"));
            Check("map key: no other function has M by default", Array.TrueForAll(ControlBinds.KeyFunctions, f => f.Id == ControlBinds.Map || !Array.Exists(f.Defaults, b => b == "M")));
            Check("map key: Tab beside M, no heads-up about the scoreboard", ControlBinds.SetSlot(mapKeys, true, ControlBinds.Map, 1, "Tab").Count == 0);
            ControlBinds.Tidy(mapKeys);
            Check("map key: M and Tab kept by Tidy", string.Join(",", ControlBinds.Get(mapKeys, true, ControlBinds.Map)) == "M,Tab");
            ControlBinds.Clear(mapKeys, true, ControlBinds.Map);
            ControlBinds.Tidy(mapKeys);
            Check("map key: CLEAR leaves it with none", ControlBinds.Get(mapKeys, true, ControlBinds.Map).Length == 0);

            // the cutscene layout (GitHub issue #25): kept through a save and load, side by side in a file from before it
            string layoutFile = Path.Combine(Path.GetTempPath(), $"mph-cutscene-layout-{Guid.NewGuid():N}", "recomp_settings.json");
            try
            {
                Check("cutscene layout: side by side by default", new RecompSettings().CutsceneLayout == "sidebyside");
                new RecompSettings { CutsceneLayout = "stacked" }.Save(layoutFile);
                Check("cutscene layout: stacked is still stacked after a restart", RecompSettings.Load(layoutFile).CutsceneLayout == "stacked");
                File.WriteAllText(layoutFile, "{}");
                Check("cutscene layout: an older settings file loads as side by side", RecompSettings.Load(layoutFile).CutsceneLayout == "sidebyside");
            }
            finally
            {
                if (Directory.Exists(Path.GetDirectoryName(layoutFile))) Directory.Delete(Path.GetDirectoryName(layoutFile)!, true);
            }

            Console.WriteLine($"\nINPUT TESTS: {_pass} passed, {_fail} failed  =>  {(_fail == 0 ? "ALL GREEN" : "FAILURES")}");
            Environment.ExitCode = _fail == 0 ? 0 : 1;
        }
    }
}
