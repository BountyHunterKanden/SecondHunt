using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using MphRecomp.Arenas.Editor;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// Brush tools B3 "carve solids" (docs/MAP_EDITOR.md 4c, owner GO 2026-11-27 [8a1962b7]): a cutting free solid subtracts its
// shape from the free solids it overlaps (Core SolidCarve: Quake's brush subtract, up to one convex piece per cutter face).
// - The cutter: the aimed solid with BUILD > SHAPES > Carve with a solid (a click tool), or the one picked solid with its
//   panel's "Carve the solids it touches" (the way to use a cutter sitting wholly inside a wall).
// - The targets: the other Shift-picked solids if there are any (Shift+click picks, also with the tool on), else every
//   shown, unlocked free solid it overlaps. The cutter being picked, or any lone plain pick, never counts as a target pick.
// - All or nothing: when one target can't be carved (a piece thinner than SolidMesher.MinThick, too many faces, past the
//   SolidMax cap) nothing changes, no undo step, no UNSAVED; the status line and the preview (yellow) name the solid.
// - A target sitting wholly inside the cutter is removed (owner 11-27), counted in the message. The cutter stays, picked:
//   move it and carve again, or X deletes it. One undo step per carve. The live mirror doesn't repeat a carve.
// - The preview (red: what goes) is worked out once per edit (a box pre-check first) and kept until the next edit.
// - B4 "carve blocks" (owner GO 2026-11-28 [44a67de5]): with no Shift-picked solids it also cuts the blocks it overlaps
//   (Core BlockCarve: emptied where the cut lines up with the 0.25 step, else the cut's edge becomes free solids on the
//   chosen layer), in the same undo step; Shift-picked solids leave the blocks alone.
public sealed partial class MapEditorScreen
{
    static readonly Vector3 CarveCol = new(1f, 0.3f, 0.3f);          // the part that goes (Slice's red)
    static readonly Vector3 CarveCutterCol = new(1f, 0.6f, 0.15f);   // the cutter's outline
    static readonly Vector3 CarveBlockCol = new(1f, 0.95f, 0.2f);    // the solid that blocks the carve

    bool CarveTool => ClickTool.StartsWith("carve with a solid", StringComparison.Ordinal);

    sealed class CarvePlan
    {
        public MapMarker Cutter = null!;
        public readonly List<(MapMarker Target, List<MapMarker> Pieces)> Cuts = new();
        public MapMarker? Blocker;          // the target that can't be carved (all or nothing)
        public string? Why;                 // why not (with a blocker, or the cap, or nothing to cut)
        public bool FromPicks;              // the targets are the picked solids
        public readonly List<(Vector3 A, Vector3 B)> Gone = new();   // the overlaps' edges (the preview)
        public BlockCarve.Plan? Blocks;     // B4: the blocks' part (none with Shift-picked targets)
        public int Pieces => Cuts.Sum(c => c.Pieces.Count);
        public int Removed => Cuts.Count(c => c.Pieces.Count == 0);
        public bool CutsBlocks => Blocks is { Any: true, Why: null };
        public int BlockPieces => Blocks?.Pieces.Count ?? 0;
    }

    CarvePlan? _carvePlan;
    (MapMarker? Cutter, long Version, int Picks) _carveKey;
    public double CarvePlanMs { get; private set; }   // the last plan's time (the perf verb)
    public int CarvePlans { get; private set; }        // plans worked out (the cache: one per edit, not per frame)

    MapMarker? _carveShiftPick;   // the solid the tool's Shift+click picked first (it became the main pick)

    // the solids a cutter would carve: the other Shift-picked ones, else every shown, unlocked one its box meets. A lone
    // plain pick isn't a target pick (owner 11-27: "the other Shift-picked solids"): the last carve's cutter stays picked
    // and must not stop the next cutter cutting what it overlaps
    List<MapMarker> CarveTargets(MapMarker cutter, out bool fromPicks)
    {
        bool shiftPicked = _multi.Count > 0 || (_picked != null && _picked == _carveShiftPick);
        List<MapMarker> picked = shiftPicked ? PickedAll().Where(m => m != cutter && m.IsSolid && Free(m)).ToList() : new List<MapMarker>();
        fromPicks = picked.Count > 0;
        if (fromPicks) return picked;
        return _doc.Markers.Where(m => m != cutter && m.IsSolid && Free(m) && SolidCarve.BoxesMeet(cutter, m)).ToList();
    }

