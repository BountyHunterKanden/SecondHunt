using System;
using System.Collections.Generic;
using System.Linq;
using MphRead.Formats.Collision;
using OpenTK.Mathematics;

namespace MphRecomp.Arenas.Editor
{
    // MAP MAKER E8 room portals: the map split into room parts the game culls like a vanilla room's (RoomEntity draws the
    // camera's part and the parts it can see through portals). Portals come from the map's "Room portal" volumes and, when
    // the map lets it, from doorways found in the blocks. A voxel grid over the map, walled by the opaque solid faces, is
    // flood filled; a portal counts only where it seals: its two sides must be different regions with every portal kept
    // shut, both open space (more face area looks into the region than out of it, Grid.AirVote; a face pressed back to
    // back against another solid's doesn't look in, BackToBack). Leaking ones are dropped (with a note), so a wrong portal can only cost
    // culling, never draw a room black.
    // Parts are the regions beside kept portals; every other region (the outside, closed-off voids) joins the biggest part,
    // which is part 0 "rmMain" (the name the campaign and reload paths look for).
    public static class RoomParts
    {
        public const int MaxParts = 32;          // RoomEntity._roomPartMax
        const long MaxCells = 24_000_000;
        const float MaxDoorArea = 48;            // an auto doorway: at most this many square units...
        const float MinDoorArea = 1;             // ...and at least this
        const float MouthDepth = 2, MouthRatio = 3;

        public static string PartName(int part) => part == 0 ? ArenaModelWriter.RoomNode : $"rmPart{part}";

        public sealed class Result
        {
            public int Count = 1;
            public readonly List<Portal> Portals = new();
            public readonly List<string> Notes = new();
            internal Grid? G;
            internal int[]? RegionPart;
            public int Placed, Auto;

            // the part a point is in (an entity's NodeName); part 0 when it isn't in any
            public int PartAt(Vector3 p)
            {
                if (G == null || RegionPart == null) return 0;
                int r = G.RegionNear(p, 3);
                return r >= 0 ? RegionPart[r] : 0;
            }
        }

        // a portal before it's kept: the rectangle (center, normal, two half-extent axes) and where it came from
        internal readonly record struct Rect(Vector3 Center, Vector3 Normal, Vector3 Up, float HalfUp, Vector3 Right, float HalfRight, bool Placed);

        internal sealed class Grid
        {
            public readonly Vector3 Origin;
            public readonly float H;
            public readonly int NX, NY, NZ;
            public readonly byte[] Wall;     // 1 = a solid opaque face passes through the cell
            public int[] Label = Array.Empty<int>();   // region per cell, -1 = wall or a shut portal
            public int Regions;
            public List<int> RegionSize = new();
            // the cells just in front of and just behind the walls' faces, sampled over each face, with the face area each
            // sample stands for: a region is open space (a room, the outside) when more face area looks into it than out of
            // it, else it's the inside of a solid (AirVote)
            public readonly List<int> Fronts = new(), Backs = new();
            public readonly List<float> FrontArea = new(), BackArea = new();
            public bool[] Air = Array.Empty<bool>();

            public Grid(Vector3 origin, float h, int nx, int ny, int nz)
            {
                Origin = origin; H = h; NX = nx; NY = ny; NZ = nz;
                Wall = new byte[(long)nx * ny * nz];
            }

            public int Index(int x, int y, int z) => (z * NY + y) * NX + x;
            public bool In(int x, int y, int z) => x >= 0 && y >= 0 && z >= 0 && x < NX && y < NY && z < NZ;
            public Vector3 Center(int x, int y, int z) => Origin + new Vector3(x + 0.5f, y + 0.5f, z + 0.5f) * H;
            public Vector3i CellOf(Vector3 p)
            {
                Vector3 c = (p - Origin) / H;
                return new Vector3i((int)MathF.Floor(c.X), (int)MathF.Floor(c.Y), (int)MathF.Floor(c.Z));
            }

            public int LabelAt(Vector3 p)
            {
                Vector3i c = CellOf(p);
                return In(c.X, c.Y, c.Z) ? Label[Index(c.X, c.Y, c.Z)] : -1;
            }

            // the region at p, else the nearest labelled cell within r cells
            public int RegionNear(Vector3 p, int r)
            {
                Vector3i c = CellOf(p);
                for (int d = 0; d <= r; d++)
                {
                    for (int z = c.Z - d; z <= c.Z + d; z++)
                    for (int y = c.Y - d; y <= c.Y + d; y++)
                    for (int x = c.X - d; x <= c.X + d; x++)
                    {
                        if (Math.Max(Math.Abs(x - c.X), Math.Max(Math.Abs(y - c.Y), Math.Abs(z - c.Z))) != d || !In(x, y, z)) continue;
                        int l = Label[Index(x, y, z)];
                        if (l >= 0) return l;
                    }
                }
                return -1;
            }

