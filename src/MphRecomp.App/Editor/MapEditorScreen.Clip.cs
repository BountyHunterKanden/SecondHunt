using System;
using System.Collections.Generic;
using MphRecomp.Arenas.Editor;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// Copy / cut / paste, rotate / mirror and delete (owner 2026-10-30: "sauerbraten also has copy and paste and scaling and
// warping features"). Ctrl+C copies the area (or the aimed block), Ctrl+V pastes it against the aimed face at the current
// grid: a clip copied on grid 4 and pasted on grid 8 comes out twice the size, as in Sauerbraten. Holding Ctrl shows where
// it lands (a yellow box). Warp is the area's Ctrl+wheel (MapEditorScreen.Area). Stretch (owner 2026-10-31: "can we stretch
// selected bodies or pasted objects?"): Ctrl+Shift+arrows / PageUp / PageDown make the area's blocks (in place) or the copy
// 2, 3, 4, 6 or 8 times longer one way (BlockWorld.Stretch).
public sealed partial class MapEditorScreen
{
    BlockWorld.Clip? _clip;         // what Ctrl+V pastes: the base, stretched by _clipK
    BlockWorld.Clip? _clipBase;     // the copy as turned / mirrored, before its stretch
    Vector3i _clipK = Vector3i.One;
    int _clipG;

    // the area stretch going on: each press stretches what the first press took again, from the world before it, so
    // stepping back to 1x gives the original back. It lasts while nothing else edits the world or the area.
    BlockWorld.Clip? _stretchSrc;
    byte[]? _stretchWorld;
    Vector3i _stretchMin, _stretchMax, _stretchK, _stretchAreaMin, _stretchAreaMax, _stretchFrom, _stretchTo;
    int _stretchG, _stretchVersion;

    public bool HasClip => _clip != null || _objClip != null;
    public bool CanStretch => (_hasArea && !_dragging) || _clip != null;

    void UpdateClip(EditorInput i)
    {
        if (i.SizeStep != 0) StepSize(i.SizeStep);
        if (i.ClipRotate) TurnClip(BlockWorld.TurnY, "turned a quarter turn");
        if (i.ClipMirror) TurnClip(BlockWorld.Mirror(MirrorAxis()), "mirrored left to right");
        if (i.Copy || i.Cut) CopyBlocks(i.Cut);
        else if (i.DeleteBlocks) ClearBlocks("deleted");
        if (i.PasteBlocks) PasteBlocks();
        if (i.Duplicate) DuplicateBlocks();
        if (i.StretchAcross != 0 || i.StretchAlong != 0 || i.StretchUp != 0)
        {
            var step = Vector3i.Zero;
            int across = MirrorAxis();
            step[across] = i.StretchAcross;
            step[2 - across] = i.StretchAlong;
            step[1] = i.StretchUp;
            if (_hasArea && !_dragging) StretchArea(step);
            else StretchClip(step);
        }
    }

    // the box Copy / Cut / Delete work on: what stands on the area (the layers outside its face, up to the first empty
    // one), or the area's own blocks when nothing does; else the aimed block
    bool CopyBox(out Vector3i min, out Vector3i max, out int g)
    {
        if (_hasArea && !_dragging && _areaDepth != 0)
        {
            g = _areaG;
            DepthBox(out min, out max);
            return true;
        }
        if (_hasArea && !_dragging)
        {
            (min, max, g) = (AreaMin, AreaMax3, _areaG);
            var step = Vector3i.Zero;
            step[_areaAxis] = _areaSide == 1 ? g : -g;
            Vector3i lo = min + step, hi = max + step;
            int layers = 0;
            while (layers < AreaMax && BlockWorld.InWorld(lo, g) && BlockWorld.InWorld(hi, g) && _world.Copy(lo, hi, g).Solid > 0)
            {
                layers++;
                lo += step;
                hi += step;
            }
            if (layers > 0)
            {
                Vector3i a = min + step, b = hi - step;
                (min, max) = (Vector3i.ComponentMin(a, b), Vector3i.ComponentMax(a, b));
            }
            return true;
        }
        g = Grids[_gridIndex];
        min = max = _selCell;
        if (_hasSel) return true;
        Say("aim at a block (or select an area with F) first");
        return false;
    }

    void CopyBlocks(bool cut)
    {
        if (!CopyBox(out Vector3i min, out Vector3i max, out int g)) return;
        BlockWorld.Clip clip = _world.Copy(min, max, g);
        List<MapMarker> marks = MarksIn(min, max, g, _hasArea);
        if (clip.Solid == 0 && marks.Count == 0)
        {
            Say("nothing to copy there: that box is empty");
            return;
        }
        (_clip, _clipBase, _clipK, _clipG) = (clip, clip, Vector3i.One, g);
        _clipMarksBase = _clipMarks = ToClipMarks(marks, min, g);
        _objClip = null;
        string size = $"{clip.Dims.X} x {clip.Dims.Y} x {clip.Dims.Z}";
        if (cut) ClearBlocks($"cut {size}{ObjectsText(marks.Count)}:");
        else Say($"copied {size} blocks{ObjectsText(marks.Count)}: aim at a face and Ctrl+V to paste (Ctrl+] / Ctrl+[: bigger / smaller)", 5);
    }

