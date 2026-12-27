using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using MphRead;
using MphRead.Entities;
using OpenTK.Mathematics;

namespace MphRecomp.Campaign
{
    // The hunters' Brawl trophies on the credited Garry's Mod pack's skeletons (bodies/SSBB<Hunter>, written by Tools -hdbody:
    // Lemurfot's "Metroid Prime Hunters - Hunter Model Pack" rig, weights and A-pose shape with the trophy's own materials;
    // docs/CREDITS.md). One entry per hunter: the pack's models are ragdolls with no clips, so every move is the vanilla
    // hunter's DS clip put on the skeleton at load (DsRetarget, from the player's own MPH ROM). Bones the map leaves out ride
    // their parents. The retargeted stand floats a little above the bind's feet, so the body is drawn lower by its standing
    // idle's lowest point (Lift). Kanden came first (KandenBrawlBody, owner 2026-12-17 "build it now so I can test it on the
    // Odin"); this is his clip map made per hunter.
    public static class HdTrophyBody
    {
        public const string Ds = "ds:";
        public const string B = "ValveBiped.Bip01_";

        // Skin: the body folder and skin id; Game: body.cfg's "game" line; TorsoRoot: the lowest spine bone (the upper body's
        // clips and the aim turn start there); Tunable: the bones the viewer's pose tuner offers (names without the prefix);
        // NoRagdoll: mapped bones the ragdoll leaves to their parents
        public sealed record Entry(Hunter Hunter, string Skin, string Game, DsRetarget.Spec Spec, string TorsoRoot, string[] Tunable, string[] NoRagdoll)
        {
            public float Tilt(string bone) => (Spec.Turns ?? Array.Empty<(string, float, float, float)>()).Where(t => t.Item1 == B + bone).Select(t => t.Item2).FirstOrDefault();
            // the bones whose place the viewer's pose tuner moves too ("<bone> up" and "<bone> out", in cm; Spec.Moves): Trace's
            // floating head (owner 2026-12-18: "make it so i can adjust the position like y and z" ... "of the head specifically")
            public string[] MoveTunable { get; init; } = Array.Empty<string>();
            // drawn this much taller than the outline match with vanilla (-hdbody writes body.cfg's height / Taller): the owner's
            // size by eye (Sylux 12-18: "seems possible hes just a touch too short too")
            public float Taller { get; init; } = 1;
            public string[] TuneKeys => Tunable.Concat(MoveTunable.SelectMany(b => new[] { b + " up", b + " out" })).ToArray();
            // a tuner key's value: a tilt in degrees, or for "<bone> up|out" the Spec's move in cm (up = +Y, out = forward = +Z in the bind)
            public float TuneValue(string key) => key.Split(' ') is { Length: 2 } p
                ? (Spec.Moves ?? Array.Empty<(string, float, float, float)>()).Where(t => t.Item1 == B + p[0]).Select(t => p[1] == "up" ? t.Item3 * 100 : t.Item4 * 100).FirstOrDefault()
                : Tilt(key);
        }

        public static readonly Entry Kanden = new(Hunter.Kanden, "SSBBKanden", KandenBrawlBody.Game, KandenBrawlBody.Spec, B + "Spine",
            KandenBrawlBody.Tunable, new[] { B + "Neck1" });

