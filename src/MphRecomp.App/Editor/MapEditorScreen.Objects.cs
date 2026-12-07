using System;
using System.Collections.Generic;
using System.Linq;
using MphRecomp.Arenas.Editor;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// Q7 ROOM OBJECTS (docs/MAP_EDITOR.md 10b): ; puts an object of the chosen kind (Shift+;: the next kind) on the aimed floor,
// facing the way the camera looks: a door (its type and lock: a beam, a bomb, or sealed until a trigger opens it), a force
// field (a beam lock or sealed, its size), a moving platform (its model, a path end, speed, wait at the ends, one way or back
// and forth, moving or waiting for a trigger), a trigger (a box: walking in, bots too or a shot sets it off, it sends open /
// start or close / stop to the object it's linked to, once or every time), an artifact or octolith (its stand; picking it
// up can send to a linked object) and a morph camera (a box: the camera pulls back in morph ball there). Each object has its
// own number (Id) that a trigger's or an artifact's "Sends to" names. Pick one (Tab) for its panel; the picked object's
// links glow (what it sends to, what sends to it, a platform's path). The compiler (MapCompiler.AddObjects) builds them
// as the campaign's entities, played through GameState's free room; here they are coloured lines.
public sealed partial class MapEditorScreen
{
    int _objType = MapMarker.EditorObjectTypes[0];   // doors are left out of the map maker for now (MapMarker.DoorsInEditor)
    public const int ObjectMax = 64;

    static readonly Vector3[] ObjectColors =
    {
        new(0.7f, 0.85f, 1),    // door (a locked one: its lock's colour)
        new(0.4f, 0.9f, 1),     // force field
        new(0.75f, 0.75f, 0.8f),// platform
        new(1, 0.8f, 0.2f),     // trigger
        new(1, 0.85f, 0.3f),    // artifact
        new(0.8f, 0.6f, 1),     // morph camera
    };

    // a lock's colour: none, the eight beams (the door's palette), bomb, sealed
    static readonly Vector3[] LockColors =
    {
        new(0.7f, 0.85f, 1),    // none
        new(1, 0.65f, 0.25f),   // Power Beam
        new(1, 0.95f, 0.3f),    // Volt Driver
        new(0.4f, 1, 0.45f),    // Missile
        new(0.55f, 0.85f, 0.3f),// Battlehammer
        new(1, 0.3f, 0.3f),     // Imperialist
        new(0.55f, 0.85f, 1),   // Judicator
        new(1, 0.45f, 0.1f),    // Magmaul
        new(0.3f, 1, 0.85f),    // Shock Coil
        new(1, 0.55f, 0.9f),    // bomb
        new(0.55f, 0.55f, 0.55f),// sealed
    };

    static readonly string[] ObjectHelp =
    {
        "opens when shot (its lock: the beam it needs, a bomb, or sealed until a trigger opens it)",
        "a wall of light: its beam breaks it, or a trigger turns it off",
        "moves between its start and its path end",
        "a box: walking in (or a shot) sends open / close to its linked object",
        "picked up in the match; can open / start its linked object",
        "in morph ball inside its box, the camera pulls back",
    };

    static string ObjTypeName(int t) => MapMarker.ObjectNames[Math.Clamp(t, 0, MapMarker.ObjectTypes - 1)];

    // a door's half width and height (MphRead's door models)
    static (float HalfWidth, float Height) DoorSize(int variant) => Math.Clamp(variant, 0, 3) switch
    {
        1 => (0.7f, 2.0f),   // morph ball
        2 => (3.5f, 7.0f),   // boss
        3 => (1.4f, 4.0f),   // thin
        _ => (1.4f, 4.8f),   // Alimbic
    };

    int NextObjectId() => _doc.Markers.Where(m => m.Kind == MapMarker.Object).Select(m => m.Id).DefaultIfEmpty(0).Max() + 1;

    MapMarker? ObjectById(int id) => id <= 0 ? null : _doc.Markers.FirstOrDefault(m => m.Kind == MapMarker.Object && m.Id == id);

    // the objects whose trigger / pickup sends to m
    IEnumerable<MapMarker> LinkedFrom(MapMarker m) => m.Kind != MapMarker.Object || m.Id <= 0 ? Enumerable.Empty<MapMarker>()
        : _doc.Markers.Where(x => x != m && x.SendsLink && x.Link == m.Id);

