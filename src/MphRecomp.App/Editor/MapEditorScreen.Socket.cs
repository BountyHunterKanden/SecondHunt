using System;
using System.Collections.Generic;
using MphRecomp.Arenas.Editor;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// E7b wall sockets (docs/MAP_EDITOR.md section 6): with BUILD > Room object (a door or a force field) or Element, aiming
// at a wall shows the opening it would cut, green when it fits, red with the reason; ; or \ places it standing in the
// wall, facing along it, and cuts the opening through (BlockWorld.FindSocket / Carve). On a floor they place as before.
public sealed partial class MapEditorScreen
{
    BlockWorld.Socket? _socket;
    (Vector3 Hit, int Axis, int Side, float W, float H, int Version) _socketKey;

    bool ObjectTool => ClickTool.StartsWith("room object", StringComparison.Ordinal);
    bool ElementTool => ClickTool.StartsWith("element", StringComparison.Ordinal);

    // a door's opening: the kit door walls' gaps (MapPrefab.DoorWall)
    static (float W, float H) DoorGap(int variant) => Math.Clamp(variant, 0, 3) switch
    {
        1 => (1.5f, 2f),
        2 => (4.5f, 6.5f),
        _ => (4.5f, 3.5f),
    };

    // the opening the next ; or \ would cut, and what it is; null = that item doesn't go in walls
    (float W, float H, string What)? SocketItem(bool element)
    {
        if (element)
        {
            var c = ChosenElem;
            if (c.Mount is not (null or MapElements.Mount.Window)) return null;   // floor, wall-face and ceiling pieces cut nothing
            MapElements.Piece? p = c.Room == "" ? null : MapElements.Get(c.Room, c.Node);
            if (p == null) return null;
            float w = MathF.Max(p.Size.X, p.Size.Z) , h = p.Size.Y;
            if (c.Mount == null) return (MathF.Max(0.25f, p.Size.X), MathF.Max(0.25f, h), "the element");
            // a window's opening: whole steps just inside the pane, so its edges sit in the cut wall and no gap shows
            static float Inside(float v) => MathF.Max(BlockWorld.Unit, MathF.Floor(v / BlockWorld.Unit) * BlockWorld.Unit);
            return (Inside(w), Inside(h), c.Label.Split(" (")[0].ToLowerInvariant());
        }
        if (_objType == MapMarker.ObjDoor)
        {
            (float w, float h) = DoorGap(0);
            return (w, h, "the door");
        }
        if (_objType == MapMarker.ObjField) return (4, 4, "the force field");
        return null;
    }

    // the aimed wall's socket for that item (kept while the aim, the item and the map stay)
    BlockWorld.Socket? AimedSocket(bool element)
    {
        if (!_hasSel || _selAxis == 1 || _selShape != null || SocketItem(element) is not { } item) return null;
        var key = (_hitPoint, _selAxis, _selSide, item.W, item.H, _world.Version);
        if (_socket == null || key != _socketKey)
        {
            _socket = _world.FindSocket(_hitPoint, _selAxis, _selSide, item.W, item.H, element && ChosenElem.Mount == MapElements.Mount.Window);
            _socketKey = key;
        }
        return _socket;
    }

    // PlaceObject / PlaceElement aimed at a wall: true = handled (placed, or refused with a message)
    bool PlaceInWall(bool element, Func<BlockWorld.Socket, MapMarker> make, string editName)
    {
        if (!_hasSel || _selAxis == 1) return false;
        if (SocketItem(element) is not { } item) return false;
        BlockWorld.Socket? k = AimedSocket(element);
        if (k == null) return false;
        if (k.Refused != null)
        {
            Say($"{item.What} can't go in this wall: {k.Refused}", 5);
            return true;
        }
        (byte[]? before, long v) = BeginEdit(false);
        _world.Carve(k);
        MapMarker m = make(k);
        _doc.Markers.Add(m);
        _markerVersion++;
        EndEdit(before, v, false, editName);
        Remesh();
        Say($"{item.What} stands in the wall: a {item.W:0.##} x {item.H:0.##} opening cut through ({k.Depth:0.##} thick); Ctrl+Z puts the wall back", 6);
        return true;
    }

    void SocketLines(List<float> lines)
    {
        bool element = ElementTool;
        if (!element && !ObjectTool) return;
        BlockWorld.Socket? k = AimedSocket(element);
        if (k == null) return;
        var pad = new Vector3(0.04f);
        if (k.Refused == null)
        {
            CubeLines(lines, k.Low - pad, k.High + pad, new Vector3(0.3f, 1, 0.35f));
            Line(lines, k.Bottom, k.Bottom + k.Normal * 1.2f, new Vector3(0.3f, 1, 0.35f));
            return;
        }
        // refused: a red outline of the opening it wanted on the wall face
        if (SocketItem(element) is not { } item) return;
        int across = _selAxis == 0 ? 2 : 0;
        Vector3 lo = _hitPoint, hi = _hitPoint;
        lo[across] -= item.W / 2; hi[across] += item.W / 2;
        if (element && ChosenElem.Mount == MapElements.Mount.Window) lo.Y -= item.H / 2;   // a window sits round the aim
        hi.Y = lo.Y + item.H;
        CubeLines(lines, lo - pad, hi + pad, new Vector3(1, 0.25f, 0.2f));
    }

    string? SocketHint
    {
        get
        {
            bool element = ElementTool;
            if (!element && !ObjectTool) return null;
            BlockWorld.Socket? k = AimedSocket(element);
            if (k == null || SocketItem(element) is not { } item) return null;
            string key = element ? "\\" : ";";
            return k.Refused == null
                ? $"IN THE WALL (green):   {key} places {item.What} in a {item.W:0.##} x {item.H:0.##} opening cut through the wall ({k.Depth:0.##} thick)   aim at a floor to stand it free"
                : $"CAN'T GO IN THIS WALL (red):   {k.Refused}   (aim at a floor to stand it free)";
        }
    }
}
