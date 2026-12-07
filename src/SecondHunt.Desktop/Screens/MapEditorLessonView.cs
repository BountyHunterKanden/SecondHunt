using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using MphRecomp.App;
using SecondHunt.Desktop.Ui;

namespace SecondHunt.Desktop.Screens;

// MAP MAKER Q10: the first-run lesson, a panel at the bottom left over the status lines. LESSON n / 10, the step's title
// and what to do, a box per step (filled when done), then BACK / NEXT (SKIP while the step isn't done) / CLOSE. Doing the
// step marks it done; it stays shown until NEXT (MapEditorScreen.LessonEvent; owner 2026-11-26). Same look as the undo list (MapEditorHistoryView); window pixels, top-left origin.
internal sealed class MapEditorLessonView
{
    readonly MapEditorScreen _screen;
    readonly List<(RectangleF Rect, int Button)> _hits = new();    // 0 back, 1 next, 2 close
    RectangleF _area;
    int _hover = -1;

    string _key = "";
    TextImage? _image;
    int _version;
    float _x, _y;
    readonly Dictionary<OverlayDrawer, (int Texture, int Version)> _uploaded = new();

    public MapEditorLessonView(MapEditorScreen screen) => _screen = screen;

    public void Forget(OverlayDrawer drawer) => _uploaded.Remove(drawer);

    // true = the mouse is over the panel (the world doesn't get the click)
    public bool Mouse(float x, float y, bool click)
    {
        _hover = -1;
        if (!_screen.LessonShown || !_area.Contains(x, y)) return false;
        foreach ((RectangleF r, int b) in _hits)
        {
            if (!r.Contains(x, y)) continue;
            _hover = b;
            if (click)
            {
                if (b == 0) _screen.LessonBack();
                else if (b == 1) _screen.LessonNext();
                else _screen.LessonClose();
            }
            break;
        }
        return true;
    }

    static readonly Color Panel = Color.FromArgb(170, 0, 0, 0), Frame = Color.FromArgb(160, 185, 80, 6);
    static readonly Color Picked = Color.FromArgb(175, 185, 80, 6), Hover = Color.FromArgb(80, 185, 80, 6), Button = Color.FromArgb(60, 185, 80, 6);
    static readonly Color Label = Color.FromArgb(255, 165, 66), Cream = Color.FromArgb(255, 206, 156), Hint = Color.FromArgb(255, 247, 156);
    static readonly Color Value = Color.White, Off = Color.FromArgb(128, 106, 37), Rule = Color.FromArgb(120, 255, 206, 156);

