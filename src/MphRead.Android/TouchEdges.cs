using Android.Graphics;
using Android.Views;
using System;
using System.Collections.Generic;
using MphRecomp.App.Platform;
using MphRecomp.Frontend;

namespace MphRecomp.App;

// Menu buttons where the finger is, on every phone (Discord 12-23: a phone took taps on the back arrow only on its right
// end; owner: "It shouldn't matter what type of phone he has ... It just needs to be right for everyone"). For a GL view
// that shows the menus (GameActivity, the campaign's pause menu, First Hunt):
// - the strips along the left and right edges the device keeps for itself (back swipe, camera cutout) are read from the
//   device and given to MenuLayout.EdgeMargin, so the corner buttons are drawn, and tapped, past them. At least 40 dp
//   everywhere: Android's widest back-swipe strip, which some phones keep without reporting it;
// - the system is asked to leave the two bottom corners, where those buttons are, to the app (API 29+);
// - a touch is turned from window pixels into the canvas's own (ToCanvas), wherever and however large the view sits;
// - the screen's shape and strips go to the log once each time they change, for reports from phones we don't have.
internal sealed class TouchEdges : Java.Lang.Object, View.IOnApplyWindowInsetsListener, View.IOnLayoutChangeListener
{
    const float MinEdgeDp = 40;
    const float CornerHeight = 0.25f; // of the view's height: the footer row, inside the 200 dp a side the system allows

    readonly View _view;
    readonly GlScreenRenderer _screen;
    readonly int[] _at = new int[2];
    readonly Matrix _toCanvas = new();
    string _logged = "";

    // how far in from its two edges text in a corner starts (the game's status line at the top left, FPS COUNTER in any):
    // past a camera cutout and a rounded corner
    public (int X, int Y) TextInset(bool right = false, bool bottom = false) => _textInset[(right ? 1 : 0) + (bottom ? 2 : 0)];
    readonly (int X, int Y)[] _textInset = { (24, 16), (24, 16), (24, 16), (24, 16) };
    public int Version { get; private set; } // goes up when those change

    TouchEdges(View view, GlScreenRenderer screen)
    {
        _view = view;
        _screen = screen;
    }

    public static TouchEdges Attach(View view, GlScreenRenderer screen)
    {
        var edges = new TouchEdges(view, screen);
        view.SetOnApplyWindowInsetsListener(edges);
        view.AddOnLayoutChangeListener(edges);
        return edges;
    }

    public WindowInsets OnApplyWindowInsets(View v, WindowInsets insets)
    {
        Update(insets);
        return insets;
    }

    public void OnLayoutChange(View? v, int left, int top, int right, int bottom, int oldLeft, int oldTop, int oldRight, int oldBottom)
        => Update(_view.RootWindowInsets);

    // (another screen with menus of its own may have been in front meanwhile: the margin is one for the app)
    public void Refresh() => Update(_view.RootWindowInsets);

