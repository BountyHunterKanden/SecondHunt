using System;
using System.Collections.Generic;
using System.Linq;
using MphRecomp.Arenas.Editor;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// Brush tools B1 (docs/MAP_EDITOR.md 4c, owner 2026-11-26): free solids beside the blocks, and Object snap.
// - A free solid is shape kind 4 (MapMarker.Faces, SolidMesher): Y places a box of it like any shape (on the aimed floor, or
//   filling the area's 3D box); a wedge's or cylinder's panel turns it into one ("Make it a free solid", the only way in:
//   the panel's Shape row never reaches it). It is picked, dragged, turned, copied, layered and undone like a shape.
// - The wheel on a solid pushes the aimed face one grid step along its own main axis (a face on the grid stays on it, a
//   slanted one moves parallel); Shift+wheel sizes all of it, Ctrl+wheel turns it. A push that would close the face off,
//   take away another face or leave it thinner than SolidMesher.MinThick is refused (no undo step).
// - Picked, a click with the paint tool paints the aimed face (V brushes its surface); the panel's "Use the paint
//   texture" does every face.
// - BUILD > Slice a solid: a click tool. Slice line "two clicks" = the cut runs through both spots and straight away from
//   the camera; "level" / "upright" = one click, a flat cut at that height / an upright one facing the camera (snapped
//   to X or Z). It cuts the picked solids (Shift+click picks too), else the aimed one, into two pieces (always both; X
//   deletes the one not wanted). A miss or a sliver (a piece under MinThick) is refused with no undo step.
// - Object snap (BUILD > SIZES, on by default; owner 2026-11-26 [167bcf20]): every placed or dragged thing's spot snaps to
//   the grid size shown on screen along the aimed face (a shape's box corner, so it sits flush with blocks); off = the
//   exact aim, as before.
public sealed partial class MapEditorScreen
{
    public const int SolidMax = 512;
    int _sliceLine;                       // 0 two clicks, 1 level, 2 upright
    Vector3? _sliceA;                     // the two-click slice's first spot
    public static readonly string[] SliceLines = { "two clicks (any angle)", "one click, level", "one click, upright" };
    public bool ObjectSnap { get; set; } = true;
    static readonly Vector3 SliceCol = new(1f, 0.3f, 0.3f);

    bool SliceTool => ClickTool.StartsWith("slice a solid", StringComparison.Ordinal);
    public string SnapName => ObjectSnap ? $"on ({Grids[_gridIndex] * BlockWorld.Unit:0.##} grid)" : "off (exact)";

    public void ToggleObjectSnap()
    {
        ObjectSnap = !ObjectSnap;
        Say(ObjectSnap ? $"Object snap on: things you place or drag land on the {Grids[_gridIndex] * BlockWorld.Unit:0.##} grid (the grid size, [ ])"
            : "Object snap off: things land exactly where you aim", 5);
    }

    float SnapStep => Grids[_gridIndex] * BlockWorld.Unit;

    // the aimed spot as a placed or dragged thing lands on it (Object snap on: on the grid along the aimed face)
    Vector3 Spot => SnapSpot(_hitPoint, _selAxis);

    // a spot on the grid along the face it is on (the face's own axis left as it is); unchanged with snap off
    Vector3 SnapSpot(Vector3 p, int axis)
    {
        if (!ObjectSnap) return p;
        float g = SnapStep;
        Vector3 s = p;
        for (int k = 0; k < 3; k++)
        {
            if (k != axis) s[k] = BlockWorld.Origin[k] + MathF.Round((p[k] - BlockWorld.Origin[k]) / g) * g;
        }
        return s;
    }

    // a shape's spot moved so its box's low corner is on the grid along the face (a 2-wide box lies on the cell lines)
    Vector3 SnapShape(MapMarker m, Vector3 at, int axis)
    {
        if (!ObjectSnap) return at;
        (Vector3 lo, _) = ShapeMesher.Bounds(m);
        Vector3 off = lo - new Vector3(m.X, m.Y, m.Z);
        return SnapBeside(m, at, axis, SnapSpot(at + off, axis) - off);   // flush against a shape beside it, else the grid (Magnet.cs)
    }

