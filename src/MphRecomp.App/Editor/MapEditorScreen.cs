using System.Diagnostics;
using MphRecomp.Arenas.Editor;
using OpenTK.Mathematics;
using MphRead;

namespace MphRecomp.App;

// MAP MAKER (docs/MAP_EDITOR.md milestones E0-E1): the block-editing screen. Fly around, point at a face, wheel
// pulls blocks out of it or pushes them in; Ctrl+wheel angles the aimed corner or edge, Shift+wheel the whole face; [ ] grid.
// E1: blocks carry MPH textures (left click paints the aimed face, Shift+click the whole block, , . pick the texture,
// middle click copies the aimed one) and the map is a .shmap document (MapDocument).
// The host feeds input each frame (EditorInput) and starts PLAY with CompileForPlay. Plain GLES 3, one textured program.
public sealed partial class MapEditorScreen : IGlScreen
{
    public struct EditorInput
    {
        public bool Forward, Back, Left, Right, Up, Down, Fast;
        public bool Looking;            // right mouse held: the mouse turns the camera, aim from the screen centre
        public float LookDx, LookDy;    // mouse motion, pixels
        public float MouseX, MouseY;    // cursor, pixels from the top left
        public int Wheel;               // notches: + = toward the camera (pull out), - = push in
        public bool Ctrl, Shift;
        public int GridStep;            // +1 = bigger grid (]), -1 = smaller ([)
        public bool Home, Save;
        public bool Paint;              // left click (or P): paint the aimed face; with Shift the whole block
        public bool Eyedrop;            // middle click (or I): the aimed face's texture becomes the paint texture
        public bool FindTex, ReplaceTex; // survey batch 1, PAINT click tools: outline every face with the clicked face's texture / give them the paint texture
        public int TextureStep;         // +1 = next texture (.), -1 = previous (,); with Shift the next/previous category
        public int TileStep;            // +1 = the paint texture tiles bigger (=), -1 = smaller (-)
        public int FaceTileStep;        // Ctrl+= / Ctrl+-: the aimed face alone tiles bigger / smaller; with Shift the whole block
        public bool LavaToggle;         // H: lava textures burn / only look like lava
        public bool AutoPortalsToggle;  // menu: doorways become room portals / only placed ones
        public bool Ramp;               // R: a ramp on the aimed floor (away from the camera) or up to the aimed wall
        public int RampLength;          // Shift+R: +1 = a shallower ramp (steepest 4 up over 1 first); it wraps round
        public int RampWidth;           // Ctrl+R: +1 = a wider ramp; it wraps round
        public bool LavaPit;            // L: a lava pit dug into the aimed floor, banks sloping down to it
        public int PitSize;             // Shift+L: +1 = a bigger pit; it wraps round
        public bool PitDraw;            // BUILD > Lava pit (the tool): a click digs the square pit, a drag (AreaHeld) draws one
        public bool Window;             // G: the aimed part of a wall becomes glass, through its thickness
        public int WindowSize;          // Shift+G: +1 = a bigger window; it wraps round
        public bool TestField;          // F9: add a patch of test pillars (to try a big map)
        public bool Undo, Redo;         // Ctrl+Z, Ctrl+Y (or Ctrl+Shift+Z)
        public bool PlaceSpawn;         // K: a start point on the aimed floor, facing the way the camera looks (E4)
        public bool PlaceItem;          // B: a pickup of the chosen kind on the aimed floor
        public int ItemStep;            // Shift+B: +1 = the next pickup kind
        public bool DeleteMarker;       // X: the start point, pickup, pad or teleporter nearest the aim goes
        public bool PlacePad;           // J: a jump pad on the aimed floor (or re-aim the pad there), then click its landing spot
        public bool PlaceTele;          // T: a teleporter on the aimed floor (or re-aim it), then click where it puts you
        public bool PlaceMode;          // M: a mode marker of the chosen kind on the aimed floor (a one-of-a-kind one moves there)
        public int ModeStep;            // Shift+M: +1 = the next mode marker kind
        public int PlayModeStep;        // F6: +1 = the next mode PLAY starts the map in
        public int SurfStep;            // U: +1 = the next surface brush (Shift+U: the previous)
        public bool PaintSurf;          // V: the aimed face gets the surface brush; with Shift the whole block
        public bool ShowSurf;           // F8: SHOW SURFACES on / off (Q4)
        public int KillStep;            // PageUp / PageDown: the fall-death height up / down a unit
        public bool KillAuto;           // End: the fall-death height back to automatic
        public bool AreaPress;          // the area tool's click (F): a new area starts on the aimed face (Shift: grow the area to it)
        public bool AreaHeld;           // the left mouse still down: the area's far corner follows the aim
        public bool AreaClear;          // Esc with an area: drop it
        public bool Copy, Cut;          // Ctrl+C / Ctrl+X: the area (or the aimed block) into the clipboard (Cut: and clear it)
        public bool PasteBlocks;        // Ctrl+V: the clipboard against the aimed face, at the current grid (scaled)
        public bool DeleteBlocks;       // Delete: the area (or the aimed block) cleared
        public bool ClipRotate;         // Ctrl+Shift+R: the clipboard a quarter turn
        public bool ClipMirror;         // Ctrl+Shift+X: the clipboard mirrored left to right
        public bool PlaceLight;         // O: a light 1.5 units off the aimed face (MapLighting)
        public int LightStep;           // Shift+O: +1 = the next light colour
        public bool PlaceVolume;        // N: a volume on the aimed floor, or filling the area's 3D box (Q3)
        public int VolumeStep;          // Shift+N: +1 = the next volume type
        public bool PlaceShape;         // Y: a shape on the aimed floor, or filling the area's 3D box (Q5)
        public int ShapeStep;           // Shift+Y: +1 = the next shape preset
        public bool PanelPress;         // with AreaPress: the drag makes a panel (BUILD > Panel, Q5)
        public bool Duplicate;          // Ctrl+D: the area (or the aimed block) copied again just past itself, clipboard untouched
        // Ctrl+Shift+arrows / PageUp / PageDown: stretch the area's blocks in place (else the clipboard) one factor more (+1) or
        // less (-1): across the view (Left / Right), along it (Up / Down), up (PageUp / PageDown)
        public int StretchAcross, StretchAlong, StretchUp;
        // Ctrl+] / Ctrl+[: bigger (+1) / smaller (-1): the area's blocks in place, else the picked light's reach, else the paste
        public int SizeStep;
        public bool Alt;
        public int BoxDepth;            // Alt+wheel with an area: the 3D box a layer deeper (+) / shallower (-) (Q1)
        public int TurnInPlace;         // Alt+R: +1 = the box (or the aimed block) a quarter turn where it stands; Alt+Shift+R: -1
        public int MirrorInPlace;       // Alt+X: 1 = mirrored across X; Alt+Z: 2 = across Z
        public bool PlaceDecal;         // ' (apostrophe): the paint texture stuck on the aimed face as a decal (Q6)
        public int UvNudgeU, UvNudgeV;  // Alt+arrows: the aimed block face's texture shifted a texel (Q6)
        public int UvTurn;              // Alt+. / Alt+,: the aimed block face's texture a quarter turn (Q6)
        public bool UvReset;            // Alt+Home: the aimed block face's texture back in place (Q6)
        public bool PlaceObject;        // ;: a room object of the chosen kind on the aimed floor (Q7)
        public bool SavePrefab;         // Ctrl+G: name the copy and save it as a prefab (Q8)
        public int ObjectStep;          // Shift+;: the next object kind
        public bool PlaceElement;       // \: a piece of a vanilla room on the aimed floor (Q9)
        public bool PlaceMesh;          // Ctrl+\: the chosen import-folder mesh file on the aimed floor (E7a)
        public int MeshStep;            // Ctrl+Shift+\: the next mesh file
        public bool ConvertMesh;        // script: the last import converted to blocks (E8)
        public int HillShapeStep, HillSizeStep;   // script: the hill brush's next shape / size (E8)
        public int ElementStep;         // Shift+\: the next part of the element's room
        public bool RulerClick;         // survey batch 2: the Ruler tool's click (SURFACES > VIEW AIDS)
        public bool SliceClick;         // B1: the Slice a solid tool's click (BUILD > SHAPES)
        public bool CarveClick;         // B3: the Carve with a solid tool's click (BUILD > SHAPES)
        public bool CarvePicked;        // B3: carve with the picked solid (its panel's row, the script)
        // arrows / PgUp / PgDn with objects picked (Nudge.cs): across (Right +1 / Left -1), along (Up +1 / Down -1), up
        // (PgUp +1 / PgDn -1) by a grid cell from where they are; NudgeFine (Shift): 1/8 of a cell; NudgeRepeat: a held key's repeat
        public int NudgeAcross, NudgeAlong, NudgeUp;
        public bool NudgeFine, NudgeRepeat;
    }

    static readonly int[] Grids = { 1, 2, 4, 8, 16, 32, 64 };   // grid steps of 0.25: 0.25 .. 16 units
    // ramp slopes, steepest first: cells up over cells along. 76, 72, 63, 45, 27, 18, 14, 9.5, 7 degrees. The run (and the
    // rise of a steep one) must divide BlockWorld.Steps (24) so every corner is exact and the slope is one plane (in
    // eighths, 3 and 6 rounded to steps that changed pitch, owner 2026-10-30). Steeper than 45 (owner 2026-11-26: Cube goes
    // past 45) is a stack of blocks one cell along, each with its low side angled.
    static readonly (int Rise, int Run)[] RampSlopes = { (4, 1), (3, 1), (2, 1), (1, 1), (1, 2), (1, 3), (1, 4), (1, 6), (1, 8) };
    static string SlopeName((int Rise, int Run) r) => $"{r.Rise} up over {r.Run} ({MathF.Atan2(r.Rise, r.Run) * 180 / MathF.PI:0} deg)";
    static readonly int[] RampWidths = { 1, 2, 3, 4, 6, 8 };
    static readonly int[] PitSizes = { 1, 2, 3, 4, 6, 8 };      // cells across
    static readonly (int W, int H)[] WindowSizes = { (1, 1), (2, 1), (2, 2), (3, 2), (4, 2), (4, 3) };
    int _pitSize = 2, _windowSize = 2;
    // the G window's glass (owner 2026-11-30: "can we make the glass be adjustable and default the thickness of the wall its
    // placed on"): 0 = as thick as the wall, else a slab that many steps (1/4 unit each) thick in the wall's middle
    static readonly int[] GlassThicks = { 0, 1, 2, 4, 8 };
    int _glassThick;
    // E4: the pickups B places, in the order Shift+B steps through them (the multiplayer ones)
    static readonly (MphRead.ItemType Item, string Name)[] Pickups =
    {
        (MphRead.ItemType.HealthSmall, "small health"), (MphRead.ItemType.HealthMedium, "medium health"), (MphRead.ItemType.HealthBig, "big health"),
        (MphRead.ItemType.MissileSmall, "small missiles"), (MphRead.ItemType.MissileBig, "big missiles"),
        (MphRead.ItemType.UASmall, "small UA"), (MphRead.ItemType.UABig, "big UA"),
        (MphRead.ItemType.VoltDriver, "Volt Driver"), (MphRead.ItemType.Battlehammer, "Battlehammer"), (MphRead.ItemType.Imperialist, "Imperialist"),
        (MphRead.ItemType.Judicator, "Judicator"), (MphRead.ItemType.Magmaul, "Magmaul"), (MphRead.ItemType.ShockCoil, "Shock Coil"),
        (MphRead.ItemType.AffinityWeapon, "affinity weapon"), (MphRead.ItemType.OmegaCannon, "Omega Cannon"),
        (MphRead.ItemType.DoubleDamage, "double damage"), (MphRead.ItemType.Cloak, "cloak"), (MphRead.ItemType.Deathalt, "Deathalt"),
    };
    const int SpawnMax = 16, PickupMax = 64, PadMax = 16, TeleMax = 8, NodeMax = 4;
    // E4 mode markers, in the order Shift+M steps through them (Team = the Capture flag's team, in MapMarker.ItemType)
    static readonly (string Kind, int Team, string Name)[] ModeMarks =
    {
        (MapMarker.Flag, 0, "orange flag (Capture)"), (MapMarker.Flag, 1, "green flag (Capture)"),
        (MapMarker.Octo, 0, "octolith (Bounty)"), (MapMarker.Drop, 0, "drop-off (Bounty)"),
        (MapMarker.Node, 0, "node (Nodes)"), (MapMarker.Defend, 0, "ring (Defender)"),
    };
    static readonly MphRead.GameMode[] PlayModes =
        { MphRead.GameMode.Battle, MphRead.GameMode.Capture, MphRead.GameMode.Bounty, MphRead.GameMode.Nodes, MphRead.GameMode.Defender };
    int _modeMark, _playMode;
    // the mode F5 starts the map in (F6 steps it; the mode's markers must be placed)
    public MphRead.GameMode PlayMode => PlayModes[_playMode];

    // the click menu's pick lists (MapEditorMenu): what a setting can be, which one is chosen, and choosing one (it says
    // so the way its key does)
    public enum Setting { Grid, RampLength, RampWidth, PitSize, WindowSize, Pickup, ModeMark, PlayMode, Surface, TextureCategory, Texture,
        LightColor, LightRadius, RoomLight, Sun, SunColor, SunDirection, Sky, LightType, LightCone, Music, Players, VolumeType,
        ShapeType, PanelThick, PanelAir, DecalSize, ObjectType, Prefab, ElementRoom, ElementPart, ElementStarter, Autosave, MeshFile, MeshScale, HillShape, HillSize, Project,
        DupCount, DupGap, Layer, Mirror, SliceLine, ObjectSnap, GlassThick }

    public IReadOnlyList<string> Choices(Setting s) => s switch
    {
        Setting.Grid => Grids.Select(g => $"{g * BlockWorld.Unit:0.##} units").ToList(),
        Setting.RampLength => RampSlopes.Select(SlopeName).ToList(),
        Setting.RampWidth => RampWidths.Select(w => $"{w} wide").ToList(),
        Setting.PitSize => PitSizes.Select(p => $"{p} x {p}").ToList(),
        Setting.WindowSize => WindowSizes.Select(w => $"{w.W} wide x {w.H} high").ToList(),
        Setting.GlassThick => GlassThicks.Select(GlassName).ToList(),
        Setting.Pickup => Pickups.Select(p => p.Name).ToList(),
        Setting.ModeMark => ModeMarks.Select(m => m.Name).ToList(),
        Setting.PlayMode => PlayModes.Select(m => m.ToString() + (MissingFor(m) is string miss ? $"  (needs {miss})" : "")).ToList(),
        Setting.Surface => Surfaces.Select(f => f.Name).ToList(),
        Setting.TextureCategory => new[] { "auto (floor / wall / ceiling by direction)", "checker (no texture)" }.Concat(TextureCategories.Select(c => c.ToString())).ToList(),
        Setting.Texture => new[] { "auto", "checker" }.Concat(CategoryTextures.Select(e => e.Name)).ToList(),
        Setting.LightColor or Setting.SunColor => MapLighting.Colors.Select(c => c.Name).ToList(),
        Setting.LightRadius => MapLighting.Radii.Select(r => $"reaches {r:0} units").ToList(),
        Setting.RoomLight => MapLighting.RoomLights.Select(r => r.Name).ToList(),
        Setting.Sun => MapLighting.Suns.Select(r => r.Name).ToList(),
        Setting.SunDirection => MapLighting.SunDirs.Select(r => r.Name).ToList(),
        Setting.Sky => MapSkies.All.Select(k => k.Name).ToList(),
        Setting.VolumeType => Enumerable.Range(0, MapMarker.VolTypes).Select(k => VolumeName(k)).ToList(),
        Setting.ShapeType => Enumerable.Range(0, MapMarker.ShapeTypes).Select(k => ShapeName(k)).ToList(),
        Setting.SliceLine => SliceLines,
        Setting.ObjectSnap => new[] { "on (on the grid size)", "off (exactly at the aim)" },
        Setting.PanelThick => PanelThicks.Select(PanelName).ToList(),
        Setting.PanelAir => PanelAirs.Select(AirName).ToList(),
        Setting.DecalSize => DecalSizes.Select(DecalSizeName).ToList(),
        Setting.ObjectType => MapMarker.EditorObjectTypes.Select(k => $"{ObjTypeName(k)}  ({ObjectHelp[k]})").ToList(),
        Setting.Prefab => PrefabNames(),
        Setting.ElementRoom => ElementRoomNames(),
        Setting.ElementPart => ElementPartNames(),
        Setting.ElementStarter => StarterNames(),
        Setting.Autosave => AutosaveNames(),
        Setting.Project => ProjectNames(),
        Setting.MeshFile => MeshFileNames(),
        Setting.MeshScale => MeshScales.Select(MeshScaleName).ToList(),
        Setting.HillShape => HillShapes.ToList(),
        Setting.HillSize => HillSizes.Select(HillSizeName).ToList(),
        Setting.DupCount => DupCounts.Select(c => c == 1 ? "1 copy" : $"{c} copies").ToList(),
        Setting.DupGap => DupGaps.Select(DupGapName).ToList(),
        Setting.LightType => MapLighting.Types.Select((t, k) => $"{t}  ({MapLighting.TypeHelp[k]})").ToList(),
        Setting.LightCone => MapLighting.Cones.Select(c => $"{c * 2:0} deg wide").ToList(),
        Setting.Layer => LayerNames(),
        Setting.Mirror => MirrorNames.ToList(),
        _ => MapChoices(s),
    };

