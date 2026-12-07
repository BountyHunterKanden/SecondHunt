using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;
using MphRecomp.App.Platform;
using MphRecomp.Frontend;
using MphRecomp.Replay;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// R7 VIDEO EXPORT (docs/REPLAY_MODE.md; owner 2026-12-03 "add video export for clips next"): EXPORT on the replay bar
// (and the DIRECTOR row) saves the clip being watched, or IN..here while a clip is marked, as an MP4 through the
// system's own encoder (AppPlatform.VideoEncoder: Media Foundation on Windows, MediaCodec on Android; none on Linux, so
// no EXPORT there). Its row picks the size (1080P / 720P) and whether the game's HUD is in it; the replay bar never is.
// How it runs:
// - the replay goes back to the start (a seek, as ever), then plays on a fixed clock: every picture is 1/60 s of video
//   and moves the match on by the speed (the DIRECTOR path's speed keys: 1/2x = a step every other picture), however
//   long the picture takes to make. ExportAdvance replaces OnDrawFrame's real-time `_accum += dt * rate`.
// - each picture draws into this file's own target at exactly the video's size (_screenFb: what draws back onto "the
//   screen" -- the render scale's stretch, the depth of field, Panini -- draws there instead), is read back at the
//   screenshot's point (after the game's HUD, before the bar) and shown letterboxed on the real screen as a preview,
//   under a progress box with CANCEL.
// - the sound is made per picture too: the sound effects mixed here (GameSfxPlayer.MixExport; its mixer thread plays
//   silence meanwhile) and the music taken from the music players' tracks (CaptureTrack / AudioCapture), so the sound
//   stays with the pictures whatever the export's speed. Away from 1x the sound effects are muted, as in playback.
// - a worker thread turns the pictures into I420 and feeds them, with the sound, to the encoder; a short queue keeps
//   memory bounded (the game waits for it).
// Dev: --replay <clip> --videoexport <out.mp4> [--videoexporthd 0|1] [--videoexporthud 0|1] exports the whole clip
// as soon as it opens, to that file, and writes <out.mp4>.json (frames, steps, audio frames ...) for Tools
// -videoexporttest.
internal sealed partial class CampaignRenderer
{
    enum ExportPhase { None, Menu, Seeking, Recording, Finishing }
    // the export row's buttons, in D-pad order
    enum ExpButton { Size, Hud, Start, Back, Count }

    ExportPhase _expPhase;
    int _expFocus = (int)ExpButton.Start;
    readonly (float X0, float Y0, float X1, float Y1)[] _expRects = new (float, float, float, float)[(int)ExpButton.Count];
    (float X0, float Y0, float X1, float Y1) _expCancelRect;
    bool _expHd = !OperatingSystem.IsAndroid(); // 1080p on a PC, 720p on a handheld (its encoder's time)
    bool _expHud = true;
    int _expW, _expH, _expRate;
    int _expFrom, _expTo, _expStartStep;
    int _expFrames;
    long _expAudioFrames;
    double _expFrac; // the part of a step the clock has counted towards the next
    bool _expFrameDue; // this frame went through the steps on the export's clock: its picture is one of the video's
    int _expFbo, _expColor, _expDepth, _expFboW, _expFboH;
    int _expScreenW, _expScreenH;
    bool _expSwapped;
    bool _expHeldBefore, _expDirRowBefore;
    int _expSpeedBefore;
    float[] _expL = Array.Empty<float>(), _expR = Array.Empty<float>();
    float[] _expMusicBefore = Array.Empty<float>(); // (dev runs: the music's and the effects' loudest samples, ExportDevStats)
    float _expMusicPeak, _expSfxPeak;

    static float Peak(float[] a, int n)
    {
        float p = 0;
        for (int i = 0; i < n; i++) p = Math.Max(p, Math.Abs(a[i]));
        return p;
    }
    BlockingCollection<(byte[] Rgba, short[] Pcm)>? _expQueue;
    readonly ConcurrentBag<byte[]> _expPool = new();
    Thread? _expWorker;
    volatile bool _expCancel, _expWorkerDone;
    volatile string? _expError, _expSaved;
    int _expEncoded;
    readonly Stopwatch _expClock = new();
    string? _expFile;
    // dev: --videoexport <out.mp4>
    string? _expDevOut;
    bool _expDevStarted, _expDevShot;
    const int ExportQueueDepth = 3;

