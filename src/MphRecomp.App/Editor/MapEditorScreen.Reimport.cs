using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using MphRecomp.Arenas.Editor;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// Map maker survey batch 3 (docs/MAP_EDITOR.md 10d): re-import that keeps your edits. Every import (a Blender / Quake
// file placed with Ctrl+\, or a game arena from "Start from this arena") keeps a record (MapDocument.Imports): the file,
// where it was placed, and each piece and thing it brought, as it came (MapImport.Placed). Re-importing reads the source
// again and merges it:
//   - pieces are matched by their name in the file (object / material), not their contents, so a piece you retextured,
//     hid or resurfaced keeps that while its triangles become the file's new ones; the import stays where you put it;
//   - a start point, pickup, light ... you changed stays as you left it; one you left alone takes the file's new version;
//   - one you deleted stays deleted (unless "Re-import brings back deleted" is on);
//   - new ones in the file are added, and ones gone from the file are removed (kept, untied, if you had changed them).
// An import placed before records were kept (no record) is matched by piece names, and its things by kind and spot.
// The records ride undo through _importsAt (the undo list keeps blocks and markers only).
public sealed partial class MapEditorScreen
{
    bool _reimportRestore;
    // MapDocument.Imports as JSON at each undo state an import edit started from or made (Step puts them back)
    readonly Dictionary<int, string?> _importsAt = new();

    public bool ReimportRestore => _reimportRestore;

    public void ToggleReimportRestore()
    {
        _reimportRestore = !_reimportRestore;
        Say(_reimportRestore ? "re-import brings back the pieces and things you deleted" : "re-import leaves what you deleted deleted");
    }

    static readonly JsonSerializerOptions ImportJson = new();

    // (with the converted game elements, MapDocument.ConvertedElements, after a tab: they ride undo the same way)
    string? ImportsText() => _doc.Imports == null && _doc.ConvertedElements == null ? null
        : JsonSerializer.Serialize(_doc.Imports, ImportJson) + "\t" + JsonSerializer.Serialize(_doc.ConvertedElements, ImportJson);

    // after an import edit: the records before it (at the state it started from) and after it (at the state it made)
    void NoteImports(int stateBefore, string? before)
    {
        if (_state == stateBefore) return;
        _importsAt.TryAdd(stateBefore, before);
        _importsAt[_state] = ImportsText();
    }

    // undo / redo landed on _state: the records as they were there
    void ImportsStepped()
    {
        if (!_importsAt.TryGetValue(_state, out string? text)) return;
        int tab = text?.IndexOf('\t') ?? -1;
        _doc.Imports = text == null ? null : JsonSerializer.Deserialize<List<MapImport>>(tab < 0 ? text : text[..tab], ImportJson);
        _doc.ConvertedElements = tab < 0 ? null : JsonSerializer.Deserialize<List<string>>(text![(tab + 1)..], ImportJson);
    }

    MapImport NewImport(string group, string file, string kind, Vector3 at, float yaw, float scale)
    {
        _doc.Imports ??= new List<MapImport>();
        _doc.Imports.RemoveAll(i => i.Group == group);
        var rec = new MapImport { Group = group, File = file, Kind = kind, X = at.X, Y = at.Y, Z = at.Z, Yaw = yaw, Scale = scale };
        _doc.Imports.Add(rec);
        return rec;
    }

    static string SrcKey(MapMarker m) => m.Src is string s && s.IndexOf('|') is int bar and >= 0 ? s[(bar + 1)..] : "";

    static string SrcGroup(MapMarker m) => m.Src is string s && s.IndexOf('|') is int bar and >= 0 ? s[..bar] : "";

    // one key per piece, by its name in the file ("piece:wall / metal", "piece:wall / metal (2)" for a second of that name)
    static List<string> PieceKeys(IEnumerable<string> names)
    {
        var used = new HashSet<string>();
        var keys = new List<string>();
        foreach (string name in names)
        {
            string key = "piece:" + name;
            for (int n = 2; used.Contains(key); n++) key = $"piece:{name} ({n})";
            used.Add(key);
            keys.Add(key);
        }
        return keys;
    }

