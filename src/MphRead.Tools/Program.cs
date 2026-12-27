using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Linq;
using MphRead.Export;
using MphRead.Formats.Sound;

namespace MphRead
{
    internal static class Program
    {
        public static Version Version => AppInfo.Version;
        private static readonly Version _minExtractVersion = new Version(0, 19, 0, 0);

        // -dsanimscale <model name> <clip>: per node, the frames its scale is under 0.99 or over 1.01 (min..max), for reading what a DS
        // clip shrinks away (HD Weavel Halfturret transition, 12-18)
        // -dsnodeworld <model> <clip> <frame> (session f11543, the HD Weavel walker 2): each node's animated matrix at that frame as the
        // game poses it (AnimateNodes, no entity transform), next to its bind Transform; 16 floats each, row-major as HdAltForm's alt_src.bin
        private static void DsNodeWorld(string name, int clip, int frame)
        {
            if (!ToolPaths.UseDesktopExtraction()) return;
            var inst = Read.GetModelInstance(name); var m = inst.Model;
            m.ComputeNodeMatrices(0);
            inst.SetAnimation(clip, AnimFlags.Paused); inst.AnimInfo.Frame[0] = frame;
            m.AnimateNodes(index: 0, false, OpenTK.Mathematics.Matrix4.Identity, OpenTK.Mathematics.Vector3.One, inst.AnimInfo);
            var ci = System.Globalization.CultureInfo.InvariantCulture;
            string Row(OpenTK.Mathematics.Matrix4 x) { var sb = new System.Text.StringBuilder(); for (int r = 0; r < 4; r++) for (int c = 0; c < 4; c++) sb.Append(' ').Append(x[r, c].ToString("0.######", ci)); return sb.ToString(); }
            for (int i = 0; i < m.Nodes.Count; i++)
            {
                Console.WriteLine($"anim {i} {m.Nodes[i].Name}{Row(m.Nodes[i].Animation)}");
                Console.WriteLine($"bind {i} {m.Nodes[i].Name}{Row(m.Nodes[i].Transform)}");
            }
        }

        // 12-18: Core HdAltPose (joints, plants, bob) on a DS alt clip, frame by frame: each plant's claw point height and
        // the leg's elbow angle (shoulder/elbow/wrist joints under their posed parts), and the body bone's height (walker 4 check)
        private static void HdAltPoseCheck(string dir, string name, int clip, int frames)
        {
            if (!ToolPaths.UseDesktopExtraction()) return;
            var body = MphRecomp.Campaign.NativeBody.Load(dir); var pose = new MphRecomp.Campaign.HdAltPose(body);
            var inst = Read.GetModelInstance(name); var m = inst.Model; m.ComputeNodeMatrices(0);
            var plants = new List<int[]>(); var ats = new List<OpenTK.Mathematics.Vector3>(); var ci = System.Globalization.CultureInfo.InvariantCulture;
            foreach (string l in File.ReadAllLines(Path.Combine(dir, "body.cfg")))
            {
                string[] t = l.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                if (t.Length >= 7 && t[0] == "plant") { plants.Add(new[] { body.Data.BoneIndex(t[1]), body.Data.BoneIndex(t[2]), body.Data.BoneIndex(t[3]) }); ats.Add(new(float.Parse(t[4], ci), float.Parse(t[5], ci), float.Parse(t[6], ci))); }
            }
            OpenTK.Mathematics.Matrix4 Sk(int b) => body.Data.InvBind[b] * body.World[b];
            OpenTK.Mathematics.Vector3 J(int b) => OpenTK.Mathematics.Vector3.TransformPosition(pose.Joints[Array.FindIndex(pose.Joints, j => j.Bone == b)].At, Sk(b));
            for (int f = 0; f < frames; f++)
            {
                inst.SetAnimation(clip, AnimFlags.Paused); inst.AnimInfo.Frame[0] = f;
                m.AnimateNodes(index: 0, false, OpenTK.Mathematics.Matrix4.Identity, OpenTK.Mathematics.Vector3.One, inst.AnimInfo);
                pose.Pose(k => m.Nodes[k].Animation, m.Nodes.Count);
                var sb = new System.Text.StringBuilder($"f{f,-3}");
                for (int i = 0; i < plants.Count; i++)
                {
                    var p = plants[i]; var c = OpenTK.Mathematics.Vector3.TransformPosition(ats[i], Sk(p[0]));
                    var s = J(p[2]); var e = J(p[1]); var w = J(p[0]);
                    float ang = OpenTK.Mathematics.MathHelper.RadiansToDegrees(MathF.Acos(Math.Clamp(OpenTK.Mathematics.Vector3.Dot((s - e).Normalized(), (w - e).Normalized()), -1f, 1f)));
                    // [weavel-walker5] 12-19: the wrist part's turn against the forearm part (the cuff rides the forearm, the claws the wrist)
                    var rel = Sk(p[0]) * Sk(p[1]).Inverted(); var q = rel.ExtractRotation();
                    float wt = OpenTK.Mathematics.MathHelper.RadiansToDegrees(2f * MathF.Acos(Math.Clamp(MathF.Abs(q.W), 0f, 1f)));
                    sb.Append(ci, $"  claw{i} y {c.Y:0.0000} elbow {ang:0.0} wrist {wt:0.0}");
                }
                sb.Append(ci, $"  body y {Sk(0).Row3.Y:0.0000}");
                Console.WriteLine(sb.ToString());
            }
        }

        private static void DsAnimScale(string name, int clip)
        {
            if (!ToolPaths.UseDesktopExtraction()) return;
            var m = Read.GetModelInstance(name).Model;
            var g = m.AnimationGroups.Node[clip]; var pose = new MphRecomp.Anim.SkeletonPose(m.Nodes.Count);
            Console.WriteLine($"{name} clip {clip}: {g.FrameCount} frames, {m.Nodes.Count} nodes, {m.AnimationGroups.Node.Count} clips");
            for (int i = 0; i < m.Nodes.Count; i++)
            {
                var row = new System.Text.StringBuilder();
                for (int f = 0; f < g.FrameCount; f++)
                {
                    MphRecomp.Anim.DsSkeleton.Sample(m, clip, f, pose);
                    float s = (pose.S[i].X + pose.S[i].Y + pose.S[i].Z) / 3;
                    if (f % 2 == 0) row.Append(s < 0.05f ? "0" : s < 0.99f ? "s" : s > 1.01f ? "S" : ".");
                }
                Console.WriteLine($"  {m.Nodes[i].Name,-22} {row}");
                foreach (int f in new[] { 0, g.FrameCount / 2, g.FrameCount - 1 })
                {
                    MphRecomp.Anim.DsSkeleton.Sample(m, clip, f, pose);
                    Console.WriteLine($"      f{f,-3} R ({OpenTK.Mathematics.MathHelper.RadiansToDegrees(pose.R[i].X):0},{OpenTK.Mathematics.MathHelper.RadiansToDegrees(pose.R[i].Y):0},{OpenTK.Mathematics.MathHelper.RadiansToDegrees(pose.R[i].Z):0}) T ({pose.T[i].X:0.000},{pose.T[i].Y:0.000},{pose.T[i].Z:0.000}) anim {pose.Animated[i]}");
                }
            }
        }

