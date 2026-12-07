using System;
using System.Collections.Generic;
using System.Linq;
using MphRecomp.Arenas.Editor;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// Selecting objects (owner 2026-11-06: "elements like these and spawns etc to somehow all be selectable and for properties to
// pop up and highlight any associated or connected areas"). Point at a start point, pickup, pad, teleporter, mode marker
// or light: it gets a white box. A click picks it (with the paint tool too: a click on an object picks it instead of
// painting), a held drag moves it over the floor (a pad / teleporter: the end you grabbed; a light: over any face), Esc
// lets go. The picked object's properties are listed for the host's panel (PickedProps / StepProp / PressProp) and what it
// is linked to is drawn on top, seen through the walls: a pad's volume, flight and landing (and the pads it chains into),
// a teleporter's exit, a light's reach and the floor it lights, the octolith's drop-off, the other nodes, and every pad /
// teleporter that lands on it. X / Delete delete the picked object. The Select click tool (Tab) only picks, never paints.
public sealed partial class MapEditorScreen
{
    public enum PropKind { Info, Step, Button }
    public readonly record struct PropRow(string Label, string Value, PropKind Kind);

    MapMarker? _picked, _hover;
    int _pickedIndex = -1, _hoverEnd, _grabEnd;
    // a drag in progress: the state before it (one undo step), the cursor where it started (a move starts past a few pixels)
    bool _grabbing, _grabMoved;
    byte[]? _grabBefore;
    long _grabVersion;
    Vector2 _grabFrom;

    // the Select click tool (MapEditorMenu's "Select / move an object" row)
    bool SelectTool => ClickTool.StartsWith("select / move", StringComparison.Ordinal);
    public bool HasPicked => _picked != null;

    public void Deselect()
    {
        EndGrab();
        if (_picked != null) Say($"{ObjectName(_picked)}: let go");
        _picked = null;
        _pickedIndex = -1;
        _multi.Clear();
    }

    // once a frame after Pick: hover, a click picks (and eats the paint click), the drag, Delete / X on the picked object
    void UpdateSelect(ref EditorInput i)
    {
        // undo / redo swap the markers for copies: find the picked one again in the restored list (same slot, same kind)
        if (_picked != null && !_doc.Markers.Contains(_picked))
        {
            _picked = _pickedIndex >= 0 && _pickedIndex < _doc.Markers.Count && _doc.Markers[_pickedIndex].Kind == _picked.Kind
                ? _doc.Markers[_pickedIndex] : null;
            if (_picked == null) _pickedIndex = -1;
            _grabbing = false;
        }
        PruneMulti();
        (_hover, _hoverEnd) = _aim != null || _dragging ? (null, 0) : HoverObject(i);
        if (_grabbing)
        {
            if (i.AreaHeld && _picked != null) DragPicked(i);
            else EndGrab();
            i.Paint = i.AreaPress = false;
            return;
        }
        if (_aim == null && (i.Paint || i.AreaPress) && (_hover != null || SelectTool))
        {
            bool paintClick = i.Paint && !i.Shift && !SelectTool;
            i.Paint = i.AreaPress = false;
            if (_hover == null)
            {
                Deselect();
                Say("Select: point at an object (start point, pickup, pad, teleporter, mode marker, light, volume, shape or decal) and click it");
                return;
            }
            // survey batch 2: Shift+click adds the object to the picked ones (or takes it out)
            if (i.Shift && _picked != null)
            {
                TogglePick(_hover);
                return;
            }
            bool fresh = _hover != _picked && !_multi.Contains(_hover);
            if (fresh) _multi.Clear();
            else if (_hover != _picked)
            {
                // a click on one of the picked group: it becomes the main pick, the group stays
                _multi.Remove(_hover);
                if (_picked != null) _multi.Add(_picked);
            }
            _picked = _hover;
            _pickedIndex = _doc.Markers.IndexOf(_picked);
            _grabEnd = _hoverEnd;
            // B1: a paint click on the picked free solid paints the aimed face (when it lets go without a drag)
            _paintFace = !fresh && paintClick && _picked.IsSolid && _selShape == _picked ? SolidMesher.FaceAt(_picked, _hitPoint, _hitNormal) : -1;
            if (fresh) Say($"{ObjectName(_picked)}: drag to move it   X / Delete deletes it   Esc lets go"
                + (_picked.IsSolid ? "   click it again: paint the aimed face" : ""), 4);
            if (!i.AreaHeld && _paintFace >= 0)
            {
                PaintSolidFace(_picked, _paintFace);
                _paintFace = -1;
            }
            if (i.AreaHeld)
            {
                (_grabBefore, _grabVersion) = BeginEdit(false);
                _grabbing = true;
                _grabMoved = false;
                _grabFrom = new Vector2(i.MouseX, i.MouseY);
            }
            return;
        }
        // copy / cut / duplicate the picked object alone (with an area, the area's copy takes it along instead)
        if (_picked != null && !(_hasArea && !_dragging) && (i.Copy || i.Cut || i.Duplicate))
        {
            if (i.Duplicate) DuplicatePicked();
            else CopyPicked(i.Cut);
            i.Copy = i.Cut = i.Duplicate = false;
        }
        if (_picked != null && (i.DeleteMarker || i.DeleteBlocks))
        {
            i.DeleteMarker = i.DeleteBlocks = false;
            DeletePicked();
        }
    }

