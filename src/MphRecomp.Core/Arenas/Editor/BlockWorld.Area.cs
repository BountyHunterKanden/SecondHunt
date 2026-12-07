using System;
using System.Collections.Generic;
using OpenTK.Mathematics;

namespace MphRecomp.Arenas.Editor
{
    // Area edits (owner 2026-10-30: "a way to draw a custom grid to raise or create multiple blocks at once"), Sauerbraten's
    // drag selection: a box of grid-g cells, min and max the corner cells (inclusive, in steps). Each edit merges once at
    // the end instead of once per cell, so a big area stays quick.
    public sealed partial class BlockWorld
    {
        // the cells of the box, min corners
        public static IEnumerable<Vector3i> Cells(Vector3i min, Vector3i max, int g)
        {
            for (int z = min.Z; z <= max.Z; z += g)
            {
                for (int y = min.Y; y <= max.Y; y += g)
                {
                    for (int x = min.X; x <= max.X; x += g) yield return new Vector3i(x, y, z);
                }
            }
        }

        // every cell solid (tex: their faces) or empty; the number of cells inside the world
        public int FillArea(Vector3i min, Vector3i max, int g, bool solid, int tex = 0)
        {
            int n = 0;
            foreach (Vector3i p in Cells(min, max, g))
            {
                if (!InWorld(p, g)) continue;
                SetSolid(p, g, solid, merge: false, tex: tex);
                n++;
            }
            if (n > 0) MergeAll();
            return n;
        }

        // PaintCell over the box: face (a, s) of every cell, or all six (a < 0). keep(old texture): faces left as they are
        // (owner 2026-11-06: painting the walls painted over the window's glass). hill: a floor box also paints the bent
        // blocks a warp raised above it in each column (or sank below it), so one click paints a whole hill or dip.
        public bool PaintArea(Vector3i min, Vector3i max, int g, int a, int s, int tex, Func<int, bool>? keep = null, bool hill = false)
        {
            bool any = false;
            void Edit(Cube c, int f)
            {
                if (keep == null || !keep(c.Tex[f])) c.Tex[f] = (byte)tex;
            }
            foreach (Vector3i p in Cells(min, max, g))
            {
                any |= EditCell(p, g, a, s, Edit, merge: false);
                if (!hill) continue;
                // up the column while solid: a warp stacks whole blocks under each column's bent top. Only a column that
                // ends in hill is painted; a flat-topped pillar standing in the box keeps its paint.
                int up = 0;
                while (up < 16 && InWorld(p + new Vector3i(0, (up + 1) * g, 0), g) && LeafAt(p + new Vector3i(0, (up + 1) * g, 0)).Leaf.Solid) up++;
                if (up > 0 && Hill(p + new Vector3i(0, up * g, 0), g))
                {
                    for (int n = 1; n <= up; n++) any |= EditCell(p + new Vector3i(0, n * g, 0), g, a, s, Edit, merge: false);
                }
                if (LeafAt(p).Leaf.Solid) continue;
                for (int n = 1; n <= 16; n++)
                {
                    Vector3i q = p - new Vector3i(0, n * g, 0);
                    if (!InWorld(q, g)) break;
                    if (!LeafAt(q).Leaf.Solid) continue;
                    if (Bent(q, g)) any |= EditCell(q, g, a, s, Edit, merge: false);
                    break;
                }
            }
            if (any) MergeAll();
            return any;
        }

        // survey batch 1 (texture replace): every solid face whose texture matches(texture, face) gets tex; the number of
        // faces changed
        public int ReplaceFaces(Func<byte, int, bool> matches, int tex)
        {
            int n = 0;
            foreach ((Cube c, _, _) in Leaves())
            {
                if (!c.Solid) continue;
                for (int f = 0; f < 6; f++)
                {
                    if (!matches(c.Tex[f], f)) continue;
                    c.Tex[f] = (byte)tex;
                    n++;
                }
            }
            if (n > 0)
            {
                MergeAll();
                Version++;
            }
            return n;
        }

        // a solid cell that isn't a whole block: a warp's slope, a ramp, a pushed face
        public bool Bent(Vector3i p, int g)
        {
            (Cube leaf, _, int size) = LeafAt(p);
            return leaf.Solid && (size < g || !leaf.IsFull);
        }

        // part of a warped hill: bent, or a whole block beside a bent one (a hill's peak column comes out whole)
        public bool Hill(Vector3i p, int g)
        {
            if (!InWorld(p, g) || !LeafAt(p).Leaf.Solid) return false;
            if (Bent(p, g)) return true;
            foreach (Vector3i d in new[] { new Vector3i(g, 0, 0), new Vector3i(-g, 0, 0), new Vector3i(0, 0, g), new Vector3i(0, 0, -g) })
            {
                if (InWorld(p + d, g) && Bent(p + d, g)) return true;
            }
            return false;
        }

        // PushFace over the box: every cell's face (a, s) a step in or out
        public bool PushArea(Vector3i min, Vector3i max, int g, int a, int s, bool inward)
        {
            bool any = false;
            foreach (Vector3i p in Cells(min, max, g))
            {
                if (InWorld(p, g)) any |= PushFace(p, g, a, s, inward, merge: false);
            }
            if (any) MergeAll();
            return any;
        }
    }
}
