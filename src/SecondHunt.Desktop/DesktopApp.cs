using System.Diagnostics;
using System.Drawing;
using MphRecomp.App;
using MphRecomp.App.Gl;
using MphRecomp.App.Platform;
using MphRecomp.Frontend;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.Common.Input;
using OpenTK.Windowing.Desktop;
using OpenTK.Windowing.GraphicsLibraryFramework;
using SecondHunt.Desktop.Screens;
using SecondHunt.Desktop.Ui;

namespace SecondHunt.Desktop;

// The Windows app: one window, and the screens Android opens as activities, here a stack drawn top-first. The game's
// menus (FrontendRenderer), the game itself (CampaignRenderer: the campaign and matches), and this host's own setup,
// lobby and credits. Each screen gets its own GL context (GlWindow) that dies with it. The hand-offs match the Android
// app's: starting a game closes the menus and leaving it opens them fresh on the main menu; the lobby and the credits
// sit over what opened them (its sound paused) and go back to it.
internal sealed class DesktopApp : IDisposable
{
    sealed class Entry
    {
        public required IGlScreen Screen;
        public IntPtr Context;
        public int Width = -1, Height = -1;
        public bool Created;
        public OverlayDrawer? Overlay; // the campaign's status line and centred panel
    }

    readonly GlWindow _gl;
    readonly DesktopInput _input;
    readonly List<Entry> _stack = new();
    readonly Queue<Action> _deferred = new();
    readonly AppOptions _options;
    public bool Background => _options.Background; // a test run: never takes focus or the mouse
    FrontendRenderer? _front;
    CampaignRenderer? _game;
    readonly TextOverlay _status = new(TextOverlay.Kind.Status), _panel = new(TextOverlay.Kind.Panel), _note = new(TextOverlay.Kind.Status), _fps = new(TextOverlay.Kind.Status);
    // the centred panel's line under a click (DesktopInput: the ship's save prompt / game over rows)
    public (string Text, int Line)? PanelLineAt(float x, float y) => _panel.LineAt(x, y);
    double _noteUntil;
    MapEditorHost? _mapMaker; // --screen mapmaker (MAP MAKER E0, dev builds): the editor, and where a played map comes back to
    readonly Stopwatch _clock = Stopwatch.StartNew();
    bool _minimized, _audioPausedForMinimize;
    int _frames;
    double _perfSum, _perfWorst;
    // SETTINGS frame rate (RecompSettings.FpsLimit): re-read when the settings file changes (the menus and the pause menu
    // save it), unless --fpscap set it for this run. 0 = vsync, -1 = unlimited, else a cap (FrameLimiter).
    readonly FrameLimiter _limiter = new();
    int _fpsLimit = int.MinValue;
    DateTime _settingsStamp;
    double _settingsCheckAt;

    public DesktopApp(AppOptions options)
    {
        _options = options;
        WindowIcon? icon = DesktopPlatform.WindowIcon();
        _gl = new GlWindow(BuildFlags.AppName, icon, options.Background);
        DesktopCrashLog.Gpu = _gl.Renderer;
        _input = new DesktopInput(this, _gl.Window);
        if (options.Script != null) _input.SetScript(options.Script);
        NativeWindow w = _gl.Window;
        w.Minimized += e => _minimized = e.IsMinimized;
        w.FileDrop += e =>
        {
            if (Top?.Screen is RomSetupScreen setup && e.FileNames.Length > 0) setup.Dropped(e.FileNames[0]);
            else if (e.FileNames.Length > 0) DroppedReplays(e.FileNames);
        };
        w.Closing += _ => Log.Info("MPHDesktop", "window closing");
        // a test run (--shot, --quit-after, --script) keeps the plain window: restoring a saved maximized or fullscreen
        // window shows and activates it, which took the owner's focus and, in a match, the mouse (owner 2026-10-24)
        WindowPrefs.KeepFile = options.Background;
        if (!options.Background) WindowPrefs.Apply(w);
        // SETTINGS > VISUALS > GRAPHICS, SCREEN MODE and WINDOW SIZE (owner 2026-12-24): the window changes between two frames (Defer)
        MphRecomp.Frontend.RecompMenus.ScreenFull = () => WindowPrefs.Full;
        MphRecomp.Frontend.RecompMenus.ScreenSetFull = on => WindowPrefs.SetFull(w, on, Defer);
        MphRecomp.Frontend.RecompMenus.WindowSizeName = () => WindowPrefs.SizeName(w);
        MphRecomp.Frontend.RecompMenus.WindowSizeStep = step => WindowPrefs.StepSize(w, step, Defer);
        if (!RomSetup.IsExtracted(DesktopPaths.Game))
        {
            var setup = new RomSetupScreen(DesktopPaths.Game, () => Defer(() => { Pop(); OpenFrontend(0); }));
            Push(setup);
            if (options.Rom != null) setup.Dropped(options.Rom); // --rom: no picker (as Android's dev rom.nds)
        }
        else if (options.Launch is { } launch && launch.TryGetValue("screen", out string? screen))
        {
            // --screen credits|lobby: one of this host's own screens on its own (dev builds; testing)
            if (screen == "mapmaker")
            {
                OpenMapMaker(launch.TryGetValue("mmscript", out string? mm) ? mm : null);
                return;
            }
            // --screen mapperf --target 42000 (dev builds): the Odin's map maker perf test map, built here and played solo
            if (screen == "mapperf")
            {
                Directory.SetCurrentDirectory(DesktopPaths.Game);
                MphRead.Paths.UpdatePaths();
                MphRead.Paths.ChooseMphPath();
                int target = launch.TryGetValue("target", out string? t) && int.TryParse(t, out int n) ? n : 30000;
                var (world, tris) = MphRecomp.Arenas.Editor.MapCompiler.PerfWorld(target);
                string room = MphRecomp.Arenas.Editor.MapCompiler.Compile(world, Path.Combine(DesktopPaths.Root, "mapperf"),
                    new OpenTK.Mathematics.Vector3(0, 2, 0), 0, null, perfRenderOnly: true);
                Log.Info("MapMaker", $"mapperf target {target}: {tris} triangles");
                StartGame(new Dictionary<string, string> { ["match"] = "Battle", ["arena"] = room, ["solo"] = "1", ["fp"] = "1", ["spawnnow"] = "1" });
                return;
            }
            OpenFrontend(18);
            if (screen == "credits") PushOver(new CreditsScreen(() => Defer(PopBack)));
            else PushOver(new LobbyScreen(DesktopPaths.Game, Path.Combine(DesktopPaths.Root, "lobby.json"),
                args => Defer(() => StartGame(args)), () => Defer(PopBack)));
        }
        else if (options.Launch != null)
        {
            // straight in, no menus: the ROM's paths as the menus would have set them (imported Echoes arenas are only
            // found once they're known: EchoesArena.EnsureRegistered)
            Directory.SetCurrentDirectory(DesktopPaths.Game);
            MphRead.Paths.UpdatePaths();
            MphRead.Paths.ChooseMphPath();
            StartGame(options.Launch);
        }
        else
        {
            OpenFrontend(options.StartPage);
        }
    }

