using System;
using System.Collections.Generic;
using System.Linq;
using MphRecomp.Arenas.Editor;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// Q3 VOLUMES (docs/MAP_EDITOR.md 10b): N puts a volume of the chosen type (Shift+N: the next type) on the aimed floor, or,
// with an area selected, fills the area's 3D box (Alt+wheel gives it a depth; with no depth: the area and 4 units up off
// it). Pick one (Tab) to change its type and size; X deletes it. The types: a kill zone (a vanilla death volume), a no-bot
// zone (no bots' map there), water (swim + the underwater tint, its surface drawn), invisible walls (players only / shots
// only / both) and the pass-through presets put on every face inside (hologram, shoot-through, reflect, no-scan). The
// compiler (MapCompiler) builds them; here they are coloured line boxes.
public sealed partial class MapEditorScreen
{
    int _volType;
    public const int VolumeMax = 24;
    const float VolumeTall = 4;            // a volume put on an area with no depth: this high off it

    static readonly Vector3[] VolumeColors =
    {
        new(1, 0.15f, 0.1f),       // kill zone
        new(1, 0.6f, 0.1f),        // no bots
        new(0.2f, 0.55f, 1),       // water
        new(0.9f, 0.9f, 0.3f),     // wall: players
        new(1, 0.45f, 0.75f),      // wall: shots
        new(0.85f, 0.85f, 0.85f),  // wall: both
        new(0.3f, 0.8f, 1),        // faces: hologram
        new(0.6f, 1, 0.3f),        // faces: shoot-through
        new(1, 0.4f, 1),           // faces: reflect
        new(0.5f, 1, 0.7f),        // faces: no-scan
        new(1, 1, 1),              // room portal
    };

    static readonly string[] VolumeHelp =
    {
        "a hunter inside dies (bots keep out)",
        "bots don't walk there",
        "swim (jump swims up), underwater tint",
        "stops hunters, shots go through",
        "stops shots, hunters go through",
        "stops hunters and shots",
        "faces inside: hunters + shots pass",
        "faces inside: shots pass",
        "faces inside: beams bounce off",
        "faces inside: scan visor sees through",
        "a doorway between two rooms: across its thin side",
    };

    static string VolumeName(int type) => MapMarker.VolumeNames[Math.Clamp(type, 0, MapMarker.VolTypes - 1)];

    // the size a volume put on a floor starts at (width, height, depth)
    static Vector3 VolumeStartSize(int type) => type switch
    {
        MapMarker.VolKill => new(4, 1, 4),
        MapMarker.VolNoBots => new(6, 3, 6),
        MapMarker.VolWater => new(8, 2, 8),
        MapMarker.VolWallPlayers or MapMarker.VolWallShots or MapMarker.VolWall or MapMarker.VolPortal => new(4, 4, 1),
        _ => new(4, 4, 4),
    };

    void PlaceVolume()
    {
        if (_doc.Markers.Count(m => m.Kind == MapMarker.Volume) >= VolumeMax)
        {
            Say($"that's the most volumes a map can have ({VolumeMax}); X deletes one");
            return;
        }
        Vector3 lo, hi;
        if (_hasArea && !_dragging)
        {
            DepthBox(out Vector3i min, out Vector3i max);
            lo = BlockWorld.ToWorld(min);
            hi = BlockWorld.ToWorld(max + new Vector3i(_areaG));
            if (_areaDepth == 0)
            {
                // no depth: the area's face and VolumeTall out from it
                float face = _areaSide == 1 ? hi[_areaAxis] : lo[_areaAxis];
                lo[_areaAxis] = _areaSide == 1 ? face : face - VolumeTall;
                hi[_areaAxis] = _areaSide == 1 ? face + VolumeTall : face;
            }
        }
        else if (_hasSel && _selAxis == 1 && _selSide == 1)
        {
            Vector3 size = VolumeStartSize(_volType);
            // a wall stands across the view
            if (size.Z < size.X && MathF.Abs(MathF.Sin(_yaw)) > MathF.Abs(MathF.Cos(_yaw))) size = new Vector3(size.Z, size.Y, size.X);
            lo = SnapSpot(_hitPoint - new Vector3(size.X / 2, 0, size.Z / 2), 1);   // Object snap: its corner on the grid
            hi = lo + size;
        }
        else
        {
            Say("volumes: aim at a floor and press N, or select an area first (F) and the volume fills its 3D box");
            return;
        }
        (byte[]? before, long v) = BeginEdit(false);
        var mk = new MapMarker { Kind = MapMarker.Volume, ItemType = _volType };
        SetVolumeBox(mk, lo, hi);
        _doc.Markers.Add(mk);
        _markerVersion++;
        EndEdit(before, v, false, "place a volume");
        Say($"{VolumeName(_volType)} placed, {mk.SX:0.#} x {mk.SY:0.#} x {mk.SZ:0.#}: {VolumeHelp[_volType]} (pick it with Tab to size it)", 6);
    }

