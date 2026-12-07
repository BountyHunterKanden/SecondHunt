using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using MphRecomp.Arenas;
using MphRecomp.Arenas.Editor;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// Survey batch 1 (docs/MAP_EDITOR.md 10d; 6.1 rule 5 "holes to the void"): the leak finder in the F7 check. It walks the
// floor a hunter can reach from the start points (and the pad landings and teleporter exits; the PLAY spot when there are
// no starts) on a half-unit grid with MPH's moves: steps, a jump up to 2.54 (measured, ArenaNav's JumpRise notes), any
// drop onto floor above the fall-death height. A step that leads off into nothing (no surface under it down to the
// fall-death height, and no kill zone below) is an open edge; a step out of the block world's box leaves the map's space.
// Spots near each other are one leak; each leak is a CHECK row that flies there and draws the way in from a start point.
// The collision is the compile's: blocks (not hologram faces), shapes, solid and invisible mesh pieces, game elements and
// the invisible-wall volumes, cast with ArenaRaycaster (the bots' map's ray grid). F5's check doesn't run it (open edges
// are normal in MPH arenas; F7 is where you go looking).
public sealed partial class MapEditorScreen
{
    const float LeakGrid = 0.5f, LeakStep = 0.6f, LeakJump = 2.54f, LeakBody = 1.6f, LeakKnee = 0.5f;
    const int LeakNodesMax = 300_000, LeakRows = 8;
    const double LeakMsMax = 3000;

    sealed record Leak(bool OutOfSpace, List<Vector3> Spots, List<Vector3> Path);

    // what a hunter collides with, as the compile builds it; kills gets the kill zones' boxes
    ArenaRaycaster LeakCollision(List<(Vector3 Min, Vector3 Max)> kills)
    {
        var tris = new List<(Vector3 A, Vector3 B, Vector3 C)>();
        foreach (BlockMesher.Tri t in BlockMesher.Build(_world, _textures, merge: true))
        {
            if ((t.Surf & BlockWorld.SurfHologram) == 0) tris.Add((t.A, t.B, t.C));
        }
        foreach (BlockMesher.Tri t in ShapeMesher.Build(_doc.Markers, _textures)) tris.Add((t.A, t.B, t.C));
        MeshMesher.Result meshes = MeshMesher.Build(_doc.Markers, _textures);
        foreach (BlockMesher.Tri t in meshes.Solid.Concat(meshes.CollideOnly)) tris.Add((t.A, t.B, t.C));
        foreach (ElemHit e in ElementHits())
        {
            foreach ((Vector3 a, Vector3 b, Vector3 c, _) in e.Tris) tris.Add((a, b, c));
        }
        foreach (MapMarker v in _doc.Markers.Where(m => m.Kind == MapMarker.Volume))
        {
            (Vector3 lo, Vector3 hi) = v.VolumeBox();
            if (v.ItemType == MapMarker.VolKill) kills.Add((lo, hi));
            else if (v.ItemType is MapMarker.VolWall or MapMarker.VolWallPlayers) LeakBox(tris, lo, hi);
        }
        return new ArenaRaycaster(tris);
    }

    static void LeakBox(List<(Vector3, Vector3, Vector3)> tris, Vector3 lo, Vector3 hi)
    {
        Vector3 P(int i) => new((i & 1) != 0 ? hi.X : lo.X, (i & 2) != 0 ? hi.Y : lo.Y, (i & 4) != 0 ? hi.Z : lo.Z);
        int[][] faces = { new[] { 0, 2, 6, 4 }, new[] { 1, 3, 7, 5 }, new[] { 0, 1, 5, 4 }, new[] { 2, 3, 7, 6 }, new[] { 0, 1, 3, 2 }, new[] { 4, 5, 7, 6 } };
        foreach (int[] f in faces)
        {
            tris.Add((P(f[0]), P(f[1]), P(f[2])));
            tris.Add((P(f[0]), P(f[2]), P(f[3])));
        }
    }

    // where the walk starts: start points, pad landings, teleporter exits; with no start points, the PLAY spot
    List<Vector3> LeakSeeds()
    {
        var seeds = new List<Vector3>();
        foreach (MapMarker m in _doc.Markers)
        {
            if (m.Kind == MapMarker.Spawn) seeds.Add(MarkerPos(m));
            else if (m.Kind is MapMarker.Pad or MapMarker.Tele && (MarkerTarget(m) - MarkerPos(m)).Length > 0.1f) seeds.Add(MarkerTarget(m));
        }
        if (!_doc.Markers.Any(m => m.Kind == MapMarker.Spawn)) seeds.Add(_hasSel ? _hitPoint : _cam);
        return seeds;
    }

