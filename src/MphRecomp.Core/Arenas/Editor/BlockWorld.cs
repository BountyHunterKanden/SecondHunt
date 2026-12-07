using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenTK.Mathematics;

namespace MphRecomp.Arenas.Editor
{
    // MAP MAKER E0 (docs/MAP_EDITOR.md section 3): the block world, Sauerbraten's model. An octree in a cube; every leaf
    // is solid or empty, and a solid leaf has 12 edges, each holding two 0-24 steps (low byte: where the edge starts,
    // high byte: where it ends, along its own axis), so pushing a corner in makes slopes, wedges and bevels. Sauerbraten
    // has eighths; we keep 24ths (map version 7) so ramps of 3 and 6 cells are as straight as 1, 2, 4 and 8.
    // Positions are whole numbers of the finest grid step (Unit world units); a node of size s covers s x s x s steps.
    public sealed partial class BlockWorld
    {
        public const float Unit = 0.25f;          // the finest grid step, in world units
        public const int Size = 512;              // steps on a side: 128 units, about the largest MP arena (checked in E1)
        public static readonly Vector3 Origin = new Vector3(-64, -32, -64);
        public const int Steps = 24;              // corner positions per cube side (24 = whole steps for ramps of 1-4, 6, 8)
        public const int Nudge = Steps / 8;       // one corner push: an eighth, as before
        public const ushort FullEdge = Steps << 8; // starts at 0, ends at 24: an undented edge
        // Cube.Surf high nibble: players walk through (a hologram barrier), shots pass (a grate), shots bounce off, the scan
        // visor sees nothing there (Q3)
        public const byte SurfHologram = 0x10, SurfShootThrough = 0x20, SurfReflect = 0x40, SurfNoScan = 0x80, SurfTypeMask = 0x0F;
        public const int GripAuto = 0, GripNormal = 1, GripSlippery = 2, GripVerySlippery = 3;

        // a face's Slipperiness (0 normal, 2 slippery, 3 very slippery) from its Grip and the terrain it ends up with
        public static int Slipperiness(byte grip, MphRead.Terrain terrain) => grip switch
        {
            GripSlippery => 2,
            GripVerySlippery => 3,
            GripNormal => 0,
            _ => terrain == MphRead.Terrain.Ice ? 3 : 0,
        };

        public sealed class Cube
        {
            public Cube[]? Children;              // 8, index x + 2y + 4z; null = a leaf
            public bool Solid;
            public readonly ushort[] Edges = Full();
            public readonly byte[] Tex = new byte[6];   // texture id per face (index axis * 2 + side); 0 = the automatic one
            // E2 per-face tiling: 0 = the texture's tiling for the whole map, k = TextureLibrary.ScaleSteps[k - 1]
            public readonly byte[] Tile = new byte[6];
            // E4 surfaces per face (map version 6): the low nibble is the surface type, 0 = the texture's own, k = Terrain k - 1
            // (Acid also burns); the high nibble the pass-through presets (SurfHologram ...), compiled into collision flags
            public readonly byte[] Surf = new byte[6];
            // Q4 friction per face (map version 13): 0 = the surface's own (ice is very slippery), 1 normal, 2 slippery, 3 very
            // slippery (the game's slipperiness 0, 2, 3; it never uses 1)
            public readonly byte[] Grip = new byte[6];
            // Q6 texture nudge per face (map version 16): [f * 3] U shift and [f * 3 + 1] V shift in texels (signed),
            // [f * 3 + 2] quarter turns (0-3)
            public readonly byte[] Uv = new byte[18];

            public bool HasTex
            {
                get
                {
                    foreach (byte t in Tex) if (t != 0) return true;
                    return HasTile || HasSurf || HasGrip || HasUv;
                }
            }

            public bool HasUv
            {
                get
                {
                    foreach (byte t in Uv) if (t != 0) return true;
                    return false;
                }
            }

            public bool HasSurf
            {
                get
                {
                    foreach (byte t in Surf) if (t != 0) return true;
                    return false;
                }
            }

            public bool HasGrip
            {
                get
                {
                    foreach (byte t in Grip) if (t != 0) return true;
                    return false;
                }
            }

            public bool HasTile
            {
                get
                {
                    foreach (byte t in Tile) if (t != 0) return true;
                    return false;
                }
            }

            public void ClearFaces()
            {
                Array.Clear(Tex);
                Array.Clear(Tile);
                Array.Clear(Surf);
                Array.Clear(Grip);
                Array.Clear(Uv);
            }

            public bool IsFull
            {
                get
                {
                    foreach (ushort e in Edges) if (e != FullEdge) return false;
                    return true;
                }
            }
        }

        public Cube Root { get; private set; } = new Cube();
        public int Version { get; private set; }   // bumped on every edit (the editor re-meshes)

        // map maker survey batch 2 (live mirror): while Touch is on, every node an edit writes (At, a painted cell, a warp's
        // reach) grows the touched box (steps, max exclusive) and the finest node size seen; the editor mirrors that box
        public bool Touch;
        public bool Touched { get; private set; }
        public Vector3i TouchMin { get; private set; }
        public Vector3i TouchMax { get; private set; }
        public int TouchSize { get; private set; }

        public void StartTouch()
        {
            Touch = true;
            Touched = false;
            TouchSize = Size;
        }

        void Note(Vector3i p, int size)
        {
            Vector3i hi = p + new Vector3i(size);
            TouchMin = Touched ? Vector3i.ComponentMin(TouchMin, p) : p;
            TouchMax = Touched ? Vector3i.ComponentMax(TouchMax, hi) : hi;
            TouchSize = Math.Min(TouchSize, size);
            Touched = true;
        }

        static ushort[] Full()
        {
            var e = new ushort[12];
            Array.Fill(e, FullEdge);
            return e;
        }

        public static Vector3 ToWorld(Vector3i p) => Origin + (Vector3)p * Unit;
        public static Vector3 ToWorld(Vector3 p) => Origin + p * Unit;

