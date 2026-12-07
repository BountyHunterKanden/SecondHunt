using System;
using System.Collections.Generic;
using OpenTK.Mathematics;

namespace MphRecomp.Arenas.Editor
{
    // MAP MAKER brush tools B4 "carve blocks" (docs/MAP_EDITOR.md 4c, owner GO 2026-11-28 [44a67de5]): the block side of a
    // carve (the plan is BlockCarve). Built on the wall sockets' way of emptying (BlockWorld.Socket.cs Carve: SetSolid
    // empty with merge off, then one MergeAll) and BlocksIn's tree walk (MapEditorScreen.Carve.cs), not a third way.
    public sealed partial class BlockWorld
    {
        // the solid leaves overlapping the box lo .. hi (steps, hi exclusive), walking only the nodes that meet it
        public List<(Cube Leaf, Vector3i Min, int Size)> SolidLeavesIn(Vector3i lo, Vector3i hi)
        {
            var list = new List<(Cube, Vector3i, int)>();
            var stack = new Stack<(Cube C, Vector3i M, int S)>();
            stack.Push((Root, Vector3i.Zero, Size));
            while (stack.Count > 0)
            {
                (Cube c, Vector3i m, int s) = stack.Pop();
                if (m.X >= hi.X || m.Y >= hi.Y || m.Z >= hi.Z || m.X + s <= lo.X || m.Y + s <= lo.Y || m.Z + s <= lo.Z) continue;
                if (c.Children == null)
                {
                    if (c.Solid) list.Add((c, m, s));
                    continue;
                }
                int h = s / 2;
                for (int i = 0; i < 8; i++) stack.Push((c.Children[i], m + new Vector3i(i & 1, (i >> 1) & 1, i >> 2) * h, h));
            }
            return list;
        }

        // empties every cell inside the box lo .. hi (steps, hi exclusive): whole aligned cubes inside it at once, the
        // leaves across its edge split (At copies their paint to the parts left). No merge (the caller merges once).
        // Only for boxes of whole (unbent) blocks: a bent leaf is left to SplitLeaf's cut eighths (until 2026-11-29 they came out whole).
        public void EmptyBox(Vector3i lo, Vector3i hi) => EmptyIn(Vector3i.Zero, Size, lo, hi);

        void EmptyIn(Vector3i m, int s, Vector3i lo, Vector3i hi)
        {
            if (m.X >= hi.X || m.Y >= hi.Y || m.Z >= hi.Z || m.X + s <= lo.X || m.Y + s <= lo.Y || m.Z + s <= lo.Z) return;
            (Cube leaf, _, int ls) = LeafAt(m);
            if (ls >= s && !leaf.Solid) return;   // already empty
            if (m.X >= lo.X && m.Y >= lo.Y && m.Z >= lo.Z && m.X + s <= hi.X && m.Y + s <= hi.Y && m.Z + s <= hi.Z)
            {
                SetSolid(m, s, false, merge: false);
                return;
            }
            int h = s / 2;
            for (int i = 0; i < 8; i++) EmptyIn(m + new Vector3i(i & 1, (i >> 1) & 1, i >> 2) * h, h, lo, hi);
        }

        // after a carve's EmptyBox / SetSolid writes: merge once, one version bump
        public void CarveDone()
        {
            MergeAll();
            Version++;
        }
    }
}
