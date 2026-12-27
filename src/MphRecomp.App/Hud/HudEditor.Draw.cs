using System;
using System.Collections.Generic;
using MphRecomp.Config;
using MphRecomp.Frontend;

namespace MphRecomp.App;

// The HUD editor's DRAW page: the hand-drawn reticle (owner 2026-12-10, 0.7.0, "custom drawn reticles", a feature of its
// own, not the colour picker's). A reticle layer of TYPE DRAWN is the player's own drawing on a 32 x 32 DS-pixel grid, the
// size of the game's own reticle box (Config/HudReticle.cs ReticleLayer.Pixels, ReticleArt.EmitDrawn draws it). It's in
// one colour, the layer's COLOUR, so HUNTER, a picked colour, ON ENEMY and OUTLINE work on it as on a shape, and it stacks
// with the other layers. MIRROR (owner: "the ability to mirror horizontally or vertically or a combo of both to draw in one
// corner and get the same thing in all four corners"): LEFT-RIGHT and UP-DOWN, each on its own or both. The real reticle
// in the middle of the paused game shows every stroke. Touch / mouse: draw on the grid. Pad: the D-pad moves a cursor, A
// held draws (every move while it's held; owner 2026-12-12: pen and eraser "should be selected and then used with
// click/button press", not on / off), X picks pen / eraser, Y twice clears, L / R the mirrors, L2 / R2 undo /
// redo, Select the other layers, the right stick / wheel zoom, B back to the RETICLE page, Start saves. ZOOM (owner
// 2026-12-10: "and if theres not already there needs to be zoom"): 1X / 2X / 4X; zoomed, the grid shows a part of the
// drawing, the pad's cursor carries the view along, MOVE (a hand tool) drags it on touch, the small map beside the zoom
// buttons shows the whole drawing and where the view is (a tap / drag there moves the view too).
internal sealed partial class HudEditor
{
    bool _drawPage;
    int _curX = 15, _curY = 15;       // the pad's cursor (grid cell)
    bool _penDown;                     // the pad's pen: down while A is held (every cursor move draws; MenuHold, ShapeFrame)
    bool _padCursor;                   // the cursor shows once the pad is used (not for touch)
    bool _eraser;
    static bool s_mirrorX, s_mirrorY;  // (kept while the app runs: a player who mirrors keeps mirroring)
    // the reticle's other layers on the grid too, faint, at the grid's scale (owner 2026-12-10: "can there be a checkbox to
    // show the other layers in the reticle while drawing"); off until checked, kept while the app runs
    static bool s_showOthers;
    int _lastCellX = -1, _lastCellY = -1;
    double _clearArmedUntil;
    Rect _canvas;
    float _cell;                       // a cell on the screen (zoomed)
    // ZOOM: 1, 2 or 4 (kept while the app runs); the view's top left in cells (a part of the grid DrawN / zoom across)
    static readonly int[] s_zooms = { 1, 2, 4 };
    static int s_zoom = 1;
    float _viewX, _viewY;
    bool _moveTool;                    // MOVE: a drag on the grid moves the view instead of drawing
    float _panX, _panY, _panViewX, _panViewY;
    Rect _mini;                        // the small map
    float _wheelZoom;                  // (a touchpad's fractional notches add up to one step)
    bool _stickZoomHeld;               // (the right stick zooms one step a push)
    // a held D-pad / stick keeps moving the cursor (owner 2026-12-12: "holding dpad or direction should keep moving cursor
    // while drawing"): after a push on the grid, the direction still held (MenuHold) steps it again, first after RepeatDelay,
    // then every RepeatEvery (DrawRepeat)
    bool _repeatArmed;
    double _repeatAt;
    const double RepeatDelay = 0.28, RepeatEvery = 0.05;
    // the layer's ROTATE turn shows on the grid (owner 2026-12-12: "the rotating doesnt seem to rotate in the drawing
    // space", "i wanted the rotate to move the drawing on the grid, not the grid", "the drawing should still be on-grid
    // pixels, not tilted pixels"): the grid, its cursor and its lines stay upright; the drawing shows turned as the reticle
    // bakes it (ReticleRotate about its aim point), on whole cells. A grid cell edits the drawing's cell that shows there
    // (SrcOf: the cell's middle turned back, as ReticleRotate samples it). Last frame's turn:
    bool _turnOn;
    int _turnDeg;
    float _turnCos = 1, _turnSin, _turnCx, _turnCy;  // (_turnCx / Cy: the aim point on the screen, for the shape and mirror guides)
    float _aimX = DrawN / 2f, _aimY = DrawN / 2f;    // the drawing's aim point in cells (ReticleRotate.AimPoint), between strokes
    // (the turned pixels of the last few drawings shown: the drawing, the onion frame, a shape's preview)
    readonly string[] _shownSrc = new string[8], _shownOut = new string[8]; // (a shape's preview and its 3 mirrors too)
    readonly (int, float, float)[] _shownKey = new (int, float, float)[8];
    int _shownNext;

    // the drawing's own UNDO / REDO (owner 2026-12-10: "undo crosses into other layers in the reticle editor and it
    // shouldnt"): one step per stroke (a touch from down to up, a pad run from pen down to pen up), a CLEAR or an undo of
    // either; only this layer's drawing. (The editor's own history still records the drawing as changes, for its UNDO
    // once back on the RETICLE page.)
    // (one history a fire frame: undo stays in the frame being drawn)
    // Kept for each layer while the HUD editor is open (owner 2026-12-11: "if you back out of the reticle editor and go
    // back in, undo and redo history is still saved as long as youre still in the same hud editor session"): DrawHistFor
    sealed class DrawHist
    {
        public readonly List<string>[] Undo = { new(), new(), new(), new() }, Redo = { new(), new(), new(), new() };
        public readonly string[] Now = { "", "", "", "" };
    }
    readonly Dictionary<ReticleLayer, DrawHist> _drawHists = new(ReferenceEqualityComparer.Instance);
    DrawHist _hist = new();
    List<string>[] _undoF => _hist.Undo;
    List<string>[] _redoF => _hist.Redo;
    string[] _nowF => _hist.Now;
    List<string> _drawUndo => _undoF[_drawFrame];
    List<string> _drawRedo => _redoF[_drawFrame];
    string _drawNow { get => _nowF[_drawFrame]; set => _nowF[_drawFrame] = value; }

    // FIRE FRAMES (owner 2026-12-11, "Yes, build both"; Config/HudReticle.cs ReticleLayer.FireFrames): the frame being
    // drawn, 0 = REST (the resting drawing), 1 and 2 on the way in, 3 = FIRED; PLAY loops the game's shot animation on the
    // real reticle; the pad reaches the row by moving down off the grid (_padStrip)
    int _drawFrame;
    bool _playing;
    double _playStart;
    int _padStrip = -1;                // the pad's row under the grid (-1 = on the grid)
    int _padCol;                       // its button on that row
    // the rows under the grid the pad reaches (down off the grid's bottom), in reading order: the D-pad moves along a row
    // and between rows (up off the first: the grid again), A presses
    static readonly string[][] s_stripRows =
    {
        new[] { "pen", "eraser", "move", "clear" },
        new[] { "spx", "scirc", "srect", "stri" },
        new[] { "mx", "my" },
        new[] { "rotl", "rotr" },
        new[] { "fire", "f0", "f1", "f2", "f3" },
        new[] { "undo", "redo", "copy", "play" },
    };
    // (the scope: no FRAMES row, and no COPY / PLAY)
    int StripRowCount => FireEditable ? s_stripRows.Length : s_stripRows.Length - 1;
    string[] StripRow(int r) => !FireEditable && r == s_stripRows.Length - 2 ? new[] { "undo", "redo" } : s_stripRows[r];
    string? StripHit => _padStrip >= 0 && _padStrip < StripRowCount ? StripRow(_padStrip)[Math.Min(_padCol, StripRow(_padStrip).Length - 1)] : null;
    static readonly string[] s_frameNames = { "REST", "1", "2", "FIRED" };

    // the drawing of the frame being drawn (its own: "" when not drawn, even where it holds the frame before)
    string DrawPx
    {
        get => Layer?.FrameOwn(_drawFrame) ?? "";
        set => Layer?.SetFrameOwn(_drawFrame, value);
    }

    // the fire frames can be drawn: a drawing's own (the Imperialist's scope never animates in the game; owner 2026-12-11
    // "lets leave it as is then")
    bool FireEditable => !Sniper && Layer is { IsDrawn: true };

    const int DrawN = ReticleLayer.DrawSize;
    const int DrawRows = 7;            // rows under the grid: tools, brush, mirror, rotate, layers + zoom, frames, undo + copy + play
    static readonly float[] s_white = { 1f, 1f, 1f };

    void OpenDrawPage()
    {
        ReticleLayer? l = Layer;
        if (l == null || !l.IsDrawn) return;
        _drawPage = true;
        _penDown = false;
        _drag = Drag.None;
        _lastCellX = -1;
        _moveTool = false;
        _shapeKind = 0;
        _shapeMaking = _makeDragging = false;
        _shapeHandle = "";
        CentreView(DrawN / 2f, DrawN / 2f);
        _playing = false;
        _padStrip = -1;
        _repeatArmed = false;
        // this layer's history from before (this editor session); a frame changed since (the editor's UNDO, a preset, a
        // COPY) takes that change as one more step, so UNDO still walks back through it
        _hist = DrawHistFor(l);
        for (int f = 0; f < 4; f++)
        {
            string own = l.FrameOwn(f);
            if (own == _nowF[f]) continue;
            _undoF[f].Add(_nowF[f]);
            if (_undoF[f].Count > HistMax) _undoF[f].RemoveAt(0);
            _redoF[f].Clear();
            _nowF[f] = own;
        }
        _drawFrame = 0;
    }

    // a layer's DRAW history: its own; else (the editor's UNDO / REDO puts copies of the layers back) the history of a
    // layer no longer in this reticle whose drawing it has, every frame; else a new one starting at its drawing
    DrawHist DrawHistFor(ReticleLayer l)
    {
        if (_drawHists.TryGetValue(l, out DrawHist? h)) return h;
        ReticleLayer? was = null;
        foreach ((ReticleLayer k, DrawHist v) in _drawHists)
        {
            if (Ret.Layers.Contains(k)) continue;
            bool same = true;
            for (int f = 0; f < 4 && same; f++) same = v.Now[f] == l.FrameOwn(f);
            if (same) { was = k; h = v; break; }
        }
        if (was != null && h != null)
        {
            _drawHists.Remove(was);
            _drawHists[l] = h;
            return h;
        }
        h = new DrawHist();
        for (int f = 0; f < 4; f++) h.Now[f] = l.FrameOwn(f);
        _drawHists[l] = h;
        return h;
    }

    // the frame ROTATE turns: the one being drawn (owner 2026-12-12 "each frame of the animation needs to have independent
    // rotation"; FIRE off: REST, the layer's)
    int RotFrame => Layer is { FireFrames: true } && FireEditable ? _drawFrame : 0;

    // ROTATE (owner 2026-12-11 "a tool to rotate a drawing", 12-12 "i want the rotation to be in the drawing editor" and
    // "make all the rotation one function instead of two different ones"): LEFT / RIGHT turn the frame 5 degrees round the
    // circle (ReticleLayer.Rotation: every frame turned from the drawn pixels; the real reticle shows it, and the grid
    // turns with it, owner 12-12 "the rotating doesnt seem to rotate in the drawing space": DrawDrawPageScaled). One step of the DRAW page's UNDO (a RotMark entry: the turn before) and of the editor's
    const string RotMark = "\u0001ROT:";
    void TurnLayer(int dir)
    {
        ReticleLayer? l = Layer;
        if (l == null || !l.IsDrawn) return;
        DrawHistFlush(true);
        int f = RotFrame;
        _drawUndo.Add(RotMark + l.RotationOwn(f));
        if (_drawUndo.Count > HistMax) _drawUndo.RemoveAt(0);
        _drawRedo.Clear();
        int to = ((l.RotationFor(f) + dir * ReticleLayer.RotationStep) % 360 + 360) % 360;
        l.SetRotationOwn(f, to);
        Touched();
        Toast((l.FireFrames && f > 0 ? s_frameNames[f] + " " : "") + "ROTATION " + to + " DEG");
    }

