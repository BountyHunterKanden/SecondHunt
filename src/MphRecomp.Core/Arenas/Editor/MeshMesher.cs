using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using Tri = MphRecomp.Arenas.Editor.BlockMesher.Tri;

namespace MphRecomp.Arenas.Editor
{
    // MAP MAKER E7a: mesh markers -> triangles, the same Tri the blocks and shapes give. A mesh marker places one imported
    // piece (MeshImport, by Part): scaled by SX (0 = 1), turned by Yaw about the file's origin and moved to X Y Z. Its
    // Tex / Surf / Grip win over what the material's name says when set. The material's words split the triangles four
    // ways: Solid (drawn and collided), DrawOnly (noclip), CollideOnly (invisible) and Water (drawn, swimmable boxes).
    // Mesh triangles carry Min = (-2, -2, -2) and Size = the marker's index, so nothing takes them for a leaf or a shape.
    public static class MeshMesher
    {
        public static readonly Vector3i MeshMin = new(-2, -2, -2);

        public sealed class Result
        {
            public readonly List<Tri> Solid = new(), DrawOnly = new(), CollideOnly = new();
            // 9.3 T1: with packs on, pieces with their own picture draw it: Tex = MapTexturePack.Base + slot
            public readonly List<MapTexturePack.Slot> Slots = new();
            public readonly List<(Vector3 Min, Vector3 Max)> Water = new();
            public int Count => Solid.Count + DrawOnly.Count + CollideOnly.Count;
        }

        // pack (PLAY and PUBLISH builds, MapCompiler.Bake): pieces with their own picture and UVs use them; the editor's view
        // (pack off) keeps the library texture they fall back to
        public static Result Build(IReadOnlyList<MapMarker> markers, TextureLibrary? textures, bool pack = false)
        {
            var r = new Result();
            for (int i = 0; i < markers.Count; i++)
            {
                MapMarker m = markers[i];
                if (m.Kind != MapMarker.Mesh || m.Off) continue;
                MeshImport.Piece? p = MeshImport.Get(m);
                if (p != null) Add(r, m, p, i, textures, pack);
            }
            return r;
        }

        public static float ScaleOf(MapMarker m) => m.SX > 0 ? m.SX : 1;

        public static Vector3 Place(MapMarker m, Vector3 v) =>
            Vector3.Transform(v * ScaleOf(m), Quaternion.FromAxisAngle(Vector3.UnitY, m.Yaw)) + new Vector3(m.X, m.Y, m.Z);

        // the placed piece's box (its eight corners placed)
        public static (Vector3 Min, Vector3 Max) Bounds(MapMarker m, MeshImport.Piece p)
        {
            Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
            for (int k = 0; k < 8; k++)
            {
                Vector3 c = Place(m, new Vector3((k & 1) == 0 ? p.Min.X : p.Max.X, (k & 2) == 0 ? p.Min.Y : p.Max.Y, (k & 4) == 0 ? p.Min.Z : p.Max.Z));
                lo = Vector3.ComponentMin(lo, c);
                hi = Vector3.ComponentMax(hi, c);
            }
            return (lo, hi);
        }

