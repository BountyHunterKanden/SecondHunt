using System;
using System.Collections.Generic;
using System.Linq;
using MphRecomp.Arenas.Editor;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// Q2 map check (docs/MAP_EDITOR.md 10b): what is wrong with the map before PLAY. Errors stop PLAY; warnings show once
// and F5 again plays anyway. Every problem with a place can be jumped to (the CHECK list, click a row, or --mmscript
// check=N): the camera backs off and looks at it.
public sealed partial class MapEditorScreen
{
    // Path: a leak's way in from a start point (Leaks.cs), drawn after a jump to it
    public sealed record MapProblem(bool Error, string Text, Vector3? At, IReadOnlyList<Vector3>? Path = null);

    public IReadOnlyList<MapProblem> Problems { get; private set; } = Array.Empty<MapProblem>();
    // the CHECK list is on screen (the host draws it; Esc or the menu's Check row hides it)
    public bool ShowCheck { get; set; }
    // the menu's Check row: what the last check found
    public string CheckSummary => !_checked ? "not run" : Problems.Count == 0 ? "no problems"
        : $"{Problems.Count(p => p.Error)} errors, {Problems.Count(p => !p.Error)} warnings";
    bool _checked;
    string? _warningsSeen;                                         // the warnings F5 was already told about

    // a point inside a whole block (sloped and dented blocks only count when they are whole)
    bool InsideBlock(Vector3 p)
    {
        Vector3 steps = (p - BlockWorld.Origin) / BlockWorld.Unit;
        var cell = new Vector3i((int)MathF.Floor(steps.X), (int)MathF.Floor(steps.Y), (int)MathF.Floor(steps.Z));
        if (!BlockWorld.InWorld(cell, 1)) return false;
        BlockWorld.Cube leaf = _world.LeafAt(cell).Leaf;
        return leaf.Solid && leaf.IsFull;
    }

    bool OutsideSpace(Vector3 p)
    {
        Vector3 steps = (p - BlockWorld.Origin) / BlockWorld.Unit;
        return !BlockWorld.InWorld(new Vector3i((int)MathF.Floor(steps.X), (int)MathF.Floor(steps.Y), (int)MathF.Floor(steps.Z)), 1);
    }

    // the menu's Check row and the script's "check": run it, show the list
    public void RunCheck()
    {
        CheckMap(leaks: true);
        ShowCheck = true;
        int errors = Problems.Count(p => p.Error), warnings = Problems.Count - errors;
        Say(Problems.Count == 0 ? "check: no problems found" : $"check: {errors} error{(errors == 1 ? "" : "s")}, {warnings} warning{(warnings == 1 ? "" : "s")} (click one to go there)", 6);
    }

