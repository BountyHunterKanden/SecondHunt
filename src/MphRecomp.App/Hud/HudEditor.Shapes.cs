using System;
using System.Collections.Generic;
using MphRecomp.Config;
using MphRecomp.Frontend;

namespace MphRecomp.App;

// The DRAW page's SHAPES (owner 2026-12-12: "can i also get basic shape tools like a circle and rectangle that can be
// warped and then applied like a brush", then "build it this way yes" to the plan): the BRUSH row picks the brush, PIXEL
// (the pen's one pixel) or a CIRCLE / RECT / TRIANGLE (owner 12-12 "first can we add triangle as a shape": point up). A shape just picked is made first: a drag on the grid draws its box from one
// corner to the other (a tap puts the last size there). Then it stays on the pen as a brush: a tap stamps it where the tap
// is, a drag paints with it (stamped at every cell along the way), and the PEN / ERASER pick and the mirrors apply as to
// the pen. Warped with the handles on its outline (a corner: width and height, a side: one of them, both about its middle;
// the middle one moves it, a tap on it stamps it where it is). An outline one pixel thick (owner 12-12, on the first
// layout: "too many buttons now ... it was better before this", "no width and height boxes, no filled": one row, no W / H /
// TURN boxes, no FILLED / THICK). Worked out afresh at every size (Core ReticleShape). Pad: the D-pad moves it, A held stamps and paints, L / R tapped make it smaller / bigger, L or R held with the D-pad its width (left / right) and height (up / down) (owner 12-12 "there should be a way to adjust size as a whole, and height, and width, of a shape brush with control pad or keyboard"; keyboard: Q / E and the arrows), B back to PIXEL. A
// stamp, or a drag from down to up, is one step of the drawing's UNDO.
internal sealed partial class HudEditor
{
    int _shapeKind;                     // 0 = PIXEL, ReticleShape.Circle / Rectangle / Triangle
    bool _shapeMaking;                  // picked, not made yet: the next drag on the grid draws its box
    bool _makeDragging;
    int _makeX, _makeY, _makeW, _makeH; // the corner a make drag started at; the size before it (a tap keeps it)
    static int s_shapeW = 9, s_shapeH = 9; // (kept while the app runs, as the mirrors)
    int _shapeX = DrawN / 2 - 1, _shapeY = DrawN / 2 - 1; // the anchor cell (the box's middle cell)
    string _shapeHandle = "";
    bool _handleMoved;
    List<(int dx, int dy)>? _shapeCells;
    (int, int, int) _shapeKey;
    (int, int)? _tapCell;               // the cell a touch went down on (DrawDown)
    float _handleTravel;                // how far a held handle's finger has gone (screen)
    double _dragMidX, _dragMidY;        // a handle drag's box middle, kept from its start (so the size can't flip-flop)
    float _grabDX, _grabDY;             // where on the handle the finger took it (screen): the handle follows from there
    int _grabShapeX, _grabShapeY;       // the middle handle: the shape's cell when taken (it moves by how far the finger goes)
    int _sizeHold;                      // L (-1) / R (+1) pressed with a shape picked and still held: the D-pad sizes it
    bool _sizeUsed;                     // ... and the D-pad did (let go: no whole-size step)

    bool ShapeOn => _shapeKind != 0;

    List<(int dx, int dy)> ShapeCells()
    {
        var key = (_shapeKind, s_shapeW, s_shapeH);
        if (_shapeCells == null || key != _shapeKey)
        {
            _shapeCells = ReticleShape.Offsets(_shapeKind, s_shapeW, s_shapeH, 0, false, 1);
            _shapeKey = key;
        }
        return _shapeCells;
    }

    // the shape at (x, y) into the drawing (with the mirrors; no pack)
    void StampAt(bool[] on, int x, int y, bool value)
    {
        foreach ((int dx, int dy) in ShapeCells()) SetCell(on, x + dx, y + dy, value);
    }

