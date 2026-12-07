using System;
using System.Collections.Generic;
using Android.Content;
using Android.Graphics;
using Android.Util;
using Android.Views;
using MphRecomp.Config;

// CONTROLS > TOUCH > EDIT TOUCH LAYOUT (owner 2026-11-15, wave 2, for finRatman): the touch controls' layout editor, a
// full-screen view on top of the paused game (CampaignActivity: the pause menu's row) or the main menu (GameActivity,
// with a MATCH / CAMPAIGN switch). Every button of the layout shows, the ones that come and go (the drone's LASER, TALK,
// CHAT, OMEGA, ZOOM, SPIDER) with a caption saying when.
//
// Drag a button to move it (it stays exactly where the finger leaves it: the 1/48-height grid snap on let-go is off,
// owner 2026-11-30 "Yes, remove it", as the HUD editor's snapping; SnapOnLetGo brings it back); tap it to pick it, then pinch it with a second
// finger or drag the SIZE slider to size it (no corner handles, owner 2026-11-30: as the HUD editor, too easy to grab
// one instead of the button), OPACITY to fade it, HIDE to take it off the screen (a hidden button shows here as a
// dashed ghost, so it can come back) and RESET BUTTON to put it back as shipped. ALL BUTTONS fades the whole layout;
// HIDE ALL / SHOW ALL hide or show every button of the layout (owner 2026-11-29: "touch layout editor needs a hide all
// and show all"). LABELS: WORDS / PICTURES has every button show its word or its picture (owner 2026-11-29, the
// owner's picks; TouchPictures.cs), here at once and in play after SAVE (RecompSettings.TouchPictures).
// The panel holding these moves by its title bar and gets out of the way while a button is dragged. SAVE writes the
// edits to RecompSettings.TouchLayouts / TouchOpacity (MatchTouchOverlay.ReloadSettings applies them) and keeps the
// editor open; EXIT (or Back) leaves, asking once if anything changed since the last SAVE (owner 2026-11-29: "save needs
// to be separate from quit").
//
// UNDO / REDO (owner 2026-11-30: "an undo and redo function to both"): one step per finished touch (a drag, a pinch, a
// slider slide, a tap on a box), both layouts + ALL BUTTONS + LABELS kept per step. TRY IT (the main menu only: owner
// 2026-11-30, "add try it to touch controls editor") saves and opens TRY CONTROLS' own pop-up (the editor steps aside
// while the pop-up is up: the menus underneath draw it, FrontendRenderer); the run's Start comes back to the editor
// where it was (ResumeAt: the layout tab, the picked button, the panel, the undo steps).
//
// A moved button is stored as an offset from the screen's nearest anchor (corner, edge or centre) in screen heights
// (Config/LayoutEdit.cs), so a layout made on one screen shape stays sensible on another.
namespace MphRecomp.App;

internal sealed class TouchLayoutEditor : View
{
    enum Part { None, Header, MatchTab, CampaignTab, Size, Opacity, Hide, Reset, All, HideAll, ShowAll, Words, Pictures, Undo, Redo, ResetAll, Try, Cancel, Save }
    enum Drag { None, Pending, Button, Pinch, Panel, Slider, Tap }

    static readonly Color Accent = Color.Argb(255, 255, 208, 64);

    readonly string _settingsPath;
    readonly bool _allowSwitch;
    readonly Action<bool> _closed;
    // working copies of the two layouts' edits ([0] match, [1] campaign) and ALL BUTTONS (0.1-1)
    readonly Dictionary<string, LayoutEdit>[] _layouts = { new(), new() };
    float _all;
    bool _pictures; // LABELS: PICTURES (both layouts)
    bool _campaign;
    MatchTouchOverlay.Spot[] _spots;
    int _selected = -1;
    bool _dirty, _confirmCancel, _confirmResetAll, _closedOnce, _saveFailed;
    // a SAVE went through this time (the host reloads the settings when it closes); SAVED shows until the next change
    bool _savedAny, _savedShown;

    int _pointer = -1;
    Drag _drag;
    Part _part;
    float _downX, _downY, _grabX, _grabY, _startDist, _startScale;
    float _panelX = float.NaN, _panelY;
    readonly RectF _panel = new();
    RectF _nameRow = new(), _labelsRow = new();
    readonly Dictionary<Part, RectF> _rects = new();

    readonly float _dp;
    readonly Paint _fill = new() { AntiAlias = true };
    readonly Paint _ring = new() { AntiAlias = true, StrokeWidth = 4 };
    readonly Paint _ghost = new() { AntiAlias = true };
    readonly Paint _line = new() { AntiAlias = true };
    readonly Paint _text = new() { AntiAlias = true, TextAlign = Paint.Align.Center, Color = Color.White };
    readonly Paint _left = new() { AntiAlias = true, TextAlign = Paint.Align.Left, Color = Color.White };

    // TRY IT (GameActivity sets it: the main menu only)
    public Action? Try;

    // ---- UNDO / REDO ----

    internal sealed record HistState(Dictionary<string, LayoutEdit>[] Layouts, float All, bool Pictures);

    List<HistState> _undo = new(), _redo = new();
    HistState? _histNow;
    string _histKey = "";

    HistState HistTake() => new(new[] { CopyOf(_layouts[0]), CopyOf(_layouts[1]) }, _all, _pictures);

    static Dictionary<string, LayoutEdit> CopyOf(Dictionary<string, LayoutEdit> from)
    {
        var to = new Dictionary<string, LayoutEdit>();
        foreach ((string label, LayoutEdit edit) in from) to[label] = edit.Copy();
        return to;
    }

