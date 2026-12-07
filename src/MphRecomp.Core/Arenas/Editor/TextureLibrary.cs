using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MphRead;
using MphRead.Formats;

namespace MphRecomp.Arenas.Editor
{
    // MAP MAKER E1 (docs/MAP_EDITOR.md section 4): the block textures, picked from the textures the player's own import
    // holds (the multiplayer rooms' models). Nothing ships: each entry names a room and a texture/palette pair, and the
    // pixels are read at run time. The editor draws the RGBA pixels; the compiler copies the DS texture and palette into
    // the map's room model. A map stores only the ids below, so the list only ever grows.
    public sealed class TextureLibrary
    {
        public const int AutoFloor = 2, AutoWall = 7, AutoCeiling = 1;
        // no texture: E0's flat checker (BlockMesher.Shade). No entry has this id, so the editor and the compiled arena
        // draw the face's flat colour; a new map's floor and the default paint use it.
        public const int Plain = 255;
        public const float TexelsPerUnit = 16;   // 128 texels cover 8 world units (the default tiling)

        // the browse groups (E2, owner 10-25: "categorized textures, including glass"); the editor steps through them in order
        // Q6: Decals (stickers from the import: stripes, grates, signs). Custom PNG textures were pulled (owner 11-16: "no more
        // custom textures until i say so")
        public enum Category { Floors, Walls, Metal, Rock, Trim, Glow, Liquids, Ice, Glass, Decals }

        // tiling sizes the editor steps through: world units one picture repeat covers across
        public static readonly float[] ScaleSteps = { 0.5f, 1, 2, 3, 4, 6, 8, 12, 16, 24, 32 };

        public sealed class Entry
        {
            public int Id { get; init; }
            public string Name { get; init; } = "";
            public Category Category { get; init; }
            // the surface type collision gets (footsteps, beam splats; Lava burns when the map's lava damage is on)
            public Terrain Terrain { get; init; } = Terrain.Metal;
            // material alpha 0-31 (31 = solid); glass uses less
            public int Alpha { get; init; } = 31;
            public string Room { get; init; } = "";
            public int TextureId { get; init; }
            public int PaletteId { get; init; }
            // the picture slides this many whole texture widths / heights per loop (240 animation steps, 8 s)
            public int ScrollS { get; init; }
            public int ScrollT { get; init; }
            public int Width { get; set; }
            public int Height { get; set; }
            public byte[] Rgba { get; set; } = Array.Empty<byte>();
            public Texture Texture { get; set; }
            public IReadOnlyList<TextureData> Data { get; set; } = Array.Empty<TextureData>();
            public IReadOnlyList<PaletteData>? Palette { get; set; }

            public bool Scrolls => ScrollS != 0 || ScrollT != 0;
            // the texels carry alpha (A3I5/A5I3 or a transparent palette colour)
            public bool Translucent { get; set; }
            // drawn blended, after the solid faces
            public bool Blended => Alpha < 31 || Category == Category.Glass;

            // world units one repeat covers across (u); down (v) keeps the picture's shape. The map can change it.
            public float Scale { get; set; }
            public float DefaultScale => Width / TexelsPerUnit;
            public float ScaleV => Scale * Height / Width;
        }

        record Def(int Id, string Name, Category Cat, string Room, int Tex, int Pal,
            int Ss = 0, int St = 0, Terrain Terrain = Terrain.Metal, int Alpha = 31);

        const string Core = "MP7 PROCESSOR CORE", Sluice = "MP5 FUEL SLUICE", HighX = "MP4 HIGHGROUND - EXPANDED",
            Overload = "MP10 OVERLOAD", Sic = "MP12 SIC TRANSIT", Accel = "MP13 ACCELERATOR", Break = "MP11 BREAKTHROUGH",
            Fire = "MP8 FIRE CONTROL", Outer = "MP14 OUTER REACH", Proving = "MP3 PROVING GROUND", Cryo = "MP9 CRYOCHASM";