    static int SolidCount(IEnumerable<MapMarker> ms) => ms.Count(m => m.IsSolid);
    static int PresetCount(IEnumerable<MapMarker> ms) => ms.Count(m => m.Kind == MapMarker.Shape && !m.IsSolid);

    // ---- face push (the wheel) ----

    void SolidWheel(MapMarker m, Vector3 hit, Vector3 hitNormal, int dir)
    {
        int fi = SolidMesher.FaceAt(m, hit, hitNormal);
        if (fi < 0 || m.Faces == null) return;
        (Vector3d n, _) = SolidMesher.Plane(m.Faces[fi]);
        Vector3d abs = new(Math.Abs(n.X), Math.Abs(n.Y), Math.Abs(n.Z));
        int k = abs.Y >= abs.X && abs.Y >= abs.Z ? 1 : abs.X >= abs.Z ? 0 : 2;
        var step = Vector3d.Zero;
        step[k] = SnapStep * dir * Math.Sign(n[k]);
        List<SolidFace> faces = m.Faces.Select(f => f.Clone()).ToList();
        SolidFace f = faces[fi];
        for (int q = 0; q < 3; q++)
        {
            f.P[q * 3] += (float)step.X; f.P[q * 3 + 1] += (float)step.Y; f.P[q * 3 + 2] += (float)step.Z;
        }
        if (PushRefused(faces, fi) is string why)
        {
            Say($"free solid: {why}", 5);
            return;
        }
        (byte[]? before, long v) = BeginEdit(false);
        m.Faces = faces;
        SolidMesher.Normalize(m);
        _markerVersion++;
        EndEdit(before, v, false, "push a solid's face");
        Say($"free solid: face {(dir > 0 ? "out" : "in")} {SnapStep:0.##} ({m.SX:0.##} x {m.SY:0.##} x {m.SZ:0.##}; the grid size [ ] sets the step)", 4);
    }

    // why these faces (face fi just pushed) are no good, or null (shared with B2's face drag: SolidDrag.PushRefused)
    static string? PushRefused(List<SolidFace> faces, int fi) => SolidDrag.PushRefused(faces, fi);

    // a solid's size row / Shift+wheel: its faces scaled along its own axes about the middle of its bottom
    static void ScaleSolid(MapMarker m, Vector3 now)
    {
        if (m.Faces == null) return;
        Vector3 k = new(m.SX > 0 ? now.X / m.SX : 1, m.SY > 0 ? now.Y / m.SY : 1, m.SZ > 0 ? now.Z / m.SZ : 1);
        foreach (SolidFace f in m.Faces)
        {
            for (int q = 0; q < 3; q++)
            {
                f.P[q * 3] *= k.X; f.P[q * 3 + 1] *= k.Y; f.P[q * 3 + 2] *= k.Z;
            }
        }
        SolidMesher.Normalize(m);
    }

    // ---- paint and surface on one face ----

    int _paintFace = -1;   // a paint click on the picked solid: this face is painted when the click lets go without a drag

    // the paint click on the picked solid: face fi takes the paint texture (auto / the checker: the solid's own again)
    void PaintSolidFace(MapMarker m, int fi)
    {
        if (!m.IsSolid || fi < 0 || fi >= m.Faces!.Count) return;
        int tex = ShapeTex;
        if (m.Faces[fi].Tex == tex)
        {
            Say(tex == 0 ? "this face has the solid's own texture: pick a texture with , and . (or PAINT > Texture) to paint it"
                : $"this face is {PaintName} already: pick another texture with , and . (or PAINT > Texture)", 4);
            return;
        }
        (byte[]? before, long v) = BeginEdit(false);
        m.Faces[fi].Tex = tex;
        _markerVersion++;
        EndEdit(before, v, false, "paint a solid's face");
        Say(tex == 0 ? "this face takes the solid's own texture again" : $"face painted {PaintName} (the panel's Use the paint texture does every face)", 4);
    }

