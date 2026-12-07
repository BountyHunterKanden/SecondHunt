using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using MphRecomp.Arenas.Editor;
using OpenTK.Mathematics;
using Cube = MphRecomp.Arenas.Editor.BlockWorld.Cube;

namespace MphRead
{
    // -mmsurvey blockcarve: brush tools B4 "carve blocks" (docs/MAP_EDITOR.md 4c "B4 plan" + review additions, owner GO
    // 2026-11-28 [44a67de5]) in Core (BlockCarve). Every check carves a copy of a block world and checks:
    // - exact: the blocks left plus the new free solids = the blocks before less the cutter (volume), and nothing left
    //   (block or solid) inside the cutter
    // - the pieces closed and convex, no two overlapping, none overlapping a block left
    // - blocks outside the converted boxes unchanged, cell by cell (solid, bent shape and every face's paint)
    // Fixed cuts at every grid size (the 11-28 measurement table re-made with the real code), a doorway on a block floor
    // under a block ceiling beside a side wall (review addition 1), ramps (2), turned and round cutters incl. a long one
    // at 45 degrees (3), paint / tiling / nudge (4), seeded random cuts and chains with undo (5), the 4,000 bent-block hull
    // check (5), refusals and save + reopen. The editor side (tool, cap, layers, mirror, undo) is --mmscript blockcarvecheck.
    internal static class MapBlockCarveTest
    {
        const float U = BlockWorld.Unit;
        static int _fails;
        static readonly float[] Grids = { 0.25f, 0.5f, 1, 2, 4, 8, 16 };

        static void Check(bool ok, string what)
        {
            Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what);
            if (!ok) _fails++;
        }

        public static int Run()
        {
            _fails = 0;
            var clock = Stopwatch.StartNew();
            Console.WriteLine("block carve (B4):");
            HullCheck();
            Table();
            OnFloor();
            Ramps();
            Paint();
            Refusals();
            Files();
            Fuzz();
            Chains();
            Console.WriteLine($"block carve: {(_fails == 0 ? "all ok" : $"{_fails} FAILED")} ({clock.Elapsed.TotalSeconds:0.0} s)");
            return _fails;
        }

        // ---- worlds and cutters ----

        static Vector3i St(Vector3 w) => new((int)MathF.Round((w.X - BlockWorld.Origin.X) / U), (int)MathF.Round((w.Y - BlockWorld.Origin.Y) / U), (int)MathF.Round((w.Z - BlockWorld.Origin.Z) / U));

        static MapMarker BoxSolid(Vector3 lo, Vector3 hi, float yaw = 0, float pitch = 0, float roll = 0)
        {
            var m = new MapMarker { Kind = MapMarker.Shape, ItemType = MapMarker.ShapeSolid, Faces = SolidMesher.Box(hi - lo) };
            (m.X, m.Y, m.Z, m.Yaw, m.Pitch, m.Roll) = ((lo.X + hi.X) / 2, lo.Y, (lo.Z + hi.Z) / 2, yaw, pitch, roll);
            SolidMesher.Normalize(m);
            return m;
        }

        // a round cutter (sides faces), its axis along Z, centre (x, y), from z0 to z1
        static MapMarker Round(float x, float y, float z0, float z1, float wide, int sides = 12, float yaw = 0)
        {
            var m = new MapMarker { Kind = MapMarker.Shape, ItemType = MapMarker.ShapeCylinder, Segments = sides, SX = wide, SY = z1 - z0, SZ = wide };
            (m.Pitch, m.X, m.Y, m.Z) = (MathF.PI / 2, x, y, z0);
            m.Faces = SolidMesher.FromShape(m)!;
            m.ItemType = MapMarker.ShapeSolid;
            SolidMesher.Normalize(m);
            if (yaw != 0)
            {
                m.Yaw = yaw;
            }
            return m;
        }

        static MapMarker Wedge(Vector3 at, Vector3 size, float yaw)
        {
            var m = new MapMarker { Kind = MapMarker.Shape, ItemType = MapMarker.ShapeWedge, X = at.X, Y = at.Y, Z = at.Z, SX = size.X, SY = size.Y, SZ = size.Z, Yaw = yaw };
            m.Faces = SolidMesher.FromShape(m)!;
            m.ItemType = MapMarker.ShapeSolid;
            SolidMesher.Normalize(m);
            return m;
        }

        // a wall `wide` x `tall` x one block (grid g) deep from z 0, its bottom at y 0; rowTex paints each row
        static BlockWorld Wall(float g, float wide = 32, float tall = 16, Func<int, int>? rowTex = null)
        {
            var w = new BlockWorld();
            int gs = (int)MathF.Round(g / U);
            for (float x = -wide / 2; x < wide / 2 - 1e-4; x += g)
            {
                int row = 0;
                for (float y = 0; y < tall - 1e-4; y += g, row++)
                    w.SetSolid(St(new Vector3(x, y, 0)), gs, true, merge: false, tex: rowTex?.Invoke(row) ?? 0);
            }
            w.MergeAll();
            return w;
        }

        static BlockWorld Floor(float g, float thick)
        {
            var w = new BlockWorld();
            int gs = (int)MathF.Round(g / U);
            for (float x = -16; x < 16 - 1e-4; x += g)
                for (float z = -16; z < 16 - 1e-4; z += g)
                    for (float y = -thick; y < -1e-4; y += g)
                        w.SetSolid(St(new Vector3(x, y, z)), gs, true, merge: false);
            w.MergeAll();
            return w;
        }