    bool ExportAvailable => AppPlatform.VideoEncoder != null && MphRecomp.Config.ReleaseSwitches.ReplayExport; // (off in a public 0.6.0-beta)
    bool ExportMenuOpen => _expPhase == ExportPhase.Menu;
    // the export's own screen (the progress box) in place of the bar
    bool ExportShowing => _expPhase is ExportPhase.Seeking or ExportPhase.Recording or ExportPhase.Finishing;
    // the game's HUD left out of the video (DrawHud)
    bool ExportNoHud => _expSwapped && !_expHud;

    // ConfigureReplay: the dev launch args
    void ConfigureExport(LaunchArgs args)
    {
        _expDevOut = args.Get("videoexport") is { Length: > 0 } o && o != "0" ? Path.GetFullPath(o) : null;
        _expDevStarted = false;
        if (args.Get("videoexporthd") is string hd) _expHd = hd != "0";
        if (args.Get("videoexporthud") is string hud) _expHud = hud != "0";
        _expDevShot = args.Get("videoexportshot") is string shot && shot != "0"; // the middle picture as <out>.png too
    }

    // ---- the row (HudButton.Export / DirButton.Export)

    void ExportOpenMenu()
    {
        if (_replayPlayer == null || MatchOver) return;
        if (!ExportAvailable)
        {
            ClipNote("VIDEO EXPORT ISN'T AVAILABLE HERE", 3000);
            return;
        }
        if (_expPhase != ExportPhase.None) return;
        if (_expWorker?.IsAlive == true)
        {
            ClipNote("STILL SAVING THE LAST VIDEO", 3000);
            return;
        }
        (int from, int to) = ExportRange();
        if (to - from < 60)
        {
            ClipNote("TOO SHORT TO EXPORT: AT LEAST A SECOND", 3000);
            return;
        }
        _expHeldBefore = _replayHeld;
        _replayHeld = true; // waits while the row is open
        _expPhase = ExportPhase.Menu;
        _expFocus = (int)ExpButton.Start;
        _statusCountdown = 0;
    }

    void ExportCloseMenu()
    {
        if (_expPhase != ExportPhase.Menu) return;
        _expPhase = ExportPhase.None;
        _replayHeld = _expHeldBefore;
    }

    // what EXPORT saves: IN..here while a clip is marked (and long enough), else the part the bar covers
    (int From, int To) ExportRange()
    {
        if (_replayPlayer == null) return (0, 0);
        int here = _seekTarget >= 0 ? _seekTarget : _replayPlayer.Position;
        if (_clipIn >= 0 && here >= _clipIn + ReplayClip.MinSteps) return (_clipIn, here);
        return (_clipFrom, _replayPlayer.File.Steps.Count);
    }

    void ExpPress(ExpButton b)
    {
        _expFocus = (int)b;
        switch (b)
        {
        case ExpButton.Size:
            _expHd = !_expHd;
            break;
        case ExpButton.Hud:
            _expHud = !_expHud;
            break;
        case ExpButton.Start:
            (int from, int to) = ExportRange();
            ExportStart(from, to, null);
            break;
        case ExpButton.Back:
            ExportCloseMenu();
            break;
        }
        _statusCountdown = 0;
    }

    // ReplayRate, the bar's input while the export owns it (true): the row's D-pad / A / B, a tap on its buttons, and
    // during the export only CANCEL (B, a tap on it)
    bool ExportInput(bool left, bool right, bool a, bool b)
    {
        if (_expPhase == ExportPhase.None) return false;
        while (_replayHotkeys.TryDequeue(out _)) { }
        if (_expPhase == ExportPhase.Menu)
        {
            if (left) _expFocus = Math.Max(0, _expFocus - 1);
            if (right) _expFocus = Math.Min((int)ExpButton.Count - 1, _expFocus + 1);
            if (a) ExpPress((ExpButton)_expFocus);
            else if (b) ExportCloseMenu();
            while (_replayTouches.TryDequeue(out var t))
            {
                if (t.Phase != 0) continue;
                for (int i = 0; i < _expRects.Length; i++)
                {
                    var r = _expRects[i];
                    if (r.X1 > r.X0 && t.X >= r.X0 && t.X <= r.X1 && t.Y >= r.Y0 && t.Y <= r.Y1)
                    {
                        ExpPress((ExpButton)i);
                        break;
                    }
                }
            }
            return true;
        }
        bool cancel = b;
        while (_replayTouches.TryDequeue(out var t))
        {
            var r = _expCancelRect;
            if (t.Phase == 0 && r.X1 > r.X0 && t.X >= r.X0 && t.X <= r.X1 && t.Y >= r.Y0 && t.Y <= r.Y1) cancel = true;
        }
        if (cancel && _expPhase != ExportPhase.Finishing) ExportStop("VIDEO EXPORT CANCELLED", cancelled: true);
        return true;
    }

