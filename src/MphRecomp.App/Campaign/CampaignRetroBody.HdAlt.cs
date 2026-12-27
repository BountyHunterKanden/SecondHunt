using MphRead.Entities;
using MphRecomp.Campaign;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// The HD trophy skins' alt forms (Core HdAlt, bodies/SSBB<Hunter>Alt): each bone is one DS node of the hunter's alt model, put
// at the world matrix MphRead itself gives that node (PlayerEntity.HostAltNode: Kanden's segments, Noxus's spin and blade
// extend), so it moves, follows and sticks to walls as the DS one does. Drawn by CampaignRenderer's MatchHdAlt.cs in the DS
// one's place.
internal sealed partial class CampaignRetroBody
{
    (int Batch, string DsMaterial)[]? _altFades;

    // per material: DrawPass's fade for it (null: all drawn as the body)
    float[]? MaterialFade;

    // the pose (Core HdAltPose, shared with the animation viewer: the DS node matrices, body.cfg's joints, plants and orb)
    HdAltPose? _altPose;

    // its orb's place in the world (body.cfg "orb") and its halo / hot strengths when the opaque pass drew it, else null (as
    // DrawLockjaw's)
    public (Vector3 At, float Halo, float Hot)? DrawHdAlt(PlayerEntity p, HdAlt.Entry e, Matrix4 view, Matrix4 proj, SuitPass pass, bool flash, float alpha)
    {
        if (_altFades == null)
        {
            var f = new System.Collections.Generic.List<(int, string)>();
            foreach (Batch b in _batches)
                foreach (var (mat, ds) in e.Fades)
                    if (b.Gx.Name == mat) f.Add((b.Material, ds));
            _altFades = f.ToArray();
            if (_altFades.Length > 0) MaterialFade = new float[Body.Data.Materials.Length];
        }
        if (MaterialFade != null)
        {
            System.Array.Fill(MaterialFade, 1f);
            foreach (var (m, ds) in _altFades) MaterialFade[m] = p.HostAltMaterialAlpha(ds);
        }
        int n = p.HostAltNodeCount;
        if (n == 0) return null; // not posed yet (the DS model's first Draw comes first)
        _altPose ??= new HdAltPose(Body);
        _altPose.Pose(p.HostAltNode, n);
        (_, int bone, string? flicker, float hot, float depth) = _altPose.Orb;
        (Vector3, float, float)? orb = bone >= 0 && pass == SuitPass.Opaque && alpha > 0
            ? (_altPose.OrbAt()!.Value, flicker != null ? 1f - depth * (1f - p.HostAltMaterialAlpha(flicker)) : 1f, hot) : null;
        Draw(null, null, Matrix4.Identity, view, proj, pass, alpha, flash);
        return Failed ? null : orb;
    }
}
