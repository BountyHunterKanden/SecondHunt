using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using MphRecomp.Campaign;
using MphRecomp.Multiplayer;
using OpenTK.Mathematics;

namespace MphRead
{
    // Limoki's low-poly pirate on our own skeleton (Core Multiplayer/TrooperStandin.cs) as the no-import Trooper's files:
    //   -trooperstandin emit <glb> out=<dir>        body.bin (her mesh, uvs and skin weights on our joints; no clips),
    //                                               body.cfg, body.gx.json (paint x lighting + her glow), her PNGs as-is
    //   -trooperstandin check <dir> [ref=<glb>]     loads <dir> as the game does and checks it: our bone names, no clips,
    //                                               every corner's weights summing to 1; with ref= (a private
    //                                               Prime 1 reference pack, read at run time, never stored) no joint within
    //                                               2 cm of a Retro CINF joint and no Retro bone name; then builds every
    //                                               move and prints its length, keys and floor
    //   -trooperstandin frames <dir> <move> <t...>  every joint's model position at those times (to hold against the
    //                                               scratch Python build the moves were judged on)
    //   -trooperstandin charge <dir> [sheet=<png>] [old]   a held charge in a real match on that Trooper body (the import's or the
    //                                               stand-in's): once the gun is up it stays still (BodyClips.TorsoStill), and the
    //                                               release still fires; old = the looping clip it had
    //   -trooperstandin rate <dir> [old]            every beam fired in a real match, held and tapped: his gun kicks once a shot
    //                                               (BodyClips.ShotKicks); old = the looping clip he had
    // Her joints' weights go to ours by Takes: each of our joints takes her joints whose weight groups it now carries.
    internal static class TrooperStandinTool
    {
        // our joint <- her joints (names as her glb has them)
        static readonly (string Ours, string[] Hers)[] Takes =
        {
            ("pelvis", new[] { "root", "Skeleton_Root" }), ("waist", new[] { "Spine_1" }), ("chest", new[] { "Spine_2", "Collar" }),
            ("neck", new[] { "Neck_1" }), ("head", new[] { "Head_1", "Jaw_1" }),
            ("clavicle.L", new[] { "L_collar" }), ("upperarm.L", new[] { "L_shoulder" }), ("forearm.L", new[] { "L_elbow" }),
            ("hand.L", new[] { "L_wrist", "L_blade_rotation", "Swoosh_LCTR" }),
            ("clavicle.R", new[] { "R_collar" }), ("upperarm.R", new[] { "R_shoulder" }), ("forearm.R", new[] { "R_elbow", "R_gun_LCTR" }),
            ("cannon.R", new[] { "R_wrist", "R_index_1" }),
            ("thigh.L", new[] { "L_hip" }), ("shin.L", new[] { "L_knee" }), ("foot.L", new[] { "L_ankle" }), ("toe.L", new[] { "L_ball" }),
            ("thigh.R", new[] { "R_hip" }), ("shin.R", new[] { "R_knee" }), ("foot.R", new[] { "R_ankle" }), ("toe.R", new[] { "R_ball" }),
        };

        const float NearCinf = 0.02f;

        public static void Run(string[] args)
        {
            string mode = args.Length > 1 ? args[1] : "";
            string? path = args.Length > 2 ? Path.GetFullPath(args[2]) : null;
            string? outDir = null, refGlb = null;
            foreach (string a in args.Skip(3))
            {
                if (a.StartsWith("out=")) outDir = Path.GetFullPath(a[4..]);
                else if (a.StartsWith("ref=")) refGlb = Path.GetFullPath(a[4..]);
            }
            if (path == null) throw new ArgumentException("usage: -trooperstandin emit <glb> out=<dir> | check <dir> [ref=<glb>] | frames <dir> <move> <t...>");
            if (mode == "emit")
            {
                if (outDir == null) throw new ArgumentException("emit needs out=<dir>");
                Emit(path, outDir);
            }
            else if (mode == "emitarm")
            {
                if (outDir == null) throw new ArgumentException("emitarm needs out=<dir>");
                EmitArm(path, outDir);
            }
            else if (mode == "checkarm") CheckArm(path);
            else if (mode == "charge") Charge(path, args.Skip(3).FirstOrDefault(a => a.StartsWith("sheet="))?[6..], args.Contains("old"));
            else if (mode == "rate") Rate(path, args.Contains("old"), args.Contains("trace"));
            else if (mode == "check") Check(path, refGlb);
            else if (mode == "frames") Frames(path, args[3], args.Skip(4).Select(x => Single.Parse(x, CultureInfo.InvariantCulture)).ToArray());
            else throw new ArgumentException($"unknown mode {mode}");
        }

        // ---------------- emit ----------------

