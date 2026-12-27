using System;
using System.Linq;
using System.Runtime.CompilerServices;
using MphRead;
using MphRecomp.Multiplayer;

namespace MphRecomp.Campaign
{
    // The HD trophy skins' alt-form bombs (dev builds only): Kanden's tail bomb, bodies/SSBBKandenBomb (Tools -hdbomb, then
    // brawl_extract/rig_work/hd_alt/hdbomb_build.py: the DS KandenAlt_TailBomb's triangles as they are in the HD Stinglarva's
    // own look, HdAlt), drawn for a bomb laid by a seat wearing the HD trophy skin in place of the DS bomb, at the bomb's own
    // matrix (App MatchHdBomb.cs). Owner 2026-12-17: "there is a seperate model i think for the bomb it lays that we
    // didnt make a hd version of". One bone (the bomb's own node), no clips, no sim change: drawing only.
    public static class HdBomb
    {
        // Skin: the HD trophy skin whose bombs wear it; Id: the body folder; Game: body.cfg's "game" line
        public sealed record Entry(Hunter Hunter, BombType Type, string Skin, string Id, string Game);

        public static readonly Entry Kanden = new(Hunter.Kanden, BombType.Stinglarva, Characters.KandenBrawlSkin, "SSBBKandenBomb", "hd-bomb-kanden");
        public static readonly Entry[] All = { Kanden };

        // the entry of the HD trophy skin whose bombs of that kind wear it, or null
        public static Entry? ForSkin(string? skin, BombType type)
            => All.FirstOrDefault(e => e.Type == type && String.Equals(skin, e.Skin, StringComparison.OrdinalIgnoreCase));

        public static bool Is(NativeBody body) => All.Any(e => e.Game == body.Game);

#pragma warning disable CA2255 // registers its map with BodyClips before any body loads; no other caller needed
        [ModuleInitializer]
        internal static void Init() => BodyClips.Register(b => Is(b) ? new BodyClips() : null);
#pragma warning restore CA2255
    }
}
