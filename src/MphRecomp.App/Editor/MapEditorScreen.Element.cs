using System;
using System.Collections.Generic;
using System.Linq;
using MphRead;
using MphRecomp.Arenas.Editor;
using MphRecomp.Render;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// Q9 elements (docs/MAP_EDITOR.md section 4b): a piece of a vanilla room (an MP arena or a campaign room, one node of its
// model or the whole room) placed in the map by reference. EDIT > ELEMENTS picks the room and the part, \ places it on the
// aimed floor (Shift+\ steps the part); picked, its panel turns it, raises it and swaps its room or part. The picture is
// the room's own (read from the player's import, like the sky), its collision is built from its triangles (MapCompiler).
public sealed partial class MapEditorScreen
{
    public const int ElementMax = 32;

    int _elemRoom, _elemPart, _starter;

    // what \ places: a starter element (its piece and where it goes), or in developer mode the browser's room and part
    // (Mount null: on a floor, or standing in a wall from the floor, as before)
    (string Room, string? Node, MapElements.Mount? Mount, bool Lit, string Label) ChosenElem
    {
        get
        {
            if (!DevTools)
            {
                MapElements.Starter s = MapElements.Starters[Math.Clamp(_starter, 0, MapElements.Starters.Length - 1)];
                return (s.Room, s.Node, s.Mount, s.Lit, s.Label);
            }
            IReadOnlyList<MapElements.PartEntry> parts = ElemParts;
            MapElements.PartEntry e = parts.Count == 0 ? default : parts[Math.Clamp(_elemPart, 0, parts.Count - 1)];
            return (ElemRoomName, e.Node, null, false, (e.Label ?? "").Trim());
        }
    }

    static List<string> StarterNames() => MapElements.Starters.Select(s => $"{s.Label}  ({MapElements.MountName(s.Mount)})").ToList();

    void ChooseStarter(int index)
    {
        int n = MapElements.Starters.Length;
        _starter = (index % n + n) % n;
        MapElements.Starter s = MapElements.Starters[_starter];
        MapElements.Piece? p = MapElements.Get(s.Room, s.Node);
        Say(p == null ? $"{s.Label}: needs the game imported first" : $"\\ places {s.Label} {MapElements.MountName(s.Mount)} ({SizeOf(p)})", 5);
    }

    sealed class ElementGl
    {
        public int Vao, Vbo;
        public readonly List<(int Tex, int First, int Count, int Pass)> Batches = new();   // pass 0 solid, 1 see-through, 2 glow
        public readonly List<int> Textures = new();
    }

    readonly Dictionary<(string, string?), ElementGl?> _elemGl = new();

    string ElemRoomName => MapElements.Rooms().Count == 0 ? "" : MapElements.Rooms()[Math.Clamp(_elemRoom, 0, MapElements.Rooms().Count - 1)].Name;

    IReadOnlyList<MapElements.PartEntry> ElemParts => ElemRoomName == "" ? Array.Empty<MapElements.PartEntry>() : MapElements.Parts(ElemRoomName);

    List<string> ElementRoomNames() => MapElements.Rooms().Select(MapElements.RoomLabel).ToList();

    List<string> ElementPartNames() => ElemParts.Select(p => p.Label).ToList();

    void ChooseElementRoom(int index)
    {
        _elemRoom = Math.Clamp(index, 0, Math.Max(0, MapElements.Rooms().Count - 1));
        _elemPart = 0;
        Say(ElemParts.Count == 0 ? $"{MapElements.RoomLabel(ElemRoomName)}: needs the game imported first"
            : $"\\ places {MapElements.RoomLabel(ElemRoomName)} ({ElemParts.Count - 1} parts: EDIT > ELEMENTS > Element part, or Shift+\\)", 5);
    }

    void ChooseElementPart(int index)
    {
        IReadOnlyList<MapElements.PartEntry> parts = ElemParts;
        if (parts.Count == 0)
        {
            Say("elements need the game imported first");
            return;
        }
        _elemPart = (index % parts.Count + parts.Count) % parts.Count;
        MapElements.Piece? p = MapElements.Get(ElemRoomName, parts[_elemPart].Node);
        Say(p == null ? $"{parts[_elemPart].Label.Trim()}: nothing to draw" : $"\\ places {parts[_elemPart].Label.Trim()} ({SizeOf(p)})", 5);
    }