    // the frame rate setting, from --fpscap or the settings file (checked twice a second)
    void CheckFrameRate()
    {
        int limit = _fpsLimit;
        if (_options.FpsCap is int cap)
        {
            limit = cap;
        }
        else
        {
            double now = _clock.Elapsed.TotalSeconds;
            if (now < _settingsCheckAt && _fpsLimit != int.MinValue) return;
            _settingsCheckAt = now + 0.5;
            try
            {
                DateTime stamp = File.Exists(DesktopPaths.Settings) ? File.GetLastWriteTimeUtc(DesktopPaths.Settings) : default;
                if (stamp == _settingsStamp && _fpsLimit != int.MinValue) return;
                _settingsStamp = stamp;
                limit = MphRecomp.Config.RecompSettings.Load(DesktopPaths.Settings).FpsLimit;
            }
            catch (IOException)
            {
                return; // being saved: next time
            }
        }
        if (BuildFlags.Public) limit = 0; // the display's rate (vsync): not in the next release (owner 2026-10-18)
        // the game's paced clock steps by the refresh shown (App FramePacing.cs): the monitor's with vsync, the cap's without
        if (limit != _fpsLimit) FramePacing.DisplayHz = limit == 0 ? _gl.MonitorHz() : Math.Max(limit, 0);
        if (limit == _fpsLimit) return;
        _fpsLimit = limit;
        _gl.SetVsync(limit == 0);
        _limiter.Reset();
        Log.Info("MPHDesktop", "frame rate: " + (limit == 0 ? "display (vsync)" : limit < 0 ? "unlimited" : $"{limit} cap, no vsync"));
    }

    Entry? Top => _stack.Count > 0 ? _stack[^1] : null;
    public IGlScreen? TopScreen => Top?.Screen;
    public FrontendRenderer? Front => Top?.Screen == _front ? _front : null;
    public CampaignRenderer? Game => Top?.Screen == _game ? _game : null;

    public void Defer(Action action) => _deferred.Enqueue(action);

    // ---- the loop ----

    // stall finder: the loop's current step, and a watchdog thread that logs it when one frame takes over 2 s (a frozen,
    // "not responding" window says in the log where it is stuck, even if it's closed before it comes back)
    public static volatile string Step = "start";
    static long _loopStamp = Stopwatch.GetTimestamp();

    static void StartWatchdog()
    {
        var thread = new Thread(() =>
        {
            long stalled = 0;   // the frame start a stall was logged for
            double next = 2, seen = 0;
            while (true)
            {
                Thread.Sleep(500);
                long stamp = Interlocked.Read(ref _loopStamp);
                if (stalled != 0 && stamp != stalled)
                {
                    Log.Warn("MPHDesktop", $"main loop running again after about {seen:0.0} s");
                    stalled = 0;
                    next = 2;
                }
                seen = Stopwatch.GetElapsedTime(stamp).TotalSeconds;
                if (seen >= next)
                {
                    Log.Warn("MPHDesktop", $"main loop stalled {seen:0.0} s in step '{Step}'");
                    stalled = stamp;
                    next *= 2;
                }
            }
        }) { IsBackground = true, Name = "loop watchdog", Priority = ThreadPriority.BelowNormal };
        thread.Start();
    }

