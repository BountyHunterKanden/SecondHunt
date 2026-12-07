using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using MphRecomp.App;
using SecondHunt.Desktop.Ui;

namespace SecondHunt.Desktop.Screens;

// MAP MAKER click menu, PC look (MapEditorMenu is the content): one bar across the top (FILE & PLAY, BUILD, PAINT ...),
// a click drops the category's panel, a pick-list row opens its list to the right. Every row shows its key on the right.
// In the bar after the categories: what a left click in the world does now (DONE while a jump pad / teleporter is aimed).
// Styled like the SECOND HUNT menus: the ROM menu font (HudText), their colours, square see-through panels.
// Drawn as one GDI picture, redrawn only when something on it changes; window pixels, top-left origin.
internal sealed class MapEditorMenuView
{
    readonly MapEditorMenu _menu;
    readonly MapEditorScreen _screen;
    public bool Visible { get; private set; } = true;
    int _cat = -1;           // the open category
    int _list = -1;          // the open pick list: its row in the category
    (Zone Zone, int Index) _hover = (Zone.None, -1);

    enum Zone { None, Toggle, Category, Tool, Done, Row, Choice, Panel }

    // the last layout: every clickable rectangle, and the panel areas (clicks there are the menu's even off a row)
    readonly List<(RectangleF Rect, Zone Zone, int Index)> _hits = new();
    readonly List<RectangleF> _areas = new();

    string _key = "";
    TextImage? _image;
    int _version;
    readonly Dictionary<OverlayDrawer, (int Texture, int Version)> _uploaded = new();
    readonly Dictionary<byte[], Bitmap> _swatches = new();

    readonly MapEditorPropsView _props;   // the picked object's settings, top right
    readonly MapEditorHistoryView _history;   // the undo list (Ctrl+H), under the props panel
    readonly MapEditorCheckView _check;       // Q2: the map check's problems (F7), under the props panel
    public readonly MapEditorOutlineView Objects;   // survey batch 2: the object list (F2), top left (the host sets its Shift)
    public readonly MapEditorRingView Ring;   // hold Z: the tool ring (the host feeds it)
    readonly MapEditorLessonView _lesson;     // Q10: the first-run lesson, bottom left
    readonly MapEditorHelpView _help;         // Q10: the "?" sheet of every key, over everything

    public MapEditorMenuView(MapEditorMenu menu, MapEditorScreen screen)
    {
        _menu = menu;
        _screen = screen;
        _props = new MapEditorPropsView(screen);
        _history = new MapEditorHistoryView(screen);
        _check = new MapEditorCheckView(screen);
        Objects = new MapEditorOutlineView(screen);
        Ring = new MapEditorRingView(menu);
        _lesson = new MapEditorLessonView(screen);
        _help = new MapEditorHelpView(screen);
    }

    public void Forget(OverlayDrawer drawer)
    {
        _uploaded.Remove(drawer);
        _props.Forget(drawer);
        _history.Forget(drawer);
        _check.Forget(drawer);
        Objects.Forget(drawer);
        Ring.Forget(drawer);
        _lesson.Forget(drawer);
        _help.Forget(drawer);
    }

    // ---- input (once a frame, before the editor's) ----

    // F1 shows / hides; Esc closes a list, then the panel, then (aiming: done) the click tool goes back to painting
    public void Keys(bool f1, bool esc)
    {
        if (f1)
        {
            Visible = !Visible;
            _cat = _list = -1;
        }
        if (!esc) return;
        if (_screen.ShowHelp) _screen.ShowHelp = false;
        else if (_list >= 0) _list = -1;
        else if (_cat >= 0) _cat = -1;
        else if (_screen.ShowCheck) _screen.ShowCheck = false;
        else if (_screen.IsAiming) _menu.FinishAiming();
        else if (_screen.HasPicked) _screen.Deselect();
        else if (_screen.HasRuler) _screen.ClearRuler();   // survey batch 2: the ruler's line goes, the tool stays
        else if (_screen.HasArea)
        {
            // dropping the area leaves the area tool too, so one Esc is back to painting (owner 2026-11-26)
            _screen.ClearArea();
            _menu.ResetTool();
        }
        else if (_screen.HasFind)
        {
            _screen.ClearFind();   // survey batch 1: the found texture's outline goes, back to painting
            _menu.ResetTool();
        }
        else if (_screen.ShowOutline) _screen.ShowOutline = false;   // survey batch 2: the object list closes
        else _menu.ResetTool();
    }

    // the mouse over the lesson panel (set by Mouse): the host still lets the wheel through, on the face aimed last
    // (owner 2026-11-26: a wheel-up right after clicking NEXT, still on the panel, didn't add a block for step 2)
    public bool OverLesson { get; private set; }