        static void Emit(string glbPath, string outDir)
        {
            var g = Gltf.Read(glbPath);
            JsonElement root = g.Root;
            JsonElement prim = root.GetProperty("meshes")[0].GetProperty("primitives")[0];
            JsonElement at = prim.GetProperty("attributes");
            float[] P = g.Floats(at.GetProperty("POSITION").GetInt32());
            float[] N = g.Floats(at.GetProperty("NORMAL").GetInt32());
            float[] UV = g.Floats(at.GetProperty("TEXCOORD_0").GetInt32());
            int[] Jh = g.Ints(at.GetProperty("JOINTS_0").GetInt32());
            float[] Wh = g.Floats(at.GetProperty("WEIGHTS_0").GetInt32());
            int[] tri = g.Ints(prim.GetProperty("indices").GetInt32());
            JsonElement skin = root.GetProperty("skins")[0];
            int[] joints = skin.GetProperty("joints").EnumerateArray().Select(e => e.GetInt32()).ToArray();
            string[] herNames = joints.Select(i => root.GetProperty("nodes")[i].GetProperty("name").GetString() ?? "").ToArray();

            var take = new Dictionary<string, int>();
            foreach ((string ours, string[] hers) in Takes)
            {
                int b = TrooperStandin.Index(ours);
                if (b < 0) throw new InvalidDataException($"Takes names {ours}, not in the rig");
                foreach (string h in hers) take[h] = b;
            }
            int nv = P.Length / 3;
            // her weights onto our joints (summed per joint, the 4 biggest kept, renormalised)
            var vb = new int[nv, 4];
            var vw = new float[nv, 4];
            for (int v = 0; v < nv; v++)
            {
                var acc = new Dictionary<int, float>();
                for (int k = 0; k < 4; k++)
                {
                    float wt = Wh[4 * v + k];
                    if (wt <= 0) continue;
                    string h = herNames[Jh[4 * v + k]];
                    if (!take.TryGetValue(h, out int b)) throw new InvalidDataException($"vertex {v}: her joint {h} has weight but no joint of ours takes it");
                    acc[b] = acc.GetValueOrDefault(b) + wt;
                }
                var list = acc.OrderByDescending(x => x.Value).Take(4).ToList();
                float s = list.Sum(x => x.Value);
                for (int k = 0; k < list.Count; k++)
                {
                    vb[v, k] = list[k].Key;
                    vw[v, k] = list[k].Value / s;
                }
            }

            Directory.CreateDirectory(outDir);
            TrooperStandin.Joint[] rig = TrooperStandin.Rig;
            var ms = new MemoryStream();
            var w = new BinaryWriter(ms);
            w.Write(Encoding.ASCII.GetBytes("MPHGUN1\0"));
            w.Write((uint)rig.Length);
            for (int i = 0; i < rig.Length; i++)
            {
                w.Write(TrooperStandin.ParentOf(i));
                w.Write(rig[i].Bind.X); w.Write(rig[i].Bind.Y); w.Write(rig[i].Bind.Z);
                byte[] nm = Encoding.Latin1.GetBytes(rig[i].Name);
                w.Write((byte)nm.Length); w.Write(nm);
            }
            // one material: every corner of her triangles, 19 floats each (pos, normal, uv with V flipped for the
            // loader's 1 - v, white colour, palette-local bones, weights)
            var palette = new SortedSet<int>();
            for (int v = 0; v < nv; v++) for (int k = 0; k < 4; k++) if (vw[v, k] > 0) palette.Add(vb[v, k]);
            if (palette.Count > 32) throw new InvalidDataException($"{palette.Count} bones in one material");
            var local = palette.Select((b, k) => (b, k)).ToDictionary(x => x.b, x => x.k);
            w.Write(1u);
            w.Write((uint)palette.Count);
            foreach (int b in palette) w.Write(b);
            w.Write((uint)tri.Length);
            const float whiteBa = (float)(255 + 0.999);
            foreach (int v in tri)
            {
                w.Write(P[3 * v]); w.Write(P[3 * v + 1]); w.Write(P[3 * v + 2]);
                w.Write(N[3 * v]); w.Write(N[3 * v + 1]); w.Write(N[3 * v + 2]);
                w.Write(UV[2 * v]); w.Write(1 - UV[2 * v + 1]);
                w.Write(1f); w.Write(1f); w.Write(whiteBa);
                for (int k = 0; k < 4; k++) w.Write(vw[v, k] > 0 ? (float)local[vb[v, k]] : 0f);
                for (int k = 0; k < 4; k++) w.Write(vw[v, k]);
            }
            w.Write(0u);   // no clips: the moves are built at load (TrooperStandin.Make)
            w.Flush();
            File.WriteAllBytes(Path.Combine(outDir, "body.bin"), ms.ToArray());

            float lo = Single.MaxValue, hi = Single.MinValue;
            for (int v = 0; v < nv; v++) { lo = Math.Min(lo, P[3 * v + 1]); hi = Math.Max(hi, P[3 * v + 1]); }
            string F(float x) => x.ToString("F4", CultureInfo.InvariantCulture);
            File.WriteAllText(Path.Combine(outDir, "body.cfg"),
                $"height {F(hi - lo)}\nfeet {F(lo)}\nroot pelvis\ngame {TrooperStandin.Game}\n");

            // her two images, as she made them: the paint (baseColor) and the glow (emissive)
            JsonElement mat = root.GetProperty("materials")[0];
            int Image(int texture) => root.GetProperty("textures")[texture].GetProperty("source").GetInt32();
            int body = Image(mat.GetProperty("pbrMetallicRoughness").GetProperty("baseColorTexture").GetProperty("index").GetInt32());
            int glow = Image(mat.GetProperty("emissiveTexture").GetProperty("index").GetInt32());
            File.WriteAllBytes(Path.Combine(outDir, "Body.png"), g.Image(body));
            File.WriteAllBytes(Path.Combine(outDir, "Glow.png"), g.Image(glow));
            File.WriteAllText(Path.Combine(outDir, "body.gx.json"), GxJson());
            Console.WriteLine($"emit: {rig.Length} bones, {tri.Length / 3} triangles ({palette.Count} bones weighted), height {F(hi - lo)}, feet {F(lo)} -> {outDir}");
        }

        // ---------------- emitarm: her first-person arm cannon ----------------
        // (owner 2026-12-18: "Pirate Beam Trooper Lowpoly Arm + Anim.glb") her forearm, hand and claws on her own
        // 12-bone rig (rotated binds: MPHGUN2), her one clip (the weapon switch) sampled per key as "switch" (Core
        // TrooperStandinArm.SwitchClip), plus one unweighted bone of ours, "muzzle", on the wrist's line past the claws
        // (where MPH's muzzle point goes). Only what her file has (owner 12-18 "remove the glow. this should just have what
        // she gave us"): her file has no glow map, so no glow and no pulse
        static readonly Vector3 ArmMuzzle = new(-2.30f, 2.79f, -0.365f);

