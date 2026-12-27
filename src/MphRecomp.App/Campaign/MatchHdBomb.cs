using MphRead;
using MphRead.Entities;
using MphRecomp.Campaign;
using MphRecomp.Render;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// The HD trophy skins' alt-form bombs (Core HdBomb, bodies/SSBBKandenBomb; owner 2026-12-17: "there is a seperate
// model i think for the bomb it lays that we didnt make a hd version of"): a bomb laid by a seat wearing an HD trophy skin
// (dev builds only) is drawn in its HD look at its own matrix, in place of MphRead's (BombEntity.HostOwnLook). Not there,
// still loading or failed: the DS bomb. Drawing only.
internal sealed partial class CampaignRenderer
{
    HdBomb.Entry? HdBombEntry(int i, BombType type) => i >= 0 && i < _seatSkin.Length ? HdBomb.ForSkin(_seatSkin[i], type) : null;

    // StartSkinLoads: the bomb body, on a worker, with the native bodies; and MphRead's bomb draw handed over while any seat
    // has one (cleared otherwise, so a later match's DS bombs draw)
    void StartHdBombLoads(string? bodiesRoot)
    {
        bool any = false;
        for (int i = 0; i < _seatSkin.Length && bodiesRoot != null; i++)
        {
            foreach (HdBomb.Entry e in HdBomb.All)
            {
                if (HdBombEntry(i, e.Type) != e || !CampaignRetroBody.Imported(bodiesRoot, e.Id)) continue;
                any = true;
                if (_bodyLoads.ContainsKey(e.Id) || _bodies.ContainsKey(e.Id)) continue;
                string bid = e.Id;
                _bodyLoads[bid] = System.Threading.Tasks.Task.Factory.StartNew(() => CampaignRetroBody.TryLoad(bodiesRoot, bid),
                    System.Threading.Tasks.TaskCreationOptions.LongRunning);
            }
        }
        BombEntity.HostOwnLook = any ? b => HdBombOf(b) != null : null;
    }

    // the bomb's HD look, or null (not an HD trophy seat's bomb of that kind, not there, still loading or failed)
    CampaignRetroBody? HdBombOf(BombEntity bomb)
    {
        PlayerEntity? p = bomb.Owner;
        if (p == null || HdBombEntry(p.SlotIndex, bomb.BombType) is not HdBomb.Entry e || p.Hunter != e.Hunter) return null;
        return _bodies.TryGetValue(e.Id, out CampaignRetroBody? b) && !b.Failed && b.Body.Game == e.Game ? b : null;
    }

    // DrawSkins: every live bomb in its HD look (as MphRead's GetDrawInfo: laid, not gone off, not hidden); true when one drew
    bool DrawHdBombs(Scene scene, SuitPass pass)
    {
        if (BombEntity.HostOwnLook == null) return false;
        bool drew = false;
        foreach (BombEntity bomb in scene.GetBombEntities())
        {
            if (!bomb.Flags.TestFlag(BombFlags.HasModel) || bomb.Flags.TestFlag(BombFlags.Exploded) || bomb.Hidden) continue;
            if (HdBombOf(bomb) is not CampaignRetroBody b) continue;
            (b.SeatTint, b.SeatTint2) = (SeatTint(bomb.Owner), SeatTint2(bomb.Owner)); // its layer's team / copy colours, as the alt form's
            BodyRoomLight.Set(scene, bomb.Owner.HostLights);
            try { b.DrawHdBomb(bomb.Transform, SmoothView(bomb, scene), scene.PerspectiveMatrix, pass); }
            finally { BodyRoomLight.Clear(); (b.SeatTint, b.SeatTint2) = (Vector4.Zero, Vector4.Zero); }
            drew = true;
        }
        return drew;
    }
}
