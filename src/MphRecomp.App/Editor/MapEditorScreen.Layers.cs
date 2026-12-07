using System;
using System.Collections.Generic;
using System.Linq;
using MphRecomp.Arenas.Editor;

namespace MphRecomp.App;

// Map maker survey batch 2 (docs/MAP_EDITOR.md 10d): object layers, with hide and lock (OBJECTS > LAYERS). Every object is
// on a layer (MapMarker.Layer; 0 = Main); new objects go on the chosen one. A hidden layer's objects aren't drawn, aimed at
// or picked; a locked layer's are drawn but can't be picked, moved or deleted, and area copies / deletes leave them. Both
// are for the editor only: the map plays and publishes every layer. Blocks aren't on layers (they stay the map's base).
public sealed partial class MapEditorScreen
{
    int _layer;                                   // the layer new objects go on
    const int LayerMax = 16;

    MapLayer? LayerAt(int i) => _doc.Layers != null && i >= 0 && i < _doc.Layers.Count ? _doc.Layers[i] : null;

    // drawn and aimed at (its layer isn't hidden)
    bool Shown(MapMarker m) => LayerAt(m.Layer) is not { Hidden: true };

    // drawn and free to pick, move or delete
    bool Free(MapMarker m) => LayerAt(m.Layer) is not ({ Hidden: true } or { Locked: true });

    bool AnyHidden => _doc.Layers?.Any(l => l.Hidden) == true;

    public int LayerCount => Math.Max(1, _doc.Layers?.Count ?? 0);

    // the layer list, made on first use with Main first
    List<MapLayer> LayerList()
    {
        _doc.Layers ??= new();
        if (_doc.Layers.Count == 0) _doc.Layers.Add(new MapLayer { Name = "Main" });
        return _doc.Layers;
    }

    public string LayerName(int i) => LayerAt(i)?.Name is { Length: > 0 } n ? n : i == 0 ? "Main" : $"Layer {i + 1}";

    List<string> LayerNames() => Enumerable.Range(0, LayerCount).Select(i =>
    {
        MapLayer? l = LayerAt(i);
        int n = _doc.Markers.Count(m => m.Layer == i);
        return $"{LayerName(i)}  ({n} object{(n == 1 ? "" : "s")}{(l?.Hidden == true ? ", hidden" : "")}{(l?.Locked == true ? ", locked" : "")})";
    }).ToList();

    void ChooseLayer(int index)
    {
        _layer = Math.Clamp(index, 0, LayerCount - 1);
        Say($"new objects go on layer {LayerName(_layer)}{(LayerAt(_layer)?.Hidden == true ? " (hidden: they won't show until you show it)" : "")}");
    }

    public string LayerHiddenText => LayerAt(_layer)?.Hidden == true ? "HIDDEN" : "shown";
    public string LayerLockedText => LayerAt(_layer)?.Locked == true ? "LOCKED" : "free";

    void LayersChanged()
    {
        _settingsDirty = true;
        _meshedVersion = -1;                       // hidden shapes / decals / imports leave the drawn mesh
        if (_picked != null && !Free(_picked)) Deselect();
        _multi.RemoveWhere(m => !Free(m));
        if (_hover != null && !Shown(_hover)) _hover = null;
    }

    public void ToggleLayerHidden()
    {
        MapLayer l = LayerList()[_layer];
        l.Hidden = !l.Hidden;
        LayersChanged();
        int n = _doc.Markers.Count(m => m.Layer == _layer);
        Say($"layer {LayerName(_layer)} {(l.Hidden ? "hidden" : "shown")} ({n} object{(n == 1 ? "" : "s")}; hidden is for the editor only: PLAY and PUBLISH keep them)", 5);
    }

    public void ToggleLayerLocked()
    {
        MapLayer l = LayerList()[_layer];
        l.Locked = !l.Locked;
        LayersChanged();
        Say($"layer {LayerName(_layer)} {(l.Locked ? "locked: its objects can't be picked, moved or deleted" : "unlocked")}", 5);
    }

    public void ShowAllLayers()
    {
        if (_doc.Layers == null) return;
        foreach (MapLayer l in _doc.Layers) l.Hidden = false;
        LayersChanged();
        Say("every layer shown");
    }

    public void NewLayer()
    {
        List<MapLayer> list = LayerList();
        if (list.Count >= LayerMax)
        {
            Say($"that's the most layers a map can have ({LayerMax})");
            return;
        }
        list.Add(new MapLayer { Name = $"Layer {list.Count + 1}" });
        _layer = list.Count - 1;
        _settingsDirty = true;
        Say($"new layer {LayerName(_layer)}: new objects go on it (Rename it: OBJECTS > LAYERS)", 5);
    }

    public bool CanMoveToLayer => _picked != null;

    // the picked objects (Shift+click picks more) onto the chosen layer, one undo step
    public void MoveToLayer()
    {
        if (_picked == null)
        {
            Say("pick objects first (Tab, click; Shift+click more), then put them on this layer");
            return;
        }
        LayerList();
        List<MapMarker> picks = PickedAll();
        (byte[]? before, long v) = BeginEdit(false);
        foreach (MapMarker m in picks) m.Layer = _layer;
        _markerVersion++;
        EndEdit(before, v, false, "put on a layer");
        LayersChanged();
        Say($"{picks.Count} object{(picks.Count == 1 ? "" : "s")} put on layer {LayerName(_layer)}");
    }

    // the layer name being typed (OBJECTS > LAYERS > Rename), see TypeKey
    void RenameLayer(string text)
    {
        if (text == "") return;
        LayerList()[_layer].Name = text.Length > 24 ? text[..24] : text;
        _settingsDirty = true;
        Say($"layer renamed {LayerName(_layer)}");
    }

    public string LayerTypedValue => Typing == "layer" ? _typed + "_" : LayerName(_layer);

    // new objects (in the map now, not before this edit) go on the chosen layer
    void LayerNewMarks(HashSet<MapMarker>? before)
    {
        if (before == null) return;
        foreach (MapMarker m in _doc.Markers)
        {
            if (!before.Contains(m)) m.Layer = _layer;
        }
    }
}