        // ids are stored in maps: never reorder or remove, only append
        static readonly Def[] Defaults =
        {
            new(1, "Floor plate", Category.Floors, Core, 5, 5),
            new(2, "Floor tile", Category.Floors, Core, 9, 9),
            new(3, "Grating", Category.Floors, Core, 15, 15),
            new(4, "Rock", Category.Rock, Core, 3, 3, Terrain: Terrain.Rock),
            new(5, "Rust plate", Category.Metal, Core, 6, 6),
            new(6, "Trim stripe", Category.Trim, Core, 25, 25),
            new(7, "Wall panel", Category.Walls, "MP1 SANCTORUS", 26, 26),
            new(8, "Lava", Category.Liquids, Core, 4, 4, Ss: 1, Terrain: Terrain.Lava),
            new(9, "Gold water", Category.Liquids, Proving, 5, 5, St: 1),
            new(10, "Ice", Category.Ice, Cryo, 5, 5, Terrain: Terrain.Ice),
            new(11, "Snow", Category.Ice, Cryo, 12, 12, Terrain: Terrain.Snow),
            new(12, "Glow strip", Category.Glow, Proving, 14, 15),
            new(13, "Amber glow", Category.Glow, Proving, 21, 21),
            new(14, "Sand stone", Category.Rock, Proving, 19, 19, Terrain: Terrain.Sand),
            // E2 (10-30): the categorized set
            new(15, "Floor pattern", Category.Floors, Core, 14, 14),
            new(16, "Long stripe floor", Category.Floors, Core, 25, 25),
            new(17, "Alimbic floor", Category.Floors, Overload, 15, 15),
            new(18, "Metal floor", Category.Floors, Sic, 6, 6),
            new(19, "Stone floor", Category.Floors, HighX, 0, 0, Terrain: Terrain.Rock),
            new(20, "Orange band wall", Category.Walls, Core, 23, 23),
            new(21, "Orange streak wall", Category.Walls, Core, 12, 12),
            new(22, "Teethed wall", Category.Walls, Core, 18, 18),
            new(23, "Clamp wall", Category.Walls, Core, 13, 13),
            new(24, "Blue wall", Category.Walls, Sluice, 23, 23),
            new(25, "Metroid wall", Category.Walls, Sluice, 9, 9),
            new(26, "Dark panel", Category.Walls, Sluice, 16, 16),
            new(27, "Alimbic wall", Category.Walls, Overload, 0, 0),
            new(28, "Ruin wall", Category.Walls, Sic, 24, 24),
            new(29, "Tan wall", Category.Walls, Sic, 23, 23),
            new(30, "Column wall", Category.Walls, Break, 4, 4),
            new(31, "Dark wall", Category.Walls, Sluice, 10, 10),
            new(32, "White blocks", Category.Walls, Overload, 22, 22),
            new(33, "Orange line wall", Category.Walls, Sluice, 26, 26),
            new(34, "Blue panel wall", Category.Walls, Sluice, 6, 6),
            new(35, "Metal", Category.Metal, Accel, 0, 0),
            new(36, "Small metal", Category.Metal, Core, 24, 24),
            new(37, "Split panel", Category.Metal, Sluice, 4, 4),
            new(38, "Blue tube", Category.Metal, Sluice, 7, 7),
            new(39, "Hull metal", Category.Metal, Outer, 1, 1),
            new(40, "Lava streak rock", Category.Rock, Core, 1, 1, Terrain: Terrain.Rock),
            new(41, "Dark lava rock", Category.Rock, Core, 2, 2, Terrain: Terrain.Rock),
            new(42, "Bridge rock", Category.Rock, HighX, 5, 5, Terrain: Terrain.Rock),
            new(43, "Rock gradient", Category.Rock, Accel, 3, 3, Terrain: Terrain.Rock),
            new(44, "Sand", Category.Rock, HighX, 14, 14, Terrain: Terrain.Sand),
            new(45, "Sand to grass", Category.Rock, HighX, 20, 20, Terrain: Terrain.Sand),
            new(46, "Grating trim", Category.Trim, Core, 7, 7),
            new(47, "Stone trim", Category.Trim, HighX, 13, 13),
            new(48, "Glyph trim", Category.Trim, Sic, 7, 7),
            new(49, "Ruin trim", Category.Trim, Sic, 25, 25),
            new(50, "Skinny trim", Category.Trim, Accel, 13, 13),
            new(51, "Green tube", Category.Glow, Overload, 5, 5),
            new(52, "Electric", Category.Glow, Overload, 6, 6),
            new(53, "Lava (deep)", Category.Liquids, Core, 19, 19, Ss: 1, Terrain: Terrain.Lava),
            new(54, "Lava flow", Category.Liquids, HighX, 1, 1, St: 1, Terrain: Terrain.Lava),
            new(55, "Ice block", Category.Ice, Sic, 10, 10, Terrain: Terrain.Ice),
            new(56, "Ice stones", Category.Ice, Sic, 11, 13, Terrain: Terrain.Ice),
            new(57, "Solid ice", Category.Ice, Break, 10, 10, Terrain: Terrain.Ice),
            new(58, "Crystal ice", Category.Ice, Accel, 5, 5, Terrain: Terrain.Ice),
            new(59, "Snow drift", Category.Ice, Sluice, 19, 19, Terrain: Terrain.Snow),
            new(60, "Snow column", Category.Ice, Sic, 28, 28, Terrain: Terrain.Snow),
            new(61, "Glass", Category.Glass, Fire, 14, 14, Alpha: 16),
            new(62, "Tinted glass", Category.Glass, Accel, 18, 18, Alpha: 20),
            new(63, "Ice glass", Category.Glass, Sluice, 24, 24, Terrain: Terrain.Ice, Alpha: 14),
            new(64, "Energy shield", Category.Glass, Fire, 24, 24),
            new(65, "Ice sheet", Category.Glass, Outer, 10, 10, Terrain: Terrain.Ice),
            // Q6 decals: see-through or small pictures from the arenas, stuck on faces with the decal tool (' key)
            new(66, "Hazard chevrons", Category.Decals, Core, 11, 10),
            new(67, "Chevron panel", Category.Decals, Core, 10, 11),
            new(68, "Twin lamps", Category.Decals, Core, 16, 16),
            new(69, "Orange lamps", Category.Decals, Core, 17, 17),
            new(70, "Alimbic sign", Category.Decals, HighX, 9, 9),
            new(71, "Light ring", Category.Decals, Overload, 19, 19),
            new(72, "Light strip", Category.Decals, Overload, 18, 17),
            new(73, "Blue lamps", Category.Decals, Fire, 8, 7),
            new(74, "Light dashes", Category.Decals, Proving, 15, 14),
            new(75, "Glow pads", Category.Decals, Proving, 1, 0),
            new(76, "Heat vents", Category.Decals, Sic, 18, 19),
            new(77, "Dark panel", Category.Decals, Overload, 12, 11),
            new(78, "Hex grate", Category.Decals, Core, 15, 15),
        };

