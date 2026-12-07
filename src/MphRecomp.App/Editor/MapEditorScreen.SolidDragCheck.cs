using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MphRecomp.Arenas.Editor;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// Brush tools B2 testing (the script's dragcheck): the editor side of corner / edge / face drags, run in a scratch project
// of its own and logged line by line (the Core side is -mmsurvey solid):
// - handles only on one picked solid (not a Shift+click group, not with the Slice tool)
// - Object snap: a corner lands on the grid level / straight up with Alt, on 1/24 of it with Shift, onto another solid's
//   corner; snap off: exact; a turned solid's corner lands on the world grid; a face moves in grid steps
// - a refused drag (dent) leaves the solid, the undo list and the saved state as they were, and says why
// - one undo step per drag; undo / redo; after saving, another project and back (.shundo)
// - a click on a face handle without a drag paints that face
public sealed partial class MapEditorScreen
{
    public List<string> SolidDragCheck()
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
        string tmp = FreeProjectPath("dragcheck");
        new MapDocument { Name = "dragcheck", Author = _doc.Author }.Save(tmp);
        SwitchProject(tmp, "drag check");
        _gridIndex = 2;   // 1 unit
        _mirror = 0;
        _multi.Clear();
        ObjectSnap = true;
        float g = SnapStep;
        string V(Vector3 p) => FormattableString.Invariant($"{p.X:0.####};{p.Y:0.####};{p.Z:0.####}");
        bool On(float v, int k, float step) => MathF.Abs((v - BlockWorld.Origin[k]) / step - MathF.Round((v - BlockWorld.Origin[k]) / step)) < 1e-3f;
        string Key() => System.Text.Json.JsonSerializer.Serialize(_doc.Markers);
        string KeyOf(MapMarker m) => System.Text.Json.JsonSerializer.Serialize(m);
        List<Vector3> WorldCorners(MapMarker m) => SolidDrag.Topology(m.Faces!)!.Corners.Select(c => SolidMesher.ToWorld(m, SolidMesher.F(c))).ToList();
        bool Has(MapMarker m, Vector3 p) => WorldCorners(m).Any(c => (c - p).Length < 2e-3f);
        MapMarker Add(Vector3 at, Vector3 size, float yaw = 0)
        {
            AddShape(MapMarker.ShapeSolid, at, size, yaw);
            return _doc.Markers[^1];
        }
        void Pick(MapMarker m)
        {
            _multi.Clear();
            (_picked, _pickedIndex) = (m, _doc.Markers.IndexOf(m));
        }
        // the corner of m nearest p (index into its topology)
        int CornerNear(MapMarker m, Vector3 p)
        {
            List<Vector3> cs = WorldCorners(m);
            return Enumerable.Range(0, cs.Count).MinBy(k => (cs[k] - p).Length);
        }

        MapMarker a = Add(new Vector3(1, 0, 1), new Vector3(2, 2, 2));   // x and z 0..2, on the grid
        if (!a.IsSolid || a.Faces == null)
        {
            log.Add("FAIL no free solid placed: " + Status);
            return log;
        }
        int ia = _doc.Markers.IndexOf(a);
        void Re()
        {
            // undo / redo put copies in the list: the solid again by its slot
            a = _doc.Markers[ia];
            Pick(a);
        }
        Pick(a);
        // ---- handles ----
        BuildSolidHandles(a);
        Ok(HandleSolid() == a && _sHandles.Count > 0 && _sHandles.Count <= 26, $"one picked solid shows handles ({_sHandles.Count} turned to the camera, of 26)");
        MapMarker other = Add(new Vector3(6.5f, 0, 0.5f), new Vector3(2, 2, 2));
        Pick(a);
        _multi.Add(other);
        Ok(HandleSolid() == null, "two picked (Shift+click): no handles");
        Pick(a);
        string toolWas = ClickTool;
        ClickTool = "slice a solid (click)";
        Ok(HandleSolid() == null, $"the Slice tool: no handles ({ClickTool})");
        ClickTool = toolWas;

