using MphRecomp.Frontend;

namespace MphRecomp.App;

// Leaving a game for the main menus as the app's launch does it (owner 2026-11-21: "i want to have everything instant
// like the initial menu map loads when you load the game"). At launch the menus' arena background builds on a worker while
// the app starts, so it's there with the title. Back from a game it began only once the menus were back, and the game's
// last picture sat frozen 1-2 s meanwhile (Odin vc 744). So the moment the pause's "quit to the main menu?" YES is pressed
// (PauseOverlay.QuitPressed), with ~0.3 s of YES's flash still to run before QuitToMenu:
//   that frame's picture is kept (a GPU copy, LeaveCapture); the next frame the game's scene goes (Shutdown: MphRead is one
//   scene at a time) and the arena's build starts on a worker (MenuArenaBackdrop.BeginEarly); the pause menu goes on
//   drawing over the kept picture until its flash ends and QuitToMenu fires; the menus' first frame takes the build.
// Offline games only (a LAN / online game's session keeps running until its activity goes), and only when the host says
// leaving goes to the main menus (LeavesToMenus: not First Hunt's own menus, not the map maker).
internal sealed partial class CampaignRenderer
{
    // the host's: leaving this game opens the main menus (Android CampaignActivity, SecondHunt.Desktop StartGame)
    public bool LeavesToMenus { get; set; }

    bool _leavePending, _leaving;
    int _leaveFbo, _leaveTex, _leaveW, _leaveH;
    UiTextureCache? _leaveTextures;
    UiGlDrawer? _leaveDrawer;
    UiDrawList? _leaveList;
    int _leaveTexId;

    // GL thread, the pause menu just opened (PauseOverlay.Opened): the menus' next arena background picked and its
    // scene-free parts read on workers while the game is paused (MenuArenaBackdrop.ReadAhead; owner 11-22: back from a
    // game on a snowy arena as instant as launch). The same games as LeaveForMenusPressed
    public void LeaveAhead()
    {
        if (!LeavesToMenus || _leaving || _host == null || NetSession != null || SettingsPath == null) return;
        MenuArenaBackdrop.ReadAhead(SettingsPath);
    }

    // GL thread (the pause session's request): QUIT's YES pressed
    public void LeaveForMenusPressed()
    {
        if (!LeavesToMenus || _leaving || _host == null || NetSession != null || SettingsPath == null) return;
        if (!MphRecomp.Config.RecompSettings.Load(SettingsPath).MenuArenaBackdrop) return; // (nothing for the menus to load)
        _leavePending = true;
    }

    // GL thread, a match from the menus just ended (TryEndMatch; its results are taken and the exit is asked for). The game's
    // fade is fully black by now, so its scene goes and the menus' arena starts building at once instead of after the
    // switch, whose first frame then waited for it. Network matches too: TryEndMatch has let their session go. The frames
    // left until the switch stay black (the game drew GAME OVER again there, at full brightness: its fade was over)
    void LeaveAtMatchEnd()
    {
        if (!LeavesToMenus || _leaving || _host == null || SettingsPath == null) return;
        _leavePending = false;
        _leaving = _leftAtEnd = true;
        ShutDownForMenus();
    }

    // GL thread, each frame: a match's last fade to black began (GameState, ~0.7 s before it's over). The menus' next arena
    // is picked and its slow files read on workers during the fade, as when the pause menu opens (LeaveAhead); an imported
    // arena's HD files were 135 ms of the wait for RESULTS on the Odin. Network matches too, as LeaveAtMatchEnd
    void MatchEndAhead()
    {
        if (_endAhead || !LeavesToMenus || !_matchFromMenu || _leaving || _replayPlayer != null || _host?.Match == null || SettingsPath == null) return;
        if (MphRead.GameState.MatchState != MphRead.MatchState.Ending || _host.Scene.FadeType != MphRead.FadeType.FadeOutBlack) return;
        _endAhead = true;
        MenuArenaBackdrop.ReadAhead(SettingsPath);
    }

    bool _endAhead; // (once a match)
    bool _leftAtEnd; // (a network match can end with the pause menu open: it has no game to show or act on any more)