        // Noxus (18 bones; no hands, and his lower leg is two bones where the DS model has one: Knee -> Calf -> Foot against
        // L_knee -> L_ankle, so the knee bone is laid on the DS knee-to-ankle line through to the foot and the calf rides it).
        // The DS model has no Pelvis bone: its hips and spine hang off Skeleton_Root, which carries the body's travel.
        // No Turns yet: the owner has not judged his stance (the viewer's pose tuner offers the four bones below)
        public static readonly Entry Noxus = new(Hunter.Noxus, "SSBBNoxus", "ssbb-trophy-noxus", new DsRetarget.Spec(Hunter.Noxus,
            new (string, string, string?, string?)[]
            {
                (B + "Pelvis", "Skeleton_Root", "", ""), (B + "Spine", "Spine_1", B + "L_UpperArm+" + B + "R_UpperArm", "L_shoulder+R_shoulder"),
                (B + "Spine1", "Spine_2", null, null), (B + "Neck1", "Neck_1", null, null), (B + "Head1", "Head_1", null, null),
                (B + "L_UpperArm", "L_shoulder", B + "L_Forearm", "L_elbow"), (B + "L_Forearm", "L_elbow", null, null),
                (B + "R_UpperArm", "R_shoulder", B + "R_Forearm", "R_elbow"), (B + "R_Forearm", "R_elbow", null, null),
                (B + "L_Thigh", "L_hip", "Knee_L", "L_knee"), ("Knee_L", "L_knee", B + "L_Foot", "L_ankle"), (B + "L_Foot", "L_ankle", "", ""),
                (B + "R_Thigh", "R_hip", "Knee_R", "R_knee"), ("Knee_R", "R_knee", B + "R_Foot", "R_ankle"), (B + "R_Foot", "R_ankle", "", ""),
            },
            new[] { (B + "Pelvis", "Skeleton_Root") },
            (B + "L_Thigh", "Knee_L", B + "L_Foot"), Ds,
            // his forearms: the DS model ends at the elbows (the blade and the gun are the elbow bones' own shapes), so
            // there is no joint to aim them at and under the upper arms' correction they pointed ~80 degrees off vanilla's.
            // These turns lay each forearm's line (joint -> the middle of what it carries) on vanilla's in the DS rest,
            // measured by `-hdbody ... --limbs` (88.7 and 76.4 degrees before)
            Turns: new[] { (B + "Spine", -5f, -2f, 3f), (B + "Spine1", -9f, -1f, 1f), (B + "Neck1", -13f, -6.5f, 8f), (B + "Head1", -23.4f, 2.5f, -7.5f),
                (B + "L_UpperArm", 0f, -6f, -2f), (B + "L_Forearm", -72.3f, -58.4f, 20.1f), (B + "R_UpperArm", -8.5f, -2f, 0f), (B + "R_Forearm", -60.8f, 6.4f, -29.5f),
                (B + "L_Foot", -3f, 10f, 11f), (B + "R_Foot", 16f, -34f, -24f) }),
            B + "Spine", new[] { "Spine", "Spine1", "Neck1", "Head1" }, Array.Empty<string>());

