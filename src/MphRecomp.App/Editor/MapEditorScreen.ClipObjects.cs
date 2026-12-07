using System;
using System.Collections.Generic;
using System.Linq;
using MphRecomp.Arenas.Editor;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// Objects in the clipboard, and resizing (owner 2026-11-06: "select objects or blocks and copy and paste it and resize the
// size at which it pastes or has a feature to resize ... so someone can make an object and then copy and paste it and
// resize it"). A block copy (Ctrl+C / X / D) takes the start points, pickups, pads, teleporters, mode markers and lights in
// its box along (standing on its top; with an area, a light hanging within 1.6 units of it), held in clip cells so they
// turn, mirror, stretch and scale with the blocks; Cut and Delete take them away too. With an object picked (Select) and
// no area, Ctrl+C / X / D work on that object alone and Ctrl+V puts it on the aimed floor (a light: off the aimed face).
// Ctrl+] / Ctrl+[ (SizeStep) make things bigger / smaller: the area's blocks in place (every way at once, round the area's
// middle; up from a floor), else the picked light's reach, else the paste (a grid step: a copy pastes at the grid's size over the one it was
// copied on, and a light's reach scales with it). A paste leaves out what the map's limits have no room for, and says so.
public sealed partial class MapEditorScreen
{
    // a copied object: X Y Z and its target (TX TY TZ) in clip cells from the clip's low corner
    readonly record struct ClipMark(MapMarker M, Vector3 At, Vector3 To);

    List<ClipMark> _clipMarksBase = new(), _clipMarks = new();   // with _clipBase / _clip
    MapMarker? _objClip;                                          // one picked object copied (no block clip then)
    const float LightReachOff = 1.6f;                             // a light hangs 1.5 units off its face

    // the objects in the box from min to max (grid g): inside it or standing on it; with an area, the lights round it
    List<MapMarker> MarksIn(Vector3i min, Vector3i max, int g, bool area)
    {
        Vector3 lo = BlockWorld.ToWorld(min), hi = BlockWorld.ToWorld(max + new Vector3i(g, g, g));
        return _doc.Markers.Where(m =>
        {
            if (!Free(m)) return false;   // survey batch 2: a hidden or locked layer stays out of area copies and deletes
            Vector3 p = MarkerPos(m);
            float r = m.Kind == MapMarker.Light && area ? LightReachOff : 0.01f;
            return p.X >= lo.X - r && p.X <= hi.X + r && p.Y >= lo.Y - r && p.Y <= hi.Y + r && p.Z >= lo.Z - r && p.Z <= hi.Z + r;
        }).ToList();
    }

    static List<ClipMark> ToClipMarks(IEnumerable<MapMarker> marks, Vector3i min, int g)
    {
        Vector3 o = BlockWorld.ToWorld(min);
        float c = g * BlockWorld.Unit;
        return marks.Select(m => new ClipMark(m.Clone(), (MarkerPos(m) - o) / c, (MarkerTarget(m) - o) / c)).ToList();
    }

    // the clip's objects into the map with the clip's low corner at p (grid g); a light's reach times scale
    (int Placed, int Skipped) PlaceClipMarks(List<ClipMark> marks, Vector3i p, int g, float scale)
    {
        Vector3 o = BlockWorld.ToWorld(p);
        float c = g * BlockWorld.Unit;
        int placed = 0, skipped = 0;
        var added = new List<MapMarker>();
        foreach (ClipMark cm in marks)
        {
            MapMarker m = cm.M.Clone();
            Vector3 at = o + cm.At * c, to = o + cm.To * c;
            (m.X, m.Y, m.Z, m.TX, m.TY, m.TZ) = (at.X, at.Y, at.Z, to.X, to.Y, to.Z);
            if (m.Kind == MapMarker.Light && scale != 1) m.Radius = NearestReach(MapLighting.RadiusOf(m) * scale);
            if ((m.Kind is MapMarker.Shape or MapMarker.Volume || m.IsBoxObject) && scale != 1) (m.SX, m.SY, m.SZ) = (m.SX * scale, m.SY * scale, m.SZ * scale);
            if (m.Kind == MapMarker.Object && m.ItemType == MapMarker.ObjField && scale != 1) (m.SX, m.SY) = (m.SX * scale, m.SY * scale);
            if (m.Kind == MapMarker.Decal && scale != 1) (m.SX, m.SY) = (m.SX * scale, m.SY * scale);
            if (MarkFull(m) || MarkCrowded(m))
            {
                skipped++;
                continue;
            }
            _doc.Markers.Add(m);
            added.Add(m);
            placed++;
        }
        RenumberPasted(added);
        if (placed > 0) _markerVersion++;
        return (placed, skipped);
    }