    // leaks: also run the leak finder (F7 and the menu's Check; F5's gate doesn't)
    public void CheckMap(bool leaks = false)
    {
        var list = new List<MapProblem>();
        void Err(string t, Vector3? at = null) => list.Add(new(true, t, at));
        void Warn(string t, Vector3? at = null) => list.Add(new(false, t, at));
        float kill = KillHeight;
        int n;

        // size
        if (_drawTris.Count == 0) Err("the map is empty: build a floor first");
        if (_drawTris.Count > MapCompiler.TriangleHardLimit)
            Err($"{_drawTris.Count:N0} triangles: the collision format holds at most {MapCompiler.TriangleHardLimit:N0}. Merge or remove some blocks");
        else if (MapCompiler.CollisionTooBig(CollisionSize) is string tooBig)
            Err(tooBig);   // the collision's points or planes (one triangle can bring 3 new points): the match couldn't start
        else if (_drawTris.Count > MapCompiler.TriangleSoftLimit)
            Warn($"{_drawTris.Count:N0} triangles: over {MapCompiler.TriangleSoftLimit:N0}, weak devices may stutter");

        // the mode F5 plays, and the modes the map is for
        if (MissingFor(PlayMode) is string miss) Err($"{PlayMode} (the mode F5 plays) needs {miss}: M places it, F6 changes the mode");
        if (!ModeOn(PlayMode)) Warn($"F5 plays {PlayMode}, but MAP SETTINGS has it OFF for this map");
        foreach (MphRead.GameMode mode in PlayModes)
        {
            if (mode != PlayMode && ModeOn(mode) && _doc.Modes != null && MissingFor(mode) is string m2) Warn($"{mode} is ON in MAP SETTINGS but needs {m2}");
        }
        n = _doc.Markers.Count(m => m.Kind == MapMarker.Node);
        if (n > 0 && n < 3 && ModeOn(MphRead.GameMode.Nodes)) Warn($"Nodes with {n} node{(n == 1 ? "" : "s")}: the MPH arenas have 3 or more");

        // start points
        List<MapMarker> starts = _doc.Markers.Where(m => m.Kind == MapMarker.Spawn).ToList();
        if (starts.Count == 0) Warn("no start points: everyone starts at the PLAY spot (K places one)");
        else if (starts.Count < MapPlayers) Warn($"{starts.Count} start point{(starts.Count == 1 ? "" : "s")} for {MapPlayers} hunters: some will share one");
        foreach (MapMarker s in starts)
        {
            Vector3 p = MarkerPos(s);
            if (OutsideSpace(p + new Vector3(0, 0.75f, 0))) Err("a start point is outside the map's space", p);
            else if (InsideBlock(p + new Vector3(0, 0.75f, 0))) Err("a start point is inside a block", p);
            else if (Cast(p + new Vector3(0, 0.1f, 0), -Vector3.UnitY) < 0) Err("a start point has no floor under it (you'd fall forever)", p);
            else if (p.Y < kill) Err($"a start point is below the fall-death height ({kill:0.#}): you'd die on arrival", p);
            // Q4: a spawn on lava / acid, or a step from it, burns or knocks the hunter into it right away
            else if (HazardNear(p, 1.5f) is (float d, string what)) Warn(d < 0.2f ? $"a start point is on {what}: you'd burn on arrival"
                : $"a start point is {d:0.#} units from {what}: easy to step into on arrival", p);
        }

        // pickups
        foreach (MapMarker it in _doc.Markers.Where(m => m.Kind == MapMarker.Item))
        {
            Vector3 p = MarkerPos(it);
            string name = PickupName(it.ItemType);
            Vector3 mid = p + new Vector3(0, 0.4f, 0);
            if (InsideBlock(mid)) { Warn($"a pickup ({name}) is inside a block: nobody can take it", p); continue; }
            float down = Cast(mid, -Vector3.UnitY);
            if (down < 0) Warn($"a pickup ({name}) has no floor under it", p);
            else if (p.Y - down < kill) Warn($"a pickup ({name}) is below the fall-death height", p);
            else if (down > 2.5f) Warn($"a pickup ({name}) floats {down:0.#} units over the floor: hard to reach", p);
            int walls = 0;
            for (int k = 0; k < 8; k++)
            {
                float a = k * MathF.PI / 4;
                float d = Cast(mid, new Vector3(MathF.Cos(a), 0, MathF.Sin(a)));
                if (d >= 0 && d < 1f) walls++;
            }
            float up = Cast(mid, Vector3.UnitY);
            if (walls == 8 || (up >= 0 && up < 0.5f && walls >= 6)) Warn($"a pickup ({name}) is walled in: nobody can reach it", p);
        }

        // jump pads
        foreach (MapMarker pad in _doc.Markers.Where(m => m.Kind == MapMarker.Pad))
        {
            Vector3 p = MarkerPos(pad), t = MarkerTarget(pad);
            if ((t - p).Length <= 0.1f) { Err("a jump pad has no landing spot (J on it, then click a floor)", p); continue; }
            if (InsideBlock(t + new Vector3(0, 0.75f, 0))) Err("a jump pad lands you inside a block", t);
            MapPads.Launch l = MapPads.Solve(p, t);
            if (l.TooFar) Err($"a jump pad's landing spot is too far (it isn't built): move it closer", p);
            else if (ArcBlocked(l.Arc)) Warn("a jump pad's flight hits a wall or ceiling (the red arc)", p);
            if (t.Y < kill) Err("a jump pad lands you below the fall-death height", t);
        }

        // teleporters
        foreach (MapMarker te in _doc.Markers.Where(m => m.Kind == MapMarker.Tele))
        {
            Vector3 p = MarkerPos(te), t = MarkerTarget(te);
            if ((t - p).Length <= 0.1f) { Err("a teleporter has no exit (T on it, then click a floor)", p); continue; }
            if (InsideBlock(t + new Vector3(0, 0.75f, 0))) Err("a teleporter's exit is inside a block", t);
            else if (Cast(t + new Vector3(0, 0.1f, 0), -Vector3.UnitY) < 0) Err("a teleporter's exit has no floor under it", t);
            else if (t.Y < kill) Err("a teleporter's exit is below the fall-death height", t);
        }

        // mode markers: inside blocks, or under the fall-death height
        foreach (MapMarker mm in _doc.Markers.Where(m => ModeMarkName(m) != null))
        {
            Vector3 p = MarkerPos(mm);
            if (InsideBlock(p + new Vector3(0, 0.4f, 0))) Warn($"a {ModeMarkName(mm)} is inside a block", p);
            else if (p.Y < kill) Warn($"a {ModeMarkName(mm)} is below the fall-death height", p);
        }

        // lights
        n = _doc.Markers.Count(m => m.Kind == MapMarker.Light);
        if (n >= LightMax) Warn($"{n} lights: the most a map can have is {LightMax}");
        foreach (MapMarker li in _doc.Markers.Where(m => m.Kind == MapMarker.Light))
        {
            if (InsideBlock(MarkerPos(li))) Warn("a light is inside a block (it lights nothing you can see)", MarkerPos(li));
        }

        // room objects (Q7): too many, a link to a deleted object, a sealed door / field or a waiting platform nothing opens /
        // starts, a platform with no path; bots don't open doors
        List<MapMarker> objs = _doc.Markers.Where(m => m.Kind == MapMarker.Object).ToList();
        if (objs.Count > ObjectMax) Err($"{objs.Count} objects: the most a map can have is {ObjectMax}");
        foreach (MapMarker ob in objs)
        {
            string name = ObjectName(ob);
            if (OutsideSpace(ObjectMiddle(ob))) Warn($"{name} is outside the map's space", MarkerPos(ob));
            if (ob.SendsLink && ob.Link > 0 && ObjectById(ob.Link) == null) Warn($"{name} sends to object {ob.Link}, which isn't in the map any more", MarkerPos(ob));
            bool sent = LinkedFrom(ob).Any();
            if (ob.ItemType == MapMarker.ObjDoor && ob.Lock == MapMarker.DoorLockSealed && !sent)
                Warn($"{name} is sealed and nothing opens it (link a trigger or an artifact to it)", MarkerPos(ob));
            if (ob.ItemType == MapMarker.ObjField && ob.Lock >= MapMarker.FieldLocks - 1 && !ob.Off && !sent)
                Warn($"{name} is sealed and nothing turns it off (link a trigger or an artifact to it)", MarkerPos(ob));
            if (ob.Off && !sent && ob.ItemType != MapMarker.ObjField)
                Warn($"{name} starts off and nothing turns it on", MarkerPos(ob));
            if (ob.ItemType == MapMarker.ObjPlatform && (MarkerTarget(ob) - MarkerPos(ob)).Length < 0.1f)
                Warn($"{name} has no path end, so it stays put (its panel: Set the path end)", MarkerPos(ob));
        }
        if (objs.Any(m => m.ItemType == MapMarker.ObjDoor))
            Warn("bots don't open doors (only your shots do): keep doors off the paths bots need");

        // volumes (Q3): a start point or a teleporter exit in a kill zone, a volume outside the space, too many
        List<MapMarker> vols = _doc.Markers.Where(m => m.Kind == MapMarker.Volume).ToList();
        if (vols.Count > VolumeMax) Err($"{vols.Count} volumes: the most a map can have is {VolumeMax}");
        static bool In((Vector3 Min, Vector3 Max) b, Vector3 p) => p.X >= b.Min.X && p.X <= b.Max.X && p.Y >= b.Min.Y && p.Y <= b.Max.Y
            && p.Z >= b.Min.Z && p.Z <= b.Max.Z;
        foreach (MapMarker vo in vols)
        {
            (Vector3 lo, Vector3 hi) box = vo.VolumeBox();
            Vector3 mid = (box.lo + box.hi) / 2;
            if (OutsideSpace(mid)) { Warn($"a {VolumeName(vo.ItemType)} is outside the map's space", MarkerPos(vo)); continue; }
            if (vo.ItemType == MapMarker.VolKill)
            {
                foreach (MapMarker s in starts.Where(s => In(box, MarkerPos(s) + new Vector3(0, 0.5f, 0))))
                    Err("a start point is inside a kill zone: you'd die on arrival", MarkerPos(s));
                foreach (MapMarker te in _doc.Markers.Where(m => m.Kind == MapMarker.Tele && In(box, MarkerTarget(m) + new Vector3(0, 0.5f, 0))))
                    Err("a teleporter's exit is inside a kill zone", MarkerTarget(te));
            }
            if (vo.ItemType is MapMarker.VolWallPlayers or MapMarker.VolWall)
            {
                foreach (MapMarker s in starts.Where(s => In(box, MarkerPos(s) + new Vector3(0, 0.5f, 0))))
                    Err("a start point is inside an invisible wall", MarkerPos(s));
            }
        }

        // shapes (Q5): too many, outside the space, a start point inside one (a ray up from its middle crosses it an odd
        // number of times)
        List<MapMarker> shapes = _doc.Markers.Where(m => m.Kind == MapMarker.Shape).ToList();
        if (shapes.Count > ShapeMax) Err($"{shapes.Count} shapes: the most a map can have is {ShapeMax}");
        foreach (MapMarker sh in shapes)
        {
            (Vector3 lo, Vector3 hi) = ShapeMesher.Bounds(sh);
            if (OutsideSpace((lo + hi) / 2)) { Warn($"a {ShapeName(sh.ItemType).ToLowerInvariant()} is outside the map's space", MarkerPos(sh)); continue; }
            var tris = new List<BlockMesher.Tri>();
            ShapeMesher.Add(tris, sh, 0, null);
            foreach (MapMarker s in starts)
            {
                Vector3 p = MarkerPos(s) + new Vector3(0, 0.5f, 0);
                if (p.X < lo.X || p.X > hi.X || p.Y < lo.Y || p.Y > hi.Y || p.Z < lo.Z || p.Z > hi.Z) continue;
                if (tris.Count(t => Intersect(p, Vector3.UnitY, t.A, t.B, t.C) > 0) % 2 == 1)
                    Warn($"a start point is inside a {ShapeName(sh.ItemType).ToLowerInvariant()}", MarkerPos(s));
            }
        }

        List<MapMarker> decals = _doc.Markers.Where(m => m.Kind == MapMarker.Decal).ToList();
        if (decals.Count > DecalMax) Err($"{decals.Count} decals: the most a map can have is {DecalMax}");
        foreach (MapMarker dc in decals.Where(m => _textures != null && _textures.Get(m.Tex) == null))
            Warn("a decal's picture isn't on this PC (it shows as a yellow patch)", MarkerPos(dc));

        if (leaks && _drawTris.Count > 0) LeakProblems(list);

        Problems = list.OrderBy(p => p.Error ? 0 : 1).ToList();
        _checked = true;
    }

