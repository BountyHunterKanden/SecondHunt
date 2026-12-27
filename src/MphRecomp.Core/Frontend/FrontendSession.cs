using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using MphRecomp.Update;
using MphRead; // SfxId (Metadata/SoundMeta.cs) -- not MphRead.Formats.Sound or MphRead.Sound, neither of which has it

// The whole front end as one object a platform drives: the ROM's menu graph (MenuEngine) ticking at the game's rate,
// the game-code parts the data only names (callbacks, backgrounds, the tint cycle), and the layout that puts both DS
// screens on one screen of any shape. Each frame the platform calls Update(seconds), Build(width, height) and draws
// DrawList; input comes in as Press / Navigate / TouchCanvas. Anything that leaves the menus (starting Adventure...)
// comes out through Request.
namespace MphRecomp.Frontend
{
    // StartMatch: the vanilla multiplayer menu's START GAME (Arg = MatchSetupText); the shell plays the match, then opens
    // the menus at FrontendSession.ReturnPage(). PlayReplay: watch a recorded match (Arg = the replay file's path, from
    // MphRecomp.Replay.ReplayLibrary.List; docs/REPLAY_MODE.md R3); the shell plays it the same way, then the menus open
    // at ReturnPage() (the REPLAYS list)
    public enum FrontendRequestKind { StartAdventure, PlayMovie, OpenDeveloperMenu, Resume, QuitToMenu, QuitToDesktop, Credits, ShareCrashLog, Multiplayer, ControlsDone,
        CheckUpdates, StartMatch, PlayReplay, OnlineRules /* Options' privacy / code of conduct / 13+ line (RecompMenus.OnlineRules.cs) */,
        FirstHunt /* RECOMP SETTINGS' extras row: the imported First Hunt cart's own game (docs/FIRST_HUNT_PORT.md) */,
        ShareLog /* RECOMP SETTINGS > HELP: this run's log as a report, crash or not (2026-10-19) */,
        ShareReplay /* REPLAYS' details page EXPORT (Arg = the replay file's path, 2026-10-19) */,
        SaveLog /* RECOMP SETTINGS > HELP: this run's log as a file on the device (Android: Downloads/Second Hunt), 2026-10-19 */,
        ExportDsSave /* SECOND HUNT SETTINGS > EXPORT DS SAVE: a campaign file as a vanilla DS .sav (Arg = the written file's path, 2026-10-26) */,
        HudEditor /* the pause's LOOK > HUD > CUSTOMIZE HUD: the HUD layout editor over the paused game (owner 2026-11-15, wave 2) */,
        PhotoMode /* the pause's PHOTO MODE: free camera over the held frame (CampaignRenderer.PhotoMode.cs, 2026-11-16) */,
        QuitPressed /* the pause's "quit to the main menu?" YES pressed, before its flash and QuitToMenu (2026-11-21) */,
        MapMaker /* MULTIPLAYER > MAP MAKER: the PC's map maker (Wave 1b, owner 2026-11-23; RecompMenus.MapMakerOffered) */ }

    public readonly record struct FrontendRequest(FrontendRequestKind Kind, int Slot = -1, string? Arg = null);

    public sealed class FrontendSession : IMenuHost
    {
        public MenuEngine Menu { get; }
        public UiTextureCache Textures { get; }
        public UiDrawList DrawList { get; }
        // TRY CONTROLS' pop-up alone (dimming the screen under it), each frame it's up, for the HUD editor's TRY IT: the
        // editor stays up and FrontendRenderer draws this over it (owner 2026-11-30: TRY IT doesn't back out to the menus)
        public UiDrawList PopupList { get; }
        public Action<FrontendRequest>? Request { get; set; }
        public Action<string>? Log { get; set; }
        public long Frame { get; private set; }

        private readonly string _root;
        private readonly List<WidgetTri> _tris = new();
        private readonly List<WidgetTri> _grooveTris = new();
        private MenuLayout _layout = MenuLayout.Overlay();
        private int _layoutPage = -1;
        private double _clock;
        private int _hostGoTo = -1, _hostDelay;
        private int _slot;
        // BEGIN GAME's real callback id (page 14's "BEGIN GAME" text item, see FindBeginGameCall in Load): read from
        // this ROM's own data rather than assumed -- USA rev 1 is confirmed to renumber file select's callbacks
        // relative to USA rev 0, so this one isn't hardcoded as a literal switch case either
        private readonly int _beginGameCall;

        // the recomp's own screens under Options (RECOMP SETTINGS, MODS) and the settings they edit
        public RecompMenus Recomp { get; }
        public Config.RecompSettings Settings => Recomp.Settings;

        // the vanilla file select's game code (files A/B/C from the campaign's saves)
        public FileSelect Files { get; }

        // the vanilla multiplayer menu's game code (pages 25-38; Vanilla multiplayer menu thread). Not Bound on a ROM whose
        // pages it doesn't recognise: MULTIPLAYER then raises FrontendRequestKind.Multiplayer (the old lobby) as before.
        public MultiplayerMenu Multiplayer { get; }

        // the page the menus open at when a shell comes back from a game: the multiplayer lobby after a match the menu
        // started, else the main menu
        public static int ReturnPage()
        {
            if (GameEnding.Pending != null) return GameEnding.CreditsPage; // an ending: the credits, then the results (Start)
            int page = MultiplayerMenu.PendingReturn;
            MultiplayerMenu.PendingReturn = -1;
            return page >= 0 ? page : 18;
        }

        // OPTIONS > AUDIO's game code (volumes, speakers, the sound test, our music quality row); null if this ROM's page
        // 22 isn't the layout it knows
        public AudioOptions? Audio { get; }

        // the game's message box (COPY / DELETE questions, SAVING TO THE GAME CARD...); null without the frontend2d art.
        // While it's up it takes every key and touch.
        public MenuPopup? Popup { get; }

        // the game's ending after the ending movie: credits, results page, save (GameEnding.cs, docs/ENDINGS.md)
        public GameEnding Ending { get; }

        // MOVIES (pages 19, 20): the movies played so far, the tiles' calls, back to the page after one (MovieGallery.cs)
        public MovieGallery Movies { get; } = new();

        private FrontendSession(string root, MenuEngine menu, UiTextureCache textures, RecompMenus recomp, FileSelect files, int beginGameCall,
            MenuPopup? popup, AudioOptions? audio, MultiplayerMenu multiplayer, GameEnding ending)
        {
            _root = root;
            Ending = ending;
            Files = files;
            Multiplayer = multiplayer;
            multiplayer.Popup = popup;
            multiplayer.Log = message => Log?.Invoke(message);
            multiplayer.Request = request => Request?.Invoke(request);
            multiplayer.WorkInProgress = what => ShowWorkInProgress(what);
            multiplayer.OverGame = () => Paused; // (the in-match pause menu doesn't end the match's LAN session)
            multiplayer.OpenReplays = recomp.OpenReplays; // REPLAYS (Replay mode)
            // ONLINE PLAY (Online play menus, OnlineMenus.cs): who this player is, and the joined match played as START GAME's
            multiplayer.OpenOnline = recomp.OpenOnline;
            recomp.Multiplayer = multiplayer; // (CREATE's setup pages, the lobby's "change hunter")
            // RECOMP SETTINGS "menu art": its chooser over the settings page, and a new pick drawn behind the menus
            // (and TRY CONTROLS' pop-up over CONTROLS): over every section page
            foreach (int page in recomp.SectionMenuPages) multiplayer.AddArtLayer(menu.File.Pages[page]);
            recomp.MenuArtChanged = () => MenuArtVersion++;
            multiplayer.OnlineResultsDone = recomp.OnlineAfterResults; // (RESULTS after an online match: PLAY AGAIN = its lobby)
            recomp.OnlineMe = () => new RecompMenus.OnlinePlayer(multiplayer.License.Name, multiplayer.License.RankLevel,
                MultiplayerMenu.MyLook.Hunter, MultiplayerMenu.MyLook.Skin, MultiplayerMenu.MyLook.Character);
            recomp.StartOnlineMatch = setup => Request?.Invoke(new FrontendRequest(FrontendRequestKind.StartMatch, Arg: setup));
            recomp.EditText = multiplayer.EditText; // RENAME: the name keyboard (MultiplayerMenu.EditText)
            recomp.PlayReplay = path => Request?.Invoke(new FrontendRequest(FrontendRequestKind.PlayReplay, Arg: path));
            recomp.ShareReplay = path => Request?.Invoke(new FrontendRequest(FrontendRequestKind.ShareReplay, Arg: path));
            Action? imported = recomp.Import.Changed;
            recomp.Import.Changed = () =>
            {
                imported?.Invoke();
                CharacterPictures.Invalidate(); // an import ended: the picker's pictures drawn now (MultiplayerMenu.WarmPictures)
            };
            Audio = audio;
            if (audio != null) audio.Log = message => Log?.Invoke(message);
            if (audio != null) audio.WorkInProgress = () => ShowWorkInProgress("speakers");
            Popup = popup;
            Menu = menu;
            Textures = textures;
            DrawList = new UiDrawList(textures);
            PopupList = new UiDrawList(textures);
            Recomp = recomp;
            _beginGameCall = beginGameCall;
            menu.Host = this;
            recomp.Requested += kind =>
            {
                if (kind == FrontendRequestKind.CheckUpdates) CheckForUpdates(); // answered here, in the game's box
                else Request?.Invoke(new FrontendRequest(kind));
            };
            // (OPTIONS > CONTROLS and its RECOMP SETTINGS copy: CONTROLS in sections, RecompMenus.Controls.cs)
            menu.Redirect = page => Paused && (page == 21 || page == Recomp.ModsPage) ? Recomp.PausePage : Recomp.Redirect(page);
            files.Popup = popup;
            files.Log = message => Log?.Invoke(message);
            files.AskColour = multiplayer.AskCampaignColour; // a new file's colour box (MultiplayerMenu.CampaignColour.cs)
            files.ExportFile = path => Request?.Invoke(new FrontendRequest(FrontendRequestKind.ExportDsSave, Arg: path)); // IMPORT / EXPORT's export
            recomp.Import.Popup = popup; // IMPORT GAMES answers in the game's box too
            recomp.Import.Log = message => Log?.Invoke(message);
            recomp.Log = message => Log?.Invoke(message); // (a slow section rows build, RecompMenus.Rebuild)
            if (popup != null) popup.Sound = (id, why) => OnSound(Menu, id, why);
            Movies.Log = message => Log?.Invoke(message);
            Movies.Play = name => Request?.Invoke(new FrontendRequest(FrontendRequestKind.PlayMovie, Arg: name));
        }

        private bool PopupOpen => Popup != null && Popup.IsOpen;

        // ---- the in-game pause menu ----

        // While paused the session is an overlay on the running game: the PAUSED list, RECOMP SETTINGS and MOD
        // SETTINGS, drawn without the menu backgrounds or the logo over a dimmed game. Resume / quit come back through
        // Request (Resume, QuitToMenu).
        public bool Paused { get; private set; }

        public void OpenPause()
        {
            Paused = true;
            _bootTicks = -1;
            Menu.Enter(Recomp.PausePage);
        }

        public void ClosePause() => Paused = false;

        // the control customizer on its own over the game (the ship's OPTIONS): its back raises ControlsDone
        public void OpenControls(bool keys)
        {
            Paused = true;
            _bootTicks = -1;
            Recomp.OpenControls(Menu, keys);
        }

        // settingsPath: the recomp settings file (null = defaults, nothing saved); modsDir: where installed mods live
        // savesDir: the campaign's save folder (CampaignSaves; files A/B/C = slots 1/2/3), null = every file empty
        // CLOUD SAVE (Profile/CloudSync.cs): the platform shells say when the app leaves the screen and comes back. A
        // change goes up when it is saved, so a pause has nothing to send as a rule: it only lets the connection go a
        // little later. Back in front, the connection is made again and the hub says at once what another device saved.
        public static void CloudResume() => MphRecomp.Profile.CloudSync.Current?.Foreground();

        // wait: the app is quitting (a last look at the files, a short wait for a put on its way, the connection closed)
        public static void CloudFlush(string why, bool wait = false)
        {
            if (wait) MphRecomp.Profile.CloudSync.Current?.Close(why);
            else MphRecomp.Profile.CloudSync.Current?.Background(why);
        }

