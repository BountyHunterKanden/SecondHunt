using MphRecomp.App;
using MphRecomp.App.Platform;
using MphRecomp.Frontend;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.Desktop;
using OpenTK.Windowing.GraphicsLibraryFramework;
using SecondHunt.Desktop.Screens;
using SecondHunt.Desktop.Ui;

namespace SecondHunt.Desktop;

// Keyboard, mouse and gamepads, to whichever screen is on top.
//   In the game: MphRead's own PC controls (KeyboardMouseInput: WASD, mouse aim, left click fire, right click zoom / scan, Space
//     jump, C morph, Q bomb / scan, E scan visor, wheel / middle click / 1-9 weapons), Tab the pause menu (MphRead's
//     pause key), Esc as Android's Back (the pause menu, or back out of a menu), M the map (the controller's Select),
//     F3 the status line, F4 a replay's free cam (CampaignRenderer.PcKeys.cs: their own calls, not L3 / R3). The mouse is captured while playing and free over the game's own screens.
//   In the game's screens and menus: arrows / WASD move, Enter / Space choose (A), Backspace back (B), Q / E page (L / R),
//     X / Y, the mouse clicks (the DS touch screen). On the name keyboard and the address keypad the keys type (Backspace
//     deletes, Enter is ENTER / OK, Esc backs out; the arrows still move over the on-screen keys).
//   A gamepad (through SDL3 when SDL3.dll is there, else any GLFW knows; Xbox layout, NINTENDO LAYOUT swaps A/B X/Y) works everywhere exactly as on Android: the same buttons, sticks and
//     triggers, Start the pause menu, Back / View the map.
//   F11 or Alt+Enter: full screen.
internal sealed class DesktopInput
{
    readonly DesktopApp _app;
    readonly NativeWindow _w;
    public readonly KeyboardMouseInput KeyboardMouse = new();
    // gyro aim from the pad's gyroscope (D6b, DesktopGyro.cs; SDL3 only): the game reads it through CampaignRenderer.Gyro
    public readonly DesktopGyro Gyro = new();
    bool _captured;
    // where the grabbed cursor last was (GLFW's own unbounded position while captured). Mouse aim is each move from here,
    // not OpenTK's e.Delta: that is from the last move the window saw, and a cursor that left the window (another monitor,
    // the taskbar) before the grab made the first move after it one big jump (owner 11-27: right after a LAN
    // match started the view shot up to the sky)
    OpenTK.Mathematics.Vector2 _aimFrom;
    // the gamepad's previous buttons / pushes, for presses and once-per-push moves
    readonly bool[] _padPrev = new bool[15];
    int _hatX, _hatY, _stickX, _stickY;
    float _menuRy; // the right stick's up / down in the menus: scrolls settings and CONTROLS (FrontendSession.ScrollStick)
    float _prevL2, _prevR2; // the triggers (0..1) last poll, for the control customizer's capture
    int _wheelFrames; // the mouse wheel on the map: its zoom held a few frames (CampaignRenderer.MapWheel)

    public DesktopInput(DesktopApp app, NativeWindow window)
    {
        _app = app;
        _w = window;
        KeyboardMouse.KeyDown = key => _captured && _w.KeyboardState.IsKeyDown(key);
        KeyboardMouse.MouseDown = button => button == MouseButton.Left && _scriptFire > 0 || _captured && _w.MouseState.IsButtonDown(button);
        _w.KeyDown += OnKeyDown;
        _w.KeyUp += OnKeyUp;
        _w.TextInput += e => OnText((char)e.Unicode);
        _w.MouseDown += OnMouseDown;
        _w.MouseUp += OnMouseUp;
        _w.MouseMove += OnMouseMove;
        _w.MouseWheel += OnMouseWheel;
        _w.FocusedChanged += e =>
        {
            if (!e.IsFocused) Release();
        };
        unsafe
        {
            if (GLFW.RawMouseMotionSupported())
            {
                GLFW.SetInputMode(_w.WindowPtr, RawMouseMotionAttribute.RawMouseMotion, true);
            }
        }
    }

    // a new screen on top: nothing held carries over
    public void ScreenChanged()
    {
        Release();
        Array.Clear(_padPrev);
        _hatX = _hatY = _stickX = _stickY = 0;
    }

    void Release()
    {
        _app.Game?.Pad.Clear();
        _app.Game?.ReleaseScreenKeys(); // (the keyboard's own keys on the game's screens, CampaignRenderer.PcKeys.cs)
        SetCapture(false);
    }

    bool _clickedIn; // the owner has clicked in this window (a test run's leave to grab the mouse)

    void SetCapture(bool on)
    {
        if (on == _captured) return;
        _captured = on;
        _w.CursorState = on ? CursorState.Grabbed : CursorState.Normal;
        if (on)
        {
            unsafe
            {
                GLFW.GetCursorPos(_w.WindowPtr, out double x, out double y); // grabbed: where GLFW's moves now start from
                _aimFrom = new OpenTK.Mathematics.Vector2((float)x, (float)y);
            }
        }
        _app.Game?.Pad.TakeAim(); // nothing banked from before
    }

    // once a frame, before drawing: capture follows what has the input, the gamepad is read
    public void Poll()
    {
        CampaignRenderer? game = _app.Game;
        // a dialog frees it for its buttons; a test run grabs only once the owner clicks into it (owner 2026-11-20: test
        // windows must never take focus, but "i cant control the open windows")
        bool grab = game != null && game.InGameplay && !game.DialogUp && _w.IsFocused && (!_app.Background || _clickedIn);
        // a replay leaves the pointer free for its bar; in free cam the right mouse button held grabs it to look around
        // (owner 2026-12-10: "i want mouse movement made available for replays"; MatchReplay.cs FlyFreeCam)
        if (game is { ReplayPlaying: true }) grab &= game.ReplayFreeCamFlying && !game.PhotoOpen && _w.MouseState.IsButtonDown(MouseButton.Right);
        SetCapture(grab);
        DesktopApp.Step = "gamepads";
        PollGamepad();
        DesktopApp.Step = "input";
        if (game != null && _wheelFrames > 0 && --_wheelFrames == 0) game.MapWheel(0);
        if (game != null) game.PhotoKeys(game.PhotoOpen ? (_w.IsFocused ? PhotoHeld() : 0) | _scriptPhoto : CampaignRenderer.PhotoHold.None);
        if (game is { ReplayPlaying: true })
        {
            game.ReplayFreeCamKeys((_w.IsFocused && !game.PauseMenuOpen && !game.ChatLineOpen && !game.PhotoOpen ? FreeCamHeld() : 0) | _scriptFreeCam);
        }
    }

