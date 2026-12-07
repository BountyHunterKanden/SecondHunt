using System;
using System.Collections.Generic;
using OpenTK.Mathematics;

// E8: imported meshes turned into blocks (convert to blocks) and the heightfield brush (hills).
namespace MphRecomp.Arenas.Editor
{
    public sealed partial class BlockWorld
    {
        public readonly record struct SourceTri(Vector3 A, Vector3 B, Vector3 C, int Tex, byte Surf, byte Grip);

        // the grid-g cells a convert of these triangles (world units) would cover, before any are made (clip: only inside
        // that box, in steps, min inclusive / max exclusive)
        public static long ConvertCells(IReadOnlyList<SourceTri> tris, int g, (Vector3i Min, Vector3i Max)? clip = null)
        {
            (Vector3i lo, Vector3i n) = ConvertBox(tris, g, clip);
            return (long)n.X * n.Y * n.Z;
        }

        static (Vector3i Lo, Vector3i N) ConvertBox(IReadOnlyList<SourceTri> tris, int g, (Vector3i Min, Vector3i Max)? clip = null)
        {
            Vector3 min = new(float.MaxValue), max = new(float.MinValue);
            foreach (SourceTri t in tris)
            {
                min = Vector3.ComponentMin(min, Vector3.ComponentMin(t.A, Vector3.ComponentMin(t.B, t.C)));
                max = Vector3.ComponentMax(max, Vector3.ComponentMax(t.A, Vector3.ComponentMax(t.B, t.C)));
            }
            if (tris.Count == 0) return (Vector3i.Zero, Vector3i.Zero);
            Vector3i lo = new(), hi = new();
            for (int a = 0; a < 3; a++)
            {
                // a cell more on each side: a face on a grid line belongs to the cell behind it
                lo[a] = Math.Clamp(((int)MathF.Floor((min[a] - Origin[a]) / Unit / g) - 1) * g, 0, Size);
                hi[a] = Math.Clamp(((int)MathF.Ceiling((max[a] - Origin[a]) / Unit / g) + 1) * g, 0, Size);
                // survey batch 1: a region convert keeps to the area's box (on the convert's grid). The inside test
                // still counts every crossing along a ray, so a box through the middle of a closed room fills right.
                if (clip is (Vector3i cMin, Vector3i cMax))
                {
                    lo[a] = Math.Max(lo[a], (int)MathF.Floor((float)cMin[a] / g) * g);
                    hi[a] = Math.Min(hi[a], (int)MathF.Ceiling((float)cMax[a] / g) * g);
                }
            }
            return (lo, new Vector3i(Math.Max(hi.X - lo.X, 0) / g, Math.Max(hi.Y - lo.Y, 0) / g, Math.Max(hi.Z - lo.Z, 0) / g));
        }

