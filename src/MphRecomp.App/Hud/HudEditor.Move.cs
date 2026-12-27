using System;
using System.Collections.Generic;
using MphRead;
using MphRecomp.App.Gl;
using MphRecomp.Config;
using MphRecomp.Frontend;

namespace MphRecomp.App;

// Moving parts precisely (owner 2026-11-30: "the ability to move elements is not precise enough. things jump around and
// i cant get ammo and missiles to line up ... i also want them to be able to line up well when one is compact and one is
// minimal but it just seems impossible with whatever grid we have right now"). Until then a part's CENTRE snapped to a
// 1/48-height grid (4 DS pixels): a drag jumped a whole cell at a time, and two parts of different sizes (AMMO COMPACT
// 40x9 beside MISSILES MINIMAL 20x8) could never share an edge. Now:
//   - a part moves by whole DS pixels (its top left on the DS pixel grid, so the art stays crisp), not by grid cells;
//   - while dragged, its left / centre / right and top / middle / bottom snap to any other part's left / centre / right
//     and top / middle / bottom (edge to edge too, so parts stack flush), and to the screen's edges and middle, within
//     SnapDs DS pixels, with a guide line showing what it lines up with (the smart guides of slide and design editors);
//   - near where it ships it snaps back home;
//   - the D-pad moves it one DS pixel a press, four once held (no snapping: the pad is the fine control).
// Then single screen pixels (owner 2026-11-30: "i also still need finer like pixel accurate control of where an element
// goes"): a drag lands the top left on whole screen pixels (not DS pixels, ~5.6 screen pixels on a 1080p screen), the
// D-pad and the panel's MOVE arrows nudge it one screen pixel a press (the arrows repeat while held; the D-pad grows to a
// DS pixel, then four, once held), and the panel shows the top left's X / Y in screen pixels.
// Snapping off for now (owner 2026-11-30: "its just hard to be precise with the locking to different elements thing i
// think that should be removed for now its not intuitively accurate and makes it hard to move things accurately"): a drag
// follows the finger / mouse onto whole screen pixels, with no pull to other parts, the screen's edges or home (RESET puts
// a part back). The snapping code stays behind SnapWhileDragging for a later look.
// And the touch loupe (owner 2026-11-30: "when using the touch screen to move small elements there should be a pop up
// circle that shows the movement displaced from where its really happening so the user can see where they are moving
// the element despite it being right under their finger"): while a finger drags a small part, a circle above the finger
// shows what's under it, magnified, with the guides (as the phone's text loupe).
internal sealed partial class HudEditor
{
    const float SnapDs = 3; // how close (DS pixels) a line pulls
    const bool SnapWhileDragging = false; // (owner 2026-11-30: off for now)

    float Px => _height / 192f; // one DS pixel

    // the guide lines shown while a part is dragged: (x, y0, y1) upright, (y, x0, x1) level
    readonly List<(float At, float From, float To)> _guidesX = new(), _guidesY = new();

    // the D-pad held: its steps grow
    double _navAt;
    int _navRun, _navDx, _navDy;