    // pad: `fromPad` puts it on the pad's cursor at once (no box to drag)
    void PickShape(int kind, bool fromPad = false)
    {
        ShapeMakeEnd();
        _moveTool = false;
        if (kind == 0)
        {
            _shapeKind = 0;
            _shapeMaking = false;
            Toast(_eraser ? "ERASER: ONE PIXEL" : "PEN: ONE PIXEL");
            return;
        }
        // the same shape again: make a new one; the other shape: this one's box and turn kept
        bool again = _shapeKind == kind || _shapeKind == 0;
        _shapeKind = kind;
        string name = kind switch { ReticleShape.Circle => "CIRCLE", ReticleShape.Triangle => "TRIANGLE", _ => "RECT" };
        if (fromPad || _padCursor)
        {
            _shapeMaking = false;
            (_shapeX, _shapeY) = CurSrc();
            Toast(name + ": HOLD A TO STAMP AND PAINT");
            return;
        }
        _shapeMaking = again;
        Toast(_shapeMaking ? name + ": DRAG ON THE GRID TO MAKE IT" : name + ": TAP TO STAMP, DRAG TO PAINT");
    }

    // a make drag let go: the box is made (a tap: the last size there)
    void ShapeMakeEnd()
    {
        if (!_makeDragging) return;
        _makeDragging = false;
        _shapeMaking = false;
        if (s_shapeW == 1 && s_shapeH == 1 && _makeW > 0)
        {
            s_shapeW = _makeW;
            s_shapeH = _makeH;
        }
        Toast("TAP TO STAMP, DRAG TO PAINT");
    }

    // every frame (DrawDrawPageScaled): a make drag let go ends it; the pad's pen lifts once A is let go
    void ShapeFrame()
    {
        if (_makeDragging && !(_drag == Drag.Size && _slider == "smake")) ShapeMakeEnd();
        if (_shapeHandle != "" && !(_drag == Drag.Size && _slider == "shandle")) ShapeHandleUp();
        // L / R let go: a tap (no D-pad while held) is the whole size, smaller / bigger
        if (_sizeHold != 0 && !MenuHold.Shoulder && !_devHoldShoulder)
        {
            if (!_sizeUsed && ShapeOn) ShapeResize(_sizeHold, _sizeHold);
            _sizeHold = 0;
        }
        if (_penDown && !MenuHold.A && !_devHoldA)
        {
            _penDown = false;
            _lastCellX = -1;
        }
    }

    // a handle's reach on the screen (a fingertip's, about 1.6 cells at 1X on a 720p screen)
    float HandleReach => MathF.Max(1.3f * _cell, 13 * U);

    bool _devHoldA, _devHoldShoulder; // (the dev test's A / L held)

    // L / R pressed with a shape picked: held (the host says so), it waits: the D-pad then sizes width / height, and a let go
    // with no D-pad is the whole size (ShapeFrame); a host that doesn't say: the whole size at once
    void ShapeSizeKey(int dir)
    {
        if (MenuHold.Shoulder || _devHoldShoulder)
        {
            _sizeHold = dir;
            _sizeUsed = false;
            return;
        }
        ShapeResize(dir, dir);
    }

    // the shape's middle on the grid (cells) and its turn
    (double cx, double cy, double c, double s) ShapeFrameAt()
    {
        int x0 = _shapeX - (s_shapeW - 1) / 2, y0 = _shapeY - (s_shapeH - 1) / 2;
        return (x0 + s_shapeW / 2.0, y0 + s_shapeH / 2.0, 1, 0);
    }

    static readonly (string name, int hx, int hy)[] s_handles =
    {
        ("c", 0, 0), ("l", -1, 0), ("r", 1, 0), ("t", 0, -1), ("b", 0, 1), ("tl", -1, -1), ("tr", 1, -1), ("bl", -1, 1), ("br", 1, 1),
    };

    // the drawing's ROTATE turn nearer a quarter turn than not (45 and 135: not): the shape's width shows up and down
    bool ShapeSideways
    {
        get
        {
            if (!_turnOn) return false;
            int d = ((_turnDeg % 180) + 180) % 180;
            return d > 45 && d < 135;
        }
    }

    // a handle's place on the screen
    (float x, float y) HandleAt(int hx, int hy)
    {
        (double cx, double cy, double c, double s) = ShapeFrameAt();
        double lx = hx * s_shapeW / 2.0, ly = hy * s_shapeH / 2.0;
        double gx = cx + lx * c - ly * s, gy = cy + lx * s + ly * c; // (clockwise on a y-down screen)
        return (_canvas.X0 + (float)(gx - _viewX) * _cell, _canvas.Y0 + (float)(gy - _viewY) * _cell);
    }