    List<Leak> FindLeaks(out int walked, out bool cut)
    {
        var clock = Stopwatch.StartNew();
        var kills = new List<(Vector3 Min, Vector3 Max)>();
        ArenaRaycaster ray = LeakCollision(kills);
        float kill = KillHeight;
        Vector3 wlo = BlockWorld.Origin, whi = BlockWorld.Origin + new Vector3(BlockWorld.Size * BlockWorld.Unit);
        bool InKill(Vector3 p) => kills.Any(k => p.X >= k.Min.X && p.X <= k.Max.X && p.Y >= k.Min.Y && p.Y <= k.Max.Y && p.Z >= k.Min.Z && p.Z <= k.Max.Z);
        bool KillBelow(Vector3 p) => kills.Any(k => p.X >= k.Min.X && p.X <= k.Max.X && p.Z >= k.Min.Z && p.Z <= k.Max.Z && k.Min.Y <= p.Y);
        bool Clear(Vector3 a, Vector3 b) => ray.Cast(a, b) == null;
        // the first surface under (x, top, z) above the fall-death height: where, and whether it's floor; null = nothing
        (Vector3 P, bool Floor)? Under(float x, float top, float z)
        {
            var from = new Vector3(x, top, z);
            var to = new Vector3(x, kill, z);
            if (top <= kill || ray.Cast(from, to) is not { } h) return null;
            return (from + (to - from) * h.T, MathF.Abs(h.Normal.Y) >= 0.5f);
        }
        int Ix(float v, float o) => (int)MathF.Floor((v - o) / LeakGrid);
        float Cx(int i, float o) => o + (i + 0.5f) * LeakGrid;

        var pos = new List<Vector3>();
        var parent = new List<int>();
        var index = new Dictionary<(int, int, int), int>();
        var queue = new Queue<int>();
        var found = new List<(Vector3 Spot, bool Out, int From)>();
        var foundAt = new HashSet<(int, int, int)>();
        (int, int, int) Key(Vector3 p) => (Ix(p.X, wlo.X), (int)MathF.Round(p.Y / 0.25f), Ix(p.Z, wlo.Z));
        void Add(Vector3 p, int from)
        {
            if (pos.Count >= LeakNodesMax || InKill(p + new Vector3(0, 0.5f, 0))) return;
            if (!Clear(p + new Vector3(0, 0.05f, 0), p + new Vector3(0, LeakBody, 0))) return;   // no headroom: not a place to stand
            (int, int, int) k = Key(p);
            if (index.ContainsKey(k)) return;
            index[k] = pos.Count;
            pos.Add(p);
            parent.Add(from);
            queue.Enqueue(pos.Count - 1);
        }
        void Found(Vector3 spot, bool outside, int from)
        {
            if (foundAt.Add(Key(spot))) found.Add((spot, outside, from));
        }

        foreach (Vector3 s in LeakSeeds())
        {
            float x = Cx(Ix(s.X, wlo.X), wlo.X), z = Cx(Ix(s.Z, wlo.Z), wlo.Z);
            if (Under(x, s.Y + 1, z) is { Floor: true } u) Add(u.P, -1);
        }

        cut = false;
        int[] dx = { 1, -1, 0, 0 }, dz = { 0, 0, 1, -1 };
        while (queue.Count > 0)
        {
            if (clock.Elapsed.TotalMilliseconds > LeakMsMax || pos.Count >= LeakNodesMax)
            {
                cut = true;
                break;
            }
            int i = queue.Dequeue();
            Vector3 a = pos[i];
            for (int d = 0; d < 4; d++)
            {
                float bx = a.X + dx[d] * LeakGrid, bz = a.Z + dz[d] * LeakGrid;
                var knee = new Vector3(bx, a.Y + LeakKnee, bz);
                bool wall = !Clear(a + new Vector3(0, LeakKnee, 0), knee);
                if (!wall && (bx < wlo.X || bx > whi.X || bz < wlo.Z || bz > whi.Z))
                {
                    Found(new Vector3(bx, a.Y, bz), true, i);
                    continue;
                }
                // walked: the floor there, a step up or any drop down
                if (!wall)
                {
                    (Vector3 P, bool Floor)? u = Under(bx, a.Y + LeakStep, bz);
                    if (u == null)
                    {
                        if (!KillBelow(new Vector3(bx, a.Y, bz))) Found(new Vector3(bx, a.Y, bz), false, i);
                    }
                    else if (u.Value.Floor) Add(u.Value.P, i);
                }
                // jumped: a ledge or a platform up to the jump's height, with the way up and across clear
                if (Under(bx, a.Y + LeakJump, bz) is { Floor: true } j && j.P.Y > a.Y + LeakStep)
                {
                    float top = j.P.Y + 1;
                    if (Clear(a + new Vector3(0, 0.1f, 0), new Vector3(a.X, top, a.Z)) && Clear(new Vector3(a.X, top, a.Z), new Vector3(bx, top, bz)))
                        Add(j.P, i);
                }
            }
        }
        walked = pos.Count;

        // spots within 3 units of each other (through a chain) are one leak
        var cells = new Dictionary<(int, int, int), List<int>>();
        for (int k = 0; k < found.Count; k++)
        {
            Vector3 p = found[k].Spot;
            var c = ((int)MathF.Floor(p.X / 3), (int)MathF.Floor(p.Y / 3), (int)MathF.Floor(p.Z / 3));
            if (!cells.TryGetValue(c, out List<int>? l)) cells[c] = l = new List<int>();
            l.Add(k);
        }
        var leaks = new List<Leak>();
        var done = new HashSet<(int, int, int)>();
        foreach ((int, int, int) start in cells.Keys)
        {
            if (!done.Add(start)) continue;
            var spots = new List<int>();
            var open = new Stack<(int, int, int)>();
            open.Push(start);
            while (open.Count > 0)
            {
                (int x, int y, int z) c = open.Pop();
                spots.AddRange(cells[c]);
                for (int ox = -1; ox <= 1; ox++)
                    for (int oy = -1; oy <= 1; oy++)
                        for (int oz = -1; oz <= 1; oz++)
                        {
                            var n = (c.x + ox, c.y + oy, c.z + oz);
                            if (cells.ContainsKey(n) && done.Add(n)) open.Push(n);
                        }
            }
            bool outside = spots.Any(k => found[k].Out);
            List<int> kept = outside ? spots.Where(k => found[k].Out).ToList() : spots;
            Vector3 mean = kept.Aggregate(Vector3.Zero, (s, k) => s + found[k].Spot) / kept.Count;
            int rep = kept.MinBy(k => (found[k].Spot - mean).LengthSquared);
            var path = new List<Vector3> { found[rep].Spot };
            for (int n = found[rep].From; n >= 0; n = parent[n]) path.Add(pos[n]);
            path.Reverse();
            leaks.Add(new Leak(outside, spots.Select(k => found[k].Spot).Prepend(found[rep].Spot).ToList(), path));
        }
        Log.Info("MapMaker", $"leak finder: {walked} spots walked, {found.Count} open, {leaks.Count} leaks, {clock.ElapsedMilliseconds} ms{(cut ? " (stopped early)" : "")}");
        return leaks.OrderByDescending(l => l.OutOfSpace).ThenByDescending(l => l.Spots.Count).ToList();
    }