        // a new world: one floor slab, 64 x 64 units, 2 units thick, its top at height 0
        public static BlockWorld Starter()
        {
            var w = new BlockWorld();
            int g = 8;                                     // 2 units
            int y = (int)((0 - Origin.Y) / Unit) - g;     // the slab under height 0
            int lo = (int)((-32 - Origin.X) / Unit), hi = (int)((32 - Origin.X) / Unit);
            for (int x = lo; x < hi; x += g)
            {
                for (int z = lo; z < hi; z += g)
                {
                    w.SetSolid(new Vector3i(x, y, z), g, true, merge: false, tex: TextureLibrary.Plain);   // E0's flat checker, not the auto textures
                }
            }
            w.MergeAll();
            return w;
        }

        public static bool InWorld(Vector3i p, int size) => p.X >= 0 && p.Y >= 0 && p.Z >= 0
            && p.X + size <= Size && p.Y + size <= Size && p.Z + size <= Size;

        // the node exactly at p with this size (a power of two, p aligned to it), splitting leaves on the way down: a
        // smaller grid splits blocks (SplitLeaf: a bent block's eighths keep its shape)
        public Cube At(Vector3i p, int size)
        {
            if (Touch) Note(p, size);
            Cube c = Root;
            int s = Size;
            Vector3i m = Vector3i.Zero;
            while (s > size)
            {
                if (c.Children == null) SplitLeaf(c);
                s /= 2;
                int ix = p.X >= m.X + s ? 1 : 0, iy = p.Y >= m.Y + s ? 1 : 0, iz = p.Z >= m.Z + s ? 1 : 0;
                m += new Vector3i(ix, iy, iz) * s;
                c = c.Children[ix + 2 * iy + 4 * iz];
            }
            return c;
        }

        // a leaf into eighths, each with the leaf's paint and the part of its shape inside that eighth. Until 2026-11-29 the
        // eighths of a bent block came out whole (an E0 simplification), so an edit at a smaller grid inside a slope (the
        // owner's small ramp on a hand-built ramp) turned the rest of that block into a full cube. A bent block is the hull
        // of its 8 corners (BlockCarve.LeafSolid; every bent block is). An eighth's shape is that hull cut to the eighth's
        // box; each of the eighth's 8 corners goes to the point of that shape furthest toward it (nearest it on a tie).
        // That is the shape exactly whenever it has 8 corners or fewer, each reachable that way (every ramp, steep ramp
        // and angled edge; -mmsurvey blocksplit); otherwise a little less. An eighth with no room left is empty. (Stretch's
        // StretchPiece, cutting by halves along each axis and splitting deeper where a part bends, measured worse here:
        // 130-380 ms and 30-40 thousand blocks for one split, 12-19% off, against about 1 ms, 8 blocks and 0-5%.)
        public static void SplitLeaf(Cube c)
        {
            bool bent = c.Solid && !c.IsFull;
            List<(Vector3d N, double D, List<int> On)>? hull = bent ? HullOf(c) : null;
            c.Children = new Cube[8];
            for (int i = 0; i < 8; i++)
            {
                var k = new Cube { Solid = c.Solid };
                Array.Copy(c.Tex, k.Tex, 6);
                Array.Copy(c.Tile, k.Tile, 6);
                Array.Copy(c.Surf, k.Surf, 6);
                Array.Copy(c.Grip, k.Grip, 6);
                Array.Copy(c.Uv, k.Uv, 18);
                if (bent && !ShapeEighth(k, hull, i))
                {
                    k.Solid = false;
                    Array.Fill(k.Edges, FullEdge);
                }
                c.Children[i] = k;
            }
        }

        // the leaf's corners' hull in doubled steps (0 .. 2 * Steps a side): planes N . p <= D; null: flat
        static List<(Vector3d N, double D, List<int> On)>? HullOf(Cube c)
        {
            var pts = new List<Vector3d>(8);
            for (int k = 0; k < 8; k++)
            {
                Vector3 s = CornerSteps(c, k) * 2;
                var d = new Vector3d(s.X, s.Y, s.Z);
                if (!pts.Exists(p => (p - d).Length < 1e-9)) pts.Add(d);
            }
            return pts.Count < 4 ? null : SolidDrag.Hull(pts);
        }

        // eighth i's edges from the hull inside its box; false: nothing (or no volume) left in it
        static bool ShapeEighth(Cube k, List<(Vector3d N, double D, List<int> On)>? hull, int i)
        {
            if (hull == null) return false;
            const double Eps = 1e-6;
            var o = new Vector3d(Bit(i, 0), Bit(i, 1), Bit(i, 2)) * Steps;
            var planes = new List<(Vector3d N, double D)>(hull.Count + 6);
            foreach ((Vector3d n, double d, _) in hull) planes.Add((n, d));
            for (int a = 0; a < 3; a++)
            {
                var e = new Vector3d();
                e[a] = 1;
                planes.Add((-e, -o[a]));
                planes.Add((e, o[a] + Steps));
            }
            // the cut shape's corners: where three planes meet inside all of them
            var verts = new List<Vector3d>();
            int np = planes.Count;
            for (int x = 0; x < np; x++)
            {
                for (int y = x + 1; y < np; y++)
                {
                    for (int z = y + 1; z < np; z++)
                    {
                        (Vector3d n1, double d1) = planes[x];
                        (Vector3d n2, double d2) = planes[y];
                        (Vector3d n3, double d3) = planes[z];
                        Vector3d c23 = Vector3d.Cross(n2, n3);
                        double det = Vector3d.Dot(n1, c23);
                        if (Math.Abs(det) < 1e-9) continue;
                        Vector3d p = (d1 * c23 + d2 * Vector3d.Cross(n3, n1) + d3 * Vector3d.Cross(n1, n2)) / det;
                        if (planes.TrueForAll(q => Vector3d.Dot(q.N, p) <= q.D + Eps * 2 * Steps) && !verts.Exists(w => (w - p).Length < 1e-6))
                            verts.Add(p);
                    }
                }
            }
            if (verts.Count < 4 || SolidDrag.Hull(verts) == null) return false;
            for (int kc = 0; kc < 8; kc++)
            {
                var dir = new Vector3d(2 * Bit(kc, 0) - 1, 2 * Bit(kc, 1) - 1, 2 * Bit(kc, 2) - 1);
                Vector3d corner = o + new Vector3d(Bit(kc, 0), Bit(kc, 1), Bit(kc, 2)) * Steps;
                Vector3d best = verts[0];
                double bestDot = double.MinValue, bestDist = double.MaxValue;
                foreach (Vector3d w in verts)
                {
                    double dot = Vector3d.Dot(dir, w), dist = (w - corner).LengthSquared;
                    if (dot > bestDot + Eps || (dot > bestDot - Eps && dist < bestDist)) (best, bestDot, bestDist) = (w, Math.Max(dot, bestDot), dist);
                }
                for (int a = 0; a < 3; a++)
                {
                    int at = Math.Clamp((int)Math.Round(best[a] - o[a]), 0, Steps);
                    int ei = EdgeIndex(a, Bit(kc, (a + 1) % 3), Bit(kc, (a + 2) % 3));
                    ushort e = k.Edges[ei];
                    k.Edges[ei] = Bit(kc, a) == 1 ? Edge(e & 0xFF, at) : Edge(at, e >> 8);
                }
            }
            return !Collapsed(k);
        }

