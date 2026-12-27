using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using MphRecomp.Arenas;
using MphRecomp.Config;
using MphRecomp.Frontend;
using MphRecomp.Import;
using MphRecomp.Mods;
using MphRecomp.Multiplayer;
using MphRecomp.PrimeMusic;

namespace MphRead
{
    // -releasegatestest: what the next release leaves out of a PUBLIC build (owner 2026-10-17:
    // Zero Suit Samus + Paralyzer, map work since 0.2.1, First Hunt arenas; Prime music public since 2026-10-29), each
    // checked public and dev. The map screen's own gate (CampaignMap: PRIME mode = PauseMap's in public) is App code, not
    // reachable here. Exit code = failures.
    public static class ReleaseGatesTest
    {
        public static int Run(string[] args)
        {
            int fails = 0, skips = 0; // (a part that couldn't run is no pass: 107 of 281 checks were once skipped under "all PASS")
            void Check(string what, bool got, bool want)
            {
                Console.WriteLine($"{(got == want ? "PASS" : "FAIL")} {what}: {got} (want {want})");
                if (got != want) fails++;
            }
            bool saved = RecompSettings.PublicBuild;
            // "-releasegatestest labels": only prints the rows a public build shows here, one "LABEL <row>" a line (the
            // input of ReleaseBaseline.cs: docs/RELEASE.md section 5, check 0)
            if (args.Length >= 2 && args[1] == "labels")
            {
                RecompSettings.PublicBuild = true;
                try { foreach (string l in SettingLabels() ?? new List<string>()) Console.WriteLine("LABEL " + l.Replace("\n", "\\n")); }
                finally { RecompSettings.PublicBuild = saved; }
                return 0;
            }
            try
            {
                foreach (bool pub in new[] { true, false })
                {
                    RecompSettings.PublicBuild = pub;
                    string b = pub ? "public" : "dev";

                    // #18 + #14: IMPORT GAMES' items
                    ImportItemInfo Item(string kind, string name) => new() { Id = kind + "/" + name, Kind = kind, Name = name };
                    Check($"{b}, import offers a Prime song", ImportGames.Offered(Item(TrackCatalog.Kind, "MP1PhendranaDrifts")), true);
                    Check($"{b}, import offers hd/MP3ZeroSuit", ImportGames.Offered(Item("hd", "MP3ZeroSuit")), !pub);
                    Check($"{b}, import offers bodies/MP3ZeroSuit", ImportGames.Offered(Item("bodies", "MP3ZeroSuit")), !pub);
                    Check($"{b}, import offers hd/MP1PowerSuit", ImportGames.Offered(Item("hd", "MP1PowerSuit")), true);
                    Check($"{b}, import offers Echoes arena music", ImportGames.Offered(Item("music", "EchoesArenaMusic")), true);
                    Check($"{b}, import offers hd/MP4Sylux", ImportGames.Offered(Item("hd", "MP4Sylux")), true);
                    Check($"{b}, import offers guns/MP4Sylux (Beyond Sylux's arm cannon)", ImportGames.Offered(Item("guns", "MP4Sylux")), true);
                    // Samus's Prime suit cannons: public since 0.7.0 (owner 2026-12-26 "everything passes these are good and done now")
                    foreach (string suit in new[] { "MP1PowerSuit", "MP1VariaSuit", "MP1GravitySuit", "Phazonsuit", "MP1FusionSuit",
                        "MP2VariaSuit", "MP2DarkSuit", "MP2LightSuit", "MP3VariaSuit", "MP3PEDSuit" })
                        Check($"{b}, import offers guns/{suit}", ImportGames.Offered(Item("guns", suit)), true);
                    CannonCards(b, Check);
                    Check($"{b}, import offers guns/MP4DefaultSuit (no in-app import makes it)", ImportGames.Offered(Item("guns", "MP4DefaultSuit")), false);
                    Check($"{b}, import offers bodies/MP4SyluxLockjaw", ImportGames.Offered(Item("bodies", "MP4SyluxLockjaw")), true);
                    Check($"{b}, import offers hd/MP2PirateCommando (no player character)", ImportGames.Offered(Item("hd", "MP2PirateCommando")), !pub);
                    foreach (string pirate in new[] { "MP1SpacePirate", "MP2PirateTrooper", "MP2DarkPirateTrooper", "MP2DarkCommando" })
                        Check($"{b}, import offers hd/{pirate} (no player character)", ImportGames.Offered(Item("hd", pirate)), !pub);
                    Check($"{b}, import offers hd/SamusBall (Brawl Samus)", ImportGames.Offered(Item("hd", "SamusBall")), !pub);
                    Check($"{b}, import offers brawl/Paralyzer", ImportGames.Offered(Item("brawl", "Paralyzer")), !pub);
                    Check($"{b}, import offers enemies/MP1Beetle (enemy import)", ImportGames.Offered(Item("enemies", "MP1Beetle")), !pub);
                    Check($"{b}, import offers bodies/MP1AlphaDrone",ImportGames.Offered(Item("bodies", "MP1AlphaDrone")), true);

                    // #14: Zero Suit's skins (picker, TRY CONTROLS, look-alikes) and a seat a dev joiner sends
                    Check($"{b}, Zero Suit has skins", Characters.Skins(Characters.ZeroSuit, null).Count > 0, !pub);
                    Check($"{b}, Dark Samus has skins", Characters.Skins(Characters.DarkSamus, null).Count > 0, true);
                    // HD Sylux (12-18): his Brawl body, public since 0.7.0 (owner 2026-12-24 "i want this in this release"); Beyond's stays offered
                    Check($"{b}, Sylux offers BRAWL SYLUX", Characters.Skins(Characters.Sylux, null).Contains(Characters.SyluxBrawlSkin), true);
                    Check($"{b}, Sylux claims SSBBSylux", Characters.Sylux.Claims(Characters.SyluxBrawlSkin), true);
                    Check($"{b}, Sylux offers BEYOND SYLUX", Characters.Skins(Characters.Sylux, null).Contains("MP4Sylux"), true);
                    // the HD trophy hunters (Kanden, Noxus, Trace, Weavel, Spire): public since 0.7.0, every one of them
                    foreach (Character c in Characters.BrawlHunters)
                    {
                        Check($"{b}, HD {c.Name} is offered", Characters.Offered(c), true);
                        Check($"{b}, HD {c.Name} is in the character list", Characters.All.Contains(c), true);
                        Check($"{b}, import offers bodies/{c.Known[0]}", ImportGames.Offered(Item("bodies", c.Known[0])), true);
                    }
                    // player-hosted online games on Fruity sync (owner 2026-11-27): dev only until the host-leave fix (phase B) passes
                    bool? fbSaved = MphRecomp.Multiplayer.Net.OnlineMatch.FallbackFruityOverride;
                    MphRecomp.Multiplayer.Net.OnlineMatch.FallbackFruityOverride = null;
                    Check($"{b}, a player-hosted online game runs Fruity sync", MphRecomp.Multiplayer.Net.OnlineMatch.FallbackFruity, !pub);
                    MphRecomp.Multiplayer.Net.OnlineMatch.FallbackFruityOverride = fbSaved;

                    var s = new MatchSettings();
                    s.Players.Add(new MatchPlayer { Hunter = Hunter.Samus, Skin = "MP3ZeroSuit", Character = Characters.ZeroSuit.Id });
                    s.Players.Add(new MatchPlayer { Hunter = Hunter.Weavel, Skin = "MP1PowerTrooper", Character = Characters.Trooper.Id });
                    Characters.ApplyExtraRules(s);
                    Check($"{b}, a Zero Suit seat stays Zero Suit", Characters.IsZeroSuit(s.Players[0]), !pub);
                    Check($"{b}, a Trooper seat stays Trooper", s.Players[1].Character == Characters.Trooper.Id, true);
                    Check($"{b}, Zero Suit seat's affinity is the Paralyzer", Characters.AffinityBeamFor(s, s.Players[0]) == BeamType.Paralyzer, !pub);
                    // Dark Samus's Hyper Beam and Hyper Ball: public since 0.7.0 (owner 2026-12-24 "i want this and hyper ball in it too")
                    var dark = new MatchPlayer { Hunter = Hunter.Samus, Character = Characters.DarkSamus.Id };
                    Check($"{b}, Dark Samus seat's affinity is the Hyper Beam", Characters.AffinityBeamFor(new MatchSettings(), dark) == BeamType.HyperBeam, true);
                    Check($"{b}, Dark Samus has the Hyper Ball", Characters.HyperBallOn(new MatchSettings()), true);
                    Check($"{b}, a match with the Hyper Beam off (an older replay) gives her none", Characters.AffinityBeamFor(new MatchSettings { HyperBeam = false }, dark) == null, true);


                    // 0.6.0-beta's OUT list (owner 2026-12-03): App features switched in Core (Config/ReleaseSwitches.cs)
                    Check($"{b}, the paced clock (every build, owner 2026-12-06)", ReleaseSwitches.PacedClock, true);
                    Check($"{b}, replay CLIP + DIRECTOR (issue 18)", ReleaseSwitches.ReplayClips, !pub);
                    Check($"{b}, replay video EXPORT (R7)", ReleaseSwitches.ReplayExport, !pub);
                    Check($"{b}, Guardians in matches (issue 16)", ReleaseSwitches.GuardiansInMatches, !pub);
                    {
                        var g = new MatchSettings();
                        g.Players.Add(new MatchPlayer { Hunter = Hunter.Guardian });
                        Characters.ApplyExtraRules(g);
                        Check($"{b}, a Guardian seat stays a Guardian", g.Players[0].Hunter == Hunter.Guardian, !pub);
                    }
                    // the four new arenas (owner 2026-12-03 "all of the new prime maps"): in public lists and the importer
                    foreach (string arena in new[] { "Main Quarry", "Monitor Station", "Phendrana Shorelines", "Main Gyro Chamber" })
                    {
                        EchoesArena.Def? d = EchoesArena.Find(arena);
                        Check($"{b}, {arena} is public", d != null && !d.Dev, true);
                        if (d != null) Check($"{b}, import offers arenas/{d.Key}", ImportGames.Offered(Item("arenas", d.Key)), true);
                    }

                    // #18: Prime songs public since the 2026-10-29 rework
                    Check($"{b}, Prime songs on", MusicLibrary.On, true);
                    // the map maker: Wave 1b, off in public until the owner has tested it (owner 2026-11-23)
                    {
                        bool desk = RecompSettings.DesktopHost;
                        RecompSettings.DesktopHost = true;
                        Check($"{b}, MULTIPLAYER > MAP MAKER on the PC", RecompMenus.MapMakerOffered, !pub);
                        RecompSettings.DesktopHost = false;
                        Check($"{b}, MAP MAKER on Android (no editor there)", RecompMenus.MapMakerOffered, false);
                        RecompSettings.DesktopHost = desk;
                        Check($"{b}, map sharing on", MphRecomp.Arenas.Editor.MapShare.On, !pub);
                        Check($"{b}, a map share token reads as a custom map", MphRecomp.Arenas.Editor.MapShare.IsToken("SHMAP_0F82A9F7ABC7"), !pub);
                    }
                    // spider ball + grapple: wave 2, off in public (owner 2026-11-07)
                    {
                        GameMode mode = GameState.Mode;
                        int room = EchoesArena.All[0].Id;
                        try
                        {
                            GameState.Mode = GameMode.Battle;
                            EchoesMovement.Extra(null!, room, Array.Empty<MphRead.Entities.EntityBase>());
                            Check($"{b}, spider ball on in an Echoes arena", MphRead.Entities.PlayerEntity.HostSpiderBall, !pub);
                            // the capped ceiling push (Weavel fall-through): every build since 0.6.0-beta (owner 2026-12-07, Beta 6 walk 8)
                            Check($"{b}, capped ceiling push on", MphRead.Entities.PlayerEntity.HostCeilingPushCap, true);
                            if (pub)
                            {
                                EchoesGrapple.SetRoomSpots(room, new[] { new GrappleSpot() });
                                EchoesGrapple.Extra(null!, room, Array.Empty<MphRead.Entities.EntityBase>());
                                Check($"{b}, grapple points in an Echoes arena", MphRead.Entities.PlayerEntity.HostGrapplePoints != null, false);
                            }
                        }
                        finally
                        {
                            EchoesGrapple.SetRoomSpots(room, null);
                            GameState.Mode = mode;
                        }
                    }

                    // #24 / C13: First Hunt's arenas out of the arena lists, every build
                    foreach (FirstHuntArena.Def d in FirstHuntArena.All.Where(d => d.Id is >= 1101 and <= 1103))
                    {
                        Check($"{b}, {d.InGameName} out of the arena lists", FirstHuntArena.IsDevRoom(d.Room), true);
                    }

                    // MODS: hidden in public for now (owner 2026-11-07 "remove for now"), so a mods folder runs nothing there
                    int mods = ModsRunning();
                    if (mods < 0) { skips++; Console.WriteLine($"SKIP {b}, mods: no example mod here"); }
                    else Check($"{b}, an installed mod runs", mods > 0, !pub);

                    // #16 + #18: RECOMP SETTINGS' rows (a headless front end on the PC's ROM tree, scratch settings)
                    List<string>? labels = SettingLabels();
                    if (labels == null)
                    {
                        skips++;
                        Console.WriteLine($"SKIP {b}, settings rows: no front end here (paths.txt needs a game folder with frontend/metroidhunters.bin)");
                        continue;
                    }
                    // (the campaign's mini map: dev only, owner 2026-10-17/26; a match's radar comes with the radar rule)
                    Check($"{b}, settings has the hud row", labels.Contains("hud"), !pub);
                    // the campaign's radar on its own, every build (owner 2026-10-26)
                    Check($"{b}, settings has the campaign radar row", labels.Contains("campaign\nradar"), true);
                    Check($"{b}, settings has the radar pickups row", labels.Contains("radar\npickups"), true);
                    Check($"{b}, settings has the map mode row", labels.Contains("map\nmode"), !pub); // (PRIME map: map work, owner 2026-11-07)
                    // high frame rate: not in the next release (owner 2026-10-18; the frame rate row is PC only anyway)
                    // SUIT BEAM VISUALS (owner 2026-12-26 "this switch is only there if the suits are imported"), every build since 0.7.0
                    Check($"{b}, no cannon imported: settings has the suit beam visuals row", labels.Contains("suit beam\nvisuals"), false);
                    Check($"{b}, a cannon imported: settings has the suit beam visuals row", SettingLabels(cannon: "MP1PowerSuit")!.Contains("suit beam\nvisuals"), true);
                    Check($"{b}, settings has the smooth frames row", labels.Contains("smooth\nframes"), !pub);
                    Check($"{b}, settings has the frame rate row", labels.Contains("frame\nrate"), false);
                    // DEATH: RAGDOLL every build, First Hunt's collapse dev only (owner 2026-11-09 "ragdoll in next release
                    // without first hunt at all"); FIRST HUNT is never offered in public (RecompMenus.FirstHuntOffered)
                    // RUMBLE: OPTIONS > RUMBLE PAK's copy, every build (owner 2026-11-17)
                    Check($"{b}, settings has the rumble row", labels.Contains("rumble"), true);
                    Check($"{b}, settings has the death row", labels.Contains("death"), true);
                    Check($"{b}, settings has the vanilla orbs row (DEATH on RAGDOLL)", labels.Contains("vanilla\norbs"), true);
                    Check($"{b}, settings has no follow cam row (RAGDOLL's own, owner 2026-11-09)", labels.Contains("follow\ncam"), false);
                    MphRecomp.Anim.DeathCollapse.Set("firsthunt", Environment.CurrentDirectory);
                    Check($"{b}, DEATH = FIRST HUNT turns the collapse on", MphRecomp.Anim.DeathCollapse.Root != null, !pub);
                    Check($"{b}, DEATH = FIRST HUNT leaves the ragdoll off", MphRecomp.Anim.DeathCollapse.Ragdoll, false);
                    MphRecomp.Anim.DeathCollapse.Set("ragdoll", Environment.CurrentDirectory);
                    Check($"{b}, DEATH = RAGDOLL turns the ragdoll on", MphRecomp.Anim.DeathCollapse.Ragdoll, true);
                    Check($"{b}, DEATH = RAGDOLL leaves the collapse off", MphRecomp.Anim.DeathCollapse.Root != null, false);
                    MphRecomp.Anim.DeathCollapse.Set(null, Environment.CurrentDirectory);
                    Check($"{b}, settings has Prime song rows", labels.Count(l => l.Contains("song", StringComparison.OrdinalIgnoreCase)
                        || l.StartsWith("match\nmusic", StringComparison.Ordinal) || l.StartsWith("menu\nmusic", StringComparison.Ordinal)) > 0, true);
                    // SONG LIST: every build (owner 2026-12-10; 0.5.1's public row, split into ARENA SONGS / MENU SONGS and
                    // hidden by mistake in 0.5.2-0.6.2; one row again with a tick column for each list, owner 2026-12-10
                    // "one picker and two check columns for arenas and menus")
                    Check($"{b}, settings has the song list row", labels.Contains("song\nlist"), true);
                    // NOTHING REGRESSES (owner 2026-12-10: "we build off of previous releases. nothing regresses or goes back unless
                    // i specifically say to do so"): every row a public build of any release has shown (ReleaseBaseline, generated
                    // from the source/ tags) still shows in public, unless it is listed in Renamed or PulledByOwner below
                    if (pub)
                    {
                        foreach ((string label, string last) in ReleaseBaseline.EverPublicRows)
                        {
                            if (labels.Contains(label)) continue;
                            if (Renamed.TryGetValue(label, out string? now))
                            {
                                foreach (string l in now.Split('|'))
                                    Check($"public, {Flat(label)} (public in {last}) lives on as {Flat(l)}", labels.Contains(l), true);
                            }
                            else if (PulledByOwner.TryGetValue(label, out string? why)) Console.WriteLine($"NOTE public, {Flat(label)} (public in {last}) is gone: {why}");
                            else Check($"public, {Flat(label)} (public in {last}) still shows", false, true);
                        }
                    }
                    // rows that never shipped: no row in a public build (some are conditional in dev builds too, so only public
                    // is checked)
                    if (pub)
                    {
                        foreach (string held in new[] { "menu\nshot", "guardian\nskins" })
                        {
                            Check($"{b}, settings has the {held.Replace('\n', ' ')} row", labels.Contains(held), false);
                        }
                        // 0.6.0-beta (owner 2026-12-03, the Wave 1b carve-out): the menu map, holiday mode and CUSTOMIZE HUD ship;
                        // CAMERA SIDE too (owner 2026-12-07, Beta 6 walk 2)
                        // EXPORT / IMPORT PROFILE, CLOUD SAVE (owner 2026-12-15 "Yes, all three in 0.6.3")
                        foreach (string shipped in new[] { "arena\nbackground", "holiday\nmode", "customize\nhud", "camera\nside",
                            "export\nprofile", "import\nprofile", "cloud save" })
                        {
                            Check($"{b}, settings has the {shipped.Replace('\n', ' ')} row", labels.Contains(shipped), true);
                        }
                    }
                    // the graphics options (owner 2026-12-06/07, beta 6 layout): TEXTURE FILTER every build, HUD FILTER gone, RENDER
                    // SCALE dev only (its own decision, Wave 2)
                    Check($"{b}, settings has the texture filter row", labels.Contains("texture\nfilter"), true);
                    Check($"{b}, settings has no hud filter row", labels.Contains("hud\nfilter"), false);
                    Check($"{b}, settings has the render scale row", labels.Contains("render\nscale"), !pub);
                    // FPS COUNTER: every build (owner 2026-12-24, GitHub #33 "a normal on/off setting for everyone")
                    Check($"{b}, settings has the fps counter row", labels.Contains("fps\ncounter"), true);
                    // ... and where, its corner and its background (owner 2026-12-26): every build, shown while it's on. An older
                    // save with it on keeps what it had: during play, top left, no background
                    foreach ((string set, bool on, bool box) in new[] { ("\"FpsCounter\":false,\"FpsCounterBox\":true", false, false),
                        ("\"FpsCounter\":true", true, false), ("\"FpsCounter\":true,\"FpsCounterBox\":true", true, true) })
                    {
                        List<string> with = SettingLabels(extra: set)!;
                        Check($"{b}, {set}, settings has the fps corner row", with.Contains("fps\ncorner"), on);
                        Check($"{b}, {set}, settings has the fps background row", with.Contains("fps\nbackground"), on);
                        Check($"{b}, {set}, settings has the background opacity row", with.Contains("background\nopacity"), box);
                    }
                    List<string> old = SettingLabels(extra: "\"FpsCounter\":true", values: true)!;
                    Check($"{b}, an older save with the fps counter on: in game, top left, no background",
                        old.Contains("fps\ncounter=IN GAME") && old.Contains("fps\ncorner=TOP LEFT") && old.Contains("fps\nbackground=OFF"), true);
                    // SCREEN MODE and WINDOW SIZE (owner 2026-12-24): a PC in every build, WINDOW SIZE while windowed; no
                    // hooks (Android) = no rows
                    Check($"{b}, no PC window, settings has the screen mode row", labels.Contains("screen\nmode"), false);
                    Check($"{b}, no PC window, settings has the window size row", labels.Contains("window\nsize"), false);
                    foreach (bool full in new[] { true, false })
                    {
                        RecompMenus.ScreenFull = () => full;
                        RecompMenus.ScreenSetFull = _ => { };
                        RecompMenus.WindowSizeName = () => "1280 X 720";
                        RecompMenus.WindowSizeStep = _ => { };
                        try
                        {
                            List<string> pc = SettingLabels()!;
                            string mode = full ? "PC full screen" : "PC windowed";
                            Check($"{b}, {mode}, settings has the screen mode row", pc.Contains("screen\nmode"), true);
                            Check($"{b}, {mode}, settings has the window size row", pc.Contains("window\nsize"), !full);
                        }
                        finally
                        {
                            RecompMenus.ScreenFull = null;
                            RecompMenus.ScreenSetFull = null;
                            RecompMenus.WindowSizeName = null;
                            RecompMenus.WindowSizeStep = null;
                        }
                    }
                    // the developer switch: no public menu has it. A hand-edited DeveloperMode still shows STATUS TEXT there
                    // (owner 2026-12-24 "a hand-edited settings file keeps working") and still no switch
                    if (!pub) Check($"{b}, settings has the developer row", labels.Contains("developer"), true);
                    else
                    {
                        List<string> edited = SettingLabels(developer: true)!;
                        foreach (string dev in new[] { "developer", "dev\ntools", "controls\npage" })
                        {
                            Check($"{b}, settings has the {Flat(dev)} row", labels.Contains(dev), false);
                            Check($"{b}, DeveloperMode by hand, settings has the {Flat(dev)} row", edited.Contains(dev), false);
                        }
                        Check($"{b}, settings has the status text row", labels.Contains("status\ntext"), false);
                        Check($"{b}, DeveloperMode by hand, settings has the status text row", edited.Contains("status\ntext"), true);
                    }
                    // CUSTOMIZE HUD's HELMET FRAME / VISOR TINT / part opacity replace LOOK's rows (owner 2026-11-23, 12-01)
                    foreach (string moved in new[] { "helmet\nopacity", "visor\nopacity", "readout\nopacity" })
                    {
                        Check($"{b}, settings has no {moved.Replace('\n', ' ')} row", labels.Contains(moved), false);
                    }
                    Console.WriteLine($"  {b} rows: " + String.Join(", ", labels.Select(l => l.Replace('\n', ' '))));

                    // the signed hunter license: every build sets a hand-edited file aside (public since 0.6.0-beta, owner 2026-12-07, Beta 6 walk 6)
                    string licDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "sh-gatetest-" + Guid.NewGuid().ToString("N"));
                    try
                    {
                        System.IO.Directory.CreateDirectory(licDir);
                        new HunterLicense().Save(licDir);
                        string licFile = System.IO.Directory.GetFiles(licDir).First(f => f.EndsWith(".json"));
                        string text = System.IO.File.ReadAllText(licFile);
                        System.IO.File.WriteAllText(licFile, text.Insert(text.IndexOf('{') + 1, "\"HandEdit\": 1,"));
                        Check($"{b}, an edited license file reads as edited", HunterLicense.Check(System.IO.File.ReadAllText(licFile)) == HunterLicense.FileCheck.Edited, true);
                        int before = System.IO.Directory.GetFiles(licDir).Length;
                        HunterLicense.Load(licDir);
                        bool aside = System.IO.Directory.GetFiles(licDir).Any(f => System.IO.Path.GetFileName(f).Contains("edited"));
                        Check($"{b}, an edited license file is set aside on load", aside, true);
                    }
                    finally
                    {
                        try { System.IO.Directory.Delete(licDir, recursive: true); } catch (Exception) { }
                    }
                }
            }
            finally
            {
                RecompSettings.PublicBuild = saved;
            }
            // The online JOIN's arena numbers must not depend on the checkout's line endings (2026-12-15: the live match host
            // built from a CRLF checkout refused every public app on the 28 arenas with a placement file), and a file
            // without carriage returns keeps the number the released apps have (its plain CRC)
            {
                byte[] lf = System.Text.Encoding.UTF8.GetBytes("{\n  \"RoomId\": 113,\n  \"Pickups\": []\n}\n");
                byte[] crlf = System.Text.Encoding.UTF8.GetBytes("{\r\n  \"RoomId\": 113,\r\n  \"Pickups\": []\r\n}\r\n");
                Check("placement number is the same for a CRLF and an LF copy",
                    MphRecomp.Multiplayer.ExtraArenas.PlacementCrc(crlf) == MphRecomp.Multiplayer.ExtraArenas.PlacementCrc(lf), true);
                Check("placement number of an LF file is its plain CRC (released apps unchanged)",
                    MphRecomp.Multiplayer.ExtraArenas.PlacementCrc(lf) == MphRecomp.Replay.ReplayFile.Crc32(lf), true);
            }
            Console.WriteLine(fails > 0 ? $"releasegatestest: {fails} FAIL" : skips > 0 ? $"releasegatestest: NOT A PASS, {skips} part(s) skipped (SKIP above)"
                : "releasegatestest: all PASS");
            return fails + skips;
        }