    // (by hand, not JSON: plain fields, and nothing for the trimmer to drop)
    string HistKeyNow()
    {
        var sb = new System.Text.StringBuilder();
        foreach (Dictionary<string, LayoutEdit> layout in _layouts)
        {
            var labels = new List<string>(layout.Keys);
            labels.Sort(StringComparer.Ordinal);
            foreach (string label in labels)
            {
                LayoutEdit e = layout[label];
                sb.Append(label).Append(':').Append(e.X).Append(',').Append(e.Y).Append(',').Append(e.Anchor).Append(',')
                    .Append(e.Scale).Append(',').Append(e.Opacity).Append(',').Append(e.Hidden).Append(',').Append(e.Shown).Append(';');
            }
            sb.Append('#');
        }
        return sb.Append(_all).Append('|').Append(_pictures).ToString();
    }

    // a finished touch: a step if anything changed
    void HistCommit()
    {
        string key = HistKeyNow();
        if (_histNow == null)
        {
            (_histNow, _histKey) = (HistTake(), key);
            return;
        }
        if (key == _histKey) return;
        _undo.Add(_histNow);
        if (_undo.Count > 100) _undo.RemoveAt(0);
        _redo.Clear();
        (_histNow, _histKey) = (HistTake(), key);
    }

    void HistMove(List<HistState> from, List<HistState> to)
    {
        HistCommit();
        if (from.Count == 0 || _histNow == null) return;
        to.Add(_histNow);
        HistState s = from[^1];
        from.RemoveAt(from.Count - 1);
        for (int i = 0; i < 2; i++)
        {
            _layouts[i].Clear();
            foreach ((string label, LayoutEdit edit) in s.Layouts[i]) _layouts[i][label] = edit.Copy();
        }
        _all = s.All;
        _pictures = s.Pictures;
        _dirty = true;
        _savedShown = false;
        (_histNow, _histKey) = (s, HistKeyNow());
    }

    // ---- TRY IT: where the editor was, kept over the run (GameActivity puts it back when it reopens the editor) ----

    internal sealed record Spot(bool Campaign, int Selected, float PanelX, float PanelY, List<HistState> Undo, List<HistState> Redo);

    public static Spot? ResumeAt;

    public void Resume(Spot at)
    {
        if (at.Campaign != _campaign && _allowSwitch)
        {
            _campaign = at.Campaign;
            _spots = MatchTouchOverlay.Spots(_campaign);
        }
        _selected = at.Selected < _spots.Length ? at.Selected : -1;
        (_panelX, _panelY) = (at.PanelX, at.PanelY);
        (_undo, _redo) = (at.Undo, at.Redo);
        (_histNow, _histKey) = (HistTake(), HistKeyNow());
        Log.Info("MPHTouch", $"touch layout editor: back from TRY IT ({(_campaign ? "campaign" : "match")}, button {_selected}, {_undo.Count} undo steps)");
    }

    public TouchLayoutEditor(Context context, bool campaign, string settingsPath, bool allowSwitch, Action<bool> closed)
        : base(context)
    {
        _settingsPath = settingsPath;
        _allowSwitch = allowSwitch;
        _closed = closed;
        _campaign = campaign;
        _spots = MatchTouchOverlay.Spots(campaign);
        _dp = context.Resources?.DisplayMetrics?.Density ?? 2;
        RecompSettings settings = RecompSettings.Load(settingsPath);
        for (int i = 0; i < 2; i++)
        {
            if (settings.TouchLayouts != null && settings.TouchLayouts.TryGetValue(MatchTouchOverlay.LayoutKey(i == 1),
                out Dictionary<string, LayoutEdit>? edits) && edits != null)
            {
                foreach ((string label, LayoutEdit edit) in edits)
                {
                    if (edit != null) _layouts[i][label] = edit.Copy();
                }
            }
        }
        _all = Math.Clamp(settings.TouchOpacity, 10, 100) / 100f;
        _pictures = settings.TouchPictures;
        _ring.SetStyle(Paint.Style.Stroke);
        _ghost.SetStyle(Paint.Style.Stroke);
        _ghost.StrokeWidth = 2 * _dp;
        _ghost.SetPathEffect(new DashPathEffect(new[] { 6 * _dp, 5 * _dp }, 0));
        _line.SetStyle(Paint.Style.Stroke);
        _text.SetTypeface(Typeface.DefaultBold);
        _text.SetShadowLayer(1.5f * _dp, 0, 1 * _dp, Color.Argb(170, 0, 0, 0)); // as the overlay's labels (MatchTouchOverlay)
        _left.SetTypeface(Typeface.DefaultBold);
        (_histNow, _histKey) = (HistTake(), HistKeyNow()); // (UNDO goes back as far as this)
    }

    // the host's Back key: as EXIT
    public void Back()
    {
        Act(Part.Cancel);
        Invalidate();
    }

    Dictionary<string, LayoutEdit> Edits => _layouts[_campaign ? 1 : 0];

    LayoutEdit? EditOf(int i) => Edits.TryGetValue(_spots[i].Label, out LayoutEdit? e) ? e : null;

    LayoutEdit Edit(int i)
    {
        if (!Edits.TryGetValue(_spots[i].Label, out LayoutEdit? e))
        {
            Edits[_spots[i].Label] = e = new LayoutEdit();
        }
        _dirty = true;
        return e;
    }

    // an edit back to "as shipped" leaves no entry
    void Prune(int i)
    {
        if (EditOf(i) is { IsDefault: true }) Edits.Remove(_spots[i].Label);
    }

    (float cx, float cy, float r) PlaceOf(int i)
    {
        MatchTouchOverlay.Spot s = _spots[i];
        return MatchTouchOverlay.Place(s.X, s.Y, s.R, EditOf(i), Width, Height);
    }

