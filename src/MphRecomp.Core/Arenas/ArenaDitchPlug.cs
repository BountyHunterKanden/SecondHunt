using System;
using System.Collections.Generic;
using System.Linq;
using OpenTK.Mathematics;

namespace MphRecomp.Arenas
{
    // A flat cap over a ditch narrower than a hunter, in a room's marked boxes (2026-12-05, session, owner
    // "shouldnt we cap JUST that?"). An imported room is a thin shell with nothing under it. On Monitor Station's west
    // shore, in the seam between the slab and the rock beside it (MPH 104.7 12.8 183), a player that lands in the V is
    // pushed from both sides, its centre crosses a face and it falls out of the room. Inside a box (Prime1Room.DitchPlugs)
    // each slot in the floor that is lower than the floor on both sides, has no flat bottom, steep sides, and stays
    // narrower than a hunter up to some height gets a flat floor at the height where it becomes as wide as a hunter.
    // Boxes only: run over whole arenas it capped thousands of harmless slots (rails, creases, rough rock) in every one.
    public static class ArenaDitchPlug
    {
        const float Grid = 0.2f;          // sample spacing
        const float Wide = 1.0f;          // a hunter's width: a slot under this is one a hunter gets wedged in
        const float FlatBottom = 0.4f;    // a slot with a bottom this wide (0.15 over its lowest point) is a channel, not a V
        const float MinDepth = 0.3f, MaxDepth = 1.5f; // the cap's height over the slot's lowest point
        const float LevelStep = 0.05f;
        const float Steep = 0.8f;         // rise over run of a side a hunter slides down

        public sealed class Result
        {
            public List<(Vector3 A, Vector3 B, Vector3 C)> Caps = new();
            public int Cells;
            public Vector3 Min = new(float.MaxValue), Max = new(float.MinValue);
        }