    void MoveTo(string id, float cx, float cy, bool snap = false)
    {
        if (!HudLayout.Movable(id))
        {
            Toast(NoMoveText(id));
            return;
        }
        _guidesX.Clear();
        _guidesY.Clear();
        HudLayout.Box home = _layout.Homes[id];
        float s = Scale(id), hw = home.Width * s / 2, hh = home.Height * s / 2, px = Px;
        bool snappedX = false, snappedY = false;
        if (snap)
        {
            float reach = SnapDs * px;
            // back where it ships
            if (MathF.Abs(cx - home.CentreX) < reach && MathF.Abs(cy - home.CentreY) < reach)
            {
                Place(id, home.CentreX, home.CentreY, home);
                return;
            }
            (float bestX, float bestY) = (reach, reach);
            float dx = 0, dy = 0;
            var lines = new List<(HudLayout.Box Box, bool Screen)>();
            foreach (string other in _layout.Order)
            {
                if (other == id || HudLayout.Screen(other) || !_layout.Homes.ContainsKey(other) || Hidden(other)) continue;
                lines.Add((_layout.Drawn(other), false));
            }
            lines.Add((new HudLayout.Box { Left = 0, Top = 0, Right = _width, Bottom = _height }, true));
            float[] mine = { cx - hw, cx, cx + hw }, mineY = { cy - hh, cy, cy + hh };
            foreach ((HudLayout.Box b, bool _) in lines)
            {
                foreach (float at in new[] { b.Left, b.CentreX, b.Right })
                {
                    foreach (float m in mine)
                    {
                        float d = at - m;
                        if (MathF.Abs(d) < bestX) { bestX = MathF.Abs(d); dx = d; snappedX = true; }
                    }
                }
                foreach (float at in new[] { b.Top, b.CentreY, b.Bottom })
                {
                    foreach (float m in mineY)
                    {
                        float d = at - m;
                        if (MathF.Abs(d) < bestY) { bestY = MathF.Abs(d); dy = d; snappedY = true; }
                    }
                }
            }
            cx += dx;
            cy += dy;
            // the guides: every line the moved box now sits on, drawn across both boxes
            float l = cx - hw, r = cx + hw, t = cy - hh, bt = cy + hh;
            foreach ((HudLayout.Box b, bool screen) in lines)
            {
                foreach (float at in new[] { b.Left, b.CentreX, b.Right })
                {
                    if (!snappedX) break;
                    foreach (float m in new[] { l, cx, r })
                    {
                        if (MathF.Abs(at - m) < 0.01f)
                        {
                            _guidesX.Add(screen ? (at, 0, _height) : (at, MathF.Min(t, b.Top), MathF.Max(bt, b.Bottom)));
                        }
                    }
                }
                foreach (float at in new[] { b.Top, b.CentreY, b.Bottom })
                {
                    if (!snappedY) break;
                    foreach (float m in new[] { t, cy, bt })
                    {
                        if (MathF.Abs(at - m) < 0.01f)
                        {
                            _guidesY.Add(screen ? (at, 0, _width) : (at, MathF.Min(l, b.Left), MathF.Max(r, b.Right)));
                        }
                    }
                }
            }
        }
        // the rest on whole screen pixels (its top left)
        if (!snappedX) cx = MathF.Round(cx - hw) + hw;
        if (!snappedY) cy = MathF.Round(cy - hh) + hh;
        Place(id, Math.Clamp(cx, 0, _width), Math.Clamp(cy, 0, _height), home);
    }

    // stores the part's centre (back on its own place: as shipped again, no stored offset)
    void Place(string id, float cx, float cy, HudLayout.Box home)
    {
        LayoutEdit edit = Edit(id);
        if (MathF.Abs(cx - home.CentreX) < 0.01f && MathF.Abs(cy - home.CentreY) < 0.01f) // (a pixel nudge off home stays)
        {
            edit.X = edit.Y = null;
            edit.Anchor = null;
            edit.AtRest = HudLayout.Slides(id);
            edit.Pair = 0;
        }
        else
        {
            string anchor = LayoutEdit.NearestAnchor(cx, cy, _width, _height);
            (float x, float y) = LayoutEdit.Unplace(anchor, cx, cy, _width, _height);
            edit.Anchor = anchor;
            edit.X = x;
            edit.Y = y;
            edit.AtRest = HudLayout.Slides(id);
            edit.Pair = 0;
        }
        Tidy(id);
    }

    // the D-pad: one screen pixel a press; held in the same direction, a DS pixel a step after 8 repeats, four after 24
    // (dy +1 = up)
    float NavStep(int dx, int dy)
    {
        double now = _clock.Elapsed.TotalSeconds;
        bool same = dx == _navDx && dy == _navDy && now - _navAt < 0.3;
        _navRun = same ? _navRun + 1 : 0;
        (_navAt, _navDx, _navDy) = (now, dx, dy);
        return _navRun >= 24 ? 4 * Px : _navRun >= 8 ? Px : 1;
    }