    // an object deleted: whatever sent to it sends to nothing
    void UnlinkObject(MapMarker gone)
    {
        if (gone.Kind != MapMarker.Object || gone.Id <= 0) return;
        foreach (MapMarker x in _doc.Markers.Where(x => x.Kind == MapMarker.Object && x.Link == gone.Id)) x.Link = 0;
    }

    // pasted objects get new numbers; a link to one of the pasted group goes to its new copy, a link elsewhere stays if that
    // object is still in the map
    void RenumberPasted(List<MapMarker> added)
    {
        List<MapMarker> objs = added.Where(m => m.Kind == MapMarker.Object).ToList();
        if (objs.Count == 0) return;
        var map = new Dictionary<int, int>();
        int next = _doc.Markers.Where(m => m.Kind == MapMarker.Object && !objs.Contains(m)).Select(m => m.Id).DefaultIfEmpty(0).Max() + 1;
        foreach (MapMarker m in objs)
        {
            if (m.Id > 0) map.TryAdd(m.Id, next);
            m.Id = next++;
        }
        foreach (MapMarker m in objs)
        {
            if (m.Link <= 0) continue;
            m.Link = map.TryGetValue(m.Link, out int to) ? to
                : _doc.Markers.Any(x => x.Kind == MapMarker.Object && !objs.Contains(x) && x.Id == m.Link) ? m.Link : 0;
        }
    }

    void PlaceObject()
    {
        if (_doc.Markers.Count(m => m.Kind == MapMarker.Object) >= ObjectMax)
        {
            Say($"that's the most objects a map can have ({ObjectMax}); X deletes one");
            return;
        }
        // E7b: a door or force field aimed at a wall stands in it and cuts its opening
        if (PlaceInWall(false, k => NewObject(_objType, k.Bottom, k.Yaw), "place an object in a wall")) return;
        if (!_hasSel || _selAxis != 1 || _selSide != 1)
        {
            Say($"{ObjTypeName(_objType).ToLowerInvariant()}: aim at a floor and press ; ({ObjectHelp[_objType]})");
            return;
        }
        float yaw = MathF.Round(_yaw / (MathF.PI / 4)) * (MathF.PI / 4);
        // a door / field across the view faces the camera (you walk through it the way you look)
        MapMarker m = NewObject(_objType, Spot, (yaw % MathF.Tau + MathF.Tau) % MathF.Tau);
        (byte[]? before, long v) = BeginEdit(false);
        _doc.Markers.Add(m);
        _markerVersion++;
        EndEdit(before, v, false, "place an object");
        Say($"{ObjTypeName(m.ItemType).ToLowerInvariant()} {m.Id} placed: {ObjectHelp[m.ItemType]} (pick it with Tab for its settings)", 6);
    }

    MapMarker NewObject(int type, Vector3 at, float yaw)
    {
        type = Math.Clamp(type, 0, MapMarker.ObjectTypes - 1);
        var m = new MapMarker { Kind = MapMarker.Object, ItemType = type, X = at.X, Y = at.Y, Z = at.Z, TX = at.X, TY = at.Y, TZ = at.Z, Yaw = yaw, Id = NextObjectId() };
        switch (type)
        {
        case MapMarker.ObjField:
            (m.SX, m.SY, m.SZ) = (4, 4, 0.5f);
            break;
        case MapMarker.ObjPlatform:
            (m.TY, m.Speed, m.Wait) = (at.Y + 4, 4, 1);
            break;
        case MapMarker.ObjTrigger:
        case MapMarker.ObjMorphCam:
            (m.SX, m.SY, m.SZ) = (2, 2, 2);
            break;
        case MapMarker.ObjArtifact:
            m.Base = true;
            break;
        }
        return m;
    }

    // the script's objectat=type;x;y;z;yaw (yaw in degrees): an object there, picked (prop= then sets it)
    public void AddObject(int type, Vector3 at, float yawDeg)
    {
        MapMarker m = NewObject(type, at, yawDeg * MathF.PI / 180);
        (byte[]? before, long v) = BeginEdit(false);
        _doc.Markers.Add(m);
        _markerVersion++;
        EndEdit(before, v, false, "place an object");
        _picked = m;
        _pickedIndex = _doc.Markers.IndexOf(m);
        Say($"{ObjectName(m)} placed");
    }

