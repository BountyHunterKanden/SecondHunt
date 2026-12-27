using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using MphRecomp.Import.Retro;
using MphRecomp.Import.Retro3;

namespace MphRecomp.Import.Guns
{
    // Metroid Prime 3: Corruption's first-person arm cannon from the user's own Trilogy disc, in the same gun.bin /
    // gun.gx.json / gun.cfg / PNG format as the Prime 1 / Echoes guns (GunWriter). Port of gun_export3.py with its
    // defaults (Corruption's OWN animations; the --echoes-anims stand-in is not ported):
    //   the gun CHAR ("Power") = the gun CMDL (5 beam looks packed as material sets) + SKIN + CINF -- the same 50 bones
    //   as Prime 1 / Echoes' gun skeleton, numbered differently; the skeleton is read as Echoes' CINF (Cinf)
    //   skin: Skin3 in the model's SkinOrder (Cmdl3), with the neighbour vote at split copies
    //   materials: each material's texture passes turned into a GX program (Material3Gx)
    //   animations: the CHAR's animation set (Char3), every entry that plays one ANIM, decoded by Anim3 (version-1
    //   bitstream) and sampled per key like the others; plus the recipe's aliases (GunViewmodel's names)
    public static class Gun3Importer
    {
        public const string SourceText = "Corruption first-person gun (Retro, the owner's Trilogy disc), its own animations";

        // Corruption's gun actions: the number its own action table (the gun CHAR's animation-state table, state
        // PasGunAction, parameters (beam, action); beam 0 = the Power Beam) gives each. 0..11 are numbered as Echoes';
        // the names on the right are the Power Beam's clips on the US Trilogy disc.
        static readonly (string Action, int Number)[] Mp3Actions =
        {
            ("base", 0),              // powerBasePosition
            ("chargeUp", 1),          // powerChargeUp
            ("chargeLoop", 2),        // powerChargeLoop
            ("chargeShoot", 3),       // newPowerChargeShoot (the charged shot, then the rest pose)
            ("shoot", 4),             // powerShoot
            ("fromMissile", 5),       // powerMissleAway
            ("toMissile", 6),         // powerMissleOpen
            ("missileFirstShoot", 7), // genericMissleFirstShoot
            ("missileShoot", 8),      // genericMissleShoot
            ("missileReload", 9),     // genericMissleReload
            ("fromHolster", 12),      // powerFromHolster
            ("toHolster", 13),        // powerToHolster
        };
        const uint PasGunAction = 5;
        // the arm-motion rig's states in Corruption's table
        const uint PasIdle = 3, PasBase = 4;

        public static GunImporter.Result Export(Pak3Set res, Gun3Recipe a, string outDir, Action<float, string>? progress = null,
            CancellationToken ct = default) => Export(res, a, outDir, null, progress, ct);

        public static GunImporter.Result Export(Pak3Set res, Gun3Recipe a, string outDir, GunTweaks? tweaks,
            Action<float, string>? progress = null, CancellationToken ct = default)
        {
            var result = new GunImporter.Result();
            void Say(float f, string msg)
            {
                result.Log.Add(msg);
                progress?.Invoke(f, msg);
            }
            Directory.CreateDirectory(outDir);
            foreach ((string what, ulong id, string type) in new[] { ("char", a.Char, "CHAR"), ("cmdl", a.Cmdl, "CMDL"), ("cskr", a.Cskr, "CSKR"), ("cinf", a.Cinf, "CINF") })
            {
                string? t = res.TypeOf(id);
                if (t != type) throw new InvalidDataException($"{what} {id:x16} is {(t == null ? "missing" : "a " + t)}, not a {type}");
            }
            Cmdl3 model = Cmdl3.Load(res.Get(a.Cmdl), a.GunSet);
            int n = model.PositionCount;
            List<(uint Bone, float Weight)[]> skin = Skin3.Load(res.Get(a.Cskr), n, model.SkinOrder, model.TrianglePositions());
            Cinf skel = Cinf.Load(res.Get(a.Cinf));
            GunSkeleton sk = GunSkeleton.From(skel);
            Say(0.05f, $"gun {a.Cmdl:x16} (material set {a.GunSet} of {model.MaterialSets}{(model.Packed ? ", packed" : "")}): "
                + $"{model.TriangleCount} tris, {model.Materials.Length} materials, {sk.BoneIds.Count} bones");

            var mesh = new GunMesh
            {
                Positions = model.Positions, Normals = model.Normals, Uv0 = model.Uv0, Triangles = model.Triangles,
                TriangleMaterial = model.TriangleMaterial,
                Materials = model.Materials.Select(m => GunMaterial.From(Material3Gx.ToGx(m, a.Look > 0))).ToList(),
                SkinOf = c => skin[c.P].Where(bw => bw.Weight > 0),
            };
            var src = new GunSource { Skeleton = sk, Texture = res.Get, Lights = a.Lights, Source = SourceText, Look = a.Look > 0 };
            src.Meshes.Add(mesh);
            ct.ThrowIfCancellationRequested();

            // the CHAR's animations that play one ANIM (a repeated name keeps its first place, its last id)
            var order = new List<string>();
            var ids = new Dictionary<string, ulong>(StringComparer.Ordinal);
            foreach ((string nm, Char3.Meta meta) in Char3.Animations(res.Get(a.Char), id => res.TypeOf(id) == "ANIM"))
            {
                List<Char3.Meta> ps = Char3.Prims(meta);
                if (ps.Count != 1) continue;
                if (!ids.ContainsKey(nm)) order.Add(nm);
                ids[nm] = ps[0].AnimId;
            }
            foreach ((string alias, string from) in a.AnimAliases)
            {
                if (ids.TryGetValue(from, out ulong id) && !ids.ContainsKey(alias))
                {
                    order.Add(alias);
                    ids[alias] = id;
                }
            }
            foreach (string nm in order)
            {
                ulong aid = ids[nm];
                src.Animations.Add((nm, () => Anim3.Load(res.Get(aid))));
            }
            Say(0.1f, $"animations: {order.Count} (Corruption's own)");

            // the game's own use of the gun: for a recipe with "rules", and only when the disc gives all of it
            var prime = new StringBuilder();
            if (a.Rules == "mp3" && tweaks != null && RuleLines(res, a, ids, tweaks, outDir, prime, Say, ct))
            {
                Say(0.25f, "the game's gun actions, arm motion and placement read from the disc");
            }
            else
            {
                prime.Clear();
            }

            GunWriter.Write(src, outDir, result, progress, ct);
            if (prime.Length > 0) File.AppendAllText(Path.Combine(outDir, "gun.cfg"), prime.ToString());
            return result;
        }