            // every cell the triangle's box overlaps (conservatively: the cell box meets the plane and the cell is near the
            // triangle), so a closed surface always seals the flood fill
            public void Raster(Vector3 a, Vector3 b, Vector3 c, byte[] into, byte value, List<int>? cells = null)
            {
                Vector3 n = Vector3.Cross(b - a, c - a);
                float len = n.Length;
                if (len < 1e-9f) return;
                n /= len;
                float reach = H * 0.5f * (MathF.Abs(n.X) + MathF.Abs(n.Y) + MathF.Abs(n.Z)) + 1e-4f;
                float near = H * 0.87f;
                Vector3 lo = Vector3.ComponentMin(a, Vector3.ComponentMin(b, c)) - new Vector3(H), hi = Vector3.ComponentMax(a, Vector3.ComponentMax(b, c)) + new Vector3(H);
                Vector3i l = CellOf(lo), u = CellOf(hi);
                l = Vector3i.ComponentMax(l, Vector3i.Zero);
                u = Vector3i.ComponentMin(u, new Vector3i(NX - 1, NY - 1, NZ - 1));
                for (int z = l.Z; z <= u.Z; z++)
                for (int y = l.Y; y <= u.Y; y++)
                for (int x = l.X; x <= u.X; x++)
                {
                    Vector3 p = Center(x, y, z);
                    float d = Vector3.Dot(n, p - a);
                    if (MathF.Abs(d) > reach) continue;
                    if (DistToTri(p - n * d, a, b, c, n) > near) continue;
                    int i = Index(x, y, z);
                    if (into[i] == 0 && cells != null) cells.Add(i);
                    into[i] = value;
                }
            }

            // 6-connected regions over the cells free of walls and of the shut portals' cells
            public void Flood(byte[] shut)
            {
                if (Label.Length != Wall.Length) Label = new int[Wall.Length];
                for (int i = 0; i < Label.Length; i++) Label[i] = Wall[i] != 0 || shut[i] != 0 ? -1 : -2;
                Regions = 0;
                RegionSize = new List<int>();
                var stack = new Stack<int>();
                int plane = NX * NY;
                for (int s = 0; s < Label.Length; s++)
                {
                    if (Label[s] != -2) continue;
                    int region = Regions++, size = 0;
                    Label[s] = region;
                    stack.Push(s);
                    while (stack.Count > 0)
                    {
                        int i = stack.Pop();
                        size++;
                        int x = i % NX, y = i / NX % NY, z = i / plane;
                        void Try(int j) { if (Label[j] == -2) { Label[j] = region; stack.Push(j); } }
                        if (x > 0) Try(i - 1);
                        if (x < NX - 1) Try(i + 1);
                        if (y > 0) Try(i - NX);
                        if (y < NY - 1) Try(i + NX);
                        if (z > 0) Try(i - plane);
                        if (z < NZ - 1) Try(i + plane);
                    }
                    RegionSize.Add(size);
                }
                Air = AirVote();
            }

            // open space by the faces' own sides. A face drawn whole although a neighbour covers part of it (BlockMesher
            // draws a big block's face whole unless it is covered all over) has its covered part's front inside that
            // neighbour: one front point per face (as before 11-26) then made a solid's inside open air, and the floor slab
            // of the owner's map.shproj got 7 auto portals through it. A solid's inside is walled by its own faces looking
            // out, so their backs outweigh any such patch; a room's walls all look in. The grid's corner, in the margin
            // round the map, is the outside: always open
            bool[] AirVote()
            {
                var into = new double[Regions];
                var outOf = new double[Regions];
                for (int k = 0; k < Fronts.Count; k++) { int l = Label[Fronts[k]]; if (l >= 0) into[l] += FrontArea[k]; }
                for (int k = 0; k < Backs.Count; k++) { int l = Label[Backs[k]]; if (l >= 0) outOf[l] += BackArea[k]; }
                var air = new bool[Regions];
                for (int r = 0; r < Regions; r++) air[r] = into[r] > outOf[r];
                if (Label.Length > 0 && Label[0] >= 0) air[Label[0]] = true;
                return air;
            }

