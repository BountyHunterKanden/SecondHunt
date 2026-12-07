using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MphRecomp.Arenas.Editor;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// Arrow-key nudge testing (the script's nudgecheck; Nudge.cs), in a scratch project of its own, logged line by line.
// The wall is magnetcheck's (the owner's 2026-11-27 one): 15 x 9 x 1.5, low corner at 1.5, 28.25, off the 2 grid.
// - a nudge from the off-grid spot moves one axis by exactly a cell (Shift: 1/8) and leaves the other two exact
// - the axis follows the camera (right / away / up); a neighbour within the magnet's reach doesn't pull it
// - Ctrl+D then a nudge: a copy at the same height and depth, a cell to the side
// - undo is exact: one step a press; a held key's repeats join the press's step
// - a Shift+click group moves together (a pad's landing spot along; a locked layer's object stays); nothing picked: no edit
public sealed partial class MapEditorScreen
{
    public List<string> NudgeCheck()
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
        string tmp = FreeProjectPath("nudgecheck");
        new MapDocument { Name = "nudgecheck", Author = _doc.Author }.Save(tmp);
        SwitchProject(tmp, "nudge check");
        _gridIndex = 3;   // 2 units, as the owner had it
        (_mirror, _dupCount, _dupGap) = (0, 0, 0);
        _multi.Clear();
        ObjectSnap = true;
        _yaw = 0.3f;   // a little off the axes: right = +X, away = -Z
        float g = SnapStep;
        string V(MapMarker m) => FormattableString.Invariant($"{m.X:0.####};{m.Y:0.####};{m.Z:0.####}");
        void Pick(MapMarker m) => (_picked, _pickedIndex) = (m, _doc.Markers.IndexOf(m));
        // undo / redo swap the markers for copies: the one in that slot now (as UpdateSelect finds the pick again)
        MapMarker At(int index) => _doc.Markers[index];

        AddShape(MapMarker.ShapeSolid, new Vector3(9, 0, 29), new Vector3(15, 9, 1.5f), 0);
        int wi = _doc.Markers.Count - 1;
        MapMarker wall = At(wi);
        (Vector3 wlo, _) = ShapeMesher.Bounds(wall);
        Ok(wlo.X == 1.5f && wlo.Z == 28.25f, FormattableString.Invariant($"the wall's low corner is off the {g:0.##} grid: {wlo.X:0.##}, {wlo.Z:0.##}"));
        (float x0, float y0, float z0) = (wall.X, wall.Y, wall.Z);
        Pick(wall);

        // Right: +X by exactly a cell, Y and Z untouched; the box corner stays off the grid
        int steps = _undo.Count;
        NudgePicked(1, 0, 0, false, false);
        Ok(wall.X == x0 + g && wall.Y == y0 && wall.Z == z0 && ShapeMesher.Bounds(wall).Min.X == 1.5f + g, $"Right: +{g} X only, still off the grid ({V(wall)})");
        Ok(_undo.Count == steps + 1 && _undo[^1].Name == "nudge an object", $"one undo step a press ({_undo.Count - steps}, \"{(_undo.Count > 0 ? _undo[^1].Name : "")}\")");
        // Up: away from the camera = -Z here; PgUp: +Y; Shift: 1/8 of a cell
        NudgePicked(0, 1, 0, false, false);
        Ok(wall.X == x0 + g && wall.Y == y0 && wall.Z == z0 - g, $"Up: away (-Z) only ({V(wall)})");
        NudgePicked(0, 0, 1, false, false);
        Ok(wall.X == x0 + g && wall.Y == y0 + g && wall.Z == z0 - g, $"PgUp: +Y only ({V(wall)})");
        NudgePicked(-1, 0, 0, true, false);
        Ok(wall.X == x0 + g - g / 8 && wall.Y == y0 + g && wall.Z == z0 - g, $"Shift+Left: -{g / 8} X only ({V(wall)})");

        // undo, step by step, lands exactly where it was
        for (int k = 0; k < 4; k++) Undo();
        wall = At(wi);
        Ok(wall.X == x0 && wall.Y == y0 && wall.Z == z0 && _undo.Count == steps, $"4 undos: exactly back ({V(wall)})");
        Redo();
        wall = At(wi);
        Ok(wall.X == x0 + g && wall.Z == z0, $"redo: the first nudge again ({V(wall)})");
        Undo();
        wall = At(wi);
        Pick(wall);

