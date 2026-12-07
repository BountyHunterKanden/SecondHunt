using System;
using OpenTK.Mathematics;

namespace MphRecomp.Arenas.Editor
{
    // Copy / paste, rotate / mirror and the warp brush (owner 2026-10-30: "sauerbraten also has copy and paste and scaling and
    // warping features"). A clip is a box of grid cells, each a deep copy of its node (a whole block, a dented one or a
    // split one with its smaller blocks). Corners are fractions of their cube, so a clip pasted on another grid comes out
    // scaled, as in Sauerbraten. Rotating and mirroring move whole subtrees: children, edges and faces are remapped.
    public sealed partial class BlockWorld
    {
        public sealed class Clip
        {
            public Vector3i Dims;          // cells along x, y, z
            public Cube[] Cells = Array.Empty<Cube>();   // index x + Dims.X * (y + Dims.Y * z)

            public int Index(int x, int y, int z) => x + Dims.X * (y + Dims.Y * z);

            public int Solid
            {
                get
                {
                    int n = 0;
                    foreach (Cube c in Cells) n += HasSolid(c) ? 1 : 0;
                    return n;
                }
            }
        }

        static bool HasSolid(Cube c)
        {
            if (c.Children == null) return c.Solid;
            foreach (Cube k in c.Children) if (HasSolid(k)) return true;
            return false;
        }

        public static Cube CloneCube(Cube c)
        {
            var r = new Cube { Solid = c.Solid };
            Array.Copy(c.Edges, r.Edges, 12);
            Array.Copy(c.Tex, r.Tex, 6);
            Array.Copy(c.Tile, r.Tile, 6);
            Array.Copy(c.Surf, r.Surf, 6);
            Array.Copy(c.Grip, r.Grip, 6);
            Array.Copy(c.Uv, r.Uv, 18);
            if (c.Children != null)
            {
                r.Children = new Cube[8];
                for (int i = 0; i < 8; i++) r.Children[i] = CloneCube(c.Children[i]);
            }
            return r;
        }

        // a copy of the node at (p, size) without splitting anything in the world: inside a bigger leaf, its part there as At
        // would split it (SplitLeaf: a bent block's part keeps its shape; until 2026-11-29 it came out whole)
        public Cube Peek(Vector3i p, int size)
        {
            Cube c = Root;
            int s = Size;
            Vector3i m = Vector3i.Zero;
            while (s > size && c.Children != null)
            {
                s /= 2;
                int ix = p.X >= m.X + s ? 1 : 0, iy = p.Y >= m.Y + s ? 1 : 0, iz = p.Z >= m.Z + s ? 1 : 0;
                m += new Vector3i(ix, iy, iz) * s;
                c = c.Children[ix + 2 * iy + 4 * iz];
            }
            Cube r = CloneCube(c);
            while (s > size)
            {
                SplitLeaf(r);
                s /= 2;
                int ix = p.X >= m.X + s ? 1 : 0, iy = p.Y >= m.Y + s ? 1 : 0, iz = p.Z >= m.Z + s ? 1 : 0;
                m += new Vector3i(ix, iy, iz) * s;
                r = r.Children![ix + 2 * iy + 4 * iz];
            }
            return r;
        }

        // the box of grid-g cells (min and max corner cells, inclusive) as a clip
        public Clip Copy(Vector3i min, Vector3i max, int g)
        {
            var clip = new Clip { Dims = (max - min) / g + Vector3i.One };
            clip.Cells = new Cube[clip.Dims.X * clip.Dims.Y * clip.Dims.Z];
            for (int z = 0; z < clip.Dims.Z; z++)
            {
                for (int y = 0; y < clip.Dims.Y; y++)
                {
                    for (int x = 0; x < clip.Dims.X; x++)
                    {
                        Vector3i p = min + new Vector3i(x, y, z) * g;
                        clip.Cells[clip.Index(x, y, z)] = InWorld(p, g) ? Peek(p, g) : new Cube();
                    }
                }
            }
            return clip;
        }

