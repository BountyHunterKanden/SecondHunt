using System;
using System.Collections.Generic;
using MphRecomp.Config;
using MphRecomp.Frontend;

namespace MphRecomp.App;

// The HUD editor's RETICLE page (the custom reticle, P2; owner 2026-11-15: "custom crosshairs/reticles with the ability to
// overlap different hunters cross hairs, choose from custom ones, including very simple ones like one little dot"). Laid
// out like the crosshair editors of the popular shooters: a big preview on top, a PRESET row to start from, then up to
// four LAYERS drawn over each other, each a TYPE (our dot / circle / cross / T / X / square / chevron, or any hunter's
// own reticle), a COLOUR, SIZE, THICKNESS, GAP, OPACITY and an OUTLINE. The panel sits at the left so the real reticle,
// in the middle of the paused game, shows every change live. Pad: up / down pick a row, left / right change it, L / R
// pick a layer, X adds one, Y removes it, Select = the game's reticle, B back, Start saves. Config/HudReticle.cs holds
// the data, ReticleArt.cs draws it.
internal sealed partial class HudEditor
{
    bool _reticlePage;
    int _layer;        // the picked layer
    int _row;          // the pad's row (RRow)
    int _preset;       // the PRESET row's last pick
    string _slider = "";
    readonly Dictionary<string, Rect> _rHits = new();
    Rect _rPreview;
    readonly float[] _rowY = new float[RowCount];

    const int RowPreset = 0, RowLayer = 1, RowType = 2, RowColour = 3, RowEnemy = 4, RowSize = 5, RowThick = 6, RowGap = 7,
        RowOpacity = 8, RowOutline = 9, RowCount = 10;

    // the reticle part the page edits: "reticle", or "sniper" (IMPERIALIST RETICLE, the Imperialist's scope; owner
    // 2026-11-29 "the imp reticle needs to be specifically editable ... in the hud editor")
    string _reticleId = "reticle";
    bool Sniper => _reticleId == "sniper";
    HudReticle Ret => _layout.ReticleOf(_reticleId);
    ReticleLayer? Layer => _layer >= 0 && _layer < Ret.Layers.Count ? Ret.Layers[_layer] : null;

    void OpenReticlePage()
    {
        // this hunter's own reticle to change (or the master's while it's SAME FOR ALL HUNTERS; HudProfiles.ReticleFor)
        _reticleId = _selected == "sniper" ? "sniper" : "reticle";
        _layout.Profiles.ReticleFor(_layout.HunterKey, _reticleId);
        _layout.Resolve();
        _reticlePage = true;
        _layer = Math.Clamp(_layer, 0, Math.Max(0, Ret.Layers.Count - 1));
        _row = Ret.IsGame ? RowPreset : RowType;
        _drag = Drag.None;
    }

