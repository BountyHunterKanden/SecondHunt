using System;
using System.Collections.Generic;
using System.Diagnostics;
using MphRecomp.Config;
using MphRecomp.Frontend;

namespace MphRecomp.App;

// The HUD editor (owner 2026-11-15, wave 2): LOOK > HUD > CUSTOMIZE HUD in the pause menu. Over the paused game (the
// world dimmed, CampaignRenderer.HudLayout.cs), each part of the HUD gets a box: tap one to pick it, drag it to move it
// (by whole screen pixels, lining up with the other parts' edges; the panel's MOVE arrows nudge it a pixel: HudEditor.Move.cs), pinch it with a second finger to size it
// (no corner handles, owner 2026-11-30: too easy to grab one instead of the part); the panel sets its size and opacity, hides it or puts it
// back. Like the HUD edit modes of the popular mobile shooters and the touch layout editor (MphRead.Android
// TouchLayoutEditor.cs): one panel, draggable by its title, out of the way while a part is dragged. A pad works too:
// L / R pick, the D-pad moves, the right stick or the wheel sizes, L2 / R2 fade, A swaps the part's STYLE (P3: MPH /
// PRIME / COMPACT / MINIMAL, Hud/HudStyleArt.cs), X hides, Y resets, Select opens HUD SETTINGS (P4: per hunter and the
// masters, HudEditor.Settings.cs), Start saves, B exits. SAVE keeps the editor open and EXIT leaves (owner 2026-11-29:
// "save needs to be separate from quit"); EXIT with unsaved changes asks once (EXIT again drops them back to the last
// SAVE). The edits show live on the HUD itself (HudLayout's resolved Edits / Styles while open). The header says whose HUD it is; the main menu's CUSTOMIZE HUD picks any hunter there.
// The header's _ folds the panel to a SHOW PANEL tab to see the whole screen; the main menu's TRY IT saves and opens
// TRY CONTROLS (owner 2026-11-30); UNDO / REDO step back and on through the changes (HudEditor.History.cs).
internal sealed partial class HudEditor
{
    static readonly float[] Yellow = { 1f, 0.816f, 0.251f }; // #FFD040, the touch layout editor's ring
    static readonly float[] Cyan = { 0.35f, 0.75f, 0.95f };

    readonly HudLayout _layout;
    // the profiles as they were last saved (or when the editor opened): EXIT puts them back
    HudProfiles _savedProfiles;
    string _savedPrint;
    // SAVE: the caller writes the settings file (the editor stays open); closed: the editor is gone
    readonly Action _onSave, _onClosed;
    // EXIT pressed once with unsaved changes: a second press before this time drops them
    double _exitArmedUntil;
    readonly UiDrawList _list;
    static MenuFont? s_font;
    static UiTextureCache? s_fontCache;
    readonly Stopwatch _clock = Stopwatch.StartNew();
    double _last;
    string? _selected;
    int _width, _height;

    // the drag in progress
    enum Drag { None, Pending, Element, Resize, Panel, Size, Opacity, Button }
    Drag _drag;
    float _downX, _downY, _startCx, _startCy, _startScale, _startDist; // (_startScale / _startDist: a pinch's start)
    string _button = "";
    // the panel's top left once the player moved it (else it keeps clear of the picked part by itself)
    bool _panelMoved;
    float _panelX, _panelY;
    // the right stick's last push (ScrollStick), sizing while held
    float _stick;
    double _stickAt;
    string _toast = "";
    double _toastUntil;

    struct Rect
    {
        public float X0, Y0, X1, Y1;
        public Rect(float x0, float y0, float x1, float y1) { X0 = x0; Y0 = y0; X1 = x1; Y1 = y1; }
        public bool Contains(float x, float y) => x >= X0 && x <= X1 && y >= Y0 && y <= Y1;
        public float W => X1 - X0;
        public float H => Y1 - Y0;
    }

    // the panel's parts, laid out each frame (Layout)
    Rect _panel, _title, _prev, _next, _sizeTrack, _opacityTrack, _hide, _reset, _editReticle, _resetAll, _cancel, _save;
    Rect _header, _hunterPrev, _hunterNext, _modePrev, _modeNext, _same, _styleRow;
    readonly Rect[] _styleBtns = new Rect[4];
    // VIEW: ON FOOT | ALT FORM (the main menu only: PickAlt)
    Rect _viewRow;
    readonly Rect[] _viewBtns = new Rect[2];
    Rect _splitRow; // AMMO's SPLIT MISSILES box (HudLayout.MissilesSplit)
    // MINIMIZE (owner 2026-11-30: "the edit window to have a minimize button so the full screen can be seen better"):
    // the header's _ button folds the panel to a small SHOW PANEL tab (tap it to unfold, drag it to move it)
    Rect _min;
    bool _minimized, _tabTap;
    // MOVE: the four nudge arrows (one screen pixel a tap, repeating while held: HudEditor.Move.cs Nudge)
    readonly Rect[] _nudge = new Rect[4]; // left, right, up, down
    Rect _moveRow;
    double _nudgeNext;
    // TRY IT (the main menu only, owner 2026-11-30): saves and opens TRY CONTROLS' own pop-up over the editor, which stays
    // up; the run's Start comes back to it where it was (Snapshot/Resume; MenuHudPreview -> FrontendRenderer ->
    // RecompMenus.OpenTryControls)
    public Action? Try;
    Rect _try;
    // UNDO | REDO (HudEditor.History.cs)
    Rect _undoBtn, _redoBtn;

    bool ReticlePicked => HudProfiles.IsReticle(_selected) && HasSelected;

    public Dictionary<string, LayoutEdit> Work => _layout.Edits;

    // the helmet + visor parts' store (RecompSettings.HelmetOpacity / VisorOpacity) and how a change shows at once
    readonly RecompSettings _settings;
    readonly Action<RecompSettings> _apply;
    int _savedHelmet, _savedVisor;

    public HudEditor(HudLayout layout, UiTextureCache textures, RecompSettings settings, Action<RecompSettings> apply, Action onSave,
        Action onClosed)
    {
        _layout = layout;
        _onSave = onSave;
        _onClosed = onClosed;
        _settings = settings;
        _apply = apply;
        _savedHelmet = settings.HelmetOpacity;
        _savedVisor = settings.VisorOpacity;
        _savedProfiles = layout.Profiles.Copy();
        _savedPrint = _savedProfiles.Fingerprint();
        layout.ScreenEdits.Clear();
        ScreenEdit(HudLayout.Helmet, settings.HelmetOpacity);
        ScreenEdit(HudLayout.Visor, settings.VisorOpacity);
        layout.Resolve();
        layout.Editing = true;
        _list = new UiDrawList(textures);
        if (s_font == null || !ReferenceEquals(s_fontCache, textures))
        {
            s_font = new MenuFont(textures);
            s_fontCache = textures;
        }
        _selected = layout.Order.Count > 0 ? layout.Order[0] : null;
        _last = _clock.Elapsed.TotalSeconds;
    }

    float U => _height / 360f * _uScale;
    // > 1 while a panel is drawn bigger than the rest (the DRAW page's controls and the colour picker on wide screens,
    // HudEditor.Draw.cs); always back to 1 after
    float _uScale = 1;