        static void Fill(BlockWorld w, Vector3 lo, Vector3 hi, int tex = 0)
        {
            Vector3i a = St(lo), b = St(hi);
            for (int x = a.X; x < b.X; x++)
                for (int y = a.Y; y < b.Y; y++)
                    for (int z = a.Z; z < b.Z; z++) w.SetSolid(new Vector3i(x, y, z), 1, true, merge: false, tex: tex);
            w.MergeAll();
        }

        static BlockWorld Copy(BlockWorld w)
        {
            var c = new BlockWorld();
            c.Restore(w.Snapshot());
            return c;
        }

        // MapSolidTest.Closed, but corners matched within 1e-4 instead of rounded to 3 places: a carved block corner such as
        // 0.26875 sits on a rounding midpoint and two faces' copies of it (0.2687499.. / 0.2687500..) round apart
        static string? Closed(IReadOnlyList<SolidFace> faces)
        {
            string? first = MapSolidTest.Closed(faces);
            if (first == null || !first.Contains("edges not shared")) return first;
            var polys = SolidMesher.Polygons(faces);
            var at = new List<Vector3d>();
            int Id(Vector3d p)
            {
                for (int i = 0; i < at.Count; i++) if ((at[i] - p).Length < 1e-4) return i;
                at.Add(p);
                return at.Count - 1;
            }
            var edges = new Dictionary<(int, int), int>();
            foreach ((List<Vector3d> poly, _) in polys)
            {
                for (int k = 0; k < poly.Count; k++)
                {
                    int a = Id(poly[k]), b = Id(poly[(k + 1) % poly.Count]);
                    if (a == b) continue;
                    var e = a < b ? (a, b) : (b, a);
                    edges[e] = edges.GetValueOrDefault(e) + 1;
                }
            }
            int open = edges.Count(e => e.Value != 2);
            return open == 0 ? null : $"{open} edges not shared by two faces";
        }

        static double Vol(MapMarker m) => SolidMesher.Volume(SolidMesher.Polygons(m.Faces!));

        // the volume a and b share (SolidCarve.SharedVolume: Overlap's polygons would count a shared plane twice)
        static double Shared(MapMarker a, MapMarker b) => SolidCarve.SharedVolume(a.Faces!, SolidCarve.CutterIn(b, a));

        // a leaf as a solid (whole: its box; bent: its hull)
        static MapMarker? LeafAsSolid(Cube leaf, Vector3i min, int size) =>
            leaf.IsFull ? BlockCarve.BoxSolid(min, min + new Vector3i(size), leaf) : BlockCarve.LeafSolid(leaf, min, size, out _);

        static double BlockVolume(BlockWorld w) => w.Leaves().Where(l => l.Leaf.Solid).Sum(l => BlockCarve.MeshVol(l.Leaf, l.Min, l.Size));

        // the blocks' volume inside the cutter
        static double BlocksInCutter(BlockWorld w, MapMarker cutter)
        {
            (Vector3 lo, Vector3 hi) = BlockCarve.CutterBounds(cutter);
            double v = 0;
            foreach ((Cube leaf, Vector3i min, int size) in w.SolidLeavesIn(St(lo) - Vector3i.One, St(hi) + Vector3i.One))
            {
                if (LeafAsSolid(leaf, min, size) is MapMarker s) v += Shared(s, cutter);
            }
            return v;
        }

        // one cell's content (what a block tool sees): solid, and for a solid one its bent shape (bent leaves: whole) and paint
        static string CellKey(BlockWorld w, Vector3i p)
        {
            (Cube c, Vector3i m, int s) = w.LeafAt(p);
            if (!c.Solid) return "-";
            string shape = c.IsFull ? "full" : $"{m}/{s}/" + string.Join(",", c.Edges);
            return shape + "|" + Convert.ToBase64String(c.Tex) + Convert.ToBase64String(c.Tile) + Convert.ToBase64String(c.Surf)
                + Convert.ToBase64String(c.Grip) + Convert.ToBase64String(c.Uv);
        }

        static bool InBoxes(BlockCarve.Plan plan, Vector3i p)
        {
            foreach ((Vector3i lo, Vector3i hi) in plan.Boxes)
                if (p.X >= lo.X && p.Y >= lo.Y && p.Z >= lo.Z && p.X < hi.X && p.Y < hi.Y && p.Z < hi.Z) return true;
            foreach ((Vector3i m, int s) in plan.Bent)
                if (p.X >= m.X && p.Y >= m.Y && p.Z >= m.Z && p.X < m.X + s && p.Y < m.Y + s && p.Z < m.Z + s) return true;
            return false;
        }

