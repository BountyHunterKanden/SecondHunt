using System.Diagnostics;
using MphRead;
using MphRecomp.Config;
using MphRecomp.Frontend;

namespace MphRecomp.App;

// The in-game pause menu, for any GLSurfaceView renderer that runs a game (CampaignActivity...): the front end's PAUSED
// list -- resume, RECOMP SETTINGS, MOD SETTINGS, quit to the main menu -- drawn over the dimmed game with the same menu
// engine and ROM pieces as the menus. Everything is on the renderer's GL thread:
//
//   _pause = new PauseOverlay(settingsPath, modsDir);   // once MphRead's Paths are set up (loads lazily on first Open)
//   OnSurfaceCreated:  _pause.OnSurfaceCreated();
//   Start pressed:     _pause.Open();                    // then stop stepping the game while _pause.IsOpen
//   while open:        _pause.Press(MenuKeys.A) / Navigate(dx, dy) / Touch(x, y) instead of game input
//   end of OnDrawFrame: if (_pause.IsOpen) _pause.Draw(width, height);
//   _pause.Resumed / QuitToMenu / DevTools fire on the GL thread; Settings has the (saved) choices.
internal sealed partial class PauseOverlay
{
    readonly string _settingsPath, _modsDir;
    readonly UiGlDrawer _drawer = new();
    readonly Stopwatch _clock = new();
    FrontendSession? _session;
    // the host's ROM sound player (the campaign's GameSfxPlayer); the menus' own clicks go through it
    public Action<int>? PlaySound;
    double _last;

    public bool IsOpen { get; private set; }
    // a LAN / online match: set by the match (MatchSession.ConfigureMatch); online (OnlineChat set) is first person only
    public bool NetMatch { get; set; }
    // an online match (MatchSession.ConfigureMatch): the pause gets CHAT, the lobby's CHAT page on this match's connection
    public MphRecomp.Multiplayer.Net.OnlineMatch? OnlineChat { get; set; }
    // the match's arena (CampaignLaunch): a custom map's pause has MAP INFO (docs/MAP_EDITOR.md 9.2 F)
    public Func<string?>? Arena { get; set; }
    public event Action? Resumed, QuitToMenu, QuitToDesktop, DevTools;
    // QUIT's YES pressed: QuitToMenu follows after its flash (~0.3 s), the menu staying open meanwhile
    public event Action? QuitPressed;
    // the pause menu opened (Open, not the ship's OpenControls): the game reads the menus' next arena background ahead
    public event Action? Opened;
    // RECOMP SETTINGS > CREDITS / CRASH LOG: the host opens the same screens as the front end does (GameActivity)
    public event Action? Credits, ShareCrashLog, ShareLog, SaveLog;
    // the control customizer opened on its own (OpenControls, the ship's OPTIONS) was closed: the host reloads the buttons
    public event Action? ControlsClosed;
    // CONTROLS > TOUCH > EDIT TOUCH LAYOUT (owner 2026-11-15; Android, MphRead.Android/TouchLayoutEditor.cs): the host
    // shows its editor over the paused game, then calls EditDone. Only a host that listens gets the row. Meanwhile the menu
    // stays open (the game stays paused) but draws nothing and takes no input.
    public event Action? EditTouchLayout;
    // PAUSED > PHOTO MODE (2026-11-16): the menu closes and the host's photo mode takes over (CampaignRenderer.PhotoMode.cs);
    // its back opens the menu again
    public event Action? PhotoModeRequested;
    public bool Editing { get; private set; }

    // the campaign's saves (CampaignLaunch), null elsewhere: SECOND HUNT SETTINGS' CAMPAIGN TROOPER TYPE shows with a
    // Trooper file there
    public string? SavesDir { get; set; }
    // the campaign (CampaignLaunch): who the file being played is (RecompMenus.CampaignPlays), so CAMPAIGN TROOPER/SYLUX
    // TYPE show only on his own file
    public Func<string?>? CampaignPlays { get; set; }
    // ... and its colour now / a new one (RecompMenus.CampaignColour: the HUNTER COLOUR row, owner 2026-12-03), and who it
    // plays, for that row's colour box (RecompMenus.CampaignWho, owner 2026-12-07)
    public Func<int?>? CampaignColour { get; set; }
    public Action<int>? CampaignColourSet { get; set; }
    public Func<(MphRead.Hunter Hunter, string? Character, string? Skin)?>? CampaignWho { get; set; }