    // a touch on the grid with a shape picked: true when the shape took it (a make drag, a handle); else it stamps / paints
    // (x, y: on the sheet, the grid's ROTATE turn undone: DrawDown)
    bool ShapeDown(float x, float y)
    {
        ShapeMakeEnd();
        if (!ShapeOn) return false;
        if (_shapeMaking)
        {
            (int mx, int my) = CellOf(x, y);
            _padCursor = false;
            _makeDragging = true;
            _makeX = mx;
            _makeY = my;
            _makeW = s_shapeW;
            _makeH = s_shapeH;
            s_shapeW = s_shapeH = 1;
            _shapeX = mx;
            _shapeY = my;
            _drag = Drag.Size;
            _slider = "smake";
            return true;
        }
        // the nearest handle in reach (owner 12-12 "the center and different adjust points are hard to grab": a finger's reach,
        // the middle one's wider)
        float reach = HandleReach, best = 1;
        string pick = "";
        foreach ((string name, int hx, int hy) in s_handles)
        {
            (float px, float py) = HandleAt(hx, hy);
            float r = name == "c" ? reach * 1.5f : reach;
            float d = ((px - x) * (px - x) + (py - y) * (py - y)) / (r * r);
            if (d < best) { best = d; pick = name; }
        }
        if (pick == "") return false;
        _padCursor = false;
        _shapeHandle = pick;
        (_dragMidX, _dragMidY, _, _) = ShapeFrameAt();
        // (taken off its middle, a fingertip's reach away: the handle keeps that offset, so nothing jumps to the finger)
        foreach ((string name, int hx, int hy) in s_handles)
        {
            if (name != pick) continue;
            (float px, float py) = HandleAt(hx, hy);
            (_grabDX, _grabDY) = (x - px, y - py);
        }
        (_grabShapeX, _grabShapeY) = (_shapeX, _shapeY);
        _handleMoved = false;
        _drag = Drag.Size;
        _slider = "shandle";
        return true;
    }

    void ShapeDrag(float x, float y)
    {
        if (_slider == "smake")
        {
            int cx = ViewCell(x, _canvas.X0, _viewX), cy = ViewCell(y, _canvas.Y0, _viewY);
            int x0 = Math.Min(cx, _makeX), x1 = Math.Max(cx, _makeX), y0 = Math.Min(cy, _makeY), y1 = Math.Max(cy, _makeY);
            s_shapeW = Math.Clamp(x1 - x0 + 1, 1, ReticleShape.MaxSize);
            s_shapeH = Math.Clamp(y1 - y0 + 1, 1, ReticleShape.MaxSize);
            _shapeX = x0 + (s_shapeW - 1) / 2;
            _shapeY = y0 + (s_shapeH - 1) / 2;
            return;
        }
        if (_slider != "shandle" || _cell <= 0) return;
        double fx = _viewX + (x - _grabDX - _canvas.X0) / _cell, fy = _viewY + (y - _grabDY - _canvas.Y0) / _cell;
        if (_shapeHandle == "c")
        {
            // (by how far the finger has gone: an even size's middle is a cell edge, and flooring it jumped a cell)
            int nx = Math.Clamp(_grabShapeX + (int)Math.Round(fx - _dragMidX), 0, DrawN - 1);
            int ny = Math.Clamp(_grabShapeY + (int)Math.Round(fy - _dragMidY), 0, DrawN - 1);
            if (nx != _shapeX || ny != _shapeY) _handleMoved = true;
            _shapeX = nx;
            _shapeY = ny;
            return;
        }
        // (from the middle the drag started with: the box's middle moves half a cell as its size goes odd / even, and measuring
        // from it made the size flip back and forth under a still finger; owner 12-12 "the shape kind of shakes")
        (_, _, double c, double s) = ShapeFrameAt();
        double dx = fx - _dragMidX, dy = fy - _dragMidY;
        double lx = dx * c + dy * s, ly = -dx * s + dy * c; // (the turn undone)
        int w = s_shapeW, h = s_shapeH;
        if (_shapeHandle.Contains('l') || _shapeHandle.Contains('r')) w = Math.Clamp((int)Math.Round(2 * Math.Abs(lx)), 1, ReticleShape.MaxSize);
        if (_shapeHandle.Contains('t') || _shapeHandle.Contains('b')) h = Math.Clamp((int)Math.Round(2 * Math.Abs(ly)), 1, ReticleShape.MaxSize);
        if (w != s_shapeW || h != s_shapeH) _handleMoved = true;
        s_shapeW = w;
        s_shapeH = h;
    }