    public void Run()
    {
        NativeWindow w = _gl.Window;
        StartWatchdog();
        if (_options.Background) _gl.ShowBehind();
        else
        {
            w.IsVisible = true;
            w.Focus();
        }
#if MPH_LINUX
        // a logout or kill (SIGTERM, SIGHUP, Ctrl+C) closes the window like its X does. .NET's own way ends the process under
        // the running loop, which crashed in native code after the save (2026-12-26). A second one ends it at once
        bool asked = false;
        void Ask(System.Runtime.InteropServices.PosixSignalContext c)
        {
            c.Cancel = !Volatile.Read(ref asked);
            Volatile.Write(ref asked, true);
        }
        using var term = System.Runtime.InteropServices.PosixSignalRegistration.Create(System.Runtime.InteropServices.PosixSignal.SIGTERM, Ask);
        using var hup = System.Runtime.InteropServices.PosixSignalRegistration.Create(System.Runtime.InteropServices.PosixSignal.SIGHUP, Ask);
        using var interrupt = System.Runtime.InteropServices.PosixSignalRegistration.Create(System.Runtime.InteropServices.PosixSignal.SIGINT, Ask);
#endif
        long lastSwap = Stopwatch.GetTimestamp();
        while (!w.IsExiting)
        {
#if MPH_LINUX
            if (Volatile.Read(ref asked)) w.Close();
#endif
            CheckFrameRate();
            Interlocked.Exchange(ref _loopStamp, Stopwatch.GetTimestamp());
            Step = "limiter";
            if (_fpsLimit > 0) _limiter.Wait(_fpsLimit); // before the input, so a frame draws what was pressed just now
            Step = "window events";
            w.NewInputFrame();
            NativeWindow.ProcessWindowEvents(false);
            if (w.IsExiting) break;
            _gl.KeepResponsive();
            Step = "input";
            _input.Poll();
            Step = "map maker poll";
            if (_mapMaker != null) PollMapMaker();
            Step = "deferred";
            while (_deferred.TryDequeue(out Action? action)) action();
            if (_stack.Count == 0)
            {
                w.Close();
                break;
            }
            if ((_minimized || w.FramebufferSize.X <= 0 || w.FramebufferSize.Y <= 0) && Top is { Created: true } net
                && net.Screen is CampaignRenderer { NetKeepsRunning: true } && !_audioPausedForMinimize)
            {
                // recomp (11-25 Discord, DailyElectricianYT): a LAN / online match runs on while minimized (a fullscreen
                // window minimizes itself when another screen is clicked): its steps send this seat's inputs. Stopped,
                // the seat went silent, the host dropped it after 10 s (MatchNet.cs) and took it back as a respawn
                // (PlayerNet NetReconnect); a host stopped the match for everyone. Its pictures go nowhere; the sound plays on
                Step = "draw (minimized)";
                _gl.MakeCurrent(net.Context);
                net.Screen.OnDrawFrame();
                _input.AfterFrame();
                Step = "swap (minimized)";
                _gl.Swap();
                Thread.Sleep(15); // (no vsync wait while minimized: about 60 a second, the steps go by the clock)
                _limiter.Reset();
                continue;
            }
            if (_minimized || w.FramebufferSize.X <= 0 || w.FramebufferSize.Y <= 0)
            {
                // as an Android app in the background: nothing drawn, the sound paused
                if (!_audioPausedForMinimize)
                {
                    _audioPausedForMinimize = true;
                    PauseTopAudio();
                }
                Thread.Sleep(30);
                _limiter.Reset();
                continue;
            }
            if (_audioPausedForMinimize)
            {
                _audioPausedForMinimize = false;
                ResumeTopAudio();
            }
            Step = "draw";
            DrawFrame();
            Step = "swap";
            _gl.Swap();
            Step = "after swap";
            // vsync asked for but the driver doesn't wait (forced off in its control panel): don't run the GPU flat out
            // (about 250 frames a second at most). A cap or UNLIMITED: no floor
            double ms = Stopwatch.GetElapsedTime(lastSwap).TotalMilliseconds;
            if (_fpsLimit == 0 && ms < 4) Thread.Sleep(1);
            lastSwap = Stopwatch.GetTimestamp();
            _frames++;
            if (_options.QuitAfterFrames > 0) // test runs: frame rate over each 300 frames (measurements)
            {
                _perfSum += ms; _perfWorst = Math.Max(_perfWorst, ms);
                if (_frames % 300 == 0)
                {
                    Log.Info("MPHPerf", $"frames {_frames - 299}-{_frames}: {300000.0 / _perfSum:0} fps average, slowest frame {_perfWorst:0.0} ms");
                    _perfSum = 0; _perfWorst = 0;
                }
            }
            if (_frames % 600 == 0) Log.Info("MPHAudio", "sound device: " + DesktopPlatform.AudioStats());
            if (_options.ShotPath != null && _options.ShotFrames.Contains(_frames))
            {
                Screenshot(_options.ShotFrames.Count == 1 ? _options.ShotPath
                    : Path.ChangeExtension(_options.ShotPath, null) + $"_{_frames}.png");
            }
            if (_options.QuitAfterFrames > 0 && _frames >= _options.QuitAfterFrames) w.Close();
            if (_options.CrashTest && _frames == 120) CrashTestNow();
        }
        while (_stack.Count > 0) Pop();
    }