    // ---- running

    void ExportStart(int from, int to, string? outputPath)
    {
        if (_replayPlayer == null || _host == null || AppPlatform.VideoEncoder is not { } make) return;
        (_expW, _expH) = _expHd ? (1920, 1080) : (1280, 720);
        _expRate = _sfx?.MixRate ?? 48000;
        if (_expRate <= 0) _expRate = 48000;
        _expFrom = Math.Max(from, _clipFrom);
        _expTo = Math.Min(to, _replayPlayer.File.Steps.Count);
        _expFrames = 0;
        _expAudioFrames = 0;
        _expEncoded = 0;
        _expFrac = 0;
        _expFrameDue = false;
        _expCancel = _expWorkerDone = false;
        _expError = _expSaved = null;
        _expFile = $"SecondHunt_{DateTime.Now:yyyyMMdd_HHmmss}.mp4";
        int perFrame = _expRate / 60 + 1;
        _expL = new float[perFrame];
        _expR = new float[perFrame];
        _expMusicBefore = new float[perFrame];
        _expMusicPeak = _expSfxPeak = 0;
        _expPool.Clear();
        _expQueue = new BlockingCollection<(byte[], short[])>(ExportQueueDepth);
        var spec = new VideoExportSpec(_expW, _expH, 60, _expRate, _expHd ? 12_000_000 : 8_000_000, 192_000, _expFile, outputPath);
        var queue = _expQueue;
        _expWorker = new Thread(() => ExportWorker(make, spec, queue)) { IsBackground = true, Name = "mph-video-export" };
        _expWorker.Start();
        // the playback as the export needs it: 1x (the DIRECTOR path's speeds still play), running, the row closed
        if (_expPhase != ExportPhase.Menu) _expHeldBefore = _replayHeld;
        _expSpeedBefore = _replaySpeed;
        _expDirRowBefore = _dirRow;
        _replaySpeed = ReplayNormalSpeed;
        _replayHeld = false;
        _scrubbing = false;
        _clipIn = -1;
        _host.Scene.Size = new Vector2i(_expW, _expH);
        _sfx?.BeginExport();
        AudioCapture.Begin();
        _expPhase = ExportPhase.Seeking;
        _expClock.Restart();
        ReplaySeek(_expFrom);
        Log.Info("MPHReplay", $"video export: steps {_expFrom}..{_expTo} at {_expW}x{_expH} 60 fps, sound {_expRate} Hz, HUD {(_expHud ? "on" : "off")}"
            + (outputPath != null ? $", to {outputPath}" : ""));
    }

    // OnDrawFrame, the steps' time this frame (after ReplayRate): real time as ever, or on the export's clock a picture's
    // worth (1/60 s x the speed), the steps run whole and the rest carried (_expFrac) so smooth frames and the DIRECTOR
    // path see the same part of a step they would in playback
    double ExportAccum(double accum, double rate, double dt)
    {
        if (_expPhase == ExportPhase.Seeking && _seekTarget < 0 && _replayPlayer != null) ExportBeginRecording();
        if (_expPhase != ExportPhase.Recording || _replayPlayer == null) return accum + dt * rate;
        _expFrameDue = true;
        _expFrac += Math.Round(Math.Max(rate, 0) * 65536) / 65536; // (a binary fraction: no drift over a long export)
        int n = (int)Math.Floor(_expFrac);
        _expFrac -= n;
        n = Math.Min(n, Math.Max(0, _expTo - _replayPlayer.Position));
        return (n + 0.5) / 60.0; // the loop runs exactly n
    }

    // OnDrawFrame, after the steps: the carried part of a step, for smooth frames and the path (DirectorStep)
    void ExportAfterSteps()
    {
        if (_expPhase == ExportPhase.Recording) _accum = _expFrac / 60.0;
    }

