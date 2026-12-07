using System;
using System.Collections.Generic;
using System.Linq;
using MphRecomp.Arenas.Editor;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// Q5 SHAPES + PANELS (docs/MAP_EDITOR.md 10b): Y puts a shape of the chosen preset (Shift+Y: the next preset) on the aimed
// floor, turned to rise away from the camera, or, with an area selected, fills the area's 3D box (Alt+wheel gives it a
// depth; with no depth: the area and 2 units out from it). The presets: a wedge (a ramp block), a cylinder (a pillar), an
// arch (a curved doorway) and stairs. A shape is a marker (ShapeMesher builds its triangles), so it is drawn, lit, collided
// and compiled like the blocks but stays its own object: pick it (click it) to change its preset, size, turn (15 degree
// steps on all three axes), sides / pieces / steps, texture and surface; drag it to move it; X deletes it. Panels: BUILD >
// Panel, drag a rectangle on a face and the cells in front of it get a thin slab of the chosen thickness (BlockWorld.Panel).
public sealed partial class MapEditorScreen
{
    int _shapeType, _panelThick = 1;
    public const int ShapeMax = 64;
    const float ShapeOut = 2;              // a shape put on an area with no depth: this far out from it
    static readonly int[] PanelThicks = { 1, 2, 3, 4, 6, 12 };   // in 24ths of a cell
    static readonly Vector3 ShapeCol = new(0.95f, 0.75f, 0.35f);

    static readonly string[] ShapeHelp =
    {
        "a ramp block: rises toward its far end",
        "a pillar: its sides set how round",
        "a wall with a curved doorway",
        "a flight of steps",
        "a box with faces of its own: the wheel pushes one, BUILD > Slice a solid cuts it",
    };

    static string ShapeName(int type) => MapMarker.ShapeNames[Math.Clamp(type, 0, MapMarker.ShapeTypes - 1)];

    // the size a shape put on a floor starts at (width, height, depth: its own X, Y, Z)
    static Vector3 ShapeStartSize(int type) => type switch
    {
        MapMarker.ShapeCylinder => new(2, 3, 2),
        MapMarker.ShapeArch => new(4, 4, 1),
        MapMarker.ShapeStairs => new(2, 2, 3),
        _ => new(2, 2, 2),
    };

    // the quarter turn that points a shape's +Z (a wedge's high end, the stairs' top) the way the camera looks
    float ShapeYaw()
    {
        float quarter = MathF.PI / 2;
        float yaw = MathF.Round((MathF.PI - _yaw) / quarter) * quarter;
        return (yaw % MathF.Tau + MathF.Tau) % MathF.Tau;
    }

    // a shape's own texture: the paint texture unless that is auto or the checker (then auto by direction)
    int ShapeTex => _paintTex == TextureLibrary.Plain ? 0 : _paintTex;

    void PlaceShape()
    {
        bool solid = _shapeType == MapMarker.ShapeSolid;
        if (solid ? SolidCount(_doc.Markers) >= SolidMax : PresetCount(_doc.Markers) >= ShapeMax)
        {
            Say(solid ? $"that's the most free solids a map can have ({SolidMax}); X deletes one"
                : $"that's the most shapes a map can have ({ShapeMax}, free solids not counted); X deletes one");
            return;
        }
        float yaw = ShapeYaw();
        bool across = MathF.Abs(MathF.Sin(yaw)) > 0.5f;   // a quarter turn: its X runs along the world's Z
        var mk = new MapMarker { Kind = MapMarker.Shape, ItemType = _shapeType, Yaw = yaw, Tex = ShapeTex };
        if (_hasArea && !_dragging)
        {
            DepthBox(out Vector3i min, out Vector3i max);
            Vector3 lo = BlockWorld.ToWorld(min), hi = BlockWorld.ToWorld(max + new Vector3i(_areaG));
            if (_areaDepth == 0)
            {
                float face = _areaSide == 1 ? hi[_areaAxis] : lo[_areaAxis];
                lo[_areaAxis] = _areaSide == 1 ? face : face - ShapeOut;
                hi[_areaAxis] = _areaSide == 1 ? face + ShapeOut : face;
            }
            Vector3 size = hi - lo;
            mk.X = lo.X + size.X / 2; mk.Y = lo.Y; mk.Z = lo.Z + size.Z / 2;
            (mk.SX, mk.SY, mk.SZ) = across ? (size.Z, size.Y, size.X) : (size.X, size.Y, size.Z);
        }
        else if (_hasSel && _selAxis == 1 && _selSide == 1)
        {
            Vector3 size = ShapeStartSize(_shapeType);
            (mk.X, mk.Y, mk.Z) = (_hitPoint.X, _hitPoint.Y, _hitPoint.Z);
            (mk.SX, mk.SY, mk.SZ) = (size.X, size.Y, size.Z);
            (mk.X, mk.Y, mk.Z) = SnapShape(mk, _hitPoint, 1);   // Object snap: its box corner on the grid
        }
        else
        {
            Say("shapes: aim at a floor and press Y, or select an area first (F) and the shape fills its 3D box");
            return;
        }
        if (solid)
        {
            mk.Faces = SolidMesher.Box(new Vector3(mk.SX, mk.SY, mk.SZ));
            SolidMesher.Normalize(mk);
        }
        (byte[]? before, long v) = BeginEdit(false);
        _doc.Markers.Add(mk);
        _markerVersion++;
        EndEdit(before, v, false, "place a shape");
        Say($"{ShapeName(_shapeType)} placed, {mk.SX:0.#} x {mk.SY:0.#} x {mk.SZ:0.#}: {ShapeHelp[_shapeType]} (click it to size, turn or texture it)", 6);
    }

