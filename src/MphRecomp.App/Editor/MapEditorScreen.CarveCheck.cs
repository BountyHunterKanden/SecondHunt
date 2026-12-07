using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MphRecomp.Arenas.Editor;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// Brush tools B3 testing (the script's carvecheck): the editor side of carving, run in a scratch project of its own and
// logged line by line (the Core side is -mmsurvey solid). Owner GO 2026-11-27 [8a1962b7]:
// - the tool (aimed cutter) and the panel row (picked cutter, also one sitting wholly inside a wall)
// - the cutter stays, picked; carving again with it still picked cuts what it overlaps, not "the picked ones"
// - Shift+click picks with the tool: only those are cut; a hidden or locked layer's solid isn't cut
// - all or nothing: one target that can't be carved changes nothing (no undo step, not unsaved) and is named (yellow)
// - a solid wholly inside the cutter is removed and counted; blocks / shapes only: said so; past SolidMax: refused
// - only the solid inside the cutter (object list: the cutter, Shift+click the solid inside, the panel row); a solid
//   thinner than 0.25 keeps its size on the panel's smaller step (review [c5ab3209] 11-27)
// - the pieces sit where the target was (world shape, volume); one undo step; undo / redo; save, away and back
// - the live mirror doesn't repeat a carve; the preview's plan is worked out once per edit (the cache), timed at 100 / 512
public sealed partial class MapEditorScreen
{
    public List<string> SolidCarveCheck()
    {
        var log = new List<string>();
        int fails = 0;
        void Ok(bool c, string what)
        {
            log.Add((c ? "ok   " : "FAIL ") + what);
            if (!c) fails++;
        }
        string home = _mapPath;
        (bool snapWas, int gridWas, int mirrorWas, string toolWas) = (ObjectSnap, _gridIndex, _mirror, ClickTool);
        string tmp = FreeProjectPath("carvecheck");
        new MapDocument { Name = "carvecheck", Author = _doc.Author }.Save(tmp);
        SwitchProject(tmp, "carve check");
        _gridIndex = 2;
        _mirror = 0;
        _multi.Clear();
        string Key() => System.Text.Json.JsonSerializer.Serialize(_doc.Markers);
        int Solids() => SolidCount(_doc.Markers);
        double Vol(MapMarker m) => SolidMesher.Volume(SolidMesher.Polygons(m.Faces!));
        MapMarker Add(Vector3 at, Vector3 size, float yaw = 0)
        {
            AddShape(MapMarker.ShapeSolid, at, size, yaw);
            return _doc.Markers[^1];
        }
        void Move(MapMarker m, Vector3 by)
        {
            (byte[]? b, long v) = BeginEdit(false);
            (m.X, m.Y, m.Z) = (m.X + by.X, m.Y + by.Y, m.Z + by.Z);
            _markerVersion++;
            EndEdit(b, v, false, "move a shape");
        }
        // the tool's click on an aimed solid (shift: pick it to be cut)
        void Click(MapMarker aimed, bool shift = false)
        {
            ClickTool = "carve with a solid (click)";
            _selShape = aimed;
            UpdateCarve(new EditorInput { CarveClick = true, Shift = shift });
        }
        void Pick(MapMarker m)
        {
            _multi.Clear();
            (_picked, _pickedIndex) = (m, _doc.Markers.IndexOf(m));
        }
        // every solid but the cutter inside the box, none of them overlapping the cutter or each other, volume as given
        string Sound(MapMarker cutter, Vector3 lo, Vector3 hi, double vol)
        {
            List<MapMarker> ps = _doc.Markers.Where(m => m.IsSolid && m != cutter && SolidCarve.BoxesMeet(m, BoxMarker(lo, hi))).ToList();
            foreach (MapMarker p in ps)
            {
                (Vector3 a, Vector3 b) = ShapeMesher.Bounds(p);
                if (a.X < lo.X - 1e-3f || a.Y < lo.Y - 1e-3f || a.Z < lo.Z - 1e-3f || b.X > hi.X + 1e-3f || b.Y > hi.Y + 1e-3f || b.Z > hi.Z + 1e-3f)
                    return $"{ObjectName(p)} is out of place ({a} .. {b})";
                if (SolidCarve.Overlap(p.Faces!, SolidCarve.CutterIn(cutter, p)) != null) return $"{ObjectName(p)} still overlaps the cutter";
                foreach (MapMarker q in ps)
                {
                    if (q != p && SolidCarve.Overlap(p.Faces!, SolidCarve.CutterIn(q, p)) != null) return $"{ObjectName(p)} overlaps {ObjectName(q)}";
                }
            }
            double sum = ps.Sum(Vol);
            return Math.Abs(sum - vol) < 1e-3 ? "" : $"volume {sum:0.###}, not {vol:0.###}";
        }

        // ---- the tool: a doorway through a wall ----
        MapMarker wall = Add(new Vector3(0, 0, 0), new Vector3(8, 4, 1));           // x -4..4, y 0..4, z -0.5..0.5
        MapMarker door = Add(new Vector3(0, 0, 0), new Vector3(2, 3, 3));           // x -1..1, y 0..3, through it
        if (!wall.IsSolid || !door.IsSolid)
        {
            log.Add("FAIL no free solids placed: " + Status);
            return log;
        }
        Vector3 wlo = new(-4, 0, -0.5f), whi = new(4, 4, 0.5f);
        ClickTool = "carve with a solid (click)";
        _selShape = door;
        CarvePlan? pv = CarvePreviewPlan();
        int plans0 = CarvePlans;
        for (int f = 0; f < 10; f++) _ = CarvePreviewPlan();
        Ok(pv != null && CarveOk(pv) && pv.Pieces == 3 && pv.Gone.Count > 0, $"the preview: 3 pieces, the part that goes outlined ({pv?.Pieces}, {pv?.Gone.Count} lines)");
        Ok(CarvePlans == plans0, $"the preview's plan is kept from frame to frame ({CarvePlans - plans0} more in 10 frames)");
        Ok(CarveHint.Contains("3 pieces"), $"the hint says so ({CarveHint})");
        string before = Key();
        int u0 = _undo.Count;
        Click(door);
        Ok(Solids() == 4, $"a click carves the wall into 3 pieces, the cutter stays ({Solids()} solids)");
        Ok(_undo.Count == u0 + 1, $"one undo step ({_undo.Count - u0})");
        Ok(_picked == door && _multi.Count == 0, "the cutter stays picked, alone");
        Ok(Status.Contains("3 pieces"), $"the status line counts them ({Status})");
        string s1 = Sound(door, wlo, whi, 32 - 6);
        Ok(s1 == "", $"the pieces sit where the wall was, add up to it less the doorway, none overlaps {(s1 == "" ? "" : "(" + s1 + ")")}");
        Ok(CarvePreviewPlan() is CarvePlan again && !CarveOk(again), $"aimed again: nothing more to carve ({CarvePreviewPlan()?.Why})");
        string k1 = Key();

        // ---- carving again with the cutter still picked ----
        Move(door, new Vector3(2.5f, 0, 0));   // x 1.5..3.5: into the right-hand side piece
        Ok(_picked == door, "moved, the cutter is still picked");
        Click(door);
        Ok(Solids() == 6, $"carved again with the cutter still picked: the side it overlaps cut into 3 ({Solids()} solids)");
        string s2 = Sound(door, wlo, whi, 32 - 6 - 6);
        Ok(s2 == "", $"the second carve's pieces sound {(s2 == "" ? "" : "(" + s2 + ")")}");
        Undo();
        Undo();
        Ok(Key() == k1, "undo, undo: back to the first carve");
        Undo();
        Ok(Key() == before, "undo: the wall whole again");
        Redo();
        Ok(Key() == k1, "redo: carved again");
        door = _doc.Markers.First(m => m.IsSolid && Math.Abs(m.SZ - 3) < 1e-3f);   // undo / redo swap in copies

        // ---- Shift+click picks: only those are cut ----
        MapMarker b1 = Add(new Vector3(20, 0, 0), new Vector3(4, 3, 1));
        MapMarker b2 = Add(new Vector3(20, 0, 3), new Vector3(4, 3, 1));
        MapMarker bar = Add(new Vector3(20, 1, 1.5f), new Vector3(1, 1, 6));   // through both
        _picked = null;
        _multi.Clear();
        Click(b1, shift: true);
        Ok(_picked == b1, "Shift+click with the tool picks a solid to be cut");
        string kb2 = System.Text.Json.JsonSerializer.Serialize(b2);
        Click(bar);
        Ok(System.Text.Json.JsonSerializer.Serialize(b2) == kb2 && _doc.Markers.Contains(b2), "only the picked solid is cut; the other one it goes through is left");
        Ok(Status.Contains("1 solid into 4"), $"the picked one cut into 4 ({Status})");
        Ok(_picked == bar && _multi.Count == 0, "the cutter picked after, the picks let go");
        Click(b2, shift: true);
        Ok(_picked == b2 && _multi.Count == 0, "Shift+click after a carve starts a fresh pick (the old cutter, still picked, isn't kept as a target)");
        Pick(bar);
        _carveShiftPick = null;
        // a locked layer's solid isn't cut
        _doc.Layers = new List<MapLayer> { new() { Name = "Main" }, new() { Name = "locked", Locked = true } };
        b2.Layer = 1;
        string kl = Key();
        Click(bar);
        Ok(Key() == kl && Status.Contains("refused"), $"a solid on a locked layer isn't cut ({Status})");
        b2.Layer = 0;
        _doc.Layers = null;

        // ---- all or nothing ----
        MapMarker c1 = Add(new Vector3(-20, 0, 0), new Vector3(4, 3, 1));
        MapMarker c2 = Add(new Vector3(-20, 0, 3), new Vector3(4, 3, 1));        // z 2.5..3.5
        MapMarker stub = Add(new Vector3(-20, 1, 1.24f), new Vector3(1, 1, 4.48f));   // z -1..3.48: through c1, stops 0.02 short of c2's back
        string ka = Key();
        int ua = _undo.Count;
        long sa = _state;
        Click(stub);
        Ok(_picked == bar, "(the last cutter is still picked: a lone plain pick, not a target pick)");
        Ok(Key() == ka && _undo.Count == ua && _state == sa, "one target can't be carved (it would leave a 0.02 skin): nothing changes, no undo step, not unsaved");
        Ok(Status.Contains("refused") && Status.Contains(ObjectName(c2)) && Status.Contains("yellow"), $"the status line names the solid that blocks it ({Status})");
        _selShape = stub;
        _carvePlan = null;
        Ok(CarvePreviewPlan()?.Blocker == c2, "the preview marks it (yellow)");

        // ---- a cutter wholly inside a solid: the panel row ----
        MapMarker big = Add(new Vector3(0, 0, 20), new Vector3(6, 6, 6));
        MapMarker seed = Add(new Vector3(0, 2.5f, 20), new Vector3(1, 1, 1));
        Pick(seed);
        PressShape(seed, "Carve the solids it touches");
        Ok(Status.Contains("1 solid into 6"), $"the panel row with a cutter inside a solid: a hollow in 6 pieces ({Status})");
        string s3 = Sound(seed, new Vector3(-3, 0, 17), new Vector3(3, 6, 23), 216 - 1);
        Ok(s3 == "", $"the hollow's pieces sound {(s3 == "" ? "" : "(" + s3 + ")")}");

        // ---- a solid wholly inside the cutter goes ----
        MapMarker small = Add(new Vector3(0, 1, -20), new Vector3(1, 1, 1));
        MapMarker eater = Add(new Vector3(0, 0, -20), new Vector3(3, 3, 3));
        int n0 = Solids();
        Click(eater);
        Ok(!_doc.Markers.Contains(small) && Solids() == n0 - 1 && Status.Contains("removed 1 solid inside the cutter"), $"a solid inside the cutter is removed and counted ({Status})");
        // only the solid inside the cutter (owner 11-27 asked if there's a way): the cutter picked in the object list, the
        // cube inside it Shift+clicked there, then the panel row: the cube goes, the wall the cutter goes through stays whole
        MapMarker wall2 = Add(new Vector3(12, 0, -32), new Vector3(5, 3, 1));
        MapMarker eater2 = Add(new Vector3(12, 0, -32), new Vector3(3, 2, 4));
        MapMarker cube2 = Add(new Vector3(12, 0.5f, -30.75f), new Vector3(0.5f, 0.5f, 0.5f));
        string kw2 = System.Text.Json.JsonSerializer.Serialize(wall2);
        int n2 = Solids();
        OutlineClick(_doc.Markers.IndexOf(eater2), false);
        OutlineClick(_doc.Markers.IndexOf(cube2), true);
        Ok(_picked == eater2 && _multi.Count == 1 && _multi.Contains(cube2), "the object list: the cutter picked, the cube inside it Shift+picked");
        PressShape(eater2, "Carve the solids it touches");
        Ok(!_doc.Markers.Contains(cube2) && _doc.Markers.Contains(wall2) && System.Text.Json.JsonSerializer.Serialize(wall2) == kw2
            && Solids() == n2 - 1 && Status.Contains("removed 1 solid inside the cutter"),
            $"only the Shift-picked cube inside the cutter goes; the wall it goes through is left whole ({Status})");
        // a solid thinner than the panel's smallest step (MinThick 0.05 since 11-27): the panel's "smaller" keeps it, "bigger" grows it
        MapMarker thin = Add(new Vector3(20, 0, -32), new Vector3(3, 2, 0.1f));
        StepShape(thin, "Depth (Z)", -1);
        Ok(MathF.Abs(thin.SZ - 0.1f) < 1e-4f && Status.Contains("smallest step"), $"a 0.1 thick solid: the panel's smaller step leaves it 0.1 (not 0.25) ({thin.SZ:0.###}, {Status})");
        StepShape(thin, "Depth (Z)", 1);
        Ok(MathF.Abs(thin.SZ - 0.25f) < 1e-4f, $"and its bigger step makes it 0.25 ({thin.SZ:0.###})");
        _doc.Markers.Remove(thin);
        _markerVersion++;

        // ---- blocks (B4 cuts them: the full checks are blockcarvecheck) and shapes only ----
        _world.SetSolid(new Vector3i(336, 128, 336), 4, true);   // a 1-unit block at (20, 0, 20)
        _markerVersion++;
        MapMarker onBlock = Add(new Vector3(20.5f, 0, 20.5f), new Vector3(1, 1, 1));
        Click(onBlock);
        Ok(!_world.LeafAt(new Vector3i(337, 129, 337)).Leaf.Solid && Status.Contains("all still blocks"),
            $"over a block only, on the grid: the block emptied, no free solids made (B4) ({Status})");
        AddShape(MapMarker.ShapeWedge, new Vector3(-20, 0, 20), new Vector3(2, 2, 2), 0);
        MapMarker onWedge = Add(new Vector3(-20, 0, 20), new Vector3(1, 1, 1));
        Click(onWedge);
        Ok(Status.Contains("make it a free solid first"), $"over a shape only: make it a free solid first ({Status})");

        // ---- the live mirror doesn't repeat a carve ----
        Add(new Vector3(40, 0, 0), new Vector3(4, 3, 1));
        MapMarker md = Add(new Vector3(40, 0, 0), new Vector3(1, 2, 3));
        _mirror = 1;
        int m0 = Solids();
        Click(md);
        _mirror = 0;
        Ok(Solids() == m0 + 2, $"with the mirror on: the carve adds its own pieces only, no mirrored copies ({Solids() - m0} more)");

        // ---- through save, another project and back ----
        string k2 = Key();
        Save();
        SwitchProject(home, "carve check: away");
        SwitchProject(tmp, "carve check: back");
        Ok(Key() == k2, "reopened: the carved solids as saved");
        Undo();
        Ok(Key() != k2 && Solids() == m0, "reopened, undo: the last carve gone");
        Redo();
        Ok(Key() == k2, "reopened, redo: back");

        // ---- the cap and the preview's cost at 100 and 512 solids ----
        foreach (int want in new[] { 98, SolidMax - 2 })   // with the wall and its cutter: 100 and 512
        {
            while (Solids() < want)
            {
                int k = Solids();
                MapMarker f = SolidAt(new Vector3(-60 + (k % 40) * 3, 10 + (k / 40) * 3, 60), new Vector3(1, 1, 1));
                _doc.Markers.Add(f);
            }
            _markerVersion++;
            MapMarker cw = Add(new Vector3(0, 0, 50), new Vector3(8, 4, 1));
            MapMarker cd = Add(new Vector3(0, 0, 50), new Vector3(2, 3, 3));
            _selShape = cd;
            log.Add("     " + CarvePerf());
            if (want > 100)
            {
                string kc = Key();
                Click(cd);
                Ok(Key() == kc && Status.Contains($"more than {SolidMax}"), $"at {Solids()} solids a carve that adds 2: refused, the cap ({Status})");
            }
            _doc.Markers.Remove(cw);
            _doc.Markers.Remove(cd);
            _markerVersion++;
        }

        _picked = null;
        _selShape = null;
        _carvePlan = null;
        ClickTool = toolWas;
        (_gridIndex, _mirror) = (gridWas, mirrorWas);
        ObjectSnap = snapWas;
        _undo.Clear();
        _redo.Clear();
        _savedState = _state;
        SwitchProject(home, "carve check done");
        foreach (string f in Directory.GetFiles(Path.GetDirectoryName(tmp)!, Path.GetFileNameWithoutExtension(tmp) + ".*")) File.Delete(f);
        log.Add(fails == 0 ? "carvecheck: all ok" : $"carvecheck: {fails} FAILED");
        Say(fails == 0 ? "carve check: all ok" : $"carve check: {fails} failed (see the log)", 6);
        return log;
    }

    // a free solid box (not placed: no undo step), the middle of its bottom at `at`
    static MapMarker SolidAt(Vector3 at, Vector3 size)
    {
        var m = new MapMarker { Kind = MapMarker.Shape, ItemType = MapMarker.ShapeSolid, X = at.X, Y = at.Y, Z = at.Z, SX = size.X, SY = size.Y, SZ = size.Z };
        m.Faces = SolidMesher.Box(size);
        SolidMesher.Normalize(m);
        return m;
    }

    // a box between lo and hi as a solid (for BoxesMeet)
    static MapMarker BoxMarker(Vector3 lo, Vector3 hi) => SolidAt(new Vector3((lo.X + hi.X) / 2, lo.Y, (lo.Z + hi.Z) / 2), hi - lo);
}