        // Trace (14 bones: one torso bone, no neck; one arm ends in a hand (R_Hand), the other has none). Written with the trophy's
        // own sides, each arm on the DS arm of the same side (owner 12-17, final: "i want it not flipped"; vc 1020 was the mirror
        // image, hd_hunters hunters.py `mirror`). The DS model has no Pelvis (mover = Skeleton_Root). The one torso bone takes
        // Spine_2, the DS bone his chest and horns ride (its turn includes Spine_1's), laid on the line to the shoulders. The
        // forearms end the DS arms (gun, blade) as Noxus's do. The pack's lower leg is two bones, a short hook from the knee
        // (Calf) and the whole shin to the ground (Foot) with no joint at the ground to aim at: the calf rides the DS knee
        // and its turn is fitted (`--fitturns`), the foot rides the calf
        public static readonly Entry Trace = new(Hunter.Trace, "SSBBTrace", "ssbb-trophy-trace", new DsRetarget.Spec(Hunter.Trace,
            new (string, string, string?, string?)[]
            {
                (B + "Pelvis", "Skeleton_Root", "", ""), (B + "Spine1", "Spine_2", B + "L_UpperArm+" + B + "R_UpperArm", "L_shoulder+R_shoulder"),
                (B + "Head1", "Head_1", null, null),
                (B + "L_UpperArm", "L_shoulder", B + "L_Forearm", "L_elbow"), (B + "L_Forearm", "L_elbow", null, null),
                (B + "R_UpperArm", "R_shoulder", B + "R_Forearm", "R_elbow"), (B + "R_Forearm", "R_elbow", null, null),
                (B + "L_Thigh", "L_hip", B + "L_Calf", "L_knee"), (B + "L_Calf", "L_knee", null, null),
                (B + "R_Thigh", "R_hip", B + "R_Calf", "R_knee"), (B + "R_Calf", "R_knee", null, null),
            },
            new[] { (B + "Pelvis", "Skeleton_Root") },
            (B + "L_Thigh", B + "L_Calf", B + "L_Foot"), Ds,
            // the posture fit from no turns (`--fitturns "L_Calf,R_Calf,Spine1,Spine1!,Head1~,L_UpperArm>L_Forearm,R_UpperArm>R_Forearm"`):
            // legs first (they set where the feet meet the floor); the torso straightened (it leaned 3.2 degrees to a side); the
            // head spike (the pack's Head1 is only the spike on top) kept as the trophy carries it on the torso, not fitted on
            // vanilla's head (that tipped it 67 degrees forward: owner 12-17 "his head is tilted down ... like hes looking
            // down"); each arm laid as one piece with the mod's own elbow bend (a fitted forearm folded the blade arm's elbow:
            // "the long arm is bent and warped"). Then (owner on vc 1021: "a compromise between now and vanilla positioning ... the
            // head needs to be floating out from the body a little more") the head moved out in the body text (hunters.py `shift`),
            // its turn set halfway between the fit above (9) and a fit on vanilla's head alone (12.7), and the arms fitted again.
            // Then (owner on vc 1022: "i tilted the spine a bit please make that change ... line up the floating position with the
            // vanilla model") the torso's forward tilt is the owner's own from the viewer's pose tuner (10.9 - 15 = -4.1), the
            // head's `shift` lines the middle of the whole head (Spine1 + Head1) up with vanilla's to within 1.5 cm (KandenProof
            // "head middle"), and the arms fitted again on that. Then (owner on vc 1023: "i undid the tilt change ... the head is still
            // not far enough away from his body ... it basically just needs to move out straight further", tilt picked -14 as on
            // the viewer's screen) the torso tilt is -14.1 and the head moved straight forward at the height the owner saw, until
            // its front-most point reaches vanilla's (55.7 against 55.2 cm), and the arms fitted again
            // Then (owner on vc 1024: "a back or spine bone that is arched or hunched too far forward ... position everything
            // more like vanilla") measured part by part in the idle: his back piece (Pelvis skin, the hip spikes) sat 8 cm behind
            // and 6 cm above vanilla's and the chest 14 cm ahead, the torso leaning 66 degrees from upright against vanilla's 41;
            // the back piece slid under the chest (hunters.py `skinshift`), the gun arm's shoulder set back up (it had gone down
            // with the chest; this torso bone aims at the shoulders' middle, so the chest shift was taken back by what that re-aim
            // moved the head), the head kept where the owner left it (within 1 cm), the arms fitted again
            // vc 1026 (owner on vc 1025: "much better, the head still needs to come out more. i also made tils changes", viewer
            // "Spine1 -24"): Spine1 -24.1, the head moved 10 cm further straight out (front 61.5 cm against vanilla's 55.2), arms fitted again
            Turns: new[] { (B + "Spine1", -24.1f, -2.2f, 2.1f), (B + "L_Calf", 0.5f, 2.5f, 8f), (B + "R_Calf", 7.5f, 18f, 9f), (B + "Head1", -15f, 0f, 0f),
                (B + "L_UpperArm", -21f, -15.5f, 10f), (B + "L_Forearm", -2.8f, -6.6f, -0.7f), (B + "R_UpperArm", -34f, -30f, 24f), (B + "R_Forearm", -0.6f, -0.8f, 0.5f) },
            // vc 1027: the head alone moved, the chest back where vc 1025 had it (vc 1026 had moved the whole chest 10 cm out
            // with it; owner on vc 1026: "its still very clearly not floating and seperated from the body like vanilla ... of
            // the head specifically"): his head is its own piece of the mesh on Head1, set 10 cm out to start; the owner sets it
            // in the viewer ("Head1 up" / "Head1 out", cm); vc 1028: the owner's settings (owner: "i set it, take the numbers off
            // the screen": "Spine1 -24  Head1 -15  Head1 up 2cm  Head1 out 12cm")
            Moves: new[] { (B + "Head1", 0f, 0.02f, 0.12f) }),
            B + "Spine1", new[] { "Spine1", "Head1" }, Array.Empty<string>()) { MoveTunable = new[] { "Head1" } };