    // a replay's free cam (MatchReplay.cs FlyFreeCam): W A S D move, R / F up / down, Shift faster. None of these is a
    // replay bar key (CampaignRenderer.ScreenKey, read by MatchReplay); they do nothing in the other cameras.
    CampaignRenderer.FreeCamHold FreeCamHeld()
    {
        var k = _w.KeyboardState;
        var h = CampaignRenderer.FreeCamHold.None;
        if (k.IsKeyDown(Keys.W)) h |= CampaignRenderer.FreeCamHold.Forward;
        if (k.IsKeyDown(Keys.S)) h |= CampaignRenderer.FreeCamHold.Back;
        if (k.IsKeyDown(Keys.A)) h |= CampaignRenderer.FreeCamHold.Left;
        if (k.IsKeyDown(Keys.D)) h |= CampaignRenderer.FreeCamHold.Right;
        if (k.IsKeyDown(Keys.R)) h |= CampaignRenderer.FreeCamHold.Up;
        if (k.IsKeyDown(Keys.F)) h |= CampaignRenderer.FreeCamHold.Down;
        if (k.IsKeyDown(Keys.LeftShift) || k.IsKeyDown(Keys.RightShift)) h |= CampaignRenderer.FreeCamHold.Fast;
        return h;
    }

    // photo mode's held keys (CampaignRenderer.PhotoMode.cs): WASD move, Space / Ctrl or C up / down, Q / E roll, Shift fast,
    // - / = zoom, , / . the menu shot picker's focus
    CampaignRenderer.PhotoHold PhotoHeld()
    {
        var k = _w.KeyboardState;
        var h = CampaignRenderer.PhotoHold.None;
        if (k.IsKeyDown(Keys.W)) h |= CampaignRenderer.PhotoHold.Forward;
        if (k.IsKeyDown(Keys.S)) h |= CampaignRenderer.PhotoHold.Back;
        if (k.IsKeyDown(Keys.A)) h |= CampaignRenderer.PhotoHold.Left;
        if (k.IsKeyDown(Keys.D)) h |= CampaignRenderer.PhotoHold.Right;
        if (k.IsKeyDown(Keys.Space)) h |= CampaignRenderer.PhotoHold.Up;
        if (k.IsKeyDown(Keys.LeftControl) || k.IsKeyDown(Keys.C)) h |= CampaignRenderer.PhotoHold.Down;
        if (k.IsKeyDown(Keys.Q)) h |= CampaignRenderer.PhotoHold.RollLeft;
        if (k.IsKeyDown(Keys.E)) h |= CampaignRenderer.PhotoHold.RollRight;
        if (k.IsKeyDown(Keys.LeftShift) || k.IsKeyDown(Keys.RightShift)) h |= CampaignRenderer.PhotoHold.Fast;
        if (k.IsKeyDown(Keys.Equal) || k.IsKeyDown(Keys.KeyPadAdd)) h |= CampaignRenderer.PhotoHold.ZoomIn;
        if (k.IsKeyDown(Keys.Minus) || k.IsKeyDown(Keys.KeyPadSubtract)) h |= CampaignRenderer.PhotoHold.ZoomOut;
        if (k.IsKeyDown(Keys.Comma)) h |= CampaignRenderer.PhotoHold.FocusNear;
        if (k.IsKeyDown(Keys.Period)) h |= CampaignRenderer.PhotoHold.FocusFar;
        return h;
    }

    // --script "<frame>:<key>,<frame>:click@<x>;<y>,<frame>:wheeldown,<frame>:text:<chars>,...": synthetic key presses (down
    // that frame, up the next), wheel notches, clicks and typed characters (no ',' in a text:)
    // through the same handlers, for scripted test runs of the menus and screens (dev builds)
    readonly List<(int Frame, string Action)> _script = new();
    readonly List<Keys> _scriptHeld = new();
    int _frame;
    int _scriptFire; // "fire": the game's left click held this many more frames (a replay test's "press FIRE to begin")
    // "photo:open" opens photo mode; "photo:Forward+RollLeft" holds those PhotoHold keys until "photo:none" (photo tests)
    CampaignRenderer.PhotoHold _scriptPhoto;
    // "freecam:Forward+Up" holds those replay free cam keys until "freecam:none"; "freecamlook:<dx>;<dy>" is a grabbed
    // mouse move of that many pixels (free cam tests)
    CampaignRenderer.FreeCamHold _scriptFreeCam;

    public void SetScript(string spec)
    {
        foreach (string part in spec.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            int colon = part.IndexOf(':');
            if (colon > 0 && int.TryParse(part[..colon], out int frame)) _script.Add((frame, part[(colon + 1)..]));
        }
    }

    public void AfterFrame()
    {
        _frame++;
        foreach (Keys held in _scriptHeld) OnKeyUp(new KeyboardKeyEventArgs(held, 0, 0, false));
        _scriptHeld.Clear();
        if (_scriptFire > 0) _scriptFire--;
        foreach ((int frame, string action) in _script)
        {
            if (frame != _frame) continue;
            Log.Info("MPHDesktop", $"script frame {frame}: {action}");
            if (action.StartsWith("click@", StringComparison.Ordinal))
            {
                string[] xy = action[6..].Split(';');
                float x = float.Parse(xy[0], System.Globalization.CultureInfo.InvariantCulture);
                float y = float.Parse(xy[1], System.Globalization.CultureInfo.InvariantCulture);
                ScriptClick(x, y);
            }
            else if (action.StartsWith("text:", StringComparison.Ordinal))
            {
                foreach (char c in action[5..]) OnText(c); // typed, as the window's TextInput
            }
            else if (action.StartsWith("photo:", StringComparison.Ordinal))
            {
                if (action == "photo:open") _app.Game?.OpenPhotoMode();
                else
                {
                    _scriptPhoto = CampaignRenderer.PhotoHold.None;
                    foreach (string name in action[6..].Split('+'))
                        if (Enum.TryParse(name, ignoreCase: true, out CampaignRenderer.PhotoHold h)) _scriptPhoto |= h;
                }
            }
            else if (action.StartsWith("freecamlook:", StringComparison.Ordinal))
            {
                string[] xy = action[12..].Split(';');
                _app.Game?.ReplayFreeCamLook(float.Parse(xy[0], System.Globalization.CultureInfo.InvariantCulture),
                    float.Parse(xy[1], System.Globalization.CultureInfo.InvariantCulture));
            }
            else if (action.StartsWith("freecam:", StringComparison.Ordinal))
            {
                _scriptFreeCam = CampaignRenderer.FreeCamHold.None;
                foreach (string name in action[8..].Split('+'))
                    if (Enum.TryParse(name, ignoreCase: true, out CampaignRenderer.FreeCamHold h)) _scriptFreeCam |= h;
            }
            else if (action.StartsWith("drop:", StringComparison.Ordinal))
            {
                _app.DroppedReplays(new[] { action[5..] }); // a file dropped on the window (replay import tests)
            }
            else if (action == "fire")
            {
                _scriptFire = 3;
            }
            else if (action is "wheelup" or "wheeldown")
            {
                KeyboardMouse.AddScroll(action == "wheelup" ? 1 : -1); // one notch, as OnMouseWheel in gameplay
            }
            else if (Enum.TryParse(action, ignoreCase: true, out Keys key))
            {
                OnKeyDown(new KeyboardKeyEventArgs(key, 0, 0, false));
                _scriptHeld.Add(key);
            }
        }
    }