        // a held key: the press and its repeats are one step
        steps = _undo.Count;
        NudgePicked(1, 0, 0, false, false);
        for (int k = 0; k < 3; k++) NudgePicked(1, 0, 0, false, true);
        Ok(wall.X == x0 + 4 * g && wall.Z == z0 && _undo.Count == steps + 1, $"held Right (a press + 3 repeats): +{4 * g} X, one undo step ({V(wall)}, {_undo.Count - steps} step)");
        Undo();
        wall = At(wi);
        Ok(wall.X == x0 && wall.Y == y0 && wall.Z == z0, $"its undo: exactly back ({V(wall)})");
        Pick(wall);
        // a repeat after something else changed starts a step of its own
        steps = _undo.Count;
        NudgePicked(1, 0, 0, false, false);
        AddVolume(0, new Vector3(-40, 0, -40), new Vector3(2, 2, 2));   // another edit (its own undo step)
        NudgePicked(1, 0, 0, false, true);
        Ok(_undo.Count == steps + 3, $"a repeat after another edit: its own step ({_undo.Count - steps} steps for nudge, edit, nudge)");
        while (_undo.Count > steps) Undo();
        wall = At(wi);
        Ok(wall.X == x0 && wall.Z == z0, $"and back ({V(wall)})");

        // the camera turned: right is now +Z, away +X
        _yaw = MathF.PI / 2 + 0.2f;
        Pick(wall);
        NudgePicked(1, 0, 0, false, false);
        Ok(wall.X == x0 && wall.Y == y0 && wall.Z == z0 + g, $"turned to face +X: Right = +Z only ({V(wall)})");
        NudgePicked(0, 1, 0, false, false);
        Ok(wall.X == x0 + g && wall.Y == y0 && wall.Z == z0 + g, $"Up = +X only ({V(wall)})");
        Undo();
        Undo();
        wall = At(wi);
        _yaw = 0.3f;

        // the magnet doesn't pull a nudge: a solid 0.1 past where the wall's right side lands (well inside its reach)
        AddShape(MapMarker.ShapeSolid, new Vector3(16.5f + g + 0.1f + 1, 0, 29), new Vector3(2, 9, 1.5f), 0);
        MapMarker near = _doc.Markers[^1];
        Ok(MathF.Abs(ShapeMesher.Bounds(near).Min.X - (16.5f + g + 0.1f)) < 1e-4f && 0.1f < BesideReach, FormattableString.Invariant($"a neighbour {ShapeMesher.Bounds(near).Min.X - 16.5f - g:0.##} past the nudged wall's side (reach {BesideReach:0.##})"));
        Pick(wall);
        NudgePicked(1, 0, 0, false, false);
        Ok(wall.X == x0 + g && ShapeMesher.Bounds(wall).Max.X == 16.5f + g, FormattableString.Invariant($"Right beside it: exactly a cell, not pulled flush ({ShapeMesher.Bounds(wall).Max.X:0.####})"));
        Undo();
        wall = At(wi);
        _doc.Markers.RemoveAt(_doc.Markers.Count - 1);
        _markerVersion++;

        // Ctrl+D then Left: a copy at the same height and depth, one cell to the side of where Ctrl+D put it
        Pick(wall);
        int before = _doc.Markers.Count;
        DuplicatePicked();
        MapMarker? copy = _doc.Markers.Count == before + 1 ? _doc.Markers[^1] : null;
        Ok(copy != null && _picked == copy && copy.Y == wall.Y && copy.Z == wall.Z, $"Ctrl+D: the copy picked, level with the wall ({(copy == null ? "-" : V(copy))})");
        if (copy != null)
        {
            float cx = copy.X;
            NudgePicked(-1, 0, 0, false, false);
            Ok(copy.X == cx - g && copy.Y == wall.Y && copy.Z == wall.Z && wall.X == x0, $"then Left: the copy {g} to the side, same height and depth, the wall unmoved ({V(copy)})");
            // the owner's ask: Ctrl+D puts the copy flush against the wall's side; Right twice from here leaves it a clean cell
            // clear of the wall, at the wall's own height and depth (both off the grid)
            NudgePicked(1, 0, 0, false, false);
            NudgePicked(1, 0, 0, false, false);
            (Vector3 clo, Vector3 chi) = ShapeMesher.Bounds(copy);
            (Vector3 wl, Vector3 wh) = ShapeMesher.Bounds(wall);
            Ok(clo.X == wh.X + g && clo.Y == wl.Y && clo.Z == wl.Z && chi.Z == wh.Z && copy.Y == y0 && copy.Z == z0,
                FormattableString.Invariant($"Right twice more: the copy a clean {g} clear of the wall's side, same height and depth (copy {clo.X:0.##}..{chi.X:0.##}, wall ..{wh.X:0.##}; Z {clo.Z:0.##}..{chi.Z:0.##})"));
            _doc.Markers.Remove(copy);
            _markerVersion++;
        }