            // a face's samples: points spread over the triangle about every two cells, each standing for its share of the
            // area; front (skipped for a face pressed back to back: it would be inside the other solid) and back cells
            public void AddSides(Vector3 a, Vector3 b, Vector3 c, bool front)
            {
                Vector3 n = Vector3.Cross(b - a, c - a);
                float area = n.Length / 2;
                if (area < 1e-9f) return;
                n = n.Normalized();
                float edge = MathF.Max((b - a).Length, MathF.Max((c - b).Length, (a - c).Length));
                int steps = Math.Clamp((int)MathF.Ceiling(edge / (H * 2)), 1, 256);
                float share = area / (steps * steps);
                Vector3 du = (b - a) / steps, dv = (c - a) / steps, off = n * H * 1.5f;
                void Sample(Vector3 p)
                {
                    Vector3i f = CellOf(p + off), k = CellOf(p - off);
                    if (front && In(f.X, f.Y, f.Z)) { Fronts.Add(Index(f.X, f.Y, f.Z)); FrontArea.Add(share); }
                    if (In(k.X, k.Y, k.Z)) { Backs.Add(Index(k.X, k.Y, k.Z)); BackArea.Add(share); }
                }
                // the middles of the steps x steps small triangles the face divides into (upright ones, then upside-down)
                for (int i = 0; i < steps; i++)
                {
                    for (int j = 0; i + j < steps; j++)
                    {
                        Sample(a + du * (i + 1 / 3f) + dv * (j + 1 / 3f));
                        if (i + j < steps - 1) Sample(a + du * (i + 2 / 3f) + dv * (j + 2 / 3f));
                    }
                }
            }
        }

        static float DistToTri(Vector3 p, Vector3 a, Vector3 b, Vector3 c, Vector3 n)
        {
            // inside when p is on the inner side of all three edges
            bool inside = Vector3.Dot(Vector3.Cross(b - a, p - a), n) >= 0 && Vector3.Dot(Vector3.Cross(c - b, p - b), n) >= 0
                && Vector3.Dot(Vector3.Cross(a - c, p - c), n) >= 0;
            if (inside) return 0;
            return MathF.Min(SegDist(p, a, b), MathF.Min(SegDist(p, b, c), SegDist(p, c, a)));
        }

        static float SegDist(Vector3 p, Vector3 a, Vector3 b)
        {
            Vector3 ab = b - a;
            float t = Math.Clamp(Vector3.Dot(p - a, ab) / MathF.Max(ab.LengthSquared, 1e-12f), 0, 1);
            return (a + ab * t - p).Length;
        }

        static (Vector3 A, Vector3 B, Vector3 C, Vector3 D) Corners(Rect r) =>
            (r.Center - r.Right * r.HalfRight - r.Up * r.HalfUp, r.Center - r.Right * r.HalfRight + r.Up * r.HalfUp,
             r.Center + r.Right * r.HalfRight + r.Up * r.HalfUp, r.Center + r.Right * r.HalfRight - r.Up * r.HalfUp);

        // a placed volume's portal: the box's middle plane across its thinnest side, spanning the box
        static Rect FromBox(Vector3 min, Vector3 max)
        {
            Vector3 size = max - min, mid = (min + max) / 2;
            int axis = size.X <= size.Y && size.X <= size.Z ? 0 : size.Z <= size.Y ? 2 : 1;
            Vector3 n = axis == 0 ? Vector3.UnitX : axis == 2 ? Vector3.UnitZ : Vector3.UnitY;
            Vector3 up = axis == 1 ? Vector3.UnitZ : Vector3.UnitY;
            float halfUp = (axis == 1 ? size.Z : size.Y) / 2;
            Vector3 right = Vector3.Cross(n, up);
            float halfRight = MathF.Abs(Vector3.Dot(size, right)) / 2;
            return new Rect(mid, n, up, halfUp, right, halfRight, true);
        }

