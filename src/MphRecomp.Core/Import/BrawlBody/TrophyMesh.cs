using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using MphRecomp.Import.Brawl;
using MphRecomp.Render;

namespace MphRecomp.Import.BrawlBody
{
    // A Brawl trophy (toy/fig/<Hunter>.brres on the user's disc) flat: every triangle corner with its material, in the draw
    // steps' order. Positions are numbered over the whole model (an array's first entry + its index), so a recipe can name one
    // (TrophyRecipe). The trophy's own space, nothing converted but Uv: v turned
    // over (1 - t), as body.bin stores it.
    public sealed class TrophyMesh
    {
        public readonly List<Vector3> Positions = new();
        public readonly List<string> Materials = new();
        public readonly List<int> CornerPosition = new(), CornerMaterial = new();   // three corners a triangle
        public readonly List<Vector3> CornerNormal = new();
        public readonly List<Vector2> CornerUv = new();
        public readonly List<Vector4> CornerColour = new();

        public int Triangles => CornerPosition.Count / 3;

        public static TrophyMesh Read(BrawlResFile file)
        {
            var t = new TrophyMesh();
            foreach (BrawlMesh m in BrawlMesh.ReadAll(file))
            {
                var first = new Dictionary<int, int>();
                foreach (BrawlVertexArray a in m.Positions) { first[a.Number] = t.Positions.Count; t.Positions.AddRange(a.Values); }
                foreach (BrawlDrawStep step in m.DrawSteps)
                {
                    BrawlMeshObject o = m.ObjectByNumber(step.Object) ?? throw new InvalidDataException($"{m.Name}: draw step names object {step.Object}");
                    int mat = t.Materials.IndexOf(step.MaterialName);
                    if (mat < 0) { mat = t.Materials.Count; t.Materials.Add(step.MaterialName); }
                    BrawlVertexArray? n = m.NormalArrayByNumber(o.NormalArray), uv = m.TexCoordArrayByNumber(o.Tex0Array);
                    BrawlColourArray? c = m.ColourArrayByNumber(o.ColourArray);
                    void Add(BrawlMeshVertex v)
                    {
                        t.CornerPosition.Add(first[o.PositionArray] + v.Position);
                        t.CornerMaterial.Add(mat);
                        t.CornerNormal.Add(n != null && v.Normal >= 0 ? n.Values[v.Normal] : Vector3.UnitY);
                        t.CornerUv.Add(uv != null && v.Tex0 >= 0 ? new Vector2(uv.Values[v.Tex0].X, 1 - uv.Values[v.Tex0].Y) : Vector2.Zero);
                        t.CornerColour.Add(c != null && v.Colour >= 0 ? c.Values[v.Colour] : Vector4.One);
                    }
                    foreach (var (a, b, d) in o.Triangles) { Add(a); Add(b); Add(d); }
                }
            }
            return t;
        }

        // an alt form's bones by name ("node<n>"): each DS node's inverse bind matrix, row by row
        public readonly Dictionary<string, float[]> Nodes = new(StringComparer.Ordinal);
        // the first corner that is a DS model's, or the corner count
        public int DsCorner = int.MaxValue;

        // A DS model out of the player's own MPH ROM after the trophy (HD Weavel's gun, the alt forms), in its bind pose, uv with
        // v stored 1 - t like the rest, a material a batch ("ds:<model>:<batch>", the most triangles first).
        public void AddDs(string name)
        {
            MphRead.Model model = MphRead.Read.GetModelInstance(name, noCache: true).Model;
            List<GeometryBaker.Batch> batches = GeometryBaker.Bake(model, new float[3], out _, useAnimation: false, useMatrixStack: true, skinned: true);
            const int S = GeometryBaker.StrideSkinned;
            DsCorner = Math.Min(DsCorner, CornerPosition.Count);
            bool first = Nodes.Count == 0;
            if (first)
            {
                foreach (int node in model.NodeMatrixIds)
                {
                    OpenTK.Mathematics.Matrix4 t = model.Nodes[node].Transform;
                    var d = new OpenTK.Mathematics.Matrix4d(t.M11, t.M12, t.M13, t.M14, t.M21, t.M22, t.M23, t.M24, t.M31, t.M32, t.M33, t.M34, t.M41, t.M42, t.M43, t.M44).Inverted();
                    var m = new float[16];
                    for (int i = 0; i < 16; i++) m[i] = (float)d[i / 4, i % 4];
                    Nodes["node" + node.ToString(System.Globalization.CultureInfo.InvariantCulture)] = m;
                }
            }
            var at = new Dictionary<Vector3, int>();
            int number = 0;
            foreach (GeometryBaker.Batch b in batches.OrderByDescending(b => b.Verts.Count))
            {
                Materials.Add($"ds:{name}:{number++}");
                for (int o = 0; o + S <= b.Verts.Count; o += S)
                {
                    OpenTK.Mathematics.Matrix4 m = model.Nodes[model.NodeMatrixIds[(int)b.Verts[o + 11]]].Transform;
                    var p = OpenTK.Mathematics.Vector3.TransformPosition(new(b.Verts[o], b.Verts[o + 1], b.Verts[o + 2]), m);
                    var n = OpenTK.Mathematics.Vector3.TransformNormal(new(b.Verts[o + 3], b.Verts[o + 4], b.Verts[o + 5]), m);
                    if (n.LengthSquared > 1e-12f) n.Normalize();
                    var q = new Vector3(p.X, p.Y, p.Z);
                    if (!at.TryGetValue(q, out int id)) { at[q] = id = Positions.Count; Positions.Add(q); }
                    CornerPosition.Add(id);
                    CornerMaterial.Add(Materials.Count - 1);
                    CornerNormal.Add(new Vector3(n.X, n.Y, n.Z));
                    CornerUv.Add(new Vector2(b.Verts[o + 6], 1 - b.Verts[o + 7]));
                    CornerColour.Add(new Vector4(0.5f, 0.5f, 0.5f, 1));
                }
            }
        }
    }
}