    // SAVE: written, and the editor stays open (what EXIT goes back to from now on)
    void Save()
    {
        SyncScreenParts();
        PinShared();
        string drafts = SaveDrafts(); // (a reticle UNSAVED EDIT not in use goes into the library: HudEditor.Reticle.cs)
        _onSave();
        _savedProfiles = _layout.Profiles.Copy();
        _savedPrint = _savedProfiles.Fingerprint();
        _savedHelmet = _settings.HelmetOpacity;
        _savedVisor = _settings.VisorOpacity;
        _exitArmedUntil = 0;
        Toast(drafts.Length > 0 ? "SAVED: " + drafts : "SAVED");
    }

    // a part every hunter shares (ONE HUD FOR ALL HUNTERS, or SAME FOR ALL HUNTERS) in a style of ours (COMPACT, MINIMAL...)
    // but never moved sits where each hunter's own game part is (HudStyleArt.Place from that hunter's MPH box), so it
    // jumped around between hunters (owner 2026-12-08: "the health ... is only right for samus, the hud i edited, for
    // others its kind of randomly placed"). SAVE pins it where it shows now, so every hunter draws it there. Parts in the
    // game's own look keep each hunter's own layout until moved.
    void PinShared()
    {
        foreach (string id in _layout.Order)
        {
            if (!HudLayout.Movable(id) || !_layout.Homes.TryGetValue(id, out HudLayout.Box home)) continue;
            if (Prof.Source(Key, id) != HudProfiles.All) continue;
            if (!HudStyleArt.Drawn(id) || HudStyleArt.Effective(id, _layout.Style(id)) == HudStyles.Mph) continue;
            if (_layout.Edits.TryGetValue(id, out LayoutEdit? now) && now.Moved) continue;
            LayoutEdit edit = Edit(id);
            (float cx, float cy) = _layout.Centre(id, home, edit); // (its home, or half of an old pair's)
            string anchor = LayoutEdit.NearestAnchor(cx, cy, _width, _height);
            (float x, float y) = LayoutEdit.Unplace(anchor, cx, cy, _width, _height);
            edit.Anchor = anchor;
            edit.X = x;
            edit.Y = y;
            edit.AtRest = HudLayout.Slides(id);
            edit.Pair = 0;
        }
        _layout.Resolve();
    }

    bool Unsaved => _layout.Profiles.Fingerprint() != _savedPrint || ScreenPercent(HudLayout.Helmet) != _savedHelmet
        || ScreenPercent(HudLayout.Visor) != _savedVisor;

    bool ExitArmed => _clock.Elapsed.TotalSeconds < _exitArmedUntil;
    string ExitLabel => ExitArmed ? "DROP CHANGES?" : "EXIT";

    // EXIT: leaves; with unsaved changes it asks first (a second EXIT drops them)
    void Exit()
    {
        if (!ExitArmed && Unsaved)
        {
            _exitArmedUntil = _clock.Elapsed.TotalSeconds + 4;
            Toast("NOT SAVED: EXIT AGAIN TO DROP THE CHANGES");
            return;
        }
        Close();
    }

    // the caller closes it (the pause resumed, the menus went): unsaved changes dropped, no question
    public void Abandon() => Close();

    // TRY IT: the changes saved (no question; the run plays the saved HUD), then the caller opens TRY CONTROLS' pop-up over
    // the editor, which stays open (owner 2026-11-30: no backing out to the menus; the run comes back here: Snapshot / Resume)
    void TryIt()
    {
        if (Try == null) return;
        if (Unsaved) Save();
        Try();
    }

    // where the editor was (the picked part, the panel), kept over a TRY IT run and put back when it reopens after it
    internal sealed record Spot(string? Selected, bool PanelMoved, float PanelX, float PanelY, bool Minimized,
        List<HistState> Undo, List<HistState> Redo);

    public Spot Snapshot()
    {
        HistFlush();
        return new(_selected, _panelMoved, _panelX, _panelY, _minimized, new List<HistState>(_undo), new List<HistState>(_redo));
    }

    public void Resume(Spot at)
    {
        if (at.Selected != null && _layout.Order.Contains(at.Selected)) _selected = at.Selected;
        (_panelMoved, _panelX, _panelY, _minimized) = (at.PanelMoved, at.PanelX, at.PanelY, at.Minimized);
        // the undo steps from before the run (the HUD now = as TRY IT saved it = the last step)
        _undo.Clear();
        _undo.AddRange(at.Undo);
        _redo.Clear();
        _redo.AddRange(at.Redo);
        (_histStarted, _histNow, _histPrint, _histDirty) = (true, HistTake(), HistKey(), false);
    }

    void Close()
    {
        _layout.Profiles = _savedProfiles;
        _settings.HelmetOpacity = _savedHelmet;
        _settings.VisorOpacity = _savedVisor;
        _apply(_settings);
        _layout.ScreenEdits.Clear();
        _layout.Resolve();
        _layout.Editing = false;
        FreeLoupe();
        _onClosed();
    }

    // the part's edit to change: the helmet / visor's working one, else the profile it draws from for this hunter (its
    // own while PER HUNTER and not SAME FOR ALL HUNTERS, else the master's; HudProfiles.EditFor). Tidy after a change.
    LayoutEdit Edit(string id)
    {
        if (!HudLayout.Screen(id)) return _layout.Profiles.EditFor(_layout.HunterKey, id);
        if (!_layout.ScreenEdits.TryGetValue(id, out LayoutEdit? edit))
        {
            edit = new LayoutEdit();
            _layout.ScreenEdits[id] = edit;
        }
        return edit;
    }

    // a helmet / visor part's working edit from its setting (percent; 0 = hidden)
    void ScreenEdit(string id, int percent)
    {
        _layout.ScreenEdits.Remove(id);
        if (percent <= 0) _layout.ScreenEdits[id] = new LayoutEdit { Hidden = true };
        else if (percent < 100) _layout.ScreenEdits[id] = new LayoutEdit { Opacity = Math.Clamp(percent / 100f, 0.1f, 1) };
    }

    // the helmet + visor parts' edits -> HelmetOpacity / VisorOpacity, applied so the change shows now (each frame; a
    // compare when nothing changed). RESET / RESET ALL drop the edit, so the part goes back to 100%.
    int ScreenPercent(string id) => Hidden(id) ? 0 : (int)MathF.Round(Opacity(id) * 100);

    void SyncScreenParts()
    {
        int helmet = ScreenPercent(HudLayout.Helmet);
        int visor = ScreenPercent(HudLayout.Visor);
        if (helmet == _settings.HelmetOpacity && visor == _settings.VisorOpacity) return;
        _settings.HelmetOpacity = helmet;
        _settings.VisorOpacity = visor;
        _apply(_settings);
    }

    void Tidy(string id)
    {
        if (HudLayout.Screen(id))
        {
            if (_layout.ScreenEdits.TryGetValue(id, out LayoutEdit? edit) && edit.IsDefault) _layout.ScreenEdits.Remove(id);
        }
        else _layout.Profiles.Tidy(_layout.HunterKey, id);
        _layout.Resolve();
    }

    float Scale(string id) => _layout.Edits.TryGetValue(id, out LayoutEdit? e) ? e.Scale : 1;
    float Opacity(string id) => _layout.Edits.TryGetValue(id, out LayoutEdit? e) ? e.Opacity : 1;
    bool Hidden(string id) => _layout.IsHidden(id);

    bool HasSelected => _selected != null && _layout.Homes.ContainsKey(_selected);

    void Toast(string text)
    {
        _toast = text;
        _toastUntil = _clock.Elapsed.TotalSeconds + 2;
    }