    void SelectDrawFrame(int frame)
    {
        ReticleLayer? l = Layer;
        if (l == null) return;
        frame = Math.Clamp(frame, 0, 3);
        if (frame > 0 && (!FireEditable || !l.FireFrames))
        {
            Toast(Sniper ? "THE SCOPE HAS NO FIRE ANIMATION" : "TICK FIRE TO DRAW FIRE FRAMES");
            return;
        }
        DrawHistFlush(true);
        _drawFrame = frame;
        _penDown = false;
        _lastCellX = -1;
        _playing = false;
        Toast(frame == 0 ? "RESTING FRAME" : frame == 3 ? "FIRED FRAME" : "FRAME " + frame);
    }

    void ToggleFireFrames()
    {
        ReticleLayer? l = Layer;
        if (l == null || !FireEditable) { Toast("THE SCOPE HAS NO FIRE ANIMATION"); return; }
        DrawHistFlush(true);
        l.FireFrames = !l.FireFrames;
        if (!l.FireFrames) { _drawFrame = 0; _playing = false; }
        Touched();
        Toast(l.FireFrames ? "FIRE FRAMES ON: DRAW 1, 2 AND FIRED" : "FIRE FRAMES OFF (KEPT)");
    }

    // COPY: the frame before (as it shows, held frames too) into this one, to change from there; one undo step
    void CopyPrevFrame()
    {
        ReticleLayer? l = Layer;
        if (l == null || _drawFrame == 0) { Toast("PICK FRAME 1, 2 OR FIRED TO COPY INTO"); return; }
        DrawHistFlush(true);
        string prev = l.PixelsFor(_drawFrame - 1);
        if (!l.FireFrames) prev = l.FrameOwn(_drawFrame - 1);
        DrawPx = prev;
        DrawHistFlush(true);
        // (and its turn, so the copy shows as the frame before does: a second undo step when it differs)
        int prevTurn = l.RotationFor(_drawFrame - 1);
        if (l.FireFrames && l.RotationFor(_drawFrame) != prevTurn)
        {
            _drawUndo.Add(RotMark + l.RotationOwn(_drawFrame));
            if (_drawUndo.Count > HistMax) _drawUndo.RemoveAt(0);
            _drawRedo.Clear();
            l.SetRotationOwn(_drawFrame, prevTurn);
        }
        Touched();
        Toast("COPIED " + s_frameNames[_drawFrame - 1]);
    }

    void TogglePlay()
    {
        ReticleLayer? l = Layer;
        if (l == null || !l.FireFrames || !FireEditable) { Toast("TICK FIRE TO PLAY THE SHOT"); return; }
        _playing = !_playing;
        _playStart = _clock.Elapsed.TotalSeconds;
        Toast(_playing ? "PLAYING THE SHOT ON THE RETICLE" : "STOPPED");
    }

    // the game's shot on the reticle (PlayerHud.HudOnFiredShot / UpdateReticle, HudObjectInstance.ProcessAnimation): frames
    // 0 -> 3 over 4/30 s, held (the game holds 2 s after the last shot; PLAY holds 0.5 s), 3 -> 0 over 4/30 s, then rests
    int PlayFrame()
    {
        const double In = 4 / 30.0, Hold = 0.5, Out = 4 / 30.0, Rest = 0.7;
        double t = (_clock.Elapsed.TotalSeconds - _playStart) % (In + Hold + Out + Rest);
        if (t < In) return (int)Math.Round(3 * t / In);
        if (t < In + Hold) return 3;
        if (t < In + Hold + Out) return 3 - (int)Math.Round(3 * (t - In - Hold) / Out);
        return 0;
    }

    // the frame the real reticle shows while the DRAW page is up (ReticleArt.EditorFrame)
    int DrawShownFrame => Layer is { FireFrames: true } && FireEditable ? (_playing ? PlayFrame() : _drawFrame) : 0;

    // a finished stroke (or CLEAR) becomes one step; force: an UNDO / REDO mid-stroke takes the stroke so far as one
    void DrawHistFlush(bool force)
    {
        ReticleLayer? l = Layer;
        if (l == null || !l.IsDrawn) return;
        string now = DrawPx;
        if (now == _drawNow) return;
        if (!force && (_penDown || (_drag == Drag.Size && _slider == "canvas"))) return;
        _drawUndo.Add(_drawNow);
        if (_drawUndo.Count > HistMax) _drawUndo.RemoveAt(0);
        _drawRedo.Clear();
        _drawNow = now;
    }

    bool CanDrawUndo => _drawUndo.Count > 0 || DrawPx != _drawNow;
    bool CanDrawRedo => _drawRedo.Count > 0;

    void DrawUndo(bool redo)
    {
        ReticleLayer? l = Layer;
        if (l == null || !l.IsDrawn) return;
        DrawHistFlush(true);
        List<string> from = redo ? _drawRedo : _drawUndo, to = redo ? _drawUndo : _drawRedo;
        if (from.Count == 0)
        {
            Toast(redo ? "NOTHING TO REDO" : "NOTHING TO UNDO IN THIS DRAWING");
            return;
        }
        if (from[^1].StartsWith(RotMark, StringComparison.Ordinal))
        {
            // a turn (ROTATE): the layer's turn swapped back, the pixels as they are
            // (this frame's own turn: -1 = none again)
            to.Add(RotMark + l.RotationOwn(RotFrame));
            l.SetRotationOwn(RotFrame, int.Parse(from[^1].AsSpan(RotMark.Length), System.Globalization.CultureInfo.InvariantCulture));
        }
        else
        {
            to.Add(_drawNow);
            _drawNow = from[^1];
            DrawPx = _drawNow;
        }
        from.RemoveAt(from.Count - 1);
        _penDown = false;
        _lastCellX = -1;
        _drag = Drag.None;
        Touched();
        Toast(redo ? "REDONE" : "UNDONE");
    }

    void CloseDrawPage()
    {
        DrawHistFlush(true);
        _drawPage = false;
        _penDown = false;
        _drag = Drag.None;
        _playing = false;
        _padStrip = -1;
        _drawFrame = 0;
    }

    // ---- changes ----

    // sets one cell and its mirrors (no pack)
    void SetCell(bool[] on, int x, int y, bool value)
    {
        if (x < 0 || y < 0 || x >= DrawN || y >= DrawN) return;
        on[y * DrawN + x] = value;
        if (s_mirrorX) on[y * DrawN + (DrawN - 1 - x)] = value;
        if (s_mirrorY) on[(DrawN - 1 - y) * DrawN + x] = value;
        if (s_mirrorX && s_mirrorY) on[(DrawN - 1 - y) * DrawN + (DrawN - 1 - x)] = value;
    }

    // a stroke from the last cell to (x, y) (every cell between, so a fast drag leaves no gaps)
    void Stroke(int x, int y)
    {
        ReticleLayer? l = Layer;
        if (l == null || !l.IsDrawn) return;
        _playing = false;
        bool[] on = ReticleLayer.Unpack(DrawPx) ?? new bool[DrawN * DrawN];
        bool value = !_eraser;
        // (a SHAPE picked: the shape stamped at every cell along the way, HudEditor.Shapes.cs)
        void Put(int px, int py) { if (ShapeOn) StampAt(on, px, py, value); else SetCell(on, px, py, value); }
        if (ShapeOn) { _shapeX = x; _shapeY = y; }
        if (_lastCellX < 0)
        {
            Put(x, y);
        }
        else
        {
            int x0 = _lastCellX, y0 = _lastCellY, dx = Math.Abs(x - x0), dy = -Math.Abs(y - y0);
            int sx = x0 < x ? 1 : -1, sy = y0 < y ? 1 : -1, err = dx + dy;
            for (int guard = 0; guard < 4 * DrawN; guard++)
            {
                Put(x0, y0);
                if (x0 == x && y0 == y) break;
                int e2 = 2 * err;
                if (e2 >= dy) { err += dy; x0 += sx; }
                if (e2 <= dx) { err += dx; y0 += sy; }
            }
        }
        _lastCellX = x;
        _lastCellY = y;
        DrawPx = ReticleLayer.Pack(on);
    }

    void ClearDrawing()
    {
        ReticleLayer? l = Layer;
        if (l == null || !l.IsDrawn) return;
        if (_clock.Elapsed.TotalSeconds >= _clearArmedUntil)
        {
            _clearArmedUntil = _clock.Elapsed.TotalSeconds + 2.5;
            Toast(_padCursor ? "PRESS Y AGAIN TO CLEAR" : "TAP CLEAR AGAIN TO CLEAR");
            return;
        }
        _clearArmedUntil = 0;
        DrawPx = "";
        Toast(_drawFrame == 0 ? "CLEARED" : "CLEARED " + s_frameNames[_drawFrame] + (_drawFrame == 3 ? " FRAME" : ""));
    }

    bool ClearArmed => _clock.Elapsed.TotalSeconds < _clearArmedUntil;

    void SetEraser(bool on)
    {
        _eraser = on;
        Toast(on ? "ERASER" : "PEN");
    }

    void ToggleMirror(bool x)
    {
        if (x) s_mirrorX = !s_mirrorX;
        else s_mirrorY = !s_mirrorY;
        Toast((x ? "MIRROR LEFT-RIGHT " : "MIRROR UP-DOWN ") + ((x ? s_mirrorX : s_mirrorY) ? "ON" : "OFF"));
    }

    // ---- input ----

    void DrawPress(MenuKeys keys)
    {
        if ((keys & MenuKeys.B) != 0)
        {
            if (ShapeOn) { _padStrip = -1; PickShape(0); return; } // (a shape picked: B puts the one-pixel pen back first)
            CloseDrawPage();
            return;
        }
        if ((keys & MenuKeys.Start) != 0) { Save(); return; }
        if ((keys & (MenuKeys.A | MenuKeys.X | MenuKeys.Y | MenuKeys.L | MenuKeys.R | MenuKeys.Up | MenuKeys.Down | MenuKeys.Left | MenuKeys.Right)) != 0)
        {
            _padCursor = true;
        }
        // on the FRAMES row: the D-pad moves along it (up: back to the grid), A presses
        if (StripHit is string hit && (keys & MenuKeys.A) != 0)
        {
            DrawClick(hit);
            keys &= ~MenuKeys.A;
        }
        // A: the pen (or the shape) down while A is held (ShapeFrame lifts it once A is let go): a press and let go = one
        // pixel / one stamp
        if ((keys & MenuKeys.A) != 0)
        {
            (int sx, int sy) = CurSrc(); // (the drawing's cell under the cursor: turned, maybe past the sheet)
            if (ShapeOn) { _shapeMaking = false; _shapeX = sx; _shapeY = sy; }
            _penDown = true;
            _lastCellX = -1;
            if (OnSheet(sx, sy)) Stroke(sx, sy);
        }
        if ((keys & MenuKeys.X) != 0) { _moveTool = false; SetEraser(!_eraser); }
        if ((keys & MenuKeys.Y) != 0) ClearDrawing();
        // L / R: the mirrors; a shape picked: a tap smaller / bigger, held with the D-pad its width / height (ShapeSizeKey;
        // the MIRROR boxes are on the pad's rows under the grid)
        if ((keys & MenuKeys.L) != 0) { if (ShapeOn) ShapeSizeKey(-1); else ToggleMirror(true); }
        if ((keys & MenuKeys.R) != 0) { if (ShapeOn) ShapeSizeKey(1); else ToggleMirror(false); }
        if ((keys & MenuKeys.Select) != 0) s_showOthers = !s_showOthers;
        if ((keys & MenuKeys.L2) != 0) DrawUndo(false);
        if ((keys & MenuKeys.R2) != 0) DrawUndo(true);
        int dx = ((keys & MenuKeys.Right) != 0 ? 1 : 0) - ((keys & MenuKeys.Left) != 0 ? 1 : 0);
        int dy = ((keys & MenuKeys.Up) != 0 ? 1 : 0) - ((keys & MenuKeys.Down) != 0 ? 1 : 0);
        if (dx != 0 || dy != 0) DrawNavigate(dx, dy);
    }

