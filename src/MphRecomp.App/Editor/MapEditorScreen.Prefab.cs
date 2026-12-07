using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MphRecomp.Arenas.Editor;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// Q8 prefabs (docs/MAP_EDITOR.md section 10b): Ctrl+G saves the copy (blocks and objects, as Ctrl+C took them, turned and
// stretched as they are now) as a named .shprefab in the prefabs folder beside the map; EDIT > PREFABS > Prefab lists the
// Hunters-size kit's ready pieces (door walls, a corridor, a room shell, a ramp, steps) and the saved ones, and picking one
// puts it on the clipboard, so Ctrl+V pastes it and every copy tool works on it (turn, mirror, stretch, bigger / smaller).
public sealed partial class MapEditorScreen
{
    int _prefabIndex;
    List<string> _prefabFiles = new();
    DateTime _prefabScan;

    string PrefabFolder => Path.Combine(Path.GetDirectoryName(_mapPath) ?? "", "prefabs");

    // the saved prefabs' files, looked up again at most once a second (the menu asks every frame)
    List<string> PrefabFiles()
    {
        if ((DateTime.UtcNow - _prefabScan).TotalSeconds < 1) return _prefabFiles;
        _prefabScan = DateTime.UtcNow;
        try
        {
            _prefabFiles = Directory.Exists(PrefabFolder)
                ? Directory.GetFiles(PrefabFolder, "*" + MapPrefab.Extension).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList()
                : new();
        }
        catch (IOException)
        {
            _prefabFiles = new();
        }
        return _prefabFiles;
    }

    List<string> PrefabNames() => MapPrefab.Kit().Select(p => "kit: " + p.Name)
        .Concat(PrefabFiles().Select(f => "saved: " + Path.GetFileNameWithoutExtension(f))).ToList();

    void ChoosePrefab(int index)
    {
        _prefabIndex = index;
        IReadOnlyList<MapPrefab> kit = MapPrefab.Kit();
        MapPrefab p;
        if (index < kit.Count) p = kit[index];
        else
        {
            List<string> files = PrefabFiles();
            if (index - kit.Count >= files.Count) return;
            try
            {
                p = MapPrefab.Load(files[index - kit.Count]);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException or UnauthorizedAccessException)
            {
                Say($"can't read that prefab: {ex.Message}", 5);
                return;
            }
        }
        (_clip, _clipBase, _clipK, _clipG) = (p.Clip, p.Clip, Vector3i.One, p.Grid);
        _clipMarksBase = _clipMarks = p.Marks.Select(m => new ClipMark(m.M.Clone(), new Vector3(m.AX, m.AY, m.AZ), new Vector3(m.BX, m.BY, m.BZ))).ToList();
        _objClip = null;
        string scale = Grids[_gridIndex] == p.Grid ? "" : $" (at {SizeText(Grids[_gridIndex])} cells: it was made on {SizeText(p.Grid)})";
        Say($"{p.Name}: {p.Clip.Dims.X} x {p.Clip.Dims.Y} x {p.Clip.Dims.Z}{ObjectsText(p.Marks.Count)}, aim at a face and Ctrl+V to paste{scale}", 6);
    }

    // Ctrl+G: name the copy (copying the area or the aimed block first when nothing is copied); Enter saves it
    public bool StartPrefabSave()
    {
        if (_clip == null)
        {
            if (_objClip != null)
            {
                Say("a prefab is a block copy: select an area with F (with the object on it) and Ctrl+G");
                return false;
            }
            CopyBlocks(false);
            if (_clip == null) return false;
        }
        StartTyping("prefab", keep: false);
        int n = PrefabFiles().Count + 1;
        while (File.Exists(Path.Combine(PrefabFolder, MapPrefab.FileNameOf($"prefab {n}")))) n++;
        _typed = $"prefab {n}";
        Say("name the prefab: Enter = save it, Esc = cancel, Backspace = rub out", 8);
        return true;
    }

    void SavePrefab(string name)
    {
        if (_clip == null) return;
        name = name == "" ? "prefab" : name;
        var p = new MapPrefab
        {
            Name = name, Grid = _clipG, Clip = _clip,
            Marks = _clipMarks.Select(cm => new PrefabMark
            {
                M = cm.M.Clone(), AX = cm.At.X, AY = cm.At.Y, AZ = cm.At.Z, BX = cm.To.X, BY = cm.To.Y, BZ = cm.To.Z,
            }).ToList(),
        };
        string path = Path.Combine(PrefabFolder, MapPrefab.FileNameOf(name));
        try
        {
            p.Save(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Say($"prefab not saved: {ex.Message}", 5);
            return;
        }
        _prefabScan = default;
        int at = PrefabNames().IndexOf("saved: " + Path.GetFileNameWithoutExtension(path));
        if (at >= 0) _prefabIndex = at;
        Log.Info("MapMaker", $"prefab saved: {path} ({_clip.Dims.X} x {_clip.Dims.Y} x {_clip.Dims.Z}, {p.Marks.Count} objects)");
        Say($"prefab \"{name}\" saved ({_clip.Dims.X} x {_clip.Dims.Y} x {_clip.Dims.Z}{ObjectsText(p.Marks.Count)}): EDIT > PREFABS lists it", 6);
    }
}