    // a dev test (PauseOverlay.DevOpenHudEditor): "reticle" = its page open; "helmet" / "visor" = that part picked, then
    // L2 twice (opacity -20%); else the reticle picked
    internal void DevPick(string what)
    {
        if (what.Contains(';'))
        {
            foreach (string one in what.Split(';')) DevPick(one); // (several, in order)
            return;
        }
        // "settings" = HUD SETTINGS open, "perhunter" = PER HUNTER on and HUD SETTINGS open, "style:<id>" = that part picked
        if (what == "settings" || what == "perhunter")
        {
            if (what == "perhunter") SetPerHunter(true);
            OpenSettingsPage();
            return;
        }
        // ("style:ammo+split": AMMO picked, SPLIT MISSILES checked; "reticle:hunter": the reticle page on a cross and a dot
        // in the HUNTER colour)
        // ("drag:<id>:<dx>:<dy>": that part held mid-drag, moved dx, dy DS pixels, guides and loupe showing; HudEditor.Move.cs)
        if (what.StartsWith("drag:", StringComparison.Ordinal))
        {
            _devDrag = what.Substring(5);
            return;
        }
        // ("setstyle:<id>:<style>": that part in that style, e.g. "setstyle:missiles:minimal" over MPH_DEV_HUDSTYLE=compact)
        // ("pinch:<id>:<factor>": that part picked, then two fingers spread by factor and held: no corner handles drawn)
        // ("min": the panel folded to its tab; "nudge:<id>:<dx>:<dy>": that part nudged dx, dy screen pixels by the MOVE
        // arrows; "try": TRY IT pressed; the last two after the layout settles, logged)
        if (what == "min")
        {
            _minimized = true;
            return;
        }
        if (what.StartsWith("pinch:", StringComparison.Ordinal) || what.StartsWith("nudge:", StringComparison.Ordinal) || what.StartsWith("undo:", StringComparison.Ordinal) || what == "try")
        {
            _devDrag = what; // (laid out first: HudEditor.Move.cs DevDragStep)
            return;
        }
        if (what.StartsWith("setstyle:", StringComparison.Ordinal))
        {
            string[] p = what.Split(':');
            if (p.Length == 3) SetStyleOf(p[1], p[2]);
            return;
        }
        if (what.StartsWith("style:", StringComparison.Ordinal))
        {
            string id = what.Substring(6);
            bool split = id.EndsWith("+split", StringComparison.Ordinal);
            if (split) id = id.Substring(0, id.Length - 6);
            _selected = id; // (picked once its home is laid out)
            if (split) SetSplit(true);
            return;
        }
        if (what == "reticle:hunter")
        {
            _selected = "reticle";
            OpenReticlePage();
            var r = new HudReticle();
            r.Layers.Add(new ReticleLayer { Kind = "cross", Size = 1.25f, Thickness = 1, Gap = 2, Color = "", Outline = true });
            r.Layers.Add(new ReticleLayer { Kind = "dot", Size = 0.5f, Color = "" });
            SetReticle(r);
            _layer = 0;
            _row = RowColour;
            return;
        }
        if (HudLayout.Screen(what) && _layout.Homes.ContainsKey(what))
        {
            _selected = what;
            Press(MenuKeys.L2);
            Press(MenuKeys.L2);
            return;
        }
        _selected = what == "sniper" ? "sniper" : "reticle";
        if (what is "reticle" or "sniper") OpenReticlePage();
    }

    void SetReticle(HudReticle reticle)
    {
        _layout.Profiles.SetReticle(_layout.HunterKey, reticle, _reticleId);
        _layout.Resolve();
    }

    void CloseReticlePage()
    {
        _reticlePage = false;
        _drag = Drag.None;
    }

    bool RowOn(int row)
    {
        ReticleLayer? l = Layer;
        return row switch
        {
            RowPreset or RowLayer => true,
            RowThick => l != null && l.HasThickness,
            RowGap => l != null && l.HasGap,
            RowOutline => l != null && !l.IsHunter,
            _ => l != null
        };
    }

    // ---- changes ----

    void AddLayer()
    {
        if (Ret.Layers.Count >= HudReticle.MaxLayers)
        {
            Toast("FOUR LAYERS AT MOST");
            return;
        }
        // a small dot over whatever is there (the most common thing to add)
        Ret.Layers.Add(new ReticleLayer { Kind = "dot", Size = 0.5f, Outline = true });
        _layer = Ret.Layers.Count - 1;
        _row = RowType;
    }

    void RemoveLayer()
    {
        if (Layer == null) return;
        Ret.Layers.RemoveAt(_layer);
        _layer = Math.Clamp(_layer, 0, Math.Max(0, Ret.Layers.Count - 1));
        if (Ret.IsGame)
        {
            _row = RowPreset;
            Toast("THE GAME'S RETICLE");
        }
    }

    void PickLayer(int step)
    {
        if (Ret.Layers.Count == 0) return;
        _layer = Math.Clamp(_layer + step, 0, Ret.Layers.Count - 1);
    }

    void ApplyPreset(int index)
    {
        _preset = (index % HudReticle.PresetNames.Length + HudReticle.PresetNames.Length) % HudReticle.PresetNames.Length;
        SetReticle(HudReticle.Preset(_preset));
        _layer = 0;
    }

    void CycleKind(int step)
    {
        ReticleLayer? l = Layer;
        if (l == null) return;
        string[] kinds = ReticleLayer.Kinds;
        int i = Array.IndexOf(kinds, l.Kind);
        bool wasHunter = l.IsHunter;
        l.Kind = kinds[((i < 0 ? 0 : i) + step + kinds.Length) % kinds.Length];
        // a hunter's reticle starts in its own colours (a shape keeps the colour it had, HUNTER too)
        if (l.IsHunter && !wasHunter && l.Color == "FFFFFF") l.Color = "";
        if (l.IsHunter) l.Size = Math.Clamp(l.Size, 0.5f, 2f);
    }

