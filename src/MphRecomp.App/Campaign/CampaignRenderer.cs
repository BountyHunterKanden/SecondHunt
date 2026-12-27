using System;
using System.Collections.Generic;
using Stopwatch = System.Diagnostics.Stopwatch;
using System.Runtime.InteropServices;
using MphRead;
using MphRead.Rendering;
using MphRead.Entities;
using MphRead.Formats;
using MphRecomp.Campaign;
using MphRecomp.Config;
using MphRecomp.Frontend;
using MphRecomp.Render;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// Campaign mode: MphRead's OWN adventure simulation -- rooms, doors and corridors, locks, pickups, enemies, bosses,
// story save -- hosted headless by CampaignHost, and drawn here from MphRead's own per-frame draw list
// (Scene.CollectDrawItems) through the shared scene shaders and layered draw (MphRead/Rendering). The same screen plays
// multiplayer matches (MatchSession.cs). Made by Create (CampaignLaunch.cs) and driven by the host as an IGlScreen:
// Android's CampaignActivity, the Windows host's game window.
internal enum ControlLayout { Prime, Reference }

internal sealed partial class CampaignRenderer : IGlScreen
{
    readonly string _filesDir;
    readonly string _room;
    CampaignHost? _host;
    string? _error;
    public Action<string>? StatusSink;

    public readonly PadState Pad = new();
    readonly ControlLayout _layout;
    volatile bool _paused;
    public void TogglePause() => _paused = !_paused;

    // the recomp's pause menu (PauseOverlay; drawn over the dimmed game), opened by Start. L3 + R3 open the gun-adjust
    // pause above instead; Start closes that one.
    public PauseOverlay? PauseMenu;
    volatile bool _openPauseMenu;
    volatile bool _gunComboUsed; // L3's own action (status text) is skipped when it was part of the combo
    readonly System.Collections.Concurrent.ConcurrentQueue<Action<PauseOverlay>> _pauseInput = new();
    public bool PauseMenuOpen => _openPauseMenu || PauseMenu?.IsOpen == true;
    public void PauseMenuInput(Action<PauseOverlay> action) => _pauseInput.Enqueue(action);

    public void StartPressed()
    {
        if (PhotoOpen)
        {
            _backPressed = true; // Start leaves photo mode, as B (CampaignRenderer.PhotoMode.cs)
        }
        else if (_paused)
        {
            _paused = false; // Start leaves the gun-adjust pause
        }
        else if (PauseMenu?.IsOpen == true)
        {
            PauseMenuInput(p => p.Press(MenuKeys.Start)); // resume, as the menu's own Start does
        }
        else if (PauseMenu != null)
        {
            _openPauseMenu = true;
        }
    }

    // Android's Back (UI thread): one press, acted on at the start of the next frame (GL thread), where the open screen
    // is known: B in the pause menu, leaves the gun-adjust pause, B on the ship's screens, closes the map; otherwise it
    // opens the pause menu like Start. It never exits (owner 2026-10-04).
    volatile bool _backPressed;
    public void BackPressed() => _backPressed = true;

    void BackFrame()
    {
        if (!_backPressed) return;
        _backPressed = false;
        if (PauseMenu?.IsOpen == true) PauseMenu.Press(MenuKeys.B);
        else if (PhotoOpen) ClosePhoto(reopenMenu: true); // back to the pause menu (CampaignRenderer.PhotoMode.cs)
        else if (_paused) _paused = false;
        else if (ShipOpen && _landing == null) _shipBackTap = true; // ShipInput reads it as one B press (CampaignShip.cs)
        else if (MapOpen) CloseMap();
        else if (PauseMenu != null) _openPauseMenu = true;
    }

    public void ToggleGunMenu()
    {
        if (_padBinds.Uses(PadButton.ThumbL)) return; // (L3 given a function: L3 + R3 is just those, thread D 10-24)
        // a dev pause: never in a public build, and never in a LAN / online match, where it froze this player's
        // simulation under the others (owner 10-31: reachable online in the public build)
        _gunComboUsed = true;
        if (MphRecomp.Config.RecompSettings.PublicBuild || _netSession != null) return;
        if (PauseMenuOpen) return;
        _paused = !_paused;
    }
    const float AimSpeed = 12f; // game "mouse" units per frame at full stick

    // the game's own OPTIONS (in-ship menu, saved in RecompSettings): aim sensitivity 1-15 (8 = AimSpeed as before,
    // scaled 0.5 + level/16) and look invert. GameControlType (stylus/dual, left/right) has no gamepad meaning.
    // Gyro aim keeps its own Gyro* settings (CampaignGyro.cs).
    float _aimScale = 1f, _mouseScale = 1f;
    float _aimY = 1f, _mouseY = 1f, _touchStickY = 1f; // Y SPEED: up/down against left/right (owner 2026-10-26)
    int _aimLevel = 8; // the aim sensitivity level 1-15 (the zoom's unpaired level is read against it)
    float _touchSens = MphRecomp.Config.TouchScale.Default; // TOUCH AIM SPEED (thread D 10-24: its own, slower range)
    // look invert per control scheme (owner 2026-10-26): _aimInvertY / X the controller's (the solo orbit and replay
    // free cams read them too), the touch controls' and the mouse's own pairs
    bool _aimInvertY, _aimInvertX, _touchInvertY, _touchInvertX, _mouseInvertY, _mouseInvertX, _aimShipWasOpen;
    bool _primeHud = true;
    bool _campaignRadar = true;
    bool _radarPickups = true;

    volatile bool _stickCurveModern = true;
    public void ReloadAimFromSettings()
    {
        var s = MphRecomp.Config.RecompSettings.Load(SettingsPath);
        LoadRenderScale(s); // RENDER SCALE (CampaignRenderScale.cs)
        _aimScale = 0.5f + Math.Clamp(s.GameSensitivity, 1, 15) / 16f;
        _aimLevel = Math.Clamp(s.GameSensitivity, 1, 15);
        MphRead.Entities.PlayerEntity.HostRagdollShown = s.DeathAnimation == "ragdoll"; // DEATH's RAGDOLL look, live (PlayerRagdoll.cs)
        _primeBeamsOff = s.SuitBeams == "vanilla"; // SUIT BEAM VISUALS, live (CampaignRenderer.PrimeShotFx.cs)
        MphRead.Entities.PlayerEntity.HostVisLog ??= msg => Log.Info("MPHVis", msg); // another player in view not drawn (PlayerVisLog.cs)
        PlayLog.Muted ??= () => ReplayPlaying; // gameplay lines in the log, tagged (PlayLog.cs, docs/LOGS.md)
        PlayLog.Start();
        MphRecomp.Holiday.HolidaySnow.Apply(PerfOff.Holiday ? s.HolidayMode : "off"); // HOLIDAY MODE's snow, live (Core Holiday/HolidaySnow.cs; perfoff holiday = dev, CampaignRenderer.ItemUniforms.cs)
        MphRecomp.Holiday.HolidayBells.Apply(); // its sleigh bells' outdoor check, after the snow's frame (Core Music/HolidayBells.cs)
        MphRecomp.Holiday.HolidaySteps.Apply(); // its snow footsteps on the ground snow (Core Holiday/HolidaySteps.cs)
        try { MphRecomp.Holiday.HolidayGround.CacheRoot = AppPlatform.CacheDir; } catch (Exception) { } // the ground snow's saved copies, and every arena's built ahead in the background (HolidayGround.Prebuild)
        MphRecomp.Holiday.HolidayGround.Prebuild();
        MphRead.Entities.PlayerEntity.HostDeathOrbs = s.DeathVanillaOrbs; // DEATH's VANILLA ORBS, live (PlayerDeathAnim.cs)
        MphRead.Entities.PlayerEntity.HostFittedIce = 0; // the DS hunters wear vanilla's ice shell; stand-in and HD bodies keep their fitted shells (owner 2026-11-09: no fitted ice, no ICE row; PlayerFittedIce.cs)
        MphRead.Entities.PlayerEntity.HostDeathFollow = s.DeathAnimation == "ragdoll"; // RAGDOLL's follow cam, part of it (owner 2026-11-09; PlayerDeathCam.cs)
        _touchSens = MphRecomp.Config.TouchScale.Of(s);
        _stylusAim.PitchScale = MphRecomp.Input.StylusAim.PitchScaleFor(s.TouchPitchPercent); // TOUCH AIM Y SPEED
        (_aimY, _mouseY, _touchStickY) = (MphRecomp.Input.StylusAim.YScale(s.AimPitchPercent),
            MphRecomp.Input.StylusAim.YScale(s.MousePitchPercent), MphRecomp.Input.StylusAim.YScale(s.TouchPitchPercent));
        (_aimInvertY, _aimInvertX) = (s.GameLookInvert, s.GameLookInvertX);
        (_touchInvertY, _touchInvertX) = (s.TouchInvertY, s.TouchInvertX);
        (_mouseInvertY, _mouseInvertX) = (s.MouseInvertY, s.MouseInvertX);
        // a PC mouse has its own sensitivity (OPTIONS > CONTROLS, KEYBOARD & MOUSE) on the Source engine's scale
        _mouseScale = MphRecomp.Config.MouseScale.UnitsPerCount(s.MouseSens);
        MphRecomp.Input.ZoomAim.Load(s); // the zoom's own sensitivity and its eased look (Core Input/ZoomAim.cs)
        bool statusText = s.DeveloperMode && s.StatusText;
        if (statusText != _statusText) _statusMode = statusText ? 0 : 2;
        _statusText = statusText;
        if (!_menuBackdrop) FpsCounter.Settings = s; // (Platform/FpsCounter.cs)
        ApplyCameraSetting(s);
        // SETTINGS > LOOK > DISPLAY (CampaignSmoothFrames.cs); off in a public build (owner 2026-10-18: not in the next release)
        _smoothFrames = s.SmoothFrames && !MphRecomp.Config.RecompSettings.PublicBuild;
        // the charge shake held over the in-between step (PlayerCamera.cs): every build since 0.6.0-beta (owner passed it, Beta 6 walk 3)
        CameraInfo.HostHoldShake = true;
        // SETTINGS > LOOK > VIEW "aim view" (CampaignLookAhead.cs); public builds too
        _aimView = s.AimView ?? "instant";
        // CONTROLS > AIM > MOVE "stick curve" (Core Input/StickCurve.cs): a part tilt of the move stick walks and rolls gentler
        _stickCurveModern = s.StickCurve != MphRecomp.Input.StickCurve.Classic;
        LoadStickShape(s); // CONTROLS > AIM > STICKS and the hold-or-toggle rows (CampaignRenderer.StickShape.cs)
        // the control customizer's buttons (OPTIONS > CONTROLS, the ship's OPTIONS; Config/ControlBinds.cs)
        _padBinds.Load(s);
        if (_gyroButton != s.GyroButton) _gyroToggledOff = false; // (a new GYRO BUTTON mode starts with the gyro on)
        _gyroButton = s.GyroButton ?? "always";
        _chatToggle = s.ChatToggle; // the CHAT button: hold or toggle (MatchChat.cs)
        _primeHud = s.PrimeHud; // SECOND HUNT SETTINGS "hud": the campaign's mini map (MphRead PlayerPrimeHud.cs; SetPlayerHooks)
        _campaignRadar = s.CampaignRadar; // SECOND HUNT SETTINGS "campaign radar"
        // SETTINGS > GAME > CAMPAIGN "alt form hop": read before the first room loads; the pads follow it per room load
        MphRead.SceneSetup.CampaignAltHop = s.CampaignAltHop;
        MphRead.SceneSetup.GuardianWeaponSkins = s.GuardianWeaponSkins && MphRecomp.Config.ReleaseSwitches.GuardiansInMatches; // (row hidden where Guardians are off) "guardian skins": story Guardians' colours by weapon, per room load
        _radarPickups = s.RadarPickups; // SECOND HUNT SETTINGS "radar pickups"
        ApplyHudViewSettings(s);
        _keyboardMouse?.LoadBinds(s);
    }

    // SECOND HUNT SETTINGS > LOOK > HUD / VIEW (thread I 10-23, GitHub #1): all draw only (replays don't compare them)
    // (the HUD editor's helmet + visor parts show their change at once)
    internal static void ApplyHudView(MphRecomp.Config.RecompSettings s) => ApplyHudViewSettings(s);

    static void ApplyHudViewSettings(MphRecomp.Config.RecompSettings s)
    {
        MphRead.Features.HudSway = s.HudSway;
        CameraInfo.HostNoShake = !s.ScreenShake; // "screen shake" off: no camera shake drawn (owner 2026-12-04)
        MphRead.Features.DamageIndicator = s.ShotIndicator != "off";
        MphRead.Features.DamageTrueDirection = s.ShotIndicator is not ("ds" or "off");
        MphRead.Features.DamageDiagonals = false; // DS = vanilla's 4-way pick (the 8-way look was dropped, owner 10-27)
        MphRead.Features.HelmetOpacity = Math.Clamp(s.HelmetOpacity, 0, 100) / 100f;
        // 100% = the DS's half-clear visor glass (MphRead's default 0.5); the scan visor keeps its own (PlayerHud)
        MphRead.Features.VisorOpacity = 0.5f * Math.Clamp(s.VisorOpacity, 0, 100) / 100f;
        MphRead.Entities.PlayerEntity.HostScanVisorOpacity = 0.5f;
        // the health, ammo and beam readouts: their own, or the visor's when locked. Where CUSTOMIZE HUD ships (not a public
        // build), each part's OPACITY in the HUD editor does this, so LOOK's READOUT OPACITY rows are gone and it's full
        // strength (owner 2026-12-01 "readout opacity under look is redundant now isnt it?", as helmet/visor 2026-11-23:
        // "so there's not multiple places"; a left-over 0 had blanked ENERGY, AMMO and the radar in the editor)
        MphRead.Features.HudOpacity = 1; // (every build since 0.6.0-beta, which ships CUSTOMIZE HUD)
        // the view's width in degrees on a 16:9 screen (the slider, 110 = the game's own) as a factor on tan(fov / 2) of the
        // height, which the game keeps fixed: the zoom keeps its magnification
        const float Wide = 16f / 9f;
        float halfH = MathF.Tan(MphRecomp.Framing.ViewFraming.MphFovY * MathF.PI / 360);
        float halfW = MathF.Tan(Math.Clamp(s.HorizontalFov, 60, 150) * MathF.PI / 360);
        MphRead.Scene.HostFovScale = s.HorizontalFov == 110 ? 1 : halfW / Wide / halfH;
    }

    System.Numerics.Vector2 StickAim(PadState pad)
    {
        // the touch controls' stick inverts by their own settings, a controller's by its (PadState reads the further pushed);
        // zoomed: the zoom's sensitivity, the touch stick's own while IMP TOUCH is unpaired (ZoomAim.cs)
        bool touch = pad.RightFromTouch;
        float scale = touch ? MphRecomp.Input.ZoomAim.TouchStickScale(_aimScale, _touchSens, AimZoomed)
            : MphRecomp.Input.ZoomAim.PadScale(_aimScale, AimZoomed);
        bool invertX = touch ? _touchInvertX : _aimInvertX, invertY = touch ? _touchInvertY : _aimInvertY;
        (float rx, float ry) = ShapedAim(pad, touch); // the controller's AIM CURVE (CampaignRenderer.StickShape.cs)
        return new((invertX ? -rx : rx) * AimSpeed * scale, (invertY ? -ry : ry) * AimSpeed * scale * (touch ? _touchStickY : _aimY));
    }

    bool AimZoomed => _host?.Player?.EquipInfo.Zoomed == true;

    readonly PadBindings _padBinds = new();
    readonly WeaponRingInput _weaponRing = new(); // the L2 weapon ring's stick (BuildInput)
    bool _ringScanHold; // the weapon menu button held as the scan visor's scan (it shares scan / zoom's button; BuildInput)
    bool _ringTouch; // the weapon menu held through the touch WEAPON button (its quick press zooms; BuildInput)

    // a PC's keyboard and mouse (the Windows host); see BuildInput
    KeyboardMouseInput? _keyboardMouse;
    public KeyboardMouseInput? KeyboardMouse
    {
        get => _keyboardMouse;
        set
        {
            _keyboardMouse = value;
            value?.LoadBinds(MphRecomp.Config.RecompSettings.Load(SettingsPath));
        }
    }

    // the touch controls' stylus aim (TOUCH AIM: STYLUS; Core Input/StylusAim.cs): TOUCH AIM SPEED (Config/TouchScale.cs),
    // while zoomed the imperialist touch speed (unpaired), else scaled by the controller's zoom level against its aim's
    // while that is unpaired (ZoomAim.StylusSens)
    readonly MphRecomp.Input.StylusAim _stylusAim = new();
    System.Numerics.Vector2 StylusAimDelta(bool down, System.Numerics.Vector2 moved)
    {
        float sens = MphRecomp.Input.ZoomAim.StylusSens(_touchSens, _aimLevel, AimZoomed);
        System.Numerics.Vector2 aim = _stylusAim.Step(down, moved, sens, _touchInvertY);
        return _touchInvertX ? new(-aim.X, aim.Y) : aim;
    }

    // the turn the stylus drag still waiting would give (smooth frames' aim preview, CampaignLookAhead.cs; nothing changes)
    System.Numerics.Vector2 StylusAimPreview(System.Numerics.Vector2 pending)
    {
        float sens = MphRecomp.Input.ZoomAim.StylusSens(_touchSens, _aimLevel, AimZoomed);
        System.Numerics.Vector2 aim = _stylusAim.Preview(pending, sens, _touchInvertY);
        return _touchInvertX ? new(-aim.X, aim.Y) : aim;
    }

    // the mouse's own sensitivity (Config/MouseScale.cs: MphRead units per mouse count) and look invert
    System.Numerics.Vector2 PointerAim(System.Numerics.Vector2 pointer) =>
        new System.Numerics.Vector2(_mouseInvertX ? -pointer.X : pointer.X, (_mouseInvertY ? -pointer.Y : pointer.Y) * _mouseY)
        * MphRecomp.Input.ZoomAim.MouseScaleNow(_mouseScale, AimZoomed);
    const int CullFaceCap = 0x0B44; // GL_CULL_FACE (the binding names the constant and glCullFace alike)

    Hunter _hunter; // a continued save plays as its own hunter (CampaignShip.cs)
    // an app character on _hunter's rig and its skin (the Trooper on Weavel, owner 2026-10-28; CampaignHost.Start gives
    // him his abilities, ConfigureSkins draws him); null = the hunter itself
    string? _character, _characterSkin;

    public void PlayAs(string? character, string? skin)
    {
        _character = character;
        _characterSkin = TrooperSkinFromSettings() ?? DarkSamusSkinFromSettings() ?? SyluxFileSkin(skin);
    }

    // the file's colour (CampaignSaveFile.Colour, the file select's colour box; launch arg colour): the lobby's 0-7.
    // MphRead's palette is colour % 4 (CampaignHost.Start), the 5th-8th's sets and the suits' / characters' tints go on
    // through the one-seat stand-in (MatchSkins.CampaignCharacterSeat, ColourPick) and DrawSuit
    int _colour;
    public void PlayColour(int colour) => _colour = Math.Clamp(colour, 0, MphRecomp.Multiplayer.LookAlikes.Colours - 1);
    int CampaignRecolor => _colour % 4;

    // the Trooper's type is SECOND HUNT SETTINGS' TROOPER TYPE (owner 2026-10-28: a picker like SAMUS SUIT), when that one
    // is imported here; null = not a Trooper file, or the setting isn't imported (the file's own skin stays)
    string? TrooperSkinFromSettings()
    {
        if (_gunSettingsPath == null || _hunter != MphRecomp.Multiplayer.Characters.Trooper.Base
            || !string.Equals(_character, MphRecomp.Multiplayer.Characters.Trooper.Id, StringComparison.OrdinalIgnoreCase)) return null;
        string want = MphRecomp.Config.RecompSettings.Load(_gunSettingsPath).TrooperSkin;
        if (HdRoot is not string hd) return null;
        return MphRecomp.Multiplayer.Characters.Skins(MphRecomp.Multiplayer.Characters.Trooper, hd)
            .FirstOrDefault(s => s.Equals(want, StringComparison.OrdinalIgnoreCase));
    }

    // called on the GL thread when the pause menu resumes (PauseOverlay.Resumed): a changed TROOPER TYPE swaps his body,
    // arm cannon, barrier colour and drone (MatchSkins / MatchDrones load the new ones; MphRead's model until they're in)
    public void ReloadTrooperFromSettings()
    {
        if (_matchSettings != null || TrooperSkinFromSettings() is not string skin
            || skin.Equals(_characterSkin, StringComparison.OrdinalIgnoreCase)) return;
        _characterSkin = skin;
        _seatSkin[0] = MphRecomp.Multiplayer.Characters.Normalize(_hunter, skin);
        _seatShieldRecolor[0] = ShieldRecolor(skin);
        if (_seatDrone[0] != null) _seatDrone[0] = DroneBody.IdFor(skin);
        Log.Info("MPHCampaign", $"skins: seat 0 ({_hunter}) now wears {_seatSkin[0]} (TROOPER TYPE)");
        StartSkinLoads();
    }

    // the adventure (no match) plays Dark Samus (owner 2026-12-27): on Samus's hunter, but never in Samus's own suit, ball or
    // arm cannon (SuitShown, ReloadGunFromSettings, CampaignLaunch)
    bool CampaignDarkSamus => _matchSettings == null && _hunter == MphRecomp.Multiplayer.Characters.DarkSamus.Base
        && string.Equals(_character, MphRecomp.Multiplayer.Characters.DarkSamus.Id, StringComparison.OrdinalIgnoreCase);

    // her look is SECOND HUNT SETTINGS' CAMPAIGN DARK SAMUS TYPE, as the Trooper's; null = not her file
    string? DarkSamusSkinFromSettings() => !CampaignDarkSamus || _gunSettingsPath == null || HdRoot is not string hd ? null
        : MphRecomp.Multiplayer.Characters.CampaignDarkSamusSkin(MphRecomp.Config.RecompSettings.Load(_gunSettingsPath).DarkSamusSkin, hd);

