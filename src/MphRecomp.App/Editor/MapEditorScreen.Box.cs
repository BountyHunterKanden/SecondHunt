using System;
using System.Collections.Generic;
using MphRecomp.Arenas.Editor;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// Q1 editing: a 3D box on the area and turning / mirroring in place. Alt+wheel gives the area a depth: that many layers
// out from its face (up from a floor), or into it (wheel down past auto: the area's own cells and the ones behind them).
// The box then is exactly what Copy / Cut / Delete / Duplicate and the turns take, objects in it included, drawn green with
// its objects boxed. Depth 0 is the old auto box (CopyBox: the layers standing on the area up to the first empty one).
// Alt+R turns the box (or the aimed block) a quarter turn where it stands (Alt+Shift+R the other way), Alt+X / Alt+Z
// mirror it across X / Z; the turned blocks keep the box's middle, its objects turn with it, and the area follows.
public sealed partial class MapEditorScreen
{
    int _areaDepth;                              // 0 = auto; > 0 = layers out from the face; < 0 = layers into it

    public int AreaDepth => _areaDepth;
    public string AreaDepthText => !_hasArea ? "no area" : _areaDepth == 0 ? "auto" : _areaDepth > 0 ? $"{_areaDepth} out" : $"{-_areaDepth} in";

    // the exact box a depth gives, kept inside the world
    void DepthBox(out Vector3i min, out Vector3i max)
    {
        int g = _areaG;
        var step = Vector3i.Zero;
        step[_areaAxis] = _areaSide == 1 ? g : -g;
        Vector3i lo = AreaMin, hi = AreaMax3;
        if (_areaDepth > 0)
        {
            lo += step;
            hi += step * _areaDepth;
        }
        else hi -= step * (-_areaDepth - 1);
        min = Vector3i.ComponentMin(lo, hi);
        max = Vector3i.ComponentMax(lo, hi);
        for (int k = 0; k < 3; k++)
        {
            min[k] = Math.Clamp(min[k], 0, BlockWorld.Size - g);
            max[k] = Math.Clamp(max[k], 0, BlockWorld.Size - g);
        }
    }

    string DepthText => _areaDepth switch
    {
        0 => "auto (what stands on the area)",
        > 0 => $"{_areaDepth} layer{(_areaDepth == 1 ? "" : "s")} out from the face",
        _ => $"{-_areaDepth} layer{(_areaDepth == -1 ? "" : "s")} into the face",
    };

    void StepBoxDepth(int step)
    {
        if (!_hasArea || _dragging)
        {
            Say("the 3D box grows from an area: select one first (F, drag across a face), then Alt+wheel");
            return;
        }
        int d = Math.Clamp(_areaDepth + step, -AreaMax, AreaMax);
        if (d == _areaDepth)
        {
            Say("the box can't get any deeper");
            return;
        }
        _areaDepth = d;
        if (_areaDepth == 0)
        {
            Say("box: auto (Copy / Cut / Delete take what stands on the area)", 4);
            return;
        }
        DepthBox(out Vector3i min, out Vector3i max);
        int g = _areaG;
        Vector3i n = (max - min) / g + Vector3i.One;
        int objects = MarksIn(min, max, g, true).Count;
        Say($"box {n.X} x {n.Y} x {n.Z}: {DepthText}{ObjectsText(objects)}   Ctrl+C / Ctrl+X / Del / Alt+R take exactly it", 5);
    }