    // ---- changes ----

    // (MoveTo, Place: HudEditor.Move.cs)

    static string NoMoveText(string id) => HudLayout.Screen(id) ? "IT FILLS THE SCREEN: FADE OR HIDE IT" : "THE RETICLE STAYS ON YOUR AIM";

    void SetScale(string id, float scale)
    {
        if (!HudLayout.Sizable(id)) { Toast(NoMoveText(id)); return; }
        LayoutEdit edit = Edit(id);
        if (HudLayout.Slides(id) && (!edit.AtRest || edit.Pair != 0))
        {
            // (saved before 0.7.0: from here on its place is the part's own, at rest)
            HudLayout.Box home = _layout.Homes[id];
            (float x, float y) = _layout.Centre(id, home, edit);
            if (edit.Moved || edit.Pair != 0 && MathF.Abs(x - home.CentreX) + MathF.Abs(y - home.CentreY) > 0.01f)
            {
                string? anchor = edit.Pair != 0 ? LayoutEdit.NearestAnchor(x, y, _width, _height) : edit.Anchor;
                (float ex, float ey) = LayoutEdit.Unplace(anchor, x, y, _width, _height);
                (edit.X, edit.Y, edit.Anchor) = (ex, ey, anchor);
            }
            edit.AtRest = true;
            edit.Pair = 0;
        }
        edit.Scale = LayoutEdit.ClampScale(MathF.Round(scale * 100) / 100);
        Tidy(id);
    }

    void SetOpacity(string id, float opacity)
    {
        Edit(id).Opacity = Math.Clamp(MathF.Round(opacity * 20) / 20, 0.1f, 1);
        Tidy(id);
    }

    void ToggleHidden(string id)
    {
        bool hide = !Hidden(id);
        LayoutEdit edit = Edit(id);
        edit.Hidden = hide && !HudLayout.ShipsHidden(id);
        edit.Shown = !hide && HudLayout.ShipsHidden(id); // (TIMER ships hidden: SHOW is what's saved)
        Tidy(id);
    }

    // AMMO's SPLIT MISSILES box: offered while AMMO is COMPACT or MINIMAL (owner 2026-11-29); checked, the MISSILES part
    // appears and AMMO leaves the missiles out
    bool SplitShown => HasSelected && _selected == "ammo" && _layout.SplitAllowed;

    void SetSplit(bool on)
    {
        LayoutEdit edit = Edit("missiles");
        edit.Hidden = false;
        edit.Shown = on;
        Tidy("missiles");
    }

    void ToggleSplit()
    {
        bool on = !_layout.MissilesSplit;
        SetSplit(on);
        Toast(on ? "MISSILES ARE THEIR OWN PART NOW (L/R OR TAP TO PICK THEM)" : "MISSILES ARE BACK IN AMMO");
    }

    // the pad's A on AMMO: MPH, COMPACT, COMPACT + SPLIT MISSILES, MINIMAL, MINIMAL + SPLIT MISSILES
    void CycleAmmo()
    {
        if (_layout.SplitAllowed && !_layout.MissilesSplit)
        {
            ToggleSplit();
            return;
        }
        if (_layout.MissilesSplit) SetSplit(false);
        CycleStyle("ammo", 1);
    }

    void ResetElement(string id)
    {
        if (HudLayout.Screen(id)) _layout.ScreenEdits.Remove(id);
        else _layout.Profiles.Reset(_layout.HunterKey, id);
        _layout.Resolve();
    }

    // RESET ALL: every part as shipped (for this hunter; the SAME FOR ALL HUNTERS parts for every hunter)
    void ResetAll()
    {
        var ids = new HashSet<string>(_layout.Profiles.Ids(_layout.HunterKey)) { "reticle", "sniper" };
        ids.UnionWith(_layout.Order);
        foreach (string id in ids) ResetElement(id);
        Toast(_layout.Profiles.PerHunter ? "EVERY PART AS SHIPPED FOR " + HudProfiles.HunterName(_layout.HunterKey) : "EVERY PART AS SHIPPED");
    }

    void Cycle(int step)
    {
        List<string> order = _layout.Order;
        if (order.Count == 0) return;
        int i = _selected == null ? -1 : order.IndexOf(_selected);
        i = ((i < 0 ? (step > 0 ? -1 : 0) : i) + step + order.Count) % order.Count;
        _selected = order[i];
    }

    // ---- input ----

    public void Press(MenuKeys keys)
    {
        Touched();
        if (_reticlePage) { ReticlePress(keys); return; }
        if (_settingsPage) { SettingsPress(keys); return; }
        if ((keys & MenuKeys.A) != 0 && ReticlePicked) { OpenReticlePage(); return; }
        if ((keys & MenuKeys.A) != 0 && HasSelected && _selected == "ammo") CycleAmmo();
        else if ((keys & MenuKeys.A) != 0 && HasSelected && HudStyleArt.Styled(_selected!)) CycleStyle(_selected!, 1);
        if ((keys & MenuKeys.B) != 0) { Exit(); return; }
        if ((keys & MenuKeys.Start) != 0) { Save(); return; }
        if ((keys & MenuKeys.Select) != 0) { OpenSettingsPage(); return; }
        if ((keys & MenuKeys.L) != 0) Cycle(-1);
        if ((keys & MenuKeys.R) != 0) Cycle(1);
        if ((keys & (MenuKeys.Up | MenuKeys.Down | MenuKeys.Left | MenuKeys.Right)) != 0)
        {
            int dx = ((keys & MenuKeys.Right) != 0 ? 1 : 0) - ((keys & MenuKeys.Left) != 0 ? 1 : 0);
            int dy = ((keys & MenuKeys.Up) != 0 ? 1 : 0) - ((keys & MenuKeys.Down) != 0 ? 1 : 0);
            Navigate(dx, dy);
        }
        if (!HasSelected) return;
        string id = _selected!;
        if ((keys & MenuKeys.X) != 0) ToggleHidden(id);
        if ((keys & MenuKeys.Y) != 0) ResetElement(id);
        if ((keys & MenuKeys.L2) != 0) SetOpacity(id, Opacity(id) - 0.1f);
        if ((keys & MenuKeys.R2) != 0) SetOpacity(id, Opacity(id) + 0.1f);
    }

    // one screen pixel a press, more once held (dy +1 = up; HudEditor.Move.cs NavStep)
    public void Navigate(int dx, int dy)
    {
        Touched();
        if (_reticlePage) { ReticleNavigate(dx, dy); return; }
        if (_settingsPage) { SettingsNavigate(dx, dy); return; }
        if (!HasSelected || (dx == 0 && dy == 0)) return;
        Nudge(dx, dy, NavStep(dx, dy));
    }

    // the mouse wheel: 5% a notch (up = bigger)
    public void ScrollWheel(float notches)
    {
        Touched();
        if (_reticlePage) { ReticleWheel(notches); return; }
        if (_settingsPage) return;
        if (!HasSelected) return;
        SetScale(_selected!, Scale(_selected!) + 0.05f * notches);
    }

    // the right stick held (negative = up = bigger): sized in Draw while it's pushed
    public void ScrollStick(float y)
    {
        if (MathF.Abs(y) > 0.2f) Touched();
        _stick = y;
        _stickAt = _clock.Elapsed.TotalSeconds;
    }

    public void Touch(float x, float y)
    {
        Touch(x, y, 0);
        Touch(x, y, 2);
    }

