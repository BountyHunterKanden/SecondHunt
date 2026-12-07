using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MphRecomp.Arenas.Editor;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// E7a imported meshes (docs/MAP_EDITOR.md section 4): a glTF / GLB / OBJ / Collada file from the "import" folder beside the
// map, placed whole on the aimed floor (Ctrl+\). Each object and material of the file becomes one mesh marker; all of one
// import share the file's origin and a group name (Room), so the group's rows turn, raise and size the whole import together.
// The triangles are drawn and collided with the blocks (MeshMesher); the material's name gives the texture, the surface and
// invisible / noclip / water (MeshImport.Material). The pieces are kept in the map (meshes.bin): the file isn't needed again.
public sealed partial class MapEditorScreen
{
    public const int MeshMarkerMax = 512;
    static readonly float[] MeshScales = { 0.01f, 0.025f, 0.05f, 0.1f, 0.25f, 0.5f, 1, 2, 4, 8 };

    int _meshFile, _meshScale = Array.IndexOf(MeshScales, 1f);
    List<string> _meshFiles = new();
    DateTime _meshScan;

    string MeshFolder => Path.Combine(Path.GetDirectoryName(_mapPath) ?? "", "import");

    // the import folder's mesh files, looked up again at most once a second (the menu asks every frame)
    List<string> MeshFiles()
    {
        if ((DateTime.UtcNow - _meshScan).TotalSeconds < 1) return _meshFiles;
        _meshScan = DateTime.UtcNow;
        try
        {
            _meshFiles = Directory.Exists(MeshFolder)
                ? Directory.GetFiles(MeshFolder).Where(f => MeshImport.Extensions.Contains(Path.GetExtension(f).ToLowerInvariant()))
                    .OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList()
                : new();
        }
        catch (IOException)
        {
            _meshFiles = new();
        }
        return _meshFiles;
    }

    List<string> MeshFileNames()
    {
        List<string> files = MeshFiles();
        return files.Count == 0 ? new() { "(put .gltf .glb .obj .dae .map .bsp files in the map's import folder)" } : files.Select(Path.GetFileName).OfType<string>().ToList();
    }

    static string MeshScaleName(float s) => $"x{s:0.###} (1 file unit = {s:0.###} map units)";

    void ChooseMeshFile(int index)
    {
        List<string> files = MeshFiles();
        if (files.Count == 0)
        {
            Say($"no mesh files yet: export from Blender (glTF, OBJ or Collada) or copy a Quake .map or .bsp into {MeshFolder}", 6);
            return;
        }
        _meshFile = (index % files.Count + files.Count) % files.Count;
        Say($"Ctrl+\\ places {Path.GetFileName(files[_meshFile])} on the aimed floor", 5);
    }

    void ChooseMeshScale(int index)
    {
        _meshScale = Math.Clamp(index, 0, MeshScales.Length - 1);
        Say($"meshes are placed {MeshScaleName(MeshScales[_meshScale])}");
    }