        public IReadOnlyList<Entry> Entries { get; }
        // the browse order: by category, then id
        public IReadOnlyList<Entry> Browse { get; }
        readonly Dictionary<int, int> _index = new();

        TextureLibrary(IReadOnlyList<Entry> entries)
        {
            Entries = entries;
            Browse = entries.OrderBy(e => e.Category).ThenBy(e => e.Id).ToList();
            for (int i = 0; i < entries.Count; i++) _index[entries[i].Id] = i;
        }

        public Entry? Get(int id) => _index.TryGetValue(id, out int i) ? Entries[i] : null;

        // the entry's place in Entries (the compiled model's material), -1 for none
        public int IndexOf(int id) => _index.TryGetValue(id, out int i) ? i : -1;

        // the next texture in browse order (step +-1), or with category the first texture of the next/previous category
        public int Step(int id, int step, bool category)
        {
            int i = 0;
            for (int k = 0; k < Browse.Count; k++)
            {
                if (Browse[k].Id == id) { i = k; break; }
            }
            if (!category) return Browse[((i + step) % Browse.Count + Browse.Count) % Browse.Count].Id;
            int cats = Enum.GetValues<Category>().Length;
            Category cat = Browse[i].Category;
            for (int k = 1; k <= cats; k++)
            {
                var next = (Category)((((int)cat + step * k) % cats + cats) % cats);
                Entry? first = Browse.FirstOrDefault(e => e.Category == next);
                if (first != null) return first.Id;
            }
            return id;
        }

        public void ResetScales()
        {
            foreach (Entry e in Entries) e.Scale = e.DefaultScale;
        }

        // one ScaleSteps step bigger (+1) or smaller (-1) from the current scale
        public static float StepScale(float scale, int step)
        {
            int below = -1;
            for (int k = 0; k < ScaleSteps.Length; k++)
            {
                if (ScaleSteps[k] <= scale + 0.001f) below = k;
            }
            bool exact = below >= 0 && MathF.Abs(ScaleSteps[below] - scale) < 0.001f;
            int i = step > 0 ? below + 1 : exact ? below - 1 : below;
            return ScaleSteps[Math.Clamp(i, 0, ScaleSteps.Length - 1)];
        }