    // the script's shape=type;x;y;z;w;h;d;yaw: a shape of that preset, bottom centre x y z, that size, turned yaw degrees
    public void AddShape(int type, Vector3 bottom, Vector3 size, float yawDeg)
    {
        type = Math.Clamp(type, 0, MapMarker.ShapeTypes - 1);
        (byte[]? before, long v) = BeginEdit(false);
        var mk = new MapMarker { Kind = MapMarker.Shape, ItemType = type, X = bottom.X, Y = bottom.Y, Z = bottom.Z,
            SX = size.X, SY = size.Y, SZ = size.Z, Yaw = yawDeg * MathF.PI / 180, Tex = ShapeTex };
        if (type == MapMarker.ShapeSolid)
        {
            mk.Faces = SolidMesher.Box(size);
            SolidMesher.Normalize(mk);
        }
        _doc.Markers.Add(mk);
        _markerVersion++;
        EndEdit(before, v, false, "place a shape");
        Say($"{ShapeName(type)} placed");
    }

    // test runs (mmscript spawn=x;y;z;yaw): a start point anywhere, e.g. in the air over a shape, to check its collision
    public void AddStart(Vector3 at, float yawDeg)
    {
        (byte[]? before, long v) = BeginEdit(false);
        _doc.Markers.Add(new MapMarker { Kind = MapMarker.Spawn, X = at.X, Y = at.Y, Z = at.Z, Yaw = MathHelper.DegreesToRadians(yawDeg) });
        _markerVersion++;
        EndEdit(before, v, false, "place a start point");
    }

    // ---- the mesh: shapes are drawn with the blocks, so a shape change remeshes ----

    int _shapeKey;
    List<(MapMarker M, List<BlockMesher.Tri> Tris)>? _shapeHit;   // each shape's triangles for the cursor (built when needed)

    int _shapeIds;

    // which shape and mesh objects the map holds (not what they are): the hit lists keep references to them
    int ShapeIds()
    {
        var h = new HashCode();
        foreach (MapMarker m in _doc.Markers)
        {
            if (m.Kind is MapMarker.Shape or MapMarker.Mesh) h.Add(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(m));
        }
        return h.ToHashCode();
    }

    int ShapeKey()
    {
        var h = new HashCode();
        foreach (MapMarker m in _doc.Markers)
        {
            if (m.Kind == MapMarker.Decal) { DecalKey(ref h, m); continue; }   // Q6: decals are drawn with the blocks too
            if (m.Kind == MapMarker.Mesh) { MeshKey(ref h, m); continue; }   // E7a: and imported meshes
            if (m.Kind != MapMarker.Shape) continue;
            h.Add(m.ItemType); h.Add(m.X); h.Add(m.Y); h.Add(m.Z); h.Add(m.SX); h.Add(m.SY); h.Add(m.SZ);
            h.Add(m.Yaw); h.Add(m.Pitch); h.Add(m.Roll); h.Add(m.Tex); h.Add(m.Surf); h.Add(m.Grip); h.Add(m.Segments);
            if (m.Bend != null) foreach (float f in m.Bend) h.Add(f);
            if (m.Faces != null)
            {
                foreach (SolidFace f in m.Faces)
                {
                    foreach (float c in f.P) h.Add(c);
                    h.Add(f.Tex); h.Add(f.Surf); h.Add(f.Grip); h.Add(f.Tile); h.Add(f.Uv);
                }
            }
        }
        return h.ToHashCode();
    }