        // the leaf holding the step p, with its corner and size
        public (Cube Leaf, Vector3i Min, int Size) LeafAt(Vector3i p)
        {
            Cube c = Root;
            int s = Size;
            Vector3i m = Vector3i.Zero;
            while (c.Children != null)
            {
                s /= 2;
                int ix = p.X >= m.X + s ? 1 : 0, iy = p.Y >= m.Y + s ? 1 : 0, iz = p.Z >= m.Z + s ? 1 : 0;
                m += new Vector3i(ix, iy, iz) * s;
                c = c.Children[ix + 2 * iy + 4 * iz];
            }
            return (c, m, s);
        }

        // tex: the new block's faces (0 = automatic; the editor adds blocks as TextureLibrary.Plain, the flat checker)
        public void SetSolid(Vector3i p, int size, bool solid, bool merge = true, int tex = 0)
        {
            if (!InWorld(p, size)) return;
            Cube c = At(p, size);
            c.Children = null;
            c.Solid = solid;
            Array.Fill(c.Edges, FullEdge);
            c.ClearFaces();
            if (solid && tex != 0) Array.Fill(c.Tex, (byte)tex);
            if (merge) MergeAll();
            Version++;
        }

        // the texture id of one face of a leaf (the block must be a leaf of this size); false when there is no such block
        public bool PaintFace(Vector3i p, int size, int a, int s, int tex)
        {
            if (!InWorld(p, size)) return false;
            Cube c = At(p, size);
            if (c.Children != null || !c.Solid) return false;
            c.Tex[a * 2 + s] = (byte)tex;
            MergeAll();
            Version++;
            return true;
        }

        // paints the grid cell (p, g): its face (a, s), or all six faces (a < 0). A bigger whole block is split down to the
        // cell (a dented one is painted whole), smaller blocks inside the cell are all painted (for one face: those on its plane)
        public bool PaintCell(Vector3i p, int g, int a, int s, int tex) => EditCell(p, g, a, s, (c, f) => c.Tex[f] = (byte)tex);

        // E2 per-face tiling, the same cells as PaintCell: tile(cube, face) gives the face's new Tile byte
        public bool TileCell(Vector3i p, int g, int a, int s, Func<Cube, int, byte> tile) => EditCell(p, g, a, s, (c, f) => c.Tile[f] = tile(c, f));

        // E4 surfaces, the same cells as PaintCell: surf(old byte) gives the face's new Surf byte
        public bool SurfCell(Vector3i p, int g, int a, int s, Func<byte, byte> surf) => EditCell(p, g, a, s, (c, f) => c.Surf[f] = surf(c.Surf[f]));
        // Q4 friction, the same cells: the face's new Grip byte
        public bool GripCell(Vector3i p, int g, int a, int s, byte grip) => EditCell(p, g, a, s, (c, f) => c.Grip[f] = grip);
        // Q6 texture nudge, the same cells: uv(the cube's Uv bytes, face) shifts / turns that face's texture
        public bool UvCell(Vector3i p, int g, int a, int s, Action<byte[], int> uv) => EditCell(p, g, a, s, (c, f) => uv(c.Uv, f));

        bool EditCell(Vector3i p, int g, int a, int s, Action<Cube, int> edit, bool merge = true)
        {
            if (!InWorld(p, g)) return false;
            if (Touch) Note(p, g);
            (Cube leaf, Vector3i lmin, int lsize) = LeafAt(p);
            bool any = false;
            void Paint(Cube c)
            {
                if (a < 0) for (int f = 0; f < 6; f++) edit(c, f);
                else edit(c, a * 2 + s);
                any = true;
            }
            if (lsize >= g)
            {
                if (!leaf.Solid) return false;
                Paint(lsize > g && leaf.IsFull ? At(p, g) : leaf);
            }
            else
            {
                foreach ((Cube c, Vector3i min, int size) in Leaves())
                {
                    if (!c.Solid) continue;
                    if (min.X < p.X || min.Y < p.Y || min.Z < p.Z || min.X + size > p.X + g || min.Y + size > p.Y + g || min.Z + size > p.Z + g) continue;
                    if (a >= 0 && min[a] + (s == 1 ? size : 0) != p[a] + (s == 1 ? g : 0)) continue;
                    Paint(c);
                }
            }
            if (!any) return false;
            if (merge) MergeAll();
            Version++;
            return true;
        }

        // all six faces of a block
        public bool PaintBlock(Vector3i p, int size, int tex)
        {
            if (!InWorld(p, size)) return false;
            Cube c = At(p, size);
            if (c.Children != null || !c.Solid) return false;
            Array.Fill(c.Tex, (byte)tex);
            MergeAll();
            Version++;
            return true;
        }

        // ---- edges and corners ----

        // the edge along axis a through the corner whose bits on the other two axes are bu ((a+1)%3) and bv ((a+2)%3)
        public static int EdgeIndex(int a, int bu, int bv) => a * 4 + bu + 2 * bv;

        static int Bit(int corner, int axis) => (corner >> axis) & 1;

        // a corner (bits x | y << 1 | z << 2) of a leaf, in steps of 1/24 of the cube (0..Steps per axis)
        public static Vector3 CornerSteps(Cube c, int corner)
        {
            var r = new Vector3();
            for (int a = 0; a < 3; a++)
            {
                int u = (a + 1) % 3, v = (a + 2) % 3;
                ushort e = c.Edges[EdgeIndex(a, Bit(corner, u), Bit(corner, v))];
                r[a] = Bit(corner, a) == 1 ? e >> 8 : e & 0xFF;
            }
            return r;
        }

