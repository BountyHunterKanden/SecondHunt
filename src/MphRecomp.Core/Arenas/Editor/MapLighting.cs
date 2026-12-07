using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using Cube = MphRecomp.Arenas.Editor.BlockWorld.Cube;
using Tri = MphRecomp.Arenas.Editor.BlockMesher.Tri;

namespace MphRecomp.Arenas.Editor
{
    // MAP MAKER lighting (owner 2026-10-30: "lighting objects from campaign and lighting in general as a tool"). The room
    // model is unlit (ArenaModelWriter writes lighting off; the vertex colour is the light), so the map's light is baked into
    // the corners' colours, the way the vanilla rooms carry theirs: a room light (ambient), a sun (one direction, coloured)
    // and placed lights (points with a colour and a radius, shadowed by the blocks). Faces a light reaches are cut into
    // triangles about a unit across so its pool shows. The defaults give exactly BlockMesher's old fixed light. Placed
    // lights also go into the arena as the campaign's LIGHT SOURCE entities (they light hunters and pickups that walk in).
    // A vertex colour can't go over 1, so lights only show where the room light leaves room for them: a dim room.
    // Map version 10 adds the usual light types (owner 2026-11-06: "spot light or directional light ... instead of just
    // radial"): POINT shines all round, SPOT shines a cone one way (soft edged), SUN is a directional light, parallel rays
    // over the whole map from one direction with block shadows (the map's own sun stays unshadowed, as before).
    public sealed class MapLighting
    {
        public static readonly (string Name, float Value)[] RoomLights =
            { ("BRIGHT", 0.7f), ("NORMAL", 0.55f), ("DIM", 0.35f), ("DARK", 0.2f), ("VERY DARK", 0.08f) };
        public static readonly (string Name, float Value)[] Suns = { ("NORMAL", 0.45f), ("STRONG", 0.65f), ("SOFT", 0.25f), ("OFF", 0) };
        public static readonly (string Name, Vector3 Color)[] Colors =
        {
            ("WHITE", new(1, 1, 1)), ("WARM", new(1, 0.82f, 0.55f)), ("COOL", new(0.65f, 0.8f, 1)), ("RED", new(1, 0.25f, 0.2f)),
            ("ORANGE", new(1, 0.55f, 0.15f)), ("YELLOW", new(1, 0.95f, 0.3f)), ("GREEN", new(0.3f, 1, 0.35f)), ("CYAN", new(0.3f, 1, 1)),
            ("BLUE", new(0.3f, 0.45f, 1)), ("PURPLE", new(0.75f, 0.35f, 1)),
        };
        // the way the sun shines (yaw 0 looks along -Z: north)
        public static readonly (string Name, Vector3 Dir)[] SunDirs =
        {
            ("HIGH", new(0.3f, -1, 0.2f)), ("STRAIGHT DOWN", new(0, -1, 0)), ("LOW FROM NORTH", new(0, -0.6f, 1)),
            ("LOW FROM EAST", new(-1, -0.6f, 0)), ("LOW FROM SOUTH", new(0, -0.6f, -1)), ("LOW FROM WEST", new(1, -0.6f, 0)),
        };
        public static readonly float[] Radii = { 4, 6, 8, 12, 16, 24 };
        public const float DefaultRadius = 8;
        public const int PointType = 0, SpotType = 1, SunType = 2;
        public static readonly string[] Types = { "POINT", "SPOT", "DIRECTIONAL" };
        public static readonly string[] TypeHelp = { "shines all round", "shines a cone one way", "parallel light over the whole map, with shadows" };
        public static readonly float[] Cones = { 10, 15, 25, 35, 45, 60, 80 };   // a spot's half angle, degrees
        public const float DefaultCone = 35;
        public static readonly (string Name, float Value)[] Powers =
            { ("FAINT", 0.35f), ("SOFT", 0.6f), ("NORMAL", 1), ("BRIGHT", 1.6f), ("VERY BRIGHT", 2.4f) };
        const float SunLightStrength = 0.5f, SunShadowReach = 96, SoftEdge = 0.6f;   // a spot fades out over its outer 40%