        // Weavel (48 bones: pelvis, two spine bones, head with a two-bone hair tail, five-finger hands). Not mirrored: the pack's
        // arm blade and hand gun ride his right arm, as the DS model's gun forearm (R_elbow) does. The DS model has a Pelvis
        // (mover, as Kanden's) and a left wrist; its right arm ends at the elbow (the gun is that bone's own shape), so the right
        // forearm is laid by its fitted turn as Noxus's forearms are. The hair and the fingers ride their parents. Session
        //, 12-18
        public static readonly Entry Weavel = new(Hunter.Weavel, "SSBBWeavel", "ssbb-trophy-weavel", new DsRetarget.Spec(Hunter.Weavel,
            new (string, string, string?, string?)[]
            {
                (B + "Pelvis", "Pelvis", "", ""), (B + "Spine", "Spine_1", B + "L_UpperArm+" + B + "R_UpperArm", "L_shoulder+R_shoulder"),
                (B + "Spine1", "Spine_2", null, null), (B + "Head1", "Head_1", null, null),
                (B + "L_UpperArm", "L_shoulder", B + "L_Forearm", "L_elbow"), (B + "L_Forearm", "L_elbow", "bip_hand_L", "L_wrist"),
                ("bip_hand_L", "L_wrist", null, null),
                (B + "R_UpperArm", "R_shoulder", B + "R_Forearm", "R_elbow"), (B + "R_Forearm", "R_elbow", null, null),
                (B + "L_Thigh", "L_hip", B + "L_Calf", "L_knee"), (B + "L_Calf", "L_knee", B + "L_Foot", "L_ankle"), (B + "L_Foot", "L_ankle", "", ""),
                (B + "R_Thigh", "R_hip", B + "R_Calf", "R_knee"), (B + "R_Calf", "R_knee", B + "R_Foot", "R_ankle"), (B + "R_Foot", "R_ankle", "", ""),
            },
            new[] { (B + "Pelvis", "Pelvis") },
            (B + "L_Thigh", B + "L_Calf", B + "L_Foot"), Ds,
            // the posture fit (`--fitturns "L_Foot,R_Foot,Spine@Spine+Spine1,Spine1@Spine1+Head1,Spine!,Head1!,L_UpperArm,L_Forearm,
            // R_UpperArm>R_Forearm,R_Forearm"`): feet first; the torso fitted on the torso alone (fitted with the arms, the blade
            // arm pulled it and gave the right upper arm a 95-degree twist) and straightened; the head only straightened (a fit
            // on vanilla's head tipped it 27 degrees back: the hair crest is not vanilla's head shape); the blade arm laid as one
            // piece, then its forearm on vanilla's gun forearm (34.9 -> 4.0 cm apart, middles within 2 cm).
            // Session 12-18: Spine/Spine1/Head1 = the owner's viewer tilts ("okay tilts are done and on screen"), the
            // shoulders and arms re-fitted on vanilla's from there (overlay: halfturret/looktest/weavel_biped_align_before_after.png),
            // the gun forearm moved to vanilla's angle and place with the hand's grip kept (owner: "bad angle and position. grip and
            // hand i think is okay"); the body also sits 7.7 cm forward (hunters.py's Weavel shift)
            Turns: new[] { (B + "L_Foot", 6f, 6.5f, -8.5f), (B + "R_Foot", 8.5f, -15.5f, 10f), (B + "Spine", -20f, 0f, 0f), (B + "Spine1", -6f, 0f, 0f),
                (B + "Head1", -15f, 0f, 0f), (B + "L_UpperArm", -10f, -32f, -8f), (B + "L_Forearm", 4.8f, 11.4f, 6f), (B + "R_UpperArm", -37f, 15.5f, -8f),
                (B + "R_Forearm", -14.2f, 10.2f, -10f) }),
            B + "Spine", new[] { "Spine", "Spine1", "Head1" }, Array.Empty<string>());