    // the swatches every layer offers: HUNTER first ("": a hunter's art in its own colours, a shape in the playing
    // hunter's reticle colour, ReticleArt.HunterColour; owner 2026-11-29 "a default option or \"hunter\" option that is
    // somehow selectable from the color boxes and indicated in its own box")
    static readonly string[] s_swatches = BuildSwatches();

    static string[] BuildSwatches()
    {
        var list = new List<string> { "" };
        list.AddRange(ReticleLayer.Swatches);
        return list.ToArray();
    }

    static string[] Swatches(ReticleLayer l) => s_swatches;

    void CycleColour(int step)
    {
        ReticleLayer? l = Layer;
        if (l == null) return;
        string[] sw = Swatches(l);
        int i = Array.IndexOf(sw, l.Color);
        l.Color = sw[((i < 0 ? 0 : i) + step + sw.Length) % sw.Length];
    }

    static float Step(float v, float step, float min, float max) => Math.Clamp(MathF.Round((v + step) / MathF.Abs(step)) * MathF.Abs(step), min, max);

    void StepRow(int row, int dir)
    {
        ReticleLayer? l = Layer;
        switch (row)
        {
            case RowPreset: ApplyPreset(_preset + dir); break;
            case RowLayer: PickLayer(dir); break;
            case RowType: CycleKind(dir); break;
            case RowColour: CycleColour(dir); break;
            case RowEnemy:
                if (l != null)
                {
                    string[] es = ReticleLayer.EnemySwatches;
                    int ei = Array.IndexOf(es, l.EnemyColor ?? "");
                    l.EnemyColor = es[((ei < 0 ? 0 : ei) + dir + es.Length) % es.Length];
                }
                break;
            case RowSize: if (l != null) l.Size = Step(l.Size, 0.25f * dir, MinSizeFor(l), MaxSizeFor(l)); break;
            case RowThick: if (l != null) l.Thickness = Step(l.Thickness, 0.5f * dir, ReticleLayer.MinThickness, ReticleLayer.MaxThickness); break;
            case RowGap: if (l != null) l.Gap = Step(l.Gap, 0.5f * dir, 0, ReticleLayer.MaxGap); break;
            case RowOpacity: if (l != null) l.Opacity = Step(l.Opacity, 0.05f * dir, 0.1f, 1); break;
            case RowOutline: if (l != null) l.Outline = !l.Outline; break;
        }
    }

    static float MinSizeFor(ReticleLayer l) => l.IsHunter ? 0.5f : ReticleLayer.MinSize;
    static float MaxSizeFor(ReticleLayer l) => l.IsHunter ? 2f : ReticleLayer.MaxSize;

    // ---- input ----

    void ReticlePress(MenuKeys keys)
    {
        if ((keys & MenuKeys.B) != 0) { CloseReticlePage(); return; }
        if ((keys & MenuKeys.Start) != 0) { Save(); return; }
        if ((keys & MenuKeys.Select) != 0) { SetReticle(new HudReticle()); _layer = 0; _row = RowPreset; Toast("THE GAME'S RETICLE"); }
        if ((keys & MenuKeys.L) != 0) PickLayer(-1);
        if ((keys & MenuKeys.R) != 0) PickLayer(1);
        if ((keys & MenuKeys.X) != 0) AddLayer();
        if ((keys & MenuKeys.Y) != 0) RemoveLayer();
        if ((keys & MenuKeys.A) != 0)
        {
            if (_row == RowLayer && Ret.IsGame) AddLayer();
            else if (_row == RowOutline || _row == RowPreset) StepRow(_row, 1);
        }
        int dx = ((keys & MenuKeys.Right) != 0 ? 1 : 0) - ((keys & MenuKeys.Left) != 0 ? 1 : 0);
        int dy = ((keys & MenuKeys.Up) != 0 ? 1 : 0) - ((keys & MenuKeys.Down) != 0 ? 1 : 0);
        if (dx != 0 || dy != 0) ReticleNavigate(dx, dy);
        if ((keys & MenuKeys.L2) != 0 && Layer != null) StepRow(RowOpacity, -1);
        if ((keys & MenuKeys.R2) != 0 && Layer != null) StepRow(RowOpacity, 1);
    }

