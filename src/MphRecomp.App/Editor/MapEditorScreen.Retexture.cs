using System;
using System.Collections.Generic;
using System.Linq;
using MphRecomp.Arenas.Editor;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// Survey batch 1 (docs/MAP_EDITOR.md 10d): find / replace a texture and the per-import material table. Library textures
// only (owner 2026-11-16: no custom textures).
//  - PAINT > Find a texture (click tool): click a face; every block face, shape, imported piece and decal with that texture
//    lights up (select similar), with a count. PAINT > Replace what was found gives them all the paint texture; the Replace
//    click tool does both in one click. With an area, only what is inside the area's box (the same box Copy takes).
//  - The picked import piece's panel: pressing Material opens a table of the import's materials (its pieces are per material) and
//    steps each one's texture for every piece of it at once; Convert and the game use the piece textures as before.
// A block face's texture 0 is the automatic one (floor / wall / ceiling by its facing): it counts as that texture.
public sealed partial class MapEditorScreen
{
    int _findTex;                          // the texture being shown (0 = no find)
    long _foundVersion = -1;
    int _foundMarkers = -1;
    readonly List<(Vector3i Min, int Size, int Face)> _foundFaces = new();
    readonly List<MapMarker> _foundMarks = new();
    bool _foundInArea;

    public bool HasFind => _findTex != 0;

    public string FindSummary => _findTex == 0 ? "click a face" : $"{TexName(_findTex)}: {FoundText}";

    string TexName(int tex) => tex == TextureLibrary.Plain ? "checker" : _textures?.Get(tex)?.Name ?? $"texture {tex}";

    string FoundText
    {
        get
        {
            RefreshFound();
            int faces = _foundFaces.Count, marks = _foundMarks.Count;
            string s = $"{faces} block face{(faces == 1 ? "" : "s")}";
            if (marks > 0) s += $", {marks} object{(marks == 1 ? "" : "s")}";
            return s + (_foundInArea ? " in the area" : "");
        }
    }

    // the texture under the aim: a block face's (automatic = by its facing), a shape's, an import piece's (its own, else its
    // material's); 0 = none (a game-arena element keeps the game's own textures)
    int AimedTex()
    {
        if (!_hasSel) return 0;
        if (_selShape == null) return _selTex;
        if (_selShape.Kind == MapMarker.Element) return 0;
        if (_selShape.Kind == MapMarker.Mesh) return MeshTex(_selShape) is int t && t != 0 ? t : TextureLibrary.AutoFor(_hitNormal);
        if (_selShape.IsSolid && SolidMesher.FaceAt(_selShape, _hitPoint, _hitNormal) is int fi and >= 0 && _selShape.Faces![fi].Tex != 0)
            return _selShape.Faces[fi].Tex;   // B1: a free solid's face painted on its own
        return _selShape.Tex != 0 ? _selShape.Tex : TextureLibrary.AutoFor(_hitNormal);
    }

    int MeshTex(MapMarker m) => m.Tex != 0 ? m.Tex : MeshImport.Get(m) is MeshImport.Piece p ? MeshImport.Material(p.Material, _textures).Tex : 0;

    static bool FaceIs(byte t, int a, int s, int tex) => (t == 0 ? TextureLibrary.AutoFor(AxisNormalOf(a, s)) : t) == tex;
    static Vector3 AxisNormalOf(int a, int s)
    {
        var n = Vector3.Zero;
        n[a] = s == 1 ? 1 : -1;
        return n;
    }

    // a face that shows: no whole block against its middle (counts and outlines leave out the faces between blocks)
    bool Exposed(Vector3i min, int size, int f)
    {
        int a = f / 2, s = f % 2;
        Vector3i q = min + new Vector3i(size / 2);
        q[a] = s == 1 ? min[a] + size : min[a] - 1;
        if (!BlockWorld.InWorld(q, 1)) return true;
        BlockWorld.Cube c = _world.LeafAt(q).Leaf;
        return !(c.Solid && c.IsFull);
    }

    // a find / replace click (the PAINT click tools)
    void FindClick(bool replace)
    {
        if (_textures == null)
        {
            Say("find / replace needs the game's textures (import the game first)");
            return;
        }
        int tex = AimedTex();
        if (tex == 0)
        {
            Say(_hasSel ? "an arena element keeps the game's own textures: find / replace works on blocks, shapes, imports and decals" : "aim at a face to find its texture");
            return;
        }
        _findTex = tex;
        _foundVersion = -1;
        if (replace) ReplaceFound();
        else Say($"found {TexName(tex)}: {FoundText} (outlined). PAINT > Replace what was found gives them the paint texture; Esc clears", 6);
    }

