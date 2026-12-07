using System;
using System.Collections.Generic;
using System.Linq;
using MphRecomp.Arenas.Editor;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// Map maker survey batch 2 (owner 2026-11-26 "Yes, add to batch 2": better selecting). Three things:
// - Handles on the area box: a small square at the middle of each side of the area and one on its top (the 3D box's
//   depth). Point at one (it turns white) and drag it with the left mouse: a side moves that edge of the area, the top
//   sets how deep the box goes (as Alt+wheel does). Any click tool; the drag doesn't paint.
// - Shift+click on an object adds it to the picked ones (or takes it out); the first stays the main pick (its panel).
//   Delete deletes them all, a drag moves them all together, OBJECTS > LAYERS puts them all on a layer.
// - EDIT > Pick the objects in the area: every object in the area's box (its 3D box with a depth) becomes picked.
public sealed partial class MapEditorScreen
{
    readonly HashSet<MapMarker> _multi = new();     // picked besides _picked (empty when nothing is picked)
    int _handle = -1, _handleDrag = -1;             // hovered / dragged handle: 0-3 the sides (u-, u+, v-, v+), 4 the top
    const float HandlePx = 9;                       // how near the cursor (pixels) picks a handle

    public int PickedCount => _picked == null ? 0 : 1 + _multi.Count;

    // the main pick first, then the others
    List<MapMarker> PickedAll()
    {
        var all = new List<MapMarker>();
        if (_picked != null) all.Add(_picked);
        all.AddRange(_multi.Where(m => m != _picked));
        return all;
    }

    void TogglePick(MapMarker m)
    {
        if (m == _picked)
        {
            // the main pick out: the next one takes its place
            MapMarker? next = _multi.FirstOrDefault();
            if (next != null) _multi.Remove(next);
            _picked = next;
            _pickedIndex = next == null ? -1 : _doc.Markers.IndexOf(next);
        }
        else if (!_multi.Remove(m)) _multi.Add(m);
        Say(PickedCount == 0 ? "nothing picked" : $"{PickedCount} object{(PickedCount == 1 ? "" : "s")} picked: drag one to move them all   X / Delete deletes them   Shift+click another: add / take out", 5);
    }

    // after undo / redo (the markers are copies then) and deletes: only the ones still in the map
    void PruneMulti()
    {
        if (_multi.Count > 0) _multi.RemoveWhere(m => !_doc.Markers.Contains(m) || m == _picked);
        if (_picked == null) _multi.Clear();
    }

    public bool CanPickInArea => _hasArea && !_dragging;

    public void PickInArea()
    {
        if (!_hasArea || _dragging)
        {
            Say("select an area first (F, drag across a face), then pick the objects in it");
            return;
        }
        Vector3i min, max;
        int g = _areaG;
        if (_areaDepth != 0) DepthBox(out min, out max);
        else if (!CopyBox(out min, out max, out g)) return;
        List<MapMarker> marks = MarksIn(min, max, g, true);
        EndGrab();
        _multi.Clear();
        _picked = marks.FirstOrDefault();
        _pickedIndex = _picked == null ? -1 : _doc.Markers.IndexOf(_picked);
        foreach (MapMarker m in marks.Skip(1)) _multi.Add(m);
        Say(marks.Count == 0 ? "no objects in the area's box (Alt+wheel makes the box deeper)"
            : $"{marks.Count} object{(marks.Count == 1 ? "" : "s")} picked from the area: drag one to move them all   X / Delete deletes them   OBJECTS > LAYERS puts them on a layer", 6);
    }

    // a drag of the main pick moved it by `delta`: the others go the same way
    void MoveOthers(Vector3 delta)
    {
        if (_multi.Count == 0 || delta.LengthSquared < 1e-8f) return;
        foreach (MapMarker m in _multi)
        {
            if (m == _picked || !Free(m)) continue;
            m.X += delta.X; m.Y += delta.Y; m.Z += delta.Z;
            if (m.Kind is MapMarker.Pad or MapMarker.Tele or MapMarker.Object) { m.TX += delta.X; m.TY += delta.Y; m.TZ += delta.Z; }
        }
    }

    // ---- the area box's handles ----

    // the handles in world space: the sides' middles on the area's face, the top at the box's far face
    Vector3[] HandleSpots()
    {
        int a = _areaAxis, u = a == 0 ? 1 : 0, v = a == 2 ? 1 : 2;
        Vector3 lo = BlockWorld.ToWorld(AreaMin), hi = BlockWorld.ToWorld(AreaMax3 + new Vector3i(_areaG));
        float face = _areaSide == 1 ? hi[a] : lo[a];
        float sign = _areaSide == 1 ? 1 : -1;
        float cell = _areaG * BlockWorld.Unit;
        float depth = _areaDepth > 0 ? _areaDepth * cell : _areaDepth < 0 ? (_areaDepth + 1) * cell - cell : 0;
        Vector3 mid = (lo + hi) / 2;
        mid[a] = face;
        Vector3 P(int axis, float value)
        {
            Vector3 p = mid;
            p[axis] = value;
            return p;
        }
        Vector3 top = mid;
        top[a] = face + sign * (depth == 0 ? cell * 0.5f : depth);
        return new[] { P(u, lo[u]), P(u, hi[u]), P(v, lo[v]), P(v, hi[v]), top };
    }