    public void Draw(OverlayDrawer drawer, int width, int height, float s, float statusTop = 0)
    {
        if (!_screen.LessonShown)
        {
            _area = RectangleF.Empty;
            _hits.Clear();
            return;
        }
        int at = _screen.LessonStepIndex, n = _screen.LessonCount;
        string done = string.Concat(Enumerable.Range(0, n).Select(i => _screen.LessonDone(i) ? '1' : '0'));
        float above = MathF.Round(statusTop > 0 ? Math.Min(height - 88 * s, statusTop - 4 * s) : height - 88 * s);   // over the status note and lines
        string key = $"{width}x{height}@{s}|{_hover}|{at}|{done}|{above}";
        if (key != _key || _image == null)
        {
            _key = key;
            _image = Render(at, n, width, height, s, above);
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

    TextImage Render(int at, int n, int width, int height, float s, float above)
    {
        _hits.Clear();
        HudText font = HudText.Shared;
        int k = Math.Max(1, (int)MathF.Round(2 * s));
        float W(string t) => font.Measure(t, k);
        float u = k;
        float pad = 6 * u, rowH = 12 * u, headH = 16 * u, boxH = 7 * u;
        float frame = MathF.Round(1.5f * u), thin = Math.Max(1, MathF.Round(0.75f * u));
        float pw = MathF.Round(MathF.Min(260 * u, width * 0.5f));
        bool end = at >= n;
        List<string> lines = Wrap(_screen.LessonText.ToUpperInvariant(), pw - pad * 2, W);
        float ph = pad + headH + pad / 2 + rowH + lines.Count * rowH + pad / 2 + boxH + pad + rowH + 2 * u + pad;
        _x = pad;
        _y = MathF.Round(above - ph);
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
            Say(g, end ? "LESSON DONE" : $"LESSON {at + 1} / {n}", head.X, head, Cream);
            Say(g, "? ALL THE KEYS", head.Right - W("? ALL THE KEYS"), head, Hint);
            Fill(g, new RectangleF(pad, head.Bottom, pw - pad * 2, thin), Rule);
            float y = head.Bottom + pad / 2;
            Say(g, _screen.LessonTitle, pad, new RectangleF(pad, y, pw, rowH), Label);
            // the step's check box: filled with a tick once it's done; NEXT still moves on (owner 2026-11-26)
            if (!end)
            {
                float cb = MathF.Round(rowH - 3 * u);
                var box = Snap(new RectangleF(pw - pad - cb, y + (rowH - cb) / 2, cb, cb));
                bool ticked = _screen.LessonDone(at);
                if (ticked) Fill(g, box, Picked);
                Outline(g, box, ticked ? Hint : Frame, thin);
                if (ticked)
                {
                    using var pen = new Pen(Value, Math.Max(1, MathF.Round(1.25f * u)));
                    g.DrawLines(pen, new[]
                    {
                        new PointF(box.X + box.Width * 0.22f, box.Y + box.Height * 0.52f),
                        new PointF(box.X + box.Width * 0.42f, box.Y + box.Height * 0.74f),
                        new PointF(box.X + box.Width * 0.80f, box.Y + box.Height * 0.28f),
                    });
                }
                string doneText = ticked ? "DONE" : "";
                if (ticked) Say(g, doneText, box.X - 3 * u - W(doneText), new RectangleF(pad, y, pw, rowH), Hint);
            }
            y += rowH;
            foreach (string line in lines)
            {
                Say(g, line, pad, new RectangleF(pad, y, pw, rowH), Value);
                y += rowH;
            }
            y += pad / 2;
            // a box per step: filled = done, framed brighter = the one shown
            float gap = 2 * u, bx = (pw - pad * 2 - gap * (n - 1)) / n;
            for (int i = 0; i < n; i++)
            {
                var r = Snap(new RectangleF(pad + i * (bx + gap), y, bx, boxH));
                Fill(g, r, _screen.LessonDone(i) ? Picked : Button);
                if (i == at) Outline(g, r, Hint, thin);
            }
            y += boxH + pad;
            // the buttons along the bottom
            float bwid = (pw - pad * 2 - 2 * gap) / 3;
            string[] names = { "BACK", end ? "FINISH" : _screen.LessonDone(at) ? "NEXT" : "NEXT (SKIP)", "CLOSE" };
            for (int b = 0; b < 3; b++)
            {
                var r = Snap(new RectangleF(pad + b * (bwid + gap), y, bwid, rowH + 2 * u));
                bool off = b == 0 && at <= 0;
                Fill(g, r, _hover == b && !off ? Hover : Button);
                Outline(g, r, Frame, thin);
                Say(g, names[b], r.X + (r.Width - W(names[b])) / 2, r, off ? Off : b == 1 ? Value : Cream);
                if (!off) _hits.Add((new RectangleF(r.X + _x, r.Y + _y, r.Width, r.Height), b));
            }
        }
        return Gdi.ToImage(bmp);

        void Say(Graphics g, string text, float x, RectangleF row, Color color) =>
            font.Draw(g, text, x, row.Y + (row.Height - 7 * u) / 2, color, k);
    }

    // the words in lines no wider than w
    static List<string> Wrap(string text, float w, Func<string, float> measure)
    {
        var lines = new List<string>();
        string line = "";
        foreach (string word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            string tryLine = line.Length == 0 ? word : line + " " + word;
            if (line.Length > 0 && measure(tryLine) > w)
            {
                lines.Add(line);
                line = word;
            }
            else line = tryLine;
        }
        if (line.Length > 0) lines.Add(line);
        return lines;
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
}
