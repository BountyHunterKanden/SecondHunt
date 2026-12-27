using MphRead;
using MphRead.Entities;
using MphRecomp.Campaign;
using MphRecomp.Render;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// The HD trophy Weavel's Halfturret turret (Core HdTurret, bodies/SSBBWeavelTurret; owner 2026-12-18: "id like to have
// a session start a plan and then act on doing the weavel half turret from the mod"): the turret of a seat wearing the HD trophy
// skin (dev builds only) is drawn in its HD look on the node matrices MphRead itself poses (HalfturretEntity.HostOwnLook /
// HostTurretNode: its aim, rise and fire), in place of the DS turret. Not there, still loading or failed: the DS turret. The
// precedent: Kanden's tail bomb (MatchHdBomb.cs). Drawing only.
internal sealed partial class CampaignRenderer
{
    HdTurret.Entry? HdTurretEntry(int i) => i >= 0 && i < _seatSkin.Length ? HdTurret.ForSkin(_seatSkin[i]) : null;

    // StartSkinLoads: the turret body, on a worker, with the native bodies; and MphRead's turret draw handed over while any seat
    // has one (cleared otherwise, so a later match's DS turrets draw)
    void StartHdTurretLoads(string? bodiesRoot)
    {
        bool any = false;
        for (int i = 0; i < _seatSkin.Length && bodiesRoot != null; i++)
        {
            if (HdTurretEntry(i) is not HdTurret.Entry e || !CampaignRetroBody.Imported(bodiesRoot, e.Id)) continue;
            any = true;
            if (_bodyLoads.ContainsKey(e.Id) || _bodies.ContainsKey(e.Id)) continue;
            string bid = e.Id;
            _bodyLoads[bid] = System.Threading.Tasks.Task.Factory.StartNew(() => CampaignRetroBody.TryLoad(bodiesRoot, bid),
                System.Threading.Tasks.TaskCreationOptions.LongRunning);
        }
        HalfturretEntity.HostOwnLook = any ? t => HdTurretOf(t) != null : null;
        CampaignRetroBody.LegsToTurret = any ? p => p.IsMorphing && p.Flags2.TestFlag(PlayerFlags2.Halfturret) && p.Halfturret is HalfturretEntity t
            && t.Health > 0 && HdTurretOf(t) != null : null; // his legs become the turret through the morph, as vanilla's
    }

    // the turret's HD look, or null (not an HD trophy seat's turret, the Trooper's standing body, not there, loading or failed)
    CampaignRetroBody? HdTurretOf(HalfturretEntity t)
    {
        PlayerEntity p = t.Owner;
        if (p.HostScoutDrone || HdTurretEntry(p.SlotIndex) is not HdTurret.Entry e || p.Hunter != e.Hunter) return null;
        return _bodies.TryGetValue(e.Id, out CampaignRetroBody? b) && !b.Failed && b.Body.Game == e.Game ? b : null;
    }

    // DrawSkins: every live turret in its HD look (as MphRead's: split, standing); true when one drew
    bool DrawHdTurrets(Scene scene, SuitPass pass)
    {
        if (HalfturretEntity.HostOwnLook == null) return false;
        bool drew = false;
        foreach (PlayerEntity p in PlayerEntity.Players)
        {
            if (p == null || !p.Flags2.TestFlag(PlayerFlags2.Halfturret)) continue;
            if (p.Halfturret is not HalfturretEntity t || t.Health <= 0 || HdTurretOf(t) is not CampaignRetroBody b) continue;
            b.DdTex = DdGlTexture(p, scene); // the seat's double damage, as MphRead's turret (GetBindingOverride)
            if (b.DdTex != 0) DoubleDamageLook.Matrix(scene.LiveFrames, p.DoubleDamageModel.Model.Recolors[0].Textures[0].Width, b.DdMtx);
            (b.SeatTint, b.SeatTint2) = (SeatTint(p), SeatTint2(p)); // its team / copy colours, as the alt form's
            BodyRoomLight.Set(scene, p.HostLights);
            try { drew |= b.DrawHdTurret(t, SmoothView(t, scene), scene.PerspectiveMatrix, pass, t.HostDamageFlash); }
            finally { BodyRoomLight.Clear(); b.DdTex = 0; (b.SeatTint, b.SeatTint2) = (Vector4.Zero, Vector4.Zero); }
        }
        return drew;
    }
}
