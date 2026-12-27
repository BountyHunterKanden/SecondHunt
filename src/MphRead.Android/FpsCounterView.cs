using Android.App;
using Android.Graphics;
using Android.Views;
using Android.Widget;
using MphRecomp.App.Platform;

namespace MphRecomp.App;

// SETTINGS > VISUALS > GRAPHICS "fps counter" (Platform/FpsCounter.cs) as text over one of the game's GL screens (the menus,
// the campaign and matches, First Hunt's menus): in its corner, clear of a camera cutout and the screen's round corners
// (TouchEdges), over the touch controls and the centred panel. It takes no touches: they go to what is under it.
internal sealed class FpsCounterView
{
    readonly Activity _activity;
    readonly TextView _text;
    readonly TouchEdges? _edges;
    FpsCounter.Look _shown = new(-1, false, false, 0);
    int _edgesVersion = -1;

    // the height it takes at the top left (0 anywhere else, or hidden): a line there starts under it
    public int TopLeftHeight { get; private set; }
    public Action? Changed { get; set; } // it moved, came or went (UI thread)

    FpsCounterView(Activity activity, TouchEdges? edges)
    {
        _activity = activity;
        _edges = edges;
        _text = new TextView(activity) { TextSize = 12f, Visibility = ViewStates.Gone, TranslationZ = 8, OutlineProvider = null };
        _text.SetTextColor(Color.White);
        _text.SetShadowLayer(3f, 1f, 1f, Color.Black);
        _text.SetIncludeFontPadding(true);
    }

    public static FpsCounterView Attach(Activity activity, FrameLayout root, GlScreenRenderer screen, TouchEdges? edges)
    {
        var view = new FpsCounterView(activity, edges);
        root.AddView(view._text, new FrameLayout.LayoutParams(ViewGroup.LayoutParams.WrapContent, ViewGroup.LayoutParams.WrapContent));
        screen.FrameShown = view.Frame;
        return view;
    }

    // GL thread, each frame: the view is touched only when something changed (twice a second at most, or a setting)
    void Frame()
    {
        FpsCounter.Look now = FpsCounter.State;
        int edges = _edges?.Version ?? 0;
        if (now == _shown && edges == _edgesVersion) return;
        (_shown, _edgesVersion) = (now, edges);
        _activity.RunOnUiThread(() => Show(now));
    }

    void Show(FpsCounter.Look now)
    {
        bool on = now.Fps >= 0;
        _text.Visibility = on ? ViewStates.Visible : ViewStates.Gone;
        int height = 0;
        if (on)
        {
            _text.Text = now.Text;
            float dp = _activity.Resources?.DisplayMetrics?.Density ?? 2;
            (int padX, int padY) = now.Box > 0 ? ((int)(6 * dp), (int)(3 * dp)) : (0, 0);
            _text.SetPadding(padX, padY, padX, padY);
            _text.SetBackgroundColor(Color.Argb(now.Box * 255 / 100, 0, 0, 0));
            (int x, int y) = _edges?.TextInset(now.Right, now.Bottom) ?? (24, 16);
            var at = (FrameLayout.LayoutParams)_text.LayoutParameters!;
            GravityFlags corner = (now.Bottom ? GravityFlags.Bottom : GravityFlags.Top) | (now.Right ? GravityFlags.Right : GravityFlags.Left);
            if (at.Gravity != corner || at.LeftMargin != x || at.TopMargin != y)
            {
                at.Gravity = corner;
                at.SetMargins(x, y, x, y);
                _text.LayoutParameters = at;
            }
            if (!now.Right && !now.Bottom) height = _text.LineHeight + padY * 2;
        }
        if (height == TopLeftHeight) return;
        TopLeftHeight = height;
        Changed?.Invoke();
    }
}
