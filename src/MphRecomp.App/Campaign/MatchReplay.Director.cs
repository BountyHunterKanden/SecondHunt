using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using MphRead;
using MphRead.Entities;
using MphRecomp.Frontend;
using MphRecomp.Multiplayer;
using MphRecomp.Replay;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// The replay THEATER's director (owner 2026-12-03: "very comprehensive ... like the old black ops replay recording system.
// Allowing you to automate cameras"; docs/REPLAY_MODE.md "Theater"). The bar's DIRECTOR pill swaps its button row for the
// director's: camera keys on the timeline (Black Ops 2's dolly cam markers), each placed from the view as it is (the free
// cam: a FREE key with its spot, aim and lens; watching a player: a cut to their first- or third-person view), a
// LOOK AT player for the free cam and free keys (Fortnite's drone follow), a LENS (field of view), a SPEED from each key
// on (slow motion and fast forward, times the bar's speed), jumps to the previous / next key and kill, WATCH (the camera
// view DIRECTOR plays the path: ReplayDirector.Sample, between free keys a smooth glide, at seat keys a cut) and SAVE (the
// part shown, or IN..here while a clip is marked, as a clip among the FAVORITES with its path; such a clip opens in the
// DIRECTOR view). Drawing and speed only: the steps and their checks never change.
internal sealed partial class CampaignRenderer
{
    // the director row's buttons, in D-pad order
    enum DirButton { KeyPrev, KeyNext, Add, Delete, LookAt, LensWide, LensNarrow, Speed, KillPrev, KillNext, Watch, Save, Export, Done, Count }

    List<DirectorKey> _dirKeys = new();
    bool _dirRow; // the bar shows the director's row
    int _dirFocus = (int)DirButton.Add;
    readonly (float X0, float Y0, float X1, float Y1)[] _dirRects = new (float, float, float, float)[(int)DirButton.Count];
    // the DIRECTOR view this picture: on a free key (placed every picture, ReplayFreeCam) and its view; the last free
    // sample (free cam starts there when WATCH is switched off)
    bool _dirFreeShot;
    HostView? _dirActiveView;
    DirectorSample? _dirLastFree;
    // the free cam's lens and the player it keeps in frame (-1: its own aim)
    float _freeCamFov = DirectorDefaultFov;
    int _freeLookAt = -1;
    // a key "here": within this many steps of where the replay is
    const int DirNearSteps = 30;
    const float DirectorDefaultFov = ReplayDirector.DefaultFov, LensStep = 5;

    // the desktop's director keys (DesktopInput: T the row, K a key), drained in ReplayRate
    public enum ReplayHotkey { DirectorRow, AddKey }
    readonly ConcurrentQueue<ReplayHotkey> _replayHotkeys = new();

    public void ReplayHotkeyPress(ReplayHotkey key) => _replayHotkeys.Enqueue(key);

    // ConfigureReplay: a clip saved with a path opens in the DIRECTOR view
    void DirectorConfigure(ReplayFile file)
    {
        // (clips off, a public build: a clip a dev build saved with a path plays as a plain replay, no DIRECTOR view)
        _dirKeys = MphRecomp.Config.ReleaseSwitches.ReplayClips ? ReplayDirector.Of(file) : new List<DirectorKey>();
        _dirRow = false;
        _dirFocus = (int)DirButton.Add;
        (_dirFreeShot, _dirActiveView, _dirLastFree) = (false, null, null);
        (_freeCamFov, _freeLookAt) = (DirectorDefaultFov, -1);
        if (_dirKeys.Count > 0)
        {
            _replayCam = ReplayCamKind.Director;
            Log.Info("MPHReplay", $"camera path: {_dirKeys.Count} keys");
        }
    }

    bool DirectorFreeShot => _replayCam == ReplayCamKind.Director && _dirFreeShot;

    // where on the timeline the picture is: the step plus the part of the next one already counted (a smooth glide)
    double DirectorStep => _replayPlayer == null ? 0
        : (_seekTarget >= 0 ? _seekTarget : _replayPlayer.Position) + (_seekTarget >= 0 ? 0 : Math.Clamp(_accum * 60, 0, 1));

