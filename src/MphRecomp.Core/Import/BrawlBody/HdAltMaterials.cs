using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Numerics;
using System.Text.Json.Nodes;
using MphRecomp.Assets;
using MphRecomp.Render;

namespace MphRecomp.Import.BrawlBody
{
    // An HD alt form's material file (body.gx.json, read by GxJson), made from the trophy's own materials on the user's device.
    // The lists are the accepted PC ones: Tools -hdalt (HdAltForm.cs, which has the owner's reasons for each) and the changes
    // hdalt_tail.py / dl_build.py made after it. The groups of body.bin are in this order.
    public static class HdAltMaterials
    {
        public static JsonObject Make(string form, string brres)
        {
            List<GxMaterial> trophy = Mdl0Gx.Read(brres);
            GxMaterial Mat(string name) => Mdl0Gx.Find(brres, trophy, name) ?? throw new InvalidDataException($"no material {name} in {Path.GetFileName(brres)}");
            JsonObject Whole(string of, string name) => Json(Mat(of), name);
            IEnumerable<JsonObject> All() => trophy.Select(m => Json(m, m.Name));
            JsonObject KandenBody(string name) => Masked(Mat("Kanden_vioret"), name, "alt_detail", "alt_mask");
            JsonObject Rock(string k) => Rocky(Json(Mat("Spire_torsoA"), "Spire_alt_rock" + k, n => n == "Spire_torsoA_c" ? "alt_c" + k : n == "Spire_torsoA_s" ? "alt_s" + k : n), "alt_n" + k);
            GxMaterial glow;
            IEnumerable<JsonObject> list = form switch
            {
                "Kanden" => new[] { KandenBody("Kanden_alt_body"), Masked(Mat("Kanden_vioret"), "Kanden_alt_eye", "alt_eye_detail", "alt_eye_mask"), Whole("Kanden_yellow", "Kanden_yellow"),
                    KandenBody("Kanden_alt_tail"), Whole("Kanden_yellow", "Kanden_yellow_tail") },
                "KandenBomb" => new[] { KandenBody("Kanden_alt_body"), Whole("Kanden_yellow", "Kanden_yellow") },
                "Noxus" => All().Append(Blended((glow = Mat("NOX_Glow")).BlendSrc, glow.BlendDst, "Noxus_alt_trail", "alt_trail")),
                "Spire" => new[] { Rock(""), Rock("2"), Whole("Spire_orange", "Spire_alt_glow"), Blended(4, 5, "Spire_alt_trail", "alt_trail") },
                "Sylux" => new[] { Masked(Mat("Sylux_grey"), "Sylux_alt_body", "alt_detail", "alt_mask"), Blended(4, 5, "Sylux_alt_beam", "alt_beam", 4f * 30f / 29f, 1), Blended(4, 1, "Sylux_alt_core", "alt_core", 0, 1) },
                "Trace" => All(),
                "Weavel" => All().Append(Whole("Weavel_c02", "Weavel_blade")).Append(Blended((glow = Mat("Weavel_sword")).BlendSrc, glow.BlendDst, "Weavel_alt_trail", "alt_trail")),
                "WeavelTurret" => All().Append(Whole("Weavel_c01@weavel_c=weavel_t", "Weavel_alt_gun")),
                _ => throw new InvalidDataException($"no HD alt form {form}"),
            };
            return new JsonObject { ["source"] = "made on this device from the user's own trophy", ["materials"] = new JsonArray(list.ToArray<JsonNode?>()) };
        }

        static JsonArray Ints(params int[] v) => new(v.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());
        static JsonArray Floats(params float[] v) => new(v.Select(x => (JsonNode?)JsonValue.Create(x)).ToArray());
        static JsonArray V4(Vector4 v) => Floats(v.X, v.Y, v.Z, v.W);

        static JsonObject Layer(string name, int texmap, int texcoord, bool env, float scrollS = 0) => new()
        {
            ["name"] = name, ["texmap"] = texmap, ["texcoord"] = texcoord, ["env"] = env, ["mtx"] = Floats(1, 0, 0, 0, 1, 0), ["scroll"] = Floats(scrollS, 0),
        };

        static JsonObject Stage(GxTevStage s) => new()
        {
            ["c"] = Ints(s.Ca, s.Cb, s.Cc, s.Cd), ["cop"] = s.Cop, ["cbias"] = s.Cbias, ["cscale"] = s.Cscale, ["cclamp"] = s.Cclamp, ["cdest"] = s.Cdest,
            ["a"] = Ints(s.Aa, s.Ab, s.Ac, s.Ad), ["aop"] = s.Aop, ["abias"] = s.Abias, ["ascale"] = s.Ascale, ["aclamp"] = s.Aclamp, ["adest"] = s.Adest,
            ["texmap"] = s.TexMap, ["texcoord"] = s.TexCoord, ["ras"] = s.RasChan, ["kc"] = s.KcSel, ["ka"] = s.KaSel, ["rswap"] = s.RasSwap, ["tswap"] = s.TexSwap,
        };