    void DrawFrame()
    {
        Entry top = Top!;
        _gl.MakeCurrent(top.Context);
        int width = _gl.Window.FramebufferSize.X, height = _gl.Window.FramebufferSize.Y;
        if (!top.Created)
        {
            top.Created = true;
            top.Screen.OnSurfaceCreated();
            top.Overlay = new OverlayDrawer();
            top.Overlay.Init();
        }
        if (width != top.Width || height != top.Height)
        {
            top.Width = width;
            top.Height = height;
            top.Screen.OnSurfaceChanged(width, height);
            FpsCounter.Restart(); // (a load isn't a frame)
        }
        top.Screen.OnDrawFrame();
        // --drawrepeat N (measurements): the frame drawn N times before the swap, the extra ones with no game step behind
        // them, as a screen N times faster would; the pace log's frames a second then say what this PC could reach
        // even where the driver forces vsync
        for (int i = 1; i < _options.DrawRepeat; i++) top.Screen.OnDrawFrame();
        // this host's text over the game: the status line (top left) and the centred panel (game over, match results);
        // the menus' own status (a load failure) the same way
        FpsCounter.Frame(top.Screen);
        FpsCounter.Look fps = FpsCounter.State;
        _fps.Set(fps.Text);
        float s = Math.Max(0.6f, Math.Min(width / 1280f, height / 720f));
        if (top.Screen == _game || top.Screen == _front)
        {
            // (the status line starts under FPS COUNTER at the top left)
            _status.Draw(top.Overlay!, 0, fps is { Fps: >= 0, Right: false, Bottom: false } ? _fps.CornerHeight : 0, width, height, s, center: false);
            _panel.Draw(top.Overlay!, 0, 0, width, height, s, center: true);
        }
        if (_mapMaker != null && top.Screen == _mapMaker.Screen)
        {
            _mapMaker.View.StatusTop = _note.Top;   // last frame's: the lesson sits above the (wrapped) status lines
            _mapMaker.View.Draw(top.Overlay!, width, height, s);
        }
        if (_clock.Elapsed.TotalSeconds < _noteUntil)
        {
            // the map maker's long status lines wrap clear of its paint swatch (112 px in from the bottom right corner)
            _note.Draw(top.Overlay!, 0, height - 60 * s, width, height, s, center: false, maxWidth: _mapMaker != null && top.Screen == _mapMaker.Screen ? width - 124 : width);
        }
        // FPS COUNTER over everything; at the bottom left it sits on top of a note
        _fps.DrawCorner(top.Overlay!, width, height, s, fps.Right, fps.Bottom, fps.Box,
            fps.Bottom && !fps.Right && _clock.Elapsed.TotalSeconds < _noteUntil ? height - _note.Top : 0);
        _input.AfterFrame();
    }

    // replay files dropped on the window (past the ROM setup): kept with the shared replays (REPLAYS > SHARED WITH ME, never
    // pushed out by the last ten) after the same checks as Android's open-with / share-to (ReplaySharing.cs ReplayImportActivity),
    // or refused with the reason. Before this, a PC player's only way in was copying the file into replays/ by hand, where it
    // counted as their own (the sender's seat shown as "you") and was pruned with their own (owner 2026-12-11 "Yes, build it").
    public void DroppedReplays(string[] files)
    {
        int added = 0;
        string? refused = null;
        foreach (string file in files)
        {
            if (!string.Equals(Path.GetExtension(file), MphRecomp.Replay.ReplayLibrary.Extension, StringComparison.OrdinalIgnoreCase))
            {
                refused ??= Path.GetFileName(file) + " isn't a replay (.mphreplay)";
                continue;
            }
            try
            {
                using FileStream stream = File.OpenRead(file);
                string saved = MphRecomp.Replay.ReplayShare.Import(DesktopPaths.Root, stream);
                Log.Info("MPHReplay", $"imported {file} as {Path.GetFileName(saved)}");
                added++;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                Log.Warn("MPHReplay", $"import of {file} refused: {ex.Message}");
                refused ??= Path.GetFileName(file) + ": " + ex.Message;
            }
        }
        if (added > 0) _front?.Post(s => s.Recomp.ReplayAdded());
        string text = added == 0 ? "Not imported: " + refused
            : (added == 1 ? "Replay" : $"{added} replays") + " added to MULTIPLAYER > REPLAYS > SHARED WITH ME."
              + (refused != null ? "  Not imported: " + refused : "");
        Note(text, 6);
    }

    // a line at the bottom for a few seconds (Android's toasts)
    public void Note(string text, double seconds = 4)
    {
        _note.Set(text);
        _noteUntil = _clock.Elapsed.TotalSeconds + seconds;
    }

    // ---- the stack ----

    void Push(IGlScreen screen)
    {
        IntPtr context = _gl.CreateContext();
        _stack.Add(new Entry { Screen = screen, Context = context });
        _input.ScreenChanged();
    }

