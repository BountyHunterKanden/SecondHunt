using System;
using MphRead;

namespace MphRecomp.App;

// Sim cost (12-11): a frame that runs two or more 60 Hz steps (a phone at
// ~30 fps runs two) used to build MphRead's draw list and HUD on every step, though only the last step's is drawn (and,
// with smooth frames on, the one before it: CampaignSmoothFrames.cs reads both). The earlier steps now skip it
// (Scene.HostSkipDrawList) and keep only what the next picture carries over from them (Scene.HostSkipDrawLooks,
// PlayerSkipDraw.cs). Only where the match plays the same drawn or not (Scene.HostDrawFreeSim, on in every recorded or
// replayed match) and never in a replay's playback (its seek has its own skip, MatchReplay.cs). Checked by MphRead.Tools
// -drawskiptest: every built step's draw list and HUD the same with and without skips, all goldens exact (PC, 12-11).
// Dev switch: perfoff skipdraw (PerfOff, CampaignRenderer.ItemUniforms.cs).
internal sealed partial class CampaignRenderer
{
    bool _skipDrawLast; // the frame's last step run skipped its draw list (the loop stopped early: the match ended)
    int _skipDrawPlanned;

    // before the frame's steps: how many the loop will run, counted as its own condition counts them
    void SkipDrawPlan()
    {
        _skipDrawLast = false;
        double accum = _accum;
        int n = 0;
        while (accum >= 1 / 60.0 && n < ReplayStepCap)
        {
            accum -= 1 / 60.0;
            n++;
        }
        _skipDrawPlanned = n;
    }

    // before step `step` (1-based) of the frame: skip its draw list when a later step this frame builds the one drawn
    void SkipDrawBefore(int step)
    {
        if (_host?.Scene is not Scene scene) return;
        int keep = _sfOn ? 2 : 1;
        bool skip = PerfOff.SkipDraw && scene.HostDrawFreeSim && !ReplayPlaying && _skipDrawPlanned - step >= keep;
        scene.HostSkipDrawList = skip;
        scene.HostSkipDrawLooks = skip;
        _skipDrawLast = skip;
    }

    void SkipDrawAfter()
    {
        if (_host?.Scene is not Scene scene) return;
        scene.HostSkipDrawList = false;
        scene.HostSkipDrawLooks = false;
    }

    // the loop stopped on a skipped step: this picture's draw list and HUD worked out now, nothing stepped (as a replay's
    // free cam redraws between steps)
    void SkipDrawRefresh()
    {
        if (!_skipDrawLast || _host == null || _error != null) return;
        _skipDrawLast = false;
        SetPlayerHooks(true);
        try
        {
            _host.Scene.HostRefreshView();
        }
        catch (Exception ex)
        {
            Log.Warn("MPHPerf", $"skipdraw: the picture after a skipped last step: {ex.Message}");
        }
        finally
        {
            SetPlayerHooks(false);
        }
    }

    // dev measuring only (perfoff hold<ms>, PerfOff.HoldMs): the frame held before its timed work starts, so a fast device
    // (the Odin at 120 Hz runs half a step a frame) runs the 2 steps a frame of a phone whose GPU takes ~30 ms
    static void PerfHold()
    {
        if (PerfOff.HoldMs > 0) System.Threading.Thread.Sleep(PerfOff.HoldMs);
    }
}