    // a game arena's things' keys: "room" for the whole-room element, else kind, item and spot in the arena
    static List<string> ArenaKeys(List<MapMarker> markers)
    {
        var used = new HashSet<string>();
        var keys = new List<string>();
        foreach (MapMarker m in markers)
        {
            string key = m.Kind == MapMarker.Element && m.Part == null ? "room"
                : FormattableString.Invariant($"{m.Kind}{m.ItemType}@{MeshImport.KeyCoord(m.X):0.##};{MeshImport.KeyCoord(m.Y):0.##};{MeshImport.KeyCoord(m.Z):0.##}");
            string k = key;
            for (int n = 2; used.Contains(k); n++) k = $"{key} ({n})";
            used.Add(k);
            keys.Add(k);
        }
        return keys;
    }

    // StartFromArena: the arena's record and its markers' tags (key per marker, as ArenaKeys gave them)
    void RecordArena(string room, List<MapMarker> markers, List<string> keys, HashSet<MapMarker> added)
    {
        MapMarker whole = markers[0];
        MapImport rec = NewImport("arena:" + room, room, "arena", new Vector3(whole.X, whole.Y, whole.Z), 0, 1);
        for (int i = 0; i < markers.Count; i++)
        {
            MapMarker m = markers[i];
            if (added.Contains(m))
            {
                m.Src = $"{rec.Group}|{keys[i]}";
                rec.Placed[keys[i]] = MapImport.Fingerprint(m);
            }
            else rec.Placed[keys[i]] = "";   // left out (past a limit, or a door): stays out like a deleted one
        }
    }

    // the import a marker belongs to: a mesh piece's group, a tagged thing's, or a game arena's whole-room element
    string? ImportGroupOf(MapMarker m)
    {
        if (m.Kind == MapMarker.Mesh && m.Room != null) return m.Room;
        if (SrcGroup(m) is { Length: > 0 } g) return g;
        if (m.Kind == MapMarker.Element && m.Part == null && m.Room != null) return "arena:" + m.Room;
        return null;
    }

    public string ReimportLabel => _picked is MapMarker m && ImportGroupOf(m) is string g ? ImportName(g) : "pick a piece of an import or an arena (Tab)";

    static string ImportName(string group) => group.StartsWith("arena:") ? MapElements.RoomLabel(group[6..]) : group;

    // testing (the script's pickmarker=N): pick marker N of the map's list, as the markers dump numbers them from 0
    public void PickMarkerAt(int index)
    {
        if (index < 0 || index >= _doc.Markers.Count) return;
        _multi.Clear();
        _picked = _doc.Markers[index];
        _pickedIndex = index;
        Say($"{ObjectName(_picked)} picked");
    }

    // testing (the script's markers): every marker and import record in the log
    public void LogMarkers()
    {
        var sb = new System.Text.StringBuilder($"markers ({_doc.Markers.Count}):");
        foreach (MapMarker m in _doc.Markers)
        {
            sb.Append(FormattableString.Invariant($"\n  {m.Kind} item {m.ItemType} at {m.X:0.##};{m.Y:0.##};{m.Z:0.##} yaw {m.Yaw:0.###}"));
            if (m.Kind == MapMarker.Mesh) sb.Append($" piece {MeshImport.Get(m)?.Name ?? "?"} [{m.Part?[..Math.Min(8, m.Part.Length)]}] group {m.Room}");
            else if (m.Room != null) sb.Append($" room {m.Room} part {m.Part ?? "whole"}");
            if (m.Kind == MapMarker.Light) sb.Append(FormattableString.Invariant($" type {m.LightType} reach {m.Radius:0.#} pitch {m.Pitch:0.##} cone {m.Cone}"));
            if (m.Kind is MapMarker.Pad or MapMarker.Tele) sb.Append(FormattableString.Invariant($" to {m.TX:0.##};{m.TY:0.##};{m.TZ:0.##}"));
            if (m.Kind == MapMarker.Volume) sb.Append(FormattableString.Invariant($" size {m.SX:0.##}x{m.SY:0.##}x{m.SZ:0.##}"));
            if (m.Tex != 0) sb.Append($" tex {m.Tex}");
            if (m.Off) sb.Append(" off");
            if (m.Src != null) sb.Append($" src {m.Src}");
        }
        foreach (MapImport rec in _doc.Imports ?? new List<MapImport>())
        {
            sb.Append($"\n  import {rec.Group} ({rec.Kind}, {rec.File}{(rec.Credit != null ? ", " + rec.Credit : "")}): {rec.Placed.Count} recorded, "
                + $"{rec.Placed.Count(p => p.Value.Length == 0)} empty");
        }
        Log.Info("MapMaker", sb.ToString());
    }

