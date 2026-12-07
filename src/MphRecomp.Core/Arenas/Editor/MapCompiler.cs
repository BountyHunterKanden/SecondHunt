using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MphRead;
using MphRead.Editor;
using MphRead.Entities;
using MphRead.Formats.Collision;
using MphRead.Utility;
using OpenTK.Mathematics;

namespace MphRecomp.Arenas.Editor
{
    // MAP MAKER E0: the block world -> a host room the match code plays like any arena (the Echoes arenas' road:
    // ArenaModelWriter model, packed collision, a spawn file, Metadata.AddHostRoom). One fixed test room, rebuilt on each
    // PLAY; new file names every time so no reader's by-path cache hands back the last build.
    public static class MapCompiler
    {
        public const int RoomId = 1201;
        public const string RoomName = "MAP_MAKER_TEST";
        public const string InGameName = "MAP MAKER TEST";
        public const float NodeRadius = 2.5f, DefendRadius = 4;   // E4 mode markers' rings (vanilla nodes 1.5 - 5, Defender 3.5 - 6)

        static int _build;

        // Budgets (docs/MAP_EDITOR.md section 5b). One collision polygon per rendered triangle. The biggest vanilla multiplayer
        // room (MP2 HARVESTER) has 2922 collision polygons, but that is the DS's limit, not ours: the imported Echoes arena M01
        // already plays with 14,377 triangles. So this is only a heads-up mark, never a cap (owner 10-25); where the Odin
        // starts to struggle was measured 10-25: the Odin runs 60k+ smooth, a GTX 1650 holds 60 fps at 68k, so 30,000 is a
        // generous mark for weaker devices. The model's 4.12 fixed-point range needs no limit (the writer scales the model).
        public const int TriangleSoftLimit = 30000;
        // the collision format's face (and point, plane) indices are 16 bits; the point-index list and the grid go 32-bit
        // ("wc32") when a map needs it, so this is the format's real limit (the packer also refuses 65,535 distinct points)
        public const int TriangleHardLimit = 65535;
        public static string? LastBudgetWarning { get; private set; }
        // the last build's first room portal note (a placed portal that didn't seal...), null when none
        public static string? LastPortalNote { get; private set; }
        // the last build's bots' navigation nodes (0 = built without bots)
        public static int LastBotNodes { get; private set; }
        // survey batch 2 (the map maker's overlays): the last build's room portals (each its corner points) and its bots' map
        // (null = built without bots, or too few nodes)
        public static IReadOnlyList<IReadOnlyList<Vector3>> LastPortals { get; private set; } = Array.Empty<IReadOnlyList<Vector3>>();
        public static ArenaNav.Graph? LastBotGraph { get; private set; }
        // the last build's view before a match's first spawn: from above its first start point, the way it faces (the room
        // has no intro sequence; without a set view the camera sat at the origin with no room part and culled every hunter)
        static (Vector3 Eye, Vector3 Target)? s_startView;

        static MapCompiler()
        {
            // after EchoesArena's own set view (it assigns the hook in its static constructor), which keeps its rooms
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(EchoesArena).TypeHandle);
            Func<MphRead.Scene, (Vector3 Eye, Vector3 Target)?>? before = PlayerEntity.HostPreSpawnView;
            PlayerEntity.HostPreSpawnView = scene => scene.Room?.Meta?.Id == RoomId ? s_startView : before?.Invoke(scene);
        }

        // returns the room name for the match's arena= argument
        public static string Compile(BlockWorld world, string folder, Vector3 spawn, float yaw, TextureLibrary? textures = null, bool perfRenderOnly = false, bool lavaDamage = true, bool autoPortals = false, bool bots = false,
            IReadOnlyList<MapMarker>? markers = null, float? killHeight = null, MapLighting? lighting = null, int sky = 0, int music = 0, string? title = null) =>
            CompileBaked(Bake(world, textures, markers, lighting, lavaDamage, perfRenderOnly), folder, spawn, yaw, textures, autoPortals, bots, markers, killHeight, lighting, sky, music, title);

        // E10a: the map's own faces, baked: what PLAY draws (lit) and collides with, before the markers' entities, elements,
        // invisible walls and water are added. PUBLISH optimizes this and writes it to the public copy, which plays from it
        // without the blocks (MapPublish)
        public sealed class Baked
        {
            public List<BlockMesher.Tri> Drawn = new();                 // with the map's light in their corners; texture library ids
            public List<CollisionDataEditor> Collision = new();         // the faces' flags (surface, friction, presets) set
            public List<bool> Wall = new();                             // per Collision entry: an opaque solid face (closes a room part)
            public List<(Vector3 A, Vector3 B, Vector3 C)> ExtraWalls = new();   // walls left out of the collision (perfRenderOnly)
            public List<(Vector3 Min, Vector3 Max)> MeshWater = new();  // E7a water meshes' swim boxes
            public Vector3 Min = new(float.MaxValue), Max = new(float.MinValue);
            public int Faces, LavaFaces, PresetFaces;
            public bool PerfRenderOnly, LavaDamage = true;
            // 9.3 T1 texture packs: the slots packed faces name (Tex = MapTexturePack.Base + slot), each slot's texture, and
            // the textures (baked from the source images, or read from the pack file beside a public copy). Empty: no pack
            public List<MapTexturePack.Slot> PackSlots = new();
            public List<int> PackSlotTexture = new();
            public List<MapTexturePack.PackTexture> PackTextures = new();

            public bool PackOpaque(int tex)
            {
                int slot = tex - MapTexturePack.Base;
                return slot < 0 || slot >= PackSlotTexture.Count || PackSlotTexture[slot] >= PackTextures.Count || PackTextures[PackSlotTexture[slot]].Opaque;
            }
        }

