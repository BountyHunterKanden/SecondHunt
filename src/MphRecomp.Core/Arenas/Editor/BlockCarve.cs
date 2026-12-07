using System;
using System.Collections.Generic;
using System.Linq;
using OpenTK.Mathematics;
using Cube = MphRecomp.Arenas.Editor.BlockWorld.Cube;

namespace MphRecomp.Arenas.Editor
{
    // MAP MAKER brush tools B4 "carve blocks" (docs/MAP_EDITOR.md 4c "B4 plan" + its review additions, owner GO 2026-11-28
    // [44a67de5]): a cutting free solid cuts the blocks it overlaps, exactly, keeping blocks wherever the cut allows.
    // - The area: the cutter's world box, grown per side only where needed (review addition 1): no growth where the side
    //   sits on a 0.25 step or leaves at least SolidMesher.MinThick of the cell it cuts, one step where the leftover would
    //   be thinner. A box cutter on the grid (Object snap's default) then makes no free solids at all: the blocks inside
    //   are just emptied (case 1, the same rule, not a second path).
    // - Inside the area the whole blocks are cut along the leaves' own edges (leaf boxes, not 0.25 cells: the plan stays
    //   cheap), merged into as few boxes as their paint allows (a box's cells share every face's texture, tiling, surface,
    //   grip and nudge: BlockWorld.Merge's rule), and each box is carved with B3's SolidCarve: one the cutter misses stays
    //   blocks, one inside it is emptied, the rest become the pieces. Every block outside stays a block, as it was.
    // - A bent block is never split (BlockWorld.At un-bends a split one, review addition 2): one the cutter overlaps becomes
    //   its corners' hull, whatever its size, and is carved (refused if it isn't its hull); one it misses stays a block.
    // - All or nothing: a refused box or bent block refuses the whole carve, with the reason (Plan.Why); nothing changes.
    // A turned or round cutter converts the boxes its whole bounding box meets (review addition 3): Plan.Converted says how
    // much. The converted solids cast baked shadows like the blocks they were (SolidShadows, 2026-11-28).
    public static class BlockCarve
    {
        const float U = BlockWorld.Unit;
        const double OnStep = 1e-3;   // steps: a side this close to a 0.25 step is on it

        public sealed class Plan
        {
            public string? Why;                                              // refused: why (nothing may change)
            public readonly List<(Vector3i Lo, Vector3i Hi)> Boxes = new();  // whole-block boxes carved (steps, hi exclusive)
            public readonly List<(Vector3i Min, int Size)> Bent = new();     // bent blocks made whole solids and carved
            public readonly List<MapMarker> Pieces = new();                  // the new free solids (world shape)
            public readonly List<(Vector3 A, Vector3 B)> Gone = new();       // the part that goes, outlined (the preview)
            public double Converted;     // cubic units of block taken out of the block tree (emptied or made solids)
            public double Left;          // of that, what the new free solids hold
            public int BentBiggest;      // the biggest bent block made a solid, in steps (a grid 16 slope: 64)
            public Vector3i AreaLo, AreaHi;
            public bool Any => Boxes.Count > 0 || Bent.Count > 0;
            public double Emptied => Converted - Left;
        }

        // the cutter's exact world box (its corners turned into the world; ShapeMesher.Bounds is the turned frame's box)
        public static (Vector3 Lo, Vector3 Hi) CutterBounds(MapMarker cutter)
        {
            Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
            foreach ((List<Vector3d> poly, _) in SolidMesher.Polygons(cutter.Faces!))
            {
                foreach (Vector3d p in poly)
                {
                    Vector3 w = SolidMesher.ToWorld(cutter, SolidMesher.F(p));
                    lo = Vector3.ComponentMin(lo, w);
                    hi = Vector3.ComponentMax(hi, w);
                }
            }
            return (lo, hi);
        }