    void ClearBlocks(string what)
    {
        if (!CopyBox(out Vector3i min, out Vector3i max, out int g)) return;
        (byte[]? before, long v) = BeginEdit(false);
        _world.FillArea(min, max, g, false);
        List<MapMarker> marks = MarksIn(min, max, g, _hasArea);
        if (marks.Count > 0)
        {
            _doc.Markers.RemoveAll(marks.Contains);
            if (_picked != null && marks.Contains(_picked)) (_picked, _pickedIndex) = (null, -1);
            if (_aim != null && marks.Contains(_aim)) _aim = null;
            _markerVersion++;
        }
        EndEdit(before, v, false, what.StartsWith("cut") ? "cut" : "delete");
        Remesh();
        Say($"{what} Ctrl+V pastes, Ctrl+Z puts it back");
    }

    // Ctrl+D: what Copy would take, copied again just past itself along the face (an area's face, else the aimed
    // face): a pillar on a floor area grows a copy on top, a wall area a copy out in front. The clipboard is kept.
    // Survey batch 1 (docs/MAP_EDITOR.md 10d): EDIT > Duplicate copies / gap make a row of copies in one go (a colonnade,
    // a run of steps), each one a gap of grid cells past the last; one undo step, the area follows the last copy.
    static readonly int[] DupCounts = { 1, 2, 3, 4, 5, 6, 8, 10, 12, 16 };
    static readonly int[] DupGaps = { 0, 1, 2, 3, 4, 6, 8 };
    int _dupCount, _dupGap;
    static string DupGapName(int gap) => gap == 0 ? "no gap (touching)" : gap == 1 ? "1 cell apart" : $"{gap} cells apart";
    string DupText => (DupCounts[_dupCount] == 1 ? "1 copy" : $"{DupCounts[_dupCount]} copies") + ", " + DupGapName(DupGaps[_dupGap]);

    void DuplicateBlocks()
    {
        if (!CopyBox(out Vector3i min, out Vector3i max, out int g)) return;
        BlockWorld.Clip clip = _world.Copy(min, max, g);
        List<ClipMark> marks = ToClipMarks(MarksIn(min, max, g, _hasArea), min, g);
        if (clip.Solid == 0 && marks.Count == 0)
        {
            Say("nothing to duplicate there: that box is empty");
            return;
        }
        int a = _hasArea ? _areaAxis : _selAxis, side = _hasArea ? _areaSide : _selSide;
        int count = DupCounts[_dupCount], step = (clip.Dims[a] + DupGaps[_dupGap]) * g;
        (byte[]? before, long v) = BeginEdit(false);
        int made = 0, placedAll = 0, skippedAll = 0;
        Vector3i last = min;
        for (int k = 1; k <= count; k++)
        {
            Vector3i p = min;
            p[a] += side == 1 ? step * k : -step * k;
            int n = _world.Paste(clip, p, g);
            (int placed, int skipped) = n > 0 || clip.Solid == 0 ? PlaceClipMarks(marks, p, g, 1) : (0, 0);
            if (n == 0 && placed == 0) break;   // the next one would be outside the world too
            made++;
            placedAll += placed;
            skippedAll += skipped;
            last = p;
        }
        EndEdit(before, v, false, made > 1 ? $"duplicate x{made}" : "duplicate");
        if (made == 0)
        {
            Say("the copy would be outside the world");
            return;
        }
        if (_hasArea)
        {
            var shift = Vector3i.Zero;
            shift[a] = last[a] - min[a];
            _areaFrom += shift;
            _areaTo += shift;
        }
        Remesh();
        string copies = made == 1 ? "" : $", {made} copies" + (made < count ? $" (the world ends after {made})" : "");
        Say($"duplicated {clip.Dims.X} x {clip.Dims.Y} x {clip.Dims.Z}{copies}{ObjectsText(placedAll)}{SkippedText(skippedAll)} (Ctrl+D again: more; EDIT > Duplicate copies / gap)", 5);
    }

    // owner 2026-11-26 "yes add the paste level option": EDIT > PASTE > Paste lands: outside the aimed face (like adding a block)
    // or level with it (sunk in so the copy's outer side is flush with the face: a floor strip pasted on a floor's top carries the floor on at its height)
    bool _pasteLevel;
    public string PasteLandsText => _pasteLevel ? "level with the face" : "on the face";
    public void TogglePasteLevel() { _pasteLevel = !_pasteLevel; Say(_pasteLevel ? "Ctrl+V pastes level with the face (sunk in, flush with it)" : "Ctrl+V pastes on the face (outside it)"); }

