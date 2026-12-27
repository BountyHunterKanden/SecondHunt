using System.Collections.Concurrent;
using System.Diagnostics;
using MphRead;
using MphRead.Formats.Sound;
using MphRecomp.Frontend;
using MphRecomp.Media;
using MphRecomp.PrimeMusic;

namespace MphRecomp.App;

// Runs the front end (FrontendSession) on this GL thread and draws its UiDrawList (UiGlDrawer). Input arrives from
// the UI thread through a queue; requests (start Adventure...) go back out through RequestSink. Movies the menus ask
// for (the intro after the logos) play right here (MoviePlayer + MoviePresenter): the menus wait on the title until
// the movie ends, and any button or touch skips it, as on the DS.
internal sealed class FrontendRenderer : IGlScreen
{
    readonly string _filesDir;
    readonly string _settingsPath, _modsDir, _savesDir;
    FrontendSession? _session;
    string? _error;
    readonly ConcurrentQueue<Action<FrontendSession>> _input = new();
    readonly Stopwatch _clock = new();
    readonly UiGlDrawer _drawer = new();
    MoviePlayer? _movie;
    MoviePresenter? _presenter;
    double _last;
    readonly FramePacing _pacing = new(); // the clock locked to the refresh (Campaign/FramePacing.cs)
    int _width = 1, _height = 1;
    // the boot/logo + menu themes + UI feedback sounds; see GameAudio.cs. Neither the front end's Music.* game state
    // nor a Scene/SoundSource exists here, so these are driven directly rather than through MusicPlayer.Host /
    // Sfx.SetHost (the campaign's seam -- see CampaignActivity.cs)
    GameMusicPlayer? _music;
    // seconds of menu music rendered ahead (GameMusicPlayer's bufferSeconds; the campaign keeps 0.25)
    const float MenuBufferSeconds = 1f;
    GameSfxPlayer? _sfx;
    PageTune? _currentTune;

    public Action<FrontendRequest>? RequestSink;
    public Action<string>? StatusSink;
    public int StartPage { get; set; }
    // --es fedump 1: write this device's menu graph (MenuDump) here once loaded, to compare ROM revisions
    public string? DumpPath { get; set; }
    // the HD Samus backdrop (MenuSamusRender.cs): the imported HD models (<external files>/hd) and where its picture is
    // cached; set by GameActivity
    public string? HdRoot { get; set; }
    public string? CacheDir { get; set; }
    // CONTROLS > TOUCH > EDIT TOUCH LAYOUT's opener (GameActivity: the Android touch layout editor); null hides the row
    public Action? EditTouchLayout { get; set; }
    // the touch layout editor's TRY IT (owner 2026-11-30): GameActivity hides the editor's view and calls TryFromTouchEditor;
    // TouchEditorShow(true) asks it to show the view again (TRY CONTROLS' pop-up closed with no hunter picked). A pick
    // starts the run, and back on the page the editor was opened from, EditTouchLayout opens it again (its ResumeAt)
    public Action? TouchEditorShow { get; set; }
    static bool s_touchResumeAfterRun;
    static int s_touchResumePage = -1;
    bool _touchTry;
    int _touchTryGone, _touchResumeFrames, _touchResumeMiss;

    // `shot`: the editor's picture as it stood (RGBA, w x h, straight alpha; GameActivity), held under TRY CONTROLS' pop-up
    // while it's up, as the HUD editor stays under it (owner 2026-11-30: "the touch editor should work the same way")
    public void TryFromTouchEditor(byte[]? shot = null, int w = 0, int h = 0) => Post(s =>
    {
        _touchShot = shot != null && w > 0 && h > 0 && shot.Length >= w * h * 4 ? shot : null;
        (_touchShotW, _touchShotH, _touchShotNew) = (w, h, true);
        _touchTry = true;
        _touchTryGone = 0;
        s_touchResumePage = s.Menu.Page?.Index ?? -1;
        Log.Info("MPHTouch", $"touch layout editor TRY IT: TRY CONTROLS over page {s_touchResumePage}");
        s.Recomp.OpenTryControls(s.Menu);
    });

    // each frame: the touch editor's TRY IT (above)
    void StepTouchTry(FrontendSession session)
    {
        if (_touchTry)
        {
            if (session.Multiplayer.TryPickerLayer(session.Menu) >= 0) _touchTryGone = 0;
            else if (++_touchTryGone >= 10)
            {
                // (a pick closes the pop-up too, but its run's request comes the same frame: Request clears _touchTry)
                _touchTry = false;
                _touchShot = null;
                Log.Info("MPHTouch", "touch layout editor TRY IT: pop-up closed, the editor again");
                TouchEditorShow?.Invoke();
            }
        }
        if (!s_touchResumeAfterRun || EditTouchLayout == null) return;
        // (only once the menus have come back from the run: they took its return page. Until then this may be the menus
        // the run was started from, stepping a few more frames as the game opens)
        bool settled = session.Menu.PendingPage == -1 && session.InputOverlay == null && MultiplayerMenu.PendingReturn == -1;
        if (settled && session.Menu.Page?.Index == s_touchResumePage)
        {
            if (++_touchResumeFrames >= 10)
            {
                s_touchResumeAfterRun = false;
                Log.Info("MPHTouch", $"touch layout editor: reopened after the TRY IT run (page {s_touchResumePage})");
                EditTouchLayout();
            }
        }
        else if (settled && ++_touchResumeMiss > 120) s_touchResumeAfterRun = false; // (landed somewhere else: not later)
    }

    // the touch editor's picture under TRY CONTROLS' pop-up (TryFromTouchEditor), then the pop-up over it (FrontendSession
    // .PopupList, as the HUD editor's TRY IT draws it)
    byte[]? _touchShot;
    int _touchShotW, _touchShotH, _touchShotGl, _touchShotTex = -1;
    bool _touchShotNew;
    UiDrawList? _touchShotList;

    void DrawTouchShot(FrontendSession session)
    {
        if (_touchShot is not { } shot) return;
        if (_touchShotGl == 0 || _touchShotNew)
        {
            if (_touchShotGl == 0)
            {
                var ids = new int[1];
                GLES30.GlGenTextures(1, ids, 0);
                _touchShotGl = ids[0];
            }
            GLES30.GlBindTexture(GLES30.GlTexture2d, _touchShotGl);
            GLES30.GlTexImage2D(GLES30.GlTexture2d, 0, GLES30.GlRgba, _touchShotW, _touchShotH, 0, GLES30.GlRgba, GLES30.GlUnsignedByte, shot);
            _touchShotNew = false;
        }
        if (_touchShotTex < 0) _touchShotTex = session.Textures.GetOrAdd("bg/touch-editor-try", () => (1, 1, new byte[4])).Id;
        _drawer.UseGlTexture(_touchShotTex, _touchShotGl);
        _touchShotList ??= new UiDrawList(session.Textures);
        _touchShotList.Clear();
        _touchShotList.Quad(_touchShotTex, 0, 0, _width, _height, 0, 0, 1, 1, 1, 1, 1, 1);
        GLES30.GlViewport(0, 0, _width, _height);
        _drawer.Draw(_touchShotList, _width, _height, false);
        if (session.PopupList.Vertices.Count > 0) _drawer.Draw(session.PopupList, _width, _height, false);
    }
    MenuSamusRender? _menuSamus;
    int _menuArtVersion;
    // IMPORT GAMES' pictures of imported models (ImportItemRender.cs; Importer menu visual design's, reached in 2026-10-08)
    readonly ImportItemRender _importRender = new();
    // the character + skin picker's pictures (CharacterPictureRender.cs; Character + skin picker (D9)'s, reached in 2026-10-08)
    readonly CharacterPictureRender _characterRender = new();
    // LOOK > MENUS ARENA BACKGROUND (MenuArenaBackdrop.cs): the live arena behind the menus; dropped before anything that
    // starts a game (one MphRead scene at a time) and made again a while after the menus come back
    MenuArenaBackdrop? _arenaBackdrop;
    bool _arenaBackdropFailed;
    int _arenaBackdropFails; // loads that failed this run (three, and it stops trying)
    // (on its own clock: _clock restarts with the surface and after each movie, which pushed a hold back by its length)
    double _arenaBackdropHoldUntil;
    bool _arenaBackdropAway; // a game was started from the menus: the next resume is a return from it
    readonly Random _arenaRng = new();
    // the hunters' models and effects read ahead on a worker (StepPrewarm), so the first match loads like a later one
    Task? _prewarm;
    CancellationTokenSource? _prewarmCancel;
    double _prewarmBegun;
    static bool s_prewarmDone; // (or a game was started: from then on its own loads are kept)
    static double HoldClock => Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency;
    // LOOK > HUD > CUSTOMIZE HUD from the menus (MenuHudPreview.cs): a held arena view with your HUD and the HUD editor
    // over it; the arena backdrop is dropped while it's up (one MphRead scene at a time) and comes back after
    MenuHudPreview? _hudPreview;
    static bool _devMenuHudDone; // (static: once per run, not again in the renderer the menus get back after a match)