    // the script's link=from;to: object number from sends to object number to
    public void LinkObjects(int from, int to)
    {
        MapMarker? a = ObjectById(from);
        if (a == null || !a.SendsLink || ObjectById(to) is not MapMarker b || !b.IsLinkTarget) return;
        (byte[]? before, long v) = BeginEdit(false);
        a.Link = to;
        _markerVersion++;
        EndEdit(before, v, false, "link an object");
        Say($"{ObjectName(a)} sends to {ObjectName(b)}");
    }

    // the script's prop=Label;dir: the picked object's panel row by its label, < (-1) / > (1), or pressed (0)
    public void PropByName(string label, int dir)
    {
        IReadOnlyList<PropRow> rows = PickedProps;
        for (int r = 0; r < rows.Count; r++)
        {
            if (!string.Equals(rows[r].Label, label, StringComparison.OrdinalIgnoreCase)) continue;
            if (dir == 0) PressProp(r);
            else StepProp(r, dir);
            return;
        }
    }

    static Vector3 ObjRight(MapMarker m) => new(MathF.Cos(m.Yaw), 0, MathF.Sin(m.Yaw));
    static Vector3 ObjFacing(MapMarker m) => new(MathF.Sin(m.Yaw), 0, -MathF.Cos(m.Yaw));

    // the box round an object (end 1: a platform's path end), for picking and the select outline
    static (Vector3 Lo, Vector3 Hi) ObjectBox(MapMarker m, int end)
    {
        Vector3 p = end == 1 ? MarkerTarget(m) : MarkerPos(m);
        switch (m.ItemType)
        {
        case MapMarker.ObjDoor:
        case MapMarker.ObjField:
        {
            (float hw, float h) = m.ItemType == MapMarker.ObjDoor ? DoorSize(m.Variant) : (MathF.Max(0.25f, m.SX / 2), MathF.Max(0.5f, m.SY));
            Vector3 r = ObjRight(m) * hw, f = ObjFacing(m) * 0.3f;
            Vector3 a = p - r - f, b = p + r + f;
            return (Vector3.ComponentMin(a, b), Vector3.ComponentMax(a, b) + new Vector3(0, h, 0));
        }
        case MapMarker.ObjPlatform:
            return (p - new Vector3(1.5f, 0.2f, 1.5f), p + new Vector3(1.5f, 0.2f, 1.5f));
        case MapMarker.ObjArtifact:
            return (p - new Vector3(0.5f, 0, 0.5f), p + new Vector3(0.5f, 1.6f, 0.5f));
        default:
            return m.VolumeBox();
        }
    }

    static Vector3 ObjectMiddle(MapMarker m)
    {
        (Vector3 lo, Vector3 hi) = ObjectBox(m, 0);
        return (lo + hi) / 2;
    }

    Vector3 ObjectColor(MapMarker m)
    {
        Vector3 c = m.ItemType switch
        {
            MapMarker.ObjDoor => LockColors[Math.Clamp(m.Lock, 0, LockColors.Length - 1)],
            MapMarker.ObjField => m.Lock >= 8 ? LockColors[MapMarker.DoorLockSealed] : LockColors[Math.Clamp(m.Lock + 1, 1, 8)],
            MapMarker.ObjArtifact when m.Variant >= 8 => new Vector3(0.6f, 1, 0.6f),
            _ => ObjectColors[Math.Clamp(m.ItemType, 0, ObjectColors.Length - 1)],
        };
        return m.Off ? c * 0.5f : c;
    }

