using System.Threading;
using OpenTK.Windowing.GraphicsLibraryFramework;

namespace MphRecomp.App;

// A PC keyboard's own keys for jobs the controller does with L3 / R3 (owner 2026-12-18). F3 and F4 used to press the
// virtual controller's L3 / R3, so everything later bound to those buttons fired from them too: push to talk (the pad's
// default R3) opened the mic on F4, and Alt+F4 while talking closed a player's game mid-match (Limoki, 12-08). Owner:
// "wiring keyboard keys to gamepad functions because gamepad support existed and keyboard didnt should NEVER happen".
// So each key calls its job here and never touches Pad:
//   F3: the status line (cycles when let go, as L3; off unless the developer 'status text' row is on). In a dev solo
//       run, F3 held + jump switches fly mode (SoloFly.cs), and then the let go doesn't also cycle the status line.
//   F4: in a replay, the free camera toggle (MatchReplay.cs, as R3 / Y); in a dev solo run, the camera cycle
//       (SoloArena.cs, as R3). Nothing in a match or the campaign.
//   F3 or F4 on the PRIME map: the split report menu (PrimeMap.Report.cs, as L3 / R3).
// The game's own screens (the map, the ship pages, a cutscene, photo mode, the pause gun keys, a replay's bar) read the
// keyboard's own held keys (ScreenKey / KeyHeld), named beside their controller buttons where they read them; they
// used to arrive as the controller's A / B / X / Y / L1 / R1 / D-pad (DesktopInput PadKey / ReplayKey, same trap). In a
// match the arrows are keyboard binds of their own (ControlBinds: scan visor, missiles, previous / next weapon).
// The host (DesktopInput) calls these on its input thread; the game takes the presses on its own step (Interlocked).
internal sealed partial class CampaignRenderer
{
    int _screenKeys; // ScreenKeyBit of each key held
    int _statusKeyHeld, _statusKeyUsed, _statusKeyCycle, _replayCamKey, _soloCamKey, _mapReportKey;

    // F3 pressed (true) or let go (false)
    public void StatusLineKey(bool down)
    {
        if (down)
        {
            if (MapOpen && _prime?.IsOpen == true) { Interlocked.Exchange(ref _mapReportKey, 1); return; }
            Interlocked.Exchange(ref _statusKeyUsed, 0);
            Interlocked.Exchange(ref _statusKeyHeld, 1);
            return;
        }
        if (Interlocked.Exchange(ref _statusKeyHeld, 0) == 0) return; // (pressed on the map, or before this screen)
        if (Interlocked.Exchange(ref _statusKeyUsed, 0) == 0) Interlocked.Exchange(ref _statusKeyCycle, 1);
    }

    // F4 pressed
    public void CameraKey()
    {
        if (ReplayPlaying) Interlocked.Exchange(ref _replayCamKey, 1);
        else if (MapOpen && _prime?.IsOpen == true) Interlocked.Exchange(ref _mapReportKey, 1);
        else if (_solo) Interlocked.Exchange(ref _soloCamKey, 1);
    }

    // the game's step takes each press once
    bool TakeStatusKeyCycle() => Interlocked.Exchange(ref _statusKeyCycle, 0) != 0;
    bool StatusKeyHeld => Volatile.Read(ref _statusKeyHeld) != 0;
    void StatusKeyUsed() => Interlocked.Exchange(ref _statusKeyUsed, 1);
    bool TakeReplayCamKey() => Interlocked.Exchange(ref _replayCamKey, 0) != 0;
    bool TakeSoloCamKey() => Interlocked.Exchange(ref _soloCamKey, 0) != 0;
    bool TakeMapReportKey() => Interlocked.Exchange(ref _mapReportKey, 0) != 0;

    // a key pressed (true) or let go (false), from the host's key events: the game's own screens read it (KeyHeld)
    public void ScreenKey(Keys key, bool down)
    {
        int bit = ScreenKeyBit(key);
        if (bit == 0) return;
        int was, now;
        do
        {
            was = Volatile.Read(ref _screenKeys);
            now = down ? was | bit : was & ~bit;
        } while (Interlocked.CompareExchange(ref _screenKeys, now, was) != was);
    }

    // the mouse wheel on the map: -1 turned up, 1 down, for a few frames (DesktopInput), 0 after; the map zooms by it
    // (CampaignMap.cs: up is the pause map's zoom in, the PRIME map's zoom out, as it was)
    int _mapWheel;
    public void MapWheel(int dir) => Interlocked.Exchange(ref _mapWheel, dir);
    int MapWheelDir => Volatile.Read(ref _mapWheel);

    // a left click on a cutscene or a ship page (DesktopInput: not in play): held until let go, read as their OK
    int _screenClick;
    public void ScreenClick(bool down) => Interlocked.Exchange(ref _screenClick, down ? 1 : 0);
    bool ClickHeld => Volatile.Read(ref _screenClick) != 0;

    // the window lost focus: nothing stays held
    public void ReleaseScreenKeys()
    {
        Interlocked.Exchange(ref _screenKeys, 0);
        Interlocked.Exchange(ref _screenClick, 0);
        Interlocked.Exchange(ref _mapWheel, 0);
    }

    // is this key held (one of ScreenKeyBit's)
    public bool KeyHeld(Keys key) => (Volatile.Read(ref _screenKeys) & ScreenKeyBit(key)) != 0;
    bool KeyUp => KeyHeld(Keys.Up);
    bool KeyDown => KeyHeld(Keys.Down);
    bool KeyLeft => KeyHeld(Keys.Left);
    bool KeyRight => KeyHeld(Keys.Right);
    bool KeyConfirm => KeyHeld(Keys.Enter) || KeyHeld(Keys.KeyPadEnter) || KeyHeld(Keys.Space); // Enter / Space: a screen's OK

    // the keys the game's own screens read
    static int ScreenKeyBit(Keys key) => key switch
    {
        Keys.Up => 1 << 0,
        Keys.Down => 1 << 1,
        Keys.Left => 1 << 2,
        Keys.Right => 1 << 3,
        Keys.Enter => 1 << 4,
        Keys.KeyPadEnter => 1 << 5,
        Keys.Space => 1 << 6,
        Keys.Backspace => 1 << 7,
        Keys.X => 1 << 8,
        Keys.Y => 1 << 9,
        Keys.Q => 1 << 10,
        Keys.E => 1 << 11,
        Keys.Z => 1 << 12,
        Keys.C => 1 << 13,
        Keys.H => 1 << 14,
        Keys.M => 1 << 15,
        _ => 0,
    };
}
