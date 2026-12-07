using System;
using System.Collections.Generic;
using System.Linq;
using MphRecomp.Arenas.Editor;
using OpenTK.Mathematics;
using Cube = MphRecomp.Arenas.Editor.BlockWorld.Cube;

namespace MphRead
{
    // -mmsurvey blocksplit: BlockWorld.SplitLeaf (owner 2026-11-29 [6d34a35d]: "i put a small ramp with the ramp tool on a
    // ramp i built by hand with cubes ... it made a large cube on the ramp i built by hand"). A bent block split into
    // eighths (an edit at a smaller grid inside it) must keep its shape: each eighth's volume = the block's hull inside that
    // eighth's box. Exact for every ramp and steep ramp the tool makes (one and two splits deep) and for angled edges
    // pushed 4 or 8 times (the volume check itself is good to about 0.01% of an eighth); other pushes and randomly bent
    // blocks lose a sliver where an eighth would need more than 8 corners, and the worst is printed and held small. Then the owner's case in a world:
    // a small ramp placed on the slope of a big one leaves the rest of the big block sloped.
    internal static class MapBlockSplitTest
    {
        static int _fails;

        static void Check(bool ok, string what)
        {
            Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what);
            if (!ok) _fails++;
        }

        // a node's volume as drawn: its leaves' (an eighth may come out split further where one block can't hold its part)
        static double NodeVol(Cube c, Vector3i min, int size)
        {
            if (c.Children == null) return c.Solid ? BlockCarve.MeshVol(c, min, size) : 0;
            double v = 0;
            int h = size / 2;
            for (int i = 0; i < 8; i++) v += NodeVol(c.Children[i], min + new Vector3i(i & 1, (i >> 1) & 1, (i >> 2) & 1) * h, h);
            return v;
        }

        // the world's solid leaves inside the box at lo, size steps a side
        static double VolIn(BlockWorld w, Vector3i lo, int size) =>
            w.Leaves().Where(l => l.Leaf.Solid && l.Min.X >= lo.X && l.Min.Y >= lo.Y && l.Min.Z >= lo.Z
                && l.Min.X + l.Size <= lo.X + size && l.Min.Y + l.Size <= lo.Y + size && l.Min.Z + l.Size <= lo.Z + size)
                .Sum(l => BlockCarve.MeshVol(l.Leaf, l.Min, l.Size));

        static double Vol(MapMarker m) => SolidMesher.Volume(SolidMesher.Polygons(m.Faces!));

        static Cube Copy(Cube c)
        {
            var k = new Cube { Solid = c.Solid };
            Array.Copy(c.Edges, k.Edges, 12);
            Array.Copy(c.Tex, k.Tex, 6);
            return k;
        }

        // the worst |eighth's volume - the hull inside its box| over the eighths, as a share of an eighth's box; depth 2
        // splits each eighth again. -1: the block's hull couldn't be made
        static double SplitError(Cube leaf, Vector3i min, int size, int depth)
        {
            MapMarker? hull = BlockCarve.LeafSolid(leaf, min, size, out double mv);
            if (mv < 1e-9) return 0;
            if (hull == null) return -1;
            Cube c = Copy(leaf);
            return Worst(c, hull, min, size, depth);
        }

        static double Worst(Cube c, MapMarker hull, Vector3i min, int size, int depth)
        {
            BlockWorld.SplitLeaf(c);
            int h = size / 2;
            double worst = 0, box = Math.Pow(h * BlockWorld.Unit, 3);
            for (int i = 0; i < 8; i++)
            {
                Cube k = c.Children![i];
                var kmin = min + new Vector3i(i & 1, (i >> 1) & 1, (i >> 2) & 1) * h;
                if (depth > 1 && k.Solid && k.Children == null && h >= 2)
                {
                    worst = Math.Max(worst, Worst(k, hull, kmin, h, depth - 1));
                    continue;
                }
                double got = NodeVol(k, kmin, h);
                MapMarker cell = BlockCarve.BoxSolid(kmin, kmin + new Vector3i(h, h, h), k);
                double want = SolidCarve.SharedVolume(hull.Faces!, SolidCarve.CutterIn(cell, hull));
                worst = Math.Max(worst, Math.Abs(got - want) / box);
            }
            return worst;
        }