    void ReticleNavigate(int dx, int dy)
    {
        if (dy != 0)
        {
            int row = _row;
            for (int n = 0; n < RowCount; n++)
            {
                row = (row - dy + RowCount) % RowCount;
                if (RowOn(row)) break;
            }
            _row = row;
        }
        if (dx != 0 && RowOn(_row)) StepRow(_row, dx);
    }

    // the wheel / right stick: the focused row's value (the size by default)
    void ReticleWheel(float notches)
    {
        int row = _row is RowSize or RowThick or RowGap or RowOpacity ? _row : RowSize;
        if (Layer != null) StepRow(row, notches > 0 ? 1 : -1);
    }

    Rect ReticleHit(string name) => _rHits.TryGetValue(name, out Rect r) ? r : default;

    void ReticleDown(float x, float y)
    {
        _downX = x;
        _downY = y;
        _drag = Drag.None;
        foreach ((string name, Rect r) in _rHits)
        {
            if (name.StartsWith("track:", StringComparison.Ordinal))
            {
                if (Grow(r, 5 * U).Contains(x, y))
                {
                    _drag = Drag.Size;
                    _slider = name.Substring(6);
                    ReticleMoveDrag(x, y);
                    return;
                }
                continue;
            }
            if (r.Contains(x, y))
            {
                _drag = Drag.Button;
                _button = name;
                return;
            }
        }
    }

    void ReticleMoveDrag(float x, float y)
    {
        if (_drag != Drag.Size || Layer == null) return;
        ReticleLayer l = Layer;
        Rect track = ReticleHit("track:" + _slider);
        if (track.W <= 0) return;
        float f = Math.Clamp((x - track.X0) / track.W, 0, 1);
        switch (_slider)
        {
            case "size":
                l.Size = Snap(MinSizeFor(l) + f * (MaxSizeFor(l) - MinSizeFor(l)), 0.05f);
                _row = RowSize;
                break;
            case "thick":
                l.Thickness = Snap(ReticleLayer.MinThickness + f * (ReticleLayer.MaxThickness - ReticleLayer.MinThickness), 0.5f);
                _row = RowThick;
                break;
            case "gap":
                l.Gap = Snap(f * ReticleLayer.MaxGap, 0.5f);
                _row = RowGap;
                break;
            case "opacity":
                l.Opacity = Snap(0.1f + f * 0.9f, 0.05f);
                _row = RowOpacity;
                break;
        }
    }

    static float Snap(float v, float step) => MathF.Round(v / step) * step;

    void ReticleClick(string name)
    {
        switch (name)
        {
            case "back": CloseReticlePage(); return;
            case "cancel": Exit(); return;
            case "save": Save(); return;
            case "pprev": _row = RowPreset; StepRow(RowPreset, -1); return;
            case "pnext": _row = RowPreset; StepRow(RowPreset, 1); return;
            case "tprev": _row = RowType; StepRow(RowType, -1); return;
            case "tnext": _row = RowType; StepRow(RowType, 1); return;
            case "add": _row = RowLayer; AddLayer(); return;
            case "remove": RemoveLayer(); return;
            case "outline": _row = RowOutline; StepRow(RowOutline, 1); return;
            case "game": SetReticle(new HudReticle()); _layer = 0; _row = RowPreset; Toast("THE GAME'S RETICLE"); return;
        }
        if (name.StartsWith("layer", StringComparison.Ordinal) && int.TryParse(name.AsSpan(5), out int li))
        {
            _layer = Math.Clamp(li, 0, Math.Max(0, Ret.Layers.Count - 1));
            _row = RowLayer;
        }
        else if (name.StartsWith("sw", StringComparison.Ordinal) && int.TryParse(name.AsSpan(2), out int si) && Layer != null)
        {
            string[] sw = Swatches(Layer);
            if (si >= 0 && si < sw.Length) Layer.Color = sw[si];
            _row = RowColour;
        }
        else if (name.StartsWith("en", StringComparison.Ordinal) && int.TryParse(name.AsSpan(2), out int ei) && Layer != null)
        {
            string[] es = ReticleLayer.EnemySwatches;
            if (ei >= 0 && ei < es.Length) Layer.EnemyColor = es[ei];
            _row = RowEnemy;
        }
    }

    // ---- layout + drawing ----

