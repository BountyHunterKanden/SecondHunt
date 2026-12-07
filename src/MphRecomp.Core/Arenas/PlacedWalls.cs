using System;
using System.Collections.Generic;
using MphRead;
using MphRead.Entities;
using MphRead.Formats;
using MphRead.Formats.Collision;
using MphRead.Utility;
using OpenTK.Mathematics;

namespace MphRecomp.Arenas
{
    // Invisible walls the dev placer draws (owner 2026-12-02, Phendrana Shorelines: "a way for me to draw an invisible wall
    // to prevent players from going places i dont want them"). Two marks on the floor make a wall between them: a thin
    // upright box from under the lower mark to Height over the higher one, solid to players only, never drawn in a match.
    // Shots and the scan visor pass, as the map maker's "Wall: players" (MapCompiler.WallCollision). Saved with the
    // placements (PickupPlacement.WallSpotData), in every multiplayer match like the file's jump pads (PlacedPickups.Extra);
    // the placer shows each one as a see-through force field (PlacedWallMarker) so it can be seen and deleted.
    public static class PlacedWalls
    {
        // how high over the higher mark (MPH units; Shorelines' floors span ~40), how far under the lower one, how thick
        public const float Height = 20f, Below = 2f, Thickness = 0.5f;
        // two marks nearer than this along the floor make no wall
        public const float MinLength = 0.5f;

        // the wall's box: its middle, its way along (level, unit), its half length, its bottom and top
        public static (Vector3 Mid, Vector3 Along, float HalfLength, float Bottom, float Top)? Box(Vector3 a, Vector3 b, float height = Height)
        {
            var along = new Vector3(b.X - a.X, 0, b.Z - a.Z);
            float len = along.Length;
            if (len < MinLength) return null;
            along /= len;
            float bottom = MathF.Min(a.Y, b.Y) - Below, top = MathF.Max(a.Y, b.Y) + height;
            var mid = new Vector3((a.X + b.X) / 2, (bottom + top) / 2, (a.Z + b.Z) / 2);
            return (mid, along, len / 2, bottom, top);
        }

        // the box as world triangles facing out (9 floats each)
        public static float[] BoxTris(Vector3 a, Vector3 b, float height = Height)
        {
            if (Box(a, b, height) is not var (mid, along, half, bottom, top)) return Array.Empty<float>();
            var side = new Vector3(-along.Z, 0, along.X) * (Thickness / 2);
            Vector3 C(int i) => new Vector3(mid.X, 0, mid.Z) + along * ((i & 1) != 0 ? half : -half) + side * ((i & 4) != 0 ? 1 : -1)
                + Vector3.UnitY * ((i & 2) != 0 ? top : bottom);
            int[][] faces =
            {
                new[] { 0, 2, 6, 4 }, new[] { 1, 5, 7, 3 },   // the ends
                new[] { 0, 4, 5, 1 }, new[] { 2, 3, 7, 6 },   // bottom, top
                new[] { 0, 1, 3, 2 }, new[] { 4, 6, 7, 5 },   // the sides
            };
            var t = new List<float>(6 * 2 * 9);
            void Tri(Vector3 p, Vector3 q, Vector3 r)
            {
                // facing out: away from the middle
                Vector3 n = Vector3.Cross(q - p, r - p);
                if (Vector3.Dot(n, (p + q + r) / 3 - mid) < 0) (q, r) = (r, q);
                t.Add(p.X); t.Add(p.Y); t.Add(p.Z); t.Add(q.X); t.Add(q.Y); t.Add(q.Z); t.Add(r.X); t.Add(r.Y); t.Add(r.Z);
            }
            foreach (int[] f in faces)
            {
                Tri(C(f[0]), C(f[1]), C(f[2]));
                Tri(C(f[0]), C(f[2]), C(f[3]));
            }
            return t.ToArray();
        }