    // kind 0 down, 1 move, 2 up, 3 cancel (screen pixels)
    public void Touch(float x, float y, int kind)
    {
        if (_width <= 0 || _height <= 0) return;
        Touched();
        switch (kind)
        {
            case 0:
                Down(x, y);
                break;
            case 1:
                MoveDrag(x, y);
                break;
            case 2:
                MoveDrag(x, y);
                if (_drag == Drag.Button && Hit(_button).Contains(x, y)) Click(_button);
                if (_drag == Drag.Panel && _minimized && _tabTap) _minimized = false; // (the tab tapped, not dragged)
                _drag = Drag.None;
                break;
            default:
                _drag = Drag.None;
                break;
        }
    }

    void Down(float x, float y)
    {
        if (_reticlePage) { ReticleDown(x, y); return; }
        if (_settingsPage) { SettingsDown(x, y); return; }
        Layout();
        _downX = x;
        _downY = y;
        _drag = Drag.None;
        if (_minimized && _panel.Contains(x, y))
        {
            // the SHOW PANEL tab: a tap unfolds it (on release, Touch), a drag moves it
            _drag = Drag.Panel;
            _tabTap = true;
            _startCx = _panel.X0;
            _startCy = _panel.Y0;
            return;
        }
        if (_panel.Contains(x, y))
        {
            foreach (string name in new[] { "prev", "next", "hide", "reset", "editreticle", "resetall", "cancel", "save", "same",
                "hprev", "hnext", "mprev", "mnext", "view0", "view1", "st0", "st1", "st2", "st3", "split", "min", "try", "undo", "redo", "nl", "nr", "nu", "nd" })
            {
                if (name == "try" && Try == null) continue;
                if (name is "nl" or "nr" or "nu" or "nd" && !(HasSelected && HudLayout.Movable(_selected!))) continue;
                if (name == "split" && !SplitShown) continue;
                if (name == "editreticle" && !ReticlePicked) continue;
                if (name is "hprev" or "hnext" && PickHunter == null) continue;
                if (name is "mprev" or "mnext" && PickMode == null) continue;
                if (name is "view0" or "view1" && PickAlt == null) continue;
                if (name.StartsWith("st", StringComparison.Ordinal) && !(HasSelected && HudStyleArt.Styled(_selected!))) continue;
                if (Hit(name).Contains(x, y))
                {
                    _drag = Drag.Button;
                    _button = name;
                    if (NudgeDir(name) is (int ndx, int ndy))
                    {
                        // a nudge moves on the press (not the release), then again every 0.06 s once held 0.4 s (Draw)
                        Nudge(ndx, ndy, 1);
                        _nudgeNext = _clock.Elapsed.TotalSeconds + 0.4;
                    }
                    return;
                }
            }
            if (HasSelected && Grow(_sizeTrack, 4 * U).Contains(x, y))
            {
                _drag = Drag.Size;
                MoveDrag(x, y);
                return;
            }
            if (HasSelected && Grow(_opacityTrack, 4 * U).Contains(x, y))
            {
                _drag = Drag.Opacity;
                MoveDrag(x, y);
                return;
            }
            // the title bar (or anywhere else on the panel): moves the panel
            _drag = Drag.Panel;
            _startCx = _panel.X0;
            _startCy = _panel.Y0;
            return;
        }
        string? picked = Pick(x, y);
        if (picked == null) return;
        _selected = picked;
        HudLayout.Box drawn = _layout.Drawn(picked);
        _startCx = drawn.CentreX;
        _startCy = drawn.CentreY;
        _drag = Drag.Pending;
    }

    void MoveDrag(float x, float y)
    {
        if (_reticlePage) { ReticleMoveDrag(x, y); return; }
        if (_settingsPage) return;
        float u = U;
        switch (_drag)
        {
            case Drag.Pending:
                if (Distance(x, y, _downX, _downY) < 4 * u) return;
                if (!HudLayout.Movable(_selected!))
                {
                    Toast(NoMoveText(_selected!));
                    _drag = Drag.None;
                    return;
                }
                _drag = Drag.Element;
                goto case Drag.Element;
            case Drag.Element:
                (_fingerX, _fingerY) = (x, y);
                if (HasSelected) MoveTo(_selected!, _startCx + x - _downX, _startCy + y - _downY, snap: SnapWhileDragging);
                break;
            case Drag.Resize:
                break; // (a pinch: the first finger moves nothing until it lifts; Pinch() sizes)
            case Drag.Panel:
                if (_minimized && _tabTap)
                {
                    if (Distance(x, y, _downX, _downY) < 4 * u) return;
                    _tabTap = false;
                }
                _panelMoved = true;
                _panelX = _startCx + x - _downX;
                _panelY = _startCy + y - _downY;
                break;
            case Drag.Size:
                if (HasSelected)
                {
                    float f = Math.Clamp((x - _sizeTrack.X0) / _sizeTrack.W, 0, 1);
                    SetScale(_selected!, LayoutEdit.MinScale + f * (LayoutEdit.MaxScale - LayoutEdit.MinScale));
                }
                break;
            case Drag.Opacity:
                if (HasSelected)
                {
                    float f = Math.Clamp((x - _opacityTrack.X0) / _opacityTrack.W, 0, 1);
                    SetOpacity(_selected!, 0.1f + f * 0.9f);
                }
                break;
        }
    }

    void Click(string name)
    {
        if (_reticlePage) { ReticleClick(name); return; }
        if (_settingsPage) { SettingsClick(name); return; }
        switch (name)
        {
            case "editreticle": if (ReticlePicked) OpenReticlePage(); break;
            case "prev": Cycle(-1); break;
            case "next": Cycle(1); break;
            case "hide": if (HasSelected) ToggleHidden(_selected!); break;
            case "reset": if (HasSelected) ResetElement(_selected!); break;
            case "resetall": OpenSettingsPage(); break;
            case "same": if (HasSelected) ToggleShared(_selected!); break;
            case "hprev": StepHunter(-1); break;
            case "hnext": StepHunter(1); break;
            case "mprev": StepMode(-1); break;
            case "mnext": StepMode(1); break;
            case "view0": SetView(false); break;
            case "view1": SetView(true); break;
            case "st0":
            case "st1":
            case "st2":
            case "st3":
                if (HasSelected && HudStyleArt.Styled(_selected!))
                {
                    string[] picks = HudStyleArt.Picks(_selected!);
                    int k = name[2] - '0';
                    if (k < picks.Length)
                    {
                        SetStyleOf(_selected!, picks[k]);
                        Toast(HudLayout.Name(_selected!) + ": " + HudStyles.Name(picks[k]));
                    }
                }
                break;
            case "split": if (SplitShown) ToggleSplit(); break;
            case "min": _minimized = true; break;
            case "try": TryIt(); break;
            case "undo": Undo(); break;
            case "redo": Redo(); break;
            // (nl / nr / nu / nd: moved on the press, Down)
            case "cancel": Exit(); break;
            case "save": Save(); break;
        }
    }

    // the smallest part under (x, y), a little margin around each so small icons can be hit
    string? Pick(float x, float y)
    {
        string? best = null;
        float bestArea = float.MaxValue;
        float pad = 6 * U;
        foreach (string id in _layout.Order)
        {
            if (!_layout.Homes.ContainsKey(id)) continue;
            HudLayout.Box b = _layout.Drawn(id);
            if (x < b.Left - pad || x > b.Right + pad || y < b.Top - pad || y > b.Bottom + pad) continue;
            float area = MathF.Max(b.Width, 1) * MathF.Max(b.Height, 1);
            if (area < bestArea)
            {
                bestArea = area;
                best = id;
            }
        }
        return best;
    }