    static void SetVolumeBox(MapMarker m, Vector3 lo, Vector3 hi)
    {
        Vector3 size = hi - lo;
        m.X = lo.X + size.X / 2; m.Y = lo.Y; m.Z = lo.Z + size.Z / 2;
        m.SX = size.X; m.SY = size.Y; m.SZ = size.Z;
    }

    // a volume's size step: half units up to 2, then whole ones
    static float StepSize(float s, int dir) => MathF.Max(0.5f, s + dir * (s < 2 || s == 2 && dir < 0 ? 0.5f : 1));

    // the script's volume=type;x;y;z;w;h;d: a volume of that type, bottom centre x y z, that size
    public void AddVolume(int type, Vector3 bottom, Vector3 size)
    {
        (byte[]? before, long v) = BeginEdit(false);
        _doc.Markers.Add(new MapMarker { Kind = MapMarker.Volume, ItemType = Math.Clamp(type, 0, MapMarker.VolTypes - 1),
            X = bottom.X, Y = bottom.Y, Z = bottom.Z, SX = size.X, SY = size.Y, SZ = size.Z });
        _markerVersion++;
        EndEdit(before, v, false, "place a volume");
        Say($"{VolumeName(type)} placed");
    }

    // a volume: its box in its type's colour; water adds lines across its top, a kill zone a cross on each side
    void VolumeMarkLines(List<float> lines, MapMarker m)
    {
        (Vector3 lo, Vector3 hi) = m.VolumeBox();
        Vector3 c = VolumeColors[Math.Clamp(m.ItemType, 0, VolumeColors.Length - 1)];
        CubeLines(lines, lo, hi, c);
        if (m.ItemType == MapMarker.VolWater)
        {
            for (float x = lo.X + 1; x < hi.X; x += 1) Line(lines, new Vector3(x, hi.Y, lo.Z), new Vector3(x, hi.Y, hi.Z), c);
        }
        else if (m.ItemType == MapMarker.VolKill)
        {
            Line(lines, new Vector3(lo.X, lo.Y, lo.Z), new Vector3(hi.X, hi.Y, lo.Z), c);
            Line(lines, new Vector3(hi.X, lo.Y, lo.Z), new Vector3(lo.X, hi.Y, lo.Z), c);
            Line(lines, new Vector3(lo.X, lo.Y, hi.Z), new Vector3(hi.X, hi.Y, hi.Z), c);
            Line(lines, new Vector3(hi.X, lo.Y, hi.Z), new Vector3(lo.X, hi.Y, hi.Z), c);
        }
        else if (m.ItemType >= MapMarker.VolWallPlayers && m.ItemType <= MapMarker.VolWall)
        {
            // walls: dashed diagonals on the two big sides
            bool alongX = m.SX >= m.SZ;
            if (alongX)
            {
                Dashed(lines, new Vector3(lo.X, lo.Y, lo.Z), new Vector3(hi.X, hi.Y, lo.Z), c);
                Dashed(lines, new Vector3(lo.X, lo.Y, hi.Z), new Vector3(hi.X, hi.Y, hi.Z), c);
            }
            else
            {
                Dashed(lines, new Vector3(lo.X, lo.Y, lo.Z), new Vector3(lo.X, hi.Y, hi.Z), c);
                Dashed(lines, new Vector3(hi.X, lo.Y, lo.Z), new Vector3(hi.X, hi.Y, hi.Z), c);
            }
        }
    }

    // the picked panel's rows for a volume (PickedProps)
    void VolumeProps(List<PropRow> rows, MapMarker m)
    {
        rows.Add(new("Volume", VolumeName(m.ItemType), PropKind.Step));
        rows.Add(new("Does", VolumeHelp[Math.Clamp(m.ItemType, 0, VolumeHelp.Length - 1)], PropKind.Info));
        rows.Add(new("Width (X)", $"{m.SX:0.#}", PropKind.Step));
        rows.Add(new("Depth (Z)", $"{m.SZ:0.#}", PropKind.Step));
        rows.Add(new("Tall", $"{m.SY:0.#}", PropKind.Step));
        rows.Add(new("Bottom", $"{m.Y:0.#}", PropKind.Step));
    }

    // a < > on a volume's row; false = not a volume row
    bool StepVolume(MapMarker m, string label, int dir)
    {
        switch (label)
        {
        case "Volume":
            m.ItemType = (m.ItemType + dir + MapMarker.VolTypes) % MapMarker.VolTypes;
            Say($"{VolumeName(m.ItemType)}: {VolumeHelp[m.ItemType]}");
            return true;
        case "Width (X)": m.SX = StepSize(m.SX, dir); return true;
        case "Depth (Z)": m.SZ = StepSize(m.SZ, dir); return true;
        case "Tall": m.SY = StepSize(m.SY, dir); return true;
        case "Bottom": m.Y += dir * 0.5f; return true;
        }
        return false;
    }
}
