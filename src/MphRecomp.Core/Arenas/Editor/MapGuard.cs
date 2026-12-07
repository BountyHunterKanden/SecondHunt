using System;
using System.Collections.Generic;
using System.Linq;
using MphRecomp.Render;
using OpenTK.Mathematics;

namespace MphRecomp.Arenas.Editor
{
    // E10a PUBLISH (docs/MAP_EDITOR.md 9.1, 9.2): a public copy carries its imported meshes' triangles, so an import that is
    // a game room ripped out of the ROM would hand that room to everyone. Before publishing, the map's imports are matched
    // against the player's own game rooms (any scale, turn and place); a close match refuses the publish and points at the
    // room's element instead (an element is drawn from each player's own game, never carried in the file).
    //
    // The match: every triangle gets a shape key (its sorted edge lengths over the longest, quantised: the same at any scale
    // or turn). A few of each imported piece's triangles whose key is rare in the room are each paired with the room's
    // triangles of that key; each pair gives one scale + turn + offset. Under that placement ALL the map's imported
    // triangles (every piece together, so a room split into per-texture pieces counts whole) are laid on the room, and a
    // triangle lands when a room triangle of the same key and area sits at its centre. The score is how much of the ROOM
    // the landed triangles reproduce (its area or its triangle count, the higher), and it only counts when the reproduced
    // part has depth: a part lying mostly in one plane (a floor, a wall) is a flat grid any room has, not that room.
    //
    // Why not the share of the import (the first version, 11-17): a small plain piece (a Quake map's 31-triangle lava strip,
    // a 44-triangle item box) found some scale and place where half of it sat on a room built from rectangles, so 8 of 10
    // LibreQuake maps were refused while matching 8+ rooms at once (docs/MAP_EDITOR.md 9.2, as built 11-28).
    public static class MapGuard
    {
        public sealed class Refused : Exception
        {
            public Refused(string message) : base(message) { }
        }

        public const float RefuseCover = 0.2f;   // of one room (area or triangle count) reproduced by the map's imports (no original map reached a part with depth at all: 11-28)
        public const float MaxFlat = 0.75f;      // a reproduced part with more of its area in one plane is a plain floor / wall
        public const int MinTriangles = 24;      // imports (all pieces together) or reproduced parts smaller than this are too plain

        // one room's best placement: how much of it the imports reproduce (Cover = the higher of AreaCover and CountCover),
        // how flat that part is, how many room triangles it hit, and the share of the import's area that landed
        public readonly record struct Found(string Room, string Piece, float Cover, float AreaCover, float CountCover, float Flat, int Hits, float ImportShare)
        {
            public bool Refuses => Cover >= RefuseCover && Flat <= MaxFlat && Hits >= MinTriangles;
            public float Rank => (Flat <= MaxFlat && Hits >= MinTriangles ? 2 : 0) + Cover;
        }

        readonly record struct Tri(Vector3 A, Vector3 B, Vector3 C, Vector3 Mid, float Area, int Key);

        sealed class Room
        {
            public string Name = "";
            public List<Tri> Tris = new();
            public Dictionary<int, List<int>> ByKey = new();
            public Dictionary<(int, int, int), List<int>> Cells = new();
            public float Cell, Area;
            public int[] Plane = Array.Empty<int>();   // each triangle's plane (turn + offset, quantised) for the flatness
            public int[] Stamp = Array.Empty<int>();   // which placement last hit each triangle (counted once per placement)
            public int Now;
        }

        sealed class Import
        {
            public readonly List<Tri> Tris = new();
            public readonly List<(string Name, int Start, int Count, float Area)> Pieces = new();
            public Vector3 Mid;
        }

        static readonly Dictionary<string, Room?> _rooms = new();

        // throws Refused when the map's imports reproduce a game room; returns what it checked (for the log)
        public static string Check(IReadOnlyList<MapMarker> markers)
        {
            var keys = markers.Where(m => m.Kind == MapMarker.Mesh && m.Part != null).Select(m => m.Part!).Distinct().ToList();
            if (keys.Count == 0) return "no imported meshes";
            Import imp = ImportOf(keys.Select(k => MeshImport.Get(k)).Where(p => p != null)!);
            if (imp.Tris.Count < MinTriangles) return $"{keys.Count} imported meshes, too small to match ({imp.Tris.Count} triangles)";
            var clock = System.Diagnostics.Stopwatch.StartNew();
            Found?[] found = Each(imp, stop: true);
            // the first refusing room in the list order (MP arenas first), so the message names the same room every time
            if (found.FirstOrDefault(f => f is { Refuses: true }) is Found f)
            {
                throw new Refused($"the import {f.Piece} matches the game room {MapElements.RoomLabel(f.Room)} ({f.Cover * 100:0}% of the room): "
                    + "a public map can't carry a game room's geometry. Place it as an element instead (Q > ELEMENTS, that room): "
                    + "elements are drawn from each player's own game");
            }
            return $"{imp.Pieces.Count} imported meshes ({imp.Tris.Count} triangles) checked against {found.Count(x => x != null)} game rooms, "
                + $"no match ({clock.Elapsed.TotalSeconds:0.0} s)";
        }

