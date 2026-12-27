using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Numerics;
using System.Text;

namespace MphRecomp.Import.BrawlBody
{
    // How a trophy becomes a playable body, without any of the trophy in it (owner 2026-12-18: anything straight from the
    // trophies comes from the user's own disc). Shipped as recipes/bodies/<Name>.trophy, made on the PC from the accepted body
    // by Tools `-trophyrecipe` and laid over the user's own TrophyMesh here.
    //
    // What it holds: the skeleton and each vertex's bones and weights (the pack author's work, docs/CREDITS.md); the rigid
    // moves that took the trophy's parts (and an alt form's DS parts, TrophyMesh.AddDs) to the rest pose; and per vertex / corner a NUMBER naming a trophy vertex /
    // corner plus how far the body's differs from it after that move. A corner that is the trophy's own differs by nothing in
    // uv and colour; a corner of the author's own cut differs by its own offset. Without the trophy only the offsets are left.
    //
    // The body: position = its move of the trophy position + offset, normal = that move's turn of the trophy normal + offset.
    // Body space (NativeBody's): +Z the front. An alt form (Alt) is written as MPHGUN2: its bones are the DS model's nodes,
    // their matrices read from the player's ROM (TrophyMesh.Nodes), not held here.
    public sealed class TrophyRecipe
    {
        public const string Magic = "MPHTROPH";
        public const int Version = 2;
        public const float NormalUnit = 1f / 4096, UvUnit = 1f / 65536, ColourUnit = 1f / 255, WeightUnit = 1f / 65535;

        // Shift: an alt's bone the author turns about a joint of its own: what that adds to the DS node's matrix (null = the DS's)
        public sealed record Bone(string Name, int Parent, Vector3 Position, float[]? Shift = null);
        public readonly record struct Move(Quaternion Turn, float Scale, Vector3 By)
        {
            public Vector3 Place(Vector3 p) => Vector3.Transform(p * Scale, Turn) + By;
            // (a Scale under 0: a mirrored piece, its faces turned over with it)
            public Vector3 Face(Vector3 n) => Vector3.Transform(Scale < 0 ? -n : n, Turn);
        }

        // a drawn group: its MDL0 material and palette, and its corners (vertex, trophy corner, offsets)
        public sealed class Group
        {
            public string Material = "";
            public int[] Palette = Array.Empty<int>();
            public int[] Vertex = Array.Empty<int>(), Corner = Array.Empty<int>();
            public int[] Normal = Array.Empty<int>(), Uv = Array.Empty<int>(), Colour = Array.Empty<int>();   // 3 / 2 / 4 a corner
        }

        public int TrophyPositions, TrophyCorners;   // the trophy it was made on: another shape is refused
        public float PositionUnit;
        public bool Alt;                            // MPHGUN2 on the DS model's nodes
        public Bone[] Bones = Array.Empty<Bone>();
        public Move[] Moves = Array.Empty<Move>();
        public int[] Anchor = Array.Empty<int>(), VertexMove = Array.Empty<int>(), Offset = Array.Empty<int>(), VertexBone = Array.Empty<int>(), Weight = Array.Empty<int>();   // 1 / 1 / 3 / 4 / 4 a vertex
        public Group[] Groups = Array.Empty<Group>();
        public string Cfg = "";

        public static int Strongest(ReadOnlySpan<int> bones, ReadOnlySpan<int> weights)
        {
            int best = 0;
            for (int k = 1; k < 4; k++) if (weights[k] > weights[best]) best = k;
            return bones[best];
        }

        // ---- the file: numbers as zigzag varints, a column at a time, deflated ----