        public static Baked Bake(BlockWorld world, TextureLibrary? textures, IReadOnlyList<MapMarker>? markers, MapLighting? lighting, bool lavaDamage = true, bool perfRenderOnly = false)
        {
            List<BlockMesher.Tri> tris = BlockMesher.Build(world, textures, merge: true);
            // Q5: shapes are drawn, lit and collided like block faces
            if (markers != null) tris.AddRange(ShapeMesher.Build(markers, textures));
            int closedFaces = tris.Count;   // B4 [44a67de5]: blocks and shapes (closed pieces), for CollisionSeams
            // E7a imported meshes: solid pieces like shapes; noclip and water pieces drawn only, invisible ones collided only
            MeshMesher.Result? meshes = markers != null ? MeshMesher.Build(markers, textures, pack: true) : null;
            if (meshes != null) tris.AddRange(meshes.Solid);
            List<BlockMesher.Tri> collided = meshes?.CollideOnly.Count > 0 ? tris.Concat(meshes.CollideOnly).ToList() : tris;
            if (collided.Count == 0 && (meshes == null || meshes.DrawOnly.Count == 0))
                throw new InvalidOperationException("The map has no blocks, shapes or meshes.");
            var baked = new Baked { Faces = tris.Count, PerfRenderOnly = perfRenderOnly, LavaDamage = lavaDamage };
            // 9.3 T1: imported pieces with their own pictures: the pictures baked into the game's texture format (PUBLISH
            // writes them as the pack; PLAY draws them)
            if (meshes?.Slots.Count > 0)
            {
                var packClock = System.Diagnostics.Stopwatch.StartNew();
                baked.PackSlots.AddRange(meshes.Slots);
                (baked.PackTextures, baked.PackSlotTexture) = MapTexturePack.Bake(meshes.Slots);
                Console.WriteLine($"Map maker: {baked.PackTextures.Count} pack textures for {meshes.Slots.Count} slots baked in {packClock.Elapsed.TotalSeconds:0.00} s");
            }
            if (meshes != null)
            {
                baked.MeshWater.AddRange(meshes.Water);
                if (meshes.Count > 0) Console.WriteLine($"Map maker: {meshes.Count} mesh triangles ({meshes.Solid.Count} solid, "
                    + $"{meshes.DrawOnly.Count} drawn only, {meshes.CollideOnly.Count} collided only, {meshes.Water.Count} water boxes)");
            }
            // perfRenderOnly (the Odin perf test): a map past the collision format's cap keeps every triangle to draw but
            // collides with only every k-th small one (big floor triangles always), so the floor stays solid
            static bool Big(BlockMesher.Tri t) =>
                Vector3.Distance(t.A, t.B) > 2 || Vector3.Distance(t.B, t.C) > 2 || Vector3.Distance(t.A, t.C) > 2;
            int stride = 1;
            if (perfRenderOnly && collided.Count > TriangleHardLimit)
            {
                int bigCount = collided.Count(Big);
                stride = Math.Max(1, (collided.Count - bigCount + 14999 - bigCount) / Math.Max(1, 15000 - bigCount));
            }
            // the model: the faces with the map's light baked into their corners (lit faces are split finer); the collision
            // keeps the unsplit faces
            // Q6 decals: drawn (and lit) with the faces, never collided
            List<BlockMesher.Tri> decals = markers != null ? DecalMesher.Build(markers, textures) : new List<BlockMesher.Tri>();
            if (meshes != null) decals.AddRange(meshes.DrawOnly);
            List<BlockMesher.Tri> shown = decals.Count > 0 ? tris.Concat(decals).ToList() : tris;
            baked.Drawn = lighting?.Relight(shown, world) ?? shown;
            // Q3 volumes: boxes from the map's volume markers, by type
            var volumes = (markers ?? Array.Empty<MapMarker>()).Where(m => m.Kind == MapMarker.Volume && m.SX > 0 && m.SY > 0 && m.SZ > 0).ToList();
            var presets = volumes.Where(v => v.ItemType >= MapMarker.VolHologram && v.ItemType <= MapMarker.VolNoScan).Select(v => (Box: v.VolumeBox(), v.ItemType)).ToList();
            // E8 room portals: the map split into rooms the game culls (RoomParts); walled by the opaque solid faces only
            // (see-through textures, hologram and shoot-through faces don't close a room)
            var hollow = volumes.Where(v => v.ItemType == MapMarker.VolHologram || v.ItemType == MapMarker.VolShootThrough).Select(v => v.VolumeBox()).ToList();
            bool Blocks(BlockMesher.Tri t)
            {
                if ((t.Surf & (BlockWorld.SurfHologram | BlockWorld.SurfShootThrough)) != 0) return false;
                if (MapTexturePack.IsPacked(t.Tex) && !baked.PackOpaque(t.Tex)) return false;   // 9.3 T1: see-through pack texels
                if (t.Tex != 0 && textures?.Get(t.Tex) is { } e && (e.Blended || e.Translucent)) return false;
                if (hollow.Count > 0)
                {
                    Vector3 mid = (t.A + t.B + t.C) / 3;
                    if (hollow.Any(b => Inside(b, mid))) return false;
                }
                return true;
            }
            collided = CollisionFaces(collided, closedFaces, markers, out int closedKept, log: true);
            int wallFaces = closedKept + tris.Count - closedFaces;
            int triIndex = 0;
            foreach (BlockMesher.Tri t in collided)
            {
                Vector3 n = t.Normal;
                bool wall = triIndex < wallFaces && Blocks(t);
                if (triIndex++ % stride != 0 && !Big(t))
                {
                    if (wall) baked.ExtraWalls.Add((t.A, t.B, t.C));
                    goto drawnOnly;
                }
                var ed = new CollisionDataEditor { Plane = TriPlane(t), LayerMask = (ushort)(4 | PrimaryAxis(n)) };
                // the surface type (footsteps, beam splats): the face's own (E4) or its texture's; lava burns unless the map
                // turned lava damage off, acid always burns (vanilla: the Damaging flag, 1 a tick in 8 like lava)
                Terrain terrain = FaceTerrain(t, textures, baked);
                if (terrain == Terrain.Lava) baked.LavaFaces++;
                ed.Terrain = terrain == Terrain.Lava && !lavaDamage ? Terrain.Rock : terrain;
                if (terrain == Terrain.Acid) ed.Damaging = true;
                // Q4 friction (the game's Slipperiness, independent of the terrain): the face's own, else ice brings its slipperiness
                // (very slippery) and everything else grips
                ed.Slipperiness = BlockWorld.Slipperiness(t.Grip, terrain);
                // pass-through presets (vanilla flags): hologram walls let hunters and shots through, player walls stop
                // hunters only (the vanilla arenas' edge and ceiling caps), reflecting faces bounce beams (Gorea 2's room)
                if ((t.Surf & BlockWorld.SurfHologram) != 0) { ed.Players = false; ed.Beams = false; }
                if ((t.Surf & BlockWorld.SurfShootThrough) != 0) ed.Beams = false;
                if ((t.Surf & BlockWorld.SurfReflect) != 0) ed.Reflect = true;
                // no-scan faces (Q3): the scan visor's ray passes them (vanilla IgnoreScan)
                if ((t.Surf & BlockWorld.SurfNoScan) != 0) ed.Scan = false;
                // Q3 preset volumes: the same presets on every face whose middle is inside the box
                if (presets.Count > 0)
                {
                    Vector3 mid = (t.A + t.B + t.C) / 3;
                    bool hit = false;
                    foreach (((Vector3, Vector3) box, int type) in presets)
                    {
                        if (!Inside(box, mid)) continue;
                        hit = true;
                        switch (type)
                        {
                        case MapMarker.VolHologram: ed.Players = false; ed.Beams = false; break;
                        case MapMarker.VolShootThrough: ed.Beams = false; break;
                        case MapMarker.VolReflect: ed.Reflect = true; break;
                        case MapMarker.VolNoScan: ed.Scan = false; break;
                        }
                    }
                    if (hit) baked.PresetFaces++;
                }
                ed.Points.Add(t.A); ed.Points.Add(t.B); ed.Points.Add(t.C);
                baked.Collision.Add(ed);
                baked.Wall.Add(wall);
            drawnOnly:
                baked.Min = Vector3.ComponentMin(baked.Min, Vector3.ComponentMin(t.A, Vector3.ComponentMin(t.B, t.C)));
                baked.Max = Vector3.ComponentMax(baked.Max, Vector3.ComponentMax(t.A, Vector3.ComponentMax(t.B, t.C)));
            }
            foreach (BlockMesher.Tri t in meshes?.DrawOnly ?? new List<BlockMesher.Tri>())
            {
                baked.Min = Vector3.ComponentMin(baked.Min, Vector3.ComponentMin(t.A, Vector3.ComponentMin(t.B, t.C)));
                baked.Max = Vector3.ComponentMax(baked.Max, Vector3.ComponentMax(t.A, Vector3.ComponentMax(t.B, t.C)));
            }
            return baked;
        }

        // B4 [44a67de5]: the faces the match collides with, from the faces as meshed (collided[0..closed) blocks and shapes,
        // then mesh pieces): (1) faces back to back (a block flush against a free solid, two solids flush) leave the
        // collision where they cover each other (matter on both sides; the pair's top edge caught the ball); (2) flat
        // strips laid out again as few big rectangles (the game pushes a hunter off a neighbouring polygon's edge, so thin
        // strips pushed Samus along a cut's edge). Faces players pass (hologram, shoot-through) take no part in (1), faces
        // under a preset volume keep their own in (2) (the presets go by each face's middle). Bake and the editor's
        // collision count both use it. closedKept: how many faces the closed part has now (they stay first)
        public static List<BlockMesher.Tri> CollisionFaces(List<BlockMesher.Tri> collided, int closed, IReadOnlyList<MapMarker>? markers, out int closedKept,
            bool log = false)
        {
            var volumes = (markers ?? Array.Empty<MapMarker>()).Where(m => m.Kind == MapMarker.Volume && m.SX > 0 && m.SY > 0 && m.SZ > 0).ToList();
            var boxes = volumes.Where(v => v.ItemType >= MapMarker.VolHologram && v.ItemType <= MapMarker.VolNoScan).Select(v => v.VolumeBox()).ToList();
            var hollow = volumes.Where(v => v.ItemType == MapMarker.VolHologram || v.ItemType == MapMarker.VolShootThrough).Select(v => v.VolumeBox()).ToList();
            collided = CollisionSeams.Trim(collided, closed, t => (t.Surf & (BlockWorld.SurfHologram | BlockWorld.SurfShootThrough)) == 0
                && (hollow.Count == 0 || !hollow.Any(b => Inside(b, (t.A + t.B + t.C) / 3))), out closedKept, out int dropped, out int cut);
            collided = CollisionSeams.Regrid(collided, closedKept, t =>
            {
                Vector3 lo = Vector3.ComponentMin(t.A, Vector3.ComponentMin(t.B, t.C)), hi = Vector3.ComponentMax(t.A, Vector3.ComponentMax(t.B, t.C));
                return !boxes.Any(b => lo.X <= b.Max.X && hi.X >= b.Min.X && lo.Y <= b.Max.Y && hi.Y >= b.Min.Y && lo.Z <= b.Max.Z && hi.Z >= b.Min.Z);
            }, out closedKept, out int before, out int after);
            if (log && dropped + cut > 0) Console.WriteLine($"Map maker: {dropped} collision faces between pieces left out, {cut} cut down to their open part");
            if (log && before > 0) Console.WriteLine($"Map maker: {before} flat collision rectangles laid out again as {after}");
            return collided;
        }

        // the plain checker as a DS direct-colour texture from its editor picture (TextureLibrary.PlainEntry), tiled like the
        // library's textures, so its squares sit on the same world grid in the game as in the editor
        static ArenaModelWriter.TexMaterial CheckerMaterial()
        {
            TextureLibrary.Entry e = TextureLibrary.PlainEntry;
            static uint Five(byte v) => (uint)Math.Clamp((int)MathF.Round(v / 255f * 31), 0, 31);
            var data = new List<TextureData>(e.Width * e.Height);
            for (int i = 0; i < e.Width * e.Height; i++)
                data.Add(new TextureData(Five(e.Rgba[i * 4]) | Five(e.Rgba[i * 4 + 1]) << 5 | Five(e.Rgba[i * 4 + 2]) << 10 | 0x8000u, 255));
            return new ArenaModelWriter.TexMaterial { Name = "mmchecker", Texture = new Texture(TextureFormat.DirectRgb, (ushort)e.Width, (ushort)e.Height), Data = data };
        }

