using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using MphRead;
using MphRead.Entities;
using OpenTK.Mathematics;

namespace MphRecomp.Campaign
{
    // Kanden's Brawl trophy on the credited Garry's Mod pack's own skeleton (bodies/SSBBKanden, written by Tools
    // -kandenbody: Lemurfot's "Metroid Prime Hunters - Hunter Model Pack" rig, 37 bones, its weights and rest shape;
    // docs/CREDITS.md). Owner 2026-12-17: "build it now so I can test it on the Odin". The pack's models are ragdolls with
    // no clips, so every move is vanilla Kanden's DS clip put on the skeleton at load (DsRetarget, from the player's own
    // MPH ROM), as Prime 4 Sylux's moves are (BeyondSyluxBody). The unmapped bones (the middle spine bones, the neck, the
    // fingers) ride their parents. The retargeted stand floats a little above the bind's feet, so the body is drawn lower
    // by its standing idle's lowest point (Lift).
    public static class KandenBrawlBody
    {
        public const string Game = "ssbb-trophy-kanden";
        public const string Ds = "ds:";
        const string B = "ValveBiped.Bip01_";
        const string Spine = B + "Spine";
        const string Neck = B + "Neck1";

        public static readonly DsRetarget.Spec Spec = new(Hunter.Kanden,
            new (string, string, string?, string?)[]
            {
                // his torso laid along vanilla Kanden's: the line from the lowest spine joint to the middle of the shoulders
                // (owner 2026-12-17: "he's kind of leaning back at resting pose", then "fix the rest of the arms, gun arm, legs,
                // and stance"). The two skeletons' chest and head joints sit at different places in the body, so laid joint to
                // joint (spine -> chest -> head) his torso stood more upright than vanilla's hunch. The chest and
                // head ride the spine's turn (null), keeping the trophy's own build. The pelvis stays untrued: trued, the chest
                // sank into the hips
                (B + "Pelvis", "Pelvis", "", ""), (Spine, "Spine_1", B + "L_UpperArm+" + B + "R_UpperArm", "L_shoulder+R_shoulder"),
                (B + "Spine2", "Spine_2", null, null), (B + "Head1", "Head_1", null, null),
                (B + "L_UpperArm", "L_shoulder", B + "L_Forearm", "L_elbow"), (B + "L_Forearm", "L_elbow", B + "L_Hand", "L_wrist"),
                (B + "L_Hand", "L_wrist", null, null),
                // his gun arm: the DS forearm is the gun (no wrist bone)
                (B + "R_UpperArm", "R_shoulder", B + "R_Forearm", "R_elbow"), (B + "R_Forearm", "R_elbow", B + "R_Hand", "*fwd"),
                // (the feet aren't trued: they keep their flat rest facing and take the DS ankles' turns from the DS rest; under
                // the calf's correction he stood on his toes)
                (B + "L_Thigh", "L_hip", B + "L_Calf", "L_knee"), (B + "L_Calf", "L_knee", B + "L_Foot", "L_ankle"),
                (B + "L_Foot", "L_ankle", "", ""),
                (B + "R_Thigh", "R_hip", B + "R_Calf", "R_knee"), (B + "R_Calf", "R_knee", B + "R_Foot", "R_ankle"),
                (B + "R_Foot", "R_ankle", "", ""),
                // his neck, mapped only so it can take the turn below (it rides the chest like the head)
                (Neck, "Spine_2", null, null),
            },
            new[] { (B + "Pelvis", "Pelvis") },
            (B + "L_Thigh", B + "L_Calf", B + "L_Foot"), Ds,
            // with the torso on vanilla's hunch his head tucked down behind the chest, its top 0.09 under vanilla's (owner
            // 2026-12-17: "Did his head/neck get squished or shrunk somehow"; it was whole, only tipped down). The neck
            // leans back 30 degrees, which puts the top of his head at vanilla's height (1.84 against 1.83 standing)
            // (12-17 later: the chest crest and hood are one piece on Spine2 now (owner: chest "ribbons ... very stretched and
            // warped"), so Neck1 carries nothing and its -30 turn is gone; the head turns up inside the hood instead)
            // (12-17, owner: "getting rid of the awkward hunch and posing in the neck/head": on the mod's own weights the
            // chest laid on vanilla's line tips the hood far forward, so the chest leans back 15 and the head 10 (was head 25
            // alone). A STARTING value picked on PC side renders; the owner dials the final one with the viewer's pose tuner)
            Turns: new[] { (B + "Spine2", -15f, 0f, 0f), (B + "Head1", -10f, 0f, 0f) });

        // (2026-12-17: the clip map, the live pose and the registration moved to HdTrophyBody, one code path for every
        // hunter's HD trophy body; this class keeps Kanden's own map and numbers)
        public static readonly string[] Tunable = { "Spine", "Spine2", "Neck1", "Head1" };
        public static float SpecTilt(string bone) => HdTrophyBody.Kanden.Tilt(bone);
        public static DsRetarget.Live? LiveFor(NativeBody body, Model m, IReadOnlyDictionary<string, float>? turns = null) =>
            body.Game == Game ? HdTrophyBody.LiveFor(body, m, turns) : null;
    }
}
