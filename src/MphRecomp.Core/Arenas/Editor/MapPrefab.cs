using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenTK.Mathematics;

namespace MphRecomp.Arenas.Editor
{
    // Q8 (docs/MAP_EDITOR.md section 10b): a prefab is a saved copy, the same data as the editor's clipboard. A .shprefab is a
    // zip of prefab.json (its name, the grid it was copied on, its objects in clip cells from the clip's low corner) and
    // clip.bin (the blocks, BlockWorld.WriteClip). It pastes like a copy: turned, mirrored, stretched, bigger or smaller.
    // Kit() builds the ready pieces of the Hunters-size kit (section 4b) in code, so they need no files.
    public sealed class MapPrefab
    {
        public const string Extension = ".shprefab";
        public const int CurrentVersion = 1;

        public int Version { get; set; } = CurrentVersion;
        public int MapVersion { get; set; } = MapDocument.CurrentVersion;   // the map version its objects were written at
        public string Name { get; set; } = "";
        public int Grid { get; set; } = 4;                                  // grid steps per clip cell (4 = 1 unit)
        public List<PrefabMark> Marks { get; set; } = new();
        [JsonIgnore] public BlockWorld.Clip Clip { get; set; } = new();

        static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

        // throws InvalidDataException for a file that can't be read
        public static MapPrefab Load(string path)
        {
            using FileStream file = File.OpenRead(path);
            using var zip = new ZipArchive(file, ZipArchiveMode.Read);
            ZipArchiveEntry? meta = zip.GetEntry("prefab.json"), blocks = zip.GetEntry("clip.bin");
            if (meta == null || blocks == null) throw new InvalidDataException("not a SECOND HUNT prefab");
            MapPrefab p;
            using (Stream s = meta.Open())
            {
                p = JsonSerializer.Deserialize<MapPrefab>(s, Json) ?? throw new InvalidDataException("empty prefab.json");
            }
            if (p.Version > CurrentVersion || p.MapVersion > MapDocument.CurrentVersion) throw new InvalidDataException("made by a newer SECOND HUNT");
            using (Stream s = blocks.Open())
            {
                p.Clip = BlockWorld.ReadClip(s) ?? throw new InvalidDataException("unreadable clip.bin");
            }
            p.Grid = Math.Clamp(p.Grid, 1, 64);
            if (string.IsNullOrWhiteSpace(p.Name)) p.Name = Path.GetFileNameWithoutExtension(path);
            return p;
        }

        // written beside the target and moved over it, as maps are
        public void Save(string path)
        {
            Version = CurrentVersion;
            MapVersion = MapDocument.CurrentVersion;
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            string temp = path + ".tmp";
            using (FileStream file = File.Create(temp))
            using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
            {
                using (Stream s = zip.CreateEntry("prefab.json").Open()) JsonSerializer.Serialize(s, this, Json);
                using (Stream s = zip.CreateEntry("clip.bin").Open()) BlockWorld.WriteClip(s, Clip);
            }
            File.Move(temp, path, overwrite: true);
        }

        // a name as a file name: letters, digits, spaces, - and _ (the rest become _)
        public static string FileNameOf(string name)
        {
            var chars = name.Trim().ToCharArray();
            for (int i = 0; i < chars.Length; i++)
            {
                if (!char.IsLetterOrDigit(chars[i]) && chars[i] is not (' ' or '-' or '_')) chars[i] = '_';
            }
            string s = new string(chars).Trim();
            return (s.Length == 0 ? "prefab" : s.Length > 48 ? s[..48] : s) + Extension;
        }

        // ---- the Hunters-size kit (section 4b): 1-unit clip cells (grid 4), finer parts kept inside them, so they paste at
        // true size on the default 1-unit grid. A door wall's gap is 4.5 x 3.5 (6.5 for the boss door; the doors' port is
        // 4.2 x 3.4, 6.4 boss), its door standing in it; corridors are 4 wide and 4.5 high inside; the room shell's two
        // openings line up with a corridor's inside ----

        static List<MapPrefab>? _kit;

        public static IReadOnlyList<MapPrefab> Kit() => _kit ??= BuildKit();

