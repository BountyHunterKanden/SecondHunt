using OpenTK.Mathematics;

namespace MphRecomp.App;

// The HD trophy skins' alt-form bombs (Core HdBomb, bodies/SSBBKandenBomb): one bone, the bomb's own node, put at the bomb's
// world matrix (BombEntity.Transform, as MphRead draws its model). Drawn by CampaignRenderer's MatchHdBomb.cs in the DS
// bomb's place.
internal sealed partial class CampaignRetroBody
{
    public void DrawHdBomb(Matrix4 world, Matrix4 view, Matrix4 proj, SuitPass pass)
    {
        for (int b = 0; b < Body.World.Length; b++) Body.World[b] = world;
        Draw(null, null, Matrix4.Identity, view, proj, pass, 1f, false);
    }
}
