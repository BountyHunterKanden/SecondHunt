using System;
using System.Collections.Generic;
using MphRecomp.Config;
using MphRecomp.Frontend;

namespace MphRecomp.App;

// The HUD editor's HUD SETTINGS page (P4, owner 2026-11-16 / 2026-11-23: "an option to have a per hunter profile or one
// master profile for all hunters and options to keep element static or variable (change per hunter)"; "I don't want it
// to always be Samus because I want the per hunter view and options and remember that I also want master options for
// each so if one player wants all hunters to have a corresponding element look the same, they can"). Like the per-hero
// HUD settings of the popular hero shooters: whose HUD you're editing (the main menu's CUSTOMIZE HUD picks any hunter;
// the pause edits the hunter being played), ONE HUD FOR ALL HUNTERS or PER HUNTER, and resetting (EVERY PART'S STYLE
// went too, owner 2026-11-29: "i still kind of want to get rid of the "every parts style" selector": styles are per part). Whether one part's changes reach every hunter is the main panel's FOR <HUNTER> ONLY / FOR ALL
// HUNTERS button; the SAME FOR ALL rows that were here went (owner 2026-11-29: "really confusing ... either i totally dont
// understand these settings or theyre bloat": EVERY PART SAME FOR ALL was ONE HUD FOR ALL HUNTERS again, and the picked
// part's row was that button again; MAKE EVERY HUNTER LIKE went too: "it should just be handled element by element and the
// one master switch"). Pad: up / down pick a row, left / right or A change it, B back, Start saves.
// Config/HudProfiles.cs holds the data.
internal sealed partial class HudEditor
{
    bool _settingsPage;
    int _sRow;
    readonly float[] _sRowY = new float[SRowCount];

    const int SRowHunter = 0, SRowMode = 1, SRowView = 2, SRowProfiles = 3, SRowReset = 4, SRowResetAll = 5, SRowCount = 6;

    // the main menu's CUSTOMIZE HUD: show and edit another hunter's HUD (MenuHudPreview reloads the view on that hunter);
    // null in the pause (its HUD is the hunter being played)
    public Action<string>? PickHunter;

    // the main menu's CUSTOMIZE HUD: whose match's HUD it shows (owner 2026-11-29: "our editor ... needs to be able to edit
    // elements specific to other game modes"; MenuHudPreview rebuilds the view in that mode); null in the pause (the mode
    // being played)
    public Action<int>? PickMode;
    public string[] ModeNames = Array.Empty<string>();
    public int ModeAt;

    void StepMode(int dir)
    {
        if (PickMode == null || ModeNames.Length == 0) return;
        PickMode((ModeAt + dir + ModeNames.Length) % ModeNames.Length);
    }

    // the main menu's CUSTOMIZE HUD: the HUD on foot or in alt form (owner 2026-12-26: "should there be a second alt form view
    // for hud editing maybe"); null in the pause (the form the player is in, the other's parts as outlines)
    public Action<bool>? PickAlt;
    public bool AltAt;
    bool _altShown;
    int _altPick;

    void SetView(bool alt)
    {
        if (PickAlt != null && alt != AltAt) PickAlt(alt);
    }

    string ModeName => ModeAt >= 0 && ModeAt < ModeNames.Length ? ModeNames[ModeAt] : "";

    HudProfiles Prof => _layout.Profiles;
    string Key => _layout.HunterKey;
    bool PerHunter => Prof.PerHunter;

    void OpenSettingsPage()
    {
        _settingsPage = true;
        _sRow = PickHunter != null ? SRowHunter : SRowProfiles;
        _drag = Drag.None;
    }

    void CloseSettingsPage()
    {
        _settingsPage = false;
        _drag = Drag.None;
    }

    bool SRowOn(int row) => row switch
    {
        SRowHunter => PickHunter != null,
        SRowMode => PickMode != null,
        SRowView => PickAlt != null,
        SRowResetAll => PerHunter,
        _ => true,
    };

    // ---- changes ----

    void StepHunter(int dir)
    {
        if (PickHunter == null) return;
        string[] keys = HudProfiles.HunterKeys;
        int i = Array.IndexOf(keys, Key);
        string next = keys[((i < 0 ? 0 : i) + dir + keys.Length) % keys.Length];
        PickHunter(next);
    }