        // the clip with its min corner cell at p, each cell g steps (another grid than the copy's scales it). Empty cells of
        // the clip leave what is there (Sauerbraten pastes them too; ours keep the floor under a pasted pillar), unless
        // `whole`; the number of cells written
        public int Paste(Clip clip, Vector3i p, int g, bool whole = false)
        {
            int n = 0;
            for (int z = 0; z < clip.Dims.Z; z++)
            {
                for (int y = 0; y < clip.Dims.Y; y++)
                {
                    for (int x = 0; x < clip.Dims.X; x++)
                    {
                        Cube src = clip.Cells[clip.Index(x, y, z)];
                        Vector3i q = p + new Vector3i(x, y, z) * g;
                        if (!InWorld(q, g) || (!whole && !HasSolid(src))) continue;
                        Place(At(q, g), src, g);
                        n++;
                    }
                }
            }
            if (n > 0)
            {
                MergeAll();
                Version++;
            }
            return n;
        }

        // dst becomes a copy of src (a node of `size` steps); below one step a split node becomes one whole block
        static void Place(Cube dst, Cube src, int size)
        {
            dst.Solid = src.Solid;
            Array.Copy(src.Edges, dst.Edges, 12);
            Array.Copy(src.Tex, dst.Tex, 6);
            Array.Copy(src.Tile, dst.Tile, 6);
            Array.Copy(src.Surf, dst.Surf, 6);
            Array.Copy(src.Grip, dst.Grip, 6);
            Array.Copy(src.Uv, dst.Uv, 18);
            dst.Children = null;
            if (src.Children == null) return;
            if (size > 1)
            {
                dst.Children = new Cube[8];
                for (int i = 0; i < 8; i++)
                {
                    dst.Children[i] = new Cube();
                    Place(dst.Children[i], src.Children[i], size / 2);
                }
                return;
            }
            // the finest step: solid if most of it was, with the first solid part's faces
            int solid = 0;
            Cube? first = null;
            foreach (Cube k in src.Children)
            {
                if (!HasSolid(k)) continue;
                solid++;
                first ??= k;
            }
            dst.Solid = solid >= 4;
            Array.Fill(dst.Edges, FullEdge);
            if (first != null && first.Children == null)
            {
                Array.Copy(first.Tex, dst.Tex, 6);
                Array.Copy(first.Tile, dst.Tile, 6);
                Array.Copy(first.Surf, dst.Surf, 6);
                Array.Copy(first.Grip, dst.Grip, 6);
                Array.Copy(first.Uv, dst.Uv, 18);
            }
        }

        // ---- rotate / mirror: old axis a goes to new axis perm[a], flipped (x -> 1 - x on that axis) when flip[a] ----

        // a quarter turn about the vertical (seen from above, clockwise: x -> z, z -> -x)
        public static readonly (int[] Perm, bool[] Flip) TurnY = (new[] { 2, 1, 0 }, new[] { false, false, true });

        public static (int[] Perm, bool[] Flip) Mirror(int axis)
        {
            var flip = new bool[3];
            flip[axis] = true;
            return (new[] { 0, 1, 2 }, flip);
        }

        public static Clip Transform(Clip clip, int[] perm, bool[] flip)
        {
            var dims = new Vector3i();
            for (int a = 0; a < 3; a++) dims[perm[a]] = clip.Dims[a];
            var r = new Clip { Dims = dims, Cells = new Cube[clip.Cells.Length] };
            for (int z = 0; z < clip.Dims.Z; z++)
            {
                for (int y = 0; y < clip.Dims.Y; y++)
                {
                    for (int x = 0; x < clip.Dims.X; x++)
                    {
                        var o = new Vector3i(x, y, z);
                        var n = new Vector3i();
                        for (int a = 0; a < 3; a++) n[perm[a]] = flip[a] ? clip.Dims[a] - 1 - o[a] : o[a];
                        r.Cells[r.Index(n.X, n.Y, n.Z)] = TransformCube(clip.Cells[clip.Index(x, y, z)], perm, flip);
                    }
                }
            }
            return r;
        }