    const bool SnapOnLetGo = false; // (owner 2026-11-30: off)

    void SetCentre(int i, float px, float py, bool snap)
    {
        LayoutEdit e = Edit(i);
        float r = _spots[i].R * Height * LayoutEdit.ClampScale(e.Scale);
        if (snap)
        {
            float grid = Height / 48f;
            px = MathF.Round(px / grid) * grid;
            py = MathF.Round(py / grid) * grid;
        }
        // kept whole on the screen
        px = Math.Clamp(px, MathF.Min(r, Width / 2f), MathF.Max(Width - r, Width / 2f));
        py = Math.Clamp(py, MathF.Min(r, Height / 2f), MathF.Max(Height - r, Height / 2f));
        string anchor = LayoutEdit.NearestAnchor(px, py, Width, Height);
        (float x, float y) = LayoutEdit.Unplace(anchor, px, py, Width, Height);
        e.Anchor = anchor;
        e.X = MathF.Round(x, 4);
        e.Y = MathF.Round(y, 4);
    }

    static float Snap20(float v) => MathF.Round(v * 20) / 20; // 5% steps

    void SetScale(int i, float scale)
    {
        Edit(i).Scale = Snap20(LayoutEdit.ClampScale(scale));
        Prune(i);
    }

    void SetOpacity(int i, float opacity)
    {
        Edit(i).Opacity = Snap20(Math.Clamp(opacity, 0.1f, 1f));
        Prune(i);
    }

    int ButtonAt(float x, float y)
    {
        for (int i = _spots.Length - 1; i >= 0; i--) // the one drawn on top first
        {
            (float cx, float cy, float r) = PlaceOf(i);
            r = MathF.Max(r * 1.1f, 20 * _dp);
            if (Sq(x - cx) + Sq(y - cy) <= r * r) return i;
        }
        return -1;
    }

    static float Sq(float v) => v * v;

    float Row => Height * 0.075f;

    void LayoutPanel()
    {
        float row = Row, pad = row * 0.25f, gap = pad * 0.6f;
        float w = MathF.Min(Height * 0.7f, Width - 2 * pad), h = row * 10 + pad * 2;
        if (float.IsNaN(_panelX))
        {
            // left of centre: clear of the shipped layouts' buttons (the right-hand cluster, the top row)
            _panelX = Width * 0.40f - w / 2;
            _panelY = (Height - h) / 2;
        }
        _panelX = Math.Clamp(_panelX, 0, MathF.Max(0, Width - w));
        _panelY = Math.Clamp(_panelY, 0, MathF.Max(0, Height - h));
        _panel.Set(_panelX, _panelY, _panelX + w, _panelY + h);
        float l = _panelX + pad, r = _panelX + w - pad, t = _panelY + pad;
        RectF RowRect(int n) => new(l, t + n * row, r, t + (n + 1) * row - gap);
        _rects.Clear();
        RectF header = RowRect(0);
        if (_allowSwitch)
        {
            float mid = l + (r - l) * 0.4f, half = (r - mid) / 2;
            _rects[Part.Header] = new RectF(l, header.Top, mid - gap, header.Bottom);
            _rects[Part.MatchTab] = new RectF(mid, header.Top, mid + half - gap / 2, header.Bottom);
            _rects[Part.CampaignTab] = new RectF(mid + half + gap / 2, header.Top, r, header.Bottom);
        }
        else
        {
            _rects[Part.Header] = header;
        }
        _nameRow = RowRect(1);
        _rects[Part.Size] = RowRect(2);
        _rects[Part.Opacity] = RowRect(3);
        RectF buttons = RowRect(4);
        _rects[Part.Hide] = new RectF(l, buttons.Top, (l + r) / 2 - gap / 2, buttons.Bottom);
        _rects[Part.Reset] = new RectF((l + r) / 2 + gap / 2, buttons.Top, r, buttons.Bottom);
        _rects[Part.All] = RowRect(5);
        RectF every = RowRect(6);
        _rects[Part.HideAll] = new RectF(l, every.Top, (l + r) / 2 - gap / 2, every.Bottom);
        _rects[Part.ShowAll] = new RectF((l + r) / 2 + gap / 2, every.Top, r, every.Bottom);
        // LABELS: its words left, as the sliders' (DrawPanel), WORDS / PICTURES on the right as the layout tabs
        RectF labels = RowRect(7);
        float lmid = l + (r - l) * 0.4f, lhalf = (r - lmid) / 2;
        _labelsRow = labels;
        _rects[Part.Words] = new RectF(lmid, labels.Top, lmid + lhalf - gap / 2, labels.Bottom);
        _rects[Part.Pictures] = new RectF(lmid + lhalf + gap / 2, labels.Top, r, labels.Bottom);
        RectF undo = RowRect(8);
        _rects[Part.Undo] = new RectF(l, undo.Top, (l + r) / 2 - gap / 2, undo.Bottom);
        _rects[Part.Redo] = new RectF((l + r) / 2 + gap / 2, undo.Top, r, undo.Bottom);
        RectF bottom = RowRect(9);
        if (Try != null)
        {
            // the main menu: RESET ALL | TRY IT | EXIT | SAVE
            float quarter = (r - l + gap) / 4;
            _rects[Part.ResetAll] = new RectF(l, bottom.Top, l + quarter - gap, bottom.Bottom);
            _rects[Part.Try] = new RectF(l + quarter, bottom.Top, l + 2 * quarter - gap, bottom.Bottom);
            _rects[Part.Cancel] = new RectF(l + 2 * quarter, bottom.Top, l + 3 * quarter - gap, bottom.Bottom);
            _rects[Part.Save] = new RectF(l + 3 * quarter, bottom.Top, r, bottom.Bottom);
            return;
        }
        float third = (r - l + gap) / 3;
        _rects[Part.ResetAll] = new RectF(l, bottom.Top, l + third - gap, bottom.Bottom);
        _rects[Part.Cancel] = new RectF(l + third, bottom.Top, l + 2 * third - gap, bottom.Bottom);
        _rects[Part.Save] = new RectF(l + 2 * third, bottom.Top, r, bottom.Bottom);
    }

