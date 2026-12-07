using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MphRead.Entities;
using MphRead.Formats;
using MphRecomp.Frontend;
using MphRecomp.Import;

namespace MphRead
{
    // Story-mode Guardians and their colours (owner 12-03: an option giving them the unused skins by their weapon):
    //   -guardianskins [outDir]   lists every story hunter spawner that can make a Guardian (its weapon and colour), then
    //                             draws Guardian_lod0 in each of its six recolours (pal_01-04, pal_Team01-02) to outDir
    internal static class GuardianSkinsTool
    {
        public static void Run(string[] args)
        {
            if (!ToolPaths.UseDesktopExtraction()) return;
            if (args.Length > 1 && args[1] == "rooms")
            {
                Rooms();
                return;
            }
            if (args.Length > 1 && args[1] == "anims")
            {
                Anims(args.Length > 2 ? args[2] : null);
                return;
            }
            var byWeapon = new SortedDictionary<string, int>();
            foreach (RoomMetadata meta in Metadata.RoomList)
            {
                if (meta.Multiplayer || meta.FirstHunt || meta.EntityPath == null) continue;
                IReadOnlyList<Entity> entities;
                try { entities = Read.GetEntities(meta.EntityPath, layerId: -1, meta.FirstHunt); }
                catch (Exception ex) { Console.WriteLine($"{meta.Name}: {ex.Message}"); continue; }
                foreach (Entity entity in entities)
                {
                    if (entity is not Entity<EnemySpawnEntityData> hs || hs.Data.EnemyType != EnemyType.Hunter) continue;
                    EnemySpawnFields09 f = hs.Data.Fields.S09;
                    if (f.HunterId != (uint)Hunter.Guardian && f.HunterId != 8) continue;
                    string weapon = f.HunterWeapon == 255 ? "none" : ((BeamType)f.HunterWeapon).ToString();
                    string kind = f.HunterId == 8 ? "random" : "guardian";
                    Console.WriteLine($"  {meta.Name,-14} {meta.InGameName,-28} #{entity.EntityId,-4} {kind,-8} weapon {weapon,-12} colour {f.HunterColor} chance {f.HunterChance} layers {entity.LayerMask:X}");
                    byWeapon[$"{kind} {weapon}"] = byWeapon.GetValueOrDefault($"{kind} {weapon}") + 1;
                }
            }
            Console.WriteLine("by weapon: " + string.Join(", ", byWeapon.Select(kv => $"{kv.Key} x{kv.Value}")));
            if (args.Length < 2) return;
            string outDir = Path.GetFullPath(args[1]);
            Directory.CreateDirectory(outDir);
            Model? model = StandinPictures.Load(StandinPictures.GuardianPicture);
            if (model == null)
            {
                Console.WriteLine("no Guardian model");
                return;
            }
            for (int i = 0; i < model.Recolors.Count; i++)
            {
                (byte[] full, _) = StandinPictures.DrawColour(model, Hunter.Guardian, false, i);
                string file = Path.Combine(outDir, $"guardian_{i}_{model.Recolors[i].Name}.png");
                PngOut.Write(file, full, CharacterPictures.FullW, CharacterPictures.FullH);
                Console.WriteLine($"recolour {i} {model.Recolors[i].Name} -> {file}");
            }
        }