    void DrawReticlePage()
    {
        float u = U, w = _width, h = _height;
        float pw = MathF.Min(w - 16 * u, 212 * u), pad = 6 * u;
        float px = 8 * u, py = 8 * u;
        float rowH = 15 * u;
        float ph = MathF.Min(h - 16 * u, pad + 18 * u + 70 * u + 4 * u + RowCount * rowH + 4 * u + 22 * u + 14 * u + pad);
        _panel = new Rect(px, py, px + pw, py + ph);
        _rHits.Clear();
        Fill(_panel.X0, _panel.Y0, _panel.X1, _panel.Y1, 0.03f, 0.06f, 0.1f, 0.92f);
        Frame(_panel.X0, _panel.Y0, _panel.X1, _panel.Y1, MathF.Max(1, u), Cyan[0], Cyan[1], Cyan[2], 0.9f);
        float x0 = px + pad, x1 = px + pw - pad;
        float y = py + pad;

        // title: < back, RETICLE
        var back = new Rect(x0, y, x0 + 20 * u, y + 14 * u);
        _rHits["back"] = back;
        Button(back, "<", true, false);
        Text(Sniper ? "IMPERIALIST RETICLE" : "RETICLE", (x0 + x1) / 2, y + 3 * u, 2, u, Yellow[0], Yellow[1], Yellow[2], 1);
        y += 18 * u;

        // the preview: the reticle zoomed on a dark square (the real one shows in the middle of the game too)
        _rPreview = new Rect(x0, y, x1, y + 70 * u);
        Fill(_rPreview.X0, _rPreview.Y0, _rPreview.X1, _rPreview.Y1, 0.11f, 0.14f, 0.17f, 1);
        float pcx = (_rPreview.X0 + _rPreview.X1) / 2, pcy = (_rPreview.Y0 + _rPreview.Y1) / 2;
        Fill(_rPreview.X0, pcy, _rPreview.X1, pcy + 1, 1, 1, 1, 0.06f);
        Fill(pcx, _rPreview.Y0, pcx + 1, _rPreview.Y1, 1, 1, 1, 0.06f);
        Frame(_rPreview.X0, _rPreview.Y0, _rPreview.X1, _rPreview.Y1, MathF.Max(1, 0.75f * u), Cyan[0], Cyan[1], Cyan[2], 0.5f);
        HudReticle shown = Ret;
        if (Ret.IsGame)
        {
            shown = new HudReticle();
            int hunter = Math.Clamp(_layout.HunterIndex, 0, ReticleLayer.HunterNames.Length - 1);
            shown.Layers.Add(new ReticleLayer { Kind = (Sniper ? "scope:" : "hunter:") + ReticleLayer.HunterNames[hunter], Color = "" });
        }
        float zoom = PreviewZoom(shown, _rPreview.H / 2 - 4 * u, 2 * u);
        ReticleArt.Emit(_list, shown, pcx, pcy, zoom, 1, 0, _row == RowEnemy, _layout.HunterIndex); // (ON ENEMY picked: its colour)
        if (Ret.IsGame) Text(Sniper ? "THE GAME'S SCOPE" : "THE GAME'S RETICLE", pcx, _rPreview.Y1 - 9 * u, 2, 0.7f * u, 0.7f, 0.8f, 0.9f, 1);
        y = _rPreview.Y1 + 4 * u;

        float labelX = x0 + 4 * u, ctrlL = x0 + 62 * u, ctrlR = x1;
        ReticleLayer? l = Layer;

        // PRESET  < NAME >
        RowFrame(RowPreset, y, rowH, x0, x1);
        Text("PRESET", labelX, y + 4 * u, 0, 0.85f * u, 0.85f, 0.9f, 1, 1);
        int presetNow = Ret.PresetIndex();
        if (presetNow >= 0) _preset = presetNow;
        Cycler("p", ctrlL, ctrlR, y, rowH, presetNow >= 0 ? HudReticle.PresetNames[presetNow] : "CUSTOM", true);
        y += rowH;

        // LAYERS  [1][2][3][4] [+]  REMOVE
        RowFrame(RowLayer, y, rowH, x0, x1);
        Text("LAYERS", labelX, y + 4 * u, 0, 0.85f * u, 0.85f, 0.9f, 1, 1);
        float cx = ctrlL, chip = 15 * u, ch = rowH - 3 * u, cy0 = y + 1.5f * u;
        for (int i = 0; i < Ret.Layers.Count; i++)
        {
            var r = new Rect(cx, cy0, cx + chip, cy0 + ch);
            _rHits["layer" + i] = r;
            bool on = i == _layer;
            Fill(r.X0, r.Y0, r.X1, r.Y1, on ? 0.25f : 0.11f, on ? 0.38f : 0.17f, on ? 0.51f : 0.22f, 1);
            Frame(r.X0, r.Y0, r.X1, r.Y1, MathF.Max(1, 0.75f * u), on ? Yellow[0] : Cyan[0], on ? Yellow[1] : Cyan[1], on ? Yellow[2] : Cyan[2], on ? 1 : 0.6f);
            Text((i + 1).ToString(), (r.X0 + r.X1) / 2, r.Y0 + 2.5f * u, 2, 0.85f * u, on ? Yellow[0] : 1, on ? Yellow[1] : 1, on ? Yellow[2] : 1, 1);
            cx += chip + 3 * u;
        }
        if (Ret.Layers.Count < HudReticle.MaxLayers)
        {
            var add = new Rect(cx, cy0, cx + chip, cy0 + ch);
            _rHits["add"] = add;
            Button(add, "+", true, true);
        }
        if (l != null)
        {
            var remove = new Rect(ctrlR - 44 * u, cy0, ctrlR, cy0 + ch);
            _rHits["remove"] = remove;
            Button(remove, "REMOVE", true, false);
        }
        y += rowH;

        // TYPE  < CROSS >
        RowFrame(RowType, y, rowH, x0, x1);
        Text("TYPE", labelX, y + 4 * u, 0, 0.85f * u, 0.85f, 0.9f, 1, l != null ? 1 : 0.35f);
        Cycler("t", ctrlL, ctrlR, y, rowH, l != null ? ReticleLayer.KindName(l.Kind) : "-", l != null);
        y += rowH;

        // COLOUR  swatches
        RowFrame(RowColour, y, rowH, x0, x1);
        Text("COLOUR", labelX, y + 4 * u, 0, 0.85f * u, 0.85f, 0.9f, 1, l != null ? 1 : 0.35f);
        if (l != null)
        {
            string[] sw = Swatches(l);
            const float HunterBox = 3; // the HUNTER box: three swatches wide, its name in it
            float sz = MathF.Min(rowH - 4 * u, (ctrlR - ctrlL - (sw.Length - 1) * 2 * u) / (sw.Length - 1 + HunterBox));
            float sx = ctrlL;
            for (int i = 0; i < sw.Length; i++)
            {
                float bw = sw[i] == "" ? sz * HunterBox : sz;
                var r = new Rect(sx, y + (rowH - sz) / 2, sx + bw, y + (rowH + sz) / 2);
                _rHits["sw" + i] = r;
                if (sw[i] == "")
                {
                    // HUNTER: the hunter's reticle colour (a hunter layer: its own art's), named
                    int who = l.IsHunter ? l.HunterIndex : _layout.HunterIndex;
                    (float hr, float hg, float hb) = ReticleArt.HunterColour(who);
                    Fill(r.X0, r.Y0, r.X1, r.Y1, hr, hg, hb, 1);
                    bool dark = hr * 0.3f + hg * 0.59f + hb * 0.11f > 0.55f;
                    float ts = 0.7f * u, tw = s_font!.MeasureCanvas("HUNTER", ts);
                    if (tw > r.W - 2 * u && tw > 0) ts *= (r.W - 2 * u) / tw;
                    Text("HUNTER", (r.X0 + r.X1) / 2, (r.Y0 + r.Y1) / 2 - 4 * ts, 2, ts, dark ? 0.05f : 1, dark ? 0.06f : 1,
                        dark ? 0.08f : 1, 1);
                }
                else
                {
                    (float sr, float sg, float sb) = ReticleLayer.Rgb(sw[i]);
                    Fill(r.X0, r.Y0, r.X1, r.Y1, sr, sg, sb, 1);
                }
                bool on = sw[i] == l.Color;
                float t = on ? MathF.Max(2, 1.25f * u) : MathF.Max(1, 0.5f * u);
                // (picked: a dark ring inside the yellow one, so it shows on a yellow swatch or HUNTER box too)
                float k = on ? MathF.Max(1, 0.5f * u) : 0;
                if (on) Frame(r.X0 - k, r.Y0 - k, r.X1 + k, r.Y1 + k, k, 0, 0, 0, 1);
                Frame(r.X0 - k - t, r.Y0 - k - t, r.X1 + k + t, r.Y1 + k + t, t, on ? Yellow[0] : 0, on ? Yellow[1] : 0, on ? Yellow[2] : 0,
                    on ? 1 : 0.8f);
                sx += bw + 2 * u;
            }
        }
        y += rowH;

        // ON ENEMY  [OFF] swatches: the colour while the aim is on an enemy
        RowFrame(RowEnemy, y, rowH, x0, x1);
        Text("ON ENEMY", labelX, y + 4 * u, 0, 0.85f * u, 0.85f, 0.9f, 1, l != null ? 1 : 0.35f);
        if (l != null)
        {
            string[] es = ReticleLayer.EnemySwatches;
            float sx = ctrlL, sz = rowH - 4 * u;
            for (int i = 0; i < es.Length; i++)
            {
                float wdt = es[i] == "" ? 26 * u : sz;
                var r = new Rect(sx, y + (rowH - sz) / 2, sx + wdt, y + (rowH + sz) / 2);
                _rHits["en" + i] = r;
                bool on = es[i] == (l.EnemyColor ?? "");
                if (es[i] == "")
                {
                    Fill(r.X0, r.Y0, r.X1, r.Y1, 0.1f, 0.13f, 0.16f, 1);
                    Text("OFF", (r.X0 + r.X1) / 2, r.Y0 + (sz - 6 * u) / 2, 2, 0.7f * u, 0.85f, 0.9f, 1, on ? 1 : 0.6f);
                }
                else
                {
                    (float er, float eg, float eb) = ReticleLayer.Rgb(es[i]);
                    Fill(r.X0, r.Y0, r.X1, r.Y1, er, eg, eb, 1);
                }
                float t = on ? MathF.Max(2, 1.25f * u) : MathF.Max(1, 0.5f * u);
                Frame(r.X0 - t, r.Y0 - t, r.X1 + t, r.Y1 + t, t, on ? Yellow[0] : 0, on ? Yellow[1] : 0, on ? Yellow[2] : 0, on ? 1 : 0.8f);
                sx += wdt + 2 * u;
            }
        }
        y += rowH;

        // the sliders
        y = RSlider(RowSize, "SIZE", "size", y, rowH, labelX, ctrlL, ctrlR,
            l == null ? 0 : (l.Size - MinSizeFor(l)) / (MaxSizeFor(l) - MinSizeFor(l)), l == null ? "-" : Num(l.Size) + "x");
        y = RSlider(RowThick, "THICKNESS", "thick", y, rowH, labelX, ctrlL, ctrlR,
            l == null ? 0 : (l.Thickness - ReticleLayer.MinThickness) / (ReticleLayer.MaxThickness - ReticleLayer.MinThickness),
            l != null && l.HasThickness ? Num(l.Thickness) : "-");
        y = RSlider(RowGap, "GAP", "gap", y, rowH, labelX, ctrlL, ctrlR,
            l == null ? 0 : l.Gap / ReticleLayer.MaxGap, l != null && l.HasGap ? Num(l.Gap) : "-");
        y = RSlider(RowOpacity, "OPACITY", "opacity", y, rowH, labelX, ctrlL, ctrlR,
            l == null ? 0 : (l.Opacity - 0.1f) / 0.9f, l == null ? "-" : Percent(l.Opacity));

        // OUTLINE  [ON]
        RowFrame(RowOutline, y, rowH, x0, x1);
        bool outlineOn = RowOn(RowOutline);
        Text("OUTLINE", labelX, y + 4 * u, 0, 0.85f * u, 0.85f, 0.9f, 1, outlineOn ? 1 : 0.35f);
        var outline = new Rect(ctrlL, y + 1.5f * u, ctrlL + 40 * u, y + rowH - 1.5f * u);
        if (outlineOn) _rHits["outline"] = outline;
        Button(outline, l != null && l.Outline ? "ON" : "OFF", outlineOn, l != null && l.Outline);
        y += rowH + 4 * u;

        // GAME RETICLE | EXIT | SAVE
        float gap = 4 * u, third = (x1 - x0 - 2 * gap) / 3;
        var game = new Rect(x0, y, x0 + third, y + 18 * u);
        var cancel = new Rect(x0 + third + gap, y, x0 + 2 * third + gap, y + 18 * u);
        var save = new Rect(x1 - third, y, x1, y + 18 * u);
        _rHits["game"] = game;
        _rHits["cancel"] = cancel;
        _rHits["save"] = save;
        Button(game, "GAME RETICLE", !Ret.IsGame, false);
        Button(cancel, ExitLabel, true, ExitArmed);
        Button(save, "SAVE", true, true);
        y += 22 * u;
        Text("UP/DOWN ROW  LEFT/RIGHT CHANGE  L/R LAYER", (x0 + x1) / 2, y, 2, 0.65f * u, 0.6f, 0.7f, 0.8f, 1);
        Text("X ADD  Y REMOVE  SELECT GAME'S  B BACK", (x0 + x1) / 2, y + 7 * u, 2, 0.65f * u, 0.6f, 0.7f, 0.8f, 1);
    }