    public int Chosen(Setting s) => s switch
    {
        Setting.Grid => _gridIndex,
        Setting.RampLength => _rampLength,
        Setting.RampWidth => _rampWidth,
        Setting.PitSize => _pitSize,
        Setting.WindowSize => _windowSize,
        Setting.GlassThick => _glassThick,
        Setting.Pickup => _pickup,
        Setting.ModeMark => _modeMark,
        Setting.PlayMode => _playMode,
        Setting.Surface => _surf,
        Setting.TextureCategory => _paintTex == TextureLibrary.Plain ? 1 : _paintTex == 0 || _textures?.Get(_paintTex) is not { } e ? 0 : 2 + TextureCategories.IndexOf(e.Category),
        Setting.Texture => _paintTex == TextureLibrary.Plain ? 1 : _paintTex == 0 ? 0 : 2 + CategoryTextures.FindIndex(e => e.Id == _paintTex),
        Setting.LightColor => _lightColor,
        Setting.LightRadius => _lightRadius,
        Setting.RoomLight => _doc.RoomLight,
        Setting.Sun => _doc.SunLight,
        Setting.SunColor => _doc.SunColor,
        Setting.SunDirection => _doc.SunDirection,
        Setting.Sky => _doc.Sky,
        Setting.LightType => _lightType,
        Setting.LightCone => _lightCone,
        Setting.VolumeType => _volType,
        Setting.ShapeType => _shapeType,
        Setting.SliceLine => _sliceLine,
        Setting.ObjectSnap => ObjectSnap ? 0 : 1,
        Setting.PanelThick => _panelThick,
        Setting.PanelAir => _panelAir,
        Setting.DecalSize => _decalSize,
        Setting.ObjectType => Math.Max(0, Array.IndexOf(MapMarker.EditorObjectTypes, _objType)),
        Setting.Prefab => _prefabIndex,
        Setting.ElementRoom => _elemRoom,
        Setting.ElementPart => _elemPart,
        Setting.ElementStarter => _starter,
        Setting.Autosave => _autosaveIndex,
        Setting.Project => ProjectFiles().Count > 0 ? _projectIndex : 0,
        Setting.MeshFile => _meshFile,
        Setting.MeshScale => _meshScale,
        Setting.HillShape => _hillShape,
        Setting.HillSize => _hillSize,
        Setting.DupCount => _dupCount,
        Setting.DupGap => _dupGap,
        Setting.Layer => Math.Min(_layer, LayerCount - 1),
        Setting.Mirror => _mirror,
        _ => MapChosen(s),
    };

    public void Choose(Setting s, int index)
    {
        if (index < 0 || index >= Choices(s).Count) return;
        switch (s)
        {
        case Setting.Grid: _gridIndex = index; Say($"grid: {Grids[index] * BlockWorld.Unit:0.##} units"); break;
        case Setting.RampLength: _rampLength = index; Say($"ramp: {RampName}"); break;
        case Setting.RampWidth: _rampWidth = index; Say($"ramp: {RampName}"); break;
        case Setting.PitSize: _pitSize = index; Say($"lava pit: {PitName}"); break;
        case Setting.WindowSize: _windowSize = index; Say($"window: {WindowName}"); break;
        case Setting.GlassThick: _glassThick = index; Say($"window glass: {GlassName(GlassThicks[index])}"); break;
        case Setting.Pickup: _pickup = index; Say($"B places: {Pickups[_pickup].Name}"); break;
        case Setting.ModeMark: _modeMark = index; Say($"M places: {ModeMarks[_modeMark].Name}"); break;
        case Setting.PlayMode:
            _playMode = index;
            Say($"F5 plays the map in {PlayMode}" + (MissingFor(PlayMode) is string miss ? $" (needs {miss} first)" : ""));
            break;
        case Setting.Surface: _surf = index; Say($"V paints: {Surfaces[_surf].Name}", 4); break;
        case Setting.TextureCategory:
            _paintTex = index == 0 ? 0 : index == 1 ? TextureLibrary.Plain
                : _textures?.Browse.FirstOrDefault(e => e.Category == TextureCategories[index - 2])?.Id ?? 0;
            Say($"paint: {PaintName}");
            break;
        case Setting.Texture:
            _paintTex = index == 0 ? 0 : index == 1 ? TextureLibrary.Plain : CategoryTextures[index - 2].Id;
            Say($"paint: {PaintName}");
            break;
        case Setting.LightColor: _lightColor = index; Say($"O places a {MapLighting.Colors[index].Name} light"); break;
        case Setting.LightRadius: _lightRadius = index; Say($"O places a light that reaches {MapLighting.Radii[index]:0} units"); break;
        case Setting.RoomLight: _doc.RoomLight = index; LightChanged($"room light: {MapLighting.RoomLights[index].Name}"); break;
        case Setting.Sun: _doc.SunLight = index; LightChanged($"sun: {MapLighting.Suns[index].Name}"); break;
        case Setting.SunColor: _doc.SunColor = index; LightChanged($"sun colour: {MapLighting.Colors[index].Name}"); break;
        case Setting.SunDirection: _doc.SunDirection = index; LightChanged($"sun: {MapLighting.SunDirs[index].Name}"); break;
        case Setting.Sky: _doc.Sky = index; SkyChanged(); break;
        case Setting.LightType: _lightType = index; Say($"O places a {MapLighting.Types[index]} light: {MapLighting.TypeHelp[index]}"); break;
        case Setting.LightCone: _lightCone = index; Say($"O places a spot {MapLighting.Cones[index] * 2:0} deg wide"); break;
        case Setting.VolumeType: _volType = index; Say($"N places a {VolumeName(index)}: {VolumeHelp[index]}"); break;
        case Setting.ShapeType: _shapeType = index; Say($"Y places a {ShapeName(index)}: {ShapeHelp[index]}"); break;
        case Setting.PanelThick: _panelThick = index; Say($"panels are {PanelName(PanelThicks[index])} thick"); break;
        case Setting.PanelAir: _panelAir = index; Say($"a panel drawn in mid-air floats {AirName(PanelAirs[index])}"); break;
        case Setting.DecalSize: _decalSize = index; Say($"' places decals {DecalSizeName(DecalSizes[index])}"); break;
        case Setting.ObjectType: _objType = MapMarker.EditorObjectTypes[Math.Clamp(index, 0, MapMarker.EditorObjectTypes.Length - 1)]; Say($"; places a {ObjTypeName(_objType).ToLowerInvariant()}: {ObjectHelp[_objType]}"); break;
        case Setting.Prefab: ChoosePrefab(index); break;
        case Setting.ElementRoom: ChooseElementRoom(index); break;
        case Setting.ElementPart: ChooseElementPart(index); break;
        case Setting.ElementStarter: ChooseStarter(index); break;
        case Setting.Autosave: RestoreAutosave(index); break;
        case Setting.Project: ChooseProject(index); break;
        case Setting.MeshFile: ChooseMeshFile(index); break;
        case Setting.MeshScale: ChooseMeshScale(index); break;
        case Setting.HillShape: ChooseHillShape(index); break;
        case Setting.HillSize: ChooseHillSize(index); break;
        case Setting.DupCount: _dupCount = index; Say($"Ctrl+D makes {DupText}"); break;
        case Setting.DupGap: _dupGap = index; Say($"Ctrl+D makes {DupText}"); break;
        case Setting.Layer: ChooseLayer(index); break;
        case Setting.Mirror: ChooseMirror(index); break;
        case Setting.SliceLine: ChooseSliceLine(index); break;
        case Setting.ObjectSnap: if ((index == 0) != ObjectSnap) ToggleObjectSnap(); break;
        default: ChooseMap(s, index); break;
        }
    }

    // a small picture for a choice: the texture itself, or the surface brush's outline colour; null for the rest
    public (byte[] Rgba, int Width, int Height)? ChoiceSwatch(Setting s, int index)
    {
        if ((s == Setting.Texture || s == Setting.TextureCategory) && index == 1)
        {
            TextureLibrary.Entry e = TextureLibrary.PlainEntry;
            return (e.Rgba, e.Width, e.Height);
        }
        if (s == Setting.Texture && index > 1 && index <= CategoryTextures.Count + 1)
        {
            TextureLibrary.Entry e = CategoryTextures[index - 2];
            return (e.Rgba, e.Width, e.Height);
        }
        if (s == Setting.TextureCategory && index > 1 && index <= TextureCategories.Count + 1 && _textures != null)
        {
            TextureLibrary.Entry? e = _textures.Browse.FirstOrDefault(t => t.Category == TextureCategories[index - 2]);
            return e == null ? null : (e.Rgba, e.Width, e.Height);
        }
        if (s == Setting.Surface && index > 0 && index < Surfaces.Length)
        {
            Vector3 c = Surfaces[index].Color;
            return (new[] { (byte)(c.X * 255), (byte)(c.Y * 255), (byte)(c.Z * 255), (byte)255 }, 1, 1);
        }
        return null;
    }

    // the categories the import has textures in, and the textures of the paint texture's category (the first one on auto)
    List<TextureLibrary.Category> TextureCategories => _textures?.Browse.Select(e => e.Category).Distinct().ToList() ?? new();
    List<TextureLibrary.Entry> CategoryTextures
    {
        get
        {
            if (_textures == null || _textures.Browse.Count == 0) return new();
            TextureLibrary.Category cat = _textures.Get(_paintTex)?.Category ?? _textures.Browse[0].Category;
            return _textures.Browse.Where(e => e.Category == cat).ToList();
        }
    }

    // the menu's labels: the switches' current state
    public bool HasTextures => _textures != null;
    public bool LavaDamage => _doc.LavaDamage;
    public bool AutoPortals => _doc.AutoPortals;
    public string FallDeath => $"{KillHeight:0.#}" + (_doc.KillHeight == null ? " (auto)" : "");
    // a pad / teleporter is waiting for its spot: the next click sets it, whatever the click tool is
    public bool IsAiming => _aim != null;
    public bool AimingLight => _aim?.Kind is MapMarker.Light or MapMarker.Object;
    // DONE / Esc while aiming a light or a platform's path end (pads and teleporters finish through their own key)
    public void StopAimingLight()
    {
        if (_aim?.Kind is not (MapMarker.Light or MapMarker.Object)) return;
        Say(_aim.Kind == MapMarker.Light ? "light aimed" : "platform path kept");
        _aim = null;
    }
    public bool AimingPad => _aim?.Kind == MapMarker.Pad;
    // what a left click does right now, for the hint line (the host's click menu sets it)
    public string ClickTool { get; set; } = "paint the face";
    MapMarker? _aim;                                             // the pad / teleporter whose spot the next click sets
    int _pickup;
    int _markerVersion;                                           // bumped on every start point / pickup change (undo sees it)
    List<MapMarker>? _markersBefore;
    int _rampLength = 4, _rampWidth = 0;                          // indices: 1 up over 2 (27 degrees), 1 wide

    string _mapPath;   // the project (.shproj); PROJECTS and remixes switch it
    MapDocument _doc = new();
    BlockWorld _world => _doc.World;
    readonly TextureLibrary? _textures;
    int _paintTex = TextureLibrary.Plain;                         // 0 = auto (floor / wall / ceiling by direction), Plain = E0's flat checker
    List<BlockMesher.Tri> _tris = new();                          // one per leaf face triangle: what the aim picks
    List<BlockMesher.Tri> _viewTris = new();                      // what is drawn: _drawTris less a hidden layer's objects
    List<BlockMesher.Tri> _drawTris = new();                      // the same with flat faces merged: what is drawn, counted and compiled
    // the room format's collision size (polygons, points, planes; 65,535 each) of the last mesh + the markers' walls and
    // elements, counted with the packer's own lists the first time something asks after a change
    IEnumerable<BlockMesher.Tri> _collideTris = Array.Empty<BlockMesher.Tri>();
    int _collideClosed;                                           // how many of them are blocks and shapes (MapCompiler.CollisionFaces)
    int _remeshes;
    MphRead.Utility.MphCollisionLists? _collisionSize;
    (int, int, int) _collisionKey;

