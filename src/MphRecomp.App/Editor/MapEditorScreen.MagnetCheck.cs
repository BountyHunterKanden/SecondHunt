using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MphRecomp.Arenas.Editor;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// Neighbour magnet testing (the script's magnetcheck; Magnet.cs), in a scratch project of its own, logged line by line.
// The wall is the owner's from 2026-11-27: 15 x 9 x 1.5 with its low corner at 1.5, 28.25, off the 2 grid.
// - a paste / drag aimed within reach of it lands flush against it and level with its end; out of reach: on the grid
// - one axis flush, the other on the grid
// - Ctrl+D: each copy flush against the one before, at the original's own offset
// - Object snap off: exactly under the aim; a hidden layer's wall pulls nothing; the others picked in a drag pull nothing
public sealed partial class MapEditorScreen
{
    public List<string> MagnetCheck()
    {
        var log = new List<string>();
        int fails = 0;
        void Ok(bool c, string what)
        {
            log.Add((c ? "ok   " : "FAIL ") + what);
            if (!c) fails++;
        }
        string home = _mapPath;
        (bool snapWas, int gridWas, int mirrorWas, int dupWas, int gapWas, float yawWas) = (ObjectSnap, _gridIndex, _mirror, _dupCount, _dupGap, _yaw);
        string tmp = FreeProjectPath("magnetcheck");
        new MapDocument { Name = "magnetcheck", Author = _doc.Author }.Save(tmp);
        SwitchProject(tmp, "magnet check");
        _gridIndex = 3;   // 2 units, as the owner had it
        (_mirror, _dupCount, _dupGap) = (0, 0, 0);
        _multi.Clear();
        ObjectSnap = true;
        float g = SnapStep;
        bool OnGrid(float v, int k) => MathF.Abs((v - BlockWorld.Origin[k]) / g - MathF.Round((v - BlockWorld.Origin[k]) / g)) < 1e-4f;
        bool Same(float a, float b) => MathF.Abs(a - b) < 1e-5f;
        string V(Vector3 p) => FormattableString.Invariant($"{p.X:0.####};{p.Y:0.####};{p.Z:0.####}");
        (Vector3 Lo, Vector3 Hi) Box(MapMarker m) => ShapeMesher.Bounds(m);
        void Aim(Vector3 p)
        {
            (_hasSel, _hasArea, _selAxis, _selSide, _hitNormal, _hitPoint) = (true, false, 1, 1, Vector3.UnitY, p);
            _selShape = null;
            _aim = null;
        }
        MapMarker? Paste(MapMarker src, Vector3 aim)
        {
            _objClip = src.Clone();
            Aim(aim);
            int n = _doc.Markers.Count;
            PasteObject();
            return _doc.Markers.Count > n ? _doc.Markers[^1] : null;
        }
        void Drag(MapMarker m, Vector3 aim)
        {
            (_picked, _pickedIndex, _grabEnd, _grabMoved) = (m, _doc.Markers.IndexOf(m), 0, true);
            Aim(aim);
            DragPicked(new EditorInput());
        }

        AddShape(MapMarker.ShapeSolid, new Vector3(9, 0, 29), new Vector3(15, 9, 1.5f), 0);
        MapMarker wall = _doc.Markers[^1];
        (Vector3 wlo, Vector3 whi) = Box(wall);
        Ok(Same(wlo.X, 1.5f) && Same(wlo.Z, 28.25f) && Same(whi.Z, 29.75f) && !OnGrid(wlo.X, 0) && !OnGrid(wlo.Z, 2), $"the wall is off the {g:0.##} grid: {V(wlo)} .. {V(whi)}");

        // paste, aimed half a unit short of touching and 0.3 along: flush against the wall's near side, level with its end
        MapMarker? p = Paste(wall, new Vector3(9.3f, 0, 27f));
        Ok(p != null && Same(Box(p).Hi.Z, wlo.Z) && Same(Box(p).Lo.X, wlo.X) && _besideAxes == 2, $"pasted beside the wall: flush and level ({(p == null ? "-" : V(Box(p).Lo) + " .. " + V(Box(p).Hi))})");
        if (p != null) _doc.Markers.Remove(p);

        // the far side too
        p = Paste(wall, new Vector3(8.6f, 0, 30.9f));
        Ok(p != null && Same(Box(p).Lo.Z, whi.Z) && Same(Box(p).Lo.X, wlo.X), $"pasted on the wall's far side: flush and level ({(p == null ? "-" : V(Box(p).Lo))})");
        if (p != null) _doc.Markers.Remove(p);

        // end to end along the wall: its low X side against the wall's high X side, the same Z
        p = Paste(wall, new Vector3(24.4f, 0, 28.6f));
        Ok(p != null && Same(Box(p).Lo.X, whi.X) && Same(Box(p).Lo.Z, wlo.Z), $"pasted end to end: flush and in line ({(p == null ? "-" : V(Box(p).Lo))})");
        if (p != null) _doc.Markers.Remove(p);

        // flush along Z, but too far along X to be level with the end: X on the grid
        p = Paste(wall, new Vector3(12.9f, 0, 27f));
        Ok(p != null && Same(Box(p).Hi.Z, wlo.Z) && OnGrid(Box(p).Lo.X, 0) && _besideAxes == 1, $"pasted flush but 3.9 along: flush on Z, X on the grid ({(p == null ? "-" : V(Box(p).Lo))})");
        if (p != null) _doc.Markers.Remove(p);

        // out of reach: the grid, as before
        p = Paste(wall, new Vector3(9.3f, 0, 20.3f));
        Ok(p != null && OnGrid(Box(p).Lo.X, 0) && OnGrid(Box(p).Lo.Z, 2) && _besideAxes == 0, $"pasted well away: on the grid ({(p == null ? "-" : V(Box(p).Lo))})");

        // drag that far copy up against the wall
        if (p != null)
        {
            Drag(p, new Vector3(9.2f, 0, 27.1f));
            Ok(Same(Box(p).Hi.Z, wlo.Z) && Same(Box(p).Lo.X, wlo.X), $"dragged beside the wall: flush and level ({V(Box(p).Lo)})");
            // a Shift+click group: the others move along and pull nothing
            Drag(p, new Vector3(9.3f, 0, 20.3f));
            _multi.Add(wall);
            Drag(p, new Vector3(13.2f, 0, 25.1f));   // by itself this would land flush against the wall
            Ok(OnGrid(Box(p).Lo.X, 0) && OnGrid(Box(p).Lo.Z, 2) && Box(p).Lo.Z > 23 && Same(Box(wall).Lo.Z - Box(p).Hi.Z, 28.25f - 21.5f)
                && Same(Box(wall).Lo.X - Box(p).Lo.X, -0.5f), $"dragged with the wall also picked: the pair keeps its gap, on the grid ({V(Box(p).Lo)}, wall {V(Box(wall).Lo)})");
            _multi.Clear();
            Vector3 back = new Vector3(9, 0, 29) - MarkerPos(wall);
            (wall.X, wall.Y, wall.Z) = (wall.X + back.X, wall.Y + back.Y, wall.Z + back.Z);
            _markerVersion++;
            _doc.Markers.Remove(p);
        }

        // a hidden layer's wall pulls nothing
        _doc.Layers ??= new();
        if (_doc.Layers.Count == 0) _doc.Layers.Add(new MapLayer { Name = "base" });
        _doc.Layers.Add(new MapLayer { Name = "hidden", Hidden = true });
        int layerWas = wall.Layer;
        wall.Layer = _doc.Layers.Count - 1;
        bool hidden = !Shown(wall);
        p = Paste(wall, new Vector3(9.3f, 0, 27f));
        if (p != null) p.Layer = layerWas;
        Ok(hidden && p != null && OnGrid(Box(p).Lo.X, 0) && OnGrid(Box(p).Lo.Z, 2), $"the wall on a hidden layer pulls nothing ({(p == null ? "-" : V(Box(p).Lo))})");
        wall.Layer = layerWas;
        if (p != null) _doc.Markers.Remove(p);

        // Object snap off: exactly under the aim
        ObjectSnap = false;
        p = Paste(wall, new Vector3(9.3f, 0, 27f));
        Ok(p != null && (MarkerPos(p).Xz - new Vector2(9.3f, 27f)).Length < 1e-4f, $"Object snap off: exactly under the aim ({(p == null ? "-" : V(MarkerPos(p)))})");
        if (p != null) _doc.Markers.Remove(p);
        ObjectSnap = true;

        // Ctrl+D: a row of three, each flush against the one before, in line with the off-grid original
        _yaw = 0.3f;   // looking a little off the axes: the row runs along +X
        (_picked, _pickedIndex, _dupCount) = (wall, _doc.Markers.IndexOf(wall), Array.IndexOf(DupCounts, 3));
        int before = _doc.Markers.Count;
        if (_dupCount < 0) Ok(false, "no Duplicate copies setting of 3");
        else
        {
            DuplicatePicked();
            List<MapMarker> row = _doc.Markers.Skip(before).ToList();
            bool flush = row.Count == 3;
            float edge = whi.X;
            foreach (MapMarker c in row)
            {
                flush &= MathF.Abs(Box(c).Lo.X - edge) < 1e-4f && Same(Box(c).Lo.Z, wlo.Z);
                edge = Box(c).Hi.X;
            }
            Ok(flush, $"Ctrl+D x3: each copy flush against the one before, in line ({string.Join(" | ", row.Select(c => V(Box(c).Lo)))})");
        }

        // the cost of one drag frame's snap with 500 solids in the map, magnet on vs the grid alone
        for (int k = _doc.Markers.Count(m => m.IsSolid); k < 500; k++) AddShape(MapMarker.ShapeSolid, new Vector3(-60 + k % 40 * 3, 0, -60 + k / 40 * 3), new Vector3(2, 2, 2), 0);
        var probe = new Vector3(9.3f, 0, 27f);
        (Vector3 plo, _) = Box(wall);
        Vector3 poff = plo - MarkerPos(wall);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        for (int k = 0; k < 2000; k++) SnapShape(wall, probe, 1);
        double on = sw.Elapsed.TotalMilliseconds / 2000;
        sw.Restart();
        for (int k = 0; k < 2000; k++) _ = SnapSpot(probe + poff, 1) - poff;
        double off = sw.Elapsed.TotalMilliseconds / 2000;
        log.Add(FormattableString.Invariant($"perf: one snap with {_doc.Markers.Count(m => m.Kind == MapMarker.Shape)} shapes: magnet {on:0.0000} ms, grid alone {off:0.0000} ms"));

        _picked = null;
        _objClip = null;
        (_gridIndex, _mirror, _dupCount, _dupGap, _yaw) = (gridWas, mirrorWas, dupWas, gapWas, yawWas);
        ObjectSnap = snapWas;
        _undo.Clear();
        _redo.Clear();
        _savedState = _state;
        SwitchProject(home, "magnet check done");
        foreach (string f in Directory.GetFiles(Path.GetDirectoryName(tmp)!, Path.GetFileNameWithoutExtension(tmp) + ".*")) File.Delete(f);
        log.Add(fails == 0 ? "magnetcheck: all ok" : $"magnetcheck: {fails} FAILED");
        Say(fails == 0 ? "magnet check: all ok" : $"magnet check: {fails} failed (see the log)", 6);
        return log;
    }
}