    // a typed character (the window's TextInput, or a script's text:)
    void OnText(char c)
    {
        if (_app.TopScreen is FrontendRenderer front && front.Typing) front.Post(s => s.TypeChar(c)); // the name keyboard / keypad
        else if (_app.TopScreen is FrontendRenderer rules && c is >= '0' and <= '9') rules.Post(s => s.TypeChar(c)); // a digit on a rules page: its value keypad
        else if (_app.TopScreen is PageScreen page) page.Text(c);
        else if (_app.TopScreen is CampaignRenderer paused && paused.PauseMenuOpen && paused.PauseMenu?.Typing == true)
            paused.PauseMenuInput(p => p.TypeChar(c)); // the pause's name keyboard / the map report's note
        else if (_app.TopScreen is CampaignRenderer game && game.ChatLineOpen) game.ChatLineChar(c); // MatchChat.cs
        else if (_app.TopScreen is MapEditorScreen editor && editor.Typing != null) editor.TypeChar(c); // MAP SETTINGS name / author
    }

    void ScriptClick(float x, float y)
    {
        switch (_app.TopScreen)
        {
        case FrontendRenderer front: front.Post(s => s.TouchCanvas(x, y)); break;
        case CampaignRenderer game when game.PauseMenuOpen: game.PauseMenuInput(p => p.Touch(x, y)); break;
        case CampaignRenderer game when game.ShipMenuOpen: game.ShipTouch(x, y, 0); game.ShipTouch(x, y, 2); break;
        case PageScreen page: page.Click(x, y); break;
        }
    }

    // ---- keyboard ----

    // ---- the control customizer waiting for a button (RecompMenus.CaptureDevice) ----

    // "pad" / "keys" while the customizer on the top screen (the front end, or the campaign's pause overlay) waits
    string? CaptureDevice() => _app.TopScreen switch
    {
        FrontendRenderer front => front.CaptureDevice,
        CampaignRenderer game => game.PauseMenu?.CaptureDevice,
        _ => null,
    };

    void CaptureButton(string name)
    {
        switch (_app.TopScreen)
        {
        case FrontendRenderer front: front.Post(s => s.Recomp.CaptureInput(name)); break;
        case CampaignRenderer game: game.PauseMenuInput(p => p.CaptureInput(name)); break;
        }
    }

    void CancelCapture()
    {
        switch (_app.TopScreen)
        {
        case FrontendRenderer front: front.Post(s => s.Recomp.CancelCapture()); break;
        case CampaignRenderer game: game.PauseMenuInput(p => p.CancelCapture()); break;
        }
    }

    static string? MouseName(MouseButton b) => b switch
    {
        MouseButton.Left => "Mouse.Left", MouseButton.Right => "Mouse.Right", MouseButton.Middle => "Mouse.Middle",
        MouseButton.Button4 => "Mouse.Button4", MouseButton.Button5 => "Mouse.Button5", _ => null,
    };

    void OnKeyDown(KeyboardKeyEventArgs e)
    {
        if (e.Key is Keys.Enter or Keys.KeyPadEnter or Keys.Space) MenuHold.Key(true); // (HUD editor DRAW: held A draws)
        if (e.Key is Keys.Q or Keys.PageUp or Keys.E or Keys.PageDown) MenuHold.ShoulderKey(e.Key is Keys.E or Keys.PageDown, true, keyboard: true); // (DRAW: shape width / height)
        // the customizer waits: a key is the answer (the keyboard & mouse page), Esc keeps the buttons as they are
        if (CaptureDevice() is string device)
        {
            if (!e.IsRepeat)
            {
                if (e.Key == Keys.Escape) CancelCapture();
                else if (device == "keys") CaptureButton(e.Key.ToString());
            }
            return;
        }
        if ((e.Key == Keys.F11 || (e.Key == Keys.Enter && e.Alt)) && !e.IsRepeat)
        {
            _app.ToggleFullscreen();
            return;
        }
        switch (_app.TopScreen)
        {
        case FrontendRenderer front:
            if (front.Typing && TypingKey(e, back => front.Post(s => s.TypeKey(back)), () => front.Post(s => s.Press(MenuKeys.B)))) break;
            if (!e.IsRepeat) LobbyTalk(front, true, e.Key.ToString(), true);
            if (e.Key == Keys.Escape)
            {
                // (B, except on the title, where it asks to quit to the desktop: FrontendSession.PressEscape)
                if (!e.IsRepeat) front.Post(s => s.PressEscape());
                break;
            }
            MenuKey(e, key => front.Post(s => s.Press(key)), (dx, dy) => front.Post(s => s.Navigate(dx, dy)));
            break;
        case CampaignRenderer game:
            GameKeyDown(game, e);
            break;
        case PageScreen page:
            if (page is LobbyScreen lobby && lobby.WantsBackspace && e.Key == Keys.Backspace)
            {
                page.Key(e.Key);
                return;
            }
            page.Key(e.Key);
            if (e.Key == Keys.Escape || e.Key == Keys.Backspace)
            {
                if (!e.IsRepeat) page.Back();
                return;
            }
            MenuKey(e, key =>
            {
                if (key == MenuKeys.A) page.Press();
                else if (key == MenuKeys.B) page.Back();
            }, (dx, dy) => page.Move(dx, -dy));
            break;
        }
    }