        // ---- corners and snap ----
        Vector3 c0 = new(2, 2, 2);   // its top corner at +X +Z
        int ci = CornerNear(a, c0);
        int undo0 = _undo.Count;
        ScriptSolidDrag(0, ci, new Vector3(0.8f, 0, 0.3f));
        Ok(Has(a, c0 + new Vector3(1, 0, 0)), $"snap on: a corner dragged (0.8, 0, 0.3) lands on the grid, level: {V(c0 + new Vector3(1, 0, 0))}");
        Ok(_undo.Count == undo0 + 1, $"one undo step for the drag ({_undo.Count - undo0})");
        Undo();
        Re();
        Ok(Has(a, c0) && !Has(a, c0 + new Vector3(1, 0, 0)), "undo: the corner back");
        string kA = KeyOf(a);
        Redo();
        Re();
        Ok(Has(a, c0 + new Vector3(1, 0, 0)), "redo: moved again");
        Undo();
        Re();
        ci = CornerNear(a, c0);
        ScriptSolidDrag(0, ci, new Vector3(0.3f, 0.7f, 0.2f), alt: true);
        Ok(Has(a, c0 + new Vector3(0, 1, 0)), $"Alt: only up / down, on the grid: {V(c0 + new Vector3(0, 1, 0))}");
        Undo();
        Re();
        ci = CornerNear(a, c0);
        ScriptSolidDrag(0, ci, new Vector3(0, 0.1f, 0), alt: true, fine: true);
        float fine = g / BlockWorld.Steps;
        Ok(Has(a, c0 + new Vector3(0, 2 * fine, 0)), $"Shift: 1/24 of the grid (0.1 up -> {2 * fine:0.####})");
        Undo();
        Re();
        ObjectSnap = false;
        ci = CornerNear(a, c0);
        ScriptSolidDrag(0, ci, new Vector3(0.37f, 0, 0.11f));
        Ok(Has(a, c0 + new Vector3(0.37f, 0, 0.11f)), "snap off: exactly where it was dragged");
        Undo();
        Re();
        ObjectSnap = true;
        // onto another solid's corner (other's top -X -Z corner at (5.5, 2, -0.5)), not on the 1 grid from here
        MapMarker far = Add(new Vector3(4.3f, 0, 0.5f), new Vector3(1.4f, 2.6f, 2));   // top corner (3.6, 2.6, -0.5)
        Vector3 target = new(3.6f, 2.6f, -0.5f);
        Pick(a);
        Vector3 c1 = new(2, 2, 0);
        ci = CornerNear(a, c1);
        ScriptSolidDrag(0, ci, target - c1 + new Vector3(0.15f, 0, 0.1f));
        Ok(Has(a, target), $"near another solid's corner: lands right on it {V(target)}");
        Undo();
        Re();
        // Shift (fine steps) shrinks the magnet to 0.4 of the fine step (11-27): 0.18 off the corner stays on the fine grid
        Pick(a);
        ci = CornerNear(a, c1);
        ScriptSolidDrag(0, ci, target - c1 + new Vector3(0.15f, 0, 0.1f), fine: true);
        Vector3 fineAt = new(BlockWorld.Origin.X + MathF.Round((target.X + 0.15f - BlockWorld.Origin.X) / fine) * fine, c1.Y,
            BlockWorld.Origin.Z + MathF.Round((target.Z + 0.1f - BlockWorld.Origin.Z) / fine) * fine);
        Ok(!Has(a, target) && Has(a, fineAt), $"Shift near another solid's corner (0.18 off): no jump onto it, lands on the fine grid {V(fineAt)}");
        Undo();
        Re();
        Pick(a);
        ci = CornerNear(a, c1);
        ScriptSolidDrag(0, ci, target - c1 + new Vector3(0.01f, 0, 0.005f), fine: true);
        Ok(Has(a, target), $"Shift right by another solid's corner (0.011 off): still lands on it {V(target)}");
        Undo();
        Re();

        // ---- refused: a dent ----
        Pick(a);
        string before = Key();
        int u0 = _undo.Count;
        long s0 = _state;
        ci = CornerNear(a, c0);
        // straight down into the middle with Alt, then level in: a corner inside the solid
        StartSolidDrag(a, HandleIndexAfterBuild(a, 0, ci), Vector2.Zero, false);
        _sdMoved = true;
        TrySolidMove(a, new Vector3(-1, -1, -1));
        string? why = _sdWhy;
        EndSolidDrag();
        Ok(why?.Contains("inward") == true, $"a corner dragged into the middle: refused ({why})");
        Ok(Key() == before && _undo.Count == u0 && _state == s0, "the refused drag changed nothing: same solid, no undo step, not unsaved");
        Ok(Status.Contains("inward"), "and the status line says why");

