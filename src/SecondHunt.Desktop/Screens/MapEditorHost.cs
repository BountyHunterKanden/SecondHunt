using MphRecomp.App;
using MphRecomp.App.Platform;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.Desktop;
using OpenTK.Windowing.GraphicsLibraryFramework;

namespace SecondHunt.Desktop.Screens;

// MAP MAKER E0 (dev builds, --screen mapmaker): the keyboard and mouse straight from the window for the editor screen
// (DesktopInput only routes to the menus and the game). WASD + Space/C fly, Shift faster, right mouse held looks, the
// wheel pushes and pulls (Ctrl a corner, Shift the whole face), [ ] the grid, Home back to the start, Ctrl+S saves,
// left click (or P) paints the aimed face with the paint texture (Shift: the whole block), middle click (or I) picks the
// aimed face's texture, . and , step through the textures, Ctrl+Z undoes and Ctrl+Y (or Ctrl+Shift+Z) redoes (E2),
// F5 plays the map in Solo, Shift+F5 with bots (E3), and F5 in the game comes back. K places a start point, B a pickup
// (Shift+B the next kind), J a jump pad, T a teleporter, M a mode marker (Shift+M the next kind), X deletes the nearest
// one, F6 picks the mode F5 plays in (E4). Every one of those is also in the click menu top left (MapEditorMenu, drawn
// by MapEditorMenuView; F1 shows / hides it), and a left click in the world does the menu's click tool (painting first).
internal sealed class MapEditorHost
{
    readonly NativeWindow _w;
    public readonly MapEditorScreen Screen;
    public readonly MapEditorMenu Menu;
    public readonly MapEditorMenuView View;
    bool _looking;
    Keys? _nudgeKey;    // the nudge key held (Nudge.cs), and when it next repeats (Environment.TickCount64 ms)
    long _nudgeAt;
    float _worldX, _worldY;                  // the mouse's last spot off the menu (what the editor aims at)
    (float X, float Y)? _scriptAreaTo;       // a test script's area drag: where the aim goes on the next frame
    (bool Alt, bool Shift)? _scriptDragMods;  // B2: altdrag@ / finedrag@ hold Alt / Shift through the drag
    (float X, float Y, int Frames)? _scriptHold;   // hold@: a real click held some frames
    Queue<(float X, float Y)>? _scriptStroke;     // stroke@: a click dragged through points, one a frame, then let go
    (float X, float Y)? _scriptMouse;        // a test script's mouse for the menu (menu@ / hover@): the real one is ignored
    (float X, float Y)? _scriptRing;         // a test script's hold-Z ring: the mouse while it's held
    (float X, float Y)? _scriptAim;          // B3: aim@x;y holds the world aim there (a tool's preview in a screenshot)
    readonly List<(int Frame, string Action)> _script = new();
    int _frame;

    // --mmscript (testing): "frame:action,..." with add@x;y, remove@x;y, corner@x;y (out), dent@x;y (in), face@x;y
    // (out), facein@x;y (in), paint@x;y, paintblock@x;y, pick@x;y, texnext, texprev, catnext (Shift+.), tilebigger, tilesmaller, lava (H), save, undo, redo, status (logs the status line),
    // spawn@x;y (K), item@x;y (B), delmarker@x;y (X), play@x;y, pad@x;y (J), tele@x;y (T; then paint@x;y sets the spot), itemnext (Shift+B), mode@x;y (M), modenext (Shift+M), playmode (F6), play, playbots, back (in the game: to the editor),
    // publish, allowremix, remix, playpublic, playpublicbots (E10a: FILE & PLAY > PUBLISH), newmap (FILE & PLAY > New map)
    // the click menu: menu@x;y (a left click there, window pixels), hover@x;y (the mouse there), click@x;y (a left click in
    // the world: the click tool), tool=<label start> (picks a click tool, e.g. tool=Ramp), f1, esc
    // Q1: boxup / boxdown (Alt+wheel: the area's 3D box), turn / turnback (Alt+R / Alt+Shift+R), mirrorx / mirrorz (Alt+X /
    // Alt+Z), history (Ctrl+H: the undo list), history=N (jump to step N), ring@x;y (hold Z there: the tool ring),
    // ringto@x;y (the mouse moves there, ring held), ringup (Z let go: the pointed tool)
    // Q2: check (F7: the map check, logged), check=N (jump to problem N), name=<text> / author=<text> (types it in, as
    // MAP > Name does), set=Music=N / set=Players=N (index into the MAP pick lists); while typing (menu@ on Name):
    // the --script text:<chars> types, enter / backspace / esc
    // Q4: showsurf (F8: SHOW SURFACES), set=Surface=N (the V brush: N into its list; the grips are the last four)
    // Q5: shape / shape@x;y (Y: a shape of the picked kind), shapenext (Shift+Y), shape=type;x;y;z;w;h;d;yaw (bottom centre,
    // size, turn in degrees), spawn=x;y;z;yaw (a start point anywhere, for collision checks), panel@x1;y1;x2;y2 (drag a panel's rectangle, like area@), set=PanelThick=N; the wheel verbs
    // over a shape (add@ / remove@: its aimed face, face@ / facein@: all of it, corner@ / dent@: turn it), bend@x;y / unbend@x;y
    // (Alt+wheel: the aimed face's nearest edge out / in)
    // Q10: help (? : the key sheet; esc or menu@ anywhere closes it), lesson (start the lesson again), lessonnext /
    // lessonback / lessonclose (its buttons), autosave (FILE & PLAY > Autosave now), set=Autosave=N (restore autosave N,
    // newest first)
    // survey batch 2: outline (F2: the object list), outline=N / outlineshift=N (a click / Shift+click on object N's row),
    // outlinepage=1 / -1, search=<text> (typed into its search), shiftclick@x;y (Shift+click in the world: pick more),
    // set=Layer=N / set=Mirror=N, tool=<row> for the ruler, layers, mirror middle and overlays (then click@ for the ruler)
    // perf (logs the editor's outline pass: ms a frame, line count)
    // survey batch 3: credit=<line> (no commas), uncredit, credits (logs the list), reimport / reimport=<group>, reimportpicked,
    // reimportrestore (the toggle), startarena (OBJECTS > Start from this arena), markers (logs every marker + import record),
    // pickmarker=N (picks marker N, as markers numbers them)
    // brush tools B1: slice@x;y (a Slice a solid click there), set=SliceLine=N, set=ObjectSnap=N (0 on, 1 off), solidcheck (the B1
    // checks in a scratch project: logs "solidcheck: ..." lines, ending "all ok" or "N FAILED")
    // brush tools B3: carvecheck (the B3 checks in a scratch project: "carvecheck: ..." lines), carve@x;y / shiftcarve@x;y (the
    // Carve with a solid tool's click / Shift+click; tool=Carve with a solid first), carvepicked (the picked solid's panel row),
    // carveperf (the preview's ms a frame with the tool on vs off), aim@x;y (the world aim held there for screenshots of a
    // tool's preview; aim@off lets go); B4: blockcarvecheck (the editor side of cutting blocks: "blockcarvecheck: ..." lines)
    // brush tools B2: dragcheck (the B2 checks in a scratch project: "dragcheck: ..." lines), handles (logs the picked
    // solid's handles with their screen spots), solidperf (the handles' ms a frame), altdrag@x1;y1;x2;y2 / finedrag@... (area@'s drag with Alt / Shift held);
    // area@x1;y1;x2;y2 on a handle drags it
    public void SetScript(string spec)
    {
        foreach (string part in spec.Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            int colon = part.IndexOf(':');
            if (colon > 0 && int.TryParse(part[..colon], out int f)) _script.Add((f, part[(colon + 1)..]));
        }
    }

