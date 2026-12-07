using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using MphRead.Formats.Collision;
using MphRecomp.Online;
using MphRead.Utility;
using OpenTK.Mathematics;

namespace MphRecomp.Arenas.Editor
{
    // E10a PUBLISH (docs/MAP_EDITOR.md 9.1): the project (.shproj, the blocks the map maker edits) -> the public copy
    // (.shmap), the map as it plays: the baked faces after MapOptimizer, the collision, and the settings and markers the
    // match needs. A public copy is a zip:
    //   public.json     Info below (format, map id and version, creator, counts, bounds, the settings without the key)
    //   faces.bin       "SHF1", count, per triangle: texture library id, 3 x (position, colour, uv)
    //   collision.bin   "SHC1", count, per polygon: flags, layer mask, wall, plane, point count, points
    //   master/...      the project's own entries, only when ALLOW REMIX is on (map.json without the creator key)
    //   signature.json  the creator's public key and an ECDSA P-256 signature over every other entry's name and SHA-256
    // It carries no game data: textures are library ids (the player's own ROM fills them in), element markers name
    // vanilla rooms the player's game loads. Shape, decal and mesh markers are left out: they are in the baked faces.
    public static class MapPublish
    {
        public const int Format = 1;
        public const string Kind = "map";

        public sealed class Info
        {
            public int Format { get; set; } = MapPublish.Format;
            public string Kind { get; set; } = MapPublish.Kind;
            public string MapId { get; set; } = "";
            public int MapVersion { get; set; }
            public string Creator { get; set; } = "";       // the creator key's fingerprint (KeyId)
            public bool AllowRemix { get; set; }
            public List<string> BasedOn { get; set; } = new();
            // survey batch 3: who and what the map credits (CreditsFor): the maker's own lines, then the imported files,
            // the game rooms it uses and the maps it was remixed from
            public List<string> Credits { get; set; } = new();
            // 9.2 (MapLicence; only on a map with imports, so a map without them is written as before): the rights
            // statement the maker made (A) with their source / permission line, the remix statement (C, with ALLOW REMIX),
            // and the licence lines (F, H; a remix's inherited ones too, G). The creator signature covers them
            [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
            public string? Rights { get; set; }
            [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
            public string? RightsSource { get; set; }
            [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
            public string? RemixRights { get; set; }
            [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
            public List<string>? Licence { get; set; }
            // 9.3 T1: the texture pack's SHA-256 (lowercase hex; the file <hash>.shpack beside this copy), only on a map with
            // one, so a map without imported pictures is written as before. Older builds ignore it and draw faces.bin
            [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
            public string? Pack { get; set; }
            // 9.3 T2: imported pictures that are the game's own textures, as "room|texture|palette" of the player's import
            // (no pixels: each device draws its own copy); packfaces.bin's slot Texture -(1 + i) names entry i. Only on a
            // map with such pictures
            [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
            public List<string>? GameTextures { get; set; }
            public string Published { get; set; } = "";     // UTC, ISO 8601
            public float[] Min { get; set; } = new float[3];
            public float[] Max { get; set; } = new float[3];
            public List<float[]> MeshWater { get; set; } = new();   // min xyz, max xyz
            public int Faces { get; set; }
            public int LavaFaces { get; set; }
            public int PresetFaces { get; set; }
            public int DrawnTriangles { get; set; }
            public int CollisionPolygons { get; set; }
            public MapDocument Settings { get; set; } = new();
        }

        sealed class Signature
        {
            public string Key { get; set; } = "";         // SubjectPublicKeyInfo, base64
            public string Value { get; set; } = "";       // over Message(entries)
            public List<string> Entries { get; set; } = new();
        }

        public sealed class Result
        {
            public string Path = "";
            public long Bytes;
            public string? PackPath;      // 9.3 T1: the texture pack written beside it (null: none)
            public long PackBytes;
            public MapOptimizer.Report Report = new();
            public double Seconds;
        }

        public sealed class Loaded
        {
            public Info Info = new();
            public MapCompiler.Baked Baked = new();
            public string Creator = "";     // the verified signer's fingerprint
            public bool HasProject;
            public string Path = "";        // where it was read from (its texture pack sits beside it)
            public byte[]? PackFaces;       // 9.3 T1: packfaces.bin, read at Compile (only when the pack is here)
        }

        static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

        // the map's id and creator key, made at its first publish (a project keeps them, so a republish is the same map)
        public static void EnsureIdentity(MapDocument doc)
        {
            doc.MapId ??= Guid.NewGuid().ToString("N");
            if (string.IsNullOrEmpty(doc.CreatorKey))
            {
                using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
                doc.CreatorKey = Convert.ToBase64String(key.ExportPkcs8PrivateKey());
            }
        }

        // a public key's short id: the first 16 hex digits of its SHA-256
        public static string KeyId(byte[] spki) => MapCopyCheck.KeyId(spki);

        public static string SafeName(string name)
        {
            var sb = new StringBuilder();
            foreach (char c in name.Trim()) sb.Append(char.IsLetterOrDigit(c) || c is '-' or '_' ? c : c == ' ' ? '-' : '_');
            string s = sb.ToString().Trim('-', '_');
            return s.Length == 0 ? "map" : s.Length > 48 ? s[..48] : s;
        }

        // survey batch 3: the map's credits, as the public copy carries them: the maker's own lines first, then one line per
        // imported file still in the map ("Imported: castle.glb (c) 2026 Jane"), the game rooms its elements and arena base
        // come from (read from each player's own game, never shipped), and the maps it remixes
        public static List<string> CreditsFor(MapDocument doc)
        {
            var list = new List<string>();
            foreach (string own in doc.Credits ?? new List<string>())
            {
                if (own.Trim().Length > 0) list.Add(own.Trim());
            }
            // 9.2 G: a remix's lines from the map it came from, locked (the remixer's "remove" only takes their own)
            foreach (string kept in doc.InheritedCredits ?? new List<string>())
            {
                if (kept.Trim().Length > 0 && !list.Contains(kept.Trim())) list.Add(kept.Trim());
            }
            // 9.2 B: every import still in the map, shown, hidden or converted to blocks (MapLicence.ImportGroups)
            var groups = new HashSet<string>(MapLicence.ImportGroups(doc));
            foreach (MapImport imp in doc.Imports ?? new List<MapImport>())
            {
                if (imp.Kind != "mesh" || !groups.Contains(imp.Group)) continue;
                string credit = MapLicence.Clean(imp.Credit, MapLicence.CreditMax);
                string line = $"Imported: {imp.File}" + (credit.Length == 0 ? "" : $" ({credit})");
                if (!list.Contains(line)) list.Add(line);
            }
            // imports placed before records were kept: the file name from the group ("castle.glb #2")
            foreach (string g in groups.OrderBy(g => g, StringComparer.Ordinal))
            {
                if (doc.Imports?.Any(i => i.Group == g) == true) continue;
                int hash = g.LastIndexOf(" #", StringComparison.Ordinal);
                string line = $"Imported: {(hash > 0 ? g[..hash] : g)}";
                if (!list.Contains(line)) list.Add(line);
            }
            List<string> rooms = doc.Markers.Where(m => m.Kind == MapMarker.Element && m.Room != null).Select(m => MapElements.RoomLabel(m.Room!))
                .Distinct().OrderBy(r => r, StringComparer.OrdinalIgnoreCase).ToList();
            if (rooms.Count > 0) list.Add($"Game rooms from Metroid Prime Hunters (each player's own copy): {string.Join(", ", rooms)}");
            foreach (string b in doc.BasedOn)
            {
                if (!list.Contains($"Remix of {b}")) list.Add($"Remix of {b}");
            }
            return list;
        }

        // bakes and optimizes doc (MapVersion already set by the caller), writes folder/<name>.shmap; throws on failure
        public static Result Publish(MapDocument doc, TextureLibrary? textures, string folder)
        {
            if (!doc.Markers.Any(m => m.Kind == MapMarker.Spawn)) throw new InvalidOperationException("the map needs a start point (P places one)");
            // 9.2 A / C / H: the rights statement, the remix statement and id's own levels, before anything is baked
            if (MapLicence.Refusal(doc) is string licence) throw new MapGuard.Refused(licence);
            EnsureIdentity(doc);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            MapCompiler.Baked baked = MapCompiler.Bake(doc.World, textures, doc.Markers, MapLighting.From(doc), doc.LavaDamage);
            // 9.3 T1: the texture pack's caps, before the slow passes
            byte[]? pack = null;
            // 9.3 T2: a picture that is one of the game's textures never goes into the pack: it is named (GameTextures) and
            // each device takes it from its own import. slotTexture: each slot's pack index, or -(1 + its game entry)
            var gameRefs = new List<string>();
            var slotTexture = new List<int>(baked.PackSlotTexture);
            if (baked.PackTextures.Count > 0)
            {
                if (baked.PackTextures.Count > MapTexturePack.MaxTextures)
                    throw new MapGuard.Refused($"the imported pieces use {baked.PackTextures.Count} pictures: a map holds at most {MapTexturePack.MaxTextures} (join some materials in Blender)");
                var own = new List<MapTexturePack.PackTexture>();
                var remap = new Dictionary<int, int>();
                for (int s = 0; s < baked.PackSlots.Count; s++)
                {
                    int t = baked.PackSlotTexture[s];
                    if (!remap.TryGetValue(t, out int to))
                    {
                        string image = baked.PackSlots[s].Image;
                        if (image.StartsWith(MeshImport.GamePrefix, StringComparison.Ordinal))
                        {
                            gameRefs.Add(image[MeshImport.GamePrefix.Length..]);
                            to = -gameRefs.Count;
                        }
                        else
                        {
                            to = own.Count;
                            own.Add(baked.PackTextures[t]);
                        }
                        remap[t] = to;
                    }
                    slotTexture[s] = to;
                }
                if (own.Count > 0)
                {
                    pack = MapTexturePack.Write(own);
                    if (pack.Length > MapTexturePack.MaxBytes)
                        throw new MapGuard.Refused($"the imported pictures make a {pack.Length / 1024} KB pack: at most {MapTexturePack.MaxBytes / 1024} KB (use fewer or smaller pictures)");
                }
            }
            string guard = doc.Markers.Any(m => m.Kind == MapMarker.Mesh) ? MapGuard.Check(doc.Markers) : "no imported meshes";
            MapOptimizer.Report report = MapOptimizer.Optimize(baked, textures, MapOptimizer.Context.From(doc.Markers));
            report.Guard = guard;
            // the room format's collision limit (polygons, points, planes), on the faces the public copy plays from: past it the
            // match would refuse to start on everyone's device
            if (MapCompiler.CollisionTooBig(MapCompiler.CollisionSize(baked.Collision, doc.Markers)) is string tooBig) throw new MapGuard.Refused(tooBig);
            using var key = ECDsa.Create();
            key.ImportPkcs8PrivateKey(Convert.FromBase64String(doc.CreatorKey!), out _);
            byte[] spki = key.ExportSubjectPublicKeyInfo();
            MapDocument settings = doc.CloneSettings();
            settings.CreatorKey = null;
            settings.Markers = settings.Markers.Where(m => m.Kind is not (MapMarker.Shape or MapMarker.Decal or MapMarker.Mesh)).ToList();
            // the import records and tags are the editor's (file names stay on the maker's device; the credits say what's needed)
            settings.Imports = null;
            settings.ConvertedElements = null;   // (refused above while set; the editor's own record)
            settings.NeedsEditor = 0;
            (settings.Rights, settings.InheritedCredits, settings.InheritedLicence) = (null, null, null);   // (in Info's own fields below)   // solids are in the baked faces; the public copy needs no particular map maker
            foreach (MapMarker m in settings.Markers) m.Src = null;
            var info = new Info
            {
                MapId = doc.MapId!, MapVersion = doc.MapVersion, Creator = KeyId(spki), AllowRemix = doc.AllowRemix, BasedOn = doc.BasedOn.ToList(),
                Credits = CreditsFor(doc),
                Published = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", System.Globalization.CultureInfo.InvariantCulture),
                Min = new[] { baked.Min.X, baked.Min.Y, baked.Min.Z }, Max = new[] { baked.Max.X, baked.Max.Y, baked.Max.Z },
                MeshWater = baked.MeshWater.Select(w => new[] { w.Min.X, w.Min.Y, w.Min.Z, w.Max.X, w.Max.Y, w.Max.Z }).ToList(),
                Faces = baked.Faces, LavaFaces = baked.LavaFaces, PresetFaces = baked.PresetFaces,
                DrawnTriangles = baked.Drawn.Count, CollisionPolygons = baked.Collision.Count, Settings = settings,
            };
            if (MapLicence.HasImports(doc))
            {
                info.Rights = MapLicence.Statement;
                info.RightsSource = MapLicence.Clean(doc.Rights?.Source, MapLicence.LineMax);
                info.RemixRights = doc.AllowRemix ? MapLicence.RemixStatement : null;
            }
            if (MapLicence.LicenceLines(doc) is { Count: > 0 } lines) info.Licence = lines;
            // 9.3 T1: packed faces go into faces.bin as their library fallback (older builds and devices without the pack draw
            // that) and into packfaces.bin with their own UVs
            List<BlockMesher.Tri> drawn = baked.Drawn;
            byte[]? packFaces = null;
            if (baked.PackTextures.Count > 0)
            {
                if (pack != null) info.Pack = MapTexturePack.Hash(pack);
                if (gameRefs.Count > 0) info.GameTextures = gameRefs;
                (drawn, MapTexturePack.Faces pf) = SplitPacked(baked, slotTexture, textures);
                packFaces = MapTexturePack.WriteFaces(pf);
            }
            var entries = new List<(string Name, byte[] Data)>
            {
                ("public.json", JsonSerializer.SerializeToUtf8Bytes(info, Json)),
                ("faces.bin", WriteFaces(drawn)),
                ("collision.bin", WriteCollision(baked.Collision, baked.Wall)),
            };
            if (packFaces != null) entries.Add(("packfaces.bin", packFaces));
            if (doc.AllowRemix)
            {
                // the project, without its key: a remix is a new map with its own
                MapDocument master = doc.CloneSettings();
                master.CreatorKey = null;
                master.Rights = null;   // (a remixer makes their own statements)
                using var ms = new MemoryStream();
                using (var z = new ZipArchive(ms, ZipArchiveMode.Create, leaveOpen: true)) master.Write(z, "master/");
                ms.Position = 0;
                using var read = new ZipArchive(ms, ZipArchiveMode.Read);
                foreach (ZipArchiveEntry e in read.Entries)
                {
                    using Stream s = e.Open();
                    using var copy = new MemoryStream();
                    s.CopyTo(copy);
                    entries.Add((e.FullName, copy.ToArray()));
                }
            }
            var sig = new Signature { Key = Convert.ToBase64String(spki), Entries = entries.Select(e => e.Name).ToList() };
            sig.Value = Convert.ToBase64String(key.SignData(Message(entries), HashAlgorithmName.SHA256));
            Directory.CreateDirectory(folder);
            string path = Path.Combine(folder, SafeName(doc.Name) + MapDocument.PublicExtension), temp = path + ".tmp";
            using (FileStream file = File.Create(temp))
            using (var zip = new ZipArchive(file, ZipArchiveMode.Create))
            {
                foreach ((string name, byte[] data) in entries)
                {
                    using Stream s = zip.CreateEntry(name).Open();
                    s.Write(data);
                }
                using (Stream s = zip.CreateEntry("signature.json").Open()) JsonSerializer.Serialize(s, sig, Json);
            }
            // the pack first: a copy naming a pack that isn't there yet only draws its library textures
            string? packPath = null;
            if (pack != null)
            {
                packPath = Path.Combine(folder, MapTexturePack.FileName(info.Pack!));
                if (!File.Exists(packPath) || new FileInfo(packPath).Length != pack.Length)
                {
                    File.WriteAllBytes(packPath + ".tmp", pack);
                    File.Move(packPath + ".tmp", packPath, overwrite: true);
                }
            }
            File.Move(temp, path, overwrite: true);
            MapShare.Remember(path);   // (the lobby list's summary of the copy, worked out now rather than at the next start)
            return new Result { Path = path, Bytes = new FileInfo(path).Length, Report = report, Seconds = clock.Elapsed.TotalSeconds,
                PackPath = packPath, PackBytes = pack?.Length ?? 0 };
        }

        // 9.3 T1: the drawn faces with each packed one swapped for its library fallback (the slot's texture, or by slope; UVs
        // planar from the world as MeshMesher gives them), and the packed ones' slots and own UVs
        static (List<BlockMesher.Tri> Drawn, MapTexturePack.Faces Faces) SplitPacked(MapCompiler.Baked baked, List<int> slotTexture, TextureLibrary? textures)
        {
            var faces = new MapTexturePack.Faces();
            for (int s = 0; s < baked.PackSlots.Count; s++) faces.Slots.Add((slotTexture[s], baked.PackSlots[s].Fallback));
            var drawn = new List<BlockMesher.Tri>(baked.Drawn.Count);
            for (int i = 0; i < baked.Drawn.Count; i++)
            {
                BlockMesher.Tri t = baked.Drawn[i];
                if (!MapTexturePack.IsPacked(t.Tex)) { drawn.Add(t); continue; }
                int slot = t.Tex - MapTexturePack.Base;
                faces.Tris.Add((i, slot, t.UvA, t.UvB, t.UvC));
                drawn.Add(Fallback(t, baked.PackSlots[slot].Fallback, textures));
            }
            return (drawn, faces);
        }

        static BlockMesher.Tri Fallback(in BlockMesher.Tri t, int fallback, TextureLibrary? textures)
        {
            TextureLibrary.Entry? e = textures?.Get(fallback != 0 ? fallback : TextureLibrary.AutoFor(t.Normal));
            var rule = new BlockMesher.Tri(t.A, t.B, t.C, t.Normal, t.Color, t.Min, t.Size, t.Axis, t.Side, e?.Id ?? 0, default, default, default, t.Surf, t.Grip);
            return e == null
                ? new BlockMesher.Tri(rule, t.A, t.B, t.C, default, default, default, t.ColorA, t.ColorB, t.ColorC)
                : new BlockMesher.Tri(rule, t.A, t.B, t.C, BlockMesher.Uv(t.A, t.Axis, e), BlockMesher.Uv(t.B, t.Axis, e), BlockMesher.Uv(t.C, t.Axis, e),
                    t.ColorA, t.ColorB, t.ColorC);
        }

        // 9.3 T1: a loaded copy's packed faces drawn with its pack when the pack is beside it (checked against the hash the
        // signed public.json names); otherwise they stay the library fallback faces.bin holds. The note says which
        public static string ApplyPack(Loaded map)
        {
            List<string>? game = map.Info.GameTextures;
            if ((map.Info.Pack == null && game == null) || map.PackFaces == null) return "no texture pack";
            string? hash = map.Info.Pack;
            if (hash != null && (hash.Length != 64 || !hash.All(Uri.IsHexDigit))) return "a bad texture pack name";
            if (map.Baked.PackTextures.Count > 0) return "texture pack already in";
            string note = "no texture pack";
            List<MapTexturePack.PackTexture>? textures = hash != null ? MapTexturePack.Find(Path.GetDirectoryName(map.Path) ?? ".", hash, out note) : null;
            // 9.3 T2: the game's own textures from this device's import (the pack never holds them); one that isn't here keeps
            // its faces on the library fallback, as a missing pack does
            var gameTex = new List<MapTexturePack.PackTexture?>();
            foreach (string r in game ?? new())
            {
                MapTexturePack.Source? src = r.Length < 200 ? MeshImport.GameTextures.Resolve(MeshImport.GamePrefix + r) : null;
                gameTex.Add(src != null ? MapTexturePack.Convert(src) : null);
            }
            if (game != null) note += $", {gameTex.Count(g => g != null)} of {game.Count} game textures from the import";
            if (textures == null && gameTex.All(g => g == null)) return note + ": library textures";
            try
            {
                MapTexturePack.Faces faces = MapTexturePack.ReadFaces(map.PackFaces, map.Baked.Drawn.Count);
                int own = textures?.Count ?? 0;
                // each slot's texture in the bake's list (the pack's, then the game's), or -1: it stays the fallback
                var slotTexture = new List<int>(faces.Slots.Count);
                var all = new List<MapTexturePack.PackTexture>(textures ?? new());
                var gameAt = new Dictionary<int, int>();
                foreach ((int tex, _) in faces.Slots)
                {
                    if (tex >= 0) slotTexture.Add(textures != null && tex < own ? tex : -1);
                    else if (-tex - 1 < gameTex.Count && gameTex[-tex - 1] is MapTexturePack.PackTexture g)
                    {
                        if (!gameAt.TryGetValue(-tex - 1, out int at)) { gameAt[-tex - 1] = at = all.Count; all.Add(g); }
                        slotTexture.Add(at);
                    }
                    else slotTexture.Add(-1);
                }
                if (textures != null && faces.Slots.Any(s => s.Texture >= own)) return note + ": slots out of range, library textures";
                List<BlockMesher.Tri> drawn = map.Baked.Drawn;
                int applied = 0;
                foreach ((int tri, int slot, Vector2 a, Vector2 b, Vector2 c) in faces.Tris)
                {
                    if (slotTexture[slot] < 0) continue;
                    BlockMesher.Tri t = drawn[tri];
                    var rule = new BlockMesher.Tri(t.A, t.B, t.C, t.Normal, t.Color, t.Min, t.Size, t.Axis, t.Side, MapTexturePack.Base + slot, default, default, default, t.Surf, t.Grip);
                    drawn[tri] = new BlockMesher.Tri(rule, t.A, t.B, t.C, a, b, c, t.ColorA, t.ColorB, t.ColorC);
                    applied++;
                }
                map.Baked.PackSlots.AddRange(faces.Slots.Select(s => new MapTexturePack.Slot("", s.Fallback)));
                // a slot left on its fallback points past the list (no face uses it)
                map.Baked.PackSlotTexture.AddRange(slotTexture.Select(t => t < 0 ? int.MaxValue : t));
                map.Baked.PackTextures.AddRange(all);
                return note + $", {applied} faces";
            }
            catch (Exception ex) when (ex is InvalidDataException or EndOfStreamException)
            {
                return note + $": {ex.Message}, library textures";
            }
        }

        // what the signature covers (shared with our server's map list, Online/MapCopyCheck.cs)
        static byte[] Message(IEnumerable<(string Name, byte[] Data)> entries) => MapCopyCheck.Message(entries);

        // true when path is a public copy (not a pre-E10a master saved as .shmap)
        public static bool IsPublic(string path)
        {
            try
            {
                using ZipArchive zip = ZipFile.OpenRead(path);
                return zip.GetEntry("public.json") != null;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                return false;
            }
        }

        // reads and verifies a public copy; throws InvalidDataException when it isn't one, is from a newer build, or was
        // changed after it was signed (or isn't signed)
        // 9.3 S1 (a server reads players' files): at most this many bytes unpacked from one copy, all entries together (a
        // full map at MapCompiler.TriangleHardLimit unpacks to about 70 MB), and at most this many entries
        public const long MaxUnpackedBytes = MapCopyCheck.MaxUnpackedBytes;
        public const int MaxEntries = MapCopyCheck.MaxEntries;

        // 9.3 S1: anything a damaged or hostile file throws while it is read comes out as InvalidDataException (the
        // callers' "not kept" / "left out" path), never as another exception type that would end the caller
        public static Loaded Load(string path)
        {
            try
            {
                return LoadChecked(path);
            }
            catch (Exception ex) when (ex is NullReferenceException or ArgumentException or IndexOutOfRangeException or OverflowException
                or InvalidOperationException or EndOfStreamException or FormatException or CryptographicException or JsonException
                or NotSupportedException)
            {
                throw new InvalidDataException($"not a readable public map ({ex.GetType().Name}: {ex.Message})", ex);
            }
        }

        // 9.3 S1: the furthest a public copy's points may be from the middle (any map the editor makes is well inside), and
        // the largest any other number may be. A signed file can still carry anything (anyone signs with their own key):
        // an infinite or enormous point hung the room build (ArenaModelWriter's scale loop) or broke its fixed point
        public const float MaxCoordinate = 4096f, MaxValue = 1e6f;

        static void Sane(Info info, MapCompiler.Baked baked)
        {
            static void Point(float v, string what)
            {
                if (!float.IsFinite(v) || MathF.Abs(v) > MaxCoordinate) throw new InvalidDataException($"{what} is out of range ({v})");
            }
            static void Number(float v, string what)
            {
                if (!float.IsFinite(v) || MathF.Abs(v) > MaxValue) throw new InvalidDataException($"{what} is out of range ({v})");
            }
            static void Point3(Vector3 v, string what) { Point(v.X, what); Point(v.Y, what); Point(v.Z, what); }
            if (info.Min.Length != 3 || info.Max.Length != 3) throw new InvalidDataException("public.json: no bounds");
            foreach (float v in info.Min.Concat(info.Max)) Point(v, "the bounds");
            foreach (float[] w in info.MeshWater) foreach (float v in w) Point(v, "a water box");
            MapDocument s = info.Settings ?? throw new InvalidDataException("public.json: no settings");
            if (s.Markers == null) throw new InvalidDataException("public.json: no markers");
            if (s.KillHeight is float kill) Point(kill, "the kill height");
            foreach (MapMarker m in s.Markers)
            {
                if (m == null) throw new InvalidDataException("public.json: an empty marker");
                foreach (float v in new[] { m.X, m.Y, m.Z, m.TX, m.TY, m.TZ, m.SX, m.SY, m.SZ }) Point(v, $"a {m.Kind} marker");
                foreach (float v in new[] { m.Yaw, m.Pitch, m.Roll, m.Radius, m.Cone, m.Power, m.Speed, m.Wait }) Number(v, $"a {m.Kind} marker");
                if (m.Bend != null) foreach (float v in m.Bend) Point(v, $"a {m.Kind} marker's bend");
            }
            foreach (BlockMesher.Tri t in baked.Drawn)
            {
                Point3(t.A, "a drawn triangle"); Point3(t.B, "a drawn triangle"); Point3(t.C, "a drawn triangle");
                foreach (Vector2 uv in new[] { t.UvA, t.UvB, t.UvC }) { Number(uv.X, "a texture position"); Number(uv.Y, "a texture position"); }
                foreach (Vector3 c in new[] { t.ColorA, t.ColorB, t.ColorC }) { Number(c.X, "a colour"); Number(c.Y, "a colour"); Number(c.Z, "a colour"); }
            }
            foreach (CollisionDataEditor f in baked.Collision)
            {
                Number(f.Plane.X, "a collision plane"); Number(f.Plane.Y, "a collision plane"); Number(f.Plane.Z, "a collision plane");
                Number(f.Plane.W, "a collision plane");
                foreach (Vector3 p in f.Points) Point3(p, "a collision point");
            }
        }

        static Loaded LoadChecked(string path)
        {
            using ZipArchive zip = ZipFile.OpenRead(path);
            // (the entry and size caps and the signature check are shared with our server's map list: Online/MapCopyCheck.cs)
            (List<(string n, byte[] Data)> entries, byte[] spki) = MapCopyCheck.ReadSigned(zip);
            var names = entries.Select(e => e.n).ToHashSet();
            Info info = JsonSerializer.Deserialize<Info>(entries.First(e => e.n == "public.json").Item2, Json) ?? throw new InvalidDataException("empty public.json");
            if (info.Format > Format || info.Kind != Kind) throw new InvalidDataException($"made by a newer SECOND HUNT (public format {info.Format} {info.Kind})");
            if (info.Settings.Version > MapDocument.CurrentVersion) throw new InvalidDataException($"made by a newer SECOND HUNT (map version {info.Settings.Version})");
            if (info.Creator != KeyId(spki)) throw new InvalidDataException("the creator id doesn't match the signing key");
            var baked = new MapCompiler.Baked
            {
                Drawn = ReadFaces(entries.First(e => e.n == "faces.bin").Item2),
                Min = new Vector3(info.Min[0], info.Min[1], info.Min[2]), Max = new Vector3(info.Max[0], info.Max[1], info.Max[2]),
                Faces = info.Faces, LavaFaces = info.LavaFaces, PresetFaces = info.PresetFaces,
            };
            (baked.Collision, baked.Wall) = ReadCollision(entries.First(e => e.n == "collision.bin").Item2);
            baked.MeshWater.AddRange(info.MeshWater.Where(w => w.Length == 6).Select(w => (new Vector3(w[0], w[1], w[2]), new Vector3(w[3], w[4], w[5]))));
            Sane(info, baked);
            return new Loaded { Info = info, Baked = baked, Creator = info.Creator, HasProject = names.Contains("master/map.json"), Path = path,
                PackFaces = entries.FirstOrDefault(e => e.n == "packfaces.bin").Item2 };
        }

        // the project a public copy carries (ALLOW REMIX), verified; null when it carries none
        public static MapDocument? ReadProject(string path)
        {
            Loaded loaded = Load(path);   // verifies the signature first
            if (!loaded.HasProject) return null;
            using ZipArchive zip = ZipFile.OpenRead(path);
            return MapDocument.Read(zip, "master/");
        }

        // a remix: the public copy's project as a new map (own id and key at its first publish, remixing off, credited)
        public static MapDocument? Remix(string path)
        {
            Loaded loaded = Load(path);
            MapDocument? doc = ReadProject(path);
            if (doc == null) return null;
            string author = string.IsNullOrWhiteSpace(loaded.Info.Settings.Author) ? "unknown" : loaded.Info.Settings.Author.Trim();
            doc.BasedOn = loaded.Info.BasedOn.ToList();
            // 9.2 G: the source map's credits and licence lines go with the remix, locked; its maker's statements don't
            // (the remixer makes their own at PUBLISH)
            doc.InheritedCredits = loaded.Info.Credits.Where(c => !c.StartsWith("Remix of ", StringComparison.Ordinal))
                .Select(c => MapLicence.Clean(c, MapLicence.LineMax + 64)).Where(c => c.Length > 0).Distinct().ToList();
            if (doc.InheritedCredits.Count == 0) doc.InheritedCredits = null;
            doc.InheritedLicence = loaded.Info.Licence?.Select(c => MapLicence.Clean(c, MapLicence.LineMax + 64)).Where(c => c.Length > 0).Distinct().ToList();
            if (doc.InheritedLicence?.Count == 0) doc.InheritedLicence = null;
            doc.Credits = null;
            doc.Rights = null;
            doc.BasedOn.Add($"{loaded.Info.Settings.Name} by {author} ({loaded.Info.MapId} v{loaded.Info.MapVersion})");
            doc.MapId = null;
            doc.CreatorKey = null;
            doc.MapVersion = 0;
            doc.AllowRemix = false;
            doc.Author = "";
            doc.Name = loaded.Info.Settings.Name + " REMIX";
            return doc;
        }

        // the public copy -> the room's files (MapCompiler.CompileBaked with the player's texture library); spawns at the
        // first start point
        public static string Compile(Loaded map, string folder, TextureLibrary? textures, bool bots)
        {
            MapDocument s = map.Info.Settings;
            MapMarker first = s.Markers.First(m => m.Kind == MapMarker.Spawn);
            if (map.Info.Pack != null || map.Info.GameTextures != null)
            {
                var packClock = System.Diagnostics.Stopwatch.StartNew();
                string note = ApplyPack(map);
                Console.WriteLine($"map share: {s.Name}: {note} ({packClock.Elapsed.TotalSeconds:0.00} s)");
            }
            return MapCompiler.CompileBaked(map.Baked, folder, new Vector3(first.X, first.Y + 0.05f, first.Z), first.Yaw, textures, s.AutoPortals, bots,
                s.Markers, s.KillHeight, MapLighting.From(s), s.Sky, s.Music, s.Name);
        }

        static void Write(BinaryWriter w, Vector3 v) { w.Write(v.X); w.Write(v.Y); w.Write(v.Z); }
        static Vector3 Read3(BinaryReader r) => new(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());

        static byte[] WriteFaces(List<BlockMesher.Tri> tris)
        {
            using var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true))
            {
                w.Write(Encoding.ASCII.GetBytes("SHF1"));
                w.Write(tris.Count);
                foreach (BlockMesher.Tri t in tris)
                {
                    w.Write(t.Tex);
                    Write(w, t.A); Write(w, t.ColorA); w.Write(t.UvA.X); w.Write(t.UvA.Y);
                    Write(w, t.B); Write(w, t.ColorB); w.Write(t.UvB.X); w.Write(t.UvB.Y);
                    Write(w, t.C); Write(w, t.ColorC); w.Write(t.UvC.X); w.Write(t.UvC.Y);
                }
            }
            return ms.ToArray();
        }

        static List<BlockMesher.Tri> ReadFaces(byte[] data)
        {
            using var r = new BinaryReader(new MemoryStream(data));
            if (Encoding.ASCII.GetString(r.ReadBytes(4)) != "SHF1") throw new InvalidDataException("faces.bin: not SHF1");
            int count = r.ReadInt32();
            if (count < 0 || count > MapCompiler.TriangleHardLimit * 4) throw new InvalidDataException($"faces.bin: {count} triangles");
            var tris = new List<BlockMesher.Tri>(count);
            for (int i = 0; i < count; i++)
            {
                int tex = r.ReadInt32();
                Vector3 a = Read3(r), ca = Read3(r); var ua = new Vector2(r.ReadSingle(), r.ReadSingle());
                Vector3 b = Read3(r), cb = Read3(r); var ub = new Vector2(r.ReadSingle(), r.ReadSingle());
                Vector3 c = Read3(r), cc = Read3(r); var uc = new Vector2(r.ReadSingle(), r.ReadSingle());
                Vector3 n = Vector3.Cross(b - a, c - a);
                n = n.LengthSquared > 0 ? n.Normalized() : Vector3.UnitY;
                var rule = new BlockMesher.Tri(a, b, c, n, ca, default, 0, 0, 0, tex);
                tris.Add(new BlockMesher.Tri(rule, a, b, c, ua, ub, uc, ca, cb, cc));
            }
            return tris;
        }

        static byte[] WriteCollision(List<CollisionDataEditor> faces, List<bool> walls)
        {
            using var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms, Encoding.ASCII, leaveOpen: true))
            {
                w.Write(Encoding.ASCII.GetBytes("SHC1"));
                w.Write(faces.Count);
                for (int i = 0; i < faces.Count; i++)
                {
                    CollisionDataEditor f = faces[i];
                    w.Write((ushort)f.Flags);
                    w.Write(f.LayerMask);
                    w.Write((byte)(i < walls.Count && walls[i] ? 1 : 0));
                    w.Write(f.Plane.X); w.Write(f.Plane.Y); w.Write(f.Plane.Z); w.Write(f.Plane.W);
                    w.Write((byte)f.Points.Count);
                    foreach (Vector3 p in f.Points) Write(w, p);
                }
            }
            return ms.ToArray();
        }

        static (List<CollisionDataEditor>, List<bool>) ReadCollision(byte[] data)
        {
            using var r = new BinaryReader(new MemoryStream(data));
            if (Encoding.ASCII.GetString(r.ReadBytes(4)) != "SHC1") throw new InvalidDataException("collision.bin: not SHC1");
            int count = r.ReadInt32();
            if (count < 0 || count > MapCompiler.TriangleHardLimit * 4) throw new InvalidDataException($"collision.bin: {count} polygons");
            var faces = new List<CollisionDataEditor>(count);
            var walls = new List<bool>(count);
            for (int i = 0; i < count; i++)
            {
                var f = new CollisionDataEditor { Flags = (CollisionFlags)r.ReadUInt16(), LayerMask = r.ReadUInt16() };
                walls.Add(r.ReadByte() != 0);
                f.Plane = new Vector4(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                int points = r.ReadByte();
                if (points < 3 || points > 10) throw new InvalidDataException($"collision.bin: a polygon of {points} points");
                for (int k = 0; k < points; k++) f.Points.Add(Read3(r));
                faces.Add(f);
            }
            return (faces, walls);
        }
    }
}
