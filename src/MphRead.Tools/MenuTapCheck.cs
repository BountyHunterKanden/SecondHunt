using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MphRecomp.Frontend;
using MphRecomp.Online;

namespace MphRead
{
    // -menutapcheck [w h]: every vanilla touch button on every front-end page reachable where it is drawn (owner 2026-10-14:
    // "make all on screen touch buttons from vanilla also touchable on second hunt"). For each page (shown, so its items
    // are drawn) and screen shape: each drawn item with a touch rectangle is placed by the region its drawing goes to
    // (FrontendSession's item regions: the centre of its triangles), the centre of its touch rectangle is mapped to the
    // canvas through that region, and that canvas point is run through TouchCanvas's choice (each region the point is in,
    // in order, the top-most rectangle the region rule lets it take). Lists the drawn buttons a tap on them doesn't reach
    // ("-> nothing" or "-> item N": something else takes it). Geometry only, no input.
    // MENU_EDGE=<px at 1080 high>: with that strip along both sides kept for the phone (MenuLayout.EdgeMargin): also lists
    // corner buttons whose drawing starts inside it, and corner buttons that now run into something they didn't without it.
    // Always: "ghosts", canvas points where a drawn button answers a tap well away (over 6 menu units) from both its drawing
    // and its touch rectangle there (12-23: ONLINE PLAY's back arrow also took taps under the hub's age line).
    internal static class MenuTapCheck
    {
        // labels whose text box is narrower than one of their words, so MenuFont.Lines cuts that word in two (12-24: HUNTER
        // LICENSE's IMPORT LICENSE read "IMPOR / T / LICENS"); every page's every text, shown or not
        private static int CutWords(FrontendSession s)
        {
            var seen = new HashSet<(int, string, int)>();
            foreach (MenuPage page in s.Menu.File.Pages)
            {
                foreach (MenuItem item in page.Items)
                {
                    foreach (MenuItemState state in item.States)
                    {
                        if (state.Text is not { WrapWidth: > 0 } text) continue;
                        string label = s.Menu.Strings[text.StringId];
                        foreach (string word in label.Split(' ', '\n'))
                        {
                            float width = s.Menu.Font.Measure(word);
                            if (width <= text.WrapWidth || s.Menu.Font.Lines(label, text.WrapWidth).Any(l => l.Contains(word))
                                || !seen.Add((page.Index, label, text.WrapWidth))) continue;
                            Console.WriteLine($"page {page.Index}: \"{label.Replace("\n", " / ")}\": \"{word}\" is {width:0} wide in a box of {text.WrapWidth}: "
                                + String.Join(" | ", s.Menu.Font.Lines(label, text.WrapWidth)));
                        }
                    }
                }
            }
            return seen.Count;
        }