        // a trophy material whole
        static JsonObject Json(GxMaterial m, string name, Func<string, string>? texture = null)
        {
            var layers = new JsonArray();
            for (int t = 0; t < m.NumTexGen; t++)
                if (m.Layers[t] is { Name: not null } l)
                    layers.Add((JsonNode)Layer(texture?.Invoke(l.Name) ?? l.Name, l.TexMapId, t, m.TexGenSrc[t] == 1 || l.MapMode is 1 or 3 or 4));
            return new JsonObject
            {
                ["name"] = name,
                ["stages"] = new JsonArray(m.Stages.Take(m.NumTevStage).Select(s => (JsonNode?)Stage(s)).ToArray()),
                ["konst"] = new JsonArray(m.Konst.Select(v => (JsonNode?)V4(v)).ToArray()),
                ["lit"] = m.Lit,
                ["chan"] = new JsonArray(m.Chan.Take(Math.Max(1, m.NumChans)).Select(c => (JsonNode?)new JsonObject { ["mat"] = V4(c.Mat), ["amb"] = V4(c.Amb), ["ctrl"] = c.ColorCtrl, ["actrl"] = c.AlphaCtrl }).ToArray()),
                ["reg"] = new JsonArray(m.Reg.Select(v => (JsonNode?)V4(v)).ToArray()),
                ["swap"] = new JsonArray(Enumerable.Range(0, 4).Select(t => (JsonNode?)Ints(m.Swap[t, 0], m.Swap[t, 1], m.Swap[t, 2], m.Swap[t, 3])).ToArray()),
                ["layers"] = layers,
                ["blend"] = m.BlendEnable, ["blendSrc"] = m.BlendSrc, ["blendDst"] = m.BlendDst, ["depthWrite"] = m.DepthWrite, ["alphaTest"] = m.AlphaTest, ["cull"] = m.CullMode,
            };
        }

        // an unlit texture, blended (GX: 1 = one, 4 = source alpha, 5 = one minus source alpha), scrolling across if asked
        static JsonObject Blended(int src, int dst, string name, string texture, float scrollS = 0, int wrapS = 0)
        {
            JsonObject layer = Layer(texture, 0, 0, false, scrollS);
            layer["wrap"] = Ints(wrapS, 0);
            return new JsonObject
            {
                ["name"] = name,
                ["stages"] = new JsonArray(Stage(new GxTevStage { Ca = 15, Cb = 15, Cc = 15, Cd = 8, Cclamp = 1, Aa = 7, Ab = 7, Ac = 7, Ad = 4, Aclamp = 1, TexMap = 0, RasChan = 7, KcSel = 0xFF, KaSel = 0xFF })),
                ["konst"] = new JsonArray(Enumerable.Range(0, 4).Select(_ => (JsonNode?)Floats(0, 0, 0, 0)).ToArray()),
                ["lit"] = false,
                ["layers"] = new JsonArray(layer),
                ["blend"] = true, ["blendSrc"] = src, ["blendDst"] = dst, ["depthWrite"] = false, ["alphaTest"] = false, ["cull"] = 0,
            };
        }

        // a trophy chrome x the DS paint (detail, x2), then alt_grad where the mask is over 0.5: the mask's slope x4, three times,
        // or as many as the shader's stages leave room for
        static JsonObject Masked(GxMaterial chrome, string name, string detail, string mask)
        {
            int tc = chrome.NumTexGen, tm = 0;
            while (tm < 8 && chrome.TexNames[tm] != null) tm++;
            JsonObject j = Json(chrome, name);
            var stages = (JsonArray)j["stages"]!;
            void Add(int a, int b, int c, int d, int bias, int scale, int dest, int map, int coord, int kc) => stages.Add((JsonNode)Stage(new GxTevStage
            {
                Ca = a, Cb = b, Cc = c, Cd = d, Cbias = bias, Cscale = scale, Cclamp = 1, Cdest = dest, Aa = 7, Ab = 7, Ac = 7, Ad = 0, Aclamp = 1,
                TexMap = map, TexCoord = coord, RasChan = 7, KcSel = kc, KaSel = 0xFF,
            }));
            Add(15, 0, 8, 15, 0, 1, 0, tm, tc, 0xFF);           // PREV = PREV x detail x 2
            Add(14, 15, 15, 8, 2, 2, 3, tm + 1, tc + 1, 7);     // C2 = (mask + 1/8 - 1/2) x 4
            int steps = Math.Min(3, GxShader.MaxStages - stages.Count);
            for (int k = 1; k < steps; k++) Add(14, 15, 15, 6, 2, 2, 3, -1, 0, 7);
            Add(0, 8, 6, 15, 0, 0, 0, tm + 2, tc + 2, 0xFF);    // PREV = lerp(PREV, alt_grad, C2)
            int at = 0;
            foreach (string tex in new[] { detail, mask, "alt_grad" })
            {
                JsonObject l = Layer(tex, tm + at, tc + at, false);
                l["wrap"] = Ints(2, 2);
                ((JsonArray)j["layers"]!).Add((JsonNode)l);
                at++;
            }
            return j;
        }

        // the Dialanche's rock: a bump map, lit by a flat 0.5 of its own instead of the vertex colour, the sheen as it is
        static JsonObject Rocky(JsonObject j, string bumps)
        {
            JsonObject l = Layer(bumps, 3, 3, false);
            l["nmap"] = true;
            ((JsonArray)j["layers"]!).Add((JsonNode)l);
            JsonNode chan = j["chan"]![0]!;
            chan["mat"] = Floats(0.5f, 0.5f, 0.5f, 1);
            chan["ctrl"] = 1794u;
            j["stages"]![2]!["cscale"] = 0;
            return j;
        }
    }
}
