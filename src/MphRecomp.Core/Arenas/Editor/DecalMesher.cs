using System;
using System.Collections.Generic;
using OpenTK.Mathematics;
using Tri = MphRecomp.Arenas.Editor.BlockMesher.Tri;

namespace MphRecomp.Arenas.Editor
{
    // MAP MAKER Q6 DECALS (docs/MAP_EDITOR.md 5b): decal markers -> two triangles each, a picture laid flat a hair off the
    // face it was stuck on. Drawn only: the compiler gives them no collision, so they never change how the map plays. The
    // quad lies in the marker's X/Y plane facing +Z, turned by ShapeMesher.Turn (Roll spins it on the face, then Pitch and
    // Yaw point it). UVs cover the whole picture once (top left 0,0).
    // Decal triangles carry Min = DecalMin and Size = the marker's index in the list, like shapes.
    public static class DecalMesher
    {
        public static readonly Vector3i DecalMin = new(-2, -2, -2);
        public const float Lift = 0.01f;   // off the face, so it never fights the face for depth
        public const float MinSize = 0.125f, MaxSize = 32;

        public static List<Tri> Build(IReadOnlyList<MapMarker> markers, TextureLibrary? textures)
        {
            var tris = new List<Tri>();
            for (int i = 0; i < markers.Count; i++)
            {
                if (markers[i].Kind == MapMarker.Decal) Add(tris, markers[i], i, textures);
            }
            return tris;
        }

        // the 4 corners: top left, top right, bottom right, bottom left
        public static Vector3[] Corners(MapMarker m)
        {
            Quaternion turn = ShapeMesher.Turn(m);
            float w = Math.Clamp(m.SX, MinSize, MaxSize) / 2, h = Math.Clamp(m.SY, MinSize, MaxSize) / 2;
            Vector3 at = new Vector3(m.X, m.Y, m.Z) + Normal(m) * Lift;
            return new[]
            {
                at + Vector3.Transform(new Vector3(-w, h, 0), turn), at + Vector3.Transform(new Vector3(w, h, 0), turn),
                at + Vector3.Transform(new Vector3(w, -h, 0), turn), at + Vector3.Transform(new Vector3(-w, -h, 0), turn),
            };
        }

        public static Vector3 Normal(MapMarker m) => Vector3.Transform(Vector3.UnitZ, ShapeMesher.Turn(m));

        // the yaw and pitch that turn +Z to face n (ShapeMesher.Turn: yaw about Y after pitch about X)
        public static (float Yaw, float Pitch) Facing(Vector3 n)
        {
            n.Normalize();
            float pitch = -MathF.Asin(Math.Clamp(n.Y, -1, 1));
            float yaw = MathF.Abs(n.Y) > 0.999f ? 0 : MathF.Atan2(n.X, n.Z);
            return (yaw, pitch);
        }

        public static void Add(List<Tri> tris, MapMarker m, int index, TextureLibrary? textures)
        {
            if (m.SX <= 0 || m.SY <= 0) return;
            TextureLibrary.Entry? entry = textures?.Get(m.Tex);
            Vector3[] c = Corners(m);
            Vector3 nrm = Normal(m);
            Vector3 abs = new(MathF.Abs(nrm.X), MathF.Abs(nrm.Y), MathF.Abs(nrm.Z));
            int axis = abs.Y >= abs.X && abs.Y >= abs.Z ? 1 : abs.X >= abs.Z ? 0 : 2;
            int side = nrm[axis] > 0 ? 1 : 0;
            if (entry == null)
            {
                // no picture (no import, or a texture id the library doesn't have): a flat light patch, so the maker still sees it
                var flat = new Vector3(0.9f, 0.85f, 0.3f) * BlockMesher.Light(nrm);
                tris.Add(new Tri(c[0], c[3], c[2], nrm, flat, DecalMin, index, axis, side));
                tris.Add(new Tri(c[0], c[2], c[1], nrm, flat, DecalMin, index, axis, side));
                return;
            }
            var light = new Vector3(BlockMesher.Light(nrm));
            Vector2 t0 = new(0, 0), t1 = new(1, 0), t2 = new(1, 1), t3 = new(0, 1);
            tris.Add(new Tri(c[0], c[3], c[2], nrm, light, DecalMin, index, axis, side, entry.Id, t0, t3, t2));
            tris.Add(new Tri(c[0], c[2], c[1], nrm, light, DecalMin, index, axis, side, entry.Id, t0, t2, t1));
        }
    }
}