        // blockers: the opaque solid faces (they stop the flood); placed: the room portal volumes' boxes; corners: the
        // drawn triangles (3 corners each), split here where they cross a kept portal so each piece draws with its part.
        // Returns null when the map stays one part (no portal sealed).
        public static Result? Build(IReadOnlyList<(Vector3 A, Vector3 B, Vector3 C)> blockers, IReadOnlyList<(Vector3 Min, Vector3 Max)> placed,
            bool auto, Vector3 min, Vector3 max, List<ArenaModelWriter.Corner> corners, out List<int>? triParts)
        {
            triParts = null;
            var result = new Result();
            if (placed.Count == 0 && !auto) return null;
            // the grid: cell edges on the 0.25 block grid, a margin round the map so the outside is one region
            float h = 0.25f;
            Vector3 lo = new Vector3(MathF.Floor(min.X) - 2, MathF.Floor(min.Y) - 2, MathF.Floor(min.Z) - 2);
            Vector3 hi = new Vector3(MathF.Ceiling(max.X) + 2, MathF.Ceiling(max.Y) + 2, MathF.Ceiling(max.Z) + 2);
            foreach ((Vector3 bmin, Vector3 bmax) in placed)
            {
                lo = Vector3.ComponentMin(lo, bmin - new Vector3(2));
                hi = Vector3.ComponentMax(hi, bmax + new Vector3(2));
            }
            int nx, ny, nz;
            while (true)
            {
                nx = (int)MathF.Ceiling((hi.X - lo.X) / h); ny = (int)MathF.Ceiling((hi.Y - lo.Y) / h); nz = (int)MathF.Ceiling((hi.Z - lo.Z) / h);
                if ((long)nx * ny * nz <= MaxCells) break;
                h *= 2;
            }
            var g = new Grid(lo, h, nx, ny, nz);
            bool[] backed = BackToBack(blockers);
            for (int i = 0; i < blockers.Count; i++)
            {
                (Vector3 a, Vector3 b, Vector3 c) = blockers[i];
                g.Raster(a, b, c, g.Wall, 1);
                g.AddSides(a, b, c, !backed[i]);
            }

            var rects = new List<Rect>();
            foreach ((Vector3 bmin, Vector3 bmax) in placed) rects.Add(FromBox(bmin, bmax));
            if (auto)
            {
                // one flood with nothing shut first, so the doorway search only looks at open air (not the sealed
                // hollows inside thick walls, whose slices look just like doorways)
                g.Flood(new byte[g.Wall.Length]);
                rects.AddRange(FindDoorways(g, placed));
            }

            // each candidate's cells, rastered once
            var shut = new byte[g.Wall.Length];
            var cellsOf = new List<List<int>>();
            foreach (Rect r in rects)
            {
                var cells = new List<int>();
                (Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3) = Corners(r);
                RasterInto(g, p0, p1, p2, cells);
                RasterInto(g, p0, p2, p3, cells);
                cellsOf.Add(cells.Distinct().ToList());
            }
            var keep = Enumerable.Range(0, rects.Count).ToList();
            var dropped = new HashSet<int>();
            for (int pass = 0; pass < 64 && keep.Count > 0; pass++)
            {
                Array.Clear(shut);
                foreach (int k in keep) foreach (int i in cellsOf[k]) shut[i] = 1;
                g.Flood(shut);
                var bad = keep.Where(k => !Seals(g, rects[k])).ToList();
                if (bad.Count == 0)
                {
                    // too many parts: the auto ones go first, then the last placed
                    int parts = PartsOf(g, rects, keep).Count;
                    if (parts <= MaxParts) break;
                    int drop = keep.LastOrDefault(k => !rects[k].Placed, keep[^1]);
                    keep.Remove(drop);
                    result.Notes.Add($"more than {MaxParts} room parts: a portal at {Fmt(rects[drop].Center)} was left out");
                    continue;
                }
                // drop the leaking ones (one auto one at a time would be slower and finds the same set)
                foreach (int k in bad)
                {
                    keep.Remove(k);
                    dropped.Add(k);
                }
            }
            foreach (int k in dropped.Where(k => rects[k].Placed))
                result.Notes.Add($"the room portal at {Fmt(rects[k].Center)} doesn't seal (the rooms join round it), so it was left out");
            if (keep.Count == 0)
            {
                if (placed.Count > 0) result.Notes.Add("no room portal sealed: the map is one room part");
                return Finish(result, null);
            }
            Array.Clear(shut);
            foreach (int k in keep) foreach (int i in cellsOf[k]) shut[i] = 1;
            g.Flood(shut);
            Dictionary<int, int> regionPart = PartsOf(g, rects, keep);
            result.Count = regionPart.Values.Distinct().Count();
            result.RegionPart = new int[g.Regions];
            for (int r = 0; r < g.Regions; r++) result.RegionPart[r] = regionPart.TryGetValue(r, out int p) ? p : 0;
            result.G = g;

            // the kept portals, as the game reads them (DoorEntity.SetUpPort's layout: points round the normal, inward
            // side planes; the normal points into NodeName1's part)
            var kept = new List<Rect>();
            foreach (int k in keep)
            {
                Rect r = rects[k];
                int pa = result.RegionPart[g.LabelAt(r.Center + r.Normal * h * 2)], pb = result.RegionPart[g.LabelAt(r.Center - r.Normal * h * 2)];
                if (pa == pb) continue;
                kept.Add(r);
                if (r.Placed) result.Placed++; else result.Auto++;
                result.Portals.Add(MakePortal(r, PartName(pa), PartName(pb)));
            }

            // split the drawn faces at the portals they cross, then give each piece the part its front is in
            SplitAtPortals(corners, kept);
            triParts = new List<int>(corners.Count / 3);
            for (int t = 0; t < corners.Count / 3; t++)
            {
                Vector3 a = corners[t * 3].Position, b = corners[t * 3 + 1].Position, c = corners[t * 3 + 2].Position;
                Vector3 n = Vector3.Cross(b - a, c - a);
                n = n.LengthSquared > 1e-12f ? n.Normalized() : Vector3.UnitY;
                Vector3 mid = (a + b + c) / 3;
                int part = -1;
                int l0 = g.LabelAt(mid + n * h * 1.5f);
                if (l0 >= 0) part = result.RegionPart[l0];
                else part = FrontPart(g, result.RegionPart, a, b, c, n);
                if (part < 0)
                {
                    foreach (float s in new[] { 3f, 5, -1.5f, -3 })
                    {
                        int l = g.LabelAt(mid + n * h * s);
                        if (l >= 0) { part = result.RegionPart[l]; break; }
                    }
                }
                if (part < 0)
                {
                    int l = g.RegionNear(mid + n * h * 1.5f, 3);
                    part = l >= 0 ? result.RegionPart[l] : 0;
                }
                triParts.Add(part);
            }
            return result;
        }