        static void EmitArm(string glbPath, string outDir)
        {
            var g = Gltf.Read(glbPath);
            JsonElement root = g.Root;
            JsonElement nodes = root.GetProperty("nodes");
            JsonElement prim = root.GetProperty("meshes")[0].GetProperty("primitives")[0];
            JsonElement at = prim.GetProperty("attributes");
            float[] P = g.Floats(at.GetProperty("POSITION").GetInt32());
            float[] N = g.Floats(at.GetProperty("NORMAL").GetInt32());
            float[] UV = g.Floats(at.GetProperty("TEXCOORD_0").GetInt32());
            int[] Jh = g.Ints(at.GetProperty("JOINTS_0").GetInt32());
            float[] Wh = g.Floats(at.GetProperty("WEIGHTS_0").GetInt32());
            int[] tri = g.Ints(prim.GetProperty("indices").GetInt32());
            JsonElement skin = root.GetProperty("skins")[0];
            int[] joints = skin.GetProperty("joints").EnumerateArray().Select(e => e.GetInt32()).ToArray();
            float[] ibm = g.Floats(skin.GetProperty("inverseBindMatrices").GetInt32());
            int nj = joints.Length, nb = nj + 1, muzzle = nj;
            var parentNode = Enumerable.Repeat(-1, nodes.GetArrayLength()).ToArray();
            for (int i = 0; i < parentNode.Length; i++)
            {
                if (nodes[i].TryGetProperty("children", out JsonElement ch)) foreach (JsonElement c in ch.EnumerateArray()) parentNode[c.GetInt32()] = i;
            }
            string[] names = joints.Select(i => nodes[i].GetProperty("name").GetString() ?? "").Append("muzzle").ToArray();
            int[] parent = joints.Select(i => Array.IndexOf(joints, parentNode[i])).Append(Array.IndexOf(names, "Wrist")).ToArray();
            if (parent[muzzle] < 0) throw new InvalidDataException("her arm has no Wrist bone for the muzzle");
            if (names.Distinct().Count() != nb) throw new InvalidDataException("bone names repeat");
            // glTF's column-major inverse binds are OpenTK's row-vector matrices as stored
            var inv = new Matrix4[nb];
            for (int b = 0; b < nj; b++)
            {
                int o = 16 * b;
                inv[b] = new Matrix4(ibm[o], ibm[o + 1], ibm[o + 2], ibm[o + 3], ibm[o + 4], ibm[o + 5], ibm[o + 6], ibm[o + 7],
                    ibm[o + 8], ibm[o + 9], ibm[o + 10], ibm[o + 11], ibm[o + 12], ibm[o + 13], ibm[o + 14], ibm[o + 15]);
            }
            inv[muzzle] = Matrix4.CreateTranslation(-ArmMuzzle);
            Vector3 muzzleLocal = Vector3.TransformPosition(ArmMuzzle, inv[parent[muzzle]]);

            // her clip, each joint's local TRS per key (rest TRS where she keyed nothing)
            JsonElement anim = root.GetProperty("animations")[0];
            float duration = 0;
            foreach (JsonElement s in anim.GetProperty("samplers").EnumerateArray())
            {
                float[] tin = g.Floats(s.GetProperty("input").GetInt32());
                duration = Math.Max(duration, tin.Max());
            }
            const int Fps = 24;
            int keys = Math.Max(2, (int)MathF.Round(duration * Fps) + 1);
            float tick = duration / (keys - 1);
            var frames = new float[keys * nb * 10];
            float[] Rest(int node, string path, int n, float[] dflt)
            {
                JsonElement e = nodes[node];
                return e.TryGetProperty(path, out JsonElement v) ? v.EnumerateArray().Select(x => x.GetSingle()).ToArray() : dflt;
            }
            for (int b = 0; b < nb; b++)
            {
                for (int k = 0; k < keys; k++)
                {
                    int o = (k * nb + b) * 10;
                    float[] r = { 0, 0, 0, 1 }, t = { 0, 0, 0 }, sc = { 1, 1, 1 };
                    if (b == muzzle) t = new[] { muzzleLocal.X, muzzleLocal.Y, muzzleLocal.Z };
                    else
                    {
                        int node = joints[b];
                        r = Rest(node, "rotation", 4, r); t = Rest(node, "translation", 3, t); sc = Rest(node, "scale", 3, sc);
                        foreach (JsonElement c in anim.GetProperty("channels").EnumerateArray())
                        {
                            JsonElement tg = c.GetProperty("target");
                            if (!tg.TryGetProperty("node", out JsonElement tn) || tn.GetInt32() != node) continue;
                            JsonElement s = anim.GetProperty("samplers")[c.GetProperty("sampler").GetInt32()];
                            string path = tg.GetProperty("path").GetString()!;
                            float[] v = SampleChannel(g, s, k * tick, path == "rotation" ? 4 : 3);
                            if (path == "rotation") r = v; else if (path == "translation") t = v; else if (path == "scale") sc = v;
                        }
                    }
                    Array.Copy(r, 0, frames, o, 4); Array.Copy(t, 0, frames, o + 4, 3); Array.Copy(sc, 0, frames, o + 7, 3);
                }
            }

            Directory.CreateDirectory(outDir);
            var ms = new MemoryStream();
            var w = new BinaryWriter(ms);
            w.Write(Encoding.ASCII.GetBytes("MPHGUN2\0"));
            w.Write(nb);
            for (int b = 0; b < nb; b++)
            {
                w.Write(parent[b]);
                Matrix4 m = inv[b];
                foreach (float f in new[] { m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24, m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44 }) w.Write(f);
                byte[] nm = Encoding.Latin1.GetBytes(names[b]);
                w.Write((byte)nm.Length); w.Write(nm);
            }
            int nv = P.Length / 3;
            var palette = new SortedSet<int>();
            for (int v = 0; v < nv; v++) for (int k = 0; k < 4; k++) if (Wh[4 * v + k] > 0) palette.Add(Jh[4 * v + k]);
            var local = palette.Select((b, k) => (b, k)).ToDictionary(x => x.b, x => x.k);
            w.Write(1);
            w.Write(palette.Count);
            foreach (int b in palette) w.Write(b);
            w.Write(tri.Length);
            const float whiteBa = (float)(255 + 0.999);
            foreach (int v in tri)
            {
                float sum = 0;
                for (int k = 0; k < 4; k++) sum += Wh[4 * v + k];
                w.Write(P[3 * v]); w.Write(P[3 * v + 1]); w.Write(P[3 * v + 2]);
                w.Write(N[3 * v]); w.Write(N[3 * v + 1]); w.Write(N[3 * v + 2]);
                w.Write(UV[2 * v]); w.Write(1 - UV[2 * v + 1]);
                w.Write(1f); w.Write(1f); w.Write(whiteBa);
                for (int k = 0; k < 4; k++) w.Write(Wh[4 * v + k] > 0 ? (float)local[Jh[4 * v + k]] : 0f);
                for (int k = 0; k < 4; k++) w.Write(Wh[4 * v + k] / sum);
            }
            w.Write(1);
            byte[] an = Encoding.Latin1.GetBytes(TrooperStandinArm.SwitchClip);
            w.Write((byte)an.Length); w.Write(an);
            w.Write(duration); w.Write(tick); w.Write(keys);
            foreach (float f in frames) w.Write(f);
            w.Flush();
            File.WriteAllBytes(Path.Combine(outDir, "body.bin"), ms.ToArray());

            // the Trooper's height, so NativeBody.Scale (1.7 / height) sizes her arm as her body
            string F(float x) => x.ToString("F4", CultureInfo.InvariantCulture);
            NativeBody trooper = NativeBody.Load(Path.Combine(Path.GetDirectoryName(outDir)!, "Trooper"));
            File.WriteAllText(Path.Combine(outDir, "body.cfg"),
                $"height {F(trooper.Height)}\nfeet {F(trooper.Feet)}\nroot Arm\ngame {TrooperStandinArm.Game}\n");

            JsonElement mat = root.GetProperty("materials")[0];
            int img = root.GetProperty("textures")[mat.GetProperty("pbrMetallicRoughness").GetProperty("baseColorTexture").GetProperty("index").GetInt32()]
                .GetProperty("source").GetInt32();
            byte[] paint = g.Image(img);
            File.WriteAllBytes(Path.Combine(outDir, "Body.png"), paint);
            File.WriteAllText(Path.Combine(outDir, "body.gx.json"), GxJson(glow: false).Replace("Limoki's low-poly pirate (her paint and glow), on Second Hunt's own trooper stand-in skeleton",
                "Limoki's low-poly pirate first-person arm cannon (her paint, her rig, her switch clip; no glow: her file has none)"));
            Console.WriteLine($"emitarm: {nb} bones ({nj} hers + muzzle), {tri.Length / 3} triangles ({palette.Count} bones weighted), clip {TrooperStandinArm.SwitchClip} "
                + $"{duration:0.000} s in {keys} keys, no glow -> {outDir}");
        }

