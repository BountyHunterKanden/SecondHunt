using System;
using System.Collections.Generic;
using System.Linq;
using MphRead;
using MphRead.Formats;
using MphRecomp.Render;
using OpenTK.Mathematics;

namespace MphRecomp.Arenas.Editor
{
    // Q9 elements (docs/MAP_EDITOR.md section 4b): pieces of the vanilla rooms (the MP arenas and the campaign rooms) placed
    // in a map. An element marker names a room and one node of its model (or the whole room); the editor and PLAY read that
    // room from the player's own imported game, like the sky and the block textures, so nothing of it is stored in the map
    // or shipped (section 9.1). A piece is baked here once (world units, as in its room), shared by the editor's picture,
    // the compiled collision and RoomEntity's draw (RoomMetadata.HostElements). Its anchor is the bottom middle of its box:
    // the marker's X Y Z is where that stands, Yaw turns it about it.
    public static class MapElements
    {
        public sealed class Piece
        {
            public string Room = "";
            public string? Part;                       // the node's name; null = the whole room
            public List<GeometryBaker.Batch> Batches = new();
            public Vector3 Min, Max;                   // its box in its own room
            public int Tris;
            public Vector3 Anchor => new((Min.X + Max.X) / 2, Min.Y, (Min.Z + Max.Z) / 2);
            public Vector3 Size => Max - Min;
        }

        public readonly record struct PartEntry(string? Node, int Depth, string Label);

        // Where a starter element goes: on a floor, flat against a wall, standing in an opening it cuts through a wall
        // (a window), or hanging from a ceiling
        public enum Mount { Floor, Wall, Window, Ceiling }

        public sealed record Starter(string Label, string Room, string Node, Mount Mount, bool Lit = false);

        // The map maker's element list (owner 2026-11-26: "we should just start with a few basic provable elements like a
        // glass pannel or window that slots onto a wall, or a handful of lights, maybe some crates and similar objects"):
        // single pieces of the game's rooms, each looked at in the editor (Tools -mmsurvey elemnodes lists the candidates).
        // Lit ones also put a light where they glow. The whole room / node browser stays for developer mode.
        public static readonly Starter[] Starters =
        {
            new("Glass pane (Weapons Complex)", "MP8 FIRE CONTROL", "polySurface1876", Mount.Window),
            new("Glass tube (Weapons Complex)", "MP8 FIRE CONTROL", "Pipe4+Pipe3", Mount.Floor),   // the glass and the collar rings that close its notched ends
            new("Hanging lantern (Sic Transit)", "MP12 SIC TRANSIT", "lampB", Mount.Ceiling, Lit: true),
            new("Ceiling light ring (Celestial Gateway)", "UNIT2 LANDING BAY", "_mpucrosslightring", Mount.Ceiling, Lit: true),
            new("Floor light pad (Fuel Stack)", "MP13 ACCELERATOR", "pCylinder30", Mount.Floor, Lit: true),
            new("Console box (Data Shrine)", "MP1 SANCTORUS", "_s01_s03InfoBoxA", Mount.Floor),
            new("Stone pedestal (Elder Passage)", "MP4 HIGHGROUND - EXPANDED", "polySurface218", Mount.Floor),
            new("Ice crystals (Sic Transit)", "MP12 SIC TRANSIT", "crystalsE", Mount.Floor),
            new("Rock (Piston Cave)", "UNIT1_C5", "pCylinder123", Mount.Floor),
        };

        public static string MountName(Mount m) => m switch
        {
            Mount.Wall => "on a wall",
            Mount.Window => "in a wall (cuts its opening)",
            Mount.Ceiling => "under a ceiling",
            _ => "on a floor",
        };

        static List<RoomMetadata>? _rooms;
        static readonly Dictionary<string, List<PartEntry>> _parts = new();
        static readonly Dictionary<(string, string?), Piece?> _pieces = new();