    // the director's playback speed now (1 outside the DIRECTOR view)
    float DirectorSpeed => _replayCam == ReplayCamKind.Director && _replayPlayer != null
        && ReplayDirector.Sample(_dirKeys, DirectorStep) is DirectorSample s ? s.Speed : 1;

    // the camera: places the view as the director's current shot, else as the bar's camera (PlaceReplayViewAs)
    bool PlaceReplayView(Scene scene)
    {
        if (_replayCam != ReplayCamKind.Director)
        {
            _dirFreeShot = false;
            return PlaceReplayViewAs(scene);
        }
        ReplayCamKind cam = ReplayCamKind.FirstPerson;
        int seat = _replaySeat;
        _dirFreeShot = false;
        if (ReplayDirector.Sample(_dirKeys, DirectorStep) is DirectorSample s)
        {
            if (s.Shot == DirectorShot.Free)
            {
                cam = ReplayCamKind.Free;
                _dirFreeShot = true;
                _dirLastFree = s;
                var pos = new Vector3(s.X, s.Y, s.Z);
                Vector3 target = s.LookAt >= 0 && LookTarget(s.LookAt) is Vector3 t ? t : pos + Facing(s.Yaw, s.Pitch);
                _dirActiveView = new HostView(pos, target, Vector3.UnitY, s.Fov);
            }
            else
            {
                cam = s.Shot == DirectorShot.ThirdPerson ? ReplayCamKind.ThirdPerson : ReplayCamKind.FirstPerson;
                seat = s.Seat >= 0 && s.Seat < PlayerEntity.MaxPlayers ? s.Seat : seat;
            }
        }
        (ReplayCamKind keptCam, int keptSeat) = (_replayCam, _replaySeat);
        (_replayCam, _replaySeat) = (cam, seat);
        try
        {
            return PlaceReplayViewAs(scene);
        }
        finally
        {
            (_replayCam, _replaySeat) = (keptCam, keptSeat);
            _dirActiveView = null;
        }
    }

    static Vector3 Facing(float yaw, float pitch) => new(MathF.Sin(yaw) * MathF.Cos(pitch), MathF.Sin(pitch), MathF.Cos(yaw) * MathF.Cos(pitch));

    // a player's middle, for LOOK AT (null: not in the arena)
    static Vector3? LookTarget(int seat)
    {
        if (seat < 0 || seat >= PlayerEntity.MaxPlayers) return null;
        PlayerEntity p = PlayerEntity.Players[seat];
        if (!p.LoadFlags.TestFlag(LoadFlags.Spawned)) return null;
        return p.NetCapture().Position + Vector3.UnitY * 0.5f;
    }

    // FlyFreeCam's end: a free cam told to LOOK AT a player turns to keep them in frame (the sticks still fly it)
    void FreeCamLookAt()
    {
        if (_freeLookAt < 0 || LookTarget(_freeLookAt) is not Vector3 t) return;
        Vector3 d = t - _freeCamPos;
        if (d.LengthSquared < 0.0001f) return;
        d = d.Normalized();
        _freeCamYaw = MathF.Atan2(d.X, d.Z);
        _freeCamPitch = Math.Clamp(MathF.Asin(Math.Clamp(d.Y, -1, 1)), -1.5f, 1.5f);
    }

    // the camera button: first person -> third person -> free cam -> (with keys) DIRECTOR -> first person
    void DirectorCycleCamera()
    {
        ReplayCamKind was = _replayCam;
        _replayCam = (ReplayCamKind)(((int)_replayCam + 1) % (_dirKeys.Count > 0 ? 4 : 3));
        _freeCamInit = false;
        ResetFreeCamTouch();
        if (_replayCam == ReplayCamKind.Free && _host != null && was != ReplayCamKind.Director) EnterFreeCamSound(_host.Scene);
        if (_replayCam == ReplayCamKind.Free && was == ReplayCamKind.Director) FreeCamFromDirector();
        // the PC's keys for it (FlyFreeCam; a player 12-08 couldn't find any: "the free cam is fixed in place")
        if (_replayCam == ReplayCamKind.Free && KeyboardHints && !OperatingSystem.IsAndroid())
            ClipNote("FREE CAM: W A S D MOVE, R AND F UP AND DOWN, SHIFT FASTER, HOLD THE RIGHT MOUSE BUTTON TO LOOK", 6000);
    }