    Part PartAt(float x, float y)
    {
        foreach ((Part part, RectF rect) in _rects)
        {
            if (rect.Contains(x, y)) return part;
        }
        return Part.None;
    }

    bool Enabled(Part part) => part switch
    {
        Part.Size or Part.Opacity or Part.Hide or Part.Reset => _selected != -1,
        Part.Undo => _undo.Count > 0,
        Part.Redo => _redo.Count > 0,
        _ => true
    };

    bool PanelShown => _drag is not (Drag.Button or Drag.Pinch);

    // a slider's track: right of its label
    (float x0, float x1) Track(RectF r)
    {
        float knob = r.Height() * 0.28f;
        return (r.Left + r.Width() * 0.5f + knob, r.Right - knob);
    }

    void SetSlider(float x)
    {
        (float x0, float x1) = Track(_rects[_part]);
        float t = Math.Clamp((x - x0) / MathF.Max(x1 - x0, 1), 0, 1);
        switch (_part)
        {
        case Part.Size:
            SetScale(_selected, LayoutEdit.MinScale + t * (LayoutEdit.MaxScale - LayoutEdit.MinScale));
            break;
        case Part.Opacity:
            SetOpacity(_selected, 0.1f + t * 0.9f);
            break;
        case Part.All:
            _all = Snap20(0.1f + t * 0.9f);
            _dirty = true;
            break;
        }
    }

    void Act(Part part)
    {
        bool cancel = part == Part.Cancel, resetAll = part == Part.ResetAll;
        if (!cancel) _confirmCancel = false;
        if (!resetAll) _confirmResetAll = false;
        switch (part)
        {
        case Part.MatchTab:
        case Part.CampaignTab:
            bool campaign = part == Part.CampaignTab;
            if (campaign != _campaign)
            {
                _campaign = campaign;
                _spots = MatchTouchOverlay.Spots(campaign);
                _selected = -1;
            }
            break;
        case Part.Hide:
            if (_selected != -1)
            {
                LayoutEdit e = Edit(_selected);
                e.Hidden = !e.Hidden;
                Prune(_selected);
            }
            break;
        case Part.HideAll:
        case Part.ShowAll:
            bool hide = part == Part.HideAll;
            for (int i = 0; i < _spots.Length; i++)
            {
                if (EditOf(i) is { } had && had.Hidden == hide) continue;
                if (!hide && EditOf(i) == null) continue; // (shown as shipped)
                Edit(i).Hidden = hide;
                Prune(i);
            }
            break;
        case Part.Words:
        case Part.Pictures:
            bool pictures = part == Part.Pictures;
            if (pictures != _pictures)
            {
                _pictures = pictures;
                _dirty = true;
            }
            break;
        case Part.Reset:
            if (_selected != -1 && Edits.Remove(_spots[_selected].Label)) _dirty = true;
            break;
        case Part.ResetAll:
            if (!_confirmResetAll)
            {
                _confirmResetAll = true;
                break;
            }
            _confirmResetAll = false;
            Edits.Clear();
            _all = 1;
            _selected = -1;
            _dirty = true;
            break;
        case Part.Undo:
            HistMove(_undo, _redo);
            break;
        case Part.Redo:
            HistMove(_redo, _undo);
            break;
        case Part.Try:
            if (Try == null) break;
            if (_dirty)
            {
                _saveFailed = !Save();
                if (_saveFailed) break;
                _savedAny = _savedShown = true;
                _dirty = _confirmCancel = false;
            }
            HistCommit();
            ResumeAt = new Spot(_campaign, _selected, _panelX, _panelY, _undo, _redo);
            Log.Info("MPHTouch", "touch layout editor: TRY IT");
            Try();
            break;
        case Part.Cancel:
            if (_dirty && !_confirmCancel)
            {
                _confirmCancel = true;
                break;
            }
            Close(_savedAny);
            break;
        case Part.Save:
            _saveFailed = !Save();
            if (!_saveFailed)
            {
                _savedAny = _savedShown = true;
                _dirty = _confirmCancel = false;
            }
            break;
        }
    }

    void Close(bool saved)
    {
        if (_closedOnce) return;
        _closedOnce = true;
        ResumeAt = null;
        _closed(saved);
    }

    bool Save()
    {
        try
        {
            // the file as it is now (everything else in it stays), with these two settings replaced
            RecompSettings settings = RecompSettings.Load(_settingsPath);
            settings.TouchLayouts ??= new();
            for (int i = 0; i < 2; i++)
            {
                string key = MatchTouchOverlay.LayoutKey(i == 1);
                var keep = new Dictionary<string, LayoutEdit>();
                foreach ((string label, LayoutEdit edit) in _layouts[i])
                {
                    if (!edit.IsDefault) keep[label] = edit;
                }
                if (keep.Count == 0) settings.TouchLayouts.Remove(key);
                else settings.TouchLayouts[key] = keep;
            }
            settings.TouchOpacity = (int)MathF.Round(_all * 100);
            settings.TouchPictures = _pictures;
            settings.Save(_settingsPath);
            Log.Info("MPHTouch", $"touch layout saved: match {_layouts[0].Count} edits, campaign {_layouts[1].Count} edits, " +
                $"all buttons {settings.TouchOpacity}%, labels {(_pictures ? "pictures" : "words")}");
            return true;
        }
        catch (Exception ex)
        {
            Log.Error("MPHTouch", "touch layout save: " + ex);
            return false;
        }
    }