    void OnKeyUp(KeyboardKeyEventArgs e)
    {
        if (e.Key is Keys.Enter or Keys.KeyPadEnter or Keys.Space) MenuHold.Key(false);
        if (e.Key is Keys.Q or Keys.PageUp or Keys.E or Keys.PageDown) MenuHold.ShoulderKey(e.Key is Keys.E or Keys.PageDown, false, keyboard: true);
        // a key let go while the customizer waits: the capture commits once every pressed key is up (combos)
        if (CaptureDevice() == "keys")
        {
            CaptureButton("-" + e.Key);
            return;
        }
        if (_app.TopScreen is FrontendRenderer front) LobbyTalk(front, true, e.Key.ToString(), false);
        if (_app.TopScreen is CampaignRenderer game)
        {
            if (e.Key == Keys.F3) game.StatusLineKey(false); // (CampaignRenderer.PcKeys.cs)
            game.ScreenKey(e.Key, false); // (always: a key let go anywhere is let go)
        }
    }

    // (owner 2026-11-05: V did nothing in an online lobby) a key or controller button bound to push to talk (RECOMP
    // SETTINGS > CONTROLS) talks in a lobby too, as Android's GameActivity.LobbyTalk; a match reads it itself (CampaignRenderer)
    static void LobbyTalk(FrontendRenderer front, bool keys, string name, bool down) => front.Post(s =>
    {
        if (Array.IndexOf(MphRecomp.Config.ControlBinds.Get(s.Settings, keys, MphRecomp.Config.ControlBinds.Talk), name) >= 0)
        {
            MphRecomp.Online.Voice.VoiceChat.HoldToTalk(down);
        }
    });

    // a replay's bar (MatchReplay.cs) reads the keyboard's own keys beside its buttons (CampaignRenderer.ScreenKey): Enter
    // presses the picked button, Space pause / play, Q / E 10 s back / forward, Z / C slower / faster, Y the camera, H hides
    // the bar and HUD, M CLIP, the arrows move along the bar. They no longer stand in for the controller's buttons (owner
    // 2026-12-18: keys never fake a controller)

    // the name keyboard / address keypad up (FrontendSession.Typing): characters come through TextInput (TypeChar), so
    // the letter keys don't move the focus or press X / Y / L / R; Backspace deletes (repeating), Enter is ENTER / OK, Esc
    // backs out (B: CANCEL); the arrows still move over the on-screen keys. True when the key was taken here.
    // (the pause's too: PauseOverlay.Typing)
    static bool TypingKey(KeyboardKeyEventArgs e, Action<bool> typeKey, Action back)
    {
        switch (e.Key)
        {
        case Keys.Up or Keys.Down or Keys.Left or Keys.Right:
            return false;
        case Keys.Backspace:
            typeKey(true);
            return true;
        case Keys.Enter or Keys.KeyPadEnter:
            if (!e.IsRepeat) typeKey(false);
            return true;
        case Keys.Escape:
            if (!e.IsRepeat) back();
            return true;
        default:
            return true; // (typed: TextInput)
        }
    }

    // the menus' keys: a press once, moves on every repeat (as a held D-pad on Android)
    static void MenuKey(KeyboardKeyEventArgs e, Action<MenuKeys> press, Action<int, int> navigate)
    {
        switch (e.Key)
        {
        case Keys.Up or Keys.W: navigate(0, 1); return;
        case Keys.Down or Keys.S: navigate(0, -1); return;
        case Keys.Left or Keys.A: navigate(-1, 0); return;
        case Keys.Right or Keys.D: navigate(1, 0); return;
        }
        if (e.IsRepeat) return;
        MenuKeys key = e.Key switch
        {
            Keys.Enter or Keys.KeyPadEnter or Keys.Space => MenuKeys.A,
            Keys.Escape or Keys.Backspace => MenuKeys.B,
            Keys.X => MenuKeys.X,
            Keys.Y => MenuKeys.Y,
            Keys.Q or Keys.PageUp => MenuKeys.L,
            Keys.E or Keys.PageDown => MenuKeys.R,
            Keys.Z => MenuKeys.L2, // (as on a replay's bar)
            Keys.C => MenuKeys.R2,
            Keys.Tab => MenuKeys.Start,
            _ => MenuKeys.None,
        };
        if (key != MenuKeys.None) press(key);
    }


    // can the map key open or close the map now (a replay: M is CLIP, MatchReplay reads it)
    static bool MapKeys(CampaignRenderer game) => !game.PauseMenuOpen && !game.ReplayPlaying;