        static void Add(Result r, MapMarker m, MeshImport.Piece p, int index, TextureLibrary? textures, bool pack)
        {
            (int matTex, byte matSurf, int flags) = MeshImport.Material(p.Material, textures);
            int tex = m.Tex != 0 ? m.Tex : matTex;
            byte surf = m.Surf != 0 ? (byte)m.Surf : matSurf, grip = (byte)m.Grip;
            List<Tri> into = (flags & MeshImport.FlagInvisible) != 0 ? r.CollideOnly
                : (flags & (MeshImport.FlagNoClip | MeshImport.FlagWater)) != 0 ? r.DrawOnly : r.Solid;
            if ((flags & MeshImport.FlagWater) != 0) r.Water.Add(Bounds(m, p));
            if (tex == 0 && (flags & MeshImport.FlagWater) != 0) tex = MapCompiler.WaterTexture;
            float[] pos = p.Pos;
            // 9.3 T2: the file's own picture shows unless a paint-list texture was chosen for the piece (m.Tex); Texture back
            // to "auto" brings the picture back. A game texture the import guard matched to the library ("lib:<id>") is that
            // library texture with the file's UVs, in the editor too; any other picture is a pack slot (PLAY and PUBLISH)
            bool fileUv = m.Tex == 0 && p.Image != null && p.Uv != null && p.Uv.Length == pos.Length / 3 * 2;
            TextureLibrary.Entry? lib = fileUv && MeshImport.LibraryId(p.Image) is int lid && lid != 0 ? textures?.Get(lid) : null;
            int slot = -1;
            if (pack && fileUv && lib == null && MeshImport.LibraryId(p.Image) == 0 && MapTexturePack.Get(p.Image) != null)
            {
                var key = new MapTexturePack.Slot(p.Image!, tex);
                slot = r.Slots.IndexOf(key);
                if (slot < 0) { slot = r.Slots.Count; r.Slots.Add(key); }
            }
            float[]? col = p.Col != null && p.Col.Length == pos.Length ? p.Col : null;
            for (int i = 0; i + 8 < pos.Length; i += 9)
            {
                Vector3 a = Place(m, new Vector3(pos[i], pos[i + 1], pos[i + 2])), b = Place(m, new Vector3(pos[i + 3], pos[i + 4], pos[i + 5])),
                    c = Place(m, new Vector3(pos[i + 6], pos[i + 7], pos[i + 8]));
                Vector3 nrm = Vector3.Cross(b - a, c - a);
                if (nrm.LengthSquared < 1e-10f) continue;
                nrm.Normalize();
                Vector3 abs = new(MathF.Abs(nrm.X), MathF.Abs(nrm.Y), MathF.Abs(nrm.Z));
                int axis = abs.Y >= abs.X && abs.Y >= abs.Z ? 1 : abs.X >= abs.Z ? 0 : 2;
                int side = nrm[axis] > 0 ? 1 : 0;
                TextureLibrary.Entry? entry = textures?.Get(tex != 0 ? tex : TextureLibrary.AutoFor(nrm));
                Tri t;
                int k = i / 9 * 6;
                if (slot >= 0 || lib != null)
                {
                    // the picture's own UVs (the surface type stays the piece's: MapCompiler.Bake takes the fallback
                    // texture's when it names none, so faces.bin and collision match a map without pictures)
                    float[] uv = p.Uv!;
                    t = new Tri(a, b, c, nrm, new Vector3(BlockMesher.Light(nrm)), MeshMin, index, axis, side, slot >= 0 ? MapTexturePack.Base + slot : lib!.Id,
                        new Vector2(uv[k], uv[k + 1]), new Vector2(uv[k + 2], uv[k + 3]), new Vector2(uv[k + 4], uv[k + 5]), surf, grip);
                }
                else if (entry == null)
                    t = new Tri(a, b, c, nrm, BlockMesher.Shade(nrm, (a + b + c) / 3), MeshMin, index, axis, side, surf: surf, grip: grip);
                else
                    t = new Tri(a, b, c, nrm, new Vector3(BlockMesher.Light(nrm)), MeshMin, index, axis, side, entry.Id,
                        BlockMesher.Uv(a, axis, entry), BlockMesher.Uv(b, axis, entry), BlockMesher.Uv(c, axis, entry), surf, grip);
                if (col != null)
                {
                    // T2 vertex colours: the corner colour is the face's light (or shade) times the file's colour; the map's
                    // own lights then multiply in on top (MapLighting.Relight keeps each corner's paint)
                    int q = i;
                    t = new Tri(t, a, b, c, t.UvA, t.UvB, t.UvC, t.Color * new Vector3(col[q], col[q + 1], col[q + 2]),
                        t.Color * new Vector3(col[q + 3], col[q + 4], col[q + 5]), t.Color * new Vector3(col[q + 6], col[q + 7], col[q + 8]));
                }
                into.Add(t);
            }
        }
    }
}