    // the object under the cursor: its posts / shapes against the aim ray, the nearest along the ray, not behind a block;
    // a pad / teleporter by either end (End 1 = its landing spot / exit)
    (MapMarker?, int) HoverObject(EditorInput i)
    {
        (Vector3 o, Vector3 d) = AimRay(i);
        float wall = _hasSel ? (_hitPoint - o).Length + 0.3f : float.MaxValue;
        MapMarker? best = null;
        int bestEnd = 0;
        float bestT = float.MaxValue;
        foreach (MapMarker m in _doc.Markers)
        {
            if (m.Kind is MapMarker.Volume or MapMarker.Shape or MapMarker.Decal or MapMarker.Object or MapMarker.Element or MapMarker.Mesh) continue;
            if (!Free(m)) continue;   // survey batch 2: a hidden or locked layer
            for (int end = 0; end < 2; end++)
            {
                if (end == 1 && m.Kind is not (MapMarker.Pad or MapMarker.Tele)) break;
                (Vector3 a, Vector3 b, float r) = Shape(m, end);
                (float t, float miss) = RayToSegment(o, d, a, b);
                if (t <= 0 || t > wall || miss > r + t * 0.006f || t >= bestT) continue;
                best = m;
                bestEnd = end;
                bestT = t;
            }
        }
        // a room object (Q7): by its box with any tool (a door's frame, a platform at either end), not a trigger's or a morph
        // camera's box (they're areas: the Select tool picks those below, like volumes)
        foreach (MapMarker m in _doc.Markers)
        {
            if (m.Kind != MapMarker.Object || m.IsBoxObject || !Free(m)) continue;
            for (int end = 0; end < (m.ItemType == MapMarker.ObjPlatform ? 2 : 1); end++)
            {
                (Vector3 lo, Vector3 hi) = ObjectBox(m, end);
                if (RayBox(o, d, lo, hi) is float t && t > 0 && t <= wall && t < bestT)
                {
                    best = m;
                    bestEnd = end;
                    bestT = t;
                }
            }
        }
        // a shape: by its faces, with any tool (it hides the blocks behind it); the nearest hit along the ray wins
        if (_doc.Markers.Any(m => m.Kind == MapMarker.Shape))
        {
            (MapMarker? sm, float st, _) = ShapeUnder(o, d, MathF.Min(wall, bestT));
            if (sm != null && sm.Kind == MapMarker.Shape && Free(sm))
            {
                best = sm;
                bestEnd = 0;
                bestT = st;
            }
        }
        // a decal: by its picture, only with the Select tool (painting over a decal paints the face under it)
        if (SelectTool && _doc.Markers.Any(m => m.Kind == MapMarker.Decal))
        {
            (MapMarker? dm, float dt) = DecalUnder(o, d, MathF.Min(wall, bestT));
            if (dm != null && Free(dm))
            {
                best = dm;
                bestEnd = 0;
                bestT = dt;
            }
        }
        // a volume: by its box (it sits on the floor, so the post test can't see it), only when nothing else is under the
        // cursor (a start point in a water volume still picks the start point), and only with the Select tool (painting inside
        // a volume paints); the nearest box entry wins
        if (best == null && SelectTool)
        {
            foreach (MapMarker m in _doc.Markers)
            {
                if (m.Kind != MapMarker.Volume && !m.IsBoxObject || !Free(m)) continue;
                (Vector3 lo, Vector3 hi) = m.VolumeBox();
                if (RayBox(o, d, lo, hi) is float t && t <= wall && t < bestT)
                {
                    best = m;
                    bestT = t;
                }
            }
        }
        // an element (Q9): by its box, only with the Select tool and only when nothing else is under the cursor (it's often
        // big: building on it or inside it still works with the other tools)
        if (best == null && SelectTool && _doc.Markers.Any(m => m.Kind == MapMarker.Element))
        {
            (MapMarker? em, _) = ElementUnder(o, d, wall);
            best = em != null && Free(em) ? em : null;
        }
        // an imported mesh piece (E7a): by its box, only with the Select tool, like an element
        if (best == null && SelectTool && _doc.Markers.Any(m => m.Kind == MapMarker.Mesh))
        {
            (MapMarker? mm, _) = MeshUnder(o, d, wall);
            best = mm != null && Free(mm) ? mm : null;
        }
        return (best, bestEnd);
    }

    // where a ray enters a box (0 if it starts inside), or null if it misses
    static float? RayBox(Vector3 o, Vector3 d, Vector3 lo, Vector3 hi)
    {
        float near = 0, far = float.MaxValue;
        for (int a = 0; a < 3; a++)
        {
            if (MathF.Abs(d[a]) < 1e-6f)
            {
                if (o[a] < lo[a] || o[a] > hi[a]) return null;
                continue;
            }
            float t1 = (lo[a] - o[a]) / d[a], t2 = (hi[a] - o[a]) / d[a];
            if (t1 > t2) (t1, t2) = (t2, t1);
            near = MathF.Max(near, t1);
            far = MathF.Min(far, t2);
            if (near > far) return null;
        }
        return near;
    }