        public static Cube TransformCube(Cube c, int[] perm, bool[] flip)
        {
            var r = new Cube { Solid = c.Solid };
            for (int a = 0; a < 3; a++)
            {
                for (int s = 0; s < 2; s++)
                {
                    int f = a * 2 + s, nf = perm[a] * 2 + (flip[a] ? 1 - s : s);
                    r.Tex[nf] = c.Tex[f];
                    r.Tile[nf] = c.Tile[f];
                    r.Surf[nf] = c.Surf[f];
                    r.Grip[nf] = c.Grip[f];
                    for (int k = 0; k < 3; k++) r.Uv[nf * 3 + k] = c.Uv[f * 3 + k];
                }
                int u = (a + 1) % 3, v = (a + 2) % 3;
                for (int bu = 0; bu < 2; bu++)
                {
                    for (int bv = 0; bv < 2; bv++)
                    {
                        ushort e = c.Edges[EdgeIndex(a, bu, bv)];
                        int lo = e & 0xFF, hi = e >> 8;
                        if (flip[a]) (lo, hi) = (Steps - hi, Steps - lo);
                        // the edge's corner bits on the new axes
                        var bits = new int[3];
                        bits[perm[u]] = flip[u] ? 1 - bu : bu;
                        bits[perm[v]] = flip[v] ? 1 - bv : bv;
                        int na = perm[a], nu = (na + 1) % 3, nv = (na + 2) % 3;
                        r.Edges[EdgeIndex(na, bits[nu], bits[nv])] = Edge(lo, hi);
                    }
                }
            }
            if (c.Children != null)
            {
                r.Children = new Cube[8];
                for (int i = 0; i < 8; i++)
                {
                    int ni = 0;
                    for (int a = 0; a < 3; a++)
                    {
                        int b = (i >> a) & 1;
                        if (flip[a]) b = 1 - b;
                        ni |= b << perm[a];
                    }
                    r.Children[ni] = TransformCube(c.Children[i], perm, flip);
                }
            }
            return r;
        }

        // ---- stretch: a clip made k times longer along an axis (owner 2026-10-31: "can we stretch selected bodies or
        // pasted objects?") ----

        // the factors a stretch steps through: each divides Steps, so the pieces of a cell meet at whole steps
        public static readonly int[] StretchSteps = { 1, 2, 3, 4, 6, 8 };

        // every cell becomes k cells along each axis with k > 1. A dented block is cut into k slices along the axis and each
        // slice is the block's own shape there, stretched: a 45° ramp made twice as tall is one 2:1 slope over two cells,
        // not two ramps stacked
        public static Clip Stretch(Clip clip, Vector3i k)
        {
            for (int s = 0; s < 3; s++)
            {
                if (k[s] <= 1) continue;
                var dims = clip.Dims;
                dims[s] *= k[s];
                var r = new Clip { Dims = dims, Cells = new Cube[dims.X * dims.Y * dims.Z] };
                for (int z = 0; z < dims.Z; z++)
                {
                    for (int y = 0; y < dims.Y; y++)
                    {
                        for (int x = 0; x < dims.X; x++)
                        {
                            var t = new Vector3i(x, y, z);
                            var o = t;
                            o[s] = t[s] / k[s];
                            r.Cells[r.Index(x, y, z)] = StretchPiece(clip.Cells[clip.Index(o.X, o.Y, o.Z)], s, k[s], t[s] % k[s]);
                        }
                    }
                }
                clip = r;
            }
            return clip;
        }