        public static void Run(string[] args)
        {
            if (!ToolPaths.UseDesktopExtraction()) return;
            RecompMenus.OnlineNoticeSkipped = true;
            string dir = Path.Combine(Path.GetTempPath(), "menu-tap-check");
            Directory.CreateDirectory(dir);
            var shapes = args.Length >= 3 ? new[] { (Int32.Parse(args[1]), Int32.Parse(args[2])) }
                : new[] { (1920, 1080), (2400, 1080), (1440, 1080) };
            int cutWords = 0;
            int checkedButtons = 0, missed = 0, edgeButtons = 0, inEdge = 0, collisions = 0, ghosts = 0, taps = 0;
            float edgeAt1080 = Single.TryParse(Environment.GetEnvironmentVariable("MENU_EDGE"), out float me) ? me : 0;
            foreach ((int w, int h) in shapes)
            {
                float edge = MenuLayout.EdgeMargin = edgeAt1080 * h / 1080;
                var changed = new Dictionary<(int Page, int Was, int Now), (int N, float X0, float Y0, float X1, float Y1)>();
                // (FE_SAVES=<folder>: the campaign files, so the file select's COPY / DELETE are up)
                FrontendSession s = FrontendSession.Load(Paths.FileSystem, settingsPath: Path.Combine(dir, "recomp_settings.json"),
                    savesDir: Environment.GetEnvironmentVariable("FE_SAVES"));
                s.Request = _ => { };
                MenuFile file = s.Menu.File;
                if (w == shapes[0].Item1 && h == shapes[0].Item2) cutWords = CutWords(s);
                for (int page = 2; page < file.Pages.Count; page++)
                {
                    s.Menu.GoTo(page);
                    for (int f = 0; f < 600 && (s.Menu.Page?.Index != page || s.Menu.PendingPage != -1); f++) s.Tick();
                    for (int f = 0; f < 30; f++) s.Tick();
                    if (s.Menu.Page?.Index != page || s.Popup?.IsOpen == true) continue;
                    MenuPage pg = s.Menu.Page!;
                    MenuLayout layout = MenuLayout.For(file, pg);
                    if (layout.Kind == LayoutKind.Overlay) continue; // (boot logos, credits: any tap is a touch-screen tap)
                    s.Build(w, h);
                    Placement[] places = layout.Resolve(w, h);
                    var tris = new List<WidgetTri>();
                    s.Menu.Collect(tris);
                    // the recomp's own drawing of a page's items, as FrontendSession.Build (REPLAYS' rows and corner setting...)
                    s.Multiplayer.ReplacePreview(s.Menu, tris, 0);
                    s.Recomp.DrawReplays(s.Menu, tris);
                    s.Recomp.DrawOnline(s.Menu, tris);
                    s.Recomp.DrawOptions(s.Menu, tris);
                    s.Recomp.DrawImportCards(s.Menu, tris);
                    var drawn = new Dictionary<int, (float X0, float Y0, float X1, float Y1)>();
                    foreach (WidgetTri t in tris)
                    {
                        float x0 = MathF.Min(t.A.X, MathF.Min(t.B.X, t.C.X)), x1 = MathF.Max(t.A.X, MathF.Max(t.B.X, t.C.X));
                        float y0 = MathF.Min(t.A.Y, MathF.Min(t.B.Y, t.C.Y)), y1 = MathF.Max(t.A.Y, MathF.Max(t.B.Y, t.C.Y));
                        drawn[t.Item] = drawn.TryGetValue(t.Item, out var b)
                            ? (MathF.Min(b.X0, x0), MathF.Min(b.Y0, y0), MathF.Max(b.X1, x1), MathF.Max(b.Y1, y1)) : (x0, y0, x1, y1);
                    }

                    if (edge > 0)
                    {
                        MenuLayout.EdgeMargin = 0;
                        Placement[] before = layout.Resolve(w, h);
                        MenuLayout.EdgeMargin = edge;
                        places = layout.Resolve(w, h);
                        var boxes = new List<(int Item, int Region, (float X0, float Y0, float X1, float Y1) Now, (float X0, float Y0, float X1, float Y1) Was)>();
                        foreach ((int it, var b) in drawn)
                        {
                            int region = layout.RegionOf((b.X0 + b.X1) / 2, (b.Y0 + b.Y1) / 2, pg.Items[it].IsText);
                            if (region < 0) continue;
                            (float X0, float Y0, float X1, float Y1) Box(Placement p)
                            {
                                (float ax, float ay) = p.ToCanvas(b.X0, b.Y1);
                                (float bx, float by) = p.ToCanvas(b.X1, b.Y0);
                                return (ax, ay, bx, by);
                            }
                            boxes.Add((it, region, Box(places[region]), Box(before[region])));
                        }
                        bool Moved(int region) => places[region].DstX != before[region].DstX;
                        static bool Meet((float X0, float Y0, float X1, float Y1) a, (float X0, float Y0, float X1, float Y1) b)
                            => a.X0 < b.X1 - 1 && b.X0 < a.X1 - 1 && a.Y0 < b.Y1 - 1 && b.Y0 < a.Y1 - 1;
                        string Label(int it) => $"item {it} ({Path.GetFileName(s.Menu.ItemModelPath(it))}{(pg.Items[it].IsText ? " text" : "")})";
                        foreach (var a in boxes)
                        {
                            if (layout.Regions[a.Region] is not { AnchorX: 0 or 1 } r || r.Y1 > MenuLayout.BottomY1 || a.Now.X1 < 0 || a.Now.X0 > w) continue;
                            edgeButtons++;
                            if (r.AnchorX == 0 ? a.Now.X0 < edge - 2 : a.Now.X1 > w - edge + 2)
                            {
                                inEdge++;
                                Console.WriteLine($"{w}x{h} page {page}: {Label(a.Item)} in the edge strip: {a.Now.X0:0}..{a.Now.X1:0} (strip {edge:0})");
                            }
                            foreach (var o in boxes)
                            {
                                if (o.Region == a.Region || o.Now.Y1 - o.Now.Y0 > h * 0.6f || !Moved(a.Region) || !Meet(a.Now, o.Now) || Meet(a.Was, o.Was)) continue;
                                collisions++;
                                Console.WriteLine($"{w}x{h} page {page}: {Label(a.Item)} {a.Now.X0:0}..{a.Now.X1:0} now runs into {Label(o.Item)} {o.Now.X0:0}..{o.Now.X1:0}, y {o.Now.Y0:0}..{o.Now.Y1:0}");
                            }
                        }
                    }

                    // TouchCanvas's choice for canvas point (cx, cy): the first region (in order) holding it with a rectangle
                    // the region rule lets it take, else the first region's top-most rectangle
                    int Choose(float cx, float cy)
                    {
                        int first = -1;
                        for (int i = 0; i < places.Length; i++)
                        {
                            (float mx, float my) = places[i].ToMenu(cx, cy);
                            if (!layout.Regions[i].Contains(mx, my)) continue;
                            int hit = Hit(mx, my, i);
                            if (hit >= 0) return hit;
                            if (first < 0) first = Hit(mx, my, -1) is int any && any >= 0 ? any : -2;
                        }
                        return first < 0 ? -1 : first;
                    }
                    int Hit(float mx, float my, int region, bool old = false)
                    {
                        float ty = my + 192;
                        for (int it = pg.Items.Count - 1; it >= 0; it--)
                        {
                            foreach (MenuAction act in pg.Items[it].Actions)
                            {
                                if (!MenuEngine.TryRect(act, pg.Items[it], out float x0, out float y0, out float x1, out float y1)) continue;
                                if (mx < x0 || mx > x1 || ty < y0 || ty > y1) continue;
                                if (region < 0) return it;
                                float cy0 = y0 - 192, cy1 = y1 - 192;
                                if (!old && layout.Takes(places, region, mx, my, x0, cy0, x1, cy1)) return it;
                                if (!old) continue;
                                // (the rule before 12-23, to compare)
                                int home = layout.RegionOf((x0 + x1) / 2, (cy0 + cy1) / 2);
                                if (home < 0 || home == region) return it;
                                LayoutRegion r = layout.Regions[home];
                                if (!(x0 >= r.X0 - 4 && x1 <= r.X1 + 4 && cy0 >= r.Y0 - 4 && cy1 <= r.Y1 + 4)) return it;
                            }
                        }
                        return -1;
                    }

                    // ghosts: a grid of taps every 4 menu units
                    var away = new Dictionary<int, (int N, float X0, float Y0, float X1, float Y1)>();
                    float grid = h / 60f, near = 6 * h / 240f;
                    for (float cy = grid / 2; cy < h; cy += grid)
                    {
                        for (float cx = grid / 2; cx < w; cx += grid)
                        {
                            int got = -1, was = -1;
                            for (int i = 0; i < places.Length; i++)
                            {
                                (float mx, float my) = places[i].ToMenu(cx, cy);
                                if (!layout.Regions[i].Contains(mx, my)) continue;
                                if (got < 0) got = Hit(mx, my, i);
                                if (was < 0) was = Hit(mx, my, i, old: true);
                            }
                            taps++;
                            if (got != was) changed[(page, was, got)] = changed.TryGetValue((page, was, got), out var c)
                                ? (c.N + 1, MathF.Min(c.X0, cx), MathF.Min(c.Y0, cy), MathF.Max(c.X1, cx), MathF.Max(c.Y1, cy)) : (1, cx, cy, cx, cy);
                            if (got < 0 || !drawn.TryGetValue(got, out var d) || d.Y1 - d.Y0 > 200) continue;
                            int at = layout.RegionOf((d.X0 + d.X1) / 2, (d.Y0 + d.Y1) / 2, pg.Items[got].IsText);
                            if (at < 0) continue;
                            bool Near(float x0, float y0, float x1, float y1)
                            {
                                (float ax, float ay) = places[at].ToCanvas(x0, y1);
                                (float bx, float by) = places[at].ToCanvas(x1, y0);
                                return cx >= ax - near && cx <= bx + near && cy >= ay - near && cy <= by + near;
                            }
                            bool ok = Near(d.X0, d.Y0, d.X1, d.Y1);
                            foreach (MenuAction act in pg.Items[got].Actions)
                                ok |= MenuEngine.TryRect(act, pg.Items[got], out float x0, out float y0, out float x1, out float y1) && Near(x0, y0 - 192, x1, y1 - 192);
                            if (ok) continue;
                            away[got] = away.TryGetValue(got, out var a) ? (a.N + 1, MathF.Min(a.X0, cx), MathF.Min(a.Y0, cy), MathF.Max(a.X1, cx), MathF.Max(a.Y1, cy)) : (1, cx, cy, cx, cy);
                        }
                    }
                    foreach ((int it, var a) in away)
                    {
                        ghosts++;
                        MenuAction? act = pg.Items[it].Actions.FirstOrDefault();
                        Console.WriteLine($"{w}x{h} page {page} ({layout.Kind}): ghost of item {it} ({Path.GetFileName(s.Menu.ItemModelPath(it))}, kind {act?.Kind}, page {act?.TargetPage}): {a.N} points in x {a.X0:0}..{a.X1:0}, y {a.Y0:0}..{a.Y1:0}"
                            + (act != null && MenuEngine.TryRect(act, pg.Items[it], out float gx0, out float gy0, out float gx1, out float gy1)
                                ? $"; touch box ({gx0:0.#},{gy0 - 192:0.#})..({gx1:0.#},{gy1 - 192:0.#}), region {layout.Regions[Math.Max(0, layout.RegionOf((gx0 + gx1) / 2, (gy0 + gy1) / 2 - 192))].Name}" : ""));
                    }

                    for (int it = 0; it < pg.Items.Count; it++)
                    {
                        if (!drawn.TryGetValue(it, out var b) || b.Y1 - b.Y0 > 200) continue; // not drawn / spans screens
                        int region = layout.RegionOf((b.X0 + b.X1) / 2, (b.Y0 + b.Y1) / 2, pg.Items[it].IsText);
                        if (region < 0) continue;
                        foreach (MenuAction act in pg.Items[it].Actions)
                        {
                            if (!MenuEngine.TryRect(act, pg.Items[it], out float x0, out float y0, out float x1, out float y1)) continue;
                            // a rectangle off every screen (page 77's player_highlight at DS x 343..458): no tap reaches it
                            // on the DS either
                            if (layout.RegionOf((x0 + x1) / 2, (y0 + y1) / 2 - 192) < 0) continue;
                            checkedButtons++;
                            // a 7x7 grid over the touch rectangle where it is drawn: reached if any point takes it (the
                            // middle of a box may sit under its own arrows); else the points' takers
                            var takers = new Dictionary<int, int>();
                            bool reached = false;
                            (float CX, float CY) mid = places[region].ToCanvas((x0 + x1) / 2, (y0 + y1) / 2 - 192);
                            for (int gy = 0; gy < 7 && !reached; gy++)
                            {
                                for (int gx = 0; gx < 7 && !reached; gx++)
                                {
                                    float mx = x0 + (x1 - x0) * (gx + 0.5f) / 7, my = y0 + (y1 - y0) * (gy + 0.5f) / 7 - 192;
                                    (float cx, float cy) = places[region].ToCanvas(mx, my);
                                    if (cx < 0 || cy < 0 || cx >= w || cy >= h) continue; // off the canvas
                                    int got = Choose(cx, cy);
                                    // as vanilla would: the DS touch screen's top-most rectangle at this point, no regions
                                    int ds = Hit(mx, my, -1);
                                    reached = got == it || got == ds;
                                    takers[got] = takers.TryGetValue(got, out int n) ? n + 1 : 1;
                                }
                            }
                            if (reached) break;
                            missed++;
                            string name = Path.GetFileName(s.Menu.ItemModelPath(it));
                            string Who(int got) => got < 0 ? "nothing" : $"item {got} ({Path.GetFileName(s.Menu.ItemModelPath(got))}"
                                + $"{(pg.Items[got].IsText ? " text" : "")}, kind {pg.Items[got].Actions.FirstOrDefault()?.Kind}, page {pg.Items[got].Actions.FirstOrDefault()?.TargetPage})";
                            string others = takers.Count == 0 ? "all off the canvas" : String.Join(", ", takers.Select(t => $"{Who(t.Key)} x{t.Value}"));
                            Console.WriteLine($"{w}x{h} page {page} ({layout.Kind}): item {it} ({name}, kind {act.Kind}, page {act.TargetPage}) drawn in region {region} around ({mid.CX:0},{mid.CY:0}) -> {others}; drawn {b.X0:0},{b.Y0:0}..{b.X1:0},{b.Y1:0} rect {x0:0},{y0 - 192:0}..{x1:0},{y1 - 192:0}");
                            break;
                        }
                    }
                }
                foreach (((int page, int was, int now), var c) in changed)
                    Console.WriteLine($"{w}x{h} page {page}: taps changed from item {was} to {now}: {c.N} points in x {c.X0:0}..{c.X1:0}, y {c.Y0:0}..{c.Y1:0}");
            }
            Console.WriteLine($"menutapcheck: {cutWords} labels with a word cut in two");
            Console.WriteLine($"menutapcheck: {taps} grid taps");
            Console.WriteLine($"menutapcheck: {checkedButtons} drawn buttons checked, {missed} not reached where drawn, {ghosts} answering away from where they are drawn");
            if (edgeAt1080 > 0) Console.WriteLine($"menutapcheck: edge {edgeAt1080:0}: {edgeButtons} corner items, {inEdge} in the strip, {collisions} new collisions");
        }
    }
}
