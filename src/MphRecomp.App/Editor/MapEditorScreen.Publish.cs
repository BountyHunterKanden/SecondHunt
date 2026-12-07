using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MphRecomp.Arenas.Editor;

namespace MphRecomp.App;

// E10a PUBLISH (docs/MAP_EDITOR.md 9.1). The map maker edits a project (.shproj); FILE & PLAY > PUBLISH bakes it,
// optimizes it (MapOptimizer, each pass proved) and writes the public copy (MapPublish, mapmaker/public/<name>.shmap),
// signed with the project's creator key. "Play the public copy" plays that file, not the blocks. With ALLOW REMIX on the
// copy carries the project; "Open a remix" opens it as a new project (its own id and key, credited in BasedOn).
// PROJECTS switches between the .shproj files in the mapmaker folder (the open one is saved first); NEW MAP starts one.
public sealed partial class MapEditorScreen
{
    string ProjectFolder => Path.GetDirectoryName(_mapPath) ?? "";
    string PublicFolder => Path.Combine(ProjectFolder, "public");
    string PublicPath => Path.Combine(PublicFolder, MapPublish.SafeName(_doc.Name) + MapDocument.PublicExtension);

    // the host sets this before PLAY for "Play the public copy": CompileForPlay then builds the public file
    public bool PlayPublicNext;
    MapOptimizer.Report? _lastPublish;
    long _lastPublishBytes;
    int _projectIndex;
    List<string> _projectFiles = new();
    DateTime _projectScan;

    public string PublishSummary => _lastPublish == null
        ? (_doc.MapVersion > 0 ? $"version {_doc.MapVersion} published" : "not published yet")
        : $"v{_doc.MapVersion}: {_lastPublish.DrawnBefore} -> {_lastPublish.DrawnAfter} tris, {_lastPublish.CollisionBefore} -> {_lastPublish.CollisionAfter} collision, {_lastPublishBytes / 1024.0:0} KB";

    public bool AllowRemix => _doc.AllowRemix;

    public void ToggleAllowRemix()
    {
        // 9.2 C (owner 11-27 "On with a 2nd statement"): with imports, remix stays off until the second statement covers them
        if (!_doc.AllowRemix && HasImports && !MapLicence.RemixCovered(_doc))
        {
            Say("the map holds imports: tick \"The licence lets others change and reshare it\" first (only if it really does: GPL, share-alike)", 8);
            return;
        }
        _doc.AllowRemix = !_doc.AllowRemix;
        _settingsDirty = true;
        Say(_doc.AllowRemix ? "allow remix: ON (the next publish carries the project; anyone can open a remix of it)" : "allow remix: OFF (the next publish carries only the map as it plays)", 6);
    }

    // bakes, optimizes and writes the public copy; the project is saved with its new version
    public void Publish()
    {
        string? refuse = MissingFor(PlayMode) is string miss ? $"{PlayMode} needs {miss}" : null;
        if (!_doc.Markers.Any(m => m.Kind == MapMarker.Spawn)) refuse = "the map needs a start point (K places one)";
        refuse ??= CheckBeforePlay();
        if (refuse == "")
        {
            Log.Info("MapMaker", "publish: the CHECK list shows new warnings (publish again to go ahead)");
            return;
        }
        if (refuse != null)
        {
            Log.Info("MapMaker", "publish refused: " + refuse);
            Say("can't publish: " + refuse, 6);
            return;
        }
        int version = _doc.MapVersion;
        string? id = _doc.MapId, key = _doc.CreatorKey;
        _doc.MapVersion++;
        MapPublish.Result result;
        try
        {
            result = MapPublish.Publish(_doc, _textures, PublicFolder);
        }
        catch (MapGuard.Refused ex)
        {
            (_doc.MapVersion, _doc.MapId, _doc.CreatorKey) = (version, id, key);
            Log.Info("MapMaker", "publish refused: " + ex.Message);
            Say("can't publish: " + ex.Message, 10);
            return;
        }
        catch (Exception ex)
        {
            (_doc.MapVersion, _doc.MapId, _doc.CreatorKey) = (version, id, key);
            Log.Error("MapMaker", "publish failed: " + ex);
            Say("can't publish: " + ex.Message, 6);
            return;
        }
        Save();
        _lastPublish = result.Report;
        _lastPublishBytes = result.Bytes;
        long project = File.Exists(_mapPath) ? new FileInfo(_mapPath).Length : 0;
        Log.Info("MapMaker", $"published {result.Path} (map {_doc.MapId} v{_doc.MapVersion}{(_doc.AllowRemix ? ", remix allowed" : "")}): {result.Report}; "
            + $"{result.Bytes} bytes public, {project} bytes project, {result.Seconds:0.00} s");
        Console.WriteLine($"Map maker: published v{_doc.MapVersion}: {result.Report}; {result.Bytes} bytes ({result.Seconds:0.00} s)");
        string proof = result.Report.CollisionProved ? "" : $" (collision merge failed its proof, {result.Report.ProofFailed}: kept as it was)";
        Say($"published v{_doc.MapVersion} to public/{Path.GetFileName(result.Path)}: drawn {result.Report.DrawnBefore} -> {result.Report.DrawnAfter} triangles, "
            + $"collision {result.Report.CollisionBefore} -> {result.Report.CollisionAfter}{proof}, {result.Bytes / 1024.0:0} KB"
            + (Credits.Count > 0 ? $", {Credits.Count} credit line{(Credits.Count == 1 ? "" : "s")}" : ""), 10);
        if (Credits.Count > 0) Log.Info("MapMaker", $"published credits: {string.Join(" | ", Credits)}");
    }

