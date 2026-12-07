using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using OpenTK.Mathematics;

namespace MphRecomp.Arenas.Editor
{
    // "Quake brushes as free solids", picked-area version (docs/MAP_EDITOR.md 4c; owner 2026-11-27 [c5ab3209] "Yes, build
    // it"): a Quake .map import's brushes, read again from its file, for the map maker to make the ones in an area into
    // free solids. The import itself (MeshImport.cs QuakeMap) keeps only triangles; this reads the same file the same way
    // (its tokens, plane winding, entity names and tool / liquid textures) but keeps each brush whole. A separate reader
    // rather than a hook in QuakeMap so the importer's own path is untouched.
    public static partial class MeshImport
    {
        public sealed class QuakeBrush
        {
            public string Obj = "";   // the piece object it went into: "world" or "func_wall #2" (QuakeMap's names)
            // in the pieces' own space (Hunters units, Y up: the space MeshMesher.Place places), outward
            public readonly List<(List<Vector3d> Poly, string? Mat)> Faces = new();   // Mat null: a tool face (dropped by the import)
            public readonly List<(Vector3d N, double D)> Planes = new();
            public Vector3d Min = new(double.MaxValue), Max = new(double.MinValue);
            // every face a plain wall (no clip, sky, liquid, tool face, func_illusionary): only these become free solids
            public bool Plain;
        }

