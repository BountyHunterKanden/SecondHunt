using System;
using System.Collections.Generic;
using System.Linq;
using MphRecomp.Arenas.Editor;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// Q2 MAP SETTINGS (docs/MAP_EDITOR.md 10b): the map's name and author (typed in place), the modes it is made for, its
// music (an MPH arena's) and how many hunters it is for (PLAY with bots fills the rest); and the budget meter, each count
// against its limit
public sealed partial class MapEditorScreen
{
    // the MP arenas whose music a map can play (room ids; 96, 108 and 110 are the same arenas' other layouts)
    static readonly int[] MusicRooms = { 93, 94, 95, 97, 98, 99, 100, 101, 102, 103, 104, 105, 106, 107, 109, 111 };
    public const int PlayersMin = 2, PlayersMax = 8;

    static string MusicName(int room) => room <= 0 ? "none"
        : MphRead.Metadata.GetRoomById(room, noThrow: true)?.InGameName is string n ? n : $"room {room}";

    public string MapName => _doc.Name;
    public string MapAuthor => _doc.Author;
    public int MapPlayers => Math.Clamp(_doc.Players, PlayersMin, PlayersMax);
    public string MusicLabel => MusicName(_doc.Music);

    // ---- typing the name / author: the host sends the typed characters here while Typing is set ----

    public string? Typing { get; private set; }
    string _typed = "";

    // keep = start from the saved text (the menu row); false = an empty field (the script's name= / author=)
    public void StartTyping(string field, bool keep = true)
    {
        Typing = field;
        // survey batch 2: the object list's search and a layer's name type here too
        if (field == "search")
        {
            _typed = keep ? _outlineFilter : "";
            Say("type to search the object list (a name, a kind or a layer): Enter = keep it, Esc = clear it", 8);
            return;
        }
        if (field == "layer")
        {
            _typed = keep ? LayerName(_layer) : "";
            Say("type the layer's name: Enter = keep it, Esc = cancel", 8);
            return;
        }
        if (field == "credit")   // survey batch 3: a credit line for the public copy (MapEditorScreen.Credits.cs)
        {
            _typed = "";
            Say("type a credit line (\"Textures by ...\", \"Thanks to ...\"): Enter = add it, Esc = cancel", 8);
            return;
        }
        _typed = !keep ? "" : field == "author" ? _doc.Author : _doc.Name == "Untitled map" ? "" : _doc.Name;   // the placeholder name starts empty
        Say($"type the map's {field}: Enter = keep it, Esc = cancel, Backspace = rub out", 8);
    }

    // what the name / author row shows: the text being typed (with a caret) or the saved one
    public string TypedValue(string field) => Typing == field ? _typed + "_" : field == "author" ? (_doc.Author == "" ? "(none)" : _doc.Author) : _doc.Name;

    public void TypeChar(char c)
    {
        if (Typing == null || char.IsControl(c) || _typed.Length >= (Typing == "credit" ? CreditChars : Typing is "rights" or "licence" ? MapLicence.LineMax : 40)) return;
        _typed += c;
    }

    // Backspace / Enter / Esc while typing
    public void TypeKey(string key)
    {
        if (Typing == null) return;
        if (key == "backspace")
        {
            if (_typed.Length > 0) _typed = _typed[..^1];
            return;
        }
        string field = Typing;
        Typing = null;
        if (field == "search")
        {
            _outlineFilter = key == "enter" ? _typed.Trim() : "";
            _outlinePage = 0;
            Say(_outlineFilter == "" ? "object list: every object" : $"object list: {OutlineAll.Count} matching \"{_outlineFilter}\"");
            return;
        }
        if (field == "layer")
        {
            if (key == "enter") RenameLayer(_typed.Trim());
            else Say("layer name not changed");
            return;
        }
        if (key != "enter")
        {
            Say(field == "prefab" ? "prefab not saved" : field == "credit" ? "credit not added" : field is "rights" or "licence" ? "not changed" : $"{field} not changed");
            return;
        }
        string text = _typed.Trim();
        if (field is "rights" or "licence")   // 9.2: the source / permission line, an import's licence line (Licence.cs)
        {
            TypedLicence(field, text);
            return;
        }
        if (field == "credit")
        {
            AddCredit(text);
            return;
        }
        if (field == "prefab")
        {
            SavePrefab(text);
            return;
        }
        if (field == "author") _doc.Author = text;
        else _doc.Name = text == "" ? "Untitled map" : text;
        _settingsDirty = true;
        Say(field == "author" ? $"author: {(text == "" ? "(none)" : text)}" : $"map name: {_doc.Name} (the name the game shows)");
    }

    // ---- modes ----

    // the modes the map is made for: ticked ones, or (automatic) Battle and every mode its markers make ready
    public bool ModeOn(MphRead.GameMode mode) => _doc.Modes is { } list ? list.Contains(mode.ToString())
        : mode == MphRead.GameMode.Battle || MissingFor(mode) == null;

    public string ModeLabel(MphRead.GameMode mode)
    {
        // (automatic or not is the "Modes automatic" row's)
        return (ModeOn(mode) ? "ON" : "OFF") + (MissingFor(mode) is string miss ? $": needs {miss}" : mode == MphRead.GameMode.Battle ? "" : ": ready");
    }