        // the collision: players only (shots and the scan visor pass), as the map maker's "Wall: players"
        internal static CollisionInstance Shape(float[] t, string name)
        {
            var editors = new List<CollisionDataEditor>();
            for (int k = 0; k + 8 < t.Length; k += 9)
            {
                var a = new Vector3(t[k], t[k + 1], t[k + 2]);
                var b = new Vector3(t[k + 3], t[k + 4], t[k + 5]);
                var c = new Vector3(t[k + 6], t[k + 7], t[k + 8]);
                Vector3 n = Vector3.Cross(b - a, c - a);
                if (n.LengthSquared < 1e-10f) continue;
                n.Normalize();
                float ax = MathF.Abs(n.X), ay = MathF.Abs(n.Y), az = MathF.Abs(n.Z);
                int axis = ay > ax && ay >= az ? 1 : az > ax && az > ay ? 2 : 0;
                var ed = new CollisionDataEditor { Plane = new Vector4(n, Vector3.Dot(n, a)), LayerMask = (ushort)(4 | axis), Terrain = Terrain.Metal };
                ed.Beams = false;
                ed.Scan = false;
                ed.Points.Add(a); ed.Points.Add(b); ed.Points.Add(c);
                editors.Add(ed);
            }
            byte[] bytes = RepackCollision.PackMphCollision(editors);
            CollisionHeader header = Read.ReadStruct<CollisionHeader>(bytes);
            return new CollisionInstance(name, Collision.ReadMphCollision(header, bytes, roomLayerMask: -1), isEntity: true);
        }
    }

    // a placed invisible wall: solid to players, never hurt, aimed at or drawn
    public sealed class PlacedWallEntity : EnemyInstanceEntity
    {
        public Vector3 A { get; }
        public Vector3 B { get; }
        public float WallHeight { get; }
        // its middle (Position is zeroed once it's in the room)
        public Vector3 Center { get; }

        public PlacedWallEntity(int id, Vector3 a, Vector3 b, float height, Scene scene)
            : base(new EnemyInstanceEntityData(EnemyType.HitZone, null!), MphRead.Formats.Culling.NodeRef.None, scene)
        {
            Id = id;
            A = a;
            B = b;
            WallHeight = height;
            Position = Center = PlacedWalls.Box(a, b, height)?.Mid ?? (a + b) / 2;
        }

        protected override void EnemyInitialize()
        {
            NodeRef = _scene.GetNodeRefByName(ArenaModelWriter.RoomNode);
            Flags = EnemyFlags.NoMaxDistance | EnemyFlags.Static | EnemyFlags.Invincible;
            _hurtVolumeInit = _hurtVolume = new CollisionVolume(Position.AddY(-10000), 0);
            Transform = Matrix4.Identity;   // (zeroes Position: the collision is in place, as the placed props')
            SetCollision(PlacedWalls.Shape(PlacedWalls.BoxTris(A, B, WallHeight), $"wall{Id}"), 0);
            UpdateCollisionTransform(0, Matrix4.Identity);
            UpdateLinkedInverse(0);
        }

        public override bool GetTargetable() => false;
        public override void GetPosition(out Vector3 position) => position = Center;

        protected override bool EnemyGetDrawInfo() => false;
    }

    // the placer's look at a wall (the dev solo run only): MPH's force field stretched over it, see-through
    public sealed class PlacedWallMarker : EntityBase
    {
        public PlacedWallMarker(Vector3 a, Vector3 b, float height, Scene scene) : base(EntityType.Model, scene)
        {
            if (PlacedWalls.Box(a, b, height) is var (mid, along, half, bottom, top))
            {
                // the field's face looks along its facing; its width runs along right = up x facing
                var facing = new Vector3(along.Z, 0, -along.X);
                SetTransform(facing, Vector3.UnitY, mid);
                Scale = new Vector3(half, (top - bottom) / 2, 1);
            }
            else
            {
                Position = a;
            }
            Recolor = 0;
            SetUpModel("ForceField").SetAnimation(0);
        }

        public override bool GetTargetable() => false;
    }
}
