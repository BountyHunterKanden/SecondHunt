using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using MphRecomp.Arenas.Editor;
using OpenTK.Mathematics;

namespace MphRead
{
    // -mmsurvey solidshadow [file=<today's MphRecomp.Core.dll>]: free solids, wedges and cylinders cast baked shadows
    // (docs/MAP_EDITOR.md 4c "Plan: free solids cast baked shadows", owner build GO 2026-11-28 [72c1bb01]). Samples the
    // floor's corner light (MapLighting.LightAt = a Relight corner's) in a dark room with one point, spot or directional light
    // at a time, and checks it against an exact reference worked out here from the shapes' own half-spaces (unit box, wedge,
    // n-sided ring; not SolidMesher's planes), with the bake's conventions (the corner lifted 0.05 off its face, the ray
    // from 0.1 to 0.3 short of the light) or without them (the true point to the light):
    // - a block wall vs the same wall as one free solid: every difference is on the shadow's outline (or the block march
    //   stepping over a corner sliver, chord under its 0.2 step); the solid matches the reference everywhere
    // - walls 1, 0.25, 0.1, 0.05, 0.02 thick shade the floor the reference says; every point the bake lights that the true
    //   geometry shades (and the other way) traced to its cause
    // - a turned wall, a doorway carved in a solid wall (light through the hole only), B4's rim (a block wall carved 0.1 off
    //   the grid), a wedge and a cylinder (each the same as the free solid made from it, and as the reference)
    // - what casts: arches, stairs, bent shapes don't; a hidden layer's solid drops its shadow in the editor's view relight
    // - maps without pieces: byte-identical colours to today's build (file=, loaded on its own), with pieces never brighter
    // - relight time with and without the test on the dev-data2 maps (lights added to those without) and a 512-piece map
    internal static class MapSolidShadowTest
    {
        const float U = BlockWorld.Unit;
        const float Ambient = 0.2f;
        static int _fails;
        static readonly Vector3 Up = Vector3.UnitY;

        static void Check(bool ok, string what)
        {
            Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what);
            if (!ok) _fails++;
        }

        public static int Run(string? today)
        {
            _fails = 0;
            var clock = Stopwatch.StartNew();
            Console.WriteLine("free-solid shadows:");
            BlockVsSolid();
            Thin();
            Shapes();
            WhatCasts();
            Today(today);
            Timing();
            Console.WriteLine($"free-solid shadows: {(_fails == 0 ? "all ok" : $"{_fails} FAILED")} ({clock.Elapsed.TotalSeconds:0.0} s)");
            return _fails;
        }

        // ---- worlds, shapes, lights ----

        static Vector3i St(Vector3 w) => new((int)MathF.Round((w.X - BlockWorld.Origin.X) / U), (int)MathF.Round((w.Y - BlockWorld.Origin.Y) / U), (int)MathF.Round((w.Z - BlockWorld.Origin.Z) / U));

        // blocks of `step` units filling lo..hi
        static void Fill(BlockWorld w, Vector3 lo, Vector3 hi, float step = 1)
        {
            int gs = (int)MathF.Round(step / U);
            for (float x = lo.X; x < hi.X - 1e-3f; x += step)
                for (float y = lo.Y; y < hi.Y - 1e-3f; y += step)
                    for (float z = lo.Z; z < hi.Z - 1e-3f; z += step)
                        w.SetSolid(St(new Vector3(x, y, z)), gs, true, merge: false);
        }

        static BlockWorld Floor(float half = 14)
        {
            var w = new BlockWorld();
            Fill(w, new Vector3(-half, -1, -half), new Vector3(half, 0, half));
            w.MergeAll();
            return w;
        }

        static MapMarker Solid(Vector3 lo, Vector3 hi, float yawDeg = 0) =>
            MapSolidTest.Solid(new Vector3((lo.X + hi.X) / 2, lo.Y, (lo.Z + hi.Z) / 2), hi - lo, yawDeg);

        static MapMarker Shape(int type, Vector3 at, Vector3 size, float yawDeg = 0, int segments = 0) => new()
        {
            Kind = MapMarker.Shape, ItemType = type, X = at.X, Y = at.Y, Z = at.Z, SX = size.X, SY = size.Y, SZ = size.Z,
            Yaw = MathHelper.DegreesToRadians(yawDeg), Segments = segments,
        };

        // the free solid made from a wedge or cylinder (as Convert does): the same box and turn
        static MapMarker AsSolid(MapMarker shape)
        {
            MapMarker m = shape.Clone();
            m.Faces = SolidMesher.FromShape(shape, MapMarker.SegmentsMax + 2)!;
            m.ItemType = MapMarker.ShapeSolid;
            SolidMesher.Normalize(m);
            return m;
        }

        enum Kind { Point, Spot, Sun }
        static readonly Kind[] Kinds = { Kind.Point, Kind.Spot, Kind.Sun };

        static MapLighting.Point LightOf(Kind k)
        {
            switch (k)
            {
            case Kind.Point:
                return new MapLighting.Point(new Vector3(0, 4.5f, -4), Vector3.One, 16, MapLighting.PointType, Vector3.UnitZ, 0, 0);
            case Kind.Spot:
            {
                var at = new Vector3(0, 3.5f, -4);
                float cone = MathHelper.DegreesToRadians(35);
                return new MapLighting.Point(at, Vector3.One, 16, MapLighting.SpotType, Vector3.Normalize(new Vector3(0, 0, 5) - at), MathF.Cos(cone), MathF.Cos(cone * 0.6f));
            }
            default:
                return new MapLighting.Point(Vector3.Zero, Vector3.One, 0, MapLighting.SunType, Vector3.Normalize(new Vector3(0, -0.6f, 1)), 0, 0);
            }
        }

        static MapLighting Lighting(Kind k, IEnumerable<MapMarker>? casters = null)
        {
            var l = new MapLighting { Ambient = Ambient, Sun = 0 };
            l.Lights.Add(LightOf(k));
            if (casters != null) l.Casters.AddRange(casters);
            return l;
        }

        static IEnumerable<Vector3> Samples(float x0 = -8, float x1 = 8, float z0 = -8, float z1 = 10, float step = 0.25f)
        {
            for (float x = x0; x <= x1 + 1e-4f; x += step)
                for (float z = z0; z <= z1 + 1e-4f; z += step)
                    yield return new Vector3(x, 0, z);
        }

        static float Diff(Vector3 a, Vector3 b) => MathF.Max(MathF.Abs(a.X - b.X), MathF.Max(MathF.Abs(a.Y - b.Y), MathF.Abs(a.Z - b.Z)));
        static bool Lit(Vector3 c) => c.X - Ambient > 1e-4f;

        // ---- the reference: shapes as half-spaces in their unit box (n . q <= d), turned and sized ----

        sealed record Ref(Vector3 At, Vector3 Size, Quaternion Turn, (Vector3d N, double D)[] Half, bool Hole);

        static Quaternion TurnOf(float yawDeg) => Quaternion.FromAxisAngle(Vector3.UnitY, MathHelper.DegreesToRadians(yawDeg));

        static readonly (Vector3d, double)[] UnitBox =
        {
            (Vector3d.UnitX, 0.5), (-Vector3d.UnitX, 0.5), (Vector3d.UnitY, 1), (-Vector3d.UnitY, 0), (Vector3d.UnitZ, 0.5), (-Vector3d.UnitZ, 0.5),
        };

