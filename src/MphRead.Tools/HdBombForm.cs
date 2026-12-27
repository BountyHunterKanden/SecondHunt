using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using MphRead;
using MphRecomp.Campaign;
using MphRecomp.Render;
using OpenTK.Mathematics;

namespace MphRead
{
    // -hdbomb --alt <bodies>/SSBBKandenAlt --out <bodies>/SSBBKandenBomb: the HD trophy Kanden's tail bomb (Core HdBomb; owner
    // 2026-12-17: "there is a seperate model i think for the bomb it lays that we didnt make a hd version of"), step 1
    // of 2. The DS bomb (KandenAlt_TailBomb, 62 triangles) uses the very same 128 px body texture and 16 px glow as the
    // Stinglarva (KandenAlt_lod0; checked byte for byte 12-17), so the HD bomb wears the HD Stinglarva's own
    // look (look test 4) on its own triangles: this copies the alt body's HD textures and its Kanden_alt_body / Kanden_yellow
    // materials, and writes alt_src.bin (the bomb as MPH draws it: per batch its texture and corners, Tools -hdalt's format)
    // and body.cfg (game hd-bomb-kanden). Step 2, brawl_extract/rig_work/hd_alt/hdbomb_build.py <out>, writes body.bin
    // (one bone "node0" = the bomb's own node; the 128 px batch -> Kanden_alt_body, the glow -> Kanden_yellow).
    // PC-made data for a DEV build (pushed by hand); the game draws it at each bomb's own matrix (MatchHdBomb.cs).
    internal static class HdBombForm
    {
        public const string Model = "KandenAlt_TailBomb";
        static readonly string[] Materials = { "Kanden_alt_body", "Kanden_yellow" };

        public static void Run(string[] args)
        {
            if (!ToolPaths.UseDesktopExtraction()) return;
            var ci = CultureInfo.InvariantCulture;
            string Arg(string k, string d) { int i = Array.IndexOf(args, k); return i > 0 && i + 1 < args.Length ? args[i + 1] : d; }
            string alt = Path.GetFullPath(Arg("--alt", ""));
            string outDir = Path.GetFullPath(Arg("--out", ""));
            if (!File.Exists(Path.Combine(alt, "body.gx.json"))) throw new FileNotFoundException($"no HD alt body in {alt} (make it first: -hdalt + hdalt_build.py)");
            Directory.CreateDirectory(outDir);
            Model model = Read.GetModelInstance(Model).Model;
            List<GeometryBaker.Batch> batches = GeometryBaker.Bake(model, new float[3], out _, useAnimation: false, useMatrixStack: true, skinned: true);
            Console.WriteLine($"{model.Name}: scale {model.Scale.X}, {batches.Count} batches, {model.NodeMatrixIds.Count} slots: "
                + string.Join(", ", model.NodeMatrixIds.Select((n, i) => $"{i}={model.Nodes[n].Name}")) + "; materials: "
                + string.Join(", ", model.Materials.Select(m => $"{m.Name} (alpha {m.Alpha})")));
            const int S = GeometryBaker.StrideSkinned;
            float lo = float.MaxValue;
            using (var w = new BinaryWriter(File.Create(Path.Combine(outDir, "alt_src.bin"))))
            {
                w.Write(model.NodeMatrixIds.Count);
                foreach (int node in model.NodeMatrixIds)
                {
                    w.Write(node);
                    Matrix4 m = model.Nodes[node].Transform;
                    for (int r = 0; r < 4; r++) for (int c = 0; c < 4; c++) w.Write(m[r, c]);
                }
                w.Write(batches.Count);
                foreach (var b in batches.OrderByDescending(b => b.Verts.Count))
                {
                    w.Write(b.W); w.Write(b.H); w.Write(b.Pixels?.Length ?? 0);
                    if (b.Pixels != null) foreach (int px in b.Pixels) w.Write(px);
                    w.Write((b.Additive ? 1 : 0) | (b.Translucent ? 2 : 0) | (b.Texgen ? 4 : 0) | (b.Unlit ? 8 : 0) | (b.AlphaCutout ? 16 : 0));
                    int n = b.Verts.Count / S;
                    Console.WriteLine($"  batch {b.W}x{b.H}: {n / 3} tris, additive {b.Additive}, translucent {b.Translucent}");
                    w.Write(n);
                    for (int v = 0; v < n; v++)
                    {
                        int o = v * S, slot = (int)b.Verts[o + 11];
                        Matrix4 m = model.Nodes[model.NodeMatrixIds[slot]].Transform;
                        Vector3 p = Vector3.TransformPosition(new Vector3(b.Verts[o], b.Verts[o + 1], b.Verts[o + 2]), m);
                        Vector3 nn = Vector3.TransformNormal(new Vector3(b.Verts[o + 3], b.Verts[o + 4], b.Verts[o + 5]), m);
                        if (nn.LengthSquared > 1e-12f) nn.Normalize();
                        lo = MathF.Min(lo, p.Y);
                        w.Write(p.X); w.Write(p.Y); w.Write(p.Z); w.Write(nn.X); w.Write(nn.Y); w.Write(nn.Z);
                        w.Write(b.Verts[o + 6]); w.Write(b.Verts[o + 7]); w.Write(slot);
                    }
                }
            }
            File.WriteAllText(Path.Combine(outDir, "body.cfg"), string.Create(ci, $"height {NativeBody.PlayerHeight:F4}\nfeet {lo:F4}\ngame {HdBomb.Kanden.Game}\n"));
            // the alt body's materials for the bomb's two batches, and every texture they name
            var json = JsonNode.Parse(File.ReadAllText(Path.Combine(alt, "body.gx.json")))!.AsObject();
            var mats = new JsonArray();
            foreach (string name in Materials)
            {
                JsonNode m = json["materials"]!.AsArray().First(x => (string?)x!["name"] == name)!;
                mats.Add(m.DeepClone());
                foreach (JsonNode? L in m["layers"]!.AsArray())
                {
                    string tex = (string)L!["name"]! + ".png";
                    File.Copy(Path.Combine(alt, tex), Path.Combine(outDir, tex), true);
                }
            }
            var o2 = new JsonObject { ["source"] = $"Tools -hdbomb (the HD alt's {string.Join(" + ", Materials)} on DS {model.Name})", ["materials"] = mats };
            File.WriteAllText(Path.Combine(outDir, "body.gx.json"), o2.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            Console.WriteLine($"{outDir}: alt_src.bin, body.cfg, body.gx.json + textures; next: python hdbomb_build.py \"{outDir}\"");
        }
    }
}