        // the faces pressed back to back against another solid's face (a sliced solid's two pieces on their cut, a shape or
        // free solid standing on the floor or against a wall): the cell in front of one is inside the other solid, so it
        // must not mark that solid's inside as open space. B1 (owner 11-26): a sliced ramp's cut faces did, the back
        // piece's inside was taken for a doorway, and PLAY drew black once the player walked across that portal
        static bool[] BackToBack(IReadOnlyList<(Vector3 A, Vector3 B, Vector3 C)> blockers)
        {
            const float Touch = 0.01f;
            var backed = new bool[blockers.Count];
            var norms = new Vector3[blockers.Count];
            var byPlane = new Dictionary<(int, int, int, int), List<int>>();
            static (int, int, int, int) Key(Vector3 n, float d, int shift) =>
                ((int)MathF.Round(n.X * 1000), (int)MathF.Round(n.Y * 1000), (int)MathF.Round(n.Z * 1000), (int)MathF.Round(d / Touch) + shift);
            for (int i = 0; i < blockers.Count; i++)
            {
                (Vector3 a, Vector3 b, Vector3 c) = blockers[i];
                Vector3 n = Vector3.Cross(b - a, c - a);
                if (n.LengthSquared < 1e-12f) continue;
                norms[i] = n = n.Normalized();
                var key = Key(n, Vector3.Dot(n, a), 0);
                if (!byPlane.TryGetValue(key, out List<int>? list)) byPlane[key] = list = new List<int>();
                list.Add(i);
            }
            for (int i = 0; i < blockers.Count; i++)
            {
                Vector3 n = norms[i];
                if (n == Vector3.Zero) continue;
                (Vector3 a, Vector3 b, Vector3 c) = blockers[i];
                Vector3 mid = (a + b + c) / 3;
                for (int shift = -1; shift <= 1 && !backed[i]; shift++)
                {
                    if (!byPlane.TryGetValue(Key(-n, Vector3.Dot(-n, mid), shift), out List<int>? list)) continue;
                    foreach (int j in list)
                    {
                        Vector3 m = norms[j];
                        if (Vector3.Dot(m, n) > -0.999f) continue;
                        (Vector3 ja, Vector3 jb, Vector3 jc) = blockers[j];
                        if (MathF.Abs(Vector3.Dot(m, mid - ja)) > Touch || DistToTri(mid, ja, jb, jc, m) > Touch) continue;
                        backed[i] = true;
                        break;
                    }
                }
            }
            return backed;
        }

        // one part after all: only the notes are kept, so the caller can print them
        static Result? Finish(Result r, List<int>? parts)
        {
            if (r.Portals.Count > 0 && r.Count > 1) return r;
            if (r.Notes.Count == 0) return null;
            var one = new Result();
            one.Notes.AddRange(r.Notes);
            return one;
        }

        static void RasterInto(Grid g, Vector3 a, Vector3 b, Vector3 c, List<int> cells)
        {
            Vector3 n = Vector3.Cross(b - a, c - a).Normalized();
            float reach = g.H * 0.5f * (MathF.Abs(n.X) + MathF.Abs(n.Y) + MathF.Abs(n.Z)) + 1e-4f;
            Vector3 lo = Vector3.ComponentMin(a, Vector3.ComponentMin(b, c)), hi = Vector3.ComponentMax(a, Vector3.ComponentMax(b, c));
            Vector3i l = Vector3i.ComponentMax(g.CellOf(lo - new Vector3(g.H)), Vector3i.Zero);
            Vector3i u = Vector3i.ComponentMin(g.CellOf(hi + new Vector3(g.H)), new Vector3i(g.NX - 1, g.NY - 1, g.NZ - 1));
            for (int z = l.Z; z <= u.Z; z++)
            for (int y = l.Y; y <= u.Y; y++)
            for (int x = l.X; x <= u.X; x++)
            {
                Vector3 p = g.Center(x, y, z);
                float d = Vector3.Dot(n, p - a);
                if (MathF.Abs(d) > reach) continue;
                if (DistToTri(p - n * d, a, b, c, n) > g.H * 0.87f) continue;
                cells.Add(g.Index(x, y, z));
            }
        }

        static bool Seals(Grid g, Rect r)
        {
            int a = g.LabelAt(r.Center + r.Normal * g.H * 2), b = g.LabelAt(r.Center - r.Normal * g.H * 2);
            return a >= 0 && b >= 0 && a != b && g.Air[a] && g.Air[b];
        }