    // the public copy -> the room's files (null: no copy or a bad one, the reason in the status line)
    string? CompilePublic(string folder, bool bots)
    {
        string path = PublicPath;
        if (!File.Exists(path))
        {
            Say("no public copy yet: FILE & PLAY > Publish the map first", 6);
            return null;
        }
        try
        {
            var clock = System.Diagnostics.Stopwatch.StartNew();
            MapPublish.Loaded map = MapPublish.Load(path);
            Log.Info("MapMaker", $"public copy {path}: map {map.Info.MapId} v{map.Info.MapVersion}, signed by {map.Creator} (valid), "
                + $"{map.Baked.Drawn.Count} triangles, {map.Baked.Collision.Count} collision polygons{(map.HasProject ? ", carries the project" : "")}");
            string room = MapPublish.Compile(map, folder, _textures, bots);
            LastCompileSeconds = clock.Elapsed.TotalSeconds;
            Say($"playing the public copy v{map.Info.MapVersion} (signed, {map.Baked.Drawn.Count} triangles)", 5);
            return room;
        }
        catch (Exception ex)
        {
            Log.Error("MapMaker", "public copy: " + ex);
            Say("can't play the public copy: " + ex.Message, 6);
            return null;
        }
    }

    // the public copy's project as a new project beside this one (this one saved first)
    public void OpenRemix(string? path = null)
    {
        path ??= PublicPath;
        if (!File.Exists(path))
        {
            Say("no public copy to remix yet: publish the map first", 6);
            return;
        }
        MapDocument? remix;
        try
        {
            remix = MapPublish.Remix(path);
        }
        catch (Exception ex)
        {
            Log.Error("MapMaker", "remix: " + ex);
            Say("can't open a remix: " + ex.Message, 6);
            return;
        }
        if (remix == null)
        {
            Say("that public copy doesn't allow remixing (its maker left ALLOW REMIX off)", 6);
            return;
        }
        string target = FreeProjectPath(MapPublish.SafeName(remix.Name));
        try
        {
            remix.Save(target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Say("can't save the remix: " + ex.Message, 6);
            return;
        }
        Log.Info("MapMaker", $"remix of {path} opened as {target} (based on: {string.Join("; ", remix.BasedOn)})");
        SwitchProject(target, $"opened a remix: {Path.GetFileName(target)} (based on {remix.BasedOn[^1]})");
    }

    // FILE & PLAY > New map (owner 2026-11-26): a new project on the starter floor beside this one (this one saved first).
    // Named "New map", "New map 2" ... with neither its project nor its public copy taken, since a public copy's file
    // is named for the map's name; it keeps this map's author.
    public void NewProject()
    {
        string name = "New map", target = "";
        for (int k = 1; ; k++)
        {
            name = k == 1 ? "New map" : $"New map {k}";
            target = Path.Combine(ProjectFolder, MapPublish.SafeName(name) + MapDocument.Extension);
            if (!File.Exists(target) && !File.Exists(Path.Combine(PublicFolder, MapPublish.SafeName(name) + MapDocument.PublicExtension))) break;
        }
        var doc = new MapDocument { Name = name, Author = _doc.Author };
        try
        {
            Directory.CreateDirectory(ProjectFolder);
            doc.Save(target);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Say("can't start a new map: " + ex.Message, 6);
            return;
        }
        Log.Info("MapMaker", $"new project {target}");
        SwitchProject(target, $"started a new map: {name} (FILE & PLAY > Projects goes back to the other one, saved)");
    }

    string FreeProjectPath(string name)
    {
        string path = Path.Combine(ProjectFolder, name + MapDocument.Extension);
        for (int k = 2; File.Exists(path); k++) path = Path.Combine(ProjectFolder, $"{name}-{k}{MapDocument.Extension}");
        return path;
    }

    // the open project saved (when changed), then another one opened with its own undo history (its .shundo) or none
    void SwitchProject(string path, string say)
    {
        if (Unsaved) Save();
        _mapPath = path;
        _doc = new MapDocument();
        LoadDocument();
        _undo.Clear();
        _redo.Clear();
        _savedState = _state;
        LoadHistory();   // its own undo steps from its last save, if any
        NoteNewerAutosave();
        _settingsDirty = false;
        _picked = null;
        _pickedIndex = -1;
        _aim = null;
        _markerVersion++;
        _meshedVersion = int.MinValue;
        _lastPublish = null;
        _autosaveScan = default;
        _projectScan = default;
        Say(say, 8);
    }

    List<string> ProjectFiles()
    {
        if ((DateTime.UtcNow - _projectScan).TotalSeconds < 1) return _projectFiles;
        _projectScan = DateTime.UtcNow;
        try
        {
            _projectFiles = Directory.Exists(ProjectFolder)
                ? Directory.GetFiles(ProjectFolder, "*" + MapDocument.Extension).OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList()
                : new();
        }
        catch (IOException)
        {
            _projectFiles = new();
        }
        if (!_projectFiles.Contains(_mapPath, StringComparer.OrdinalIgnoreCase)) _projectFiles.Insert(0, _mapPath);
        _projectIndex = _projectFiles.FindIndex(f => string.Equals(f, _mapPath, StringComparison.OrdinalIgnoreCase));
        return _projectFiles;
    }

    List<string> ProjectNames() => ProjectFiles().Select(f => Path.GetFileNameWithoutExtension(f)
        + (string.Equals(f, _mapPath, StringComparison.OrdinalIgnoreCase) ? "  (open)" : "")).ToList();

    void ChooseProject(int index)
    {
        List<string> files = ProjectFiles();
        if (index < 0 || index >= files.Count || string.Equals(files[index], _mapPath, StringComparison.OrdinalIgnoreCase)) return;
        SwitchProject(files[index], $"opened the project {Path.GetFileNameWithoutExtension(files[index])} (the other one saved)");
    }
}
