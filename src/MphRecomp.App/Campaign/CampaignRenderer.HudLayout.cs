using System;
using System.Collections.Generic;
using MphRead;
using MphRead.Entities;
using MphRecomp.Config;

namespace MphRecomp.App;

// The custom HUD (owner 2026-11-15, wave 2): DrawHud's items moved, sized, faded or hidden per HUD element
// (Hud/HudLayout.cs holds the edits, Hud/HudEditor.cs edits them over the paused game). MphRead tags which items belong to
// which element (Scene.HostHudTag, recorded while Scene.HostHudElementsOn); here each element gets one transform a frame:
// size about its shipped centre, then that centre moved to its stored place. The reticle only sizes, about its own
// centre, and the aim view still moves it after (LookReticleShift). Display only: nothing in the game reads any of it, so
// replays and matches play the same. Dev builds only for now (RecompSettings.PublicBuild: no tags, no edits).
internal sealed partial class CampaignRenderer
{
    HudLayout _hudLayout = new();
    bool _hudLayoutLoaded, _hudLayoutOn;
    Hunter? _hudHomeHunter;
    bool _hudHomePrime;
    int[] _hudItemElement = new int[256]; // HUD item -> element index this frame (-1: none)
    int _hudItemElements;
    readonly List<string> _hudFrameIds = new();
    readonly List<HudLayout.Box> _hudFrameBoxes = new();
    // per element index: scale, the centre it scales about, where that centre goes (pixels), opacity, hidden
    float[] _hudElScale = new float[32], _hudElHx = new float[32], _hudElHy = new float[32], _hudElTx = new float[32],
        _hudElTy = new float[32], _hudElAlpha = new float[32];
    bool[] _hudElHidden = new bool[32];
    static readonly string[] ScreenParts = { HudLayout.Helmet, HudLayout.Visor };
    readonly List<(string Id, float X, float Y, int Align, float W, float H)> _hudSpots = new();

    static readonly string? DevHudStyle = RecompSettings.PublicBuild ? null : Environment.GetEnvironmentVariable("MPH_DEV_HUDSTYLE");

    // the main menu's CUSTOMIZE HUD: draw this working copy (kept across its views of each hunter; not loaded from the
    // settings again)
    internal void UseHudLayout(HudLayout layout)
    {
        _hudLayout = layout;
        _hudLayoutLoaded = true;
    }