        static List<MapPrefab> BuildKit()
        {
            var kit = new List<MapPrefab>();
            if (MapMarker.DoorsInEditor)   // doors are left out of the map maker for now (owner 2026-11-26)
            {
                kit.Add(DoorWall("Door wall: Alimbic door", 0, 6, 6, 4.5f, 3.5f));
                kit.Add(DoorWall("Door wall: morph ball door", 1, 6, 6, 1.5f, 2f));
                kit.Add(DoorWall("Door wall: boss door", 2, 8, 8, 4.5f, 6.5f));
                kit.Add(DoorWall("Door wall: thin door", 3, 6, 6, 4.5f, 3.5f));
            }
            kit.Add(Piece("Corridor (4 wide, 8 long)", new Vector3i(6, 6, 8), b =>
            {
                b.Box(0, 0, 0, 6, 1, 8);          // floor
                b.Box(0, 1, 0, 1, 5.5f, 8);       // walls
                b.Box(5, 1, 0, 6, 5.5f, 8);
                b.Box(0, 5.5f, 0, 6, 6, 8);       // ceiling
            }));
            kit.Add(Piece("Room shell (12 x 12, two openings)", new Vector3i(14, 6, 14), b =>
            {
                b.Box(0, 0, 0, 14, 1, 14);
                b.Box(0, 5.5f, 0, 14, 6, 14);
                b.Box(0, 1, 0, 1, 5.5f, 14);
                b.Box(13, 1, 0, 14, 5.5f, 14);
                b.Box(1, 1, 0, 5, 5.5f, 1);       // the near wall either side of its opening (x 5-9)
                b.Box(9, 1, 0, 13, 5.5f, 1);
                b.Box(1, 1, 13, 5, 5.5f, 14);     // the far wall the same
                b.Box(9, 1, 13, 13, 5.5f, 14);
            }));
            kit.Add(Piece("Ramp (rises 2 over 4)", new Vector3i(4, 2, 4), b =>
            {
                // two 27-degree ramp segments, the upper one on a block (Ramp: 1 cell up over 2)
                b.World.Ramp(b.At(1, 0, 0), 4, 2, 1, 2, 4, 0);
                b.Box(0, 0, 2, 4, 1, 4);
                b.World.Ramp(b.At(1, 1, 2), 4, 2, 1, 2, 4, 0);
            }));
            kit.Add(Piece("Steps (4 x 0.5 up)", new Vector3i(4, 2, 4), b =>
            {
                for (int i = 0; i < 4; i++) b.Box(0, 0, i, 4, 0.5f * (i + 1), i + 1);
            }));
            return kit;
        }

        // a wall `wide` x `tall` x 1 with a gap gapW x gapH from 1 unit up (centred across it), its door in the gap's bottom
        // middle half way through the wall, facing -z
        static MapPrefab DoorWall(string name, int doorType, int wide, int tall, float gapW, float gapH)
        {
            float g0 = (wide - gapW) / 2, g1 = g0 + gapW;
            MapPrefab p = Piece(name, new Vector3i(wide, tall, 1), b =>
            {
                b.Box(0, 0, 0, wide, 1, 1);
                b.Box(0, 1, 0, g0, 1 + gapH, 1);
                b.Box(g1, 1, 0, wide, 1 + gapH, 1);
                b.Box(0, 1 + gapH, 0, wide, tall, 1);
            });
            var at = new Vector3(wide / 2f, 1, 0.5f);
            var door = new MapMarker { Kind = MapMarker.Object, ItemType = MapMarker.ObjDoor, Variant = doorType, Id = 1 };
            p.Marks.Add(new PrefabMark { M = door, AX = at.X, AY = at.Y, AZ = at.Z, BX = at.X, BY = at.Y, BZ = at.Z });
            return p;
        }

        sealed class Builder
        {
            public readonly BlockWorld World = new();
            public static readonly Vector3i Base = new(BlockWorld.Size / 2, BlockWorld.Size / 4, BlockWorld.Size / 2);

            public Vector3i At(float x, float y, float z) => Base + new Vector3i((int)MathF.Round(x * 4), (int)MathF.Round(y * 4), (int)MathF.Round(z * 4));

            // solid from (x0, y0, z0) to (x1, y1, z1) in units (to the nearest grid step)
            public void Box(float x0, float y0, float z0, float x1, float y1, float z1)
            {
                Vector3i lo = At(x0, y0, z0), hi = At(x1, y1, z1) - Vector3i.One;
                if (hi.X >= lo.X && hi.Y >= lo.Y && hi.Z >= lo.Z) World.FillArea(lo, hi, 1, true);
            }
        }

        static MapPrefab Piece(string name, Vector3i dims, Action<Builder> build)
        {
            var b = new Builder();
            build(b);
            b.World.MergeAll();
            return new MapPrefab { Name = name, Grid = 4, Clip = b.World.Copy(Builder.Base, Builder.Base + (dims - Vector3i.One) * 4, 4) };
        }
    }

    // an object of a prefab: A = where it stands, B = its target, in clip cells from the clip's low corner
    public sealed class PrefabMark
    {
        public MapMarker M { get; set; } = new();
        public float AX { get; set; }
        public float AY { get; set; }
        public float AZ { get; set; }
        public float BX { get; set; }
        public float BY { get; set; }
        public float BZ { get; set; }
    }
}