    // a touch let go on a handle: the middle one tapped (not moved) stamps the shape where it is; another one tapped (the size
    // not changed, the finger kept still) stamps it where the tap was, as a tap off the handles does (their reach is a
    // fingertip's, so it takes in taps meant to stamp next to the shape)
    void ShapeHandleUp()
    {
        if (_shapeHandle == "c" && !_handleMoved)
        {
            _lastCellX = -1;
            Stroke(_shapeX, _shapeY);
            DrawHistFlush(true);
        }
        else if (_shapeHandle != "" && !_handleMoved && _handleTravel < 0.6f * HandleReach && _tapCell is (int tx, int ty) && OnSheet(tx, ty))
        {
            _lastCellX = -1;
            Stroke(tx, ty);
            DrawHistFlush(true);
        }
        _shapeHandle = "";
    }

    void ShapeResize(int dw, int dh)
    {
        if (!ShapeOn) { Toast("PICK A SHAPE FIRST"); return; }
        s_shapeW = Math.Clamp(s_shapeW + dw, 1, ReticleShape.MaxSize);
        s_shapeH = Math.Clamp(s_shapeH + dh, 1, ReticleShape.MaxSize);
        _shapeMaking = false;
        Toast(s_shapeW + " x " + s_shapeH);
    }

    // the BRUSH row's buttons (true: one of theirs)
    bool ShapeClick(string name)
    {
        switch (name)
        {
            case "spx": PickShape(0); return true;
            case "scirc": PickShape(ReticleShape.Circle, _padStrip >= 0); return true;
            case "srect": PickShape(ReticleShape.Rectangle, _padStrip >= 0); return true;
            case "stri": PickShape(ReticleShape.Triangle, _padStrip >= 0); return true;
        }
        return false;
    }

    // ---- drawing ----

    // the shape on the grid (faint, its mirrored copies fainter), its outline and handles; `ox`, `oy`: cell 0, 0
    void DrawShapePreview(float ox, float oy, float r, float g, float b)
    {
        if (!ShapeOn || _cell <= 0) return;
        float u = U;
        float pr = _eraser ? 1 : r, pg = _eraser ? 0.35f : g, pb = _eraser ? 0.35f : b;
        // (the drawing turned by ROTATE: the shape's cells as they will show, turned on whole cells as the drawing is: Shown)
        void Cells(bool mx, bool my, float a)
        {
            var on = new bool[DrawN * DrawN];
            foreach ((int dx, int dy) in ShapeCells())
            {
                int x = _shapeX + dx, y = _shapeY + dy;
                if (x < 0 || y < 0 || x >= DrawN || y >= DrawN) continue;
                if (mx) x = DrawN - 1 - x;
                if (my) y = DrawN - 1 - y;
                on[y * DrawN + x] = true;
            }
            if (_turnOn && ReticleLayer.Unpack(Shown(ReticleLayer.Pack(on))) is bool[] turned) on = turned;
            for (int y = 0; y < DrawN; y++)
            {
                for (int x = 0; x < DrawN; x++)
                {
                    if (!on[y * DrawN + x]) continue;
                    float x0 = ox + x * _cell, y0 = oy + y * _cell;
                    Fill(x0 + 1, y0 + 1, x0 + _cell - 1, y0 + _cell - 1, pr, pg, pb, a);
                }
            }
        }
        if (s_mirrorX) Cells(true, false, 0.2f);
        if (s_mirrorY) Cells(false, true, 0.2f);
        if (s_mirrorX && s_mirrorY) Cells(true, true, 0.2f);
        Cells(false, false, 0.45f);
        if (_shapeMaking && !_makeDragging) return;
        // the box's outline (dots along its turned sides) and the handles
        (double cx, double cy, double c, double s) = ShapeFrameAt();
        float dot = MathF.Max(1, 0.5f * u);
        double hw = s_shapeW / 2.0, hh = s_shapeH / 2.0;
        int steps = Math.Max(4, (s_shapeW + s_shapeH) * 2);
        for (int i = 0; i < steps; i++)
        {
            double t = (i + 0.5) / steps * 4;
            int side = (int)t;
            double f = t - side;
            (double lx, double ly) = side switch
            {
                0 => (-hw + 2 * hw * f, -hh),
                1 => (hw, -hh + 2 * hh * f),
                2 => (hw - 2 * hw * f, hh),
                _ => (-hw, hh - 2 * hh * f),
            };
            (float sx, float sy) = Turn(ox + (float)(cx + lx * c - ly * s) * _cell, oy + (float)(cy + lx * s + ly * c) * _cell);
            Fill(sx - dot, sy - dot, sx + dot, sy + dot, Yellow[0], Yellow[1], Yellow[2], 0.55f);
        }
        if (_makeDragging) return;
        float hs = MathF.Max(2.5f * u, 0.3f * _cell); // (drawn as before; only their reach is bigger: owner 12-12 "the handles themselves shouldnt be bigger but the \"hitboxes\" for them should be")
        foreach ((string name, int hx, int hy) in s_handles)
        {
            (float px, float py) = HandleAt(hx, hy);
            (px, py) = Turn(px, py); // (the handles turn with the drawing; a touch is turned back to them: DrawDown)
            bool held = _drag == Drag.Size && _slider == "shandle" && _shapeHandle == name;
            float[] col = name == "c" ? Cyan : Yellow;
            Fill(px - hs, py - hs, px + hs, py + hs, 0.05f, 0.07f, 0.1f, 0.9f);
            Frame(px - hs, py - hs, px + hs, py + hs, MathF.Max(1, 0.6f * u), col[0], col[1], col[2], held ? 1 : 0.85f);
            if (held) Fill(px - hs * 0.5f, py - hs * 0.5f, px + hs * 0.5f, py + hs * 0.5f, col[0], col[1], col[2], 1);
        }
    }

