using System.Runtime.InteropServices;
using System.Text.Json;
using MphRecomp.App.Platform;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.Desktop;
using OpenTK.Windowing.GraphicsLibraryFramework;
using SixLabors.ImageSharp;
using Image = SixLabors.ImageSharp.Image;
using SixLabors.ImageSharp.PixelFormats;

namespace SecondHunt.Desktop;

// The shared app layer's platform seams on Windows (MphRecomp.App/Platform): the log file, the sound device, PNGs
// through ImageSharp (already MphRead's image library), the cache folder.
internal static class DesktopPlatform
{
    static DesktopAudio? _audio;

    // sound: false opens no sound device (a test run plays silent, --sound 1 to hear it)
    public static void Install(bool sound = true)
    {
        AppPlatform.CacheDir = DesktopPaths.Cache;
        AppPlatform.DecodeImage = DecodeImage;
        AppPlatform.EncodePng = EncodePng;
        AppPlatform.SaveScreenshot = DesktopScreenshots.Save; // photo mode / F12 (DesktopScreenshots.cs)
        _audio = sound ? DesktopAudio.TryOpen() : null;
        if (_audio != null) AppPlatform.Audio = _audio;
        MphRecomp.App.VoiceAudio.Install(DesktopPaths.Root, () => new VoiceCaptureWindows()); // online voice chat (O8)
#if MPH_LINUX
        MphRecomp.Online.Voice.VoiceDevices.OnLoudspeaker = () => true; // no device form factor to read: "unknown = yes"
#else
        MphRecomp.Online.Voice.VoiceDevices.OnLoudspeaker = AudioOutputWindows.OnLoudspeaker; // self duck on push to talk
        AppPlatform.VideoEncoder = VideoEncoderWindows.Create; // a replay's video export (R7): Media Foundation (Linux: none, no EXPORT)
#endif
        MphRecomp.App.ReplayPrepHost.Start = StartReplayPrep;
        // the menus' check of a replay this build hasn't seen play (MphRecomp Replay/ReplayProof.cs), one at a time
        MphRecomp.Replay.ReplayProof.Start = (replay, sidecar, mode) => Spawn("--replayprep", replay, "--sidecar", sidecar, "--mode", mode)?.Dispose();
        MphRecomp.Replay.ReplayProof.Log = line => Log.Info("MPHReplay", line);
        // the import copies' check after an update (Program.cs --keptcheck), at idle priority: the game in front keeps its frames
        MphRecomp.Frontend.ImportGames.StartElsewhere = token =>
        {
            using var child = Spawn("--keptcheck", token) ?? throw new InvalidOperationException("its process didn't start");
            try { child.PriorityClass = System.Diagnostics.ProcessPriorityClass.Idle; } catch (Exception) { }
        };
        // an arena import's bot move solve over worker processes (Program.cs --movesolve; one scene per process)
        MphRecomp.Arenas.BotMoveSolver.Workers = Math.Clamp(Environment.ProcessorCount - 1, 1, 6);
        MphRecomp.Arenas.BotMoveSolver.StartWorker = (room, k) => Spawn("--movesolve", room.ToString(), "--worker", k.ToString())?.Dispose();
    }

    // a replay's keyframes prepared by this app run again (Program.cs --replayprep), below normal priority so the game
    // in front keeps its frames
    static void StartReplayPrep(string replay, string sidecar)
    {
        Spawn("--replayprep", replay, "--sidecar", sidecar)?.Dispose();
    }

    // this app run again with these arguments (and the data folder), below normal priority
    static System.Diagnostics.Process? Spawn(params string[] args)
    {
        try
        {
            string exe = Environment.ProcessPath ?? throw new InvalidOperationException("no process path");
            var psi = new System.Diagnostics.ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true };
            if (Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            {
                psi.ArgumentList.Add(typeof(DesktopPlatform).Assembly.Location);
            }
            foreach (string arg in args.Append("--data").Append(DesktopPaths.Root))
            {
                psi.ArgumentList.Add(arg);
            }
            var child = System.Diagnostics.Process.Start(psi);
            if (child != null) child.PriorityClass = System.Diagnostics.ProcessPriorityClass.BelowNormal;
            return child;
        }
        catch (Exception ex)
        {
            Log.Warn("MPHReplay", $"{args[0]} not started: " + ex.Message);
            return null;
        }
    }

    public static string AudioStats() => _audio?.Stats() ?? "no sound device";

    public static void Shutdown()
    {
        _audio?.Dispose();
        _audio = null;
    }

    static (int[] Pixels, int Width, int Height)? DecodeImage(string path)
    {
        using Image<Rgba32> image = Image.Load<Rgba32>(path);
        var px = new int[image.Width * image.Height];
        image.CopyPixelDataTo(MemoryMarshal.AsBytes(px.AsSpan()));
        return (px, image.Width, image.Height);
    }