        public void Save(Stream to)
        {
            to.Write(Encoding.ASCII.GetBytes(Magic));
            using var z = new ZLibStream(to, CompressionLevel.SmallestSize, leaveOpen: true);
            using var w = new BinaryWriter(z, Encoding.UTF8);
            w.Write(Version); w.Write(TrophyPositions); w.Write(TrophyCorners); w.Write(PositionUnit); w.Write(Cfg); w.Write(Alt);
            w.Write(Bones.Length);
            foreach (Bone b in Bones)
            {
                w.Write(b.Name); w.Write(b.Parent);
                w.Write(b.Position.X); w.Write(b.Position.Y); w.Write(b.Position.Z);
                w.Write(b.Shift != null);
                if (b.Shift != null) foreach (float f in b.Shift) w.Write(f);
            }
            w.Write(Moves.Length);
            foreach (Move m in Moves) foreach (float f in new[] { m.Turn.X, m.Turn.Y, m.Turn.Z, m.Turn.W, m.Scale, m.By.X, m.By.Y, m.By.Z }) w.Write(f);
            Column(w, Anchor, 1, true); Column(w, VertexMove, 1, true); Column(w, Offset, 3, false); Column(w, VertexBone, 4, false); Column(w, Weight, 4, false);
            w.Write(Groups.Length);
            foreach (Group g in Groups)
            {
                w.Write(g.Material);
                Column(w, g.Palette, 1, false); Column(w, g.Vertex, 1, true); Column(w, g.Corner, 1, true);
                Column(w, g.Normal, 3, false); Column(w, g.Uv, 2, false); Column(w, g.Colour, 4, false);
            }
        }

        public static TrophyRecipe Load(Stream from)
        {
            var magic = new byte[8];
            from.ReadExactly(magic);
            if (Encoding.ASCII.GetString(magic) != Magic) throw new InvalidDataException("not a trophy recipe");
            using var z = new ZLibStream(from, CompressionMode.Decompress, leaveOpen: true);
            using var r = new BinaryReader(new BufferedStream(z, 1 << 16), Encoding.UTF8);
            int version = r.ReadInt32();
            if (version != Version) throw new InvalidDataException($"trophy recipe version {version}, this app reads {Version}");
            var t = new TrophyRecipe { TrophyPositions = r.ReadInt32(), TrophyCorners = r.ReadInt32(), PositionUnit = r.ReadSingle(), Cfg = r.ReadString(), Alt = r.ReadBoolean() };
            t.Bones = new Bone[r.ReadInt32()];
            for (int i = 0; i < t.Bones.Length; i++)
            {
                string name = r.ReadString(); int parent = r.ReadInt32();
                var at = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                float[]? shift = r.ReadBoolean() ? new float[16] : null;
                for (int k = 0; k < 16 && shift != null; k++) shift[k] = r.ReadSingle();
                t.Bones[i] = new Bone(name, parent, at, shift);
            }
            t.Moves = new Move[r.ReadInt32()];
            for (int i = 0; i < t.Moves.Length; i++)
            {
                var f = new float[8];
                for (int k = 0; k < f.Length; k++) f[k] = r.ReadSingle();
                t.Moves[i] = new Move(new Quaternion(f[0], f[1], f[2], f[3]), f[4], new Vector3(f[5], f[6], f[7]));
            }
            t.Anchor = Column(r, 1, true); t.VertexMove = Column(r, 1, true); t.Offset = Column(r, 3, false); t.VertexBone = Column(r, 4, false); t.Weight = Column(r, 4, false);
            t.Groups = new Group[r.ReadInt32()];
            for (int i = 0; i < t.Groups.Length; i++)
            {
                t.Groups[i] = new Group
                {
                    Material = r.ReadString(), Palette = Column(r, 1, false), Vertex = Column(r, 1, true), Corner = Column(r, 1, true),
                    Normal = Column(r, 3, false), Uv = Column(r, 2, false), Colour = Column(r, 4, false),
                };
            }
            return t;
        }

        static void Column(BinaryWriter w, int[] v, int wide, bool delta)
        {
            w.Write(v.Length);
            for (int k = 0; k < wide; k++)
            {
                int last = 0;
                for (int i = k; i < v.Length; i += wide)
                {
                    int x = delta ? v[i] - last : v[i];
                    last = v[i];
                    w.Write7BitEncodedInt(x << 1 ^ x >> 31);
                }
            }
        }