    // once a frame: remesh when a shape was placed, changed, moved, deleted or undone (the blocks didn't change)
    void CheckShapes()
    {
        // an undo / redo or a restored autosave swaps the markers for equal copies: same key, but the hit lists must point
        // at the new objects (else a click picks a copy that isn't in the map and the pick drops on the next frame)
        int ids = ShapeIds();
        if (ids != _shapeIds)
        {
            _shapeIds = ids;
            _shapeHit = null;
        }
        int key = ShapeKey();
        if (key == _shapeKey) return;
        _shapeKey = key;
        _shapeHit = null;
        _meshedVersion = int.MinValue;
        Remesh();
    }

    // the shape the aim ray hits first (before t = wall), how far along, and the hit face's normal. Survey batch 1: game-arena
    // elements count too (their floors take start points, pickups, a new block ...), tested only when the ray meets the
    // element's box; their faces count from either side, the normal turned towards the ray.
    (MapMarker? M, float T, Vector3 N) ShapeUnder(Vector3 o, Vector3 d, float wall, MapMarker? skip = null)
    {
        MapMarker? best = null;
        float bestT = wall;
        Vector3 bestN = Vector3.UnitY;
        foreach ((MapMarker m, List<BlockMesher.Tri> tris) in ShapeHits())
        {
            if (m == skip || !Shown(m)) continue;   // survey batch 2: a hidden layer's shape isn't there to aim at
            foreach (BlockMesher.Tri tri in tris)
            {
                float t = Intersect(o, d, tri.A, tri.B, tri.C);
                if (t > 0 && t < bestT)
                {
                    best = m;
                    bestT = t;
                    bestN = tri.Normal;
                }
            }
        }
        foreach (ElemHit e in ElementHits())
        {
            if (e.M == skip || !Shown(e.M) || !(RayBox(o, d, e.Lo, e.Hi) is float bt && bt < bestT)) continue;
            foreach ((Vector3 a, Vector3 b, Vector3 c, Vector3 n) in e.Tris)
            {
                float t = Intersect2(o, d, a, b, c);
                if (t > 0 && t < bestT)
                {
                    best = e.M;
                    bestT = t;
                    bestN = Vector3.Dot(n, d) > 0 ? -n : n;
                }
            }
        }
        return (best, bestT, bestN);
    }

    // ---- game-arena elements as aim / floor targets (survey batch 1: ShapeHits used to skip them) ----

    sealed record ElemHit(MapMarker M, Vector3 Lo, Vector3 Hi, List<(Vector3 A, Vector3 B, Vector3 C, Vector3 N)> Tris);
    List<ElemHit>? _elemHit;
    int _elemKey;

    // each placed element's solid triangles in the map and its box, rebuilt when an element is placed, moved, turned or
    // deleted (blocks and shapes don't touch it)
    List<ElemHit> ElementHits()
    {
        var h = new HashCode();
        foreach (MapMarker m in _doc.Markers)
        {
            if (m.Kind != MapMarker.Element) continue;
            h.Add(System.Runtime.CompilerServices.RuntimeHelpers.GetHashCode(m));   // an undo's copies: the list must hold them
            h.Add(m.Room); h.Add(m.Part); h.Add(m.X); h.Add(m.Y); h.Add(m.Z); h.Add(m.Yaw);
        }
        int key = h.ToHashCode();
        if (_elemHit != null && key == _elemKey) return _elemHit;
        _elemKey = key;
        _elemHit = new();
        foreach (MapMarker m in _doc.Markers)
        {
            if (m.Kind != MapMarker.Element || MapElements.Get(m) is not MapElements.Piece p) continue;
            var tris = new List<(Vector3, Vector3, Vector3, Vector3)>();
            foreach ((Vector3 a, Vector3 b, Vector3 c) in MapElements.Triangles(p, m)) tris.Add((a, b, c, Vector3.Normalize(Vector3.Cross(b - a, c - a))));
            (Vector3 lo, Vector3 hi) = MapElements.Box(p, m);
            _elemHit.Add(new ElemHit(m, lo - new Vector3(0.05f), hi + new Vector3(0.05f), tris));
        }
        return _elemHit;
    }

    // Moller-Trumbore from either side: the distance along d, or -1
    static float Intersect2(Vector3 o, Vector3 d, Vector3 a, Vector3 b, Vector3 c)
    {
        Vector3 e1 = b - a, e2 = c - a, h = Vector3.Cross(d, e2);
        float det = Vector3.Dot(e1, h);
        if (MathF.Abs(det) < 1e-9f) return -1;
        float inv = 1 / det;
        Vector3 s = o - a;
        float u = Vector3.Dot(s, h) * inv;
        if (u < 0 || u > 1) return -1;
        Vector3 q = Vector3.Cross(s, e1);
        float v = Vector3.Dot(d, q) * inv;
        if (v < 0 || u + v > 1) return -1;
        return Vector3.Dot(e2, q) * inv;
    }