        // region -> part: the regions beside kept portals are parts (the biggest is 0), the rest join part 0
        static Dictionary<int, int> PartsOf(Grid g, List<Rect> rects, List<int> keep)
        {
            var sides = new HashSet<int>();
            foreach (int k in keep)
            {
                Rect r = rects[k];
                int a = g.LabelAt(r.Center + r.Normal * g.H * 2), b = g.LabelAt(r.Center - r.Normal * g.H * 2);
                if (a >= 0) sides.Add(a);
                if (b >= 0) sides.Add(b);
            }
            var order = sides.OrderByDescending(s => g.RegionSize[s]).ToList();
            var map = new Dictionary<int, int>();
            for (int i = 0; i < order.Count; i++) map[order[i]] = i;
            return map;
        }

        static Portal MakePortal(Rect r, string node1, string node2)
        {
            (Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3) = Corners(r);
            var points = new List<Vector3> { p0, p1, p2, p3 };
            Vector3 right = r.Right, up = r.Up;
            var planes = new List<Vector4>
            {
                new Vector4(-right, Vector3.Dot(-right, p3)),
                new Vector4(-up, Vector3.Dot(-up, p2)),
                new Vector4(right, Vector3.Dot(right, p1)),
                new Vector4(up, Vector3.Dot(up, p0)),
            };
            return new Portal(node1, node2, points, planes, new Vector4(r.Normal, Vector3.Dot(r.Normal, r.Center)));
        }

        // doorways: openings in a wall, found per slice boundary across X and Z: a patch of cells free on both sides of the
        // boundary, door-sized, with much more room a couple of units out on at least one side (a doorway's mouth, not the
        // middle of a corridor or a room's own cross-section). A run of them through a wall's thickness gives one portal,
        // at the run's middle.
        static List<Rect> FindDoorways(Grid g, IReadOnlyList<(Vector3 Min, Vector3 Max)> placed)
        {
            var found = new List<Rect>();
            float h = g.H;
            int depth = Math.Max(2, (int)MathF.Round(MouthDepth / h));
            int maxCells = (int)(MaxDoorArea / (h * h)), minCells = Math.Max(4, (int)(MinDoorArea / (h * h)));
            foreach (int axis in new[] { 0, 2 })
            {
                int na = axis == 0 ? g.NX : g.NZ, nu = axis == 0 ? g.NZ : g.NX, nv = g.NY;
                bool Free(int a, int u, int v)
                {
                    if (a < 0 || a >= na) return false;
                    int x = axis == 0 ? a : u, z = axis == 0 ? u : a;
                    return g.Wall[g.Index(x, v, z)] == 0;
                }
                bool Open(int a, int u, int v)
                {
                    if (!Free(a, u, v)) return false;
                    int l = g.Label[g.Index(axis == 0 ? a : u, v, axis == 0 ? u : a)];
                    return l >= 0 && g.Air[l];
                }
                // candidates: (slice boundary, u0, u1, v0, v1)
                var cands = new List<(int S, int U0, int U1, int V0, int V1)>();
                var mask = new int[nu * nv];
                var stack = new Stack<int>();
                for (int s = 1; s < na; s++)
                {
                    for (int v = 0; v < nv; v++)
                    for (int u = 0; u < nu; u++)
                        mask[v * nu + u] = Open(s - 1, u, v) && Open(s, u, v) ? 0 : -1;
                    int comp = 0;
                    for (int start = 0; start < mask.Length; start++)
                    {
                        if (mask[start] != 0) continue;
                        comp++;
                        int count = 0, u0 = int.MaxValue, u1 = -1, v0 = int.MaxValue, v1 = -1;
                        bool edge = false;
                        mask[start] = comp;
                        stack.Push(start);
                        while (stack.Count > 0)
                        {
                            int i = stack.Pop();
                            int u = i % nu, v = i / nu;
                            count++;
                            u0 = Math.Min(u0, u); u1 = Math.Max(u1, u); v0 = Math.Min(v0, v); v1 = Math.Max(v1, v);
                            if (u == 0 || v == 0 || u == nu - 1 || v == nv - 1) edge = true;
                            void Try(int j) { if (mask[j] == 0) { mask[j] = comp; stack.Push(j); } }
                            if (u > 0) Try(i - 1);
                            if (u < nu - 1) Try(i + 1);
                            if (v > 0) Try(i - nu);
                            if (v < nv - 1) Try(i + nu);
                        }
                        if (edge || count > maxCells || count < minCells) continue;
                        if (u1 - u0 < 2 || v1 - v0 < 3) continue;
                        // the mouth: free cells round the patch a little way out, on each side
                        int Around(int a)
                        {
                            int n = 0;
                            for (int v = Math.Max(0, v0 - depth); v <= Math.Min(nv - 1, v1 + depth); v++)
                            for (int u = Math.Max(0, u0 - depth); u <= Math.Min(nu - 1, u1 + depth); u++)
                                if (Free(a, u, v)) n++;
                            return n;
                        }
                        if (Around(s - 1 - depth) < count * MouthRatio && Around(s + depth) < count * MouthRatio) continue;
                        cands.Add((s, u0, u1, v0, v1));
                    }
                }
                // runs: candidates on neighbouring boundaries whose patches overlap; one portal at each run's middle, over
                // the run's widest patch (and two cells into the jambs, so no sliver of the opening is outside it)
                var used = new bool[cands.Count];
                for (int i = 0; i < cands.Count; i++)
                {
                    if (used[i]) continue;
                    var run = new List<int> { i };
                    used[i] = true;
                    for (int grow = 0; grow < run.Count; grow++)
                    {
                        var c = cands[run[grow]];
                        for (int j = 0; j < cands.Count; j++)
                        {
                            if (used[j]) continue;
                            var d = cands[j];
                            if (Math.Abs(d.S - c.S) != 1 || d.U0 > c.U1 || d.U1 < c.U0 || d.V0 > c.V1 || d.V1 < c.V0) continue;
                            used[j] = true;
                            run.Add(j);
                        }
                    }
                    int sMin = run.Min(k => cands[k].S), sMax = run.Max(k => cands[k].S);
                    int su0 = run.Min(k => cands[k].U0) - 2, su1 = run.Max(k => cands[k].U1) + 2;
                    int sv0 = run.Min(k => cands[k].V0) - 2, sv1 = run.Max(k => cands[k].V1) + 2;
                    float sMid = (sMin + sMax) / 2f;
                    float aPos = (axis == 0 ? g.Origin.X : g.Origin.Z) + MathF.Round(sMid) * h;
                    float uMin = (axis == 0 ? g.Origin.Z : g.Origin.X) + su0 * h, uMax = (axis == 0 ? g.Origin.Z : g.Origin.X) + (su1 + 1) * h;
                    float vMin = g.Origin.Y + sv0 * h, vMax = g.Origin.Y + (sv1 + 1) * h;
                    Vector3 n = axis == 0 ? Vector3.UnitX : Vector3.UnitZ;
                    Vector3 center = axis == 0 ? new Vector3(aPos, (vMin + vMax) / 2, (uMin + uMax) / 2) : new Vector3((uMin + uMax) / 2, (vMin + vMax) / 2, aPos);
                    if ((uMax - uMin) * (vMax - vMin) > MaxDoorArea * 2) continue;   // a run that grew into a whole room
                    // a placed portal there already: it wins
                    if (placed.Any(b => center.X >= b.Min.X - 1 && center.X <= b.Max.X + 1 && center.Y >= b.Min.Y - 1 && center.Y <= b.Max.Y + 1
                        && center.Z >= b.Min.Z - 1 && center.Z <= b.Max.Z + 1)) continue;
                    Vector3 right = Vector3.Cross(n, Vector3.UnitY);
                    found.Add(new Rect(center, n, Vector3.UnitY, (vMax - vMin) / 2, right, (uMax - uMin) / 2, false));
                }
            }
            return found;
        }