        // the checks every carve gets; "" = sound, else what is wrong
        static string Sound(BlockWorld before, BlockWorld after, MapMarker cutter, BlockCarve.Plan plan, int margin = 8, bool cells = true)
        {
            var bad = new List<string>();
            foreach (MapMarker p in plan.Pieces)
            {
                if (Closed(p.Faces!) is string c)
                {
                    (Vector3 a, Vector3 b) = BlockCarve.CutterBounds(p);
                    bad.Add($"a piece isn't closed and convex ({c}; {p.Faces!.Count} faces, {a} .. {b})");
                    if (Environment.GetEnvironmentVariable("MM_B4_DUMP") == "1")
                    {
                        foreach ((List<Vector3d> poly, int fi) in SolidMesher.Polygons(p.Faces!))
                            Console.WriteLine($"    face {fi}: " + string.Join("  ", poly.Select(q => { Vector3 w = SolidMesher.ToWorld(p, SolidMesher.F(q)); return $"({w.X:0.#####},{w.Y:0.#####},{w.Z:0.#####})"; })));
                    }
                    break;
                }
            }
            if (plan.Pieces.Any(p => p.Faces!.Count > SolidMesher.FacesMax)) bad.Add("a piece has too many faces");
            double most = 0;
            for (int i = 0; i < plan.Pieces.Count; i++)
                for (int j = i + 1; j < plan.Pieces.Count; j++) most = Math.Max(most, Shared(plan.Pieces[i], plan.Pieces[j]));
            if (most > 1e-4) bad.Add($"two pieces overlap ({most:0.######})");
            double inCut = plan.Pieces.Sum(p => Shared(p, cutter)) + BlocksInCutter(after, cutter);
            if (inCut > 1e-4) bad.Add($"{inCut:0.######} left inside the cutter");
            // pieces against the blocks left
            double onBlocks = 0;
            foreach (MapMarker p in plan.Pieces)
            {
                (Vector3 lo, Vector3 hi) = BlockCarve.CutterBounds(p);
                foreach ((Cube leaf, Vector3i min, int size) in after.SolidLeavesIn(St(lo) - Vector3i.One, St(hi) + Vector3i.One))
                    if (LeafAsSolid(leaf, min, size) is MapMarker s) onBlocks += Shared(s, p);
            }
            if (onBlocks > 1e-4) bad.Add($"pieces overlap blocks left ({onBlocks:0.######})");
            double want = BlockVolume(before) - BlocksInCutter(before, cutter), got = BlockVolume(after) + plan.Pieces.Sum(Vol);
            if (Math.Abs(want - got) > 1e-3 * Math.Max(1, want / 1000)) bad.Add($"volume {got:0.####}, not {want:0.####}");
            if (Math.Abs(plan.Left - plan.Pieces.Sum(Vol)) > 1e-3) bad.Add("Plan.Left isn't the pieces' volume");
            if (cells)
            {
                Vector3i lo = Vector3i.ComponentMax(plan.AreaLo - new Vector3i(margin), Vector3i.Zero), hi = Vector3i.ComponentMin(plan.AreaHi + new Vector3i(margin), new Vector3i(BlockWorld.Size));
                foreach ((Vector3i m, int s) in plan.Bent)
                {
                    lo = Vector3i.ComponentMin(lo, m);
                    hi = Vector3i.ComponentMax(hi, m + new Vector3i(s));
                }
                int changed = 0;
                Vector3i first = default;
                for (int x = lo.X; x < hi.X; x++)
                    for (int y = lo.Y; y < hi.Y; y++)
                        for (int z = lo.Z; z < hi.Z; z++)
                        {
                            var p = new Vector3i(x, y, z);
                            bool conv = InBoxes(plan, p);
                            string k1 = CellKey(after, p);
                            if (conv ? k1 != "-" : k1 != CellKey(before, p))
                            {
                                if (changed++ == 0) first = p;
                            }
                        }
                if (changed > 0) bad.Add($"{changed} cells outside the converted boxes changed (or inside them not emptied), first at {BlockWorld.ToWorld(first)}");
            }
            return string.Join("; ", bad);
        }

        // plan + apply on a copy; the plan, the world after and how long the plan took
        static (BlockCarve.Plan Plan, BlockWorld After, double Ms) Carve(BlockWorld w, MapMarker cutter)
        {
            var sw = Stopwatch.StartNew();
            BlockCarve.Plan plan = BlockCarve.Make(w, cutter);
            double ms = sw.Elapsed.TotalMilliseconds;
            BlockWorld after = Copy(w);
            BlockCarve.Apply(after, plan);
            return (plan, after, ms);
        }

        static string Says(BlockCarve.Plan p) => p.Why != null ? "REFUSED " + p.Why
            : $"{p.Boxes.Count} boxes + {p.Bent.Count} bent -> {p.Pieces.Count} solids, converted {p.Converted:0.###}, emptied {p.Emptied:0.###}";

        // ---- the 4,000 bent-block hull check (review addition 5: the harness's check, in the tree) ----

        static void HullCheck()
        {
            var rng = new Random(20261128);
            int n = 0, notHull = 0, failed = 0, flat = 0, bent = 0;
            double worst = 0;
            for (int i = 0; i < 4000; i++)
            {
                var w = new BlockWorld();
                Vector3i p = St(Vector3.Zero);
                int size = 1 << rng.Next(5);
                w.SetSolid(p, size, true);
                int pushes = 1 + rng.Next(8);
                for (int k = 0; k < pushes; k++)
                {
                    int a = rng.Next(3), s = rng.Next(2);
                    int[] fc = BlockMesher.FaceCorners(a, s);
                    int[] which = rng.Next(2) == 0 ? new[] { fc[rng.Next(4)] } : new[] { fc[rng.Next(4)], fc[(rng.Next(4) + 1) % 4] };
                    w.PushCorners(p, size, a, s, which, rng.Next(5) != 0);
                }
                foreach ((Cube leaf, Vector3i m, int sz) in w.Leaves())
                {
                    if (!leaf.Solid) continue;
                    n++;
                    if (!leaf.IsFull) bent++;
                    MapMarker? sol = BlockCarve.LeafSolid(leaf, m, sz, out double mv);
                    if (mv < 1e-6) { flat++; continue; }
                    if (sol == null) { failed++; continue; }
                    double diff = Math.Abs(Vol(sol) - mv);
                    if (diff > 1e-4 + 1e-5 * mv) { notHull++; worst = Math.Max(worst, diff / mv); }
                }
            }
            Check(notHull == 0 && failed == 0, $"4,000 randomly bent blocks (sizes 0.25 to 4, 1-8 corner / edge pushes): {n} leaves, {bent} bent, {flat} flat; {notHull} not their corners' hull (worst {worst:P2}), {failed} hulls failed");
        }