    // what the find covers: the area's box (the cells Copy would take) when there is one, else the whole map
    bool FindBox(out Vector3i min, out Vector3i max, out int g)
    {
        if (_hasArea && !_dragging && CopyBox(out min, out max, out g)) return true;
        (min, max, g) = (Vector3i.Zero, Vector3i.Zero, 0);
        return false;
    }

    void RefreshFound()
    {
        if (_findTex == 0) return;
        bool area = FindBox(out Vector3i min, out Vector3i max, out int g);
        if (_foundVersion == _world.Version && _foundMarkers == _markerVersion && _foundInArea == area) return;
        (_foundVersion, _foundMarkers, _foundInArea) = (_world.Version, _markerVersion, area);
        _foundFaces.Clear();
        _foundMarks.Clear();
        Vector3i hi = max + new Vector3i(g);
        foreach ((BlockWorld.Cube leaf, Vector3i lmin, int size) in _world.Leaves())
        {
            if (!leaf.Solid) continue;
            if (area && (lmin.X + size <= min.X || lmin.X >= hi.X || lmin.Y + size <= min.Y || lmin.Y >= hi.Y || lmin.Z + size <= min.Z || lmin.Z >= hi.Z)) continue;
            for (int f = 0; f < 6; f++)
            {
                if (FaceIs(leaf.Tex[f], f / 2, f % 2, _findTex) && Exposed(lmin, size, f)) _foundFaces.Add((lmin, size, f));
            }
        }
        Vector3 wlo = BlockWorld.ToWorld(min), whi = BlockWorld.ToWorld(hi);
        foreach (MapMarker m in _doc.Markers)
        {
            bool hit = m.Kind switch
            {
                MapMarker.Shape or MapMarker.Decal => m.Tex == _findTex || m.Faces?.Any(f => f.Tex == _findTex) == true,   // B1: per-face
                MapMarker.Mesh => !m.Off && MeshTex(m) == _findTex,
                _ => false,
            };
            if (!hit) continue;
            Vector3 p = MarkerPos(m);
            if (area && (p.X < wlo.X || p.X > whi.X || p.Y < wlo.Y - 0.5f || p.Y > whi.Y || p.Z < wlo.Z || p.Z > whi.Z)) continue;
            _foundMarks.Add(m);
        }
    }

    // PAINT > Replace what was found: every found face and object gets the paint texture (one undo step). Block faces in a
    // big merged block outside the area's box are left alone (only whole blocks inside it change).
    public void ReplaceFound()
    {
        if (_findTex == 0)
        {
            Say("find a texture first (PAINT > Find a texture, then click a face)");
            return;
        }
        int to = _paintTex == 0 ? 0 : _paintTex;
        if (to == _findTex)
        {
            Say($"the paint texture is {TexName(to)} already: pick another one to replace it with (, and . or PAINT > Texture)", 5);
            return;
        }
        RefreshFound();
        bool area = FindBox(out Vector3i min, out Vector3i max, out int g);
        (byte[]? before, long v) = BeginEdit(false);
        int faces = 0, marks = 0, from = _findTex;
        if (area)
        {
            // cell by cell on the area's grid, so a big block reaching out of the box is split, not repainted whole
            foreach (Vector3i p in BlockWorld.Cells(min, max, g))
            {
                if (!BlockWorld.InWorld(p, g)) continue;
                for (int f = 0; f < 6; f++)
                {
                    int a = f / 2, s = f % 2;
                    (BlockWorld.Cube leaf, _, _) = _world.LeafAt(p);
                    if (!leaf.Solid || !FaceIs(leaf.Tex[f], a, s, from)) continue;
                    if (_world.PaintCell(p, g, a, s, to) && Exposed(p, g, f)) faces++;
                }
            }
            if (faces > 0) _world.MergeAll();
        }
        else
        {
            faces = _foundFaces.Count;   // the faces that show (ones between two blocks change too, unseen)
            _world.ReplaceFaces((t, f) => FaceIs(t, f / 2, f % 2, from), to);
        }
        foreach (MapMarker m in _foundMarks)
        {
            if (m.IsSolid)
            {
                // B1: a free solid's own texture and each face painted on its own
                if (m.Tex == from) m.Tex = to;
                foreach (SolidFace f in m.Faces!) if (f.Tex == from) f.Tex = to;
            }
            else m.Tex = to == 0 && m.Kind == MapMarker.Decal ? m.Tex : to;
            marks++;
        }
        if (marks > 0) _markerVersion++;
        EndEdit(before, v, false, "replace a texture");
        if (faces + marks == 0)
        {
            Say($"nothing has {TexName(from)}" + (area ? " in the area" : "") + " any more");
            return;
        }
        Remesh();
        Say($"replaced {TexName(from)} with {PaintName}: {faces} face{(faces == 1 ? "" : "s")}" + (marks > 0 ? $", {marks} object{(marks == 1 ? "" : "s")}" : "")
            + (area ? " in the area" : "") + " (Ctrl+Z undoes)", 6);
        _findTex = to == 0 ? 0 : to;   // the outline follows the new texture, so a second replace can go on from it
        _foundVersion = -1;
    }