    public override bool OnTouchEvent(MotionEvent? e)
    {
        if (e == null) return true;
        switch (e.ActionMasked)
        {
        case MotionEventActions.Down:
            Down(e.GetPointerId(0), e.GetX(0), e.GetY(0));
            break;
        case MotionEventActions.PointerDown:
            if (e.PointerCount == 2) PinchStart(Span(e));
            break;
        case MotionEventActions.Move:
            if (_drag == Drag.Pinch)
            {
                if (e.PointerCount >= 2 && _selected != -1) SetScale(_selected, _startScale * Span(e) / _startDist);
            }
            else if (_pointer != -1 && e.FindPointerIndex(_pointer) is int index and >= 0)
            {
                MoveTo(e.GetX(index), e.GetY(index));
            }
            break;
        case MotionEventActions.PointerUp:
        case MotionEventActions.Up:
            if (_drag == Drag.Pinch)
            {
                // a finger lifted: the pinch is over (the one left moves nothing until it lifts too)
                _drag = Drag.None;
                _pointer = -1;
            }
            else if (_pointer != -1 && e.GetPointerId(e.ActionIndex) == _pointer)
            {
                Up(e.GetX(e.ActionIndex), e.GetY(e.ActionIndex));
            }
            break;
        case MotionEventActions.Cancel:
            _drag = Drag.None;
            _pointer = -1;
            break;
        }
        if (_drag == Drag.None) HistCommit(); // (a touch finished: one undo step if it changed anything)
        Invalidate();
        return true; // nothing reaches the game or the menu underneath
    }

    static float Span(MotionEvent e) => MathF.Sqrt(Sq(e.GetX(1) - e.GetX(0)) + Sq(e.GetY(1) - e.GetY(0)));

    // a second finger down (owner 2026-11-30: "removal of grab corners for the touch editor and adding pinch to resize"):
    // the picked button (the one the first finger holds, else the one picked before) sizes with the fingers' spread
    void PinchStart(float span)
    {
        if (_selected == -1 || _drag is Drag.Panel or Drag.Slider or Drag.Tap) return;
        // (a drag going on stays where it got to and sizes there: owner 2026-11-30, "it doesnt reset when the pinch starts")
        _drag = Drag.Pinch;
        _startDist = MathF.Max(span, 1);
        _startScale = EditOf(_selected)?.Scale ?? 1;
    }

    void Down(int pointer, float x, float y)
    {
        _pointer = pointer;
        _downX = x;
        _downY = y;
        _part = Part.None;
        _drag = Drag.None;
        LayoutPanel();
        if (_panel.Contains(x, y))
        {
            _part = PartAt(x, y);
            if (_part == Part.Header)
            {
                _drag = Drag.Panel;
                _grabX = x - _panelX;
                _grabY = y - _panelY;
            }
            else if ((_part is Part.Size or Part.Opacity or Part.All) && Enabled(_part))
            {
                _drag = Drag.Slider;
                _confirmCancel = _confirmResetAll = false;
                SetSlider(x);
            }
            else if (_part != Part.None && Enabled(_part))
            {
                _drag = Drag.Tap; // acted on when let go over it
            }
            return;
        }
        _confirmCancel = _confirmResetAll = false;
        int hit = ButtonAt(x, y);
        _selected = hit;
        if (hit != -1)
        {
            (float cx, float cy, _) = PlaceOf(hit);
            _drag = Drag.Pending;
            _grabX = x - cx;
            _grabY = y - cy;
        }
    }

    void MoveTo(float x, float y)
    {
        switch (_drag)
        {
        case Drag.Pending:
            if (Sq(x - _downX) + Sq(y - _downY) < Sq(8 * _dp)) break;
            _drag = Drag.Button;
            goto case Drag.Button;
        case Drag.Button:
            SetCentre(_selected, x - _grabX, y - _grabY, snap: false);
            break;
        case Drag.Panel:
            _panelX = x - _grabX;
            _panelY = y - _grabY;
            break;
        case Drag.Slider:
            SetSlider(x);
            break;
        }
    }

    void Up(float x, float y)
    {
        if (_drag == Drag.Button)
        {
            SetCentre(_selected, x - _grabX, y - _grabY, snap: SnapOnLetGo);
        }
        else if (_drag == Drag.Tap)
        {
            LayoutPanel();
            if (PartAt(x, y) == _part) Act(_part);
        }
        _drag = Drag.None;
        _pointer = -1;
    }

    protected override void OnDraw(Canvas canvas)
    {
        base.OnDraw(canvas);
        float w = Width, h = Height;
        // the dim: lighter over the paused game, so the arena's still there to judge against
        canvas.DrawColor(Color.Argb(_allowSwitch ? 190 : 102, 0, 0, 0));
        _line.StrokeWidth = 1 * _dp;
        for (int i = 1; i < 12; i++)
        {
            _line.Color = Color.Argb(i == 6 ? 45 : 22, 255, 255, 255);
            canvas.DrawLine(0, h * i / 12, w, h * i / 12, _line);
        }
        for (float x = w / 2, step = h / 12; x < w; x += step)
        {
            _line.Color = Color.Argb(x == w / 2 ? 45 : 22, 255, 255, 255);
            canvas.DrawLine(x, 0, x, h, _line);
            if (x > w / 2) canvas.DrawLine(w - x, 0, w - x, h, _line);
        }
        for (int i = 0; i < _spots.Length; i++)
        {
            DrawButton(canvas, i, captionAbove: SharesPlace(i));
        }
        if (_selected != -1)
        {
            (float cx, float cy, float r) = PlaceOf(_selected);
            _ring.Color = Accent;
            _ring.StrokeWidth = 3 * _dp;
            canvas.DrawCircle(cx, cy, r + 3 * _dp, _ring); // (no corner handles: a pinch sizes it)
        }
        if (PanelShown)
        {
            DrawPanel(canvas);
        }
    }