    // V on a solid's face: its own surface / grip (the brush's)
    bool BrushSolidFace()
    {
        if (_selShape is not MapMarker m || !m.IsSolid) return false;
        int fi = SolidMesher.FaceAt(m, _hitPoint, _hitNormal);
        if (fi < 0) return false;
        (string _, string shortName, byte brush, Vector3 _, int grip) = Surfaces[_surf];
        (byte[]? before, long v) = BeginEdit(false);
        SolidFace f = m.Faces![fi];
        if (grip >= 0) f.Grip = grip;
        else
        {
            f.Surf = brush;
            if (brush == 0) f.Grip = null;
        }
        _markerVersion++;
        EndEdit(before, v, false, "surface a solid's face");
        Say($"this face: {shortName}" + (_showSurf ? "" : " (F8 shows every surface; it works when you PLAY)"));
        return true;
    }

    // ---- B4: tiling and texture nudge on one face (the block tools' keys; a face carved out of blocks keeps the blocks') ----

    // the aimed face of the aimed free solid, or -1
    int AimedSolidFace(out MapMarker? m)
    {
        m = _selShape is MapMarker s && s.IsSolid ? s : null;
        return m == null ? -1 : SolidMesher.FaceAt(m, _hitPoint, _hitNormal);
    }

    // the library texture a solid face shows (its own, the solid's, else automatic by its world facing)
    TextureLibrary.Entry? SolidFaceEntry(MapMarker m, SolidFace f)
    {
        int id = f.Tex != 0 ? f.Tex : m.Tex;
        if (id == 0)
        {
            (Vector3d n, _) = SolidMesher.Plane(f);
            id = TextureLibrary.AutoFor(Vector3.Transform(SolidMesher.F(n), SolidMesher.Turn(m)));
        }
        return _textures?.Get(id);
    }

    // Ctrl+= / Ctrl+-: the aimed solid face (Shift: every face of the solid) tiles bigger or smaller, as a block face
    void StepSolidFaceTiling(int step, bool whole)
    {
        if (_textures == null)
        {
            Say("tiling needs textures (import the game first)");
            return;
        }
        int fi = AimedSolidFace(out MapMarker? m);
        if (m == null || fi < 0)
        {
            Say("aim at a face of the free solid to tile it");
            return;
        }
        float shown = -1;
        (byte[]? before, long v) = BeginEdit(false);
        for (int i = 0; i < m.Faces!.Count; i++)
        {
            if (!whole && i != fi) continue;
            SolidFace f = m.Faces[i];
            if (SolidFaceEntry(m, f) is not TextureLibrary.Entry e) continue;
            float scale = TextureLibrary.StepScale(BlockMesher.FaceScale(e, f.Tile), step);
            if (i == fi || shown < 0) shown = scale;
            f.Tile = MathF.Abs(scale - e.Scale) < 0.001f ? 0 : Array.FindIndex(TextureLibrary.ScaleSteps, x => MathF.Abs(x - scale) < 0.001f) + 1;
        }
        _markerVersion++;
        EndEdit(before, v, false, "face tiling");
        Say(shown < 0 ? "nothing to tile there" : $"{(whole ? "this solid" : "this face")}: one repeat covers {shown:0.##} units");
    }

    // Alt+arrows / Alt+, . / Alt+Home on the aimed solid face: its texture nudge, packed as BlockMesher.Nudge
    void NudgeSolidFace(int du, int dv, int turn, bool reset)
    {
        int fi = AimedSolidFace(out MapMarker? m);
        if (m == null || fi < 0)
        {
            Say("aim at a face of the free solid to nudge its texture");
            return;
        }
        SolidFace f = m.Faces![fi];
        int su = (sbyte)(f.Uv & 0xFF), sv = (sbyte)((f.Uv >> 8) & 0xFF), q = (f.Uv >> 16) & 3;
        if (reset) (su, sv, q) = (0, 0, 0);
        else (su, sv, q) = ((sbyte)(su + du), (sbyte)(sv + dv), (q + turn) & 3);
        (byte[]? before, long v) = BeginEdit(false);
        f.Uv = (byte)su | (byte)sv << 8 | q << 16;
        _markerVersion++;
        EndEdit(before, v, false, reset ? "texture nudge reset" : "texture nudge");
        Say(reset ? "this face: its texture is back in place"
            : $"this face: texture shifted {su}, {sv} texels, turned {q * 90} deg   (Alt+arrows shift, Alt+, / . turn, Alt+Home resets)", 5);
    }

