using System;
using System.Collections.Generic;
using MphRead;
using MphRead.Entities;
using MphRecomp.Config;
using MphRecomp.Frontend;

namespace MphRecomp.App;

// The HUD editor's part styles in the match / campaign view (P3; Hud/HudStyleArt.cs draws them) and whose HUD profile
// is drawn (P4; Config/HudProfiles.cs). A part with PRIME / COMPACT / MINIMAL has the game's items left out
// (CampaignRenderer.HudLayout.cs) and our version drawn after the HUD's items, with the reticle's draw list; the radar and
// mini map keep the game's items (COMPACT smaller, MINIMAL without the frame). Display only, dev builds only.
internal sealed partial class CampaignRenderer
{
    // per element: the game's (MPH) box, the union since the screen / hunter / HUD style last changed (HudLayout.Homes is
    // the box as styled, which the editor shows and picks)
    readonly Dictionary<string, HudLayout.Box> _hudMphHomes = new();
    readonly HudStyleArt.Frame _hudStyleFrame = new();
    readonly List<(string Id, string Style, float X, float Y, float U, float Alpha, float W)> _hudStyleDraws = new();
    MenuFont? _hudStyleFont;
    bool[] _hudElArt = new bool[32];
    int[] _hudElSkipItem = new int[32], _hudElFirst = new int[32], _hudElCount = new int[32];
    float[] _hudElItemAlpha = new float[32];

    // the HUD profile drawn now: the menu preview's hunter, else the HUD owner's seat (its app character: the Trooper,
    // Dark Samus, Zero Suit Samus), else the campaign's
    string HudKeyNow()
    {
        if (_hudLayout.KeyOverride is string key) return key;
        PlayerEntity? owner = PlayerEntity.HudOwner;
        Hunter hunter = owner?.Hunter ?? _host?.Player?.Hunter ?? _hunter;
        string? character = _character;
        if (_matchSettings != null && owner != null && owner.SlotIndex >= 0 && owner.SlotIndex < _matchSettings.Players.Count)
        {
            character = _matchSettings.Players[owner.SlotIndex].Character;
        }
        return HudProfiles.KeyFor((int)hunter, character);
    }

    void HudStyleArrays(int n)
    {
        if (_hudElArt.Length >= n) return;
        Array.Resize(ref _hudElArt, n);
        Array.Resize(ref _hudElSkipItem, n);
        Array.Resize(ref _hudElFirst, n);
        Array.Resize(ref _hudElCount, n);
        Array.Resize(ref _hudElItemAlpha, n);
    }

    // what the styled parts show this frame (once a frame, only while a part has a style)
    void HudStyleRead()
    {
        PlayerEntity? owner = PlayerEntity.HudOwner;
        HudStyleArt.Frame f = _hudStyleFrame;
        if (owner == null)
        {
            f.Messages.Clear();
            return;
        }
        owner.HostHudRead(ref f.State);
        f.Target = owner.HostTargetBar;
        f.Opponent = owner.HostOpponentBar;
        owner.HostHudMessages(f.Messages);
        ColorRgba c = owner.HostHudColor;
        f.R = c.Red / 255f;
        f.G = c.Green / 255f;
        f.B = c.Blue / 255f;
    }

    // an element's style for this frame: its box (pixels, before the editor's edit), the scale of the game's items in it
    // and whether our art replaces them
    HudLayout.Box HudStyleBox(int e, string id, HudLayout.Box mph, ref bool read, out float itemScale, out bool art)
    {
        itemScale = 1;
        art = false;
        _hudElSkipItem[e] = -1;
        string style = _hudLayout.Style(id);
        if (style == HudStyles.Auto || style == HudStyles.Mph) return mph;
        float u = _height / 192f;
        if (HudStyleArt.Drawn(id))
        {
            if (!read)
            {
                HudStyleRead();
                read = true;
            }
            if (id == "messages") mph = HudMessagesPin();
            if (HudLayout.Slides(id)) mph.Bottom += HudLayout.SlideDs * u; // (placed by its whole slide, as it always was)
            (float w, float h) = HudStyleArt.Size(id, style, _hudStyleFrame, mph.Width / u);
            art = true;
            // MISSILES under AMMO's box (side by side, as the MPH bars sit, the two styled boxes would overlap)
            if (id == "missiles" && _hudLayout.Homes.TryGetValue("ammo", out HudLayout.Box ammo))
            {
                float left = MathF.Max(u * 2, ammo.Right - w * u), top = ammo.Bottom + 2 * u;
                if (top + h * u > _height - 2 * u) top = ammo.Top - 2 * u - h * u;
                return new HudLayout.Box { Left = left, Top = top, Right = left + w * u, Bottom = top + h * u };
            }
            return HudStyleArt.Place(mph, w * u, h * u, _width, _height);
        }
        if (id is "radar" or "minimap")
        {
            if (style == HudStyles.Compact)
            {
                itemScale = 0.7f;
                return HudStyleArt.Place(mph, mph.Width * 0.7f, mph.Height * 0.7f, _width, _height);
            }
            if (style == HudStyles.Minimal)
            {
                // the radar's frame is its first item (PlayerPrimeHud DrawRadar); the 2D mini map's its second (map,
                // frame, marker; the 3D one has none)
                if (id == "radar") _hudElSkipItem[e] = _hudElFirst[e];
                else if (_hudElCount[e] >= 3) _hudElSkipItem[e] = _hudElFirst[e] + 1;
            }
        }
        return mph;
    }