    void GameKeyDown(CampaignRenderer game, KeyboardKeyEventArgs e)
    {
        game.KeyboardHints = true; // a replay bar names the keys (MatchReplay.cs)
        // an online match's typed chat (MatchChat.cs): Enter / T opens a line on the HUD; while it's open the keys are its
        if (game.ChatLineOpen)
        {
            if (e.Key is Keys.Enter or Keys.KeyPadEnter or Keys.Escape or Keys.Backspace)
                game.ChatLineKey(enter: e.Key is Keys.Enter or Keys.KeyPadEnter, escape: e.Key == Keys.Escape);
            return;
        }
        if (e.Key is Keys.Enter or Keys.KeyPadEnter or Keys.T && game.TouchChat && !game.PauseMenuOpen)
        {
            if (!e.IsRepeat) game.OpenMatchChat();
            return;
        }
        // a replay's theater director (MatchReplay.Director.cs): T its row of the bar, K a camera key from the view as it is
        if (e.Key is Keys.T or Keys.K && game.ReplayPlaying && !game.PauseMenuOpen)
        {
            if (!e.IsRepeat) game.ReplayHotkeyPress(e.Key == Keys.T ? CampaignRenderer.ReplayHotkey.DirectorRow : CampaignRenderer.ReplayHotkey.AddKey);
            return;
        }
        if (e.Key == Keys.Escape)
        {
            if (!e.IsRepeat) game.BackPressed(); // Android's Back: B on the game's screens, else the pause menu
            return;
        }
        if (game.PhotoOpen)
        {
            // photo mode (CampaignRenderer.PhotoMode.cs): the held keys are read in Poll; Enter / F12 save a shot
            if (e.IsRepeat) return;
            if (e.Key is Keys.Enter or Keys.KeyPadEnter or Keys.F12) game.PhotoKeyPress(CampaignRenderer.PhotoPress.Shot);
            else if (e.Key == Keys.R) game.PhotoKeyPress(CampaignRenderer.PhotoPress.Reset);
            else if (e.Key == Keys.H) game.PhotoKeyPress(CampaignRenderer.PhotoPress.Hide);
            // the menu shot picker's depth of field (CampaignRenderer.MenuShotPick.cs; ignored elsewhere)
            else if (e.Key == Keys.F) game.PhotoKeyPress(CampaignRenderer.PhotoPress.AutoFocus);
            else if (e.Key == Keys.D9) game.PhotoKeyPress(CampaignRenderer.PhotoPress.BlurDown);
            else if (e.Key == Keys.D0) game.PhotoKeyPress(CampaignRenderer.PhotoPress.BlurUp);
            else if (e.Key == Keys.D7) game.PhotoKeyPress(CampaignRenderer.PhotoPress.RangeDown);
            else if (e.Key == Keys.D8) game.PhotoKeyPress(CampaignRenderer.PhotoPress.RangeUp);
            return;
        }
        if (e.Key == Keys.F12 && !game.PauseMenuOpen && !MphRecomp.Config.RecompSettings.PublicBuild) // (with photo mode: after the fixes-only release)
        {
            if (!e.IsRepeat) game.TakeScreenshot(); // a screenshot of the game as it is (no menus), into Screenshots
            return;
        }
        // Tab is the keyboard SCOREBOARD key since 2026-10-11 (KeyboardMouseInput); Esc opens the pause menu
        if (MapKeys(game) && KeyboardMouse.MapPress(e.Key, _w.KeyboardState.IsKeyDown, _w.MouseState.IsButtonDown))
        {
            if (!e.IsRepeat) game.SelectPressed(); // the map (M unless moved: CONTROLS > BUTTONS)
            // (closing the map it does nothing else there; elsewhere a key that is also a screen's own, Space on a
            // cutscene, still reaches it below)
            if (game.MapOpen) return;
        }
        if (game.PauseMenuOpen)
        {
            if (game.PauseMenu?.Typing == true && TypingKey(e, back => game.PauseMenuInput(p => p.TypeKey(back)), () => game.PauseMenuInput(p => p.Press(MenuKeys.B))))
                return;
            MenuKey(e, key => game.PauseMenuInput(p => p.Press(key)), (dx, dy) => game.PauseMenuInput(p => p.Navigate(dx, dy)));
            return;
        }
        // F3 / F4 call their own jobs, never the controller's L3 / R3 (owner 2026-12-18: F4 as R3 was push to talk, and
        // Alt+F4 while talking closed a player's game): F3 the status line, F4 a replay's free cam or a solo run's
        // camera, either one the PRIME map's report (CampaignRenderer.PcKeys.cs)
        if (e.Key == Keys.F3)
        {
            if (!e.IsRepeat) game.StatusLineKey(true);
            return;
        }
        if (e.Key == Keys.F4)
        {
            if (!e.IsRepeat) game.CameraKey();
            return;
        }
        // the game's own screens (the map, the ship pages, a cutscene, a replay's bar, the dev pause) and, in play, the dev
        // placers read the keyboard's own held keys, beside their controller buttons (CampaignRenderer.PcKeys.cs); in play
        // the arrows are keyboard binds of their own (KeyboardMouseInput.FixedArrow)
        game.ScreenKey(e.Key, true);
    }

    // ---- mouse ----

    void OnMouseDown(MouseButtonEventArgs e)
    {
        _clickedIn = true;
        if (CaptureDevice() is string device)
        {
            // a mouse button is the answer on the keyboard & mouse page; waiting for a controller button, a click is a
            // touch elsewhere: it keeps the buttons as they are
            if (device == "keys" && MouseName(e.Button) is string name) CaptureButton(name);
            else if (device == "pad") CancelCapture();
            return;
        }
        float x = _w.MouseState.X, y = _w.MouseState.Y;
        switch (_app.TopScreen)
        {
        case FrontendRenderer front:
            if (e.Button == MouseButton.Left) front.Post(s => s.TouchCanvas(x, y, 0)); // the DS touch screen (a drag scrolls settings)
            else if (e.Button == MouseButton.Right) front.Post(s => s.Press(MenuKeys.B));
            break;
        case CampaignRenderer game:
            game.KeyboardHints = true;
            if (game.PhotoOpen)
            {
                if (e.Button == MouseButton.Left) game.PhotoKeyPress(CampaignRenderer.PhotoPress.Shot);
                else if (e.Button == MouseButton.Right) game.PhotoKeyPress(CampaignRenderer.PhotoPress.Back);
                break;
            }
            if (MapKeys(game) && KeyboardMouse.MapPress(e.Button, _w.KeyboardState.IsKeyDown, _w.MouseState.IsButtonDown))
            {
                game.SelectPressed(); // the map on a mouse button
                if (game.MapOpen) break;
            }
            if (_captured) break; // playing: KeyboardMouseInput reads the buttons
            if (game.DialogUp && !game.PauseMenuOpen && !game.MapOpen && !game.ShipMenuOpen)
            {
                // a dialog's OK / YES / NO / page arrows (CampaignRenderer.DialogTouch.cs)
                if (e.Button is MouseButton.Left or MouseButton.Right) game.DialogClick(x, y, e.Button == MouseButton.Right);
                break;
            }
            if (e.Button != MouseButton.Left)
            {
                if (e.Button == MouseButton.Right && game.PauseMenuOpen) game.PauseMenuInput(p => p.Press(MenuKeys.B));
                break;
            }
            if (game.PauseMenuOpen) game.PauseMenuInput(p => p.Touch(x, y, 0));
            else if (game.ReplayPlaying && !game.MatchOver) game.ReplayTouch(x, y, 0); // the replay bar (MatchReplay.cs)
            else if (game.MapOpen) game.MapTouch(x, y, 0);
            else if (game.ShipMenuOpen) game.ShipTouch(x, y, 0);
            else if (game.ShipPanelUp)
            {
                // the save prompt's YES / NO, game over's rows: a click on one chooses it
                if (_app.PanelLineAt(x, y) is { } hit) game.ShipPanelTap(hit.Text, hit.Line);
            }
            else if (!game.InGameplay) game.ScreenClick(true); // a cutscene or a ship page: a click is their OK (skips, next)
            // (in gameplay and not yet grabbed this is the click that brought the window back: not a jump)
            break;
        case PageScreen page:
            if (e.Button == MouseButton.Left) page.Click(x, y);
            else if (e.Button == MouseButton.Right) page.Back();
            break;
        }
    }

