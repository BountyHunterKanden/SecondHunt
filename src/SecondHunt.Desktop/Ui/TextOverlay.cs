using System.Drawing;

namespace SecondHunt.Desktop.Ui;

// A line or block of text over a screen, as the Android app's TextViews over its GLSurfaceView: the status line (white
// with a shadow, top left), the centred panel (monospace on a dark box: game over, match results) and the notes (a dark
// strip, bottom). Set from the screens' sinks; drawn with whichever context's OverlayDrawer is current (each context
// gets its own copy of the picture).
internal sealed class TextOverlay
{
    public enum Kind { Status, Panel }

    readonly Kind _kind;
    readonly object _gate = new();
    string _text = "";
    int _version;
    TextImage? _image;
    int _imageVersion = -1;
    float _imageScale, _imageMaxW;
    string _shown = "";   // the text as drawn (wrapped to the width it was given)
    readonly Dictionary<OverlayDrawer, (int Texture, int Version)> _uploaded = new();

    public TextOverlay(Kind kind)
    {
        _kind = kind;
    }

    public void Set(string text)
    {
        lock (_gate)
        {
            if (text == _text) return;
            _text = text;
            _version++;
        }
    }

    // a context went away: its pictures with it
    public void Forget(OverlayDrawer drawer) => _uploaded.Remove(drawer);

    // area: x, y, width, height of the region to place it in (window pixels); s: the window's scale against 720p;
    // maxWidth (a note): wider lines wrap at their gaps so the picture stays that narrow (0 = as wide as its lines)
    public void Draw(OverlayDrawer drawer, float x, float y, int width, int height, float s, bool center, float maxWidth = 0,
        bool right = false, bool bottom = false)
    {
        string text;
        int version;
        lock (_gate)
        {
            text = _text;
            version = _version;
        }
        if (text.Length == 0) return;
        if (_image == null || _imageVersion != version || _imageScale != s || _imageMaxW != maxWidth)
        {
            _image = Render(text, s, maxWidth);
            _imageVersion = version;
            _imageScale = s;
            _imageMaxW = maxWidth;
        }
        int stamp = HashCode.Combine(version, s, maxWidth);
        if (!_uploaded.TryGetValue(drawer, out var up) || up.Version != stamp)
        {
            int tex = up.Texture;
            OverlayDrawer.Upload(ref tex, _image);
            _uploaded[drawer] = (tex, stamp);
            up = (tex, stamp);
        }
        float w = _image.Width, h = _image.Height;
        float px = center ? x + (width - x - w) / 2 : right ? x - w : x, py = center ? (height - h) / 2 : bottom ? y - h : y;
        if (!center && !bottom) py = Math.Min(py, height - h - 8 * s); // a taller (several-line) note grows upwards, never off the window
        drawer.Draw(up.Texture, px, py, w, h, width, height);
        _drawn = (px, py, w, h, s);
    }

    // a line in a corner of the window (FPS COUNTER). box: the opacity in percent of a dark box behind it, 0 = none;
    // up: how far above the bottom edge it stays
    public void DrawCorner(OverlayDrawer drawer, int width, int height, float s, bool right, bool bottom, int box, float up = 0)
    {
        lock (_gate)
        {
            if (_boxPct != box) _version++;
            _boxPct = box;
        }
        // (the box keeps clear of the window's edges; without one the text's own margins do that)
        float gap = box > 0 ? 8 * s : 0;
        Draw(drawer, right ? width - gap : gap, bottom ? height - gap - up : gap, width, height, s, center: false, right: right, bottom: bottom);
        CornerHeight = box > 0 ? gap + _drawn.H : _drawn.H - (int)(12 * s) * 2;
    }

    int _boxPct;
    public float CornerHeight { get; private set; } // what a line under it at the top left leaves free

    (float X, float Y, float W, float H, float S) _drawn; // where the last Draw put the picture (window pixels)

    // the top of the picture where it was last drawn (window pixels; 0 before the first draw)
    public float Top => _drawn.H > 0 ? _drawn.Y : 0;

    // the panel's line under window pixel (x, y) where it was last drawn, with the text it shows; null off its text
    public (string Text, int Line)? LineAt(float x, float y)
    {
        string text = _shown;
        var (px, py, w, h, s) = _drawn;
        float padY = _kind == Kind.Panel ? (int)(27 * s) : (int)(12 * s);
        int lines = text.Split('\n').Length;
        float lineHeight = (h - padY * 2 - 4) / Math.Max(1, lines);
        if (text.Length == 0 || x < px || x >= px + w || y < py + padY || lineHeight <= 0) return null;
        int line = (int)((y - py - padY) / lineHeight);
        return line < lines ? (text, line) : null;
    }

    TextImage Render(string text, float s, float maxWidth)
    {
        _shown = text;
        if (_kind == Kind.Panel)
        {
            using var font = new Font("Consolas", 22 * s, FontStyle.Regular, GraphicsUnit.Pixel);
            return Gdi.Text(text, font, Color.FromArgb(200, 255, 220), Color.FromArgb(215, 4, 18, 24),
                (int)(36 * s), (int)(27 * s), shadow: false);
        }
        using var small = new Font("Segoe UI", 16 * s, FontStyle.Regular, GraphicsUnit.Pixel);
        if (_boxPct > 0)
            return Gdi.Text(text, small, Color.White, Color.FromArgb(_boxPct * 255 / 100, 0, 0, 0), (int)(10 * s), (int)(5 * s), shadow: true);
        if (maxWidth > 0) _shown = text = Wrap(text, small, maxWidth - (int)(18 * s) * 2 - 8);
        return Gdi.Text(text, small, Color.White, null, (int)(18 * s), (int)(12 * s), shadow: true);
    }

    // each line no wider than w: broken at its wide gaps (three spaces, between the status line's parts) first, then at
    // single spaces when one part alone is too wide
    static string Wrap(string text, Font font, float w)
    {
        using var probe = new Bitmap(1, 1);
        using Graphics g = Graphics.FromImage(probe);
        float Width(string t) => g.MeasureString(t, font, int.MaxValue, StringFormat.GenericTypographic).Width;
        var lines = new List<string>();
        void Pack(IEnumerable<string> pieces, string gap)
        {
            string line = "";
            foreach (string piece in pieces)
            {
                string joined = line.Length == 0 ? piece : line + gap + piece;
                if (line.Length == 0 || Width(joined) <= w)
                {
                    line = joined;
                    continue;
                }
                lines.Add(line);
                line = piece;
            }
            if (line.Length > 0) lines.Add(line);
        }
        foreach (string line in text.Split('\n'))
        {
            if (Width(line) <= w)
            {
                lines.Add(line);
                continue;
            }
            var parts = new List<string>();
            foreach (string part in line.Split("   ", StringSplitOptions.RemoveEmptyEntries).Select(p => p.Trim()).Where(p => p.Length > 0))
            {
                if (Width(part) <= w) parts.Add(part);
                else
                {
                    int before = lines.Count;
                    Pack(part.Split(' ', StringSplitOptions.RemoveEmptyEntries), " ");
                    parts.AddRange(lines.GetRange(before, lines.Count - before));
                    lines.RemoveRange(before, lines.Count - before);
                }
            }
            Pack(parts, "   ");
        }
        return string.Join("\n", lines);
    }
}