    void ExportBeginRecording()
    {
        _expPhase = ExportPhase.Recording;
        _expStartStep = _replayPlayer!.Position;
        _expFrac = 0;
        _accum = 0;
        Log.Info("MPHReplay", $"video export: recording from step {_expStartStep} ({_expClock.ElapsedMilliseconds} ms to get there)");
    }

    // OnDrawFrame, before the picture: drawn into the export's target at the video's size
    void ExportBeginPicture()
    {
        if (!(_expPhase is ExportPhase.Seeking or ExportPhase.Recording) || _host == null) return;
        if (!EnsureExportTarget())
        {
            ExportStop("VIDEO NOT SAVED: NO PICTURE TARGET", cancelled: true);
            return;
        }
        _expScreenW = _width;
        _expScreenH = _height;
        _width = _expW;
        _height = _expH;
        _screenFb = _expFbo;
        _expSwapped = true;
        _host.Scene.Size = new Vector2i(_expW, _expH);
        GLES30.GlBindFramebuffer(GL_FRAMEBUFFER, _expFbo);
        GLES30.GlViewport(0, 0, _expW, _expH);
    }

    // OnDrawFrame, at the screenshot's point (after the game's HUD, before the bar): the picture read back and queued with
    // its sound, then shown on the screen, letterboxed
    void ExportEndPicture()
    {
        if (!_expSwapped) return;
        bool scissor = GLES30.ScissorOn();
        if (scissor) GLES30.GlDisable(GLES30.GlScissorTest);
        try
        {
            if (_expFrameDue && _expPhase == ExportPhase.Recording) ExportQueuePicture();
        }
        catch (Exception ex)
        {
            Log.Warn("MPHReplay", "video export picture: " + ex);
            _expError ??= ex.Message;
        }
        _expFrameDue = false;
        _width = _expScreenW;
        _height = _expScreenH;
        _screenFb = 0;
        _expSwapped = false;
        GLES30.GlBindFramebuffer(GL_FRAMEBUFFER, 0);
        GLES30.GlViewport(0, 0, _width, _height);
        GLES30.GlClearColor(0, 0, 0, 1);
        GLES30.GlClear(GLES30.GlColorBufferBit);
        if (_width > 0 && _height > 0)
        {
            float k = Math.Min(_width / (float)_expW, _height / (float)_expH);
            int w = (int)(_expW * k), h = (int)(_expH * k);
            int x = (_width - w) / 2, y = (_height - h) / 2;
            GLES30.GlBindFramebuffer(GLES30.GlReadFramebuffer, _expFbo);
            GLES30.GlBindFramebuffer(GLES30.GlDrawFramebuffer, 0);
            GLES30.GlBlitFramebuffer(0, 0, _expW, _expH, x, y, x + w, y + h, GLES30.GlColorBufferBit, GLES30.GlLinear);
            GLES30.GlBindFramebuffer(GL_FRAMEBUFFER, 0);
        }
        if (scissor) GLES30.GlEnable(GLES30.GlScissorTest);
        ExportCheckEnd();
    }

    void ExportQueuePicture()
    {
        if (_expQueue == null || _replayPlayer == null) return;
        if (!_expPool.TryTake(out byte[]? rgba) || rgba.Length != _expW * _expH * 4) rgba = new byte[_expW * _expH * 4];
        GLES30.GlBindFramebuffer(GL_FRAMEBUFFER, _expFbo);
        GLES30.GlPixelStorei(GLES30.GlPackAlignment, 4);
        GLES30.GlReadPixels(0, 0, _expW, _expH, GLES30.GlRgba, GLES30.GlUnsignedByte, rgba);
        // this picture's sound: its share of the second (800 frames at 48 kHz), the effects then the music
        long end = (long)(_expFrames + 1) * _expRate / 60;
        int n = (int)(end - _expAudioFrames);
        if (_sfx != null) _sfx.MixExport(_expL, _expR, n);
        else
        {
            Array.Clear(_expL, 0, n);
            Array.Clear(_expR, 0, n);
        }
        // (a dev run: the music's own loudest sample too, for -videoexporttest's "the music is in it" check)
        float sfxPeak = _expDevOut != null ? Peak(_expL, n) : 0;
        if (_expDevOut != null) Array.Copy(_expL, _expMusicBefore, n);
        AudioCapture.Mix(_expL, _expR, n, _expRate);
        if (_expDevOut != null)
        {
            for (int i = 0; i < n; i++) _expMusicPeak = Math.Max(_expMusicPeak, Math.Abs(_expL[i] - _expMusicBefore[i]));
            _expSfxPeak = Math.Max(_expSfxPeak, sfxPeak);
        }
        var pcm = new short[n * 2];
        for (int i = 0; i < n; i++)
        {
            pcm[i * 2] = (short)Math.Clamp(_expL[i], short.MinValue, short.MaxValue);
            pcm[i * 2 + 1] = (short)Math.Clamp(_expR[i], short.MinValue, short.MaxValue);
        }
        // (the queue is short: the game waits for the encoder; a worker that stopped can't hold it up)
        while (!_expQueue.TryAdd((rgba, pcm), 50))
        {
            if (_expWorkerDone || _expCancel) return;
        }
        if (_expDevShot && _expDevOut != null && _expFrames == (_expTo - _expStartStep) / 2) ExportDevShot(rgba);
        _expFrames++;
        _expAudioFrames = end;
    }