    // BRUSH  [PIXEL] [CIRCLE] [RECT] [TRIANGLE], laid out as the MIRROR / ROTATE rows (`ml0`: where their buttons start)
    float DrawShapeRows(float x0, float x1, float y, float rowH, float gap, float ml0)
    {
        float u = U, third = (x1 - ml0 - 3 * gap) / 4;
        Rect F(int i) => new(ml0 + i * (third + gap), y + 1 * u, ml0 + i * (third + gap) + third, y + rowH - 1 * u);
        Text("BRUSH", x0 + 4 * u, y + rowH / 2 - 3.4f * u, 0, 0.85f * u, 0.85f, 0.9f, 1, 1);
        string[] hits = { "spx", "scirc", "srect", "stri" };
        for (int i = 0; i < hits.Length; i++) _rHits[hits[i]] = F(i);
        Button(F(0), "PIXEL", true, _shapeKind == 0);
        Button(F(1), "CIRCLE", true, _shapeKind == ReticleShape.Circle);
        Button(F(2), "RECT", true, _shapeKind == ReticleShape.Rectangle);
        Button(F(3), "TRIANGLE", true, _shapeKind == ReticleShape.Triangle);
        return y + rowH;
    }

    // ---- dev test (MPH_DEV_HUDEDIT=shapetouch) ----