    // the whole file on the aimed floor: its box's bottom middle on the hit point, one undo step
    void PlaceMesh()
    {
        List<string> files = MeshFiles();
        if (files.Count == 0)
        {
            Say($"no mesh files yet: export from Blender (glTF, OBJ or Collada) or copy a Quake .map or .bsp into {MeshFolder}", 6);
            return;
        }
        string file = files[Math.Clamp(_meshFile, 0, files.Count - 1)];
        if (!_hasSel || _selAxis != 1 || _selSide != 1)
        {
            Say($"{Path.GetFileName(file)}: aim at a floor and press Ctrl+\\ (EDIT > IMPORTED MESHES picks the file and scale)");
            return;
        }
        List<MeshImport.Piece> pieces;
        try
        {
            pieces = MeshImport.Load(file);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or FormatException
            or System.Text.Json.JsonException or System.Xml.XmlException)
        {
            Say($"can't read {Path.GetFileName(file)}: {ex.Message}", 6);
            return;
        }
        int have = _doc.Markers.Count(m => m.Kind == MapMarker.Mesh);
        if (have + pieces.Count > MeshMarkerMax)
        {
            Say($"{pieces.Count} pieces: a map holds at most {MeshMarkerMax} ({have} placed); join objects in Blender", 6);
            return;
        }
        Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
        foreach (MeshImport.Piece p in pieces)
        {
            MeshImport.Register(p);
            lo = Vector3.ComponentMin(lo, p.Min);
            hi = Vector3.ComponentMax(hi, p.Max);
        }
        float scale = MeshScales[_meshScale];
        float yaw = MathF.Round(_yaw / (MathF.PI / 4)) * (MathF.PI / 4);
        yaw = (yaw % MathF.Tau + MathF.Tau) % MathF.Tau;
        Vector3 foot = new((lo.X + hi.X) / 2, lo.Y, (lo.Z + hi.Z) / 2);
        Vector3 at = Spot - Vector3.Transform(foot * scale, Quaternion.FromAxisAngle(Vector3.UnitY, yaw));   // Object snap: its foot on the grid
        string group = $"{Path.GetFileName(file)} #{NextMeshGroup()}";
        string? importsBefore = ImportsText();
        int stateBefore = _state;
        (byte[]? before, long v) = BeginEdit(false);
        // survey batch 3: the import's record (what came in, as it came) so a re-import can keep the edits made on top
        MapImport rec = NewImport(group, Path.GetFileName(file), "mesh", at, yaw, scale);
        rec.Credit = MeshImport.Credit.Length > 0 ? MeshImport.Credit : null;
        string licenceNote = NoteImportLicence(rec, file, false);   // 9.2: title, licence line, statements asked again
        List<string> keys = PieceKeys(pieces.Select(p => p.Name));
        for (int i = 0; i < pieces.Count; i++)
        {
            _doc.Markers.Add(new MapMarker
            {
                Kind = MapMarker.Mesh, Part = pieces[i].Key, Room = group, X = at.X, Y = at.Y, Z = at.Z, Yaw = yaw, SX = scale, Src = $"{group}|{keys[i]}",
            });
            rec.Placed[keys[i]] = "";
        }
        string things = PlaceQuakeThings(at, yaw, scale, rec);
        _markerVersion++;
        EndEdit(before, v, false, "import a mesh");
        NoteImports(stateBefore, importsBefore);
        foreach (string note in MeshImport.NameNotes) Log.Info("MapMaker", "import name: " + note);
        Vector3 size = (hi - lo) * scale;
        foreach (string note in MeshImport.ImageNotes) Log.Info("MapMaker", "import picture: " + note);
        Say($"{group} placed: {pieces.Count} pieces, {pieces.Sum(p => p.Tris)} triangles, {size.X:0.#} x {size.Y:0.#} x {size.Z:0.#} "
            + (MeshImport.ImageLine.Length > 0 ? $"({MeshImport.ImageLine}) " : "")
            + things
            + (MeshImport.NameNotes.Count > 0 ? $"({string.Join("; ", MeshImport.NameNotes.Take(2))}{(MeshImport.NameNotes.Count > 2 ? $"; {MeshImport.NameNotes.Count - 2} more in the log" : "")}) " : "")
            + (MeshImport.HiddenPercent > 0 ? $"({MeshImport.HiddenPercent}% of the brush faces were hidden and cut away) " : "") + "(pick a piece with Tab to turn, raise or size the whole import)" + licenceNote, 10);
    }