        static Ref BoxRef(Vector3 lo, Vector3 hi, float yawDeg = 0, bool hole = false) =>
            new(new Vector3((lo.X + hi.X) / 2, lo.Y, (lo.Z + hi.Z) / 2), hi - lo, TurnOf(yawDeg), UnitBox, hole);

        // a wedge high at +Z: y <= z + 0.5
        static Ref WedgeRef(MapMarker m) => new(new Vector3(m.X, m.Y, m.Z), new Vector3(m.SX, m.SY, m.SZ), TurnOf(MathHelper.RadiansToDegrees(m.Yaw)),
            new (Vector3d, double)[] { (Vector3d.UnitX, 0.5), (-Vector3d.UnitX, 0.5), (-Vector3d.UnitY, 0), (Vector3d.UnitZ, 0.5), (new Vector3d(0, 1, -1).Normalized(), 0.5 / Math.Sqrt(2)) }, false);

        // an n-sided ring of radius 0.5 (corners at tau (k + 0.5) / n - pi / 2), y 0..1
        static Ref RingRef(MapMarker m)
        {
            int n = m.ShapeSegmentCount();
            var half = new List<(Vector3d, double)> { (Vector3d.UnitY, 1), (-Vector3d.UnitY, 0) };
            for (int k = 0; k < n; k++)
            {
                double phi = Math.Tau * (k + 1) / n - Math.PI / 2;
                half.Add((new Vector3d(Math.Cos(phi), 0, Math.Sin(phi)), 0.5 * Math.Cos(Math.PI / n)));
            }
            return new(new Vector3(m.X, m.Y, m.Z), new Vector3(m.SX, m.SY, m.SZ), TurnOf(MathHelper.RadiansToDegrees(m.Yaw)), half.ToArray(), false);
        }

        // the stretch of from + dir t (t0..t1) inside the shape, or null
        static (double In, double Out)? Stretch(Ref s, Vector3 from, Vector3 dir, double t0, double t1)
        {
            Quaternion inv = Quaternion.Invert(s.Turn);
            Vector3 q0f = Vector3.Transform(from - s.At, inv), ldf = Vector3.Transform(dir, inv);
            var q0 = new Vector3d(q0f.X / s.Size.X, q0f.Y / s.Size.Y, q0f.Z / s.Size.Z);
            var ld = new Vector3d(ldf.X / s.Size.X, ldf.Y / s.Size.Y, ldf.Z / s.Size.Z);
            double enter = t0, exit = t1;
            foreach ((Vector3d n, double d) in s.Half)
            {
                double toward = Vector3d.Dot(n, ld), room = d - Vector3d.Dot(n, q0);
                if (Math.Abs(toward) < 1e-12)
                {
                    // along the plane: in it counts as inside only for a face looking toward -x / -y / -z (a block cell's
                    // [lo, hi), the same rule as SolidShadows), so a hole's low side is open and a wall's low side is wall
                    if (room < -1e-7) return null;
                    if (room < 1e-7)
                    {
                        Vector3 wn = Vector3.Transform(new Vector3((float)n.X / s.Size.X, (float)n.Y / s.Size.Y, (float)n.Z / s.Size.Z), s.Turn);
                        if (!SolidShadows.Owns(wn.Normalized())) return null;
                    }
                    continue;
                }
                double t = room / toward;
                if (toward > 0) exit = Math.Min(exit, t);
                else enter = Math.Max(enter, t);
                if (enter >= exit) return null;
            }
            return (enter, exit);
        }

        // what of the ray from..to (t in its window) lies in the shapes less their holes: the longest piece left (0 = none)
        static double Inside(List<Ref> shapes, Vector3 from, Vector3 to, bool window)
        {
            Vector3 d = to - from;
            float len = d.Length;
            d /= len;
            double t0 = window ? 0.1 : 0, t1 = window ? len - 0.3 : len;
            if (t1 <= t0) return 0;
            var holes = new List<(double, double)>();
            foreach (Ref s in shapes.Where(s => s.Hole))
            {
                if (Stretch(s, from, d, t0, t1) is { } h) holes.Add((h.In, h.Out));
            }
            double best = 0;
            foreach (Ref s in shapes.Where(s => !s.Hole))
            {
                if (Stretch(s, from, d, t0, t1) is not { } st) continue;
                var left = new List<(double A, double B)> { (st.In, st.Out) };
                foreach ((double ha, double hb) in holes)
                {
                    var next = new List<(double, double)>();
                    foreach ((double a, double b) in left)
                    {
                        if (hb <= a || ha >= b) { next.Add((a, b)); continue; }
                        if (ha > a) next.Add((a, ha));
                        if (hb < b) next.Add((hb, b));
                    }
                    left = next;
                }
                foreach ((double a, double b) in left) best = Math.Max(best, b - a);
            }
            return best;
        }

        // the bake's ray for a floor corner p (MapLighting.At): lifted 0.05, to the light (a sun: 96 back along its way)
        static (Vector3 From, Vector3 To) BakeRay(MapLighting.Point l, Vector3 p) =>
            (p + Up * 0.05f, l.Type == MapLighting.SunType ? p - l.Dir * 96 : l.Position);
        static (Vector3 From, Vector3 To) TrueRay(MapLighting.Point l, Vector3 p) =>
            (p, l.Type == MapLighting.SunType ? p - l.Dir * 96 : l.Position);

        static bool RefShades(List<Ref> shapes, MapLighting.Point l, Vector3 p)
        {
            (Vector3 f, Vector3 t) = BakeRay(l, p);
            return Inside(shapes, f, t, true) > 1e-6;
        }

        // the point lies within e of the reference shadow's outline on the floor (a neighbour e away is the other way)
        static bool OnOutline(List<Ref> shapes, MapLighting.Point l, Vector3 p, float e = 0.1f)
        {
            bool r = RefShades(shapes, l, p);
            for (int dx = -1; dx <= 1; dx++)
                for (int dz = -1; dz <= 1; dz++)
                    if ((dx != 0 || dz != 0) && RefShades(shapes, l, p + new Vector3(dx * e, 0, dz * e)) != r) return true;
            return false;
        }

        // ---- 1. a block wall vs the same wall as one free solid ----