    static string SizeOf(MapElements.Piece p) => $"{p.Size.X:0.#} x {p.Size.Y:0.#} x {p.Size.Z:0.#}, {p.Tris} triangles";

    void PlaceElement()
    {
        if (_doc.Markers.Count(m => m.Kind == MapMarker.Element) >= ElementMax)
        {
            Say($"that's the most elements a map can have ({ElementMax}); X deletes one");
            return;
        }
        var c = ChosenElem;
        if (c.Room == "" || MapElements.Get(c.Room, c.Node) is not MapElements.Piece p)
        {
            Say(MapElements.Rooms().Count == 0 || c.Room == "" ? "elements are read from the vanilla rooms: import the game first"
                : $"{c.Label}: nothing to draw (import the game, or pick another: Shift+\\)");
            return;
        }
        if (c.Mount is null or MapElements.Mount.Window)
        {
            if (PlaceInWall(true, k => new MapMarker
                {
                    Kind = MapMarker.Element, Room = c.Room, Part = c.Node, X = k.Bottom.X, Z = k.Bottom.Z, Yaw = k.Yaw + PieceTurn(p),
                    // a pane is cut to whole steps a little smaller than itself, so its edges sit in the wall: centre it
                    Y = c.Mount == null ? k.Bottom.Y : k.Low.Y - (p.Size.Y - (k.High.Y - k.Low.Y)) / 2,
                }, c.Mount == null ? "place an element in a wall" : "place a window")) return;
            if (c.Mount == MapElements.Mount.Window)
            {
                Say($"{c.Label}: aim at a wall and press \\; it cuts its own opening through (walls up to {BlockWorld.SocketMaxDepth:0} units thick)");
                return;
            }
        }
        bool floor = _hasSel && _selAxis == 1 && _selSide == 1, ceiling = _hasSel && _selAxis == 1 && _selSide == 0, wall = _hasSel && _selAxis != 1;
        var mount = c.Mount ?? MapElements.Mount.Floor;
        if (!(mount == MapElements.Mount.Floor ? floor : mount == MapElements.Mount.Ceiling ? ceiling : wall))
        {
            Say($"{c.Label} goes {MapElements.MountName(mount)}: aim at one and press \\ (OBJECTS > ELEMENTS picks another)");
            return;
        }
        float yaw = MathF.Round(_yaw / (MathF.PI / 4)) * (MathF.PI / 4);
        var m = new MapMarker { Kind = MapMarker.Element, Room = c.Room, Part = c.Node, X = Spot.X, Y = Spot.Y, Z = Spot.Z };   // Object snap
        if (mount == MapElements.Mount.Ceiling) m.Y = Spot.Y - p.Size.Y;
        if (mount == MapElements.Mount.Wall)
        {
            // flat against the face: its thin side to the wall, its back on the face, its middle at the aim's height
            var n = new Vector3();
            n[_selAxis] = _selSide == 1 ? 1 : -1;
            yaw = MathF.Atan2(n.X, -n.Z) + PieceTurn(p);
            float depth = p.Size.X < p.Size.Z ? p.Size.X : p.Size.Z;
            m.X += n.X * (depth / 2 + 0.02f);
            m.Z += n.Z * (depth / 2 + 0.02f);
            m.Y = Spot.Y - p.Size.Y / 2;
        }
        m.Yaw = (yaw % MathF.Tau + MathF.Tau) % MathF.Tau;
        (byte[]? before, long v) = BeginEdit(false);
        _doc.Markers.Add(m);
        string lit = c.Lit ? LightFor(m, p, mount) : "";
        _markerVersion++;
        EndEdit(before, v, false, "place an element");
        Say($"{c.Label} placed ({SizeOf(p)}){lit}: pick it with Tab to turn it or raise it", 6);
    }

