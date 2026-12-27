using System;
using System.Globalization;
using MphRecomp.Config;
using MphRecomp.Frontend;

namespace MphRecomp.App;

// The HUD editor's reticle colour picker (owner 2026-12-10, 0.7.0: "a color picker", a feature of its own, not the drawn
// reticle's; picked "CUSTOM box, hue + shade"). The COLOUR row's and the ON ENEMY row's CUSTOM box opens it for the picked
// layer: a saturation / brightness square over a hue strip, the old and new colour side by side and the colour's hex code;
// the reticle (the preview here and the real one in the middle of the game) follows every move. Any layer type takes it
// (a hunter's art is tinted, a shape or drawing coloured). Touch / mouse: drag in the square or along the strip. Pad: the
// D-pad moves in the square (left / right shade, up / down brightness), L / R step the hue 10 degrees, L2 / R2 one degree,
// the wheel the hue, A done, B cancel (the colour goes back), Start saves.
internal sealed partial class HudEditor
{
    bool _pickPage;
    bool _pickEnemy;        // the ON ENEMY colour, not COLOUR
    string _pickOld = "";
    float _hue, _sat = 1, _val = 1;
    Rect _sv, _hueBar;

    void OpenPicker(bool enemy)
    {
        ReticleLayer? l = Layer;
        if (l == null) return;
        _pickPage = true;
        _pickEnemy = enemy;
        _pickOld = (enemy ? l.EnemyColor : l.Color) ?? "";
        _drag = Drag.None;
        // start from the colour now (HUNTER: the colour it draws in; ON ENEMY off: the default red)
        (float r, float g, float b) = _pickOld != "" ? ReticleLayer.Rgb(_pickOld)
            : enemy ? ReticleLayer.Rgb("FF3B3B")
            : ReticleArt.HunterColour(l.IsHunter ? l.HunterIndex : _layout.HunterIndex);
        (_hue, _sat, _val) = ToHsv(r, g, b, _hue);
    }

    void ClosePicker(bool keep)
    {
        ReticleLayer? l = Layer;
        if (!keep && l != null)
        {
            if (_pickEnemy) l.EnemyColor = _pickOld;
            else l.Color = _pickOld;
        }
        _pickPage = false;
        _drag = Drag.None;
    }

    // the HSV now into the layer
    void PickApply()
    {
        ReticleLayer? l = Layer;
        if (l == null) return;
        string hex = Hex(_hue, _sat, _val);
        if (_pickEnemy) l.EnemyColor = hex;
        else l.Color = hex;
    }

    static string Hex(float hue, float sat, float val)
    {
        (float r, float g, float b) = FromHsv(hue, sat, val);
        int ri = (int)MathF.Round(r * 255), gi = (int)MathF.Round(g * 255), bi = (int)MathF.Round(b * 255);
        return ((ri << 16) | (gi << 8) | bi).ToString("X6", CultureInfo.InvariantCulture);
    }

    // hue 0-360
    internal static (float r, float g, float b) FromHsv(float hue, float sat, float val)
    {
        hue = ((hue % 360) + 360) % 360;
        float c = val * sat, x = c * (1 - MathF.Abs(hue / 60 % 2 - 1)), m = val - c;
        (float r, float g, float b) = (int)(hue / 60) switch
        {
            0 => (c, x, 0f),
            1 => (x, c, 0f),
            2 => (0f, c, x),
            3 => (0f, x, c),
            4 => (x, 0f, c),
            _ => (c, 0f, x)
        };
        return (r + m, g + m, b + m);
    }

    // (a grey keeps the hue it had: `hueNow`)
    internal static (float h, float s, float v) ToHsv(float r, float g, float b, float hueNow)
    {
        float max = MathF.Max(r, MathF.Max(g, b)), min = MathF.Min(r, MathF.Min(g, b)), d = max - min;
        float h = hueNow;
        if (d > 0.0001f)
        {
            if (max == r) h = 60 * (((g - b) / d % 6 + 6) % 6);
            else if (max == g) h = 60 * ((b - r) / d + 2);
            else h = 60 * ((r - g) / d + 4);
        }
        return (h, max > 0 ? d / max : 0, max);
    }

