using System;
using System.Collections.Generic;
using MphRecomp.Arenas.Editor;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// BUILD > Lava pit, dragged (owner 2026-11-30: "i wanted to be able to "draw" a lava pit so that you could make a natural or
// irregular shape and have the slopes go into the pit in whatever shape you draw", and "keep the existing function": the
// L pit stays: L, and a click with the tool that doesn't leave its cell, dig the square pit as before). Since 2026-11-30
// evening this is the Lava pit tool's drag, not a menu row of its own (the row made BUILD too tall for size-2 text at
// 1920x1137). Press on a floor with the tool and drag: every floor cell the mouse passes over (at the grid in use when
// the press came, on the pressed floor's height) lights up orange; let go and they're dug as one pit, one grid cell deep,
// lava at the bottom, and the floor round it slopes down into it following the drawn shape (BlockWorld.LavaPit with a cell
// set). One undo step.
public sealed partial class MapEditorScreen : IGlScreen
{
    HashSet<Vector3i>? _pitStroke;
    Vector3i _pitLast;
    int _pitG;

    bool PitDrawing => _pitStroke != null;

    string PitDrawHint => $"DRAWING A LAVA PIT: {_pitStroke!.Count} cell{(_pitStroke.Count == 1 ? "" : "s")} of {_pitG * BlockWorld.Unit:0.##} unit{(_pitG * BlockWorld.Unit == 1 ? "" : "s")}   drag over the floor   let go = dig it (a cell deep, the banks follow the shape)";

    bool AimsFloor => _hasSel && _selShape == null && _selAxis == 1 && _selSide == 1;

    void UpdatePitDraw(EditorInput i)
    {
        if (i.PitDraw && _pitStroke == null)
        {
            if (!AimsFloor)
            {
                Say("lava pit: aim at a floor (click: a square pit, drag: any shape)");
                return;
            }
            _pitG = Grids[_gridIndex];
            _pitStroke = new HashSet<Vector3i> { _selCell };
            _pitLast = _selCell;
            if (i.AreaHeld) return;   // else a press with no hold: the square pit straight away
        }
        if (_pitStroke == null) return;
        if (i.AreaHeld)
        {
            if (AimsFloor && _selCell.Y == _pitLast.Y) AddPitCells(_selCell);
            return;
        }
        // let go: dig it (a click that never left its cell: the square pit, as L digs: "keep the existing function")
        HashSet<Vector3i> cells = _pitStroke;
        _pitStroke = null;
        if (cells.Count == 1)
        {
            PlaceLavaPit(_pitLast, _pitG);
            return;
        }
        (byte[]? before, long v) = BeginEdit(false);
        bool ok = _world.LavaPit(cells, _pitG, ElementTex(e => e.Terrain == MphRead.Terrain.Lava, 8), TextureLibrary.Plain);
        EndEdit(before, v, false, "lava pit");
        if (!ok)
        {
            Say("no room for a lava pit there");
            return;
        }
        Remesh();
        Say($"lava pit dug: {cells.Count} cell{(cells.Count == 1 ? "" : "s")}" + (_doc.LavaDamage ? "" : " (lava damage is off: H)"));
    }

    // the cells from the last one to the aimed one, in steps of a cell (a fast mouse leaves no gaps)
    void AddPitCells(Vector3i aimed)
    {
        int g = _pitG;
        Vector3i to = new(FloorTo(aimed.X, g), _pitLast.Y, FloorTo(aimed.Z, g));
        int dx = (to.X - _pitLast.X) / g, dz = (to.Z - _pitLast.Z) / g, n = Math.Max(Math.Abs(dx), Math.Abs(dz));
        int px = _pitLast.X, pz = _pitLast.Z;
        for (int s = 1; s <= n; s++)
        {
            int x = _pitLast.X + (int)MathF.Round(dx * s / (float)n) * g, z = _pitLast.Z + (int)MathF.Round(dz * s / (float)n) * g;
            // a diagonal step gets the cell beside it too, so the drawn shape stays joined along sides (cells meeting at a
            // corner only would pinch the bank between them)
            if (x != px && z != pz) _pitStroke!.Add(new Vector3i(x, _pitLast.Y, pz));
            _pitStroke!.Add(new Vector3i(x, _pitLast.Y, z));
            (px, pz) = (x, z);
        }
        _pitLast = to;
    }

    static int FloorTo(int v, int g) => (int)Math.Floor(v / (double)g) * g;

    // the drawn cells: an orange square on each one's top
    void PitDrawLines(List<float> lines)
    {
        if (_pitStroke == null) return;
        var col = new Vector3(1, 0.45f, 0.1f);
        float lift = 0.03f;
        foreach (Vector3i c in _pitStroke)
        {
            Vector3 P(int x, int z) => BlockWorld.ToWorld(c + new Vector3i(x * _pitG, _pitG, z * _pitG)) + new Vector3(0, lift, 0);
            Line(lines, P(0, 0), P(1, 0), col);
            Line(lines, P(1, 0), P(1, 1), col);
            Line(lines, P(1, 1), P(0, 1), col);
            Line(lines, P(0, 1), P(0, 0), col);
        }
    }
}