    CarvePlan PlanCarve(MapMarker cutter)
    {
        long t0 = Stopwatch.GetTimestamp();
        var plan = new CarvePlan { Cutter = cutter };
        foreach (MapMarker t in CarveTargets(cutter, out plan.FromPicks))
        {
            SolidCarve.Result r = SolidCarve.Carve(cutter, t, out List<MapMarker> pieces, out string? why);
            if (r == SolidCarve.Result.Miss) continue;
            if (r == SolidCarve.Result.Refused)
            {
                plan.Blocker = t;
                plan.Why = $"{why} in {ObjectName(t)} (yellow)";
                break;
            }
            plan.Cuts.Add((t, pieces));
            if (SolidCarve.Overlap(t.Faces!, SolidCarve.CutterIn(cutter, t)) is { } gone)
            {
                foreach ((List<Vector3d> poly, _) in gone)
                {
                    for (int k = 0; k < poly.Count; k++)
                        plan.Gone.Add((SolidMesher.ToWorld(t, SolidMesher.F(poly[k])), SolidMesher.ToWorld(t, SolidMesher.F(poly[(k + 1) % poly.Count]))));
                }
            }
        }
        // B4: and the blocks it overlaps, unless solids were Shift-picked (only those are cut)
        if (plan.Blocker == null && !plan.FromPicks)
        {
            plan.Blocks = BlockCarve.Make(_world, cutter);
            if (plan.Blocks.Why != null) plan.Why = $"{plan.Blocks.Why} (nothing changes)";
            else
            {
                plan.Gone.AddRange(plan.Blocks.Gone);
                if (plan.BlockPieces > 0 && LayerAt(_layer) is { } l && (l.Hidden || l.Locked))
                    plan.Why = $"the cut's edge would be {plan.BlockPieces} new free solid{(plan.BlockPieces == 1 ? "" : "s")} on layer {LayerName(_layer)}, which is {(l.Hidden ? "hidden" : "locked")}: pick another layer for new objects (LAYERS)";
            }
        }
        int more = plan.Pieces - plan.Cuts.Count + plan.BlockPieces;
        if (plan.Blocker == null && plan.Why == null && (plan.Cuts.Count > 0 || plan.CutsBlocks) && SolidCount(_doc.Markers) + more > SolidMax)
            plan.Why = $"that would make more than {SolidMax} free solids (the most a map can have; it needs {more} more, the map has {SolidCount(_doc.Markers)})";
        if (plan.Blocker == null && plan.Why == null && plan.Cuts.Count == 0 && !plan.CutsBlocks) plan.Why = NothingToCarve(cutter, plan.FromPicks);
        CarvePlanMs = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        CarvePlans++;
        return plan;
    }

    bool CarveOk(CarvePlan p) => p.Blocker == null && p.Why == null && (p.Cuts.Count > 0 || p.CutsBlocks);

    // why a cutter carves nothing: it overlaps no free solid or block; presets are said by name (owner 11-27). Blocks are
    // cut since B4 (they only touch it here: a block the cutter only touches is never cut)
    string NothingToCarve(MapMarker cutter, bool fromPicks)
    {
        if (fromPicks) return "it doesn't overlap the picked solids (Esc lets them go: then it cuts every solid and block it overlaps)";
        bool presets = _doc.Markers.Any(m => m != cutter && m.Kind == MapMarker.Shape && !m.IsSolid && Shown(m) && SolidCarve.BoxesMeet(cutter, m));
        if (presets) return "it only overlaps shapes: make it a free solid first (its panel), then carve";
        return "it doesn't overlap any free solid or block";
    }

