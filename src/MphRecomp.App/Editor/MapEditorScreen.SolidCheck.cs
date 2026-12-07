using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MphRecomp.Arenas.Editor;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// Brush tools B1 testing (the script's solidcheck): the editor side of free solids and Object snap, run in a scratch
// project of its own and logged line by line. It covers what the Tools test (-mmsurvey solid) can't reach:
// - Object snap on and off for one of each placed kind, a drag, a paste and Ctrl+D (on = on the grid shown, off = exact)
// - a pasted / Ctrl+D copy of a solid stays apart from the original when one is pushed or sliced
// - undo and redo of a face push and a slice, also after saving, opening another project and coming back (.shundo)
// - the Shape row: a solid's stays put, a wedge's cycles the presets only
// - the live mirror: a placed solid gets its copy; a later push or slice on one side isn't repeated
// Element and imported mesh pieces need game data and a piece chosen: logged as skipped.
public sealed partial class MapEditorScreen
{
    public List<string> SolidCheck()
    {
        var log = new List<string>();
        int fails = 0;
        void Ok(bool c, string what)
        {
            log.Add((c ? "ok   " : "FAIL ") + what);
            if (!c) fails++;
        }
        string home = _mapPath;
        (bool snapWas, int gridWas, int shapeWas, int mirrorWas) = (ObjectSnap, _gridIndex, _shapeType, _mirror);
        string tmp = FreeProjectPath("solidcheck");
        new MapDocument { Name = "solidcheck", Author = _doc.Author }.Save(tmp);
        SwitchProject(tmp, "solid check");
        _gridIndex = 2;   // 1 unit
        _mirror = 0;
        _multi.Clear();
        float g = SnapStep, y0 = 0;
        bool OnGrid(float v, int k) => MathF.Abs((v - BlockWorld.Origin[k]) / g - MathF.Round((v - BlockWorld.Origin[k]) / g)) < 1e-3f;
        bool XZOnGrid(Vector3 p) => OnGrid(p.X, 0) && OnGrid(p.Z, 2);
        string V(Vector3 p) => FormattableString.Invariant($"{p.X:0.###};{p.Y:0.###};{p.Z:0.###}");
        void Aim(Vector3 p)
        {
            (_hasSel, _hasArea, _selAxis, _selSide, _hitNormal, _hitPoint) = (true, false, 1, 1, Vector3.UnitY, p);
            _selShape = null;
            _aim = null;
        }
        Vector3 Low(MapMarker m) => ShapeMesher.Bounds(m).Min;
        string Key() => System.Text.Json.JsonSerializer.Serialize(_doc.Markers);
        string KeyOf(MapMarker m) => System.Text.Json.JsonSerializer.Serialize(m);
        MapMarker? Placed(int before) => _doc.Markers.Count > before ? _doc.Markers[^1] : null;

        // ---- Object snap: one of each kind, on and off ----
        var kinds = new (string Name, Action Put, Func<MapMarker, Vector3> Where)[]
        {
            ("start point", () => PlaceMarker(MapMarker.Spawn), MarkerPos),
            ("pickup", () => PlaceMarker(MapMarker.Item), MarkerPos),
            ("jump pad", () => { PlaceAimed(MapMarker.Pad); _aim = null; }, MarkerPos),
            ("teleporter", () => { PlaceAimed(MapMarker.Tele); _aim = null; }, MarkerPos),
            ("bot node", () => { _modeMark = Array.FindIndex(ModeMarks, x => x.Kind == MapMarker.Node); PlaceModeMark(); }, MarkerPos),
            ("light", PlaceLight, MarkerPos),
            ("volume", PlaceVolume, m => new Vector3(m.X - m.SX / 2, m.Y, m.Z - m.SZ / 2)),
            ("wedge", () => { _shapeType = 0; PlaceShape(); }, Low),
            ("free solid", () => { _shapeType = MapMarker.ShapeSolid; PlaceShape(); }, Low),
            ("decal", PlaceDecal, MarkerPos),
            ("room object", PlaceObject, MarkerPos),
        };
        for (int pass = 0; pass < 2; pass++)
        {
            ObjectSnap = pass == 0;
            string on = ObjectSnap ? "snap on" : "snap off";
            for (int k = 0; k < kinds.Length; k++)
            {
                var aim = new Vector3(-30 + k * 6 + 0.37f, y0, (pass == 0 ? -12 : 12) + 0.61f);
                Aim(aim);
                int n = _doc.Markers.Count;
                kinds[k].Put();
                if (Placed(n) is not MapMarker m)
                {
                    log.Add($"skip {kinds[k].Name} ({on}): not placed: {Status}");
                    continue;
                }
                Vector3 at = kinds[k].Where(m);
                // snap on: its spot (a box's low corner) on the grid; off: its middle exactly under the aim
                Ok(ObjectSnap ? XZOnGrid(at) : (MarkerPos(m).Xz - aim.Xz).Length < 1e-4f, $"{kinds[k].Name} placed ({on}) at {V(at)}");
            }
        }
        log.Add("skip element and imported mesh pieces (need game data and a piece chosen; they take the same Spot)");

        // ---- drag, paste and Ctrl+D of a free solid (and a start point's drag) ----
        ObjectSnap = true;
        MapMarker solid = _doc.Markers.First(m => m.IsSolid);
        MapMarker start = _doc.Markers.First(m => m.Kind == MapMarker.Spawn);
        foreach (bool snap in new[] { true, false })
        {
            ObjectSnap = snap;
            string on = snap ? "snap on" : "snap off";
            foreach (MapMarker m in new[] { solid, start })
            {
                (_picked, _pickedIndex, _grabEnd, _grabMoved) = (m, _doc.Markers.IndexOf(m), 0, true);
                var aim = new Vector3(snap ? 5.29f : 7.43f, y0, m == solid ? -24.77f : -30.13f);
                Aim(aim);
                DragPicked(new EditorInput());
                Vector3 at = m == solid ? Low(m) : MarkerPos(m);
                Ok(snap ? XZOnGrid(at) : (MarkerPos(m).Xz - aim.Xz).Length < 1e-4f, $"{ObjectName(m)} dragged ({on}) to {V(at)}");
            }
        }
        _picked = null;
        foreach (bool snap in new[] { true, false })
        {
            ObjectSnap = snap;
            string on = snap ? "snap on" : "snap off";
            _objClip = solid.Clone();
            Aim(new Vector3(snap ? 15.33f : 21.66f, y0, -24.18f));
            int n = _doc.Markers.Count;
            PasteObject();
            MapMarker? p = Placed(n);
            Ok(p != null && (snap ? XZOnGrid(Low(p)) : (MarkerPos(p).Xz - _hitPoint.Xz).Length < 1e-4f), $"solid pasted ({on}) at {(p == null ? "-" : V(Low(p)))}");
            if (p == null) continue;
            string was = KeyOf(solid);
            Vector3 top = MarkerPos(p) + new Vector3(0, p.SY, 0);
            SolidWheel(p, top, Vector3.UnitY, 1);
            Ok(KeyOf(solid) == was && p.SY > solid.SY - 1e-4f && KeyOf(p) != was, $"the pasted copy's top pushed ({p.SY:0.##} tall), the original unchanged ({solid.SY:0.##})");
        }
        _objClip = null;
        foreach (bool snap in new[] { true, false })
        {
            ObjectSnap = snap;
            string on = snap ? "snap on" : "snap off";
            _yaw = 0.3f;   // off the axes: snap on runs the row along X
            (_picked, _pickedIndex, _dupCount) = (solid, _doc.Markers.IndexOf(solid), 0);
            int n = _doc.Markers.Count;
            DuplicatePicked();
            MapMarker? d = Placed(n);
            // snap on (owner 2026-11-27, Magnet.cs): the copy flush against the original along X, in line with it, wherever the original is
            Ok(d != null && (snap ? MathF.Abs(Low(d).X - ShapeMesher.Bounds(solid).Max.X) < 1e-4f && MathF.Abs(Low(d).Z - Low(solid).Z) < 1e-4f
                : !XZOnGrid(Low(d)) || !XZOnGrid(Low(solid))), $"solid Ctrl+D ({on}) at {(d == null ? "-" : V(Low(d)))}");
            if (d == null) continue;
            string was = KeyOf(solid);
            (_picked, _pickedIndex) = (d, _doc.Markers.IndexOf(d));
            Vector3 mid = MarkerPos(d) + new Vector3(0, d.SY / 2, 0);
            int before = _doc.Markers.Count;
            SliceAt((mid, mid + Vector3.UnitZ, mid + Vector3.UnitX));
            Ok(_doc.Markers.Count == before + 1 && KeyOf(solid) == was, $"the Ctrl+D copy sliced level ({_doc.Markers.Count - before} new piece), the original unchanged");
        }
        _picked = null;
        ObjectSnap = true;

        // ---- undo / redo of a push and a slice, then after save, another project and back (.shundo) ----
        Aim(new Vector3(-20.5f, y0, 30.5f));
        _shapeType = MapMarker.ShapeSolid;
        PlaceShape();
        MapMarker u = _doc.Markers[^1];
        string k0 = Key();
        SolidWheel(u, MarkerPos(u) + new Vector3(0, u.SY, 0), Vector3.UnitY, 1);
        string k1 = Key();
        Ok(k1 != k0, "a face pushed");
        u = _doc.Markers[^1];
        (_picked, _pickedIndex) = (u, _doc.Markers.IndexOf(u));
        Vector3 c = MarkerPos(u) + new Vector3(0, u.SY / 2, 0);
        SliceAt((c, c + Vector3.UnitY, c + new Vector3(1, 0, 1)));   // upright, at 45 degrees
        string k2 = Key();
        Ok(k2 != k1, "the pushed solid sliced at 45 degrees");
        Undo(); Ok(Key() == k1, "undo: the slice gone");
        Undo(); Ok(Key() == k0, "undo: the push gone");
        Redo(); Ok(Key() == k1, "redo: the push back");
        Redo(); Ok(Key() == k2, "redo: the slice back");
        Save();
        SwitchProject(home, "solid check: away");
        SwitchProject(tmp, "solid check: back");
        Ok(Key() == k2, "reopened: the sliced solid as saved");
        Undo(); Ok(Key() == k1, "reopened, undo: the slice gone");
        Undo(); Ok(Key() == k0, "reopened, undo: the push gone");
        Redo(); Redo(); Ok(Key() == k2, "reopened, redo twice: both back");

        // ---- the Shape row ----
        MapMarker sol = _doc.Markers.First(m => m.IsSolid);
        string sk = KeyOf(sol);
        StepShape(sol, "Shape", 1);
        StepShape(sol, "Shape", -1);
        Ok(KeyOf(sol) == sk, "a free solid's Shape row doesn't cycle");
        MapMarker wedge = _doc.Markers.First(m => m.Kind == MapMarker.Shape && !m.IsSolid);
        var seen = new HashSet<int>();
        for (int k = 0; k < 9; k++)
        {
            StepShape(wedge, "Shape", k < 5 ? 1 : -1);
            seen.Add(wedge.ItemType);
        }
        Ok(!seen.Contains(MapMarker.ShapeSolid) && seen.Count == MapMarker.ShapePresets, $"a wedge's Shape row cycles the presets only ({string.Join(",", seen.OrderBy(x => x))})");

        // ---- the live mirror ----
        ChooseMirror(1);   // across X, round 0, 0
        Aim(new Vector3(9.4f, y0, 40.3f));
        int m0 = _doc.Markers.Count(m => m.IsSolid);
        PlaceShape();
        List<MapMarker> pair = _doc.Markers.Where(m => m.IsSolid).Skip(m0).ToList();
        Ok(pair.Count == 2 && pair.Count(m => m.X < 0) == 1, $"mirror on: a placed solid gets its copy ({pair.Count} placed)");
        if (pair.Count == 2)
        {
            (MapMarker a, MapMarker b) = (pair[0], pair[1]);
            Ok(MathF.Abs(a.X + b.X) < 1e-3f && MathF.Abs(a.Z - b.Z) < 1e-3f, $"the copy across X ({a.X:0.##} / {b.X:0.##})");
            string bk = KeyOf(b);
            int all = _doc.Markers.Count;
            SolidWheel(a, MarkerPos(a) + new Vector3(0, a.SY, 0), Vector3.UnitY, 1);
            Ok(KeyOf(b) == bk && _doc.Markers.Count == all, "mirror on: a push on one side isn't repeated");
            (_picked, _pickedIndex) = (a, _doc.Markers.IndexOf(a));
            Vector3 am = MarkerPos(a) + new Vector3(0, a.SY / 2, 0);
            SliceAt((am, am + Vector3.UnitZ, am + Vector3.UnitX));
            Ok(KeyOf(b) == bk && _doc.Markers.Count == all + 1, $"mirror on: a slice on one side isn't repeated ({_doc.Markers.Count - all} new piece)");
        }
        ChooseMirror(0);

        // back to the owner's project as it was; the scratch project (and its undo file) deleted
        _picked = null;
        (_gridIndex, _shapeType, _mirror) = (gridWas, shapeWas, mirrorWas);
        ObjectSnap = snapWas;
        _undo.Clear();
        _redo.Clear();
        _savedState = _state;
        SwitchProject(home, "solid check done");
        foreach (string f in Directory.GetFiles(Path.GetDirectoryName(tmp)!, Path.GetFileNameWithoutExtension(tmp) + ".*")) File.Delete(f);
        log.Add(fails == 0 ? "solidcheck: all ok" : $"solidcheck: {fails} FAILED");
        Say(fails == 0 ? "solid check: all ok" : $"solid check: {fails} failed (see the log)", 6);
        return log;
    }
}
