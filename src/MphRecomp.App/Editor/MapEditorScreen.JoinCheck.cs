using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MphRecomp.Arenas.Editor;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// "Merge solids back" testing (the script's joincheck), in a scratch project of its own as carvecheck: picks made the way
// the owner makes them (click a row in the object list, Shift+click the others), then the panel row.
// - two same-size boxes side by side: joined at once into one 4 x 1 x 2 box, 6 faces, one undo step; undo / redo
// - a face's paint (texture) stays on the joined face on its plane
// - a wall sliced in two: joined back to the 5 x 3 x 1 wall exactly
// - a carved doorway's 3 pieces: the first press only warns (empty space 2, yellow outline, the row says press again), an
//   edit in between drops the warning, the second press fills it: the 5 x 3 x 1 wall again, one undo step
// - two boxes turned 30 degrees side by side along their own X: joined exactly
// - refusals with nothing changed and no undo step: one solid picked; a solid plus a shape that isn't a free solid
public sealed partial class MapEditorScreen
{
    public List<string> SolidJoinCheck()
    {
        var log = new List<string>();
        int fails = 0;
        void Ok(bool c, string what)
        {
            log.Add((c ? "ok   " : "FAIL ") + what);
            if (!c) fails++;
        }
        string home = _mapPath;
        (bool snapWas, int gridWas, int mirrorWas) = (ObjectSnap, _gridIndex, _mirror);
        string tmp = FreeProjectPath("joincheck");
        new MapDocument { Name = "joincheck", Author = _doc.Author }.Save(tmp);
        SwitchProject(tmp, "join check");
        _gridIndex = 2;
        _mirror = 0;
        ObjectSnap = false;   // the turned boxes sit off the grid
        _multi.Clear();
        string Key() => System.Text.Json.JsonSerializer.Serialize(_doc.Markers);
        int Solids() => SolidCount(_doc.Markers);
        double Vol(MapMarker m) => SolidMesher.Volume(SolidMesher.Polygons(m.Faces!));
        MapMarker Add(Vector3 at, Vector3 size, float yaw = 0)
        {
            AddShape(MapMarker.ShapeSolid, at, size, yaw);
            return _doc.Markers[^1];
        }
        // the owner's way: click the first one's row in the object list, Shift+click the others' rows
        void PickRows(params MapMarker[] ms)
        {
            _multi.Clear();
            _picked = null;
            OutlineClick(_doc.Markers.IndexOf(ms[0]), false);
            foreach (MapMarker m in ms.Skip(1)) OutlineClick(_doc.Markers.IndexOf(m), true);
        }
        bool Near(float a, float b) => MathF.Abs(a - b) < 1e-3f;
        string Box(MapMarker m)
        {
            (Vector3 lo, Vector3 hi) = ShapeMesher.Bounds(m);
            return $"{lo.X:0.###},{lo.Y:0.###},{lo.Z:0.###} .. {hi.X:0.###},{hi.Y:0.###},{hi.Z:0.###}";
        }
        void Clear()
        {
            _doc.Markers.RemoveAll(m => m.Kind == MapMarker.Shape);
            _markerVersion++;
            _multi.Clear();
            _picked = null;
        }

        // ---- two same-size boxes side by side: exact ----
        MapMarker a = Add(new Vector3(0, 0, -20), new Vector3(2, 1, 2)), b = Add(new Vector3(2, 0, -20), new Vector3(2, 1, 2));
        a.Faces![SolidMesher.FaceAt(a, new Vector3(-1, 0.5f, -20), -Vector3.UnitX)].Tex = 7;   // paint a's -X face
        _markerVersion++;
        PickRows(a, b);
        Ok(_picked == a && _multi.Count == 1 && _multi.Contains(b), "list click + Shift+click: both boxes picked");
        int n0 = Solids(), u0 = _undo.Count;
        string k0 = Key();
        PressShape(a, "Join the picked solids");
        MapMarker? j = _doc.Markers.FirstOrDefault(m => m.IsSolid);
        Ok(Solids() == n0 - 1 && _undo.Count == u0 + 1, $"side by side: joined at once into 1 solid, one undo step ({Solids()} solids, {_undo.Count - u0} steps)");
        Ok(j != null && j.Faces!.Count == 6 && Math.Abs(Vol(j) - 8) < 1e-3 && Box(j) == "-1,0,-21 .. 3,1,-19", $"the joined box: 6 faces, volume 8, -1,0,-21 .. 3,1,-19 ({j?.Faces!.Count} faces, {(j == null ? 0 : Vol(j)):0.###}, {(j == null ? "" : Box(j))})");
        Ok(j != null && j.Faces![SolidMesher.FaceAt(j, new Vector3(-1, 0.5f, -20), -Vector3.UnitX)].Tex == 7, "the painted face keeps its texture");
        Ok(Status.Contains("joined 2 solids") && !Status.Contains("empty"), $"the status line ({Status})");
        Undo();
        Ok(Key() == k0, "undo: the two boxes back as they were");
        Redo();
        Ok(Solids() == n0 - 1, "redo: joined again");
        Clear();

        // ---- a wall sliced in two: joined back exactly ----
        MapMarker w = Add(new Vector3(0, 0, -30), new Vector3(5, 3, 1));
        (List<SolidFace> A, List<SolidFace> B)? sp = SolidMesher.Split(w.Faces!, new Vector3d(0.7, 0, 0), new Vector3d(0.7, 1, 0), new Vector3d(0.7, 0, 1), out _);
        MapMarker w2 = w.Clone();
        (w.Faces, w2.Faces) = (sp!.Value.A, sp.Value.B);
        SolidMesher.Normalize(w);
        SolidMesher.Normalize(w2);
        _doc.Markers.Add(w2);
        _markerVersion++;
        PickRows(w, w2);
        PressShape(w, "Join the picked solids");
        MapMarker? jw = _doc.Markers.FirstOrDefault(m => m.IsSolid);
        Ok(Solids() == 1 && jw != null && jw.Faces!.Count == 6 && Math.Abs(Vol(jw) - 15) < 1e-3 && Box(jw) == "-2.5,0,-30.5 .. 2.5,3,-29.5", $"a sliced wall: joined back to the 5 x 3 x 1 wall ({Solids()} solids, {(jw == null ? "" : Box(jw))})");
        Clear();

        // ---- a carved doorway: warns first, fills on the second press ----
        MapMarker wall = Add(new Vector3(0, 0, -40), new Vector3(5, 3, 1)), door = Add(new Vector3(0, 0, -40), new Vector3(1, 2, 3));
        PickRows(door);
        PressShape(door, "Carve the solids it touches");
        _doc.Markers.Remove(door);
        _markerVersion++;
        List<MapMarker> pieces = _doc.Markers.Where(m => m.IsSolid).ToList();
        Ok(pieces.Count == 3, $"the doorway carve left 3 pieces ({pieces.Count})");
        PickRows(pieces.ToArray());
        string k1 = Key();
        int u1 = _undo.Count;
        PressShape(pieces[0], "Join the picked solids");
        Ok(Key() == k1 && _undo.Count == u1, "doorway pieces, first press: nothing changes, no undo step");
        Ok(Status.Contains("empty space") && Status.Contains(" 2 "), $"it says how much empty space it would fill (2) ({Status})");
        Ok(JoinRowValue.Contains("press again"), $"the row says press again ({JoinRowValue})");
        var lines = new List<float>();
        JoinPreviewLines(lines);
        Ok(lines.Count > 0, "the joined shape is outlined (yellow)");
        // an edit between the presses drops the warning: the next press warns again
        (byte[]? bb, long vv) = BeginEdit(false);
        pieces[0].Tex = pieces[0].Tex;
        _markerVersion++;
        EndEdit(bb, vv, false, "touch");
        string k2 = Key();
        int u2 = _undo.Count;
        PressShape(pieces[0], "Join the picked solids");
        Ok(Key() == k2 && _undo.Count == u2 && Status.Contains("empty space"), "an edit between the presses: it warns again, nothing joined");
        PressShape(pieces[0], "Join the picked solids");
        MapMarker? jd = _doc.Markers.FirstOrDefault(m => m.IsSolid);
        Ok(Solids() == 1 && _undo.Count == u2 + 1 && jd != null && Math.Abs(Vol(jd) - 15) < 1e-3 && Box(jd) == "-2.5,0,-40.5 .. 2.5,3,-39.5", $"second press: the 5 x 3 x 1 wall again, one undo step ({Solids()} solids, {(jd == null ? "" : Box(jd))})");
        Ok(Status.Contains("filling 2"), $"the status line says it filled 2 ({Status})");
        lines.Clear();
        JoinPreviewLines(lines);
        Ok(lines.Count == 0, "the yellow outline is gone after the join");
        Undo();
        Ok(Solids() == 3, $"undo: the 3 pieces back ({Solids()})");
        Clear();

        // ---- two turned boxes side by side along their own X ----
        MapMarker t1 = Add(new Vector3(0, 0, -50), new Vector3(2, 1, 2), 30);
        Vector3 along = SolidMesher.ToWorld(t1, new Vector3(2, 0, 0)) - SolidMesher.ToWorld(t1, Vector3.Zero);
        MapMarker t2 = Add(new Vector3(0, 0, -50) + along, new Vector3(2, 1, 2), 30);
        PickRows(t1, t2);
        PressShape(t1, "Join the picked solids");
        MapMarker? jt = _doc.Markers.FirstOrDefault(m => m.IsSolid);
        Ok(Solids() == 1 && jt != null && jt.Faces!.Count == 6 && Math.Abs(Vol(jt) - 8) < 1e-2 && Near(jt.SX, 4) && Near(jt.SZ, 2),
            $"turned 30 degrees, side by side: joined exactly ({Solids()} solids, {jt?.Faces!.Count} faces, volume {(jt == null ? 0 : Vol(jt)):0.###}, {jt?.SX:0.###} x {jt?.SZ:0.###}; {Status})");
        Clear();

        // ---- refusals ----
        MapMarker r1 = Add(new Vector3(0, 0, -60), new Vector3(2, 1, 2));
        AddShape(MapMarker.ShapeWedge, new Vector3(3, 0, -60), new Vector3(2, 1, 2), 0);
        MapMarker wedge = _doc.Markers[^1];
        PickRows(r1, wedge);
        string k3 = Key();
        int u3 = _undo.Count;
        JoinPicked();
        Ok(Key() == k3 && _undo.Count == u3 && Status.Contains("two or more free solids") && Status.Contains("left out"), $"a solid and a wedge shape: refused, the wedge said left out ({Status})");
        PickRows(r1);
        JoinPicked();
        Ok(Key() == k3 && _undo.Count == u3 && Status.Contains("two or more"), $"one solid: refused ({Status})");
        Clear();

        _picked = null;
        _selShape = null;
        _joinPending = null;
        _joinPreview = null;
        (_gridIndex, _mirror) = (gridWas, mirrorWas);
        ObjectSnap = snapWas;
        _undo.Clear();
        _redo.Clear();
        _savedState = _state;
        SwitchProject(home, "join check done");
        foreach (string f in Directory.GetFiles(Path.GetDirectoryName(tmp)!, Path.GetFileNameWithoutExtension(tmp) + ".*")) File.Delete(f);
        log.Add(fails == 0 ? "joincheck: all ok" : $"joincheck: {fails} FAILED");
        Say(fails == 0 ? "join check: all ok" : $"join check: {fails} failed (see the log)", 6);
        return log;
    }
}
