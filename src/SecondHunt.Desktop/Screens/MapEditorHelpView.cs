using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using MphRecomp.App;
using SecondHunt.Desktop.Ui;

namespace SecondHunt.Desktop.Screens;

// MAP MAKER Q10: the "?" sheet, every key at once (MapEditorScreen.HelpSheet, the groups of docs/MAP_EDITOR.md 6.4) over
// a dimmed window, in as many columns as fit; the text gets smaller until all of it fits. ? again, Esc or a click closes
// it. Same colours as the other editor panels; window pixels, top-left origin.
internal sealed class MapEditorHelpView
{
    readonly MapEditorScreen _screen;

    string _key = "";
    TextImage? _image;
    int _version;
    readonly Dictionary<OverlayDrawer, (int Texture, int Version)> _uploaded = new();

    public MapEditorHelpView(MapEditorScreen screen) => _screen = screen;

    public void Forget(OverlayDrawer drawer) => _uploaded.Remove(drawer);

    // true = the sheet is up (it takes every click: a click closes it)
    public bool Mouse(float x, float y, bool click)
    {
        if (!_screen.ShowHelp) return false;
        if (click) _screen.ShowHelp = false;
        return true;
    }

    static readonly Color Dim = Color.FromArgb(205, 0, 0, 0), Frame = Color.FromArgb(160, 185, 80, 6);
    static readonly Color Label = Color.FromArgb(255, 165, 66), Cream = Color.FromArgb(255, 206, 156), Hint = Color.FromArgb(255, 247, 156);
    static readonly Color Value = Color.White, Rule = Color.FromArgb(120, 255, 206, 156);

    // statusTop: where the editor's status lines start (window pixels, 0 = not known): the sheet stops above them, as they
    // wrap to 3-4 rows when an area is picked (owner 2026-11-30: "key screen now overlaps with the status lines below")
    public void Draw(OverlayDrawer drawer, int width, int height, float s, float statusTop = 0)
    {
        if (!_screen.ShowHelp) return;
        int clear = (int)MathF.Ceiling(height - statusTop);
        string key = $"{width}x{height}@{s}/{clear}";
        if (key != _key || _image == null)
        {
            _key = key;
            _image = Render(width, height, s, statusTop);
            _version++;
        }
        if (!_uploaded.TryGetValue(drawer, out var up) || up.Version != _version)
        {
            int tex = up.Texture;
            OverlayDrawer.Upload(ref tex, _image);
            up = (tex, _version);
            _uploaded[drawer] = up;
        }
        drawer.Draw(up.Texture, 0, 0, _image.Width, _image.Height, width, height);
    }

    // one line of the sheet: a group's title, or a key and what it does
    readonly record struct Line(string? Group, string Keys, string What);

    // a description wider than WrapChars letters goes on under itself (a row with no key), so one long line doesn't make
    // every column wider and the text smaller (owner 2026-11-26: "the all keys menu is now really small"). Render narrows
    // the wrap (down to MinWrapChars) when that lets one more column fit across, so longer key names don't shrink the text
    // either (owner 2026-11-29: "the all keys screen is back to looking like this")
    const int WrapChars = 42, MinWrapChars = 28;

    List<Line> Lines(HudText font, int k, float cap)
    {
        var lines = new List<Line>();
        foreach ((string group, (string Keys, string What)[] rows) in _screen.HelpRows)
        {
            lines.Add(new Line(group, "", ""));
            foreach ((string keys, string what) in rows)
            {
                string key = keys.ToUpperInvariant(), line = "";
                foreach (string word in what.ToUpperInvariant().Split(' '))
                {
                    string joined = line.Length == 0 ? word : line + " " + word;
                    if (line.Length > 0 && font.Measure(joined, k) > cap)
                    {
                        lines.Add(new Line(null, key, line));
                        key = "";
                        line = word;
                    }
                    else line = joined;
                }
                lines.Add(new Line(null, key, line));
            }
        }
        return lines;
    }

    // the lines in columns: a group's title never ends a column, and a gap row parts groups in one column
    static List<List<Line>> Columns(List<Line> lines, int perColumn)
    {
        var cols = new List<List<Line>> { new() };
        for (int i = 0; i < lines.Count; i++)
        {
            Line l = lines[i];
            List<Line> col = cols[^1];
            int more = 0, from = l.Group != null ? i + 1 : i;   // a key's wrapped description rows stay with it (a title's first key's too)
            while (from + 1 + more < lines.Count && lines[from + 1 + more] is { Group: null, Keys.Length: 0 }) more++;
            int need = l.Group != null ? (col.Count > 0 ? 3 : 2) + more : l.Keys.Length == 0 ? 0 : 1 + more;     // a title takes its first row along (and a gap)
            if (col.Count + need > perColumn && col.Count > 0)
            {
                col = new List<Line>();
                cols.Add(col);
            }
            if (l.Group != null && col.Count > 0) col.Add(new Line("", "", ""));
            col.Add(l);
        }
        return cols;
    }

