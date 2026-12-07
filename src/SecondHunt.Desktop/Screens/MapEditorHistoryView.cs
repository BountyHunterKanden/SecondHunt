using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using MphRecomp.App;
using SecondHunt.Desktop.Ui;

namespace SecondHunt.Desktop.Screens;

// MAP MAKER Q1: the undo list, a panel on the right (Ctrl+H or FILE & PLAY shows / hides it), under the picked object's
// panel when one is up. START, then every step by name (oldest first); the steps undone show greyed under the current one.
// A click on a step jumps the map back (or forward) to just after it (MapEditorScreen.JumpHistory). A long list shows the
// rows round the current step. Same look as the props panel (MapEditorPropsView); window pixels, top-left origin.
internal sealed class MapEditorHistoryView
{
    const int Rows = 16;                     // the most rows shown at once

    readonly MapEditorScreen _screen;
    readonly List<(RectangleF Rect, int Step)> _hits = new();
    RectangleF _area;
    int _hover = -1;

    string _key = "";
    TextImage? _image;
    int _version;
    float _x, _y;
    readonly Dictionary<OverlayDrawer, (int Texture, int Version)> _uploaded = new();

    public MapEditorHistoryView(MapEditorScreen screen) => _screen = screen;

    public void Forget(OverlayDrawer drawer) => _uploaded.Remove(drawer);

    // true = the mouse is over the panel (the world doesn't get the click)
    public bool Mouse(float x, float y, bool click)
    {
        _hover = -1;
        if (!_screen.ShowHistory || !_area.Contains(x, y)) return false;
        foreach ((RectangleF r, int step) in _hits)
        {
            if (!r.Contains(x, y)) continue;
            _hover = step;
            if (click) _screen.JumpHistory(step);
            break;
        }
        return true;
    }

    static readonly Color Panel = Color.FromArgb(150, 0, 0, 0), Well = Color.FromArgb(90, 0, 0, 0);
    static readonly Color Rust = Color.FromArgb(185, 80, 6), Frame = Color.FromArgb(160, 185, 80, 6);
    static readonly Color Picked = Color.FromArgb(175, 185, 80, 6), Hover = Color.FromArgb(80, 185, 80, 6);
    static readonly Color Label = Color.FromArgb(255, 165, 66), Cream = Color.FromArgb(255, 206, 156), Hint = Color.FromArgb(255, 247, 156);
    static readonly Color Value = Color.White, Off = Color.FromArgb(128, 106, 37), Rule = Color.FromArgb(120, 255, 206, 156);

    // top = where the panel starts (under the props panel when that's up)
    public void Draw(OverlayDrawer drawer, int width, int height, float s, float top)
    {
        if (!_screen.ShowHistory)
        {
            _area = RectangleF.Empty;
            _hits.Clear();
            return;
        }
        IReadOnlyList<string> done = _screen.HistoryDone, undone = _screen.HistoryUndone;
        int total = done.Count + undone.Count, at = done.Count;
        int first = Math.Clamp(at - Rows / 2, 0, Math.Max(0, total + 1 - Rows));
        int last = Math.Min(total, first + Rows - 1);
        var rows = new List<(int Step, string Name)>();
        for (int i = first; i <= last; i++) rows.Add((i, i == 0 ? "start" : i <= at ? done[i - 1] : undone[i - at - 1]));
        string key = $"{width}x{height}@{s}|{top}|{_hover}|{at}|{total}|{first}|" + string.Join(";", rows.Select(r => r.Name));
        if (key != _key || _image == null)
        {
            _key = key;
            _image = Render(rows, at, first > 0, last < total, width, s, top);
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

    TextImage Render(List<(int Step, string Name)> rows, int at, bool more, bool less, int width, float s, float top)
    {
        _hits.Clear();
        HudText font = HudText.Shared;
        int k = Math.Max(1, (int)MathF.Round(2 * s));
        float W(string t) => font.Measure(t, k);
        float u = k;
        float pad = 6 * u, rowH = 12 * u, headH = 16 * u, barH = 15 * u;
        float frame = MathF.Round(1.5f * u), thin = Math.Max(1, MathF.Round(0.75f * u));
        float pw = MathF.Min(190 * u, width * 0.42f);
        float ph = pad + headH + pad / 2 + (rows.Count + (more ? 1 : 0) + (less ? 1 : 0)) * rowH + pad + rowH + pad;
        _x = MathF.Round(width - pw - pad);
        _y = MathF.Round(top > 0 ? top + pad : barH + pad * 2);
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
            Say(g, "UNDO LIST", head.X, head, Cream);
            Say(g, "CTRL+H", head.Right - W("CTRL+H"), head, Hint);
            Fill(g, new RectangleF(pad, head.Bottom, pw - pad * 2, thin), Rule);
            float y = head.Bottom + pad / 2;
            if (more)
            {
                Say(g, "...", pad * 2, new RectangleF(pad, y, pw, rowH), Off);
                y += rowH;
            }
            foreach ((int step, string name) in rows)
            {
                var r = Snap(new RectangleF(pad, y, pw - pad * 2, rowH));
                bool now = step == at, hov = step == _hover;
                if (now) Fill(g, r, Picked);
                else if (hov) Fill(g, r, Hover);
                string n = step == 0 ? "" : step.ToString();
                Say(g, n, r.X + 2 * u + W("000") - W(n), r, now ? Value : step > at ? Off : Label);
                Color c = now || hov ? Value : step > at ? Off : Cream;
                Say(g, Fit(Up(name), r.Width - W("000") - pad * 2), r.X + W("000") + pad, r, c);
                _hits.Add((new RectangleF(r.X + _x, r.Y + _y, r.Width, r.Height), step));
                y += rowH;
            }
            if (less)
            {
                Say(g, "...", pad * 2, new RectangleF(pad, y, pw, rowH), Off);
                y += rowH;
            }
            Fill(g, new RectangleF(pad, y + pad / 2, pw - pad * 2, thin), Rule);
            Say(g, Fit("CLICK A STEP: THE MAP GOES BACK TO IT", pw - pad * 2), pad, new RectangleF(pad, y + pad, pw, rowH), Hint);
        }
        return Gdi.ToImage(bmp);

        void Say(Graphics g, string text, float x, RectangleF row, Color color) =>
            font.Draw(g, text, x, row.Y + (row.Height - 7 * u) / 2, color, k);

        string Fit(string t, float w)
        {
            if (W(t) <= w) return t;
            while (t.Length > 1 && W(t + "...") > w) t = t[..^1];
            return t + "...";
        }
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
