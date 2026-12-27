using Android.App;
using Android.Content;
using Android.Graphics;
using Android.Opengl;
using Android.OS;
using Android.Views;
using Android.Widget;
using System;
using MphRecomp.Frontend;
using MphRecomp.Multiplayer.Net;
using AppLog = MphRecomp.App.Platform.Log;

namespace MphRecomp.App;

// Campaign mode on Android: the shared CampaignRenderer (MphRecomp.App: MphRead's own adventure simulation and its draw
// list, the ship, map, movies, HUD, pause menu, and multiplayer matches) in a GLSurfaceView, with this device's own
// parts: the controller and keys, the Back button, the gyroscope (CampaignGyro.cs), the touch controls
// (MatchTouchOverlay.cs), the status line and the centred text panel. Intent extras are the launch args
// (CampaignRenderer.Create lists them).
//   am start -n com.mphrecomp.app/com.mphrecomp.app.CampaignActivity --es room UNIT2_LAND
[Activity(Name = "com.mphrecomp.app.CampaignActivity", Label = "mph-recomp campaign",
    Exported = BuildFlags.ExportDevActivities, ScreenOrientation = Android.Content.PM.ScreenOrientation.SensorLandscape,
    Theme = "@android:style/Theme.Black.NoTitleBar.Fullscreen",
    // as GameActivity: a controller connecting or the share sheet / credits (pause menu) returning must not restart the game
    ConfigurationChanges = Android.Content.PM.ConfigChanges.Orientation | Android.Content.PM.ConfigChanges.ScreenSize
        | Android.Content.PM.ConfigChanges.ScreenLayout | Android.Content.PM.ConfigChanges.Keyboard
        | Android.Content.PM.ConfigChanges.KeyboardHidden | Android.Content.PM.ConfigChanges.Navigation)]
public class CampaignActivity : Activity
{
    CampaignRenderer _renderer = null!;
    GLSurfaceView _view = null!;
    TextView _status = null!;

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        string ext = GetExternalFilesDir(null)?.AbsolutePath ?? FilesDir!.AbsolutePath;
        string settingsPath = System.IO.Path.Combine(ext, "recomp_settings.json");
        var args = new LaunchArgs(key => Intent?.GetStringExtra(key));
        // a match from the lobby's START was built during its lead-in (MatchPrebuild.cs); anything else is made here
        _renderer = MatchPrebuild.Take(args.Get(MatchSetupText.ArgName), args.Get("net")) ?? CampaignRenderer.Create(FilesDir!.AbsolutePath, ext, args);
        _view = new GLSurfaceView(this);
        _view.SetEGLContextClientVersion(3);
        // stencil: MphRead's translucency passes sort overlapping translucent surfaces with it
        _view.SetEGLConfigChooser(8, 8, 8, 8, 24, 8);
        _view.PreserveEGLContextOnPause = true;
        var screen = new GlScreenRenderer(_renderer);
        _view.SetRenderer(screen);
        _edges = TouchEdges.Attach(_view, screen); // (the pause menu's corner buttons and every touch below, as in the menus)
        var root = new FrameLayout(this);
        root.AddView(_view, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
        _status = new TextView(this) { TextSize = 12f, Text = _renderer.StatusTextOn ? "loading " + (args.Get("room") ?? "UNIT2_LAND") + "..." : "" }; // players: no debug line over the load (owner 11-06)
        _status.SetTextColor(Android.Graphics.Color.White);
        _status.SetShadowLayer(3f, 1f, 1f, Android.Graphics.Color.Black);
        _status.SetPadding(24, 16, 24, 16);
        root.AddView(_status, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
        { Gravity = GravityFlags.Top | GravityFlags.Left });
        _renderer.StatusSink = s => RunOnUiThread(() =>
        {
            _status.Text = s;
            PlaceStatus();
        });
        // FPS COUNTER, over everything; the status line starts under it at the top left
        _fps = FpsCounterView.Attach(this, root, screen, _edges);
        _fps.Changed = PlaceStatus;
        void PlaceStatus()
        {
            (int left, int top) = _edges?.TextInset() ?? (24, 16);
            _status.SetPadding(left, top + (_fps?.TopLeftHeight ?? 0), 24, 16);
        }
        PauseOverlay pause = _renderer.PauseMenu!;
        pause.DevTools += () => RunOnUiThread(() =>
        {
            StartActivity(new Intent(this, typeof(MainActivity)).PutExtra("dev", "1"));
            Finish();
        });
        // RECOMP SETTINGS > CREDITS / CRASH LOG from the pause menu: the front end's screens, over the paused game
        pause.Credits += () => RunOnUiThread(() => StartActivity(new Intent(this, typeof(CreditsActivity))));
        pause.ShareCrashLog += () => RunOnUiThread(() => GameActivity.ShareCrashLog(this));
        pause.ShareLog += () => RunOnUiThread(() => GameActivity.ShareLog(this));
        pause.SaveLog += () => RunOnUiThread(() => GameActivity.SaveLog(this));
        // gyro aim on top of the right stick (CampaignGyro.cs; RECOMP SETTINGS gyro rows, --es gyro on|zoom)
        CampaignGyro.Attach(this, _renderer, settingsPath, Intent);
        // the centred text panel (game over, match results) and leaving the game
        AttachPanel(root);
        // a LAN or online match: however the match screen closes (Select, Back, quit), the other devices hear BYE at once
        if (_renderer.NetSession is IDisposable session)
        {
            Application!.RegisterActivityLifecycleCallbacks(new CloseSessionOnDestroy(this, () => _renderer.NetSession ?? session));
            MatchWifiLock.Attach(this); // (Wi-Fi power save off while the match is in front: MatchWifiLock.cs)
        }
        // on-screen touch controls, on top of everything (MatchTouchOverlay.cs): RECOMP SETTINGS "touch controls"
        // auto|on|off (a match's --es touch overrides it), re-read whenever the pause menu resumes
        MatchTouchOverlay touch = MatchTouchOverlay.Attach(this, root, _renderer, Intent, settingsPath);
        pause.Resumed += () => RunOnUiThread(touch.ReloadSettings);
        // CONTROLS > TOUCH > EDIT TOUCH LAYOUT (TouchLayoutEditor.cs): this game's layout, over the paused game
        pause.EditTouchLayout += () => RunOnUiThread(() => OpenTouchEditor(root, touch, settingsPath));
        SetContentView(root);
        HideSystemUi();
        // a controller disconnecting releases what it held (PadRelease.cs)
        _padRelease = PadRelease.Attach(this, _renderer.Pad);
    }