        // convert to blocks: the triangles' solid turned into grid-g blocks, added to what is there (cells the mesh doesn't
        // fill are left alone). A cell is solid where the surface passes through it (each triangle sampled at under half a
        // cell, the sample pushed a hair behind the face so a face on a grid line fills the cell behind it), or where it is
        // inside the mesh: a ray through the cell's middle crosses the surface an odd number of times on both sides, on at
        // least two of the three axes (so an open mesh, a lone floor or a room missing a wall, doesn't flood). The tops then
        // follow the slopes: each top corner of a solid cell with air over it drops to the highest upward face under it in
        // the cell (in 24ths, like the ramp tool), so ramps and hills come out as slopes and curves as small steps.
        // Every face of a block gets the texture, surface and grip of the triangle that filled it. Returns the cells made.
        public int Convert(IReadOnlyList<SourceTri> tris, int g, (Vector3i Min, Vector3i Max)? clip = null)
        {
            (Vector3i lo, Vector3i n) = ConvertBox(tris, g, clip);
            if (n.X == 0 || n.Y == 0 || n.Z == 0) return 0;
            float cell = g * Unit;
            Vector3 org = ToWorld(lo);
            int Index(int x, int y, int z) => (z * n.Y + y) * n.X + x;
            var solid = new bool[n.X * n.Y * n.Z];
            var from = new int[n.X * n.Y * n.Z];   // the source triangle + 1 that filled the cell
            Vector3i CellOf(Vector3 p) => new((int)MathF.Floor((p.X - org.X) / cell), (int)MathF.Floor((p.Y - org.Y) / cell),
                (int)MathF.Floor((p.Z - org.Z) / cell));
            bool Inside(Vector3i c) => c.X >= 0 && c.Y >= 0 && c.Z >= 0 && c.X < n.X && c.Y < n.Y && c.Z < n.Z;

            // the shell
            for (int t = 0; t < tris.Count; t++)
            {
                SourceTri tri = tris[t];
                Vector3 nrm = Vector3.Cross(tri.B - tri.A, tri.C - tri.A);
                if (nrm.LengthSquared < 1e-12f) continue;
                nrm.Normalize();
                Vector3 back = -nrm * (cell * 1e-3f);
                float edge = MathF.Max((tri.B - tri.A).Length, MathF.Max((tri.C - tri.B).Length, (tri.A - tri.C).Length));
                int steps = Math.Max(1, (int)MathF.Ceiling(edge / (cell * 0.45f)));
                for (int i = 0; i <= steps; i++)
                {
                    for (int j = 0; i + j <= steps; j++)
                    {
                        Vector3 p = tri.A + (tri.B - tri.A) * ((float)i / steps) + (tri.C - tri.A) * ((float)j / steps) + back;
                        Vector3i c = CellOf(p);
                        if (!Inside(c)) continue;
                        int k = Index(c.X, c.Y, c.Z);
                        // a cell keeps the triangle facing up the most, so a floor's texture wins over the wall's under it
                        if (!solid[k] || nrm.Y > Vector3.Cross(tris[from[k] - 1].B - tris[from[k] - 1].A, tris[from[k] - 1].C - tris[from[k] - 1].A).Normalized().Y + 1e-3f)
                        {
                            solid[k] = true;
                            from[k] = t + 1;
                        }
                    }
                }
            }

            // the inside: crossings along each axis through the cell middles
            var votes = new byte[n.X * n.Y * n.Z];
            for (int a = 0; a < 3; a++)
            {
                int u = (a + 1) % 3, v = (a + 2) % 3;
                var hits = new List<float>?[n[u] * n[v]];
                foreach (SourceTri tri in tris)
                {
                    Vector2 pa = new(tri.A[u], tri.A[v]), pb = new(tri.B[u], tri.B[v]), pc = new(tri.C[u], tri.C[v]);
                    float area = (pb.X - pa.X) * (pc.Y - pa.Y) - (pb.Y - pa.Y) * (pc.X - pa.X);
                    if (MathF.Abs(area) < 1e-12f) continue;   // edge-on to this axis
                    int u0 = Math.Max(0, (int)MathF.Floor((MathF.Min(pa.X, MathF.Min(pb.X, pc.X)) - org[u]) / cell - 0.5f));
                    int u1 = Math.Min(n[u] - 1, (int)MathF.Ceiling((MathF.Max(pa.X, MathF.Max(pb.X, pc.X)) - org[u]) / cell - 0.5f));
                    int v0 = Math.Max(0, (int)MathF.Floor((MathF.Min(pa.Y, MathF.Min(pb.Y, pc.Y)) - org[v]) / cell - 0.5f));
                    int v1 = Math.Min(n[v] - 1, (int)MathF.Ceiling((MathF.Max(pa.Y, MathF.Max(pb.Y, pc.Y)) - org[v]) / cell - 0.5f));
                    for (int iu = u0; iu <= u1; iu++)
                    {
                        for (int iv = v0; iv <= v1; iv++)
                        {
                            // the ray's spot, nudged off the exact middle so it never runs along an edge shared by two triangles
                            Vector2 q = new(org[u] + (iu + 0.5f) * cell + cell * 1.3e-4f, org[v] + (iv + 0.5f) * cell + cell * 0.7e-4f);
                            float w0 = ((pb.X - q.X) * (pc.Y - q.Y) - (pb.Y - q.Y) * (pc.X - q.X)) / area;
                            float w1 = ((pc.X - q.X) * (pa.Y - q.Y) - (pc.Y - q.Y) * (pa.X - q.X)) / area;
                            float w2 = 1 - w0 - w1;
                            if (w0 < 0 || w1 < 0 || w2 < 0) continue;
                            float at = w0 * tri.A[a] + w1 * tri.B[a] + w2 * tri.C[a];
                            (hits[iu + iv * n[u]] ??= new List<float>()).Add(at);
                        }
                    }
                }
                for (int iu = 0; iu < n[u]; iu++)
                {
                    for (int iv = 0; iv < n[v]; iv++)
                    {
                        List<float>? list = hits[iu + iv * n[u]];
                        if (list == null || list.Count < 2) continue;
                        list.Sort();
                        int below = 0;
                        for (int ia = 0; ia < n[a]; ia++)
                        {
                            float mid = org[a] + (ia + 0.5f) * cell;
                            while (below < list.Count && list[below] < mid) below++;
                            if ((below & 1) == 0 || ((list.Count - below) & 1) == 0) continue;
                            var c = new Vector3i();
                            c[a] = ia;
                            c[u] = iu;
                            c[v] = iv;
                            votes[Index(c.X, c.Y, c.Z)]++;
                        }
                    }
                }
            }

            // each corner's surface height: the highest upward face at that (x, z), looked up per top cell
            var down = new List<(float Y, int Tri)>?[(n.X + 1) * (n.Z + 1)];
            for (int t = 0; t < tris.Count; t++)
            {
                SourceTri tri = tris[t];
                Vector3 nrm = Vector3.Cross(tri.B - tri.A, tri.C - tri.A);
                if (nrm.LengthSquared < 1e-12f || nrm.Normalized().Y < 0.3f) continue;
                Vector2 pa = new(tri.A.X, tri.A.Z), pb = new(tri.B.X, tri.B.Z), pc = new(tri.C.X, tri.C.Z);
                float area = (pb.X - pa.X) * (pc.Y - pa.Y) - (pb.Y - pa.Y) * (pc.X - pa.X);
                if (MathF.Abs(area) < 1e-12f) continue;
                int x0 = Math.Max(0, (int)MathF.Floor((MathF.Min(pa.X, MathF.Min(pb.X, pc.X)) - org.X) / cell));
                int x1 = Math.Min(n.X, (int)MathF.Ceiling((MathF.Max(pa.X, MathF.Max(pb.X, pc.X)) - org.X) / cell));
                int z0 = Math.Max(0, (int)MathF.Floor((MathF.Min(pa.Y, MathF.Min(pb.Y, pc.Y)) - org.Z) / cell));
                int z1 = Math.Min(n.Z, (int)MathF.Ceiling((MathF.Max(pa.Y, MathF.Max(pb.Y, pc.Y)) - org.Z) / cell));
                const float In = -1e-4f;   // a corner on the triangle's edge counts
                for (int ix = x0; ix <= x1; ix++)
                {
                    for (int iz = z0; iz <= z1; iz++)
                    {
                        Vector2 q = new(org.X + ix * cell, org.Z + iz * cell);
                        float w0 = ((pb.X - q.X) * (pc.Y - q.Y) - (pb.Y - q.Y) * (pc.X - q.X)) / area;
                        float w1 = ((pc.X - q.X) * (pa.Y - q.Y) - (pc.Y - q.Y) * (pa.X - q.X)) / area;
                        float w2 = 1 - w0 - w1;
                        if (w0 < In || w1 < In || w2 < In) continue;
                        (down[ix + iz * (n.X + 1)] ??= new()).Add((w0 * tri.A.Y + w1 * tri.B.Y + w2 * tri.C.Y, t));
                    }
                }
            }

            int made = 0;
            int common = 0;
            {
                var count = new Dictionary<int, int>();
                foreach (int f in from) if (f > 0) count[f - 1] = count.GetValueOrDefault(f - 1) + 1;
                int best = -1;
                foreach ((int t, int c) in count) if (c > best) { best = c; common = t; }
            }
            for (int z = 0; z < n.Z; z++)
            {
                for (int y = 0; y < n.Y; y++)
                {
                    for (int x = 0; x < n.X; x++)
                    {
                        int k = Index(x, y, z);
                        if (!solid[k] && votes[k] < 2) continue;
                        Vector3i p = lo + new Vector3i(x, y, z) * g;
                        if (!InWorld(p, g)) continue;
                        SourceTri src = tris[from[k] > 0 ? from[k] - 1 : common];
                        Cube c = At(p, g);
                        c.Children = null;
                        c.Solid = true;
                        Array.Fill(c.Edges, FullEdge);
                        c.ClearFaces();
                        Array.Fill(c.Tex, (byte)src.Tex);
                        Array.Fill(c.Surf, src.Surf);
                        Array.Fill(c.Grip, src.Grip);
                        made++;
                        bool airAbove = y + 1 >= n.Y || (!solid[Index(x, y + 1, z)] && votes[Index(x, y + 1, z)] < 2);
                        if (!airAbove) continue;
                        float bottom = org.Y + y * cell, top = bottom + cell;
                        for (int bx = 0; bx < 2; bx++)
                        {
                            for (int bz = 0; bz < 2; bz++)
                            {
                                List<(float Y, int Tri)>? list = down[x + bx + (z + bz) * (n.X + 1)];
                                if (list == null) continue;
                                // the highest face at the corner not above this cell's top (a hair over counts as the top)
                                float best = float.MinValue;
                                foreach ((float hy, _) in list)
                                {
                                    if (hy <= top + cell * 1e-3f && hy > best) best = hy;
                                }
                                // a face well under the cell is a cliff's foot (a wall's edge off the grid), not a slope:
                                // the corner stays up, so wall tops keep a square edge
                                if (best == float.MinValue || best < bottom - cell * 0.5f) continue;
                                int h = Math.Clamp((int)MathF.Round((best - bottom) / cell * Steps), 0, Steps);
                                c.Edges[EdgeIndex(1, bz, bx)] = Edge(0, h);
                            }
                        }
                        if (Collapsed(c))
                        {
                            c.Solid = false;
                            Array.Fill(c.Edges, FullEdge);
                            c.ClearFaces();
                            made--;
                        }
                    }
                }
            }
            if (made == 0) return 0;
            MergeAll();
            Version++;
            return made;
        }
    }
}