    public void ToggleMode(MphRead.GameMode mode)
    {
        _doc.Modes ??= PlayModes.Where(ModeOn).Select(m => m.ToString()).ToList();
        if (!_doc.Modes.Remove(mode.ToString())) _doc.Modes.Add(mode.ToString());
        _settingsDirty = true;
        Say($"{mode} {(ModeOn(mode) ? "ON" : "OFF")}" + (ModeOn(mode) && MissingFor(mode) is string miss ? $" - it still needs {miss} (M places it)" : ""));
    }

    public void AutoModes()
    {
        _doc.Modes = null;
        _settingsDirty = true;
        Say("modes: automatic (Battle and every mode the markers make ready)");
    }

    public bool ModesAuto => _doc.Modes == null;

    // ---- Setting.Music / Setting.Players (MapEditorScreen.Choices / Chosen / Choose send them here) ----

    IReadOnlyList<string> MapChoices(Setting s) => s switch
    {
        Setting.Music => MusicRooms.Prepend(0).Select(MusicName).ToList(),
        Setting.Players => Enumerable.Range(PlayersMin, PlayersMax - PlayersMin + 1).Select(n => $"{n} hunters (you + {n - 1} bots)").ToList(),
        _ => Array.Empty<string>(),
    };

    int MapChosen(Setting s) => s switch
    {
        Setting.Music => _doc.Music <= 0 ? 0 : Array.IndexOf(MusicRooms, _doc.Music) + 1,
        Setting.Players => MapPlayers - PlayersMin,
        _ => -1,
    };

    void ChooseMap(Setting s, int index)
    {
        switch (s)
        {
        case Setting.Music:
            _doc.Music = index == 0 ? 0 : MusicRooms[index - 1];
            _settingsDirty = true;
            Say($"music: {MusicLabel}" + (_doc.Music > 0 ? " (plays in the match)" : ""));
            break;
        case Setting.Players:
            _doc.Players = PlayersMin + index;
            _settingsDirty = true;
            Say($"a map for {_doc.Players} hunters: PLAY with bots (Shift+F5) brings {_doc.Players - 1}");
            break;
        }
    }

    // ---- budget meter ----

    public readonly record struct BudgetRow(string Name, string Value, bool Over, bool Near);

    // the menu asks every frame: kept until the blocks or the objects change
    List<BudgetRow>? _budget;
    (int, int, int) _budgetKey;

    public IReadOnlyList<BudgetRow> Budget()
    {
        var key = (_meshedVersion, _markerVersion, _doc.Markers.Count);
        if (_budget != null && key == _budgetKey) return _budget;
        _budgetKey = key;
        var rows = _budget = new List<BudgetRow>();
        int tris = _drawTris.Count;
        // the collision's points or planes can pass the format's 65,535 before the triangles do (red, named, the match can't start)
        MphRead.Utility.MphCollisionLists coll = CollisionSize;
        if (tris <= MapCompiler.TriangleHardLimit && coll.TooBig)
        {
            (int n, string what) = coll.Points.Count >= coll.Planes.Count ? (coll.Points.Count, "collision points") : (coll.Planes.Count, "collision planes");
            if (coll.Polygons > n) (n, what) = (coll.Polygons, "collision polygons");
            rows.Add(new("Triangles", $"{n:N0} {what} / {MphRead.Utility.MphCollisionLists.Limit:N0}", true, true));
        }
        else rows.Add(new("Triangles", $"{tris:N0} / {(tris > MapCompiler.TriangleSoftLimit ? MapCompiler.TriangleHardLimit : MapCompiler.TriangleSoftLimit):N0}",
            tris > MapCompiler.TriangleHardLimit, tris > MapCompiler.TriangleSoftLimit));
        void Count(string name, string kind, int max)
        {
            int n = _doc.Markers.Count(m => m.Kind == kind);
            rows.Add(new(name, $"{n} / {max}", n > max, n >= max * 3 / 4));
        }
        Count("Start points", MapMarker.Spawn, SpawnMax);
        Count("Pickups", MapMarker.Item, PickupMax);
        Count("Jump pads", MapMarker.Pad, PadMax);
        Count("Teleporters", MapMarker.Tele, TeleMax);
        Count("Nodes", MapMarker.Node, NodeMax);
        Count("Lights", MapMarker.Light, LightMax);
        Count("Volumes", MapMarker.Volume, VolumeMax);
        Count("Shapes", MapMarker.Shape, ShapeMax);
        Count("Decals", MapMarker.Decal, DecalMax);
        Count("Objects", MapMarker.Object, ObjectMax);
        float world = BlockWorld.Size * BlockWorld.Unit;
        if (_drawTris.Count == 0) rows.Add(new("Size", $"empty (space {world:0})", false, false));
        else
        {
            Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
            foreach (BlockMesher.Tri t in _drawTris)
            {
                lo = Vector3.ComponentMin(lo, Vector3.ComponentMin(t.A, Vector3.ComponentMin(t.B, t.C)));
                hi = Vector3.ComponentMax(hi, Vector3.ComponentMax(t.A, Vector3.ComponentMax(t.B, t.C)));
            }
            Vector3 size = hi - lo;
            float big = MathF.Max(size.X, MathF.Max(size.Y, size.Z));
            rows.Add(new("Size", $"{size.X:0} x {size.Y:0} x {size.Z:0} (space {world:0})", false, big > world * 0.9f));
        }
        return rows;
    }
}