        static ushort Edge(int lo, int hi) => (ushort)(lo | hi << 8);

        // no volume left: every edge along some axis has met itself
        public static bool Collapsed(Cube c)
        {
            for (int a = 0; a < 3; a++)
            {
                bool all = true;
                for (int i = 0; i < 4; i++)
                {
                    ushort e = c.Edges[a * 4 + i];
                    if ((e & 0xFF) < (e >> 8)) { all = false; break; }
                }
                if (all) return true;
            }
            return false;
        }

        // push one corner of a face (face: axis a, side s = 0 or 1; corner bits) in (into the block) or out by one eighth
        public bool PushCorner(Vector3i p, int size, int a, int s, int corner, bool inward) => PushCorners(p, size, a, s, new[] { corner }, inward) >= 0;

        // push one or more corners of a face (one corner, or an edge's two: owner 2026-11-26 "angle a whole edge rather than
        // just a corner") in or out by one eighth. -1: not one block of this grid size; 0: no room that way (a full block's
        // corner is already at its top: a block can't reach past its own cell), nothing changed; 1: moved.
        public int PushCorners(Vector3i p, int size, int a, int s, int[] corners, bool inward)
        {
            if (!InWorld(p, size)) return -1;
            Cube c = At(p, size);
            if (c.Children != null || !c.Solid) return -1;
            int u = (a + 1) % 3, v = (a + 2) % 3;
            bool moved = false;
            foreach (int corner in corners)
            {
                int i = EdgeIndex(a, Bit(corner, u), Bit(corner, v));
                int lo = c.Edges[i] & 0xFF, hi = c.Edges[i] >> 8;
                if (s == 1) hi = Math.Clamp(hi + (inward ? -Nudge : Nudge), lo, Steps);
                else lo = Math.Clamp(lo + (inward ? Nudge : -Nudge), 0, hi);
                ushort e = Edge(lo, hi);
                if (c.Edges[i] == e) continue;
                c.Edges[i] = e;
                moved = true;
            }
            if (!moved) return 0;
            if (Collapsed(c))
            {
                c.Solid = false;
                Array.Fill(c.Edges, FullEdge);
            }
            MergeAll();
            Version++;
            return 1;
        }

        // the whole face in or out by one eighth (its four corners)
        public bool PushFace(Vector3i p, int size, int a, int s, bool inward, bool merge = true)
        {
            bool any = false;
            for (int corner = 0; corner < 8; corner++)
            {
                if (Bit(corner, a) != s) continue;
                Cube c = At(p, size);
                if (!c.Solid || c.Children != null) break;
                int u = (a + 1) % 3, v = (a + 2) % 3;
                int i = EdgeIndex(a, Bit(corner, u), Bit(corner, v));
                int lo = c.Edges[i] & 0xFF, hi = c.Edges[i] >> 8;
                if (s == 1) hi = Math.Clamp(hi + (inward ? -Nudge : Nudge), lo, Steps);
                else lo = Math.Clamp(lo + (inward ? Nudge : -Nudge), 0, hi);
                c.Edges[i] = Edge(lo, hi);
                any = true;
            }
            if (any)
            {
                Cube c = At(p, size);
                if (Collapsed(c))
                {
                    c.Solid = false;
                    Array.Fill(c.Edges, FullEdge);
                }
                if (merge) MergeAll();
                Version++;
            }
            return any;
        }

        // E2 slope tool: a ramp of grid-g blocks whose low end is the cell `low`, rising one cell over `length` cells along
        // axis (0 = x, 2 = z) in direction dir (+1 / -1), `width` cells wide (centred on low). Each block's top corners sit at
        // Steps * t / length (t = cells from the low end), so neighbouring blocks share their heights: 1 cell = 45 degrees,
        // 2 = 27, 3 = 18, 4 = 14, 6 = 9.5, 8 = 7. 24 divides by all of those, so every corner is exact and the slope is one
        // flat plane (eighths rounded 3 and 6 into uneven steps). The blocks replace whatever was in their cells; topTex goes on the slope, sideTex on the other
        // faces (0 = automatic).
        // A steep one (rise 2-4 cells over one, owner 2026-11-26) is a column of `rise` blocks one cell along: in block k the
        // low side leans from k/rise of the way along at its bottom to (k+1)/rise at its top, so the column's low faces make
        // one plane (24 divides by 2, 3 and 4). A cell already wholly solid is left as it is (it holds that piece anyway).
        public bool Ramp(Vector3i low, int g, int axis, int dir, int length, int width, int topTex, int sideTex = 0, int rise = 1)
        {
            int across = axis == 0 ? 2 : 0;
            bool any = false;
            if (rise > 1)
            {
                for (int k = 0; k < rise; k++)
                {
                    for (int w = 0; w < width; w++)
                    {
                        Vector3i p = low;
                        p.Y += k * g;
                        p[across] += (w - (width - 1) / 2) * g;
                        if (!InWorld(p, g)) continue;
                        (Cube leaf, _, int leafSize) = LeafAt(p);
                        if (leaf.Solid && leaf.IsFull && leafSize >= g)
                        {
                            any = true;
                            continue;
                        }
                        Cube c = At(p, g);
                        c.Children = null;
                        c.Solid = true;
                        Array.Fill(c.Edges, FullEdge);
                        c.ClearFaces();
                        if (sideTex != 0) Array.Fill(c.Tex, (byte)sideTex);
                        c.Tex[axis * 2 + (dir > 0 ? 0 : 1)] = (byte)topTex;
                        for (int bu = 0; bu < 2; bu++)
                        {
                            for (int bv = 0; bv < 2; bv++)
                            {
                                int f = (k + (axis == 0 ? bu : bv)) * Steps / rise;   // the edge's y bit: u is y for x, v for z
                                c.Edges[EdgeIndex(axis, bu, bv)] = dir > 0 ? Edge(f, Steps) : Edge(0, Steps - f);
                            }
                        }
                        any = true;
                    }
                }
                if (!any) return false;
                MergeAll();
                Version++;
                return true;
            }
            for (int i = 0; i < length; i++)
            {
                for (int w = 0; w < width; w++)
                {
                    Vector3i p = low;
                    p[axis] += dir * i * g;
                    p[across] += (w - (width - 1) / 2) * g;
                    if (!InWorld(p, g)) continue;
                    Cube c = At(p, g);
                    c.Children = null;
                    c.Solid = true;
                    Array.Fill(c.Edges, FullEdge);
                    c.ClearFaces();
                    if (sideTex != 0) Array.Fill(c.Tex, (byte)sideTex);
                    c.Tex[1 * 2 + 1] = (byte)topTex;
                    for (int bx = 0; bx < 2; bx++)
                    {
                        for (int bz = 0; bz < 2; bz++)
                        {
                            int b = axis == 0 ? bx : bz;
                            int t = i + (dir > 0 ? b : 1 - b);
                            int h = (2 * Steps * t + length) / (2 * length);   // Steps * t / length, rounded (exact for 1-4, 6, 8)
                            c.Edges[EdgeIndex(1, bz, bx)] = Edge(0, h);
                        }
                    }
                    any = true;
                }
            }
            if (!any) return false;
            MergeAll();
            Version++;
            return true;
        }