    void Pop()
    {
        Entry top = _stack[^1];
        _stack.RemoveAt(_stack.Count - 1);
        _gl.MakeCurrent(top.Context);
        Close(top.Screen);
        if (top.Overlay != null)
        {
            _status.Forget(top.Overlay);
            _panel.Forget(top.Overlay);
            _note.Forget(top.Overlay);
            _fps.Forget(top.Overlay);
            _mapMaker?.View.Forget(top.Overlay);
        }
        _gl.DeleteContext(top.Context); // frees everything the screen made in GL
        _input.ScreenChanged();
    }

    void Close(IGlScreen screen)
    {
        try
        {
            switch (screen)
            {
            case FrontendRenderer front:
                front.Dispose();
                if (_front == front) _front = null;
                break;
            case CampaignRenderer game:
                game.Shutdown();
                game.DisposeAudio();
                game.NetSession?.Dispose(); // the other player hears BYE at once
                if (_game == game) _game = null;
                break;
            case LobbyScreen lobby:
                lobby.Close();
                break;
            }
        }
        catch (Exception ex)
        {
            Log.Warn("MPHDesktop", $"closing {screen.GetType().Name}: {ex.Message}");
        }
    }

    void PauseTopAudio()
    {
        if (Top?.Screen is FrontendRenderer f) f.PauseAudio();
        else if (Top?.Screen is CampaignRenderer g) g.PauseAudio();
    }

    void ResumeTopAudio()
    {
        if (Top?.Screen is FrontendRenderer f) f.ResumeAudio();
        else if (Top?.Screen is CampaignRenderer g) g.ResumeAudio();
    }

    // an overlay screen (lobby, credits) over the current one: the one underneath stops its sound
    void PushOver(IGlScreen screen)
    {
        PauseTopAudio();
        Push(screen);
    }

    // back from an overlay screen: the one underneath carries on (the menus re-read settings the pause menu may have saved)
    void PopBack()
    {
        Pop();
        if (Top?.Screen is FrontendRenderer f)
        {
            f.Post(s => s.Settings.ReloadFrom(DesktopPaths.Settings));
        }
        ResumeTopAudio();
    }

    // ---- the menus ----

    void OpenFrontend(int startPage)
    {
        MatchPrebuild.Dirs = (DesktopPaths.Game, DesktopPaths.Root); // (START's lead-in builds the match: StartGame takes it)
        var front = new FrontendRenderer(DesktopPaths.Game, DesktopPaths.Settings, DesktopPaths.Mods, DesktopPaths.Saves)
        {
            StartPage = startPage,
        };
        if (!BuildFlags.Public)
        {
            // the HD backdrop (dev builds; imports held in Beta 1): the imported models' folder, and where its picture is kept
            front.HdRoot = Path.Combine(DesktopPaths.Root, "hd");
            front.CacheDir = DesktopPaths.Cache;
        }
        front.RequestSink = r => Defer(() => OnFrontRequest(r));
        front.StatusSink = s => _panel.Set(s);
        _front = front;
        Push(front);
    }

    void OnFrontRequest(FrontendRequest request)
    {
        switch (request.Kind)
        {
        case FrontendRequestKind.StartAdventure:
        {
            // files A/B/C = the campaign's save slots 1/2/3: a file with a save continues it, an empty one starts a new
            // game in the Celestial Archives
            int slot = request.Slot + 1;
            bool saved = File.Exists(Path.Combine(DesktopPaths.Saves, $"campaign{slot}.json"));
            var args = new Dictionary<string, string> { ["room"] = "UNIT2_LAND", [saved ? "save" : "slot"] = slot.ToString() };
            // the file's hunter (a new file can play as another once the campaign has been beaten: FileSelect.CreateFile)
            if (saved && new MphRecomp.Campaign.CampaignSaves(DesktopPaths.Saves).TryLoad(slot, out var file, out _))
            {
                foreach (var (key, value) in file!.LaunchArgs()) args[key] = value;
            }
            Log.Info("MPHFrontend", $"StartAdventure -> campaign slot {slot} ({(saved ? "save" : "new")})");
            StartGame(args);
            break;
        }
        case FrontendRequestKind.Multiplayer:
            PushOver(new LobbyScreen(DesktopPaths.Game, Path.Combine(DesktopPaths.Root, "lobby.json"),
                args => Defer(() => StartGame(args)), () => Defer(PopBack)));
            break;
        case FrontendRequestKind.StartMatch: // START GAME in the vanilla multiplayer menu; ExitGame comes back to its lobby
            Log.Info("MPHFrontend", "StartMatch " + request.Arg);
            StartGame(MatchSetupText.LaunchArgs(request.Arg!));
            break;
        case FrontendRequestKind.PlayReplay: // a recorded match from the REPLAYS list (MatchReplay.cs); ExitGame comes back
            Log.Info("MPHFrontend", "PlayReplay " + request.Arg);
            StartGame(new Dictionary<string, string> { ["replay"] = request.Arg! });
            break;
        case FrontendRequestKind.QuitToDesktop: // (the title's corner button)
            Defer(() => _gl.Window.Close());
            break;
        case FrontendRequestKind.Credits:
            PushOver(new CreditsScreen(() => Defer(PopBack)));
            break;
        case FrontendRequestKind.MapMaker: // MULTIPLAYER > MAP MAKER (dev builds until Wave 1b: RecompMenus.MapMakerOffered)
            if (RecompMenus.MapMakerOffered) Defer(() => OpenMapMaker(null));
            break;
        case FrontendRequestKind.OnlineRules: // Options' privacy / code of conduct / 13+ line: the same viewer, that text
            PushOver(new CreditsScreen(() => Defer(PopBack), "online.md"));
            break;
        case FrontendRequestKind.ShareCrashLog:
            ShareCrashLog();
            break;
        case FrontendRequestKind.ShareLog:
            ShareLog();
            break;
        case FrontendRequestKind.ShareReplay: // a replay's EXPORT: a copy in the player's Downloads, shown in Explorer
            ExportReplay(request.Arg);
            break;
        case FrontendRequestKind.ExportDsSave: // SECOND HUNT SETTINGS > EXPORT DS SAVE: the .sav into Downloads, shown in Explorer
            ExportReplay(request.Arg, "save");
            break;
        case FrontendRequestKind.SaveLog: // (the desktop's SAVE LOG is SHARE LOG's save)
            ShareLog();
            break;
        case FrontendRequestKind.OpenDeveloperMenu:
            Note("The developer tools are in the Android build only.");
            break;
        }
    }