        static bool Inside((Vector3 Min, Vector3 Max) b, Vector3 p) => p.X >= b.Min.X && p.X <= b.Max.X && p.Y >= b.Min.Y && p.Y <= b.Max.Y
            && p.Z >= b.Min.Z && p.Z <= b.Max.Z;

        // a collision polygon's triangles (a fan: merged polygons are convex)
        public static IEnumerable<(Vector3 A, Vector3 B, Vector3 C)> Fan(IReadOnlyList<Vector3> p)
        {
            for (int i = 1; i + 1 < p.Count; i++) yield return (p[0], p[i], p[i + 1]);
        }

        // the baked faces + the markers' entities, elements, invisible walls and water -> the room's files; returns the room name.
        // The markers' shapes, meshes and decals are already in the baked faces (a public copy carries none)
        public static string CompileBaked(Baked baked, string folder, Vector3 spawn, float yaw, TextureLibrary? textures, bool autoPortals, bool bots,
            IReadOnlyList<MapMarker>? markers, float? killHeight, MapLighting? lighting, int sky, int music, string? title)
        {
            Directory.CreateDirectory(folder);
            foreach (string old in Directory.GetFiles(folder, "mm*_*.bin"))
            {
                try { File.Delete(old); } catch (IOException) { }
            }
            string archive = $"mm{++_build}";
            List<BlockMesher.Tri> drawn = baked.Drawn;
            // 9.3 T2: faces that tile a picture further than the model's texel range are cut (drawn only; the collision is
            // untouched and faces.bin keeps them whole)
            int beforeSplit = drawn.Count;
            drawn = TileSplit(drawn, t => TexSize(t, baked, textures));
            if (drawn.Count != beforeSplit) Console.WriteLine($"Map maker: tile splits: {beforeSplit} -> {drawn.Count} drawn triangles");
            LastTileSplit = (beforeSplit, drawn.Count);
            var corners = new List<ArenaModelWriter.Corner>(drawn.Count * 3);
            var editors = new List<CollisionDataEditor>(baked.Collision);
            Vector3 min = baked.Min, max = baked.Max;
            // the plain checker: its own material after the library's (then the water's); faces from older public copies
            // (Tex 0, the checker shaded in) stay flat colour
            int checkerMaterial = textures?.Entries.Count ?? 0;
            // 9.3 T1: pack textures after the checker and the water's place (packStart + the slot's texture)
            int packStart = checkerMaterial + 2;
            foreach (BlockMesher.Tri t in drawn)
            {
                int m = t.Tex == TextureLibrary.Plain ? checkerMaterial : textures?.IndexOf(t.Tex) ?? -1;   // library id -> material index; -1 = flat colour
                if (MapTexturePack.IsPacked(t.Tex))
                {
                    int slot = t.Tex - MapTexturePack.Base;
                    m = slot < baked.PackSlotTexture.Count && baked.PackSlotTexture[slot] < baked.PackTextures.Count ? packStart + baked.PackSlotTexture[slot] : -1;
                }
                corners.Add(new ArenaModelWriter.Corner(t.A, t.ColorA, m, t.UvA));
                corners.Add(new ArenaModelWriter.Corner(t.B, t.ColorB, m, t.UvB));
                corners.Add(new ArenaModelWriter.Corner(t.C, t.ColorC, m, t.UvC));
            }
            var volumes = (markers ?? Array.Empty<MapMarker>()).Where(m => m.Kind == MapMarker.Volume && m.SX > 0 && m.SY > 0 && m.SZ > 0).ToList();
            List<(Vector3 Min, Vector3 Max)> Boxes(params int[] types) => volumes.Where(v => types.Contains(v.ItemType)).Select(v => v.VolumeBox()).ToList();
            int presetCount = volumes.Count(v => v.ItemType >= MapMarker.VolHologram && v.ItemType <= MapMarker.VolNoScan);
            // Q3 invisible walls: a box of 12 collision triangles facing out, never drawn. Players-only walls let shots through,
            // shots-only walls let hunters through (the vanilla flags)
            int wallBoxes = 0;
            foreach (MapMarker v in volumes)
            {
                if (!IsWall(v)) continue;
                editors.AddRange(WallCollision(v));
                wallBoxes++;
            }
            // Q9 elements: pieces of vanilla rooms, drawn by RoomEntity from the player's own copy of their room
            // (RoomMetadata.HostElements) and solid where their drawn faces are (the see-through and glow layers too, but not the
            // additive glow); an element whose room can't be read is left out (the editor shows it with a red cross)
            var elements = new List<(string Room, string? Node, IReadOnlyList<string> Skip, Matrix4 Transform)>();
            int elementTris = 0;
            foreach (MapMarker m in (markers ?? Array.Empty<MapMarker>()).Where(m => m.Kind == MapMarker.Element))
            {
                if (MapElements.Get(m) is not { } piece) continue;
                // one entry per node of the piece (a part may join several, like the glass tube and its collar rings)
                if (piece.Part == null) elements.Add((piece.Room, null, MapElements.SkyNodes(piece.Room), MapElements.Transform(piece, m)));
                else foreach (string node in MapElements.NodeNames(piece.Part)) elements.Add((piece.Room, node, MapElements.SkyNodes(piece.Room), MapElements.Transform(piece, m)));
                foreach (CollisionDataEditor ed in ElementCollision(piece, m))
                {
                    editors.Add(ed);
                    elementTris++;
                }
                (Vector3 lo, Vector3 hi) = MapElements.Box(piece, m);
                min = Vector3.ComponentMin(min, lo);
                max = Vector3.ComponentMax(max, hi);
            }
            if (elements.Count > 0) Console.WriteLine($"Map maker: {elements.Count} elements, {elementTris} collision triangles");
            // Q3 water: its surface drawn (both sides, see-through, the Glass texture sliding, in the water's colour), swimmable
            // (PlayerEntity.HostSwimWater) and tinted under (CampaignArena.DrawArenaUnderwater)
            List<(Vector3 Min, Vector3 Max)> water = Boxes(MapMarker.VolWater);
            int waterMaterial = textures != null && water.Count > 0 && textures.Get(WaterTexture) != null ? checkerMaterial + 1 : -1;
            if (waterMaterial >= 0)
            {
                var tint = new Vector3(EchoesArena.WaterFog[0], EchoesArena.WaterFog[1], EchoesArena.WaterFog[2]);
                foreach ((Vector3 lo, Vector3 hi) in water)
                {
                    Vector3 p0 = new(lo.X, hi.Y, lo.Z), p1 = new(hi.X, hi.Y, lo.Z), p2 = new(hi.X, hi.Y, hi.Z), p3 = new(lo.X, hi.Y, hi.Z);
                    ArenaModelWriter.Corner C(Vector3 p) => new(p, tint, waterMaterial, new Vector2(p.X / 4, p.Z / 4));
                    corners.AddRange(new[] { C(p0), C(p2), C(p1), C(p0), C(p3), C(p2), C(p0), C(p1), C(p2), C(p0), C(p2), C(p3) });
                }
            }
            // E7a water meshes swim in their box; their own faces are the surface (drawn with the rest)
            List<(Vector3 Min, Vector3 Max)> swim = baked.MeshWater.Count > 0 ? water.Concat(baked.MeshWater).ToList() : water;
            EchoesMovement.SetSwimWater(RoomId, swim.Count > 0 ? swim.ToArray() : null);
            int faceCount = baked.Collision.Count;
            if (faceCount + elementTris > TriangleHardLimit && !baked.PerfRenderOnly)
                throw new InvalidOperationException($"{faceCount + elementTris} triangles{(elementTris > 0 ? $" ({elementTris} of them elements)" : "")}: "
                    + $"the collision format holds at most {TriangleHardLimit}. Take some blocks, elements or mesh triangles away");
            List<ArenaModelWriter.TexMaterial> materials = textures?.Entries.Select(e => new ArenaModelWriter.TexMaterial
            {
                Name = $"mmtex{e.Id}", Texture = e.Texture, Data = e.Data, Palette = e.Palette, ScrollS = e.ScrollS, ScrollT = e.ScrollT,
                Alpha = e.Alpha, RenderMode = e.Blended || e.Translucent ? RenderMode.Translucent : RenderMode.Normal
            }).ToList() ?? new List<ArenaModelWriter.TexMaterial>();
            materials.Add(CheckerMaterial());   // at checkerMaterial; the writer keeps only materials a triangle uses
            if (waterMaterial >= 0 && textures!.Get(WaterTexture) is { } glass)
            {
                materials.Add(new ArenaModelWriter.TexMaterial { Name = "mmwater", Texture = glass.Texture, Data = glass.Data, Palette = glass.Palette,
                    ScrollS = 1, ScrollT = 0, Alpha = 12, RenderMode = RenderMode.Translucent });
            }
            if (baked.PackTextures.Count > 0)
            {
                while (materials.Count < packStart) materials.Add(CheckerMaterial());   // (an unused place: the writer keeps only used ones)
                for (int i = 0; i < baked.PackTextures.Count; i++) materials.Add(baked.PackTextures[i].Material(i));
            }
            // E8 room portals: the map split into rooms the game culls (RoomParts), walled by the baked opaque solid faces
            var walls = new List<(Vector3 A, Vector3 B, Vector3 C)>(baked.ExtraWalls);
            for (int i = 0; i < baked.Collision.Count; i++)
            {
                if (baked.Wall[i]) walls.AddRange(Fan(baked.Collision[i].Points));
            }
            List<(Vector3 Min, Vector3 Max)> portalBoxes = Boxes(MapMarker.VolPortal);
            RoomParts.Result? parts = RoomParts.Build(walls, portalBoxes, autoPortals,
                min, max, corners, out List<int>? triParts);
            int partCount = parts?.Count ?? 1;
            if (parts != null)
            {
                if (parts.Portals.Count > 0) Console.WriteLine($"Map maker: {partCount} room parts, {parts.Portals.Count} portals ({parts.Placed} placed, {parts.Auto} found)");
                foreach (string note in parts.Notes) Console.WriteLine("Map maker: " + note);
            }
            LastPortalNote = parts?.Notes.FirstOrDefault();
            LastPortals = parts?.Portals.Select(p => (IReadOnlyList<Vector3>)p.Points.ToList()).ToList() ?? new List<IReadOnlyList<Vector3>>();
            (byte[] model, byte[] anim) = ArenaModelWriter.Write(RoomName, corners, materials, partCount > 1 ? triParts : null, partCount);
            LastBudgetWarning = drawn.Count > TriangleSoftLimit
                ? $"{drawn.Count} triangles: a very big map; weak devices (old phones, integrated graphics) may stutter. Not a limit, just a heads-up" : null;
            Console.WriteLine($"Map maker: compiled {baked.Faces} faces, {drawn.Count} drawn triangles ({editors.Count} collision polygons), {model.Length / 1024} KB model"
                + (baked.LavaFaces > 0 ? $", {baked.LavaFaces} lava faces ({(baked.LavaDamage ? "burn" : "no damage")})" : "") + (LastBudgetWarning != null ? $" (warning: {LastBudgetWarning})" : ""));
            File.WriteAllBytes(Path.Combine(folder, $"{archive}_Model.bin"), model);
            File.WriteAllBytes(Path.Combine(folder, $"{archive}_Anim.bin"), anim);
            File.WriteAllBytes(Path.Combine(folder, $"{archive}_Collision.bin"), RepackCollision.PackMphCollision(editors, partCount > 1 ? parts!.Portals : new List<Portal>()));

            // the first spawn at the cursor, facing the way the camera looks (you start there); then the map's placed start
            // points (E4), or without any a second one beside the first (a match wants at least two)
            var facing = new Vector3(MathF.Sin(yaw), 0, -MathF.Cos(yaw));
            s_startView = (spawn + new Vector3(0, 2, 0), spawn + new Vector3(0, 1.5f, 0) + facing * 8);
            var side = new Vector3(-facing.Z, 0, facing.X);
            var ents = new List<EntityEditorBase>();
            void AddSpawn(Vector3 at, Vector3 look) => ents.Add(new PlayerSpawnEntityEditor { Id = (short)(ents.Count + 1), LayerMask = 0xFFFF,
                NodeName = ArenaModelWriter.RoomNode, Position = at, Up = Vector3.UnitY, Facing = look, Availability = 0, Active = true, TeamIndex = -1 });
            AddSpawn(spawn, facing);
            List<MapMarker> placed = markers?.Where(m => m.Kind == MapMarker.Spawn).ToList() ?? new();
            foreach (MapMarker m in placed.Where(m => (new Vector3(m.X, m.Y, m.Z) - spawn).Length > 1)) AddSpawn(new Vector3(m.X, m.Y + 0.05f, m.Z), new Vector3(MathF.Sin(m.Yaw), 0, -MathF.Cos(m.Yaw)));
            if (ents.Count < 2) AddSpawn(spawn + side * 1.5f, facing);

            // E3 PLAY with bots: their navigation graph over the collision (the First Hunt arenas' road: ArenaNav, anchored at
            // the spawns, MPH's own moves only); without bots the room has no node file and the last build's nav is dropped
            bool nav = false;
            if (bots)
            {
                // the faces hunters stand on: not the holograms (MphRead's Players getter reads the IgnorePlayers bit itself, so
                // filtering on it kept only the holograms and every map got an empty bots' map)
                var ray = new ArenaRaycaster(editors.Where(e => !e.Flags.TestFlag(CollisionFlags.IgnorePlayers)).SelectMany(e => Fan(e.Points)).ToList());
                ArenaNav.Graph graph = ArenaNav.Build(ray, ents.Select(e => e.Position).ToList(), min.Y - 5, echoesMoves: false,
                    noBots: Boxes(MapMarker.VolNoBots, MapMarker.VolKill));
                LastBotNodes = graph.Nodes.Count;
                LastBotGraph = graph.Nodes.Count > 1 ? graph : null;
                if (graph.Nodes.Count > 1)
                {
                    File.WriteAllBytes(Path.Combine(folder, $"{archive}_Node.bin"), ArenaNav.Write(graph));
                    nav = true;
                    // the bots need spawns of their own (stacked on one spot they'd start inside each other): up to four more
                    // on the walkable floor, each as far as it can be from the spawns so far, until there are six
                    for (int extra = 0; extra < 4 && ents.Count < 6; extra++)
                    {
                        Vector3 far = graph.Nodes.MaxBy(n => ents.Min(e => (n - e.Position).LengthSquared));
                        if (ents.Min(e => (far - e.Position).Length) < 3) break;
                        Vector3 look = new(spawn.X - far.X, 0, spawn.Z - far.Z);
                        ents.Add(new PlayerSpawnEntityEditor { Id = (short)(ents.Count + 1), LayerMask = 0xFFFF, NodeName = ArenaModelWriter.RoomNode,
                            Position = far + new Vector3(0, 0.05f, 0), Up = Vector3.UnitY, Facing = look.LengthSquared > 0.01f ? look.Normalized() : facing,
                            Availability = 0, Active = true, TeamIndex = -1 });
                    }
                }
                Console.WriteLine($"Map maker: bot map {graph.Nodes.Count} nodes" + (nav ? "" : " (too few: no bots' map)"));
                ArenaNav.SetRoom(RoomId, nav ? new EchoesArena.Info { NavVersion = ArenaNav.Version, NavLinks = graph.Links.Count > 0 ? graph.Links : null } : null);
            }
            else { ArenaNav.SetRoom(RoomId, null); LastBotNodes = 0; LastBotGraph = null; }
            // E4 placed pickups: vanilla multiplayer item spawns, respawning about as fast as the vanilla arenas' ones
            int items = 0;
            foreach (MapMarker m in markers ?? Array.Empty<MapMarker>())
            {
                if (m.Kind != MapMarker.Item || !Enum.IsDefined(typeof(ItemType), m.ItemType) || m.ItemType < 0) continue;
                var item = (ItemType)m.ItemType;
                ents.Add(new ItemSpawnEntityEditor { Id = (short)(ents.Count + 1), LayerMask = 0xFFFF, NodeName = ArenaModelWriter.RoomNode,
                    Position = new Vector3(m.X, m.Y, m.Z), Up = Vector3.UnitY, Facing = Vector3.UnitZ, ParentId = 0xFFFF, ItemType = item,
                    Enabled = true, HasBase = false, AlwaysActive = false, MaxSpawnCount = 0, SpawnInterval = RespawnFrames(item), SpawnDelay = 0,
                    NotifyEntityId = -1, CollectedMessage = Message.None });
                items++;
            }
            // E4 jump pads (vanilla MP pads: the "JumpPad" model, a cylinder of radius 1 and height 1, no cooldown, biped and
            // alt form; the launch solved to land on the maker's spot, MapPads) and one-way teleporters (the "TeleporterMP"
            // model; no target room = a jump to TargetPosition in this room, facing the teleporter's way)
            int pads = 0, teles = 0;
            foreach (MapMarker m in markers ?? Array.Empty<MapMarker>())
            {
                var at = new Vector3(m.X, m.Y, m.Z);
                var to = new Vector3(m.TX, m.TY, m.TZ);
                if (m.Kind == MapMarker.Pad)
                {
                    MapPads.Launch launch = MapPads.Solve(at, to);
                    if (launch.TooFar) continue;
                    ents.Add(new JumpPadEntityEditor { Id = (short)(ents.Count + 1), LayerMask = 0xFFFF, NodeName = ArenaModelWriter.RoomNode,
                        Position = at, Up = Vector3.UnitY, Facing = Vector3.UnitZ, ParentId = 0xFFFF,
                        Volume = new CollisionVolume(Vector3.UnitY, Vector3.Zero, MapPads.PadRadius, MapPads.PadHeight),
                        BeamVector = launch.Vector.Normalized() * 4, Speed = launch.Vector.Length, ControlLockTime = MapPads.Lock,
                        CooldownTime = 0, Active = true, ModelId = 0, BeamType = 0, TriggerFlags = TriggerFlags.PlayerBiped | TriggerFlags.PlayerAlt });
                    pads++;
                }
                else if (m.Kind == MapMarker.Tele && (to - at).Length > 2)
                {
                    ents.Add(new TeleporterEntityEditor { Id = (short)(ents.Count + 1), LayerMask = 0xFFFF, NodeName = ArenaModelWriter.RoomNode,
                        Position = at, Up = Vector3.UnitY, Facing = new Vector3(MathF.Sin(m.Yaw), 0, -MathF.Cos(m.Yaw)),
                        LoadIndex = 255, TargetIndex = 255, ArtifactId = 8, Active = true, Invisible = false, TargetRoom = "",
                        TargetPosition = to, TeleporterNodeName = ArenaModelWriter.RoomNode });
                    teles++;
                }
            }
            // E4 mode markers, laid out the way the vanilla arenas do them: each only on its mode's entity layers (Metadata's
            // mode layers), so a Battle game never sees them. Capture (layer 12): a team's octolith and its base at the same
            // spot (base volume: a cylinder of radius 1, height 1). Bounty (8-11): the octolith as team 0, the drop-off a team 1
            // base. Nodes (4-7): a node of radius 2.5, height 4 (vanilla 1.5 - 5). Defender (14): one ring of radius 4 (3.5 - 6).
            const ushort captureLayers = 1 << 12, bountyLayers = 0x0F00, nodeLayers = 0x00F0, defenderLayers = 1 << 14;
            int modeMarks = 0;
            foreach (MapMarker m in markers ?? Array.Empty<MapMarker>())
            {
                var at = new Vector3(m.X, m.Y, m.Z);
                void Octolith(ushort layers, byte team) => ents.Add(new OctolithFlagEntityEditor { Id = (short)(ents.Count + 1),
                    LayerMask = layers, NodeName = ArenaModelWriter.RoomNode, Position = at, Up = Vector3.UnitY, Facing = Vector3.UnitZ,
                    TeamId = team });
                void Base(ushort layers, uint team) => ents.Add(new FlagBaseEntityEditor { Id = (short)(ents.Count + 1),
                    LayerMask = layers, NodeName = ArenaModelWriter.RoomNode, Position = at, Up = Vector3.UnitY, Facing = Vector3.UnitZ,
                    TeamId = team, Volume = new CollisionVolume(Vector3.UnitY, Vector3.Zero, 1, 1) });
                void Node(ushort layers, float radius) => ents.Add(new NodeDefenseEntityEditor { Id = (short)(ents.Count + 1),
                    LayerMask = layers, NodeName = ArenaModelWriter.RoomNode, Position = at, Up = Vector3.UnitY, Facing = Vector3.UnitZ,
                    Volume = new CollisionVolume(Vector3.UnitY, Vector3.Zero, radius, 4) });
                switch (m.Kind)
                {
                case MapMarker.Flag when m.ItemType is 0 or 1:
                    Octolith(captureLayers, (byte)m.ItemType);
                    Base(captureLayers, (uint)m.ItemType);
                    break;
                case MapMarker.Octo: Octolith(bountyLayers, 0); break;
                case MapMarker.Drop: Base(bountyLayers, 1); break;
                case MapMarker.Node: Node(nodeLayers, NodeRadius); break;
                case MapMarker.Defend: Node(defenderLayers, DefendRadius); break;
                default: continue;
                }
                modeMarks++;
            }
            // placed lights: the campaign rooms' LIGHT SOURCE entities, a sphere of the light's radius that lights the hunters and
            // pickups inside it (light 1 from the light's side, in its colour; the room's own light 2 stays). The blocks already
            // carry the light, baked in. A spot's or sun light's light 1 comes along its aim; a sun light's sphere takes in the
            // whole map
            int lights = 0;
            foreach (MapMarker m in markers ?? Array.Empty<MapMarker>())
            {
                if (m.Kind != MapMarker.Light) continue;
                Vector3 c = Vector3.Clamp(MapLighting.ColorOf(m.ItemType) * MathF.Min(1, MapLighting.PowerOf(m)), Vector3.Zero, Vector3.One) * 255;
                int type = MapLighting.TypeOf(m);
                Vector3 shine = type == MapLighting.PointType ? new Vector3(0, -1, 0) : Vector3.Normalize(MapLighting.DirOf(m));
                float reach = type == MapLighting.SunType ? 4096 : MapLighting.RadiusOf(m);
                ents.Add(new LightSourceEntityEditor { Id = (short)(ents.Count + 1), LayerMask = 0xFFFF, NodeName = ArenaModelWriter.RoomNode,
                    Position = new Vector3(m.X, m.Y, m.Z), Up = Vector3.UnitY, Facing = Vector3.UnitZ,
                    Volume = new CollisionVolume(Vector3.Zero, reach), Light1Enabled = true,
                    Light1Color = new ColorRgb((byte)c.X, (byte)c.Y, (byte)c.Z), Light1Vector = shine,
                    Light2Enabled = false, Light2Color = new ColorRgb(0, 0, 0), Light2Vector = new Vector3(0, -1, 0) });
                lights++;
            }
            // Q3 kill zones: the vanilla death volumes (an AREA VOLUME sending Death to a hunter inside, biped or ball; the
            // damage is far past any health). Bots already keep out of them (PlayerAiEdgeJump) and the bots' map has no floor there
            List<(Vector3 Min, Vector3 Max)> kills = Boxes(MapMarker.VolKill);
            foreach ((Vector3 lo, Vector3 hi) in kills)
            {
                Vector3 size = hi - lo;
                ents.Add(new AreaVolumeEntityEditor { Id = (short)(ents.Count + 1), LayerMask = 0xFFFF, NodeName = ArenaModelWriter.RoomNode,
                    Position = lo, Up = Vector3.UnitY, Facing = Vector3.UnitZ,
                    Volume = new CollisionVolume(Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, Vector3.Zero, size.X, size.Y, size.Z),
                    Active = true, AlwaysActive = true, AllowMultiple = true, InsideMessage = Message.Death, InsideMsgParam1 = 999,
                    ParentId = -1, ChildId = -1, ExitMessage = Message.None, TriggerFlags = TriggerFlags.PlayerBiped | TriggerFlags.PlayerAlt });
            }
            int objects = AddObjects(ents, markers);
            if (volumes.Count > 0) Console.WriteLine($"Map maker: {volumes.Count} volumes: {kills.Count} kill zones, {Boxes(MapMarker.VolNoBots).Count} no-bot zones, "
                + $"{water.Count} water ({(waterMaterial >= 0 ? "surface drawn" : "no surface")}), {wallBoxes} invisible walls, {presetCount} face presets on {baked.PresetFaces} faces");
            if (markers != null) Console.WriteLine($"Map maker: {ents.Count(e => e is PlayerSpawnEntityEditor)} start points, {items} pickups, {pads} jump pads, {teles} teleporters, {modeMarks} mode markers, {lights} lights, {objects} objects");
            // each entity in the room part it stands in (a door, teleporter, light... drawn and updated with its room)
            if (partCount > 1)
            {
                foreach (EntityEditorBase e in ents)
                {
                    if (e.NodeName == ArenaModelWriter.RoomNode) e.NodeName = RoomParts.PartName(parts!.PartAt(e.Position));
                    if (e is TeleporterEntityEditor tp && tp.TeleporterNodeName == ArenaModelWriter.RoomNode)
                        tp.TeleporterNodeName = RoomParts.PartName(parts!.PartAt(tp.TargetPosition));
                }
            }
            File.WriteAllBytes(Path.Combine(folder, $"{archive}_Ent.bin"), Repack.PackEntities(ents));

            LastKillHeight = killHeight ?? AutoKillHeight(min.Y);
            Metadata.AddHostRoom(Room(archive, folder, min, max, nav, LastKillHeight, lighting, sky, title, elements));
            // map version 11: the map's MUSIC, an MPH arena's room music (MphRead's Music.MusicAs; 0 = none, silent as before)
            if (music > 0) MphRead.Music.MusicAs[RoomId] = music;
            else MphRead.Music.MusicAs.Remove(RoomId);
            Read.ClearCache();   // the room model is cached by room name
            return RoomName;
        }

