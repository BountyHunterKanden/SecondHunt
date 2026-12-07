using MphRead;
using MphRead.Entities;
using MphRecomp.Arenas;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// The dev placer's props (Main Gyro Chamber's Cliff Crate, owner 2026-12-01, PlacedProps): each placed one drawn as its
// model's arena.bin pass where it stands, and while the placer has the prop picked, a see-through preview of the real crate
// where SELECT would put it, turned the way you look (PickupPlacer.cs keeps it). Called from CampaignArena.DrawCrates.
internal sealed partial class CampaignRenderer
{
    // the placer's preview: the prop, its floor spot and its turn (null: nothing picked or the aim reaches no floor)
    (PlacedProps.PropModel Model, Vector3 Floor, float Yaw)? _propPreview;
    const float PreviewAlpha = 0.55f;

    void AddPlacedProps(Scene scene)
    {
        foreach (EnemyInstanceEntity e in scene.GetEnemyInstanceEntities())
        {
            if (e is PlacedPropEntity p && !p.Hidden) _crates.Add((p.World, false, p.Light, p.Model.Pass, 1, null));
            // a mode's own glass (Main Gyro Chamber's Capture pane, ModeGlass): its pass in place, lit as the world's glass
            else if (e is ModeGlassEntity g) _crates.Add((Matrix4.Identity, false, null, g.Pane.Pass, 1, null));
        }
        if (_placing && _propPreview is var (model, floor, yaw))
        {
            // a negative fade: drawn see-through at that alpha (DrawProps, as the turret seen from its seat)
            _crates.Add((PlacedProps.Model(floor, yaw), false, PlacedProps.LightAt(model, PlacedProps.Center(model, floor, yaw)), model.Pass, -PreviewAlpha, null));
        }
    }
}