    // an object's lines in the world: a door's frame, a field's grid, a platform's two stops and path, a trigger's box, an
    // artifact's gem and stand, a morph camera's box; a trigger / artifact draws a dashed line to what it sends to
    void ObjectMarkLines(List<float> lines, MapMarker m)
    {
        Vector3 c = ObjectColor(m), p = MarkerPos(m), up = Vector3.UnitY;
        switch (m.ItemType)
        {
        case MapMarker.ObjDoor:
        {
            (float hw, float h) = DoorSize(m.Variant);
            Vector3 r = ObjRight(m), f = ObjFacing(m);
            void Frame(float w, float top, float y0)
            {
                Vector3 a = p - r * w + up * y0, b = p + r * w + up * y0;
                Line(lines, a, b, c);
                Line(lines, a, a + up * (top - y0), c);
                Line(lines, b, b + up * (top - y0), c);
                Line(lines, a + up * (top - y0), b + up * (top - y0), c);
            }
            Frame(hw, h, 0);
            Frame(hw * 0.75f, h * 0.88f, 0.05f);
            // its two halves' seam, and a tick out the way it faces
            Line(lines, p + up * 0.05f, p + up * (h * 0.88f), c * 0.7f);
            Line(lines, p + up * (h / 2), p + up * (h / 2) + f * 0.8f, c);
            break;
        }
        case MapMarker.ObjField:
        {
            float hw = MathF.Max(0.25f, m.SX / 2), h = MathF.Max(0.5f, m.SY);
            Vector3 r = ObjRight(m);
            Vector3 a = p - r * hw, b = p + r * hw;
            Line(lines, a, b, c);
            Line(lines, a + up * h, b + up * h, c);
            int n = Math.Max(2, (int)MathF.Round(m.SX));
            for (int k = 0; k <= n; k++)
            {
                Vector3 q = Vector3.Lerp(a, b, k / (float)n);
                if (k == 0 || k == n) Line(lines, q, q + up * h, c);
                else Dashed(lines, q, q + up * h, c * 0.7f);
            }
            Line(lines, p + up * (h / 2), p + up * (h / 2) + ObjFacing(m) * 0.6f, c);
            break;
        }
        case MapMarker.ObjPlatform:
        {
            Vector3 t = MarkerTarget(m);
            (Vector3 lo, Vector3 hi) = ObjectBox(m, 0);
            CubeLines(lines, lo, hi, c);
            if ((t - p).Length > 0.1f)
            {
                (lo, hi) = ObjectBox(m, 1);
                CubeLines(lines, lo, hi, c * 0.6f);
                Dashed(lines, p, t, c);
            }
            break;
        }
        case MapMarker.ObjArtifact:
        {
            Vector3 o = p + up * 1.1f;
            float s = 0.4f;
            Vector3[] eq = { o + new Vector3(s, 0, 0), o + new Vector3(0, 0, s), o - new Vector3(s, 0, 0), o - new Vector3(0, 0, s) };
            for (int k = 0; k < 4; k++)
            {
                Line(lines, eq[k], eq[(k + 1) % 4], c);
                Line(lines, eq[k], o + up * (s * 1.4f), c);
                Line(lines, eq[k], o - up * (s * 1.4f), c);
            }
            if (m.Base)
            {
                Ring(lines, p + up * 0.05f, 0.7f, c * 0.7f);
                Ring(lines, p + up * 0.4f, 0.5f, c * 0.7f);
            }
            break;
        }
        default:
        {
            (Vector3 lo, Vector3 hi) = m.VolumeBox();
            CubeLines(lines, lo, hi, c);
            if (m.ItemType == MapMarker.ObjMorphCam)
            {
                Dashed(lines, new Vector3(lo.X, hi.Y, lo.Z), new Vector3(hi.X, hi.Y, hi.Z), c);
                Dashed(lines, new Vector3(hi.X, hi.Y, lo.Z), new Vector3(lo.X, hi.Y, hi.Z), c);
            }
            else Line(lines, new Vector3((lo.X + hi.X) / 2, lo.Y, (lo.Z + hi.Z) / 2), new Vector3((lo.X + hi.X) / 2, hi.Y, (lo.Z + hi.Z) / 2), c * 0.7f);
            break;
        }
        }
        if (m.SendsLink && ObjectById(m.Link) is MapMarker to && to != m) Dashed(lines, ObjectMiddle(m), ObjectMiddle(to), c * 0.6f);
    }