        // the drawn triangles crossing a kept portal's plane near its rectangle, cut along the plane (corner colours and
        // texture coordinates carried), so no face is drawn only with the room on its other side
        static void SplitAtPortals(List<ArenaModelWriter.Corner> corners, List<Rect> portals)
        {
            const float Eps = 1e-4f;
            foreach (Rect r in portals)
            {
                float w = Vector3.Dot(r.Normal, r.Center);
                (Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3) = Corners(r);
                Vector3 bmin = Vector3.ComponentMin(Vector3.ComponentMin(p0, p1), Vector3.ComponentMin(p2, p3)) - new Vector3(1);
                Vector3 bmax = Vector3.ComponentMax(Vector3.ComponentMax(p0, p1), Vector3.ComponentMax(p2, p3)) + new Vector3(1);
                int count = corners.Count / 3;
                var output = new List<ArenaModelWriter.Corner>(corners.Count + 64);
                for (int t = 0; t < count; t++)
                {
                    ArenaModelWriter.Corner a = corners[t * 3], b = corners[t * 3 + 1], c = corners[t * 3 + 2];
                    float da = Vector3.Dot(r.Normal, a.Position) - w, db = Vector3.Dot(r.Normal, b.Position) - w, dc = Vector3.Dot(r.Normal, c.Position) - w;
                    bool front = da > Eps || db > Eps || dc > Eps, back = da < -Eps || db < -Eps || dc < -Eps;
                    Vector3 tmin = Vector3.ComponentMin(a.Position, Vector3.ComponentMin(b.Position, c.Position));
                    Vector3 tmax = Vector3.ComponentMax(a.Position, Vector3.ComponentMax(b.Position, c.Position));
                    if (!front || !back || tmin.X > bmax.X || tmax.X < bmin.X || tmin.Y > bmax.Y || tmax.Y < bmin.Y || tmin.Z > bmax.Z || tmax.Z < bmin.Z)
                    {
                        output.Add(a); output.Add(b); output.Add(c);
                        continue;
                    }
                    var poly = new[] { (a, da), (b, db), (c, dc) };
                    var pos = new List<ArenaModelWriter.Corner>(4);
                    var neg = new List<ArenaModelWriter.Corner>(4);
                    for (int i = 0; i < 3; i++)
                    {
                        (ArenaModelWriter.Corner p, float dp) = poly[i];
                        (ArenaModelWriter.Corner q, float dq) = poly[(i + 1) % 3];
                        if (dp >= -Eps) pos.Add(p);
                        if (dp <= Eps) neg.Add(p);
                        if ((dp < -Eps && dq > Eps) || (dp > Eps && dq < -Eps))
                        {
                            float k = dp / (dp - dq);
                            var x = new ArenaModelWriter.Corner(p.Position + (q.Position - p.Position) * k, p.Color + (q.Color - p.Color) * k,
                                p.Material, p.Uv + (q.Uv - p.Uv) * k);
                            pos.Add(x);
                            neg.Add(x);
                        }
                    }
                    Fan(pos, output);
                    Fan(neg, output);
                }
                corners.Clear();
                corners.AddRange(output);
            }

            static void Fan(List<ArenaModelWriter.Corner> poly, List<ArenaModelWriter.Corner> output)
            {
                for (int i = 1; i + 1 < poly.Count; i++)
                {
                    output.Add(poly[0]); output.Add(poly[i]); output.Add(poly[i + 1]);
                }
            }
        }

