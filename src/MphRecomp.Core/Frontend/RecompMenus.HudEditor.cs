using System;

// LOOK > HUD > CUSTOMIZE HUD (owner 2026-11-15, wave 2): opens the HUD editor over the paused game, where each part of
// the HUD (energy, ammo, the reticle...) can be moved, sized, faded or hidden (MphRecomp.App/Hud/HudEditor.cs; the
// choices are RecompSettings.HudLayouts). From the main menus it opens over a held view of an arena with your HUD in it
// (owner 2026-11-23: "bring a hud into the [menu] ... for the purpose of editing. Similar to how touch buttons is"; the
// App's MenuHudPreview.cs), not a match. Dev-only for now (HiddenInPublic).
namespace MphRecomp.Frontend
{
    public sealed partial class RecompMenus
    {
        private RowModel HudEditorRow() => new()
        {
            Label = "customize\nhud",
            Description = "move, resize, fade or hide each part of the hud, and make your own reticle.",
            Value = () => "EDIT",
            Step = _ => Requested?.Invoke(FrontendRequestKind.HudEditor),
            Action = true
        };
    }
}