    // a piece that lies along Z (thin in X) turns a quarter so its flat side faces out of a wall
    static float PieceTurn(MapElements.Piece p) => p.Size.X < p.Size.Z ? MathF.PI / 2 : 0;

    // a lit starter brings a light where it glows (one undo step with it): below a ceiling piece, in front of a wall piece,
    // above a floor one; nothing past the light limit
    string LightFor(MapMarker m, MapElements.Piece p, MapElements.Mount mount)
    {
        if (_doc.Markers.Count(x => x.Kind == MapMarker.Light) >= LightMax) return " (no light added: the map has the most lights)";
        var at = new Vector3(m.X, m.Y, m.Z);
        at.Y += mount switch
        {
            MapElements.Mount.Ceiling => -0.6f,
            MapElements.Mount.Floor => p.Size.Y + 0.6f,
            _ => p.Size.Y / 2,
        };
        if (mount == MapElements.Mount.Wall)
        {
            var n = new Vector3();
            n[_selAxis] = _selSide == 1 ? 1 : -1;
            at += n * 0.8f;
        }
        _doc.Markers.Add(new MapMarker
        {
            Kind = MapMarker.Light, ItemType = _lightColor, Radius = MapLighting.Radii[_lightRadius], X = at.X, Y = at.Y, Z = at.Z,
            LightType = MapLighting.PointType,
        });
        return " with a light (LIGHTING sets its colour and reach)";
    }

    // the script's elementat=: a room's part placed by name (its box's bottom middle there), for testing the pieces
    public void AddElementAt(string room, string? part, Vector3 at, float yawDeg)
    {
        MapElements.Piece? p = MapElements.Get(room, part);
        Log.Info("MapMaker", $"element {room} / {part ?? "whole room"}: {(p == null ? "nothing to draw" : SizeOf(p))}");
        (byte[]? before, long v) = BeginEdit(false);
        _doc.Markers.Add(new MapMarker { Kind = MapMarker.Element, Room = room, Part = part, X = at.X, Y = at.Y, Z = at.Z, Yaw = yawDeg * MathF.PI / 180 });
        _markerVersion++;
        EndEdit(before, v, false, "place an element");
    }