    public void ClearFind() => _findTex = 0;

    // the found faces outlined (gold) and the found objects' boxes; at most a few thousand faces drawn
    void FoundLines(List<float> lines)
    {
        if (_findTex == 0) return;
        RefreshFound();
        var col = new Vector3(1f, 0.85f, 0.2f);
        int drawn = 0;
        foreach ((Vector3i min, int size, int f) in _foundFaces)
        {
            if (++drawn > 6000) break;
            int a = f / 2, s = f % 2, u = (a + 1) % 3, w = (a + 2) % 3;
            Vector3 lo = BlockWorld.ToWorld(min), hi = BlockWorld.ToWorld(min + new Vector3i(size));
            float plane = s == 1 ? hi[a] + 0.02f : lo[a] - 0.02f;
            float in0 = 0.04f;
            Vector3 C(int cu, int cw)
            {
                var p = new Vector3();
                p[a] = plane;
                p[u] = cu == 0 ? lo[u] + in0 : hi[u] - in0;
                p[w] = cw == 0 ? lo[w] + in0 : hi[w] - in0;
                return p;
            }
            Line(lines, C(0, 0), C(1, 0), col);
            Line(lines, C(1, 0), C(1, 1), col);
            Line(lines, C(1, 1), C(0, 1), col);
            Line(lines, C(0, 1), C(0, 0), col);
        }
        foreach (MapMarker m in _foundMarks)
        {
            (Vector3 lo, Vector3 hi) = FoundBox(m);
            BoxOutline(lines, lo - new Vector3(0.05f), hi + new Vector3(0.05f), col);
        }
    }

    (Vector3 Lo, Vector3 Hi) FoundBox(MapMarker m)
    {
        if (m.Kind == MapMarker.Mesh && MeshImport.Get(m) is MeshImport.Piece p) return MeshMesher.Bounds(m, p);
        if (m.Kind == MapMarker.Decal)
        {
            Vector3[] k = DecalMesher.Corners(m);
            return (Vector3.ComponentMin(Vector3.ComponentMin(k[0], k[1]), Vector3.ComponentMin(k[2], k[3])),
                Vector3.ComponentMax(Vector3.ComponentMax(k[0], k[1]), Vector3.ComponentMax(k[2], k[3])));
        }
        foreach ((MapMarker sm, List<BlockMesher.Tri> tris) in ShapeHits())
        {
            if (sm != m || tris.Count == 0) continue;
            Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
            foreach (BlockMesher.Tri t in tris)
            {
                lo = Vector3.ComponentMin(lo, Vector3.ComponentMin(t.A, Vector3.ComponentMin(t.B, t.C)));
                hi = Vector3.ComponentMax(hi, Vector3.ComponentMax(t.A, Vector3.ComponentMax(t.B, t.C)));
            }
            return (lo, hi);
        }
        Vector3 at = MarkerPos(m);
        return (at - new Vector3(0.5f), at + new Vector3(0.5f));
    }

    static void BoxOutline(List<float> lines, Vector3 lo, Vector3 hi, Vector3 col)
    {
        Vector3 C(int c) => new(c % 2 == 0 ? lo.X : hi.X, (c >> 1) % 2 == 0 ? lo.Y : hi.Y, c >> 2 == 0 ? lo.Z : hi.Z);
        for (int c = 0; c < 8; c++)
        {
            for (int k = 0; k < 3; k++)
            {
                if ((c & (1 << k)) == 0) Line(lines, C(c), C(c | (1 << k)), col);
            }
        }
    }