    void OnMouseUp(MouseButtonEventArgs e)
    {
        if (CaptureDevice() == "keys")
        {
            if (MouseName(e.Button) is string name) CaptureButton("-" + name);
            return;
        }
        if (_app.TopScreen is FrontendRenderer front && e.Button == MouseButton.Left)
        {
            float fx = _w.MouseState.X, fy = _w.MouseState.Y;
            front.Post(s => s.TouchCanvas(fx, fy, 2)); // (a click held on settings' rows lands here)
            return;
        }
        if (_app.TopScreen is not CampaignRenderer game || e.Button != MouseButton.Left) return;
        // (a click is let go even when the mouse was grabbed since it went down, or it stays held on the next ship page)
        if (_captured)
        {
            game.ScreenClick(false);
            return;
        }
        float x = _w.MouseState.X, y = _w.MouseState.Y;
        if (game.PauseMenuOpen) game.PauseMenuInput(p => p.Touch(x, y, 2));
        else if (game.MapOpen) game.MapTouch(x, y, 2);
        else if (game.ShipMenuOpen) game.ShipTouch(x, y, 2);
        else if (game.ReplayPlaying) game.ReplayTouch(x, y, 2);
        game.ScreenClick(false);
    }

    void OnMouseMove(MouseMoveEventArgs e)
    {
        switch (_app.TopScreen)
        {
        case FrontendRenderer front when _w.MouseState.IsButtonDown(MouseButton.Left):
            front.Post(s => s.TouchCanvas(e.X, e.Y, 1)); // a held click drags settings and CONTROLS
            break;
        case CampaignRenderer game:
            if (_captured)
            {
                OpenTK.Mathematics.Vector2 d = e.Position - _aimFrom; // (see _aimFrom: the same as e.Delta but right after a grab)
                _aimFrom = e.Position;
                if ((d - e.Delta).LengthSquared > 4)
                {
                    Log.Info("MPHDesktop", $"mouse: a {e.DeltaX:0},{e.DeltaY:0} px jump from before the grab left out (aim moved {d.X:0},{d.Y:0})");
                }
                if (game.ReplayPlaying) game.ReplayFreeCamLook(d.X, d.Y); // (grabbed in a replay only for the free cam's look)
                else game.Pad.AddAim(d.X, d.Y); // MphRead's mouse units: one per pixel
            }
            else if (_w.MouseState.IsButtonDown(MouseButton.Left))
            {
                if (game.PauseMenuOpen) game.PauseMenuInput(p => p.Touch(e.X, e.Y, 1)); // drags scroll settings
                else if (game.MapOpen) game.MapTouch(e.X, e.Y, 1); // drags turn the map
                else if (game.ShipMenuOpen) game.ShipTouch(e.X, e.Y, 1); // the ship's slider and weapon drags
                else if (game.ReplayPlaying) game.ReplayTouch(e.X, e.Y, 1); // the replay bar's scrub drag
            }
            break;
        case PageScreen page:
            page.Hover(e.X, e.Y);
            break;
        }
    }

    void OnMouseWheel(MouseWheelEventArgs e)
    {
        if (CaptureDevice() == "keys")
        {
            CaptureButton(e.OffsetY > 0 ? "Wheel.Up" : "Wheel.Down");
            return;
        }
        switch (_app.TopScreen)
        {
        case FrontendRenderer front:
            front.Post(s => s.ScrollWheel(e.OffsetY)); // settings and CONTROLS scroll
            break;
        case CampaignRenderer game:
            if (game.PhotoOpen)
            {
                game.PhotoWheel(e.OffsetY); // photo mode's zoom
            }
            else if (_captured && !game.ReplayPlaying)
            {
                KeyboardMouse.AddScroll(e.OffsetY); // MphRead: wheel up / down = previous / next weapon
                if (e.OffsetY != 0 && !game.PauseMenuOpen && KeyboardMouse.MapPressWheel(e.OffsetY > 0)) game.SelectPressed(); // (opens it; on the map the wheel zooms)
            }
            else if (game.PauseMenuOpen)
            {
                game.PauseMenuInput(p => p.ScrollWheel(e.OffsetY)); // settings and CONTROLS scroll
            }
            else if (game.MapOpen)
            {
                // the map zooms with the wheel (CampaignRenderer.MapWheel: up as L, down as R, its own call)
                game.MapWheel(e.OffsetY > 0 ? -1 : 1);
                _wheelFrames = 4;
            }
            break;
        case PageScreen page:
            page.Wheel(e.OffsetY);
            break;
        }
    }

    // ---- gamepads (the first one connected) ----

    static int Step(float v, float threshold) => v >= threshold ? 1 : v <= -threshold ? -1 : 0;

    // GLFW's gamepad layout (SDL's database: Xbox names)
    enum GamepadButton { A, B, X, Y, LeftBumper, RightBumper, Back, Start, Guide, LeftThumb, RightThumb, DPadUp, DPadRight, DPadDown, DPadLeft }
    enum GamepadAxis { LeftX, LeftY, RightX, RightY, LeftTrigger, RightTrigger }

    readonly bool[] _now = new bool[15];
    readonly float[] _axes = new float[6];

    // a gamepad was there at the last poll (the settings tabs show L1 / R1 then: RecompMenus.PadConnected, Program.cs)
    public static volatile bool PadSeen;
    // a pad with a gyroscope was seen since launch (the GYRO settings show on a PC then: RecompMenus.PadGyro, Program.cs)
    public static volatile bool PadGyroSeen;

    // SDL3 reads the pads when SDL3.dll is in the app folder (D6a, Sdl3Pads.cs), else GLFW: one or the other, never both
    readonly Sdl3Pads? _sdl = Sdl3Pads.Open(Environment.GetCommandLineArgs());
    // CONTROLS > NINTENDO LAYOUT (D6c): the setting, re-read when the settings file changes (checked twice a second)
    string _padLayout = "auto";
    // CONTROLS > CONTROLLER IN BACKGROUND (support 2026-11-19): off (the default) = the pad reads as let go while the window
    // isn't focused, so another game's or app's presses don't drive this one; same re-read as the layout
    bool _padInBackground;
    // local play (issue 9): a window with its own assigned pad keeps reading it while unfocused; the one override of the gate below
    public static bool PadWhileUnfocused;
    DateTime _layoutStamp;
    long _layoutCheckAt;