    // every shape's and imported mesh's triangles (for the aim and Cast's floor / wall tests)
    List<(MapMarker M, List<BlockMesher.Tri> Tris)> ShapeHits()
    {
        if (_shapeHit == null)
        {
            _shapeHit = new();
            for (int k = 0; k < _doc.Markers.Count; k++)
            {
                if (_doc.Markers[k].Kind == MapMarker.Mesh)
                {
                    _shapeHit.Add((_doc.Markers[k], MeshHitTris(_doc.Markers[k])));   // E7a: aim at a mesh's floors like a shape's
                    continue;
                }
                if (_doc.Markers[k].Kind != MapMarker.Shape) continue;
                var tris = new List<BlockMesher.Tri>();
                ShapeMesher.Add(tris, _doc.Markers[k], k, null);
                _shapeHit.Add((_doc.Markers[k], tris));
            }
        }
        return _shapeHit;
    }

    // BUILD > Add a block / Remove a block chosen: the wheel on a shape builds blocks against it instead of shaping it
    bool BlockTool => ClickTool.StartsWith("add a block", StringComparison.Ordinal) || ClickTool.StartsWith("remove a block", StringComparison.Ordinal);

    // Pick's shape test: a shape face nearer than the blocks (before t = wall) becomes the selection, like a block face. Its
    // axis / side are the face normal's main axis, so a shape's top counts as a floor (start points, pickups, pads, lights,
    // volumes, other shapes and PLAY's start go on it) and _selCell is the grid cell just behind the hit point (a paste or a
    // new block goes in the cell in front). The shape being dragged is skipped, or it would climb onto itself.
    bool PickShape(Vector3 o, Vector3 d, float wall)
    {
        (MapMarker? m, float t, Vector3 n) = ShapeUnder(o, d, wall, _grabbing ? _picked : null);
        if (m == null) return false;
        _hasSel = true;
        _selShape = m;
        _hitPoint = o + d * t;
        _hitNormal = n;
        Vector3 abs = new(MathF.Abs(n.X), MathF.Abs(n.Y), MathF.Abs(n.Z));
        _selAxis = abs.Y >= abs.X && abs.Y >= abs.Z ? 1 : abs.X >= abs.Z ? 0 : 2;
        _selSide = n[_selAxis] > 0 ? 1 : 0;
        _selLeaf = ShapeMesher.ShapeMin;
        _selLeafSize = 0;
        _selTex = m.Tex != 0 || m.Kind == MapMarker.Mesh ? m.Tex : _textures != null ? TextureLibrary.AutoFor(n) : 0;
        if (m.IsSolid && SolidMesher.FaceAt(m, _hitPoint, n) is int fi and >= 0 && m.Faces![fi].Tex != 0) _selTex = m.Faces[fi].Tex;   // B1
        int g = Grids[_gridIndex];
        Vector3 steps = (_hitPoint - BlockWorld.Origin) / BlockWorld.Unit;
        steps[_selAxis] += _selSide == 1 ? -0.01f : 0.01f;
        _selCell = new Vector3i((int)MathF.Floor(steps.X / g) * g, (int)MathF.Floor(steps.Y / g) * g, (int)MathF.Floor(steps.Z / g) * g);
        return true;
    }