        // the rooms a piece can come from: the MP arenas first, then the campaign rooms (no First Hunt, test or hybrid rooms)
        public static IReadOnlyList<RoomMetadata> Rooms() => _rooms ??= Metadata.RoomList
            .Where(r => !r.FirstHunt && !r.Hybrid && !r.Name.StartsWith("Level", StringComparison.Ordinal) && r.Name != "E3 level"
                && r.Name != "E3 FIRST HUNT" && !r.Name.StartsWith("biodefense", StringComparison.OrdinalIgnoreCase))
            .OrderBy(r => r.Multiplayer ? 0 : 1).ToList();

        public static string RoomLabel(RoomMetadata r) => r.InGameName is { Length: > 0 } g && g != r.Name ? $"{g} ({r.Name})" : r.Name;

        public static string RoomLabel(string room) => Metadata.RoomMetadata.TryGetValue(room, out RoomMetadata? r) ? RoomLabel(r) : room;

        // the room's model, or null when it can't be read (no import yet)
        static Model? ModelOf(string room)
        {
            try
            {
                return Read.GetRoomModelInstance(room).Model;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Map maker element {room}: {ex.Message}");
                return null;
            }
        }

        // the sky's nodes of a room (MapSkies): left out of its pieces (THE SKY draws those)
        static bool IsSky(string room, string name) => MapSkies.All.Any(s => s.Room == room && Array.IndexOf(s.Nodes, name) >= 0);

        // the sky's node names of a room (what RoomEntity leaves out of its pieces)
        public static IReadOnlyList<string> SkyNodes(string room) => MapSkies.All.Where(s => s.Room == room).SelectMany(s => s.Nodes).Distinct().ToList();

        static bool HasMesh(Model model, int index)
        {
            Node node = model.Nodes[index];
            if (node.MeshCount > 0) return true;
            for (int i = node.ChildIndex; i != -1; i = model.Nodes[i].NextIndex)
            {
                if (HasMesh(model, i)) return true;
            }
            return false;
        }

        // the room's pieces: "whole room" first, then every node with something to draw (in its tree order, indented by its
        // depth); a name the model uses twice is listed once (a marker finds a node by name: the first one)
        public static IReadOnlyList<PartEntry> Parts(string room)
        {
            if (_parts.TryGetValue(room, out List<PartEntry>? list)) return list;
            list = new List<PartEntry>();
            Model? model = ModelOf(room);
            if (model != null)
            {
                list.Add(new PartEntry(null, 0, "whole room"));
                var seen = new HashSet<string>();
                void Walk(int index, int depth)
                {
                    Node node = model.Nodes[index];
                    if (IsSky(room, node.Name) || !HasMesh(model, index)) return;
                    if (seen.Add(node.Name)) list.Add(new PartEntry(node.Name, depth, new string(' ', depth * 2) + node.Name));
                    for (int i = node.ChildIndex; i != -1; i = model.Nodes[i].NextIndex) Walk(i, depth + 1);
                }
                for (int i = 0; i < model.Nodes.Count; i++)
                {
                    if (model.Nodes[i].ParentIndex == -1) Walk(i, 0);
                }
            }
            _parts[room] = list;
            return list;
        }

        static void EnableTree(Model model, int index, string room)
        {
            Node node = model.Nodes[index];
            if (IsSky(room, node.Name)) return;
            node.Enabled = true;
            for (int i = node.ChildIndex; i != -1; i = model.Nodes[i].NextIndex) EnableTree(model, i, room);
        }

        // the nodes a part names: one node, or several joined by '+' when the game builds the thing from more than one node
        // (the glass tube's glass and its collar rings); a map stores the joined name like any other part
        public static string[] NodeNames(string? part) =>
            part == null ? Array.Empty<string>() : part.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        // the node a part names (the first with that name), -1 when there's none
        public static int NodeIndex(Model model, string? part)
        {
            if (part == null) return -1;
            for (int i = 0; i < model.Nodes.Count; i++)
            {
                if (model.Nodes[i].Name == part) return i;
            }
            return -1;
        }

        // the nodes a piece draws from (the roots of its trees): the named node, or every top node for the whole room
        public static List<int> Roots(Model model, string? part)
        {
            if (part != null)
            {
                // every named node, or none when one is missing (a piece is all of its nodes or nothing)
                var list = new List<int>();
                foreach (string name in NodeNames(part))
                {
                    int at = NodeIndex(model, name);
                    if (at < 0) return new List<int>();
                    if (!list.Contains(at)) list.Add(at);
                }
                return list;
            }
            return Enumerable.Range(0, model.Nodes.Count).Where(i => model.Nodes[i].ParentIndex == -1).ToList();
        }