    // what the cursor can catch: a post from the foot up (its reach round it); a light: its star
    static (Vector3 A, Vector3 B, float R) Shape(MapMarker m, int end)
    {
        Vector3 p = end == 1 ? MarkerTarget(m) : MarkerPos(m);
        float h = m.Kind switch
        {
            MapMarker.Spawn => 1.6f,
            MapMarker.Item => 1.0f,
            MapMarker.Pad => end == 1 ? 0.3f : MapPads.PadHeight,
            MapMarker.Tele => end == 1 ? 1.6f : 2,
            MapMarker.Flag => 2.2f,
            MapMarker.Octo => 1.9f,
            MapMarker.Drop => 1.5f,
            MapMarker.Light => 0,
            MapMarker.Volume => m.SY,
            _ => 1.2f,
        };
        float r = m.Kind switch
        {
            MapMarker.Pad => end == 1 ? 0.6f : MapPads.PadRadius,
            MapMarker.Tele or MapMarker.Flag or MapMarker.Octo or MapMarker.Drop => end == 1 ? 0.5f : 0.8f,
            MapMarker.Light => 0.5f,
            MapMarker.Volume => MathF.Max(0.3f, MathF.Min(m.SX, m.SZ) / 2),
            _ => 0.5f,
        };
        return (p, p + new Vector3(0, h, 0), r);
    }

    // the ray's closest approach to the segment: how far along the ray, and how far off it the segment passes
    static (float T, float Miss) RayToSegment(Vector3 o, Vector3 d, Vector3 a, Vector3 b)
    {
        Vector3 u = b - a, w = o - a;
        float uu = Vector3.Dot(u, u), ud = Vector3.Dot(u, d), uw = Vector3.Dot(u, w), dw = Vector3.Dot(d, w);
        float s = 0;
        if (uu > 1e-6f)
        {
            float den = uu - ud * ud;   // d is unit length
            s = den > 1e-6f ? Math.Clamp((uw - ud * dw) / den, 0, 1) : 0;
        }
        Vector3 q = a + u * s;
        float t = Vector3.Dot(q - o, d);
        return (t, (o + d * t - q).Length);
    }

    // the held drag: the grabbed end follows the aimed floor (a light: 1.5 units off the aimed face)
    void DragPicked(EditorInput i)
    {
        MapMarker m = _picked!;
        if (!_grabMoved && (new Vector2(i.MouseX, i.MouseY) - _grabFrom).Length < 4) return;
        _grabMoved = true;
        if (!_hasSel) return;
        if (m.Kind == MapMarker.Decal)
        {
            DragDecal(m);   // any face, turned to it
            return;
        }
        Vector3 p;
        if (m.Kind == MapMarker.Light)
        {
            var n = Vector3.Zero;
            n[_selAxis] = _selSide == 1 ? 1 : -1;
            p = Spot + n * 1.5f;
        }
        // Object snap: a shape's box corner on the grid, anything else its spot
        else if (_selAxis == 1 && _selSide == 1) p = _grabEnd == 0 && m.Kind == MapMarker.Shape ? SnapShape(m, _hitPoint, 1) : Spot;
        else return;
        Vector3 now = _grabEnd == 1 ? MarkerTarget(m) : MarkerPos(m);
        if ((p - now).LengthSquared < 1e-6f) return;
        if (_grabEnd == 0) MoveOthers(p - now);   // survey batch 2: the other picked objects go along
        if (_grabEnd == 1) { m.TX = p.X; m.TY = p.Y; m.TZ = p.Z; }
        else
        {
            // a pad / teleporter still aimed at itself moves its target along (or its first click would land on the old spot)
            if (m.Kind is MapMarker.Pad or MapMarker.Tele && (MarkerTarget(m) - MarkerPos(m)).Length < 0.1f) { m.TX = p.X; m.TY = p.Y; m.TZ = p.Z; }
            // a platform's path end moves along with its start (dragging its end box moves only the end)
            else if (m.Kind == MapMarker.Object) { m.TX += p.X - m.X; m.TY += p.Y - m.Y; m.TZ += p.Z - m.Z; }
            m.X = p.X; m.Y = p.Y; m.Z = p.Z;
        }
        _markerVersion++;
    }

    void EndGrab()
    {
        if (!_grabbing) return;
        _grabbing = false;
        EndEdit(_grabBefore, _grabVersion, false, "move an object");
        _grabBefore = null;
        if (_grabMoved && _picked != null) Say($"{ObjectName(_picked)} moved (Ctrl+Z puts it back)");
        else if (_paintFace >= 0 && _picked?.IsSolid == true) PaintSolidFace(_picked, _paintFace);   // B1: a click, not a drag
        _paintFace = -1;
    }

    void DeletePicked()
    {
        List<MapMarker> all = PickedAll();   // survey batch 2: the Shift+clicked ones too
        string name = all.Count == 1 ? ObjectName(all[0]) : $"{all.Count} objects";
        (byte[]? before, long v) = BeginEdit(false);
        foreach (MapMarker m in all)
        {
            _doc.Markers.Remove(m);
            UnlinkObject(m);
            if (_aim == m) _aim = null;
        }
        _markerVersion++;
        EndEdit(before, v, false, all.Count == 1 ? "delete an object" : "delete objects");
        _picked = null;
        _pickedIndex = -1;
        _multi.Clear();
        Say($"{name} deleted (Ctrl+Z brings {(all.Count == 1 ? "it" : "them")} back)");
    }

