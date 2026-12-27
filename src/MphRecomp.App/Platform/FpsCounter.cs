using System.Diagnostics;
using MphRecomp.Config;

namespace MphRecomp.App.Platform;

// a screen the player plays on: the FPS COUNTER's IN GAME shows only while this says so
public interface IPlayScreen : IGlScreen
{
    bool InPlay { get; }
}

// SETTINGS > VISUALS > GRAPHICS "fps counter" (owner 2026-12-24, GitHub #33; 2026-12-26 "an option to be on all the time
// everywhere and an option to change the corner and an option to add a background and background opacity"). One count for
// the whole app: the host calls Frame after every picture it shows, whatever screen drew it (menus, play, loads, movies,
// the ship, the map, photo mode, results, First Hunt), and draws State itself as its own text over the picture (Android:
// FpsCounterView, the PC: DesktopApp). So it is never in a screenshot or an exported video.
// The rate is over half a second of real time, not a number of frames: at 10 fps a count of 60 took 6 s to say so.
public static class FpsCounter
{
    const double Window = 0.5;

    // what shows: Fps -1 = nothing; Box = its background's opacity in percent, 0 = none
    public readonly record struct Look(int Fps, bool Right, bool Bottom, int Box)
    {
        public string Text => Fps < 0 ? "" : Fps + " fps";
    }

    // the player's choices, as whichever screen is up has them (read every frame: a change shows at once)
    public static RecompSettings? Settings { get; set; }
    public static float Fps { get; private set; }
    public static Look State { get; private set; } = new(-1, false, false, 0);

    static long s_from;
    static int s_frames;

    // the next frame starts a new count (another screen, or back from the background: the wait before it isn't a frame)
    public static void Restart() => s_from = 0;

    public static void Frame(IGlScreen screen)
    {
        long now = Stopwatch.GetTimestamp();
        if (s_from == 0)
        {
            s_from = now;
            s_frames = 0;
        }
        else
        {
            s_frames++;
            double t = (now - s_from) / (double)Stopwatch.Frequency;
            if (t >= Window)
            {
                Fps = (float)(s_frames / t);
                s_from = now;
                s_frames = 0;
            }
        }
        RecompSettings? s = Settings;
        bool show = s is { FpsCounter: true } && Fps > 0 && (s.FpsCounterAlways || screen is IPlayScreen { InPlay: true });
        State = !show ? State with { Fps = -1 } : new((int)MathF.Round(Fps), RecompSettings.FpsCornerRight(s!.FpsCounterCorner),
            RecompSettings.FpsCornerBottom(s.FpsCounterCorner), s.FpsCounterBox ? Math.Clamp(s.FpsCounterBoxOpacity, 0, 100) : 0);
    }
}