    MenuHeadStart? _menusAhead; // what FrontendSession.Load reads, begun with the renderer

    // settingsPath: the recomp settings (RECOMP SETTINGS under Options); modsDir: the installed mods (MODS);
    // savesDir: the campaign's saves (the file select's files A/B/C)
    public FrontendRenderer(string filesDir, string settingsPath, string modsDir, string savesDir)
    {
        _filesDir = filesDir;
        _settingsPath = settingsPath;
        _modsDir = modsDir;
        ImportRenders.HostRenders = true;
        ImportBanners.DecodeImage = AppPlatform.DecodeImage;
        CharacterPictures.HostRenders = true;
        _savesDir = savesDir;
        // shared maps' lobby summaries read (and any missing one made) in the background now, so LOCAL PLAY never waits
        // on them (MapShare.WarmUp; the import root as MenuArenaBackdrop sets it)
        MphRecomp.Arenas.EchoesArena.ImportRoot ??= Path.GetDirectoryName(settingsPath);
        MphRecomp.Arenas.Editor.MapShare.WarmUp();
        _menusAhead = MenuHeadStart.Begin(settingsPath, modsDir); // the recipes, mods and suits the menus list, meanwhile
    }

    public void Post(Action<FrontendSession> action) => _input.Enqueue(action);

    // the control customizer is waiting for a button ("pad" / "keys", else null): the host posts its next press as
    // s.Recomp.CaptureInput(name) instead of Press / Navigate (read off the GL thread: a reference, at worst a frame old)
    public string? CaptureDevice => _session?.Recomp.CaptureDevice;

    // the name keyboard / address keypad is up (FrontendSession.Typing): a PC keyboard's keys go to TypeChar / TypeKey
    // (read off the GL thread as CaptureDevice: at worst a frame old)
    public bool Typing => _session?.Typing == true;

    public void OnSurfaceCreated()
    {
        // an arena background a game began as it left (MenuArenaBackdrop.BeginEarly) finishes before the front end loads
        // (one MphRead scene at a time; the first frame waits for it anyway)
        if (MenuArenaBackdrop.EarlyPending) MphRecomp.Campaign.CampaignHost.WaitMenuBackdrop();
        // a new context: the program names a match's context linked are gone (the HD Samus backdrop, the character
        // pictures and the import renders drew nothing after a match until the app restarted, 2026-10-17)
        CampaignGlCache.Reset();
        _drawer.Init();
        DropArenaBackdrop(); // (its GL objects were the old context's; the next frame makes a new one)
        _presenter?.ResetGl();
        _hudPreview?.ResetGl();
        if (_session == null && _error == null)
        {
            try
            {
                var sw = Stopwatch.StartNew();
                Directory.SetCurrentDirectory(_filesDir);
                Paths.UpdatePaths();
                Paths.ChooseMphPath();
                // the sound device opened and the sound tables read beside the menus' own load (up to ~150 ms on the Odin)
                Task<GameSfxPlayer> sound = Task.Run(OpenSound);
                try
                {
                    _session = FrontendSession.Load(Paths.FileSystem, settingsPath: _settingsPath, modsDir: _modsDir, savesDir: _savesDir, ahead: _menusAhead);
                    _menusAhead = null;
                }
                catch
                {
                    sound.ContinueWith(t => t.Result.Dispose(), TaskContinuationOptions.OnlyOnRanToCompletion); // (nothing plays it)
                    throw;
                }
                double sessionMs = sw.Elapsed.TotalMilliseconds;
                _session.Log = m => Log.Info("MPHFrontend", m);
                _session.Request = OnRequest;
                // START's lead-in: the match builds on a worker meanwhile (Campaign/MatchPrebuild.cs)
                _session.Multiplayer.LeadInSetup = OnLeadIn;
                _session.Multiplayer.LeadInFinish = MatchPrebuild.Wait;
                _session.Recomp.EditTouchLayout = EditTouchLayout;
                _sfx = sound.GetAwaiter().GetResult();
                double soundMs = sw.Elapsed.TotalMilliseconds;
                // the front end steps sound scripts every DS frame (60 Hz; BizHawk, USA rev 1: ADVENTURE_MODE_SCR's
                // entries at delays 1/5/9/13/17/18 start 2/6/10/14/18/19 frames after the press), the game proper
                // every other frame -- the script delays MphRead reads are in 30 Hz units. Its sound call (ov0
                // 0x21028d8) gives a script the one free-script slot: StopFreeScripts(1), then PlayScript.
                _session.PlaySound = id =>
                {
                    if ((id & 0x4000) != 0) _sfx?.StopUiScripts();
                    _sfx?.PlayUi(id, scriptRate: 60);
                };
                // the title menus run no echo (the capture effect isn't started there); a campaign may have left it on
                MphRecomp.Frontend.DsEcho.Stop();
                // a 1 s music buffer: a Mono major GC after a match froze the pump ~0.45 s, which ran a 0.25 s buffer
                // dry (menu music skipped in the LAN lobby, 2026-11-06). Menu fades go through the track volume, so
                // they stay immediate
                _music = new GameMusicPlayer(_session.Settings.Music, MenuBufferSeconds);
                Log.Info("MPHFrontend", $"audio ready (music {_session.Settings.Music})");
                double musicMs = sw.Elapsed.TotalMilliseconds;
                if (_session.Audio != null) _session.Audio.SfxTest = PlaySfxTest;
                _session.Start(StartPage);
                if (StartPage == 0 && FirstLogoSeq(_session) is SeqId logoSeq)
                {
                    _music.Prepare(logoSeq); // loaded during the Nintendo logo, so it starts on the PRESENTS page change
                }
                if (DumpPath != null)
                {
                    string root = Paths.FileSystem;
                    MenuFile romFile = MenuFile.Load(Path.Combine(root, "frontend", "metroidhunters.bin"));
                    File.WriteAllText(DumpPath, MenuDump.Describe(romFile, MenuStrings.Load(root),
                        new MenuWidgets(romFile, new UiTextureCache()), $"ROM {Paths.MphKey} (device)"));
                    Log.Info("MPHFrontend", "menu dump -> " + DumpPath);
                }
                MphRecomp.App.Platform.SoundLog.WarmUp();
                _backFrames = 4; // (the first frames, timed)
                Log.Info("MPHFrontend", $"front end load: menus {sessionMs:0}, waited for the sound {soundMs - sessionMs:0}, music {musicMs - soundMs:0}, first page {sw.Elapsed.TotalMilliseconds - musicMs:0} ms");
                Log.Info("MPHFrontend", $"front end loaded in {sw.ElapsedMilliseconds} ms (ROM {Paths.MphKey}, " +
                    $"{_session.Menu.File.Pages.Count} pages, page 5 has {_session.Menu.File.Pages[5].Items.Count} items)");
            }
            catch (Exception ex)
            {
                _error = ex.ToString();
                Log.Error("MPHFrontend", _error);
                StatusSink?.Invoke("Front end failed to load:\n" + ex.Message);
            }
        }
        _clock.Restart();
        _last = 0;
    }

    static GameSfxPlayer OpenSound()
    {
        var player = new GameSfxPlayer();
        player.LoadTables();
        return player;
    }

    public void OnSurfaceChanged(int width, int height)
    {
        _width = Math.Max(1, width);
        _height = Math.Max(1, height);
        GLES30.GlViewport(0, 0, _width, _height);
    }