    // ---- names and properties (the host's panel) ----

    int NumberOf(MapMarker m) => _doc.Markers.Where(x => x.Kind == m.Kind).ToList().IndexOf(m) + 1;

    string ObjectName(MapMarker m) => m.Kind switch
    {
        MapMarker.Spawn => $"start point {NumberOf(m)}",
        MapMarker.Item => $"pickup ({PickupName(m.ItemType)})",
        MapMarker.Pad => $"jump pad {NumberOf(m)}",
        MapMarker.Tele => $"teleporter {NumberOf(m)}",
        MapMarker.Light => $"light {NumberOf(m)}",
        MapMarker.Volume => $"{VolumeName(m.ItemType)} {NumberOf(m)}",
        MapMarker.Shape => $"{ShapeName(m.ItemType).ToLowerInvariant()} {NumberOf(m)}",
        MapMarker.Decal => $"decal {NumberOf(m)}",
        MapMarker.Object => $"{ObjTypeName(m.ItemType).ToLowerInvariant()} {m.Id}",
        MapMarker.Element => $"element {NumberOf(m)} ({m.Part ?? "whole room"})",
        MapMarker.Mesh => $"mesh {NumberOf(m)} ({MeshPieceName(m)})",
        MapMarker.Node => $"node {NumberOf(m)}",
        _ => ModeMarkName(m) ?? m.Kind,
    };

    public string PickedTitle => _picked == null ? "" : ObjectName(_picked);

    static string Where(Vector3 p) => $"{p.X:0.#}, {p.Y:0.#}, {p.Z:0.#}";

    static string Facing(float yaw)
    {
        int deg = ((int)MathF.Round(yaw * 180 / MathF.PI) % 360 + 360) % 360;
        string[] names = { "N", "NE", "E", "SE", "S", "SW", "W", "NW" };
        return $"{names[(int)MathF.Round(deg / 45f) % 8]} ({deg} deg)";
    }

    // the pads and teleporters that land within reach of the object (its foot, or a pad / teleporter's landing spot)
    IEnumerable<MapMarker> ReachedBy(MapMarker m)
    {
        Vector3 p = MarkerPos(m);
        return _doc.Markers.Where(x => x != m && x.Kind is MapMarker.Pad or MapMarker.Tele
            && (MarkerTarget(x) - MarkerPos(x)).Length > 0.1f && (MarkerTarget(x) - p).Length < LandReach(m));
    }

    static float LandReach(MapMarker m) => m.Kind switch
    {
        MapMarker.Pad => MapPads.PadRadius + 0.5f,
        MapMarker.Node => MapCompiler.NodeRadius,
        MapMarker.Defend => MapCompiler.DefendRadius,
        _ => 2,
    };

    // the pad / teleporter the landing spot of m sits on (a chain), if any
    MapMarker? LandsOn(MapMarker m)
    {
        if (m.Kind is not (MapMarker.Pad or MapMarker.Tele) || (MarkerTarget(m) - MarkerPos(m)).Length < 0.1f) return null;
        Vector3 t = MarkerTarget(m);
        return _doc.Markers.Where(x => x != m && x.Kind is MapMarker.Pad or MapMarker.Tele && (MarkerPos(x) - t).Length < MapPads.PadRadius + 0.5f)
            .MinBy(x => (MarkerPos(x) - t).Length);
    }