    // ---- input ----

    void PickPress(MenuKeys keys)
    {
        if ((keys & MenuKeys.B) != 0) { ClosePicker(false); Toast("COLOUR NOT CHANGED"); return; }
        if ((keys & MenuKeys.A) != 0) { ClosePicker(true); return; }
        if ((keys & MenuKeys.Start) != 0) { ClosePicker(true); Save(); return; }
        if ((keys & MenuKeys.L) != 0) PickHue(-10);
        if ((keys & MenuKeys.R) != 0) PickHue(10);
        if ((keys & MenuKeys.L2) != 0) PickHue(-1);
        if ((keys & MenuKeys.R2) != 0) PickHue(1);
        int dx = ((keys & MenuKeys.Right) != 0 ? 1 : 0) - ((keys & MenuKeys.Left) != 0 ? 1 : 0);
        int dy = ((keys & MenuKeys.Up) != 0 ? 1 : 0) - ((keys & MenuKeys.Down) != 0 ? 1 : 0);
        if (dx != 0 || dy != 0) PickNavigate(dx, dy);
    }

    void PickHue(float by)
    {
        _hue = ((_hue + by) % 360 + 360) % 360;
        PickApply();
    }

    // dy +1 = up (brighter)
    void PickNavigate(int dx, int dy)
    {
        _sat = Math.Clamp(_sat + dx / 32f, 0, 1);
        _val = Math.Clamp(_val + dy / 32f, 0, 1);
        PickApply();
    }

    void PickWheel(float notches) => PickHue(notches > 0 ? 5 : -5);

    void PickDown(float x, float y)
    {
        _downX = x;
        _downY = y;
        _drag = Drag.None;
        if (Grow(_sv, 2 * U).Contains(x, y) || Grow(_hueBar, 3 * U).Contains(x, y))
        {
            _drag = Drag.Size;
            _slider = Grow(_hueBar, 3 * U).Contains(x, y) ? "hue" : "sv";
            PickMoveDrag(x, y);
            return;
        }
        foreach ((string name, Rect r) in _rHits)
        {
            if (!r.Contains(x, y)) continue;
            _drag = Drag.Button;
            _button = name;
            return;
        }
    }

    void PickMoveDrag(float x, float y)
    {
        if (_drag != Drag.Size) return;
        if (_slider == "hue" && _hueBar.W > 0)
        {
            _hue = Math.Clamp((x - _hueBar.X0) / _hueBar.W, 0, 0.9999f) * 360;
            PickApply();
        }
        else if (_slider == "sv" && _sv.W > 0 && _sv.H > 0)
        {
            _sat = Math.Clamp((x - _sv.X0) / _sv.W, 0, 1);
            _val = 1 - Math.Clamp((y - _sv.Y0) / _sv.H, 0, 1);
            PickApply();
        }
    }

    void PickClick(string name)
    {
        switch (name)
        {
            case "kback":
            case "kdone": ClosePicker(true); return;
            case "kcancel": ClosePicker(false); Toast("COLOUR NOT CHANGED"); return;
        }
    }

    // ---- drawing ----

    void DrawPickPage()
    {
        try { DrawPickPageScaled(); }
        finally { _uScale = 1; }
    }