    // RECOMP SETTINGS "menu art" HD: the backdrop's picture, made once (a few frames of warm-up, then one draw)
    void StepMenuSamus(FrontendSession session)
    {
        // public builds too since 2026-10-07 (owner: "include that"; the Beta 1 hold kept the DS picture)
        if (HdRoot == null || CacheDir == null || !session.Settings.MenuArtHd || _prewarm != null) return;
        // a new "menu art" pick (FrontendSession.MenuArtVersion): drawn again once the one in hand is finished
        if (_menuSamus is { Done: true } && _menuArtVersion != session.MenuArtVersion) _menuSamus = null;
        if (_menuSamus == null)
        {
            if (session.HasHdBackdrop && _menuArtVersion == session.MenuArtVersion) return;
            _menuArtVersion = session.MenuArtVersion;
            _menuSamus = new MenuSamusRender(HdRoot, CacheDir, System.Math.Max(_width, _height), session.Settings.MenuArtSuit);
        }
        if (_menuSamus.Done) return;
        if (_menuSamus.Step() is { } pic) session.SetHdBackdrop(pic.W, pic.H, pic.Rgba);
    }

    // menu frame pacing, one line per 10 s (MPHMenuPace): how many frames, how many over 17 / 33 / 50 ms and the worst, with
    // what ran beside the menus (holiday snow build, an import). The "slow frame" line only shows frames over 100 ms, so the
    // menu map's smaller dips went unmeasured (owner 2026-12-06 "major frame dips on the main menu with the map",)
    int _paceFrames, _pace17, _pace33, _pace50, _paceBuilds;
    double _paceWorst, _paceFrom = -1;
    // each drawn frame's CPU work (12-07 thread: settings pages ran ~36 ms a frame): the backdrop's and models'
    // steps, the menus' Update + Build, the backdrop's draw, the menus' draw; ms summed over the line's frames
    int _paceWorkFrames;
    double _paceStep, _paceBuild, _paceBack, _paceDraw, _paceWorkWorst;
    bool _paceSnow, _paceImport;

    void MenuPace(double dt, double now)
    {
        if (_paceFrom < 0 || dt > 1) { _paceFrom = now; return; } // (first frame, or back from a pause / a game)
        _paceFrames++;
        if (dt > 0.017) _pace17++;
        if (dt > 0.033) _pace33++;
        if (dt > 0.050) _pace50++;
        _paceWorst = Math.Max(_paceWorst, dt);
        _paceSnow |= MphRecomp.Holiday.HolidayGround.Prebuilding;
        _paceImport |= MphRecomp.Frontend.ImportGames.AnyRunning;
        if (now - _paceFrom < 10) return;
        int wf = Math.Max(_paceWorkFrames, 1);
        Log.Info("MPHMenuPace", $"menus {now - _paceFrom:0.0} s: {_paceFrames} frames, over 17 ms {_pace17}, over 33 ms {_pace33}, "
            + $"over 50 ms {_pace50}, worst {_paceWorst * 1000:0} ms; beside it: snow build {(_paceSnow ? "on" : "off")}, "
            + $"import {(_paceImport ? "on" : "off")}; cpu a frame: steps {_paceStep / wf:0.0}, menus {_paceBuild / wf:0.0}, "
            + $"backdrop draw {_paceBack / wf:0.0}, menu draw {_paceDraw / wf:0.0} ms, worst {_paceWorkWorst:0} ms, lists built {_paceBuilds} (page {_session?.Menu.Page?.Index})");
        _paceFrom = now;
        _paceFrames = _pace17 = _pace33 = _pace50 = _paceBuilds = 0;
        _paceWorst = 0;
        _paceWorkFrames = 0;
        _paceStep = _paceBuild = _paceBack = _paceDraw = _paceWorkWorst = 0;
        _paceSnow = _paceImport = false;
    }

    public void OnDrawFrame()
    {
        GLES30.GlClearColor(0, 0, 0, 1);
        GLES30.GlClear(GLES30.GlColorBufferBit);
        FrontendSession? session = _session;
        if (session == null) return;
        FpsCounter.Settings = session.Settings;
        ThreadAllocProbe.Report("render"); // dev probe: allocations by thread, every 10 s (Diagnostics/ThreadAllocProbe.cs)
        double now = _clock.Elapsed.TotalSeconds;
        double dt = now - _last;
        MenuPace(dt, now);
        if (dt < 0.1) dt = _pacing.Advance(dt); // the arena backdrop's camera moves by the refresh, not the thread's wander (FramePacing.cs)
        _last = now;
        long frameStart = Stopwatch.GetTimestamp();
        if (_backFrames > 0) _backFrameDt = dt;
        // (as OnSurfaceCreated: a build a game began as it left is done before the queued page start reads MphRead)
        if (MenuArenaBackdrop.EarlyPending) MphRecomp.Campaign.CampaignHost.WaitMenuBackdrop();
        long waitEnd = Stopwatch.GetTimestamp();
        if (_movie != null)
        {
            UpdateMenuMusic(null, session); // never overlap the intro movie's own audio
            DrawMovie(dt);
            return;
        }
        while (_input.TryDequeue(out var action))
        {
            _idleSince = -1; // any input restarts the title's idle count (StepAttract)
            session.Touch(); // (what it changed shows in this picture)
            try { action(session); }
            catch (Exception ex) { Log.Error("MPHFrontend", "input: " + ex); }
        }
        // RECOMP SETTINGS > MUSIC and OPTIONS > AUDIO apply live (a few compares a frame): the music quality (the menu theme
        // carries on in the new mode) and the volumes -- the audio page's own values while it's open, else the saved ones
        _music?.SetQuality(session.Audio?.Quality ?? session.Settings.Music);
        float musicGain = GameMusicPlayer.MasterGain(session.Audio?.MusicVolume ?? 9);
        if (_music != null) _music.MasterVolume = musicGain;
        if (_sfx != null)
        {
            _sfx.SfxMasterVolume = GameMusicPlayer.MasterGain(session.Audio?.SfxVolume ?? 9);
            _sfx.StreamMasterVolume = musicGain; // the title theme is a stream
            // the audio page's SFX test has played out: its stop button goes back to play
            if (session.Audio is { SfxTestPlaying: true } audio
                && !(_sfxTestStream ? _sfx.StreamPlaying : _sfxTestId >= 0 && _sfx.CountPlayingSfx(_sfxTestId) > 0))
            {
                audio.OnSfxTestEnded();
            }
        }
        StopPrewarmIfNeeded(session);
        long stepStart = Stopwatch.GetTimestamp();
        // (a match building during START's lead-in has MphRead: these wait for the menus' next visit)
        bool leadIn = MatchPrebuild.Holding || _hudPreview != null; // (the HUD editor's view has MphRead too)
        StepHudPreview(session);
        StepTouchTry(session);
        if (!leadIn) StepMenuSamus(session);
        if (_hudPreview == null) StepArenaBackdrop(session);
        if (_prewarm == null && !leadIn) // (MphRead is one scene at a time: these wait for a prewarm still going)
        {
            _importRender.Step(_width, _height);
            _characterRender.Step(_width, _height);
        }
        if (!leadIn) StartPrewarm(session);
        long buildStart = Stopwatch.GetTimestamp();
        try
        {
            long updStart = Stopwatch.GetTimestamp();
            session.Update(dt);
            _backUpdMs = Stopwatch.GetElapsedTime(updStart).TotalMilliseconds; // (for the timing lines below)
            // nothing else drives the front end's sound player: without this, sound scripts (every 0x4000 id: touch to
            // start, the menu icons, back, create/cancel) never got past their first Update and stayed silent, and
            // finished instances were never cleared
            // a slow frame (a page's first build) must not make a playing sound script catch up in one step: its notes would
            // all fire at once, "only parts of the sound" (owner 10-26, ONLINE SETTINGS button)
            if (dt > 0.1) Log.Info("MPHFrontend", $"slow frame: {dt * 1000:F0} ms (page {session.Menu.Page?.Index})");
            _sfx?.Update((float)Math.Min(dt, 1.0 / 30));
            if (_hudPreview == null) CatchUpArenaBackdrop(session); // (the title reached in this Update: no Samus frame)
            if (session.BuildIfChanged(_width, _height)) _paceBuilds++;
        }
        catch (Exception ex)
        {
            Log.Error("MPHFrontend", "frame: " + ex);
            return;
        }
        if (_movie != null || StepAttract(session))
        {
            UpdateMenuMusic(null, session);
            return; // the logos just ended, or the title sat idle: straight to the movie, no title frame first
        }
        // START into a match: the music fades out with the screen's fade to black (MultiplayerMenu.IntoGameDim; vanilla
        // StopMusic(20) on page 17, C1 2026-10-24); a start that fails puts the menus back, and the music with them
        float intoDim = session.Multiplayer.IntoGameDim;
        if (intoDim > 0 && !_intoFading) // (0 = page 17's hold before the fade)
        {
            _intoFading = true;
            _music?.FadeOut(IntoGameMusicFade);
        }
        else if (intoDim < 0 && _intoFading)
        {
            _intoFading = false;
            _music?.ResetFade();
        }
        UpdateMenuMusic(DesiredMenuMusic(session), session);
        if (_hudPreview != null)
        {
            // the HUD editor: the menus as they stand, then (MenuHudPreview) blurred and darkened, its HUD and editor over
            // them (owner 2026-11-29: "just have these elements on a blank screen with the menu in the background blurred")
            _drawer.Draw(session.DrawList, _width, _height, false);
            if (_hudPreview.Draw(dt, _width, _height, _drawer))
            {
                // TRY IT: TRY CONTROLS' pop-up over the editor (FrontendSession.PopupList; owner 2026-11-30)
                if (session.PopupList.Vertices.Count > 0) _drawer.Draw(session.PopupList, _width, _height, false);
                return;
            }
            GLES30.GlViewport(0, 0, _width, _height);
            GLES30.GlClear(GLES30.GlColorBufferBit); // (it just closed or failed this frame: the menus again, unblurred)
        }
        long backStart = Stopwatch.GetTimestamp();
        if (_arenaBackdrop != null && session.ArenaBackdrop)
        {
            _arenaBackdrop.Draw(dt, _width, _height, session.Menu.Page?.Index ?? -1, _drawer);
            GLES30.GlViewport(0, 0, _width, _height);
        }
        long drawStart = Stopwatch.GetTimestamp();
        _drawer.Draw(session.DrawList, _width, _height, false); // (owner 2026-10-26: always the sharp menu art, SMOOTH MENUS row removed)
        long drawEnd = Stopwatch.GetTimestamp();
        static double Ms(long a, long b) => (b - a) * 1000.0 / Stopwatch.Frequency;
        _paceWorkFrames++;
        _paceStep += Ms(stepStart, buildStart);
        _paceBuild += Ms(buildStart, backStart);
        _paceBack += Ms(backStart, drawStart);
        _paceDraw += Ms(drawStart, drawEnd);
        _paceWorkWorst = Math.Max(_paceWorkWorst, Ms(frameStart, drawEnd));
        if (_touchTry) DrawTouchShot(session); // (the touch editor's TRY IT: its picture, the pop-up over it)
        int shown = session.Menu.Page?.Index ?? -1;
        if (shown != _shownPage)
        {
            _shownPage = shown;
            if (_backFrames == 0 && Ms(frameStart, drawEnd) > 17)
            {
                LogSlowPage(shown, Ms(frameStart, drawEnd), Ms(stepStart, buildStart), Ms(buildStart, backStart), _backUpdMs, Ms(backStart, drawStart), Ms(drawStart, drawEnd));
            }
        }
        if (_backFrames > 0)
        {
            _backFrames--;
            Log.Info("MPHMenu", $"first menu frames, frame {4 - _backFrames}: {_backFrameDt * 1000:0} ms since the last,"
                + $" {Stopwatch.GetElapsedTime(frameStart).TotalMilliseconds:0} ms of work (wait {Ms(frameStart, waitEnd):0}, input"
                + $" {Ms(waitEnd, stepStart):0}, step {Ms(stepStart, buildStart):0}, build {Ms(buildStart, backStart):0} (update {_backUpdMs:0}), arena"
                + $" {Ms(backStart, drawStart):0}, menus {Ms(drawStart, drawEnd):0})");
            if (_backFrames == 0) session.Recomp.WarmLists(); // (the first pictures are out)
        }
    }

