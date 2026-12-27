using System;
using System.Runtime.CompilerServices;
using MphRecomp.Campaign;

namespace MphRecomp.Multiplayer
{
    // Limoki's first-person arm cannon for her no-import Trooper (owner 2026-12-18: "Pirate Beam Trooper Lowpoly Arm
    // + Anim.glb"): her forearm, hand and claws on her own rig, with her weapon-switch clip. Tools -trooperstandin emitarm
    // writes recipes/standin/TrooperArm (body.bin, body.cfg, body.gx.json, Body.png = her paint; nothing she did not make: no glow, no pulse, owner 12-18); the
    // app loads it as a shipped body per trooper look (App MatchTrooperStandin.cs, repainted as her Trooper) and draws it
    // as the stand-in seat's first-person cannon in place of the cut from her body (Core BodyArmCannon, App
    // MatchArmCannon.cs), the switch clip played through MPH's weapon switch. Third person keeps her body's own arm.
    public static class TrooperStandinArm
    {
        public const string Game = "standin-trooper-arm";
        public const string SwitchClip = "switch";

        static readonly string[] Files = { "body.bin", "body.cfg", "body.gx.json", "Body.png" };
        static readonly object _folderLock = new();
        static string? _folder;
        public static string? LastMessage { get; private set; }

        // the folder the app loads her arm from (an embedded copy written once under root, named by its hash)
        public static string? Folder(string root)
        {
            lock (_folderLock)
            {
                if (_folder != null) return _folder;
                _folder = TrooperStandin.ExtractShipped(root, "TrooperArm", "TrooperFpArm", Files, out string? message);
                LastMessage = message;
                return _folder;
            }
        }

#pragma warning disable CA2255 // registers the arm's map with BodyClips before any body loads
        [ModuleInitializer]
        internal static void Init() => BodyClips.Register(For);
#pragma warning restore CA2255

        // never drawn as a seat's body: a map only so it loads as one (its rest = the switch clip's first frame)
        static BodyClips? For(NativeBody body) =>
            body.Game == Game && body.Clip(SwitchClip) != null ? new BodyClips { Idle = SwitchClip } : null;
    }
}
