using MphRead;
using MphRead.Entities;
using MphRecomp.Campaign;
using MphRecomp.Render;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// The HD trophy skins' alt forms (Core HdAlt, bodies/SSBB<Hunter>Alt; Kanden's Stinglarva, owner 2026-12-17: "wire it
// into the existing kanden so that it morphs to this in the dev app game"; Noxus's Vhoscythe next): a seat wearing an HD
// trophy skin (dev builds only) gets its hunter's (Sylux's Lockjaw, Route C, with our Beyond Lockjaw orb on its core), loaded with the native bodies (MatchSkins' _bodyLoads / _bodies) and drawn
// in the DS alt form's place (PlayerEntity.HostOwnAlt), on MphRead's own node matrices. Not there: the DS alt form. Drawing
// only.
internal sealed partial class CampaignRenderer
{
    HdAlt.Entry? HdAltEntry(int i)
    {
        if (i < 0 || i >= _seatSkin.Length) return null;
        return HdAlt.ForSkin(_seatSkin[i]);
    }

    // StartSkinLoads: the alt body, on a worker, with the native bodies
    void StartHdAltLoads(string? bodiesRoot)
    {
        if (bodiesRoot == null) return;
        for (int i = 0; i < _seatSkin.Length; i++)
        {
            string? id = HdAltEntry(i)?.Id;
            if (id == null || _bodyLoads.ContainsKey(id) || _bodies.ContainsKey(id) || !CampaignRetroBody.Imported(bodiesRoot, id)) continue;
            string bid = id;
            _bodyLoads[bid] = System.Threading.Tasks.Task.Factory.StartNew(() => CampaignRetroBody.TryLoad(bodiesRoot, bid),
                System.Threading.Tasks.TaskCreationOptions.LongRunning);
        }
    }

    // the seat's HD alt form, or null (not an HD trophy seat of that hunter, not there, still loading or failed)
    CampaignRetroBody? HdAltOf(PlayerEntity p)
    {
        if (HdAltEntry(p.SlotIndex) is not HdAlt.Entry e || p.Hunter != e.Hunter) return null;
        return _bodies.TryGetValue(e.Id, out CampaignRetroBody? b) && !b.Failed && b.Body.Game == e.Game ? b : null;
    }

    // DrawSkins, for a seat in its alt form: true when its HD alt form drew
    bool DrawHdAlt(PlayerEntity p, Scene scene, SuitPass pass)
    {
        if (HdAltOf(p) is not CampaignRetroBody b || HdAltEntry(p.SlotIndex) is not HdAlt.Entry e) return false;
        b.DdTex = DdGlTexture(p, scene); // the seat's double damage, as MPH's alt forms (DoubleDamageLook)
        if (b.DdTex != 0) DoubleDamageLook.Matrix(scene.LiveFrames, p.DoubleDamageModel.Model.Recolors[0].Textures[0].Width, b.DdMtx);
        (b.SeatTint, b.SeatTint2) = (SeatTint(p), SeatTint2(p)); // ... and its team / copy colours, as the body (MatchSkins)
        try
        {
            // Sylux's Lockjaw (HdAlt.Sylux): our Beyond Lockjaw orb on its core, as MatchLockjaw places it, its halo flickering
            // as the DS core's glow quad does (owner 12-18 [lockjaw-hd]: "the orb in vanilla kind of spins at different rates
            // and also flickers")
            if (b.DrawHdAlt(p, e, SmoothView(p, scene), scene.PerspectiveMatrix, pass, p.HostDamageFlash, p.CurAlpha) is { } orb)
                _lockjawOrbs.Add((Vector3.TransformPosition(orb.At, SmoothCarry(p, scene)), p.HostSyluxBombColor ?? LockjawOrbColour, orb.Halo, orb.Hot));
        }
        finally { b.DdTex = 0; (b.SeatTint, b.SeatTint2) = (Vector4.Zero, Vector4.Zero); }
        return true;
    }
}
