using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using MphRecomp.App.Gl;
using MphRecomp.App.Platform;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.Common.Input;
using OpenTK.Windowing.Desktop;
using OpenTK.Windowing.GraphicsLibraryFramework;

namespace SecondHunt.Desktop;

// The game window and its GL contexts. The screens in MphRecomp.App are written the way Android runs them: each one on
// its own GL context, which it fills as it goes (meshes, textures, programs) and which is thrown away with the screen
// (a GLSurfaceView's EGL context dies with its activity). So each screen here gets a fresh WGL context on this window
// (same pixel format: 8-bit RGBA, 24-bit depth, 8-bit stencil), made current while it draws and deleted when it closes,
// which frees everything it made. The window's own GLFW context only loads the GL entry points.
//
// GL: a desktop 4.3 compatibility context, whose ES 3 compatibility runs the screens' "#version 300 es" shaders as they
// are. A driver without 4.3 gets 3.3 and the shaders' version line adapted (ShaderSourceFilter).
internal sealed unsafe class GlWindow : IDisposable
{
    public NativeWindow Window { get; }
    readonly IntPtr _hdc, _bootContext;
    readonly int _major, _minor;
    readonly delegate* unmanaged<IntPtr, IntPtr, int*, IntPtr> _createContextAttribs;
    readonly delegate* unmanaged<int, int> _swapInterval;
    readonly delegate* unmanaged<int> _getSwapInterval;
    IntPtr _current;
    // the swap interval each context should have (1 = vsync, 0 = none: SETTINGS frame rate, DesktopApp), and what each
    // context was last given (wglSwapIntervalEXT applies to the current context only)
    int _interval = 1;
    readonly Dictionary<IntPtr, int> _applied = new();
    public string Renderer { get; } = "";

    public GlWindow(string title, WindowIcon? icon, bool background = false)
    {
        NativeWindow? window = null;
        foreach (Version v in new[] { new Version(4, 3), new Version(3, 3) })
        {
            var settings = new NativeWindowSettings
            {
                Title = title,
                ClientSize = new OpenTK.Mathematics.Vector2i(1280, 720),
                MinimumClientSize = new OpenTK.Mathematics.Vector2i(320, 240),
                API = ContextAPI.OpenGL,
                APIVersion = v,
                Profile = ContextProfile.Compatability,
                Flags = ContextFlags.Default,
                RedBits = 8, GreenBits = 8, BlueBits = 8, AlphaBits = 8,
                DepthBits = 24,
                StencilBits = 8,
                StartVisible = false,
                // OpenTK's default (true) calls Focus() while the window is made, which takes the foreground even hidden: a
                // test run's ShowBehind came too late (owner 2026-12-26). A normal start takes focus in DesktopApp.Run
                StartFocused = !background,
                Vsync = VSyncMode.Off,
                Icon = icon,
                AutoLoadBindings = false,
            };
            try
            {
                window = new NativeWindow(settings);
                _major = v.Major;
                _minor = v.Minor;
                break;
            }
            catch (Exception ex)
            {
                Log.Warn("MPHGl", $"no GL {v} compatibility context: {ex.Message}");
            }
        }
        Window = window ?? throw new InvalidOperationException(
            "This PC's graphics driver has no OpenGL 3.3. Update the graphics driver and try again.");
        Window.MakeCurrent();
        _hdc = wglGetCurrentDC();
        _bootContext = wglGetCurrentContext();
        _current = _bootContext;
        _createContextAttribs = (delegate* unmanaged<IntPtr, IntPtr, int*, IntPtr>)wglGetProcAddress("wglCreateContextAttribsARB");
        _swapInterval = (delegate* unmanaged<int, int>)wglGetProcAddress("wglSwapIntervalEXT");
        _getSwapInterval = (delegate* unmanaged<int>)wglGetProcAddress("wglGetSwapIntervalEXT");
        if (_createContextAttribs == null)
        {
            throw new InvalidOperationException("The graphics driver doesn't offer wglCreateContextAttribsARB.");
        }
        GLES30.Load(name => GLFW.GetProcAddress(name));
        Renderer = $"{GLES30.GlGetString(GLES30.GlRenderer)} | {GLES30.GlGetString(GLES30.GlVersion)} | {GLES30.GlGetString(GLES30.GlVendor)}";
        string extensions = GLES30.GlGetString(GLES30.GlExtensions) ?? "";
        bool es3 = (_major, _minor).CompareTo((4, 3)) >= 0 || extensions.Contains("GL_ARB_ES3_compatibility", StringComparison.Ordinal);
        if (!es3)
        {
            GLES30.ShaderSourceFilter = DesktopShader;
        }
        Log.Info("MPHGl", $"GL {_major}.{_minor} compatibility: {Renderer}{(es3 ? "" : " (no ES3 compatibility: shaders adapted)")}");
    }

    // "#version 300 es" -> GLSL 3.30 (the same language; the precision statements mean nothing there)
    static string DesktopShader(string source)
    {
        if (!source.StartsWith("#version 300 es", StringComparison.Ordinal)) return source;
        string body = source["#version 300 es".Length..];
        body = Regex.Replace(body, @"^\s*precision\s+\w+\s+\w+\s*;", "", RegexOptions.Multiline);
        return "#version 330" + body;
    }