        // Copies docs/mods/example_stat_tracker into a scratch data folder and attaches it as a game would. -1 = no example mod.
        static int ModsRunning()
        {
            string? src = null;
            for (DirectoryInfo? d = new DirectoryInfo(AppContext.BaseDirectory); d != null && src == null; d = d.Parent)
            {
                string c = Path.Combine(d.FullName, "docs", "mods", "example_stat_tracker");
                if (Directory.Exists(c)) src = c;
            }
            if (src == null) return -1;
            string dir = Path.Combine(Path.GetTempPath(), "releasegatestest_mods_" + Environment.ProcessId);
            string to = Path.Combine(dir, "mods", "example_stat_tracker");
            Directory.CreateDirectory(to);
            try
            {
                foreach (string f in Directory.GetFiles(src)) File.Copy(f, Path.Combine(to, Path.GetFileName(f)), true);
                return LiveMods.Attach(dir, null);
            }
            finally
            {
                LiveMods.Detach();
                try { Directory.Delete(dir, true); } catch (Exception) { }
            }
        }

        static string Flat(string label) => label.Replace('\n', ' ').ToUpperInvariant();

        // a row a public release showed that has a new name: old label -> the row(s) that do its job now (each must show)
        static readonly Dictionary<string, string> Renamed = new()
        {
            ["menu\nscreens"] = "menu\nart", ["smooth\nmenus"] = "menu\nart", // 0.4.0
            ["music"] = "match\nmusic|menu\nmusic", // 0.3.0
        };
        // a row a public release showed that the OWNER pulled: label -> the owner's words and date. Nothing goes here without them.
        static readonly Dictionary<string, string> PulledByOwner = new()
        {
            ["map\nmode"] = "owner 2026-11-07 \"Prime map and mini map stay gated.\"",
        };

