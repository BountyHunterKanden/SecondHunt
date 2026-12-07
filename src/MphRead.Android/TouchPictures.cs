using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.RegularExpressions;
using Android.Graphics;
using Path = Android.Graphics.Path;

// The touch buttons' PICTURES (owner 2026-11-29: "id also like some candidates for picture variations of the touch
// buttons for touch layout for an option to switch between words or pictures ... they should be solid white or gray
// icons or pictures depicting the action like other modern mobile shooters have"). EDIT TOUCH LAYOUT's WORDS / PICTURES
// switch (RecompSettings.TouchPictures) has MatchTouchOverlay and TouchLayoutEditor draw these instead of the words.
//
// The owner's picks from the candidates page (2026-11-29): FIRE A,
// JUMP C, MORPH A, MISSILE A, WEAPON A, ZOOM A, OMEGA B, PAUSE B, LASER C, SPIDER A, TALK A, CHAT A, VISOR A, SCAN A,
// MAP B, DRONE RECALL A, YES B, NO B, OK A. Each is that page's SVG, shape for shape, on its 48-unit grid: the ink is
// white, and the page's dark marks (#0c0e10) are cut out of it, so the button's glass shows through. MORPH is the
// import menu's ball exactly (MphRecomp.App Frontend/ImportCardPictures.cs Ball) and SPIDER is that ball ringed with
// dots; OMEGA is the Omega Cannon's own 15x15 weapon icon symbol, pixel for pixel. The drone's BURST and RISE use FIRE's
// and JUMP's pictures. A label with no picture (MISSILE's POWER BEAM) keeps its words.
//
// Each picture is baked once per size into a white bitmap (and a soft shadow, as the words' shadow) and drawn with the
// button's opacity.
namespace MphRecomp.App;

internal static class TouchPictures
{
    // a picture: its view box (x, y, size; the page's viewBox) and how to draw it there
    sealed record Picture(float X, float Y, float Size, Action<Pen> Draw, bool Pixels = false);

    // what a button's label (as the overlay picks it: Label, DroneLabel, OkLabel, YesNoLabel, SPIDER ON) shows
    static readonly Dictionary<string, string> s_alias = new()
    {
        ["BURST"] = "FIRE", ["RISE"] = "JUMP", ["SPIDER\nON"] = "SPIDER", // (the SPIDER toggle stays lit while on)
    };

    public static bool Has(string label) => s_pictures.ContainsKey(s_alias.GetValueOrDefault(label, label));

    // draws the label's picture centred on a button of radius r; false = it has none (draw the words)
    public static bool Draw(Canvas canvas, string label, float cx, float cy, float r, int alpha, float dp)
    {
        string key = s_alias.GetValueOrDefault(label, label);
        if (!s_pictures.ContainsKey(key)) return false;
        // the page's 42 px picture on a 72 px button
        int n = Math.Max(8, (int)MathF.Round(r * 2 * 42f / 72f));
        (Bitmap ink, Bitmap shadow, int sx, int sy) = Baked(key, n, dp);
        float x = MathF.Round(cx - n / 2f), y = MathF.Round(cy - n / 2f);
        s_shadowPaint.Alpha = alpha * 170 / 255;
        canvas.DrawBitmap(shadow, x + sx, y + sy + dp, s_shadowPaint);
        s_inkPaint.Alpha = alpha;
        canvas.DrawBitmap(ink, x, y, s_inkPaint);
        return true;
    }

    static readonly Paint s_inkPaint = new() { FilterBitmap = true };
    static readonly Paint s_shadowPaint = new() { FilterBitmap = true, Color = Color.Black };
    static readonly Dictionary<(string, int), (Bitmap, Bitmap, int, int)> s_baked = new();

    static (Bitmap, Bitmap, int, int) Baked(string key, int n, float dp)
    {
        if (s_baked.TryGetValue((key, n), out var had)) return had;
        if (s_baked.Count > 96) s_baked.Clear(); // (sizes come from the layout's buttons: a handful)
        Picture pic = s_pictures[key];
        Bitmap bmp = Bitmap.CreateBitmap(n, n, Bitmap.Config.Argb8888!);
        using (var c = new Canvas(bmp))
        {
            if (!pic.Pixels)
            {
                c.Scale(n / pic.Size, n / pic.Size);
                c.Translate(-pic.X, -pic.Y);
            }
            pic.Draw(new Pen(c, n));
        }
        // the words' shadow (MatchTouchOverlay: 1.5 dp soft, 1 dp down, black at 170)
        using var blur = new Paint();
        blur.SetMaskFilter(new BlurMaskFilter(MathF.Max(1, 1.5f * dp), BlurMaskFilter.Blur.Normal!));
        int[] offset = new int[2];
        Bitmap shadow = bmp.ExtractAlpha(blur, offset)!;
        var baked = (bmp, shadow, offset[0], offset[1]);
        s_baked[(key, n)] = baked;
        return baked;
    }