    // a new GL context for a screen, made current
    public IntPtr CreateContext()
    {
        const int MajorVersion = 0x2091, MinorVersion = 0x2092, ProfileMask = 0x9126, CompatibilityProfile = 0x0002;
        int* attribs = stackalloc int[] { MajorVersion, _major, MinorVersion, _minor, ProfileMask, CompatibilityProfile, 0 };
        IntPtr context = _createContextAttribs(_hdc, IntPtr.Zero, attribs);
        if (context == IntPtr.Zero)
        {
            throw new InvalidOperationException($"wglCreateContextAttribsARB failed (error {Marshal.GetLastWin32Error()})");
        }
        MakeCurrent(context);
        ApplyInterval(); // vsync, per context (SetVsync)
        // ES 3 behaviour a desktop context has off by default: shader-set point sizes, seamless cube maps
        GLES30.GlEnable(0x8642); // GL_PROGRAM_POINT_SIZE
        GLES30.GlEnable(0x884F); // GL_TEXTURE_CUBE_MAP_SEAMLESS
        var bits = new int[1];
        GLES30.GlGetIntegerv(0x0D56, bits, 0); // GL_DEPTH_BITS
        int depth = bits[0];
        GLES30.GlGetIntegerv(0x0D57, bits, 0); // GL_STENCIL_BITS
        Log.Info("MPHGl", $"screen context: depth {depth} bits, stencil {bits[0]} bits, error 0x{GLES30.GlGetError():X}");
        return context;
    }

    public void MakeCurrent(IntPtr context)
    {
        if (context == _current) return;
        if (!wglMakeCurrent(_hdc, context))
        {
            throw new InvalidOperationException($"wglMakeCurrent failed (error {Marshal.GetLastWin32Error()})");
        }
        _current = context;
        GLES30.UseContext(context); // each screen's context keeps its own tracked GL state (GLES30 TRACKED STATE)
        if (context != _bootContext && _applied.TryGetValue(context, out int had) && had != _interval) ApplyInterval();
    }

    // vsync on or off for every screen's context (each gets it as it's next made current)
    // the refresh of the monitor the window's middle is on (the primary one if none), 0 if unknown: the game's paced clock
    // (App FramePacing.cs, issue 13)
    public int MonitorHz()
    {
        try
        {
            GLFW.GetWindowPos(Window.WindowPtr, out int wx, out int wy);
            GLFW.GetWindowSize(Window.WindowPtr, out int ww, out int wh);
            int cx = wx + ww / 2, cy = wy + wh / 2;
            int hz = 0;
            foreach (MonitorInfo m in Monitors.GetMonitors())
            {
                VideoMode mode = m.CurrentVideoMode;
                if (hz == 0) hz = mode.RefreshRate; // (the first: the primary)
                if (cx >= m.ClientArea.Min.X && cy >= m.ClientArea.Min.Y && cx < m.ClientArea.Min.X + mode.Width && cy < m.ClientArea.Min.Y + mode.Height)
                    return mode.RefreshRate;
            }
            return hz;
        }
        catch (Exception)
        {
            return 0;
        }
    }

    public void SetVsync(bool on)
    {
        _interval = on ? 1 : 0;
        if (_current != _bootContext && _applied.ContainsKey(_current)) ApplyInterval();
    }

    void ApplyInterval()
    {
        if (_swapInterval != null) _swapInterval(_interval);
        _applied[_current] = _interval;
        if (_getSwapInterval != null) Log.Info("MPHGl", $"swap interval {_interval} asked, {_getSwapInterval()} in effect");
    }

    // frees everything the screen made in it
    public void DeleteContext(IntPtr context)
    {
        if (context == IntPtr.Zero) return;
        if (_current == context) MakeCurrent(_bootContext);
        _applied.Remove(context);
        GLES30.ForgetContext(context);
        wglDeleteContext(context);
    }

    public void Swap() => SwapBuffers(_hdc);

    // shows the window behind the others without activating it: a test run (--shot, --quit-after, --script) mustn't take
    // the owner's focus or mouse while they work (owner 2026-10-24)
    public void ShowBehind()
    {
        IntPtr hwnd = GLFW.GetWin32Window(Window.WindowPtr);
        ShowWindow(hwnd, 4); // SW_SHOWNOACTIVATE
        SetWindowPos(hwnd, (IntPtr)1, 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010); // HWND_BOTTOM; SWP_NOSIZE | NOMOVE | NOACTIVATE
    }

    // Windows marks a window "Not Responding" (and swaps in a frozen ghost copy the moment you click back to it) when
    // its thread hasn't taken a message off its queue for 5 s, even while it polls every frame: an idle map maker in
    // the background gets none (owner 2026-10-30: "every time i go back to the window it says not responding"). An
    // empty message to ourselves once a second gives each idle second one to take
    long _lastNudge;

    public void KeepResponsive()
    {
        long now = Environment.TickCount64;
        if (now - _lastNudge < 1000) return;
        _lastNudge = now;
        PostMessage(GLFW.GetWin32Window(Window.WindowPtr), 0, IntPtr.Zero, IntPtr.Zero); // WM_NULL
    }

    public void Dispose()
    {
        Window.Dispose();
    }

    [DllImport("opengl32.dll")] static extern IntPtr wglGetCurrentDC();
    [DllImport("opengl32.dll")] static extern IntPtr wglGetCurrentContext();
    [DllImport("opengl32.dll", SetLastError = true)] static extern bool wglMakeCurrent(IntPtr hdc, IntPtr hglrc);
    [DllImport("opengl32.dll")] static extern bool wglDeleteContext(IntPtr hglrc);
    [DllImport("opengl32.dll", CharSet = CharSet.Ansi, BestFitMapping = false)] static extern IntPtr wglGetProcAddress(string name);
    [DllImport("gdi32.dll")] static extern bool SwapBuffers(IntPtr hdc);
    [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hwnd, int cmd);
    [DllImport("user32.dll")] static extern bool PostMessage(IntPtr hwnd, uint msg, IntPtr w, IntPtr l);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
}