    unsafe bool ReadGamepad()
    {
        bool seen = false, nintendo = false;
        ReadPadSettings();
        bool muted = !_w.IsFocused && !_padInBackground && !PadWhileUnfocused;
        if (_sdl != null)
        {
            _sdl.Motion = Gyro.Wanted && !muted ? Gyro : null; // (unfocused: the pad's gyro doesn't aim either)
            seen = _sdl.Read(_now, _axes);
            nintendo = _sdl.NintendoLabels;
            if (seen && _sdl.HasGyro) PadGyroSeen = true;
        }
        else
        {
            for (int jid = 0; jid <= 15 && !seen; jid++)
            {
                if (GLFW.JoystickIsGamepad(jid) && GLFW.GetGamepadState(jid, out GamepadState state))
                {
                    for (int i = 0; i < 15; i++) _now[i] = state.Buttons[i] != 0;
                    for (int i = 0; i < 6; i++) _axes[i] = state.Axes[i];
                    string name = GLFW.GetGamepadName(jid) ?? "";
                    nintendo = name.Contains("Nintendo") || name.Contains("Pro Controller") || name.Contains("Joy-Con")
                        || name.Contains("GameCube");
                    seen = true;
                }
            }
        }
        // both readers give Xbox positions (A = the bottom button); by letter, a Nintendo pad's A is the right one
        if (seen && PadLayoutOn(nintendo))
        {
            (_now[(int)GamepadButton.A], _now[(int)GamepadButton.B]) = (_now[(int)GamepadButton.B], _now[(int)GamepadButton.A]);
            (_now[(int)GamepadButton.X], _now[(int)GamepadButton.Y]) = (_now[(int)GamepadButton.Y], _now[(int)GamepadButton.X]);
        }
        if (seen && muted)
        {
            // as if let go: held buttons and sticks release on the next poll (PollGamepad's edges), nothing new presses
            Array.Clear(_now);
            Array.Clear(_axes);
            _axes[(int)GamepadAxis.LeftTrigger] = _axes[(int)GamepadAxis.RightTrigger] = -1; // (a trigger at rest reads -1)
        }
        return PadSeen = seen;
    }

    bool PadLayoutOn(bool nintendo) => _padLayout switch { "on" => true, "off" => false, _ => nintendo };

    void ReadPadSettings()
    {
        long now = Environment.TickCount64;
        if (now >= _layoutCheckAt)
        {
            _layoutCheckAt = now + 500;
            try
            {
                DateTime stamp = File.Exists(DesktopPaths.Settings) ? File.GetLastWriteTimeUtc(DesktopPaths.Settings) : default;
                if (stamp != _layoutStamp)
                {
                    _layoutStamp = stamp;
                    MphRecomp.Config.RecompSettings s = MphRecomp.Config.RecompSettings.Load(DesktopPaths.Settings);
                    _padLayout = s.PadLayout;
                    _padInBackground = s.PadInBackground;
                }
            }
            catch (IOException)
            {
                // being saved: next time
            }
        }
    }

    void PollGamepad()
    {
        if (!ReadGamepad()) return;
        bool[] now = _now;
        MenuHold.Pad(now[(int)GamepadButton.A]); // (HUD editor DRAW: held A draws)
        MenuHold.Shoulders(now[(int)GamepadButton.LeftBumper], now[(int)GamepadButton.RightBumper]); // (and L / R held: shape width / height)
        bool Btn(GamepadButton b) => now[(int)b];
        float Axis(GamepadAxis a) => _axes[(int)a];
        bool Pressed(GamepadButton b) => now[(int)b] && !_padPrev[(int)b];
        float lx = Axis(GamepadAxis.LeftX), ly = Axis(GamepadAxis.LeftY), rx = Axis(GamepadAxis.RightX), ry = Axis(GamepadAxis.RightY);
        float l2 = (Axis(GamepadAxis.LeftTrigger) + 1) / 2, r2 = (Axis(GamepadAxis.RightTrigger) + 1) / 2;
        int hx = (Btn(GamepadButton.DPadRight) ? 1 : 0) - (Btn(GamepadButton.DPadLeft) ? 1 : 0);
        int hy = (Btn(GamepadButton.DPadDown) ? 1 : 0) - (Btn(GamepadButton.DPadUp) ? 1 : 0); // +1 = down
        int sx = Step(lx, 0.6f), sy = Step(ly, 0.6f);
        MenuHold.Dir(hx != 0 ? hx : sx, -(hy != 0 ? hy : sy)); // (HUD editor DRAW: a held direction repeats the cursor)
        if (CaptureDevice() is string device)
        {
            // the customizer waits: on the controller page every press (a trigger past half way; Back = Select, a
            // customizer function since 2026-10-11) and every release goes to it ("-" + name), so held buttons make a
            // combo that commits once all are let go; Start keeps the buttons as they are. Nothing reaches the menu meanwhile.
            if (device == "pad")
            {
                bool any = false;
                void Send(bool down, bool was, string name)
                {
                    if (down && !was) { CaptureButton(name); any = true; }
                    else if (!down && was) CaptureButton("-" + name);
                }
                foreach ((GamepadButton b, PadButton pb) in PadMap) Send(now[(int)b], _padPrev[(int)b], pb.ToString());
                Send(Btn(GamepadButton.Back), _padPrev[(int)GamepadButton.Back], nameof(PadButton.Select));
                Send(l2 >= 0.5f, _prevL2 >= 0.5f, nameof(PadButton.L2));
                Send(r2 >= 0.5f, _prevR2 >= 0.5f, nameof(PadButton.R2));
                if (!any && Pressed(GamepadButton.Start)) CancelCapture();
            }
            else if (Pressed(GamepadButton.Start) || Pressed(GamepadButton.Back)) CancelCapture();
            _hatX = hx; _hatY = hy; _stickX = sx; _stickY = sy;
            _prevL2 = l2; _prevR2 = r2;
            Array.Copy(now, _padPrev, 15);
            return;
        }
        // once per push, like the game's menus on Android (the D-pad and the left stick)
        void Pushes(Action<int, int> move)
        {
            if (hx != _hatX && hx != 0) move(hx, 0);
            if (hy != _hatY && hy != 0) move(0, hy);
            if (sx != _stickX && sx != 0) move(sx, 0);
            if (sy != _stickY && sy != 0) move(0, sy);
        }
        switch (_app.TopScreen)
        {
        case FrontendRenderer front:
            Pushes((dx, dy) => front.Post(s => s.Navigate(dx, -dy)));
            int held = hx != 0 ? hx : sx, wasHeld = _hatX != 0 ? _hatX : _stickX;
            if (held != wasHeld) front.Post(s => s.HoldDirection(held)); // the match rules' arrows repeat while held (F1)
            if (MenuStick(ry)) front.Post(s => s.ScrollStick(ry));
            foreach ((GamepadButton b, PadButton pb) in PadMap)
            {
                if (now[(int)b] != _padPrev[(int)b]) LobbyTalk(front, false, pb.ToString(), now[(int)b]);
            }
            if (Btn(GamepadButton.Back) != _padPrev[(int)GamepadButton.Back]) LobbyTalk(front, false, nameof(PadButton.Select), Btn(GamepadButton.Back));
            if ((l2 >= 0.5f) != (_prevL2 >= 0.5f)) LobbyTalk(front, false, nameof(PadButton.L2), l2 >= 0.5f);
            if ((r2 >= 0.5f) != (_prevR2 >= 0.5f)) LobbyTalk(front, false, nameof(PadButton.R2), r2 >= 0.5f);
            foreach ((GamepadButton b, MenuKeys key) in MenuButtons)
            {
                if (Pressed(b)) front.Post(s => s.Press(key));
            }
            if (l2 >= 0.5f && _prevL2 < 0.5f) front.Post(s => s.Press(MenuKeys.L2)); // (CONTROLS' sub-tabs)
            if (r2 >= 0.5f && _prevR2 < 0.5f) front.Post(s => s.Press(MenuKeys.R2));
            break;
        case CampaignRenderer game:
            GamepadGame(game, now, Pressed, lx, ly, rx, ry, l2, r2, hx, hy, sx, sy);
            break;
        case PageScreen page:
            Pushes((dx, dy) => page.Move(dx, dy));
            if (Pressed(GamepadButton.A)) page.Press();
            if (Pressed(GamepadButton.B)) page.Back();
            if (page is CreditsScreen credits && Math.Abs(ry) > 0.3f) credits.ScrollBy(ry * 0.5f);
            break;
        }
        _hatX = hx; _hatY = hy; _stickX = sx; _stickY = sy;
        _prevL2 = l2; _prevR2 = r2;
        Array.Copy(now, _padPrev, 15);
    }