    // the wheel on a hovered shape: push / pull the aimed face (the opposite one stays put); Shift: the whole shape bigger /
    // smaller (its bottom stays); Ctrl: turn it 15 degrees
    void ShapeWheel(EditorInput i)
    {
        (Vector3 o, Vector3 d) = AimRay(i);
        float wall = _hasSel ? (_hitPoint - o).Length + 0.3f : float.MaxValue;
        (MapMarker? m, float hitT, Vector3 n) = ShapeUnder(o, d, wall);
        if (m == null || m.Kind != MapMarker.Shape) return;
        int dir = Math.Sign(i.Wheel);
        if (m.IsSolid && !i.Ctrl && !i.Shift)
        {
            SolidWheel(m, o + d * hitT, n, dir);   // B1: push the aimed face
            return;
        }
        (byte[]? before, long v) = BeginEdit(false);
        string name = ShapeName(m.ItemType).ToLowerInvariant();
        if (i.Ctrl)
        {
            m.Yaw = StepAngle(m.Yaw, dir);
            Say($"{name} turned to {Degrees(m.Yaw)}");
        }
        else if (i.Shift)
        {
            var now = new Vector3(StepShapeSize(m.SX, dir), StepShapeSize(m.SY, dir), StepShapeSize(m.SZ, dir));
            if (m.IsSolid) ScaleSolid(m, now);
            else (m.SX, m.SY, m.SZ) = (now.X, now.Y, now.Z);
            Say($"{name} {m.SX:0.##} x {m.SY:0.##} x {m.SZ:0.##}");
        }
        else
        {
            // the face's own axis (in the shape's frame) and which end of it
            Quaternion turn = ShapeMesher.Turn(m);
            Vector3 local = Vector3.Transform(n, Quaternion.Invert(turn));
            Vector3 abs = new(MathF.Abs(local.X), MathF.Abs(local.Y), MathF.Abs(local.Z));
            int k = abs.Y >= abs.X && abs.Y >= abs.Z ? 1 : abs.X >= abs.Z ? 0 : 2;
            float sg = local[k] > 0 ? 1 : -1;
            var size = new Vector3(m.SX, m.SY, m.SZ);
            float old = size[k];
            size[k] = StepShapeSize(old, dir);
            float delta = size[k] - old;
            var shift = Vector3.Zero;
            shift[k] = k == 1 ? (sg > 0 ? 0 : -delta) : sg * delta / 2;
            Vector3 w = Vector3.Transform(shift, turn);
            m.X += w.X; m.Y += w.Y; m.Z += w.Z;
            (m.SX, m.SY, m.SZ) = (size.X, size.Y, size.Z);
            Say($"{name} {m.SX:0.##} x {m.SY:0.##} x {m.SZ:0.##} (wheel: the aimed face   Shift: all of it   Ctrl: turn)");
        }
        _markerVersion++;
        EndEdit(before, v, false, "shape the shape");
    }

    // Alt+wheel on a hovered shape (no area selected): the aimed face's nearest edge moves out (wheel up) / in a quarter unit
    // along the face's own axis, both its corners, the rest of the face staying put: a box-like wedge gets a slanted side, a
    // pillar a taper, a wall a lean. The picked panel's Straighten clears every bend.
    void ShapeBend(EditorInput i, int dir)
    {
        (Vector3 o, Vector3 d) = AimRay(i);
        (MapMarker? m, float t, Vector3 n) = ShapeUnder(o, d, float.MaxValue);
        if (m == null || m.Kind != MapMarker.Shape) return;
        if (m.IsSolid)
        {
            Say("a free solid's faces stay flat: the wheel pushes a face, BUILD > Slice a solid cuts it at an angle", 5);
            return;
        }
        Quaternion inv = Quaternion.Invert(ShapeMesher.Turn(m));
        var size = new Vector3(m.SX, m.SY, m.SZ);
        Vector3 local = Vector3.Transform(n, inv);
        Vector3 abs = new(MathF.Abs(local.X), MathF.Abs(local.Y), MathF.Abs(local.Z));
        int k = abs.Y >= abs.X && abs.Y >= abs.Z ? 1 : abs.X >= abs.Z ? 0 : 2;
        bool high = local[k] > 0;
        // the hit point in the unit box (the bends left out: near enough to find the edge)
        Vector3 u = Vector3.Transform(o + d * t - new Vector3(m.X, m.Y, m.Z), inv) / size;
        static float Lo(int a) => a == 1 ? 0 : -0.5f;
        int a1 = (k + 1) % 3, a2 = (k + 2) % 3;
        (float gap, int axis, bool end)[] edges =
        {
            (u[a1] - Lo(a1), a1, false), (Lo(a1) + 1 - u[a1], a1, true), (u[a2] - Lo(a2), a2, false), (Lo(a2) + 1 - u[a2], a2, true),
        };
        (_, int e, bool eHigh) = edges.MinBy(x => x.gap);
        float step = 0.25f / size[k] * dir * (high ? 1 : -1);
        (byte[]? before, long v) = BeginEdit(false);
        m.Bend ??= new float[24];
        for (int c = 0; c < 8; c++)
        {
            if (((c >> k & 1) != 0) != high || ((c >> e & 1) != 0) != eHigh) continue;
            // out up to twice the shape's own size, in up to almost the far side
            float sg = high ? 1 : -1;
            m.Bend[c * 3 + k] = sg * Math.Clamp(sg * (m.Bend[c * 3 + k] + step), -0.95f, 2f);
        }
        if (m.Bend.All(f => MathF.Abs(f) < 1e-4f)) m.Bend = null;
        _markerVersion++;
        EndEdit(before, v, false, "bend a shape's edge");
        string[] axisName = { "side", "top / bottom", "end" };
        Say($"{ShapeName(m.ItemType).ToLowerInvariant()}: {axisName[k]} edge {(dir > 0 ? "out" : "in")} (Alt+wheel on a face, near the edge to bend;" +
            " click it: Straighten)", 5);
    }

    // ---- drawing and the picked panel ----