        public static FrontendSession Load(string fileSystemRoot, string lang = "en", string? settingsPath = null, string? modsDir = null,
            string? savesDir = null, MenuHeadStart? ahead = null)
        {
            var clock = System.Diagnostics.Stopwatch.StartNew(); // (each part's time, one line in the log at the end)
            double last = 0;
            string parts = "";
            void Part(string name)
            {
                double now = clock.Elapsed.TotalMilliseconds;
                parts += FormattableString.Invariant($"{(parts.Length > 0 ? ", " : "")}{name} {now - last:0}");
                last = now;
            }
            if (settingsPath != null) MphRecomp.Arenas.EchoesArena.ImportRoot ??= Path.GetDirectoryName(settingsPath); // the in-app imports' folder (IMPORT GAMES' root): imported Echoes arenas list in the multiplayer menu
            // the imported arenas join the room table on a worker while the menus are built: the multiplayer pages need them, and
            // waited for them (~280 ms of work on the Odin, so it starts first)
            System.Threading.Tasks.Task.Run(static () =>
            {
                try { _ = MphRecomp.Multiplayer.MatchArenas.All; }
                catch (Exception) { /* a head start only: whoever needs the list next reports any real problem */ }
            });
            ahead ??= MenuHeadStart.Begin(settingsPath, modsDir);
            MenuFile file = MenuFile.Load(Path.Combine(fileSystemRoot, "frontend", "metroidhunters.bin"));
            var textures = new UiTextureCache();
            // the menus' two big pictures drawn in code (tens of ms each): SINGLE CARD PLAY's page froze for the first (Odin)
            textures.MakeAhead(LicenseDoorPicture.Key, LicenseDoorPicture.Draw);
            textures.MakeAhead(DiscordLogo.Key, DiscordLogo.DrawForMenus);
            MenuStrings strings = MenuStrings.Load(fileSystemRoot, lang);
            // Options' RUMBLE PAK / SHOW MY STATS values: the game writes its own ON/OFF text over these placeholders
            // (found by text -- the string ids differ between revisions)
            int off = IndexOf(strings, "OFF");
            if (off >= 0)
            {
                foreach (string placeholder in new[] { "rumb", "priv" })
                {
                    int id = IndexOf(strings, placeholder);
                    if (id >= 0) strings.Fill(id, strings[off]);
                }
            }
            Part("pages and text");
            var recomp = new RecompMenus(file, strings, Config.RecompSettings.Load(settingsPath), settingsPath, modsDir, ahead);
            recomp.SavesDir = savesDir; // (CAMPAIGN TROOPER TYPE: shown with a Trooper file)
            try
            {
                using (MphRecomp.Import.ImportedContent.OneLook()) recomp.Install();
            }
            catch (Exception ex)
            {
                // a ROM whose menus we can't build on: the game's own menus still work, without MODS / RECOMP
                Console.Error.WriteLine("recomp menus not installed: " + ex.Message);
            }
            Part("our pages");
            AudioOptions? audio = AudioOptions.Install(file, strings, fileSystemRoot, recomp.Settings, recomp.SaveSettings);
            var engine = new MenuEngine(file, strings, new MenuWidgets(file, textures), new MenuFont(textures));
            Part("font and widgets");
            engine.Sounds = MenuSounds.Load(fileSystemRoot); // the button sounds, per page and item, from this ROM
            recomp.ApplySounds(engine.Sounds); // the recomp pages' back buttons etc. sound like the ROM's
            // USA rev 1's file select list is out of step with its page: give it rev 0's sounds (owner, 2026-10-03)
            if (engine.Sounds.RealignFileSelect(file)) Console.WriteLine("menu sounds: file select list realigned (rev 1 order)");
            Part("button sounds");
            var files = new FileSelect(savesDir);
            if (settingsPath != null) files.HdRoot = Path.Combine(Path.GetDirectoryName(settingsPath)!, "hd"); // (the Trooper on a new file)
            if (!files.Bind(file, strings)) Console.Error.WriteLine("file select: this ROM's page 24 isn't the expected layout");
            else if (files.CopyCall < 0) Console.Error.WriteLine("file select: no COPY / DELETE buttons found on page 24");
            // IMPORT / EXPORT sounds like COPY (both open a box)
            if (files.TransferItem >= 0 && files.TransferSoundItem >= 0)
            {
                engine.Sounds.ItemLike(FileSelect.Page, files.TransferItem, FileSelect.Page, files.TransferSoundItem);
            }
            recomp.DsSaveTransfer = () => files.Transfer(engine, strings); // SECOND HUNT SETTINGS > IMPORT/EXPORT DS SAVE
            Part("file select");
            var multiplayer = new MultiplayerMenu();
            if (!multiplayer.Bind(file, strings)) Console.Error.WriteLine("multiplayer menu: this ROM's pages 25-38 aren't the expected layout (old lobby)");
            if (settingsPath != null) multiplayer.ProfileDir = Path.GetDirectoryName(settingsPath); // the Hunter License (hunter_license.json) beside recomp_settings.json
            multiplayer.ModsDir = modsDir; // GAME MODE's mod modes (MultiplayerMenu.ModModes.cs)
            multiplayer.SavesDir = savesDir; // vanilla's unlocks from the campaign's files (defeated hunters, gateways)
            recomp.ProfileLicense = () => multiplayer.License; // APP > FILES: EXPORT / IMPORT PROFILE (RecompMenus.Profile.cs)
            // (asked for when it is used: files.ExportFile is set in the session's constructor below, so a copy taken here
            // was null and EXPORT PROFILE only ever said "work in progress."; owner 2026-12-15, walk step 6)
            recomp.ExportFile = path => files.ExportFile?.Invoke(path);
            if (settingsPath != null && savesDir != null)
            {
                // CLOUD SAVE (docs/PROFILE_SYNC.md Phase 2): its worker syncs; the menus merge (RecompMenus.Cloud.cs)
                MphRecomp.Profile.CloudSync.Current = new MphRecomp.Profile.CloudSync(Path.GetDirectoryName(settingsPath)!, savesDir,
                    settingsPath, () => multiplayer.License, () => recomp.Settings, () => RecompMenus.CloudServerUri, RecompMenus.GameApp);
                // 9.3 L1 + L2: the map list's short connections (reports, uploads, browse), and takedowns pushed to a hub session
                MapListLink.Configure(Path.GetDirectoryName(settingsPath)!, () => multiplayer.License?.Name, () => RecompMenus.CloudServerUri, RecompMenus.GameApp);
                MphRecomp.Online.OnlineClient.MapBlocksReceived = e => MphRecomp.Arenas.Editor.MapBlocklist.Set(e);
            }
            // (a DS save's license comes in from the license card's IMPORT SAVE, not the file select: owner 2026-11-06)
            files.ExportUnlocks = multiplayer.DsSaveUnlocks;
            multiplayer.UnlockEverything = () => recomp.Settings.UnlockEverything; // RECOMP SETTINGS > UNLOCKS
            multiplayer.MusicSettings = () => recomp.Settings; // the rules pages' MUSIC row (RECOMP SETTINGS' match music)
            multiplayer.SaveMusicSettings = recomp.SaveSettings;
            multiplayer.OpenSongs = recomp.OpenLobbySongs; // its MUSIC box: RECOMP SETTINGS' song list, as MATCH MUSIC
            var ending = new GameEnding();
            multiplayer.EndingPercent = () => ending.Current?.CompletePercent; // the license card's octolith (100%)
            if (!ending.Bind(file)) Console.Error.WriteLine("ending: this ROM's results page (49) isn't the expected layout");
            var session = new FrontendSession(fileSystemRoot, engine, textures, recomp, files, FindBeginGameCall(file, strings),
                MenuPopup.Load(fileSystemRoot, textures), audio, multiplayer, ending);
            if (settingsPath != null) session.Movies.ProfileDir = Path.GetDirectoryName(settingsPath); // movies_seen.json beside recomp_settings.json
            recomp.ProfileImported = () =>
            {
                session.Movies.Refresh();
                multiplayer.LicenseChanged();
                files.SavesChanged(); // (the file select, when it is the page showing: FileSelect.TickSaves)
            };
            session.Movies.UnlockEverything = () => recomp.Settings.UnlockEverything; // RECOMP SETTINGS > UNLOCKS opens every movie
            MphRecomp.Media.MoviePlayer.Opened = session.Movies.MarkPlayed; // every movie the app plays from now on opens its tile
            recomp.TakeHeadStart(); // (done by now: the mods and the suits, read on workers)
            Part("multiplayer and the rest");
            Console.WriteLine($"front end menus: {parts} ms");
            return session;
        }

        private static int IndexOf(MenuStrings strings, string text)
        {
            for (int i = 0; i < strings.RomCount; i++)
            {
                if (strings[i] == text) return i;
            }
            return -1;
        }

        // BEGIN GAME's callback id: page 14's "BEGIN GAME" text item fires it once its fade-out finishes (found by
        // its text, like the rest of the file select pipeline is found by content -- see FileSelect.Bind). Falls back
        // to the USA rev 0 value (14, also the case label below relied on before this) if the text isn't there.
        private static int FindBeginGameCall(MenuFile file, MenuStrings strings)
        {
            if (file.Pages.Count <= FileSelect.BeginGamePage) return 14;
            foreach (MenuItem it in file.Pages[FileSelect.BeginGamePage].Items)
            {
                bool isBeginGame = false;
                foreach (MenuItemState s in it.States)
                {
                    if (s.Text != null && strings[s.Text.StringId] == "BEGIN GAME") { isBeginGame = true; break; }
                }
                if (!isBeginGame) continue;
                foreach (MenuAction a in it.Actions)
                {
                    if (a.Calls.Count > 0) return a.Calls[0].B;
                }
            }
            return 14;
        }

        // Booting at page 0 starts like the game: the screens are held fully white (master brightness) for 28 ticks,
        // then the white fades off over 15 while the white Nintendo screen begins (measured on the real game: white
        // until display frame ~62, clear by ~92).
        private const int BootWhiteHold = 28, BootWhiteFade = 15;
        private int _bootTicks = -1;

        // The logo pages' load pauses: the game makes the next logo page current (page state 0) and draws nothing while
        // its models load, then starts it -- the page music (DRONE, from P2) keeps running, so without these the logos
        // drift ahead of it (the owner: the music "ends late" against the logos). BizHawk USA rev 1 from power-on
        // (2026-10-01), DS frames in state 0: P2 17 (P1's ESRB fade-out, which our engine plays before entering P2), P3 4,
        // P4 7, P5 10. In ticks, set so each page starts as long after the music as vanilla's (our page bodies run a tick
        // or two longer than vanilla's state 1): P2 +0.267 s, P3 +8.06 (8.040), P4 +14.54 (14.542), P5 +21.06 (21.078),
        // the movie +29.285 (29.285).
        private static readonly Dictionary<int, int> LogoLoadHold = new() { [2] = 1, [3] = 2, [4] = 2, [5] = 3 };
        private bool _bootLogos;
        private int _loadHold;

        // one menu tick = two DS frames (59.8261 Hz: 560190 of the 33513982 Hz bus clock each), not exactly 1/30 s: the
        // logos' 29 s ran 0.08 s short of the DS (and of their music) at 30.000 Hz
        private const double TickSeconds = 2 * 560190 / 33513982.0;

        public void Start(int page = 0)
        {
            // back from an ending (ReturnPage): these credits are the ending's, not Options'
            if (page == GameEnding.CreditsPage && GameEnding.Pending != null)
            {
                Ending.Current = GameEnding.Pending;
                GameEnding.Pending = null;
                Log?.Invoke($"ending: {(Ending.Current.Good ? "good" : "bad")}, credits then the results page");
            }
            if (page == 0)
            {
                // SETTINGS > APP > STARTUP (owner 2026-10-29): skip the white, the NINTENDO/ACTIMAGINE screen and the ESRB
                // notice (to the NINTENDO PRESENTS logos, page 2), and with SKIP INTRO the logos and the movie too (call 8's
                // own end: the title, page 13)
                if (Recomp.Settings.SkipBootLogos)
                {
                    bool intro = Recomp.Settings.SkipIntro;
                    Log?.Invoke(intro ? "boot: logos + intro skipped (setting)" : "boot: logos skipped (setting)");
                    _bootLogos = !intro;
                    Menu.Enter(intro ? 13 : 2);
                    return;
                }
                _bootTicks = 0;
                _bootLogos = true;
                return;
            }
            Menu.Enter(page);
        }

        // Advance by real time at the menu's fixed rate; returns the ticks run (capped so a stall doesn't fast-forward).
        public int Update(double seconds)
        {
            _clock += seconds;
            int ticks = 0;
            double step = TickSeconds;
            while (_clock >= step && ticks < 8)
            {
                _clock -= step;
                Tick();
                ticks++;
            }
            if (ticks == 8) _clock = 0;
            return ticks;
        }

        public void Tick()
        {
            Frame++;
            if (_bootTicks >= 0)
            {
                _bootTicks++;
                if (_bootTicks == BootWhiteHold) Menu.Enter(0);
                if (_bootTicks >= BootWhiteHold + BootWhiteFade) _bootTicks = -1;
                if (Menu.Page == null) return;
            }
            if (_loadHold > 0)
            {
                _loadHold--;
                return;
            }
            Menu.Tick();
            Popup?.Tick();
            Files.Tick(); // a picked DS save's answer (FileSelect.DsSavePicked)
            Files.TickSaves(Menu, Menu.Strings); // CLOUD SAVE changed the files under the file select
            TickCrashNotice();
            TickUpdateCheck();
            TickLaunchCheck();
            // owner 2026-12-07: the import copies' check runs in a process of its own (ImportGames.StartElsewhere), so it starts
            // as soon as the menus run instead of waiting for the main menu; the box after it still waits (TickNewContent)
            if (ImportGames.StartElsewhere != null) Recomp.Import.StartKeptCheck();
            TickStaleImports();
            TickNewContent();
            TickImportUpdates();
            Recomp.Tick();
            TickScrollStick();
            TickHold();
            Multiplayer.Tick(Menu);
            TickGrooves();
            if (_hostGoTo != -1 && --_hostDelay <= 0)
            {
                int page = _hostGoTo;
                _hostGoTo = -1;
                Menu.GoTo(page);
            }
        }

        private void GoToLater(int page, int frames)
        {
            _hostGoTo = page;
            _hostDelay = frames;
        }

        // ---- input ----

        // the focus frame shows once the player uses buttons, and goes away when they touch the screen
        private bool _showFocus;

        // the host is playing a movie over the menus (FrontendRenderer.DrawMovie runs the input with this on): a press, a
        // D-pad push or a touch down only asks to skip it, the menus behind stay put; a release or a drag skips nothing
        public bool MovieUp { get; set; }
        public bool SkipMovieAsked { get; set; }
        // Y over a movie: its two-screen layout, as in the campaign's cutscenes; never a skip (owner 2026-12-26)
        public bool MovieLayoutAsked { get; set; }

        public void SetCutsceneLayout(string layout)
        {
            Settings.CutsceneLayout = layout;
            Recomp.SaveSettings();
        }

        private bool MovieInput()
        {
            if (MovieUp) SkipMovieAsked = true;
            return MovieUp;
        }

        // a tool drawn over the menus that takes their input while it's up (the App's main-menu CUSTOMIZE HUD,
        // MenuHudPreview.cs): the menus get none of it meanwhile
        public IMenuInputOverlay? InputOverlay { get; set; }

        public void Press(MenuKeys keys)
        {
            if (InputOverlay is { } overlay) { overlay.Press(keys); return; }
            if (MovieUp && keys == MenuKeys.Y) { MovieLayoutAsked = true; return; }
            if (MovieInput()) return;
            _showFocus = true;
            if (Recomp.CaptureDevice != null) return; // the control customizer is waiting: the host sends it the press
            if (PopupOpen)
            {
                Popup!.Press(keys);
                return;
            }
            if (SkipBootPage()) return;
            // "create a new game in this slot?": its check / cross are touch buttons in the data; A takes the check
            if (keys == MenuKeys.A && Menu.Page == Menu.File.Pages[FileSelect.Page] && Files.DialogOpen(Menu))
            {
                // the game's A here is the check button's own action, so its sound (CREATE_CONFIRM_SCR on both revs)
                int confirm = CreateConfirmSound();
                if (Files.CreateFile(Menu, Menu.Strings))
                {
                    Log?.Invoke($"file select: created file {(char)('A' + Files.FocusedSlot)}");
                    if (confirm != 0) OnSound(Menu, confirm, "create file (A)");
                }
                return;
            }
            // (the results page after an ending: its OK is touch only, as vanilla's -- A does nothing there, BizHawk USA
            // rev 1 2026-10-07: A held on page 49 for 100 frames, no call 206; a tap on OK makes it)
            if (Multiplayer.CapturePress(Menu, keys)) return; // (the skin chooser, D9)
            Menu.Press(keys);
        }