    static string Num(float v) => v.ToString(MathF.Abs(v - MathF.Round(v)) < 0.001f ? "0" : "0.##", System.Globalization.CultureInfo.InvariantCulture);

    // the pad's row: a faint band and a yellow bar at its left
    void RowFrame(int row, float y, float rowH, float x0, float x1)
    {
        if (row != _row) return;
        float u = U;
        Fill(x0, y, x1, y + rowH, 1, 1, 1, 0.06f);
        Fill(x0, y + u, x0 + 2 * u, y + rowH - u, Yellow[0], Yellow[1], Yellow[2], 1);
    }

    // < VALUE > in the control column
    void Cycler(string key, float l, float r, float y, float rowH, string value, bool enabled)
    {
        float u = U;
        var prev = new Rect(l, y + 1.5f * u, l + 16 * u, y + rowH - 1.5f * u);
        var next = new Rect(r - 16 * u, y + 1.5f * u, r, y + rowH - 1.5f * u);
        if (enabled)
        {
            _rHits[key + "prev"] = prev;
            _rHits[key + "next"] = next;
        }
        Button(prev, "<", enabled, false);
        Button(next, ">", enabled, false);
        float room = next.X0 - prev.X1 - 4 * u, s = 0.85f * u, tw = s_font!.MeasureCanvas(value, s);
        if (tw > room && tw > 0) s *= room / tw;
        Text(value, (prev.X1 + next.X0) / 2, y + (rowH - 8 * s) / 2, 2, s, 1, 1, 1, enabled ? 1 : 0.35f);
    }

