using System;
using System.Collections.Generic;
using System.Linq;
using MphRecomp.Arenas.Editor;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// Brush tools B2 "free corners" (docs/MAP_EDITOR.md 4c, owner 2026-11-26). The picked free solid (one pick, no Shift+click
// group) shows handles, built on survey batch 2's area-box handles (MapEditorScreen.Handles.cs): a dot on each corner
// (yellow), on each edge's middle (cyan) and on each face's middle (green), only on the sides turned to the camera. Point at
// one (it turns white) and drag it with the left mouse, any click tool; a click that doesn't drag still paints the face.
// - A corner or an edge moves level (along the floor at its height); hold Alt for straight up / down. The solid is rebuilt
//   round its corners (SolidDrag.MoveCorners): a face that bends splits into flat ones. A face moves its plane straight out
//   or in (the faces round it keep their angle, SolidDrag.MoveFace).
// - Object snap on: the grabbed corner lands on the grid shown ([ ]), Shift held while dragging: 1/24 of it (the steps a
//   block's angled corner takes); near another solid's corner (or another corner of this one) it lands right on it, so
//   neighbours meet without cracks (within 0.4 of the step; with Shift, 0.4 of the fine step). Snap off: exactly where you drag.
// - It must stay convex (owner 2026-11-26 [20691a0e] "Refuse it"): a drag that would dent it inward, swallow a corner, flatten
//   it or leave it thinner than SolidMesher.MinThick stops at the last good shape, the handle turns red and the status line
//   says why. A drag that never changed anything leaves no undo step and nothing unsaved; one that did is one undo step.
public sealed partial class MapEditorScreen
{
    // the picked solid's handles this frame: Kind 0 a corner, 1 an edge, 2 a face; Index into SolidDrag.Topo's corners /
    // edges / faces
    readonly List<(int Kind, int Index, Vector3 At)> _sHandles = new();
    SolidDrag.Topo? _sTopo;
    MapMarker? _sTopoFor;                   // _sTopo is this solid's at this EditVersion (worked out again only after an edit)
    long _sTopoVersion = -1;
    double _sHandleMs;                      // the handles' cost a frame (update + lines, a running average): `solidperf`
    int _sHover = -1;
    static readonly string[] HandleKinds = { "corner", "edge", "face" };
    static readonly Vector3 CornerCol = new(1f, 0.85f, 0.2f), EdgeCol = new(0.3f, 0.9f, 1f), FaceCol = new(0.4f, 1f, 0.5f), RefuseCol = new(1f, 0.25f, 0.25f);

    // a drag in progress
    (int Kind, int Index)? _sDrag;
    MapMarker? _sdFor;
    List<SolidFace>? _sdFaces;              // the solid as the drag found it
    Vector3 _sdAt, _sdGrab, _sdNow;         // its spot then; the handle's spot then; the handle's spot now
    SolidDrag.Topo? _sdTopo;
    int[] _sdCorners = Array.Empty<int>();  // the corners a corner / edge drag moves
    Vector3[] _sdSnapTo = Array.Empty<Vector3>();   // corners a dragged corner snaps onto (other solids', this one's still ones)
    Vector2 _sdFrom;
    bool _sdMoved, _sdEdit, _sdPaint;
    byte[]? _sdBefore;
    long _sdVersion;
    Vector3 _sdLast = new(float.NaN);      // the last world move tried
    string? _sdWhy;                         // the last refusal (the handle is red while it stands)

    public bool SolidDragging => _sDrag != null;
    public string? SolidDragRefusal => _sdWhy;

    // the solid the handles are on: the one picked object, a free solid, not on a hidden / locked layer, no other mode
    MapMarker? HandleSolid() => _picked is { IsSolid: true, Faces: not null } p && _multi.Count == 0 && Free(p) && !SliceTool && !CarveTool && _aim == null && !_dragging ? p : null;

    Vector3 SolidDirToWorld(MapMarker m, Vector3d local) => Vector3.Transform(SolidMesher.F(local), SolidMesher.Turn(m));