    static float NearestReach(float want) => MapLighting.Radii.OrderBy(r => MathF.Abs(r - want)).First();

    // the map has as many of that kind as it can take (the one-of-a-kind mode markers: it has one)
    bool MarkFull(MapMarker m)
    {
        int n = _doc.Markers.Count(x => x.Kind == m.Kind);
        return m.Kind switch
        {
            MapMarker.Spawn => n >= SpawnMax,
            MapMarker.Item => n >= PickupMax,
            MapMarker.Pad => n >= PadMax,
            MapMarker.Tele => n >= TeleMax,
            MapMarker.Node => n >= NodeMax,
            MapMarker.Light => n >= LightMax,
            MapMarker.Shape => m.IsSolid ? SolidCount(_doc.Markers) >= SolidMax : PresetCount(_doc.Markers) >= ShapeMax,   // B1: own caps
            MapMarker.Volume => n >= VolumeMax,
            MapMarker.Decal => n >= DecalMax,
            MapMarker.Object => n >= ObjectMax,
            MapMarker.Flag => _doc.Markers.Any(x => x.Kind == MapMarker.Flag && x.ItemType == m.ItemType),
            _ => n > 0,
        };
    }

    // something already stands within a unit of it (lights only mind other lights, as when placing them; shapes and volumes
    // are boxes that may share a spot with anything)
    bool MarkCrowded(MapMarker m) => m.Kind is not (MapMarker.Shape or MapMarker.Volume or MapMarker.Decal or MapMarker.Object) &&
        _doc.Markers.Any(x => x != m && x.Kind is not (MapMarker.Shape or MapMarker.Volume or MapMarker.Decal or MapMarker.Object) && (x.Kind == MapMarker.Light) == (m.Kind == MapMarker.Light) &&
            (MarkerPos(x) - MarkerPos(m)).Length < 1);

    static string ObjectsText(int n) => n == 0 ? "" : n == 1 ? " and 1 object" : $" and {n} objects";

    static string SkippedText(int n) => n == 0 ? "" : $" ({n} object{(n == 1 ? "" : "s")} left out: the map is full of that kind, or something is already there)";

    // the clip's objects turned / mirrored as Transform does the blocks (dims: the clip's before the turn), facings too
    static List<ClipMark> TurnClipMarks(List<ClipMark> marks, Vector3i dims, int[] perm, bool[] flip)
    {
        Vector3 T(Vector3 o, bool point)
        {
            var n = new Vector3();
            for (int a = 0; a < 3; a++) n[perm[a]] = flip[a] ? (point ? dims[a] : 0) - o[a] : o[a];
            return n;
        }
        return marks.Select(cm =>
        {
            MapMarker m = cm.M.Clone();
            m.Yaw = TurnYaw(m.Yaw, d => T(d, false));
            if ((m.Kind == MapMarker.Volume || m.IsBoxObject) && perm[0] == 2) (m.SX, m.SZ) = (m.SZ, m.SX);   // a volume has no turn: its box turns
            return new ClipMark(m, T(cm.At, true), T(cm.To, true));
        }).ToList();
    }

    static float TurnYaw(float yaw, Func<Vector3, Vector3> turn)
    {
        Vector3 f = turn(new Vector3(MathF.Sin(yaw), 0, -MathF.Cos(yaw)));
        float y = MathF.Atan2(f.X, -f.Z);
        return (y % MathF.Tau + MathF.Tau) % MathF.Tau;
    }

    static List<ClipMark> StretchClipMarks(List<ClipMark> marks, Vector3i k)
    {
        var s = new Vector3(k.X, k.Y, k.Z);
        return marks.Select(cm => cm with { M = StretchSize(cm.M, s), At = cm.At * s, To = cm.To * s }).ToList();
    }

    // a shape's or volume's size with the clip's stretch (a shape's own X runs along the world's Z when it's turned a quarter)
    static MapMarker StretchSize(MapMarker m, Vector3 s)
    {
        bool field = m.Kind == MapMarker.Object && m.ItemType == MapMarker.ObjField;
        if (m.Kind is not (MapMarker.Shape or MapMarker.Volume) && !m.IsBoxObject && !field) return m;
        m = m.Clone();
        bool across = (m.Kind == MapMarker.Shape || field) && MathF.Abs(MathF.Sin(m.Yaw)) > 0.5f;
        (m.SX, m.SY, m.SZ) = (m.SX * (across ? s.Z : s.X), m.SY * s.Y, m.SZ * (across ? s.X : s.Z));
        return m;
    }

    // ---- one picked object ----