        // E2 element: a lava pit dug into the floor. `floor` is the aimed floor cell (grid g); the n x n cells around it
        // (centred) are dug out one cell deep and the cells under them get a lava top (made solid if empty). The ring of
        // floor cells round the pit becomes a bank: every top corner that lies on the pit's rim drops to the lava, so the
        // banks slope down into it and keep the texture they had. Returns false if nothing was dug. A lava block made where there
        // was none gets baseTex on its other faces (0 = automatic).
        public bool LavaPit(Vector3i floor, int g, int n, int lavaTex, int baseTex = 0)
        {
            int lo = -(n - 1) / 2;
            var cells = new List<Vector3i>(n * n);
            for (int i = lo; i < lo + n; i++)
            {
                for (int k = lo; k < lo + n; k++) cells.Add(floor + new Vector3i(i * g, 0, k * g));
            }
            return LavaPit(cells, g, lavaTex, baseTex);
        }

        // A lava pit of any shape (owner 2026-11-30: "i wanted to be able to "draw" a lava pit so that you could make a natural
        // or irregular shape and have the slopes go into the pit in whatever shape you draw"): `cells` are floor cells of grid
        // g, all at one height (the drawn ones; the square L pit's n x n). Each is dug out one cell deep with lava under it, and
        // every floor cell touching the pit (sides or corners) becomes a bank: its top corners on the pit's rim (a corner of a
        // pit cell) drop to the lava. A floor cell that would have all four corners dropped (pit on both sides of it) joins the
        // pit, as it would flatten to nothing. A floor thinner than the grid (the new map's 2-unit slab at grid 4) has its bank
        // cells filled down to the lava first: until 2026-11-30 only whole blocks became banks, so there a pit was a bare hole
        // with the void under the floor showing (owner: "the 1x1 lava pit at the grid size im at now ... just makes a hole with
        // lava below it doesnt make a pit like the other pits").
        public bool LavaPit(IEnumerable<Vector3i> cells, int g, int lavaTex, int baseTex = 0)
        {
            var pit = new HashSet<Vector3i>();
            foreach (Vector3i p in cells)
            {
                if (InWorld(p, g) && InWorld(p - new Vector3i(0, g, 0), g)) pit.Add(p);
            }
            if (pit.Count == 0) return false;
            bool Rim(Vector3i corner)   // a top corner point that one of the pit's cells has
            {
                for (int dx = 0; dx < 2; dx++)
                {
                    for (int dz = 0; dz < 2; dz++)
                    {
                        if (pit.Contains(corner - new Vector3i(dx * g, 0, dz * g))) return true;
                    }
                }
                return false;
            }
            int RimCorners(Vector3i q)   // bit bx + 2 bz: that top corner of cell q is on the rim
            {
                int r = 0;
                for (int bx = 0; bx < 2; bx++)
                {
                    for (int bz = 0; bz < 2; bz++)
                    {
                        if (Rim(q + new Vector3i(bx * g, 0, bz * g))) r |= 1 << (bx + 2 * bz);
                    }
                }
                return r;
            }
            List<Vector3i> Around()   // the cells touching the pit, sides or corners
            {
                var ring = new HashSet<Vector3i>();
                foreach (Vector3i p in pit)
                {
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        for (int dz = -1; dz <= 1; dz++)
                        {
                            Vector3i q = p + new Vector3i(dx * g, 0, dz * g);
                            if (!pit.Contains(q) && InWorld(q, g)) ring.Add(q);
                        }
                    }
                }
                return ring.ToList();
            }
            // floor cells squeezed between pit cells join it (a few passes: each can squeeze the next)
            for (int pass = 0; pass < 8; pass++)
            {
                var join = Around().Where(q => RimCorners(q) == 15 && FloorTop(q, g) != null && InWorld(q - new Vector3i(0, g, 0), g)).ToList();
                if (join.Count == 0) break;
                foreach (Vector3i q in join) pit.Add(q);
            }
            foreach (Vector3i p in pit)
            {
                Vector3i below = p - new Vector3i(0, g, 0);
                Cube c = At(p, g);
                c.Children = null; c.Solid = false; Array.Fill(c.Edges, FullEdge); c.ClearFaces();
                Cube b = At(below, g);
                if (!b.Solid || b.Children != null)
                {
                    b.Children = null; b.Solid = true; Array.Fill(b.Edges, FullEdge); b.ClearFaces();
                    if (baseTex != 0) Array.Fill(b.Tex, (byte)baseTex);
                }
                b.Tex[1 * 2 + 1] = (byte)lavaTex;
            }
            foreach (Vector3i q in Around())
            {
                Cube? top = FloorTop(q, g);
                if (top == null) continue;   // only floor becomes banks
                Cube c = At(q, g);
                if (c.Children != null || !c.IsFull)
                {
                    // a floor thinner than the grid (or of smaller blocks): one whole block with the floor's faces, ground
                    // down to the lava
                    var faces = new Cube();
                    CopyFaces(top, faces);
                    c.Children = null; c.Solid = true; Array.Fill(c.Edges, FullEdge);
                    CopyFaces(faces, c);
                }
                int rim = RimCorners(q);
                for (int bx = 0; bx < 2; bx++)
                {
                    for (int bz = 0; bz < 2; bz++)
                    {
                        if ((rim & (1 << (bx + 2 * bz))) != 0) c.Edges[EdgeIndex(1, bz, bx)] = 0x00;
                    }
                }
                // the steep corner slopes would pick the wall texture automatically; banks keep the floor's
                if (c.Tex[1 * 2 + 1] == 0) c.Tex[1 * 2 + 1] = (byte)TextureLibrary.AutoFloor;
            }
            MergeAll();
            Version++;
            return true;
        }