    // dy +1 = up; `repeat`: a step of a held direction (DrawRepeat), which stays on the grid
    void DrawNavigate(int dx, int dy, bool repeat = false)
    {
        _padCursor = true;
        // L or R held with a shape picked: left / right its width, up / down its height (held: repeats), as they show on the
        // screen (owner 12-12 "according to the screen orientation not the shape orientation"): the drawing turned nearer a
        // quarter turn than not, the shape's width shows up and down, so the D-pad's axes swap
        if (_sizeHold != 0 && ShapeOn && _padStrip < 0)
        {
            _sizeUsed = true;
            if (ShapeSideways)
            {
                ShapeResize(dy, dx);
                Toast(s_shapeH + " x " + s_shapeW); // (as it shows: width x height on the screen)
            }
            else ShapeResize(dx, dy);
            if (!repeat)
            {
                _repeatArmed = true;
                _repeatAt = _clock.Elapsed.TotalSeconds + RepeatDelay;
            }
            return;
        }
        if (_padStrip >= 0)
        {
            if (repeat) return;
            if (dy > 0 && _padStrip == 0) { _padStrip = -1; return; }
            if (dy != 0) _padStrip = Math.Clamp(_padStrip - dy, 0, StripRowCount - 1);
            int len = StripRow(_padStrip).Length;
            _padCol = Math.Clamp(Math.Min(_padCol, len - 1) + dx, 0, len - 1);
            return;
        }
        // down off the grid's bottom edge (pen up): the rows under it, from the first
        if (dy < 0 && _curY == DrawN - 1 && !_penDown)
        {
            if (repeat) return; // (a held direction stops at the edge; a fresh push goes on to the rows)
            _padStrip = 0;
            _padCol = 0;
            return;
        }
        if (!repeat)
        {
            _repeatArmed = true;
            _repeatAt = _clock.Elapsed.TotalSeconds + RepeatDelay;
        }
        _curX = Math.Clamp(_curX + dx, 0, DrawN - 1);
        _curY = Math.Clamp(_curY - dy, 0, DrawN - 1);
        FollowCursor();
        (int px, int py) = CurSrc();
        if (ShapeOn) { _shapeMaking = false; if (!_penDown) { _shapeX = px; _shapeY = py; } }
        if (_penDown && OnSheet(px, py)) Stroke(px, py);
    }

    // every frame: the direction still held after a push steps the cursor on (the pen draws along if A is held). Let go,
    // or off the grid: stops
    void DrawRepeat()
    {
        if (!_repeatArmed) return;
        int hx = MenuHold.DirX, hy = MenuHold.DirY;
        if ((hx == 0 && hy == 0) || _padStrip >= 0)
        {
            _repeatArmed = false;
            return;
        }
        double now = _clock.Elapsed.TotalSeconds;
        for (int n = 0; n < 4 && now >= _repeatAt; n++) // (a slow frame: a few steps, not a jump)
        {
            _repeatAt += RepeatEvery;
            DrawNavigate(hx, hy, repeat: true);
        }
        if (now >= _repeatAt) _repeatAt = now + RepeatEvery;
    }

    // ---- zoom ----

    float ViewCells => DrawN / (float)s_zoom;

    void ClampView()
    {
        _viewX = Math.Clamp(_viewX, 0, DrawN - ViewCells);
        _viewY = Math.Clamp(_viewY, 0, DrawN - ViewCells);
    }

    void CentreView(float cx, float cy)
    {
        _viewX = cx - ViewCells / 2;
        _viewY = cy - ViewCells / 2;
        ClampView();
    }

    // the pad's cursor kept in the view (a cell's margin where there's room)
    void FollowCursor()
    {
        if (s_zoom == 1) return;
        float v = ViewCells, m = 1;
        if (_curX < _viewX + m) _viewX = _curX - m;
        if (_curX + 1 > _viewX + v - m) _viewX = _curX + 1 - v + m;
        if (_curY < _viewY + m) _viewY = _curY - m;
        if (_curY + 1 > _viewY + v - m) _viewY = _curY + 1 - v + m;
        ClampView();
    }

    // one step in (+1) or out (-1), kept on the pad's cursor, else on the view's middle
    void StepZoom(int dir)
    {
        int at = Array.IndexOf(s_zooms, s_zoom), to = Math.Clamp(at + dir, 0, s_zooms.Length - 1);
        if (to == at) return;
        float ax = _padCursor ? _curX + 0.5f : _viewX + ViewCells / 2, ay = _padCursor ? _curY + 0.5f : _viewY + ViewCells / 2;
        s_zoom = s_zooms[to];
        CentreView(ax, ay);
        if (s_zoom == 1) _moveTool = false;
        Toast("ZOOM " + s_zoom + "X");
    }

    void DrawWheel(float notches)
    {
        _wheelZoom += notches;
        while (_wheelZoom >= 1) { _wheelZoom -= 1; StepZoom(1); }
        while (_wheelZoom <= -1) { _wheelZoom += 1; StepZoom(-1); }
    }

    // the right stick (up = in): a step a push (from Draw, the stick is sent while it's pushed)
    void DrawStick()
    {
        bool pushed = _clock.Elapsed.TotalSeconds - _stickAt < 0.25 && MathF.Abs(_stick) > 0.6f;
        if (pushed && !_stickZoomHeld) StepZoom(_stick < 0 ? 1 : -1);
        _stickZoomHeld = pushed;
    }

    // the small map: the view centred on the cell under (x, y)
    void MiniMove(float x, float y)
    {
        if (_mini.W <= 0) return;
        CentreView((x - _mini.X0) / _mini.W * DrawN, (y - _mini.Y0) / _mini.H * DrawN);
    }

    // a screen position on the grid: the drawing's cell that shows under it (turned: maybe past the sheet), else null
    (int, int)? CellAt(float x, float y)
    {
        if (_cell <= 0 || !_canvas.Contains(x, y)) return null;
        (int gx, int gy) = GridCell(x, y);
        return SrcOf(gx, gy);
    }

    // the grid cell under a screen position, kept to the cells in the view
    (int, int) GridCell(float x, float y)
    {
        bool t = _turnOn;
        _turnOn = false;
        try { return (ViewCell(x, _canvas.X0, _viewX), ViewCell(y, _canvas.Y0, _viewY)); }
        finally { _turnOn = t; }
    }

    // a position on the drawing's own (unturned) sheet, Unturn: its cell (a shape's make drag and handles)
    (int, int) CellOf(float ux, float uy) => (ViewCell(ux, _canvas.X0, _viewX), ViewCell(uy, _canvas.Y0, _viewY));

    // a grid cell: the drawing's cell that shows there (turned: the grid cell's middle turned back about the aim point, the
    // point ReticleRotate samples; maybe past the sheet)
    // ... preferring, of it and its 8 neighbours, the nearest whose middle turns onto this grid cell (where a lone pixel
    // shows: ReticleRotate keeps one there), so a tap lights the cell tapped
    (int, int) SrcOf(int gx, int gy)
    {
        if (!_turnOn) return (gx, gy);
        float dx = gx + 0.5f - _aimX, dy = gy + 0.5f - _aimY;
        float ux = _aimX + _turnCos * dx + _turnSin * dy, uy = _aimY - _turnSin * dx + _turnCos * dy;
        int bx = (int)MathF.Floor(ux), by = (int)MathF.Floor(uy);
        (int, int) best = (bx, by);
        float bestD = float.MaxValue;
        for (int j = -1; j <= 1; j++)
        {
            for (int i = -1; i <= 1; i++)
            {
                if (GridOf(bx + i, by + j) != (gx, gy)) continue;
                float ex = bx + i + 0.5f - ux, ey = by + j + 0.5f - uy, d = ex * ex + ey * ey;
                if (d < bestD) { bestD = d; best = (bx + i, by + j); }
            }
        }
        return best;
    }

    // a drawing's cell: the grid cell it shows at (turned; maybe past the grid)
    (int, int) GridOf(int sx, int sy)
    {
        if (!_turnOn) return (sx, sy);
        float dx = sx + 0.5f - _aimX, dy = sy + 0.5f - _aimY;
        return ((int)MathF.Floor(_aimX + _turnCos * dx - _turnSin * dy), (int)MathF.Floor(_aimY + _turnSin * dx + _turnCos * dy));
    }

    static bool OnSheet(int x, int y) => x >= 0 && y >= 0 && x < DrawN && y < DrawN;

    // the pad's cursor: the drawing's cell it edits
    (int, int) CurSrc() => SrcOf(_curX, _curY);

    // packed pixels as the grid shows them: turned by ROTATE as the reticle bakes them (ReticleRotate.Turn about the aim
    // point), on whole cells; kept for the last few (one turn is ~1.5 ms)
    string Shown(string px) => _turnOn ? ShownAt(px, _turnDeg, _aimX, _aimY) : px;

    // ... at a turn about an aim point of its own (the onion frame, at that frame's turn)
    string ShownAt(string px, int deg, float aimX, float aimY)
    {
        if (deg % 360 == 0 || px.Length == 0) return px;
        var key = (deg, aimX, aimY);
        for (int i = 0; i < _shownSrc.Length; i++) if (_shownKey[i] == key && _shownSrc[i] == px) return _shownOut[i];
        if (ReticleLayer.Unpack(px) is not bool[] on) return px;
        string o = ReticleLayer.Pack(ReticleRotate.Turn(on, deg, aimX, aimY));
        _shownSrc[_shownNext] = px;
        _shownOut[_shownNext] = o;
        _shownKey[_shownNext] = key;
        _shownNext = (_shownNext + 1) % _shownSrc.Length;
        return o;
    }

    // a screen position turned back onto the drawing's own sheet about the aim point (unturned: as it is)
    (float, float) Unturn(float x, float y)
    {
        if (!_turnOn) return (x, y);
        float dx = x - _turnCx, dy = y - _turnCy;
        return (_turnCx + _turnCos * dx + _turnSin * dy, _turnCy - _turnSin * dx + _turnCos * dy);
    }

    // a screen position on the drawing's own sheet turned as the drawing shows (the shape and mirror guides)
    (float, float) Turn(float x, float y)
    {
        if (!_turnOn) return (x, y);
        float dx = x - _turnCx, dy = y - _turnCy;
        return (_turnCx + _turnCos * dx - _turnSin * dy, _turnCy + _turnSin * dx + _turnCos * dy);
    }

    // the vertices added since `from` turned as the drawing is (the shape's box and the mirror lines)
    void TurnVertices(int from)
    {
        if (!_turnOn) return;
        List<UiVertex> v = _list.Vertices;
        for (int i = from; i < v.Count; i++)
        {
            UiVertex p = v[i];
            (p.X, p.Y) = Turn(p.X, p.Y);
            v[i] = p;
        }
    }

    // the cell under a screen position, kept to the cells in the view (off the grid: the nearest one in view, so a stroke to
    // the border reaches it; turned, a point on the drawing's own sheet: any cell of it)
    int ViewCell(float p, float origin, float view)
    {
        int lo = Math.Max(0, (int)MathF.Ceiling(view - 0.001f)), hi = Math.Min(DrawN - 1, (int)MathF.Floor(view + ViewCells - 0.001f));
        if (_turnOn) (lo, hi) = (0, DrawN - 1);
        return Math.Clamp((int)MathF.Floor(view + (p - origin) / _cell), lo, hi);
    }