    // E8: a Quake map's entities come in as markers (MeshImport.Things), placed and turned with the import, up to the map's
    // limits; lights past the limit are thinned to the brightest, spread out. Survey batch 3: Blender objects named as markers
    // (MeshImport.Names) come the same way, and each is tagged and recorded (rec) for re-import. Returns the "+ 3 start
    // points, ..." for the message
    string PlaceQuakeThings(Vector3 at, float yaw, float scale, MapImport? rec = null)
    {
        if (MeshImport.Things.Count == 0) return "";
        // more lights than the map takes: the brightest, none closer than d to a brighter one, d growing until they fit
        List<MapMarker> lights = MeshImport.Things.Where(t => t.Kind == MapMarker.Light).OrderByDescending(t => t.Power).ToList();
        int lightRoom = Math.Max(LightMax - _doc.Markers.Count(m => m.Kind == MapMarker.Light), 0);
        if (lights.Count > lightRoom)
        {
            List<MapMarker> pick = lights.Take(lightRoom).ToList();
            for (float d = 2; d < 500; d *= 1.5f)
            {
                var kept = new List<MapMarker>();
                foreach (MapMarker l in lights)
                {
                    if (kept.All(k => (new Vector3(k.X - l.X, k.Y - l.Y, k.Z - l.Z) * scale).Length >= d)) kept.Add(l);
                }
                if (kept.Count < lightRoom) break;
                pick = kept.Take(lightRoom).ToList();
            }
            lights = pick;
        }
        var counts = new Dictionary<string, int>();
        int skipped = 0, thinned = MeshImport.Things.Count(t => t.Kind == MapMarker.Light) - lights.Count;
        foreach (MapMarker t in MeshImport.Things)
        {
            string? key = rec != null ? MeshImport.ThingKeys.GetValueOrDefault(t) : null;
            if (t.Kind == MapMarker.Light && !lights.Contains(t))
            {
                if (key != null) rec!.Placed[key] = "";   // thinned out: stays out on a re-import, like a deleted one
                continue;
            }
            MapMarker m = ThingMarker(t, at, yaw, scale, out string name);
            if (MarkFull(m))
            {
                if (key != null) rec!.Placed[key] = "";
                skipped++;
                continue;
            }
            if (key != null)
            {
                m.Src = $"{rec!.Group}|{key}";
                rec.Placed[key] = MapImport.Fingerprint(m);
            }
            _doc.Markers.Add(m);
            counts[name] = counts.GetValueOrDefault(name) + 1;
        }
        string list = string.Join(", ", counts.Select(c => $"{c.Value} {c.Key}{(c.Value == 1 ? "" : "s")}"));
        return (list.Length > 0 ? $"+ {list} " : "")
            + (MeshImport.NamedMarkers.Count > 0 ? $"({MeshImport.NamedMarkers.Count} from object names) " : "")
            + (skipped + thinned > 0 ? $"({skipped + thinned} past the map's limits left out) " : "")
            + (MeshImport.ThingsLeftOut > 0 ? $"({MeshImport.ThingsLeftOut} Quake entities with no MPH match: monsters, buttons, trains) " : "")
            + (counts.ContainsKey("door") && scale < 1.5f ? "(MPH doors are taller than Quake's: import Quake maps x2 for the doors to fit) " : "");
    }

    // one of the file's things as a map marker, placed and turned with the import (name: what the message calls it)
    MapMarker ThingMarker(MapMarker t, Vector3 at, float yaw, float scale, out string name)
    {
        Quaternion turn = Quaternion.FromAxisAngle(Vector3.UnitY, yaw);
        Vector3 Place(float x, float y, float z) => at + Vector3.Transform(new Vector3(x, y, z) * scale, turn);
        bool quarter = (int)MathF.Round(yaw / (MathF.PI / 2)) % 2 != 0;
        Vector3 p = Place(t.X, t.Y, t.Z), q = Place(t.TX, t.TY, t.TZ);
        var m = new MapMarker
        {
            Kind = t.Kind, ItemType = t.ItemType, X = p.X, Y = p.Y + 0.05f, Z = p.Z, Yaw = t.Yaw - yaw, TX = q.X, TY = q.Y + 0.05f, TZ = q.Z,
            LightType = t.LightType, Pitch = t.Pitch, Cone = t.Cone, Once = t.Once, Wait = t.Wait, Speed = t.Speed * scale,
        };
        switch (t.Kind)
        {
        case MapMarker.Light:
            (m.Y, m.Radius, m.Power, name) = (p.Y, NearestReach(t.Radius * scale), 1, "light");
            if (m.LightType != MapLighting.SpotType) m.Cone = MapLighting.DefaultCone;
            break;
        case MapMarker.Volume:
            (m.Y, m.SX, m.SY, m.SZ, m.Yaw, name) = (p.Y, (quarter ? t.SZ : t.SX) * scale, t.SY * scale, (quarter ? t.SX : t.SZ) * scale, 0,
                t.ItemType == MapMarker.VolNoBots ? "no-bots zone" : "kill zone");
            break;
        case MapMarker.Object when t.ItemType == MapMarker.ObjDoor:
        {
            // the MPH door that fits the Quake door's opening (MPH doors are taller: a Quake door wants the import x2)
            float hw = t.SX * scale / 2, h = t.SY * scale;
            m.Variant = h < 1.5f ? 1 : hw > 2.2f || h > 6.2f ? 2 : h < 4.4f ? 3 : 0;
            (m.Y, m.Id, m.TX, m.TY, m.TZ, name) = (p.Y, NextObjectId(), p.X, p.Y, p.Z, "door");
            break;
        }
        case MapMarker.Object:
            (m.Y, m.Id, m.TY, m.Variant, name) = (p.Y, NextObjectId(), q.Y, 0, "lift");
            break;
        case MapMarker.Spawn: name = "start point"; break;
        case MapMarker.Item: name = "pickup"; break;
        case MapMarker.Pad: name = "jump pad"; break;
        case MapMarker.Tele: name = "teleporter"; break;
        case MapMarker.Flag: name = "flag"; break;
        case MapMarker.Node: name = "node"; break;
        case MapMarker.Octo: name = "octolith"; break;
        case MapMarker.Drop: name = "drop-off"; break;
        case MapMarker.Defend: name = "defender zone"; break;
        default: name = t.Kind; break;
        }
        return m;
    }