    internal TextImage Render(int width, int height, float s, float statusTop = 0)   // (also MapEditorMenuView.Shot: the test menushot)
    {
        HudText font = HudText.Shared;
        int k = Math.Max(1, (int)MathF.Round(2 * s));
        List<Line> lines = new();
        float u = 0, pad = 0, rowH = 0, headH = 0, keyW = 0, whatW = 0, colW = 0;
        List<List<Line>> cols = new();
        // the biggest text whose columns fit between the header and the status lines (kept clear) and across the window;
        // at each size, the widest description wrap (WrapChars .. MinWrapChars) that fits the fewest columns; at the size
        // picked, as many columns as fit across, so they come out short and even
        float bottom = statusTop > 0 && statusTop < height ? Math.Max(64 * s, height - statusTop + 6 * s) : 64 * s;
        int across = 1;
        for (; k >= 1; k--)
        {
            u = k;
            pad = 8 * u; rowH = 10 * u; headH = 18 * u;
            int perColumn = Math.Max(4, (int)((height - bottom - pad * 2 - headH) / rowH));
            float full = font.Measure(new string('M', WrapChars), k), least = font.Measure(new string('M', MinWrapChars), k);
            keyW = Lines(font, k, full).Max(l => font.Measure(l.Keys, k));     // (wrapping never changes the keys)
            bool fits = false;
            for (int n = 1; ; n++)
            {
                float room = width / (float)n - pad * 2 - keyW - pad;       // a description's width with n columns across
                if (room < least && n > 1) break;
                lines = Lines(font, k, Math.Clamp(room, least, full));
                whatW = lines.Max(l => l.Group != null ? font.Measure(l.Group, k) - keyW - pad : font.Measure(l.What, k));
                colW = keyW + pad + whatW;
                across = Math.Max(1, (int)(width / (colW + pad * 2)));
                cols = Columns(lines, perColumn);
                if (cols.Count <= across) { fits = true; break; }
            }
            if (!fits && k > 1) continue;
            int rows = lines.Count + lines.Count(l => l.Group != null);     // with the gap rows
            for (int c = cols.Count + 1; c <= across; c++)
            {
                List<List<Line>> more = Columns(lines, Math.Max(4, rows / c + 2));
                if (more.Count > across) break;
                cols = more;
            }
            break;
        }
        int bw = Math.Max(1, width), bh = Math.Max(1, height);
        using var bmp = new Bitmap(bw, bh, PixelFormat.Format32bppArgb);
        using (Graphics g = Gdi.Begin(bmp))
        {
            g.SmoothingMode = SmoothingMode.None;
            g.Clear(Dim);
            float thin = Math.Max(1, MathF.Round(0.75f * u)), frame = MathF.Round(1.5f * u);
            float total = cols.Count * colW + (cols.Count - 1) * pad * 2;
            float x0 = MathF.Round(Math.Max(pad, (width - total) / 2));
            Say(g, "ALL THE KEYS", pad, pad, Cream);
            string close = "? / ESC / CLICK: CLOSE      F1: THE MENU, EVERY TOOL BY NAME";
            Say(g, close, width - pad - font.Measure(close, k), pad, Hint);
            Fill(g, new RectangleF(pad, pad + headH - frame, width - pad * 2, thin), Rule);
            float top = pad + headH + pad / 2;
            for (int c = 0; c < cols.Count; c++)
            {
                float x = x0 + c * (colW + pad * 2), y = top;
                foreach (Line l in cols[c])
                {
                    if (l.Group is { Length: > 0 } group) Say(g, group, x, y, Label);
                    else if (l.Group == null)
                    {
                        Say(g, l.Keys, x + keyW - font.Measure(l.Keys, k), y, Hint);
                        Say(g, l.What, x + keyW + pad, y, Value);
                    }
                    y += rowH;
                }
            }
        }
        return Gdi.ToImage(bmp);

        void Say(Graphics g, string text, float x, float y, Color color) => font.Draw(g, text, x, y, color, k);
    }

    static void Fill(Graphics g, RectangleF r, Color c)
    {
        using var b = new SolidBrush(c);
        g.FillRectangle(b, r);
    }
}