    void Update(WindowInsets? insets)
    {
        int width = _view.Width, height = _view.Height;
        if (width <= 0 || height <= 0) return;
        float density = _view.Resources?.DisplayMetrics?.Density ?? 1;
        (int gestureL, int gestureR, int cutoutL, int cutoutR) = Strips(insets);
        float margin = MathF.Max(MinEdgeDp * density, Math.Max(Math.Max(gestureL, gestureR), Math.Max(cutoutL, cutoutR)));
        MenuLayout.EdgeMargin = margin * CanvasWidth / width;
        // (a rounded corner clears a square corner put 1 - 1/sqrt(2) of its radius in from both sides)
        for (int i = 0; i < 4; i++)
        {
            RoundedCornerPosition at = i switch { 0 => RoundedCornerPosition.TopLeft, 1 => RoundedCornerPosition.TopRight,
                2 => RoundedCornerPosition.BottomLeft, _ => RoundedCornerPosition.BottomRight };
            int corner = OperatingSystem.IsAndroidVersionAtLeast(31) && insets?.GetRoundedCorner((int)at) is RoundedCorner round
                ? (int)(round.Radius * 0.3f) : 0;
            (int, int) inset = (Math.Max(24, Math.Max((i & 1) == 0 ? cutoutL : cutoutR, corner)), Math.Max(16, corner));
            if (_textInset[i] == inset) continue;
            _textInset[i] = inset;
            Version++;
        }
        if (OperatingSystem.IsAndroidVersionAtLeast(29))
        {
            int strip = (int)margin, top = height - (int)(height * CornerHeight);
            _view.SystemGestureExclusionRects = new List<Rect> { new(0, top, strip, height), new(width - strip, top, width, height) };
        }
        _view.GetLocationInWindow(_at);
        string now = $"screen {width}x{height} at ({_at[0]}, {_at[1]}), canvas {CanvasWidth}x{CanvasHeight}, density {density:0.##}, "
            + $"back swipe L {gestureL} R {gestureR}, cutout L {cutoutL} R {cutoutR}, menu edge {margin:0}";
        if (now == _logged) return;
        _logged = now;
        Log.Info("MPHTouch", now);
    }

    static (int GestureL, int GestureR, int CutoutL, int CutoutR) Strips(WindowInsets? insets)
    {
        if (insets == null) return default;
        if (OperatingSystem.IsAndroidVersionAtLeast(30))
        {
            // (ignoring visibility: the menus hide the system's bars, and the back swipe's strip with them)
            Insets g = insets.GetInsetsIgnoringVisibility(WindowInsets.Type.SystemGestures());
            Insets c = insets.GetInsets(WindowInsets.Type.DisplayCutout());
            return (g.Left, g.Right, c.Left, c.Right);
        }
        (int gl, int gr, int cl, int cr) = (0, 0, 0, 0);
        if (OperatingSystem.IsAndroidVersionAtLeast(28) && insets.DisplayCutout is DisplayCutout cutout) (cl, cr) = (cutout.SafeInsetLeft, cutout.SafeInsetRight);
#pragma warning disable CA1422 // the pre-API-30 way, only reached below API 30
        if (OperatingSystem.IsAndroidVersionAtLeast(29)) (gl, gr) = (insets.SystemGestureInsets.Left, insets.SystemGestureInsets.Right);
#pragma warning restore CA1422
        return (gl, gr, cl, cr);
    }

    int CanvasWidth => _screen.Width > 0 ? _screen.Width : _view.Width;
    int CanvasHeight => _screen.Height > 0 ? _screen.Height : _view.Height;

    // the event's points, window pixels as an Activity gets them, as pixels of the canvas the menus were drawn on
    // (inView: a view's own event, already from its corner)
    public void ToCanvas(MotionEvent e, bool inView = false)
    {
        if (_view.Width <= 0 || _view.Height <= 0) return;
        _at[0] = _at[1] = 0;
        if (!inView) _view.GetLocationInWindow(_at);
        float sx = CanvasWidth / (float)_view.Width, sy = CanvasHeight / (float)_view.Height;
        if (_at[0] == 0 && _at[1] == 0 && sx == 1 && sy == 1) return;
        _toCanvas.Reset();
        _toCanvas.PostTranslate(-_at[0], -_at[1]);
        _toCanvas.PostScale(sx, sy);
        e.Transform(_toCanvas);
    }

    // a canvas point back as window pixels (the text views over the game are placed in those)
    public (float X, float Y) ToWindow(float x, float y)
    {
        if (_view.Width <= 0 || _view.Height <= 0) return (x, y);
        _view.GetLocationInWindow(_at);
        return (_at[0] + x * _view.Width / CanvasWidth, _at[1] + y * _view.Height / CanvasHeight);
    }

    // the system took a touch away: on a side strip that is a tap the player made and the menus never finished
    public void LogCancelled(MotionEvent e)
        => Log.Info("MPHTouch", $"touch at ({e.GetX():0}, {e.GetY():0}) of {CanvasWidth}x{CanvasHeight} taken by the system");
}