    // the picked panel's rows for an object (PickedProps)
    void ObjectProps(List<PropRow> rows, MapMarker m)
    {
        string On(bool off, string onText, string offText) => off ? offText : onText;
        rows.Add(new("Object", $"{ObjTypeName(m.ItemType)} (number {m.Id})", PropKind.Info));
        string from = string.Join(", ", LinkedFrom(m).Select(ObjectName));
        if (from.Length > 0) rows.Add(new("Sent to by", from, PropKind.Info));
        switch (m.ItemType)
        {
        case MapMarker.ObjDoor:
            rows.Add(new("Door type", MapMarker.DoorTypeNames[Math.Clamp(m.Variant, 0, 3)], PropKind.Step));
            rows.Add(new("Lock", MapMarker.DoorLockName(m.Lock), PropKind.Step));
            rows.Add(new("Facing", Facing(m.Yaw), PropKind.Step));
            if (m.Lock == MapMarker.DoorLockSealed && !LinkedFrom(m).Any()) rows.Add(new("Note", "sealed: link a trigger or an artifact to it", PropKind.Info));
            break;
        case MapMarker.ObjField:
            rows.Add(new("Lock", MapMarker.FieldLockName(m.Lock), PropKind.Step));
            rows.Add(new("Width", $"{m.SX:0.#}", PropKind.Step));
            rows.Add(new("Tall", $"{m.SY:0.#}", PropKind.Step));
            rows.Add(new("Facing", Facing(m.Yaw), PropKind.Step));
            rows.Add(new("Starts", On(m.Off, "on", "off (a trigger turns it on)"), PropKind.Step));
            break;
        case MapMarker.ObjPlatform:
        {
            Vector3 t = MarkerTarget(m);
            rows.Add(new("Model", MapMarker.PlatformModelNames[Math.Clamp(m.Variant, 0, MapMarker.PlatformModelNames.Length - 1)], PropKind.Step));
            rows.Add(new("Path end", (t - MarkerPos(m)).Length > 0.1f ? $"{Where(t)} ({(t - MarkerPos(m)).Length:0.#} away)" : "not set (it stays put)", PropKind.Info));
            rows.Add(new("End height", $"{t.Y - m.Y:+0.#;-0.#;0} from the start", PropKind.Step));
            rows.Add(new("Speed", $"{(m.Speed > 0 ? m.Speed : 4):0.#} units a second", PropKind.Step));
            rows.Add(new("Wait", $"{(m.Wait > 0 ? m.Wait : 1):0.#} s at each end", PropKind.Step));
            rows.Add(new("Moves", On(m.Once, "back and forth", "one way (stops at the end)"), PropKind.Step));
            rows.Add(new("Starts", On(m.Off, "moving", "waiting for a trigger"), PropKind.Step));
            rows.Add(new("Set the path end", "click a floor", PropKind.Button));
            break;
        }
        case MapMarker.ObjTrigger:
            rows.Add(new("Set off by", MapMarker.TriggerByNames[Math.Clamp(m.Variant, 0, MapMarker.TriggerByNames.Length - 1)], PropKind.Step));
            SendRows(rows, m);
            rows.Add(new("Use", On(m.Once, "every time", "once"), PropKind.Step));
            rows.Add(new("Wait", $"{m.Wait:0.#} s before it can go again", PropKind.Step));
            rows.Add(new("Starts", On(m.Off, "on", "off (another trigger turns it on)"), PropKind.Step));
            BoxRows(rows, m);
            break;
        case MapMarker.ObjArtifact:
            rows.Add(new("Model", MapMarker.ArtifactName(m.Variant), PropKind.Step));
            rows.Add(new("Stand", m.Base ? "yes" : "no", PropKind.Step));
            SendRows(rows, m);
            rows.Add(new("Starts", On(m.Off, "there", "hidden (a trigger shows it)"), PropKind.Step));
            break;
        default:
            rows.Add(new("Does", ObjectHelp[MapMarker.ObjMorphCam], PropKind.Info));
            BoxRows(rows, m);
            break;
        }
    }

    void SendRows(List<PropRow> rows, MapMarker m)
    {
        MapMarker? to = ObjectById(m.Link);
        rows.Add(new("Sends to", to == null ? "nothing" : ObjectName(to), PropKind.Step));
        if (to != null) rows.Add(new("Sends", to.ItemType is MapMarker.ObjDoor or MapMarker.ObjField
            ? (m.Msg == 0 ? "open (unlock)" : "close (lock)") : MapMarker.MsgNames[Math.Clamp(m.Msg, 0, 1)], PropKind.Step));
    }

    static void BoxRows(List<PropRow> rows, MapMarker m)
    {
        rows.Add(new("Width (X)", $"{m.SX:0.#}", PropKind.Step));
        rows.Add(new("Depth (Z)", $"{m.SZ:0.#}", PropKind.Step));
        rows.Add(new("Tall", $"{m.SY:0.#}", PropKind.Step));
        rows.Add(new("Bottom", $"{m.Y:0.#}", PropKind.Step));
    }