        // Sylux (47 bones: pelvis, two spine bones, neck, head, five-finger hands). Not mirrored: the pack's gun rides his right
        // hand, as the DS model's gun forearm (R_elbow) does. The DS model has a Pelvis (mover) and a left wrist; its right arm
        // ends at the elbow, so the right forearm is laid by its fitted turn. The DS model has no neck: Neck1 rides Spine1, the
        // head is laid on Head_1. The fingers ride their hands. Fitted, 12-18
        public static readonly Entry Sylux = new(Hunter.Sylux, "SSBBSylux", "ssbb-trophy-sylux", new DsRetarget.Spec(Hunter.Sylux,
            new (string, string, string?, string?)[]
            {
                (B + "Pelvis", "Pelvis", "", ""), (B + "Spine", "Spine_1", B + "L_UpperArm+" + B + "R_UpperArm", "L_shoulder+R_shoulder"),
                (B + "Spine1", "Spine_2", null, null), (B + "Head1", "Head_1", null, null),
                (B + "L_UpperArm", "L_shoulder", B + "L_Forearm", "L_elbow"), (B + "L_Forearm", "L_elbow", "bip_hand_L", "L_wrist"),
                ("bip_hand_L", "L_wrist", null, null),
                (B + "R_UpperArm", "R_shoulder", B + "R_Forearm", "R_elbow"), (B + "R_Forearm", "R_elbow", null, null),
                (B + "L_Thigh", "L_hip", B + "L_Calf", "L_knee"), (B + "L_Calf", "L_knee", B + "L_Foot", "L_ankle"), (B + "L_Foot", "L_ankle", "", ""),
                (B + "R_Thigh", "R_hip", B + "R_Calf", "R_knee"), (B + "R_Calf", "R_knee", B + "R_Foot", "R_ankle"), (B + "R_Foot", "R_ankle", "", ""),
            },
            new[] { (B + "Pelvis", "Pelvis") },
            (B + "L_Thigh", B + "L_Calf", B + "L_Foot"), Ds,
            // the posture fit as Weavel's (`--fitturns "L_Foot,R_Foot,Spine@Spine+Spine1,Spine1@Spine1+Head1,Spine!,Head1!,
            // L_UpperArm,L_Forearm,R_UpperArm>R_Forearm,R_Forearm"`): feet first; the torso fitted on the torso alone and
            // straightened; the head only straightened; the gun arm laid as one piece (its forearm 34.9 -> 5.2 cm from vanilla's)
            Turns: new[] { (B + "L_Foot", 3.5f, 1f, -1f), (B + "R_Foot", 0f, -8f, 1f), (B + "Spine", 24f, 1.5f, -1.5f), (B + "Spine1", -51f, -4f, 0f),
                (B + "Head1", -20f, 4f, 0f), (B + "L_UpperArm", -4f, -8f, 6f), (B + "L_Forearm", -6f, 2f, -8f), (B + "R_UpperArm", -27.5f, 20.5f, -8.5f),
                (B + "R_Forearm", -27.5f, 21f, -8.5f) },
            // the owner's tilts from the viewer (12-18: "i made tilt adjustments", then "made more tilt adjustments": Spine 24,
            // Spine1 -51, Head1 -20 taken off the screen) and the head lifted out of the armor ("i still want his head futher up
            // out of the armor"; "Head1 up" in the viewer's tuner, cm; owner set it on vc 1032: "i set his head", screen "Head1 up 2cm
            // Head1 out 0cm")
            Moves: new[] { (B + "Head1", 0f, 0.02f, 0f) }),
            B + "Spine", new[] { "Spine", "Spine1", "Neck1", "Head1" }, Array.Empty<string>()) { MoveTunable = new[] { "Head1" }, Taller = 1.04f };