        // the cell (grid g) as a lava pit's bank: a whole solid block, or floor whose top is solid right across the cell's top
        // (a slab thinner than the cell, smaller blocks, a block thinned from below). Returns the block whose faces the bank
        // takes; null when it isn't floor there.
        Cube? FloorTop(Vector3i p, int g)
        {
            (Cube leaf, _, int size) = LeafAt(p);
            if (leaf.Solid && size >= g)
            {
                if (leaf.IsFull) return leaf;
                if (size != g) return null;
                // a bent block of the cell's size: floor when its top is flat at the cell's top
                for (int bu = 0; bu < 2; bu++)
                {
                    for (int bv = 0; bv < 2; bv++)
                    {
                        if ((leaf.Edges[EdgeIndex(1, bu, bv)] >> 8) != Steps) return null;
                    }
                }
                return leaf;
            }
            if (size >= g) return null;   // empty there
            // smaller blocks: the blocks at the four top corners, just under the top, all whole and solid
            int y = p.Y + g - 1, far = g - 1;
            Cube? first = null;
            for (int bx = 0; bx < 2; bx++)
            {
                for (int bz = 0; bz < 2; bz++)
                {
                    (Cube l, _, _) = LeafAt(new Vector3i(p.X + bx * far, y, p.Z + bz * far));
                    if (!l.Solid || !l.IsFull) return null;
                    first ??= l;
                }
            }
            return first;
        }

        static void CopyFaces(Cube from, Cube to)
        {
            Array.Copy(from.Tex, to.Tex, 6);
            Array.Copy(from.Tile, to.Tile, 6);
            Array.Copy(from.Surf, to.Surf, 6);
            Array.Copy(from.Grip, to.Grip, 6);
            Array.Copy(from.Uv, to.Uv, 18);
        }

        // Q5 PANELS: a thin slab thick/24 of a cell deep against every face from min to max (cells behind the face, min
        // corners, size g; the face on axis a, side s), in the cells in front of it. Cells there that are already solid are
        // left alone. False when nothing was put.
        public bool Panel(Vector3i min, Vector3i max, int g, int a, int s, int thick, int tex)
        {
            thick = Math.Clamp(thick, 1, Steps);
            ushort slab = s == 1 ? Edge(0, thick) : Edge(Steps - thick, Steps);
            int b = (a + 1) % 3, c = (a + 2) % 3;
            bool any = false;
            for (int i = min[b]; i <= max[b]; i += g)
            {
                for (int k = min[c]; k <= max[c]; k += g)
                {
                    Vector3i p = min;
                    p[b] = i; p[c] = k;
                    p[a] = min[a] + (s == 1 ? g : -g);
                    if (!InWorld(p, g)) continue;
                    (Cube leaf, _, _) = LeafAt(p);
                    if (leaf.Solid) continue;
                    Cube cube = At(p, g);
                    cube.Children = null; cube.Solid = true; Array.Fill(cube.Edges, FullEdge);
                    cube.ClearFaces();
                    Array.Fill(cube.Tex, (byte)tex);
                    for (int bv = 0; bv < 2; bv++)
                    {
                        for (int bu = 0; bu < 2; bu++) cube.Edges[EdgeIndex(a, bu, bv)] = slab;
                    }
                    any = true;
                }
            }
            if (!any) return false;
            MergeAll();
            Version++;
            return true;
        }

        // the node covering the grid cell (p, g) without splitting anything: a leaf of size g or more holding it, or the
        // cell's own node (its children are the smaller blocks inside it)
        (Cube Node, Vector3i Min, int Size) NodeAt(Vector3i p, int g)
        {
            Cube c = Root;
            int s = Size;
            Vector3i m = Vector3i.Zero;
            while (s > g && c.Children != null)
            {
                s /= 2;
                int ix = p.X >= m.X + s ? 1 : 0, iy = p.Y >= m.Y + s ? 1 : 0, iz = p.Z >= m.Z + s ? 1 : 0;
                m += new Vector3i(ix, iy, iz) * s;
                c = c.Children[ix + 2 * iy + 4 * iz];
            }
            return (c, m, s);
        }

        // the solid blocks in the grid cell (p, g), each as its box cut to the cell (steps; a bent block counts as its box)
        public List<(Cube Leaf, Vector3i Lo, Vector3i Hi)> SolidIn(Vector3i p, int g)
        {
            var list = new List<(Cube, Vector3i, Vector3i)>();
            (Cube n, Vector3i m, int s) = NodeAt(p, g);
            Vector3i top = p + new Vector3i(g);
            void Walk(Cube c, Vector3i min, int size)
            {
                if (c.Children != null)
                {
                    int h = size / 2;
                    for (int k = 0; k < 8; k++) Walk(c.Children[k], min + new Vector3i(k & 1, (k >> 1) & 1, (k >> 2) & 1) * h, h);
                    return;
                }
                if (!c.Solid) return;
                Vector3i lo = new(Math.Max(min.X, p.X), Math.Max(min.Y, p.Y), Math.Max(min.Z, p.Z));
                Vector3i hi = new(Math.Min(min.X + size, top.X), Math.Min(min.Y + size, top.Y), Math.Min(min.Z + size, top.Z));
                if (lo.X < hi.X && lo.Y < hi.Y && lo.Z < hi.Z) list.Add((c, lo, hi));
            }
            Walk(n, m, s);
            return list;
        }

        // one column of a G window: the grid cells from the aimed face's cell inward (axis a, step inward) that hold wall,
        // up to deep of them; Over = the wall goes on past them
        (List<Vector3i> Cells, bool Over) WallColumn(Vector3i p, int g, int a, int inward, int deep)
        {
            var cells = new List<Vector3i>();
            for (int d = 0; d < deep; d++, p[a] += inward * g)
            {
                if (!InWorld(p, g) || SolidIn(p, g).Count == 0) return (cells, false);
                cells.Add(p);
            }
            return (cells, InWorld(p, g) && SolidIn(p, g).Count > 0);
        }