        // Escape on a PC keyboard (DesktopInput): on the title (TOUCH TO START, page 13) it asks "quit to the desktop?", the
        // same as the corner's QUIT TO DESKTOP button (finRatman's report; owner 2026-11-26 "on the touch to start screen
        // specifically"). Everywhere else, and with the ask up (its NO), it's B as before. _quitShown: the button is drawn
        // (title, PC, no popup)
        public void PressEscape()
        {
            if (InputOverlay == null && !MovieUp && Recomp.CaptureDevice == null && !PopupOpen && _quitShown
                && Menu.Page?.Index == 13 && Menu.PendingPage < 0)
            {
                Recomp.AskQuitToDesktop();
                return;
            }
            Press(MenuKeys.B);
        }

        // a PC keyboard on the name keyboard / address keypad (MultiplayerMenu.TypeChar): true while one is up and no popup
        // or customizer wait is over it -- the host then sends characters here, and Backspace / Enter to TypeKey
        // (also a rules page's number box being typed in: MultiplayerMenu.ValueEdit.cs)
        public bool Typing => Recomp.CaptureDevice == null && (PopupOpen ? Popup!.TakesText : Menu.Page != null
            && (Multiplayer.TypingPage(Menu.Page.Index) || Multiplayer.Editing(Menu)));

        public void TypeChar(char c)
        {
            if (InputOverlay != null || MovieInput()) return;
            if (PopupOpen && Popup!.TakesText) { Popup.TypeChar(c); return; } // a box in a popup (the map report's note)
            if (Recomp.CaptureDevice != null || PopupOpen || Menu.Page == null) return;
            if (Multiplayer.TypingPage(Menu.Page.Index)) Multiplayer.TypeChar(Menu, c);
            else Multiplayer.TypeEditChar(Menu, c); // a digit on a rules page starts editing its number box
        }

        public void TypeKey(bool backspace)
        {
            if (InputOverlay != null || MovieInput()) return;
            if (PopupOpen && Popup!.TakesText) { Popup.TypeKey(backspace); return; }
            if (Typing && !Multiplayer.EditKey(Menu, backspace)) Multiplayer.TypeKey(Menu, backspace);
        }

        public void Navigate(int dx, int dy)
        {
            if (InputOverlay is { } overlay) { overlay.Navigate(dx, dy); return; }
            if (MovieInput()) return;
            _showFocus = true;
            if (Recomp.CaptureDevice != null) return;
            if (PopupOpen)
            {
                Popup!.Navigate(dx, dy);
                return;
            }
            if (Multiplayer.CaptureNavigate(Menu, dx, dy)) return;
            Multiplayer.RuleStepped = false;
            if (dx == 0 && (Recomp.FriendsEdgeStep(Menu, dy) || Recomp.HubEdgeStep(Menu, dy))) // (ALL FRIENDS: up / down past the rows on screen scrolls the list)
            {
                _holdArrow = false;
                _holdFrames = 0;
                return;
            }
            Menu.Direction(dx, dy);
            _holdArrow = dy == 0 && Multiplayer.RuleStepped;
            _holdFrames = 0;
        }

        // ---- a held arrow (F1, owner 2026-10-24): the match rules' number rows step again while their arrow is held, the
        // D-pad / left stick (the shells send left / right as it changes, 0 = let go: the Odin's D-pad is a HAT axis with
        // no key repeat) or a finger on the touch screen's arrow; faster the longer it's held, stopping at the row's end ----

        private int _holdX, _holdFrames;
        private bool _holdArrow; // the last push stepped a rule row
        private bool _touchHeld; // ... and a finger is still down on its arrow
        private float _touchHoldX, _touchHoldY;

        // a tap that notes whether it stepped a rule row
        private void TouchArrow(float x, float y)
        {
            Multiplayer.RuleStepped = false;
            TouchCanvas(x, y);
            _holdArrow = Multiplayer.RuleStepped;
            _holdFrames = 0;
        }

        public void HoldDirection(int dx)
        {
            if (InputOverlay != null) return;
            if (dx == _holdX) return;
            _holdX = dx;
            _holdFrames = 0;
        }

        // ticks held before the first repeat, then between repeats: 1/3 s, then 10 a second, 20 after 1 s, 30 after 2 s
        private static int HoldGap(int held) => held < 80 ? 6 : held < 140 ? 3 : 2;
        private const int HoldDelay = 20;

        private void TickHold()
        {
            bool touch = _touchHeld;
            if (!_holdArrow || (!touch && _holdX == 0)) return;
            if (PopupOpen || Recomp.CaptureDevice != null)
            {
                _holdArrow = _touchHeld = false;
                return;
            }
            _holdFrames++;
            if (_holdFrames < HoldDelay || (_holdFrames - HoldDelay) % HoldGap(_holdFrames) != 0) return;
            int frames = _holdFrames;
            MultiplayerMenu.HeldRepeat = true;
            // the repeat's sounds wait until the step is known: a value stopped at its row's end makes none (owner 2026-10-26)
            _heldSounds = new List<(int, string, MenuEngine)>();
            Multiplayer.RuleMoved = false;
            try
            {
                if (touch) TouchArrow(_touchHoldX, _touchHoldY);
                else Navigate(_holdX, 0);
            }
            finally
            {
                MultiplayerMenu.HeldRepeat = false;
                List<(int, string, MenuEngine)> held = _heldSounds;
                _heldSounds = null;
                if (Multiplayer.RuleMoved)
                {
                    foreach ((int id, string why, MenuEngine menu) in held) OnSound(menu, id, why);
                }
            }
            if (touch) _touchHeld = _holdArrow;
            _holdFrames = frames; // (the repeat's own press restarted the count)
        }

        // a touch at canvas pixel (x, y) for the canvas last passed to Build
        public void TouchCanvas(float x, float y)
        {
            if (InputOverlay is { } overlay) { overlay.Touch(x, y); return; }
            if (MovieInput()) return;
            if (SkipBootPage()) return;
            if (_placements == null) return;
            if (Recomp.CaptureDevice != null)
            {
                Recomp.CancelCapture(); // a touch while the customizer waits: keep the buttons as they are
                return;
            }
            if (PopupOpen)
            {
                int region = _layout.RegionOf(PopupCentreX, PopupCentreY);
                if (region >= 0)
                {
                    (float mx, float my) = _placements[region].ToMenu(x, y);
                    Popup!.Touch(mx, -my);
                }
                return;
            }
            // The boot logos and the credits (Overlay) draw both DS screens in one spot, and their taps in the data (skip
            // the logos, end a credits page) cover the whole touch screen: a tap anywhere on the canvas is a touch-screen
            // tap there, clamped onto it (owner 2026-10-07: NINTENDO PRESENTS "responds to a but not taps" -- the top
            // screen's region, first in the list, took the tap as a top-screen point)
            if (_layout.Kind == LayoutKind.Overlay)
            {
                int touch = -1;
                for (int i = 0; i < _placements.Length; i++)
                {
                    if (_layout.Regions[i].Y1 > MenuLayout.BottomY1) continue; // (a top-screen region)
                    (float mx, float my) = _placements[i].ToMenu(x, y);
                    bool inside = _layout.Regions[i].Contains(mx, my);
                    if (touch < 0 || inside) touch = i;
                    if (inside) break;
                }
                if (touch >= 0)
                {
                    LayoutRegion r = _layout.Regions[touch];
                    (float mx, float my) = _placements[touch].ToMenu(x, y);
                    _showFocus = false;
                    TouchMenu(Math.Clamp(mx, r.X0, r.X1), Math.Clamp(my, r.Y0, r.Y1) + 192);
                    return;
                }
            }
            // the title (TOUCH TO START): the corner's QUIT TO DESKTOP (PC: Windows, Linux) asks; any other tap anywhere starts
            bool title = Menu.Page?.Index == 13;
            if (title && _quitShown && x >= _quitX0 && x <= _quitX1 && y >= _quitY0 && y <= _quitY1)
            {
                Recomp.AskQuitToDesktop();
                return;
            }
            // each region the tap falls in, in order: the first with a button of its own there takes it; else the page's
            // own actions in the first, as before (TouchInRegion)
            int first = -1;
            float fx = 0, fy = 0;
            for (int i = 0; i < _placements.Length; i++)
            {
                (float mx, float my) = _placements[i].ToMenu(x, y);
                if (!_layout.Regions[i].Contains(mx, my)) continue;
                _showFocus = false;
                if (first < 0) (first, fx, fy) = (i, mx, my);
                if (!TouchRegionCheck) break;
                if (TouchMenu(mx, my + 192, i, pageActions: false)) return;
            }
            if (first >= 0 && TouchMenu(fx, fy + 192, first, pageActions: true)) return;
            if (!title)
            {
                // (a report's "the button doesn't work": did the touch arrive, and where?)
                Log?.Invoke($"touch at ({x:0}, {y:0}): nothing there on page {Menu.Page?.Index ?? -1}");
                return;
            }
            // a tap outside every region, or one the top screen's part of the page didn't answer: the touch screen's centre
            for (int i = 0; i < _placements.Length; i++)
            {
                LayoutRegion r = _layout.Regions[i];
                if (r.Y1 > MenuLayout.BottomY1) continue; // (a top-screen region)
                _showFocus = false;
                TouchMenu((r.X0 + r.X1) / 2, (r.Y0 + r.Y1) / 2 + 192, i, pageActions: true);
                return;
            }
        }

        // ---- drags, the mouse wheel and the right stick: a section page's list (CONTROLS, SECOND HUNT SETTINGS' tabs;
        // RecompMenus.SectionScroll.cs, owner 2026-10-17: "scrolls with scroll wheel, right stick, and with finger scrolling
        // on touch screen and by grabbing the scroll bar with finger or mouse") ----

        private bool _pressHeld, _pressDragging;
        private float _pressX, _pressY, _pressMenuY, _pressSlop;
        private int _pressRegion = -1;
        private float _wheelRows, _stickY, _stickRows;
        private const float DragSlop = 4, BarSlop = 1; // menu units a held touch moves before it's a drag, not a tap
        private const float WheelRows = 2; // rows per wheel notch
        private const float StickDead = 0.3f, StickSlowRows = 4, StickFastRows = 18; // the right stick's rows a second, past its dead zone

        // Two fingers on the screen (GameActivity): only a tool over the menus uses them (CUSTOMIZE HUD sizes its part)
        public void PinchCanvas(float span, int kind)
        {
            if (InputOverlay is { } overlay) overlay.Pinch(span, kind);
        }

        // A touch's down (kind 0), move (1), up (2) and cancel (3: no tap) at canvas pixel (x, y). Down on a section page's rows or scroll bar
        // waits: moving drags the list (or the bar's thumb), lifting without a drag is the tap it would have been. Anywhere
        // else the down is the tap at once, as TouchCanvas(x, y)
        public void TouchCanvas(float x, float y, int kind)
        {
            if (InputOverlay is { } overlay) { overlay.Touch(x, y, kind); return; }
            if (MovieUp)
            {
                if (kind == 0) SkipMovieAsked = true;
                _pressHeld = _touchHeld = false;
                return;
            }
            if (kind == 0)
            {
                _pressHeld = _pressDragging = _touchHeld = false;
                if (!SectionPress(x, y))
                {
                    TouchArrow(x, y);
                    if (_holdArrow) (_touchHeld, _touchHoldX, _touchHoldY) = (true, x, y);
                }
                return;
            }
            if (kind >= 2) _touchHeld = false;
            if (!_pressHeld || _placements == null || _pressRegion >= _placements.Length) return;
            (_, float my) = _placements[_pressRegion].ToMenu(x, y);
            if (kind == 1)
            {
                if (!_pressDragging && MathF.Abs(my - _pressMenuY) >= _pressSlop) _pressDragging = true;
                if (_pressDragging)
                {
                    _showFocus = false;
                    Recomp.SectionDrag(Menu, my);
                }
                return;
            }
            _pressHeld = false;
            if (!_pressDragging && kind == 2) TouchCanvas(_pressX, _pressY);
        }

        // a down that lands on a section page's rows or bar (RecompMenus.SectionGrab): held for TouchCanvas(x, y, 1 / 2)
        private bool SectionPress(float x, float y)
        {
            if (_placements == null || Recomp.CaptureDevice != null || PopupOpen || Menu.Page == null
                || !(RecompMenus.IsSectionMenuPage(Menu.Page) || Recomp.ListScrolls(Menu))) return false; // (+ the online CHAT log, ALL FRIENDS)
            for (int i = 0; i < _placements.Length; i++)
            {
                (float mx, float my) = _placements[i].ToMenu(x, y);
                if (!_layout.Regions[i].Contains(mx, my)) continue;
                int grab = Recomp.SectionGrab(Menu, mx, my);
                if (grab == 0) return false;
                (_pressHeld, _pressX, _pressY, _pressMenuY, _pressRegion) = (true, x, y, my, i);
                _pressSlop = grab == 2 ? BarSlop : DragSlop;
                return true;
            }
            return false;
        }

        private bool SectionScrolls => Menu.Page != null && (RecompMenus.IsSectionMenuPage(Menu.Page) || Recomp.ListScrolls(Menu)) && !PopupOpen && Recomp.CaptureDevice == null;

        // the mouse wheel: notches up (+) scroll the list up, a couple of rows a notch (a touchpad's fractions add up)
        public void ScrollWheel(float notches)
        {
            if (InputOverlay is { } overlay) { overlay.ScrollWheel(notches); return; }
            if (PopupOpen && notches != 0) { Popup!.Scroll(notches > 0 ? -1 : 1); return; } // (a message taller than the screen: MenuPopup.Scroll)
            if (!SectionScrolls) return;
            _wheelRows -= notches * WheelRows;
            int rows = (int)_wheelRows;
            _wheelRows -= rows;
            Recomp.SectionScrollBy(Menu, rows);
        }

        // the right stick's up / down (+ down, -1..1; the shells send it as it changes): scrolls while held (Tick)
        public void ScrollStick(float y)
        {
            if (InputOverlay is { } overlay) { overlay.ScrollStick(y); return; }
            float was = _stickY;
            _stickY = MathF.Abs(y) < StickDead ? 0 : Math.Clamp(y, -1, 1);
            if (was == 0 && _stickY != 0) _stickRows = MathF.Sign(_stickY) * 0.99f; // (a push moves a row at once)
        }