        // ---- the measurement table (the 11-28 harness's cuts, the real code) ----

        static void Table()
        {
            Console.WriteLine("  table: cut / grid: what the carve does (plan ms)");
            double worstMs = 0;
            foreach (float g in Grids)
            {
                float t = g;
                BlockWorld w = Wall(g, tall: Math.Max(16, g));
                BlockWorld f = Floor(g, Math.Max(4, g));
                var cuts = new (string Name, BlockWorld W, MapMarker C)[]
                {
                    ("doorway 2x3 on grid", w, BoxSolid(new(0, 0, -1), new(2, 3, t + 1))),
                    ("doorway 2x3 off grid 0.1", w, BoxSolid(new(0.1f, 0, -1), new(2.1f, 3.1f, t + 1))),
                    ("doorway 2x3 turned 30", w, BoxSolid(new(0, 0, -1 - t), new(2, 3, 2 * t + 1), MathF.PI / 6)),
                    ("round window 12 sides 4 wide", w, Round(1, 4, -1, t + 1, 4)),
                    ("opening 8x6 off grid", w, BoxSolid(new(-3.9f, 0, -1), new(4.1f, 6.1f, t + 1))),
                    ("long 1x3x12 cutter at 45", w, BoxSolid(new(-0.5f, 0, -6 + t / 2), new(0.5f, 3, 6 + t / 2), MathF.PI / 4)),
                    ("floor pit 2x3 deep 2 off grid", f, BoxSolid(new(0.1f, -2, 0.1f), new(2.1f, 1, 3.1f))),
                };
                foreach ((string name, BlockWorld bw, MapMarker c) in cuts)
                {
                    (BlockCarve.Plan plan, BlockWorld after, double ms) = Carve(bw, c);
                    worstMs = Math.Max(worstMs, ms);
                    string s = plan.Why == null ? Sound(bw, after, c, plan, cells: g <= 4) : plan.Why;
                    Check(plan.Why == null && s == "", $"g {g,5}: {name,-30} {Says(plan)} ({ms:0.0} ms){(s != "" ? " -- " + s : "")}");
                    if (name.StartsWith("doorway 2x3 on grid")) Check(plan.Pieces.Count == 0 && plan.Any, $"g {g}: the doorway on the grid only empties blocks (case 1: no free solids)");
                }
            }
            foreach (float g in new[] { 0.25f, 0.5f, 1f })
            {
                BlockWorld w = Wall(g, rowTex: r => 1 + (r % 2));
                MapMarker c = BoxSolid(new(0.1f, 0, -1), new(2.1f, 3.1f, g + 1));
                (BlockCarve.Plan plan, BlockWorld after, double ms) = Carve(w, c);
                string s = plan.Why == null ? Sound(w, after, c, plan) : plan.Why;
                Check(plan.Why == null && s == "", $"g {g,5}: {"striped wall, doorway off grid",-30} {Says(plan)} ({ms:0.0} ms){(s != "" ? " -- " + s : "")}");
                BlockWorld w2 = Wall(g, rowTex: r => 1 + (r * 7 % 5));
                MapMarker c2 = Round(1, 4, -1, g + 1, 4);
                (plan, after, ms) = Carve(w2, c2);
                s = plan.Why == null ? Sound(w2, after, c2, plan) : plan.Why;
                Check(plan.Why == null && s == "", $"g {g,5}: {"5-colour rows, round window",-30} {Says(plan)} ({ms:0.0} ms){(s != "" ? " -- " + s : "")}");
            }
            Console.WriteLine($"  (slowest plan {worstMs:0.0} ms)");
        }

        // ---- review addition 1: a doorway on a block floor, under a block ceiling, beside a side wall ----

        static void OnFloor()
        {
            var w = new BlockWorld();
            Fill(w, new(-8, -1, -4), new(9, 0, 4), tex: 2);      // floor
            Fill(w, new(-8, 4, -4), new(9, 5, 4), tex: 3);       // ceiling
            Fill(w, new(8, 0, -4), new(9, 4, 4), tex: 4);        // side wall
            Fill(w, new(-8, 0, 0), new(8, 4, 1), tex: 5);        // the wall the doorway goes through
            foreach ((string name, Vector3 lo) in new[] { ("on the grid", new Vector3(5, 0, -1)), ("off the grid", new Vector3(5.1f, 0, -1)),
                ("0.02 past a step (grows one)", new Vector3(5.02f, 0, -1)) })
            {
                MapMarker door = BoxSolid(lo, new(8, 4, 2));   // floor to ceiling, up to the side wall
                (BlockCarve.Plan plan, BlockWorld after, double _) = Carve(w, door);
                string s = plan.Why == null ? Sound(w, after, door, plan) : plan.Why;
                Check(plan.Why == null && s == "", $"a doorway {name} standing on a block floor, under a ceiling, against a side wall: {Says(plan)}{(s != "" ? " -- " + s : "")}");
                bool same = true;
                foreach ((Vector3 a, Vector3 b) in new[] { (new Vector3(-8, -1, -4), new Vector3(9, 0, 4)), (new Vector3(-8, 4, -4), new Vector3(9, 5, 4)), (new Vector3(8, 0, -4), new Vector3(9, 4, 4)) })
                {
                    Vector3i sa = St(a), sb = St(b);
                    for (int x = sa.X; x < sb.X && same; x++)
                        for (int y = sa.Y; y < sb.Y && same; y++)
                            for (int z = sa.Z; z < sb.Z && same; z++) same = CellKey(after, new Vector3i(x, y, z)) == CellKey(w, new Vector3i(x, y, z));
                }
                Check(same && plan.Boxes.All(b => b.Lo.Y >= St(new Vector3(0, 0, 0)).Y && b.Hi.Y <= St(new Vector3(0, 4, 0)).Y && b.Hi.X <= St(new Vector3(8, 0, 0)).X),
                    $"  the floor, ceiling and side wall it only touches: every cell as it was, none converted");
                if (name == "on the grid") Check(plan.Pieces.Count == 0, "  on the grid: blocks emptied, all still blocks");
            }
        }

