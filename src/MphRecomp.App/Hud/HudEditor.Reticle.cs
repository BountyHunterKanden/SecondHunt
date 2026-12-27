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

    // (LIBRARY, owner 2026-12-12: the reticle library's SAVE TO LIBRARY | DELETE. A drawing's fine ROTATION is on its DRAW
    // page's ROTATE row: owner 12-12 "i want the rotation to be in the drawing editor, not a slider in the window with
    // thickness and gap")
    const int RowPreset = 0, RowLibrary = 1, RowLayer = 2, RowType = 3, RowColour = 4, RowEnemy = 5, RowSize = 6, RowThick = 7,
        RowGap = 8, RowOpacity = 9, RowOutline = 10, RowCount = 11;
    int _libFocus;              // the LIBRARY row's button the pad is on: 0 SAVE TO LIBRARY, 1 DELETE
    double _libDeleteArmedUntil;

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
        _drawPage = _pickPage = false;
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
        // ("draw": the reticle page on a DRAWN layer of a sample drawing, the DRAW page open with both mirrors and the pad's
        // cursor; "drawn": the same drawing over a dot, the RETICLE page on its TYPE row; "picker" / "pickerenemy": a cross
        // with the colour picker open on its COLOUR / ON ENEMY colour, moved to a teal)
        // ("drawtouch" / "pickertouch": as "draw" / "picker", then real touches once laid out: a stroke across the empty grid
        // with both mirrors on / a drag along the hue strip and in the shade square; the result logged, MPHHud)
        // ("drawzoom": "draw" at 2X; "zoomtouch": the "drawtouch" stroke at 2X, then the view dragged with MOVE and a stroke
        // where it moved to)
        if (what is "drawtouch" or "pickertouch" or "zoomtouch")
        {
            DevPick(what == "pickertouch" ? "picker" : "draw");
            if (what != "pickertouch" && Layer != null) { Layer.Pixels = ""; _drawNow = ""; _drawUndo.Clear(); _drawRedo.Clear(); }
            if (what == "zoomtouch") { s_zoom = 2; _padCursor = false; CentreView(0, 0); }
            _devTouch = what;
            return;
        }
        // ("drawsize": "draw" with a red cross under a drawing at SIZE 1.5: the grid's faint cross should match the real
        // reticle's cross against the drawing)
        if (what == "drawsize")
        {
            DevPick("draw");
            var r = new HudReticle();
            r.Layers.Add(new ReticleLayer { Kind = "cross", Size = 1, Thickness = 1, Gap = 2, Color = "FF3B3B" });
            r.Layers.Add(new ReticleLayer { Kind = ReticleLayer.DrawnKind, Color = "", Outline = true, Size = 1.5f, Pixels = DevDrawing() });
            SetReticle(r);
            _layer = 1;
            OpenDrawPage();
            _padCursor = false;
            return;
        }
        if (what == "drawzoom")
        {
            DevPick("draw");
            s_zoom = 2;
            CentreView(DrawN / 2f, DrawN / 2f);
            FollowCursor();
            return;
        }
        // ("drawstyle:<thickness>:<gap>[:<size>]": "drawn" with the drawing's THICKNESS / GAP set (owner 2026-12-10), on
        // the GAP row)
        if (what.StartsWith("drawstyle:", StringComparison.Ordinal))
        {
            string[] a = what.Split(':');
            DevPick("drawn");
            if (Layer is { IsDrawn: true } dl)
            {
                dl.DrawThickness = float.Parse(a[1], System.Globalization.CultureInfo.InvariantCulture);
                dl.DrawGap = float.Parse(a[2], System.Globalization.CultureInfo.InvariantCulture);
                if (a.Length > 3) dl.Size = float.Parse(a[3], System.Globalization.CultureInfo.InvariantCulture);
                dl.Clamp();
            }
            _row = RowGap;
            return;
        }
        // ("drawfire[:<frame>]": "draw" with FIRE on: REST = the sample drawing, FIRED = its brackets pulled in 3 pixels,
        // frames 1 and 2 blank (they hold REST); the DRAW page on that frame (default FIRED); "drawnfire": the same on the
        // RETICLE page (the match path); "drawfiretouch": "draw" with FIRE off, then touches and pad presses through the
        // FRAMES row, logged, MPHHud)
        // ("drawfireturn:<deg>": "drawfire" with FIRED turned that far on its own, REST upright)
        if (what.StartsWith("drawfireturn:", StringComparison.Ordinal))
        {
            DevPick("draw");
            if (Layer is { IsDrawn: true } tl)
            {
                tl.FireFrames = true;
                tl.SetFrameOwn(3, DevDrawing(pull: 3));
                tl.SetRotationOwn(3, int.Parse(what.Substring(13), System.Globalization.CultureInfo.InvariantCulture));
                OpenDrawPage();
                SelectDrawFrame(3);
                _padCursor = false;
            }
            return;
        }
        if (what.StartsWith("drawfire", StringComparison.Ordinal) || what == "drawnfire")
        {
            bool touch = what == "drawfiretouch";
            DevPick(what == "drawnfire" ? "drawn" : "draw");
            if (Layer is { IsDrawn: true } fl && !touch)
            {
                fl.FireFrames = true;
                fl.SetFrameOwn(3, DevDrawing(pull: 3));
                if (_drawPage) OpenDrawPage();
                int at = what.StartsWith("drawfire:", StringComparison.Ordinal) ? int.Parse(what.Substring(9), System.Globalization.CultureInfo.InvariantCulture) : 3;
                if (_drawPage) SelectDrawFrame(at);
                _padCursor = false;
            }
            if (touch) _devTouch = what;
            return;
        }
        // ("drawtoolstouch": "draw", then ROTATE, back out and in (undo kept), the editor's UNDO copy case, and COPY of a
        // Samus / Kanden reticle, a cross and a drawing with fire frames, by touch; logged, MPHHud. "copyshot:<Hunter>": that
        // hunter's reticle copied as a drawing in red over the art, on the RETICLE page: the copy should cover the art)
        // ("shapetouch": "draw", then the BRUSH shapes and the held pen by touch and pad, HudEditor.Shapes.cs; "shapeshot:
        // <circle|rect|tri>:<w>:<h>": the DRAW page with that shape stamped once and picked, no pad)
        if (what.StartsWith("shapeshot:", StringComparison.Ordinal))
        {
            DevPick("draw");
            string[] a = what.Split(':');
            int Arg(int i, int d) => a.Length > i && int.TryParse(a[i], out int v) ? v : d;
            _padCursor = false;
            s_mirrorX = s_mirrorY = false;
            _shapeKind = a.Length > 1 ? a[1] switch { "rect" => ReticleShape.Rectangle, "tri" => ReticleShape.Triangle, _ => ReticleShape.Circle } : ReticleShape.Circle;
            s_shapeW = Arg(2, 9);
            s_shapeH = Arg(3, 9);
            _shapeMaking = false;
            _shapeX = _shapeY = DrawN / 2 - 1;
            if (Layer != null)
            {
                // the shape stamped once at the left, the brush left at the middle with its handles
                bool[] on = new bool[DrawN * DrawN];
                StampAt(on, 8, 8, true);
                Layer.Pixels = ReticleLayer.Pack(on);
                _drawNow = Layer.Pixels;
            }
            return;
        }
        // ("drawturn:<deg>": "draw" with the layer turned that far, shown turned on the grid; "turntouch": "draw", then taps on
        // the grid with the drawing turned and the held-direction repeat, logged; "frameturntouch": each fire frame's own turn)
        if (what.StartsWith("drawturn:", StringComparison.Ordinal))
        {
            DevPick("draw");
            if (Layer != null) Layer.Rotation = int.Parse(what.Substring(9), System.Globalization.CultureInfo.InvariantCulture);
            return;
        }
        if (what == "drawtoolstouch" || what == "shapetouch" || what == "turntouch" || what == "frameturntouch")
        {
            DevPick("draw");
            s_mirrorX = s_mirrorY = false;
            _padCursor = false;
            _devTouch = what;
            return;
        }
        // ("rotshot:<deg>:<ring|lines|brackets>[:<thick>:<gap>]": one DRAWN layer of that test drawing at SIZE 1.5, outlined,
        // turned that far (owner 2026-12-12). "rottouch" / "librarytouch": "drawn", then the DRAW page's ROTATE row / the
        // LIBRARY row by touch and pad, logged, MPHHud)
        if (what.StartsWith("rotshot:", StringComparison.Ordinal))
        {
            string[] a = what.Split(':');
            _selected = "reticle";
            OpenReticlePage();
            var r = new HudReticle();
            var dl = new ReticleLayer { Kind = ReticleLayer.DrawnKind, Color = "3BFF5A", Outline = true, Size = 1.5f, Pixels = DevPattern(a.Length > 2 ? a[2] : "ring") };
            dl.Rotation = int.Parse(a[1], System.Globalization.CultureInfo.InvariantCulture);
            if (a.Length > 4)
            {
                dl.DrawThickness = float.Parse(a[3], System.Globalization.CultureInfo.InvariantCulture);
                dl.DrawGap = float.Parse(a[4], System.Globalization.CultureInfo.InvariantCulture);
            }
            dl.Clamp();
            r.Layers.Add(dl);
            SetReticle(r);
            _layer = 0;
            _row = RowGap;
            return;
        }
        if (what is "rottouch" or "librarytouch")
        {
            DevPick("drawn");
            if (what == "librarytouch") Library.Clear();
            _devTouch = what;
            return;
        }
        if (what.StartsWith("copyshot:", StringComparison.Ordinal))
        {
            _selected = "reticle";
            OpenReticlePage();
            var r = new HudReticle();
            bool stay = what.EndsWith("+draw", StringComparison.Ordinal); // ("+draw": left on its DRAW page, on FIRED)
            r.Layers.Add(new ReticleLayer { Kind = "hunter:" + what.Substring(9).Replace("+draw", ""), Size = 1.5f, Color = "" });
            SetReticle(r);
            _layer = 0;
            CopyLayerToDrawing();
            if (stay) { OpenDrawPage(); SelectDrawFrame(3); return; }
            if (Layer is { IsDrawn: true } cl) { cl.Color = "FF2020"; cl.Opacity = 0.6f; }
            CloseDrawPage();
            _row = RowLayer;
            return;
        }
        if (what is "draw" or "drawn")
        {
            s_zoom = 1;
            _selected = "reticle";
            OpenReticlePage();
            var r = new HudReticle();
            r.Layers.Add(new ReticleLayer { Kind = "dot", Size = 0.5f, Color = "FF3B3B" });
            r.Layers.Add(new ReticleLayer { Kind = ReticleLayer.DrawnKind, Color = "", Outline = true, Pixels = DevDrawing() });
            SetReticle(r);
            _layer = 1;
            _row = RowType;
            if (what == "draw")
            {
                s_mirrorX = s_mirrorY = true;
                s_showOthers = true;
                OpenDrawPage();
                _padCursor = true;
                _curX = 9;
                _curY = 6;
            }
            return;
        }
        if (what is "picker" or "pickerenemy")
        {
            _selected = "reticle";
            OpenReticlePage();
            SetReticle(HudReticle.Preset(3));
            _layer = 0;
            _row = what == "picker" ? RowColour : RowEnemy;
            OpenPicker(what == "pickerenemy");
            _hue = 170;
            _sat = 0.8f;
            _val = 0.9f;
            PickApply();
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
        // ("reticle:game:<Hunter>": that hunter's game reticle as a layer under a thin red cross with a gap, the cross's
        // lines through the aim point: the art's centre dot should sit in the gap's middle; owner 12-10 "centre on dots")
        if (what.StartsWith("reticle:game:", StringComparison.Ordinal))
        {
            _selected = "reticle";
            OpenReticlePage();
            var r = new HudReticle();
            r.Layers.Add(new ReticleLayer { Kind = "hunter:" + what.Substring(13), Size = 1.5f, Color = "" });
            r.Layers.Add(new ReticleLayer { Kind = "cross", Size = 1.5f, Thickness = 1, Gap = 2, Color = "FF3B3B" });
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

    // a sample drawing for the dev hooks: four corner brackets and a ring of dots (mirrored from one corner)
    // (pull: the brackets moved that many pixels towards the middle, for a FIRED frame)
    static string DevDrawing(int pull = 0)
    {
        const int n = ReticleLayer.DrawSize;
        var on = new bool[n * n];
        void Set(int x, int y)
        {
            on[y * n + x] = true;
            on[y * n + (n - 1 - x)] = true;
            on[(n - 1 - y) * n + x] = true;
            on[(n - 1 - y) * n + (n - 1 - x)] = true;
        }
        for (int i = 6 + pull; i <= 10 + pull; i++) { Set(i, 6 + pull); Set(6 + pull, i); }
        Set(12, 12);
        Set(15, 9);
        Set(9, 15);
        return ReticleLayer.Pack(on);
    }

    // the ROTATION test drawings (rotshot): "ring" (a broken ring with ticks and a centre pixel, the 12-12 prototype's),
    // "lines" (1-pixel lines: a plus with a gap and a diagonal X), else DevDrawing's brackets
    internal static string DevPattern(string name)
    {
        const int n = ReticleLayer.DrawSize;
        var on = new bool[n * n];
        if (name == "ring")
        {
            for (int a = 0; a < 3600; a++)
            {
                double t = a / 10.0 * Math.PI / 180, deg = a / 10.0 % 90;
                if (deg > 35 && deg < 55) continue; // (gaps on the diagonals)
                int x = (int)(16 + 10.5 * Math.Cos(t)), y = (int)(16 + 10.5 * Math.Sin(t));
                on[y * n + x] = true;
            }
            for (int k = 0; k < 3; k++)
            {
                on[(3 + k) * n + 15] = on[(26 + k) * n + 15] = on[15 * n + 3 + k] = on[15 * n + 26 + k] = true;
            }
            on[15 * n + 15] = true;
            return ReticleLayer.Pack(on);
        }
        if (name == "lines")
        {
            for (int i = 3; i <= 11; i++)
            {
                on[15 * n + i] = on[15 * n + (30 - i)] = on[i * n + 15] = on[(30 - i) * n + 15] = true; // plus, about pixel 15
            }
            for (int i = 5; i <= 10; i++)
            {
                on[i * n + i] = on[i * n + (30 - i)] = on[(30 - i) * n + i] = on[(30 - i) * n + (30 - i)] = true; // X arms
            }
            on[15 * n + 15] = true;
            return ReticleLayer.Pack(on);
        }
        return DevDrawing();
    }

    // the dev touch runs of the RETICLE page itself (ROTATION, LIBRARY); true when handled
    bool DevReticleTouch(string what)
    {
        if (what is not ("rottouch" or "librarytouch")) return false;
        if (!_reticlePage || _drawPage || _pickPage || Layer is not { IsDrawn: true } l)
        {
            Log.Warn("MPHHud", "dev " + what + ": RETICLE page not up");
            return true;
        }
        void Tap(string hit) { Rect r = ReticleHit(hit); Touch(r.X0 + 2, r.Y0 + 2, 0); Touch(r.X0 + 2, r.Y0 + 2, 2); }
        void Slide(string key, float f) { Rect t = ReticleHit("track:" + key); float x = t.X0 + f * t.W, y = (t.Y0 + t.Y1) / 2; Touch(x, y, 0); Touch(x, y, 2); }
        static bool SameRuns(ReticleArt.Styled? a, ReticleArt.Styled? b) => a != null && b != null
            && System.Linq.Enumerable.SequenceEqual(a.Core, b.Core) && System.Linq.Enumerable.SequenceEqual(a.Edge, b.Edge);
        if (what == "rottouch")
        {
            string orig = l.Pixels;
            // the DRAW page's ROTATE row: + nine times = 45 degrees; the drawn pixels (and the grid) untouched, the reticle's
            // drawing turned (= Core's turn of them)
            ReticleClick("draw");
            DrawDrawPage(); // (laid out, as a frame would: its buttons' places)
            bool opened = _drawPage;
            for (int i = 0; i < 9; i++) Tap("rotr");
            bool slid = l.Rotation == 45 && l.Pixels == orig && DrawPx == orig;
            ReticleArt.Styled? turned = ReticleArt.StyledOf(orig, 0, 45);
            bool baked = SameRuns(turned, ReticleArt.StyledOf(ReticleRotate.Turn(orig, 45), 0, 0)) && turned!.TexKey.Contains(":45:")
                && !SameRuns(turned, ReticleArt.StyledOf(orig, 0, 0));
            // the pad: down off the grid to the rows under it, down to the ROTATE row, right to RIGHT, A = 50; then LEFT round
            // past 0 to 355
            _curY = DrawN - 1;
            Press(MenuKeys.Down);
            for (int i = 0; i < 3; i++) Press(MenuKeys.Down);
            Press(MenuKeys.Right);
            bool onPlus = StripHit == "rotr";
            Press(MenuKeys.A);
            bool right = l.Rotation == 50;
            Press(MenuKeys.Left);
            for (int i = 0; i < 11; i++) Press(MenuKeys.A);
            bool wrap = l.Rotation == 355 && StripHit == "rotl";
            Tap("rotr");
            bool zero = l.Rotation == 0;
            // the DRAW page's UNDO takes the last turn back, REDO puts it back
            Press(MenuKeys.L2);
            bool pageUndo = l.Rotation == 355 && l.Pixels == orig;
            Press(MenuKeys.R2);
            pageUndo &= l.Rotation == 0;
            // one rotation control: LEFT and RIGHT only on the ROTATE row (no quarter turns of the pixels)
            bool quarter = pageUndo && !_rHits.ContainsKey("rot+") && !_rHits.ContainsKey("rot-");
            bool quarterUndo = true;
            CloseDrawPage();
            // fire frames turn too
            l.FireFrames = true;
            l.SetFrameOwn(3, DevDrawing(pull: 3));
            l.Rotation = 90;
            bool fire = SameRuns(ReticleArt.StyledOf(l.PixelsFor(3), 0, 90), ReticleArt.StyledOf(ReticleRotate.Turn(l.FrameOwn(3), 90), 0, 0));
            // the editor's UNDO takes a turn back (made on the DRAW page)
            HistFlush();
            ReticleClick("draw");
            DrawDrawPage();
            Tap("rotr");
            CloseDrawPage();
            HistFlush();
            bool stepped = Layer?.Rotation == 95;
            Undo();
            bool undone = Layer?.Rotation == 90;
            // no ROTATION slider on the RETICLE page any more
            bool noSlider = ReticleHit("track:rot").W <= 0;
            // turning cost (made once a drawing and angle, then cached with its texture)
            var watch = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < 20; i++) ReticleRotate.Turn(orig, 5 + 5 * i);
            double ms = watch.Elapsed.TotalMilliseconds / 20;
            bool ok = opened && slid && baked && onPlus && right && wrap && zero && quarter && quarterUndo && fire && stepped && undone && noSlider;
            Log.Info("MPHHud", $"dev rottouch: DRAW page + to 45 {slid}, baked turn = Core's {baked}, pad on RIGHT {onPlus}, pad A 50 {right}, "
                + $"round to 355 {wrap}, back to 0 {zero}, one control + page undo {quarter}, fire frame turned {fire}, "
                + $"editor undo {stepped}/{undone}, no RETICLE slider {noSlider}, one turn {ms:F2} ms -> " + (ok ? "PASS" : "FAIL"));
            return true;
        }
        // LIBRARY: SAVE TO LIBRARY by touch, a second save refused, PRESET cycles to a built-in and back to it, UNDO, the
        // IMPERIALIST RETICLE page loads it, the settings JSON keeps it, then the pad's DELETE (twice) and SAVE
        int p = HudReticle.PresetNames.Length;
        HudReticle mine = Ret.Copy();
        Tap("libsave");
        bool saved = Library.Count == 1 && Library[0].Name == "SAVED 1" && Library[0].Reticle.Same(mine) && PresetNow() == "SAVED 1";
        Tap("libsave");
        bool once = Library.Count == 1;
        HistFlush();
        Tap("pnext");                       // (past the last saved one: round to GAME)
        HistFlush();
        bool toGame = Ret.IsGame;
        Tap("pprev");                       // back to SAVED 1
        HistFlush();
        bool loaded = Ret.Same(mine) && !ReferenceEquals(Ret, Library[0].Reticle) && PresetNow() == "SAVED 1";
        Undo();
        bool undoLoad = Ret.IsGame;
        Redo();
        bool redoLoad = Ret.Same(mine);
        _selected = "sniper";
        OpenReticlePage();
        ApplyPreset(p);
        bool sniper = Sniper && Ret.Same(mine) && PresetNow() == "SAVED 1";
        _selected = "reticle";
        OpenReticlePage();
        var st = new RecompSettings();
        _layout.Profiles.SaveTo(st);
        RecompSettings? back = System.Text.Json.JsonSerializer.Deserialize<RecompSettings>(System.Text.Json.JsonSerializer.Serialize(st));
        HudProfiles bp = HudProfiles.From(back!);
        bool json = bp.Library.Count == 1 && bp.Library[0].Name == "SAVED 1" && bp.Library[0].Reticle.Same(mine);
        ApplyPreset(p);
        _row = RowLibrary;
        _libFocus = 0;
        Press(MenuKeys.Right);
        Press(MenuKeys.Right);
        bool focus = _libFocus == 2;
        Press(MenuKeys.A);
        bool armed = Library.Count == 1 && LibDeleteArmed;
        Press(MenuKeys.A);
        bool deleted = Library.Count == 0 && Ret.Same(mine);
        Press(MenuKeys.Left);
        Press(MenuKeys.Left);
        Press(MenuKeys.A);
        bool padSave = Library.Count == 1 && _libFocus == 0;
        // OVERWRITE (owner 12-12): the saved one changed on the page, OVERWRITE twice puts it over SAVED 1 (no new one); a
        // built-in preset loaded: nothing to overwrite
        Ret.Layers[0].Size = Ret.Layers[0].Size >= 1.5f ? 1 : Ret.Layers[0].Size + 0.25f;
        bool canOver = CanOverwrite;
        Tap("libover");
        bool overArmed = LibOverwriteArmed && !Library[0].Reticle.Same(Ret);
        Tap("libover");
        bool over = Library.Count == 1 && Library[0].Name == "SAVED 1" && Library[0].Reticle.Same(Ret) && !ReferenceEquals(Library[0].Reticle, Ret)
            && PresetNow() == "SAVED 1";
        // UNSAVED EDIT (owner 12-12): a change, then PRESET on: the edit kept, round back to it on the PRESET row
        Ret.Layers[0].Opacity = 0.5f;
        HudReticle edit = Ret.Copy();
        Tap("pnext");
        bool kept = Draft is HudReticle dr && dr.Same(edit) && !Ret.Same(edit);
        Tap("pprev");
        bool back2 = Ret.Same(edit) && PresetNow() == DraftName;
        // a built-in loaded: OVERWRITE off; the game's reticle by Select keeps the draft too
        ApplyPreset(1);
        bool noOver = !CanOverwrite;
        Ret.Layers[0].Opacity = 0.6f;
        HudReticle edit2 = Ret.Copy();
        Press(MenuKeys.Select);
        bool gameKeeps = Ret.IsGame && Draft is HudReticle dr2 && dr2.Same(edit2);
        // SAVE with the game's reticle showing: the draft filed in the library (no progress lost), none left
        Save();
        bool filed = Library.Count == 2 && Library[1].Reticle.Same(edit2) && Draft == null && Ret.IsGame;
        Log.Info("MPHHud", $"dev librarytouch: saved {saved}, second save refused {once}, PRESET on to GAME {toGame}, back loads it {loaded}, undo {undoLoad}, "
            + $"redo {redoLoad}, IMPERIALIST page loads it {sniper}, settings JSON keeps it {json}, pad focus {focus}, delete armed {armed}, "
            + $"deleted {deleted}, pad save {padSave}, overwrite on {canOver}/armed {overArmed}/done {over}, edit kept {kept}, back to it {back2}, "
            + $"built-in no overwrite {noOver}, game reticle keeps edit {gameKeeps}, SAVE files it {filed} -> "
            + (saved && once && toGame && loaded && undoLoad && redoLoad && sniper && json && focus && armed && deleted && padSave
                && canOver && overArmed && over && kept && back2 && noOver && gameKeeps && filed ? "PASS" : "FAIL"));
        return true;
    }

    void SetReticle(HudReticle reticle)
    {
        _layout.Profiles.SetReticle(_layout.HunterKey, reticle, _reticleId);
        _layout.Resolve();
    }

    void CloseReticlePage()
    {
        _reticlePage = false;
        _drawPage = _pickPage = false;
        _drag = Drag.None;
    }

    bool RowOn(int row)
    {
        ReticleLayer? l = Layer;
        return row switch
        {
            RowPreset or RowLayer or RowLibrary => true,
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

    // COPY (owner 2026-12-11: "a way to copy an existing reticle into another layer for editing, firing animation and all
    // if its there"): the picked layer as a new DRAWN layer just above it, to draw on (ReticleArt.ToDrawing): a hunter's
    // reticle with its fire frames, a shape as its pixels, a drawing as it is; the copy is picked, the RETICLE page stays
    // (owner 2026-12-12: "can the layer copy not automatically open the layer"; DRAW opens it)
    void CopyLayerToDrawing()
    {
        ReticleLayer? src = Layer;
        if (src == null) return;
        if (Ret.Layers.Count >= HudReticle.MaxLayers)
        {
            Toast("FOUR LAYERS AT MOST: REMOVE ONE TO COPY");
            return;
        }
        ReticleLayer copy = ReticleArt.ToDrawing(src, _layout.HunterIndex, out bool cut);
        if (copy.Pixels.Length == 0 && !copy.HasFireDrawing)
        {
            Toast("NOTHING TO COPY IN THAT LAYER");
            return;
        }
        Ret.Layers.Insert(_layer + 1, copy);
        _layer++;
        Touched();
        Toast("COPIED AS LAYER " + (_layer + 1) + (copy.FireFrames ? " WITH ITS FIRE FRAMES" : "")
            + (cut ? ": EDGES PAST 32 PIXELS CUT" : ": DRAW TO EDIT IT"));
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

    // the PRESET row cycles the built-in presets, then the player's LIBRARY (owner 2026-12-12); picking one is an edit (the
    // editor's UNDO takes it back)
    List<SavedReticle> Library => _layout.Profiles.Library;

    // UNSAVED EDIT (owner 2026-12-12: "if youre in the middle of customizing a reticle and you change the presets you loose
    // all progress this should be saved as you go, temporarily until you save the whole hud or you exit without saving and it
    // goes back to previous"): a custom reticle a PRESET pick (or GAME RETICLE) puts away is kept here for this editor
    // session, one a hunter and reticle part, and comes back as UNSAVED EDIT at the end of the PRESET row. The HUD's SAVE
    // files one not in use into the LIBRARY (SaveDrafts); EXIT without saving drops them with the editor (a new editor opens
    // with none). The editor's UNDO still steps back through the picks as before.
    sealed record DraftReticle(string HunterKey, string Id, HudReticle Reticle);
    readonly Dictionary<string, DraftReticle> _drafts = new();
    const string DraftName = "UNSAVED EDIT";
    string DraftKey => _layout.HunterKey + "|" + _reticleId;
    HudReticle? Draft => _drafts.TryGetValue(DraftKey, out DraftReticle? d) ? d.Reticle : null;

    // the reticle on the page into the draft when it's one of the player's own not kept anywhere else; true when kept now
    bool KeepDraft()
    {
        HudReticle r = Ret;
        if (r.IsGame || r.PresetIndex() >= 0 || _layout.Profiles.LibraryIndexOf(r) >= 0) return false;
        if (Draft is HudReticle d && d.Same(r)) return false;
        _drafts[DraftKey] = new DraftReticle(_layout.HunterKey, _reticleId, r.Copy());
        return true;
    }

    // the HUD's SAVE (HudEditor.Save): a draft that isn't the reticle in use goes into the LIBRARY, so a save never loses it;
    // one in use is saved as the reticle. Then none are left (from here on EXIT goes back to this save). What became of
    // them, for SAVE's message ("" = nothing to say)
    string SaveDrafts()
    {
        string said = "";
        HudProfiles prof = _layout.Profiles;
        var keep = new List<string>();
        foreach ((string key, DraftReticle d) in _drafts)
        {
            HudReticle inUse = prof.ReticleFor(d.HunterKey, d.Id);
            if (d.Reticle.Same(inUse) || prof.LibraryIndexOf(d.Reticle) >= 0 || d.Reticle.IsGame) continue;
            SavedReticle? added = prof.AddToLibrary(d.Reticle);
            if (added == null) { keep.Add(key); said = "LIBRARY FULL, YOUR UNSAVED EDIT STAYS ON THE PRESET ROW UNTIL YOU LEAVE"; continue; }
            if (said == "") said = "YOUR UNSAVED EDIT IS IN THE LIBRARY AS " + added.Name;
        }
        foreach (string key in new List<string>(_drafts.Keys)) if (!keep.Contains(key)) _drafts.Remove(key);
        return said;
    }

    // the saved reticle last loaded from the PRESET row on this page (by name: the editor's UNDO puts back copies), for
    // OVERWRITE (owner 2026-12-12: "is there a way to overwrite a reticle or does the save button always save a new one")
    string _libFrom = "", _libFromKey = "";
    double _libOverwriteArmedUntil;
    int LibFromIndex => _libFromKey != DraftKey || _libFrom == "" ? -1 : Library.FindIndex(s => s.Name == _libFrom);
    bool CanOverwrite => LibFromIndex >= 0 && !Ret.IsGame && !Ret.Same(Library[LibFromIndex].Reticle);
    bool LibOverwriteArmed => _clock.Elapsed.TotalSeconds < _libOverwriteArmedUntil;

    // the PRESET row's index (built-ins, then the library, then UNSAVED EDIT): picks that one (a custom reticle on the page
    // kept as the draft first)
    void ApplyPreset(int index)
    {
        bool kept = KeepDraft();
        HudReticle? draft = Draft;
        int np = HudReticle.PresetNames.Length, nl = Library.Count, count = np + nl + (draft != null ? 1 : 0);
        _preset = (index % count + count) % count;
        _libFrom = "";
        if (_preset < np) SetReticle(HudReticle.Preset(_preset));
        else if (_preset < np + nl)
        {
            SetReticle(Library[_preset - np].Reticle.Copy());
            _libFrom = Library[_preset - np].Name;
            _libFromKey = DraftKey;
        }
        else SetReticle(draft!.Copy());
        _layer = 0;
        if (kept) Toast("YOUR EDIT IS KEPT: " + DraftName + " ON THE PRESET ROW");
    }

    // left / right on the PRESET row: on from the reticle on the page (a custom one is UNSAVED EDIT's place)
    void StepPreset(int dir)
    {
        bool kept = KeepDraft();
        PresetNow();
        ApplyPreset(_preset + dir);
        if (kept) Toast("YOUR EDIT IS KEPT: " + DraftName + " ON THE PRESET ROW");
    }

    // the PRESET row's name now: a built-in preset's, a saved reticle's, UNSAVED EDIT, or CUSTOM
    string PresetNow()
    {
        int presetNow = Ret.PresetIndex();
        if (presetNow >= 0)
        {
            _preset = presetNow;
            return HudReticle.PresetNames[presetNow];
        }
        int saved = _layout.Profiles.LibraryIndexOf(Ret);
        if (saved >= 0)
        {
            _preset = HudReticle.PresetNames.Length + saved;
            return Library[saved].Name;
        }
        if (Draft is HudReticle d && d.Same(Ret))
        {
            _preset = HudReticle.PresetNames.Length + Library.Count;
            return DraftName;
        }
        return "CUSTOM";
    }

    // GAME RETICLE (the button, Select): the game's own, a custom one on the page kept as the draft first
    void PickGameReticle()
    {
        bool kept = KeepDraft();
        SetReticle(new HudReticle());
        _layer = 0;
        _row = RowPreset;
        _libFrom = "";
        Toast(kept ? "THE GAME'S RETICLE (YOUR EDIT IS KEPT ON THE PRESET ROW)" : "THE GAME'S RETICLE");
    }

    // OVERWRITE: the saved reticle last loaded from the PRESET row gets the reticle on the page (pressed twice; the
    // editor's UNDO / EXIT take it back, SAVE keeps it)
    void OverwriteLibrary()
    {
        _row = RowLibrary;
        _libFocus = 1;
        int at = LibFromIndex;
        if (at < 0) { Toast("LOAD A SAVED RETICLE ON THE PRESET ROW, CHANGE IT, THEN OVERWRITE"); return; }
        if (!CanOverwrite) { Toast(Library[at].Name + " IS THE SAME ALREADY"); return; }
        double now = _clock.Elapsed.TotalSeconds;
        if (now >= _libOverwriteArmedUntil)
        {
            _libOverwriteArmedUntil = now + 2.5;
            Toast("OVERWRITE " + Library[at].Name + "? PRESS AGAIN");
            return;
        }
        _libOverwriteArmedUntil = 0;
        Library[at].Reticle = Ret.Copy();
        Touched();
        Toast(Library[at].Name + " OVERWRITTEN: SAVE KEEPS IT");
    }

    // SAVE TO LIBRARY: the whole reticle into the library under the next free name (kept with the editor's SAVE)
    void SaveToLibrary()
    {
        _row = RowLibrary;
        _libFocus = 0;
        HudProfiles prof = _layout.Profiles;
        int preset = Ret.PresetIndex(), saved = prof.LibraryIndexOf(Ret);
        if (Ret.IsGame) { Toast("THE GAME'S RETICLE IS ON THE PRESET ROW ALREADY"); return; }
        if (preset >= 0) { Toast("THAT'S THE " + HudReticle.PresetNames[preset] + " PRESET ALREADY"); return; }
        if (saved >= 0) { Toast("SAVED ALREADY AS " + Library[saved].Name); return; }
        SavedReticle? added = prof.AddToLibrary(Ret);
        if (added == null) { Toast("THE LIBRARY IS FULL (" + HudProfiles.MaxLibrary + "): DELETE ONE FIRST"); return; }
        _libFrom = added.Name;
        _libFromKey = DraftKey;
        Touched();
        Toast("IN THE LIBRARY AS " + added.Name + ": SAVE KEEPS IT");
    }

    // DELETE: the saved reticle on the PRESET row out of the library (pressed twice; the reticle on screen stays)
    void DeleteFromLibrary()
    {
        _row = RowLibrary;
        _libFocus = 2;
        int saved = _layout.Profiles.LibraryIndexOf(Ret);
        if (saved < 0) { Toast("PICK A SAVED RETICLE ON THE PRESET ROW TO DELETE IT"); return; }
        double now = _clock.Elapsed.TotalSeconds;
        if (now >= _libDeleteArmedUntil)
        {
            _libDeleteArmedUntil = now + 2.5;
            Toast("DELETE " + Library[saved].Name + "? PRESS AGAIN");
            return;
        }
        _libDeleteArmedUntil = 0;
        string name = Library[saved].Name;
        Library.RemoveAt(saved);
        Touched();
        Toast(name + " DELETED");
    }

    bool LibDeleteArmed => _clock.Elapsed.TotalSeconds < _libDeleteArmedUntil;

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
        if (l.IsHunter || l.IsDrawn) l.Size = Math.Clamp(l.Size, 0.5f, 2f);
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
            case RowPreset: StepPreset(dir); break;
            case RowLibrary: _libFocus = Math.Clamp(_libFocus + dir, 0, 2); break;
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
            case RowThick: if (l != null) l.ThickValue = Step(l.ThickValue, 0.5f * dir, l.ThickMin, l.ThickMax); break; // (a drawing's own: ReticleLayer.DrawThickness)
            case RowGap: if (l != null) l.GapValue = Step(l.GapValue, 0.5f * dir, 0, ReticleLayer.MaxGap); break;
            case RowOpacity: if (l != null) l.Opacity = Step(l.Opacity, 0.05f * dir, 0.1f, 1); break;
            case RowOutline: if (l != null) l.Outline = !l.Outline; break;
        }
    }

    static float MinSizeFor(ReticleLayer l) => l.IsHunter || l.IsDrawn ? 0.5f : ReticleLayer.MinSize;
    static float MaxSizeFor(ReticleLayer l) => l.IsHunter || l.IsDrawn ? 2f : ReticleLayer.MaxSize;

    // ---- input ----

    void ReticlePress(MenuKeys keys)
    {
        if (_drawPage) { DrawPress(keys); return; }
        if (_pickPage) { PickPress(keys); return; }
        if ((keys & MenuKeys.B) != 0) { CloseReticlePage(); return; }
        if ((keys & MenuKeys.Start) != 0) { Save(); return; }
        if ((keys & MenuKeys.Select) != 0) PickGameReticle();
        if ((keys & MenuKeys.L) != 0) PickLayer(-1);
        if ((keys & MenuKeys.R) != 0) PickLayer(1);
        if ((keys & MenuKeys.X) != 0) AddLayer();
        if ((keys & MenuKeys.Y) != 0) RemoveLayer();
        if ((keys & MenuKeys.A) != 0)
        {
            if (_row == RowLayer && Ret.IsGame) AddLayer();
            else if (_row == RowLayer) CopyLayerToDrawing();
            else if (_row == RowOutline || _row == RowPreset) StepRow(_row, 1);
            else if (_row == RowLibrary && _libFocus == 0) SaveToLibrary();
            else if (_row == RowLibrary && _libFocus == 1) OverwriteLibrary();
            else if (_row == RowLibrary) DeleteFromLibrary();
            else if (_row == RowType && Layer is { IsDrawn: true }) OpenDrawPage();
            else if (_row == RowColour && Layer != null) OpenPicker(false);
            else if (_row == RowEnemy && Layer != null) OpenPicker(true);
        }
        int dx = ((keys & MenuKeys.Right) != 0 ? 1 : 0) - ((keys & MenuKeys.Left) != 0 ? 1 : 0);
        int dy = ((keys & MenuKeys.Up) != 0 ? 1 : 0) - ((keys & MenuKeys.Down) != 0 ? 1 : 0);
        if (dx != 0 || dy != 0) ReticleNavigate(dx, dy);
        if ((keys & MenuKeys.L2) != 0 && Layer != null) StepRow(RowOpacity, -1);
        if ((keys & MenuKeys.R2) != 0 && Layer != null) StepRow(RowOpacity, 1);
    }

    void ReticleNavigate(int dx, int dy)
    {
        if (_drawPage) { DrawNavigate(dx, dy); return; }
        if (_pickPage) { PickNavigate(dx, dy); return; }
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
        if (_drawPage) { DrawWheel(notches); return; }
        if (_pickPage) { PickWheel(notches); return; }
        int row = _row is RowSize or RowThick or RowGap or RowOpacity ? _row : RowSize;
        if (Layer != null) StepRow(row, notches > 0 ? 1 : -1);
    }

    Rect ReticleHit(string name) => _rHits.TryGetValue(name, out Rect r) ? r : default;

    void ReticleDown(float x, float y)
    {
        if (_drawPage) { DrawDown(x, y); return; }
        if (_pickPage) { PickDown(x, y); return; }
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
        if (_drawPage) { DrawMoveDrag(x, y); return; }
        if (_pickPage) { PickMoveDrag(x, y); return; }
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
                l.ThickValue = Snap(l.ThickMin + f * (l.ThickMax - l.ThickMin), 0.5f);
                _row = RowThick;
                break;
            case "gap":
                l.GapValue = Snap(f * ReticleLayer.MaxGap, 0.5f);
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
        if (_drawPage) { DrawClick(name); return; }
        if (_pickPage) { PickClick(name); return; }
        switch (name)
        {
            case "draw": if (Layer is { IsDrawn: true }) { _row = RowType; OpenDrawPage(); } return;
            case "swc": if (Layer != null) { _row = RowColour; OpenPicker(false); } return;
            case "enc": if (Layer != null) { _row = RowEnemy; OpenPicker(true); } return;
            case "back": CloseReticlePage(); return;
            case "cancel": Exit(); return;
            case "save": Save(); return;
            case "pprev": _row = RowPreset; StepRow(RowPreset, -1); return;
            case "pnext": _row = RowPreset; StepRow(RowPreset, 1); return;
            case "tprev": _row = RowType; StepRow(RowType, -1); return;
            case "tnext": _row = RowType; StepRow(RowType, 1); return;
            case "add": _row = RowLayer; AddLayer(); return;
            case "remove": RemoveLayer(); return;
            case "lcopy": _row = RowLayer; CopyLayerToDrawing(); return;
            case "libsave": SaveToLibrary(); return;
            case "libover": OverwriteLibrary(); return;
            case "libdel": DeleteFromLibrary(); return;
            case "outline": _row = RowOutline; StepRow(RowOutline, 1); return;
            case "game": PickGameReticle(); return;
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
        if (_drawPage) DrawDrawPage();
        else if (_pickPage) DrawPickPage();
        if (_devTouch != null) DevTouchStep();
        if (_drawPage || _pickPage) return;
        float u = U, w = _width, h = _height;
        float pw = MathF.Min(w - 16 * u, 212 * u), pad = 6 * u;
        float px = 8 * u, py = 8 * u;
        float rowH = 15 * u;
        float ph = MathF.Min(h - 16 * u, pad + 18 * u + 70 * u + 4 * u + RowCount * rowH + 4 * u + 22 * u + 21 * u + pad);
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

        DrawReticlePreview(new Rect(x0, y, x1, y + 70 * u), _row == RowEnemy); // (ON ENEMY picked: its colour)
        y = _rPreview.Y1 + 4 * u;

        float labelX = x0 + 4 * u, ctrlL = x0 + 62 * u, ctrlR = x1;
        ReticleLayer? l = Layer;

        // PRESET  < NAME >
        RowFrame(RowPreset, y, rowH, x0, x1);
        Text("PRESET", labelX, y + 4 * u, 0, 0.85f * u, 0.85f, 0.9f, 1, 1);
        Cycler("p", ctrlL, ctrlR, y, rowH, PresetNow(), true);
        y += rowH;

        // LIBRARY  [SAVE NEW] [OVERWRITE] [DELETE]: the player's saved reticles, on the PRESET row after the built-in ones;
        // SAVE NEW adds one, OVERWRITE puts the reticle on the page over the saved one it was loaded from
        RowFrame(RowLibrary, y, rowH, x0, x1);
        Text("LIBRARY", labelX, y + 4 * u, 0, 0.85f * u, 0.85f, 0.9f, 1, 1);
        {
            bool padHere = _row == RowLibrary;
            int savedNow = _layout.Profiles.LibraryIndexOf(Ret);
            float lg = 3 * u, lw = (ctrlR - ctrlL - 2 * lg) / 3;
            var lsave = new Rect(ctrlL, y + 1.5f * u, ctrlL + lw, y + rowH - 1.5f * u);
            var lover = new Rect(lsave.X1 + lg, y + 1.5f * u, lsave.X1 + lg + lw, y + rowH - 1.5f * u);
            var del = new Rect(ctrlR - lw, y + 1.5f * u, ctrlR, y + rowH - 1.5f * u);
            _rHits["libsave"] = lsave;
            _rHits["libover"] = lover;
            _rHits["libdel"] = del;
            Button(lsave, "SAVE NEW (" + Library.Count + ")", !Ret.IsGame && Library.Count < HudProfiles.MaxLibrary, padHere && _libFocus == 0);
            int from = LibFromIndex;
            Button(lover, LibOverwriteArmed ? "SURE?" : from >= 0 && CanOverwrite ? "OVERWRITE " + Library[from].Name.Replace(HudProfiles.LibraryPrefix, "") : "OVERWRITE",
                CanOverwrite, padHere && _libFocus == 1 || LibOverwriteArmed);
            Button(del, LibDeleteArmed ? "SURE?" : "DELETE", savedNow >= 0, padHere && _libFocus == 2 || LibDeleteArmed);
        }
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
            var remove = new Rect(ctrlR - 40 * u, cy0, ctrlR, cy0 + ch);
            _rHits["remove"] = remove;
            Button(remove, "REMOVE", true, false);
            // COPY: this layer as a new drawing (greyed at four layers), in the room between the chips (and +) and REMOVE
            float free = Ret.Layers.Count < HudReticle.MaxLayers ? cx + chip + 3 * u : cx;
            var copy = new Rect(MathF.Max(free, remove.X0 - 3 * u - 29 * u), cy0, remove.X0 - 3 * u, cy0 + ch);
            if (copy.W >= 14 * u)
            {
                _rHits["lcopy"] = copy;
                Button(copy, "COPY", Ret.Layers.Count < HudReticle.MaxLayers, false);
            }
        }
        y += rowH;

        // TYPE  < CROSS >
        RowFrame(RowType, y, rowH, x0, x1);
        Text("TYPE", labelX, y + 4 * u, 0, 0.85f * u, 0.85f, 0.9f, 1, l != null ? 1 : 0.35f);
        if (l != null && l.IsDrawn)
        {
            // DRAWN: its DRAW page (HudEditor.Draw.cs) from here
            var draw = new Rect(ctrlR - 40 * u, y + 1.5f * u, ctrlR, y + rowH - 1.5f * u);
            _rHits["draw"] = draw;
            Cycler("t", ctrlL, draw.X0 - 3 * u, y, rowH, ReticleLayer.KindName(l.Kind), true);
            Button(draw, "DRAW", true, true);
        }
        else Cycler("t", ctrlL, ctrlR, y, rowH, l != null ? ReticleLayer.KindName(l.Kind) : "-", l != null);
        y += rowH;

        // COLOUR  swatches
        RowFrame(RowColour, y, rowH, x0, x1);
        Text("COLOUR", labelX, y + 4 * u, 0, 0.85f * u, 0.85f, 0.9f, 1, l != null ? 1 : 0.35f);
        if (l != null)
        {
            string[] sw = Swatches(l);
            const float HunterBox = 3; // the HUNTER box: three swatches wide, its name in it
            const float CustomBox = 3; // the CUSTOM box at the end: the colour picker (HudEditor.ColourPicker.cs)
            float sz = MathF.Min(rowH - 4 * u, (ctrlR - ctrlL - sw.Length * 2 * u) / (sw.Length - 1 + HunterBox + CustomBox));
            float sx = ctrlL;
            for (int i = 0; i < sw.Length; i++)
            {
                float bw = sw[i] == "" ? sz * HunterBox : sz;
                var r = new Rect(sx, y + (rowH - sz) / 2, sx + bw, y + (rowH + sz) / 2);
                _rHits["sw" + i] = new Rect(r.X0 - u, y, r.X1 + u, y + rowH); // (touch: the row's full height, the boxes are small)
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
            var custom = new Rect(sx, y + (rowH - sz) / 2, sx + sz * CustomBox, y + (rowH + sz) / 2);
            _rHits["swc"] = new Rect(custom.X0 - u, y, custom.X1 + u, y + rowH);
            CustomBoxDraw(custom, l.Color != "" && Array.IndexOf(sw, l.Color.ToUpperInvariant()) < 0 ? l.Color : null);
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
                _rHits["en" + i] = new Rect(r.X0 - u, y, r.X1 + u, y + rowH);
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
            string en = l.EnemyColor ?? "";
            float cw = MathF.Min(30 * u, ctrlR - sx);
            var custom = new Rect(sx, y + (rowH - sz) / 2, sx + cw, y + (rowH + sz) / 2);
            _rHits["enc"] = new Rect(custom.X0 - u, y, custom.X1 + u, y + rowH);
            CustomBoxDraw(custom, en != "" && Array.IndexOf(es, en.ToUpperInvariant()) < 0 ? en : null);
        }
        y += rowH;

        // the sliders
        y = RSlider(RowSize, "SIZE", "size", y, rowH, labelX, ctrlL, ctrlR,
            l == null ? 0 : (l.Size - MinSizeFor(l)) / (MaxSizeFor(l) - MinSizeFor(l)), l == null ? "-" : Num(l.Size) + "x");
        y = RSlider(RowThick, "THICKNESS", "thick", y, rowH, labelX, ctrlL, ctrlR,
            l == null ? 0 : (l.ThickValue - l.ThickMin) / (l.ThickMax - l.ThickMin),
            l != null && l.HasThickness ? Num(l.ThickValue) + (l.IsDrawn ? "x" : "") : "-");
        y = RSlider(RowGap, "GAP", "gap", y, rowH, labelX, ctrlL, ctrlR,
            l == null ? 0 : l.GapValue / ReticleLayer.MaxGap, l != null && l.HasGap ? Num(l.GapValue) : "-");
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
        string? aHint = _row == RowType && l is { IsDrawn: true } ? "A DRAW"
            : _row == RowLayer && l != null ? "A COPY THIS LAYER AS A DRAWING"
            : _row is RowColour or RowEnemy && l != null ? "A CUSTOM COLOUR"
            : _row == RowLibrary ? (_libFocus == 0 ? "A SAVE AS A NEW ONE  RIGHT: OVERWRITE, DELETE"
                : _libFocus == 1 ? "A OVERWRITE THE SAVED ONE YOU LOADED" : "A DELETE THE SAVED ONE  LEFT: SAVE, OVERWRITE")
            : _row == RowPreset && (Library.Count > 0 || Draft != null) ? "LEFT/RIGHT: PRESETS, THEN YOUR SAVED ONES" : null;
        if (aHint != null) Text(aHint, (x0 + x1) / 2, y + 14 * u, 2, 0.65f * u, Yellow[0], Yellow[1], Yellow[2], 0.9f);
    }

    // the CUSTOM box: a rainbow with CUSTOM on it; once a colour of its own is picked (`custom`), that colour, ringed
    void CustomBoxDraw(Rect r, string? custom)
    {
        float u = U;
        if (custom == null)
        {
            for (int i = 0; i < 6; i++)
            {
                (float ar, float ag, float ab) = FromHsv(i * 60, 0.75f, 1);
                (float br, float bg, float bb) = FromHsv((i + 1) * 60, 0.75f, 1);
                Gradient(new Rect(r.X0 + r.W * i / 6, r.Y0, r.X0 + r.W * (i + 1) / 6, r.Y1), (ar, ag, ab, 1), (br, bg, bb, 1), (ar, ag, ab, 1), (br, bg, bb, 1));
            }
        }
        else
        {
            (float cr, float cg, float cb) = ReticleLayer.Rgb(custom);
            Fill(r.X0, r.Y0, r.X1, r.Y1, cr, cg, cb, 1);
        }
        bool dark = custom == null || ReticleLayer.Rgb(custom) is var c && c.r * 0.3f + c.g * 0.59f + c.b * 0.11f > 0.55f;
        float ts = 0.7f * u, tw = s_font!.MeasureCanvas("CUSTOM", ts);
        if (tw > r.W - 2 * u && tw > 0) ts *= (r.W - 2 * u) / tw;
        Text("CUSTOM", (r.X0 + r.X1) / 2, (r.Y0 + r.Y1) / 2 - 4 * ts, 2, ts, dark ? 0.05f : 1, dark ? 0.06f : 1, dark ? 0.08f : 1, 1);
        bool on = custom != null;
        float t = on ? MathF.Max(2, 1.25f * u) : MathF.Max(1, 0.5f * u);
        float k = on ? MathF.Max(1, 0.5f * u) : 0;
        if (on) Frame(r.X0 - k, r.Y0 - k, r.X1 + k, r.Y1 + k, k, 0, 0, 0, 1);
        Frame(r.X0 - k - t, r.Y0 - k - t, r.X1 + k + t, r.Y1 + k + t, t, on ? Yellow[0] : 0, on ? Yellow[1] : 0, on ? Yellow[2] : 0, on ? 1 : 0.8f);
    }

    // the preview: the reticle zoomed on a dark square (the real one shows in the middle of the game too)
    void DrawReticlePreview(Rect box, bool onEnemy)
    {
        float u = U;
        _rPreview = box;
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
        if (!Ret.IsGame && shown.Layers.Count > 1 && Layer != null)
        {
            // more than one layer: the picked one as it is, the others faint (owner 2026-12-12: "can the selected layer show
            // on the preview"); the real reticle in the middle of the game shows them all as they are
            for (int i = 0; i < shown.Layers.Count; i++)
            {
                ReticleArt.EmitLayer(_list, shown.Layers[i], MathF.Round(pcx), MathF.Round(pcy), zoom, i == _layer ? 1 : 0.25f, 0, onEnemy,
                    _layout.HunterIndex, fireFrames: !Sniper);
            }
            Text("LAYER " + (_layer + 1), _rPreview.X0 + 4 * u, _rPreview.Y0 + 3 * u, 0, 0.7f * u, Yellow[0], Yellow[1], Yellow[2], 0.9f);
        }
        else ReticleArt.Emit(_list, shown, pcx, pcy, zoom, 1, 0, onEnemy, _layout.HunterIndex, fireFrames: !Sniper);
        if (Ret.IsGame) Text(Sniper ? "THE GAME'S SCOPE" : "THE GAME'S RETICLE", pcx, _rPreview.Y1 - 9 * u, 2, 0.7f * u, 0.7f, 0.8f, 0.9f, 1);
        else if (Layer is { IsDrawn: true } dl && string.IsNullOrEmpty(dl.Pixels))
        {
            Text("NOTHING DRAWN YET: PRESS DRAW", pcx, _rPreview.Y1 - 9 * u, 2, 0.7f * u, 0.7f, 0.8f, 0.9f, 1);
        }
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
        float vs = 0.85f * u, vw = s_font!.MeasureCanvas(value, vs);
        if (vw > 28 * u && vw > 0) vs *= 28 * u / vw; // (a long value, "355 DEG", shrinks to its room)
        Text(value, r, y + (rowH - 8 * vs) / 2, 1, vs, 1, 1, 1, a);
        return y + rowH;
    }

    // canvas pixels per DS pixel for the preview: 2 UI units, smaller when the reticle wouldn't fit
    static float PreviewZoom(HudReticle r, float room, float want) => MathF.Min(want, room / ReticleExtent(r));

    // how far the reticle's art reaches from its centre, in DS pixels (its biggest layer)
    static float ReticleExtent(HudReticle r)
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
                ReticleLayer.DrawnKind => (ReticleLayer.DrawSize / 2f + (l.DrawThickness - 1) / 2) * l.Size + l.DrawGap,
                _ => (ReticleArt.HunterArt(l.HunterIndex, l.IsScope)?.Height ?? 32) / 2f * l.Size
            };
            extent = MathF.Max(extent, e + (l.Outline ? 1 : 0));
        }
        return extent;
    }
}