        // the area, in steps (hi exclusive), and which sides grew a step for a thin leftover ([axis, 0 low / 1 high])
        public static (Vector3i Lo, Vector3i Hi, bool[,] Thin) Area(MapMarker cutter)
        {
            (Vector3 wlo, Vector3 whi) = CutterBounds(cutter);
            double mt = SolidMesher.MinThick / U;
            var thin = new bool[3, 2];
            Vector3i lo = default, hi = default;
            for (int a = 0; a < 3; a++)
            {
                double l = (wlo[a] - BlockWorld.Origin[a]) / U, h = (whi[a] - BlockWorld.Origin[a]) / U;
                // low side: the cell it cuts is floor(l) .. floor(l) + 1, the leftover l - floor(l)
                double rl = Math.Round(l);
                if (Math.Abs(l - rl) < OnStep) lo[a] = (int)rl;
                else
                {
                    int f = (int)Math.Floor(l);
                    if (l - f >= mt - 1e-4) lo[a] = f;
                    else
                    {
                        lo[a] = f - 1;
                        thin[a, 0] = true;
                    }
                }
                double rh = Math.Round(h);
                if (Math.Abs(h - rh) < OnStep) hi[a] = (int)rh;
                else
                {
                    int c = (int)Math.Ceiling(h);
                    if (c - h >= mt - 1e-4) hi[a] = c;
                    else
                    {
                        hi[a] = c + 1;
                        thin[a, 1] = true;
                    }
                }
                lo[a] = Math.Clamp(lo[a], 0, BlockWorld.Size);
                hi[a] = Math.Clamp(hi[a], 0, BlockWorld.Size);
            }
            return (lo, hi, thin);
        }