        // the texture a water volume's surface uses (the library's Glass)
        public const int WaterTexture = 61;

        // a baked face's collision plane
        static Vector4 TriPlane(BlockMesher.Tri t) => new(t.Normal, Vector3.Dot(t.Normal, t.A));

        static bool IsWall(MapMarker v) => v.Kind == MapMarker.Volume && v.SX > 0 && v.SY > 0 && v.SZ > 0
            && v.ItemType is MapMarker.VolWallPlayers or MapMarker.VolWallShots or MapMarker.VolWall;

        // Q3 an invisible wall's collision: a box of 12 triangles facing out, never drawn. Players-only walls let shots through,
        // shots-only walls let hunters through (the vanilla flags)
        static IEnumerable<CollisionDataEditor> WallCollision(MapMarker v)
        {
            foreach ((Vector3 a, Vector3 b, Vector3 c, Vector3 n) in BoxTris(v.VolumeBox()))
            {
                var ed = new CollisionDataEditor { Plane = new Vector4(n, Vector3.Dot(n, a)), LayerMask = (ushort)(4 | PrimaryAxis(n)), Terrain = Terrain.Metal };
                if (v.ItemType == MapMarker.VolWallPlayers) ed.Beams = false;
                if (v.ItemType == MapMarker.VolWallShots) ed.Players = false;
                ed.Scan = false;
                ed.Points.Add(a); ed.Points.Add(b); ed.Points.Add(c);
                yield return ed;
            }
        }

