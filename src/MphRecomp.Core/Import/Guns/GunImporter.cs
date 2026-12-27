using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using MphRecomp.Import.Retro;

namespace MphRecomp.Import.Guns
{
    // A Retro first-person arm cannon from the user's own Prime / Echoes disc, as the campaign viewmodel reads it
    // (HdGun.Load). Port of gun_export.py (the writing half is GunWriter, shared with Corruption's Gun3Importer); writes,
    // into one suit folder:
    //   gun.bin      "MPHGUN1": skeleton + per-material skinned vertices (GxShader layout) + every animation sampled per key
    //   gun.gx.json  each material's GX program, converted from Retro's exactly like prime_to_trophy.py (GxJson.Read)
    //   gun.cfg      "lights <materials>" (take MPH's per-weapon colour) + "scale <s>" (the gun's size in MPH's gun space)
    //   <tex>.png    the textures, stored upside down like the trophies' (UVs stay Retro's)
    // The suit's forearm (recipe "arm": Prime 1 PowerArm/VariaArm/...; Echoes VariaArm with one material set per suit) is
    // drawn by Retro at the gun's "elbow" locator, whose bind pose is the origin with no rotation -- so its vertices are
    // already in gun space and ride the elbow bone rigidly (recoil and holstering move it with the gun).
    // Coordinates are converted from Retro's (X right, Y forward, Z up) to MPH's gun space (X left, Y up, Z forward):
    // (x, y, z) -> (-x, z, y), a proper rotation, so rotations convert as q -> (C * axis, w).
    public static class GunImporter
    {
        // MPH's own gun's elbow-to-muzzle length (see GunWriter)
        public const double MphGunLength = GunWriter.MphGunLength;

        public sealed class Result
        {
            public int Bones, Materials, Animations, Textures, Bytes;
            public double Scale;
            public readonly List<string> Log = new();
        }

        // What the game itself does with the gun, read from the same disc and written to gun.cfg for PrimeGunDriver (a gun
        // folder without these lines is an older import: GunViewmodel keeps its MPH-state mapping for it):
        //   game <id>                    whose rules drive the gun
        //   clip <action> <clip ...>     the clip the game plays for each gun action (Prime 1: its animation list in the
        //                                game's fixed order, checked on GM8E01 rev 0 and in CGunWeapon's list); several
        //                                clips are a sequence played in order (the charged shot: its clip, then the rest pose)
        //   motion <state> <clip ...>    the arm-motion rig's clips by state (its PAS table); the rig itself is motion.bin
        //   fidget <rig> <type> <set> <clip> [loop]   both rigs' idle fidgets (PAS state 1: type 0 minor / 1 major, its set)
        //   fidgetend gun <clip>         the clip the gun returns by when a fidget of its own is broken off (PAS state 6)
        //   blend <rig> <kind> <seconds>         the rig's default change from one clip to the next (ANCS transitions: kind 1 / 2
        //                                a blend of that length, 3 a cut); blend <rig> <from> <to> <kind> <seconds> a listed pair
        //                                (kind 0: the pair's own clips follow, played between the two)
        //                                blendto <rig> <to> <kind> <seconds> any change to that clip without a listed pair
        //   gunpos x y z / holster <time> <notFiring> <angle> / extend d / fov f   the gun and game tweaks, Retro units
        static readonly (string Action, int Index)[] Mp1Actions =
        {
            ("base", 0), ("shoot", 4), ("chargeUp", 1), ("chargeLoop", 2), ("chargeShoot", 3), ("fromMissile", 5), ("toMissile", 6),
            ("missileShoot", 7), ("missileReload", 8), ("fromBeam", 9), ("toBeam", 10),
        };
        // Echoes: the disc itself names the gun's actions, PAS state 9 with the action's number as its one parameter
        static readonly (string Action, int Number)[] Mp2Actions =
        {
            ("base", 0), ("chargeUp", 1), ("chargeLoop", 2), ("chargeShoot", 3), ("shoot", 4), ("fromMissile", 5), ("toMissile", 6),
            ("missileFirstShoot", 7), ("missileShoot", 8), ("missileReload", 9), ("fromBeam", 10), ("toBeam", 11),
            ("fromHolster", 15), ("toHolster", 16),
        };
        const uint PasWander = 0, PasFidget = 1, PasIdle = 5, PasBase = 6, PasGunAction = 9;