    // RECOMP SETTINGS > SAVE LOG: this run's log saved to Downloads\Second Hunt, said on screen and shown in Explorer
    void ShareLog()
    {
        if (DesktopCrashLog.WriteLog() is not string path)
        {
            Note("The log couldn't be saved.");
            return;
        }
        Note("Log saved to Downloads\\Second Hunt: " + Path.GetFileName(path), 6);
        DesktopCrashLog.Show(path);
    }

    // a replay's EXPORT: a copy in Downloads (not the app's own folder, so moving it on loses nothing), shown in Explorer
    void ExportReplay(string? path, string what = "replay")
    {
        if (path == null || !File.Exists(path))
        {
            Note($"That {what} is gone.");
            return;
        }
        try
        {
            string downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            Directory.CreateDirectory(downloads);
            string to = Path.Combine(downloads, Path.GetFileName(path));
            for (int i = 2; File.Exists(to); i++) to = Path.Combine(downloads, $"{Path.GetFileNameWithoutExtension(path)} ({i}){Path.GetExtension(path)}");
            File.Copy(path, to);
            DesktopCrashLog.Show(to);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Note($"The {what} couldn't be saved: " + ex.Message);
        }
    }

    void ShareCrashLog()
    {
        if (DesktopCrashLog.LatestPath() == null)
        {
            Note("No crash reports. SHARE LOG saves the last run's log too.");
            return;
        }
        DesktopCrashLog.Open();
        try { DesktopCrashLog.MarkSeen(); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { } // (offered: the menu won't ask)
    }

    // ---- the game ----

    // a campaign or a match (args: CampaignRenderer.Create's launch args); the menus close meanwhile, as on Android
    void StartGame(Dictionary<string, string> args)
    {
        while (_stack.Count > 0) Pop();
        // a match from the lobby's START was built during its lead-in (MatchPrebuild.cs); anything else is made here
        CampaignRenderer game = MatchPrebuild.Take(args.GetValueOrDefault(MatchSetupText.ArgName), args.GetValueOrDefault("net"))
            ?? CampaignRenderer.Create(DesktopPaths.Game, DesktopPaths.Root, new LaunchArgs(args));
        game.StatusSink = s => _status.Set(s);
        game.ShipSink = s => _panel.Set(s);
        game.ExitSink = () => Defer(ExitGame);
        game.LeavesToMenus = true; // QUIT's YES hands over to the menus at once (CampaignRenderer.LeaveForMenus.cs)
        if (_mapMaker != null) game.LeavesToMenus = false; // (a played map goes back to the editor)
        game.KeyboardMouse = _input.KeyboardMouse;
        game.Gyro = _input.Gyro;
        _input.Gyro.SetInGame(true);
        game.DetailsKey = "F3";
        PauseOverlay pause = game.PauseMenu!;
        pause.Resumed += _input.Gyro.ReloadSettings; // RECOMP SETTINGS may have changed gyro aim
        pause.QuitToDesktop += () => Defer(() => _gl.Window.Close());
        pause.Credits += () => Defer(() =>
        {
            game.PauseAudio();
            Push(new CreditsScreen(() => Defer(PopBack)));
        });
        pause.ShareCrashLog += () => Defer(ShareCrashLog);
        pause.ShareLog += () => Defer(ShareLog);
        pause.SaveLog += () => Defer(ShareLog);
        pause.DevTools += () => Defer(() => Note("The developer tools are in the Android build only."));
        _game = game;
        _status.Set("loading " + (args.TryGetValue("room", out string? room) ? room : "") + "...");
        _panel.Set("");
        Push(game);
    }

    // dev builds' --crashtest 1 (12-10): the process dies in native code at frame 120, inside a breadcrumb step, with no C#
    // report, as a GPU driver crash does, to check the next start's report (DesktopCrashLog.StartExitCheck). Windows' crash
    // box is turned off for this process first (SetErrorMode), so a background test run shows nothing
    static void CrashTestNow()
    {
        Log.Warn("MPHCrash", "--crashtest: a native crash now (dev test)");
        using (MphRecomp.Diagnostics.CrashCrumb.Step("dev crash test (--crashtest): a call to address 1"))
        {
#if !MPH_LINUX
            SetErrorMode(0x8003); // SEM_FAILCRITICALERRORS | SEM_NOGPFAULTERRORBOX | SEM_NOOPENFILEERRORBOX
#endif
            unsafe { ((delegate* unmanaged<void>)1)(); }
        }
    }

#if !MPH_LINUX
    [System.Runtime.InteropServices.DllImport("kernel32.dll")]
    static extern uint SetErrorMode(uint mode);
#endif

    // the game's quit (pause menu QUIT, the end of a match, game over QUIT): back to the main menu, opened fresh
    void ExitGame()
    {
        _input.Gyro.SetInGame(false);
        while (_stack.Count > 0) Pop();
        _status.Set("");
        _panel.Set("");
        if (_mapMaker != null)
        {
            Push(_mapMaker.Screen); // a played map: back to the editor
            if (_playReady > 0) _mapMaker.Screen.PlayTimed(_mapMaker.Screen.LastCompileSeconds, _playReady);
            return;
        }
        OpenFrontend(FrontendSession.ReturnPage()); // the main menu, or the multiplayer lobby after a match
    }

    // MAP MAKER E0: the editor's input and status line; F5 plays the map in Solo, F5 in the game comes back
    void PollMapMaker()
    {
        string? action = _mapMaker!.Scripted();
        if (TopScreen == _mapMaker.Screen)
        {
            bool play = _mapMaker.Poll(action);
            Note(_mapMaker.Screen.Status, 1);
            if (_mapMaker.Menu.TakeLeave() || action == "leave") Defer(LeaveMapMaker);
            else if (play) Defer(PlayMap);
        }
        else if (Game != null && (action == "back" || _gl.Window.KeyboardState.IsKeyPressed(Keys.F5)))
        {
            Defer(ExitGame);
        }
    }

    // the editor on its own screen (--screen mapmaker, or MULTIPLAYER > MAP MAKER: the menus close meanwhile, as for a
    // match), on the map maker folder's map.shmap
    void OpenMapMaker(string? script)
    {
        while (_stack.Count > 0) Pop();
        _status.Set("");
        _panel.Set("");
        Directory.SetCurrentDirectory(DesktopPaths.Game);
        MphRead.Paths.UpdatePaths();
        MphRead.Paths.ChooseMphPath();
        _mapMaker = new MapEditorHost(_gl.Window, new MapEditorScreen(Path.Combine(DesktopPaths.Root, "mapmaker", "map.shmap"))
        {
            DevTools = MphRecomp.Config.RecompSettings.Load(DesktopPaths.Settings).DeveloperMode,   // the F9 test pillars (dev only)
        });
        if (script != null) _mapMaker.SetScript(script);
        Push(_mapMaker.Screen);
    }

    // FILE & PLAY > Back to the menus: the editor closes and the main menu opens (MapEditorMenu.TakeLeave)
    void LeaveMapMaker()
    {
        _mapMaker?.Release();
        while (_stack.Count > 0) Pop();
        _mapMaker = null;
        Note("", 0);
        OpenFrontend(18); // the main menu (page 18, as FrontendSession.ReturnPage), no boot logos
    }

    // E3: PLAY's time from the key to the game's first status (its first drawn frames), shown back in the editor
    Stopwatch? _playClock;
    double _playReady;

    void PlayMap()
    {
        _mapMaker!.Release();
        _playClock = Stopwatch.StartNew();
        _playReady = 0;
        bool bots = _mapMaker.PlayBots;
        string? room;
        try
        {
            room = _mapMaker.Screen.CompileForPlay(Path.Combine(DesktopPaths.Root, "mapmaker"), bots);
        }
        catch (Exception ex)
        {
            Log.Warn("MapMaker", "compile failed: " + ex);
            Note("Couldn't build the map: " + ex.Message);
            return;
        }
        if (room == null) return;
        var args = new Dictionary<string, string> { ["match"] = "Battle", ["arena"] = room, ["solo"] = "1", ["fp"] = "1", ["spawnnow"] = "1" };
        // E4: F6's mode (SoloArena plays it with a goal nobody reaches)
        if (_mapMaker.Screen.PlayMode != MphRead.GameMode.Battle) args["solomode"] = _mapMaker.Screen.PlayMode.ToString();
        // Shift+F5: bots that fight back, when the map got a bots' map (SoloArena keeps them on solobots); Q2: as many as
        // MAP SETTINGS > Hunters asks for, less you
        if (bots && MphRecomp.Arenas.Editor.MapCompiler.LastBotNodes > 1) { args["bots"] = (_mapMaker.Screen.MapPlayers - 1).ToString(); args["solobots"] = "1"; }
        // Q7: the map's doors, force fields, platforms, triggers and artifacts keep their room state for this match
        MphRead.GameState.FreeRoomId = MphRecomp.Arenas.Editor.MapCompiler.RoomId;
        MphRead.GameState.FreeRoomState.Clear();
        if (MphRead.GameState.StorySave == null) MphRead.GameState.UseStorySave(new MphRead.StorySave());
        StartGame(args);
        if (_game is CampaignRenderer game && game.StatusSink is Action<string> sink)
        {
            game.StatusSink = s =>
            {
                if (_playClock != null)
                {
                    _playReady = _playClock.Elapsed.TotalSeconds;
                    _playClock = null;
                    Log.Info("MapMaker", $"PLAY ready in {_playReady:0.00} s (map build {_mapMaker.Screen.LastCompileSeconds:0.00} s"
                        + (bots ? $", bots' map {MphRecomp.Arenas.Editor.MapCompiler.LastBotNodes} nodes" : "") + ")");
                }
                sink(s);
            };
        }
    }

    // ---- window ----

    public void ToggleFullscreen()
    {
        WindowPrefs.Toggle(_gl.Window);
    }

    void Screenshot(string path)
    {
        try
        {
            int w = _gl.Window.FramebufferSize.X, h = _gl.Window.FramebufferSize.Y;
            var raw = new byte[w * h * 4];
            GLES30.GlPixelStorei(GLES30.GlPackAlignment, 4);
            GLES30.GlReadPixels(0, 0, w, h, GLES30.GlRgba, GLES30.GlUnsignedByte, raw);
            var flipped = new byte[raw.Length];
            for (int y = 0; y < h; y++) Buffer.BlockCopy(raw, (h - 1 - y) * w * 4, flipped, y * w * 4, w * 4);
            DesktopPlatform.EncodePng(path, flipped, w, h);
            Log.Info("MPHDesktop", $"screenshot {path} ({w}x{h}) at frame {_frames}");
        }
        catch (Exception ex)
        {
            Log.Warn("MPHDesktop", "screenshot failed: " + ex.Message);
        }
    }

    public void Dispose()
    {
        while (_stack.Count > 0) Pop();
        if (!_options.Background) WindowPrefs.Save(_gl.Window); // a test run mustn't overwrite the owner's window size
        _gl.Dispose();
        _limiter.Dispose();
    }
}

// What the command line asked for (dev and testing): --data <dir>, --page <n> (the menus' first page), any other
// --<name> <value> pairs start the game straight away with those launch args (--room UNIT2_LAND, --save 1,
// --match Battle --arena "Combat Hall"), --shot <png> [--shot-frame <n>[,<n>...]] saves pictures of those frames,
// --quit-after <n> closes after n frames, --rom <file> unpacks that ROM on a first launch without the picker,
// --script "<frame>:<key>,<frame>:click@<x>;<y>" plays key presses and clicks (DesktopInput.SetScript). Runs with --shot,
// --quit-after or --script open behind the other windows without taking focus or the mouse and without sound
// (--background 0 / --sound 1 to override, e.g. a PC host set up for the owner to play)
internal sealed class AppOptions
{
    public string? Data;
    public string? Rom;
    public string? Script;
    public int StartPage;
    public Dictionary<string, string>? Launch;
    public string? ShotPath;
    public List<int> ShotFrames = new() { 300 };
    public int QuitAfterFrames;
    public int? FpsCap; // --fpscap display|unlimited|N: the frame rate setting for this run (measurements)
    public int DrawRepeat = 1; // --drawrepeat N: each frame drawn N times (measurements)
    public bool Background;
    public bool CrashTest; // --crashtest 1 (dev builds): a native crash at frame 120 (DesktopApp.CrashTestNow)
    public bool Sound = true; // --sound 0|1; a background test run is silent unless --sound 1 (owner 2026-11-06)