        private void TickScrollStick()
        {
            if (_stickY == 0 || !SectionScrolls)
            {
                _stickRows = 0;
                return;
            }
            float push = (MathF.Abs(_stickY) - StickDead) / (1 - StickDead);
            _stickRows += MathF.Sign(_stickY) * (StickSlowRows + (StickFastRows - StickSlowRows) * push * push) * (float)TickSeconds;
            int rows = (int)_stickRows;
            _stickRows -= rows;
            Recomp.SectionScrollBy(Menu, rows);
        }

        // A tap through region `region` doesn't take a button whose touch rectangle (text coordinates) sits wholly in
        // another region: that button is drawn there, elsewhere on the canvas, and the tap only maps onto its menu
        // coordinates because the regions overlap (owner 2026-10-10: ONLINE PLAY's back arrow took taps on the panel
        // above it, the REPLAYS layout's rows region covering the back corner's menu space). Rectangles spanning regions
        // (a whole screen's "touch to start") take a tap from anywhere, as before.
        internal static bool TouchRegionCheck = true; // (off: as before 2026-10-10, for the tools)

        private bool TouchInRegion(int region, float mx, float my, float x0, float y0, float x1, float y1)
            => !TouchRegionCheck || _layout.Takes(_placements, region, mx, my, x0, y0 - 192, x1, y1 - 192);

        // a touch at DS touch-screen pixel (x, y), y down, as the DS reads it (tools and tests: no layout involved)
        public void TouchDs(float x, float y)
        {
            if (InputOverlay != null || SkipBootPage()) return;
            _showFocus = false;
            if (PopupOpen) Popup!.Touch(x, y);
            else TouchMenu(x, 192 - y);
        }

        // Skipping the first boot screens (owner 2026-10-07, Reports R17: "I want to be able to skip through the act imagine
        // logo and the esrb notice"): vanilla waits out the white NINTENDO / ACTIMAGINE screen (page 0, ~5 s) and the ESRB
        // notice (page 1, a 90-tick timer); here any key or touch moves on to the next, as each page's own end does (call
        // 7, the ESRB timer), and a press in the white before page 0 goes straight to the ESRB notice. From page 2 on the
        // data's own skip takes over (any key or touch: call 8, the intro movie, which skips too).
        private bool SkipBootPage()
        {
            if (Paused || Menu.PendingPage >= 0) return false;
            if (_bootTicks >= 0 && Menu.Page == null)
            {
                _bootTicks = -1;
                Menu.Enter(0);
            }
            else if (Menu.Page?.Index is not (0 or 1))
            {
                return false;
            }
            int page = Menu.Page!.Index;
            _bootTicks = -1; // (the boot's white, if a press comes while it fades)
            Log?.Invoke($"boot: page {page} skipped");
            Menu.GoTo(page + 1);
            return true;
        }

        // a touch in the engine's text space; Options' greyed RUMBLE PAK (State5, no touch in the game) answers with the
        // WORK IN PROGRESS box instead of nothing
        // `region`: the layout region the tap landed in (TouchInRegion), -1 = no layout; true when something took it
        private bool TouchMenu(float x, float y, int region = -1, bool pageActions = true)
        {
            if (Multiplayer.CaptureTouch(Menu, x, y)) return true; // (the skin chooser and lobby badges, D9)
            if (Menu.Page?.Index == OptionsPage && Menu.DisabledItemAt(x, y) >= 0)
            {
                ShowWorkInProgress("rumble pak");
                return true;
            }
            return Menu.Touch(x, y, region < 0 ? null : (x0, y0, x1, y1) => TouchInRegion(region, x, y - 192, x0, y0, x1, y1), pageActions);
        }

        // ---- WORK IN PROGRESS: a press with nothing behind it yet gets the game's message box with one check ----

        public const string WorkInProgressText = "work in progress.";

        // pages whose presses with no handler are features still to come: Options (ERASE ALL DATA)
        private static readonly int[] WorkInProgressPages = { OptionsPage };

        private void ShowWorkInProgress(string what)
        {
            Log?.Invoke($"work in progress: {what}");
            Popup?.Inform(WorkInProgressText);
        }

        // ---- MR1 V1 (docs/MULTIPLAYER_RELIABILITY.md section 2): once per run, the first time the main menu is up, the
        //      game's box says when an update changed how some imported items are made (IMPORT GAMES marks them UPDATE and a
        //      red badge on their cards and tiles; they aren't used until imported again: Import/ImportedContent.cs) ----

        private const int MainMenuPage = 18;
        public const string StaleImportsText = "an update changed or added some items. update them on import games: a red badge marks them.";
        public const string NewContentText = "new content has been added to the game. you need your rom again to import it: pick it on import games.";
        public const string CopiesLackText = "an update needs files from your rom that your copied files don't have. pick it on import games, then press update copies.";
        private bool _staleImportsChecked, _newContentChecked;

        // the last run crashed: offer its report once on the main menu, before the other startup boxes (docs/RELEASE.md, crash
        // reports). The host says whether there's a report the player hasn't been offered (Android CrashLog.HasUnseen) and marks
        // it offered; YES goes to the same sheet as RECOMP SETTINGS' crash log row (Desktop: the crash folder, the report
        // selected; DesktopCrashLog.HasUnseen since 12-10). Null hooks never ask.
        public static Func<bool>? CrashUnseen { get; set; }
        public static Action? CrashSeen { get; set; }
        public const string CrashNoticeText = "the game closed unexpectedly last time. share its crash report?";
        private static bool _crashChecked; // per process: the shell coming back from a game doesn't ask again


        private void TickCrashNotice()
        {
            if (_crashChecked || Popup == null || PopupOpen || Paused || Menu.PendingPage >= 0 || Menu.Page?.Index != MainMenuPage) return;
            _crashChecked = true;
            bool unseen;
            try
            {
                unseen = CrashUnseen?.Invoke() ?? false;
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
            {
                return;
            }
            if (!unseen) return;
            Log?.Invoke("crash: the last run left a report -- offered to share it");
            Popup.Ask(CrashNoticeText, yes =>
            {
                if (yes) Request?.Invoke(new FrontendRequest(FrontendRequestKind.ShareCrashLog)); // the sheet marks it seen
                else
                {
                    try { CrashSeen?.Invoke(); }
                    catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException) { } // asks again next start
                }
            });
        }