    public IReadOnlyList<PropRow> PickedProps
    {
        get
        {
            var rows = new List<PropRow>();
            MapMarker? m = _picked;
            if (m == null) return rows;
            Vector3 p = MarkerPos(m);
            rows.Add(new("Position", Where(p), PropKind.Info));
            switch (m.Kind)
            {
            case MapMarker.Spawn:
                rows.Add(new("Facing", Facing(m.Yaw), PropKind.Step));
                break;
            case MapMarker.Item:
                rows.Add(new("Kind", PickupName(m.ItemType), PropKind.Step));
                break;
            case MapMarker.Pad:
            {
                bool set = (MarkerTarget(m) - p).Length > 0.1f;
                rows.Add(new("Lands at", set ? Where(MarkerTarget(m)) : "not set", PropKind.Info));
                if (set)
                {
                    MapPads.Launch l = MapPads.Solve(p, MarkerTarget(m));
                    Vector3 flat = MarkerTarget(m) - p;
                    rows.Add(new("Distance", $"{new Vector2(flat.X, flat.Z).Length:0.#} across, {flat.Y:+0.#;-0.#;0} up", PropKind.Info));
                    rows.Add(new("Launch", $"{l.Vector.Length:0.00} (max {MapPads.MaxSpeed:0.0})", PropKind.Info));
                    rows.Add(new("Flight", l.TooFar ? "TOO FAR: not built" : ArcBlocked(l.Arc) ? "BLOCKED (red)" : "clear", PropKind.Info));
                    if (LandsOn(m) is MapMarker next) rows.Add(new("Chains into", ObjectName(next), PropKind.Info));
                }
                rows.Add(new("Set the landing spot", "click a floor", PropKind.Button));
                break;
            }
            case MapMarker.Tele:
            {
                bool set = (MarkerTarget(m) - p).Length > 0.1f;
                rows.Add(new("Exit at", set ? Where(MarkerTarget(m)) : "not set", PropKind.Info));
                rows.Add(new("Exit facing", Facing(m.Yaw), PropKind.Step));
                if (LandsOn(m) is MapMarker next) rows.Add(new("Exit is on", ObjectName(next), PropKind.Info));
                rows.Add(new("Set the exit", "click a floor", PropKind.Button));
                break;
            }
            case MapMarker.Flag:
                rows.Add(new("Team", m.ItemType == 0 ? "orange" : "green", PropKind.Step));
                break;
            case MapMarker.Octo:
            case MapMarker.Drop:
            {
                MapMarker? other = _doc.Markers.FirstOrDefault(x => x.Kind == (m.Kind == MapMarker.Octo ? MapMarker.Drop : MapMarker.Octo));
                rows.Add(new(m.Kind == MapMarker.Octo ? "Drop-off" : "Octolith",
                    other == null ? "MISSING (Bounty needs both)" : $"{(MarkerPos(other) - p).Length:0.#} units away", PropKind.Info));
                break;
            }
            case MapMarker.Node:
            case MapMarker.Defend:
                rows.Add(new("Radius", $"{(m.Kind == MapMarker.Node ? MapCompiler.NodeRadius : MapCompiler.DefendRadius):0.#} units", PropKind.Info));
                if (m.Kind == MapMarker.Node) rows.Add(new("Nodes", $"{_doc.Markers.Count(x => x.Kind == MapMarker.Node)} of {NodeMax}", PropKind.Info));
                break;
            case MapMarker.Light:
            {
                int type = MapLighting.TypeOf(m);
                rows.Add(new("Type", MapLighting.Types[type], PropKind.Step));
                rows.Add(new("Colour", MapLighting.Colors[Math.Clamp(m.ItemType, 0, MapLighting.Colors.Length - 1)].Name, PropKind.Step));
                rows.Add(new("Strength", MapLighting.PowerName(m), PropKind.Step));
                if (type != MapLighting.SunType) rows.Add(new("Reach", $"{MapLighting.RadiusOf(m):0} units", PropKind.Step));
                if (type == MapLighting.SpotType) rows.Add(new("Cone", $"{MapLighting.ConeOf(m) * 2:0} deg wide", PropKind.Step));
                if (type != MapLighting.PointType)
                {
                    rows.Add(new("Shines", Facing(m.Yaw), PropKind.Step));
                    rows.Add(new("Tilt", AimTilt(m.Pitch), PropKind.Step));
                    rows.Add(new("Aim at", "click a face", PropKind.Button));
                    rows.Add(new("Aim like the view", "camera", PropKind.Button));
                }
                rows.Add(new("Height", $"{p.Y:0.#}", PropKind.Step));
                break;
            }
            case MapMarker.Volume:
                VolumeProps(rows, m);
                break;
            case MapMarker.Shape:
                ShapeProps(rows, m);
                break;
            case MapMarker.Decal:
                DecalProps(rows, m);
                break;
            case MapMarker.Object:
                ObjectProps(rows, m);
                break;
            case MapMarker.Element:
                ElementProps(rows, m);
                break;
            case MapMarker.Mesh:
                MeshProps(rows, m);
                break;
            }
            string by = string.Join(", ", ReachedBy(m).Select(ObjectName));
            if (by.Length > 0) rows.Add(new("Reached by", by, PropKind.Info));
            rows.Add(new("Delete", "X", PropKind.Button));
            rows.Add(new("Done", "Esc", PropKind.Button));
            return rows;
        }
    }