        // slice i of k of a node along axis s, stretched to a whole node. A slice with a corner of the block inside it has
        // a bend no single block can draw (a 2-cell ramp made 3x taller: the slope crosses a cell's corner), so it is
        // split into 8 children, each its own part of the block, down to `depth` more levels
        static Cube StretchPiece(Cube c, int s, int k, int i, int depth = 3)
        {
            var r = new Cube();
            Array.Copy(c.Tex, r.Tex, 6);
            Array.Copy(c.Tile, r.Tile, 6);
            Array.Copy(c.Surf, r.Surf, 6);
            Array.Copy(c.Grip, r.Grip, 6);
            Array.Copy(c.Uv, r.Uv, 18);
            if (c.Children != null)
            {
                // the stretched node's halves along s are halves 2i and 2i + 1 of the k * 2 the old children make
                r.Children = new Cube[8];
                for (int n = 0; n < 8; n++)
                {
                    int h = 2 * i + Bit(n, s), src = h / k;
                    r.Children[n] = StretchPiece(c.Children[(n & ~(1 << s)) | src << s], s, k, h - src * k, depth);
                }
                return r;
            }
            if (!c.Solid) return r;
            var p = new Vector3[8];
            float smin = Steps, smax = 0;
            for (int n = 0; n < 8; n++)
            {
                p[n] = CornerSteps(c, n);
                smin = MathF.Min(smin, p[n][s]);
                smax = MathF.Max(smax, p[n][s]);
            }
            float lo = (float)Steps * i / k, hi = (float)Steps * (i + 1) / k;
            if (MathF.Min(hi, smax) - MathF.Max(lo, smin) <= 0) return r;   // the block doesn't reach this slice
            if (depth > 0 && Array.Exists(p, v => v[s] > lo && v[s] < hi))
            {
                // each child: half of the block along the other two axes, then half of this slice along s (slice 2i + b of 2k)
                r.Children = new Cube[8];
                int u = (s + 1) % 3, v = (s + 2) % 3;
                for (int n = 0; n < 8; n++)
                {
                    Cube part = StretchPiece(c, u, 2, Bit(n, u), depth - 1);
                    part = StretchPiece(part, v, 2, Bit(n, v), depth - 1);
                    r.Children[n] = StretchPiece(part, s, 2 * k, 2 * i + Bit(n, s), depth - 1);
                }
                return r;
            }
            var q = new int[8][];
            for (int n = 0; n < 8; n++)
            {
                q[n] = new int[3];
                float t = Math.Clamp((float)Steps * (i + Bit(n, s)) / k, smin, smax);
                q[n][s] = Math.Clamp((int)MathF.Round(t * k - Steps * i), 0, Steps);
                for (int a = 0; a < 3; a++)
                {
                    if (a == s) continue;
                    // the block's face across the third axis on this corner's side, cut at the slice's plane: its extent on a
                    int w = 3 - a - s;
                    (float amin, float amax) = FaceCut(p, a, s, w, Bit(n, w), t);
                    q[n][a] = (int)MathF.Round(Bit(n, a) == 0 ? amin : amax);
                }
            }
            r.Solid = true;
            for (int a = 0; a < 3; a++)
            {
                int u = (a + 1) % 3, v = (a + 2) % 3;
                for (int bu = 0; bu < 2; bu++)
                {
                    for (int bv = 0; bv < 2; bv++)
                    {
                        int c0 = bu << u | bv << v, c1 = c0 | 1 << a;
                        int e0 = q[c0][a], e1 = Math.Max(e0, q[c1][a]);
                        r.Edges[EdgeIndex(a, bu, bv)] = Edge(e0, e1);
                    }
                }
            }
            if (Collapsed(r))
            {
                r.Solid = false;
                Array.Fill(r.Edges, FullEdge);
            }
            return r;
        }

        // the four corners with bit bw on axis w, seen on the (a, s) plane, cut by the line s = t (moved onto the face when
        // the face doesn't reach it): the least and most a on the cut
        static (float Min, float Max) FaceCut(Vector3[] p, int a, int s, int w, int bw, float t)
        {
            var f = new Vector2[4];
            int m = 0;
            float fmin = Steps, fmax = 0;
            for (int n = 0; n < 8; n++)
            {
                if (Bit(n, w) != bw) continue;
                f[m++] = new Vector2(p[n][a], p[n][s]);
                fmin = MathF.Min(fmin, p[n][s]);
                fmax = MathF.Max(fmax, p[n][s]);
            }
            t = Math.Clamp(t, fmin, fmax);
            float lo = float.MaxValue, hi = float.MinValue;
            for (int x = 0; x < 4; x++)
            {
                if (f[x].Y == t)
                {
                    lo = MathF.Min(lo, f[x].X);
                    hi = MathF.Max(hi, f[x].X);
                }
                for (int y = x + 1; y < 4; y++)
                {
                    if ((f[x].Y - t) * (f[y].Y - t) >= 0) continue;
                    float at = f[x].X + (f[y].X - f[x].X) * (t - f[x].Y) / (f[y].Y - f[x].Y);
                    lo = MathF.Min(lo, at);
                    hi = MathF.Max(hi, at);
                }
            }
            return lo > hi ? (0, Steps) : (lo, hi);
        }

        // ---- warp: Sauerbraten's heightmap mode, a hill brush over a floor area ----