    // a < > on an object's row; false = not an object row ("Facing" is the shared one)
    bool StepObject(MapMarker m, string label, int dir)
    {
        static int Wrap(int v, int dir, int n) => ((v + dir) % n + n) % n;
        switch (label)
        {
        case "Door type": m.Variant = Wrap(m.Variant, dir, MapMarker.DoorTypeNames.Length); return true;
        case "Lock":
            m.Lock = Wrap(m.Lock, dir, m.ItemType == MapMarker.ObjDoor ? MapMarker.DoorLocks : MapMarker.FieldLocks);
            return true;
        case "Width":
        case "Tall" when m.ItemType == MapMarker.ObjField:
            if (label == "Width") m.SX = StepSize(m.SX, dir);
            else m.SY = StepSize(m.SY, dir);
            return true;
        case "Starts": m.Off = !m.Off; return true;
        case "Model":
            m.Variant = Wrap(m.Variant, dir, m.ItemType == MapMarker.ObjArtifact ? MapMarker.ArtifactModels : MapMarker.PlatformModels.Length);
            return true;
        case "End height": m.TY += dir * 0.5f; return true;
        case "Speed": m.Speed = Math.Clamp((m.Speed > 0 ? m.Speed : 4) + dir, 1, 20); return true;
        case "Wait":
            float w = m.ItemType == MapMarker.ObjPlatform && m.Wait <= 0 ? 1 : m.Wait;
            m.Wait = Math.Clamp(w + dir * 0.5f, m.ItemType == MapMarker.ObjPlatform ? 0.5f : 0, 30);
            return true;
        case "Moves":
        case "Use":
            m.Once = !m.Once;
            return true;
        case "Set off by": m.Variant = Wrap(m.Variant, dir, MapMarker.TriggerByNames.Length); return true;
        case "Stand": m.Base = !m.Base; return true;
        case "Sends": m.Msg = 1 - Math.Clamp(m.Msg, 0, 1); return true;
        case "Sends to":
        {
            // nothing, then each object it can send to, in number order
            List<int> ids = _doc.Markers.Where(x => x != m && x.IsLinkTarget && x.Id > 0).Select(x => x.Id).OrderBy(x => x).Prepend(0).ToList();
            int k = Math.Max(0, ids.IndexOf(m.Link));
            m.Link = ids[Wrap(k, dir, ids.Count)];
            Say(ObjectById(m.Link) is MapMarker to ? $"sends to {ObjectName(to)} (it glows)" : "sends to nothing");
            return true;
        }
        }
        return m.IsBoxObject && StepVolume(m, label, dir);
    }

    // a Button row of an object's; false = not one
    bool PressObject(MapMarker m, string label)
    {
        if (m.Kind != MapMarker.Object || label != "Set the path end") return false;
        _aim = m;
        Say("aiming the platform: click the floor where its path ends (End height fine-tunes it; Esc = done)");
        return true;
    }

    // a click while aiming a platform: its path end on the aimed floor
    void SetObjectAim(MapMarker m)
    {
        if (!_hasSel || _selAxis != 1 || _selSide != 1)
        {
            Say("aim at a floor and click");
            return;
        }
        (byte[]? before, long v) = BeginEdit(false);
        (m.TX, m.TY, m.TZ) = (Spot.X, Spot.Y, Spot.Z);   // Object snap
        _markerVersion++;
        EndEdit(before, v, false, "platform path");
        _aim = null;
        Say($"{ObjectName(m)}'s path ends there, {(MarkerTarget(m) - MarkerPos(m)).Length:0.#} units away");
    }

    // the picked object's links (LinkLines): what it sends to, what sends to it, a platform's path end
    void ObjectLinkLines(List<float> hl, MapMarker m, Vector3 pc)
    {
        Vector3 mid = ObjectMiddle(m);
        if (m.SendsLink && ObjectById(m.Link) is MapMarker to && to != m)
        {
            Box(hl, to, 0, LinkCol);
            Dashed(hl, mid, ObjectMiddle(to), LinkCol);
        }
        foreach (MapMarker by in LinkedFrom(m))
        {
            Box(hl, by, 0, LinkCol);
            Dashed(hl, ObjectMiddle(by), mid, LinkCol);
        }
        if (m.ItemType == MapMarker.ObjPlatform && (MarkerTarget(m) - MarkerPos(m)).Length > 0.1f)
        {
            Box(hl, m, 1, pc);
            Line(hl, MarkerPos(m), MarkerTarget(m), pc);
        }
    }
}