        private void TickStaleImports()
        {
            if (_staleImportsChecked || Popup == null || PopupOpen || Paused || Menu.PendingPage >= 0 || Menu.Page?.Index != MainMenuPage) return;
            _staleImportsChecked = true;
            int stale;
            try
            {
                stale = 0;
                foreach (MphRecomp.Import.ImportGameInfo g in Recomp.Import.Service?.Games ?? Array.Empty<MphRecomp.Import.ImportGameInfo>())
                {
                    foreach (MphRecomp.Import.ImportItemInfo i in g.Items) if (ImportGames.Counted(g, i) && ImportGames.NeedsUpdate(i)) stale++;
                }
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
            {
                return;
            }
            if (stale == 0) return;
            Log?.Invoke($"imports: {stale} stale item(s) -- asked to import again");
            Popup.Inform(StaleImportsText);
        }

        // owner 2026-10-26: an update that added content the copied import files don't hold says so on the main menu (after the
        // stale-items box), only when the game's rom isn't picked and present
        private void TickNewContent()
        {
            if (!_staleImportsChecked || _newContentChecked || Popup == null || PopupOpen || Paused || Menu.PendingPage >= 0 || Menu.Page?.Index != MainMenuPage) return;
            // owner 2026-10-30: the copies' check (ImportGames.StartKeptCheck) finds what an update needs that the copied files
            // don't hold; the box waits for it (it only has work once per update)
            Recomp.Import.StartKeptCheck();
            if (!Recomp.Import.KeptCheckDone) return;
            _newContentChecked = true;
            int n, lacking;
            try
            {
                n = Recomp.Import.NewContentNeedingRom();
                lacking = Recomp.Import.CopiesLackingRom();
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
            {
                return;
            }
            if (n > 0)
            {
                Log?.Invoke($"imports: {n} new item(s) need the rom again");
                Popup.Inform(NewContentText);
            }
            else if (lacking > 0)
            {
                Log?.Invoke($"imports: {lacking} item(s) need files the copies lack");
                Popup.Inform(CopiesLackText);
            }
        }

        // IMPORT GAMES, come to from another page: the check or the X for updating what an update made stale (ImportGames.
        // UpdateAll; nothing to update = no box)
        private void TickImportUpdates()
        {
            if (!Recomp.UpdateNoticeDue || Popup == null || PopupOpen || Paused || Menu.PendingPage >= 0) return;
            Recomp.UpdateNoticeDue = false;
            if (Menu.Page == null || !RecompMenus.IsImportCardsPage(Menu.Page)) return;
            try
            {
                Recomp.Import.UpdateAll(null, notice: true);
            }
            catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException)
            {
                Log?.Invoke("imports: update notice skipped (" + ex.Message + ")");
            }
        }

        // ---- RECOMP SETTINGS > UPDATES: a check per press (never on its own); YES downloads, verifies and installs the
        //      update in the game (Update/UpdateCheck.cs, UpdateInstall.cs). Every step answers in the game's box. ----

        private enum UpdateStep { Idle, Checking, Asking, Downloading, Installing }

        private UpdateStep _updateStep;
        private Task<UpdateResult>? _updateCheck;
        private Task<(string? Path, string Error, string Detail)>? _updateDownload;
        private UpdateResult? _updateOffer;
        private volatile float _updateProgress;
        private volatile string? _updateEnd; // the installer's answer (from any thread)
        private int _updateTicks;
        // the checking box stays up at least this long, so a fast answer doesn't flash past
        private const int UpdateMinTicks = 30;

        // owner 2026-10-06: no updating from a running campaign or match (RECOMP SETTINGS from the pause menu)
        public const string UpdateInGameText = "updates are checked from the main menu. quit to it first, then press check.";

        private void CheckForUpdates()
        {
            if (Popup == null || _updateStep != UpdateStep.Idle) return;
            if (Paused)
            {
                Log?.Invoke("update check: refused in game");
                Popup.Inform(UpdateInGameText);
                return;
            }
            _launchDone = true; // a check by hand answers for this run; the launch check doesn't ask again
            string? feed = Config.RecompSettings.PublicBuild ? null : UpdateHost.DevFeed();
            Log?.Invoke($"update check: {UpdateHost.AppVersion} on {UpdateHost.Platform}" + (feed != null ? $", test feed {feed}" : ""));
            Popup.Busy("checking for updates.", int.MaxValue, () => { });
            _updateStep = UpdateStep.Checking;
            _updateTicks = 0;
            _updateCheck = Task.Run(() => UpdateCheck.RunAsync(UpdateHost.AppVersion, UpdateHost.Platform,
                Config.RecompSettings.PublicBuild, feed));
        }

        private void TickUpdateCheck()
        {
            if (_updateStep == UpdateStep.Idle || Popup == null) return;
            _updateTicks++;
            switch (_updateStep)
            {
            case UpdateStep.Checking when _updateTicks >= UpdateMinTicks && _updateCheck!.IsCompleted:
                UpdateResult result = _updateCheck.IsCompletedSuccessfully
                    ? _updateCheck.Result
                    : new UpdateResult(UpdateStatus.Failed, UpdateHost.AppVersion, Detail: _updateCheck.Exception?.GetBaseException().Message ?? "");
                _updateCheck = null;
                _updateStep = UpdateStep.Idle;
                Log?.Invoke($"update check: {result.Status} latest {result.Latest ?? "-"} {result.Detail}");
                if (!Popup.IsOpen) return; // the box was closed from outside
                OfferUpdate(result);
                break;
            case UpdateStep.Asking when !Popup.IsOpen:
                _updateStep = UpdateStep.Idle; // closed from outside before an answer
                break;
            case UpdateStep.Downloading:
                if (!_updateDownload!.IsCompleted)
                {
                    Popup.SetText($"downloading {_updateOffer!.Latest}. {(int)(_updateProgress * 100)}%");
                    break;
                }
                (string? path, string error, string detail) = _updateDownload.IsCompletedSuccessfully
                    ? _updateDownload.Result
                    : (null, UpdateDownload.Failed, _updateDownload.Exception?.GetBaseException().Message ?? "");
                _updateDownload = null;
                Log?.Invoke($"update download: {(path != null ? "ok " + path : "failed")} {detail}");
                if (path == null)
                {
                    _updateStep = UpdateStep.Idle;
                    Popup.Inform(error);
                    break;
                }
                _updateStep = UpdateStep.Installing;
                _updateEnd = null;
                Popup.SetText($"installing {_updateOffer!.Latest}.");
                UpdateHost.Installer!.Install(path, _updateOffer, message => _updateEnd = message);
                break;
            case UpdateStep.Installing when _updateEnd != null:
                Log?.Invoke("update install: " + _updateEnd);
                Popup.Inform(_updateEnd);
                _updateEnd = null;
                _updateStep = UpdateStep.Idle;
                break;
            }
        }

        private void OfferUpdate(UpdateResult result)
        {
            string text = UpdateCheck.Describe(result, UpdateHost.Platform);
            if (result.Status != UpdateStatus.Available)
            {
                Popup!.Inform(text);
                return;
            }
            if (UpdateHost.Installer == null)
            {
                string url = result.PageUrl!;
                Popup!.Ask(text + " open its download page?", yes =>
                {
                    if (yes) UpdateHost.OpenUrl?.Invoke(url);
                });
                return;
            }
            _updateStep = UpdateStep.Asking;
            Popup!.Ask(text + " update now? the game restarts when it's done.",
                yes =>
                {
                    _updateStep = UpdateStep.Idle;
                    if (yes) StartUpdateDownload(result);
                });
        }

        // ---- the launch check (owner 2026-10-11: "check for an update at launch in the background and alert the user"):
        //      once per run, the same signed check as CHECK, silent unless an update is offered; the offer waits for the
        //      main menu with nothing else up, then asks as CHECK does. RECOMP SETTINGS > UPDATE ALERTS OFF skips it. ----

        // per process, not per session: a shell coming back from a game makes a new session, which mustn't check again
        private static Task<UpdateResult>? _launchCheck;
        private static bool _launchDone;
        private int _launchMenuTicks;
        // how long the main menu has been settled (no box, no page change) before the offer opens over it
        private const int LaunchOfferDelayTicks = 45;

        private void TickLaunchCheck()
        {
            if (_launchDone || Paused || Popup == null) return;
            if (_launchCheck == null)
            {
                string? feed = Config.RecompSettings.PublicBuild ? null : UpdateHost.DevFeed();
                // a dev build asks only its test feed: GitHub's release is the public app, another package than this one
                if (!Settings.CheckUpdatesAtLaunch || (!Config.RecompSettings.PublicBuild && feed == null))
                {
                    _launchDone = true;
                    return;
                }
                Log?.Invoke($"update launch check: {UpdateHost.AppVersion} on {UpdateHost.Platform}" + (feed != null ? $", test feed {feed}" : ""));
                _launchCheck = Task.Run(() => UpdateCheck.RunAsync(UpdateHost.AppVersion, UpdateHost.Platform,
                    Config.RecompSettings.PublicBuild, feed));
                return;
            }
            if (!_launchCheck.IsCompleted) return;
            UpdateResult result = _launchCheck.IsCompletedSuccessfully
                ? _launchCheck.Result
                : new UpdateResult(UpdateStatus.Failed, UpdateHost.AppVersion, Detail: _launchCheck.Exception?.GetBaseException().Message ?? "");
            if (result.Status != UpdateStatus.Available)
            {
                _launchDone = true; // nothing to offer, or no answer: said nothing (CHECK tells why)
                Log?.Invoke($"update launch check: {result.Status} latest {result.Latest ?? "-"} {result.Detail}");
                return;
            }
            bool idle = Menu.Page?.Index == MainMenuPage && Menu.PendingPage < 0 && !Popup.IsOpen && _updateStep == UpdateStep.Idle
                && _bootTicks < 0 && _loadHold <= 0 && _hostGoTo == -1;
            _launchMenuTicks = idle ? _launchMenuTicks + 1 : 0;
            if (_launchMenuTicks < LaunchOfferDelayTicks) return;
            _launchDone = true;
            Log?.Invoke($"update launch check: offering {result.Latest}");
            OfferUpdate(result);
        }

        private void StartUpdateDownload(UpdateResult offer)
        {
            IUpdateInstaller installer = UpdateHost.Installer!;
            string? blocker = installer.Blocker(offer, out Action? fix);
            if (blocker != null)
            {
                Log?.Invoke("update: can't install here: " + blocker);
                Popup!.Inform(blocker, fix);
                return;
            }
            _updateOffer = offer;
            _updateProgress = 0;
            _updateStep = UpdateStep.Downloading;
            Popup!.Busy($"downloading {offer.Latest}. 0%", int.MaxValue, () => { });
            _updateDownload = Task.Run(() => UpdateDownload.RunAsync(offer, installer.DownloadDir, p => _updateProgress = p));
        }

        // ---- game callbacks the data names (inferred per page from the data + the real game, 2026-09-29) ----

        public bool OnCall(MenuEngine menu, MenuAction action, int a, int b, int item)
        {
            if (menu.Page?.Index == AudioOptions.Page && Audio != null && Audio.OnCall(menu, b)) return true;
            if (Recomp.OnCall(menu, b, Paused)) return true;
            if (Multiplayer.OnCall(menu, action, b, item)) return true; // pages 25-48 (the vanilla multiplayer menu)
            if (Movies.OnCall(menu, b)) return true; // a MOVIES tile (pages 19, 20)
            // file select: a slot's highlight was started or took focus. Checked ahead of the switch below because
            // these ids are read per-ROM in FileSelect.Bind, not fixed literals a switch case could name (USA rev 1
            // renumbers them relative to USA rev 0 -- confirmed on device: rev 1 sends 76/77 where rev 0 sends 78/79).
            int startSlot = Files.SlotOfStart(b);
            if (startSlot >= 0)
            {
                _slot = startSlot;
                return true;
            }
            int focusSlot = Files.SlotOfFocus(b);
            if (focusSlot >= 0)
            {
                Files.OnFocused(menu, menu.Strings, focusSlot);
                return true;
            }
            // file select COPY / DELETE (ids read per ROM too): the game's question box, then the change
            if (b == Files.CopyCall && Files.CopyCall >= 0)
            {
                Files.Copy(menu, menu.Strings);
                return true;
            }
            if (b == Files.DeleteCall && Files.DeleteCall >= 0)
            {
                Files.Delete(menu, menu.Strings);
                return true;
            }
            // IMPORT / EXPORT (a recomp button, owner 2026-10-28): DS save in or out, in the game's box
            if (b == FileSelect.TransferCall && Files.TransferItem >= 0)
            {
                Files.Transfer(menu, menu.Strings);
                return true;
            }
            if (b == _beginGameCall) // BEGIN GAME: leave the menus (id read from the data too, see FindBeginGameCall)
            {
                Log?.Invoke($"request StartAdventure slot {_slot}"); // so a device log shows the request actually fired
                Request?.Invoke(new FrontendRequest(FrontendRequestKind.StartAdventure, _slot));
                return true;
            }
            switch (b)
            {
            case 7: // the white Nintendo screen has finished coming in: on to the ESRB notice
                Menu.GoTo(1);
                return true;
            case 8: // logos done or skipped: the intro movie, then the title -- straight in, no exit animation: the
                    // movie covers the change, and the title starts its own entrance as soon as the movie ends
                Request?.Invoke(new FrontendRequest(FrontendRequestKind.PlayMovie, Arg: "01"));
                Menu.Enter(13);
                return true;
            case 9: // (logo texts: their item/state change is the generic one every action has)
            case 10:
                return true;
            case GameEnding.CreditsSkippedCall: // credits skipped: after an ending they can't be (ov0 0x2128afc)
                if (Ending.Current != null) return true;
                Menu.GoTo(21);
                return true;
            case GameEnding.CreditsOverCall: // credits over: Options, or after an ending its results page (0x2133168)
                if (Ending.Current is EndingResults ended)
                {
                    Ending.Fill(menu.Strings);
                    Menu.GoTo(ended.Good ? GameEnding.GoodPage : GameEnding.BadPage);
                    return true;
                }
                Menu.GoTo(21);
                return true;
            case 13: // touch to start / back to the title: the page change is in the data
                return true;
            case 15: // Adventure picked on the main menu (the data opens file select)
            case 17: // back out of a submenu (the data has the page change)
                return true;
            case 44: // Options' SAVE: keep the options and go back to the main menu
                Menu.GoTo(18);
                return true;
            case 46: // Options' CREDITS: the credits pages (6..12 run themselves; the end goes back to Options)
                Menu.GoTo(6);
                return true;
            case 16: // Multiplayer picked: the game's own multiplayer menu (page 25 on; the data has no page change here),
                     // or, on a ROM it can't run on, the app's own lobby (MatchLobbyActivity); its sound is the item's own,
                     // played with the action
                if (Multiplayer.Bound && !Paused) Menu.GoTo(MultiplayerMenu.TypePage);
                else Request?.Invoke(new FrontendRequest(FrontendRequestKind.Multiplayer));
                return true;
            case GameEnding.OkCall when Ending.Current != null && menu.Page?.Index is GameEnding.GoodPage or GameEnding.BadPage:
                // the results page's OK (0x212ef00): "saving to the game card" (the campaign saved the file as the ending
                // movie ended), then the boot logos, the intro movie and the title
                Ending.Current = null;
                Files.ShowSaving(() => Menu.GoTo(GameEnding.AfterPage));
                return true;
            case 78: // file select: a file's highlight was chosen (the companion call alongside start/focus above)
                return true;
            case 85: // B while "create a new game in this slot?" is up
                Files.CloseDialog(menu);
                return true;
            case 86: // YES, create it: vanilla writes the new file here (SAVING TO THE GAME CARD...) and the file select
            case 87: // then shows it as a used file at 0%; starting it later runs the new-game intro
            case 88: // (its sound, CREATE_CONFIRM_SCR, is the check item's own: the engine played it with the action)
                if (Files.CreateFile(menu, menu.Strings))
                {
                    Log?.Invoke($"file select: created file {(char)('A' + Files.FocusedSlot)}");
                }
                return true;
            }
            // a press (A or a tap) that nothing handles and that opens no page, on a page of features still to come
            if ((action.Kind & (ushort)MenuKeys.A) != 0 && action.TargetPage == 0xFF
                && Array.IndexOf(WorkInProgressPages, menu.Page?.Index ?? -1) >= 0)
            {
                ShowWorkInProgress($"page {menu.Page!.Index} call {b}");
                return true;
            }
            return false;
        }

        // the main menu's OPTIONS page (rumble, stats upload, audio / controls / credits): part of the menu graph's fixed
        // layout, like FileSelect.Page
        public const int OptionsPage = 21;

        public void OnPageEntered(MenuEngine menu, int page)
        {
            Log?.Invoke($"page {page}");
            Audio?.OnPageEntered(menu, page);
            if (_bootLogos)
            {
                if (LogoLoadHold.TryGetValue(page, out int hold)) _loadHold = hold;
                if (page > 5) _bootLogos = false; // past the logos (the movie's title page, or a skip)
            }
            if (page != FileSelect.Page) Popup?.Close();
            if (page == FileSelect.Page) Files.OnEnter(menu, menu.Strings);
            Movies.OnPageEntered(menu, page);
            if (page == OptionsPage && MphRead.Rumble.Output == null) // (with a motor the row is live: RecompMenus.Rumble.cs)
            {
                // no Rumble Pak here: the rumble row in its greyed State5 look, as the game sets it when its slot-2 check
                // finds none (BizHawk USA rev 1: the row's label, value and arrows are state 5 from the page's first
                // frame and a touch on them does nothing) -- the only items of the page with a State5 look
                for (int i = 0; i < menu.Page!.Items.Count; i++)
                {
                    if (menu.Page.Items[i].GetState((int)MenuState.State5) != null) menu.SetState(i, MenuState.State5);
                }
            }
            HideTrademarkText(menu);
            Recomp.OnPageEntered(menu, page);
            Multiplayer.OnPageEntered(menu, page); // its pages, and START GAME's way out (pages 15 / 17)
        }

        // USA rev 1 moved the logo's "®" out of the logo texture into its own item (toplogoR) and added a "TM" text item
        // right before it, on all 17 pages with the logo; the game then hides the "TM" wherever the "®" is: every frame,
        // ov0 0x2124ed0 runs for four (toplogoR, text before it) item pairs (calls at 0x2124c80..0x2124ca4) and hides the
        // second if the first is on the current page (BizHawk USA rev 1, 2026-10-03: the "TM" item is Hidden from each
        // page's first frame, only the ® shows). No link or action ever shows it again, so hiding it as the page comes in
        // is the same. Rev 0 has neither item (its ® is drawn in the logo texture), so nothing is hidden there.
        private static void HideTrademarkText(MenuEngine menu)
        {
            IReadOnlyList<MenuItem> items = menu.Page!.Items;
            for (int i = 1; i < items.Count; i++)
            {
                if (!items[i - 1].IsText) continue;
                foreach (MenuItemState s in items[i].States)
                {
                    if (s.WidgetIndex >= 0 && menu.File.Widgets[s.WidgetIndex].ModelPath
                        .EndsWith("\\toplogoR_Model.bin", StringComparison.OrdinalIgnoreCase))
                    {
                        menu.SetState(i - 1, MenuState.Hidden);
                        break;
                    }
                }
            }
        }

        public void OnLog(string message) => Log?.Invoke(message);

        // ---- audio (the platform supplies the backend; set PlaySound to actually hear these) ----

        // sfxId is a raw MphRead SfxId, already flagged (0x4000) for a script id where the ROM uses one (e.g.
        // TOUCH_TO_START_SCR) -- the same convention MphRead.Sound.Sfx's own dispatch uses.
        public Action<int>? PlaySound;

        // The menu theme should be playing: past the boot/logo sequence and the intro movie's page (13 is the
        // title / TOUCH TO START screen, the first page with the theme in the real game) and not mid-boot (Page is
        // null before the first Enter). The host silences it separately while the intro movie ("01") is showing.
        public bool WantMenuMusic => Menu.Page != null && Menu.Page.Index >= 13;

        // The engine picks every button sound the way the game does (MenuEngine + MenuSounds: the ROM's own per-item
        // sounds, else TOUCH_NEUTRAL for focus moves and directions, TOUCH_BACK_SCR for B, the title's page sound for
        // A) -- checked against BizHawk on USA rev 1, 2026-10-01. MENU_CURSOR / MENU_CONFIRM / MENU_CANCEL are never
        // played by the front end.
        public int LastSoundId { get; private set; }
        public long LastSoundAt { get; private set; }

        private List<(int, string, MenuEngine)>? _heldSounds; // sounds of a held-arrow repeat in progress (TickHold)

        public void OnSound(MenuEngine menu, int sfxId, string why)
        {
            if (_heldSounds != null)
            {
                _heldSounds.Add((sfxId, why, menu));
                return;
            }
            LastSoundId = sfxId;
            LastSoundAt = Environment.TickCount64;
            Log?.Invoke($"ui sound: {why} (page {menu.Page?.Index}) -> sfx 0x{sfxId:X}, PlaySound {(PlaySound == null ? "unset" : "set")}");
            PlaySound?.Invoke(sfxId);
        }

        // the open create dialog's check button sound: the visible item whose A action creates the file (calls 86-88,
        // the same ids OnCall handles) -- read from the data rather than assumed
        private int CreateConfirmSound()
        {
            MenuPage page = Menu.Page!;
            for (int i = 0; i < page.Items.Count; i++)
            {
                if (Menu.ItemState(i) == MenuState.Hidden) continue;
                foreach (MenuAction a in page.Items[i].Actions)
                {
                    if ((a.Kind & (ushort)MenuKeys.A) == 0) continue;
                    foreach ((int _, int b) in a.Calls)
                    {
                        if (b is 86 or 87 or 88) return Menu.Sounds.Item(page.Index, page.Items[i].Index).Sound;
                    }
                }
            }
            return (int)SfxId.CREATE_CONFIRM_SCR;
        }

        // ---- drawing ----

        private Placement[]? _placements;
        private string? _layoutSetting;
        private bool _layoutPaused;

        // (?) the game hides the Wi-Fi / wireless signal icons unless connected
        private bool Hidden(int item)
        {
            MenuItemState? s = Menu.Page?.Items[item].GetState(Menu.ItemCode(item));
            if (s == null) return false;
            if (Paused && s.Text != null && Menu.Page!.Items[item].Y >= 300) return true; // the logo's rev-1 "TM"
            if (s.WidgetIndex < 0) return false;
            string path = Menu.File.Widgets[s.WidgetIndex].ModelPath;
            // the way into a game (loading page 15, fade page 17): the ROM's blackdrop dims the whole DS touch screen, a band
            // edge to edge; one screen's layout drew it as an empty box in the middle (C1, owner 2026-10-24: "there is still
            // an empty message box"). Only the side-by-side layout draws whole DS screens, where it is the band it should be
            if (Menu.Page?.Index is MultiplayerMenu.LoadingPage or MultiplayerMenu.IntoGamePage && _layout.Kind != LayoutKind.SideBySide
                && path.Contains("blackdrop", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
            if (Paused && (path.EndsWith("toplogo_Model.bin", StringComparison.Ordinal) || path.EndsWith("toplogoR_Model.bin", StringComparison.Ordinal)))
            {
                return true; // no logo over the game
            }
            return path.StartsWith(@"main menu\wifi", StringComparison.Ordinal) || path.StartsWith(@"main menu\wireless", StringComparison.Ordinal);
        }

        // The menus step TickSeconds at a time (about 30 a second) but are drawn at the screen's rate: a picture with no step,
        // input or host change since the last build draws the same list again (owner 2026-12-26, 116 of 120 fps in the menus;
        // the build took most of a 120 Hz picture's time). Every step builds, so anything not in the key is a step late at
        // most. The host calls Touch after it hands input over. False = the list stands as it was.
        public bool BuildIfChanged(float width, float height)
        {
            var key = (Frame, Menu.Page?.Index ?? -1, width, height, ArenaBackdrop, _hdVersion);
            if (_built && !RebuildAlways && key == _builtKey) return false;
            _built = false; // (a build that throws is tried again on the next picture)
            Build(width, height);
            (_built, _builtKey) = (true, key);
            return true;
        }

        public void Touch() => _built = false;

        public static bool RebuildAlways { get; set; } // (tests: every picture builds, as before)
        private bool _built;
        private (long Frame, int Page, float Width, float Height, bool Arena, int Hd) _builtKey;

        public void Build(float width, float height)
        {
            if (Multiplayer.TakeCardSnapshot()) KeepCard(); // (EDIT NAME was just pressed: the list still holds the card)
            DrawList.Clear();
            MenuPage? page = Menu.Page;
            if (page == null)
            {
                if (_bootTicks >= 0) DrawList.Quad(-1, 0, 0, width, height, 0, 0, 0, 0, 1, 1, 1, 1);
                return;
            }
            // (owner 2026-10-26: the MENU SCREENS row is gone; menus are always one combined screen, a saved
            // "sidebyside" is ignored)
            string layoutSetting = "combined";
            if (_layoutPage != page.Index || _layoutSetting != layoutSetting || _layoutPaused != Paused)
            {
                // (CONTROLS: its own frame in the pause menu too; the online pages (the pause's CHAT, REPORT) and the keyboard keep
                // theirs as well: in the main family's regions the quick messages' second column ran off the panel and the keyboard
                // showed its whole green grid, owner screenshots 2026-11-09)
                _layout = Paused && !RecompMenus.IsOnlinePage(page) && !MultiplayerMenu.IsKeyboardPage(page)
                    ? RecompMenus.IsSectionMenuPage(page) ? MenuLayout.Replays() : MenuLayout.MainFamily()
                    : MenuLayout.For(Menu.File, page, dual: layoutSetting == "sidebyside");
                _layoutPage = page.Index;
                _layoutSetting = layoutSetting;
                _layoutPaused = Paused;
            }
            _placements = _layout.Resolve(width, height);
            DrawBackground(page.Index, width, height);
            DrawGrooves(page.Index, width, height);
            if (Multiplayer.KeyboardOverCard(page.Index)) DrawCard(width, height);
            int pageFrom = DrawList.Vertices.Count;

            _tris.Clear();
            Menu.Widgets.KeepLooks = !RebuildAlways;
            Menu.Collect(_tris);
            Multiplayer.ReplacePreview(Menu, _tris, 0); // the rules pages' arena picture
            Files.DrawSaveData(Menu, _tris, 0); // the file select's SAVE DATA icon and slide (FileSelect.cs)
            Recomp.DrawReplays(Menu, _tris); // REPLAYS' rows, pictures and texts (RecompMenus.Replays.cs)
            Recomp.DrawOnline(Menu, _tris); // ONLINE PLAY's pages (OnlineMenus.cs)
            Recomp.DrawOptions(Menu, _tris); // Options' IMPORT GAMES pill (RecompMenus.cs)
            Recomp.DrawImportCards(Menu, _tris); // IMPORT GAMES' cards (RecompMenus.ImportCards.cs)
            Recomp.DrawControls(Menu, _tris); // CONTROLS' sections (RecompMenus.Controls.cs)
            Multiplayer.DrawValueEdit(Menu, _tris);
            Multiplayer.DrawTryPicker(Menu, _tris); // over them, TRY CONTROLS' pop-up or the menu art's (MultiplayerMenu.TryPicker.cs)
            Recomp.DrawModeDescription(Menu, _tris, wide: _layout.Kind == LayoutKind.Setup); // (MultiplayerMenu.ModeDescription.cs)
            int advancedBox = Multiplayer.FitAdvancedBox(Menu, _tris); // the rules pages' ADVANCED box (MultiplayerMenu.ExtraRules.cs)
            AddFocusFrame();
            // Each item goes wholly to the region holding the centre of its bounds, so no widget or label is cut in two
            // -- except a model drawn across BOTH screens (the boot logos' oval-on-top + swirl-below), whose triangles
            // each go to their own screen's region. A triangle that itself covers a whole DS screen (a backdrop, flash
            // or fade) covers the whole canvas instead.
            // (kept collections, cleared each frame: new ones every frame were garbage that froze the menus, 2026-11-11)
            var itemRegion = _itemRegion;
            var bounds = _itemBounds;
            itemRegion.Clear();
            bounds.Clear();
            foreach (ref WidgetTri t in System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_tris))
            {
                var tb = Bounds(t);
                bounds[t.Item] = bounds.TryGetValue(t.Item, out var b)
                    ? (MathF.Min(b.X0, tb.X0), MathF.Min(b.Y0, tb.Y0), MathF.Max(b.X1, tb.X1), MathF.Max(b.Y1, tb.Y1))
                    : tb;
            }
            // a plain-colour item covering a whole screen or both (the fade into a game, the white flash) covers the
            // canvas, whatever its triangles look like
            var flatItems = _flatItems;
            flatItems.Clear();
            foreach (int item in bounds.Keys) flatItems.Add(item);
            foreach (ref WidgetTri t in System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_tris))
            {
                if (!IsFlatFill(t)) flatItems.Remove(t.Item);
            }
            foreach ((int item, var b) in bounds)
            {
                itemRegion[item] = Hidden(item) ? -1
                    // the ADVANCED box: its frame goes with the rows it holds (its full-screen catcher still covers the canvas)
                    : item == advancedBox ? _layout.RegionOf((b.X0 + b.X1) / 2, (b.Y0 + b.Y1) / 2, false)
                    : flatItems.Contains(item) && IsFullScreen(b) ? FullScreenItem
                    : b.Y1 - b.Y0 > 200 ? PerTriangle
                    // the multiplayer setup pages split the top screen into its left and right boxes: one model drawing
                    // frames on both sides (topstatus) goes per triangle
                    : _layout.Kind == LayoutKind.Setup && b.Y0 >= -1 && b.X0 < MenuLayout.SetupSplitX && b.X1 > MenuLayout.SetupSplitX
                        && b.X1 - b.X0 > 200 ? PerTriangle
                    : _layout.RegionOf((b.X0 + b.X1) / 2, (b.Y0 + b.Y1) / 2, IsTextItem(item));
            }
            // the title's TOUCH TO START bar end to end across the canvas, as it spans the DS touch screen (always, owner
            // 2026-10-04: no "touch bar" setting any more); the side-by-side layout draws whole DS screens, where it
            // already does
            var wideBars = _wideBars;
            wideBars.Clear();
            if (_layout.Kind == LayoutKind.MainFamily)
            {
                foreach (int item in bounds.Keys)
                {
                    if (Menu.ItemModelPath(item).Contains("touch_bg", StringComparison.OrdinalIgnoreCase)) wideBars.Add(item);
                }
            }
            // RESULTS' mode band (topbar, x 70..256, y 39..53) runs under the medal on the DS; on the combined screen the
            // medal goes to the left edge, so the band is cut in line with the name and place bands under it (Odin
            // 2026-11-10: "bounty text bar ovelaps a little" -- its left end lay over the table). The item also holds the
            // crossbar's top half (y 0..36, MultiplayerMenu.ReplacePreview): those pieces are drawn as they are, and
            // the ones on the right (the name and place bands) give the cut's x
            int splitBar = -1;
            const float BandY0 = 37.5f;
            float bandCut = MenuLayout.SetupSplitX;
            if (_layout.Kind == LayoutKind.Setup && Menu.Page?.Index == MultiplayerMenu.ResultsPage)
            {
                foreach (int item in bounds.Keys)
                {
                    if (Menu.ItemModelPath(item).Contains("topbar", StringComparison.OrdinalIgnoreCase)) splitBar = item;
                }
                float lowBands = Single.MaxValue;
                foreach (WidgetTri t in _tris)
                {
                    if (t.Item != splitBar) continue;
                    var tb = Bounds(t);
                    if (tb.Y1 < BandY0 && (tb.X0 + tb.X1) / 2 > MenuLayout.SetupSplitX) lowBands = MathF.Min(lowBands, tb.X0);
                }
                if (lowBands < Single.MaxValue) bandCut = lowBands;
            }
            // the SECOND HUNT logo under the game's logo, on every page that shows the game's logo (SETTINGS > LOOK, owner
            // 2026-11-06: "anywhere the mph logo is the sh logo should be"): drawn straight after the game logo's
            // triangles, so the page's own fades (the title's fade-in) cover it too
            int shLogoAt = -1;
            if (Settings.SecondHuntLogo && !Paused)
            {
                Span<WidgetTri> tris = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_tris);
                int asked = Int32.MinValue; // (an item's triangles mostly follow each other: its model asked for once)
                bool logo = false;
                for (int i = 0; i < tris.Length; i++)
                {
                    if (tris[i].Item != asked)
                    {
                        asked = tris[i].Item;
                        logo = Menu.ItemModelPath(asked).Contains("toplogo_Model", StringComparison.OrdinalIgnoreCase);
                    }
                    if (logo) shLogoAt = i + 1;
                }
            }
            int triIndex = 0;
            PopupList.Clear();
            int popupItem = Multiplayer.TryPickerLayer(Menu);
            if (popupItem >= 0) PopupList.Quad(-1, 0, 0, width, height, 0, 0, 0, 0, 0, 0, 0, 0.45f);
            foreach (WidgetTri t in _tris)
            {
                if (triIndex++ == shLogoAt) DrawSecondHuntLogo(bounds, itemRegion);
                int region = itemRegion[t.Item];
                if (region == -1) continue;
                if (region == FullScreenItem)
                {
                    var ib = bounds[t.Item];
                    DrawList.Triangle(t.TextureId, t.WrapS, t.WrapT, UiBlend.Alpha,
                        Stretch(ib, t.A, width, height), Stretch(ib, t.B, width, height), Stretch(ib, t.C, width, height));
                    continue;
                }
                var tb = Bounds(t);
                bool fill = IsFlatFill(t);
                if (fill && IsFullScreen(tb))
                {
                    DrawList.Triangle(t.TextureId, t.WrapS, t.WrapT, UiBlend.Alpha,
                        Stretch(tb, t.A, width, height), Stretch(tb, t.B, width, height), Stretch(tb, t.C, width, height));
                    continue;
                }
                // the logo pages fade whole screens with planes cut into halves: a flat fill spanning a screen's full
                // width or height is part of a screen-sized fill, so its screen maps onto the whole canvas
                if (fill && _layout.Kind is LayoutKind.Overlay or LayoutKind.Stacked && (tb.X1 - tb.X0 >= 250 || tb.Y1 - tb.Y0 >= 185))
                {
                    var screen = (tb.Y0 + tb.Y1) / 2 >= 0 ? (0f, 0f, 256f, 192f) : (0f, -192f, 256f, 0f);
                    DrawList.Triangle(t.TextureId, t.WrapS, t.WrapT, UiBlend.Alpha,
                        Stretch(screen, t.A, width, height), Stretch(screen, t.B, width, height), Stretch(screen, t.C, width, height));
                    continue;
                }
                if (region == PerTriangle) region = _layout.RegionOf((tb.X0 + tb.X1) / 2, (tb.Y0 + tb.Y1) / 2, IsTextItem(t.Item));
                if (region < 0) continue;
                Placement p = _placements[region];
                if (wideBars.Contains(t.Item) && EmitWideBar(t, p, width)) continue;
                if (t.Item == splitBar && tb.Y0 >= BandY0)
                {
                    List<UiVertex> poly = ClipX(ClipTri(t), bandCut, keepAbove: true, _clipB);
                    for (int i = 1; i + 1 < poly.Count; i++)
                    {
                        DrawList.Triangle(t.TextureId, t.WrapS, t.WrapT, UiBlend.Alpha, Place(p, poly[0]), Place(p, poly[i]), Place(p, poly[i + 1]));
                    }
                    continue;
                }
                DrawList.Triangle(t.TextureId, t.WrapS, t.WrapT, UiBlend.Alpha, Place(p, t.A), Place(p, t.B), Place(p, t.C));
                if (t.Item == popupItem) PopupList.Triangle(t.TextureId, t.WrapS, t.WrapT, UiBlend.Alpha, Place(p, t.A), Place(p, t.B), Place(p, t.C));
            }
            (_pageFrom, _pageTo, _drawnWidth, _drawnHeight) = (pageFrom, DrawList.Vertices.Count, width, height);
            // the version, small and faint in the title's lower right (TOUCH TO START, page 13; owner 2026-10-15)
            if (Menu.Page?.Index == 13 && !string.IsNullOrEmpty(UpdateHost.AppVersion)) DrawVersion(width, height);
            if (shLogoAt == _tris.Count) DrawSecondHuntLogo(bounds, itemRegion);
            _quitShown = false;
            if (Menu.Page?.Index == 13 && !OperatingSystem.IsAndroid() && !PopupOpen) DrawQuitButton(width, height);
            if (PopupOpen) DrawPopup(width, height);
            // vanilla's fade into a match: both screens to black (MultiplayerMenu.IntoGameDim)
            if (Multiplayer.IntoGameDim > 0) DrawList.Quad(-1, 0, 0, width, height, 0, 0, 0, 0, 0, 0, 0, Multiplayer.IntoGameDim);
            if (_bootTicks >= 0)
            {
                float white = 1 - Math.Clamp((_bootTicks - BootWhiteHold) / (float)BootWhiteFade, 0, 1);
                DrawList.Quad(-1, 0, 0, width, height, 0, 0, 0, 0, 1, 1, 1, white);
            }
        }