    // the mouse at (x, y) window pixels; true = it's over the menu (or the click closed a panel): the world doesn't get it
    public bool Mouse(float x, float y, bool click)
    {
        OverLesson = false;
        if (_help.Mouse(x, y, click)) return true;
        (Zone zone, int index) = HitAt(x, y);
        if (zone == Zone.None && _cat < 0 && _props.Mouse(x, y, click)) return true;
        if (zone == Zone.None && _cat < 0 && _check.Mouse(x, y, click)) return true;
        if (zone == Zone.None && _cat < 0 && _history.Mouse(x, y, click)) return true;
        if (zone == Zone.None && _cat < 0 && Objects.Mouse(x, y, click)) return true;
        OverLesson = zone == Zone.None && _cat < 0 && _lesson.Mouse(x, y, click);
        if (OverLesson) return true;
        bool over = zone != Zone.None || _areas.Any(a => a.Contains(x, y));
        _hover = (zone, index);
        // a panel open: moving along the bar switches the panel, as menu bars do (and a click there keeps it open)
        if (zone == Zone.Category && _cat >= 0 && index != _cat)
        {
            _cat = index;
            _list = -1;
            return over;
        }
        if (!click) return over;
        switch (zone)
        {
        case Zone.Toggle:
            Visible = !Visible;
            _cat = _list = -1;
            break;
        case Zone.Category:
            _cat = _cat == index ? -1 : index;
            _list = -1;
            break;
        case Zone.Done:
            _menu.FinishAiming();
            break;
        case Zone.Tool:
            _cat = _cat >= 0 ? -1 : _menu.Categories.ToList().FindIndex(c => c.Items.Contains(_menu.Tool));
            _list = -1;
            break;
        case Zone.Row:
            MapEditorMenu.Item item = _menu.Categories[_cat].Items[index];
            if (!item.IsEnabled) break;
            if (item.Kind == MapEditorMenu.Kind.Choice) _list = _list == index ? -1 : index;
            else if (item.Kind == MapEditorMenu.Kind.Tool)
            {
                _menu.Activate(item);
                _cat = _list = -1;
            }
            else if (item.Kind == MapEditorMenu.Kind.Action)
            {
                _menu.Activate(item);
                _list = -1;
            }
            break;
        case Zone.Choice:
            _menu.Choose(_menu.Categories[_cat].Items[_list], index);
            _list = -1;
            break;
        case Zone.None:
            if (over) break;
            if (_cat < 0) return false;
            _cat = _list = -1;   // a click off an open panel only closes it
            return true;
        }
        return true;
    }

    (Zone, int) HitAt(float x, float y)
    {
        // the list sits over the panel, the panel over the bar: last laid out wins
        for (int i = _hits.Count - 1; i >= 0; i--)
        {
            if (_hits[i].Rect.Contains(x, y)) return (_hits[i].Zone, _hits[i].Index);
        }
        return (Zone.None, -1);
    }

    // ---- drawing ----

    // the SECOND HUNT menu look (the CONTROLS / SETTINGS pages): dark see-through panels, rust frames, square boxes,
    // the ROM menu font in its orange labels, cream headers, yellow hints and white values
    static readonly Color Panel = Color.FromArgb(150, 0, 0, 0), Well = Color.FromArgb(90, 0, 0, 0);
    static readonly Color ListBack = Color.FromArgb(18, 12, 8);   // an open pick list: solid, so the panel under it doesn't show through
    const int ListClip = 64;
    static readonly Color Rust = Color.FromArgb(185, 80, 6), Frame = Color.FromArgb(160, 185, 80, 6);
    static readonly Color Picked = Color.FromArgb(175, 185, 80, 6), Hover = Color.FromArgb(80, 185, 80, 6);
    static readonly Color Label = Color.FromArgb(255, 165, 66), Cream = Color.FromArgb(255, 206, 156), Hint = Color.FromArgb(255, 247, 156);
    static readonly Color Value = Color.White, Off = Color.FromArgb(128, 106, 37), Rule = Color.FromArgb(120, 255, 206, 156);

    // where the status lines under the editor start (window pixels, 0 = not drawn yet): they wrap, so they can grow
    public float StatusTop { get; set; }

    // where the panels under the bar start when the click tool has its own row under it (window pixels; 0 = one row)
    float _under;

    public void Draw(OverlayDrawer drawer, int width, int height, float s)
    {
        string key = StateKey(width, height, s);
        if (key != _key || _image == null)
        {
            _key = key;
            _image = Render(width, height, s);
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
        // an open menu hides the picked object's panel and the undo list (owner 2026-11-06: the panel showed over the
        // menus); the panel comes back, still picked, when the menu closes
        if (_cat < 0)
        {
            float Below(float b) => b > 0 ? b : _under;   // under the panel above, else under the bar
            _props.Draw(drawer, width, height, s, _under, StatusTop);   // stays above the status lines
            _check.Draw(drawer, width, height, s, Below(_props.Bottom));
            _history.Draw(drawer, width, height, s, Below(_screen.ShowCheck ? _check.Bottom : _props.Bottom));
            Objects.Draw(drawer, width, height, s, _under);
            _lesson.Draw(drawer, width, height, s, StatusTop);
        }
        Ring.Draw(drawer, width, height, s);
        _help.Draw(drawer, width, height, s, StatusTop);   // stops above the status lines
    }

    // testing (--mmscript menushot=<png>;<width>;<height>): every category's panel as a window that size would draw it,
    // one picture each (<png>-<n>.png) over grey, so the fit can be checked at sizes a test window can't open at
    // (list = a row of the last category, KEYS, drawn with its pick list open as <png>-list.png; the tool ring as it is
    // now: <png>-ring.png)
    public void Shot(string path, int width, int height, int list = -1)
    {
        float s = Math.Max(0.6f, Math.Min(width / 1280f, height / 720f));   // as DesktopApp's overlay scale
        int keepCat = _cat, keepList = _list;
        int last = _menu.Categories.Count + (list >= 0 ? 2 : 1);
        for (int c = 0; c <= last; c++)   // and last the "?" sheet (path-help.png), the ring, the open list
        {
            _cat = c >= _menu.Categories.Count ? _menu.Categories.Count - 1 : c;
            _list = c == _menu.Categories.Count + 2 ? list : -1;
            TextImage img = c == _menu.Categories.Count ? _help.Render(width, height, s, height - 135 * s)   // (status lines as with an area picked: 5 rows)
                : c == _menu.Categories.Count + 1 ? Ring.Shot(Math.Max(1, (int)MathF.Round(2 * s))) : Render(width, height, s);
            string name = c == _menu.Categories.Count ? "help" : c == _menu.Categories.Count + 1 ? "ring" : c == _menu.Categories.Count + 2 ? "list" : c.ToString();
            using var bmp = new Bitmap(width, height, PixelFormat.Format32bppArgb);
            BitmapData data = bmp.LockBits(new Rectangle(0, 0, width, height), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            var row = new byte[width * 4];
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    int o = x * 4, i = (y * img.Width + x) * 4;
                    float a = x < img.Width && y < img.Height ? img.Rgba[i + 3] / 255f : 0;
                    byte Mix(int ch) => (byte)(64 * (1 - a) + (a > 0 ? img.Rgba[i + ch] : 0) * a);
                    row[o] = Mix(2);
                    row[o + 1] = Mix(1);
                    row[o + 2] = Mix(0);
                    row[o + 3] = 255;
                }
                System.Runtime.InteropServices.Marshal.Copy(row, 0, data.Scan0 + y * data.Stride, row.Length);
            }
            bmp.UnlockBits(data);
            try { bmp.Save($"{path}-{name}.png", ImageFormat.Png); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Runtime.InteropServices.ExternalException)
            {
                MphRecomp.App.Platform.Log.Info("MapMaker", $"menushot: could not save {path}-{name}.png: {e.Message}");   // test-only: never crash the game over a bad path
                break;
            }
        }
        (_cat, _list) = (keepCat, keepList);
        _key = "";
        MphRecomp.App.Platform.Log.Info("MapMaker", $"menu shots: {_menu.Categories.Count} at {width}x{height} (scale {s:0.##}) -> {path}-N.png");
    }

