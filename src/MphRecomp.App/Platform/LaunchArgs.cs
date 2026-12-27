namespace MphRecomp.App;

// How a game screen was asked to start, as named string values: Android passes its activity's intent extras (so the
// dev `am start --es room ...` shortcuts keep working), Windows the menus' requests and its command line. The names
// are the ones the screens document (CampaignRenderer.Create: room, hunter, save, slot, match, net, ...).
public sealed class LaunchArgs
{
    readonly Func<string, string?> _get;

    public LaunchArgs(Func<string, string?> get)
    {
        _get = get;
    }

    public LaunchArgs(IReadOnlyDictionary<string, string> values)
    {
        _get = key => values.TryGetValue(key, out string? value) ? value : null;
    }

    public string? Get(string key) => _get(key);

    public static readonly LaunchArgs Empty = new(_ => null);
}

// A game controller's buttons, by position (Xbox naming of the face buttons on the Odin's layout: A bottom, B right,
// X left, Y top). The hosts map their own key codes onto these.
public enum PadButton
{
    A, B, X, Y, L1, R1, L2, R2, ThumbL, ThumbR, DpadUp, DpadDown, DpadLeft, DpadRight, Start, Select,
    M1, M2, // a handheld's rear buttons (the AYN Odin's; Android only: CampaignActivity.PadFor)
    Count
}

// Raw controller state: written by the host's input thread, read on the GL thread once per simulation step.
public sealed class PadState
{
    public volatile float L2, R2, HatX, HatY;
    public volatile float RawRx, RawRy; // the right stick before the dead zone (input trace)

    // the sticks: the controller's (set here) and the touch controls' (SetTouchSticks) kept apart, so a finger on the
    // screen doesn't wipe a controller stick that is held still (it only sends events when it moves). Each stick reads
    // whichever of the two is pushed further.
    volatile float _lx, _ly, _rx, _ry, _touchLx, _touchLy, _touchRx, _touchRy;
    public float Lx { get => TouchLeft ? _touchLx : _lx; set => _lx = value; }
    public float Ly { get => TouchLeft ? _touchLy : _ly; set => _ly = value; }
    public float Rx { get => TouchRight ? _touchRx : _rx; set => _rx = value; }
    public float Ry { get => TouchRight ? _touchRy : _ry; set => _ry = value; }
    bool TouchLeft => _touchLx * _touchLx + _touchLy * _touchLy > _lx * _lx + _ly * _ly;
    bool TouchRight => _touchRx * _touchRx + _touchRy * _touchRy > _rx * _rx + _ry * _ry;
    // the right stick's reading is the touch controls' (their own look invert; CampaignRenderer.StickAim)
    public bool RightFromTouch => TouchRight;

    public void SetTouchSticks(float lx, float ly, float rx, float ry)
    {
        _touchLx = lx;
        _touchLy = ly;
        _touchRx = rx;
        _touchRy = ry;
    }
    readonly bool[] _keys = new bool[(int)PadButton.Count];
    readonly bool[] _touch = new bool[(int)PadButton.Count];

    // the controller's button, or the touch controls' stand-in for it
    public bool this[PadButton button] => _keys[(int)button] || _touch[(int)button];

    public void Set(PadButton button, bool down) => _keys[(int)button] = down;

    // the controller alone / the touch controls alone (MatchTouchOverlay.cs): the control customizer moves the
    // controller's buttons, a touch button always does its default function (CampaignRenderer's PadBindings)
    public bool Physical(PadButton button) => _keys[(int)button];
    public bool Touch(PadButton button) => _touch[(int)button];
    public void SetTouch(PadButton button, bool down) => _touch[(int)button] = down;

    // pointer aim (the Windows mouse) in MphRead's mouse units, added to the sticks' aim at the next simulation step
    float _aimX, _aimY;
    readonly object _aimGate = new();

    public void AddAim(float x, float y)
    {
        lock (_aimGate)
        {
            _aimX += x;
            _aimY += y;
        }
    }

    // the pointer aim still waiting for the next step, left in place (smooth frames' aim preview, CampaignLookAhead.cs)
    public System.Numerics.Vector2 PeekAim()
    {
        lock (_aimGate) return new System.Numerics.Vector2(_aimX, _aimY);
    }

