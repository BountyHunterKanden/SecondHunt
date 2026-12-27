using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using MphRecomp.Import.Retro;

namespace MphRecomp.Import.Guns
{
    // Samus's left arm in the first-person idle fidgets (Prime 1 / Echoes: looking at the hand, working the gun's panel,
    // holding the gun up), from the same disc and beside the suit's gun, in the gun's own format:
    //   arm.bin / arm.gx.json / <tex>.png   as gun.bin (GunWriter), with only the clips the fidgets play
    //   arm.cfg                             gun.cfg's rule lines for the rig "arm":
    //     fidget arm <type> <set> <clip> [loop]   the arm's clip for a fidget (PAS state 1, the Power Beam's entries)
    //     fidgetend arm <clip>                    the clip it goes back by when a fidget is broken off (PAS state 6)
    //     blend / blendto arm ...                 its changes between those clips (GunImporter)
    // Core Campaign/PrimeLeftArm.cs plays it. A folder without these files is a gun imported before the arm was read: the
    // driver passes those fidgets over, as it did then.
    //
    // Which model: every suit is a character of the one resource "grappleArm". Echoes plays character "All" for every
    // suit and swaps in the Dark / Light Suit's own model and skin, two named resources of another pak on the disc.
    public static class LeftArmImporter
    {
        const string Resource = "grappleArm";
        const uint PasFidget = 1, PasBase = 6;
        const int PowerBeam = 0;
        // what the games pick from: the one minor set with the arm, and every major set
        static readonly (int Type, int Set)[] Needed = { (0, 1), (1, 0), (1, 1), (1, 2), (1, 3), (1, 4), (1, 5) };
        static readonly string[] Files = { "arm.bin", "arm.gx.json", "arm.cfg" };

        // res / named: the gun's pak. suit: the pak with the Echoes suit models (recipe leftArmPak), null for a suit whose
        // model is the character's own. False, with the reason in the log and no arm files, when the disc hasn't all of it
        public static bool Export(Func<uint, byte[]> res, Func<string, uint?> named, Pak? suit, GunRecipe a, string outDir,
            GunImporter.Result result, Action<float, string>? progress = null, CancellationToken ct = default)
        {
            void Say(string msg)
            {
                result.Log.Add(msg);
                progress?.Invoke(1f, msg);
            }
            foreach (string f in Files) File.Delete(Path.Combine(outDir, f));

            if (named(Resource) is not uint ancsId) { Say($"left arm: no '{Resource}' on this disc"); return false; }
            Retro.Ancs ancs = Retro.Ancs.Parse(res(ancsId));
            Retro.Ancs.AnimSet set = ancs.Set ?? throw new InvalidDataException($"{ancsId:x8}: no animation set found");
            Retro.Ancs.Character? c = ancs.Characters.FirstOrDefault(x => x.Name == a.LeftArm);
            if (c == null) { Say($"left arm: '{Resource}' has no character '{a.LeftArm}'"); return false; }

            // the model: the character's, or the suit's own by name
            uint cmdl = c.Cmdl, cskr = c.Cskr;
            Func<uint, byte[]> from = res;
            if (a.LeftArmModel.Length > 0)
            {
                uint? m = suit == null ? null : NamedIn(suit, "CMDL", a.LeftArmModel + "_CMDL");
                uint? s = suit == null ? null : NamedIn(suit, "CSKR", a.LeftArmModel + "_CSKR");
                if (m == null || s == null) { Say($"left arm: no {a.LeftArmModel} in {a.LeftArmPak}"); return false; }
                cmdl = m.Value; cskr = s.Value;
                from = id => suit!.Contains(id) ? suit.Get(id) : res(id);
            }

            Cinf skel = Cinf.Load(res(c.Cinf));
            Cmdl model = Cmdl.Load(from, cmdl, cskr);
            List<(uint Bone, float Weight)[]> skin = model.Skin ?? throw new InvalidDataException("the left arm has no skin");
            var src = new GunSource
            {
                Skeleton = GunSkeleton.From(skel), Texture = id => from((uint)id), Look = a.Look > 0,
                Source = $"{(a.LeftArmModel.Length > 0 ? a.LeftArmModel : c.Name)} first-person left arm (Retro, the owner's Prime disc)",
            };
            GunMesh mesh = GunMesh.From(model);
            mesh.SkinOf = k => skin[k.P].Where(bw => bw.Weight > 0);
            src.Meshes.Add(mesh);

            // the clips, by the disc's action table; `kept`: animation-set index -> the clip's name in arm.bin
            var cfg = new StringBuilder();
            var ids = new Dictionary<string, uint>();
            var kept = new Dictionary<uint, string>();
            string? Keep(uint anim)
            {
                int index = GunImporter.SetIndex(c, anim);
                string? clip = GunImporter.ClipAt(res, a.Echoes, set, ids, src.Animations, index);
                if (clip != null) kept[(uint)index] = clip;
                return clip;
            }
            foreach ((int type, int number) in Needed)
            {
                int at = c.PasAnims.FindIndex(e => e.State == PasFidget && e.Parms.Length >= 3
                    && (int)e.Parms[0] == type && (int)e.Parms[1] == PowerBeam && (int)e.Parms[2] == number);
                string? clip = at >= 0 ? Keep(c.PasAnims[at].Anim) : null;
                if (clip == null) { Say($"left arm: no clip for fidget {type} {number}"); return false; }
                double[] parms = c.PasAnims[at].Parms;
                cfg.Append($"fidget arm {type} {number} {clip}{(parms.Length >= 4 && parms[3] != 0 ? " loop" : "")}\n");
            }
            int end = c.PasAnims.FindIndex(e => e.State == PasBase);
            if ((end >= 0 ? Keep(c.PasAnims[end].Anim) : null) is not string back) { Say("left arm: no clip for the way back"); return false; }
            cfg.Append($"fidgetend arm {back}\n");

            var inv = System.Globalization.CultureInfo.InvariantCulture;
            string F(float v) => v.ToString("0.######", inv);
            cfg.Append($"blend arm {set.DefaultTransition.Kind} {F(set.DefaultTransition.Seconds)}\n");
            foreach ((uint f, uint t, uint kind, float seconds) in set.Transitions)
            {
                if (!kept.TryGetValue(f, out string? fc) || !kept.TryGetValue(t, out string? tc)) continue;
                // a pair with an animation of its own (none on either disc between these clips)
                if (kind == 0) { Say($"left arm: transition {fc} -> {tc} has its own animation: not kept"); continue; }
                cfg.Append($"blend arm {fc} {tc} {kind} {F(seconds)}\n");
            }
            foreach ((uint t, uint kind, float seconds) in set.HalfTransitions)
            {
                if (kept.TryGetValue(t, out string? tc)) cfg.Append($"blendto arm {tc} {kind} {F(seconds)}\n");
            }

            var arm = new GunImporter.Result();
            GunWriter.Write(src, outDir, arm, new GunWriter.Options { BaseName = "arm", Cfg = _ => cfg.ToString() }, null, ct);
            result.Textures += arm.Textures;
            Say($"left arm: {src.Source}: {arm.Bones} bones, {arm.Materials} materials, {arm.Animations} clips, {arm.Bytes / 1024.0:F0} KB");
            return true;
        }

        static uint? NamedIn(Pak pak, string type, string name)
        {
            foreach (KeyValuePair<uint, (string Type, string Name)> kv in pak.Names)
            {
                if (kv.Value.Name == name && kv.Value.Type == type) return kv.Key;
            }
            return null;
        }
    }
}