        static void BlockVsSolid()
        {
            Console.WriteLine(" block wall vs the same wall as one free solid (6 x 3 x 1 on the grid, floor 0.25 apart):");
            var lo = new Vector3(-3, 0, -1);
            var hi = new Vector3(3, 3, 0);
            BlockWorld walled = Floor();
            Fill(walled, lo, hi);
            walled.MergeAll();
            BlockWorld floor = Floor();
            var shapes = new List<Ref> { BoxRef(lo, hi) };
            foreach (Kind k in Kinds)
            {
                MapLighting blocks = Lighting(k), solid = Lighting(k, new[] { Solid(lo, hi) }), open = Lighting(k);
                MapLighting.Point l = blocks.Lights[0];
                int n = 0, reached = 0, differ = 0, outline = 0, sliver = 0, other = 0, offRef = 0;
                float max = 0;
                var odd = new List<string>();
                foreach (Vector3 p in Samples())
                {
                    if (p.X > lo.X && p.X < hi.X && p.Z > lo.Z && p.Z < hi.Z) continue;   // under the wall (no floor there with blocks)
                    n++;
                    if (!Lit(open.LightAt(floor, p, Up))) continue;
                    reached++;
                    Vector3 a = blocks.LightAt(walled, p, Up), b = solid.LightAt(floor, p, Up);
                    bool refShade = RefShades(shapes, l, p);
                    if (Lit(b) == refShade && !OnOutline(shapes, l, p, 0.02f)) offRef++;
                    float diff = Diff(a, b);
                    if (diff <= 1e-5f) continue;
                    differ++;
                    max = MathF.Max(max, diff);
                    (Vector3 f, Vector3 t) = BakeRay(l, p);
                    double chord = Inside(shapes, f, t, true);
                    if (OnOutline(shapes, l, p)) outline++;
                    else if (Lit(a) && refShade && chord < 0.2 + 1e-4) sliver++;
                    else
                    {
                        other++;
                        if (odd.Count < 5) odd.Add($"({p.X:0.00}, {p.Z:0.00}) blocks {a.X:0.000} solid {b.X:0.000} chord {chord:0.000}");
                    }
                }
                Check(other == 0 && offRef == 0, $"{k}: {n} floor points, {reached} reached; blocks and solid differ at {differ} (max {max:0.00}): "
                    + $"{outline} on the outline (0.1), {sliver} where the block march steps over a corner sliver (chord under 0.2), {other} other; "
                    + $"the solid off the reference at {offRef}{(odd.Count > 0 ? ": " + string.Join("; ", odd) : "")}");
            }
        }

        // ---- 2. thin walls ----

        static void Thin()
        {
            Console.WriteLine(" thin free solid walls 6 x 3 (the floor the true geometry shades, every miss traced):");
            BlockWorld floor = Floor();
            MapLighting open0 = Lighting(Kind.Point);
            foreach (Kind k in Kinds)
            {
                HashSet<(int, int)>? first = null;
                foreach (float thick in new[] { 1f, 0.25f, 0.1f, 0.05f, 0.02f })
                {
                    var lo = new Vector3(-3, 0, -thick);
                    var hi = new Vector3(3, 3, 0);
                    var shapes = new List<Ref> { BoxRef(lo, hi) };
                    MapLighting lit = Lighting(k, new[] { Solid(lo, hi) }), open = Lighting(k);
                    MapLighting.Point l = lit.Lights[0];
                    int should = 0, litWrong = 0, shadeWrong = 0, lift = 0, window = 0, edge = 0, other = 0, marched = 0;
                    var traces = new List<string>();
                    var shaded = new HashSet<(int, int)>();
                    foreach (Vector3 p in Samples())
                    {
                        if (p.X > lo.X && p.X < hi.X && p.Z > lo.Z && p.Z < hi.Z) continue;
                        if (!Lit(open.LightAt(floor, p, Up))) continue;
                        (Vector3 tf, Vector3 tt) = TrueRay(l, p);
                        bool truth = Inside(shapes, tf, tt, false) > 1e-6;
                        bool bake = !Lit(lit.LightAt(floor, p, Up));
                        if (truth) should++;
                        if (bake) shaded.Add(((int)MathF.Round(p.X * 4), (int)MathF.Round(p.Z * 4)));
                        // what a 0.2 march over the solid would have done (the rejected way, for the record)
                        if (truth && !March(shapes, l, p)) marched++;
                        if (truth == bake) continue;
                        if (truth) litWrong++; else shadeWrong++;
                        // the cause: the corner's 0.05 lift (the blocks' own), the ray's window (0.1 .. 0.3 short), else an
                        // edge the ray only touches (inside < 1e-4), else unexplained
                        (Vector3 bf, Vector3 bt) = BakeRay(l, p);
                        bool lifted = Inside(shapes, bf, bt, false) > 1e-6;
                        double inside = Inside(shapes, bf, bt, true);
                        string why;
                        if (lifted != truth) { lift++; why = "lift"; }
                        else if ((inside > 1e-6) != lifted) { window++; why = "window"; }
                        else if (Math.Max(Inside(shapes, tf, tt, false), inside) < 1e-4) { edge++; why = "touches an edge"; }
                        else { other++; why = "UNEXPLAINED"; }
                        if (traces.Count < 3 || why == "UNEXPLAINED")
                            traces.Add($"({p.X:0.00}, {p.Z:0.00}) {(truth ? "lit, should shade" : "shaded, should be lit")}: {why}, true ray inside {Inside(shapes, tf, tt, false):0.0000}, bake ray {inside:0.0000}");
                    }
                    first ??= shaded;
                    int notInFirst = shaded.Count(s => !first.Contains(s)), missing = first.Count(s => !shaded.Contains(s));
                    Check(other == 0, $"{k} {thick:0.00} thick: true shadow {should} points, the bake lights {litWrong} of them and shades {shadeWrong} more "
                        + $"({lift} the corner's 0.05 lift, {window} the ray's window, {edge} touching an edge, {other} unexplained); "
                        + $"vs the 1-thick wall's shadow +{notInFirst} / -{missing}; a 0.2 march would light {marched}");
                    foreach (string t in traces) Console.WriteLine("         " + t);
                }
            }
        }

        // the rejected way: march the ray in 0.2 steps and ask whether the point is inside a shape
        static bool March(List<Ref> shapes, MapLighting.Point l, Vector3 p)
        {
            (Vector3 f, Vector3 t) = BakeRay(l, p);
            Vector3 d = t - f;
            float len = d.Length - 0.3f;
            d.Normalize();
            for (float s = 0.1f; s < len; s += 0.2f)
            {
                Vector3 q = f + d * s;
                foreach (Ref r in shapes)
                {
                    if (Stretch(r, q, d, -1e-4, 1e-4) != null) return true;
                }
            }
            return false;
        }

        // ---- 3. a turned wall, a carved doorway, B4's rim, a wedge, a cylinder ----

        // the bake with these casters (in that world) against the reference: points off it outside a 0.02 outline, and how
        // many reached points the reference shades that a bake without the casters lights (the leak before this build)
        static (int Off, int Leak, int Shaded, int LitThrough) VsRef(Kind k, BlockWorld world, IEnumerable<MapMarker> casters, List<Ref> shapes,
            Func<Vector3, bool>? skip = null, BlockWorld? openWorld = null)
        {
            MapLighting lit = Lighting(k, casters), before = Lighting(k), open = Lighting(k);
            MapLighting.Point l = lit.Lights[0];
            BlockWorld floor = openWorld ?? Floor();
            int off = 0, leak = 0, shaded = 0, through = 0;
            foreach (Vector3 p in Samples())
            {
                if (skip?.Invoke(p) == true) continue;
                if (!Lit(open.LightAt(floor, p, Up))) continue;
                bool refShade = RefShades(shapes, l, p), bake = !Lit(lit.LightAt(world, p, Up));
                if (refShade) shaded++;
                else if (p.Z > 0.5f) through++;
                if (refShade != bake && !OnOutline(shapes, l, p, 0.02f)) off++;
                if (refShade && Lit(before.LightAt(world, p, Up))) leak++;
            }
            return (off, leak, shaded, through);
        }