        // Dir: the way a spot or sun shines; CosOuter / CosInner: a spot's cone edge (light 0 / full)
        public readonly record struct Point(Vector3 Position, Vector3 Color, float Radius, int Type, Vector3 Dir, float CosOuter, float CosInner);

        public float Ambient = RoomLights[1].Value, Sun = Suns[0].Value;
        public Vector3 SunColor = Vector3.One;
        public Vector3 SunDir = Vector3.Normalize(SunDirs[0].Dir);
        public readonly List<Point> Lights = new();
        // the shapes that cast shadows with the blocks (SolidShadows: free solids, wedges, cylinders), taken from the map in
        // From; their pieces are worked out once, on the first Relight (From is cheap: the editor calls it every frame for Key)
        public readonly List<MapMarker> Casters = new();
        SolidShadows? _solids;
        bool _solidsMade;

        public bool IsDefault => Lights.Count == 0 && Ambient == RoomLights[1].Value && Sun == Suns[0].Value && SunColor == Vector3.One
            && SunDir == Vector3.Normalize(SunDirs[0].Dir);

        static T Pick<T>((string, T)[] list, int i) => list[Math.Clamp(i, 0, list.Length - 1)].Item2;
        public static Vector3 ColorOf(int i) => Pick(Colors, i);
        public static float RadiusOf(MapMarker m) => m.Radius > 0 ? m.Radius : DefaultRadius;
        public static float ConeOf(MapMarker m) => m.Cone > 0 ? m.Cone : DefaultCone;
        public static float PowerOf(MapMarker m) => m.Power > 0 ? m.Power : 1;
        public static int TypeOf(MapMarker m) => Math.Clamp(m.LightType, 0, Types.Length - 1);
        public static string PowerName(MapMarker m)
        {
            float p = PowerOf(m);
            foreach ((string name, float v) in Powers) if (MathF.Abs(v - p) < 0.01f) return name;
            return $"x{p:0.##}";
        }
        // the way a light shines from its Yaw (0 = north, -Z) and Pitch (up from level)
        public static Vector3 DirOf(float yaw, float pitch) =>
            new(MathF.Sin(yaw) * MathF.Cos(pitch), MathF.Sin(pitch), -MathF.Cos(yaw) * MathF.Cos(pitch));
        public static Vector3 DirOf(MapMarker m) => DirOf(m.Yaw, m.Pitch);
        // Yaw and Pitch shining along d (straight up or down keeps the yaw given)
        public static (float Yaw, float Pitch) AimOf(Vector3 d, float yaw)
        {
            d.Normalize();
            float pitch = MathF.Asin(Math.Clamp(d.Y, -1, 1));
            if (MathF.Abs(d.Y) < 0.999f) yaw = MathF.Atan2(d.X, -d.Z);
            return ((yaw % MathF.Tau + MathF.Tau) % MathF.Tau, pitch);
        }

        // a light marker's light: 1.5 units off the face it was put on (MapMarker X Y Z is the light itself).
        // casts: which shapes cast shadows (null = every one: publish and PLAY bake everything they build; the editor's view
        // passes its shown layers, so a hidden layer's solid drops its shadow with it)
        public static MapLighting From(MapDocument doc, Func<MapMarker, bool>? casts = null)
        {
            var l = new MapLighting
            {
                Ambient = Pick(RoomLights, doc.RoomLight), Sun = Pick(Suns, doc.SunLight), SunColor = ColorOf(doc.SunColor),
                SunDir = Vector3.Normalize(Pick(SunDirs, doc.SunDirection)),
            };
            foreach (MapMarker m in doc.Markers)
            {
                if (m.Kind != MapMarker.Light) continue;
                float cone = ConeOf(m) * MathF.PI / 180;
                l.Lights.Add(new Point(new Vector3(m.X, m.Y, m.Z), ColorOf(m.ItemType) * PowerOf(m), RadiusOf(m), TypeOf(m),
                    Vector3.Normalize(DirOf(m)), MathF.Cos(cone), MathF.Cos(cone * SoftEdge)));
            }
            foreach (MapMarker m in doc.Markers)
            {
                if (m.Kind == MapMarker.Shape && (casts == null || casts(m))) l.Casters.Add(m);
            }
            return l;
        }