    // this frame's script action, if any (counted over every frame, the game's too)
    public string? Scripted()
    {
        _frame++;
        foreach ((int f, string action) in _script)
        {
            if (f == _frame) return action;
        }
        return null;
    }

    static readonly Keys[] NudgeKeys = { Keys.Left, Keys.Right, Keys.Up, Keys.Down, Keys.PageUp, Keys.PageDown };

    // this frame's nudge from the arrows / PgUp / PgDn: a press, or a held key's repeat; PgUp / PgDn only with a pick
    (int Across, int Along, int Up, bool Repeat) NudgeKeysNow(KeyboardState k, bool held, bool picked)
    {
        if (held)
        {
            _nudgeKey = null;
            return default;
        }
        long now = Environment.TickCount64;
        Keys? key = null;
        bool repeat = false;
        foreach (Keys n in NudgeKeys)
        {
            if (!k.IsKeyPressed(n) || (!picked && n is Keys.PageUp or Keys.PageDown)) continue;
            (key, _nudgeKey, _nudgeAt) = (n, n, now + 400);
            break;
        }
        if (key == null && _nudgeKey is Keys h)
        {
            if (!k.IsKeyDown(h) || !picked) _nudgeKey = null;
            else if (now >= _nudgeAt) (key, repeat, _nudgeAt) = (h, true, now + 70);
        }
        return key switch
        {
            Keys.Left => (-1, 0, 0, repeat),
            Keys.Right => (1, 0, 0, repeat),
            Keys.Up => (0, 1, 0, repeat),
            Keys.Down => (0, -1, 0, repeat),
            Keys.PageUp => (0, 0, 1, repeat),
            Keys.PageDown => (0, 0, -1, repeat),
            _ => default,
        };
    }

    // the mouse wheel's steps in the world: KEYS > Mouse wheel swapped turns them round (owner 2026-11-29)
    int WorldWheel(float steps) => (int)MathF.Round(steps) * (Menu.WheelSwapped ? -1 : 1);