    void SetPerHunter(bool on)
    {
        if (Prof.PerHunter == on) return;
        Prof.PerHunter = on;
        _layout.Resolve();
        Toast(on ? "EACH HUNTER HAS ITS OWN HUD" : "ONE HUD FOR ALL HUNTERS");
    }

    // a part's style (AUTO stored for the one the part ships in, so it follows the HUD setting)
    void SetStyleOf(string id, string style)
    {
        if (!HudStyleArt.Styled(id)) return;
        string store = style == HudStyleArt.Effective(id, HudStyles.Auto) ? HudStyles.Auto : style;
        Prof.SetStyle(Key, id, store);
        _layout.Resolve();
    }

    void CycleStyle(string id, int dir)
    {
        if (!HudStyleArt.Styled(id)) return;
        string[] picks = HudStyleArt.Picks(id);
        int i = Array.IndexOf(picks, HudStyleArt.Effective(id, _layout.Style(id)));
        string next = picks[((i < 0 ? 0 : i) + dir + picks.Length) % picks.Length];
        SetStyleOf(id, next);
        Toast(HudLayout.Name(id) + ": " + HudStyles.Name(next));
    }

    void ToggleShared(string id)
    {
        if (HudLayout.Screen(id)) return;
        if (!PerHunter)
        {
            Toast("ONE HUD FOR ALL HUNTERS: EVERY PART IS SHARED");
            return;
        }
        bool on = !Prof.IsShared(id);
        Prof.SetShared(Key, id, on);
        _layout.Resolve();
        Toast(HudLayout.Name(id) + (on ? ": CHANGES REACH EVERY HUNTER" : ": " + HudProfiles.HunterName(Key) + " ONLY"));
    }

    void ResetEveryHunter()
    {
        Prof.ResetEverything();
        _layout.Resolve();
        Toast("EVERY HUNTER'S HUD AS SHIPPED");
    }

    void SStep(int row, int dir)
    {
        _sRow = row;
        if (!SRowOn(row)) return;
        switch (row)
        {
            case SRowHunter: StepHunter(dir); break;
            case SRowMode: StepMode(dir); break;
            case SRowView: SetView(!AltAt); break;
            case SRowProfiles: SetPerHunter(!PerHunter); break;
            case SRowReset: ResetAll(); break;
            case SRowResetAll: ResetEveryHunter(); break;
        }
    }

    // ---- input ----

    void SettingsPress(MenuKeys keys)
    {
        if ((keys & (MenuKeys.B | MenuKeys.Select)) != 0) { CloseSettingsPage(); return; }
        if ((keys & MenuKeys.Start) != 0) { Save(); return; }
        int dx = ((keys & MenuKeys.Right) != 0 ? 1 : 0) - ((keys & MenuKeys.Left) != 0 ? 1 : 0);
        int dy = ((keys & MenuKeys.Up) != 0 ? 1 : 0) - ((keys & MenuKeys.Down) != 0 ? 1 : 0);
        if (dx != 0 || dy != 0) SettingsNavigate(dx, dy);
        if ((keys & MenuKeys.A) != 0) SStep(_sRow, 1);
        if ((keys & MenuKeys.L) != 0 && PickHunter != null) StepHunter(-1);
        if ((keys & MenuKeys.R) != 0 && PickHunter != null) StepHunter(1);
    }

    void SettingsNavigate(int dx, int dy)
    {
        if (dy != 0)
        {
            int row = _sRow;
            for (int n = 0; n < SRowCount; n++)
            {
                row = (row - dy + SRowCount) % SRowCount;
                if (SRowOn(row)) break;
            }
            _sRow = row;
        }
        // (left / right change the cycling rows; the buttons need A or a tap)
        if (dx != 0 && _sRow is SRowHunter or SRowMode or SRowView or SRowProfiles) SStep(_sRow, dx);
    }

    void SettingsDown(float x, float y)
    {
        _downX = x;
        _downY = y;
        _drag = Drag.None;
        foreach ((string name, Rect r) in _rHits)
        {
            if (!r.Contains(x, y)) continue;
            _drag = Drag.Button;
            _button = name;
            return;
        }
    }