    void DrawDown(float x, float y)
    {
        _padStrip = -1;
        _downX = x;
        _downY = y;
        _drag = Drag.None;
        if (_mini.W > 0 && _mini.Contains(x, y))
        {
            _drag = Drag.Size;
            _slider = "mini";
            MiniMove(x, y);
            return;
        }
        bool onGrid = _cell > 0 && _canvas.Contains(x, y);
        if (_moveTool && s_zoom > 1 && onGrid)
        {
            _drag = Drag.Size;
            _slider = "pan";
            _panX = x;
            _panY = y;
            _panViewX = _viewX;
            _panViewY = _viewY;
            return;
        }
        (float tx, float ty) = Unturn(x, y); // (a shape is made on the drawing's own sheet: its turn undone)
        _tapCell = onGrid ? CellAt(x, y) : null; // (a handle let go without a move stamps here: ShapeHandleUp)
        _handleTravel = 0;
        if (onGrid && ShapeDown(tx, ty)) return; // (a shape's make drag or handle: HudEditor.Shapes.cs)
        if (onGrid)
        {
            // (turned: a grid cell no cell of the drawing turns onto draws nothing)
            (int cx, int cy) = CellAt(x, y)!.Value;
            if (!OnSheet(cx, cy)) return;
            _padCursor = false;
            _penDown = false;
            _drag = Drag.Size; // (held: one undo step per stroke, HudEditor.History.cs)
            _slider = "canvas";
            _lastCellX = -1;
            Stroke(cx, cy);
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

    void DrawMoveDrag(float x, float y)
    {
        if (_drag != Drag.Size || _cell <= 0) return;
        if (_slider == "mini") { MiniMove(x, y); return; }
        if (_slider == "pan")
        {
            _viewX = _panViewX - (x - _panX) / _cell;
            _viewY = _panViewY - (y - _panY) / _cell;
            ClampView();
            return;
        }
        if (_slider is "smake" or "shandle")
        {
            _handleTravel = MathF.Max(_handleTravel, MathF.Sqrt((x - _downX) * (x - _downX) + (y - _downY) * (y - _downY)));
            (float ux, float uy) = Unturn(x, y); // (on the drawing's own sheet)
            ShapeDrag(ux, uy);
            return;
        }
        if (_slider != "canvas") return;
        (int gx, int gy) = GridCell(x, y);
        (int cx, int cy) = SrcOf(gx, gy);
        if (!OnSheet(cx, cy) || (cx == _lastCellX && cy == _lastCellY)) return;
        Stroke(cx, cy);
    }

    void DrawClick(string name)
    {
        if (ShapeClick(name)) return;
        switch (name)
        {
            case "dback":
            case "ddone": CloseDrawPage(); return;
            case "pen": _moveTool = false; SetEraser(false); return;
            case "eraser": _moveTool = false; SetEraser(true); return;
            case "move":
                if (s_zoom == 1) { Toast("ZOOM IN TO MOVE THE VIEW"); return; }
                _moveTool = !_moveTool;
                Toast(_moveTool ? "MOVE: DRAG TO MOVE THE VIEW" : (_eraser ? "ERASER" : "PEN"));
                return;
            case "zin": StepZoom(1); return;
            case "zout": StepZoom(-1); return;
            case "clear": ClearDrawing(); return;
            case "mx": ToggleMirror(true); return;
            case "my": ToggleMirror(false); return;
            case "others": s_showOthers = !s_showOthers; return;
            case "undo": DrawUndo(false); return;
            case "redo": DrawUndo(true); return;
            case "fire": ToggleFireFrames(); return;
            case "f0": SelectDrawFrame(0); return;
            case "f1": SelectDrawFrame(1); return;
            case "f2": SelectDrawFrame(2); return;
            case "f3": SelectDrawFrame(3); return;
            case "copy": CopyPrevFrame(); return;
            case "rotl": TurnLayer(-1); return;
            case "rotr": TurnLayer(1); return;
            case "play": TogglePlay(); return;
            case "cancel": Exit(); return;
            case "save": Save(); return;
        }
    }

    // ---- dev test (DevPick "drawtouch" / "pickertouch") ----

    string? _devTouch;
    int _devTouchFrames;

    // after the page has been laid out a few frames: touches as a finger would make them, then what came of it
    void DevTouchStep()
    {
        if (_devTouch == null || ++_devTouchFrames < 30) return;
        string what = _devTouch;
        _devTouch = null;
        if (DevReticleTouch(what)) return; // (ROTATION / LIBRARY: HudEditor.Reticle.cs)
        if (DevShapeTouch(what)) return;   // (SHAPES + held pen: HudEditor.Shapes.cs)
        if (what == "drawtouch" && _drawPage && _cell > 0)
        {
            float Cx(int c) => _canvas.X0 + (c + 0.5f - _viewX) * _cell;
            float Cy(int c) => _canvas.Y0 + (c + 0.5f - _viewY) * _cell;
            Touch(Cx(2), Cy(3), 0);
            Touch(Cx(7), Cy(3), 1);   // (a fast move: the cells between filled too)
            Touch(Cx(7), Cy(9), 1);
            Touch(Cx(7), Cy(9), 2);
            bool[] on = ReticleLayer.Unpack(Layer?.Pixels) ?? new bool[DrawN * DrawN];
            int count = 0;
            foreach (bool b in on) if (b) count++;
            bool corners = on[3 * DrawN + 2] && on[3 * DrawN + (DrawN - 3)] && on[(DrawN - 4) * DrawN + 2] && on[(DrawN - 4) * DrawN + (DrawN - 3)];
            // 6 cells across + 6 down sharing one = 12 a corner, 4 corners
            Log.Info("MPHHud", $"dev drawtouch: {count} cells drawn (want 48), mirrored to all four corners {corners} -> "
                + (count == 48 && corners ? "PASS" : "FAIL"));
            // UNDO stays in the drawing: twice takes the stroke off and then has nothing left (the reticle's other layer,
            // set up before the page opened, stays); REDO puts the stroke back
            string drawn = Layer?.Pixels ?? "";
            Press(MenuKeys.L2);
            bool undone = string.IsNullOrEmpty(Layer?.Pixels);
            Press(MenuKeys.L2);
            HudReticle ret = Ret;
            bool kept = string.IsNullOrEmpty(Layer?.Pixels) && ret.Layers.Count == 2 && ret.Layers[0].Kind == "dot" && ret.Layers[0].Color == "FF3B3B";
            Press(MenuKeys.R2);
            bool redone = (Layer?.Pixels ?? "") == drawn;
            Log.Info("MPHHud", $"dev drawtouch undo: stroke undone {undone}, second undo left the other layer {kept}, redo {redone} -> "
                + (undone && kept && redone ? "PASS" : "FAIL"));
        }
        else if (what == "zoomtouch" && _drawPage && _cell > 0)
        {
            float Cx(int c) => _canvas.X0 + (c + 0.5f - _viewX) * _cell;
            float Cy(int c) => _canvas.Y0 + (c + 0.5f - _viewY) * _cell;
            // the same stroke as drawtouch at 2X (view at 0, 0): the same 48 cells
            Touch(Cx(2), Cy(3), 0);
            Touch(Cx(7), Cy(3), 1);
            Touch(Cx(7), Cy(9), 1);
            Touch(Cx(7), Cy(9), 2);
            bool[] on = ReticleLayer.Unpack(Layer?.Pixels) ?? new bool[DrawN * DrawN];
            int count = 0;
            foreach (bool b in on) if (b) count++;
            // MOVE: drag the grid 6 cells left and 4 up -> the view at 6, 4
            Touch(_rHits["move"].X0 + 2, _rHits["move"].Y0 + 2, 0);
            Touch(_rHits["move"].X0 + 2, _rHits["move"].Y0 + 2, 2);
            float sx = _canvas.X0 + 10 * _cell, sy = _canvas.Y0 + 10 * _cell;
            Touch(sx, sy, 0);
            Touch(sx - 6 * _cell, sy - 4 * _cell, 1);
            Touch(sx - 6 * _cell, sy - 4 * _cell, 2);
            bool moved = MathF.Abs(_viewX - 6) < 0.01f && MathF.Abs(_viewY - 4) < 0.01f;
            // PEN, then a dot at the grid's top left on the screen: cell 6, 4 (mirrored: 25, 4 / 6, 27 / 25, 27)
            Touch(_rHits["pen"].X0 + 2, _rHits["pen"].Y0 + 2, 0);
            Touch(_rHits["pen"].X0 + 2, _rHits["pen"].Y0 + 2, 2);
            Touch(_canvas.X0 + 0.5f * _cell, _canvas.Y0 + 0.5f * _cell, 0);
            Touch(_canvas.X0 + 0.5f * _cell, _canvas.Y0 + 0.5f * _cell, 2);
            on = ReticleLayer.Unpack(Layer?.Pixels) ?? new bool[DrawN * DrawN];
            bool dot = on[4 * DrawN + 6] && on[4 * DrawN + 25] && on[27 * DrawN + 6] && on[27 * DrawN + 25];
            ScrollWheel(-1);
            bool zoomedOut = s_zoom == 1 && _viewX == 0 && _viewY == 0;
            Log.Info("MPHHud", $"dev zoomtouch: 2X stroke {count} cells (want 48), MOVE view {_panViewX:0.#}->6,4 {moved}, dot at 6,4 + mirrors {dot}, "
                + $"wheel out to 1X {zoomedOut} -> " + (count == 48 && moved && dot && zoomedOut ? "PASS" : "FAIL"));
        }
        else if (what == "drawtoolstouch" && _drawPage && _cell > 0 && Layer is { IsDrawn: true } tl)
        {
            void Tap(string hit) { Touch(_rHits[hit].X0 + 2, _rHits[hit].Y0 + 2, 0); Touch(_rHits[hit].X0 + 2, _rHits[hit].Y0 + 2, 2); }
            float Cx(int c) => _canvas.X0 + (c + 0.5f - _viewX) * _cell;
            float Cy(int c) => _canvas.Y0 + (c + 0.5f - _viewY) * _cell;
            bool On(string px, int x, int y) => ReticleLayer.Unpack(px) is bool[] b && b[y * DrawN + x];
            // ROTATE: a stroke of one pixel at (3, 1) (no mirrors); RIGHT turns the layer 5 (the pixels as drawn), LEFT back;
            // 72 RIGHTs = round the circle; RIGHT then the DRAW page's UNDO takes the turn off, REDO puts it back
            Touch(Cx(3), Cy(1), 0);
            Touch(Cx(3), Cy(1), 2);
            string start = tl.Pixels;
            Tap("rotr");
            bool right = tl.Rotation == 5 && tl.Pixels == start;
            Tap("rotl");
            bool left = tl.Rotation == 0 && tl.Pixels == start;
            for (int i = 0; i < 72; i++) Tap("rotr");
            bool four = tl.Rotation == 0 && tl.Pixels == start;
            Tap("rotr");
            Press(MenuKeys.L2);
            bool undoTurn = tl.Rotation == 0 && tl.Pixels == start;
            Press(MenuKeys.R2);
            string turned = tl.Pixels;
            bool redoTurn = tl.Rotation == 5;
            undoTurn &= redoTurn;
            // the stroke is still one UNDO step under the turns
            for (int i = 0; i < 76; i++) Press(MenuKeys.L2); // (75 turns, then the stroke)
            bool strokeUnder = !On(tl.Pixels, 3, 1) && tl.Rotation == 0;
            for (int i = 0; i < 76; i++) Press(MenuKeys.R2);
            left &= strokeUnder && tl.Pixels == start && tl.Rotation == 5;
            // back out to the RETICLE page and in again: UNDO still takes the turn off, then the stroke
            Tap("dback");
            bool outOk = !_drawPage && _reticlePage;
            ReticleClick("draw");
            bool inOk = _drawPage && tl.Pixels == turned && tl.Rotation == 5;
            Press(MenuKeys.L2);
            bool keptTurn = tl.Rotation == 0 && tl.Pixels == start;
            Press(MenuKeys.L2);
            bool keptStroke = tl.Rotation == 355 && tl.Pixels == start; // (the turn before: the last of the lap)
            Press(MenuKeys.R2);
            Press(MenuKeys.R2);
            bool redoKept = tl.Pixels == turned && tl.Rotation == 5;
            // the editor's UNDO puts copies of the layers back: the copy keeps the history
            CloseDrawPage();
            ReticleLayer copyBack = tl.Copy();
            Ret.Layers[_layer] = copyBack;
            OpenDrawPage();
            Press(MenuKeys.L2);
            bool adopted = copyBack.Pixels == start;
            Press(MenuKeys.R2);
            CloseDrawPage();
            // COPY: Samus's reticle (fits the grid): four frames, FIRE on, every art pixel; Kanden's: cut; a cross; a drawing
            var r = new HudReticle();
            r.Layers.Add(new ReticleLayer { Kind = "hunter:Samus", Size = 1.25f, Color = "" });
            SetReticle(r);
            _layer = 0;
            _row = RowLayer;
            ReticleClick("lcopy");
            ReticleLayer? sc = Ret.Layers.Count == 2 ? Ret.Layers[1] : null;
            MphRead.Hud.HudObject? sart = ReticleArt.HunterArt((int)MphRead.Hunter.Samus);
            int artPx = 0;
            if (sart != null) for (int i = 0; i < sart.Width * sart.Height && i < sart.CharacterData.Count; i++) if (sart.CharacterData[i] != 0) artPx++;
            int copyPx = ReticleLayer.Unpack(sc?.Pixels)?.Count(b => b) ?? -1;
            bool samus = sc != null && sc.IsDrawn && sc.FireFrames && _layer == 1 && !_drawPage && sc.Size == 1.25f && sc.Color.Length == 6
                && sc.FrameOwn(3).Length > 0 && sc.FrameOwn(3) != sc.Pixels && copyPx == artPx;
            ReticleArt.ToDrawing(new ReticleLayer { Kind = "hunter:Samus" }, 0, out bool samusCut);
            var copyWatch = System.Diagnostics.Stopwatch.StartNew();
            ReticleLayer kc = ReticleArt.ToDrawing(new ReticleLayer { Kind = "hunter:Kanden" }, 0, out bool kandenCut);
            double copyMs = copyWatch.Elapsed.TotalMilliseconds;
            copyWatch.Restart();
            for (int i = 0; i < 50; i++) ReticleRotate.Turn(start, 5 + 5 * (i % 70));
            double turnMs = copyWatch.Elapsed.TotalMilliseconds / 50;
            ReticleLayer cross = ReticleArt.ToDrawing(new ReticleLayer { Kind = "cross", Size = 1, Thickness = 1, Gap = 2, Color = "00FF00", Outline = true }, 0, out _);
            bool crossOk = cross.IsDrawn && !cross.FireFrames && cross.Pixels.Length > 0 && cross.Color == "00FF00" && cross.Outline
                && On(cross.Pixels, 13, 16) && On(cross.Pixels, 19, 16) && On(cross.Pixels, 16, 13) && On(cross.Pixels, 16, 19)
                && !On(cross.Pixels, 16, 16) && !On(cross.Pixels, 18, 16) && !On(cross.Pixels, 14, 16);
            var fireSrc = new ReticleLayer { Kind = ReticleLayer.DrawnKind, Pixels = start, FireFrames = true };
            fireSrc.SetFrameOwn(3, turned);
            ReticleLayer fc = ReticleArt.ToDrawing(fireSrc, 0, out _);
            bool drawCopy = fc.Same(fireSrc) && !ReferenceEquals(fc.FirePixels, fireSrc.FirePixels);
            // four layers: COPY refused
            while (Ret.Layers.Count < HudReticle.MaxLayers) Ret.Layers.Add(new ReticleLayer { Kind = "dot" });
            CloseDrawPage();
            int before = Ret.Layers.Count;
            ReticleClick("lcopy");
            bool full = Ret.Layers.Count == before;
            Log.Info("MPHHud", $"dev drawtoolstouch: rotate right {right}, left {left}, four turns {four}, undo turn {undoTurn}, out {outOk}, in {inOk}, "
                + $"undo kept after reopening {keptTurn}/{keptStroke}, redo {redoKept}, editor-undo copy keeps history {adopted}, "
                + $"COPY Samus {samus} ({copyPx}/{artPx} px, cut {samusCut}), Kanden cut {kandenCut} (fire {kc.FireFrames}), cross {crossOk}, "
                + $"drawing copy {drawCopy}, full {full}, Kanden COPY {copyMs:F2} ms, one ROTATE {turnMs:F3} ms -> "
                + (right && left && four && undoTurn && outOk && inOk && keptTurn && keptStroke && redoKept && adopted && samus && !samusCut
                    && kandenCut && kc.FireFrames && crossOk && drawCopy && full ? "PASS" : "FAIL"));
        }
        else if (what == "turntouch" && _drawPage && _cell > 0 && Layer is { IsDrawn: true } rl)
        {
            // ROTATE turns the drawing on the upright grid, on whole cells (owner 2026-12-12): a tap on a grid cell draws the
            // drawing's cell that turns onto it; the grid shows the reticle's own baked turn; a grid corner no cell turns onto
            // draws nothing; the pad's cursor moves on the grid and draws the same way; zoomed, the same. Then a held
            // direction repeats the pad's cursor
            int Count(string px) { int n = 0; if (ReticleLayer.Unpack(px) is bool[] b) foreach (bool v in b) if (v) n++; return n; }
            bool On(string px, int x, int y) => ReticleLayer.Unpack(px) is bool[] b && b[y * DrawN + x];
            void TapCell(int gx, int gy)
            {
                float tx = _canvas.X0 + (gx + 0.5f - _viewX) * _cell, ty = _canvas.Y0 + (gy + 0.5f - _viewY) * _cell;
                Touch(tx, ty, 0);
                Touch(tx, ty, 2);
            }
            s_mirrorX = s_mirrorY = false;
            DrawPx = "";
            DrawHistFlush(true);
            rl.Rotation = 90;
            DrawDrawPage(); // (laid out with the turn)
            // grid cell (23, 20), the aim point (16, 16) and a 90-degree turn: the drawing's cell (20, 8) shows there
            TapCell(23, 20);
            bool mapped = Count(DrawPx) == 1 && On(DrawPx, 20, 8);
            DrawDrawPage();
            bool shows = On(Shown(DrawPx), 23, 20) && Count(Shown(DrawPx)) == 1;
            rl.Rotation = 45;
            DrawDrawPage();
            TapCell(0, 0);
            bool corner = Count(DrawPx) == 1;
            // a line at 45: what the grid shows is the reticle's own bake (ReticleRotate.Turn), on whole cells
            for (int x = 10; x < 22; x++) TapCell(x, 16);
            DrawDrawPage();
            bool baked = Shown(DrawPx) == ReticleRotate.Turn(DrawPx, 45) && Count(DrawPx) > 5;
            // the drawing's quads are whole cells of the upright grid (no tilted squares)
            DrawDrawPage();
            bool onCells = true;
            if (ReticleArt.DrawnOf(Shown(DrawPx)) is ReticleArt.Drawn sd)
            {
                foreach ((short ax, short ay, short bx, short by) in sd.Core) onCells &= ax % 2 == 0 && ay % 2 == 0 && bx % 2 == 0 && by % 2 == 0;
            }
            // the pad: the cursor on grid cell (12, 6), A: the drawing's cell that shows there
            (int ex, int ey) = SrcOf(12, 6);
            int before = Count(DrawPx);
            _curX = 12;
            _curY = 6;
            _devHoldA = true;
            Press(MenuKeys.A);
            _devHoldA = false;
            ShapeFrame();
            bool pad = OnSheet(ex, ey) && On(DrawPx, ex, ey) && Count(DrawPx) == before + 1;
            // zoomed 2X: a tap on a grid cell draws the cell that shows there
            s_zoom = 2;
            CentreView(16, 16);
            DrawDrawPage();
            (ex, ey) = SrcOf(12, 21);
            before = Count(DrawPx);
            TapCell(12, 21);
            bool zoomed = On(DrawPx, ex, ey) && Count(DrawPx) == before + 1;
            s_zoom = 1;
            rl.Rotation = 0;
            DrawPx = "";
            DrawHistFlush(true);
            DrawDrawPage();
            // a held direction: a push moves one cell, held past the delay it steps on; let go: it stops
            _curX = 5;
            _curY = 10;
            MenuHold.Dir(1, 0);
            Press(MenuKeys.Right);
            bool pushed = _curX == 6;
            _repeatAt = _clock.Elapsed.TotalSeconds - 0.001;
            DrawRepeat();
            bool repeated = _curX == 7;
            MenuHold.Dir(0, 0);
            _repeatAt = _clock.Elapsed.TotalSeconds - 0.001;
            DrawRepeat();
            bool stopped = _curX == 7 && !_repeatArmed;
            // A held: the repeat draws along
            _devHoldA = true;
            Press(MenuKeys.A);
            MenuHold.Dir(1, 0);
            Press(MenuKeys.Right);
            _repeatAt = _clock.Elapsed.TotalSeconds - 0.001;
            DrawRepeat();
            bool drew = On(DrawPx, 7, 10) && On(DrawPx, 8, 10) && On(DrawPx, 9, 10) && _curX == 9;
            _devHoldA = false;
            ShapeFrame();
            // held down at the grid's bottom: stays on the grid (a fresh push goes on to the rows under it)
            _curY = DrawN - 1;
            MenuHold.Dir(0, -1);
            Press(MenuKeys.Left);
            _repeatAt = _clock.Elapsed.TotalSeconds - 0.001;
            DrawRepeat();
            bool edge = _padStrip == -1 && _curY == DrawN - 1;
            MenuHold.Dir(0, 0);
            DrawRepeat();
            // (measured: a lone tap on an empty drawing, turned: does the tapped cell light, a neighbour, or nothing)
            string Lone(int deg)
            {
                rl.Rotation = deg;
                int on = 0, near = 0, none = 0;
                for (int gy = 6; gy < 26; gy++)
                {
                    for (int gx = 6; gx < 26; gx++)
                    {
                        DrawPx = "";
                        DrawDrawPage();
                        TapCell(gx, gy);
                        DrawDrawPage();
                        bool[] sh = ReticleLayer.Unpack(Shown(DrawPx)) ?? new bool[DrawN * DrawN];
                        int lit = 0; foreach (bool v in sh) if (v) lit++;
                        if (sh[gy * DrawN + gx]) on++; else if (lit > 0) near++; else none++;
                    }
                }
                return $"{deg}: {on} on / {near} near / {none} none";
            }
            string loneStats = Lone(45) + ", " + Lone(25) + ", " + Lone(10);
            rl.Rotation = 0;
            DrawPx = "";
            DrawHistFlush(true);
            Log.Info("MPHHud", "dev turntouch lone taps (of 400): " + loneStats);
            bool ok = mapped && shows && corner && baked && onCells && pad && zoomed && pushed && repeated && stopped && drew && edge;
            Log.Info("MPHHud", $"dev turntouch: 90 tap draws the cell that turns there {mapped}, shows on the tapped cell {shows}, corner nothing {corner}, "
                + $"grid = the reticle's bake {baked}, whole cells {onCells}, pad A {pad}, 2X tap {zoomed}, push {pushed}, held repeats {repeated}, "
                + $"let go stops {stopped}, held A draws along {drew}, held down stays on the grid {edge} -> " + (ok ? "PASS" : "FAIL"));
        }
        else if (what == "frameturntouch" && _drawPage && _cell > 0 && Layer is { IsDrawn: true } frl)
        {
            // each fire frame its own ROTATE turn (owner 2026-12-12 "each frame of the animation needs to have independent
            // rotation"): turning one frame never turns another; a blank frame holds the frame before's turn until turned;
            // undo is the frame's own; COPY brings the turn; saves keep it, old saves look as they did; the match draws it
            string rest = DevDrawing(), fired = DevDrawing(pull: 3);
            frl.Rotation = 0;
            frl.FireRotations = new();
            frl.FirePixels = new();
            frl.FireFrames = true;
            frl.Pixels = rest;
            frl.SetFrameOwn(3, fired);
            _drawHists.Clear();
            _hist = DrawHistFor(frl);
            SelectDrawFrame(3);
            DrawClick("rotr");
            DrawClick("rotr");
            DrawDrawPage();
            bool firedOwn = frl.RotationOwn(3) == 10 && frl.Rotation == 0 && frl.RotationFor(1) == 0 && _turnDeg == 10;
            SelectDrawFrame(0);
            DrawClick("rotr");
            DrawDrawPage();
            bool restOwn = frl.Rotation == 5 && frl.RotationFor(3) == 10 && frl.RotationFor(1) == 5 && frl.RotationFor(2) == 5 && _turnDeg == 5;
            // frame 1 (blank, holding REST) turned: its own; frame 2 (blank) holds frame 1's
            SelectDrawFrame(1);
            DrawClick("rotr");
            bool blankOwn = frl.RotationOwn(1) == 10 && frl.Rotation == 5 && frl.RotationFor(2) == 10 && frl.RotationFor(3) == 10;
            DrawUndo(false);
            bool undo = frl.RotationOwn(1) == -1 && frl.RotationFor(1) == 5 && frl.RotationFor(2) == 5;
            DrawUndo(true);
            bool redo = frl.RotationOwn(1) == 10;
            // frame 2 drawn without a turn of its own: turning REST leaves it as it shows
            frl.SetFrameOwn(2, rest);
            int f2 = frl.RotationFor(2);
            SelectDrawFrame(0);
            DrawClick("rotl");
            bool kept = frl.Rotation == 0 && frl.RotationFor(2) == f2 && frl.RotationFor(3) == 10 && frl.RotationFor(1) == 10;
            // COPY into frame 2 from frame 1: frame 1's drawing (REST's, held) and its turn
            frl.SetFrameOwn(2, "");
            frl.SetRotationOwn(2, 40);
            SelectDrawFrame(2);
            DrawClick("copy");
            bool copy = frl.FrameOwn(2) == rest && frl.RotationFor(2) == frl.RotationFor(1);
            // saved and loaded; copied; Same sees a frame's turn; a save from before the per-frame turns: none
            var json = System.Text.Json.JsonSerializer.Serialize(frl);
            ReticleLayer back = System.Text.Json.JsonSerializer.Deserialize<ReticleLayer>(json)!;
            back.Clamp();
            ReticleLayer cp = frl.Copy();
            cp.SetRotationOwn(3, 15);
            ReticleLayer? old = System.Text.Json.JsonSerializer.Deserialize<ReticleLayer>(json.Replace("\"FireRotations\"", "\"Unused\""));
            bool saved = back.Same(frl) && back.RotationOwn(3) == 10 && frl.Copy().Same(frl) && !cp.Same(frl) && frl.RotationOwn(3) == 10
                && old != null && old.RotationFor(3) == old.Rotation;
            // the match's reticle on FIRED: the frame's turn (the editor's reticle draws the frame shown)
            bool match = ReticleArt.StyledOf(frl.PixelsFor(3), 0, frl.RotationFor(3)) is ReticleArt.Styled st3
                && ReticleArt.StyledOf(ReticleRotate.Turn(fired, 10), 0, 0) is ReticleArt.Styled want3 && st3.TexKey.Contains(":10:")
                && System.Linq.Enumerable.SequenceEqual(st3.Core, want3.Core) && System.Linq.Enumerable.SequenceEqual(st3.Edge, want3.Edge);
            frl.FireRotations = new();
            frl.Rotation = 0;
            bool ok = firedOwn && restOwn && blankOwn && undo && redo && kept && copy && saved && match;
            Log.Info("MPHHud", $"dev frameturntouch: FIRED own turn {firedOwn}, REST own {restOwn}, blank frame own {blankOwn}, undo {undo}, redo {redo}, "
                + $"drawn frame kept when REST turns {kept}, COPY brings the turn {copy}, saved/copied/old saves {saved}, match frame turn {match} -> "
                + (ok ? "PASS" : "FAIL"));
        }
        else if (what == "drawfiretouch" && _drawPage && _cell > 0 && Layer is { IsDrawn: true } fl)
        {
            void Tap(string hit) { Touch(_rHits[hit].X0 + 2, _rHits[hit].Y0 + 2, 0); Touch(_rHits[hit].X0 + 2, _rHits[hit].Y0 + 2, 2); }
            float Cx(int c) => _canvas.X0 + (c + 0.5f - _viewX) * _cell;
            float Cy(int c) => _canvas.Y0 + (c + 0.5f - _viewY) * _cell;
            string rest = fl.Pixels;
            bool off = !fl.FireFrames;
            SelectDrawFrame(3); // (FIRE off: refused, stays on REST)
            bool refused = _drawFrame == 0;
            Tap("fire");
            bool on = fl.FireFrames;
            // the hits are laid out each frame; FIRE's tabs are there from the start (shown greyed while off)
            Tap("f3");
            bool blankHolds = _drawFrame == 3 && fl.FrameOwn(3).Length == 0 && fl.PixelsFor(3) == rest && DrawShownFrame == 3;
            Tap("copy");
            bool copied = fl.FrameOwn(3) == rest;
            // a dot in the middle of FIRED (no mirrors), then UNDO takes it off FIRED only
            s_mirrorX = s_mirrorY = false;
            Touch(Cx(16), Cy(16), 0);
            Touch(Cx(16), Cy(16), 2);
            string fired = fl.FrameOwn(3);
            bool dot = fired != rest && fl.Pixels == rest && fl.PixelsFor(3) == fired && fl.PixelsFor(1) == rest && fl.PixelsFor(2) == rest;
            Press(MenuKeys.L2);
            bool undone = fl.FrameOwn(3) == rest && fl.Pixels == rest;
            Press(MenuKeys.R2);
            bool redone = fl.FrameOwn(3) == fired;
            Tap("f0");
            Press(MenuKeys.L2); // (REST has no strokes of its own here: nothing to undo, FIRED kept)
            bool restKept = fl.Pixels == rest && fl.FrameOwn(3) == fired;
            // the pad: down off the grid's bottom row onto the rows under it (PEN first), down to the FRAMES row, right
            // three times (FIRE -> REST -> 1 -> 2), A picks frame 2; up past the first row: the grid
            _curY = DrawN - 1;
            Press(MenuKeys.Down);
            bool first = StripHit == "pen";
            for (int i = 0; i < 4; i++) Press(MenuKeys.Down);
            bool strip = first && StripHit == "fire";
            Press(MenuKeys.Right);
            Press(MenuKeys.Right);
            Press(MenuKeys.Right);
            Press(MenuKeys.A);
            bool padPick = _drawFrame == 2 && StripHit == "f2";
            for (int i = 0; i < 5; i++) Press(MenuKeys.Up);
            bool back = _padStrip == -1;
            Tap("play");
            bool playing = _playing;
            Log.Info("MPHHud", $"dev drawfiretouch: off at start {off}, frame refused while off {refused}, FIRE on {on}, blank FIRED holds REST {blankHolds}, "
                + $"COPY {copied}, dot on FIRED only {dot}, undo in FIRED {undone}, redo {redone}, REST kept {restKept}, pad row {strip}, "
                + $"pad picks 2 {padPick}, up to grid {back}, PLAY {playing} -> "
                + (off && refused && on && blankHolds && copied && dot && undone && redone && restKept && strip && padPick && back && playing ? "PASS" : "FAIL"));
        }
        else if (what == "pickertouch" && _pickPage && _hueBar.W > 0)
        {
            Touch(_hueBar.X0 + 2, (_hueBar.Y0 + _hueBar.Y1) / 2, 0);                // red end
            Touch(_hueBar.X0 + _hueBar.W * (240f / 360), (_hueBar.Y0 + _hueBar.Y1) / 2, 1); // to blue
            Touch(_hueBar.X0 + _hueBar.W * (240f / 360), (_hueBar.Y0 + _hueBar.Y1) / 2, 2);
            Touch(_sv.X1 - 1, _sv.Y0 + 1, 0);                                           // full shade, full brightness
            Touch(_sv.X1 - 1, _sv.Y0 + 1, 2);
            string now = Layer?.Color ?? "";
            (float r, float g, float b) = ReticleLayer.Rgb(now);
            bool blue = b > 0.95f && r < 0.08f && g < 0.08f;
            Log.Info("MPHHud", $"dev pickertouch: colour now {now} (want about 0000FF) -> " + (blue ? "PASS" : "FAIL"));
            Press(MenuKeys.B); // cancel: the colour goes back
            Log.Info("MPHHud", $"dev pickertouch: after CANCEL {Layer?.Color} (want 3BE8FF) -> " + (Layer?.Color == "3BE8FF" ? "PASS" : "FAIL"));
        }
        else Log.Warn("MPHHud", "dev " + what + ": page not up");
    }

    // ---- drawing ----

    // the other layers on the grid (SHOW OTHER LAYERS): `below` = the ones under the drawing (before it in the list), else
    // the ones over it; faint, at the grid's scale, centred where the aim point is, kept inside the grid
    void DrawOtherLayers(bool below)
    {
        if (!s_showOthers || _cell <= 0) return;
        HudReticle ret = Ret;
        // a cell is one of the drawing's pixels, which the reticle draws at the layer's SIZE DS pixels (ReticleArt.EmitLayer:
        // px * Size), so the other layers go at _cell / Size a DS pixel; and centred on the aim point as the reticle has it
        // (a drawing even about a pixel moves half a cell: ReticleArt.Drawn.ShiftX / Y)
        ReticleLayer? me = Layer;
        float size = me == null ? 1 : MathF.Max(0.05f, me.Size), px = _cell / size;
        float sx = 0, sy = 0;
        if (me != null && ReticleArt.DrawnOf(me.PixelsFor(DrawShownFrame)) is ReticleArt.Drawn d) (sx, sy) = (d.ShiftX, d.ShiftY);
        float cx = _canvas.X0 + (DrawN / 2f - sx - _viewX) * _cell, cy = _canvas.Y0 + (DrawN / 2f - sy - _viewY) * _cell;
        // (this layer turned: they stay upright, as in the reticle, where only this layer turns about the same aim point)
        for (int i = below ? 0 : _layer + 1; i < (below ? Math.Min(_layer, ret.Layers.Count) : ret.Layers.Count); i++)
        {
            ReticleArt.EmitLayer(_list, ret.Layers[i], cx, cy, px, 0.5f, DrawShownFrame, false, _layout.HunterIndex, fireFrames: !Sniper);
        }
    }

    // a check box and its name (as AMMO's SPLIT MISSILES box)
    void CheckBox(Rect r, string label, bool on, string hit)
    {
        float u = U, bs = 10 * u, bx = r.X0 + 2 * u, by = (r.Y0 + r.Y1) / 2 - bs / 2;
        bool down = _drag == Drag.Button && _button == hit;
        Fill(bx, by, bx + bs, by + bs, 0.08f, 0.1f, 0.14f, down ? 0.6f : 0.95f);
        Frame(bx, by, bx + bs, by + bs, MathF.Max(1, 0.75f * u), Cyan[0], Cyan[1], Cyan[2], 0.9f);
        if (on) Fill(bx + 2.5f * u, by + 2.5f * u, bx + bs - 2.5f * u, by + bs - 2.5f * u, Yellow[0], Yellow[1], Yellow[2], 1);
        float s = 0.85f * u, room = r.X1 - (bx + bs + 4 * u), tw = s_font!.MeasureCanvas(label, s);
        if (tw > room && tw > 0) s *= room / tw;
        Text(label, bx + bs + 4 * u, (r.Y0 + r.Y1) / 2 - 4 * s, 0, s, on ? Yellow[0] : 0.85f, on ? Yellow[1] : 0.9f, on ? Yellow[2] : 1, 1);
    }

    // where the real reticle is on screen (its centre X) and how far its art reaches either side, plus a margin: the
    // wide DRAW layout keeps that strip clear so the reticle in the middle still shows every stroke
    (float cx, float half) ReticleClear()
    {
        float cx = _width / 2f, px = _height / 192f;
        if (_layout.Homes.ContainsKey(_reticleId))
        {
            HudLayout.Box b = _layout.Drawn(_reticleId);
            int hunter = Math.Clamp(_layout.HunterIndex, 0, ReticleLayer.HunterNames.Length - 1);
            float artH = ReticleArt.HunterArt(hunter, scope: Sniper)?.Height ?? 32;
            cx = b.CentreX;
            if (b.Height > 0 && artH > 0) px = b.Height / artH;
        }
        return (cx, ReticleExtent(Ret) * px + 6 * U);
    }

    void DrawDrawPage()
    {
        try { DrawDrawPageScaled(); }
        finally { _uScale = 1; }
    }

    void DrawDrawPageScaled()
    {
        float u = U, w = _width, h = _height, u0 = u, doneH = 18 * u;
        float pw = MathF.Min(w - 16 * u, 212 * u), pad = 6 * u;
        float px = 8 * u, py = 8 * u, rowH = 16 * u;
        // the title and the rows under the grid
        float rest = pad + 18 * u + 4 * u + DrawRows * rowH + 4 * u + 22 * u + 21 * u + pad;
        // the grid, whole canvas pixels a cell. One panel: as big as fits under the title and over the rows. Wide
        // screens (owner 12-10, "a little small on mobile"): the grid gets its own panel on the left, as tall as the
        // screen and up to the real reticle; the rows go in a panel at the right edge, past the reticle
        float cellOne = MathF.Floor(MathF.Min(pw - 2 * pad, h - 16 * u - rest) / DrawN);
        (float rcx, float rhalf) = ReticleClear();
        float rightX = w - 8 * u - pw;
        float cellWide = MathF.Floor(MathF.Min(rcx - rhalf - px - 2 * pad, h - 16 * u - 2 * pad) / DrawN);
        bool wide = rightX >= rcx + rhalf && cellWide > cellOne;
        float cell1 = MathF.Max(2, wide ? cellWide : cellOne);
        float side = cell1 * DrawN;
        _cell = cell1 * s_zoom;
        ClampView();
        DrawStick();
        ShapeFrame();
        DrawRepeat();
        DrawHistFlush(false);
        ReticleArt.EditorFrame = DrawShownFrame;
        _rHits.Clear();
        float gx, gy;
        if (wide)
        {
            var gridPanel = new Rect(px, py, px + side + 2 * pad, py + side + 2 * pad);
            Fill(gridPanel.X0, gridPanel.Y0, gridPanel.X1, gridPanel.Y1, 0.03f, 0.06f, 0.1f, 0.92f);
            Frame(gridPanel.X0, gridPanel.Y0, gridPanel.X1, gridPanel.Y1, MathF.Max(1, u), Cyan[0], Cyan[1], Cyan[2], 0.9f);
            gx = gridPanel.X0 + pad;
            gy = gridPanel.Y0 + pad;
            // the controls (owner 12-10, "the controls window is still very small on mobile"): drawn bigger, as wide as
            // the room right of the reticle allows, and their rows taller to fill the screen's height (bigger to touch)
            float room = w - 8 * u0 - (rcx + rhalf);
            _uScale = Math.Clamp(room / (212 * u0), 1, 2);
            u = U;
            pad = 6 * u;
            pw = 212 * u;
            float fixedH = pad + 18 * u + 4 * u + 4 * u + 4 * u + 21 * u + pad; // the title, gaps and hints
            float stretch = Math.Clamp((h - 16 * u0 - fixedH) / (DrawRows * 16 * u + 18 * u), 1, 1.75f);
            rowH = 16 * u * stretch;
            doneH = 18 * u * stretch;
            rest = fixedH + DrawRows * rowH + doneH;
            px = w - 8 * u0 - pw;
            _panel = new Rect(px, py, px + pw, py + rest);
        }
        else
        {
            _panel = new Rect(px, py, px + pw, py + rest + side);
            gx = MathF.Round(px + (pw - side) / 2);
            gy = py + pad + 18 * u;
        }
        float x0 = px + pad, x1 = px + pw - pad;
        Fill(_panel.X0, _panel.Y0, _panel.X1, _panel.Y1, 0.03f, 0.06f, 0.1f, 0.92f);
        Frame(_panel.X0, _panel.Y0, _panel.X1, _panel.Y1, MathF.Max(1, u), Cyan[0], Cyan[1], Cyan[2], 0.9f);
        float y = py + pad;

        var back = new Rect(x0, y, x0 + 20 * u, y + 14 * u);
        _rHits["dback"] = back;
        Button(back, "<", true, false);
        Text(Sniper ? "DRAW IMPERIALIST RETICLE" : "DRAW RETICLE", (x0 + x1) / 2 + 8 * u, y + 3 * u, 2, 0.9f * u, Yellow[0], Yellow[1], Yellow[2], 1);
        y += 18 * u;

        // the grid
        _canvas = new Rect(gx, gy, gx + side, gy + side);
        ReticleLayer? l = Layer;
        // the layer's ROTATE turn shows on the grid (owner 2026-12-12): the drawing turned on the upright grid, on whole
        // cells, as the reticle bakes it (Shown)
        int turn = l is { IsDrawn: true } ? ((l.RotationFor(RotFrame) % 360) + 360) % 360 : 0; // (this frame's own turn)
        _turnOn = turn != 0;
        _turnDeg = turn;
        bool midStroke = _penDown || (_drag == Drag.Size && _slider is "canvas" or "smake" or "shandle");
        if (_turnOn && !midStroke)
        {
            // (kept through a stroke: a drawing that turns even about pixel 15 mid-stroke doesn't jump half a cell)
            (_aimX, _aimY) = ReticleLayer.Unpack(DrawPx) is bool[] aimOn ? ReticleRotate.AimPoint(aimOn) : (DrawN / 2f, DrawN / 2f);
        }
        _turnCos = MathF.Cos(turn * MathF.PI / 180);
        _turnSin = MathF.Sin(turn * MathF.PI / 180);
        Fill(_canvas.X0, _canvas.Y0, _canvas.X1, _canvas.Y1, 0.07f, 0.09f, 0.12f, 1);
        // (zoomed, the cells past the view are cut off at the grid's edge)
        _list.Clip = new UiRect(_canvas.X0, _canvas.Y0, _canvas.W, _canvas.H);
        float ox = _canvas.X0 - _viewX * _cell, oy = _canvas.Y0 - _viewY * _cell; // where cell 0, 0 is
        (_turnCx, _turnCy) = (ox + _aimX * _cell, oy + _aimY * _cell);
        float sheetX1 = ox + DrawN * _cell, sheetY1 = oy + DrawN * _cell;
        float line = MathF.Max(1, MathF.Round(0.4f * u));
        for (int i = 1; i < DrawN; i++)
        {
            float a = i == DrawN / 2 ? 0.45f : i % 8 == 0 ? 0.16f : 0.06f;
            float[] c = i == DrawN / 2 ? Cyan : s_white;
            float gxi = ox + i * _cell, gyi = oy + i * _cell;
            if (gxi > _canvas.X0 && gxi < _canvas.X1) Fill(gxi, _canvas.Y0, gxi + line, _canvas.Y1, c[0], c[1], c[2], a);
            if (gyi > _canvas.Y0 && gyi < _canvas.Y1) Fill(_canvas.X0, gyi, _canvas.X1, gyi + line, c[0], c[1], c[2], a);
        }
        DrawOtherLayers(true);
        if (l != null)
        {
            string colour = l.Color;
            (float r, float g, float b) = colour == "" ? ReticleArt.HunterColour(_layout.HunterIndex) : ReticleLayer.Rgb(colour);
            float half = _cell / 2;
            // a fire frame: the frame before it (as it shows) faint under it, to draw from (onion skin)
            // (at its own turn; this frame blank: what it shows, the frame it holds at this frame's turn)
            string onion = l.PixelsFor(_drawFrame - 1);
            int onionTurn = l.RotationFor(DrawPx.Length == 0 ? _drawFrame : _drawFrame - 1);
            (float oax, float oay) = ReticleLayer.Unpack(onion) is bool[] oOn ? ReticleRotate.AimPoint(oOn) : (DrawN / 2f, DrawN / 2f);
            if (_drawFrame > 0 && ReticleArt.DrawnOf(ShownAt(onion, onionTurn, oax, oay)) is ReticleArt.Drawn prev)
            {
                foreach ((short ax, short ay, short bx, short by) in prev.Core)
                {
                    Fill(ox + ax * half, oy + ay * half, ox + bx * half, oy + by * half, r, g, b, 0.25f);
                }
            }
            if (ReticleArt.DrawnOf(Shown(DrawPx)) is ReticleArt.Drawn d)
            {
                foreach ((short ax, short ay, short bx, short by) in d.Core)
                {
                    Fill(ox + ax * half, oy + ay * half, ox + bx * half, oy + by * half, r, g, b, 1);
                }
            }
        }
        DrawOtherLayers(false);
        if (l != null)
        {
            (float sr, float sg, float sb) = l.Color == "" ? ReticleArt.HunterColour(_layout.HunterIndex) : ReticleLayer.Rgb(l.Color);
            DrawShapePreview(ox, oy, sr, sg, sb);
        }
        // the mirror lines (pink, as the move guides) over the drawing (turned with it: the drawing's own axes)
        int vMirror = _list.Vertices.Count;
        float ml = MathF.Max(2, MathF.Round(0.8f * u));
        float mid = ox + DrawN / 2 * _cell, midY = oy + DrawN / 2 * _cell;
        float mlY0 = _turnOn ? oy : _canvas.Y0, mlY1 = _turnOn ? sheetY1 : _canvas.Y1, mlX0 = _turnOn ? ox : _canvas.X0, mlX1 = _turnOn ? sheetX1 : _canvas.X1;
        if (s_mirrorX) Fill(mid - ml / 2, mlY0, mid + ml / 2, mlY1, 1, 0.35f, 0.8f, 0.9f);
        if (s_mirrorY) Fill(mlX0, midY - ml / 2, mlX1, midY + ml / 2, 1, 0.35f, 0.8f, 0.9f);
        TurnVertices(vMirror);
        // the pad's cursor (yellow; filled corner marks while the pen is down) and its mirrored cells (faint)
        if (_padCursor)
        {
            float t = MathF.Max(1, 0.6f * u);
            void CursorAt(int cx, int cy, float a)
            {
                float cx0 = ox + cx * _cell, cy0 = oy + cy * _cell;
                Frame(cx0 - t, cy0 - t, cx0 + _cell + t, cy0 + _cell + t, t, Yellow[0], Yellow[1], Yellow[2], a);
                if (_penDown) Fill(cx0 + _cell * 0.3f, cy0 + _cell * 0.3f, cx0 + _cell * 0.7f, cy0 + _cell * 0.7f,
                    _eraser ? 0 : Yellow[0], _eraser ? 0 : Yellow[1], _eraser ? 0 : Yellow[2], a);
            }
            // (the mirrored cells: the drawing's own, so the cursor's cell mirrored on the drawing, shown where it turns to)
            (int sx, int sy) = CurSrc();
            void Mirrored(int mx, int my) { (int gx, int gy) = GridOf(mx, my); CursorAt(gx, gy, 0.4f); }
            if (s_mirrorX) Mirrored(DrawN - 1 - sx, sy);
            if (s_mirrorY) Mirrored(sx, DrawN - 1 - sy);
            if (s_mirrorX && s_mirrorY) Mirrored(DrawN - 1 - sx, DrawN - 1 - sy);
            CursorAt(_curX, _curY, 1);
        }
        _list.Clip = UiRect.None;
        Frame(_canvas.X0, _canvas.Y0, _canvas.X1, _canvas.Y1, MathF.Max(1, 0.75f * u), Cyan[0], Cyan[1], Cyan[2], 0.6f);
        if (l != null && DrawPx.Length == 0)
        {
            string empty = _drawFrame == 0 ? "DRAW HERE" : "BLANK: SHOWS FRAME " + s_frameNames[_drawFrame - 1] + " (COPY TO START FROM IT)";
            Text(empty, (_canvas.X0 + _canvas.X1) / 2, _canvas.Y0 + side * 0.25f, 2, 0.8f * u, 0.7f, 0.8f, 0.9f, 0.8f);
        }
        y = (wide ? y : _canvas.Y1) + 4 * u;

        // PEN | ERASER | MOVE | CLEAR
        float gap = 4 * u, third = (x1 - x0 - 2 * gap) / 3, quarter = (x1 - x0 - 3 * gap) / 4;
        Rect Quarter(int i) => new(x0 + i * (quarter + gap), y + 1 * u, x0 + i * (quarter + gap) + quarter, y + rowH - 1 * u);
        _rHits["pen"] = Quarter(0);
        _rHits["eraser"] = Quarter(1);
        _rHits["move"] = Quarter(2);
        _rHits["clear"] = Quarter(3);
        Button(Quarter(0), "PEN", true, !_eraser && !_moveTool);
        Button(Quarter(1), "ERASER", true, _eraser && !_moveTool);
        Button(Quarter(2), "MOVE", s_zoom > 1, _moveTool);
        Button(Quarter(3), ClearArmed ? "CLEAR ALL?" : "CLEAR", l != null && DrawPx.Length > 0, ClearArmed);
        y += rowH;

        // BRUSH  [PIXEL] [CIRCLE] [RECT] (HudEditor.Shapes.cs)
        y = DrawShapeRows(x0, x1, y, rowH, gap, x0 + 50 * u);

        // MIRROR  [LEFT-RIGHT] [UP-DOWN]
        Text("MIRROR", x0 + 4 * u, y + rowH / 2 - 3.4f * u, 0, 0.85f * u, 0.85f, 0.9f, 1, 1);
        float ml0 = x0 + 50 * u, half2 = (x1 - ml0 - gap) / 2;
        var mx = new Rect(ml0, y + 1 * u, ml0 + half2, y + rowH - 1 * u);
        var my = new Rect(x1 - half2, y + 1 * u, x1, y + rowH - 1 * u);
        _rHits["mx"] = mx;
        _rHits["my"] = my;
        CheckBox(mx, "LEFT-RIGHT", s_mirrorX, "mx");
        CheckBox(my, "UP-DOWN", s_mirrorY, "my");
        y += rowH;

        // ROTATE  [LEFT]  n DEG  [RIGHT]: the layer's turn, 5 degrees a press (TurnLayer); the reticle and the grid turn
        Text("ROTATE", x0 + 4 * u, y + rowH / 2 - 3.4f * u, 0, 0.85f * u, 0.85f, 0.9f, 1, 1);
        float rvw = 36 * u, rbig = (x1 - ml0 - rvw) / 2;
        var rl = new Rect(ml0, y + 1 * u, ml0 + rbig, y + rowH - 1 * u);
        var rr = new Rect(x1 - rbig, y + 1 * u, x1, y + rowH - 1 * u);
        _rHits["rotl"] = rl;
        _rHits["rotr"] = rr;
        Button(rl, "LEFT", l != null, false);
        Button(rr, "RIGHT", l != null, false);
        Text((l?.RotationFor(RotFrame) ?? 0) + " DEG", (rl.X1 + rr.X0) / 2, y + rowH / 2 - 3.4f * u, 2, 0.85f * u, Yellow[0], Yellow[1], Yellow[2], 1);
        y += rowH;

        // [OTHER LAYERS] (only when there are some)    ZOOM  -  2X  +  [map]
        float ms = MathF.Min(rowH - 2 * u, 22 * u), zb = MathF.Min(rowH, 20 * u), my0 = y + (rowH - ms) / 2;
        float mapX = x1 - ms, zin = mapX - 4 * u - zb, zlab = zin - 18 * u, zout = zlab - zb, zname = zout - 4 * u;
        bool others = Ret.Layers.Count > 1;
        var oth = new Rect(x0, y + 1 * u, zname - 34 * u, y + rowH - 1 * u);
        if (others)
        {
            _rHits["others"] = oth;
            CheckBox(oth, "OTHER LAYERS", s_showOthers, "others");
        }
        else Text("NO OTHER LAYERS", x0 + 4 * u, y + rowH / 2 - 2.8f * u, 0, 0.7f * u, 0.6f, 0.7f, 0.8f, 0.6f);
        Text("ZOOM", zname, y + rowH / 2 - 3.4f * u, 1, 0.85f * u, 0.85f, 0.9f, 1, 1);
        var zo = new Rect(zout, y + 1 * u, zout + zb, y + rowH - 1 * u);
        var zi = new Rect(zin, y + 1 * u, zin + zb, y + rowH - 1 * u);
        _rHits["zout"] = zo;
        _rHits["zin"] = zi;
        Button(zo, "-", s_zoom > s_zooms[0], false);
        Button(zi, "+", s_zoom < s_zooms[^1], false);
        Text(s_zoom + "X", zlab + 9 * u, y + rowH / 2 - 3.4f * u, 2, 0.85f * u, Yellow[0], Yellow[1], Yellow[2], 1);
        // the small map: the whole drawing, and (zoomed) the part in view
        _mini = new Rect(mapX, my0, mapX + ms, my0 + ms);
        Fill(_mini.X0, _mini.Y0, _mini.X1, _mini.Y1, 0.07f, 0.09f, 0.12f, 1);
        if (l != null && ReticleArt.DrawnOf(DrawPx) is ReticleArt.Drawn md)
        {
            string colour = l.Color;
            (float r, float g, float b) = colour == "" ? ReticleArt.HunterColour(_layout.HunterIndex) : ReticleLayer.Rgb(colour);
            float k = ms / DrawN / 2;
            foreach ((short ax, short ay, short bx, short by) in md.Core)
            {
                Fill(_mini.X0 + ax * k, _mini.Y0 + ay * k, _mini.X0 + bx * k, _mini.Y0 + by * k, r, g, b, 1);
            }
        }
        if (s_zoom > 1)
        {
            float k = ms / DrawN;
            Frame(_mini.X0 + _viewX * k, _mini.Y0 + _viewY * k, _mini.X0 + (_viewX + ViewCells) * k, _mini.Y0 + (_viewY + ViewCells) * k,
                MathF.Max(1, 0.6f * u), Yellow[0], Yellow[1], Yellow[2], 1);
        }
        Frame(_mini.X0, _mini.Y0, _mini.X1, _mini.Y1, MathF.Max(1, 0.5f * u), Cyan[0], Cyan[1], Cyan[2], 0.6f);
        y += rowH;

        // [FIRE]  REST | 1 | 2 | FIRED   (the fire frames; owner 2026-12-11)
        bool fireOn = l is { FireFrames: true } && FireEditable;
        var fireBox = new Rect(x0, y + 1 * u, x0 + 46 * u, y + rowH - 1 * u);
        if (FireEditable)
        {
            _rHits["fire"] = fireBox;
            CheckBox(fireBox, "FIRE", fireOn, "fire");
            float t0 = fireBox.X1 + gap, tw = (x1 - t0 - 3 * gap) / 4;
            for (int f = 0; f < 4; f++)
            {
                var tab = new Rect(t0 + f * (tw + gap), y + 1 * u, t0 + f * (tw + gap) + tw, y + rowH - 1 * u);
                _rHits["f" + f] = tab;
                bool drawnHere = l != null && l.FrameOwn(f).Length > 0;
                Button(tab, s_frameNames[f], f == 0 || fireOn, _drawFrame == f);
                // a frame with its own drawing: a dot in its corner (a blank one holds the frame before)
                if (f > 0 && fireOn && drawnHere)
                {
                    float d = 3 * u;
                    Fill(tab.X1 - d - 2 * u, tab.Y0 + 2 * u, tab.X1 - 2 * u, tab.Y0 + 2 * u + d, Cyan[0], Cyan[1], Cyan[2], 1);
                }
            }
        }
        else Text("THE SCOPE HAS NO FIRE ANIMATION", x0 + 4 * u, y + rowH / 2 - 2.8f * u, 0, 0.7f * u, 0.6f, 0.7f, 0.8f, 0.6f);
        y += rowH;

        // UNDO | REDO | COPY | PLAY
        Rect Q4(int i) => new(x0 + i * (quarter + gap), y + 1 * u, x0 + i * (quarter + gap) + quarter, y + rowH - 1 * u);
        _rHits["undo"] = Q4(0);
        _rHits["redo"] = Q4(1);
        Button(Q4(0), "UNDO", CanDrawUndo, false);
        Button(Q4(1), "REDO", CanDrawRedo, false);
        if (FireEditable)
        {
            _rHits["copy"] = Q4(2);
            _rHits["play"] = Q4(3);
        }
        Button(Q4(2), _drawFrame > 0 ? "COPY " + s_frameNames[_drawFrame - 1] : "COPY", fireOn && _drawFrame > 0, false);
        Button(Q4(3), _playing ? "STOP" : "PLAY", fireOn, _playing);
        // the pad's place on the FRAMES row (yellow)
        if (StripHit is string sh && _padCursor && _rHits.TryGetValue(sh, out Rect focus))
        {
            float ft = MathF.Max(1, 0.8f * u);
            Frame(focus.X0 - ft, focus.Y0 - ft, focus.X1 + ft, focus.Y1 + ft, ft, Yellow[0], Yellow[1], Yellow[2], 1);
        }
        y += rowH + 4 * u;

        // DONE | EXIT | SAVE
        var done = new Rect(x0, y, x0 + third, y + doneH);
        var cancel = new Rect(x0 + third + gap, y, x0 + 2 * third + gap, y + doneH);
        var save = new Rect(x1 - third, y, x1, y + doneH);
        _rHits["ddone"] = done;
        _rHits["cancel"] = cancel;
        _rHits["save"] = save;
        Button(done, "DONE", true, false);
        Button(cancel, ExitLabel, true, ExitArmed);
        Button(save, "SAVE", true, true);
        y += doneH + 4 * u;
        Text(ShapeOn ? "D-PAD MOVE SHAPE  HOLD A STAMP  X PEN/ERASER" : "D-PAD MOVE  HOLD A DRAW  X PEN/ERASER  Y CLEAR",
            (x0 + x1) / 2, y, 2, 0.6f * u, 0.6f, 0.7f, 0.8f, 1);
        Text(ShapeOn ? "L/R SIZE  L/R+D-PAD W/H  L2/R2 UNDO/REDO  B PIXEL" : "L/R MIRROR  L2/R2 UNDO/REDO  SELECT OTHER LAYERS",
            (x0 + x1) / 2, y + 7 * u, 2, 0.6f * u, 0.6f, 0.7f, 0.8f, 1);
        string hint3 = "R STICK / WHEEL ZOOM  DOWN PAST THE GRID: TOOLS, BRUSH, " + (FireEditable ? "ROTATE, FRAMES" : "ROTATE");
        float h3 = 0.6f * u, h3w = s_font!.MeasureCanvas(hint3, h3);
        if (h3w > x1 - x0 && h3w > 0) h3 *= (x1 - x0) / h3w; // (shrunk to the panel)
        Text(hint3, (x0 + x1) / 2, y + 14 * u, 2, h3, 0.6f, 0.7f, 0.8f, 1);
    }
}