        // a sampler at time t: LINEAR (rotations normalised lerp) or STEP; the ends held
        static float[] SampleChannel(Gltf g, JsonElement s, float t, int n)
        {
            float[] tin = g.Floats(s.GetProperty("input").GetInt32());
            float[] v = g.Floats(s.GetProperty("output").GetInt32());
            bool step = s.TryGetProperty("interpolation", out JsonElement ip) && ip.GetString() == "STEP";
            int k = 0;
            while (k + 1 < tin.Length && tin[k + 1] <= t + 1e-6f) k++;
            float[] a = v.AsSpan(k * n, n).ToArray();
            if (step || k + 1 >= tin.Length || t <= tin[k]) return a;
            float f = (t - tin[k]) / (tin[k + 1] - tin[k]);
            float[] b = v.AsSpan((k + 1) * n, n).ToArray();
            if (n == 4 && a[0] * b[0] + a[1] * b[1] + a[2] * b[2] + a[3] * b[3] < 0) for (int i = 0; i < 4; i++) b[i] = -b[i];
            var o = new float[n];
            for (int i = 0; i < n; i++) o[i] = a[i] + (b[i] - a[i]) * f;
            if (n == 4)
            {
                float len = MathF.Sqrt(o[0] * o[0] + o[1] * o[1] + o[2] * o[2] + o[3] * o[3]);
                for (int i = 0; i < 4; i++) o[i] /= len;
            }
            return o;
        }

        static void CheckArm(string dir)
        {
            var errors = new List<string>();
            NativeBody body = NativeBody.Load(dir);
            HdGun g = body.Data;
            if (body.Game != TrooperStandinArm.Game) errors.Add($"game {body.Game}");
            if (body.Clip(TrooperStandinArm.SwitchClip) is not HdGun.Anim sw) errors.Add("no switch clip");
            else
            {
                // the clip at 0 and at its end: the rest the cannon is cut in, back where it started
                body.Pose(sw, 0);
                var a = body.World.Select(m => m.ExtractTranslation()).ToArray();
                body.Pose(sw, sw.Duration);
                float drift = body.World.Select((m, i) => (m.ExtractTranslation() - a[i]).Length).Max();
                body.Pose(sw, sw.Duration / 2);
                float mid = body.World.Select((m, i) => (m.ExtractTranslation() - a[i]).Length).Max();
                Console.WriteLine($"switch: {sw.Duration:0.000} s, {sw.Keys} keys; end vs start {drift:0.000}, middle moves up to {mid:0.000} (model units)");
                body.Pose(sw, 0);
                Vector3 e = body.World[body.Bone("Arm")].ExtractTranslation(), mz = body.World[body.Bone("muzzle")].ExtractTranslation();
                Console.WriteLine(FormattableString.Invariant($"rest: Arm {e.X:0.000} {e.Y:0.000} {e.Z:0.000}, muzzle {mz.X:0.000} {mz.Y:0.000} {mz.Z:0.000}"));
            }
            BodyArmCannon? c = BodyArmCannon.For(body);
            if (c == null) errors.Add("BodyArmCannon.For gave no cannon");
            else
            {
                int all = g.Materials.Sum(m => m.VertexCount);
                if (c.Vertices != all) errors.Add($"the cut keeps {c.Vertices} of {all} corners");
                Console.WriteLine("cannon: " + c.Describe());
            }
            if (BodyClips.For(body) == null) errors.Add("no clip map");
            int badSum = 0;
            foreach (HdGun.Material m in g.Materials)
            {
                for (int v = 0; v < m.VertexCount; v++)
                {
                    int o = v * HdGun.FloatsPerVertex;
                    if (Math.Abs(m.Vertices[o + 15] + m.Vertices[o + 16] + m.Vertices[o + 17] + m.Vertices[o + 18] - 1) > 1e-3f) badSum++;
                }
            }
            if (badSum > 0) errors.Add($"{badSum} corners' weights don't sum to 1");
            Console.WriteLine($"arm: {g.BoneCount} bones, {g.Materials.Sum(m => m.VertexCount) / 3} triangles, height {body.Height:0.000} (scale {body.Scale:0.000})");
            Console.WriteLine(errors.Count == 0 ? "trooperstandin checkarm PASS" : "trooperstandin checkarm FAIL\n  " + String.Join("\n  ", errors));
        }

