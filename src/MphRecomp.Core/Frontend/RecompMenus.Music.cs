using System;
using System.Collections.Generic;
using System.Linq;
using MphRecomp.Import;
using MphRecomp.PrimeMusic;

// The Prime songs' pages (owner 2026-10-14, reworked 2026-10-29, docs/PRIME_MUSIC.md):
//   - IMPORT GAMES: a game's MUSIC tile (RecompMenus.ImportGamePage.cs) opens its song list: IMPORT ALL, then a row a song
//     by area (A imports it, its X deletes it), DELETE ALL for every imported song of the game.
//   - SECOND HUNT SETTINGS > SOUND: MATCH MUSIC and MENU MUSIC open the song browser to pick ARENA / ORIGINAL, SHUFFLE or a
//     song; the music picker switch (the rules pages' MUSIC row, MultiplayerMenu.MatchMusic.cs); SONG LIST opens the
//     same browser to turn songs off: a game, an area (MusicCatalog) or one song. Two lists over the same songs (owner
//     2026-11-13), built in the one browser with a tick column each (owner 2026-12-10: "one picker and two check columns
//     for arenas and menus"): a song unticked under ARENA never shows in the match pickers or shuffle, one unticked
//     under MENU never in MENU MUSIC's. A / a tap ticks ARENA, Y / a tap ticks MENU, X plays.
//   The browser: games -> a game's areas -> an area's songs, the same three pages for the three uses. Turning off is
//   checkboxes (owner 2026-10-29: not a left / right picker), and each song has a play / pause box to hear it first.
namespace MphRecomp.Frontend
{
    public sealed partial class RecompMenus
    {
        private static int s_songPage = -1;
        // the song list (MUSIC, with DELETE ALL in its corner): MenuLayout.For
        public static bool IsSongListPage(MenuPage page) => page.Index >= 0 && page.Index == s_songPage;
        private RowsPage? _songRows, _songFilterRows, _songGameRows, _songAreaRows;
        private string _songGame = "mp1";
        private bool _songsReturn; // back from the song list: the game page with the MUSIC tile focused

        // what the browser is open for: turning songs on and off in the match or menu list, or picking the match or menu music
        private enum SongPick { Lists, Match, Menu }
        private SongPick _songPick;
        private bool Hiding => _songPick == SongPick.Lists;
        // the two lists' off songs: the matches' and the menus'
        private List<string> ArenaOff => _settings.HiddenSongs;
        private List<string> MenuOff => _settings.MenuHiddenSongs();
        // the off songs of the list a picker draws from: the menus' for MENU MUSIC, else the matches'
        private List<string> HiddenList => _songPick == SongPick.Menu ? MenuOff : ArenaOff;
        // opened from a rules page's MUSIC box (owner 2026-10-29: the lobby's picker is this same list): the page to go back to
        private int _songLobbyBack = -1;
        private const int SongsBack = 1017; // the song browser's back: SOUND, or that rules page
        private string _browseGame = "mp1", _browseArea = "";

        // the song a song list is playing to hear it (its play / pause box; FrontendRenderer.UpdateMenuMusic plays it in
        // place of the menu music): null = none. Leaving the songs page stops it (OnPageEntered).
        public string? PreviewSong { get; private set; }

        private void PreviewToggle(Track t) => PreviewSong = PreviewSong == t.Id ? null : t.Id;

        // (Install, with the IMPORT pages)
        private void InstallMusicPages(MenuPage controls)
        {
            if (_importGameRows != null)
            {
                _songRows = BuildRowsPage(controls, "MUSIC", _importGameRows.Page, PagingActions(), null,
                    deleteAll: "deletes every song you imported from this game. your disc can import them again.", labelGrow: SongLabelGrow);
                s_songPage = _songRows.Page;
                _songRows.Source = SongRows;
                _songRows.DeleteAll = () =>
                {
                    string id = _songGame;
                    List<ImportItemInfo> made = Songs(id).Where(ImportGames.Imported).ToList();
                    return made.Count == 0 ? null : () => Import.Clear(id, made, $"every song from {ImportGames.Row(id).Title.ToLowerInvariant()}");
                };
            }
            _songFilterRows = BuildRowsPage(controls, "SONG LIST", _soundPage?.Page ?? SettingsPage, PagingActions(),
                "no songs imported.\n\nimport games > a game > its music tile\nimports that game's songs from your disc.",
                labelGrow: SongLabelGrow, backCall: SongsBack, checkRight: true, twoChecks: ("ARENA", "MENU"), tabs: SongTabs);
            _songFilterRows.Source = BrowseGameRows;
            _songGameRows = BuildRowsPage(controls, "SONG LIST", _songFilterRows.Page, PagingActions(), "no songs here.", labelGrow: SongLabelGrow,
                checkRight: true, twoChecks: ("ARENA", "MENU"), tabs: SongTabs);
            _songGameRows.Source = BrowseAreaRows;
            _songAreaRows = BuildRowsPage(controls, "SONG LIST", _songGameRows.Page, PagingActions(), "no songs here.", labelGrow: SongLabelGrow,
                checkRight: true, twoChecks: ("ARENA", "MENU"), tabs: SongTabs);
            _songAreaRows.Source = BrowseSongRows;
            foreach (RowsPage page in new[] { _songFilterRows, _songGameRows, _songAreaRows })
            {
                page.TabAt = () => Hiding ? -1 : AllTab ? 1 : 0; // (SONG LIST: no tabs)
                page.TabTo = t => AllTab = t == 1;
            }
        }

