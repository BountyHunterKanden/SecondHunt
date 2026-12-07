namespace MphRecomp.App;

// MAP MAKER click menu: every editor function in categories, each with its key, so nothing has to be learned first.
// Platform-neutral: the platform shell draws it and hit-tests it (Desktop: MapEditorMenuView) and calls Activate /
// Choose; the host runs the queued actions and the click tool into the next frame's EditorInput.
//   Action  runs once on the next frame (save, undo, lava damage ...)
//   Tool    becomes what a left click in the world does (add block, ramp, pickup ...)
//   Choice  opens a pick list of a MapEditorScreen.Setting (grid size, texture ...)
//   Info    a key reminder only (flying, looking)
//   Header  a small group title inside a category
public sealed class MapEditorMenu
{
    public delegate void InputEdit(ref MapEditorScreen.EditorInput i);
    public enum Kind { Action, Tool, Choice, Info, Header }

    public sealed class Item
    {
        public required string Label;
        public string Key = "";
        public Kind Kind;
        public InputEdit? Edit;                      // Action / Tool: what it does to the input
        public Action? Run;                          // Action: something the host does instead (play)
        public MapEditorScreen.Setting Setting;      // Choice
        public Func<string>? Value;                  // shown after the label (the current state)
        public Func<bool>? Enabled;                  // greyed out when false (no textures imported)
        public Func<IReadOnlyList<string>>? Options; // a Choice of the menu's own (the tool ring's slots, the wheel): its list,
        public Func<int>? Current;                   // which one is chosen,
        public Action<int>? Pick;                    // and choosing one (instead of a MapEditorScreen.Setting)
        public bool IsEnabled => Enabled?.Invoke() ?? true;
    }

    public sealed record Category(string Name, IReadOnlyList<Item> Items);

    readonly MapEditorScreen _screen;
    readonly List<InputEdit> _pending = new();
    int _play;                                       // 1 = play, 2 = play with bots, 3/4 = the public copy (with bots)

    public IReadOnlyList<Category> Categories { get; }
    public Item Tool { get; private set; }
    readonly Item _paintTool;