    int NextMeshGroup()
    {
        int n = 0;
        foreach (MapMarker m in _doc.Markers)
        {
            if (m.Kind != MapMarker.Mesh || m.Room == null) continue;
            int hash = m.Room.LastIndexOf(" #", StringComparison.Ordinal);
            if (hash >= 0 && int.TryParse(m.Room[(hash + 2)..], out int k)) n = Math.Max(n, k);
        }
        return n + 1;
    }

    IEnumerable<MapMarker> MeshGroup(MapMarker m) => _doc.Markers.Where(x => x.Kind == MapMarker.Mesh && (x == m || m.Room != null && x.Room == m.Room));

    static string MeshPieceName(MapMarker m) => MeshImport.Get(m)?.Name ?? "missing (not in the map's meshes)";

    // the group's box (pieces placed), for its pivot and the "Size" row
    (Vector3 Lo, Vector3 Hi) MeshGroupBox(MapMarker m)
    {
        Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
        foreach (MapMarker x in MeshGroup(m))
        {
            if (MeshImport.Get(x) is not MeshImport.Piece p) continue;
            (Vector3 a, Vector3 b) = MeshMesher.Bounds(x, p);
            lo = Vector3.ComponentMin(lo, a);
            hi = Vector3.ComponentMax(hi, b);
        }
        return lo.X > hi.X ? (MarkerPos(m), MarkerPos(m)) : (lo, hi);
    }

    string MeshTexName(MapMarker m)
    {
        MeshImport.Piece? p = MeshImport.Get(m);
        // 9.3 T2: a piece with the file's own picture shows it while Texture is auto; a paint texture covers it
        bool pic = p?.Image != null && p.Uv != null;
        if (m.Tex != 0) return ShapeTexName(m) + (pic ? " (over the file's picture)" : "");
        if (pic) return MeshImport.LibraryId(p!.Image) is int lib && lib > 0 ? $"the file's picture ({_textures?.Get(lib)?.Name ?? "game texture"})"
            : p!.Image!.StartsWith(MeshImport.GamePrefix, StringComparison.Ordinal) ? "the file's picture (a game texture: your import's own, seen in PLAY)" : "the file's picture (seen in PLAY)";
        int tex = p != null ? MeshImport.Material(p.Material, _textures).Tex : 0;
        return tex == 0 ? "from the material (auto)" : $"from the material ({_textures?.Get(tex)?.Name ?? tex.ToString()})";
    }

    static bool HasPicture(MeshImport.Piece? p) => p?.Image != null && p.Uv != null;

