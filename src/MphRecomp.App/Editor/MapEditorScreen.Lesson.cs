using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using MphRecomp.Arenas.Editor;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// Q10 learning (docs/MAP_EDITOR.md section 10b): a first-run lesson in the editor (the steps of the map maker tutorial: fly,
// build, take away, an area, raise it, paint, a start point, a pickup, save, play), a "?" sheet of every key, and autosave
// snapshots of the map beside it, restored from FILE & PLAY as one undoable step.
public sealed partial class MapEditorScreen
{
    // ---- the lesson: each step is done by doing it while it is the step shown (owner 2026-11-26: painting before the
    // PAINT step skipped it); the panel shows the first one not done yet, or the one BACK / NEXT went to. lesson.txt beside the map marks it seen (closed, skipped or finished) ----

    sealed record LessonStep(string Title, string Text, string[] Events);

    static readonly LessonStep[] Lesson =
    {
        new("FLY AROUND", "W A S D fly, E / Q go up / down, hold Shift to go faster. Hold the right mouse button and move the mouse to look.", new[] { "fly" }),
        new("ADD BLOCKS", "Aim at a face and roll the mouse wheel up: each notch adds a block there.", new[] { "add blocks" }),
        new("TAKE BLOCKS AWAY", "Roll the wheel down on a face: each notch takes a block away. Ctrl+Z undoes anything.", new[] { "remove blocks" }),
        new("SELECT AN AREA", "Press F (the area tool), then drag over a floor with the left mouse button: the blue box is the area (the yellow outline is the face you aim at).", new[] { "area" }),
        new("RAISE IT", "With the area drawn, roll the wheel: the whole area grows up or sinks. Esc drops the area.", new[] { "area layers", "push area faces" }),
        new("PAINT", "Esc goes back to painting. Left click a face to paint it; . and , pick the texture (Shift: its group).", new[] { "paint", "paint the area" }),
        new("A START POINT", "Aim at a floor and press K: a hunter starts the match there, facing the way you look.", new[] { "place spawn", "place a start point" }),
        new("A PICKUP", "Aim at a floor and press B to put a pickup there; Shift+B picks its kind (ammo, health, weapons).", new[] { "place item" }),
        new("SAVE", "Ctrl+S saves the map. It autosaves a copy every 2 minutes too (FILE & PLAY > Autosaves).", new[] { "save" }),
        new("PLAY IT", "F5 plays the map from the floor you aim at (Shift+F5: with bots). Esc in the match comes back here.", new[] { "play" }),
    };

    const string LessonFile = "lesson.txt";
    readonly bool[] _lessonDone = new bool[Lesson.Length];
    int _lessonAt = -1;                                           // the step BACK / NEXT went to (-1 = the first not done)
    bool _lessonFinished;

    public bool LessonShown { get; private set; }
    public int LessonCount => Lesson.Length;
    public int LessonStepIndex => _lessonFinished ? Lesson.Length : _lessonAt >= 0 ? _lessonAt : FirstUndone();
    public bool LessonDone(int step) => step >= 0 && step < Lesson.Length && _lessonDone[step];
    public string LessonTitle => LessonStepIndex < Lesson.Length ? Lesson[LessonStepIndex].Title : "THAT'S THE LESSON";
    public string LessonText => LessonStepIndex < Lesson.Length
        ? Lesson[LessonStepIndex].Text + (LessonStepIndex == 0 && !_lessonDone[0] ? " Still to try: " + FlyLeft + "." : "")
        : "F1 opens the menu: every tool with its key. ? shows all the keys at once. F2 lists every object (click one: go there). OBJECTS > IMPORTED MESHES brings in Blender or Quake files (object names like spawn or pickup_missile become markers). KEYS > Lesson starts this again.";

    // FLY AROUND is done once every movement key has been used (owner 2026-11-26: a camera nudge ticked it "too fast"):
    // W A S D, up (E / Space), down (Q / C), Shift while flying, and the right mouse look; one bit each
    static readonly string[] FlyNames = { "W", "A", "S", "D", "E", "Q", "Shift", "right mouse look" };
    int _flyKeys;
    const int FlyAll = (1 << 8) - 1;

