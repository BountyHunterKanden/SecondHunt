using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using MphRecomp.App;
using SecondHunt.Desktop.Ui;

namespace SecondHunt.Desktop.Screens;

// MAP MAKER: the picked object's settings, a panel at the top right (MapEditorScreen.PickedProps is the content). Each
// row: its name and value; a setting you can change has the menus' < > arrows (a click steps it), an action row is a
// button (set the landing spot, delete, done). Same look as the click menu (MapEditorMenuView); drawn only while
// something is picked, redrawn when a value changes; window pixels, top-left origin.
internal sealed class MapEditorPropsView
{
    readonly MapEditorScreen _screen;
    readonly List<(RectangleF Rect, int Row, int Dir)> _hits = new();   // Dir 0 = a button
    RectangleF _area;
    (int Row, int Dir) _hover = (-1, 0);

    string _key = "";
    TextImage? _image;
    int _version;
    float _x, _y;
    readonly Dictionary<OverlayDrawer, (int Texture, int Version)> _uploaded = new();

    public MapEditorPropsView(MapEditorScreen screen) => _screen = screen;

    public void Forget(OverlayDrawer drawer) => _uploaded.Remove(drawer);

    // the panel's bottom edge (0 = not shown), for the undo list under it
    public float Bottom => _area.IsEmpty ? 0 : _area.Bottom;

    // true = the mouse is over the panel (the world doesn't get the click)
    public bool Mouse(float x, float y, bool click)
    {
        if (!_screen.HasPicked || !_area.Contains(x, y))
        {
            _hover = (-1, 0);
            return false;
        }
        _hover = (-1, 0);
        foreach ((RectangleF r, int row, int dir) in _hits)
        {
            if (!r.Contains(x, y)) continue;
            _hover = (row, dir);
            if (!click) break;
            if (dir == 0) _screen.PressProp(row);
            else _screen.StepProp(row, dir);
            break;
        }
        return true;
    }

    static readonly Color Panel = Color.FromArgb(150, 0, 0, 0), Well = Color.FromArgb(90, 0, 0, 0);
    static readonly Color Rust = Color.FromArgb(185, 80, 6), Frame = Color.FromArgb(160, 185, 80, 6);
    static readonly Color Hover = Color.FromArgb(80, 185, 80, 6);
    static readonly Color Label = Color.FromArgb(255, 165, 66), Cream = Color.FromArgb(255, 206, 156), Hint = Color.FromArgb(255, 247, 156);
    static readonly Color Value = Color.White, Warn = Color.FromArgb(255, 110, 90), Rule = Color.FromArgb(120, 255, 206, 156);

    // under: where it starts when the bar is two rows (window pixels; 0 = under the one-row bar); above: the status lines'
    // top, which it stays above (rows a little closer together when there are many: the join row, 11-27; 0 = no limit)
    public void Draw(OverlayDrawer drawer, int width, int height, float s, float under = 0, float above = 0)
    {
        if (!_screen.HasPicked)
        {
            _area = RectangleF.Empty;
            _hits.Clear();
            return;
        }
        IReadOnlyList<MapEditorScreen.PropRow> rows = _screen.PickedProps;
        string key = $"{width}x{height}@{s}|{under}|{above}|{_hover}|{_screen.PickedTitle}|" + string.Join(";", rows.Select(r => r.Label + "=" + r.Value));
        if (key != _key || _image == null)
        {
            _key = key;
            _image = Render(rows, width, height, s, under, above);
            _version++;
        }
        if (!_uploaded.TryGetValue(drawer, out var up) || up.Version != _version)
        {
            int tex = up.Texture;
            OverlayDrawer.Upload(ref tex, _image);
            up = (tex, _version);
            _uploaded[drawer] = up;
        }
        drawer.Draw(up.Texture, _x, _y, _image.Width, _image.Height, width, height);
    }