    public PauseOverlay(string settingsPath, string modsDir)
    {
        _settingsPath = settingsPath;
        _modsDir = modsDir;
    }

    // the choices as they are now (the pause menu saves every change to the settings file at once)
    public RecompSettings Settings => _session?.Settings ?? RecompSettings.Load(_settingsPath);

    // the cursor is on SECOND HUNT SETTINGS > SOUND's music quality or volume: the host lets the paused music play to hear a
    // change live
    public bool MusicRowFocused => IsOpen && _session != null
        && _session.Recomp.FocusedSetting(_session.Menu) is "music\nquality" or "music\nvolume";

    public void OnSurfaceCreated() => _drawer.Init();

    public void Open()
    {
        OpenWith(s => s.OpenPause());
        if (IsOpen) Opened?.Invoke();
    }

    // the control customizer by itself (the ship's OPTIONS); its back closes it again (ControlsClosed)
    public void OpenControls(bool keys) => OpenWith(s => s.OpenControls(keys));

    void OpenWith(Action<FrontendSession> open)
    {
        try
        {
            if (_session == null)
            {
                _session = FrontendSession.Load(Paths.FileSystem, settingsPath: _settingsPath, modsDir: _modsDir);
                _session.Recomp.SavesDir = SavesDir;
                _session.Log = m => Log.Info("MPHPause", m);
                _session.PlaySound = id =>
                {
                    if (_holdSounds) _heldSounds.Add(id);
                    else PlaySound?.Invoke(id);
                };
                _session.Request = OnRequest;
            }
            else
            {
                // the ship's OPTIONS saves the file too: start from it, so a save here doesn't put old values back
                _session.Settings.ReloadFrom(_settingsPath);
            }
            _session.Recomp.CampaignPlays = CampaignPlays;
            _session.Recomp.CampaignColour = CampaignColour;
            _session.Recomp.CampaignColourSet = CampaignColourSet;
            _session.Recomp.CampaignWho = CampaignWho;
            _session.Recomp.InNetMatch = NetMatch;
            _session.Recomp.InOnlineMatch = NetMatch && OnlineChat != null; // the camera row greys out (RecompMenus); LAN can switch it
            _session.Recomp.PauseChat = OnlineChat is { Disposed: false } chat ? chat : null; // CHAT (RecompMenus.PausePage)
            _session.Recomp.PauseArena = Arena?.Invoke(); // (9.2 F: MAP INFO for a custom map)
            _session.Recomp.EditTouchLayout = EditTouchLayout == null ? null : BeginEditTouchLayout;
            Editing = false;
            open(_session);
            IsOpen = true;
            _clock.Restart();
            _last = 0;
        }
        catch (Exception ex)
        {
            Log.Error("MPHPause", "open: " + ex);
            IsOpen = false;
        }
    }

    // the control customizer is waiting for a button ("pad" / "keys", else null): the host sends its next press to
    // CaptureInput (a ControlBinds name) instead of Press / Navigate
    public string? CaptureDevice => IsOpen && !Editing && !HudEditing ? _session?.Recomp.CaptureDevice : null;
    public void CaptureInput(string button) => _session?.Recomp.CaptureInput(button);
    public void CancelCapture() => _session?.Recomp.CancelCapture();

    public void Close()
    {
        EndHudEditor(); // (PauseOverlay.HudEditor.cs)
        _session?.ClosePause();
        IsOpen = false;
        Editing = false;
    }

    void BeginEditTouchLayout()
    {
        Editing = true;
        EditTouchLayout?.Invoke();
    }

    // the touch layout editor closed (saved or not): back to the menu, from the file the editor may have saved, so a
    // change made here afterwards doesn't put the old layout back
    public void EditDone()
    {
        if (!Editing) return;
        Editing = false;
        _session?.Settings.ReloadFrom(_settingsPath);
        _last = _clock.Elapsed.TotalSeconds; // (no jump in the menu's animations)
    }