    // after each picture: the end reached (or the replay stopped), or the encoder failed
    void ExportCheckEnd()
    {
        if (_expError is string err && _expPhase is ExportPhase.Seeking or ExportPhase.Recording)
        {
            ExportStop("VIDEO NOT SAVED: " + err.ToUpperInvariant(), cancelled: true);
            return;
        }
        if (_expPhase != ExportPhase.Recording || _replayPlayer == null || _host == null) return;
        bool end = _replayPlayer.Position >= _expTo || _replayDone || _host.Ended || _replayPlayer.FailedAt >= 0 || _error != null;
        if (!end) return;
        Log.Info("MPHReplay", $"video export: {_expFrames} pictures for steps {_expStartStep}..{_replayPlayer.Position} in "
            + $"{_expClock.ElapsedMilliseconds} ms; finishing the file");
        ExportStop(null, cancelled: false);
    }

    // the export over: the playback put back (paused where it stopped), the worker told to finish or cancel
    void ExportStop(string? note, bool cancelled)
    {
        if (_expPhase is ExportPhase.None or ExportPhase.Menu or ExportPhase.Finishing) return;
        bool recorded = _expPhase == ExportPhase.Recording;
        _expPhase = cancelled ? ExportPhase.None : ExportPhase.Finishing;
        if (cancelled) _expCancel = true;
        _expQueue?.CompleteAdding();
        AudioCapture.End();
        _sfx?.EndExport();
        _replaySpeed = _expSpeedBefore;
        _replayHeld = true;
        _dirRow = _expDirRowBefore;
        if (_host != null) _host.Scene.Size = new Vector2i(_width, _height);
        _accum = 0;
        if (note != null) ClipNote(note, 6000);
        if (cancelled)
        {
            Log.Info("MPHReplay", $"video export stopped{(recorded ? $" after {_expFrames} pictures" : "")}: {note}");
            ExportDevStats(saved: null);
        }
    }

    // OnDrawFrame (each frame): the worker's result once it's done
    void ExportFrame()
    {
        if (_expPhase != ExportPhase.Finishing || !_expWorkerDone) return;
        _expPhase = ExportPhase.None;
        if (_expSaved is string path)
        {
            ClipNote("VIDEO SAVED: " + path.ToUpperInvariant(), 10000);
            Log.Info("MPHReplay", $"video export saved: {path} ({_expFrames} pictures, {_expAudioFrames} sound frames, {_expClock.ElapsedMilliseconds} ms)");
        }
        else
        {
            ClipNote("VIDEO NOT SAVED: " + (_expError ?? "?").ToUpperInvariant(), 8000);
        }
        ExportDevStats(_expSaved);
    }