        // Spire (15 bones: pelvis, two spine bones, head, a left hand and no right one). Not mirrored: the DS model too has a
        // left wrist and a right arm that ends at the elbow (the gun is that bone's own shape), so the right forearm is laid by
        // its fitted turn as Noxus's forearms are. The DS model has a Pelvis (mover). Fitted, 12-18
        public static readonly Entry Spire = new(Hunter.Spire, "SSBBSpire", "ssbb-trophy-spire", new DsRetarget.Spec(Hunter.Spire,
            new (string, string, string?, string?)[]
            {
                (B + "Pelvis", "Pelvis", "", ""), (B + "Spine", "Spine_1", B + "L_UpperArm+" + B + "R_UpperArm", "L_shoulder+R_shoulder"),
                (B + "Spine1", "Spine_2", null, null), (B + "Head1", "Head_1", null, null),
                (B + "L_UpperArm", "L_shoulder", B + "L_Forearm", "L_elbow"), (B + "L_Forearm", "L_elbow", B + "L_Hand", "L_wrist"),
                (B + "L_Hand", "L_wrist", null, null),
                (B + "R_UpperArm", "R_shoulder", B + "R_Forearm", "R_elbow"), (B + "R_Forearm", "R_elbow", null, null),
                (B + "L_Thigh", "L_hip", B + "L_Calf", "L_knee"), (B + "L_Calf", "L_knee", B + "L_Foot", "L_ankle"), (B + "L_Foot", "L_ankle", "", ""),
                (B + "R_Thigh", "R_hip", B + "R_Calf", "R_knee"), (B + "R_Calf", "R_knee", B + "R_Foot", "R_ankle"), (B + "R_Foot", "R_ankle", "", ""),
            },
            new[] { (B + "Pelvis", "Pelvis") },
            (B + "L_Thigh", B + "L_Calf", B + "L_Foot"), Ds,
            // the posture fit as Weavel's (`--fitturns "L_Foot,R_Foot,Spine@Spine+Spine1+Head1,Spine1@Spine1+Head1,Spine!,Head1!,
            // L_UpperArm,L_Forearm,R_UpperArm>R_Forearm,R_Forearm"`): feet first; the torso fitted on the torso alone and
            // straightened; the head only straightened; the gun arm laid as one piece (its forearm 33.3 -> 5.4 cm from vanilla's)
            Turns: new[] { (B + "L_Foot", -8f, -4f, 10f), (B + "R_Foot", -6f, -16f, -2f), (B + "Spine", 12.8f, -0.5f, 0.4f), (B + "Spine1", -11f, -6f, 3.5f),   /* owner's viewer tilts 12-18: Spine 18 -> 13, Spine1 -6 -> -11 */
                (B + "Head1", 0f, 6f, -3.5f), (B + "L_UpperArm", -16f, -16f, 6f), (B + "L_Forearm", -10.5f, 6f, -14f), (B + "R_UpperArm", -21.5f, 32f, -28f),
                (B + "R_Forearm", -21.5f, 32.5f, -29f) }),
            B + "Spine", new[] { "Spine", "Spine1", "Head1" }, Array.Empty<string>());

        public static readonly Entry[] All = { Kanden, Noxus, Trace, Weavel, Sylux, Spire };

        public static Entry? Of(Hunter h) => Array.Find(All, e => e.Hunter == h);
        public static Entry? Of(NativeBody body) => Array.Find(All, e => e.Game == body.Game && body.Bone(B + "Pelvis") >= 0 && body.Bone(e.TorsoRoot) >= 0);
        public static Entry? OfSkin(string skin) => Array.Find(All, e => e.Skin.Equals(skin, StringComparison.OrdinalIgnoreCase));

#pragma warning disable CA2255 // registers the map with BodyClips before any body loads; no other caller needed
        [ModuleInitializer]
        internal static void Init() => BodyClips.Register(For);
#pragma warning restore CA2255