    // a page's first frame, when it took more than a 60 Hz frame of work: its pieces read and its pictures made (a freeze as
    // a page opens; the line above has the first frames'). Out of the frame: its text is garbage
    int _shownPage = -1;

    static void LogSlowPage(int page, double work, double step, double build, double update, double arena, double menus) =>
        Log.Info("MPHMenu", $"page {page} opened in {work:0} ms of work (step {step:0}, build {build:0} (update {update:0}), arena {arena:0}, menus {menus:0})");

    // the menus' first frames, at launch and back from a game, timed (where a hitch on the way back goes, owner 11-21)
    int _backFrames;
    double _backFrameDt;
    double _backUpdMs;

    // Boot/logo music the way the game picks it: each page's music comes from the ROM's page table (IDS.DAT +0,
    // MenuSounds.PageMusic), id 0 = keep what plays. The logos: P0/P1 (the Nintendo logo) have none, P2 (PRESENTS)
    // starts SEQ 16 DRONE (~28.5 s: it ends just before the intro movie), P3-P5 keep it. BizHawk USA rev 1 from
    // power-on (2026-10-01; same table in rev 0): P0 f64, P1 f324, P2 f516 -> PlaySeq 16 at f517, P3 f994, P4 f1380,
    // P5 f1768, StopMusic + intro movie f2269-2271; in our 30 Hz ticks (f / 2): P2 258, movie ~1135 (ours: P2 246,
    // movie 1107). DRONE used to start with page 0, 7.3 s before P2, so it ran that far ahead of the logos and was
    // over ~7 s before the movie (the owner's "starts at the wrong part"). The same table for every page after: the
    // title (P13) plays STRM 11 BGM_TITLE_MUSIC (21 s, no loop; vanilla's title leaves for the attract movie after 630
    // idle frames, 10.5 s), P14-P17 keep it, the menus from P18 play SEQ 43 CHUTNEY, the results pages P47-P50 SEQ 6
    // RESULTS. The game's MusicMgrFrame (ov0 0x2102E00) starts a page's music once the old one has stopped (each fade
    // in the table is 0: at once), by PlayStream(id, 0) for a STRM (flags & 2) or PlaySeqSimple(id).
    const long FlashTickTarget = 1135;
    int _musicPage = -1;
    PageTune? _pageTune;

    // a page's music: a SEQ on the music player, or a STRM on the SFX mixer's stream player (GameAudio.cs); Tracks: a
    // MusicId's tracks of its SEQ; Test: the audio page's music test (its PLAY count, so PLAY again starts it over)
    readonly record struct PageTune(int Id, bool Stream, ushort Tracks = 0xFFFF, int Test = 0);

    IReadOnlyList<MusicTrack>? _musicInfo;

    // a MusicId (InterMusicInfo: a SEQ and the tracks it plays) as a tune
    PageTune MusicIdTune(int musicId, int serial = 0)
    {
        _musicInfo ??= SoundRead.ReadInterMusicInfo();
        return musicId >= 0 && musicId < _musicInfo.Count
            ? new PageTune((int)_musicInfo[musicId].SeqId, false, _musicInfo[musicId].Tracks, serial)
            : new PageTune((int)SeqId.CREDITS, false, Test: serial);
    }

    // OPTIONS > AUDIO's music test: a BGMSELECTLIST entry as a tune (kind 0 a SEQ, 1 a MusicId = a SEQ + tracks, 2 a STRM)
    PageTune TestTune(SoundTestEntry e, int serial)
    {
        if (e.Kind == 2) return new PageTune(e.Id, true, Test: serial);
        if (e.Kind == 1)
        {
            _musicInfo ??= SoundRead.ReadInterMusicInfo();
            if (e.Id >= 0 && e.Id < _musicInfo.Count) return MusicIdTune(e.Id, serial);
        }
        return new PageTune(e.Id, false, Test: serial);
    }

    // OPTIONS > AUDIO's SFX test: one at a time (the next, or STOP, ends the last); a sample, a DGN at its listed curve
    // input, a script at its listed rate (full = the front end's 60 Hz, else half), or kind 3: an announcer voice, SDAT
    // STRM 0-9 (VOICE_CONSECUTIVE_KILLS ... VOICE_MULTI_NODE) on the stream player
    int _sfxTestId = -1;
    bool _sfxTestStream;