    void ShutDownForMenus()
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        Shutdown();
        double shut = sw.Elapsed.TotalMilliseconds;
        bool begun = MenuArenaBackdrop.BeginEarly(SettingsPath!, _filesDir, _width, _height);
        Log.Info("MPHMenu", $"leaving for the menus: game shut down in {shut:0} ms{(begun ? ", arena background building" : "")}");
    }

    // GL thread, right after the scene's draw (before the HUD and menus over it): the picture kept
    void LeaveCapture()
    {
        if (!_leavePending || _leaveTex != 0 || _width < 16 || _height < 16) return;
        var ids = new int[1];
        GLES30.GlGenTextures(1, ids, 0);
        _leaveTex = ids[0];
        GLES30.GlBindTexture(GLES30.GlTexture2d, _leaveTex);
        GLES30.GlTexImage2D(GLES30.GlTexture2d, 0, GLES30.GlRgba, _width, _height, 0, GLES30.GlRgba, GLES30.GlUnsignedByte, (byte[]?)null);
        GLES30.GlTexParameteri(GLES30.GlTexture2d, GLES30.GlTextureMinFilter, GLES30.GlLinear);
        GLES30.GlTexParameteri(GLES30.GlTexture2d, GLES30.GlTextureMagFilter, GLES30.GlLinear);
        GLES30.GlTexParameteri(GLES30.GlTexture2d, GLES30.GlTextureWrapS, GLES30.GlClampToEdge);
        GLES30.GlTexParameteri(GLES30.GlTexture2d, GLES30.GlTextureWrapT, GLES30.GlClampToEdge);
        GLES30.GlGenFramebuffers(1, ids, 0);
        _leaveFbo = ids[0];
        GLES30.GlBindFramebuffer(GLES30.GlFramebuffer, _leaveFbo);
        GLES30.GlFramebufferTexture2D(GLES30.GlFramebuffer, GLES30.GlColorAttachment0, GLES30.GlTexture2d, _leaveTex, 0);
        GLES30.GlDisable(GLES30.GlScissorTest); // (a blit and a clear both obey it)
        GLES30.GlBindFramebuffer(GLES30.GlReadFramebuffer, 0);
        GLES30.GlBindFramebuffer(GLES30.GlDrawFramebuffer, _leaveFbo);
        GLES30.GlBlitFramebuffer(0, 0, _width, _height, 0, 0, _width, _height, GLES30.GlColorBufferBit, GLES30.GlNearest);
        // the frame's alpha isn't always 1 (as PhotoCapture found): the copy's set to 1, or it draws see-through
        GLES30.GlBindFramebuffer(GLES30.GlFramebuffer, _leaveFbo);
        GLES30.GlColorMask(false, false, false, true);
        GLES30.GlClearColor(0, 0, 0, 1);
        GLES30.GlClear(GLES30.GlColorBufferBit);
        GLES30.GlColorMask(true, true, true, true);
        GLES30.GlBindFramebuffer(GLES30.GlFramebuffer, 0);
        (_leaveW, _leaveH) = (_width, _height);
    }

    // GL thread, top of each frame: true while leaving (the frame drawn here: the kept picture and the pause menu)
    bool LeaveFrame()
    {
        if (_leavePending && _leaveTex != 0)
        {
            _leavePending = false;
            _leaving = true;
            ShutDownForMenus();
        }
        if (!_leaving) return false;
        if (PauseMenu?.IsOpen == true && !_leftAtEnd)
        {
            while (_pauseInput.TryDequeue(out var action)) action(PauseMenu);
        }
        else
        {
            while (_pauseInput.TryDequeue(out _)) { }
        }
        GLES30.GlBindFramebuffer(GLES30.GlFramebuffer, 0);
        GLES30.GlViewport(0, 0, _width, _height);
        GLES30.GlClearColor(0, 0, 0, 1);
        GLES30.GlClear(GLES30.GlColorBufferBit);
        if (_leaveTex != 0)
        {
            _leaveTextures ??= new UiTextureCache();
            if (_leaveDrawer == null) { _leaveDrawer = new UiGlDrawer(); _leaveDrawer.Init(); }
            _leaveList ??= new UiDrawList(_leaveTextures);
            if (_leaveTexId == 0) _leaveTexId = _leaveTextures.GetOrAdd("leave/still", () => (1, 1, new byte[4])).Id;
            _leaveDrawer.UseGlTexture(_leaveTexId, _leaveTex);
            _leaveList.Clear();
            _leaveList.Quad(_leaveTexId, 0, 0, _width, _height, 0, 1, 1, 0, 1, 1, 1, 1); // (rows bottom up)
            _leaveDrawer.Draw(_leaveList, _width, _height, false);
        }
        if (!_leftAtEnd) PauseMenu?.Draw(_width, _height); // (its flash ends here: QuitToMenu -> ExitSink)
        return true;
    }
}
