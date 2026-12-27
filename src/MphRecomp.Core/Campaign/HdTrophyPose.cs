using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MphRecomp.Import.Brawl;
using MphRecomp.Import.BrawlBody;
using OpenTK.Mathematics;

namespace MphRecomp.Campaign
{
    // An HD Brawl hunter in his trophy's own pose (owner 2026-12-25: "can we get them in their trophy pose?"), for the still
    // pictures: the trophy itself, which his import keeps whole as bodies/<skin>/body.brres, as its sculptor posed it. The
    // playable body can't make that pose (its rest is the recipe's, its clips the DS hunter's). Its two bones only mark the
    // head and the chest for the picture's framing (which vertices are his head: the shipped recipe's skin), nothing moves.
    public static class HdTrophyPose
    {
        const string Still = "trophy";
        const float Tall = 1.7f; // drawn this tall (a trophy's own units differ)
        public const string Head = HdTrophyBody.B + "Head1", Chest = HdTrophyBody.B + "Spine1";

        // the bust picture's middle from his head's (to the picture's right, down) and half its height, of his 1.7
        public static (float Across, float Below, float Half) Bust(string skin) => skin switch
        {
            "SSBBNoxus" => (0.05f, 0.07f, 0.35f),
            "SSBBSpire" => (0.04f, 0.09f, 0.36f),
            "SSBBTrace" => (0.05f, 0.1f, 0.38f),
            _ => (0, 0.14f, 0.32f),
        };

        // the round icon's and HUD portrait's close-up, as Bust: half = the picture's square's
        public static (float Across, float Below, float Half) Close(string skin)
        {
            (float across, float below, float half) = Bust(skin);
            return (across, below * 0.6f, half * 0.85f);
        }

        // how far round him the close-up is taken from, degrees to the picture's left of the full picture's side: a trophy that
        // looks away is met face on (owner 2026-12-25: "can we get noxus and sylux facing the camera more for the portrait")
        public static float CloseTurn(string skin) => skin switch
        {
            "SSBBNoxus" => 45,
            "SSBBSylux" => 45,
            _ => 0,
        };

        // the body and its MDL0 material per batch; null when the folder has no trophy (an alt form's)
        public static (NativeBody Body, List<string> Materials, BodyClips Clips)? Load(string dir, string skin)
        {
            string file = Path.Combine(dir, "body.brres");
            if (!File.Exists(file)) return null;
            TrophyMesh t = TrophyMesh.Read(BrawlResFile.Read(File.ReadAllBytes(file)));
            if (t.Positions.Count == 0) return null;
            float low = t.CornerPosition.Min(i => t.Positions[i].Y), high = t.CornerPosition.Max(i => t.Positions[i].Y);
            float scale = Tall / MathF.Max(high - low, 1e-3f);
            Vector3 At(int i) => new Vector3(t.Positions[i].X, t.Positions[i].Y - low, t.Positions[i].Z) * scale;

            // the head's vertices, and the chest's
            var part = new int[t.Positions.Count]; // 0 the rest, 1 the head
            var sum = new Vector3[2];
            var count = new int[2];
            using (Stream? s = typeof(TrophyRecipe).Assembly.GetManifestResourceStream("recipes/bodies/" + skin + ".trophy"))
            {
                if (s == null) return null;
                TrophyRecipe r = TrophyRecipe.Load(s);
                int head = Array.FindIndex(r.Bones, b => b.Name == Head), chest = Array.FindIndex(r.Bones, b => b.Name == Chest);
                for (int v = 0; v < r.Anchor.Length; v++)
                {
                    int a = r.Anchor[v], bone = TrophyRecipe.Strongest(r.VertexBone.AsSpan(v * 4, 4), r.Weight.AsSpan(v * 4, 4));
                    if (a >= part.Length || bone != head && bone != chest) continue; // (a DS part's: not the trophy's)
                    int p = bone == head ? 1 : 0;
                    if (p == 1) part[a] = 1;
                    sum[p] += At(a);
                    count[p]++;
                }
            }
            if (count[0] == 0 || count[1] == 0) return null;

            var g = new HdGun
            {
                BoneCount = 2, Parent = new[] { -1, -1 }, Names = new[] { Chest, Head }, Order = new[] { 0, 1 },
                Bind = new[] { sum[0] / count[0], sum[1] / count[1] },
            };
            g.InvBind = g.Bind.Select(b => Matrix4.CreateTranslation(-b)).ToArray();
            var frames = new List<float>();
            for (int key = 0; key < 2; key++) foreach (Vector3 b in g.Bind) frames.AddRange(new[] { 0, 0, 0, 1, b.X, b.Y, b.Z });
            g.Anims[Still] = new HdGun.Anim { Name = Still, Duration = 1, Tick = 1, Keys = 2, Frames = frames.ToArray() };
            var names = new List<string>();
            var mats = new List<HdGun.Material>();
            for (int m = 0; m < t.Materials.Count; m++)
            {
                var v = new List<float>();
                for (int k = 0; k < t.CornerPosition.Count; k++)
                {
                    int c = k - k % 3 + (3 - k % 3) % 3; // (GX fronts turn clockwise: the triangle's other way round, as body.bin's)
                    if (t.CornerMaterial[c] != m) continue;
                    int i = t.CornerPosition[c];
                    Vector3 p = At(i);
                    System.Numerics.Vector3 n = t.CornerNormal[c];
                    n = n.LengthSquared() > 1e-12f ? System.Numerics.Vector3.Normalize(n) : System.Numerics.Vector3.UnitY;
                    System.Numerics.Vector4 col = t.CornerColour[c];
                    v.AddRange(new[] { p.X, p.Y, p.Z, n.X, n.Y, n.Z, t.CornerUv[c].X, t.CornerUv[c].Y, col.X, col.Y, Render.GxShader.PackBlueAlpha(col.Z, col.W),
                        part[i], 0, 0, 0, 1, 0, 0, 0 });
                }
                if (v.Count == 0) continue;
                names.Add(t.Materials[m]);
                mats.Add(new HdGun.Material { Palette = new[] { 0, 1 }, Vertices = v.ToArray(), VertexCount = v.Count / HdGun.FloatsPerVertex });
            }
            g.Materials = mats.ToArray();
            return (NativeBody.Of(dir, g, Tall, 0, "ssbb"), names, new BodyClips { Idle = Still });
        }
    }
}