        static readonly PlayerAnimation[] Walks =
        {
            PlayerAnimation.WalkForward, PlayerAnimation.WalkBackward, PlayerAnimation.WalkLeft, PlayerAnimation.WalkRight,
        };
        static readonly PlayerAnimation[] Jumps =
        {
            PlayerAnimation.JumpNeutral, PlayerAnimation.JumpForward, PlayerAnimation.JumpBack, PlayerAnimation.JumpLeft, PlayerAnimation.JumpRight,
        };
        static readonly PlayerAnimation[] Lands = { PlayerAnimation.LandNeutral, PlayerAnimation.LandLeft, PlayerAnimation.LandRight };
        static readonly PlayerAnimation[] Hits =
        {
            PlayerAnimation.DamageFront, PlayerAnimation.DamageBack, PlayerAnimation.DamageLeft, PlayerAnimation.DamageRight,
        };
        static readonly PlayerAnimation[] Torso = { PlayerAnimation.Shoot, PlayerAnimation.Charge, PlayerAnimation.ChargeShoot };

        static bool Loops(PlayerAnimation a) => a is PlayerAnimation.Idle or PlayerAnimation.Turn or PlayerAnimation.WalkForward
            or PlayerAnimation.WalkBackward or PlayerAnimation.WalkLeft or PlayerAnimation.WalkRight or PlayerAnimation.Charge;

        // the dev animation viewer's side-by-side: the body posed live from the vanilla hunter's skeleton (m: his model)
        // (turns: the viewer's pose tuner, owner 2026-12-17 "getting rid of the awkward hunch and posing in the neck/head": a bone's
        // name without the ValveBiped prefix and its forward tilt in degrees, replacing the Spec's turn for that bone)
        public static DsRetarget.Live? LiveFor(NativeBody body, Model m, IReadOnlyDictionary<string, float>? turns = null)
        {
            if (Of(body) is not Entry e) return null;
            DsRetarget.Spec spec = e.Spec;
            if (turns != null)
            {
                var list = (spec.Turns ?? Array.Empty<(string, float, float, float)>()).Where(t => !turns.ContainsKey(t.Item1[B.Length..])).ToList();
                // (the tuner sets the forward tilt only: the bone keeps the Spec's turn about the other two axes)
                foreach (var kv in turns)
                {
                    if (kv.Key.Contains(' ')) continue;   // a move (below)
                    var own = (spec.Turns ?? Array.Empty<(string, float, float, float)>()).FirstOrDefault(t => t.Item1 == B + kv.Key);
                    if (kv.Value != 0 || own.Item3 != 0 || own.Item4 != 0) list.Add((B + kv.Key, kv.Value, own.Item3, own.Item4));
                }
                spec = spec with { Turns = list.ToArray() };
                // "<bone> up|out" (cm): the bone's Spec move with that axis replaced
                var moves = (spec.Moves ?? Array.Empty<(string Dst, float X, float Y, float Z)>()).ToList();
                foreach (var kv in turns)
                {
                    if (kv.Key.Split(' ') is not { Length: 2 } p) continue;
                    int k = moves.FindIndex(t => t.Dst == B + p[0]);
                    var mv = k >= 0 ? moves[k] : (B + p[0], 0f, 0f, 0f);
                    if (p[1] == "up") mv.Item3 = kv.Value / 100; else mv.Item4 = kv.Value / 100;
                    if (k >= 0) moves[k] = mv; else moves.Add(mv);
                }
                spec = spec with { Moves = moves.ToArray() };
            }
            return new DsRetarget.Live(body, spec, m);
        }

