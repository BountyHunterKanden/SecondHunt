using System;
using System.IO;
using System.Linq;
using System.IO.Compression;
using System.Text.Json;

namespace MphRecomp.Arenas.Editor
{
    // MAP MAKER E1: the map document and its .shmap file (docs/MAP_EDITOR.md section 2). A .shmap is a zip package:
    //   map.json    the settings below (versioned: Version, upgraded in Upgrade() on load)
    //   blocks.bin  the block tree with its face textures (BlockWorld.Write)
    //   meshes.bin  the imported mesh pieces the mesh markers place (MeshImport.Write; version 19, only when there are some)
    // Later milestones add entries (meshes/, markers, volumes, thumb.png); readers ignore entries they don't know, and a
    // file from a newer build than this one is refused rather than half-read. E0's map.smm (just the block tree) still loads.
    public sealed class MapDocument
    {
        public const int CurrentVersion = 21;   // 2 (E2): blocks.bin may hold per-face tiling (kinds 6 / 7); 3 (E4): Markers; 4: pads + teleporters; 5: mode markers; 6: face surfaces (kinds 8 / 9) + KillHeight; 7: corners in 24ths (blocks.bin SMB3); 8: lighting (RoomLight ... SunDirection, light markers); 9: Sky; 10: light types (spot, sun); 11: map settings (Author, Modes, Music, Players); 12: volume markers (SX SY SZ); 13: face friction (blocks.bin kinds 10 / 11); 14: shape markers (Roll, Tex, Surf, Grip, Segments); 15: shape bends (Bend); 16: per-face texture nudge (blocks.bin kinds 12 / 13), decal markers, custom texture ids 160-254; 17: object markers (Id Link Lock Variant Speed Wait Once Off Base Msg); 18: element markers (Room, Part); 19: mesh markers (Part = an imported piece in meshes.bin); 20: room portal volumes (ItemType 10) + AutoPortals; 21 (E10a): the project file is .shproj (MapId MapVersion CreatorKey AllowRemix BasedOn)
        // E10a (section 9.1): the master the map maker edits is a .shproj project; PUBLISH writes the public copy, a .shmap
        // (MapPublish). Masters saved before version 21 were .shmap files and load once from there
        public const string Extension = ".shproj";
        public const string PublicExtension = ".shmap";