        // what carving the blocks with the cutter would do (nothing in the world changes)
        public static Plan Make(BlockWorld world, MapMarker cutter)
        {
            var plan = new Plan();
            if (cutter.Faces == null || !SolidMesher.Valid(cutter.Faces, out _)) return plan;
            (Vector3i lo, Vector3i hi, bool[,] thin) = Area(cutter);
            (Vector3 clo, Vector3 chi) = CutterBounds(cutter);
            (plan.AreaLo, plan.AreaHi) = (lo, hi);
            if (lo.X >= hi.X || lo.Y >= hi.Y || lo.Z >= hi.Z) return plan;
            List<(Cube Leaf, Vector3i Min, int Size)> leaves = world.SolidLeavesIn(lo, hi);
            if (leaves.Count == 0) return plan;
            bool anyThin = false;
            foreach (bool t in thin) anyThin |= t;

            // ---- bent blocks: whole, as their corners' hull ----
            var bentKept = new List<(Vector3i Min, int Size)>();
            foreach ((Cube leaf, Vector3i min, int size) in leaves)
            {
                if (leaf.IsFull) continue;
                MapMarker? hull = LeafSolid(leaf, min, size, out double meshVol);
                if (hull == null)
                {
                    // flat (no volume): nothing to carve, but it can't stay half inside a hole either
                    if (BoxMeets(clo, chi, min, min + new Vector3i(size))) return Refuse(plan, $"a bent block at {Where(min)} is too flat to carve: fill or empty it first");
                    bentKept.Add((min, size));
                    continue;
                }
                SolidCarve.Result r = SolidCarve.Carve(cutter, hull, out List<MapMarker> pcs, out string? why);
                if (r == SolidCarve.Result.Miss)
                {
                    bentKept.Add((min, size));
                    continue;
                }
                double hv = SolidMesher.Volume(SolidMesher.Polygons(hull.Faces!));
                if (Math.Abs(hv - meshVol) > 1e-4 + 1e-5 * Math.Abs(meshVol))
                    return Refuse(plan, $"a bent block at {Where(min)} isn't the shape of its corners (a free solid can't be that shape): reshape it or keep the cutter off it");
                if (r == SolidCarve.Result.Refused) return Refuse(plan, $"{why} in the bent block at {Where(min)}");
                plan.Bent.Add((min, size));
                plan.Pieces.AddRange(pcs);
                plan.Converted += hv;
                plan.Left += pcs.Sum(Vol);
                plan.BentBiggest = Math.Max(plan.BentBiggest, size);
                AddGone(plan, cutter, hull);
            }

            // ---- whole blocks: cut along the leaves' own edges inside the area, merged by paint ----
            var cuts = new List<int>[3];
            for (int a = 0; a < 3; a++) cuts[a] = new List<int> { lo[a], hi[a] };
            foreach ((Cube _, Vector3i min, int size) in leaves)
            {
                for (int a = 0; a < 3; a++)
                {
                    if (min[a] > lo[a] && min[a] < hi[a]) cuts[a].Add(min[a]);
                    if (min[a] + size > lo[a] && min[a] + size < hi[a]) cuts[a].Add(min[a] + size);
                }
            }
            int[][] at = new int[3][];
            for (int a = 0; a < 3; a++) at[a] = cuts[a].Distinct().OrderBy(x => x).ToArray();
            int nx = at[0].Length - 1, ny = at[1].Length - 1, nz = at[2].Length - 1;
            var grid = new int[nx * ny * nz];
            Array.Fill(grid, -1);
            int Ix(int x, int y, int z) => x + nx * (y + ny * z);
            var paints = new Dictionary<string, int>();
            var paintOf = new List<Cube>();
            foreach ((Cube leaf, Vector3i min, int size) in leaves)
            {
                if (!leaf.IsFull) continue;
                string key = PaintKey(leaf);
                if (!paints.TryGetValue(key, out int id))
                {
                    paints[key] = id = paintOf.Count;
                    paintOf.Add(leaf);
                }
                int x0 = Index(at[0], min.X), x1 = Index(at[0], min.X + size);
                int y0 = Index(at[1], min.Y), y1 = Index(at[1], min.Y + size);
                int z0 = Index(at[2], min.Z), z1 = Index(at[2], min.Z + size);
                for (int z = z0; z < z1; z++)
                    for (int y = y0; y < y1; y++)
                        for (int x = x0; x < x1; x++) grid[Ix(x, y, z)] = id;
            }
            // greedy boxes: the sides that grew a step first (a thin leftover must join the step behind it), then x, y, z
            int[] order = Enumerable.Range(0, 3).OrderBy(a => thin[a, 0] || thin[a, 1] ? 0 : 1).ThenBy(a => a).ToArray();
            int[] n = { nx, ny, nz };
            var used = new bool[grid.Length];
            var boxes = new List<(Vector3i A, Vector3i B, int Id)>();
            for (int z = 0; z < nz; z++)
            {
                for (int y = 0; y < ny; y++)
                {
                    for (int x = 0; x < nx; x++)
                    {
                        int id = grid[Ix(x, y, z)];
                        if (id < 0 || used[Ix(x, y, z)]) continue;
                        var b0 = new Vector3i(x, y, z);
                        var b1 = b0 + Vector3i.One;   // exclusive
                        foreach (int a in order)
                        {
                            while (b1[a] < n[a])
                            {
                                Vector3i s0 = b0, s1 = b1;
                                s0[a] = b1[a];
                                s1[a] = b1[a] + 1;
                                if (!All(s0, s1)) break;
                                b1[a]++;
                            }
                        }
                        for (int k = b0.Z; k < b1.Z; k++)
                            for (int j = b0.Y; j < b1.Y; j++)
                                for (int i = b0.X; i < b1.X; i++) used[Ix(i, j, k)] = true;
                        boxes.Add((new Vector3i(at[0][b0.X], at[1][b0.Y], at[2][b0.Z]), new Vector3i(at[0][b1.X], at[1][b1.Y], at[2][b1.Z]), id));

                        bool All(Vector3i s0, Vector3i s1)
                        {
                            for (int k = s0.Z; k < s1.Z; k++)
                                for (int j = s0.Y; j < s1.Y; j++)
                                    for (int i = s0.X; i < s1.X; i++)
                                    {
                                        if (grid[Ix(i, j, k)] != id || used[Ix(i, j, k)]) return false;
                                    }
                            return true;
                        }
                    }
                }
            }
            foreach ((Vector3i blo, Vector3i bhi, int id) in boxes)
            {
                if (!BoxMeets(clo, chi, blo, bhi)) continue;
                MapMarker box = BoxSolid(blo, bhi, paintOf[id]);
                SolidCarve.Result r = SolidCarve.Carve(cutter, box, out List<MapMarker> pcs, out string? why);
                if (r == SolidCarve.Result.Miss) continue;
                if (r == SolidCarve.Result.Refused)
                {
                    string more = "";
                    if (anyThin && why != null && why.Contains("thinner"))
                    {
                        more = BentNextToThin(bentKept, lo, hi, thin)
                            ? ": the thin edge of the cut could only join a bent block, which isn't split (move the cutter onto the 0.25 step, or 0.05 or more past it)"
                            : ": the cut's edge is under 0.05 past a 0.25 step where the blocks behind it are painted differently (move the cutter onto the step, or 0.05 or more past it)";
                    }
                    return Refuse(plan, $"{why} in the blocks at {Where(blo)}{more}");
                }
                plan.Boxes.Add((blo, bhi));
                plan.Pieces.AddRange(pcs);
                Vector3i d = bhi - blo;
                plan.Converted += (double)d.X * d.Y * d.Z * U * U * U;
                plan.Left += pcs.Sum(Vol);
                AddGone(plan, cutter, box);
            }
            return plan;
        }

