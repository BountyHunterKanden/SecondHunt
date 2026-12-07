using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MphRecomp.Arenas.Editor;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// MAP MAKER B4 "carve blocks" testing (the script's blockcarvecheck): the editor side of cutting blocks with a free solid,
// in a scratch project of its own, logged line by line (the Core side is -mmsurvey blockcarve, the walk is carvewalk).
// Owner GO 2026-11-28 [44a67de5], docs/MAP_EDITOR.md 4c "B4 plan" + "review additions":
// - the same tool and panel row; the preview shows the blocks that go in red; the hint says what the click does
// - on the grid: the blocks emptied, all still blocks, no free solids; off the grid: the cut's edge is new free solids, said so
// - one undo step; undo / redo; the cutter stays picked
// - the new solids go on the chosen layer; a hidden or locked chosen layer refuses (nothing changes)
// - with Shift-picked solids only those are cut, the blocks are left alone
// - the live mirror doesn't repeat it ("not mirrored"); a bent block is never split (made a whole free solid, said so);
//   a turned cutter converts its bounding box (said how much); past SolidMax: refused; save, away and back
public sealed partial class MapEditorScreen
{
    public List<string> BlockCarveCheck()
    {
        var log = new List<string>();
        int fails = 0;
        void Ok(bool c, string what)
        {
            log.Add((c ? "ok   " : "FAIL ") + what);
            if (!c) fails++;
        }
        string home = _mapPath;
        (bool snapWas, int gridWas, int mirrorWas, string toolWas, int layerWas) = (ObjectSnap, _gridIndex, _mirror, ClickTool, _layer);
        string tmp = FreeProjectPath("blockcarvecheck");
        new MapDocument { Name = "blockcarvecheck", Author = _doc.Author }.Save(tmp);
        SwitchProject(tmp, "block carve check");
        _gridIndex = 2;
        _mirror = 0;
        _layer = 0;
        _multi.Clear();
        string Key() => System.Text.Json.JsonSerializer.Serialize(_doc.Markers) + "|" + Convert.ToBase64String(_world.Snapshot());
        int Solids() => SolidCount(_doc.Markers);
        static Vector3i St(Vector3 w) => new((int)MathF.Round((w.X - BlockWorld.Origin.X) / BlockWorld.Unit),
            (int)MathF.Round((w.Y - BlockWorld.Origin.Y) / BlockWorld.Unit), (int)MathF.Round((w.Z - BlockWorld.Origin.Z) / BlockWorld.Unit));
        bool Solid(Vector3 w) => _world.LeafAt(St(w)).Leaf.Solid;   // the block cell at world point w (a cell's middle, say)
        // 1-unit blocks filling the world box lo..hi (whole units)
        void Fill(Vector3 lo, Vector3 hi)
        {
            for (float x = lo.X; x < hi.X - 1e-3f; x++)
                for (float y = lo.Y; y < hi.Y - 1e-3f; y++)
                    for (float z = lo.Z; z < hi.Z - 1e-3f; z++)
                        _world.SetSolid(St(new Vector3(x, y, z)), 4, true);
            _markerVersion++;
        }
        bool AllSolid(Vector3 lo, Vector3 hi)
        {
            for (float x = lo.X + 0.5f; x < hi.X; x++)
                for (float y = lo.Y + 0.5f; y < hi.Y; y++)
                    for (float z = lo.Z + 0.5f; z < hi.Z; z++)
                        if (!Solid(new Vector3(x, y, z))) return false;
            return true;
        }
        MapMarker Add(Vector3 at, Vector3 size, float yaw = 0)
        {
            AddShape(MapMarker.ShapeSolid, at, size, yaw);
            return _doc.Markers[^1];
        }
        void Click(MapMarker aimed, bool shift = false)
        {
            ClickTool = "carve with a solid (click)";
            _selShape = aimed;
            _carvePlan = null;
            UpdateCarve(new EditorInput { CarveClick = true, Shift = shift });
        }
        void Drop(MapMarker m)
        {
            _doc.Markers.Remove(m);
            _markerVersion++;
        }
        List<MapMarker> Fresh(HashSet<MapMarker> before) => _doc.Markers.Where(m => m.IsSolid && !before.Contains(m)).ToList();

        // ---- on the grid: a doorway through a block wall (x 0..8, y 0..4, z 0..1) ----
        Fill(new Vector3(0, 0, 0), new Vector3(8, 4, 1));
        MapMarker door = Add(new Vector3(4, 0, 0.5f), new Vector3(2, 3, 3));   // x 3..5, y 0..3, z -1..2: on the grid
        if (!door.IsSolid)
        {
            log.Add("FAIL no free solid placed: " + Status);
            return log;
        }
        ClickTool = "carve with a solid (click)";
        _selShape = door;
        _carvePlan = null;
        CarvePlan? pv = CarvePreviewPlan();
        Ok(pv != null && CarveOk(pv) && pv.CutsBlocks && pv.BlockPieces == 0 && pv.Gone.Count > 0,
            $"the preview over blocks: they go, outlined red, no new solids ({pv?.Why}, {pv?.BlockPieces} pieces, {pv?.Gone.Count} lines)");
        Ok(CarveHint.Contains("red") && CarveHint.Contains("all still blocks"), $"the hint says what goes ({CarveHint})");
        string before = Key();
        int u0 = _undo.Count, n0 = Solids();
        Click(door);
        Ok(!Solid(new Vector3(4, 1.5f, 0.5f)) && !Solid(new Vector3(3.5f, 2.5f, 0.5f)) && AllSolid(new Vector3(0, 0, 0), new Vector3(3, 4, 1))
            && AllSolid(new Vector3(5, 0, 0), new Vector3(8, 4, 1)) && AllSolid(new Vector3(3, 3, 0), new Vector3(5, 4, 1)),
            "a click empties the doorway's blocks; the rest of the wall stays blocks");
        Ok(Solids() == n0 && Status.Contains("all still blocks"), $"on the grid: no free solids made, said so ({Solids() - n0} more, {Status})");
        Ok(_undo.Count == u0 + 1, $"one undo step ({_undo.Count - u0})");
        Ok(_picked == door && _multi.Count == 0, "the cutter stays picked, alone");
        string k1 = Key();
        Undo();
        Ok(Key() == before, "undo: the wall whole again");
        Redo();
        Ok(Key() == k1, "redo: the doorway again");
        door = _doc.Markers.First(m => m.IsSolid && Math.Abs(m.SZ - 3) < 1e-3f);

        // ---- off the grid: the cut's edge becomes free solids (z 10..11 wall) ----
        Fill(new Vector3(0, 0, 10), new Vector3(8, 4, 11));
        MapMarker off = Add(new Vector3(4.1f, 0, 10.5f), new Vector3(2, 3, 3));   // x 3.1..5.1: off the grid
        _selShape = off;
        _carvePlan = null;
        CarvePlan? po = CarvePreviewPlan();
        int want = po?.BlockPieces ?? -1;
        Ok(po != null && CarveOk(po) && want > 0 && CarveHint.Contains("will be"), $"the preview off the grid: new free solids at the cut's edge ({want}, {CarveHint})");
        var had = new HashSet<MapMarker>(_doc.Markers);
        int u1 = _undo.Count, n1 = Solids();
        Click(off);
        List<MapMarker> made = Fresh(had);
        Ok(made.Count == want && Status.Contains("the edge of the cut is now") && Status.Contains("Merge solids back, Convert to blocks"),
            $"the click: {want} new free solids, said so with the solid tools named ({made.Count}, {Status})");
        Ok(_undo.Count == u1 + 1, $"one undo step for blocks and solids ({_undo.Count - u1})");
        Ok(!Solid(new Vector3(4, 1.5f, 10.5f)) && AllSolid(new Vector3(0, 0, 10), new Vector3(3, 4, 11)) && AllSolid(new Vector3(6, 0, 10), new Vector3(8, 4, 11)),
            "the blocks inside are emptied; the blocks past the cut's edge stay blocks");
        Ok(made.All(m => SolidCarve.Overlap(m.Faces!, SolidCarve.CutterIn(off, m)) == null), "no new solid overlaps the cutter");
        Ok(made.All(m => m.Layer == 0), "the new solids are on the chosen layer");
        Undo();
        // (undo / redo swap in copies of the markers: counted, not compared)
        Ok(Solids() == n1 && Solid(new Vector3(4, 1.5f, 10.5f)), $"undo: the blocks back and the new solids gone, in one step ({Solids() - n1} more)");
        Redo();
        Ok(Solids() == n1 + want && !Solid(new Vector3(4, 1.5f, 10.5f)), $"redo: back ({Solids() - n1} more)");
        string k2 = Key();

        // ---- the chosen layer: new solids go on it; hidden or locked: refused ----
        Fill(new Vector3(0, 0, 20), new Vector3(8, 4, 21));
        MapMarker lc = Add(new Vector3(4.1f, 0, 20.5f), new Vector3(2, 3, 3));
        _doc.Layers = new List<MapLayer> { new() { Name = "Main" }, new() { Name = "two" } };
        _layer = 1;
        had = new HashSet<MapMarker>(_doc.Markers);
        lc.Layer = 0;
        Click(lc);
        List<MapMarker> onTwo = Fresh(had);
        Ok(onTwo.Count > 0 && onTwo.All(m => m.Layer == 1), $"with layer two chosen the new solids go on it ({onTwo.Count})");
        Undo();
        foreach (bool hidden in new[] { false, true })
        {
            _doc.Layers[1].Locked = !hidden;
            _doc.Layers[1].Hidden = hidden;
            string kl = Key();
            int ul = _undo.Count;
            Click(lc);
            Ok(Key() == kl && _undo.Count == ul && Status.Contains("refused") && Status.Contains(hidden ? "hidden" : "locked"),
                $"the chosen layer {(hidden ? "hidden" : "locked")}: refused, nothing changes ({Status})");
        }
        _doc.Layers = null;
        _layer = 0;
        Drop(lc);

        // ---- Shift-picked solids: only those are cut, the blocks are left alone ----
        Fill(new Vector3(20, 0, 0), new Vector3(24, 3, 1));
        MapMarker sp = Add(new Vector3(22, 0, 2), new Vector3(4, 3, 1));           // a free solid wall behind the blocks
        MapMarker bar = Add(new Vector3(22, 1, 1.5f), new Vector3(1, 1, 5));      // through both
        _picked = null;
        _multi.Clear();
        Click(sp, shift: true);
        string world0 = Convert.ToBase64String(_world.Snapshot());
        int s0 = Solids();
        Click(bar);
        Ok(Convert.ToBase64String(_world.Snapshot()) == world0 && Solids() > s0 && Status.Contains("1 solid into"),
            $"Shift-picked: only that solid is cut, the blocks it goes through are left ({Status})");
        Pick(bar);
        _carveShiftPick = null;
        // and with no picks the same cutter cuts the blocks
        _picked = null;
        Click(bar);
        Ok(!Solid(new Vector3(22, 1.5f, 0.5f)) && Solid(new Vector3(22.75f, 1.5f, 0.5f)), $"no picks: the blocks it goes through are cut too ({Status})");

        // ---- the live mirror doesn't repeat it ----
        Fill(new Vector3(30, 0, 30), new Vector3(34, 3, 31));
        Fill(new Vector3(-34, 0, 30), new Vector3(-30, 3, 31));
        MapMarker mc = Add(new Vector3(32.1f, 0, 30.5f), new Vector3(1, 2, 3));
        ChooseMirror(1);   // across X, round 0, 0
        int m0 = Solids();
        had = new HashSet<MapMarker>(_doc.Markers);
        Click(mc);
        int mp = Fresh(had).Count;
        string said = Status;
        ChooseMirror(0);
        Ok(AllSolid(new Vector3(-34, 0, 30), new Vector3(-30, 3, 31)) && !Solid(new Vector3(32.5f, 0.5f, 30.5f)),
            "with the mirror on: the blocks on the other side are left whole");
        Ok(Solids() == m0 + mp && _doc.Markers.Where(m => m.IsSolid && m.X < 0 && m.Z > 25).Count() == 0, $"and no mirrored copies of the new solids ({mp} new)");
        Ok(said.Contains("not mirrored"), $"said so ({said})");

        // ---- a bent block is never split: made a whole free solid ----
        Fill(new Vector3(40, 0, 0), new Vector3(44, 2, 1));
        bool bent = _world.PushCorners(St(new Vector3(42, 1, 0)), 4, 1, 1, new[] { 0 }, true) >= 0;
        _markerVersion++;
        MapMarker bc = Add(new Vector3(42.1f, 0.5f, 0.5f), new Vector3(1, 1, 3));
        Click(bc);
        Ok(bent && Status.Contains("bent block") && Status.Contains("never split"), $"over a bent block: it's made a whole free solid, said so ({bent}, {Status})");

        // ---- a turned cutter converts its bounding box, says how much ----
        Fill(new Vector3(40, 0, 10), new Vector3(46, 3, 11));
        MapMarker tc = Add(new Vector3(43, 0, 10.5f), new Vector3(1, 2, 3), 30);
        Click(tc);
        Ok(Status.Contains("converted") && Status.Contains("cubic unit"), $"a turned cutter: the converted amount said ({Status})");

        // ---- through save, another project and back ----
        string k3 = Key();
        Save();
        SwitchProject(home, "block carve check: away");
        SwitchProject(tmp, "block carve check: back");
        Ok(Key() == k3, "reopened: the carved blocks and the new solids as saved");
        Undo();
        Ok(Key() != k3, "reopened, undo: the last carve gone");
        Redo();
        Ok(Key() == k3, "reopened, redo: back");
        Ok(k2 != k3, "(the off-grid carve is still there)");

        // ---- the cap ----
        Fill(new Vector3(-20, 0, -20), new Vector3(-12, 4, -19));
        while (Solids() < SolidMax - 1)
        {
            int k = Solids();
            _doc.Markers.Add(SolidAt(new Vector3(-60 + (k % 40) * 3, 10 + (k / 40) * 3, 60), new Vector3(1, 1, 1)));
        }
        _markerVersion++;
        MapMarker cap = Add(new Vector3(-15.9f, 0, -19.5f), new Vector3(2, 3, 3));
        _selShape = cap;
        _carvePlan = null;
        log.Add("     " + CarvePerf());
        string kc = Key();
        Click(cap);
        Ok(Key() == kc && Status.Contains($"more than {SolidMax}"), $"at {Solids()} solids a block cut that adds free solids: refused, the cap ({Status})");

        _picked = null;
        _selShape = null;
        _carvePlan = null;
        ClickTool = toolWas;
        (_gridIndex, _mirror, _layer) = (gridWas, mirrorWas, layerWas);
        ObjectSnap = snapWas;
        _undo.Clear();
        _redo.Clear();
        _savedState = _state;
        SwitchProject(home, "block carve check done");
        foreach (string f in Directory.GetFiles(Path.GetDirectoryName(tmp)!, Path.GetFileNameWithoutExtension(tmp) + ".*")) File.Delete(f);
        log.Add(fails == 0 ? "blockcarvecheck: all ok" : $"blockcarvecheck: {fails} FAILED");
        Say(fails == 0 ? "block carve check: all ok" : $"block carve check: {fails} failed (see the log)", 6);
        return log;

        void Pick(MapMarker m)
        {
            _multi.Clear();
            (_picked, _pickedIndex) = (m, _doc.Markers.IndexOf(m));
        }
    }
}