    void DrawPickPageScaled()
    {
        float u = U, w = _width, h = _height, u0 = u;
        float px = 8 * u0, py = 8 * u0;
        // wide screens (owner 12-10, "a little small on mobile" / "the controls window is still very small on mobile"):
        // the whole panel drawn bigger, up to the real reticle (kept clear, so it still shows the colour live), and the
        // shade square takes the height that's left
        (float rcx, float rhalf) = ReticleClear();
        _uScale = Math.Clamp((rcx - rhalf - px) / (212 * u0), 1, 2);
        u = U;
        float pw = MathF.Min(w - 16 * u0, 212 * u), pad = 6 * u;
        float svH = 96 * u, hueH = 12 * u;
        if (_uScale > 1)
        {
            hueH = 16 * u;
            float others = pad + 18 * u + 70 * u + 4 * u + 5 * u + hueH + 6 * u + 16 * u + 4 * u + 18 * u + 4 * u + 7 * u + pad;
            svH = Math.Clamp(h - 16 * u0 - others, 48 * u, (pw - 2 * pad) * 0.75f);
        }
        float x0 = px + pad, x1 = px + pw - pad;
        float ph = MathF.Min(h - 16 * u0, pad + 18 * u + 70 * u + 4 * u + svH + 5 * u + hueH + 6 * u + 16 * u + 4 * u + 18 * u + 4 * u + 7 * u + pad);
        _panel = new Rect(px, py, px + pw, py + ph);
        _rHits.Clear();
        Fill(_panel.X0, _panel.Y0, _panel.X1, _panel.Y1, 0.03f, 0.06f, 0.1f, 0.92f);
        Frame(_panel.X0, _panel.Y0, _panel.X1, _panel.Y1, MathF.Max(1, u), Cyan[0], Cyan[1], Cyan[2], 0.9f);
        float y = py + pad;

        var back = new Rect(x0, y, x0 + 20 * u, y + 14 * u);
        _rHits["kback"] = back;
        Button(back, "<", true, false);
        Text(_pickEnemy ? "ON ENEMY COLOUR" : "RETICLE COLOUR", (x0 + x1) / 2 + 8 * u, y + 3 * u, 2, 0.9f * u, Yellow[0], Yellow[1], Yellow[2], 1);
        y += 18 * u;

        // the reticle, as on the RETICLE page (the ON ENEMY colour shown when that's the one picked)
        DrawReticlePreview(new Rect(x0, y, x1, y + 70 * u), _pickEnemy);
        y += 74 * u;

        // the shade square: white to the hue left to right, a fade to black top to bottom (two linear gradients, exact)
        _sv = new Rect(x0, y, x1, y + svH);
        (float hr, float hg, float hb) = FromHsv(_hue, 1, 1);
        Gradient(_sv, (1, 1, 1, 1), (hr, hg, hb, 1), (1, 1, 1, 1), (hr, hg, hb, 1));
        Gradient(_sv, (0, 0, 0, 0), (0, 0, 0, 0), (0, 0, 0, 1), (0, 0, 0, 1));
        Frame(_sv.X0, _sv.Y0, _sv.X1, _sv.Y1, MathF.Max(1, 0.75f * u), Cyan[0], Cyan[1], Cyan[2], 0.6f);
        // its marker: a ring, dark on light colours
        float mx = _sv.X0 + _sat * _sv.W, my = _sv.Y0 + (1 - _val) * _sv.H, mr = 4 * u, mt = MathF.Max(1, 0.75f * u);
        bool light = _val > 0.6f && _sat < 0.5f;
        Frame(mx - mr - mt, my - mr - mt, mx + mr + mt, my + mr + mt, mt, light ? 1 : 0, light ? 1 : 0, light ? 1 : 0, 0.9f);
        Frame(mx - mr, my - mr, mx + mr, my + mr, mt, light ? 0 : 1, light ? 0 : 1, light ? 0 : 1, 1);
        y += svH + 5 * u;

        // the hue strip (six linear steps round the colour wheel)
        _hueBar = new Rect(x0, y, x1, y + hueH);
        for (int i = 0; i < 6; i++)
        {
            (float ar, float ag, float ab) = FromHsv(i * 60, 1, 1);
            (float br, float bg, float bb) = FromHsv((i + 1) * 60, 1, 1);
            var seg = new Rect(x0 + _hueBar.W * i / 6, y, x0 + _hueBar.W * (i + 1) / 6, y + hueH);
            Gradient(seg, (ar, ag, ab, 1), (br, bg, bb, 1), (ar, ag, ab, 1), (br, bg, bb, 1));
        }
        Frame(_hueBar.X0, _hueBar.Y0, _hueBar.X1, _hueBar.Y1, MathF.Max(1, 0.75f * u), Cyan[0], Cyan[1], Cyan[2], 0.6f);
        float hx = _hueBar.X0 + _hue / 360 * _hueBar.W, hk = 1.5f * u;
        Fill(hx - hk - mt, y - 2 * u - mt, hx + hk + mt, y + hueH + 2 * u + mt, 0, 0, 0, 0.9f);
        Fill(hx - hk, y - 2 * u, hx + hk, y + hueH + 2 * u, 1, 1, 1, 1);
        y += hueH + 6 * u;

        // WAS [old]  NOW [new]  HEX 3BE8FF
        ReticleLayer? l = Layer;
        string now = l == null ? "" : (_pickEnemy ? l.EnemyColor : l.Color) ?? "";
        float sb = 14 * u;
        Text("WAS", x0 + 2 * u, y + 4 * u, 0, 0.75f * u, 0.85f, 0.9f, 1, 1);
        SwatchBox(new Rect(x0 + 22 * u, y + 1 * u, x0 + 22 * u + sb, y + 1 * u + sb), _pickOld);
        Text("NOW", x0 + 44 * u, y + 4 * u, 0, 0.75f * u, 0.85f, 0.9f, 1, 1);
        SwatchBox(new Rect(x0 + 66 * u, y + 1 * u, x0 + 66 * u + sb, y + 1 * u + sb), now);
        Text("HEX " + (now == "" ? (_pickEnemy ? "OFF" : "HUNTER") : now), x1 - 2 * u, y + 4 * u, 1, 0.85f * u, 1, 1, 1, 1);
        y += 16 * u + 4 * u;

        // CANCEL | DONE
        float gap = 4 * u, halfW = (x1 - x0 - gap) / 2;
        var cancel = new Rect(x0, y, x0 + halfW, y + 18 * u);
        var done = new Rect(x1 - halfW, y, x1, y + 18 * u);
        _rHits["kcancel"] = cancel;
        _rHits["kdone"] = done;
        Button(cancel, "CANCEL", true, false);
        Button(done, "DONE", true, true);
        y += 22 * u;
        Text("D-PAD SHADE  L/R HUE  A DONE  B CANCEL", (x0 + x1) / 2, y, 2, 0.65f * u, 0.6f, 0.7f, 0.8f, 1);
    }