    MphRead.Utility.MphCollisionLists CollisionSize
    {
        get
        {
            var key = (_remeshes, _markerVersion, _doc.Markers.Count);
            if (_collisionSize == null || key != _collisionKey)
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                // B4 [44a67de5]: with Bake's own seam / strip passes, so the count is PLAY's
                _collisionSize = MapCompiler.CollisionSize(MapCompiler.CollisionFaces(_collideTris.ToList(), _collideClosed, _doc.Markers, out _), _doc.Markers);
                _collisionKey = key;
                if (_collisionSize.Polygons > 20000) Console.WriteLine($"Map maker: collision {_collisionSize.Polygons} polygons, {_collisionSize.Points.Count} points, "
                    + $"{_collisionSize.Planes.Count} planes (counted in {clock.Elapsed.TotalMilliseconds:0} ms)");
            }
            return _collisionSize;
        }
    }
    // the uploaded triangles in runs of one texture (0 = flat colours): texture id, first vertex, vertex count
    readonly List<(int Tex, int First, int Count)> _batches = new();
    readonly Dictionary<int, int> _glTextures = new();
    // E2 undo history: the block tree before each edit (BlockWorld.Snapshot) with the id of that state; a wheel burst
    // (notches under BurstSeconds apart) is one step. Ids let the UNSAVED mark clear when undo gets back to the saved map.
    readonly List<(byte[] Blocks, int State, List<MapMarker> Markers, string Name)> _undo = new(), _redo = new();
    int _state, _nextState, _savedState;
    bool _settingsDirty;                                          // tiling / lava damage changed since the save (not undoable)
    double _lastWheelEdit = -1;
    const int HistoryMax = 500;
    const long HistoryBytesMax = 256L << 20;
    const double BurstSeconds = 0.3;
    int _meshedVersion = -1, _uploadedVersion = -1, _vertexCount;
    int _gridIndex = 2;                                           // 1 unit (Hunters survey, docs/MAP_EDITOR.md 5b)
    Vector3 _cam;
    float _yaw, _pitch;
    int _width = 1, _height = 1;
    readonly Stopwatch _clock = Stopwatch.StartNew();
    double _lastTime;
    EditorInput _in;

    // the face under the aim: grid cell (steps), its size, the face, the hit point
    bool _hasSel;
    Vector3i _selCell, _selLeaf;
    MapMarker? _selShape;   // Q5: the aim is on this shape's face (_hitPoint on it, _selCell the grid cell just behind it)
    int _selAxis, _selSide, _selLeafSize, _selTex;
    Vector3 _hitPoint;
    string _message = "";
    double _messageUntil;

    const int Stride = 8;   // floats per vertex: position, colour, texture coordinate
    int _program, _vao, _vbo, _lineVao, _lineVbo, _uMvp, _uTex, _uTextured, _uScroll, _uAlpha;

    // OPTIONS > DEVELOPER > DEVELOPER on: the dev-only tools (the F9 test pillars) show and work
    public bool DevTools { get; init; }

    public MapEditorScreen(string mapPath)
    {
        // E10a: the master is a .shproj; a caller still naming map.shmap gets map.shproj beside it (LoadDocument upgrades)
        _mapPath = mapPath.EndsWith(MapDocument.PublicExtension, StringComparison.OrdinalIgnoreCase)
            ? Path.ChangeExtension(mapPath, MapDocument.Extension) : mapPath;
        try
        {
            _textures = TextureLibrary.Load();
            MeshImport.GuardLibrary = _textures;   // 9.3 T2: an imported picture that is a game texture is kept as its id
        }
        catch (Exception ex)
        {
            Log.Warn("MapMaker", "textures unavailable: " + ex.Message);
        }
        // paint starts on the first real texture: new blocks are the checker already, so painting the checker onto them
        // looked like painting did nothing (owner 2026-10-30)
        if (_textures == null) _paintTex = 0;
        else if (_textures.Browse.Count > 0) _paintTex = _textures.Browse[0].Id;
        ResetCamera();
        LoadDocument();
        LoadHistory();
        LessonOnOpen();
        NoteNewerAutosave();
    }

    // the .shproj; else the pre-E10a master .shmap of the same name (not a public copy), else E0's map.smm (both
    // upgraded on the next save); a file that can't be read is kept as .bad
    void LoadDocument()
    {
        string legacy = Path.Combine(Path.GetDirectoryName(_mapPath) ?? "", "map.smm");
        string oldMaster = Path.ChangeExtension(_mapPath, MapDocument.PublicExtension);
        string source = File.Exists(_mapPath) ? _mapPath
            : File.Exists(oldMaster) && !MapPublish.IsPublic(oldMaster) ? oldMaster : legacy;
        try
        {
            MapDocument? doc = MapDocument.Load(source);
            if (doc == null) return;
            _doc = doc;
            _cam = new Vector3(doc.CameraPosition[0], doc.CameraPosition[1], doc.CameraPosition[2]);
            _yaw = doc.CameraYaw;
            _pitch = doc.CameraPitch;
            _gridIndex = Math.Clamp(doc.GridIndex, 0, Grids.Length - 1);
            ApplyTextureScales();
            if (source != _mapPath) Say($"upgraded {Path.GetFileName(source)} to {Path.GetFileName(_mapPath)} (saved on Ctrl+S)", 6);
        }
        catch (Exception ex)
        {
            Log.Error("MapMaker", $"can't read {source}: {ex}");
            try { File.Move(source, source + ".bad", overwrite: true); } catch (Exception) { }
            Say($"couldn't read the saved map ({ex.Message}); kept as {Path.GetFileName(source)}.bad, starting fresh", 8);
        }
    }

    // the map's tiling over the library defaults
    void ApplyTextureScales()
    {
        if (_textures == null) return;
        _textures.ResetScales();
        foreach ((int id, float scale) in _doc.TextureScale)
        {
            TextureLibrary.Entry? e = _textures.Get(id);
            if (e != null && scale > 0) e.Scale = scale;
        }
        _meshedVersion = -1;
    }

    string PaintName
    {
        get
        {
            if (_paintTex == 0) return "auto";
            if (_paintTex == TextureLibrary.Plain) return "checker (no texture)";
            TextureLibrary.Entry? e = _textures?.Get(_paintTex);
            return e == null ? "?" : $"{e.Category} / {e.Name} ({_paintTex})  tile {e.Scale:0.##}";
        }
    }

    // E2 hint bar + top strip (docs/MAP_EDITOR.md 6.1 rule 2): the last message, the map's state, then what the keys do
    // right now (the line changes while Shift or Ctrl is held)
    public string Status
    {
        get
        {
            float g = Grids[_gridIndex] * BlockWorld.Unit;
            string msg = _clock.Elapsed.TotalSeconds < _messageUntil ? _message + "\n" : "";
            string paint = _textures == null ? "flat colours (no import)" : $"paint: {PaintName}";
            bool over = _drawTris.Count > MapCompiler.TriangleSoftLimit;
            string tris = $"{_drawTris.Count} / {MapCompiler.TriangleHardLimit} triangles" + (_drawTris.Count > MapCompiler.TriangleHardLimit ? " - TOO MANY: the collision format holds at most that many, F5 will refuse"
                : CollisionSize.TooBig ? $" - COLLISION TOO BIG ({CollisionSize.Points.Count} points, {CollisionSize.Planes.Count} planes; at most {MphRead.Utility.MphCollisionLists.Limit} each), F5 will refuse" : over ?" - heads-up: a very big map, weak devices may stutter" : "");
            string unsaved = _state != _savedState || _settingsDirty ? "   * UNSAVED (Ctrl+S)" : "";
            string lava = $"lava damage {(_doc.LavaDamage ? "ON" : "OFF")}";
            int starts = _doc.Markers.Count(m => m.Kind == MapMarker.Spawn), pickups = _doc.Markers.Count(m => m.Kind == MapMarker.Item);
            int pads = _doc.Markers.Count(m => m.Kind == MapMarker.Pad), teles = _doc.Markers.Count(m => m.Kind == MapMarker.Tele);
            int modes = _doc.Markers.Count(m => ModeMarkName(m) != null);
            string kill = $"fall death {KillHeight:0.#}" + (_doc.KillHeight == null ? " (auto)" : "");
            string strip = $"MAP MAKER E4   {_doc.Name}   {tris}{unsaved}   grid {g:0.##} (snap {(ObjectSnap ? "on" : "off")})   {paint}   {lava}   V: {Surfaces[_surf].Short}   {kill}   starts {starts}  pickups {pickups} (B: {Pickups[_pickup].Name})  pads {pads}  teleporters {teles}  modes {modes} (M: {ModeMarks[_modeMark].Name})  F6 plays: {PlayMode}  undo {_undo.Count}";
            string hint;
            if (Typing == "prefab") hint = $"NAME THE PREFAB:   {_typed}_   Enter = save it (EDIT > PREFABS lists it)   Esc = cancel";
            else if (Typing == "search") hint = $"SEARCH THE OBJECT LIST:   {_typed}_   (a name, a kind or a layer)   Enter = keep it   Esc = clear it";
            else if (Typing == "layer") hint = $"NAME THE LAYER:   {_typed}_   Enter = keep it   Esc = cancel";
            else if (HandleHint is string handle) hint = handle;
            else if (SolidHandleHint is string solidHandle) hint = solidHandle;
            else if (RulerTool && RulerText is string ruler) hint = ruler + "   (click: start again   Esc: done)";
            else if (SliceTool) hint = SliceHint;
            else if (CarveTool) hint = CarveHint;   // B3
            else if (_aim?.Kind == MapMarker.Light) hint = "AIMING THE LIGHT:   click any floor, wall or ceiling = what it shines at   Esc = done";
            else if (_aim?.Kind == MapMarker.Object) hint = "AIMING THE PLATFORM:   click a floor = where its path ends (End height on its panel fine-tunes it)   Esc = done";
            else if (_aim != null) hint = _aim.Kind == MapMarker.Pad
                ? "AIMING THE JUMP PAD:   click a floor = where it lands you (the dotted arc shows the flight; red = blocked or too far)   J again = done"
                : "AIMING THE TELEPORTER:   click a floor = where it puts you (you face the way the camera looks)   T again = done";
            else if (PickedHint is string picked) hint = picked;
            else if (PitDrawing) hint = PitDrawHint;
            else if (_dragging) hint = $"AREA {AreaSize} blocks ({AreaUnits} units):   drag to size it   let go to keep it";
            else if (_in.Alt) hint = $"Alt:   wheel = {(_hasArea && !_dragging ? $"the 3D box deeper / shallower ({DepthText})" : $"hill brush: raise / sink the ground ({HillShapes[_hillShape].Split(' ')[0]}, {HillSizeName(HillSizes[_hillSize])})")}   R turn it a quarter turn in place (+Shift: back)   X / Z mirror it across X / Z   (no area: the aimed block)";
            else if (_in.Ctrl && _in.Shift) hint = "Ctrl+Shift:   = - tiling of this whole block   R turn the copy   X mirror the copy   Z redo";
            else if (_in.Ctrl) hint = $"Ctrl:   wheel angles a corner (aim near it) or a whole edge (aim at a side's middle), an area: a hill / dip   C copy   X cut   V paste{(_clip != null ? " (yellow box)" : "")}   = - tiling of this face only (+Shift: this block)   R ramp wider ({RampName})   S save   Z undo   Y redo";
            else if (_in.Shift) hint = $"Shift:   wheel moves the whole face   click paints the whole block   V surface on the whole block   U previous surface   , . texture category   R ramp shallower ({RampName})   L pit size ({PitName})   G window size ({WindowName})   B pickup kind   M mode marker kind   fly faster";
            else if (!_hasArea && SocketHint is string socket) hint = socket;
            else if (!_hasArea && MeshHint is string mesh) hint = mesh;
            else if (_hasArea && !_dragging) hint = $"AREA {AreaSize} blocks ({AreaUnits} units){(_areaDepth != 0 ? $", box {DepthText}" : "")}: Alt+wheel 3D box   Alt+R turn   wheel raises / lowers it all   Shift+wheel pushes its faces   click paints it   Ctrl+wheel makes it a hill / dip   Ctrl+C copies it   Del clears it   Esc drops it   (aim off the area: one block again)";
            else hint = $"LEFT CLICK: {ClickTool}   wheel add / remove   right mouse look   WASD fly   -   all tools + keys: the menu top left (F1)   Shift / Ctrl: more";
            return msg + strip + "\n" + hint;
        }
    }

    void Say(string text, double seconds = 3)
    {
        _message = text;
        _messageUntil = _clock.Elapsed.TotalSeconds + seconds;
    }

    // Home: with an area, the camera backs off to show all of it (the way it faces now); pressed again, or with no area,
    // back to the start (the editors' "frame the selection", so you are never lost)
    bool _framed;
    void HomeCamera()
    {
        if (_hasArea && !_dragging && !_framed)
        {
            Vector3 lo = BlockWorld.ToWorld(AreaMin), hi = BlockWorld.ToWorld(AreaMax3 + new Vector3i(_areaG));
            float size = (hi - lo).Length;
            _cam = (lo + hi) / 2 - Forward * (size * 0.9f + 3);
            _framed = true;
            Say("looking at the area (Home again: camera back to the start)");
            return;
        }
        _framed = false;
        ResetCamera();
    }

    void ResetCamera()
    {
        _cam = new Vector3(0, 8, 20);
        _yaw = 0;
        _pitch = -0.35f;
    }

    // test only (--mmscript cam=x;y;z;yaw;pitch): put the camera somewhere for a screenshot
    public void SetCamera(Vector3 at, float yaw, float pitch)
    {
        _cam = at;
        _yaw = yaw;
        _pitch = pitch;
    }

    Vector3 Forward => new Vector3(MathF.Sin(_yaw) * MathF.Cos(_pitch), MathF.Sin(_pitch), -MathF.Cos(_yaw) * MathF.Cos(_pitch));

    public void Feed(EditorInput input) => _in = input;

    public void Save()
    {
        try
        {
            _doc.CameraPosition = new[] { _cam.X, _cam.Y, _cam.Z };
            _doc.CameraYaw = _yaw;
            _doc.CameraPitch = _pitch;
            _doc.GridIndex = _gridIndex;
            _doc.Save(_mapPath);
            _savedState = _state;
            _settingsDirty = false;
            SaveHistory();   // undo after reopening (MapEditorScreen.History.cs)
            LessonEvent("save");
        }
        catch (Exception ex)
        {
            Say("save failed: " + ex.Message);
        }
    }

    // writes the arena and returns its room name (null: nothing to play, the reason in the status line)
    public string? CompileForPlay(string folder, bool bots = false)
    {
        if (PlayPublicNext)
        {
            PlayPublicNext = false;
            return CompilePublic(folder, bots);
        }
        if (Unsaved && AutosaveKey != _autosavedState) Autosave(false);   // Q10: a snapshot before every PLAY
        // you start where the aim meets a floor; aimed elsewhere, at the first placed start point (else at the camera)
        MapMarker? first = _doc.Markers.FirstOrDefault(m => m.Kind == MapMarker.Spawn);
        bool onFloor = _hasSel && _selAxis == 1 && _selSide == 1;
        Vector3 spawn = onFloor ? _hitPoint + new Vector3(0, 0.05f, 0) : first != null ? new Vector3(first.X, first.Y + 0.05f, first.Z) : _cam;
        float yaw = !onFloor && first != null ? first.Yaw : _yaw;
        string? refuse = PrePlayCheck(spawn, out string? warn);
        if (refuse == null && MissingFor(PlayMode) is string miss) refuse = $"{PlayMode} needs {miss} (M places it; F6 changes the mode)";
        // Q2: the whole map's check (errors stop PLAY; new warnings show the CHECK list once, F5 again plays)
        refuse ??= CheckBeforePlay();
        if (refuse == "") return null;
        if (refuse != null)
        {
            Say("can't play: " + refuse, 6);
            return null;
        }
        try
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            string room = MapCompiler.Compile(_world, folder, spawn, yaw, _textures, lavaDamage: _doc.LavaDamage, autoPortals: _doc.AutoPortals, bots: bots, markers: _doc.Markers,
                killHeight: _doc.KillHeight, lighting: MapLighting.From(_doc), sky: _doc.Sky, music: _doc.Music, title: _doc.Name);
            LastCompileSeconds = clock.Elapsed.TotalSeconds;
            TakeOverlay(bots);   // survey batch 2: the overlays show what this build found
            if (warn != null) Say("heads-up: " + warn, 6);
            LessonEvent("play");
            return room;
        }
        catch (Exception ex)
        {
            Say("can't play: " + ex.Message, 5);
            Log.Error("MapMaker", ex.ToString());
            return null;
        }
    }

    public double LastCompileSeconds { get; private set; }

    // E3: the host says how long PLAY took (compile to the match's first frame) when it comes back
    public void PlayTimed(double compile, double total) => Say($"last PLAY: ready in {total:0.0} s (map build {compile:0.0} s)", 6);

    // E3 pre-play check (docs/MAP_EDITOR.md 6.1 rule 5): the spawn must not be inside a block and must have a floor under
    // it, else PLAY refuses with the reason; a low ceiling over it only warns
    string? PrePlayCheck(Vector3 spawn, out string? warn)
    {
        warn = null;
        // a point at the hunter's waist (sloped and dented blocks only count when they are whole)
        Vector3 steps = (spawn + new Vector3(0, 0.75f, 0) - BlockWorld.Origin) / BlockWorld.Unit;
        var cell = new Vector3i((int)MathF.Floor(steps.X), (int)MathF.Floor(steps.Y), (int)MathF.Floor(steps.Z));
        if (!BlockWorld.InWorld(cell, 1)) return "the spawn is outside the map's space. Aim at a floor (or fly over one) and press F5 again";
        BlockWorld.Cube leaf = _world.LeafAt(cell).Leaf;
        if (leaf.Solid && leaf.IsFull) return "the spawn is inside a block. Aim at a floor and press F5 again";
        float down = Cast(spawn + new Vector3(0, 0.1f, 0), -Vector3.UnitY);
        if (down < 0) return "there is no floor under the spawn (you'd fall forever). Aim at a floor and press F5 again";
        if (down > 16) warn = $"the floor is {down:0} units below the spawn";
        float up = Cast(spawn + new Vector3(0, 0.1f, 0), Vector3.UnitY);
        if (up >= 0 && up < 1.9f) warn = "the ceiling over the spawn is lower than a standing hunter";
        return null;
    }

    // the distance along d to the nearest face turned towards the ray, -1 = none (blocks, shapes and imported meshes)
    float Cast(Vector3 o, Vector3 d)
    {
        float best = float.MaxValue;
        foreach (BlockMesher.Tri tri in _tris)
        {
            if (Vector3.Dot(tri.Normal, d) >= 0) continue;
            float dist = Intersect(o, d, tri.A, tri.B, tri.C);
            if (dist > 0 && dist < best) best = dist;
        }
        if (_doc.Markers.Count > 0)
        {
            foreach ((MapMarker sm, List<BlockMesher.Tri> tris) in ShapeHits())
            {
                if (!Shown(sm)) continue;
                foreach (BlockMesher.Tri tri in tris)
                {
                    if (Vector3.Dot(tri.Normal, d) >= 0) continue;
                    float dist = Intersect(o, d, tri.A, tri.B, tri.C);
                    if (dist > 0 && dist < best) best = dist;
                }
            }
            // game-arena elements (survey batch 1: an arena base's floor counts as the floor under a start point)
            foreach (ElemHit e in ElementHits())
            {
                if (!Shown(e.M) || !(RayBox(o, d, e.Lo, e.Hi) is float bt && bt < best)) continue;
                foreach ((Vector3 a, Vector3 b, Vector3 c, Vector3 _) in e.Tris)
                {
                    float dist = Intersect2(o, d, a, b, c);
                    if (dist > 0 && dist < best) best = dist;
                }
            }
        }
        return best == float.MaxValue ? -1 : best;
    }

    // ---- per frame ----

    void Update()
    {
        double now = _clock.Elapsed.TotalSeconds;
        float dt = (float)Math.Min(0.1, now - _lastTime);
        _lastTime = now;
        EditorInput i = _in;
        _in.Wheel = 0; _in.GridStep = 0; _in.Home = false; _in.Save = false; _in.LookDx = 0; _in.LookDy = 0;
        _in.Paint = false; _in.Eyedrop = false; _in.FindTex = false; _in.ReplaceTex = false; _in.TextureStep = 0; _in.TestField = false; _in.Undo = false; _in.Redo = false;
        _in.TileStep = 0; _in.FaceTileStep = 0; _in.LavaToggle = false; _in.AutoPortalsToggle = false; _in.Ramp = false; _in.RampLength = 0; _in.RampWidth = 0;
        _in.LavaPit = false; _in.PitSize = 0; _in.PitDraw = false; _in.Window = false; _in.WindowSize = 0;
        _in.PlaceSpawn = false; _in.PlaceItem = false; _in.ItemStep = 0; _in.DeleteMarker = false; _in.PlacePad = false; _in.PlaceTele = false;
        _in.PlaceMode = false; _in.ModeStep = 0; _in.PlayModeStep = 0; _in.SurfStep = 0; _in.PaintSurf = false; _in.ShowSurf = false; _in.KillStep = 0; _in.KillAuto = false;
        _in.AreaPress = false; _in.AreaClear = false;
        _in.Copy = false; _in.Cut = false; _in.PasteBlocks = false; _in.DeleteBlocks = false; _in.ClipRotate = false; _in.ClipMirror = false;
        _in.PlaceLight = false; _in.LightStep = 0; _in.PlaceVolume = false; _in.VolumeStep = 0; _in.PlaceShape = false; _in.ShapeStep = 0; _in.PanelPress = false; _in.Duplicate = false;
        _in.PlaceDecal = false; _in.UvNudgeU = 0; _in.UvNudgeV = 0; _in.UvTurn = 0; _in.UvReset = false; _in.PlaceObject = false; _in.ObjectStep = 0; _in.SavePrefab = false;
        _in.PlaceElement = false; _in.ElementStep = 0; _in.PlaceMesh = false; _in.MeshStep = 0; _in.ConvertMesh = false; _in.HillShapeStep = 0; _in.HillSizeStep = 0;
        _in.StretchAcross = 0; _in.StretchAlong = 0; _in.StretchUp = 0; _in.SizeStep = 0;
        _in.BoxDepth = 0; _in.TurnInPlace = 0; _in.MirrorInPlace = 0; _in.RulerClick = false; _in.SliceClick = false; _in.CarveClick = false; _in.CarvePicked = false;
        _in.NudgeAcross = 0; _in.NudgeAlong = 0; _in.NudgeUp = 0; _in.NudgeFine = false; _in.NudgeRepeat = false;

        if (i.Looking)
        {
            _yaw += i.LookDx * 0.004f;
            _pitch = Math.Clamp(_pitch - i.LookDy * 0.004f, -1.55f, 1.55f);
        }
        var fwd = Forward;
        var flat = new Vector3(MathF.Sin(_yaw), 0, -MathF.Cos(_yaw));
        var right = new Vector3(-flat.Z, 0, flat.X);
        var move = Vector3.Zero;
        if (i.Forward) move += fwd;
        if (i.Back) move -= fwd;
        if (i.Right) move += right;
        if (i.Left) move -= right;
        if (i.Up) move += Vector3.UnitY;
        if (i.Down) move -= Vector3.UnitY;
        if (move.LengthSquared > 0) _cam += move.Normalized() * (i.Fast ? 36 : 12) * dt;
        if (i.Home) HomeCamera();
        if (i.GridStep != 0) _gridIndex = Math.Clamp(_gridIndex + i.GridStep, 0, Grids.Length - 1);
        if (i.Save)
        {
            Save();
            Say("saved");
        }
        if (i.TextureStep != 0 && _textures != null)
        {
            // browse order (by category); "auto" (0) and then the checker sit before the first, "auto" after the last
            int first = _textures.Browse[0].Id, last = _textures.Browse[^1].Id;
            if (_paintTex == 0) _paintTex = i.TextureStep > 0 ? TextureLibrary.Plain : last;
            else if (_paintTex == TextureLibrary.Plain) _paintTex = i.TextureStep > 0 ? first : 0;
            else if (!i.Shift && i.TextureStep > 0 && _paintTex == last) _paintTex = 0;
            else if (!i.Shift && i.TextureStep < 0 && _paintTex == first) _paintTex = TextureLibrary.Plain;
            else _paintTex = _textures.Step(_paintTex, i.TextureStep, i.Shift);
        }
        if (i.TileStep != 0) StepTiling(i.TileStep);
        if (i.LavaToggle)
        {
            _doc.LavaDamage = !_doc.LavaDamage;
            _settingsDirty = true;
            Say(_doc.LavaDamage ? "lava damage ON: lava textures burn like vanilla lava" : "lava damage OFF: lava textures only look like lava", 4);
        }
        if (i.AutoPortalsToggle)
        {
            _doc.AutoPortals = !_doc.AutoPortals;
            _settingsDirty = true;
            Say(_doc.AutoPortals ? "auto room portals ON: doorways split the map into rooms the game culls"
                : "auto room portals OFF: only placed Room portal volumes split the map", 4);
        }

        if (i.RampLength != 0 || i.RampWidth != 0)
        {
            _rampLength = (_rampLength + i.RampLength + RampSlopes.Length) % RampSlopes.Length;
            _rampWidth = (_rampWidth + i.RampWidth + RampWidths.Length) % RampWidths.Length;
            Say($"ramp: {RampName}");
        }
        if (i.PitSize != 0)
        {
            _pitSize = (_pitSize + i.PitSize + PitSizes.Length) % PitSizes.Length;
            Say($"lava pit: {PitName}");
        }
        if (i.WindowSize != 0)
        {
            _windowSize = (_windowSize + i.WindowSize + WindowSizes.Length) % WindowSizes.Length;
            Say($"window: {WindowName}");
        }

        if (i.ItemStep != 0)
        {
            _pickup = (_pickup + i.ItemStep + Pickups.Length) % Pickups.Length;
            Say($"B places: {Pickups[_pickup].Name}");
        }

        if (i.Undo) Undo();
        else if (i.Redo) Redo();
        if (i.TestField && DevTools)   // F9 test pillars: developer mode only
        {
            (byte[]? before, long v) = BeginEdit(false);
            AddTestField();
            EndEdit(before, v, false, "test field");
        }
        Remesh();
        Pick(i);
        UpdateHandles(ref i);   // survey batch 2: the area box's handles take a press on them first
        UpdateSolidHandles(ref i);   // B2: then the picked free solid's corner / edge / face handles
        UpdateSelect(ref i);
        if (i.NudgeAcross != 0 || i.NudgeAlong != 0 || i.NudgeUp != 0) NudgePicked(i.NudgeAcross, i.NudgeAlong, i.NudgeUp, i.NudgeFine, i.NudgeRepeat);   // Nudge.cs
        if (i.RulerClick) RulerClick();
        UpdateSlice(i);
        UpdateCarve(i);   // B3
        if (i.Eyedrop && _hasSel && _textures != null) _paintTex = _selTex;
        if (i.FindTex || i.ReplaceTex) FindClick(i.ReplaceTex);
        UpdateArea(i);
        UpdatePitDraw(i);   // PitDraw.cs
        UpdateClip(i);
        if (i.BoxDepth != 0 && !_hasArea && _hover?.Kind == MapMarker.Shape) ShapeBend(i, i.BoxDepth);   // Q5: Alt+wheel on a shape bends an edge
        else if (i.BoxDepth != 0 && !SculptHill(i, i.BoxDepth)) StepBoxDepth(i.BoxDepth);   // E8: no area, on a floor: the hill brush
        if (i.TurnInPlace != 0) TurnInPlace(i.TurnInPlace, -1);
        if (i.MirrorInPlace != 0) TurnInPlace(0, i.MirrorInPlace == 1 ? 0 : 2);
        if (_aim != null && i.Paint)
        {
            SetAimSpot();
            i.Paint = false;
        }
        if (i.Paint && (InArea() || OnAreaHill()))
        {
            PaintAreaFaces(i.Shift, OnAreaHill());
            i.Paint = false;
        }
        if (i.Paint && _hasSel && !i.Shift && _selTex == _paintTex)
            Say($"this face is {PaintName} already: pick another texture with , and . (or PAINT > Texture, or middle click a face)", 4);
        else if (i.Paint && _hasSel)
        {
            int pg = Grids[_gridIndex];
            (byte[]? before, long v) = BeginEdit(false);
            bool ok = i.Shift ? _world.PaintCell(_selCell, pg, -1, 0, _paintTex) : _world.PaintCell(_selCell, pg, _selAxis, _selSide, _paintTex);
            EndEdit(before, v, false, "paint");
            if (ok)
            {
                Remesh();
                Pick(i);
            }
        }
        if (i.FaceTileStep != 0 && _hasSel && _selShape == null) StepFaceTiling(i.FaceTileStep, i.Shift);
        else if (i.FaceTileStep != 0 && _hasSel && _selShape?.IsSolid == true) StepSolidFaceTiling(i.FaceTileStep, i.Shift);   // B4
        if (i.SurfStep != 0)
        {
            _surf = (_surf + i.SurfStep + Surfaces.Length) % Surfaces.Length;
            Say($"V paints: {Surfaces[_surf].Name}", 4);
        }
        if (i.PaintSurf && _hasSel && _selShape == null) PaintSurface(i.Shift);
        else if (i.PaintSurf && _hasSel && _selShape?.IsSolid == true) BrushSolidFace();   // B1: V on a free solid's face
        if (i.ShowSurf) ToggleShowSurfaces();
        if (i.KillStep != 0 || i.KillAuto) StepKillHeight(i.KillStep, i.KillAuto);
        if (i.Ramp && _hasSel) PlaceRamp();
        if (i.LavaPit && _hasSel && _selShape == null) PlaceLavaPit();
        if (i.Window && _hasSel && _selShape == null) PlaceWindow();
        // owner 2026-11-30: "it didnt provide any error when it wasnt working on a free solid"
        else if (i.Window && _hasSel) Say("window: G only works on walls made of blocks, not on free solids or shapes (BUILD > Carve with a solid cuts an opening in one)", 6);
        else if (i.Window) Say("window: aim at a wall made of blocks");
        if (i.PlaceSpawn) PlaceMarker(MapMarker.Spawn);
        if (i.PlaceItem) PlaceMarker(MapMarker.Item);
        if (i.DeleteMarker) DeleteMarker();
        if (i.PlacePad) PlaceAimed(MapMarker.Pad);
        if (i.PlaceTele) PlaceAimed(MapMarker.Tele);
        if (i.PlaceMode) PlaceModeMark();
        if (i.PlaceLight) PlaceLight();
        if (i.PlaceVolume) PlaceVolume();
        if (i.VolumeStep != 0) Choose(Setting.VolumeType, (_volType + i.VolumeStep + MapMarker.VolTypes) % MapMarker.VolTypes);
        if (i.PlaceShape) PlaceShape();
        if (i.PlaceDecal) PlaceDecal();
        if (i.PlaceObject) PlaceObject();
        if (i.SavePrefab) StartPrefabSave();
        if (i.PlaceElement) PlaceElement();
        if (i.ElementStep != 0)
        {
            if (DevTools) ChooseElementPart(_elemPart + i.ElementStep);
            else ChooseStarter(_starter + i.ElementStep);
        }
        if (i.PlaceMesh) PlaceMesh();
        if (i.MeshStep != 0) ChooseMeshFile(_meshFile + i.MeshStep);
        if (i.ConvertMesh) ConvertLastMesh();
        if (i.HillShapeStep != 0) ChooseHillShape(_hillShape + i.HillShapeStep);
        if (i.HillSizeStep != 0) ChooseHillSize(_hillSize + i.HillSizeStep);
        if (i.ObjectStep != 0) Choose(Setting.ObjectType, (Math.Max(0, Array.IndexOf(MapMarker.EditorObjectTypes, _objType)) + i.ObjectStep + MapMarker.EditorObjectTypes.Length) % MapMarker.EditorObjectTypes.Length);
        if (i.UvNudgeU != 0 || i.UvNudgeV != 0 || i.UvTurn != 0 || i.UvReset) NudgeFace(i.UvNudgeU, i.UvNudgeV, i.UvTurn, i.UvReset);
        if (i.ShapeStep != 0) Choose(Setting.ShapeType, (_shapeType + i.ShapeStep + MapMarker.ShapeTypes) % MapMarker.ShapeTypes);
        if (i.LightStep != 0) Choose(Setting.LightColor, (_lightColor + i.LightStep + MapLighting.Colors.Length) % MapLighting.Colors.Length);
        if (i.ModeStep != 0)
        {
            _modeMark = (_modeMark + i.ModeStep + ModeMarks.Length) % ModeMarks.Length;
            Say($"M places: {ModeMarks[_modeMark].Name}");
        }
        if (i.PlayModeStep != 0)
        {
            _playMode = (_playMode + i.PlayModeStep + PlayModes.Length) % PlayModes.Length;
            Say($"F5 plays the map in {PlayMode}" + (MissingFor(PlayMode) is string miss ? $" (needs {miss} first)" : ""));
        }
        if (i.Wheel != 0 && AreaHasWheel) AreaWheel(i);
        else if (i.Wheel != 0 && !i.Alt && _hover?.Kind == MapMarker.Shape && !BlockTool) ShapeWheel(i);   // Q5: a hovered shape takes the wheel (not with BUILD > Add / Remove a block)
        else if (i.Wheel != 0 && _hasSel)
        {
            (byte[]? before, long v) = BeginEdit(true);
            for (int n = 0; n < Math.Abs(i.Wheel); n++)
            {
                Edit(i, i.Wheel > 0);
                Remesh();
                Pick(i);
                if (!_hasSel) break;
            }
            EndEdit(before, v, true, i.Wheel > 0 ? "add blocks" : "remove blocks");
        }
    }

    string RampName
    {
        get
        {
            return $"{SlopeName(RampSlopes[_rampLength])}, {RampWidths[_rampWidth]} wide";
        }
    }

    // R: aimed at a floor, a ramp starting on it and rising away from the camera; aimed at a wall, a ramp leading up to the
    // top of the aimed cell. One cell of the grid high (a steep one 2-4): a bigger grid makes a bigger ramp. All of it is
    // the plain checker until painted, slope too (owner 2026-11-29 [6d34a35d] asked why a ramp's top took the floor's
    // texture; until then the slope copied the aimed floor, against the 11-26 "i wanted everything to stay that
    // checkerboard gray until its actually painted").
    void PlaceRamp()
    {
        int g = Grids[_gridIndex];
        (int rise, int len) = RampSlopes[_rampLength];
        int width = RampWidths[_rampWidth];
        int axis, dir;
        Vector3i low;
        if (_selAxis == 1)
        {
            if (_selSide == 0)
            {
                Say("ramps: aim at a floor or at the side of a ledge");
                return;
            }
            var flat = new Vector3(MathF.Sin(_yaw), 0, -MathF.Cos(_yaw));
            axis = MathF.Abs(flat.X) > MathF.Abs(flat.Z) ? 0 : 2;
            dir = flat[axis] > 0 ? 1 : -1;
            low = _selCell + new Vector3i(0, g, 0);
        }
        else
        {
            // the cell in front of the wall is the ramp's high end; it rises toward the wall
            axis = _selAxis;
            int outward = _selSide == 1 ? 1 : -1;
            dir = -outward;
            low = _selCell;
            low[axis] += outward * g * len;
            low.Y -= (rise - 1) * g;   // a steep one still tops out at the aimed cell
        }
        (byte[]? before, long v) = BeginEdit(false);
        bool ok = _world.Ramp(low, g, axis, dir, len, width, TextureLibrary.Plain, TextureLibrary.Plain, rise);
        EndEdit(before, v, false, "ramp");
        if (!ok)
        {
            Say("no room for the ramp there");
            return;
        }
        Remesh();
        Say($"ramp placed: {RampName}");
    }

    string PitName => $"{PitSizes[_pitSize]}x{PitSizes[_pitSize]}";
    string WindowName => $"{WindowSizes[_windowSize].W} wide x {WindowSizes[_windowSize].H} high";
    static string GlassName(int steps) => steps == 0 ? "as thick as the wall" : $"{steps * BlockWorld.Unit:0.##} unit{(steps * BlockWorld.Unit == 1 ? "" : "s")} thick";

    // the paint texture when it is of the wanted kind, else the library's default one (Lava 8, Glass 61)
    int ElementTex(Func<TextureLibrary.Entry, bool> kind, int fallback)
    {
        TextureLibrary.Entry? e = _paintTex > 0 ? _textures?.Get(_paintTex) : null;
        return e != null && kind(e) ? _paintTex : fallback;
    }

    // L: a pit one grid cell deep dug round the aimed floor cell, lava at the bottom; the floor around it slopes down to
    // the lava and keeps its texture. The paint texture is used when it is a lava one.
    // at / g: the floor cell and grid (the Lava pit tool's click, from its press: MapEditorScreen.PitDraw.cs); else the aim's
    void PlaceLavaPit(Vector3i? at = null, int g = 0)
    {
        if (at == null && (_selAxis != 1 || _selSide != 1))
        {
            Say("lava pit: aim at a floor");
            return;
        }
        if (g <= 0) g = Grids[_gridIndex];
        (byte[]? before, long v) = BeginEdit(false);
        bool ok = _world.LavaPit(at ?? _selCell, g, PitSizes[_pitSize], ElementTex(e => e.Terrain == MphRead.Terrain.Lava, 8), TextureLibrary.Plain);
        EndEdit(before, v, false, "lava pit");
        if (!ok)
        {
            Say("no room for a lava pit there");
            return;
        }
        Remesh();
        Say($"lava pit dug: {PitName}" + (_doc.LavaDamage ? "" : " (lava damage is off: H)"));
    }

    // G: the aimed wall cells turn to glass through the wall (as thick as the wall, or a slab: BUILD > Window glass). The
    // paint texture is used when it is a glass one.
    void PlaceWindow()
    {
        if (_selAxis == 1)
        {
            Say("window: aim at a wall");
            return;
        }
        int g = Grids[_gridIndex];
        (int w, int h) = WindowSizes[_windowSize];
        // owner 2026-11-26: "if the wall is too thick for the window to be placed have an alert"; a window that stops part
        // way leaves wall behind its glass, so it isn't see-through
        if (_world.WindowTooThick(_selCell, g, _selAxis, _selSide, w, h) > 0)
        {
            Say($"window: the wall is too thick here (over {8 * g * BlockWorld.Unit:0.##} units at this grid); the glass wouldn't reach through. Pick a bigger grid, thin the wall, or aim at a thinner one", 6);
            return;
        }
        (byte[]? before, long v) = BeginEdit(false);
        bool ok = _world.Window(_selCell, g, _selAxis, _selSide, w, h, ElementTex(e => e.Category == TextureLibrary.Category.Glass, 61), GlassThicks[_glassThick]);
        EndEdit(before, v, false, "window");
        if (!ok)
        {
            Say("no wall there for a window");
            return;
        }
        Remesh();
        Say($"window: {WindowName}, glass {GlassName(GlassThicks[_glassThick])} (BUILD > Window glass)");
    }

    // = / -: the paint texture tiles bigger or smaller everywhere it is used (stored in the map)
    void StepTiling(int step)
    {
        TextureLibrary.Entry? e = _paintTex > 0 ? _textures?.Get(_paintTex) : null;
        if (e == null)
        {
            Say("pick a texture first (, .) to change its tiling");
            return;
        }
        e.Scale = TextureLibrary.StepScale(e.Scale, step);
        if (MathF.Abs(e.Scale - e.DefaultScale) < 0.001f) _doc.TextureScale.Remove(e.Id);
        else _doc.TextureScale[e.Id] = e.Scale;
        _settingsDirty = true;
        _meshedVersion = -1;
        Say($"{e.Name}: one repeat covers {e.Scale:0.##} units" + (_doc.TextureScale.ContainsKey(e.Id) ? "" : " (default)"));
    }

    // Ctrl+= / Ctrl+-: only the aimed face (Shift: the aimed block) tiles bigger or smaller, stepping from its current
    // tiling; a face back at its texture's map-wide tiling follows that one again
    void StepFaceTiling(int step, bool block)
    {
        if (_textures == null)
        {
            Say("tiling needs textures (import the game first)");
            return;
        }
        int g = Grids[_gridIndex];
        float shown = -1;
        byte Tile(BlockWorld.Cube c, int f)
        {
            int id = c.Tex[f];
            TextureLibrary.Entry? e = _textures.Get(id != 0 ? id : TextureLibrary.AutoFor(BlockMesher.AxisNormal(f / 2, f % 2)));
            if (e == null) return c.Tile[f];
            float scale = TextureLibrary.StepScale(BlockMesher.FaceScale(e, c.Tile[f]), step);
            if (shown < 0) shown = scale;
            if (MathF.Abs(scale - e.Scale) < 0.001f) return 0;
            return (byte)(Array.FindIndex(TextureLibrary.ScaleSteps, x => MathF.Abs(x - scale) < 0.001f) + 1);
        }
        (byte[]? before, long v) = BeginEdit(false);
        bool ok = block ? _world.TileCell(_selCell, g, -1, 0, Tile) : _world.TileCell(_selCell, g, _selAxis, _selSide, Tile);
        EndEdit(before, v, false, "face tiling");
        if (!ok || shown < 0)
        {
            Say("nothing to tile there");
            return;
        }
        Remesh();
        Say($"{(block ? "this block" : "this face")}: one repeat covers {shown:0.##} units");
    }

    // ---- E4 start points and pickups ----

    // K / B: a start point (facing the way the camera looks) or a pickup on the aimed floor
    void PlaceMarker(string kind)
    {
        bool spawn = kind == MapMarker.Spawn;
        if (!_hasSel || _selAxis != 1 || _selSide != 1)
        {
            Say(spawn ? "start points go on a floor: aim at one" : "pickups go on a floor: aim at one");
            return;
        }
        int count = _doc.Markers.Count(m => m.Kind == kind);
        if (count >= (spawn ? SpawnMax : PickupMax))
        {
            Say($"that's the most {(spawn ? "start points" : "pickups")} a map can have ({count}); X deletes one");
            return;
        }
        if (_doc.Markers.Any(m => (MarkerPos(m) - _hitPoint).Length < 1))
        {
            Say("something is already there (X deletes it)");
            return;
        }
        float up = Cast(_hitPoint + new Vector3(0, 0.1f, 0), Vector3.UnitY);
        if (spawn && up >= 0 && up < 1.9f)
        {
            Say("no room to stand there (the ceiling is too low)");
            return;
        }
        (byte[]? before, long v) = BeginEdit(false);
        _doc.Markers.Add(new MapMarker
        {
            Kind = kind, ItemType = spawn ? 0 : (int)Pickups[_pickup].Item,
            X = Spot.X, Y = Spot.Y, Z = Spot.Z, Yaw = spawn ? _yaw : 0,
        });
        _markerVersion++;
        EndEdit(before, v, false, $"place {kind}");
        Say(spawn ? $"start point {count + 1} placed (F5 starts you at the aimed floor, or at the first start point when you aim elsewhere)"
            : $"pickup placed: {Pickups[_pickup].Name} ({count + 1} pickups)");
    }

    // X: the start point or pickup nearest the aimed point (within 2 units)
    void DeleteMarker()
    {
        // a shape under the cursor goes first (the aimed floor point is behind it)
        MapMarker? near = _hover?.Kind is MapMarker.Shape or MapMarker.Decal or MapMarker.Object or MapMarker.Element or MapMarker.Mesh ? _hover : _hasSel ? _doc.Markers.MinBy(m => MarkerDistance(m, _hitPoint)) : null;
        if (near == null || near != _hover && MarkerDistance(near, _hitPoint) > 2)
        {
            Say("X: aim at a shape, or the floor under a start point, pickup, pad, teleporter (either end) or mode marker, to delete it");
            return;
        }
        (byte[]? before, long v) = BeginEdit(false);
        _doc.Markers.Remove(near);
        UnlinkObject(near);
        if (_aim == near) _aim = null;
        _markerVersion++;
        EndEdit(before, v, false, "delete an object");
        Say(near.Kind switch
        {
            MapMarker.Spawn => "start point deleted",
            MapMarker.Flag or MapMarker.Octo or MapMarker.Drop or MapMarker.Node or MapMarker.Defend => $"{ModeMarkName(near)} deleted",
            MapMarker.Pad => "jump pad deleted",
            MapMarker.Tele => "teleporter deleted",
            MapMarker.Light => "light deleted",
            MapMarker.Volume => $"{VolumeName(near.ItemType)} deleted",
            MapMarker.Shape => $"{ShapeName(near.ItemType)} deleted",
            MapMarker.Decal => "decal deleted",
            MapMarker.Element => "element deleted",
            MapMarker.Mesh => $"mesh piece deleted ({MeshPieceName(near)}; its import's panel deletes the rest)",
            MapMarker.Object => $"{ObjTypeName(near.ItemType).ToLowerInvariant()} {near.Id} deleted",
            _ => $"pickup deleted ({PickupName(near.ItemType)})",
        });
    }

    static Vector3 MarkerPos(MapMarker m) => new(m.X, m.Y, m.Z);

    // ---- E4 mode markers ----

    static string? ModeMarkName(MapMarker m)
    {
        foreach ((string kind, int team, string name) in ModeMarks)
        {
            if (m.Kind == kind && (kind != MapMarker.Flag || m.ItemType == team)) return name;
        }
        return null;
    }

    // M: the chosen mode marker on the aimed floor; the one-of-a-kind ones (each flag, the octolith, the drop-off, the
    // Defender ring) move there when already placed
    void PlaceModeMark()
    {
        (string kind, int team, string name) = ModeMarks[_modeMark];
        if (!_hasSel || _selAxis != 1 || _selSide != 1)
        {
            Say("mode markers go on a floor: aim at one");
            return;
        }
        bool unique = kind != MapMarker.Node;
        MapMarker? same = unique ? _doc.Markers.FirstOrDefault(m => m.Kind == kind && (kind != MapMarker.Flag || m.ItemType == team)) : null;
        if (!unique && _doc.Markers.Count(m => m.Kind == kind) >= NodeMax)
        {
            Say($"that's the most nodes a map can have ({NodeMax}); X deletes one");
            return;
        }
        if (_doc.Markers.Any(m => m != same && (MarkerPos(m) - _hitPoint).Length < 1))
        {
            Say("something is already there (X deletes it)");
            return;
        }
        (byte[]? before, long v) = BeginEdit(false);
        Vector3 at = Spot;   // Object snap
        if (same != null) { same.X = at.X; same.Y = at.Y; same.Z = at.Z; }
        else _doc.Markers.Add(new MapMarker { Kind = kind, ItemType = team, X = at.X, Y = at.Y, Z = at.Z });
        _markerVersion++;
        EndEdit(before, v, false, "mode mark");
        MphRead.GameMode mode = ModeOf(kind);
        Say((same != null ? $"{name} moved here" : $"{name} placed") + (MissingFor(mode) is string miss ? $" - {mode} still needs {miss}" : $" - {mode} is ready (F6 picks the mode F5 plays)"));
    }

    static MphRead.GameMode ModeOf(string kind) => kind switch
    {
        MapMarker.Flag => MphRead.GameMode.Capture,
        MapMarker.Octo or MapMarker.Drop => MphRead.GameMode.Bounty,
        MapMarker.Node => MphRead.GameMode.Nodes,
        _ => MphRead.GameMode.Defender,
    };

    // what a mode still lacks on this map (null = ready to play)
    string? MissingFor(MphRead.GameMode mode)
    {
        bool Has(string kind, int team = -1) => _doc.Markers.Any(m => m.Kind == kind && (team < 0 || m.ItemType == team));
        return mode switch
        {
            MphRead.GameMode.Capture => !Has(MapMarker.Flag, 0) ? "an orange flag" : !Has(MapMarker.Flag, 1) ? "a green flag" : null,
            MphRead.GameMode.Bounty => !Has(MapMarker.Octo) ? "an octolith" : !Has(MapMarker.Drop) ? "a drop-off" : null,
            MphRead.GameMode.Nodes => !Has(MapMarker.Node) ? "a node" : null,
            MphRead.GameMode.Defender => !Has(MapMarker.Defend) ? "a Defender ring" : null,
            _ => null,
        };
    }

    static Vector3 MarkerTarget(MapMarker m) => new(m.TX, m.TY, m.TZ);

    // pads and teleporters can be picked by either end
    static float MarkerDistance(MapMarker m, Vector3 p)
    {
        float d = (MarkerPos(m) - p).Length;
        if (m.Kind == MapMarker.Object && m.ItemType != MapMarker.ObjPlatform) d = (ObjectMiddle(m) with { Y = m.Y } - p).Length;
        return m.Kind is MapMarker.Pad or MapMarker.Tele || m.Kind == MapMarker.Object && m.ItemType == MapMarker.ObjPlatform
            ? MathF.Min(d, (MarkerTarget(m) - p).Length) : d;
    }

    // ---- E4 jump pads and teleporters ----

    // J / T: a pad or teleporter on the aimed floor, aimed at itself until the maker clicks its spot; on an existing one,
    // aim it again; pressed again while aiming, done
    void PlaceAimed(string kind)
    {
        bool pad = kind == MapMarker.Pad;
        string name = pad ? "jump pad" : "teleporter";
        if (_aim != null)
        {
            bool same = _aim.Kind == kind;
            Say($"{(_aim.Kind == MapMarker.Pad ? "jump pad" : "teleporter")} done");
            _aim = null;
            if (same) return;
        }
        MapMarker? old = _hasSel ? _doc.Markers.FirstOrDefault(m => m.Kind == kind && (MarkerPos(m) - _hitPoint).Length < 1.5f) : null;
        if (old != null)
        {
            _aim = old;
            Say($"aiming the {name}: click a floor");
            return;
        }
        if (!_hasSel || _selAxis != 1 || _selSide != 1)
        {
            Say($"a {name} goes on a floor: aim at one");
            return;
        }
        int count = _doc.Markers.Count(m => m.Kind == kind);
        if (count >= (pad ? PadMax : TeleMax))
        {
            Say($"that's the most {name}s a map can have ({count}); X deletes one");
            return;
        }
        if (_doc.Markers.Any(m => (MarkerPos(m) - _hitPoint).Length < 1.5f))
        {
            Say("something is already there (X deletes it)");
            return;
        }
        float up = Cast(_hitPoint + new Vector3(0, 0.1f, 0), Vector3.UnitY);
        if (up >= 0 && up < 2.5f)
        {
            Say($"no room for a {name} there (the ceiling is too low)");
            return;
        }
        Vector3 at = Spot;   // Object snap
        var m = new MapMarker { Kind = kind, X = at.X, Y = at.Y, Z = at.Z, TX = at.X, TY = at.Y, TZ = at.Z, Yaw = _yaw };
        (byte[]? before, long v) = BeginEdit(false);
        _doc.Markers.Add(m);
        _markerVersion++;
        EndEdit(before, v, false, $"place {kind}");
        _aim = m;
        Say(pad ? "jump pad placed: now click the floor it should land you on" : "teleporter placed: now click the floor it should put you on");
    }

    // a click while aiming: the aimed floor becomes the pad's landing spot / the teleporter's exit (its own undo step)
    void SetAimSpot()
    {
        MapMarker m = _aim!;
        if (m.Kind == MapMarker.Light)
        {
            AimLightAt(m);
            return;
        }
        if (m.Kind == MapMarker.Object)
        {
            SetObjectAim(m);
            return;
        }
        bool pad = m.Kind == MapMarker.Pad;
        if (!_hasSel || _selAxis != 1 || _selSide != 1)
        {
            Say("aim at a floor and click");
            return;
        }
        if (!pad && (_hitPoint - MarkerPos(m)).Length < 2.5f)
        {
            Say("the exit has to be away from the teleporter (or you'd land straight back on it)");
            return;
        }
        if (!pad && Cast(_hitPoint + new Vector3(0, 0.1f, 0), Vector3.UnitY) is float up && up >= 0 && up < 1.9f)
        {
            Say("no room to stand there (the ceiling is too low)");
            return;
        }
        (byte[]? before, long v) = BeginEdit(false);
        int index = _doc.Markers.IndexOf(m);
        (m.TX, m.TY, m.TZ) = (Spot.X, Spot.Y, Spot.Z);   // Object snap
        if (!pad) m.Yaw = _yaw;
        _markerVersion++;
        EndEdit(before, v, false, "aim spot");
        if (!pad)
        {
            Say("teleporter exit set (it faces the way the camera looks); click again to move it, T = done");
            return;
        }
        MapPads.Launch l = MapPads.Solve(MarkerPos(m), MarkerTarget(m));
        Say(l.TooFar ? "too far for a jump pad: it won't be built into the map (pick a nearer spot)"
            : ArcBlocked(l.Arc) ? "landing spot set, but something is in the way of the arc (red); click again to move it, J = done"
            : "landing spot set; click again to move it, J = done");
    }

    // a block in the way of the flight (checked a segment at a time)
    bool ArcBlocked(List<Vector3> arc)
    {
        for (int k = 3; k + 1 < arc.Count; k++)
        {
            Vector3 d = arc[k + 1] - arc[k];
            float len = d.Length;
            if (len < 1e-4f) continue;
            float hit = Cast(arc[k] + new Vector3(0, 0.5f, 0), d / len);
            if (hit >= 0 && hit < len) return true;
        }
        return false;
    }

    static string PickupName(int item)
    {
        foreach ((MphRead.ItemType it, string name) in Pickups)
        {
            if ((int)it == item) return name;
        }
        return $"item {item}";
    }

    // start points: a post with an arrow the way you face; pickups: a diamond coloured by kind
    void MarkerLines(List<float> lines)
    {
        foreach (MapMarker m in _doc.Markers)
        {
            if (!Shown(m)) continue;   // survey batch 2: a hidden layer
            Vector3 p = MarkerPos(m);
            if (m.Kind is MapMarker.Pad or MapMarker.Tele)
            {
                AimedLines(lines, m);
                continue;
            }
            if (ModeMarkName(m) != null)
            {
                ModeMarkLines(lines, m);
                continue;
            }
            if (m.Kind == MapMarker.Light)
            {
                LightMarkLines(lines, m);
                continue;
            }
            if (m.Kind == MapMarker.Volume)
            {
                VolumeMarkLines(lines, m);
                continue;
            }
            if (m.Kind == MapMarker.Object)
            {
                ObjectMarkLines(lines, m);
                continue;
            }
            if (m.Kind == MapMarker.Shape)
            {
                ShapeMarkLines(lines, m);
                continue;
            }
            if (m.Kind == MapMarker.Decal) continue;   // Q6: the picture shows itself (picked or hovered it gets an outline)
            if (m.Kind == MapMarker.Element)
            {
                ElementMarkLines(lines, m);   // Q9: the piece shows itself; one that can't be read is a red cross
                continue;
            }
            if (m.Kind == MapMarker.Mesh)
            {
                MeshMarkLines(lines, m);   // E7a: drawn with the blocks; hidden / invisible pieces show their box
                continue;
            }
            if (m.Kind == MapMarker.Spawn)
            {
                var c = new Vector3(0.3f, 0.9f, 1);
                var f = new Vector3(MathF.Sin(m.Yaw), 0, -MathF.Cos(m.Yaw));
                var r = new Vector3(-f.Z, 0, f.X);
                Vector3 head = p + new Vector3(0, 1.6f, 0), foot = p + new Vector3(0, 0.02f, 0);
                Line(lines, p, head, c);
                Line(lines, foot - r * 0.5f, foot + r * 0.5f, c);
                Line(lines, head, head + f, c);
                Line(lines, head + f, head + f * 0.7f + r * 0.25f, c);
                Line(lines, head + f, head + f * 0.7f - r * 0.25f, c);
                continue;
            }
            Vector3 col = (MphRead.ItemType)m.ItemType switch
            {
                MphRead.ItemType.HealthSmall or MphRead.ItemType.HealthMedium or MphRead.ItemType.HealthBig => new Vector3(0.3f, 1, 0.3f),
                MphRead.ItemType.MissileSmall or MphRead.ItemType.MissileBig => new Vector3(1, 0.55f, 0.2f),
                MphRead.ItemType.UASmall or MphRead.ItemType.UABig => new Vector3(1, 1, 0.3f),
                MphRead.ItemType.DoubleDamage or MphRead.ItemType.Cloak or MphRead.ItemType.Deathalt => new Vector3(1, 0.3f, 0.3f),
                _ => new Vector3(0.8f, 0.4f, 1),
            };
            Vector3 o = p + new Vector3(0, 0.6f, 0);
            const float s = 0.4f;
            Vector3[] tips = { o + new Vector3(s, 0, 0), o + new Vector3(0, 0, s), o - new Vector3(s, 0, 0), o - new Vector3(0, 0, s) };
            for (int k = 0; k < 4; k++)
            {
                Line(lines, tips[k], tips[(k + 1) % 4], col);
                Line(lines, tips[k], o + new Vector3(0, s, 0), col);
                Line(lines, tips[k], o - new Vector3(0, s, 0), col);
            }
            Line(lines, p, o - new Vector3(0, s, 0), col * 0.6f);
        }
    }

    // a pad: a ring, the dotted flight (yellow; red when blocked or too far) and a cross where it lands; a teleporter: a
    // purple ring and post, a dashed line to the exit and the exit's post with an arrow the way you face. While aiming, the
    // arc / line follows the aimed floor.
    void AimedLines(List<float> lines, MapMarker m)
    {
        Vector3 p = MarkerPos(m) + new Vector3(0, 0.03f, 0);
        Vector3 t = MarkerTarget(m);
        float yaw = m.Yaw;
        if (_aim == m && _hasSel && _selAxis == 1 && _selSide == 1)
        {
            t = _hitPoint;
            if (m.Kind == MapMarker.Tele) yaw = _yaw;
        }
        t += new Vector3(0, 0.03f, 0);
        bool aiming = _aim == m;
        if (m.Kind == MapMarker.Pad)
        {
            MapPads.Launch l = MapPads.Solve(MarkerPos(m), t);
            bool bad = l.TooFar || ArcBlocked(l.Arc);
            var ring = aiming ? new Vector3(1, 1, 1) : new Vector3(1, 0.85f, 0.2f);
            Ring(lines, p, MapPads.PadRadius, ring);
            Ring(lines, p, MapPads.PadRadius * 0.5f, ring);
            if ((t - p).Length < 0.1f) return;
            var col = bad ? new Vector3(1, 0.25f, 0.2f) : new Vector3(1, 0.85f, 0.2f);
            for (int k = 0; k + 1 < l.Arc.Count; k += 2) Line(lines, l.Arc[k] + new Vector3(0, 0.5f, 0), l.Arc[k + 1] + new Vector3(0, 0.5f, 0), col);
            Line(lines, t - new Vector3(0.5f, 0, 0), t + new Vector3(0.5f, 0, 0), col);
            Line(lines, t - new Vector3(0, 0, 0.5f), t + new Vector3(0, 0, 0.5f), col);
            return;
        }
        var c = aiming ? new Vector3(1, 1, 1) : new Vector3(0.75f, 0.35f, 1);
        Ring(lines, p, 1, c);
        Line(lines, p, p + new Vector3(0, 2, 0), c);
        if ((t - p).Length < 0.1f) return;
        Vector3 a = p + new Vector3(0, 1, 0), b = t + new Vector3(0, 1, 0);
        for (int k = 0; k < 20; k += 2) Line(lines, Vector3.Lerp(a, b, k / 20f), Vector3.Lerp(a, b, (k + 1) / 20f), c * 0.8f);
        var f = new Vector3(MathF.Sin(yaw), 0, -MathF.Cos(yaw));
        var r = new Vector3(-f.Z, 0, f.X);
        Vector3 head = t + new Vector3(0, 1.6f, 0);
        Line(lines, t, head, c);
        Line(lines, head, head + f, c);
        Line(lines, head + f, head + f * 0.7f + r * 0.25f, c);
        Line(lines, head + f, head + f * 0.7f - r * 0.25f, c);
    }

    // a Capture flag: a post with a pennant in its team's colour and its base's ring; the Bounty octolith: a white diamond
    // over a ring, the drop-off: a ring with a cross; a node / the Defender ring: its real size, with a short post
    static void ModeMarkLines(List<float> lines, MapMarker m)
    {
        Vector3 p = MarkerPos(m), foot = p + new Vector3(0, 0.03f, 0);
        switch (m.Kind)
        {
        case MapMarker.Flag:
        {
            Vector3 c = m.ItemType == 0 ? new Vector3(1, 0.55f, 0.1f) : new Vector3(0.3f, 1, 0.3f);
            Vector3 top = p + new Vector3(0, 2.2f, 0), mid = p + new Vector3(0, 1.6f, 0), tip = p + new Vector3(0.8f, 1.9f, 0);
            Line(lines, p, top, c);
            Line(lines, top, tip, c);
            Line(lines, tip, mid, c);
            Ring(lines, foot, 1, c);
            break;
        }
        case MapMarker.Octo:
        {
            var c = new Vector3(1, 1, 1);
            Vector3 o = p + new Vector3(0, 1.2f, 0);
            const float s = 0.5f;
            Vector3[] tips = { o + new Vector3(s, 0, 0), o + new Vector3(0, 0, s), o - new Vector3(s, 0, 0), o - new Vector3(0, 0, s) };
            for (int k = 0; k < 4; k++)
            {
                Line(lines, tips[k], tips[(k + 1) % 4], c);
                Line(lines, tips[k], o + new Vector3(0, s * 1.4f, 0), c);
                Line(lines, tips[k], o - new Vector3(0, s * 1.4f, 0), c);
            }
            Ring(lines, foot, 1, c);
            break;
        }
        case MapMarker.Drop:
        {
            var c = new Vector3(0.3f, 0.8f, 1);
            Ring(lines, foot, 1, c);
            Line(lines, foot - new Vector3(0.7f, 0, 0.7f), foot + new Vector3(0.7f, 0, 0.7f), c);
            Line(lines, foot - new Vector3(0.7f, 0, -0.7f), foot + new Vector3(0.7f, 0, -0.7f), c);
            Line(lines, p, p + new Vector3(0, 1.5f, 0), c);
            break;
        }
        default:
        {
            bool node = m.Kind == MapMarker.Node;
            Vector3 c = node ? new Vector3(0.4f, 0.6f, 1) : new Vector3(1, 0.35f, 0.85f);
            float r = node ? MapCompiler.NodeRadius : MapCompiler.DefendRadius;
            Ring(lines, foot, r, c);
            Ring(lines, foot + new Vector3(0, 0.5f, 0), r, c * 0.5f);
            Line(lines, p, p + new Vector3(0, 1.2f, 0), c);
            break;
        }
        }
    }

    static void Ring(List<float> lines, Vector3 o, float radius, Vector3 c)
    {
        const int n = 16;
        for (int k = 0; k < n; k++)
        {
            float a0 = k * MathF.Tau / n, a1 = (k + 1) * MathF.Tau / n;
            Line(lines, o + new Vector3(MathF.Cos(a0), 0, MathF.Sin(a0)) * radius, o + new Vector3(MathF.Cos(a1), 0, MathF.Sin(a1)) * radius, c);
        }
    }

    List<MapMarker> CopyMarkers() => _doc.Markers.Select(m => m.Clone()).ToList();

    // ---- E4 surfaces and the fall-death height ----

    // the V brush: a surface type (sets the face's type, keeps its pass-through), a pass-through preset (toggles it) or a Q4
    // friction (Grip >= 0: sets the face's grip, keeps its type); the first clears the face back to its texture's own surface
    // and grip. Every engine terrain is here: the game has no glass, water or grass footsteps to give a face (MAP_EDITOR 4b)
    static readonly (string Name, string Short, byte Value, Vector3 Color, int Grip)[] Surfaces =
    {
        ("clear: the texture's own surface and grip", "clear", 0, Vector3.One, -1),
        ("acid: burns like lava (vanilla acid, 1 damage every 8 frames)", "acid", (byte)(Terrain.Acid + 1), new Vector3(0.4f, 1, 0.2f), -1),
        ("lava: burns (unless lava damage is off: H)", "lava", (byte)(Terrain.Lava + 1), new Vector3(1, 0.4f, 0.1f), -1),
        ("hologram: hunters and shots go through it (toggles)", "hologram", BlockWorld.SurfHologram, new Vector3(0.3f, 0.8f, 1), -1),
        ("player wall: stops hunters, shots go through (like the vanilla arenas' edges; toggles)", "player wall", BlockWorld.SurfShootThrough, new Vector3(0.9f, 0.9f, 0.3f), -1),
        ("reflector: beams bounce off it (vanilla: only Gorea's second fight; toggles)", "reflector", BlockWorld.SurfReflect, new Vector3(1, 0.4f, 1), -1),
        ("no-scan: the scan visor looks through it (toggles)", "no-scan", BlockWorld.SurfNoScan, new Vector3(0.5f, 1, 0.7f), -1),
        ("ice footsteps and splats (very slippery unless its grip is set)", "ice", (byte)(Terrain.Ice + 1), new Vector3(0.7f, 0.9f, 1), -1),
        ("snow footsteps and splats", "snow", (byte)(Terrain.Snow + 1), new Vector3(0.95f, 0.95f, 0.95f), -1),
        ("sand footsteps and splats", "sand", (byte)(Terrain.Sand + 1), new Vector3(0.9f, 0.75f, 0.45f), -1),
        ("rock footsteps and splats", "rock", (byte)(Terrain.Rock + 1), new Vector3(0.6f, 0.55f, 0.5f), -1),
        ("metal footsteps and splats", "metal", (byte)(Terrain.Metal + 1), new Vector3(0.7f, 0.7f, 0.75f), -1),
        ("orange hologram splats (metal steps)", "orange holo", (byte)(Terrain.OrangeHolo + 1), new Vector3(1, 0.65f, 0.2f), -1),
        ("green hologram splats (metal steps)", "green holo", (byte)(Terrain.GreenHolo + 1), new Vector3(0.3f, 0.9f, 0.4f), -1),
        ("blue hologram splats (metal steps)", "blue holo", (byte)(Terrain.BlueHolo + 1), new Vector3(0.35f, 0.5f, 1), -1),
        ("Gorea splats (metal steps)", "Gorea", (byte)(Terrain.Gorea + 1), new Vector3(0.6f, 0.3f, 0.8f), -1),
        ("grip: the surface's own (ice very slippery, the rest grips)", "own grip", 0, new Vector3(0.8f, 0.8f, 0.8f), BlockWorld.GripAuto),
        ("grip: normal (ice that doesn't slide)", "normal grip", 0, new Vector3(0.9f, 0.6f, 0.3f), BlockWorld.GripNormal),
        ("grip: slippery (hunters slide a little)", "slippery", 0, new Vector3(0.6f, 0.85f, 1), BlockWorld.GripSlippery),
        ("grip: very slippery (the game's ice slide)", "very slippery", 0, new Vector3(0.45f, 0.75f, 1), BlockWorld.GripVerySlippery),
    };
    int _surf = 1;

    static byte ApplySurf(byte old, byte brush)
    {
        if (brush == 0) return 0;
        if ((brush & BlockWorld.SurfTypeMask) == 0) return (byte)(old ^ brush);
        return (byte)((old & ~BlockWorld.SurfTypeMask) | brush);
    }

    void PaintSurface(bool block)
    {
        int g = Grids[_gridIndex];
        (string _, string shortName, byte brush, Vector3 _, int grip) = Surfaces[_surf];
        int axis = block ? -1 : _selAxis, side = block ? 0 : _selSide;
        (byte[]? before, long v) = BeginEdit(false);
        bool ok = grip >= 0 ? _world.GripCell(_selCell, g, axis, side, (byte)grip) : _world.SurfCell(_selCell, g, axis, side, o => ApplySurf(o, brush));
        if (ok && grip < 0 && brush == 0) _world.GripCell(_selCell, g, axis, side, BlockWorld.GripAuto);   // clear: the grip too
        EndEdit(before, v, false, "surface");
        if (!ok)
        {
            Say("no block face there");
            return;
        }
        Remesh();
        Say($"{(block ? "this block" : "this face")}: {shortName}" + (brush == 0 && grip < 0 || _showSurf ? "" : " (F8 shows every surface; it works when you PLAY)"));
    }

    // Q4 SHOW SURFACES (F8): every face tinted by the surface it plays as, hazards (burning lava, acid) striped and slippery
    // faces lined; the plain view outlines the faces painted with V
    bool _showSurf;
    public bool ShowSurfaces => _showSurf;

    void ToggleShowSurfaces()
    {
        _showSurf = !_showSurf;
        _uploadedVersion = int.MinValue;
        Say(_showSurf ? "SHOW SURFACES: metal grey, rock brown, sand tan, snow white, ice pale blue, lava orange, acid green, holograms "
            + "their colour; black stripes = burns, blue lines = slippery (F8 again: textures)" : "SHOW SURFACES off", 8);
    }

    static Vector3 TerrainColor(Terrain t) => t switch
    {
        Terrain.Ice => new Vector3(0.7f, 0.9f, 1), Terrain.Snow => new Vector3(0.95f, 0.95f, 0.95f), Terrain.Sand => new Vector3(0.9f, 0.75f, 0.45f),
        Terrain.Rock => new Vector3(0.6f, 0.48f, 0.38f), Terrain.Lava => new Vector3(1, 0.4f, 0.1f), Terrain.Acid => new Vector3(0.4f, 1, 0.2f),
        Terrain.OrangeHolo => new Vector3(1, 0.65f, 0.2f), Terrain.GreenHolo => new Vector3(0.3f, 0.9f, 0.4f), Terrain.BlueHolo => new Vector3(0.35f, 0.5f, 1),
        Terrain.Gorea => new Vector3(0.6f, 0.3f, 0.8f), _ => new Vector3(0.62f, 0.62f, 0.66f),
    };

    Terrain FaceTerrain(BlockMesher.Tri t) => MapCompiler.FaceTerrain(t, _textures);

    // a face that hurts to stand on, as PLAY builds it: acid always, lava unless the map turned lava damage off
    bool Hazard(BlockMesher.Tri t)
    {
        Terrain k = FaceTerrain(t);
        return k == Terrain.Acid || (k == Terrain.Lava && _doc.LavaDamage);
    }

    // the face colour in SHOW SURFACES: its terrain's, lit a little by the face's direction so blocks keep their shape
    Vector3 ShowColor(BlockMesher.Tri t)
    {
        Vector3 n = t.Normal;
        float shade = 0.65f + 0.35f * MathF.Abs(n.Y) + 0.1f * n.X;
        return TerrainColor(FaceTerrain(t)) * Math.Clamp(shade, 0.4f, 1);
    }

    // parallel stripes across a triangle (the lines where the position along a direction on the face's plane crosses a whole
    // step: diagonal for hazards, straight for slippery), lifted off the face so they draw over it
    static void StripeLines(List<float> lines, BlockMesher.Tri t, float step, Vector3 col, bool diagonal)
    {
        Vector3 n = t.Normal;
        Vector3 u = MathF.Abs(n.Y) > 0.7f ? Vector3.UnitX : Vector3.Normalize(Vector3.Cross(Vector3.UnitY, n));
        Vector3 w = Vector3.Cross(n, u);
        Vector3 dir = diagonal ? (u + w) * 0.7071f : u;
        Vector3[] ps = { t.A, t.B, t.C };
        float[] f = { Vector3.Dot(t.A, dir), Vector3.Dot(t.B, dir), Vector3.Dot(t.C, dir) };
        float lo = MathF.Min(f[0], MathF.Min(f[1], f[2])), hi = MathF.Max(f[0], MathF.Max(f[1], f[2]));
        Vector3 off = n * 0.03f;
        int count = 0;
        for (float s = MathF.Ceiling(lo / step) * step; s < hi && count < 200; s += step, count++)
        {
            Vector3? a = null, b = null;
            for (int e = 0; e < 3; e++)
            {
                float f0 = f[e], f1 = f[(e + 1) % 3];
                if ((f0 - s) * (f1 - s) > 0 || f0 == f1) continue;
                Vector3 p = Vector3.Lerp(ps[e], ps[(e + 1) % 3], (s - f0) / (f1 - f0));
                if (a == null) a = p;
                else if (b == null && (p - a.Value).LengthSquared > 1e-6f) b = p;
            }
            if (a != null && b != null) Line(lines, a.Value + off, b.Value + off, col);
        }
    }

    // the height the game kills a fallen hunter at (the room's kill height): the map's own, or 5 under the lowest block
    float KillHeight
    {
        get
        {
            if (_doc.KillHeight is float k) return k;
            if (_drawTris.Count == 0) return MapCompiler.AutoKillHeight(0);
            float min = float.MaxValue;
            foreach (BlockMesher.Tri t in _drawTris) min = MathF.Min(min, MathF.Min(t.A.Y, MathF.Min(t.B.Y, t.C.Y)));
            return MapCompiler.AutoKillHeight(min);
        }
    }

    void StepKillHeight(int step, bool auto)
    {
        _doc.KillHeight = auto ? null : MathF.Round(KillHeight + step);
        _settingsDirty = true;
        _showKillUntil = _clock.Elapsed.TotalSeconds + 4;
        Say(auto ? $"fall death height: automatic ({KillHeight:0.#}, 5 under the lowest block)" : $"fall death height: {KillHeight:0.#} (End = automatic)", 4);
    }
    double _showKillUntil;

    // surface faces outlined in their colour; the fall-death plane (a red grid) for a few seconds while it changes
    void SurfaceLines(List<float> lines)
    {
        foreach (BlockMesher.Tri t in _drawTris)
        {
            if (_showSurf)
            {
                if (Hazard(t)) StripeLines(lines, t, 0.25f, new Vector3(0.08f, 0.05f, 0.05f), true);
                if (BlockWorld.Slipperiness(t.Grip, FaceTerrain(t)) > 0) StripeLines(lines, t, 0.25f, new Vector3(0.15f, 0.35f, 1), false);
                if ((t.Surf & ~BlockWorld.SurfTypeMask) == 0) continue;   // the pass-through presets keep their outline below
            }
            if (t.Surf == 0) continue;
            Vector3 c = Vector3.Zero;
            int n = 0;
            foreach ((string _, string _, byte val, Vector3 col, int _) in Surfaces)
            {
                bool has = val != 0 && ((val & BlockWorld.SurfTypeMask) == 0 ? (t.Surf & val) != 0 : (t.Surf & BlockWorld.SurfTypeMask) == val);
                if (has) { c += col; n++; }
            }
            if (n == 0) continue;
            c /= n;
            Vector3 off = t.Normal * 0.02f;
            Line(lines, t.A + off, t.B + off, c);
            Line(lines, t.B + off, t.C + off, c);
            Line(lines, t.C + off, t.A + off, c);
        }
        if (_clock.Elapsed.TotalSeconds < _showKillUntil)
        {
            float y = KillHeight, r = 40;
            var col = new Vector3(1, 0.2f, 0.2f);
            var o = new Vector3(MathF.Round(_cam.X), y, MathF.Round(_cam.Z));
            for (int k = -8; k <= 8; k++)
            {
                Line(lines, o + new Vector3(k * 5, 0, -r), o + new Vector3(k * 5, 0, r), col);
                Line(lines, o + new Vector3(-r, 0, k * 5), o + new Vector3(r, 0, k * 5), col);
            }
        }
    }

    // ---- undo history ----

    // the blocks' version and the markers' version together: any change to either is an edit
    long EditVersion => ((long)_world.Version << 32) | (uint)_markerVersion;

    // the tree before an edit; null while a wheel burst goes on (the step already holds the state before the burst)
    (byte[]? Before, long Version) BeginEdit(bool wheel)
    {
        bool burst = wheel && _undo.Count > 0 && _clock.Elapsed.TotalSeconds - _lastWheelEdit < BurstSeconds;
        _markersBefore = burst ? null : CopyMarkers();
        MirrorBegin();   // survey batch 2: what this edit writes, for the live mirror and the layer of new objects
        return (burst ? null : _world.Snapshot(), EditVersion);
    }

    // name: the step's name in the undo list (Q1), e.g. "paint" or "turn the box"
    void EndEdit(byte[]? before, long version, bool wheel, string name)
    {
        LayerNewMarks(_marksBefore);              // survey batch 2: new objects on the chosen layer,
        MirrorEnd();                              // and the edit copied to the mirror's other side(s)
        _marksBefore = null;
        if (EditVersion == version) return;       // nothing changed
        _lastWheelEdit = wheel ? _clock.Elapsed.TotalSeconds : -1;
        if (before != null)
        {
            _undo.Add((before, _state, _markersBefore ?? CopyMarkers(), name));
            long bytes = 0;
            foreach ((byte[] b, _, _, _) in _undo) bytes += b.Length;
            while (_undo.Count > 1 && (_undo.Count > HistoryMax || bytes > HistoryBytesMax))
            {
                bytes -= _undo[0].Blocks.Length;
                _undo.RemoveAt(0);
            }
        }
        _state = ++_nextState;
        _redo.Clear();
        LessonEvent(name);
    }

    void Undo() => Step(_undo, _redo, "undo");

    void Redo() => Step(_redo, _undo, "redo");

    void Step(List<(byte[] Blocks, int State, List<MapMarker> Markers, string Name)> from, List<(byte[] Blocks, int State, List<MapMarker> Markers, string Name)> to, string what, bool say = true)
    {
        if (from.Count == 0)
        {
            Say($"nothing to {what}");
            return;
        }
        (byte[] blocks, int state, List<MapMarker> markers, string name) = from[^1];
        from.RemoveAt(from.Count - 1);
        to.Add((_world.Snapshot(), _state, CopyMarkers(), name));
        _world.Restore(blocks);
        _doc.Markers = markers;
        _shapeHit = null;   // its triangles point at the old objects (the same frame's aim needs the copies)
        _aim = null;
        if (_picked != null && !_doc.Markers.Contains(_picked)) (_picked, _pickedIndex) = (null, -1);
        _multi.Clear();                           // the markers are copies now
        _markerVersion++;
        _state = state;
        ImportsStepped();                         // survey batch 3: the import records as they were at that state
        _lastWheelEdit = -1;
        if (say) Say($"{what} {name} ({_undo.Count} undo / {_redo.Count} redo left)");
    }

    public bool ShowHistory;

    // Q1 undo list (Ctrl+H or FILE & PLAY shows it, a panel on the right): the steps done (oldest first), then the steps undone (the next redo first)
    public IReadOnlyList<string> HistoryDone => _undo.ConvertAll(u => u.Name);
    public IReadOnlyList<string> HistoryUndone
    {
        get
        {
            var list = _redo.ConvertAll(u => u.Name);
            list.Reverse();
            return list;
        }
    }

    // jump to the map as it was after the first `done` steps (0 = before them all): undo or redo as many times as it takes
    public void JumpHistory(int done)
    {
        done = Math.Clamp(done, 0, _undo.Count + _redo.Count);
        if (done == _undo.Count)
        {
            Say("the map is at that step already");
            return;
        }
        int steps = Math.Abs(done - _undo.Count);
        while (_undo.Count > done) Step(_undo, _redo, "undo", false);
        while (_undo.Count < done) Step(_redo, _undo, "redo", false);
        Say(done == 0 ? $"back to the start of the undo list ({steps} step{(steps == 1 ? "" : "s")} undone)"
            : $"jumped to step {done}: {_undo[^1].Name} ({_undo.Count} undo / {_redo.Count} redo left)");
    }

    // F9: 100 one-unit pillars (10 x 10, 3 units apart) on one quarter of the starter floor; four presses fill it
    int _fieldPatch;

    void AddTestField()
    {
        if (_fieldPatch >= 4)
        {
            Say("the test field is full (four patches)");
            return;
        }
        int px = _fieldPatch % 2, pz = _fieldPatch / 2;
        int y = (int)((0 - BlockWorld.Origin.Y) / BlockWorld.Unit);
        for (int a = 0; a < 10; a++)
        {
            for (int b = 0; b < 10; b++)
            {
                float wx = -30 + px * 30 + a * 3 + 0.5f, wz = -30 + pz * 30 + b * 3 + 0.5f;
                int sx = (int)((wx - BlockWorld.Origin.X) / BlockWorld.Unit), sz = (int)((wz - BlockWorld.Origin.Z) / BlockWorld.Unit);
                _world.SetSolid(new Vector3i(sx, y, sz), 4, true, merge: false, tex: TextureLibrary.Plain);
            }
        }
        _world.MergeAll();
        _fieldPatch++;
        Remesh();
        Say($"added test pillars (patch {_fieldPatch} of 4): {_drawTris.Count} triangles");
    }

    void Remesh()
    {
        if (_meshedVersion == _world.Version && _tris.Count > 0) return;
        _tris = BlockMesher.Build(_world, _textures);
        MapLighting lit = MapLighting.From(_doc);
        List<BlockMesher.Tri> all = BlockMesher.Build(_world, _textures, merge: true);
        all.AddRange(ShapeMesher.Build(_doc.Markers, _textures));   // Q5: shapes are drawn and lit with the blocks
        int solidEnd = all.Count;
        all.AddRange(DecalMesher.Build(_doc.Markers, _textures));   // Q6: decals too
        MeshMesher.Result meshes = MeshMesher.Build(_doc.Markers, _textures);   // E7a: imported meshes (not the invisible walls)
        int meshStart = all.Count;
        all.AddRange(meshes.Solid);
        all.AddRange(meshes.DrawOnly);
        // what the match collides with (MapCompiler.Bake): blocks, shapes, solid and collide-only mesh pieces, unlit
        _collideTris = all.Take(solidEnd).Concat(all.Skip(meshStart).Take(meshes.Solid.Count)).Concat(meshes.CollideOnly);
        _collideClosed = solidEnd;
        _remeshes++;
        _drawTris = lit.Relight(all, _world);
        // survey batch 2: a hidden layer's shapes, decals and imports aren't drawn (the counts and builds keep them)
        if (AnyHidden)
        {
            List<MapMarker> shown = _doc.Markers.Where(Shown).ToList();
            List<BlockMesher.Tri> view = BlockMesher.Build(_world, _textures, merge: true);
            view.AddRange(ShapeMesher.Build(shown, _textures));
            view.AddRange(DecalMesher.Build(shown, _textures));
            MeshMesher.Result vm = MeshMesher.Build(shown, _textures);
            view.AddRange(vm.Solid);
            view.AddRange(vm.DrawOnly);
            _viewTris = MapLighting.From(_doc, Shown).Relight(view, _world);   // only shown layers' solids cast shadows here
        }
        else _viewTris = _drawTris;
        _lightKey = lit.Key();
        _meshedVersion = _world.Version;
        _uploadedVersion = int.MinValue;   // a new mesh always uploads (tiling changes remesh at the same version)
    }

    void Edit(EditorInput i, bool outward)
    {
        int g = Grids[_gridIndex];
        if (_selShape != null && (i.Ctrl || i.Shift || !outward))
        {
            Say("on a shape: only adding a block against it works here (wheel up); click the shape for its own settings");
            return;
        }
        if (i.Ctrl)
        {
            int[] corners = AngleCorners();
            string what = corners.Length == 1 ? "corner" : "edge";
            int r = _world.PushCorners(_selCell, g, _selAxis, _selSide, corners, !outward);
            if (r < 0) Say("angling: aim at one block of this grid size");
            else
            {
                // a corner stays inside its own block: the 11-26 pull-out (a thin wedge grown into the empty cell past the
                // face) was taken out (owner 2026-11-29: "revert the change that allowed the angle/warp tool to pull angles
                // out of a cubes sides"). For a slope past a block, add a block and angle it, or a steep ramp (Shift+R).
                if (r == 0) Say(outward ? $"this {what} is already at the block's face" : $"this {what} can't go further in", 4);
                // the aim stays on this block, as if it were still whole, while Ctrl is held (owner 2026-11-26: a block
                // angled thin let the aim fall through to the block behind it)
                _angleLock = true;
                _lockCell = _selCell;
                _lockG = g;
                _lockAxis = _selAxis;
                _lockSide = _selSide;
            }
        }
        else if (i.Shift)
        {
            if (!_world.PushFace(_selCell, g, _selAxis, _selSide, !outward)) Say("faces: aim at one block of this grid size");
        }
        else if (outward)
        {
            Vector3i next = _selCell;
            next[_selAxis] += _selSide == 1 ? g : -g;
            _world.SetSolid(next, g, true, tex: TextureLibrary.Plain);   // new blocks: the flat checker, painted afterwards
        }
        else
        {
            _world.SetSolid(_selCell, g, false);
        }
    }

    // what Ctrl+wheel angles on the aimed face (corner bits x | y << 1 | z << 2): the face split 3 x 3 by where the aim is
    // on it; a corner square = that corner, the middle of a side = that whole edge (its two corners), the centre = the
    // nearest edge (owner 2026-11-26: "if the mouse over the corner ... it focuses on corner but if somewhere near the center
    // then it focuses on the whole edge")
    int[] AngleCorners()
    {
        int g = Grids[_gridIndex];
        int a = _selAxis, u = (a + 1) % 3, v = (a + 2) % 3;
        Vector3 steps = (_hitPoint - BlockWorld.Origin) / BlockWorld.Unit;
        float fu = Math.Clamp((steps[u] - _selCell[u]) / g, 0, 1), fv = Math.Clamp((steps[v] - _selCell[v]) / g, 0, 1);
        static int Zone(float f) => f < 1 / 3f ? 0 : f > 2 / 3f ? 1 : -1;
        int zu = Zone(fu), zv = Zone(fv);
        if (zu < 0 && zv < 0)
        {
            if (MathF.Abs(fu - 0.5f) >= MathF.Abs(fv - 0.5f)) zu = fu >= 0.5f ? 1 : 0;
            else zv = fv >= 0.5f ? 1 : 0;
        }
        int C(int bu, int bv) => (_selSide << a) | (bu << u) | (bv << v);
        if (zu >= 0 && zv >= 0) return new[] { C(zu, zv) };
        return zu >= 0 ? new[] { C(zu, 0), C(zu, 1) } : new[] { C(0, zv), C(1, zv) };
    }

    // Pick's held aim while angling: the locked block's whole face, wherever the ray crosses its full cell, unless something
    // nearer is in the way. Off the block, Ctrl let go, another grid or an area: the lock ends.
    bool _angleLock;
    Vector3i _lockCell;
    int _lockG, _lockAxis, _lockSide;

    bool PickAngleLock(EditorInput i, Vector3 o, Vector3 d, float best)
    {
        if (!_angleLock) return false;
        if (!i.Ctrl || Grids[_gridIndex] != _lockG || _hasArea)
        {
            _angleLock = false;
            return false;
        }
        Vector3 bmin = BlockWorld.ToWorld(_lockCell), bmax = BlockWorld.ToWorld(_lockCell + new Vector3i(_lockG));
        float tEnter = 0, tExit = float.MaxValue;
        for (int k = 0; k < 3; k++)
        {
            if (MathF.Abs(d[k]) < 1e-9f)
            {
                if (o[k] < bmin[k] || o[k] > bmax[k]) { _angleLock = false; return false; }
                continue;
            }
            float t1 = (bmin[k] - o[k]) / d[k], t2 = (bmax[k] - o[k]) / d[k];
            if (t1 > t2) (t1, t2) = (t2, t1);
            tEnter = MathF.Max(tEnter, t1);
            tExit = MathF.Min(tExit, t2);
        }
        if (tEnter > tExit || best < tEnter - 0.01f)
        {
            _angleLock = false;
            return false;
        }
        // where the ray crosses the face's full square (clamped onto it when the ray comes in through a side)
        int a = _lockAxis;
        float plane = _lockSide == 1 ? bmax[a] : bmin[a];
        float t = MathF.Abs(d[a]) > 1e-9f ? (plane - o[a]) / d[a] : tEnter;
        if (t < 0) t = tEnter;
        Vector3 p = Vector3.Clamp(o + d * t, bmin, bmax);
        p[a] = plane;
        _hasSel = true;
        _selShape = null;
        _hitPoint = p;
        _hitNormal = Vector3.Zero;
        _hitNormal[a] = _lockSide == 1 ? 1 : -1;
        _selAxis = a;
        _selSide = _lockSide;
        _selCell = _lockCell;
        _selLeaf = _lockCell;
        _selLeafSize = _lockG;
        return true;
    }

    (Vector3 Origin, Vector3 Dir) AimRay(EditorInput i)
    {
        float x = i.Looking ? 0 : i.MouseX / _width * 2 - 1;
        float y = i.Looking ? 0 : 1 - i.MouseY / _height * 2;
        Matrix4 inv = (View() * Projection()).Inverted();
        Vector4 near = new Vector4(x, y, -1, 1) * inv, far = new Vector4(x, y, 1, 1) * inv;
        Vector3 a = near.Xyz / near.W, b = far.Xyz / far.W;
        return (a, (b - a).Normalized());
    }

    void Pick(EditorInput i)
    {
        (Vector3 o, Vector3 d) = AimRay(i);
        float best = float.MaxValue;
        int hit = -1;
        for (int t = 0; t < _tris.Count; t++)
        {
            BlockMesher.Tri tri = _tris[t];
            if (Vector3.Dot(tri.Normal, d) >= 0) continue;    // back faces
            float dist = Intersect(o, d, tri.A, tri.B, tri.C);
            if (dist > 0 && dist < best) { best = dist; hit = t; }
        }
        if (PickAngleLock(i, o, d, hit >= 0 ? best : float.MaxValue)) return;
        _hasSel = hit >= 0;
        _selShape = null;
        // Q5: a shape nearer than the blocks takes the aim (objects, pastes and new blocks go on it; a dragged shape is skipped)
        if (_doc.Markers.Count > 0 && PickShape(o, d, hit >= 0 ? best : float.MaxValue)) return;
        if (!_hasSel) return;
        BlockMesher.Tri h = _tris[hit];
        _hitPoint = o + d * best;
        _hitNormal = h.Normal;
        _selAxis = h.Axis;
        _selSide = h.Side;
        _selLeaf = h.Min;
        _selLeafSize = h.Size;
        _selTex = h.Tex == 0 && _textures != null ? TextureLibrary.Plain : h.Tex;   // a flat face under the library = the checker
        int g = Grids[_gridIndex];
        // the grid cell inside the block, just behind the hit point
        Vector3 steps = (_hitPoint - BlockWorld.Origin) / BlockWorld.Unit;
        steps[_selAxis] += _selSide == 1 ? -0.01f : 0.01f;
        // a face pushed in from its cube's side still belongs to that cube: keep the cell in the leaf's grid cell
        Vector3 leafMin = h.Min, leafMax = (Vector3)h.Min + new Vector3(h.Size);
        steps = Vector3.Clamp(steps, leafMin + new Vector3(0.01f), leafMax - new Vector3(0.01f));
        _selCell = new Vector3i((int)MathF.Floor(steps.X / g) * g, (int)MathF.Floor(steps.Y / g) * g, (int)MathF.Floor(steps.Z / g) * g);
    }

    static float Intersect(Vector3 o, Vector3 d, Vector3 a, Vector3 b, Vector3 c)
    {
        Vector3 e1 = b - a, e2 = c - a, p = Vector3.Cross(d, e2);
        float det = Vector3.Dot(e1, p);
        if (MathF.Abs(det) < 1e-9f) return -1;
        float inv = 1 / det;
        Vector3 s = o - a;
        float u = Vector3.Dot(s, p) * inv;
        if (u < 0 || u > 1) return -1;
        Vector3 q = Vector3.Cross(s, e1);
        float v = Vector3.Dot(d, q) * inv;
        if (v < 0 || u + v > 1) return -1;
        return Vector3.Dot(e2, q) * inv;
    }

    Matrix4 View() => Matrix4.LookAt(_cam, _cam + Forward, Vector3.UnitY);
    Matrix4 Projection() => Matrix4.CreatePerspectiveFieldOfView(MathHelper.DegreesToRadians(70), _width / (float)_height, 0.1f, _skyFar);

    // ---- GL ----

    const string VertexShader = @"#version 300 es
