using System;
using System.IO;
using MphRead;
using MphRecomp.Config;
using MphRecomp.Frontend;

namespace MphRecomp.App;

// The main menus' LOOK > HUD > CUSTOMIZE HUD (owner 2026-11-23: "I don't get why we can't bring a hud into the [menu] or
// mimick one for the purpose of editing. Similar to how touch buttons is"; a practice run was ruled out): one hunter's
// own HUD over the menus, blurred and darkened behind it, and the HUD editor (Hud/HudEditor.cs) over that, as the pause
// opens it over a paused game. No map (owner 2026-11-29: "why do we have to load a map? ... just have these elements on
// a blank screen with the menu in the background blurred"): the hunter stands in a scene with no room
// (CampaignHost.StartHudView, CampaignRenderer.MenuBackdrop.cs), so no match rules (no clock, no GAME OVER), no room
// music, no sound, replay or stats; SAVE writes only the HUD's settings. Its scene builds on a worker (~0.1 s on PC);
// FrontendRenderer owns it, draws the menus under it, gives it the menus' input (FrontendSession.InputOverlay) and drops
// the arena backdrop while it's up (one MphRead scene at a time). Dev builds
// only, like the rest of the custom HUD (CUSTOMIZE HUD is HiddenInPublic). Any hunter (P4, owner 2026-11-23: "I don't
// want it to always be Samus because I want the per hunter view and options"): the editor's < HUNTER > (or HUD SETTINGS'
// HUNTER row) rebuilds the view on that hunter's rig (the Trooper on Weavel's, Dark Samus and Zero Suit Samus on Samus's:
// the same HUD) with the editor and its working copy kept (one HudLayout, handed to each view's renderer).
internal sealed class MenuHudPreview : IMenuInputOverlay, IDisposable
{
    CampaignRenderer _renderer;
    readonly RecompSettings _settings;
    readonly string _filesDir;
    // the editor's working copy, the same across the views of each hunter
    readonly HudLayout _layout;
    string? _pendingKey;
    int _pendingMode = -1;
    // the editor's MODE pick (owner 2026-11-29: "our editor ... needs to be able to edit elements specific to other game
    // modes"): whose match's HUD the view shows. No room, so the parts that need its nodes or octoliths draw stand-ins
    // (MphRead Scene.HostHudStandIn), and still no match rules. The team modes have the same parts as their free-for-all
    // ones; CAPTURE is teams only
    internal static readonly (GameMode Mode, string Name)[] Modes =
    {
        (GameMode.Battle, "BATTLE"), (GameMode.Survival, "SURVIVAL"), (GameMode.Bounty, "BOUNTY"), (GameMode.Capture, "CAPTURE"),
        (GameMode.Defender, "DEFENDER"), (GameMode.Nodes, "NODES"), (GameMode.PrimeHunter, "PRIME HUNTER"),
    };
    static int s_lastMode;
    // the editor's VIEW pick: on foot, or in alt form (owner 2026-12-26: "a second alt form view": the bombs, the boost and the
    // Trooper's drone dials show only there). The same scene draws either, so it changes at once
    static bool s_lastAlt = !RecompSettings.PublicBuild && Environment.GetEnvironmentVariable("MPH_DEV_MENUHUD_VIEW") == "alt";
    void PickAlt(bool alt)
    {
        s_lastAlt = alt;
        if (_editor != null) _editor.AltAt = alt;
        if (!_loading) _renderer.HudPreviewView(_layout.KeyOverride ?? "samus", alt);
    }
    int _mode;
    int _width, _height;
    UiDrawList? _loadList;
    MenuFont? _loadFont;
    // the menus behind, blurred (as the menus' arena background blurs its arena: MenuArenaBackdrop) and darkened
    readonly PrimeMapBlur _blur = new(levels: 5, shown: 2); // (the PRIME map's strength: the menus' text unreadable)
    int _blurTex = -1;
    const float Darken = 0.6f;
    // the hunter last shown (the next CUSTOMIZE HUD starts there; this run only)
    static string s_lastKey = "samus";
    readonly string _settingsPath;
    readonly UiTextureCache _textures;
    HudEditor? _editor;
    bool _loading = true;
    int _frames;
    double _begun;