        private readonly Dictionary<int, int> _itemRegion = new();
        private readonly Dictionary<int, (float X0, float Y0, float X1, float Y1)> _itemBounds = new();
        private readonly HashSet<int> _flatItems = new(), _wideBars = new();

        // The name keyboard over the license (MultiplayerMenu.KeyboardOverCard, owner 2026-10-08: "the keyboard floating over
        // the license"): the page's own triangles of the last frame drawn (after the backdrop, before the box), kept when
        // EDIT NAME is pressed and drawn under the keyboard, dimmed as under the game's box.
        private int _pageFrom, _pageTo;
        private float _drawnWidth, _drawnHeight, _cardWidth, _cardHeight;
        private readonly List<(int TextureId, UiWrap WrapS, UiWrap WrapT, UiBlend Blend, UiRect Clip, int Count)> _cardBatches = new();
        private readonly List<UiVertex> _cardVertices = new();

        private void KeepCard()
        {
            _cardBatches.Clear();
            _cardVertices.Clear();
            (_cardWidth, _cardHeight) = (_drawnWidth, _drawnHeight);
            foreach (UiBatch b in DrawList.Batches)
            {
                int from = Math.Max(b.Start, _pageFrom), to = Math.Min(b.Start + b.Count, _pageTo);
                if (to <= from) continue;
                _cardBatches.Add((b.TextureId, b.WrapS, b.WrapT, b.Blend, b.Clip, to - from));
                for (int v = from; v < to; v++) _cardVertices.Add(DrawList.Vertices[v]);
            }
        }

