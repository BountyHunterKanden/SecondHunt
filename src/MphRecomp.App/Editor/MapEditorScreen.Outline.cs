using System;
using System.Collections.Generic;
using System.Linq;
using MphRecomp.Arenas.Editor;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// Map maker survey batch 2 (docs/MAP_EDITOR.md 10d): the object list (F2, or OBJECTS > Object list), a panel at the top
// left: every object in the map with its layer and where it is, a search box (click it and type: name, kind or layer),
// pages of rows. A click on a row flies the camera there (as the check list's click does) and picks it; Shift+click adds it
// to the picked objects. A hidden layer's objects are listed dim (a click flies there but doesn't pick), a locked one's
// marked. The host draws it (MapEditorOutlineView); this is the list and the clicks.
public sealed partial class MapEditorScreen
{
    public bool ShowOutline;
    string _outlineFilter = "";
    int _outlinePage;
    public const int OutlinePageRows = 14;

    public readonly record struct OutlineRow(int Index, string Name, string Layer, string Where, bool Picked, bool Hidden, bool Locked);

    public string OutlineSearch => Typing == "search" ? _typed : _outlineFilter;
    public bool OutlineTyping => Typing == "search";

    public void ToggleOutline()
    {
        ShowOutline = !ShowOutline;
        if (ShowOutline) Say($"object list: {_doc.Markers.Count} objects. Click one: go there and pick it   Shift+click: pick more   F2: hide", 5);
    }

    public void StartOutlineSearch()
    {
        ShowOutline = true;
        StartTyping("search");
    }

    public void ClearOutlineSearch()
    {
        _outlineFilter = "";
        _outlinePage = 0;
    }

    // the rows matching the search (all of them, not just this page)
    public IReadOnlyList<OutlineRow> OutlineAll
    {
        get
        {
            string f = OutlineSearch.Trim();
            var rows = new List<OutlineRow>();
            for (int i = 0; i < _doc.Markers.Count; i++)
            {
                MapMarker m = _doc.Markers[i];
                string name = ObjectName(m), layer = LayerName(m.Layer);
                if (f != "" && !name.Contains(f, StringComparison.OrdinalIgnoreCase) && !layer.Contains(f, StringComparison.OrdinalIgnoreCase)
                    && !m.Kind.Contains(f, StringComparison.OrdinalIgnoreCase)) continue;
                Vector3 p = MarkerPos(m);
                MapLayer? l = LayerAt(m.Layer);
                rows.Add(new OutlineRow(i, name, layer, $"{p.X:0.#}, {p.Y:0.#}, {p.Z:0.#}", m == _picked || _multi.Contains(m), l?.Hidden == true, l?.Locked == true));
            }
            return rows;
        }
    }

    public int OutlinePages => Math.Max(1, (OutlineAll.Count + OutlinePageRows - 1) / OutlinePageRows);
    public int OutlinePage => Math.Clamp(_outlinePage, 0, OutlinePages - 1);
    public void OutlineTurn(int dir) => _outlinePage = Math.Clamp(OutlinePage + dir, 0, OutlinePages - 1);

    public IReadOnlyList<OutlineRow> OutlineRows => OutlineAll.Skip(OutlinePage * OutlinePageRows).Take(OutlinePageRows).ToList();

    // a click on a row: fly there and pick it (shift: add it to the picked objects, or take it out)
    public void OutlineClick(int index, bool shift)
    {
        if (index < 0 || index >= _doc.Markers.Count) return;
        MapMarker m = _doc.Markers[index];
        if (!shift) FlyTo(MarkerPos(m) + new Vector3(0, 0.5f, 0));
        if (!Shown(m))
        {
            Say($"{ObjectName(m)} is on hidden layer {LayerName(m.Layer)}: show the layer (OBJECTS > LAYERS) to pick it", 5);
            return;
        }
        if (!Free(m))
        {
            Say($"{ObjectName(m)} is on locked layer {LayerName(m.Layer)}: unlock it (OBJECTS > LAYERS) to pick it", 5);
            return;
        }
        if (shift && _picked != null) TogglePick(m);
        else
        {
            EndGrab();
            _multi.Clear();
            _picked = m;
            _pickedIndex = index;
            Say($"{ObjectName(m)} (layer {LayerName(m.Layer)}): drag it to move it   X / Delete deletes it   Esc lets go", 5);
        }
    }

    // the camera from above and behind the way it faces, looking down at the spot (JumpToProblem's view)
    void FlyTo(Vector3 at)
    {
        var flat = new Vector3(MathF.Sin(_yaw), 0, -MathF.Cos(_yaw));
        Vector3 eye = at - flat * 5 + new Vector3(0, 4, 0);
        Vector3 d = (at - eye).Normalized();
        _cam = eye;
        _yaw = MathF.Atan2(d.X, -d.Z);
        _pitch = MathF.Asin(Math.Clamp(d.Y, -1, 1));
    }
}