    void PlaySfxTest(SoundTestEntry? e)
    {
        if (_sfx == null) return;
        if (_sfxTestId >= 0) _sfx.StopSoundById(_sfxTestId);
        if (_sfxTestStream) _sfx.StopStream();
        _sfxTestId = -1;
        _sfxTestStream = false;
        if (e is not SoundTestEntry t) return;
        switch (t.Kind)
        {
        case 0:
            _sfxTestId = t.Id;
            _sfx.PlayUi(t.Id);
            break;
        case 1:
            _sfxTestId = 0x8000 | t.Id;
            _sfx.PlayDgn(_sfxTestId, source: null, loop: false, noUpdate: false, recency: -1, cancellable: false, t.Param, t.Param);
            break;
        case 2:
            _sfxTestId = 0x4000 | t.Id;
            _sfx.StopUiScripts();
            _sfx.PlayUi(_sfxTestId, scriptRate: t.Param != 0 ? 60 : 30);
            break;
        case 3:
            _sfxTestStream = true;
            _sfx.PlayFreeStream(t.Id);
            break;
        }
    }

    PageTune? DesiredMenuMusic(FrontendSession session)
    {
        MenuPage? page = session.Menu.Page;
        if (page == null)
        {
            return null;
        }
        // the game's SetPage starts the new page's music at once, while the old page's items still play out (P1's ESRB
        // notice fades for 16 frames after DRONE starts)
        int index = session.Menu.PendingPage >= 0 ? session.Menu.PendingPage : page.Index;
        // the audio page's music test owns the music while it plays (and after STOP, silence) until the page is left
        if (index == AudioOptions.Page && session.Audio is AudioOptions audio)
        {
            if (audio.MusicTest is SoundTestEntry test) return TestTune(test, audio.MusicTestSerial);
            if (audio.MusicTestStopped) return null;
        }
        if (index != _musicPage)
        {
            _musicPage = index;
            (int id, _, int flags) = session.Menu.Sounds.PageMusic(index);
            if (id == 0 && index == GameEnding.CreditsPage && session.Ending.Current is { } ending)
            {
                // after an ending the front end opens on the credits with the ending's own music (Reports R6: there was
                // none): ov0 0x2125354, as it enters page 6 from the game, plays MusicId 66 SEQ_CREDITS_M66 after the good
                // ending, 65 SEQ_CREDITS_M65 after the bad one (0x206e078); pages 7-12 keep it, the results page (49 / 50)
                // has its own (SEQ 6 RESULTS). Options' CREDITS keep the menu theme, as vanilla's.
                _pageTune = MusicIdTune(ending.Good ? 66 : 65);
            }
            else if (id != 0)
            {
                _pageTune = new PageTune(id, (flags & 2) != 0);
            }
            else if (_pageTune == null && index >= 13)
            {
                // started mid-menus on a page that keeps the music, with none chosen yet: the menu theme
                _pageTune = new PageTune((int)SeqId.CHUTNEY, false);
            }
            else if (_pageTune is { Id: (int)SeqId.RESULTS, Stream: false } && MphRecomp.Frontend.RecompMenus.IsOnlinePageIndex(index))
            {
                // the ONLINE PLAY pages (not in the ROM's table: they keep what plays) after an online match's RESULTS
                // (QUIT, or a license or chat page opened from there and back to the hub): the menu theme again, not the
                // results music for good (release test N2)
                _pageTune = new PageTune((int)SeqId.CHUTNEY, false);
            }
        }
        return _pageTune;
    }

    // the first music the boot pages ask for (P2's DRONE), to load ahead
    static SeqId? FirstLogoSeq(FrontendSession session)
    {
        for (int page = 0; page < 13; page++)
        {
            (int id, _, int flags) = session.Menu.Sounds.PageMusic(page);
            if (id != 0)
            {
                return (flags & 2) == 0 ? (SeqId)id : null;
            }
        }
        return null;
    }

    // the page's music: changes only with the table's entry (same id + kind = no change), stops for the intro movie
    // (above; null) and pauses while the campaign owns the foreground (PauseAudio, below -- GameActivity.OnPause fires
    // when CampaignActivity starts, same as when the whole app backgrounds)
    // The menus' theme (SEQ 43 CHUTNEY) gives way to the player's own song (RecompSettings.MenuMusic: a Prime song
    // imported from their discs, or "shuffle": another each start; docs/PRIME_MUSIC.md) on the music player's stream
    // player; a shuffle draws from MENU SONGS (MenuHiddenSongs). A choice is resolved once, so a shuffle keeps its song
    // for the run. A song list's play box (RecompMenus.PreviewSong, owner 2026-10-29) plays its song in place of either
    // until it's paused or the list is left.
    Track? _menuSong, _menuSongPlaying;
    string? _menuSongChoice, _badPreview;

    Track? MenuSong(FrontendSession session)
    {
        string choice = session.Settings.MenuMusic ?? "";
        if (choice != _menuSongChoice)
        {
            _menuSongChoice = choice;
            _menuSong = MusicLibrary.Resolve(choice, Path.GetDirectoryName(_settingsPath), session.Settings.PlayMenuHiddenSongs(), null, new Random());
        }
        return _menuSong;
    }

    void UpdateMenuMusic(PageTune? desired, FrontendSession session)
    {
        Track? preview = session.Recomp.PreviewSong is string id && id != _badPreview ? MusicLibrary.Find(id) : null;
        Track? song = preview ?? (desired is { Stream: false, Id: (int)SeqId.CHUTNEY } ? MenuSong(session) : null);
        if (song is { Hunters: true } own)
        {
            // MPH's own songs (HuntersMusic): the menus' sequence player plays them from the ROM, as a page's tune
            var (seq, tracks) = HuntersMusic.Tune(own);
            if (seq != SeqId.None) desired = new PageTune((int)seq, false, tracks);
            song = null;
        }
        if (desired == _currentTune && song == _menuSongPlaying)
        {
            return;
        }
        PageTune? old = _currentTune;
        _currentTune = desired;
        if (old is { Stream: true })
        {
            _sfx?.StopStream();
        }
        if (_menuSongPlaying != null && song != _menuSongPlaying)
        {
            _music?.Stream.Stop(0.5f);
            _menuSongPlaying = null;
        }
        if (song != null && _music != null)
        {
            try
            {
                _music.Stop();
                _music.Stream.Start(TrackCatalog.Open(Path.GetDirectoryName(_settingsPath)!, song), song.Gain, fadeIn: 0.01f, delay: 0,
                    oldFadeOut: 0.5f, repeat: true);
                _menuSongPlaying = song;
                Log.Info("MPHAudio", $"menu music: {song.Title} ({song.Id})");
                return;
            }
            catch (Exception ex)
            {
                Log.Warn("MPHAudio", $"menu music: {song.Id} won't open ({ex.Message}); the menu theme plays");
                if (song == preview) _badPreview = song.Id; // (not tried again each frame)
                else _menuSong = null;
            }
        }
        if (desired is not PageTune tune)
        {
            _music?.Stop();
            return;
        }
        if (tune.Stream)
        {
            _music?.Stop();
            _sfx?.PlayFreeStream(tune.Id);
            Log.Info("MPHAudio", $"page music: stream {tune.Id} at our tick {session.Frame}");
            return;
        }
        if ((SeqId)tune.Id == SeqId.DRONE)
        {
            Log.Info("MPHAudio", $"logo music start: our tick {session.Frame} (vanilla: P2 + 1 frame = tick ~258)");
        }
        _music?.PlaySeq((SeqId)tune.Id, tune.Tracks);
    }

    // the screen is closing for good (the Windows host closes the menus while a game runs; Android finishes the
    // activity instead): its movie stops; the music fades out (or finishes the fade page 17 started) and the sound that
    // started the game plays to its end before the players stop -- Windows closes the menus the moment a match starts,
    // which cut both dead (C1 2026-10-24, owner: "the music does a hard cut and I'd like it to fade")
    public void Dispose()
    {
        StopPrewarm("the menus closed");
        _hudPreview?.Dispose();
        _hudPreview = null;
        DropArenaBackdrop();
        _presenter?.Stop();
        _movie?.Dispose();
        _movie = null;
        var music = _music;
        var sfx = _sfx;
        _music = null;
        _sfx = null;
        _pauseGeneration++; // (a pending PauseAudio step leaves them to this)
        if (music != null && !_intoFading) music.FadeOut(IntoGameMusicFade);
        _intoFading = false;
        System.Threading.Tasks.Task.Delay(SfxTailMs).ContinueWith(_ =>
        {
            music?.Dispose();
            sfx?.Dispose();
        });
    }

