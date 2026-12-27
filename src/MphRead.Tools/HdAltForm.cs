using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using MphRead;
using MphRecomp.Assets;
using MphRecomp.Campaign;
using MphRecomp.Render;
using OpenTK.Mathematics;

namespace MphRead
{
    // -hdalt [--hunter Kanden|Noxus|Trace|Weavel|Sylux|Spire] --brres <Trophy.brres> --out <bodies>/SSBB<Hunter>Alt: the HD trophy skin's alt form
    // (Core HdAlt; Kanden's Stinglarva first, owner 12-17, look test 4; Noxus's Vhoscythe next), step 1 of 2.
    // The hunter's part is the material list (KandenMaterials / NoxusMaterials); the rest is the same for every hunter.
    // Kanden's notes: Writes alt_src.bin (the DS KandenAlt_lod0 as MPH draws it: per batch its texture
    // and corners -- bind-pose position and normal, uv, matrix-stack slot -- and each slot's node and bind matrix),
    // body.cfg (game hd-alt-kanden), body.gx.json and the trophy's env PNG. Step 2, brawl_extract/rig_work/hd_alt/
    // hdalt_build.py <out>, writes body.bin (MPHGUN2: the DS triangles as they are, one bone per DS segment with its bind
    // matrix) and look test 4's HD textures: alt_mask / alt_eye_mask (the x8 stripe fields test 4 cut the triangles along;
    // here the material thresholds them per pixel at 0.5, the same edge on 229 triangles instead of 188k), alt_detail /
    // alt_eye_detail (the vanilla dark paint) and alt_grad (the vanilla yellow's shading in the trophy's yellow). Groups, in
    // order: Kanden_alt_body, Kanden_alt_eye (the eye cap), Kanden_yellow (the glow). PC-made data for a DEV build (pushed by hand); the game poses it on MphRead's own segment matrices
    // (MatchHdAlt.cs).
    internal static class HdAltForm
    {
        public static void Run(string[] args)
        {
            if (!ToolPaths.UseDesktopExtraction()) return;
            var ci = CultureInfo.InvariantCulture;
            string Arg(string k, string d) { int i = Array.IndexOf(args, k); return i > 0 && i + 1 < args.Length ? args[i + 1] : d; }
            string brres = Path.GetFullPath(Arg("--brres", ""));
            string outDir = Path.GetFullPath(Arg("--out", ""));
            Hunter hunter = Enum.Parse<Hunter>(Arg("--hunter", "Kanden"), ignoreCase: true);
            HdAlt.Entry entry = HdAlt.Of(hunter) ?? throw new ArgumentException($"no HD alt form for {hunter} (Core HdAlt.All)");
            Directory.CreateDirectory(outDir);
            // --turret (Weavel, session): the turret he leaves standing (DS WeavelAlt_Turret_lod0, Core HdTurret) in place
            // of his alt form; same dump, its own body.cfg game line
            bool turret = args.Contains("--turret");
            string game = turret ? (HdTurret.All.FirstOrDefault(t => t.Hunter == hunter) ?? throw new ArgumentException($"no HD turret for {hunter} (Core HdTurret.All)")).Game : entry.Game;
            Model model = Read.GetModelInstance(turret ? "WeavelAlt_Turret_lod0" : Metadata.HunterModels[hunter][2]).Model;
            List<GeometryBaker.Batch> batches = GeometryBaker.Bake(model, new float[3], out _, useAnimation: false, useMatrixStack: true, skinned: true);
            // (the bake left the bind pose in each node's Transform)
            Console.WriteLine($"{model.Name}: scale {model.Scale.X}, {batches.Count} batches, {model.NodeMatrixIds.Count} slots: "
                + string.Join(", ", model.NodeMatrixIds.Select((n, i) => $"{i}={model.Nodes[n].Name}")) + "; nodes: "
                + string.Join(", ", model.Nodes.Select((n, i) => $"{i}={n.Name}(parent {n.ParentIndex})")) + "; materials: "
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
                    // the DS batch's kind (hdalt_build.py: which material its triangles get)
                    w.Write((b.Additive ? 1 : 0) | (b.Translucent ? 2 : 0) | (b.Texgen ? 4 : 0) | (b.Unlit ? 8 : 0) | (b.AlphaCutout ? 16 : 0));
                    int n = b.Verts.Count / S;
                    Console.WriteLine($"  batch {b.W}x{b.H}: {n / 3} tris, additive {b.Additive}, translucent {b.Translucent}, texgen {b.Texgen}, unlit {b.Unlit}, cutout {b.AlphaCutout}, mat alpha {b.MatAlpha}");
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
            File.WriteAllText(Path.Combine(outDir, "body.cfg"), string.Create(ci, $"height {NativeBody.PlayerHeight:F4}\nfeet {lo:F4}\ngame {game}\n"));

            // materials
            List<GxMaterial> trophy = Mdl0Gx.Read(brres);
            GxMaterial Mat(string name) => trophy.Find(m => m.Name == name) ?? throw new InvalidDataException($"no {name} in {brres}");
            var (mats, used) = hunter switch
            {
                Hunter.Kanden => KandenMaterials(Mat),
                Hunter.Sylux => SyluxMaterials(Mat),
                Hunter.Spire => SpireMaterials(Mat),
                Hunter.Noxus when args.Contains("--trophy") => NoxusTrophyMaterials(Mat, trophy),
                Hunter.Noxus => NoxusMaterials(Mat),
                Hunter.Trace when args.Contains("--trophy") => (trophy.Select(m => Json(m, m.Name, null)).ToList<object>(), trophy.ToArray()), // the Triskelion from trophy pieces (vh_build.py --hunter Trace): every trophy material by name
                // Weavel's Halfturret from trophy pieces (session): every trophy material by name, then the walker's blade
                // trail (the DS Weavel_Sword, faded: Core HdAlt.Weavel.Fades); the turret has no trail but the DS gun head in
                // Weavel_c01's program wearing weavel_t (halfturret/turret_tex.py: the DS turret texture in the trophy's metal, made
                // the way HD Weavel's handgun texture B was, the owner's pick)
                Hunter.Weavel when args.Contains("--trophy") => (trophy.Select(m => Json(m, m.Name, null)).Concat(turret
                    ? new[] { Json(Mdl0Gx.Find(brres, trophy, "Weavel_c01@weavel_c=weavel_t") ?? throw new InvalidDataException("no Weavel_c01"), "Weavel_alt_gun", null) }
                    : new[] { Json(Mat("Weavel_c02"), "Weavel_blade", null), Blended(Mat("Weavel_sword"), "Weavel_alt_trail", "alt_trail") }).ToList(), trophy.ToArray()), // Weavel_blade: the arm blade's trophy pieces (walker 2, owner 12-18 "closer to the mod": the mod's walker shows none at rest), faded in with the slash as the trail is
                _ => throw new ArgumentException($"no material list for {hunter}"),
            };
            File.WriteAllText(Path.Combine(outDir, "body.gx.json"), JsonSerializer.Serialize(new { source = $"Tools -hdalt ({Path.GetFileName(brres)} + DS {model.Name})", materials = mats },
                new JsonSerializerOptions { WriteIndented = true }));
            foreach (string? tn in used.SelectMany(m => m.TexNames))
            {
                if (tn == null) continue;
                string from = Path.Combine(Path.GetDirectoryName(brres)!, tn + ".png");
                if (File.Exists(from)) File.Copy(from, Path.Combine(outDir, tn + ".png"), true);
                else Console.WriteLine($"missing texture {from}");
            }
            Console.WriteLine($"{outDir}: alt_src.bin, body.cfg, body.gx.json; next: python hdalt_build.py \"{outDir}\"");
        }

        // Kanden (look test 4): Kanden_alt_body / Kanden_alt_eye (the vioret chrome, HD stripes), Kanden_yellow (the glow)
        static (List<object>, GxMaterial[]) KandenMaterials(Func<string, GxMaterial> mat)
        {
            GxMaterial vio = mat("Kanden_vioret"), yel = mat("Kanden_yellow");
            return (new List<object> { HdMaterial(vio, "Kanden_alt_body", "alt_detail", "alt_mask"), HdMaterial(vio, "Kanden_alt_eye", "alt_eye_detail", "alt_eye_mask"), Json(yel, yel.Name, null) },
                new[] { vio, yel });
        }

        // Sylux's Lockjaw, Route C (owner 12-18 [lockjaw-hd]): Sylux_alt_body = the trophy's Sylux_grey chrome x alt_detail (the vanilla
        // dark paint, its navy parts tinted toward the trophy's Sylux_navy: lockjaw/lj_build.py), then where the HD mask is over 0.5
        // the vanilla's green lights in the trophy's Sylux_green (alt_grad). The DS core's glow quad (blinn2) is not drawn: our
        // Beyond orb is (body.cfg "orb"), flickering by blinn2's animated alpha (App MatchHdAlt)
        static (List<object>, GxMaterial[]) SyluxMaterials(Func<string, GxMaterial> mat)
        {
            GxMaterial grey = mat("Sylux_grey");
            // Sylux_alt_beam: the DS WaveBeam (the arc between the front tips) x8 in its own colours, alpha-blended, scrolling
            // across as the DS one's UV animation does (owner 12-18 [lockjaw-hd]: "the little electric bolt that bridges the two
            // pieces is animated in vanilla and ours is static"): +4 widths over its 30-frame loop at 30 frames/s = 4.138/s
            // Sylux_alt_core: the DS Ball's starburst x8 on a round shell on BallSpinner, added inside our orb, so the orb
            // visibly spins and lurches with the vanilla core's own node animation (owner: "we may have to modify the orb to
            // make it even visible that it is spinning or 'rolling'")
            return (new List<object> { HdMaterial(grey, "Sylux_alt_body", "alt_detail", "alt_mask"),
                Blended(4, 5, "Sylux_alt_beam", "alt_beam", scrollS: 4f * 30f / 29f, wrapS: 1), Blended(4, 1, "Sylux_alt_core", "alt_core", wrapS: 1) }, new[] { grey });
        }

        // Spire's Dialanche: the trophy's own programs on the DS boulder. Spire_alt_rock / Spire_alt_rock2
        // (the left / right rock arms, two DS textures) = Spire_torsoA as it is (texture x lighting, plus its reflection x the
        // spec map) with its colour / spec layers swapped for alt_c / alt_s (alt_c2 / alt_s2): the vanilla rock's faces and
        // cracks redrawn x8 in the trophy's orange plates and grey stone (dialanche/dl_build.py); Spire_alt_glow = the trophy's
        // Spire_orange (its reflection through orange..yellow) on the vanilla's gold env-mapped core; Spire_alt_trail = the DS
        // ALT_Rock_01_tga (alpha 0 at rest) x8, blended, faded by that material's animated alpha (Core HdAlt.Spire.Fades). The
        // trophy's own 512 px atlases are not used (dl_build.py drops their copies)
        static (List<object>, GxMaterial[]) SpireMaterials(Func<string, GxMaterial> mat)
        {
            GxMaterial rock = mat("Spire_torsoA"), orange = mat("Spire_orange");
            Func<string, string> Swap(string k) => n => n == "Spire_torsoA_c" ? "alt_c" + k : n == "Spire_torsoA_s" ? "alt_s" + k : n;
            return (new List<object> { Json(rock, "Spire_alt_rock", null, Swap("")), Json(rock, "Spire_alt_rock2", null, Swap("2")),
                Json(orange, "Spire_alt_glow", null), Blended(4, 5, "Spire_alt_trail", "alt_trail") }, new[] { rock, orange });
        }

        // Noxus (his look test 1): Noxus_alt_body = the trophy's NOX_Body chrome (its base texture is one flat colour, so the
        // DS UVs carry it) x the vanilla dark paint, then where the HD mask is over 0.5 the vanilla's cyan lights and pale
        // outlines in the trophy's own Light / shinyMetal gradients (alt_grad); Noxus_alt_eye = the DS eye glow (EyeDecal) in
        // the Light gradient, blended; Noxus_alt_trail = the blade's trail (ArmTracer), blended, faded by the DS material's
        // animated alpha (Core HdAlt.Noxus.Fades)
        static (List<object>, GxMaterial[]) NoxusMaterials(Func<string, GxMaterial> mat)
        {
            GxMaterial body = mat("NOX_Body"), glow = mat("NOX_Glow");
            return (new List<object> { HdMaterial(body, "Noxus_alt_body", "alt_detail", "alt_mask"), Blended(glow, "Noxus_alt_eye", "alt_eye"), Blended(glow, "Noxus_alt_trail", "alt_trail") },
                new[] { body });
        }

        // Noxus look test 2 (--trophy, owner 12-17 "Yes, build it"): the Vhoscythe built from the trophy's own pieces
        // (brawl_extract/rig_work/hd_alt/vhoscythe/vh_build.py writes body.bin), so every trophy material as it is, named as
        // the trophy names it (the groups use those names), then the blade's trail as look test 1's (Noxus_alt_trail, faded)
        static (List<object>, GxMaterial[]) NoxusTrophyMaterials(Func<string, GxMaterial> mat, List<GxMaterial> trophy)
        {
            var list = trophy.Select(m => Json(m, m.Name, null)).ToList();
            list.Add(Blended(mat("NOX_Glow"), "Noxus_alt_trail", "alt_trail"));
            return (list, trophy.ToArray());
        }

        // an unlit texture, blended as the trophy's glow (its blend factors, no depth write, both faces)
        static object Blended(GxMaterial like, string name, string tex) => Blended(like.BlendSrc, like.BlendDst, name, tex);

        // ... with its own blend factors (GX: 1 = one, 4 = source alpha, 5 = one minus source alpha), optionally scrolling
        // across (UV widths per second; wrapS 1 = repeat across)
        static object Blended(int blendSrc, int blendDst, string name, string tex, float scrollS = 0, int wrapS = 0) => new
        {
            name,
            stages = new[] { new
            {
                c = new[] { 15, 15, 15, 8 }, cop = 0, cbias = 0, cscale = 0, cclamp = 1, cdest = 0,
                a = new[] { 7, 7, 7, 4 }, aop = 0, abias = 0, ascale = 0, aclamp = 1, adest = 0,
                texmap = 0, texcoord = 0, ras = 7, kc = 0xFF, ka = 0xFF, rswap = 0, tswap = 0,
            } },
            konst = new[] { new float[4], new float[4], new float[4], new float[4] },
            lit = false,
            layers = new[] { new { name = tex, texmap = 0, texcoord = 0, env = false, mtx = new[] { 1f, 0, 0, 0, 1, 0 }, scroll = new[] { scrollS, 0 }, wrap = new[] { wrapS, 0 } } },
            blend = true, blendSrc, blendDst, depthWrite = false, alphaTest = false, cull = 0,
        };

        // the trophy's chrome x the vanilla dark paint (detail, x2: look test 4's detail stage), then the yellow where the HD
        // stripe field (mask) is over 0.5, as sharp as look test 4's cut triangles: (m + 1/8 - 1/2) x 4, three times (64x the
        // field's slope, centred on 0.5) into register C2, then lerp(chrome, alt_grad, C2). Unlit yellow as test 4's.
        static int MaskSteps;

        static object HdMaterial(GxMaterial vio, string name, string detail, string mask)
        {
            int tc = vio.NumTexGen, tm = 0;
            while (tm < 8 && vio.TexNames[tm] != null) tm++;
            var extra = new List<(string Tex, int Tc, int Tm)> { (detail, tc, tm), (mask, tc + 1, tm + 1), ("alt_grad", tc + 2, tm + 2) };
            var stages = vio.Stages.Take(vio.NumTevStage).Select(Stage).ToList();
            object St(int[] c, int cbias, int cscale, int cdest, int tmap, int tcoord, int kc) => new
            {
                c, cop = 0, cbias, cscale, cclamp = 1, cdest,
                a = new[] { 7, 7, 7, 0 }, aop = 0, abias = 0, ascale = 0, aclamp = 1, adest = 0,
                texmap = tmap, texcoord = tcoord, ras = 7, kc, ka = 0xFF, rswap = 0, tswap = 0,
            };
            stages.Add(St(new[] { 15, 0, 8, 15 }, 0, 1, 0, tm, tc, 0xFF));          // PREV = PREV x detail x 2
            stages.Add(St(new[] { 14, 15, 15, 8 }, 2, 2, 3, tm + 1, tc + 1, 7));    // C2 = (mask + 1/8 - 1/2) x 4
            // C2 = (C2 + 1/8 - 1/2) x 4 ... 64x, as many as the shader's 8 stages leave room for (Noxus's NOX_Body has 4
            // stages of its own: his hdalt_build bakes the missing x4 into alt_mask; MaskSteps prints how many ran)
            MaskSteps = Math.Min(3, GxShader.MaxStages - stages.Count);
            if (MaskSteps < 3) Console.WriteLine($"{name}: {stages.Count + MaskSteps} stages, mask x{1 << (2 * MaskSteps)} in the shader (the rest baked into the mask)");
            for (int k = 1; k < MaskSteps; k++) stages.Add(St(new[] { 14, 15, 15, 6 }, 2, 2, 3, -1, 0, 7));
            stages.Add(St(new[] { 0, 8, 6, 15 }, 0, 0, 0, tm + 2, tc + 2, 0xFF));   // PREV = lerp(PREV, alt_grad, C2)
            return Json(vio, name, (stages, extra));
        }

        static object Stage(GxTevStage s) => new
        {
            c = new[] { s.Ca, s.Cb, s.Cc, s.Cd }, cop = s.Cop, cbias = s.Cbias, cscale = s.Cscale, cclamp = s.Cclamp, cdest = s.Cdest,
            a = new[] { s.Aa, s.Ab, s.Ac, s.Ad }, aop = s.Aop, abias = s.Abias, ascale = s.Ascale, aclamp = s.Aclamp, adest = s.Adest,
            texmap = s.TexMap, texcoord = s.TexCoord, ras = s.RasChan, kc = s.KcSel, ka = s.KaSel, rswap = s.RasSwap, tswap = s.TexSwap,
        };

        static float[] V4(System.Numerics.Vector4 v) => new[] { v.X, v.Y, v.Z, v.W };

        // a brres material as GxJson reads it (registers, channels and swap tables whole), plus the HD stages and layers
        static object Json(GxMaterial m, string name, (List<object> Stages, List<(string Tex, int Tc, int Tm)> Extra)? hd, Func<string, string>? texName = null)
        {
            var layers = new List<object>();
            for (int t = 0; t < m.NumTexGen; t++)
            {
                GxLayer? L = m.Layers[t];
                if (L == null || L.Name == null) continue;
                bool env = m.TexGenSrc[t] == 1 || L.MapMode is 1 or 3 or 4;
                if (env) Console.WriteLine($"{m.Name} env layer {L.Name}: scale {L.Scale}, rot {L.RotDeg}, trans {L.Trans}, map mode {L.MapMode}, texgen src {m.TexGenSrc[t]}");
                if (!env && (L.Scale != System.Numerics.Vector2.One || L.RotDeg != 0 || L.Trans != System.Numerics.Vector2.Zero))
                    Console.WriteLine($"{m.Name} layer {L.Name}: UV transform not carried (scale {L.Scale}, rot {L.RotDeg}, trans {L.Trans})");
                layers.Add(new { name = texName?.Invoke(L.Name) ?? L.Name, texmap = L.TexMapId, texcoord = t, env, mtx = new[] { 1f, 0, 0, 0, 1, 0 }, scroll = new[] { 0f, 0 } });
            }
            if (hd is { } h)
                foreach (var (tex, tc, tm) in h.Extra)
                    layers.Add(new { name = tex, texmap = tm, texcoord = tc, env = false, mtx = new[] { 1f, 0, 0, 0, 1, 0 }, scroll = new[] { 0f, 0 }, wrap = new[] { 2, 2 } }); // mirrored: as test 4's fields
            var swap = new int[4][];
            for (int t = 0; t < 4; t++) swap[t] = new[] { m.Swap[t, 0], m.Swap[t, 1], m.Swap[t, 2], m.Swap[t, 3] };
            return new
            {
                name,
                stages = hd?.Stages ?? m.Stages.Take(m.NumTevStage).Select(Stage).ToList(),
                konst = m.Konst.Select(V4).ToArray(),
                lit = m.Lit,
                chan = m.Chan.Take(Math.Max(1, m.NumChans)).Select(c => new { mat = V4(c.Mat), amb = V4(c.Amb), ctrl = c.ColorCtrl, actrl = c.AlphaCtrl }).ToArray(),
                reg = m.Reg.Select(V4).ToArray(),
                swap,
                layers,
                blend = m.BlendEnable, blendSrc = m.BlendSrc, blendDst = m.BlendDst, depthWrite = m.DepthWrite, alphaTest = m.AlphaTest, cull = m.CullMode,
            };
        }
    }
}
