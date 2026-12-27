using MphRead;
using MphRecomp.Config;

namespace MphRecomp.App;

internal sealed partial class CampaignRenderer
{
    // For a host with a keyboard and mouse: true while the player is in the game itself (the mouse aims, the keys play;
    // dialogs included), false while one of the game's screens has the input (the pause menu, the gun-adjust pause,
    // the map, the ship's screens, a cutscene), where the pointer clicks and the keys navigate.
    public bool InGameplay => _host != null && _error == null && !ShipOpen && !MapOpen && !MovieShowing && !PauseMenuOpen && !_paused;

    // The campaign or match screen the launch args ask for. filesDir: the extracted ROM (MphRead's working directory);
    // dataDir: the player's own files (recomp_settings.json, saves/, mods/, and the dev builds' guns/ and hd/). The host
    // then wires what is its own: StatusSink, ShipSink (the centred text panel), ExitSink, the pause menu's Credits /
    // ShareCrashLog / DevTools, and input. Launch args (Android: intent extras; dev shortcuts in brackets):
    //   room       the room to start in (UNIT2_LAND: the Celestial Archives landing site)
    //   hunter     play as another hunter (MphRead supports it; Features.AlternateHunters1P adds what they need)
    //   character/skin  an app character on that hunter's rig and its skin (trooper on Weavel: CampaignHost.Start)
    //   save/slot  continue a save file / the file a new game saves to (the front end's files A/B/C = 1/2/3)
    //   gun        [mp1 / none] the first-person gun from <data>/guns/<id>; default: RECOMP SETTINGS' suit
    //   layout     [reference] the first on-device control layout; default: Prime-style
    //   loadout    [all] every weapon, nothing saved (dev "Boss fights"); boss [down] (dev "Escape tests")
    //   escape     [1] start with the escape running (dev "Escape at the ship"); helpers [off] no other-hunter helpers;
    //   shipmenu   [1] start in the in-ship menu; movies [off]; view [wide|ds|prime|panini]
    //   match / arena / bots / botlevel / time / points, or net host|client: a multiplayer match (MatchSession.cs)
    public static CampaignRenderer Create(string filesDir, string dataDir, LaunchArgs args)
    {
        MenuArenaBackdrop.DropEarly(); // (an arena background begun for the menus that never took it: this game's now)
        MenuArenaBackdrop.DropAhead();
        string room = args.Get("room") ?? "UNIT2_LAND";
        FramePacing.Off = args.Get("pacedclock") == "0"; // dev: the real clock, for ON vs OFF runs (FramePacing.cs)
        // dev: the decal pass's pull, "factor,units" (MphRead LayeredDraw.BeginDecal)
        if (!MphRecomp.Config.RecompSettings.PublicBuild && args.Get("decaloffset")?.Split(',') is { Length: 2 } dof)
        {
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            MphRead.Rendering.LayeredDraw<MphRead.RenderItem>.DecalOffsetFactor = float.Parse(dof[0], inv);
            MphRead.Rendering.LayeredDraw<MphRead.RenderItem>.DecalOffsetUnits = float.Parse(dof[1], inv);
        }
        // dev: see-through decals drawn the old way (Scene.UpdateMaterial, Renderer.cs), for an A/B look
        MphRead.Scene.SeeThroughDecalFixOff = !MphRecomp.Config.RecompSettings.PublicBuild && args.Get("decalfix") == "off";
        // dev: skip a draw phase, "decal" or "trans" (LayeredDraw.DevSkip)
        MphRead.Rendering.LayeredDraw<MphRead.RenderItem>.DevSkip = MphRecomp.Config.RecompSettings.PublicBuild ? null : args.Get("layerskip");
        // dev: a perf saving turned off for the run, for ON/OFF checks (PerfOff, CampaignRenderer.ItemUniforms.cs)
        if (!MphRecomp.Config.RecompSettings.PublicBuild) PerfOff.Set(args.Get("perfoff"));
        var layout = args.Get("layout") == "reference" ? ControlLayout.Reference : ControlLayout.Prime;
        Hunter hunter = Enum.TryParse(args.Get("hunter"), out Hunter h) ? h : Hunter.Samus;
        string gunsRoot = Path.Combine(dataDir, "guns");
        string settingsPath = Path.Combine(dataDir, "recomp_settings.json");
        // Echoes arenas and their music imported in-app (IMPORT GAMES) are read from <data>/arenas and <data>/music
        MphRecomp.Arenas.EchoesArena.ImportRoot = dataDir;
        // gun mp1: the first-person Prime arm cannon from <data>/guns/mp1 in place of MPH's (an explicit arg wins at
        // launch, dev-launcher style); gun none keeps MPH's own. With no arg (or gun settings, the dev launcher's
        // default): Samus takes whatever suit RECOMP SETTINGS has (default MP1PowerSuit, "original" = MPH's own); other
        // hunters keep MP1PowerSuit.
        string? explicitGun = args.Get("gun") is string g && g != "settings" ? g : null;
        string gunId = explicitGun ?? (hunter == Hunter.Samus ? RecompSettings.Load(settingsPath).SamusSuit : "MP1PowerSuit");
        // a file saved with a non-suit picked (MP4Sylux, a Dark Samus, before the 2026-11-01 fix) wears MPH's own Samus
        if (explicitGun == null && !MphRecomp.Multiplayer.Characters.IsSamusSuit(gunId)) gunId = "original";
        // Dark Samus's file is Samus's hunter too, but holds her own cannon and wears her own body, never Samus's suit
        if (explicitGun == null && string.Equals(args.Get("character"), MphRecomp.Multiplayer.Characters.DarkSamus.Id, StringComparison.OrdinalIgnoreCase)) gunId = "original";
        // (a public build too, the arm cannon with the suit once both are imported: CampaignRenderer.StartGearLoad)
        string? gunDir = gunId is "none" or "original" ? null : Path.Combine(gunsRoot, gunId);
        // RECOMP SETTINGS -> pause -> resume hot-swaps Samus's suit whenever the player changes it there, even over an
        // explicit arg (cheap: a small file load, no GL work until the next draw); see ReloadGunFromSettings
        var renderer = new CampaignRenderer(filesDir, room, layout, hunter, gunDir, gunsRoot, settingsPath);
        renderer.PlayAs(args.Get("character"), args.Get("skin"));
        // colour <0-7>: the file's colour (the file select's colour box, CampaignSaveFile.Colour)
        if (Int32.TryParse(args.Get("colour"), out int colour)) renderer.PlayColour(colour);
        // Start: the recomp's pause menu (resume / recomp settings / mod settings / quit to main menu), the same settings
        // file and mods folder as the front end; L3 + R3 together: the gun-adjust pause
        renderer.PauseMenu = new PauseOverlay(settingsPath, Path.Combine(dataDir, "mods"));
        renderer.PauseMenu.Arena = () => renderer._matchSettings?.Arena; // (9.2 F: a custom map's pause has MAP INFO)
        renderer.SettingsPath = settingsPath; // CampaignAudio.cs: RecompSettings.Music
        renderer.ReloadAimFromSettings();
        renderer.PauseMenu.Resumed += () => { renderer.ReloadGunFromSettings(); renderer.ReloadTrooperFromSettings(); renderer.ReloadSyluxFromSettings(); renderer.ReloadDarkSamusFromSettings(); renderer.ReloadAimFromSettings(); };
        renderer.PauseMenu.PhotoModeRequested += renderer.OpenPhotoMode; // PAUSED > PHOTO MODE (CampaignRenderer.PhotoMode.cs)
        renderer.PauseMenu.ControlsClosed += renderer.ReloadAimFromSettings; // the customizer from the ship's OPTIONS
        renderer.PauseMenu.QuitToMenu += () => renderer.ExitSink?.Invoke();
        renderer.PauseMenu.QuitPressed += renderer.LeaveForMenusPressed; // (CampaignRenderer.LeaveForMenus.cs)
        renderer.PauseMenu.Opened += renderer.LeaveAhead; // the menus' next arena background read ahead (the same file)
        renderer.PauseMenu.Resumed += MenuArenaBackdrop.DropAhead;
        // the gunship between planets (save, star map, travel): CampaignShip.cs
        // hardmode 1: the HARD MODE campaign (docs/ENEMY_IMPORT.md H1): its own saves (<data>/saves/hardmode) and the enemy
        // placements of <data>/campaigns/hardmode (Core Campaign/EnemyPlacement.cs); enemyplace 1 (dev) also turns on the
        // in-game enemy placer (EnemyPlacer.cs). Every other launch turns the placements off.
        bool enemyPlace = args.Get("enemyplace") == "1" && !RecompSettings.PublicBuild;
        bool hardMode = enemyPlace || args.Get("hardmode") == "1";
        // (First Hunt's enemies come from its import: registered here, when there is one, for the catalogue)
        if (hardMode && MphRecomp.FirstHunt.FirstHuntGame.Register(dataDir)) MphRecomp.Campaign.EnemyCatalogue.Reset();
        MphRecomp.Campaign.Retro.RetroEnemies.Root = Path.Combine(dataDir, "enemies");   // E1: imported Retro enemies Hard Mode can place
        MphRecomp.Campaign.EnemyPlacement.Install(hardMode ? Path.Combine(dataDir, "campaigns", "hardmode") : null);
        renderer.ConfigureShip(hardMode ? Path.Combine(dataDir, "saves", "hardmode") : Path.Combine(dataDir, "saves"), args);
        // (the pause's CAMPAIGN TROOPER TYPE shows with a Trooper file: the front end's saves, and this campaign's own)
        renderer.PauseMenu.SavesDir = hardMode ? Path.Combine(dataDir, "saves", "hardmode") : Path.Combine(dataDir, "saves");
        renderer.PauseMenu.CampaignPlays = renderer.PlayingCharacter; // (owner 2026-11-09: only on his own file)
        // FILE COLOUR (owner 2026-12-03 "can the user adjust color or skin at at any time? just not hunter?"): changed live
        // in the pause menu (MatchSkins.ChangeColour), written to the file on resume (CampaignShip.SaveColour)
        renderer.PauseMenu.CampaignColour = renderer.FileColour;
        renderer.PauseMenu.CampaignColourSet = renderer.ChangeColour;
        renderer.PauseMenu.CampaignWho = renderer.FileWho; // (HUNTER COLOUR's colour box, owner 2026-12-07)
        renderer.PauseMenu.Resumed += renderer.SaveColour;
        renderer.ConfigureEnemyPlacer(enemyPlace);
        // loadout all (dev launcher "Boss fights"): a fresh story with every weapon, full ammo and 799 energy, and nothing
        // saved (the ship's save prompt would otherwise write slot 1, the player's file A). Both are dev-only: a public
        // build never honours them, whatever starts it (owner 2026-10-05: "be sure no cheats are enabled")
        if (args.Get("loadout") == "all" && !RecompSettings.PublicBuild)
        {
            renderer.UseTestLoadout();
        }
        // boss down (dev launcher "Escape tests"): the boss is beaten for the player once its intro is over (CampaignBossSkip.cs)
        if (args.Get("boss") == "down" && !RecompSettings.PublicBuild) renderer.UseBossSkip();
        // helpers off (dev, owner 2026-11-07): the other hunters' campaign helpers (teleporters, moved pickups) stay out,
        // to try the vanilla rooms with the alt-form hop (SceneSetup.AltHuntersHelpersOff); every other launch has them
        MphRead.SceneSetup.AltHuntersHelpersOff = args.Get("helpers") == "off" && !RecompSettings.PublicBuild;
        // (dev) the strafe alt forms' old facing-relative controls under a room camera, to compare (PlayerAltCamMove.cs)
        MphRead.Entities.PlayerEntity.AltCamMoveOff = args.Get("cammove") == "off" && !RecompSettings.PublicBuild;
        // escape 1 (dev launcher "Escape at the ship"): the room starts with the escape already running, to walk to the ship
        // and test EXIT SHIP being off after boarding (CampaignEscape.cs)
        if (args.Get("escape") == "1" && !RecompSettings.PublicBuild) renderer.UseEscapeStart();
        // in-game cutscenes (CampaignMovie.cs); movies off skips them
        ConfigureMovies(args);
        renderer.PlacementDir = Path.Combine(dataDir, "placements"); // dev pickup placement editor (PickupPlacer.cs)
        renderer.MapReportPath = Path.Combine(dataDir, "map_reports.json"); // the PRIME map's split reports (PrimeMap.Report.cs)
        // a multiplayer match with bots instead of the campaign (MatchSession.cs)
        renderer.ConfigureMatch(args);
        // RECOMP SETTINGS' DEATH: First Hunt's collapse (dev only, needs First Hunt imported) or the ragdoll (every build,
        // no import) in a match: MatchStart
        MphRecomp.Anim.DeathCollapse.Set(RecompSettings.Load(settingsPath).DeathAnimation, dataDir);
        renderer.ReloadCameraFromSettings(); // a match takes the match camera setting, not the campaign's (CampaignRenderer)
        renderer.ConfigureFirstHunt(args); // dev fhlevel: a First Hunt level (FirstHunt/FirstHuntSession.cs)
        if (explicitGun == null) renderer.DropSettingsSuitInMatch(); // matches don't wear RECOMP SETTINGS' suit
        // its seats' multiplayer skins (MatchSkins.cs; dev: --es skins)
        renderer.ConfigureSkins(args);
        // view framing: WIDE (CampaignView.cs; dev only: view wide|ds|prime|panini)
        ConfigureView(args);
        renderer.ConfigureDevStartAt(args); // dev: startat x,y,z[,yaw] (CampaignDevStartAt.cs)
        renderer.ConfigureRoomWarm(args); // room pre-warm; dev: roomwarm 0, doorwalk (CampaignRenderer.RoomWarm.cs)
        // the player's enabled mods (Core Mods/LiveMods.cs, docs/MOD_API.md): offline games only, so an online or LAN game
        // and a replay being played back run without them; CampaignRenderer.Shutdown takes them down
        string? noMods = !string.IsNullOrEmpty(args.Get("replay")) ? "replay"
            : !string.IsNullOrEmpty(args.Get("net")) || MphRecomp.Multiplayer.Net.OnlineMatch.Current != null
                || (!t_leadInBuild && MphRecomp.Multiplayer.Net.LanSession.Current != null) ? "network game"
            // (dev: the replay self-test checks this device's wiring; a gameplay mod left on would only make it refuse)
            : !RecompSettings.PublicBuild && args.Get("replayselftest") is { Length: > 0 } and not "0" ? "replay self-test" : null;
        // (a match's gameplay mods start with each match instead: MatchReplay.StartMatchReplayed, so its replay records them)
        MphRecomp.Mods.LiveMods.Attach(dataDir, noMods, line => Log.Info("MPHMods", line), match: renderer._matchSettings != null);
        renderer.CountAsGame(); // (until its Shutdown: the menus' arena background waits for it, FrontendRenderer)
        return renderer;
    }
}
