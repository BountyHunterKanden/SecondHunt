using System;
using System.Linq;
using MphRecomp.Arenas.Editor;
using OpenTK.Mathematics;

namespace MphRead
{
    // -mmsurvey window: BlockWorld.Window, the G window (owner 2026-11-30 [6d34a35d]: "i noticed the glass is wider than the
    // thin wall can we make the glass be adjustable and default the thickness of the wall its placed on"). A wall 1 unit thick
    // built of blocks on the starter floor, windowed at a 4-unit grid: by default the glass is the wall's own blocks (same
    // volume, nothing added in front or behind); a wall off the grid (in the far half of the cell) takes a window too (it got
    // "no wall there" before); a set thickness clears the wall there and puts a slab that thick in its middle; a wall thicker
    // than 8 cells is still refused; a whole-cell wall at its own grid comes out as before.
    internal static class MapWindowTest
    {
        static int _fails;

        static void Check(bool ok, string what)
        {
            Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what);
            if (!ok) _fails++;
        }

        const int Glass = 61;
        static readonly int Top = (int)((0 - BlockWorld.Origin.Y) / BlockWorld.Unit);
        static readonly int X0 = (int)((0 - BlockWorld.Origin.X) / BlockWorld.Unit) / 16 * 16, Z0 = (int)((0 - BlockWorld.Origin.Z) / BlockWorld.Unit) / 16 * 16;

        // a wall 16 steps wide (x) and tall, from z0 to z0 + thick, of blocks `size` steps big
        static BlockWorld Wall(int z0, int thick, int size)
        {
            BlockWorld w = BlockWorld.Starter();
            for (int x = X0; x < X0 + 16; x += size)
            {
                for (int y = Top; y < Top + 16; y += size)
                {
                    for (int z = z0; z < z0 + thick; z += size) w.SetSolid(new Vector3i(x, y, z), size, true, false, TextureLibrary.Plain);
                }
            }
            w.MergeAll();
            return w;
        }

        static double Vol(BlockWorld w, Func<BlockWorld.Cube, bool> which) =>
            w.Leaves().Where(l => l.Leaf.Solid && which(l.Leaf)).Sum(l => BlockCarve.MeshVol(l.Leaf, l.Min, l.Size));

        static readonly double Floor = Vol(BlockWorld.Starter(), _ => true);
        static double U3(int steps3) => steps3 * BlockWorld.Unit * BlockWorld.Unit * BlockWorld.Unit;   // MeshVol is in units

        static bool IsGlass(BlockWorld.Cube c) => c.Tex.All(t => t == Glass);

        // the glass's extent along z (steps)
        static (double Lo, double Hi) GlassZ(BlockWorld w)
        {
            var g = w.Leaves().Where(l => l.Leaf.Solid && IsGlass(l.Leaf)).ToList();
            if (g.Count == 0) return (0, 0);
            double lo = double.MaxValue, hi = double.MinValue;
            foreach ((BlockWorld.Cube c, Vector3i min, int size) in g)
            {
                for (int bu = 0; bu < 2; bu++)
                {
                    for (int bv = 0; bv < 2; bv++)
                    {
                        ushort e = c.Edges[BlockWorld.EdgeIndex(2, bu, bv)];
                        lo = Math.Min(lo, min.Z + (e & 0xff) * size / (double)BlockWorld.Steps);
                        hi = Math.Max(hi, min.Z + (e >> 8) * size / (double)BlockWorld.Steps);
                    }
                }
            }
            return (lo, hi);
        }

        public static void Run()
        {
            _fails = 0;
            Console.WriteLine("G windows (BlockWorld.Window):");
            Vector3i aim = new(X0, Top, Z0);   // the 4-unit cell holding the wall's front face (aimed from -z: axis 2, side 0)
            foreach ((string name, int z0) in new[] { ("in the near half of the cell", Z0 + 4), ("off the grid, in the far half", Z0 + 8) })
            {
                BlockWorld w = Wall(z0, 4, 4);
                double before = Vol(w, _ => true), wall = before - Floor;
                bool ok = w.Window(aim, 16, 2, 0, 1, 1, Glass);
                double glass = Vol(w, IsGlass), after = Vol(w, _ => true);
                (double lo, double hi) = GlassZ(w);
                Check(ok && Math.Abs(glass - wall) < 1e-6 && Math.Abs(after - before) < 1e-6 && lo == z0 && hi == z0 + 4,
                    $"a 1-unit block wall {name}, window at a 4-unit grid: glass as thick as the wall (glass {glass}, wall {wall}, z {lo}..{hi}, want {z0}..{z0 + 4})");
            }
            foreach (int thick in new[] { 1, 2, 8 })
            {
                BlockWorld w = Wall(Z0 + 4, 4, 4);
                                bool ok = w.Window(aim, 16, 2, 0, 1, 1, Glass, thick);
                double glass = Vol(w, IsGlass), left = Vol(w, c => !IsGlass(c)) - Floor;
                (double lo, double hi) = GlassZ(w);
                double mid = Z0 + 6;
                Check(ok && Math.Abs(glass - U3(16 * 16 * thick)) < 1e-6 && Math.Abs(left) < 1e-6 && Math.Abs(lo - (mid - thick / 2.0)) < 0.51 && Math.Abs(hi - lo - thick) < 1e-6,
                    $"glass {thick * BlockWorld.Unit:0.##} units thick: the wall there cleared, a slab that thick in its middle (glass {glass}, want {U3(16 * 16 * thick)}; wall left {left}; z {lo}..{hi})");
            }
            {
                BlockWorld w = Wall(Z0, 16 * 9, 16);
                Check(w.WindowTooThick(aim, 16, 2, 0, 1, 1) > 0, "a wall 9 cells thick is still too thick for a window");
            }
            {
                BlockWorld w = Wall(Z0, 16, 16);
                bool ok = w.Window(aim, 16, 2, 0, 1, 1, Glass);
                Check(ok && Math.Abs(Vol(w, IsGlass) - U3(16 * 16 * 16)) < 1e-6, "a whole-cell wall at its own grid: one whole glass cell, as before");
            }
            {
                BlockWorld w = BlockWorld.Starter();
                string before = string.Join(";", w.Leaves().Where(l => l.Leaf.Solid).Select(l => $"{l.Min}/{l.Size}"));
                bool ok = w.Window(new Vector3i(X0, Top + 32, Z0), 16, 2, 0, 1, 1, Glass);
                Check(!ok && before == string.Join(";", w.Leaves().Where(l => l.Leaf.Solid).Select(l => $"{l.Min}/{l.Size}")), "no wall there: nothing changes");
            }
            Console.WriteLine(_fails == 0 ? "window: all ok" : $"window: {_fails} FAILED");
        }
    }
}
