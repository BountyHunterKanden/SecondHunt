using System.Runtime.InteropServices;
using System.Text.Json;
using MphRecomp.App.Platform;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.Desktop;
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

// The window's size and full-screen choice, kept between runs (window.json in the data folder)
internal static class WindowPrefs
{
    sealed class Prefs
    {
        public bool Fullscreen { get; set; }
        public int Width { get; set; } = 1280;
        public int Height { get; set; } = 720;
        public bool Maximized { get; set; }
    }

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
        w.ClientSize = new OpenTK.Mathematics.Vector2i(Math.Max(640, p.Width), Math.Max(360, p.Height));
        w.CenterWindow();
        if (p.Fullscreen) w.WindowState = WindowState.Fullscreen;
        else if (p.Maximized) w.WindowState = WindowState.Maximized;
    }

    public static void Toggle(NativeWindow w)
    {
        w.WindowState = w.WindowState == WindowState.Fullscreen ? WindowState.Normal : WindowState.Fullscreen;
        Save(w);
    }

    public static void Save(NativeWindow w)
    {
        try
        {
            Prefs p = Load();
            p.Fullscreen = w.WindowState == WindowState.Fullscreen;
            p.Maximized = w.WindowState == WindowState.Maximized;
            if (w.WindowState == WindowState.Normal)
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