        static void Shapes()
        {
            Console.WriteLine(" turned wall, carved doorway, B4 rim, wedge, cylinder:");
            BlockWorld floor = Floor();
            // a wall 6 x 3 x 0.5 turned 30 degrees
            {
                MapMarker wall = Solid(new Vector3(-3, 0, -0.75f), new Vector3(3, 3, -0.25f), 30);
                var shapes = new List<Ref> { BoxRef(new Vector3(-3, 0, -0.75f), new Vector3(3, 3, -0.25f), 30) };
                foreach (Kind k in Kinds)
                {
                    var r = VsRef(k, floor, new[] { wall }, shapes, p => Stretch(shapes[0], p + Up * 0.01f, Up, 0, 0.02) != null);
                    Check(r.Off == 0, $"turned wall, {k}: {r.Shaded} points in its shadow, {r.Off} off the reference (before this build {r.Leak} of them were lit)");
                }
            }
            // a doorway carved (B3) in a free solid wall 8 x 3 x 0.5: light through the hole only
            {
                MapMarker wall = Solid(new Vector3(-4, 0, -0.5f), new Vector3(4, 3, 0));
                MapMarker cutter = Solid(new Vector3(-1, -0.5f, -1.5f), new Vector3(1, 2.2f, 1));
                SolidCarve.Result res = SolidCarve.Carve(cutter, wall, out List<MapMarker> pieces, out string? why);
                Check(res == SolidCarve.Result.Carved, $"doorway carved: {pieces.Count} pieces ({res}{(why != null ? ", " + why : "")})");
                var shapes = new List<Ref> { BoxRef(new Vector3(-4, 0, -0.5f), new Vector3(4, 3, 0)), BoxRef(new Vector3(-1, -0.5f, -1.5f), new Vector3(1, 2.2f, 1), hole: true) };
                foreach (Kind k in Kinds)
                {
                    var r = VsRef(k, floor, pieces, shapes, p => p.X > -4 && p.X < 4 && p.Z > -0.5f && p.Z < 0);
                    Check(r.Off == 0, $"doorway, {k}: {r.Shaded} points behind the wall shaded, {r.LitThrough} lit past it (through the hole or over the top), {r.Off} off the reference (before: {r.Leak} leaked)");
                }
            }
            // B4's rim: a block wall 12 x 3 x 1 carved with a 2 x 2.2 doorway 0.1 off the grid (its edge becomes free solids)
            {
                BlockWorld w = Floor();
                Fill(w, new Vector3(-6, 0, -1), new Vector3(6, 3, 0));
                w.MergeAll();
                var cutLo = new Vector3(-0.9f, -0.5f, -2);
                var cutHi = new Vector3(1.1f, 2.2f, 1);
                BlockCarve.Plan plan = BlockCarve.Make(w, Solid(cutLo, cutHi));
                Check(plan.Why == null && plan.Pieces.Count > 0, $"B4 rim: {plan.Why ?? $"{plan.Pieces.Count} free solids at the cut's edge, {plan.Emptied:0.##} emptied of {plan.Converted:0.##} converted"}");
                BlockCarve.Apply(w, plan);
                var shapes = new List<Ref> { BoxRef(new Vector3(-6, 0, -1), new Vector3(6, 3, 0)), BoxRef(cutLo, cutHi, hole: true) };
                foreach (Kind k in Kinds)
                {
                    MapLighting lit = Lighting(k, plan.Pieces), before = Lighting(k), open = Lighting(k);
                    MapLighting.Point l = lit.Lights[0];
                    int off = 0, sliver = 0, leak = 0, shaded = 0;
                    var odd = new List<string>();
                    foreach (Vector3 p in Samples())
                    {
                        if (p.X > -6 && p.X < 6 && p.Z > -1 && p.Z < 0) continue;
                        if (!Lit(open.LightAt(floor, p, Up))) continue;
                        bool refShade = RefShades(shapes, l, p), bake = !Lit(lit.LightAt(w, p, Up));
                        if (refShade) shaded++;
                        if (refShade && Lit(before.LightAt(w, p, Up))) leak++;
                        if (refShade == bake || OnOutline(shapes, l, p, 0.02f)) continue;
                        (Vector3 f, Vector3 t) = BakeRay(l, p);
                        if (!bake && Inside(shapes, f, t, true) < 0.2 + 1e-4) { sliver++; continue; }   // the block march's own step
                        off++;
                        if (odd.Count < 4) odd.Add($"({p.X:0.00}, {p.Z:0.00}) ref {(refShade ? "shaded" : "lit")}");
                    }
                    Check(off == 0, $"B4 rim, {k}: {shaded} points shaded, {off} off the reference ({sliver} block-march corner slivers; before this build {leak} leaked through the rim){(odd.Count > 0 ? ": " + string.Join("; ", odd) : "")}");
                }
            }
            // a wedge and cylinders: the same as the free solid made from each, and as the reference
            foreach ((string name, MapMarker shape, Ref rf) in new[]
            {
                Make("wedge 4 x 3 x 2 turned 20", Shape(MapMarker.ShapeWedge, new Vector3(0, 0, -1.5f), new Vector3(4, 3, 2), 20), WedgeRef),
                Make("cylinder 2 x 3, 12 sides", Shape(MapMarker.ShapeCylinder, new Vector3(0, 0, -1.5f), new Vector3(2, 3, 2)), RingRef),
                Make("cylinder 3 x 3, 32 sides", Shape(MapMarker.ShapeCylinder, new Vector3(0.3f, 0, -2), new Vector3(3, 3, 3), 10, 32), RingRef),
            })
            {
                MapMarker solid = AsSolid(shape);
                var shapes = new List<Ref> { rf };
                foreach (Kind k in Kinds)
                {
                    MapLighting a = Lighting(k, new[] { shape }), b = Lighting(k, new[] { solid });
                    float max = 0;
                    foreach (Vector3 p in Samples()) max = MathF.Max(max, Diff(a.LightAt(floor, p, Up), b.LightAt(floor, p, Up)));
                    var r = VsRef(k, floor, new[] { shape }, shapes, p => Stretch(rf, p + Up * 0.01f, Up, 0, 0.02) != null);
                    Check(max <= 1e-5f && r.Off == 0, $"{name}, {k}: vs the same free solid max difference {max:0.000000}; {r.Shaded} points shaded, {r.Off} off the reference (before this build {r.Leak} were lit)");
                }
            }
            static (string, MapMarker, Ref) Make(string name, MapMarker m, Func<MapMarker, Ref> rf) => (name, m, rf(m));
        }

        // ---- 4. what casts ----

        static void WhatCasts()
        {
            Console.WriteLine(" what casts:");
            var wedge = Shape(MapMarker.ShapeWedge, Vector3.Zero, new Vector3(2, 2, 2));
            var bent = wedge.Clone();
            bent.Bend = new float[24];
            Check(SolidShadows.FacesOf(wedge) != null && SolidShadows.FacesOf(Shape(MapMarker.ShapeCylinder, Vector3.Zero, Vector3.One, 0, 32)) != null
                && SolidShadows.FacesOf(Solid(Vector3.Zero, Vector3.One)) != null, "free solids, wedges and cylinders (up to 32 sides) cast");
            Check(SolidShadows.FacesOf(Shape(MapMarker.ShapeArch, Vector3.Zero, new Vector3(4, 3, 1))) == null
                && SolidShadows.FacesOf(Shape(MapMarker.ShapeStairs, Vector3.Zero, new Vector3(2, 2, 4))) == null && SolidShadows.FacesOf(bent) == null
                && SolidShadows.FacesOf(new MapMarker { Kind = MapMarker.Light }) == null, "arches, stairs, bent shapes and other markers don't");
            // the editor's view relight: From(doc, Shown) leaves a hidden layer's solid out
            var doc = new MapDocument { World = Floor() };
            doc.Layers = new List<MapLayer> { new() { Name = "Main" }, new() { Name = "hidden", Hidden = true } };
            MapMarker wall = Solid(new Vector3(-3, 0, -1), new Vector3(3, 3, 0));
            wall.Layer = 1;
            doc.Markers.Add(wall);
            doc.Markers.Add(new MapMarker { Kind = MapMarker.Light, X = 0, Y = 4.5f, Z = -4, Radius = 16 });
            bool Shown(MapMarker m) => doc.Layers[m.Layer] is not { Hidden: true };
            List<BlockMesher.Tri> tris = BlockMesher.Build(doc.World, null, merge: true);
            tris.AddRange(ShapeMesher.Build(doc.Markers, null));
            static string Hash(List<BlockMesher.Tri> t)
            {
                var h = new HashCode();
                foreach (BlockMesher.Tri x in t) { h.Add(x.A); h.Add(x.B); h.Add(x.C); h.Add(x.ColorA); h.Add(x.ColorB); h.Add(x.ColorC); }
                return h.ToHashCode().ToString("x8");
            }
            MapLighting all = MapLighting.From(doc), view = MapLighting.From(doc, Shown), none = MapLighting.From(doc);
            none.Casters.Clear();
            string ha = Hash(all.Relight(tris, doc.World)), hv = Hash(view.Relight(tris, doc.World)), hn = Hash(none.Relight(tris, doc.World));
            Check(all.Casters.Count == 1 && view.Casters.Count == 0 && ha != hn && hv == hn, $"hidden layer: publish / PLAY bake it ({all.Casters.Count} caster, {ha}), the editor's view leaves it out ({view.Casters.Count}, {hv} = no caster {hn})");
            Check(all.Key() == view.Key(), "Key() is the lights only (the same with and without the casters)");
        }

        // ---- 5. today's build: byte-identical without pieces ----

        static string DevMaps => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Desktop), "SecondHunt-dev-data2", "mapmaker");

        // the dev-data2 projects, with 6 point lights and a directional light added to those without lights (the prototype's set)
        static List<(string Name, MapDocument Doc)> DevDocs()
        {
            var list = new List<(string, MapDocument)>();
            if (!Directory.Exists(DevMaps)) return list;
            foreach (string f in Directory.GetFiles(DevMaps, "*" + MapDocument.Extension).OrderBy(f => f))
            {
                MapDocument? doc;
                try { doc = MapDocument.Load(f); }
                catch (Exception e) { Console.WriteLine($"  ({Path.GetFileName(f)} not read: {e.Message})"); continue; }
                if (doc == null) continue;
                if (!doc.Markers.Any(m => m.Kind == MapMarker.Light)) AddLights(doc);
                list.Add((Path.GetFileNameWithoutExtension(f), doc));
            }
            return list;
        }

        static void AddLights(MapDocument doc)
        {
            List<BlockMesher.Tri> tris = BlockMesher.Build(doc.World, null, merge: true);
            tris.AddRange(ShapeMesher.Build(doc.Markers, null));
            if (tris.Count == 0) return;
            Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
            foreach (BlockMesher.Tri t in tris)
            {
                lo = Vector3.ComponentMin(lo, Vector3.ComponentMin(t.A, Vector3.ComponentMin(t.B, t.C)));
                hi = Vector3.ComponentMax(hi, Vector3.ComponentMax(t.A, Vector3.ComponentMax(t.B, t.C)));
            }
            doc.RoomLight = 3;
            for (int i = 0; i < 6; i++)
            {
                float fx = (i % 3 + 0.5f) / 3, fz = (i / 3 + 0.5f) / 2;
                doc.Markers.Add(new MapMarker
                {
                    Kind = MapMarker.Light, X = lo.X + (hi.X - lo.X) * fx, Y = lo.Y + MathF.Min(3, (hi.Y - lo.Y) * 0.6f) + 0.5f, Z = lo.Z + (hi.Z - lo.Z) * fz,
                    Radius = 12, ItemType = i % 4, LightType = i == 5 ? MapLighting.SpotType : MapLighting.PointType, Pitch = -1.2f,
                });
            }
            doc.Markers.Add(new MapMarker { Kind = MapMarker.Light, LightType = MapLighting.SunType, Yaw = 0.6f, Pitch = -0.7f });
        }

        static List<BlockMesher.Tri> Shown(MapDocument doc)
        {
            List<BlockMesher.Tri> all = BlockMesher.Build(doc.World, null, merge: true);
            all.AddRange(ShapeMesher.Build(doc.Markers, null));
            all.AddRange(DecalMesher.Build(doc.Markers, null));
            MeshMesher.Result meshes = MeshMesher.Build(doc.Markers, null);
            all.AddRange(meshes.Solid);
            all.AddRange(meshes.DrawOnly);
            return all;
        }

        sealed class TodayContext : AssemblyLoadContext
        {
            public TodayContext() : base("today", isCollectible: true) { }
            protected override Assembly? Load(AssemblyName name) => null;   // everything else from the running build (OpenTK shared)
        }

        // the bake's corners, as (position, colour) floats in order
        static List<float> Corners(IEnumerable tris)
        {
            var list = new List<float>();
            FieldInfo[]? f = null;
            foreach (object t in tris)
            {
                f ??= new[] { "A", "B", "C", "ColorA", "ColorB", "ColorC" }.Select(n => t.GetType().GetField(n)!).ToArray();
                foreach (FieldInfo fi in f)
                {
                    var v = (Vector3)fi.GetValue(t)!;
                    list.Add(v.X); list.Add(v.Y); list.Add(v.Z);
                }
            }
            return list;
        }

        static void Today(string? today)
        {
            Console.WriteLine(" today's build (maps without pieces byte-identical, with pieces never brighter):");
            if (today == null || !File.Exists(today))
            {
                Check(false, $"today's MphRecomp.Core.dll not found (file={today ?? "<none>"})");
                return;
            }
            string dir = Path.Combine(Path.GetTempPath(), "mmsolidshadow-" + Environment.ProcessId);
            Directory.CreateDirectory(dir);
            var ctx = new TodayContext();
            try
            {
                Assembly old = ctx.LoadFromAssemblyPath(Path.GetFullPath(today));
                Type docT = old.GetType("MphRecomp.Arenas.Editor.MapDocument")!, litT = old.GetType("MphRecomp.Arenas.Editor.MapLighting")!;
                Type compT = old.GetType("MphRecomp.Arenas.Editor.MapCompiler")!;
                MethodInfo load = docT.GetMethod("Load")!, from = litT.GetMethod("From")!, bake = compT.GetMethod("Bake")!;
                List<float> OldBake(string path)
                {
                    object doc = load.Invoke(null, new object[] { path })!;
                    object world = docT.GetProperty("World")!.GetValue(doc)!, markers = docT.GetProperty("Markers")!.GetValue(doc)!;
                    object lit = from.Invoke(null, from.GetParameters().Length == 1 ? new[] { doc } : new[] { doc, null })!;
                    object baked = bake.Invoke(null, new[] { world, null, markers, lit, true, false })!;
                    return Corners((IEnumerable)baked.GetType().GetField("Drawn")!.GetValue(baked)!);
                }
                List<float> NewBake(string path)
                {
                    MapDocument doc = MapDocument.Load(path)!;
                    return Corners(MapCompiler.Bake(doc.World, null, doc.Markers, MapLighting.From(doc), true).Drawn);
                }
                // a bake, or null when the build refuses the map (nothing left to draw)
                static List<float>? Try(Func<List<float>> bake)
                {
                    try { return bake(); }
                    catch (Exception e) when ((e is TargetInvocationException t ? t.InnerException : e) is InvalidOperationException) { return null; }
                }
                var docs = DevDocs();
                Check(docs.Count >= 8, $"{docs.Count} dev-data2 maps");
                foreach ((string name, MapDocument doc) in docs)
                {
                    int pieces = doc.Markers.Count(m => SolidShadows.FacesOf(m) != null);
                    string with = Path.Combine(dir, name + MapDocument.Extension);
                    doc.Save(with);
                    // without pieces: the casting shapes taken out (both builds draw the rest)
                    MapDocument bare = MapDocument.Load(with)!;
                    bare.Markers.RemoveAll(m => SolidShadows.FacesOf(m) != null);
                    string without = Path.Combine(dir, name + ".bare" + MapDocument.Extension);
                    bare.Save(without);
                    List<float>? o = Try(() => OldBake(without)), nw = Try(() => NewBake(without));
                    if (o == null && nw == null)
                        Console.WriteLine($"         {name}: built only of its {pieces} pieces: without them neither build has anything to bake (both refuse it)");
                    else
                        Check(o != null && nw != null && o.SequenceEqual(nw), $"{name}: without its {pieces} pieces, {nw?.Count / 18} drawn triangles byte-identical to today ({(o?.Count == nw?.Count ? "same count" : $"{o?.Count / 18} today")})");
                    if (pieces == 0) continue;
                    o = OldBake(with);
                    nw = NewBake(with);
                    int darker = 0, brighter = 0;
                    bool same = o.Count == nw.Count;
                    for (int t = 0; same && t < o.Count; t += 18)
                    {
                        for (int k = 0; k < 9; k++) same &= o[t + k] == nw[t + k];
                        for (int k = 9; k < 18; k += 3)
                        {
                            float od = o[t + k] + o[t + k + 1] + o[t + k + 2], nd = nw[t + k] + nw[t + k + 1] + nw[t + k + 2];
                            if (nd < od - 1e-6f) darker++;
                            else if (nd > od + 1e-6f) brighter++;
                        }
                    }
                    Check(same && brighter == 0, $"{name}: with its {pieces} pieces, the same triangles; {darker} corners darker than today, {brighter} brighter");
                }
            }
            catch (Exception e)
            {
                Check(false, "today's build: " + (e is TargetInvocationException t ? t.InnerException : e));
            }
            finally
            {
                ctx.Unload();
                try { Directory.Delete(dir, true); } catch (IOException) { }
            }
        }

        // ---- 6. relight time ----

        static double Median(Func<double> run)
        {
            var t = new List<double>();
            for (int i = 0; i < 5; i++) t.Add(run());
            t.Sort();
            return t[2];
        }

        static (double With, double Without, int Lit) Time(MapDocument doc)
        {
            List<BlockMesher.Tri> shown = Shown(doc);
            int lit = 0;
            double With()
            {
                var sw = Stopwatch.StartNew();
                lit = MapLighting.From(doc).Relight(shown, doc.World).Count;
                return sw.Elapsed.TotalMilliseconds;
            }
            double Without()
            {
                var sw = Stopwatch.StartNew();
                MapLighting l = MapLighting.From(doc);
                l.Casters.Clear();
                l.Relight(shown, doc.World);
                return sw.Elapsed.TotalMilliseconds;
            }
            With(); Without();   // warm
            double w = Median(With), wo = Median(Without);
            return (w, wo, lit);
        }

        static void Timing()
        {
            Console.WriteLine(" relight time, median of 5 (with the test / without):");
            double worst = double.MinValue;
            foreach ((string name, MapDocument doc) in DevDocs())
            {
                int pieces = doc.Markers.Count(m => SolidShadows.FacesOf(m) != null);
                (double w, double wo, int lit) = Time(doc);
                double pc = (w / wo - 1) * 100;
                if (pieces > 0) worst = Math.Max(worst, pc);
                Console.WriteLine($"         {name}: {pieces} pieces, {doc.Markers.Count(m => m.Kind == MapMarker.Light)} lights, {lit} lit triangles: {w:0.0} / {wo:0.0} ms ({pc:+0;-0}%)");
            }
            MapDocument stress = StressMap();
            (double sw, double swo, int slit) = Time(stress);
            Console.WriteLine($"         stress: 512 pieces, 33 lights, {slit} lit triangles: {sw:0.0} / {swo:0.0} ms ({(sw / swo - 1) * 100:+0;-0}%)");
            Check(worst <= 6 + 4, $"maps with pieces: worst {worst:+0;-0}% (the prototype measured -21% .. +6%)");
            Check(sw <= swo * 1.06, $"stress map: {(sw / swo - 1) * 100:+0;-0}% (the prototype: 580 vs 737 ms)");
        }

        // 512 turned free solids, wedges and cylinders on a 64 x 64 floor under 32 point / spot lights and a directional one
        internal static MapDocument StressMap()
        {
            var rng = new Random(20261128);
            var doc = new MapDocument { Name = "solid shadow stress", World = Floor(32), RoomLight = 3 };
            for (int i = 0; i < 512; i++)
            {
                var at = new Vector3((float)(rng.NextDouble() * 60 - 30), 0, (float)(rng.NextDouble() * 60 - 30));
                var size = new Vector3(0.3f + (float)rng.NextDouble() * 3, 0.5f + (float)rng.NextDouble() * 3, 0.1f + (float)rng.NextDouble() * 2);
                float yaw = (float)(rng.NextDouble() * 360);
                MapMarker m = (i % 8) switch
                {
                    6 => Shape(MapMarker.ShapeWedge, at, size, yaw),
                    7 => Shape(MapMarker.ShapeCylinder, at, new Vector3(size.X, size.Y, size.X), yaw),
                    _ => MapSolidTest.Solid(at, size, yaw, (float)(rng.NextDouble() * 20 - 10), 0),
                };
                doc.Markers.Add(m);
            }
            for (int i = 0; i < 32; i++)
            {
                doc.Markers.Add(new MapMarker
                {
                    Kind = MapMarker.Light, X = (float)(rng.NextDouble() * 56 - 28), Y = 2.5f + (float)rng.NextDouble() * 4, Z = (float)(rng.NextDouble() * 56 - 28),
                    Radius = MapLighting.Radii[rng.Next(1, 5)], ItemType = rng.Next(10), LightType = i % 4 == 3 ? MapLighting.SpotType : MapLighting.PointType,
                    Pitch = -0.9f, Yaw = (float)(rng.NextDouble() * 6.28),
                });
            }
            doc.Markers.Add(new MapMarker { Kind = MapMarker.Light, LightType = MapLighting.SunType, Yaw = 0.6f, Pitch = -0.7f });
            return doc;
        }

        // ---- the owner's hand check: -mmsurvey solidshadowtest out=<mapmaker folder> ----

        // the same scene twice in one dim room (room light DIM, the map's own sun off): in BLOCKS west of the middle wall
        // (x -20 .. 0), in free solids, wedges and cylinders east of it (x 0 .. 20), the east scene the west one moved 20 along x.
        // Each half, from north to south:
        //   bay A (z -16 .. -5) a POINT light (4.5 up) behind a wall 6 x 3 x 1 and a pillar 1 x 3 x 1: their shadows fall south
        //   bay B (z -5 .. 9)   a SPOT light shining south at a wall 8 x 3 x 1 with a 2 x 2 doorway: a patch of light through it
        //   bay C (z 9 .. 16)   the DIRECTIONAL light (from the north, 55 degrees down) over a ramp 2 x 2 x 4 (blocks: a block
        //                       ramp; solids: a wedge), a pillar 1 x 2 x 1, a second pillar (blocks: square; solids: a
        //                       cylinder, 12 sides), a wall 3 x 2 x 0.25, and in the solids half only a wall 0.05 thin
        // A start point each half, by the middle of bay B's west side, facing north. Checked before it is written: the halves
        // match except on their shadows' outlines (and round vs square, the thin wall), and the published copy carries them.
        public static int MakeTestMap(string root)
        {
            _fails = 0;
            Console.WriteLine("free-solid shadow test map:");
            string dir = Path.Combine(Path.GetTempPath(), "mmsolidshadowmap-" + Environment.ProcessId);
            Directory.CreateDirectory(dir);
            try
            {
                var world = new BlockWorld();
                Fill(world, new Vector3(-21, -1, -17), new Vector3(21, 0, 17));    // floor
                Fill(world, new Vector3(-21, 0, -17), new Vector3(-20, 5, 17));    // outer walls 5 tall
                Fill(world, new Vector3(20, 0, -17), new Vector3(21, 5, 17));
                Fill(world, new Vector3(-20, 0, -17), new Vector3(20, 5, -16));
                Fill(world, new Vector3(-20, 0, 16), new Vector3(20, 5, 17));
                Fill(world, new Vector3(-0.5f, 0, -16), new Vector3(0.5f, 5, 16), 0.5f);   // the middle wall
                var doc = new MapDocument { Name = "Solid shadows test", World = world, MapVersion = 1, RoomLight = 2, SunLight = 3 };
                foreach (bool solids in new[] { false, true }) Scene(doc, solids ? 10 : -10, solids);
                world.MergeAll();
                // the ramp lines up with the wedge (the block ramp's box = the wedge's box moved 20 west)
                List<BlockMesher.Tri> tris = BlockMesher.Build(world, null, merge: true);
                Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
                foreach (BlockMesher.Tri t in tris)
                {
                    foreach (Vector3 v in new[] { t.A, t.B, t.C })
                    {
                        if (v.X < -18.01f || v.X > -15.99f || v.Z < 9.99f || v.Z > 14.01f || v.Y < 0.01f || v.Y > 2.01f) continue;
                        lo = Vector3.ComponentMin(lo, v);
                        hi = Vector3.ComponentMax(hi, v);
                    }
                }
                // (its corners above the floor: the slope's middle and high end, the floor at y 0 left out)
                Check(MathF.Abs(lo.X + 18) < 0.01f && lo.Z <= 12.01f && Vector3.Distance(hi, new Vector3(-16, 2, 14)) < 0.01f,
                    $"the block ramp spans x {lo.X:0.##} .. {hi.X:0.##}, up to {hi.Y:0.##} at z {hi.Z:0.##} (first corner above the floor at z {lo.Z:0.##}), the wedge (2 .. 4, 0 .. 2, 10 .. 14) moved 20 west");
                // the two halves' floors
                MapLighting lit = MapLighting.From(doc);
                int n = 0, differ = 0, edge = 0;
                float max = 0;
                var odd = new List<string>();
                foreach (Vector3 p in Samples(-8, 8, -15.5f, 15.5f))
                {
                    if (p.Z > 9 && p.X > -1.5f) continue;   // bay C's round pillar and the thin wall are only in the solids
                    if (InObject(p)) continue;
                    Vector3 w = new(p.X - 10, 0, p.Z), e = new(p.X + 10, 0, p.Z);
                    n++;
                    Vector3 cw = lit.LightAt(world, w, Up), ce = lit.LightAt(world, e, Up);
                    float diff = Diff(cw, ce);
                    if (diff <= 0.02f) continue;
                    differ++;
                    max = MathF.Max(max, diff);
                    // an outline: a neighbour 0.25 away in the blocks half is lit differently by more than 0.1
                    bool near = false;
                    for (int dx = -1; dx <= 1; dx++)
                        for (int dz = -1; dz <= 1; dz++)
                            near |= Diff(lit.LightAt(world, w + new Vector3(dx * 0.25f, 0, dz * 0.25f), Up), cw) > 0.1f;
                    // or the ray grazes an edge (the sample grid lines up with a corner): 0.02 over, the solids half changes
                    for (int dx = -1; dx <= 1 && !near; dx++)
                        for (int dz = -1; dz <= 1 && !near; dz++)
                            near |= Diff(lit.LightAt(world, e + new Vector3(dx * 0.02f, 0, dz * 0.02f), Up), ce) > 0.02f;
                    if (near) edge++;
                    else if (odd.Count < 10) odd.Add($"({p.X:0.00}, {p.Z:0.00}) blocks {cw.X:0.00} solids {ce.X:0.00}");
                }
                foreach (string o in odd) Console.WriteLine("         " + o);
                Check(differ == edge && differ < n * 0.03, $"the halves' floors: {n} points, {differ} differ by more than 0.02 (max {max:0.00}), {edge} of them on a shadow's edge or a ray grazing a corner");
                foreach ((float x, float yaw) in new[] { (-16f, 0f), (4f, 0f) })
                    doc.Markers.Add(new MapMarker { Kind = MapMarker.Spawn, X = x, Y = 0, Z = 0, Yaw = yaw });
                TextureLibrary? tex = TextureLibrary.Load();
                MapPublish.Result pub = MapPublish.Publish(doc, tex, Path.Combine(dir, "public"));
                Console.WriteLine($"  published: {pub.Bytes} bytes; {pub.Report}");
                MapPublish.Loaded map = MapPublish.Load(pub.Path);
                // publish drops unseen faces and splits T-junctions, so its triangles aren't the bake's one for one: check
                // each published floor corner in the solids half against the light there (LightAt, the bake's own sum)
                // publish drops unseen faces and splits T-junctions, so its triangles aren't the bake's one for one (and a
                // published triangle keeps no paint of its own): check each published floor corner in the solids half
                // against the bake's corner at the same spot, baked with the solids and without them
                // (every colour a spot has: faces of different paint can meet there)
                static Dictionary<Vector3, List<float>> FloorCorners(List<BlockMesher.Tri> drawn)
                {
                    var d = new Dictionary<Vector3, List<float>>();
                    foreach (BlockMesher.Tri t in drawn)
                    {
                        if (t.Normal.Y < 0.99f || MathF.Abs(t.A.Y) > 1e-3f) continue;
                        foreach ((Vector3 v, Vector3 c) in new[] { (t.A, t.ColorA), (t.B, t.ColorB), (t.C, t.ColorC) })
                        {
                            if (!d.TryGetValue(v, out List<float>? l)) d[v] = l = new List<float>();
                            if (!l.Contains(c.X)) l.Add(c.X);
                        }
                    }
                    return d;
                }
                Dictionary<Vector3, List<float>> withSolids = FloorCorners(MapCompiler.Bake(doc.World, tex, doc.Markers, MapLighting.From(doc), doc.LavaDamage).Drawn);
                Dictionary<Vector3, List<float>> without = FloorCorners(MapCompiler.Bake(doc.World, tex, doc.Markers, NoCasters(doc), doc.LavaDamage).Drawn);
                int compared = 0, match = 0, shadedBy = 0, shadedSame = 0, asBare = 0, between = 0;
                foreach ((Vector3 v, List<float> cs) in FloorCorners(map.Baked.Drawn))
                {
                    if (v.X < 1 || v.X > 19.5f || MathF.Abs(v.Z) > 15.5f) continue;
                    if (!withSolids.TryGetValue(v, out List<float>? wants) || !without.TryGetValue(v, out List<float>? bares))
                    {
                        between++;   // a T-junction corner publish added mid-edge
                        continue;
                    }
                    foreach (float c in cs)
                    {
                        compared++;
                        if (wants.Any(w => MathF.Abs(c - w) < 1e-4f)) match++;
                        if (bares.Max() - wants.Min() > 0.03f)
                        {
                            shadedBy++;
                            if (wants.Any(w => MathF.Abs(c - w) < 1e-4f)) shadedSame++;
                            if (!wants.Any(w => MathF.Abs(c - w) < 1e-4f) && bares.Any(b => MathF.Abs(c - b) < 1e-4f)) asBare++;
                        }
                    }
                }
                // the rest: T-junction corners publish added, coloured between their edge's ends, that happen to sit on a
                // corner of the bake's finer triangles beside them (none where a solid shades: those must all be the bake's)
                Check(compared > 1000 && match >= compared * 0.99 && shadedBy > 100 && shadedSame == shadedBy && asBare == 0,
                    $"the published copy carries the solids' shadows: {match} of {compared} floor corners in the solids half the same as the bake with them ({between} more T-junction corners publish added left out); {shadedSame} of the {shadedBy} a solid shades the same, {asBare} lit as if the solids weren't there");
                string room = MapPublish.Compile(map, Path.Combine(dir, "play"), tex, bots: false);
                Console.WriteLine($"  built {room}: {map.Baked.Drawn.Count} drawn triangles, {map.Baked.Collision.Count} collision polygons");
                if (_fails == 0)
                {
                    string pubDir = Path.Combine(root, "public");
                    Directory.CreateDirectory(pubDir);
                    string to = Path.Combine(pubDir, Path.GetFileName(pub.Path));
                    File.Copy(pub.Path, to, true);
                    string proj = Path.Combine(root, MapPublish.SafeName(doc.Name) + MapDocument.Extension);
                    doc.Save(proj);
                    Console.WriteLine($"  wrote {to} and {proj}");
                }
            }
            catch (Exception e)
            {
                Check(false, "crashed: " + e);
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch (IOException) { }
            }
            Console.WriteLine(_fails == 0 ? "free-solid shadow test map: all ok" : $"free-solid shadow test map: {_fails} FAILED (nothing written)");
            return _fails;
        }

        static MapLighting NoCasters(MapDocument doc)
        {
            MapLighting l = MapLighting.From(doc);
            l.Casters.Clear();
            return l;
        }

        // the scene's objects, local to its middle (x), boxes lo..hi
        static readonly (Vector3 Lo, Vector3 Hi)[] Boxes =
        {
            (new(-3, 0, -10), new(3, 3, -9)),        // bay A wall
            (new(5, 0, -10), new(6, 3, -9)),         // bay A pillar
            (new(-4, 0, 1), new(-1, 3, 2)),          // bay B wall left of the doorway
            (new(1, 0, 1), new(4, 3, 2)),            // right of it
            (new(-1, 2, 1), new(1, 3, 2)),           // over it
            (new(-3, 0, 10), new(-2, 2, 11)),        // bay C pillar
            (new(2.5f, 0, 12), new(5.5f, 2, 12.25f)),// bay C wall 0.25
        };

        static bool InObject(Vector3 local)
        {
            foreach ((Vector3 lo, Vector3 hi) in Boxes)
                if (local.X > lo.X - 0.01f && local.X < hi.X + 0.01f && local.Z > lo.Z - 0.01f && local.Z < hi.Z + 0.01f) return true;
            return local.X > -8.01f && local.X < -5.99f && local.Z > 9.99f && local.Z < 14.01f;   // the ramp
        }

        static void Scene(MapDocument doc, float cx, bool solids)
        {
            var at = new Vector3(cx, 0, 0);
            if (!solids)
            {
                foreach ((Vector3 lo, Vector3 hi) in Boxes.Take(6)) Fill(doc.World, lo + at, hi + at);
                Fill(doc.World, Boxes[6].Lo + at, Boxes[6].Hi + at, 0.25f);
                // bay C's second (square) pillar, where the solids have the cylinder
                Fill(doc.World, new Vector3(0, 0, 10) + at, new Vector3(1, 2, 11) + at);
                // a block ramp 2 wide rising 2 over 4 toward +z (grid 2: one cell over two)
                doc.World.Ramp(St(new Vector3(-8, 0, 10) + at), 8, 2, 1, 2, 1, 0);   // a 2-unit cell starts on an even x
            }
            else
            {
                doc.Markers.Add(Solid(Boxes[0].Lo + at, Boxes[0].Hi + at));
                doc.Markers.Add(Solid(Boxes[1].Lo + at, Boxes[1].Hi + at));
                // bay B: the wall 8 x 3 x 1 as one free solid with the doorway carved out (B3)
                MapMarker wall = Solid(new Vector3(-4, 0, 1) + at, new Vector3(4, 3, 2) + at);
                MapMarker cutter = Solid(new Vector3(-1, -0.5f, 0.5f) + at, new Vector3(1, 2, 2.5f) + at);
                if (SolidCarve.Carve(cutter, wall, out List<MapMarker> pieces, out string? why) != SolidCarve.Result.Carved)
                    throw new InvalidOperationException("the doorway didn't carve: " + why);
                doc.Markers.AddRange(pieces);
                doc.Markers.Add(Solid(Boxes[5].Lo + at, Boxes[5].Hi + at));
                doc.Markers.Add(Solid(Boxes[6].Lo + at, Boxes[6].Hi + at));
                doc.Markers.Add(Shape(MapMarker.ShapeCylinder, new Vector3(0.5f, 0, 10.5f) + at, new Vector3(1, 2, 1)));
                doc.Markers.Add(Shape(MapMarker.ShapeWedge, new Vector3(-7, 0, 12) + at, new Vector3(2, 2, 4)));
                doc.Markers.Add(Solid(new Vector3(6.5f, 0, 12) + at, new Vector3(7.5f, 2, 12.05f) + at));   // the thin wall (solids only)
            }
            // the lights, the same in both halves
            doc.Markers.Add(new MapMarker { Kind = MapMarker.Light, X = cx, Y = 4.5f, Z = -13, Radius = 12 });
            (float yaw, float pitch) = MapLighting.AimOf(new Vector3(0, 0, 8) - new Vector3(0, 2.8f, -3), MathF.PI);
            doc.Markers.Add(new MapMarker { Kind = MapMarker.Light, X = cx, Y = 2.8f, Z = -3, Radius = 12, LightType = MapLighting.SpotType, Cone = 35, Yaw = yaw, Pitch = pitch });
            if (solids) doc.Markers.Add(new MapMarker { Kind = MapMarker.Light, LightType = MapLighting.SunType, Yaw = MathF.PI, Pitch = MathHelper.DegreesToRadians(-55) });
        }
    }
}