    // ---- making one ----

    // the panel's "Make it a free solid" on a wedge or a cylinder: the same look, now with faces of its own
    bool MakeSolid(MapMarker m)
    {
        if (m.IsSolid) return true;
        if (SolidCount(_doc.Markers) >= SolidMax)
        {
            Say($"that's the most free solids a map can have ({SolidMax}); X deletes one");
            return true;
        }
        if (SolidMesher.FromShape(m) is not List<SolidFace> faces)
        {
            Say(m.Bend != null ? "straighten it first (bent edges aren't flat faces)" : "only a wedge or a cylinder is one solid piece", 5);
            return true;
        }
        (byte[]? before, long v) = BeginEdit(false);
        m.ItemType = MapMarker.ShapeSolid;
        m.Faces = faces;
        SolidMesher.Normalize(m);
        _markerVersion++;
        EndEdit(before, v, false, "make a free solid");
        Say("now a free solid: wheel pushes a face, BUILD > Slice a solid cuts it, a click paints one face", 6);
        return true;
    }

    // the panel's "Convert to blocks" on a solid (the convert imports and elements use, at the grid size shown)
    void ConvertSolid(MapMarker m)
    {
        int g = Grids[_gridIndex];
        var tris = new List<BlockMesher.Tri>();
        SolidMesher.Add(tris, m, 0, _textures);
        List<BlockWorld.SourceTri> src = tris.Select(t => new BlockWorld.SourceTri(t.A, t.B, t.C, t.Tex, t.Surf, t.Grip)).ToList();
        long cells = BlockWorld.ConvertCells(src, g);
        if (cells > ConvertCellsMax)
        {
            Say($"the solid is {cells:N0} cells at grid {g * BlockWorld.Unit:0.##}: too many, pick a bigger grid (at most {ConvertCellsMax:N0})", 6);
            return;
        }
        (byte[]? before, long v) = BeginEdit(false);
        int made = _world.Convert(src, g);
        if (made > 0)
        {
            _doc.Markers.Remove(m);
            _picked = null;
            _hover = null;
            _markerVersion++;
        }
        EndEdit(before, v, false, "convert a solid to blocks");
        Remesh();
        Say(made == 0 ? "no blocks came out (outside the world, or thinner than the grid); the solid stays"
            : $"converted: {made:N0} blocks at grid {g * BlockWorld.Unit:0.##}, the solid removed (Ctrl+Z undoes)", 6);
    }

    // ---- slice ----

    // what a slice cuts: the picked solids, else the aimed one
    List<MapMarker> SliceTargets()
    {
        List<MapMarker> picked = PickedAll().Where(m => m.IsSolid && Shown(m)).ToList();
        if (picked.Count > 0) return picked;
        return _selShape is MapMarker s && s.IsSolid ? new List<MapMarker> { s } : new List<MapMarker>();
    }

    public void ChooseSliceLine(int k)
    {
        _sliceLine = (k % SliceLines.Length + SliceLines.Length) % SliceLines.Length;
        _sliceA = null;
        Say($"slice: {SliceLines[_sliceLine]}", 4);
    }

    public int SliceLine => _sliceLine;

    // the camera's flat forward snapped to X or Z (an upright cut faces it)
    Vector3 FlatForward()
    {
        var f = new Vector3(MathF.Sin(_yaw), 0, -MathF.Cos(_yaw));
        return MathF.Abs(f.X) >= MathF.Abs(f.Z) ? new Vector3(MathF.Sign(f.X), 0, 0) : new Vector3(0, 0, MathF.Sign(f.Z));
    }

