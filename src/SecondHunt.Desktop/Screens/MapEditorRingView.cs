using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using MphRecomp.App;
using SecondHunt.Desktop.Ui;

namespace SecondHunt.Desktop.Screens;

// MAP MAKER Q1: the tool ring. Hold Z (no Ctrl / Alt) and the click tools come up in a ring round the mouse; move toward
// one (it lights up) and let go of Z, or click it, to pick it (MapEditorMenu.Activate, the same as its menu row). Let go
// in the middle: nothing changes. The tool in use has a yellow edge. While the ring is up the world gets no clicks or
// wheel. Same look as the click menu; window pixels, top-left origin. Its tools are the menu's KEYS > THE TOOL RING slots
// (MapEditorMenu.Ring, owner 2026-11-29: "i would like the z ring to be customizable and you can add more tools"); the
// ring grows to fit them.
internal sealed class MapEditorRingView
{
    readonly MapEditorMenu _menu;
    IReadOnlyList<MapEditorMenu.Item> _items = Array.Empty<MapEditorMenu.Item>();
    int _ringVersion = -1;
    bool _open, _wait;                       // _wait: picked with a click, Z still down (no new ring until it's let go)
    float _cx, _cy;
    int _hover = -1;
    float _u = 2, _w = 1920, _h = 1080;      // from the last draw: the scale and the window

    string _key = "";
    TextImage? _image;
    int _version;
    readonly Dictionary<OverlayDrawer, (int Texture, int Version)> _uploaded = new();

    public MapEditorRingView(MapEditorMenu menu)
    {
        _menu = menu;
        Refresh();
    }

    // the menu's ring, again when a slot changed
    void Refresh()
    {
        if (_ringVersion == _menu.RingVersion) return;
        _ringVersion = _menu.RingVersion;
        _items = _menu.Ring;
        _key = "";
    }

    public bool Open => _open;

    public void Forget(OverlayDrawer drawer) => _uploaded.Remove(drawer);

    // a box: its name, at least as wide as the old ring's boxes (JUMP PAD), so the first 12 tools look as they always did
    static float BoxW(MapEditorMenu.Item t, int k) =>
        Math.Max(HudText.Shared.Measure(MapEditorMenu.RingName(t), k), HudText.Shared.Measure("JUMP PAD", k)) + 10 * k;

    // the ring's size: 72 tall as always, and as wide as it needs for the boxes beside the top and bottom ones (which sit
    // centred) to start past them; with the first 12 tools that's the old round ring of 72
    (float Rx, float Ry, float MaxW) Shape(int k)
    {
        float u = k, rx = 72 * u, maxW = 0;
        int n = _items.Count;
        for (int i = 0; i < n; i++)
        {
            float w = BoxW(_items[i], k);
            maxW = Math.Max(maxW, w);
            if (n >= 3 && MathF.Abs(MathF.Sin(i * MathF.Tau / n)) < 0.01f) rx = Math.Max(rx, (w / 2 + 3 * u) / MathF.Sin(MathF.Tau / n));
        }
        return (rx, 72 * u, maxW);
    }

    // once a frame: held = Z down; (x, y) the mouse; true = the ring is up (or just picked): the world doesn't get the mouse
    public bool Update(bool held, float x, float y, bool click)
    {
        if (!_open)
        {
            if (!held) _wait = false;
            if (!held || _wait) return false;
            Refresh();
            if (_items.Count == 0) return false;     // every slot emptied: no ring
            _open = true;
            var (rx, ry, maxW) = Shape((int)_u);
            float ex = rx + Math.Max(75 * _u, maxW + 2 * _u), ey = ry + 12 * _u;
            _cx = Math.Clamp(x, ex, Math.Max(ex, _w - ex));
            _cy = Math.Clamp(y, ey, Math.Max(ey, _h - ey));
        }
        if (held) _hover = Pick(x, y);   // let go: the slice pointed at last frame
        if (click || !held)
        {
            if (_hover >= 0 && _hover < _items.Count) _menu.Activate(_items[_hover]);
            _open = false;
            _wait = held;
        }
        return true;
    }

    // the slice the mouse points into (-1 = still in the middle)
    int Pick(float x, float y)
    {
        float dx = x - _cx, dy = y - _cy;
        if (dx * dx + dy * dy < 16 * _u * 16 * _u) return -1;
        int count = _items.Count;
        if (count == 0) return -1;
        var (rx, ry, _) = Shape((int)_u);
        float a = MathF.Atan2(dy / ry, dx / rx) + MathF.PI / 2;   // 0 = straight up, clockwise (round the oval)
        int n = (int)MathF.Round(a / (MathF.Tau / count));
        return ((n % count) + count) % count;
    }

    static readonly Color Panel = Color.FromArgb(150, 0, 0, 0), Well = Color.FromArgb(150, 0, 0, 0);
    static readonly Color Rust = Color.FromArgb(185, 80, 6), Frame = Color.FromArgb(160, 185, 80, 6);
    static readonly Color Picked = Color.FromArgb(210, 185, 80, 6);
    static readonly Color Label = Color.FromArgb(255, 165, 66), Cream = Color.FromArgb(255, 206, 156), Hint = Color.FromArgb(255, 247, 156);
    static readonly Color Value = Color.White, Off = Color.FromArgb(128, 106, 37);