    // F5's gate: errors stop PLAY, new warnings show the list once ("F5 again plays anyway"); null = go
    string? CheckBeforePlay()
    {
        CheckMap();
        List<MapProblem> errors = Problems.Where(p => p.Error).ToList();
        if (errors.Count > 0)
        {
            ShowCheck = true;
            return errors[0].Text + (errors.Count > 1 ? $" (and {errors.Count - 1} more: see the CHECK list)" : "");
        }
        string warnings = string.Join("\n", Problems.Select(p => p.Text));
        if (warnings != "" && warnings != _warningsSeen)
        {
            _warningsSeen = warnings;
            ShowCheck = true;
            Say($"check: {Problems.Count} warning{(Problems.Count == 1 ? "" : "s")} (see the CHECK list). F5 again plays anyway", 8);
            return "";
        }
        return null;
    }

    // the camera backs off from a problem and looks at it
    public void JumpToProblem(int index)
    {
        if (index < 0 || index >= Problems.Count) return;
        MapProblem p = Problems[index];
        if (p.At is not Vector3 at)
        {
            Say(p.Text, 6);
            return;
        }
        // from above and behind the way the camera faces, about 6 units off, looking down at it
        var flat = new Vector3(MathF.Sin(_yaw), 0, -MathF.Cos(_yaw));
        Vector3 eye = at - flat * 5 + new Vector3(0, 4, 0);
        Vector3 d = (at + new Vector3(0, 0.5f, 0) - eye).Normalized();
        _cam = eye;
        _yaw = MathF.Atan2(d.X, -d.Z);
        _pitch = MathF.Asin(Math.Clamp(d.Y, -1, 1));
        _jumpMark = at;
        _jumpMarkUntil = _clock.Elapsed.TotalSeconds + 6;
        (_jumpPath, _jumpPathUntil) = (p.Path, _clock.Elapsed.TotalSeconds + 20);
        Say($"{(p.Error ? "ERROR" : "warning")}: {p.Text}", 8);
    }

