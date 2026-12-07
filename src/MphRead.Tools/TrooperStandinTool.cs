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
    //                                               every corner's weights summing to 1; with ref= (the owner's PRIVATE
    //                                               Prime 1 reference pack, read at run time, never stored) no joint within
    //                                               2 cm of a Retro CINF joint and no Retro bone name; then builds every
    //                                               move and prints its length, keys and floor
    //   -trooperstandin frames <dir> <move> <t...>  every joint's model position at those times (to hold against the
    //                                               scratch Python build the moves were judged on)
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

        // stage 0: her paint x the lit colour; stage 1: + her glow (x its alpha), the stage GxShader recolours as a glow
        static string GxJson()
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
                        ["layers"] = new[] { Layer("Body", 0), Layer("Glow", 1) },
                        ["blend"] = false, ["blendSrc"] = 1, ["blendDst"] = 0, ["depthWrite"] = true, ["alphaTest"] = false,
                        ["cull"] = 0,   // her mesh is double-sided
                        ["stages"] = new[]
                        {
                            // zero, ras, tex, zero: tex x ras; alpha = tex alpha
                            Stage(new[] { 15, 10, 8, 15 }, new[] { 7, 7, 7, 4 }, 0, 0),
                            // zero, tex, tex alpha, prev: prev + glow x its alpha
                            Stage(new[] { 15, 8, 9, 0 }, new[] { 7, 7, 7, 0 }, 1, 7),
                        },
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
