using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using MphRecomp.App;
using SecondHunt.Desktop.Ui;

namespace SecondHunt.Desktop.Screens;

// MAP MAKER Q2: the CHECK list, a panel on the right (F7, MAP SETTINGS > Check, or F5 when the check finds something),
// under the picked object's panel. Errors (red, they stop PLAY) first, then warnings (yellow). A click on a problem with
// a place jumps the camera there (MapEditorScreen.JumpToProblem); Esc hides the list. Long texts wrap. Same look as the
// undo list (MapEditorHistoryView); window pixels, top-left origin.
internal sealed class MapEditorCheckView
{
    const int Shown = 10;                    // the most problems listed at once

    readonly MapEditorScreen _screen;
    readonly List<(RectangleF Rect, int Index)> _hits = new();
    RectangleF _area;
    int _hover = -1;

    string _key = "";
    TextImage? _image;
    int _version;
    float _x, _y;
    readonly Dictionary<OverlayDrawer, (int Texture, int Version)> _uploaded = new();

    public MapEditorCheckView(MapEditorScreen screen) => _screen = screen;

    public float Bottom => _area.IsEmpty ? 0 : _area.Bottom;

    public void Forget(OverlayDrawer drawer) => _uploaded.Remove(drawer);

    // true = the mouse is over the panel (the world doesn't get the click)
    public bool Mouse(float x, float y, bool click)
    {
        _hover = -1;
        if (!_screen.ShowCheck || !_area.Contains(x, y)) return false;
        foreach ((RectangleF r, int index) in _hits)
        {
            if (!r.Contains(x, y)) continue;
            _hover = index;
            if (click)
            {
                if (index < 0) _screen.ShowCheck = false;
                else _screen.JumpToProblem(index);
            }
            break;
        }
        return true;
    }

    static readonly Color Panel = Color.FromArgb(150, 0, 0, 0);
    static readonly Color Frame = Color.FromArgb(160, 185, 80, 6), Hover = Color.FromArgb(80, 185, 80, 6);
    static readonly Color Cream = Color.FromArgb(255, 206, 156), Hint = Color.FromArgb(255, 247, 156);
    static readonly Color Error = Color.FromArgb(255, 96, 80), Warning = Color.FromArgb(255, 222, 90), Good = Color.FromArgb(140, 230, 120);
    static readonly Color Value = Color.White, Off = Color.FromArgb(128, 106, 37), Rule = Color.FromArgb(120, 255, 206, 156);

    public void Draw(OverlayDrawer drawer, int width, int height, float s, float top)
    {
        if (!_screen.ShowCheck)
        {
            _area = RectangleF.Empty;
            _hits.Clear();
            return;
        }
        IReadOnlyList<MapEditorScreen.MapProblem> list = _screen.Problems;
        string key = $"{width}x{height}@{s}|{top}|{_hover}|" + string.Join(";", list.Select(p => (p.Error ? "E" : "W") + p.Text));
        if (key != _key || _image == null)
        {
            _key = key;
            _image = Render(list, width, s, top);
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

    TextImage Render(IReadOnlyList<MapEditorScreen.MapProblem> list, int width, float s, float top)
    {
        _hits.Clear();
        HudText font = HudText.Shared;
        int k = Math.Max(1, (int)MathF.Round(2 * s));
        float W(string t) => font.Measure(t, k);
        float u = k;
        float pad = 6 * u, rowH = 12 * u, headH = 16 * u, barH = 15 * u;
        float frame = MathF.Round(1.5f * u), thin = Math.Max(1, MathF.Round(0.75f * u));
        float pw = MathF.Min(300 * u, width * 0.5f);
        float textW = pw - pad * 3 - W("! ");

        // each problem's wrapped lines
        var rows = new List<(int Index, bool Error, List<string> Lines)>();
        for (int i = 0; i < Math.Min(Shown, list.Count); i++) rows.Add((i, list[i].Error, Wrap(Up(list[i].Text) + (list[i].At == null ? "" : " >"), textW)));
        int lines = rows.Sum(r => r.Lines.Count) + (list.Count > Shown ? 1 : 0) + (list.Count == 0 ? 1 : 0);
        float ph = pad + headH + pad / 2 + lines * rowH + rows.Count * 2 * u + pad + rowH + pad;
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
            int errors = list.Count(p => p.Error), warnings = list.Count - errors;
            Say(g, "MAP CHECK", head.X, head, Cream);
            string count = list.Count == 0 ? "" : $"{errors} ERROR{(errors == 1 ? "" : "S")}  {warnings} WARNING{(warnings == 1 ? "" : "S")}";
            Say(g, count, head.Right - W(count), head, errors > 0 ? Error : Warning);
            Fill(g, new RectangleF(pad, head.Bottom, pw - pad * 2, thin), Rule);
            float y = head.Bottom + pad / 2;
            if (list.Count == 0)
            {
                Say(g, "NO PROBLEMS FOUND: READY TO PLAY", pad, new RectangleF(pad, y, pw, rowH), Good);
                y += rowH;
            }
            foreach ((int index, bool error, List<string> text) in rows)
            {
                var r = Snap(new RectangleF(pad, y, pw - pad * 2, text.Count * rowH + 2 * u));
                bool hov = index == _hover;
                if (hov) Fill(g, r, Hover);
                Color c = error ? Error : Warning;
                Say(g, "!", r.X + 2 * u, new RectangleF(r.X, r.Y, r.Width, rowH), c);
                for (int l = 0; l < text.Count; l++)
                {
                    Say(g, text[l], r.X + 2 * u + W("! ") + pad / 2, new RectangleF(r.X, r.Y + l * rowH, r.Width, rowH), hov ? Value : c);
                }
                _hits.Add((new RectangleF(r.X + _x, r.Y + _y, r.Width, r.Height), index));
                y += r.Height;
            }
            if (list.Count > Shown)
            {
                Say(g, $"... {list.Count - Shown} MORE", pad * 2, new RectangleF(pad, y, pw, rowH), Off);
                y += rowH;
            }
            Fill(g, new RectangleF(pad, y + pad / 2, pw - pad * 2, thin), Rule);
            var foot = new RectangleF(pad, y + pad, pw - pad * 2, rowH);
            Say(g, "CLICK ONE: GO THERE   ESC: HIDE", pad, foot, Hint);
            string close = "CLOSE";
            Say(g, close, foot.Right - W(close), foot, _hover == -2 ? Value : Hint);
            _hits.Add((new RectangleF(foot.Right - W(close) + _x, foot.Y + _y, W(close), rowH), -2));
        }
        return Gdi.ToImage(bmp);

        void Say(Graphics g, string text, float x, RectangleF row, Color color) =>
            font.Draw(g, text, x, row.Y + (row.Height - 7 * u) / 2, color, k);

        List<string> Wrap(string t, float w)
        {
            var result = new List<string>();
            string line = "";
            foreach (string word in t.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                string next = line == "" ? word : line + " " + word;
                if (line != "" && W(next) > w)
                {
                    result.Add(line);
                    line = word;
                }
                else line = next;
            }
            if (line != "") result.Add(line);
            return result;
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
