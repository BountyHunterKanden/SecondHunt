using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;
using MphRead;
using MphRead.Entities;
using MphRead.Formats;
using MphRead.Formats.Collision;
using MphRead.Formats.Culling;
using OpenTK.Mathematics;

namespace MphRecomp.Arenas
{
    // Props the dev placer puts anywhere in an Echoes arena (Main Gyro Chamber's Cliff Crate, owner 2026-12-01: "remove all
    // the crates i had you add to the morph ball tunnels and add the same crate as something i can add to the map in the
    // dev menu but with a live preview of the actual crate"). The importer bakes each prop's model once in its own arena.bin
    // pass with its foot (bottom middle) at the origin, its box and a grid of Echoes' lighting (EchoesArena.Info.Props);
    // a placed one is that pass moved to its floor spot and turned to its facing, solid as its box (PlacedPropEntity), lit
    // as the nearest lighting sample. Saved with the placements (PickupPlacement.PropSpotData), in every multiplayer match
    // like the file's jump pads (PlacedPickups.Extra), drawn by CampaignArena.DrawCrates.
    public static class PlacedProps
    {
        public const string CliffCrate = "Cliff Crate";

        public sealed class PropModel
        {
            public string Name { get; set; } = "";
            // its draw pass in arena.bin: the model with its foot at the origin
            public int Pass { get; set; }
            // its box round the foot (MPH units, unturned)
            public float[] Min { get; set; } = new float[3];
            public float[] Max { get; set; } = new float[3];
            // Echoes' lighting on a grid over the room: [x, y, z (MPH), ambient rgb, then per light (the way to it, its colour)]
            public List<float[]> Light { get; set; } = new();
        }

        static readonly Dictionary<int, PropModel[]> _rooms = new();

        // an arena registered (info) or gone (null)
        internal static void SetRoom(int roomId, EchoesArena.Info? info)
        {
            lock (_rooms)
            {
                if (info?.Props is { Count: > 0 } p) _rooms[roomId] = p.ToArray();
                else _rooms.Remove(roomId);
            }
        }

        public static IReadOnlyList<PropModel> For(int roomId)
        {
            lock (_rooms)
            {
                return _rooms.TryGetValue(roomId, out PropModel[]? p) ? p : Array.Empty<PropModel>();
            }
        }

        // (a plain loop: the placer asks ~30 times a frame, and a lambda here made 130 KB of garbage a second, 12-23)
        public static PropModel? Find(int roomId, string name)
        {
            IReadOnlyList<PropModel> props = For(roomId);
            for (int i = 0; i < props.Count; i++)
            {
                if (props[i].Name == name) return props[i];
            }
            return null;
        }

        // the lighting sample nearest p (its centre)
        public static CrateLight? LightAt(PropModel m, Vector3 p)
        {
            float[]? best = null;
            float bd = float.MaxValue;
            foreach (float[] s in m.Light)
            {
                if (s.Length < 6) continue;
                float d = (new Vector3(s[0], s[1], s[2]) - p).LengthSquared;
                if (d < bd) { bd = d; best = s; }
            }
            if (best == null) return null;
            var lights = new List<float[]>();
            for (int k = 6; k + 5 < best.Length; k += 6) lights.Add(best[k..(k + 6)]);
            return MiningPlazaPillars.Light(best[3..6], lights);
        }

        // the facing a placer turns a prop to: the level part of the aim (none: as the model stands)
        public static float Yaw(Vector3 facing) => facing.X * facing.X + facing.Z * facing.Z < 1e-6f ? 0 : MathF.Atan2(facing.X, facing.Z);

        public static Matrix4 Model(Vector3 floor, float yaw) => Matrix4.CreateRotationY(yaw) * Matrix4.CreateTranslation(floor);

        public static Vector3 Center(PropModel m, Vector3 floor, float yaw)
        {
            Vector3 mid = (V(m.Min) + V(m.Max)) / 2;
            return Vector3.TransformPosition(mid, Model(floor, yaw));
        }