    // draws on a bitmap: white ink, and cut-outs (the page's dark marks) that clear what's under them
    sealed class Pen
    {
        public readonly Canvas C;
        public readonly int N; // the bitmap's size (Pixels pictures draw in its pixels)
        public Pen(Canvas c, int n)
        {
            C = c;
            N = n;
        }

        Paint MakePaint(bool hole, float opacity)
        {
            var p = new Paint { AntiAlias = true, Color = Color.White };
            if (hole)
            {
                p.Color = Color.Black;
                p.SetXfermode(new PorterDuffXfermode(PorterDuff.Mode.DstOut!));
            }
            else if (opacity < 1)
            {
                p.Alpha = (int)MathF.Round(255 * opacity);
            }
            return p;
        }

        public void Fill(Path path, bool hole = false, float opacity = 1)
        {
            using Paint p = MakePaint(hole, opacity);
            p.SetStyle(Android.Graphics.Paint.Style.Fill);
            C.DrawPath(path, p);
        }

        // SVG's defaults: butt caps, miter joins; round = the page's S (round caps and joins)
        public void Stroke(Path path, float width, bool hole = false, bool roundCap = false, bool roundJoin = false,
            float[]? dash = null)
        {
            using Paint p = MakePaint(hole, 1);
            p.SetStyle(Android.Graphics.Paint.Style.Stroke);
            p.StrokeWidth = width;
            p.StrokeCap = roundCap ? Android.Graphics.Paint.Cap.Round : Android.Graphics.Paint.Cap.Butt;
            p.StrokeJoin = roundJoin ? Android.Graphics.Paint.Join.Round : Android.Graphics.Paint.Join.Miter;
            if (dash != null) p.SetPathEffect(new DashPathEffect(dash, 0));
            C.DrawPath(path, p);
        }

        // the page's S: no fill, a round-capped, round-joined line
        public void Line(Path path, float width, float[]? dash = null) => Stroke(path, width, roundCap: true, roundJoin: true, dash: dash);
    }

    // ---- shapes, as SVG's ----

    static Path Circle(float cx, float cy, float r)
    {
        var p = new Path();
        p.AddCircle(cx, cy, r, Path.Direction.Cw!);
        return p;
    }

    static Path Ellipse(float cx, float cy, float rx, float ry)
    {
        var p = new Path();
        p.AddOval(new RectF(cx - rx, cy - ry, cx + rx, cy + ry), Path.Direction.Cw!);
        return p;
    }

    static Path Rect(float x, float y, float w, float h, float rx = 0)
    {
        var p = new Path();
        if (rx > 0) p.AddRoundRect(new RectF(x, y, x + w, y + h), rx, rx, Path.Direction.Cw!);
        else p.AddRect(new RectF(x, y, x + w, y + h), Path.Direction.Cw!);
        return p;
    }

    static readonly Regex s_token = new(@"[A-Za-z]|-?(?:\d+\.?\d*|\.\d+)", RegexOptions.Compiled);

    // SVG path data, the absolute commands the pictures use: M L H V C A Z
    static Path P(string d)
    {
        var p = new Path();
        var t = new List<string>();
        foreach (Match m in s_token.Matches(d)) t.Add(m.Value);
        int i = 0;
        char cmd = ' ';
        float x = 0, y = 0, sx = 0, sy = 0;
        float N() => float.Parse(t[i++], CultureInfo.InvariantCulture);
        while (i < t.Count)
        {
            if (char.IsLetter(t[i][0])) cmd = t[i++][0];
            switch (cmd)
            {
            case 'M':
                x = N(); y = N();
                p.MoveTo(x, y);
                (sx, sy) = (x, y);
                cmd = 'L'; // (more pairs after an M are lines)
                break;
            case 'L':
                x = N(); y = N();
                p.LineTo(x, y);
                break;
            case 'H':
                x = N();
                p.LineTo(x, y);
                break;
            case 'V':
                y = N();
                p.LineTo(x, y);
                break;
            case 'C':
                float x1 = N(), y1 = N(), x2 = N(), y2 = N();
                x = N(); y = N();
                p.CubicTo(x1, y1, x2, y2, x, y);
                break;
            case 'A':
                float rx = N(), ry = N();
                N(); // (rotation: 0 in every picture)
                bool large = N() != 0, sweep = N() != 0;
                float ex = N(), ey = N();
                Arc(p, x, y, rx, ry, large, sweep, ex, ey);
                (x, y) = (ex, ey);
                break;
            case 'Z':
                p.Close();
                (x, y) = (sx, sy);
                cmd = ' ';
                break;
            default:
                throw new FormatException("path data: " + d);
            }
        }
        return p;
    }