        static BodyClips? For(NativeBody body)
        {
            if (Of(body) is not Entry e) return null;
            var moves = new List<PlayerAnimation> { PlayerAnimation.Idle, PlayerAnimation.Turn, PlayerAnimation.Flourish, PlayerAnimation.Spawn,
                PlayerAnimation.Morph, PlayerAnimation.Unmorph };
            moves.AddRange(Walks);
            moves.AddRange(Jumps);
            moves.AddRange(Lands);
            moves.AddRange(Hits);
            moves.AddRange(Torso);
            DsRetarget.AddClips(body, e.Spec, moves, Loops);
            string idle = Ds + PlayerAnimation.Idle;
            if (body.Clip(idle) is not HdGun.Anim stand) return null;

            var m = new BodyClips { Idle = idle, Lift = -Lowest(body, stand) * body.DrawScale };
            m.Ragdoll = BodyClips.RagdollOf(e.Spec.Map.Where(x => Array.IndexOf(e.NoRagdoll, x.Dst) < 0).ToArray());
            foreach (PlayerAnimation a in new[] { PlayerAnimation.Idle, PlayerAnimation.Charge, PlayerAnimation.Shoot, PlayerAnimation.ChargeShoot })
            {
                m.Set(a, idle, true);
            }
            foreach (PlayerAnimation a in moves)
            {
                if (a == PlayerAnimation.Idle || Array.IndexOf(Torso, a) >= 0 || body.Clip(Ds + a) == null) continue;
                m.Set(a, Ds + a, Loops(a));
                if (!Loops(a)) m.Fit.Add(a); // a one-shot ends as MphRead's state does
            }
            if (Array.TrueForAll(Walks, w => body.Clip(Ds + w) != null))
            {
                m.Lean = (Ds + PlayerAnimation.WalkForward, Ds + PlayerAnimation.WalkBackward, Ds + PlayerAnimation.WalkLeft, Ds + PlayerAnimation.WalkRight);
            }
            // the upper body: the vanilla hunter's shots, charge and flinches over the legs, from the lowest spine bone
            m.TorsoRoot = e.TorsoRoot;
            m.AimBone = e.TorsoRoot;
            foreach (PlayerAnimation a in Torso)
            {
                if (body.Clip(Ds + a) != null) m.SetTorso(a, Ds + a, Loops(a));
            }
            foreach (PlayerAnimation a in Hits)
            {
                if (body.Clip(Ds + a) != null) m.SetTorso(a, Ds + a, false);
            }
            // a hair chain (Weavel's crest: hair -> hair_2) swings as Brawl Zero Suit's ponytail (owner 12-18: "oh can we
            // get his hair to act just like zero suit samuss hair"), kept off his head and back
            if (HdHairSprings.For(body, new[] { "hair", "hair_2" }, new[] { B + "Head1", B + "Spine1", B + "Spine" }) is HdHairSprings hair) m.AfterPose = hair.AfterPose;
            return m;
        }

        // the skin's lowest point in the clip's first frame, above the bind's feet (model units)
        internal static float Lowest(NativeBody body, HdGun.Anim clip)
        {
            HdGun g = body.Data;
            body.Pose(clip, 0);
            var skin = new Matrix4[g.BoneCount];
            for (int i = 0; i < skin.Length; i++) skin[i] = g.InvBind[i] * body.World[i];
            float low = float.MaxValue;
            const int F = HdGun.FloatsPerVertex;
            foreach (HdGun.Material mat in g.Materials)
            {
                for (int v = 0; v < mat.VertexCount; v++)
                {
                    int o = v * F;
                    var p = new Vector3(mat.Vertices[o], mat.Vertices[o + 1], mat.Vertices[o + 2]);
                    float y = 0, total = 0;
                    for (int k = 0; k < 4; k++)
                    {
                        float w = mat.Vertices[o + 15 + k];
                        int slot = (int)(mat.Vertices[o + 11 + k] + 0.5f);
                        if (w <= 0 || (uint)slot >= (uint)mat.Palette.Length) continue;
                        y += Vector3.TransformPosition(p, skin[mat.Palette[slot]]).Y * w;
                        total += w;
                    }
                    if (total > 0) low = MathF.Min(low, y / total);
                }
            }
            return low == float.MaxValue ? 0 : low - body.Feet;
        }
    }
}
