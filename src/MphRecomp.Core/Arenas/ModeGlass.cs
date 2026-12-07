using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using MphRead;
using MphRead.Entities;
using MphRead.Formats;
using MphRead.Formats.Collision;
using OpenTK.Mathematics;

namespace MphRecomp.Arenas
{
    // A piece of an arena's own glass that is there in some game modes only (Main Gyro Chamber, owner 2026-12-04: "on
    // main gyro for capture only, can we restore the glass panel window on the left"). The importer leaves the pane out
    // of the arena's collision and look as before (MainGyroChamber.Panes, the 12-01 shot-out windows) and keeps the one
    // pane apart: its glass in a draw pass of its own in arena.bin (ArenaHdWriter.Write's areaPass) and its collision
    // triangles in a side file in the hd folder (File). arena.json and the collision, object and node files are what
    // they were, so the open room every other mode plays in is untouched (and BotMoveTable.Stamp with it). A match in
    // one of the pane's modes adds one entity for it as the room loads (Extra): solid to players and shots as Echoes'
    // pane is, drawn as its pass (CampaignRenderer.PlacedProps.cs); the bots' routes through it are found again
    // (ModeNav). No file (an import from before this): no pane, in any mode.
    public static class ModeGlass
    {
        public const string File = "mode_glass.json";

        public sealed class Pane
        {
            public string Name { get; set; } = "";
            // the game modes it is there in (GameMode names)
            public string[] Modes { get; set; } = Array.Empty<string>();
            // its draw pass in arena.bin (in place: drawn with no transform)
            public int Pass { get; set; }
            // its collision triangles in the room (MPH units, 9 floats each, facing as Echoes' collision has them)
            public float[] Tris { get; set; } = Array.Empty<float>();
            public string Terrain { get; set; } = nameof(MphRead.Terrain.Metal);

            public bool In(GameMode mode) => Modes.Any(m => Enum.TryParse(m, out GameMode g) && g == mode);
        }

        public sealed class FileData
        {
            public List<Pane> Panes { get; set; } = new();
        }

        static readonly Dictionary<int, Pane[]> _rooms = new();

        // the importer: the arena's panes written (none: an older import's file goes)
        internal static void Write(string hdDir, IReadOnlyList<Pane>? panes)
        {
            string file = Path.Combine(hdDir, File);
            if (panes is { Count: > 0 }) System.IO.File.WriteAllText(file, JsonSerializer.Serialize(new FileData { Panes = panes.ToList() }));
            else if (System.IO.File.Exists(file)) System.IO.File.Delete(file);
        }

