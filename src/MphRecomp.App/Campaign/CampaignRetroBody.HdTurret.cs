using MphRead.Entities;
using MphRecomp.Campaign;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// The HD trophy Weavel's Halfturret turret (Core HdTurret, bodies/SSBBWeavelTurret): each bone is one DS node of
// WeavelAlt_Turret_lod0 ("node<k>", as HdAlt), put at the world matrix MphRead itself gives that node
// (HalfturretEntity.HostTurretNode: its aim, its rise, its fire). Drawn by CampaignRenderer's MatchHdTurret.cs in the DS
// turret's place.
internal sealed partial class CampaignRetroBody
{
    int[]? _turretNodes;

    // the morph into the Halfturret (owner 12-18: "the turret is dropped on the ground the moment his whole body starts
    // flipping, making it look like he spawns a set of legs, then his legs disappear after. we need the transition to look more
    // like vanillas transition"): vanilla's turret clip (WeavelAlt_Turret_lod0 clip 1, 16 frames) starts as standing legs where
    // his own are (Root 0.6 up, calves straight down) and folds them into the kneel by frame 8, so his legs read as staying
    // behind as the turret while the upper body flips away. The HD turret rides those same nodes, so while a seat with an HD
    // turret morphs, the biped's own legs are left out (every bone from the thighs down shrunk onto its hip) and the turret's
    // legs stand in for them. Set by MatchHdTurret (null: no HD turret seat)
    public static System.Func<PlayerEntity, bool>? LegsToTurret;
    int[]? _legTop; // per bone: its thigh (thighs and everything under them), else -1

    void LegsAway()
    {
        string[] names = Body.Data.Names; int[] parent = Body.Data.Parent;
        if (_legTop == null)
        {
            _legTop = new int[names.Length];
            for (int i = 0; i < names.Length; i++)
            {
                int top = -1;
                for (int j = i; j >= 0; j = parent[j]) if (names[j].EndsWith("_Thigh", System.StringComparison.Ordinal)) { top = j; break; }
                _legTop[i] = top;
            }
        }
        var hip = new Vector3[names.Length];
        for (int i = 0; i < names.Length; i++) if (_legTop[i] == i) hip[i] = Body.World[i].ExtractTranslation();
        for (int i = 0; i < names.Length; i++)
            if (_legTop[i] >= 0) Body.World[i] = Matrix4.CreateScale(0f) * Matrix4.CreateTranslation(hip[_legTop[i]]);
    }


    // false: not posed yet (MphRead's GetDrawInfo poses it first; a turret out of view keeps no nodes)
    public bool DrawHdTurret(HalfturretEntity t, Matrix4 view, Matrix4 proj, SuitPass pass, bool flash)
    {
        _turretNodes ??= HdAlt.Nodes(Body);
        int n = t.HostTurretNodeCount;
        if (n == 0) return false;
        for (int b = 0; b < _turretNodes.Length; b++)
        {
            int k = _turretNodes[b];
            Body.World[b] = k >= 0 && k < n ? t.HostTurretNode(k) : t.HostTurretNode(0);
        }
        Draw(null, null, Matrix4.Identity, view, proj, pass, 1f, flash);
        return true;
    }
}