    void OnRequest(FrontendRequest r)
    {
        switch (r.Kind)
        {
        case FrontendRequestKind.Resume:
            Close();
            Resumed?.Invoke();
            break;
        case FrontendRequestKind.QuitPressed:
            QuitPressed?.Invoke();
            break;
        case FrontendRequestKind.QuitToMenu:
            Close();
            QuitToMenu?.Invoke();
            break;
        case FrontendRequestKind.QuitToDesktop: // (Windows)
            Close();
            QuitToDesktop?.Invoke();
            break;
        case FrontendRequestKind.OpenDeveloperMenu:
            DevTools?.Invoke();
            break;
        case FrontendRequestKind.Credits:
            Credits?.Invoke();
            break;
        case FrontendRequestKind.ShareCrashLog:
            ShareCrashLog?.Invoke();
            break;
        case FrontendRequestKind.ShareLog:
            ShareLog?.Invoke();
            break;
        case FrontendRequestKind.SaveLog: // (2026-10-19: the log as a file on the device)
            SaveLog?.Invoke();
            break;
        case FrontendRequestKind.ControlsDone:
            Close();
            ControlsClosed?.Invoke();
            break;
        case FrontendRequestKind.HudEditor: // LOOK > HUD > CUSTOMIZE HUD (PauseOverlay.HudEditor.cs)
            OpenHudEditor();
            break;
        case FrontendRequestKind.PhotoMode:
            Close();
            PhotoModeRequested?.Invoke();
            break;
        }
    }

    // (none of them while the touch layout editor is up: Editing; the HUD editor takes them while it is up: HudEditing)
    public void Press(MenuKeys keys) => HoldSounds(() => { if (HudEditing) { _hudEditor!.Press(keys); return; } if (!Editing) _session?.Press(keys); });
    // a PC keyboard while the pause shows a name keyboard or a box to type in (the map report's note): as the menus'
    // FrontendRenderer.Typing (owner 2026-12-20: "on pc you should just be able to type straight into the box")
    public bool Typing => IsOpen && !HudEditing && !Editing && _session?.Typing == true;
    public void TypeChar(char c) { if (Typing) _session!.TypeChar(c); }
    public void TypeKey(bool backspace) { if (Typing) _session!.TypeKey(backspace); }
    public void Navigate(int dx, int dy) { if (HudEditing) { _hudEditor!.Navigate(dx, dy); return; } if (!Editing) _session?.Navigate(dx, dy); }
    public void Touch(float x, float y) => HoldSounds(() => { if (HudEditing) { _hudEditor!.Touch(x, y); return; } if (!Editing) _session?.TouchCanvas(x, y); });
    // a touch's down / move / up / cancel (0-3): settings and CONTROLS scroll by a drag (FrontendSession.TouchCanvas)
    public void Touch(float x, float y, int kind) => HoldSounds(() => { if (HudEditing) { _hudEditor!.Touch(x, y, kind); return; } if (!Editing) _session?.TouchCanvas(x, y, kind); });
    public void ScrollWheel(float notches) { if (HudEditing) { _hudEditor!.ScrollWheel(notches); return; } if (!Editing) _session?.ScrollWheel(notches); }
    public void Pinch(float span, int kind) { if (HudEditing) _hudEditor!.Pinch(span, kind); } // (two fingers: CUSTOMIZE HUD sizes its part)
    public void ScrollStick(float y) { if (HudEditing) { _hudEditor!.ScrollStick(y); return; } if (!Editing) _session?.ScrollStick(y); }

    // The menu's click for a press sounds before the press acts, so it's held until we know what the press did: one that
    // closed the menu (resume, quit) is silent -- no unpause noise (owner 2026-10-04) -- any other plays as before.
    readonly List<int> _heldSounds = new();
    bool _holdSounds;

    void HoldSounds(Action input)
    {
        _heldSounds.Clear();
        _holdSounds = true;
        try
        {
            input();
        }
        finally
        {
            _holdSounds = false;
        }
        if (IsOpen)
        {
            foreach (int id in _heldSounds) PlaySound?.Invoke(id);
        }
        _heldSounds.Clear();
    }

    public void Draw(int width, int height)
    {
        if (IsOpen && HudEditing)
        {
            DrawHudEditor(width, height);
            return;
        }
        if (!IsOpen || _session == null || Editing) return;
        double now = _clock.Elapsed.TotalSeconds;
        _session.Update(now - _last);
        _last = now;
        if (!IsOpen) return; // a request closed it
        _session.Build(width, height);
        _drawer.Draw(_session.DrawList, width, height, false); // (owner 2026-10-26: always the sharp menu art, SMOOTH MENUS row removed)
    }
}