    // the CHECK rows: one per leak (the biggest first), then one for the rest
    void LeakProblems(List<MapProblem> list)
    {
        List<Leak> leaks = FindLeaks(out int walked, out bool cut);
        if (walked == 0)
        {
            list.Add(new(false, "leak finder: no floor under the start points to walk from", null));
            return;
        }
        foreach (Leak l in leaks.Take(LeakRows))
        {
            int n = l.Spots.Count - 1;
            string text = l.OutOfSpace
                ? "leak: hunters can walk out of the map's space here"
                : $"leak: an open edge into the void, {n} spot{(n == 1 ? "" : "s")} long (a wall, or a kill zone under it if meant)";
            list.Add(new(false, text, l.Spots[0], l.Path));
        }
        if (leaks.Count > LeakRows) list.Add(new(false, $"leak: {leaks.Count - LeakRows} more open edges (fix the ones above and check again)", null));
        if (cut) list.Add(new(false, $"leak finder: the map is too big to walk all of in one go ({walked:N0} spots): edges further out weren't looked at", null));
    }

    IReadOnlyList<Vector3>? _jumpPath;
    double _jumpPathUntil;

    // the way in to the last leak jumped to: a cyan line along the floor from a start point, for 20 seconds
    void LeakPathLines(List<float> lines)
    {
        if (_jumpPath == null || _clock.Elapsed.TotalSeconds >= _jumpPathUntil) return;
        var c = new Vector3(0.2f, 0.9f, 1f);
        var up = new Vector3(0, 0.15f, 0);
        int stride = Math.Max(1, _jumpPath.Count / 600);
        Vector3 last = _jumpPath[0];
        for (int k = stride; k < _jumpPath.Count + stride; k += stride)
        {
            Vector3 p = _jumpPath[Math.Min(k, _jumpPath.Count - 1)];
            Line(lines, last + up, p + up, c);
            last = p;
        }
    }
}