        IEnumerable<Vector3i> WindowColumns(Vector3i cell, int g, int a, int w, int h)
        {
            int across = a == 0 ? 2 : 0;
            for (int u = 0; u < w; u++)
            {
                for (int v = 0; v < h; v++)
                {
                    Vector3i p = cell;
                    p[across] += (u - (w - 1) / 2) * g;
                    p.Y += (v - (h - 1) / 2) * g;
                    yield return p;
                }
            }
        }

        // the G window's columns that are still wall after deep cells (the wall is thicker than the window reaches); 0 = fits
        public int WindowTooThick(Vector3i cell, int g, int a, int s, int w, int h, int deep = 8)
        {
            if (a == 1) return 0;
            int inward = s == 1 ? -1 : 1;
            return WindowColumns(cell, g, a, w, h).Count(p => WallColumn(p, g, a, inward, deep) is { Over: true });
        }

        // E2 element: a window. The w x h cells of the wall face (axis a, side s) around the aimed cell, through the wall
        // (up to `deep` cells, while there is wall in them), turn to glass: seen through (the mesher doesn't let see-through
        // faces hide what is behind them) and solid to walk into. thick = 0: the wall's own blocks there take the glass on
        // every face, so the glass is exactly as thick as the wall (owner 2026-11-30: "default the thickness of the wall its
        // placed on"); thick > 0 (steps): the wall there is cleared and a glass slab that thick goes in, centred on the
        // wall's middle (cells beside it holding something else are left alone). Before 2026-11-30 the window needed each
        // cell's corner to be solid (a wall thinner than the grid, or off it, got "no wall there") and filled whole cells (a
        // thin wall got glass a whole cell thick).
        public bool Window(Vector3i cell, int g, int a, int s, int w, int h, int glassTex, int thick = 0, int deep = 8)
        {
            if (a == 1) return false;
            int inward = s == 1 ? -1 : 1;
            var cols = WindowColumns(cell, g, a, w, h).Select(p => WallColumn(p, g, a, inward, deep).Cells).Where(c => c.Count > 0).ToList();
            if (cols.Count == 0) return false;
            if (thick <= 0)
            {
                foreach (List<Vector3i> col in cols)
                {
                    foreach (Vector3i q in col) EditCell(q, g, -1, 0, (c, f) => c.Tex[f] = (byte)glassTex, false);
                }
            }
            else
            {
                int lo = int.MaxValue, hi = int.MinValue;
                foreach (List<Vector3i> col in cols)
                {
                    foreach (Vector3i q in col)
                    {
                        foreach ((_, Vector3i l, Vector3i u) in SolidIn(q, g))
                        {
                            lo = Math.Min(lo, l[a]);
                            hi = Math.Max(hi, u[a]);
                        }
                    }
                }
                int sLo = (int)Math.Floor((lo + hi - thick) / 2.0), sHi = sLo + thick;
                foreach (List<Vector3i> col in cols)
                {
                    foreach (Vector3i q in col) SetSolid(q, g, false, false);
                }
                // the slab in cells of 8 steps or less: a cell's edges are in 24ths of it, so every step boundary is exact
                int gs = Math.Min(g, 8), b = (a + 1) % 3, c2 = (a + 2) % 3;
                foreach (List<Vector3i> col in cols)
                {
                    for (int ob = 0; ob < g; ob += gs)
                    {
                        for (int oc = 0; oc < g; oc += gs)
                        {
                            for (int cs = (int)Math.Floor(sLo / (double)gs) * gs; cs < sHi; cs += gs)
                            {
                                Vector3i q = col[0];
                                q[b] += ob; q[c2] += oc; q[a] = cs;
                                if (!InWorld(q, gs) || SolidIn(q, gs).Count > 0) continue;
                                int e0 = (Math.Max(sLo, cs) - cs) * Steps / gs, e1 = (Math.Min(sHi, cs + gs) - cs) * Steps / gs;
                                if (e1 <= e0) continue;
                                Cube cube = At(q, gs);
                                cube.Children = null; cube.Solid = true; Array.Fill(cube.Edges, FullEdge);
                                cube.ClearFaces();
                                Array.Fill(cube.Tex, (byte)glassTex);
                                for (int bv = 0; bv < 2; bv++)
                                {
                                    for (int bu = 0; bu < 2; bu++) cube.Edges[EdgeIndex(a, bu, bv)] = Edge(e0, e1);
                                }
                            }
                        }
                    }
                }
            }
            MergeAll();
            Version++;
            return true;
        }

        // Sauerbraten's remip, the simple part: eight identical whole children become one block again
        public void MergeAll() => Merge(Root);

        static void Merge(Cube c)
        {
            if (c.Children == null) return;
            foreach (Cube k in c.Children) Merge(k);
            Cube first = c.Children[0];
            if (first.Children != null || (first.Solid && !first.IsFull)) return;
            foreach (Cube k in c.Children)
            {
                if (k.Children != null || k.Solid != first.Solid || (k.Solid && !k.IsFull)) return;
                if (k.Solid && (!k.Tex.AsSpan().SequenceEqual(first.Tex) || !k.Tile.AsSpan().SequenceEqual(first.Tile)
                    || !k.Surf.AsSpan().SequenceEqual(first.Surf) || !k.Grip.AsSpan().SequenceEqual(first.Grip)
                    || !k.Uv.AsSpan().SequenceEqual(first.Uv))) return;
            }
            c.Solid = first.Solid;
            Array.Fill(c.Edges, FullEdge);
            Array.Copy(first.Tex, c.Tex, 6);
            Array.Copy(first.Tile, c.Tile, 6);
            Array.Copy(first.Surf, c.Surf, 6);
            Array.Copy(first.Grip, c.Grip, 6);
            Array.Copy(first.Uv, c.Uv, 18);
            c.Children = null;
        }