        // ---- an edge, a face ----
        Pick(a);
        SolidDrag.Topo t = SolidDrag.Topology(a.Faces!)!;
        int e = t.Edges.FindIndex(x => SolidMesher.ToWorld(a, SolidMesher.F(t.Corners[x.A])).Y > 1.5f && SolidMesher.ToWorld(a, SolidMesher.F(t.Corners[x.B])).Y > 1.5f
            && SolidMesher.ToWorld(a, SolidMesher.F(t.Corners[x.A])).Z > 1.5f && SolidMesher.ToWorld(a, SolidMesher.F(t.Corners[x.B])).Z > 1.5f);
        ScriptSolidDrag(1, e, new Vector3(0, 0, 0.9f));
        Ok(Has(a, new Vector3(2, 2, 3)) && Has(a, new Vector3(0, 2, 3)) && a.Faces!.Count == 6, $"the top front edge dragged out 0.9: both corners 1 out on the grid, an overhang ({a.Faces!.Count} faces)");
        Undo();
        Re();
        t = SolidDrag.Topology(a.Faces!)!;
        int topF = t.Faces.FindIndex(f => f.Loop.All(k => SolidMesher.ToWorld(a, SolidMesher.F(t.Corners[k])).Y > 1.5f));
        float sy = a.SY;
        ScriptSolidDrag(2, topF, new Vector3(0.2f, 1.3f, 0));
        Ok(MathF.Abs(a.SY - (sy + 1)) < 1e-3f, $"the top face dragged up 1.3: up 1 on the grid ({sy:0.##} -> {a.SY:0.##} tall)");
        Undo();
        Re();
        // a click on the face handle, no drag: paints it
        if (ShapeTex != 0)
        {
            t = SolidDrag.Topology(a.Faces!)!;
            topF = t.Faces.FindIndex(f => f.Loop.All(k => SolidMesher.ToWorld(a, SolidMesher.F(t.Corners[k])).Y > 1.5f));
            int fi = t.Faces[topF].Face;
            StartSolidDrag(a, HandleIndexAfterBuild(a, 2, topF), Vector2.Zero, true);
            EndSolidDrag();
            Ok(a.Faces![fi].Tex == ShapeTex, $"a click on the top face's handle (no drag) paints it ({a.Faces[fi].Tex})");
            Undo();
        Re();
        }
        else log.Add("skip the handle click's paint (no paint texture: no import)");

        // ---- a turned solid ----
        MapMarker tw = Add(new Vector3(-6.5f, 0, -6.5f), new Vector3(2, 2, 2), 45);
        Pick(tw);
        List<Vector3> tc = WorldCorners(tw);
        int top = Enumerable.Range(0, tc.Count).Where(k => tc[k].Y > 1).MaxBy(k => tc[k].X);
        Vector3 from = tc[top];
        ScriptSolidDrag(0, top, new Vector3(0.6f, 0, 0.2f));
        bool onGrid = WorldCorners(tw).Any(c => (c - from).Length > 0.1f && MathF.Abs(c.Y - from.Y) < 1e-3f && On(c.X, 0, g) && On(c.Z, 2, g));
        Ok(onGrid || _sdWhy != null, $"a solid turned 45: its corner dragged level lands on the world grid ({(onGrid ? "yes" : _sdWhy)})");

        // ---- through save, another project and back ----
        Re();
        ci = CornerNear(a, c0);
        ScriptSolidDrag(0, ci, new Vector3(0, 1, 0), alt: true);
        string k1 = Key();
        Save();
        SwitchProject(home, "drag check: away");
        SwitchProject(tmp, "drag check: back");
        Ok(Key() == k1, "reopened: the dragged solid as saved");
        Undo();
        Ok(!_doc.Markers.Where(m => m.IsSolid).Any(m => Has(m, c0 + new Vector3(0, 1, 0))), "reopened, undo: the drag gone");
        Redo();
        Ok(Key() == k1, "reopened, redo: back");
        // owner 11-27: an undo swaps the markers for equal copies; the cursor's hit list must find the new ones (an old copy
        // got picked and the pick dropped on the next frame: "flashing ... and immediately disappearing")
        ShapeHits();
        Undo();
        Redo();
        if (_doc.Markers.FirstOrDefault(m => m.IsSolid) is MapMarker any)
        {
            (MapMarker? hit, _, _) = ShapeUnder(new Vector3(any.X, any.Y + 30, any.Z), -Vector3.UnitY, 100);
            Ok(hit != null && _doc.Markers.Contains(hit), "after undo / redo: the cursor finds the map's own solid, not an old copy");
        }
        else Ok(false, "after undo / redo: no solid to aim at");

        _picked = null;
        (_gridIndex, _mirror) = (gridWas, mirrorWas);
        ObjectSnap = snapWas;
        _undo.Clear();
        _redo.Clear();
        _savedState = _state;
        SwitchProject(home, "drag check done");
        foreach (string f in Directory.GetFiles(Path.GetDirectoryName(tmp)!, Path.GetFileNameWithoutExtension(tmp) + ".*")) File.Delete(f);
        log.Add(fails == 0 ? "dragcheck: all ok" : $"dragcheck: {fails} FAILED");
        Say(fails == 0 ? "drag check: all ok" : $"drag check: {fails} failed (see the log)", 6);
        return log;
    }

    int HandleIndexAfterBuild(MapMarker m, int kind, int index)
    {
        BuildSolidHandles(m);
        return HandleIndex(kind, index, m);
    }
}