    // drawn where an earlier button already is (none ship that way since SPIDER left LASER's place, 2026-11-23; two the
    // player stacked): its caption goes above
    bool SharesPlace(int i)
    {
        (float cx, float cy, _) = PlaceOf(i);
        for (int j = 0; j < i; j++)
        {
            (float jx, float jy, _) = PlaceOf(j);
            if (Sq(jx - cx) + Sq(jy - cy) < 4) return true;
        }
        return false;
    }

    void DrawButton(Canvas canvas, int i, bool captionAbove)
    {
        MatchTouchOverlay.Spot s = _spots[i];
        LayoutEdit? e = EditOf(i);
        (float cx, float cy, float r) = PlaceOf(i);
        if (e is { Hidden: true })
        {
            _ghost.Color = Color.Argb(150, 170, 170, 170);
            canvas.DrawCircle(cx, cy, r, _ghost);
            _text.Color = Color.Argb(150, 170, 170, 170);
        }
        else
        {
            // as the overlay draws it (MatchTouchOverlay.OnDraw), the ring kept findable when faded right down
            float alpha = MatchTouchOverlay.Alpha(e, _all);
            MatchTouchOverlay.DrawFace(canvas, cx, cy, r, alpha, down: false, _dp, rimFloor: 60);
            _text.Color = Color.Argb((int)MathF.Max(255 * alpha, 90), 255, 255, 255);
        }
        if (!_pictures || !TouchPictures.Draw(canvas, s.Label, cx, cy, r, _text.Alpha, _dp))
        {
            _text.TextSize = Height * 0.03f * (e == null ? 1 : LayoutEdit.ClampScale(e.Scale));
            float tw = _text.MeasureText(s.Label);
            if (tw > r * 1.7f) _text.TextSize = _text.TextSize * r * 1.7f / tw;
            canvas.DrawText(s.Label, cx, cy + _text.TextSize / 3, _text);
        }
        if (s.When != null)
        {
            _text.TextSize = Height * 0.022f;
            _text.Color = Color.Argb(190, 255, 208, 64);
            canvas.DrawText(s.When, cx, captionAbove ? cy - r - _text.TextSize * 0.5f : cy + r + _text.TextSize * 1.2f, _text);
        }
    }

    // The panel in the game's own look (owner 2026-11-23: "can the little edit pop up be more second hunt coded? I mean
    // look like everything else in the game more?"): the HUD editor's (MphRecomp.App Hud/HudEditor.cs) square dark-blue
    // panel with a cyan frame, framed square buttons, flat sliders with a block knob, yellow for the title, the picked
    // button and SAVE, and the game's own menu font from the ROM (GameText; the system font only if it can't load).
    // U is the HUD editor's unit, 1/360 of the screen height; text is the font's 8 px cell at T.
    static readonly Color Cyan = Color.Argb(255, 89, 191, 242);
    static readonly Color PanelFill = Color.Argb(230, 8, 15, 26);
    static readonly Color LabelBlue = Color.Argb(255, 217, 230, 255);
    static readonly Color HintBlue = Color.Argb(255, 153, 179, 204);
    static readonly Color Dim = Color.Argb(90, 255, 255, 255);

    float U => Height / 360f;
    float T => U * 1.25f;

