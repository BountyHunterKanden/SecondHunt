using System;
using System.Linq;
using MphRecomp.Arenas.Editor;

namespace MphRecomp.App;

// E8 heightfield brush (Sauerbraten's terrain mode): Alt+wheel on a floor with no area selected raises (or sinks) the ground
// round the aim, at the grid size, in the chosen shape and size. BlockWorld.Sculpt (Warp without an area).
public sealed partial class MapEditorScreen
{
    static readonly string[] HillShapes = { "smooth (eases to the rim)", "round (flat top)", "square (flat top)" };
    static readonly int[] HillSizes = { 1, 2, 3, 4, 6, 8, 12 };   // cells out from the aimed one each way
    int _hillShape, _hillSize = 2;

    static string HillSizeName(int r) => $"{r * 2 + 1} x {r * 2 + 1} cells";

    void ChooseHillShape(int index)
    {
        _hillShape = (index % HillShapes.Length + HillShapes.Length) % HillShapes.Length;
        Say($"the hill brush is {HillShapes[_hillShape]}");
    }

    void ChooseHillSize(int index)
    {
        _hillSize = Math.Clamp(index, 0, HillSizes.Length - 1);
        Say($"the hill brush is {HillSizeName(HillSizes[_hillSize])}");
    }

    // false: not a brush stroke (an area is up, or the aim isn't on a floor)
    bool SculptHill(EditorInput i, int notches)
    {
        if (_hasArea || !_hasSel || _selShape != null || _selAxis != 1 || _selSide != 1) return false;
        int g = Grids[_gridIndex];
        (byte[]? before, long v) = BeginEdit(true);
        bool ok = false;
        for (int n = 0; n < Math.Abs(notches); n++)
        {
            ok |= _world.Sculpt(_selCell, g, HillSizes[_hillSize], _hillShape, Math.Sign(notches) * BlockWorld.Nudge * 2);
        }
        EndEdit(before, v, true, notches > 0 ? "raise the ground" : "sink the ground");
        if (ok) Remesh();
        Pick(i);
        return true;
    }

    // the "convert" script verb: the last import placed
    void ConvertLastMesh()
    {
        MapMarker? m = _doc.Markers.LastOrDefault(x => x.Kind == MapMarker.Mesh && !x.Off);
        if (m == null) Say("no import to convert: place one first (Ctrl+\\)");
        else ConvertMesh(m, Grids[_gridIndex]);
    }
}