    // a < > on a Step row
    public void StepProp(int row, int dir)
    {
        IReadOnlyList<PropRow> rows = PickedProps;
        if (_picked == null || row < 0 || row >= rows.Count || rows[row].Kind != PropKind.Step) return;
        MapMarker m = _picked;
        string label = rows[row].Label;
        (byte[]? before, long v) = BeginEdit(false);
        if (m.Kind == MapMarker.Volume && StepVolume(m, label, dir)) label = "";
        if (m.Kind == MapMarker.Shape && StepShape(m, label, dir)) label = "";
        if (m.Kind == MapMarker.Decal && StepDecal(m, label, dir)) label = "";
        if (m.Kind == MapMarker.Object && StepObject(m, label, dir)) label = "";
        if (m.Kind == MapMarker.Element && StepElement(m, label, dir)) label = "";
        if (m.Kind == MapMarker.Mesh && StepMesh(m, label, dir)) label = "";
        switch (label)
        {
        case "Facing":
        case "Exit facing":
            m.Yaw = MathF.Round(m.Yaw / (MathF.PI / 4) + dir) * (MathF.PI / 4);
            m.Yaw = (m.Yaw % MathF.Tau + MathF.Tau) % MathF.Tau;
            break;
        case "Kind":
        {
            int k = Array.FindIndex(Pickups, x => (int)x.Item == m.ItemType);
            m.ItemType = (int)Pickups[((k < 0 ? 0 : k) + dir + Pickups.Length) % Pickups.Length].Item;
            break;
        }
        case "Team":
        {
            // two flags of one team can't be: the other team's flag (if placed) swaps over
            int team = 1 - m.ItemType;
            MapMarker? other = _doc.Markers.FirstOrDefault(x => x != m && x.Kind == MapMarker.Flag && x.ItemType == team);
            if (other != null) other.ItemType = m.ItemType;
            m.ItemType = team;
            if (other != null) Say("the other flag swapped teams with it");
            break;
        }
        case "Colour":
            m.ItemType = (m.ItemType + dir + MapLighting.Colors.Length) % MapLighting.Colors.Length;
            break;
        case "Type":
        {
            int type = (MapLighting.TypeOf(m) + dir + MapLighting.Types.Length) % MapLighting.Types.Length;
            // a point turned into a spot or sun starts shining down (or the way it already shone)
            if (MapLighting.TypeOf(m) == MapLighting.PointType && m.Pitch == 0) m.Pitch = (type == MapLighting.SunType ? -50 : -90) * MathF.PI / 180;
            m.LightType = type;
            Say($"{MapLighting.Types[type]} light: {MapLighting.TypeHelp[type]}");
            break;
        }
        case "Strength":
        {
            int k = Array.FindIndex(MapLighting.Powers, x => MathF.Abs(x.Value - MapLighting.PowerOf(m)) < 0.01f);
            m.Power = MapLighting.Powers[Math.Clamp((k < 0 ? 2 : k) + dir, 0, MapLighting.Powers.Length - 1)].Value;
            break;
        }
        case "Cone":
        {
            int k = Array.IndexOf(MapLighting.Cones, MapLighting.ConeOf(m));
            m.Cone = MapLighting.Cones[Math.Clamp((k < 0 ? 3 : k) + dir, 0, MapLighting.Cones.Length - 1)];
            break;
        }
        case "Shines":
            m.Yaw = MathF.Round(m.Yaw / (MathF.PI / 4) + dir) * (MathF.PI / 4);
            m.Yaw = (m.Yaw % MathF.Tau + MathF.Tau) % MathF.Tau;
            break;
        case "Tilt":
        {
            float step = 15 * MathF.PI / 180;
            m.Pitch = Math.Clamp(MathF.Round(m.Pitch / step + dir) * step, -MathF.PI / 2, MathF.PI / 2);
            break;
        }
        case "Reach":
        {
            int k = Array.IndexOf(MapLighting.Radii, MapLighting.RadiusOf(m));
            m.Radius = MapLighting.Radii[Math.Clamp((k < 0 ? 2 : k) + dir, 0, MapLighting.Radii.Length - 1)];
            break;
        }
        case "Height":
            m.Y += dir * 0.5f;
            break;
        }
        _markerVersion++;
        EndEdit(before, v, false, "object setting");
    }

    // a Button row
    public void PressProp(int row)
    {
        IReadOnlyList<PropRow> rows = PickedProps;
        if (_picked == null || row < 0 || row >= rows.Count || rows[row].Kind != PropKind.Button) return;
        if (PressShape(_picked, rows[row].Label)) return;
        if (PressDecal(_picked, rows[row].Label)) return;
        if (PressObject(_picked, rows[row].Label)) return;
        if (PressMesh(_picked, rows[row].Label)) return;
        if (PressElement(_picked, rows[row].Label)) return;
        switch (rows[row].Label)
        {
        case "Delete":
            DeletePicked();
            break;
        case "Done":
            Deselect();
            break;
        case "Set the landing spot":
        case "Aim at":
            _aim = _picked;
            Say("aiming the light: click any floor, wall or ceiling for it to shine at (Esc = done)");
            break;
        case "Aim like the view":
        {
            (byte[]? before, long v) = BeginEdit(false);
            AimLightLikeCamera(_picked);
            _markerVersion++;
            EndEdit(before, v, false, "aim a light");
            Say($"the light shines the way the camera looks: {Facing(_picked.Yaw)}, {AimTilt(_picked.Pitch)}");
            break;
        }
        case "Set the exit":
            _aim = _picked;
            Say(_picked.Kind == MapMarker.Pad ? "aiming the jump pad: click the floor it should land you on" : "aiming the teleporter: click the floor it should put you on");
            break;
        }
    }

    string? PickedHint => _picked == null ? null
        : _multi.Count > 0 ? $"PICKED: {PickedCount} objects (main: {ObjectName(_picked)})   drag one to move them all   X / Delete deletes them   Shift+click: add / take out   Esc lets go"
        : $"PICKED: {ObjectName(_picked)}   drag it to move   X / Delete deletes it   Esc lets go   (its settings: the panel on the right; linked things glow through walls)";

    // ---- drawing ----

    static readonly Vector3 HoverCol = new(1, 1, 1), PickCol = new(1, 1, 0.45f), LinkCol = new(0.35f, 1, 1);

    // the hovered object's box (drawn with the world), and the picked one with everything it's linked to: drawn twice,
    // faint through the walls and then bright where it's in view
    void SelectLines(List<float> lines)
    {
        if (_hover != null && _hover != _picked) Box(lines, _hover, _hoverEnd, HoverCol);
        if (_picked == null) return;
        foreach (MapMarker m in _multi) Box(lines, m, 0, PickCol);   // survey batch 2: the other picked objects
        var hl = new List<float>();
        LinkLines(hl, _picked);
        if (hl.Count == 0) return;
        DrawLines(lines);
        lines.Clear();
        GLES30.GlDisable(GLES30.GlDepthTest);
        GLES30.GlEnable(GLES30.GlBlend);
        GLES30.GlBlendFunc(GLES30.GlSrcAlpha, GLES30.GlOneMinusSrcAlpha);
        GLES30.GlUniform1f(_uAlpha, 0.35f);
        DrawLines(hl);
        GLES30.GlUniform1f(_uAlpha, 1);
        GLES30.GlDisable(GLES30.GlBlend);
        GLES30.GlEnable(GLES30.GlDepthTest);
        DrawLines(hl);
    }