    // the cut's three world points for the current aim (null = not ready); with two clicks, b is the aim until the second click
    // Object snap puts the spot on the grid, but a snapped cut that would miss every target or leave a sliver (aimed near a
    // solid's edge: the grid line is its face) uses the exact aim instead, so the preview never just vanishes
    (Vector3 A, Vector3 B, Vector3 C)? SlicePlane(Vector3 dir)
    {
        if (!_hasSel) return null;
        (Vector3 A, Vector3 B, Vector3 C)? snapped = SlicePlaneAt(SnapSpot(_hitPoint, _selAxis), dir);
        if (!ObjectSnap || snapped is not { } p || Cuts(p)) return snapped;
        return SlicePlaneAt(_hitPoint, dir) is { } exact && Cuts(exact) ? exact : snapped;
    }

    (Vector3 A, Vector3 B, Vector3 C)? SlicePlaneAt(Vector3 at, Vector3 dir)
    {
        if (_sliceLine == 1) return (at, at + Vector3.UnitZ, at + Vector3.UnitX);   // normal +Y
        if (_sliceLine == 2)
        {
            Vector3 n = FlatForward();
            Vector3 u = Vector3.Cross(Vector3.UnitY, n);
            return (at, at + u, at + Vector3.UnitY);
        }
        if (_sliceA is not Vector3 a || (at - a).LengthSquared < 1e-4f) return null;
        return (a, at, a + dir);
    }

    // does the plane cut at least one of the slice targets (into two pieces, neither a sliver)
    bool Cuts((Vector3 A, Vector3 B, Vector3 C) plane) => SliceTargets().Any(m => SolidMesher.Split(m.Faces!,
        SolidMesher.D(SolidMesher.ToLocal(m, plane.A)), SolidMesher.D(SolidMesher.ToLocal(m, plane.B)), SolidMesher.D(SolidMesher.ToLocal(m, plane.C)), out _) != null);

    Vector3 _sliceDir = -Vector3.UnitZ;   // the aim ray's direction this frame (a two-click cut runs along it)

    // once a frame: the tool's aim, its click; leaving the tool forgets a first spot
    void UpdateSlice(EditorInput i)
    {
        if (!SliceTool)
        {
            _sliceA = null;
            return;
        }
        _sliceDir = AimRay(i).Item2;
        if (i.SliceClick) SliceClick(i);
    }

    string SliceHint
    {
        get
        {
            int n = SliceTargets().Count;
            string what = n == 0 ? "aim at a free solid (or pick solids first: click, Shift+click)" : n == 1 ? "cuts the aimed / picked solid" : $"cuts the {n} picked solids";
            string how = _sliceLine != 0 ? "click: cut there" : _sliceA == null ? "click: the cut's first spot" : "click: the second spot (the cut runs through both, away from you)";
            return $"SLICE ({SliceLines[_sliceLine]}):   {how}   {what}   red = the cut   Esc = done";
        }
    }

    void SliceClick(EditorInput i)
    {
        if (!_hasSel)
        {
            Say("slice: click a spot on a solid (or on a block face beside it)");
            return;
        }
        if (_sliceLine == 0 && _sliceA == null)
        {
            if (SliceTargets().Count == 0)
            {
                Say("slice: aim at a free solid (or pick the solids to cut first)", 5);
                return;
            }
            _sliceA = SnapSpot(_hitPoint, _selAxis);
            Say("slice: now click the second spot (the cut runs through both, straight away from you)", 5);
            return;
        }
        (_, Vector3 d) = AimRay(i);
        if (SlicePlane(d) is not { } plane)
        {
            _sliceA = null;
            Say("slice: click a second spot away from the first");
            return;
        }
        SliceAt(plane);
    }

    // the cut's outline on each solid it will cut, and the first spot
    void SlicePreview(List<float> lines)
    {
        if (!SliceTool) return;
        if (_sliceA is Vector3 a) CubeLines(lines, a - new Vector3(0.08f), a + new Vector3(0.08f), SliceCol);
        if (SlicePlane(_sliceDir) is not var (pa, pb, pc)) return;
        if (_sliceA is Vector3 a2) Line(lines, a2, pb, SliceCol);
        foreach (MapMarker m in SliceTargets())
        {
            Vector3d la = SolidMesher.D(SolidMesher.ToLocal(m, pa)), lb = SolidMesher.D(SolidMesher.ToLocal(m, pb)), lc = SolidMesher.D(SolidMesher.ToLocal(m, pc));
            if (SolidMesher.Split(m.Faces!, la, lb, lc, out _) is not var (fa, _)) continue;
            int cut = fa.Count - 1;
            foreach ((List<Vector3d> poly, int f) in SolidMesher.Polygons(fa))
            {
                if (f != cut) continue;
                for (int k = 0; k < poly.Count; k++)
                {
                    Line(lines, SolidMesher.ToWorld(m, SolidMesher.F(poly[k])), SolidMesher.ToWorld(m, SolidMesher.F(poly[(k + 1) % poly.Count])), SliceCol);
                }
            }
        }
    }