    bool Scripted(string? action, MapEditorScreen.EditorInput input, out MapEditorScreen.EditorInput result)
    {
        result = input;
        if (action == null) return false;
        int at = action.IndexOf('@');
        if (at < 0)
        {
            if (action == "texnext") result.TextureStep = 1;
            else if (action == "texprev") result.TextureStep = -1;
            else if (action == "catnext") { result.TextureStep = 1; result.Shift = true; }
            else if (action == "tilebigger") result.TileStep = 1;
            else if (action == "tilesmaller") result.TileStep = -1;
            else if (action == "lava") result.LavaToggle = true;
            else if (action == "ramplonger") result.RampLength = 1;
            else if (action == "rampwider") result.RampWidth = 1;
            else if (action == "pitbigger") result.PitSize = 1;
            else if (action == "windowbigger") result.WindowSize = 1;
            else if (action == "save") result.Save = true;
            else if (action == "carvepicked") result.CarvePicked = true;   // B3: the picked solid's Carve the solids it touches
            else if (action == "undo") result.Undo = true;
            else if (action == "redo") result.Redo = true;
            else if (action == "itemnext") result.ItemStep = 1;
            else if (action == "modenext") result.ModeStep = 1;
            else if (action == "lightnext") result.LightStep = 1;
            else if (action == "volnext") result.VolumeStep = 1;
            else if (action == "volume") result.PlaceVolume = true;
            else if (action == "shapenext") result.ShapeStep = 1;
            else if (action == "object") result.PlaceObject = true;   // Q7: ; at the screen middle
            else if (action == "objnext") result.ObjectStep = 1;
            else if (action == "element") result.PlaceElement = true;   // Q9: \ at the screen middle
            else if (action == "elemnext") result.ElementStep = 1;
            else if (action == "mesh") result.PlaceMesh = true;   // E7a: Ctrl+\ at the screen middle
            else if (action == "meshnext") result.MeshStep = 1;
            else if (action == "convert") result.ConvertMesh = true;   // E8: the last import to blocks
            else if (action == "hillshape") result.HillShapeStep = 1;
            else if (action == "hillbigger") result.HillSizeStep = 1;
            else if (action == "shape") result.PlaceShape = true;
            else if (action == "decal") result.PlaceDecal = true;   // Q6: ' at the screen middle
            else if (action == "uvleft") result.UvNudgeU = -1;
            else if (action == "uvright") result.UvNudgeU = 1;
            else if (action == "uvup") result.UvNudgeV = 1;
            else if (action == "uvdown") result.UvNudgeV = -1;
            else if (action == "uvturn") result.UvTurn = 1;
            else if (action == "uvreset") result.UvReset = true;
            else if (action == "playmode") result.PlayModeStep = 1;
            else if (action == "surfnext") result.SurfStep = 1;
            else if (action == "showsurf") result.ShowSurf = true;
            else if (action == "killup") result.KillStep = 1;
            else if (action == "killdown") result.KillStep = -1;
            else if (action == "killauto") result.KillAuto = true;
            else if (action == "copy") result.Copy = true;
            else if (action == "cut") result.Cut = true;
            else if (action == "delete") result.DeleteBlocks = true;
            else if (action == "cliprotate") result.ClipRotate = true;
            else if (action == "clipmirror") result.ClipMirror = true;
            else if (action == "duplicate") result.Duplicate = true;
            else if (action == "stretchwider") result.StretchAcross = 1;
            else if (action == "stretchnarrower") result.StretchAcross = -1;
            else if (action == "stretchlonger") result.StretchAlong = 1;
            else if (action == "stretchshorter") result.StretchAlong = -1;
            else if (action == "stretchtaller") result.StretchUp = 1;
            else if (action == "stretchlower") result.StretchUp = -1;
            else if (action == "bigger") result.SizeStep = 1;
            else if (action == "smaller") result.SizeStep = -1;
            else if (action == "home") result.Home = true;
            else if (action == "boxup") result.BoxDepth = 1;
            else if (action == "boxdown") result.BoxDepth = -1;
            else if (action == "turn") result.TurnInPlace = 1;
            else if (action == "turnback") result.TurnInPlace = -1;
            else if (action == "mirrorx") result.MirrorInPlace = 1;
            else if (action == "mirrorz") result.MirrorInPlace = 2;
            return action is "play" or "playbots" or "playpublic" or "playpublicbots";
        }
        if (action[..at] == "aim" && !action.Contains(';')) return false;   // aim@off: no spot to move the mouse to
        string[] xy = action[(at + 1)..].Split(';');
        result.MouseX = float.Parse(xy[0], System.Globalization.CultureInfo.InvariantCulture);
        result.MouseY = float.Parse(xy[1], System.Globalization.CultureInfo.InvariantCulture);
        switch (action[..at])
        {
        case "add": result.Wheel = 1; break;
        case "wheelup": result.Wheel = WorldWheel(1); break;     // a real wheel step (KEYS > Mouse wheel turns it round)
        case "wheeldown": result.Wheel = WorldWheel(-1); break;
        case "remove": result.Wheel = -1; break;
        case "corner": result.Wheel = 1; result.Ctrl = true; break;
        case "dent": result.Wheel = -1; result.Ctrl = true; break;
        case "bend": result.BoxDepth = 1; result.Alt = true; break;
        case "unbend": result.BoxDepth = -1; result.Alt = true; break;
        case "hill": result.BoxDepth = 1; result.Alt = true; break;   // E8 hill brush (no area)
        case "sinkhill": result.BoxDepth = -1; result.Alt = true; break;
        case "face": result.Wheel = 1; result.Shift = true; break;
        case "facein": result.Wheel = -1; result.Shift = true; break;
        case "paint": result.Paint = true; break;
        case "paste": result.PasteBlocks = true; result.Ctrl = true; break;
        case "copyat": result.Copy = true; break;
        case "warp": result.Wheel = 1; result.Ctrl = true; break;
        case "sink": result.Wheel = -1; result.Ctrl = true; break;
        case "paintblock": result.Paint = true; result.Shift = true; break;
        case "pick": result.Eyedrop = true; break;
        case "findtex": result.FindTex = true; break;   // survey batch 1: PAINT > Find a texture, clicked there
        case "replacetex": result.ReplaceTex = true; break;   // PAINT > Replace a texture, clicked there
        case "ramp": result.Ramp = true; break;
        case "pit": result.LavaPit = true; break;
        case "window": result.Window = true; break;
        case "spawn": result.PlaceSpawn = true; break;
        case "item": result.PlaceItem = true; break;
        case "delmarker": result.DeleteMarker = true; break;
        case "pad": result.PlacePad = true; break;
        case "tele": result.PlaceTele = true; break;
        case "mode": result.PlaceMode = true; break;
        case "light": result.PlaceLight = true; break;
        case "volume": result.PlaceVolume = true; break;
        case "shape": result.PlaceShape = true; break;
        case "decal": result.PlaceDecal = true; break;
        case "object": result.PlaceObject = true; break;
        case "element": result.PlaceElement = true; break;
        case "mesh": result.PlaceMesh = true; break;
        case "uvleft": result.UvNudgeU = -1; break;
        case "uvright": result.UvNudgeU = 1; break;
        case "uvup": result.UvNudgeV = 1; break;
        case "uvdown": result.UvNudgeV = -1; break;
        case "uvturn": result.UvTurn = 1; break;
        case "uvreset": result.UvReset = true; break;
        case "surf": result.PaintSurf = true; break;
        case "surfblock": result.PaintSurf = true; result.Shift = true; break;
        case "facetilebigger": result.FaceTileStep = 1; result.Ctrl = true; break;
        case "facetilesmaller": result.FaceTileStep = -1; result.Ctrl = true; break;
        case "slice": result.SliceClick = true; break;   // B1: BUILD > Slice a solid's click (slice@x;y)
        case "carve": result.CarveClick = true; break;   // B3: BUILD > Carve with a solid's click (carve@x;y; the tool must be on: tool=Carve with a solid)
        case "shiftcarve": result.CarveClick = true; result.Shift = true; break;   // B3: its Shift+click (pick a solid to cut)
        }
        Log.Info("MapMaker", "script: " + action);
        return action[..at] is "play" or "playbots";   // play@x;y: play from that floor (or the first start point off a floor)
    }

    public MapEditorHost(NativeWindow w, MapEditorScreen screen)
    {
        _w = w;
        Screen = screen;
        Menu = new MapEditorMenu(screen);
        View = new MapEditorMenuView(Menu, screen);
    }

    // the last play request asked for bots (Shift+F5)
    public bool PlayBots { get; private set; }