        public static Result Find(ArenaRaycaster ray, Vector3 boxMin, Vector3 boxMax)
        {
            // (the grid reaches a hunter's width past the box, for the slot's sides; only cells inside it are capped)
            float x0 = boxMin.X - Wide - Grid, z0 = boxMin.Z - Wide - Grid;
            int nx = (int)MathF.Ceiling((boxMax.X + Wide + Grid - x0) / Grid) + 1, nz = (int)MathF.Ceiling((boxMax.Z + Wide + Grid - z0) / Grid) + 1;
            // every column's up-facing surfaces, top down
            var cols = new float[nx * nz][];
            System.Threading.Tasks.Parallel.For(0, nx, ix =>
            {
                var found = new List<float>();
                for (int iz = 0; iz < nz; iz++)
                {
                    found.Clear();
                    float x = x0 + ix * Grid, z = z0 + iz * Grid, top = boxMax.Y + MaxDepth + 1, bottom = boxMin.Y - MaxDepth - 1;
                    while (top > bottom)
                    {
                        if (ray.Cast(new Vector3(x, top, z), new Vector3(x, bottom, z)) is not { } h) break;
                        float y = top - (top - bottom) * h.T;
                        if (h.Normal.Y > 0.05f) found.Add(y);
                        top = y - 0.05f;
                    }
                    cols[ix * nz + iz] = found.ToArray();
                }
            });
            // the surface a thing at height y beside this column would meet: its lowest one from 0.3 under y up
            float Surface(int ix, int iz, float y)
            {
                if (ix < 0 || iz < 0 || ix >= nx || iz >= nz) return float.NegativeInfinity;
                float[] c = cols[ix * nz + iz];
                for (int i = c.Length - 1; i >= 0; i--)
                {
                    if (c[i] >= y - 0.3f) return c[i];
                }
                return float.NegativeInfinity;
            }
            (int Dx, int Dz, float Step)[] axes = { (1, 0, Grid), (0, 1, Grid), (1, 1, Grid * 1.41421f), (1, -1, Grid * 1.41421f) };
            var result = new Result();
            var caps = new float[nx * nz];
            Array.Fill(caps, float.NegativeInfinity);
            System.Threading.Tasks.Parallel.For(0, nx, ix =>
            {
                var prof = new float[64];
                for (int iz = 0; iz < nz; iz++)
                {
                    float cx = x0 + ix * Grid, cz = z0 + iz * Grid;
                    if (cx < boxMin.X || cx > boxMax.X || cz < boxMin.Z || cz > boxMax.Z) continue;
                    foreach (float own in cols[ix * nz + iz])
                    {
                        if (own < boxMin.Y || own > boxMax.Y) continue;
                        float best = float.NegativeInfinity;
                        foreach ((int dx, int dz, float step) in axes)
                        {
                            int reach = (int)MathF.Ceiling(Wide / step) + 1;
                            for (int k = -reach; k <= reach; k++) prof[k + reach] = k == 0 ? own : Surface(ix + dx * k, iz + dz * k, own - MaxDepth);
                            // the highest level at which the slot around this cell is still narrower than a hunter
                            for (float level = own + MaxDepth; level >= own + LevelStep; level -= LevelStep)
                            {
                                if (!Bounds(prof, reach, level, out int lo, out int hi) || (hi - lo - 1) * step > Wide) continue;
                                float low = float.MaxValue;
                                int at = 0;
                                for (int k = lo + 1; k < hi; k++)
                                {
                                    if (prof[k + reach] < low) { low = prof[k + reach]; at = k; }
                                }
                                if (level - low > MaxDepth) continue;
                                if (level - low < MinDepth) break;
                                // no flat bottom: 0.15 over its lowest point it is under 0.4 m wide
                                if (!Bounds(prof, reach, low + 0.15f, out int flo, out int fhi, from: at) || (fhi - flo - 1) * step > FlatBottom) break;
                                // both sides too steep to stand on (rise over run from its lowest point): a hunter slides to the bottom
                                if ((level - low) / ((at - lo) * step) < Steep || (level - low) / ((hi - at) * step) < Steep) continue;
                                best = MathF.Max(best, level);
                                break;
                            }
                        }
                        if (best > caps[ix * nz + iz]) caps[ix * nz + iz] = best; // (one cap a column: its highest)
                    }
                }
            });
            for (int ix = 0; ix < nx; ix++)
            {
                for (int iz = 0; iz < nz; iz++)
                {
                    float y = caps[ix * nz + iz];
                    if (float.IsNegativeInfinity(y)) continue;
                    float x = x0 + ix * Grid, z = z0 + iz * Grid;
                    Vector3 a = new(x - Grid, y, z - Grid), b = new(x + Grid, y, z - Grid), c = new(x + Grid, y, z + Grid), d = new(x - Grid, y, z + Grid);
                    // facing up (MPH +Y)
                    foreach ((Vector3 p, Vector3 q, Vector3 r) in new[] { (a, b, c), (a, c, d) })
                    {
                        result.Caps.Add(Vector3.Cross(q - p, r - p).Y < 0 ? (p, r, q) : (p, q, r));
                    }
                    result.Cells++;
                    result.Min = Vector3.ComponentMin(result.Min, a);
                    result.Max = Vector3.ComponentMax(result.Max, c);
                }
            }
            return result;
        }

        // the nearest cell each side of `from` whose surface is at or over the level, with no open air between
        static bool Bounds(float[] prof, int reach, float level, out int lo, out int hi, int from = 0)
        {
            lo = hi = 0;
            if (prof[from + reach] >= level) return false;
            for (lo = from - 1; lo >= -reach; lo--)
            {
                if (float.IsNegativeInfinity(prof[lo + reach])) return false;
                if (prof[lo + reach] >= level) break;
            }
            for (hi = from + 1; hi <= reach; hi++)
            {
                if (float.IsNegativeInfinity(prof[hi + reach])) return false;
                if (prof[hi + reach] >= level) break;
            }
            return lo >= -reach && hi <= reach;
        }
    }
}
