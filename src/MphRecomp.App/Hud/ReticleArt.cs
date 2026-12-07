using System;
using System.Collections.Generic;
using MphRead;
using MphRead.Hud;
using MphRecomp.Config;
using MphRecomp.Frontend;

namespace MphRecomp.App;

// Draws a custom reticle (Config/HudReticle.cs; the HUD editor's P2, owner 2026-11-15) into a UiDrawList: the match /
// campaign view at the aim point (CampaignRenderer.HudReticle.cs) and the editor's preview (HudEditor.Reticle.cs). Our
// shapes are made here, not art files: dots and circles as small textures made at their exact pixel size (smooth edges
// with the drawers' unfiltered sampling), lines as quads snapped to whole pixels, the X and chevron as turned quads. A
// hunter's reticle is that hunter's own HUD art from the player's ROM (its hud_targetcircle frames), on the frame the
// game's reticle shows now, so it draws in after a shot as the game's does.
internal static class ReticleArt
{
    static readonly Dictionary<int, HudObject?> s_hunterArt = new();
    // (a scope's key in the art and centring caches: hunter + this)
    const int ScopeKey = 100;

    // `px` = canvas pixels per DS pixel (the game's reticle scale); `frame` = the game reticle's frame now
    // `onEnemy`: the aim is on an enemy now (a layer's ON ENEMY colour replaces its colour)
    // `hunter`: the hunter playing (0-6), whose reticle colour a shape's HUNTER colour ("") is
    public static void Emit(UiDrawList list, HudReticle reticle, float cx, float cy, float px, float alpha, int frame, bool onEnemy = false,
        int hunter = -1)
    {
        cx = MathF.Round(cx);
        cy = MathF.Round(cy);
        foreach (ReticleLayer layer in reticle.Layers)
        {
            EmitLayer(list, layer, cx, cy, px, alpha, frame, onEnemy, hunter);
        }
    }