        // stage 0: her paint x the lit colour; stage 1: + her glow (x its alpha), the stage GxShader recolours as a glow
        static string GxJson(bool glow = true)
        {
            static object Stage(int[] c, int[] a, int texmap, int ras) => new Dictionary<string, object>
            {
                ["c"] = c, ["cop"] = 0, ["cbias"] = 0, ["cscale"] = 0, ["cclamp"] = 1, ["cdest"] = 0,
                ["a"] = a, ["aop"] = 0, ["abias"] = 0, ["ascale"] = 0, ["aclamp"] = 1, ["adest"] = 0,
                ["texmap"] = texmap, ["texcoord"] = texmap, ["ras"] = ras, ["kc"] = 0, ["ka"] = 0,
            };
            static object Layer(string name, int i) => new Dictionary<string, object>
            {
                ["name"] = name, ["texmap"] = i, ["texcoord"] = i, ["env"] = false, ["scroll"] = new[] { 0.0, 0.0 }, ["mtx"] = new[] { 1, 0, 0, 0, 1, 0 },
            };
            var layers = new List<object> { Layer("Body", 0) };
            if (glow) layers.Add(Layer("Glow", 1));
            var stages = new List<object>
            {
                // zero, ras, tex, zero: tex x ras; alpha = tex alpha
                Stage(new[] { 15, 10, 8, 15 }, new[] { 7, 7, 7, 4 }, 0, 0),
            };
            // zero, tex, tex alpha, prev: prev + glow x its alpha
            if (glow) stages.Add(Stage(new[] { 15, 8, 9, 0 }, new[] { 7, 7, 7, 0 }, 1, 7));
            var doc = new Dictionary<string, object>
            {
                ["source"] = "Limoki's low-poly pirate (her paint and glow), on Second Hunt's own trooper stand-in skeleton",
                ["materials"] = new[]
                {
                    new Dictionary<string, object>
                    {
                        ["name"] = "body0",
                        ["konst"] = new[] { new[] { 0, 0, 0, 0 }, new[] { 0, 0, 0, 0 }, new[] { 0, 0, 0, 0 }, new[] { 0, 0, 0, 0 } },
                        ["lit"] = true,
                        ["layers"] = layers,
                        ["blend"] = false, ["blendSrc"] = 1, ["blendDst"] = 0, ["depthWrite"] = true, ["alphaTest"] = false,
                        ["cull"] = 0,   // her mesh is double-sided
                        ["stages"] = stages,
                    },
                },
            };
            return JsonSerializer.Serialize(doc, new JsonSerializerOptions { WriteIndented = true });
        }

        // ---------------- check ----------------

        static void Check(string dir, string? refGlb)
        {
            var errors = new List<string>();
            NativeBody body = NativeBody.Load(dir);
            HdGun g = body.Data;
            if (g.Anims.Count != 0) errors.Add($"body.bin carries {g.Anims.Count} clips (the moves must be built at load)");
            if (g.BoneCount != TrooperStandin.Rig.Length) errors.Add($"{g.BoneCount} bones, the rig has {TrooperStandin.Rig.Length}");
            for (int i = 0; i < Math.Min(g.BoneCount, TrooperStandin.Rig.Length); i++)
            {
                if (g.Names[i] != TrooperStandin.Rig[i].Name) errors.Add($"bone {i} {g.Names[i]} is not the rig's {TrooperStandin.Rig[i].Name}");
                if ((g.Bind[i] - TrooperStandin.Rig[i].Bind).Length > 1e-5f) errors.Add($"bone {g.Names[i]} bind differs from the rig");
            }
            if (g.BoneIndex("R_gun_LCTR") >= 0) errors.Add("a bone named R_gun_LCTR would turn on the first-person body cannon");
            int corners = 0, badSum = 0;
            foreach (HdGun.Material m in g.Materials)
            {
                for (int v = 0; v < m.VertexCount; v++, corners++)
                {
                    int o = v * HdGun.FloatsPerVertex;
                    float s = m.Vertices[o + 15] + m.Vertices[o + 16] + m.Vertices[o + 17] + m.Vertices[o + 18];
                    if (Math.Abs(s - 1) > 1e-3f) badSum++;
                }
            }
            if (badSum > 0) errors.Add($"{badSum} of {corners} corners' weights don't sum to 1");
            Console.WriteLine($"body: {g.BoneCount} bones, {g.Materials.Length} materials, {corners} corners, height {body.Height:0.000}, feet {body.Feet:0.000}, game {body.Game}");
            if (refGlb != null)
            {
                // the private reference pack, read now and never stored: its skin's joints, bind positions
                var r = Gltf.Read(refGlb);
                (string[] names, Vector3[] world) = r.SkinJoints();
                float nearest = Single.MaxValue;
                string nearestPair = "";
                for (int i = 0; i < g.BoneCount; i++)
                {
                    if (names.Contains(g.Names[i])) errors.Add($"bone {g.Names[i]} carries a Retro bone name");
                    for (int k = 0; k < names.Length; k++)
                    {
                        float d = (g.Bind[i] - world[k]).Length;
                        if (d < nearest) { nearest = d; nearestPair = $"{g.Names[i]} ~ {names[k]}"; }
                        if (d < NearCinf) errors.Add($"bone {g.Names[i]} sits {d * 100:0.0} cm from CINF {names[k]}");
                    }
                }
                Console.WriteLine($"reference: {names.Length} CINF joints; nearest of ours {nearest * 100:0.0} cm ({nearestPair}), limit {NearCinf * 100:0} cm");
            }
            BodyClips? map = BodyClips.For(body);
            if (map == null) errors.Add("BodyClips.For gave no map");
            foreach (TrooperStandin.Move mv in TrooperStandin.Moves)
            {
                HdGun.Anim? a = body.Clip(TrooperStandin.Prefix + mv.Name);
                if (a == null)
                {
                    errors.Add($"move {mv.Name} not built");
                    continue;
                }
                Console.WriteLine($"  {mv.Name,-13} {(mv.Loop ? "loop" : "once")} {a.Duration:0.000} s, {a.Keys} keys, {mv.Keys.Length} pose keys, floor {mv.Floor} cm"
                    + (body.Speeds.TryGetValue(a.Name, out float sp) ? $", speed {sp:0.0}" : ""));
            }
            Console.WriteLine(errors.Count == 0 ? "trooperstandin check PASS" : "trooperstandin check FAIL\n  " + String.Join("\n  ", errors));
        }