        // tweaks: the game's gun numbers from the disc (GunTweaks), or null
        public static Result Export(Func<uint, byte[]> res, GunRecipe a, string outDir, Action<float, string>? progress = null,
            CancellationToken ct = default) => Export(res, a, outDir, null, null, progress, ct);

        // res: resource bytes by id (the recipe's pak); named: that pak's named resources (name -> id); tweaks: the
        // game's gun numbers from the disc's tweaks, each null when the source has none; suitArms: the pak with Echoes' Dark /
        // Light left arm (LeftArmImporter)
        public static Result Export(Func<uint, byte[]> res, GunRecipe a, string outDir, Func<string, uint?>? named, GunTweaks? tweaks,
            Action<float, string>? progress = null, CancellationToken ct = default, Pak? suitArms = null)
        {
            var result = new Result();
            void Say(float f, string msg)
            {
                result.Log.Add(msg);
                progress?.Invoke(f, msg);
            }
            Directory.CreateDirectory(outDir);
            (uint mid, uint sid, uint kid) = Retro.Ancs.FindCharacter(res(a.Ancs), a.Char);
            Cmdl gun = Cmdl.Load(res, mid, sid, a.GunSet);
            Cinf skel = Cinf.Load(res(kid));
            GunSkeleton sk = GunSkeleton.From(skel);
            var src = new GunSource
            {
                Skeleton = sk, Texture = id => res((uint)id), Lights = a.Lights, Look = a.Look > 0,
                Source = $"{a.Char} first-person gun (Retro, the owner's Prime disc)" + (a.Arm != null ? $" + arm {a.Arm}" : ""),
            };

            // parts: (model, per-corner skin lookup)
            List<(uint, float)[]> gunSkin = gun.Skin ?? throw new InvalidDataException("the gun has no skin");
            GunMesh gunMesh = GunMesh.From(gun);
            gunMesh.SkinOf = c => gunSkin[c.P].Where(bw => bw.Item2 > 0);
            src.Meshes.Add(gunMesh);
            if (a.Arm != null)
            {
                Cmdl arm = Cmdl.Load(res, a.ArmId, null, a.ArmSet);
                int ei = sk.BoneIds.FindIndex(b => skel.Bones[b].Name == "elbow");
                if (ei < 0) throw new InvalidDataException("the gun skeleton has no 'elbow'");
                uint elbowId = sk.BoneIds[ei];
                double[] eb = sk.Bind[sk.Index[elbowId]];
                if (eb.Any(v => Math.Abs(v) > 1e-4))
                {
                    throw new InvalidDataException($"elbow bind ({eb[0]}, {eb[1]}, {eb[2]}) is not the origin");
                }
                GunMesh armMesh = GunMesh.From(arm);
                armMesh.SkinOf = _ => new[] { (elbowId, 1f) };
                src.Meshes.Add(armMesh);
                Say(0.1f, $"arm {a.Arm} (material set {a.ArmSet}): {arm.TriangleCount} tris, {arm.Materials.Length} materials on bone 'elbow'");
            }
            ct.ThrowIfCancellationRequested();

            // animations: the ANCS set's single-primitive entries (a repeated name keeps its first place, its last id)
            Retro.Ancs ancs = Retro.Ancs.Parse(res(a.Ancs));
            Retro.Ancs.AnimSet set = ancs.Set ?? throw new InvalidDataException($"{a.Ancs:x8}: no animation set found");
            var animOrder = new List<string>();
            var animIds = new Dictionary<string, uint>();
            foreach ((string nm, Retro.Ancs.MetaAnim meta) in set.Anims)
            {
                List<Retro.Ancs.MetaAnim> prims = Retro.Ancs.Prims(meta);
                if (prims.Count != 1) continue;
                if (!animIds.ContainsKey(nm)) animOrder.Add(nm);
                animIds[nm] = prims[0].AnimId;
            }
            foreach (string nm in animOrder)
            {
                uint aid = animIds[nm];
                src.Animations.Add((nm, () => Retro.Anim.Load(res(aid), a.Echoes)));
            }

            // the game's own use of the gun (see Mp1Actions / Mp2Actions): for a recipe with "rules", and only when the
            // disc gives all of it
            var prime = new StringBuilder();
            uint? motionId = a.Rules is "mp1" or "mp2" ? named?.Invoke("GunMotion") : null;
            if (motionId is uint mid2 && tweaks != null && RuleLines(res, a, set, animIds, src, mid2, tweaks, outDir, prime, Say, ct))
            {
                Say(0.25f, "the game's gun actions, arm motion and placement read from the disc");
            }
            else
            {
                prime.Clear();
            }

            GunWriter.Write(src, outDir, result, progress, ct);
            if (prime.Length > 0)
            {
                File.AppendAllText(Path.Combine(outDir, "gun.cfg"), prime.ToString());
                // the arm of the fidgets that show it: only for a gun whose rules play them
                if (a.LeftArm.Length > 0) LeftArmImporter.Export(res, named!, suitArms, a, outDir, result, progress, ct);
            }
            return result;
        }