        // empties the planned blocks (the pieces are the caller's to add). The block touch box is off for these writes, so
        // the live mirror doesn't repeat a carve (B3's rule; the caller puts the pieces in its own new-objects list)
        public static void Apply(BlockWorld world, Plan plan)
        {
            if (plan.Why != null || !plan.Any) return;
            bool touch = world.Touch;
            world.Touch = false;
            foreach ((Vector3i lo, Vector3i hi) in plan.Boxes) world.EmptyBox(lo, hi);
            foreach ((Vector3i min, int size) in plan.Bent) world.SetSolid(min, size, false, merge: false);
            world.CarveDone();
            world.Touch = touch;
        }

        // ---- pieces ----

        // a block leaf as a free solid: its 8 corners' hull, each face painted from the block face it lies on (null: flat).
        // meshVol: the leaf's volume as BlockMesher draws it (each face split along its convex diagonal); a leaf whose hull
        // holds more than that isn't its hull (B4 refuses it; 4,000 random bent blocks all were, review addition 5)
        public static MapMarker? LeafSolid(Cube leaf, Vector3i min, int size, out double meshVol)
        {
            var pts = new List<Vector3d>(8);
            var of = new int[8];
            for (int k = 0; k < 8; k++)
            {
                Vector3d d = SolidMesher.D(BlockMesher.CornerWorld(leaf, min, size, k));
                int i = pts.FindIndex(p => (p - d).Length < 1e-5);
                if (i < 0)
                {
                    i = pts.Count;
                    pts.Add(d);
                }
                of[k] = i;
            }
            meshVol = MeshVol(leaf, min, size);
            if (pts.Count < 4) return null;
            List<(Vector3d N, double D, List<int> On)>? hull = SolidDrag.Hull(pts);
            if (hull == null) return null;
            var faces = new List<SolidFace>(hull.Count);
            foreach ((Vector3d nrm, double dist, List<int> on) in hull)
            {
                SolidFace f = SolidMesher.FaceOn(nrm * dist, nrm);
                int best = -1;
                double bestScore = double.MinValue;
                for (int a = 0; a < 3; a++)
                {
                    for (int s = 0; s < 2; s++)
                    {
                        int shared = BlockMesher.FaceCorners(a, s).Select(c => of[c]).Distinct().Count(on.Contains);
                        double score = shared * 10 + Vector3d.Dot(nrm, SolidMesher.D(BlockMesher.AxisNormal(a, s)));
                        if (score > bestScore) (best, bestScore) = (a * 2 + s, score);
                    }
                }
                Paint(f, leaf, best);
                faces.Add(f);
            }
            var m = new MapMarker { Kind = MapMarker.Shape, ItemType = MapMarker.ShapeSolid, Faces = faces };
            return SolidMesher.Normalize(m) ? m : null;
        }

        public static double MeshVol(Cube leaf, Vector3i min, int size)
        {
            double v = 0;
            for (int a = 0; a < 3; a++)
            {
                for (int s = 0; s < 2; s++)
                {
                    int[] k = BlockMesher.FaceCorners(a, s);
                    Vector3 p0 = BlockMesher.CornerWorld(leaf, min, size, k[0]), p1 = BlockMesher.CornerWorld(leaf, min, size, k[1]);
                    Vector3 p2 = BlockMesher.CornerWorld(leaf, min, size, k[2]), p3 = BlockMesher.CornerWorld(leaf, min, size, k[3]);
                    Vector3 n012 = Vector3.Cross(p1 - p0, p2 - p0);
                    bool split02 = n012.LengthSquared < 1e-12f || Vector3.Dot(n012, p3 - p0) <= 1e-6f;
                    (Vector3, Vector3, Vector3)[] t = split02 ? new[] { (p0, p1, p2), (p0, p2, p3) } : new[] { (p1, p2, p3), (p1, p3, p0) };
                    foreach ((Vector3 x, Vector3 y, Vector3 z) in t)
                    {
                        Vector3d X = SolidMesher.D(x), Y = SolidMesher.D(y), Z = SolidMesher.D(z);
                        v += Vector3d.Dot(X, Vector3d.Cross(Y, Z)) / 6;
                    }
                }
            }
            return v;
        }