    void LinkLines(List<float> hl, MapMarker m)
    {
        float pulse = 0.8f + 0.2f * MathF.Sin((float)_clock.Elapsed.TotalSeconds * 6);
        Vector3 pc = PickCol * pulse;
        Vector3 p = MarkerPos(m);
        Box(hl, m, 0, pc);
        switch (m.Kind)
        {
        case MapMarker.Spawn:
        {
            // the body you start in, and the way you face, longer
            var f = new Vector3(MathF.Sin(m.Yaw), 0, -MathF.Cos(m.Yaw));
            Vector3 eye = p + new Vector3(0, 1.6f, 0);
            for (int k = 0; k < 10; k += 2) Line(hl, eye + f * k, eye + f * (k + 1), LinkCol);
            break;
        }
        case MapMarker.Pad:
        case MapMarker.Tele:
        {
            // the chain: this one's flight / exit, then the pad or teleporter it lands on, and so on (each once)
            var seen = new HashSet<MapMarker>();
            for (MapMarker? c = m; c != null && seen.Add(c); c = LandsOn(c))
            {
                FlightLines(hl, c, c == m ? pc : LinkCol);
                if (c != m) Box(hl, c, 0, LinkCol);
            }
            if (m.Kind == MapMarker.Pad)
            {
                // the pad's volume: you're launched when you step into it
                Ring(hl, p + new Vector3(0, 0.05f, 0), MapPads.PadRadius, pc);
                Ring(hl, p + new Vector3(0, MapPads.PadHeight, 0), MapPads.PadRadius, pc);
                for (int k = 0; k < 4; k++)
                {
                    float a = k * MathF.PI / 2;
                    var o = new Vector3(MathF.Cos(a), 0, MathF.Sin(a)) * MapPads.PadRadius;
                    Line(hl, p + o, p + o + new Vector3(0, MapPads.PadHeight, 0), pc);
                }
            }
            break;
        }
        case MapMarker.Light:
        {
            int type = MapLighting.TypeOf(m);
            if (type != MapLighting.PointType)
            {
                Vector3 dir = Vector3.Normalize(MapLighting.DirOf(m));
                Vector3 u = Vector3.Normalize(Vector3.Cross(dir, MathF.Abs(dir.Y) > 0.9f ? Vector3.UnitX : Vector3.UnitY)), w = Vector3.Cross(dir, u);
                if (type == MapLighting.SunType)
                {
                    // a sun light: parallel rays, and where the middle one lands
                    for (int k = -1; k <= 1; k++)
                        for (int j = -1; j <= 1; j += 2)
                        {
                            Vector3 o = p + u * (k * 1.2f) + w * (j * 0.8f);
                            Line(hl, o, o + dir * 4, LinkCol * 0.8f);
                        }
                    float hit = Cast(p, dir);
                    if (hit > 0) { Line(hl, p, p + dir * hit, LinkCol); Ring(hl, p + dir * (hit - 0.05f), 0.6f, LinkCol); }
                    break;
                }
                // a spot: its cone out to its reach, with its soft inner edge
                float reach = MapLighting.RadiusOf(m), cone = MapLighting.ConeOf(m) * MathF.PI / 180;
                Vector3 end = p + dir * (reach * MathF.Cos(cone));
                float rim = reach * MathF.Sin(cone);
                Circle(hl, end, rim, u, w, LinkCol);
                Circle(hl, p + dir * (reach * MathF.Cos(cone * 0.6f)), reach * MathF.Sin(cone * 0.6f), u, w, LinkCol * 0.5f);
                for (int k = 0; k < 4; k++)
                {
                    float a = k * MathF.PI / 2;
                    Line(hl, p, end + (u * MathF.Cos(a) + w * MathF.Sin(a)) * rim, LinkCol * 0.8f);
                }
                float lands = Cast(p, dir);
                if (lands > 0 && lands < reach) Line(hl, p, p + dir * lands, LinkCol);
                break;
            }
            // its reach: a sphere, and the circle it lights on the floor under it
            float r = MapLighting.RadiusOf(m);
            Circle(hl, p, r, Vector3.UnitX, Vector3.UnitZ, LinkCol);
            Circle(hl, p, r, Vector3.UnitX, Vector3.UnitY, LinkCol * 0.6f);
            Circle(hl, p, r, Vector3.UnitZ, Vector3.UnitY, LinkCol * 0.6f);
            float down = Cast(p, -Vector3.UnitY);
            if (down >= 0 && down < r)
            {
                Vector3 floor = p - new Vector3(0, down - 0.05f, 0);
                Ring(hl, floor, MathF.Sqrt(r * r - down * down), LinkCol);
                Line(hl, p, floor, LinkCol * 0.6f);
            }
            break;
        }
        case MapMarker.Octo:
        case MapMarker.Drop:
        {
            MapMarker? other = _doc.Markers.FirstOrDefault(x => x.Kind == (m.Kind == MapMarker.Octo ? MapMarker.Drop : MapMarker.Octo));
            if (other == null) break;
            Box(hl, other, 0, LinkCol);
            Dashed(hl, p + new Vector3(0, 1, 0), MarkerPos(other) + new Vector3(0, 1, 0), LinkCol);
            break;
        }
        case MapMarker.Flag:
            Ring(hl, p + new Vector3(0, 0.05f, 0), 1, pc);
            foreach (MapMarker other in _doc.Markers.Where(x => x != m && x.Kind == MapMarker.Flag)) Box(hl, other, 0, LinkCol * 0.6f);
            break;
        case MapMarker.Node:
        case MapMarker.Defend:
        {
            float r = m.Kind == MapMarker.Node ? MapCompiler.NodeRadius : MapCompiler.DefendRadius;
            Ring(hl, p + new Vector3(0, 0.05f, 0), r, pc);
            Ring(hl, p + new Vector3(0, 1.5f, 0), r, pc * 0.6f);
            foreach (MapMarker other in _doc.Markers.Where(x => x != m && x.Kind == m.Kind)) Box(hl, other, 0, LinkCol * 0.6f);
            break;
        }
        case MapMarker.Object:
            ObjectLinkLines(hl, m, pc);
            break;
        }
        // everything that brings you here
        foreach (MapMarker by in ReachedBy(m))
        {
            Box(hl, by, 0, LinkCol);
            FlightLines(hl, by, LinkCol);
        }
    }