    public void Draw(OverlayDrawer drawer, int width, int height, float s)
    {
        int k = Math.Max(1, (int)MathF.Round(2 * s));
        (_u, _w, _h) = (k, width, height);
        Refresh();
        if (!_open) return;
        int tool = ((List<MapEditorMenu.Item>)_items).IndexOf(_menu.Tool);
        string key = $"{k}|{_hover}|{tool}|{_ringVersion}|{string.Join(",", _items.Select(t => t.IsEnabled))}";
        if (key != _key || _image == null)
        {
            _key = key;
            _image = Render(k, tool);
            _version++;
        }
        if (!_uploaded.TryGetValue(drawer, out var up) || up.Version != _version)
        {
            int tex = up.Texture;
            OverlayDrawer.Upload(ref tex, _image);
            up = (tex, _version);
            _uploaded[drawer] = up;
        }
        drawer.Draw(up.Texture, MathF.Round(_cx - _image.Width / 2f), MathF.Round(_cy - _image.Height / 2f), _image.Width, _image.Height, width, height);
    }

    // testing (menushot): the ring as it is now, at scale k, nothing pointed at
    internal TextImage Shot(int k)
    {
        Refresh();
        (_u, _hover) = (k, -1);
        return Render(k, ((List<MapEditorMenu.Item>)_items).IndexOf(_menu.Tool));
    }

    TextImage Render(int k, int tool)
    {
        HudText font = HudText.Shared;
        float W(string t) => font.Measure(t, k);
        float u = k, pad = 5 * u, boxH = 13 * u;
        var (rx, ry, maxW) = Shape(k);
        float frame = MathF.Round(1.5f * u), thin = Math.Max(1, MathF.Round(0.75f * u));
        int count = _items.Count;
        int iw = (int)MathF.Ceiling((rx + maxW + pad) * 2), ih = (int)MathF.Ceiling((ry + boxH + pad) * 2);
        float cx = iw / 2f, cy = ih / 2f;
        using var bmp = new Bitmap(iw, ih, PixelFormat.Format32bppArgb);
        using (Graphics g = Gdi.Begin(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            // a dark ring under the boxes, the pointed slice's spoke, a dot in the middle
            using (var ring = new Pen(Panel, boxH + pad)) g.DrawEllipse(ring, cx - rx, cy - ry, rx * 2, ry * 2);
            if (_hover >= 0)
            {
                float a = _hover * MathF.Tau / count - MathF.PI / 2;
                using var spoke = new Pen(Rust, thin * 2);
                g.DrawLine(spoke, cx + MathF.Cos(a) * 9 * u, cy + MathF.Sin(a) * 9 * u, cx + MathF.Cos(a) * (rx - boxH), cy + MathF.Sin(a) * (ry - boxH));
            }
            using (var dot = new SolidBrush(Panel)) g.FillEllipse(dot, cx - 9 * u, cy - 9 * u, 18 * u, 18 * u);
            using (var edge = new Pen(Frame, thin)) g.DrawEllipse(edge, cx - 9 * u, cy - 9 * u, 18 * u, 18 * u);
            g.SmoothingMode = SmoothingMode.None;
            font.Draw(g, "Z", cx - W("Z") / 2, cy - 3.5f * u, Hint, k);
            for (int i = 0; i < count; i++)
            {
                float a = i * MathF.Tau / count - MathF.PI / 2;
                // the boxes reach outward from the ring (left side to the left, right side to the right; top and bottom centred)
                float px = MathF.Cos(a) * rx, side = MathF.Abs(px) < 1 ? -0.5f : px > 0 ? 0 : -1, boxW = BoxW(_items[i], k);
                float bx = MathF.Round(cx + px + side * boxW), by = MathF.Round(cy + MathF.Sin(a) * ry - boxH / 2);
                var box = new RectangleF(bx, by, MathF.Round(boxW), MathF.Round(boxH));
                bool hov = i == _hover, off = !_items[i].IsEnabled;
                Fill(g, box, hov ? Picked : Well);
                Outline(g, box, i == tool ? Hint : Frame, i == tool ? frame : thin);
                string t = MapEditorMenu.RingName(_items[i]);
                font.Draw(g, t, box.X + (box.Width - W(t)) / 2, box.Y + (box.Height - 7 * u) / 2, off ? Off : hov ? Value : i == tool ? Cream : Label, k);
            }
        }
        return Gdi.ToImage(bmp);
    }

    static void Fill(Graphics g, RectangleF r, Color c)
    {
        using var b = new SolidBrush(c);
        g.FillRectangle(b, r);
    }

    static void Outline(Graphics g, RectangleF r, Color c, float t)
    {
        Fill(g, new RectangleF(r.X, r.Y, r.Width, t), c);
        Fill(g, new RectangleF(r.X, r.Bottom - t, r.Width, t), c);
        Fill(g, new RectangleF(r.X, r.Y + t, t, r.Height - t * 2), c);
        Fill(g, new RectangleF(r.Right - t, r.Y + t, t, r.Height - t * 2), c);
    }
}
