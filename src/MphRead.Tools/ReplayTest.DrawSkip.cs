using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MphRead.Entities;
using MphRecomp.Campaign;
using MphRecomp.Replay;
using OpenTK.Mathematics;

namespace MphRead
{
    // -drawskiptest [only=<golden>] [steps=N] [file=<replay>]: is a step's draw list a pure function of the match as it
    // stands? (12-11 sim cost thread.) The app builds a draw list in every step, but a frame that runs N steps shows only
    // the last one's; a slow phone (AB's Redmi 15, ~30 fps = 2 steps a frame) throws half of them away. Plays each golden
    // replay drawn twice: every step built, then with the draw list built only on every Nth step (HostSkipDrawList, as the
    // app would skip a frame's earlier steps), and compares the built steps' draw lists (every RenderItem field, matrix
    // stack and points) and recorded HUD. Same everywhere = skipping the unseen steps changes no picture. The match itself
    // must stay exact too (the replay's own check).
    internal static partial class ReplayTest
    {
        private static Action<CampaignHost>? _afterStep;
        private static Func<int, bool>? _skipWhen;
        private static bool _sigDetail;
        // skipped steps keep the looks the next picture carries (Scene.HostSkipDrawLooks, as the app); "seek" = a replay
        // seek's plain skip
        private static bool _skipLooks = true;

        public static void DrawSkipTest(string[] args)
        {
            _skipLooks = !args.Contains("seek");
            string? only = args.FirstOrDefault(a => a.StartsWith("only="))?[5..];
            string? fileArg = args.FirstOrDefault(a => a.StartsWith("file="))?[5..];
            _sigDetail = args.Contains("detail");
            int every = args.FirstOrDefault(a => a.StartsWith("steps=")) is string st ? Int32.Parse(st[6..]) : 2;
            if (!Setup())
            {
                return;
            }
            var files = new List<(string Name, string Path)>();
            if (fileArg != null)
            {
                files.Add((System.IO.Path.GetFileNameWithoutExtension(fileArg), fileArg));
            }
            else
            {
                foreach ((string name, _) in Goldens.Where(g => only == null || g.Name == only))
                {
                    files.Add((name, System.IO.Path.Combine(GoldenDir(), name + ReplayLibrary.Extension)));
                }
            }
            int bad = 0;
            foreach ((string name, string path) in files)
            {
                ReplayFile file = ReplayFile.Load(path);
                var full = new Dictionary<int, (ulong Hash, string Sig)>();
                var skip = new Dictionary<int, (ulong Hash, string Sig)>();
                var aFlags = new Dictionary<int, ulong>();
                var bFlags = new Dictionary<int, ulong>();
                Run a = PlayHashed(file, full, null, aFlags);
                Run b = PlayHashed(file, skip, step => step % every != every - 1, bFlags);
                int compared = 0, differ = 0, first = -1;
                foreach ((int step, (ulong hash, string sig)) in skip)
                {
                    if (!full.TryGetValue(step, out var f)) continue;
                    compared++;
                    if (f.Hash != hash)
                    {
                        differ++;
                        if (first < 0)
                        {
                            first = step;
                            Console.WriteLine($"  {name}: first difference at step {step}");
                            PrintSigDiff(f.Sig, sig);
                        }
                    }
                }
                // Draw's play-read flags (Lod1, DrawnThirdPerson) after every step, skipped ones too (PlayerSkipDraw.cs)
                int flagDiffer = 0, flagFirst = -1;
                foreach ((int step, ulong fl) in aFlags)
                {
                    if (bFlags.TryGetValue(step, out ulong fb) && fb != fl)
                    {
                        flagDiffer++;
                        if (flagFirst < 0) flagFirst = step;
                    }
                }
                bool ok = a.Exact && b.Exact && differ == 0 && compared > 0 && (flagDiffer == 0 || !_skipLooks);
                if (!ok) bad++;
                Console.WriteLine($"{(ok ? "PASS" : "FAIL")}   {name}: {compared} built steps compared (1 in {every}), {differ} differ; "
                    + $"draw flags {aFlags.Count} steps, {flagDiffer} differ{(flagFirst >= 0 ? $" from step {flagFirst}" : "")}; "
                    + $"full {a.Verdict()}; skipping {b.Verdict()}");
            }
            Console.WriteLine(bad == 0 ? $"drawskiptest: all {files.Count} PASS" : $"drawskiptest: {bad} of {files.Count} FAIL");
            Environment.ExitCode = bad == 0 ? 0 : 1;
        }