    // E7b: the chosen element room, whole, where the game has it, with its start points and pickups: a base to build on.
    // The map keeps only the reference (the room is read from the player's import); one undo step.
    public void StartFromArena()
    {
        if (ElemRoomName == "")
        {
            Say("game arenas are read from the vanilla rooms: import the game first");
            return;
        }
        string label = MapElements.RoomLabel(ElemRoomName);
        if (_doc.Markers.Count(m => m.Kind == MapMarker.Element) >= ElementMax)
        {
            Say($"that's the most elements a map can have ({ElementMax}); X deletes one");
            return;
        }
        (List<MapMarker> markers, string? refused) = MapElements.ArenaBase(ElemRoomName);
        if (refused != null)
        {
            Say($"{label}: {refused}", 6);
            return;
        }
        // each kind up to the map's limit; the room's objects are numbered after the map's own
        var have = _doc.Markers.GroupBy(m => m.Kind).ToDictionary(g => g.Key, g => g.Count());
        var added = new Dictionary<string, int>();
        int left = 0, firstId = NextObjectId() - 1;
        List<string> keys = ArenaKeys(markers);   // survey batch 3: the re-import record (MapEditorScreen.Reimport.cs)
        var placed = new HashSet<MapMarker>();
        string? importsBefore = ImportsText();
        int stateBefore = _state;
        (byte[]? before, long v) = BeginEdit(false);
        foreach (MapMarker m in markers)
        {
            int max = m.Kind switch
            {
                MapMarker.Spawn => SpawnMax, MapMarker.Item => PickupMax, MapMarker.Pad => PadMax, MapMarker.Tele => TeleMax,
                MapMarker.Object => ObjectMax, _ => int.MaxValue,
            };
            int n = have.GetValueOrDefault(m.Kind) + added.GetValueOrDefault(m.Kind);
            if (m.Kind == MapMarker.Object && m.ItemType == MapMarker.ObjDoor && !MapMarker.DoorsInEditor) continue;   // doors: adventure, later
            if (n >= max)
            {
                left++;
                continue;
            }
            added[m.Kind] = added.GetValueOrDefault(m.Kind) + 1;
            if (m.Kind == MapMarker.Object) m.Id += firstId;
            _doc.Markers.Add(m);
            placed.Add(m);
        }
        RecordArena(ElemRoomName, markers, keys, placed);
        int addStarts = added.GetValueOrDefault(MapMarker.Spawn), addItems = added.GetValueOrDefault(MapMarker.Item);
        int addPads = added.GetValueOrDefault(MapMarker.Pad), addTeles = added.GetValueOrDefault(MapMarker.Tele), addObjects = added.GetValueOrDefault(MapMarker.Object);
        string extra = (addPads > 0 ? $", {addPads} jump pads" : "") + (addTeles > 0 ? $", {addTeles} teleporters" : "")
            + (addObjects > 0 ? $", {addObjects} force fields" : "");
        _markerVersion++;
        EndEdit(before, v, false, "start from a game arena");
        NoteImports(stateBefore, importsBefore);
        // the camera to the first start point, so the base is in view
        if (markers.FirstOrDefault(m => m.Kind == MapMarker.Spawn) is MapMarker start) _cam = new Vector3(start.X, start.Y + 2, start.Z);
        Say($"{label} is the base: {addStarts} start points, {addItems} pickups{extra} from the game{(left > 0 ? $" ({left} more didn't fit)" : "")}; "
            + "build on it with blocks, or pick it (Tab) to move it; the map stores only a reference, so players need the game imported", 10);
    }

    void ElementProps(List<PropRow> rows, MapMarker m)
    {
        MapElements.Piece? p = MapElements.Get(m);
        if (DevTools)
        {
            rows.Add(new("From", MapElements.RoomLabel(m.Room ?? ""), PropKind.Step));
            rows.Add(new("Part", m.Part ?? "whole room", PropKind.Step));
        }
        else rows.Add(new("Element", MapElements.Starters.FirstOrDefault(s => s.Room == m.Room && s.Node == m.Part)?.Label
            ?? $"{m.Part ?? "whole room"} ({MapElements.RoomLabel(m.Room ?? "")})", PropKind.Step));
        rows.Add(new("Facing", Facing(m.Yaw), PropKind.Step));
        rows.Add(new("Height", $"{m.Y:0.#}", PropKind.Step));
        rows.Add(new("Size", p == null ? "not read (import the game)" : SizeOf(p), PropKind.Info));
        if (p != null) rows.Add(new("Convert the element to blocks", $"{Grids[_gridIndex] * BlockWorld.Unit:0.##} unit cells (the grid)", PropKind.Button));
        if (p != null && CanConvertInArea) rows.Add(new("Convert only the area's part", $"{_areaG * BlockWorld.Unit:0.##} unit cells", PropKind.Button));
        if (m.Part == null && m.Room != null) rows.Add(new("Re-import the arena", "keeps your edits", PropKind.Button));
    }

    bool PressElement(MapMarker m, string label)
    {
        if (m.Kind != MapMarker.Element || label is not ("Convert the element to blocks" or "Convert only the area's part" or "Re-import the arena")) return false;
        if (label == "Re-import the arena") Reimport("arena:" + m.Room);
        else if (label == "Convert only the area's part") ConvertInArea(m);
        else ConvertElement(m, Grids[_gridIndex]);
        return true;
    }

    // E8 for elements: the game piece's solid triangles (glow layers left out) made into blocks at grid g where it
    // stands, painted with the auto floor / wall / ceiling textures (the game's own textures aren't blocks' library
    // ones); then the element is removed, so the map no longer needs the game for it. One undo step.
    void ConvertElement(MapMarker m, int g)
    {
        if (MapElements.Get(m) is not MapElements.Piece p) return;
        List<BlockWorld.SourceTri> tris = MapElements.SourceTris(p, m);
        string name = ElementName(m);
        if (tris.Count == 0)
        {
            Say($"{name}: nothing solid to convert", 5);
            return;
        }
        long cells = BlockWorld.ConvertCells(tris, g);
        if (cells > ConvertCellsMax)
        {
            Say($"{name} is {cells:N0} cells at grid {g * BlockWorld.Unit:0.##}: too many, pick a bigger grid (at most {ConvertCellsMax:N0})", 6);
            return;
        }
        string? importsBefore = ImportsText();
        int stateBefore = _state;
        (byte[]? before, long v) = BeginEdit(false);
        int made = _world.Convert(tris, g);
        if (made > 0)
        {
            MarkConverted(m);
            _doc.Markers.Remove(m);
            _picked = null;
            _hover = null;
            _markerVersion++;
        }
        EndEdit(before, v, false, "convert an element to blocks");
        NoteImports(stateBefore, importsBefore);
        Remesh();
        Say(made == 0 ? $"{name}: no blocks came out (it's outside the world or flat); the element stays"
            : $"{name} converted: {made:N0} blocks at grid {g * BlockWorld.Unit:0.##}, the element removed (Ctrl+Z undoes); repaint with PAINT", 8);
    }

    // owner 2026-11-28 [927d4f94]: a game element went into blocks, so PUBLISH refuses the map (MapLicence.Refusal); the
    // record rides undo with the import records (NoteImports), so Ctrl+Z on the convert lifts it
    void MarkConverted(MapMarker m)
    {
        string name = ElementName(m);
        _doc.ConvertedElements ??= new List<string>();
        _doc.ConvertedElements.Remove(name);
        _doc.ConvertedElements.Add(name);
    }

    // an element as players read it: a starter's label ("stone pedestal (Elder Passage)"), else its part and room
    static string ElementName(MapMarker m) =>
        MapElements.Starters.FirstOrDefault(s => s.Room == m.Room && s.Node == m.Part)?.Label is { Length: > 0 } l
            ? char.ToLowerInvariant(l[0]) + l[1..]
            : m.Part == null ? MapElements.RoomLabel(m.Room ?? "") : $"{m.Part} ({MapElements.RoomLabel(m.Room ?? "")})";

    // From / Part: the next room (its whole room) or the next part of the room
    bool StepElement(MapMarker m, string label, int dir)
    {
        if (label == "Element")
        {
            int n = MapElements.Starters.Length;
            int k = Array.FindIndex(MapElements.Starters, s => s.Room == m.Room && s.Node == m.Part);
            MapElements.Starter s = MapElements.Starters[(((k < 0 ? 0 : k) + dir) % n + n) % n];
            (m.Room, m.Part) = (s.Room, s.Node);
            return true;
        }
        if (label == "From")
        {
            IReadOnlyList<RoomMetadata> rooms = MapElements.Rooms();
            if (rooms.Count == 0) return true;
            int k = rooms.ToList().FindIndex(r => r.Name == m.Room);
            m.Room = rooms[((k < 0 ? 0 : k) + dir + rooms.Count) % rooms.Count].Name;
            m.Part = null;
            return true;
        }
        if (label == "Part")
        {
            IReadOnlyList<MapElements.PartEntry> parts = MapElements.Parts(m.Room ?? "");
            if (parts.Count == 0) return true;
            int k = parts.ToList().FindIndex(x => x.Node == m.Part);
            // the next part that has something to draw (a node can be all sky or empty)
            for (int n = 1; n <= parts.Count; n++)
            {
                string? node = parts[((k < 0 ? 0 : k) + dir * n % parts.Count + parts.Count * 2) % parts.Count].Node;
                if (MapElements.Get(m.Room, node) == null) continue;
                m.Part = node;
                break;
            }
            return true;
        }
        return false;
    }

    // the element under the ray (Select tool): the smallest box it's inside or hits, so a whole room doesn't hide its parts
    (MapMarker? M, float T) ElementUnder(Vector3 o, Vector3 d, float wall)
    {
        MapMarker? best = null;
        float bestT = float.MaxValue, bestSize = float.MaxValue;
        foreach (MapMarker m in _doc.Markers)
        {
            if (m.Kind != MapMarker.Element || MapElements.Get(m) is not MapElements.Piece p) continue;
            (Vector3 lo, Vector3 hi) = MapElements.Box(p, m);
            Vector3 s = hi - lo;
            float size = s.X * s.Y * s.Z;
            if (RayBox(o, d, lo, hi) is float t && t <= wall && size < bestSize)
            {
                (best, bestT, bestSize) = (m, t, size);
            }
        }
        return (best, bestT);
    }

    // the outline: the piece's turned box
    static void ElementBoxLines(List<float> lines, MapMarker m, Vector3 c)
    {
        if (MapElements.Get(m) is not MapElements.Piece p) return;
        Vector3[] k = MapElements.Corners(p, m);
        for (int i = 0; i < 8; i++)
        {
            for (int bit = 1; bit < 8; bit <<= 1)
            {
                if ((i & bit) == 0) Line(lines, k[i], k[i | bit], c);
            }
        }
    }

    // an element that can't be read (no import, or its part is gone) shows as a small red cross on its spot
    void ElementMarkLines(List<float> lines, MapMarker m)
    {
        if (MapElements.Get(m) != null) return;
        var c = new Vector3(1, 0.3f, 0.3f);
        Vector3 p = MarkerPos(m) + new Vector3(0, 0.05f, 0);
        Line(lines, p + new Vector3(-1, 0, -1), p + new Vector3(1, 0, 1), c);
        Line(lines, p + new Vector3(-1, 0, 1), p + new Vector3(1, 0, -1), c);
    }

    // ---- the picture: each (room, part) uploaded once, drawn per marker through its transform ----

    void ElementContextLost() => _elemGl.Clear();

    ElementGl? ElementBuffers(MapElements.Piece p)
    {
        if (_elemGl.TryGetValue((p.Room, p.Part), out ElementGl? gl)) return gl;
        gl = new ElementGl();
        var data = new List<float>();
        for (int pass = 0; pass < 3; pass++)
        {
            foreach (GeometryBaker.Batch b in p.Batches)
            {
                bool blend = b.Pixels != null && Array.Exists(b.Pixels, x => (uint)x >> 24 < 255);
                // see-through: the texels' alpha, or the material's own (the Weapons Complex glass is alpha 16 of 31)
                int kind = b.Additive ? 2 : blend || b.Translucent || b.MatAlpha < 31 ? 1 : 0;
                if (kind != pass || b.Verts.Count == 0) continue;
                int first = data.Count / Stride;
                for (int v = 0; v + GeometryBaker.StrideWorld <= b.Verts.Count; v += GeometryBaker.StrideWorld)
                {
                    data.Add(b.Verts[v]); data.Add(b.Verts[v + 1]); data.Add(b.Verts[v + 2]);
                    data.Add(b.Verts[v + 8]); data.Add(b.Verts[v + 9]); data.Add(b.Verts[v + 10]);
                    data.Add(b.Verts[v + 6]); data.Add(b.Verts[v + 7]);
                }
                int tex = 0;
                if (b.Pixels != null && b.W > 0 && b.H > 0)
                {
                    var rgba = new byte[b.Pixels.Length * 4];
                    Buffer.BlockCopy(b.Pixels, 0, rgba, 0, rgba.Length);   // red in the low byte, as the sky's
                    if (b.MatAlpha < 31 && !b.Additive)
                    {
                        for (int i = 3; i < rgba.Length; i += 4) rgba[i] = (byte)(rgba[i] * Math.Max(0, b.MatAlpha) / 31);
                    }
                    var ids = new int[1];
                    GLES30.GlGenTextures(1, ids, 0);
                    tex = ids[0];
                    gl.Textures.Add(tex);
                    GLES30.GlBindTexture(GLES30.GlTexture2d, tex);
                    GLES30.GlPixelStorei(GLES30.GlUnpackAlignment, 1);
                    GLES30.GlTexImage2D(GLES30.GlTexture2d, 0, GLES30.GlRgba, b.W, b.H, 0, GLES30.GlRgba, GLES30.GlUnsignedByte, rgba);
                    GLES30.GlTexParameteri(GLES30.GlTexture2d, GLES30.GlTextureWrapS, GLES30.GlRepeat);
                    GLES30.GlTexParameteri(GLES30.GlTexture2d, GLES30.GlTextureWrapT, GLES30.GlRepeat);
                    GLES30.GlTexParameteri(GLES30.GlTexture2d, GLES30.GlTextureMinFilter, GLES30.GlNearest);
                    GLES30.GlTexParameteri(GLES30.GlTexture2d, GLES30.GlTextureMagFilter, GLES30.GlNearest);
                }
                gl.Batches.Add((tex, first, data.Count / Stride - first, kind));
            }
        }
        var id = new int[1];
        GLES30.GlGenVertexArrays(1, id, 0); gl.Vao = id[0];
        GLES30.GlGenBuffers(1, id, 0); gl.Vbo = id[0];
        GLES30.GlBindVertexArray(gl.Vao);
        GLES30.GlBindBuffer(GLES30.GlArrayBuffer, gl.Vbo);
        GLES30.GlEnableVertexAttribArray(0);
        GLES30.GlVertexAttribPointer(0, 3, GLES30.GlFloat, false, Stride * 4, 0);
        GLES30.GlEnableVertexAttribArray(1);
        GLES30.GlVertexAttribPointer(1, 3, GLES30.GlFloat, false, Stride * 4, 12);
        GLES30.GlEnableVertexAttribArray(2);
        GLES30.GlVertexAttribPointer(2, 2, GLES30.GlFloat, false, Stride * 4, 24);
        float[] arr = data.ToArray();
        GLES30.GlBufferData(GLES30.GlArrayBuffer, arr.Length * 4, arr, GLES30.GlStaticDraw);
        GLES30.GlBindVertexArray(0);
        _elemGl[(p.Room, p.Part)] = gl;
        return gl;
    }

    // blended = false: the solid layers (before the blocks); true: the see-through and glow layers after them, no depth write
    void DrawElements(Matrix4 viewProjection, bool blended)
    {
        if (!_doc.Markers.Any(m => m.Kind == MapMarker.Element) && FigureSpot() == null) return;
        GLES30.GlActiveTexture(GLES30.GlTexture0);
        GLES30.GlUniform1i(_uTex, 0);
        GLES30.GlUniform2f(_uScroll, 0, 0);
        if (blended)
        {
            GLES30.GlEnable(GLES30.GlBlend);
            GLES30.GlDepthMask(false);
        }
        foreach (MapMarker m in _doc.Markers)
        {
            if (m.Kind != MapMarker.Element || !Shown(m) || MapElements.Get(m) is not MapElements.Piece p || ElementBuffers(p) is not ElementGl gl) continue;
            GLES30.GlBindVertexArray(gl.Vao);
            GLES30.GlUniformMatrix4fv(_uMvp, 1, false, Floats(MapElements.Transform(p, m) * viewProjection), 0);
            foreach ((int tex, int first, int count, int pass) in gl.Batches)
            {
                if ((pass > 0) != blended) continue;
                if (blended) GLES30.GlBlendFunc(GLES30.GlSrcAlpha, pass == 2 ? GLES30.GlOne : GLES30.GlOneMinusSrcAlpha);
                GLES30.GlUniform1f(_uAlpha, blended ? 0.999f : 1);
                GLES30.GlUniform1f(_uTextured, tex != 0 && !_showSurf ? 1 : 0);
                if (tex != 0) GLES30.GlBindTexture(GLES30.GlTexture2d, tex);
                GLES30.GlDrawArrays(GLES30.GlTriangles, first, count);
            }
        }
        DrawFigure(viewProjection, blended);
        GLES30.GlDisable(GLES30.GlBlend);
        GLES30.GlDepthMask(true);
        GLES30.GlUniform1f(_uAlpha, 1);
        GLES30.GlUniform1f(_uTextured, 0);
        GLES30.GlUniformMatrix4fv(_uMvp, 1, false, Floats(viewProjection), 0);
        GLES30.GlBindVertexArray(_vao);
    }
}
