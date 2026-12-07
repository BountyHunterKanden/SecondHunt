using System;
using MphRead;
using MphRead.Entities;
using MphRecomp.Config;
using MphRecomp.Frontend;

namespace MphRecomp.App;

// The custom reticle in the match / campaign view (the HUD editor's P2, owner 2026-11-15; Config/HudReticle.cs): while
// the player has one, the game's reticle items (the HUD's "reticle" element) are left out and our layers draw at the same
// spot (the reticle element's centre, plus the aim view's shift, CampaignLookAhead.cs), at the same scale (the game's
// reticle sizes with the view: its drawn height over its art's height = pixels per DS pixel) times the HUD editor's
// SIZE and OPACITY for the reticle. The Imperialist's scope is its own part, IMPERIALIST RETICLE ("sniper", owner
// 2026-11-29 "the imp reticle needs to be specifically editable ... in the hud editor"): its own layers, sized from the
// game's scope art, the game's scope while it has none. The game's own reticle stays for the Scout Drone's aim and the
// scan visor (the game draws no reticle there). Display only: nothing in the game reads any of it. Dev builds only,
// like the rest of the custom HUD (Scene.HostHudElementsOn).
internal sealed partial class CampaignRenderer
{
    readonly UiTextureCache _hudRetTextures = new();
    readonly UiGlDrawer _hudRetDrawer = new();
    UiDrawList? _hudRetList;
    bool _hudRetOn;
    int _hudRetElement = -1;
    float _hudRetCx, _hudRetCy, _hudRetPx, _hudRetAlpha;
    int _hudRetFrame;
    bool _hudRetOnFoe;
    HudReticle _hudRetReticle = new();

    void HudReticleGlReset() => _hudRetDrawer.Init();

    // dev test hook: MPH_DEV_HUDEDIT=main|reticle opens the pause's HUD editor (on its RETICLE page) after
    // MPH_DEV_HUDEDIT_AT HUD frames (default 240), for screenshots; dev builds only
    static readonly string? DevHudEdit = RecompSettings.PublicBuild ? null : Environment.GetEnvironmentVariable("MPH_DEV_HUDEDIT");
    int _devHudEditFrame;

    void DevHudEditStep()
    {
        if (DevHudEdit == null || PauseMenu == null) return;
        int at = int.TryParse(Environment.GetEnvironmentVariable("MPH_DEV_HUDEDIT_AT"), out int n) ? n : 240;
        int f = _devHudEditFrame++;
        if (f == at) _openPauseMenu = true;
        if (f == at + 10) PauseMenu.DevOpenHudEditor(DevHudEdit);
    }

    // after HudLayoutPrepare: is a custom reticle replacing the game's this frame, and where
    void HudReticlePrepare(Scene scene, bool reticleMoves, float reticleDx, float reticleDy)
    {
        DevHudEditStep();
        _hudRetOn = false;
        _hudRetElement = -1;
        if (!Scene.HostHudElementsOn) return;
        PlayerEntity player = PlayerEntity.HudOwner;
        if (player == null || player.IsAltForm) return;
        string id = player.HostSniperReticle ? "sniper" : "reticle";
        HudReticle reticle = _hudLayout.ReticleOf(id);
        if (reticle.IsGame) return;
        int e = _hudFrameIds.IndexOf(id);
        if (e < 0) return;
        HudLayout.Box box = _hudFrameBoxes[e];
        if (box.Right <= box.Left) return;
        // the game's reticle alpha (RETICLE OPACITY, the zoom-ready fade) from its first item
        int item = Array.IndexOf(_hudItemElement, e, 0, _hudItemElements);
        if (item < 0) return;
        float alpha = scene.GetHudItem(item).Alpha;
        MphRead.Hud.HudObject? art = ReticleArt.HunterArt((int)player.Hunter, scope: id == "sniper");
        float artH = art?.Height ?? 32;
        _hudRetElement = e;
        _hudRetOn = true;
        float scale = 1;
        if (_hudLayout.Edits.TryGetValue(id, out LayoutEdit? edit))
        {
            if (edit.Hidden && !_hudLayout.Editing) { _hudRetOn = true; _hudRetAlpha = 0; return; }
            scale = LayoutEdit.ClampScale(edit.Scale);
            alpha *= Math.Clamp(edit.Opacity, 0, 1) * (edit.Hidden ? 0.25f : 1);
        }
        _hudRetAlpha = alpha;
        _hudRetPx = box.Height / artH * scale;
        _hudRetCx = box.CentreX;
        _hudRetCy = box.CentreY;
        if (reticleMoves)
        {
            _hudRetCx += reticleDx * _width / 2;
            _hudRetCy -= reticleDy * _height / 2;
        }
        _hudRetFrame = player.HostReticleFrame;
        _hudRetReticle = reticle;
        // ON ENEMY: only looked up when a layer has that colour (one ray a frame; display only)
        _hudRetOnFoe = false;
        foreach (ReticleLayer l in reticle.Layers)
        {
            if (string.IsNullOrEmpty(l.EnemyColor)) continue;
            _hudRetOnFoe = !_hudLayout.Editing && player.HostAimOnFoe();
            break;
        }
    }

    // DrawHud's item loop: one of the game's reticle items a custom reticle replaces
    bool HudReticleSkips(int i) => _hudRetOn && i < _hudItemElements && _hudItemElement[i] == _hudRetElement;

    // after DrawHud's items, before its screen fade: our layers (the HUD program is bound again after)
    // (with the HUD parts' styles, CampaignRenderer.HudStyle.cs: one list, one draw)
    void HudReticleDraw()
    {
        bool reticle = _hudRetOn && _hudRetAlpha > 0.004f;
        if (!reticle && _hudStyleDraws.Count == 0) return;
        _hudRetList ??= new UiDrawList(_hudRetTextures);
        _hudRetList.Clear();
        HudStyleEmit(_hudRetList);
        if (reticle) ReticleArt.Emit(_hudRetList, _hudRetReticle, _hudRetCx, _hudRetCy, _hudRetPx, _hudRetAlpha, _hudRetFrame, _hudRetOnFoe,
            _hudLayout.HunterIndex);
        _hudRetDrawer.Draw(_hudRetList, _width, _height, false);
        GLES30.GlBlendFunc(GLES30.GlSrcAlpha, GLES30.GlOneMinusSrcAlpha);
        GLES30.GlUseProgram(_hudProgram);
        GLES30.GlBindVertexArray(_hudVao);
        GLES30.GlBindSampler(0, _samplers[0]);
        GLES30.GlBindSampler(1, _samplers[0]);
    }
}