        // ---- review addition 2: a bent block is never split ----

        static void Ramps()
        {
            foreach (int rise in new[] { 1, 2 })
            {
                foreach (float g in new[] { 0.5f, 1f, 2f })
                {
                    var w = new BlockWorld();
                    int gs = (int)(g / U);
                    w.Ramp(St(Vector3.Zero), gs, 2, 1, 8, 4, 0, 0, rise);
                    w.Ramp(St(new Vector3(8 * g, 0, 0)), gs, 2, 1, 8, 4, 0, 0, rise);   // a second ramp beside it
                    int bent0 = w.Leaves().Count(l => l.Leaf.Solid && !l.Leaf.IsFull);
                    // a steep one (rise 2) is a column one cell along: the hole goes through it along z
                    (float z0, float z1) = rise == 1 ? (2 * g, 4 * g) : (-1, g + 1);
                    float off = rise == 1 ? 0.3f * g : 0;
                    foreach ((string name, MapMarker c) in new[]
                    {
                        ("on the grid", BoxSolid(new(0, -1, z0), new(2 * g, 12 * g, z1))),
                        ("off the grid", BoxSolid(new(0.3f * g, -1, z0 + off), new(2.3f * g, 12 * g, z1 + off))),
                    })
                    {
                        (BlockCarve.Plan plan, BlockWorld after, double _) = Carve(w, c);
                        string s = plan.Why == null ? Sound(w, after, c, plan) : plan.Why;
                        int bentLeft = after.Leaves().Count(l => l.Leaf.Solid && !l.Leaf.IsFull);
                        // every bent leaf after is one from before, unchanged (none split / flattened)
                        var beforeBent = w.Leaves().Where(l => l.Leaf.Solid && !l.Leaf.IsFull).Select(l => CellKey(w, l.Min)).ToHashSet();
                        bool whole = after.Leaves().Where(l => l.Leaf.Solid && !l.Leaf.IsFull).All(l => beforeBent.Contains(CellKey(after, l.Min)));
                        Check(plan.Why == null && s == "" && plan.Bent.Count > 0 && whole && bentLeft == bent0 - plan.Bent.Count,
                            $"a hole {name} through a ramp (rise {rise}, grid {g}): {Says(plan)}; {plan.Bent.Count} bent blocks made whole solids, the other {bentLeft} left blocks as they were{(s != "" ? " -- " + s : "")}");
                        var beside = w.Leaves().Where(l => l.Leaf.Solid && l.Min.X >= St(new Vector3(8 * g, 0, 0)).X).Select(l => l.Min).ToList();
                        Check(beside.All(p => CellKey(after, p) == CellKey(w, p)), "  the ramp beside the cut: still blocks, as it was");
                    }
                }
            }
            // a big bent block nicked by an on-grid doorway becomes one whole solid
            var big = new BlockWorld();
            big.Ramp(St(new Vector3(-8, 0, -8)), 64, 2, 1, 1, 1, 0, 0, 1);
            MapMarker nick = BoxSolid(new(-8, 0, -9), new(-6, 3, 9));
            (BlockCarve.Plan bp, BlockWorld ba, double _) = Carve(big, nick);
            string bs = bp.Why == null ? Sound(big, ba, nick, bp, cells: false) : bp.Why;
            Check(bp.Why == null && bs == "" && bp.BentBiggest == 64, $"a grid 16 slope nicked by an on-grid doorway: one 16-unit free solid, carved ({Says(bp)}){(bs != "" ? " -- " + bs : "")}");
        }

        // ---- paint, tiling, nudge (review addition 4) ----