    bool DevShapeTouch(string what)
    {
        if (what != "shapetouch") return false;
        if (!_drawPage || _cell <= 0 || Layer is not { IsDrawn: true } l)
        {
            Log.Warn("MPHHud", "dev shapetouch: page not up");
            return true;
        }
        void Tap(string hit) { Touch(_rHits[hit].X0 + 2, _rHits[hit].Y0 + 2, 0); Touch(_rHits[hit].X0 + 2, _rHits[hit].Y0 + 2, 2); }
        float Cx(float c) => _canvas.X0 + (c + 0.5f - _viewX) * _cell;
        float Cy(float c) => _canvas.Y0 + (c + 0.5f - _viewY) * _cell;
        int Count(string px) { int n = 0; if (ReticleLayer.Unpack(px) is bool[] b) foreach (bool v in b) if (v) n++; return n; }
        bool On(string px, int x, int y) => ReticleLayer.Unpack(px) is bool[] b && b[y * DrawN + x];
        s_mirrorX = s_mirrorY = false;
        DrawPx = "";
        DrawHistFlush(true);
        // CIRCLE: picked = make; a drag from (4, 4) to (12, 12) makes a 9 x 9 box about (8, 8) and draws nothing
        _padCursor = false;
        Tap("scirc");
        bool making = _shapeKind == ReticleShape.Circle && _shapeMaking;
        Touch(Cx(4), Cy(4), 0);
        Touch(Cx(12), Cy(12), 1);
        Touch(Cx(12), Cy(12), 2);
        ShapeFrame();
        bool made = !_shapeMaking && s_shapeW == 9 && s_shapeH == 9 && _shapeX == 8 && _shapeY == 8 && DrawPx.Length == 0;
        // a tap at (20, 16): the circle stamped there, exactly Core's cells; one UNDO takes it off
        Touch(Cx(20), Cy(16), 0);
        Touch(Cx(20), Cy(16), 2);
        DrawHistFlush(false);
        var want = new bool[DrawN * DrawN];
        foreach ((int dx, int dy) in ReticleShape.Offsets(ReticleShape.Circle, 9, 9, 0, false, 1)) want[(16 + dy) * DrawN + 20 + dx] = true;
        bool stamp = DrawPx == ReticleLayer.Pack(want) && _shapeX == 20 && _shapeY == 16;
        Press(MenuKeys.L2);
        bool undo1 = DrawPx.Length == 0;
        // a drag from (8, 22) to (22, 22): painted all along, one UNDO step
        Touch(Cx(8), Cy(22), 0);
        Touch(Cx(15), Cy(22), 1);
        Touch(Cx(22), Cy(22), 1);
        Touch(Cx(22), Cy(22), 2);
        DrawHistFlush(false);
        int painted = Count(DrawPx);
        bool paint = painted > Count(ReticleLayer.Pack(want)) && On(DrawPx, 8 - 4, 22) && On(DrawPx, 22 + 4, 22);
        Press(MenuKeys.L2);
        bool undo2 = DrawPx.Length == 0;
        // the right handle dragged 2 cells out: 13 wide, height kept; the middle handle tapped: stamped where it is
        (float hx, float hy) = HandleAt(1, 0);
        Touch(hx, hy, 0);
        Touch(hx + 2 * _cell, hy, 1);
        Touch(hx + 2 * _cell, hy, 2);
        ShapeHandleUp();
        bool widened = s_shapeW == 13 && s_shapeH == 9 && DrawPx.Length == 0;
        (float mxp, float myp) = HandleAt(0, 0);
        Touch(mxp, myp, 0);
        Touch(mxp, myp, 2);
        ShapeHandleUp();
        bool centreStamp = DrawPx.Length > 0 && On(DrawPx, _shapeX + 6, _shapeY);
        Press(MenuKeys.L2);
        // RECT keeps the box (no new make); a stamp, then ERASER over it clears it
        Tap("srect");
        bool settings = _shapeKind == ReticleShape.Rectangle && !_shapeMaking && s_shapeW == 13 && s_shapeH == 9;
        Touch(Cx(16), Cy(16), 0);
        Touch(Cx(16), Cy(16), 2);
        ShapeFrame(); // (a frame: a tap on the shape's middle handle stamps it there)
        DrawHistFlush(false);
        int rect = Count(DrawPx);
        Tap("eraser");
        Touch(Cx(16), Cy(16), 0);
        Touch(Cx(16), Cy(16), 2);
        ShapeFrame(); // (a frame: a tap on the shape's middle handle stamps it there)
        DrawHistFlush(false);
        bool erased = rect >= 40 && Count(DrawPx) == 0; // (a 13 x 9 outline: 40 cells)
        Tap("pen");
        // mirrors: a stamp at (6, 6) lands in all four corners
        s_mirrorX = s_mirrorY = true;
        s_shapeW = s_shapeH = 5;
        Touch(Cx(6), Cy(6), 0);
        Touch(Cx(6), Cy(6), 2);
        DrawHistFlush(false);
        bool mirrored = On(DrawPx, 4, 6) && On(DrawPx, DrawN - 1 - 4, 6) && On(DrawPx, 4, DrawN - 1 - 6) && On(DrawPx, DrawN - 1 - 4, DrawN - 1 - 6);
        Press(MenuKeys.L2);
        s_mirrorX = s_mirrorY = false;
        // the pad: A held stamps at the cursor, the D-pad paints while held, A let go lifts (one UNDO step); B: back to PIXEL
        _curX = 10;
        _curY = 10;
        _devHoldA = true;
        Press(MenuKeys.A);
        bool padDown = _penDown && On(DrawPx, 8, 10);
        Press(MenuKeys.Right);
        Press(MenuKeys.Right);
        Press(MenuKeys.Right);
        bool padPaint = On(DrawPx, 15, 10) && _shapeX == 13;
        _devHoldA = false;
        ShapeFrame();
        bool lifted = !_penDown;
        DrawHistFlush(false);
        string padded = DrawPx;
        Press(MenuKeys.L2);
        bool padUndo = DrawPx.Length == 0 && padded.Length > 0;
        Press(MenuKeys.B);
        bool pixel = _shapeKind == 0 && _drawPage;
        // PIXEL with the pad: A pressed and let go = one pixel, no pen left down (not a toggle); held: a line
        _curX = 3;
        _curY = 3;
        Press(MenuKeys.A);
        ShapeFrame();
        bool tapOne = !_penDown && Count(DrawPx) == 1 && On(DrawPx, 3, 3);
        Press(MenuKeys.Right);
        bool noToggle = Count(DrawPx) == 1;
        _devHoldA = true;
        Press(MenuKeys.A);
        Press(MenuKeys.Down);
        Press(MenuKeys.Down);
        bool heldLine = _penDown && On(DrawPx, 4, 5);
        _devHoldA = false;
        ShapeFrame();
        bool heldUp = !_penDown;
        Press(MenuKeys.Down);
        bool stays = !On(DrawPx, 4, 6);
        // TRIANGLE: picked, a tap puts the last size (9 x 9) there; the stamp is Core's cells, its point up; one UNDO takes it off
        DrawPx = "";
        DrawHistFlush(true);
        s_shapeW = s_shapeH = 9;
        _padCursor = false; // (touch, as a player tapping the button: the pad steps above left the pad cursor on)
        Tap("stri");
        bool triPicked = _shapeKind == ReticleShape.Triangle && _shapeMaking;
        Touch(Cx(16), Cy(16), 0);
        Touch(Cx(16), Cy(16), 2);
        ShapeFrame();
        Touch(Cx(16), Cy(16), 0);
        Touch(Cx(16), Cy(16), 2);
        ShapeFrame();
        DrawHistFlush(false);
        var triWant = new bool[DrawN * DrawN];
        foreach ((int dx, int dy) in ReticleShape.Offsets(ReticleShape.Triangle, 9, 9, 0, false, 1)) triWant[(16 + dy) * DrawN + 16 + dx] = true;
        bool tri = DrawPx == ReticleLayer.Pack(triWant) && On(DrawPx, 16, 12) && !On(DrawPx, 12, 12) && On(DrawPx, 12, 20) && On(DrawPx, 20, 20);
        Press(MenuKeys.L2);
        bool triUndo = DrawPx.Length == 0;
        Press(MenuKeys.B);
        // a handle held still (owner 12-12 "the shape kind of shakes as you adjust the dimensions"): the right handle grabbed and
        // held (the handle) 4.8 cells right of the middle, moves sent again and again: the width stays put. (`oldWay`: the widths the old
        // sum gave, measuring from the box's middle as it is now, for the log)
        PickShape(ReticleShape.Circle, true);
        _padCursor = false;
        s_shapeW = s_shapeH = 9;
        _shapeX = _shapeY = 15;
        (double mx0, double my0, _, _) = ShapeFrameAt();
        (float hrx, float hry) = HandleAt(1, 0);
        // (grabbed from 1.2 cells off: in reach)
        Touch(hrx + 1.2f * _cell, hry, 0);
        bool grabbed = _shapeHandle == "r";
        float holdX = _canvas.X0 + (float)(mx0 + 4.8 + 1.2 - _viewX) * _cell; // (the finger 1.2 cells right of the handle, as taken)
        var widths = new List<int>();
        for (int i = 0; i < 6; i++) { Touch(holdX, hry, 1); widths.Add(s_shapeW); }
        Touch(holdX, hry, 2);
        ShapeFrame();
        bool still = widths.TrueForAll(w => w == widths[0]) && widths[0] == 10;
        var oldWay = new List<int>();
        int ow = 9;
        for (int i = 0; i < 6; i++)
        {
            double mid = (_shapeX - (ow - 1) / 2) + ow / 2.0;
            ow = Math.Clamp((int)Math.Round(2 * Math.Abs(mx0 + 4.8 - mid)), 1, ReticleShape.MaxSize);
            oldWay.Add(ow);
        }
        // the middle grabbed from 2 cells off (its reach is wider)
        s_shapeW = s_shapeH = 13;
        (float hcx, float hcy) = HandleAt(0, 0);
        Touch(hcx + 2f * _cell, hcy + 0.5f * _cell, 0);
        bool midGrab = _shapeHandle == "c";
        Touch(hcx + 2f * _cell, hcy + 0.5f * _cell, 3);
        _shapeHandle = "";
        _drag = Drag.None;
        // an even size's middle handle moved 3 cells: the shape moves 3, no jump on the first move
        s_shapeW = s_shapeH = 10;
        int sx0 = _shapeX;
        (float ecx, float ecy) = HandleAt(0, 0);
        Touch(ecx, ecy, 0);
        Touch(ecx + 0.2f * _cell, ecy, 1);
        bool noJump = _shapeX == sx0;
        Touch(ecx + 3f * _cell, ecy, 1);
        Touch(ecx + 3f * _cell, ecy, 2);
        ShapeFrame();
        bool evenMove = noJump && _shapeX == sx0 + 3 && DrawPx.Length == 0;
        // the pad: L / R held + the D-pad: width (left / right) and height (up / down); let go after: no whole step; a tap of
        // R: bigger both ways; a host that doesn't report L / R held: at once
        s_shapeW = s_shapeH = 9;
        int padX0 = _shapeX;
        _devHoldShoulder = true;
        Press(MenuKeys.R);
        bool waits = s_shapeW == 9 && s_shapeH == 9;
        Press(MenuKeys.Right);
        Press(MenuKeys.Right);
        Press(MenuKeys.Up);
        Press(MenuKeys.Left);
        bool wh = s_shapeW == 10 && s_shapeH == 10 && _shapeX == padX0;
        Press(MenuKeys.Down);
        Press(MenuKeys.Down);
        _devHoldShoulder = false;
        ShapeFrame();
        bool heldNoStep = s_shapeW == 10 && s_shapeH == 8 && _sizeHold == 0;
        _devHoldShoulder = true;
        Press(MenuKeys.R);
        _devHoldShoulder = false;
        ShapeFrame();
        bool tapBigger = s_shapeW == 11 && s_shapeH == 9;
        Press(MenuKeys.L);
        bool atOnce = s_shapeW == 10 && s_shapeH == 8;
        // the drawing turned 90 (or 100): L held + right widens it on the screen = the shape's height; up: its width. 30: as is
        (bool turnWas, int degWas) = (_turnOn, _turnDeg);
        bool screenAxes = true;
        foreach ((int deg, bool side) in new[] { (90, true), (100, true), (30, false), (135, false) })
        {
            (_turnOn, _turnDeg) = (true, deg);
            s_shapeW = 9;
            s_shapeH = 5;
            _devHoldShoulder = true;
            Press(MenuKeys.L);
            Press(MenuKeys.Right);
            Press(MenuKeys.Up);
            Press(MenuKeys.Up);
            _devHoldShoulder = false;
            ShapeFrame();
            screenAxes &= side ? s_shapeW == 11 && s_shapeH == 6 : s_shapeW == 10 && s_shapeH == 7;
        }
        (_turnOn, _turnDeg) = (turnWas, degWas);
        Press(MenuKeys.B);
        // cost: one 32 x 32 circle outline worked out, one 13 x 9 stamp
        var sw = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 20; i++) ReticleShape.Offsets(ReticleShape.Circle, 32, 32, 25 + i, false, 3);
        double makeMs = sw.Elapsed.TotalMilliseconds / 20;
        bool ok = making && made && stamp && undo1 && paint && undo2 && widened && centreStamp && settings && erased && mirrored
            && padDown && padPaint && lifted && padUndo && pixel && tapOne && noToggle && heldLine && heldUp && stays && triPicked && tri && triUndo
            && grabbed && still && midGrab && evenMove && waits && wh && heldNoStep && tapBigger && atOnce && screenAxes;
        Log.Info("MPHHud", $"dev shapetouch: making {making}, made 9x9 at 8,8 {made}, stamp = Core {stamp}, undo {undo1}, "
            + $"paint {paint} ({painted} px), undo {undo2}, handle widened {widened}, centre tap stamps {centreStamp}, rect keeps the box {settings}, "
            + $"eraser {erased}, mirrors {mirrored}, pad A down {padDown}, pad paint {padPaint}, lifted {lifted}, pad undo {padUndo}, "
            + $"B to PIXEL {pixel}, pixel tap one {tapOne}, no toggle {noToggle}, held line {heldLine}, let go lifts {heldUp}/{stays}, "
            + $"triangle picked {triPicked}, triangle = Core and point up {tri}, undo {triUndo}, "
            + $"handle grabbed 1.2 cells off {grabbed}, held still width {string.Join("/", widths)} {still} (old sum: {string.Join("/", oldWay)}), "
            + $"middle grabbed 2 cells off {midGrab}, even size moved 3 no jump {evenMove}, L/R held waits {waits}, held + D-pad width/height {wh}, let go no step {heldNoStep}, "
            + $"tap R bigger {tapBigger}, no host hold: at once {atOnce}, turned drawing sizes by the screen {screenAxes}, 32px circle {makeMs:F2} ms -> " + (ok ? "PASS" : "FAIL"));
        return true;
    }
}