    // free cam carries on from where the director's camera is (to place the next key from there)
    void FreeCamFromDirector()
    {
        if (_dirLastFree is not DirectorSample s) return;
        _freeCamPos = new Vector3(s.X, s.Y, s.Z);
        (_freeCamYaw, _freeCamPitch, _freeCamFov, _freeLookAt) = (s.Yaw, s.Pitch, s.Fov, s.LookAt);
        if (s.LookAt >= 0 && LookTarget(s.LookAt) is Vector3 t && (t - _freeCamPos).LengthSquared > 0.0001f)
        {
            Vector3 d = (t - _freeCamPos).Normalized();
            (_freeCamYaw, _freeCamPitch) = (MathF.Atan2(d.X, d.Z), MathF.Asin(Math.Clamp(d.Y, -1, 1)));
        }
        _freeCamInit = true;
    }

    void DirectorRowToggle()
    {
        if (!MphRecomp.Config.ReleaseSwitches.ReplayClips) return; // (public 0.6.0-beta: no theater yet)
        _dirRow = !_dirRow;
        _dirFocus = (int)DirButton.Add;
        if (!_dirRow) _hudFocus = (int)HudButton.Director;
        if (_dirRow && _dirKeys.Count == 0)
        {
            ClipNote("DIRECTOR: FLY THE FREE CAM OR WATCH A PLAYER, THEN ADD A KEY. KEYS ALONG THE TIMELINE MAKE THE CAMERA PATH", 8000);
        }
    }

    int DirHere => _replayPlayer == null ? 0 : _seekTarget >= 0 ? _seekTarget : _replayPlayer.Position;

    // the key within DirNearSteps of here (the nearest), or -1
    int DirNearKey()
    {
        int here = DirHere, best = -1;
        for (int i = 0; i < _dirKeys.Count; i++)
        {
            int d = Math.Abs(_dirKeys[i].Step - here);
            if (d <= DirNearSteps && (best < 0 || d < Math.Abs(_dirKeys[best].Step - here))) best = i;
        }
        return best;
    }

