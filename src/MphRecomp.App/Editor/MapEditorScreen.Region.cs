using System.Collections.Generic;
using System.Linq;
using MphRecomp.Arenas.Editor;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// Survey batch 1 (docs/MAP_EDITOR.md 10d): convert only the part of an import inside the area to blocks. A whole convert
// (Mesh.cs ConvertMesh, Element.cs ConvertElement) makes all of an import into blocks; this keeps to the area's box, so a
// big imported room can be made editable a corner at a time. BlockWorld.Convert takes the box as its clip: its inside test
// still counts every crossing along each ray, so a box through the middle of a closed room fills the way a whole convert
// would there.
public sealed partial class MapEditorScreen
{
    // the import group's solid triangles for a convert (water and pass-through pieces left out), with each piece's texture
    // (its own, else its material's) and surface; done gets the pieces used
    List<BlockWorld.SourceTri> MeshSourceTris(MapMarker m, List<MapMarker>? done)
    {
        var tris = new List<BlockWorld.SourceTri>();
        foreach (MapMarker x in MeshGroup(m))
        {
            if (x.Off || MeshImport.Get(x) is not MeshImport.Piece p) continue;
            (int matTex, byte matSurf, int flags) = MeshImport.Material(p.Material, _textures);
            if ((flags & (MeshImport.FlagNoClip | MeshImport.FlagWater)) != 0) continue;
            int tex = x.Tex != 0 ? x.Tex : matTex;
            byte surf = x.Surf != 0 ? (byte)x.Surf : matSurf;
            float[] pos = p.Pos;
            for (int i = 0; i + 8 < pos.Length; i += 9)
            {
                tris.Add(new BlockWorld.SourceTri(MeshMesher.Place(x, new Vector3(pos[i], pos[i + 1], pos[i + 2])),
                    MeshMesher.Place(x, new Vector3(pos[i + 3], pos[i + 4], pos[i + 5])), MeshMesher.Place(x, new Vector3(pos[i + 6], pos[i + 7], pos[i + 8])),
                    tex, surf, (byte)x.Grip));
            }
            done?.Add(x);
        }
        return tris;
    }

    // the region a convert keeps to (steps, min inclusive / max exclusive) and its grid: the area's 3D box (Alt+wheel), or
    // with no depth set the area's rectangle and everything behind its face to the world's end (a floor area: all under
    // it; a wall area: all behind the wall). Never the side the face looks out to: the convert's inside test reads a game
    // room's air as solid in places (it counts crossings, and a room is only its inner surfaces), so an area reaching up
    // from a floor filled the room to its ceiling.
    bool ConvertRegion(out (Vector3i Min, Vector3i Max) box, out int g)
    {
        box = default;
        g = _areaG;
        if (!_hasArea || _dragging) return false;
        Vector3i min, max;
        if (_areaDepth != 0) DepthBox(out min, out max);
        else
        {
            (min, max) = (AreaMin, AreaMax3);
            if (_areaSide == 1) min[_areaAxis] = 0;
            else max[_areaAxis] = BlockWorld.Size - g;
        }
        box = (min, max + new Vector3i(g));
        return true;
    }

    public bool CanConvertInArea => _hasArea && !_dragging;