        // every room's best placement for these pieces, the closest first (the tools' survey; Check stops at a refusal)
        public static List<Found> Survey(IEnumerable<MeshImport.Piece> pieces)
        {
            Import imp = ImportOf(pieces);
            if (imp.Tris.Count < MinTriangles) return new List<Found>();
            return Each(imp, stop: false).OfType<Found>().Select(f => f with { Room = MapElements.RoomLabel(f.Room) }).OrderByDescending(f => f.Rank).ToList();
        }

        static readonly object _gate = new();

        // the rooms side by side (each room's scratch marks belong to one thread). The rooms are read first, one at a
        // time (the game's model reader is not shared between threads). stop: rooms after the first refusing one are skipped
        static Found?[] Each(Import imp, bool stop)
        {
            lock (_gate)
            {
                var names = MapElements.Rooms().Select(r => r.Name).ToList();
                Room?[] rooms = names.Select(RoomOf).ToArray();
                var found = new Found?[rooms.Length];
                var opts = new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount - 1) };
                System.Threading.Tasks.Parallel.For(0, rooms.Length, opts, (i, state) =>
                {
                    if (rooms[i] is not Room room) return;
                    Found f = Best(imp, room, stop);
                    found[i] = f;
                    if (stop && f.Refuses) state.Break();   // still finishes every room before this one
                });
                return found;
            }
        }

        static Import ImportOf(IEnumerable<MeshImport.Piece> pieces)
        {
            var imp = new Import();
            Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
            foreach (MeshImport.Piece p in pieces)
            {
                int start = imp.Tris.Count;
                float area = 0;
                float[] pos = p.Pos;
                for (int i = 0; i + 9 <= pos.Length; i += 9)
                {
                    Tri t = Make(new Vector3(pos[i], pos[i + 1], pos[i + 2]), new Vector3(pos[i + 3], pos[i + 4], pos[i + 5]), new Vector3(pos[i + 6], pos[i + 7], pos[i + 8]));
                    if (t.Key == 0) continue;
                    imp.Tris.Add(t);
                    area += t.Area;
                    lo = Vector3.ComponentMin(lo, t.Mid);
                    hi = Vector3.ComponentMax(hi, t.Mid);
                }
                if (imp.Tris.Count > start) imp.Pieces.Add((p.Name, start, imp.Tris.Count - start, area));
            }
            imp.Mid = imp.Tris.Count > 0 ? (lo + hi) / 2 : Vector3.Zero;
            return imp;
        }

        // the shape key: sorted edge lengths over the longest, in 64ths (0 = a sliver, not used)
        static int KeyOf(Vector3 a, Vector3 b, Vector3 c)
        {
            float x = (b - a).Length, y = (c - b).Length, z = (a - c).Length;
            if (x > y) (x, y) = (y, x);
            if (y > z) (y, z) = (z, y);
            if (x > y) (x, y) = (y, x);
            if (z < 1e-6f || x / z < 0.03f) return 0;
            return (int)MathF.Round(x / z * 64) * 128 + (int)MathF.Round(y / z * 64) + 1;
        }

        static Tri Make(Vector3 a, Vector3 b, Vector3 c) =>
            new(a, b, c, (a + b + c) / 3, Vector3.Cross(b - a, c - a).Length / 2, KeyOf(a, b, c));

        static Room? RoomOf(string name)
        {
            if (_rooms.TryGetValue(name, out Room? room)) return room;
            room = null;
            MapElements.Piece? piece = MapElements.Get(name, null);
            if (piece != null)
            {
                room = new Room { Name = name };
                foreach (GeometryBaker.Batch b in piece.Batches)
                {
                    if (b.Additive) continue;
                    int stride = b.Stride;
                    for (int v = 0; v + 3 * stride <= b.Verts.Count; v += 3 * stride)
                    {
                        Vector3 P(int k) => new(b.Verts[v + k * stride], b.Verts[v + k * stride + 1], b.Verts[v + k * stride + 2]);
                        Tri t = Make(P(0), P(1), P(2));
                        if (t.Key != 0) room.Tris.Add(t);
                    }
                }
                Vector3 size = piece.Max - piece.Min;
                room.Cell = MathF.Max(0.05f, MathF.Max(size.X, MathF.Max(size.Y, size.Z)) / 256);
                room.Plane = new int[room.Tris.Count];
                room.Stamp = new int[room.Tris.Count];
                for (int i = 0; i < room.Tris.Count; i++)
                {
                    Tri t = room.Tris[i];
                    room.Area += t.Area;
                    room.Plane[i] = PlaneOf(t, room.Cell);
                    if (!room.ByKey.TryGetValue(t.Key, out List<int>? list)) room.ByKey[t.Key] = list = new List<int>();
                    list.Add(i);
                    var c = CellOf(t.Mid, room.Cell);
                    if (!room.Cells.TryGetValue(c, out List<int>? cell)) room.Cells[c] = cell = new List<int>();
                    cell.Add(i);
                }
                if (room.Tris.Count < MinTriangles) room = null;
            }
            _rooms[name] = room;
            return room;
        }

        // a triangle's plane: its facing (either side) in 20ths and its distance from the origin in 4 cells
        static int PlaneOf(in Tri t, float cell)
        {
            Vector3 n = Vector3.Cross(t.B - t.A, t.C - t.A);
            if (n.LengthSquared < 1e-20f) return 0;
            n.Normalize();
            if (n.X < -1e-4f || (MathF.Abs(n.X) <= 1e-4f && (n.Y < -1e-4f || (MathF.Abs(n.Y) <= 1e-4f && n.Z < 0)))) n = -n;
            return HashCode.Combine((int)MathF.Round(n.X * 20), (int)MathF.Round(n.Y * 20), (int)MathF.Round(n.Z * 20),
                (int)MathF.Round(Vector3.Dot(n, t.Mid) / (cell * 4)));
        }

        static (int, int, int) CellOf(Vector3 p, float cell) => ((int)MathF.Floor(p.X / cell), (int)MathF.Floor(p.Y / cell), (int)MathF.Floor(p.Z / cell));

        // the corners in a fixed order (across from the shortest edge, the middle one, the longest) and the frame they make
        static (Vector3 O, Matrix3 Frame, float Long) FrameOf(in Tri t, bool flip)
        {
            Vector3[] p = { t.A, t.B, t.C };
            // the corner across each edge: edge (1,2) is across 0
            float[] across = { (p[2] - p[1]).Length, (p[0] - p[2]).Length, (p[1] - p[0]).Length };
            int[] order = { 0, 1, 2 };
            Array.Sort(across.ToArray(), order);
            Vector3 o = p[order[0]], x = p[order[2]] - o;   // from the corner across the shortest edge to the one across the longest
            float len = x.Length;
            x /= len;
            Vector3 n = Vector3.Cross(p[order[1]] - o, p[order[2]] - o).Normalized();
            if (flip) n = -n;
            Vector3 y = Vector3.Cross(n, x);
            return (o, new Matrix3(x, y, n), len);
        }

        // the room's best placement of the import: anchors come from every piece, each placement is scored on the whole import
        static Found Best(Import imp, Room room, bool stop)
        {
            var best = new Found(room.Name, "", 0, 0, 0, 1, 0, 0);
            var seen = new HashSet<(int, int, int, int, int, int, int, int, int)>();
            Vector3 ext = new(17.3f * room.Cell, 0, 0), ext2 = new(0, 0, 23.9f * room.Cell);
            foreach (var pc in imp.Pieces)
            {
                // anchors: the piece's biggest triangles whose key the room holds only a few times (a small piece gives two)
                int want = pc.Count >= MinTriangles ? 12 : 2;
                var anchors = Enumerable.Range(pc.Start, pc.Count).Select(i => imp.Tris[i])
                    .Where(t => room.ByKey.TryGetValue(t.Key, out List<int>? l) && l.Count <= 12)
                    .OrderByDescending(t => t.Area).Take(want).ToList();
                if (anchors.Count == 0) continue;
                // the piece's own triangles for the quick look (the biggest carry the most area)
                var sample = Enumerable.Range(pc.Start, pc.Count).Select(i => imp.Tris[i]).OrderByDescending(t => t.Area).Take(400).ToList();
                foreach (Tri a in anchors)
                {
                    (Vector3 ao, Matrix3 af, float al) = FrameOf(a, false);
                    foreach (int bi in room.ByKey[a.Key])
                    {
                        Tri b = room.Tris[bi];
                        foreach (bool flip in new[] { false, true })
                        {
                            (Vector3 bo, Matrix3 bf, float bl) = FrameOf(b, flip);
                            float s = bl / al;
                            // a point's coordinates in the import triangle's frame, laid out along the room triangle's frame
                            Vector3 Place(Vector3 p) => bo + Rotate(bf, af, p - ao) * s;
                            // the same placement from another anchor pair is scored once
                            var k0 = CellOf(Place(imp.Mid), room.Cell);
                            var k1 = CellOf(Place(imp.Mid + ext / s), room.Cell);
                            var k2 = CellOf(Place(imp.Mid + ext2 / s), room.Cell);
                            if (!seen.Add((k0.Item1, k0.Item2, k0.Item3, k1.Item1, k1.Item2, k1.Item3, k2.Item1, k2.Item2, k2.Item3))) continue;
                            // quick look on the piece: most of it lands, or what lands is already a real share of the room
                            float land = Quick(sample, room, Place, s);
                            if (land < 0.4f && land * pc.Area * s * s < RefuseCover * 0.5f * room.Area) continue;
                            // a spread sample of the whole import, then all of it
                            int step = Math.Max(1, imp.Tris.Count / 800);
                            if (step > 1 && Full(imp, room, Place, s, step, pc.Name).Cover < RefuseCover * 0.5f) continue;
                            Found f = Full(imp, room, Place, s, 1, pc.Name);
                            if (f.Rank > best.Rank) best = f;
                            if (stop && best.Refuses) return best;
                        }
                    }
                }
            }
            return best;
        }

        // p (in the import's frame axes, rows of af) carried into the room's frame (rows of bf)
        static Vector3 Rotate(Matrix3 bf, Matrix3 af, Vector3 p)
        {
            float u = Vector3.Dot(af.Row0, p), v = Vector3.Dot(af.Row1, p), w = Vector3.Dot(af.Row2, p);
            return bf.Row0 * u + bf.Row1 * v + bf.Row2 * w;
        }

        // the room triangle a placed import triangle lands on: same key and area, centre within reach (one not yet hit by
        // this placement if there is one); -1 when none
        static int Land(Room room, in Tri t, Vector3 m, float scale, float reach)
        {
            var c = CellOf(m, room.Cell);
            int any = -1;
            for (int z = c.Item3 - 1; z <= c.Item3 + 1; z++)
            for (int y = c.Item2 - 1; y <= c.Item2 + 1; y++)
            for (int x = c.Item1 - 1; x <= c.Item1 + 1; x++)
            {
                if (!room.Cells.TryGetValue((x, y, z), out List<int>? list)) continue;
                foreach (int j in list)
                {
                    Tri r = room.Tris[j];
                    if (r.Key != t.Key || (r.Mid - m).Length > reach || MathF.Abs(r.Area - t.Area * scale * scale) > 0.05f * r.Area) continue;
                    if (room.Stamp[j] != room.Now) return j;
                    any = j;
                }
            }
            return any;
        }

        // the share of a piece's sampled area that lands (60 of its biggest triangles)
        static float Quick(List<Tri> tris, Room room, Func<Vector3, Vector3> place, float scale)
        {
            float reach = MathF.Max(room.Cell * 0.5f, 1e-3f);
            float landed = 0, tried = 0;
            room.Now++;
            int step = Math.Max(1, tris.Count / 60);
            for (int i = 0; i < tris.Count; i += step)
            {
                Tri t = tris[i];
                tried += t.Area;
                if (Land(room, t, place(t.Mid), scale, reach) >= 0) landed += t.Area;
            }
            return tried > 0 ? landed / tried : 0;
        }

        // every step-th triangle of the whole import laid on the room: how much of the room it reproduces (scaled up by
        // step when sampling) and how flat that part is
        static Found Full(Import imp, Room room, Func<Vector3, Vector3> place, float scale, int step, string piece)
        {
            float reach = MathF.Max(room.Cell * 0.5f, 1e-3f);
            room.Now++;
            float landed = 0, tried = 0, hitArea = 0;
            int hits = 0;
            var planes = new Dictionary<int, float>();
            for (int i = 0; i < imp.Tris.Count; i += step)
            {
                Tri t = imp.Tris[i];
                tried += t.Area;
                int j = Land(room, t, place(t.Mid), scale, reach);
                if (j < 0) continue;
                landed += t.Area;
                if (room.Stamp[j] == room.Now) continue;
                room.Stamp[j] = room.Now;
                hits++;
                float ra = room.Tris[j].Area;
                hitArea += ra;
                planes[room.Plane[j]] = planes.GetValueOrDefault(room.Plane[j]) + ra;
            }
            float areaCover = MathF.Min(1, hitArea * step / room.Area);
            float countCover = MathF.Min(1, (float)hits * step / room.Tris.Count);
            float flat = hitArea > 0 ? planes.Values.Max() / hitArea : 1;
            return new Found(room.Name, piece, MathF.Max(areaCover, countCover), areaCover, countCover, flat, hits * step, tried > 0 ? landed / tried : 0);
        }
    }
}
