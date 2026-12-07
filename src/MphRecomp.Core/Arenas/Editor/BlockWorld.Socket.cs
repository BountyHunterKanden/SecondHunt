using System;
using OpenTK.Mathematics;

namespace MphRecomp.Arenas.Editor
{
    // E7b wall sockets (docs/MAP_EDITOR.md section 6): a door, force field or element placed on a wall stands in it and
    // cuts its own opening, width x height from the floor in front of the wall, through the wall's thickness. Find says
    // where it would go, or why it can't (the editor's green / red ghost); Carve empties the cells.
    public sealed partial class BlockWorld
    {
        public const float SocketMaxDepth = 4;     // world units: thicker than that is not a wall to cut through

        public sealed class Socket
        {
            public string? Refused;                // null = it fits
            public int Axis, Side;                 // the wall face aimed at (axis 0 or 2; side 1 = it faces +axis)
            public Vector3i Min, Max;              // the opening's cells, in steps (inclusive)
            public Vector3 Bottom;                 // the item's spot: the opening's bottom middle, half way through the wall
            public Vector3 Normal;                 // out of the wall, toward the player who aimed
            public float Yaw;                      // an object facing along the normal (MapEditorScreen.ObjFacing)
            public float Depth;                    // the wall's thickness there, world units
            public Vector3 Low, High;              // the opening's box in world units (the ghost)
            internal int[,]? Runs;                 // solid cells per column (Carve empties just those)
        }

        // hit: the aimed point on the wall face (world); width, height: the opening (world units)
        // window: the opening sits round the aim's height instead of on the floor in front (a pane in a wall)
        public Socket FindSocket(Vector3 hit, int a, int s, float width, float height, bool window = false)
        {
            var k = new Socket { Axis = a, Side = s };
            if (a == 1)
            {
                k.Refused = "aim at a wall";
                return k;
            }
            int across = a == 0 ? 2 : 0;
            int outward = s == 1 ? 1 : -1;
            Vector3 hp = (hit - Origin) / Unit;
            int face = (int)MathF.Round(hp[a]);                  // the face plane, in steps
            int front = s == 1 ? face : face - 1;                // the first cell outside the wall
            int inside = s == 1 ? face - 1 : face;               // the first wall cell
            int w = Math.Max(1, (int)MathF.Round(width / Unit)), h = Math.Max(1, (int)MathF.Round(height / Unit));
            // centred on the aim, on whole steps (an even width on a step line, an odd one on a cell)
            int u0 = (int)MathF.Round(hp[across] - w / 2f);
            k.Normal = Vector3.Zero;
            k.Normal[a] = outward;
            k.Yaw = MathF.Atan2(k.Normal.X, -k.Normal.Z);
            if (k.Yaw < 0) k.Yaw += MathF.Tau;

            bool Solid(int ua, int uu, int y)
            {
                var p = new Vector3i();
                p[a] = ua; p[across] = uu; p.Y = y;
                if (!InWorld(p, 1)) return true;
                return LeafAt(p).Leaf.Solid;
            }

            // the floor in front of the wall, below the aim (a window: centred on the aim)
            int uc = u0 + w / 2;
            int y0 = (int)MathF.Floor(hp.Y), bottom = window ? (int)MathF.Round(hp.Y - h / 2f) : -1;
            for (int y = y0; !window && y >= Math.Max(0, y0 - 16 * 4); y--)
            {
                if (Solid(front, uc, y))
                {
                    bottom = y + 1;
                    break;
                }
            }
            if (bottom < 0)
            {
                k.Refused = "no floor in front of the wall (within 16 units below)";
                return k;
            }
            k.Min = new Vector3i();
            k.Max = new Vector3i();
            k.Min.Y = bottom; k.Max.Y = bottom + h - 1;
            k.Min[across] = u0; k.Max[across] = u0 + w - 1;
            float Units(int steps) => steps * Unit;

            // the wall must cover the whole opening on its face
            int tall = 0;
            while (tall < h && Solid(inside, uc, bottom + tall)) tall++;
            if (tall == 0)
            {
                k.Refused = window ? "no wall at the bottom of the opening here" : "no wall at floor level here";
                return k;
            }
            if (tall < h)
            {
                k.Refused = $"the wall is only {Units(tall):0.##} tall here; the opening needs {Units(h):0.##}";
                return k;
            }
            int left = 0, right = 0;
            while (left < w / 2 && Solid(inside, uc - 1 - left, bottom)) left++;
            while (right < w - w / 2 && Solid(inside, uc + right, bottom)) right++;
            if (left < w / 2 || right < w - w / 2)
            {
                k.Refused = $"not enough wall: only {Units(left + right):0.##} wide here, the opening needs {Units(w):0.##}";
                return k;
            }
            // how deep each column goes, and room on both sides
            int maxSteps = (int)(SocketMaxDepth / Unit);
            k.Runs = new int[w, h];
            int deepest = 0;
            for (int u = 0; u < w; u++)
            {
                for (int v = 0; v < h; v++)
                {
                    int d = 0;
                    while (d <= maxSteps && Solid(inside - outward * d, u0 + u, bottom + v)) d++;
                    if (d == 0)
                    {
                        k.Refused = "the wall has a hole in the opening's way: fill it or aim elsewhere";
                        return k;
                    }
                    if (d > maxSteps)
                    {
                        k.Refused = window
                            ? $"the wall is too thick for a window here: over {SocketMaxDepth:0} units deep (or nothing behind it); thin the wall or aim at a thinner one"
                            : $"too thick to cut through (over {SocketMaxDepth:0} units) or nothing behind it";
                        return k;
                    }
                    k.Runs[u, v] = d;
                    deepest = Math.Max(deepest, d);
                }
            }
            for (int v = 0; v < h; v++)
            {
                if (Solid(front, uc, bottom + v))
                {
                    k.Refused = "not enough room in front of the wall";
                    return k;
                }
                if (Solid(inside - outward * k.Runs[w / 2, v], uc, bottom + v))
                {
                    k.Refused = "not enough room behind the wall";
                    return k;
                }
            }
            k.Depth = Units(deepest);
            int back = inside - outward * (deepest - 1);
            k.Min[a] = Math.Min(inside, back); k.Max[a] = Math.Max(inside, back);
            k.Low = ToWorld(k.Min);
            k.High = ToWorld(k.Max + Vector3i.One);
            Vector3 spot = (k.Low + k.High) / 2;
            spot.Y = k.Low.Y;
            k.Bottom = spot;
            return k;
        }

        // empties the opening's wall cells (only those: a block behind a thinner part of the wall stays)
        public bool Carve(Socket k)
        {
            if (k.Refused != null || k.Runs == null) return false;
            int a = k.Axis, across = a == 0 ? 2 : 0, outward = k.Side == 1 ? 1 : -1;
            int inside = outward == 1 ? k.Max[a] : k.Min[a];
            for (int u = 0; u < k.Runs.GetLength(0); u++)
            {
                for (int v = 0; v < k.Runs.GetLength(1); v++)
                {
                    for (int d = 0; d < k.Runs[u, v]; d++)
                    {
                        var p = new Vector3i();
                        p[a] = inside - outward * d; p[across] = k.Min[across] + u; p.Y = k.Min.Y + v;
                        SetSolid(p, 1, false, merge: false);
                    }
                }
            }
            MergeAll();
            Version++;
            return true;
        }
    }
}