        // the clip of the animation set's entry `index` (the game picks gun clips by index): its name in gun.bin, or null
        // when the entry is not one plain clip. A name the set uses for two different clips gets a second copy "#<index>"
        internal static string? ClipAt(Func<uint, byte[]> res, bool echoes, Retro.Ancs.AnimSet set, Dictionary<string, uint> ids,
            List<(string Name, Func<Retro.Anim> Load)> anims, int index)
        {
            if (index < 0 || index >= set.Anims.Count) return null;
            (string nm, Retro.Ancs.MetaAnim meta) = set.Anims[index];
            List<Retro.Ancs.MetaAnim> prims = Retro.Ancs.Prims(meta);
            if (prims.Count != 1) return null;
            uint aid = prims[0].AnimId;
            if (!ids.TryGetValue(nm, out uint have))
            {
                ids[nm] = aid;
                anims.Add((nm, () => Retro.Anim.Load(res(aid), echoes)));
                return nm;
            }
            if (have == aid) return nm;
            string alias = "#" + index.ToString(System.Globalization.CultureInfo.InvariantCulture);
            if (!ids.ContainsKey(alias))
            {
                ids[alias] = aid;
                anims.Add((alias, () => Retro.Anim.Load(res(aid), echoes)));
            }
            return alias;
        }

        // The game numbers a character's animations through the character's own index list (the last table of its ANCS
        // record): entry n is the animation-set index the game plays for animation n. Gun actions and PAS entries use
        // these numbers; the set's transitions use animation-set indices directly.
        internal static int SetIndex(Retro.Ancs.Character c, uint anim)
        {
            if (c.UsedAnims != null) return anim < c.UsedAnims.Count ? (int)c.UsedAnims[(int)anim] : -1;
            return anim < c.AnimNames.Count ? (int)c.AnimNames[(int)anim].Index : -1;
        }

        // an action's clips: one clip, or the clips of a sequence in order (Prime 1's charged shot is its shot clip then
        // the rest pose; the game joins a sequence's parts with the set's transitions, as the driver does)
        static string? ClipsAt(Func<uint, byte[]> res, bool echoes, Retro.Ancs.AnimSet set, Dictionary<string, uint> ids,
            List<(string Name, Func<Retro.Anim> Load)> anims, int index)
        {
            if (index < 0 || index >= set.Anims.Count) return null;
            Retro.Ancs.MetaAnim meta = set.Anims[index].Anim;
            if (meta.Kind == "play") return ClipAt(res, echoes, set, ids, anims, index);
            return MetaClips(res, echoes, set, ids, anims, meta);
        }