    // the handles of solid m (world spots), those on faces turned to the camera
    void BuildSolidHandles(MapMarker m)
    {
        _sHandles.Clear();
        if (_sTopoFor != m || _sTopoVersion != EditVersion)
        {
            _sTopo = SolidDrag.Topology(m.Faces!);
            (_sTopoFor, _sTopoVersion) = (m, EditVersion);
        }
        if (_sTopo == null) return;
        var cornerSeen = new HashSet<int>();
        var edgeSeen = new HashSet<(int, int)>();
        foreach ((int f, List<int> loop) in _sTopo.Faces)
        {
            Vector3 mid = SolidMesher.ToWorld(m, SolidMesher.F(loop.Aggregate(Vector3d.Zero, (s, k) => s + _sTopo.Corners[k]) / loop.Count));
            (Vector3d n, _) = SolidMesher.Plane(m.Faces![f]);
            if (Vector3.Dot(SolidDirToWorld(m, n), _cam - mid) <= 0) continue;
            _sHandles.Add((2, _sTopo.Faces.FindIndex(x => x.Face == f), mid));
            for (int q = 0; q < loop.Count; q++)
            {
                int a = loop[q], b = loop[(q + 1) % loop.Count];
                if (cornerSeen.Add(a)) _sHandles.Add((0, a, SolidMesher.ToWorld(m, SolidMesher.F(_sTopo.Corners[a]))));
                (int, int) e = (Math.Min(a, b), Math.Max(a, b));
                if (edgeSeen.Add(e)) _sHandles.Add((1, _sTopo.Edges.IndexOf(e), SolidMesher.ToWorld(m, SolidMesher.F((_sTopo.Corners[a] + _sTopo.Corners[b]) / 2))));
            }
        }
    }

    // once a frame after the area handles, before the select clicks: the hovered handle, a press on it starts its drag
    void UpdateSolidHandles(ref EditorInput i)
    {
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        UpdateSolidHandlesTimed(ref i);
        HandleTime(t0);
    }