    // SVG's elliptical arc (axis-aligned) from (x1, y1) to (x2, y2): its centre by the SVG spec's endpoint-to-centre
    // conversion, then the oval's arc (both measure the angle on the oval's unit circle, y down)
    static void Arc(Path p, float x1, float y1, float rx, float ry, bool large, bool sweep, float x2, float y2)
    {
        double hx = (x1 - x2) / 2.0, hy = (y1 - y2) / 2.0;
        double lambda = hx * hx / (rx * (double)rx) + hy * hy / (ry * (double)ry);
        double arx = rx, ary = ry;
        if (lambda > 1)
        {
            arx *= Math.Sqrt(lambda);
            ary *= Math.Sqrt(lambda);
        }
        double num = arx * arx * ary * ary - arx * arx * hy * hy - ary * ary * hx * hx;
        double den = arx * arx * hy * hy + ary * ary * hx * hx;
        double coef = (large == sweep ? -1 : 1) * Math.Sqrt(Math.Max(0, num / den));
        double cxp = coef * arx * hy / ary, cyp = -coef * ary * hx / arx;
        double cx = cxp + (x1 + x2) / 2.0, cy = cyp + (y1 + y2) / 2.0;
        double ux = (hx - cxp) / arx, uy = (hy - cyp) / ary, vx = (-hx - cxp) / arx, vy = (-hy - cyp) / ary;
        double start = Math.Atan2(uy, ux) * 180 / Math.PI;
        double delta = (Math.Atan2(vy, vx) - Math.Atan2(uy, ux)) * 180 / Math.PI;
        if (sweep && delta < 0) delta += 360;
        if (!sweep && delta > 0) delta -= 360;
        p.ArcTo(new RectF((float)(cx - arx), (float)(cy - ary), (float)(cx + arx), (float)(cy + ary)), (float)start, (float)delta, false);
    }

    // ---- the picks (the candidates page's SVGs; its helper names kept: rocket, VISD, exactBall's SEAM / SHADOW) ----

    const string SEAM = "M33 12 A8 20 0 0 1 33 52 L33 50 A6 18 0 0 0 33 14 Z";
    const string SHADOW = "M18 40.66 A8 10 0 0 1 18 23.34 L18.5 24.21 A7 9 0 0 0 18.5 39.79 Z";
    // the green visor's outline in the owner's picture of Samus's helmet, made symmetric (owner 2026-11-29)
    const string VISD = "M2 12.5 L16.7 16.6 L18.3 13.6 H29.7 L31.3 16.6 L46 12.5 L45.3 23.4 L28.3 35 L27.8 39.5 H20.2 L19.7 35 L2.7 23.4 Z";

    // the import menu's morph ball (ImportCardPictures.cs Ball), on a 64 grid
    static void Ball(Pen g)
    {
        g.Fill(Circle(32, 32, 20));
        g.Fill(P(SEAM), hole: true);
        g.Fill(Ellipse(22, 32, 8, 10), hole: true);
        g.Fill(Ellipse(22, 32, 6, 7));
        g.Fill(Circle(22, 32, 4), hole: true);
        g.Fill(Circle(22, 32, 4), opacity: 0.5f);
        g.Fill(Circle(22, 32, 2));
        g.Fill(P(SHADOW), hole: true);
    }

    // the Omega Cannon's weapon icon symbol (hud_weaponicon, beam 8), as the page's PNG mask has it
    static readonly string[] s_omega =
    {
        ".....#####.....",
        "....#######....",
        "....#######....",
        "..#..#####..#..",
        ".###..###..###.",
        ".####.###.####.",
        "#####.###.#####",
        "#####..#...####",
        "####...#....###",
        "###...###...###",
        "###..#####..###",
        ".##..#####..##.",
        "..#..#####..#..",
        "..##..###..##..",
        "...#..###..#...",
    };