    // OBJECTS > IMPORTED MESHES row and the panels' button: re-import what the picked object came from
    public void ReimportPicked()
    {
        if (_picked is not MapMarker m || ImportGroupOf(m) is not string group)
        {
            Say("pick a piece of an import, one of its start points / pickups / lights, or a game arena (Tab), then re-import", 6);
            return;
        }
        Reimport(group);
    }

    // the script's reimport=<group> (or the newest import with no group)
    public void Reimport(string? group)
    {
        group ??= _doc.Markers.LastOrDefault(m => m.Kind == MapMarker.Mesh)?.Room ?? _doc.Imports?.LastOrDefault()?.Group;
        if (group == null)
        {
            Say("nothing imported to re-import");
            return;
        }
        if (group.StartsWith("arena:")) ReimportArena(group);
        else ReimportMesh(group);
    }

    void ReimportMesh(string group)
    {
        MapImport? rec = _doc.Imports?.FirstOrDefault(i => i.Group == group);
        int hash = group.LastIndexOf(" #", StringComparison.Ordinal);
        string file = rec?.File ?? (hash > 0 ? group[..hash] : group);
        string path = Path.Combine(MeshFolder, file);
        if (!File.Exists(path))
        {
            Say($"{file} isn't in the map's import folder ({MeshFolder}): put the changed file there under the same name", 8);
            return;
        }
        List<MeshImport.Piece> pieces;
        try
        {
            pieces = MeshImport.Load(path);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or FormatException
            or JsonException or System.Xml.XmlException)
        {
            Say($"can't read {file}: {ex.Message}", 6);
            return;
        }
        List<MapMarker> old = _doc.Markers.Where(x => x.Kind == MapMarker.Mesh && x.Room == group).ToList();
        MapMarker? first = old.FirstOrDefault();
        if (first == null && rec == null)
        {
            Say($"{group}: no pieces left to re-import");
            return;
        }
        Vector3 at = first != null ? new Vector3(first.X, first.Y, first.Z) : new Vector3(rec!.X, rec.Y, rec.Z);
        float yaw = first?.Yaw ?? rec!.Yaw, scale = first != null ? MeshMesher.ScaleOf(first) : rec!.Scale;
        if (_doc.Markers.Count(m => m.Kind == MapMarker.Mesh) - old.Count + pieces.Count > MeshMarkerMax)
        {
            Say($"{file} now has {pieces.Count} pieces: too many for the map ({MeshMarkerMax} pieces at most)", 6);
            return;
        }
        bool tracked = rec != null;
        string? before = ImportsText();
        int stateBefore = _state;
        (byte[]? snap, long v) = BeginEdit(false);
        rec ??= NewImport(group, file, "mesh", at, yaw, scale);
        (rec.X, rec.Y, rec.Z, rec.Yaw, rec.Scale) = (at.X, at.Y, at.Z, yaw, scale);
        rec.Credit = MeshImport.Credit.Length > 0 ? MeshImport.Credit : null;
        string licenceNote = NoteImportLicence(rec, path, true);   // 9.2: a changed file: the statements are asked again

        // the old pieces by key: their tag, or (untracked) their piece's name
        List<string> oldKeys = tracked ? old.Select(SrcKey).ToList() : PieceKeys(old.Select(x => MeshImport.Get(x)?.Name ?? x.Part ?? ""));
        var byKey = new Dictionary<string, MapMarker>();
        for (int i = 0; i < old.Count; i++) byKey.TryAdd(oldKeys[i], old[i]);
        List<string> keys = PieceKeys(pieces.Select(p => p.Name));
        int changed = 0, same = 0, added = 0, deleted = 0, kept = 0;
        var matched = new HashSet<MapMarker>();
        int insert = old.Count > 0 ? _doc.Markers.IndexOf(old[^1]) + 1 : _doc.Markers.Count;   // new pieces after the group's last
        for (int i = 0; i < pieces.Count; i++)
        {
            MeshImport.Piece p = pieces[i];
            MeshImport.Register(p);
            if (byKey.TryGetValue(keys[i], out MapMarker? x))
            {
                matched.Add(x);
                if (x.Part == p.Key) same++;
                else changed++;
                if (x.Tex != 0 || x.Surf != 0 || x.Grip != 0 || x.Off) kept++;
                x.Part = p.Key;
                x.Src = $"{group}|{keys[i]}";
            }
            else if (tracked && rec.Placed.ContainsKey(keys[i]) && !_reimportRestore)
            {
                deleted++;
                continue;
            }
            else
            {
                var m = new MapMarker
                {
                    Kind = MapMarker.Mesh, Part = p.Key, Room = group, X = at.X, Y = at.Y, Z = at.Z, Yaw = yaw, SX = scale,
                    Layer = first?.Layer ?? 0, Src = $"{group}|{keys[i]}",
                };
                _doc.Markers.Insert(Math.Min(insert++, _doc.Markers.Count), m);
                added++;
            }
            rec.Placed[keys[i]] = "";
        }
        int gone = 0;
        foreach (MapMarker x in old)
        {
            if (matched.Contains(x)) continue;
            _doc.Markers.Remove(x);
            gone++;
        }
        foreach (string k in rec.Placed.Keys.Where(k => k.StartsWith("piece:") && !keys.Contains(k)).ToList()) rec.Placed.Remove(k);

        // the file's start points, pickups, lights ... (Quake entities, Blender names and lamps)
        var fresh = new List<(MapMarker M, string Key)>();
        foreach (MapMarker t in MeshImport.Things)
        {
            if (ThingMarker(t, at, yaw, scale, out _) is MapMarker m) fresh.Add((m, MeshImport.ThingKeys.GetValueOrDefault(t) ?? "?"));
        }
        string things = MergeThings(rec, fresh, adopt: !tracked);
        if (_picked != null && !_doc.Markers.Contains(_picked)) _picked = null;
        _hover = null;
        _markerVersion++;
        EndEdit(snap, v, false, "re-import " + file);
        NoteImports(stateBefore, before);
        Remesh();
        string pieceText = $"{pieces.Count - deleted} pieces ({changed} changed, {same} the same"
            + (added > 0 ? $", {added} new" : "") + (gone > 0 ? $", {gone} gone from the file" : "")
            + (deleted > 0 ? $", {deleted} you deleted left out" : "") + ")";
        Log.Info("MapMaker", $"reimport {group}: pieces {pieces.Count} changed {changed} same {same} new {added} gone {gone} deletedkept {deleted} styled {kept}; {things}");
        Say($"{file} re-imported: {pieceText}{(MeshImport.ImageLine.Length > 0 ? $" ({MeshImport.ImageLine})" : "")}{(kept > 0 ? $", your look kept on {kept}" : "")}; {things}"
            + (HasImports ? " Publishing asks the rights statement again for it." : "") + licenceNote, 12);
    }