    // called on the GL thread when the pause menu resumes (PauseOverlay.Resumed): a changed CAMPAIGN DARK SAMUS TYPE swaps her
    // body, ball and arm cannon (MatchSkins loads the new ones; Limoki's stand-in until they're in)
    public void ReloadDarkSamusFromSettings()
    {
        if (DarkSamusSkinFromSettings() is not string skin || skin.Equals(_characterSkin, StringComparison.OrdinalIgnoreCase)) return;
        _characterSkin = skin;
        _seatSkin[0] = MphRecomp.Multiplayer.Characters.Normalize(_hunter, skin);
        Log.Info("MPHCampaign", $"skins: seat 0 ({_hunter}) now wears {_seatSkin[0] ?? "the stand-in"} (CAMPAIGN DARK SAMUS TYPE)");
        StartSkinLoads();
    }

    // a Sylux campaign file (a plain hunter file, no character) plays his look from SECOND HUNT SETTINGS' CAMPAIGN SYLUX
    // TYPE (owner 2026-11-08: the same as the Trooper's): "original", or an imported Sylux skin (Beyond's); null = not a
    // Sylux file, or the setting isn't imported here (the file's own look stays)
    string? SyluxSkinFromSettings()
    {
        if (!CampaignSylux || _gunSettingsPath == null || HdRoot is not string hd) return null;
        string want = MphRecomp.Config.RecompSettings.Load(_gunSettingsPath).SyluxSkin;
        return MphRecomp.Multiplayer.Characters.Skins(MphRecomp.Multiplayer.Characters.Sylux, hd)
            .FirstOrDefault(s => s.Equals(want, StringComparison.OrdinalIgnoreCase));
    }

    // the skin a file plays: CAMPAIGN SYLUX TYPE's on a Sylux file (null for his own look), else the file's own
    string? SyluxFileSkin(string? skin) =>
        SyluxSkinFromSettings() is string s ? (MphRecomp.Multiplayer.Characters.IsOriginal(s) ? null : s) : skin;

    // the adventure (no match) plays Sylux himself
    bool CampaignSylux => _matchSettings == null && _hunter == Hunter.Sylux && _character == null;

    // the pause's CAMPAIGN TROOPER/SYLUX/DARK SAMUS TYPE (RecompMenus.CampaignPlays): that character's id when this
    // adventure plays them, null for any other hunter or a match
    public string? PlayingCharacter()
    {
        if (CampaignSylux) return MphRecomp.Multiplayer.Characters.Sylux.Id;
        if (CampaignDarkSamus) return MphRecomp.Multiplayer.Characters.DarkSamus.Id;
        bool trooper = _matchSettings == null && _hunter == MphRecomp.Multiplayer.Characters.Trooper.Base
            && string.Equals(_character, MphRecomp.Multiplayer.Characters.Trooper.Id, StringComparison.OrdinalIgnoreCase);
        return trooper ? MphRecomp.Multiplayer.Characters.Trooper.Id : null;
    }

    // the Sylux's skin (null: his own model) as the seat wears it
    string? CampaignSyluxSkin => MphRecomp.Multiplayer.Characters.Normalize(Hunter.Sylux, _characterSkin);

    // called on the GL thread when the pause menu resumes (PauseOverlay.Resumed): a changed CAMPAIGN SYLUX TYPE swaps his
    // body, Lockjaw and first-person gun (MatchSkins / MatchSkinGun load the new ones; MphRead's model until they're in)
    public void ReloadSyluxFromSettings()
    {
        if (SyluxSkinFromSettings() is not string skin || MphRecomp.Multiplayer.Characters.Normalize(Hunter.Sylux, skin) == CampaignSyluxSkin) return;
        _characterSkin = MphRecomp.Multiplayer.Characters.IsOriginal(skin) ? null : skin;
        _seatSkin[0] = CampaignSyluxSkin;
        _seatShieldRecolor[0] = ShieldRecolor(_characterSkin);
        Log.Info("MPHCampaign", $"skins: seat 0 ({_hunter}) now wears {_seatSkin[0] ?? "his own model"} (CAMPAIGN SYLUX TYPE)");
        StartSkinLoads();
    }
    bool _allWeapons;

    // a test run (--es loadout all): MphRead's own StartWithAllUpgrades values on a fresh story, and saving off
    public void UseTestLoadout()
    {
        _allWeapons = true;
        _saves = null;
    }

    static void GiveAllWeapons(StorySave save)
    {
        save.Health = save.HealthMax = 799;
        save.Ammo[0] = save.AmmoMax[0] = 4000;
        save.Ammo[1] = save.AmmoMax[1] = 950;
        save.Weapons = 0xFF;
    }

    public CampaignRenderer(string filesDir, string room, ControlLayout layout, Hunter hunter, string? gunDir,
        string? gunsRoot = null, string? gunSettingsPath = null)
    {
        _filesDir = filesDir;
        _room = room;
        _layout = layout;
        _hunter = hunter;
        _gunDir = gunDir;
        _gunsRoot = gunsRoot;
        _gunSettingsPath = gunSettingsPath;
        // MphRead now refuses a double release of a pooled effect (the 10-01 Arcterra escape crash); log who did it
        MphRead.Scene.HostEffectPoolWarning = msg => Log.Warn("MPHCampaign", msg);
        // room entry (2026-10-03): the next room's textures are decoded on MphRead's room-load worker, and the forced
        // compacting GC at the end of every transition is skipped (both sat in the frame the room swaps in: 110-190 ms
        // on the Odin); MPHPerf gets the swap-in breakdown and any entity set-up of 5 ms or more
        MphRead.Scene.HostPredecodeTextures = true;
        MphRead.Entities.RoomEntity.HostTransitionGc = false;
        MphRead.Entities.RoomEntity.HostTransitionTrace = msg => Log.Info("MPHPerf", msg);
        MphRead.Scene.HostEntityInitTrace = msg => Log.Info("MPHPerf", "set-up: " + msg);
        MphRead.Scene.HostDrawCullWiden = LookCullWiden; // the aim view's walls at the screen's edges (CampaignLookAhead.cs)
        _suitSeen = gunSettingsPath != null ? MphRecomp.Config.RecompSettings.Load(gunSettingsPath).SamusSuit : null;
        _suitId = hunter == Hunter.Samus && gunDir != null ? System.IO.Path.GetFileName(gunDir) : null;
    }

    // the first-person Prime gun (CampaignGun) replacing MPH's SamusGun; while paused the D-pad switches between the
    // two (left/right) and sizes the Prime one (up/down)
    string? _gunDir;
    // the settings file (RecompSettings): lets the pause menu's RECOMP SETTINGS hot-swap Samus's suit on resume
    // (ReloadGunFromSettings) instead of waiting for a fresh campaign start; _suitSeen = the setting as last applied
    readonly string? _gunsRoot, _gunSettingsPath;
    string? _suitSeen;
    CampaignGun? _gun;
    bool _primeGun = true, _gunActive;
    Vector3 _gunTint;
    static readonly Vector3 BlasterGunTint = new(1, 12 / 31f, 4 / 31f);
    bool _pPrevUp, _pPrevDown, _pPrevLeft, _pPrevRight;

    // called on the GL thread when the pause menu's RECOMP SETTINGS resumes (PauseOverlay.Resumed); a no-op unless
    // Samus is playing and the player actually changed the suit there (a change wins over an explicit --es gun too)
    public void ReloadGunFromSettings()
    {
        if (_gunSettingsPath == null || _gunsRoot == null || _hunter != Hunter.Samus) return;
        if (CampaignDarkSamus) return; // (her own body and cannon, never Samus's suit)
        if (_fhLevel != null) return; // First Hunt levels keep the cart's own gun, body and ball (FirstHuntSession.cs)
        if (_matchSettings != null) return; // matches wear the seats' picked skins (MatchSkins.cs), not this setting
        string suit =MphRecomp.Config.RecompSettings.Load(_gunSettingsPath).SamusSuit;
        if (suit == _suitSeen) return;
        _suitSeen = suit;
        string? dir = suit is "none" or "original" ? null : System.IO.Path.Combine(_gunsRoot, suit);
        _primeGun = true; // show the suit just picked, even if the gun-adjust pause had switched to MPH's gun
        _suitId = dir != null ? suit : null;
        bool gunChanged = dir != _gunDir;
        _gunDir = dir;
        StartGearLoad(gun: gunChanged);
    }

    // a multiplayer match (or its replay) leaves RECOMP SETTINGS' suit off (owner 2026-10-08): the local seat wears its
    // picked character and skin like every other seat (MatchSkins.cs), with MPH's own gun; it used to draw the settings
    // suit over a Samus-rig seat (Dark Samus showed Samus). CampaignLaunch calls this after ConfigureMatch when no
    // explicit --es gun was given.
    public void DropSettingsSuitInMatch()
    {
        if (_matchSettings == null) return;
        _gunDir = null;
        _suitId = null;
    }

    // Samus's HD suit (CampaignSuit.cs): the suit's own body and morph ball from <external files>/hd/, the same folder
    // name as its gun; null for MPH's own Samus, another hunter, or a suit with neither
    CampaignSuit? _suit;
    string? _suitId;
    string? _wornSuit; // the model last loaded for it (WornSuit, MatchSkins.cs: some of the Fusion Suit's colours are their own)
    int _wornColour = -1; // ... in this file colour; -1 = nothing loaded yet

    // The suit's gun and body/ball load on a worker thread, then make their GL objects a few steps per frame (Warm)
    // while the old ones stay on screen, and are swapped in once they draw without a stall -- at the start and when
    // RECOMP SETTINGS changes the suit. Both used to load and build GL inside one frame: a 0.3 s freeze at the first
    // ship exit, 0.25 s at the first suit draw, 2 s on a suit change (2026-10-03 recording).
    sealed class GearLoad
    {
        public bool Gun; // the gun is replaced too (else the current one stays)
        public System.Threading.Tasks.Task<(CampaignGun? Gun, CampaignSuit? Suit)> Task = null!;
        public long Started;
    }
    GearLoad? _gearLoad;
    const double WarmBudgetMs = 2;