    void ExportWorker(Func<VideoExportSpec, IVideoEncoder> make, VideoExportSpec spec, BlockingCollection<(byte[] Rgba, short[] Pcm)> queue)
    {
        IVideoEncoder? enc = null;
        try
        {
            enc = make(spec);
            var i420 = new byte[Yuv420.Size(spec.Width, spec.Height)];
            foreach (var (rgba, pcm) in queue.GetConsumingEnumerable())
            {
                if (_expCancel) break;
                Yuv420.FromRgbaBottomUp(rgba, spec.Width, spec.Height, i420);
                _expPool.Add(rgba);
                enc.WriteVideo(i420);
                enc.WriteAudio(pcm, pcm.Length / 2);
                Interlocked.Increment(ref _expEncoded);
            }
            if (!_expCancel)
            {
                _expSaved = enc.Finish();
            }
        }
        catch (Exception ex)
        {
            Log.Warn("MPHReplay", "video export failed: " + ex);
            _expError = ex.Message;
        }
        finally
        {
            try { enc?.Dispose(); } // (unfinished: the half-made file goes)
            catch (Exception ex) { Log.Warn("MPHReplay", "video export close: " + ex.Message); }
            _expWorkerDone = true;
            // (a stopped worker: drain the queue so nothing waits on it)
            while (queue.TryTake(out _)) { }
        }
    }

    // ShutdownOnce / a lost GL context: an export under way is cancelled (its half-made file deleted)
    void ExportAbort(string why)
    {
        if (_expPhase is ExportPhase.Seeking or ExportPhase.Recording) ExportStop(why, cancelled: true);
        // (finishing: the worker closes the file by itself)
        else if (_expPhase == ExportPhase.Menu) ExportCloseMenu();
    }

    // ---- the target

    bool EnsureExportTarget()
    {
        if (_expFbo != 0 && _expFboW == _expW && _expFboH == _expH) return true;
        DeleteExportTarget();
        var ids = new int[1];
        GLES30.GlGenFramebuffers(1, ids, 0); _expFbo = ids[0];
        GLES30.GlGenRenderbuffers(1, ids, 0); _expColor = ids[0];
        GLES30.GlGenRenderbuffers(1, ids, 0); _expDepth = ids[0];
        GLES30.GlBindRenderbuffer(GL_RENDERBUFFER, _expColor);
        GLES30.GlRenderbufferStorage(GL_RENDERBUFFER, GLES30.GlRgba8, _expW, _expH);
        GLES30.GlBindRenderbuffer(GL_RENDERBUFFER, _expDepth);
        // depth + stencil, as the screen's: MphRead's translucency passes sort overlapping surfaces with the stencil
        GLES30.GlRenderbufferStorage(GL_RENDERBUFFER, GL_DEPTH24_STENCIL8, _expW, _expH);
        GLES30.GlBindRenderbuffer(GL_RENDERBUFFER, 0);
        GLES30.GlBindFramebuffer(GL_FRAMEBUFFER, _expFbo);
        GLES30.GlFramebufferRenderbuffer(GL_FRAMEBUFFER, GL_COLOR_ATTACHMENT0, GL_RENDERBUFFER, _expColor);
        GLES30.GlFramebufferRenderbuffer(GL_FRAMEBUFFER, GL_DEPTH_STENCIL_ATTACHMENT, GL_RENDERBUFFER, _expDepth);
        int status = GLES30.GlCheckFramebufferStatus(GL_FRAMEBUFFER);
        GLES30.GlBindFramebuffer(GL_FRAMEBUFFER, 0);
        if (status != GL_FRAMEBUFFER_COMPLETE)
        {
            Log.Error("MPHReplay", $"video export target {_expW}x{_expH} incomplete (0x{status:X})");
            DeleteExportTarget();
            return false;
        }
        (_expFboW, _expFboH) = (_expW, _expH);
        return true;
    }

    void DeleteExportTarget()
    {
        if (_expColor != 0 || _expDepth != 0) GLES30.GlDeleteRenderbuffers(2, new[] { _expColor, _expDepth }, 0);
        if (_expFbo != 0) GLES30.GlDeleteFramebuffers(1, new[] { _expFbo }, 0);
        _expFbo = _expColor = _expDepth = _expFboW = _expFboH = 0;
    }

    // ReplayHudGlReset's neighbour (a new GL context took the old objects with it)
    void ExportGlReset()
    {
        _expFbo = _expColor = _expDepth = _expFboW = _expFboH = 0;
        if (_expSwapped)
        {
            (_width, _height, _screenFb, _expSwapped) = (_expScreenW, _expScreenH, 0, false);
        }
        ExportAbort("VIDEO EXPORT STOPPED: THE PICTURE WAS LOST");
    }

    // ---- dev