    public MapEditorMenu(MapEditorScreen screen)
    {
        _screen = screen;
        Func<bool> tex = () => _screen.HasTextures;

        Item Act(string label, string key, InputEdit edit, Func<string>? value = null, Func<bool>? enabled = null) =>
            new() { Label = label, Key = key, Kind = Kind.Action, Edit = edit, Value = value, Enabled = enabled };
        Item Tl(string label, string key, InputEdit edit, Func<string>? value = null, Func<bool>? enabled = null) =>
            new() { Label = label, Key = key, Kind = Kind.Tool, Edit = edit, Value = value, Enabled = enabled };
        Item Ch(string label, string key, MapEditorScreen.Setting s, Func<bool>? enabled = null) =>
            new() { Label = label, Key = key, Kind = Kind.Choice, Setting = s, Value = () => ChosenName(s), Enabled = enabled };
        Item Info(string label, string key) => new() { Label = label, Key = key, Kind = Kind.Info };
        Item Head(string label, Func<string>? value = null) => new() { Label = label, Kind = Kind.Header, Value = value };
        // a tool ring slot: any click tool, or (empty) to leave it out of the ring
        Item Slot(int n) => new()
        {
            Label = $"Ring slot {n + 1}", Kind = Kind.Choice, Options = () => SlotNames, Current = () => SlotIndex(n),
            Pick = k => SetSlot(n, k), Value = () => _ring[n] is Item t ? RingName(t) : "(empty)",
        };
        Item Mode(MphRead.GameMode m) => new() { Label = m.ToString(), Kind = Kind.Action, Run = () => _screen.ToggleMode(m), Value = () => _screen.ModeLabel(m) };
        // a budget line: its name, used / limit (the view greys nothing; "OVER" / "near" mark the ones to watch)
        Item Budget(int k) => new()
        {
            Label = _screen.Budget()[k].Name, Kind = Kind.Info,
            Value = () => _screen.Budget() is var b && k < b.Count ? b[k].Value + (b[k].Over ? "  OVER" : b[k].Near ? "  near" : "") : "",
        };

        _paintTool = Tl("Paint the face", "click / P", (ref MapEditorScreen.EditorInput i) => { if (!i.Ctrl) i.Paint = true; },
            () => ChosenName(MapEditorScreen.Setting.Texture));
        Tool = _paintTool;

        Categories = new Category[]
        {
            // Q2 MAP SETTINGS (docs/MAP_EDITOR.md 10b): the map's own settings, its budget and the check before PLAY
            new("MAP", new[]   // the bar is full: the short name
            {
                new Item { Label = "Name", Key = "click + type", Kind = Kind.Action, Run = () => _screen.StartTyping("name"), Value = () => _screen.TypedValue("name") },
                new Item { Label = "Author", Key = "click + type", Kind = Kind.Action, Run = () => _screen.StartTyping("author"), Value = () => _screen.TypedValue("author") },
                Ch("Hunters", "", MapEditorScreen.Setting.Players),
                Ch("Music", "", MapEditorScreen.Setting.Music),
                Head("MODES (click to switch)"),
                Mode(MphRead.GameMode.Battle), Mode(MphRead.GameMode.Capture), Mode(MphRead.GameMode.Bounty),
                Mode(MphRead.GameMode.Nodes), Mode(MphRead.GameMode.Defender),
                new Item { Label = "Modes automatic", Key = "", Kind = Kind.Action, Run = () => _screen.AutoModes(), Value = () => _screen.ModesAuto ? "on" : "off" },
                Head("LOOK"),
                Ch("Sky", "", MapEditorScreen.Setting.Sky),
                Ch("Room light", "", MapEditorScreen.Setting.RoomLight),
                Ch("Sun", "", MapEditorScreen.Setting.Sun),
                Head("FALL DEATH", () => _screen.FallDeath),
                Act("Higher", "PgUp", (ref MapEditorScreen.EditorInput i) => i.KillStep = 1),
                Act("Lower", "PgDn", (ref MapEditorScreen.EditorInput i) => i.KillStep = -1),
                Act("Automatic", "End", (ref MapEditorScreen.EditorInput i) => i.KillAuto = true),
                Head("BUDGET (used / limit)"),
                Budget(0), Budget(1), Budget(2), Budget(3), Budget(4), Budget(5), Budget(6), Budget(7),
                Head("CHECK"),
                new Item { Label = "Check the map", Key = "F7", Kind = Kind.Action, Run = () => _screen.RunCheck(), Value = () => _screen.CheckSummary },
            }),
            new("FILE & PLAY", new[]
            {
                Act("Save", "Ctrl+S", (ref MapEditorScreen.EditorInput i) => i.Save = true),
                Act("Undo", "Ctrl+Z", (ref MapEditorScreen.EditorInput i) => i.Undo = true),
                Act("Redo", "Ctrl+Y", (ref MapEditorScreen.EditorInput i) => i.Redo = true),
                new Item { Label = "Undo list (click a step to jump back)", Key = "Ctrl+H", Kind = Kind.Action, Run = () => _screen.ShowHistory = !_screen.ShowHistory, Value = () => _screen.ShowHistory ? "shown" : "hidden" },
                Head("AUTOSAVE (a copy every 2 minutes while unsaved, and before PLAY)"),
                Ch("Autosaves (pick one: it replaces the map, Ctrl+Z undoes)", "", MapEditorScreen.Setting.Autosave),
                new Item { Label = "Autosave now", Kind = Kind.Action, Run = () => _screen.Autosave() },
                Head("PLAY"),
                new Item { Label = "Play the map", Key = "F5", Kind = Kind.Action, Run = () => _play = 1 },
                new Item { Label = "Play with bots", Key = "Shift+F5", Kind = Kind.Action, Run = () => _play = 2 },
                Ch("Game mode", "F6", MapEditorScreen.Setting.PlayMode),
                Head("PUBLISH (the public copy: optimized, signed, plays without the blocks)"),
                new Item { Label = "Publish the map", Kind = Kind.Action, Run = () => _screen.Publish(), Value = () => _screen.PublishSummary },
                new Item { Label = "Play the public copy", Kind = Kind.Action, Run = () => _play = 3 },
                new Item { Label = "Upload to the map list (online)", Kind = Kind.Action, Run = () => _screen.UploadToList(), Value = () => _screen.UploadSummary, Enabled = () => MphRecomp.Arenas.Editor.MapShare.On }, // (9.3 L1: MapEditorScreen.Upload.cs)
                new Item { Label = "Play the public copy with bots", Kind = Kind.Action, Run = () => _play = 4 },
                // 9.2: the statements a map with imports needs before PUBLISH (A) and before Allow remix (C)
                new Item { Label = "Imports: I made it or have permission", Kind = Kind.Action, Run = () => _screen.ToggleRights(), Value = () => _screen.RightsValue, Enabled = () => _screen.HasImports },
                new Item { Label = "Imports: source / permission", Key = "click + type", Kind = Kind.Action, Run = () => _screen.StartRightsSource(), Value = () => _screen.RightsSourceValue, Enabled = () => _screen.HasImports },
                new Item { Label = "Imports: their licence allows remix", Kind = Kind.Action, Run = () => _screen.ToggleRemixRights(), Value = () => _screen.RemixRightsValue, Enabled = () => _screen.HasImports },
                new Item { Label = "Allow remix (the copy carries the project)", Kind = Kind.Action, Run = () => _screen.ToggleAllowRemix(), Value = () => _screen.AllowRemix ? "on" : "off" },
                new Item { Label = "Open a remix of the public copy", Kind = Kind.Action, Run = () => _screen.OpenRemix() },
                // survey batch 3: credits the public copy carries (your lines, then the imported files and game rooms)
                new Item { Label = "Credits on the public copy (click: list them)", Kind = Kind.Action, Run = () => _screen.ShowCredits(), Value = () => _screen.CreditSummary },
                new Item { Label = "Add a credit line", Key = "click + type", Kind = Kind.Action, Run = () => _screen.StartCredit(), Value = () => _screen.CreditTypedValue },
                new Item { Label = "Remove your last credit line", Kind = Kind.Action, Run = () => _screen.RemoveLastCredit(), Value = () => _screen.LastCredit, Enabled = () => _screen.OwnCredits > 0 },
                new Item { Label = "New map (this one is saved first)", Kind = Kind.Action, Run = () => _screen.NewProject() },
                Ch("Projects (pick one: this one is saved first)", "", MapEditorScreen.Setting.Project),
                Head("CAMERA"),
                Act("Look at the area / camera to the start", "Home", (ref MapEditorScreen.EditorInput i) => i.Home = true),
                // (Wave 1b, owner 2026-11-23: the map maker opens from MULTIPLAYER > MAP MAKER) unsaved changes: a second
                // click leaves, and an autosave keeps them
                Head("LEAVE"),
                new Item { Label = "Back to the menus", Kind = Kind.Action, Run = LeaveClicked, Value = () => _leaveArmed && _screen.Unsaved ? "UNSAVED: click again to leave (an autosave keeps it)" : "" },
            }),
            new("EDIT", new[]
            {
                Head("THE AREA (F), PICKED OBJECT OR AIMED BLOCK"),
                Act("Copy", "Ctrl+C", (ref MapEditorScreen.EditorInput i) => i.Copy = true),
                Act("Cut", "Ctrl+X", (ref MapEditorScreen.EditorInput i) => i.Cut = true),
                Act("Duplicate (stacks a copy on it)", "Ctrl+D", (ref MapEditorScreen.EditorInput i) => i.Duplicate = true),
                Ch("Duplicate copies (one Ctrl+D makes a row)", "", MapEditorScreen.Setting.DupCount),
                Ch("Duplicate gap", "", MapEditorScreen.Setting.DupGap),
                Act("Delete", "Del", (ref MapEditorScreen.EditorInput i) => i.DeleteBlocks = true),
                // survey batch 2: the objects in the area's box become the picked ones (Shift+click picks more)
                new Item { Label = "Pick the objects in the area (Shift+click an object: pick more)", Kind = Kind.Action, Run = () => _screen.PickInArea(), Enabled = () => _screen.CanPickInArea },
                // the arrow-key nudge (Nudge.cs): from where the picked objects are, no grid snap or magnet
                Head("MOVE THE PICKED OBJECTS A GRID CELL (Shift: 1/8)"),
                Act("Right / left (across the view)", "Right / Left", (ref MapEditorScreen.EditorInput i) => i.NudgeAcross = 1, enabled: () => _screen.HasPicked),
                Act("Away / nearer (along the view)", "Up / Down", (ref MapEditorScreen.EditorInput i) => i.NudgeAlong = 1, enabled: () => _screen.HasPicked),
                Act("Up / down", "PgUp / PgDn", (ref MapEditorScreen.EditorInput i) => i.NudgeUp = 1, enabled: () => _screen.HasPicked),
                Head("IN PLACE (the area's 3D box, else the aimed block)"),
                Act("Box deeper (a 3D box on the area)", "Alt+wheel up", (ref MapEditorScreen.EditorInput i) => i.BoxDepth = 1, () => _screen.AreaDepthText, () => _screen.HasArea),
                Act("Box shallower", "Alt+wheel down", (ref MapEditorScreen.EditorInput i) => i.BoxDepth = -1, enabled: () => _screen.HasArea),
                Act("Turn a quarter turn in place", "Alt+R", (ref MapEditorScreen.EditorInput i) => i.TurnInPlace = 1),
                Act("Turn the other way", "Alt+Shift+R", (ref MapEditorScreen.EditorInput i) => i.TurnInPlace = -1),
                Act("Mirror across X", "Alt+X", (ref MapEditorScreen.EditorInput i) => i.MirrorInPlace = 1),
                Act("Mirror across Z", "Alt+Z", (ref MapEditorScreen.EditorInput i) => i.MirrorInPlace = 2),
                // survey batch 2: every block edit copied over as it is made (pink lines: the middle)
                Head("MIRROR WHILE BUILDING (each block edit copied to the other side)"),
                Ch("Mirror", "", MapEditorScreen.Setting.Mirror),
                new Item { Label = "Mirror middle here (the aimed block)", Kind = Kind.Action, Run = () => _screen.MirrorMidHere(), Value = () => _screen.MirrorMidText },
                new Item { Label = "Mirror middle back to the world's middle", Kind = Kind.Action, Run = () => _screen.MirrorMidReset() },
                Head("PASTE (hold Ctrl: a yellow box shows where)"),
                Tl("Paste against the clicked face", "Ctrl+V", (ref MapEditorScreen.EditorInput i) => i.PasteBlocks = true, enabled: () => _screen.HasClip),
                new Item { Label = "Paste lands", Kind = Kind.Action, Run = () => _screen.TogglePasteLevel(), Value = () => _screen.PasteLandsText },
                Act("Turn the copy a quarter turn", "Ctrl+Shift+R", (ref MapEditorScreen.EditorInput i) => i.ClipRotate = true, enabled: () => _screen.HasClip),
                Act("Mirror the copy", "Ctrl+Shift+X", (ref MapEditorScreen.EditorInput i) => i.ClipMirror = true, enabled: () => _screen.HasClip),
                Head("PREFABS (picking one puts it on the copy: Ctrl+V pastes it)"),
                Ch("Prefab (kit pieces, then saved ones)", "", MapEditorScreen.Setting.Prefab),
                Act("Save the copy as a prefab", "Ctrl+G", (ref MapEditorScreen.EditorInput i) => i.SavePrefab = true),
                Head("SCALE (the selected area round its middle, else a picked light's reach, else the paste)"),
                Act("Scale up", "Ctrl+]", (ref MapEditorScreen.EditorInput i) => i.SizeStep = 1),
                Act("Scale down", "Ctrl+[", (ref MapEditorScreen.EditorInput i) => i.SizeStep = -1),
                Head("STRETCH (the area's blocks in place; no area: the copy)"),
                Act("Wider (across the view)", "Ctrl+Shift+Right", (ref MapEditorScreen.EditorInput i) => i.StretchAcross = 1, enabled: () => _screen.CanStretch),
                Act("Narrower again", "Ctrl+Shift+Left", (ref MapEditorScreen.EditorInput i) => i.StretchAcross = -1, enabled: () => _screen.CanStretch),
                Act("Longer (along the view)", "Ctrl+Shift+Up", (ref MapEditorScreen.EditorInput i) => i.StretchAlong = 1, enabled: () => _screen.CanStretch),
                Act("Shorter again", "Ctrl+Shift+Down", (ref MapEditorScreen.EditorInput i) => i.StretchAlong = -1, enabled: () => _screen.CanStretch),
                Act("Taller", "Ctrl+Shift+PgUp", (ref MapEditorScreen.EditorInput i) => i.StretchUp = 1, enabled: () => _screen.CanStretch),
                Act("Lower again", "Ctrl+Shift+PgDn", (ref MapEditorScreen.EditorInput i) => i.StretchUp = -1, enabled: () => _screen.CanStretch),
                Head("HILL OR DIP (a floor area)"),
                Tl("Raise the area into a hill", "Ctrl+wheel up", (ref MapEditorScreen.EditorInput i) => { i.Wheel = 1; i.Ctrl = true; }),
                Tl("Sink the area into a dip", "Ctrl+wheel down", (ref MapEditorScreen.EditorInput i) => { i.Wheel = -1; i.Ctrl = true; }),
                // E8: the heightfield brush, no area needed
                Tl("Raise the ground (hill brush, no area)", "Alt+wheel up", (ref MapEditorScreen.EditorInput i) => { i.BoxDepth = 1; i.Alt = true; }),
                Tl("Sink the ground (hill brush, no area)", "Alt+wheel down", (ref MapEditorScreen.EditorInput i) => { i.BoxDepth = -1; i.Alt = true; }),
                Ch("Hill brush shape", "", MapEditorScreen.Setting.HillShape),
                Ch("Hill brush size", "", MapEditorScreen.Setting.HillSize),
            }),
            new("BUILD", new[]
            {
                Head("CLICK TOOLS"),
                Tl("Add a block", "wheel up", (ref MapEditorScreen.EditorInput i) => i.Wheel = 1),
                Tl("Remove a block", "wheel down", (ref MapEditorScreen.EditorInput i) => i.Wheel = -1),
                Tl("Block thicker on the aimed side (1/8)", "Shift+wheel up", (ref MapEditorScreen.EditorInput i) => { i.Wheel = 1; i.Shift = true; }),
                Tl("Block thinner on the aimed side (1/8)", "Shift+wheel down", (ref MapEditorScreen.EditorInput i) => { i.Wheel = -1; i.Shift = true; }),
                Tl("Angle a corner / edge out", "Ctrl+wheel up", (ref MapEditorScreen.EditorInput i) => { i.Wheel = 1; i.Ctrl = true; }),
                Tl("Angle a corner / edge in", "Ctrl+wheel down", (ref MapEditorScreen.EditorInput i) => { i.Wheel = -1; i.Ctrl = true; }),
                Tl("Ramp", "R", (ref MapEditorScreen.EditorInput i) => i.Ramp = true),
                // owner 2026-11-30: a click digs the square pit (as L does), a drag draws any shape (MapEditorScreen.PitDraw.cs)
                Tl("Lava pit", "L", (ref MapEditorScreen.EditorInput i) => i.PitDraw = true, () => "drag: any shape"),
                Tl("Window (glass)", "G", (ref MapEditorScreen.EditorInput i) => i.Window = true),
                // 2026-11-30: the "With an area: wheel raises / lowers it all" row is this row's value now, so BUILD keeps size-2 text
                // at 1920x1137 with the Window glass row (28 rows is all that fits); the status line shows the area's keys while one is picked
                Tl("Select an area (drag)", "F", (ref MapEditorScreen.EditorInput i) => i.AreaPress = true, () => "wheel: raise it"),
                Head("SHAPES"),
                Tl("Shape", "Y", (ref MapEditorScreen.EditorInput i) => i.PlaceShape = true, () => ChosenName(MapEditorScreen.Setting.ShapeType)),
                Ch("Shape kind", "Shift+Y", MapEditorScreen.Setting.ShapeType),
                // B3: one row for both (the Carve row made BUILD too tall for size-2 text at 1920x1137, as B1 found)
                Info("On a shape: wheel pushes / pulls the aimed face, Alt+wheel bends an edge", "Shift+wheel: all of it   Ctrl+wheel: turn it   click: its settings"),
                Tl("Slice a solid", "", (ref MapEditorScreen.EditorInput i) => i.SliceClick = true, () => ChosenName(MapEditorScreen.Setting.SliceLine)),
                Ch("Slice line", "", MapEditorScreen.Setting.SliceLine),
                Tl("Carve with a solid", "", (ref MapEditorScreen.EditorInput i) => i.CarveClick = true, () => "aim at the cutter"),   // B3
                // B1: the mid-air note is the row's value (an Info row of its own made BUILD too tall for size-2 text at 1920x1137)
                Tl("Panel (drag a rectangle)", "", (ref MapEditorScreen.EditorInput i) => { i.AreaPress = true; i.PanelPress = true; }, () => "in the air: over the last floor"),
                Head("SIZES"),
                Ch("Grid size", "[  ]", MapEditorScreen.Setting.Grid),
                Ch("Object snap", "", MapEditorScreen.Setting.ObjectSnap),
                Ch("Ramp steepness", "Shift+R", MapEditorScreen.Setting.RampLength),
                Ch("Ramp width", "Ctrl+R", MapEditorScreen.Setting.RampWidth),
                Ch("Lava pit size", "Shift+L", MapEditorScreen.Setting.PitSize),
                Ch("Window size", "Shift+G", MapEditorScreen.Setting.WindowSize),
                Ch("Window glass", "", MapEditorScreen.Setting.GlassThick),   // owner 2026-11-30: as thick as the wall by default
                Ch("Panel thickness", "", MapEditorScreen.Setting.PanelThick),
                Ch("Mid-air height", "", MapEditorScreen.Setting.PanelAir),
            }.Concat(_screen.DevTools   // the F9 test pillars: developer mode only (owner 2026-11-26: a dev feature)
                ? new[] { Head("TESTING (developer mode)"), Act("Add test pillars", "F9", (ref MapEditorScreen.EditorInput i) => i.TestField = true) }
                : Array.Empty<Item>()).ToArray()),
            new("PAINT", new[]
            {
                Head("CLICK TOOLS"),
                _paintTool,
                Tl("Paint the whole block", "Shift+click", (ref MapEditorScreen.EditorInput i) => { i.Paint = true; i.Shift = true; }, enabled: tex),
                Tl("Pick a texture from the map", "middle click / I", (ref MapEditorScreen.EditorInput i) => i.Eyedrop = true, enabled: tex),
                // survey batch 1: find / replace a texture across the map (with an area: inside its box)
                Head("FIND / REPLACE (with an area: only inside it)"),
                Tl("Find a texture (click a face: all like it light up)", "", (ref MapEditorScreen.EditorInput i) => i.FindTex = true, () => _screen.FindSummary, enabled: tex),
                new Item { Label = "Replace what was found with the paint texture", Kind = Kind.Action, Run = () => _screen.ReplaceFound(), Enabled = () => _screen.HasFind },
                Tl("Replace a texture (click a face: all like it get the paint)", "", (ref MapEditorScreen.EditorInput i) => i.ReplaceTex = true, enabled: tex),
                Head("TEXTURE"),
                Ch("Category", "Shift+,  Shift+.", MapEditorScreen.Setting.TextureCategory, tex),
                Ch("Texture", ",  .", MapEditorScreen.Setting.Texture, tex),
                Head("TILING"),
                Act("Paint texture tiles bigger", "=", (ref MapEditorScreen.EditorInput i) => i.TileStep = 1, enabled: tex),
                Act("Paint texture tiles smaller", "-", (ref MapEditorScreen.EditorInput i) => i.TileStep = -1, enabled: tex),
                Tl("This face tiles bigger", "Ctrl+=", (ref MapEditorScreen.EditorInput i) => { i.FaceTileStep = 1; i.Ctrl = true; i.Shift = false; }, enabled: tex),
                Tl("This face tiles smaller", "Ctrl+-", (ref MapEditorScreen.EditorInput i) => { i.FaceTileStep = -1; i.Ctrl = true; i.Shift = false; }, enabled: tex),
                Tl("This block tiles bigger", "Ctrl+Shift+=", (ref MapEditorScreen.EditorInput i) => { i.FaceTileStep = 1; i.Ctrl = true; i.Shift = true; }, enabled: tex),
                Tl("This block tiles smaller", "Ctrl+Shift+-", (ref MapEditorScreen.EditorInput i) => { i.FaceTileStep = -1; i.Ctrl = true; i.Shift = true; }, enabled: tex),
                // Q6: the aimed face's texture shifted / turned (blocks only)
                Head("NUDGE THIS FACE"),
                Tl("Shift it left", "Alt+Left", (ref MapEditorScreen.EditorInput i) => i.UvNudgeU = -1, enabled: tex),
                Tl("Shift it right", "Alt+Right", (ref MapEditorScreen.EditorInput i) => i.UvNudgeU = 1, enabled: tex),
                Tl("Shift it up", "Alt+Up", (ref MapEditorScreen.EditorInput i) => i.UvNudgeV = 1, enabled: tex),
                Tl("Shift it down", "Alt+Down", (ref MapEditorScreen.EditorInput i) => i.UvNudgeV = -1, enabled: tex),
                Tl("Turn it a quarter", "Alt+.", (ref MapEditorScreen.EditorInput i) => i.UvTurn = 1, enabled: tex),
                Tl("Put it back", "Alt+Home", (ref MapEditorScreen.EditorInput i) => i.UvReset = true, enabled: tex),
                // Q6: the paint texture stuck on a face as a picture (stripes, grates, signs)
                Head("DECALS"),
                Tl("Stick a decal", "'", (ref MapEditorScreen.EditorInput i) => i.PlaceDecal = true, () => _screen.PaintTextureName, enabled: tex),
                Ch("Decal size", "", MapEditorScreen.Setting.DecalSize, tex),
            }),
            new("SURFACES", new[]
            {
                Head("SURFACE BRUSH (footsteps, lava, acid, grip, pass-through)"),
                Ch("Brush", "U  /  Shift+U", MapEditorScreen.Setting.Surface),
                Tl("Brush the face", "V", (ref MapEditorScreen.EditorInput i) => { i.PaintSurf = true; i.Shift = false; }),
                Tl("Brush the whole block", "Shift+V", (ref MapEditorScreen.EditorInput i) => { i.PaintSurf = true; i.Shift = true; }),
                Act("Show surfaces (colour by type, hazards striped)", "F8", (ref MapEditorScreen.EditorInput i) => i.ShowSurf = true, () => _screen.ShowSurfaces ? "ON" : "OFF"),
                // E7b: Samus on the aimed floor, for sizing rooms (the mesh import shows her beside its box anyway)
                new Item { Label = "Samus for scale (stands on the aimed floor)", Kind = Kind.Action, Run = () => _screen.ToggleFigure(), Value = () => _screen.ShowFigure ? "ON" : "OFF" },
                // survey batch 2: a ruler and overlays
                Head("VIEW AIDS"),
                Tl("Ruler (click two spots)", "", (ref MapEditorScreen.EditorInput i) => i.RulerClick = true),
                new Item { Label = "Jump from the aim (a hunter's running jump)", Kind = Kind.Action, Run = () => _screen.ShowJumpArc = !_screen.ShowJumpArc, Value = () => _screen.ShowJumpArc ? "ON" : "OFF" },
                new Item { Label = "Room portals (orange)", Kind = Kind.Action, Run = () => _screen.ShowPortals = !_screen.ShowPortals, Value = () => _screen.ShowPortals ? "ON" : "OFF" },
                new Item { Label = "Bots' map (cyan, jumps yellow)", Kind = Kind.Action, Run = () => _screen.ShowBotMap = !_screen.ShowBotMap, Value = () => _screen.ShowBotMap ? "ON" : "OFF" },
                new Item { Label = "Work out the portals and bots' map now", Kind = Kind.Action, Run = () => _screen.WorkOutOverlays(), Value = () => _screen.OverlayStateText },
                Head("MAP RULES"),
                Act("Lava damage", "H", (ref MapEditorScreen.EditorInput i) => i.LavaToggle = true, () => _screen.LavaDamage ? "ON" : "OFF"),
                Act("Auto room portals", "", (ref MapEditorScreen.EditorInput i) => i.AutoPortalsToggle = true, () => _screen.AutoPortals ? "ON" : "OFF"),
                Head("FALL-DEATH HEIGHT", () => _screen.FallDeath),
                Act("Higher", "Page Up", (ref MapEditorScreen.EditorInput i) => i.KillStep = 1),
                Act("Lower", "Page Down", (ref MapEditorScreen.EditorInput i) => i.KillStep = -1),
                Act("Automatic", "End", (ref MapEditorScreen.EditorInput i) => i.KillAuto = true),
            }),
            new("OBJECTS", new[]
            {
                Head("CLICK TOOLS (click a floor)"),
                Tl("Start point", "K", (ref MapEditorScreen.EditorInput i) => i.PlaceSpawn = true),
                Tl("Pickup", "B", (ref MapEditorScreen.EditorInput i) => i.PlaceItem = true, () => ChosenName(MapEditorScreen.Setting.Pickup)),
                Tl("Jump pad, then click where it lands", "J", (ref MapEditorScreen.EditorInput i) => i.PlacePad = true),
                Tl("Teleporter, then click its exit", "T", (ref MapEditorScreen.EditorInput i) => i.PlaceTele = true),
                Tl("Mode marker", "M", (ref MapEditorScreen.EditorInput i) => i.PlaceMode = true, () => ChosenName(MapEditorScreen.Setting.ModeMark)),
                Tl("Select / move an object", "Tab", (ref MapEditorScreen.EditorInput i) => i.Paint = true),
                Tl("Delete the nearest object", "X", (ref MapEditorScreen.EditorInput i) => i.DeleteMarker = true),
                // survey batch 2: the object list and layers (hide / lock are for the editor: PLAY and PUBLISH keep every layer)
                Head("OBJECT LIST AND LAYERS"),
                new Item { Label = "Object list (click one: go there and pick it)", Key = "F2", Kind = Kind.Action, Run = () => _screen.ToggleOutline(), Value = () => _screen.ShowOutline ? "ON" : "OFF" },
                new Item { Label = "Search the object list", Key = "click + type", Kind = Kind.Action, Run = () => _screen.StartOutlineSearch(), Value = () => _screen.OutlineTyping ? _screen.OutlineSearch + "_" : _screen.OutlineSearch == "" ? "(all)" : _screen.OutlineSearch },
                Ch("Layer (new objects go on it)", "", MapEditorScreen.Setting.Layer),
                new Item { Label = "Hide / show this layer", Kind = Kind.Action, Run = () => _screen.ToggleLayerHidden(), Value = () => _screen.LayerHiddenText },
                new Item { Label = "Lock / unlock this layer", Kind = Kind.Action, Run = () => _screen.ToggleLayerLocked(), Value = () => _screen.LayerLockedText },
                new Item { Label = "Put the picked objects on this layer", Kind = Kind.Action, Run = () => _screen.MoveToLayer(), Enabled = () => _screen.CanMoveToLayer },
                new Item { Label = "New layer", Kind = Kind.Action, Run = () => _screen.NewLayer() },
                new Item { Label = "Rename this layer", Key = "click + type", Kind = Kind.Action, Run = () => _screen.StartTyping("layer"), Value = () => _screen.LayerTypedValue },
                new Item { Label = "Show every layer", Kind = Kind.Action, Run = () => _screen.ShowAllLayers() },
                Head("KINDS"),
                Ch("Pickup kind", "Shift+B", MapEditorScreen.Setting.Pickup),
                Ch("Mode marker kind", "Shift+M", MapEditorScreen.Setting.ModeMark),
                Head("VOLUMES (click a floor, or fill a selected area's 3D box)"),
                Tl("Volume", "N", (ref MapEditorScreen.EditorInput i) => i.PlaceVolume = true, () => ChosenName(MapEditorScreen.Setting.VolumeType)),
                Ch("Volume kind", "Shift+N", MapEditorScreen.Setting.VolumeType),
                Info("Size one: pick it (Tab), then Width / Depth / Tall", "Tab"),
                // Q7: the campaign's room objects, played in the match
                Head("ROOM OBJECTS (fields, platforms, triggers; click a floor)"),
                Tl("Room object", ";", (ref MapEditorScreen.EditorInput i) => i.PlaceObject = true, () => ChosenName(MapEditorScreen.Setting.ObjectType).Split("  (")[0]),
                Ch("Room object kind", "Shift+;", MapEditorScreen.Setting.ObjectType),
                Info("Set one up: pick it (Tab); a trigger's Sends to links it", "Tab"),
                // Q9: pieces of the vanilla rooms, read from the player's import
                Head("ELEMENTS (pieces of the game's rooms: floor, wall and ceiling pieces, a glass pane for walls)"),
            }.Concat(_screen.DevTools
                // developer mode: every room and node (owner 2026-11-26: the full list was too long and mostly nonsense)
                ? new[]
                {
                    Tl("Element", "\\", (ref MapEditorScreen.EditorInput i) => i.PlaceElement = true, () => ChosenName(MapEditorScreen.Setting.ElementPart).Trim()),
                    Ch("Element room", "", MapEditorScreen.Setting.ElementRoom),
                    Ch("Element part", "Shift+\\", MapEditorScreen.Setting.ElementPart),
                }
                : new[]
                {
                    Tl("Element", "\\", (ref MapEditorScreen.EditorInput i) => i.PlaceElement = true, () => ChosenName(MapEditorScreen.Setting.ElementStarter).Split("  (")[0]),
                    Ch("Which element", "Shift+\\", MapEditorScreen.Setting.ElementStarter),
                    Ch("Arena (to start from)", "", MapEditorScreen.Setting.ElementRoom),
                }).Concat(new[]
            {
                // E7b: a game arena as the map's base (by reference), with its start points and pickups
                new Item { Label = "Start from this arena (whole room, starts, pickups, pads, force fields)", Kind = Kind.Action, Run = () => _screen.StartFromArena(), Value = () => ChosenName(MapEditorScreen.Setting.ElementRoom) },
                Info("Turn, raise or swap one: pick it (Tab)", "Tab"),
                // E7a: a whole map (or a piece) from Blender: glTF / GLB / OBJ / Collada, or a Quake .map (E8), in the map's import folder
                Head("IMPORTED MESHES (Blender or Quake .map files in the map's import folder; click a floor)"),
                Tl("Import a mesh", "Ctrl+\\", (ref MapEditorScreen.EditorInput i) => i.PlaceMesh = true, () => ChosenName(MapEditorScreen.Setting.MeshFile)),
                Ch("Mesh file", "Ctrl+Shift+\\", MapEditorScreen.Setting.MeshFile),
                Ch("Mesh scale", "", MapEditorScreen.Setting.MeshScale),
                Info("Material names set the look: lava, ice, water, glass, invisible, noclip, nobeams", ""),
                Info("Turn, raise or size the import: pick a piece (Tab)", "Tab"),
                Info("Convert it to blocks: pick a piece (Tab), Convert the import to blocks (at the grid size)", "Tab"),
                // survey batch 3: re-import a changed file (or a game arena) keeping what you changed on top of it
                new Item { Label = "Re-import the picked import or arena (keeps your edits)", Kind = Kind.Action, Run = () => _screen.ReimportPicked(), Value = () => _screen.ReimportLabel },
                new Item { Label = "Re-import brings back what you deleted", Kind = Kind.Action, Run = () => _screen.ToggleReimportRestore(), Value = () => _screen.ReimportRestore ? "on" : "off" },
                Info("Object names set markers: spawn, pickup_missile, pad_a + to_a, light_red, flag_red ...", ""),
                // survey batch 1: only the part inside the area (imports and arena elements alike)
                new Item { Label = "Convert imports in the area to blocks (what is behind the area's face; Alt+wheel: a 3D box)", Kind = Kind.Action, Run = () => _screen.ConvertInArea(), Enabled = () => _screen.CanConvertInArea },
            }).ToArray()),
            new("LIGHTING", new[]
            {
                Head("LIGHTS (click a floor, wall or ceiling)"),
                Tl("Place a light", "O", (ref MapEditorScreen.EditorInput i) => i.PlaceLight = true, () => ChosenName(MapEditorScreen.Setting.LightColor)),
                Ch("Light type (point / spot / sun)", "", MapEditorScreen.Setting.LightType),
                Ch("Light colour", "Shift+O", MapEditorScreen.Setting.LightColor),
                Ch("Light reach", "", MapEditorScreen.Setting.LightRadius),
                Ch("Spot cone", "", MapEditorScreen.Setting.LightCone),
                Info("Aim a spot or sun: pick it (Tab), then Aim at", "Tab"),
                Info("Delete the nearest light", "X"),
                Head("THE ROOM (lights show best in a dim room)"),
                Ch("Room light", "", MapEditorScreen.Setting.RoomLight),
                Ch("Sun", "", MapEditorScreen.Setting.Sun),
                Ch("Sun colour", "", MapEditorScreen.Setting.SunColor),
                Ch("Sun direction", "", MapEditorScreen.Setting.SunDirection),
                Head("THE SKY (from your imported game)"),
                Ch("Sky", "", MapEditorScreen.Setting.Sky),
            }),
            new("KEYS", new[]
            {
                Head("MOVING"),
                Info("Fly", "W A S D"),
                Info("Up / down", "E / Q   or   Space / C"),
                Info("Fly faster", "hold Shift"),
                Info("Look around", "hold right mouse"),
                Info("Look at the area / back to the start", "Home"),
                Head("MOUSE"),
                Info("Use the active tool (painting to start with)", "left click"),
                Info("Add / remove a block on the aimed face", "wheel up / down"),
                Info("Pick up the aimed face's texture", "middle click"),
                Info("Undo / redo", "Ctrl+Z  /  Ctrl+Y"),
                Info("The tool ring (let go on a tool)", "hold Z"),
                Info("The 3D box / turn / mirror in place", "Alt+wheel / R / X / Z"),
                new Item
                {
                    Label = "Mouse wheel", Kind = Kind.Choice, Options = () => WheelNames, Current = () => WheelSwapped ? 1 : 0,
                    Pick = n => { WheelSwapped = n == 1; SavePrefs(); }, Value = () => WheelNames[WheelSwapped ? 1 : 0],
                },
                Head("THE TOOL RING (HOLD Z): PICK ITS TOOLS"),
                Slot(0), Slot(1), Slot(2), Slot(3), Slot(4), Slot(5), Slot(6), Slot(7),
                Slot(8), Slot(9), Slot(10), Slot(11), Slot(12), Slot(13), Slot(14), Slot(15),
                new Item { Label = "Put the ring back as it was", Kind = Kind.Action, Run = ResetRing },
                Head("THIS MENU"),
                Info("Show / hide the menu", "F1"),
                Info("Close / back to painting", "Esc"),
                new Item { Label = "All the keys on one sheet", Key = "?", Kind = Kind.Action, Run = () => _screen.ShowHelp = true },
                new Item { Label = "The lesson (start it again)", Kind = Kind.Action, Run = () => _screen.LessonStart(), Value = () => _screen.LessonShown ? "showing" : "" },
            }),
        };
        LoadPrefs();
    }