    static float Distance(float x0, float y0, float x1, float y1) => MathF.Sqrt((x1 - x0) * (x1 - x0) + (y1 - y0) * (y1 - y0));

    static Rect Grow(Rect r, float by) => new(r.X0 - by, r.Y0 - by, r.X1 + by, r.Y1 + by);

    Rect Hit(string name) => _reticlePage || _settingsPage ? ReticleHit(name) : name switch
    {
        "same" => _same,
        "hprev" => _hunterPrev,
        "hnext" => _hunterNext,
        "mprev" => _modePrev,
        "mnext" => _modeNext,
        "view0" => _viewBtns[0],
        "view1" => _viewBtns[1],
        "st0" => _styleBtns[0],
        "st1" => _styleBtns[1],
        "st2" => _styleBtns[2],
        "st3" => _styleBtns[3],
        "editreticle" => _editReticle,
        "split" => _splitRow,
        "prev" => _prev,
        "next" => _next,
        "hide" => _hide,
        "reset" => _reset,
        "resetall" => _resetAll,
        "cancel" => _cancel,
        "save" => _save,
        "min" => _min,
        "try" => _try,
        "undo" => _undoBtn,
        "redo" => _redoBtn,
        "nl" => _nudge[0],
        "nr" => _nudge[1],
        "nu" => _nudge[2],
        "nd" => _nudge[3],
        _ => default
    };

    // a nudge arrow's direction (dy +1 = up)
    static (int, int)? NudgeDir(string name) => name switch
    {
        "nl" => (-1, 0),
        "nr" => (1, 0),
        "nu" => (0, 1),
        "nd" => (0, -1),
        _ => null
    };

    // ---- layout + drawing ----

    void Layout()
    {
        float u = U, w = _width, h = _height;
        float pw = MathF.Min(w - 16 * u, 300 * u), pad = 6 * u;
        bool split = SplitShown;
        float ph = pad + 186 * u + (split ? 16 * u : 0) + (PickAlt != null ? 18 * u : 0) + pad;
        if (_minimized)
        {
            // just the SHOW PANEL tab (every other part of the panel out of reach)
            (pw, ph) = (84 * u, 16 * u);
            _min = _prev = _next = _hide = _reset = _editReticle = _resetAll = _cancel = _save = _same = _try = _undoBtn = _redoBtn = default;
            _hunterPrev = _hunterNext = _modePrev = _modeNext = _splitRow = _sizeTrack = _opacityTrack = default;
            Array.Clear(_styleBtns);
            Array.Clear(_viewBtns);
            Array.Clear(_nudge);
        }
        float px, py;
        if (_panelMoved)
        {
            px = Math.Clamp(_panelX, 0, MathF.Max(0, w - pw));
            py = Math.Clamp(_panelY, 0, MathF.Max(0, h - ph));
        }
        else
        {
            px = (w - pw) / 2;
            // clear of the picked part: the half of the screen it isn't in
            bool lower = !HasSelected || _layout.Drawn(_selected!).CentreY < h / 2;
            py = lower ? h - ph - 10 * u : 10 * u;
        }
        _panel = new Rect(px, py, px + pw, py + ph);
        if (_minimized) return;
        float y = py + pad;
        float x0 = px + pad, x1 = px + pw - pad;
        // whose HUD (the main menu: < HUNTER > picks another); the _ at its right end folds the panel away
        _header = new Rect(x0, y, x1, y + 12 * u);
        _min = new Rect(x1 - 16 * u, y, x1, y + 12 * u);
        _hunterPrev = new Rect(x0, y, x0 + 16 * u, y + 12 * u);
        // (the main menu: < HUNTER > < MODE >, narrower, so both fit beside how the profiles are set)
        float pick = PickMode != null ? 104 * u : 128 * u;
        _hunterNext = new Rect(x0 + pick - 16 * u, y, x0 + pick, y + 12 * u);
        _modePrev = PickMode != null ? new Rect(x0 + pick + 4 * u, y, x0 + pick + 20 * u, y + 12 * u) : default;
        _modeNext = PickMode != null ? new Rect(x0 + 2 * pick - 12 * u, y, x0 + 2 * pick + 4 * u, y + 12 * u) : default;
        y += 16 * u;
        if (PickAlt != null)
        {
            _viewRow = new Rect(x0, y, x1, y + 14 * u);
            float vl = x0 + 66 * u, vw = (x1 - vl - 2 * u) / 2;
            _viewBtns[0] = new Rect(vl, y, vl + vw, y + 14 * u);
            _viewBtns[1] = new Rect(x1 - vw, y, x1, y + 14 * u);
            y += 18 * u;
        }
        _title = new Rect(x0, y, x1, y + 14 * u);
        _prev = new Rect(x0, y, x0 + 20 * u, y + 14 * u);
        _next = new Rect(x1 - 20 * u, y, x1, y + 14 * u);
        y += 18 * u;
        float trackL = x0 + 66 * u, trackR = x1 - 40 * u;
        _sizeTrack = new Rect(trackL, y + 5 * u, trackR, y + 9 * u);
        y += 17 * u;
        _opacityTrack = new Rect(trackL, y + 5 * u, trackR, y + 9 * u);
        y += 17 * u;
        // MOVE: < > ^ v, one screen pixel a tap, and where the part's top left is (screen pixels)
        _moveRow = new Rect(x0, y, x1, y + 16 * u);
        for (int k = 0; k < _nudge.Length; k++)
        {
            float nx = trackL + k * 22 * u;
            _nudge[k] = new Rect(nx, y + u, nx + 20 * u, y + 15 * u);
        }
        y += 18 * u;
        // STYLE: the part's versions side by side (a segmented control, like the HUD presets of the popular shooters)
        _styleRow = new Rect(x0, y, x1, y + 16 * u);
        int styles = HasSelected && HudStyleArt.Styled(_selected!) ? HudStyleArt.Picks(_selected!).Length : 0;
        float sl = trackL, sw = styles > 0 ? (x1 - sl - (styles - 1) * 2 * u) / styles : 0;
        for (int k = 0; k < _styleBtns.Length; k++)
        {
            _styleBtns[k] = k < styles ? new Rect(sl + k * (sw + 2 * u), y + u, sl + k * (sw + 2 * u) + sw, y + 15 * u) : default;
        }
        y += 20 * u;
        // AMMO on COMPACT or MINIMAL: [ ] SPLIT MISSILES (the whole row is the box's hit area)
        _splitRow = split ? new Rect(trackL, y - 3 * u, x1, y + 11 * u) : default;
        if (split) y += 16 * u;
        float gap = 4 * u, third = (x1 - x0 - 2 * gap) / 3;
        float quarter = (x1 - x0 - 3 * gap) / 4;
        if (ReticlePicked)
        {
            // the reticle: its own look as well (the RETICLE page, HudEditor.Reticle.cs)
            _hide = new Rect(x0, y, x0 + quarter, y + 18 * u);
            _reset = new Rect(x0 + quarter + gap, y, x0 + 2 * quarter + gap, y + 18 * u);
            _same = new Rect(x0 + 2 * (quarter + gap), y, x0 + 3 * quarter + 2 * gap, y + 18 * u);
            _editReticle = new Rect(x1 - quarter, y, x1, y + 18 * u);
        }
        else
        {
            _hide = new Rect(x0, y, x0 + third, y + 18 * u);
            _reset = new Rect(x0 + third + gap, y, x0 + 2 * third + gap, y + 18 * u);
            _same = new Rect(x1 - third, y, x1, y + 18 * u);
            _editReticle = default;
        }
        y += 22 * u;
        // UNDO | REDO
        float half = (x1 - x0 - gap) / 2;
        _undoBtn = new Rect(x0, y, x0 + half, y + 16 * u);
        _redoBtn = new Rect(x1 - half, y, x1, y + 16 * u);
        y += 20 * u;
        if (Try != null)
        {
            // the main menu: HUD SETTINGS | TRY IT | EXIT | SAVE
            _resetAll = new Rect(x0, y, x0 + quarter, y + 18 * u);
            _try = new Rect(x0 + quarter + gap, y, x0 + 2 * quarter + gap, y + 18 * u);
            _cancel = new Rect(x0 + 2 * (quarter + gap), y, x0 + 3 * quarter + 2 * gap, y + 18 * u);
            _save = new Rect(x1 - quarter, y, x1, y + 18 * u);
            return;
        }
        _try = default;
        _resetAll = new Rect(x0, y, x0 + third, y + 18 * u);
        _cancel = new Rect(x0 + third + gap, y, x0 + 2 * third + gap, y + 18 * u);
        _save = new Rect(x1 - third, y, x1, y + 18 * u);
    }