        static int[] Column(BinaryReader r, int wide, bool delta)
        {
            var v = new int[r.ReadInt32()];
            for (int k = 0; k < wide; k++)
            {
                int last = 0;
                for (int i = k; i < v.Length; i += wide)
                {
                    int z = r.Read7BitEncodedInt(), x = (int)((uint)z >> 1) ^ -(z & 1);
                    last = v[i] = delta ? last + x : x;
                }
            }
            return v;
        }

        // ---- the body ----

        // body.bin's bytes ("MPHGUN1", no clips: the vanilla hunter's go on at load, HdTrophyBody)
        public byte[] Build(TrophyMesh trophy)
        {
            if (trophy.Positions.Count != TrophyPositions || trophy.CornerPosition.Count != TrophyCorners)
            {
                throw new InvalidDataException($"the trophy has {trophy.Positions.Count} vertices and {trophy.CornerPosition.Count} corners, not {TrophyPositions} and {TrophyCorners}");
            }
            var pos = new Vector3[Anchor.Length];
            for (int v = 0; v < pos.Length; v++)
            {
                pos[v] = Moves[VertexMove[v]].Place(trophy.Positions[Anchor[v]])
                    + new Vector3(Offset[v * 3], Offset[v * 3 + 1], Offset[v * 3 + 2]) * PositionUnit;
            }
            using var ms = new MemoryStream();
            using var w = new BinaryWriter(ms);
            w.Write(Encoding.ASCII.GetBytes(Alt ? "MPHGUN2\0" : "MPHGUN1\0"));
            w.Write(Bones.Length);
            foreach (Bone b in Bones)
            {
                w.Write(b.Parent);
                if (!Alt) { w.Write(b.Position.X); w.Write(b.Position.Y); w.Write(b.Position.Z); }
                else
                {
                    if (!trophy.Nodes.TryGetValue(b.Name, out float[]? m)) throw new InvalidDataException($"the DS model has no {b.Name}");
                    for (int k = 0; k < 16; k++) w.Write(m[k] + (b.Shift?[k] ?? 0));
                }
                byte[] nm = Encoding.Latin1.GetBytes(b.Name);
                w.Write((byte)nm.Length); w.Write(nm);
            }
            w.Write(Groups.Length);
            foreach (Group g in Groups)
            {
                w.Write(g.Palette.Length);
                foreach (int b in g.Palette) w.Write(b);
                w.Write(g.Vertex.Length);
                for (int i = 0; i < g.Vertex.Length; i++)
                {
                    int v = g.Vertex[i], c = g.Corner[i];
                    Vector3 n = Moves[VertexMove[v]].Face(trophy.CornerNormal[c])
                        + new Vector3(g.Normal[i * 3], g.Normal[i * 3 + 1], g.Normal[i * 3 + 2]) * NormalUnit;
                    n = n.LengthSquared() > 1e-12f ? Vector3.Normalize(n) : Vector3.UnitY;
                    Vector2 uv = trophy.CornerUv[c] + new Vector2(g.Uv[i * 2], g.Uv[i * 2 + 1]) * UvUnit;
                    Vector4 col = trophy.CornerColour[c] + new Vector4(g.Colour[i * 4], g.Colour[i * 4 + 1], g.Colour[i * 4 + 2], g.Colour[i * 4 + 3]) * ColourUnit;
                    w.Write(pos[v].X); w.Write(pos[v].Y); w.Write(pos[v].Z);
                    w.Write(n.X); w.Write(n.Y); w.Write(n.Z);
                    w.Write(uv.X); w.Write(uv.Y);
                    w.Write(col.X); w.Write(col.Y); w.Write(MphRecomp.Render.GxShader.PackBlueAlpha(col.Z, col.W));
                    for (int k = 0; k < 4; k++) w.Write(Weight[v * 4 + k] > 0 ? (float)Array.IndexOf(g.Palette, VertexBone[v * 4 + k]) : 0f);
                    for (int k = 0; k < 4; k++) w.Write(Weight[v * 4 + k] * WeightUnit);
                }
            }
            w.Write(0);
            w.Flush();
            return ms.ToArray();
        }
    }
}