    // where a paste lands: against the aimed face, outside it (or sunk in level with it), centred across it
    bool PasteSpot(out Vector3i p, out int g)
    {
        g = Grids[_gridIndex];
        p = _selCell;
        if (_clip == null || !_hasSel) return false;
        int a = _selAxis;
        for (int k = 0; k < 3; k++)
        {
            if (k != a) p[k] = _selCell[k] - _clip.Dims[k] / 2 * g;
        }
        int outside = _selSide == 1 ? _selCell[a] + g : _selCell[a] - _clip.Dims[a] * g;
        int level = _selSide == 1 ? _selCell[a] + g - _clip.Dims[a] * g : _selCell[a];
        p[a] = _pasteLevel ? level : outside;
        return true;
    }

    void PasteBlocks()
    {
        if (_objClip != null)
        {
            PasteObject();
            return;
        }
        if (_clip == null)
        {
            Say("nothing copied yet: Ctrl+C copies the aimed block or the area");
            return;
        }
        if (!PasteSpot(out Vector3i p, out int g))
        {
            Say("aim at a face to paste against it");
            return;
        }
        (byte[]? before, long v) = BeginEdit(false);
        int n = _world.Paste(_clip, p, g);
        bool inWorld = BlockWorld.InWorld(p, g) && BlockWorld.InWorld(p + (_clip.Dims - Vector3i.One) * g, g);
        (int placed, int skipped) = n > 0 || (_clip.Solid == 0 && inWorld) ? PlaceClipMarks(_clipMarks, p, g, (float)g / _clipG) : (0, 0);
        EndEdit(before, v, false, "paste");
        if (n == 0 && placed == 0)
        {
            Say(skipped > 0 ? $"nothing pasted{SkippedText(skipped)}" : "the paste is outside the world");
            return;
        }
        Remesh();
        string scale = g == _clipG ? "" : $" at {SizeText(g)}";
        Say($"pasted{scale}{ObjectsText(placed)}{SkippedText(skipped)} (Ctrl+] / Ctrl+[: bigger / smaller)", 5);
    }

    void TurnClip((int[] Perm, bool[] Flip) t, string what)
    {
        if (_objClip != null)
        {
            TurnObject(t, what);
            return;
        }
        if (_clip == null)
        {
            Say("nothing copied yet: Ctrl+C copies the aimed block or the area");
            return;
        }
        _clipMarksBase = TurnClipMarks(_clipMarksBase, _clipBase!.Dims, t.Perm, t.Flip);
        _clipBase = BlockWorld.Transform(_clipBase, t.Perm, t.Flip);
        var k = new Vector3i();
        for (int a = 0; a < 3; a++) k[t.Perm[a]] = _clipK[a];   // the stretch turns with it
        _clipK = k;
        _clip = BlockWorld.Stretch(_clipBase, _clipK);
        _clipMarks = StretchClipMarks(_clipMarksBase, _clipK);
        Say($"the copy is {what}: Ctrl+V pastes it");
    }

    // ---- stretch ----

    // each axis with a step moves one factor along BlockWorld.StretchSteps; false when none could move
    static bool StepStretch(ref Vector3i k, Vector3i step)
    {
        bool moved = false;
        for (int a = 0; a < 3; a++)
        {
            if (step[a] == 0) continue;
            int[] f = BlockWorld.StretchSteps;
            int n = f[Math.Clamp(Array.IndexOf(f, k[a]) + step[a], 0, f.Length - 1)];
            moved |= n != k[a];
            k[a] = n;
        }
        return moved;
    }

    string StretchText(Vector3i k)
    {
        int across = MirrorAxis();
        return $"{k[across]}x wide, {k[2 - across]}x long, {k.Y}x tall";
    }

    void StretchLimit(Vector3i step)
    {
        if (step.X + step.Y + step.Z > 0) Say("8x is as far as a stretch goes");
        else Say("that's back to 1x already: to shrink, copy it and paste smaller (Ctrl+[ )");
    }

    void StretchClip(Vector3i step)
    {
        if (_clipBase == null)
        {
            Say(_objClip != null ? "a copied object can't stretch: copy blocks to stretch them" : "nothing to stretch: select an area (F) or copy something (Ctrl+C) first");
            return;
        }
        if (!StepStretch(ref _clipK, step))
        {
            StretchLimit(step);
            return;
        }
        _clip = BlockWorld.Stretch(_clipBase, _clipK);
        _clipMarks = StretchClipMarks(_clipMarksBase, _clipK);
        Say($"the copy is stretched {StretchText(_clipK)} ({_clip.Dims.X} x {_clip.Dims.Y} x {_clip.Dims.Z}): Ctrl+V pastes it", 5);
    }