    // once a frame while the editor is on top; true = F5 (play)
    public bool Poll(string? action = null)
    {
        KeyboardState k = _w.KeyboardState;
        MouseState m = _w.MouseState;
        if (action != null && (action.StartsWith("name=") || action.StartsWith("author=")))
        {
            int eq = action.IndexOf('=');
            Screen.StartTyping(action[..eq], keep: false);
            foreach (char c in action[(eq + 1)..]) Screen.TypeChar(c);
            Screen.TypeKey("enter");
            Log.Info("MapMaker", "script: " + action + " -> " + Screen.MapName + " / " + Screen.MapAuthor);
            action = null;
        }
        // survey batch 3: credit=<line> types a credit line (FILE & PLAY > PUBLISH > Add a credit line) and Enter
        if (action?.StartsWith("credit=") == true)
        {
            Screen.StartCredit();
            foreach (char c in action[7..]) Screen.TypeChar(c);
            Screen.TypeKey("enter");
            Log.Info("MapMaker", "script: " + action + " -> " + Screen.Status);
            action = null;
        }
        // uncredit / credits (list) / reimport[=group] / reimportpicked / reimportrestore / startarena / markers (a dump of every marker)
        if (action is "uncredit" or "credits" or "reimport" or "reimportpicked" or "reimportrestore" or "startarena" or "markers"
            || action?.StartsWith("reimport=") == true)
        {
            if (action == "uncredit") Screen.RemoveLastCredit();
            else if (action == "credits") Screen.ShowCredits();
            else if (action == "reimport") Screen.Reimport(null);
            else if (action.StartsWith("reimport=")) Screen.Reimport(action[9..]);
            else if (action == "reimportpicked") Screen.ReimportPicked();
            else if (action == "reimportrestore") Screen.ToggleReimportRestore();
            else if (action == "startarena") Screen.StartFromArena();
            else Screen.LogMarkers();
            Log.Info("MapMaker", "script: " + action + " -> " + Screen.Status);
            action = null;
        }
        if (action?.StartsWith("pickmarker=") == true && int.TryParse(action[11..], out int pickIndex))
        {
            Screen.PickMarkerAt(pickIndex);
            Log.Info("MapMaker", "script: " + action + " -> " + Screen.Status);
            action = null;
        }
        // saveprefab=name: Ctrl+G, the offered name rubbed out, the name typed and Enter (Q8)
        if (action?.StartsWith("saveprefab=") == true)
        {
            if (Screen.StartPrefabSave())
            {
                for (int n = 0; n < 48; n++) Screen.TypeKey("backspace");
                foreach (char c in action[11..]) Screen.TypeChar(c);
                Screen.TypeKey("enter");
            }
            Log.Info("MapMaker", "script: " + action);
            action = null;
        }
        // typing a name / author (MAP SETTINGS): the characters come through DesktopInput.OnText; the editor's keys wait
        if (Screen.Typing != null)
        {
            if (k.IsKeyPressed(Keys.Backspace) || action == "backspace") Screen.TypeKey("backspace");
            else if (k.IsKeyPressed(Keys.Enter) || k.IsKeyPressed(Keys.KeyPadEnter) || action == "enter") Screen.TypeKey("enter");
            else if (k.IsKeyPressed(Keys.Escape) || action == "esc") Screen.TypeKey("esc");
            if (m.IsButtonPressed(MouseButton.Left)) Screen.TypeKey("enter");   // a click elsewhere keeps what was typed
            Screen.Feed(new MapEditorScreen.EditorInput { MouseX = _worldX, MouseY = _worldY });
            return false;
        }
        if (k.IsKeyPressed(Keys.F7) || action == "check")
        {
            Screen.RunCheck();
            Log.Info("MapMaker", "check: " + Screen.CheckSummary + string.Concat(Screen.Problems.Select((p, i) => $"\n  {i}:{(p.Error ? "ERROR" : "warning")} {p.Text}" + (p.At is { } at ? $" at {at.X:0.##};{at.Y:0.##};{at.Z:0.##}" : ""))));
        }
        if (action?.StartsWith("check=") == true && int.TryParse(action[6..], out int problem))
        {
            Screen.JumpToProblem(problem);
            Log.Info("MapMaker", "script: " + action);
        }
        // Q10: the lesson's buttons and the autosave, for test scripts
        if (action is "lesson" or "lessonnext" or "lessonback" or "lessonclose" or "autosave")
        {
            if (action == "lesson") Screen.LessonStart();
            else if (action == "lessonnext") Screen.LessonNext();
            else if (action == "lessonback") Screen.LessonBack();
            else if (action == "lessonclose") Screen.LessonClose();
            else Screen.Autosave();
            Log.Info("MapMaker", "script: " + action);
        }
        // ? (the / key, Shift or not): the sheet of every key; while it's up the world waits, Esc or a click closes it
        if (k.IsKeyPressed(Keys.Slash) || action == "help")
        {
            Screen.ShowHelp = !Screen.ShowHelp;
            Log.Info("MapMaker", "help sheet: " + (Screen.ShowHelp ? "shown" : "hidden"));
        }
        if (Screen.ShowHelp)
        {
            View.Keys(false, k.IsKeyPressed(Keys.Escape) || action == "esc");
            string? at = action?.StartsWith("menu@") == true ? action[5..] : null;
            if (at != null)
            {
                string[] hxy = at.Split(';');
                View.Mouse(float.Parse(hxy[0], System.Globalization.CultureInfo.InvariantCulture), float.Parse(hxy[1], System.Globalization.CultureInfo.InvariantCulture), true);
            }
            else View.Mouse(m.Position.X, m.Position.Y, m.IsButtonPressed(MouseButton.Left) && _w.IsFocused);
            Screen.Feed(new MapEditorScreen.EditorInput { MouseX = _worldX, MouseY = _worldY });
            return false;
        }
        bool look = m.IsButtonDown(MouseButton.Right) && _w.IsFocused;
        if (look != _looking)
        {
            _looking = look;
            _w.CursorState = look ? CursorState.Grabbed : CursorState.Normal;
        }
        bool ctrl = k.IsKeyDown(Keys.LeftControl) || k.IsKeyDown(Keys.RightControl);
        bool shift = k.IsKeyDown(Keys.LeftShift) || k.IsKeyDown(Keys.RightShift);
        bool alt = k.IsKeyDown(Keys.LeftAlt) || k.IsKeyDown(Keys.RightAlt);
        // KEYS > Mouse wheel: swapped turns every wheel step in the world the other way (owner 2026-11-29)
        int wheel = WorldWheel(m.ScrollDelta.Y);
        var input = new MapEditorScreen.EditorInput
        {
            Forward = k.IsKeyDown(Keys.W), Back = k.IsKeyDown(Keys.S) && !ctrl,
            Left = k.IsKeyDown(Keys.A), Right = k.IsKeyDown(Keys.D) && !ctrl,
            Up = k.IsKeyDown(Keys.Space) || (k.IsKeyDown(Keys.E) && !ctrl), Down = (k.IsKeyDown(Keys.C) || k.IsKeyDown(Keys.Q)) && !ctrl,   // Q / E as in most editors
            Fast = shift, Ctrl = ctrl, Shift = shift, Alt = alt,
            Looking = look, LookDx = look ? m.Delta.X : 0, LookDy = look ? m.Delta.Y : 0,
            MouseX = m.Position.X, MouseY = m.Position.Y,
            Wheel = alt ? 0 : wheel,
            BoxDepth = alt ? wheel : 0,
            TurnInPlace = alt && k.IsKeyPressed(Keys.R) ? (shift ? -1 : 1) : 0,
            MirrorInPlace = alt && k.IsKeyPressed(Keys.X) ? 1 : alt && k.IsKeyPressed(Keys.Z) ? 2 : 0,
            GridStep = ctrl ? 0 : (k.IsKeyPressed(Keys.RightBracket) ? 1 : 0) - (k.IsKeyPressed(Keys.LeftBracket) ? 1 : 0),
            SizeStep = !ctrl ? 0 : (k.IsKeyPressed(Keys.RightBracket) ? 1 : 0) - (k.IsKeyPressed(Keys.LeftBracket) ? 1 : 0),
            Home = !alt && k.IsKeyPressed(Keys.Home),
            Save = ctrl && k.IsKeyPressed(Keys.S),
            Paint = k.IsKeyPressed(Keys.P),   // a left click: the click tool, below
            Eyedrop = m.IsButtonPressed(MouseButton.Middle) || k.IsKeyPressed(Keys.I),
            TextureStep = alt ? 0 : (k.IsKeyPressed(Keys.Period) ? 1 : 0) - (k.IsKeyPressed(Keys.Comma) ? 1 : 0),
            // Q6: ' sticks a decal; Alt+arrows / Alt+, . / Alt+Home nudge, turn and reset the aimed face's texture (Shift: 8 texels)
            PlaceDecal = !ctrl && !alt && k.IsKeyPressed(Keys.Apostrophe),
            UvNudgeU = alt && !ctrl ? ((k.IsKeyPressed(Keys.Right) ? 1 : 0) - (k.IsKeyPressed(Keys.Left) ? 1 : 0)) * (shift ? 8 : 1) : 0,
            UvNudgeV = alt && !ctrl ? ((k.IsKeyPressed(Keys.Up) ? 1 : 0) - (k.IsKeyPressed(Keys.Down) ? 1 : 0)) * (shift ? 8 : 1) : 0,
            UvTurn = alt && !ctrl ? (k.IsKeyPressed(Keys.Period) ? 1 : 0) - (k.IsKeyPressed(Keys.Comma) ? 1 : 0) : 0,
            UvReset = alt && !ctrl && k.IsKeyPressed(Keys.Home),
            TileStep = ctrl ? 0 : (k.IsKeyPressed(Keys.Equal) || k.IsKeyPressed(Keys.KeyPadAdd) ? 1 : 0) - (k.IsKeyPressed(Keys.Minus) || k.IsKeyPressed(Keys.KeyPadSubtract) ? 1 : 0),
            FaceTileStep = !ctrl ? 0 : (k.IsKeyPressed(Keys.Equal) || k.IsKeyPressed(Keys.KeyPadAdd) ? 1 : 0) - (k.IsKeyPressed(Keys.Minus) || k.IsKeyPressed(Keys.KeyPadSubtract) ? 1 : 0),
            LavaToggle = !ctrl && k.IsKeyPressed(Keys.H),
            Ramp = !ctrl && !shift && !alt && k.IsKeyPressed(Keys.R),
            RampLength = shift && !ctrl && !alt && k.IsKeyPressed(Keys.R) ? 1 : 0,
            RampWidth = ctrl && !shift && !alt && k.IsKeyPressed(Keys.R) ? 1 : 0,
            LavaPit = !ctrl && !shift && k.IsKeyPressed(Keys.L),
            PitSize = shift && !ctrl && k.IsKeyPressed(Keys.L) ? 1 : 0,
            Window = !ctrl && !shift && k.IsKeyPressed(Keys.G),
            WindowSize = shift && !ctrl && k.IsKeyPressed(Keys.G) ? 1 : 0,
            TestField = k.IsKeyPressed(Keys.F9) || action == "testfield",   // (script: testfield, as F9)
            Undo = ctrl && !shift && k.IsKeyPressed(Keys.Z),
            Redo = ctrl && (k.IsKeyPressed(Keys.Y) || (shift && k.IsKeyPressed(Keys.Z))),
            PlaceSpawn = !ctrl && k.IsKeyPressed(Keys.K),
            PlaceItem = !ctrl && !shift && k.IsKeyPressed(Keys.B),
            ItemStep = !ctrl && shift && k.IsKeyPressed(Keys.B) ? 1 : 0,
            DeleteMarker = !ctrl && !alt && k.IsKeyPressed(Keys.X),
            PlacePad = !ctrl && k.IsKeyPressed(Keys.J),
            PlaceTele = !ctrl && k.IsKeyPressed(Keys.T),
            PlaceMode = !ctrl && !shift && k.IsKeyPressed(Keys.M),
            ModeStep = !ctrl && shift && k.IsKeyPressed(Keys.M) ? 1 : 0,
            PlaceLight = !ctrl && !shift && k.IsKeyPressed(Keys.O),
            LightStep = !ctrl && shift && k.IsKeyPressed(Keys.O) ? 1 : 0,
            PlaceVolume = !ctrl && !shift && k.IsKeyPressed(Keys.N),
            PlaceShape = !ctrl && !shift && k.IsKeyPressed(Keys.Y),
            ShapeStep = !ctrl && shift && k.IsKeyPressed(Keys.Y) ? 1 : 0,
            // Q7: ; a room object of the chosen kind, Shift+; the next kind
            PlaceObject = !ctrl && !alt && !shift && k.IsKeyPressed(Keys.Semicolon),
            ObjectStep = !ctrl && !alt && shift && k.IsKeyPressed(Keys.Semicolon) ? 1 : 0,
            // Q9: \ a piece of a vanilla room, Shift+\ the next part
            PlaceElement = !ctrl && !alt && !shift && k.IsKeyPressed(Keys.Backslash),
            ElementStep = !ctrl && !alt && shift && k.IsKeyPressed(Keys.Backslash) ? 1 : 0,
            PlaceMesh = ctrl && !alt && !shift && k.IsKeyPressed(Keys.Backslash),
            MeshStep = ctrl && !alt && shift && k.IsKeyPressed(Keys.Backslash) ? 1 : 0,
            VolumeStep = !ctrl && shift && k.IsKeyPressed(Keys.N) ? 1 : 0,
            PlayModeStep = k.IsKeyPressed(Keys.F6) ? 1 : 0,
            SurfStep = !ctrl && k.IsKeyPressed(Keys.U) ? (shift ? -1 : 1) : 0,
            PaintSurf = !ctrl && k.IsKeyPressed(Keys.V),
            ShowSurf = k.IsKeyPressed(Keys.F8),
            // PgUp / PgDn: the fall-death height, unless objects are picked (then they nudge them up / down, below)
            KillStep = ctrl || Screen.HasPicked ? 0 : (k.IsKeyPressed(Keys.PageUp) ? 1 : 0) - (k.IsKeyPressed(Keys.PageDown) ? 1 : 0),
            KillAuto = k.IsKeyPressed(Keys.End),
            AreaHeld = m.IsButtonDown(MouseButton.Left) && _w.IsFocused && !look,
            Copy = ctrl && !shift && k.IsKeyPressed(Keys.C),
            SavePrefab = ctrl && !shift && k.IsKeyPressed(Keys.G),   // Q8
            Cut = ctrl && !shift && k.IsKeyPressed(Keys.X),
            PasteBlocks = ctrl && !shift && k.IsKeyPressed(Keys.V),
            DeleteBlocks = k.IsKeyPressed(Keys.Delete),
            ClipRotate = ctrl && shift && k.IsKeyPressed(Keys.R),
            ClipMirror = ctrl && shift && k.IsKeyPressed(Keys.X),
            Duplicate = ctrl && !shift && k.IsKeyPressed(Keys.D),
            StretchAcross = ctrl && shift ? (k.IsKeyPressed(Keys.Right) ? 1 : 0) - (k.IsKeyPressed(Keys.Left) ? 1 : 0) : 0,
            StretchAlong = ctrl && shift ? (k.IsKeyPressed(Keys.Up) ? 1 : 0) - (k.IsKeyPressed(Keys.Down) ? 1 : 0) : 0,
            StretchUp = ctrl && shift ? (k.IsKeyPressed(Keys.PageUp) ? 1 : 0) - (k.IsKeyPressed(Keys.PageDown) ? 1 : 0) : 0,
        };
        // the arrow-key nudge (MapEditorScreen.Nudge.cs): arrows / PgUp / PgDn without Ctrl or Alt (Alt+arrows: the face's
        // texture; Ctrl+Shift: stretch), Shift: 1/8 of a cell; a held key repeats after 0.4 s, 14 a second
        (input.NudgeAcross, input.NudgeAlong, input.NudgeUp, input.NudgeRepeat) = NudgeKeysNow(k, ctrl || alt, Screen.HasPicked);
        input.NudgeFine = shift;
        if (!ctrl && k.IsKeyPressed(Keys.F) && Menu.Find("Select an area (drag)") is MapEditorMenu.Item areaTool) Menu.Activate(areaTool);
        if (!ctrl && k.IsKeyPressed(Keys.Tab) && Menu.Find("Select / move") is MapEditorMenu.Item selTool) Menu.Activate(selTool);
        if ((ctrl && k.IsKeyPressed(Keys.H)) || action == "history") Screen.ShowHistory = !Screen.ShowHistory;
        // survey batch 2: F2 the object list; outline=i / outlineshift=i a click (Shift+click) on object i's row,
        // outlinepage=1 / -1 its pages, search=text the search typed, rulerclick@x;y a ruler click there
        if (k.IsKeyPressed(Keys.F2) || action == "outline") Screen.ToggleOutline();
        if (action?.StartsWith("outline=") == true && int.TryParse(action[8..], out int row)) Screen.OutlineClick(row, false);
        if (action?.StartsWith("outlineshift=") == true && int.TryParse(action[13..], out int srow)) Screen.OutlineClick(srow, true);
        if (action?.StartsWith("outlinepage=") == true && int.TryParse(action[12..], out int turn)) Screen.OutlineTurn(turn);
        if (action?.StartsWith("search=") == true)
        {
            Screen.ClearOutlineSearch();
            Screen.StartOutlineSearch();
            foreach (char c in action[7..]) Screen.TypeChar(c);
            Screen.TypeKey("enter");
        }
        if (action != null && (action.StartsWith("outline") || action.StartsWith("search="))) Log.Info("MapMaker", "script: " + action + " -> " + Screen.Status);
        View.Objects.Shift = shift;
        if (action?.StartsWith("history=") == true && int.TryParse(action[8..], out int step))
        {
            Screen.JumpHistory(step);
            Log.Info("MapMaker", "script: " + action);
        }
        // the menu first: F1 / Esc, then the mouse (over the menu the world gets neither the click nor the wheel)
        bool f1 = k.IsKeyPressed(Keys.F1) || action == "f1", esc = k.IsKeyPressed(Keys.Escape) || action == "esc";
        View.Keys(f1, esc);
        bool click = m.IsButtonPressed(MouseButton.Left) && _w.IsFocused, over = false;
        string? kind = action?.Split('@')[0];
        if (kind is "ring" or "ringto")
        {
            string[] xy = action!.Substring(action.IndexOf('@') + 1).Split(';');
            _scriptRing = (float.Parse(xy[0], System.Globalization.CultureInfo.InvariantCulture), float.Parse(xy[1], System.Globalization.CultureInfo.InvariantCulture));
            Log.Info("MapMaker", "script: " + action);
        }
        else if (action == "ringup")
        {
            _scriptRing = null;
            Log.Info("MapMaker", "script: ringup");
        }
        if (kind == "aim")   // B3 testing: the world aim stays at that spot until the next aim@ (aim@off lets go)
        {
            string[] xy = action!.Substring(action.IndexOf('@') + 1).Split(';');
            _scriptAim = xy.Length == 2 ? (float.Parse(xy[0], System.Globalization.CultureInfo.InvariantCulture), float.Parse(xy[1], System.Globalization.CultureInfo.InvariantCulture)) : null;
            Log.Info("MapMaker", "script: " + action);
        }
        if (kind is "menu" or "hover")
        {
            string[] xy = action!.Substring(action.IndexOf('@') + 1).Split(';');
            _scriptMouse = (float.Parse(xy[0], System.Globalization.CultureInfo.InvariantCulture), float.Parse(xy[1], System.Globalization.CultureInfo.InvariantCulture));
            Log.Info("MapMaker", "script: " + action);
        }
        // hold Z (no Ctrl / Alt): the tool ring round the mouse; let go (or click) on a tool to pick it; the world waits meanwhile
        bool ringHeld = _scriptRing != null || (k.IsKeyDown(Keys.Z) && !ctrl && !alt && _w.IsFocused && !look);
        (float rx, float ry) = _scriptRing ?? (input.MouseX, input.MouseY);
        bool ring = View.Ring.Update(ringHeld, rx, ry, _scriptRing == null && click);
        if (ring)
        {
            over = true;
            click = false;
        }
        else if (!look)
        {
            (float mx, float my) = _scriptMouse ?? (input.MouseX, input.MouseY);
            over = View.Mouse(mx, my, _scriptMouse != null ? kind == "menu" : click);
        }
        if (over && (_scriptMouse == null || ring))
        {
            input.MouseX = _worldX;
            input.MouseY = _worldY;
            // the lesson panel doesn't scroll: the wheel over it still works on the face aimed last (its outline stays)
            if (ring || !View.OverLesson) input.Wheel = 0;
        }
        else
        {
            if (_scriptAim is (float, float) held) (input.MouseX, input.MouseY) = held;
            _worldX = input.MouseX;
            _worldY = input.MouseY;
        }
        if (click && !over && !look) Menu.ToolClick(ref input);
        if (kind is "click" or "shiftclick")
        {
            string[] xy = action!.Substring(action.IndexOf('@') + 1).Split(';');
            input.MouseX = float.Parse(xy[0], System.Globalization.CultureInfo.InvariantCulture);
            input.MouseY = float.Parse(xy[1], System.Globalization.CultureInfo.InvariantCulture);
            if (kind == "shiftclick") input.Shift = true;   // survey batch 2: Shift+click picks more
            Menu.ToolClick(ref input);
            Log.Info("MapMaker", "script: " + action);
        }
        // area@x1;y1;x2;y2: press at the first point, drag to the second on the next frame, let go on the one after
        if (_scriptAreaTo is (float ax, float ay))
        {
            input.MouseX = ax;
            input.MouseY = ay;
            input.AreaHeld = true;
            _scriptAreaTo = null;
        }
        if (_scriptDragMods is (bool dAlt, bool dShift))
        {
            input.Alt |= dAlt;
            input.Shift |= dShift;
            if (_scriptAreaTo == null && kind is not ("altdrag" or "finedrag")) _scriptDragMods = null;
        }
        if (kind is "altdrag" or "finedrag")
        {
            // B2: altdrag@x1;y1;x2;y2 / finedrag@...: area@'s press-drag-let go with Alt / Shift held (a solid's handle:
            // up / down, 1/24 of the grid; Shift only from the drag frame on, as a press with Shift is Shift+click)
            float[] xy = Array.ConvertAll(action!.Substring(action.IndexOf('@') + 1).Split(';'), v => float.Parse(v, System.Globalization.CultureInfo.InvariantCulture));
            input.MouseX = xy[0];
            input.MouseY = xy[1];
            input.AreaPress = input.AreaHeld = true;
            _scriptAreaTo = (xy[2], xy[3]);
            _scriptDragMods = (kind == "altdrag", kind == "finedrag");
            input.Alt |= kind == "altdrag";
            Log.Info("MapMaker", "script: " + action);
        }
        // hold@x;y;n: a real left click there with the click tool (its press), the button held n frames, then let go
        if (kind == "hold")
        {
            float[] xy = Array.ConvertAll(action!.Substring(action.IndexOf('@') + 1).Split(';'), v => float.Parse(v, System.Globalization.CultureInfo.InvariantCulture));
            _scriptHold = (xy[0], xy[1], xy.Length > 2 ? (int)xy[2] : 6);
            input.MouseX = xy[0];
            input.MouseY = xy[1];
            input.AreaHeld = true;
            Menu.ToolClick(ref input);
            Log.Info("MapMaker", "script: " + action);
        }
        else if (_scriptHold is (float hx, float hy, int hn) && hn > 0)
        {
            input.MouseX = hx;
            input.MouseY = hy;
            input.AreaHeld = true;
            _scriptHold = hn > 1 ? (hx, hy, hn - 1) : null;
        }
        // stroke@x1;y1;x2;y2;...: a real click with the click tool at the first point, the button held while the mouse goes
        // through the others a frame each, let go on the frame after the last (the Lava pit tool dragged)
        if (kind == "stroke")
        {
            float[] xy = Array.ConvertAll(action!.Substring(action.IndexOf('@') + 1).Split(';'), v => float.Parse(v, System.Globalization.CultureInfo.InvariantCulture));
            _scriptStroke = new Queue<(float, float)>();
            for (int q = 2; q + 1 < xy.Length; q += 2) _scriptStroke.Enqueue((xy[q], xy[q + 1]));
            input.MouseX = xy[0];
            input.MouseY = xy[1];
            input.AreaHeld = true;
            Menu.ToolClick(ref input);
            Log.Info("MapMaker", "script: " + action);
        }
        else if (_scriptStroke != null)
        {
            if (_scriptStroke.Count > 0)
            {
                (input.MouseX, input.MouseY) = _scriptStroke.Dequeue();
                input.AreaHeld = true;
            }
            else _scriptStroke = null;
        }
        if (kind is "area" or "panel")
        {
            float[] xy = Array.ConvertAll(action!.Substring(action.IndexOf('@') + 1).Split(';'), v => float.Parse(v, System.Globalization.CultureInfo.InvariantCulture));
            input.MouseX = xy[0];
            input.MouseY = xy[1];
            input.AreaPress = input.AreaHeld = true;
            input.PanelPress = kind == "panel";
            _scriptAreaTo = (xy[2], xy[3]);
            Log.Info("MapMaker", "script: " + action);
        }
        if (action?.StartsWith("tool=") == true)
        {
            MapEditorMenu.Item? item = Menu.Find(action[5..]);
            if (item != null) Menu.Activate(item);
            Log.Info("MapMaker", "script: " + action + (item == null ? " (no such row)" : " -> " + item.Label));
        }
        // set=Setting=index: a menu pick list choice (set=RoomLight=3)
        // cam=x;y;z;yaw;pitch: the camera there (screenshots)
        if (action?.StartsWith("cam=") == true)
        {
            float[] c = Array.ConvertAll(action[4..].Split(';'), v => float.Parse(v, System.Globalization.CultureInfo.InvariantCulture));
            Screen.SetCamera(new OpenTK.Mathematics.Vector3(c[0], c[1], c[2]), c[3], c[4]);
            Log.Info("MapMaker", "script: " + action);
        }
        if (action?.StartsWith("set=") == true)
        {
            string[] parts = action.Split('=');
            if (parts.Length == 3 && Enum.TryParse(parts[1], out MapEditorScreen.Setting s) && int.TryParse(parts[2], out int index)) Screen.Choose(s, index);
            // set=<menu row>=index: one of the menu's own lists (set=Ring slot 13=40, set=Mouse wheel=1)
            else if (parts.Length == 3 && Menu.Find(parts[1]) is { Kind: MapEditorMenu.Kind.Choice } own && int.TryParse(parts[2], out int pick))
            {
                Menu.Choose(own, pick);
                Log.Info("MapMaker", $"script: {own.Label} -> {own.Value?.Invoke()}");
            }
            Log.Info("MapMaker", "script: " + action);
        }
        // volume=type;x;y;z;w;h;d: a volume of that type, bottom centre x y z, w x h x d (Q3; volume / volume@x;y place like N)
        if (action?.StartsWith("spawn=") == true)
        {
            float[] v = Array.ConvertAll(action[6..].Split(';'), t => float.Parse(t, System.Globalization.CultureInfo.InvariantCulture));
            Screen.AddStart(new OpenTK.Mathematics.Vector3(v[0], v[1], v[2]), v.Length > 3 ? v[3] : 0);
            Log.Info("MapMaker", "script: " + action);
        }
        if (action?.StartsWith("shape=") == true)
        {
            float[] v = Array.ConvertAll(action[6..].Split(';'), t => float.Parse(t, System.Globalization.CultureInfo.InvariantCulture));
            Screen.AddShape((int)v[0], new OpenTK.Mathematics.Vector3(v[1], v[2], v[3]), new OpenTK.Mathematics.Vector3(v[4], v[5], v[6]), v.Length > 7 ? v[7] : 0);
            Log.Info("MapMaker", "script: " + action);
        }
        // decalat=x;y;z;nx;ny;nz;w;h;tex: a decal at x y z facing n, w x h (h 0 = the picture's shape), tex as shown (Q6)
        if (action?.StartsWith("decalat=") == true)
        {
            float[] v = Array.ConvertAll(action[8..].Split(';'), t => float.Parse(t, System.Globalization.CultureInfo.InvariantCulture));
            Screen.AddDecal(new OpenTK.Mathematics.Vector3(v[0], v[1], v[2]), new OpenTK.Mathematics.Vector3(v[3], v[4], v[5]), v[6], v[7], (int)v[8]);
            Log.Info("MapMaker", "script: " + action);
        }
        // texdump=room;folder: a dev aid, every texture a room's materials use as PNGs (Q6, picking decals)
        if (action?.StartsWith("texdump=") == true)
        {
            string[] t = action[8..].Split(';');
            Log.Info("MapMaker", $"script: {action}: {MphRecomp.Arenas.Editor.TextureLibrary.DumpRoom(t[0], t[1])} textures");
        }
        // objectat=type;x;y;z;yawdeg: a room object there, picked; link=from;to: object from sends to object to;
        // prop=Label;dir: the picked object's panel row < (-1) / > (1) / pressed (0) (Q7)
        if (action?.StartsWith("objectat=") == true)
        {
            float[] v = Array.ConvertAll(action[9..].Split(';'), t => float.Parse(t, System.Globalization.CultureInfo.InvariantCulture));
            Screen.AddObject((int)v[0], new OpenTK.Mathematics.Vector3(v[1], v[2], v[3]), v.Length > 4 ? v[4] : 0);
            Log.Info("MapMaker", "script: " + action);
        }
        // elementat=Room|Part|x;y;z;yawdeg: a vanilla room's part as an element there (testing the element pieces)
        if (action?.StartsWith("elementat=") == true)
        {
            string[] t = action[10..].Split('|');
            float[] v = Array.ConvertAll(t[2].Split(';'), x => float.Parse(x, System.Globalization.CultureInfo.InvariantCulture));
            Screen.AddElementAt(t[0], t[1].Length == 0 ? null : t[1], new OpenTK.Mathematics.Vector3(v[0], v[1], v[2]), v.Length > 3 ? v[3] : 0);
            Log.Info("MapMaker", "script: " + action);
        }
        if (action?.StartsWith("link=") == true)
        {
            string[] t = action[5..].Split(';');
            Screen.LinkObjects(int.Parse(t[0]), int.Parse(t[1]));
            Log.Info("MapMaker", "script: " + action);
        }
        if (action?.StartsWith("prop=") == true)
        {
            int semi = action.LastIndexOf(';');
            Screen.PropByName(action[5..semi], int.Parse(action[(semi + 1)..]));
            Log.Info("MapMaker", "script: " + action);
        }
        if (action?.StartsWith("volume=") == true)
        {
            float[] v = Array.ConvertAll(action[7..].Split(';'), t => float.Parse(t, System.Globalization.CultureInfo.InvariantCulture));
            Screen.AddVolume((int)v[0], new OpenTK.Mathematics.Vector3(v[1], v[2], v[3]), new OpenTK.Mathematics.Vector3(v[4], v[5], v[6]));
            Log.Info("MapMaker", "script: " + action);
        }
        bool play = Scripted(kind is "menu" or "hover" or "click" or "area" or "panel" or "ring" or "ringto" or "altdrag" or "finedrag" or "hold" or "stroke" ? null : action, input, out input);
        if (action == "status") Log.Info("MapMaker", "status: " + Screen.Status);
        if (action == "solidcheck") foreach (string line in Screen.SolidCheck()) Log.Info("MapMaker", "solidcheck: " + line);   // B1 testing
        if (action == "dragcheck") foreach (string line in Screen.SolidDragCheck()) Log.Info("MapMaker", "dragcheck: " + line);   // B2 testing
        if (action == "carvecheck") foreach (string line in Screen.SolidCarveCheck()) Log.Info("MapMaker", "carvecheck: " + line);   // B3 testing
        if (action == "blockcarvecheck") foreach (string line in Screen.BlockCarveCheck()) Log.Info("MapMaker", "blockcarvecheck: " + line);   // B4 [44a67de5]
        if (action == "joincheck") foreach (string line in Screen.SolidJoinCheck()) Log.Info("MapMaker", "joincheck: " + line);   // merge solids back (JoinCheck.cs)
        if (action == "brushcheck") foreach (string line in Screen.BrushSolidCheck()) Log.Info("MapMaker", "brushcheck: " + line);   // Quake brushes as free solids (BrushCheck.cs)
        if (action?.StartsWith("brushreal=") == true) foreach (string line in Screen.BrushRealCheck(action[10..])) Log.Info("MapMaker", "brushreal: " + line);
        if (action == "elementguardcheck") foreach (string line in Screen.ElementGuardCheck()) Log.Info("MapMaker", "elementguardcheck: " + line);   // converted-element publish guard [927d4f94]
        if (action == "magnetcheck") foreach (string line in Screen.MagnetCheck()) Log.Info("MapMaker", "magnetcheck: " + line);   // neighbour magnet testing (Magnet.cs)
        if (action == "nudgecheck") foreach (string line in Screen.NudgeCheck()) Log.Info("MapMaker", "nudgecheck: " + line);   // the arrow-key nudge (Nudge.cs)
        if (action?.StartsWith("nudge=") == true)   // nudge=across;along;up[;fine]: as the arrows / PgUp / PgDn (Shift with ;fine)
        {
            string[] nd = action[6..].Split(';');
            Screen.ScriptNudge(int.Parse(nd[0]), int.Parse(nd[1]), int.Parse(nd[2]), nd.Length > 3 && nd[3] == "fine");
            Log.Info("MapMaker", "script: " + action + " -> " + Screen.Status);
        }
        if (action == "carveperf") Log.Info("MapMaker", Screen.CarvePerf());   // B3: the carve preview's cost
        if (action == "handles") foreach (string line in Screen.HandleList()) Log.Info("MapMaker", "handle: " + line);   // B2: the picked solid's handles
        if (action == "perf") Log.Info("MapMaker", "perf: " + Screen.PerfText);
        if (action == "solidperf") Log.Info("MapMaker", "solidperf: " + Screen.SolidPerfText);   // B2: the handles' cost   // survey batch 2: overlays ON / OFF
        if (action?.StartsWith("menushot=") == true)   // testing: every menu panel drawn at another window size (MapEditorMenuView.Shot)
        {
            string[] ms = action[9..].Split(';');
            View.Shot(ms[0], int.Parse(ms[1]), int.Parse(ms[2]), ms.Length > 3 ? int.Parse(ms[3]) : -1);
        }
        // E10a: FILE & PLAY > PUBLISH
        if (action == "publish") Screen.Publish();
        else if (action == "allowremix") Screen.ToggleAllowRemix();
        else if (action == "remix") Screen.OpenRemix();
        else if (action == "newmap") Screen.NewProject();
        Menu.ApplyPending(ref input);
        Screen.Feed(input);
        bool f5 = k.IsKeyPressed(Keys.F5);
        int menuPlay = Menu.TakePlay();
        if (play || f5 || menuPlay > 0)
        {
            PlayBots = action?.StartsWith("playbots") == true || action == "playpublicbots" || (f5 && shift) || menuPlay is 2 or 4;
            Screen.PlayPublicNext = action is "playpublic" or "playpublicbots" || menuPlay is 3 or 4;
        }
        return play || f5 || menuPlay > 0;
    }

    public void Release()
    {
        _looking = false;
        _w.CursorState = CursorState.Normal;
    }
}