    public string Arena { get; }
    // the editor closed (SAVE or CANCEL), or the view failed: FrontendRenderer drops it
    public bool Done { get; private set; }
    // the editor's TRY IT pressed: TRY CONTROLS' pop-up next, over the editor (FrontendRenderer.StepHudPreview, TakeTry)
    bool _tryRequested;
    public bool TakeTry()
    {
        bool t = _tryRequested;
        _tryRequested = false;
        return t;
    }

    // a TRY IT run (owner 2026-11-30: "when the user presses start to quit that try it mode they come back to the hud editor
    // where they were without lost changes"): where the editor was (its hunter and mode come back by themselves: s_lastKey,
    // s_lastMode), the page it was opened on, and whether a run started from it (FrontendRenderer.Request: then the menus
    // reopen the editor once they're back on that page, StepHudPreview)
    public static HudEditor.Spot? ResumeAt;
    public static int ResumePage = -1;
    public static bool ResumeAfterRun;

    // the caller closes it (a TRY IT run starts): nothing to drop (TRY IT saved)
    public void Abandon() => _editor?.Abandon();
    // its HUD is up (not loading)
    public bool Shown => !_loading && !Done && _renderer.BackdropAlive;

    MenuHudPreview(CampaignRenderer renderer, RecompSettings settings, string settingsPath, UiTextureCache textures, string arena,
        string filesDir, HudLayout layout)
    {
        _renderer = renderer;
        _filesDir = filesDir;
        _layout = layout;
        _settings = settings;
        _settingsPath = settingsPath;
        _textures = textures;
        Arena = arena;
    }

    // GL thread: the room starts building on a worker (MphRead must be free: the caller dropped the arena backdrop)
    public static MenuHudPreview Begin(string filesDir, string settingsPath, RecompSettings settings, UiTextureCache textures,
        string arena, int width, int height)
    {
        string key = DevHunter ?? s_lastKey;
        int mode = DevMode ?? s_lastMode;
        var layout = new HudLayout { KeyOverride = key, HunterKey = key };
        try
        {
            layout.Load(RecompSettings.Load(settingsPath));
            // (dev test MPH_DEV_HUDSTYLE=compact|minimal|mph: every part in that style here too, not saved)
            string? devStyle = RecompSettings.PublicBuild ? null : Environment.GetEnvironmentVariable("MPH_DEV_HUDSTYLE");
            if (devStyle != null) layout.DevStyleAll(devStyle);
        }
        catch (Exception ex)
        {
            Log.Warn("MPHHud", "menu HUD editor: layout: " + ex.Message);
        }
        CampaignRenderer renderer = StartView(filesDir, settingsPath, arena, key, mode, layout, width, height);
        return new MenuHudPreview(renderer, settings, settingsPath, textures, arena, filesDir, layout) { _begun = Now, _width = width, _height = height, _mode = mode };
    }

    // a view of the arena through this hunter's eyes, drawing our working copy (layout)
    static CampaignRenderer StartView(string filesDir, string settingsPath, string arena, string key, int mode, HudLayout layout,
        int width, int height)
    {
        var hunter = (Hunter)HudProfiles.HunterOf(key);
        var renderer = CampaignRenderer.ForHudPreview(filesDir, hunter, Modes[mode].Mode);
        renderer.SettingsPath = settingsPath;
        renderer.UseHudLayout(layout);
        renderer.OnSurfaceCreated();
        renderer.BackdropBegin(arena, width, height);
        s_lastKey = key;
        s_lastMode = mode;
        Log.Info("MPHHud", $"menu HUD editor: {HudProfiles.HunterName(key)} ({hunter}), {Modes[mode].Name}, no map, loading");
        return renderer;
    }