    string ChosenName(MapEditorScreen.Setting s)
    {
        IReadOnlyList<string> c = _screen.Choices(s);
        int n = _screen.Chosen(s);
        return n >= 0 && n < c.Count ? c[n] : "";
    }

    // a click on a row (the shell opens a Choice's list itself and calls Choose)
    public void Activate(Item item)
    {
        if (!item.IsEnabled) return;
        if (item.Kind == Kind.Action)
        {
            item.Run?.Invoke();
            if (item.Edit != null) _pending.Add(item.Edit);
        }
        else if (item.Kind == Kind.Tool)
        {
            Tool = item;
            _screen.ClickTool = item.Label.ToLowerInvariant() + (item == _paintTool ? "" : "   (Esc: back to painting)");
        }
    }

    public void Choose(MapEditorScreen.Setting s, int index) => _screen.Choose(s, index);

    // a Choice row's list, the chosen one and choosing it (the menu's own, or a MapEditorScreen.Setting)
    public IReadOnlyList<string> ChoicesOf(Item i) => i.Options?.Invoke() ?? _screen.Choices(i.Setting);
    public int ChosenOf(Item i) => i.Current?.Invoke() ?? _screen.Chosen(i.Setting);
    public void Choose(Item i, int index)
    {
        if (i.Pick != null) i.Pick(index);
        else _screen.Choose(i.Setting, index);
    }