        // the ground over the box's footprint (each column's top block, found from the box's cells) rises (or sinks) by up
        // to `amount` 24ths of a cell in the middle, easing to nothing at the box's rim, so it bulges or dips smoothly. The
        // ground is one height field on the corner grid, shared by neighbouring columns so they meet without seams. A cube
        // only bends its top, so each column's four corners are kept inside one cell: where a slope would cross a cell
        // boundary inside one column, its high corners stop at that boundary (the slope steps up over the next columns).
        // Cells fill in under a rising column and empty over a sinking one; each column's top block keeps its faces.
        // Returns false when nothing moved (a 1-cell-wide box has no middle).
        // shape (E8 heightfield brush): Smooth eases to the rim, Round and Square lift a flat top inside a circle or the
        // whole box (the rim corners stay put either way, so the ground outside never tears).
        public const int ShapeSmooth = 0, ShapeRound = 1, ShapeSquare = 2;

        public bool Warp(Vector3i min, Vector3i max, int g, int amount, int shape = ShapeSmooth)
        {
            const int Reach = 16;
            if (Touch)
            {
                Note(new Vector3i(min.X, Math.Max(0, min.Y - Reach * g), min.Z), g);
                Note(new Vector3i(max.X, Math.Min(Size - g, max.Y + Reach * g), max.Z), g);
            }
            int nx = (max.X - min.X) / g + 1, nz = (max.Z - min.Z) / g + 1;
            float cx = nx / 2f, cz = nz / 2f;
            var top = new int[nx, nz];
            var low = new int[nx, nz];
            var height = new int[nx + 1, nz + 1];
            for (int i = 0; i <= nx; i++)
            {
                for (int k = 0; k <= nz; k++) height[i, k] = int.MinValue;
            }
            var col = new int[4];
            for (int i = 0; i < nx; i++)
            {
                for (int k = 0; k < nz; k++)
                {
                    var p = new Vector3i(min.X + i * g, min.Y, min.Z + k * g);
                    if (!ColumnHeights(p, g, Reach, out top[i, k], col))
                    {
                        top[i, k] = int.MinValue;
                        continue;
                    }
                    low[i, k] = int.MaxValue;
                    for (int c = 0; c < 4; c++)
                    {
                        ref int h = ref height[i + (c & 1), k + (c >> 1)];
                        h = Math.Max(h, col[c]);
                        low[i, k] = Math.Min(low[i, k], col[c]);
                    }
                }
            }
            bool any = false;
            for (int i = 0; i <= nx; i++)
            {
                for (int k = 0; k <= nz; k++)
                {
                    if (height[i, k] == int.MinValue) continue;
                    float dx = (i - cx) / cx, dz = (k - cz) / cz;
                    float d = shape == ShapeSquare ? MathF.Max(MathF.Abs(dx), MathF.Abs(dz)) : MathF.Sqrt(dx * dx + dz * dz);
                    if (d >= 1 - 1e-4f) continue;
                    int delta = shape == ShapeSmooth ? (int)MathF.Round(amount * (1 + MathF.Cos(MathF.PI * d)) / 2) : amount;
                    if (delta == 0) continue;
                    height[i, k] = Math.Clamp(height[i, k] + delta, 1, Size / g * Steps);
                    any = true;
                }
            }
            if (!any) return false;
            // each column's corners into one cell: the cell its lowest corner stands in; higher corners stop at its top.
            // Lowering a shared corner can lower another column's lowest corner, so repeat until nothing changes.
            var cell = new int[nx, nz];
            for (int pass = 0, changed = 1; changed > 0 && pass < 64; pass++)
            {
                changed = 0;
                for (int i = 0; i < nx; i++)
                {
                    for (int k = 0; k < nz; k++)
                    {
                        if (top[i, k] == int.MinValue) continue;
                        int lowest = int.MaxValue;
                        for (int c = 0; c < 4; c++) lowest = Math.Min(lowest, height[i + (c & 1), k + (c >> 1)]);
                        cell[i, k] = lowest / Steps;
                        int cap = (cell[i, k] + 1) * Steps;
                        for (int c = 0; c < 4; c++)
                        {
                            ref int h = ref height[i + (c & 1), k + (c >> 1)];
                            if (h > cap)
                            {
                                h = cap;
                                changed++;
                            }
                        }
                    }
                }
            }
            for (int i = 0; i < nx; i++)
            {
                for (int k = 0; k < nz; k++)
                {
                    if (top[i, k] == int.MinValue) continue;
                    var p = new Vector3i(min.X + i * g, min.Y, min.Z + k * g);
                    for (int c = 0; c < 4; c++) col[c] = height[i + (c & 1), k + (c >> 1)];
                    WriteColumn(p, g, Math.Min(low[i, k] / Steps, cell[i, k]), Math.Max(top[i, k], cell[i, k]), cell[i, k], col,
                        Peek(new Vector3i(p.X, top[i, k] * g, p.Z), g));
                }
            }
            MergeAll();
            Version++;
            return true;
        }