        // changes when anything that sets the picture's light changes (the editor relights on it)
        public int Key()
        {
            var h = new HashCode();
            h.Add(Ambient); h.Add(Sun); h.Add(SunColor); h.Add(SunDir);
            foreach (Point p in Lights) h.Add(p);
            return h.ToHashCode();
        }

        void MakeSolids()
        {
            if (_solidsMade) return;
            _solids = SolidShadows.Of(Casters);
            _solidsMade = true;
        }

        // the light a corner at p on a face with normal n gets in Relight (the -mmsurvey solidshadow checks sample with it)
        public Vector3 LightAt(BlockWorld world, Vector3 p, Vector3 n)
        {
            MakeSolids();
            return At(world, p, n);
        }

        // the light reaching a point on a face with normal n (BlockMesher's fixed light with the defaults)
        Vector3 At(BlockWorld world, Vector3 p, Vector3 n)
        {
            Vector3 l = new Vector3(Ambient) + SunColor * (Sun * MathF.Max(0, Vector3.Dot(n, -SunDir)));
            foreach (Point light in Lights)
            {
                if (light.Type == SunType)
                {
                    float sun = Vector3.Dot(n, -light.Dir);
                    if (sun <= 0 || Shadowed(world, p + n * 0.05f, p - light.Dir * SunShadowReach)) continue;
                    l += light.Color * (sun * SunLightStrength);
                    continue;
                }
                Vector3 to = light.Position - p;
                float d = to.Length;
                if (d >= light.Radius || d < 1e-4f) continue;
                float lambert = Vector3.Dot(n, to / d);
                if (lambert <= 0) continue;
                float fall = 1 - d / light.Radius;
                if (light.Type == SpotType)
                {
                    float off = Vector3.Dot(-to / d, light.Dir);
                    if (off <= light.CosOuter) continue;
                    float t = Math.Clamp((off - light.CosOuter) / MathF.Max(1e-4f, light.CosInner - light.CosOuter), 0, 1);
                    fall *= t * t * (3 - 2 * t);
                }
                if (Shadowed(world, p + n * 0.05f, light.Position)) continue;
                l += light.Color * (fall * fall * lambert * 1.3f);
            }
            return l;
        }

        // the faces with this light: each triangle's own colour without the fixed light is its paint, times the light at
        // each corner. Triangles a light reaches are split in four until about a unit across (long merged floors included;
        // a sun light: until about two units, so its shadows show without cutting the whole map fine)
        public List<Tri> Relight(List<Tri> tris, BlockWorld world)
        {
            if (IsDefault) return tris;
            MakeSolids();
            var lit = new List<Tri>(tris.Count + Lights.Count * 400);
            var cache = new Dictionary<(Vector3, Vector3), Vector3>();
            Vector3 Corner(Vector3 p, Vector3 n, Vector3 paint)
            {
                if (!cache.TryGetValue((p, n), out Vector3 l)) cache[(p, n)] = l = At(world, p, n);
                return Vector3.Clamp(paint * l, Vector3.Zero, Vector3.One);
            }
            // 9.3 T2: each corner keeps its own paint (an import's vertex colours); a face with one colour has three equal
            // paints, so it lights exactly as before
            void Emit(in Tri t, Vector3 pa, Vector3 pb, Vector3 pc, Vector3 a, Vector3 b, Vector3 c, Vector2 ua, Vector2 ub, Vector2 uc, int depth)
            {
                float edge = MathF.Max((a - b).LengthSquared, MathF.Max((b - c).LengthSquared, (c - a).LengthSquared));
                float split = depth < 10 ? Reached(t.Normal, a, b, c) : 0;
                if (split > 0 && edge > split * split)
                {
                    Vector3 ab = (a + b) / 2, bc = (b + c) / 2, ca = (c + a) / 2;
                    Vector2 uab = (ua + ub) / 2, ubc = (ub + uc) / 2, uca = (uc + ua) / 2;
                    Vector3 pab = (pa + pb) / 2, pbc = (pb + pc) / 2, pca = (pc + pa) / 2;
                    Emit(t, pa, pab, pca, a, ab, ca, ua, uab, uca, depth + 1);
                    Emit(t, pab, pb, pbc, ab, b, bc, uab, ub, ubc, depth + 1);
                    Emit(t, pca, pbc, pc, ca, bc, c, uca, ubc, uc, depth + 1);
                    Emit(t, pab, pbc, pca, ab, bc, ca, uab, ubc, uca, depth + 1);
                    return;
                }
                lit.Add(new Tri(t, a, b, c, ua, ub, uc, Corner(a, t.Normal, pa), Corner(b, t.Normal, pb), Corner(c, t.Normal, pc)));
            }
            foreach (Tri t in tris)
            {
                float fixedLight = BlockMesher.Light(t.Normal);
                Emit(t, t.ColorA / fixedLight, t.ColorB / fixedLight, t.ColorC / fixedLight, t.A, t.B, t.C, t.UvA, t.UvB, t.UvC, 0);
            }
            return lit;
        }