    public void Draw(UiGlDrawer drawer, int width, int height)
    {
        _width = width;
        _height = height;
        double now = _clock.Elapsed.TotalSeconds;
        float dt = (float)Math.Clamp(now - _last, 0, 0.1);
        _last = now;
        SyncScreenParts();
        if (!_reticlePage && HasSelected && now - _stickAt < 0.25 && MathF.Abs(_stick) > 0.2f)
        {
            SetScale(_selected!, Scale(_selected!) - _stick * dt * 0.8f);
        }
        if (_altShown != _layout.AltShown && _layout.AltShown == AltAt) // (not while another hunter's or mode's view starts)
        {
            // the other VIEW is up: its own parts first (BOMBS or the drone's in alt form)
            _altShown = _layout.AltShown;
            if (!HasSelected) _selected = null;
            _altPick = _altShown ? 30 : 0; // (frames: they join the order as they first draw)
        }
        if (_altPick > 0 && (_layout.Order.Contains("droneburst") ? "droneburst" : _layout.Order.Contains("bomb") ? "bomb" : null) is string own)
        {
            _selected = own;
            _altPick = 0;
        }
        else if (_altPick > 0) _altPick--;
        if (_selected == null && _layout.Order.Count > 0) _selected = _layout.Order[0];
        // a nudge arrow held: again every 0.06 s
        if (!_reticlePage && !_settingsPage && _drag == Drag.Button && NudgeDir(_button) is (int ndx, int ndy) && now >= _nudgeNext)
        {
            Nudge(ndx, ndy, 1);
            _nudgeNext = now + 0.06;
        }
        DevDragStep();
        HistoryStep(now);
        Layout();
        float u = U;
        _list.Clear();
        ReticleArt.EditorFrame = -1; // (the DRAW page sets the frame it shows: HudEditor.Draw.cs)
        if (_reticlePage || _settingsPage)
        {
            if (_reticlePage) DrawReticlePage();
            else DrawSettingsPage();
            DrawToast(now);
            drawer.Draw(_list, width, height, false);
            return;
        }
        bool dragging = _drag is Drag.Element or Drag.Resize;
        foreach (string id in _layout.Order)
        {
            if (!_layout.Homes.ContainsKey(id) || id == _selected || HudLayout.Screen(id)) continue; // (screen parts: only when picked)
            HudLayout.Box b = _layout.Drawn(id);
            float a = _layout.Live.Contains(id) ? 0.55f : 0.3f;
            if (Hidden(id)) Dashed(b, MathF.Max(1, 0.75f * u), 0.8f, 0.8f, 0.8f, a);
            else Frame(b.Left, b.Top, b.Right, b.Bottom, MathF.Max(1, 0.75f * u), 1, 1, 1, a);
            // (a part not on screen now, e.g. a pickup not held or the clock: its name in its box, so it can be found)
            if (!_layout.Live.Contains(id))
            {
                string name = HudLayout.Name(id);
                float s = 0.6f * u, tw = s_font!.MeasureCanvas(name, s);
                if (tw > b.Width - 2 * u && tw > 0) s *= MathF.Max(0.35f, (b.Width - 2 * u) / tw);
                Text(name, b.CentreX, b.CentreY - 4 * s, 2, s, 1, 1, 1, 0.55f);
            }
        }
        DrawGuides();
        if (HasSelected)
        {
            HudLayout.Box b = _layout.Drawn(_selected!);
            float t = MathF.Max(2, 1.5f * u);
            if (Hidden(_selected!)) Dashed(b, t, Yellow[0], Yellow[1], Yellow[2], 1);
            else Frame(b.Left - t, b.Top - t, b.Right + t, b.Bottom + t, t, Yellow[0], Yellow[1], Yellow[2], 1);
            if (!dragging) Label(b);
        }
        if (!dragging) DrawPanel();
        DrawToast(now);
        drawer.Draw(_list, width, height, false);
        if (LoupeWanted()) DrawLoupe(drawer, _list.Textures); // (a finger on a small part: HudEditor.Move.cs)
    }

    void DrawToast(double now)
    {
        if (now >= _toastUntil || _toast.Length == 0) return;
        float u = U;
        float tw = s_font!.MeasureCanvas(_toast, u) + 12 * u;
        float ty = _panel.Y0 > _height / 2 ? _panel.Y0 - 16 * u : _panel.Y1 + 4 * u;
        float tx = _reticlePage ? (_panel.X0 + _panel.X1) / 2 : _width / 2f;
        if (_reticlePage) ty = _panel.Y1 + 4 * u > _height - 14 * u ? _panel.Y0 + 2 * u : _panel.Y1 + 4 * u;
        if (_settingsPage) ty = _panel.Y0 > 16 * u ? _panel.Y0 - 14 * u : _panel.Y1 + 2 * u;
        // no room under the panel (a tall one that starts above the middle: SAVED was off the bottom of the screen, owner 12-26):
        // over it, and never past the screen's edges
        if (ty + 13 * u > _height) ty = _panel.Y0 - 16 * u;
        ty = MathF.Max(2 * u, MathF.Min(ty, _height - 13 * u));
        Fill(tx - tw / 2, ty, tx + tw / 2, ty + 12 * u, 0, 0, 0, 0.75f);
        Text(_toast, tx, ty + 2 * u, 2, u, 1, 1, 1, 1);
    }

    // the picked part's name over (or under) its box
    void Label(HudLayout.Box b)
    {
        float u = U;
        string name = HudLayout.Name(_selected!);
        float tw = s_font!.MeasureCanvas(name, u) + 8 * u;
        float y = b.Top - 15 * u;
        if (y < 2 * u) y = b.Bottom + 4 * u;
        float cx = Math.Clamp(b.CentreX, tw / 2, _width - tw / 2);
        Fill(cx - tw / 2, y, cx + tw / 2, y + 11 * u, Yellow[0], Yellow[1], Yellow[2], 1);
        Text(name, cx, y + 1.5f * u, 2, u, 0.05f, 0.05f, 0.05f, 1);
    }