        private void DrawCard(float width, float height)
        {
            // (the same canvas shape at another size scales; another shape drops it)
            if (_cardVertices.Count == 0 || MathF.Abs(width * _cardHeight - height * _cardWidth) > 0.01f * width * _cardHeight) return;
            float sx = width / _cardWidth, sy = height / _cardHeight;
            UiVertex At(UiVertex p) => new(p.X * sx, p.Y * sy, p.U, p.V, p.R, p.G, p.B, p.A);
            UiRect clip = DrawList.Clip;
            int v = 0;
            foreach (var b in _cardBatches)
            {
                DrawList.Clip = b.Clip.IsNone ? b.Clip : new UiRect(b.Clip.X * sx, b.Clip.Y * sy, b.Clip.W * sx, b.Clip.H * sy);
                for (int end = v + b.Count; v < end; v += 3)
                {
                    DrawList.Triangle(b.TextureId, b.WrapS, b.WrapT, b.Blend, At(_cardVertices[v]), At(_cardVertices[v + 1]), At(_cardVertices[v + 2]));
                }
            }
            DrawList.Clip = clip;
            // (the dim comes in with the keyboard's keys, over its first 8 ticks: the card itself never goes)
            DrawList.Quad(-1, 0, 0, width, height, 0, 0, 0, 0, 0, 0, 0, 0.5f * Math.Min(1, (Menu.PageFrame + 1) / 8f));
        }

        // whether a triangle's item is a text (layout regions can take only texts or only widgets: MenuLayout.Credits)
        private bool IsTextItem(int item) => Menu.Page is { } page && item >= 0 && item < page.Items.Count && page.Items[item].IsText;

        // The message box sits where the touch screen's controls go (its centre picks the region, so it stays whole). The
        // game's 2box layer stipples the rest of the touch screen at 50%; on the one combined screen that's an even
        // half-black over the whole canvas (darkening only the touch screen's scattered parts reads as a patchwork).
        private const float PopupCentreX = 128, PopupCentreY = -88;
        private readonly List<WidgetTri> _popupTris = new();

        // canvas units as the replay bar's (u = height / 360, the same size on the Odin and a PC): one u a font pixel,
        // half the menus' own text size, white at 30%, 6u in from the corner
        // PC (Windows, Linux): QUIT TO DESKTOP in the title's lower left (a host-drawn button; a tap or click asks, then closes the game)
        private float _quitX0, _quitY0, _quitX1, _quitY1;
        private bool _quitShown;

        private void DrawQuitButton(float width, float height)
        {
            float u = height / 360f, s = 1.5f * u;
            const string text = "quit to desktop";
            float w = Menu.Font.MeasureCanvas(text, s), h = MenuFont.Cell * s, pad = 4 * u;
            _quitX0 = 6 * u;
            _quitY1 = height - 6 * u;
            _quitX1 = _quitX0 + w + 2 * pad;
            _quitY0 = _quitY1 - h - 2 * pad;
            DrawList.Quad(-1, _quitX0, _quitY0, _quitX1, _quitY1, 0, 0, 0, 0, 0, 0, 0, 0.45f);
            Menu.Font.EmitCanvas(text, _quitX0 + pad, _quitY0 + pad, 0, s, 1, 1, 1, 0.75f, DrawList);
            _quitShown = true;
        }

        // The logo (Frontend/Art/second_hunt_logo.png, the SteamGridDB logo cropped) in the gap between the bottom of the
        // game's logo (toplogo) and the top of the selected item's SELECT A GAME MODE line, at most the game logo's width.
        // Measured from where both sit at rest on page 18, not from this frame's triangles: the line only appears ~20
        // frames into the page, and the logo hopped about until it did (owner 2026-11-06). Upper part of the gap, close
        // under the game's logo (owner: "a little higher a little closer to the mph logo"). The title (page 13) gets it at the
        // same size and spot, so it doesn't change between the two screens (owner: "present on the touch to start screen too").
        private const float ShLogoX0 = 26, ShLogoX1 = 230; // toplogo's quad, menu units
        private const float ShLogoBottom = 74.2f + 4; // its art ends 4 texels (= units) above the quad's bottom
        private const float ShTextTop = -11, ShTextX = 129, ShTextY = -15; // SELECT A GAME MODE (y -19..-11)

        private void DrawSecondHuntLogo(Dictionary<int, (float X0, float Y0, float X1, float Y1)> bounds, Dictionary<int, int> itemRegion)
        {
            if (_placements == null) return;
            int logoRegion = -1;
            foreach (int item in bounds.Keys)
            {
                if (Menu.ItemModelPath(item).Contains("toplogo_Model", StringComparison.OrdinalIgnoreCase)
                    && itemRegion.TryGetValue(item, out int r))
                {
                    logoRegion = r;
                    break;
                }
            }
            int textRegion = _layout.RegionOf(ShTextX, ShTextY, true);
            if (logoRegion < 0 || logoRegion >= _placements.Length || textRegion < 0 || textRegion >= _placements.Length) return;
            Placement lp = _placements[logoRegion];
            (float lx0, float logoBottom) = lp.ToCanvas(ShLogoX0, ShLogoBottom);
            (float lx1, _) = lp.ToCanvas(ShLogoX1, ShLogoBottom);
            (_, float textTop) = _placements[textRegion].ToCanvas(ShTextX, ShTextTop);
            float gap = textTop - logoBottom, logoW = MathF.Abs(lx1 - lx0);
            if (gap <= 2) return;
            UiTexture tex = Textures.GetOrAdd("second hunt logo", () =>
            {
                using Stream s = typeof(FrontendSession).Assembly.GetManifestResourceStream("second_hunt_logo.png")
                    ?? throw new FileNotFoundException("second_hunt_logo.png");
                using var img = SixLabors.ImageSharp.Image.Load<SixLabors.ImageSharp.PixelFormats.Rgba32>(s);
                byte[] px = new byte[img.Width * img.Height * 4];
                img.CopyPixelDataTo(px);
                return (img.Width, img.Height, px);
            });
            float aspect = tex.Width / (float)tex.Height;
            float h = gap * 0.8f, w = h * aspect;
            if (w > logoW * 0.9f) (w, h) = (logoW * 0.9f, logoW * 0.9f / aspect);
            float cx = (lx0 + lx1) / 2, top = logoBottom + gap * 0.04f;
            DrawList.Quad(tex.Id, cx - w / 2, top, cx + w / 2, top + h, 0, 0, 1, 1, 1, 1, 1, 1);
        }

        private void DrawVersion(float width, float height)
        {
            float u = height / 360f;
            Menu.Font.EmitCanvas(UpdateHost.AppVersion, width - 6 * u, height - 6 * u - MenuFont.Cell * u, 1, u, 1, 1, 1, 0.3f, DrawList);
        }

        private void DrawPopup(float width, float height)
        {
            int region = _layout.RegionOf(PopupCentreX, PopupCentreY);
            if (region < 0 || _placements == null) return;
            DrawList.Quad(-1, 0, 0, width, height, 0, 0, 0, 0, 0, 0, 0, 0.5f);
            _popupTris.Clear();
            Popup!.Collect(_popupTris, Menu.Font);
            Placement p = _placements[region];
            foreach (WidgetTri t in _popupTris)
            {
                DrawList.Triangle(t.TextureId, t.WrapS, t.WrapT, UiBlend.Alpha, Place(p, t.A), Place(p, t.B), Place(p, t.C));
            }
        }

        // A frame in the menus' own orange (the label colour 31,20,8) around the focused item's touch area, pulsing
        // like the game's highlights; part of that item, so the layout moves it with it.
        private void AddFocusFrame()
        {
            if (!_showFocus || !Menu.TryFocusFrame(out float x0, out float y0, out float x1, out float y1, out bool highlighted) || highlighted)
            {
                return;
            }
            int item = Menu.FocusedItem();
            float pulse = 0.55f + 0.45f * MathF.Abs(MathF.Sin(Frame * MathF.PI / 30));
            const float r = 1f, g = 20 / 31f, b = 8 / 31f, t = 1.5f;
            void Bar(float ax, float ay, float bx, float by)
            {
                var p0 = new UiVertex(ax, ay, 0, 0, r, g, b, pulse);
                var p1 = new UiVertex(bx, ay, 0, 0, r, g, b, pulse);
                var p2 = new UiVertex(bx, by, 0, 0, r, g, b, pulse);
                var p3 = new UiVertex(ax, by, 0, 0, r, g, b, pulse);
                _tris.Add(new WidgetTri { A = p0, B = p1, C = p2, Z = 2000, TextureId = -1, Item = item });
                _tris.Add(new WidgetTri { A = p0, B = p2, C = p3, Z = 2000, TextureId = -1, Item = item });
            }
            x0 -= 2; y0 -= 2; x1 += 2; y1 += 2;
            Bar(x0, y1 - t, x1, y1);
            Bar(x0, y0, x1, y0 + t);
            Bar(x0, y0, x0 + t, y1);
            Bar(x1 - t, y0, x1, y1);
        }

        private const int PerTriangle = -2, FullScreenItem = -3;

        // a plain colour (untextured, or a tiny tiling texture like the white flash's 8x8) -- safe to stretch to any
        // shape; real artwork (the ACTIMAGINE credit is a full-screen picture) is placed like everything else
        private bool IsFlatFill(in WidgetTri t)
        {
            if (t.TextureId < 0) return true;
            UiTexture tex = Textures[t.TextureId];
            return tex.Width <= 16 && tex.Height <= 16;
        }

        private static (float X0, float Y0, float X1, float Y1) Bounds(in WidgetTri t) => (
            MathF.Min(t.A.X, MathF.Min(t.B.X, t.C.X)), MathF.Min(t.A.Y, MathF.Min(t.B.Y, t.C.Y)),
            MathF.Max(t.A.X, MathF.Max(t.B.X, t.C.X)), MathF.Max(t.A.Y, MathF.Max(t.B.Y, t.C.Y)));

        private static bool IsFullScreen((float X0, float Y0, float X1, float Y1) b) => b.X1 - b.X0 >= 250 && b.Y1 - b.Y0 >= 185;

        private static UiVertex Stretch((float X0, float Y0, float X1, float Y1) b, UiVertex v, float width, float height)
        {
            v.X = (v.X - b.X0) / (b.X1 - b.X0) * width;
            v.Y = (b.Y1 - v.Y) / (b.Y1 - b.Y0) * height;
            return v;
        }

        // The TOUCH TO START bar (touchtostart_2/touch_bg: one 256-wide quad, its striped ends in the texture) cut where
        // the ends meet the plain middle, WideBarCap menu pixels in from each side: the ends keep their size at the
        // canvas's left and right edges, the middle stretches between them. The cut is in menu space, so the bar's own
        // in/out animations keep working. False (draw it as usual) when the canvas is no wider than the bar.
        private const float WideBarCap = 32;

        private bool EmitWideBar(WidgetTri t, Placement p, float width)
        {
            float s = p.Scale, a = WideBarCap, b = 256 - WideBarCap;
            float mid = (width - 2 * a * s) / (b - a);
            if (mid <= s) return false;
            UiVertex Map(UiVertex v)
            {
                float x = v.X <= a ? v.X * s : v.X >= b ? width - (256 - v.X) * s : a * s + (v.X - a) * mid;
                v = Place(p, v);
                v.X = x;
                return v;
            }
            for (int k = 0; k < 3; k++)
            {
                float lo = k == 0 ? float.NegativeInfinity : k == 1 ? a : b, hi = k == 0 ? a : k == 1 ? b : float.PositiveInfinity;
                List<UiVertex> poly = ClipX(ClipX(ClipTri(t), lo, keepAbove: true, _clipB), hi, keepAbove: false, _clipC);
                for (int i = 1; i + 1 < poly.Count; i++)
                {
                    DrawList.Triangle(t.TextureId, t.WrapS, t.WrapT, UiBlend.Alpha, Map(poly[0]), Map(poly[i]), Map(poly[i + 1]));
                }
            }
            return true;
        }

        // (kept polygons, cleared each use: new lists per triangle every frame were garbage that froze the menus, 2026-11-11)
        private readonly List<UiVertex> _clipA = new(), _clipB = new(), _clipC = new();

        private List<UiVertex> ClipTri(WidgetTri t)
        {
            _clipA.Clear();
            _clipA.Add(t.A); _clipA.Add(t.B); _clipA.Add(t.C);
            return _clipA;
        }

