using Android.App;
using Android.Hardware.Display;
using Android.Views;
using System;
using MphRecomp.App.Platform;

namespace MphRecomp.App;

// Asks the screen for its fastest refresh and tells the game's paced clock what it got (high frame rate, issue 13; owner
// 2026-12-03 "the highest locked frame rate as possible"). Before, the game (CampaignActivity) asked for nothing, which the
// Odin answers with 120 but a phone with a 60 Hz default may not, and the menus (GameActivity) asked for
// RecompSettings.FrameRate, 60 by default with no menu row, so the menus' moving arena backdrop drew at 60 on a 120 screen.
// Picks the supported mode with the current mode's size and the highest refresh (a cap, when given, as the most), and keeps
// FramePacing.DisplayHz on the rate the display really runs (it can change after the ask, or when the system lowers it).
internal sealed class DisplayRefresh : Java.Lang.Object, DisplayManager.IDisplayListener
{
    readonly Activity _activity;
    DisplayManager? _manager;

    DisplayRefresh(Activity activity) => _activity = activity;

    // in OnResume; the cap (Hz) is a setting's limit, 0 = none. askMode false (a public build): no mode asked, only the
    // refresh the window gets read for the paced clock (FramePacing.DisplayHz) and followed when it changes
    public static DisplayRefresh Ask(Activity activity, int cap = 0, bool askMode = true)
    {
        var r = new DisplayRefresh(activity);
        try
        {
            Display? display = activity.WindowManager?.DefaultDisplay;
            Window? window = activity.Window;
            if (display != null && window != null && askMode)
            {
                Display.Mode? now = display.GetMode(), best = null;
                foreach (Display.Mode m in display.GetSupportedModes() ?? Array.Empty<Display.Mode>())
                {
                    if (now != null && (m.PhysicalWidth != now.PhysicalWidth || m.PhysicalHeight != now.PhysicalHeight)) continue;
                    if (cap > 0 && m.RefreshRate > cap + 0.5f) continue;
                    if (best == null || m.RefreshRate > best.RefreshRate) best = m;
                }
                if (best != null)
                {
                    WindowManagerLayoutParams attrs = window.Attributes!;
                    attrs.PreferredDisplayModeId = best.ModeId;
                    attrs.PreferredRefreshRate = best.RefreshRate;
                    window.Attributes = attrs;
                    Log.Info("MPHSmooth", $"display: asked for {best.RefreshRate:0.#} Hz (mode {best.ModeId}), running {display.RefreshRate:0.#} Hz");
                }
            }
            if (display != null)
            {
                FramePacing.DisplayHz = display.RefreshRate;
                if (!askMode) Log.Info("MPHSmooth", $"display: {display.RefreshRate:0.#} Hz (read for the paced clock, no mode asked)");
            }
            r._manager = (DisplayManager?)activity.GetSystemService(Android.Content.Context.DisplayService);
            r._manager?.RegisterDisplayListener(r, null);
        }
        catch (Exception ex)
        {
            Log.Warn("MPHSmooth", "display refresh ask failed: " + ex.Message);
        }
        return r;
    }

    // in OnPause
    public void Stop()
    {
        _manager?.UnregisterDisplayListener(this);
        _manager = null;
    }

    public void OnDisplayChanged(int displayId)
    {
        Display? display = _activity.WindowManager?.DefaultDisplay;
        if (display == null || display.DisplayId != displayId) return;
        float hz = display.RefreshRate;
        if (Math.Abs(hz - FramePacing.DisplayHz) < 0.5f) return;
        FramePacing.DisplayHz = hz;
        Log.Info("MPHSmooth", $"display now {hz:0.#} Hz");
    }

    public void OnDisplayAdded(int displayId) { }
    public void OnDisplayRemoved(int displayId) { }
}