        // a group: the wall, a box and a jump pad move together; a locked layer's box stays
        AddShape(MapMarker.ShapeSolid, new Vector3(-10.3f, 1.7f, 5.05f), new Vector3(2, 2, 2), 0);
        MapMarker box = _doc.Markers[^1];
        AddShape(MapMarker.ShapeSolid, new Vector3(-20, 0, 5), new Vector3(2, 2, 2), 0);
        MapMarker locked = _doc.Markers[^1];
        var pad = new MapMarker { Kind = MapMarker.Pad, X = 3.3f, Y = 0, Z = -7.1f, TX = 3.3f, TY = 0, TZ = -17.1f };
        _doc.Markers.Add(pad);
        _doc.Layers ??= new();
        if (_doc.Layers.Count == 0) _doc.Layers.Add(new MapLayer { Name = "base" });
        _doc.Layers.Add(new MapLayer { Name = "locked", Locked = true });
        locked.Layer = _doc.Layers.Count - 1;
        _markerVersion++;
        Pick(wall);
        _multi.Add(box);
        _multi.Add(pad);
        _multi.Add(locked);
        (float bx, float by, float bz, float lx) = (box.X, box.Y, box.Z, locked.X);
        steps = _undo.Count;
        NudgePicked(1, 0, 0, false, false);
        NudgePicked(0, 0, -1, false, false);
        Ok(wall.X == x0 + g && wall.Y == y0 - g && box.X == bx + g && box.Y == by - g && box.Z == bz && wall.Z == z0,
            $"a group: the wall and the box each +{g} X, -{g} Y, Z exact ({V(wall)} | {V(box)})");
        Ok(pad.X == 3.3f + g && pad.TX == 3.3f + g && pad.TZ == -17.1f && pad.Z == -7.1f, $"the pad's landing spot goes along ({V(pad)} -> {pad.TX:0.##};{pad.TY:0.##};{pad.TZ:0.##})");
        Ok(locked.X == lx, "the locked layer's box stays");
        Ok(_undo.Count == steps + 2 && _undo[^1].Name == "nudge objects", $"one undo step a press for the group ({_undo.Count - steps})");
        Undo();
        Undo();
        wall = At(wi);
        MapMarker box2 = _doc.Markers.First(m => m.IsSolid && m != wall && m.X == bx);
        Ok(wall.X == x0 && wall.Y == y0 && box2.X == bx && box2.Y == by && box2.Z == bz, $"the group's undo: exactly back ({V(wall)} | {V(box2)})");

        // nothing picked: no edit
        (_picked, _pickedIndex) = (null, -1);
        _multi.Clear();
        long ver = EditVersion;
        steps = _undo.Count;
        NudgePicked(1, 0, 0, false, false);
        Ok(EditVersion == ver && _undo.Count == steps, "nothing picked: nothing moves, no undo step");

        _picked = null;
        (_gridIndex, _mirror, _dupCount, _dupGap, _yaw) = (gridWas, mirrorWas, dupWas, gapWas, yawWas);
        ObjectSnap = snapWas;
        _undo.Clear();
        _redo.Clear();
        _savedState = _state;
        SwitchProject(home, "nudge check done");
        foreach (string f in Directory.GetFiles(Path.GetDirectoryName(tmp)!, Path.GetFileNameWithoutExtension(tmp) + ".*")) File.Delete(f);
        log.Add(fails == 0 ? "nudgecheck: all ok" : $"nudgecheck: {fails} FAILED");
        Say(fails == 0 ? "nudge check: all ok" : $"nudge check: {fails} failed (see the log)", 6);
        return log;
    }
}
