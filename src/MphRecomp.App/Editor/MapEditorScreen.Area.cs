using System;
using System.Collections.Generic;
using MphRecomp.Arenas.Editor;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// Area selection (owner 2026-10-30: "a way to draw a custom grid to raise or create multiple blocks at once"), like
// Sauerbraten's drag box: press on a face with the area tool (F) and drag across it. The box is one grid cell thick on the
// face's axis. Wherever the aim is, the wheel raises / lowers the whole box a cell at a time, Shift+wheel pushes all its
// faces a step, Ctrl+wheel warps a floor box into a hill or dip; with the aim on the box, a click paints them all
// (Shift+click: every side). Esc drops the box. A paint skips glass (KeepFace), and a click on a warped hill over a floor
// box paints the whole hill (OnAreaHill).
public sealed partial class MapEditorScreen
{
    bool _hasArea, _dragging;
    Vector3i _areaFrom, _areaTo;                 // the first and last cells (min corners, steps)
    int _areaG, _areaAxis, _areaSide;
    const int AreaMax = 64;                      // cells along each side
    const int WarpReach = 16;                    // cells above or below the area a warp still takes aim on

    public bool HasArea => _hasArea;
    public void ClearArea()
    {
        _hasArea = _dragging = false;
        _areaDepth = 0;
    }

    Vector3i AreaMin => Vector3i.ComponentMin(_areaFrom, _areaTo);
    Vector3i AreaMax3 => Vector3i.ComponentMax(_areaFrom, _areaTo);
    int AreaCount(int axis) => (AreaMax3[axis] - AreaMin[axis]) / _areaG + 1;

    string AreaSize
    {
        get
        {
            int u = _areaAxis == 0 ? 1 : 0, v = _areaAxis == 2 ? 1 : 2;
            return $"{AreaCount(u)} x {AreaCount(v)}";
        }
    }

    // the same size in units (blocks only match units on the 1-unit grid)
    string AreaUnits
    {
        get
        {
            int u = _areaAxis == 0 ? 1 : 0, v = _areaAxis == 2 ? 1 : 2;
            float g = _areaG * BlockWorld.Unit;
            return $"{AreaCount(u) * g:0.##} x {AreaCount(v) * g:0.##}";
        }
    }

    void UpdateArea(EditorInput i)
    {
        if (i.AreaClear) ClearArea();
        if (_hasSel && _selAxis == 1 && _selSide == 1) _airFloor = _hitPoint.Y;
        if (i.AreaPress)
        {
            if (!_hasSel && i.PanelPress)
            {
                AirPanelPress(i);
            }
            else if (!_hasSel)
            {
                Say("areas: press on a face and drag across it");
            }
            else if (i.Shift && _hasArea && _selAxis == _areaAxis && _selSide == _areaSide)
            {
                // Shift: grow the area to the aimed cell (on the area's grid)
                Vector3i to = Snap(_hitPoint);
                to[_areaAxis] = _areaFrom[_areaAxis];
                _areaTo = Clamp(to);
                Say($"area {AreaSize} blocks");
            }
            else
            {
                _areaG = Grids[_gridIndex];
                _areaAxis = _selAxis;
                _areaSide = _selSide;
                _areaFrom = _areaTo = _selCell;
                _hasArea = _dragging = true;
                _areaDepth = 0;
                _framed = false;
                _panelDrag = i.PanelPress;   // Q5: BUILD > Panel's drag makes a panel when it ends
            }
        }
        if (!_dragging) return;
        if (i.AreaHeld)
        {
            // the aim ray on the face's plane: the far corner follows it
            (Vector3 o, Vector3 d) = AimRay(i);
            int a = _areaAxis;
            float plane = BlockWorld.ToWorld(new Vector3(_areaFrom[a] + (_areaSide == 1 ? _areaG : 0)))[a];
            if (MathF.Abs(d[a]) > 1e-5f)
            {
                float t = (plane - o[a]) / d[a];
                if (t > 0)
                {
                    Vector3i to = Snap(o + d * t);
                    to[a] = _areaFrom[a];
                    _areaTo = Clamp(to);
                }
            }
            return;
        }
        _dragging = false;
        if (_panelDrag)
        {
            PlacePanel();
            return;
        }
        Say($"area {AreaSize} blocks: wheel raises / lowers it all (aim anywhere), Shift+wheel pushes its faces, click paints it, Esc drops it", 6);
    }

    // the area-grid cell holding a world point (just behind the area's face)
    Vector3i Snap(Vector3 world)
    {
        Vector3 steps = (world - BlockWorld.Origin) / BlockWorld.Unit;
        steps[_areaAxis] += _areaSide == 1 ? -0.01f : 0.01f;
        int g = _areaG;
        return new Vector3i((int)MathF.Floor(steps.X / g) * g, (int)MathF.Floor(steps.Y / g) * g, (int)MathF.Floor(steps.Z / g) * g);
    }

    // at most AreaMax cells from the first one, and inside the world
    Vector3i Clamp(Vector3i to)
    {
        int g = _areaG, span = (AreaMax - 1) * g;
        for (int k = 0; k < 3; k++)
        {
            to[k] = Math.Clamp(to[k], _areaFrom[k] - span, _areaFrom[k] + span);
            to[k] = Math.Clamp(to[k], 0, BlockWorld.Size - g);
        }
        return to;
    }

    // the wheel (raise / lower, Shift: its faces, Ctrl: hill / dip) goes to the area wherever the aim is, until Esc drops it (owner
    // 2026-11-26: "it should be locked to your control until you press esc"; it used to need the aim on the area's face)
    bool AreaHasWheel => _hasArea && !_dragging;