    public static void EmitLayer(UiDrawList list, ReticleLayer layer, float cx, float cy, float px, float alpha, int frame, bool onEnemy = false,
        int hunter = -1)
    {
        float a = Math.Clamp(layer.Opacity, 0, 1) * alpha;
        if (a <= 0.004f) return;
        string colour = onEnemy && !string.IsNullOrEmpty(layer.EnemyColor) ? layer.EnemyColor : layer.Color;
        (float r, float g, float b) = colour == "" && !layer.IsHunter ? HunterColour(hunter) : ReticleLayer.Rgb(colour);
        if (layer.IsHunter)
        {
            // tinted (a colour picked, or ON ENEMY now): a white copy of the art, its shading kept, so the tint is the
            // colour picked (a tint over Kanden's green would come out dark)
            string tint = onEnemy && !string.IsNullOrEmpty(layer.EnemyColor) ? layer.EnemyColor : layer.Color;
            EmitHunter(list, layer, cx, cy, px, a, frame, r, g, b, !string.IsNullOrEmpty(tint));
            return;
        }
        float size = layer.Size * 4 * px;                          // DS pixels -> canvas pixels
        float t = MathF.Max(1, MathF.Round(layer.Thickness * px));  // line width
        float gap = MathF.Round(layer.Gap * px);
        float o = layer.Outline ? MathF.Max(1, MathF.Round(px * 0.5f)) : 0;
        switch (layer.Kind)
        {
            case "dot":
                Disc(list, cx, cy, MathF.Max(1, MathF.Round(size)), 0, o, r, g, b, a);
                break;
            case "circle":
                Disc(list, cx, cy, MathF.Max(3, MathF.Round(size * 2)), t, o, r, g, b, a);
                break;
            case "cross":
            case "t":
            {
                float len = MathF.Max(1, MathF.Round(size));
                bool top = layer.Kind == "cross";
                // outlines first, so one arm's edge never covers another's colour
                for (int pass = 0; pass < (o > 0 ? 2 : 1); pass++)
                {
                    bool edge = o > 0 && pass == 0;
                    float e = edge ? o : 0;
                    float cr = edge ? 0 : r, cg = edge ? 0 : g, cb = edge ? 0 : b, ca = edge ? a * 0.85f : a;
                    float h0 = cx - MathF.Floor(t / 2), h1 = h0 + t;  // the vertical arms' columns
                    float v0 = cy - MathF.Floor(t / 2), v1 = v0 + t;  // the horizontal arms' rows
                    Rect(list, cx - gap - len - e, v0 - e, cx - gap + e, v1 + e, cr, cg, cb, ca);          // left
                    Rect(list, cx + gap - e + (t % 2), v0 - e, cx + gap + len + e + (t % 2), v1 + e, cr, cg, cb, ca); // right
                    Rect(list, h0 - e, cy + gap - e + (t % 2), h1 + e, cy + gap + len + e + (t % 2), cr, cg, cb, ca); // down
                    if (top) Rect(list, h0 - e, cy - gap - len - e, h1 + e, cy - gap + e, cr, cg, cb, ca); // up
                }
                break;
            }
            case "square":
            {
                float half = MathF.Max(2, MathF.Round(size));
                for (int pass = 0; pass < (o > 0 ? 2 : 1); pass++)
                {
                    bool edge = o > 0 && pass == 0;
                    float e = edge ? o : 0;
                    float cr = edge ? 0 : r, cg = edge ? 0 : g, cb = edge ? 0 : b, ca = edge ? a * 0.85f : a;
                    float x0 = cx - half, x1 = cx + half, y0 = cy - half, y1 = cy + half;
                    Rect(list, x0 - e, y0 - e, x1 + e, y0 + t + e, cr, cg, cb, ca);
                    Rect(list, x0 - e, y1 - t - e, x1 + e, y1 + e, cr, cg, cb, ca);
                    Rect(list, x0 - e, y0 + t - e, x0 + t + e, y1 - t + e, cr, cg, cb, ca);
                    Rect(list, x1 - t - e, y0 + t - e, x1 + e, y1 - t + e, cr, cg, cb, ca);
                }
                break;
            }
            case "x":
            {
                float len = MathF.Max(1, size);
                for (int pass = 0; pass < (o > 0 ? 2 : 1); pass++)
                {
                    bool edge = o > 0 && pass == 0;
                    float e = edge ? o : 0;
                    float cr = edge ? 0 : r, cg = edge ? 0 : g, cb = edge ? 0 : b, ca = edge ? a * 0.85f : a;
                    for (int k = 0; k < 4; k++)
                    {
                        float ang = MathF.PI / 4 + k * MathF.PI / 2;
                        Arm(list, cx, cy, MathF.Cos(ang), MathF.Sin(ang), gap - e, gap + len + e, t / 2 + e, cr, cg, cb, ca);
                    }
                }
                break;
            }
            case "chevron":
            {
                // a "^" whose point is the aim point
                float len = MathF.Max(2, size * 1.5f);
                for (int pass = 0; pass < (o > 0 ? 2 : 1); pass++)
                {
                    bool edge = o > 0 && pass == 0;
                    float e = edge ? o : 0;
                    float cr = edge ? 0 : r, cg = edge ? 0 : g, cb = edge ? 0 : b, ca = edge ? a * 0.85f : a;
                    float d = MathF.Sqrt(0.5f);
                    Arm(list, cx, cy, -d, d, -t / 2 - e, len + e, t / 2 + e, cr, cg, cb, ca);
                    Arm(list, cx, cy, d, d, -t / 2 - e, len + e, t / 2 + e, cr, cg, cb, ca);
                }
                break;
            }
        }
    }

    static void EmitHunter(UiDrawList list, ReticleLayer layer, float cx, float cy, float px, float a, int frame,
        float r, float g, float b, bool white)
    {
        int hunter = layer.HunterIndex;
        bool scope = layer.IsScope;
        HudObject? art = HunterArt(hunter, scope);
        if (scope) hunter += ScopeKey; // (its own textures and centring)
        if (art == null) return;
        int frames = Math.Max(1, art.CharacterData.Count / Math.Max(1, art.Width * art.Height));
        int f = Math.Clamp(frame, 0, frames - 1);
        UiTexture tex = list.Textures.GetOrAdd((white ? "ret:hw:" : "ret:h:") + hunter + ":" + f, () => Decode(art, f, white));
        float w = MathF.Round(art.Width * px * layer.Size), h = MathF.Round(art.Height * px * layer.Size);
        float x0 = MathF.Round(cx - w / 2), y0 = MathF.Round(cy - h / 2);
        if (CentreHunterArt)
        {
            (float ox, float oy) = DrawnOffset(hunter, art, f);
            x0 = MathF.Round(x0 - ox * px * layer.Size);
            y0 = MathF.Round(y0 - oy * px * layer.Size);
        }
        list.Quad(tex.Id, x0, y0, x0 + w, y0 + h, 0, 0, 1, 1, r, g, b, a);
    }