        private List<ImportItemInfo> Songs(string gameId) => Import.Game(gameId)?.Items.Where(ImportGames.IsSong).ToList() ?? new();

        // the game page's MUSIC tile
        private void OpenSongList(string gameId)
        {
            if (_songRows == null) return;
            _songGame = gameId;
            _songsReturn = true;
            _stepMenu?.GoTo(_songRows.Page);
        }

        // the song lists' first time (the import records, the catalogues: ~45 ms on the Odin) spent on a worker once the menus
        // are in, so the first list to open only costs what every opening does. Keeps nothing
        internal static void WarmSongs(string importRoot)
        {
            try
            {
                using IDisposable look = MphRecomp.Import.ImportedContent.OneLook();
                foreach (ImportItemInfo item in new ImportGames(importRoot).Game("mp1")?.Items.Where(ImportGames.IsSong) ?? Enumerable.Empty<ImportItemInfo>())
                {
                    if (TrackCatalog.Find(item.Name) is Track t) _ = MusicCatalog.Of(t);
                }
                _ = MusicLibrary.Imported(importRoot);
            }
            catch (Exception) { /* a warm-up only: the page itself reports any real problem */ }
        }

        private List<RowModel> SongRows()
        {
            string id = _songGame;
            // the songs by area (Section: the title reads "MUSIC - CHOZO RUINS"), as the browser has them
            List<ImportItemInfo> songs = Songs(id).OrderBy(i => TrackCatalog.Find(i.Name) is Track t ? MusicCatalog.SortKey(t) : int.MaxValue).ToList();
            var rows = new List<RowModel>();
            if (songs.Count == 0) return rows;
            int done = songs.Count(i => i.Status == ItemImportStatus.Complete);
            // IMPORT ALL in the first area's section: with none of its own it was a page by itself and the songs hid behind
            // the page turn (owner 2026-10-30: "you absolutely cannot see and import individual songs")
            string? first = TrackCatalog.Find(songs[0].Name) is Track t0 ? MusicCatalog.Of(t0).Category.ToUpperInvariant() : null;
            rows.Add(new RowModel
            {
                Label = "import\nall",
                Description = $"imports the songs not imported yet from your disc. {done} of {songs.Count} imported now. "
                    + "pick them in settings > sound: match music, menu music.",
                Value = () => "START",
                Step = _ => Import.ImportSongs(id),
                Action = true,
                Section = first
            });
            foreach (ImportItemInfo item in songs)
            {
                bool made = ImportGames.Imported(item);
                Track? t = TrackCatalog.Find(item.Name);
                string status = item.Status switch
                {
                    ItemImportStatus.Complete => "imported. a: again. x: delete.",
                    ItemImportStatus.Stale => "made an older way. a: again. x: delete.",
                    ItemImportStatus.Missing => "a: import just this one.",
                    _ => Import.ItemDescription(id, item),
                };
                string desc = t == null ? ImportGames.ItemName(item) + ". " + status : status + " " + MusicCatalog.Of(t).Where;
                rows.Add(new RowModel
                {
                    Label = t == null ? ImportGames.ItemLabel(item) : SongLabel(MusicCatalog.Of(t).Label),
                    Description = Cut(desc),
                    Value = () => ImportGames.ItemValue(id, item),
                    Step = _ => Import.ImportOne(id, item),
                    Action = true,
                    Delete = made ? () => Import.Clear(id, new[] { item }, ImportGames.ItemName(item)) : null,
                    Section = t == null ? null : MusicCatalog.Of(t).Category.ToUpperInvariant()
                });
            }
            return rows;
        }

        private static string Cut(string desc) => desc.Length > 130 ? desc[..127] + "..." : desc;

        // ---- SECOND HUNT SETTINGS ----

        private List<Track> ShownSongs() => MusicLibrary.Shown(ImportRoot, HiddenList);

        private const float MusicValueWidth = 52; // the value box's text (measured on -fecanvas: "P1 TALLO" fits)

        // the value box (~7 letters, two short lines): SHUFFLE, the game's own (`own`), or the song as "P1 CHOZO"
        private string MusicValue(string choice, string own)
        {
            if (choice == MusicLibrary.Shuffle) return "SHUFFLE";
            // the ALL tab's shuffle says so (owner 2026-12-10: "the menu row should idicate whatever shuffle is on"); the
            // settings' value cell fits it (Cell: 120 wide, the text shrunk to fit if need be)
            if (choice == MusicLibrary.ShuffleAll) return "SHUFFLE ALL";
            if (MusicLibrary.Find(choice) is not Track t || !TrackCatalog.Usable(ImportRoot, t)) return own;
            string word = MusicLibrary.ShortTitle(t).Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .FirstOrDefault(w => w is not ("the" or "a" or "g.f.s.")) ?? "";
            word = new string(word.Where(Char.IsLetterOrDigit).Take(5).ToArray()).ToUpperInvariant();
            string Value(string w) =>
                $"P{t.Game[^1]} {w}";
            // the word shortened to the box (wide letters: "P1 PUZZ", not "P1 PUZZL" over its edge)
            while (word.Length > 3 && _drawMenu != null && _drawMenu.Font.Measure(Value(word)) > MusicValueWidth) word = word[..^1];
            return Value(word);
        }

