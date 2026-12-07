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

    // a styled part's box where it hasn't drawn yet (the editor's spot boxes): only MESSAGES has a fixed one
    bool HudStyleSpot(string id, out HudLayout.Box home)
    {
        home = default;
        if (id != "messages") return false;
        string style = _hudLayout.Style(id);
        if (style == HudStyles.Auto || style == HudStyles.Mph) return false;
        HudStyleRead();
        float u = _height / 192f;
        HudLayout.Box mph = HudMessagesPin();
        (float w, float h) = HudStyleArt.Size(id, style, _hudStyleFrame, mph.Width / u);
        home = HudStyleArt.Place(mph, w * u, h * u, _width, _height);
        return true;
    }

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