    string FlyLeft => string.Join(" ", FlyNames.Where((_, b) => (_flyKeys & (1 << b)) == 0));

    string LessonPath => Path.Combine(Path.GetDirectoryName(_mapPath) ?? "", LessonFile);
    // the editor's own choices for every map (the tool ring's tools, the wheel way round): MapEditorMenu.LoadPrefs
    public string PrefsPath => Path.Combine(Path.GetDirectoryName(_mapPath) ?? "", "editor_prefs.txt");

    int FirstUndone()
    {
        int i = Array.IndexOf(_lessonDone, false);
        return i < 0 ? Lesson.Length : i;
    }

    // on opening the editor: the lesson shows until it has been closed once
    void LessonOnOpen()
    {
        bool seen;
        try { seen = File.Exists(LessonPath); } catch (Exception) { seen = true; }
        if (!seen) LessonStart(false);
    }

    public void LessonStart(bool say = true)
    {
        Array.Clear(_lessonDone);
        (_lessonAt, _lessonFinished, LessonShown) = (-1, false, true);
        _flyKeys = 0;
        if (say) Say("the lesson: do each step (NEXT skips it, CLOSE ends it)");
    }

    public void LessonNext()
    {
        if (!LessonShown) return;
        int at = LessonStepIndex;
        if (at >= Lesson.Length) { LessonClose(); return; }
        _lessonAt = -1;
        int next = Array.IndexOf(_lessonDone, false, at + 1);
        if (next < 0) _lessonFinished = true;
        else _lessonAt = next;
    }

    public void LessonBack()
    {
        if (!LessonShown) return;
        int at = LessonStepIndex;
        if (at <= 0) return;
        (_lessonFinished, _lessonAt) = (false, at - 1);
    }