        private static Run PlayHashed(ReplayFile file, Dictionary<int, (ulong, string)> into, Func<int, bool>? skipWhen,
            Dictionary<int, ulong> flags)
        {
            Menu.PreviousSaveSlot = -1;
            _skipWhen = skipWhen;
            int step = 0;
            _afterStep = host =>
            {
                int s = step++;
                ulong f = 0;
                foreach (PlayerEntity p in host.Scene.GetPlayerEntities())
                {
                    if (p.SlotIndex < 32)
                    {
                        f |= (p.Flags2.TestFlag(PlayerFlags2.Lod1) ? 1UL : 0) << (p.SlotIndex * 2)
                            | (p.Flags2.TestFlag(PlayerFlags2.DrawnThirdPerson) ? 2UL : 0) << (p.SlotIndex * 2);
                    }
                }
                flags[s] = f;
                if (skipWhen != null && skipWhen(s)) return;
                into[s] = HashDrawList(host.Scene);
            };
            try
            {
                return Replay(file, View.Draw, types: false, reference: null, stopOnFail: false);
            }
            finally
            {
                _afterStep = null;
                _skipWhen = null;
            }
        }

        // the step's draw list and HUD: a hash, and a per-item line list (built only for the report on a difference)
        private static (ulong, string) HashDrawList(Scene scene)
        {
            var sb = new System.Text.StringBuilder();
            ulong whole = 1469598103934665603, h = whole;
            void Mix(ulong v) { h = (h ^ v) * 1099511628211; }
            void Close() { whole = (whole ^ h) * 1099511628211; h = 1469598103934665603; }
            void F(float f) => Mix((uint)BitConverter.SingleToInt32Bits(f));
            void V3(Vector3 v) { F(v.X); F(v.Y); F(v.Z); }
            void M4(Matrix4 m) { V3(m.Row0.Xyz); F(m.Row0.W); V3(m.Row1.Xyz); F(m.Row1.W); V3(m.Row2.Xyz); F(m.Row2.W); V3(m.Row3.Xyz); F(m.Row3.W); }
            foreach ((string list, IReadOnlyList<RenderItem> items) in new[] { ("opaque", scene.OpaqueItems), ("decal", scene.DecalItems), ("translucent", scene.TranslucentItems) })
            {
                Mix((ulong)items.Count);
                Close();
                for (int i = 0; i < items.Count; i++)
                {
                    RenderItem r = items[i];
                    Mix((ulong)r.Type); Mix((ulong)r.PolygonId); F(r.Alpha); Mix((ulong)r.PolygonMode); Mix((ulong)r.RenderMode);
                    Mix((ulong)r.CullingMode); Mix((ulong)r.BillboardMode); Mix(r.Wireframe ? 1UL : 0); Mix(r.Lighting ? 1UL : 0);
                    Mix(r.NoLines ? 1UL : 0); V3(r.Diffuse); V3(r.Ambient); V3(r.Specular); V3(r.Emission);
                    V3(r.LightInfo.Light1Vector); V3(r.LightInfo.Light1Color); V3(r.LightInfo.Light2Vector); V3(r.LightInfo.Light2Color);
                    Mix((ulong)r.TexgenMode); Mix((ulong)r.XRepeat); Mix((ulong)r.YRepeat); Mix(r.HasTexture ? 1UL : 0);
                    Mix((ulong)r.TextureBindingId); M4(r.TexcoordMatrix); M4(r.Transform); Mix((ulong)r.ListId);
                    Mix((ulong)r.MatrixStackCount);
                    if (r.Type == RenderItemType.TrailStack)
                    {
                        // a trail stack draws only the matrices its quads name (texcoord z, Renderer.cs RenderTrailStack);
                        // the rest are leftovers in PlayerEntity's static _mbTrailMatrices, which both runs share here
                        for (int k = 0; k < r.ItemCount * 8 && k < r.Points.Length; k += 2)
                        {
                            int m = (int)r.Points[k].Z;
                            for (int e = m * 16; e < m * 16 + 16 && e < r.MatrixStack.Length; e++) F(r.MatrixStack[e]);
                        }
                    }
                    else
                    {
                        for (int k = 0; k < r.MatrixStackCount * 16 && k < r.MatrixStack.Length; k++) F(r.MatrixStack[k]);
                    }
                    if (r.OverrideColor is Vector4 oc) { F(oc.X); F(oc.Y); F(oc.Z); F(oc.W); } else Mix(7);
                    if (r.PaletteOverride is Vector4 po) { F(po.X); F(po.Y); F(po.Z); F(po.W); } else Mix(9);
                    // ItemCount is only read for Ngon/Trail items (Renderer.cs RenderNgon/RenderTrailMulti/Stack,
                    // CampaignRenderer.cs trail verts); a Mesh item carries a stale count from the recycled RenderItem
                    if (r.Type != RenderItemType.Mesh) Mix((ulong)r.ItemCount);
                    int pts = r.Type == RenderItemType.Mesh ? 0 : Math.Min(r.Points.Length,
                        r.Type == RenderItemType.TrailStack ? r.ItemCount * 8 : Math.Max(r.ItemCount, 0) + 8);
                    for (int k = 0; k < pts; k++) V3(r.Points[k]);
                    F(r.ScaleS); F(r.ScaleT); Mix(r.HostOneLayer ? 1UL : 0); Mix(r.HostViewmodel ? 1UL : 0);
                    Mix((ulong)(r.HostOwner?.Id ?? -1));
                    sb.Append(list).Append(' ').Append(i).Append(' ').Append(r.Type).Append(' ').Append(r.HostOwner?.Type.ToString() ?? "-").Append('#')
                        .Append(r.HostOwner?.Id ?? -1).Append(" list ").Append(r.ListId).Append(" poly ").Append(r.PolygonId)
                        .Append(" alpha ").Append(r.Alpha.ToString("R")).Append(" pos ").Append(r.Transform.Row3.Xyz)
                        .Append(" item ").Append(h.ToString("x"));
                    if (_sigDetail)
                    {
                        ulong ms = 0;
                        for (int k = 0; k < r.MatrixStackCount * 16 && k < r.MatrixStack.Length; k++) ms = ms * 31 + (uint)BitConverter.SingleToInt32Bits(r.MatrixStack[k]);
                        sb.Append(" | tex ").Append(r.TexcoordMatrix.Row0).Append(r.TexcoordMatrix.Row3).Append(" T ").Append(r.Transform.Row0)
                            .Append(" diff ").Append(r.Diffuse).Append(" amb ").Append(r.Ambient).Append(" emis ").Append(r.Emission)
                            .Append(" light ").Append(r.LightInfo.Light1Vector).Append(" stack ").Append(r.MatrixStackCount).Append('/').Append(ms.ToString("x"))
                            .Append(" over ").Append(r.OverrideColor).Append(" pal ").Append(r.PaletteOverride).Append(" bind ").Append(r.TextureBindingId)
                            .Append(" cull ").Append(r.CullingMode).Append(" pm ").Append(r.PolygonMode).Append(" n ").Append(r.ItemCount);
                    }
                    sb.Append('\n');
                    Close();
                }
            }
            Mix((ulong)scene.HudItemCount);
            Close();
            for (int i = 0; i < scene.HudItemCount; i++)
            {
                Scene.HostHudItem hi = scene.GetHudItem(i);
                F(hi.Left); F(hi.Right); F(hi.Top); F(hi.Bottom); F(hi.Alpha); Mix(hi.UseMask ? 1UL : 0);
                // SpriteIndex is an intern number in first-seen order (Renderer.cs InternHudSprite), so skipped steps
                // renumber it; hash the sprite's pixels instead
                if (hi.SpriteIndex >= 0 && hi.SpriteIndex < scene.HudSprites.Count)
                {
                    Scene.HostHudSprite sp = scene.HudSprites[hi.SpriteIndex];
                    Mix((ulong)sp.Width); Mix((ulong)sp.Height);
                    foreach (ColorRgba c in sp.Pixels) Mix(((ulong)c.Red << 24) | ((ulong)c.Green << 16) | ((ulong)c.Blue << 8) | c.Alpha);
                }
                else
                {
                    Mix(ulong.MaxValue);
                }
                Mix((ulong)hi.BindingId);
                sb.Append("hud ").Append(i).Append(" sprite ").Append(hi.SpriteIndex).Append(" bind ").Append(hi.BindingId)
                    .Append(" at ").Append(hi.Left.ToString("R")).Append(',').Append(hi.Top.ToString("R")).Append(" alpha ")
                    .Append(hi.Alpha.ToString("R")).Append(" item ").Append(h.ToString("x")).Append('\n');
                Close();
            }
            Mix((ulong)scene.HudMaskBindingId);
            Close();
            return (whole, sb.ToString());
        }

        private static void PrintSigDiff(string a, string b)
        {
            string[] la = a.Split('\n'), lb = b.Split('\n');
            Console.WriteLine($"    items: full {la.Length - 1}, skipping {lb.Length - 1}");
            int shown = 0;
            for (int i = 0; i < Math.Max(la.Length, lb.Length) && shown < 12; i++)
            {
                string x = i < la.Length ? la[i] : "(none)", y = i < lb.Length ? lb[i] : "(none)";
                if (x == y) continue;
                Console.WriteLine($"    full: {x}");
                Console.WriteLine($"    skip: {y}");
                shown++;
            }
        }
    }
}