        public int Version { get; set; } = CurrentVersion;
        // brush tools B1 (owner 2026-11-26): the oldest map maker that can open this project without losing anything. The
        // map Version above stays shared with public copies (MapPublish.Read refuses a higher one), so a project-only
        // number guards editor-only data an older editor would drop on its next save (it ignores unknown fields): free
        // solids' faces. Written by Write (0 = any editor, left out), checked by Read (a project or a remix copy).
        // Builds made before this field existed don't read it.
        public const int EditorLevel = 2;   // 1: free solids (shape kind 4, MapMarker.Faces); 2: their faces' Tile / Uv (B4)
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public int NeedsEditor { get; set; }
        public string Name { get; set; } = "Untitled map";
        public float[] CameraPosition { get; set; } = { 0, 8, 20 };
        public float CameraYaw { get; set; }
        public float CameraPitch { get; set; } = -0.35f;
        public int GridIndex { get; set; } = 2;   // 1 unit: the Hunters survey (docs/MAP_EDITOR.md 5b)
        // E2: tiling per library texture, world units per repeat (only the ones changed from the default are stored)
        public System.Collections.Generic.Dictionary<int, float> TextureScale { get; set; } = new();
        // E2: lava textures burn like vanilla lava; off = they only look like lava
        public bool LavaDamage { get; set; } = true;
        // E8: doorways found in the blocks become room portals (the game draws only the rooms the camera can see into)
        public bool AutoPortals { get; set; } = true;
        // E4: placed start points and pickups
        public System.Collections.Generic.List<MapMarker> Markers { get; set; } = new();
        // E4: the height below which a hunter dies (a fall off the map); null = automatic, 5 units under the lowest block
        public float? KillHeight { get; set; }
        // map version 8: the map's light (MapLighting's preset lists): room light, sun strength, sun colour, sun direction
        public int RoomLight { get; set; } = 1;
        public int SunLight { get; set; }
        public int SunColor { get; set; }
        public int SunDirection { get; set; }
        // map version 9: the sky, an index into MapSkies.All (0 = NONE, the plain colour)
        public int Sky { get; set; }
        // map version 11 (Q2 MAP SETTINGS): who made it, the modes it is made for (GameMode names; null = automatic: Battle
        // and every mode its markers make ready), the music (an MPH arena's room id whose music it plays; 0 = none) and
        // how many hunters it is made for (Shift+F5 plays with that many minus you as bots)
        public string Author { get; set; } = "";
        public System.Collections.Generic.List<string>? Modes { get; set; }
        public int Music { get; set; }
        public int Players { get; set; } = 4;
        // map version 21 (E10a PUBLISH): the map's id (a Guid, made at the first publish), its public version (each
        // publish adds 1), the creator key that signs its public copies (ECDSA P-256, PKCS8 base64; only ever in the
        // project, never in a public copy), whether a public copy carries the project for remixing, and the maps a remix
        // came from ("<name> by <author> (<id> v<version>)", oldest first)
        public string? MapId { get; set; }
        public int MapVersion { get; set; }
        public string? CreatorKey { get; set; }
        public bool AllowRemix { get; set; }
        public System.Collections.Generic.List<string> BasedOn { get; set; } = new();
        // map maker survey batch 2: object layers, for the editor only (a hidden or locked layer still plays and publishes).
        // MapMarker.Layer indexes this list; null = every object on the one "Main" layer. Not a new map version: an older
        // build ignores the field and shows everything
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public System.Collections.Generic.List<MapLayer>? Layers { get; set; }
        // map maker survey batch 3: a record of each import (a Blender / Quake file or a game arena) for re-importing it with
        // the edits kept, and the maker's own credit lines for the public copy (the automatic ones come from Imports, the
        // game rooms used and BasedOn: MapPublish.CreditsFor). Not a new map version: older builds ignore both
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public System.Collections.Generic.List<MapImport>? Imports { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public System.Collections.Generic.List<string>? Credits { get; set; }
        // 9.2 licence safeguards (MapLicence; not a new map version: older builds ignore these): the maker's rights
        // statement (A) and remix statement (C) for the imports they cover, and on a remix the source map's credit and
        // licence lines (G: locked, the remixer can't remove them; CreditsFor / LicenceLines add them)
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public MapRights? Rights { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public System.Collections.Generic.List<string>? InheritedCredits { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public System.Collections.Generic.List<string>? InheritedLicence { get; set; }
        // the game elements converted to blocks (MapEditorScreen ConvertElement / ConvertInArea; owner 2026-11-28 [927d4f94]):
        // the game's own geometry is in the blocks now, so PUBLISH refuses the map (MapLicence.Refusal) while PLAY still works.
        // Rides undo with the import records (MapEditorScreen.Reimport.cs ImportsText). Not a new map version: older builds ignore it
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public System.Collections.Generic.List<string>? ConvertedElements { get; set; }

        [System.Text.Json.Serialization.JsonIgnore]
        public BlockWorld World { get; set; } = BlockWorld.Starter();

        static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

        // null when the file isn't there; throws InvalidDataException for a file that can't be read
        public static MapDocument? Load(string path)
        {
            if (!File.Exists(path)) return null;
            if (path.EndsWith(".smm", StringComparison.OrdinalIgnoreCase))
            {
                BlockWorld? old = BlockWorld.LoadLegacy(path);
                if (old == null) throw new InvalidDataException("not a map file");
                return new MapDocument { Name = Path.GetFileNameWithoutExtension(path), World = old };
            }
            using FileStream file = File.OpenRead(path);
            using var zip = new ZipArchive(file, ZipArchiveMode.Read);
            return Read(zip);
        }

        // the document in a zip, its entries under prefix (a public copy that allows remixing carries it under "master/")
        public static MapDocument Read(ZipArchive zip, string prefix = "")
        {
            ZipArchiveEntry? meta = zip.GetEntry(prefix + "map.json"), blocks = zip.GetEntry(prefix + "blocks.bin");
            if (meta == null || blocks == null) throw new InvalidDataException("not a SECOND HUNT map");
            MapDocument doc;
            using (Stream s = meta.Open())
            {
                doc = JsonSerializer.Deserialize<MapDocument>(s, Json) ?? throw new InvalidDataException("empty map.json");
            }
            if (doc.Version > CurrentVersion) throw new InvalidDataException($"made by a newer SECOND HUNT (map version {doc.Version})");
            if (doc.NeedsEditor > EditorLevel) throw new InvalidDataException($"made by a newer SECOND HUNT (map maker {doc.NeedsEditor})");
            using (Stream s = blocks.Open())
            {
                doc.World = BlockWorld.Read(s) ?? throw new InvalidDataException("unreadable blocks.bin");
            }
            if (zip.GetEntry(prefix + "meshes.bin") is { } meshes)
            {
                using Stream s = meshes.Open();
                MeshImport.Read(s);
            }
            doc.Upgrade();
            return doc;
        }

        // older documents are brought up to CurrentVersion here, one step per version
        void Upgrade()
        {
            // 1 -> 2: nothing to change (version 2 only added per-face tiling to blocks.bin)
            // 2 -> 3: nothing to change (version 3 only added Markers, empty in older maps)
            // 3 -> 4: nothing to change (version 4 only added the pad and teleporter markers and their TX TY TZ)
            // 4 -> 5: nothing to change (version 5 only added the mode markers)
            // 5 -> 6: nothing to change (version 6 only added face surfaces to blocks.bin and KillHeight, automatic when absent)
            // 6 -> 7: nothing to change here (BlockWorld.Read scales an SMB2 blocks.bin's eighths up to 24ths)
            // 7 -> 8: nothing to change (version 8 only added the lighting, the old fixed light when absent, and light markers)
            // 8 -> 9: nothing to change (version 9 only added Sky, NONE when absent)
            // 9 -> 10: nothing to change (version 10 only added light markers' LightType, Pitch, Cone and Power: a point light at full strength when absent)
            // 10 -> 11: nothing to change (version 11 only added Author, Modes, Music and Players: no author, automatic modes, no music, 4 hunters)
            // 11 -> 12: nothing to change (version 12 only added volume markers and their SX SY SZ)
            // 12 -> 13: nothing to change (version 13 only added face friction to blocks.bin, the surface's own when absent)
            // 13 -> 14: nothing to change (version 14 only added shape markers and their Roll, Tex, Surf, Grip, Segments)
            // 14 -> 15: nothing to change (version 15 only added shapes' Bend, straight when absent)
            // 15 -> 16: nothing to change (version 16 added blocks.bin kinds 12 / 13 (texture nudge), decal markers and the
            // custom texture ids 160-254)
            // 16 -> 17: nothing to change (version 17 only added object markers and their Id Link Lock Variant Speed Wait Once Off Base Msg)
            // 17 -> 18: nothing to change (version 18 only added element markers and their Room / Part)
            // 18 -> 19: nothing to change (version 19 only added mesh markers and meshes.bin)
            // 19 -> 20: nothing to change (version 20 only added room portal volumes and AutoPortals)
            // brush tools B1 (map version still 21): free solids (shape kind 4 + Faces) and NeedsEditor, see EditorLevel
            // 20 -> 21: nothing to change here (version 21 added the publish fields, unpublished when absent; the screen
            // saves an old .shmap master as .shproj)
            Version = CurrentVersion;
        }

        // written beside the target and moved over it, so a crash never leaves half a file
        public void Save(string path)
        {
            Version = CurrentVersion;
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string temp = path + ".tmp";
            using (FileStream file = File.Create(temp))
            using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
            {
                Write(zip);
            }
            File.Move(temp, path, overwrite: true);
        }

        public void Write(ZipArchive zip, string prefix = "")
        {
            Version = CurrentVersion;
            NeedsEditor = EditorNeeded(Markers);
            using (Stream s = zip.CreateEntry(prefix + "map.json").Open()) JsonSerializer.Serialize(s, this, Json);
            using (Stream s = zip.CreateEntry(prefix + "blocks.bin").Open()) World.Write(s);
            // only the pieces a mesh marker places (an import's unused pieces don't travel)
            var pieces = Markers.Where(m => m.Kind == MapMarker.Mesh).Select(m => MeshImport.Get(m)).OfType<MeshImport.Piece>().DistinctBy(p => p.Key).ToList();
            if (pieces.Count > 0)
            {
                using Stream s = zip.CreateEntry(prefix + "meshes.bin").Open();
                // 9.3 T2: the master a public copy carries for remixing holds no pictures (pixels travel in the pack only)
                MeshImport.Write(s, pieces, pixels: prefix != "master/");
            }
        }

        // the map maker level a project with these markers needs (EditorLevel)
        public static int EditorNeeded(System.Collections.Generic.IEnumerable<MapMarker> markers)
        {
            int need = 0;
            foreach (MapMarker m in markers)
            {
                if (!m.IsSolid) continue;
                need = 1;
                if (m.Faces != null && m.Faces.Any(f => f.Tile != 0 || f.Uv != 0)) return 2;
            }
            return need;
        }

        // a deep copy of the settings and markers (through map.json), sharing the block tree
        public MapDocument CloneSettings()
        {
            MapDocument copy = JsonSerializer.Deserialize<MapDocument>(JsonSerializer.Serialize(this, Json), Json)!;
            copy.World = World;
            return copy;
        }
    }

    // E4: a thing placed on the map. Kind "spawn" = a player start point, "item" = a pickup (Item = MphRead's ItemType
    // number), "pad" = a jump pad, "tele" = a one-way teleporter. X Y Z = the floor point it stands on (world units), Yaw =
    // the way a start point (or a teleporter's exit) faces (radians, like the editor camera's); TX TY TZ = where a pad lands
    // you / a teleporter puts you (the same as X Y Z until the maker picks the spot). Mode markers (version 5): "flag" = a
    // Capture team's octolith and base (ItemType = the team, 0 orange / 1 green), "octo" = the Bounty octolith's spawn,
    // "drop" = the Bounty drop-off, "node" = a Nodes node, "defend" = the Defender ring. Version 8: "light" = a placed light
    // (ItemType = its colour, MapLighting.Colors; Radius in world units, 0 = the default; X Y Z = the light itself, off the
    // face it was put on). Version 10: a light's LightType (MapLighting.Types: 0 point, 1 spot, 2 sun), the way a spot or sun
    // shines (Yaw like a start point's, Pitch up from level, radians), a spot's Cone (half angle, degrees, 0 = the default) and
    // Power (a strength multiplier, 0 = 1). Version 12: "volume" = a box (ItemType = its type, the Vol* numbers below; X Y Z
    // = the middle of its bottom, SX SY SZ = its size in world units). Version 14: "shape" = a solid shape (ItemType = its preset, the Shape* numbers
    // below; X Y Z = the middle of its bottom, SX SY SZ = its size, Yaw / Pitch / Roll = its turn about the bottom middle
    // (radians), Tex = its texture (0 = automatic), Surf / Grip = a face surface and friction like a block face's,
    // Segments = a cylinder's sides, an arch's pieces or the stairs' steps, 0 = the preset's default). Version 15: a shape's
    // Bend = its 8 box corners' offsets (x y z each, in its own unit box: corner k has X high when k & 1, Y when k & 2, Z when
    // k & 4), blended through the box (ShapeMesher.Bent); null = straight. Version 16: "decal" = a picture stuck on a face,
    // drawn only (DecalMesher; X Y Z = its middle on the face, Yaw / Pitch = the way it faces like a shape's turn of +Z, Roll =
    // its turn on the face, SX / SY = its width and height, Tex = its texture). Version 17: "object" = a room object, ItemType
    // = its type (ObjectNames): a door (X Y Z its bottom middle, Yaw its facing, Variant its type, Lock its lock), a force
    // field (bottom middle, Yaw, SX / SY its width and height, Lock its beam lock), a platform (X Y Z its start, TX TY TZ its
    // end, Speed units a second, Wait seconds at each end, Variant its model, Once = one way a start), a trigger (a box like a
    // volume, Variant what sets it off, Link the object it sends to, Msg open / close, Once = one use, Wait seconds before it
    // can go again), an artifact (X Y Z its spot, Variant its model, Base its stand, Link / Msg sent when it's picked up) or a
    // morph camera (a box). Id = its own number, the one Link names (each object's is unique in the map; 0 = none); Off = it
    // starts switched off (a trigger or an artifact switches it on). Version 18: "element" = a piece of a vanilla room drawn
    // and solid in the map (Q9, MapElements): Room = the room's name (MphRead's RoomMetadata), Part = one of its model's
    // nodes (null = the whole room), X Y Z = where its bottom middle stands, Yaw its turn (radians). The map holds only this
    // reference: the pieces are read from the player's own imported game, never stored in the .shmap.
    // survey batch 2: an editor layer of objects. Hidden: not drawn, aimed at or picked in the editor; Locked: drawn, but
    // not picked, moved or deleted (area copies and deletes leave it too). Both are editor-only
    public sealed class MapLayer
    {
        public string Name { get; set; } = "";
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public bool Hidden { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public bool Locked { get; set; }
    }

    // survey batch 3: one import, for re-importing it (MapEditorScreen.Reimport). Group = its mesh markers' Room ("castle.glb #2")
    // or "arena:<room>" for a game arena; File = the import folder's file (or the room's name); Credit = the file's own
    // credit text (glTF copyright, Collada author, Quake message); X Y Z Yaw Scale = where its start points, pickups and
    // lights were placed from (the pieces carry their own); Placed = each thing's key (MeshImport.ThingKeys) -> the thing as
    // placed (Fingerprint), so a re-import can tell a thing the maker changed (kept) from one left as it came (updated) and
    // one the maker deleted (left deleted)
    public sealed class MapImport
    {
        public string Group { get; set; } = "";
        public string File { get; set; } = "";
        public string Kind { get; set; } = "mesh";   // "mesh" or "arena"
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public string? Credit { get; set; }
        // 9.2 B: some of its geometry was converted to blocks (ConvertMesh / ConvertInArea): the map still holds imported
        // geometry after its pieces are deleted, so it is still credited and still needs the rights statement
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public bool Converted { get; set; }
        // 9.2 F: its source / licence line (a same-name .txt beside the file at import, or typed; MapLicence.Clean'd)
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? Licence { get; set; }
        // 9.2 H: a Quake map's worldspawn title (message), for the id-level check at publish
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? Title { get; set; }
        public float X { get; set; }
        public float Y { get; set; }
        public float Z { get; set; }
        public float Yaw { get; set; }
        public float Scale { get; set; } = 1;
        public System.Collections.Generic.Dictionary<string, string> Placed { get; set; } = new();

        // a thing's settings as text, leaving out what the editor renumbers or files (its object id, layer and tag);
        // spots and turns to 0.001 (a turn as 0..2pi), so float noise from placing it again doesn't read as an edit
        public static string Fingerprint(MapMarker m)
        {
            MapMarker c = m.Clone();
            (c.Id, c.Link, c.Layer, c.Src) = (0, 0, 0, null);
            static float R(float v) => MathF.Round(v, 3) + 0f;
            static float Turn(float v)
            {
                float t = R((v % MathF.Tau + MathF.Tau) % MathF.Tau);
                return t >= R(MathF.Tau) ? 0 : t;
            }
            (c.X, c.Y, c.Z, c.TX, c.TY, c.TZ) = (R(c.X), R(c.Y), R(c.Z), R(c.TX), R(c.TY), R(c.TZ));
            (c.Yaw, c.Pitch, c.Roll, c.Radius, c.Cone, c.Power) = (Turn(c.Yaw), R(c.Pitch), R(c.Roll), R(c.Radius), R(c.Cone), R(c.Power));
            (c.SX, c.SY, c.SZ, c.Speed, c.Wait) = (R(c.SX), R(c.SY), R(c.SZ), R(c.Speed), R(c.Wait));
            return JsonSerializer.Serialize(c);
        }
    }

    // brush tools B1: one face of a free solid. P = three points on its plane (x y z each, world units in the solid's own
    // frame: before its Yaw / Pitch / Roll turn, from its X Y Z), wound so (P1 - P0) x (P2 - P0) points out of the solid,
    // like a Quake .map face. Points (not a normal and a distance) so grid corners stay exact and B2's corner drags write
    // moved corners back with no format change. Tex 0 = the solid's own Tex; Surf / Grip null = the solid's.
    public sealed class SolidFace
    {
        public float[] P { get; set; } = new float[9];
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public int Tex { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public int? Surf { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public int? Grip { get; set; }
        // B4 (owner GO 2026-11-28): a face carved out of blocks keeps the block face's tiling and nudge, drawn the block way
        // (BlockMesher.Uv). Tile = the block face's Tile (0 = the texture's own); Uv = BlockMesher.Nudge's packing (U shift
        // | V shift << 8 | quarter turns << 16, 0 = none). Written only when set; a face that uses them needs EditorLevel 2.
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public int Tile { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public int Uv { get; set; }

        public SolidFace Clone() => new() { P = (float[])P.Clone(), Tex = Tex, Surf = Surf, Grip = Grip, Tile = Tile, Uv = Uv };

        // the paint (not the plane) of another face
        public void PaintFrom(SolidFace f) => (Tex, Surf, Grip, Tile, Uv) = (f.Tex, f.Surf, f.Grip, f.Tile, f.Uv);
    }

    public sealed class MapMarker
    {
        public const string Spawn = "spawn", Item = "item", Pad = "pad", Tele = "tele";
        public const string Flag = "flag", Octo = "octo", Drop = "drop", Node = "node", Defend = "defend", Light = "light", Volume = "volume";
        public const string Shape = "shape", Decal = "decal", Object = "object", Element = "element", Mesh = "mesh";

        // object types (Q7): the room objects of the campaign rooms, played in a match (GameState.FreeRoomId)
        public const int ObjDoor = 0, ObjField = 1, ObjPlatform = 2, ObjTrigger = 3, ObjArtifact = 4, ObjMorphCam = 5, ObjectTypes = 6;
        public static readonly string[] ObjectNames = { "Door", "Force field", "Platform", "Trigger", "Artifact", "Morph camera" };
        // the room objects the map maker offers. Doors are left out for now (owner 2026-11-26: "i didnt want doors in
        // multiplayer maps right now. that would be for adventure"): a map that already has one still loads and plays it
        public const bool DoorsInEditor = false;
        public static readonly int[] EditorObjectTypes = Enumerable.Range(0, ObjectTypes).Where(t => t != ObjDoor || DoorsInEditor).ToArray();
        // doors: MphRead's Metadata.Doors (the type); a lock is a beam's colour (palette = the beam), a bomb lock or sealed
        public static readonly string[] DoorTypeNames = { "Alimbic door", "Morph ball door", "Boss door", "Thin door" };
        public static readonly string[] BeamNames = { "Power Beam", "Volt Driver", "Missile", "Battlehammer", "Imperialist", "Judicator", "Magmaul", "Shock Coil" };
        public const int DoorLockBomb = 9, DoorLockSealed = 10, DoorLocks = 11;
        public static string DoorLockName(int lk) => lk <= 0 ? "None (any shot)" : lk <= 8 ? BeamNames[lk - 1] : lk == DoorLockBomb ? "Bomb" : "Sealed (sent Open)";
        // force fields: 0-7 the beam that breaks its lock, 8 = sealed (no lock: only a trigger or an artifact turns it off)
        public const int FieldLocks = 9;
        public static string FieldLockName(int lk) => lk >= 0 && lk < 8 ? BeamNames[lk] : "Sealed (sent Open)";
        // platforms: the curated moving-platform models (MphRead Metadata's platform list)
        public static readonly int[] PlatformModels = { 0, 3, 6, 9, 14, 17, 18, 19, 24, 29, 30, 31, 32 };
        public static readonly string[] PlatformModelNames = { "Platform", "Elevator", "Pillar", "Piston", "Lift (Arcterra)", "Cylinder base",
            "Pad (Arcterra)", "Pad 2 (Arcterra)", "Landing pad (Alinos)", "Plate (Celestial)", "Elevator (Celestial)", "Platform (Vesper)", "Crate" };
        // triggers: what sets one off, and what a trigger / artifact sends to its linked object
        public static readonly string[] TriggerByNames = { "Walking in", "Walking in (bots too)", "A shot" };
        public static readonly string[] MsgNames = { "Open / start", "Close / stop" };
        // artifacts: Artifact 1-8 (MphRead's Artifact0N models) or an octolith
        public const int ArtifactModels = 9;
        public static string ArtifactName(int v) => v >= 8 ? "Octolith" : $"Artifact {v + 1}";

        // volume types (Q3): a kill zone, a zone bots never walk into, water (swim + tint), invisible walls (stopping
        // players only, shots only, or both), and presets for every block face inside the box (hologram barrier: nothing
        // stops, shoot-through: shots pass, reflect: beams bounce off, no-scan: the scan visor sees nothing there)
        public const int VolKill = 0, VolNoBots = 1, VolWater = 2, VolWallPlayers = 3, VolWallShots = 4, VolWall = 5;
        public const int VolHologram = 6, VolShootThrough = 7, VolReflect = 8, VolNoScan = 9, VolPortal = 10, VolTypes = 11;
        public static readonly string[] VolumeNames =
        {
            "Kill zone", "No bots", "Water", "Wall: players", "Wall: shots", "Wall: both",
            "Faces: hologram", "Faces: shoot-through", "Faces: reflect", "Faces: no-scan", "Room portal",
        };

        // shape presets (Q5): a wedge (a ramp block), a cylinder (a pillar), an arch (a curved doorway), stairs
        // brush tools B1: kind 4 = a free solid (Faces, SolidMesher), placed with Y like the presets but never reached from
        // a preset by the panel's Shape row (ShapePresets = the presets the row steps through)
        public const int ShapeWedge = 0, ShapeCylinder = 1, ShapeArch = 2, ShapeStairs = 3, ShapeSolid = 4, ShapeTypes = 5, ShapePresets = 4;
        public static readonly string[] ShapeNames = { "Wedge", "Cylinder", "Arch", "Stairs", "Free solid" };
        public static readonly int[] ShapeSegments = { 1, 12, 8, 4, 1 };   // the default Segments per preset
        public const int SegmentsMax = 32;

        public string Kind { get; set; } = Spawn;
        public int ItemType { get; set; }
        public float X { get; set; }
        public float Y { get; set; }
        public float Z { get; set; }
        public float Yaw { get; set; }
        public float TX { get; set; }
        public float TY { get; set; }
        public float TZ { get; set; }
        public float Radius { get; set; }
        public int LightType { get; set; }
        public float Pitch { get; set; }
        public float Cone { get; set; }
        public float Power { get; set; }
        public float SX { get; set; }
        public float SY { get; set; }
        public float SZ { get; set; }
        public float Roll { get; set; }
        public int Tex { get; set; }
        public int Surf { get; set; }
        public int Grip { get; set; }
        public int Segments { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public float[]? Bend { get; set; }
        // brush tools B1: a free solid's faces (Kind shape, ItemType ShapeSolid; SolidFace, SolidMesher); null otherwise
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public System.Collections.Generic.List<SolidFace>? Faces { get; set; }
        [System.Text.Json.Serialization.JsonIgnore]
        public bool IsSolid => Kind == Shape && ItemType == ShapeSolid && Faces != null;
        // version 17 (objects; written only when set)
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public int Id { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public int Link { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public int Lock { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public int Variant { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public float Speed { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public float Wait { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public bool Once { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public bool Off { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public bool Base { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public int Msg { get; set; }
        // version 18 (elements)
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? Room { get; set; }
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? Part { get; set; }
        // survey batch 2: the editor layer it is on (MapDocument.Layers; 0 = Main)
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
        public int Layer { get; set; }
        // survey batch 3: the import it came from and its key there ("<group>|<key>", MapImport), for re-importing; editor-only
        [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
        public string? Src { get; set; }

        // an object kept as a box (a trigger or a morph camera: the volume's X Y Z bottom middle + SX SY SZ)
        public bool IsBoxObject => Kind == Object && ItemType is ObjTrigger or ObjMorphCam;
        // an object a trigger or an artifact can send to
        public bool IsLinkTarget => Kind == Object && ItemType is ObjDoor or ObjField or ObjPlatform or ObjTrigger or ObjArtifact;
        public bool SendsLink => Kind == Object && ItemType is ObjTrigger or ObjArtifact;

        // a shape's sides / pieces / steps
        public int ShapeSegmentCount() => Math.Clamp(Segments > 0 ? Segments : ShapeSegments[Math.Clamp(ItemType, 0, ShapeTypes - 1)], ItemType == ShapeCylinder ? 3 : 1, SegmentsMax);

        // a volume's box (world units)
        public (OpenTK.Mathematics.Vector3 Min, OpenTK.Mathematics.Vector3 Max) VolumeBox() => (new(X - SX / 2, Y, Z - SZ / 2), new(X + SX / 2, Y + SY, Z + SZ / 2));

        public MapMarker Clone()
        {
            var m = (MapMarker)MemberwiseClone();
            m.Bend = (float[]?)Bend?.Clone();
            m.Faces = Faces?.Select(f => f.Clone()).ToList();
            return m;
        }
    }
}