    // a colour box ("": the layer's HUNTER colour, or OFF for ON ENEMY)
    void SwatchBox(Rect r, string hex)
    {
        float u = U;
        if (hex == "" && _pickEnemy)
        {
            Fill(r.X0, r.Y0, r.X1, r.Y1, 0.1f, 0.13f, 0.16f, 1);
            Text("OFF", (r.X0 + r.X1) / 2, (r.Y0 + r.Y1) / 2 - 2.5f * u, 2, 0.6f * u, 0.85f, 0.9f, 1, 1);
        }
        else
        {
            ReticleLayer? l = Layer;
            (float cr, float cg, float cb) = hex != "" ? ReticleLayer.Rgb(hex)
                : ReticleArt.HunterColour(l != null && l.IsHunter ? l.HunterIndex : _layout.HunterIndex);
            Fill(r.X0, r.Y0, r.X1, r.Y1, cr, cg, cb, 1);
        }
        Frame(r.X0, r.Y0, r.X1, r.Y1, MathF.Max(1, 0.5f * u), 0, 0, 0, 0.8f);
    }

    // a box shaded between its corners' colours (top left, top right, bottom left, bottom right; linear along each axis
    // when the two edges match, as both uses here do)
    void Gradient(Rect r, (float r, float g, float b, float a) tl, (float r, float g, float b, float a) tr,
        (float r, float g, float b, float a) bl, (float r, float g, float b, float a) br)
    {
        var p0 = new UiVertex(r.X0, r.Y0, 0, 0, tl.r, tl.g, tl.b, tl.a);
        var p1 = new UiVertex(r.X1, r.Y0, 0, 0, tr.r, tr.g, tr.b, tr.a);
        var p2 = new UiVertex(r.X1, r.Y1, 0, 0, br.r, br.g, br.b, br.a);
        var p3 = new UiVertex(r.X0, r.Y1, 0, 0, bl.r, bl.g, bl.b, bl.a);
        _list.Triangle(-1, UiWrap.Clamp, UiWrap.Clamp, UiBlend.Alpha, p0, p1, p2);
        _list.Triangle(-1, UiWrap.Clamp, UiWrap.Clamp, UiBlend.Alpha, p0, p2, p3);
    }
}
