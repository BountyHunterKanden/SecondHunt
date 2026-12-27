using System;

namespace MphRecomp.App;

// The game's clock, locked to the display's refresh (high frame rate, issue 13; owner 2026-12-03 "by smoothness of course
// i mean the highest locked frame rate as possible").
//
// Why: OnDrawFrame's dt came from the GL thread's own start time, which wanders around the refresh by up to ~1.5 ms (the
// Odin at 120 Hz: intervals p50 8.5, p99 9.75 ms) while the screen shows the pictures exactly a refresh apart
// (SurfaceFlinger: 125 of 125 presents 8.34 ms apart; the queued buffers soak the wander up). Smooth frames carry each
// picture by its share of a step (_accum), so that wander moved things unevenly on an evenly paced screen: a picture
// drawn 1.4 ms late showed 17% of a picture's motion too far, the next one too short. And near a step's edge the wander
// put two steps in one picture and none in the next.
//
// How: each picture advances the clock by exactly one refresh, and the difference to the real clock (the debt) is paid
// back a few percent a picture, so the game keeps real time to well under a millisecond without the wander. A picture
// that really came late (a stall) is caught up at once. When pictures keep coming slower than the refresh (the GPU or
// the CPU can't hold it), the clock is the real one: there's no lock to keep then.
// Platforms set DisplayHz: Android from the window's display (CampaignActivity, GameActivity), the desktop from the
// monitor with vsync or the frame cap (DesktopApp). 0 = not known: the real clock.
// Dev: launch arg / intent extra "pacedclock 0" turns it off for ON vs OFF runs. MPHSmooth logs both clocks' spread.
internal sealed class FramePacing
{
    public static volatile float DisplayHz; // the refresh pictures are shown at (0 = unknown)
    public static bool Off; // dev: pacedclock 0
    public static bool DevHold; // dev: no time passes (the PC host's same-frame ON/OFF shots, MPH_PERFAB in DesktopApp)
    // dev, PC captures: env MPH_DEV_CLOCK=<hz>, every picture is worth 1/hz s however long it took to save ( 12-23)
    static readonly double DevStep = !MphRecomp.Config.RecompSettings.PublicBuild && int.TryParse(Environment.GetEnvironmentVariable("MPH_DEV_CLOCK"), out int hz) && hz >= 20 ? 1.0 / hz : 0;
    // every build (owner 2026-12-06 "Yes, all three"; a public build only reads the refresh, DisplayRefresh askMode false)
    public static bool On => MphRecomp.Config.ReleaseSwitches.PacedClock;

    double _debt, _slowAvg, _period;

    // spread, per 600 pictures (MPHSmooth): how far each picture's real interval and each paced step were from the refresh
    double _rawErrSum, _rawErrMax, _pacedErrSum, _pacedErrMax;
    int _n, _catchUps, _unlocked;

    // the last picture's real interval (seconds): how long the one before it stayed on screen (MPHSmooth's cadence count)
    public double LastInterval { get; private set; }

    // the clock step for a picture that came interval seconds after the last
    public double Advance(double interval)
    {
        LastInterval = interval;
        if (DevHold) return 0;
        if (DevStep > 0) return DevStep;
        float hz = DisplayHz;
        double dt = Math.Clamp(interval, 0, 0.1);
        if (Off || !On || hz < 20 || hz > 1000)
        {
            _debt = 0;
            Count(interval, 0, dt);
            return dt;
        }
        double period = 1.0 / hz;
        // long average of the interval: pictures that keep coming slower than the refresh mean no lock to keep
        _slowAvg = _slowAvg <= 0 ? period : _slowAvg + (Math.Min(dt, 4 * period) - _slowAvg) * 0.02;
        // the refresh's exact length, learnt from the pictures (a 59.94 Hz monitor says "59", a phone says 120.0 for
        // 119.9): a slow average of the intervals near one refresh, used while it's within 3% of what the display says
        if (dt > period * 0.75 && dt < period * 1.25) _period = _period <= 0 ? period : _period + (dt - _period) * 0.002;
        if (_period > 0 && Math.Abs(_period - period) < period * 0.03) period = _period;
        // slower: the GPU or CPU can't hold the refresh; faster: no vsync after all (a driver forcing it off)
        if (_slowAvg > period * 1.2 || _slowAvg < period * 0.8)
        {
            _debt = 0;
            _unlocked++;
            Count(interval, period, dt);
            return dt;
        }
        double owed = _debt + dt;
        double step;
        if (owed > 4 * period || owed < -2 * period)
        {
            step = Math.Max(owed, 0); // a stall (a load, a hitch) or the clock jumped: catch up at once
            _catchUps++;
        }
        else
        {
            step = period + (owed - period) * 0.03; // one refresh, and a little of what's owed
        }
        _debt = owed - step;
        Count(interval, period, step);
        return step;
    }

    void Count(double interval, double period, double step)
    {
        if (period <= 0) return;
        double raw = Math.Abs(interval - period) * 1000, paced = Math.Abs(step - period) * 1000;
        _n++;
        _rawErrSum += raw;
        _rawErrMax = Math.Max(_rawErrMax, raw);
        _pacedErrSum += paced;
        _pacedErrMax = Math.Max(_pacedErrMax, paced);
    }

    // one line for MPHSmooth, then the counts start again
    public string Report()
    {
        string s = _n == 0
            ? $"clock {(Off ? "real (pacedclock 0)" : "real")}, display {DisplayHz:0} Hz"
            : $"clock {(Off ? "real (pacedclock 0)" : "paced")} at {(_period > 0 ? 1 / _period : DisplayHz):0.00} Hz (display says {DisplayHz:0.#}): picture interval off the refresh avg {_rawErrSum / _n:0.00} max {_rawErrMax:0.0} ms, "
              + $"clock step off avg {_pacedErrSum / _n:0.00} max {_pacedErrMax:0.0} ms, catch-ups {_catchUps}, unlocked {_unlocked}";
        _n = _catchUps = _unlocked = 0;
        _rawErrSum = _rawErrMax = _pacedErrSum = _pacedErrMax = 0;
        return s;
    }
}