        // a character's animation-state table: the first "PAS4" block of the CHAR that reads through
        static List<(uint State, uint Anim, double[] Parms)>? PasOf(byte[] c)
        {
            for (int o = 0; o + 4 <= c.Length; o++)
            {
                if (c[o] != 'P' || c[o + 1] != 'A' || c[o + 2] != 'S' || c[o + 3] != '4') continue;
                try { return Ancs.PasTable(c, o, out _); }
                catch (Exception ex) when (ex is InvalidDataException or IndexOutOfRangeException or ArgumentException or OverflowException) { }
            }
            return null;
        }

        // gun.cfg's game-rule lines (GunImporter's header lists them) and motion.bin, from the gun CHAR's action table,
        // the pak's "GunMotion" CHAR, each CHAR's SAND (Sand3: the blends between clips) and the game's tweaks. No wander
        // or fidget lines: the disc has such clips, but the arm-motion table lists them only under state 0, which the
        // game's arm code never asks for, and the gun's own fidget actions (14..17) are never asked for either.
        // `clipIds`: the gun's clips by name (their ANIM).
        static bool RuleLines(Pak3Set res, Gun3Recipe a, Dictionary<string, ulong> clipIds, GunTweaks tweaks, string outDir,
            StringBuilder cfg, Action<float, string> say, CancellationToken ct)
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            string F(double v) => v.ToString("0.######", inv);
            bool IsAnim(ulong id) => res.TypeOf(id) == "ANIM";
            // an animation's clips: one clip, or a sequence of single clips, by the names the gun's clips were kept under
            string? Clips(Char3.Meta m, Dictionary<string, ulong> names)
            {
                List<Char3.Meta> parts = m.Kind == "play" ? new List<Char3.Meta> { m } : m.Children;
                if (m.Kind != "play" && (m.Kind != "seq" || parts.Count == 0 || parts.Any(p => p.Kind != "play"))) return null;
                var found = new List<string>();
                foreach (Char3.Meta part in parts)
                {
                    string? name = names.FirstOrDefault(kv => kv.Value == part.AnimId).Key;
                    if (name == null) return null;
                    found.Add(name);
                }
                return String.Join(" ", found);
            }

            // the blend lines of one rig, for the clips it was exported with
            bool Blends(string rig, byte[] character, Dictionary<string, ulong> names)
            {
                if (Sand3.IdIn(character, id => res.TypeOf(id)) is not ulong sandId) { say(0.25f, $"{rig}: the character names no blend table"); return false; }
                Sand3 sand;
                try { sand = Sand3.Parse(res.Get(sandId)); }
                catch (InvalidDataException ex) { say(0.25f, $"{rig}: blend table {sandId:x16} not read: {ex.Message}"); return false; }
                string? Name(ulong anim) => names.FirstOrDefault(kv => kv.Value == anim).Key;
                cfg.Append($"blend {rig} {sand.Default.Kind} {F(sand.Default.Seconds)}\n");
                foreach ((ulong from, ulong to, Sand3.Change c) in sand.Pairs)
                {
                    string? f = Name(from), t = Name(to), own = c.Kind == 0 ? Name(c.Own) : null;
                    if (f == null || t == null || (c.Kind == 0 && own == null)) continue; // a clip this rig wasn't exported with
                    cfg.Append($"blend {rig} {f} {t} {c.Kind} {F(c.Seconds)}{(own != null ? " " + own : "")}\n");
                }
                foreach ((ulong to, Sand3.Change c) in sand.Into)
                {
                    if (Name(to) is string t) cfg.Append($"blendto {rig} {t} {c.Kind} {F(c.Seconds)}\n");
                }
                return true;
            }