        // Q9 an element's collision: its drawn triangles; a flat piece (a glass pane) is solid from both sides, so nobody
        // walks through a window from behind it
        static IEnumerable<CollisionDataEditor> ElementCollision(MapElements.Piece piece, MapMarker m)
        {
            bool flat = MathF.Min(piece.Size.X, MathF.Min(piece.Size.Y, piece.Size.Z)) < 0.05f;
            foreach ((Vector3 a0, Vector3 b0, Vector3 c0) in MapElements.Triangles(piece, m))
            {
                for (int back = 0; back < (flat ? 2 : 1); back++)
                {
                    (Vector3 a, Vector3 b, Vector3 c) = back == 0 ? (a0, b0, c0) : (a0, c0, b0);
                    Vector3 n = Vector3.Normalize(Vector3.Cross(b - a, c - a));
                    var ed = new CollisionDataEditor { Plane = new Vector4(n, Vector3.Dot(n, a)), LayerMask = (ushort)(4 | PrimaryAxis(n)), Terrain = Terrain.Metal };
                    ed.Points.Add(a); ed.Points.Add(b); ed.Points.Add(c);
                    yield return ed;
                }
            }
        }

        // the room's collision file size, counted with the packer's own lists (RepackCollision's MphCollisionLists): the faces
        // (the baked collision, or the triangles Bake collides: blocks, shapes, solid and collide-only mesh pieces) plus the
        // markers' invisible walls and elements, as CompileBaked adds them. The format holds 65,535 polygons, points and
        // planes; past any of them the match can't start
        public static MphCollisionLists CollisionSize(IEnumerable<CollisionDataEditor> faces, IReadOnlyList<MapMarker>? markers)
        {
            var lists = new MphCollisionLists();
            foreach (CollisionDataEditor f in faces) lists.Add(f);
            AddMarkerCollision(lists, markers);
            return lists;
        }

