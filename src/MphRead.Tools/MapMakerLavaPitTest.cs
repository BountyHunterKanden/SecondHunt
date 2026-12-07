using System;
using System.Collections.Generic;
using System.Linq;
using MphRecomp.Arenas.Editor;
using OpenTK.Mathematics;

namespace MphRead
{
    // -mmsurvey lavapit: BlockWorld.LavaPit (owner 2026-11-30 [6d34a35d]: "the 1x1 lava pit at the grid size im at now ...
    // just makes a hole with lava below it doesnt make a pit like the other pits", and the drawn pit: "have the slopes go
    // into the pit in whatever shape you draw"). On the new map's 2-unit floor: a pit at grid 4 units (thicker than the
    // floor) gets banks all round, filled down to the lava, like one at a grid finer than the floor; a drawn shape gets a
    // bank on every floor cell touching it with exactly its rim corners dropped; a cell squeezed between drawn cells joins
    // the pit; and the L pit's n x n is the same as drawing those cells.
    internal static class MapLavaPitTest
    {
        static int _fails;

        static void Check(bool ok, string what)
        {
            Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what);
            if (!ok) _fails++;
        }

        static string Units(int g) => g == 4 ? "1 unit" : $"{g * BlockWorld.Unit:0.##} units";

        const int Lava = 8;
        static readonly int Top = (int)((0 - BlockWorld.Origin.Y) / BlockWorld.Unit);   // the starter floor's top, in steps

        static Vector3i Cell(int g, int i, int k)
        {
            int x0 = (int)((0 - BlockWorld.Origin.X) / BlockWorld.Unit) / g * g, z0 = (int)((0 - BlockWorld.Origin.Z) / BlockWorld.Unit) / g * g;
            return new Vector3i(x0 + i * g, Top - g, z0 + k * g);
        }

        static double VolIn(BlockWorld w, Vector3i lo, int size) =>
            w.Leaves().Where(l => l.Leaf.Solid && l.Min.X >= lo.X && l.Min.Y >= lo.Y && l.Min.Z >= lo.Z
                && l.Min.X + l.Size <= lo.X + size && l.Min.Y + l.Size <= lo.Y + size && l.Min.Z + l.Size <= lo.Z + size)
                .Sum(l => BlockCarve.MeshVol(l.Leaf, l.Min, l.Size));

        // the pit's cells empty with a lava top under each; every floor cell touching it one block with exactly its rim corners
        // (a corner of a pit cell) dropped to the lava, the others at the floor's top. Returns what's wrong, null = all good
        static string? Shape(BlockWorld w, HashSet<(int I, int K)> pit, int g)
        {
            foreach ((int i, int k) in pit)
            {
                Vector3i p = Cell(g, i, k);
                if (VolIn(w, p, g) > 1e-6) return $"pit cell {i},{k} not dug";
                (BlockWorld.Cube b, _, _) = w.LeafAt(p - new Vector3i(0, g, 0));
                if (!b.Solid || b.Tex[3] != Lava) return $"no lava under {i},{k}";
            }
            bool Rim(int ci, int ck) => pit.Contains((ci, ck)) || pit.Contains((ci - 1, ck)) || pit.Contains((ci, ck - 1)) || pit.Contains((ci - 1, ck - 1));
            var ring = new HashSet<(int, int)>();
            foreach ((int i, int k) in pit)
            {
                for (int dx = -1; dx <= 1; dx++)
                {
                    for (int dz = -1; dz <= 1; dz++)
                    {
                        if (!pit.Contains((i + dx, k + dz))) ring.Add((i + dx, k + dz));
                    }
                }
            }
            foreach ((int i, int k) in ring)
            {
                Vector3i q = Cell(g, i, k);
                (BlockWorld.Cube c, Vector3i min, int size) = w.LeafAt(q);
                if (!c.Solid || size != g || min != q) return $"bank {i},{k} isn't one block (size {size}, solid {c.Solid})";
                for (int bx = 0; bx < 2; bx++)
                {
                    for (int bz = 0; bz < 2; bz++)
                    {
                        ushort e = c.Edges[BlockWorld.EdgeIndex(1, bz, bx)];
                        bool rim = Rim(i + bx, k + bz);
                        ushort want = rim ? (ushort)0 : BlockWorld.FullEdge;
                        if (e != want) return $"bank {i},{k} corner {bx},{bz}: edge {e:x4}, want {want:x4} (rim {rim})";
                    }
                }
            }
            return null;
        }