    void MeshProps(List<PropRow> rows, MapMarker m)
    {
        if (ShowingTable(m))
        {
            MaterialTableProps(rows, m);
            return;
        }
        MeshImport.Piece? p = MeshImport.Get(m);
        (Vector3 lo, Vector3 hi) = MeshGroupBox(m);
        rows.Add(new("Import", m.Room ?? "", PropKind.Info));
        rows.Add(new("Piece", MeshPieceName(m), PropKind.Info));
        if (p != null)
        {
            int flags = MeshImport.Material(p.Material, _textures).Flags;
            // survey batch 1: pressing Material opens the import's material table (one texture row per material)
            rows.Add(new("Material", (p.Material.Length == 0 ? "(none)" : p.Material) + $"   table: {MeshMaterials(m).Count}", PropKind.Button));
            rows.Add(new("Built as", MeshImport.FlagsName(flags), PropKind.Info));
        }
        rows.Add(new("Show", m.Off ? "hidden (not built)" : "built", PropKind.Step));
        rows.Add(new("Texture", MeshTexName(m), PropKind.Step));
        rows.Add(new("Use the paint texture", PaintName, PropKind.Button));
        if (m.Tex != 0 && HasPicture(p)) rows.Add(new("Use the file's picture", "back to the import's own", PropKind.Button));   // 9.3 T2
        rows.Add(new("Surface", m.Surf == 0 ? "from the material" : ShapeSurfName(m), PropKind.Step));
        rows.Add(new("Grip", ShapeGripName(m), PropKind.Step));
        rows.Add(new("Import facing", Facing(m.Yaw), PropKind.Step));
        rows.Add(new("Import height", $"{lo.Y:0.#}", PropKind.Step));
        rows.Add(new("Import scale", $"x{MeshMesher.ScaleOf(m):0.###}", PropKind.Step));
        Vector3 s = hi - lo;
        // with an area, the area convert takes the size row's place so the panel keeps its height
        if (CanConvertInArea) rows.Add(new("Convert only the area's part", $"{_areaG * BlockWorld.Unit:0.##} unit cells", PropKind.Button));
        else rows.Add(new("Import size", $"{s.X:0.#} x {s.Y:0.#} x {s.Z:0.#}", PropKind.Info));
        if (CanBrushesInArea(m)) rows.Add(new("Make the area's brushes free solids", "brushes inside", PropKind.Button));   // Brushes.cs
        rows.Add(new("Convert the import to blocks", $"{Grids[_gridIndex] * BlockWorld.Unit:0.##} unit cells (the grid)", PropKind.Button));
        rows.Add(new("Re-import the file", "keeps your edits", PropKind.Button));
        rows.Add(new("Licence line", LicenceOf(m), PropKind.Button));   // 9.2 F
        rows.Add(new("Delete the whole import", $"{MeshGroup(m).Count()} pieces", PropKind.Button));
    }

    // a < > on a mesh row; false = not a mesh row. The Import rows move every piece of the group about its box's bottom middle.
    bool StepMesh(MapMarker m, string label, int dir)
    {
        if (StepMaterialTable(m, label, dir)) return true;
        switch (label)
        {
        case "Show":
            m.Off = !m.Off;
            return true;
        case "Texture":
        case "Grip":
            return StepShape(m, label, dir);
        case "Surface":
            StepShape(m, label, dir);
            return true;
        case "Import facing":
        case "Import scale":
        {
            (Vector3 lo, Vector3 hi) = MeshGroupBox(m);
            Vector3 pivot = new((lo.X + hi.X) / 2, lo.Y, (lo.Z + hi.Z) / 2);
            float turn = 0, grow = 1;
            if (label == "Import facing") turn = MathF.PI / 4 * dir;
            else
            {
                float old = MeshMesher.ScaleOf(m);
                int k = Array.FindIndex(MeshScales, s => MathF.Abs(s - old) < old * 0.001f);
                k = k >= 0 ? Math.Clamp(k + dir, 0, MeshScales.Length - 1) : dir > 0 ? Array.FindIndex(MeshScales, s => s > old) : Array.FindLastIndex(MeshScales, s => s < old);
                if (k < 0) return true;
                grow = MeshScales[k] / old;
            }
            Quaternion q = Quaternion.FromAxisAngle(Vector3.UnitY, turn);
            foreach (MapMarker x in MeshGroup(m).ToList())
            {
                Vector3 rel = Vector3.Transform((MarkerPos(x) - pivot) * grow, q) + pivot;
                (x.X, x.Y, x.Z) = (rel.X, rel.Y, rel.Z);
                x.Yaw = ((x.Yaw + turn) % MathF.Tau + MathF.Tau) % MathF.Tau;
                x.SX = MeshMesher.ScaleOf(x) * grow;
            }
            return true;
        }
        case "Import height":
            foreach (MapMarker x in MeshGroup(m).ToList()) x.Y += dir * 0.5f;
            return true;
        }
        return false;
    }