    // ReplayRate, each frame: --videoexport starts once the replay has opened at its start
    void ExportDevTick()
    {
        if (_expDevOut == null || _expDevStarted || _replayPlayer == null || _host == null || _expPhase != ExportPhase.None) return;
        if (_seekTarget >= 0 || _replayPlayer.Position < _clipFrom) return;
        _expDevStarted = true;
        if (AppPlatform.VideoEncoder == null)
        {
            Log.Error("MPHReplay", "videoexport: no encoder on this platform");
            ExportDevStats(saved: null);
            return;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(_expDevOut)!);
        ExportStart(_clipFrom, _replayPlayer.File.Steps.Count, _expDevOut);
    }

    // dev: one picture as the encoder got it, as a PNG beside the video (a look at what the export draws)
    void ExportDevShot(byte[] raw)
    {
        int w = _expW, h = _expH;
        var rgba = new byte[raw.Length];
        for (int y = 0; y < h; y++) Buffer.BlockCopy(raw, (h - 1 - y) * w * 4, rgba, y * w * 4, w * 4);
        for (int i = 3; i < rgba.Length; i += 4) rgba[i] = 255;
        string path = _expDevOut + ".png";
        System.Threading.Tasks.Task.Run(() => AppPlatform.EncodePng(path, rgba, w, h));
    }