        // the brushes of a Quake .map file, by entity, as QuakeMap reads them (trigger_* and replaced entities left out:
        // the import keeps no brushes of theirs either); throws InvalidDataException when the file can't be read
        public static List<QuakeBrush> ReadBrushes(string path)
        {
            List<(string Text, bool Quoted)> tok = QuakeTokens(File.ReadAllText(path));
            int at = 0;
            (string Text, bool Quoted) Next() => at < tok.Count ? tok[at++] : throw new InvalidDataException("Quake map: the file ends inside an entity");
            string Peek() => at < tok.Count ? tok[at].Text : "";
            double Num(string t) => double.Parse(t, NumberStyles.Float, CultureInfo.InvariantCulture);
            void Skip()   // a { ... } whose { was just read
            {
                for (int depth = 1; depth > 0;)
                {
                    string t = Next().Text;
                    if (t == "{") depth++;
                    else if (t == "}") depth--;
                }
            }
            var result = new List<QuakeBrush>();
            var kinds = new Dictionary<string, int>();
            if (Peek() == "Version") at += 2;
            while (at < tok.Count)
            {
                if (Next().Text != "{") throw new InvalidDataException("Quake map: expected { to open an entity");
                var keys = new Dictionary<string, string>();
                var brushes = new List<List<(Vector3d N, double D, string Tex)>>();
                while (Peek() != "}")
                {
                    (string text, bool quoted) = Next();
                    if (quoted) { keys[text] = Next().Text; continue; }
                    if (text != "{") throw new InvalidDataException($"Quake map: unexpected '{text}'");
                    bool def = false;
                    if (Peek() is "patchDef2" or "patchDef3" or "patchDefWS")
                    {
                        Skip();
                        continue;
                    }
                    if (Peek() is "brushDef" or "brushDef3")
                    {
                        Next();
                        if (Next().Text != "{") throw new InvalidDataException("Quake map: expected { after brushDef");
                        def = true;
                    }
                    var faces = new List<(Vector3d, double, string)>();
                    while (Peek() != "}")
                    {
                        var nums = new List<double>();
                        if (Next().Text != "(") throw new InvalidDataException("Quake map: expected ( to start a face");
                        for (string t; (t = Next().Text) != ")";) nums.Add(Num(t));
                        Vector3d n;
                        double d;
                        if (nums.Count == 4)
                        {
                            n = new Vector3d(nums[0], nums[1], nums[2]);
                            d = -nums[3];
                        }
                        else
                        {
                            for (int k = 0; k < 2; k++)
                            {
                                if (Next().Text != "(") throw new InvalidDataException("Quake map: a face needs three points");
                                for (string t; (t = Next().Text) != ")";) nums.Add(Num(t));
                            }
                            if (nums.Count != 9) throw new InvalidDataException("Quake map: a face point needs three numbers");
                            var p0 = new Vector3d(nums[0], nums[1], nums[2]);
                            var p1 = new Vector3d(nums[3], nums[4], nums[5]);
                            var p2 = new Vector3d(nums[6], nums[7], nums[8]);
                            n = Vector3d.Cross(p0 - p1, p2 - p1);
                            d = n.LengthSquared > 1e-12 ? Vector3d.Dot(p0, n.Normalized()) : 0;
                        }
                        if (Peek() == "(")
                        {
                            for (int depth = 0; ;)
                            {
                                string t = Next().Text;
                                if (t == "(") depth++;
                                else if (t == ")" && --depth == 0) break;
                            }
                        }
                        string tex = Next().Text;
                        while (Peek() is not ("(" or "}" or "")) Next();
                        if (n.LengthSquared > 1e-12) faces.Add((n.Normalized(), d, tex));
                    }
                    Next();
                    if (def && Next().Text != "}") throw new InvalidDataException("Quake map: expected } to close brushDef");
                    if (faces.Count >= 4) brushes.Add(faces);
                }
                Next();
                string cls = keys.TryGetValue("classname", out string? c) ? c : "";
                if (brushes.Count == 0 || cls.StartsWith("trigger_", StringComparison.OrdinalIgnoreCase) || QuakeReplaced(cls)) continue;
                string obj = cls is "" or "worldspawn" ? "world" : $"{cls} #{(kinds[cls] = kinds.GetValueOrDefault(cls) + 1)}";
                bool noclip = cls.Equals("func_illusionary", StringComparison.OrdinalIgnoreCase);
                foreach (var faces in brushes)
                {
                    int sign = 1;
                    List<(List<Vector3d>, string)> polys = BrushFaces(faces, 1);
                    if (polys.Count < 4) polys = BrushFaces(faces, sign = -1);
                    if (polys.Count < 4) continue;
                    var b = new QuakeBrush { Obj = obj, Plain = !noclip };
                    // Z up -> Y up and Quake units -> Hunters units, as the import does: (x, y, z) -> (x, z, -y) / 40
                    static Vector3d V(Vector3d p) => new Vector3d(p.X, p.Z, -p.Y) * QuakeScale;
                    foreach ((List<Vector3d> poly, string tex) in polys)
                    {
                        string? mat = QuakeMaterial(tex);
                        if (mat == null || mat.Contains('(')) b.Plain = false;
                        List<Vector3d> local = poly.Select(V).ToList();
                        foreach (Vector3d p in local)
                        {
                            b.Min = Vector3d.ComponentMin(b.Min, p);
                            b.Max = Vector3d.ComponentMax(b.Max, p);
                        }
                        b.Faces.Add((local, mat));
                    }
                    foreach ((Vector3d n, double d, string _) in faces)
                    {
                        Vector3d ln = V(n * sign) / QuakeScale;
                        b.Planes.Add((ln, d * sign * QuakeScale));
                    }
                    result.Add(b);
                }
            }
            return result;
        }

        // is p (pieces' space) on the brush's surface: inside or on every plane and on one of them (within eps)
        public static bool OnBrush(QuakeBrush b, Vector3d p, double eps)
        {
            if (p.X < b.Min.X - eps || p.X > b.Max.X + eps || p.Y < b.Min.Y - eps || p.Y > b.Max.Y + eps || p.Z < b.Min.Z - eps || p.Z > b.Max.Z + eps)
                return false;
            bool on = false;
            foreach ((Vector3d n, double d) in b.Planes)
            {
                double dist = Vector3d.Dot(n, p) - d;
                if (dist > eps) return false;
                if (dist >= -eps) on = true;
            }
            return on;
        }
    }
}
