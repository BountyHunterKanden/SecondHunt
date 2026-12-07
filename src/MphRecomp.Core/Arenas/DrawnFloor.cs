using System;
using System.Collections.Generic;
using MphRecomp.Import.Retro;
using OpenTK.Mathematics;

namespace MphRecomp.Arenas
{
    // A Prime room's floor collision made to match its drawn floor inside given boxes (owner 2026-12-02, Phendrana
    // Shorelines out of bounds: "can you make the collision of the floor im standing on match the floor? its out of bounds
    // and so the collision doesnt match the geometry"). Retro's collision there is a rough hull up to ~4 units off the
    // drawn snow. In a box, where the top drawn floor and the nearest collision floor are 0.3..4 apart, that collision
    // floor triangle goes, and the drawn floor triangles over everything it covered come in instead (EchoesArena.Import).
    // Floors only (faces up more than MinUp): walls and the floors that already match are kept. tools: -oobfloor.
    public static class DrawnFloor
    {
        const float Cell = 0.5f, MinUp = 0.3f, Match = 0.3f, Far = 4f, TopLayer = 0.6f, Margin = 8f;

        public sealed class Result
        {
            // collision triangles (Mrea.Collision indices) to leave out
            public readonly HashSet<int> Drop = new();
            // drawn triangles to add (facing up); Steep = none of the floors they replace were Prime floor material
            public readonly List<(Vector3 A, Vector3 B, Vector3 C, Mrea.Surface Surface, bool Steep)> Add = new();
            public int Cells;
        }

        static bool In((Vector3 Min, Vector3 Max) box, Vector3 p, float margin)
            => p.X >= box.Min.X - margin && p.X <= box.Max.X + margin && p.Z >= box.Min.Z - margin && p.Z <= box.Max.Z + margin
                && p.Y >= box.Min.Y - margin && p.Y <= box.Max.Y + margin;

        // the cells a triangle covers (cell middles inside it in XZ, else the one under its middle) and its height at each
        static IEnumerable<((int, int) Cell, float Y)> Cover(Vector3 a, Vector3 b, Vector3 c)
        {
            float mnx = MathF.Min(a.X, MathF.Min(b.X, c.X)), mxx = MathF.Max(a.X, MathF.Max(b.X, c.X));
            float mnz = MathF.Min(a.Z, MathF.Min(b.Z, c.Z)), mxz = MathF.Max(a.Z, MathF.Max(b.Z, c.Z));
            float d = (b.Z - c.Z) * (a.X - c.X) + (c.X - b.X) * (a.Z - c.Z);
            bool any = false;
            if (MathF.Abs(d) > 1e-9f && (mxx - mnx) * (mxz - mnz) / (Cell * Cell) < 200000)
            {
                for (int ix = (int)MathF.Floor(mnx / Cell); ix <= (int)MathF.Floor(mxx / Cell); ix++)
                    for (int iz = (int)MathF.Floor(mnz / Cell); iz <= (int)MathF.Floor(mxz / Cell); iz++)
                    {
                        float px = (ix + 0.5f) * Cell, pz = (iz + 0.5f) * Cell;
                        float l1 = ((b.Z - c.Z) * (px - c.X) + (c.X - b.X) * (pz - c.Z)) / d;
                        float l2 = ((c.Z - a.Z) * (px - c.X) + (a.X - c.X) * (pz - c.Z)) / d;
                        float l3 = 1 - l1 - l2;
                        if (l1 < -1e-4f || l2 < -1e-4f || l3 < -1e-4f) continue;
                        any = true;
                        yield return ((ix, iz), l1 * a.Y + l2 * b.Y + l3 * c.Y);
                    }
            }
            if (!any)
            {
                Vector3 m = (a + b + c) / 3;
                yield return (((int)MathF.Floor(m.X / Cell), (int)MathF.Floor(m.Z / Cell)), m.Y);
            }
        }