        // the heightfield brush (E8): Warp over a square of `radius` cells each way round the aimed floor cell, with no area
        // needed. One call = one notch.
        public bool Sculpt(Vector3i cell, int g, int radius, int shape, int amount)
        {
            radius = Math.Max(radius, 1);
            var min = new Vector3i(cell.X - radius * g, cell.Y, cell.Z - radius * g);
            var max = new Vector3i(cell.X + radius * g, cell.Y, cell.Z + radius * g);
            min.X = Math.Max(min.X, 0); min.Z = Math.Max(min.Z, 0);
            max.X = Math.Min(max.X, Size - g); max.Z = Math.Min(max.Z, Size - g);
            return Warp(min, max, g, amount, shape);
        }

        // one column's top block (found from cell p: up while solid, else down while empty, at most `reach` cells) and
        // its four top corner heights in 24ths of a cell from the bottom of the world (corner c = bx + 2 * bz). A corner
        // can stand in a lower cell than the top after an earlier warp, so each is looked for down the column.
        bool ColumnHeights(Vector3i p, int g, int reach, out int top, int[] h)
        {
            top = p.Y / g;
            if (CubeAt(top, out _) != null)
            {
                for (int n = 0; n < reach && CubeAt(top + 1, out _) != null; n++) top++;
            }
            else
            {
                int n = 0;
                while (n < reach && CubeAt(top - 1, out _) == null) { top--; n++; }
                if (n == reach) return false;
                top--;
            }
            for (int c = 0; c < 4; c++)
            {
                int bx = c & 1, bz = c >> 1;
                h[c] = 1;
                for (int y = top; y >= Math.Max(top - reach, 0); y--)
                {
                    Cube? cube = CubeAt(y, out bool cut);
                    if (cube == null) continue;
                    int hi = cut ? cube.Edges[EdgeIndex(1, bz, bx)] >> 8 : Steps;
                    if (hi == 0) continue;
                    h[c] = y * Steps + hi;
                    break;
                }
            }
            return true;

            // the column's cell y (null when empty); cut when it is one cube of this grid size, which can be bent
            Cube? CubeAt(int y, out bool cut)
            {
                cut = false;
                var q = new Vector3i(p.X, y * g, p.Z);
                if (!InWorld(q, g)) return null;
                (Cube leaf, _, int size) = LeafAt(q);
                if (size < g) return HasSolid(Peek(q, g)) ? leaf : null;
                if (!leaf.Solid) return null;
                cut = size == g;
                return leaf;
            }
        }

        // rebuild cells `from`..`to` of a column: full under cell t, cut to the corner heights h in it, empty over it. The
        // new cells take the faces of the column's old top block (faces).
        void WriteColumn(Vector3i p, int g, int from, int to, int t, int[] h, Cube faces)
        {
            for (int y = Math.Max(from, 0); y <= to; y++)
            {
                Cube c = At(new Vector3i(p.X, y * g, p.Z), g);
                c.Children = null;
                Array.Fill(c.Edges, FullEdge);
                bool solid = y < t;
                if (y == t)
                {
                    int filled = 0;
                    for (int k = 0; k < 4; k++)
                    {
                        int bx = k & 1, bz = k >> 1;
                        int hk = Math.Clamp(h[k] - t * Steps, 0, Steps);
                        c.Edges[EdgeIndex(1, bz, bx)] = Edge(0, hk);
                        if (hk > 0) solid = true;
                        if (hk == Steps) filled++;
                    }
                    if (filled == 4) Array.Fill(c.Edges, FullEdge);
                }
                if (!solid)
                {
                    c.Solid = false;
                    Array.Fill(c.Edges, FullEdge);
                    c.ClearFaces();
                    continue;
                }
                c.Solid = true;
                Array.Copy(faces.Tex, c.Tex, 6);
                Array.Copy(faces.Tile, c.Tile, 6);
                Array.Copy(faces.Surf, c.Surf, 6);
                Array.Copy(faces.Grip, c.Grip, 6);
                Array.Copy(faces.Uv, c.Uv, 18);
            }
        }
    }
}
