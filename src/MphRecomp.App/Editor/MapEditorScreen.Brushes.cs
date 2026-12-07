using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MphRecomp.Arenas.Editor;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// "Quake brushes as free solids", picked-area version (docs/MAP_EDITOR.md 4c; owner 2026-11-27 [c5ab3209] "Yes, build it",
// on: turn a picked area of an imported Quake map into editable free solids, kept under 512; not whole maps). With an
// area (F) over a Quake .map import, the import piece's panel row "Make the area's brushes free solids" reads the file
// again (MeshImport.ReadBrushes) and:
// - every brush wholly inside the area's region (ConvertRegion: the 3D box, or the rectangle and all behind its face)
//   whose faces are all plain walls becomes a free solid where the import draws it, each face painted as its piece is
//   (the piece's own texture / surface / grip if you changed them, else its material's);
// - those brushes' faces are cut out of the import's pieces (a new piece each, the same name, so re-import still matches
//   it; a piece left with nothing is taken out), so nothing is drawn or collides twice;
// - left as they were, and counted in the message: brushes crossing the area's edge, clip / sky / liquid / tool brushes,
//   ones with more than SolidMesher.FacesMax faces or that don't close.
// Refused with nothing changed: no area, not a Quake .map import, the file not in the import folder, none inside, or the
// map would pass SolidMax free solids. One undo step; the import stays credited (MapImport.Converted, as a block convert).
// Re-importing the file brings the cut faces back (its pieces are matched by name): delete the solids first.
public sealed partial class MapEditorScreen
{
    const double BrushOnEps = 2e-3;   // a triangle's middle this near a converted brush's surface is that brush's face

    // a Quake .map import with an area out: the panel shows the row
    bool CanBrushesInArea(MapMarker m) => CanConvertInArea && m.Kind == MapMarker.Mesh && BrushFile(m) is string f
        && f.EndsWith(".map", StringComparison.OrdinalIgnoreCase);

    // the import's file name (as Reimport finds it)
    string? BrushFile(MapMarker m)
    {
        if (m.Room == null) return null;
        MapImport? rec = _doc.Imports?.FirstOrDefault(i => i.Group == m.Room);
        int hash = m.Room.LastIndexOf(" #", StringComparison.Ordinal);
        return rec?.File ?? (hash > 0 ? m.Room[..hash] : m.Room);
    }

    // the script's brushsolids (the picked piece) and the panel row
    public void BrushesInArea(MapMarker m)
    {
        if (!ConvertRegion(out var box, out _))
        {
            Say("brushes to free solids: drag an area (F) over the part of the import to make editable first (Alt+wheel: an exact 3D box)", 6);
            return;
        }
        string? file = BrushFile(m);
        if (m.Kind != MapMarker.Mesh || file == null || !file.EndsWith(".map", StringComparison.OrdinalIgnoreCase))
        {
            Say("brushes to free solids: only for a Quake .map import (other files keep no brushes)", 6);
            return;
        }
        string path = Path.Combine(MeshFolder, file);
        if (!File.Exists(path))
        {
            Say($"{file} isn't in the map's import folder ({MeshFolder}): it's read again for its brushes", 8);
            return;
        }
        List<MeshImport.QuakeBrush> brushes;
        try
        {
            brushes = MeshImport.ReadBrushes(path);
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or FormatException)
        {
            Say($"can't read {file}: {ex.Message}", 6);
            return;
        }
        Vector3 lo = BlockWorld.ToWorld(box.Min), hi = BlockWorld.ToWorld(box.Max);
        const float Tol = 1e-3f;
        Vector3 W(Vector3d p) => MeshMesher.Place(m, SolidMesher.F(p));
        List<MapMarker> group = MeshGroup(m).ToList();
        int crossing = 0, special = 0, tooMany = 0, broken = 0;
        var made = new List<(MeshImport.QuakeBrush B, MapMarker S)>();
        foreach (MeshImport.QuakeBrush b in brushes)
        {
            Vector3 wlo = new(float.MaxValue), whi = new(float.MinValue);
            bool touches = false;
            foreach ((List<Vector3d> poly, _) in b.Faces)
            {
                foreach (Vector3d p in poly)
                {
                    Vector3 w = W(p);
                    wlo = Vector3.ComponentMin(wlo, w);
                    whi = Vector3.ComponentMax(whi, w);
                }
            }
            touches = wlo.X <= hi.X && whi.X >= lo.X && wlo.Y <= hi.Y && whi.Y >= lo.Y && wlo.Z <= hi.Z && whi.Z >= lo.Z;
            if (!touches) continue;
            bool within = wlo.X >= lo.X - Tol && whi.X <= hi.X + Tol && wlo.Y >= lo.Y - Tol && whi.Y <= hi.Y + Tol && wlo.Z >= lo.Z - Tol && whi.Z <= hi.Z + Tol;
            if (!within) { crossing++; continue; }
            if (!b.Plain) { special++; continue; }
            if (b.Faces.Count > SolidMesher.FacesMax) { tooMany++; continue; }
            var s = new MapMarker { Kind = MapMarker.Shape, ItemType = MapMarker.ShapeSolid, Faces = new List<SolidFace>() };
            foreach ((List<Vector3d> poly, string? mat) in b.Faces)
            {
                List<Vector3d> wp = poly.Select(p => SolidMesher.D(W(p))).ToList();
                Vector3d n = Vector3d.Zero;
                for (int k = 0; k < wp.Count; k++) n += Vector3d.Cross(wp[k], wp[(k + 1) % wp.Count]);
                if (n.Length < 1e-9) continue;
                SolidFace f = SolidMesher.FaceOn(wp[0], n);
                (f.Tex, f.Surf, f.Grip) = BrushPaint(group, b.Obj, mat!);
                s.Faces.Add(f);
            }
            if (s.Faces.Count < 4 || !SolidMesher.Normalize(s)) { broken++; continue; }
            made.Add((b, s));
        }
        string left = BrushLeft(crossing, special, tooMany, broken);
        if (made.Count == 0)
        {
            Say($"no brush of {file} lies wholly inside the area{left}", 8);
            return;
        }
        int have = SolidCount(_doc.Markers);
        if (have + made.Count > SolidMax)
        {
            Say($"that's {made.Count} brush{(made.Count == 1 ? "" : "es")}: with the map's {have} free solids that passes {SolidMax}, the most a map can have. Make the area smaller{left}", 8);
            return;
        }
        string? importsBefore = ImportsText();
        int stateBefore = _state;
        (byte[]? before, long v) = BeginEdit(false);
        foreach ((_, MapMarker s) in made) _doc.Markers.Add(s);
        int cut = CutBrushFaces(group, made.Select(x => x.B).ToList(), out int gone);
        if (MapLicence.Record(_doc, m.Room!) is MapImport rec && rec.Kind == "mesh") rec.Converted = true;   // 9.2 B: stays credited
        _multi.Clear();
        if (gone > 0 && _picked != null && !_doc.Markers.Contains(_picked)) (_picked, _pickedIndex) = (null, -1);
        _hover = null;
        _markerVersion++;
        EndEdit(before, v, false, "brushes to free solids");
        NoteImports(stateBefore, importsBefore);
        Say($"made {made.Count} free solid{(made.Count == 1 ? "" : "s")} from {file}'s brushes in the area ({cut:N0} of the import's triangles taken out"
            + (gone > 0 ? $", {gone} piece(s) left empty and removed" : "") + $"){left}. Ctrl+Z undoes", 9);
    }