    // the COMPACT / MINIMAL MESSAGES box's fixed span (PlayerHud.cs HostMessageSpan), pixels
    HudLayout.Box HudMessagesPin()
    {
        float ux = _width / 256f, uy = _height / 192f;
        (float top, float bottom) = PlayerEntity.HostMessageSpan;
        float half = PlayerEntity.HostMessageHalfWidth * uy;
        return new HudLayout.Box { Left = 128 * ux - half, Right = 128 * ux + half, Top = top * uy, Bottom = bottom * uy };
    }

    // a styled part's box where it hasn't drawn yet (the editor's spot boxes): MESSAGES' fixed one, and the
    // alt form's parts, as HudStyleBox places them from the game's box
    bool HudStyleSpot(string id, HudLayout.Box spot, out HudLayout.Box home)
    {
        home = default;
        if (id != "messages" && !HudLayout.Slides(id)) return false;
        string style = _hudLayout.Style(id);
        if (style == HudStyles.Auto || style == HudStyles.Mph) return false;
        HudStyleRead();
        float u = _height / 192f;
        HudLayout.Box mph = id == "messages" ? HudMessagesPin() : spot;
        if (id != "messages") mph.Bottom += HudLayout.SlideDs * u;
        (float w, float h) = HudStyleArt.Size(id, style, _hudStyleFrame, mph.Width / u);
        home = HudStyleArt.Place(mph, w * u, h * u, _width, _height);
        return true;
    }

    // the styled parts' font, a custom reticle's textures and the COMPACT weapon icons made ahead while the game waits
    // (RoomWarmGl, its queue dry, each frame): one piece a frame. Made on the first frame each drew, they read ROM files and
    // made ~5.5 MB of garbage at the first spawn, inside a 36-51 ms frame (Odin 2026-12-20, COMPACT parts and a drawn
    // reticle, spirit1dm1 and a vanilla arena alike); the other weapons' icons at their first pick
    int _hudWarmStep;
    static readonly BeamType[] HudWarmBeams =
    {
        BeamType.PowerBeam, BeamType.Missile, BeamType.VoltDriver, BeamType.Battlehammer, BeamType.Imperialist,
        BeamType.Judicator, BeamType.Magmaul, BeamType.ShockCoil, BeamType.OmegaCannon, BeamType.PirateBlaster,
        BeamType.HyperBeam,
    };

    void HudStyleWarm()
    {
        if (_hudWarmStep < 0 || !_hudLayoutLoaded) return;
        long t = System.Diagnostics.Stopwatch.GetTimestamp();
        int step = _hudWarmStep++;
        if (step == 0)
        {
            foreach (string id in HudLayout.Parts)
            {
                string style = _hudLayout.Style(id);
                if (HudStyleArt.Drawn(id) && style != HudStyles.Auto && style != HudStyles.Mph)
                {
                    _hudWarmStyled = true;
                    break;
                }
            }
            if (_hudWarmStyled) _hudStyleFont ??= new MenuFont(_hudRetTextures);
            _ = PlayerEntity.HudOwner?.HostHudColor; // (reads the energy bar's art the first time)
        }
        else if (step <= 2)
        {
            // the reticle, then the Imperialist's scope (HudReticleDraw's own call, into a list that's thrown away: the
            // textures are kept in _hudRetTextures by name)
            string id = step == 1 ? "reticle" : "sniper";
            HudReticle reticle = _hudLayout.ReticleOf(id);
            if (!reticle.IsGame)
            {
                var scratch = new UiDrawList(_hudRetTextures);
                ReticleArt.DrawnTextures = true;
                // (at its size in play: at size 1 a small GAP rounds to none, and the texture made was the one without parts)
                float px = _height / 192f * (_hudLayout.Edits.TryGetValue(id, out LayoutEdit? edit) ? LayoutEdit.ClampScale(edit.Scale) : 1);
                ReticleArt.Emit(scratch, reticle, 0, 0, px, 1, 0, false, _hudLayout.HunterIndex, fireFrames: id != "sniper");
                ReticleArt.DrawnTextures = false;
            }
        }
        else if (_hudWarmStyled && step - 3 < HudWarmBeams.Length)
        {
            PlayerEntity? owner = PlayerEntity.HudOwner ?? PlayerEntity.Main;
            int hunter = owner == null ? -1 : (int)owner.Hunter;
            string? file = hunter >= 0 && hunter < MphRead.Hud.HudElements.HunterObjects.Count
                ? MphRead.Hud.HudElements.HunterObjects[hunter].WeaponIcon : null;
            _hudRetList ??= new UiDrawList(_hudRetTextures);
            HudStyleArt.WarmIcon(_hudRetList, HudWarmBeams[step - 3], file);
        }
        else
        {
            _hudWarmStep = -1;
            Log.Info("MPHPerf", $"hud parts made ahead: {step} pieces over {step} frames, {_hudWarmMs:0.0} ms in all, the most {_hudWarmMax:0.0} ms in a frame");
            return;
        }
        double ms = System.Diagnostics.Stopwatch.GetElapsedTime(t).TotalMilliseconds;
        _hudWarmMs += ms;
        _hudWarmMax = Math.Max(_hudWarmMax, ms);
    }

