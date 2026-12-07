using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using MphRecomp.Arenas.Editor;

namespace MphRecomp.App;

// Undo after reopening (owner 2026-11-26 "yes build it"): every save writes the newest undo and redo steps to
// <project>.shundo beside the .shproj, a zip of history.json (the steps' names, state ids and markers), one block snapshot
// per step (undo/N.bin, redo/N.bin: the blocks.bin format, so BlockWorld.Read upgrades old ones) and meshes.bin (the
// imported pieces those steps' mesh markers place). Opening the project (or switching to it) reads it back only when it
// was written with that exact .shproj (its SHA-256), so a map changed or replaced outside the editor never gets steps
// that don't belong to it. Leaving without saving keeps the last save's file, which matches the saved map.
public sealed partial class MapEditorScreen
{
    public const string UndoExtension = ".shundo";
    const int HistoryKeep = 100;                  // steps kept each way (the session keeps HistoryMax)
    const long HistoryKeepBytes = 32L << 20;      // raw snapshot bytes kept each way
    const int HistoryFileVersion = 1;
    string HistoryPath => Path.ChangeExtension(_mapPath, UndoExtension);

    internal sealed class HistoryFile
    {
        public int Version { get; set; } = HistoryFileVersion;
        public string Project { get; set; } = "";     // the saved .shproj's SHA-256 (hex)
        public int State { get; set; }
        public int NextState { get; set; }
        public List<HistoryStep> Undo { get; set; } = new();   // oldest first, as _undo
        public List<HistoryStep> Redo { get; set; } = new();   // the next redo last, as _redo
    }

    internal sealed class HistoryStep
    {
        public string Name { get; set; } = "";
        public int State { get; set; }
        public List<MapMarker> Markers { get; set; } = new();
    }