    void DirPress(DirButton button)
    {
        if (_replayPlayer == null) return;
        _dirFocus = (int)button;
        int here = DirHere;
        switch (button)
        {
        case DirButton.KeyPrev:
        case DirButton.KeyNext:
        {
            DirectorKey? k = button == DirButton.KeyNext
                ? _dirKeys.FirstOrDefault(k => k.Step > here + 5)
                : _dirKeys.LastOrDefault(k => k.Step < here - 5);
            if (k == null) ClipNote(_dirKeys.Count == 0 ? "NO KEYS YET" : button == DirButton.KeyNext ? "NO LATER KEY" : "NO EARLIER KEY", 2500);
            else ReplaySeek(Math.Max(k.Step, _clipFrom));
            break;
        }
        case DirButton.Add:
            DirAddKey();
            break;
        case DirButton.Delete:
        {
            int i = DirNearKey();
            if (i < 0)
            {
                ClipNote("NO KEY HERE TO DELETE (GO TO ONE WITH THE KEY ARROWS)", 3000);
                break;
            }
            _dirKeys.RemoveAt(i);
            ClipNote($"KEY DELETED: {_dirKeys.Count} LEFT", 2500);
            if (_dirKeys.Count == 0 && _replayCam == ReplayCamKind.Director) _replayCam = ReplayCamKind.Free;
            break;
        }
        case DirButton.LookAt:
        {
            int i = DirNearKey();
            if (i >= 0 && _dirKeys[i].Shot == DirectorShot.Free)
            {
                _dirKeys[i].LookAt = NextLookSeat(_dirKeys[i].LookAt);
                ClipNote($"KEY {i + 1} LOOKS AT {LookName(_dirKeys[i].LookAt)}", 2500);
            }
            else if (_replayCam == ReplayCamKind.Free)
            {
                _freeLookAt = NextLookSeat(_freeLookAt);
                ClipNote($"FREE CAM LOOKS AT {LookName(_freeLookAt)}", 2500);
            }
            else
            {
                ClipNote("LOOK AT IS FOR THE FREE CAM AND FREE KEYS", 3000);
            }
            break;
        }
        case DirButton.LensWide:
        case DirButton.LensNarrow:
        {
            float step = button == DirButton.LensWide ? LensStep : -LensStep;
            int i = DirNearKey();
            if (i >= 0 && _dirKeys[i].Shot == DirectorShot.Free && _replayCam == ReplayCamKind.Director)
            {
                _dirKeys[i].Fov = Math.Clamp(_dirKeys[i].Fov + step, ReplayDirector.MinFov, ReplayDirector.MaxFov);
                ClipNote($"KEY {i + 1} LENS {_dirKeys[i].Fov:0}", 1500);
            }
            else
            {
                _freeCamFov = Math.Clamp(_freeCamFov + step, ReplayDirector.MinFov, ReplayDirector.MaxFov);
                ClipNote($"FREE CAM LENS {_freeCamFov:0}" + (_replayCam == ReplayCamKind.Free ? "" : " (SEEN IN FREE CAM)"), 1500);
            }
            break;
        }
        case DirButton.Speed:
        {
            int i = DirNearKey();
            if (i < 0) i = ReplayDirector.KeyAt(_dirKeys, here);
            if (i < 0)
            {
                ClipNote("ADD A KEY FIRST: ITS SPEED PLAYS FROM THERE ON", 3000);
                break;
            }
            _dirKeys[i].Speed = ReplayDirector.NextSpeed(_dirKeys[i].Speed);
            ClipNote($"FROM KEY {i + 1}: {ReplayDirector.SpeedText(_dirKeys[i].Speed)} IN THE DIRECTOR VIEW", 2500);
            break;
        }
        case DirButton.KillPrev:
        case DirButton.KillNext:
        {
            int seat = WatchedSeat;
            List<ReplayMark> marks = _replayPlayer.File.HasMarks ? _replayPlayer.File.Marks : _replayFoundMarks;
            // a moment before the kill or death, to see it happen
            const int Lead = 2 * 60;
            int? m = button == DirButton.KillNext
                ? marks.Where(m => m.Seat == seat && m.Step - Lead > here + 5).Select(m => (int?)m.Step).Min()
                : marks.Where(m => m.Seat == seat && m.Step - Lead < here - 5 && m.Step >= _clipFrom).Select(m => (int?)m.Step).Max();
            if (m is not int step) ClipNote($"NO {(button == DirButton.KillNext ? "LATER" : "EARLIER")} KILL OR DEATH FOR {ReplaySeatName(seat).ToUpperInvariant()}", 2500);
            else ReplaySeek(Math.Max(_clipFrom, step - Lead));
            break;
        }
        case DirButton.Watch:
            if (_replayCam == ReplayCamKind.Director)
            {
                _replayCam = ReplayCamKind.Free;
                FreeCamFromDirector();
            }
            else if (_dirKeys.Count == 0)
            {
                ClipNote("ADD KEYS FIRST, THEN WATCH THE CAMERA PATH", 3000);
            }
            else
            {
                _replayCam = ReplayCamKind.Director;
                ResetFreeCamTouch();
            }
            break;
        case DirButton.Save:
            DirSave();
            break;
        case DirButton.Export:
            ExportOpenMenu(); // R7 (MatchReplay.Export.cs): the path's speeds play in the video
            break;
        case DirButton.Done:
            DirectorRowToggle();
            break;
        }
        _statusCountdown = 0;
        Log.Info("MPHReplay", $"director {button}: {_dirKeys.Count} keys, {ReplayCamText}");
    }