    // ---- the tool ring and the mouse wheel (owner 2026-11-29: "i would like the z ring to be customizable and you can add
    // more tools than are there and also i want there to be an option to swap up and down for the mouse wheel") ----
    // RingSlots slots, each any click tool or empty; the ring shows the filled ones in slot order. Kept for every map, with
    // the wheel choice, in the map maker folder's editor_prefs.txt (MapEditorScreen.PrefsPath).

    public const int RingSlots = 16;
    static readonly string[] RingDefault =
    {
        "Paint the face", "Add a block", "Remove a block", "Ramp", "Lava pit", "Window", "Select an area", "Select / move",
        "Start point", "Pickup", "Jump pad", "Place a light",
    };
    // what the ring says for each tool (a short name; a tool added later: RingName cuts its label)
    static readonly Dictionary<string, string> ShortNames = new()
    {
        ["Paint the face"] = "PAINT", ["Paste against the clicked face"] = "PASTE", ["Raise the area into a hill"] = "HILL",
        ["Sink the area into a dip"] = "DIP", ["Raise the ground (hill brush, no area)"] = "RAISE GROUND",
        ["Sink the ground (hill brush, no area)"] = "SINK GROUND", ["Add a block"] = "ADD", ["Remove a block"] = "REMOVE",
        ["Block thicker on the aimed side (1/8)"] = "THICKER", ["Block thinner on the aimed side (1/8)"] = "THINNER",
        ["Angle a corner / edge out"] = "ANGLE OUT", ["Angle a corner / edge in"] = "ANGLE IN", ["Ramp"] = "RAMP",
        ["Lava pit"] = "LAVA PIT", ["Window (glass)"] = "WINDOW", ["Select an area (drag)"] = "AREA", ["Shape"] = "SHAPE",
        ["Slice a solid"] = "SLICE", ["Carve with a solid"] = "CARVE", ["Panel (drag a rectangle)"] = "PANEL",
        ["Paint the whole block"] = "PAINT BLOCK", ["Pick a texture from the map"] = "PICK TEXTURE",
        ["Find a texture (click a face: all like it light up)"] = "FIND TEXTURE",
        ["Replace a texture (click a face: all like it get the paint)"] = "REPLACE TEXTURE",
        ["This face tiles bigger"] = "FACE BIGGER", ["This face tiles smaller"] = "FACE SMALLER",
        ["This block tiles bigger"] = "BLOCK BIGGER", ["This block tiles smaller"] = "BLOCK SMALLER",
        ["Shift it left"] = "SHIFT LEFT", ["Shift it right"] = "SHIFT RIGHT", ["Shift it up"] = "SHIFT UP",
        ["Shift it down"] = "SHIFT DOWN", ["Turn it a quarter"] = "TURN 90", ["Put it back"] = "TEXTURE BACK",
        ["Stick a decal"] = "DECAL", ["Brush the face"] = "BRUSH", ["Brush the whole block"] = "BRUSH BLOCK",
        ["Ruler (click two spots)"] = "RULER", ["Start point"] = "START", ["Pickup"] = "PICKUP",
        ["Jump pad, then click where it lands"] = "JUMP PAD", ["Teleporter, then click its exit"] = "TELEPORTER",
        ["Mode marker"] = "MODE MARKER", ["Select / move an object"] = "SELECT", ["Delete the nearest object"] = "DELETE",
        ["Volume"] = "VOLUME", ["Room object"] = "ROOM OBJECT", ["Element"] = "ELEMENT", ["Import a mesh"] = "MESH",
        ["Place a light"] = "LIGHT",
    };
    static readonly string[] WheelNames = { "normal (up adds)", "swapped (down adds)" };