    // a solid's outline (its real edges, not the box)
    static void SolidEdgeLines(List<float> lines, MapMarker m, Vector3 c)
    {
        foreach ((Vector3 a, Vector3 b) in SolidMesher.Edges(m)) Line(lines, a, b, c);
    }

    // the script's slice=<line>;x;y;z[;x2;y2;z2]: a cut of the picked (else nearest) solids, as the tool would make it
    public void ScriptSlice(int line, Vector3 p, Vector3? q, Vector3 dir)
    {
        _sliceLine = Math.Clamp(line, 0, SliceLines.Length - 1);
        _hasSel = true;
        _hitPoint = p;
        _selAxis = 1;
        if (_selShape == null || !_selShape.IsSolid) _selShape = _doc.Markers.Where(m => m.IsSolid).MinBy(m => (MarkerPos(m) - p).Length);
        if (_sliceLine == 0)
        {
            _sliceA = p;
            _hitPoint = q ?? p;
        }
        (Vector3 A, Vector3 B, Vector3 C)? plane = SlicePlane(dir);
        if (plane == null) { Say("slice: no plane"); return; }
        _sliceA = _sliceLine == 0 ? p : null;
        SliceAt(plane.Value);
    }

    // cut the slice targets along the plane through three world points: each in two (one undo step), or refused
    void SliceAt((Vector3 A, Vector3 B, Vector3 C) plane)
    {
        (Vector3 pa, Vector3 pb, Vector3 pc) = plane;
        _sliceA = null;
        List<MapMarker> targets = SliceTargets();
        if (targets.Count == 0)
        {
            Say("slice: aim at a free solid (or pick the solids to cut first)", 5);
            return;
        }
        if (SolidCount(_doc.Markers) + targets.Count > SolidMax)
        {
            Say($"that's the most free solids a map can have ({SolidMax}); X deletes one");
            return;
        }
        var cuts = new List<(MapMarker M, List<SolidFace> A, List<SolidFace> B)>();
        string? why = null;
        foreach (MapMarker m in targets)
        {
            Vector3d la = SolidMesher.D(SolidMesher.ToLocal(m, pa)), lb = SolidMesher.D(SolidMesher.ToLocal(m, pb)), lc = SolidMesher.D(SolidMesher.ToLocal(m, pc));
            if (SolidMesher.Split(m.Faces!, la, lb, lc, out string? no) is var (fa, fb)) cuts.Add((m, fa, fb));
            else why ??= no;
        }
        if (cuts.Count == 0)
        {
            Say($"slice refused: {why}", 5);
            return;
        }
        (byte[]? before, long v) = BeginEdit(false);
        foreach ((MapMarker m, List<SolidFace> fa, List<SolidFace> fb) in cuts)
        {
            MapMarker other = m.Clone();
            m.Faces = fa;
            other.Faces = fb;
            SolidMesher.Normalize(m);
            SolidMesher.Normalize(other);
            _doc.Markers.Insert(_doc.Markers.IndexOf(m) + 1, other);
            _marksBefore?.Add(other);   // live mirror: a slice isn't repeated on the other side (only new placings are)
        }
        _markerVersion++;
        EndEdit(before, v, false, cuts.Count == 1 ? "slice a solid" : "slice solids");
        string left = cuts.Count < targets.Count ? $" ({targets.Count - cuts.Count} not cut: {why})" : "";
        Say($"sliced {cuts.Count} solid{(cuts.Count == 1 ? "" : "s")} in two{left}: click a piece and X deletes the one you don't want", 6);
    }
}