        // a meta-animation that is one clip or a sequence of clips, as the names of the set's own single clips
        static string? MetaClips(Func<uint, byte[]> res, bool echoes, Retro.Ancs.AnimSet set, Dictionary<string, uint> ids,
            List<(string Name, Func<Retro.Anim> Load)> anims, Retro.Ancs.MetaAnim meta)
        {
            List<Retro.Ancs.MetaAnim> parts = meta.Kind == "play" ? new List<Retro.Ancs.MetaAnim> { meta } : meta.Children;
            if (meta.Kind != "play" && (meta.Kind != "seq" || parts.Count == 0 || parts.Any(c => c.Kind != "play"))) return null;
            var names = new List<string>();
            foreach (Retro.Ancs.MetaAnim part in parts)
            {
                // a part is one of the set's own single clips: found by its ANIM id
                int at = set.Anims.FindIndex(e => e.Anim.Kind == "play" && e.Anim.AnimId == part.AnimId);
                string? name = at >= 0 ? ClipAt(res, echoes, set, ids, anims, at) : null;
                if (name == null) return null;
                names.Add(name);
            }
            return String.Join(" ", names);
        }

        static string Describe(Retro.Ancs.MetaAnim m) => m.Kind == "play" ? m.PrimName
            : m.Kind + "(" + String.Join(", ", m.Children.Select(Describe)) + (m.Weights.Count > 0 ? " | weights " + String.Join(" ", m.Weights) : "") + ")";

        static bool RuleLines(Func<uint, byte[]> res, GunRecipe a, Retro.Ancs.AnimSet set, Dictionary<string, uint> animIds, GunSource src,
            uint motionId, GunTweaks tweaks, string outDir, StringBuilder cfg, Action<float, string> say, CancellationToken ct)
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            string F(double v) => v.ToString("0.######", inv);
            Retro.Ancs gunAncs = Retro.Ancs.Parse(res(a.Ancs));
            Retro.Ancs.Character? gunChar = gunAncs.Characters.FirstOrDefault(c => c.Name == a.Char);
            if (gunChar == null) { say(0.25f, $"no character '{a.Char}' for the gun's rules"); return false; }
            cfg.Append("game ").Append(a.Rules).Append('\n');
            // each action's animation by the character's own numbering: Prime 1's fixed numbers, or the one Echoes' own
            // action table gives that action
            var actions = new List<(string Action, int Anim)>();
            if (a.Rules == "mp2")
            {
                foreach ((string action, int number) in Mp2Actions)
                {
                    int at = gunChar.PasAnims.FindIndex(e => e.State == PasGunAction && e.Parms.Length >= 1 && (int)e.Parms[0] == number);
                    if (at < 0) { say(0.25f, $"gun action {action}: the disc's action table has no entry {number}"); return false; }
                    actions.Add((action, (int)gunChar.PasAnims[at].Anim));
                }
            }
            else
            {
                actions.AddRange(Mp1Actions);
            }
            foreach ((string action, int index) in actions)
            {
                string? clip = ClipsAt(res, a.Echoes, set, animIds, src.Animations, SetIndex(gunChar, (uint)index));
                if (clip == null)
                {
                    int si = SetIndex(gunChar, (uint)index);
                    say(0.25f, $"gun action {action}: animation {index} is not one clip" + (si >= 0 && si < set.Anims.Count ? $": {set.Anims[si].Name} = {Describe(set.Anims[si].Anim)}" : ""));
                    return false;
                }
                cfg.Append("clip ").Append(action).Append(' ').Append(clip).Append('\n');
            }
            void Blends(string rig, Retro.Ancs.AnimSet st, Func<int, string?> clipOf, Func<Retro.Ancs.MetaAnim, string?> viaOf)
            {
                cfg.Append($"blend {rig} {st.DefaultTransition.Kind} {F(st.DefaultTransition.Seconds)}\n");
                foreach ((uint from, uint to, uint kind, float seconds) in st.Transitions)
                {
                    string? f = clipOf((int)from), t = clipOf((int)to);
                    if (f == null || t == null)
                    {
                        // a change from or to an animation that isn't one clip: the driver has no such animation to ask about
                        say(0.25f, $"{rig}: transition {(from < st.Anims.Count ? st.Anims[(int)from].Name : from.ToString(inv))} -> "
                            + $"{(to < st.Anims.Count ? st.Anims[(int)to].Name : to.ToString(inv))} (kind {kind}) not kept");
                        continue;
                    }
                    string own = "";
                    if (kind == 0)
                    {
                        // the pair's own animation, played between the two
                        string? via = st.TransitionAnims.TryGetValue((from, to), out Retro.Ancs.MetaAnim? m) ? viaOf(m) : null;
                        if (via == null)
                        {
                            say(0.25f, $"{rig}: transition {f} -> {t} has an animation that isn't plain clips: not kept");
                            continue;
                        }
                        own = " " + via;
                    }
                    cfg.Append($"blend {rig} {f} {t} {kind} {F(seconds)}{own}\n");
                }
                foreach ((uint to, uint kind, float seconds) in st.HalfTransitions)
                {
                    string? t = clipOf((int)to);
                    if (t != null) cfg.Append($"blendto {rig} {t} {kind} {F(seconds)}\n");
                }
            }
            Blends("gun", set, i => ClipAt(res, a.Echoes, set, animIds, src.Animations, i), m => MetaClips(res, a.Echoes, set, animIds, src.Animations, m));
            string? gunFidgetEnd = null;
            foreach ((uint state, uint anim, double[] parms) in gunChar.PasAnims)
            {
                string? clip = ClipAt(res, a.Echoes, set, animIds, src.Animations, SetIndex(gunChar, anim));
                if (clip == null) continue;
                if (state == PasBase) gunFidgetEnd ??= clip;
                else if (state == PasFidget && parms.Length >= 3) cfg.Append($"fidget gun {(int)parms[0]} {(int)parms[2]} {clip}{(parms.Length >= 4 && parms[3] != 0 ? " loop" : "")}\n");
            }
            if (gunFidgetEnd != null) cfg.Append($"fidgetend gun {gunFidgetEnd}\n");