    readonly Item?[] _ring = new Item?[RingSlots];
    List<Item>? _clickTools;

    // the wheel in the world the other way round: up and down swap for everything the wheel does there (the menus don't
    // use the wheel)
    public bool WheelSwapped { get; private set; }
    public int RingVersion { get; private set; }
    public IReadOnlyList<Item> Ring => _ring.Where(t => t != null).Select(t => t!).ToList();

    // every click tool, in menu order
    public IReadOnlyList<Item> ClickTools => _clickTools ??= Categories.SelectMany(c => c.Items).Where(i => i.Kind == Kind.Tool).ToList();
    IReadOnlyList<string> SlotNames => new[] { "(empty)" }.Concat(ClickTools.Select(ToolName)).ToList();
    int SlotIndex(int n) => _ring[n] is Item t ? ((List<Item>)ClickTools).IndexOf(t) + 1 : 0;

    // a tool in a slot's list: its menu tab and label ("OBJECTS: Teleporter, then click its exit")
    string ToolName(Item t) => (Categories.FirstOrDefault(c => c.Items.Contains(t))?.Name ?? "") + ": " + t.Label;

    // what the ring says for a tool: its short name, or the label up to its first ", " / " (" in capitals
    public static string RingName(Item t)
    {
        if (ShortNames.TryGetValue(t.Label, out string? name)) return name;
        string l = t.Label;
        foreach (string cut in new[] { ", ", " (" })
        {
            int at = l.IndexOf(cut, StringComparison.Ordinal);
            if (at > 0) l = l[..at];
        }
        return (l.Length > 15 ? l[..15].TrimEnd() : l).ToUpperInvariant();
    }