    // OBJECTS > Convert imports inside the area (only = the picked import's or element's panel button): every import
    // piece and game-arena element reaching into the region made into blocks there, at the area's grid. The imports stay;
    // one wholly inside the region is hidden / taken out, as a whole convert does. One undo step.
    public void ConvertInArea(MapMarker? only = null)
    {
        if (!ConvertRegion(out var box, out int g))
        {
            Say("convert in the area: drag an area (F) on the part to convert first: it takes what is behind the face (Alt+wheel: an exact 3D box)", 6);
            return;
        }
        Vector3 lo = BlockWorld.ToWorld(box.Min), hi = BlockWorld.ToWorld(box.Max);
        bool Touches(Vector3 a, Vector3 b) => a.X <= hi.X && b.X >= lo.X && a.Y <= hi.Y && b.Y >= lo.Y && a.Z <= hi.Z && b.Z >= lo.Z;
        bool Within(Vector3 a, Vector3 b) => a.X >= lo.X && b.X <= hi.X && a.Y >= lo.Y && b.Y <= hi.Y && a.Z >= lo.Z && b.Z <= hi.Z;
        var tris = new List<BlockWorld.SourceTri>();
        var hide = new List<MapMarker>();
        var remove = new List<MapMarker>();
        var groups = new HashSet<string>();
        var elements = new List<MapMarker>();
        int sources = 0;
        foreach (MapMarker m in _doc.Markers.ToList())
        {
            if (only != null && m != only && !(only.Kind == MapMarker.Mesh && m.Kind == MapMarker.Mesh && only.Room != null && m.Room == only.Room)) continue;
            if (m.Kind == MapMarker.Mesh && !m.Off && MeshImport.Get(m) is MeshImport.Piece p)
            {
                (Vector3 a, Vector3 b) = MeshMesher.Bounds(m, p);
                if (!Touches(a, b)) continue;
                // a group's pieces go in together: they close the solid together
                if (!groups.Add(m.Room ?? $"#{_doc.Markers.IndexOf(m)}")) continue;
                var used = new List<MapMarker>();
                tris.AddRange(MeshSourceTris(m, used));
                (Vector3 ga, Vector3 gb) = MeshGroupBox(m);
                if (Within(ga, gb)) hide.AddRange(used);
                sources++;
            }
            else if (m.Kind == MapMarker.Element && MapElements.Get(m) is MapElements.Piece ep)
            {
                (Vector3 a, Vector3 b) = MapElements.Box(ep, m);
                if (!Touches(a, b)) continue;
                tris.AddRange(MapElements.SourceTris(ep, m));
                if (Within(a, b)) remove.Add(m);
                elements.Add(m);   // (owner 11-28 [927d4f94]: marked converted below, so PUBLISH refuses)
                sources++;
            }
        }
        if (tris.Count == 0)
        {
            Say(only != null ? "that import doesn't reach into the area" : "no import or arena element reaches into the area", 5);
            return;
        }
        long cells = BlockWorld.ConvertCells(tris, g, box);
        if (cells > ConvertCellsMax)
        {
            Say($"that's {cells:N0} cells at grid {g * BlockWorld.Unit:0.##}: too many, make the area smaller or drag it on a bigger grid (at most {ConvertCellsMax:N0})", 6);
            return;
        }
        string? importsBefore = ImportsText();
        int stateBefore = _state;
        (byte[]? before, long v) = BeginEdit(false);
        int made = _world.Convert(tris, g, box);
        if (made > 0)
        {
            // 9.2 B: each import that went into the blocks stays credited and asked for after its pieces are deleted
            foreach (string grp in groups)
            {
                if (MapLicence.Record(_doc, grp) is MapImport rec && rec.Kind == "mesh") rec.Converted = true;
            }
            foreach (MapMarker x in elements) MarkConverted(x);
            foreach (MapMarker x in hide) x.Off = true;
            if (remove.Count > 0)
            {
                _doc.Markers.RemoveAll(remove.Contains);
                if (_picked != null && remove.Contains(_picked)) (_picked, _pickedIndex) = (null, -1);
                _hover = null;
            }
            _markerVersion++;
        }
        EndEdit(before, v, false, "convert the area to blocks");
        NoteImports(stateBefore, importsBefore);
        string kept = hide.Count + remove.Count == 0 ? " The import stays (delete it, or hide a mesh piece with Show, when you're done)"
            : $" {hide.Count + remove.Count} piece(s) wholly inside are hidden / taken out";
        Say(made == 0 ? "no blocks came out in the area (the import there is flat or open)"
            : $"converted the area: {made:N0} blocks at grid {g * BlockWorld.Unit:0.##} from {sources} import(s).{kept}. Ctrl+Z undoes", 8);
    }
}