    // DrawHud's start, its HUD program bound: this frame's element transforms (false: nothing to change, draw as recorded)
    bool HudLayoutPrepare(Scene scene)
    {
        Scene.HostHudElementsOn = true; // (every build since 0.6.0-beta, which ships CUSTOMIZE HUD; owner passed it 2026-12-01)
        _hudLayoutOn = false;
        if (!Scene.HostHudElementsOn)
        {
            PlayerEntity.HostMatchTimeAlways = false;
            PlayerEntity.HostMissilesOwn = PlayerEntity.HostMissilesDraw = false;
            return false;
        }
        HudLayout layout = _hudLayout;
        if (PauseMenu != null) PauseMenu.HudHost ??= layout;
        if (!_hudLayoutLoaded)
        {
            _hudLayoutLoaded = true;
            try
            {
                layout.Load(RecompSettings.Load(SettingsPath));
                if (DevHudStyle != null) layout.DevStyleAll(DevHudStyle);
            }
            catch (Exception ex)
            {
                Log.Warn("MPHHud", "layout: " + ex.Message);
            }
        }
        Hunter? hunter = _host?.Player?.Hunter;
        layout.HunterIndex = (int)(PlayerEntity.HudOwner?.Hunter ?? hunter ?? Hunter.Samus);
        layout.SetHunter(HudKeyNow()); // whose HUD profile (P4: per hunter, CampaignRenderer.HudStyle.cs)
        // the TIMER part: the clock in play (the game's shows only over the held scoreboard; the next step's HUD records it,
        // PlayerHud HostMatchTimeAlways). It ships hidden, HudLayout.ShipsHidden: SHOW turns it on in any style; the editor shows it faintly while hidden)
        PlayerEntity.HostMatchTimeAlways = !layout.IsHidden("timer") || layout.Editing;
        // MISSILES: split off a COMPACT / MINIMAL AMMO by AMMO's SPLIT MISSILES box (HudLayout.MissilesSplit); not split,
        // the missiles are AMMO's as in the game and there's no MISSILES part to pick
        PlayerEntity.HostMissilesOwn = PlayerEntity.HostMissilesDraw = layout.MissilesSplit;
        if (!layout.MissilesSplit && layout.Homes.Remove("missiles"))
        {
            layout.Order.Remove("missiles");
            _hudMphHomes.Remove("missiles");
        }
        if (layout.Width != _width || layout.Height != _height || hunter != _hudHomeHunter || PlayerEntity.HostPrimeHud != _hudHomePrime)
        {
            layout.Homes.Clear();
            layout.Order.Clear();
            _hudMphHomes.Clear();
            layout.Width = _width;
            layout.Height = _height;
            _hudHomeHunter = hunter;
            _hudHomePrime = PlayerEntity.HostPrimeHud;
        }
        int items = scene.HudItemCount;
        if (_hudItemElement.Length < items) Array.Resize(ref _hudItemElement, Math.Max(items, _hudItemElement.Length * 2));
        Array.Fill(_hudItemElement, -1, 0, items);
        _hudItemElements = items;
        _hudFrameIds.Clear();
        _hudFrameBoxes.Clear();
        _hudStyleDraws.Clear();
        layout.Live.Clear();
        float w = _width, h = _height;
        int ranges = scene.HudElementRangeCount;
        for (int r = 0; r < ranges; r++)
        {
            Scene.HostHudElementRange range = scene.GetHudElementRange(r);
            // (the weapon icon is AMMO's, owner 2026-11-30: "weapon should be combined with ammo and mph should show them
            // together like they normally are": one part, moved, sized and faded as one)
            string rid = range.Id == "weapon" ? "ammo" : range.Id;
            int e = _hudFrameIds.IndexOf(rid);
            if (e < 0)
            {
                e = _hudFrameIds.Count;
                _hudFrameIds.Add(rid);
                _hudFrameBoxes.Add(new HudLayout.Box { Left = float.MaxValue, Top = float.MaxValue, Right = float.MinValue, Bottom = float.MinValue });
                HudStyleArrays(e + 1);
                _hudElFirst[e] = -1;
                _hudElCount[e] = 0;
                _hudElItemAlpha[e] = 0;
            }
            HudLayout.Box box = _hudFrameBoxes[e];
            int end = Math.Min(range.End, items);
            for (int i = range.Start; i < end; i++)
            {
                _hudItemElement[i] = e;
                Scene.HostHudItem item = scene.GetHudItem(i);
                if (_hudElFirst[e] < 0) _hudElFirst[e] = i;
                _hudElCount[e]++;
                _hudElItemAlpha[e] = MathF.Max(_hudElItemAlpha[e], item.Alpha);
                // NDC (Y up) to pixels (Y down)
                float l = (item.Left + 1) / 2 * w, rt = (item.Right + 1) / 2 * w;
                float t = (1 - item.Top) / 2 * h, b = (1 - item.Bottom) / 2 * h;
                box.Left = MathF.Min(box.Left, MathF.Min(l, rt));
                box.Right = MathF.Max(box.Right, MathF.Max(l, rt));
                box.Top = MathF.Min(box.Top, MathF.Min(t, b));
                box.Bottom = MathF.Max(box.Bottom, MathF.Max(t, b));
            }
            _hudFrameBoxes[e] = box;
        }
        int elements = _hudFrameIds.Count;
        if (_hudElScale.Length < elements)
        {
            int n = elements * 2;
            Array.Resize(ref _hudElScale, n); Array.Resize(ref _hudElHx, n); Array.Resize(ref _hudElHy, n);
            Array.Resize(ref _hudElTx, n); Array.Resize(ref _hudElTy, n); Array.Resize(ref _hudElAlpha, n);
            Array.Resize(ref _hudElHidden, n);
        }
        HudStyleArrays(elements);
        bool any = layout.Editing;
        bool styleRead = false;
        for (int e = 0; e < elements; e++)
        {
            string id = _hudFrameIds[e];
            HudLayout.Box raw = _hudFrameBoxes[e];
            _hudElScale[e] = 1;
            _hudElAlpha[e] = 1;
            _hudElHidden[e] = false;
            _hudElArt[e] = false;
            _hudElSkipItem[e] = -1;
            _hudElHx[e] = _hudElTx[e] = 0;
            _hudElHy[e] = _hudElTy[e] = 0;
            if (raw.Right < raw.Left) continue; // (no items in its ranges)
            layout.Live.Add(id);
            if (_hudMphHomes.TryGetValue(id, out HudLayout.Box mph))
            {
                mph.Left = MathF.Min(mph.Left, raw.Left);
                mph.Top = MathF.Min(mph.Top, raw.Top);
                mph.Right = MathF.Max(mph.Right, raw.Right);
                mph.Bottom = MathF.Max(mph.Bottom, raw.Bottom);
            }
            else
            {
                mph = raw;
            }
            _hudMphHomes[id] = mph;
            if (!layout.Order.Contains(id)) layout.Order.Add(id);
            // its style (P3): our version's box at the MPH part's corner, or the game's items smaller / without the frame
            HudLayout.Box home = HudStyleBox(e, id, mph, ref styleRead, out float itemScale, out bool art);
            layout.Homes[id] = home;
            _hudElHx[e] = mph.CentreX;
            _hudElHy[e] = mph.CentreY;
            _hudElTx[e] = home.CentreX;
            _hudElTy[e] = home.CentreY;
            _hudElScale[e] = itemScale;
            _hudElArt[e] = art;
            if (art || itemScale != 1 || _hudElSkipItem[e] >= 0) any = true;
            float editScale = 1;
            if (HudLayout.ShipsHidden(id) && layout.IsHidden(id))
            {
                any = true; // (TIMER ships hidden: no edit needed)
                _hudElHidden[e] = true;
            }
            if (layout.Edits.TryGetValue(id, out LayoutEdit? edit) && !edit.IsDefault)
            {
                any = true;
                editScale = LayoutEdit.ClampScale(edit.Scale);
                _hudElScale[e] = itemScale * editScale;
                _hudElAlpha[e] = Math.Clamp(edit.Opacity, 0, 1);
                _hudElHidden[e] = layout.IsHidden(id);
                if (HudLayout.Movable(id))
                {
                    (_hudElTx[e], _hudElTy[e]) = layout.Centre(id, home, edit);
                }
                else
                {
                    // the reticle: about its own centre this frame (it stays on the aim)
                    _hudElHx[e] = _hudElTx[e] = raw.CentreX;
                    _hudElHy[e] = _hudElTy[e] = raw.CentreY;
                }
            }
            if (art)
            {
                // drawn after the HUD's items (HudStyleEmit), where the editor shows the part
                float alpha = _hudElAlpha[e] * (id == "messages" ? 1 : Math.Clamp(_hudElItemAlpha[e], 0, 1));
                if (_hudElHidden[e]) alpha *= layout.Editing ? 0.25f : 0;
                float s = editScale;
                _hudStyleDraws.Add((id, layout.Style(id), _hudElTx[e] - home.Width * s / 2, _hudElTy[e] - home.Height * s / 2,
                    _height / 192f * s, alpha, home.Width / (_height / 192f)));
            }
        }
        _hudLayoutOn = any;
        // the editor: this mode's parts that haven't drawn yet (a pickup not held, the clock that shows only over the
        // scoreboard, the octolith not carried...) get the box where they'd show (PlayerHostHudState.cs HostHudSpots), so
        // they can still be picked, moved or styled; their real box replaces it once they draw
        if (layout.Editing && PlayerEntity.HudOwner is PlayerEntity spotOwner)
        {
            spotOwner.HostHudSpots(_hudSpots);
            float ux = w / 256f, uy = h / 192f;
            foreach ((string id, float sx, float sy, int align, float sw, float sh) in _hudSpots)
            {
                if (layout.Homes.ContainsKey(id)) continue;
                if (id == "missiles" && !layout.MissilesSplit) continue;
                if (HudStyleSpot(id, out HudLayout.Box styled))
                {
                    layout.Homes[id] = styled;
                    if (!layout.Order.Contains(id)) layout.Order.Add(id);
                    continue;
                }
                float bw = sw * uy, bh = sh * uy, x = sx * ux, y = sy * uy;
                float left = align == 0 ? x : align == 1 ? x - bw : x - bw / 2;
                layout.Homes[id] = new HudLayout.Box { Left = left, Top = y, Right = left + bw, Bottom = y + bh };
                if (!layout.Order.Contains(id)) layout.Order.Add(id);
            }
        }
        // the helmet frame and visor tint as editor parts (the whole screen), while the player's helmet shows
        // (PlayerHud.cs Layer1-3: not HUD items, so no transform here; the editor writes their opacity settings)
        PlayerEntity? owner = PlayerEntity.HudOwner;
        if (owner != null && !owner.IsAltForm && !PlayerEntity.HostNoHelmet && !PlayerEntity.HostOutsideHead && !owner.HostSeated)
        {
            var screen = new HudLayout.Box { Left = 3, Top = 3, Right = w - 3, Bottom = h - 3 };
            foreach (string id in ScreenParts)
            {
                layout.Homes[id] = screen;
                layout.Live.Add(id);
            }
        }
        // (last in the editor's L / R order, after the HUD's own parts, however late those first drew)
        foreach (string id in ScreenParts)
        {
            if (!layout.Homes.ContainsKey(id)) continue;
            int at = layout.Order.IndexOf(id);
            if (at >= 0 && at >= layout.Order.Count - ScreenParts.Length) continue;
            if (at >= 0) layout.Order.RemoveAt(at);
            layout.Order.Add(id);
        }
        if (layout.Editing)
        {
            // the editor: the world dimmed under the HUD so its parts stand out (the touch layout editor's 40%)
            GlNative.Uniform1i(HU("use_mask"), 0);
            GLES30.GlUniform4f(HU("fade_color"), 0, 0, 0, 0.4f);
            DrawHudQuad(-1, 1, 1, -1);
            GLES30.GlUniform4f(HU("fade_color"), 0, 0, 0, 0);
        }
        return any;
    }

