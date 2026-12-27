using System;
using System.Linq;
using System.Runtime.CompilerServices;
using MphRead;
using MphRecomp.Multiplayer;

namespace MphRecomp.Campaign
{
    // The HD trophy skins' alt forms (dev builds only): bodies/SSBB<Hunter>Alt (Tools -hdalt --hunter <H>, then
    // brawl_extract/rig_work/hd_alt/hdalt_build.py: the DS alt model's triangles as they are, in the hunter's Brawl trophy
    // materials, with HD region masks thresholded per pixel, the vanilla shading as an HD gradient and the vanilla dark paint
    // as a detail texture), drawn for a seat wearing the HD trophy skin in place of the DS alt form, on the node matrices
    // MphRead itself poses (PlayerEntity.HostAltNode). Each bone is one DS node ("node<n>"). No clips, no sim change: drawing
    // only. Kanden's Stinglarva came first (owner 2026-12-17: "wire it into the existing kanden so that it morphs to
    // this in the dev app game"); Noxus's Vhoscythe next (owner 2026-12-17: "can we tell a new opus session how to do what we
    // just did with the noxus alt form?").
    public static class HdAlt
    {
        public const string BonePrefix = "node";

        // Skin: the HD trophy skin that wears it; Id: the body folder; Game: body.cfg's "game" line; Fades: body.gx.json
        // materials that fade with a DS alt material's animated alpha (its name in the DS model)
        public sealed record Entry(Hunter Hunter, string Skin, string Id, string Game, (string Material, string DsMaterial)[] Fades);

        // the tail leaves as the bomb and fades back (the DS tail_mat's TailOut / TailIn alpha; Kanden_alt_tail: hdalt_tail.py,)
        public static readonly Entry Kanden = new(Hunter.Kanden, Characters.KandenBrawlSkin, "SSBBKandenAlt", "hd-alt-kanden",
            new[] { ("Kanden_alt_tail", "tail_mat"), ("Kanden_yellow_tail", "tail_mat") }); // (its glow too: owner 12-17 "a little nub where the end of the tail was")
        // the blade's trail shows only while the Extend clip runs (the DS ArmTracer's alpha: 0 at rest)
        public static readonly Entry Noxus = new(Hunter.Noxus, Characters.NoxusBrawlSkin, "SSBBNoxusAlt", "hd-alt-noxus",
            new[] { ("Noxus_alt_trail", "NoxAlt_ArmTracer_tga") });
        // Trace's Triskelion: built from the trophy's pieces like Noxus's 2a (owner 12-17: "can we make a plan for trace alt
        // form just like the mod from brawl disc?"); walks and lunges on MphRead's own node clips, nothing fades
        public static readonly Entry Trace = new(Hunter.Trace, Characters.TraceBrawlSkin, "SSBBTraceAlt", "hd-alt-trace", Array.Empty<(string, string)>());
        // Weavel's Halfturret: his upper half crawling on its arms (the DS WeavelAlt_lod0), built from the trophy's pieces like
        // Noxus's 2a (owner 12-18: "id like to have a session start a plan and then act on doing the weavel half turret
        // from the mod"); the blade's trail shows only while its slash runs (the DS Weavel_Sword's alpha). His legs, the turret
        // he leaves standing, are a body of their own: Core HdTurret
        public static readonly Entry Weavel = new(Hunter.Weavel, Characters.WeavelBrawlSkin, "SSBBWeavelAlt", "hd-alt-weavel",
            new[] { ("Weavel_alt_trail", "Weavel_Sword_01_tga"), ("Weavel_blade", "Weavel_Sword_01_tga") }); // walker 2: the arm blade only while it slashes (the mod's walker shows none at rest)
        // Sylux's Lockjaw, Route C (owner 12-18 [lockjaw-hd]: "okay i think route c is best ... can we do that orb in route c?"):
        // the DS SyluxAlt_lod0 plates as solid slabs in the trophy's materials (brawl_extract/rig_work/hd_alt/lockjaw/lj_build.py),
        // its core not a mesh but our own Beyond Lockjaw orb (body.cfg "orb": App CampaignRenderer.LockjawFx)
        public static readonly Entry Sylux = new(Hunter.Sylux, Characters.SyluxBrawlSkin, "SSBBSyluxAlt", "hd-alt-sylux", Array.Empty<(string, string)>());
        // Spire's Dialanche (owner 12-18: "also start another opus 5.5 high effort session to do the dialanche alt
        // form"): the DS SpireAlt_lod0 boulder's triangles as they are, painted in the trophy's own rock (its orange plates and
        // grey stone) along the vanilla cracks, x8;
        // rolls and throws its rocks on MphRead's own nodes; the rocks' fiery trail (the DS ALT_Rock_01_tga, alpha 0 at rest) fades
        // as the DS one does
        public static readonly Entry Spire = new(Hunter.Spire, Characters.SpireBrawlSkin, "SSBBSpireAlt", "hd-alt-spire",
            new[] { ("Spire_alt_trail", "ALT_Rock_01_tga") });
        public static readonly Entry[] All = { Kanden, Noxus, Trace, Weavel, Sylux, Spire };