    // everything the picture shows; a change redraws it
    string StateKey(int width, int height, float s)
    {
        var b = new System.Text.StringBuilder();
        b.Append(width).Append('x').Append(height).Append('@').Append(s).Append('|').Append(Visible).Append(_cat).Append(',').Append(_list)
            .Append('|').Append(_hover.Zone).Append(_hover.Index).Append('|').Append(_menu.Tool.Label).Append(_menu.Tool.Value?.Invoke())
            .Append('|').Append(_screen.IsAiming).Append(_screen.AimingPad);
        if (_cat >= 0)
        {
            foreach (MapEditorMenu.Item i in _menu.Categories[_cat].Items) b.Append('|').Append(i.Value?.Invoke()).Append(i.IsEnabled);
        }
        if (_cat >= 0 && _list >= 0)
        {
            MapEditorMenu.Item set = _menu.Categories[_cat].Items[_list];
            b.Append('|').Append(_menu.ChosenOf(set)).Append(string.Join(";", _menu.ChoicesOf(set)));
        }
        return b.ToString();
    }

    TextImage Render(int width, int height, float s)
    {
        _hits.Clear();
        _areas.Clear();
        _under = 0;
        HudText font = HudText.Shared;
        int k = Math.Max(1, (int)MathF.Round(2 * s));   // the menus draw their font at 2x on a 720p screen
        float W(string t) => font.Measure(t, k);
        float u = k;                                     // one font pixel
        float pad = 6 * u, barH = 15 * u, rowH = 14 * u, headH = 14 * u;
        float frame = MathF.Round(1.5f * u), thin = Math.Max(1, MathF.Round(0.75f * u));
        float keyPad = 5 * u;
        float barBottom = barH - frame;    // where an open panel starts (at the bar's text size, whatever the panel's)
        float bottom = height - 140 * s;   // the hint / status lines at the bottom stay clear
        var draws = new List<Action<Graphics>>();
        float maxX = 0, maxY = 0;
        void Grow(RectangleF r)
        {
            maxX = Math.Max(maxX, r.Right + 1);
            maxY = Math.Max(maxY, r.Bottom + 1);
        }
        float KeyW(string key) => key.Length == 0 ? 0 : W(key) + keyPad * 2;

        if (!Visible)
        {
            // hidden: one small MENU box top left
            const string label = "MENU";
            float kw = KeyW("F1");
            var r = Snap(new RectangleF(0, 0, pad + W(label) + pad + kw + pad, barH));
            _hits.Add((r, Zone.Toggle, 0));
            Grow(r);
            bool hov = _hover.Zone == Zone.Toggle;
            draws.Add(g =>
            {
                Fill(g, r, Panel);
                if (hov) Fill(g, r, Hover);
                Outline(g, r, Frame, frame);
                Say(g, label, r.X + pad, r, hov ? Cream : Label);
                KeyBox(g, KeyRect(r.Right - pad - kw, r, kw), "F1", true);
            });
        }
        else
        {
            // the bar: one strip across the top, the categories as its sections, the click tool after them, HIDE F1 last
            var bar = new RectangleF(0, 0, width, barH);
            _areas.Add(bar);
            Grow(bar);
            draws.Add(g =>
            {
                Fill(g, bar, Panel);
                Fill(g, new RectangleF(0, barH - frame, width, frame), Frame);
            });
            var seps = new List<float>();
            float x = 0;
            for (int c = 0; c < _menu.Categories.Count; c++)
            {
                string name = Up(_menu.Categories[c].Name);
                var r = Snap(new RectangleF(x, 0, W(name) + pad * 3, barH - frame));
                _hits.Add((r, Zone.Category, c));
                bool open = c == _cat, hov = _hover.Zone == Zone.Category && _hover.Index == c;
                draws.Add(g =>
                {
                    if (open) Fill(g, r, Picked);
                    else if (hov) Fill(g, r, Hover);
                    Say(g, name, r.X + (r.Width - W(name)) / 2, r, open ? Value : hov ? Cream : Label);
                });
                x = r.Right;
                seps.Add(x);
            }

            // HIDE  [F1] at the right end
            float hideW = pad + W("HIDE") + pad + KeyW("F1") + pad;
            var hide = Snap(new RectangleF(width - hideW, 0, hideW, barH - frame));
            _hits.Add((hide, Zone.Toggle, 0));
            seps.Add(hide.X);
            bool hideHov = _hover.Zone == Zone.Toggle;
            draws.Add(g =>
            {
                if (hideHov) Fill(g, hide, Hover);
                Say(g, "HIDE", hide.X + pad, hide, hideHov ? Cream : Label);
                KeyBox(g, KeyRect(hide.Right - pad - KeyW("F1"), hide, KeyW("F1")), "F1", true);
            });

            // between them: what a left click in the world does now (a click opens its section), or the aiming line + DONE
            float mx = x, avail = hide.X - x;
            if (_screen.IsAiming)
            {
                bool light = _screen.AimingLight;
                string what = light ? "AIMING THE LIGHT: CLICK WHAT IT SHINES AT"
                    : _screen.AimingPad ? "AIMING THE JUMP PAD: CLICK A FLOOR WHERE IT LANDS YOU" : "AIMING THE TELEPORTER: CLICK A FLOOR WHERE IT PUTS YOU";
                string doneKey = light ? "ESC" : _screen.AimingPad ? "J" : "T";
                float doneW = pad * 2 + W("DONE") + pad * 2 + KeyW(doneKey) + pad * 2;
                // DONE is its own section of the bar, just left of HIDE; the aiming line fills the space before it
                var done = Snap(new RectangleF(hide.X - doneW, 0, doneW, barH - frame));
                seps.Add(done.X);
                float room = done.X - mx - pad * 3;
                if (W(what) > room) what = light ? "CLICK WHAT IT SHINES AT" : _screen.AimingPad ? "CLICK WHERE THE PAD LANDS YOU" : "CLICK WHERE IT PUTS YOU";
                if (W(what) > room) what = light ? "CLICK A FACE" : _screen.AimingPad ? "CLICK THE LANDING" : "CLICK THE EXIT";
                if (W(what) > room) what = "";
                float tx = mx + pad * 2;
                draws.Add(g => Say(g, what, tx, bar with { Height = barH - frame }, Hint));
                _hits.Add((done, Zone.Done, 0));
                bool hov = _hover.Zone == Zone.Done;
                draws.Add(g =>
                {
                    Fill(g, done, hov ? Picked : Hover);
                    Say(g, "DONE", done.X + pad * 2, done, Value);
                    KeyBox(g, KeyRect(done.Right - pad * 2 - KeyW(doneKey), done, KeyW(doneKey)), doneKey, true);
                });
            }
            else
            {
                MapEditorMenu.Item t = _menu.Tool;
                string head = "LEFT CLICK", tool = Up(t.Label), value = Up(t.Value?.Invoke() ?? ""), key = Up(t.Key);
                if (value.Length > 0) value = Clip(value, 24);
                float tail = pad * 2;   // the gap after the last thing; a tight bar gives it up first
                float Need() => pad * 2 + (head.Length > 0 ? W(head) + pad * 2 : 0) + W(tool) + (value.Length > 0 ? pad * 2 + W(value) : 0)
                    + (key.Length > 0 ? pad * 2 + KeyW(key) : 0) + tail;
                // too long for the room left beside the sections (owner 2026-11-26: "PAINT T..." was cut off): the click
                // tool gets a row of its own under the bar, the whole width, and the panels open under that
                float rowY = 0;
                if (Need() > avail)
                {
                    rowY = barH;
                    mx = 0;
                    avail = width;
                    var row = new RectangleF(0, barH, width, barH);
                    _areas.Add(row);
                    Grow(row);
                    draws.Add(g =>
                    {
                        Fill(g, row, Panel);
                        Fill(g, new RectangleF(0, row.Bottom - frame, width, frame), Frame);
                    });
                    barBottom = row.Bottom - frame;
                    _under = row.Bottom + pad;
                }
                // a narrow window: the value goes first, then the key (the panel shows it), then the heading
                if (Need() > avail) value = "";
                if (Need() > avail) key = "";
                if (Need() > avail) head = "";
                if (Need() > avail) tail = pad;
                // still too long (SELECT / MOVE AN OBJECT): cut the tool's name so it stops short of HIDE F1, whole words
                // first (SELECT / MOVE) as long as two are left, else a cut with "..."
                string full = tool;
                if (Need() > avail) tool = tool.Replace(" AN ", " ").Replace(" A ", " ").Replace(" THE ", " ");
                while (Need() > avail && tool.Contains(' '))
                    tool = tool[..tool.LastIndexOf(' ')].TrimEnd(' ', '/', '(', '&', '-');
                if (Need() > avail || (!tool.Contains(' ') && full.Contains(' ')))
                {
                    tool = full;
                    for (int n = full.Length - 1; n > 0; n--)
                    {
                        tool = full[..n].TrimEnd(' ', '/', '(', '&', '-') + "...";
                        if (Need() <= avail) break;
                    }
                }
                var r = Snap(new RectangleF(mx, rowY, Math.Max(0, Math.Min(avail, Need())), barH - frame));
                _hits.Add((r, Zone.Tool, 0));
                bool hov = _hover.Zone == Zone.Tool;
                if (rowY == 0) seps.Add(r.Right);
                else
                {
                    var sep = new RectangleF(MathF.Round(r.Right), rowY, thin, barH - frame);
                    draws.Add(g => Fill(g, sep, Frame));
                }
                draws.Add(g =>
                {
                    if (hov) Fill(g, r, Hover);
                    float px = r.X + pad * 2;
                    if (head.Length > 0)
                    {
                        Say(g, head, px, r, Hint);
                        px += W(head) + pad * 2;
                    }
                    Say(g, tool, px, r, Value);
                    px += W(tool);
                    if (value.Length > 0)
                    {
                        Say(g, value, px + pad * 2, r, Label);
                        px += pad * 2 + W(value);
                    }
                    if (key.Length > 0) KeyBox(g, KeyRect(px + pad * 2, r, KeyW(key)), key, true);
                });
            }
            draws.Add(g =>
            {
                foreach (float sx in seps) Fill(g, new RectangleF(MathF.Round(sx), 0, thin, barH - frame), Frame);
            });
        }

        // the open category's panel straight under its section, always inside the window (owner 2026-11-26: FILE & PLAY's
        // second column ran off the right edge; then "made some menus far too small ... there needs to be a compromise"):
        // at the bar's text size with long rows wrapped onto 2 lines and up to 4 columns, else a size smaller with up to 3
        // lines, then any number, and only then smaller still
        if (Visible && _cat >= 0)
        {
            bool done = CategoryPanel(k, 3, false);
            for (int kp = k - 1; kp >= 1 && !done; kp--) done = CategoryPanel(kp, 3, false) || CategoryPanel(kp, int.MaxValue, false);
            if (!done) CategoryPanel(1, int.MaxValue, true);
        }

        // false (nothing added) when the panel at this text size can't fit the window (force: draw it anyway)
        bool CategoryPanel(int k, int maxLines, bool force)
        {
            float W(string t) => font.Measure(t, k);
            float u = k;
            float pad = 6 * u, rowH = 14 * u, headH = 14 * u;
            float frame = MathF.Round(1.5f * u), thin = Math.Max(1, MathF.Round(0.75f * u));
            float keyPad = 5 * u;
            float KeyW(string key) => key.Length == 0 ? 0 : W(key) + keyPad * 2;
            IReadOnlyList<MapEditorMenu.Item> items = _menu.Categories[_cat].Items;
            RectangleF catRect = _hits.First(h => h.Zone == Zone.Category && h.Index == _cat).Rect;
            float markW = 8 * u, arrowW = 6 * u;
            float py = barBottom;
            bool note = !_screen.HasTextures && items.Any(i => !i.IsEnabled);
            float availH = bottom - py - frame * 2 - pad - (note ? headH : 0), availW = width - frame * 2;
            float spaceW = Math.Max(u, W("A A") - W("AA")), minText = W("MMMMMMMMMMMM");   // a wrapped row keeps 12 letters at least
            int count = items.Count;
            if (count == 0) return true;
            var head = new bool[count];
            var labels = new string[count];
            var values = new string[count];
            var keys = new string[count];
            var natText = new float[count];   // a row's label + value on one line
            float keyAll = 0;
            for (int n = 0; n < count; n++)
            {
                MapEditorMenu.Item i = items[n];
                head[n] = i.Kind == MapEditorMenu.Kind.Header;
                labels[n] = Up(i.Label);
                string v = Up(i.Value?.Invoke() ?? "");
                values[n] = head[n] ? v : Clip(v, 48);
                keys[n] = head[n] ? "" : Up(i.Key);
                natText[n] = W(labels[n]) + (values[n].Length > 0 ? pad * 2 + W(values[n]) : 0);
                keyAll = Math.Max(keyAll, KeyW(keys[n]));
            }
            // a row's room left of its text (the tool square) and right of it (the key box, if it has one, and the pick list arrow)
            float Left(int n) => head[n] ? pad : pad + markW;
            float Right(int n, float keyW) => head[n] ? pad : keys[n].Length == 0 ? pad + arrowW + pad : pad * 3 + keyW + pad + arrowW + pad;   // a row with no key runs into the key column
            float Tall(int n, int lines) => (head[n] ? headH : rowH) + (lines - 1) * rowH;

            // the label, then the value (a wider gap between), in lines no wider than w: each line's runs (x, text, is the value)
            List<List<(float X, string Text, bool Val)>> Flow(int n, float w)
            {
                var lines = new List<List<(float X, string Text, bool Val)>> { new() };
                float x = 0;
                bool lastVal = false;
                var words = labels[n].Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(t => (Word: t, Val: false))
                    .Concat(values[n].Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(t => (Word: t, Val: true)));
                foreach ((string word, bool val) in words)
                {
                    float ww = W(word);
                    List<(float X, string Text, bool Val)> line = lines[^1];
                    float gap = line.Count == 0 ? 0 : val != lastVal ? pad * 2 : spaceW;
                    if (line.Count > 0 && x + gap + ww > w)
                    {
                        line = new();
                        lines.Add(line);
                        x = 0;
                        gap = 0;
                    }
                    if (line.Count > 0 && val == lastVal) line[^1] = (line[^1].X, line[^1].Text + " " + word, val);
                    else line.Add((x + gap, word, val));
                    x += gap + ww;
                    lastVal = val;
                }
                return lines;
            }

            // where each column starts for these heights: a new column before a section's header (inside a section only
            // when the section alone is taller than the limit, never right under its header)
            List<int> Columns(float[] h, float limit)
            {
                var starts = new List<int> { 0 };
                float colH = 0;
                for (int s = 0; s < count;)
                {
                    int e = s + 1;
                    while (e < count && !head[e]) e++;
                    float hb = 0;
                    for (int n = s; n < e; n++) hb += h[n];
                    if (colH > 0 && colH + hb > limit)
                    {
                        starts.Add(s);
                        colH = 0;
                    }
                    if (hb <= limit) colH += hb;
                    else
                    {
                        for (int n = s; n < e; n++)
                        {
                            if (colH > 0 && colH + h[n] > limit && n > s + 1)
                            {
                                starts.Add(n);
                                colH = 0;
                            }
                            colH += h[n];
                        }
                    }
                    s = e;
                }
                return starts;
            }

            // at most cols columns no taller than the window allows, as even as the sections let them be
            List<int>? Split(float[] h, int cols, bool loose)
            {
                if (Columns(h, availH).Count > cols) return loose ? Columns(h, availH) : null;
                float lo = Math.Max(h.Max(), h.Sum() / cols), hi = availH;
                if (lo >= hi) return Columns(h, hi);
                for (int it = 0; it < 20; it++)
                {
                    float mid = (lo + hi) / 2;
                    if (Columns(h, mid).Count <= cols) hi = mid;
                    else lo = mid;
                }
                return Columns(h, hi);
            }

            // the widest width every column can have so they add up to the budget (the narrow ones keep theirs)
            static float WaterFill(float[] widths, float budget)
            {
                float[] sorted = widths.OrderBy(w => w).ToArray();
                float used = 0;
                for (int j = 0; j < sorted.Length; j++)
                {
                    float c = (budget - used) / (sorted.Length - j);
                    if (c <= sorted[j]) return Math.Max(1, c);
                    used += sorted[j];
                }
                return sorted[^1];
            }

            // the panel in cols columns, long rows wrapped onto at most maxLines lines so it fits the window; null when it can't
            // (loose: whatever it comes to, the last resort)
            (List<int> Starts, float[] ColW, float[] KeyW, List<List<(float X, string Text, bool Val)>>[] Lines, float ColH)? Try(int cols, int maxLines, bool loose)
            {
                float cap = float.MaxValue;
                for (int iter = 0; iter < 8; iter++)
                {
                    var h = new float[count];
                    for (int n = 0; n < count; n++)
                    {
                        if (cap == float.MaxValue)
                        {
                            h[n] = Tall(n, 1);
                            continue;
                        }
                        float tw = Math.Max(1, cap - Left(n) - Right(n, keyAll));
                        if (!loose && tw < minText && natText[n] > tw) return null;
                        h[n] = Tall(n, natText[n] <= tw ? 1 : Flow(n, tw).Count);
                    }
                    List<int>? starts = Split(h, cols, loose);
                    if (starts == null) return null;
                    int nc = starts.Count;
                    var nat = new float[nc];
                    var kw = new float[nc];
                    for (int j = 0; j < nc; j++)
                    {
                        int to = j + 1 < nc ? starts[j + 1] : count;
                        for (int n = starts[j]; n < to; n++) kw[j] = Math.Max(kw[j], KeyW(keys[n]));
                        for (int n = starts[j]; n < to; n++) nat[j] = Math.Max(nat[j], Left(n) + natText[n] + Right(n, kw[j]));
                    }
                    float budget = availW - pad * (nc - 1);
                    float[] colW = nat.Select(w => Math.Min(w, cap)).ToArray();
                    if (colW.Sum() > budget + 0.5f && iter < 7)
                    {
                        cap = WaterFill(nat, budget);   // too wide: wrap the widest columns down to what fits, then split again
                        continue;
                    }
                    var lines = new List<List<(float X, string Text, bool Val)>>[count];
                    float colH = 0;
                    for (int j = 0; j < nc; j++)
                    {
                        int to = j + 1 < nc ? starts[j + 1] : count;
                        float ch = 0;
                        for (int n = starts[j]; n < to; n++)
                        {
                            float tw = Math.Max(1, colW[j] - Left(n) - Right(n, kw[j]));
                            if (!loose && tw < minText && natText[n] > tw) return null;
                            lines[n] = Flow(n, natText[n] <= tw ? float.MaxValue : tw);
                            if (!loose && lines[n].Count > maxLines) return null;
                            ch += Tall(n, lines[n].Count);
                        }
                        colH = Math.Max(colH, ch);
                    }
                    if (!loose && (colH > availH || colW.Sum() > budget + 0.5f)) return null;
                    return (starts, colW, kw, lines, colH);
                }
                return null;
            }

            // the fewest columns that fit at this size
            (List<int> Starts, float[] ColW, float[] KeyW, List<List<(float X, string Text, bool Val)>>[] Lines, float ColH)? layout = null;
            for (int cols = 1; cols <= 4 && layout == null; cols++) layout = Try(cols, maxLines, false);
            if (layout == null)
            {
                if (!force) return false;
                layout = Try(2, int.MaxValue, true);
            }
            (List<int> colStarts, float[] colWs, float[] colKeys, List<List<(float X, string Text, bool Val)>>[] lineSets, float colsH) = layout!.Value;
            int ncols = colStarts.Count;
            float pw = frame + colWs.Sum() + pad * (ncols - 1) + frame;   // a rule and a gap between columns
            float px = Math.Max(0, Math.Min(catRect.X, width - pw));
            float ph = frame + pad / 2 + colsH + pad / 2 + frame + (note ? headH : 0);
            var panel = Snap(new RectangleF(px, py, pw, ph));
            _areas.Add(panel);
            Grow(panel);
            draws.Add(g =>
            {
                Fill(g, panel, Panel);
                Outline(g, panel, Frame, frame);
            });
            float inX = panel.X + frame;
            for (int j = 0; j < ncols; j++)
            {
                if (j > 0)
                {
                    var rule = new RectangleF(MathF.Round(inX - pad / 2), panel.Y + frame + pad / 2, thin, colsH);
                    draws.Add(g => Fill(g, rule, Rule));
                }
                float inW = colWs[j], keyW = colKeys[j];
                float y = panel.Y + frame + pad / 2;
                int to = j + 1 < ncols ? colStarts[j + 1] : count;
                for (int n = colStarts[j]; n < to; n++)
                {
                    MapEditorMenu.Item i = items[n];
                    List<List<(float X, string Text, bool Val)>> lines = lineSets[n];
                    float tall = Tall(n, lines.Count);
                    if (head[n])
                    {
                        // a section header: cream, a rule under it, its setting's value (if any) in white
                        var hr = new RectangleF(inX, y, inW, tall);
                        draws.Add(g =>
                        {
                            for (int l = 0; l < lines.Count; l++)
                            {
                                var lr = new RectangleF(hr.X, hr.Y + l * rowH, hr.Width, l == 0 ? headH : rowH);
                                foreach ((float rx, string text, bool val) in lines[l]) Say(g, text, hr.X + pad + rx, lr, val ? Value : Cream);
                            }
                            Fill(g, new RectangleF(hr.X + pad, hr.Bottom - thin - u, hr.Width - pad * 2, thin), Rule);
                        });
                        y += tall;
                        continue;
                    }
                    var r = Snap(new RectangleF(inX, y, inW, tall));
                    var first = Snap(new RectangleF(inX, y, inW, rowH));   // the key, the tool square and the arrow sit on the first line
                    _hits.Add((r, Zone.Row, n));
                    bool enabled = i.IsEnabled, hov = _hover.Zone == Zone.Row && _hover.Index == n, open = _list == n;
                    bool current = i.Kind == MapEditorMenu.Kind.Tool && i == _menu.Tool;
                    bool live = enabled && i.Kind != MapEditorMenu.Kind.Info;
                    string key = keys[n];
                    float kwj = keyW;
                    draws.Add(g =>
                    {
                        if (open) Fill(g, r, Picked);
                        else if (hov && live) Fill(g, r, Hover);
                        // a click tool: a square, filled when it's the one a left click uses now
                        if (i.Kind == MapEditorMenu.Kind.Tool)
                        {
                            float d = 4 * u;
                            var sq = new RectangleF(first.X + pad, MathF.Round(first.Y + (rowH - d) / 2), d, d);
                            if (current) Fill(g, sq, enabled ? Label : Off);
                            else Outline(g, sq, enabled ? Rust : Off, thin);
                        }
                        Color lc = !enabled ? Off : open || current ? Value : hov && live ? Cream : Label;
                        float lx = r.X + pad + markW;
                        for (int l = 0; l < lines.Count; l++)
                        {
                            var lr = new RectangleF(r.X, r.Y + l * rowH, r.Width, rowH);
                            foreach ((float rx, string text, bool val) in lines[l]) Say(g, text, lx + rx, lr, val ? (enabled ? Value : Off) : lc);
                        }
                        if (key.Length > 0)
                        {
                            float kx = first.Right - pad - arrowW - pad - kwj;
                            KeyBox(g, KeyRect(kx + (kwj - KeyW(key)) / 2, first, KeyW(key)), key, enabled);
                        }
                        if (i.Kind == MapEditorMenu.Kind.Choice) Arrow(g, first.Right - pad - arrowW, first, open ? Value : enabled ? Rust : Off);
                    });
                    y += tall;
                }
                inX += inW + pad;
            }
            if (note)
            {
                var nr = new RectangleF(panel.X + frame, panel.Y + frame + pad / 2 + colsH, pw - frame * 2, headH);
                draws.Add(g => Say(g, "DIMMED: IMPORT THE GAMES FOR TEXTURES", nr.X + pad, nr, Off));
            }

            // the open pick list to the right of its row, in columns if it's taller than the window allows
            if (_list >= 0 && _list < items.Count)
            {
                MapEditorScreen.Setting set = items[_list].Setting;
                bool own = items[_list].Options != null;     // the menu's own list (ring slots, the wheel): no swatches
                IReadOnlyList<string> choices = _menu.ChoicesOf(items[_list]);
                int chosen = _menu.ChosenOf(items[_list]);
                RectangleF rowRect = _hits.First(h => h.Zone == Zone.Row && h.Index == _list).Rect;
                bool swatches = !own && Enumerable.Range(0, choices.Count).Any(c => _screen.ChoiceSwatch(set, c) != null);
                float swW = swatches ? rowH - 4 * u + pad : 0, checkW = 8 * u;
                // owner 2026-11-26: "the element popup is hard to read over the menu behind it and the text is cutoff":
                // the list is solid (the panel under it doesn't show through) and keeps whole entries up to ListClip letters
                float colW = pad + checkW + swW + choices.Select(c => W(Clip(Up(c), ListClip))).DefaultIfEmpty(0).Max() + pad * 2;
                float avail = Math.Max(rowH * 4, bottom - barBottom - frame);
                int perCol = Math.Max(1, (int)((avail - pad - frame * 2) / rowH));
                int cols = Math.Max(1, (choices.Count + perCol - 1) / perCol);
                int rows = Math.Max(1, Math.Min(choices.Count, perCol));
                float lh = frame * 2 + pad + rows * rowH;
                // to the right of the panel, or its left when that runs off the window (the right-hand menus)
                float lw = colW * cols + frame * 2;
                float lx = panel.Right - frame;
                if (lx + lw > width) lx = Math.Max(0, Math.Min(panel.X + frame - lw, width - lw));
                float ly = Math.Max(barBottom, Math.Min(rowRect.Y - frame - pad / 2, bottom - lh));
                var list = Snap(new RectangleF(lx, ly, lw, lh));
                _areas.Add(list);
                Grow(list);
                draws.Add(g =>
                {
                    Fill(g, list, ListBack);
                    Outline(g, list, Rust, frame);
                });
                for (int c = 0; c < choices.Count; c++)
                {
                    var r = Snap(new RectangleF(list.X + frame + (c / perCol) * colW, list.Y + frame + pad / 2 + (c % perCol) * rowH, colW, rowH));
                    _hits.Add((r, Zone.Choice, c));
                    bool hov = _hover.Zone == Zone.Choice && _hover.Index == c, on = c == chosen;
                    string label = Clip(Up(choices[c]), ListClip);
                    (byte[] Rgba, int Width, int Height)? sw = own ? null : _screen.ChoiceSwatch(set, c);
                    draws.Add(g =>
                    {
                        if (on) Fill(g, r, Picked);
                        else if (hov) Fill(g, r, Hover);
                        float d = 4 * u;
                        var sq = new RectangleF(r.X + pad, MathF.Round(r.Y + (rowH - d) / 2), d, d);
                        if (on) Fill(g, sq, Value);
                        else Outline(g, sq, Rust, thin);
                        float tx = r.X + pad + checkW;
                        if (sw is { } img)
                        {
                            float sd = rowH - 4 * u;
                            var dst = new RectangleF(tx, r.Y + 2 * u, sd, sd);
                            InterpolationMode mode = g.InterpolationMode;
                            g.InterpolationMode = InterpolationMode.NearestNeighbor;
                            g.PixelOffsetMode = PixelOffsetMode.Half;
                            g.DrawImage(Swatch(img.Rgba, img.Width, img.Height), dst);
                            g.InterpolationMode = mode;
                            g.PixelOffsetMode = PixelOffsetMode.Default;
                            Outline(g, dst, Rust, thin);
                        }
                        Say(g, label, tx + swW, r, on ? Value : hov ? Cream : Label);
                    });
                }
            }
            return true;

            // the drawing helpers below, at the panel's text size
            void Say(Graphics g, string text, float x, RectangleF row, Color color) =>
                font.Draw(g, text, x, row.Y + (row.Height - 7 * u) / 2, color, k);
            RectangleF KeyRect(float x, RectangleF row, float w) => Snap(new RectangleF(x, row.Y + 2 * u, w, row.Height - 4 * u));
            void KeyBox(Graphics g, RectangleF r, string key, bool enabled)
            {
                Fill(g, r, Well);
                Outline(g, r, enabled ? Rust : Off, thin);
                Say(g, key, r.X + (r.Width - W(key)) / 2, r, enabled ? Value : Off);
            }
            void Arrow(Graphics g, float x, RectangleF row, Color color)
            {
                float h = 6 * u, cy = row.Y + row.Height / 2;
                using var b = new SolidBrush(color);
                g.FillPolygon(b, new[] { new PointF(x, cy - h / 2), new PointF(x + h / 2, cy), new PointF(x, cy + h / 2) });
            }
        }

        int bw = Math.Max(1, Math.Min(width, (int)Math.Ceiling(maxX))), bh = Math.Max(1, Math.Min(height, (int)Math.Ceiling(maxY)));
        using var bmp = new Bitmap(bw, bh, PixelFormat.Format32bppArgb);
        using (Graphics g = Gdi.Begin(bmp))
        {
            g.SmoothingMode = SmoothingMode.None;   // square, pixel-sharp boxes like the menus'
            g.Clear(Color.Transparent);
            foreach (Action<Graphics> d in draws) d(g);
        }
        return Gdi.ToImage(bmp);

        // text centred on a row's height, its left edge at x
        void Say(Graphics g, string text, float x, RectangleF row, Color color) =>
            font.Draw(g, text, x, row.Y + (row.Height - 7 * u) / 2, color, k);

        // a key in its box, as the CONTROLS page shows a binding
        RectangleF KeyRect(float x, RectangleF row, float w) => Snap(new RectangleF(x, row.Y + 2 * u, w, row.Height - 4 * u));
        void KeyBox(Graphics g, RectangleF r, string key, bool enabled)
        {
            Fill(g, r, Well);
            Outline(g, r, enabled ? Rust : Off, thin);
            Say(g, key, r.X + (r.Width - W(key)) / 2, r, enabled ? Value : Off);
        }

        // the menus' little rust arrow (the CONTROLS page's value arrows), pointing right
        void Arrow(Graphics g, float x, RectangleF row, Color color)
        {
            float h = 6 * u, cy = row.Y + row.Height / 2;
            using var b = new SolidBrush(color);
            g.FillPolygon(b, new[] { new PointF(x, cy - h / 2), new PointF(x + h / 2, cy), new PointF(x, cy + h / 2) });
        }
    }