    // a nudge (the D-pad, the MOVE arrows): the picked part's top left `step` screen pixels on, onto a whole screen pixel,
    // the other axis left exactly where it is; no snapping (dy +1 = up)
    void Nudge(int dx, int dy, float step)
    {
        if (!HasSelected) return;
        string id = _selected!;
        if (!HudLayout.Movable(id))
        {
            Toast(NoMoveText(id));
            return;
        }
        _guidesX.Clear();
        _guidesY.Clear();
        HudLayout.Box b = _layout.Drawn(id);
        float left = Step(b.Left, dx, step), top = Step(b.Top, -dy, step);
        Place(id, Math.Clamp(left + b.Width / 2, 0, _width), Math.Clamp(top + b.Height / 2, 0, _height), _layout.Homes[id]);

        // (10.6 + 1 -> 11: the next whole pixel that way, at least `step` - 1 on)
        static float Step(float at, int dir, float step) => dir > 0 ? MathF.Floor(at + step + 0.01f)
            : dir < 0 ? MathF.Ceiling(at - step - 0.01f) : at;
    }

    // a MOVE arrow's triangle (k: 0 left, 1 right, 2 up, 3 down), built of thin strips (the menu font has no arrows)
    void Arrow(Rect r, int k, float a)
    {
        float u = U, cx = (r.X0 + r.X1) / 2, cy = (r.Y0 + r.Y1) / 2, s = 4 * u;
        const int n = 8;
        for (int i = 0; i < n; i++)
        {
            // strip i from the tip: its place along the arrow and its half-width across it
            float a0 = -s + 2 * s * i / n, a1 = a0 + 2 * s / n + 0.5f, half = s * (i + 1) / n;
            switch (k)
            {
                case 0: Fill(cx + a0, cy - half, cx + a1, cy + half, 1, 1, 1, a); break;
                case 1: Fill(cx - a1, cy - half, cx - a0, cy + half, 1, 1, 1, a); break;
                case 2: Fill(cx - half, cy + a0, cx + half, cy + a1, 1, 1, 1, a); break;
                default: Fill(cx - half, cy - a1, cx + half, cy - a0, 1, 1, 1, a); break;
            }
        }
    }

    void DrawGuides()
    {
        if (_drag != Drag.Element) return;
        float t = MathF.Max(1, 0.75f * U);
        foreach ((float at, float from, float to) in _guidesX) Fill(at - t / 2, from, at + t / 2, to, 1, 0.3f, 0.75f, 1);
        foreach ((float at, float from, float to) in _guidesY) Fill(from, at - t / 2, to, at + t / 2, 1, 0.3f, 0.75f, 1);
    }

    // ---- a pinch: two fingers size the picked part (owner 2026-11-30: no corner handles; the SIZE bar, the pinch and the
    // right stick size it) ----

    bool _pinching;

    // span = the distance between the first two fingers (screen pixels); kind 0 the second finger down, 1 moved, 2 lifted
    // (the activities: GameActivity / CampaignActivity, through FrontendSession.PinchCanvas / PauseOverlay.Pinch)
    public void Pinch(float span, int kind)
    {
        if (_width <= 0 || _reticlePage || _settingsPage) return;
        Touched();
        switch (kind)
        {
            case 0:
                if (!HasSelected || _drag is Drag.Panel or Drag.Size or Drag.Opacity or Drag.Button) return;
                if (!HudLayout.Sizable(_selected!))
                {
                    Toast(NoMoveText(_selected!));
                    return;
                }
                // (a drag going on stays where it got to and sizes there: owner 2026-11-30, "can we make it so it doesnt
                // reset when the pinch starts and resizes where it is?")
                _guidesX.Clear();
                _guidesY.Clear();
                _drag = Drag.Resize; // (the fingers left move nothing until they all lift)
                _pinching = true;
                _startScale = Scale(_selected!);
                _startDist = MathF.Max(span, 1);
                break;
            case 1:
                if (_pinching && HasSelected) SetScale(_selected!, _startScale * span / _startDist);
                break;
            default:
                _pinching = false;
                break;
        }
    }

    // ---- the touch loupe ----

    float _fingerX, _fingerY;
    bool _devLoupe; // (the dev drag on a PC: the loupe shows there too)
    int _loupeFbo, _loupeTex, _loupeSize, _loupeTexId;
    bool _loupeBroken;
    UiDrawList? _loupeList;
    UiTextureCache? _loupeTextures;