        // a suit's arm cannon goes with its card: imported by 0.6.2 (no cannon offered) the card is an update, the main menu
        // counts it, and a cannon whose suit isn't imported isn't counted; both imported, the card is done
        static void CannonCards(string b, Action<string, bool, bool> check)
        {
            string root = Path.Combine(Path.GetTempPath(), "releasegatestest_cards_" + Environment.ProcessId);
            RecipeStore store = RecipeStore.Embedded();
            string State(params string[] ids) => "{\"offered\":[\"hd/MP1PowerSuit\",\"hd/MP1VariaSuit\"],\"items\":{" + String.Join(",", ids.Select(id =>
            {
                Directory.CreateDirectory(Path.Combine(root, id));
                ImportRecipe r = store.All.First(x => x.Id == id);
                return $"\"{id}\":{{\"status\":\"complete\",\"recipeSha1\":\"{r.Sha1}\",\"message\":\"\",\"importer\":{ImporterVersions.For(r.Kind)}}}";
            })) + "}}";
            try
            {
                Directory.CreateDirectory(Path.Combine(root, "import"));
                string file = Path.Combine(root, "import", "mp1.json");
                File.WriteAllText(file, State("hd/MP1PowerSuit"));
                ImportGameInfo game = new ImportGames(root).Game("mp1")!;
                ImportItemInfo Card(string id) => game.Items.First(i => i.Id == id);
                check($"{b}, a suit imported without its cannon: its card is an update", Card("hd/MP1PowerSuit").Status == ItemImportStatus.Stale, true);
                check($"{b}, a suit not imported: its card is no update", ImportGames.NeedsUpdate(Card("hd/MP1VariaSuit")), false);
                check($"{b}, no card of a cannon alone", game.Items.Any(i => i.Kind == "guns"), false);
                ImportGameInfo raw = new ImportGames(root).Service!.Games.First(g => g.Id == "mp1");
                check($"{b}, the main menu counts that suit's cannon", ImportGames.Counted(raw, raw.Items.First(i => i.Id == "guns/MP1PowerSuit")), true);
                check($"{b}, and not the cannon of a suit not imported", ImportGames.Counted(raw, raw.Items.First(i => i.Id == "guns/MP1VariaSuit")), false);
                File.WriteAllText(file, State("hd/MP1PowerSuit", "guns/MP1PowerSuit"));
                game = new ImportGames(root).Game("mp1")!;
                check($"{b}, a suit and its cannon imported: its card is done", Card("hd/MP1PowerSuit").Status == ItemImportStatus.Complete, true);
            }
            finally
            {
                try { Directory.Delete(root, true); } catch (IOException) { }
            }
        }