    // the shape's turned box (its outline when hovered or picked)
    static void ShapeBoxLines(List<float> lines, MapMarker m, Vector3 c, float grow)
    {
        if (m.IsSolid)
        {
            SolidEdgeLines(lines, m, c);   // B1: a free solid's own edges
            return;
        }
        Quaternion turn = ShapeMesher.Turn(m);
        var size = new Vector3(m.SX, m.SY, m.SZ);
        var at = new Vector3(m.X, m.Y, m.Z);
        Vector3 P(int k)
        {
            Vector3 u = ShapeMesher.Corner(m, k);
            Vector3 g = new((k & 1) == 0 ? -grow : grow, (k & 2) == 0 ? -grow : grow, (k & 4) == 0 ? -grow : grow);
            return Vector3.Transform(u * size + g, turn) + at;
        }
        for (int k = 0; k < 8; k++)
        {
            for (int bit = 1; bit < 8; bit <<= 1)
            {
                if ((k & bit) == 0) Line(lines, P(k), P(k | bit), c);
            }
        }
    }

    // a shape in the view: only a small mark at its foot (the shape itself is drawn as world faces)
    static void ShapeMarkLines(List<float> lines, MapMarker m)
    {
        Vector3 p = MarkerPos(m) + new Vector3(0, 0.03f, 0);
        Line(lines, p - new Vector3(0.25f, 0, 0), p + new Vector3(0.25f, 0, 0), ShapeCol);
        Line(lines, p - new Vector3(0, 0, 0.25f), p + new Vector3(0, 0, 0.25f), ShapeCol);
    }

    static string Degrees(float rad)
    {
        int deg = (int)MathF.Round(rad * 180 / MathF.PI);
        return $"{((deg % 360) + 540) % 360 - 180} deg";
    }

    string ShapeTexName(MapMarker m)
    {
        if (m.Tex == 0) return "auto (floor / wall / ceiling)";
        TextureLibrary.Entry? e = _textures?.Get(m.Tex);
        return e == null ? $"{m.Tex}" : $"{e.Category} / {e.Name}";
    }

    static string ShapeSurfName(MapMarker m)
    {
        int k = Array.FindIndex(Surfaces, s => s.Grip < 0 && s.Value == m.Surf);
        return k < 0 ? $"{m.Surf}" : Surfaces[k].Short;
    }

    static string ShapeGripName(MapMarker m)
    {
        int k = Array.FindIndex(Surfaces, s => s.Grip == m.Grip);
        return k < 0 ? $"{m.Grip}" : Surfaces[k].Short;
    }

    static string? SegmentsLabel(MapMarker m) => m.ItemType switch
    {
        MapMarker.ShapeCylinder => "Sides",
        MapMarker.ShapeArch => "Pieces",
        MapMarker.ShapeStairs => "Steps",
        _ => null,
    };

    // the picked panel's rows for a shape (PickedProps)
    void ShapeProps(List<PropRow> rows, MapMarker m)
    {
        // B1 (owner 2026-11-26): the Shape row never reaches a free solid nor leaves one ("Make it a free solid" is the way in)
        if (m.IsSolid) rows.Add(new("Shape", $"Free solid, {m.Faces!.Count} faces (drag, slice or push it)", PropKind.Info));
        else rows.Add(new("Shape", ShapeName(m.ItemType), PropKind.Step));
        rows.Add(new("Width (X)", $"{m.SX:0.##}", PropKind.Step));
        rows.Add(new("Depth (Z)", $"{m.SZ:0.##}", PropKind.Step));
        rows.Add(new("Tall", $"{m.SY:0.##}", PropKind.Step));
        rows.Add(new("Bottom", $"{m.Y:0.##}", PropKind.Step));
        rows.Add(new("Turn", Degrees(m.Yaw), PropKind.Step));
        rows.Add(new("Lean", Degrees(m.Pitch), PropKind.Step));
        rows.Add(new("Roll", Degrees(m.Roll), PropKind.Step));
        if (SegmentsLabel(m) is string seg) rows.Add(new(seg, $"{m.ShapeSegmentCount()}", PropKind.Step));
        rows.Add(new("Texture", ShapeTexName(m), PropKind.Step));
        rows.Add(new("Use the paint texture", PaintName, PropKind.Button));
        rows.Add(new("Surface", ShapeSurfName(m), PropKind.Step));
        rows.Add(new("Grip", ShapeGripName(m), PropKind.Step));
        if (m.Bend != null) rows.Add(new("Straighten", "clear the bent edges", PropKind.Button));
        if (!m.IsSolid && m.ItemType is MapMarker.ShapeWedge or MapMarker.ShapeCylinder)
            rows.Add(new("Make it a free solid", "push its faces, slice it, paint each face", PropKind.Button));
        if (m.IsSolid)
        {
            if (m.Faces!.Any(f => f.Tex != 0 || f.Surf != null || f.Grip != null || f.Tile != 0 || f.Uv != 0))
                rows.Add(new("Clear the face paint", "the solid's own again", PropKind.Button));
            rows.Add(new("Convert to blocks", $"at the grid size shown ({Grids[_gridIndex] * BlockWorld.Unit:0.##})", PropKind.Button));
            rows.Add(new("Carve the solids it touches", _multi.Count > 0 ? "the picked ones" : "and blocks; it stays", PropKind.Button));   // B3, B4 blocks
            if (_multi.Any(x => x.IsSolid)) rows.Add(new("Join the picked solids", JoinRowValue, PropKind.Button));   // merge back (Join.cs)
        }
    }