        // switches on just the piece's trees (sky nodes stay off); returns what to put back
        public static bool[] EnableOnly(Model model, string room, string? part)
        {
            var was = new bool[model.Nodes.Count];
            for (int i = 0; i < was.Length; i++) { was[i] = model.Nodes[i].Enabled; model.Nodes[i].Enabled = false; }
            foreach (int r in Roots(model, part)) EnableTree(model, r, room);
            return was;
        }

        // the baked piece (cached), or null when its room can't be read or it names no node there
        public static Piece? Get(string? room, string? part)
        {
            if (string.IsNullOrEmpty(room)) return null;
            if (_pieces.TryGetValue((room, part), out Piece? piece)) return piece;
            piece = null;
            Model? model = ModelOf(room);
            if (model != null && (part == null || Roots(model, part).Count > 0))
            {
                bool[] was = EnableOnly(model, room, part);
                try
                {
                    piece = Measured(new Piece { Room = room, Part = part, Batches = GeometryBaker.Bake(model, new float[3], out _, skipDisabledNodes: true) });
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"Map maker element {room} / {part ?? "whole room"}: {ex.Message}");
                }
                finally
                {
                    for (int i = 0; i < was.Length; i++) model.Nodes[i].Enabled = was[i];
                }
            }
            _pieces[(room, part)] = piece;
            return piece;
        }

        // its box and triangle count; null = nothing drawn
        static Piece? Measured(Piece p)
        {
            Vector3 min = new(float.MaxValue), max = new(float.MinValue);
            foreach (GeometryBaker.Batch b in p.Batches)
            {
                for (int v = 0; v + GeometryBaker.StrideWorld <= b.Verts.Count; v += GeometryBaker.StrideWorld)
                {
                    var at = new Vector3(b.Verts[v], b.Verts[v + 1], b.Verts[v + 2]);
                    min = Vector3.ComponentMin(min, at);
                    max = Vector3.ComponentMax(max, at);
                }
                p.Tris += b.Verts.Count / GeometryBaker.StrideWorld / 3;
            }
            if (p.Tris == 0) return null;
            (p.Min, p.Max) = (min, max);
            return p;
        }

        // E7b the scale figure: Samus in her idle pose (as the 3D viewer poses the hunters), from the player's import;
        // null = no import (the editor draws her outline instead)
        public const string FigureRoom = "(scale figure)", FigureModel = "Samus_lod0";
        public const float FigureHeight = 1.58f;   // Samus's idle top above the floor (measured 2026-10-09), for the outline

        public static Piece? Figure()
        {
            if (_pieces.TryGetValue((FigureRoom, FigureModel), out Piece? piece)) return piece;
            piece = null;
            try
            {
                ModelInstance inst = Read.GetModelInstance(FigureModel);
                const int idle = 8;
                bool posed = false;
                if (inst.Model.AnimationGroups.Any && idle < inst.Model.AnimationGroups.Node.Count)
                {
                    inst.SetAnimation(idle);
                    if (inst.AnimInfo.Node.Group != null && inst.AnimInfo.Node.Group.Count > 0)
                    {
                        inst.Model.AnimateNodes(0, false, Matrix4.Identity, Vector3.One, inst.AnimInfo);
                        posed = true;
                    }
                }
                piece = Measured(new Piece { Room = FigureRoom, Part = FigureModel,
                    Batches = GeometryBaker.Bake(inst.Model, new float[3], out _, useAnimation: posed, useMatrixStack: true) });
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Map maker scale figure: {ex.Message}");
            }
            _pieces[(FigureRoom, FigureModel)] = piece;
            return piece;
        }