    static string FileHash(string path) => Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path)));

    // the newest steps of a list (its end), as many as HistoryKeep and HistoryKeepBytes allow
    static List<(byte[] Blocks, int State, List<MapMarker> Markers, string Name)> Newest(List<(byte[] Blocks, int State, List<MapMarker> Markers, string Name)> list)
    {
        int from = list.Count;
        long bytes = 0;
        while (from > 0 && list.Count - from < HistoryKeep && bytes + list[from - 1].Blocks.Length <= HistoryKeepBytes)
        {
            from--;
            bytes += list[from].Blocks.Length;
        }
        return list.GetRange(from, list.Count - from);
    }

    // after the map is saved: the undo file beside it (none when there's nothing to undo or redo)
    void SaveHistory()
    {
        string path = HistoryPath, temp = path + ".tmp";
        try
        {
            if (_undo.Count == 0 && _redo.Count == 0)
            {
                if (File.Exists(path)) File.Delete(path);
                return;
            }
            var clock = Stopwatch.StartNew();
            var undo = Newest(_undo);
            var redo = Newest(_redo);
            var file = new HistoryFile
            {
                Project = FileHash(_mapPath),
                State = _state,
                NextState = _nextState,
                Undo = undo.Select(s => new HistoryStep { Name = s.Name, State = s.State, Markers = s.Markers }).ToList(),
                Redo = redo.Select(s => new HistoryStep { Name = s.Name, State = s.State, Markers = s.Markers }).ToList(),
            };
            var pieces = undo.Concat(redo).SelectMany(s => s.Markers).Where(m => m.Kind == MapMarker.Mesh)
                .Select(m => MeshImport.Get(m)).OfType<MeshImport.Piece>().DistinctBy(p => p.Key).ToList();
            long raw = 0;
            using (FileStream f = File.Create(temp))
            using (var zip = new ZipArchive(f, ZipArchiveMode.Create))
            {
                using (Stream s = zip.CreateEntry("history.json", CompressionLevel.Fastest).Open()) JsonSerializer.Serialize(s, file);
                void Blocks(string dir, List<(byte[] Blocks, int State, List<MapMarker> Markers, string Name)> steps)
                {
                    for (int i = 0; i < steps.Count; i++)
                    {
                        using Stream s = zip.CreateEntry($"{dir}/{i}.bin", CompressionLevel.Fastest).Open();
                        s.Write(steps[i].Blocks);
                        raw += steps[i].Blocks.Length;
                    }
                }
                Blocks("undo", undo);
                Blocks("redo", redo);
                if (pieces.Count > 0)
                {
                    using Stream s = zip.CreateEntry("meshes.bin", CompressionLevel.Fastest).Open();
                    MeshImport.Write(s, pieces);
                }
            }
            File.Move(temp, path, overwrite: true);
            Log.Info("MapMaker", $"undo history saved: {undo.Count} undo + {redo.Count} redo steps, {raw / 1024} KB of blocks -> {new FileInfo(path).Length / 1024} KB {Path.GetFileName(path)} in {clock.ElapsedMilliseconds} ms");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            try { File.Delete(temp); } catch (Exception) { }
            Log.Warn("MapMaker", $"can't save the undo history: {ex.Message}");
            Say("saved (the undo history couldn't be saved: " + ex.Message + ")", 6);
        }
    }

    // after the project is opened: its saved undo and redo steps, when they belong to this exact file
    void LoadHistory()
    {
        string path = HistoryPath;
        if (!File.Exists(path) || !File.Exists(_mapPath)) return;
        try
        {
            using FileStream f = File.OpenRead(path);
            using var zip = new ZipArchive(f, ZipArchiveMode.Read);
            HistoryFile? file;
            using (Stream s = (zip.GetEntry("history.json") ?? throw new InvalidDataException("no history.json")).Open())
                file = JsonSerializer.Deserialize<HistoryFile>(s);
            if (file == null || file.Version > HistoryFileVersion) throw new InvalidDataException("from a newer SECOND HUNT");
            if (!string.Equals(file.Project, FileHash(_mapPath), StringComparison.OrdinalIgnoreCase))
            {
                Log.Info("MapMaker", $"{Path.GetFileName(path)} was saved with another version of the map: not used");
                return;
            }
            if (zip.GetEntry("meshes.bin") is { } meshes)
            {
                using Stream s = meshes.Open();
                MeshImport.Read(s);
            }
            List<(byte[] Blocks, int State, List<MapMarker> Markers, string Name)> Steps(string dir, List<HistoryStep> steps)
            {
                var list = new List<(byte[] Blocks, int State, List<MapMarker> Markers, string Name)>(steps.Count);
                for (int i = 0; i < steps.Count; i++)
                {
                    ZipArchiveEntry e = zip.GetEntry($"{dir}/{i}.bin") ?? throw new InvalidDataException($"no {dir}/{i}.bin");
                    using var m = new MemoryStream();
                    using (Stream s = e.Open()) s.CopyTo(m);
                    byte[] blocks = m.ToArray();
                    m.Position = 0;
                    if (BlockWorld.Read(m) == null) throw new InvalidDataException($"bad {dir}/{i}.bin");   // undo would fail on it
                    list.Add((blocks, steps[i].State, steps[i].Markers ?? new(), steps[i].Name ?? ""));
                }
                return list;
            }
            var undo = Steps("undo", file.Undo ?? new());
            var redo = Steps("redo", file.Redo ?? new());
            _undo.Clear();
            _undo.AddRange(undo);
            _redo.Clear();
            _redo.AddRange(redo);
            int top = undo.Concat(redo).Select(s => s.State).DefaultIfEmpty(0).Max();
            _nextState = Math.Max(_nextState, Math.Max(Math.Max(file.NextState, file.State), top));
            _state = file.State;
            _savedState = _state;
            _lastWheelEdit = -1;
            Log.Info("MapMaker", $"undo history loaded: {undo.Count} undo + {redo.Count} redo steps from {Path.GetFileName(path)}");
            if (undo.Count > 0 || redo.Count > 0) Say($"undo history kept from last time: {undo.Count} undo / {redo.Count} redo (Ctrl+Z)", 5);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException or EndOfStreamException)
        {
            Log.Warn("MapMaker", $"can't read {Path.GetFileName(path)} ({ex.Message}): starting with no undo history");
        }
    }
}