    float RSlider(int row, string label, string key, float y, float rowH, float labelX, float l, float r, float f, string value)
    {
        float u = U;
        bool on = RowOn(row);
        RowFrame(row, y, rowH, labelX - 4 * u, r);
        Text(label, labelX, y + 4 * u, 0, 0.85f * u, 0.85f, 0.9f, 1, on ? 1 : 0.35f);
        float a = on ? 1 : 0.35f;
        var track = new Rect(l, y + rowH / 2 - 2 * u, r - 30 * u, y + rowH / 2 + 2 * u);
        if (on) _rHits["track:" + key] = track;
        Fill(track.X0, track.Y0, track.X1, track.Y1, 0.2f, 0.25f, 0.3f, a);
        float fx = track.X0 + Math.Clamp(f, 0, 1) * track.W;
        if (on)
        {
            Fill(track.X0, track.Y0, fx, track.Y1, Cyan[0], Cyan[1], Cyan[2], a);
            float k = 4.5f * u, cy = (track.Y0 + track.Y1) / 2;
            Fill(fx - k / 2, cy - k, fx + k / 2, cy + k, 1, 1, 1, a);
        }
        Text(value, r, y + 4 * u, 1, 0.85f * u, 1, 1, 1, a);
        return y + rowH;
    }

    // canvas pixels per DS pixel for the preview: 2 UI units, smaller when the reticle wouldn't fit
    static float PreviewZoom(HudReticle r, float room, float want)
    {
        float extent = 1;
        foreach (ReticleLayer l in r.Layers)
        {
            float e = l.Kind switch
            {
                "dot" => 2 * l.Size,
                "circle" => 4 * l.Size,
                "cross" or "t" or "x" => l.Gap + 4 * l.Size + l.Thickness,
                "square" => 4 * l.Size + l.Thickness,
                "chevron" => 6 * l.Size,
                _ => (ReticleArt.HunterArt(l.HunterIndex, l.IsScope)?.Height ?? 32) / 2f * l.Size
            };
            extent = MathF.Max(extent, e + (l.Outline ? 1 : 0));
        }
        return MathF.Min(want, room / extent);
    }
}
