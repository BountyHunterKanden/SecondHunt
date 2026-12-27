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
    // `fireFrames`: a drawing's fire frames follow `frame` (false: the Imperialist's scope, which the game never animates;
    // owner 2026-12-11 "lets leave it as is then")
    public static void Emit(UiDrawList list, HudReticle reticle, float cx, float cy, float px, float alpha, int frame, bool onEnemy = false,
        int hunter = -1, bool fireFrames = true)
    {
        cx = MathF.Round(cx);
        cy = MathF.Round(cy);
        foreach (ReticleLayer layer in reticle.Layers)
        {
            EmitLayer(list, layer, cx, cy, px, alpha, frame, onEnemy, hunter, fireFrames);
        }
    }

    // the HUD editor's reticle frame (0..3) while it's open: the DRAW page's frame being drawn, or its PLAY loop; -1 = the
    // game's. Read only while editing (CampaignRenderer.HudReticlePrepare, the RETICLE page's preview)
    internal static int EditorFrame = -1;

    public static void EmitLayer(UiDrawList list, ReticleLayer layer, float cx, float cy, float px, float alpha, int frame, bool onEnemy = false,
        int hunter = -1, bool fireFrames = true)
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
        if (layer.IsDrawn)
        {
            bool fire = fireFrames && layer.FireFrames;
            // (a match: the other frames' textures made with the first one, so the first shot doesn't make them mid-fight)
            if (fire && DrawnTextures) WarmFireFrames(list, layer);
            EmitDrawn(list, fire ? layer.PixelsFor(frame) : layer.Pixels, cx, cy, px * layer.Size, layer.DrawThickness,
                MathF.Round(layer.DrawGap * px), layer.Outline, r, g, b, a, fire ? layer.RotationFor(frame) : layer.Rotation);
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

    // ---- DRAWN (the player's own drawing, owner 2026-12-10; Config/HudReticle.cs ReticleLayer.Pixels) ----

    // a drawing as rectangles in half-DS-pixel units (0..2*DrawSize, the outline one unit outside): the drawn pixels
    // merged into runs along each row, the outline (a half-pixel dark edge, as the shapes' OUTLINE) as the runs of the
    // ring round them, so nothing overlaps; made once per drawing, so no texture per stroke and nothing per frame
    internal sealed class Drawn
    {
        public readonly List<(short x0, short y0, short x1, short y1)> Core = new(), Edge = new();
        // half a DS pixel right / down: a drawing symmetric about a pixel's middle (a 1-pixel line or dot on the centre
        // column / row) has that middle on the aim point instead of the box's centre line
        public float ShiftX, ShiftY;
        // its texture's keys (with / without the outline), made once: no string a frame
        public string TexKey = "", TexKeyOutline = "";
    }

    // in a match (not the editor, where each stroke is a new drawing) a drawing draws as ONE quad of its own texture
    // instead of its runs (rule 11, 12-10: a worst-case checkerboard was ~1000 quads, +0.4 ms a frame on PC); set by
    // CampaignRenderer.HudReticleDraw around its Emit. A texture per drawing kept (66 x 66, 17 KB): one per saved drawing.
    internal static bool DrawnTextures;

    static readonly Dictionary<string, Drawn> s_drawn = new();

    internal static Drawn? DrawnOf(string? pixels)
    {
        if (string.IsNullOrEmpty(pixels)) return null;
        lock (s_drawn)
        {
            if (s_drawn.TryGetValue(pixels, out Drawn? cached)) return cached;
            bool[]? on = ReticleLayer.Unpack(pixels);
            if (on == null) return null;
            if (s_drawn.Count > 64) s_drawn.Clear(); // (the editor makes a new one each stroke)
            Drawn d = MakeDrawn(on);
            d.TexKey = "ret:d:" + pixels;
            d.TexKeyOutline = "ret:do:" + pixels;
            s_drawn[pixels] = d;
            return d;
        }
    }

    static Drawn MakeDrawn(bool[] on)
    {
        const int N = ReticleLayer.DrawSize, H = 2 * N + 2; // the half-pixel grid, one unit of edge all round
        var d = new Drawn();
        bool Core(int x, int y) => x >= 0 && y >= 0 && x < N && y < N && on[y * N + x];
        // half-pixel cell (hx, hy) on the grid (offset 1) -> its DS pixel's core
        bool CoreH(int hx, int hy) => hx >= 1 && hy >= 1 && Core((hx - 1) >> 1, (hy - 1) >> 1);
        for (int y = 0; y < N; y++)
        {
            int x = 0;
            while (x < N)
            {
                if (!Core(x, y)) { x++; continue; }
                int x0 = x;
                while (x < N && Core(x, y)) x++;
                d.Core.Add(((short)(2 * x0), (short)(2 * y), (short)(2 * x), (short)(2 * y + 2)));
            }
        }
        for (int hy = 0; hy < H; hy++)
        {
            int hx = 0;
            while (hx < H)
            {
                bool Edge(int ex) => !CoreH(ex, hy) && (CoreH(ex - 1, hy - 1) || CoreH(ex, hy - 1) || CoreH(ex + 1, hy - 1)
                    || CoreH(ex - 1, hy) || CoreH(ex + 1, hy) || CoreH(ex - 1, hy + 1) || CoreH(ex, hy + 1) || CoreH(ex + 1, hy + 1));
                if (!Edge(hx)) { hx++; continue; }
                int x0 = hx;
                while (hx < H && Edge(hx)) hx++;
                d.Edge.Add(((short)(x0 - 1), (short)(hy - 1), (short)(hx - 1), (short)(hy)));
            }
        }
        MergeDown(d.Core);
        MergeDown(d.Edge);
        d.ShiftX = SymmetricAboutPixel(on, N, false) ? 0.5f : 0;
        d.ShiftY = SymmetricAboutPixel(on, N, true) ? 0.5f : 0;
        return d;
    }

    // a run with the same ends as one in the row above joins it (one rectangle down a bar, not one a row): fewer quads a
    // frame (rule 11, 12-10: a worst-case checkerboard 1602 -> 1060, corner brackets 170 -> 62, a filled box 162 -> 5).
    // The runs come row by row, left to right.
    static void MergeDown(List<(short x0, short y0, short x1, short y1)> runs)
    {
        var open = new Dictionary<(short, short), int>();
        int n = 0;
        for (int i = 0; i < runs.Count; i++) // (not foreach: the list is written as it's read)
        {
            (short x0, short y0, short x1, short y1) = runs[i];
            if (open.TryGetValue((x0, x1), out int at) && runs[at].y1 == y0)
            {
                runs[at] = (x0, runs[at].y0, x1, y1);
                continue;
            }
            runs[n] = (x0, y0, x1, y1);
            open[(x0, x1)] = n++;
        }
        runs.RemoveRange(n, runs.Count - n);
    }

    // every drawn pixel has its mirror about pixel N/2-1's middle (and the drawing isn't already even about the box's
    // centre line, where it sits right as it is)
    // (Core ReticleRotate has it: ROTATION turns a drawing about the same aim point)
    static bool SymmetricAboutPixel(bool[] on, int n, bool vertical) => ReticleRotate.SymmetricAboutPixel(on, n, vertical);

    // ---- a drawing as the reticle draws it: THICKNESS and GAP (owner 2026-12-10, "Yes, build it") ----
    //
    // On a quarter-pixel grid (THICKNESS goes in half-pixel steps, a quarter pixel each side): each drawn pixel grown by
    // Grow quarters all round, with Margin = Grow + the outline's 2 quarters (half a pixel, as Drawn's) round the box. GAP
    // splits the grid into nine parts at the centre lines (the centre column / row = the drawn pixel the aim point sits
    // on, when the drawing is even about that pixel's middle) and moves each outer part out by the gap; each part gets
    // its own outline, so a cut end is closed. At gap 0 the whole drawing draws as one, exactly as before.
    internal sealed class Styled
    {
        public int Grow, Margin, W;                 // quarters: growth, room round the box, the grid's width (= height)
        public float ShiftX, ShiftY;                // as Drawn's (half a pixel, so a pixel-centred drawing sits on the aim)
        public readonly int[] Xs = new int[4], Ys = new int[4]; // the parts' bounds (left | centre | right)
        public List<(short x0, short y0, short x1, short y1)> Core = new(), Edge = new(); // the whole drawing
        public readonly Part?[] Parts = new Part?[9];  // [zy * 3 + zx]; null = nothing there
        // the textures (matches): the whole drawing with / without its outline, and the parts' atlas
        public string TexKey = "", TexKeyOutline = "", AtlasKey = "";
    }

    internal sealed class Part
    {
        public int Zx, Zy;
        public List<(short x0, short y0, short x1, short y1)> Core = new(), Edge = new();
    }

    const int Q = 4;          // grid cells a DS pixel
    const int OutlineQ = 2;   // the outline: half a pixel
    const int AtlasPad = OutlineQ + 1; // a part's room in the atlas: its outline + one empty texel (no bleed when smoothed)

    static readonly Dictionary<(string, int, int), Styled> s_styled = new();

    // grow: quarters added each side = (THICKNESS - 1) x 2 (0..6)
    internal static int GrowOf(float thickness) => Math.Clamp((int)MathF.Round((thickness - 1) * 2), 0, (int)((ReticleLayer.MaxDrawThickness - 1) * 2));

    // rotation: ROTATION's degrees (owner 2026-12-12), turned here from the drawn pixels (Core ReticleRotate) and baked into
    // the styled drawing and its textures, so a match draws a turned drawing at the same cost as an upright one
    internal static Styled? StyledOf(string? pixels, int grow, int rotation = 0)
    {
        if (string.IsNullOrEmpty(pixels)) return null;
        lock (s_styled)
        {
            if (s_styled.TryGetValue((pixels, grow, rotation), out Styled? cached)) return cached;
            bool[]? on = ReticleLayer.Unpack(pixels);
            if (on == null) return null;
            if (s_styled.Count > 64) s_styled.Clear(); // (the editor makes a new one each stroke)
            Styled st = MakeStyled(on, grow, rotation);
            string key = grow + ":" + rotation + ":" + pixels;
            st.TexKey = "ret:s:" + key;
            st.TexKeyOutline = "ret:so:" + key;
            st.AtlasKey = "ret:sa:" + key;
            s_styled[(pixels, grow, rotation)] = st;
            return st;
        }
    }

    // turned first, then grown and split (ROTATION before THICKNESS / GAP: the lines grow evenly on the turned drawing and
    // GAP still pushes its quarters straight out along the screen's axes). The aim point (and so ShiftX / Y and the GAP
    // centre lines) comes from the upright drawing: a turn about it keeps the aim pixel where it was.
    static Styled MakeStyled(bool[] on, int grow, int rotation)
    {
        const int N = ReticleLayer.DrawSize;
        bool shiftX = SymmetricAboutPixel(on, N, false), shiftY = SymmetricAboutPixel(on, N, true);
        if (rotation % 360 != 0) on = ReticleRotate.Turn(on, rotation, N / 2f - (shiftX ? 0.5f : 0), N / 2f - (shiftY ? 0.5f : 0));
        var st = new Styled { Grow = grow, Margin = grow + OutlineQ };
        int m = st.Margin, w = st.W = Q * N + 2 * m;
        var core = new bool[w * w];
        for (int y = 0; y < N; y++)
        {
            for (int x = 0; x < N; x++)
            {
                if (!on[y * N + x]) continue;
                for (int gy = m + Q * y - grow; gy < m + Q * y + Q + grow; gy++)
                {
                    for (int gx = m + Q * x - grow; gx < m + Q * x + Q + grow; gx++) core[gy * w + gx] = true;
                }
            }
        }
        st.ShiftX = shiftX ? 0.5f : 0;
        st.ShiftY = shiftY ? 0.5f : 0;
        int c = m + Q * (N / 2); // the box's centre line
        SetBounds(st.Xs, st.ShiftX > 0, c, grow, w);
        SetBounds(st.Ys, st.ShiftY > 0, c, grow, w);
        st.Core = Runs(core, w);
        st.Edge = Runs(Ring(core, w), w);
        var part = new bool[w * w];
        for (int zy = 0; zy < 3; zy++)
        {
            for (int zx = 0; zx < 3; zx++)
            {
                Array.Clear(part);
                bool any = false;
                for (int y = st.Ys[zy]; y < st.Ys[zy + 1]; y++)
                {
                    for (int x = st.Xs[zx]; x < st.Xs[zx + 1]; x++)
                    {
                        if (core[y * w + x]) part[y * w + x] = any = true;
                    }
                }
                if (any) st.Parts[zy * 3 + zx] = new Part { Zx = zx, Zy = zy, Core = Runs(part, w), Edge = Runs(Ring(part, w), w) };
            }
        }
        return st;
    }

    // left | centre | right: the centre = the drawn pixel the aim point sits on (grown), or nothing (the centre line)
    static void SetBounds(int[] b, bool onPixel, int c, int grow, int w)
    {
        b[0] = 0;
        b[1] = onPixel ? c - Q - grow : c;
        b[2] = onPixel ? c + grow : c;
        b[3] = w;
    }

    // the outline round a shape: OutlineQ cells all round (a square grow), less the shape
    static bool[] Ring(bool[] core, int w)
    {
        var across = new bool[core.Length];
        for (int y = 0; y < w; y++)
        {
            for (int x = 0; x < w; x++)
            {
                if (!core[y * w + x]) continue;
                for (int k = Math.Max(0, x - OutlineQ); k <= Math.Min(w - 1, x + OutlineQ); k++) across[y * w + k] = true;
            }
        }
        var ring = new bool[core.Length];
        for (int y = 0; y < w; y++)
        {
            for (int x = 0; x < w; x++)
            {
                if (!across[y * w + x]) continue;
                for (int k = Math.Max(0, y - OutlineQ); k <= Math.Min(w - 1, y + OutlineQ); k++)
                {
                    if (!core[k * w + x]) ring[k * w + x] = true;
                }
            }
        }
        return ring;
    }

    static List<(short x0, short y0, short x1, short y1)> Runs(bool[] b, int w)
    {
        var runs = new List<(short x0, short y0, short x1, short y1)>();
        for (int y = 0; y < w; y++)
        {
            int x = 0;
            while (x < w)
            {
                if (!b[y * w + x]) { x++; continue; }
                int x0 = x;
                while (x < w && b[y * w + x]) x++;
                runs.Add(((short)x0, (short)y, (short)x, (short)(y + 1)));
            }
        }
        MergeDown(runs);
        return runs;
    }

    // `cell` = canvas pixels per DS pixel; the box (DrawSize across) centred on the aim point; edges rounded on one grid,
    // so neighbouring runs meet without gaps. gap: canvas pixels each outer part moves out (GAP x the reticle's scale)
    static void EmitDrawn(UiDrawList list, string pixels, float cx, float cy, float cell, float thickness, float gap, bool outline,
        float r, float g, float b, float a, int rotation = 0)
    {
        Styled? st = StyledOf(pixels, GrowOf(thickness), rotation);
        if (st == null) return;
        float q = cell / Q;
        float ox = cx - ReticleLayer.DrawSize / 2f * cell + st.ShiftX * cell - st.Margin * q;
        float oy = cy - ReticleLayer.DrawSize / 2f * cell + st.ShiftY * cell - st.Margin * q;
        gap = MathF.Max(0, gap);
        if (DrawnTextures)
        {
            if (gap <= 0)
            {
                string key = outline ? st.TexKeyOutline : st.TexKey;
                if (!list.Textures.TryGet(key, out UiTexture? tex) || tex == null) tex = AddStyledTexture(list, key, st, outline);
                list.Quad(tex.Id, MathF.Round(ox), MathF.Round(oy), MathF.Round(ox + st.W * q), MathF.Round(oy + st.W * q), 0, 0, 1, 1, r, g, b, a);
                return;
            }
            // the parts from the atlas: every outline first, then every core, so no part's outline covers another's colour
            if (!list.Textures.TryGet(st.AtlasKey, out UiTexture? atlas) || atlas == null) atlas = AddAtlasTexture(list, st);
            float aw = st.W + 6 * AtlasPad;
            for (int pass = outline ? 0 : 1; pass < 2; pass++)
            {
                foreach (Part? p in st.Parts)
                {
                    if (p == null) continue;
                    float dx = (p.Zx - 1) * gap, dy = (p.Zy - 1) * gap;
                    int x0 = st.Xs[p.Zx] - AtlasPad, x1 = st.Xs[p.Zx + 1] + AtlasPad, y0 = st.Ys[p.Zy] - AtlasPad, y1 = st.Ys[p.Zy + 1] + AtlasPad;
                    float u0 = (x0 + AtlasPad * (2 * p.Zx + 1) + pass * aw) / (2 * aw), u1 = (x1 + AtlasPad * (2 * p.Zx + 1) + pass * aw) / (2 * aw);
                    float v0 = (y0 + AtlasPad * (2 * p.Zy + 1)) / aw, v1 = (y1 + AtlasPad * (2 * p.Zy + 1)) / aw;
                    list.Quad(atlas.Id, MathF.Round(ox + x0 * q + dx), MathF.Round(oy + y0 * q + dy), MathF.Round(ox + x1 * q + dx), MathF.Round(oy + y1 * q + dy),
                        u0, v0, u1, v1, r, g, b, a);
                }
            }
            return;
        }
        if (gap <= 0)
        {
            if (outline) EmitRuns(list, st.Edge, ox, oy, q, 0, 0, 0, a * 0.85f);
            EmitRuns(list, st.Core, ox, oy, q, r, g, b, a);
            return;
        }
        if (outline)
        {
            foreach (Part? p in st.Parts)
            {
                if (p != null) EmitRuns(list, p.Edge, ox + (p.Zx - 1) * gap, oy + (p.Zy - 1) * gap, q, 0, 0, 0, a * 0.85f);
            }
        }
        foreach (Part? p in st.Parts)
        {
            if (p != null) EmitRuns(list, p.Core, ox + (p.Zx - 1) * gap, oy + (p.Zy - 1) * gap, q, r, g, b, a);
        }
    }

    static void EmitRuns(UiDrawList list, List<(short x0, short y0, short x1, short y1)> runs, float ox, float oy, float q,
        float r, float g, float b, float a)
    {
        foreach ((short x0, short y0, short x1, short y1) in runs)
        {
            Rect(list, MathF.Round(ox + x0 * q), MathF.Round(oy + y0 * q), MathF.Round(ox + x1 * q), MathF.Round(oy + y1 * q), r, g, b, a);
        }
    }

    // a drawing's fire frames' styled drawings and their textures (whole, or the gap atlas), made once: after that, a
    // dictionary lookup each a frame (rule 11: measured with the rest of EmitDrawn)
    static void WarmFireFrames(UiDrawList list, ReticleLayer layer)
    {
        int grow = GrowOf(layer.DrawThickness);
        bool parts = layer.DrawGap > 0;
        for (int f = 1; f <= ReticleLayer.FireFrameCount; f++)
        {
            // (each frame as it shows: its drawing, or the one it holds, at its own turn)
            string own = layer.PixelsFor(f);
            if (own.Length == 0 || StyledOf(own, grow, layer.RotationFor(f)) is not Styled st) continue;
            if (parts)
            {
                if (!list.Textures.TryGet(st.AtlasKey, out UiTexture? at) || at == null) AddAtlasTexture(list, st);
                continue;
            }
            string key = layer.Outline ? st.TexKeyOutline : st.TexKey;
            if (!list.Textures.TryGet(key, out UiTexture? tex) || tex == null) AddStyledTexture(list, key, st, layer.Outline);
        }
    }

    // (their own methods: a lambda in EmitDrawn would allocate its closure on every call, used or not)
    static UiTexture AddStyledTexture(UiDrawList list, string key, Styled st, bool outline) =>
        list.Textures.GetOrAdd(key, () => StyledTexture(st, outline));

    static UiTexture AddAtlasTexture(UiDrawList list, Styled st) => list.Textures.GetOrAdd(st.AtlasKey, () => AtlasTexture(st));

    // white core / black outline (tinted), one texel a grid cell
    static (int, int, byte[]) StyledTexture(Styled st, bool outline)
    {
        int w = st.W;
        var rgba = new byte[w * w * 4];
        if (outline) Paint(rgba, w, st.Edge, 0, 0, 0, (byte)MathF.Round(0.85f * 255));
        Paint(rgba, w, st.Core, 0, 0, 255, 255);
        return (w, w, rgba);
    }

    // the parts spread out, AtlasPad round each: outlines on the left half, cores on the right
    static (int, int, byte[]) AtlasTexture(Styled st)
    {
        int aw = st.W + 6 * AtlasPad, tw = 2 * aw;
        var rgba = new byte[tw * aw * 4];
        foreach (Part? p in st.Parts)
        {
            if (p == null) continue;
            int sx = AtlasPad * (2 * p.Zx + 1), sy = AtlasPad * (2 * p.Zy + 1);
            Paint(rgba, tw, p.Edge, sx, sy, 0, (byte)MathF.Round(0.85f * 255));
            Paint(rgba, tw, p.Core, sx + aw, sy, 255, 255);
        }
        return (tw, aw, rgba);
    }

    static void Paint(byte[] rgba, int tw, List<(short x0, short y0, short x1, short y1)> runs, int sx, int sy, byte v, byte alpha)
    {
        int th = rgba.Length / 4 / tw;
        foreach ((short x0, short y0, short x1, short y1) in runs)
        {
            for (int y = y0 + sy; y < y1 + sy; y++)
            {
                for (int x = x0 + sx; x < x1 + sx; x++)
                {
                    if (x < 0 || y < 0 || x >= tw || y >= th) continue;
                    int o = (y * tw + x) * 4;
                    rgba[o] = rgba[o + 1] = rgba[o + 2] = v;
                    rgba[o + 3] = alpha;
                }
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
    // (owner 2026-12-10 "should all reticles be centered on the dot" -> "Yes, centre on dots": the game puts every
    // hunter's resting reticle's centre dot on the aim point (Samus/Guardian's 2x2 dot exactly, the others' 1-pixel dot
    // half a pixel off, the nearest a 1-pixel dot can sit), so the layer centres on that dot, one offset for every frame
    // of its animation as the game's box doesn't move between frames. The 11-29 mirror lines had Spire's dot 1.5 pixels
    // high (its diamond centred) and Trace/Sylux/Noxus half a pixel low; they stay only for art with no dot.)
    public static bool CentreHunterArt = RecompSettings.PublicBuild || Environment.GetEnvironmentVariable("MPH_DEV_RETICLE_CENTRE") != "0";
    static readonly Dictionary<(int, int), (float, float)> s_drawnOffset = new();

    // the art's drawing's own centre minus the art box's centre, in DS pixels: the resting frame's (0) centre dot when it
    // has one (every hunter's reticle and the scope do), for every frame; else that frame's mirror lines
    static (float, float) DrawnOffset(int hunter, HudObject art, int frame)
    {
        lock (s_drawnOffset)
        {
            if (s_drawnOffset.TryGetValue((hunter, -1), out (float, float) dot)) return dot;
            if (s_drawnOffset.TryGetValue((hunter, frame), out (float, float) cached)) return cached;
            int w = art.Width, h = art.Height;
            if (MphRecomp.Config.ReticleDot.Find(DrawnPixels(art, 0, out _), w, h) is (float, float) found)
            {
                s_drawnOffset[(hunter, -1)] = found;
                return found;
            }
            bool[] on = DrawnPixels(art, frame, out int total);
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

    static bool[] DrawnPixels(HudObject art, int frame, out int total)
    {
        int w = art.Width, h = art.Height, tilesX = w / 8;
        var on = new bool[w * h];
        total = 0;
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
        return on;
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

    // ---- COPY AS DRAWING (owner 2026-12-11: "a way to copy an existing reticle into another layer for editing, firing
    // animation and all if its there") ----

    // a DRAWN layer that looks like `src`: a drawing copied as it is (its fire frames too); a hunter's reticle as its art's
    // pixels, each of its four frames (the fire frames, FIRE on; the scope's art, rest only), at its SIZE; a shape as the
    // DS pixels it covers at 1x. cut: some of it fell outside the 32 x 32 grid (Kanden's and Weavel's resting reticles are
    // 37 and 35 pixels wide). Colour, ON ENEMY, OPACITY and OUTLINE carried over; a hunter's own colours -> its HUNTER colour.
    internal static ReticleLayer ToDrawing(ReticleLayer src, int hunter, out bool cut)
    {
        cut = false;
        if (src.IsDrawn) return src.Copy();
        var c = new ReticleLayer
        {
            Kind = ReticleLayer.DrawnKind, Color = src.Color, EnemyColor = src.EnemyColor, Opacity = src.Opacity,
            Outline = src.Outline && !src.IsHunter, Size = 1, DrawThickness = 1, DrawGap = 0
        };
        // drawn plain: no outline, full opacity, white (a hunter's art through its white copy), no enemy colour
        ReticleLayer probe = src.Copy();
        probe.Outline = false;
        probe.Opacity = 1;
        probe.Color = "FFFFFF";
        probe.EnemyColor = "";
        int frames = 1;
        if (src.IsHunter)
        {
            probe.Size = 1;
            c.Size = src.Size;
            if (src.Color == "")
            {
                (float r, float g, float b) = HunterColour(src.HunterIndex);
                c.Color = $"{(int)MathF.Round(r * 255):X2}{(int)MathF.Round(g * 255):X2}{(int)MathF.Round(b * 255):X2}";
            }
            if (!src.IsScope && HunterArt(src.HunterIndex) is HudObject art)
            {
                frames = Math.Clamp(art.CharacterData.Count / Math.Max(1, art.Width * art.Height), 1, ReticleLayer.FireFrameCount + 1);
            }
        }
        for (int f = 0; f < frames; f++)
        {
            string px = ReticleLayer.Pack(Raster(probe, f, hunter, ref cut));
            if (f == 0) c.Pixels = px;
            else c.SetFrameOwn(f, px);
        }
        c.FireFrames = frames > 1;
        c.Clamp();
        return c;
    }

    // the layer drawn at 1x with the aim point on the grid's middle (16, 16), into a list of its own: the grid cells whose
    // centres it covers (alpha at least half, a texture's texel under the centre)
    static bool[] Raster(ReticleLayer layer, int frame, int hunter, ref bool cut)
    {
        const int n = ReticleLayer.DrawSize;
        var on = new bool[n * n];
        var list = new UiDrawList(new UiTextureCache());
        EmitLayer(list, layer, n / 2f, n / 2f, 1, 1, frame, false, hunter);
        foreach (UiBatch batch in list.Batches)
        {
            UiTexture? tex = batch.TextureId >= 0 ? list.Textures[batch.TextureId] : null;
            for (int i = batch.Start; i + 2 < batch.Start + batch.Count; i += 3)
            {
                UiVertex a = list.Vertices[i], b = list.Vertices[i + 1], v = list.Vertices[i + 2];
                int xa = (int)MathF.Floor(MathF.Min(a.X, MathF.Min(b.X, v.X))), xb = (int)MathF.Ceiling(MathF.Max(a.X, MathF.Max(b.X, v.X)));
                int ya = (int)MathF.Floor(MathF.Min(a.Y, MathF.Min(b.Y, v.Y))), yb = (int)MathF.Ceiling(MathF.Max(a.Y, MathF.Max(b.Y, v.Y)));
                float area = (b.X - a.X) * (v.Y - a.Y) - (v.X - a.X) * (b.Y - a.Y);
                if (MathF.Abs(area) < 1e-6f) continue;
                for (int y = ya; y < yb; y++)
                {
                    for (int x = xa; x < xb; x++)
                    {
                        float cx = x + 0.5f, cy = y + 0.5f;
                        float w0 = ((b.X - cx) * (v.Y - cy) - (v.X - cx) * (b.Y - cy)) / area;
                        float w1 = ((v.X - cx) * (a.Y - cy) - (a.X - cx) * (v.Y - cy)) / area;
                        float w2 = 1 - w0 - w1;
                        const float e = -1e-4f;
                        if (w0 < e || w1 < e || w2 < e) continue;
                        float alpha = w0 * a.A + w1 * b.A + w2 * v.A;
                        if (tex != null && tex.Width > 0 && tex.Height > 0)
                        {
                            float tu = w0 * a.U + w1 * b.U + w2 * v.U, tv = w0 * a.V + w1 * b.V + w2 * v.V;
                            int tx = Math.Clamp((int)(tu * tex.Width), 0, tex.Width - 1), ty = Math.Clamp((int)(tv * tex.Height), 0, tex.Height - 1);
                            alpha *= tex.Rgba[(ty * tex.Width + tx) * 4 + 3] / 255f;
                        }
                        if (alpha < 0.5f) continue;
                        if (x < 0 || y < 0 || x >= n || y >= n) { cut = true; continue; }
                        on[y * n + x] = true;
                    }
                }
            }
        }
        return on;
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
    [ThreadStatic] static System.Collections.Generic.Dictionary<(int, int, int), string>? t_discKeys;
    static System.Collections.Generic.Dictionary<(int, int, int), string> s_discKeys => t_discKeys ??= new();

    static UiTexture AddDisc(UiDrawList list, string key, int d, int ring, int o) =>
        list.Textures.GetOrAdd(key, () => MakeDisc(d, ring, o));

    internal static void Disc(UiDrawList list, float cx, float cy, float d, float ring, float o, float r, float g, float b, float a)
    {
        int di = (int)d, ri = (int)ring, oi = (int)o;
        int size = di + 2 * oi + 2;
        // (the key made once per size: no string or lambda per frame)
        if (!s_discKeys.TryGetValue((di, ri, oi), out string? key)) s_discKeys[(di, ri, oi)] = key = "ret:disc:" + di + ":" + ri + ":" + oi;
        UiTexture tex = list.Textures.TryGet(key, out UiTexture? made) ? made! : AddDisc(list, key, di, ri, oi);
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