    // the dev run's numbers next to its video (<out>.json), for Tools -videoexporttest
    void ExportDevStats(string? saved)
    {
        if (_expDevOut == null) return;
        try
        {
            var ci = CultureInfo.InvariantCulture;
            string json = "{"
                + $"\"ok\": {(saved != null ? "true" : "false")}, "
                + $"\"path\": \"{(saved ?? "").Replace("\\", "\\\\")}\", "
                + $"\"error\": \"{(_expError ?? "").Replace("\\", "\\\\").Replace("\"", "'")}\", "
                + $"\"frames\": {_expFrames}, \"steps\": {(_replayPlayer?.Position ?? 0) - _expStartStep}, "
                + $"\"from\": {_expStartStep}, \"to\": {_expTo}, "
                + $"\"audioFrames\": {_expAudioFrames}, \"audioRate\": {_expRate}, \"fps\": 60, "
                + $"\"width\": {_expW}, \"height\": {_expH}, \"hud\": {(_expHud ? "true" : "false")}, "
                + $"\"musicPeak\": {(int)_expMusicPeak}, \"sfxPeak\": {(int)_expSfxPeak}, "
                + $"\"ms\": {_expClock.ElapsedMilliseconds.ToString(ci)}"
                + "}";
            File.WriteAllText(_expDevOut + ".json", json);
        }
        catch (Exception ex)
        {
            Log.Warn("MPHReplay", "videoexport stats: " + ex.Message);
        }
    }

    // ---- drawing

    // ReplayHudDraw, the row in place of the playback buttons while EXPORT's options show
    void ExportRowDraw(MenuFont font, UiDrawList list, int width, float u, float pillTop, float pillH, float hintTop, float hintH,
        float text, float small, float gap, float noteY)
    {
        Array.Clear(_expRects);
        (int from, int to) = ExportRange();
        string what = _clipIn >= 0 && to != (_replayPlayer?.File.Steps.Count ?? 0) ? "THE MARKED CLIP" : _clipFrom > 0 ? "THIS CLIP" : "THIS REPLAY";
        Label(font, list, $"EXPORT {what} AS A VIDEO: {ReplayClock(to - from)} LONG (IT TAKES LONGER TO MAKE)", width / 2f, noteY, 8 * u, small, HudPale, 1);
        string size = _expHd ? "SIZE 1080P" : "SIZE 720P";
        string hud = _expHud ? "HUD ON" : "HUD OFF";
        float pad = 12 * u;
        float sizeW = font.MeasureCanvas("SIZE 1080P", text) + pad, hudW = font.MeasureCanvas("HUD OFF", text) + pad,
            startW = font.MeasureCanvas("START EXPORT", text) + pad, backW = font.MeasureCanvas("BACK", text) + pad;
        float rowW = sizeW + hudW + startW + backW + 3 * gap;
        float k = rowW > width - 8 * u ? (width - 8 * u) / rowW : 1;
        float x = (width - rowW * k) / 2;
        void Btn(ExpButton b, float w, string label, (float R, float G, float B) c, bool lit, string? hint)
        {
            w *= k;
            Pill(list, x, pillTop, x + w, pillTop + pillH, u, lit);
            _expRects[(int)b] = (x, pillTop, x + w, pillTop + pillH);
            if (_expFocus == (int)b)
            {
                float e = Math.Max(1, 0.9f * u);
                Rect(list, x, pillTop, x + w, pillTop + pillH, HudOrange, 0.95f);
                Rect(list, x + e, pillTop + e, x + w - e, pillTop + pillH - e, (0.35f, 0.16f, 0.02f), 0.9f);
            }
            Label(font, list, label, x + w / 2, pillTop, pillH, text * k, c, 1);
            if (hint != null) Hint(font, list, hint, x + w / 2, hintTop, hintH, small, u);
            x += w + gap * k;
        }
        Btn(ExpButton.Size, sizeW, size, HudWhite, false, null);
        Btn(ExpButton.Hud, hudW, hud, _expHud ? HudWhite : HudPale, false, null);
        Btn(ExpButton.Start, startW, "START EXPORT", HudOrange, true, K("A", "ENTER"));
        Btn(ExpButton.Back, backW, "BACK", HudOrange, false, K("B", "H"));
    }

    // OnDrawFrame, in place of the bar while exporting: what it's doing, how far, CANCEL
    void ExportHudDraw(int width, int height)
    {
        try
        {
            _replayHudFont ??= new MenuFont(_replayHudTextures);
            _replayHudList ??= new UiDrawList(_replayHudTextures);
        }
        catch (Exception)
        {
            return;
        }
        MenuFont font = _replayHudFont;
        UiDrawList list = _replayHudList;
        list.Clear();
        float u = height / 360f;
        float text = 6.5f * u / MenuFont.Cell, small = 4.4f * u / MenuFont.Cell;
        float boxW = Math.Min(width - 16 * u, 300 * u), boxH = 46 * u;
        float x0 = (width - boxW) / 2, y0 = height - 10 * u - boxH;
        Pill(list, x0, y0, x0 + boxW, y0 + boxH, u, false);
        int total = Math.Max(1, _expTo - _expStartStep);
        float frac;
        string line;
        if (_expPhase == ExportPhase.Seeking)
        {
            frac = 0;
            line = $"EXPORTING {_expW}x{_expH}: GOING TO THE START...";
        }
        else if (_expPhase == ExportPhase.Recording)
        {
            int done = (_replayPlayer?.Position ?? _expStartStep) - _expStartStep;
            frac = Math.Clamp(done / (float)total, 0, 1);
            line = $"EXPORTING {_expW}x{_expH}: {ReplayClock(done)} OF {ReplayClock(total)}  ({frac * 100:0}%)";
        }
        else
        {
            frac = 1;
            line = $"SAVING THE VIDEO... {Math.Min(_expEncoded, _expFrames)} OF {_expFrames} PICTURES";
        }
        Label(font, list, line, width / 2f, y0 + 4 * u, 10 * u, text, HudWhite, 1);
        float bx0 = x0 + 10 * u, bx1 = x0 + boxW - 10 * u, bt = y0 + 18 * u, bb = bt + 5 * u;
        Rect(list, bx0 - 0.7f * u, bt - 0.7f * u, bx1 + 0.7f * u, bb + 0.7f * u, HudFrame, 0.9f);
        Rect(list, bx0, bt, bx1, bb, (0, 0, 0), 0.65f);
        Rect(list, bx0, bt, bx0 + (bx1 - bx0) * frac, bb, HudOrange, 0.95f);
        if (_expPhase != ExportPhase.Finishing)
        {
            float cw = font.MeasureCanvas("CANCEL", text) + 12 * u, ch = 12 * u;
            float cx0 = (width - cw) / 2, cy0 = y0 + boxH - ch - 3 * u;
            Pill(list, cx0, cy0, cx0 + cw, cy0 + ch, u, true);
            Label(font, list, "CANCEL", width / 2f, cy0, ch, text, HudOrange, 1);
            font.EmitCanvas(K("B", "H"), cx0 + cw + 3 * u, cy0 + (ch - MenuFont.Cell * small) / 2, 0, small, HudPale.R, HudPale.G, HudPale.B, 0.85f, list);
            _expCancelRect = (cx0, cy0, cx0 + cw, cy0 + ch);
        }
        else
        {
            _expCancelRect = default;
        }
        _replayHudDrawer.Draw(list, width, height, smooth: false);
    }
}