    public static AppOptions Parse(string[] args)
    {
        var o = new AppOptions();
        var launch = new Dictionary<string, string>();
        bool? background = null, sound = null;
        for (int i = 0; i + 1 < args.Length; i += 2)
        {
            string key = args[i].TrimStart('-', '/'), value = args[i + 1];
            switch (key)
            {
            case "data": o.Data = value; break;
            case "rom": o.Rom = Path.GetFullPath(value); break;
            case "script": o.Script = value; break;
            case "page": int.TryParse(value, out o.StartPage); break;
            case "shot": o.ShotPath = Path.GetFullPath(value); break;
            case "shot-frame": o.ShotFrames = value.Split(',').Select(v => int.TryParse(v, out int n) ? n : 0).ToList(); break;
            case "quit-after": int.TryParse(value, out o.QuitAfterFrames); break;
            case "background": background = value != "0"; break;
            case "sound": sound = value != "0"; break;
            case "drawrepeat": int.TryParse(value, out o.DrawRepeat); break;
            case "crashtest": o.CrashTest = !BuildFlags.Public && value != "0"; break;
            case "fpscap": o.FpsCap = value switch { "display" => 0, "unlimited" => -1, _ => int.TryParse(value, out int f) ? f : null }; break;
            default: launch[key] = value; break;
            }
        }
        if (launch.Count > 0) o.Launch = launch;
        bool session = false;
        o.Background = background ?? (session || o.ShotPath != null || o.QuitAfterFrames > 0 || o.Script != null);
        o.Sound = sound ?? !o.Background;
        return o;
    }
}