    // stretches what Ctrl+C would take, in place: up from a floor area (down from a ceiling, out from a wall), and sideways
    // away from the camera and to its right; the area grows with it. centred (Ctrl+] / Ctrl+[): sideways it grows round its
    // middle instead (owner 2026-11-26: growing from one corner read as broken)
    void StretchArea(Vector3i step, bool centred = false)
    {
        if (_stretchSrc == null || _world.Version != _stretchVersion || _areaFrom != _stretchFrom || _areaTo != _stretchTo)
        {
            if (!CopyBox(out Vector3i min, out Vector3i max, out int g)) return;
            BlockWorld.Clip clip = _world.Copy(min, max, g);
            if (clip.Solid == 0)
            {
                Say("nothing to stretch there: that box is empty");
                return;
            }
            (_stretchSrc, _stretchMin, _stretchMax, _stretchG, _stretchK) = (clip, min, max, g, Vector3i.One);
            (_stretchAreaMin, _stretchAreaMax) = (AreaMin, AreaMax3);
            _stretchWorld = _world.Snapshot();
        }
        Vector3i k = _stretchK;
        if (!StepStretch(ref k, step))
        {
            StretchLimit(step);
            return;
        }
        BlockWorld.Clip big = BlockWorld.Stretch(_stretchSrc, k);
        int across = MirrorAxis(), gs = _stretchG;
        var right = new Vector3(MathF.Cos(_yaw), 0, MathF.Sin(_yaw));
        var ahead = new Vector3(MathF.Sin(_yaw), 0, -MathF.Cos(_yaw));
        Vector3i p = _stretchMin;
        for (int a = 0; a < 3; a++)
        {
            int grow = big.Dims[a] - _stretchSrc.Dims[a];
            if (centred && a != _areaAxis)
            {
                p[a] -= grow / 2 * gs;   // an odd step leaves the extra cell on the high side
                continue;
            }
            bool back = a == _areaAxis ? _areaSide == 0 : a != 1 && (a == across ? right[a] : ahead[a]) < 0;
            if (back) p[a] -= grow * gs;
        }
        Vector3i end = p + (big.Dims - Vector3i.One) * gs;
        if (!BlockWorld.InWorld(p, gs) || !BlockWorld.InWorld(end, gs))
        {
            Say("that stretch would reach outside the world");
            return;
        }
        (byte[]? before, long v) = BeginEdit(false);
        _world.Restore(_stretchWorld!);
        _world.FillArea(_stretchMin, _stretchMax, gs, false);
        _world.Paste(big, p, gs);
        EndEdit(before, v, false, "stretch");
        _stretchK = k;
        Vector3i lo = _stretchAreaMin, hi = _stretchAreaMax;
        for (int a = 0; a < 3; a++)
        {
            if (a == _areaAxis) continue;
            lo[a] = Math.Min(lo[a], p[a]);
            hi[a] = Math.Max(hi[a], end[a]);
        }
        (_areaFrom, _areaTo) = (lo, hi);
        (_stretchFrom, _stretchTo, _stretchVersion) = (_areaFrom, _areaTo, _world.Version);
        Remesh();
        Say(centred
            ? $"scaled {StretchText(k)} round its middle ({big.Dims.X} x {big.Dims.Y} x {big.Dims.Z}): Ctrl+] / Ctrl+[ again, Ctrl+Z undoes a step"
            : $"stretched {StretchText(k)} in place ({big.Dims.X} x {big.Dims.Y} x {big.Dims.Z}): Ctrl+Shift+arrows / PgUp / PgDn again, Ctrl+Z undoes a step", 5);
    }

    // mirroring flips the clip across the way the camera looks: x when looking along z, z when looking along x
    int MirrorAxis() => MathF.Abs(MathF.Sin(_yaw)) > MathF.Abs(MathF.Cos(_yaw)) ? 2 : 0;

    // the paste preview, yellow, while Ctrl is held
    void PasteLines(List<float> lines)
    {
        if (!_in.Ctrl || _clip == null || !PasteSpot(out Vector3i p, out int g)) return;
        var pad = new Vector3(0.02f);
        Vector3 lo = BlockWorld.ToWorld(p) - pad, hi = BlockWorld.ToWorld(p + _clip.Dims * g) + pad;
        var col = new Vector3(1, 0.85f, 0.2f);
        Vector3 C(int c) => new(c % 2 == 0 ? lo.X : hi.X, (c >> 1) % 2 == 0 ? lo.Y : hi.Y, c >> 2 == 0 ? lo.Z : hi.Z);
        for (int c = 0; c < 8; c++)
        {
            for (int k = 0; k < 3; k++)
            {
                if ((c & (1 << k)) == 0) Line(lines, C(c), C(c | (1 << k)), col);
            }
        }
    }
}