    // a finger dragging a part small enough to hide under it (a touch screen; the mouse pointer hides nothing)
    bool LoupeWanted()
    {
        if (_drag != Drag.Element || !HasSelected || _loupeBroken || RecompSettings.DesktopHost && !_devLoupe) return false;
        HudLayout.Box b = _layout.Drawn(_selected!);
        return b.Width < 0.45f * _height && b.Height < 0.3f * _height;
    }

    void DrawLoupe(UiGlDrawer drawer, UiTextureCache textures)
    {
        float h = _height, radius = MathF.Round(0.15f * h), zoom = 2;
        int src = (int)MathF.Round(2 * radius / zoom);
        if (!LoupeTarget(src)) return;
        // what's under the finger, off the screen as drawn so far (HUD + boxes + guides)
        // (from GLES30's tracked state: a glGet each frame made the CPU wait for the GPU, 12-03)
        int screen = GLES30.DrawFramebuffer();
        int x0 = (int)MathF.Round(_fingerX) - src / 2, y0 = (int)MathF.Round(_fingerY) - src / 2;
        int gy0 = _height - (y0 + src); // (GL rows go up)
        bool scissor = GLES30.ScissorOn();
        if (scissor) GLES30.GlDisable(GLES30.GlScissorTest);
        GLES30.GlBindFramebuffer(GLES30.GlFramebuffer, _loupeFbo);
        GLES30.GlViewport(0, 0, src, src);
        GLES30.GlColorMask(true, true, true, true);
        GLES30.GlClearColor(0.05f, 0.05f, 0.05f, 1); // (past the screen's edge: dark)
        GLES30.GlClear(GLES30.GlColorBufferBit);
        // the part of the source that's on the screen
        int sx0 = Math.Max(0, x0), sy0 = Math.Max(0, gy0), sx1 = Math.Min(_width, x0 + src), sy1 = Math.Min(_height, gy0 + src);
        if (sx1 > sx0 && sy1 > sy0)
        {
            GLES30.GlBindFramebuffer(GLES30.GlReadFramebuffer, screen);
            GLES30.GlBindFramebuffer(GLES30.GlDrawFramebuffer, _loupeFbo);
            GLES30.GlBlitFramebuffer(sx0, sy0, sx1, sy1, sx0 - x0, sy0 - gy0, sx1 - x0, sy1 - gy0, GLES30.GlColorBufferBit, GLES30.GlNearest);
            // (the screen's alpha isn't always 1 where the HUD blended: the loupe is opaque)
            GLES30.GlBindFramebuffer(GLES30.GlFramebuffer, _loupeFbo);
            GLES30.GlColorMask(false, false, false, true);
            GLES30.GlClearColor(0, 0, 0, 1);
            GLES30.GlClear(GLES30.GlColorBufferBit);
            GLES30.GlColorMask(true, true, true, true);
        }
        GLES30.GlBindFramebuffer(GLES30.GlFramebuffer, screen);
        GLES30.GlViewport(0, 0, _width, _height);
        if (scissor) GLES30.GlEnable(GLES30.GlScissorTest);

        // where it shows: above the finger, clear of it; beside it near the top
        float gap = 0.13f * h, cx = _fingerX, cy = _fingerY - gap - radius;
        if (cy - radius < 2)
        {
            cy = Math.Clamp(_fingerY, radius + 2, h - radius - 2);
            cx = _fingerX < _width / 2f ? _fingerX + gap + radius : _fingerX - gap - radius;
        }
        cx = Math.Clamp(cx, radius + 2, _width - radius - 2);
        _loupeTextures ??= textures;
        _loupeList ??= new UiDrawList(_loupeTextures);
        if (_loupeTexId == 0) _loupeTexId = _loupeTextures.GetOrAdd("hudeditor/loupe", () => (1, 1, new byte[4])).Id;
        drawer.UseGlTexture(_loupeTexId, _loupeTex);
        UiDrawList list = _loupeList;
        list.Clear();
        float ring = MathF.Max(2, 1.5f * U);
        Disc(list, -1, cx, cy, radius + ring, 0, 0, 0, 0, Yellow[0], Yellow[1], Yellow[2]);
        // the copy, rows bottom up: v 1 at the top
        float k = src / (float)_loupeSize;
        Disc(list, _loupeTexId, cx, cy, radius, 0, k, k, 0, 1, 1, 1);
        // the finger's point
        float c = MathF.Max(1, 0.75f * U), arm = 4 * U;
        list.Quad(-1, cx - arm, cy - c / 2, cx - c, cy + c / 2, 0, 0, 0, 0, 1, 0.3f, 0.75f, 0.9f);
        list.Quad(-1, cx + c, cy - c / 2, cx + arm, cy + c / 2, 0, 0, 0, 0, 1, 0.3f, 0.75f, 0.9f);
        list.Quad(-1, cx - c / 2, cy - arm, cx + c / 2, cy - c, 0, 0, 0, 0, 1, 0.3f, 0.75f, 0.9f);
        list.Quad(-1, cx - c / 2, cy + c, cx + c / 2, cy + arm, 0, 0, 0, 0, 1, 0.3f, 0.75f, 0.9f);
        drawer.Draw(list, _width, _height, false);
    }