        public static Result Find(Mrea.Collision col, Cmdl geo, Func<float, float, float, Vector3> map, IReadOnlyList<(Vector3 Min, Vector3 Max)> boxes)
        {
            var r = new Result();
            bool Near(Vector3 p, float margin) { foreach (var bx in boxes) if (In(bx, p, margin)) return true; return false; }
            bool InBox(Vector3 p) => Near(p, 0);

            // the top drawn floor per cell (see-through materials left out), and each drawn floor triangle's cells
            var top = new Dictionary<(int, int), float>();
            var drawn = new List<(Vector3 A, Vector3 B, Vector3 C, List<((int, int) Cell, float Y)> Cells)>();
            for (int t = 0; t < geo.TriangleCount; t++)
            {
                int mi = geo.TriangleMaterial[t];
                if (mi >= 0 && mi < geo.Materials.Length && (geo.Materials[mi].Flags & Cmdl.DepthSort) != 0) continue;
                Vector3 P(int k) { Cmdl.Corner q = geo.Triangles[3 * t + k]; return map(geo.Positions[3 * q.P], geo.Positions[3 * q.P + 1], geo.Positions[3 * q.P + 2]); }
                Vector3 a = P(0), b = P(1), c = P(2);
                Vector3 n = Vector3.Cross(b - a, c - a);
                if (n.LengthSquared < 1e-12f) continue;
                n.Normalize();
                if (MathF.Abs(n.Y) < MinUp || !Near((a + b + c) / 3, Margin)) continue;
                if (n.Y < 0) (b, c) = (c, b);   // (Prime's render winding: made to face up)
                var cells = new List<((int, int), float)>(Cover(a, b, c));
                foreach (((int, int) k, float y) in cells) top[k] = top.TryGetValue(k, out float h) ? MathF.Max(h, y) : y;
                drawn.Add((a, b, c, cells));
            }

            // the collision floors per cell
            var floors = new Dictionary<(int, int), List<(float Y, int Tri)>>();
            var colCells = new Dictionary<int, List<((int, int) Cell, float Y)>>();
            for (int t = 0; t < col.TriangleCount; t++)
            {
                Vector3 V(int k) { int i = col.Triangles[3 * t + k]; return map(col.Vertices[3 * i], col.Vertices[3 * i + 1], col.Vertices[3 * i + 2]); }
                Vector3 a = V(0), b = V(1), c = V(2);
                Vector3 n = Vector3.Cross(b - a, c - a);
                if (n.LengthSquared < 1e-12f) continue;
                n.Normalize();
                if (n.Y < MinUp || !Near((a + b + c) / 3, Margin)) continue;
                var cells = new List<((int, int), float)>(Cover(a, b, c));
                colCells[t] = cells;
                foreach (((int, int) k, float y) in cells)
                {
                    if (!floors.TryGetValue(k, out var l)) floors[k] = l = new();
                    l.Add((y, t));
                }
            }

            // cells in a box where the nearest collision floor is off the top drawn floor: that collision floor goes
            foreach (((int, int) k, float d) in top)
            {
                var mid = new Vector3((k.Item1 + 0.5f) * Cell, d, (k.Item2 + 0.5f) * Cell);
                if (!InBox(mid) || !floors.TryGetValue(k, out var l)) continue;
                (float Y, int Tri) best = l[0];
                foreach (var f in l) if (MathF.Abs(f.Y - d) < MathF.Abs(best.Y - d)) best = f;
                float gap = MathF.Abs(best.Y - d);
                if (gap <= Match || gap > Far) continue;
                r.Cells++;
                r.Drop.Add(best.Tri);
            }

            // everything a dropped floor covered gets the drawn floor's top layer there
            var covered = new Dictionary<(int, int), bool>();   // cell -> a dropped floor there was Prime floor material
            var surface = new Dictionary<(int, int), Mrea.Surface>();
            foreach (int t in r.Drop)
            {
                ulong flags = col.TriangleFlags[t];
                bool floorMat = (flags & (1UL << 31)) != 0;
                foreach (((int, int) k, float _) in colCells[t])
                {
                    covered[k] = (covered.TryGetValue(k, out bool fm) && fm) || floorMat;
                    surface.TryAdd(k, Mrea.Collision.SurfaceOf(flags));
                }
            }
            foreach (var (a, b, c, cells) in drawn)
            {
                bool add = false, floorMat = false;
                Mrea.Surface s = Mrea.Surface.Snow;
                foreach (((int, int) k, float y) in cells)
                {
                    if (!covered.TryGetValue(k, out bool fm) || !top.TryGetValue(k, out float d) || d - y > TopLayer) continue;
                    if (!add) s = surface[k];
                    add = true;
                    floorMat |= fm;
                }
                if (add) r.Add.Add((a, b, c, s, !floorMat));
            }
            return r;
        }
    }
}