    // Alt+R / Alt+Shift+R (turns: quarter turns, + = the way Ctrl+Shift+R turns a copy), Alt+X / Alt+Z (mirror: 0 = X, 2 = Z)
    void TurnInPlace(int turns, int mirror)
    {
        if (!CopyBox(out Vector3i min, out Vector3i max, out int g)) return;
        BlockWorld.Clip clip = _world.Copy(min, max, g);
        List<MapMarker> marks = MarksIn(min, max, g, _hasArea);
        if (clip.Solid == 0 && marks.Count == 0)
        {
            Say("nothing to turn there: that box is empty");
            return;
        }
        List<ClipMark> cm = ToClipMarks(marks, min, g);
        Vector3i dims0 = clip.Dims;
        // the area's corners in the box's cells, so they turn with it
        Vector3i from = (_areaFrom - min) / g, to = (_areaTo - min) / g;
        int axis = _areaAxis, side = _areaSide;
        var steps = new List<(int[] Perm, bool[] Flip)>();
        if (mirror >= 0) steps.Add(BlockWorld.Mirror(mirror));
        for (int k = 0; k < ((turns % 4) + 4) % 4; k++) steps.Add(BlockWorld.TurnY);
        foreach ((int[] perm, bool[] flip) in steps)
        {
            Vector3i dims = clip.Dims;
            Vector3i Cell(Vector3i o)
            {
                var n = new Vector3i();
                for (int a = 0; a < 3; a++) n[perm[a]] = flip[a] ? dims[a] - 1 - o[a] : o[a];
                return n;
            }
            cm = TurnClipMarks(cm, dims, perm, flip);
            clip = BlockWorld.Transform(clip, perm, flip);
            (from, to) = (Cell(from), Cell(to));
            if (flip[axis]) side = 1 - side;
            axis = perm[axis];
        }
        // the turned box keeps the old one's middle, inside the world
        Vector3i p = min;
        for (int a = 0; a < 3; a++)
        {
            p[a] = min[a] + (int)Math.Floor((dims0[a] - clip.Dims[a]) / 2.0) * g;
            p[a] = Math.Clamp(p[a], 0, BlockWorld.Size - clip.Dims[a] * g);
        }
        (byte[]? before, long v) = BeginEdit(false);
        _world.FillArea(min, max, g, false);
        if (marks.Count > 0)
        {
            _doc.Markers.RemoveAll(marks.Contains);
            if (_picked != null && marks.Contains(_picked)) (_picked, _pickedIndex) = (null, -1);
            if (_aim != null && marks.Contains(_aim)) _aim = null;
            _markerVersion++;
        }
        _world.Paste(clip, p, g);
        (int placed, int skipped) = PlaceClipMarks(cm, p, g, 1);
        int q = ((turns % 4) + 4) % 4;
        string what = mirror >= 0 ? $"mirror {(mirror == 0 ? "X" : "Z")}" : q == 2 ? "half turn" : q == 3 ? "quarter turn back" : "quarter turn";
        EndEdit(before, v, false, what);
        if (_hasArea && !_dragging)
        {
            _areaFrom = Vector3i.ComponentMin(p + from * g, p + to * g);
            _areaTo = Vector3i.ComponentMax(p + from * g, p + to * g);
            for (int k = 0; k < 3; k++)
            {
                _areaFrom[k] = Math.Clamp(_areaFrom[k], 0, BlockWorld.Size - g);
                _areaTo[k] = Math.Clamp(_areaTo[k], 0, BlockWorld.Size - g);
            }
            (_areaAxis, _areaSide) = (axis, side);
        }
        Remesh();
        string done = mirror >= 0 ? $"mirrored across {(mirror == 0 ? "X" : "Z")}" : q == 2 ? "turned half way round" : q == 3 ? "turned a quarter turn back" : "turned a quarter turn";
        Say($"{done} in place: {clip.Dims.X} x {clip.Dims.Y} x {clip.Dims.Z} blocks{ObjectsText(placed)}{SkippedText(skipped)}   (Ctrl+Z undoes it)", 4);
    }

    // the depth box (green) and a small green box round each object in it
    void BoxLines(List<float> lines)
    {
        if (!_hasArea || _dragging || _areaDepth == 0) return;
        DepthBox(out Vector3i min, out Vector3i max);
        var col = new Vector3(0.4f, 1, 0.45f);
        var pad = new Vector3(0.06f);
        CubeLines(lines, BlockWorld.ToWorld(min) - pad, BlockWorld.ToWorld(max + new Vector3i(_areaG)) + pad, col);
        foreach (MapMarker m in MarksIn(min, max, _areaG, true))
        {
            Vector3 c = MarkerPos(m);
            CubeLines(lines, c - new Vector3(0.45f, 0.1f, 0.45f), c + new Vector3(0.45f, 0.8f, 0.45f), col);
        }
    }

    void CubeLines(List<float> lines, Vector3 lo, Vector3 hi, Vector3 col)
    {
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
