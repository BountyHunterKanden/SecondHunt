using System.Collections.Generic;
using System.IO;
using System.Linq;
using MphRecomp.Arenas.Editor;

namespace MphRecomp.App;

// The converted-element publish guard (owner 2026-11-28 [927d4f94]: "go with your pick": a map with a game element
// converted to blocks is marked and PUBLISH refuses it; PLAY still works), tested in a scratch project of its own as
// joincheck (the script's elementguardcheck; needs the game imported for the element's triangles):
// - a stone pedestal placed and converted (its panel row): blocks made, the element gone, the map marked, MapLicence.Refusal
//   names it and points to Ctrl+Z and PLAY
// - Ctrl+Z: the element back, the mark gone, nothing refused; Ctrl+Y: converted and marked again
// - the mark is kept when the project is saved and opened again
public sealed partial class MapEditorScreen
{
    public List<string> ElementGuardCheck()
    {
        var log = new List<string>();
        int fails = 0;
        void Ok(bool c, string what)
        {
            log.Add((c ? "ok   " : "FAIL ") + what);
            if (!c) fails++;
        }
        string home = _mapPath;
        int gridWas = _gridIndex;
        string tmp = FreeProjectPath("elementguardcheck");
        new MapDocument { Name = "elementguardcheck", Author = _doc.Author }.Save(tmp);
        SwitchProject(tmp, "element guard check");
        _gridIndex = 2;
        _multi.Clear();

        MapElements.Starter st = MapElements.Starters.First(s => s.Label.StartsWith("Stone pedestal"));
        var el = new MapMarker { Kind = MapMarker.Element, Room = st.Room, Part = st.Node, X = 0, Y = 0, Z = -20 };
        _doc.Markers.Add(el);
        _markerVersion++;
        if (MapElements.Get(el) == null)
        {
            Ok(false, "the stone pedestal's triangles (is the game imported?)");
        }
        else
        {
            Ok(MapLicence.Refusal(_doc) == null && _doc.ConvertedElements == null, "placed, not converted: nothing refused, no mark");
            _doc.Imports = new List<MapImport> { new() { Group = "castle.glb", File = "castle.glb", Kind = "mesh", Converted = true } };   // rides undo beside the mark
            long w0 = _world.Version;
            int u0 = _undo.Count;
            PressElement(el, "Convert the element to blocks");
            Ok(_world.Version != w0 && !_doc.Markers.Contains(el) && _undo.Count == u0 + 1,
                $"converted: blocks made, the element gone, one undo step ({Status})");
            Ok(_doc.ConvertedElements is { Count: 1 } c && c[0] == "stone pedestal (Elder Passage)",
                $"the map is marked ({string.Join(", ", _doc.ConvertedElements ?? new List<string>())})");
            string? r = MapLicence.Refusal(_doc);
            Ok(r != null && r.Contains("stone pedestal (Elder Passage)") && r.Contains("Ctrl+Z") && r.Contains("PLAY"), $"PUBLISH refuses it ({r})");
            Undo();
            Ok(_doc.Markers.Any(m => m.Kind == MapMarker.Element) && (_doc.ConvertedElements?.Count ?? 0) == 0, "Ctrl+Z: the element back, the mark gone");
            Ok(_doc.Imports is { Count: 1 } ir && ir[0].Group == "castle.glb" && ir[0].Converted, "Ctrl+Z: the import records come back as they were");
            List<MapImport>? keep = _doc.Imports;
            _doc.Imports = null;   // (the test record would ask for the rights statement)
            Ok(MapLicence.Refusal(_doc) == null, "Ctrl+Z: nothing refused");
            _doc.Imports = keep;
            Redo();
            Ok(!_doc.Markers.Any(m => m.Kind == MapMarker.Element) && _doc.ConvertedElements is { Count: 1 } && MapLicence.Refusal(_doc) != null,
                "Ctrl+Y: converted and marked again");
            _doc.Save(tmp);
            Ok(MapDocument.Load(tmp) is { ConvertedElements.Count: 1 }, "the mark is kept when the project is saved and opened");
        }

        _picked = null;
        _selShape = null;
        _gridIndex = gridWas;
        _undo.Clear();
        _redo.Clear();
        _savedState = _state;
        SwitchProject(home, "element guard check done");
        foreach (string f in Directory.GetFiles(Path.GetDirectoryName(tmp)!, Path.GetFileNameWithoutExtension(tmp) + ".*")) File.Delete(f);
        log.Add(fails == 0 ? "elementguardcheck: all ok" : $"elementguardcheck: {fails} FAILED");
        Say(fails == 0 ? "element guard check: all ok" : $"element guard check: {fails} failed (see the log)", 6);
        return log;
    }
}