    bool PressMesh(MapMarker m, string label)
    {
        if (PressMaterialTable(m, label)) return true;
        if (m.Kind == MapMarker.Mesh && label == "Licence line")
        {
            StartLicence(m);
            return true;
        }
        if (m.Kind == MapMarker.Mesh && label == "Make the area's brushes free solids")
        {
            BrushesInArea(m);
            return true;
        }
        if (m.Kind != MapMarker.Mesh || label is not ("Use the paint texture" or "Delete the whole import" or "Convert the import to blocks" or "Convert only the area's part"
            or "Re-import the file" or "Use the file's picture")) return false;
        if (label == "Use the file's picture")
        {
            (byte[]? b0, long v0) = BeginEdit(false);
            m.Tex = 0;
            _markerVersion++;
            EndEdit(b0, v0, false, "a mesh piece back to its picture");
            Say("the piece shows the file's picture again");
            return true;
        }
        if (label == "Re-import the file")
        {
            if (m.Room != null) Reimport(m.Room);
            return true;
        }
        if (label == "Convert only the area's part")
        {
            ConvertInArea(m);
            return true;
        }
        if (label == "Convert the import to blocks")
        {
            ConvertMesh(m, Grids[_gridIndex]);
            return true;
        }
        (byte[]? before, long v) = BeginEdit(false);
        if (label == "Use the paint texture")
        {
            m.Tex = ShapeTex;
            _markerVersion++;
            EndEdit(before, v, false, "texture a mesh piece");
            Say($"the piece is painted {ShapeTexName(m)}");
            return true;
        }
        List<MapMarker> group = MeshGroup(m).ToList();
        _doc.Markers.RemoveAll(group.Contains);
        _picked = null;
        _hover = null;
        _markerVersion++;
        EndEdit(before, v, false, "delete an import");
        Say($"{m.Room} deleted ({group.Count} pieces)");
        return true;
    }

    // E8 convert to blocks: the whole import (its pieces are per material, so only all of them together close the solid)
    // made into blocks at grid g, then its pieces hidden; water and pass-through pieces stay meshes, and an invisible
    // (clip) piece counts for the solid but leaves its blocks untextured. One undo step.
    const long ConvertCellsMax = 4_000_000;

    void ConvertMesh(MapMarker m, int g)
    {
        var done = new List<MapMarker>();
        List<BlockWorld.SourceTri> tris = MeshSourceTris(m, done);
        if (tris.Count == 0)
        {
            Say($"{m.Room}: nothing to convert (water and pass-through pieces stay meshes)", 5);
            return;
        }
        long cells = BlockWorld.ConvertCells(tris, g);
        if (cells > ConvertCellsMax)
        {
            Say($"{m.Room} is {cells:N0} cells at grid {g * BlockWorld.Unit:0.##}: too many, pick a bigger grid (at most {ConvertCellsMax:N0})", 6);
            return;
        }
        string? importsBefore = ImportsText();
        int stateBefore = _state;
        (byte[]? before, long v) = BeginEdit(false);
        int made = _world.Convert(tris, g);
        foreach (MapMarker x in done) x.Off = true;
        // 9.2 B: the blocks carry the import's geometry: it stays credited and asked for after its pieces are deleted
        if (made > 0 && m.Room != null && MapLicence.Record(_doc, m.Room) is MapImport rec) rec.Converted = true;
        _markerVersion++;
        EndEdit(before, v, false, "convert to blocks");
        NoteImports(stateBefore, importsBefore);
        Say(made == 0 ? $"{m.Room}: no blocks came out (the mesh is outside the world or flat)"
            : $"{m.Room} converted: {made:N0} blocks at grid {g * BlockWorld.Unit:0.##}, {done.Count} pieces hidden (Show turns one back on; Ctrl+Z undoes)"
                + (done.Any(x => HasPicture(MeshImport.Get(x))) ? "; blocks take library textures, the file's pictures stay on the hidden pieces" : ""), 8);
    }