        static HashSet<(int, int)> Square(int n)
        {
            int lo = -(n - 1) / 2;
            var s = new HashSet<(int, int)>();
            for (int i = lo; i < lo + n; i++)
            {
                for (int k = lo; k < lo + n; k++) s.Add((i, k));
            }
            return s;
        }

        static string Leaves(BlockWorld w) => string.Join(";", w.Leaves().Where(l => l.Leaf.Solid)
            .Select(l => $"{l.Min}/{l.Size}/{string.Join(",", l.Leaf.Edges)}/{string.Join(",", l.Leaf.Tex)}").OrderBy(t => t, StringComparer.Ordinal));

        public static void Run()
        {
            _fails = 0;
            Console.WriteLine("lava pits (BlockWorld.LavaPit):");
            // the owner's case and the others, at a grid thicker than the floor (16 steps = 4 units, 8 = 2) and finer (4)
            foreach (int g in new[] { 16, 8, 4 })
            {
                foreach (int n in new[] { 1, 2, 3 })
                {
                    BlockWorld w = BlockWorld.Starter();
                    bool ok = w.LavaPit(Cell(g, 0, 0), g, n, Lava, TextureLibrary.Plain);
                    string? bad = ok ? Shape(w, Square(n), g) : "nothing dug";
                    Check(bad == null, $"L pit {n}x{n} at grid {Units(g)} on the 2-unit floor: dug, banks all round sloping to the lava{(bad != null ? ": " + bad : "")}");
                }
            }
            // drawn shapes: an S-bend, a ring with an island, and two cells with one squeezed between (joins the pit)
            var shapes = new (string Name, (int, int)[] Cells, (int, int)[] Want)[]
            {
                ("an S-bend", new[] { (0, 0), (1, 0), (1, 1), (1, 2), (2, 2), (3, 2), (3, 3) }, Array.Empty<(int, int)>()),
                ("an L", new[] { (0, 0), (1, 0), (2, 0), (2, 1), (2, 2) }, Array.Empty<(int, int)>()),
                ("two cells a cell apart", new[] { (0, 0), (2, 0) }, new[] { (1, 0) }),
                ("a ring round one cell", new[] { (0, 0), (1, 0), (2, 0), (0, 1), (2, 1), (0, 2), (1, 2), (2, 2) }, new[] { (1, 1) }),
            };
            foreach (int g in new[] { 16, 4 })
            {
                foreach ((string name, (int, int)[] cells, (int, int)[] want) in shapes)
                {
                    BlockWorld w = BlockWorld.Starter();
                    bool ok = w.LavaPit(cells.Select(c => Cell(g, c.Item1, c.Item2)), g, Lava, TextureLibrary.Plain);
                    var pit = new HashSet<(int, int)>(cells.Concat(want));
                    string? bad = ok ? Shape(w, pit, g) : "nothing dug";
                    Check(bad == null, $"drawn pit, {name}, grid {Units(g)}: banks follow the shape{(want.Length > 0 ? " (the squeezed cell joins)" : "")}{(bad != null ? ": " + bad : "")}");
                }
            }
            // the L pit = drawing its cells
            {
                bool same = true;
                foreach (int g in new[] { 16, 4 })
                {
                    BlockWorld a = BlockWorld.Starter(), b = BlockWorld.Starter();
                    a.LavaPit(Cell(g, 0, 0), g, 3, Lava, TextureLibrary.Plain);
                    b.LavaPit(Square(3).Select(c => Cell(g, c.Item1, c.Item2)), g, Lava, TextureLibrary.Plain);
                    same &= Leaves(a) == Leaves(b);
                }
                Check(same, "an L pit is the same blocks as drawing its cells");
            }
            // nothing to dig (off the world): false, world untouched
            {
                BlockWorld w = BlockWorld.Starter();
                string before = Leaves(w);
                bool ok = w.LavaPit(new[] { new Vector3i(-64, 0, 0) }, 16, Lava);
                Check(!ok && Leaves(w) == before, "a pit off the world digs nothing");
            }
            Console.WriteLine(_fails == 0 ? "lavapit: all ok" : $"lavapit: {_fails} FAILED");
        }
    }
}