        //   -guardianskins anims   the Guardian's own Morph / Unmorph / Flourish / Idle animations (Guardian_Anim.bin): joint
        //                          heights per frame, to see whether the shipped data holds a real crouch/shrink (owner 12-03 alt-form idea)
        private static void Anims(string? outDir)
        {
            if (outDir != null)
            {
                // [outDir]: every frame of Morph and Unmorph drawn (game's model, pal_01) + frames.txt with each frame's posed
                // bounds (min/max, model units): the pictures are zoomed to fit, so the GIF script rescales them to one camera
                Directory.CreateDirectory(outDir);
                Model? pic = StandinPictures.Load(StandinPictures.GuardianPicture);
                if (pic != null)
                {
                    var lines = new List<string>();
                    foreach ((PlayerAnimation clip, string tag) in new[] { (PlayerAnimation.Morph, "morph"), (PlayerAnimation.Unmorph, "unmorph") })
                    {
                        int count = pic.AnimationGroups.Node[(int)clip].FrameCount;
                        for (int f = 0; f < count; f++)
                        {
                            (byte[] full, _) = StandinPictures.Render(pic, Hunter.Guardian, MphRecomp.Multiplayer.LookAlikes.Look.None, false, (int)clip, f);
                            string file = $"{tag}_{f:00}.png";
                            PngOut.Write(Path.Combine(outDir, file), full, CharacterPictures.FullW, CharacterPictures.FullH);
                            var (_, _, mn, mx) = StandinPictures.LastHead;
                            lines.Add(FormattableString.Invariant($"{file} {mn.X:0.####} {mn.Y:0.####} {mn.Z:0.####} {mx.X:0.####} {mx.Y:0.####} {mx.Z:0.####}"));
                        }
                        Console.WriteLine($"drew {clip} ({count} frames) -> {outDir}");
                    }
                    File.WriteAllLines(Path.Combine(outDir, "frames.txt"), lines);
                }
            }
            Model m = Read.GetModelInstance(Metadata.HunterModels[Hunter.Guardian][0]).Model; // as AnimProbe
            var sk = new MphRecomp.Anim.DsSkeleton(m);
            var pose = new MphRecomp.Anim.SkeletonPose(sk.Count);
            var world = new OpenTK.Mathematics.Matrix4[sk.Count];
            string[] show = { "Pelvis", "L_knee", "L_ankle", "Head_1", "L_wrist" };
            foreach (PlayerAnimation anim in new[] { PlayerAnimation.Idle, PlayerAnimation.Morph, PlayerAnimation.Unmorph, PlayerAnimation.Flourish })
            {
                int frames = m.AnimationGroups.Node[(int)anim].FrameCount;
                Console.WriteLine($"{anim} ({frames} frames): y of " + string.Join(", ", show));
                for (int f = 0; f < frames; f += Math.Max(1, frames / 9))
                {
                    MphRecomp.Anim.DsSkeleton.Sample(m, (int)anim, f, pose);
                    sk.Fk(pose, world);
                    Console.WriteLine($"  f{f,3}: " + string.Join("  ", show.Select(n =>
                    {
                        int i = sk.IndexOf(n);
                        var t = world[i].ExtractTranslation();
                        return $"{n} y{t.Y,5:0.00} z{t.Z,5:0.00}";
                    })));
                }
            }
        }

        //   -guardianskins rooms   loads rooms with armed Guardians (encounters forced) with GUARDIAN SKINS off, then on, and
        //                          checks each Guardian's recolour: off = 0 (vanilla), on = its weapon's (SceneSetup.GuardianWeaponSkin)
        private static void Rooms()
        {
            int fails = 0;
            foreach (string room in new[] { "UNIT3_RM3", "UNIT3_RM4", "UNIT1_RM2" })
            {
                foreach (bool on in new[] { false, true })
                {
                    SceneSetup.GuardianWeaponSkins = on;
                    SceneSetup.HostForceEncounters = true;
                    try
                    {
                        using MphRecomp.Campaign.CampaignHost host = MphRecomp.Campaign.CampaignHost.Start(room, arriving: false);
                        for (int f = 0; f < 10; f++) host.Step(new MphRecomp.Campaign.CampaignInput());
                        int seen = 0;
                        for (int i = 1; i < PlayerEntity.PlayerCount; i++)
                        {
                            PlayerEntity p = PlayerEntity.Players[i];
                            if (p.Hunter != Hunter.Guardian || p.EnemySpawner == null) continue;
                            seen++;
                            uint weapon = p.EnemySpawner.Data.Fields.S09.HunterWeapon;
                            int want = on ? SceneSetup.GuardianWeaponSkin(weapon) : 0;
                            bool ok = p.Recolor == want;
                            if (!ok) fails++;
                            Console.WriteLine($"  {room} skins {(on ? "on " : "off")} spawner #{p.EnemySpawner.Id} weapon "
                                + $"{(weapon == 255 ? "none" : ((BeamType)weapon).ToString()),-12} recolour {p.Recolor} {(ok ? "PASS" : $"FAIL want {want}")}");
                        }
                        if (seen == 0)
                        {
                            fails++;
                            Console.WriteLine($"  {room} skins {(on ? "on " : "off")}: FAIL no Guardian spawned");
                        }
                    }
                    finally
                    {
                        SceneSetup.HostForceEncounters = false;
                        SceneSetup.GuardianWeaponSkins = false;
                    }
                }
            }
            Console.WriteLine(fails == 0 ? "GUARDIANSKINS PASS" : $"GUARDIANSKINS FAIL ({fails})");
        }
    }
}