    // the mesh piece under the ray (Select tool) by its box: the smallest box it's inside or hits
    (MapMarker? M, float T) MeshUnder(Vector3 o, Vector3 d, float wall)
    {
        MapMarker? best = null;
        float bestT = float.MaxValue, bestSize = float.MaxValue;
        foreach (MapMarker m in _doc.Markers)
        {
            if (m.Kind != MapMarker.Mesh || MeshImport.Get(m) is not MeshImport.Piece p) continue;
            (Vector3 lo, Vector3 hi) = MeshMesher.Bounds(m, p);
            Vector3 s = Vector3.ComponentMax(hi - lo, new Vector3(0.05f));
            float size = s.X * s.Y * s.Z;
            if (RayBox(o, d, lo - new Vector3(0.05f), hi + new Vector3(0.05f)) is float t && t <= wall && size < bestSize)
            {
                (best, bestT, bestSize) = (m, t, size);
            }
        }
        return (best, bestT);
    }

    static void MeshBoxLines(List<float> lines, MapMarker m, Vector3 c)
    {
        if (MeshImport.Get(m) is not MeshImport.Piece p) return;
        (Vector3 lo, Vector3 hi) = MeshMesher.Bounds(m, p);
        lo -= new Vector3(0.05f);
        hi += new Vector3(0.05f);
        for (int i = 0; i < 8; i++)
        {
            for (int bit = 1; bit < 8; bit <<= 1)
            {
                if ((i & bit) != 0) continue;
                int j = i | bit;
                Line(lines, Corner(lo, hi, i), Corner(lo, hi, j), c);
            }
        }
    }

    static Vector3 Corner(Vector3 lo, Vector3 hi, int k) => new((k & 1) == 0 ? lo.X : hi.X, (k & 2) == 0 ? lo.Y : hi.Y, (k & 4) == 0 ? lo.Z : hi.Z);

    // a hidden piece, or one whose triangles aren't in the map, shows as its dim box / a red cross on its spot
    void MeshMarkLines(List<float> lines, MapMarker m)
    {
        if (MeshImport.Get(m) == null)
        {
            var red = new Vector3(1, 0.3f, 0.3f);
            Vector3 p = MarkerPos(m) + new Vector3(0, 0.05f, 0);
            Line(lines, p + new Vector3(-1, 0, -1), p + new Vector3(1, 0, 1), red);
            Line(lines, p + new Vector3(-1, 0, 1), p + new Vector3(1, 0, -1), red);
            return;
        }
        bool invisible = (MeshImport.Material(MeshImport.Get(m)!.Material, _textures).Flags & MeshImport.FlagInvisible) != 0;
        if (m.Off || invisible) MeshBoxLines(lines, m, m.Off ? new Vector3(0.4f) : new Vector3(0.4f, 0.7f, 1));
    }

    // a mesh's triangles for the cursor (ShapeUnder): drawn ones and the invisible walls
    static List<BlockMesher.Tri> MeshHitTris(MapMarker m)
    {
        var one = new List<MapMarker> { m };
        MeshMesher.Result r = MeshMesher.Build(one, null);
        var tris = new List<BlockMesher.Tri>(r.Count);
        tris.AddRange(r.Solid);
        tris.AddRange(r.DrawOnly);
        tris.AddRange(r.CollideOnly);
        return tris;
    }

    static void MeshKey(ref HashCode h, MapMarker m)
    {
        h.Add(m.Part); h.Add(m.X); h.Add(m.Y); h.Add(m.Z); h.Add(m.Yaw); h.Add(m.SX); h.Add(m.Off); h.Add(m.Tex); h.Add(m.Surf); h.Add(m.Grip);
    }
}