        // how fine to cut the triangle (0 = not at all): a point or spot light's sphere meets the triangle's box and it is in
        // front of the face (1.2 units), else a sun light shines on the face (2.4)
        float Reached(Vector3 n, Vector3 a, Vector3 b, Vector3 c)
        {
            Vector3 lo = Vector3.ComponentMin(a, Vector3.ComponentMin(b, c)), hi = Vector3.ComponentMax(a, Vector3.ComponentMax(b, c));
            float split = 0;
            foreach (Point light in Lights)
            {
                if (light.Type == SunType)
                {
                    if (Vector3.Dot(n, -light.Dir) > 0) split = 2.4f;
                    continue;
                }
                if (Vector3.Dot(n, light.Position - a) <= 0) continue;
                Vector3 near = Vector3.Clamp(light.Position, lo, hi);
                if ((near - light.Position).LengthSquared < light.Radius * light.Radius) return 1.2f;
            }
            return split;
        }

        // a block between the point and the light (marched in fifths of a unit, stopping short of the light). A free solid,
        // wedge or cylinder first: any stretch of the ray inside one, between the march's start and end, shades the point
        bool Shadowed(BlockWorld world, Vector3 from, Vector3 light)
        {
            Vector3 d = light - from;
            float len = d.Length - 0.3f;
            if (len <= 0) return false;
            d.Normalize();
            if (_solids != null && _solids.Blocks(from, d, 0.1f, len)) return true;
            for (float t = 0.1f; t < len; t += 0.2f)
            {
                if (Blocks(world, from + d * t)) return true;
            }
            return false;
        }

        // the point is inside a block: inside its leaf, and between each axis's dented edges (bilinear across the face)
        public static bool Blocks(BlockWorld world, Vector3 point)
        {
            Vector3 s = (point - BlockWorld.Origin) / BlockWorld.Unit;
            var p = new Vector3i((int)MathF.Floor(s.X), (int)MathF.Floor(s.Y), (int)MathF.Floor(s.Z));
            if (!BlockWorld.InWorld(p, 1)) return false;
            (Cube leaf, Vector3i min, int size) = world.LeafAt(p);
            if (!leaf.Solid) return false;
            Vector3 f = (s - (Vector3)min) / size;
            for (int a = 0; a < 3; a++)
            {
                int u = (a + 1) % 3, v = (a + 2) % 3;
                ushort e00 = leaf.Edges[BlockWorld.EdgeIndex(a, 0, 0)], e10 = leaf.Edges[BlockWorld.EdgeIndex(a, 1, 0)];
                ushort e01 = leaf.Edges[BlockWorld.EdgeIndex(a, 0, 1)], e11 = leaf.Edges[BlockWorld.EdgeIndex(a, 1, 1)];
                if ((e00 & e10 & e01 & e11) == BlockWorld.FullEdge && (e00 | e10 | e01 | e11) == BlockWorld.FullEdge) continue;
                float fu = f[u], fv = f[v];
                float Lerp(int shift) => (1 - fu) * (1 - fv) * ((e00 >> shift) & 0xFF) + fu * (1 - fv) * ((e10 >> shift) & 0xFF)
                    + (1 - fu) * fv * ((e01 >> shift) & 0xFF) + fu * fv * ((e11 >> shift) & 0xFF);
                float at = f[a] * BlockWorld.Steps;
                if (at < Lerp(0) || at > Lerp(8)) return false;
            }
            return true;
        }
    }
}