    // a pad's flight (its arc) or a teleporter's jump to the exit, and the landing spot's ring
    void FlightLines(List<float> hl, MapMarker m, Vector3 c)
    {
        Vector3 p = MarkerPos(m), t = MarkerTarget(m);
        if ((t - p).Length < 0.1f) return;
        if (m.Kind == MapMarker.Pad)
        {
            List<Vector3> arc = MapPads.Solve(p, t).Arc;
            for (int k = 0; k + 1 < arc.Count; k++) Line(hl, arc[k] + new Vector3(0, 0.5f, 0), arc[k + 1] + new Vector3(0, 0.5f, 0), c);
        }
        else Dashed(hl, p + new Vector3(0, 1, 0), t + new Vector3(0, 1, 0), c);
        Ring(hl, t + new Vector3(0, 0.05f, 0), 1, c);
        Ring(hl, t + new Vector3(0, 0.05f, 0), 0.5f, c);
    }

    // a box round the object's shape (one end of a pad / teleporter)
    static void Box(List<float> lines, MapMarker m, int end, Vector3 c)
    {
        if (m.Kind == MapMarker.Element)
        {
            ElementBoxLines(lines, m, c);
            return;
        }
        if (m.Kind == MapMarker.Mesh)
        {
            MeshBoxLines(lines, m, c);
            return;
        }
        (Vector3 a, Vector3 b, float r) = Shape(m, end);
        if (m.Kind == MapMarker.Light) { a -= new Vector3(0, 0.45f, 0); b += new Vector3(0, 0.45f, 0); r = 0.45f; }
        Vector3 lo = a - new Vector3(r, 0, r), hi = b + new Vector3(r, 0.1f, r);
        if (m.Kind == MapMarker.Volume) (lo, hi) = (m.VolumeBox().Min - new Vector3(0.1f), m.VolumeBox().Max + new Vector3(0.1f));
        if (m.Kind == MapMarker.Object) (lo, hi) = (ObjectBox(m, end).Lo - new Vector3(0.05f), ObjectBox(m, end).Hi + new Vector3(0.05f));
        if (m.Kind == MapMarker.Shape)
        {
            ShapeBoxLines(lines, m, c, 0.08f);
            return;
        }
        if (m.Kind == MapMarker.Decal)
        {
            DecalBoxLines(lines, m, c, 0.06f);
            return;
        }
        Vector3 P(int k) => new((k & 1) == 0 ? lo.X : hi.X, (k & 2) == 0 ? lo.Y : hi.Y, (k & 4) == 0 ? lo.Z : hi.Z);
        for (int k = 0; k < 8; k++)
        {
            for (int bit = 1; bit < 8; bit <<= 1)
            {
                if ((k & bit) == 0) Line(lines, P(k), P(k | bit), c);
            }
        }
    }

    static void Circle(List<float> lines, Vector3 o, float radius, Vector3 u, Vector3 v, Vector3 c)
    {
        const int n = 32;
        for (int k = 0; k < n; k++)
        {
            float a0 = k * MathF.Tau / n, a1 = (k + 1) * MathF.Tau / n;
            Line(lines, o + (u * MathF.Cos(a0) + v * MathF.Sin(a0)) * radius, o + (u * MathF.Cos(a1) + v * MathF.Sin(a1)) * radius, c);
        }
    }

    static void Dashed(List<float> lines, Vector3 a, Vector3 b, Vector3 c)
    {
        int n = Math.Max(2, (int)((b - a).Length / 0.5f) & ~1);
        for (int k = 0; k < n; k += 2) Line(lines, Vector3.Lerp(a, b, k / (float)n), Vector3.Lerp(a, b, (k + 1) / (float)n), c);
    }
}