    // the editor's < HUNTER >: the view goes and comes back on that hunter (next frame, on the GL thread)
    void PickHunter(string key) => _pendingKey = key;

    // the editor's < MODE >: the view goes and comes back in that mode (next frame, on the GL thread)
    void PickMode(int mode) => _pendingMode = Math.Clamp(mode, 0, Modes.Length - 1);

    // dev test: MPH_DEV_MENUHUD_MODE=nodes (a Modes name, spaces as _) starts the view in that mode
    static readonly int? DevMode = RecompSettings.PublicBuild ? null : ModeIndex(Environment.GetEnvironmentVariable("MPH_DEV_MENUHUD_MODE"));

    static int? ModeIndex(string? name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        for (int i = 0; i < Modes.Length; i++)
        {
            if (string.Equals(Modes[i].Name.Replace(' ', '_'), name, StringComparison.OrdinalIgnoreCase)) return i;
        }
        return null;
    }

    // dev test: MPH_DEV_MENUHUD_HUNTER=trooper (a HudProfiles key) starts the view on that hunter
    static readonly string? DevHunter = RecompSettings.PublicBuild ? null
        : Array.IndexOf(HudProfiles.HunterKeys, Environment.GetEnvironmentVariable("MPH_DEV_MENUHUD_HUNTER") ?? "") >= 0
            ? Environment.GetEnvironmentVariable("MPH_DEV_MENUHUD_HUNTER") : null;

    static double Now => System.Diagnostics.Stopwatch.GetTimestamp() / (double)System.Diagnostics.Stopwatch.Frequency;

