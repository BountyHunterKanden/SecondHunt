using System.Collections.Generic;
using System.IO;
using System.Linq;
using MphRecomp.Arenas.Editor;

namespace MphRecomp.App;

// 9.2 licence safeguards (docs/MAP_EDITOR.md 9.2, owner 2026-11-27 [48a0a7d1]; built). A map with imported
// geometry (a Blender / Quake import, shown, hidden or converted to blocks: MapLicence.ImportGroups) publishes only after
// the maker's rights statement and a source / permission line (FILE & PLAY > PUBLISH); a new or re-imported file asks
// again. ALLOW REMIX on such a map needs a second statement, and is turned off when a new import comes in. Each import has
// a licence line (a same-name .txt beside the file fills it; the import's panel types it). The checks themselves are in
// Core (MapLicence.Refusal, run by MapPublish.Publish), so a script or a fork of this screen meets them too.
public sealed partial class MapEditorScreen
{
    string? _licenceGroup;   // the import whose licence line is being typed

    public bool HasImports => MapLicence.HasImports(_doc);

    // (short values: the FILE & PLAY panel sizes its text to its widest row; the full words are in the messages)
    public string RightsValue => !HasImports ? "no imports"
        : _doc.Rights is MapRights r && MapLicence.ImportGroups(_doc).All(r.Groups.Contains) ? "yes" : "NOT YET";

    public string RightsSourceValue => Typing == "rights" ? Tail(_typed, 28) + "_"
        : !HasImports ? "no imports" : MapLicence.Clean(_doc.Rights?.Source, MapLicence.LineMax) is { Length: > 0 } s ? (s.Length > 28 ? s[..28] + "..." : s) : "NOT YET";

    static string Tail(string s, int n) => s.Length > n ? "..." + s[^n..] : s;

    public string RemixRightsValue => !HasImports ? "no imports" : MapLicence.RemixCovered(_doc) ? "yes" : "no";

    // A: "I made this or have permission to share it" for every import now in the map (click again to take it back)
    public void ToggleRights()
    {
        List<string> groups = MapLicence.ImportGroups(_doc);
        if (groups.Count == 0)
        {
            Say("the map has no imports: the statement is only asked for maps with imported geometry", 6);
            return;
        }
        _doc.Rights ??= new MapRights();
        if (groups.All(_doc.Rights.Groups.Contains))
        {
            _doc.Rights.Groups.Clear();
            _settingsDirty = true;
            Say("statement taken back: the map can't be published until you make it again", 6);
            return;
        }
        _doc.Rights.Groups = groups.ToList();
        _settingsDirty = true;
        Say($"\"{MapLicence.Statement}\" for {groups.Count} import{(groups.Count == 1 ? "" : "s")}"
            + (MapLicence.Clean(_doc.Rights.Source, MapLicence.LineMax).Length == 0 ? ". Now type where it comes from (Source / permission)" : ""), 8);
    }

    public void StartRightsSource()
    {
        if (!HasImports)
        {
            Say("the map has no imports: no source line is needed", 5);
            return;
        }
        Typing = "rights";
        _typed = _doc.Rights?.Source ?? "";
        Say("type where the imports come from and what lets you share them (\"my own work\", \"CC BY 4.0 from ...\", \"permission from ... by email\"): Enter = keep it, Esc = cancel", 10);
    }

    // C: the second statement, needed before ALLOW REMIX on a map with imports
    public void ToggleRemixRights()
    {
        List<string> groups = MapLicence.ImportGroups(_doc);
        if (groups.Count == 0)
        {
            Say("the map has no imports: remix needs no second statement", 5);
            return;
        }
        _doc.Rights ??= new MapRights();
        if (groups.All(_doc.Rights.RemixGroups.Contains))
        {
            _doc.Rights.RemixGroups.Clear();
            bool was = _doc.AllowRemix;
            _doc.AllowRemix = false;
            _settingsDirty = true;
            Say("second statement taken back" + (was ? ": allow remix is OFF" : ""), 6);
            return;
        }
        _doc.Rights.RemixGroups = groups.ToList();
        _settingsDirty = true;
        Say($"\"{MapLicence.RemixStatement}\" Now Allow remix can be turned on", 8);
    }

    // 9.2 F: the picked import's licence line, typed
    void StartLicence(MapMarker m)
    {
        if (m.Room == null) return;
        _licenceGroup = m.Room;
        Typing = "licence";
        _typed = MapLicence.Record(_doc, m.Room)?.Licence ?? "";
        Say($"type {m.Room}'s source / licence (\"CC BY 4.0, castle by Jane, from ...\"): Enter = keep it, Esc = cancel (a {Path.GetFileNameWithoutExtension(MapLicence.Record(_doc, m.Room)?.File ?? "file")}.txt beside the file fills it at import)", 10);
    }

    string LicenceOf(MapMarker m) => m.Room != null && MapLicence.Clean(MapLicence.Record(_doc, m.Room)?.Licence, MapLicence.LineMax) is { Length: > 0 } l
        ? (l.Length > 40 ? l[..40] + "..." : l) : "(none: click + type)";

    // Enter on the typed source / licence line (Settings.cs TypeKey)
    void TypedLicence(string field, string text)
    {
        text = MapLicence.Clean(text, MapLicence.LineMax);
        if (field == "rights")
        {
            _doc.Rights ??= new MapRights();
            _doc.Rights.Source = text;
            _settingsDirty = true;
            Say(text.Length == 0 ? "source line cleared: the map can't be published until it has one" : $"source / permission: {text}", 6);
            return;
        }
        MapImport? rec = _licenceGroup != null ? MapLicence.Record(_doc, _licenceGroup) : null;
        if (rec == null)
        {
            Say("that import has no record (placed before records were kept): re-import it first", 6);
            return;
        }
        rec.Licence = text.Length > 0 ? text : null;
        _settingsDirty = true;
        Say(text.Length == 0 ? $"{rec.Group}: licence line cleared" : $"{rec.Group}: {text}", 6);
    }

    // a new import (or a re-import of a changed file): its title and licence line read, the statements asked again for it,
    // and remix turned off until the second statement covers it. The message's extra words ("" for none)
    string NoteImportLicence(MapImport rec, string path, bool reimport)
    {
        rec.Title = MeshImport.QuakeTitle.Length > 0 ? MeshImport.QuakeTitle : null;
        string beside = MapLicence.LicenceBeside(path);
        if (beside.Length > 0) rec.Licence = beside;
        if (reimport && _doc.Rights != null)
        {
            _doc.Rights.Groups.Remove(rec.Group);
            _doc.Rights.RemixGroups.Remove(rec.Group);
        }
        string note = "";
        if (_doc.AllowRemix && !MapLicence.RemixCovered(_doc))
        {
            _doc.AllowRemix = false;
            note += " Allow remix is now OFF (a map with imports needs the second statement first).";
        }
        if (MapLicence.IdLevel(rec.File, rec.Title ?? rec.Credit) is MapLicence.IdLevelInfo id)
        {
            note += id.Game == 1 && rec.File.EndsWith(".map", System.StringComparison.OrdinalIgnoreCase)
                ? $" This is id's {id.Name.ToUpperInvariant()} from the GPL source: it can be published with the GPL notice and remix on."
                : $" This is id's {id.Name.ToUpperInvariant()}: fine to play here, but it can't be published.";
        }
        else if (beside.Length > 0) note += $" Licence line from the .txt beside it: {beside}.";
        _settingsDirty = true;
        return note;
    }
}
