using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MphRecomp.Arenas;
using MphRecomp.Campaign;
using MphRecomp.Assets;
using MphRecomp.Multiplayer;
using MphRecomp.Render;
using OpenTK.Graphics.OpenGL4;
using OpenTK.Mathematics;
using OpenTK.Windowing.Common;
using OpenTK.Windowing.Desktop;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace MphRead
{
    // -seattintspec <data>/bodies [name part]: every HD Brawl body (SSBB*: hunters, alt forms, Weavel's turret, Kanden's bomb),
    // Trooper, Dark Samus, Prime 4 Sylux (and Lockjaw), the Prime drone and the shipped stand-in trooper in each team and copy colour, each material drawn in its bind pose by the interpreter (GunPrograms.SuitInterpFrag) and by its own
    // coloured program (GunPrograms.SeatTintFrag: CampaignRetroBody's, 2026-12-25), offscreen: the pictures must be the same
    // A Prime 4 Sylux gun folder (gun.bin) in <data>/bodies is checked as CampaignGun draws it: the weapon's colour on its lights.
    internal static class SeatTintSpec
    {
        const int W = 400, H = 400;

        public static int Run(string[] args)
        {
            var nws = new NativeWindowSettings { ClientSize = new Vector2i(64, 64), StartVisible = false, StartFocused = false, APIVersion = new Version(4, 3), Profile = ContextProfile.Core, Title = "seattintspec" };
            using var win = new NativeWindow(nws);
            win.MakeCurrent();
            int fbo = GL.GenFramebuffer(); GL.BindFramebuffer(FramebufferTarget.Framebuffer, fbo);
            int col = GL.GenRenderbuffer(); GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, col);
            GL.RenderbufferStorage(RenderbufferTarget.Renderbuffer, RenderbufferStorage.Rgba8, W, H);
            GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.ColorAttachment0, RenderbufferTarget.Renderbuffer, col);
            int dep = GL.GenRenderbuffer(); GL.BindRenderbuffer(RenderbufferTarget.Renderbuffer, dep);
            GL.RenderbufferStorage(RenderbufferTarget.Renderbuffer, RenderbufferStorage.DepthComponent24, W, H);
            GL.FramebufferRenderbuffer(FramebufferTarget.Framebuffer, FramebufferAttachment.DepthAttachment, RenderbufferTarget.Renderbuffer, dep);
            int interp = HdLook.Link(GunPrograms.Vert, GunPrograms.SuitInterpFrag), gunInterp = HdLook.Link(GunPrograms.Vert, GxShader.Frag);
            var progs = new Dictionary<string, int>();
            int fails = 0, bodies = 0;
            string? standin = TrooperStandin.Folder(Path.Combine(Path.GetTempPath(), "seattintspec"));
            var dirs = Directory.GetDirectories(args[1]).OrderBy(d => d).ToList();
            if (standin != null) dirs.Add(standin);
            string only = args.Length > 2 ? args[2] : "";
            foreach (string dir in dirs)
            {
                string id = Path.GetFileName(dir);
                string? skin = new[] { "Kanden", "Noxus", "Trace", "Weavel", "Spire", "Sylux" }.FirstOrDefault(h => id.StartsWith("SSBB" + h));
                bool gun = File.Exists(Path.Combine(dir, "gun.bin"));
                ArenaGxSpec.SeatLook look = gun ? ArenaGxSpec.SeatLook.Hunter : GunPrograms.SeatLookOf(id, dir == standin);
                if (look == ArenaGxSpec.SeatLook.None || id.StartsWith("SSBB") && skin == null || !gun && !File.Exists(Path.Combine(dir, "body.bin"))) continue;
                if (!id.Contains(only, StringComparison.OrdinalIgnoreCase)) continue;
                bodies++;
                HdGun data = HdGun.Load(Path.Combine(dir, gun ? "gun.bin" : "body.bin"));
                List<GxMaterial> mats = gun ? GxJson.Read(Path.Combine(dir, "gun.gx.json")) : Materials(dir, data.Materials.Length);
                var verts = new List<float>();
                var parts = new List<(int Start, int Count, GxShader.Params P, int Own, int Warm, float Glow, int Plain)>();
                for (int m = 0; m < mats.Count; m++)
                {
                    GxShader.Params p = GxShader.Pack(mats[m]);
                    // (CampaignRetroBody's lists: Overcharged Dark Samus's skin and phazon, the rest as imported: -1)
                    bool Has(params string[] names) => p.Units.Any(u => u != null && names.Contains(u.Name));
                    int warm = look == ArenaGxSpec.SeatLook.Drone ? 4 : id != "MP2DarkSamusFinal" ? 0
                        : Has("6294e431", "50c52d95") ? 3 : Has("0aa4aed0", "76c58b0b") ? 1 : -1;
                    string? src = gun ? GunPrograms.SeatFrag(data, m, p) : warm == -1 ? GunPrograms.SuitFrag(p)
                        : GunPrograms.SeatTintFrag(p, warm == 3 ? ArenaGxSpec.SeatLook.WarmPhazon : warm == 1 ? ArenaGxSpec.SeatLook.WarmSkin : look);
                    int own = 0;
                    if (src != null && !progs.TryGetValue(src, out own)) progs[src] = own = HdLook.Link(GunPrograms.Vert, src);
                    string? plainSrc = gun ? GunPrograms.Frag(data, m, p) : GunPrograms.SuitFrag(p);
                    int plainProg = 0;
                    if (plainSrc != null && !progs.TryGetValue(plainSrc, out plainProg)) progs[plainSrc] = plainProg = HdLook.Link(GunPrograms.Vert, plainSrc);
                    if (own == 0) { Console.WriteLine($"  {id} {mats[m].Name}: stays on the interpreter"); fails++; }
                    parts.Add((verts.Count / HdGun.FloatsPerVertex, data.Materials[m].VertexCount, p, own, warm, gun ? GunPrograms.TintMode(data, m, p) : 0, plainProg));
                    verts.AddRange(data.Materials[m].Vertices);
                }
                float[] v = verts.ToArray();
                Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
                for (int i = 0; i < v.Length; i += HdGun.FloatsPerVertex)
                {
                    v[i + 7] = 1 - v[i + 7];
                    var q = new Vector3(v[i], v[i + 1], v[i + 2]);
                    lo = Vector3.ComponentMin(lo, q); hi = Vector3.ComponentMax(hi, q);
                }
                int vao = GL.GenVertexArray(); GL.BindVertexArray(vao);
                int vbo = GL.GenBuffer(); GL.BindBuffer(BufferTarget.ArrayBuffer, vbo);
                GL.BufferData(BufferTarget.ArrayBuffer, v.Length * 4, v, BufferUsageHint.StaticDraw);
                int[] size = { 3, 3, 2, 3 }, off = { 0, 3, 6, 8 };
                for (int a = 0; a < 4; a++)
                {
                    GL.EnableVertexAttribArray(a);
                    GL.VertexAttribPointer(a, size[a], VertexAttribPointerType.Float, false, HdGun.FloatsPerVertex * 4, off[a] * 4);
                }
                var tex = new Dictionary<string, int>();
                int Tex(string? name)
                {
                    name ??= "";
                    if (tex.TryGetValue(name, out int t)) return t;
                    string f = Path.Combine(dir, name + ".png");
                    if (name == "" || !File.Exists(f)) return tex[name] = HdLook.MakeTex(new byte[] { 255, 255, 255, 255 }, 1, 1);
                    using var img = Image.Load<Rgba32>(f);
                    var px = new byte[img.Width * img.Height * 4]; img.CopyPixelDataTo(px);
                    return tex[name] = HdLook.MakeTex(px, img.Width, img.Height);
                }
                Vector3 c = (lo + hi) / 2;
                float r = (hi - lo).Length / 2;
                int worst = 0, off2 = 0, drawn = 0, pics = 0, plainDiff = 0, cWorst = 0, cOff = 0;
                byte[]? plain = null;
                foreach (LookAlikes.Variant var in Enum.GetValues<LookAlikes.Variant>())
                {
                    // (as MatchSkins.SeatTint / SeatTint2)
                    bool dark = look == ArenaGxSpec.SeatLook.DarkSamus, sylux = id.StartsWith("MP4Sylux");
                    var tint = skin != null ? BrawlHunterColours.Tint("SSBB" + skin, var) : sylux ? BeyondSyluxColours.Tint(var) : LookAlikes.BodyTint(dark, var);
                    if (tint is not { } t1) continue;
                    var bl = sylux ? BeyondSyluxColours.Light(var) : LookAlikes.BodyLight(dark, var);
                    (float R, float G, float B, float W) t2 = skin != null ? BrawlHunterColours.Lights("SSBB" + skin, var)
                        : (bl.Item1, bl.Item2, bl.Item3, sylux ? BeyondSyluxColours.LightHue(var) : dark ? 0f : -1f);
                    if (!GunPrograms.SeatTintFits(look, t1.W, t2.W)) { Console.WriteLine($"  FAIL {id} {var}: tint {t1.W}, lights {t2.W} is not for its programs"); fails++; continue; }
                    foreach (float yaw in new[] { 0.4f, 3.5f })
                    {
                        Matrix4 view = Matrix4.LookAt(c + new Vector3(MathF.Sin(yaw), 0.25f, MathF.Cos(yaw)) * r * 2.2f, c, Vector3.UnitY);
                        Matrix4 mvp = view * Matrix4.CreatePerspectiveFieldOfView(1f, 1f, r * 0.05f, r * 10f);
                        byte[] a = Render(false, false), b = Render(true, false), ca = Render(false, true), cb = Render(true, true);
                        pics++;
                        if (yaw < 1f) { if (plain != null && !a.AsSpan().SequenceEqual(plain)) plainDiff++; plain = a; }
                        for (int i = 0; i < a.Length; i += 4)
                        {
                            if (a[i] != 40 || a[i + 1] != 60 || a[i + 2] != 80) drawn++;
                            int d = Math.Max(Math.Abs(a[i] - b[i]), Math.Max(Math.Abs(a[i + 1] - b[i + 1]), Math.Abs(a[i + 2] - b[i + 2])));
                            worst = Math.Max(worst, d);
                            int pd = Math.Max(Math.Abs(ca[i] - cb[i]), Math.Max(Math.Abs(ca[i + 1] - cb[i + 1]), Math.Abs(ca[i + 2] - cb[i + 2])));
                            if (d > 2) off2++;
                            d = pd;
                            cWorst = Math.Max(cWorst, d);
                            if (d > 2) cOff++;
                        }

                        byte[] Render(bool own, bool noTint)
                        {
                            GL.Viewport(0, 0, W, H);
                            GL.DepthMask(true);
                            GL.ClearColor(40 / 255f, 60 / 255f, 80 / 255f, 1);
                            GL.Clear(ClearBufferMask.ColorBufferBit | ClearBufferMask.DepthBufferBit);
                            GL.Enable(EnableCap.DepthTest);
                            GL.DepthFunc(DepthFunction.Lequal);
                            GL.Disable(EnableCap.CullFace);
                            foreach (var part in parts.OrderBy(x => x.P.Blend))
                            {
                                int prog = own ? noTint ? part.Plain : part.Own : gun ? gunInterp : interp;
                                GL.UseProgram(prog);
                                int U(string n) => GL.GetUniformLocation(prog, n);
                                Matrix4 m1 = mvp, id4 = Matrix4.Identity;
                                var vr = new Matrix3(view);
                                GL.UniformMatrix4(U("uMvp"), false, ref m1);
                                GL.UniformMatrix3(U("uViewRot"), false, ref vr);
                                GL.UniformMatrix4(U("uModel"), false, ref id4);
                                GL.Uniform1(U("uSkin"), 0);
                                GL.Uniform3(U("uSceneAmb"), 102f / 255, 100f / 255, 100f / 255);
                                GL.Uniform1(U("uNumLights"), 1);
                                Vector3 ld = new Vector3(-50, 50, 90).Normalized();
                                GL.Uniform3(U("uLightDir"), 4, new[] { ld.X, ld.Y, ld.Z, 0, 0, 0, 0, 0, 0, 0, 0, 0 });
                                GL.Uniform3(U("uLightCol"), 4, new[] { 0.4f, 0.4f, 0.4f, 0, 0, 0, 0, 0, 0, 0, 0, 0 });
                                GL.Uniform3(U("uLightSpecCol"), 4, new[] { 1f, 1f, 1f, 0, 0, 0, 0, 0, 0, 0, 0, 0 });
                                GL.Uniform3(U("uLightSpecK"), 4, new[] { 64f, 0f, -63f, 1, 0, 0, 1, 0, 0, 1, 0, 0 });
                                GL.Uniform1(U("uExposure"), 1f);
                                for (int t = 0; t < 8; t++) GL.Uniform1(U("uTex" + t), t);
                                HdLook.Upload(prog, part.P);
                                GL.Uniform1(U("uFade"), 1f);
                                GL.Uniform1(U("uTintUnit"), gun ? data.GlowUnit : -1);
                                if (gun) GL.Uniform4(U("uGlowTint"), yaw < 1f ? 1f : 0f, yaw < 1f ? 0.74f : 0.52f, yaw < 1f ? 0f : 1f, noTint ? 0f : part.Glow);
                                GL.Uniform1(U("uCls7"), 15);
                                GL.Uniform1(U("uTintWarm"), noTint ? 0 : Math.Max(part.Warm, 0));
                                if (noTint && gun) GL.Uniform4(U("uTint"), yaw < 1f ? 1f : 0f, yaw < 1f ? 0.74f : 0.52f, yaw < 1f ? 0f : 1f, part.Glow);
                                else if (noTint || part.Warm == -1) GL.Uniform4(U("uTint"), 0f, 0f, 0f, 0f);
                                else GL.Uniform4(U("uTint"), t1.R, t1.G, t1.B, t1.W);
                                GL.Uniform4(U("uTint2"), t2.R, t2.G, t2.B, t2.W);
                                for (int u = 0; u < 8; u++)
                                {
                                    GL.ActiveTexture(TextureUnit.Texture0 + u);
                                    GL.BindTexture(TextureTarget.Texture2D, Tex(part.P.Units[u]?.Name));
                                    if (part.P.Units[u] is GxLayer L) HdLook.Sampler(L);
                                }
                                if (part.P.Blend) { GL.Enable(EnableCap.Blend); GL.BlendFunc(HdLook.SrcFactor(part.P.BlendSrc), HdLook.DstFactor(part.P.BlendDst)); }
                                else GL.Disable(EnableCap.Blend);
                                GL.DepthMask(!part.P.Blend);
                                GL.DrawArrays(PrimitiveType.Triangles, part.Start, part.Count);
                            }
                            var px = new byte[W * H * 4];
                            GL.ReadPixels(0, 0, W, H, PixelFormat.Rgba, PixelType.UnsignedByte, px);
                            return px;
                        }
                    }
                }
                // (Prime 4's normal maps: the plain programs, in use since 2026-10, already round a few pixels a level or two off the
                // interpreter, and the seat's colour scales that up; without a normal map any difference is a failure)
                bool nmap = parts.Any(x => x.P.NmapUnit >= 0);
                bool ok = (off2 == 0 || nmap && off2 < drawn / 1000 && worst < 24 && cOff > 0) && drawn > 1000 && plainDiff > 0;
                if (!ok) fails++;
                Console.WriteLine($"  {(ok ? "PASS" : "FAIL")} {id}: {parts.Count} materials{(gun ? $" (glow {string.Join("/", parts.Select(x => x.Glow))})" : "")}, {pics} pictures, {drawn} drawn pixels, {off2} differ by more than 2 (most {worst}; in plain colours {cOff}, most {cWorst}); {plainDiff} colours differ from the one before");
            }
            Console.WriteLine(fails == 0 && bodies > 0 ? $"PASS: the coloured programs draw what the interpreter draws ({bodies} bodies)" : $"FAIL ({fails}; {bodies} bodies)");
            return fails == 0 && bodies > 0 ? 0 : 1;
        }

        // CampaignRetroBody.Materials
        static List<GxMaterial> Materials(string dir, int count)
        {
            if (!File.Exists(Path.Combine(dir, "body.brres"))) return GxJson.Read(Path.Combine(dir, "body.gx.json"));
            var files = new Dictionary<string, List<GxMaterial>>(StringComparer.OrdinalIgnoreCase);
            var res = new GxMaterial[count];
            foreach (string line in File.ReadAllLines(Path.Combine(dir, "body.cfg")))
            {
                string[] t = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (t.Length < 3 || t[0] != "material" || !int.TryParse(t[1], out int i) || i < 0 || i >= count) continue;
                string file = Path.Combine(dir, t.Length >= 4 ? t[3] : "body.brres");
                if (!files.TryGetValue(file, out List<GxMaterial>? mats)) files[file] = mats = Mdl0Gx.Read(file);
                res[i] = Mdl0Gx.Find(file, mats, t[2]) ?? throw new InvalidDataException($"{file} has no material {t[2]}");
            }
            return new List<GxMaterial>(res);
        }
    }
}