        static List<string>? SettingLabels(bool developer = false, string extra = "", bool values = false, string cannon = "")
        {
            string dir = Path.Combine(Path.GetTempPath(), "releasegatestest_" + Environment.ProcessId);
            Directory.CreateDirectory(dir);
            try
            {
                Paths.UpdatePaths(); // (paths.txt next to the tool, as Program does for its viewer)
                Paths.ChooseMphPath();
                // (DEATH on RAGDOLL, so its VANILLA ORBS and FOLLOW CAM rows show)
                File.WriteAllText(Path.Combine(dir, "recomp_settings.json"), "{\"DeathAnimation\":\"ragdoll\"" + (developer ? ",\"DeveloperMode\":true" : "")
                    + (extra.Length > 0 ? "," + extra : "") + "}");
                if (cannon.Length > 0) Directory.CreateDirectory(Path.Combine(dir, "guns", cannon, "shot")); // (a Prime suit's cannon, imported)
                FrontendSession session = FrontendSession.Load(Paths.FileSystem, settingsPath: Path.Combine(dir, "recomp_settings.json"));
                MethodInfo rows = typeof(RecompMenus).GetMethod("SettingRows", BindingFlags.NonPublic | BindingFlags.Instance)!;
                var list = (System.Collections.IEnumerable)rows.Invoke(session.Recomp, null)!;
                var labels = new List<string>();
                foreach (object row in list)
                {
                    string label = (string)row.GetType().GetField("Label")!.GetValue(row)!;
                    if (values && label.StartsWith("fps\n", StringComparison.Ordinal)) label += "=" + ((Func<string>)row.GetType().GetField("Value")!.GetValue(row)!)();
                    labels.Add(label);
                }
                return labels;
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or TargetInvocationException or FileNotFoundException)
            {
                Console.WriteLine("  (front end: " + ex.GetBaseException().Message + ")");
                return null;
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch (IOException) { }
            }
        }
    }
}