    // GL thread, each menu frame, over the menus FrontendRenderer has just drawn: the menus blurred and darkened, then
    // the HUD (or, while a hunter loads, a LOADING line) and the editor
    public bool Draw(double dt, int width, int height, UiGlDrawer drawer)
    {
        if (Done) return false;
        _width = width;
        _height = height;
        DrawBackground(drawer, width, height);
        if (_pendingKey != null || _pendingMode >= 0)
        {
            string key = _pendingKey ?? _layout.KeyOverride ?? "samus";
            int mode = _pendingMode >= 0 ? _pendingMode : _mode;
            _pendingKey = null;
            _pendingMode = -1;
            if (key != _layout.KeyOverride || mode != _mode)
            {
                _renderer.BackdropDispose();
                _layout.KeyOverride = key;
                _layout.SetHunter(key);
                _layout.Homes.Clear();
                _layout.Order.Clear();
                _mode = mode;
                if (_editor != null) _editor.ModeAt = mode;
                _renderer = StartView(_filesDir, _settingsPath, Arena, key, mode, _layout, width, height);
                _loading = true;
                _begun = Now;
            }
        }
        if (_loading)
        {
            if (!_renderer.BackdropLoaded)
            {
                DrawLoading(drawer, width, height); // (the first open, or a hunter change)
                return true;
            }
            _loading = false;
            if (!_renderer.BackdropFinish(Arena, new Random()))
            {
                Log.Warn("MPHHud", "menu HUD editor: the view failed to load");
                Done = true;
                return false;
            }
            _renderer.HudPreviewView(_layout.KeyOverride ?? "samus", s_lastAlt);
            Log.Info("MPHHud", $"menu HUD editor: view up {(Now - _begun) * 1000:0} ms after the press");
            dt = 1 / 60.0;
        }
        _renderer.BackdropFrame(dt, width, height);
        if (!_renderer.BackdropAlive)
        {
            Done = true;
            return false;
        }
        GLES30.GlViewport(0, 0, width, height);
        _frames++;
        // the editor opens once the HUD has been drawn (its parts' boxes come from the drawn frame: HudLayout.Homes)
        HudLayout layout = _layout;
        if (_editor == null && _frames >= 3 && layout.Homes.Count > 0) OpenEditor(layout);
        if (_editor != null && DevMenuHud == "cancel" && ++_devFrames == 60) _editor.Press(MenuKeys.B);
        // (=next: the next hunter 30 frames after each view is up, round and round: the hunter switch checked)
        // (=modes: the next mode 30 frames after each view is up, round and round: every mode's parts checked)
        if (_editor != null && DevMenuHud == "modes" && ++_devFrames == 30)
        {
            _devFrames = 0;
            Log.Info("MPHHud", $"menu HUD editor dev modes: {_layout.HunterKey} {(s_lastAlt ? "ALT FORM" : "ON FOOT")} {Modes[_mode].Name} parts {string.Join(",", _layout.Order)}"
                + $" live {string.Join(",", _layout.Live)}");
            PickMode((_mode + 1) % Modes.Length);
        }
        if (_editor != null && DevMenuHud == "next" && ++_devFrames == 30)
        {
            _devFrames = 0;
            int i = Array.IndexOf(HudProfiles.HunterKeys, _layout.KeyOverride ?? "samus");
            PickHunter(HudProfiles.HunterKeys[(i + 1) % HudProfiles.HunterKeys.Length]);
        }
        // (=exitflow: a change, EXIT (asks, stays), SAVE (stays), EXIT (leaves): SAVE apart from leaving, checked)
        if (_editor != null && DevMenuHud == "exitflow")
        {
            _devFrames++;
            MenuKeys step = _devFrames switch { 30 => MenuKeys.L2, 60 => MenuKeys.B, 90 => MenuKeys.Start, 120 => MenuKeys.B, _ => MenuKeys.None };
            if (step != MenuKeys.None)
            {
                _editor.Press(step);
                Log.Info("MPHHud", $"menu HUD editor dev exitflow: {step} at {_devFrames}, editor {(_editor != null ? "open" : "closed")}");
            }
        }
        // (=save: SAVE 60 frames in, nothing else changed: the shared styled parts get pinned, 12-08)
        if (_editor != null && DevMenuHud == "save" && ++_devFrames == 60) _editor.Press(MenuKeys.Start);
        // (=stylea: A on the picked part (WEAPON) 30 frames in: its next style, COMPACT, checked by a screenshot)
        if (_editor != null && DevMenuHud == "stylea" && ++_devFrames == 30) _editor.Press(MenuKeys.A);
        _editor?.Draw(drawer, width, height);
        return true;
    }

    void OpenEditor(HudLayout layout)
    {
        _editor = new HudEditor(layout, _textures, _settings, CampaignRenderer.ApplyHudView, () =>
        {
            layout.SaveTo(_settings);
            _settings.Save(_settingsPath);
            Log.Info("MPHHud", "menu HUD editor: saved " + layout.Edits.Count + " HUD edit(s)");
        }, () =>
        {
            _editor = null;
            Done = true;
        });
        _editor.PickHunter = PickHunter;
        _editor.PickMode = PickMode;
        _editor.PickAlt = PickAlt;
        _editor.AltAt = s_lastAlt;
        // TRY IT: FrontendRenderer.StepHudPreview opens TRY CONTROLS' pop-up over this view (the editor stays up)
        HudEditor editor = _editor;
        _editor.Try = () =>
        {
            _tryRequested = true;
            ResumeAt = editor.Snapshot();
        };
        _editor.ModeNames = Array.ConvertAll(Modes, m => m.Name);
        _editor.ModeAt = _mode;
        // back from a TRY IT run: where it was
        bool resumed = ResumeAfterRun && ResumeAt != null;
        if (resumed)
        {
            _editor.Resume(ResumeAt);
            Log.Info("MPHHud", $"menu HUD editor: back from TRY IT, on {ResumeAt.Selected ?? "-"}");
        }
        ResumeAfterRun = false;
        ResumeAt = null;
        string? dev = DevPick;
        if (dev != null && !resumed) _editor.DevPick(dev); // (not again after the run: =try would loop)
    }