        // every leaf: (leaf, corner in steps, size in steps)
        public IEnumerable<(Cube Leaf, Vector3i Min, int Size)> Leaves()
        {
            var stack = new Stack<(Cube, Vector3i, int)>();
            stack.Push((Root, Vector3i.Zero, Size));
            while (stack.Count > 0)
            {
                (Cube c, Vector3i m, int s) = stack.Pop();
                if (c.Children == null)
                {
                    yield return (c, m, s);
                    continue;
                }
                int h = s / 2;
                for (int i = 0; i < 8; i++) stack.Push((c.Children[i], m + new Vector3i(i & 1, (i >> 1) & 1, i >> 2) * h, h));
            }
        }

        // ---- save / load: the block tree as the .shmap package's blocks.bin (MapDocument), and E0's old map.smm ----

        const uint LegacyMagic = 0x314D4D53;  // "SMM1": E0's file, no textures
        const uint Magic2 = 0x32424D53;       // "SMB2": blocks.bin up to map version 6, edges in eighths (one byte each)
        const uint Magic = 0x33424D53;        // "SMB3": blocks.bin, edges in 24ths (two bytes each; map version 7)

        public void Write(Stream stream)
        {
            using var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true);
            w.Write(Magic);
            w.Write(Size);
            Write(w, Root);
        }

        // kinds: 0 empty, 1 whole block, 2 split into eight, 3 dented block (12 edges; SMB3: ushorts, start | end << 8), 4 / 5 the same with face textures,
        // 6 / 7 the same with face textures and per-face tiling (E2; map version 2), 8 / 9 the same with face surfaces too
        // (E4; map version 6)
        static void Write(BinaryWriter w, Cube c)
        {
            if (c.Children != null)
            {
                w.Write((byte)2);
                foreach (Cube k in c.Children) Write(w, k);
            }
            else if (!c.Solid)
            {
                w.Write((byte)0);
            }
            else
            {
                bool full = c.IsFull, tex = c.HasTex, uv = c.HasUv, tile = c.HasTile || uv, surf = c.HasSurf || uv,
                    grip = c.HasGrip || uv;
                w.Write((byte)(uv ? (full ? 12 : 13) : grip ? (full ? 10 : 11) : surf ? (full ? 8 : 9) : tile ? (full ? 6 : 7)
                    : full ? (tex ? 4 : 1) : (tex ? 5 : 3)));
                if (!full) foreach (ushort e in c.Edges) w.Write(e);
                if (tex) w.Write(c.Tex);
                if (tile || surf || grip) w.Write(c.Tile);
                if (surf || grip) w.Write(c.Surf);
                if (grip) w.Write(c.Grip);
                if (uv) w.Write(c.Uv);
            }
        }

        // E2 undo: the whole tree as bytes (blocks.bin), and put back from them; Version still moves on, so the editor re-meshes
        public byte[] Snapshot()
        {
            using var m = new MemoryStream();
            Write(m);
            return m.ToArray();
        }

        public void Restore(byte[] snapshot)
        {
            using var m = new MemoryStream(snapshot);
            BlockWorld w = Read(m) ?? throw new InvalidDataException("bad undo snapshot");
            Root = w.Root;
            Version++;
        }

        public static BlockWorld? Read(Stream stream)
        {
            using var r = new BinaryReader(stream, System.Text.Encoding.UTF8, leaveOpen: true);
            uint magic = r.ReadUInt32();
            if ((magic != Magic && magic != Magic2 && magic != LegacyMagic) || r.ReadInt32() != Size) return null;
            return new BlockWorld { Root = Read(r, eighths: magic != Magic) };
        }

        // E0's map.smm
        public static BlockWorld? LoadLegacy(string path)
        {
            if (!File.Exists(path)) return null;
            using FileStream f = File.OpenRead(path);
            return Read(f);
        }

        // Q8 prefabs: a clip as bytes ("SPC1", its dims, then each cell as blocks.bin writes a node), and back
        const uint ClipMagic = 0x31435053;

        public static void WriteClip(Stream stream, Clip clip)
        {
            using var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true);
            w.Write(ClipMagic);
            w.Write(clip.Dims.X);
            w.Write(clip.Dims.Y);
            w.Write(clip.Dims.Z);
            foreach (Cube c in clip.Cells) Write(w, c);
        }

        public static Clip? ReadClip(Stream stream)
        {
            using var r = new BinaryReader(stream, System.Text.Encoding.UTF8, leaveOpen: true);
            if (r.ReadUInt32() != ClipMagic) return null;
            var clip = new Clip { Dims = new Vector3i(r.ReadInt32(), r.ReadInt32(), r.ReadInt32()) };
            if (clip.Dims.X < 1 || clip.Dims.Y < 1 || clip.Dims.Z < 1 || (long)clip.Dims.X * clip.Dims.Y * clip.Dims.Z > Size * Size) return null;
            clip.Cells = new Cube[clip.Dims.X * clip.Dims.Y * clip.Dims.Z];
            for (int i = 0; i < clip.Cells.Length; i++) clip.Cells[i] = Read(r, eighths: false);
            return clip;
        }

        // eighths: an SMB2 / SMM1 file, one byte per edge (start nibble, end nibble), scaled up to 24ths
        static Cube Read(BinaryReader r, bool eighths)
        {
            byte kind = r.ReadByte();
            var c = new Cube();
            switch (kind)
            {
            case 2:
                c.Children = new Cube[8];
                for (int i = 0; i < 8; i++) c.Children[i] = Read(r, eighths);
                break;
            case 1:
            case 3:
            case 4:
            case 5:
            case 6:
            case 7:
            case 8:
            case 9:
            case 10:
            case 11:
            case 12:
            case 13:
                c.Solid = true;
                if (kind == 3 || kind == 5 || kind == 7 || kind == 9 || kind == 11 || kind == 13)
                {
                    for (int i = 0; i < 12; i++)
                    {
                        if (eighths)
                        {
                            byte e = r.ReadByte();
                            c.Edges[i] = Edge((e & 0xF) * Nudge, (e >> 4) * Nudge);
                        }
                        else c.Edges[i] = r.ReadUInt16();
                    }
                }
                if (kind >= 4) r.Read(c.Tex, 0, 6);
                if (kind >= 6) r.Read(c.Tile, 0, 6);
                if (kind >= 8) r.Read(c.Surf, 0, 6);
                if (kind >= 10) r.Read(c.Grip, 0, 6);
                if (kind >= 12) r.Read(c.Uv, 0, 18);
                break;
            }
            return c;
        }
    }
}