    Vector2? ToScreen(Vector3 p)
    {
        Vector4 c = new Vector4(p, 1) * (View() * Projection());
        if (c.W <= 0.01f) return null;
        return new Vector2((c.X / c.W + 1) / 2 * _width, (1 - c.Y / c.W) / 2 * _height);
    }

    // once a frame before the area / select clicks: the hovered handle, a press on it starts its drag, the drag itself
    void UpdateHandles(ref EditorInput i)
    {
        _handle = -1;
        if (!_hasArea || _dragging || i.Looking)
        {
            _handleDrag = -1;
            return;
        }
        if (_handleDrag >= 0)
        {
            if (i.AreaHeld) DragHandle(i, _handleDrag);
            else
            {
                Say($"area {AreaSize} blocks{(_areaDepth != 0 ? $", box {DepthText}" : "")}", 4);
                _handleDrag = -1;
            }
            i.Paint = i.AreaPress = false;
            _handle = _handleDrag;
            return;
        }
        Vector3[] spots = HandleSpots();
        float best = HandlePx;
        var mouse = new Vector2(i.MouseX, i.MouseY);
        for (int k = 0; k < spots.Length; k++)
        {
            if (ToScreen(spots[k]) is Vector2 s && (s - mouse).Length < best)
            {
                best = (s - mouse).Length;
                _handle = k;
            }
        }
        if (_handle >= 0 && (i.Paint || i.AreaPress))
        {
            _handleDrag = _handle;
            _areaFrom = AreaMin;          // the drag moves the min / max edges
            _areaTo = AreaMax3;
            i.Paint = i.AreaPress = false;
            if (!i.AreaHeld) _handleDrag = -1;
        }
    }

    void DragHandle(EditorInput i, int h)
    {
        (Vector3 o, Vector3 d) = AimRay(i);
        int a = _areaAxis, g = _areaG;
        if (h == 4)
        {
            // the top: the point on the area's normal line nearest the aim ray gives the depth in cells
            Vector3 mid = HandleSpots()[4];
            mid[a] = BlockWorld.ToWorld(new Vector3(_areaFrom[a] + (_areaSide == 1 ? g : 0)))[a];
            var n = Vector3.Zero;
            n[a] = _areaSide == 1 ? 1 : -1;
            // closest points of the two lines (mid + n s) and (o + d t)
            Vector3 w = mid - o;
            float b = Vector3.Dot(n, d), dd = Vector3.Dot(n, w), e = Vector3.Dot(d, w);
            float den = 1 - b * b;
            if (den < 1e-4f) return;
            float s = (b * e - dd) / den;
            int cells = (int)MathF.Round(s / (g * BlockWorld.Unit));
            _areaDepth = Math.Clamp(cells == 0 ? -1 : cells, -AreaMax, AreaMax);
            return;
        }
        // a side: the aim on the area's face plane, snapped; that edge follows it
        int u = a == 0 ? 1 : 0, v = a == 2 ? 1 : 2;
        int axis = h < 2 ? u : v;
        bool high = h % 2 == 1;
        float plane = BlockWorld.ToWorld(new Vector3(_areaFrom[a] + (_areaSide == 1 ? g : 0)))[a];
        if (MathF.Abs(d[a]) < 1e-5f) return;
        float t = (plane - o[a]) / d[a];
        if (t <= 0) return;
        Vector3i cell = Snap(o + d * t);
        int span = (AreaMax - 1) * g;
        if (high) _areaTo[axis] = Math.Clamp(cell[axis], _areaFrom[axis], Math.Min(_areaFrom[axis] + span, BlockWorld.Size - g));
        else _areaFrom[axis] = Math.Clamp(cell[axis], Math.Max(_areaTo[axis] - span, 0), _areaTo[axis]);
    }

    public bool OnHandle => _handle >= 0;

    void HandleLines(List<float> lines)
    {
        if (!_hasArea || _dragging) return;
        Vector3[] spots = HandleSpots();
        for (int k = 0; k < spots.Length; k++)
        {
            float r = (_cam - spots[k]).Length * 0.012f + 0.05f;
            Vector3 col = k == _handle ? new Vector3(1, 1, 1) : k == 4 ? new Vector3(0.4f, 1, 0.5f) : new Vector3(0.3f, 0.9f, 1);
            CubeLines(lines, spots[k] - new Vector3(r), spots[k] + new Vector3(r), col);
            if (k == 4)
            {
                Vector3 face = (spots[0] + spots[1]) / 2;   // the area face's middle: a stem up to the top handle
                Line(lines, face, spots[k], col);
            }
        }
    }

    string? HandleHint => _handle < 0 ? null : _handle == 4
        ? $"AREA HANDLE (top):   drag = how deep the 3D box goes ({DepthText})"
        : $"AREA HANDLE (side):   drag = move this edge of the area ({AreaSize} blocks)";
}
