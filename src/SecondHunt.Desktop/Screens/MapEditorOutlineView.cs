using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using MphRecomp.App;
using SecondHunt.Desktop.Ui;

namespace SecondHunt.Desktop.Screens;

// MAP MAKER survey batch 2: the OBJECT LIST, a panel at the top left under the menu bar (F2, or OBJECTS > Object list).
// A search row (click it and type), then a page of objects: name, layer, where. A click on one flies there and picks it
// (MapEditorScreen.OutlineClick), Shift+click adds it to the picked ones; hidden-layer objects are dim, locked ones' layer red.
// PREV / NEXT turn the pages, CLOSE (or F2) hides it. Same look as the check list (MapEditorCheckView); window pixels.
internal sealed class MapEditorOutlineView
{
    readonly MapEditorScreen _screen;
    readonly List<(RectangleF Rect, int Index)> _hits = new();   // >= 0 an object; -1 search, -2 close, -3 prev, -4 next
    RectangleF _area;
    int _hover = int.MinValue;

    string _key = "";
    TextImage? _image;
    int _version;
    float _x, _y;
    readonly Dictionary<OverlayDrawer, (int Texture, int Version)> _uploaded = new();

    public MapEditorOutlineView(MapEditorScreen screen) => _screen = screen;

    // Shift held (the host sets it each frame): a click on a row adds it to the picked ones
    public bool Shift { get; set; }

    public float Bottom => _area.IsEmpty ? 0 : _area.Bottom;

    public void Forget(OverlayDrawer drawer) => _uploaded.Remove(drawer);

    // true = the mouse is over the panel (the world doesn't get the click)
    public bool Mouse(float x, float y, bool click)
    {
        _hover = int.MinValue;
        if (!_screen.ShowOutline || !_area.Contains(x, y)) return false;
        foreach ((RectangleF r, int index) in _hits)
        {
            if (!r.Contains(x, y)) continue;
            _hover = index;
            if (click)
            {
                if (index >= 0) _screen.OutlineClick(index, Shift);
                else if (index == -1) _screen.StartOutlineSearch();
                else if (index == -2) _screen.ShowOutline = false;
                else if (index == -3) _screen.OutlineTurn(-1);
                else if (index == -4) _screen.OutlineTurn(1);
            }
            break;
        }
        return true;
    }

    static readonly Color Panel = Color.FromArgb(150, 0, 0, 0);
    static readonly Color Frame = Color.FromArgb(160, 185, 80, 6), Hover = Color.FromArgb(80, 185, 80, 6), Picked = Color.FromArgb(70, 255, 247, 120);
    static readonly Color Cream = Color.FromArgb(255, 206, 156), Hint = Color.FromArgb(255, 247, 156);
    static readonly Color Value = Color.White, Off = Color.FromArgb(128, 106, 37), Rule = Color.FromArgb(120, 255, 206, 156), Lock = Color.FromArgb(255, 150, 120);

