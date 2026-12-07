using System;
using System.Collections.Generic;
using System.Linq;
using MphRecomp.Arenas.Editor;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// Map maker survey batch 2 (docs/MAP_EDITOR.md 10d): live mirror while building (EDIT > MIRROR WHILE BUILDING). Every block
// edit is copied to the other side as it is made: across X, across Z, both (four corners), or turned round the middle (two
// or four ways). One place does it: BlockWorld.Touch notes the box each edit writes (BeginEdit starts it), and EndEdit
// copies that box, turned or mirrored, onto the other side(s) in the same undo step (overwriting what was there, so
// removing blocks mirrors too). An edit that crosses the middle line keeps its bigger side. New start points, pickups,
// lights and bot nodes get mirrored copies too (facing turned to match); moving an object later doesn't move its copy.
// Brush tools B1 (owner 2026-11-26): new shapes and free solids too, mirrored or turned to match (MirrorShape). Like the
// rest, the copy is made when the shape is placed: a later slice, face push or paint on one side isn't repeated on the other.
// The middle is the world's 0,0 to start with; "Middle here" puts it on the aimed block (snapped to the grid).
public sealed partial class MapEditorScreen
{
    static readonly string[] MirrorNames =
    {
        "Off",
        "Across X (left / right)",
        "Across Z (front / back)",
        "Across X and Z (four corners)",
        "Turned, 2 ways (half turn round the middle)",
        "Turned, 4 ways (quarter turns round the middle)",
    };

    int _mirror;                                          // index into MirrorNames
    Vector3i _mirrorMid = new(BlockWorld.Size / 2, 0, BlockWorld.Size / 2);   // steps (x, z): world 0, 0
    HashSet<MapMarker>? _marksBefore;                     // the objects before the edit (BeginEdit): the new ones get copies
    const int MirrorCellsMax = 400_000;

    public bool MirrorOn => _mirror != 0;
    public string MirrorText => MirrorNames[_mirror].Split(" (")[0];
    public string MirrorMidText => $"{BlockWorld.ToWorld(new Vector3(_mirrorMid.X, 0, _mirrorMid.Z)).X:0.##}, {BlockWorld.ToWorld(new Vector3(_mirrorMid.X, 0, _mirrorMid.Z)).Z:0.##}";

    void ChooseMirror(int index)
    {
        _mirror = Math.Clamp(index, 0, MirrorNames.Length - 1);
        Say(_mirror == 0 ? "mirror while building: off" : $"mirror while building: {MirrorNames[_mirror]}, round {MirrorMidText} (the pink lines). Every block you add, remove or paint is copied over; a new object or solid gets its copy when placed (a later move, slice or push isn't repeated)", 6);
    }

    // the middle on the aimed block's corner nearest the aim, on the grid
    public void MirrorMidHere()
    {
        if (!_hasSel)
        {
            Say("aim at a block first: the mirror's middle goes on it");
            return;
        }
        int g = Grids[_gridIndex];
        Vector3 steps = (_hitPoint - BlockWorld.Origin) / BlockWorld.Unit;
        int x = (int)MathF.Round(steps.X / g) * g, z = (int)MathF.Round(steps.Z / g) * g;
        _mirrorMid = new Vector3i(Math.Clamp(x, 0, BlockWorld.Size), 0, Math.Clamp(z, 0, BlockWorld.Size));
        Say($"mirror middle: {MirrorMidText}", 4);
    }

    public void MirrorMidReset()
    {
        _mirrorMid = new Vector3i(BlockWorld.Size / 2, 0, BlockWorld.Size / 2);
        Say("mirror middle: the world's middle (0, 0)");
    }

    // one copy: how the clip turns (BlockWorld.Transform), where a point (x, z from the middle) goes, how a yaw turns
    readonly record struct Sym(int[] Perm, bool[] Flip, Func<Vector2, Vector2> P, Func<float, float> Yaw);

    static readonly Sym FlipX = new(new[] { 0, 1, 2 }, new[] { true, false, false }, p => new(-p.X, p.Y), y => -y);
    static readonly Sym FlipZ = new(new[] { 0, 1, 2 }, new[] { false, false, true }, p => new(p.X, -p.Y), y => MathF.PI - y);
    static readonly Sym Half = new(new[] { 0, 1, 2 }, new[] { true, false, true }, p => new(-p.X, -p.Y), y => y + MathF.PI);
    static readonly Sym Quarter = new(new[] { 2, 1, 0 }, new[] { false, false, true }, p => new(-p.Y, p.X), y => y + MathF.PI / 2);
    static readonly Sym Three = new(new[] { 2, 1, 0 }, new[] { true, false, false }, p => new(p.Y, -p.X), y => y - MathF.PI / 2);

    Sym[] MirrorSyms => _mirror switch
    {
        1 => new[] { FlipX },
        2 => new[] { FlipZ },
        3 => new[] { FlipX, FlipZ, Half },
        4 => new[] { Half },
        5 => new[] { Quarter, Half, Three },
        _ => Array.Empty<Sym>(),
    };

    bool MirrorClipsX => _mirror is 1 or 3 or 4 or 5;
    bool MirrorClipsZ => _mirror is 2 or 3 or 5;

    // BeginEdit: note what the edit writes
    void MirrorBegin()
    {
        _marksBefore = new HashSet<MapMarker>(_doc.Markers);
        if (_mirror != 0) _world.StartTouch();
    }

    // EndEdit: the written box (and the new objects) onto the other side(s)
    void MirrorEnd()
    {
        bool touched = _world.Touch && _world.Touched;
        _world.Touch = false;
        if (_mirror == 0) return;
        if (touched) MirrorBlocks();
        MirrorMarks();
    }