        // recomp 11-28 [ec3f69c8]: a drawn face whose cell just in front of its middle is wall (it sits on a wall's corner):
        // the part is the open air nearest the face on its front side, voted over points spread on the face. Stepping
        // further out along the normal (the old rule) could cross the wall into the room behind it: a LibreQuake house's
        // roof eave, its underside tilted toward the house, went to the house's part although only the outside sees it,
        // so a sliver of it went undrawn from outside (owner 11-28: "depending on my view parts of the room didnt draw").
        // Which node a face draws with only; regions and portals (what the game step reads) are untouched. -1: no open
        // cell in front within FrontReach cells (the old rule decides)
        const int FrontReach = 3;

        static int FrontPart(Grid g, int[] regionPart, Vector3 a, Vector3 b, Vector3 c, Vector3 n)
        {
            float edge = MathF.Max((b - a).Length, MathF.Max((c - b).Length, (a - c).Length));
            int steps = Math.Clamp((int)MathF.Ceiling(edge / (g.H * 2)), 1, 3);
            Vector3 du = (b - a) / steps, dv = (c - a) / steps;
            Span<int> votes = stackalloc int[MaxParts];
            bool any = false;
            for (int i = 0; i < steps; i++)
            {
                for (int j = 0; i + j < steps; j++)
                {
                    for (int half = 0; half < 2; half++)
                    {
                        if (half == 1 && i + j >= steps - 1) continue;
                        float o = half == 0 ? 1 / 3f : 2 / 3f;
                        int l = NearestFrontAir(g, a + du * (i + o) + dv * (j + o), n);
                        if (l < 0) continue;
                        int p = regionPart[l];
                        if (p >= 0 && p < MaxParts) { votes[p]++; any = true; }
                    }
                }
            }
            if (!any) return -1;
            int best = 0;
            for (int p = 1; p < MaxParts; p++) if (votes[p] > votes[best]) best = p;
            return best;
        }

        // the open-air region whose cell centre is nearest p on n's side, searched shell by shell out to FrontReach cells
        // (a cell in shell d + 1 is at least (d + 0.5) cells from p, so the search stops once one that near is found)
        static int NearestFrontAir(Grid g, Vector3 p, Vector3 n)
        {
            Vector3i pc = g.CellOf(p);
            int best = -1;
            float bestD = float.MaxValue;
            for (int d = 0; d <= FrontReach; d++)
            {
                for (int z = pc.Z - d; z <= pc.Z + d; z++)
                for (int y = pc.Y - d; y <= pc.Y + d; y++)
                {
                    // the shell only: whole rows on its faces, the two ends of the rows through its inside
                    int stepX = d == 0 || Math.Abs(z - pc.Z) == d || Math.Abs(y - pc.Y) == d ? 1 : 2 * d;
                    for (int x = pc.X - d; x <= pc.X + d; x += stepX)
                    {
                        if (!g.In(x, y, z)) continue;
                        int l = g.Label[g.Index(x, y, z)];
                        if (l < 0 || !g.Air[l]) continue;
                        Vector3 v = g.Center(x, y, z) - p;
                        if (Vector3.Dot(n, v) <= 0) continue;
                        float dd = v.LengthSquared;
                        if (dd < bestD) { bestD = dd; best = l; }
                    }
                }
                float reach = (d + 0.5f) * g.H;
                if (best >= 0 && bestD <= reach * reach) break;
            }
            return best;
        }

        static string Fmt(Vector3 p) => $"({p.X:0.#}, {p.Y:0.#}, {p.Z:0.#})";
    }
}