    // a shape's size step: quarter units up to 1, half units up to 4, then whole ones
    static float StepShapeSize(float s, int dir)
    {
        float step = s < 1 || s == 1 && dir < 0 ? 0.25f : s < 4 || s == 4 && dir < 0 ? 0.5f : 1;
        return MathF.Max(0.25f, MathF.Round((s + dir * step) / 0.25f) * 0.25f);
    }

    static float StepAngle(float rad, int dir)
    {
        float step = 15 * MathF.PI / 180;
        float a = MathF.Round(rad / step + dir) * step;
        return (a % MathF.Tau + MathF.Tau) % MathF.Tau;
    }

    // a < > on a shape's row; false = not a shape row
    bool StepShape(MapMarker m, string label, int dir)
    {
        if (m.IsSolid && label is "Width (X)" or "Depth (Z)" or "Tall")
        {
            var now = new Vector3(m.SX, m.SY, m.SZ);
            int k = label == "Width (X)" ? 0 : label == "Tall" ? 1 : 2;
            float to = StepShapeSize(now[k], dir);
            // a solid already thinner than the panel's smallest step (a carve, slice or drag may leave down to
            // SolidMesher.MinThick): "smaller" must not make it bigger (review [c5ab3209] 11-27)
            if (dir < 0 && to >= now[k])
            {
                Say("it's already thinner than the panel's smallest step (0.25): drag a face or push it with the wheel to go thinner", 5);
                return true;
            }
            now[k] = to;
            ScaleSolid(m, now);
            return true;
        }
        switch (label)
        {
        case "Shape":
            if (m.IsSolid) return true;
            // the presets only: a free solid is made with "Make it a free solid" (its faces come from the shape)
            m.ItemType = (Math.Min(m.ItemType, MapMarker.ShapePresets - 1) + dir + MapMarker.ShapePresets) % MapMarker.ShapePresets;
            m.Segments = 0;
            Say($"{ShapeName(m.ItemType)}: {ShapeHelp[m.ItemType]}");
            return true;
        case "Width (X)": m.SX = StepShapeSize(m.SX, dir); return true;
        case "Depth (Z)": m.SZ = StepShapeSize(m.SZ, dir); return true;
        case "Tall": m.SY = StepShapeSize(m.SY, dir); return true;
        case "Bottom": m.Y += dir * 0.25f; return true;
        case "Turn": m.Yaw = StepAngle(m.Yaw, dir); return true;
        case "Lean": m.Pitch = StepAngle(m.Pitch, dir); return true;
        case "Roll": m.Roll = StepAngle(m.Roll, dir); return true;
        case "Sides":
        case "Pieces":
        case "Steps":
            m.Segments = Math.Clamp(m.ShapeSegmentCount() + dir, m.ItemType == MapMarker.ShapeCylinder ? 3 : 1, MapMarker.SegmentsMax);
            return true;
        case "Texture":
        {
            if (_textures == null || _textures.Browse.Count == 0) return true;
            // auto, then every library texture in browse order
            var ids = new List<int> { 0 };
            ids.AddRange(_textures.Browse.Select(e => e.Id));
            int k = ids.IndexOf(m.Tex);
            m.Tex = ids[((k < 0 ? 0 : k) + dir + ids.Count) % ids.Count];
            return true;
        }
        case "Surface":
        {
            int[] kinds = Enumerable.Range(0, Surfaces.Length).Where(k => Surfaces[k].Grip < 0).ToArray();
            int k = Array.FindIndex(kinds, x => Surfaces[x].Value == m.Surf);
            m.Surf = Surfaces[kinds[((k < 0 ? 0 : k) + dir + kinds.Length) % kinds.Length]].Value;
            return true;
        }
        case "Grip":
        {
            int[] grips = Enumerable.Range(0, Surfaces.Length).Where(k => Surfaces[k].Grip >= 0).ToArray();
            int k = Array.FindIndex(grips, x => Surfaces[x].Grip == m.Grip);
            m.Grip = Surfaces[grips[((k < 0 ? 0 : k) + dir + grips.Length) % grips.Length]].Grip;
            return true;
        }
        }
        return false;
    }