        // ---------------- frames ----------------

        // owner 12-25 "It looks like the animation is him firing shots over and over while he's holding the charge"
        static void Charge(string dir, string? sheet, bool old)
        {
            System.Diagnostics.Trace.Listeners.Clear(); // (as HyperBeamTest)
            if (!ToolPaths.UseDesktopExtraction()) return;
            NativeBody body = NativeBody.Load(dir);
            BodyClips map = BodyClips.For(body) ?? throw new InvalidOperationException("no clip map");
            string shot = map.TorsoFor(MphRead.Entities.PlayerAnimation.ChargeShoot, out (string Clip, bool Loop) fire) ? fire.Clip : "";
            if (old)
            {
                map.TorsoStill.Clear();
                map.TorsoEnd.Clear();
                map.SetTorso(MphRead.Entities.PlayerAnimation.ChargeShoot, shot, true);
            }
            var set = new MatchSettings { Mode = GameMode.Battle, Arena = MatchArenas.Find("Combat Hall")!.Name };
            set.Players.Add(new MatchPlayer { Hunter = Hunter.Weavel, Nickname = "Player1" });
            set.Players.Add(new MatchPlayer { Hunter = Hunter.Kanden, Bot = true, BotLevel = 0 });
            using CampaignHost host = CampaignHost.StartMatch(set);
            var me = MphRead.Entities.PlayerEntity.Players[0];
            var anim = new NativeBodyAnimator(body, map);
            int tip = body.Bone("R_gun_LCTR") is int b and >= 0 ? b : body.Bone("muzzle"), root = body.Bone(map.TorsoRoot);
            var tiles = new List<(string, SixLabors.ImageSharp.PixelFormats.Rgba32[])>();
            // the muzzle seen from the hips' own frame, so the legs' idle sway isn't counted
            Vector3 Step(bool shoot)
            {
                me.Health = 99;
                MphRead.Entities.PlayerEntity.Players[1].Health = 0;
                host.Step(new CampaignInput { Buttons = shoot ? CampaignButtons.Shoot : CampaignButtons.None });
                anim.Step(me, me.Position, 1 / 60f);
                anim.Pose();
                return body.World[tip].ExtractTranslation() - body.World[root].ExtractTranslation();
            }
            for (int f = 0; f < 900; f++) Step(false);
            // the fire animation's frames after a fire: how long it's shown, and how long the gun still kicks
            (int Shown, int Kicking) After(int frames)
            {
                int shown = 0, kicking = 0;
                Vector3 was = body.World[tip].ExtractTranslation() - body.World[root].ExtractTranslation();
                for (int f = 1; f <= frames; f++)
                {
                    Vector3 at = Step(false);
                    if (anim.PlayingTorso == shot && (MphRead.Entities.PlayerAnimation)me.BipedModel2.AnimInfo.Index[0]
                        is MphRead.Entities.PlayerAnimation.Shoot or MphRead.Entities.PlayerAnimation.ChargeShoot)
                    {
                        shown = f;
                        if (f < 32 && (at - was).Length > body.Height * 0.0005f) kicking = f; // (after that a tap's gun is on its way down)
                    }
                    was = at;
                }
                return (shown, kicking);
            }
            Step(true);
            (int Shown, int Kicking) tap = After(120);
            var clips = new List<string>();
            float path = 0;
            Vector3 last = default, lo = new(1e9f), hi = new(-1e9f);
            for (int f = 0; f < 240; f++)
            {
                Vector3 at = Step(true);
                if (clips.Count == 0 || clips[^1] != anim.PlayingTorso) clips.Add(anim.PlayingTorso);
                if (f > 60)
                {
                    path += (at - last).Length;
                    lo = Vector3.ComponentMin(lo, at);
                    hi = Vector3.ComponentMax(hi, at);
                }
                last = at;
                if (sheet != null && f >= 120 && f < 120 + 6 * 3 && f % 3 == 0) tiles.Add(($"held {f}", BodyTest.Splat(body, front: false)));
            }
            int charge = me.EquipInfo.ChargeLevel;
            {
                Vector3 at = Step(false);
                if (clips[^1] != anim.PlayingTorso) clips.Add(anim.PlayingTorso);
            }
            (int Shown, int Kicking) release = After(150);
            clips.Add(anim.PlayingTorso);
            float reach = (hi - lo).Length / body.Height * 100, rate = path / body.Height * 100 / 3;
            Console.WriteLine(FormattableString.Invariant($"charge {Path.GetFileName(dir)}{(old ? " (old)" : "")}: level {charge}; muzzle moved over a {reach:0.0}% of his height box, {rate:0}% of his height a second; upper body {string.Join(" > ", clips.Select(c => c.Length == 0 ? "legs" : c))}; fire animation: a tap's shown {tap.Shown} frames and kicks for {tap.Kicking}, the release's shown {release.Shown + 1} and kicks for {release.Kicking + 1}"));
            if (sheet != null) BodyTest.SaveSheet(tiles, sheet);
            bool ok = charge >= 60 && Math.Abs(release.Shown + 1 - tap.Shown) <= 9 && // (its fade out counts)
                clips.Count >= 4 && reach < 2 && release.Kicking is > 5 and <= 24; // (one 0.3 s kick)
            Console.WriteLine(ok ? "PASS trooper charge" : "FAIL trooper charge");
        }