    // clicks go to the area: aimed at nothing, or at the area's own face inside the box (a warped hill: OnAreaHill)
    bool InArea()
    {
        if (!_hasArea || _dragging) return false;
        if (!_hasSel) return true;
        if (_selAxis != _areaAxis || _selSide != _areaSide) return false;
        Vector3 steps = (_hitPoint - BlockWorld.Origin) / BlockWorld.Unit;
        steps[_areaAxis] += _areaSide == 1 ? -0.01f : 0.01f;
        Vector3i min = AreaMin, max = AreaMax3 + new Vector3i(_areaG);
        for (int k = 0; k < 3; k++)
        {
            if (steps[k] < min[k] - 0.05f || steps[k] > max[k] + 0.05f) return false;
        }
        return true;
    }

    void AreaWheel(EditorInput i)
    {
        int g = _areaG, a = _areaAxis;
        if (i.Ctrl)
        {
            WarpArea(i);
            return;
        }
        (byte[]? before, long v) = BeginEdit(true);
        for (int n = 0; n < Math.Abs(i.Wheel); n++)
        {
            bool outward = i.Wheel > 0;
            Vector3i min = AreaMin, max = AreaMax3;
            if (i.Shift)
            {
                if (!_world.PushArea(min, max, g, a, _areaSide, !outward)) Say("area faces: they can't go further this way");
            }
            else
            {
                var shift = Vector3i.Zero;
                shift[a] = _areaSide == 1 ? g : -g;
                if (outward)
                {
                    if (!BlockWorld.InWorld(min + shift, g) || !BlockWorld.InWorld(max + shift, g))
                    {
                        Say("the area is at the edge of the world");
                        break;
                    }
                    _world.FillArea(min + shift, max + shift, g, true, TextureLibrary.Plain);
                    _areaFrom += shift;
                    _areaTo += shift;
                }
                else
                {
                    _world.FillArea(min, max, g, false);
                    if (!BlockWorld.InWorld(min - shift, g) || !BlockWorld.InWorld(max - shift, g)) break;
                    _areaFrom -= shift;
                    _areaTo -= shift;
                }
            }
            Remesh();
        }
        EndEdit(before, v, true, i.Shift ? "push area faces" : "area layers");
        Pick(i);
    }

    // Ctrl+wheel on a floor area: a smooth hill (up) or dip (down), highest in the middle, nothing at the rim
    void WarpArea(EditorInput i)
    {
        if (_areaAxis != 1 || _areaSide != 1)
        {
            Say("hills and dips work on a floor area: drag the area on a floor (F)");
            return;
        }
        (byte[]? before, long v) = BeginEdit(true);
        bool ok = _world.Warp(AreaMin, AreaMax3, _areaG, i.Wheel * BlockWorld.Nudge * 2);
        EndEdit(before, v, true, "hill");
        if (ok) Remesh();
        else Say("a hill or dip needs an area at least 2 blocks across each way");
        Pick(i);
    }

    // a click on a warped hill (or dip) over a floor area: a hill block (BlockWorld.Hill) over the box, within a warp's reach.
    // A floor click still paints the floor only, so ramps and wedges on a floor area keep their paint.
    bool OnAreaHill()
    {
        if (!_hasArea || _dragging || !_hasSel || _areaAxis != 1 || _areaSide != 1 || Grids[_gridIndex] != _areaG) return false;
        Vector3i min = AreaMin, max = AreaMax3, c = _selCell;
        if (c.X < min.X || c.X > max.X || c.Z < min.Z || c.Z > max.Z) return false;
        if (Math.Abs(c.Y - min.Y) > WarpReach * _areaG) return false;
        return _world.Hill(c, _areaG);
    }

    // a see-through face (the window's glass) keeps its texture under an area paint, unless the paint is see-through too
    bool KeepFace(int tex)
    {
        static bool Clear(TextureLibrary.Entry? e) => e != null && (e.Blended || e.Translucent);
        return tex > 0 && Clear(_textures?.Get(tex)) && !(_paintTex > 0 && Clear(_textures?.Get(_paintTex)));
    }

    // a click with an area: its face on every cell (all: every side of every cell); hill: the warped blocks over it too
    void PaintAreaFaces(bool all, bool hill = false)
    {
        (byte[]? before, long v) = BeginEdit(false);
        bool ok = _world.PaintArea(AreaMin, AreaMax3, _areaG, all ? -1 : _areaAxis, _areaSide, _paintTex, KeepFace, hill);
        EndEdit(before, v, false, "paint the area");
        if (ok) Remesh();
        else Say("the area has no blocks to paint");
    }

    // the box, cyan, a little bigger than the cells so it shows over their faces
    void AreaLines(List<float> lines)
    {
        if (!_hasArea) return;
        var pad = new Vector3(0.03f);
        Vector3 lo = BlockWorld.ToWorld(AreaMin) - pad, hi = BlockWorld.ToWorld(AreaMax3 + new Vector3i(_areaG)) + pad;
        var col = new Vector3(0.3f, 0.9f, 1);
        Vector3 C(int c) => new(c % 2 == 0 ? lo.X : hi.X, (c >> 1) % 2 == 0 ? lo.Y : hi.Y, c >> 2 == 0 ? lo.Z : hi.Z);
        for (int c = 0; c < 8; c++)
        {
            for (int k = 0; k < 3; k++)
            {
                if ((c & (1 << k)) == 0) Line(lines, C(c), C(c | (1 << k)), col);
            }
        }
    }
}