    // one HUD item with its element's edit: false = not drawn (hidden; the editor shows it faintly)
    bool HudLayoutItem(int i, ref float left, ref float right, ref float top, ref float bottom, ref float alpha)
    {
        if (!_hudLayoutOn || i >= _hudItemElements) return true;
        int e = _hudItemElement[i];
        if (e < 0) return true;
        if (_hudElArt[e] || i == _hudElSkipItem[e]) return false; // (a style of ours draws it, CampaignRenderer.HudStyle.cs)
        if (_hudElHidden[e])
        {
            if (!_hudLayout.Editing) return false;
            alpha *= 0.25f;
        }
        alpha *= _hudElAlpha[e];
        float s = _hudElScale[e];
        float hx = _hudElHx[e], hy = _hudElHy[e], tx = _hudElTx[e], ty = _hudElTy[e];
        if (s == 1 && hx == tx && hy == ty) return true;
        float w = _width, h = _height;
        left = (tx + ((left + 1) / 2 * w - hx) * s) / w * 2 - 1;
        right = (tx + ((right + 1) / 2 * w - hx) * s) / w * 2 - 1;
        top = 1 - (ty + ((1 - top) / 2 * h - hy) * s) / h * 2;
        bottom = 1 - (ty + ((1 - bottom) / 2 * h - hy) * s) / h * 2;
        return true;
    }
}