        // owner 12-25 "the firing animation for other beams is just a looping animation and doesnt match the rate of fire"
        static void Rate(string dir, bool old, bool trace)
        {
            System.Diagnostics.Trace.Listeners.Clear();
            if (!ToolPaths.UseDesktopExtraction()) return;
            NativeBody body = NativeBody.Load(dir);
            BodyClips map = BodyClips.For(body) ?? throw new InvalidOperationException("no clip map");
            if (old)
            {
                map.ShotKicks = false;
                map.TorsoFor(MphRead.Entities.PlayerAnimation.Shoot, out (string Clip, bool Loop) fire);
                map.SetTorso(MphRead.Entities.PlayerAnimation.Shoot, fire.Clip, true);
            }
            var set = new MatchSettings { Mode = GameMode.Battle, Arena = MatchArenas.Find("Combat Hall")!.Name };
            set.Players.Add(new MatchPlayer { Hunter = Hunter.Weavel, Nickname = "Player1" });
            set.Players.Add(new MatchPlayer { Hunter = Hunter.Kanden, Bot = true, BotLevel = 0 });
            using CampaignHost host = CampaignHost.StartMatch(set);
            var me = MphRead.Entities.PlayerEntity.Players[0];
            var anim = new NativeBodyAnimator(body, map);
            int tip = body.Bone("R_gun_LCTR") is int b and >= 0 ? b : body.Bone("muzzle"), root = body.Bone(map.TorsoRoot);
            Vector3 Step(bool shoot)
            {
                me.Health = 99;
                if (me.EquipInfo.Weapon.AmmoCost > 0) me.EquipInfo.Ammo = 400;
                MphRead.Entities.PlayerEntity.Players[1].Health = 0;
                host.Step(new CampaignInput { Buttons = shoot ? CampaignButtons.Shoot : CampaignButtons.None });
                anim.Step(me, me.Position, 1 / 60f);
                anim.Pose();
                return (body.World[tip].ExtractTranslation() - body.World[root].ExtractTranslation()) / body.Height * 100;
            }
            for (int f = 0; f < 900; f++) Step(false);
            var equip = typeof(MphRead.Entities.PlayerEntity).GetMethod("TryEquipWeapon", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!;
            // one shot's kick: the gun's start and how far it goes
            Vector3 rest = GunAt(body, map, tip, root, 0);
            float peak = Enumerable.Range(1, 17).Max(k => (GunAt(body, map, tip, root, k / 60f) - rest).Length);
            bool ok = true;
            foreach (ItemType? item in new ItemType?[] { null, ItemType.MissileSmall, ItemType.VoltDriver, ItemType.Battlehammer, ItemType.Imperialist,
                ItemType.Judicator, ItemType.Magmaul, ItemType.ShockCoil, ItemType.OmegaCannon, ItemType.PirateBlaster, ItemType.HyperBeam })
            {
                BeamType want = item == null ? BeamType.PowerBeam : item == ItemType.MissileSmall ? BeamType.Missile : Enum.Parse<BeamType>(item.ToString()!);
                foreach (bool tap in new[] { false, true })
                {
                    if (item is ItemType it && it != ItemType.MissileSmall) me.HostPickUpWeapon(it);
                    for (int f = 0; f < 60; f++) Step(false);
                    if (me.CurrentWeapon != want) equip.Invoke(me, new object[] { want, true, true, true }); // (a pickup only switches up)
                    for (int f = 0; f < 150; f++) Step(false);
                    if (!tap && me.EquipInfo.Weapon.Flags.TestFlag(WeaponFlags.CanCharge)) continue; // (held = a charge: the charge check's)
                    int gap = me.EquipInfo.Weapon.ShotCooldown * 2, every = Math.Max(gap + 2, 4);
                    bool steady = gap < BodyClips.SteadyShots;
                    // every shot: the gun's furthest from its start until the next one; stray: frames it still moves 0.3 s after one
                    int fired = GameState.ShotsFired[0], bolts = 0, stray = 0;
                    var shots = new List<(int Frame, float Far)>();
                    for (int f = 0; f < 340; f++)
                    {
                        Vector3 at = Step(f < 300 && (!tap || f % every < 2));
                        if (GameState.ShotsFired[0] != fired || me.HostBurstShots > bolts && bolts > 0) shots.Add((f, 0));
                        fired = GameState.ShotsFired[0];
                        bolts = me.HostBurstShots;
                        if (shots.Count == 0 || (MphRead.Entities.PlayerAnimation)me.BipedModel2.AnimInfo.Index[0] != MphRead.Entities.PlayerAnimation.Shoot) continue;
                        float d = (at - rest).Length / peak;
                        int since = f - shots[^1].Frame;
                        if (trace) Console.Write(FormattableString.Invariant($"{f}:{since}/{d:0.00} "));
                        if (since < 32) shots[^1] = (shots[^1].Frame, Math.Max(shots[^1].Far, d));
                        if (since is > 19 and < 32 && d > 0.15f) stray++;
                    }
                    if (trace) Console.WriteLine();
                    int kicks = shots.Skip(1).Count(s => s.Far > 0.5f && (!steady || s.Frame > 10)); // (the first is raised from his side)
                    bool good = shots.Count > 0 && stray == 0 && (want == BeamType.OmegaCannon || kicks == (steady ? 0 : shots.Count - 1)); // (the Omega Cannon is gone after its one shot)
                    ok &= good;
                    Console.WriteLine(FormattableString.Invariant($"rate {want,-13} {(tap ? "tapped" : "held  ")} cooldown {gap,3} frames: {shots.Count - 1,3} more shots, {kicks,3} of them kick, {stray,3} frames of kicking with no shot{(steady ? " (a steady stream)" : "")} {(good ? "ok" : "WRONG")}{(me.CurrentWeapon == want ? "" : $" now holds {me.CurrentWeapon}")}"));
                }
            }
            Console.WriteLine((ok ? "PASS" : "FAIL") + $" trooper fire rate {Path.GetFileName(dir)}{(old ? " (old)" : "")}");
        }

        // where the shot clip has the gun at t seconds, from the hips, in % of his height
        static Vector3 GunAt(NativeBody body, BodyClips map, int tip, int root, float t)
        {
            map.TorsoFor(MphRead.Entities.PlayerAnimation.Shoot, out (string Clip, bool Loop) fire);
            body.Pose(body.Clip(fire.Clip)!, t);
            return (body.World[tip].ExtractTranslation() - body.World[root].ExtractTranslation()) / body.Height * 100;
        }

        static void Frames(string dir, string move, float[] times)
        {
            NativeBody body = NativeBody.Load(dir);
            _ = BodyClips.For(body);
            HdGun.Anim a = body.Clip(TrooperStandin.Prefix + move) ?? throw new ArgumentException($"no move {move}");
            foreach (float t in times)
            {
                body.Pose(a, t);
                var sb = new StringBuilder($"{move} {t:0.000}");
                for (int i = 0; i < body.Data.BoneCount; i++)
                {
                    Vector3 p = body.World[i].ExtractTranslation();
                    sb.Append(CultureInfo.InvariantCulture, $" {body.Data.Names[i]}={p.X:0.0000},{p.Y:0.0000},{p.Z:0.0000}");
                }
                Console.WriteLine(sb.ToString());
            }
        }

        // ---------------- the little glTF binary these need ----------------

        sealed class Gltf : IDisposable
        {
            readonly JsonDocument _doc;
            readonly byte[] _b;
            readonly int _bin;
            public JsonElement Root => _doc.RootElement;

            Gltf(byte[] b)
            {
                _b = b;
                int jsonLen = BitConverter.ToInt32(b, 12);
                _doc = JsonDocument.Parse(Encoding.UTF8.GetString(b, 20, jsonLen));
                _bin = 20 + jsonLen + 8;
            }

            public static Gltf Read(string path) => new(File.ReadAllBytes(path));

            public void Dispose() => _doc.Dispose();

            (int Off, int Count, int Comps, int Type, int Stride, bool Norm) Acc(int i)
            {
                JsonElement x = Root.GetProperty("accessors")[i];
                JsonElement v = Root.GetProperty("bufferViews")[x.GetProperty("bufferView").GetInt32()];
                int comps = x.GetProperty("type").GetString() switch { "SCALAR" => 1, "VEC2" => 2, "VEC3" => 3, "VEC4" => 4, "MAT4" => 16, _ => throw new InvalidDataException("accessor type") };
                int type = x.GetProperty("componentType").GetInt32();
                int size = type switch { 5126 or 5125 => 4, 5123 or 5122 => 2, _ => 1 };
                int off = _bin + (v.TryGetProperty("byteOffset", out JsonElement vo) ? vo.GetInt32() : 0) + (x.TryGetProperty("byteOffset", out JsonElement xo) ? xo.GetInt32() : 0);
                int stride = v.TryGetProperty("byteStride", out JsonElement st) ? st.GetInt32() : comps * size;
                bool norm = x.TryGetProperty("normalized", out JsonElement nz) && nz.GetBoolean();
                return (off, x.GetProperty("count").GetInt32(), comps, type, stride, norm);
            }

            double Comp(int at, int type) => type switch
            {
                5126 => BitConverter.ToSingle(_b, at), 5125 => BitConverter.ToUInt32(_b, at), 5123 => BitConverter.ToUInt16(_b, at),
                5122 => BitConverter.ToInt16(_b, at), 5121 => _b[at], 5120 => (sbyte)_b[at], _ => throw new InvalidDataException($"component {type}"),
            };

            static double Max(int type) => type switch { 5123 => 65535, 5122 => 32767, 5121 => 255, 5120 => 127, _ => 1 };

            public float[] Floats(int i)
            {
                var a = Acc(i);
                int size = a.Type switch { 5126 or 5125 => 4, 5123 or 5122 => 2, _ => 1 };
                var o = new float[a.Count * a.Comps];
                for (int k = 0; k < a.Count; k++)
                {
                    for (int c = 0; c < a.Comps; c++)
                    {
                        double v = Comp(a.Off + k * a.Stride + c * size, a.Type);
                        o[k * a.Comps + c] = (float)(a.Norm ? v / Max(a.Type) : v);
                    }
                }
                return o;
            }

            public int[] Ints(int i) => Floats(i).Select(f => (int)f).ToArray();

            public byte[] Image(int i)
            {
                JsonElement v = Root.GetProperty("bufferViews")[Root.GetProperty("images")[i].GetProperty("bufferView").GetInt32()];
                int off = _bin + (v.TryGetProperty("byteOffset", out JsonElement vo) ? vo.GetInt32() : 0);
                return _b.AsSpan(off, v.GetProperty("byteLength").GetInt32()).ToArray();
            }

            // the first skin's joints: names and bind world positions (nodes' TRS down the tree)
            public (string[] Names, Vector3[] World) SkinJoints()
            {
                JsonElement nodes = Root.GetProperty("nodes");
                int n = nodes.GetArrayLength();
                var parent = Enumerable.Repeat(-1, n).ToArray();
                for (int i = 0; i < n; i++)
                {
                    if (nodes[i].TryGetProperty("children", out JsonElement ch)) foreach (JsonElement c in ch.EnumerateArray()) parent[c.GetInt32()] = i;
                }
                var world = new Matrix4?[n];
                Matrix4 W(int i)
                {
                    if (world[i] is Matrix4 done) return done;
                    JsonElement e = nodes[i];
                    float F(JsonElement a, int k) => a[k].GetSingle();
                    Vector3 t = e.TryGetProperty("translation", out JsonElement te) ? new Vector3(F(te, 0), F(te, 1), F(te, 2)) : Vector3.Zero;
                    Quaternion q = e.TryGetProperty("rotation", out JsonElement re) ? new Quaternion(F(re, 0), F(re, 1), F(re, 2), F(re, 3)) : Quaternion.Identity;
                    Vector3 s = e.TryGetProperty("scale", out JsonElement se) ? new Vector3(F(se, 0), F(se, 1), F(se, 2)) : Vector3.One;
                    Matrix4 l = Matrix4.CreateScale(s) * Matrix4.CreateFromQuaternion(q) * Matrix4.CreateTranslation(t);
                    Matrix4 m = parent[i] >= 0 ? l * W(parent[i]) : l;
                    world[i] = m;
                    return m;
                }
                int[] joints = Root.GetProperty("skins")[0].GetProperty("joints").EnumerateArray().Select(e => e.GetInt32()).ToArray();
                return (joints.Select(j => nodes[j].TryGetProperty("name", out JsonElement nm) ? nm.GetString() ?? "" : "").ToArray(),
                    joints.Select(j => W(j).ExtractTranslation()).ToArray());
            }
        }
    }
}