    public void LessonClose()
    {
        if (!LessonShown) return;
        LessonShown = false;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(LessonPath) ?? ".");
            File.WriteAllText(LessonPath, "the map maker lesson was closed; delete this file (or KEYS > Lesson) to see it again\n");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn("MapMaker", "lesson flag not written: " + ex.Message);
        }
        Say("lesson closed: KEYS > Lesson starts it again, ? shows every key", 5);
    }

    // an edit (its undo name), "save" or "play": ticks off the shown step if this is what it asks for
    void LessonEvent(string name)
    {
        if (!LessonShown || _lessonFinished) return;
        int s = LessonStepIndex;
        if (s >= Lesson.Length || _lessonDone[s] || Array.IndexOf(Lesson[s].Events, name) < 0) return;
        _lessonDone[s] = true;
        Log.Info("MapMaker", $"lesson step {s + 1} done: {Lesson[s].Title}");
        // the step stays shown, marked done, until NEXT (owner 2026-11-26: moving on by itself "changes too fast")
        _lessonAt = s;
        Say($"lesson: {Lesson[s].Title.ToLowerInvariant()} done (NEXT for the next step)", 4);
    }

    // each frame: the steps seen from the editor's state (the movement keys used, an area drawn)
    void LessonTick()
    {
        if (!LessonShown || _lessonFinished) return;
        if (!_lessonDone[0] && LessonStepIndex == 0)
        {
            EditorInput i = _in;
            bool moving = i.Forward || i.Back || i.Left || i.Right || i.Up || i.Down;
            bool[] used = { i.Forward, i.Left, i.Back, i.Right, i.Up, i.Down, i.Fast && moving, i.Looking };
            for (int b = 0; b < used.Length; b++) if (used[b]) _flyKeys |= 1 << b;
            if (_flyKeys == FlyAll) LessonEvent("fly");
        }
        if (!_lessonDone[3] && _hasArea && !_dragging) LessonEvent("area");
    }

    // ---- autosave: a snapshot of the map every 2 minutes while it has unsaved changes (and before PLAY), in the autosave
    // folder beside the map; the newest 10 are kept. It doesn't save the map itself (UNSAVED stays) ----

    const double AutosaveSeconds = 120;
    const int AutosaveKeep = 10;
    double _autosaveAt = AutosaveSeconds;
    long _autosavedState = -1;
    List<string> _autosaveFiles = new();
    DateTime _autosaveScan;
    int _autosaveIndex;

    string AutosaveFolder => Path.Combine(Path.GetDirectoryName(_mapPath) ?? "", "autosave");

    public bool Unsaved => _state != _savedState || _settingsDirty;

    // the state an autosave stands for: the undo state, plus a mark for settings changed since
    long AutosaveKey => ((long)_state << 1) | (_settingsDirty ? 1L : 0L);

    void AutosaveTick()
    {
        double now = _clock.Elapsed.TotalSeconds;
        if (now < _autosaveAt) return;
        _autosaveAt = now + AutosaveSeconds;
        if (Unsaved && AutosaveKey != _autosavedState) Autosave(false);
    }

    // writes a snapshot (say: report it in the status line); returns its file, or null
    public string? Autosave(bool say = true)
    {
        string path = "";
        try
        {
            // never over an older one (two in one second: a restore autosaves the map first): the next free second
            for (DateTime at = DateTime.Now; path.Length == 0 || File.Exists(path); at = at.AddSeconds(1))
            {
                path = Path.Combine(AutosaveFolder, Path.GetFileNameWithoutExtension(_mapPath) + "-"
                    + at.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + MapDocument.Extension);
            }
            _doc.CameraPosition = new[] { _cam.X, _cam.Y, _cam.Z };
            _doc.CameraYaw = _yaw;
            _doc.CameraPitch = _pitch;
            _doc.GridIndex = _gridIndex;
            _doc.Save(path);
            _autosavedState = AutosaveKey;
            _autosaveScan = default;
            List<string> all = AutosaveFiles();
            foreach (string old in all.Skip(AutosaveKeep))
            {
                try { File.Delete(old); } catch (IOException) { }
            }
            _autosaveScan = default;
            Log.Info("MapMaker", "autosaved: " + path);
            if (say) Say($"autosaved a copy ({AutosaveFolder}, newest {AutosaveKeep} kept)", 4);
            return path;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Log.Warn("MapMaker", "autosave failed: " + ex.Message);
            if (say) Say("autosave failed: " + ex.Message, 5);
            return null;
        }
    }

    // on opening a map: an autosave newer than its last save means it was left (or the game closed) with unsaved changes;
    // the map opens as last saved, so say where those changes are (owner 2026-11-26, walkthrough S2). Nothing is restored
    // by itself: FILE & PLAY > Autosaves picks one, Ctrl+Z takes it back
    void NoteNewerAutosave()
    {
        if (AutosaveFiles().FirstOrDefault() is not string newest || AutosaveTime(newest) is not DateTime at) return;
        DateTime saved = File.Exists(_mapPath) ? File.GetLastWriteTime(_mapPath) : DateTime.MinValue;
        if (at <= saved.AddSeconds(2)) return;   // (names are whole seconds, and two in one second take the next one)
        string when = at.Date == DateTime.Today ? at.ToString("HH:mm", CultureInfo.InvariantCulture) : at.ToString("d MMM HH:mm", CultureInfo.InvariantCulture);
        Log.Info("MapMaker", $"newer autosave than the save: {newest} (saved {saved:yyyy-MM-dd HH:mm:ss})");
        Say($"this is the map as last saved: unsaved changes from {when} are in an autosave (F1 > FILE & PLAY > Autosaves, the newest)", 10);
    }

    // this map's autosaves, newest first (looked up again at most once a second: the menu asks every frame)
    List<string> AutosaveFiles()
    {
        if ((DateTime.UtcNow - _autosaveScan).TotalSeconds < 1) return _autosaveFiles;
        _autosaveScan = DateTime.UtcNow;
        try
        {
            string prefix = Path.GetFileNameWithoutExtension(_mapPath) + "-";
            _autosaveFiles = Directory.Exists(AutosaveFolder)
                ? Directory.GetFiles(AutosaveFolder, prefix + "*" + MapDocument.Extension)
                    .Concat(Directory.GetFiles(AutosaveFolder, prefix + "*" + MapDocument.PublicExtension))   // made before E10a
                    .OrderByDescending(f => Path.GetFileNameWithoutExtension(f), StringComparer.OrdinalIgnoreCase).ToList()
                : new();
        }
        catch (IOException)
        {
            _autosaveFiles = new();
        }
        return _autosaveFiles;
    }

    static DateTime? AutosaveTime(string file)
    {
        string n = Path.GetFileNameWithoutExtension(file);
        return n.Length >= 15 && DateTime.TryParseExact(n[^15..], "yyyyMMdd-HHmmss", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime t) ? t : null;
    }

    static string AutosaveLabel(string file)
    {
        if (AutosaveTime(file) is not DateTime t) return Path.GetFileName(file);
        double min = (DateTime.Now - t).TotalMinutes;
        string ago = min < 1 ? "just now" : min < 60 ? $"{min:0} min ago" : min < 48 * 60 ? $"{min / 60:0} h ago" : $"{min / 1440:0} days ago";
        return (t.Date == DateTime.Today ? t.ToString("HH:mm", CultureInfo.InvariantCulture) : t.ToString("d MMM HH:mm", CultureInfo.InvariantCulture)) + $"  ({ago})";
    }

    List<string> AutosaveNames()
    {
        List<string> files = AutosaveFiles();
        return files.Count == 0 ? new List<string> { "none yet (one every 2 minutes while unsaved)" } : files.Select(AutosaveLabel).ToList();
    }

    // FILE & PLAY > Autosaves: the snapshot's blocks and objects in place of the map's, as one undo step (Ctrl+Z puts
    // the map back); the map's settings and the camera stay as they are. The map as it was is autosaved first.
    void RestoreAutosave(int index)
    {
        List<string> files = AutosaveFiles();
        if (index < 0 || index >= files.Count) return;
        _autosaveIndex = index;
        string file = files[index];
        MapDocument? loaded;
        try
        {
            loaded = MapDocument.Load(file);
        }
        catch (Exception ex)
        {
            Say($"can't read that autosave: {ex.Message}", 5);
            return;
        }
        if (loaded == null) return;
        if (Unsaved && AutosaveKey != _autosavedState) Autosave(false);
        string when = AutosaveTime(file) is DateTime t ? t.ToString("HH:mm", CultureInfo.InvariantCulture) : Path.GetFileName(file);
        (byte[]? before, long v) = BeginEdit(false);
        _world.Restore(loaded.World.Snapshot());
        _doc.Markers = loaded.Markers;
        _aim = null;
        if (_picked != null && !_doc.Markers.Contains(_picked)) (_picked, _pickedIndex) = (null, -1);
        _markerVersion++;
        EndEdit(before, v, false, $"restore the {when} autosave");
        _autosaveScan = default;
        Log.Info("MapMaker", "autosave restored: " + file);
        Say($"restored the {when} autosave (Ctrl+Z puts the map back; Ctrl+S keeps it)", 6);
    }

    // ---- the "?" sheet: every key, grouped as in docs/MAP_EDITOR.md section 6.4 ----

    public bool ShowHelp;

    // the sheet as shown: the F9 test pillars only in developer mode (owner 2026-11-26: a dev feature)
    public IEnumerable<(string Group, (string Keys, string What)[] Rows)> HelpRows =>
        HelpSheet.Select(g => (g.Group, g.Rows.Where(r => DevTools || r.Keys != "F9").ToArray()));

    public static readonly (string Group, (string Keys, string What)[] Rows)[] HelpSheet =
    {
        ("CAMERA AND PLAY", new[]
        {
            ("W A S D", "fly"), ("E / Q  (Space / C)", "up / down"), ("Shift", "fly faster"), ("hold right mouse", "look around"),
            ("Home", "look at the area / back to the start"), ("F5 / Shift+F5", "PLAY from where the mouse is aimed / with bots"),
            ("F6", "the mode PLAY uses"), ("F7", "check the map and find leaks (click a row: go there)"), ("F8", "show surfaces"), ("F2", "the object list (search it, click one: go there)"), ("F9", "test pillars (developer mode)"),
            ("F1 / Esc", "the menu / back to painting"), ("?", "this sheet"),
        }),
        ("MOUSE", new[]
        {
            ("left click", "the active tool (paint to start)"), ("wheel", "add / remove a block, or the whole selected area"),
            ("Shift+wheel", "make the block thicker / thinner on the aimed side, 1/8 at a time"), ("Ctrl+wheel", "angle the aimed corner, or a whole edge from the middle of a side (a floor area: a hill / dip)"),
            ("middle click / I", "pick up the face's texture (PAINT: find / replace)"), ("'", "a decal on the face"),
            ("Alt+arrows", "shift the face's texture"), ("Alt+. / Alt+,", "turn the face's texture"), ("Alt+Home", "texture back"),
            ("hold Z", "the tool ring (KEYS: pick its tools, swap the wheel)"),
        }),
        ("BLOCKS, SHAPES, PAINT", new[]
        {
            ("[ ]", "grid size"), ("Ctrl+] / Ctrl+[", "scale the selected area up / down"), ("F", "area tool (drag a box)"),
            ("R / Shift+R / Ctrl+R", "ramp / steepness / width"), ("L / Shift+L", "lava pit / size"), ("G / Shift+G", "window / size"),
            (", .  (Shift: group)", "texture"), ("= -", "tiling (Ctrl: the face)"), ("U V", "surface brush / paint it"),
            ("Y / Shift+Y", "shape / its kind"), ("Alt+wheel on a shape", "bend an edge"), ("H", "lava damage on / off"),
            ("PgUp / PgDn / End", "fall-death height (nothing picked)"),
            ("wheel on a free solid", "push the aimed face (picked: a click paints that face; BUILD > Slice / Carve with a solid)"),
            ("BUILD > Object snap", "what you place or drag lands on the grid size (on at first)"),
        }),
        ("EDIT", new[]
        {
            ("Ctrl+C / X / V", "copy / cut / paste (EDIT: where it lands)"), ("Ctrl+D", "duplicate (EDIT: how many copies, the gap)"), ("Del", "clear the area"),
            ("Ctrl+G", "save the copy as a prefab"), ("Ctrl+Shift+R / X", "turn / mirror the copy"),
            ("Ctrl+Shift+arrows", "stretch the area or copy"), ("Alt+wheel", "the area's 3D box"), ("drag a handle", "an area side / its 3D box top; a picked free solid's corner, edge, face (Alt: up / down, Shift: fine)"),
            ("arrows / PgUp / PgDn", "move the picked objects a grid cell from where they are (Shift: 1/8)"),
            ("Alt+R / Alt+X / Alt+Z", "turn / mirror in place"), ("Ctrl+Z / Ctrl+Y", "undo / redo"),
            ("Ctrl+H", "the undo list"), ("Ctrl+S", "save"),
        }),
        ("OBJECTS AND LIGHT", new[]
        {
            ("K", "start point"), ("B / Shift+B", "pickup / its kind"), ("J, T", "jump pad, teleporter"),
            ("M / Shift+M", "mode marker / kind"), ("N / Shift+N", "volume / kind"), ("O / Shift+O", "light / colour"),
            ("; / Shift+;", "room object / kind"), ("\\ / Shift+\\", "element / which one"), ("X", "delete the nearest object"), ("Shift+click", "pick more objects (Tab tool or the list)"),
            ("Ctrl+\\ / Ctrl+Shift+\\", "import a Blender / Quake file / which file (Tab a piece: re-import it, keeping your edits)"),
        }),
    };
}