    // GameActivity.OnPause / OnResume
    // The menu sound that started the game (START GAME, a replay's PLAY) is still playing when the game's activity takes
    // the foreground; the sound mixer runs on its own thread, so it keeps going for SfxTailMs before it freezes. Freezing
    // at once cut the sound mid-note, and the rest of it came out when the menus came back (C1/C2, 2026-10-23).
    const int SfxTailMs = 1500;
    int _pauseGeneration;

    // The music fades out instead of stopping dead (owner 2026-10-24: "the music does a hard cut and I'd like it to fade"):
    // the fade started on page 17 carries on, an online start (no page 17) starts its own, and the player pauses once
    // it's silent. Vanilla: StopMusic(20), 20 frames.
    const float IntoGameMusicFade = 20 / 60f;
    bool _intoFading;

    public void PauseAudio()
    {
        int gen = ++_pauseGeneration;
        var music = _music;
        if (music != null && !_intoFading)
        {
            _intoFading = true;
            music.FadeOut(IntoGameMusicFade);
        }
        System.Threading.Tasks.Task.Delay((int)(IntoGameMusicFade * 1000) + 50).ContinueWith(_ =>
        {
            if (gen != _pauseGeneration) return; // resumed meanwhile
            music?.Pause();
        });
        var sfx = _sfx;
        if (sfx == null) return;
        System.Threading.Tasks.Task.Delay(SfxTailMs).ContinueWith(_ =>
        {
            if (gen != _pauseGeneration) return; // resumed meanwhile
            sfx.StopAll();
            sfx.SetPaused(true);
        });
    }

    public void ResumeAudio()
    {
        _pauseGeneration++;
        _intoFading = false;
        _music?.DropFadedQueue(); // (before ResetFade: the buffer written during the fade out is silence)
        _music?.ResetFade();
        if (_currentTune is { Stream: false } && _music != null)
        {
            _music.Play(_music.Volume);
        }
        _sfx?.SetPaused(false);
        // back from a game: the arena loads as soon as the game's scene is gone (CampaignRenderer.GameOpen; Android's
        // CampaignActivity drops it as it pauses to finish), not after a timed hold (owner 11-21: the 2 s hold left the menu
        // up on Samus, then loaded)
        if (_arenaBackdropAway) _arenaBackdropHoldUntil = 0;
    }

    const double ArenaBackdropRequestHold = 5;
    // a game whose Shutdown never came (it shouldn't happen): the arena loads anyway after this
    const double ArenaBackdropGameWait = 3;
    double _arenaBackdropGameSeen = -1;

    // a game's scene still holds MphRead (one scene at a time): the arena waits for its Shutdown
    bool GameSceneOpen()
    {
        if (!CampaignRenderer.GameOpen)
        {
            _arenaBackdropGameSeen = -1;
            return false;
        }
        if (_arenaBackdropGameSeen < 0) _arenaBackdropGameSeen = HoldClock;
        if (HoldClock - _arenaBackdropGameSeen < ArenaBackdropGameWait) return true;
        if (_arenaBackdropGameSeen > 0) Log.Warn("MPHMenu", $"arena background: a game still open after {ArenaBackdropGameWait} s, loading anyway");
        _arenaBackdropGameSeen = 0;
        return false;
    }

    // GL thread, each menu frame (setting on, not the in-game pause, else dropped): the arena's room starts building on
    // a worker from the first menu frame, whatever the startup screens do (owner 11-21: "everything is just sitting
    // waiting to be handed off"); it's taken once built, its GPU copies go up while the startup screens are still on,
    // and it shows from the title on (the Samus art meanwhile, if the build isn't done yet). Pages past the title
    // read MphRead, so leaving it waits for a build still going (one scene at a time).
    void StepArenaBackdrop(FrontendSession session)
    {
        int page = session.Menu.Page?.Index ?? 0;
        bool keep = session.Settings.MenuArenaBackdrop && !session.Paused;
        bool show = keep && page >= 13;
        // the still held since a game started (OnRequest) goes once the menus are back from it (ResumeAudio) or the start
        // failed (the hold ran out): the next arena loads in its place, this frame
        if (_arenaBackdrop is { Frozen: true } && _arenaBackdropAway && HoldClock >= _arenaBackdropHoldUntil) DropArenaBackdrop();
        if (!keep || (_arenaBackdrop != null && !_arenaBackdrop.Alive))
        {
            if (!keep) MenuArenaBackdrop.DropEarly();
            if (_arenaBackdrop != null) DropArenaBackdrop();
            if (!keep) { _arenaBackdropFailed = false; _arenaBackdropFails = 0; } // (turned off and on again: another try)
        }
        else if (_arenaBackdrop == null && !_arenaBackdropFailed && HoldClock >= _arenaBackdropHoldUntil && _width > 0
            && !GameSceneOpen())
        {
            _arenaBackdropAway = false;
            // a load that fails (TakeArenaBackdrop) tries another arena, in this same frame past the title, so the menus
            // don't fall back to the Samus art for the rest of the run (owner 11-28: a custom map was picked and failed)
            while (_arenaBackdrop == null && !_arenaBackdropFailed)
            {
                var sw = Stopwatch.StartNew();
                _arenaBackdrop = MenuArenaBackdrop.Prepare(Path.GetDirectoryName(_settingsPath), session.Textures, _arenaRng);
                _arenaBackdropFailed = _arenaBackdrop == null;
                if (_arenaBackdrop == null) break;
                _arenaBackdrop.BeginLoad(_filesDir, _width, _height);
                _arenaBackdropBegun = _clock.Elapsed.TotalSeconds;
                Log.Info("MPHMenu", $"arena background {_arenaBackdrop.Arena} loading from page {page} ({sw.ElapsedMilliseconds} ms)");
                // begun on the title or past it (back from a game, no startup screens): taken in this frame, so the menu's
                // first frame has the arena, never a frame of Samus before it (owner 11-21)
                if (page < 13) break; // (taken once built; a failure then tries another next frame)
                TakeArenaBackdrop(page);
            }
        }
        // on the title or past it, a build still going is waited for here: the startup screens skipped quickly reached the
        // title before it finished, and the title showed the Samus art until then (owner 12-04: "if you click through the
        // intro scenes really fast you still see the default menu for a brief moment")
        else if (_arenaBackdrop is { Loading: true } && (_arenaBackdrop.LoadDone || page >= 13))
        {
            TakeArenaBackdrop(page);
        }
        else if (_arenaBackdrop is { IsLive: true } && !show)
        {
            _arenaBackdrop.Warm(); // (its first shown frame then has nothing to upload)
        }
        session.ArenaBackdrop = show && _arenaBackdrop is { IsLive: true };
    }

    // GL thread, after session.Update, before Build draws the page: StepArenaBackdrop ran on the page as the frame began,
    // so a skip that lands on the title in this Update would draw one frame of the Samus art; the build is taken here
    // instead (waited for if still going), so the title's first frame has the arena
    void CatchUpArenaBackdrop(FrontendSession session)
    {
        int page = session.Menu.Page?.Index ?? 0;
        if (page < 13 || session.ArenaBackdrop || !session.Settings.MenuArenaBackdrop || session.Paused) return;
        if (_arenaBackdrop is { Loading: true }) TakeArenaBackdrop(page);
        session.ArenaBackdrop = _arenaBackdrop is { IsLive: true };
    }

    // GL thread: the arena's room taken from its worker (waited for, if it's still building) and made live
    void TakeArenaBackdrop(int page)
    {
        if (_arenaBackdrop is not { Loading: true }) return;
        if (_arenaBackdrop.TookEarly || page > 13) _backFrames = 4; // (time the frames that follow)
        var sw = Stopwatch.StartNew();
        bool waited = !_arenaBackdrop.LoadDone;
        string arena = _arenaBackdrop.Arena;
        if (!_arenaBackdrop.GoLive(_arenaRng))
        {
            DropArenaBackdrop();
            _arenaBackdropFailed = ++_arenaBackdropFails >= 3; // (else another arena next: StepArenaBackdrop)
        }
        Directory.SetCurrentDirectory(_filesDir);
        Log.Info("MPHMenu", $"arena background {(_arenaBackdrop != null ? arena : arena + " failed")} live on page {page},"
            + $" {(_clock.Elapsed.TotalSeconds - _arenaBackdropBegun) * 1000:0} ms after it began"
            + $" (taken in {sw.ElapsedMilliseconds} ms{(waited ? ", waited for the worker" : "")})");
        _last = _clock.Elapsed.TotalSeconds; // (a wait or the HD finish isn't a frame's time)
    }