    // ADD KEY: the view as it is now becomes a key here (replacing one within DirNearSteps)
    void DirAddKey()
    {
        int here = Math.Max(DirHere, _clipFrom);
        DirectorKey key;
        if (_replayCam == ReplayCamKind.Director && _dirFreeShot && _dirLastFree is DirectorSample s)
        {
            key = new DirectorKey { Step = here, Shot = DirectorShot.Free, X = s.X, Y = s.Y, Z = s.Z, Yaw = s.Yaw, Pitch = s.Pitch, Fov = s.Fov, LookAt = s.LookAt };
        }
        else if (_replayCam == ReplayCamKind.Free && _freeCamInit)
        {
            key = new DirectorKey
            {
                Step = here, Shot = DirectorShot.Free, X = _freeCamPos.X, Y = _freeCamPos.Y, Z = _freeCamPos.Z,
                Yaw = _freeCamYaw, Pitch = _freeCamPitch, Fov = _freeCamFov, LookAt = _freeLookAt,
            };
        }
        else if (_replayCam == ReplayCamKind.Director && ReplayDirector.Sample(_dirKeys, here) is DirectorSample cut)
        {
            key = new DirectorKey { Step = here, Shot = cut.Shot, Seat = cut.Seat };
        }
        else
        {
            key = new DirectorKey
            {
                Step = here, Shot = _replayCam == ReplayCamKind.ThirdPerson ? DirectorShot.ThirdPerson : DirectorShot.FirstPerson,
                Seat = WatchedSeat,
            };
        }
        // a key placed again keeps its speed
        int old = DirNearKey();
        if (old >= 0) key.Speed = _dirKeys[old].Speed;
        int at = ReplayDirector.Put(_dirKeys, key, DirNearSteps);
        string what = key.Shot == DirectorShot.Free ? "FREE CAM" + (key.LookAt >= 0 ? $" LOOKING AT {LookName(key.LookAt)}" : "")
            : $"{(key.Shot == DirectorShot.ThirdPerson ? "THIRD PERSON" : "FIRST PERSON")}: {ReplaySeatName(key.Seat).ToUpperInvariant()}";
        ClipNote($"KEY {at + 1} OF {_dirKeys.Count} {(old >= 0 ? "REPLACED" : "ADDED")} AT {ReplayClock(here - _clipFrom)}: {what}", 3500);
        Log.Info("MPHReplay", $"director key {at + 1}/{_dirKeys.Count} at step {here}: {key.Shot} seat {key.Seat} look {key.LookAt}");
    }

    // the next player LOOK AT can follow (in the arena), after `seat`, then nobody (-1)
    int NextLookSeat(int seat)
    {
        for (int s = seat + 1; s < PlayerEntity.MaxPlayers; s++)
        {
            if ((PlayerEntity.Players[s].NetCapture().Flags & PlayerNetState.Active) != 0) return s;
        }
        return -1;
    }

    string LookName(int seat) => seat < 0 ? "NOBODY" : ReplaySeatName(seat).ToUpperInvariant();

    // SAVE: IN..here while a clip is marked, else the part shown (the clip's own range or the whole match), with the path
    void DirSave()
    {
        if (_replayPlayer == null) return;
        int count = _replayPlayer.File.Steps.Count;
        if (_clipIn >= 0)
        {
            ClipPress(); // (saves IN..here, the path with it)
            return;
        }
        if (count - _clipFrom < ReplayClip.MinSteps) return;
        SaveClipRange(_clipFrom, count, "REPLAY SAVED WITH ITS CAMERA PATH");
    }

    // a clip from..to saved among the FAVORITES on a worker, with the path as it is now
    void SaveClipRange(int from, int to, string saved)
    {
        if (_replayPlayer == null || _replayPath == null || ReplayDataDir is not string dir) return;
        ReplayFile file = _replayPlayer.File;
        string source = _replayPath;
        List<DirectorKey> keys = _dirKeys.Select(k => k.Copy()).ToList();
        ClipNote("SAVING...", long.MaxValue / 2);
        Task.Run(() =>
        {
            try
            {
                string path = ReplayLibrary.SaveClip(dir, source, file, from, to, DateTime.Now, keys);
                Log.Info("MPHReplay", $"clip saved: steps {from}..{to} of {Path.GetFileName(source)} as {Path.GetFileName(path)} "
                    + $"({new FileInfo(path).Length >> 10} KB, {ReplayDirector.Within(keys, from, to).Count} camera keys)");
                _clipSaved = $"{saved} TO FAVORITES: {ReplayClock(to - from)} LONG" + (keys.Count > 0 ? $", {ReplayDirector.Within(keys, from, to).Count} KEYS" : "");
            }
            catch (Exception ex)
            {
                Log.Warn("MPHReplay", "clip not saved: " + ex);
                _clipSaved = "NOT SAVED: " + ex.Message.ToUpperInvariant();
            }
        });
    }

    // ReplayRate, once a frame: the desktop's director keys
    void DirectorHotkeys()
    {
        if (!MphRecomp.Config.ReleaseSwitches.ReplayClips) { _replayHotkeys.Clear(); return; } // (public 0.6.0-beta: no theater yet)
        while (_replayHotkeys.TryDequeue(out ReplayHotkey k))
        {
            if (MatchOver) continue;
            if (k == ReplayHotkey.DirectorRow) DirectorRowToggle();
            else DirPress(DirButton.Add);
        }
    }