        public static MphCollisionLists CollisionSize(IEnumerable<BlockMesher.Tri> collided, IReadOnlyList<MapMarker>? markers)
        {
            var lists = new MphCollisionLists();
            var corners = new Vector3[3];
            foreach (BlockMesher.Tri t in collided)
            {
                corners[0] = t.A; corners[1] = t.B; corners[2] = t.C;
                lists.Add(corners, TriPlane(t));
            }
            AddMarkerCollision(lists, markers);
            return lists;
        }

        static void AddMarkerCollision(MphCollisionLists lists, IReadOnlyList<MapMarker>? markers)
        {
            foreach (MapMarker m in markers ?? Array.Empty<MapMarker>())
            {
                if (IsWall(m))
                {
                    foreach (CollisionDataEditor ed in WallCollision(m)) lists.Add(ed);
                }
                else if (m.Kind == MapMarker.Element && MapElements.Get(m) is { } piece)
                {
                    foreach (CollisionDataEditor ed in ElementCollision(piece, m)) lists.Add(ed);
                }
            }
        }

        // what's over the format's limit, or null when it fits
        public static string? CollisionTooBig(MphCollisionLists c)
        {
            if (!c.TooBig) return null;
            var over = new List<string>();
            if (c.Polygons > MphCollisionLists.Limit) over.Add($"{c.Polygons:N0} polygons");
            if (c.Points.Count > MphCollisionLists.Limit) over.Add($"{c.Points.Count:N0} points");
            if (c.Planes.Count > MphCollisionLists.Limit) over.Add($"{c.Planes.Count:N0} planes");
            return $"collision too big: {string.Join(", ", over)}; the room format holds at most {MphCollisionLists.Limit:N0} of each. "
                + "Take some blocks, elements or solid mesh triangles away (or make some imported pieces noclip)";
        }

        // a box's 12 triangles, each with its outward normal and wound to face it
        static IEnumerable<(Vector3, Vector3, Vector3, Vector3)> BoxTris((Vector3 Min, Vector3 Max) b)
        {
            Vector3 lo = b.Min, hi = b.Max;
            Vector3 P(int x, int y, int z) => new(x == 0 ? lo.X : hi.X, y == 0 ? lo.Y : hi.Y, z == 0 ? lo.Z : hi.Z);
            var quads = new (Vector3, Vector3, Vector3, Vector3, Vector3)[]
            {
                (P(0, 0, 0), P(0, 0, 1), P(0, 1, 1), P(0, 1, 0), -Vector3.UnitX),
                (P(1, 0, 0), P(1, 1, 0), P(1, 1, 1), P(1, 0, 1), Vector3.UnitX),
                (P(0, 0, 0), P(1, 0, 0), P(1, 0, 1), P(0, 0, 1), -Vector3.UnitY),
                (P(0, 1, 0), P(0, 1, 1), P(1, 1, 1), P(1, 1, 0), Vector3.UnitY),
                (P(0, 0, 0), P(0, 1, 0), P(1, 1, 0), P(1, 0, 0), -Vector3.UnitZ),
                (P(0, 0, 1), P(1, 0, 1), P(1, 1, 1), P(0, 1, 1), Vector3.UnitZ),
            };
            foreach ((Vector3 a, Vector3 bb, Vector3 c, Vector3 d, Vector3 n) in quads)
            {
                foreach ((Vector3 x, Vector3 y, Vector3 z) in new[] { (a, bb, c), (a, c, d) })
                {
                    yield return Vector3.Dot(Vector3.Cross(y - x, z - x), n) >= 0 ? (x, y, z, n) : (x, z, y, n);
                }
            }
        }

        // E3 perf test: the starter floor with a field of small pillars grown until the flat-colour (unmerged) triangle count
        // reaches the target, for measuring where a device starts to struggle. Returns the world and the real count.
        public static (BlockWorld World, int Tris) PerfWorld(int target)
        {
            static BlockWorld Field(int pillars)
            {
                BlockWorld w = BlockWorld.Starter();
                int cols = Math.Max(1, (int)Math.Ceiling(Math.Sqrt(pillars)));
                int spacing = Math.Max(2, 240 / cols);   // steps (0.25 units); the floor is 256 steps wide
                int size = Math.Max(1, Math.Min(4, spacing - 1));
                int placed = 0;
                for (int a = 0; a < cols && placed < pillars; a++)
                {
                    for (int b = 0; b < cols && placed < pillars; b++, placed++)
                        w.SetSolid(new Vector3i(130 + a * spacing, 128, 130 + b * spacing), size, true, merge: false);
                }
                w.MergeAll();
                return w;
            }
            // the count is not linear in the pillars (they split the floor cells), so bisect on it
            int lo = 0, hi = 16000;
            BlockWorld best = Field(0);
            int bestCount = BlockMesher.Build(best, null).Count;
            for (int i = 0; i < 12 && Math.Abs(bestCount - target) > target / 100; i++)
            {
                int mid = (lo + hi) / 2;
                BlockWorld w = Field(mid);
                int count = BlockMesher.Build(w, null).Count;
                if (Math.Abs(count - target) < Math.Abs(bestCount - target)) { best = w; bestCount = count; }
                if (count < target) lo = mid; else hi = mid;
            }
            return (best, bestCount);
        }