        // the description's words for a choice: "shuffle", the song's name and game, or the game's own
        private string MusicWords(string choice, string own)
        {
            if (choice == MusicLibrary.Shuffle) return "shuffle of your playlist";
            if (choice == MusicLibrary.ShuffleAll) return "shuffle of every song";
            return MusicLibrary.Find(choice) is Track t && TrackCatalog.Usable(ImportRoot, t)
                ? $"{MusicLibrary.ShortTitle(t)} ({MusicLibrary.GameName(t.Game).ToLowerInvariant()})" : own;
        }

        private List<RowModel> MusicSettingRows()
        {
            // one scan of the songs for the whole list (it was three: each is a folder and an import record per song, and
            // every settings page and CONTROLS on Android makes these rows)
            List<Track> songs = MusicLibrary.Imported(ImportRoot);
            int imported = songs.Count;
            int ShownOf(ICollection<string>? hidden) => songs.Count(t => !MusicLibrary.Off(hidden, t.Id)); // (MusicLibrary.Shown)
            string none = imported == 0 ? " import songs in import games." : "";
            return new List<RowModel>
            {
                new()
                {
                    Label = "match\nmusic",
                    Description = $"your matches: {MusicWords(_settings.MatchMusic, "each arena's own")}. a: pick arena music, shuffle or a song."
                        + none,
                    Value = () => MusicValue(_settings.MatchMusic, "ARENA"),
                    Step = _ => OpenSongBrowser(SongPick.Match),
                    Action = true
                },
                new()
                {
                    Label = "menu\nmusic",
                    Description = $"the main menu: {MusicWords(_settings.MenuMusic, "the game's own")}. a: pick its own music, shuffle or a song."
                        + none,
                    Value = () => MusicValue(_settings.MenuMusic, "ORIGINAL"),
                    Step = _ => OpenSongBrowser(SongPick.Menu),
                    Action = true
                },
                new()
                {
                    Label = "music\npicker",
                    Description = "on: a small music row under each match's rules, to pick that match's song as you set it up.",
                    Value = () => _settings.MusicPicker ? "ON" : "OFF",
                    Step = _ => _settings.MusicPicker = !_settings.MusicPicker
                },
                // one list, a tick column for the matches and one for the menus (owner 2026-12-10; it was ARENA SONGS and
                // MENU SONGS, two rows into the same browser; the label is 0.5.1's)
                new()
                {
                    Label = "song\nlist",
                    Description = imported == 0 ? "the songs you import show here: untick the ones you never want in your matches or in the menus."
                        : $"the songs match music, menu music and their shuffles pick from. arenas: {ShownOf(_settings.HiddenSongs)} of {imported} on. menus: {ShownOf(_settings.MenuHiddenSongs())}.",
                    Value = () => "OPEN",
                    Step = _ => OpenSongBrowser(SongPick.Lists),
                    Action = true
                },
            };
        }

        // ---- the song browser: games, a game's areas, an area's songs ----

        private void OpenSongBrowser(SongPick pick)
        {
            if (_songFilterRows == null) return;
            _songPick = pick;
            _songLobbyBack = -1;
            AllTab = false; // (PLAYLIST shown each time it opens)
            _songFilterRows.Title = pick switch
            {
                SongPick.Match => "MATCH MUSIC", SongPick.Menu => "MENU MUSIC", _ => "SONG LIST"
            };
            _stepMenu?.GoTo(_songFilterRows.Page);
        }

        private string Choice => _songPick == SongPick.Menu ? _settings.MenuMusic : _settings.MatchMusic;

        // the pick: saved, and back to SOUND (its rows read it as it comes in)
        private void Pick(string choice)
        {
            if (_songPick == SongPick.Menu) _settings.MenuMusic = choice;
            else _settings.MatchMusic = choice;
            _settings.Save(_settingsPath);
            SongsBackTo(_stepMenu);
        }

        // a rules page's MUSIC box (MultiplayerMenu.OpenSongs): MATCH MUSIC's list, picked or backed out of to that page
        public void OpenLobbySongs(MenuEngine menu)
        {
            if (_songFilterRows == null || menu.Page == null) return;
            _stepMenu = menu;
            _songPick = SongPick.Match;
            _songLobbyBack = menu.Page.Index;
            AllTab = false;
            _songFilterRows.Title = "MATCH MUSIC";
            menu.GoTo(_songFilterRows.Page);
        }

        private void SongsBackTo(MenuEngine? menu)
        {
            int back = _songLobbyBack >= 0 ? _songLobbyBack : _soundPage?.Page ?? SettingsPage;
            _songLobbyBack = -1;
            menu?.GoTo(back);
        }