    void HandleTime(long t0)
    {
        double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - t0) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        _sHandleMs += (ms - _sHandleMs) / 60;
    }

    public string SolidPerfText => FormattableString.Invariant($"solid handles {_sHandleMs:0.0000} ms a frame (avg, update + lines), {_sHandles.Count} handles");

    void UpdateSolidHandlesTimed(ref EditorInput i)
    {
        _sHover = -1;
        _sHandles.Clear();
        MapMarker? m = HandleSolid();
        if (_sDrag != null)
        {
            if (_sdFor != null && !_doc.Markers.Contains(_sdFor))
            {
                // an undo / redo (or a delete) mid-drag swapped the solid away: drop the drag, no step of its own
                _sDrag = null;
                _sdEdit = false;
                _sdBefore = null;
            }
            else if (m == null || m != _sdFor) EndSolidDrag();
            else if (i.AreaHeld) DragSolid(i, m);
            else EndSolidDrag();
            i.Paint = i.AreaPress = false;
            return;
        }
        if (m == null || i.Looking) return;
        BuildSolidHandles(m);
        var mouse = new Vector2(i.MouseX, i.MouseY);
        float best = HandlePx;
        for (int k = 0; k < _sHandles.Count; k++)
        {
            if (ToScreen(_sHandles[k].At) is not Vector2 s) continue;
            // a corner wins over the edges and faces it sits by
            float dist = (s - mouse).Length * (_sHandles[k].Kind == 0 ? 0.75f : _sHandles[k].Kind == 1 ? 0.9f : 1);
            if (dist < best)
            {
                best = dist;
                _sHover = k;
            }
        }
        if (_sHover < 0 || !(i.Paint || i.AreaPress) || i.Shift) return;   // Shift+click: picks more (UpdateSelect)
        StartSolidDrag(m, _sHover, mouse, i.Paint && !SelectTool);
        i.Paint = i.AreaPress = false;
        if (!i.AreaHeld) EndSolidDrag();   // a press with no hold (the P key): a click
    }

    void StartSolidDrag(MapMarker m, int handle, Vector2 mouse, bool paint)
    {
        (int kind, int index, Vector3 at) = _sHandles[handle];
        _sDrag = (kind, index);
        _sdFor = m;
        _sdFaces = m.Faces!.Select(f => f.Clone()).ToList();
        _sdAt = new Vector3(m.X, m.Y, m.Z);
        _sdTopo = _sTopo;
        _sdGrab = _sdNow = at;
        _sdFrom = mouse;
        _sdMoved = _sdEdit = false;
        _sdPaint = paint;
        _sdBefore = null;
        _sdLast = new Vector3(float.NaN);
        _sdWhy = null;
        _sdCorners = kind == 0 ? new[] { index } : kind == 1 ? new[] { _sdTopo!.Edges[index].A, _sdTopo.Edges[index].B } : Array.Empty<int>();
        // what a corner snaps onto: every other shown solid's corners, and this one's corners that stay put
        var snap = new List<Vector3>();
        if (kind != 2)
        {
            foreach (MapMarker o in _doc.Markers)
            {
                if (o == m || !o.IsSolid || o.Faces == null || !Shown(o)) continue;
                if (SolidDrag.Topology(o.Faces) is SolidDrag.Topo t) snap.AddRange(t.Corners.Select(c => SolidMesher.ToWorld(o, SolidMesher.F(c))));
            }
            for (int c = 0; c < _sdTopo!.Corners.Count; c++)
            {
                if (!_sdCorners.Contains(c)) snap.Add(SolidMesher.ToWorld(m, SolidMesher.F(_sdTopo.Corners[c])));
            }
        }
        _sdSnapTo = snap.ToArray();
    }

    void DragSolid(EditorInput i, MapMarker m)
    {
        if (!_sdMoved && (new Vector2(i.MouseX, i.MouseY) - _sdFrom).Length < 4) return;
        _sdMoved = true;
        (Vector3 o, Vector3 d) = AimRay(i);
        (int kind, int index) = _sDrag!.Value;
        Vector3 move;
        if (kind == 2)
        {
            // a face: along its normal, the point on that line nearest the aim ray
            int fi = _sdTopo!.Faces[index].Face;
            (Vector3d ln, _) = SolidMesher.Plane(_sdFaces![fi]);
            Vector3 n = SolidDirToWorld(m, ln).Normalized();
            if (ClosestOnLine(_sdGrab, n, o, d) is not float s) return;
            move = FaceMove(n, s, i.Shift);
        }
        else
        {
            Vector3 p;
            if (i.Alt)
            {
                if (ClosestOnLine(_sdGrab, Vector3.UnitY, o, d) is not float s) return;
                p = _sdGrab + Vector3.UnitY * s;
            }
            else
            {
                if (MathF.Abs(d.Y) < 1e-3f) return;
                float t = (_sdGrab.Y - o.Y) / d.Y;
                if (t <= 0) return;
                p = o + d * t;
                if ((p - _sdGrab).Length > 64) p = _sdGrab + (p - _sdGrab).Normalized() * 64;
            }
            move = CornerMove(StartCorners(m), p - _sdGrab, i.Alt, i.Shift);
        }
        TrySolidMove(m, move);
    }

    // the corners being dragged, in the world, where the drag found them
    Vector3[] StartCorners(MapMarker m)
    {
        Quaternion turn = SolidMesher.Turn(m);
        return _sdCorners.Select(c => Vector3.Transform(SolidMesher.F(_sdTopo!.Corners[c]), turn) + _sdAt).ToArray();
    }

    // the point on the line (p + n s) nearest the ray (o + d t): its s, or null when they run side by side
    static float? ClosestOnLine(Vector3 p, Vector3 n, Vector3 o, Vector3 d)
    {
        Vector3 w = p - o;
        float b = Vector3.Dot(n, d), dd = Vector3.Dot(n, w), e = Vector3.Dot(d, w);
        float den = 1 - b * b;
        if (den < 1e-4f) return null;
        return (b * e - dd) / den;
    }

    float FineStep(bool fine) => fine ? SnapStep / BlockWorld.Steps : SnapStep;

    // a face's world move for s along its normal n: snap on, along its main axis to the grid (as the wheel steps it), so a
    // face on the grid stays on it; off, exactly s
    Vector3 FaceMove(Vector3 n, float s, bool fine)
    {
        if (!ObjectSnap) return n * s;
        int k = MathF.Abs(n.Y) >= MathF.Abs(n.X) && MathF.Abs(n.Y) >= MathF.Abs(n.Z) ? 1 : MathF.Abs(n.X) >= MathF.Abs(n.Z) ? 0 : 2;
        float g = FineStep(fine), along = s / n[k];   // the move along axis k that moves the plane s
        float at = _sdGrab[k] - BlockWorld.Origin[k];
        float snapped = MathF.Round((at + along) / g) * g - at;
        var move = Vector3.Zero;
        move[k] = snapped;
        return move;
    }

    // a corner / edge drag's world move for the raw move: onto a corner within reach, else the first corner on the grid
    // (level: X and Z, Alt: Y), else exact
    Vector3 CornerMove(Vector3[] corners, Vector3 raw, bool alt, bool fine)
    {
        if (!ObjectSnap || corners.Length == 0) return raw;
        // the corner magnet: 0.4 of the step the drag snaps to; Shift's fine steps shrink it with them (11-27), so a
        // fine drag can stop a step short of another corner instead of jumping onto it
        float reach = fine ? FineStep(true) * 0.4f : MathF.Max(SnapStep * 0.4f, 0.12f);
        Vector3? onto = null;
        foreach (Vector3 c in corners)
        {
            Vector3 at = c + raw;
            foreach (Vector3 s in _sdSnapTo)
            {
                float dist = (s - at).Length;
                if (dist < reach)
                {
                    reach = dist;
                    onto = s - c;
                }
            }
        }
        if (onto is Vector3 v) return v;
        float g = FineStep(fine);
        Vector3 a = corners[0], to = a + raw;
        for (int k = 0; k < 3; k++)
        {
            if (alt != (k == 1)) to[k] = a[k];   // level: Y stays; Alt: X and Z stay
            else to[k] = BlockWorld.Origin[k] + MathF.Round((to[k] - BlockWorld.Origin[k]) / g) * g;
        }
        return to - a;
    }

    // the solid as the drag found it, moved by `move` (world): kept, or refused (the last good shape stays)
    void TrySolidMove(MapMarker m, Vector3 move)
    {
        if ((move - _sdLast).LengthSquared < 1e-10f) return;
        _sdLast = move;
        (int kind, int index) = _sDrag!.Value;
        Vector3d local = SolidMesher.D(SolidMesher.DirToLocal(m, move));
        List<SolidFace>? faces;
        string? why;
        if (move.LengthSquared < 1e-10f)
        {
            faces = _sdFaces!.Select(f => f.Clone()).ToList();
            why = null;
        }
        else if (kind == 2) faces = SolidDrag.MoveFace(_sdFaces!, _sdTopo!.Faces[index].Face, local, out why);
        else faces = SolidDrag.MoveCorners(_sdFaces!, _sdTopo!, _sdCorners, local, out why);
        if (faces == null)
        {
            if (_sdWhy != why) Say($"free solid: {why}", 5);
            _sdWhy = why;
            return;
        }
        _sdWhy = null;
        if (!_sdEdit)
        {
            (_sdBefore, _sdVersion) = BeginEdit(false);   // the first real change: the undo step starts from the shape before
            _sdEdit = true;
        }
        (m.X, m.Y, m.Z) = (_sdAt.X, _sdAt.Y, _sdAt.Z);
        m.Faces = faces;
        SolidMesher.Normalize(m);
        // float noise round 0 showed as "-0" in the panel
        if (MathF.Abs(m.X) < 1e-4f) m.X = 0;
        if (MathF.Abs(m.Y) < 1e-4f) m.Y = 0;
        if (MathF.Abs(m.Z) < 1e-4f) m.Z = 0;
        _markerVersion++;
        _sdNow = _sdGrab + move;
    }

    void EndSolidDrag()
    {
        if (_sDrag is not (int kind, int index)) return;
        MapMarker? m = _sdFor;
        _sDrag = null;
        _sdFor = null;
        if (_sdEdit)
        {
            EndEdit(_sdBefore, _sdVersion, false, $"drag a solid's {HandleKinds[kind]}");
            if (m != null) Say($"free solid: {HandleKinds[kind]} moved ({m.SX:0.##} x {m.SY:0.##} x {m.SZ:0.##}, {m.Faces!.Count} faces; Ctrl+Z puts it back)", 5);
        }
        else if (!_sdMoved && _sdPaint && m != null)
        {
            // a click on a handle, not a drag: the paint click B1 gives a picked solid (a face handle: that face)
            int fi = kind == 2 ? _sdTopo!.Faces[index].Face : _selShape == m ? SolidMesher.FaceAt(m, _hitPoint, _hitNormal) : -1;
            if (fi >= 0) PaintSolidFace(m, fi);
        }
        else if (_sdWhy != null) Say($"free solid: {_sdWhy} (nothing changed)", 5);
        _sdBefore = null;
        _sdWhy = _sdMoved && _sdEdit ? null : _sdWhy;
    }

    void SolidHandleLines(List<float> lines)
    {
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        SolidHandleLinesTimed(lines);
        HandleTime(t0);
    }

    void SolidHandleLinesTimed(List<float> lines)
    {
        if (_sDrag is (int dk, _))
        {
            float r = (_cam - _sdNow).Length * 0.012f + 0.05f;
            Vector3 col = _sdWhy != null ? RefuseCol : new Vector3(1, 1, 1);
            CubeLines(lines, _sdNow - new Vector3(r), _sdNow + new Vector3(r), col);
            if (_sdWhy != null)
            {
                // where the refused drag wanted it: a red cross at the aim
                Vector3 to = _sdGrab + _sdLast;
                if (!float.IsNaN(to.X))
                {
                    Line(lines, to - new Vector3(r, 0, r), to + new Vector3(r, 0, r), RefuseCol);
                    Line(lines, to - new Vector3(r, 0, -r), to + new Vector3(r, 0, -r), RefuseCol);
                    Line(lines, _sdNow, to, RefuseCol);
                }
            }
            if (dk != 2 && _hasSel) Line(lines, _sdNow, _sdNow - new Vector3(0, _sdNow.Y - _sdGrab.Y, 0), col);
            return;
        }
        for (int k = 0; k < _sHandles.Count; k++)
        {
            (int kind, _, Vector3 at) = _sHandles[k];
            float r = ((_cam - at).Length * 0.010f + 0.04f) * (kind == 0 ? 1 : 0.8f);
            Vector3 col = k == _sHover ? new Vector3(1, 1, 1) : kind == 0 ? CornerCol : kind == 1 ? EdgeCol : FaceCol;
            CubeLines(lines, at - new Vector3(r), at + new Vector3(r), col);
        }
    }

    string? SolidHandleHint
    {
        get
        {
            string snap = ObjectSnap ? $"snaps to the {SnapStep:0.##} grid (hold Shift: 1/24 of it) and onto solids' corners" : "Object snap off: exact";
            if (_sDrag is (int kind, _))
            {
                string how = kind == 2 ? "move the mouse = the face out / in" : "move the mouse = along the floor level   hold Alt = straight up / down";
                string state = _sdWhy != null ? $"   REFUSED: {_sdWhy}" : "";
                return $"DRAGGING A SOLID'S {HandleKinds[kind].ToUpperInvariant()}:   {how}   {snap}   let go = done{state}";
            }
            if (_sHover < 0) return null;
            int k = _sHandles[_sHover].Kind;
            string what = k == 2 ? "drag = move this face out / in (the faces round it keep their angle)"
                : $"drag = move this {HandleKinds[k]} (level; Alt: up / down)";
            return $"SOLID {HandleKinds[k].ToUpperInvariant()}:   {what}   {snap}   it stays convex: a drag that would dent it is refused   click = paint the face";
        }
    }

    // ---- testing (the script's soliddrag / dragcheck) ----

    // a drag of the picked solid's handle kind / index by the world move `raw` (as the mouse would give it: level unless alt),
    // snapped as the drag snaps it; false = no such handle
    public bool ScriptSolidDrag(int kind, int index, Vector3 raw, bool alt = false, bool fine = false)
    {
        MapMarker? m = HandleSolid();
        if (m == null) return false;
        BuildSolidHandles(m);
        int h = _sTopo == null ? -1 : HandleIndex(kind, index, m);
        if (h < 0) return false;
        StartSolidDrag(m, h, Vector2.Zero, false);
        _sdMoved = true;
        Vector3 move;
        if (kind == 2)
        {
            (Vector3d ln, _) = SolidMesher.Plane(_sdFaces![_sdTopo!.Faces[index].Face]);
            Vector3 n = SolidDirToWorld(m, ln).Normalized();
            move = FaceMove(n, Vector3.Dot(raw, n), fine);
        }
        else move = CornerMove(StartCorners(m), raw, alt, fine);
        TrySolidMove(m, move);
        EndSolidDrag();
        return true;
    }

    // a handle of that kind and index, also one on a side turned away (the check drags those too)
    int HandleIndex(int kind, int index, MapMarker m)
    {
        int h = _sHandles.FindIndex(x => x.Kind == kind && x.Index == index);
        if (h >= 0) return h;
        SolidDrag.Topo t = _sTopo!;
        Vector3d at = kind == 0 ? t.Corners[index] : kind == 1 ? (t.Corners[t.Edges[index].A] + t.Corners[t.Edges[index].B]) / 2
            : t.Faces[index].Loop.Aggregate(Vector3d.Zero, (s, k) => s + t.Corners[k]) / t.Faces[index].Loop.Count;
        _sHandles.Add((kind, index, SolidMesher.ToWorld(m, SolidMesher.F(at))));
        return _sHandles.Count - 1;
    }

    // the picked solid's handles for a script: "kind index screenX screenY" per handle
    public IEnumerable<string> HandleList()
    {
        if (HandleSolid() is not MapMarker m) yield break;
        BuildSolidHandles(m);
        foreach ((int kind, int index, Vector3 at) in _sHandles)
        {
            Vector2? s = ToScreen(at);
            yield return FormattableString.Invariant($"{HandleKinds[kind]} {index} at {at.X:0.##};{at.Y:0.##};{at.Z:0.##} screen {s?.X:0};{s?.Y:0}");
        }
    }
}