    // a tap on the director row (true: it was one of its buttons)
    bool DirectorTouch(float x, float y)
    {
        for (int i = 0; i < _dirRects.Length; i++)
        {
            var r = _dirRects[i];
            if (r.X1 > r.X0 && x >= r.X0 && x <= r.X1 && y >= r.Y0 && y <= r.Y1)
            {
                DirPress((DirButton)i);
                return true;
            }
        }
        return false;
    }

    // the bar: the keys along the timeline (pale ticks under it; the one here lit)
    void DirectorKeyMarks(UiDrawList list, float bx0, float bx1, float bb, float u, int total)
    {
        int near = DirNearKey();
        for (int i = 0; i < _dirKeys.Count; i++)
        {
            DirectorKey k = _dirKeys[i];
            if (k.Step < _clipFrom) continue;
            float kx = bx0 + (bx1 - bx0) * Math.Clamp((k.Step - _clipFrom) / (float)total, 0, 1);
            var c = i == near ? HudWhite : HudPale;
            Rect(list, kx - 0.8f * u, bb + 1.2f * u, kx + 0.8f * u, bb + 5.5f * u, c, i == near ? 1 : 0.85f);
            if (k.Shot != DirectorShot.Free) Rect(list, kx - 2 * u, bb + 4.3f * u, kx + 2 * u, bb + 5.5f * u, c, 0.85f); // a cut: a foot
        }
    }