            byte[] gun = res.Get(a.Char);
            List<(string Name, Char3.Meta Anim)> anims = Char3.Animations(gun, IsAnim);
            List<(uint State, uint Anim, double[] Parms)>? pas = PasOf(gun);
            if (pas == null) { say(0.25f, "the gun has no action table"); return false; }
            cfg.Append("game mp3\n");
            foreach ((string action, int number) in Mp3Actions)
            {
                int at = pas.FindIndex(e => e.State == PasGunAction && e.Parms.Length >= 2 && (int)e.Parms[0] == 0 && (int)e.Parms[1] == number);
                if (at < 0) { say(0.25f, $"gun action {action}: the disc's action table has no entry {number}"); return false; }
                uint anim = pas[at].Anim;
                string? clip = anim < anims.Count ? Clips(anims[(int)anim].Anim, clipIds) : null;
                if (clip == null)
                {
                    say(0.25f, $"gun action {action}: animation {anim} is not plain clips" + (anim < anims.Count ? $": {anims[(int)anim].Name} = {Char3.Describe(anims[(int)anim].Anim)}" : ""));
                    return false;
                }
                cfg.Append("clip ").Append(action).Append(' ').Append(clip).Append('\n');
            }

            if (!Blends("gun", gun, clipIds)) return false;

            // the arm-motion rig the game hangs the gun on (the pak's CHAR named "GunMotion"): its skeleton and clips
            ulong? motionId = null;
            foreach (Pak3 pak in res.Paks)
            {
                foreach (KeyValuePair<ulong, (string Type, string Name)> kv in pak.Names)
                {
                    if (kv.Value.Name == "GunMotion" && kv.Value.Type == "CHAR") motionId ??= kv.Key;
                }
            }
            if (motionId is not ulong mid) { say(0.25f, "no arm-motion rig 'GunMotion' in the gun's pak"); return false; }
            byte[] motion = res.Get(mid);
            (string motionName, List<(string Type, ulong Id)> motionParts) = Char3.CharIds(motion, id => res.TypeOf(id));
            int ci = motionParts.FindIndex(p => p.Type == "CINF");
            if (ci < 0) { say(0.25f, "the arm-motion rig has no skeleton"); return false; }
            GunSkeleton msk = GunSkeleton.From(Cinf.Load(res.Get(motionParts[ci].Id)));
            if (Array.IndexOf(msk.Names, "GBSE_SDK") < 0) { say(0.25f, "the arm-motion rig has no 'GBSE_SDK'"); return false; }
            List<(string Name, Char3.Meta Anim)> manims = Char3.Animations(motion, IsAnim);
            List<(uint State, uint Anim, double[] Parms)>? mpas = PasOf(motion);
            if (mpas == null) { say(0.25f, "the arm-motion rig has no state table"); return false; }
            var msrc = new GunSource { Skeleton = msk, Source = $"{motionName} arm motion (Retro, the owner's Trilogy disc)" };
            var mids = new Dictionary<string, ulong>(StringComparer.Ordinal);
            string? M(uint anim)
            {
                if (anim >= manims.Count || manims[(int)anim].Anim.Kind != "play") return null;
                (string nm, Char3.Meta meta) = manims[(int)anim];
                if (mids.TryGetValue(nm, out ulong have)) return have == meta.AnimId ? nm : null;
                mids[nm] = meta.AnimId;
                ulong aid = meta.AnimId;
                msrc.Animations.Add((nm, () => Anim3.Load(res.Get(aid))));
                return nm;
            }
            string? idle = null, basePose = null;
            foreach ((uint state, uint anim, double[] parms) in mpas)
            {
                if (state is not (PasIdle or PasBase)) continue;
                string? clip = M(anim);
                if (clip == null) continue;
                if (state == PasIdle && parms.Length >= 1 && parms[0] == 0) idle ??= clip;
                else if (state == PasBase) basePose ??= clip;
            }
            if (idle == null || basePose == null) { say(0.25f, "the arm-motion rig has no idle or base clip"); return false; }
            if (!Blends("motion", motion, mids)) return false;
            cfg.Append("motion idle ").Append(idle).Append('\n');
            cfg.Append("motion base ").Append(basePose).Append('\n');
            GunWriter.Write(msrc, outDir, new GunImporter.Result(), new GunWriter.Options { BaseName = "motion", Cfg = _ => "" }, null, ct);
            File.Delete(Path.Combine(outDir, "motion.cfg"));
            File.Delete(Path.Combine(outDir, "motion.gx.json"));

            // the gun and game tweaks
            cfg.Append($"gunpos {F(tweaks.X)} {F(tweaks.Y)} {F(tweaks.Z)}\n");
            cfg.Append($"holster {F(tweaks.HolsterTime)} {F(tweaks.NotFiringTime)} {F(tweaks.HolsterAngle)}\n");
            cfg.Append($"extend {F(tweaks.Extend)}\n");
            cfg.Append($"fov {F(tweaks.Fov)}\n");
            return true;
        }
    }
}