    void DrawPanel(Canvas canvas)
    {
        LayoutPanel();
        float u = U;
        Fill(canvas, _panel, PanelFill);
        Frame(canvas, _panel, MathF.Max(1, u), Fade(Cyan, 230));

        // the title bar (drag it to move the panel), with a grip
        RectF header = _rects[Part.Header];
        Fill(canvas, header, Fade(Cyan, 40));
        Frame(canvas, header, MathF.Max(1, 0.75f * u), Fade(Cyan, 110));
        float dot = 1.6f * u, gx = header.Left + 4 * u, gy = header.CenterY();
        for (int col = 0; col < 2; col++)
        {
            for (int row = -1; row <= 1; row++)
            {
                float x = gx + col * 3.5f * u, y = gy + row * 3.5f * u;
                Fill(canvas, x, y - dot / 2, x + dot, y + dot / 2, Fade(Cyan, 200));
            }
        }
        string title = _allowSwitch ? "TOUCH LAYOUT" : _campaign ? "TOUCH LAYOUT: CAMPAIGN" : "TOUCH LAYOUT: MATCH";
        float titleX = header.Left + 13 * u;
        GameText(canvas, title, titleX, header.CenterY(), 0, T, Accent, header.Right - 3 * u - titleX);
        if (_allowSwitch)
        {
            DrawBox(canvas, Part.MatchTab, "MATCH", lit: !_campaign);
            DrawBox(canvas, Part.CampaignTab, "CAMPAIGN", lit: _campaign);
        }

        LayoutEdit? edit = _selected == -1 ? null : EditOf(_selected);
        if (_selected == -1)
        {
            GameText(canvas, "TAP A BUTTON TO PICK IT.\nDRAG TO MOVE IT, PINCH TO SIZE IT.", _nameRow.Left, _nameRow.CenterY(), 0, u,
                HintBlue, _nameRow.Width());
        }
        else
        {
            MatchTouchOverlay.Spot s = _spots[_selected];
            string name = s.Label + (edit is { Hidden: true } ? " (HIDDEN)" : "");
            if (s.When != null) name += "\nSHOWS WITH " + s.When;
            GameText(canvas, name, _nameRow.Left, _nameRow.CenterY(), 0, s.When != null ? u : T, Accent, _nameRow.Width());
        }
        float scale = edit == null ? 1 : LayoutEdit.ClampScale(edit.Scale);
        float opacity = edit == null ? 1 : Math.Clamp(edit.Opacity, 0.1f, 1f);
        DrawSlider(canvas, Part.Size, $"SIZE {MathF.Round(scale * 100)}%",
            (scale - LayoutEdit.MinScale) / (LayoutEdit.MaxScale - LayoutEdit.MinScale));
        DrawSlider(canvas, Part.Opacity, $"OPACITY {MathF.Round(opacity * 100)}%", (opacity - 0.1f) / 0.9f);
        DrawBox(canvas, Part.Hide, edit is { Hidden: true } ? "SHOW" : "HIDE");
        DrawBox(canvas, Part.Reset, "RESET BUTTON");
        DrawSlider(canvas, Part.All, $"ALL BUTTONS {MathF.Round(_all * 100)}%", (_all - 0.1f) / 0.9f);
        DrawBox(canvas, Part.HideAll, "HIDE ALL");
        DrawBox(canvas, Part.ShowAll, "SHOW ALL");
        GameText(canvas, "LABELS", _labelsRow.Left, _labelsRow.CenterY(), 0, T, LabelBlue, _labelsRow.Width() * 0.4f - 4 * u);
        DrawBox(canvas, Part.Words, "WORDS", lit: !_pictures);
        DrawBox(canvas, Part.Pictures, "PICTURES", lit: _pictures);
        DrawBox(canvas, Part.Undo, "UNDO");
        DrawBox(canvas, Part.Redo, "REDO");
        DrawBox(canvas, Part.ResetAll, _confirmResetAll ? "RESET ALL?" : "RESET ALL", accent: _confirmResetAll);
        if (Try != null) DrawBox(canvas, Part.Try, "TRY IT");
        DrawBox(canvas, Part.Cancel, _confirmCancel ? "DISCARD?" : "EXIT", accent: _confirmCancel);
        DrawBox(canvas, Part.Save, _saveFailed ? "SAVE FAILED" : _savedShown && !_dirty ? "SAVED" : "SAVE", accent: true);
    }

    // a button: the HUD editor's dark-blue box with a cyan frame (yellow when lit: the layout tab that's open), white text,
    // yellow when accent (SAVE, a confirm); lighter while held
    void DrawBox(Canvas canvas, Part part, string label, bool lit = false, bool accent = false)
    {
        RectF r = _rects[part];
        bool enabled = Enabled(part);
        bool held = _drag == Drag.Tap && _part == part;
        Fill(canvas, r, held ? Color.Argb(242, 65, 98, 131) : lit ? Color.Argb(242, 40, 62, 84)
            : Color.Argb(enabled ? 242 : 120, 29, 43, 57));
        Frame(canvas, r, MathF.Max(1, (lit ? 1 : 0.75f) * U), lit ? Accent : Fade(Cyan, enabled ? 153 : 50));
        Color color = !enabled ? Dim : lit || accent ? Accent : Color.White;
        GameText(canvas, label, r.CenterX(), r.CenterY(), 2, T, color, r.Width() * 0.9f);
    }

    // a slider: its label (with the value) on the left half, a flat cyan-filled track and a block knob on the right
    void DrawSlider(Canvas canvas, Part part, string label, float t)
    {
        RectF r = _rects[part];
        bool enabled = Enabled(part);
        float u = U;
        GameText(canvas, label, r.Left, r.CenterY(), 0, T, enabled ? LabelBlue : Dim, r.Width() * 0.5f - 4 * u);
        (float x0, float x1) = Track(r);
        float y = r.CenterY(), knob = x0 + Math.Clamp(t, 0, 1) * (x1 - x0);
        Fill(canvas, x0, y - 2 * u, x1, y + 2 * u, Color.Argb(enabled ? 255 : 90, 51, 64, 77));
        if (enabled)
        {
            Fill(canvas, x0, y - 2 * u, knob, y + 2 * u, Cyan);
            Fill(canvas, knob - 3 * u, y - 6 * u, knob + 3 * u, y + 6 * u,
                _drag == Drag.Slider && _part == part ? Accent : Color.White);
        }
    }

    void Fill(Canvas canvas, float x0, float y0, float x1, float y1, Color color)
    {
        _fill.Color = color;
        canvas.DrawRect(x0, y0, x1, y1, _fill);
    }

    void Fill(Canvas canvas, RectF r, Color color) => Fill(canvas, r.Left, r.Top, r.Right, r.Bottom, color);

    // a frame inside the rectangle, t thick
    void Frame(Canvas canvas, RectF r, float t, Color color)
    {
        Fill(canvas, r.Left, r.Top, r.Right, r.Top + t, color);
        Fill(canvas, r.Left, r.Bottom - t, r.Right, r.Bottom, color);
        Fill(canvas, r.Left, r.Top + t, r.Left + t, r.Bottom - t, color);
        Fill(canvas, r.Right - t, r.Top + t, r.Right, r.Bottom - t, color);
    }

    static Color Fade(Color color, int alpha) => Color.Argb(alpha, color.R, color.G, color.B);