    // a disc as thin level strips (the UI draws quads), its texture's (u0, v0)-(u1, v1) spread over the disc's square
    static void Disc(UiDrawList list, int tex, float cx, float cy, float r, float u0, float v0, float u1, float v1,
        float red, float green, float blue)
    {
        int strips = Math.Max(8, (int)MathF.Ceiling(r)); // (2 px tall)
        for (int i = 0; i < strips; i++)
        {
            float ya = cy - r + 2 * r * i / strips, yb = cy - r + 2 * r * (i + 1) / strips;
            float mid = (ya + yb) / 2 - cy, half = MathF.Sqrt(MathF.Max(0, r * r - mid * mid));
            float xa = cx - half, xb = cx + half;
            float fa = (xa - (cx - r)) / (2 * r), fb = (xb - (cx - r)) / (2 * r);
            float ga = (ya - (cy - r)) / (2 * r), gb = (yb - (cy - r)) / (2 * r);
            list.Quad(tex, xa, ya, xb, yb, u0 + (u1 - u0) * fa, v0 + (v1 - v0) * ga, u0 + (u1 - u0) * fb, v0 + (v1 - v0) * gb,
                red, green, blue, 1);
        }
    }

    // the loupe's copy target (made once, grown if a bigger screen needs it)
    bool LoupeTarget(int size)
    {
        if (_loupeTex != 0 && size <= _loupeSize) return true;
        int[] ids = new int[1];
        if (_loupeTex != 0) GLES30.GlDeleteTextures(1, new[] { _loupeTex }, 0);
        GLES30.GlGenTextures(1, ids, 0);
        _loupeTex = ids[0];
        _loupeSize = size;
        GLES30.GlActiveTexture(GLES30.GlTexture0);
        GLES30.GlBindTexture(GLES30.GlTexture2d, _loupeTex);
        GLES30.GlTexImage2D(GLES30.GlTexture2d, 0, GLES30.GlRgba, size, size, 0, GLES30.GlRgba, GLES30.GlUnsignedByte, (byte[]?)null);
        GLES30.GlTexParameteri(GLES30.GlTexture2d, GLES30.GlTextureWrapS, GLES30.GlClampToEdge);
        GLES30.GlTexParameteri(GLES30.GlTexture2d, GLES30.GlTextureWrapT, GLES30.GlClampToEdge);
        int[] v = new int[1];
        GLES30.GlGetIntegerv(0x8CA6, v, 0);
        if (_loupeFbo == 0)
        {
            GLES30.GlGenFramebuffers(1, ids, 0);
            _loupeFbo = ids[0];
        }
        GLES30.GlBindFramebuffer(GLES30.GlFramebuffer, _loupeFbo);
        GLES30.GlFramebufferTexture2D(GLES30.GlFramebuffer, GLES30.GlColorAttachment0, GLES30.GlTexture2d, _loupeTex, 0);
        int status = GLES30.GlCheckFramebufferStatus(GLES30.GlFramebuffer);
        GLES30.GlBindFramebuffer(GLES30.GlFramebuffer, v[0]);
        if (status != 0x8CD5) // GL_FRAMEBUFFER_COMPLETE
        {
            Log.Warn("MPHHud", $"editor loupe target {size}x{size} incomplete (0x{status:X}); no loupe");
            _loupeBroken = true;
            return false;
        }
        return true;
    }