        // the song pages opened from a rules page (ONLINE PLAY's hosted game stays up there: OnlineMenus.EnterOnline)
        private bool LobbySongsPage(int page) => _songLobbyBack >= 0
            && (page == _songFilterRows?.Page || page == _songGameRows?.Page || page == _songAreaRows?.Page);

        // MATCH MUSIC / MENU MUSIC's tabs (owner 2026-12-10: "those tabs should be playlist and all. playlist is the default
        // tab shown. it shows the songs you selected in the picker, just like it already does. the all tab shows all songs
        // for you to pick from, regardless of your playlist"): ALL on now, for the pick shown (MusicLibrary.MatchAll /
        // MenuAll); back on PLAYLIST each time the picker opens
        private static readonly string[] SongTabs = { "PLAYLIST", "ALL" };

        private bool AllTab
        {
            get => _songPick == SongPick.Menu ? MusicLibrary.MenuAll : MusicLibrary.MatchAll;
            set
            {
                if (_songPick == SongPick.Menu) MusicLibrary.MenuAll = value;
                else MusicLibrary.MatchAll = value;
            }
        }

        // the songs a page lists: every imported one to turn off; to pick from, the ones still on (PLAYLIST) or every
        // imported one (ALL)
        private List<Track> BrowseSongs() => Hiding ? MusicLibrary.Imported(ImportRoot) : MusicLibrary.Selectable(ImportRoot, HiddenList, AllTab);

        // a rows page's tab chips (RowsPage.TabNames; DrawOptions), over their tap items: the one shown lit orange, the
        // others dark with dim text, as the settings' sub-tabs (Controls' SubTabs strip)
        private void DrawRowTabs(MenuEngine menu, List<WidgetTri> tris)
        {
            if (menu.Page == null || RowsFor(menu.Page.Index) is not RowsPage p || !p.TabsOn) return;
            if (menu.ItemState(p.TabTap[0]) == MenuState.Hidden) return;
            _drawMenu = menu;
            _out = tris;
            int count = p.TabTap.Length, at = p.TabAt();
            float w = RowsPage.TabWidth(count);
            for (int t = 0; t < count; t++)
            {
                int tag = p.TabTap[t];
                MenuItem it = menu.Page.Items[tag];
                float x0 = it.X - w / 2, x1 = it.X + w / 2, top = it.Y - 192 + RowsPage.TabTop, bottom = it.Y - 192 + RowsPage.TabBottom;
                bool on = t == at;
                if (on) Fill(x0, top, x1, bottom, FrameOrange.R, FrameOrange.G, FrameOrange.B, 0.55f, tag);
                else Fill(x0, top, x1, bottom, 0, 0, 0, 0.43f, tag);
                Box(x0, top, x1, bottom, tag);
                int from = _out.Count;
                TextS(p.TabNames[t], it.X, top - (top - bottom - 8 * SizeM) / 2, 2, on ? White : Orange, tag, SizeM);
                if (!on) Dim(from, 0.75f);
            }
        }