        static Vector3 V(float[] v) => v is { Length: 3 } ? new Vector3(v[0], v[1], v[2]) : Vector3.Zero;

        // its box as world triangles facing out (9 floats each), for MiningPlazaPillars.Shape
        public static float[] BoxTris(PropModel m, Vector3 floor, float yaw)
        {
            Vector3 lo = V(m.Min), hi = V(m.Max);
            Matrix4 w = Model(floor, yaw);
            Vector3 C(int i) => Vector3.TransformPosition(new Vector3((i & 1) != 0 ? hi.X : lo.X, (i & 2) != 0 ? hi.Y : lo.Y, (i & 4) != 0 ? hi.Z : lo.Z), w);
            // each face's corners counter-clockwise seen from outside (cross(b-a, c-a) out)
            int[][] faces =
            {
                new[] { 0, 4, 6, 2 }, new[] { 1, 3, 7, 5 },   // -x, +x
                new[] { 0, 1, 5, 4 }, new[] { 2, 6, 7, 3 },   // -y, +y
                new[] { 0, 2, 3, 1 }, new[] { 4, 5, 7, 6 },   // -z, +z
            };
            var t = new List<float>(6 * 2 * 9);
            void Tri(Vector3 a, Vector3 b, Vector3 c) { t.Add(a.X); t.Add(a.Y); t.Add(a.Z); t.Add(b.X); t.Add(b.Y); t.Add(b.Z); t.Add(c.X); t.Add(c.Y); t.Add(c.Z); }
            foreach (int[] f in faces)
            {
                Tri(C(f[0]), C(f[1]), C(f[2]));
                Tri(C(f[0]), C(f[2]), C(f[3]));
            }
            return t.ToArray();
        }
    }

    // a placed prop: solid as its box, never hurt or aimed at; drawn as its model's pass where it stands
    public sealed class PlacedPropEntity : EnemyInstanceEntity
    {
        public PlacedProps.PropModel Model { get; }
        public Vector3 Floor { get; }
        public float Yaw { get; }
        public CrateLight? Light { get; }
        public Matrix4 World { get; }
        // its middle (Position is zeroed once it's in the room)
        public Vector3 Center { get; }

        public PlacedPropEntity(int id, PlacedProps.PropModel model, Vector3 floor, float yaw, Scene scene)
            : base(new EnemyInstanceEntityData(EnemyType.HitZone, null!), MphRead.Formats.Culling.NodeRef.None, scene)
        {
            Id = id;
            Model = model;
            Floor = floor;
            Yaw = yaw;
            World = PlacedProps.Model(floor, yaw);
            Position = Center = PlacedProps.Center(model, floor, yaw);
            Light = PlacedProps.LightAt(model, Center);
        }

        protected override void EnemyInitialize()
        {
            NodeRef = _scene.GetNodeRefByName(ArenaModelWriter.RoomNode);
            Flags = EnemyFlags.NoMaxDistance | EnemyFlags.Static | EnemyFlags.Invincible;
            _hurtVolumeInit = _hurtVolume = new CollisionVolume(Position.AddY(-10000), 0);
            Transform = Matrix4.Identity;   // (zeroes Position: the collision is in place, as the sand crates')
            SetCollision(MiningPlazaPillars.Shape(PlacedProps.BoxTris(Model, Floor, Yaw), $"prop{Id}", Terrain.Metal), 0);
            UpdateCollisionTransform(0, Matrix4.Identity);
            UpdateLinkedInverse(0);
        }

        public override bool GetTargetable() => false;
        public override void GetPosition(out Vector3 position) => position = Center;

        protected override bool EnemyGetDrawInfo() => true;

        public void AddPieces(List<(Matrix4, int, CrateLight?, float)> pieces) => pieces.Add((World, Model.Pass, Light, 1));
    }
}