    // the editor closed: its loupe target goes
    void FreeLoupe()
    {
        if (_loupeTex != 0) GLES30.GlDeleteTextures(1, new[] { _loupeTex }, 0);
        if (_loupeFbo != 0) GLES30.GlDeleteFramebuffers(1, new[] { _loupeFbo }, 0);
        _loupeTex = _loupeFbo = _loupeSize = 0;
    }

    // dev (MPH_DEV_MENUHUD "drag:<id>:<dx>:<dy>"): the part picked and held mid-drag, moved dx, dy DS pixels from its
    // centre, with the loupe on a PC too (for screenshots of the guides and the loupe)
    string? _devDrag;
    int _devDragFrames;

    void DevDragStep()
    {
        if (_devDrag == null) return;
        string[] p = _devDrag.Split(':');
        if (p[0] == "try" && ++_devDragFrames >= 60)
        {
            _devDrag = null;
            Log.Info("MPHHud", "dev TRY IT pressed");
            Click("try");
            return;
        }
        if (p[0] == "undo" && p.Length == 2 && _layout.Homes.ContainsKey(p[1]) && ++_devDragFrames >= 60)
        {
            _devDrag = null;
            DevUndoTest(p[1]);
            return;
        }
        if (p[0] == "nudge" && p.Length == 4 && _layout.Homes.ContainsKey(p[1]) && ++_devDragFrames >= 60)
        {
            _devDrag = null;
            _selected = p[1];
            HudLayout.Box was = _layout.Drawn(p[1]);
            int nx = int.Parse(p[2], System.Globalization.CultureInfo.InvariantCulture);
            int ny = int.Parse(p[3], System.Globalization.CultureInfo.InvariantCulture);
            for (int i = 0; i < Math.Abs(nx); i++) Nudge(Math.Sign(nx), 0, 1);
            for (int i = 0; i < Math.Abs(ny); i++) Nudge(0, -Math.Sign(ny), 1); // (dy + = down the screen)
            HudLayout.Box now = _layout.Drawn(p[1]);
            Log.Info("MPHHud", $"dev nudge {p[1]}: {was.Left:0.##},{was.Top:0.##} -> {now.Left:0.##},{now.Top:0.##} ({_width}x{_height})");
            return;
        }
        // (after the layout has settled: the first frames rebuild the homes at the window's real size)
        if (p[0] == "pinch" && p.Length == 3 && _layout.Homes.ContainsKey(p[1]) && ++_devDragFrames >= 60)
        {
            _devDrag = null;
            _selected = p[1];
            Pinch(100, 0);
            Pinch(100 * float.Parse(p[2], System.Globalization.CultureInfo.InvariantCulture), 1);
            return;
        }
        if (p.Length != 3 || !_layout.Homes.ContainsKey(p[0]) || ++_devDragFrames < 60) return;
        _devDrag = null;
        _devLoupe = true;
        _selected = p[0];
        HudLayout.Box b = _layout.Drawn(p[0]);
        float dx = float.Parse(p[1], System.Globalization.CultureInfo.InvariantCulture) * Px;
        float dy = float.Parse(p[2], System.Globalization.CultureInfo.InvariantCulture) * Px;
        // held on the part itself (not picked by touch: a part under it could win the pick)
        (_downX, _downY, _startCx, _startCy) = (b.CentreX, b.CentreY, b.CentreX, b.CentreY);
        _drag = Drag.Element;
        MoveDrag(b.CentreX + dx, b.CentreY + dy);
        HudLayout.Box a = _layout.Drawn(p[0]);
        Log.Info("MPHHud", $"dev drag {p[0]}: {b.Left:0.#},{b.Top:0.#} -> {a.Left:0.#},{a.Top:0.#} (px {Px:0.###}, {_width}x{_height}, guides {_guidesX.Count}+{_guidesY.Count})");
    }
}