    void SetSlot(int n, int k)
    {
        _ring[n] = k <= 0 || k > ClickTools.Count ? null : ClickTools[k - 1];
        RingVersion++;
        SavePrefs();
    }

    void ResetRing()
    {
        FillDefault();
        SavePrefs();
    }

    void FillDefault()
    {
        for (int n = 0; n < RingSlots; n++) _ring[n] = n < RingDefault.Length ? ClickTools.FirstOrDefault(t => t.Label.StartsWith(RingDefault[n], StringComparison.Ordinal)) : null;
        RingVersion++;
    }

    // ring=<label>|<label>|...|  (an empty slot is blank; the tools' menu labels), wheel=normal / swapped
    void LoadPrefs()
    {
        FillDefault();
        string path = _screen.PrefsPath;
        try
        {
            if (!File.Exists(path)) return;
            foreach (string line in File.ReadAllLines(path))
            {
                if (line.StartsWith("ring=", StringComparison.Ordinal))
                {
                    string[] slots = line[5..].Split('|');
                    for (int n = 0; n < RingSlots; n++)
                        _ring[n] = n < slots.Length && slots[n].Length > 0 ? ClickTools.FirstOrDefault(t => t.Label == slots[n]) : null;
                }
                else if (line == "wheel=swapped") WheelSwapped = true;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        RingVersion++;
    }

    void SavePrefs()
    {
        try
        {
            File.WriteAllLines(_screen.PrefsPath, new[]
            {
                "ring=" + string.Join("|", _ring.Select(t => t?.Label ?? "")),
                "wheel=" + (WheelSwapped ? "swapped" : "normal"),
            });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public void ResetTool() => Activate(_paintTool);

    // a pad / teleporter waiting for its spot: the menu's "done" (J / T again)
    public void FinishAiming()
    {
        if (_screen.AimingLight) _screen.StopAimingLight();
        else FinishAimingAimed();
    }

    void FinishAimingAimed() => _pending.Add(_screen.AimingPad
        ? (ref MapEditorScreen.EditorInput i) => i.PlacePad = true
        : (ref MapEditorScreen.EditorInput i) => i.PlaceTele = true);

    // the host, once a frame: the menu's queued actions into this frame's input
    public void ApplyPending(ref MapEditorScreen.EditorInput input)
    {
        foreach (InputEdit e in _pending) e(ref input);
        _pending.Clear();
    }

    // the host, on a left click in the world: what the click tool does (a pad / teleporter being aimed takes the click)
    public void ToolClick(ref MapEditorScreen.EditorInput input)
    {
        if (_screen.IsAiming) input.Paint = true;
        else Tool.Edit?.Invoke(ref input);
    }

    bool _leave, _leaveArmed;

    void LeaveClicked()
    {
        if (_screen.Unsaved && !_leaveArmed)
        {
            _leaveArmed = true;
            return;
        }
        if (_screen.Unsaved) _screen.Autosave(false);
        _leaveArmed = false;
        _leave = true;
    }

    // the menu's BACK TO THE MENUS, once (the host closes the editor and opens the main menu)
    public bool TakeLeave()
    {
        bool l = _leave;
        _leave = false;
        return l;
    }

    // the menu's PLAY rows: 0 = none, 1 = play, 2 = play with bots, 3/4 = the public copy (with bots) (once)
    public int TakePlay()
    {
        int p = _play;
        _play = 0;
        return p;
    }

    // by label, for the test script (tool:Ramp)
    // (info rows are skipped: MAP > BUDGET's "Start points" / "Pickups" / "Jump pads" counts come before the OBJECTS tools
    // and caught the tool ring's START, PICKUP and JUMP PAD, so those did nothing; owner 2026-11-29)
    public Item? Find(string label) => Categories.SelectMany(c => c.Items)
        .FirstOrDefault(i => i.Kind is not (Kind.Header or Kind.Info) && i.Label.StartsWith(label, StringComparison.OrdinalIgnoreCase));
}