    static string BrushLeft(int crossing, int special, int tooMany, int broken)
    {
        var parts = new List<string>();
        if (crossing > 0) parts.Add($"{crossing} crossing the area's edge");
        if (special > 0) parts.Add($"{special} clip / sky / liquid");
        if (tooMany > 0) parts.Add($"{tooMany} with more than {SolidMesher.FacesMax} faces");
        if (broken > 0) parts.Add($"{broken} that don't close");
        return parts.Count == 0 ? "" : $"; left in the import: {string.Join(", ", parts)}";
    }

    // a brush face's paint: the import piece it went into (object x material), its own texture / surface / grip if you
    // changed them, else its material's
    (int Tex, int? Surf, int? Grip) BrushPaint(List<MapMarker> group, string obj, string mat)
    {
        MapMarker? x = null;
        foreach (MapMarker g in group)
        {
            if (MeshImport.Get(g) is not MeshImport.Piece p || p.Material != mat) continue;
            if (p.Name == obj || p.Name.StartsWith(obj + " / ", StringComparison.Ordinal)) { x = g; break; }
            x ??= g;   // folded into "world" (a map with too many entities x textures): any piece of that material
        }
        (int tex, byte surf, _) = MeshImport.Material(mat, _textures);
        if (x != null && x.Tex != 0) tex = x.Tex;
        int? s = x != null && x.Surf != 0 ? x.Surf : surf != 0 ? surf : null;
        int? grip = x != null && x.Grip != 0 ? x.Grip : null;
        return (tex, s, grip);
    }

    // the converted brushes' faces cut out of the group's pieces: the triangles whose middle lies on one of them; a piece
    // keeps its name (re-import matches by name) under a new key; one left empty is taken out. Returns the triangles cut.
    int CutBrushFaces(List<MapMarker> group, List<MeshImport.QuakeBrush> done, out int gone)
    {
        int cut = 0;
        gone = 0;
        foreach (MapMarker x in group)
        {
            if (MeshImport.Get(x) is not MeshImport.Piece p) continue;
            float[] pos = p.Pos;
            int n = pos.Length / 9;
            var keep = new bool[n];
            int kept = 0;
            for (int t = 0; t < n; t++)
            {
                int i = t * 9;
                var mid = new Vector3d((pos[i] + pos[i + 3] + pos[i + 6]) / 3.0, (pos[i + 1] + pos[i + 4] + pos[i + 7]) / 3.0, (pos[i + 2] + pos[i + 5] + pos[i + 8]) / 3.0);
                keep[t] = !done.Any(b => MeshImport.OnBrush(b, mid, BrushOnEps));
                if (keep[t]) kept++;
            }
            if (kept == n) continue;
            cut += n - kept;
            if (kept == 0)
            {
                _doc.Markers.Remove(x);
                gone++;
                continue;
            }
            float[] np = new float[kept * 9];
            float[]? nuv = p.Uv != null ? new float[kept * 6] : null, ncol = p.Col != null ? new float[kept * 9] : null;
            for (int t = 0, k = 0; t < n; t++)
            {
                if (!keep[t]) continue;
                Array.Copy(pos, t * 9, np, k * 9, 9);
                if (nuv != null) Array.Copy(p.Uv!, t * 6, nuv, k * 6, 6);
                if (ncol != null) Array.Copy(p.Col!, t * 9, ncol, k * 9, 9);
                k++;
            }
            MeshImport.Piece q = MeshImport.Make(p.Name, p.Material, np, nuv, ncol, p.Image);
            MeshImport.Register(q);
            x.Part = q.Key;
        }
        return cut;
    }
}