    double _arenaBackdropBegun;

    // Faster first match (11-21, SceneSetup.HostPrewarmHunterResources): while the menus show no MphRead page (the startup
    // screens and the title) and nothing else has MphRead (no arena background, the HD Samus picture finished, no game
    // yet), a worker parses the 8 hunters' models and effects and decodes their textures; Read keeps them, so the first
    // match's room load finds them as a later match does. Best effort, never waited for: leaving the title, a request or
    // the arena background setting cancels it before its next model (what it read stays kept). The look-alike and colour
    // sets go on first (HunterColours.Install, as the match's own skins do), or the match would drop what it read
    void StartPrewarm(FrontendSession session)
    {
        if (_prewarm is { IsCompleted: true } done)
        {
            bool ran = done.Status == TaskStatus.RanToCompletion;
            if (ran || done.Exception?.InnerException is not OperationCanceledException) s_prewarmDone = true;
            Log.Info("MPHMenu", ran ? $"hunters read ahead in {(HoldClock - _prewarmBegun) * 1000:0} ms"
                : $"hunters read ahead: {done.Exception?.InnerException?.Message ?? "stopped"}");
            _prewarm = null;
            _prewarmCancel?.Dispose();
            _prewarmCancel = null;
            return;
        }
        if (_prewarm != null || s_prewarmDone || !PrewarmAllowed(session) || _arenaBackdrop != null) return;
        if (_menuSamus is { Done: false }) return;
        var cts = _prewarmCancel = new CancellationTokenSource();
        CancellationToken ct = cts.Token;
        _prewarmBegun = HoldClock;
        _prewarm = Task.Factory.StartNew(() =>
        {
            try { Thread.CurrentThread.Priority = ThreadPriority.BelowNormal; } catch (Exception) { }
            MphRecomp.Multiplayer.HunterColours.Install();
            SceneSetup.HostPrewarmHunterResources(ct);
        }, ct, TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    static bool PrewarmAllowed(FrontendSession session) =>
        (session.Menu.Page?.Index ?? 0) <= 13 && session.Menu.PendingPage <= 13 && !session.Paused
        && !session.Settings.MenuArenaBackdrop;

    void StopPrewarmIfNeeded(FrontendSession session)
    {
        if (_prewarm != null && !PrewarmAllowed(session)) StopPrewarm($"page {session.Menu.Page?.Index}");
    }

    // cancelled and waited for (at most the model it's on): MphRead is the caller's from here
    void StopPrewarm(string why)
    {
        if (_prewarm == null) return;
        var sw = Stopwatch.StartNew();
        _prewarmCancel?.Cancel();
        try { _prewarm.Wait(); } catch (AggregateException) { }
        if (!_prewarm.IsCompletedSuccessfully)
        {
            Log.Info("MPHMenu", $"hunters read ahead: stopped by {why} after {(HoldClock - _prewarmBegun) * 1000:0} ms"
                + $" (waited {sw.ElapsedMilliseconds} ms)");
        }
        else
        {
            s_prewarmDone = true;
            Log.Info("MPHMenu", $"hunters read ahead in {(HoldClock - _prewarmBegun) * 1000:0} ms (taken by {why})");
        }
        _prewarm = null;
        _prewarmCancel?.Dispose();
        _prewarmCancel = null;
        _last = _clock.Elapsed.TotalSeconds; // (a wait isn't a frame's time)
    }

    void DropArenaBackdrop()
    {
        _arenaBackdrop?.Dispose();
        _arenaBackdrop = null;
        if (_session != null) _session.ArenaBackdrop = false;
    }

    // GL thread, START's tap (MultiplayerMenu.LeadInSetup; null: that start failed): the match builds on a worker while the
    // lead-in plays (MatchPrebuild). MphRead is the worker's from here: the hunters' read-ahead stops, and the arena
    // background's scene goes, its last blurred picture held still under the lead-in (MenuArenaBackdrop.Freeze)
    void OnLeadIn(string? line, MphRecomp.Multiplayer.MatchSettings? settings)
    {
        if (line == null)
        {
            MatchPrebuild.Drop("the start failed");
            if (_arenaBackdrop is { Frozen: true }) DropArenaBackdrop(); // (a new one loads for the lobby)
            return;
        }
        if (MatchPrebuild.Dirs == null) return; // (a shell that doesn't take one)
        StopPrewarm("START's lead-in");
        _arenaBackdrop?.Freeze();
        MatchPrebuild.Begin(line, _width, _height, settings);
    }

    // on the GL thread (the session raises requests from inside its tick)
    void OnRequest(FrontendRequest r)
    {
        // a match built for the lead-in is the match screen's only for its own start
        if (MatchPrebuild.Holding && !(r.Kind == FrontendRequestKind.StartMatch && r.Arg == MatchPrebuild.Line))
        {
            MatchPrebuild.Drop($"request {r.Kind}");
        }
        if (r.Kind == FrontendRequestKind.PlayMovie && r.Arg != null)
        {
            if (StartMovie(r.Arg))
            {
                // page 5 "logofinal" reached Idle and fired the (0,8) call that starts this movie -- vanilla starts it
                // at tick ~1135 (see DesiredMenuMusic's comment)
                Log.Info("MPHAudio", $"logo end (movie start): our tick {_session?.Frame} (vanilla ~{FlashTickTarget})");
            }
            return;
        }
        StopPrewarm($"request {r.Kind}");
        if (r.Kind == FrontendRequestKind.HudEditor)
        {
            OpenHudPreview();
            return;
        }
        // a game starts (or the pause's tools open over one): its scene needs MphRead to itself
        if (r.Kind is not (FrontendRequestKind.CheckUpdates or FrontendRequestKind.OnlineRules or FrontendRequestKind.ShareCrashLog
            or FrontendRequestKind.ShareLog or FrontendRequestKind.ShareReplay or FrontendRequestKind.SaveLog
            or FrontendRequestKind.ExportDsSave or FrontendRequestKind.ControlsDone or FrontendRequestKind.QuitPressed))
        {
            if (_touchTry)
            {
                // the touch layout editor's TRY IT picked a hunter: back to the editor after the run (StepTouchTry)
                _touchTry = false;
                _touchShot = null;
                s_touchResumeAfterRun = true;
                Log.Info("MPHTouch", $"touch layout editor: TRY IT run starts ({r.Kind}), back after it");
            }
            if (_hudPreview != null)
            {
                // the HUD editor's TRY IT picked a hunter (the pop-up over the editor): the editor's view goes (MphRead is
                // one scene at a time; TRY IT saved, nothing is lost) and the menus bring it back after the run
                MenuHudPreview.ResumeAfterRun = MenuHudPreview.ResumeAt != null;
                Log.Info("MPHHud", $"menu HUD editor: closed for {r.Kind} (back after it: {MenuHudPreview.ResumeAfterRun})");
                _hudPreview.Abandon();
                _hudPreview.Dispose();
                _hudPreview = null;
                if (_session?.InputOverlay is MenuHudPreview) _session.InputOverlay = null;
            }
            // the arena's scene goes, its last blurred picture held still under the menus until they leave (as START's
            // lead-in does: a start with none, TRY CONTROLS, showed the Samus art until the game came up; owner 11-22)
            if (_arenaBackdrop is { CanHold: true }) _arenaBackdrop.Freeze();
            else DropArenaBackdrop();
            s_prewarmDone = true;
            // (the menus go behind the game within it; ResumeAudio holds it again on the way back. A start that fails
            // leaves the menus up: the arena comes back after this)
            _arenaBackdropHoldUntil = HoldClock + ArenaBackdropRequestHold;
            _arenaBackdropAway = true;
        }
        RequestSink?.Invoke(r);
    }

    // GL thread: CUSTOMIZE HUD pressed in the menus: the arena backdrop goes (its arena is the view's, if there's one) and
    // the view starts loading; the menus' input goes to it from now
    void OpenHudPreview()
    {
        FrontendSession? session = _session;
        if (session == null || _hudPreview != null) return;
        string? arena = _arenaBackdrop?.Arena ?? MenuArenaBackdrop.PickArenaFor(Path.GetDirectoryName(_settingsPath), _arenaRng);
        if (arena == null)
        {
            Log.Warn("MPHHud", "menu HUD editor: no arena to show it in");
            return;
        }
        MenuArenaBackdrop.DropEarly();
        DropArenaBackdrop();
        _hudPreview = MenuHudPreview.Begin(_filesDir, _settingsPath, session.Settings, session.Textures, arena, _width, _height);
        session.InputOverlay = _hudPreview;
        Directory.SetCurrentDirectory(_filesDir);
    }

    // each frame: the dev test's open (MPH_DEV_MENUHUD), and a closed or failed view dropped (the menus and their arena
    // backdrop come back)
    void StepHudPreview(FrontendSession session)
    {
        if (MenuHudPreview.DevMenuHud != null && !_devMenuHudDone && session.Frame >= 60 && (session.Menu.Page?.Index ?? 0) >= 13)
        {
            _devMenuHudDone = true;
            Log.Info("MPHHud", $"dev menu HUD editor over page {session.Menu.Page?.Index} (settings pages {string.Join(",", session.Recomp.SectionMenuPages)})");
            OpenHudPreview();
        }
        // back from a TRY IT run on the page the editor was opened on: the editor again, where it was (MenuHudPreview.Resume*)
        // (once the menus took the run's return page: not in the menus the run was started from, as the game opens)
        if (_hudPreview == null && MenuHudPreview.ResumeAfterRun && session.Menu.Page?.Index == MenuHudPreview.ResumePage
            && session.Menu.PendingPage == -1 && session.InputOverlay == null && MultiplayerMenu.PendingReturn == -1)
        {
            if (++_resumeFrames >= 10)
            {
                _resumeFrames = 0;
                Log.Info("MPHHud", $"menu HUD editor: reopened after the TRY IT run (page {MenuHudPreview.ResumePage})");
                OpenHudPreview();
            }
        }
        else _resumeFrames = 0;
        if (_hudPreview is { Done: false } open)
        {
            // TRY IT: TRY CONTROLS' own pop-up over the editor, which stays up; the menus' input goes to the pop-up while
            // it's up, back to the editor once it closes (a pick starts the run: Request closes the editor)
            if (open.TakeTry())
            {
                MenuHudPreview.ResumePage = session.Menu.Page?.Index ?? -1;
                Log.Info("MPHHud", $"menu HUD editor TRY IT: TRY CONTROLS over the editor (page {MenuHudPreview.ResumePage})");
                session.Recomp.OpenTryControls(session.Menu);
                _devTryGo = DevTryGo ? 60 : 0;
            }
            bool popup = session.Multiplayer.TryPickerLayer(session.Menu) >= 0;
            if (popup && session.InputOverlay == open) session.InputOverlay = null;
            else if (!popup && session.InputOverlay == null) session.InputOverlay = open;
            if (popup && _devTryGo > 0 && --_devTryGo == 0) session.Multiplayer.DevPickTry(session.Menu); // (dev: the run starts)
            return;
        }
        if (_hudPreview is not { Done: true }) return;
        _hudPreview.Dispose();
        _hudPreview = null;
        Log.Info("MPHHud", "menu HUD editor closed: back to the menus");
        if (session.InputOverlay is MenuHudPreview) session.InputOverlay = null;
        Directory.SetCurrentDirectory(_filesDir);
        _arenaBackdropHoldUntil = HoldClock; // (StepArenaBackdrop makes the arena background again)
        _last = _clock.Elapsed.TotalSeconds;
    }

    int _resumeFrames, _devTryGo;
    // dev test MPH_DEV_TRYGO=1: TRY IT's pop-up picks its focused hunter a second after it opens (the run starts)
    static bool DevTryGo => !MphRecomp.Config.RecompSettings.PublicBuild && Environment.GetEnvironmentVariable("MPH_DEV_TRYGO") == "1";

    bool StartMovie(string name)
    {
        try
        {
            _movie?.Dispose();
            _movie = MoviePlayer.Open(name);
            _presenter ??= new MoviePresenter();
            _presenter.DualLayout = MoviePresenter.LayoutOf(_session?.Settings.CutsceneLayout); // (the campaign's cutscenes' choice)
            Log.Info("MPHFrontend", $"movie {name}: {_movie.FrameCount} frames, {_movie.Duration:0.0} s");
            while (_input.TryDequeue(out _)) { } // a button that skipped the logos doesn't also skip the movie
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("MPHFrontend", $"movie {name}: {ex.Message}");
            _movie = null;
            return false;
        }
    }

    // The title's ATTRACT, as vanilla (BizHawk USA rev 1 from title.State, no input; ov0 0x21249DC, ov1 mode 4): the
    // title page (P13) left alone for more than 630 front-end ticks (30 Hz: 21.0 s, the title stream's own length, so
    // the stream has just played out) -> MenuSndMute, StopStream(5), StopMusic(5) -> mode 4 plays movie 0 "Opening"
    // (01_top/01_bot, 82.6 s) -> the front end starts over straight on P13 (the title comes in from white, its stream
    // from the top) -> and again, for as long as nobody touches it. Any button or touch skips the movie back to the
    // title, the same as its end. The count starts with the title settled and restarts on any input.
    const long AttractIdleTicks = 630;
    long _idleSince = -1;

    bool StepAttract(FrontendSession session)
    {
        if (session.Menu.Page?.Index != 13 || session.Menu.PendingPage >= 0 || _hudPreview != null) // (not under the HUD editor)
        {
            _idleSince = -1;
            return false;
        }
        if (_idleSince < 0)
        {
            _idleSince = session.Frame;
            return false;
        }
        if (session.Frame - _idleSince <= AttractIdleTicks)
        {
            return false;
        }
        _idleSince = -1;
        Log.Info("MPHAudio", $"title idle {AttractIdleTicks} ticks: attract movie at our tick {session.Frame}");
        if (_currentTune is { Stream: true })
        {
            _sfx?.StopStream(5);
        }
        _music?.Stop();
        _currentTune = null; // so the title's stream starts over once the movie is done
        if (!StartMovie("01"))
        {
            return false;
        }
        session.Menu.Enter(13); // the title starts over behind the movie, as vanilla's front end restarts on P13
        return true;
    }

    void DrawMovie(double dt)
    {
        MoviePlayer movie = _movie!;
        // the input still runs, with the session told a movie is up: only a press (button, D-pad, key, touch down) asks
        // to skip it. Not any input at all: the release of the A or tap that started a MOVIES tile's movie (and the
        // push-to-talk check every pad button's release posts) skipped it straight back to the menu
        bool skip = false;
        if (_session is { } session)
        {
            session.MovieUp = true;
            while (_input.TryDequeue(out var action))
            {
                try { action(session); }
                catch (Exception ex) { Log.Error("MPHFrontend", "input: " + ex); }
            }
            session.MovieUp = false;
            skip = session.SkipMovieAsked;
            session.SkipMovieAsked = false;
            if (session.MovieLayoutAsked && movie.DualScreen && !skip) // (a one-screen movie has no layout: Y does nothing)
            {
                _presenter!.DualLayout = MoviePresenter.Next(_presenter.DualLayout);
                try { session.SetCutsceneLayout(MoviePresenter.NameOf(_presenter.DualLayout)); }
                catch (Exception ex) { Log.Warn("MPHFrontend", "cutscene layout not saved: " + ex.Message); }
                Log.Info("MPHFrontend", $"movie layout: {_presenter.DualLayout}");
            }
            session.MovieLayoutAsked = false;
        }
        else if (!_input.IsEmpty)
        {
            while (_input.TryDequeue(out _)) { }
            skip = true;
        }
        if (skip)
        {
            movie.Skip();
            Log.Info("MPHFrontend", $"movie skipped at {movie.Position:0.0} s");
        }
        movie.Update(dt);
        _presenter!.Draw(movie, _width, _height);
        if (movie.Finished || movie.Error != null)
        {
            var sw = Stopwatch.StartNew();
            _presenter.Stop();
            movie.Dispose();
            Log.Info("MPHFrontend", $"movie done ({(movie.Error ?? (movie.Skipped ? "skipped" : "ended"))}), teardown {sw.ElapsedMilliseconds} ms");
            _movie = null;
            _clock.Restart(); // the menus pick up where they were, without catching up
            _last = 0;
            if (_session is { } s) s.Movies.OnMovieDone(s.Menu); // a MOVIES tile's movie: its page comes in again
        }
    }
}