        // a column's count on a group's button: "3/4" on, or just "42" when "42/43" would run into the other column's
        private string CountText(int on, int total)
        {
            string full = $"{on}/{total}";
            // (the menu font: 7 units a character, so four fit a column with room between the two; measured 2026-12-10)
            return full.Length <= 4 ? full : on.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        private static int OnCount(IEnumerable<Track> songs, List<string> hidden) => songs.Count(t => !MusicLibrary.Off(hidden, t.Id));

        // ON, OFF or SOME for a group in one of the lists, and its switch: anything on turns it all off, else all on
        // (every song of the group, imported or not, so one imported later keeps the group's choice)
        private static string GroupValue(List<Track> songs, List<string> hidden)
        {
            int on = OnCount(songs, hidden);
            return on == songs.Count ? "ON" : on == 0 ? "OFF" : "SOME";
        }

        private static void GroupStep(List<Track> songs, IEnumerable<string> ids, List<string> hidden)
        {
            bool anyOn = songs.Any(t => !MusicLibrary.Off(hidden, t.Id));
            foreach (string id in ids.ToList()) MusicLibrary.SetOff(hidden, id, anyOn);
        }

        // the MENU column's press (Y, or a tap on its box): saved at once, as the ARENA column's is by the row's Step
        private Action MenuColumn(Action change) => () =>
        {
            change();
            _settings.Save(_settingsPath);
        };

        // the first page: (picking) the game's own music and shuffle, then a row a game
        private List<RowModel> BrowseGameRows()
        {
            var rows = new List<RowModel>();
            List<Track> songs = BrowseSongs();
            if (!Hiding)
            {
                bool menu = _songPick == SongPick.Menu;
                string none = MusicLibrary.Imported(ImportRoot).Count == 0 ? " import songs in import games to pick one." : "";
                rows.Add(new RowModel
                {
                    Label = menu ? "original\nmusic" : "arena\nmusic",
                    Description = (menu ? "the main menu plays its own music." : "each arena plays its own music.") + none,
                    Value = () => Choice == "" || MusicLibrary.Find(Choice) == null && !MusicLibrary.IsShuffle(Choice) ? "PICKED" : "PICK",
                    Step = _ => Pick(""),
                    Action = true
                });
                // (ALL: a shuffle of every imported song, its own choice; owner 2026-12-10: "shuffle under all should
                // shuffle all")
                bool all = AllTab;
                string shuffle = all ? MusicLibrary.ShuffleAll : MusicLibrary.Shuffle;
                rows.Add(new RowModel
                {
                    Label = all ? "shuffle\nall" : "shuffle",
                    Description = all
                        ? (menu ? "another song each time, from every song you imported, ticked or not." : "another song each match, from every song you imported, ticked or not.")
                        : menu ? "another song each time, from the songs ticked under menu in song list."
                        : "another song each match, from the songs ticked under arena in song list.",
                    Value = () => Choice == shuffle ? "PICKED" : "PICK",
                    Step = _ => Pick(shuffle),
                    Disabled = () => (all ? MusicLibrary.Imported(ImportRoot) : ShownSongs()).Count == 0,
                    Action = true
                });
            }
            foreach (string game in MusicCatalog.Games)
            {
                List<Track> of = songs.Where(t => t.Game == game).ToList();
                if (of.Count == 0) continue;
                string name = GameLongName(game), count = of.Count == 1 ? "1 song" : $"{of.Count} songs";
                rows.Add(new RowModel
                {
                    Label = SongLabel(name),
                    Description =
                        Hiding
                        ? $"{count} {(game == HuntersMusic.Kind ? "from your " + name + " rom" : "imported from " + name)}. the counts: how many are on for arenas and for menus. a: open."
                        : $"{count} from {name}. a: go through them by area."
                            + (MusicLibrary.Find(Choice) is Track p && p.Game == game ? $" picked now: {MusicLibrary.ShortTitle(p)}." : ""),
                    Value = () => MusicLibrary.Find(Choice)?.Game == game ? "PICKED" : "OPEN",
                    Counts = Hiding ? () => (CountText(OnCount(of, ArenaOff), of.Count), CountText(OnCount(of, MenuOff), of.Count)) : null,
                    Step = _ => OpenBrowseGame(game),
                    Action = true
                });
            }
            return rows;
        }

        private void OpenBrowseGame(string game)
        {
            if (_songGameRows == null) return;
            _browseGame = game;
            _songGameRows.Title = MusicLibrary.GameName(game);
            _stepMenu?.GoTo(_songGameRows.Page);
        }

        // a game's page: (turning off) the whole game, then a row an area
        // an ALL SONGS row: both lists' boxes for the whole group (a press turns all of them off in that list when any is
        // on, else all on), and a hint that says where each list stands now
        private RowModel AllSongsRow(List<Track> songs, Func<IEnumerable<string>> ids, string what)
        {
            static string Words(string value) => value == "ON" ? "all on" : value == "OFF" ? "all off" : "some on";
            return new RowModel
            {
                Label = "all\nsongs",
                Describe = () => Cut($"{what} at once. arenas: {Words(GroupValue(songs, ArenaOff))}. menus: {Words(GroupValue(songs, MenuOff))}. a: arena. y: menu."),
                Value = () => GroupValue(songs, ArenaOff),
                Step = _ => GroupStep(songs, ids(), ArenaOff),
                Check = () => GroupValue(songs, ArenaOff) == "ON",
                Partly = () => GroupValue(songs, ArenaOff) == "SOME",
                Remove = MenuColumn(() => GroupStep(songs, ids(), MenuOff)),
                Check2 = () => GroupValue(songs, MenuOff) == "ON",
                Partly2 = () => GroupValue(songs, MenuOff) == "SOME",
                Action = true
            };
        }

        private List<RowModel> BrowseAreaRows()
        {
            var rows = new List<RowModel>();
            string game = _browseGame, name = GameLongName(game);
            List<Track> songs = BrowseSongs().Where(t => t.Game == game).ToList();
            if (songs.Count == 0) return rows;
            if (Hiding) rows.Add(AllSongsRow(songs, () => MusicCatalog.Ids(game), $"every song from {name}"));
            foreach (string area in MusicCatalog.Categories(game))
            {
                List<Track> of = songs.Where(t => MusicCatalog.Of(t).Category == area).ToList();
                if (of.Count == 0) continue;
                rows.Add(new RowModel
                {
                    Label = SongLabel(area),
                    Description = AreaWords(game, area) + (of.Count == 1 ? " 1 song. a: open." : $" {of.Count} songs. a: open."),
                    Value = () => of.Any(t => t.Id == Choice) ? "PICKED" : "OPEN",
                    Counts = Hiding ? () => (CountText(OnCount(of, ArenaOff), of.Count), CountText(OnCount(of, MenuOff), of.Count)) : null,
                    Step = _ => OpenBrowseArea(area),
                    Action = true
                });
            }
            return rows;
        }

        private void OpenBrowseArea(string area)
        {
            if (_songAreaRows == null) return;
            _browseArea = area;
            _songAreaRows.Title = area.ToUpperInvariant();
            _stepMenu?.GoTo(_songAreaRows.Page);
        }

        // an area's page: (turning off) the whole area, then a row a song
        private List<RowModel> BrowseSongRows()
        {
            var rows = new List<RowModel>();
            string game = _browseGame, area = _browseArea;
            List<Track> songs = BrowseSongs().Where(t => t.Game == game && MusicCatalog.Of(t).Category == area).ToList();
            if (songs.Count == 0) return rows;
            if (Hiding && songs.Count > 1) rows.Add(AllSongsRow(songs, () => MusicCatalog.Ids(game, area), $"every {area} song"));
            foreach (Track t in songs)
            {
                MusicCatalog.Entry e = MusicCatalog.Of(t);
                rows.Add(Hiding
                    ? new RowModel
                    {
                        Label = SongLabel(e.Label),
                        Description = Cut($"{e.Where} a: arena. y: menu. x: play."),
                        Value = () => MusicLibrary.Off(ArenaOff, t.Id) ? "OFF" : "ON",
                        Step = _ => MusicLibrary.SetOff(ArenaOff, t.Id, !MusicLibrary.Off(ArenaOff, t.Id)),
                        Check = () => !MusicLibrary.Off(ArenaOff, t.Id),
                        Remove = MenuColumn(() => MusicLibrary.SetOff(MenuOff, t.Id, !MusicLibrary.Off(MenuOff, t.Id))),
                        Check2 = () => !MusicLibrary.Off(MenuOff, t.Id),
                        Action = true,
                        Play = () => PreviewToggle(t),
                        Playing = () => PreviewSong == t.Id
                    }
                    : new RowModel
                    {
                        Label = SongLabel(e.Label),
                        Description = Cut($"{e.Where} a: pick it. x: play."),
                        Value = () => Choice == t.Id ? "PICKED" : "PICK",
                        Step = _ => Pick(t.Id),
                        Action = true,
                        Play = () => PreviewToggle(t),
                        Playing = () => PreviewSong == t.Id
                    });
            }
            return rows;
        }

        // the rows pages' drawn marks (DrawOptions), owner 2026-10-29: a RowModel.Check row's value box narrowed to a square
        // (its own ROM box, focus look and all) with a tick in it when on, or a dash when only some of a group is on; and
        // a play triangle or pause bars in a RowModel.Play row's X box. On the songs page (CheckRight) the checkbox goes to
        // the X box's place and the play box just left of it; a two-checkbox row (Check2) has its second box there, the
        // first ColGap left of it and the play box left of that. Marks are tagged with their box's item, so they
        // move and hide with it.
        private void DrawRowMarks(MenuEngine menu, List<WidgetTri> tris)
        {
            if (menu.Page == null || RowsFor(menu.Page.Index) is not RowsPage p) return;
            int shown = Math.Min(RowsShown(p), RowsPerPage);
            if (!p.Rows.Skip(p.Offset).Take(shown).Any(m => m.Check != null || m.Play != null || m.Counts != null)) return;
            _drawMenu = menu;
            _out = tris;
            // a checkbox doesn't pulse (owner 2026-10-29): its box is drawn from its look's first frame, not the focus loop
            for (int r = 0; r < shown; r++)
            {
                if (p.Rows[p.Offset + r].Check != null) Steady(menu, p.Box[r], tris);
            }
            var bounds = new Dictionary<int, (float X0, float Y0, float X1, float Y1)>();
            for (int r = 0; r < shown; r++)
            {
                bounds[p.Box[r]] = (float.MaxValue, float.MaxValue, float.MinValue, float.MinValue);
                bounds[p.Del[r]] = (float.MaxValue, float.MaxValue, float.MinValue, float.MinValue);
                if (p.Chk2.Length > r) bounds[p.Chk2[r]] = (float.MaxValue, float.MaxValue, float.MinValue, float.MinValue);
            }
            int count = tris.Count;
            for (int i = 0; i < count; i++)
            {
                WidgetTri tri = tris[i];
                if (!bounds.TryGetValue(tri.Item, out var b)) continue;
                bounds[tri.Item] = (MathF.Min(b.X0, MinX(tri)), MathF.Min(b.Y0, MinY(tri)), MathF.Max(b.X1, MaxX(tri)), MathF.Max(b.Y1, MaxY(tri)));
            }
            bool Centre(int item, out float cx, out float cy)
            {
                var b = bounds[item];
                cx = (b.X0 + b.X1) / 2;
                cy = (b.Y0 + b.Y1) / 2;
                return b.X1 >= b.X0; // (no triangles: hidden)
            }
            // an item's triangles: each corner pulled `squeeze` towards x = cx, then all moved by dx
            void Reshape(int item, float cx, float squeeze, float dx)
            {
                static float X(float x, float cx, float s, float dx) => (x > cx + 0.01f ? x - s : x < cx - 0.01f ? x + s : x) + dx;
                for (int i = 0; i < count; i++)
                {
                    WidgetTri tri = tris[i];
                    if (tri.Item != item) continue;
                    tri.A.X = X(tri.A.X, cx, squeeze, dx);
                    tri.B.X = X(tri.B.X, cx, squeeze, dx);
                    tri.C.X = X(tri.C.X, cx, squeeze, dx);
                    tris[i] = tri;
                }
            }
            void Line(float x0, float y0, float x1, float y1, float w, float a, int tag)
            {
                float lx = x1 - x0, ly = y1 - y0, len = MathF.Sqrt(lx * lx + ly * ly);
                float nx = -ly / len * w / 2, ny = lx / len * w / 2;
                x0 -= lx / len * w / 4; y0 -= ly / len * w / 4; // a little past each end, so the tick's corner closes
                x1 += lx / len * w / 4; y1 += ly / len * w / 4;
                var c0 = new UiVertex(x0 + nx, y0 + ny, 0, 0, White.R, White.G, White.B, a);
                var c1 = new UiVertex(x1 + nx, y1 + ny, 0, 0, White.R, White.G, White.B, a);
                var c2 = new UiVertex(x1 - nx, y1 - ny, 0, 0, White.R, White.G, White.B, a);
                var c3 = new UiVertex(x0 - nx, y0 - ny, 0, 0, White.R, White.G, White.B, a);
                _out.Add(new WidgetTri { A = c0, B = c1, C = c2, TextureId = -1, Item = tag });
                _out.Add(new WidgetTri { A = c0, B = c2, C = c3, TextureId = -1, Item = tag });
            }
            // the play mark green, the pause bars amber, so a playing song stands out (owner 2026-10-29)
            (float R, float G, float B) Play = (0.35f, 1f, 0.45f), Pause = (1f, 0.65f, 0.2f);
            const float playGap = 22; // the play box's centre, left of the checkbox's (16 wide + 6)
            for (int r = 0; r < shown; r++)
            {
                RowModel m = p.Rows[p.Offset + r];
                float alpha = m.Disabled?.Invoke() == true ? 0.4f : 1;
                bool two = m.Check2 != null && p.Chk2.Length > r;
                void Mark(float x, float y, bool on, bool partly, int tag)
                {
                    if (on)
                    {
                        Line(x - 3.6f, y + 0.2f, x - 1.1f, y - 2.8f, 2, alpha, tag);
                        Line(x - 1.1f, y - 2.8f, x + 3.8f, y + 3.6f, 2, alpha, tag);
                    }
                    else if (partly) Fill(x - 3.5f, y + 1, x + 3.5f, y - 1, White.R, White.G, White.B, alpha, tag);
                }
                if (m.Check != null && Centre(p.Box[r], out float bx, out float by))
                {
                    float dx = p.CheckRight ? p.CheckDx - (two ? RowsPage.ColGap : 0) : 0;
                    Reshape(p.Box[r], bx, p.Squeeze, dx);
                    bx += dx;
                    Mark(bx, by, m.Check(), m.Partly?.Invoke() == true, p.Box[r]);
                }
                // a group's button (Counts): widened and moved to span the two columns, a count under each name
                if (m.Counts != null && m.Check == null && p.Chk2.Length > r && Centre(p.Box[r], out float wx, out _))
                    Reshape(p.Box[r], wx, p.Squeeze + 8 - (RowsPage.ColGap / 2 + 19), p.CheckDx - RowsPage.ColGap / 2);
                if (two && Centre(p.Chk2[r], out float cx2, out float cy2))
                    Mark(cx2, cy2, m.Check2!(), m.Partly2?.Invoke() == true, p.Chk2[r]);
                if (m.Play != null && Centre(p.Del[r], out float px, out float py))
                {
                    int tag = p.Del[r];
                    if (p.CheckRight && m.Check != null)
                    {
                        float gap = two ? RowsPage.ColGap * 2 : playGap; // (owner 2026-12-10: the three boxes evenly spaced)
                        Reshape(tag, px, 0, -gap);
                        px -= gap;
                    }
                    if (m.Playing?.Invoke() == true)
                    {
                        Fill(px - 3.5f, py + 4, px - 1, py - 4, Pause.R, Pause.G, Pause.B, alpha, tag);
                        Fill(px + 1, py + 4, px + 3.5f, py - 4, Pause.R, Pause.G, Pause.B, alpha, tag);
                    }
                    else
                        _out.Add(new WidgetTri
                        {
                            A = new UiVertex(px - 3, py + 4.5f, 0, 0, Play.R, Play.G, Play.B, alpha),
                            B = new UiVertex(px + 4.5f, py, 0, 0, Play.R, Play.G, Play.B, alpha),
                            C = new UiVertex(px - 3, py - 4.5f, 0, 0, Play.R, Play.G, Play.B, alpha),
                            TextureId = -1,
                            Item = tag
                        });
                }
            }
        }

        // an item's triangles in `tris` swapped for its current look at frame 0 (a still), placed as MenuEngine.Collect
        // places them; left alone mid-transition (a fade in or out plays as the ROM has it)
        private static void Steady(MenuEngine menu, int item, List<WidgetTri> tris)
        {
            int code = menu.ItemCode(item);
            if (MenuStateCode.IsTransition(code)) return;
            if (menu.ItemState(item) == MenuState.Hidden) return;
            int at = tris.FindIndex(x => x.Item == item);
            if (at < 0) at = tris.Count; // (drawn nothing this frame: the focus pulse at its faded end)
            MenuItem it = menu.Page!.Items[item];
            MenuItemState? look = it.GetState(code);
            if (look == null || look.WidgetIndex < 0) return;
            var still = new List<WidgetTri>();
            menu.Widgets.Evaluate(look.WidgetIndex, BrightestFrame(menu, look.WidgetIndex), loop: true, alpha: 1, still);
            if (it.StretchX != 0 || it.StretchDown != 0) MenuEngine.Stretch(still, 0, it.StretchX, it.StretchDown);
            for (int i = 0; i < still.Count; i++)
            {
                WidgetTri tri = still[i];
                tri.A.X += it.X; tri.B.X += it.X; tri.C.X += it.X;
                tri.A.Y += it.Y; tri.B.Y += it.Y; tri.C.Y += it.Y;
                tri.Z += it.Depth;
                still[i] = tri;
            }
            menu.TransformTris(item, still, 0);
            for (int i = 0; i < still.Count; i++)
            {
                WidgetTri tri = still[i];
                tri.Item = item;
                still[i] = tri;
            }
            tris.RemoveAll(x => x.Item == item);
            tris.InsertRange(Math.Min(at, tris.Count), still);
        }

        // a look's frame drawn most solidly: the focus look's pulse fades its box right out (frame 0 drew nothing, so the
        // focused checkbox -- "all songs" as a page opens, a tapped song -- lost its box and its tick, owner 2026-10-29)
        private static readonly Dictionary<(object, int), int> s_brightest = new(); // (by menu file: indexes are its own)

        private static int BrightestFrame(MenuEngine menu, int widget)
        {
            if (s_brightest.TryGetValue((menu.Widgets, widget), out int best)) return best;
            float most = -1;
            var frame = new List<WidgetTri>();
            for (int f = 0, n = Math.Min(menu.Widgets.FrameCount(widget), 240); f < n; f++)
            {
                frame.Clear();
                menu.Widgets.Evaluate(widget, f, loop: true, alpha: 1, frame);
                float sum = frame.Sum(x => x.A.A + x.B.A + x.C.A);
                if (sum > most + 0.001f) { most = sum; best = f; }
            }
            return s_brightest[(menu.Widgets, widget)] = best;
        }

        private static string GameLongName(string game) => game switch
        {
            "mph" => "metroid prime hunters",
            "mp1" => "metroid prime",
            "mp2" => "prime 2 echoes",
            "mp3" => "prime 3 corruption",
            _ => game,
        };

        // what an area's songs are
        private static string AreaWords(string game, string area) => area switch
        {
            MusicCatalog.Battles => $"fights heard all over {GameLongName(game)}.",
            MusicCatalog.MenusEndings => game == HuntersMusic.Kind ? "the intro, menus, results and credits." : "the title screen, menus, ending and credits.",
            MusicCatalog.Other => $"songs heard in many places in {GameLongName(game)}.",
            "multiplayer" => game == HuntersMusic.Kind ? "the multiplayer arenas' own themes." : "echoes' own multiplayer matches.",
            _ when AreaHasFights(game, area) => $"songs heard only in {area}, its fights too.",
            // (MPH's boss and hunter fights are all under battles: cretaphid, slench and the hunters fight in more than one area)
            _ when game == HuntersMusic.Kind => $"songs heard only in {area}. its boss fights are under battles.",
            _ => $"songs heard only in {area}.",
        };

        // an area holds a fight song of its own (the catalog's labels: "thardus fight", "gorea fight"); owner 2026-12-10: "a lot
        // of hint text says "bosses too" when those are somewhere else"
        private static bool AreaHasFights(string game, string area) =>
            MusicLibrary.All.Any(t => t.Game == game && MusicCatalog.Of(t) is { } e && e.Category == area && e.Label.Contains("fight"));

        // the song lists' label column: the ROM's 64 px label (~11 letters a line: "frigate orpheon music a" took 4 lines and ran
        // into the next row on the Odin, owner 2026-10-16) widened to 128 (-fecanvas 72: still clear of the panel's left
        // edge, and the X box clear of its right)
        private const float SongLabelGrow = 64, SongLabelWidth = 64 + SongLabelGrow;

        // a song's label: one line if it fits the column, else two, split where the wider line is narrowest -- within two
        // letters of that, the most words on the first line ("frigate orpheon / music a", not "frigate / orpheon music a";
        // "metroid prime battle / (exoskeleton)")
        private string SongLabel(string text)
        {
            // the font: the menu of the call that opened or paged the list (else drawn last; else ~6 px a letter)
            float Width(string s) => (_stepMenu ?? _drawMenu)?.Font.Measure(s) ?? s.Length * 6;
            string[] w = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (w.Length < 2 || Width(text) <= SongLabelWidth) return text;
            float[] wide = Enumerable.Range(1, w.Length - 1)
                .Select(i => Math.Max(Width(String.Join(" ", w.Take(i))), Width(String.Join(" ", w.Skip(i))))).ToArray();
            float near = Math.Max(wide.Min(), Math.Min(wide.Min() + 12, SongLabelWidth)); // and never past the column
            int at = Array.FindLastIndex(wide, x => x <= near) + 1;
            return String.Join(" ", w.Take(at)) + "\n" + String.Join(" ", w.Skip(at));
        }
    }
}