    // the director's row of buttons, in place of the playback row (shrunk to fit a narrow screen)
    void DirectorRowDraw(MenuFont font, UiDrawList list, int width, float u, float pillTop, float pillH, float hintTop, float hintH,
        float text, float small, float btn, float gap)
    {
        Array.Clear(_dirRects);
        int near = DirNearKey();
        int inEffect = ReplayDirector.KeyAt(_dirKeys, DirHere);
        DirectorKey? keyHere = near >= 0 ? _dirKeys[near] : null;
        string keyText = _dirKeys.Count == 0 ? "NO KEYS" : near >= 0 ? $"KEY {near + 1}/{_dirKeys.Count}" : $"{_dirKeys.Count} KEYS";
        int look = keyHere?.Shot == DirectorShot.Free ? keyHere.LookAt : _freeLookAt;
        string lookName = LookName(look);
        if (lookName.Length > 10) lookName = lookName[..10];
        string lookText = "LOOK " + lookName;
        float fov = keyHere?.Shot == DirectorShot.Free && _replayCam == ReplayCamKind.Director ? keyHere.Fov : _freeCamFov;
        string lensText = $"{fov:0}";
        float sp = keyHere?.Speed ?? (inEffect >= 0 ? _dirKeys[inEffect].Speed : 1);
        string speedText = "SPEED " + ReplayDirector.SpeedText(sp);
        string watchText = _replayCam == ReplayCamKind.Director ? "EDIT" : "WATCH";
        float k = 1;
        float Wd(string s, float sc) => font.MeasureCanvas(s, sc);
        float keyW = 0, addW = 0, delW = 0, lookW = 0, lensW = 0, speedW = 0, killW = 0, watchW = 0, saveW = 0, expW = 0, doneW = 0, rowW = 0;
        bool exportShown = ExportAvailable;
        void Widths()
        {
            float t = text * k, b = btn * k, pad = 10 * u * k;
            keyW = b * 2 + Math.Max(Wd("KEY 10/10", t), Wd(keyText, t)) + 6 * u * k;
            addW = Wd("ADD KEY", t) + pad;
            delW = Wd("DELETE", t) + pad;
            lookW = Math.Max(Wd("LOOK NOBODY", t), Wd(lookText, t)) + pad;
            lensW = b * 2 + Wd("LENS 110", t) + 4 * u * k;
            speedW = Wd("SPEED 1/4X", t) + pad;
            killW = b * 2 + Wd("KILL", t) + 6 * u * k;
            watchW = Wd("WATCH", t) + pad;
            saveW = Wd("SAVE", t) + pad;
            expW = exportShown ? Wd("EXPORT", t) + pad : 0;
            doneW = Wd("DONE", t) + pad;
            rowW = keyW + addW + delW + lookW + lensW + speedW + killW + watchW + saveW + expW + doneW + (exportShown ? 10 : 9) * gap * k;
        }
        Widths();
        if (rowW > width - 8 * u)
        {
            k = (width - 8 * u) / rowW;
            Widths();
        }
        float tx = text * k, bw = btn * k, g = gap * k, sm = small * Math.Max(k, 0.8f);
        float mid = pillTop + pillH / 2, s = 3.5f * u * Math.Max(k, 0.8f);
        float x = (width - rowW) / 2;

        void Arrow(float cx, bool rightward, float alpha)
        {
            if (rightward) Tri(list, cx - s * 0.6f, mid - s, cx - s * 0.6f, mid + s, cx + s * 0.8f, mid, HudWhite, alpha);
            else Tri(list, cx + s * 0.6f, mid - s, cx + s * 0.6f, mid + s, cx - s * 0.8f, mid, HudWhite, alpha);
        }
        void Btn(DirButton b, float x0, float x1)
        {
            _dirRects[(int)b] = (x0, pillTop, x1, pillTop + pillH);
            if (_dirFocus != (int)b) return;
            float e = Math.Max(1, 0.9f * u);
            Rect(list, x0, pillTop, x1, pillTop + pillH, HudOrange, 0.95f);
            Rect(list, x0 + e, pillTop + e, x1 - e, pillTop + pillH - e, (0.35f, 0.16f, 0.02f), 0.9f);
        }
        void Simple(DirButton b, float w, string label, (float R, float G, float B) c, bool lit, string? hint)
        {
            Pill(list, x, pillTop, x + w, pillTop + pillH, u, lit);
            Btn(b, x, x + w);
            Label(font, list, label, x + w / 2, pillTop, pillH, tx, c, 1);
            if (hint != null) Hint(font, list, hint, x + w / 2, hintTop, hintH, sm, u);
            x += w + g;
        }
        void Group(DirButton l, DirButton r, float w, string label, (float R, float G, float B) c, bool dimL, bool dimR)
        {
            Pill(list, x, pillTop, x + w, pillTop + pillH, u, false);
            Btn(l, x, x + bw);
            Arrow(x + bw / 2, false, dimL ? 0.35f : 1);
            Label(font, list, label, x + w / 2, pillTop, pillH, tx, c, 1);
            Btn(r, x + w - bw, x + w);
            Arrow(x + w - bw / 2, true, dimR ? 0.35f : 1);
            x += w + g;
        }

        int here = DirHere;
        Group(DirButton.KeyPrev, DirButton.KeyNext, keyW, keyText, near >= 0 ? HudWhite : HudPale,
            !_dirKeys.Any(q => q.Step < here - 5), !_dirKeys.Any(q => q.Step > here + 5));
        Simple(DirButton.Add, addW, near >= 0 ? "SET KEY" : "ADD KEY", HudOrange, false, (KeyboardHints ? "K" : null));
        Simple(DirButton.Delete, delW, "DELETE", near >= 0 ? HudOrange : HudPale, false, null);
        Simple(DirButton.LookAt, lookW, lookText, look >= 0 ? HudWhite : HudOrange, look >= 0, null);
        Group(DirButton.LensWide, DirButton.LensNarrow, lensW, "LENS " + lensText, HudPale, fov >= ReplayDirector.MaxFov, fov <= ReplayDirector.MinFov);
        Simple(DirButton.Speed, speedW, speedText, sp == 1 ? HudOrange : HudWhite, sp != 1, null);
        Group(DirButton.KillPrev, DirButton.KillNext, killW, "KILL", HudOrange, false, false);
        Simple(DirButton.Watch, watchW, watchText, _replayCam == ReplayCamKind.Director ? HudWhite : HudOrange, _replayCam == ReplayCamKind.Director, null);
        Simple(DirButton.Save, saveW, "SAVE", HudOrange, false, null);
        if (exportShown) Simple(DirButton.Export, expW, "EXPORT", HudOrange, false, null);
        Simple(DirButton.Done, doneW, "DONE", HudOrange, false, (KeyboardHints ? "T" : null));
    }
}