    static RectangleF Snap(RectangleF r) => RectangleF.FromLTRB(MathF.Round(r.Left), MathF.Round(r.Top), MathF.Round(r.Right), MathF.Round(r.Bottom));

    static void Fill(Graphics g, RectangleF r, Color c)
    {
        using var b = new SolidBrush(c);
        g.FillRectangle(b, r);
    }

    // a square frame drawn inside the rectangle, t pixels thick
    static void Outline(Graphics g, RectangleF r, Color c, float t)
    {
        Fill(g, new RectangleF(r.X, r.Y, r.Width, t), c);
        Fill(g, new RectangleF(r.X, r.Bottom - t, r.Width, t), c);
        Fill(g, new RectangleF(r.X, r.Y + t, t, r.Height - t * 2), c);
        Fill(g, new RectangleF(r.Right - t, r.Y + t, t, r.Height - t * 2), c);
    }

    // the menus are capitals throughout
    static string Up(string t) => t.ToUpperInvariant();

    static string Clip(string t, int max) => t.Length <= max ? t : t[..(max - 3)] + "...";

    // a texture (straight RGBA) as a GDI bitmap, kept for the next redraw
    Bitmap Swatch(byte[] rgba, int w, int h)
    {
        if (_swatches.TryGetValue(rgba, out Bitmap? bmp)) return bmp;
        bmp = new Bitmap(w, h, PixelFormat.Format32bppArgb);
        BitmapData data = bmp.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
        var bgra = new byte[w * h * 4];
        for (int i = 0; i + 3 < bgra.Length && i + 3 < rgba.Length; i += 4)
        {
            bgra[i] = rgba[i + 2];
            bgra[i + 1] = rgba[i + 1];
            bgra[i + 2] = rgba[i];
            bgra[i + 3] = 255;   // a swatch shows the colour even where the texture is see-through
        }
        for (int y = 0; y < h; y++) System.Runtime.InteropServices.Marshal.Copy(bgra, y * w * 4, data.Scan0 + y * data.Stride, w * 4);
        bmp.UnlockBits(data);
        _swatches[rgba] = bmp;
        return bmp;
    }
}