    void MirrorBlocks()
    {
        Vector3i mn = _world.TouchMin, mx = _world.TouchMax;
        Vector3i c = _mirrorMid;
        // an edit across the middle keeps its bigger side
        if (MirrorClipsX && mn.X < c.X && mx.X > c.X)
        {
            if (c.X - mn.X >= mx.X - c.X) mx.X = c.X;
            else mn.X = c.X;
        }
        if (MirrorClipsZ && mn.Z < c.Z && mx.Z > c.Z)
        {
            if (c.Z - mn.Z >= mx.Z - c.Z) mx.Z = c.Z;
            else mn.Z = c.Z;
        }
        // the copy grid: the finest node written, made smaller until the mirrored corners land on it too
        int g = Math.Max(1, _world.TouchSize);
        bool Fits(int s) => (2 * c.X) % s == 0 && (2 * c.Z) % s == 0 && (c.X + c.Z) % s == 0 && ((c.Z - c.X) % s + s) % s == 0
            && mn.X % s == 0 && mn.Z % s == 0 && mx.X % s == 0 && mx.Z % s == 0;
        while (g > 1 && !Fits(g)) g /= 2;
        // the box on that grid (its y on it too)
        mn.Y = mn.Y / g * g;
        mx.Y = (mx.Y + g - 1) / g * g;
        Vector3i n = (mx - mn) / g;
        if (n.X <= 0 || n.Y <= 0 || n.Z <= 0) return;
        if ((long)n.X * n.Y * n.Z > MirrorCellsMax)
        {
            Say("mirror: that edit was too big to copy over (do it in smaller pieces)", 5);
            return;
        }
        BlockWorld.Clip clip = _world.Copy(mn, mx - new Vector3i(g), g);
        int written = 0;
        foreach (Sym s in MirrorSyms)
        {
            Vector2 a = s.P(new Vector2(mn.X - c.X, mn.Z - c.Z)), b = s.P(new Vector2(mx.X - c.X, mx.Z - c.Z));
            var at = new Vector3i((int)MathF.Round(MathF.Min(a.X, b.X)) + c.X, mn.Y, (int)MathF.Round(MathF.Min(a.Y, b.Y)) + c.Z);
            BlockWorld.Clip turned = BlockWorld.Transform(clip, s.Perm, s.Flip);
            written += _world.Paste(turned, at, g, whole: true);
        }
        if (written == 0 && MirrorSyms.Length > 0) Say("mirror: the other side is outside the world (move the mirror's middle)", 4);
    }

    static readonly string[] MirroredKinds = { MapMarker.Spawn, MapMarker.Item, MapMarker.Light, MapMarker.Node, MapMarker.Shape };

    void MirrorMarks()
    {
        if (_marksBefore == null) return;
        List<MapMarker> fresh = _doc.Markers.Where(m => !_marksBefore.Contains(m) && MirroredKinds.Contains(m.Kind)).ToList();
        if (fresh.Count == 0) return;
        Vector3 mid = BlockWorld.ToWorld(new Vector3(_mirrorMid.X, 0, _mirrorMid.Z));
        Vector3 Map(Sym s, Vector3 p)
        {
            Vector2 q = s.P(new Vector2(p.X - mid.X, p.Z - mid.Z));
            return new Vector3(q.X + mid.X, p.Y, q.Y + mid.Z);
        }
        int skipped = 0;
        foreach (MapMarker m in fresh)
        {
            foreach (Sym s in MirrorSyms)
            {
                MapMarker k = m.Clone();
                Vector3 p = Map(s, MarkerPos(m)), t = Map(s, MarkerTarget(m));
                if ((p - MarkerPos(m)).Length < 0.5f) continue;   // on the middle line: the copy would sit on it
                (k.X, k.Y, k.Z, k.TX, k.TY, k.TZ) = (p.X, p.Y, p.Z, t.X, t.Y, t.Z);
                if (m.Kind == MapMarker.Shape) SolidMesher.MirrorShape(k, s.P);
                else k.Yaw = s.Yaw(m.Yaw);
                if (MarkFull(k))
                {
                    skipped++;
                    continue;
                }
                _doc.Markers.Add(k);
            }
        }
        _markerVersion++;
        if (skipped > 0) Say($"mirror: {skipped} cop{(skipped == 1 ? "y" : "ies")} left out (the map has no room for more of them)", 4);
    }

    // the middle line(s), pink, on the aimed floor's height
    void MirrorLines(List<float> lines)
    {
        if (_mirror == 0) return;
        Vector3 mid = BlockWorld.ToWorld(new Vector3(_mirrorMid.X, 0, _mirrorMid.Z));
        float y = (_hasSel ? _hitPoint.Y : _cam.Y - 4) + 0.04f;
        var col = new Vector3(1, 0.4f, 0.85f);
        const float R = 64;
        bool x = _mirror is 1 or 3 or 5 or 4, z = _mirror is 2 or 3 or 5 or 4;
        // across X: the line x = mid runs along z
        if (x) Line(lines, new Vector3(mid.X, y, mid.Z - R), new Vector3(mid.X, y, mid.Z + R), col);
        if (z) Line(lines, new Vector3(mid.X - R, y, mid.Z), new Vector3(mid.X + R, y, mid.Z), col);
        for (int k = -16; k <= 16; k++)
        {
            if (x) Line(lines, new Vector3(mid.X, y, mid.Z + k * 4), new Vector3(mid.X, y + 1.5f, mid.Z + k * 4), col * 0.6f);
            if (z) Line(lines, new Vector3(mid.X + k * 4, y, mid.Z), new Vector3(mid.X + k * 4, y + 1.5f, mid.Z), col * 0.6f);
        }
        Line(lines, new Vector3(mid.X, y, mid.Z), new Vector3(mid.X, y + 4, mid.Z), col);
    }
}