    Vector3 _jumpMark;
    double _jumpMarkUntil;
    // where the last jump-to-problem looked (the editor draws a marker there for a few seconds), null = none now
    Vector3? JumpMark => _clock.Elapsed.TotalSeconds < _jumpMarkUntil ? _jumpMark : null;

    // a red cross with a tall post over the problem, so it is easy to spot after the jump
    void JumpLines(List<float> lines)
    {
        LeakPathLines(lines);
        if (JumpMark is not Vector3 p) return;
        var c = new Vector3(1, 0.15f, 0.1f);
        const float s = 0.6f;
        Line(lines, p - Vector3.UnitX * s, p + Vector3.UnitX * s, c);
        Line(lines, p - Vector3.UnitZ * s, p + Vector3.UnitZ * s, c);
        Line(lines, p, p + Vector3.UnitY * 3, c);
    }
    // the nearest face that burns (Hazard: acid, lava with lava damage on) within r of p: its distance and name
    (float, string)? HazardNear(Vector3 p, float r)
    {
        float best = r;
        string? what = null;
        foreach (BlockMesher.Tri t in _drawTris)
        {
            if (!Hazard(t)) continue;
            float d = (ClosestOnTri(p, t.A, t.B, t.C) - p).Length;
            if (d < best) { best = d; what = FaceTerrain(t) == MphRead.Terrain.Acid ? "acid" : "lava"; }
        }
        return what == null ? null : (best, what);
    }

    // the point of triangle abc nearest p (Ericson, Real-Time Collision Detection 5.1.5)
    static Vector3 ClosestOnTri(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
    {
        Vector3 ab = b - a, ac = c - a, ap = p - a;
        float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
        if (d1 <= 0 && d2 <= 0) return a;
        Vector3 bp = p - b;
        float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
        if (d3 >= 0 && d4 <= d3) return b;
        float vc = d1 * d4 - d3 * d2;
        if (vc <= 0 && d1 >= 0 && d3 <= 0) return a + ab * (d1 / (d1 - d3));
        Vector3 cp = p - c;
        float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
        if (d6 >= 0 && d5 <= d6) return c;
        float vb = d5 * d2 - d1 * d6;
        if (vb <= 0 && d2 >= 0 && d6 <= 0) return a + ac * (d2 / (d2 - d6));
        float va = d3 * d6 - d5 * d4;
        if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0) return b + (c - b) * ((d4 - d3) / (d4 - d3 + d5 - d6));
        float den = 1 / (va + vb + vc);
        return a + ab * (vb * den) + ac * (vc * den);
    }
}