precision highp float;
layout(location = 0) in vec3 a_pos;
layout(location = 1) in vec3 a_col;
layout(location = 2) in vec2 a_uv;
uniform mat4 u_mvp;
uniform vec2 u_scroll;
out vec3 v_col;
out vec2 v_uv;
void main()
{
    gl_Position = u_mvp * vec4(a_pos, 1.0);
    v_col = a_col;
    v_uv = a_uv + u_scroll;
}";

    const string FragmentShader = @"#version 300 es
precision highp float;
in vec3 v_col;
in vec2 v_uv;
uniform sampler2D u_tex;
uniform float u_textured;
uniform float u_alpha;
out vec4 o_col;
void main()
{
    vec4 t = u_textured > 0.5 ? texture(u_tex, v_uv) : vec4(1.0);
    float a = u_alpha < 1.0 ? t.a * u_alpha : 1.0;
    if (u_alpha < 1.0 ? a < 0.02 : t.a < 0.5) discard;
    o_col = vec4(v_col * t.rgb, a);
}";

    public void OnSurfaceCreated()
    {
        _program = Link(VertexShader, FragmentShader);
        _uMvp = GLES30.GlGetUniformLocation(_program, "u_mvp");
        _uTex = GLES30.GlGetUniformLocation(_program, "u_tex");
        _uTextured = GLES30.GlGetUniformLocation(_program, "u_textured");
        _uScroll = GLES30.GlGetUniformLocation(_program, "u_scroll");
        _uAlpha = GLES30.GlGetUniformLocation(_program, "u_alpha");
        _glTextures.Clear();                                      // a new context (back from PLAY): the old texture ids are gone
        SkyContextLost();
        ElementContextLost();
        var ids = new int[1];
        GLES30.GlGenVertexArrays(1, ids, 0); _vao = ids[0];
        GLES30.GlGenBuffers(1, ids, 0); _vbo = ids[0];
        GLES30.GlGenVertexArrays(1, ids, 0); _lineVao = ids[0];
        GLES30.GlGenBuffers(1, ids, 0); _lineVbo = ids[0];
        foreach ((int vao, int vbo) in new[] { (_vao, _vbo), (_lineVao, _lineVbo) })
        {
            GLES30.GlBindVertexArray(vao);
            GLES30.GlBindBuffer(GLES30.GlArrayBuffer, vbo);
            GLES30.GlEnableVertexAttribArray(0);
            GLES30.GlVertexAttribPointer(0, 3, GLES30.GlFloat, false, Stride * 4, 0);
            GLES30.GlEnableVertexAttribArray(1);
            GLES30.GlVertexAttribPointer(1, 3, GLES30.GlFloat, false, Stride * 4, 12);
            GLES30.GlEnableVertexAttribArray(2);
            GLES30.GlVertexAttribPointer(2, 2, GLES30.GlFloat, false, Stride * 4, 24);
        }
        GLES30.GlBindVertexArray(0);
        _uploadedVersion = -1;                                    // a new context (back from PLAY): upload again
        _lastTime = _clock.Elapsed.TotalSeconds;
    }

    public void OnSurfaceChanged(int width, int height)
    {
        _width = Math.Max(1, width);
        _height = Math.Max(1, height);
    }

    public void OnDrawFrame()
    {
        Update();
        LessonTick();
        AutosaveTick();
        CheckLight();
        CheckShapes();
        if (_uploadedVersion != _meshedVersion) Upload();

        GLES30.GlViewport(0, 0, _width, _height);
        GLES30.GlClearColor(0.16f, 0.20f, 0.27f, 1);
        GLES30.GlDepthMask(true);
        GLES30.GlClear(GLES30.GlColorBufferBit | GLES30.GlDepthBufferBit);
        GLES30.GlEnable(GLES30.GlDepthTest);
        GLES30.GlDepthFunc(GLES30.GlLequal);
        GLES30.GlDisable(0x0B44); // GL_CULL_FACE
        GLES30.GlDisable(GLES30.GlBlend);
        GLES30.GlUseProgram(_program);
        DrawSky(View() * Projection());
        DrawElements(View() * Projection(), false);
        float[] mvp = Floats(View() * Projection());
        GLES30.GlUniformMatrix4fv(_uMvp, 1, false, mvp, 0);

        GLES30.GlEnable(GLES30.GlPolygonOffsetFill);
        GLES30.GlPolygonOffset(1, 1);
        GLES30.GlBindVertexArray(_vao);
        GLES30.GlActiveTexture(GLES30.GlTexture0);
        GLES30.GlUniform1i(_uTex, 0);
        // the lava / water slide the way the game plays them: whole repeats over 8 s (TextureLibrary.Entry.ScrollS / T)
        float slide = (float)(_clock.Elapsed.TotalSeconds % 8.0) / 8f;
        // solid faces first, then glass blended over them without writing depth (the game's translucent pass)
        GLES30.GlUniform1f(_uAlpha, 1);
        for (int pass = 0; pass < 2; pass++)
        {
            if (pass == 1)
            {
                GLES30.GlEnable(GLES30.GlBlend);
                GLES30.GlBlendFunc(GLES30.GlSrcAlpha, GLES30.GlOneMinusSrcAlpha);
                GLES30.GlDepthMask(false);
            }
            foreach ((int tex, int first, int count) in _batches)
            {
                // SHOW SURFACES: every face flat in its surface colour, in the solid pass
                TextureLibrary.Entry? e = tex <= 0 || _showSurf ? null : tex == TextureLibrary.Plain ? TextureLibrary.PlainEntry : _textures?.Get(tex);
                if ((e != null && e.Blended) != (pass == 1)) continue;
                GLES30.GlUniform1f(_uTextured, e != null ? 1 : 0);
                GLES30.GlUniform2f(_uScroll, e != null ? e.ScrollS * slide : 0, e != null ? e.ScrollT * slide : 0);
                if (pass == 1) GLES30.GlUniform1f(_uAlpha, MathF.Min(e!.Alpha / 31f, 0.999f));
                if (e != null) GLES30.GlBindTexture(GLES30.GlTexture2d, GlTexture(e));
                GLES30.GlDrawArrays(GLES30.GlTriangles, first, count);
            }
        }
        GLES30.GlDepthMask(true);
        GLES30.GlDisable(GLES30.GlBlend);
        GLES30.GlUniform1f(_uAlpha, 1);
        GLES30.GlUniform1f(_uTextured, 0);
        GLES30.GlUniform2f(_uScroll, 0, 0);
        GLES30.GlDisable(GLES30.GlPolygonOffsetFill);
        DrawElements(View() * Projection(), true);

        long linesStart = Stopwatch.GetTimestamp();
        var lines = new List<float>();
        if (_hasSel && !InArea() && (_selShape == null || BlockTool)) SelectionLines(lines);
        AreaLines(lines);
        BoxLines(lines);
        PitDrawLines(lines);
        HandleLines(lines);
        SolidHandleLines(lines);
        PasteLines(lines);
        MarkerLines(lines);
        MirrorLines(lines);
        RulerLines(lines);
        SlicePreview(lines);
        JumpArcLines(lines);
        OverlayLines(lines);
        JumpLines(lines);
        FoundLines(lines);
        SurfaceLines(lines);
        SelectLines(lines);
        SocketLines(lines);
        FigureLines(lines);
        if (lines.Count > 0)
        {
            DrawLines(lines);
        }
        CarvePreviewDraw();   // B3: after the rest, faint through walls then bright
        LinesTimed(linesStart, lines.Count);
        // the aim point while looking
        if (_in.Looking)
        {
            float sx = 10f / _width, sy = 10f / _height;
            var cross = new List<float>();
            Line(cross, new Vector3(-sx, 0, 0), new Vector3(sx, 0, 0), Vector3.One);
            Line(cross, new Vector3(0, -sy, 0), new Vector3(0, sy, 0), Vector3.One);
            GLES30.GlDisable(GLES30.GlDepthTest);
            GLES30.GlUniformMatrix4fv(_uMvp, 1, false, Floats(Matrix4.Identity), 0);
            DrawLines(cross);
        }
        DrawSwatch();
        GLES30.GlBindVertexArray(0);
    }

    // the paint texture, a small square at the bottom left
    void DrawSwatch()
    {
        TextureLibrary.Entry? e = _paintTex == TextureLibrary.Plain ? TextureLibrary.PlainEntry : _paintTex > 0 ? _textures?.Get(_paintTex) : null;
        if (e == null) return;
        float w = 96f / _width * 2, h = 96f / _height * 2, x0 = 1 - 112f / _width * 2, y0 = -1 + 16f / _height * 2;
        float[] q =
        {
            x0, y0, 0, 1, 1, 1, 0, 1,   x0 + w, y0, 0, 1, 1, 1, 1, 1,   x0 + w, y0 + h, 0, 1, 1, 1, 1, 0,
            x0, y0, 0, 1, 1, 1, 0, 1,   x0 + w, y0 + h, 0, 1, 1, 1, 1, 0,   x0, y0 + h, 0, 1, 1, 1, 0, 0,
        };
        GLES30.GlDisable(GLES30.GlDepthTest);
        GLES30.GlUniformMatrix4fv(_uMvp, 1, false, Floats(Matrix4.Identity), 0);
        GLES30.GlUniform1f(_uTextured, 1);
        GLES30.GlBindTexture(GLES30.GlTexture2d, GlTexture(e));
        GLES30.GlBindVertexArray(_lineVao);
        GLES30.GlBindBuffer(GLES30.GlArrayBuffer, _lineVbo);
        GLES30.GlBufferData(GLES30.GlArrayBuffer, q.Length * 4, q, GLES30.GlDynamicDraw);
        GLES30.GlDrawArrays(GLES30.GlTriangles, 0, 6);
        GLES30.GlUniform1f(_uTextured, 0);
    }

    int GlTexture(TextureLibrary.Entry e)
    {
        if (_glTextures.TryGetValue(e.Id, out int id)) return id;
        var ids = new int[1];
        GLES30.GlGenTextures(1, ids, 0);
        id = ids[0];
        GLES30.GlBindTexture(GLES30.GlTexture2d, id);
        GLES30.GlPixelStorei(GLES30.GlUnpackAlignment, 1);
        GLES30.GlTexImage2D(GLES30.GlTexture2d, 0, GLES30.GlRgba, e.Width, e.Height, 0, GLES30.GlRgba, GLES30.GlUnsignedByte, e.Rgba);
        GLES30.GlTexParameteri(GLES30.GlTexture2d, GLES30.GlTextureWrapS, GLES30.GlRepeat);
        GLES30.GlTexParameteri(GLES30.GlTexture2d, GLES30.GlTextureWrapT, GLES30.GlRepeat);
        GLES30.GlTexParameteri(GLES30.GlTexture2d, GLES30.GlTextureMinFilter, GLES30.GlNearest);   // the DS look
        GLES30.GlTexParameteri(GLES30.GlTexture2d, GLES30.GlTextureMagFilter, GLES30.GlNearest);
        _glTextures[e.Id] = id;
        return id;
    }

    void DrawLines(List<float> lines)
    {
        float[] data = lines.ToArray();
        GLES30.GlBindVertexArray(_lineVao);
        GLES30.GlBindBuffer(GLES30.GlArrayBuffer, _lineVbo);
        GLES30.GlBufferData(GLES30.GlArrayBuffer, data.Length * 4, data, GLES30.GlDynamicDraw);
        GLES30.GlDrawArrays(GLES30.GlLines, 0, data.Length / Stride);
    }

    // the selected grid cell's face outlined, and in corner mode the corner that the wheel moves
    void SelectionLines(List<float> lines)
    {
        int g = Grids[_gridIndex];
        int[] k = BlockMesher.FaceCorners(_selAxis, _selSide);
        var n = Vector3.Zero;
        n[_selAxis] = _selSide == 1 ? 0.02f : -0.02f;
        Vector3 P(int corner) => BlockWorld.ToWorld(_selCell + new Vector3i(corner & 1, (corner >> 1) & 1, corner >> 2) * g) + n;
        var col = _in.Ctrl ? new Vector3(1, 0.6f, 0.2f) : _in.Shift ? new Vector3(0.4f, 1, 0.5f) : new Vector3(1, 1, 0.3f);
        for (int e = 0; e < 4; e++) Line(lines, P(k[e]), P(k[(e + 1) % 4]), col);
        if (_in.Ctrl)
        {
            // what the wheel angles: a corner gets a white cross, an edge a white line along it with a cross at each end
            int[] angle = AngleCorners();
            float r = g * BlockWorld.Unit * 0.2f;
            foreach (int corner in angle)
            {
                Vector3 c = P(corner);
                Line(lines, c - new Vector3(r, 0, 0), c + new Vector3(r, 0, 0), Vector3.One);
                Line(lines, c - new Vector3(0, r, 0), c + new Vector3(0, r, 0), Vector3.One);
                Line(lines, c - new Vector3(0, 0, r), c + new Vector3(0, 0, r), Vector3.One);
            }
            if (angle.Length == 2)
            {
                Vector3 lift = n * 2;
                Line(lines, P(angle[0]) + lift, P(angle[1]) + lift, Vector3.One);
            }
        }
    }

    static void Line(List<float> f, Vector3 a, Vector3 b, Vector3 c)
    {
        f.Add(a.X); f.Add(a.Y); f.Add(a.Z); f.Add(c.X); f.Add(c.Y); f.Add(c.Z); f.Add(0); f.Add(0);
        f.Add(b.X); f.Add(b.Y); f.Add(b.Z); f.Add(c.X); f.Add(c.Y); f.Add(c.Z); f.Add(0); f.Add(0);
    }

    void Upload()
    {
        // flat-coloured triangles first, then one run per texture
        var order = new List<int>(_viewTris.Count);
        for (int t = 0; t < _viewTris.Count; t++) order.Add(t);
        order.Sort((x, y) => _viewTris[x].Tex != _viewTris[y].Tex ? _viewTris[x].Tex.CompareTo(_viewTris[y].Tex) : x.CompareTo(y));
        var data = new float[_viewTris.Count * 3 * Stride];
        int o = 0;
        _batches.Clear();
        foreach (int index in order)
        {
            BlockMesher.Tri t = _viewTris[index];
            if (_batches.Count == 0 || _batches[^1].Tex != t.Tex) _batches.Add((t.Tex, o / Stride, 0));
            _batches[^1] = (t.Tex, _batches[^1].First, _batches[^1].Count + 3);
            Vector3[] ps = { t.A, t.B, t.C };
            Vector2[] uvs = { t.UvA, t.UvB, t.UvC };
            Vector3 show = _showSurf ? ShowColor(t) : default;
            Vector3[] cs = _showSurf ? new[] { show, show, show } : new[] { t.ColorA, t.ColorB, t.ColorC };
            for (int k = 0; k < 3; k++)
            {
                data[o++] = ps[k].X; data[o++] = ps[k].Y; data[o++] = ps[k].Z;
                data[o++] = cs[k].X; data[o++] = cs[k].Y; data[o++] = cs[k].Z;
                data[o++] = uvs[k].X; data[o++] = uvs[k].Y;
            }
        }
        GLES30.GlBindVertexArray(_vao);
        GLES30.GlBindBuffer(GLES30.GlArrayBuffer, _vbo);
        GLES30.GlBufferData(GLES30.GlArrayBuffer, Math.Max(4, data.Length * 4), data, GLES30.GlStaticDraw);
        _vertexCount = _viewTris.Count * 3;
        _uploadedVersion = _meshedVersion;
    }

    static float[] Floats(Matrix4 m) => new[]
    {
        m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24,
        m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44,
    };

    static int Link(string vs, string fs)
    {
        int p = GLES30.GlCreateProgram();
        GLES30.GlAttachShader(p, Compile(GLES30.GlVertexShader, vs));
        GLES30.GlAttachShader(p, Compile(GLES30.GlFragmentShader, fs));
        GLES30.GlLinkProgram(p);
        var st = new int[1];
        GLES30.GlGetProgramiv(p, GLES30.GlLinkStatus, st, 0);
        if (st[0] == 0) Log.Error("MapMaker", "link: " + GLES30.GlGetProgramInfoLog(p));
        return p;
    }

    static int Compile(int type, string src)
    {
        int s = GLES30.GlCreateShader(type);
        GLES30.GlShaderSource(s, src);
        GLES30.GlCompileShader(s);
        var st = new int[1];
        GLES30.GlGetShaderiv(s, GLES30.GlCompileStatus, st, 0);
        if (st[0] == 0) Log.Error("MapMaker", "compile: " + GLES30.GlGetShaderInfoLog(s));
        return s;
    }
}
