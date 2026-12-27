using MphRead;
using MphRead.Sound;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// Wires MphRead's Sfx/Music host seams (MusicPlayer.Host, Sfx.SetHost) to the shared Android backend in GameAudio.cs
// for the campaign. CampaignActivity.cs only calls the handful of methods below (InitAudio/ReassertSfxHost/
// UpdateAudioPause from CampaignRenderer's own OnSurfaceChanged/OnDrawFrame, PauseAudio/ResumeAudio/DisposeAudio
// from CampaignActivity's lifecycle methods) -- everything else lives here so the file another agent is editing for
// the gun/suit selector stays untouched apart from those call sites.
internal sealed partial class CampaignRenderer
{
    GameMusicPlayer? _music;
    GameSfxPlayer? _sfx;

    // set by CampaignActivity right after construction (RecompSettings.Music: plain / original / hq / hqtone -- see
    // GameAudio.cs's GameMusicPlayer.MusicMode)
    public string? SettingsPath;

    // Called once from OnSurfaceChanged, before the room/ship starts. Music.Host must already be set at that point:
    // the very first room's Music.TryPlayRoomMusic (SceneSetup.cs) runs synchronously inside CampaignHost.Start,
    // before this method's caller gets control back.
    void InitAudio()
    {
        if (_music != null)
        {
            return;
        }
        MphRecomp.Config.RecompSettings? settings = SettingsPath != null ? MphRecomp.Config.RecompSettings.Load(SettingsPath) : null;
        string? music = settings?.Music;
        _music = new GameMusicPlayer(music);
        MusicPlayer.Host = _music;
        // Echoes' streamed music in the imported arenas, through Music's room hook (Core Arenas/ArenaMusic.cs)
        MphRecomp.Arenas.ArenaMusic.Attach(_music.Stream, m => Log.Info("MPHAudio", m));
        // ... and in front of it the player's own match song (RECOMP SETTINGS / the rules pages' MUSIC row; Core Music/)
        MphRecomp.PrimeMusic.MatchMusic.Choice = settings?.MatchMusic ?? "";
        MphRecomp.PrimeMusic.MatchMusic.Hidden = settings?.PlayHiddenSongs();
        MphRecomp.PrimeMusic.MatchMusic.ImportRoot = SettingsPath != null ? System.IO.Path.GetDirectoryName(SettingsPath) : null;
        (MphRecomp.PrimeMusic.MatchMusic.Ahead, _songAhead) = (_songAhead, null); // (picked during START's lead-in, as the tables below)
        MphRecomp.PrimeMusic.MatchMusic.Attach(_music.Stream, m => Log.Info("MPHAudio", m));
        _sfx = new GameSfxPlayer();
        _sfx.LoadTables(_soundTablesAhead); // (read during START's lead-in: CampaignRenderer.Prebuild.cs)
        _soundTablesAhead = null;
        _sfx.DecodeAhead();
        // OPTIONS > AUDIO's volumes (Frontend/AudioOptions.cs), as the DS applies its saved ones to the whole game
        float musicGain = GameMusicPlayer.MasterGain(settings?.MusicVolume ?? 9);
        _music.MasterVolume = musicGain;
        // a match's song starts before its first frame, and Android puts the volume into the samples as they're written:
        // at full, it was heard for a quarter second before the fade-in (owner 2026-12-26: "a little dip in volume in
        // music"). Silent until that frame's MatchStartMusicFade gives it the picture's fade, or full without one
        if (_matchSettings != null) _music.SetFadeLevel(0);
        _sfx.SfxMasterVolume = GameMusicPlayer.MasterGain(settings?.SfxVolume ?? 9);
        _sfx.StreamMasterVolume = musicGain;
        Log.Info("MPHCampaign", $"audio host installed (music {music ?? "original"})");
        // a host-placed view (a replay's other players / free cam, MatchReplay.cs; the solo orbit cam) is heard from there
        _sfx.ListenerPosition = () => _host?.Scene.HostView?.Position ?? _host?.Player.CameraInfo.Position ?? Vector3.Zero;
        _sfx.ListenerUp = () => _host?.Scene.HostView is HostView v ? v.Up : _host?.Player.CameraInfo.TrueUp ?? Vector3.UnitY;
        _sfx.ListenerFacing = () => _host?.Scene.HostView is HostView v ? (v.Target - v.Position).Normalized()
            : _host?.Player.CameraInfo.Facing ?? -Vector3.UnitZ;
    }

    // Re-asserted every frame: Sfx.Load (called from inside CampaignHost.Start and every room transition) always
    // resets Sfx.Instance back to the silent no-op base first -- see Sfx.SetHost's doc comment. Cheap (a reference
    // compare) when already installed, which is every frame but the one right after a room loads.
    void ReassertSfxHost()
    {
        if (_sfx != null && !ReferenceEquals(Sfx.Instance, _sfx))
        {
            Sfx.SetHost(_sfx);
            MphRecomp.App.Platform.SoundLog.WarmUp();
        }
    }

    bool _audioPaused, _musicPaused;

    // Diagnostic for "sounds play seconds before what they belong to" (owner report 2026-09-30): OnDrawFrame runs the
    // sim steps (which start sounds at once) and THEN draws, so a frame whose draw stalls -- a new room's first draw
    // uploading textures/shaders on a cold load -- puts every sound started in it that long ahead of the picture.
    // Logs any gap between frame starts over 150 ms; read it next to the "sample N" lines' logcat timestamps.
    readonly System.Diagnostics.Stopwatch _frameClock = System.Diagnostics.Stopwatch.StartNew();
    double _lastFrameStart = -1;