    void ReimportArena(string group)
    {
        string room = group[6..];
        (List<MapMarker> markers, string? refused) = MapElements.ArenaBase(room);
        if (refused != null || markers.Count == 0)
        {
            Say($"{MapElements.RoomLabel(room)}: {refused ?? "nothing to read"}", 6);
            return;
        }
        MapImport? rec = _doc.Imports?.FirstOrDefault(i => i.Group == group);
        bool tracked = rec != null;
        List<string> keys = ArenaKeys(markers);
        // where the arena stands now: its whole-room element (moved or turned with Tab) against where the game has it
        MapMarker anchor = markers[0];
        MapMarker? elem = _doc.Markers.FirstOrDefault(x => x.Src == group + "|room")
            ?? _doc.Markers.FirstOrDefault(x => x.Kind == MapMarker.Element && x.Room == room && x.Part == null);
        Vector3 a = new(anchor.X, anchor.Y, anchor.Z), e = elem != null ? new Vector3(elem.X, elem.Y, elem.Z) : a;
        float turn = elem?.Yaw ?? 0;
        Quaternion q = Quaternion.FromAxisAngle(Vector3.UnitY, turn);
        Vector3 Move(float x, float y, float z) => Vector3.Transform(new Vector3(x, y, z) - a, q) + e;
        var fresh = new List<(MapMarker M, string Key)>();
        for (int i = 0; i < markers.Count; i++)
        {
            MapMarker m = markers[i];
            if (m.Kind == MapMarker.Object && m.ItemType == MapMarker.ObjDoor && !MapMarker.DoorsInEditor) continue;   // doors: adventure, later
            if (turn != 0 || e != a)   // the arena moved or turned: its things go with it
            {
                Vector3 p = Move(m.X, m.Y, m.Z), t = Move(m.TX, m.TY, m.TZ);
                (m.X, m.Y, m.Z, m.TX, m.TY, m.TZ) = (p.X, p.Y, p.Z, t.X, t.Y, t.Z);
                m.Yaw = m.Kind == MapMarker.Element ? turn : ((m.Yaw - turn) % MathF.Tau + MathF.Tau) % MathF.Tau;
            }
            fresh.Add((m, keys[i]));
        }
        string? before = ImportsText();
        int stateBefore = _state;
        (byte[]? snap, long v) = BeginEdit(false);
        rec ??= NewImport(group, room, "arena", a, 0, 1);
        if (!tracked && elem != null)
        {
            // an arena started before records were kept: its element is the base
            elem.Src = group + "|room";
            rec.Placed["room"] = MapImport.Fingerprint(fresh.First(f => f.Key == "room").M);
        }
        string things = MergeThings(rec, fresh, adopt: !tracked);
        if (_picked != null && !_doc.Markers.Contains(_picked)) _picked = null;
        _hover = null;
        _markerVersion++;
        EndEdit(snap, v, false, "re-import " + MapElements.RoomLabel(room));
        NoteImports(stateBefore, before);
        Remesh();
        Log.Info("MapMaker", $"reimport {group}: {things}");
        Say($"{MapElements.RoomLabel(room)} re-imported from the game: {things}", 12);
    }