    // (owner 2026-11-29 "center it but be prepared to revert it at my say": the game's reticle art is drawn half
    // a DS pixel off its box's centre (odd-pixel drawings in even 32/64 px boxes; Samus / Guardian 1 and Spire 2 pixels
    // tall on the open frame, Tools -hudviewtest reticles), so layered with our shapes, which sit on the aim point, it
    // looked off centre. The hunter layer is moved so each frame's drawn pixels centre on the aim point. To revert: false.)
    // (dev test MPH_DEV_RETICLE_CENTRE=0: as before, for side-by-side pictures)
    public static bool CentreHunterArt = RecompSettings.PublicBuild || Environment.GetEnvironmentVariable("MPH_DEV_RETICLE_CENTRE") != "0";
    static readonly Dictionary<(int, int), (float, float)> s_drawnOffset = new();

    // a frame's drawing's own centre minus the art box's centre, in DS pixels: on each axis the mirror line that maps the
    // most drawn pixels onto drawn pixels (every hunter's art is left-right symmetric; top-bottom only some are, so a
    // vertical line counts only when at least half the drawing mirrors about it: Samus, Guardian and Trace keep the
    // game's vertical placement; Spire's prongs on top don't pull its diamond up). Not the drawn pixels' box: Spire's
    // prongs made that 2 pixels too high.
    static (float, float) DrawnOffset(int hunter, HudObject art, int frame)
    {
        lock (s_drawnOffset)
        {
            if (s_drawnOffset.TryGetValue((hunter, frame), out (float, float) cached)) return cached;
            int w = art.Width, h = art.Height, tilesX = w / 8;
            var on = new bool[w * h];
            int total = 0;
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    int src = frame * w * h + (y / 8) * tilesX * 64 + (x / 8) * 64 + (y % 8) * 8 + x % 8;
                    if (src >= art.CharacterData.Count || art.CharacterData[src] == 0) continue;
                    on[y * w + x] = true;
                    total++;
                }
            }
            (float, float) off = (0, 0);
            if (total > 0)
            {
                (float mx, _) = MirrorLine(on, w, h, false, total);
                (float my, float sy) = MirrorLine(on, w, h, true, total);
                off = (mx - w / 2f, sy >= 0.5f ? my - h / 2f : 0);
            }
            s_drawnOffset[(hunter, frame)] = off;
            return off;
        }
    }

    // the best mirror line within 4 pixels of the box's centre (half-pixel steps) and the share of drawn pixels it maps
    // onto drawn pixels
    static (float, float) MirrorLine(bool[] on, int w, int h, bool vertical, int total)
    {
        int n = vertical ? h : w;
        float best = n / 2f;
        int bestHit = -1;
        for (int c2 = n - 8; c2 <= n + 8; c2++) // c2 = twice the line
        {
            int hit = 0;
            for (int y = 0; y < h; y++)
            {
                for (int x = 0; x < w; x++)
                {
                    if (!on[y * w + x]) continue;
                    int mx = vertical ? x : c2 - 1 - x, my = vertical ? c2 - 1 - y : y;
                    if (mx >= 0 && my >= 0 && mx < w && my < h && on[my * w + mx]) hit++;
                }
            }
            // (ties: the one nearest the box's centre)
            if (hit > bestHit || hit == bestHit && MathF.Abs(c2 / 2f - n / 2f) < MathF.Abs(best - n / 2f))
            {
                bestHit = hit;
                best = c2 / 2f;
            }
        }
        return (best, bestHit / (float)total);
    }

    // HUNTER colour (owner 2026-11-29: "a default option or \"hunter\" option ... that makes the reticle the hunters own
    // reticle color"): the colour most of the hunter's reticle art is drawn in (frame 0, the brighter palette entries),
    // lifted so its brightest channel is full; white when the art can't be read
    static readonly Dictionary<int, (float, float, float)> s_hunterColour = new();

    public static (float r, float g, float b) HunterColour(int hunter)
    {
        lock (s_hunterColour)
        {
            if (s_hunterColour.TryGetValue(hunter, out (float, float, float) cached)) return cached;
            (float, float, float) colour = (1, 1, 1);
            if (HunterArt(hunter) is HudObject art)
            {
                var count = new int[art.PaletteData.Count];
                int pixels = art.Width * art.Height;
                for (int i = 0; i < pixels && i < art.CharacterData.Count; i++)
                {
                    byte index = art.CharacterData[i];
                    if (index == 0 || index >= count.Length) continue;
                    ColorRgba c = art.PaletteData[index];
                    if (c.Alpha < 128 || Math.Max(c.Red, Math.Max(c.Green, c.Blue)) < 96) continue;
                    count[index]++;
                }
                int best = -1;
                for (int i = 1; i < count.Length; i++)
                {
                    if (count[i] > 0 && (best < 0 || count[i] > count[best])) best = i;
                }
                if (best > 0)
                {
                    ColorRgba c = art.PaletteData[best];
                    float top = Math.Max(c.Red, Math.Max(c.Green, c.Blue)) / 255f;
                    colour = (c.Red / 255f / top, c.Green / 255f / top, c.Blue / 255f / top);
                }
            }
            s_hunterColour[hunter] = colour;
            return colour;
        }
    }

    // a hunter's reticle art from the ROM (null when it can't be read)
    // scope: its Imperialist zoom reticle (the IMPERIALIST RETICLE part's scope layers) instead
    public static HudObject? HunterArt(int hunter, bool scope = false)
    {
        if (hunter < 0 || hunter >= HudElements.HunterObjects.Count) return null;
        int key = scope ? hunter + ScopeKey : hunter;
        lock (s_hunterArt)
        {
            if (s_hunterArt.TryGetValue(key, out HudObject? cached)) return cached;
            HudObject? art = null;
            try
            {
                HudObjects o = HudElements.HunterObjects[hunter];
                art = HudInfo.GetHudObject(scope ? o.SniperReticle : o.Reticle);
            }
            catch (Exception ex)
            {
                Log.Warn("MPHHud", "reticle art " + hunter + ": " + ex.Message);
            }
            s_hunterArt[key] = art;
            return art;
        }
    }

    // one frame of a HUD object to RGBA (as HudObjectInstance.DoTexture lays out its 8x8 tiles; palette 0)
    // white: each pixel greyed to its brightest channel (the art's shading kept), for a tint
    static (int, int, byte[]) Decode(HudObject art, int frame, bool white = false)
    {
        int w = art.Width, h = art.Height;
        var rgba = new byte[w * h * 4];
        int tilesX = w / 8, tilesY = h / 8;
        int image = frame * w * h;
        for (int ty = 0; ty < tilesY; ty++)
        {
            for (int tx = 0; tx < tilesX; tx++)
            {
                for (int py = 0; py < 8; py++)
                {
                    for (int pxl = 0; pxl < 8; pxl++)
                    {
                        int src = image + ty * tilesX * 64 + tx * 64 + py * 8 + pxl;
                        if (src >= art.CharacterData.Count) continue;
                        byte index = art.CharacterData[src];
                        if (index == 0 || index >= art.PaletteData.Count) continue;
                        ColorRgba c = art.PaletteData[index];
                        int dst = ((ty * 8 + py) * w + tx * 8 + pxl) * 4;
                        if (white)
                        {
                            byte v = Math.Max(c.Red, Math.Max(c.Green, c.Blue));
                            v = (byte)Math.Min(255, v + (255 - v) / 2); // lifted, so dim parts still take the colour
                            rgba[dst] = rgba[dst + 1] = rgba[dst + 2] = v;
                        }
                        else
                        {
                            rgba[dst] = c.Red;
                            rgba[dst + 1] = c.Green;
                            rgba[dst + 2] = c.Blue;
                        }
                        rgba[dst + 3] = c.Alpha;
                    }
                }
            }
        }
        return (w, h, rgba);
    }

    static void Rect(UiDrawList list, float x0, float y0, float x1, float y1, float r, float g, float b, float a)
    {
        if (x1 <= x0 || y1 <= y0) return;
        list.Quad(-1, x0, y0, x1, y1, 0, 0, 0, 0, r, g, b, a);
    }

    // a line from `from` to `to` along (dx, dy) out of the centre, `half` wide each side
    static void Arm(UiDrawList list, float cx, float cy, float dx, float dy, float from, float to, float half,
        float r, float g, float b, float a)
    {
        float nx = -dy * half, ny = dx * half;
        float ax = cx + dx * from, ay = cy + dy * from, bx = cx + dx * to, by = cy + dy * to;
        var p0 = new UiVertex(ax + nx, ay + ny, 0, 0, r, g, b, a);
        var p1 = new UiVertex(ax - nx, ay - ny, 0, 0, r, g, b, a);
        var p2 = new UiVertex(bx + nx, by + ny, 0, 0, r, g, b, a);
        var p3 = new UiVertex(bx - nx, by - ny, 0, 0, r, g, b, a);
        list.Triangle(-1, UiWrap.Clamp, UiWrap.Clamp, UiBlend.Alpha, p0, p1, p2);
        list.Triangle(-1, UiWrap.Clamp, UiWrap.Clamp, UiBlend.Alpha, p1, p3, p2);
    }

    // a filled dot (ring 0) or a circle `ring` pixels wide, `d` pixels across, with an `o`-pixel dark edge; the texture is
    // made at exactly that size (white, the edge black) and tinted by the vertex colour
    internal static void Disc(UiDrawList list, float cx, float cy, float d, float ring, float o, float r, float g, float b, float a)
    {
        int di = (int)d, ri = (int)ring, oi = (int)o;
        int size = di + 2 * oi + 2;
        UiTexture tex = list.Textures.GetOrAdd("ret:disc:" + di + ":" + ri + ":" + oi, () => MakeDisc(di, ri, oi));
        float x0 = cx - size / 2f, y0 = cy - size / 2f;
        if (size % 2 == 1) { x0 += 0.5f; y0 += 0.5f; }
        x0 = MathF.Round(x0);
        y0 = MathF.Round(y0);
        list.Quad(tex.Id, x0, y0, x0 + size, y0 + size, 0, 0, 1, 1, r, g, b, a);
    }

    static (int, int, byte[]) MakeDisc(int d, int ring, int o)
    {
        int size = d + 2 * o + 2;
        var rgba = new byte[size * size * 4];
        float c = size / 2f, ro = d / 2f, rin = ring > 0 ? MathF.Max(0, ro - ring) : -1;
        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                // the pixel's coverage from its centre's distance (about one pixel of soft edge)
                float dist = MathF.Sqrt((x + 0.5f - c) * (x + 0.5f - c) + (y + 0.5f - c) * (y + 0.5f - c));
                float core = Math.Clamp(ro - dist + 0.5f, 0, 1);
                if (rin >= 0) core *= Math.Clamp(dist - rin + 0.5f, 0, 1);
                float edge = 0;
                if (o > 0)
                {
                    edge = Math.Clamp(ro + o - dist + 0.5f, 0, 1);
                    if (rin >= 0) edge *= Math.Clamp(dist - (rin - o) + 0.5f, 0, 1);
                    edge *= 0.85f;
                }
                float alpha = MathF.Max(core, edge);
                if (alpha <= 0) continue;
                float white = alpha > 0 ? core / alpha : 0;
                int i = (y * size + x) * 4;
                byte v = (byte)MathF.Round(Math.Clamp(white, 0, 1) * 255);
                rgba[i] = v;
                rgba[i + 1] = v;
                rgba[i + 2] = v;
                rgba[i + 3] = (byte)MathF.Round(alpha * 255);
            }
        }
        return (size, size, rgba);
    }
}