    // any solid block inside the box (not just touching it)
    bool BlocksIn(Vector3 lo, Vector3 hi)
    {
        Vector3 a = (lo - BlockWorld.Origin) / BlockWorld.Unit, b = (hi - BlockWorld.Origin) / BlockWorld.Unit;
        const float e = 1e-3f;
        var stack = new Stack<(BlockWorld.Cube C, Vector3i M, int S)>();
        stack.Push((_world.Root, Vector3i.Zero, BlockWorld.Size));
        while (stack.Count > 0)
        {
            (BlockWorld.Cube c, Vector3i m, int s) = stack.Pop();
            if (m.X >= b.X - e || m.Y >= b.Y - e || m.Z >= b.Z - e || m.X + s <= a.X + e || m.Y + s <= a.Y + e || m.Z + s <= a.Z + e) continue;
            if (c.Children == null)
            {
                if (c.Solid) return true;
                continue;
            }
            int h = s / 2;
            for (int i = 0; i < 8; i++) stack.Push((c.Children[i], m + new Vector3i(i & 1, (i >> 1) & 1, i >> 2) * h, h));
        }
        return false;
    }

    // the aimed solid with the tool on (shown); null = none aimed
    MapMarker? CarveAimed() => _selShape is MapMarker s && s.IsSolid && Shown(s) ? s : null;

    // the preview's plan for the aimed cutter, kept until the next edit or pick change
    CarvePlan? CarvePreviewPlan()
    {
        if (!CarveTool || CarveAimed() is not MapMarker cutter) return null;
        var key = (cutter, EditVersion, PickedCount * 31 + _multi.Count + (_picked != null && _picked == _carveShiftPick ? 1000 : 0));
        if (_carvePlan == null || _carveKey != key)
        {
            _carvePlan = PlanCarve(cutter);
            _carveKey = key;
        }
        return _carvePlan;
    }

    void UpdateCarve(EditorInput i)
    {
        if (!CarveTool && !i.CarvePicked) return;
        if (i.CarvePicked)
        {
            CarvePickedSolid();
            return;
        }
        if (!i.CarveClick) return;
        if (i.Shift)
        {
            // Shift+click with the tool: pick (or let go of) a solid to cut, as with the paint tool
            if (CarveAimed() is MapMarker m)
            {
                // a lone plain pick (the last carve's cutter, say) isn't kept: the Shift+clicks start a fresh set
                if (_picked == null || (_multi.Count == 0 && _picked != _carveShiftPick))
                {
                    _picked = m;
                    _pickedIndex = _doc.Markers.IndexOf(m);
                    _carveShiftPick = m;
                    Say($"{ObjectName(m)} picked to be cut: Shift+click more, then click the cutter", 5);
                }
                else TogglePick(m);
            }
            return;
        }
        if (CarveAimed() is not MapMarker cutter)
        {
            Say("carve: aim at the cutting free solid and click (or pick it and use its panel's Carve the solids it touches)", 5);
            return;
        }
        ApplyCarve(PlanCarve(cutter));
    }

    // the panel row: the picked solid is the cutter
    void CarvePickedSolid()
    {
        if (_picked is not MapMarker m || !m.IsSolid)
        {
            Say("carve: pick the cutting free solid first");
            return;
        }
        ApplyCarve(PlanCarve(m));
    }