        // a box of whole blocks (steps) as a free solid, every face painted as that block face (the cube: its paint)
        public static MapMarker BoxSolid(Vector3i lo, Vector3i hi, Cube paint)
        {
            Vector3 wlo = BlockWorld.ToWorld(lo), whi = BlockWorld.ToWorld(hi);
            var m = new MapMarker
            {
                Kind = MapMarker.Shape, ItemType = MapMarker.ShapeSolid,
                X = (wlo.X + whi.X) / 2, Y = wlo.Y, Z = (wlo.Z + whi.Z) / 2,
                Faces = SolidMesher.Box(whi - wlo),
            };
            // SolidMesher.Box's faces: -Y +Y -X +X -Z +Z; a block face is axis * 2 + side
            int[] face = { 2, 3, 0, 1, 4, 5 };
            for (int i = 0; i < 6; i++) Paint(m.Faces[i], paint, face[i]);
            SolidMesher.Normalize(m);
            return m;
        }

        // a solid face takes block face f's texture, surface, grip, tiling and nudge (0 / null = the solid's own: none)
        static void Paint(SolidFace s, Cube c, int f)
        {
            if (f < 0) return;
            s.Tex = c.Tex[f];
            s.Surf = c.Surf[f] == 0 ? null : c.Surf[f];
            s.Grip = c.Grip[f] == 0 ? null : c.Grip[f];
            s.Tile = c.Tile[f];
            s.Uv = BlockMesher.Nudge(c, f);
        }

        // ---- helpers ----

        static string PaintKey(Cube c) => Convert.ToBase64String(c.Tex) + Convert.ToBase64String(c.Tile) + Convert.ToBase64String(c.Surf)
            + Convert.ToBase64String(c.Grip) + Convert.ToBase64String(c.Uv);

        static int Index(int[] at, int v)
        {
            int i = Array.BinarySearch(at, v);
            return Math.Clamp(i >= 0 ? i : ~i, 0, at.Length - 1);   // a leaf edge outside the area: the area's own edge
        }

        static Plan Refuse(Plan plan, string why)
        {
            plan.Why = why;
            plan.Boxes.Clear();
            plan.Bent.Clear();
            plan.Pieces.Clear();
            plan.Gone.Clear();
            plan.Converted = plan.Left = 0;
            return plan;
        }

        static double Vol(MapMarker m) => SolidMesher.Volume(SolidMesher.Polygons(m.Faces!));

        static string Where(Vector3i steps)
        {
            Vector3 w = BlockWorld.ToWorld(steps);
            return FormattableString.Invariant($"({w.X:0.##}, {w.Y:0.##}, {w.Z:0.##})");
        }

        // a quick box test before the exact one (the cutter's world box against the blocks' box; touching isn't meeting)
        static bool BoxMeets(Vector3 clo, Vector3 chi, Vector3i lo, Vector3i hi)
        {
            Vector3 blo = BlockWorld.ToWorld(lo), bhi = BlockWorld.ToWorld(hi);
            const float e = 1e-4f;
            return clo.X < bhi.X - e && blo.X < chi.X - e && clo.Y < bhi.Y - e && blo.Y < chi.Y - e && clo.Z < bhi.Z - e && blo.Z < chi.Z - e;
        }

        // a bent block left a block touches a side of the area that grew a step
        static bool BentNextToThin(List<(Vector3i Min, int Size)> kept, Vector3i lo, Vector3i hi, bool[,] thin)
        {
            foreach ((Vector3i min, int size) in kept)
            {
                for (int a = 0; a < 3; a++)
                {
                    if (thin[a, 0] && min[a] <= lo[a] + 1 && min[a] + size > lo[a]) return true;
                    if (thin[a, 1] && min[a] < hi[a] && min[a] + size >= hi[a] - 1) return true;
                }
            }
            return false;
        }

        // the overlap's edges, in the world
        static void AddGone(Plan plan, MapMarker cutter, MapMarker target)
        {
            if (SolidCarve.Overlap(target.Faces!, SolidCarve.CutterIn(cutter, target)) is not { } gone) return;
            foreach ((List<Vector3d> poly, _) in gone)
            {
                for (int k = 0; k < poly.Count; k++)
                    plan.Gone.Add((SolidMesher.ToWorld(target, SolidMesher.F(poly[k])), SolidMesher.ToWorld(target, SolidMesher.F(poly[(k + 1) % poly.Count]))));
            }
        }
    }
}