    // the picked shape's Button rows; false = not a shape button
    bool PressShape(MapMarker m, string label)
    {
        if (m.Kind != MapMarker.Shape) return false;
        if (label == "Make it a free solid") return MakeSolid(m);
        if (label == "Carve the solids it touches" && m.IsSolid)   // B3: this solid is the cutter
        {
            ApplyCarve(PlanCarve(m));
            return true;
        }
        if (label == "Join the picked solids" && m.IsSolid)
        {
            JoinPicked();
            return true;
        }
        if (label == "Convert to blocks" && m.IsSolid)
        {
            ConvertSolid(m);
            return true;
        }
        if (label is not ("Use the paint texture" or "Straighten" or "Clear the face paint")) return false;
        (byte[]? before, long v) = BeginEdit(false);
        if (label == "Clear the face paint")
        {
            foreach (SolidFace f in m.Faces ?? new()) (f.Tex, f.Surf, f.Grip, f.Tile, f.Uv) = (0, null, null, 0, 0);
            _markerVersion++;
            EndEdit(before, v, false, "clear a solid's face paint");
            Say("every face takes the solid's own texture and surface again");
            return true;
        }
        if (label == "Straighten")
        {
            m.Bend = null;
            _markerVersion++;
            EndEdit(before, v, false, "straighten a shape");
            Say("the shape's edges are straight again");
            return true;
        }
        m.Tex = ShapeTex;
        foreach (SolidFace f in m.Faces ?? new()) f.Tex = 0;   // B1: "Use the paint texture" does every face of a solid
        _markerVersion++;
        EndEdit(before, v, false, "texture a shape");
        Say($"the shape is painted {ShapeTexName(m)}");
        return true;
    }

    // ---- panels ----

    bool _panelDrag;
    int _panelAir = 2;
    float _airFloor = float.NaN;                                 // the last floor the aim was on (a mid-air panel's base)
    static readonly int[] PanelAirs = { 1, 2, 3, 4, 6, 8, 12, 16 };   // a mid-air panel: units over that floor

    static string AirName(int units) => $"{units} unit{(units == 1 ? "" : "s")} over the last floor aimed at";

    // BUILD > Panel pressed with nothing under the aim: the panel is drawn on a level plane BUILD > Mid-air height over the
    // last floor the aim was on (a floating platform), its far corner following the aim across that plane as usual
    void AirPanelPress(EditorInput i)
    {
        if (float.IsNaN(_airFloor))
        {
            Say("mid-air panels: aim at a floor once (the panel floats BUILD > Mid-air height over it), then press in the air");
            return;
        }
        (Vector3 o, Vector3 d) = AimRay(i);
        _areaG = Grids[_gridIndex];
        float g = _areaG * BlockWorld.Unit;
        float y = BlockWorld.Origin.Y + MathF.Round((_airFloor + PanelAirs[Math.Clamp(_panelAir, 0, PanelAirs.Length - 1)] - BlockWorld.Origin.Y) / g) * g;
        float t = MathF.Abs(d.Y) > 1e-4f ? (y - o.Y) / d.Y : -1;
        if (t <= 0 || t > 400)
        {
            Say($"mid-air panels: aim {(o.Y > y ? "down" : "up")} toward the panel's height ({y:0.#}; BUILD > Mid-air height)");
            return;
        }
        _areaAxis = 1;
        _areaSide = 1;
        _areaFrom = _areaTo = Snap(o + d * t);
        _hasArea = _dragging = true;
        _areaDepth = 0;
        _framed = false;
        _panelDrag = true;
    }

    // the end of a panel drag (UpdateArea): a slab on every face of the dragged rectangle, then the area goes
    void PlacePanel()
    {
        _panelDrag = false;
        int thick = PanelThicks[Math.Clamp(_panelThick, 0, PanelThicks.Length - 1)];
        (byte[]? before, long v) = BeginEdit(false);
        bool ok = _world.Panel(AreaMin, AreaMax3, _areaG, _areaAxis, _areaSide, thick, _paintTex);
        EndEdit(before, v, false, "panel");
        string size = AreaSize;
        ClearArea();
        if (!ok)
        {
            Say("no room for a panel there (the cells in front of the face are solid)");
            return;
        }
        Remesh();
        Say($"panel {size}, {PanelName(thick)} thick (BUILD > Panel thickness)", 5);
    }

    static string PanelName(int thick) => thick == BlockWorld.Steps / 2 ? "half a cell" : $"{thick}/24 of a cell";
}