    static void Omega(Pen g)
    {
        // the page's 40 px mask (the symbol 170 of its 192 px) in the 42 px picture: 40.5 of the 48 units; whole pixels,
        // so the cells stay sharp
        int cell = Math.Max(1, (int)MathF.Round(g.N * (170f / 192f * 40f / 42f) / 15f));
        int x0 = (g.N - 15 * cell) / 2, y0 = (g.N - 15 * cell) / 2;
        var p = new Path();
        for (int row = 0; row < 15; row++)
        {
            for (int col = 0; col < 15; col++)
            {
                if (s_omega[row][col] == '#')
                {
                    p.AddRect(x0 + col * cell, y0 + row * cell, x0 + (col + 1) * cell, y0 + (row + 1) * cell, Path.Direction.Cw!);
                }
            }
        }
        using var fill = new Paint { Color = Color.White }; // (no smoothing: pixel art)
        g.C.DrawPath(p, fill);
    }

    static readonly Dictionary<string, Picture> s_pictures = new()
    {
        // FIRE A, crosshair
        ["FIRE"] = new(0, 0, 48, g =>
        {
            g.Line(Circle(24, 24, 14), 4);
            g.Fill(Rect(22, 3, 4, 11, 2));
            g.Fill(Rect(22, 34, 4, 11, 2));
            g.Fill(Rect(3, 22, 11, 4, 2));
            g.Fill(Rect(34, 22, 11, 4, 2));
            g.Fill(Circle(24, 24, 4));
        }),
        // JUMP C, off the ground
        ["JUMP"] = new(0, 0, 48, g =>
        {
            g.Fill(P("M24 3 L37 17 H29 V31 H19 V17 H11 Z"));
            g.Fill(Rect(5, 37, 38, 6, 3));
        }),
        // MORPH A, the import menu's ball exactly
        ["MORPH"] = new(10, 10, 44, Ball),
        // MISSILE A
        ["MISSILE"] = new(0, 0, 48, g =>
        {
            g.Fill(P("M6 20 H32 L44 24 L32 28 H6 Z"));
            g.Fill(P("M6 20 L2 12 H10 L15 20 Z"));
            g.Fill(P("M6 28 L2 36 H10 L15 28 Z"));
        }),
        // WEAPON A, wheel (the page's dark spokes and hub: D, its 1-unit stroke on the hub)
        ["WEAPON"] = new(0, 0, 48, g =>
        {
            g.Fill(Circle(24, 24, 21));
            g.Stroke(P("M8 8 L40 40 M40 8 L8 40"), 4, hole: true);
            g.Fill(Circle(24, 24, 8.5f), hole: true);
        }),
        // ZOOM A, scope
        ["ZOOM"] = new(0, 0, 48, g =>
        {
            g.Line(Circle(24, 24, 18), 5);
            g.Fill(Rect(23, 7, 2, 34));
            g.Fill(Rect(7, 23, 34, 2));
            g.Fill(Circle(24, 24, 3));
        }),
        // OMEGA B, pixel, as in the ROM
        ["OMEGA"] = new(0, 0, 48, Omega, Pixels: true),
        // PAUSE B, menu
        ["PAUSE"] = new(0, 0, 48, g =>
        {
            g.Fill(Rect(6, 9, 36, 6, 3));
            g.Fill(Rect(6, 21, 36, 6, 3));
            g.Fill(Rect(6, 33, 36, 6, 3));
        }),
        // LASER C, beam to target
        ["LASER"] = new(0, 0, 48, g =>
        {
            g.Fill(Rect(2, 22, 26, 4, 2));
            g.Line(Circle(37, 24, 9), 4);
            g.Fill(Circle(37, 24, 3));
        }),
        // SPIDER A, the ball ringed with round dots
        ["SPIDER"] = new(2, 2, 60, g =>
        {
            Ball(g);
            g.Line(Circle(32, 32, 27), 3.6f, dash: new[] { 0.01f, 7.06f });
        }),
        // TALK A, mic
        ["TALK"] = new(0, 0, 48, g =>
        {
            g.Fill(Rect(17, 3, 14, 25, 7));
            g.Line(P("M10 21 A14 14 0 0 0 38 21"), 4);
            g.Fill(Rect(22, 34, 4, 8));
            g.Fill(Rect(14, 41, 20, 4, 2));
        }),
        // CHAT A, bubble (filled, with a 2-unit round-joined edge)
        ["CHAT"] = new(0, 0, 48, g =>
        {
            Path bubble = P("M6 7 H42 V32 H21 L11 42 V32 H6 Z");
            g.Fill(bubble);
            g.Stroke(bubble, 2, roundJoin: true);
        }),
        // VISOR A, Samus's visor
        ["VISOR"] = new(0, 0, 48, g => g.Fill(P(VISD))),
        // SCAN A, the visor with a crosshair through it
        ["SCAN"] = new(0, 0, 48, g =>
        {
            g.Fill(P(VISD));
            g.Stroke(P("M5 24 H19.5 M28.5 24 H43 M24 14.5 V19.5 M24 28.5 V38.5"), 2.6f, hole: true);
        }),
        // MAP B, pin (its dark hole: D, with the 1-unit stroke)
        ["MAP"] = new(0, 0, 48, g =>
        {
            g.Fill(P("M24 45 C14 33 9 26 9 18 A15 15 0 0 1 39 18 C39 26 34 33 24 45 Z"));
            g.Fill(Circle(24, 18, 6.5f), hole: true);
        }),
        // DRONE RECALL A, U-turn
        ["RECALL"] = new(0, 0, 48, g =>
            g.Fill(P("M20 4 L4 16 L20 28 V21 H30 A8 8 0 0 1 30 37 H14 V44 H30 A15 15 0 0 0 30 14 H20 Z"))),
        // YES B, check in disc
        ["YES"] = new(0, 0, 48, g =>
        {
            g.Fill(Circle(24, 24, 21));
            g.Stroke(P("M13 25 L21 33 L36 16"), 6, hole: true, roundCap: true, roundJoin: true);
        }),
        // NO B, cross in disc
        ["NO"] = new(0, 0, 48, g =>
        {
            g.Fill(Circle(24, 24, 21));
            g.Stroke(P("M16 16 L32 32 M32 16 L16 32"), 6, hole: true, roundCap: true);
        }),
        // OK A, enter arrow
        ["OK"] = new(0, 0, 48, g =>
        {
            g.Line(P("M38 8 V26 H16"), 6);
            g.Fill(P("M4 26 L17 15 V37 Z"));
        }),
    };