    // The game's menu font, read the way MenuFont does (Core Frontend/MenuText.cs): models/hudfont_Model.bin's glyph
    // atlas (16 columns of 8x8 cells, glyph = character - 32) with the per-glyph advance widths and vertical offsets from
    // arm9.bin (MphRead.Text.Font.Normal). Drawn unfiltered, tinted by multiplying (as the GL menus' vertex colours do).
    const int Cell = 8, Padded = Cell + 2; // (Padded: a cell with its clear gutter, Atlas)
    static Bitmap? s_atlas;
    static bool s_atlasTried;
    readonly Paint _glyph = new() { FilterBitmap = false };
    readonly Dictionary<int, PorterDuffColorFilter> _tints = new();
    readonly Rect _src = new();
    readonly RectF _dst = new();

    static Bitmap? Atlas()
    {
        if (s_atlasTried) return s_atlas;
        s_atlasTried = true;
        try
        {
            if ((object?)MphRead.Text.Font.Normal.Widths == null)
            {
                MphRead.Extract.LoadRuntimeData();
            }
            MphRead.Model model = MphRead.Read.ReadModelFile("hudfont", "models/hudfont_Model.bin", null);
            var material = model.Materials[0];
            var texture = model.Recolors[0].Textures[material.TextureId];
            var pixels = model.GetPixels(material.TextureId, material.PaletteId, recolorId: 0);
            int[] argb = new int[texture.Width * texture.Height];
            for (int i = 0; i < pixels.Count && i < argb.Length; i++)
            {
                argb[i] = pixels[i].Alpha << 24 | pixels[i].Red << 16 | pixels[i].Green << 8 | pixels[i].Blue;
            }
            // each 8x8 cell copied into a 10x10 one with a clear 1-pixel gutter (owner 2026-11-30 screenshot: "artifacing
            // around some of the words"): drawn scaled, a glyph's edge samples reached into the next cell, so H showed I's
            // bar after it and the row below left specks under the words; now an edge sample finds only the clear gutter
            int cols = texture.Width / Cell, rows = texture.Height / Cell;
            int[] padded = new int[cols * Padded * rows * Padded];
            for (int y = 0; y < rows * Cell; y++)
            {
                for (int x = 0; x < cols * Cell; x++)
                {
                    padded[(y / Cell * Padded + 1 + y % Cell) * cols * Padded + x / Cell * Padded + 1 + x % Cell] = argb[y * texture.Width + x];
                }
            }
            Bitmap atlas = Bitmap.CreateBitmap(cols * Padded, rows * Padded, Bitmap.Config.Argb8888!)!;
            atlas.SetPixels(padded, 0, cols * Padded, 0, 0, cols * Padded, rows * Padded);
            s_atlas = atlas;
        }
        catch (Exception ex)
        {
            Log.Warn("MPHTouch", "touch layout editor: the game font didn't load, using the system font: " + ex.Message);
            s_atlas = null;
        }
        return s_atlas;
    }

    static float Measure(string line)
    {
        IReadOnlyList<int> widths = MphRead.Text.Font.Normal.Widths;
        float width = 0;
        foreach (char ch in line)
        {
            int glyph = ch - MphRecomp.Frontend.MenuFont.MinCharacter;
            width += glyph >= 0 && glyph < widths.Count ? widths[glyph] : Cell;
        }
        return width;
    }

    // text centred on cy (lines at '\n' stacked around it): align 0 = left edge at x, 2 = centred on x; scale times the
    // 8 px cell, shrunk so the widest line fits maxWidth
    void GameText(Canvas canvas, string text, float x, float cy, int align, float scale, Color color, float maxWidth)
    {
        string[] lines = text.Split('\n');
        Bitmap? atlas = Atlas();
        if (atlas == null)
        {
            Paint paint = align == 2 ? _text : _left;
            paint.Color = color;
            float size = Cell * scale * 1.15f, line = size * 1.15f, widest = 0;
            paint.TextSize = size;
            foreach (string l in lines) widest = MathF.Max(widest, paint.MeasureText(l));
            if (widest > maxWidth && widest > 0) paint.TextSize = size = size * maxWidth / widest;
            line = size * 1.15f;
            float baseline = cy - (lines.Length - 1) * line / 2 + size / 3;
            foreach (string l in lines)
            {
                canvas.DrawText(l, x, baseline, paint);
                baseline += line;
            }
            return;
        }
        IReadOnlyList<int> widths = MphRead.Text.Font.Normal.Widths, offsets = MphRead.Text.Font.Normal.Offsets;
        float most = 0;
        foreach (string l in lines) most = MathF.Max(most, Measure(l));
        if (most * scale > maxWidth && most > 0) scale = maxWidth / most;
        float lineHeight = (Cell + 2) * scale;
        float top = cy - (lines.Length * lineHeight - 2 * scale) / 2;
        int key = color.ToArgb();
        if (!_tints.TryGetValue(key, out PorterDuffColorFilter? tint))
        {
            _tints[key] = tint = new PorterDuffColorFilter(color, PorterDuff.Mode.Multiply!);
        }
        _glyph.SetColorFilter(tint);
        foreach (string l in lines)
        {
            float penX = align == 2 ? x - Measure(l) * scale / 2 : x;
            foreach (char ch in l)
            {
                int glyph = ch - MphRecomp.Frontend.MenuFont.MinCharacter;
                bool known = glyph >= 0 && glyph < widths.Count;
                if (ch != ' ' && known)
                {
                    int sx = glyph % 16 * Padded + 1, sy = glyph / 16 * Padded + 1;
                    _src.Set(sx, sy, sx + Cell, sy + Cell);
                    float gy = top + (glyph < offsets.Count ? offsets[glyph] : 0) * scale;
                    _dst.Set(penX, gy, penX + Cell * scale, gy + Cell * scale);
                    canvas.DrawBitmap(atlas, _src, _dst, _glyph);
                }
                penX += (known ? widths[glyph] : Cell) * scale;
            }
            top += lineHeight;
        }
    }
}
