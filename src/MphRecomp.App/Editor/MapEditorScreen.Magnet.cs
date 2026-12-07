using System;
using MphRecomp.Arenas.Editor;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// The neighbour magnet (owner 2026-11-27: a pasted wall stayed "a step away" from its original, which sat off the shown
// grid). With Object snap on, a shape or free solid that is placed, pasted or dragged lands with its box side flush
// against (or level with) the box side of a shape beside it when it is within reach of that; otherwise on the grid as
// before. Each level axis is settled on its own, so a wall can sit flush along one and on the grid along the other.
// Reach = the corner magnet's (0.4 of the grid size, at least 0.12). Ctrl+D steps a shape by its own width (ClipObjects).
// Boxes are the shapes' world boxes, so a solid turned off the axes pulls by its outer box, not its slanted faces.
public sealed partial class MapEditorScreen
{
    int _besideAxes;   // how many axes the last snapped shape landed on a neighbour's side rather than the grid

    float BesideReach => MathF.Max(SnapStep * 0.4f, 0.12f);

    // grid = where the grid alone puts m (its spot); at = the aimed spot before any snap; axis = the aimed face's own axis
    Vector3 SnapBeside(MapMarker m, Vector3 at, int axis, Vector3 grid)
    {
        _besideAxes = 0;
        (Vector3 lo, Vector3 hi) = ShapeMesher.Bounds(m);
        var pos = new Vector3(m.X, m.Y, m.Z);
        Vector3 offLo = lo - pos, offHi = hi - pos;
        Vector3 d = at - pos;
        lo += d;
        hi += d;
        float reach = BesideReach;
        bool moving = m == _picked;   // a drag: the other picked ones move along, so they pull nothing
        Vector3 best = grid;
        var gap = new Vector3(float.MaxValue);
        foreach (MapMarker n in _doc.Markers)
        {
            if (n.Kind != MapMarker.Shape || n == m || (moving && _multi.Contains(n)) || !Shown(n)) continue;
            (Vector3 nlo, Vector3 nhi) = ShapeMesher.Bounds(n);
            if (lo.X - reach > nhi.X || hi.X + reach < nlo.X || lo.Y - reach > nhi.Y || hi.Y + reach < nlo.Y
                || lo.Z - reach > nhi.Z || hi.Z + reach < nlo.Z) continue;
            for (int k = 0; k < 3; k++)
            {
                if (k == axis) continue;
                // its low side on the neighbour's low / high side, its high side on the neighbour's high / low side
                for (int c = 0; c < 4; c++)
                {
                    float spot = (c is 0 or 3 ? nlo[k] : nhi[k]) - (c < 2 ? offLo[k] : offHi[k]);
                    float far = MathF.Abs(spot - at[k]);
                    if (far > reach || far >= gap[k]) continue;
                    gap[k] = far;
                    best[k] = spot;
                }
            }
        }
        for (int k = 0; k < 3; k++)
        {
            if (gap[k] <= reach) _besideAxes++;
        }
        return best;
    }
}