        // an arena registered (its hd folder) or gone (null)
        internal static void SetRoom(int roomId, string? hdDir)
        {
            Pane[]? panes = null;
            try
            {
                string? file = hdDir == null ? null : Path.Combine(hdDir, File);
                if (file != null && System.IO.File.Exists(file))
                {
                    panes = JsonSerializer.Deserialize<FileData>(System.IO.File.ReadAllText(file))?.Panes.Where(p => p.Tris.Length >= 9).ToArray();
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException)
            {
                Console.WriteLine($"mode glass: room {roomId}: {File} not read ({ex.Message}); no panes");
            }
            lock (_rooms)
            {
                if (panes is { Length: > 0 }) _rooms[roomId] = panes;
                else _rooms.Remove(roomId);
            }
        }

        // the room's panes that are there in this mode
        public static IReadOnlyList<Pane> For(int roomId, GameMode mode)
        {
            lock (_rooms)
            {
                return _rooms.TryGetValue(roomId, out Pane[]? p) ? p.Where(x => x.In(mode)).ToArray() : Array.Empty<Pane>();
            }
        }

        // SceneSetup.HostExtraEntities, after every other entity (ids past theirs, so nothing else's id moves): a pane
        // each in a multiplayer match of one of its modes
        public static IReadOnlyList<EntityBase> Extra(Scene scene, int roomId, IReadOnlyList<EntityBase> entities)
        {
            if (!GameState.Multiplayer) return entities;
            IReadOnlyList<Pane> panes = For(roomId, GameState.Mode);
            if (panes.Count == 0) return entities;
            var list = new List<EntityBase>(entities);
            int id = entities.Count == 0 ? 0 : entities.Max(e => e.Id) + 1;
            foreach (Pane p in panes) list.Add(new ModeGlassEntity(id++, p, scene));
            Console.WriteLine($"mode glass: room {roomId} {GameState.Mode}: {panes.Count} pane(s) in ({string.Join(", ", panes.Select(p => p.Name))})");
            return list;
        }

        // the straight way from a to b passes through one of the panes (ModeNav: a bot's hop the pane shuts). Tried at
        // the ends' own height and lifted (a hop through a window arcs over its sill; the nodes sit on the floors)
        public static bool Blocks(IReadOnlyList<Pane> panes, Vector3 a, Vector3 b)
        {
            foreach (Pane p in panes)
            {
                foreach (float lift in _lifts)
                {
                    Vector3 from = a.AddY(lift), to = b.AddY(lift);
                    for (int k = 0; k + 8 < p.Tris.Length; k += 9)
                    {
                        if (Crosses(from, to, new Vector3(p.Tris[k], p.Tris[k + 1], p.Tris[k + 2]), new Vector3(p.Tris[k + 3], p.Tris[k + 4], p.Tris[k + 5]),
                            new Vector3(p.Tris[k + 6], p.Tris[k + 7], p.Tris[k + 8]))) return true;
                    }
                }
            }
            return false;
        }

        static readonly float[] _lifts = { 0.25f, 1f, 2f, 3f };

        // segment against triangle, either side (Moller-Trumbore)
        static bool Crosses(Vector3 from, Vector3 to, Vector3 a, Vector3 b, Vector3 c)
        {
            Vector3 d = to - from, e1 = b - a, e2 = c - a;
            Vector3 h = Vector3.Cross(d, e2);
            float det = Vector3.Dot(e1, h);
            if (MathF.Abs(det) < 1e-9f) return false;
            float inv = 1 / det;
            Vector3 s = from - a;
            float u = Vector3.Dot(s, h) * inv;
            if (u < 0 || u > 1) return false;
            Vector3 q = Vector3.Cross(s, e1);
            float v = Vector3.Dot(d, q) * inv;
            if (v < 0 || u + v > 1) return false;
            float t = Vector3.Dot(e2, q) * inv;
            return t >= 0 && t <= 1;
        }
    }

    // a pane that is in this match: solid as its triangles (players and shots), never hurt or aimed at; drawn as its pass
    public sealed class ModeGlassEntity : EnemyInstanceEntity
    {
        public ModeGlass.Pane Pane { get; }
        // its middle (Position is zeroed once it's in the room)
        public Vector3 Center { get; }

        public ModeGlassEntity(int id, ModeGlass.Pane pane, Scene scene)
            : base(new EnemyInstanceEntityData(EnemyType.HitZone, null!), MphRead.Formats.Culling.NodeRef.None, scene)
        {
            Id = id;
            Pane = pane;
            Vector3 mid = Vector3.Zero;
            int n = pane.Tris.Length / 3;
            for (int i = 0; i < n; i++) mid += new Vector3(pane.Tris[3 * i], pane.Tris[3 * i + 1], pane.Tris[3 * i + 2]);
            Position = Center = n > 0 ? mid / n : Vector3.Zero;
        }

        protected override void EnemyInitialize()
        {
            NodeRef = _scene.GetNodeRefByName(ArenaModelWriter.RoomNode);
            Flags = EnemyFlags.NoMaxDistance | EnemyFlags.Static | EnemyFlags.Invincible;
            _hurtVolumeInit = _hurtVolume = new CollisionVolume(Position.AddY(-10000), 0);
            Transform = Matrix4.Identity;   // (zeroes Position: the collision is in place, as the placed props')
            Terrain terrain = Enum.TryParse(Pane.Terrain, out Terrain t) ? t : Terrain.Metal;
            SetCollision(MiningPlazaPillars.Shape(Pane.Tris, $"glass{Id}", terrain), 0);
            UpdateCollisionTransform(0, Matrix4.Identity);
            UpdateLinkedInverse(0);
        }

        public override bool GetTargetable() => false;
        public override void GetPosition(out Vector3 position) => position = Center;

        protected override bool EnemyGetDrawInfo() => true;
    }
}