        // the part of a polygon at x >= edge (keepAbove) or x <= edge, its corners interpolated where it is cut, into
        // output (not poly; only good until output's next use)
        private static List<UiVertex> ClipX(List<UiVertex> poly, float edge, bool keepAbove, List<UiVertex> output)
        {
            if (float.IsInfinity(edge)) return poly;
            output.Clear();
            for (int i = 0; i < poly.Count; i++)
            {
                UiVertex v = poly[i], w = poly[(i + 1) % poly.Count];
                bool vIn = keepAbove ? v.X >= edge : v.X <= edge, wIn = keepAbove ? w.X >= edge : w.X <= edge;
                if (vIn) output.Add(v);
                if (vIn != wIn)
                {
                    float f = (edge - v.X) / (w.X - v.X);
                    output.Add(new UiVertex(edge, v.Y + (w.Y - v.Y) * f, v.U + (w.U - v.U) * f, v.V + (w.V - v.V) * f,
                        v.R + (w.R - v.R) * f, v.G + (w.G - v.G) * f, v.B + (w.B - v.B) * f, v.A + (w.A - v.A) * f));
                }
            }
            return output;
        }

        private static UiVertex Place(Placement p, UiVertex v)
        {
            (float x, float y) = p.ToCanvas(v.X, v.Y);
            v.X = x;
            v.Y = y;
            return v;
        }

        // ---- backgrounds ----

        // The menus behind the logo sit on the game's own Samus art (sourceimages/bg/main1 = top screen, main2 = touch
        // screen) under a translucent colour that cycles green -> teal -> orange. The cycle was measured on the real
        // game: 1020 display frames (510 menu ticks), three keys 170 ticks apart, blended linearly, drawn at 21/32 over
        // the art.
        private static readonly (float R, float G, float B)[] TintKeys = { (0, 31, 0), (4, 16, 16), (19, 9, 6) };
        private const int TintKeyFrames = 170;
        private const float TintWeight = 21f / 32;

        private long _tintStart = -1; // the cycle starts (green) when the backdrop first shows, as on the real title

        public (float R, float G, float B) Tint()
        {
            if (_tintStart < 0) _tintStart = Frame;
            long f = (Frame - _tintStart) % (TintKeyFrames * TintKeys.Length);
            int k = (int)(f / TintKeyFrames);
            float t = f % TintKeyFrames / (float)TintKeyFrames;
            var c0 = TintKeys[k];
            var c1 = TintKeys[(k + 1) % TintKeys.Length];
            return ((c0.R + (c1.R - c0.R) * t) / 31, (c0.G + (c1.G - c0.G) * t) / 31, (c0.B + (c1.B - c0.B) * t) / 31);
        }

        // The HD backdrop (MenuSamus, rendered on the device from the user's imported suit): the two halves of one picture
        // in place of main1 / main2 while RECOMP SETTINGS "menu art" is HD; the DS art until it is ready or when it is off
        private readonly int[] _hdBackground = { -1, -1 };
        private int _hdVersion;

        public bool HasHdBackdrop => _hdBackground[0] != -1;
        // the host draws a live arena under the menus this frame (LOOK > MENUS ARENA BACKGROUND, App MenuArenaBackdrop.cs):
        // the Samus picture and its tint are left out past the title's logos
        public bool ArenaBackdrop { get; set; }

        // bumped by a "menu art" pick: FrontendRenderer renders the backdrop again (the old one stays until the new is ready)
        public int MenuArtVersion { get; private set; }

        // rgba: the picture (two DS screens tall, top row first); the top half is the top screen
        public void SetHdBackdrop(int width, int height, byte[] rgba)
        {
            int half = height / 2, rowBytes = width * 4;
            _hdVersion++;
            for (int i = 0; i < 2; i++)
            {
                byte[] part = new byte[rowBytes * half];
                Buffer.BlockCopy(rgba, i * half * rowBytes, part, 0, part.Length);
                _hdBackground[i] = Textures.GetOrAdd($"bg/hd_samus_{_hdVersion}_{i}", () => (width, half, part)).Id;
            }
        }

        // Each page's own two pictures (its header's image ids, page +0x16 / +0x18): the ending's results have theirs, with
        // the boxes its numbers sit in drawn in (49 good: good1 / good2, Gorea over Samus unmasked; 50 bad: bad1 / bad2),
        // as do the multiplayer RESULTS pages (47 / 48: results1 / results2); every other page the menus' Samus (main1 /
        // main2), which the HD backdrop replaces. Owner 2026-10-07 (Reports R6): the results page looked "suspiciously
        // bare" -- it had main1 / main2 (checked against vanilla).
        private const double EndingHold = 5, EndingFade = 1.5; // seconds

        private static string BackgroundName(int page) => page switch
        {
            MultiplayerMenu.ResultsPage or 48 => "results",
            GameEnding.GoodPage => "good",
            GameEnding.BadPage => "bad",
            _ => "main",
        };

        private int BackgroundTexture(int page, int which)
        {
            string name = BackgroundName(page);
            if (name == "main" && Settings.MenuArtHd && _hdBackground[which] != -1) return _hdBackground[which];
            name += which + 1;
            string path = Path.Combine(_root, "sourceimages", "bg", name + ".bin");
            if (!File.Exists(path)) path = Path.Combine(_root, "sourceimages", "bg", "main" + (which + 1) + ".bin");
            return Textures.GetOrAdd("bg/" + name, () => LoadBitmap(path)).Id;
        }

        // sourceimages/bg: a 256-colour RGB555 palette followed by a 256x192 8-bit image
        public static (int Width, int Height, byte[] Rgba) LoadBitmap(string path)
        {
            byte[] data = File.ReadAllBytes(path);
            byte[] rgba = new byte[256 * 192 * 4];
            for (int i = 0; i < 256 * 192; i++)
            {
                ushort c = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(data[512 + i] * 2));
                rgba[i * 4] = (byte)((c & 31) * 255 / 31);
                rgba[i * 4 + 1] = (byte)(((c >> 5) & 31) * 255 / 31);
                rgba[i * 4 + 2] = (byte)(((c >> 10) & 31) * 255 / 31);
                rgba[i * 4 + 3] = 255;
            }
            return (256, 192, rgba);
        }

        private void DrawBackground(int page, float width, float height)
        {
            if (Paused)
            {
                DrawList.Quad(-1, 0, 0, width, height, 0, 0, 0, 0, 0, 0, 0, 0.55f); // the game, dimmed
                return;
            }
            if (page <= 12) return; // logos and credits are on black (the white Nintendo screen is its own backdrop)
            int top = BackgroundTexture(page, 0), bottom = BackgroundTexture(page, 1);
            if (_layout.Kind == LayoutKind.Ending && _placements != null)
            {
                // the ending's results on one screen: its two pictures take turns at the touch screen's place, each held
                // EndingHold then cross-faded over EndingFade (owner: five seconds, a one and a half second fade)
                (float ax, float ay) = _placements[0].ToCanvas(0, MenuLayout.BottomY1);
                (float bx, float by) = _placements[0].ToCanvas(256, MenuLayout.BottomY0);
                double t = Menu.PageFrame * TickSeconds % (2 * (EndingHold + EndingFade));
                float second = t < EndingHold ? 0 : t < EndingHold + EndingFade ? (float)((t - EndingHold) / EndingFade)
                    : t < 2 * EndingHold + EndingFade ? 1 : 1 - (float)((t - 2 * EndingHold - EndingFade) / EndingFade);
                DrawList.Quad(top, ax, ay, bx, by, 0, 0, 1, 1, 1, 1, 1, 1);
                if (second > 0) DrawList.Quad(bottom, ax, ay, bx, by, 0, 0, 1, 1, 1, 1, 1, second);
                return;
            }
            if (ArenaBackdrop) return; // LOOK > MENUS ARENA BACKGROUND: the host drew an arena under the menus (MenuArenaBackdrop)
            if (_layout.Kind is LayoutKind.MainFamily or LayoutKind.Setup)
            {
                // the two images are one continuous picture (helmet above chest): cover the canvas with it, top-aligned
                float scale = MathF.Max(width / 256, height / 384);
                float x0 = (width - 256 * scale) / 2;
                DrawList.Quad(top, x0, 0, x0 + 256 * scale, 192 * scale, 0, 0, 1, 1, 1, 1, 1, 1);
                DrawList.Quad(bottom, x0, 192 * scale, x0 + 256 * scale, 384 * scale, 0, 0, 1, 1, 1, 1, 1, 1);
            }
            else if (_placements != null)
            {
                // each DS screen's image under that screen's region
                for (int i = 0; i < _layout.Regions.Count && i < 2; i++)
                {
                    LayoutRegion r = _layout.Regions[i];
                    (float ax, float ay) = _placements[i].ToCanvas(r.X0, r.Y1);
                    (float bx, float by) = _placements[i].ToCanvas(r.X1, r.Y0);
                    DrawList.Quad(r.Y0 >= 0 ? top : bottom, ax, ay, bx, by, 0, 0, 1, 1, 1, 1, 1, 1);
                }
            }
            if (page is GameEnding.GoodPage or GameEnding.BadPage) return; // the ending's pictures are shown as they are (vanilla capture)
            var (tr, tg, tb) = Tint();
            DrawList.Quad(-1, 0, 0, width, height, 0, 0, 0, 0, tr, tg, tb, TintWeight);
        }

        // ---- the grooves ----

        // Behind every menu page the game's code draws two models of its own (ov0: loaded by 0x212622c, drawn by
        // 0x2125c08), over both screens in menu space: frontend2d/slots, the dark channels, at alpha 30, and
        // frontend2d/lines, the light running through them (its 151-frame Idle animation), at an alpha a page change
        // fades: the counter (0x2124d40) jumps to 10 when a page starts leaving and counts down, starts at 0 once the
        // page has changed and counts up, alpha = counter * 3 (at least 1; 30 before the first page change). The
        // animation steps once a menu tick, twice while that counter runs (0x2124dec / 0x2124e04). Not on the logos or
        // credits (pages <= 12, no backdrop there either) nor pages 49, 50, 65 (0x2125c34..). Owner queue #33.
        private const string SlotsModel = @"_archives\frontend2d\slots_Model.bin", SlotsAnim = @"_archives\frontend2d\slots_Idle_Anim.bin";
        private const string LinesModel = @"_archives\frontend2d\lines_Model.bin", LinesAnim = @"_archives\frontend2d\lines_Idle_Anim.bin";
        private const int GrooveFadeTicks = 10;
        private int _grooveCounter = -1, _grooveFrame;
        private bool _groovesFailed;

        private void TickGrooves()
        {
            if (Menu.Page == null) return;
            bool leaving = Menu.PendingPage != -1;
            if (_grooveCounter < 0) _grooveCounter = leaving ? GrooveFadeTicks : 0;
            else _grooveCounter = leaving ? Math.Max(0, _grooveCounter - 1) : Math.Min(GrooveFadeTicks, _grooveCounter + 1);
            _grooveFrame += 2;
        }

        private void DrawGrooves(int page, float width, float height)
        {
            if (Paused || _groovesFailed || page <= 12 || page is 49 or 50 or 65) return;
            if (ArenaBackdrop) return; // LOOK > MENUS ARENA BACKGROUND: the arena alone, no grooves over it (owner 11-20)
            _grooveTris.Clear();
            try
            {
                Menu.Widgets.Evaluate(Menu.Widgets.Instance(SlotsModel, SlotsAnim), 0, loop: true, 30 / 31f, _grooveTris);
                int alpha = _grooveCounter < 0 ? 30 : Math.Clamp(_grooveCounter * 3, 1, 30);
                Menu.Widgets.Evaluate(Menu.Widgets.Instance(LinesModel, LinesAnim), _grooveFrame, loop: true, alpha / 31f, _grooveTris);
            }
            catch (Exception ex)
            {
                _groovesFailed = true; // an older extraction without _archives/frontend2d: the menus go on without them
                Log?.Invoke("menu grooves unavailable: " + ex.Message);
                return;
            }
            if (_layout.Kind is LayoutKind.MainFamily or LayoutKind.Setup)
            {
                // placed like the backdrop art (DrawBackground): one continuous picture over the canvas, top-aligned
                float scale = MathF.Max(width / 256, height / 384);
                float x0 = (width - 256 * scale) / 2;
                UiVertex At(UiVertex v)
                {
                    v.X = x0 + v.X * scale;
                    v.Y = (192 - v.Y) * scale;
                    return v;
                }
                foreach (WidgetTri t in _grooveTris)
                {
                    DrawList.Triangle(t.TextureId, t.WrapS, t.WrapT, UiBlend.Alpha, At(t.A), At(t.B), At(t.C));
                }
            }
            else if (_placements != null)
            {
                // each DS screen's part under that screen's region, cut at the screen's edges
                for (int i = 0; i < _layout.Regions.Count && i < _placements.Length; i++)
                {
                    LayoutRegion r = _layout.Regions[i];
                    Placement p = _placements[i];
                    foreach (WidgetTri t in _grooveTris)
                    {
                        ClipY(t, r.Y0, r.Y1, (a, b, c) =>
                            DrawList.Triangle(t.TextureId, t.WrapS, t.WrapT, UiBlend.Alpha, Place(p, a), Place(p, b), Place(p, c)));
                    }
                }
            }
        }

        // the part of a triangle between y0 and y1 (menu space), as triangles
        private static void ClipY(WidgetTri t, float y0, float y1, Action<UiVertex, UiVertex, UiVertex> emit)
        {
            var poly = new List<UiVertex> { t.A, t.B, t.C };
            poly = ClipEdge(poly, v => v.Y - y0);
            poly = ClipEdge(poly, v => y1 - v.Y);
            for (int i = 1; i + 1 < poly.Count; i++) emit(poly[0], poly[i], poly[i + 1]);
        }

        private static List<UiVertex> ClipEdge(List<UiVertex> poly, Func<UiVertex, float> inside)
        {
            var output = new List<UiVertex>();
            for (int i = 0; i < poly.Count; i++)
            {
                UiVertex a = poly[i], b = poly[(i + 1) % poly.Count];
                float da = inside(a), db = inside(b);
                if (da >= 0) output.Add(a);
                if ((da >= 0) != (db >= 0))
                {
                    float k = da / (da - db);
                    output.Add(new UiVertex(a.X + (b.X - a.X) * k, a.Y + (b.Y - a.Y) * k, a.U + (b.U - a.U) * k, a.V + (b.V - a.V) * k,
                        a.R + (b.R - a.R) * k, a.G + (b.G - a.G) * k, a.B + (b.B - a.B) * k, a.A + (b.A - a.A) * k));
                }
            }
            return output;
        }
    }
}