        // respawn time in 30 Hz frames: the most common SpawnInterval for each item across the vanilla multiplayer arenas
        // (mp*/ctf* _Ent.bin, read 10-30): weapons 5 s, big UA/missiles and small missiles 10 s, small health 15 s, big health
        // 20 s, small UA 30 s, double damage 2 min, cloak 3 min, Deathalt 5 min. No vanilla arena places medium health or the
        // Omega Cannon; those keep 15 s and 20 s
        // Q7 room objects: the campaign rooms' doors, force fields, platforms, triggers, artifacts and morph cameras, played in
        // the match through GameState's free room (they keep their room state there). Their entity ids are handed out first,
        // so a trigger's or an artifact's Link (the target's own Id in the map) becomes the target's entity id
        public static int AddObjects(List<EntityEditorBase> ents, IReadOnlyList<MapMarker>? markers)
        {
            List<MapMarker> objs = markers?.Where(m => m.Kind == MapMarker.Object && m.ItemType >= 0 && m.ItemType < MapMarker.ObjectTypes).ToList() ?? new();
            var ids = new Dictionary<int, short>();
            for (int i = 0; i < objs.Count; i++)
            {
                if (objs[i].Id > 0) ids.TryAdd(objs[i].Id, (short)(ents.Count + 1 + i));
            }
            // what "open / start" and "close / stop" are for the target: a door or a field unlocks (a field goes off) / locks;
            // a platform, a trigger or an artifact is woken (Activate) / switched off
            (Message Msg, int Param) Send(MapMarker? to, int msg) => to == null ? (Message.None, 0)
                : to.ItemType is MapMarker.ObjDoor or MapMarker.ObjField ? (msg == 0 ? Message.Unlock : Message.Lock, 0)
                : msg == 0 ? (Message.Activate, 0) : (Message.SetActive, 0);   // SetActive with 0 = off (an artifact sends no param)
            int count = 0;
            foreach (MapMarker m in objs)
            {
                short id = (short)(ents.Count + 1);
                var at = new Vector3(m.X, m.Y, m.Z);
                var facing = new Vector3(MathF.Sin(m.Yaw), 0, -MathF.Cos(m.Yaw));
                (Vector3 lo, Vector3 hi) = m.VolumeBox();
                Vector3 size = Vector3.ComponentMax(hi - lo, new Vector3(0.1f));
                var box = new CollisionVolume(Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ, Vector3.Zero, size.X, size.Y, size.Z);
                MapMarker? to = m.Link > 0 ? objs.FirstOrDefault(o => o.Id == m.Link && o != m) : null;
                (Message msg, int param) = Send(to, m.Msg);
                short toId = to != null && ids.TryGetValue(to.Id, out short t) ? t : (short)-1;
                EntityEditorBase e;
                switch (m.ItemType)
                {
                case MapMarker.ObjDoor:
                    int lk = Math.Clamp(m.Lock, 0, MapMarker.DoorLocks - 1);
                    e = new DoorEntityEditor
                    {
                        DoorNodeName = "", EntityFilename = "", RoomName = "", ConnectorId = 255, TargetLayerId = 255, Field42 = 255, Field43 = 255,
                        DoorType = (DoorType)Math.Clamp(m.Variant, 0, 3), Locked = lk != 0,
                        PaletteId = (uint)(lk == 0 ? 0 : lk <= 8 ? lk - 1 : lk == MapMarker.DoorLockBomb ? 8 : 9),
                    };
                    break;
                case MapMarker.ObjField:
                    int fl = Math.Clamp(m.Lock, 0, MapMarker.FieldLocks - 1);
                    float hw = MathF.Max(0.25f, m.SX / 2), hh = MathF.Max(0.25f, m.SY / 2);
                    e = new ForceFieldEntityEditor { ForceFieldType = (uint)(fl < 8 ? fl : 9), Width = hw, Height = hh, Active = !m.Off };
                    at.Y += hh;   // the field's middle
                    break;
                case MapMarker.ObjPlatform:
                    var end = new Vector3(m.TX, m.TY, m.TZ);
                    float speed = (m.Speed > 0 ? m.Speed : 4) / 30;   // MphRead moves ForwardSpeed / 2 a 60 Hz frame: units a second / 30
                    var plat = new PlatformEntityEditor
                    {
                        Active = !m.Off, ModelId = (uint)MapMarker.PlatformModels[Math.Clamp(m.Variant, 0, MapMarker.PlatformModels.Length - 1)],
                        ForwardSpeed = speed, BackwardSpeed = speed, Delay = (byte)Math.Clamp(MathF.Round((m.Wait > 0 ? m.Wait : 1) * 30), 0, 255),
                        PositionCount = (ushort)((end - at).Length > 0.1f ? 2 : 1), PositionOffset = Vector3.Zero, ReverseType = m.Once ? 2u : 0u,
                        MovementType = 0, NoPort = 1, PortalName = "", ForCutscene = false, ParentId = -1, Flags = PlatformFlags.Bit15,
                        Health = 100, Effectiveness = 1, ItemChance = 100, ItemType = ItemType.None, ContactDamage = 1,
                        BeamInterval = 10, BeamOnIntervals = 1, BeamSpawnDir = new Vector3(6, 0, 0), BeamSpawnPos = Vector3.Zero, BeamId = 0,
                        BeamHitMessage = Message.None, BeamHitMsgTarget = 0xFFFF, DeadMessage = Message.None, DeadMsgTarget = 0xFFFF,
                        PlayerColMessage = Message.None, PlayerColMsgTarget = 0xFFFF, ScanMessage = Message.None, ScanMsgTarget = -1,
                        LifetimeMessage1 = Message.None, LifetimeMessage2 = Message.None, LifetimeMessage3 = Message.None, LifetimeMessage4 = Message.None,
                        LifetimeMsg1Index = 255, LifetimeMsg2Index = 255, LifetimeMsg3Index = 255, LifetimeMsg4Index = 255,
                        LifetimeMsg1Target = -1, LifetimeMsg2Target = -1, LifetimeMsg3Target = -1, LifetimeMsg4Target = -1,
                        Unused1D0 = 0, Unused1D4 = UInt32.MaxValue,
                    };
                    for (int i = 0; i < 10; i++)
                    {
                        plat.Positions.Add(i == 0 ? at : i == 1 && plat.PositionCount == 2 ? end : Vector3.Zero);
                        plat.Rotations.Add(Vector4.UnitW);
                    }
                    e = plat;
                    break;
                case MapMarker.ObjTrigger:
                    e = new TriggerVolumeEntityEditor
                    {
                        Subtype = TriggerType.Volume, Volume = box, Active = !m.Off, AlwaysActive = false, DeactivateAfterUse = m.Once,
                        RepeatDelay = (ushort)Math.Clamp(MathF.Round(m.Wait * 30), 0, 9000), CheckDelay = 0, RequiredStateBit = 0, TriggerThreshold = 0,
                        TriggerFlags = m.Variant switch
                        {
                            1 => TriggerFlags.PlayerBiped | TriggerFlags.PlayerAlt | TriggerFlags.IncludeBots,
                            2 => (TriggerFlags)0xFF,   // any beam
                            _ => TriggerFlags.PlayerBiped | TriggerFlags.PlayerAlt,
                        },
                        ParentId = -1, ParentMessage = Message.None, ChildId = toId, ChildMessage = msg, ChildMsgParam1 = param, ChildMsgParam2 = 0,
                    };
                    at = lo;
                    break;
                case MapMarker.ObjArtifact:
                    e = new ArtifactEntityEditor
                    {
                        ModelId = (byte)Math.Clamp(m.Variant, 0, MapMarker.ArtifactModels - 1), ArtifactId = 0, Active = !m.Off, HasBase = m.Base,
                        Message1 = msg, Message1Target = msg == Message.None ? (short)-1 : toId,
                        Message2 = Message.None, Message2Target = -1, Message3 = Message.None, Message3Target = -1, LinkedEntityId = -1,
                    };
                    break;
                default:
                    e = new MorphCameraEntityEditor { Volume = box };
                    at = lo;
                    break;
                }
                e.Id = id;
                e.LayerMask = 0xFFFF;
                e.NodeName = ArenaModelWriter.RoomNode;
                e.Position = at;
                e.Up = Vector3.UnitY;
                e.Facing = facing;
                ents.Add(e);
                count++;
            }
            return count;
        }

        public static ushort RespawnFrames(ItemType item) => item switch
        {
            ItemType.VoltDriver or ItemType.Battlehammer or ItemType.Imperialist or ItemType.Judicator or ItemType.Magmaul
                or ItemType.ShockCoil or ItemType.AffinityWeapon or ItemType.PirateBlaster or ItemType.HyperBeam or ItemType.Paralyzer => 150,
            ItemType.UABig or ItemType.MissileBig or ItemType.MissileSmall => 300,
            ItemType.HealthBig or ItemType.OmegaCannon => 600,
            ItemType.UASmall => 900,
            ItemType.DoubleDamage => 3600,
            ItemType.Cloak => 5400,
            ItemType.Deathalt => 9000,
            _ => 450,
        };

        // E4 kill height: automatic = 5 units under the lowest triangle (where every build so far put it)
        public static float AutoKillHeight(float minY) => minY - 5;

        // a face's surface type (footsteps, beam splats, lava / acid): its own E4 / Q4 type, else its texture's, else metal
        public static Terrain FaceTerrain(BlockMesher.Tri t, TextureLibrary? textures)
        {
            int surfType = t.Surf & BlockWorld.SurfTypeMask;
            return surfType > 0 ? (Terrain)(surfType - 1) : textures?.Get(t.Tex)?.Terrain ?? Terrain.Metal;
        }
        // 9.3 T2 tiling: ArenaModelWriter.Texel keeps a corner's texel coordinate within +/-2048 after cancelling the
        // triangle's whole repeats, so a face that tiles a picture across more than 2047 texels (a big Blender floor with
        // its picture repeated 40 times) would smear at its far side. Such a face is cut along whole repeats into pieces
        // that each fit. Faces that already fit come through untouched (the same list when none needs it)
        public const int TexelRange = 2047;
        public static (int Before, int After) LastTileSplit;