    // the right stick's up / down for the menus, sent when it changes (FrontendSession.ScrollStick scrolls while it's held)
    bool MenuStick(float ry)
    {
        if (Math.Abs(ry - _menuRy) <= 0.05f && (Math.Abs(ry) < 0.3f) == (Math.Abs(_menuRy) < 0.3f)) return false;
        _menuRy = ry;
        return true;
    }

    // the gamepad's buttons the game reads, as the hosts' PadButtons (the triggers are axes; Start / Back go on their own)
    static readonly (GamepadButton Button, PadButton Pad)[] PadMap =
    {
        (GamepadButton.A, PadButton.A), (GamepadButton.B, PadButton.B), (GamepadButton.X, PadButton.X),
        (GamepadButton.Y, PadButton.Y), (GamepadButton.LeftBumper, PadButton.L1), (GamepadButton.RightBumper, PadButton.R1),
        (GamepadButton.LeftThumb, PadButton.ThumbL), (GamepadButton.RightThumb, PadButton.ThumbR),
        (GamepadButton.DPadUp, PadButton.DpadUp), (GamepadButton.DPadDown, PadButton.DpadDown),
        (GamepadButton.DPadLeft, PadButton.DpadLeft), (GamepadButton.DPadRight, PadButton.DpadRight),
    };

    static readonly (GamepadButton, MenuKeys)[] MenuButtons =
    {
        (GamepadButton.A, MenuKeys.A), (GamepadButton.B, MenuKeys.B), (GamepadButton.X, MenuKeys.X), (GamepadButton.Y, MenuKeys.Y),
        (GamepadButton.Start, MenuKeys.Start), (GamepadButton.Back, MenuKeys.Select),
        (GamepadButton.LeftBumper, MenuKeys.L), (GamepadButton.RightBumper, MenuKeys.R),
    };

    // the Android CampaignActivity's controller handling, with GLFW's gamepad in place of Android's key and motion events
    void GamepadGame(CampaignRenderer game, bool[] now, Func<GamepadButton, bool> pressed, float lx, float ly, float rx, float ry,
        float l2, float r2, int hx, int hy, int sx, int sy)
    {
        if (pressed(GamepadButton.Start)) game.StartPressed();
        // Back = Select, held: the customizer's "map / scoreboard" unless moved -- the campaign's map (CampaignMap.MapFrame), a
        // match's live scoreboard (MatchChat.cs MatchScoreboardHeld)
        game.Pad.Set(PadButton.Select, now[(int)GamepadButton.Back]);
        bool l3 = now[(int)GamepadButton.LeftThumb], r3 = now[(int)GamepadButton.RightThumb];
        if ((pressed(GamepadButton.LeftThumb) && r3) || (pressed(GamepadButton.RightThumb) && l3)) game.ToggleGunMenu();
        if (game.PauseMenuOpen)
        {
            // the pause menu: buttons as menu keys, the D-pad and left stick move the focus once per push
            foreach ((GamepadButton b, MenuKeys key) in MenuButtons)
            {
                if (b is GamepadButton.Start or GamepadButton.Back) continue;
                if (pressed(b)) game.PauseMenuInput(p => p.Press(key));
            }
            if (l2 >= 0.5f && _prevL2 < 0.5f) game.PauseMenuInput(p => p.Press(MenuKeys.L2)); // (CONTROLS' sub-tabs)
            if (r2 >= 0.5f && _prevR2 < 0.5f) game.PauseMenuInput(p => p.Press(MenuKeys.R2));
            if (hx != _hatX && hx != 0) game.PauseMenuInput(p => p.Navigate(hx, 0));
            if (hy != _hatY && hy != 0) game.PauseMenuInput(p => p.Navigate(0, -hy));
            if (sx != _stickX && sx != 0) game.PauseMenuInput(p => p.Navigate(sx, 0));
            if (sy != _stickY && sy != 0) game.PauseMenuInput(p => p.Navigate(0, -sy));
            if (MenuStick(ry)) game.PauseMenuInput(p => p.ScrollStick(ry));
            return;
        }
        PadState pad = game.Pad;
        // each axis under its stick's dead zone is at rest (CONTROLS > AIM > STICKS, 15% by default; Core Input/StickShape.cs)
        pad.Lx = MphRecomp.Input.StickShape.Left(lx);
        pad.Ly = MphRecomp.Input.StickShape.Left(ly);
        pad.RawRx = rx;
        pad.RawRy = ry;
        pad.Rx = MphRecomp.Input.StickShape.Right(rx);
        pad.Ry = MphRecomp.Input.StickShape.Right(ry);
        pad.L2 = l2;
        pad.R2 = r2;
        foreach ((GamepadButton b, PadButton p) in PadMap)
        {
            bool down = now[(int)b];
            if (down != _padPrev[(int)b]) pad.Set(p, down);
            if (down && !_padPrev[(int)b]) game.KeyboardHints = false; // a replay bar names the pad's buttons
        }
        if (hx != 0 || hy != 0) game.KeyboardHints = false;
    }
}