    public void Draw(OverlayDrawer drawer, int width, int height, float s, float top)
    {
        if (!_screen.ShowOutline)
        {
            _area = RectangleF.Empty;
            _hits.Clear();
            return;
        }
        IReadOnlyList<MapEditorScreen.OutlineRow> rows = _screen.OutlineRows;
        int all = _screen.OutlineAll.Count;
        string key = $"{width}x{height}@{s}|{top}|{_hover}|{_screen.OutlineSearch}|{_screen.OutlineTyping}|{_screen.OutlinePage}/{_screen.OutlinePages}|{all}|"
            + string.Join(";", rows.Select(r => $"{r.Index}{r.Name}{r.Layer}{r.Where}{r.Picked}{r.Hidden}{r.Locked}"));
        if (key != _key || _image == null)
        {
            _key = key;
            _image = Render(rows, all, width, s, top);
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

    TextImage Render(IReadOnlyList<MapEditorScreen.OutlineRow> rows, int all, int width, float s, float top)
    {
        _hits.Clear();
        HudText font = HudText.Shared;
        int k = Math.Max(1, (int)MathF.Round(2 * s));
        float W(string t) => font.Measure(t, k);
        float u = k;
        float pad = 6 * u, rowH = 12 * u, headH = 16 * u, barH = 15 * u;
        float frame = MathF.Round(1.5f * u), thin = Math.Max(1, MathF.Round(0.75f * u));
        float pw = MathF.Min(320 * u, width * 0.5f);
        int lines = Math.Max(1, rows.Count);
        float ph = pad + headH + pad / 2 + rowH + pad / 2 + lines * rowH + pad + rowH + pad;
        _x = pad;
        _y = MathF.Round(top > 0 ? top + pad : barH + pad * 2);
        _area = new RectangleF(_x, _y, pw, ph);

        int bw = Math.Max(1, (int)MathF.Ceiling(pw)), bh = Math.Max(1, (int)MathF.Ceiling(ph));
        using var bmp = new Bitmap(bw, bh, PixelFormat.Format32bppArgb);
        using (Graphics g = Gdi.Begin(bmp))
        {
            g.SmoothingMode = SmoothingMode.None;
            g.Clear(Color.Transparent);
            var box = new RectangleF(0, 0, pw, ph);
            Fill(g, box, Panel);
            Outline(g, box, Frame, frame);
            var head = new RectangleF(pad, pad, pw - pad * 2, headH);
            Say(g, "OBJECT LIST", head.X, head, Cream);
            string count = $"{all} OBJECT{(all == 1 ? "" : "S")}";
            Say(g, count, head.Right - W(count), head, Hint);
            Fill(g, new RectangleF(pad, head.Bottom, pw - pad * 2, thin), Rule);
            // the search row
            float y = head.Bottom + pad / 2;
            var search = Snap(new RectangleF(pad, y, pw - pad * 2, rowH));
            if (_hover == -1 || _screen.OutlineTyping) Fill(g, search, Hover);
            string text = _screen.OutlineTyping ? _screen.OutlineSearch + "_" : _screen.OutlineSearch == "" ? "(CLICK TO SEARCH)" : _screen.OutlineSearch;
            Say(g, "SEARCH:", search.X + 2 * u, search, Cream);
            Say(g, Up(text), search.X + 2 * u + W("SEARCH: "), search, _screen.OutlineTyping ? Value : Hint);
            _hits.Add((Offset(search), -1));
            y = search.Bottom + pad / 2;
            if (rows.Count == 0)
            {
                Say(g, all == 0 && _screen.OutlineSearch == "" ? "NO OBJECTS YET" : "NOTHING MATCHES", pad * 2, new RectangleF(pad, y, pw, rowH), Off);
                y += rowH;
            }
            float layerX = pw * 0.47f, whereX = pw * 0.73f;
            foreach (MapEditorScreen.OutlineRow r in rows)
            {
                var rr = Snap(new RectangleF(pad, y, pw - pad * 2, rowH));
                if (r.Picked) Fill(g, rr, Picked);
                if (_hover == r.Index) Fill(g, rr, Hover);
                Color c = r.Hidden ? Off : _hover == r.Index ? Value : Cream;
                Say(g, Fit(Up(r.Name), layerX - pad * 2 - 2 * u), rr.X + 2 * u, rr, c);
                Say(g, Fit(Up(r.Layer), whereX - layerX - pad), layerX, rr, r.Hidden ? Off : r.Locked ? Lock : Hint);
                Say(g, Fit(r.Where, pw - pad - whereX), whereX, rr, r.Hidden ? Off : Value);
                _hits.Add((Offset(rr), r.Index));
                y += rowH;
            }
            Fill(g, new RectangleF(pad, y + pad / 2, pw - pad * 2, thin), Rule);
            var foot = new RectangleF(pad, y + pad, pw - pad * 2, rowH);
            float fx = pad;
            if (_screen.OutlinePages > 1)
            {
                string prev = "< PREV", next = "NEXT >", page = $"{_screen.OutlinePage + 1}/{_screen.OutlinePages}";
                Say(g, prev, fx, foot, _hover == -3 ? Value : Hint);
                _hits.Add((Offset(new RectangleF(fx, foot.Y, W(prev), rowH)), -3));
                fx += W(prev) + pad;
                Say(g, page, fx, foot, Off);
                fx += W(page) + pad;
                Say(g, next, fx, foot, _hover == -4 ? Value : Hint);
                _hits.Add((Offset(new RectangleF(fx, foot.Y, W(next), rowH)), -4));
            }
            else if (rows.Any(r => r.Hidden || r.Locked)) Say(g, "DIM: HIDDEN LAYER  RED: LOCKED", fx, foot, Hint);
            else Say(g, "CLICK: GO THERE  SHIFT: PICK MORE", fx, foot, Hint);
            string close = "CLOSE";
            Say(g, close, foot.Right - W(close), foot, _hover == -2 ? Value : Hint);
            _hits.Add((Offset(new RectangleF(foot.Right - W(close), foot.Y, W(close), rowH)), -2));
        }
        return Gdi.ToImage(bmp);

        void Say(Graphics g, string text, float x, RectangleF row, Color color) =>
            font.Draw(g, text, x, row.Y + (row.Height - 7 * u) / 2, color, k);

        string Fit(string t, float w)
        {
            if (W(t) <= w) return t;
            while (t.Length > 1 && W(t + ".") > w) t = t[..^1];
            return t + ".";
        }
    }

    RectangleF Offset(RectangleF r) => new(r.X + _x, r.Y + _y, r.Width, r.Height);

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