    TextImage Render(IReadOnlyList<MapEditorScreen.PropRow> rows, int width, int height, float s, float under, float above)
    {
        _hits.Clear();
        HudText font = HudText.Shared;
        int k = Math.Max(1, (int)MathF.Round(2 * s));
        float W(string t) => font.Measure(t, k);
        float u = k;
        float pad = 6 * u, rowH = 14 * u, headH = 16 * u, barH = 15 * u;
        float frame = MathF.Round(1.5f * u), thin = Math.Max(1, MathF.Round(0.75f * u));
        float arrowW = 9 * u;
        // as wide as its widest row needs (owner 2026-11-06: values were cut to "..."), up to 60% of the window
        float labelW = 62 * u, valueW = 0, buttonW = 0;
        foreach (MapEditorScreen.PropRow row in rows)
        {
            if (row.Kind == MapEditorScreen.PropKind.Button)
            {
                buttonW = MathF.Max(buttonW, W(Up(row.Label)) + W(Up(row.Value)) + pad * 4);
                continue;
            }
            labelW = MathF.Max(labelW, W(Up(row.Label)) + pad);
            float v = W(Up(row.Value));
            if (row.Kind == MapEditorScreen.PropKind.Step) v += arrowW * 2 + u * 4;
            valueW = MathF.Max(valueW, v);
        }
        float need = pad * 2 + MathF.Max(MathF.Max(labelW + valueW, buttonW), W("PICKED: " + Up(_screen.PickedTitle)));
        float pw = MathF.Min(MathF.Max(MathF.Min(190 * u, width * 0.42f), MathF.Ceiling(need)), width * 0.6f);
        labelW = MathF.Min(labelW, pw * 0.45f);
        // the button rows go last, one under the other
        _x = MathF.Round(width - pw - pad);
        _y = MathF.Round(under > 0 ? under + pad : barH + pad * 2);
        // too tall for the room above the status lines: the rows closer together, down to 10 (the text is 7 high)
        float room = above > 0 ? above - pad - _y : float.MaxValue, rest = pad + headH + pad / 2 + pad * 2;
        if (rows.Count > 0 && rest + rows.Count * rowH > room) rowH = MathF.Max(10 * u, MathF.Floor((room - rest) / rows.Count));
        float ph = rest + rows.Count * rowH;
        _area = new RectangleF(_x, _y, pw, ph);

        int bw = Math.Max(1, (int)MathF.Ceiling(pw)), bh = Math.Max(1, (int)MathF.Ceiling(ph));
        using var bmp = new Bitmap(bw, bh, PixelFormat.Format32bppArgb);
        using (Graphics g = Gdi.Begin(bmp))
        {
            g.SmoothingMode = SmoothingMode.None;
            g.Clear(Color.Transparent);
            var all = new RectangleF(0, 0, pw, ph);
            Fill(g, all, Panel);
            Outline(g, all, Frame, frame);
            var head = new RectangleF(pad, pad, pw - pad * 2, headH);
            Say(g, Fit("PICKED: " + Up(_screen.PickedTitle), head.Width), head.X, head, Cream);
            Fill(g, new RectangleF(pad, head.Bottom, pw - pad * 2, thin), Rule);
            float y = head.Bottom + pad / 2;
            bool buttons = false;
            for (int i = 0; i < rows.Count; i++, y += rowH)
            {
                MapEditorScreen.PropRow row = rows[i];
                var r = new RectangleF(pad, y, pw - pad * 2, rowH);
                if (row.Kind == MapEditorScreen.PropKind.Button)
                {
                    if (!buttons) y += pad / 2;
                    buttons = true;
                    r = Snap(new RectangleF(pad, y + u, pw - pad * 2, rowH - 2 * u));
                    bool hov = _hover == (i, 0);
                    Fill(g, r, hov ? Hover : Well);
                    Outline(g, r, Rust, thin);
                    Say(g, Fit(Up(row.Label), r.Width - W(Up(row.Value)) - pad * 3), r.X + pad, r, hov ? Value : Label);
                    Say(g, Up(row.Value), r.Right - pad - W(Up(row.Value)), r, Hint);
                    _hits.Add((Offset(r), i, 0));
                    continue;
                }
                Say(g, Fit(Up(row.Label), labelW - pad), r.X, r, Label);
                float vx = r.X + labelW, vw = r.Right - vx;
                Color vc = row.Value.Contains("BLOCKED") || row.Value.Contains("TOO FAR") || row.Value.Contains("MISSING") ? Warn : Value;
                if (row.Kind == MapEditorScreen.PropKind.Step)
                {
                    var left = new RectangleF(vx, y, arrowW, rowH);
                    var right = new RectangleF(r.Right - arrowW, y, arrowW, rowH);
                    Arrow(g, left, -1, _hover == (i, -1) ? Value : Rust);
                    Arrow(g, right, 1, _hover == (i, 1) ? Value : Rust);
                    _hits.Add((Offset(left), i, -1));
                    _hits.Add((Offset(right), i, 1));
                    string v = Fit(Up(row.Value), vw - arrowW * 2 - u * 2);
                    Say(g, v, vx + (vw - W(v)) / 2, r, vc);
                }
                else Say(g, Fit(Up(row.Value), vw), vx, r, vc);
            }
        }
        return Gdi.ToImage(bmp);

        void Say(Graphics g, string text, float x, RectangleF row, Color color) =>
            font.Draw(g, text, x, row.Y + (row.Height - 7 * u) / 2, color, k);

        // the text cut to fit the width, with "..." when it's cut
        string Fit(string t, float w)
        {
            if (W(t) <= w) return t;
            while (t.Length > 1 && W(t + "...") > w) t = t[..^1];
            return t + "...";
        }

        void Arrow(Graphics g, RectangleF r, int dir, Color color)
        {
            float h = 6 * u, cx = r.X + r.Width / 2, cy = r.Y + r.Height / 2;
            using var b = new SolidBrush(color);
            g.FillPolygon(b, dir > 0
                ? new[] { new PointF(cx - h / 4, cy - h / 2), new PointF(cx + h / 4, cy), new PointF(cx - h / 4, cy + h / 2) }
                : new[] { new PointF(cx + h / 4, cy - h / 2), new PointF(cx - h / 4, cy), new PointF(cx + h / 4, cy + h / 2) });
        }

        RectangleF Offset(RectangleF r) => new(r.X + _x, r.Y + _y, r.Width, r.Height);
    }

    static RectangleF Snap(RectangleF r) => RectangleF.FromLTRB(MathF.Round(r.Left), MathF.Round(r.Top), MathF.Round(r.Right), MathF.Round(r.Bottom));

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

    static string Up(string t) => t.ToUpperInvariant();
}