        // E7b a map started from a game arena: the whole room as one element where the game has it (so its own start
        // points and pickups line up), and those as the map's markers (the 4-player Battle layer of a multiplayer room, the
        // first visit of a campaign room). Only references and spots: the room's geometry stays in the player's import.
        // Its room objects come too where the map has a kind for them: jump pads (landing where the game's launch comes
        // down on the room's floors), teleporters within the room, doors (their type and lock) and force fields; a door
        // that led to another room is only a door here (a map is one room). Moving platforms are left out.
        public static (List<MapMarker> Markers, string? Refused) ArenaBase(string room)
        {
            var markers = new List<MapMarker>();
            if (Get(room, null) is not Piece p) return (markers, "that room has nothing to draw (is the game imported?)");
            Vector3 at = p.Anchor;
            var whole = new MapMarker { Kind = MapMarker.Element, Room = room, Part = null, X = at.X, Y = at.Y, Z = at.Z, Yaw = 0 };
            markers.Add(whole);
            List<(Vector3 A, Vector3 B, Vector3 C)>? floors = null;
            int objId = 0;
            static float YawOf(Vector3 f)
            {
                float yaw = MathF.Atan2(f.X, -f.Z);
                return yaw < 0 ? yaw + MathF.Tau : yaw;
            }
            try
            {
                RoomMetadata meta = Metadata.RoomMetadata[room];
                if (meta.EntityPath == null) return (markers, null);
                int layer = meta.Multiplayer ? Metadata.GetMultiplayerEntityLayer(GameMode.Battle, 4) : 0;
                foreach (Entity e in Read.GetEntities(meta.EntityPath, layer, meta.FirstHunt))
                {
                    if (e is Entity<PlayerSpawnEntityData> sp)
                    {
                        if (sp.Data.Availability == 2) continue;   // bot-only (First Hunt)
                        Vector3 f = e.FacingVector;
                        float yaw = MathF.Atan2(f.X, -f.Z);
                        if (yaw < 0) yaw += MathF.Tau;
                        markers.Add(new MapMarker { Kind = MapMarker.Spawn, X = e.Position.X, Y = e.Position.Y, Z = e.Position.Z, Yaw = yaw });
                    }
                    else if (e is Entity<ItemSpawnEntityData> it && it.Data.Enabled != 0 && it.Data.ItemType >= 0)
                    {
                        markers.Add(new MapMarker { Kind = MapMarker.Item, ItemType = (int)it.Data.ItemType, X = e.Position.X, Y = e.Position.Y, Z = e.Position.Z });
                    }
                    else if (e is Entity<JumpPadEntityData> jp && jp.Data.Active != 0)
                    {
                        Vector3 dir = jp.Data.BeamVector.ToFloatVector();
                        if (dir.LengthSquared < 1e-8f) continue;
                        // the game turns the beam vector by the pad's own facing and up (JumpPadEntity)
                        Matrix4 turn = MphRead.Entities.EntityBase.GetTransformMatrix(e.FacingVector, e.UpVector);
                        Vector3 launch = Vector3.TransformNormal(dir.Normalized(), turn) * jp.Data.Speed.FloatValue;
                        floors ??= Triangles(p, whole).Where(t => Vector3.Cross(t.B - t.A, t.C - t.A).Normalized().Y > 0.5f).ToList();
                        Vector3 to = PadLanding(e.Position, launch, floors, p.Min, p.Max);
                        markers.Add(new MapMarker { Kind = MapMarker.Pad, X = e.Position.X, Y = e.Position.Y, Z = e.Position.Z, TX = to.X, TY = to.Y, TZ = to.Z });
                    }
                    else if (e is Entity<TeleporterEntityData> tp && tp.Data.Active != 0 && tp.Data.Invisible == 0
                        && tp.Data.EntityFilename.MarshalString() == "")
                    {
                        Vector3 to = tp.Data.TargetPosition.ToFloatVector();
                        if ((to - e.Position).Length <= 2) continue;   // the map's teleporters need a jump of more than 2
                        markers.Add(new MapMarker { Kind = MapMarker.Tele, X = e.Position.X, Y = e.Position.Y, Z = e.Position.Z, TX = to.X, TY = to.Y, TZ = to.Z,
                            Yaw = YawOf(e.FacingVector) });
                    }
                    else if (e is Entity<DoorEntityData> door)
                    {
                        // the compiler's lock sums backwards: palette 0-7 a beam, 8 bomb, 9 sealed
                        uint pal = door.Data.PaletteId;
                        int lk = door.Data.Locked == 0 ? 0 : pal <= 7 ? (int)pal + 1 : pal == 8 ? MapMarker.DoorLockBomb : MapMarker.DoorLockSealed;
                        markers.Add(new MapMarker { Kind = MapMarker.Object, ItemType = MapMarker.ObjDoor, Id = ++objId, Variant = Math.Clamp((int)door.Data.DoorType, 0, 3),
                            Lock = lk, X = e.Position.X, Y = e.Position.Y, Z = e.Position.Z, TX = e.Position.X, TY = e.Position.Y, TZ = e.Position.Z, Yaw = YawOf(e.FacingVector) });
                    }
                    else if (e is Entity<ForceFieldEntityData> ff)
                    {
                        // the entity is the field's middle (Width / Height are halves); the marker stands on its bottom
                        float hw = ff.Data.Width.FloatValue, hh = ff.Data.Height.FloatValue;
                        markers.Add(new MapMarker { Kind = MapMarker.Object, ItemType = MapMarker.ObjField, Id = ++objId, Lock = ff.Data.Type < 8 ? (int)ff.Data.Type : 8,
                            SX = hw * 2, SY = hh * 2, Off = ff.Data.Active == 0, X = e.Position.X, Y = e.Position.Y - hh, Z = e.Position.Z,
                            TX = e.Position.X, TY = e.Position.Y - hh, TZ = e.Position.Z, Yaw = YawOf(e.FacingVector) });
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Map maker arena base {room}: {ex.Message}");
            }
            return (markers, null);
        }

        public static Piece? Get(MapMarker m) => m.Kind == MapMarker.Element ? Get(m.Room, m.Part) : null;

        // from the piece's own room into the map: its anchor onto the marker's spot, turned by its Yaw (as a shape turns)
        public static Matrix4 Transform(Piece p, MapMarker m) =>
            Matrix4.CreateTranslation(-p.Anchor) * Matrix4.CreateFromQuaternion(Quaternion.FromAxisAngle(Vector3.UnitY, m.Yaw))
            * Matrix4.CreateTranslation(m.X, m.Y, m.Z);

        // the piece's box in the map (round its turned box)
        public static (Vector3 Lo, Vector3 Hi) Box(Piece p, MapMarker m)
        {
            Matrix4 t = Transform(p, m);
            Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
            foreach (Vector3 c in Corners(p, m, t))
            {
                lo = Vector3.ComponentMin(lo, c);
                hi = Vector3.ComponentMax(hi, c);
            }
            return (lo, hi);
        }

        // the piece's turned box corners in the map (corner k has X high when k & 1, Y when k & 2, Z when k & 4)
        public static Vector3[] Corners(Piece p, MapMarker m, Matrix4? t = null)
        {
            Matrix4 tr = t ?? Transform(p, m);
            var c = new Vector3[8];
            for (int k = 0; k < 8; k++)
            {
                var at = new Vector3((k & 1) == 0 ? p.Min.X : p.Max.X, (k & 2) == 0 ? p.Min.Y : p.Max.Y, (k & 4) == 0 ? p.Min.Z : p.Max.Z);
                c[k] = Vector3.TransformPosition(at, tr);
            }
            return c;
        }

        // the piece's solid triangles in the map (glow layers are drawn only), for the collision
        public static IEnumerable<(Vector3 A, Vector3 B, Vector3 C)> Triangles(Piece p, MapMarker m)
        {
            Matrix4 t = Transform(p, m);
            foreach (GeometryBaker.Batch b in p.Batches)
            {
                if (b.Additive) continue;
                int s = GeometryBaker.StrideWorld;
                for (int v = 0; v + s * 3 <= b.Verts.Count; v += s * 3)
                {
                    Vector3 a = Vector3.TransformPosition(new Vector3(b.Verts[v], b.Verts[v + 1], b.Verts[v + 2]), t);
                    Vector3 bb = Vector3.TransformPosition(new Vector3(b.Verts[v + s], b.Verts[v + s + 1], b.Verts[v + s + 2]), t);
                    Vector3 c = Vector3.TransformPosition(new Vector3(b.Verts[v + 2 * s], b.Verts[v + 2 * s + 1], b.Verts[v + 2 * s + 2]), t);
                    if (Vector3.Cross(bb - a, c - a).LengthSquared < 1e-8f) continue;
                    yield return (a, bb, c);
                }
            }
        }

        // where a vanilla pad's launch comes down: the flight (MapPads' physics) traced tick by tick against the room's
        // upward faces; null = it never lands on one
        // where a vanilla pad's flight comes down on the room's floors. Missing one (a straight-up pad the player steers off
        // in the air, or a throw over a gap): the flight's high point for a straight-up pad, so the map's pad throws as
        // high, else the flight's last point inside the room's box (lo .. hi)
        static Vector3 PadLanding(Vector3 pad, Vector3 launch, List<(Vector3 A, Vector3 B, Vector3 C)> floors, Vector3 lo, Vector3 hi)
        {
            List<Vector3> arc = MapPads.Fly(pad, launch, pad.Y - 400, out _);
            bool upward = launch.Xz.Length < 0.15f * MathF.Abs(launch.Y);
            for (int i = 1; i < arc.Count; i++)
            {
                Vector3 a = arc[i - 1], b = arc[i];
                if (b.Y >= a.Y) continue;
                Vector3 d = b - a;
                float best = float.MaxValue;
                foreach ((Vector3 t0, Vector3 t1, Vector3 t2) in floors)
                {
                    if (SegmentHit(a, d, t0, t1, t2) is float s && s < best) best = s;
                }
                if (best > 1) continue;
                Vector3 hit = a + d * best;
                if (upward && (hit.Xz - pad.Xz).Length < 1 && hit.Y < pad.Y + 1) break;   // back down on itself
                return hit;
            }
            int top = 0;
            for (int i = 1; i < arc.Count; i++)
            {
                if (arc[i].Y > arc[top].Y) top = i;
            }
            if (!upward)
            {
                int last = -1;
                for (int i = top; i < arc.Count; i++)
                {
                    Vector3 q = arc[i];
                    if (q.X < lo.X || q.X > hi.X || q.Y < lo.Y || q.Z < lo.Z || q.Z > hi.Z) break;
                    last = i;
                }
                if (last >= 0 && (arc[last].Xz - pad.Xz).Length >= 1) return arc[last];
            }
            return arc.Count > 0 && (arc[top] - pad).Length > 0.5f ? arc[top] : pad + new Vector3(0, 3, 0);
        }

        // Moller-Trumbore on the segment o .. o + d: the hit's fraction along it, or null
        static float? SegmentHit(Vector3 o, Vector3 d, Vector3 a, Vector3 b, Vector3 c)
        {
            Vector3 e1 = b - a, e2 = c - a, h = Vector3.Cross(d, e2);
            float det = Vector3.Dot(e1, h);
            if (MathF.Abs(det) < 1e-9f) return null;
            float inv = 1 / det;
            Vector3 s = o - a;
            float u = Vector3.Dot(s, h) * inv;
            if (u < 0 || u > 1) return null;
            Vector3 q = Vector3.Cross(s, e1);
            float v = Vector3.Dot(d, q) * inv;
            if (v < 0 || u + v > 1) return null;
            float t = Vector3.Dot(e2, q) * inv;
            return t >= 0 && t <= 1 ? t : null;
        }

        // E8 convert to blocks: the solid triangles as convert sources, each with the auto texture for its facing
        public static List<BlockWorld.SourceTri> SourceTris(Piece p, MapMarker m)
        {
            var tris = new List<BlockWorld.SourceTri>();
            foreach ((Vector3 a, Vector3 b, Vector3 c) in Triangles(p, m))
            {
                Vector3 n = Vector3.Normalize(Vector3.Cross(b - a, c - a));
                tris.Add(new BlockWorld.SourceTri(a, b, c, TextureLibrary.AutoFor(n), 0, 0));
            }
            return tris;
        }

        // after Read.ClearCache: the baked pieces stay good (they're copies), only the parts lists are cheap to keep too
        public static void Forget()
        {
            _pieces.Clear();
            _parts.Clear();
        }
    }
}