    void DrawPanel()
    {
        float u = U;
        Rect p = _panel;
        Fill(p.X0, p.Y0, p.X1, p.Y1, 0.03f, 0.06f, 0.1f, 0.9f);
        Frame(p.X0, p.Y0, p.X1, p.Y1, MathF.Max(1, u), Cyan[0], Cyan[1], Cyan[2], 0.9f);
        if (_minimized)
        {
            // the folded panel: SHOW PANEL, with a little window icon
            bool down = _drag == Drag.Panel && _tabTap;
            if (down) Fill(p.X0, p.Y0, p.X1, p.Y1, 0.3f, 0.4f, 0.5f, 0.35f);
            float ix = p.X0 + 5 * u, iy = p.Y0 + 4 * u, t = MathF.Max(1, 0.75f * u);
            Frame(ix, iy, ix + 10 * u, iy + 8 * u, t, Cyan[0], Cyan[1], Cyan[2], 1);
            Fill(ix, iy, ix + 10 * u, iy + 2.5f * u, Cyan[0], Cyan[1], Cyan[2], 1);
            FitText("SHOW PANEL", (ix + 10 * u + p.X1) / 2, p.Y0 + 4 * u, p.X1 - ix - 14 * u, u, Yellow[0], Yellow[1], Yellow[2]);
            return;
        }
        bool has = HasSelected;
        string id = _selected ?? "";
        // header: whose HUD this is (< HUNTER > in the main menu), and how the profiles are set
        string hunter = HudProfiles.HunterName(_layout.HunterKey);
        float hs = 0.8f * u;
        if (PickHunter != null)
        {
            Button(_hunterPrev, "<", true, false);
            Button(_hunterNext, ">", true, false);
            FitText(hunter, (_hunterPrev.X1 + _hunterNext.X0) / 2, _header.Y0 + 2.5f * u, _hunterNext.X0 - _hunterPrev.X1 - 2 * u, hs, 1, 1, 1);
        }
        else Text(hunter, _header.X0 + 2 * u, _header.Y0 + 2.5f * u, 0, hs, 1, 1, 1, 1);
        if (PickMode != null)
        {
            // the match whose HUD this is (the main menu: < MODE > rebuilds the view in that mode)
            Button(_modePrev, "<", true, false);
            Button(_modeNext, ">", true, false);
            FitText(ModeName, (_modePrev.X1 + _modeNext.X0) / 2, _header.Y0 + 2.5f * u, _modeNext.X0 - _modePrev.X1 - 2 * u, hs, 1, 1, 1);
        }
        string mode = !_layout.Profiles.PerHunter ? PickMode != null ? "ONE HUD FOR ALL" : "ONE HUD FOR ALL HUNTERS"
            : has && _layout.Profiles.IsShared(id) ? PickMode != null ? "PER HUNTER, SHARED" : "PER HUNTER - THIS PART SHARED" : "PER HUNTER";
        float modeRoom = _min.X0 - (PickMode != null ? _modeNext.X1 : _hunterNext.X1) - 6 * u;
        float ms = hs, mw = s_font!.MeasureCanvas(mode, hs);
        if (mw > modeRoom && mw > 0) ms *= modeRoom / mw;
        Text(mode, _min.X0 - 3 * u, _header.Y0 + 2.5f * u, 1, ms, 0.6f, 0.75f, 0.85f, 1);
        // MINIMIZE: a _ (a bar, as a window's title bar has)
        Button(_min, "", true, false);
        Fill(_min.X0 + 4 * u, _min.Y1 - 4 * u, _min.X1 - 4 * u, _min.Y1 - 4 * u + MathF.Max(1, 1.5f * u), 1, 1, 1, 1);
        Fill(_header.X0, _header.Y1 + 1.5f * u, _header.X1, _header.Y1 + 1.5f * u + MathF.Max(1, 0.5f * u), Cyan[0], Cyan[1], Cyan[2], 0.35f);
        if (PickAlt != null)
        {
            // VIEW: the HUD on foot or in alt form (its bombs, boost, drone dials)
            Text("VIEW", _panel.X0 + 6 * u, _viewRow.Y0 + 3 * u, 0, u, 0.85f, 0.9f, 1, 1);
            for (int k = 0; k < 2; k++)
            {
                Rect b = _viewBtns[k];
                bool on = k == 1 == AltAt;
                Button(b, k == 1 ? "ALT FORM" : "ON FOOT", true, on);
                if (on) Frame(b.X0, b.Y0, b.X1, b.Y1, MathF.Max(1, u), Yellow[0], Yellow[1], Yellow[2], 1);
            }
        }
        // title: < NAME >, draggable
        Button(_prev, "<", true, false);
        Button(_next, ">", true, false);
        string title = _layout.Order.Count == 0 ? "NO HUD ON SCREEN" : has ? HudLayout.Name(id) : "TAP A PART OF THE HUD";
        if (has && Hidden(id)) title += " (HIDDEN)";
        Text(title, (_title.X0 + _title.X1) / 2, _title.Y0 + 3 * u, 2, u, Yellow[0], Yellow[1], Yellow[2], 1);
        bool sizable = has && HudLayout.Sizable(id);
        Slider(_sizeTrack, "SIZE", sizable ? (Scale(id) - LayoutEdit.MinScale) / (LayoutEdit.MaxScale - LayoutEdit.MinScale) : 1f / 3,
            sizable ? Percent(Scale(id)) : "-", sizable);
        Slider(_opacityTrack, "OPACITY", has ? (Opacity(id) - 0.1f) / 0.9f : 1, has ? Percent(Opacity(id)) : "-", has);
        // MOVE: the nudge arrows and the top left's place (screen pixels)
        bool movable = has && HudLayout.Movable(id);
        float ma = movable ? 1 : 0.35f;
        Text("MOVE", _panel.X0 + 6 * u, _moveRow.Y0 + 4 * u, 0, u, 0.85f, 0.9f, 1, ma);
        for (int k = 0; k < _nudge.Length; k++)
        {
            Button(_nudge[k], "", movable, false);
            Arrow(_nudge[k], k, ma);
        }
        string where = "-";
        if (movable)
        {
            HudLayout.Box b = _layout.Drawn(id);
            where = "X " + (int)MathF.Round(b.Left) + "  Y " + (int)MathF.Round(b.Top);
        }
        Text(where, _moveRow.X1, _moveRow.Y0 + 4 * u, 1, u, 1, 1, 1, ma);
        // STYLE: MPH | PRIME | COMPACT | MINIMAL (the part's look drawn now lit)
        // (a part with no styles shows no STYLE row: owner 2026-11-29, the reticle's greyed "ITS LOOK: EDIT RETICLE")
        bool styled = has && HudStyleArt.Styled(id);
        if (styled) Text("STYLE", _panel.X0 + 6 * u, _styleRow.Y0 + 4 * u, 0, u, 0.85f, 0.9f, 1, 1);
        if (styled)
        {
            string[] picks = HudStyleArt.Picks(id);
            string current = HudStyleArt.Effective(id, _layout.Style(id));
            for (int k = 0; k < picks.Length && k < _styleBtns.Length; k++)
            {
                Rect b = _styleBtns[k];
                bool on = picks[k] == current;
                Button(b, HudStyles.Name(picks[k]), true, on);
                if (on) Frame(b.X0, b.Y0, b.X1, b.Y1, MathF.Max(1, u), Yellow[0], Yellow[1], Yellow[2], 1);
            }
        }
        if (SplitShown)
        {
            float bs = 10 * u, bx = _splitRow.X0, by = _splitRow.Y0 + 2 * u;
            bool on = _layout.MissilesSplit, down = _drag == Drag.Button && _button == "split";
            Fill(bx, by, bx + bs, by + bs, 0.08f, 0.1f, 0.14f, down ? 0.6f : 0.95f);
            Frame(bx, by, bx + bs, by + bs, MathF.Max(1, 0.75f * u), Cyan[0], Cyan[1], Cyan[2], 0.9f);
            if (on) Fill(bx + 2.5f * u, by + 2.5f * u, bx + bs - 2.5f * u, by + bs - 2.5f * u, Yellow[0], Yellow[1], Yellow[2], 1);
            Text("SPLIT MISSILES", bx + bs + 5 * u, _splitRow.Y0 + 3 * u, 0, u, on ? Yellow[0] : 0.85f, on ? Yellow[1] : 0.9f,
                on ? Yellow[2] : 1, 1);
        }
        Button(_hide, has && Hidden(id) ? "SHOW" : "HIDE", has, false);
        Button(_reset, "RESET", has, false);
        // who this part's changes reach: this hunter only, or every hunter (PER HUNTER only; ONE HUD FOR ALL HUNTERS shares
        // every part). Named for what it does (owner 2026-11-29: "same for all" was "really confusing")
        bool canShare = has && !HudLayout.Screen(id) && _layout.Profiles.PerHunter;
        bool shared = !_layout.Profiles.PerHunter || (has && _layout.Profiles.IsShared(id));
        Button(_same, shared ? "FOR ALL HUNTERS" : "FOR " + hunter + " ONLY", canShare, shared && canShare);
        if (ReticlePicked) Button(_editReticle, _layout.ReticleOf(_selected).IsGame ? "EDIT RETICLE" : "EDIT RETICLE*", true, true);
        Button(_undoBtn, "UNDO", CanUndo, false);
        Button(_redoBtn, "REDO", CanRedo, false);
        Arrow(new Rect(_undoBtn.X0 + 4 * u, _undoBtn.Y0, _undoBtn.X0 + 16 * u, _undoBtn.Y1), 0, CanUndo ? 0.8f : 0.3f);
        Arrow(new Rect(_redoBtn.X1 - 16 * u, _redoBtn.Y0, _redoBtn.X1 - 4 * u, _redoBtn.Y1), 1, CanRedo ? 0.8f : 0.3f);
        Button(_resetAll, "HUD SETTINGS", true, false);
        if (Try != null) Button(_try, "TRY IT", true, false);
        Button(_cancel, ExitLabel, true, ExitArmed);
        Button(_save, "SAVE", true, true);
        // the pad's keys (touch: tap, drag, pinch)
        float room = p.X1 - p.X0 - 8 * u;
        FitText(ReticlePicked ? "A EDIT RETICLE  L/R PICK  D-PAD MOVE  R-STICK SIZE  L2/R2 FADE"
            : SplitShown || has && id == "ammo" ? "A STYLE / SPLIT MISSILES  L/R PICK  D-PAD MOVE  R-STICK SIZE  L2/R2 FADE"
            : "A STYLE  L/R PICK  D-PAD MOVE  R-STICK SIZE  L2/R2 FADE", (p.X0 + p.X1) / 2, _save.Y1 + 3 * u, room, 0.7f * u, 0.6f, 0.7f, 0.8f);
        FitText("X HIDE  Y RESET  SELECT HUD SETTINGS  B EXIT  START SAVE", (p.X0 + p.X1) / 2, _save.Y1 + 10 * u, room, 0.7f * u, 0.6f, 0.7f, 0.8f);
    }