    void CopyPicked(bool cut)
    {
        MapMarker m = _picked!;
        string name = ObjectName(m);
        _objClip = m.Clone();
        (_clip, _clipBase, _clipK) = (null, null, Vector3i.One);
        _clipMarks = _clipMarksBase = new();
        string where = m.Kind == MapMarker.Light ? "a face" : "a floor";
        if (cut)
        {
            DeletePicked();
            Say($"{name} cut: aim at {where} and Ctrl+V to put it there", 5);
        }
        else Say($"{name} copied: aim at {where} and Ctrl+V to put a copy there (Ctrl+D: one beside it)", 5);
    }

    void PasteObject()
    {
        MapMarker m = _objClip!;
        if (!_hasSel)
        {
            Say(m.Kind == MapMarker.Light ? "aim at a face to paste the light off it" : "aim at a floor to paste it there");
            return;
        }
        if (m.Kind == MapMarker.Decal)
        {
            // a decal sticks on any face, turned to it
            MapMarker f = m.Clone();
            FaceDecal(f, _hitNormal);
            PutCopy(f, Spot, "pasted");
            return;
        }
        Vector3 p;
        if (m.Kind == MapMarker.Light)
        {
            var n = Vector3.Zero;
            n[_selAxis] = _selSide == 1 ? 1 : -1;
            p = Spot + n * 1.5f;
        }
        else if (_selAxis == 1 && _selSide == 1) p = m.Kind == MapMarker.Shape ? SnapShape(m, _hitPoint, 1) : Spot;   // Object snap
        else
        {
            Say("that pastes on a floor: aim at one");
            return;
        }
        PutCopy(m, p, "pasted");
    }

    // Ctrl+D with an object picked: a copy beside it, to the camera's right (EDIT > Duplicate copies / gap: a row of them,
    // each the gap's grid cells further on; one undo step, the last copy picked)
    void DuplicatePicked()
    {
        MapMarker m = _picked!;
        var right = new Vector3(MathF.Cos(_yaw), 0, MathF.Sin(_yaw));
        float step = m.Kind == MapMarker.Pad ? MapPads.PadRadius * 2 + 0.5f : 2;
        if (m.Kind == MapMarker.Decal)
        {
            // along its own face, to its right
            Vector3[] k = DecalMesher.Corners(m);
            (right, step) = ((k[1] - k[0]).Normalized(), m.SX + 0.25f);
        }
        int count = DupCounts[_dupCount];
        step += DupGaps[_dupGap] * Grids[_gridIndex] * BlockWorld.Unit;
        // Object snap (B1): the row runs along X or Z and each copy lands on the grid (a decal keeps to its own face)
        bool snap = ObjectSnap && m.Kind != MapMarker.Decal;
        if (snap) right = MathF.Abs(right.X) >= MathF.Abs(right.Z) ? new Vector3(MathF.Sign(right.X), 0, 0) : new Vector3(0, 0, MathF.Sign(right.Z));
        // a shape / free solid steps by its own width along the row (plus the gap), measured from where it is, so each copy
        // sits flush against the one before even when the original is off the grid (owner 2026-11-27, Magnet.cs)
        bool wide = snap && m.Kind == MapMarker.Shape;
        if (wide)
        {
            (Vector3 lo, Vector3 hi) = ShapeMesher.Bounds(m);
            step = (right.X != 0 ? hi.X - lo.X : hi.Z - lo.Z) + DupGaps[_dupGap] * Grids[_gridIndex] * BlockWorld.Unit;
        }
        Vector3 At(int k)
        {
            Vector3 p = MarkerPos(m) + right * (step * k);
            return !snap || wide ? p : SnapSpot(p, 1);
        }
        if (count == 1)
        {
            PutCopy(m, At(1), "duplicated");
            return;
        }
        (byte[]? before, long v) = BeginEdit(false);
        MapMarker? last = null;
        string? why = null;
        int made = 0;
        for (int k = 1; k <= count; k++)
        {
            if (NewCopy(m, At(k), out why) is not MapMarker c) break;
            _doc.Markers.Add(c);
            (last, made) = (c, made + 1);
        }
        if (made > 0) _markerVersion++;
        EndEdit(before, v, false, $"duplicate an object x{made}");
        if (last == null)
        {
            Say(why ?? "no room for a copy there");
            return;
        }
        _picked = last;
        _pickedIndex = _doc.Markers.IndexOf(last);
        Say($"{ObjectName(m)} duplicated x{made}" + (made < count && why != null ? $" (then: {why})" : "") + " (drag the last one to move it)", 5);
    }