    void SettingsClick(string name)
    {
        switch (name)
        {
            case "back":
            case "hback": CloseSettingsPage(); return;
            case "cancel": Exit(); return;
            case "save": Save(); return;
        }
        // "s<row>prev" / "s<row>next" / "s<row>"
        if (name.Length < 2 || name[0] != 's') return;
        int end = 1;
        while (end < name.Length && char.IsDigit(name[end])) end++;
        if (!int.TryParse(name.AsSpan(1, end - 1), out int row)) return;
        string rest = name.Substring(end);
        SStep(row, rest == "prev" ? -1 : 1);
    }

    // ---- drawing ----

    void DrawSettingsPage()
    {
        float u = U, w = _width, h = _height;
        float pw = MathF.Min(w - 16 * u, 300 * u), pad = 6 * u;
        float rowH = 17 * u;
        float ph = MathF.Min(h - 16 * u, pad + 18 * u + SRowCount * rowH + 26 * u + 6 * u + 18 * u + 12 * u + pad);
        float px = (w - pw) / 2, py = (h - ph) / 2;
        _panel = new Rect(px, py, px + pw, py + ph);
        _rHits.Clear();
        Fill(_panel.X0, _panel.Y0, _panel.X1, _panel.Y1, 0.03f, 0.06f, 0.1f, 0.94f);
        Frame(_panel.X0, _panel.Y0, _panel.X1, _panel.Y1, MathF.Max(1, u), Cyan[0], Cyan[1], Cyan[2], 0.9f);
        float x0 = px + pad, x1 = px + pw - pad;
        float y = py + pad;
        var back = new Rect(x0, y, x0 + 20 * u, y + 14 * u);
        // (its own name: the BACK button below took "back" too, so this arrow had no hit box and did nothing, owner 11-29)
        _rHits["hback"] = back;
        Button(back, "<", true, false);
        Text("HUD SETTINGS", (x0 + x1) / 2, y + 3 * u, 2, u, Yellow[0], Yellow[1], Yellow[2], 1);
        y += 18 * u;

        string hunter = HudProfiles.HunterName(Key);
        float l = x0 + 132 * u, r = x1;
        for (int row = 0; row < SRowCount; row++)
        {
            _sRowY[row] = y;
            bool on = SRowOn(row);
            RowBand(row, y, rowH, x0, x1);
            float a = on ? 1 : 0.35f;
            switch (row)
            {
                case SRowHunter:
                    Label("HUNTER", x0 + 4 * u, y, rowH, a);
                    SCycler(row, l, r, y, rowH, PickHunter != null ? hunter : hunter + " (PLAYING)", on);
                    break;
                case SRowMode:
                    Label("MODE", x0 + 4 * u, y, rowH, a);
                    SCycler(row, l, r, y, rowH, PickMode != null ? ModeName : "THE MATCH PLAYED", on);
                    break;
                case SRowView:
                    Label("VIEW", x0 + 4 * u, y, rowH, a);
                    SCycler(row, l, r, y, rowH, PickAlt == null ? "THE FORM PLAYED" : AltAt ? "ALT FORM" : "ON FOOT", on);
                    break;
                case SRowProfiles:
                    Label("HUD", x0 + 4 * u, y, rowH, a);
                    SCycler(row, l, r, y, rowH, PerHunter ? "PER HUNTER" : "ONE FOR ALL HUNTERS", on);
                    break;
                case SRowReset:
                    SButton(row, x0 + 4 * u, x1, y, rowH, PerHunter ? "RESET " + hunter + "'S HUD" : "RESET THE HUD", on, false);
                    break;
                case SRowResetAll:
                    SButton(row, x0 + 4 * u, x1, y, rowH, "RESET EVERY HUNTER'S HUD", on, false);
                    break;
            }
            y += rowH;
        }
        // what PER HUNTER means, in a line or two
        string hint = PerHunter
            ? "EACH HUNTER KEEPS ITS OWN HUD. TO SHARE ONE PART WITH EVERY HUNTER, PICK IT AND SET IT FOR ALL HUNTERS."
            : "EVERY HUNTER USES THIS ONE HUD. PICK PER HUNTER TO GIVE EACH ITS OWN.";
        HintLines(hint, (x0 + x1) / 2, y + 3 * u, x1 - x0, 0.7f * u);
        y += 26 * u;
        float gap = 4 * u, third = (x1 - x0 - 2 * gap) / 3;
        var bBack = new Rect(x0, y, x0 + third, y + 18 * u);
        var bCancel = new Rect(x0 + third + gap, y, x0 + 2 * third + gap, y + 18 * u);
        var bSave = new Rect(x1 - third, y, x1, y + 18 * u);
        _rHits["back"] = bBack;
        _rHits["cancel"] = bCancel;
        _rHits["save"] = bSave;
        Button(bBack, "BACK", true, false);
        Button(bCancel, ExitLabel, true, ExitArmed);
        Button(bSave, "SAVE", true, true);
        string keys = PickHunter != null ? "UP/DOWN PICK  LEFT/RIGHT OR A CHANGE  L/R HUNTER  B BACK  START SAVE"
            : "UP/DOWN PICK  LEFT/RIGHT OR A CHANGE  B BACK  START SAVE";
        FitText(keys, (x0 + x1) / 2, bSave.Y1 + 4 * u, x1 - x0, 0.65f * u, 0.6f, 0.7f, 0.8f);
    }