    // the styled parts and the drawn reticle laid out and drawn once while the game waits for you to spawn, before the
    // frame's clear wipes them: their first layout and draw were 6 ms of the first spawn's frame (Odin 12-23)
    bool _hudDrawWarmed;

    void WarmHudDraw()
    {
        if (_hudDrawWarmed || _hudWarmStep >= 0 || !_hudLayoutLoaded || PlayerEntity.HudOwner is not PlayerEntity owner || !MainWaitsToSpawn()) return;
        _hudDrawWarmed = true;
        long t = System.Diagnostics.Stopwatch.GetTimestamp();
        _hudStyleDraws.Clear();
        float u = _height / 192f;
        var spot = new HudLayout.Box { Left = _width * 0.4f, Right = _width * 0.6f, Top = _height * 0.4f, Bottom = _height * 0.6f };
        bool read = false;
        foreach (string id in HudLayout.Parts)
        {
            string style = _hudLayout.Style(id);
            if (!HudStyleArt.Drawn(id) || style == HudStyles.Auto || style == HudStyles.Mph) continue;
            if (!read) HudStyleRead();
            read = true;
            (float w, float h) = HudStyleArt.Size(id, style, _hudStyleFrame, spot.Width / u);
            HudLayout.Box home = HudStyleArt.Place(spot, w * u, h * u, _width, _height);
            if (_hudLayout.Edits.TryGetValue(id, out LayoutEdit? edit) && HudLayout.Movable(id)) _ = _hudLayout.Centre(id, home, edit);
            _hudStyleDraws.Add((id, style, home.Left, home.Top, u, 1, w));
        }
        HudReticle reticle = _hudLayout.ReticleOf("reticle");
        (bool on, float alpha) was = (_hudRetOn, _hudRetAlpha);
        _hudRetOn = !reticle.IsGame;
        if (_hudRetOn)
        {
            _ = ReticleArt.HunterArt((int)owner.Hunter, scope: false);
            (_hudRetReticle, _hudRetSniper, _hudRetOnFoe, _hudRetFrame) = (reticle, false, false, 0);
            (_hudRetCx, _hudRetCy, _hudRetAlpha) = (_width / 2f, _height / 2f, 1);
            _hudRetPx = u * (_hudLayout.Edits.TryGetValue("reticle", out LayoutEdit? size) ? LayoutEdit.ClampScale(size.Scale) : 1);
        }
        GLES30.GlDisable(GLES30.GlDepthTest);
        GLES30.GlEnable(GLES30.GlBlend);
        HudReticleDraw();
        GLES30.GlUseProgram(_program);
        GLES30.GlEnable(GLES30.GlDepthTest);
        int parts = _hudStyleDraws.Count;
        _hudStyleDraws.Clear();
        (_hudRetOn, _hudRetAlpha) = was;
        Log.Info("MPHPerf", $"hud drawn ahead: {parts} styled parts{(reticle.IsGame ? "" : " and the reticle")} in {System.Diagnostics.Stopwatch.GetElapsedTime(t).TotalMilliseconds:0.0} ms");
    }

    bool _hudWarmStyled;
    double _hudWarmMs, _hudWarmMax;

    // after DrawHud's items (HudReticleDraw): the styled parts into the overlay's list
    void HudStyleEmit(UiDrawList list)
    {
        if (_hudStyleDraws.Count == 0) return;
        _hudStyleFont ??= new MenuFont(_hudRetTextures);
        foreach ((string id, string style, float x, float y, float u, float alpha, float w) in _hudStyleDraws)
        {
            if (alpha <= 0.004f) continue;
            HudStyleArt.Emit(list, _hudStyleFont, id, style, _hudStyleFrame, x, y, u, alpha, w);
        }
    }
}