    void StartGearLoad(bool gun)
    {
        DropGearLoad();
        string? gunDir = gun ? _gunDir : null, suitId = _wornSuit = WornSuit(_suitId);
        _wornColour = _colour;
        // (the Fusion Suit's palettes and the beta Phazon Suit hold another suit's cannon, as in a match: SeatGunSkin)
        if (gunDir != null)
            gunDir = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(gunDir) ?? "", MphRecomp.Multiplayer.SuitColours.GunOf(System.IO.Path.GetFileName(gunDir)));
        // (a public build: only a gun the import made, as in a match: PickSkinGun)
        if (gunDir != null && !MphRecomp.Import.ImportedContent.Usable(System.IO.Path.GetDirectoryName(gunDir), System.IO.Path.GetFileName(gunDir), anyRecipe: true)) gunDir = null;
        string? hdRoot = _gunsRoot != null ? System.IO.Path.Combine(System.IO.Path.GetDirectoryName(_gunsRoot) ?? "", "hd") : null;
        Model? samus = null;
        if (suitId != null && hdRoot != null)
        {
            // MphRead's model cache is the GL thread's: look Samus up here, not on the worker
            try { samus = CampaignSuit.SamusModel(); }
            catch (Exception ex) { Log.Warn("MPHCampaign", "suit: Samus model: " + ex.Message); }
        }
        var load = new GearLoad { Gun = gun, Started = Stopwatch.GetTimestamp() };
        // a thread of its own: a pool thread can queue behind the game's own work for seconds
        load.Task = System.Threading.Tasks.Task.Factory.StartNew(() =>
        {
            CampaignGun? g = null;
            if (gunDir != null && System.IO.File.Exists(System.IO.Path.Combine(gunDir, "gun.bin")))
            {
                try { g = new CampaignGun(gunDir); }
                catch (Exception ex) { Log.Error("MPHCampaign", "gun load failed: " + ex); }
            }
            CampaignSuit? s = suitId != null && hdRoot != null ? CampaignSuit.TryLoad(hdRoot, suitId, samus) : null;
            return (g, s);
        }, System.Threading.Tasks.TaskCreationOptions.LongRunning);
        _gearLoad = load;
    }

    // campaign start only (OnSurfaceChanged, still behind the room load): wait for the gear's worker and make all its GL
    // objects now, so the first frame already shows the suit's gun; a load past 5 s goes on in UpdateGear as before
    void FinishGearLoad()
    {
        GearLoad? load = _gearLoad;
        if (load == null) return;
        long t0 = Stopwatch.GetTimestamp();
        try
        {
            if (!load.Task.Wait(5000))
            {
                Log.Warn("MPHCampaign", "gear still loading 5 s after the room: it goes in during play");
                return;
            }
            var (gun, suit) = load.Task.Result;
            while (true)
            {
                bool gunReady = gun == null || gun.Warm(100), suitReady = suit == null || suit.Warm(100);
                if (gunReady && suitReady) break;
                if (Stopwatch.GetElapsedTime(t0).TotalMilliseconds > 5000)
                {
                    Log.Warn("MPHCampaign", "gear GL set-up still going 5 s after the room: it goes in during play");
                    return;
                }
                System.Threading.Thread.Sleep(1); // the gun's textures still decoding on their threads
            }
        }
        catch (Exception ex)
        {
            // a failed load or GL step: UpdateGear reports it and drops the load, as during play
            Log.Warn("MPHCampaign", "gear set-up before the first frame failed: " + ex.GetBaseException().Message);
        }
        UpdateGear(); // the swap, with its "suit in place" line
        Log.Info("MPHCampaign", $"gear before the first frame: {Stopwatch.GetElapsedTime(t0).TotalMilliseconds:0} ms after the room");
    }

    // a newer request replaces a load still in flight: free what it made in GL so far
    void DropGearLoad()
    {
        if (_gearLoad?.Task.IsCompletedSuccessfully == true)
        {
            var (g, s) = _gearLoad.Task.Result;
            g?.DeleteGl();
            s?.DeleteGl();
        }
        _gearLoad = null;
    }

    // GL thread, every frame (the ship and pause screens too): a few GL steps for a loaded suit, then the swap; the gun
    // and suit in use make theirs here too after a context loss
    double _perfGearMs;
    void UpdateGear()
    {
        long t0 = Stopwatch.GetTimestamp();
        try
        {
            _gun?.Warm(WarmBudgetMs);
            _suit?.Warm(WarmBudgetMs);
            UpdateSkins(); // MatchSkins.cs
            // the file's colour changed (HUNTER COLOUR, a save read) and its look is another model: load that one
            if (_wornColour >= 0 && _wornColour != _colour)
            {
                _wornColour = _colour;
                if (WornSuit(_suitId) != _wornSuit) StartGearLoad(gun: _gearLoad?.Gun == true);
            }
            GearLoad? load = _gearLoad;
            if (load != null && load.Task.IsCompleted)
            {
                if (load.Task.IsFaulted)
                {
                    Log.Error("MPHCampaign", "suit load failed: " + load.Task.Exception);
                    _gearLoad = null;
                }
                else
                {
                    var (gun, suit) = load.Task.Result;
                    if ((gun == null || gun.Warm(WarmBudgetMs)) && (suit == null || suit.Warm(WarmBudgetMs)))
                    {
                        if (load.Gun && _gun != gun)
                        {
                            _gun?.DeleteGl();
                            _gun = gun;
                        }
                        if (_suit != suit)
                        {
                            _suit?.DeleteGl();
                            _suit = suit;
                        }
                        _gearLoad = null;
                        Log.Info("MPHCampaign", $"suit in place: gun {(load.Gun ? gun?.Name ?? "MPH's" : "kept")}, body/ball "
                            + $"{suit?.Id ?? "MPH's"}, {Stopwatch.GetElapsedTime(load.Started).TotalMilliseconds:0} ms after the request");
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Log.Error("MPHCampaign", "suit GL setup failed: " + ex);
            _gearLoad = null;
        }
        _perfGearMs = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
    }

    bool SuitShown => _suit != null && _host != null && !ShipOpen && _host.Player.Hunter == Hunter.Samus && !CampaignDarkSamus;

    // MphRead's hooks for the main player's body (PlayerDraw.cs), on only while the campaign's own step runs: MphRead
    // leaves the body / ball the suit has to CampaignSuit, and draws the body in first person for the third-person view
    bool MatchRadarOn => MphRead.GameState.RadarPlayers || _radarPickups; // a match's radar (SetPlayerHooks, FirstFrameAhead)

    void SetPlayerHooks(bool on)
    {
        PlayerEntity.HostOwnMainBiped = on && SuitShown && _suit!.HasBody;
        PlayerEntity.HostOwnMainAlt = on && SuitShown && _suit!.HasBall;
        PlayerEntity.HostShowMainBiped = on && _thirdPerson && !ShipOpen && _host?.Player.HostSeated != true; // (the seat: first person)
        PlayerEntity.HostInstantWeaponIcon = on; // the HUD's weapon icon changes with the weapon, no spin (owner 2026-10-08)
        PlayerEntity.HostWeaponRing = on; // the weapon menu as a full ring in the middle (owner queue #9, PlayerWeaponRing.cs)
        PlayerEntity.HostRingPowerCentre = on && _weaponRing.PowerCentre; // POWER BEAM IN RING CENTRE (owner 2026-11-30)
        PlayerEntity.HostRingOmegaPicked = on && _weaponRing.OmegaPicked; // (the Omega Cannon's top sector picked: it lights)
        PlayerEntity.HostWallClingPose = on; // the Trooper on Weavel's DS model folds into a cling pose (PlayerWallCling.cs)
        // the radar (PlayerPrimeHud.cs): a multiplayer match's shows when the SHOW HUNTERS ON RADAR rule is on or the
        // "radar pickups" setting is (owner 2026-10-26: vanilla's touch radar is always up in a match, the rule only adds the
        // hunters; ours hides when both are off), whatever the HUD setting; the campaign's
        // radar = SECOND HUNT SETTINGS "campaign radar", every build (owner 2026-10-26: on by default, vanilla has the radar on
        // the touch screen); its mini map = "hud", map work: not in a public build
        bool campaignMiniMap = _primeHud && !RecompSettings.PublicBuild;
        PlayerEntity.HostPrimeRadar = !MphRead.GameState.SinglePlayer || _campaignRadar;
        PlayerEntity.HostPrimeMiniMap = campaignMiniMap;
        PlayerEntity.HostPrimeRadarPickups = _radarPickups;
        PlayerEntity.HostPrimeHud = on && (MphRead.GameState.SinglePlayer ? _campaignRadar || campaignMiniMap : MatchRadarOn);
        PlayerEntity.HostNoHelmet = on && MainHasNoHelmet(); // Zero Suit: no helmet frame round the screen (ZeroSuitGunTip.cs)
        if (on && !RecompSettings.PublicBuild) MphRecomp.Frontend.HudMiniMap.Install(Paths.FileSystem); // the mini map's 3D room (the pause map's model; none in a public build)
        SetSkinHooks(on); // every seat's multiplayer skin (MatchSkins.cs)
    }

    // across: as DrawSkinSeats (MatchSkins.cs)
    void DrawSuit(Scene scene, SuitPass pass, bool across = false)
    {
        if (!SuitShown || scene != _host!.Scene) return;
        if (pass is SuitPass.Translucent or SuitPass.Additive && AcrossWater(scene, _host.Player) != across) return;
        PlayerEntity p = _host.Player;
        TintCampaignSuit(_suit!); // the file's colour (MatchSkins.cs)
        BodyRoomLight.Set(scene, p.HostLights);
        if (p.IsAltForm)
        {
            if (_suit!.HasBall && p.Flags2.TestFlag(PlayerFlags2.DrawnThirdPerson)) _suit.DrawBall(p, SmoothView(p, scene), scene.PerspectiveMatrix, pass, alpha: p.CurAlpha);
        }
        else if (_suit!.HasBody && PlayerEntity.HostMainBipedAlpha > 0 && !_bodyCut)
        {
            // (frozen: its fitted ice, as a skinned seat's, MatchSkins.cs; an ice probe's odd seat keeps vanilla's shell)
            p.HostOwnIce = !(PlayerEntity.HostIceProbe == 2 && (p.SlotIndex & 1) == 1);
            _suit.Ice = p.HostOwnIce && p.HostIced ? IceOf(p, scene) : null;
            try { _suit.DrawBody(p, SmoothView(p, scene), scene.PerspectiveMatrix, pass, PlayerEntity.HostMainBipedAlpha); }
            finally { _suit.Ice = null; }
        }
        BodyRoomLight.Clear();
        GLES30.GlUseProgram(_program);
        GLES30.GlBindVertexArray(0);
        GLES30.GlActiveTexture(GLES30.GlTexture0);
        GLES30.GlEnable(GLES30.GlBlend);
        GLES30.GlBlendFunc(GLES30.GlSrcAlpha, GLES30.GlOneMinusSrcAlpha);
        GLES30.GlDisable(CullFaceCap);
    }

    // The camera in or right against Samus: the last part of MphRead's swing back into her eye after unmorphing (its
    // camera switch draws the body all the way in), or the Select third-person camera pulled in against a wall. The HD
    // body then fills the screen from the inside, many layers deep, each through GX's TEV shader twice (opaque + depth
    // rebuild): 13 -> 59 ms GPU frames, the 10-03 VDO 2 Slench waves (MPH's own low-poly biped just clips through the
    // near plane there). So it's left out while the camera is within her collision radius + a margin and below the top
    // of her head + a margin, outside cutscenes (their close-ups keep her). Samus: radius 0.5, eye 0.9, top 1.1.
    const float BodyCutRadius = 1.0f, BodyCutAboveTop = 0.5f, BodyCutBelow = 0.6f;
    bool _bodyCut;
    int _bodyCutFrames;
    float _bodyCutNearest;

    void UpdateBodyCut(Scene scene)
    {
        bool cut = false;
        if (SuitShown && _host != null && scene == _host.Scene && !_host.Player.IsAltForm
            && CameraSequence.Current == null)
        {
            PlayerEntity p = _host.Player;
            Vector3 cam = scene.CameraPosition, pos = p.Position;
            float dx = cam.X - pos.X, dz = cam.Z - pos.Z;
            float top = pos.Y + Fixed.ToFloat(p.Values.MaxPickupHeight) + BodyCutAboveTop;
            float flat = MathF.Sqrt(dx * dx + dz * dz);
            cut = flat < BodyCutRadius && cam.Y < top && cam.Y > pos.Y - BodyCutBelow
                && PlayerEntity.HostMainBipedAlpha > 0;
            if (cut)
            {
                _bodyCutNearest = _bodyCutFrames == 0 ? flat : MathF.Min(_bodyCutNearest, flat);
                _bodyCutFrames++;
            }
        }
        if (!cut && _bodyCutFrames > 0)
        {
            Log.Info("MPHGpu", $"HD body left out for {_bodyCutFrames} frames: camera inside it (nearest {_bodyCutNearest:0.00} from her centre line)");
            _bodyCutFrames = 0;
        }
        _bodyCut = cut;
    }

    // THIRD PERSON (RECOMP SETTINGS "camera"): MphRead's camera, HUD and logic stay first person (the aim doesn't: below); the scene is drawn from
    // a point behind, above and right of Samus's eye with the same rotation (Scene.HostCameraOffset: view, billboards,
    // culling), pulled in where the room's collision is closer. Off in the morph ball (MphRead's own third person),
    // in-game cutscenes and the ship. CAMERA SIDE (RecompSettings.ThirdPersonLeft) puts it over the left shoulder instead;
    // TpSide went 0.5 -> 0.75 so the body sits more to the side of the reticle (owner 2026-11-12). The aim is true
    // (PlayerHostAim.cs): shots go where the camera's reticle points, not to the eye's point 60 units out. The campaign,
    // bot matches and LAN (owner 2026-11-13); the sim rebuilds the camera from _tpAimCode, sent with the next step's input
    // (CampaignInput.TrueAim), with the same function (PlayerEntity.HostThirdPersonOffset), so replays and LAN stay exact.
    // RoomEntity's draw walk starts in the camera's own room part (HostCameraNodeRef), so a camera backed through a
    // doorway no longer loses the rooms round it.
    volatile bool _thirdPerson;
    volatile bool _tpLeft;
    float _tpDist;
    ushort _tpAimCode; // the next step's CampaignInput.TrueAim: 0 = vanilla aim (first person, held in, dev cams, online)

    // RECOMP SETTINGS' camera (Select's toggle until 2026-10-03; Select = map now): the campaign's "camera" row, a match's
    // "match camera" row (owner 2026-10-17; bot and LAN matches; online is first person only, SetThirdPerson, owner 2026-10-10
    // N23); a dev solo run: always (SoloArena.cs). CampaignLaunch runs it again once ConfigureMatch has said it's a match.
    public void ReloadCameraFromSettings() => ApplyCameraSetting(MphRecomp.Config.RecompSettings.Load(SettingsPath));

    void ApplyCameraSetting(MphRecomp.Config.RecompSettings s)
    {
        _tpLeft = s.ThirdPersonLeft;
        SetThirdPerson((_matchSettings != null ? s.MatchThirdPerson : s.ThirdPerson) || _solo && !_soloFirstPerson);
    }

    public void SetThirdPerson(bool on)
    {
        if (_netSession is MphRecomp.Multiplayer.Net.NetMatchSession) on = false; // online: first person for every seat, whatever the setting (release 0.2.0 F3); LAN may use third person (owner 2026-10-17)
        if (on == _thirdPerson) return;
        _thirdPerson = on;
        _tpDist = float.MaxValue; // the first step after turning it on puts the view straight out, not from inside the head
        _statusCountdown = 0;
    }

    // after each sim step: the offset the next step's camera uses
    void UpdateThirdPerson()
    {
        Scene scene = _host!.Scene;
        PlayerEntity p = _host.Player;
        PlayerEntity.HostOutsideHead = false; // (a replay's cams set their own: PlaceReplayView)
        _tpAimCode = 0; // (set below: the player's own third person only)
        if (UpdateSideViewCam(scene, p)) return; // dev side view's camera (SideViewArena.cs)
        if (UpdateBotDemoCam(scene)) return; // a dev bot demo's watch camera (BotStuckToggle.cs)
        if (UpdateSoloOrbit(scene, p)) return; // a dev solo run's orbit camera (SoloArena.cs; R3)
        if (UpdateReplayCamera(scene, p)) return; // replay spectator cams: seat switch / free cam (MatchReplay.cs; R4)
        if (UpdateFirstHuntPoseCam(scene, p)) return; // dev fhcam: a fixed view at the cart's camera pose (FirstHuntSession.cs)
        // (the turret's seat: first person, its view along the barrel with the seat's HUD, as Echoes has it)
        // (nor before the first spawn: the set view then, PlayerEntity.HostPreSpawnView)
        if (!_thirdPerson || ShipOpen || p.IsAltForm || CameraSequence.Current != null || p.HostSeated || !p.LoadFlags.TestFlag(LoadFlags.Spawned))
        {
            _tpDist = 0;
            scene.HostCameraOffset = Vector3.Zero;
            return;
        }
        // true aim (PlayerHostAim.cs): the campaign, bot matches, LAN and dev solo runs (owner 2026-11-20); not online (first person anyway),
        // First Hunt, or a replay's playback (its inputs carry the recorded codes). The solo orbit cam returns above, so aims vanilla
        // (nor the fixes-only release: a public build aims vanilla until the owner has checked true aim)
        bool trueAim = !PlayerEntity.HostFirstHunt && !ReplayPlaying && _netSession is not MphRecomp.Multiplayer.Net.NetMatchSession
            && !RecompSettings.PublicBuild;
        // a full room load (a portal, a checkpoint respawn) makes a new main player whose camera is all zeros until it
        // spawns: nothing to offset yet. Inverting that gave NaN, which _tpDist's easing then kept forever (black screen)
        if (!PlayerEntity.HostThirdPersonOffset(scene, p.CameraInfo.UnshakenView, _tpLeft, ref _tpDist, out Vector3 offset)) // (unshaken, as true aim's: the charge shake turns the view, not the camera)
        {
            _tpDist = float.MaxValue; // straight out again once it has a camera
            scene.HostCameraOffset = Vector3.Zero;
            if (trueAim) _tpAimCode = PlayerEntity.HostTrueAimCode(_tpLeft, _tpDist); // (the step snaps it out, as the app does)
            return;
        }
        scene.HostCameraOffset = offset; // (snapped in toward a wall, eased back out)
        PlayerEntity.HostOutsideHead = true; // no helmet frame round a view from behind her (owner 2026-10-27)
        if (trueAim) _tpAimCode = PlayerEntity.HostTrueAimCode(_tpLeft, _tpDist); // the next step eases from this one's distance
    }

    // ---------------------------------------------------------------- GL objects

    int _program;
    int _width, _height;
    readonly Dictionary<string, int> _u = new();
    int U(string name) => _u.TryGetValue(name, out int loc) ? loc : _u[name] = GLES30.GlGetUniformLocation(_program, name);
    // the solid / decal / translucent passes (MphRead.Rendering.LayeredDraw) and this frame's scene for their DrawItem calls
    readonly GlesLayerGl _layerGl = new(-1);
    LayeredDraw<RenderItem>? _layers;
    Scene? _layerScene;

    // LineVao/LineVbo/LineCount: the polygons' outlines, built the first time the mesh is drawn as a wireframe (-1 = not yet)
    sealed class GpuMesh { public int Vao, Vbo, Count, LineVao, LineVbo, LineCount = -1; public long LastUsed; }
    sealed class GpuTexture // Ramp: TEXTURE FILTER keeps it pixel (CampaignRenderer.TextureFilter.cs)
    {
        public int Tex, Version; public long LastUsed; public bool Ramp;
    }
    readonly Dictionary<int, GpuMesh> _meshes = new();
    readonly Dictionary<int, GpuTexture> _textures = new();
    readonly int[] _samplers = new int[9]; // [xRepeat * 3 + yRepeat]
    int _dynVao, _dynVbo;
    // HUD pass (MphRead's HUD, recorded by Scene.RecordHud): its own quad shader and one texture per interned sprite
    int _hudProgram, _hudVao, _hudVbo;
    readonly float[] _hudVerts = new float[16];
    readonly Dictionary<string, int> _hu = new();
    int HU(string name) => _hu.TryGetValue(name, out int loc) ? loc : _hu[name] = GLES30.GlGetUniformLocation(_hudProgram, name);
    readonly Dictionary<int, int> _hudSpriteTex = new();
    // every particle / single-trail quad of the frame, 4 vertices each, uploaded once per frame (UploadQuads)
    float[] _quadVerts = new float[64 * 4 * DsDisplayList.Stride];
    readonly Dictionary<RenderItem, (int First, int Count)> _quadIndex = new(ReferenceEqualityComparer.Instance);
    readonly float[] _mtx = new float[16];
    long _frame;

    // the effect programs a match otherwise builds on their first draw, mid-match (public 0.5.3 Mining Plaza 2026-12-06: the
    // fitted ice compiled in 20.7 ms when a body first froze). Built (or read from their saved binaries, ~0.3 ms each) here
    // at the match's load, so the lazy calls find them in CampaignGlCache. Not for the menus' backdrop (the menus wait).
    void WarmLateFxPrograms()
    {
        long t0 = Stopwatch.GetTimestamp();
        SuitIce.WarmProgram();
        CampaignGlCache.Program(FxVert, FxFrag, "Prime effects (drone)");
        CampaignGlCache.Program(FxVert, HyperGradeFrag, "Hyper Beam grade");
        CampaignGlCache.Program(ParaVert, ParaFrag, "Brawl effects (Paralyzer)");
        SnowGpuGl(); // the falling snow's program and flake buffer (CampaignRenderer.SnowGpu.cs)
        Log.Info("MPHPerf", $"late effect programs warmed at load in {Stopwatch.GetElapsedTime(t0).TotalMilliseconds:0.0} ms");
    }

    public void OnSurfaceCreated()
    {
        // a new context invalidates every GL object
        _meshes.Clear();
        _lineWidthMax = 0;
        _textures.Clear();
        _warmScene = null; // the movie warm-up starts over (#37b)
        _u.Clear();
        _hu.Clear();
        _hudSpriteTex.Clear();
        if (!_menuBackdrop) CampaignGlCache.Reset(); // (the menus' arena backdrop shares the menus' context: FrontendRenderer resets it)
        SuitIce.Reset(); // the fitted ice shells (SuitIce.cs)
        _gun?.ResetGl();
        _suit?.ResetGl();
        ResetSkinsGl(); // MatchSkins.cs
        _cannonWarmed = null; // MatchArmCannon.cs
        if (_gearLoad?.Task.IsCompletedSuccessfully == true)
        {
            var (g, s) = _gearLoad.Task.Result;
            g?.ResetGl();
            s?.ResetGl();
        }
        ResetMovieGl();
        PauseMenu?.OnSurfaceCreated();
        ShipGlReset(); // CampaignShip.cs
        MapGlReset(); // CampaignMap.cs
        ExportGlReset(); // MatchReplay.Export.cs
        ReplayHudGlReset(); // MatchReplay.cs: the playback HUD bar (R4)
        VoiceHudGlReset(); // MatchVoiceHud.cs: the speaking pop-up (voice C4)
        SpeedrunGlReset(); // SpeedrunTimer.cs
        HudReticleGlReset(); // CampaignRenderer.HudReticle.cs
        ViewGlReset(); // CampaignView.cs
        ArenaGlReset(); // CampaignArena.cs
        // (the saved binaries: a match's start and the menus' arena backdrop skip the compile + link, CampaignGlCache)
        _program = CampaignGlCache.Program(SceneShaderSource.EsVertex, SceneShaderSource.EsFragment, "scene") is int sp and not 0
            ? sp : Link(SceneShaderSource.EsVertex, SceneShaderSource.EsFragment);
        _hudProgram = CampaignGlCache.Program(HudVertexShader, HudFragmentShader, "hud") is int hp and not 0
            ? hp : Link(HudVertexShader, HudFragmentShader);
        if (!_menuBackdrop) WarmLateFxPrograms();
        {
            var hid = new int[1];
            GLES30.GlGenVertexArrays(1, hid, 0); _hudVao = hid[0];
            GLES30.GlGenBuffers(1, hid, 0); _hudVbo = hid[0];
            GLES30.GlBindVertexArray(_hudVao);
            GLES30.GlBindBuffer(GLES30.GlArrayBuffer, _hudVbo);
            GLES30.GlBufferData(GLES30.GlArrayBuffer, _hudVerts.Length * 4, null, GLES30.GlDynamicDraw);
            GLES30.GlVertexAttribPointer(0, 2, GLES30.GlFloat, false, 16, 0);
            GLES30.GlVertexAttribPointer(1, 2, GLES30.GlFloat, false, 16, 8);
            GLES30.GlEnableVertexAttribArray(0);
            GLES30.GlEnableVertexAttribArray(1);
            GLES30.GlBindVertexArray(0);
            GLES30.GlUseProgram(_hudProgram);
            GLES30.GlUniform1i(HU("tex"), 0);
            GLES30.GlUniform1i(HU("mask"), 1);
        }
        GLES30.GlGenSamplers(9, _samplers, 0);
        for (int x = 0; x < 3; x++)
        {
            for (int y = 0; y < 3; y++)
            {
                int s = _samplers[x * 3 + y];
                GLES30.GlSamplerParameteri(s, GLES30.GlTextureMinFilter, GLES30.GlNearest);
                GLES30.GlSamplerParameteri(s, GLES30.GlTextureMagFilter, GLES30.GlNearest);
                GLES30.GlSamplerParameteri(s, GLES30.GlTextureWrapS, Wrap(x));
                GLES30.GlSamplerParameteri(s, GLES30.GlTextureWrapT, Wrap(y));
            }
        }
        var ids = new int[1];
        GLES30.GlGenVertexArrays(1, ids, 0); _dynVao = ids[0];
        GLES30.GlGenBuffers(1, ids, 0); _dynVbo = ids[0];
        GLES30.GlBindVertexArray(_dynVao);
        GLES30.GlBindBuffer(GLES30.GlArrayBuffer, _dynVbo);
        GLES30.GlBufferData(GLES30.GlArrayBuffer, _quadVerts.Length * 4, null, GLES30.GlDynamicDraw);
        SetAttribs();
        GLES30.GlBindVertexArray(0);
        GpuTimerInit();
        GLES30.GlUseProgram(_program);
        GLES30.GlUniform1i(U("u_texture"), 0);
        GLES30.GlUniform1i(U("u_vertexColors"), 1);
        var toon = new float[32 * 3];
        for (int i = 0; i < Metadata.ToonTable.Count && i < 32; i++)
        {
            toon[i * 3] = Metadata.ToonTable[i].X;
            toon[i * 3 + 1] = Metadata.ToonTable[i].Y;
            toon[i * 3 + 2] = Metadata.ToonTable[i].Z;
        }
        GLES30.GlUniform3fv(U("u_toonRamp"), 32, toon, 0);
    }

    static int Wrap(int mode) => mode switch
    {
        (int)RepeatMode.Repeat => GLES30.GlRepeat,
        (int)RepeatMode.Mirror => GLES30.GlMirroredRepeat,
        _ => GLES30.GlClampToEdge
    };

    static void SetAttribs()
    {
        const int stride = DsDisplayList.Stride * 4;
        GLES30.GlVertexAttribPointer(0, 3, GLES30.GlFloat, false, stride, 0);
        GLES30.GlVertexAttribPointer(1, 3, GLES30.GlFloat, false, stride, 3 * 4);
        GLES30.GlVertexAttribPointer(2, 4, GLES30.GlFloat, false, stride, 6 * 4);
        GLES30.GlVertexAttribPointer(3, 2, GLES30.GlFloat, false, stride, 10 * 4);
        GLES30.GlVertexAttribPointer(4, 1, GLES30.GlFloat, false, stride, 12 * 4);
        for (int i = 0; i < 5; i++)
        {
            GLES30.GlEnableVertexAttribArray(i);
        }
    }

    public void OnSurfaceChanged(int width, int height)
    {
        _width = width;
        _height = height;
        GLES30.GlViewport(0, 0, width, height);
        if (_prebuilt)
        {
            FinishPrebuilt(width, height); // a match built during START's lead-in (CampaignRenderer.Prebuild.cs)
        }
        else if (_host == null && _error == null && !ShipOpen)
        {
            try
            {
                var sw = Stopwatch.StartNew();
                System.IO.Directory.SetCurrentDirectory(_filesDir);
                Paths.UpdatePaths();
                Paths.ChooseMphPath();
                InitAudio(); // CampaignAudio.cs -- Music.Host must be set before the very first room's own music
                // the gun and suit load on a worker while the room loads below, and make their GL objects before the
                // first frame (FinishGearLoad): started after the room, they took 1.6 s with MPH's own arm cannon on
                // screen meanwhile (2026-10-03 VDO 2 Slench run)
                PickSkinGunAtStart(); // a Sylux file's Shock Coil (MatchSkinGun.cs)
                StartGearLoad(gun: true);
                StartSkinLoads(); // the match seats' skins, the same way (MatchSkins.cs)
                if (!TryStartFirstHunt(width, height) && !TryStartMatch(width, height) && !TryStartAtShip())
                {
                    _host = CampaignHost.Start(_room, setupSave: _allWeapons ? GiveAllWeapons : null, hunter: _hunter,
                        collectDrawItems: true, viewWidth: width, viewHeight: height, character: _character, recolor: CampaignRecolor);
                    StartDevEscape();
                }
                Log.Info("MPHCampaign", $"started {_room} in {sw.ElapsedMilliseconds} ms ({width}x{height})"
                    + (_host?.Match != null ? $": {CampaignHost.MatchLoadTimes}" : ""));
                long finishStart = sw.ElapsedMilliseconds;
                // (the star map shows no suit, gun or skin: they go in over its frames, UpdateGear, and LAND waits for any
                // still loading, LandShip; waiting here kept the map off the screen 0.2 s longer, Odin 2026-12-24)
                if (_shipPage != ShipPage.PlanetSelect)
                {
                    FinishGearLoad();
                    FinishSkinLoads();
                }
                FinishArenaHdNow(); // an Echoes arena opens finished, no stand-in first (CampaignArena.cs)
                Log.Info("MPHCampaign", $"gear, skins and arena finished in {sw.ElapsedMilliseconds - finishStart} ms");
            }
            catch (Exception ex)
            {
                _error = $"start failed: {ex.GetType().Name}: {ex.Message}";
                Log.Error("MPHCampaign", ex.ToString());
                StatusSink?.Invoke(_error);
            }
        }
        else if (_host != null)
        {
            _host.Scene.Size = new Vector2i(width, height);
        }
    }

    // ---------------------------------------------------------------- frame

    double _accum;
    readonly Stopwatch _clock = Stopwatch.StartNew();
    readonly Stopwatch _simWatch = new(), _drawWatch = new(); // OnDrawFrame's own, restarted every frame
    double _lastTime;
    double _simMs, _drawMs;
    int _statusCountdown;
    static float _fps => FpsCounter.Fps; // the app's one count (Platform/FpsCounter.cs)

    MphRecomp.Diagnostics.CrashCrumb.Scope _firstFrames; // (12-10) frames 1-3 as a crash breadcrumb

    public void OnDrawFrame()
    {
        _frame++;
        // the game screen's first frames (a new room's first draws make its textures, buffers and programs) say so in the
        // crash breadcrumbs (Core Diagnostics/CrashCrumb), for a driver crash's report at the next start
        if (_frame == 1) _firstFrames = MphRecomp.Diagnostics.CrashCrumb.Step($"the game screen's first frames ({_host?.Scene.Room?.Meta.Name ?? "?"})");
        else if (_frame == 4) _firstFrames.Dispose();
        if (LeaveFrame()) return; // QUIT's YES pressed: handing over to the menus (CampaignRenderer.LeaveForMenus.cs)
        PerfHold(); // dev perfoff hold<ms> only, untimed (CampaignRenderer.SkipDraw.cs)
        CpuMark(0); // dev cpusplit (CampaignRenderer.CpuSplit.cs)
        // the in-ship menu's OPTIONS may have changed the aim settings: reload them when it closes
        if (_aimShipWasOpen && !ShipOpen) ReloadAimFromSettings();
        _aimShipWasOpen = ShipOpen;
        double now = _clock.Elapsed.TotalSeconds;
        double frameInterval = now - _lastTime;
        double dt = _pacing.Advance(frameInterval); // the clock locked to the refresh (FramePacing.cs)
        _lastTime = now;
        _perfSimMs = 0; _perfSteps = 0;
        _perfMeshN = 0; _perfMeshMs = 0; _perfTexN = 0; _perfTexMs = 0;
        BackFrame();
        // mods: mod_data.json flush, PC hot reload, errors on screen (ModToasts.cs); not while a room loads on a worker under
        // its landing film, whose events run the mods there
        if (_landing == null && _cockpitPreload == null) PollMods();
        if (_openPauseMenu && _landing == null) // (a landing's film, its room still loading: the menu opens once it's in)
        {
            _openPauseMenu = false;
            if (_host != null && !ShipOpen)
            {
                DumpInputTrace();
                if (!TryLeave()) PauseMenu?.Open(); // TRY CONTROLS: Start leaves at once (SoloArena.cs)
            }
        }
        bool menuOpen = PauseMenu?.IsOpen == true;
        if (menuOpen)
        {
            while (_pauseInput.TryDequeue(out var action))
            {
                action(PauseMenu!);
            }
            menuOpen = PauseMenu!.IsOpen;
        }
        else
        {
            while (_pauseInput.TryDequeue(out _)) { }
        }
        ReassertSfxHost(); // CampaignAudio.cs
        ExportFrame(); // a video export's saved file (MatchReplay.Export.cs)
        UpdateAudioPause(_paused || menuOpen || ReplayHeld || PhotoOpen); // a replay paused by the viewer (MatchReplay.cs)
        MapFrame(); // Select's pause map opens / closes (CampaignMap.cs)
        MenuShotPickFrame(); // the menu shot picker opens photo mode by itself (CampaignRenderer.MenuShotPick.cs)
        CpuMark(1);
        if (ShipOpen)
        {
            _accum = 0;
            ShipInput();
        }
        else if (MapOpen)
        {
            _accum = 0; // the game waits under the map, as vanilla's pause screen
            MapInput();
        }
        else if (PhotoOpen)
        {
            _accum = 0; // the game waits under photo mode's free camera (CampaignRenderer.PhotoMode.cs)
            PhotoInput((float)dt);
        }
        else if (_paused)
        {
            _accum = 0;
            PausedInput();
        }
        else if (menuOpen && !NetKeepsRunning) // a LAN match runs on under the menu (MatchSession.cs)
        {
            _accum = 0; // the game waits under the pause menu
        }
        else if (_host != null && _error == null)
        {
            // MphRead's simulation runs at 60 steps per second (its frame counters assume it); a replay's pause / speed
            // scales the clock (MatchReplay.cs: 1 otherwise)
            double rate = ReplayRate(); // first: a replay seek resets _accum (MatchReplay.cs)
            _accum = ExportAccum(_accum, rate, dt); // real time, or a replay's video export's fixed clock (MatchReplay.Export.cs)
            int steps = 0;
            Stopwatch sim = _simWatch;
            sim.Restart();
            long simAlloc = GC.GetAllocatedBytesForCurrentThread();
            SkipDrawPlan(); // the frame's earlier steps build no draw list (CampaignRenderer.SkipDraw.cs)
            while (_accum >= 1 / 60.0 && steps < ReplayStepCap && !_host.Ended && !MovieHoldsSim)
            {
                _accum -= 1 / 60.0;
                steps++;
                CpuMark(1);
                try
                {
                    SetPlayerHooks(true);
                    SkipDrawBefore(steps);
                    try
                    {
                        DevStartAtStep(); // dev startat (CampaignDevStartAt.cs)
                        CampaignInput input = BuildInput();
                        DevWalkInput(ref input); // dev doorwalk (CampaignRenderer.RoomWarm.cs)
                        input.TrueAim = _tpAimCode; // the third-person camera's true aim (PlayerHostAim.cs; UpdateThirdPerson)
                        NetStep(input); // _host.Step (which also ticks Sfx.Update), plus a LAN match's networking (MatchSession.cs)
                        SpeedrunStep(); // the speedrun timer's in-game time, one 60 Hz step (SpeedrunTimer.cs; display only)
                        SoloFlyStep(); // a dev solo run's fly mode puts the player back where it flies (SoloFly.cs)
                    }
                    finally
                    {
                        SkipDrawAfter();
                        SetPlayerHooks(false);
                    }
                    // a replay whose restart was refused (an old recording that no longer plays exactly: MatchReplay.RestartReplay ->
                    // StartMatchReplayed) has no match any more; _error holds its REPLAY REFUSED text, shown as a refused start is
                    // (public 0.6.1 / 0.6.2 crashed here, Odin 2026-12-08)
                    if (_host == null) break;
                    CpuMark(CpuSegSimLooks);
                    bool seen = !ReplayStepUnseen; // a replay seek's steps nobody sees skip the looks (MatchReplay.cs)
                    if (seen) _gun?.Viewmodel.Update(_host.Player, 1 / 60f);
                    if (seen) _gun?.Effects?.Update(_host.Player);
                    if (seen) SmoothRecordStep(); // smooth frames: this step's camera and entities (CampaignSmoothFrames.cs)
                    StepBossSkip(); // CampaignBossSkip.cs: dev "Escape tests" start, a no-op otherwise
                    if (!_host.Ended && seen)
                    {
                        _suit?.Tick(_host.Player);
                        TickSkins();
                        TickTurretSfx(); // Shooting Gallery's turret in Echoes' sounds (CampaignRenderer.TurretSfx.cs)
                        UpdateThirdPerson();
                    }
                }
                catch (Exception ex)
                {
                    _error = $"sim error: {ex.GetType().Name}: {ex.Message}";
                    Log.Error("MPHCampaign", ex.ToString());
                    break;
                }
            }
            if (_host == null)
            {
                _error ??= "REPLAY REFUSED: it no longer plays exactly as recorded"; // (the refused restart above)
            }
            else
            {
                ExportAfterSteps(); // MatchReplay.Export.cs
                SkipDrawRefresh(); // (only when the loop stopped on a skipped step: CampaignRenderer.SkipDraw.cs)
                if (_host.Ended) StopPillarFx(); // TickSkins stops at the match's end, so the gate's loops stop here
                if (steps == 0 && ReplayFreeCam && !_host.Ended && _error == null)
                {
                    // a replay's free cam flies every picture (MatchReplay.cs), not only on the steps: between steps and paused
                    // its view and draw list are worked out again with nothing stepped (owner 2026-10-27: free cam felt bumpy)
                    SetPlayerHooks(true);
                    try
                    {
                        _host.Scene.HostRefreshView();
                    }
                    finally
                    {
                        SetPlayerHooks(false);
                    }
                }
                _paceSimAlloc += GC.GetAllocatedBytesForCurrentThread() - simAlloc;
                _paceFrameSim = sim.Elapsed.TotalMilliseconds;
                if (steps > 0)
                {
                    _simMs = sim.Elapsed.TotalMilliseconds / steps;
                    _perfSimMs = sim.Elapsed.TotalMilliseconds;
                    _perfSteps = steps;
                }
                // a shot door loads the next room on a worker thread; if that throws, the door never opens -- say why
                if (MphRead.Entities.RoomEntity.TransitionFailure is Exception roomLoad)
                {
                    MphRead.Entities.RoomEntity.TransitionFailure = null;
                    _error = $"room load failed: {roomLoad.GetType().Name}: {roomLoad.Message}";
                    Log.Error("MPHCampaign", "room load failed: " + roomLoad);
                }
                MatchEndAhead(); // a match's last fade to black: the menus' next arena read ahead (CampaignRenderer.LeaveForMenus.cs)
                if (_host.Ended && _error == null)
                {
                    StopTurretSfx(); // its loops (CampaignRenderer.TurretSfx.cs)
                    if (!TryEndMatch()) // a match holds its results (MatchSession.cs)
                        OnHostEnded(); // boarded the ship, an ending, or quit at game over
                }
            }
        }
        if (LeaveFrame()) return; // a match just ended and its game is gone: black until the menus (LeaveAtMatchEnd)
        CpuMark(2);
        TalkWithoutSteps();
        UpdateGear(); // the suit / gun GL objects, a few per frame, and a suit change's swap
        MovieUpdate(_paused || menuOpen || PhotoOpen ? 0 : dt); // in-game cutscenes (CampaignMovie.cs)
        SpeedrunFrame(frameInterval, dt, menuOpen); // the speedrun timer's real time + ship/movie time (SpeedrunTimer.cs)
        Stopwatch draw = _drawWatch;
        draw.Restart();
        long drawAlloc = GC.GetAllocatedBytesForCurrentThread();
        GpuTimerBegin();
        ExportBeginPicture(); // a video export draws at the video's size into its own target (MatchReplay.Export.cs)
        Scene? smoothScene = ViewScene;
        SmoothBegin(smoothScene); // a picture between steps: the carried view (CampaignSmoothFrames.cs)
        try
        {
            Render();
        }
        finally
        {
            SmoothEnd(smoothScene);
        }
        ExportEndPicture(); // ... read back there, shown letterboxed (MatchReplay.Export.cs)
        PhotoCapture(); // a screenshot of the picture so far, no overlays or menus (CampaignRenderer.PhotoMode.cs)
        LeaveCapture(); // QUIT's YES pressed: this picture stays up while the game hands over (CampaignRenderer.LeaveForMenus.cs)
        CpuMark(CpuSegOverlays);
        // the in-ship menu / take-off movie (CampaignShip.cs); the control customizer opened from its OPTIONS shows over
        // it, the ship darkened a lot under it (owner 2026-10-05: it stays in the ship; drawn plain it was too busy)
        if (ShipOpen)
        {
            ShipDraw();
            if (PauseMenu?.IsOpen == true) DrawShipDim();
        }
        if (MapOpen) MapDraw(); // Select's pause map (CampaignMap.cs)
        if (PhotoOpen) { } // photo mode's own help instead (PhotoHudDraw below)
        else if (ExportShowing) ExportHudDraw(_width, _height); // a video export's progress (MatchReplay.Export.cs)
        else if (ReplayPlaying) ReplayHudDraw(_width, _height); // the playback bar (MatchReplay.cs; R4)
        else VoiceHudDraw(_width, _height); // who is speaking, online (MatchVoiceHud.cs; voice C4)
        if (!PhotoOpen) SpeedrunDraw(_width, _height); // the speedrun timer, a HUD editor element (SpeedrunTimer.cs)
        PhotoHudDraw(_width, _height); // photo mode's help, a screenshot's saved note (CampaignRenderer.PhotoMode.cs)
        if (PauseMenu?.IsOpen == true)
        {
            StepColourPictures(); // HUNTER COLOUR's pictures (CampaignRenderer.ColourPictures.cs)
            PauseMenu.Draw(_width, _height);
        }
        // new rooms' meshes/textures up ahead of their first draw, after this frame's (CampaignRenderer.RoomWarm.cs)
        if (!MovieShowing && ViewScene is Scene warmScene) RoomWarmGl(warmScene);
        GcPointFrame(PauseMenu?.IsOpen == true); // the nursery emptied where nobody sees it (CampaignRenderer.GcPoints.cs)
        // a match on screen, paused or in photo mode too: the ground snow's background build waits (HolidayGround.Prebuild).
        // TickHolidaySnow only says so on sim steps, so 3 s into the pause it began a map maker map's sky maps (~1.4 s and
        // ~400 MB of garbage a layer) and finished after the pause closed: a nursery GC every ~25 frames, 26-38 ms each
        // (Odin 2026-12-20 18:50:09 and 18:50:37, spirit1dm1)
        if (_host != null && !_host.IsMenuBackdrop && !_host.Ended) MphRecomp.Holiday.HolidayGround.MatchPlaying();
        GpuTimerEnd();
        _drawMs = draw.Elapsed.TotalMilliseconds;
        _paceDrawAlloc += GC.GetAllocatedBytesForCurrentThread() - drawAlloc;
        CpuMark(CpuSegTail);
        if (PauseMenu?.IsOpen == true) FpsCounter.Settings = PauseMenu.Settings; // (its rows show as they're changed)
        if (--_statusCountdown <= 0)
        {
            _statusCountdown = Math.Clamp((int)(_fps / 2), 1, 30); // half a second, also at a low frame rate
            StatusSink?.Invoke(WithReplayNotice(WithModToast(Status())));
        }
        int room = _host?.RoomId ?? -1;
        if (room != _evictRoom)
        {
            _evictRoom = room;
            _roomEnteredFrame = _frame;
        }
        if (_frame % 600 == 0)
        {
            Evict();
        }
        TracePerf(now, frameInterval);
        CpuFrameEnd();
    }

    // Slow-frame log (owner's Guardian-spawn drops, 2026-10-02): any frame that took over 16 ms of GL-thread work, or
    // came a refresh late, with where the time went -- sim steps vs drawing, the lazy mesh/texture
    // uploads (first draw of a model this room), models the sim registered (a spawn of a model not seen yet) and .NET
    // gen0 GCs. `adb logcat -s MPHPerf`. The interval line belongs to the PREVIOUS frame's work ("prev work").
    double _perfSimMs, _perfMeshMs, _perfTexMs, _perfPrevWork, _perfTypical = 8.3;
    int _perfSteps, _perfMeshN, _perfTexN, _perfMeshes, _perfTextures, _perfGc0, _perfSecond, _perfLines;

    void TracePerf(double frameStart, double frameInterval)
    {
        double work = (_clock.Elapsed.TotalSeconds - frameStart) * 1000;
        Scene? scene = _host?.Scene;
        int meshes = scene?.HostMeshes.Count ?? 0, textures = scene?.HostTextures.Count ?? 0;
        int gc0 = GC.CollectionCount(0);
        double interval = frameInterval * 1000;
        // (11-04, owner: "see all dips": every frame that missed a refresh, not only > 20 ms -- over 1.4x the usual
        // interval, so 12 ms at 120 Hz and 23 ms at 60 Hz)
        bool slow = interval > Math.Max(12, _perfTypical * 1.4);
        if (_frame > 2)
        {
            _perfTypical += (Math.Min(interval, 33) - _perfTypical) * 0.01; // (a 60 Hz screen settles at 16.7 in ~5 s)
        }
        // (frames 1-2, the match's very first pictures, always: their uploads are the first-frame cost, 12-20)
        if ((_frame <= 2 || work > 16 || slow) && !ShipOpen && !_paused && PauseMenu?.IsOpen != true)
        {
            int second = (int)frameStart;
            if (second != _perfSecond)
            {
                _perfSecond = second;
                _perfLines = 0;
            }
            if (++_perfLines <= 20)
            {
                Log.Info("MPHPerf", $"frame {_frame} room {_host?.RoomId}: interval {interval:0} ms (prev work {_perfPrevWork:0}), " +
                    $"work {work:0} ms = sim {_perfSimMs:0} ({_perfSteps} steps) + draw {_drawMs:0} + suit setup {_perfGearMs:0}; quads {_perfQuads}; uploads {_perfMeshN} meshes " +
                    $"{_perfMeshMs:0} ms, {_perfTexN} textures {_perfTexMs:0} ms; new models: meshes +{meshes - _perfMeshes}, " +
                    $"textures +{textures - _perfTextures}; gc0 +{gc0 - _perfGc0}");
            }
        }
        TracePace(frameStart, interval, work);
        _perfPrevWork = work;
        _perfMeshes = meshes;
        _perfTextures = textures;
        _perfGc0 = gc0;
    }

    // Frame pacing, one MPHPerf "pace" line a second (owner 10-03: drops all through the Slench fight, mostly while it
    // rolls, hovers or fires from the ceiling; MPHPerf's slow-frame lines only catch > 20 ms). Per second: frames, how
    // many missed a 120 Hz refresh (interval > 9 ms) or two (> 17) or took > 25 ms; the GL thread's work (sim, draw) and
    // the GPU's (whole-frame timer); .NET GCs (gen0, gen1+) and ART GCs (count, ms: the Mono GC bridge runs one on the
    // thread that collected); managed bytes the sim and the drawing allocated on the GL thread; Slench's states that
    // second (a bitmask read through a cached field, so the trace itself allocates next to nothing).
    int _paceSecond = -1, _paceFrames, _paceMiss9, _paceMiss17, _paceMiss25, _paceGc0, _paceGc1, _paceQuadsMax,
        _paceItemsMax, _paceGpuN, _paceStates;
    double _paceFrameSim, _paceIntervalMax, _paceWorkSum, _paceWorkMax, _paceSimSum, _paceDrawSum, _paceGpuSum, _paceGpuMax;
    long _paceSimAlloc, _paceDrawAlloc, _paceArtCount = -1, _paceArtMs;
    EntityBase? _paceBoss;
    System.Reflection.FieldInfo? _paceBossField;

    void TracePace(double frameStart, double interval, double work)
    {
        bool counted = _frame > 2 && !ShipOpen && !_paused && PauseMenu?.IsOpen != true && !MovieShowing;
        if (counted)
        {
            _paceFrames++;
            FrameStats.Add(interval, frameStart); // (MPHFrameStats: perf runs' p99 / worst)
            if (interval > 9) _paceMiss9++;
            if (interval > 17) _paceMiss17++;
            if (interval > 25) _paceMiss25++;
            _paceIntervalMax = Math.Max(_paceIntervalMax, interval);
            _paceWorkSum += work;
            _paceWorkMax = Math.Max(_paceWorkMax, work);
            _paceSimSum += _paceFrameSim;
            _paceDrawSum += _drawMs;
            _paceQuadsMax = Math.Max(_paceQuadsMax, _perfQuads);
            _paceItemsMax = Math.Max(_paceItemsMax, _perfItems);
            if (_paceBoss != null && _paceBossField?.GetValue(_paceBoss) is byte state && state < 32)
            {
                _paceStates |= 1 << state;
            }
        }
        _paceFrameSim = 0;
        int second = (int)frameStart;
        if (second == _paceSecond)
        {
            return;
        }
        int gc0 = GC.CollectionCount(0), gc1 = GC.CollectionCount(1);
        long artCount = ArtStat("art.gc.gc-count"), artMs = ArtStat("art.gc.gc-time");
        if (_paceSecond >= 0 && _paceFrames > 0)
        {
            int n = _paceFrames;
            string states = "";
            if (_paceBoss is MphRead.Entities.Enemies.Enemy41Entity)
            {
                for (int i = 0; i < 32; i++)
                {
                    if ((_paceStates & (1 << i)) != 0)
                    {
                        states += (states.Length > 0 ? "/" : "") + (MphRead.Entities.Enemies.SlenchState)i;
                    }
                }
                states = "; Slench " + (states.Length > 0 ? states : "-");
            }
            else if (_paceBoss != null)
            {
                states = $"; Cretaphid states 0x{_paceStates:X}";
            }
            Log.Info("MPHPerf", $"pace room {_host?.RoomId ?? -1}: {n} frames, missed 120 Hz {_paceMiss9} (>17 ms {_paceMiss17}, "
                + $">25 ms {_paceMiss25}), max {_paceIntervalMax:0} ms; GL work avg {_paceWorkSum / n:0.0} max {_paceWorkMax:0.0} "
                + $"(sim {_paceSimSum / n:0.0} + draw {_paceDrawSum / n:0.0}); GPU avg "
                + (_paceGpuN > 0 ? $"{_paceGpuSum / _paceGpuN:0.0} max {_paceGpuMax:0.0}" : "-")
                + $"; GC .NET {gc0 - _paceGc0} (gen1+ {gc1 - _paceGc1}), ART {artCount - _paceArtCount} ({artMs - _paceArtMs} ms); "
                + $"alloc sim {_paceSimAlloc / 1024} KB, draw {_paceDrawAlloc / 1024} KB; quads max {_paceQuadsMax}, items max {_paceItemsMax}{states}");
        }
        _paceSecond = second;
        _paceFrames = _paceMiss9 = _paceMiss17 = _paceMiss25 = _paceQuadsMax = _paceItemsMax = _paceGpuN = _paceStates = 0;
        _paceIntervalMax = _paceWorkSum = _paceWorkMax = _paceSimSum = _paceDrawSum = _paceGpuSum = _paceGpuMax = 0;
        _paceSimAlloc = _paceDrawAlloc = 0;
        _paceGc0 = gc0;
        _paceGc1 = gc1;
        _paceArtCount = artCount;
        _paceArtMs = artMs;
        // the boss for next second's states: Slench (_state1 = SlenchState) or Cretaphid
        _paceBoss = null;
        if (_host?.Scene is Scene scene)
        {
            foreach (EntityBase e in scene.Entities)
            {
                if (e is MphRead.Entities.Enemies.Enemy41Entity || e is MphRead.Entities.Enemies.Enemy19Entity)
                {
                    _paceBoss = e;
                    break;
                }
            }
        }
        _paceBossField = null;
        for (Type? t = _paceBoss?.GetType(); t != null && _paceBossField == null; t = t.BaseType)
        {
            _paceBossField = t.GetField("_state1", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic
                | System.Reflection.BindingFlags.Public);
        }
    }

    static long ArtStat(string name)
    {
        try
        {
            return AppPlatform.RuntimeStat(name);
        }
        catch (Exception)
        {
            return 0;
        }
    }

    // previous step's button states, for press edges
    bool _prevA, _prevB, _prevR1, _prevUp, _prevDown, _prevLeft, _prevRight;
    // the press that closes a dialog stays out of the game (owner 2026-10-05: closing a scan entry jumped or fired):
    // whatever is held when the dialog goes away counts again only after it is let go
    bool _prevDialog;
    CampaignButtons _heldFromDialog;

    CampaignInput BuildInput()
    {
        _ringOpen = false; // (set again below while the ring is up)
        _lookStick = _lookInput = false; // (the aim preview's: set again below when the step's aim comes in; CampaignLookAhead.cs)
        PadState pad = Pad;
        PlayerEntity p = _host!.Player;
        bool a = pad[PadButton.A], b = pad[PadButton.B], r1 = pad[PadButton.R1];
        // (the arrow keys too, for the dev placers and the solo zoom; in play they are keyboard binds of their own,
        // KeyboardMouseInput.FixedArrow, and the pad's binds below never see them)
        bool up = pad.HatY <= -0.5f || pad[PadButton.DpadUp] || KeyUp, down = pad.HatY >= 0.5f || pad[PadButton.DpadDown] || KeyDown;
        bool left = pad.HatX <= -0.5f || pad[PadButton.DpadLeft] || KeyLeft, right = pad.HatX >= 0.5f || pad[PadButton.DpadRight] || KeyRight;
        bool pressA = a && !_prevA, pressB = b && !_prevB, pressR1 = r1 && !_prevR1;
        // ZOOM STEP zoomed: zoom in / out's buttons and keys do only that (PadBindings / KeyboardMouseInput.ZoomStepping)
        _padBinds.ZoomStepping = MphRecomp.Input.ZoomAim.Step && AimZoomed;
        if (KeyboardMouse != null) KeyboardMouse.ZoomStepping = _padBinds.ZoomStepping;
        _padBinds.Update(pad); // (before the chat wheel, the scoreboard and push to talk, which are customizer functions too)
        bool orbit = SoloStick(pad); // a dev solo run: R3 gives the right stick to the orbit camera (SoloArena.cs)
        orbit |= MatchChatWheel(pad); // online: Select held = the quick-message wheel has the right stick (MatchChat.cs)
        PlayerEntity.HostScoreboardHeld = MatchScoreboardHeld(pad); // the scoreboard button held in a match (MatchChat.cs)
        // L3 cycles the status text when it is let go -- unless it was half of L3 + R3 (the gun-adjust pause) or has a
        // function (thread D 10-24)
        bool l3 = pad[PadButton.ThumbL];
        // online voice chat (O8): the push to talk button held (R3 unless moved; or the touch controls' TALK, a PC's V)
        // (owner 2026-10-09: R3 has no zoom default; 2026-10-11: push to talk is a customizer function)
        bool talkKey = KeyboardMouse?.TalkHeld == true, talkPad = _padBinds.Held(ControlBinds.Talk);
        bool talking = MphRecomp.Online.Voice.VoiceChat.HoldToTalk(talkPad || talkKey) && talkPad;
        _talkStepMs = Environment.TickCount64;
        if (!l3 && _prevL3)
        {
            if (!_gunComboUsed && _statusText && !_padBinds.Uses(PadButton.ThumbL)) _statusMode = (_statusMode + 1) % 3;
            _gunComboUsed = false;
        }
        _prevL3 = l3;
        if (TakeStatusKeyCycle() && _statusText) _statusMode = (_statusMode + 1) % 3; // a PC's F3 let go (CampaignRenderer.PcKeys.cs)
        bool pressUp = up && !_prevUp, pressDown = down && !_prevDown, pressLeft = left && !_prevLeft, pressRight = right && !_prevRight;
        _prevA = a; _prevB = b; _prevR1 = r1; _prevUp = up; _prevDown = down; _prevLeft = left; _prevRight = right;
        // a dev solo run's pickup placement editor has the D-pad and Select (PickupPlacer.cs)
        bool placerDpad = PlacerStep(pad, up || down || left || right, pressUp, pressDown, pressLeft, pressRight);
        placerDpad |= SoloZoom(up, down); // the solo orbit camera's zoom (SoloArena.cs)
        placerDpad |= EnemyPlacerStep(pad, up || down || left || right, pressUp, pressDown, pressLeft, pressRight); // Hard Mode's enemy placer (EnemyPlacer.cs)
        bool r2 = pad.R2 >= 0.5f || pad[PadButton.R2], l2 = pad.L2 >= 0.5f || pad[PadButton.L2];

        var input = new CampaignInput { Move = new System.Numerics.Vector2(pad.Lx, -pad.Ly), SelectWeapon = BeamType.None };
        // pointer aim (a mouse: PadState.AddAim, in MphRead's own mouse units, one per pixel as on its PC build), taken
        // every step so a dialog or the weapon wheel doesn't bank it
        System.Numerics.Vector2 pointer = pad.TakeAim();
        // the touch controls' stylus (T11, MatchTouchOverlay.cs): the DS touch screen's roll, flick boost and double-tap jump
        (input.TouchDown, input.TouchDx, input.TouchDy) = pad.TakeStylus();
        // TOUCH AIM: STYLUS (owner 2026-10-16): the stylus finger's drag aims by the DS's rule (Core Input/StylusAim.cs);
        // nothing comes in while the touch controls aim with their stick
        // (each step its own 1/60 s of the drag while the finger is down, PadState.TakeStylusAimPaced; the rest on a lift)
        System.Numerics.Vector2 stylusAim = StylusAimDelta(input.TouchDown,
            input.TouchDown ? pad.TakeStylusAimPaced((long)(Math.Max(_accum, 0) * 1e9)) : pad.TakeStylusAim());
        _lookStylus = input.TouchDown; // the aim preview turns by the drag still waiting while the finger is down (CampaignLookAhead.cs)
        // a PC's keyboard and mouse on MphRead's own PC controls (KeyboardMouseInput.cs; null on a device without them)
        KeyboardMouseInput? km = KeyboardMouse;
        bool yesNo = _host.Dialog == DialogType.YesNo;
        HostDialogButton kmDialog = km?.DialogButton(yesNo) ?? HostDialogButton.None; // every step: its press edges
        // dialogs (the DS's touch-screen OK / YES / NO / page arrows), same in every layout
        bool dialogClosed = _prevDialog && !_host.DialogPaused;
        _prevDialog = _host.DialogPaused;
        HostDialogButton tapped = TakeDialogTap(); // a tap / click on the dialog's own buttons (CampaignRenderer.DialogTouch.cs)
        if (_host.DialogPaused)
        {
            input.DialogButton = tapped != HostDialogButton.None ? tapped
                : pressA ? (yesNo ? HostDialogButton.Yes : HostDialogButton.Advance)
                : pressB && yesNo ? HostDialogButton.No
                : pressLeft ? HostDialogButton.Left
                : pressRight ? HostDialogButton.Right
                : kmDialog;
            return input;
        }
        if (MatchChatTyping) return new CampaignInput { SelectWeapon = BeamType.None }; // typing a chat line: stand still (MatchChat.cs)
        var buttons = CampaignButtons.None;
        if (_layout == ControlLayout.Prime)
        {
            // Metroid Prime Remastered "Dual Sticks", by button position (Odin: A bottom, B right, X left, Y top)
            // which buttons do what: the control customizer's (PadBindings; the defaults are this layout as it always was:
            // R2 / B fire, A / L1 jump, X morph, L2 weapon ring (Y until 2026-10-09), scan and zoom (owner 2026-10-17, C10: Y + L2
            // scan, L2 zoom), R1 missiles / Power Beam, D-pad up scan visor, down missiles, left / right previous / next weapon)
            PadBindings binds = _padBinds;
            // the weapon ring (owner queue #9; WeaponRingInput.cs): hold the weapon menu button (L2), point the right stick,
            // the pick stays when the stick goes back to rest, let go to equip; a stick still leaning then doesn't aim.
            // The Trooper's Scout Drone has no ring: there the same button is its cutting laser (Zoom, held; owner
            // 2026-10-08 "L2"), as the touch LASER button. When zoom shares the button (L2 by default) the ring opens
            // after a short hold (WeaponRingInput.HoldFrames) and a quicker tap zooms with the Imperialist (owner
            // 2026-10-09); with zoom on a button of its own the ring opens at once (owner 2026-11-02)
            bool droneForm = p.HostScoutDrone && p.IsAltForm;
            bool menuHeld = binds.Held(ControlBinds.WeaponMenu);
            // recomp: in alt form on an Echoes spider-track arena the spider ball takes its button (L2 by default) and the
            // weapon ring stays shut there when they share it (docs/SPIDER_BALL.md, owner 2026-11-06)
            bool spiderForm = PlayerEntity.HostSpiderBall && p.IsAltForm && !p.HostScoutDrone;
            if (spiderForm && binds.Shares(ControlBinds.WeaponMenu, ControlBinds.Spider)) menuHeld = false;
            if (PlayerEntity.SideViewOn) menuHeld = false; // recomp: side view (SideViewArena.cs): no ring, its button is the aim stance
            // (owner 2026-10-14) the weapon menu and scan on the same button (L2 by default): with the scan visor on it scans,
            // no ring (and no tap zoom); a hold that started scanning stays a scan until it's let go, even if the visor goes
            // off. The quick press's zoom is the zoom function's, when it shares the button (L2 by default)
            if (!menuHeld) _ringScanHold = false;
            else if (p.ScanVisor && binds.Shares(ControlBinds.WeaponMenu, ControlBinds.Scan)) _ringScanHold = true;
            // (owner 2026-11-02) the touch controls have a ZOOM button of their own (MatchTouchOverlay), so a press of the
            // touch WEAPON button opens the ring at once and never zooms, whatever the controller's binds
            if (menuHeld && binds.TouchNow(pad, ControlBinds.WeaponMenu)) _ringTouch = true;
            bool tapZooms = !_ringTouch && binds.Shares(ControlBinds.WeaponMenu, ControlBinds.Zoom);
            bool wheel = _weaponRing.Hold(menuHeld && !droneForm && !_ringScanHold, p, out bool tapZoom, tapZooms);
            if (_ringScanHold) tapZoom = false;
            if (!menuHeld) _ringTouch = false;
            System.Numerics.Vector2 ring = _weaponRing.Step(wheel, new System.Numerics.Vector2(pad.Rx, -pad.Ry), p, TakeRingTap());
            _ringOpen = wheel; // (a tap on it picks a slot: CampaignRenderer.WeaponRingTouch.cs)
            if (_weaponRing.CentrePick != BeamType.None) input.SelectWeapon = _weaponRing.CentrePick; // the ring's middle: Omega (T4 N15), or the Power Beam / the top's Omega (POWER BEAM IN RING CENTRE)
            if (TakeTouchOmega()) input.SelectWeapon = BeamType.OmegaCannon; // touch OMEGA (CampaignRenderer.WeaponSelect.cs)
            if (tapZoom)
            {
                buttons |= CampaignButtons.Zoom;
            }
            if (wheel)
            {
                buttons |= CampaignButtons.WeaponMenu;
                input.WeaponWheel = ring;
            }
            else if (!orbit && !_weaponRing.StickAimHeld)
            {
                input.AimDelta = StickAim(pad);
                _lookStick = true;
            }
            if (droneForm)
            {
                // the Scout Drone out: its own functions (2026-10-11, the customizer's SCOUT DRONE list), none of the
                // hunter's but MORPH: blasters (fire), cutting laser (Zoom, held), rise (Jump held); recall = the hunter's morph
                // button (2026-10-19: no deploy / recall function of its own)
                if (binds.Held(ControlBinds.DroneFire)) buttons |= CampaignButtons.Shoot;
                if (binds.Held(ControlBinds.DroneLaser)) buttons |= CampaignButtons.Zoom;
                if (binds.Held(ControlBinds.DroneRise)) buttons |= CampaignButtons.Jump | CampaignButtons.Boost;
                if (binds.Held(ControlBinds.Morph)) buttons |= CampaignButtons.Morph;
            }
            else
            {
                if (binds.Held(ControlBinds.Fire))
                {
                    buttons |= CampaignButtons.Shoot;
                }
                // (owner 2026-11-12) in the campaign's alt forms with the hop on, a jump button that is ALT HOP too (L1 by
                // default) only hops: A boosts samus's ball, L1 hops it, never both on one press
                if (p.IsAltForm && p.AltHopActive
                    ? binds.HeldUnless(ControlBinds.Jump, ControlBinds.AltHop) : binds.Held(ControlBinds.Jump))
                {
                    buttons |= CampaignButtons.Jump | CampaignButtons.Boost;
                }
                // (hold or toggle, CONTROLS > BUTTONS "spider ball mode"; CampaignRenderer.StickShape.cs)
                if (SpiderButton(spiderForm, spiderForm && binds.Held(ControlBinds.Spider)) || spiderForm && TouchSpiderOn) buttons |= CampaignButtons.Spider;
                if (binds.Held(ControlBinds.AltHop)) buttons |= CampaignButtons.AltHop; // (the campaign's alt-form hop, PlayerAltHop.cs)
                if (binds.Held(ControlBinds.Morph)) // (the Trooper's morph = his drone)
                {
                    buttons |= CampaignButtons.Morph;
                }
                if (p.ScanVisor && binds.Held(ControlBinds.Scan)) buttons |= CampaignButtons.Scan;
                // recomp: in an Echoes arena with grapple points the scan button (one not shared with the weapon menu or zoom)
                // is the grapple beam (PlayerGrapple.cs)
                else if (_host.Match != null && PlayerEntity.HostGrapplePoints != null
                    && binds.HeldUnless(ControlBinds.Scan, ControlBinds.WeaponMenu, ControlBinds.Zoom)) buttons |= CampaignButtons.Scan;
                // zoom's own buttons (on the weapon menu's, its zoom is the ring's tap zoom: not a second zoom on the press;
                // on a scan button with the visor on, the scan), held; a zoom the player put on R3 waits while R3 talks
                if (binds.HeldUnless(ControlBinds.Zoom, ControlBinds.WeaponMenu, p.ScanVisor ? ControlBinds.Scan : null)
                    && !SoloTakesR3(pad) && !talking)
                {
                    buttons |= CampaignButtons.Zoom;
                }
                // (owner 2026-10-05) the scan visor in the campaign, the Power Beam in a match (no visor there); missiles;
                // previous / next weapon you have with ammo, as the PC's mouse wheel
                if (binds.Pressed(ControlBinds.ScanVisor))
                {
                    if (_host.Match == null) buttons |= CampaignButtons.ScanVisor;
                    else input.SelectWeapon = BeamType.PowerBeam;
                }
                // a button per weapon (missiles on D-down; the others unbound until the player gives them one, owner
                // 2026-12-03, triage item 19; as the keyboard's WEAPON KEYS: KeyboardMouseInput)
                foreach ((string id, int beam) in ControlBinds.WeaponPicks)
                {
                    if (binds.Pressed(id))
                    {
                        input.SelectWeapon = (BeamType)beam;
                        break;
                    }
                }
                bool prevWeapon = binds.Pressed(ControlBinds.PrevWeapon), nextWeapon = binds.Pressed(ControlBinds.NextWeapon);
                if ((prevWeapon || nextWeapon) && input.SelectWeapon == BeamType.None)
                {
                    input.SelectWeapon = KeyboardMouseInput.CycleWeapon(p, nextWeapon ? 1 : -1);
                }
                NoteBaseWeapon(p); // (on a pickup beam the toggle goes back to the one of the two you had: .MissileToggle.cs)
                if (binds.Pressed(ControlBinds.MissileToggle))
                {
                    input.SelectWeapon = MissileToggleWeapon(p);
                }
            }
        }
        else
        {
            // the first on-device layout, kept for reference
            if (!orbit) input.AimDelta = StickAim(pad);
            _lookStick = !orbit;
            if (r2) buttons |= CampaignButtons.Shoot;
            if (a) buttons |= CampaignButtons.Jump | CampaignButtons.Boost;
            if (b) buttons |= CampaignButtons.Morph;
            if (pad[PadButton.Y]) buttons |= CampaignButtons.ScanVisor;
            if (pad[PadButton.X]) buttons |= CampaignButtons.Scan;
            if (l2) buttons |= CampaignButtons.Zoom; // (R3 was zoom too: now online push to talk)
            if (r1 || right) buttons |= CampaignButtons.NextWeapon;
            if (pad[PadButton.L1] || left) buttons |= CampaignButtons.PrevWeapon;
            if (up) input.SelectWeapon = BeamType.Missile;
            else if (down) input.SelectWeapon = BeamType.PowerBeam;
        }
        if (placerDpad) input.SelectWeapon = BeamType.None; // (the D-pad's weapon picks wait while it places)
        // in the morph ball the fire button lays bombs (MphRead: the alt attack control)
        if (p.IsAltForm && (buttons & CampaignButtons.Shoot) != 0)
        {
            buttons |= CampaignButtons.AltAttack;
        }
        // ZOOM STEP: the option (every step it's on) and its zoom in / out (the game reads them only zoomed; ZoomAim.cs)
        if (MphRecomp.Input.ZoomAim.Step) buttons |= CampaignButtons.ZoomStep;
        if (_padBinds.Held(ControlBinds.ZoomIn)) buttons |= CampaignButtons.ZoomIn;
        if (_padBinds.Held(ControlBinds.ZoomOut)) buttons |= CampaignButtons.ZoomOut;
        input.Buttons = buttons;
        // the keyboard and mouse add their keys; the mouse aims (or picks in the weapon menu while that is held)
        var mouseAim = System.Numerics.Vector2.Zero;
        if (km != null)
        {
            km.AddTo(ref input, p, pointer, ref mouseAim);
        }
        else
        {
            mouseAim = pointer;
        }
        if (dialogClosed) _heldFromDialog = input.Buttons;
        _heldFromDialog &= input.Buttons;
        input.Buttons &= ~_heldFromDialog;
        input.AimDelta += PointerAim(mouseAim);
        // the aim preview: the mouse aims while what came in went to the aim (not the weapon menu's pick), the last word kept
        // while it is still
        if (km == null) _lookMouse = true;
        else if (pointer != System.Numerics.Vector2.Zero) _lookMouse = mouseAim == pointer;
        if (!SoloOrbitDrag(stylusAim)) input.AimDelta += stylusAim; // (TOUCH AIM: STYLUS turns the solo orbit camera instead)
        System.Numerics.Vector2 gyro = GyroAimDelta(); // gyro aim, added to the stick's (CampaignGyro.cs)
        TraceInput(pad, input.AimDelta, gyro);
        input.AimDelta += gyro;
        _lookInput = true;
        DevCaptureInput(ref input, p); // dev --es morphat / holdfrom (SoloArena.cs)
        TryStep(ref input, p); // TRY CONTROLS: every weapon, full ammo (SoloArena.cs)
        SoloFlyInput(pad, ref input, p); // a dev solo run's fly mode: L3 + jump (SoloFly.cs)
        if (_stickCurveModern) MphRecomp.Input.StickCurve.Apply(ref input); // the move stick's tilt as a push, after the keys are in
        km?.ApplySlowMove(ref input); // the slow move key's cap on the push, CLASSIC too (KeyboardMouseInput.cs)
        return input;
    }

    // Input trace (owner, 2026-10-02: "my right stick got stuck drifting left for a moment -- was that the Odin or a
    // glitch?"): the last 12 s of sim steps -- the right stick as the Odin reported it, the aim it gave, the gyro's aim --
    // written to logcat (tag MPHInput, 0.1 s rows, quiet rows skipped) when the pause menu opens. Pause right after a
    // drift and the log says which one turned the view.
    const int TraceSteps = 12 * 60;
    readonly double[] _trT = new double[TraceSteps];
    readonly float[] _trRawX = new float[TraceSteps], _trRawY = new float[TraceSteps];
    readonly System.Numerics.Vector2[] _trStick = new System.Numerics.Vector2[TraceSteps], _trGyro = new System.Numerics.Vector2[TraceSteps];
    int _trNext, _trCount;

    void TraceInput(PadState pad, System.Numerics.Vector2 stick, System.Numerics.Vector2 gyro)
    {
        _trT[_trNext] = _clock.Elapsed.TotalSeconds;
        _trRawX[_trNext] = pad.RawRx;
        _trRawY[_trNext] = pad.RawRy;
        _trStick[_trNext] = stick;
        _trGyro[_trNext] = gyro;
        _trNext = (_trNext + 1) % TraceSteps;
        _trCount = Math.Min(_trCount + 1, TraceSteps);
    }

    void DumpInputTrace()
    {
        if (_trCount == 0)
        {
            return;
        }
        double end = _clock.Elapsed.TotalSeconds;
        Log.Info("MPHInput", $"last {_trCount / 60.0:0.0} s of right stick + gyro before this pause (0.1 s rows; raw = the Odin's " +
            "stick reading, -1 left .. +1 right, dead zone 0.15; aim = what each gave the game; quiet rows skipped)");
        int start = (_trNext - _trCount + TraceSteps) % TraceSteps;
        int i = 0, rows = 0;
        while (i < _trCount && rows < 130)
        {
            int first = (start + i) % TraceSteps;
            double bucket = Math.Floor((_trT[first] - end) * 10);
            float minX = 1, maxX = -1, maxAbsY = 0;
            var stick = System.Numerics.Vector2.Zero;
            var gyro = System.Numerics.Vector2.Zero;
            for (; i < _trCount; i++)
            {
                int k = (start + i) % TraceSteps;
                if (Math.Floor((_trT[k] - end) * 10) != bucket) break;
                minX = Math.Min(minX, _trRawX[k]);
                maxX = Math.Max(maxX, _trRawX[k]);
                maxAbsY = Math.Max(maxAbsY, Math.Abs(_trRawY[k]));
                stick += _trStick[k];
                gyro += _trGyro[k];
            }
            bool quiet = Math.Abs(minX) < 0.02f && Math.Abs(maxX) < 0.02f && maxAbsY < 0.02f
                && stick.LengthSquared() < 1e-6f && gyro.LengthSquared() < 1e-4f;
            if (!quiet)
            {
                rows++;
                Log.Info("MPHInput", $"{bucket / 10:+0.0;-0.0} s: raw x {minX:+0.00;-0.00}..{maxX:+0.00;-0.00} |y|<={maxAbsY:0.00} " +
                    $"-> stick aim {stick.X:+0.00;-0.00},{stick.Y:+0.00;-0.00}  gyro aim {gyro.X:+0.00;-0.00},{gyro.Y:+0.00;-0.00}");
            }
        }
    }

    public bool StatusTextOn => _statusMode != 2; // the developer status line (off for players)
    int _statusMode = 2; // 0 compact, 1 full, 2 off (L3 cycles); off unless the developer 'status text' row is on (owner 2026-10-10 N16)
    bool _statusText;
    // the control that cycles it, as the status line names it (a PC host: its keyboard key)
    public string DetailsKey { get; set; } = "L3";
    bool _prevL3;
    long _talkStepMs;

    // push to talk under the pause map, the pause menu, the ship or a finished match, where no step reads it (10-22
    // match: presses there never opened the microphone, and a release there left it held); with steps running,
    // BuildInput has it
    void TalkWithoutSteps()
    {
        if (Environment.TickCount64 - _talkStepMs < 100)
        {
            return;
        }
        PadState pad = Pad;
        bool held = KeyboardMouse?.TalkHeld == true || _padBinds.PhysicalNow(pad, ControlBinds.Talk) || _padBinds.TouchNow(pad, ControlBinds.Talk);
        MphRecomp.Online.Voice.VoiceChat.HoldToTalk(held);
    }

    string Status()
    {
        if (_error != null)
        {
            return _error;
        }
        if (MatchStatusText() is string match) // scoreboard / results (MatchSession.cs)
        {
            return match;
        }
        if (ShipOpen || MovieShowing || MapOpen)
        {
            return ShipOpen && _landing == null || MapOpen ? "" : MovieStatus();
        }
        if (_host == null)
        {
            return _statusMode == 2 ? "" : "loading " + _room + "..."; // players: no debug line over the load (owner 11-06)
        }
        if (_statusMode == 2)
        {
            return _paused ? PauseText() : "";
        }
        Scene scene = _host.Scene;
        PlayerEntity p = _host.Player;
        RoomMetadata? meta = Metadata.GetRoomById(_host.RoomId);
        if (_enemyPlacing) // the Hard Mode enemy placer's lines (EnemyPlacer.cs)
        {
            return $"{meta?.InGameName ?? meta?.Name} [{_host.RoomId}]  {_fps:0} fps" + EnemyPlacerStatusLine() + (_paused ? "\n" + PauseText() : "");
        }
        if (_statusMode == 0)
        {
            return $"{meta?.InGameName ?? meta?.Name}  {_fps:0} fps  ({DetailsKey}: details)" + (_paused ? "\n" + PauseText() : "");
        }
        int items = scene.OpaqueItems.Count + scene.DecalItems.Count + scene.TranslucentItems.Count;
        return $"{meta?.InGameName ?? meta?.Name} [{_host.RoomId}]  {_fps:0} fps  sim {_simMs:0.0} ms  draw {_drawMs:0.0} ms  items {items}\n"
            + $"{_hunter}  energy {p.Health}  {p.CurrentWeapon}{(p.IsAltForm ? "  (alt form)" : "")}"
            + (MphRead.GameState.TransitionState != TransitionState.None ? $"  [room load: {MphRead.GameState.TransitionState}]" : "")
            + $"\nmeshes {_meshes.Count}  textures {_textures.Count}"
            + (_paused ? "\n" + PauseText() : "")
            + (_host.DialogPaused ? $"\n[{_host.Dialog}] A {(_host.Dialog == DialogType.YesNo ? "yes, B no" : "next / OK")}, D-pad page" : "")
            + (_layout == ControlLayout.Prime
                ? "\nPrime: R2/B fire+bomb, A/L1 jump+boost, X morph, hold L2 + R stick weapon ring, R1 missile, Y scan (visor) / zoom,"
                  + "\n  D-pad: up scan visor (Power Beam in a match), down Missile, left / right previous / next weapon; Start pause, Select map"
                : "\nReference: R2 fire, A jump/boost, B morph, Y scan visor, X scan, L1/R1 weapon, Select exit");
    }

    // ---------------------------------------------------------------- drawing (port of MphRead's OnRenderFrame passes)

    void Render()
    {
        CpuMark(CpuSegClear);
        Scene? view = ViewScene; // the session's scene, or the planet select's deep space (CampaignShip.cs)
        WarmArmCannon(view); // (wiped by the clear: MatchArmCannon.cs)
        WarmHudDraw(); // (as is this: CampaignRenderer.HudStyle.cs)
        Color4 clear = view?.ClearColor ?? new Color4(0, 0, 0, 1);
        GLES30.GlClearColor(clear.R, clear.G, clear.B, 1);
        GLES30.GlClearStencil(0);
        GLES30.GlDepthMask(true);
        GLES30.GlColorMask(true, true, true, true);
        GLES30.GlClear(GLES30.GlColorBufferBit | GLES30.GlDepthBufferBit | GLES30.GlStencilBufferBit);
        CpuMark(CpuSegSetup);
        if (view == null || _error != null)
        {
            return;
        }
        if (MovieShowing)
        {
            MovieDraw();
            bool sceneUp = WarmSceneGl(view, firstFree: true); // the scene's meshes/textures go up while the movie hides it (#37b)
            // the radar + mini map made ahead, a step a frame (PlayerPrimeHud.cs). Their switch (HostPrimeHud) is on only
            // inside the game's own step, and none runs here: without it nothing was made until the movie's end
            SetPlayerHooks(true);
            try { PlayerEntity.WarmPrimeHud(); }
            finally { SetPlayerHooks(false); }
            if (sceneUp && !PlayerEntity.HostFirstHunt)
            {
                HudLayoutLoad(); // (which parts are styled, for this hunter)
                HudStyleWarm(); // the styled HUD parts, a piece a frame (CampaignRenderer.HudStyle.cs)
            }
            return;
        }
        // First Hunt has no landing movie: its level goes up during play, a little a frame, so a room's first sight
        // doesn't upload all its parts at once (owner 10-30: dips entering Regulator's jump pad room)
        if (!PlayerEntity.HostFirstHunt || WarmSceneGl(view, FhWarmMs))
        {
            EndWarmSceneGl();
        }
        Scene scene = view;
        bool viewWarp = BeginViewWarp(scene); // view framing test toggle (CampaignView.cs)
        GLES30.GlUseProgram(_program);
        ItemUniformsReset(); // DrawItem's uniform copies start over each frame (CampaignRenderer.ItemUniforms.cs)
        GLES30.GlEnable(GLES30.GlDepthTest);
        GLES30.GlEnable(GLES30.GlBlend);
        GLES30.GlBlendFunc(GLES30.GlSrcAlpha, GLES30.GlOneMinusSrcAlpha);
        SetMatrix(U("u_projection"), scene.PerspectiveMatrix);
        BeginViewmodelProjection(scene); // MPH's gun at the default FOV's framing (CampaignView.cs)
        SetMatrix(U("u_view"), scene.ViewMatrix);
        GLES30.GlUniform1i(U("u_fogOn"), scene.FogEnabled ? 1 : 0);
        Vector4 fog = scene.FogColor;
        GLES30.GlUniform4f(U("u_fogColor"), fog.X, fog.Y, fog.Z, fog.W);
        GLES30.GlUniform1f(U("u_fogNear"), scene.FogMin);
        GLES30.GlUniform1f(U("u_fogFar"), scene.FogMax);
        GLES30.GlUniform1i(U("u_dsModulate"), scene.Room?.Meta.FirstHunt == true ? 1 : 0); // the DS's 6-bit modulate (SceneShaderSource)
        IReadOnlyList<RenderItem> opaque = scene.OpaqueItems, decal = scene.DecalItems, trans = scene.TranslucentItems;
        _layerGl.AlphaPassLocation = U("u_alphaPass");
        UploadQuads(opaque, decal, trans);
        _perfItems = opaque.Count + decal.Count + trans.Count;

        // the Prime gun replaces MPH's when MPH drew its first-person SamusGun this frame (a skin's gun: the hunter's own,
        // MatchSkinGun.cs)
        UpdateSkinGun();
        _gunActive = _gun != null && _primeGun && !ShipOpen && GunViewmodel.TryMphLightColour(scene, out _gunTint, MphGunModel);
        // the Pirate Blaster: MPH's gun shows the Power Beam's colour for it (PirateBlaster.BaseIndex), so the Prime gun's lights
        // take the blaster's own red-orange instead (its bolts' core, RGB555 31,12,4; owner 10-18)
        if (_host?.Player is PlayerEntity gunner && gunner.CurrentWeapon == BeamType.PirateBlaster) _gunTint = BlasterGunTint;
        CpuSub("quads, uniforms");
        if (UpdateArmCannon(scene)) _gunActive = false; // a native body's own arm cannon instead (MatchArmCannon.cs)
        PlayerEntity.HostOwnPowerBeamGlow = _gunActive && _gun?.Effects != null && !_primeBeamsOff; // (hides MPH's own flash and glow)
        PrimeGunFx(scene); // MPH's muzzle effects on the Prime muzzle (CampaignRenderer.PrimeGunPlace.cs)

        CpuSub("arm cannon update");
        UpdateBodyCut(scene);
        GpuNoteDrawn(opaque, decal, trans);
        bool waterPickups = SplitWaterPickups(scene, ref opaque, ref decal, ref trans); // after Echoes water (CampaignArena.cs)
        // solids, decals, then translucent surfaces in two layers (MphRead.Rendering.LayeredDraw); the Prime gun, an
        // imported arena and the HD suit draw between the phases
        _layerScene = scene;
        LayeredDraw<RenderItem> layers = _layers ??= new LayeredDraw<RenderItem>(_layerGl, item => item.PolygonId, item => DrawItem(item, _layerScene!),
            item => item.HostOneLayer);
        GpuMark(GpuSegOpaque);
        layers.BeginSolid();
        // the gun's depth first: the room behind it and its own hidden faces skip their shading (CampaignGun.GunPass)
        if (_gunActive) DrawPrimeGun(scene, GLES30.GlLess, CampaignGun.GunPass.Prepass);
        DrawArena(scene, 0, GLES30.GlLess); // an imported Echoes arena's own look (CampaignArena.cs)
        OccQuery(scene); // pickups, pads and flags behind its walls (CampaignRenderer.OcclusionCull.cs)
        layers.DrawSolidItems(opaque);
        if (_gunActive) DrawPrimeGun(scene, GLES30.GlLess, CampaignGun.GunPass.AfterPrepass);
        DrawSuit(scene, SuitPass.Opaque);
        DrawSkins(scene, SuitPass.Opaque); // the seats' multiplayer skins (MatchSkins.cs), in the same passes
        GLES30.GlDepthFunc(GLES30.GlLess);
        layers.EndSolid();
        GpuMark(GpuSegDecal);
        layers.BeginDecal();
        layers.DrawDecalItems(decal);
        layers.EndDecal();
        GpuMark(GpuSegStencil);
        layers.BeginMarking();
        layers.DrawMarkingItems(trans);
        GpuMark(GpuSegDepth);
        layers.BeginDepthRebuild();
        DrawArena(scene, 0, GLES30.GlLequal); // CampaignArena.cs
        layers.DrawDepthRebuildItems(opaque);
        if (_gunActive) DrawPrimeGun(scene, GLES30.GlLequal, CampaignGun.GunPass.DepthRebuild);
        DrawSuit(scene, SuitPass.DepthRebuild); // the suit's depth only (CampaignSuit)
        DrawSkins(scene, SuitPass.DepthRebuild);
        GLES30.GlDepthFunc(GLES30.GlLequal);
        GpuMark(GpuSegBehind);
        layers.BeginBackLayer();
        DrawSeatsAcrossWater(scene); // see-through suit parts under the water's surface, before it (CampaignArena.cs)
        // the Echoes arena's blended surfaces (glass, fluids) before the room's translucent effects, so a charge glow or
        // a beam's impact in front of Dark Water or glass isn't blended over by it (CampaignArena.cs)
        DrawArena(scene, 1, GLES30.GlLequal);
        layers.DrawBackLayerItems(trans);
        GpuMark(GpuSegFront);
        layers.BeginFrontLayer();
        layers.DrawFrontLayerItems(trans);
        layers.Finish();
        DrawFadingGun(scene, opaque, decal); // Trace's cloaked gun, as one piece (CampaignRenderer.FadingGun.cs)
        GLES30.GlDisable(CullFaceCap);
        GpuMark(GpuSegSuit);
        // with the camera under water its tint goes over the suits' and skins' see-through and glowing parts below too, as
        // over their solid ones (owner 12-23: Dark Samus's shoulders in Pipeline kept their dry colours), and the pickups
        // over it; Prime draws its camera filters after the whole world as well. Out of the water: the order as it was
        bool underwater = ArenaUnderwater(scene); // CampaignArena.cs
        DrawQuarryFlash(); // Main Quarry's exploding crate's flash (CampaignRenderer.QuarryFx.cs)
        if (waterPickups && !underwater) DrawWaterPickups(scene); // item pickups over the water (CampaignArena.cs)
        CpuSub("water");
        // the HD suit's see-through and glowing parts, over everything else in the room
        DrawSuit(scene, SuitPass.Translucent);
        DrawSuit(scene, SuitPass.Additive);
        CpuSub("suit");
        DrawSkins(scene, SuitPass.Translucent);
        DrawSkins(scene, SuitPass.Additive);
        CpuSub("skins");
        // a Prime cannon's own flash and charge glow, and its light beams (CampaignRenderer.PrimeGunFx.cs): over every effect
        // in the room, as Prime draws its gun last (owner 12-26: shots' wall marks showed over the held orb)
        DrawPrimeGunFx(scene);
        DrawPrimeGunBeams(scene);
        DrawPrimeBloom(); // Corruption's glow on its flash, shots and hits (CampaignRenderer.PrimeBloom.cs)
        CpuSub("gunfx");
        if (underwater)
        {
            DrawArenaUnderwater(); // the view's tint inside Echoes water (CampaignArena.cs)
            if (waterPickups) DrawWaterPickups(scene); // ... and the item pickups over it
        }
        DrawArenaGlass(scene); // the imported arena props' see-through parts (the lenses), last (CampaignArena.cs)
        CpuSub("glass");
        GLES30.GlDepthMask(true);
        GLES30.GlDepthFunc(GLES30.GlLess);
        if (viewWarp) EndViewWarp(scene); // the Panini warp onto the screen, under the HUD (CampaignView.cs)
        CpuSub("warp");
        GpuMark(GpuSegHud);
        if (!ShipOpen && !PhotoOpen && (!_menuBackdrop || HudPreview)) DrawDisruption(scene); // a disrupting hit's wobble, under the HUD (CampaignRenderer.Disruption.cs)
        if (!ShipOpen && !PhotoOpen && (!_menuBackdrop || HudPreview)) DrawHud(scene); // (the menus' HUD preview: its HUD) the cockpit view under the in-ship menu has no HUD (CampaignShip.cs)
        if (PlayerEntity.SideViewOn) DrawSideViewBubbles(scene); // side view's bubbles over the HUD's rings (SideView/SideViewArena.cs)
        if (!ShipOpen && !PlayerEntity.HostNoViewer) DrawTurretHud(scene); // Shooting Gallery's turret seat HUD (CampaignRenderer.TurretHud.cs)
        if (!ShipOpen && !PlayerEntity.HostNoViewer) DrawGrappleHud(scene); // the Echoes grapple point icon (CampaignRenderer.GrappleHud.cs)
        GLES30.GlBindVertexArray(0);
    }

    // MphRead's HUD pass (OnRenderFrame after the world): helmet/visor/dialog layers and every sprite, in the order
    // MphRead recorded them, then the screen fade on top
    void DrawHud(Scene scene)
    {
        GLES30.GlDisable(GLES30.GlDepthTest);
        GLES30.GlEnable(GLES30.GlBlend);
        GLES30.GlBlendFunc(GLES30.GlSrcAlpha, GLES30.GlOneMinusSrcAlpha);
        GLES30.GlUseProgram(_hudProgram);
        GLES30.GlBindVertexArray(_hudVao);
        GLES30.GlUniform1f(HU("view_width"), _width);
        GLES30.GlUniform1f(HU("view_height"), _height);
        DrawWhiteout(); // the death white-out, over the world and under the HUD (the prompt stays readable)
        GLES30.GlUniform4f(HU("fade_color"), 0, 0, 0, 0);
        GLES30.GlBindSampler(0, _samplers[0]);
        GLES30.GlBindSampler(1, _samplers[0]);
        bool maskBound = false;
        int hudItems = ExportNoHud ? 0 : scene.HudItemCount; // (a replay's HIDE hides only its own bar, owner 2026-10-27; free cam records none)
        bool reticleMoves = LookReticleShift(scene, out float reticleDx, out float reticleDy); // the aim view (CampaignLookAhead.cs)
        bool hudLayout = HudLayoutPrepare(scene); // the custom HUD (CampaignRenderer.HudLayout.cs; dev only)
        CpuSub("hud layout");
        HudReticlePrepare(scene, reticleMoves, reticleDx, reticleDy); // a custom reticle (CampaignRenderer.HudReticle.cs; dev only)
        for (int i = 0; i < hudItems; i++)
        {
            Scene.HostHudItem item = scene.GetHudItem(i);
            if (MapLiftsHelmet(item, scene)) continue; // the PRIME map draws the helmet itself, unblurred (CampaignMap.cs)
            if (HudReticleSkips(i)) continue; // (drawn as the player's own layers below)
            float l = item.Left, r = item.Right, t = item.Top, b = item.Bottom, a = item.Alpha;
            if (hudLayout && !HudLayoutItem(i, ref l, ref r, ref t, ref b, ref a)) continue; // (hidden)
            bool textured;
            if (item.SpriteIndex >= 0)
            {
                textured = BindHudSprite(item.SpriteIndex, scene);
            }
            else
            {
                textured = BindTexture(item.BindingId, scene);
            }
            if (!textured)
            {
                continue;
            }
            bool mask = item.UseMask && scene.HudMaskBindingId != -1;
            if (mask && !maskBound)
            {
                GlNative.ActiveTexture(GLES30.GlTexture1);
                maskBound = BindTexture(scene.HudMaskBindingId, scene, unit: 1);
                GlNative.ActiveTexture(GLES30.GlTexture0);
            }
            GlNative.Uniform1i(HU("use_mask"), mask && maskBound ? 1 : 0);
            GlNative.Uniform1f(HU("alpha"), a);
            if (reticleMoves && i == scene.HostReticleItem)
            {
                DrawHudQuad(l + reticleDx, r + reticleDx, t + reticleDy, b + reticleDy);
                continue;
            }
            DrawHudQuad(l, r, t, b);
        }
        CpuSub("hud items");
        HudReticleDraw();
        CpuSub("hud styled parts, reticle");
        float fade = PlayerEntity.HostNoViewer ? 0 : scene.HostFadeAmount; // a replay's free cam: not the main player's eyes
        if (fade > 0)
        {
            float c = scene.HostFadeColor;
            GLES30.GlUniform4f(HU("fade_color"), c, c, c, fade);
            DrawHudQuad(-1, 1, 1, -1);
        }
        GLES30.GlUseProgram(_program);
        GLES30.GlEnable(GLES30.GlDepthTest);
    }

    // The death white-out (GameState's death countdown -> PlayerHud.BeginWhiteout): white bands spread up and down from the
    // screen's middle with the edges dimmed, the whole screen turns white, then fades to black for the continue prompt.
    // MphRead's desktop renderer does it in its shift shader over the world (Renderer.cs, white_table: one value per DS
    // scan line of 192, white_fac); here the same table as one fade quad per run of equal lines, before the HUD's sprites
    // as there. Only while it runs (about 1.7 s), so nothing per frame otherwise.
    void DrawWhiteout()
    {
        PlayerEntity owner = PlayerEntity.HudOwner;
        if (PlayerEntity.HostNoViewer || owner.HudWhiteoutState == -1) return;
        float fac = owner.HudWhiteoutFactor;
        if (fac == 0) return;
        float[] table = PlayerEntity.HudWhiteoutTable;
        int start = 0;
        for (int line = 1; line <= table.Length; line++)
        {
            if (line < table.Length && table[line] == table[start]) continue;
            float v = table[start], c, a;
            if (fac < 0) // the last stage: the table is the screen's grey level
            {
                c = Math.Clamp(v, 0, 1);
                a = 1;
            }
            else // the shader's lerp to white (factor >= 0) or to black (< 0)
            {
                float k = v * fac;
                c = k >= 0 ? 1 : 0;
                a = Math.Min(Math.Abs(k), 1);
            }
            if (a > 0)
            {
                GLES30.GlUniform4f(HU("fade_color"), c, c, c, a);
                DrawHudQuad(-1, 1, 1 - start / 96f, 1 - line / 96f); // line 0 = the top
            }
            start = line;
        }
    }

    void DrawHudQuad(float left, float right, float top, float bottom)
    {
        // triangle strip: top right, top left, bottom right, bottom left (texcoord (0,0) = the quad's top-left)
        _hudVerts[0] = right; _hudVerts[1] = top; _hudVerts[2] = 1; _hudVerts[3] = 0;
        _hudVerts[4] = left; _hudVerts[5] = top; _hudVerts[6] = 0; _hudVerts[7] = 0;
        _hudVerts[8] = right; _hudVerts[9] = bottom; _hudVerts[10] = 1; _hudVerts[11] = 1;
        _hudVerts[12] = left; _hudVerts[13] = bottom; _hudVerts[14] = 0; _hudVerts[15] = 1;
        GlNative.BindBuffer(GLES30.GlArrayBuffer, _hudVbo);
        GlNative.BufferSubData(GLES30.GlArrayBuffer, _hudVerts, _hudVerts.Length);
        GlNative.DrawArrays(GLES30.GlTriangleStrip, 0, 4);
    }

    bool BindHudSprite(int index, Scene scene)
    {
        if (!_hudSpriteTex.TryGetValue(index, out int tex))
        {
            Scene.HostHudSprite sprite = scene.HudSprites[index];
            var ids = new int[1];
            GLES30.GlGenTextures(1, ids, 0);
            tex = ids[0];
            GLES30.GlActiveTexture(GLES30.GlTexture0);
            GLES30.GlBindTexture(GLES30.GlTexture2d, tex);
            UploadPixels(sprite.Pixels, sprite.Width, sprite.Height);
            _hudSpriteTex[index] = tex;
            return true;
        }
        GlNative.ActiveTexture(GLES30.GlTexture0);
        GlNative.BindTexture(GLES30.GlTexture2d, tex);
        return true;
    }

    static void UploadPixels(ColorRgba[] pixels, int width, int height)
    {
        // the pixels in place: a byte[] copy of each made ~26 MB of garbage in a match's first second (1190 textures,
        // spirit1dm1 on the Odin 2026-12-20), and the nursery collection that follows it
        System.ReadOnlySpan<byte> bytes = MemoryMarshal.AsBytes(pixels.AsSpan(0, width * height));
        GLES30.GlTexImage2D(GLES30.GlTexture2d, 0, GLES30.GlRgba, width, height, 0, GLES30.GlRgba, GLES30.GlUnsignedByte, bytes);
    }

    // pass: CampaignGun.GunPass (pass 1 = Prepass before the room + AfterPrepass after it, pass 4 = DepthRebuild); Full
    // (Panini, after the warp) runs the same depth-first order in one go
    void DrawPrimeGun(Scene scene, int restoreDepthFunc, CampaignGun.GunPass pass = CampaignGun.GunPass.Full)
    {
        if (GunWaitsForWarp) return; // Panini: drawn after the warp instead, unwarped (CampaignView.cs)
        if (_host!.Player.HostSeated) return; // the turret's seat: no gun (Echoes stops it there)
        // a gun imported with its own game's rules sits where that game draws it (CampaignRenderer.PrimeGunPlace.cs)
        if (!PrimeGunPlacement(scene, out Matrix4 model, out Matrix4 proj))
        {
            model = _gun!.Viewmodel.ModelMatrix(_host!.Player, _gun.Scale, _gun.RestMuzzle);
            // GunProjection: the gun's own projection, so no view mode resizes it (CampaignView.cs)
            proj = GunProjection(scene);
        }
        double seconds = _clock.Elapsed.TotalSeconds;
        CampaignGun? arm = PrimeArmPlacement(scene, out Matrix4 armModel) ? _gun!.Arm : null;
        PrimeGunLights(scene, arm); // the room's light and the charge's (CampaignRenderer.PrimeGunFx.cs)
        void Draw(CampaignGun.GunPass p)
        {
            _gun!.Draw(model, GunView(scene), proj, _gunTint, seconds, p);
            arm?.Draw(armModel, GunView(scene), proj, _gunTint, seconds, p);
        }
        if (pass == CampaignGun.GunPass.Full && _gun!.HasDepthPass)
        {
            GLES30.GlColorMask(false, false, false, false);
            Draw(CampaignGun.GunPass.Prepass);
            GLES30.GlColorMask(true, true, true, true);
            pass = CampaignGun.GunPass.AfterPrepass;
        }
        if (pass == CampaignGun.GunPass.Prepass)
        {
            GLES30.GlColorMask(false, false, false, false);
            Draw(pass);
            GLES30.GlColorMask(true, true, true, true);
        }
        else Draw(pass);
        GLES30.GlUseProgram(_program);
        GLES30.GlBlendFunc(GLES30.GlSrcAlpha, GLES30.GlOneMinusSrcAlpha);
        GLES30.GlDepthFunc(restoreDepthFunc);
    }

    // while paused: D-pad left = MPH's gun / the Prime gun, up/down = the Prime gun's size (right: Corruption Dark Samus's
    // flourish, FlourishToggle.cs)
    void PausedInput()
    {
        PadState pad = Pad;
        bool up = pad.HatY <= -0.5f || pad[PadButton.DpadUp] || KeyUp, down = pad.HatY >= 0.5f || pad[PadButton.DpadDown] || KeyDown;
        bool left = pad.HatX <= -0.5f || pad[PadButton.DpadLeft] || KeyLeft, right = pad.HatX >= 0.5f || pad[PadButton.DpadRight] || KeyRight;
        bool flourishRight = right && !_pPrevRight;
        bool cannon = ArmCannonInput(up && !_pPrevUp, down && !_pPrevDown, left && !_pPrevLeft); // MatchArmCannon.cs
        if (_gun != null && !cannon)
        {
            if (left && !_pPrevLeft)
            {
                _primeGun = !_primeGun;
                _statusCountdown = 0;
            }
            if (up && !_pPrevUp)
            {
                if (_gun.Viewmodel.Driver != null) _gun.Fit *= 1.05f; // CampaignRenderer.PrimeGunPlace.cs
                else _gun.Scale *= 1.05f;
                _statusCountdown = 0;
            }
            if (down && !_pPrevDown)
            {
                if (_gun.Viewmodel.Driver != null) _gun.Fit /= 1.05f;
                else _gun.Scale /= 1.05f;
                _statusCountdown = 0;
            }
        }
        _pPrevUp = up; _pPrevDown = down; _pPrevLeft = left; _pPrevRight = right;
        DarkSamusFloatInput(pad); // DarkSamusFloatToggle.cs
        ZeroSuitInput(pad); // ZeroSuitToggle.cs
        TrooperSizeInput(pad); // TrooperSizeToggle.cs
        FlourishInput(pad, flourishRight); // FlourishToggle.cs
        BotStuckInput(pad); // BotStuckToggle.cs
        SandCrateInput(); // SandCrateToggle.cs
    }

    string PauseText()
    {
        string text = "PAUSED (Start to resume)";
        if (_gun != null)
        {
            text += $"\nFirst-person gun: {(_primeGun ? $"Prime ({System.IO.Path.GetFileName(_gunDir)}), size {(_gun.Viewmodel.Driver != null ? _gun.Fit : _gun.Scale):0.000}" : "MPH")}"
                + "  -- D-pad left: MPH / Prime gun, up/down: size";
        }
        text += ArmCannonPauseText(); // MatchArmCannon.cs
        text += DarkSamusFloatPauseText(); // DarkSamusFloatToggle.cs
        text += ZeroSuitPauseText(); // ZeroSuitToggle.cs
        text += TrooperSizePauseText(); // TrooperSizeToggle.cs
        text += FlourishPauseText(); // FlourishToggle.cs
        text += BotStuckPauseText(); // BotStuckToggle.cs
        text += SandCratePauseText(); // SandCrateToggle.cs
        return text;
    }

    void DrawItem(RenderItem item, Scene scene)
    {
        if (_gunActive && GunViewmodel.IsMphGunItem(scene, item, MphGunModel))
        {
            return; // drawn by the Prime gun instead
        }
        if (CannonHidesItem(scene, item)) return; // drawn by the body's arm cannon instead (MatchArmCannon.cs)
        if (FadingGunSkips(item)) return; // the fading gun's own pass (CampaignRenderer.FadingGun.cs)
        if (PickupOffscreen(item, scene)) return; // a pickup outside the view (CampaignRenderer.PickupCull.cs)
        if (OccHidden(item)) return; // behind the arena's walls (CampaignRenderer.OcclusionCull.cs)
        bool mesh = item.Type == RenderItemType.Mesh;
        if (!mesh && !IsQuadItem(item.Type))
        {
            return; // debug volumes: not drawn
        }
        // per-draw GL calls go through GlNative (straight to the driver), not GLES30's JNI -- see GlNative.cs
        // each uniform is sent only when it differs from what the program holds (CampaignRenderer.ItemUniforms.cs;
        // perfoff itemcache: every one sent for every item, as before 12-11)
        if (!PerfOff.ItemCache || _icProgram != _program) ItemUniformsReset();
        LightInfo light = item.LightInfo;
        Ic3(_icLight0Dir, ref _cLight0Dir, light.Light1Vector);
        Ic3(_icLight0Color, ref _cLight0Color, light.Light1Color);
        Ic3(_icLight1Dir, ref _cLight1Dir, light.Light2Vector);
        Ic3(_icLight1Color, ref _cLight1Color, light.Light2Color);
        if (item.MatrixStackCount > 0)
        {
            GlNative.UniformMatrix4(_icBones, item.MatrixStackCount, item.MatrixStack);
            _cBonesSet = false;
        }
        else
        {
            IcMatrix(_icBones, ref _cBones, ref _cBonesSet, item.Transform);
        }
        SmoothItemView(item, scene); // its entity carried on (CampaignSmoothFrames.cs)
        bool viewmodel = _vmProjOn && item.HostViewmodel;
        if (viewmodel) SetMatrix(U("u_projection"), _vmProj); // MPH's gun at the default FOV's framing (CampaignView.cs)
        IcMatrix(_icBillboard, ref _cBillboard, ref _cBillboardSet, item.BillboardMode == BillboardMode.Sphere ? scene.ViewInvRotMatrix
            : item.BillboardMode == BillboardMode.Cylinder ? scene.ViewInvRotYMatrix : Matrix4.Identity);
        // DoMaterial
        Ic1i(_icLit, ref _cLit, scene.RoomLighting && item.Lighting ? 1 : 0);
        Ic3(_icDiffuse, ref _cDiffuse, item.Diffuse);
        Ic3(_icAmbient, ref _cAmbient, item.Ambient);
        Ic3(_icSpecular, ref _cSpecular, item.Specular);
        Ic3(_icEmission, ref _cEmission, item.Emission);
        // a wireframe polygon (DS polygon alpha 0) draws its edges solid, whatever the material's alpha
        float matAlpha = _fadeGunAlpha >= 0 ? _fadeGunAlpha : item.Wireframe ? 1f : item.Alpha;
        if (_cAlpha != matAlpha)
        {
            _cAlpha = matAlpha;
            GlNative.Uniform1f(_icAlpha, matAlpha);
        }
        Ic1i(_icPolyMode, ref _cPolyMode, (int)item.PolygonMode);
        // DoTexture
        bool textured = item.HasTexture && BindTexture(item.TextureBindingId, scene);
        if (textured)
        {
            int sampler = ItemSampler((int)item.XRepeat * 3 + (int)item.YRepeat, _boundRamp); // TEXTURE FILTER (CampaignRenderer.TextureFilter.cs)
            GlNative.BindSampler(0, sampler);
            Ic1i(_icTexgen, ref _cTexgen, (int)item.TexgenMode);
            IcMatrix(_icTexMatrix, ref _cTexMatrix, ref _cTexMatrixSet, item.TexcoordMatrix);
        }
        Ic1i(_icTextured, ref _cTextured, textured ? 1 : 0);
        if (item.OverrideColor is Vector4 oc)
        {
            Ic1i(_icColorOn, ref _cColorOn, 1);
            Ic4(_icColor, ref _cColor, oc);
        }
        else
        {
            Ic1i(_icColorOn, ref _cColorOn, 0);
        }
        if (item.PaletteOverride is Vector4 po)
        {
            Ic1i(_icPaletteOn, ref _cPaletteOn, 1);
            Ic4(_icPalette, ref _cPalette, po);
        }
        else
        {
            Ic1i(_icPaletteOn, ref _cPaletteOn, 0);
        }
        if (item.CullingMode == CullingMode.Neither)
        {
            GlNative.Disable(CullFaceCap);
        }
        else
        {
            GlNative.Enable(CullFaceCap);
            GlNative.CullFace(item.CullingMode == CullingMode.Front ? GLES30.GlFront : GLES30.GlBack);
        }
        if (mesh)
        {
            GpuMesh? gpu = GetMesh(item.ListId, scene);
            if (gpu != null && gpu.Count > 0 && item.Wireframe)
            {
                DrawWireframe(gpu, item.ListId, scene);
            }
            else if (gpu != null && gpu.Count > 0)
            {
                GlNative.BindVertexArray(gpu.Vao);
                GlNative.DrawArrays(GLES30.GlTriangles, 0, gpu.Count);
            }
        }
        else
        {
            DrawQuad(item);
        }
        if (viewmodel) SetMatrix(U("u_projection"), scene.PerspectiveMatrix);
    }

    // the render items drawn from the frame's dynamic vertex buffer (UploadQuads) instead of a mesh. Multi-segment trails
    // (owner queue #13, 2026-10-04: the Shock Coil showed only its muzzle effect) were skipped until then: the Shock
    // Coil, charged Volt Driver and Battlehammer trails (BeamProjectileEntity TrailMulti) and the boost ball's trail
    // (PlayerDraw TrailStack)
    static bool IsQuadItem(RenderItemType type) => type is RenderItemType.Particle or RenderItemType.TrailSingle
        or RenderItemType.TrailMulti or RenderItemType.TrailStack;

    // particles: 4 corners (a GL quad = triangle fan); single and multi trails: a quad strip (= triangle strip); trail
    // stacks: separate quads, written as 2 triangles each
    void DrawQuad(RenderItem item)
    {
        if (!_quadIndex.TryGetValue(item, out (int First, int Count) q))
        {
            return;
        }
        int mode = item.Type == RenderItemType.Particle ? GLES30.GlTriangleFan
            : item.Type == RenderItemType.TrailStack ? GLES30.GlTriangles : GLES30.GlTriangleStrip;
        GlNative.BindVertexArray(_dynVao);
        GlNative.DrawArrays(mode, q.First, q.Count);
    }

    // Every particle / single-trail quad of the frame into the dynamic buffer in ONE upload, before the passes; DrawQuad
    // then draws each from its offset. DrawQuad used to rewrite that one small buffer before every quad, and each
    // translucent item is drawn three times (passes 3, 5, 6): ~250 rewrites a frame of a buffer the GPU still needed
    // during the 10-03 Slench fight's tear volleys (44-82 particles), when frames came 20-60 ms apart while the GL
    // thread's own work was 3-5 ms. The fresh store each frame (orphaning) never waits on the GPU either.
    void UploadQuads(IReadOnlyList<RenderItem> opaque, IReadOnlyList<RenderItem> decal, IReadOnlyList<RenderItem> trans)
    {
        _quadIndex.Clear();
        int n = 0, verts = 0;
        AddQuads(opaque, ref n, ref verts);
        AddQuads(decal, ref n, ref verts);
        AddQuads(trans, ref n, ref verts);
        _perfQuads = n;
        if (n == 0)
        {
            return;
        }
        GlNative.BindBuffer(GLES30.GlArrayBuffer, _dynVbo);
        GLES30.GlBufferData(GLES30.GlArrayBuffer, _quadVerts.Length * 4, null, GLES30.GlDynamicDraw);
        GlNative.BufferSubData(GLES30.GlArrayBuffer, _quadVerts, verts * DsDisplayList.Stride);
    }

    void AddQuads(IReadOnlyList<RenderItem> list, ref int n, ref int verts)
    {
        for (int i = 0; i < list.Count; i++)
        {
            RenderItem item = list[i];
            if (!IsQuadItem(item.Type) || _quadIndex.ContainsKey(item))
            {
                continue;
            }
            int first = verts;
            // Points = (texcoord, position) pairs, as MphRead's Renderer reads them (RenderParticle / RenderTrailSingle /
            // RenderTrailMulti / RenderTrailStack); a trail stack's texcoord z is its matrix in the item's MatrixStack
            if (item.Type == RenderItemType.TrailMulti)
            {
                int count = Math.Min(item.ItemCount, item.Points.Length) / 2;
                if (count < 2)
                {
                    continue;
                }
                for (int v = 0; v < count; v++)
                {
                    PutQuadVertex(ref verts, item, v, scale: false, mtx: false);
                }
            }
            else if (item.Type == RenderItemType.TrailStack)
            {
                int quads = Math.Min(item.ItemCount, item.Points.Length / 8);
                for (int k = 0; k < quads; k++)
                {
                    // GL_QUADS v0 v1 v2 v3 -> triangles v0 v1 v2, v0 v2 v3
                    PutQuadVertex(ref verts, item, k * 4, scale: false, mtx: true);
                    PutQuadVertex(ref verts, item, k * 4 + 1, scale: false, mtx: true);
                    PutQuadVertex(ref verts, item, k * 4 + 2, scale: false, mtx: true);
                    PutQuadVertex(ref verts, item, k * 4, scale: false, mtx: true);
                    PutQuadVertex(ref verts, item, k * 4 + 2, scale: false, mtx: true);
                    PutQuadVertex(ref verts, item, k * 4 + 3, scale: false, mtx: true);
                }
            }
            else if (item.Points.Length >= 8)
            {
                // particles: 4 corners (a GL quad); single trails: a 4-vertex quad strip (= triangle strip)
                bool particle = item.Type == RenderItemType.Particle;
                for (int v = 0; v < 4; v++)
                {
                    PutQuadVertex(ref verts, item, v, scale: particle, mtx: false);
                }
            }
            if (verts > first)
            {
                _quadIndex[item] = (first, verts - first);
                n++;
            }
        }
    }

    // vertex v of the item: its texcoord (scaled by the material's S/T for particles, as RenderParticle) and position
    void PutQuadVertex(ref int verts, RenderItem item, int v, bool scale, bool mtx)
    {
        while ((verts + 1) * DsDisplayList.Stride > _quadVerts.Length)
        {
            Array.Resize(ref _quadVerts, _quadVerts.Length * 2);
        }
        Vector3 tc = item.Points[v * 2];
        Vector3 pos = item.Points[v * 2 + 1];
        int o = verts++ * DsDisplayList.Stride;
        _quadVerts[o] = pos.X; _quadVerts[o + 1] = pos.Y; _quadVerts[o + 2] = pos.Z;
        _quadVerts[o + 3] = 0; _quadVerts[o + 4] = 0; _quadVerts[o + 5] = 1;
        _quadVerts[o + 6] = 1; _quadVerts[o + 7] = 1; _quadVerts[o + 8] = 1; _quadVerts[o + 9] = DsDisplayList.MaterialColor;
        _quadVerts[o + 10] = scale ? tc.X * item.ScaleS : tc.X;
        _quadVerts[o + 11] = scale ? tc.Y * item.ScaleT : tc.Y;
        _quadVerts[o + 12] = mtx ? tc.Z : 0;
    }

    // GPU time per frame (GL_EXT_disjoint_timer_query: TIME_ELAPSED queries over the frame's drawing). MPHGpu logs each
    // frame the GPU itself took over 12 ms to draw, with that frame's particle quads and draw items: tells a GPU-bound
    // frame from one the GL thread or the driver held up. Results come back a few frames later.
    // 10-03 (session 10): a frame over 20 ms also logs what it drew (models per pass), the player's form and the boss.
    // GpuSplitTiming times every other frame in segments, one query each, back to back (clear, opaque, decal, stencil
    // mark, depth rebuild, translucent behind / in front, HD suit see-through + view warp, HUD + menus; 10 s averages of
    // split vs whole frames): it found the Slench waves (opaque + depth rebuild = the HD body, see UpdateBodyCut), but on
    // the Odin's Adreno it costs ~2.5 ms a frame by itself and one near-empty segment often reads back wrapped (~4295
    // ms, dropped), so it's off unless a GPU question needs it again: launch arg gpusplit 1 turns it on, gpulogms <ms> sets
    // the log line's threshold (12 ms), both dev only (MatchReplayBench.ConfigureBench)
    bool _gpuSplitTiming;
    double _gpuLogMs = 12;
    const int TimeElapsedExt = 0x88BF, QueryResult = 0x8866, QueryResultAvailable = 0x8867, GpuDisjointExt = 0x8FBB;
    const int GpuSlots = 8, GpuSegs = 9, GpuSegClear = 0, GpuSegOpaque = 1, GpuSegDecal = 2, GpuSegStencil = 3,
        GpuSegDepth = 4, GpuSegBehind = 5, GpuSegFront = 6, GpuSegSuit = 7, GpuSegHud = 8, GpuDrawnMax = 1024;
    static readonly string[] GpuSegNames = { "clear", "opaque", "decal", "stencil", "depth", "behind", "front", "suit/warp", "hud" };
    readonly int[] _gpuQ = new int[GpuSlots * GpuSegs], _gpuQuads = new int[GpuSlots], _gpuItems = new int[GpuSlots],
        _gpuRoom = new int[GpuSlots], _gpuSegUsed = new int[GpuSlots];
    readonly bool[] _gpuSplitSlot = new bool[GpuSlots];
    readonly long[] _gpuFrame = new long[GpuSlots];
    readonly double[] _gpuSegMs = new double[GpuSegs];
    // per slot: the drawn items' mesh list ids, opaque then decal then translucent (-1 - type for a non-mesh item)
    readonly int[][] _gpuDrawn = NewGpuDrawn();
    readonly int[] _gpuDrawnO = new int[GpuSlots], _gpuDrawnD = new int[GpuSlots], _gpuDrawnT = new int[GpuSlots];
    readonly int[] _gpuTmp = new int[1];
    int _gpuHead, _gpuCount, _gpuLogSecond, _gpuLogLines, _perfQuads, _perfItems, _gpuSlot, _gpuAvgWindow = -1;
    int _gpuWholeN, _gpuSplitN;
    double _gpuWholeSum, _gpuSplitSum;
    bool _gpuTimer, _gpuBegun, _gpuSplit, _gpuSplitNext, _gpuDisjointFlag;

    static int[][] NewGpuDrawn()
    {
        var a = new int[GpuSlots][];
        for (int i = 0; i < a.Length; i++)
        {
            a[i] = new int[GpuDrawnMax];
        }
        return a;
    }

    void GpuTimerInit()
    {
        _gpuTimer = _gpuBegun = false;
        _gpuHead = _gpuCount = 0;
        string ext = GLES30.GlGetString(GLES30.GlExtensions) ?? "";
        // desktop GL (the Windows host): ARB_timer_query (core since 3.3), the same queries without a disjoint flag
        _gpuDisjointFlag = ext.Contains("GL_EXT_disjoint_timer_query");
        if (!_gpuDisjointFlag && !ext.Contains("GL_ARB_timer_query"))
        {
            Log.Info("MPHGpu", "no GL_EXT_disjoint_timer_query: GPU frame times not logged");
            return;
        }
        GLES30.GlGenQueries(_gpuQ.Length, _gpuQ, 0);
        _gpuTimer = true;
    }

    void GpuTimerBegin()
    {
        _perfQuads = _perfItems = 0;
        _gpuBegun = _gpuTimer && _gpuCount < GpuSlots;
        if (_gpuBegun)
        {
            _gpuSlot = (_gpuHead + _gpuCount) % GpuSlots;
            _gpuSplit = _gpuSplitTiming && _gpuSplitNext;
            _gpuSplitNext = !_gpuSplitNext;
            _gpuSplitSlot[_gpuSlot] = _gpuSplit;
            _gpuSegUsed[_gpuSlot] = 1 << GpuSegClear;
            _gpuDrawnO[_gpuSlot] = _gpuDrawnD[_gpuSlot] = _gpuDrawnT[_gpuSlot] = 0;
            GLES30.GlBeginQuery(TimeElapsedExt, _gpuQ[_gpuSlot * GpuSegs + GpuSegClear]);
        }
    }

    // a pass boundary in Render: on a split frame, ends the running segment's query and starts segment seg's
    void GpuMark(int seg)
    {
        CpuMark(CpuSegSetup + seg); // dev cpusplit (CampaignRenderer.CpuSplit.cs)
        if (!_gpuBegun || !_gpuSplit)
        {
            return;
        }
        GLES30.GlEndQuery(TimeElapsedExt);
        GLES30.GlBeginQuery(TimeElapsedExt, _gpuQ[_gpuSlot * GpuSegs + seg]);
        _gpuSegUsed[_gpuSlot] |= 1 << seg;
    }

    // what this frame draws (Render, once the lists are known): only list ids, the names are looked up when it's logged
    void GpuNoteDrawn(IReadOnlyList<RenderItem> opaque, IReadOnlyList<RenderItem> decal, IReadOnlyList<RenderItem> trans)
    {
        if (!_gpuBegun)
        {
            return;
        }
        int[] ids = _gpuDrawn[_gpuSlot];
        int n = NoteDrawn(ids, 0, opaque);
        _gpuDrawnO[_gpuSlot] = n;
        n = NoteDrawn(ids, n, decal);
        _gpuDrawnD[_gpuSlot] = n;
        _gpuDrawnT[_gpuSlot] = NoteDrawn(ids, n, trans);
    }

    static int NoteDrawn(int[] ids, int n, IReadOnlyList<RenderItem> items)
    {
        for (int i = 0; i < items.Count && n < ids.Length; i++)
        {
            RenderItem it = items[i];
            ids[n++] = it.Type == RenderItemType.Mesh ? it.ListId : -1 - (int)it.Type;
        }
        return n;
    }

    void GpuTimerEnd()
    {
        if (_gpuBegun)
        {
            GLES30.GlEndQuery(TimeElapsedExt);
            int slot = _gpuSlot;
            _gpuFrame[slot] = _frame;
            _gpuQuads[slot] = _perfQuads;
            _gpuItems[slot] = _perfItems;
            _gpuRoom[slot] = _host?.RoomId ?? -1;
            _gpuCount++;
            _gpuBegun = false;
        }
        while (_gpuCount > 0)
        {
            int slot = _gpuHead;
            int used = _gpuSegUsed[slot];
            bool ready = true;
            for (int s = 0; s < GpuSegs && ready; s++)
            {
                if ((used & (1 << s)) != 0)
                {
                    GLES30.GlGetQueryObjectuiv(_gpuQ[slot * GpuSegs + s], QueryResultAvailable, _gpuTmp, 0);
                    ready = _gpuTmp[0] != 0;
                }
            }
            if (!ready)
            {
                break;
            }
            double ms = 0;
            for (int s = 0; s < GpuSegs; s++)
            {
                _gpuSegMs[s] = 0;
                if ((used & (1 << s)) != 0)
                {
                    GLES30.GlGetQueryObjectuiv(_gpuQ[slot * GpuSegs + s], QueryResult, _gpuTmp, 0);
                    _gpuSegMs[s] = (uint)_gpuTmp[0] / 1e6;
                    if (_gpuSegMs[s] > 1000)
                    {
                        _gpuSegMs[s] = 0; // a wrapped (negative) reading of a near-empty segment
                    }
                    ms += _gpuSegMs[s];
                }
            }
            _gpuHead = (_gpuHead + 1) % GpuSlots;
            _gpuCount--;
            _gpuTmp[0] = 0;
            if (_gpuDisjointFlag) GLES30.GlGetIntegerv(GpuDisjointExt, _gpuTmp, 0);
            if (_gpuTmp[0] != 0)
            {
                continue; // disjoint: a GPU clock change made the time meaningless
            }
            bool split = _gpuSplitSlot[slot];
            GpuAverage(split, ms);
            if (!split)
            {
                _paceGpuSum += ms;
                _paceGpuN++;
                _paceGpuMax = Math.Max(_paceGpuMax, ms);
            }
            if (ms <= _gpuLogMs)
            {
                continue;
            }
            int second = (int)_clock.Elapsed.TotalSeconds;
            if (second != _gpuLogSecond)
            {
                _gpuLogSecond = second;
                _gpuLogLines = 0;
            }
            if (++_gpuLogLines <= 20)
            {
                string how = split ? $" ({GpuSplitText()})" : " (whole)";
                Log.Info("MPHGpu", $"frame {_gpuFrame[slot]} room {_gpuRoom[slot]}: GPU {ms:0.0} ms{how}, {_gpuQuads[slot]} particle quads, {_gpuItems[slot]} items"
                    + (_gpuSplitTiming && _host?.Scene is Scene sc ? $", camera {sc.CameraPosition.X:0.0} {sc.CameraPosition.Y:0.0} {sc.CameraPosition.Z:0.0}"
                        + (_host.Player.IsAltForm ? " ball" : "") : ""));
                if (ms > Math.Max(20, _gpuLogMs))
                {
                    Log.Info("MPHGpu", $"  frame {_gpuFrame[slot]} drew: {GpuDrawnText(slot)}");
                }
            }
        }
    }

    // every 10 s: the average GPU frame time of whole-timed vs split-timed frames (what splitting costs by itself)
    void GpuAverage(bool split, double ms)
    {
        if (split)
        {
            _gpuSplitSum += ms;
            _gpuSplitN++;
        }
        else
        {
            _gpuWholeSum += ms;
            _gpuWholeN++;
        }
        int window = (int)(_clock.Elapsed.TotalSeconds / 10);
        if (window == _gpuAvgWindow)
        {
            return;
        }
        if (_gpuAvgWindow >= 0 && _gpuWholeN > 0 && _gpuSplitN > 0)
        {
            Log.Info("MPHGpu", $"10 s average room {_host?.RoomId ?? -1}: GPU {_gpuWholeSum / _gpuWholeN:0.00} ms whole-timed "
                + $"({_gpuWholeN} frames), {_gpuSplitSum / _gpuSplitN:0.00} ms split-timed ({_gpuSplitN})");
        }
        _gpuAvgWindow = window;
        _gpuWholeSum = _gpuSplitSum = 0;
        _gpuWholeN = _gpuSplitN = 0;
    }

    string GpuSplitText()
    {
        var sb = new System.Text.StringBuilder();
        for (int s = 0; s < GpuSegs; s++)
        {
            if (_gpuSegMs[s] >= 0.05)
            {
                sb.Append(sb.Length > 0 ? ", " : "").Append(GpuSegNames[s]).Append(' ').Append(_gpuSegMs[s].ToString("0.0"));
            }
        }
        return sb.ToString();
    }

    // a slow frame's context: the player's form, the boss (state, distance from the camera), the models drawn per pass
    string GpuDrawnText(int slot)
    {
        var sb = new System.Text.StringBuilder();
        Scene? scene = _host?.Scene;
        if (_host != null && scene != null)
        {
            PlayerEntity p = _host.Player;
            sb.Append(p.IsAltForm ? "ball" : "biped");
            if (p.Flags2.TestFlag(PlayerFlags2.DrawnThirdPerson))
            {
                sb.Append(" (third person)");
            }
            foreach (EntityBase e in scene.Entities)
            {
                if (e is MphRead.Entities.Enemies.Enemy41Entity || e is MphRead.Entities.Enemies.Enemy19Entity)
                {
                    sb.Append($", {(e is MphRead.Entities.Enemies.Enemy41Entity ? "Slench" : "Cretaphid")} {BossState(e)} "
                        + $"{Vector3.Distance(e.Position, scene.CameraPosition):0.0} from the camera");
                    break;
                }
            }
        }
        int[] ids = _gpuDrawn[slot];
        GpuDrawnPass(sb, "opaque", ids, 0, _gpuDrawnO[slot], scene);
        GpuDrawnPass(sb, "decal", ids, _gpuDrawnO[slot], _gpuDrawnD[slot], scene);
        GpuDrawnPass(sb, "translucent", ids, _gpuDrawnD[slot], _gpuDrawnT[slot], scene);
        return sb.ToString();
    }

    static void GpuDrawnPass(System.Text.StringBuilder sb, string pass, int[] ids, int from, int to, Scene? scene)
    {
        if (to <= from)
        {
            return;
        }
        var counts = new Dictionary<string, int>();
        for (int i = from; i < to; i++)
        {
            int id = ids[i];
            string name = id < 0 ? ((RenderItemType)(-1 - id)).ToString()
                : scene != null && id <= scene.HostMeshes.Count ? scene.HostMeshes[id - 1].Model.Name : "mesh?";
            counts[name] = counts.GetValueOrDefault(name) + 1;
        }
        var list = new List<KeyValuePair<string, int>>(counts);
        list.Sort((a, b) => b.Value.CompareTo(a.Value));
        sb.Append("; ").Append(pass).Append(' ').Append(to - from).Append(':');
        for (int i = 0; i < list.Count && i < 10; i++)
        {
            sb.Append(' ').Append(list[i].Key).Append(" x").Append(list[i].Value);
        }
    }

    static string BossState(EntityBase boss)
    {
        var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
        for (Type? t = boss.GetType(); t != null; t = t.BaseType)
        {
            System.Reflection.FieldInfo? f = t.GetField("_state1", flags);
            if (f != null)
            {
                object? v = f.GetValue(boss);
                return boss is MphRead.Entities.Enemies.Enemy41Entity && v is byte b
                    ? ((MphRead.Entities.Enemies.SlenchState)b).ToString() : $"state {v}";
            }
        }
        return "";
    }

    // a mesh whose material is wireframe (MPH's Material.Wireframe = the DS's polygon alpha 0: only the edges are drawn,
    // e.g. First Hunt's Regulator tunnel), as lines about one DS pixel wide at this screen's height
    float _lineWidthMax;

    void DrawWireframe(GpuMesh gpu, int listId, Scene scene)
    {
        if (gpu.LineCount < 0)
        {
            (Model model, Mesh m, bool isRoom) = scene.HostMeshes[listId - 1];
            float[] verts = DsDisplayList.Decode(model, m, isRoom, edges: true);
            gpu.LineCount = verts.Length / DsDisplayList.Stride;
            if (gpu.LineCount > 0)
            {
                var ids = new int[1];
                GLES30.GlGenVertexArrays(1, ids, 0); gpu.LineVao = ids[0];
                GLES30.GlGenBuffers(1, ids, 0); gpu.LineVbo = ids[0];
                GLES30.GlBindVertexArray(gpu.LineVao);
                GLES30.GlBindBuffer(GLES30.GlArrayBuffer, gpu.LineVbo);
                GLES30.GlBufferData(GLES30.GlArrayBuffer, verts.Length * 4, verts, GLES30.GlStaticDraw);
                SetAttribs();
            }
        }
        if (gpu.LineCount <= 0) return;
        if (_lineWidthMax == 0)
        {
            var range = new float[2];
            GLES30.GlGetFloatv(GLES30.GlAliasedLineWidthRange, range, 0);
            _lineWidthMax = Math.Max(1, range[1]);
        }
        GLES30.GlLineWidth(Math.Clamp(_height * SceneLineScale / 192f, 1, _lineWidthMax)); // RENDER SCALE: 1 at 100%
        GlNative.BindVertexArray(gpu.LineVao);
        GlNative.DrawArrays(GLES30.GlLines, 0, gpu.LineCount);
        GLES30.GlLineWidth(1);
    }

    GpuMesh? GetMesh(int listId, Scene scene)
    {
        if (_meshes.TryGetValue(listId, out GpuMesh? gpu))
        {
            gpu.LastUsed = _frame;
            return gpu;
        }
        if (listId < 1 || listId > scene.HostMeshes.Count)
        {
            return null;
        }
        long upload = Stopwatch.GetTimestamp();
        (Model model, Mesh m, bool isRoom) = scene.HostMeshes[listId - 1];
        float[] verts = TakeAhead(listId, scene) ?? TakePredecoded(model, m, isRoom) ?? DsDisplayList.Decode(model, m, isRoom); // decoded ahead on a worker (CampaignRenderer.RoomWarm.cs)
        gpu = new GpuMesh { Count = verts.Length / DsDisplayList.Stride, LastUsed = _frame };
        if (gpu.Count > 0)
        {
            var ids = new int[1];
            GLES30.GlGenVertexArrays(1, ids, 0); gpu.Vao = ids[0];
            GLES30.GlGenBuffers(1, ids, 0); gpu.Vbo = ids[0];
            GLES30.GlBindVertexArray(gpu.Vao);
            GLES30.GlBindBuffer(GLES30.GlArrayBuffer, gpu.Vbo);
            GLES30.GlBufferData(GLES30.GlArrayBuffer, verts.Length * 4, verts, GLES30.GlStaticDraw);
            SetAttribs();
        }
        _meshes[listId] = gpu;
        _perfMeshN++;
        _perfMeshMs += Stopwatch.GetElapsedTime(upload).TotalMilliseconds;
        return gpu;
    }

    // Owner queue #37b (2026-10-04): the room's first draw after a movie uploaded everything in view in one frame (CA
    // landing skip on the Odin: 114 meshes + 31 textures, 27 ms; 79 + 31 more when the landing camseq cut in). While a
    // movie is up the GL thread only draws the movie (~1 ms a frame), so the scene's registered meshes (the room's parts
    // first) and textures go up then, MovieWarmMs a frame; whatever isn't reached still uploads on its first draw.
    const double MovieWarmMs = 4;
    const double FhWarmMs = 1.5;
    Scene? _warmScene;
    int _warmPhase, _warmIndex, _warmMeshesDone, _warmTexCount = -1, _warmMeshN, _warmTexN, _warmFrames;
    double _warmMs;

    // true once everything registered is up. firstFree: the budget starts after the first item, as RoomWarmGl's: a frame's
    // first upload can absorb the driver's frames-in-flight wait (16 ms on the PC), which then left one texture a frame
    bool WarmSceneGl(Scene scene, double budgetMs = MovieWarmMs, bool firstFree = false)
    {
        if (scene != _warmScene)
        {
            _warmScene = scene;
            _warmPhase = _warmIndex = _warmMeshesDone = 0;
            _warmTexCount = -1;
        }
        IReadOnlyList<(Model Model, Mesh Mesh, bool IsRoom)> meshes = scene.HostMeshes;
        if (_warmPhase == 2 && _warmMeshesDone == meshes.Count && _warmTexCount == scene.HostTextures.Count)
        {
            return true; // all up, nothing registered since
        }
        long start = Stopwatch.GetTimestamp();
        long budgetStart = firstFree ? 0 : start;
        bool Spent() => budgetStart != 0 && Stopwatch.GetElapsedTime(budgetStart).TotalMilliseconds >= budgetMs;
        try
        {
            if (_warmPhase == 2 && _warmMeshesDone != meshes.Count)
            {
                // meshes registered since (a room load): scan again, the ones already up are skipped
                _warmPhase = _warmIndex = 0;
            }
            // phase 0: the room's parts, 1: every other mesh (list ids are 1-based), 2: textures
            while (_warmPhase < 2 && !Spent())
            {
                if (_warmIndex >= meshes.Count)
                {
                    _warmPhase++;
                    _warmIndex = 0;
                    _warmMeshesDone = meshes.Count;
                    continue;
                }
                int id = ++_warmIndex;
                if (meshes[id - 1].IsRoom == (_warmPhase == 0) && !_meshes.ContainsKey(id))
                {
                    GetMesh(id, scene);
                    _warmMeshN++;
                    if (budgetStart == 0) budgetStart = Stopwatch.GetTimestamp();
                }
            }
            if (_warmPhase == 2 && !Spent())
            {
                bool done = true;
                foreach (KeyValuePair<int, Scene.HostTexture> kv in scene.HostTextures)
                {
                    if (kv.Value.Width != 0 && (!_textures.TryGetValue(kv.Key, out GpuTexture? tex) || tex.Version != kv.Value.Version))
                    {
                        if (Spent())
                        {
                            done = false;
                            break;
                        }
                        BindTexture(kv.Key, scene);
                        _warmTexN++;
                        if (budgetStart == 0) budgetStart = Stopwatch.GetTimestamp();
                    }
                }
                _warmTexCount = done ? scene.HostTextures.Count : -1;
            }
        }
        catch (InvalidOperationException)
        {
            // the textures changed under the scan (a room load's worker): carry on next frame
        }
        GLES30.GlBindVertexArray(0);
        GLES30.GlBindBuffer(GLES30.GlArrayBuffer, 0);
        GlNative.BindTexture(GLES30.GlTexture2d, 0);
        _warmMs += Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        _warmFrames++;
        return false;
    }

    // the first frame without a movie: how far the warm-up got (MPHPerf)
    void EndWarmSceneGl()
    {
        if (_warmFrames == 0)
        {
            return;
        }
        Scene? scene = _warmScene;
        Log.Info("MPHPerf", $"movie warm-up: {_warmMeshN} meshes + {_warmTexN} textures uploaded in {_warmMs:0} ms over {_warmFrames} "
            + $"frames; {(_warmPhase == 2 && _warmTexCount >= 0 ? "all" : "NOT all")} of the scene's {scene?.HostMeshes.Count} meshes / "
            + $"{scene?.HostTextures.Count} textures up");
        _warmMeshN = _warmTexN = _warmFrames = 0;
        _warmMs = 0;
    }

    bool BindTexture(int bindingId, Scene scene, int unit = 0)
    {
        if (!scene.HostTextures.TryGetValue(bindingId, out Scene.HostTexture? src) || src.Width == 0)
        {
            return false;
        }
        if (!_textures.TryGetValue(bindingId, out GpuTexture? tex))
        {
            var ids = new int[1];
            GLES30.GlGenTextures(1, ids, 0);
            _textures[bindingId] = tex = new GpuTexture { Tex = ids[0], Version = -1 };
        }
        GlNative.ActiveTexture(unit == 0 ? GLES30.GlTexture0 : GLES30.GlTexture1);
        GlNative.BindTexture(GLES30.GlTexture2d, tex.Tex);
        if (tex.Version != src.Version)
        {
            long upload = Stopwatch.GetTimestamp();
            UploadPixels(src.Pixels, src.Width, src.Height);
            tex.Ramp = HasAlphaRamp(src.Pixels, src.Width * src.Height); // TEXTURE FILTER (CampaignRenderer.TextureFilter.cs)
            tex.Version = src.Version;
            _perfTexN++;
            _perfTexMs += Stopwatch.GetElapsedTime(upload).TotalMilliseconds;
        }
        if (unit != 0) GlNative.ActiveTexture(GLES30.GlTexture0); // (unit 0 is already the active one)
        tex.LastUsed = _frame;
        if (unit == 0) _boundRamp = tex.Ramp;
        return true;
    }

    int _evictRoom = -1;
    long _roomEnteredFrame;

    // drop GPU copies of rooms left behind: anything not drawn since the current room was entered, after 2400 frames.
    // Anything the current room has drawn stays: the old rule (not drawn for 2400 frames, only 20 s at 120 Hz) also
    // dropped out-of-view room parts, enemies between waves, rarely used effects..., and each came back with a
    // display-list decode + upload on the GL thread mid-fight -- a several-frame hitch (2026-09-30)
    void Evict()
    {
        long cutoff = Math.Min(_frame - 2400, _roomEnteredFrame);
        var dead = new List<int>();
        foreach (var kv in _meshes)
        {
            if (kv.Value.LastUsed < cutoff)
            {
                dead.Add(kv.Key);
            }
        }
        foreach (int id in dead)
        {
            GpuMesh m = _meshes[id];
            if (m.Vbo != 0)
            {
                GLES30.GlDeleteBuffers(1, new[] { m.Vbo }, 0);
                GLES30.GlDeleteVertexArrays(1, new[] { m.Vao }, 0);
            }
            if (m.LineVbo != 0)
            {
                GLES30.GlDeleteBuffers(1, new[] { m.LineVbo }, 0);
                GLES30.GlDeleteVertexArrays(1, new[] { m.LineVao }, 0);
            }
            _meshes.Remove(id);
        }
        dead.Clear();
        foreach (var kv in _textures)
        {
            if (kv.Value.LastUsed < cutoff)
            {
                dead.Add(kv.Key);
            }
        }
        foreach (int id in dead)
        {
            GLES30.GlDeleteTextures(1, new[] { _textures[id].Tex }, 0);
            _textures.Remove(id);
        }
    }

    void SetMatrix(int location, Matrix4 m)
    {
        // OpenTK's memory layout, uploaded untransposed -- exactly as MphRead does with GL.UniformMatrix4
        _mtx[0] = m.M11; _mtx[1] = m.M12; _mtx[2] = m.M13; _mtx[3] = m.M14;
        _mtx[4] = m.M21; _mtx[5] = m.M22; _mtx[6] = m.M23; _mtx[7] = m.M24;
        _mtx[8] = m.M31; _mtx[9] = m.M32; _mtx[10] = m.M33; _mtx[11] = m.M34;
        _mtx[12] = m.M41; _mtx[13] = m.M42; _mtx[14] = m.M43; _mtx[15] = m.M44;
        GlNative.UniformMatrix4(location, 1, _mtx);
    }

    // games made by CampaignLaunch.Create whose Shutdown hasn't run: their scene still holds MphRead (one scene at a time),
    // so the menus' arena background doesn't start loading until this is 0 (FrontendRenderer.StepArenaBackdrop)
    static int s_gamesOpen;
    public static bool GameOpen => System.Threading.Volatile.Read(ref s_gamesOpen) > 0;
    bool _countedAsGame, _shutDown;

    internal void CountAsGame()
    {
        if (_countedAsGame) return;
        _countedAsGame = true;
        System.Threading.Interlocked.Increment(ref s_gamesOpen);
    }

    // once (Android's CampaignActivity calls it as it pauses to finish, so the scene is gone before the menus come
    // back, and again from OnDestroy)
    public void Shutdown()
    {
        if (_shutDown) return;
        _shutDown = true;
        try { ShutdownOnce(); }
        finally
        {
            if (_countedAsGame) System.Threading.Interlocked.Decrement(ref s_gamesOpen);
        }
    }

    void ShutdownOnce()
    {
        ExportAbort("left"); // MatchReplay.Export.cs
        EndReplay(complete: false); // MatchReplay.cs: a match left early keeps its recording, marked incomplete
        WaitForWorkerRoom(); // (a room still loading sends the mods its events: it ends before they go)
        MphRecomp.Mods.LiveMods.Detach(); // the game's mods stop and keep their saved values (CampaignLaunch.Create)
        StopMovie();
        DropLanding(); // a landing's room nobody took over (CampaignRenderer.Landing.cs)
        ResetViewHooks(); // CampaignView.cs
        KeepBodiesForNextMatch(); // RetroBodyKeep.cs: the native bodies back for the next match (owner 12-19)
        try
        {
            _host?.Dispose();
        }
        catch (Exception ex)
        {
            Log.Warn("MPHCampaign", "shutdown: " + ex.Message);
        }
        _host = null;
    }

    static int Link(string vs, string fs)
    {
        int p = GLES30.GlCreateProgram();
        GLES30.GlAttachShader(p, Compile(GLES30.GlVertexShader, vs));
        GLES30.GlAttachShader(p, Compile(GLES30.GlFragmentShader, fs));
        GLES30.GlLinkProgram(p);
        var st = new int[1];
        GLES30.GlGetProgramiv(p, GLES30.GlLinkStatus, st, 0);
        if (st[0] == 0)
        {
            Log.Error("MPHCampaign", "link: " + GLES30.GlGetProgramInfoLog(p));
        }
        return p;
    }

    static int Compile(int type, string src)
    {
        int s = GLES30.GlCreateShader(type);
        GLES30.GlShaderSource(s, src);
        GLES30.GlCompileShader(s);
        var st = new int[1];
        GLES30.GlGetShaderiv(s, GLES30.GlCompileStatus, st, 0);
        if (st[0] == 0)
        {
            Log.Error("MPHCampaign", "compile: " + GLES30.GlGetShaderInfoLog(s));
        }
        return s;
    }

    const string HudVertexShader = @"#version 300 es
layout(location = 0) in vec2 a_pos;
layout(location = 1) in vec2 a_uv;
out vec2 v_uv;
void main()
{
    v_uv = a_uv;
    gl_Position = vec4(a_pos, 0.0, 1.0);
}
";

    const string HudFragmentShader = @"#version 300 es
precision highp float;
uniform sampler2D tex;
uniform sampler2D mask;
uniform bool use_mask;
uniform float alpha;
uniform float view_width;
uniform float view_height;
uniform vec4 fade_color;
in vec2 v_uv;
out vec4 frag;
void main()
{
    if (fade_color.a > 0.0) {
        frag = fade_color;
        return;
    }
    vec4 c = texture(tex, v_uv);
    if (use_mask) {
        float maskY = gl_FragCoord.y + (view_width - view_height) / 2.0;
        vec2 maskTexcoord = vec2(gl_FragCoord.x / view_width, 1.0 - maskY / view_width);
        if (texture(mask, maskTexcoord).a > 0.0) {
            c.a = 0.0;
        }
    }
    c.a *= alpha;
    frag = c;
}
";
}