            // the arm-motion rig the game hangs the gun on (GunRes tweak "GunMotion"): its skeleton and clips as motion.bin
            Retro.Ancs motion = Retro.Ancs.Parse(res(motionId));
            Retro.Ancs.AnimSet mset = motion.Set ?? throw new InvalidDataException($"{motionId:x8}: no animation set found");
            if (motion.Characters.Count == 0) return false;
            Retro.Ancs.Character mc = motion.Characters[0];
            Cinf mskel = Cinf.Load(res(mc.Cinf));
            GunSkeleton msk = GunSkeleton.From(mskel);
            if (Array.IndexOf(msk.Names, "GBSE_SDK") < 0) { say(0.25f, "the arm-motion rig has no 'GBSE_SDK'"); return false; }
            var msrc = new GunSource { Skeleton = msk, Source = $"{mc.Name} arm motion (Retro, the owner's Prime disc)" };
            var mids = new Dictionary<string, uint>();
            string? MSet(int index) => ClipAt(res, a.Echoes, mset, mids, msrc.Animations, index);
            string? M(uint anim) => MSet(SetIndex(mc, anim));
            var wander = new List<string>();
            string? idle = null, basePose = null;
            foreach ((uint state, uint anim, double[] parms) in mc.PasAnims)
            {
                string? clip = M(anim);
                if (clip == null) continue;
                if (state == PasWander) wander.Add(clip);
                else if (state == PasIdle && parms.Length >= 1 && parms[0] == 0) idle ??= clip;
                else if (state == PasBase) basePose ??= clip;
                else if (state == PasFidget && parms.Length >= 3) cfg.Append($"fidget motion {(int)parms[0]} {(int)parms[2]} {clip}{(parms.Length >= 4 && parms[3] != 0 ? " loop" : "")}\n");
            }
            if (idle == null || basePose == null || wander.Count == 0) { say(0.25f, "the arm-motion rig has no idle, base or wander clip"); return false; }
            Blends("motion", mset, MSet, m => MetaClips(res, a.Echoes, mset, mids, msrc.Animations, m));
            cfg.Append("motion wander ").Append(String.Join(" ", wander)).Append('\n');
            cfg.Append("motion idle ").Append(idle).Append('\n');
            cfg.Append("motion base ").Append(basePose).Append('\n');
            GunWriter.Write(msrc, outDir, new Result(), new GunWriter.Options { BaseName = "motion", Cfg = _ => "" }, null, ct);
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