        public static Entry? Of(Hunter h) => All.FirstOrDefault(e => e.Hunter == h);

        // the entry of the HD trophy skin that wears it, or null
        // (loops, not LINQ: asked for every seat every frame, a closure and a delegate each time, 12-23)
        public static Entry? ForSkin(string? skin)
        {
            foreach (Entry e in All) if (String.Equals(skin, e.Skin, StringComparison.OrdinalIgnoreCase)) return e;
            return null;
        }

        public static bool Is(NativeBody body) => All.Any(e => e.Game == body.Game);

        // each bone's DS node index (-1: not a node bone)
        public static int[] Nodes(NativeBody body)
        {
            var n = new int[body.Data.BoneCount];
            for (int i = 0; i < n.Length; i++)
            {
                string name = body.Data.Names[i];
                n[i] = name.StartsWith(BonePrefix, StringComparison.Ordinal) && int.TryParse(name.AsSpan(BonePrefix.Length), out int k) ? k : -1;
            }
            return n;
        }

        // body.cfg "joint node<k> node<parent> x y z" (bind space): the HD joint that node's part turns about, in place of the DS
        // node's own pivot. The draw turns each such part by its DS node's turn about the HD joint, carried by its parent part, so
        // HD limbs whose joints do not sit on the DS pivots bend at their own joints (Trace's Triskelion, owner 12-18: a
        // back-leg joint "warps and bends weird where it shouldn't", the front legs "stretch and warp" in idle). Parents first;
        // empty when the body has none (Kanden, Noxus: their parts ride the DS nodes as they are).
        public readonly record struct Joint(int Bone, int Parent, OpenTK.Mathematics.Vector3 At);

        public static Joint[] Joints(NativeBody body)
        {
            string cfg = System.IO.Path.Combine(body.Dir, "body.cfg");
            if (!System.IO.File.Exists(cfg)) return Array.Empty<Joint>();
            var list = new System.Collections.Generic.List<Joint>();
            foreach (string line in System.IO.File.ReadAllLines(cfg))
            {
                string[] t = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                if (t.Length < 6 || t[0] != "joint") continue;
                int b = body.Data.BoneIndex(t[1]), p = body.Data.BoneIndex(t[2]);
                if (b < 0 || p < 0) continue;
                var ci = System.Globalization.CultureInfo.InvariantCulture;
                list.Add(new Joint(b, p, new OpenTK.Mathematics.Vector3(Single.Parse(t[3], ci), Single.Parse(t[4], ci), Single.Parse(t[5], ci))));
            }
            // parents first: a joint whose parent is itself a jointed part comes after that part
            var done = new System.Collections.Generic.List<Joint>();
            while (list.Count > 0)
            {
                int i = list.FindIndex(j => !list.Exists(q => q.Bone == j.Parent));
                if (i < 0) break; // a loop: leave the rest out
                done.Add(list[i]); list.RemoveAt(i);
            }
            return done.ToArray();
        }

#pragma warning disable CA2255 // registers its map with BodyClips before any body loads; no other caller needed
        [ModuleInitializer]
        internal static void Init() => BodyClips.Register(b => Is(b) ? new BodyClips() : null);
#pragma warning restore CA2255
    }
}
