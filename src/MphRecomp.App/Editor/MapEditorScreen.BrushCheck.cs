using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using MphRecomp.Arenas.Editor;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// "Quake brushes as free solids" testing (the script's brushcheck), in a scratch project of its own as joincheck. A small
// Quake .map is written into the project's import folder and imported at the origin (scale 1, unturned), so a world spot is
// the piece's own: a floor slab (crossing every area), two blocks in front, and at the back a clip brush, a func_wall and a
// wedge (a slanted face). Then:
// - an area over the first block: 1 solid where the block was (its box, 6 faces, the material's texture), the floor
//   counted as crossing, the block's piece taken out (no face drawn twice), one undo step; undo / redo
// - saved and opened again: the solid and the cut import stay
// - an area over the back row: the func_wall and the wedge (5 faces, volume 0.5) made, the clip brush left and counted
// - past SolidMax: refused, nothing changed; no area: refused; the panel row shows only with an area
public sealed partial class MapEditorScreen
{
    public List<string> BrushSolidCheck()
    {
        var log = new List<string>();
        int fails = 0;
        void Ok(bool c, string what)
        {
            log.Add((c ? "ok   " : "FAIL ") + what);
            if (!c) fails++;
        }
        string home = _mapPath;
        (bool snapWas, int gridWas, int mirrorWas) = (ObjectSnap, _gridIndex, _mirror);
        string tmp = FreeProjectPath("brushcheck");
        new MapDocument { Name = "brushcheck", Author = _doc.Author }.Save(tmp);
        SwitchProject(tmp, "brush check");
        _gridIndex = 2;
        _mirror = 0;
        _multi.Clear();
        string Key() => System.Text.Json.JsonSerializer.Serialize(_doc.Markers);
        int Solids() => SolidCount(_doc.Markers);
        List<MapMarker> SolidList() => _doc.Markers.Where(x => x.IsSolid).ToList();
        string Box(MapMarker m)
        {
            (Vector3 lo, Vector3 hi) = ShapeMesher.Bounds(m);
            return $"{lo.X:0.###},{lo.Y:0.###},{lo.Z:0.###} .. {hi.X:0.###},{hi.Y:0.###},{hi.Z:0.###}";
        }
        double Vol(MapMarker m) => SolidMesher.Volume(SolidMesher.Polygons(m.Faces!));

        // ---- the test file: Quake units (Z up, 40 to a Hunters unit) ----
        var map = new StringBuilder();
        static string P(Vector3i p) => $"( {p.X} {p.Y} {p.Z} )";
        // a face through p facing out along n: three points whose (p0 - p1) x (p2 - p1) is n
        static string Face(Vector3i p, Vector3i n, string tex)
        {
            Vector3i u = Math.Abs(n.X) == 0 ? new Vector3i(1, 0, 0) : new Vector3i(0, 1, 0);
            var v = new Vector3i(n.Y * u.Z - n.Z * u.Y, n.Z * u.X - n.X * u.Z, n.X * u.Y - n.Y * u.X);
            return $"{P(p + u)} {P(p)} {P(p + v)} {tex} 0 0 0 1 1\n";
        }
        static string BoxBrush(Vector3i a, Vector3i b, string tex) => "{\n"
            + Face(a, new Vector3i(-1, 0, 0), tex) + Face(b, new Vector3i(1, 0, 0), tex) + Face(a, new Vector3i(0, -1, 0), tex)
            + Face(b, new Vector3i(0, 1, 0), tex) + Face(a, new Vector3i(0, 0, -1), tex) + Face(b, new Vector3i(0, 0, 1), tex) + "}\n";
        map.Append("{\n\"classname\" \"worldspawn\"\n");
        map.Append(BoxBrush(new(0, 0, 0), new(160, 160, 16), "ground1_1"));                   // floor: x 0..4, z -4..0, y 0..0.4
        map.Append(BoxBrush(new(0, 0, 16), new(40, 40, 56), "metal1_2"));                      // block B: x 0..1, z -1..0
        map.Append(BoxBrush(new(80, 0, 16), new(120, 40, 56), "rock3_8"));                    // block C: x 2..3, z -1..0
        map.Append(BoxBrush(new(0, 80, 16), new(40, 120, 56), "clip"));                        // clip: x 0..1, z -3..-2
        // wedge: x 3..4, z -3..-2, its top sloping from y 1.4 at the back (Quake y 80) to 0.4 at the front (y 120)
        map.Append("{\n" + Face(new(120, 80, 16), new(-1, 0, 0), "tech04_1") + Face(new(160, 80, 16), new(1, 0, 0), "tech04_1")
            + Face(new(120, 80, 16), new(0, -1, 0), "tech04_1") + Face(new(120, 80, 16), new(0, 0, -1), "tech04_1")
            + Face(new(120, 80, 56), new(0, 1, 1), "tech04_1") + "}\n");
        map.Append("}\n{\n\"classname\" \"func_wall\"\n");
        map.Append(BoxBrush(new(40, 80, 16), new(80, 120, 56), "wood1_1"));                    // func_wall: x 1..2, z -3..-2
        map.Append("}\n");
        Directory.CreateDirectory(MeshFolder);
        string file = "brushcheck_test.map", path = Path.Combine(MeshFolder, file);
        File.WriteAllText(path, map.ToString());

        // ---- import it at the origin, as Ctrl+\ does ----
        List<MeshImport.Piece> pieces = MeshImport.Load(path);
        foreach (MeshImport.Piece p in pieces) MeshImport.Register(p);
        string group = $"{file} #{NextMeshGroup()}";
        MapImport rec = NewImport(group, file, "mesh", Vector3.Zero, 0, 1);
        List<string> keys = PieceKeys(pieces.Select(p => p.Name));
        for (int i = 0; i < pieces.Count; i++)
        {
            _doc.Markers.Add(new MapMarker { Kind = MapMarker.Mesh, Part = pieces[i].Key, Room = group, SX = 1, Src = $"{group}|{keys[i]}" });
            rec.Placed[keys[i]] = "";
        }
        _markerVersion++;
        MapMarker? PieceOf(string mat) => _doc.Markers.FirstOrDefault(x => x.Kind == MapMarker.Mesh && MeshImport.Get(x)?.Material == mat);
        int TrisOf(string mat) => PieceOf(mat) is MapMarker x ? MeshImport.Get(x)!.Tris : 0;
        MapMarker floor = PieceOf("ground1_1")!;
        Ok(floor != null && PieceOf("metal1_2") != null && PieceOf("wood1_1") != null, $"imported: {pieces.Count} pieces ({string.Join(", ", pieces.Select(p => p.Name))})");
        int floorTris = TrisOf("ground1_1"), rockTris = TrisOf("rock3_8");

        void Area(float x0, float z0, float x1, float z1, float top) => CheckArea(x0, z0, x1, z1, top);

        // ---- no area: refused; the panel row only with one ----
        ClearArea();
        _picked = floor;
        Ok(!PickedProps.Any(r => r.Label == "Make the area's brushes free solids"), "no area: the panel has no brushes row");
        string k0 = Key();
        BrushesInArea(floor!);
        Ok(Key() == k0 && Status.Contains("drag an area"), $"no area: refused ({Status})");

        // ---- an area over block B ----
        Area(0, -1, 1, 0, 1);
        Ok(PickedProps.Any(r => r.Label == "Make the area's brushes free solids"), "with an area: the panel shows the brushes row");
        int u0 = _undo.Count;
        PressMesh(floor!, "Make the area's brushes free solids");
        List<MapMarker> s1 = SolidList();
        Ok(s1.Count == 1 && _undo.Count == u0 + 1, $"block B: 1 free solid, one undo step ({s1.Count} solids, {_undo.Count - u0} steps; {Status})");
        if (s1.Count == 1)
        {
            MapMarker b = s1[0];
            Ok(Box(b) == "0,0.4,-1 .. 1,1.4,0" && b.Faces!.Count == 6 && Math.Abs(Vol(b) - 1) < 1e-3, $"where the block was: {Box(b)}, {b.Faces!.Count} faces, volume {Vol(b):0.###}");
            int want = MeshImport.Material("metal1_2", _textures).Tex;
            Ok(b.Faces.All(f => f.Tex == want), $"its faces have the block's texture ({want}: {string.Join(",", b.Faces.Select(f => f.Tex))})");
        }
        Ok(PieceOf("metal1_2") == null, "the block's piece is taken out of the import (nothing drawn twice)");
        Ok(TrisOf("ground1_1") == floorTris && TrisOf("rock3_8") == rockTris, $"the floor and block C keep their triangles ({TrisOf("ground1_1")}/{floorTris}, {TrisOf("rock3_8")}/{rockTris})");
        Ok(Status.Contains("made 1 free solid") && Status.Contains("1 crossing"), $"the status line counts the floor as crossing ({Status})");
        Ok(_doc.Imports!.First(i => i.Group == group).Converted, "the import stays credited (Converted)");
        Undo();
        Ok(Key() == k0, "undo: the import as it was, no solid");
        Redo();
        Ok(Solids() == 1 && PieceOf("metal1_2") == null, "redo: made again");

        // ---- saved and opened again ----
        Save();
        SwitchProject(tmp, "brush check reload");
        Ok(Solids() == 1 && PieceOf("metal1_2") == null && TrisOf("ground1_1") == floorTris, $"saved and opened again: the solid and the cut import stay ({Solids()} solids)");
        floor = PieceOf("ground1_1")!;

        // ---- an area over the back row: clip left, func_wall + wedge made ----
        Area(0, -3, 4, -2, 1);
        BrushesInArea(floor);
        List<MapMarker> s2 = SolidList();
        Ok(s2.Count == 3, $"back row: 2 more solids ({s2.Count}; {Status})");
        MapMarker? wedge = s2.FirstOrDefault(x => x.Faces!.Count == 5);
        Ok(wedge != null && Math.Abs(Vol(wedge) - 0.5) < 1e-3 && Box(wedge) == "3,0.4,-3 .. 4,1.4,-2", $"the wedge: 5 faces, volume 0.5 ({(wedge == null ? "none" : $"{Vol(wedge):0.###}, {Box(wedge)}")})");
        MapMarker? wall = s2.FirstOrDefault(x => Box(x) == "1,0.4,-3 .. 2,1.4,-2");
        Ok(wall != null && wall.Faces!.All(f => f.Tex == MeshImport.Material("wood1_1", _textures).Tex) && PieceOf("wood1_1") == null, "the func_wall: made, its texture, its piece taken out");
        Ok(Status.Contains("1 clip / sky / liquid") && _doc.Markers.Any(x => x.Kind == MapMarker.Mesh && MeshImport.Get(x)?.Material.Contains("clip") == true),
            $"the clip brush is left in the import and counted ({Status})");

        // ---- past SolidMax: refused ----
        int fill = SolidMax - Solids();
        for (int i = 0; i < fill; i++)
        {
            var f = new MapMarker { Kind = MapMarker.Shape, ItemType = MapMarker.ShapeSolid, X = 40, Y = 0, Z = 40, SX = 1, SY = 1, SZ = 1 };
            f.Faces = SolidMesher.Box(new Vector3(1, 1, 1));
            _doc.Markers.Add(f);
        }
        _markerVersion++;
        Area(2, -1, 3, 0, 1);
        string k3 = Key();
        int u3 = _undo.Count;
        BrushesInArea(floor);
        Ok(Key() == k3 && _undo.Count == u3 && Status.Contains($"passes {SolidMax}"), $"at {Solids()} solids: refused, nothing changed ({Status})");

        ClearArea();
        _picked = null;
        _selShape = null;
        (_gridIndex, _mirror) = (gridWas, mirrorWas);
        ObjectSnap = snapWas;
        _undo.Clear();
        _redo.Clear();
        _savedState = _state;
        SwitchProject(home, "brush check done");
        foreach (string f in Directory.GetFiles(Path.GetDirectoryName(tmp)!, Path.GetFileNameWithoutExtension(tmp) + ".*")) File.Delete(f);
        File.Delete(path);
        log.Add(fails == 0 ? "brushcheck: all ok" : $"brushcheck: {fails} FAILED");
        Say(fails == 0 ? "brush check: all ok" : $"brush check: {fails} failed (see the log)", 6);
        return log;
    }

    // the area for a check: a floor rectangle over x0..x1, z0..z1 (whole units) at height top, everything under it
    // (ConvertRegion with no depth)
    void CheckArea(float x0, float z0, float x1, float z1, float top)
    {
        Vector3i Cell(float x, float y, float z) => new((int)MathF.Round((x - BlockWorld.Origin.X) / BlockWorld.Unit),
            (int)MathF.Round((y - BlockWorld.Origin.Y) / BlockWorld.Unit), (int)MathF.Round((z - BlockWorld.Origin.Z) / BlockWorld.Unit));
        _areaG = 4;
        (_areaAxis, _areaSide, _areaDepth) = (1, 1, 0);
        _areaFrom = Cell(x0, top, z0);
        _areaTo = Cell(x1 - 1, top, z1 - 1);
        (_hasArea, _dragging) = (true, false);
    }

    // the script's brushreal=<file.map>: a real Quake map imported at the origin, an area of size x size units in its
    // middle made into solids. Logs the counts and time, and checks: the solids' volume = the converted brushes' volume,
    // no triangle left in the import lies on a converted brush (nothing drawn twice), every solid valid, undo puts it back.
    public List<string> BrushRealCheck(string src, float size = 12)
    {
        var log = new List<string>();
        int fails = 0;
        void Ok(bool c, string what)
        {
            log.Add((c ? "ok   " : "FAIL ") + what);
            if (!c) fails++;
        }
        string home = _mapPath;
        string tmp = FreeProjectPath("brushreal");
        new MapDocument { Name = "brushreal", Author = _doc.Author }.Save(tmp);
        SwitchProject(tmp, "brush real check");
        Directory.CreateDirectory(MeshFolder);
        string file = Path.GetFileName(src), path = Path.Combine(MeshFolder, file);
        File.Copy(src, path, true);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        List<MeshImport.Piece> pieces = MeshImport.Load(path);
        double loadMs = clock.Elapsed.TotalMilliseconds;
        foreach (MeshImport.Piece p in pieces) MeshImport.Register(p);
        string group = $"{file} #{NextMeshGroup()}";
        MapImport rec = NewImport(group, file, "mesh", Vector3.Zero, 0, 1);
        List<string> keys = PieceKeys(pieces.Select(p => p.Name));
        for (int i = 0; i < pieces.Count; i++)
        {
            _doc.Markers.Add(new MapMarker { Kind = MapMarker.Mesh, Part = pieces[i].Key, Room = group, SX = 1, Src = $"{group}|{keys[i]}" });
            rec.Placed[keys[i]] = "";
        }
        _markerVersion++;
        Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
        foreach (MeshImport.Piece p in pieces) { lo = Vector3.ComponentMin(lo, p.Min); hi = Vector3.ComponentMax(hi, p.Max); }
        int tris0 = pieces.Sum(p => p.Tris);
        log.Add($"info {file}: {pieces.Count} pieces, {tris0} triangles, box {lo.X:0.#},{lo.Y:0.#},{lo.Z:0.#} .. {hi.X:0.#},{hi.Y:0.#},{hi.Z:0.#}, load {loadMs:0} ms");
        float cx = MathF.Round((lo.X + hi.X) / 2), cz = MathF.Round((lo.Z + hi.Z) / 2), top = MathF.Ceiling(hi.Y);
        CheckArea(cx - size / 2, cz - size / 2, cx + size / 2, cz + size / 2, top);
        ConvertRegion(out var box, out _);
        Vector3 rlo = BlockWorld.ToWorld(box.Min), rhi = BlockWorld.ToWorld(box.Max);
        // the brushes the convert should take: wholly inside, plain, <= 32 faces
        List<MeshImport.QuakeBrush> all = MeshImport.ReadBrushes(path);
        bool Inside(MeshImport.QuakeBrush b) => b.Min.X >= rlo.X - 1e-3 && b.Max.X <= rhi.X + 1e-3 && b.Min.Y >= rlo.Y - 1e-3 && b.Max.Y <= rhi.Y + 1e-3
            && b.Min.Z >= rlo.Z - 1e-3 && b.Max.Z <= rhi.Z + 1e-3;
        List<MeshImport.QuakeBrush> want = all.Where(b => Inside(b) && b.Plain && b.Faces.Count <= SolidMesher.FacesMax).ToList();
        double wantVol = want.Sum(b => Math.Abs(BrushVolume(b)));
        MapMarker first = _doc.Markers.First(x => x.Kind == MapMarker.Mesh);
        string k0 = Key();
        clock.Restart();
        BrushesInArea(first);
        double ms = clock.Elapsed.TotalMilliseconds;
        List<MapMarker> made = _doc.Markers.Where(x => x.IsSolid).ToList();
        double vol = made.Sum(m => SolidMesher.Volume(SolidMesher.Polygons(m.Faces!)));
        log.Add($"info area {size} x {size} at {cx},{cz}: {all.Count} brushes in the file, {want.Count} to take, made {made.Count} in {ms:0} ms; {Status}");
        Ok(made.Count == want.Count && made.Count > 0, $"made one solid per brush wholly inside ({made.Count} of {want.Count})");
        Ok(Math.Abs(vol - wantVol) < 1e-3 * Math.Max(1, wantVol), $"the solids' volume is the brushes' ({vol:0.###} vs {wantVol:0.###})");
        Ok(made.All(m => m.Faces!.Count <= SolidMesher.FacesMax && SolidMesher.Valid(m.Faces!, out _)), "every solid is valid");
        int onBrush = 0, left = 0;
        foreach (MapMarker x in _doc.Markers.Where(x => x.Kind == MapMarker.Mesh))
        {
            float[] pos = MeshImport.Get(x)!.Pos;
            left += pos.Length / 9;
            for (int i = 0; i + 8 < pos.Length; i += 9)
            {
                var mid = new Vector3d((pos[i] + pos[i + 3] + pos[i + 6]) / 3.0, (pos[i + 1] + pos[i + 4] + pos[i + 7]) / 3.0, (pos[i + 2] + pos[i + 5] + pos[i + 8]) / 3.0);
                if (want.Any(b => MeshImport.OnBrush(b, mid, BrushOnEps))) onBrush++;
            }
        }
        Ok(onBrush == 0, $"no triangle left in the import lies on a converted brush ({onBrush}; {tris0 - left} of {tris0} cut)");
        Ok(ms < 2000, $"it took {ms:0} ms (under 2 s on the PC)");
        Undo();
        Ok(Key() == k0, "undo: the import as it was");
        string Key() => System.Text.Json.JsonSerializer.Serialize(_doc.Markers);
        _undo.Clear();
        _redo.Clear();
        _savedState = _state;
        ClearArea();
        _picked = null;
        SwitchProject(home, "brush real check done");
        foreach (string f in Directory.GetFiles(Path.GetDirectoryName(tmp)!, Path.GetFileNameWithoutExtension(tmp) + ".*")) File.Delete(f);
        File.Delete(path);
        log.Add(fails == 0 ? "brushreal: all ok" : $"brushreal: {fails} FAILED");
        return log;
    }

    static double BrushVolume(MeshImport.QuakeBrush b)
    {
        Vector3d o = b.Faces[0].Poly[0];
        double v = 0;
        foreach ((List<Vector3d> poly, _) in b.Faces)
        {
            for (int k = 1; k + 1 < poly.Count; k++) v += Vector3d.Dot(poly[0] - o, Vector3d.Cross(poly[k] - o, poly[k + 1] - o)) / 6;
        }
        return v;
    }
}