    public static bool EncodePng(string path, byte[] rgba, int w, int h)
    {
        using Image<Rgba32> image = Image.LoadPixelData<Rgba32>(rgba, w, h);
        image.SaveAsPng(path);
        return true;
    }

    // the window's icon: the app icon's 64 px picture, embedded
    public static OpenTK.Windowing.Common.Input.WindowIcon? WindowIcon()
    {
        try
        {
            using Stream? s = typeof(DesktopPlatform).Assembly.GetManifestResourceStream("appicon64.png");
            if (s == null) return null;
            using Image<Rgba32> image = Image.Load<Rgba32>(s);
            var bytes = new byte[image.Width * image.Height * 4];
            image.CopyPixelDataTo(bytes);
            return new OpenTK.Windowing.Common.Input.WindowIcon(new OpenTK.Windowing.Common.Input.Image(image.Width, image.Height, bytes));
        }
        catch (Exception ex)
        {
            Log.Warn("MPHDesktop", "window icon: " + ex.Message);
            return null;
        }
    }
}

// The window's size and full-screen choice, kept between runs (window.json in the data folder).
// 0.7.0 (owner 2026-12-10: "the game automatically opens in full screen like a normal modern game would"): a first
// run opens full screen; F11 / Alt+Enter still switches and that choice is kept. A window.json from before 0.7.0
// (Version 0) only ever held the old windowed default, so it opens full screen once too.
// Full screen is a borderless window covering the monitor (owner 2026-12-11: "Yes, borderless"), not GLFW's own full
// screen (WindowState.Fullscreen): that one minimized itself whenever another window took focus, even a window on a
// second monitor, and stays on top of everything when kept up.
// It always opens on the main monitor (owner 2026-12-24: "Always open on main"): Windows makes a new window on the monitor
// the game was started from (its icon's, or the Explorer window's), so an icon on a second screen opened it there. SETTINGS
// > VISUALS > GRAPHICS has the same choices as rows (Core RecompMenus.Screen.cs): SetFull, StepSize.
internal static class WindowPrefs
{
    const int CurrentVersion = 1;

    sealed class Prefs
    {
        public int Version { get; set; } // 0 = no file, or a file from before 0.7.0; Save writes CurrentVersion
        public bool Fullscreen { get; set; }
        public int Width { get; set; } = 1280;
        public int Height { get; set; } = 720;
        public bool Maximized { get; set; }
    }

    static bool _full;          // borderless full screen is on (the window itself is a Normal window then)
    static bool _wasMaximized;  // windowed and maximized before going full screen: back to maximized on leaving it

    static bool? _askedFull;    // the menu rows' choice until the window has it (between two frames)
    static OpenTK.Mathematics.Vector2i? _askedSize;

    // a test run (--shot, --quit-after, --script): nothing it does to the window is saved as the player's choice
    public static bool KeepFile { get; set; }

    static string PathOf => Path.Combine(DesktopPaths.Root, "window.json");

    static Prefs Load()
    {
        try
        {
            if (File.Exists(PathOf)) return JsonSerializer.Deserialize<Prefs>(File.ReadAllText(PathOf)) ?? new();
        }
        catch (Exception ex)
        {
            Log.Warn("MPHDesktop", "window.json: " + ex.Message);
        }
        return new();
    }

    public static void Apply(NativeWindow w)
    {
        Prefs p = Load();
        MonitorInfo main = Monitors.GetPrimaryMonitor();
        Place(w, main, SavedSize(p));
        if (p.Version < CurrentVersion) p.Fullscreen = true;
        if (p.Fullscreen)
        {
            _wasMaximized = p.Maximized;
            EnterFull(w, main);
        }
        else
        {
            if (p.Maximized) w.WindowState = WindowState.Maximized;
            Log.Info("MPHDesktop", $"window on {main.Name}: {w.ClientSize.X}x{w.ClientSize.Y} at {w.ClientLocation.X},{w.ClientLocation.Y}{(p.Maximized ? ", maximized" : "")}");
        }
    }

    static OpenTK.Mathematics.Vector2i SavedSize(Prefs p) => new(Math.Max(640, p.Width), Math.Max(360, p.Height));

    // the biggest picture a window with a title bar can have on this monitor, beside the taskbar
    static OpenTK.Mathematics.Vector2i Room(NativeWindow w, MonitorInfo m, out int top)
    {
        int bottom;
        unsafe { GLFW.GetWindowFrameSize(w.WindowPtr, out _, out top, out _, out bottom); }
        return new(m.WorkArea.Size.X, m.WorkArea.Size.Y - top - bottom);
    }

    // a window of this size (no bigger than fits) in the middle of this monitor, its title bar on the screen
    static void Place(NativeWindow w, MonitorInfo m, OpenTK.Mathematics.Vector2i size)
    {
        OpenTK.Mathematics.Vector2i room = Room(w, m, out int top);
        size = OpenTK.Mathematics.Vector2i.ComponentMin(size, room);
        w.ClientLocation = new(m.WorkArea.Min.X + (room.X - size.X) / 2, m.WorkArea.Min.Y + top + (room.Y - size.Y) / 2);
        w.ClientSize = size;
    }

