using System;
using System.Collections.Generic;
using System.Linq;
using MphRecomp.Arenas.Editor;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// The arrow-key nudge (owner GO 2026-11-28 [c5ab3209]; the need: "my issue wasnt that i couldnt get it to stick right up
// against the other, its that i couldnt get it lined up to sit the same position but just a little to the side").
// With objects picked: Left / Right move them one shown grid cell across the view, Up / Down along it, PgUp / PgDn up and
// down; Shift: 1/8 of a cell. The keys are the stretch keys' (Ctrl+Shift+arrows / PgUp / PgDn) without Ctrl+Shift, on the
// same axes: the level axis (X or Z) nearest the camera's right, the other one for along, Y for up. Each press moves
// every picked object by exactly that much from where it IS: no grid snap, no neighbour magnet (Magnet.cs), so an object
// off the grid stays off it and only the one axis changes. A pad's landing spot, a teleporter's exit and a platform's
// path end go along. A decal moves along its face, not off it. One undo step a press; a held key repeats (the host) and
// its repeats join the press's step while nothing else changed in between. With nothing picked PgUp / PgDn stay the
// fall-death height (the host only sends them here with a pick).
public sealed partial class MapEditorScreen
{
    long _nudgeVersion = -1;   // EditVersion right after the last nudge: a repeat joins its step while this still holds

    float NudgeStep(bool fine) => fine ? SnapStep / 8 : SnapStep;

    // one press's move: across = Right (+1) / Left (-1), along = Up (away, +1) / Down (-1), up = PgUp (+1) / PgDn (-1)
    Vector3 NudgeDelta(int across, int along, int up, bool fine)
    {
        float s = NudgeStep(fine);
        int a = MirrorAxis(), b = 2 - a;   // as the stretch keys (Clip.cs)
        var right = new Vector3(MathF.Cos(_yaw), 0, MathF.Sin(_yaw));
        var away = new Vector3(MathF.Sin(_yaw), 0, -MathF.Cos(_yaw));
        var d = Vector3.Zero;
        d[a] = across * MathF.Sign(right[a]) * s;
        d[b] = along * MathF.Sign(away[b]) * s;
        d[1] = up * s;
        return d;
    }

    static string AxisWord(Vector3 d) =>
        string.Join(", ", new[] { (d.X, "X"), (d.Y, "Y"), (d.Z, "Z") }.Where(t => t.Item1 != 0)
            .Select(t => FormattableString.Invariant($"{(t.Item1 > 0 ? "+" : "-")}{MathF.Abs(t.Item1):0.###} {t.Item2}")));

    // the picked objects moved one step (repeat: a held key's repeat, joining the press's undo step)
    void NudgePicked(int across, int along, int up, bool fine, bool repeat)
    {
        if (_picked == null)
        {
            if (!repeat) Say("pick an object first (Tab: Select / move, click it), then the arrows move it a grid cell (Shift: 1/8, PgUp / PgDn: up / down)", 5);
            return;
        }
        if (_grabbing) return;   // a drag is moving it
        Vector3 d = NudgeDelta(across, along, up, fine);
        if (d == Vector3.Zero) return;
        List<MapMarker> all = PickedAll().Where(Free).ToList();
        if (all.Count == 0)
        {
            Say("the picked objects are on a hidden or locked layer");
            return;
        }
        // a decal keeps to its face: a move off the face's own axis is refused
        foreach (MapMarker m in all)
        {
            if (m.Kind != MapMarker.Decal) continue;
            Vector3[] k = DecalMesher.Corners(m);
            Vector3 n = Vector3.Cross(k[1] - k[0], k[3] - k[0]);
            if (n.LengthSquared > 1e-12f && MathF.Abs(Vector3.Dot(n.Normalized(), d.Normalized())) > 0.5f)
            {
                if (!repeat) Say("a decal moves along its face, not off it: turn so the arrows run along the face (or drag it)", 5);
                return;
            }
        }
        bool join = repeat && _nudgeVersion == EditVersion && _undo.Count > 0;
        (byte[]? before, long v) = BeginEdit(false);
        if (join) before = null;   // the press's step already holds the state before the hold
        foreach (MapMarker m in all) ShiftMarker(m, d);
        _markerVersion++;
        EndEdit(before, v, false, all.Count == 1 ? "nudge an object" : "nudge objects");
        _nudgeVersion = EditVersion;
        MapMarker p = _picked;
        string what = all.Count == 1 ? ObjectName(p) : $"{all.Count} objects";
        Say(FormattableString.Invariant($"{what} moved {AxisWord(d)} (now {p.X:0.###}, {p.Y:0.###}, {p.Z:0.###})   arrows: a grid cell   Shift: 1/8   PgUp / PgDn: up / down   Ctrl+Z puts it back"), 5);
    }

    // m moved by d: exactly d on each axis (the others untouched); the ends that travel with it go along
    static void ShiftMarker(MapMarker m, Vector3 d)
    {
        if (d.X != 0) { m.X += d.X; if (Travels(m)) m.TX += d.X; }
        if (d.Y != 0) { m.Y += d.Y; if (Travels(m)) m.TY += d.Y; }
        if (d.Z != 0) { m.Z += d.Z; if (Travels(m)) m.TZ += d.Z; }
    }

    static bool Travels(MapMarker m) => m.Kind is MapMarker.Pad or MapMarker.Tele or MapMarker.Object;   // as MoveOthers (Handles.cs)

    // script / check: a nudge as a key press would make it
    public void ScriptNudge(int across, int along, int up, bool fine, bool repeat = false) => NudgePicked(across, along, up, fine, repeat);
}