    void ApplyCarve(CarvePlan plan)
    {
        _carvePlan = null;
        if (!CarveOk(plan))
        {
            Say($"carve refused: {plan.Why}", 6);
            return;
        }
        MapMarker cutter = plan.Cutter;
        (byte[]? before, long v) = BeginEdit(false);
        foreach ((MapMarker t, List<MapMarker> pieces) in plan.Cuts)
        {
            int at = _doc.Markers.IndexOf(t);
            if (pieces.Count == 0)
            {
                _doc.Markers.RemoveAt(at);
                continue;
            }
            // the target keeps being the first piece (its slot, layer and name); the rest go in after it
            // (the pieces are normalized copies: their faces go with their own spot and size, not the target's)
            MapMarker p0 = pieces[0];
            (t.Faces, t.X, t.Y, t.Z, t.SX, t.SY, t.SZ, t.Bend, t.Segments) = (p0.Faces, p0.X, p0.Y, p0.Z, p0.SX, p0.SY, p0.SZ, p0.Bend, p0.Segments);
            for (int k = 1; k < pieces.Count; k++)
            {
                _doc.Markers.Insert(at + k, pieces[k]);
                _marksBefore?.Add(pieces[k]);   // live mirror: a carve isn't repeated (and the pieces keep the target's layer)
            }
        }
        // B4: the blocks. Emptied with the block touch box off (the live mirror doesn't repeat a carve); the cut's edge
        // pieces go on the chosen layer (checked in the plan) and into _marksBefore (so LayerNewMarks and the mirror skip them)
        if (plan.CutsBlocks)
        {
            BlockCarve.Apply(_world, plan.Blocks!);
            foreach (MapMarker p in plan.Blocks!.Pieces)
            {
                p.Layer = _layer;
                _doc.Markers.Add(p);
                _marksBefore?.Add(p);
            }
        }
        _markerVersion++;
        // the cutter stays, picked alone: move it and carve again, or X deletes it
        _multi.Clear();
        _picked = cutter;
        _pickedIndex = _doc.Markers.IndexOf(cutter);
        _carveShiftPick = null;
        int n = plan.Cuts.Count;
        EndEdit(before, v, false, plan.CutsBlocks ? (n > 0 ? "carve solids and blocks" : "carve blocks") : n == 1 ? "carve a solid" : "carve solids");
        Say($"{CarveWhat(plan)}{(_mirror != 0 ? " (not mirrored: a carve is never repeated)" : "")}: the cutter stays picked (move it and carve again, X deletes it; Ctrl+Z undoes)", 9);
    }

    // what a carve does / did, in words: the solids cut and the blocks emptied / made free solids
    static string CarveWhat(CarvePlan p, bool will = false)
    {
        var parts = new List<string>();
        int n = p.Cuts.Count, removed = p.Removed, pieces = p.Pieces;
        if (n > 0)
        {
            string gone = removed > 0 ? $", {removed} inside the cutter removed" : "";
            parts.Add(removed == n
                ? $"{(will ? "remove" : "removed")} {n} solid{(n == 1 ? "" : "s")} inside the cutter"
                : $"{(will ? "cut" : "carved")} {n - removed} solid{(n - removed == 1 ? "" : "s")} into {pieces} piece{(pieces == 1 ? "" : "s")}{gone}");
        }
        if (p.CutsBlocks)
        {
            BlockCarve.Plan b = p.Blocks!;
            string emptied = $"{Units3(b.Emptied)} of blocks";
            if (b.Pieces.Count == 0) parts.Add(will ? $"empty {emptied}, all still blocks" : $"{emptied} emptied, all still blocks");
            else
            {
                int k = b.Pieces.Count;
                string bent = b.Bent.Count > 0
                    ? $"; {b.Bent.Count} bent block{(b.Bent.Count == 1 ? "" : "s")} {(b.Bent.Count == 1 ? "is" : "are")} never split, so {(b.Bent.Count == 1 ? "it was" : "they were")} made whole free solids (the biggest {b.BentBiggest * BlockWorld.Unit:0.##} units)"
                    : "";
                parts.Add($"{(will ? $"empty {emptied} (of {Units3(b.Converted)} converted)" : $"{emptied} emptied (of {Units3(b.Converted)} converted)")}; the edge of the cut {(will ? "will be" : "is now")} {k} free solid{(k == 1 ? "" : "s")}: block tools don't reshape those, the solid tools do (Merge solids back, Convert to blocks){bent}");
            }
        }
        return string.Join("; ", parts);
    }

    static string Units3(double v) => v < 0.0005 ? "0 cubic units" : $"{v:0.###} cubic unit{(Math.Abs(v - 1) < 1e-6 ? "" : "s")}";

    string CarveHint
    {
        get
        {
            CarvePlan? p = CarvePreviewPlan();
            if (p == null) return "CARVE WITH A SOLID:   aim at the cutting free solid   click: carve with it   Shift+click: pick the solids to cut (else every solid it overlaps)   Esc = done";
            if (!CarveOk(p)) return $"CARVE REFUSED:   {p.Why}   (nothing changes)   Esc = done";
            if (p.CutsBlocks)
                return $"CARVE:   click: {CarveWhat(p, will: true)}   red = what goes   orange = the cutter (it stays)   Shift+click: pick the solids to cut (blocks left alone)   Esc = done";
            string what = p.FromPicks ? $"the {p.Cuts.Count} picked solid{(p.Cuts.Count == 1 ? "" : "s")}" : $"{p.Cuts.Count} solid{(p.Cuts.Count == 1 ? "" : "s")} it overlaps";
            string gone = p.Removed > 0 ? $" ({p.Removed} inside it removed)" : "";
            return $"CARVE:   click: cut {what} into {p.Pieces} piece{(p.Pieces == 1 ? "" : "s")}{gone}   red = what goes   orange = the cutter (it stays)   Shift+click: pick the solids to cut   Esc = done";
        }
    }