    void RowBand(int row, float y, float rowH, float x0, float x1)
    {
        if (row != _sRow) return;
        float u = U;
        Fill(x0, y, x1, y + rowH, 1, 1, 1, 0.06f);
        Fill(x0, y + u, x0 + 2 * u, y + rowH - u, Yellow[0], Yellow[1], Yellow[2], 1);
    }

    void Label(string text, float x, float y, float rowH, float a)
    {
        float u = U, s = 0.85f * u;
        float room = 128 * u - (x - _panel.X0), tw = s_font!.MeasureCanvas(text, s);
        if (tw > room && tw > 0) s *= room / tw;
        Text(text, x, y + (rowH - 8 * s) / 2, 0, s, 0.85f, 0.9f, 1, a);
    }

    void SCycler(int row, float l, float r, float y, float rowH, string value, bool enabled)
    {
        float u = U;
        var prev = new Rect(l, y + 1.5f * u, l + 16 * u, y + rowH - 1.5f * u);
        var next = new Rect(r - 16 * u, y + 1.5f * u, r, y + rowH - 1.5f * u);
        var mid = new Rect(prev.X1, prev.Y0, next.X0, next.Y1);
        if (enabled)
        {
            _rHits["s" + row + "prev"] = prev;
            _rHits["s" + row + "next"] = next;
            _rHits["s" + row] = mid;
        }
        Button(prev, "<", enabled, false);
        Button(next, ">", enabled, false);
        float room = next.X0 - prev.X1 - 4 * u, s = 0.85f * u, tw = s_font!.MeasureCanvas(value, s);
        if (tw > room && tw > 0) s *= room / tw;
        Text(value, (prev.X1 + next.X0) / 2, y + (rowH - 8 * s) / 2, 2, s, 1, 1, 1, enabled ? 1 : 0.35f);
    }

    void SButton(int row, float l, float r, float y, float rowH, string label, bool enabled, bool accent)
    {
        float u = U;
        var b = new Rect(l, y + 1.5f * u, r, y + rowH - 1.5f * u);
        if (enabled) _rHits["s" + row] = b;
        Button(b, label, enabled, accent);
    }

    // centred text, shrunk to fit one line
    void FitText(string text, float cx, float y, float room, float scale, float r, float g, float b)
    {
        float tw = s_font!.MeasureCanvas(text, scale);
        if (tw > room && tw > 0) scale *= room / tw;
        Text(text, cx, y, 2, scale, r, g, b, 1);
    }

    // centred text wrapped to two lines at a word
    void HintLines(string text, float cx, float y, float room, float scale)
    {
        if (s_font!.MeasureCanvas(text, scale) <= room)
        {
            Text(text, cx, y, 2, scale, 0.6f, 0.7f, 0.8f, 1);
            return;
        }
        int split = text.LastIndexOf(". ", StringComparison.Ordinal);
        if (split < 0) split = text.LastIndexOf(' ', text.Length / 2 + 4);
        if (split < 0) { FitText(text, cx, y, room, scale, 0.6f, 0.7f, 0.8f); return; }
        FitText(text.Substring(0, split + 1).Trim(), cx, y, room, scale, 0.6f, 0.7f, 0.8f);
        FitText(text.Substring(split + 1).Trim(), cx, y + 10 * scale, room, scale, 0.6f, 0.7f, 0.8f);
    }
}