    // the "guns" item kind: recipes/guns/<Suit>.json -> <root>/guns/<Suit>/ (Prime 1 / Echoes: GunImporter; Corruption,
    // game "mp3": Gun3Importer; Beyond, game "mp4": Gun4Builder on our Beyond readers, Gun4Sources)
    public sealed class GunImportKind : IImportKind
    {
        public string Kind => "guns";

        public IEnumerable<(string Path, string Sha1)> Sources(ImportRecipe recipe)
        {
            if (Gun4Recipe.Applies(recipe))
            {
                // Prime 4: the RomFS paks are read in place; the character file is checked against chprSha1 as it's read
                yield break;
            }
            if (Gun3Recipe.Applies(recipe))
            {
                Gun3Recipe g3 = Gun3Recipe.From(recipe);
                yield return (g3.Pak, g3.PakSha1);
                yield break;
            }
            GunRecipe g = GunRecipe.From(recipe);
            yield return (g.Pak, g.PakSha1);
        }

        public void Run(ImportContext ctx, ImportRecipe recipe, string outDir, Action<float, string> progress, CancellationToken ct)
        {
            if (Gun4Recipe.Applies(recipe))
            {
                // Prime 4: the RomFS paks read in place (as HdImportKind), the look converted into a scratch folder beside
                // the output (Gun4Builder copies the textures it draws), then the gun built (-importcheck guns4 --romfs)
                Gun4Recipe g4 = Gun4Recipe.From(recipe);
                var archives = new List<Beyond.BeyondArchive>();
                string work = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(outDir)) ?? outDir, Path.GetFileName(outDir) + ".look");
                try
                {
                    foreach (string name in g4.Paks)
                    {
                        if (!ctx.Source.Contains(name)) throw new FileNotFoundException($"{name} is not in these files");
                        archives.Add(new Beyond.BeyondArchive(ctx.Source.OpenRead(name), name));
                    }
                    Directory.CreateDirectory(work);
                    progress(0.02f, "reading the model, materials and textures");
                    Gun4Sources.Inputs inp = Gun4Sources.FromGame(archives, g4, work, (f, s) => progress(0.02f + 0.5f * f, s), ct);
                    Gun4Builder.Build(inp.Model, inp.Look, inp.Character, g4, outDir, (f, s) => progress(0.52f + 0.48f * f, s), ct);
                }
                finally
                {
                    foreach (Beyond.BeyondArchive a in archives) a.Dispose();
                    try { if (Directory.Exists(work)) Directory.Delete(work, recursive: true); }
                    catch (IOException) { }
                }
                return;
            }
            if (Gun3Recipe.Applies(recipe))
            {
                Gun3Recipe g3 = Gun3Recipe.From(recipe);
                Retro3.Pak3 pak3 = ctx.Shared("pak3:" + g3.Pak, () => new Retro3.Pak3(ctx.File(g3.Pak), g3.Pak));
                // Corruption's tweaks sit beside its paks (the Trilogy disc's MP3/Standard.ntwk, in Echoes' layout); as
                // below, copied import files made before the gun read it answer "needs the disc again"
                string beside3 = Path.GetDirectoryName(g3.Pak) is string folder3 && folder3.Length > 0 ? folder3.Replace('\\', '/') + "/" : "";
                string tweakPath3 = beside3 + "Standard.ntwk";
                GunTweaks? tweaks3 = null;
                if (g3.Rules == "mp3" && (ctx.Source is KeptSource || ctx.Source.Contains(tweakPath3)))
                {
                    tweaks3 = GunTweaks.FromEchoes(ctx.File(tweakPath3), out string why3);
                    if (tweaks3 == null) progress(0.02f, $"{tweakPath3}: {why3}; the gun is made without its game rules");
                }
                string fxPath3 = beside3 + "SamGunFx.pak";
                Retro3.Pak3? fx3 = g3.Look > 0 && tweaks3 != null && (ctx.Source is KeptSource || ctx.Source.Contains(fxPath3))
                    ? ctx.Shared("pak3:" + fxPath3, () => new Retro3.Pak3(ctx.File(fxPath3), fxPath3)) : null;
                Gun3Importer.Export(new Retro3.Pak3Set(new[] { pak3 }), g3, outDir, tweaks3, progress, ct);
                if (fx3 != null) GunFx.Export(fx3, outDir, s => progress(0.98f, s));
                if (fx3 != null && g3.Look >= 2)
                {
                    // the Power Beam's shots: a model and sounds of theirs are in two big paks, read in place
                    Retro3.Pak3 InPlace(string name) => ctx.Shared("pak3:" + name, () => new Retro3.Pak3(ctx.Source.OpenRead(name), name, leaveOpen: false));
                    GunShotFx.Export(new Retro3.Pak3Set(new[] { fx3, InPlace(beside3 + "Metroid1.pak"), InPlace(beside3 + "InGameAudio.pak") }), outDir, s => progress(0.99f, s));
                }
                return;
            }
            GunRecipe g = GunRecipe.From(recipe);
            Pak pak = ctx.Pak(g.Pak);
            // The game's tweaks sit beside the gun's pak: Prime 1's Tweaks.pak, Echoes' Standard.ntwk (read when the source
            // has it: the game's own gun placement). Copied import files made before the gun read it don't hold it:
            // asking them for it reads "needs the disc again" (SourceMissingException), not a gun quietly made without
            // its game rules.
            string beside = Path.GetDirectoryName(g.Pak) is string folder && folder.Length > 0 ? folder.Replace('\\', '/') + "/" : "";
            string tweakPath = beside + (g.Rules == "mp2" ? "Standard.ntwk" : "Tweaks.pak");
            GunTweaks? tweaks = null;
            if (g.Rules is "mp1" or "mp2" && (ctx.Source is KeptSource || ctx.Source.Contains(tweakPath)))
            {
                tweaks = g.Rules == "mp2" ? GunTweaks.FromEchoes(ctx.File(tweakPath), out string why) : GunTweaks.FromPrime(ctx.Pak(tweakPath), out why);
                if (tweaks == null) progress(0.02f, $"{tweakPath}: {why}; the gun is made without its game rules");
            }
            uint? Named(string name)
            {
                foreach (KeyValuePair<uint, (string Type, string Name)> kv in pak.Names)
                {
                    if (kv.Value.Name == name && kv.Value.Type == "ANCS") return kv.Key;
                }
                return null;
            }
            // Echoes' Dark / Light left arm is in another pak; like the tweaks, files kept from before ask for the disc again
            string armPath = beside + g.LeftArmPak;
            Pak? suitArms = tweaks != null && g.LeftArmPak.Length > 0 && (ctx.Source is KeptSource || ctx.Source.Contains(armPath))
                ? ctx.Pak(armPath) : null;
            // the Power Beam's flash and charge glow are in a pak of their own; like the tweaks, files kept from before ask
            // for the disc again
            string fxPath = beside + "SamGunFx.pak";
            Pak? fx = g.Rules is "mp1" or "mp2" && g.Look > 0 && tweaks != null && (ctx.Source is KeptSource || ctx.Source.Contains(fxPath)) ? ctx.Pak(fxPath) : null;
            GunImporter.Export(pak.Get, g, outDir, Named, tweaks, progress, ct, suitArms);
            if (fx != null) GunFx.Export(fx, g.Rules, outDir, s => progress(0.98f, s));
            if (fx != null && g.Look >= (g.Rules == "mp1" ? 3 : 2)) GunShotFx.Export(fx, ctx.Pak(beside + "AudioGrp.pak"), g.Rules, outDir, s => progress(0.99f, s));
        }
    }
}
