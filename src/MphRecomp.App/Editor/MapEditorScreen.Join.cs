using System;
using System.Collections.Generic;
using System.Linq;
using MphRecomp.Arenas.Editor;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// "Merge solids back" (docs/MAP_EDITOR.md 4c; owner 2026-11-27 [c5ab3209] "Merge solids first"): the picked free solids
// (click one, Shift+click the others, in the world or the object list) become one with the picked solid's panel row "Join
// the picked solids". The joined solid is the shape wrapped round them all (Core SolidJoin), in the main pick's slot, layer
// and name; each face keeps the paint of a picked face on its plane.
// - Exact (the pieces fill that shape: sliced halves, boxes side by side): joined at once, one undo step.
// - Not exact (a carved doorway's pieces: the doorway is empty): the first press only warns, says how much empty space it
//   would fill and outlines the joined shape in yellow; pressing again (with the same picks, no edit between) joins.
// - Picked things that aren't free solids, or are on a hidden / locked layer, are left out (and said so). Refused, with
//   the reason and no undo step: under two solids, more than 32 faces, more than SolidJoin.CornersMax corners, flat.
// - The live mirror doesn't repeat a join (as a carve: no new object is made).
public sealed partial class MapEditorScreen
{
    static readonly Vector3 JoinWarnCol = new(1f, 0.95f, 0.2f);   // the shape a non-exact join would make (yellow)

    (long Version, string Picks)? _joinPending;   // the picks and edit a gap-filling join was warned about
    MapMarker? _joinPreview;                      // its shape, outlined while the warning stands

    List<MapMarker> JoinPicks() => PickedAll().Where(m => m.IsSolid && Free(m)).ToList();

    string JoinKey(List<MapMarker> picks) => string.Join(",", picks.Select(m => _doc.Markers.IndexOf(m)));

    // the panel row's value
    string JoinRowValue
    {
        get
        {
            List<MapMarker> picks = JoinPicks();
            if (_joinPending is { } p && p.Version == EditVersion && p.Picks == JoinKey(picks)) return "press again: fills the gap";
            return $"{picks.Count} into one";
        }
    }

    void JoinPicked()
    {
        List<MapMarker> picks = JoinPicks();
        int left = PickedCount - picks.Count;
        string leftOut = left > 0 ? $" ({left} picked thing{(left == 1 ? "" : "s")} left out: only free solids on shown, unlocked layers join)" : "";
        if (picks.Count < 2)
        {
            Say($"join: pick two or more free solids (click one, Shift+click the others){leftOut}", 6);
            return;
        }
        SolidJoin.Result r = SolidJoin.Join(picks);
        if (r.Joined == null)
        {
            _joinPending = null;
            _joinPreview = null;
            Say($"join refused: {r.Why}{leftOut}", 6);
            return;
        }
        string key = JoinKey(picks);
        if (!r.Exact && !(_joinPending is { } p && p.Version == EditVersion && p.Picks == key))
        {
            _joinPending = (EditVersion, key);
            _joinPreview = r.Joined;
            Say($"together they aren't one solid shape: joining fills {r.Fill:0.##} of empty space between them (the yellow outline). Press Join again to fill it, or pick others{leftOut}", 8);
            return;
        }
        _joinPending = null;
        _joinPreview = null;
        MapMarker first = picks[0], j = r.Joined;
        (byte[]? before, long v) = BeginEdit(false);
        (first.Faces, first.X, first.Y, first.Z, first.SX, first.SY, first.SZ, first.Bend, first.Segments) = (j.Faces, j.X, j.Y, j.Z, j.SX, j.SY, j.SZ, j.Bend, j.Segments);
        foreach (MapMarker m in picks.Skip(1)) _doc.Markers.Remove(m);
        _markerVersion++;
        _multi.Clear();
        _picked = first;
        _pickedIndex = _doc.Markers.IndexOf(first);
        _carveShiftPick = null;
        EndEdit(before, v, false, "join solids");
        string fill = r.Exact ? "" : $", filling {r.Fill:0.##} of empty space";
        Say($"joined {picks.Count} solids into one{fill}{leftOut} (Ctrl+Z undoes)", 7);
    }

    // the warned join's shape, while the warning stands (the same picks, no edit since)
    void JoinPreviewLines(List<float> lines)
    {
        if (_joinPending is not { } p || _joinPreview == null) return;
        if (p.Version != EditVersion || p.Picks != JoinKey(JoinPicks()))
        {
            _joinPending = null;
            _joinPreview = null;
            return;
        }
        SolidEdgeLines(lines, _joinPreview, JoinWarnCol);
    }
}