        static void Paint()
        {
            var w = new BlockWorld();
            Fill(w, new(-4, 0, 0), new(4, 4, 1));
            // every block face: +Z tex 3, -Z tex 4, the rest tex 5; tiling 2 on +Z; nudge (3, -2, 1 turn) on +Z; surface 1, grip 2 on -Z
            foreach ((Cube c, _, _) in w.Leaves().Where(l => l.Leaf.Solid).ToList())
            {
                for (int f = 0; f < 6; f++) c.Tex[f] = 5;
                c.Tex[5] = 3; c.Tex[4] = 4;
                c.Tile[5] = 2;
                (c.Uv[15], c.Uv[16], c.Uv[17]) = (3, unchecked((byte)-2), 1);
                (c.Surf[4], c.Grip[4]) = (1, 2);
            }
            w.MergeAll();
            int nudge = 3 | 0xFE << 8 | 1 << 16;   // shift (3, -2), a quarter turn
            MapMarker door = BoxSolid(new(0.1f, 0, -1), new(2.1f, 3.1f, 2));
            (BlockCarve.Plan plan, BlockWorld after, double _) = Carve(w, door);
            string s = plan.Why == null ? Sound(w, after, door, plan) : plan.Why;
            Check(plan.Why == null && s == "" && plan.Pieces.Count > 0, $"a painted wall, doorway off the grid: {Says(plan)}{(s != "" ? " -- " + s : "")}");
            int front = 0, back = 0, wrong = 0;
            foreach (MapMarker p in plan.Pieces)
            {
                foreach ((List<Vector3d> poly, int fi) in SolidMesher.Polygons(p.Faces!))
                {
                    SolidFace f = p.Faces![fi];
                    (Vector3d n, _) = SolidMesher.Plane(f);
                    Vector3 wn = Vector3.Transform(SolidMesher.F(n), SolidMesher.Turn(p));
                    double z = poly.Average(q => SolidMesher.ToWorld(p, SolidMesher.F(q)).Z);
                    if (wn.Z > 0.99 && Math.Abs(z - 1) < 1e-3)
                    {
                        front++;
                        if (f.Tex != 3 || f.Tile != 2 || f.Uv != nudge) wrong++;
                    }
                    else if (wn.Z < -0.99 && Math.Abs(z) < 1e-3)
                    {
                        back++;
                        if (f.Tex != 4 || f.Surf != 1 || f.Grip != 2 || f.Tile != 0 || f.Uv != 0) wrong++;
                    }
                }
            }
            Check(front > 0 && back > 0 && wrong == 0, $"  the pieces' front faces keep texture 3, tiling 2 and the nudge; the back faces texture 4, surface 1, grip 2 ({front} front, {back} back, {wrong} wrong)");
            // the hole walls: an unpainted cutter takes the paint covering most of the converted box (here texture 5's
            // sides are the most area? no: the front / back faces are), a painted cutter its own
            MapMarker painted = BoxSolid(new(0.1f, 0, -1), new(2.1f, 3.1f, 2));
            foreach (SolidFace f in painted.Faces!) f.Tex = 9;
            (BlockCarve.Plan pp, _, _) = Carve(w, painted);
            int walls = pp.Pieces.Sum(p => p.Faces!.Count(f => f.Tex == 9));
            Check(pp.Why == null && walls > 0, $"  a painted cutter: the hole walls take its texture ({walls} faces with texture 9)");
            // the textures line up: a piece's front triangles get the same UVs as the block face they came from
            TextureLibrary? tex = TextureLibrary.Load();
            if (tex != null && tex.Get(3) is TextureLibrary.Entry e)
            {
                var tris = new List<BlockMesher.Tri>();
                foreach (MapMarker p in plan.Pieces) SolidMesher.Add(tris, p, 0, tex);
                float most = 0;
                foreach (BlockMesher.Tri t in tris.Where(t => t.Normal.Z > 0.99f))
                    most = Math.Max(most, (t.UvA - BlockMesher.Uv(t.A, 2, e, 2, nudge)).Length);
                Check(most < 1e-4, $"  the front faces' texture lines up with the blocks' (largest UV difference {most:0.######})");
            }
            else Console.WriteLine("  (no texture library here: the UV line-up check is skipped)");
            // save + reopen keeps them (a project needing map maker 2)
            var doc = new MapDocument { Name = "b4paint", World = after };
            doc.Markers.AddRange(plan.Pieces);
            string dir = Path.Combine(Path.GetTempPath(), "mm-b4-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(dir);
            try
            {
                string path = Path.Combine(dir, "b4paint.shproj");
                doc.Save(path);
                MapDocument back2 = MapDocument.Load(path)!;
                string Key(IEnumerable<MapMarker> ms) => System.Text.Json.JsonSerializer.Serialize(ms.Select(m => m.Faces));
                Check(back2.NeedsEditor == 2 && Key(back2.Markers) == Key(doc.Markers) && back2.World.Snapshot().SequenceEqual(after.Snapshot()),
                    $"  save + reopen: the blocks and pieces as they were, tiling and nudge kept, the project needs map maker {back2.NeedsEditor}");
            }
            finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
        }

        // ---- refusals: all or nothing ----

        static void Refusals()
        {
            BlockWorld w = Wall(0.25f, wide: 8, tall: 4);
            string snap = Convert.ToBase64String(w.Snapshot());
            // a cutter stopping 0.02 short of the back of the wall
            MapMarker skin = BoxSolid(new(0, 0, -1), new(2, 3, 0.23f));
            BlockCarve.Plan p1 = BlockCarve.Make(w, skin);
            Check(p1.Why != null && p1.Why.Contains("thinner") && p1.Pieces.Count == 0 && !p1.Any, $"a cutter stopping 0.02 short of the back of a wall: refused ({p1.Why})");
            BlockCarve.Apply(w, p1);
            Check(Convert.ToBase64String(w.Snapshot()) == snap, "  refused: applying it changes nothing");
            // striped rows: an edge 0.02 past a step where the rows behind are painted differently
            BlockWorld st = Wall(0.25f, wide: 8, tall: 4, rowTex: r => 1 + (r % 2));
            MapMarker edge = BoxSolid(new(0, 0, -1), new(2, 2.98f, 2));
            BlockCarve.Plan p2 = BlockCarve.Make(st, edge);
            Check(p2.Why != null && p2.Why.Contains("painted differently"), $"a doorway top 0.02 under a step between rows painted differently: refused, says why ({p2.Why})");
            BlockWorld plain = Wall(0.25f, wide: 8, tall: 4);
            (BlockCarve.Plan p3, BlockWorld a3, _) = Carve(plain, edge);
            string s3 = p3.Why == null ? Sound(plain, a3, edge, p3) : p3.Why;
            Check(p3.Why == null && s3 == "", $"  the same cut in one paint: the edge grows a step and carves ({Says(p3)}){(s3 != "" ? " -- " + s3 : "")}");
            // a bent block the thin edge would have to join
            var rw = new BlockWorld();
            Fill(rw, new(0, 0, 0), new(4, 2, 1));
            Vector3i bp = St(new Vector3(1, 2, 0));
            rw.SetSolid(bp, 1, true);
            rw.PushCorner(bp, 1, 1, 1, BlockMesher.FaceCorners(1, 1)[0], true);   // a bent 0.25 block on top
            Fill(rw, new(0, 2, 0), new(1, 2.25f, 1));
            MapMarker under = BoxSolid(new(0.5f, 0, -1), new(1.5f, 2.23f, 2));   // top 0.02 under the step at 2.25
            BlockCarve.Plan p4 = BlockCarve.Make(rw, under);
            Check(p4.Why != null, $"a cut whose thin top edge meets a bent block: refused ({p4.Why ?? "not refused: " + Says(p4)})");
            // a miss / touch
            MapMarker touch = BoxSolid(new(0, 4, -1), new(2, 6, 2));   // on top of the wall
            BlockCarve.Plan p5 = BlockCarve.Make(w, touch);
            Check(p5.Why == null && !p5.Any, $"a cutter only touching the top of the wall: nothing to cut ({Says(p5)})");
        }

        // ---- files: a carved map saves and reopens (map version unchanged) ----

        static void Files()
        {
            BlockWorld w = Wall(1, wide: 16, tall: 8);
            MapMarker door = BoxSolid(new(0.1f, 0, -1), new(2.1f, 3.1f, 2));
            (BlockCarve.Plan plan, BlockWorld after, _) = Carve(w, door);
            var doc = new MapDocument { Name = "b4files", World = after };
            doc.Markers.Add(door);
            doc.Markers.AddRange(plan.Pieces);
            string dir = Path.Combine(Path.GetTempPath(), "mm-b4-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(dir);
            try
            {
                string path = Path.Combine(dir, "b4files.shproj");
                doc.Save(path);
                MapDocument back = MapDocument.Load(path)!;
                Check(back.Version == MapDocument.CurrentVersion && back.World.Snapshot().SequenceEqual(after.Snapshot())
                    && System.Text.Json.JsonSerializer.Serialize(back.Markers) == System.Text.Json.JsonSerializer.Serialize(doc.Markers),
                    $"a carved map saves and reopens: blocks byte for byte, {plan.Pieces.Count} pieces as they were, map version {back.Version} (unchanged), map maker {back.NeedsEditor}");
            }
            finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
        }

        // ---- seeded random cuts (review addition 5) ----

        static BlockWorld RandomWorld(Random rng)
        {
            var w = new BlockWorld();
            Vector3i o = St(new Vector3(-4, 0, -4));
            int n = 20 + rng.Next(40);
            for (int i = 0; i < n; i++)
            {
                int size = 1 << rng.Next(5);   // 0.25 .. 4
                var p = new Vector3i(o.X + rng.Next(32 / size) * size, o.Y + rng.Next(32 / size) * size, o.Z + rng.Next(32 / size) * size);
                w.SetSolid(p, size, true, merge: false, tex: rng.Next(3) == 0 ? 0 : 1 + rng.Next(3));
            }
            w.MergeAll();
            foreach ((Cube c, Vector3i m, int s) in w.Leaves().Where(l => l.Leaf.Solid).ToList())
            {
                int r = rng.Next(10);
                if (r == 0) for (int f = 0; f < 6; f++) c.Tile[f] = (byte)(1 + rng.Next(3));
                else if (r == 1) (c.Uv[rng.Next(6) * 3], c.Uv[2 + rng.Next(6) * 3]) = ((byte)rng.Next(8), (byte)rng.Next(4));
                else if (r == 2) c.Tex[rng.Next(6)] = (byte)(4 + rng.Next(3));
            }
            // a few bent ones
            var leaves = w.Leaves().Where(l => l.Leaf.Solid).ToList();
            for (int k = 0; k < 1 + rng.Next(4) && leaves.Count > 0; k++)
            {
                var (c, m, s) = leaves[rng.Next(leaves.Count)];
                int a = rng.Next(3), sd = rng.Next(2);
                int[] fc = BlockMesher.FaceCorners(a, sd);
                w.PushCorners(m, s, a, sd, new[] { fc[rng.Next(4)], fc[(rng.Next(4) + 1) % 4] }, true);
            }
            w.MergeAll();
            return w;
        }

        static MapMarker RandomCutter(Random rng)
        {
            bool grid = rng.Next(3) == 0;
            float Snap(float v) => grid ? MathF.Round(v * 4) / 4 : v;
            var at = new Vector3(Snap(-3 + (float)rng.NextDouble() * 6), Snap(-1 + (float)rng.NextDouble() * 6), Snap(-3 + (float)rng.NextDouble() * 6));
            var size = new Vector3(Snap(0.5f + (float)rng.NextDouble() * 4), Snap(0.5f + (float)rng.NextDouble() * 4), Snap(0.5f + (float)rng.NextDouble() * 4));
            float yaw = grid || rng.Next(2) == 0 ? 0 : (float)rng.NextDouble() * MathF.Tau;
            return rng.Next(3) switch
            {
                0 => BoxSolid(at, at + size, yaw, grid ? 0 : (float)(rng.NextDouble() - 0.5) * (rng.Next(3) == 0 ? 1 : 0)),
                1 => Wedge(at, size, yaw),
                _ => Round(at.X, at.Y + size.Y / 2, at.Z, at.Z + size.Z, Math.Max(1, size.X), 12, yaw),
            };
        }

        static void Fuzz()
        {
            var rng = new Random(4467);   // seeded: the same cases every run
            int ok = 0, refused = 0, bad = 0;
            var why = new Dictionary<string, int>();
            double worstMs = 0;
            string? firstBad = null, slowest = null;
            for (int i = 0; i < 300; i++)
            {
                BlockWorld w = RandomWorld(rng);
                MapMarker c = RandomCutter(rng);
                (BlockCarve.Plan plan, BlockWorld after, double ms) = Carve(w, c);
                if (ms > worstMs) (worstMs, slowest) = (ms, $"case {i}: {c.Faces!.Count}-faced cutter {BlockCarve.CutterBounds(c)}, yaw {c.Yaw:0.##}: {Says(plan)}");
                if (plan.Why != null)
                {
                    refused++;
                    string k = plan.Why.Split(" in ")[0];
                    why[k] = why.GetValueOrDefault(k) + 1;
                    if (!after.Snapshot().SequenceEqual(w.Snapshot())) { bad++; firstBad ??= $"case {i}: refused but the blocks changed"; }
                    continue;
                }
                string s = Sound(w, after, c, plan, margin: 4);
                if (s == "") ok++;
                else { bad++; firstBad ??= $"case {i} ({c.Faces!.Count}-faced cutter at {c.X:0.##},{c.Y:0.##},{c.Z:0.##} yaw {c.Yaw:0.##}): {s}"; }
            }
            Check(bad == 0, $"300 random cuts (box / wedge / 12-sided, on and off the grid, turned; mixed block sizes, bent blocks, paint, tiling, nudge): {ok} sound, {refused} refused ({string.Join(", ", why.Select(x => $"{x.Value} {x.Key}"))}), {bad} wrong{(firstBad != null ? " -- " + firstBad : "")}");
            Console.WriteLine($"  (slowest plan {worstMs:0.0} ms, {slowest})");
        }

        // carve, move the cutter, carve again across the first cut's solids (B3 on those, B4 on the blocks), then undo all
        static void Chains()
        {
            var rng = new Random(1128);
            int ok = 0, refused = 0, bad = 0;
            string? firstBad = null;
            for (int i = 0; i < 60; i++)
            {
                BlockWorld w = RandomWorld(rng);
                byte[] start = w.Snapshot();
                MapMarker c = RandomCutter(rng);
                BlockCarve.Plan p1 = BlockCarve.Make(w, c);
                if (p1.Why != null || !p1.Any) { refused++; continue; }
                BlockCarve.Apply(w, p1);
                var solids = new List<MapMarker>(p1.Pieces);
                double beforeAll = BlockVolume(w) + solids.Sum(Vol);
                c.X += (float)(rng.NextDouble() - 0.5) * 2;
                c.Z += (float)(rng.NextDouble() - 0.5) * 2;
                // the second carve: the solids it overlaps (B3) and the blocks (B4), all or nothing
                var next = new List<MapMarker>();
                double inCut = 0;
                bool no = false;
                foreach (MapMarker s in solids)
                {
                    SolidCarve.Result r = SolidCarve.Carve(c, s, out List<MapMarker> pcs, out _);
                    if (r == SolidCarve.Result.Refused) { no = true; break; }
                    if (r == SolidCarve.Result.Miss) next.Add(s);
                    else { inCut += Shared(s, c); next.AddRange(pcs); }
                }
                BlockCarve.Plan p2 = BlockCarve.Make(w, c);
                if (no || p2.Why != null) { refused++; w.Restore(start); continue; }
                inCut += BlocksInCutter(w, c);
                BlockCarve.Apply(w, p2);
                next.AddRange(p2.Pieces);
                double after = BlockVolume(w) + next.Sum(Vol);
                double left = next.Sum(s => Shared(s, c)) + BlocksInCutter(w, c);
                string? s1 = null;
                for (int k = 0; k < next.Count && s1 == null; k++)
                    if (Closed(next[k].Faces!) is string why1) s1 = $"piece {k} of {next.Count} ({(p2.Pieces.Contains(next[k]) ? "from the blocks" : solids.Contains(next[k]) ? "a first-cut piece, missed" : "a first-cut piece carved again")}): {why1}";
                string parts = $"first cut {p1.Pieces.Count} pieces, second: {next.Count - p2.Pieces.Count} from solids, {p2.Pieces.Count} from blocks ({Says(p2)})";
                w.Restore(start);
                bool undone = w.Snapshot().SequenceEqual(start);
                if (Math.Abs(beforeAll - inCut - after) < 1e-3 && left < 1e-4 && s1 == null && undone) ok++;
                else { bad++; firstBad ??= $"chain {i}: volume {after:0.####} vs {beforeAll - inCut:0.####}, {left:0.######} inside the cutter, {s1 ?? "pieces sound"}, undone {undone}; {parts}"; }
            }
            Check(bad == 0, $"60 chains (carve, move the cutter, carve again across the first cut's solids, undo): {ok} sound, {refused} refused, {bad} wrong; the blocks byte for byte as at the start after undo{(firstBad != null ? " -- " + firstBad : "")}");
        }
    }
}