    void TraceFrameGap()
    {
        double now = _frameClock.Elapsed.TotalSeconds;
        if (_lastFrameStart >= 0 && now - _lastFrameStart > 0.15)
        {
            Log.Info("MPHAudio", $"frame gap {(now - _lastFrameStart) * 1000:0} ms before sim frame " +
                $"{_host?.Frame} room {_host?.RoomId}: sounds started in the previous frame led its picture by this much");
        }
        _lastFrameStart = now;
    }

    // A match fades in from black as its intro views start (GameState's FadeInBlack), and vanilla's arena music comes
    // in with the picture, not ahead of it (BizHawk US rev 1: audible from the first fade-in frame; C1 2026-10-24, owner
    // picked the vanilla fade-in after our fast load). The music's gain follows that first fade, then stays at full.
    bool _startFadeDone;

    void MatchStartMusicFade()
    {
        if (_startFadeDone || _music == null)
        {
            return;
        }
        Scene? scene = _host?.Scene;
        if (scene == null)
        {
            return; // not started yet
        }
        if (!GameState.Multiplayer || scene.FadeType != FadeType.FadeInBlack)
        {
            _startFadeDone = true;
            _music.ResetFade();
            return;
        }
        _music.SetFadeLevel(1 - scene.HostFadeAmount);
    }

    // driven every frame from OnDrawFrame with (the gun-adjust pause || the pause menu is open) -- the same
    // condition that already freezes _host.Step
    void UpdateAudioPause(bool paused)
    {
        TraceFrameGap();
        MatchStartMusicFade();
        // RECOMP SETTINGS > MUSIC from the pause menu switches live (one compare a frame; GameAudio.cs SetQuality): the
        // room's song carries on in the new mode once the music resumes
        if (PauseMenu?.IsOpen == true)
        {
            var s = PauseMenu.Settings;
            _music?.SetQuality(s.Music);
            // ... and the volumes (OPTIONS > AUDIO, SECOND HUNT SETTINGS > SOUND), as the frontend applies them
            float musicGain = GameMusicPlayer.MasterGain(s.MusicVolume);
            if (_music != null) _music.MasterVolume = musicGain;
            if (_sfx != null)
            {
                _sfx.SfxMasterVolume = GameMusicPlayer.MasterGain(s.SfxVolume);
                _sfx.StreamMasterVolume = musicGain;
            }
        }
        // while the cursor is on that row the paused music plays, so a change is heard as it's made (owner 2026-10-05);
        // the sound effects stay paused
        bool musicPaused = paused && PauseMenu?.MusicRowFocused != true;
        if (musicPaused != _musicPaused)
        {
            _musicPaused = musicPaused;
            if (musicPaused)
            {
                _music?.Pause();
            }
            else if (_music != null)
            {
                _music.Play(_music.Volume);
            }
        }
        if (paused) _sfx?.UpdateHeld(); // the pause menu's own sounds
        // a LAN or online match runs on under the menu, and is heard running on (owner 2026-12-26 "Keep hearing it"): held,
        // all it played meanwhile came at once on RESUME. The music still pauses there.
        bool held = paused && (!NetKeepsRunning || _paused || ReplayHeld || PhotoOpen);
        if (held == _audioPaused)
        {
            return;
        }
        _audioPaused = held;
        _sfx?.SetPaused(held, keepOutput: true);
    }

    // Activity.OnPause: always pauses, regardless of the in-game pause state (the app is backgrounding)
    public void PauseAudio()
    {
        _music?.Pause();
        _sfx?.SetPaused(true);
    }

    // Activity.OnResume: only actually resumes if the in-game menu/gun-pause wasn't already holding it paused
    public void ResumeAudio()
    {
        if (!_musicPaused && _music != null)
        {
            _music.Play(_music.Volume);
        }
        if (!_audioPaused)
        {
            _sfx?.SetPaused(false);
        }
        else
        {
            _sfx?.ResumeOutputHeld(); // back in the pause menu: its sounds are heard
        }
    }

    public void DisposeAudio()
    {
        _music?.Dispose();
        _sfx?.Dispose();
    }

    // ---------------------------------------------------------------- the ship screens' music (vanilla mode 11)

    // No CampaignHost steps under the briefing, the planet select or the ship movies, so nothing ran Music.UpdateMusic
    // there: a PlaySeq loaded and never started, and a fade never finished. CampaignShip.ShipInput calls this in the
    // host's place, only while the host isn't stepping (never twice a frame).
    void ShipMusicTick() => MphRead.Music.UpdateMusic();

    // the planet select's enter (rev 1 ov0 0x21054DC; sound census ov0-065..068): SEQ_SHIP unless it's already playing
    // (IsMusicStopped || GetCurrentSeq != 4). Both ways in get here with the music stopped: the new game's Story Intro
    // movie (after the briefing's StopMusic) and LAUNCH's take-off movie (the music stops as the fade starts).
    void PlanetSelectMusic()
    {
        if (MphRead.Music.CurrentSeq != SeqId.SHIP)
        {
            MphRead.Music.PlaySeq(SeqId.SHIP);
        }
    }

    // the briefing's load (0x2105F98; census ov0-077/078): SEQ_NEW_GAME, under the briefing's dry echo preset 1
    void BriefingMusic() => MphRead.Music.PlaySeq(SeqId.NEW_GAME);

    // the game's StopMusic(fade): leaving mode 11 at LAND (0x21043A8, fade 0; census ov0-048) and the briefing's end
    // (0x2105CF0, fade 5; ov0-074). Mode 11 runs the sound engine once per 30 Hz game frame (census a9-327).
    void StopShipMusic(int fadeFrames = 0) => MphRead.Music.Stop(fadeFrames / 30f);
}