    static string Percent(float f) => (int)MathF.Round(f * 100) + "%";

    void Slider(Rect track, string label, float f, string value, bool enabled)
    {
        float u = U, a = enabled ? 1 : 0.35f;
        Text(label, _panel.X0 + 6 * u, track.Y0 - 2 * u, 0, u, 0.85f, 0.9f, 1, a);
        Fill(track.X0, track.Y0, track.X1, track.Y1, 0.2f, 0.25f, 0.3f, a);
        float fx = track.X0 + Math.Clamp(f, 0, 1) * track.W;
        Fill(track.X0, track.Y0, fx, track.Y1, Cyan[0], Cyan[1], Cyan[2], a);
        float k = 5 * u, cy = (track.Y0 + track.Y1) / 2;
        Fill(fx - k / 2, cy - k, fx + k / 2, cy + k, 1, 1, 1, a);
        Text(value, track.X1 + 36 * u, track.Y0 - 2 * u, 1, u, 1, 1, 1, a);
    }

    void Button(Rect r, string label, bool enabled, bool accent)
    {
        float u = U, a = enabled ? 1 : 0.35f;
        bool down = _drag == Drag.Button && Hit(_button).X0 == r.X0 && Hit(_button).Y0 == r.Y0;
        float shade = down ? 0.32f : 0.14f;
        Fill(r.X0, r.Y0, r.X1, r.Y1, shade * 0.8f, shade * 1.2f, shade * 1.6f, 0.95f * a);
        Frame(r.X0, r.Y0, r.X1, r.Y1, MathF.Max(1, 0.75f * u), Cyan[0], Cyan[1], Cyan[2], 0.6f * a);
        float[] c = accent ? Yellow : new[] { 1f, 1f, 1f };
        // a long label shrinks to fit its button
        float s = u, room = r.W - 4 * u, tw = s_font!.MeasureCanvas(label, u);
        if (tw > room && tw > 0) s = u * room / tw;
        Text(label, (r.X0 + r.X1) / 2, (r.Y0 + r.Y1) / 2 - 4 * s, 2, s, c[0], c[1], c[2], a);
    }

    void Text(string text, float x, float y, int align, float scale, float r, float g, float b, float a)
    {
        s_font!.EmitCanvas(text, x, y, align, scale, r, g, b, a, _list);
    }

    void Fill(float x0, float y0, float x1, float y1, float r, float g, float b, float a)
    {
        _list.Quad(-1, x0, y0, x1, y1, 0, 0, 0, 0, r, g, b, a);
    }

    void Frame(float x0, float y0, float x1, float y1, float t, float r, float g, float b, float a)
    {
        Fill(x0, y0, x1, y0 + t, r, g, b, a);
        Fill(x0, y1 - t, x1, y1, r, g, b, a);
        Fill(x0, y0 + t, x0 + t, y1 - t, r, g, b, a);
        Fill(x1 - t, y0 + t, x1, y1 - t, r, g, b, a);
    }

    // a hidden part: a dashed box
    void Dashed(HudLayout.Box box, float t, float r, float g, float b, float a)
    {
        float dash = 4 * U;
        for (float x = box.Left; x < box.Right; x += dash * 2)
        {
            float x1 = MathF.Min(x + dash, box.Right);
            Fill(x, box.Top, x1, box.Top + t, r, g, b, a);
            Fill(x, box.Bottom - t, x1, box.Bottom, r, g, b, a);
        }
        for (float y = box.Top; y < box.Bottom; y += dash * 2)
        {
            float y1 = MathF.Min(y + dash, box.Bottom);
            Fill(box.Left, y, box.Left + t, y1, r, g, b, a);
            Fill(box.Right - t, y, box.Right, y1, r, g, b, a);
        }
    }
}