    // the file's things merged into the map (see the top); adopt = an untracked import: take over a map marker of the same
    // kind standing within a unit of where the thing would go. Returns the summary for the message
    string MergeThings(MapImport rec, List<(MapMarker M, string Key)> fresh, bool adopt)
    {
        string prefix = rec.Group + "|";
        var current = new Dictionary<string, MapMarker>();
        foreach (MapMarker x in _doc.Markers)
        {
            // the import's things (its pieces are matched by ReimportMesh)
            if (x.Kind != MapMarker.Mesh && x.Src != null && x.Src.StartsWith(prefix, StringComparison.Ordinal)) current.TryAdd(SrcKey(x), x);
        }
        int updated = 0, same = 0, keptEdits = 0, added = 0, deleted = 0, leftOut = 0, full = 0, removed = 0, untied = 0, adopted = 0;
        var freshKeys = new HashSet<string>(fresh.Select(f => f.Key));
        foreach ((MapMarker m, string key) in fresh)
        {
            if (current.TryGetValue(key, out MapMarker? cur))
            {
                string? was = rec.Placed.GetValueOrDefault(key);
                string now = MapImport.Fingerprint(cur), next = MapImport.Fingerprint(m);
                if (was != null && was.Length > 0 && now == was)
                {
                    if (next == now) same++;
                    else
                    {
                        // left as it came: the file's new version, keeping its id, links and layer
                        MapMarker n = m.Clone();
                        (n.Id, n.Link, n.Layer, n.Src) = (cur.Id, cur.Link, cur.Layer, cur.Src);
                        if (n.Kind == MapMarker.Element) (n.Room, n.Part) = (cur.Room, cur.Part);
                        _doc.Markers[_doc.Markers.IndexOf(cur)] = n;
                        if (_picked == cur) _picked = n;
                        updated++;
                    }
                    rec.Placed[key] = next;
                }
                else keptEdits++;
                continue;
            }
            if (adopt)
            {
                MapMarker? near = _doc.Markers.Where(x => x.Src == null && x.Kind == m.Kind && (x.Kind is not (MapMarker.Item or MapMarker.Flag) || x.ItemType == m.ItemType)
                    && (x.Kind != MapMarker.Element || x.Room == m.Room)).OrderBy(x => (MarkerPos(x) - MarkerPos(m)).LengthSquared).FirstOrDefault();
                if (near != null && (MarkerPos(near) - MarkerPos(m)).Length < 1)
                {
                    near.Src = prefix + key;
                    string fp = MapImport.Fingerprint(near);
                    rec.Placed[key] = fp == MapImport.Fingerprint(m) ? fp : "~";   // not as the file has it: count it as yours
                    adopted++;
                    continue;
                }
            }
            if (rec.Placed.TryGetValue(key, out string? placedAs) && !_reimportRestore)
            {
                if (placedAs.Length == 0) leftOut++;   // never placed (past a limit when it came in)
                else deleted++;
                continue;
            }
            if (m.Kind == MapMarker.Element ? _doc.Markers.Count(x => x.Kind == MapMarker.Element) >= ElementMax : MarkFull(m))
            {
                full++;
                rec.Placed[key] = "";
                continue;
            }
            if (m.Kind == MapMarker.Object) m.Id = NextObjectId();
            m.Src = prefix + key;
            _doc.Markers.Add(m);
            rec.Placed[key] = MapImport.Fingerprint(m);
            added++;
        }
        foreach ((string key, MapMarker cur) in current)
        {
            if (freshKeys.Contains(key)) continue;
            // gone from the file: removed if it was as it came, else kept as yours (no longer tied to the import)
            if (rec.Placed.TryGetValue(key, out string? was) && was == MapImport.Fingerprint(cur))
            {
                _doc.Markers.Remove(cur);
                removed++;
            }
            else
            {
                cur.Src = null;
                untied++;
            }
        }
        foreach (string k in rec.Placed.Keys.Where(k => !k.StartsWith("piece:") && !freshKeys.Contains(k)).ToList()) rec.Placed.Remove(k);
        var parts = new List<string>();
        if (updated > 0) parts.Add($"{updated} updated from the file");
        if (same > 0) parts.Add($"{same} the same");
        if (keptEdits > 0) parts.Add($"{keptEdits} you changed kept");
        if (added > 0) parts.Add($"{added} new");
        if (adopted > 0) parts.Add($"{adopted} matched to yours");
        if (deleted > 0) parts.Add($"{deleted} you deleted left out");
        if (removed > 0) parts.Add($"{removed} gone from the file removed");
        if (untied > 0) parts.Add($"{untied} gone from the file but changed by you, kept");
        if (full > 0) parts.Add($"{full} past the map's limits");
        if (leftOut > 0) parts.Add($"{leftOut} still left out (past the map's limits when placed; \"brings back\" retries them)");
        return fresh.Count == 0 && current.Count == 0 ? "no start points, pickups or lights in it" : "things: " + (parts.Count == 0 ? "none" : string.Join(", ", parts));
    }
}