    // dev check (not in public builds): every picture on a button face as the overlay draws it, words beside for scale,
    // written to <dir>/touchpics.png (GameActivity, when <dir>/touchpics.dump exists)
    public static void DumpSheet(string dir, float dp)
    {
        string[] labels = { "FIRE", "JUMP", "MORPH", "MISSILE", "WEAPON", "ZOOM", "OMEGA", "PAUSE", "LASER", "SPIDER", "TALK",
            "CHAT", "VISOR", "SCAN", "MAP", "RECALL", "YES", "NO", "OK", "BURST", "RISE", "SPIDER\nON" };
        int cols = 6, size = 200, rows = (labels.Length + cols - 1) / cols;
        using Bitmap sheet = Bitmap.CreateBitmap(cols * size, rows * size, Bitmap.Config.Argb8888!);
        using var c = new Canvas(sheet);
        c.DrawColor(Color.Argb(255, 60, 70, 80));
        using var text = new Paint { AntiAlias = true, Color = Color.White, TextAlign = Android.Graphics.Paint.Align.Center, TextSize = 20 };
        for (int i = 0; i < labels.Length; i++)
        {
            float cx = (i % cols + 0.5f) * size, cy = (i / cols + 0.5f) * size - 12;
            float r = i < 6 ? 72 : 48; // (two of the real sizes: FIRE's 0.10 and PAUSE's ~0.045 of a 720..1080 screen)
            MatchTouchOverlay.DrawFace(c, cx, cy, r, 1, down: labels[i] == "SPIDER\nON", dp);
            Draw(c, labels[i], cx, cy, r, 255, dp);
            c.DrawText(labels[i].Replace('\n', ' '), cx, cy + 86, text);
        }
        using var stream = System.IO.File.Create(System.IO.Path.Combine(dir, "touchpics.png"));
        sheet.Compress(Bitmap.CompressFormat.Png!, 100, stream);
    }
}