        // 12-18: a DS model's material alpha per material-anim group, frame by frame (is the Halfturret's sword hidden while it walks?)
        private static void DsMatAlpha(string name)
        {
            if (!ToolPaths.UseDesktopExtraction()) return;
            var m = Read.GetModelInstance(name).Model;
            foreach (var mt in m.Materials) Console.WriteLine($"material {mt.Name}: base alpha {mt.Alpha}/31, flags {mt.AnimationFlags}");
            for (int gi = 0; gi < m.AnimationGroups.Material.Count; gi++)
            {
                var g = m.AnimationGroups.Material[gi];
                foreach (var (mat, a) in g.Animations)
                {
                    var row = new System.Text.StringBuilder();
                    for (int f = 0; f < g.FrameCount; f++)
                        row.Append(' ').Append((m.InterpolateAnimation(g.Colors, a.AlphaLutIndex, f, a.AlphaBlend, a.AlphaLutLength, g.FrameCount) / 31f).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
                    Console.WriteLine($"group {gi} ({g.FrameCount} f) {mat}:{row}");
                }
            }
        }

        private static void Main(string[] args)
        {
            ConsoleSetup.Run();
            // player-hosted online games on Fruity sync (OnlineMatch.FallbackFruity): off in the Tools unless MPH_FALLBACK_FRUITY=1,
            // so the online tests keep their old netcode until the host-leave fix (phase B); -onlinetest fruity=1 sets it per run
            MphRecomp.Multiplayer.Net.OnlineMatch.FallbackFruityOverride = Environment.GetEnvironmentVariable("MPH_FALLBACK_FRUITY") == "1";
            if (args.Length >= 2 && args[0] == "-dsmatalpha") { DsMatAlpha(args[1]); return; } // dev probe
            if (args.Length >= 5 && args[0] == "-hdaltposecheck") { HdAltPoseCheck(args[1], args[2], int.Parse(args[3]), int.Parse(args[4])); return; } // dev probe
            if (args.Length >= 4 && args[0] == "-dsnodeworld") { DsNodeWorld(args[1], int.Parse(args[2]), int.Parse(args[3])); return; } // dev probe (f11543)
            if (args.Length >= 1 && args[0] == "-savetest") { SaveTest.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-crashreporttest") { CrashReportTest.Run(args); return; } // crash reports: tombstone, breadcrumbs, PC exit check (12-10)
            if (args.Length >= 1 && args[0] == "-logareastest") { LogAreasTest.Run(args); return; } // every log area has its tags in LogFormat.AreaTags (12-11)
            if (args.Length >= 1 && args[0] == "-configtest") { ConfigTest.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-settingstest") { SettingsSafetyTest.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-speedruntest") { string? f = MphRecomp.Campaign.SpeedrunSplits.SelfTest(); Console.WriteLine(f == null ? "speedrun: all pass" : "speedrun FAIL: " + f); Environment.ExitCode = f == null ? 0 : 1; return; } // the speedrun timer (SpeedrunSplits.cs)
            if (args.Length >= 1 && args[0] == "-simtest") { SimTest.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-modtest") { ModTest.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-inputtest") { InputTest.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-snapsizetest") { SnapSizeTest.Run(); return; } // the served snapshot core fits (12-09)
            if (args.Length >= 1 && args[0] == "-gametest") { GameTest.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-vfstest") { VfsTest.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-modmgrtest") { ModManagerTest.Run(args); return; }
            // the LuaLS ---@meta file the app writes next to the mods as mod_api.lua (docs/MOD_API.md 4.15)
            if (args.Length >= 1 && args[0] == "-modmeta") { Console.Write(MphRecomp.Mods.ModApiMeta.Generate()); return; }
            if (args.Length >= 1 && args[0] == "-modapitest") { ModApiTest.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-exampletest") { ExampleModTest.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-modcontenttest") { ModContentTest.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-roomloadtest") { RoomLoadTest.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-collisiontest") { CollisionTest.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-combattest") { CombatTest.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-mdl0test") { MdlColorTest.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-mdlrecon") { MdlRecon.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-mdltev") { MdlRecon.DumpTev(args); return; }
            if (args.Length >= 1 && args[0] == "-gxtest") { GxTest.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-gxevaltest") { GxEvalTest.Run(args); return; }
            if (args.Length >= 2 && args[0] == "-gxdump") { GxDump.Run(args); return; }
            if (args.Length >= 2 && args[0] == "-hdlook") { HdLook.Run(args); return; }
            if (args.Length >= 2 && args[0] == "-hdanim") { HdAnim.Run(args); return; }
            if (args.Length >= 2 && args[0] == "-hdalt") { HdAltForm.Run(args); return; } // the HD trophy skins' alt forms (--hunter Kanden|Noxus; bodies/SSBB<Hunter>Alt)
            if (args.Length >= 2 && args[0] == "-hdbomb") { HdBombForm.Run(args); return; } // the HD trophy Kanden's tail bomb (bodies/SSBBKandenBomb;)
            if (args.Length >= 3 && args[0] == "-dsanimscale") { DsAnimScale(args[1], int.Parse(args[2])); return; } // 12-18: a DS clip's node scales frame by frame (Halfturret morph: what vanilla hides when)
            if (args.Length >= 2 && args[0] == "-trophyimporttest") { Environment.Exit(TrophyImportTest.Run(args)); } // the HD hunters through the app's own import
            if (args.Length >= 2 && args[0] == "-brawldiscs") { Environment.Exit(BrawlDiscsTest.Run(args)); } // the HD hunters from every retail Brawl disc
            if (args.Length >= 2 && args[0] == "-trophyrecipe") { TrophyRecipeTool.Run(args); return; } // an HD hunter body as a recipe over the user's own trophy
            if (args.Length >= 1 && args[0] == "-retropose") { RetroBodyPose.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-flourishtest") { FlourishTest.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-shieldtest") { ShieldWallTest.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-placedlimitstest") { PlacedLimitsTest.Run(args); return; } // the placer's walls (no cling) + max height
            if (args.Length >= 1 && args[0] == "-echoesmodestest") { EchoesModesTest.Run(args); return; } // the six Echoes maps' baked mode markers
            if (args.Length >= 1 && args[0] == "-wallclingtest") { WallClingTest.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-wallclingprobe") { WallClingProbe.Run(args); return; } // T5 N10
            if (args.Length >= 1 && args[0] == "-trooperfixtest") { TrooperFixesTest.Run(args); return; } // T5
            if (args.Length >= 1 && args[0] == "-trooperspamreplay") { TrooperSpamReplay.Run(args); return; } // format 48 MORPH spam replay
            if (args.Length >= 1 && args[0] == "-touchtest") { TouchTest.Run(args); return; } // T11
            if (args.Length >= 1 && args[0] == "-dronetest") { DroneTest.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-dronekilltest") { DroneTest.RunKillMessage(); return; }
            if (args.Length >= 1 && args[0] == "-lookalikes") { LookAlikeTest.Run(args); return; } // D5 look-alikes (Look-alikes thread)
            if (args.Length >= 1 && args[0] == "-blasterpickup") { BlasterPickupTool.Run(args); return; } // Pirate Blaster pickup art
            if (args.Length >= 1 && args[0] == "-dsstandin") { DarkSamusStandinTool.Run(args); return; } // Dark Samus stand-in recipe (Limoki)
            if (args.Length >= 1 && args[0] == "-trooperstandin") { TrooperStandinTool.Run(args); return; } // Trooper stand-in (Limoki), own rig + moves
            if (args.Length >= 1 && args[0] == "-mmsurvey") { MapMakerSurvey.Run(args); return; } // MAP MAKER E1 survey
            if (args.Length >= 1 && args[0] == "-standinghittest") { StandingBodyHitTest.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-shockcoilheadtest") { ShockCoilHeadTest.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-splitcredittest") { SplitCreditTest.Run(); return; }
            if (args.Length >= 1 && args[0] == "-bodytest") { BodyTest.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-weavelcling") { WeavelClingTool.Run(args); return; } // Trooper wall cling
            if (args.Length >= 1 && args[0] == "-seatabilitiestest") { SeatAbilitiesTest.Run(); return; } // Trooper abilities online
            if (args.Length >= 1 && args[0] == "-pirateblastertest") { PirateBlasterTest.Run(args); return; } // Pirate Blaster
            if (args.Length >= 1 && args[0] == "-altpickuptest") { AltPickupTest.Run(args); return; } // beam pickup in alt form
            if (args.Length >= 1 && args[0] == "-rankstarstest") { RankStarsTest.Run(); return; } // scoreboard rank stars (rank audit 12-03)
            if (args.Length >= 1 && args[0] == "-placetest") { PlacementTest.Run(args); return; } // Pickup placement editor
            if (args.Length >= 1 && args[0] == "-oobfloor") { OobFloorProbe.Run(args); return; } // drawn vs collision floor (thread 6d511f)
            if (args.Length >= 1 && args[0] == "-walltest") { WallTest.Run(args); return; } // placer invisible walls (thread 6d511f)
            if (args.Length >= 1 && args[0] == "-modeofftest") { ModeOffTest.Run(args); return; } // placer "Off in a mode" + Gyro elevator carriers (thread 8ca935)
            if (args.Length >= 1 && args[0] == "-captureteamstest") { Environment.Exit(CaptureTeamsTest.Run(args)); } // Capture with any two team colours (thread 404d10)
            if (args.Length >= 1 && args[0] == "-nodeiconstest") { Environment.Exit(NodeIconsTest.Run(args)); } // Nodes HUD icons in four team colours
            if (args.Length >= 1 && args[0] == "-botmarkstest") { BotMarksTest.Run(args); return; } // placer "Bot paths" marks: editor, no-bot cut, stand re-import (thread 5f02d3)
            if (args.Length >= 1 && args[0] == "-navtime") { NavTimeTest.Run(args); return; } // bot graph on every core, same bytes (owner 12-02)
            if (args.Length >= 1 && args[0] == "-navcook") { NavCookTest.Run(args); return; } // [bot-cook-check] 12-06: bot graph scan stages + seeds check (NavCookTest.cs)
            if (args.Length >= 1 && args[0] == "-botprobe") { BotProbe.Run(args); return; } // Bots batch 10-23: jitter/hops/walls/roam pitch
            if (args.Length >= 1 && args[0] == "-matchloadtime") { MatchLoadTimeTest.Run(args); return; } // Match start ms
            if (args.Length >= 1 && args[0] == "-botpacetest") { BotPaceTest.Run(args); return; } // Bot difficulty vs vanilla
            if (args.Length >= 1 && args[0] == "-althoptest") { AltHopTest.Run(args); return; } // campaign alt-form hop (owner 11-07)
            if (args.Length >= 1 && args[0] == "-cutscenemovetest") { CutsceneMoveTest.Run(args); return; } // no moving in cutscenes (owner 11-25)
            if (args.Length >= 1 && args[0] == "-spireclimbtest") { SpireClimbTest.Run(args); return; } // Spire climbs straight up (11-13)
            if (args.Length >= 1 && args[0] == "-quarrycranetest") { QuarryCraneTest.Run(args); return; } // Prime 1 Main Quarry crane (11-16)
            if (args.Length >= 1 && args[0] == "-quarrymagnettest") { QuarryMagnetTest.Run(args); return; } // Main Quarry crane magnet + pad 3 (12-07)
            if (args.Length >= 1 && args[0] == "-quarrycranenet") { QuarryCraneNetTest.Run(args); return; } // Main Quarry crane top (12-10)
            if (args.Length >= 1 && args[0] == "-quarrystacktest") { QuarryStackTest.Run(args); return; } // Main Quarry stacked crates (11-20)
            if (args.Length >= 1 && args[0] == "-platformsinktest") { PlatformSinkTest.Run(args); return; } // Monitor Station sinking platform (12-01)
            if (args.Length >= 1 && args[0] == "-lockjawhovertest") { LockjawHoverTest.Run(args); return; } // Lockjaw bombs in the air (11-15)
            if (args.Length >= 1 && args[0] == "-weavelmorphtest") { WeavelMorphCeilingTest.Run(args); return; } // Weavel morphing beside a low overhang (11-22)
            if (args.Length >= 1 && args[0] == "-sideviewtest") { SideViewTest.Run(args); return; } // side-view mode P0 (owner 11-12)
            if (args.Length >= 1 && args[0] == "-hyperballtest") { HyperBallTest.Run(args); return; } // Dark Samus Hyper Mode (H1)
            if (args.Length >= 1 && args[0] == "-hyperfxtest") { HyperFxTest.Run(args); return; } // Dark Samus Hyper Mode (H3 effects)
            if (args.Length >= 1 && args[0] == "-paralyzertest") { ParalyzerTest.Run(args); return; } // Zero Suit beam + alt form
            if (args.Length >= 1 && args[0] == "-idleswaytest") { IdleSwayTest.Run(args); return; } // idle sway NaN (black screen 12-05)
            if (args.Length >= 1 && args[0] == "-volttest") { VoltClickTest.Run(args); return; } // Volt Driver click rate (12-20)
            if (args.Length >= 1 && args[0] == "-crawltest") { CrawlTest.Run(args); return; } // Brawl Zero Suit army crawl (11-18)
            if (args.Length >= 1 && args[0] == "-hyperbeamtest") { HyperBeamTest.Run(args); return; } // Dark Samus Hyper Beam (H2)
            if (args.Length >= 1 && args[0] == "-brawlfxcheck") { BrawlFxCheck.Run(args); return; } // Zero Suit beam + alt form (Brawl Paralyzer)
            if (args.Length >= 1 && args[0] == "-zsbrawl") { ZeroSuitBrawl.Run(args); return; } // Brawl Zero Suit Samus rig setup
            if (args.Length >= 1 && args[0] == "-brawlsndcheck") { BrawlSoundCheck.Run(args); return; } // Brawl Paralyzer sounds (clean-room F)
            if (args.Length >= 1 && args[0] == "-teamhittest") { TeamHitTest.Run(args); return; } // Friendly-fire hurt sound
            if (args.Length >= 1 && args[0] == "-noderefsnaptest") { NodeRefSnapTest.Run(args); return; } // joiner room part after a snap
            if (args.Length >= 2 && args[0] == "-tracevis") { TraceVisTool.Run(args); return; } // why a player went undrawn, from a replay
            if (args.Length >= 1 && args[0] == "-playersightprobe") { PlayerSightProbe.Run(args); return; } // players in plain sight the draw leaves out (bot match, every bot's view)
            if (args.Length >= 1 && args[0] == "-darksamustest") { DarkSamusTest.Run(args); return; }   // Dark Samus's native bodies (D14 hold)
            if (args.Length >= 1 && args[0] == "-armcannontest") { ArmCannonTest.Run(args); return; }   // first-person arm cannons cut from the native bodies
            if (args.Length >= 1 && args[0] == "-dronefxtest") { DroneFxTest.Run(args); return; }   // the Scout Drone's Prime 1 shot effects (BodyFx + RetroParticles)
            if (args.Length >= 1 && args[0] == "-dronesoundlist") { DroneSoundList.Run(args); return; }   // Prime drone sounds, all rendered for auditioning
            if (args.Length >= 2 && args[0] == "-movieframes") { HdMovieFrames.Run(args); return; }
            if (args.Length >= 2 && args[0] == "-hdrepose") { HdRepose.Run(args); return; }
            if (args.Length >= 2 && args[0] == "-riglook") { RigLook.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-animprobe") { AnimProbe.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-deathanim") { DeathAnimTest.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-ragdoll") { RagdollTest.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-ragdollvariety") { RagdollVarietyTest.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-ragdollair") { RagdollAirTest.Run(args); return; }   // mid-air deaths fall with gravity
            if (args.Length >= 1 && args[0] == "-fittedice") { FittedIceTest.Run(args); return; }   // fitted per-body ice: shell measure + per-body checks
            if (args.Length >= 1 && args[0] == "-animtest") { AnimTest.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-hdpose") { HdPoseProbe.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-hdrig") { HdRigTool.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-hdjoints") { HdRigTool.Joints(args); return; }
            if (args.Length >= 1 && args[0] == "-dsdump") { HdRigTool.DsDump(args); return; }
            if (args.Length >= 1 && args[0] == "-rigstudio") { RigStudio.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-posestudio") { PoseStudio.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-musicmakertest") { MusicMakerTest.Run(args); return; }   // music maker checks (md5 of vanilla songs, ...)
            if (args.Length >= 1 && args[0] == "-musicstudio") { MusicStudio.Run(args); return; }   // music maker studio page (docs/MUSIC_MAKER.md), port 8768
            if (args.Length >= 2 && args[0] == "-hdball") { HdBallLook.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-dsview") { DsView.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-rigscan") { RigScan.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-campaignmap") { CampaignMap.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-campaignsim") { CampaignSim.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-campaignsweep") { CampaignSim.Sweep(args); return; }
            if (args.Length >= 1 && args[0] == "-campaigndraw") { CampaignSim.Draw(args); return; }
            if (args.Length >= 1 && args[0] == "-campaignui") { CampaignSim.Ui(args); return; }
            if (args.Length >= 1 && args[0] == "-campaignscan") { CampaignScanTest.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-scanreach") { ScanReachTest.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-campaignencounters") { CampaignSim.Encounters(args); return; }
            if (args.Length >= 1 && args[0] == "-kandenhit") { CampaignSim.KandenHit(args); return; }
            if (args.Length >= 1 && args[0] == "-spiretrace") { SpireMeetingTrace.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-campaignsuit") { CampaignSim.Suit(args); return; }
            if (args.Length >= 1 && args[0] == "-campaignportal") { CampaignSim.Portal(args); return; }
            if (args.Length >= 1 && args[0] == "-campaigntp") { CampaignSim.ThirdPersonCheck(args); return; } // the third-person camera: doorways + true aim
            if (args.Length >= 1 && args[0] == "-tpperf") { CampaignSim.ThirdPersonPerf(args); return; } // what true aim + the camera-part walk cost
            if (args.Length >= 1 && args[0] == "-doorreopen") { CampaignSim.DoorReopen(args); return; }
            if (args.Length >= 1 && args[0] == "-campaignlock") { CampaignSim.LockReplay(args); return; }
            if (args.Length >= 1 && args[0] == "-fxscan") { CampaignSim.FxScan(args); return; }
            if (args.Length >= 1 && args[0] == "-fxpool") { CampaignSim.FxPool(args); return; }
            if (args.Length >= 1 && args[0] == "-bossfx") { CampaignSim.BossFx(args); return; }
            if (args.Length >= 1 && args[0] == "-roomentry") { CampaignSim.RoomEntry(args); return; }
            if (args.Length >= 1 && args[0] == "-bellcheck") { HolidayBellsTest.Run(args); return; } // holiday sleigh bells: campaign picks ring on the right ticks
            if (args.Length >= 1 && args[0] == "-holidayscan") { HolidayTool.Scan(args); return; } // holiday mode: vanilla snow placement + snow surfaces
            if (args.Length >= 1 && args[0] == "-hudviewtest") { HudViewTest.Run(args); return; } // HUD editor: the menu view with no map
            if (args.Length >= 1 && args[0] == "-menubellstest") { MenuBellsTest.Run(args); return; } // holiday: no sleigh bells in the menus (backdrop, HUD editor view)
            if (args.Length >= 2 && args[0] == "-bellloops") { BellLoopsCheck.Run(args); return; } // holiday: imported songs' loop starts + where their bells' beat 1 lands
            if (args.Length >= 1 && args[0] == "-holidayground") { HolidayGroundTool.Run(args); return; } // holiday ground snow: floor materials of snowy rooms
            if (args.Length >= 1 && args[0] == "-holidaylayers") { HolidayGroundTool.Layers(args); return; } // holiday ground snow: undrawn roof nodes per MP room
            if (args.Length >= 1 && args[0] == "-holidayprebuild") { HolidayGroundTool.Prebuild(args); return; } // holiday ground snow: every arena built ahead, timed
            if (args.Length >= 1 && args[0] == "-menushotstest") { MenuShotsTest.Run(args); return; } // menu backdrop: the owner's baked shots cover the pool, match the Odin file
            if (args.Length >= 1 && args[0] == "-backdropclocktest") { MenuBackdropClockTest.Run(args); return; } // menu backdrop: no match clock, so it never ends and freezes
            if (args.Length >= 1 && args[0] == "-holidaybackdroptest") { HolidayGroundTool.BackdropTest(args); return; } // holiday snow built on the menu backdrop's worker, not its first frame
            if (args.Length >= 1 && args[0] == "-holidaynosnowtest") { HolidayGroundTool.NoSnowTest(args); return; } // holiday: the menu backdrop's no-snow arena list matches the sky rule
            if (args.Length >= 1 && args[0] == "-holidaydump") { HolidayGroundTool.Dump(args); return; } // holiday ground snow: one room's build written out for a top-down picture
            if (args.Length >= 1 && args[0] == "-holidaysky") { HolidayGroundTool.Sky(args); return; } // holiday snow: a room's sky map as built, or every MP room's summary
            if (args.Length >= 1 && args[0] == "-holidayroof") { HolidayGroundTool.Roofs(args); return; } // holiday falling snow: a room's roof map, what tops each cell
            if (args.Length >= 1 && args[0] == "-holidaytris") { HolidayGroundTool.Tris(args); return; } // holiday snow: every room triangle in a box, drawn or not
            if (args.Length >= 1 && args[0] == "-holidaynodes") { HolidayGroundTool.Nodes(args); return; } // holiday snow: a room's node tree, which room part each sky node hangs under
            if (args.Length >= 1 && args[0] == "-holidayholes") { HolidayGroundTool.Holes(args); return; } // holiday snow: every sky-map hole in a drawn ceiling, its shaft walls
            if (args.Length >= 1 && args[0] == "-fxobjects") { CampaignSim.FxObjects(args); return; }
            if (args.Length >= 1 && args[0] == "-escapemusic") { CampaignSim.EscapeMusic(args); return; }
            if (args.Length >= 1 && args[0] == "-bossskip") { CampaignSim.BossSkipRun(args); return; }
            if (args.Length >= 1 && args[0] == "-endingtest") { CampaignSim.EndingTest(args); return; }
            if (args.Length >= 1 && args[0] == "-campaignspawn") { CampaignSim.SpawnTiming(args); return; }
            if (args.Length >= 1 && args[0] == "-landingcam") { CampaignSim.LandingCam(args); return; }
            if (args.Length >= 2 && args[0] == "-seattintspec") { Environment.Exit(SeatTintSpec.Run(args)); } // the HD hunters' coloured programs against the interpreter
            if (args.Length >= 1 && args[0] == "-suitspec") { CampaignSuitSpec.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-landingperf") { CampaignSim.LandingPerf(args); return; }
            if (args.Length >= 1 && args[0] == "-suitrow") { CampaignSim.SuitRow(args); return; }
            if (args.Length >= 1 && args[0] == "-trooperrow") { CampaignSim.TrooperRow(); return; }
            if (args.Length >= 1 && args[0] == "-filecolourrow") { CampaignSim.FileColourRow(); return; } // campaign pause FILE COLOUR (new-game colours)
            if (args.Length >= 1 && args[0] == "-syluxrow") { CampaignSim.SyluxRow(); return; }
            if (args.Length >= 1 && args[0] == "-darksamusrow") { CampaignSim.DarkSamusRow(); return; }
            if (args.Length >= 1 && args[0] == "-campaignhud") { CampaignSim.Hud(args); return; }
            if (args.Length >= 1 && args[0] == "-textcheck") { CampaignSim.TextCheck(args); return; } // every string through the HUD text code (issue 22 PT-BR)
            if (args.Length >= 1 && args[0] == "-huddialog") { CampaignSim.HudDialogs(args); return; }
            if (args.Length >= 1 && args[0] == "-dialogtouch") { CampaignSim.DialogTouch(args); return; }
            if (args.Length >= 1 && args[0] == "-menutapcheck") { MenuTapCheck.Run(args); return; }
            if (args.Length >= 2 && args[0] == "-menureusetest") { MenuReuseTest.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-songchecktest") { SongCheckTest.Run(); return; }
            if (args.Length >= 1 && args[0] == "-songbacktest") { SongBackTest.Run(); return; } // SONG LIST: back lands on the page and row you left
            if (args.Length >= 1 && args[0] == "-replayyouseattest") { ReplayYouSeatTest.Run(args); return; } // 12-11: REPLAYS' "you" seat: own vs shared (ReplayInfo.LocalSeat)
            if (args.Length >= 1 && args[0] == "-replayoldreleasetest") { ReplayOldReleaseTest.Run(args); return; } // 12-10: an older release's replay greyed out in REPLAYS (ReplayFile.SimSinceRelease)
            if (args.Length >= 1 && args[0] == "-songtabtest") { SongTabTest.Run(args); return; } // the music rows' and lobby selector's PLAYLIST / ALL tab
            if (args.Length >= 1 && args[0] == "-primehud") { PrimeHudTool.Run(args); return; } // Prime-style HUD (PlayerPrimeHud.cs)
            if (args.Length >= 1 && args[0] == "-wave1hud") { Wave1HudTool.Run(args); return; } // wave 1 HUD fixes, widescreen (Wave1HudTool.cs)
            if (args.Length >= 1 && args[0] == "-campaignship") { CampaignShipTest.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-traceshipsound") { TraceShipSoundTest.Run(args); return; } // crawl loop after boarding
            if (args.Length >= 1 && args[0] == "-tracefaultline") { TraceFaultLineTest.Run(args); return; } // Fault Line barrier + floor
            if (args.Length >= 1 && args[0] == "-cartsave") { CartSaveTool.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-gyrotest") { GyroTest.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-viewtest") { ViewTest.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-accuracy") { AccuracyTest.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-matchsim") { MatchSim.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-matchsweep") { MatchSim.Sweep(args); return; }
            if (args.Length >= 1 && args[0] == "-matcharenas") { MatchSim.Arenas(args); return; }
            if (args.Length >= 1 && args[0] == "-p8scoreboard") { P8ScoreboardTool.Run(args); return; } // Netcode P8: 5-8 row scoreboard pictures
            if (args.Length >= 1 && args[0] == "-introbanner") { IntroBannerTool.Run(args); return; } // F4: Echoes intro banner picture
            if (args.Length >= 1 && args[0] == "-blastersfxlevels") { BlasterSfxLevels.Run(args); return; } // F4: blaster hit sound level
            if (args.Length >= 1 && args[0] == "-trueefficiencytest") { TrueEfficiencyTest.Run(args); return; } // 12-12: RESULTS efficiency counts true hits (BeamShotCredit.cs)
            if (args.Length >= 2 && args[0] == "-botitemshuttest") { Environment.Exit(BotItemShutTest.Run(args)); } // Mining Plaza's shut gate rule in replay files
            if (args.Length >= 1 && args[0] == "-replaytest") { ReplayTest.Test(args); return; }
            if (args.Length >= 1 && args[0] == "-replayplay") { ReplayTest.PlayFile(args); return; }
            if (args.Length >= 1 && args[0] == "-replaycullprobe") { CullProbe.Run(args); return; } // aim view pop-in: pieces the turned view needs vs the draw list
            if (args.Length >= 1 && args[0] == "-replayportalprobe") { PortalProbe.Run(args); return; } // 11-28: room parts in view the portal walk left out (Quake map house)
            if (args.Length >= 1 && args[0] == "-replayhudseats") { ReplayTest.HudSeats(args); return; } // 11-22: a replay watched from each seat: turret text, mode score, dead view turn
            if (args.Length >= 1 && args[0] == "-replayevents") { ReplayTest.Events(args); return; } // hits, deaths, HUD messages, indicators
            if (args.Length >= 1 && args[0] == "-replayhpbox") { ReplayTest.HealthBox(args); return; } // opponent health box log
            if (args.Length >= 1 && args[0] == "-replaygrapple") { ReplayTest.GrappleTrace(args); return; } // Echoes grapple states + each pick
            if (args.Length >= 1 && args[0] == "-replaymatchtest") { ReplayTest.MatchTest(args); return; } // 12-06 [bot-match-test]: the match test on a replay (BotProbeMatchTest.cs)
            if (args.Length >= 1 && args[0] == "-drawskiptest") { ReplayTest.DrawSkipTest(args); return; } // 12-11: unseen steps' draw lists skipped = same pictures (ReplayTest.DrawSkip.cs)
            if (args.Length >= 1 && args[0] == "-replaysteptime") { ReplayTest.StepTime(args); return; } // 12-06: each step's parts timed (Renderer.HostStepTimer)
            if (args.Length >= 1 && args[0] == "-replaybotskf") { ReplayTest.BotTraceKeyframes(args); return; } // 11-06: -replaybots from a device's keyframes
            if (args.Length >= 1 && args[0] == "-replaybots") { ReplayTest.BotTrace(args); return; } // match review 11-04: bot positions + AI states over a stretch
            if (args.Length >= 1 && args[0] == "-replayseat") { ReplayTest.SeatTrace(args); return; } // 11-06: one seat (bot or person) + the Echoes turret over a stretch
            if (args.Length >= 1 && args[0] == "-gyroprobe") { GyroChamberProbe.Run(args); return; } // 12-01: Main Gyro Chamber replay positions/shots without the arena-file check
            if (args.Length >= 1 && args[0] == "-replayhazard") { ReplayTest.HazardTrace(args); return; } // 12-01: bots standing on lava / acid
            if (args.Length >= 1 && args[0] == "-replayweapons") { ReplayTest.WeaponTrace(args); return; } // 11-12: one seat's weapon, Omega slot, FIRE held
            if (args.Length >= 1 && args[0] == "-replaynetdump") { ReplayNetDump.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-replaymock") { ReplayMockTool.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-replaysound") { ReplaySoundCheck.Run(args); return; } // C2: replay menu sounds
            if (args.Length >= 1 && args[0] == "-matchfade") { MatchFadeCheck.Run(args); return; } // C1: match-start fade-in
            if (args.Length >= 1 && args[0] == "-ducktest") { DuckTest.Run(); return; } // C3: music ducking envelope
            if (args.Length >= 1 && args[0] == "-replaysweep") { ReplayTest.Sweep(args); return; }
            if (args.Length >= 1 && args[0] == "-drawinvariance") { ReplayTest.DrawInvariance(args); return; }
            if (args.Length >= 1 && args[0] == "-replaygolden") { if (args.Contains("prewarm")) { ToolPaths.UseDesktopExtraction(); SceneSetup.HostPrewarmHunterResources(); } ReplayTest.Golden(args.Where(a => a != "prewarm").ToArray()); return; } // prewarm: the menus' hunter prewarm first
            if (args.Length >= 1 && args[0] == "-hubselftest") { HubSelfTest.Run(); return; } // Gaming Hub: rank rule + content keys
            if (args.Length >= 1 && args[0] == "-hubresulttest") { HubResultTest.Run(); return; } // Hunter Hub: a served seat's character + alt form
            if (args.Length >= 1 && args[0] == "-modelread") { ModelReadTest.Run(args); return; } // the file readers' output, hashed
            if (args.Length >= 1 && args[0] == "-detmathtest") { DetMathTest.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-replayverify") { ReplayTest.Verify(args); return; }
            if (args.Length >= 1 && args[0] == "-replaynettest") { ReplayTest.NetTest(args); return; }
            if (args.Length >= 1 && args[0] == "-tpreplay") { ReplayTest.TrueAimTest(args); return; } // third-person true aim in replays (format 96)
            if (args.Length >= 1 && args[0] == "-tplan") { LanTrueAimTest.Host(args); return; } // third-person true aim in a LAN match (2 processes)
            if (args.Length >= 1 && args[0] == "-tplanjoin") { LanTrueAimTest.Join(args); return; } // (-tplan's guest)
            if (args.Length >= 1 && args[0] == "-replaysnaptest") { ReplayTest.SnapTest(args); return; } // T9 seek checkpoints
            if (args.Length >= 1 && args[0] == "-replaykeyframetest") { ReplayTest.KeyframeTest(args); return; } // thread B portable keyframes
            if (args.Length >= 1 && args[0] == "-replaydrawtest") { ReplayTest.DrawTest(args); return; } // FAST SEEK: the picture after a prepared keyframe
            if (args.Length >= 1 && args[0] == "-replaypreptest") { ReplayTest.PrepTest(args); return; } // thread B prepared keyframes (seek)
            if (args.Length >= 1 && args[0] == "-replaycliptest") { ReplayTest.ClipTest(args); return; } // replay clipping (issue 18)
            if (args.Length >= 1 && args[0] == "-replaydirectortest") { ReplayTest.DirectorTest(args); return; } // replay theater camera path (issue 18)
            if (args.Length >= 1 && args[0] == "-videoexporttest") { ReplayTest.VideoExportTest(args); return; } // replay video export (R7)
            if (args.Length >= 1 && args[0] == "-replayaftermatch") { ReplayTest.AfterMatchTest(args); return; } // thread B viewer after a played match
            if (args.Length >= 1 && args[0] == "-echoesarena") { EchoesArenaTool.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-spiderball") { SpiderBallTool.Run(args); return; } // docs/SPIDER_BALL.md dev check
            if (args.Length >= 1 && args[0] == "-grappledump") { GrappleDumpTool.Run(args); return; }   // docs/GRAPPLE.md G0/G1
            if (args.Length >= 1 && args[0] == "-echoesturret") { EchoesTurretTool.Run(args); return; } // Shooting Gallery turret (docs/SHOOTING_GALLERY_TURRET.md)
            if (args.Length >= 1 && args[0] == "-fharena") { FhArenaTool.Run(args); return; } // First Hunt arenas (FirstHuntArena)
            if (args.Length >= 1 && args[0] == "-fhgame") { FhGameTool.Run(args); return; } // the whole First Hunt game (FirstHuntGame)
            if (args.Length >= 1 && args[0] == "-primemusic") { PrimeMusicTool.Run(args); return; } // Prime games' music (docs/PRIME_MUSIC.md)
            if (args.Length >= 1 && args[0] == "-netloop") { MatchNetLoop.Host(args); return; }
            if (args.Length >= 1 && args[0] == "-netclient") { MatchNetLoop.Client(args); return; }
            if (args.Length >= 1 && args[0] == "-lantest") { MatchNetLoop.LanTest(args); return; }
            if (args.Length >= 1 && args[0] == "-lanpausetest") { LanPauseTest.Run(); return; } // (host pause keeps a LAN match, 2026-10-11)
            if (args.Length >= 1 && args[0] == "-lanagaintest") { LanAgainTest.Run(); return; } // (host + join twice in one process, release 0.2.0)
            if (args.Length >= 1 && args[0] == "-lanrulestest") { LanRulesEditTest.Run(); return; } // (host edits rules with a joiner in, 2026-11-15)
            if (args.Length >= 1 && args[0] == "-lanreplayholdtest") { LanReplayHoldTest.Run(); return; } // (LAN guest's replay after both quit at once, 2026-11-22)
            if (args.Length >= 1 && args[0] == "-latearenatest") { LateArenaTest.Run(); return; } // (Stasis Bunker hotfix: older LAN joiners, no ROM)
            if (args.Length >= 1 && args[0] == "-lanjoin") { MatchNetLoop.LanJoin(args); return; }
            if (args.Length >= 1 && args[0] == "-onlinetest") { OnlineMatchTool.Test(args); return; }
            if (args.Length >= 1 && args[0] == "-signtest") { SignTest.Run(args); return; } // Wine login: managed P-256 signature, live login
            if (args.Length >= 1 && args[0] == "-netlobbytest") { NetLobbyTest.Run(args); return; } // Online play menus: lobby protocol 4, no ROM
            // ONLINE PLAY's menus (OnlineMenuTool.cs): sample renders, the live join test, a PC host
            if (args.Length >= 1 && args[0] == "-onlinemenu") { OnlineMenuTool.Preview(args); return; }
            if (args.Length >= 1 && args[0] == "-onlineresultsshots") { OnlineMenuTool.ResultsShots(args); return; } // ADD FRIEND on RESULTS, every look
            if (args.Length >= 1 && args[0] == "-footertaptest") { FooterTapTool.Test(args); return; } // Options footer links
            if (args.Length >= 1 && args[0] == "-chattest") { ChatTool.Test(args); return; } // (Social O7: ChatTool.cs)
            if (args.Length >= 1 && args[0] == "-onlinemenutest") { OnlineMenuTool.Test(args); return; }
            if (args.Length >= 1 && args[0] == "-onlinehostleaveagain") { OnlineHostLeaveTool.Test(args); return; } // (release 0.2.0 F1)
            if (args.Length >= 1 && args[0] == "-onlineinvitegrow") { OnlineMatchTool.InviteGrowTest(args); return; } // (invited player grows a full game, 11-22)
            if (args.Length >= 1 && args[0] == "-onlinehost") { OnlineMenuTool.Host(args); return; }
            if (args.Length >= 1 && args[0] == "-onlinecreatetest") { OnlineMenuTool.CreateTest(args); return; }
            if (args.Length >= 1 && args[0] == "-migratemenutest") { MigrateMenuTool.Test(args); return; }
            if (args.Length >= 1 && args[0] == "-onlinefriendstest") { OnlineMenuTool.FriendsTest(args); return; }
            if (args.Length >= 1 && args[0] == "-onlinehubtest") { OnlineMenuTool.HubTest(args); return; }
            if (args.Length >= 1 && args[0] == "-onlinereconnecttest") { OnlineReconnectTool.Test(args); return; } // (0.10.3: hub auto-reconnect + restart notice)
            if (args.Length >= 1 && args[0] == "-onlinefloodtest") { OnlineReconnectTool.FloodTest(args); return; } // (0.10.3: the request flood limit from outside)
            if (args.Length >= 1 && args[0] == "-onlinerecordtest") { OnlineRecordTool.Test(args); return; } // (T3: head to head on the server)
            if (args.Length >= 1 && args[0] == "-onlinejoin") { OnlineMatchTool.Join(args); return; }
            if (args.Length >= 1 && args[0] == "-turntest") { TurnTestServer.Test(); return; } // O5 TURN client vs a local TURN server
            if (args.Length >= 1 && args[0] == "-voicetest") { VoiceTest.Run(args); return; } // O8 voice chat: codec, jitter, policy, PTT
            // FIND GAME (Social track O6, FindGameTool.cs): sample renders, four devices through the queue, the menus' search
            if (args.Length >= 1 && args[0] == "-findgamemenu") { FindGameTool.Preview(args); return; }
            if (args.Length >= 1 && args[0] == "-findgametest") { FindGameTool.Test(args); return; }
            if (args.Length >= 1 && args[0] == "-findgamejoin") { FindGameTool.Join(args); return; }
            if (args.Length >= 1 && args[0] == "-findgamemenutest") { FindGameTool.MenuTest(args); return; }
            if (args.Length >= 1 && args[0] == "-bombdoors") { BombDoorAudit.Run(args); return; }
            if (args.Length >= 3 && args[0] == "-campaigndoorprobe") { CampaignDoorProbe.Run(args); return; }
            if (args.Length >= 2 && args[0] == "-campaignmsgscan") { CampaignDoorProbe.MessageScan(args); return; }
            if (args.Length >= 3 && args[0] == "-campaigndoorcheck") { CampaignDoorProbe.DoorCheck(args); return; }
            if (args.Length >= 1 && args[0] == "-movietest") { MovieTest.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-audiolevels") { AudioLevels.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-guntest") { GunTest.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-importcheck") { ImportCheck.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-upgradetest") { UpgradeTest.Run(args); return; }   // imports of the last release still work
            if (args.Length >= 3 && args[0] == "-discbanner") { Environment.Exit(BannerTool.Run(args)); }   // a disc's own title picture (IMPORT GAMES' card)
            if (args.Length >= 1 && args[0] == "-beyondbody") { BeyondBodyCheck.Run(args); return; }   // Prime 4 native body (CR6 Beyond)
            if (args.Length >= 1 && args[0] == "-releasegatestest") { Environment.Exit(ReleaseGatesTest.Run(args)); }   // next release's public-build exclusions
            if (args.Length >= 1 && args[0] == "-importedcontenttest") { Environment.Exit(ImportedContentTest.Run(args)); }   // ship-safe gate (docs/SHIP_SAFE_AUDIT_2026-10-10.md)
            if (args.Length >= 1 && args[0] == "-recipecheck") { Environment.Exit(RecipeCheck.Run(args)); }   // recipe lint
            if (args.Length >= 1 && args[0] == "-importeditions") { Environment.Exit(ImportEditions.Run(args)); }   // a game from another disc (Import/Editions.cs)
            if (args.Length >= 1 && args[0] == "-ziptest") { Environment.Exit(ZipDiscTest.Run(args)); }   // a disc inside a .zip reads like the plain image (Import/Disc/ZipDisc.cs)
            if (args.Length >= 2 && args[0] == "-feprobe") { FrontendProbe.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-fedump") { FrontendTool.Dump(args); return; }
            if (args.Length >= 2 && args[0] == "-ferender") { FrontendTool.Render(args); return; }
            if (args.Length >= 1 && args[0] == "-startjsontest") { StartJsonTest.Run(args); return; }
            if (args.Length >= 3 && args[0] == "-menupagestest") { MenuPagesTest.Run(args); return; }
            if (args.Length >= 2 && args[0] == "-fecanvas") { FrontendTool.Canvas(args); return; }
            if (args.Length >= 1 && args[0] == "-feflow") { FrontendTool.Flow(args); return; }
            if (args.Length >= 1 && args[0] == "-felayouts") { FrontendTool.Layouts(); return; }
            if (args.Length >= 1 && args[0] == "-licensequit") { LicenseQuitTest.Run(); return; } // the Hunter License quit penalty
            if (args.Length >= 1 && args[0] == "-licensesign") { LicenseSignatureTest.Run(); return; } // the signed hunter_license.json
            if (args.Length >= 1 && args[0] == "-profilepacktest") { ProfilePackTest.Run(); return; } // the .shprofile file (PROFILE_SYNC Phase 1)
            if (args.Length >= 1 && args[0] == "-cloudsavetest") { CloudSaveTest.Run(args); return; } // CLOUD SAVE (PROFILE_SYNC Phase 2)
            if (args.Length >= 1 && args[0] == "-restorelicensetest") { RestoreLicenseTest.Run(); return; } // after RESTORE: the online card onto this license (PROFILE_SYNC Phase 0)
            if (args.Length >= 1 && args[0] == "-serverranktest") { ServerRankTest.Run(args); return; } // the online rank owned by the server (PROFILE_SYNC Phase 3)
            if (args.Length >= 1 && args[0] == "-signedresulttest") { SignedResultTest.Run(args); return; } // signed match results, the swap and the hub (PROFILE_SYNC §19)
            if (args.Length >= 1 && args[0] == "-mpmenu") { MultiplayerMenuTool.Run(args); return; } // Vanilla multiplayer menu
            if (args.Length >= 1 && args[0] == "-extrarules") { ExtraRulesTest.Run(args); return; } // Extra pickups + Extra characters rules
            if (args.Length >= 1 && args[0] == "-culturetest") { CultureTest.Run(); return; } // non-invariant locales (Realme crash log, 2026-10-16)
            if (args.Length >= 1 && args[0] == "-updatelaunchtest") { UpdateLaunchTest.Run(args); return; } // launch update check (Update checker, 2026-10-11)
            if (args.Length >= 1 && args[0] == "-pickertest") { PickerTest.Run(args); return; } // Character + skin picker (D9)
            if (args.Length >= 1 && args[0] == "-sectionrowstest") { SectionRowsTest.Run(args); return; } // section pages keep their rows on moves / drags (12-07)
            if (args.Length >= 1 && args[0] == "-hintdump") { HintDumpTool.Run(args); return; } // F2: every settings value's hint
            if (args.Length >= 1 && args[0] == "-bootskip") { BootSkipTest.Run(args); return; } // STARTUP skip settings
            if (args.Length >= 1 && args[0] == "-dmgind") { DamageIndicatorTool.Run(args); return; } // damage direction indicator (DamageIndicatorTool.cs)
            if (args.Length >= 1 && args[0] == "-enemyplacetest") { EnemyPlaceTest.Run(args); return; } // Hard Mode enemy placement (EnemyPlaceTest.cs)
            if (args.Length >= 1 && args[0] == "-fsmdump") { FsmDumpTool.Run(args); return; } // Retro AI state machines (FsmDumpTool.cs)
            if (args.Length >= 1 && args[0] == "-splintertest") { SplinterTest.Run(args); return; } // Echoes enemy pilot: Splinter (SplinterTest.cs)
            if (args.Length >= 1 && args[0] == "-mp1scly") { Mp1SclyTool.Run(args); return; } // Prime 1 room scripts census (Mp1SclyTool.cs)
            if (args.Length >= 1 && args[0] == "-mp3scly") { Mp3SclyTool.Run(args); return; } // Corruption room scripts (Mp3SclyTool.cs)
            if (args.Length >= 1 && args[0] == "-moduleindex") { ModuleIndexTool.Run(args); return; } // RSO/REL module symbol index (ModuleIndexTool.cs)
            if (args.Length >= 2 && args[0] == "-fesaves") { FrontendTool.Saves(args); return; }
            if (args.Length >= 1 && args[0] == "-feship") { FrontendTool.Ship(args); return; }
            if (args.Length >= 1 && args[0] == "-feshipweapon") { ShipWeaponTest.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-fecockpitjets") { CockpitJetsTest.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-fegrooves") { FrontendGrooves.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-femenusamus") { MenuSamusTool.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-standinpics") { StandinPicturesTool.Run(args); return; } // stand-in character pictures (StandinPictures)
            if (args.Length >= 1 && args[0] == "-guardianskins") { GuardianSkinsTool.Run(args); return; } // story Guardians: weapons + the 6 recolours drawn
            if (args.Length >= 1 && args[0] == "-portraits") { PortraitTool.Run(args); return; } // HUD hunter portraits (custom characters' pictures)
            if (args.Length >= 1 && args[0] == "-badgecolours") { BadgeColoursTool.Run(args); return; } // every hunter x 8 lobby colours + auto badge pairs (badge eyedropper page)
            if (args.Length >= 1 && args[0] == "-menuartds") { MenuArtDsTool.Run(args); return; } // menu art from the DS bodies (StandinPictures.MenuArt)
            if (args.Length >= 1 && args[0] == "-febrief") { FrontendTool.Brief(args); return; }
            if (args.Length >= 1 && args[0] == "-feplanet") { FrontendTool.Planet(args); return; }
            if (args.Length >= 1 && args[0] == "-feredraw") { FrontendTool.Redraw(args); return; }
            if (args.Length >= 1 && args[0] == "-fecockpit") { FrontendTool.Cockpit(args); return; }
            if (args.Length >= 1 && args[0] == "-femap") { MapTool.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-primemap") { PrimeMapTool.Run(args); return; }
            if (args.Length >= 1 && args[0] == "-femaptrack") { CampaignSim.MapTrack(args); return; }
            if (args.Length >= 2 && args[0] == "-sndtrace") { SoundTrace.Run(args); return; }
            if (args.Length >= 2 && args[0] == "-sndpages") { SoundTrace.Pages(args); return; }
            if (args.Length >= 1 && args[0] == "-sndecho") { SoundTrace.Echo(args); return; }
            if (args.Length >= 1 && args[0] == "-pistoncave") { PistonCaveTest.Run(args); return; } // Piston Cave piston snag + sounds
            if (args.Length >= 2 && args[0] == "-switchtest") { SwitchTest.Run(args); return; } // clean-room Switch .nsp/.xci reader (Import/Switch)
            if (CheckSetup(args))
            {
                return;
            }
            IReadOnlyList<Argument> arguments = ParseArguments(args);
            if (arguments.Count == 0)
            {
                //using var renderer = new RenderWindow();
                //renderer.AddRoom("MP3 PROVING GROUND");
                //renderer.AddModel("Crate01");
                //renderer.Run();
                Menu.ShowMenuPrompts();
            }
            else if (arguments.Any(a => a.Name == "setup"))
            {
                foreach (string path in Directory.EnumerateFiles(Paths.Combine(Paths.FileSystem, "archives")))
                {
                    Read.ExtractArchive(Path.GetFileNameWithoutExtension(path));
                }
            }
            else if (TryGetString(arguments, "export", "e", out string? exportValue))
            {
                if (exportValue.ToLower() == "layer2d")
                {
                    Images.ExportHudLayers();
                }
                else if (exportValue.ToLower() == "object2d")
                {
                    Images.ExportHudObjects();
                }
                else if (exportValue.ToLower() == "sfx")
                {
                    SoundRead.ExportSamples();
                }
                else if (exportValue.ToLower() == "wfs")
                {
                    SoundRead.ExportWfsSamples();
                }
                else if (exportValue.ToLower() == "strm")
                {
                    SoundRead.ExportStreams();
                }
                else if (exportValue.ToLower() == "fhsfx")
                {
                    SoundRead.ExportAllFh();
                }
                else if (exportValue.ToLower() == "movie")
                {
                    TryGetArgument(arguments, "export", "e", out Argument? exportArgument);
                    if (exportArgument!.Value.ValueTwo != null)
                    {
                        Formats.VxDecoder.Instance1.Export(exportArgument!.Value.ValueTwo).GetAwaiter().GetResult();
                    }
                    else
                    {
                        Formats.VxDecoder.Instance1.ExportAll().GetAwaiter().GetResult();
                    }
                }
                else
                {
                    bool firstHunt = arguments.Any(a => a.Name == "fh");
                    Read.ReadAndExport(exportValue, firstHunt);
                }
            }
            else if (TryGetString(arguments, "extract", "x", out string? extractValue))
            {
                Read.ExtractArchive(extractValue);
            }
            else
            {
                var rooms = new List<string>();
                var models = new List<(string, int)>();
                GameMode mode = GameMode.None;
                int playerCount = 0;
                BossFlags bossFlags = BossFlags.None;
                int nodeLayerMask = 0;
                int entityLayerId = -1;
                if (TryGetInt(arguments, "room", "r", out int roomId))
                {
                    RoomMetadata? meta = Metadata.GetRoomById(roomId);
                    if (meta == null)
                    {
                        Exit();
                    }
                    rooms.Add(meta.Name);
                }
                else if (TryGetString(arguments, "room", "r", out string? roomName))
                {
                    rooms.Add(roomName);
                }
                if (TryGetInt(arguments, "mode", "g", out int modeValue))
                {
                    mode = (GameMode)modeValue;
                }
                if (TryGetInt(arguments, "players", "p", out int playerValue))
                {
                    playerCount = playerValue;
                }
                if (TryGetInt(arguments, "boss", "b", out int bossValue))
                {
                    bossFlags = (BossFlags)bossValue;
                }
                if (TryGetInt(arguments, "node", "n", out int nodeValue))
                {
                    nodeLayerMask = nodeValue;
                }
                if (TryGetInt(arguments, "entity", "l", out int entityValue))
                {
                    entityLayerId = entityValue;
                }
                foreach ((string, int) pair in GetPairs(arguments, "model", "m"))
                {
                    models.Add(pair);
                }
                if (rooms.Count > 1 || (rooms.Count == 0 && models.Count == 0))
                {
                    Exit();
                }
                using var renderer = new RenderWindow();
                foreach (string room in rooms)
                {
                    renderer.AddRoom(room, mode, playerCount, bossFlags, nodeLayerMask, entityLayerId);
                }
                bool firstHunt = arguments.Any(a => a.Name == "fh");
                foreach ((string model, int recolor) in models)
                {
                    renderer.AddModel(model, recolor, firstHunt);
                }
                renderer.Run();
            }
        }

        private static bool CheckSetup(string[] args)
        {
            if (File.Exists("paths.txt") && !CheckVersion())
            {
                Console.WriteLine("Your paths.txt file is not compatible with this version of MphRead and needs to be recreated.");
                Console.WriteLine("It is recommended that you delete the file as well as any extracted game files, " +
                    "then perform setup again.");
                Console.WriteLine();
                Console.WriteLine("Press any key to exit...");
                Console.ReadKey();
                return true;
            }
            if (args.Length == 1 && !args[0].StartsWith('-') && File.Exists(args[0]))
            {
                Extract.Setup(args[0]);
                return true;
            }
            if (!File.Exists("paths.txt"))
            {
                Console.WriteLine("Could not find the paths.txt file.");
                Console.WriteLine("You may need to perform first-time setup by dragging a ROM onto the MphRead executable.");
                Console.WriteLine();
                Console.WriteLine("Press any key to exit...");
                Console.ReadKey();
                return true;
            }
            Paths.UpdatePaths();
            Paths.ChooseMphPath();
            Paths.ChooseFhPath();
            return false;
        }

        private static bool CheckVersion()
        {
            string text = File.ReadAllText("paths.txt").Split('\n')[0].Trim();
            if (Version.TryParse(text, out Version? extractVersion))
            {
                return extractVersion >= _minExtractVersion;
            }
            return false;
        }

        private readonly struct Argument
        {
            public readonly string Name;
            public readonly string? ValueOne;
            public readonly string? ValueTwo;

            public Argument(string name, string? valueOne, string? valueTwo = null)
            {
                Name = name;
                ValueOne = valueOne;
                ValueTwo = valueTwo;
            }
        }

        private static IEnumerable<(string, int)> GetPairs(IEnumerable<Argument> arguments, string fullName, string shortName)
        {
            foreach (Argument argument in arguments.Where(a => a.Name == fullName || a.Name == shortName))
            {
                if (argument.ValueOne != null)
                {
                    Int32.TryParse(argument.ValueTwo, out int valueTwo);
                    yield return (argument.ValueOne, valueTwo);
                }
            }
        }

        private static bool TryGetArgument(IEnumerable<Argument> arguments, string fullName, string shortName,
            [NotNullWhen(true)] out Argument? argument)
        {
            IEnumerable<Argument> matches = arguments.Where(a => a.Name == fullName || a.Name == shortName);
            if (matches.Any())
            {
                argument = matches.First();
                return true;
            }
            argument = null;
            return false;
        }

        private static bool TryGetString(IEnumerable<Argument> arguments, string fullName, string shortName,
            [NotNullWhen(true)] out string? value)
        {
            if (TryGetArgument(arguments, fullName, shortName, out Argument? argument) && argument.Value.ValueOne != null)
            {
                value = argument.Value.ValueOne;
                return true;
            }
            value = null;
            return false;
        }

        private static bool TryGetInt(IEnumerable<Argument> arguments, string fullName, string shortName,
            out int value)
        {
            if (TryGetString(arguments, fullName, shortName, out string? stringValue))
            {
                if (Int32.TryParse(stringValue, out int intValue))
                {
                    value = intValue;
                    return true;
                }
            }
            value = 0;
            return false;
        }

        private static IReadOnlyList<Argument> ParseArguments(string[] args)
        {
            var arguments = new List<Argument>();
            if (args != null)
            {
                for (int i = 0; i < args.Length; i++)
                {
                    string arg = args[i];
                    if (arg.StartsWith('-') && arg.Length > 1)
                    {
                        arg = arg[1..];
                        if (i == args.Length - 1)
                        {
                            arguments.Add(new Argument(arg, null));
                        }
                        else
                        {
                            string valueOne = args[i + 1];
                            if (valueOne.StartsWith('-'))
                            {
                                arguments.Add(new Argument(arg, null));
                            }
                            else
                            {
                                string? valueTwo = null;
                                if (i < args.Length - 2 && !args[i + 2].StartsWith('-'))
                                {
                                    valueTwo = args[i + 2];
                                    i++;
                                }
                                arguments.Add(new Argument(arg, valueOne, valueTwo));
                                i++;
                            }
                        }
                    }
                }
            }
            return arguments;
        }

        [DoesNotReturn]
        private static void Exit()
        {
            Nop();
            Console.WriteLine("MphRead usage:");
            Console.WriteLine("    -room <room_name -or- room_id>");
            Console.WriteLine("    -model <model_name> [recolor_index]");
            Console.WriteLine("At most one room may be specified. Any number of models may be specified.");
            Console.WriteLine("To load First Hunt models, include -fh in the argument list.");
            Console.WriteLine("Available room options: -mode, -players, -boss, -node, -entity");
            Console.WriteLine("- or -");
            Console.WriteLine("    -extract <archive_path>");
            Console.WriteLine("If the target archive is LZ10-compressed, it will be decompressed.");
            Console.WriteLine("- or -");
            Console.WriteLine("    -export <target_name>");
            Console.WriteLine("The export target may be a model or room name.");
            Environment.Exit(1);
        }

        private static void Nop() { }
    }
}