    readonly List<float> _carveLines = new();

    void CarvePreview(List<float> lines)
    {
        JoinPreviewLines(lines);   // a warned join's shape (Join.cs), drawn the same way
        if (CarvePreviewPlan() is not CarvePlan p) return;
        SolidEdgeLines(lines, p.Cutter, CarveCutterCol);
        foreach ((Vector3 a, Vector3 b) in p.Gone) Line(lines, a, b, CarveCol);
        if (p.Blocker != null) SolidEdgeLines(lines, p.Blocker, CarveBlockCol);
    }

    // drawn after the other lines: the part that goes is inside the target and the cutter's edges are under the hover
    // outline, so (as the picked object's links, SelectLines) faint through the walls, then bright where in view
    void CarvePreviewDraw()
    {
        _carveLines.Clear();
        CarvePreview(_carveLines);
        if (_carveLines.Count == 0) return;
        GLES30.GlDisable(GLES30.GlDepthTest);
        GLES30.GlEnable(GLES30.GlBlend);
        GLES30.GlBlendFunc(GLES30.GlSrcAlpha, GLES30.GlOneMinusSrcAlpha);
        GLES30.GlUniform1f(_uAlpha, 0.45f);
        DrawLines(_carveLines);
        GLES30.GlUniform1f(_uAlpha, 1);
        GLES30.GlDisable(GLES30.GlBlend);
        GLES30.GlEnable(GLES30.GlDepthTest);
        DrawLines(_carveLines);
    }

    // ---- script ----

    // carveperf: plan time a frame with the tool on (the cache) and the plan's own cost, at the map's solid count
    public string CarvePerf()
    {
        MapMarker? cutter = CarveAimed() ?? _picked;
        if (cutter == null || !cutter.IsSolid) return "carveperf: aim at or pick a solid";
        const int frames = 120;
        int plansWas = CarvePlans;
        long t0 = Stopwatch.GetTimestamp();
        var lines = new List<float>();
        string tool = ClickTool;
        ClickTool = "carve with a solid (click)";
        MapMarker? sel = _selShape;
        _selShape = cutter;
        for (int f = 0; f < frames; f++)
        {
            lines.Clear();
            CarvePreview(lines);
            _ = CarveHint;
        }
        double on = Stopwatch.GetElapsedTime(t0).TotalMilliseconds / frames;
        int plans = CarvePlans - plansWas;
        _carvePlan = null;
        long t1 = Stopwatch.GetTimestamp();
        CarvePlan fresh = PlanCarve(cutter);
        double once = Stopwatch.GetElapsedTime(t1).TotalMilliseconds;
        ClickTool = "paint the face";
        long t2 = Stopwatch.GetTimestamp();
        for (int f = 0; f < frames; f++)
        {
            lines.Clear();
            CarvePreview(lines);
        }
        double off = Stopwatch.GetElapsedTime(t2).TotalMilliseconds / frames;
        ClickTool = tool;
        _selShape = sel;
        return $"carveperf: {SolidCount(_doc.Markers)} solids, cutter {ObjectName(cutter)}: tool on {on:0.####} ms a frame ({plans} plan{(plans == 1 ? "" : "s")} in {frames} frames), off {off:0.####} ms; one plan (after an edit) {once:0.###} ms, {fresh.Cuts.Count} cuts, {fresh.Pieces} pieces"
            + (fresh.Blocks is { } b ? $"; blocks: {b.Boxes.Count} boxes + {b.Bent.Count} bent, {b.Pieces.Count} new solids, {b.Converted:0.###} converted{(b.Why != null ? " REFUSED " + b.Why : "")}" : "");
    }
}