    // a copy of src at p, not yet in the map; null (and why) when the map can't take it there
    MapMarker? NewCopy(MapMarker src, Vector3 p, out string? why)
    {
        MapMarker m = src.Clone();
        Vector3 d = p - MarkerPos(m);
        (m.X, m.Y, m.Z, m.TX, m.TY, m.TZ) = (p.X, p.Y, p.Z, m.TX + d.X, m.TY + d.Y, m.TZ + d.Z);
        why = null;
        if (MarkFull(m))
        {
            why = m.Kind is MapMarker.Flag or MapMarker.Octo or MapMarker.Drop or MapMarker.Defend
                ? "a map has only one of those: drag the one there is to move it"
                : "the map has as many of those as it can take; X deletes one";
            return null;
        }
        if (MarkCrowded(m))
        {
            why = "something is already there: aim somewhere else";
            return null;
        }
        // a room object's copy gets its own number; it still sends to what the original sends to
        if (m.Kind == MapMarker.Object) m.Id = NextObjectId();
        return m;
    }

    // a copy of src at p (a pad's landing spot / a teleporter's exit moves with it), picked so it can be dragged on
    void PutCopy(MapMarker src, Vector3 p, string what)
    {
        if (NewCopy(src, p, out string? why) is not MapMarker m)
        {
            Say(why!);
            return;
        }
        (byte[]? before, long v) = BeginEdit(false);
        _doc.Markers.Add(m);
        _markerVersion++;
        EndEdit(before, v, false, what == "pasted" ? "paste an object" : "duplicate an object");
        _picked = m;
        _pickedIndex = _doc.Markers.IndexOf(m);
        Say($"{ObjectName(m)} {what} (Ctrl+V / Ctrl+D again: another; drag it to move it)", 4);
    }

    void TurnObject((int[] Perm, bool[] Flip) t, string what)
    {
        Vector3 T(Vector3 o)
        {
            var n = new Vector3();
            for (int a = 0; a < 3; a++) n[t.Perm[a]] = t.Flip[a] ? -o[a] : o[a];
            return n;
        }
        MapMarker m = _objClip!;
        m.Yaw = TurnYaw(m.Yaw, T);
        Vector3 to = MarkerPos(m) + T(MarkerTarget(m) - MarkerPos(m));
        (m.TX, m.TY, m.TZ) = (to.X, to.Y, to.Z);
        Say($"the copied {ObjectName(m)} is {what}: Ctrl+V pastes it");
    }

    // ---- bigger / smaller ----

    void StepSize(int step)
    {
        if (_hasArea && !_dragging)
        {
            StretchArea(new Vector3i(step, step, step), centred: true);
            return;
        }
        if (_picked?.Kind == MapMarker.Light)
        {
            MapMarker m = _picked;
            int k = Array.IndexOf(MapLighting.Radii, MapLighting.RadiusOf(m));
            int n = Math.Clamp((k < 0 ? 2 : k) + step, 0, MapLighting.Radii.Length - 1);
            if (n == k)
            {
                Say(step > 0 ? "that's the farthest a light reaches" : "that's the shortest a light reaches");
                return;
            }
            (byte[]? before, long v) = BeginEdit(false);
            m.Radius = MapLighting.Radii[n];
            _markerVersion++;
            EndEdit(before, v, false, "light reach");
            Say($"{ObjectName(m)} reaches {m.Radius:0} units");
            return;
        }
        if (_objClip != null)
        {
            Say("a copied object pastes at its own size: copy blocks (with what stands on them) to paste them bigger or smaller");
            return;
        }
        if (_clip == null)
        {
            Say("Ctrl+] / Ctrl+[ scale a selection: drag an area (F) round some blocks to scale them in place, pick a light (Select) for its reach, or copy blocks (Ctrl+C) to paste them bigger or smaller", 6);
            return;
        }
        int gi = Math.Clamp(_gridIndex + step, 0, Grids.Length - 1);
        if (gi == _gridIndex)
        {
            Say(step > 0 ? "that's the biggest grid: Ctrl+Shift+arrows / PgUp stretch the copy further" : "that's the smallest grid (0.25 units)");
            return;
        }
        _gridIndex = gi;
        Say($"the copy pastes at {SizeText(Grids[gi])}, {DimsText(_clip.Dims * Grids[gi])} units (grid {Grids[gi] * BlockWorld.Unit:0.##}): Ctrl+V pastes it", 5);
    }

    string SizeText(int g) => g == _clipG ? "its own size" : g > _clipG ? $"{g / _clipG}x the size" : $"1/{_clipG / g} the size";

    static string DimsText(Vector3i steps) =>
        $"{steps.X * BlockWorld.Unit:0.##} x {steps.Y * BlockWorld.Unit:0.##} x {steps.Z * BlockWorld.Unit:0.##}";
}