    // ---- the per-import material table (the picked import piece's panel) ----

    MapMarker? _tableFor;      // the piece whose panel shows its import's material table
    int _tablePage;
    const int TableRows = 14;

    bool ShowingTable(MapMarker m) => _tableFor == m && _picked == m;

    // the import's materials, in first-seen order, with their pieces
    List<(string Name, List<MapMarker> Pieces)> MeshMaterials(MapMarker m)
    {
        var list = new List<(string, List<MapMarker>)>();
        var at = new Dictionary<string, int>();
        foreach (MapMarker x in MeshGroup(m))
        {
            string name = MeshImport.Get(x)?.Material ?? "";
            if (!at.TryGetValue(name, out int k))
            {
                at[name] = k = list.Count;
                list.Add((name, new List<MapMarker>()));
            }
            list[k].Item2.Add(x);
        }
        return list;
    }

    void MaterialTableProps(List<PropRow> rows, MapMarker m)
    {
        List<(string Name, List<MapMarker> Pieces)> mats = MeshMaterials(m);
        int pages = (mats.Count + TableRows - 1) / TableRows;
        _tablePage = Math.Clamp(_tablePage, 0, Math.Max(0, pages - 1));
        int changed = mats.Count(x => x.Pieces.Any(p => p.Tex != 0));
        rows.Add(new("Import", m.Room ?? "", PropKind.Info));
        rows.Add(new("Materials", $"{mats.Count} ({changed} retextured)", PropKind.Info));
        if (pages > 1) rows.Add(new("Page", $"{_tablePage + 1} of {pages}", PropKind.Step));
        for (int k = _tablePage * TableRows; k < Math.Min(mats.Count, (_tablePage + 1) * TableRows); k++)
        {
            (string name, List<MapMarker> pieces) = mats[k];
            string shown = name.Length == 0 ? "(none)" : name.Length > 22 ? name[..21] + "~" : name;
            rows.Add(new($"Mat {k + 1}: {shown}", MeshTexName(pieces[0]) + (pieces.Count > 1 ? $" x{pieces.Count}" : ""), PropKind.Step));
        }
        rows.Add(new("Picked piece's material: paint texture", PaintName, PropKind.Button));
        rows.Add(new("Back to the piece", "", PropKind.Button));
    }

    // a < > on a table row: that material's texture on every piece of it (auto = the material's own, then the library)
    bool StepMaterialTable(MapMarker m, string label, int dir)
    {
        if (!ShowingTable(m)) return false;
        if (label == "Page")
        {
            _tablePage += dir;
            return true;
        }
        if (!label.StartsWith("Mat ", StringComparison.Ordinal) || _textures == null) return false;
        int colon = label.IndexOf(':');
        if (colon < 0 || !int.TryParse(label[4..colon], out int n)) return false;
        List<(string Name, List<MapMarker> Pieces)> mats = MeshMaterials(m);
        if (n < 1 || n > mats.Count) return true;
        var ids = new List<int> { 0 };
        ids.AddRange(_textures.Browse.Select(e => e.Id));
        int k = ids.IndexOf(mats[n - 1].Pieces[0].Tex);
        int tex = ids[((k < 0 ? 0 : k) + dir + ids.Count) % ids.Count];
        foreach (MapMarker x in mats[n - 1].Pieces) x.Tex = tex;
        return true;
    }

    bool PressMaterialTable(MapMarker m, string label)
    {
        if (m.Kind != MapMarker.Mesh) return false;
        if (label == "Material")
        {
            (_tableFor, _tablePage) = (m, 0);
            return true;
        }
        if (label == "Back to the piece")
        {
            _tableFor = null;
            return true;
        }
        if (label != "Picked piece's material: paint texture") return false;
        string name = MeshImport.Get(m)?.Material ?? "";
        List<MapMarker> pieces = MeshMaterials(m).FirstOrDefault(x => x.Name == name).Pieces ?? new List<MapMarker> { m };
        (byte[]? before, long v) = BeginEdit(false);
        foreach (MapMarker x in pieces) x.Tex = ShapeTex;
        _markerVersion++;
        EndEdit(before, v, false, "retexture a material");
        Say($"{(name.Length == 0 ? "(no material)" : name)}: {pieces.Count} piece{(pieces.Count == 1 ? "" : "s")} painted {ShapeTexName(m)}");
        return true;
    }
}