    PadRelease? _padRelease;
    FpsCounterView? _fps;

    TextView? _panel; // the centred text panel (the ship's save prompt, game over, a match's results)

    // the panel's line (of its text, by newlines) under window pixel (x, y); null off its text
    int? PanelLine(float x, float y) => TextLine(_panel, x, y);

    // the line (of its text, by newlines) of text view p under the game's pixel (x, y); null off its text
    int? TextLine(TextView? p, float x, float y)
    {
        if (p == null || p.Visibility != ViewStates.Visible || p.Layout is not Android.Text.Layout layout)
        {
            return null;
        }
        if (_edges != null) (x, y) = _edges.ToWindow(x, y);
        var at = new int[2];
        p.GetLocationInWindow(at);
        float px = x - at[0] - p.TotalPaddingLeft, py = y - at[1] - p.TotalPaddingTop + p.ScrollY;
        if (px < 0 || py < 0 || px >= layout.Width || py >= layout.Height)
        {
            return null;
        }
        string text = p.Text ?? "";
        int start = Math.Min(layout.GetLineStart(layout.GetLineForVertical((int)py)), text.Length);
        return text.AsSpan(0, start).Count('\n');
    }

    void AttachPanel(FrameLayout root)
    {
        var panel = _panel = new TextView(this) { TextSize = 17f, Visibility = ViewStates.Gone };
        panel.SetTypeface(Typeface.Monospace, TypefaceStyle.Normal);
        panel.SetTextColor(Color.Rgb(200, 255, 220));
        panel.SetBackgroundColor(Color.Argb(215, 4, 18, 24));
        panel.SetPadding(48, 36, 48, 36);
        root.AddView(panel, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent)
        { Gravity = GravityFlags.Center });
        _renderer.ShipSink = text => RunOnUiThread(() =>
        {
            panel.Text = text;
            panel.Visibility = text.Length == 0 ? ViewStates.Gone : ViewStates.Visible;
        });
        // leaving goes to the main menus (not First Hunt's): QUIT's YES hands over to them at once (CampaignRenderer.LeaveForMenus.cs)
        _renderer.LeavesToMenus = Intent?.GetStringExtra("fhmenu") == null;
        _renderer.ExitSink = () => RunOnUiThread(() =>
        {
            // a First Hunt game started from its own menus (FirstHuntActivity) goes back to them
            // NoAnimation (here and in MainActivity's hand-on): Android's own window slide kept the game's last picture over
            // the finished menus for ~0.5 s (Odin, filmed 2026-12-24: RESULTS seen 0.8 s after the fade, 0.2 s without it)
            if (Intent?.GetStringExtra("fhmenu") == null)
                StartActivity(new Intent(this, typeof(MainActivity)).AddFlags(
                    ActivityFlags.ClearTop | ActivityFlags.SingleTop | ActivityFlags.NoAnimation));
            Finish();
        });
        // dev --es replayselftest: the match's saved replay opened in its place, seeked at once (MatchReplaySelfTest.cs)
        _renderer.SelfTestReplaySink = path => RunOnUiThread(() =>
        {
            StartActivity(new Intent(this, typeof(CampaignActivity)).PutExtra("replay", path).PutExtra("replayselftest", "seek")
                .PutExtra("gun", Intent?.GetStringExtra("gun")));
            Finish();
        });
        _renderer.ChatBoxRequested = () => RunOnUiThread(ShowChatBox); // an online match's typed chat (MatchChat.cs)
        _renderer.MapTextRequested = (hint, done) => RunOnUiThread(() => ShowNameBox(hint, done)); // PRIME map split reports
    }

    // the PRIME map's split report (PrimeMap.Report.cs): a name typed with the soft keyboard; done gets the text, or null
    // when cancelled (on this thread: the map picks it up on its next tick)
    void ShowNameBox(string hint, Action<string?> done)
    {
        var edit = new EditText(this) { Hint = hint };
        edit.SetSingleLine(true);
        edit.ImeOptions = Android.Views.InputMethods.ImeAction.Done;
        edit.SetFilters(new Android.Text.IInputFilter[] { new Android.Text.InputFilterLengthFilter(32) });
        string? typed = null;
        AlertDialog dialog = new AlertDialog.Builder(this)
            .SetView(edit)!
            .SetPositiveButton("OK", (_, _) => typed = edit.Text)!
            .SetNegativeButton("CANCEL", (_, _) => { })!
            .Create()!;
        edit.EditorAction += (_, e) =>
        {
            e.Handled = e.ActionId == Android.Views.InputMethods.ImeAction.Done
                || e.Event?.KeyCode is Keycode.Enter && e.Event.Action == KeyEventActions.Down;
            if (!e.Handled) return;
            typed = edit.Text;
            dialog.Dismiss();
        };
        dialog.DismissEvent += (_, _) =>
        {
            done(typed);
            HideSystemUi();
        };
        dialog.Window!.SetGravity(GravityFlags.Top);
        dialog.Window.SetSoftInputMode(SoftInput.StateAlwaysVisible);
        dialog.Show();
        edit.RequestFocus();
    }

    // an online match's typed chat (Social O7, MatchChat.cs: a short Select / CHAT tap): one line with the soft keyboard, at the
    // top so the match stays in view; the match runs on underneath (the player stands still while it's open)
    void ShowChatBox()
    {
        var edit = new EditText(this) { Hint = "say something" };
        edit.SetSingleLine(true);
        edit.ImeOptions = Android.Views.InputMethods.ImeAction.Send;
        edit.SetFilters(new Android.Text.IInputFilter[] { new Android.Text.InputFilterLengthFilter(MphRecomp.Online.ChatReq.MaxChat) });
        string? sent = null;
        AlertDialog dialog = new AlertDialog.Builder(this)
            .SetView(edit)!
            .SetPositiveButton("SEND", (_, _) => sent = edit.Text)!
            .SetNegativeButton("CANCEL", (_, _) => { })!
            .Create()!;
        edit.EditorAction += (_, e) =>
        {
            e.Handled = e.ActionId == Android.Views.InputMethods.ImeAction.Send
                || e.Event?.KeyCode is Keycode.Enter && e.Event.Action == KeyEventActions.Down;
            if (!e.Handled) return;
            sent = edit.Text;
            dialog.Dismiss();
        };
        dialog.DismissEvent += (_, _) =>
        {
            _renderer.SendTypedChat(sent);
            HideSystemUi();
        };
        dialog.Window!.SetGravity(GravityFlags.Top);
        dialog.Window.SetSoftInputMode(SoftInput.StateAlwaysVisible);
        dialog.Show();
        edit.RequestFocus();
    }

    // leaving (home, the recents screen, a dialog activity on top) releases every held stick / button, as Desktop's
    // DesktopInput.Release: Android sends no key-up for a button still down when it pauses (PadRelease.cs)
    protected override void OnPause()
    {
        base.OnPause(); _view.OnPause(); _renderer.PauseAudio(); _renderer.Pad.Clear(); MphRecomp.Frontend.FrontendSession.CloudFlush("app paused");
        _refresh?.Stop(); _refresh = null;
        // leaving for good: the game's scene goes now, with its GL thread paused, not in OnDestroy, which Android runs
        // after the menus are back (owner 11-21: the arena background loaded under the match's teardown, its sound
        // shut down under it, and Samus showed). The next activity's OnResume waits for this
        if (IsFinishing) _renderer.Shutdown();
    }
    protected override void OnResume() { base.OnResume(); MphRecomp.Frontend.FrontendSession.CloudResume(); _view.OnResume(); _renderer.ResumeAudio(); _refresh?.Stop(); _refresh = DisplayRefresh.Ask(this, askMode: !BuildFlags.Public); } // (public: no mode ask, as 0.5.3 (issue 13 paused); the refresh read for the paced clock, owner 12-06)
    DisplayRefresh? _refresh; // the screen's top refresh, and the game clock told what it runs at (DisplayRefresh.cs)
    protected override void OnDestroy() { _padRelease?.Detach(); _renderer.Shutdown(); _renderer.DisposeAudio(); base.OnDestroy(); }

    public override void OnWindowFocusChanged(bool hasFocus)
    {
        base.OnWindowFocusChanged(hasFocus);
        if (hasFocus) HideSystemUi();
        else _renderer.Pad.Clear(); // the notification shade, a system dialog: nothing stays held (PadRelease.cs)
    }

    void HideSystemUi() => Window!.DecorView.SystemUiVisibility = (StatusBarVisibility)(
        SystemUiFlags.ImmersiveSticky | SystemUiFlags.HideNavigation | SystemUiFlags.Fullscreen |
        SystemUiFlags.LayoutStable | SystemUiFlags.LayoutHideNavigation | SystemUiFlags.LayoutFullscreen);

    int _menuHatX, _menuHatY, _menuStickX, _menuStickY;
    float _menuTrigL, _menuTrigR; // the triggers while the pause menu is open (the control customizer's capture)
    readonly MenuTriggerKey _menuL2 = new(MenuKeys.L2), _menuR2 = new(MenuKeys.R2); // L2 / R2 pulled, as menu keys

    // L2 / R2 as menu keys (CONTROLS' sub-tabs, owner 2026-10-24): one press per pull, whether the pad sends a trigger as
    // a button, an axis or both (the Odin's "both" trigger mode: the button and the axis each come and go on their own,
    // so the trigger is down while either is, owner 2026-10-24: "pressing the trigger makes several tab/page changes");
    // the axis lets go a little lower than it presses, so one resting near half way doesn't repeat
    internal sealed class MenuTriggerKey
    {
        readonly MenuKeys _key;
        bool _button, _axis, _down;

        public MenuTriggerKey(MenuKeys key) => _key = key;

        public void Button(bool down, Action<MenuKeys> press)
        {
            _button = down;
            Update(press);
        }

        public void Axis(float v, Action<MenuKeys> press)
        {
            _axis = v >= (_axis ? 0.3f : 0.5f);
            Update(press);
        }

        void Update(Action<MenuKeys> press)
        {
            bool down = _button || _axis;
            if (down && !_down) press(_key);
            _down = down;
        }
    }

    void MenuPress(MenuKeys k) => _renderer.PauseMenuInput(p => p.Press(k));
    float _menuStickRy; // the right stick's up / down there: scrolls settings and CONTROLS (PauseOverlay.ScrollStick)

    static int Step(float v, float threshold) => v >= threshold ? 1 : v <= -threshold ? -1 : 0;

    // the touch layout editor, while it's up: nothing else takes input (Back = its CANCEL)
    TouchLayoutEditor? _touchEditor;

    void OpenTouchEditor(FrameLayout root, MatchTouchOverlay touch, string settingsPath)
    {
        if (_touchEditor != null) return;
        TouchLayoutEditor editor = null!;
        editor = new TouchLayoutEditor(this, touch.Campaign, settingsPath, allowSwitch: false, saved =>
        {
            root.Post(() => root.RemoveView(editor)); // (not mid its own touch event)
            _touchEditor = null;
            _renderer.PauseMenuInput(p => p.EditDone()); // the pause menu again, its settings re-read
            if (saved) touch.ReloadSettings();
        });
        _touchEditor = editor;
        root.AddView(editor, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.MatchParent, ViewGroup.LayoutParams.MatchParent));
    }

    public override bool OnGenericMotionEvent(MotionEvent? e)
    {
        if (_touchEditor != null) return true;
        if (e != null && e.Source.HasFlag(InputSourceType.Joystick) && e.Action == MotionEventActions.Move)
        {
            if (_renderer.PauseMenuOpen)
            {
                // the pause menu: D-pad (a HAT axis on the Odin) and left stick move the focus, once per push
                int hx = Step(e.GetAxisValue(Axis.HatX), 0.5f), hy = Step(e.GetAxisValue(Axis.HatY), 0.5f);
                int sx = Step(e.GetAxisValue(Axis.X), 0.6f), sy = Step(e.GetAxisValue(Axis.Y), 0.6f);
                MenuHold.Dir(hx != 0 ? hx : sx, -(hy != 0 ? hy : sy)); // (HUD editor DRAW: a held direction repeats the cursor)
                float l2 = e.GetAxisValue(Axis.Ltrigger), r2 = e.GetAxisValue(Axis.Rtrigger);
                if (_renderer.PauseMenu?.CaptureDevice != null)
                {
                    // the control customizer's capture: a trigger past half way, or a D-pad push (HAT on the Odin)
                    CaptureAxes(name => _renderer.PauseMenuInput(p => p.CaptureInput(name)), l2, r2, hx, hy,
                        _menuTrigL, _menuTrigR, _menuHatX, _menuHatY);
                    _menuHatX = hx; _menuHatY = hy; _menuStickX = sx; _menuStickY = sy; _menuTrigL = l2; _menuTrigR = r2;
                    return true;
                }
                _menuL2.Axis(l2, MenuPress);
                _menuR2.Axis(r2, MenuPress);
                _menuTrigL = l2; _menuTrigR = r2;
                float ry = e.GetAxisValue(Axis.Rz);
                if (Math.Abs(ry - _menuStickRy) > 0.05f || (Math.Abs(ry) < 0.3f) != (Math.Abs(_menuStickRy) < 0.3f))
                {
                    _menuStickRy = ry;
                    _renderer.PauseMenuInput(p => p.ScrollStick(ry));
                }
                if (hx != _menuHatX && hx != 0) _renderer.PauseMenuInput(p => p.Navigate(hx, 0));
                if (hy != _menuHatY && hy != 0) _renderer.PauseMenuInput(p => p.Navigate(0, -hy));
                if (sx != _menuStickX && sx != 0) _renderer.PauseMenuInput(p => p.Navigate(sx, 0));
                if (sy != _menuStickY && sy != 0) _renderer.PauseMenuInput(p => p.Navigate(0, -sy));
                _menuHatX = hx; _menuHatY = hy; _menuStickX = sx; _menuStickY = sy;
                return true;
            }
            PadState pad = _renderer.Pad;
            // each axis under its stick's dead zone is at rest (CONTROLS > AIM > STICKS, 15% by default; Core Input/StickShape.cs)
            pad.Lx = MphRecomp.Input.StickShape.Left(e.GetAxisValue(Axis.X));
            pad.Ly = MphRecomp.Input.StickShape.Left(e.GetAxisValue(Axis.Y));
            pad.RawRx = e.GetAxisValue(Axis.Z);
            pad.RawRy = e.GetAxisValue(Axis.Rz);
            pad.Rx = MphRecomp.Input.StickShape.Right(pad.RawRx);
            pad.Ry = MphRecomp.Input.StickShape.Right(pad.RawRy);
            pad.L2 = e.GetAxisValue(Axis.Ltrigger);
            pad.R2 = e.GetAxisValue(Axis.Rtrigger);
            // this Odin reports the D-pad as a HAT axis, not KEYCODE_DPAD_*
            pad.HatX = e.GetAxisValue(Axis.HatX);
            pad.HatY = e.GetAxisValue(Axis.HatY);
            return true;
        }
        return base.OnGenericMotionEvent(e);
    }

    // the customizer's capture from the motion axes: each trigger crossing half way and each D-pad (HAT) push is a press,
    // and going back is its release ("-" + name), so held buttons make a combo that commits once all are let go
    internal static void CaptureAxes(Action<string> send, float l2, float r2, int hx, int hy, float prevL2, float prevR2,
        int prevHx, int prevHy)
    {
        if ((l2 >= 0.5f) != (prevL2 >= 0.5f)) send(l2 >= 0.5f ? "L2" : "-L2");
        if ((r2 >= 0.5f) != (prevR2 >= 0.5f)) send(r2 >= 0.5f ? "R2" : "-R2");
        if (hx != prevHx)
        {
            if (prevHx != 0) send(prevHx > 0 ? "-DpadRight" : "-DpadLeft");
            if (hx != 0) send(hx > 0 ? "DpadRight" : "DpadLeft");
        }
        if (hy != prevHy)
        {
            if (prevHy != 0) send(prevHy > 0 ? "-DpadDown" : "-DpadUp");
            if (hy != 0) send(hy > 0 ? "DpadDown" : "DpadUp");
        }
    }

    // the controller buttons the game reads (Start, Select and Back are handled on their own)
    internal static PadButton? PadFor(Keycode k) => k switch
    {
        Keycode.ButtonA => PadButton.A,
        Keycode.ButtonB => PadButton.B,
        Keycode.ButtonX => PadButton.X,
        Keycode.ButtonY => PadButton.Y,
        Keycode.ButtonL1 => PadButton.L1,
        Keycode.ButtonR1 => PadButton.R1,
        Keycode.ButtonL2 => PadButton.L2,
        Keycode.ButtonR2 => PadButton.R2,
        Keycode.ButtonThumbl => PadButton.ThumbL,
        Keycode.ButtonThumbr => PadButton.ThumbR,
        Keycode.DpadUp => PadButton.DpadUp,
        Keycode.DpadDown => PadButton.DpadDown,
        Keycode.DpadLeft => PadButton.DpadLeft,
        Keycode.DpadRight => PadButton.DpadRight,
        // the AYN Odin's rear buttons, with M1 / M2 on "Default" in the Odin's own settings (set to a front button there they
        // arrive as that button)
        Keycode.ButtonC => PadButton.M1,
        Keycode.ButtonZ => PadButton.M2,
        _ => null,
    };

    // the Odin's own rear buttons (its built-in controller, 2020:0112): the menus don't use them. Not taken, Android turns
    // button C / Z into a D-pad centre press, which the menus read as A. Another controller's keep that: on some, C and Z
    // are front buttons (a Switch-order pad's A is button C)
    internal static bool RearButton(Keycode k, KeyEvent? e) => k is Keycode.ButtonC or Keycode.ButtonZ
        && e?.Device is { VendorId: 0x2020, ProductId: 0x0112 };

    public override bool OnKeyDown(Keycode keyCode, KeyEvent? e)
    {
        if (keyCode is Keycode.ButtonA or Keycode.DpadCenter or Keycode.Enter) MenuHold.Pad(true); // (HUD editor DRAW: held A draws)
        if (keyCode is >= Keycode.DpadUp and <= Keycode.DpadRight) MenuHold.DpadKey(keyCode - Keycode.DpadUp, true); // (and a held D-pad repeats)
        if (keyCode is Keycode.ButtonL1 or Keycode.ButtonR1) MenuHold.ShoulderKey(keyCode == Keycode.ButtonR1, true); // (and L / R held: shape width / height)
        if (_touchEditor != null)
        {
            if (e?.RepeatCount == 0 && keyCode is Keycode.Back or Keycode.Escape or Keycode.ButtonB) _touchEditor.Back();
            return true;
        }
        // the control customizer (from the ship's OPTIONS or RECOMP SETTINGS) waits for a controller button: every
        // press and release goes to it, held buttons make a combo (Select and R3 too since 2026-10-11), Back / Start keep the buttons as
        // they are
        if (_renderer.PauseMenu?.CaptureDevice != null)
        {
            if (e?.RepeatCount == 0)
            {
                if ((keyCode == Keycode.ButtonSelect ? PadButton.Select : PadFor(keyCode)) is PadButton b)
                {
                    string name = b.ToString();
                    _renderer.PauseMenuInput(p => p.CaptureInput(name));
                }
                else if (keyCode is Keycode.Back or Keycode.ButtonStart)
                {
                    _renderer.PauseMenuInput(p => p.CancelCapture());
                }
            }
            // volume, power, screenshot and other system keys still reach Android
            if (keyCode is not (Keycode.ButtonSelect or Keycode.Back or Keycode.ButtonStart) && PadFor(keyCode) == null)
            {
                return base.OnKeyDown(keyCode, e);
            }
            return true;
        }
        // Select ("View"), held: the customizer's "map / scoreboard" unless moved -- the pause map in the campaign
        // (CampaignMap.MapFrame), a match's live scoreboard (MatchChat.cs MatchScoreboardHeld)
        if (keyCode == Keycode.ButtonSelect)
        {
            _renderer.Pad.Set(PadButton.Select, true);
            return true;
        }
        // Android's Back button / gesture never leaves the game (owner 2026-10-04): B in the pause menu, the ship's
        // screens and the map, otherwise it opens the pause menu (CampaignRenderer.BackFrame); quitting stays a menu choice
        if (keyCode == Keycode.Back)
        {
            if (e?.RepeatCount == 0)
            {
                _renderer.BackPressed();
            }
            return true;
        }
        if (keyCode == Keycode.ButtonStart)
        {
            if (e?.RepeatCount == 0)
            {
                _renderer.StartPressed();
            }
            return true;
        }
        // L3 + R3 together: the gun-adjust pause (MPH / Prime gun, gun size)
        if ((keyCode == Keycode.ButtonThumbl && _renderer.Pad[PadButton.ThumbR])
            || (keyCode == Keycode.ButtonThumbr && _renderer.Pad[PadButton.ThumbL]))
        {
            if (e?.RepeatCount == 0)
            {
                _renderer.ToggleGunMenu();
            }
        }
        // only the controller buttons belong to the menu: volume, power, screenshot and other system keys still reach
        // Android while paused (they used to be swallowed here, so the volume and screenshot keys did nothing)
        if (_renderer.PauseMenuOpen && PadFor(keyCode) != null)
        {
            if (e?.RepeatCount == 0)
            {
                MenuInput(keyCode);
            }
            return true; // the game doesn't see presses meant for the menu (A = resume must not also jump)
        }
        if (PadFor(keyCode) is PadButton down)
        {
            _renderer.Pad.Set(down, true);
            return true;
        }
        return base.OnKeyDown(keyCode, e);
    }

    void MenuInput(Keycode keyCode)
    {
        if (keyCode is Keycode.ButtonL2 or Keycode.ButtonR2)
        {
            (keyCode == Keycode.ButtonR2 ? _menuR2 : _menuL2).Button(true, MenuPress);
            return;
        }
        MenuKeys key = keyCode switch
        {
            Keycode.ButtonA => MenuKeys.A,
            Keycode.ButtonB => MenuKeys.B,
            Keycode.ButtonX => MenuKeys.X,
            Keycode.ButtonY => MenuKeys.Y,
            Keycode.ButtonL1 => MenuKeys.L,
            Keycode.ButtonR1 => MenuKeys.R,
            _ => MenuKeys.None
        };
        if (key != MenuKeys.None)
        {
            _renderer.PauseMenuInput(p => p.Press(key));
            return;
        }
        switch (keyCode)
        {
        case Keycode.DpadUp: _renderer.PauseMenuInput(p => p.Navigate(0, 1)); break;
        case Keycode.DpadDown: _renderer.PauseMenuInput(p => p.Navigate(0, -1)); break;
        case Keycode.DpadLeft: _renderer.PauseMenuInput(p => p.Navigate(-1, 0)); break;
        case Keycode.DpadRight: _renderer.PauseMenuInput(p => p.Navigate(1, 0)); break;
        }
    }

    TouchEdges? _edges;

    public override bool OnTouchEvent(MotionEvent? e)
    {
        if (e != null) _edges?.ToCanvas(e);
        // the gun-adjust pause's bot switches (BotStuckToggle.cs): a tap on a switch's line of the status text flips it
        if (e != null && e.ActionMasked == MotionEventActions.Down && _renderer.GunPauseOpen
            && TextLine(_status, e.GetX(), e.GetY()) is int statusLine && _renderer.BotSwitchTap(_status!.Text ?? "", statusLine))
        {
            return true;
        }
        // a second finger in the pause menu: a pinch (CUSTOMIZE HUD sizes its picked part; PauseOverlay.Pinch)
        if (e != null && _renderer.PauseMenuOpen && e.PointerCount >= 2
            && e.ActionMasked is MotionEventActions.PointerDown or MotionEventActions.Move or MotionEventActions.PointerUp)
        {
            float span = MathF.Sqrt(MathF.Pow(e.GetX(1) - e.GetX(0), 2) + MathF.Pow(e.GetY(1) - e.GetY(0), 2));
            int pinch = e.ActionMasked switch { MotionEventActions.PointerDown => 0, MotionEventActions.Move => 1, _ => 2 };
            _renderer.PauseMenuInput(p => p.Pinch(span, pinch));
            if (pinch != 1) return true;
        }
        if (e != null && _renderer.PauseMenuOpen && e.ActionMasked is MotionEventActions.Down or MotionEventActions.Move
            or MotionEventActions.Up or MotionEventActions.Cancel)
        {
            // down, move, up, cancel: a drag scrolls settings and CONTROLS, a tap is a tap (FrontendSession.TouchCanvas)
            float x = e.GetX(), y = e.GetY();
            int kind = e.ActionMasked switch { MotionEventActions.Down => 0, MotionEventActions.Move => 1, MotionEventActions.Up => 2, _ => 3 };
            _renderer.PauseMenuInput(p => p.Touch(x, y, kind));
            return true;
        }
        if (e != null && _renderer.PhotoOpen)
        {
            // photo mode (CampaignRenderer.PhotoMode.cs): every finger by its pointer id -- the left half moves, the right
            // half looks, the pills on the right edge
            switch (e.ActionMasked)
            {
            case MotionEventActions.Down:
            case MotionEventActions.PointerDown:
            case MotionEventActions.Up:
            case MotionEventActions.PointerUp:
                int i = e.ActionIndex;
                int phase = e.ActionMasked is MotionEventActions.Down or MotionEventActions.PointerDown ? 0 : 2;
                _renderer.PhotoTouch(e.GetX(i), e.GetY(i), phase, e.GetPointerId(i));
                break;
            case MotionEventActions.Move:
                for (int p = 0; p < e.PointerCount; p++) _renderer.PhotoTouch(e.GetX(p), e.GetY(p), 1, e.GetPointerId(p));
                break;
            case MotionEventActions.Cancel:
                for (int p = 0; p < e.PointerCount; p++) _renderer.PhotoTouch(e.GetX(p), e.GetY(p), 2, e.GetPointerId(p));
                break;
            }
            return true;
        }
        if (e != null && _renderer.MapOpen && e.ActionMasked is MotionEventActions.Down or MotionEventActions.Move or MotionEventActions.Up)
        {
            // the pause map (CampaignMap.cs): drags turn it, QUIT
            _renderer.MapTouch(e.GetX(), e.GetY(), e.ActionMasked == MotionEventActions.Down ? 0 : e.ActionMasked == MotionEventActions.Move ? 1 : 2);
            return true;
        }
        if (e != null && _renderer.ShipMenuOpen && e.ActionMasked is MotionEventActions.Down or MotionEventActions.Move or MotionEventActions.Up)
        {
            // the in-ship menu (CampaignShip.cs): taps, plus moves/lifts for its slider and weapon drags
            _renderer.ShipTouch(e.GetX(), e.GetY(), e.ActionMasked == MotionEventActions.Down ? 0 : e.ActionMasked == MotionEventActions.Move ? 1 : 2);
            return true;
        }
        // a replay (MatchReplay.cs): its bar's buttons and scrub drags (a tap elsewhere pauses / plays), or a tap leaves
        // the final scoreboard. Every finger goes by its pointer id: two fingers fly the free cam (move + look)
        if (e != null && _renderer.ReplayPlaying && e.ActionMasked is MotionEventActions.Down or MotionEventActions.Move or MotionEventActions.Up
            or MotionEventActions.PointerDown or MotionEventActions.PointerUp)
        {
            if (_renderer.MatchOver)
            {
                if (e.ActionMasked == MotionEventActions.Down) _renderer.RequestMatchContinue();
            }
            else if (e.ActionMasked == MotionEventActions.Move)
            {
                for (int i = 0; i < e.PointerCount; i++) _renderer.ReplayTouch(e.GetX(i), e.GetY(i), 1, e.GetPointerId(i));
            }
            else
            {
                int i = e.ActionIndex;
                bool down = e.ActionMasked is MotionEventActions.Down or MotionEventActions.PointerDown;
                _renderer.ReplayTouch(e.GetX(i), e.GetY(i), down ? 0 : 2, e.GetPointerId(i));
            }
            return true;
        }
        // a match's results panel ("tap: back to the menu"; the touch controls do this while they are shown)
        if (e != null && e.ActionMasked == MotionEventActions.Down && _renderer.MatchOver)
        {
            _renderer.RequestMatchContinue();
            return true;
        }
        // the panel's rows: the ship's save prompt YES / NO, game over's rows (CampaignShip.cs ShipPanelTap; the touch
        // controls pass these taps on)
        if (e != null && e.ActionMasked == MotionEventActions.Down && _renderer.ShipPanelUp
            && PanelLine(e.GetX(), e.GetY()) is int line && _renderer.ShipPanelTap(_panel!.Text ?? "", line))
        {
            return true;
        }
        // a dialog's own OK / YES / NO / page arrows (CampaignRenderer.DialogTouch.cs; the touch controls test them first
        // while they are shown)
        if (e != null && e.ActionMasked == MotionEventActions.Down && _renderer.DialogTouch(e.GetX(), e.GetY()))
        {
            return true;
        }
        // taps during play belong to the touch controls (MatchTouchOverlay.cs, a view above the game: they never get
        // here while it is shown); the view stays WIDE (CampaignView.cs, board #30a)
        return base.OnTouchEvent(e);
    }

    public override bool OnKeyUp(Keycode keyCode, KeyEvent? e)
    {
        if (keyCode is Keycode.ButtonA or Keycode.DpadCenter or Keycode.Enter) MenuHold.Pad(false);
        if (keyCode is >= Keycode.DpadUp and <= Keycode.DpadRight) MenuHold.DpadKey(keyCode - Keycode.DpadUp, false);
        if (keyCode is Keycode.ButtonL1 or Keycode.ButtonR1) MenuHold.ShoulderKey(keyCode == Keycode.ButtonR1, false);
        if (_touchEditor != null) return true;
        // a button let go while the customizer waits: the capture commits once every pressed button is up (combos)
        if (_renderer.PauseMenu?.CaptureDevice != null
            && (keyCode == Keycode.ButtonSelect ? PadButton.Select : PadFor(keyCode)) is PadButton released)
        {
            string name = "-" + released;
            _renderer.PauseMenuInput(p => p.CaptureInput(name));
            return true;
        }
        if (keyCode is Keycode.ButtonL2 or Keycode.ButtonR2) (keyCode == Keycode.ButtonR2 ? _menuR2 : _menuL2).Button(false, MenuPress);
        if (PadFor(keyCode) is PadButton up)
        {
            _renderer.Pad.Set(up, false);
            return true;
        }
        if (keyCode == Keycode.ButtonSelect)
        {
            _renderer.Pad.Set(PadButton.Select, false);
            return true;
        }
        if (keyCode == Keycode.Back) return true; // handled on the press (OnKeyDown); the release must not finish us
        return base.OnKeyUp(keyCode, e);
    }
}