    public System.Numerics.Vector2 TakeAim()
    {
        lock (_aimGate)
        {
            var aim = new System.Numerics.Vector2(_aimX, _aimY);
            _aimX = _aimY = 0;
            return aim;
        }
    }

    // the touch controls' stylus (MatchTouchOverlay.cs, T11): a finger on the touch area and how far it moved, in DS
    // touch-screen pixels; the next simulation step takes it (CampaignRenderer.BuildInput -> CampaignInput.TouchDown /
    // TouchDx / TouchDy, PlayerTouch.cs). A touch that starts and ends between two steps still counts as down for one,
    // and the step after it sees it up (the game's double tap needs both). Whole pixels go; the rest waits.
    bool _stylusDown, _stylusSeen;
    float _stylusX, _stylusY;

    public void StylusDown()
    {
        lock (_aimGate)
        {
            _stylusDown = _stylusSeen = true;
        }
    }

    public void StylusMove(float dsX, float dsY)
    {
        lock (_aimGate)
        {
            if (_stylusDown)
            {
                _stylusX += dsX;
                _stylusY += dsY;
            }
        }
    }

    public void StylusUp()
    {
        lock (_aimGate)
        {
            _stylusDown = false;
        }
    }

    public (bool Down, sbyte Dx, sbyte Dy) TakeStylus()
    {
        lock (_aimGate)
        {
            bool down = _stylusDown || _stylusSeen;
            _stylusSeen = false;
            float dx = Math.Clamp(MathF.Truncate(_stylusX), -127, 127), dy = Math.Clamp(MathF.Truncate(_stylusY), -127, 127);
            _stylusX = down && _stylusDown ? _stylusX - dx : 0;
            _stylusY = down && _stylusDown ? _stylusY - dy : 0;
            return (down, (sbyte)dx, (sbyte)dy);
        }
    }

    // stylus aim (the touch controls' TOUCH AIM: STYLUS, owner 2026-10-16): the aim finger's drag in DS touch-screen
    // pixels, unrounded; the next simulation step turns it into aim (CampaignRenderer.StylusAimDelta). Each move carries
    // the touch event's time (StylusClockNs's clock) so a step takes its own 1/60 s of the drag (PacedSum: the screen
    // reports once a display frame, which doesn't line up with the steps -- a steady drag turned in uneven steps)
    readonly MphRecomp.Input.PacedSum _stylusAim = new();
    public Func<long>? StylusClockNs; // the touch events' clock, now (Android: uptime); null = takes are unpaced

    public void StylusAim(float dsX, float dsY, long timeNs = 0)
    {
        lock (_aimGate)
        {
            _stylusAim.Add(new System.Numerics.Vector2(dsX, dsY), timeNs);
        }
    }

    // the stylus drag still waiting for the steps, left in place (smooth frames' aim preview, CampaignLookAhead.cs)
    public System.Numerics.Vector2 PeekStylusAim()
    {
        lock (_aimGate) return _stylusAim.Pending;
    }

    public System.Numerics.Vector2 TakeStylusAim()
    {
        lock (_aimGate) return _stylusAim.TakeAll();
    }

    // this step's share of the drag: up to behindNs before now (the frame's catch-up still to run)
    public System.Numerics.Vector2 TakeStylusAimPaced(long behindNs)
    {
        long now = StylusClockNs?.Invoke() ?? 0;
        lock (_aimGate) return _stylusAim.TakePaced(now, behindNs);
    }

    // everything released (focus lost, a screen change)
    public void Clear()
    {
        Array.Clear(_keys);
        Array.Clear(_touch);
        Lx = Ly = Rx = Ry = L2 = R2 = HatX = HatY = RawRx = RawRy = 0;
        SetTouchSticks(0, 0, 0, 0);
        TakeAim();
        TakeStylusAim();
        lock (_aimGate)
        {
            _stylusDown = _stylusSeen = false;
            _stylusX = _stylusY = 0;
        }
    }
}

// A GL screen the host drives on its render thread with the platform's context current: the Android GLSurfaceView
// callbacks, or the Windows window loop.
public interface IGlScreen
{
    void OnSurfaceCreated();
    void OnSurfaceChanged(int width, int height);
    void OnDrawFrame();
}