        public static int Run()
        {
            _fails = 0;
            Console.WriteLine("splitting bent blocks (SplitLeaf):");
            var origin = new Vector3i(BlockWorld.Size / 2, BlockWorld.Size / 2, BlockWorld.Size / 2);
            // every ramp the tool makes: slopes 1-8 long and steep 2-4, both axes and ways, grids 2 to 16 units
            int ramps = 0;
            double rampWorst = 0;
            foreach (int g in new[] { 8, 16, 32, 64 })
            {
                foreach ((int rise, int len) in new[] { (4, 1), (3, 1), (2, 1), (1, 1), (1, 2), (1, 3), (1, 4), (1, 6), (1, 8) })
                {
                    foreach (int axis in new[] { 0, 2 })
                    {
                        foreach (int dir in new[] { 1, -1 })
                        {
                            var w = new BlockWorld();
                            w.Ramp(origin, g, axis, dir, len, 1, 0, 0, rise);
                            foreach ((Cube leaf, Vector3i m, int sz) in w.Leaves().Where(l => l.Leaf.Solid && !l.Leaf.IsFull).ToList())
                            {
                                foreach (int depth in new[] { 1, 2 })
                                {
                                    double e = SplitError(leaf, m, sz, depth);
                                    ramps++;
                                    rampWorst = e < 0 ? double.MaxValue : Math.Max(rampWorst, e);
                                }
                            }
                        }
                    }
                }
            }
            Check(rampWorst < 1e-3, $"{ramps} ramp blocks split once and twice keep their shape (worst {rampWorst:P4} of an eighth)");

            // an angled edge (Ctrl+wheel at a side's middle) and an angled corner, pushed 1-8 times. Exact when the slope
            // meets the eighths' middle line at a step (4 and 8 pushes); otherwise the eighth below that line holds one
            // corner more than a block has, and it loses the thin sliver it can't hold (an eighth has 8 corners)
            double edgeExact = 0, edge1 = 0, edge2 = 0, corner1 = 0, corner2 = 0;
            for (int n = 1; n <= 8; n++)
            {
                foreach (bool edge in new[] { true, false })
                {
                    var w = new BlockWorld();
                    w.SetSolid(origin, 16, true);
                    int[] fc = BlockMesher.FaceCorners(1, 1);
                    int[] which = edge ? new[] { fc[0], fc[1] } : new[] { fc[0] };
                    for (int k = 0; k < n; k++) w.PushCorners(origin, 16, 1, 1, which, true);
                    (Cube leaf, Vector3i m, int sz) = w.LeafAt(origin);
                    double e1 = SplitError(leaf, m, sz, 1), e2 = SplitError(leaf, m, sz, 2);
                    if (e1 < 0 || e2 < 0) (e1, e2) = (double.MaxValue, double.MaxValue);
                    if (n % 4 == 0) edgeExact = Math.Max(edgeExact, Math.Max(e1, e2));
                    if (edge) (edge1, edge2) = (Math.Max(edge1, e1), Math.Max(edge2, e2));
                    else (corner1, corner2) = (Math.Max(corner1, e1), Math.Max(corner2, e2));
                }
            }
            Check(edgeExact < 1e-3, $"angled top edges and corners pushed 4 or 8 times split keep their shape exactly (worst {edgeExact:P4})");
            Check(edge1 < 0.09 && corner1 < 0.09, $"angled top edges / corners (1-8 pushes) split once: worst {edge1:P2} / {corner1:P2} of an eighth (the sliver an eighth can't hold)");
            Check(edge2 < 0.25 && corner2 < 0.25, $"... split twice: worst {edge2:P2} / {corner2:P2} of an eighth's eighth");

            // randomly bent blocks, as BlockCarve's hull check makes them
            var rng = new Random(20261129);
            int random = 0, failed = 0;
            double randomWorst = 0, sum = 0;
            for (int i = 0; i < 4000; i++)
            {
                var w = new BlockWorld();
                int size = 8 << rng.Next(3);
                w.SetSolid(origin, size, true);
                int pushes = 1 + rng.Next(8);
                for (int k = 0; k < pushes; k++)
                {
                    int a = rng.Next(3), s = rng.Next(2);
                    int[] fc = BlockMesher.FaceCorners(a, s);
                    int[] which = rng.Next(2) == 0 ? new[] { fc[rng.Next(4)] } : new[] { fc[rng.Next(4)], fc[(rng.Next(4) + 1) % 4] };
                    w.PushCorners(origin, size, a, s, which, rng.Next(5) != 0);
                }
                (Cube leaf, Vector3i m, int sz) = w.LeafAt(origin);
                if (!leaf.Solid || leaf.IsFull) continue;
                double e = SplitError(leaf, m, sz, 1);
                if (e < 0) { failed++; continue; }
                random++;
                sum += e;
                randomWorst = Math.Max(randomWorst, e);
            }
            Check(failed == 0 && randomWorst < 0.10, $"{random} randomly bent blocks split: mean {sum / Math.Max(1, random):P2}, worst {randomWorst:P2} of an eighth off their hull (was: the eighths came out whole); {failed} hulls failed");

            // the owner's case: a 4-unit ramp (grid 16), then a 2-unit ramp (grid 8) on its slope: the big block's other
            // eighths keep the slope (before: a whole cube with a notch where the small ramp went)
            {
                var w = new BlockWorld();
                w.Ramp(origin, 16, 0, 1, 1, 1, 0, 0, 1);
                MapMarker hull = BlockCarve.LeafSolid(w.LeafAt(origin).Leaf, origin, 16, out _)!;
                double bigBefore = Vol(hull);
                // the small ramp on the slope: low end in the upper eighth over the slope's low half
                var small = origin + new Vector3i(0, 8, 0);
                w.Ramp(small, 8, 0, 1, 1, 1, 0, 0, 1);
                double others = 0, want = 0, box8 = Math.Pow(8 * BlockWorld.Unit, 3);
                int wrongCubes = 0;
                for (int i = 0; i < 8; i++)
                {
                    var kmin = origin + new Vector3i(i & 1, (i >> 1) & 1, (i >> 2) & 1) * 8;
                    if (kmin == small) continue;
                    (Cube k, Vector3i km, int ks) = w.LeafAt(kmin);
                    double got = VolIn(w, kmin, 8);
                    double inside = SolidCarve.SharedVolume(hull.Faces!, SolidCarve.CutterIn(BlockCarve.BoxSolid(kmin, kmin + new Vector3i(8, 8, 8), k), hull));
                    others += got;
                    want += inside;
                    if (ks == 8 && k.Solid && k.IsFull && inside < box8 * 0.999) wrongCubes++;   // a whole cube where the slope isn't full
                }
                Check(Math.Abs(others - want) < 1e-3 * box8 && wrongCubes == 0,
                    $"small ramp on a big ramp: the big block's other eighths hold {others:0.###} cubic units of its slope (want {want:0.###}, the whole block {bigBefore:0.###}); whole cubes where the slope isn't full: {wrongCubes}");
            }

            // copying at a smaller grid inside a big ramp (BlockWorld.Peek, the clip copy) takes each eighth's part of the
            // slope, the same as splitting it (until 2026-11-29: a whole block)
            {
                var w = new BlockWorld();
                w.Ramp(origin, 16, 0, 1, 1, 1, 0, 0, 1);
                MapMarker hull = BlockCarve.LeafSolid(w.LeafAt(origin).Leaf, origin, 16, out _)!;
                double worst = 0, box8 = Math.Pow(8 * BlockWorld.Unit, 3);
                for (int i = 0; i < 8; i++)
                {
                    var kmin = origin + new Vector3i(i & 1, (i >> 1) & 1, (i >> 2) & 1) * 8;
                    Cube k = w.Peek(kmin, 8);
                    double want = SolidCarve.SharedVolume(hull.Faces!, SolidCarve.CutterIn(BlockCarve.BoxSolid(kmin, kmin + new Vector3i(8, 8, 8), k), hull));
                    worst = Math.Max(worst, Math.Abs(NodeVol(k, kmin, 8) - want) / box8);
                }
                Check(worst < 1e-3 && w.LeafAt(origin).Size == 16, $"copying eighths of a big ramp takes its slope (worst {worst:P4} of an eighth), the world left unsplit");
            }

            Console.WriteLine(_fails == 0 ? "blocksplit: all ok" : $"blocksplit: {_fails} FAILED");
            return _fails;
        }
    }
}