    // cover the monitor with a borderless window
    static void EnterFull(NativeWindow w, MonitorInfo m)
    {
        if (w.WindowState != WindowState.Normal) w.WindowState = WindowState.Normal;
        OpenTK.Mathematics.Box2i area = m.ClientArea;
        w.WindowBorder = WindowBorder.Hidden;
        w.ClientLocation = area.Min;
        w.ClientSize = area.Size;
        _full = true;
        Log.Info("MPHDesktop", $"full screen (borderless) on {m.Name}: {area.Size.X}x{area.Size.Y} at {area.Min.X},{area.Min.Y}");
    }

    static void LeaveFull(NativeWindow w)
    {
        MonitorInfo m = w.CurrentMonitor;
        _full = false;
        w.WindowBorder = WindowBorder.Resizable;
        Place(w, m, SavedSize(Load()));
        if (_wasMaximized) w.WindowState = WindowState.Maximized;
    }

    public static void Toggle(NativeWindow w)
    {
        if (_full) LeaveFull(w);
        else
        {
            if (w.WindowState == WindowState.Normal) Save(w); // keep the windowed size to come back to
            _wasMaximized = w.WindowState == WindowState.Maximized;
            EnterFull(w, w.CurrentMonitor);
        }
        Save(w);
    }

    // ---- SETTINGS > VISUALS > GRAPHICS (Core RecompMenus.Screen.cs) ----

    public static bool Full => _askedFull ?? _full;

    // full screen or a window, on the monitor it's on, as F11. The window changes between two frames (later)
    public static void SetFull(NativeWindow w, bool on, Action<Action> later)
    {
        _askedFull = on;
        later(() =>
        {
            if (_askedFull is not bool want) return;
            _askedFull = null;
            if (want != _full) Toggle(w);
        });
    }

    // the usual 16:9 sizes; the row offers the ones that fit beside the taskbar on the monitor the window is on
    static readonly OpenTK.Mathematics.Vector2i[] Sizes =
    {
        new(960, 540), new(1280, 720), new(1600, 900), new(1920, 1080), new(2560, 1440), new(3200, 1800), new(3840, 2160),
    };

    // the picture's size now, whatever it was dragged to; MAXIMIZED while it is
    public static string SizeName(NativeWindow w) =>
        _askedSize is { } asked ? $"{asked.X} X {asked.Y}"
        : w.WindowState == WindowState.Maximized ? "MAXIMIZED"
        : $"{w.ClientSize.X} X {w.ClientSize.Y}";

    public static void StepSize(NativeWindow w, int step, Action<Action> later)
    {
        if (Full) return;
        OpenTK.Mathematics.Vector2i room = Room(w, w.CurrentMonitor, out _);
        var fit = Array.FindAll(Sizes, s => s.X <= room.X && s.Y <= room.Y);
        if (fit.Length == 0) return;
        _askedSize = Next(fit, _askedSize ?? w.ClientSize, step);
        later(() =>
        {
            if (_askedSize is not { } size) return;
            _askedSize = null;
            if (_full) return;
            if (w.WindowState != WindowState.Normal) w.WindowState = WindowState.Normal;
            Place(w, w.CurrentMonitor, size);
            Save(w);
        });
    }

    // the size after (or before) this one, round to the other end; from a size in between, the nearest one that way
    static OpenTK.Mathematics.Vector2i Next(OpenTK.Mathematics.Vector2i[] sizes, OpenTK.Mathematics.Vector2i now, int step)
    {
        int at = Array.IndexOf(sizes, now);
        if (at >= 0) return sizes[(at + Math.Sign(step) + sizes.Length) % sizes.Length];
        int i = step > 0 ? Array.FindIndex(sizes, s => s.X > now.X) : Array.FindLastIndex(sizes, s => s.X < now.X);
        return i >= 0 ? sizes[i] : step > 0 ? sizes[0] : sizes[^1];
    }

    public static void Save(NativeWindow w)
    {
        if (KeepFile) return;
        try
        {
            Prefs p = Load();
            p.Version = CurrentVersion;
            // closed while minimized (from the taskbar): keep the last full-screen/maximized choice instead of saving
            // "windowed"
            if (w.WindowState != WindowState.Minimized)
            {
                p.Fullscreen = _full;
                p.Maximized = _full ? _wasMaximized : w.WindowState == WindowState.Maximized;
            }
            if (!_full && w.WindowState == WindowState.Normal)
            {
                p.Width = w.ClientSize.X;
                p.Height = w.ClientSize.Y;
            }
            File.WriteAllText(PathOf, JsonSerializer.Serialize(p));
        }
        catch (Exception ex)
        {
            Log.Warn("MPHDesktop", "window.json: " + ex.Message);
        }
    }
}