    // the screen as the menus left it, blurred, with black laid over (rows bottom up, as MenuArenaBackdrop draws it)
    void DrawBackground(UiGlDrawer drawer, int width, int height)
    {
        GLES30.GlViewport(0, 0, width, height);
        _loadList ??= new UiDrawList(_textures);
        _loadList.Clear();
        if (_blurTex < 0) _blurTex = _textures.GetOrAdd("bg/hud-editor-blur", () => (1, 1, new byte[4])).Id;
        // the menus leave the screen's alpha below 1 where they blend: made opaque first, or the blurred copy drawn back
        // over them is see-through (the sharp menus showed through it)
        GLES30.GlColorMask(false, false, false, true);
        GLES30.GlClearColor(0, 0, 0, 1);
        GLES30.GlClear(GLES30.GlColorBufferBit);
        GLES30.GlColorMask(true, true, true, true);
        int blurred = _blur.Capture(width, height);
        if (blurred != 0)
        {
            drawer.UseGlTexture(_blurTex, blurred);
            _loadList.Quad(_blurTex, 0, 0, width, height, 0, 1, 1, 0, 1, 1, 1, 1);
        }
        _loadList.Quad(-1, 0, 0, width, height, 0, 0, 1, 1, 0, 0, 0, blurred != 0 ? Darken : 0.85f);
        drawer.Draw(_loadList, width, height, false);
    }

    void DrawLoading(UiGlDrawer drawer, int width, int height)
    {
        GLES30.GlViewport(0, 0, width, height);
        _loadList ??= new UiDrawList(_textures);
        _loadFont ??= new MenuFont(_textures);
        _loadList.Clear();
        float u = height / 360f;
        string text = "LOADING " + HudProfiles.HunterName(_layout.KeyOverride ?? "samus") + "'S HUD";
        _loadFont.EmitCanvas(text, width / 2f, height / 2f - 6 * u, 2, 1.2f * u, 1f, 0.816f, 0.251f, 1, _loadList);
        drawer.Draw(_loadList, width, height, false);
    }

    // dev test (SecondHunt.Desktop): MPH_DEV_MENUHUD=1 opens it from the menus (FrontendRenderer), =helmet|visor|reticle
    // also picks that part as MPH_DEV_HUDEDIT does in a match, =cancel closes it again
    internal static readonly string? DevMenuHud = RecompSettings.PublicBuild ? null : Environment.GetEnvironmentVariable("MPH_DEV_MENUHUD");
    static string? DevPick => DevMenuHud is { Length: > 1 } d && d is not ("cancel" or "next" or "exitflow" or "stylea" or "modes" or "save") ? d : null;
    int _devFrames; // (=cancel: B pressed 60 frames after the editor opens, the way back to the menus checked)

    // ---- the menus' input (FrontendSession.InputOverlay): the editor's, once it's up; B leaves while it loads ----
    public void Press(MenuKeys keys)
    {
        if (_editor != null) _editor.Press(keys);
        else if ((keys & MenuKeys.B) != 0) Done = true;
    }

    public void Navigate(int dx, int dy) => _editor?.Navigate(dx, dy);
    public void Touch(float x, float y) => _editor?.Touch(x, y);
    public void Touch(float x, float y, int kind) => _editor?.Touch(x, y, kind);
    public void Pinch(float span, int kind) => _editor?.Pinch(span, kind);
    public void ScrollWheel(float notches) => _editor?.ScrollWheel(notches);
    public void ScrollStick(float y) => _editor?.ScrollStick(y);

    // GL thread: a new GL context (the blur's objects were the old one's)
    public void ResetGl() => _blur.Reset();

    // GL thread: the scene goes (an editor still open drops its changes, as CANCEL)
    public void Dispose()
    {
        if (_editor != null)
        {
            HudEditor editor = _editor;
            _editor = null;
            editor.Abandon();
        }
        _renderer.BackdropDispose();
    }
}
