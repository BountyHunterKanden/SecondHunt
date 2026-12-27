using System;
using System.Linq;
using System.Runtime.CompilerServices;
using MphRead;
using MphRecomp.Multiplayer;

namespace MphRecomp.Campaign
{
    // The HD trophy Weavel's Halfturret turret (dev builds only): his legs left standing with the gun on top, bodies/SSBBWeavelTurret
    // (Tools -hdalt --hunter Weavel --turret --trophy, then brawl_extract/rig_work/hd_alt/halfturret/: the trophy's leg pieces where
    // the GMod pack's weavel_c has them, the DS gun in the trophy's look), drawn for the turret of a seat wearing the HD trophy skin
    // in place of the DS WeavelAlt_Turret_lod0, on the node matrices MphRead itself poses (HalfturretEntity.HostTurretNode: its
    // aim, its rise and its fire), so it stands, turns and fires as the DS one does. Owner 2026-12-18: "id like to have a
    // session start a plan and then act on doing the weavel half turret from the mod". The precedent: Kanden's tail bomb, a body of
    // its own beside his alt form (Core HdBomb). Each bone is one DS node ("node<n>", as HdAlt). No clips, no sim change: drawing
    // only.
    public static class HdTurret
    {
        // Skin: the HD trophy skin whose turret wears it; Id: the body folder; Game: body.cfg's "game" line
        public sealed record Entry(Hunter Hunter, string Skin, string Id, string Game);

        public static readonly Entry Weavel = new(Hunter.Weavel, Characters.WeavelBrawlSkin, "SSBBWeavelTurret", "hd-turret-weavel");
        public static readonly Entry[] All = { Weavel };

        // the entry of the HD trophy skin whose turret wears it, or null
        public static Entry? ForSkin(string? skin) => All.FirstOrDefault(e => String.Equals(skin, e.Skin, StringComparison.OrdinalIgnoreCase));

        public static bool Is(NativeBody body) => All.Any(e => e.Game == body.Game);

#pragma warning disable CA2255 // registers its map with BodyClips before any body loads; no other caller needed
        [ModuleInitializer]
        internal static void Init() => BodyClips.Register(b => Is(b) ? new BodyClips() : null);
#pragma warning restore CA2255
    }
}