        static (int W, int H) TexSize(in BlockMesher.Tri t, Baked baked, TextureLibrary? textures)
        {
            if (MapTexturePack.IsPacked(t.Tex))
            {
                int slot = t.Tex - MapTexturePack.Base;
                return slot < baked.PackSlotTexture.Count && baked.PackSlotTexture[slot] < baked.PackTextures.Count
                    ? (baked.PackTextures[baked.PackSlotTexture[slot]].Width, baked.PackTextures[baked.PackSlotTexture[slot]].Height) : (0, 0);
            }
            if (t.Tex == 0 || t.Tex == TextureLibrary.Plain) return (0, 0);
            TextureLibrary.Entry? e = textures?.Get(t.Tex);
            return e == null ? (0, 0) : (e.Width, e.Height);
        }

        public static List<BlockMesher.Tri> TileSplit(List<BlockMesher.Tri> tris, Func<BlockMesher.Tri, (int W, int H)> size)
        {
            List<BlockMesher.Tri>? output = null;
            for (int i = 0; i < tris.Count; i++)
            {
                BlockMesher.Tri t = tris[i];
                (int w, int h) = size(t);
                bool over = Over(t.UvA.X, t.UvB.X, t.UvC.X, w) || Over(t.UvA.Y, t.UvB.Y, t.UvC.Y, h);
                if (!over)
                {
                    output?.Add(t);
                    continue;
                }
                if (output == null)
                {
                    output = new List<BlockMesher.Tri>(tris.Count + 64);
                    for (int k = 0; k < i; k++) output.Add(tris[k]);
                }
                var poly = new List<(Vector3 P, Vector3 C, Vector2 U)> { (t.A, t.ColorA, t.UvA), (t.B, t.ColorB, t.UvB), (t.C, t.ColorC, t.UvC) };
                var pieces = new List<List<(Vector3, Vector3, Vector2)>> { poly };
                pieces = Cut(pieces, 0, w);
                pieces = Cut(pieces, 1, h);
                foreach (var pc in pieces)
                {
                    for (int k = 1; k + 1 < pc.Count; k++)
                    {
                        var (a, ca, ua) = pc[0];
                        var (b, cb, ub) = pc[k];
                        var (c, cc, uc) = pc[k + 1];
                        if (Vector3.Cross(b - a, c - a).LengthSquared < 1e-14f) continue;
                        output.Add(new BlockMesher.Tri(t, a, b, c, ua, ub, uc, ca, cb, cc));
                    }
                }
            }
            return output ?? tris;

            static bool Over(float a, float b, float c, int texels) =>
                texels > 0 && (MathF.Max(a, MathF.Max(b, c)) - MathF.Floor(MathF.Min(a, MathF.Min(b, c)))) * texels > TexelRange + 0.5f;

            // each polygon cut into slabs of whole repeats along u (axis 0) or v (1), each slab within the texel range
            static List<List<(Vector3 P, Vector3 C, Vector2 U)>> Cut(List<List<(Vector3 P, Vector3 C, Vector2 U)>> polys, int axis, int texels)
            {
                if (texels <= 0) return polys;
                int step = TexelRange / texels;   // whole repeats a slab may hold
                if (step < 1) return polys;
                var result = new List<List<(Vector3, Vector3, Vector2)>>();
                foreach (var poly in polys)
                {
                    float lo = poly.Min(v => v.U[axis]), hi = poly.Max(v => v.U[axis]);
                    if ((hi - MathF.Floor(lo)) * texels <= TexelRange + 0.5f) { result.Add(poly); continue; }
                    var rest = poly;
                    for (float line = MathF.Floor(lo) + step; line < hi && rest.Count >= 3; line += step)
                    {
                        var below = new List<(Vector3, Vector3, Vector2)>();
                        var above = new List<(Vector3, Vector3, Vector2)>();
                        for (int k = 0; k < rest.Count; k++)
                        {
                            var p = rest[k];
                            var q = rest[(k + 1) % rest.Count];
                            float dp = p.U[axis] - line, dq = q.U[axis] - line;
                            if (dp <= 0) below.Add(p);
                            if (dp >= 0) above.Add(p);
                            if ((dp < 0 && dq > 0) || (dp > 0 && dq < 0))
                            {
                                float f = dp / (dp - dq);
                                Vector2 u = p.U + (q.U - p.U) * f;
                                if (axis == 0) u.X = line; else u.Y = line;   // exactly on the line, so the next slab starts on a whole repeat
                                var x = (p.P + (q.P - p.P) * f, p.C + (q.C - p.C) * f, u);
                                below.Add(x);
                                above.Add(x);
                            }
                        }
                        if (below.Count >= 3) result.Add(below);
                        rest = above;
                    }
                    if (rest.Count >= 3) result.Add(rest);
                }
                return result;
            }
        }

        // 9.3 T1: a pack face's type is its library fallback's (the slot's texture, else by slope), as faces.bin draws it
        static Terrain FaceTerrain(BlockMesher.Tri t, TextureLibrary? textures, Baked baked)
        {
            if ((t.Surf & BlockWorld.SurfTypeMask) != 0 || !MapTexturePack.IsPacked(t.Tex)) return FaceTerrain(t, textures);
            int fallback = baked.PackSlots[t.Tex - MapTexturePack.Base].Fallback;
            return textures?.Get(fallback != 0 ? fallback : TextureLibrary.AutoFor(t.Normal))?.Terrain ?? Terrain.Metal;
        }
        public static float LastKillHeight { get; private set; }

        static RoomMetadata Room(string archive, string folder, Vector3 min, Vector3 max, bool nav, float killHeight, MapLighting? lighting, int sky, string? title,
            IReadOnlyList<(string Room, string? Node, IReadOnlyList<string> Skip, Matrix4 Transform)>? elements = null)
        {
            static int Fx(float v) => (int)MathF.Round(v * 4096);
            // the room's two lights (hunters, pickups, effects; 5-bit colours): light 1 the sun, light 2 the fill, scaled from the
            // map's lighting (the defaults give the old fixed pair)
            lighting ??= new MapLighting();
            static ColorRgb Five(Vector3 c) => new((byte)Math.Clamp(MathF.Round(c.X), 0, 31), (byte)Math.Clamp(MathF.Round(c.Y), 0, 31), (byte)Math.Clamp(MathF.Round(c.Z), 0, 31));
            ColorRgb sun = Five(new Vector3(31, 31, 29) * lighting.SunColor * (lighting.Sun / MapLighting.Suns[0].Value));
            ColorRgb fill = Five(new Vector3(12, 13, 15) * (lighting.Ambient / MapLighting.RoomLights[1].Value));
            float far = MathF.Max(350, (max - min).Length + 50);
            // map version 9: the sky (MapSkies), drawn by RoomEntity from the player's own copy of its room; the camera sees
            // far enough to show all of it
            MapSkies.Sky skyPick = MapSkies.Get(sky);
            Vector3 skyOffset = Vector3.Zero;
            if (MapSkies.TryBounds(skyPick, out Vector3 skyMin, out Vector3 skyMax))
            {
                skyOffset = MapSkies.Offset(skyMin, skyMax, min, max);
                far = MathF.Max(far, MapSkies.FarClip(skyMin, skyMax, min, max));
            }
            return new RoomMetadata(
                id: RoomId,
                name: RoomName,
                inGameName: string.IsNullOrWhiteSpace(title) ? InGameName : title.Trim().ToUpperInvariant(),
                archive: archive,
                modelPath: $"{archive}_Model.bin",
                animationPath: $"{archive}_Anim.bin",
                collisionPath: $"{archive}_Collision.bin",
                texturePath: null,
                entityPath: $"{archive}_Ent.bin",
                nodePath: nav ? $"{archive}_Node.bin" : null,
                roomNodeName: null,
                battleTimeLimit: 10 * 1800,
                timeLimit: 4 * 1800,
                pointLimit: 0,
                nodeLayer: 1,
                fogEnabled: false,
                clearFog: false,
                fogColor: new ColorRgb(0, 0, 0),
                fogSlope: 0,
                fogOffset: 0,
                light1Color: sun,
                light1Vector: lighting.SunDir,
                light2Color: fill,
                light2Vector: new Vector3(-0.3f, -1, -0.2f),
                farClip: Fx(far),
                killHeight: Fx(killHeight),
                size: RoomSize.Large,
                cameraMin: min - new Vector3(10),
                cameraMax: max + new Vector3(10),
                playerMin: new Vector3(-300),
                playerMax: new Vector3(300),
                multiplayer: true,
                hostFolder: folder)
            {
                HostSkyRoom = skyPick.Nodes.Length > 0 ? skyPick.Room : null,
                HostSkyNodes = skyPick.Nodes,
                HostSkyOffset = skyOffset,
                HostElements = elements is { Count: > 0 } ? elements : null,
            };
        }

        static int PrimaryAxis(Vector3 n)
        {
            float x = MathF.Abs(n.X), y = MathF.Abs(n.Y), z = MathF.Abs(n.Z);
            if (y > x && y >= z) return 1;
            if (z > x && z > y) return 2;
            return 0;
        }
    }
}