        // null when the import has no multiplayer rooms (the editor then draws the flat colours). custom: the folder of the
        // maker's own PNGs (Q6), or null for none
        public static TextureLibrary? Load()
        {
            var entries = new List<Entry>();
            var models = new Dictionary<string, Model>();
            foreach (Def d in Defaults)
            {
                (int id, string name, string room, int tex, int pal, int ss, int st) = (d.Id, d.Name, d.Room, d.Tex, d.Pal, d.Ss, d.St);
                try
                {
                    if (!models.TryGetValue(room, out Model? model))
                    {
                        model = Read.GetRoomModelInstance(room).Model;
                        models[room] = model;
                    }
                    Recolor recolor = model.Recolors[0];
                    Texture t = recolor.Textures[tex];
                    IReadOnlyList<ColorRgba> px = model.GetPixels(tex, pal, 0);
                    var rgba = new byte[px.Count * 4];
                    bool translucent = false;
                    for (int i = 0; i < px.Count; i++)
                    {
                        rgba[i * 4] = px[i].Red; rgba[i * 4 + 1] = px[i].Green; rgba[i * 4 + 2] = px[i].Blue; rgba[i * 4 + 3] = px[i].Alpha;
                        if (px[i].Alpha < 255) translucent = true;
                    }
                    entries.Add(new Entry
                    {
                        Id = id, Name = name, Room = room, TextureId = tex, PaletteId = pal, ScrollS = ss, ScrollT = st,
                        Category = d.Cat, Terrain = d.Terrain, Alpha = d.Alpha, Scale = t.Width / TexelsPerUnit,
                        Width = t.Width, Height = t.Height, Rgba = rgba, Texture = t,
                        Data = recolor.TextureData[tex],
                        Palette = pal >= 0 ? recolor.PaletteData[pal] : null,
                        Translucent = translucent
                    });
                }
                catch (Exception e)
                {
                    Console.WriteLine($"Map maker textures: {room} texture {tex}: {e.Message}");
                    return null;
                }
            }
            return new TextureLibrary(entries);
        }

        // Q6 dev aid: every texture / palette pair a room's materials use, as PNGs (for picking decals); -mmscript texdump=
        public static int DumpRoom(string room, string folder)
        {
            Directory.CreateDirectory(folder);
            Model model = Read.GetRoomModelInstance(room).Model;
            int n = 0;
            foreach ((int tex, int pal) in model.Materials.Where(m => m.TextureId >= 0).Select(m => (m.TextureId, m.PaletteId)).Distinct())
            {
                Texture t = model.Recolors[0].Textures[tex];
                IReadOnlyList<ColorRgba> px = model.GetPixels(tex, pal, 0);
                var rgba = new byte[px.Count * 4];
                bool alpha = false;
                for (int i = 0; i < px.Count; i++)
                {
                    rgba[i * 4] = px[i].Red; rgba[i * 4 + 1] = px[i].Green; rgba[i * 4 + 2] = px[i].Blue; rgba[i * 4 + 3] = px[i].Alpha;
                    alpha |= px[i].Alpha < 255;
                }
                MphRecomp.Import.PngOut.Write(Path.Combine(folder, $"{tex}_{pal}_{t.Width}x{t.Height}{(alpha ? "_a" : "")}.png"), rgba, t.Width, t.Height);
                n++;
            }
            return n;
        }

        // the auto texture of a face with this normal
        public static int AutoFor(OpenTK.Mathematics.Vector3 n) => n.Y > 0.7f ? AutoFloor : n.Y < -0.7f ? AutoCeiling : AutoWall;

        // the checker's picture: block faces with no texture draw it (BlockMesher.Add), the compiled map carries it as its
        // own material (MapCompiler.CheckerMaterial), and the editor's swatches show it; not in Entries
        public static readonly Entry PlainEntry = MakePlain();

        static Entry MakePlain()
        {
            const int size = 16;
            var rgba = new byte[size * size * 4];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float v = ((x / 8 + y / 8) & 1) == 0 ? 1f : 0.86f;   // BlockMesher's floor tint and checker step
                    int i = (y * size + x) * 4;
                    rgba[i] = (byte)(0.62f * v * 255);
                    rgba[i + 1] = (byte)(0.66f * v * 255);
                    rgba[i + 2] = (byte)(0.70f * v * 255);
                    rgba[i + 3] = 255;
                }
            }
            return new Entry { Id = Plain, Name = "Checker", Width = size, Height = size, Rgba = rgba, Scale = 8 };
        }
    }
}
