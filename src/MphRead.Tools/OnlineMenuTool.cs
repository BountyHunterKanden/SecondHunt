using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using MphRecomp.Campaign;
using MphRecomp.Frontend;
using MphRecomp.Multiplayer;
using MphRecomp.Multiplayer.Net;
using MphRecomp.Online;
using MphRecomp.Online.Voice;
using MphRecomp.Replay;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace MphRead
{
    // ONLINE PLAY's menus (Core Frontend/OnlineMenus.cs), on the PC:
    //   -onlinemenu                 the hub, BROWSE, a game's details, WHO CAN JOIN, the friends pages, HUNTER LICENSE, ONLINE
    //                               SETTINGS and the first-visit notice with
    //                               sample data (no server), 1920 x 1080 -> extract_out/online_menus/build/online_<page>.png,
    //                               to set beside the picked mockups
    //   -onlinemenutest [server=]   live: a PC host opens a game on the server (default the live one), then the menus (a
    //                               FrontendSession) find it on BROWSE, open it, press JOIN, pick Kanden on SELECT HUNTER,
    //                               get a seat and wait; the host starts; PASS = the menus ask to play it (StartMatch,
    //                               net=online) as the joiner's seat, as Kanden, and after it (results handed in as the
    //                               match screen leaves them) open on RESULTS, count a Wi-Fi win and head to head, and
    //                               PLAY AGAIN goes back to the same lobby; the host's START plays the rematch.
    //                               Renders the live hub / browse / details beside the sample ones (online_live_<page>.png)
    //   -onlinefriendstest [server=] live: the menus (a FrontendSession with its own key) and two PC hunters on the server:
    //                               FIND A HUNTER searches one by name and sends ADD FRIEND (they accept); the other enters
    //                               the menus' code while the menus type theirs on the keypad (friends at once, vanilla);
    //                               the first sends a rival request the menus accept on REQUESTS; a friend's row opens their
    //                               HUNTER LICENSE (the license A uploaded), BLOCK / UNBLOCK from it; the menus' own license
    //                               is on the server. PASS = both rosters agree. Renders every tab, FIND A HUNTER page and
    //                               the license (online_live_friends_<tab>.png, _add_<tab>.png, online_live_license.png)
    //   -onlinecreatetest [seats=3] [bots=1] [who=0] [teams=0] [look=trooper|darksamus [skin=] [hd=] [pictures=]] [lobbyedit=1] [server=]
    //                               (lobbyedit=1, release 0.2.0 F2: in the lobby the host's bot card steps the bot's hunter, LEVEL its
    //                               level, REMOVE takes it out and ADD BOT on the freed seat puts one back, the joiner seeing each;
    //                               with teams=1 the joiner asks for the other team (RequestTeam), the host's TEAM swaps it back
    //                               and the joiner's repeating LOOKs don't undo that)
    //                               (rulesedit=1, owner 2026-10-15: the host taps its own seat card, SELECT HUNTER's MODE tab
    //                               opens the mode page (it used to be dead), BOUNTY -> its rules -> SELECT HUNTER -> a pick
    //                               -> the lobby; then EDIT LOBBY (owner 2026-11-22) -> WHO CAN JOIN PLAYERS + 1 -> back (dropped),
    //                               EDIT LOBBY -> PLAYERS + 1 -> UPDATE (owner 2026-11-11) -> the same lobby; the joiner and
    //                               the server's card see Bounty and the extra person's seat, the game still hosted; a served
    //                               game on a server before OnlineMatch.SeatsSinceServer: UPDATE only)
    //                               (served: a server from 0.8.0 with --matchhost (DEDICATED_SERVERS.md D4) runs the game: the
    //                               menus own its lobby (a joiner with the host's controls); lobbyedit / rulesedit go to the
    //                               server's match host as OWNER messages; START is the server's; the rematch isn't checked)
    //                               live: the menus CREATE a game, a PC joiner joins, START; then the rematch: both matches
    //                               over, the menus on RESULTS, PLAY AGAIN -> the same lobby (the joiner shown on the
    //                               results until its LOOK), the joiner back as Spire, START again
    //   -onlinehost [joiners=1] [bots=1] [mode=Battle] [arena=Combat Hall] [time=120] [wait=900] [server=]
    //                               a PC host for a device to JOIN from the menus: opens a public game, waits up to `wait` s
    //                               for the joiners, starts 3 s after the last one and plays the match (bots as filler)
    internal static class OnlineMenuTool
    {
        private static string RomKey => LanSession.RomKeyFor(Paths.MphKey);
        private static T Wait<T>(System.Threading.Tasks.Task<T> task) => task.GetAwaiter().GetResult();

        private static string OutDir()
        {
            string dir = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "extract_out", "online_menus", "build"));
            Directory.CreateDirectory(dir);
            return dir;
        }

        private static Dictionary<string, string> Args(string[] args) => args.Skip(1).Select(a => a.Split('=', 2))
            .Where(p => p.Length == 2).ToDictionary(p => p[0], p => p[1]);

        private static FrontendSession Session(string dir)
        {
            RecompMenus.OnlineNoticeSkipped = true; // (the first-visit notice would take the tests' key presses: -onlinemenu shows it)
            Directory.CreateDirectory(dir);
            return FrontendSession.Load(Paths.FileSystem, settingsPath: Path.Combine(dir, "recomp_settings.json"));
        }

        // `frames` menu frames at 60 Hz in real time (the network answers in real time)
        private const float OnlineTabX0 = 319, OnlineTabY = 597, OnlineTabStep = 78; // the card's tab strip on the 1920 x 1080 canvas

        private static void Run(FrontendSession s, int frames)
        {
            for (int f = 0; f < frames; f++)
            {
                s.Tick();
                Thread.Sleep(16);
            }
        }

        private static bool RunUntil(FrontendSession s, Func<bool> done, int seconds)
        {
            var clock = Stopwatch.StartNew();
            while (!done() && clock.Elapsed.TotalSeconds < seconds)
            {
                s.Tick();
                Thread.Sleep(16);
            }
            return done();
        }

        private static string Shot(FrontendSession s, string name)
        {
            s.Build(1920, 1080);
            using Image<Rgba32> img = FrontendTool.RasterCanvas(s.DrawList, 1920, 1080);
            string path = Path.Combine(OutDir(), name + ".png");
            img.SaveAsPng(path);
            Console.WriteLine($"  page {s.Menu.Page?.Index} -> {path}");
            return path;
        }

        private static PlayerCard Card(string name, int tag, string presence = Presence.Online, bool friend = false, bool rival = false,
            string? game = null) => new()
        {
            Code = (name.GetHashCode() & 0x7fffffff).ToString("D12")[..12], Name = name, Tag = tag, Presence = presence, Friend = friend,
            Rival = rival, GameId = game, License = SamplePick(name),
        };

        // the preview's licenses (their FavoriteHunter = the players' round icons, as their HUNTER LICENSE cards show it): a
        // hunter's name plays that hunter; ONYX and ECHO never uploaded a license (the person disc)
        private static string? SamplePick(string name)
        {
            if (name is "ONYX" or "ECHO") return null;
            // recolour=1: the friends pick TROOPER (each skin) / DARK SAMUS, their cards' icons the look-alike recolour where
            // this device has no picture of that skin (run it without pictures= to see the fallback)
            if (_recolour && name switch
            {
                "KANDEN" => ("trooper", "MP1PowerTrooper"), "ZEPHYR" => ("trooper", "MP1IceTrooper"), "AURORA" => ("trooper", "MP1WaveTrooper"),
                "MAGMOOR" => ("trooper", "MP1PlasmaTrooper"), "VESPER" or "BLITZ" => ("darksamus", "MP2DarkSamus"),
                "NOXUS" => ("darksamus", "MP3DarkSamus"), _ => default((string, string)?),
            } is (string id, string skin))
            {
                var c = MphRecomp.Multiplayer.Characters.All.First(k => k.Id == id);
                var lic = new HunterLicense { OnlineMatches = 3, ChoiceHunter = (int)c.Base, ChoiceCharacter = id };
                lic.SkinChoice[id] = skin;
                return System.Text.Json.JsonSerializer.Serialize(lic);
            }
            int hunter = Enum.TryParse(name, true, out Hunter h) && h <= Hunter.Weavel ? (int)h : (name.Length * 7 + name[0]) % 7;
            return "{\"V\":1,\"OnlineMatches\":3,\"FavoriteHunter\":" + hunter + "}";
        }

        private static bool _recolour;

        // -onlineresultsshots: an online match's RESULTS with ADD FRIEND in each look (add, their request, ours sent, friends,
        // blocked), 4 players, 8 players and teams; each also with a button focused; as a public build shows it. A tap in the
        // middle of each button has to press that row's. No connection (the server is a dead local port)
        public static void ResultsShots(string[] args)
        {
            if (!ToolPaths.UseDesktopExtraction()) return;
            string dir = Path.Combine(Path.GetTempPath(), "online-results-shots");
            RecompMenus.OnlineServerOverride = "ws://127.0.0.1:1/v1/ws";
            MphRecomp.Config.RecompSettings.PublicBuild = true;
            int fails = 0;
            string[] names = { "SAMUS", "KANDEN", "WWWWWWWWWW", "noxus", "ZEPHYR", "AURORA", "Hunter1234", "ONYX" };
            foreach ((string shot, int count, bool teams) in new[] { ("two", 2, false), ("four", 4, false), ("four_teams", 4, true), ("eight", 8, false) })
            {
                PlayerCard[] cards = names.Select((n, i) => Card(n, 1000 + i)).ToArray();
                var roster = new RosterMsg
                {
                    Friends = new List<PlayerCard> { cards[3], cards[6] },
                    Requests = new List<RequestInfo>
                    {
                        new() { Player = cards[2], Kind = LinkKind.Friend, Incoming = true },
                        new() { Player = cards[4], Kind = LinkKind.Friend, Incoming = false },
                    },
                    Blocked = new List<PlayerCard> { cards[5] },
                };
                FrontendSession s = Session(dir);
                s.Recomp.OnlinePreviewResults(cards[0], Enumerable.Range(0, count).ToDictionary(i => i, i => cards[i]), roster);
                var settings = new MatchSettings { LocalSeat = 0 };
                s.Multiplayer.ArmOnlineMatch(settings, RecompMenus.OnlinePages.Hub);
                MatchResults.Last = new MatchResults
                {
                    Mode = teams ? GameMode.BattleTeams : GameMode.Battle, LocalSeat = 0, Teams = teams,
                    Rows = Enumerable.Range(0, count).Select(i => new MatchResults.Player(i, Hunter.Kanden, names[i], false,
                        teams ? i / 2 : 0, i, 10 - i, 0, 10 - i, i, 0, 0, 0, 0, 0, 0, 0, 0, 50, 0)).ToArray(),
                };
                s.Start(MultiplayerMenu.ResultsPage);
                RunUntil(s, () => s.Menu.Page?.Index == MultiplayerMenu.ResultsPage && s.Menu.PendingPage == -1, 10);
                Run(s, 300);
                Shot(s, "results_friend_" + shot);
                // pulse=1: the "they asked you" border through one whole beat, 20 frames
                for (int k = 0; args.Contains("pulse=1") && shot is "four" or "eight" && k < 20; k++)
                {
                    int at = k * RecompMenus.ResAskPulseMs / 20;
                    while (Math.Abs(Environment.TickCount64 % RecompMenus.ResAskPulseMs - at) > 20) System.Threading.Thread.Sleep(5);
                    Shot(s, $"results_friend_{shot}_pulse{k:D2}");
                }
                for (int row = 1; row < count; row++)
                {
                    if (!s.Recomp.ResultsFriendShown(s.Menu, row))
                    {
                        fails++;
                        Console.WriteLine($"FAIL {shot}: row {row} has no button");
                    }
                }
                if (s.Recomp.ResultsFriendShown(s.Menu, 0))
                {
                    fails++;
                    Console.WriteLine($"FAIL {shot}: this device's own row has a button");
                }
                // a pad: every button reached with the d-pad alone, from the item RESULTS starts on
                {
                    s.Navigate(0, 1);
                    var seen = new HashSet<int> { s.Menu.FocusedItem() };
                    var next = new Queue<int>(seen);
                    while (next.TryDequeue(out int from))
                    {
                        foreach ((int dx, int dy) in new[] { (1, 0), (-1, 0), (0, 1), (0, -1) })
                        {
                            s.Menu.Focus(from);
                            s.Navigate(dx, dy);
                            if (seen.Add(s.Menu.FocusedItem())) next.Enqueue(s.Menu.FocusedItem());
                        }
                    }
                    int reached = 0;
                    for (int row = 1; row < count; row++)
                    {
                        s.Recomp.ResultsFriendFocus(s.Menu, row);
                        if (seen.Contains(s.Menu.FocusedItem())) reached++;
                        else
                        {
                            fails++;
                            Console.WriteLine($"FAIL {shot}: the d-pad never reaches row {row}'s button");
                        }
                    }
                    Console.WriteLine($"  {shot}: the d-pad reaches {reached} of {count - 1} buttons ({seen.Count} items in all)");
                }
                s.Recomp.ResultsFriendFocus(s.Menu, 1);
                Run(s, 60);
                Shot(s, "results_friend_" + shot + "_focus");
                if (count > 2) // (the row that asked, selected)
                {
                    s.Recomp.ResultsFriendFocus(s.Menu, 2);
                    Run(s, 60);
                    Shot(s, "results_friend_" + shot + "_focus_asked");
                }
                for (int row = 1; row < count; row++)
                {
                    (float x, float y) = RecompMenus.ResultsFriendAt(row, count > 4);
                    s.TouchDs(x, y);
                    s.Tick();
                    int hit = s.Menu.Page?.Index == MultiplayerMenu.ResultsPage ? s.Recomp.ResultsFriendPressed : -2;
                    s.Popup?.Close();
                    Run(s, 5);
                    s.Popup?.Close();
                    if (hit == row) continue;
                    fails++;
                    Console.WriteLine($"FAIL {shot}: a tap on row {row}'s button pressed {hit} (page {s.Menu.Page?.Index})");
                }
            }
            Console.WriteLine(fails == 0 ? "PASS onlineresultsshots: a button on each other hunter's row, each tap its own row's" : $"FAIL onlineresultsshots: {fails}");
        }

        public static void Preview(string[] args)
        {
            if (!ToolPaths.UseDesktopExtraction()) return;
            _recolour = args.Contains("recolour=1");
            // noextra=1: ONLINE SETTINGS' NO EXTRA ARENA GAMES on (the Echoes game's JOINs greyed, "extra arenas off", where
            // Echoes is imported; without Echoes they grey anyway: "needs echoes import")
            string previewDir = Path.Combine(Path.GetTempPath(), "online-menu-preview");
            Directory.CreateDirectory(previewDir);
            string onlineSettings = Path.Combine(previewDir, "online_settings.json");
            if (args.Contains("noextra=1")) File.WriteAllText(onlineSettings, "{\"NoExtraArenas\":true}");
            else File.Delete(onlineSettings);
            // hd= / pictures=: the HD models and their head pictures (CharacterPictures), for TROOPER / DARK SAMUS's hub
            // portraits (without them: their black framed square)
            Dictionary<string, string> a = Args(args);
            if (a.TryGetValue("hd", out string? hdRoot)) MultiplayerMenu.CharacterHdRoot = hdRoot;
            if (a.TryGetValue("pictures", out string? picDir)) MultiplayerMenu.CharacterPicturesDir = picDir;
            FrontendSession s = Session(previewDir);
            string version = OnlineMatch.VersionKey(RomKey);
            PlayerCard kanden = Card("Kanden", 4412, Presence.Lobby, friend: true, game: "g1");
            PlayerCard noxus = Card("noxus", 193, Presence.Lobby, rival: true, game: "g2");
            GameCard Game(string id, PlayerCard host, string mode, string arena, int max, int players, bool pub, string? rules, params PlayerCard[] others)
                => new()
                {
                    Id = id, Host = host, Players = players, Members = new[] { host }.Concat(others).ToList(),
                    Info = new GameInfo { Mode = mode, Arena = arena, MaxPlayers = max, Public = pub, Version = version, Rules = rules },
                };
            var games = new List<GameCard>
            {
                Game("g1", kanden, "Battle", "Combat Hall", 4, 2, true, "600 s", Card("SAMUS", 815)),
                Game("g2", noxus, "Capture", "Harvester", 4, 3, false, "600 s", Card("TRACE", 3350), Card("WEAVEL", 6021)),
                Game("g3", Card("RAVEN", 7781), "PrimeHunter", "Sanctorus", 4, 1, true, "300 s"),
                Game("g4", Card("VOID", 9012), "Survival", "Elder Passage", 8, 5, true, "900 s", Card("A", 1), Card("B", 2), Card("C", 3), Card("D", 4)),
                // (release 0.2.0 F2: a friend's game in an Echoes arena; where Echoes isn't imported it's not counted on the hub and
                // FRIENDS ONLINE / the license / FRIENDS grey its JOIN with the reason)
                Game("g5", Card("AURORA", 5530, Presence.Lobby, friend: true, game: "g5"), "Battle", "ECHOES SPIRES", 4, 1, true, "600 s"),
            };
            games[1].Info.Friends = true;
            games[1].Info.Rivals = true;
            games[2].Info.ExtraPickups = games[2].Info.ExtraCharacters = false; // (the browse rows' extra rules icons)
            games[3].Info.ExtraCharacters = false;
            var friends = new List<PlayerCard> { kanden, Card("ZEPHYR", 2207, Presence.Match, friend: true), Card("AURORA", 5530, Presence.Lobby, friend: true, game: "g5") };
            Console.WriteLine($"  ECHOES SPIRES here: {(ExtraArenas.Have("ECHOES SPIRES") ? "imported (JOIN stays live)" : "not imported (JOIN greyed)")}");
            s.Recomp.OnlinePreview(Card("SAMUS", 815), games, friends, 214, 41);
            (int hub, int browse, int detail) = RecompMenus.OnlinePages;
            if (hub < 0)
            {
                Console.WriteLine("FAIL onlinemenu: the online pages aren't installed (no multiplayer menu on this ROM?)");
                return;
            }
            s.Recomp.OpenOnline(s.Menu);
            Run(s, 90);
            Shot(s, "online_hub");
            s.Menu.GoTo(browse);
            Run(s, 90);
            Shot(s, "online_browse");
            s.Navigate(0, -1); // the second row (a rival's, friends + rivals only)
            Run(s, 10);
            s.Press(MenuKeys.A);
            Run(s, 90);
            Shot(s, "online_detail");
            (int who, _) = RecompMenus.OnlineCreatePages;
            s.Menu.GoTo(who);
            Run(s, 90);
            Shot(s, "online_who");

            // FRIENDS AND RIVALS (F_A / F_B / F_C) and FIND A HUNTER (A_A / A_B / from recent)
            var roster = new RosterMsg
            {
                Friends = new List<PlayerCard>
                {
                    kanden, Card("ZEPHYR", 2207, Presence.Match, friend: true), Card("AURORA", 5530, friend: true),
                    Card("MAGMOOR", 42, Presence.Offline, friend: true), Card("VESPER", 3318, Presence.Offline, friend: true),
                    Card("ONYX", 1201, Presence.Offline, friend: true),
                },
                Rivals = new List<PlayerCard> { noxus },
                Requests = new List<RequestInfo>
                {
                    new() { Player = Card("NOXUS", 193, rival: true), Kind = LinkKind.Rival, Incoming = true },
                    new() { Player = Card("LUMINA", 7710), Kind = LinkKind.Friend, Incoming = true },
                    new() { Player = Card("RAVEN", 7781), Kind = LinkKind.Friend, Incoming = false },
                },
            };
            var recent = new List<PlayerCard>
            {
                Card("ZEPHYR", 2207, Presence.Match, friend: true), noxus, Card("BLITZ", 6604), Card("ECHO", 2961, Presence.Offline),
                Card("NOVA", 1050), Card("RAVEN", 7781, Presence.Offline),
            };
            var found = new List<PlayerCard> { kanden, Card("KANDY", 777), Card("KANDOR", 3109, Presence.Offline) };
            s.Recomp.OnlinePreviewFriends(roster, recent, found, "kand", "330177");
            (int friendsPage, int addPage) = RecompMenus.OnlineFriendsPages;
            s.Menu.GoTo(friendsPage);
            Run(s, 90);
            string[] tabs = { "friends", "rivals", "requests", "recent" };
            for (int t = 0; t < tabs.Length; t++)
            {
                s.Recomp.OnCall(s.Menu, 2600 + t, inPause: false);
                Run(s, 20);
                Shot(s, "online_friends_" + tabs[t]);
            }
            // the lists scroll, no pages (owner 2026-10-31): RECENT (6 hunters, 5 rows shown) a row on by the wheel / stick, the
            // D-pad down off its last row, L / R step the tabs
            s.Recomp.SectionScrollBy(s.Menu, 1);
            Run(s, 10);
            Shot(s, "online_friends_recent_scrolled");
            int scrolled = s.Recomp.OnlineFriendsView.FriendsOffset;
            s.Recomp.SectionScrollBy(s.Menu, -5);
            Run(s, 6);
            int back = s.Recomp.OnlineFriendsView.FriendsOffset;
            for (int i = 0; i < 6; i++) { s.Navigate(0, -1); Run(s, 4); }
            int edged = s.Recomp.OnlineFriendsView.FriendsOffset;
            Console.WriteLine($"{(scrolled == 1 && back == 0 && edged == 1 ? "PASS" : "FAIL")} online friends: RECENT scrolls a row (wheel {scrolled}, back {back}, D-pad past the last row {edged})");
            s.Press(MenuKeys.R);
            Run(s, 10);
            int rTab = s.Recomp.OnlineFriendsView.FriendsTab;
            s.Press(MenuKeys.L);
            Run(s, 10);
            int lTab = s.Recomp.OnlineFriendsView.FriendsTab;
            Console.WriteLine($"{(rTab == 0 && lTab == 3 ? "PASS" : "FAIL")} online friends: R from RECENT wraps to FRIENDS ({rTab}), L back to RECENT ({lTab})");
            s.Recomp.OnCall(s.Menu, 2604, inPause: false); // ADD
            Run(s, 90);
            string[] ways = { "search", "code", "recent" };
            for (int t = 0; t < ways.Length; t++)
            {
                s.Recomp.OnCall(s.Menu, 2640 + t, inPause: false);
                Run(s, 20);
                Shot(s, "online_add_" + ways[t]);
            }

            // HUNTER LICENSE (V_A): a friend in an open lobby (JOIN) with a license and head to head, the card's second tab, and a
            // hunter from RECENT who never uploaded one
            kanden.License = RecompMenus.OnlineLicenseJson(SampleLicense());
            s.Recomp.OnlinePreviewHeadToHead(kanden.Code, new RecompMenus.HeadToHead(12, 7, RecompMenus.HeadToHead.Victory));
            s.Menu.GoTo(friendsPage);
            Run(s, 60);
            s.Recomp.OnCall(s.Menu, 2600, inPause: false);
            s.Recomp.OnlineOpenLicense(s.Menu, kanden);
            Run(s, 90);
            Shot(s, "online_license");
            var keySounds = new List<int>();
            s.PlaySound = id => keySounds.Add(id);
            s.Press(MenuKeys.R); // R: the card's next tab, with a click (owner 2026-10-24)
            Run(s, 20);
            Console.WriteLine($"{(keySounds.Count > 0 && s.Recomp.OnlineLicenseTab == 1 ? "PASS" : "FAIL")} online license: R turns the tab and clicks (tab {s.Recomp.OnlineLicenseTab}, sounds {keySounds.Count})");
            keySounds.Clear();
            s.Press(MenuKeys.L);
            Run(s, 20);
            Console.WriteLine($"{(keySounds.Count > 0 && s.Recomp.OnlineLicenseTab == 0 ? "PASS" : "FAIL")} online license: L turns back and clicks (tab {s.Recomp.OnlineLicenseTab}, sounds {keySounds.Count})");
            s.Press(MenuKeys.R);
            Run(s, 20);
            Shot(s, "online_license_tab2");
            // a tap on a tab picks it (owner 2026-10-24), as the main card's; drawn at 1920 x 1080 (tab k at x 319 + 78 k, y 575..620)
            s.Build(1920, 1080);
            int tabFails = 0;
            foreach (int pick in new[] { 3, 0, 2, 2, 2, 4, 1 })
            {
                s.TouchCanvas(OnlineTabX0 + OnlineTabStep * pick + OnlineTabStep / 2, OnlineTabY);
                Run(s, 6);
                bool ok = s.Recomp.OnlineLicenseTab == pick;
                Console.WriteLine($"{(ok ? "PASS" : "FAIL")} online license: a tap on the drawn tab {pick + 1} (tab {s.Recomp.OnlineLicenseTab})");
                if (!ok) tabFails++;
            }
            Shot(s, "online_license_tab_tapped");
            if (tabFails > 0) Console.WriteLine($"FAIL onlinemenu: {tabFails} online license tab taps");
            s.Recomp.OnlineOpenLicense(s.Menu, Card("BLITZ", 6604));
            Run(s, 30);
            Shot(s, "online_license_stranger");
            // TROOPER as the hunter of choice: the online card draws its head picture over Weavel's portrait, as the
            // offline card does (walk 54, 2026-11-21: it kept Weavel's ROM portrait; EmitCard's tris had no Item)
            // (the head pictures as -mpmenu card's CARD_CHOICE: from brawl_extract/Converted when hd= / pictures= weren't given)
            (string? hdWas, string? picsWas) = (MultiplayerMenu.CharacterHdRoot, MultiplayerMenu.CharacterPicturesDir);
            string? tempPics = null;
            if (picsWas == null && PickerTest.FindUp(AppContext.BaseDirectory, Path.Combine("brawl_extract", "Converted")) is string convHd)
            {
                tempPics = Path.Combine(Path.GetTempPath(), $"onlinemenu_card_pictures_{Environment.ProcessId}");
                Directory.CreateDirectory(tempPics);
                PickerTest.FillPictures(convHd, tempPics);
                (MultiplayerMenu.CharacterHdRoot, MultiplayerMenu.CharacterPicturesDir) = (hdWas ?? convHd, tempPics);
            }
            bool choiceBefore = HasChoicePicture(s.Menu);
            PlayerCard trooperCard = Card("SYLUX", 5150);
            HunterLicense trooperLic = SampleLicense();
            trooperLic.FavoriteHunter = (int)Hunter.Weavel;
            trooperLic.CharacterMatches["trooper"] = 42;
            (trooperLic.ChoiceHunter, trooperLic.ChoiceCharacter) = ((int)Hunter.Weavel, "trooper");
            trooperCard.License = RecompMenus.OnlineLicenseJson(trooperLic);
            s.Recomp.OnlineOpenLicense(s.Menu, trooperCard);
            Run(s, 30);
            Shot(s, "online_license_trooper");
            bool choiceAfter = HasChoicePicture(s.Menu);
            Console.WriteLine(choiceBefore
                ? $"INFO online license: TROOPER head picture already cached before (by eye: online_license_trooper.png)"
                : $"{(choiceAfter ? "PASS" : "FAIL")} online license: TROOPER as hunter of choice draws its head picture ({choiceAfter})");
            if (tempPics != null)
            {
                (MultiplayerMenu.CharacterHdRoot, MultiplayerMenu.CharacterPicturesDir) = (hdWas, picsWas);
                try { Directory.Delete(tempPics, recursive: true); } catch (IOException) { }
            }

            // GAMING HUB, LEADERBOARDS and the license's STATS / FAVOURITES (server 0.10.0; sample answers)
            HubPreview(s);

            // MAP LIST (9.3 L1): the hub's button (a map maker build; the preview stands for a 0.13.0 server) and
            // its page with sample maps
            MapListPreview(s);

            // ONLINE SETTINGS, its backup code shown, and the first-visit notice over the hub
            s.Menu.GoTo(RecompMenus.OnlineSettingsPage);
            Run(s, 90);
            Shot(s, "online_settings");
            s.Recomp.OnCall(s.Menu, 2708, inPause: false); // BACKUP CODE: show (row 8 since the VOICE / PUSH TO TALK / CHAT rows)
            Run(s, 20);
            Shot(s, "online_settings_backup");
            s.Recomp.OpenOnline(s.Menu);
            Run(s, 90);
            s.Recomp.OnlineShowNotice();
            Run(s, 40);
            Shot(s, "online_notice");
            s.Popup?.Close();
        }

        // GAMING HUB (each board's #1, everyone's favourites, online lately: 9 hunters, 6 rows shown), LEADERBOARDS (a tie, the
        // asker's place under the top 10, FRIENDS), STATS / FAVOURITES on a license, MY LICENSE, and the hub hidden where the
        // server is older than 0.10.0
        private static void MapListPreview(FrontendSession s)
        {
            (int page, int button, _) = s.Recomp.OnlineMapListPages;
            MapListing Sample(string title, string author, int tag, int downloads, bool rights, bool own, params string[] credits) => new()
            {
                Token = "SHMAP_" + Math.Abs(title.GetHashCode()).ToString("X12"), MapId = Guid.NewGuid().ToString("N"), Version = 1,
                Title = title, Author = author, Creator = "c0ffee12", Credits = credits.ToList(),
                Licence = new() { "Map: CC BY 4.0 (" + author + ")", "Textures: the editor's library" },
                Rights = rights, Modes = new() { "Battle", "Bounty" }, Bytes = 48_211, PackBytes = rights ? 36_700 : 0,
                Pack = rights ? new string('a', 64) : null, Uploader = Card(author.ToUpperInvariant(), tag),
                At = DateTimeOffset.UtcNow.AddDays(-downloads % 9).ToUnixTimeSeconds(), Downloads = downloads, Own = own,
            };
            var list = new MapListMsg
            {
                Total = 3,
                Maps =
                {
                    Sample("Frost Hollow", "Zephyr", 2207, 41, true, false, "Zephyr: layout", "Aurora: lighting"),
                    Sample("Ring of Ash", "Samus", 815, 7, true, true, "Samus: everything"),
                    Sample("Low Gravity Yard", "Aurora", 5530, 0, false, false),
                },
            };
            s.Recomp.OnlinePreviewMapList(list);
            s.Menu.GoTo(RecompMenus.OnlinePages.Hub);
            Run(s, 60);
            bool shown = button >= 0 && s.Menu.ItemState(button) != MenuState.Hidden;
            Console.WriteLine($"{(shown && s.Recomp.OnlineMapListOn ? "PASS" : "FAIL")} map list: the button shows on the hub (shown {shown}, on {s.Recomp.OnlineMapListOn}, map maker {MphRecomp.Arenas.Editor.MapShare.On})");
            Shot(s, "online_hub_maplist");
            (_, _, int hunterHub) = s.Recomp.OnlineHubPages;
            s.Menu.Focus(hunterHub);
            s.Menu.Direction(-1, 0); // D-pad left from HUNTER HUB
            Run(s, 10);
            Console.WriteLine($"{(s.Menu.FocusedItem() == button ? "PASS" : "FAIL")} map list: D-pad left from HUNTER HUB reaches it (focused {s.Menu.FocusedItem()}, want {button})");
            s.Recomp.OnCall(s.Menu, 4000, inPause: false); // MAP LIST
            Run(s, 60);
            bool open = s.Menu.Page?.Index == page && page >= 0;
            Console.WriteLine($"{(open ? "PASS" : "FAIL")} map list: the button opens MAP LIST (page {s.Menu.Page?.Index}, want {page})");
            Shot(s, "online_maplist");
            s.Menu.Direction(0, -1); // D-pad down: the second row, your own map (cyan; UNLIST shows)
            Run(s, 30);
            Shot(s, "online_maplist_own");
            s.Menu.GoTo(RecompMenus.OnlinePages.Hub);
            Run(s, 20);
        }

        private static void HubPreview(FrontendSession s)
        {
            string me = Card("SAMUS", 815).Code;
            (HubMsg hub, Dictionary<string, LeadersMsg> leaders, StatsMsg stats) = HubSample.Build(me, "SAMUS", 815, n => Card(n, 0).Code);
            s.Recomp.OnlinePreviewHub(hub, leaders, stats);
            (int ghub, int leadersPage, int button) = s.Recomp.OnlineHubPages;
            s.Recomp.PreviewNoHub = false;
            s.Recomp.OpenOnline(s.Menu);
            Run(s, 60);
            bool shown = s.Menu.ItemState(button) != MenuState.Hidden;
            Shot(s, "online_hub_gaming");
            s.Recomp.OnCall(s.Menu, 2400, inPause: false); // GAMING HUB
            Run(s, 60);
            Console.WriteLine($"{(shown && s.Menu.Page?.Index == ghub ? "PASS" : "FAIL")} gaming hub: the button shows on a 0.10.0 server and opens GAMING HUB (shown {shown}, page {s.Menu.Page?.Index})");
            Shot(s, "online_ghub");
            // online lately scrolls as the friends lists do: the wheel a row on, to the end, back
            s.Recomp.SectionScrollBy(s.Menu, 1);
            Run(s, 10);
            int scrolled = s.Recomp.OnlineHubView.Offset;
            Shot(s, "online_ghub_scrolled");
            s.Recomp.SectionScrollBy(s.Menu, 10);
            Run(s, 6);
            int end = s.Recomp.OnlineHubView.Offset;
            s.Recomp.SectionScrollBy(s.Menu, -10);
            Run(s, 6);
            int back = s.Recomp.OnlineHubView.Offset;
            Console.WriteLine($"{(scrolled == 1 && end == 3 && back == 0 ? "PASS" : "FAIL")} gaming hub: online lately scrolls (a row {scrolled}, the end {end}, back {back})");

            // a board opens LEADERBOARDS on it; R / L step the boards and wrap; the scope tabs
            s.Recomp.OnCall(s.Menu, 2410, inPause: false); // OVERALL POINTS
            Run(s, 60);
            bool onPoints = s.Menu.Page?.Index == leadersPage && s.Recomp.OnlineHubView.Category == HubCategory.Points;
            Console.WriteLine($"{(onPoints ? "PASS" : "FAIL")} leaderboards: a board on the hub opens it (page {s.Menu.Page?.Index}, {s.Recomp.OnlineHubView.Category})");
            Shot(s, "online_leaders_points");
            s.Press(MenuKeys.R);
            Run(s, 20);
            string next = s.Recomp.OnlineHubView.Category;
            Shot(s, "online_leaders_games");
            s.Press(MenuKeys.R);
            Run(s, 20);
            string third = s.Recomp.OnlineHubView.Category;
            Shot(s, "online_leaders_winrate");
            for (int i = 0; i < 3; i++)
            {
                s.Press(MenuKeys.L);
                Run(s, 10);
            }
            string wrapped = s.Recomp.OnlineHubView.Category;
            Console.WriteLine($"{(next == HubCategory.Games && third == HubCategory.WinRate && wrapped == "all" ? "PASS" : "FAIL")} leaderboards: R / L step the boards and wrap ({next}, {third}, L x3 {wrapped})");
            s.Press(MenuKeys.R);
            Run(s, 10);
            s.Recomp.OnCall(s.Menu, 2447, inPause: false); // FRIENDS
            Run(s, 20);
            Console.WriteLine($"{(s.Recomp.OnlineHubView.Scope == LeadersReq.Friends ? "PASS" : "FAIL")} leaderboards: the FRIENDS tab ({s.Recomp.OnlineHubView.Category}/{s.Recomp.OnlineHubView.Scope})");
            Shot(s, "online_leaders_friends");
            s.Recomp.OnCall(s.Menu, 2446, inPause: false); // ALL
            Run(s, 10);
            // the hub's "see all" opens ALL BOARDS (the eight cards); a card opens its board
            s.Recomp.OnCall(s.Menu, 2418, inPause: false);
            Run(s, 60);
            string allCat = s.Recomp.OnlineHubView.Category;
            Shot(s, "online_leaders_all");
            s.Recomp.OnCall(s.Menu, 2482, inPause: false); // the WIN RATE card
            Run(s, 20);
            string cardCat = s.Recomp.OnlineHubView.Category;
            Console.WriteLine($"{(allCat == "all" && cardCat == HubCategory.WinRate ? "PASS" : "FAIL")} leaderboards: see all shows every board, a card opens it ({allCat}, {cardCat})");
            s.Recomp.OnCall(s.Menu, 2418, inPause: false);
            Run(s, 10);
            s.Recomp.OnCall(s.Menu, 2480, inPause: false); // back on OVERALL POINTS
            Run(s, 20);

            // a row opens that hunter's license on STATS; R to FAVOURITES, R again wraps to the card's first tab
            s.Recomp.OnCall(s.Menu, 2450, inPause: false);
            Run(s, 60);
            int view = s.Recomp.OnlineHubView.View;
            Console.WriteLine($"{(s.Menu.Page?.Index == RecompMenus.OnlineLicensePage && view == 1 ? "PASS" : "FAIL")} license: a leaderboard row opens it on STATS (page {s.Menu.Page?.Index}, view {view})");
            Shot(s, "online_license_stats");
            s.Press(MenuKeys.R);
            Run(s, 20);
            int favs = s.Recomp.OnlineHubView.View;
            Shot(s, "online_license_favourites");
            // a picked character on top (seat icon, no license portrait)
            Dictionary<string, int> vanillaPicks = stats.Hunters;
            stats.Hunters = new() { ["dark_samus"] = 52, ["trooper"] = 30, ["samus"] = 12 };
            Run(s, 10);
            Shot(s, "online_license_favourites_picks");
            // their most played skins (the licence's SkinChoice): Dark Samus in Corruption, an Ice trooper, Sylux in
            // Prime 4, Samus in the Dark Suit
            {
                HunterLicense skinLic = s.Recomp.OnlineLicenseShown ?? SampleLicense();
                s.Recomp.PreviewLicenseShown(skinLic);
                skinLic.SkinChoice["darksamus"] = "MP3DarkSamus";
                skinLic.SkinChoice["trooper"] = "MP1IceTrooper";
                skinLic.SkinChoice["sylux"] = "MP4Sylux";
                skinLic.SkinChoice["samus"] = "MP2DarkSuit";
                stats.Hunters = new() { ["sylux"] = 52, ["samus"] = 30, ["trooper"] = 12 };
                Run(s, 10);
                Shot(s, "online_license_favourites_skins");
                stats.Hunters = new() { ["dark_samus"] = 52, ["trooper"] = 30, ["sylux"] = 12 };
                Run(s, 10);
                Shot(s, "online_license_favourites_skins2");
                skinLic.SkinChoice.Clear();
            }
            stats.Hunters = vanillaPicks;
            Run(s, 2);
            s.Press(MenuKeys.R);
            Run(s, 20);
            int wrap = s.Recomp.OnlineHubView.View, tab = s.Recomp.OnlineLicenseTab;
            Console.WriteLine($"{(favs == 2 && wrap == 0 && tab == 0 ? "PASS" : "FAIL")} license: R to FAVOURITES ({favs}), R wraps to the card's first tab (view {wrap}, tab {tab})");
            s.Recomp.OnCall(s.Menu, 2472, inPause: false); // a tap on FAVOURITES
            Run(s, 10);
            Console.WriteLine($"{(s.Recomp.OnlineHubView.View == 2 ? "PASS" : "FAIL")} license: the FAVOURITES tab ({s.Recomp.OnlineHubView.View})");

            // GAMING HUB's MY LICENSE: your own card on CARD, STATS beside it; no online matches yet: it says so; back: on MY LICENSE
            s.Recomp.OnCall(s.Menu, 2400, inPause: false);
            Run(s, 30);
            s.Recomp.OnCall(s.Menu, 2419, inPause: false); // MY LICENSE
            Run(s, 60);
            bool mineOpen = s.Menu.Page?.Index == RecompMenus.OnlineLicensePage && s.Recomp.OnlineLicenseCard?.Code == me;
            int mineView = s.Recomp.OnlineHubView.View;
            Shot(s, "online_license_mine");
            s.Recomp.OnCall(s.Menu, 2471, inPause: false); // a tap on STATS
            Run(s, 20);
            int mineStats = s.Recomp.OnlineHubView.View;
            Shot(s, "online_license_mine_stats");
            long games = stats.Totals[HubCategory.Games];
            stats.Totals[HubCategory.Games] = 0;
            Run(s, 10);
            Shot(s, "online_license_mine_nomatches");
            stats.Totals[HubCategory.Games] = games;
            // your own card has the screen's width: the tabs' taps moved with them (STATS' new spot; CARD's, which was
            // STATS' in the narrow layout), the card's sits on the card (left of the name and ranking column); FAVOURITES
            // four across
            static float TapX(float px) => (px - 72) / 4.933f - 52;
            static float TapY(float py) => -24.6f - (py - 197) / 4.933f + 192;
            s.Recomp.OnCall(s.Menu, 2470, inPause: false); // CARD
            Run(s, 20);
            bool tookStats = s.Menu.Touch(TapX(960), TapY(244));
            Run(s, 20);
            int tapStats = s.Recomp.OnlineHubView.View;
            bool tookCard = s.Menu.Touch(TapX(615), TapY(244));
            Run(s, 20);
            int tapCard = s.Recomp.OnlineHubView.View, tabBefore = s.Recomp.OnlineLicenseTab;
            bool tookWide = s.Menu.Touch(TapX(1100), TapY(560));
            Run(s, 20);
            int tabAfter = s.Recomp.OnlineLicenseTab;
            Console.WriteLine($"{(tookStats && tapStats == 1 && tookCard && tapCard == 0 && tookWide && tabAfter != tabBefore ? "PASS" : "FAIL")} gaming hub: MY LICENSE's tabs and card take taps where they're drawn, centred (STATS {tookStats}/{tapStats}, CARD {tookCard}/{tapCard}, card's right {tookWide} tab {tabBefore}->{tabAfter})");
            s.Recomp.OnCall(s.Menu, 2472, inPause: false); // FAVOURITES
            Run(s, 20);
            Shot(s, "online_license_mine_favourites");
            s.Recomp.OnCall(s.Menu, 2592, inPause: false); // back
            Run(s, 30);
            bool backOn = s.Menu.Page?.Index == ghub && s.Menu.FocusedItem() == s.Recomp.OnlineHubMine;
            Console.WriteLine($"{(mineOpen && mineView == 0 && mineStats == 1 && backOn ? "PASS" : "FAIL")} gaming hub: MY LICENSE opens your card on CARD, STATS beside it, back on it (open {mineOpen}, view {mineView}, STATS {mineStats}, back {backOn})");

            // an older server: no GAMING HUB button, no STATS / FAVOURITES on the license
            s.Recomp.PreviewNoHub = true;
            s.Recomp.OpenOnline(s.Menu);
            Run(s, 60);
            bool hidden = s.Menu.ItemState(button) == MenuState.Hidden;
            Shot(s, "online_hub_nohub");
            s.Recomp.OnCall(s.Menu, 2400, inPause: false);
            Run(s, 20);
            bool stayed = s.Menu.Page?.Index != ghub;
            s.Recomp.OnlineOpenLicense(s.Menu, Card("KANDEN", 4412));
            Run(s, 40);
            int oldView = s.Recomp.OnlineHubView.View;
            Shot(s, "online_license_nohub");
            Console.WriteLine($"{(hidden && stayed && oldView == 0 ? "PASS" : "FAIL")} gaming hub: hidden on an older server (button hidden {hidden}, didn't open {stayed}, license view {oldView})");
            s.Recomp.PreviewNoHub = false;
        }

        // a license with something on every tab (an elite hunter who plays Kanden)
        private static HunterLicense SampleLicense() => new()
        {
            RankPoints = 512, RankLevel = 3, WifiWins = 61, OnlineMatches = 140, WirelessWins = 12, LocalMatches = 30, BipedKills = 905,
            AltFormKills = 121, HeadshotKills = 214, WifiBestWinStreak = 7, WifiBestKillStreak = 11, WifiSeconds = 151200,
            WirelessSeconds = 20500, TotalSeconds = 360000, FavoriteHunter = (int)Hunter.Kanden, FavoriteWeapon = 3, FavoriteMode = 0,
            LuckyArena = 104,
        };

        // a license card's hunter-of-choice head picture was drawn (MultiplayerMenu.AddChoicePicture's texture)
        private static bool HasChoicePicture(MenuEngine menu)
        {
            for (int i = 0; i < menu.Widgets.Textures.Count; i++)
            {
                if (menu.Widgets.Textures[i].Key.StartsWith("license choice ", StringComparison.Ordinal)) return true;
            }
            return false;
        }

        // leave=1 (support 2026-11-23: one back press left a custom lobby): B in the lobby, and its LEAVE button, each ask
        // first; NO (B again, the accidental double press) keeps the lobby and the game. Null = as expected.
        private static string? LeaveAsks(FrontendSession s, int lobby, string who, Func<bool> stillIn)
        {
            foreach (bool byB in new[] { true, false })
            {
                string how = byB ? "B" : "LEAVE";
                if (byB) s.Press(MenuKeys.B);
                else s.Recomp.OnCall(s.Menu, 2592, inPause: false); // the lobby's LEAVE (OnLeaveCall)
                Run(s, 20);
                if (s.Menu.Page?.Index != lobby) return $"leave ({who}): {how} left the lobby at once (page {s.Menu.Page?.Index})";
                if (s.Popup?.IsOpen != true) return $"leave ({who}): {how} asked nothing";
                if (byB) Shot(s, $"online_live_leave_ask_{who}");
                s.Press(MenuKeys.B); // NO
                Run(s, 40);
                if (s.Popup.IsOpen) return $"leave ({who}): B didn't answer NO";
                if (s.Menu.Page?.Index != lobby || !stillIn()) return $"leave ({who}): NO after {how} still left (page {s.Menu.Page?.Index})";
                Console.WriteLine($"  leave ({who}): {how} asks; NO keeps the lobby and the game");
            }
            return null;
        }

        // yes in an Ask box (A focuses YES, A again presses it)
        private static void Yes(FrontendSession s)
        {
            s.Press(MenuKeys.A);
            Run(s, 3);
            s.Press(MenuKeys.A);
            Run(s, 40);
        }

        // live: the menus CREATE a game (hub CREATE -> mode -> rules -> SELECT HUNTER -> WHO CAN JOIN -> CREATE), a PC joiner
        // joins it, the host's lobby shows them, START; PASS = the menus ask to play it as the host (net=online, seat 0)
        public static void CreateTest(string[] args)
        {
            if (!ToolPaths.UseDesktopExtraction()) return;
            Dictionary<string, string> a = Args(args);
            s_cardDrop = a.GetValueOrDefault("carddrop") == "1";
            var uri = ToolServer.Of(a);
            int seats = int.Parse(a.GetValueOrDefault("seats", "3")), bots = int.Parse(a.GetValueOrDefault("bots", "1"));
            int whoRow = int.Parse(a.GetValueOrDefault("who", "0"));
            bool teamPlay = a.GetValueOrDefault("teams", "0") == "1"; // (T8: TEAM PLAY on, the rules page's last row)
            if (a.ContainsKey("server")) RecompMenus.OnlineServerOverride = uri.ToString(); // (the menus too, not just the PC joiner)
            Console.WriteLine($"onlinecreatetest: {uri}, {seats} seats, {bots} bots, who {whoRow}");
            string? fail = null;
            var requests = new List<FrontendRequest>();
            string dir = Path.Combine(Path.GetTempPath(), "online-create-test-" + Guid.NewGuid().ToString("N")[..6]);
            FrontendSession s = Session(dir);
            s.Request = r => requests.Add(r);
            OnlineMatch? joiner = null;
            OnlineIdentity joinerId = OnlineIdentity.Create();
            try
            {
                (int hub, _, _) = RecompMenus.OnlinePages;
                (int whoPage, int lobby) = RecompMenus.OnlineCreatePages;
                s.Recomp.OpenOnline(s.Menu);
                if (!RunUntil(s, () => s.Recomp.OnlineConnected, 20))
                {
                    fail = "the menus didn't connect";
                    return;
                }
                Run(s, 30);
                s.Recomp.OnCall(s.Menu, 2502, inPause: false); // CREATE
                if (!RunUntil(s, () => s.Menu.Page?.Index == MultiplayerMenu.ModePage && s.Menu.PendingPage == -1, 5))
                {
                    fail = $"CREATE didn't open the mode page (page {s.Menu.Page?.Index})";
                    return;
                }
                Run(s, 30);
                s.TouchDs(44, 68); // battle (MultiplayerMenuTool's taps) -> its rules
                Run(s, 40);
                if (teamPlay)
                {
                    s.TouchDs(223, 126);
                    Run(s, 20);
                }
                s.TouchDs(212, 173); // -> SELECT HUNTER
                if (!RunUntil(s, () => s.Menu.Page?.Index == MultiplayerMenu.HunterPage && s.Menu.PendingPage == -1, 5))
                {
                    fail = $"the rules page didn't go on to SELECT HUNTER (page {s.Menu.Page?.Index})";
                    return;
                }
                Run(s, 30);
                s.Multiplayer.OnCall(s.Menu, new MenuAction(), 132, -1); // Samus
                if (!RunUntil(s, () => s.Menu.Page?.Index == whoPage && s.Menu.PendingPage == -1, 5))
                {
                    fail = $"SELECT HUNTER didn't go on to WHO CAN JOIN (page {s.Menu.Page?.Index})";
                    return;
                }
                s.Recomp.OnCall(s.Menu, 2560 + whoRow, inPause: false);
                for (int i = 0; i < 6; i++) s.Recomp.OnCall(s.Menu, 2565, inPause: false); // PLAYERS (the people's seats) down to 2
                for (int i = 2; i < seats; i++) s.Recomp.OnCall(s.Menu, 2566, inPause: false);
                for (int i = 0; i < bots; i++) s.Recomp.OnCall(s.Menu, 2569, inPause: false);
                Run(s, 60);
                Shot(s, "online_live_who");
                s.Recomp.OnCall(s.Menu, 2570, inPause: false); // CREATE
                if (!RunUntil(s, () => s.Menu.Page?.Index == lobby && s.Recomp.OnlineRunner != null && s.Menu.PendingPage == -1, 20))
                {
                    fail = $"CREATE didn't open the lobby (page {s.Menu.Page?.Index})";
                    return;
                }
                // (a served game: the menus own its lobby, the server's match host runs it)
                OnlineMatch host = s.Recomp.OnlineRunner!;
                bool served = host.Served;
                GameInfo info = host.Game.Info;
                Console.WriteLine($"  {(served ? "owning served game" : "hosting")} {host.Game.Id}: {info.Mode} in {info.Arena}, max {info.MaxPlayers}, public {info.Public}, friends {info.Friends}, rivals {info.Rivals}");
                if (a.GetValueOrDefault("served") == "1" && !(served && host.Net.IsOwner && !host.Net.IsHost))
                {
                    fail = "served=1: the server didn't run the game (or the menus don't own its lobby)";
                    return;
                }
                Run(s, 60);
                Shot(s, "online_live_lobby_host");
                if (a.GetValueOrDefault("leave") == "1")
                {
                    fail = LeaveAsks(s, lobby, "host_alone", () => s.Recomp.OnlineRunner == host);
                    if (fail != null) return;
                }
                // a PC joiner (its own key) joins it by id
                OnlineClient jc = Wait(OnlineClient.ConnectAsync(uri, joinerId, "PCJOIN", "onlinecreatetest"));
                joiner = Wait(OnlineMatch.JoinAsync(jc, uri, RomKey, host.Game.Id));
                // look=trooper / darksamus: the PC joiner plays that character (the lobby seat shows its icon, or without
                // hd=/pictures= the look-alike icon, not Weavel's / Samus's)
                string? look = a.GetValueOrDefault("look");
                bool trooper = look == "trooper", dark = look == "darksamus";
                // hd= / pictures=: where SELECT HUNTER's skin pictures come from (CharacterPictures; none on the PC by default)
                if (a.TryGetValue("hd", out string? hdRoot)) MultiplayerMenu.CharacterHdRoot = hdRoot;
                if (a.TryGetValue("pictures", out string? picDir)) MultiplayerMenu.CharacterPicturesDir = picDir;
                if (!joiner.Net.Join(trooper ? Hunter.Weavel : dark ? Hunter.Samus : Hunter.Kanden, "PCJOIN", 3, timeoutMs: 15000,
                    character: trooper ? "trooper" : dark ? "darksamus" : null,
                    skin: trooper ? a.GetValueOrDefault("skin", "MP1PowerTrooper") : dark ? "MP2DarkSamus" : null))
                {
                    fail = "the PC joiner got no seat: " + joiner.Net.Status;
                    return;
                }
                if (!RunUntil(s, () => host.Net.Joined >= 1, 10))
                {
                    fail = "the host's lobby never saw the joiner";
                    return;
                }
                Run(s, 90);
                Shot(s, "online_live_lobby_joined");
                if (a.GetValueOrDefault("leave") == "1")
                {
                    fail = LeaveAsks(s, lobby, "host_joined", () => s.Recomp.OnlineRunner == host && host.Net.Joined >= 1);
                    if (fail != null) return;
                }
                if (a.GetValueOrDefault("lobbyedit") == "1")
                {
                    fail = LobbyEdit(s, host, joiner, teamPlay);
                    if (fail != null) return;
                }
                if (a.GetValueOrDefault("botfill") == "1")
                {
                    fail = BotFill(s, host, joiner, lobby);
                    if (fail != null) return;
                }
                if (a.GetValueOrDefault("rulesedit") == "1")
                {
                    fail = LobbyRulesEdit(s, host, joiner, lobby, uri, joiner.Client);
                    if (fail != null) return;
                }
                if (a.GetValueOrDefault("talk") == "1")
                {
                    fail = LobbyTalk(s);
                    if (fail != null) return;
                }
                s.Recomp.OnCall(s.Menu, 2591, inPause: false); // START
                if (!RunUntil(s, () => requests.Any(r => r.Kind == FrontendRequestKind.StartMatch), 10))
                {
                    fail = "START didn't start the match";
                    return;
                }
                FrontendRequest start = requests.First(r => r.Kind == FrontendRequestKind.StartMatch);
                Dictionary<string, string> launch = MatchSetupText.LaunchArgs(start.Arg!);
                Console.WriteLine($"  StartMatch: {start.Arg}");
                bool joinerStarted = joiner.Net.WaitForStart(5000);
                MatchSettings? hs = OnlineMatch.Current?.Net.Settings;
                Console.WriteLine("  seats " + string.Join(", ", hs?.Players.Select((p, i) => $"{i}:{p.Hunter}{(p.Bot ? " bot" : p.Remote ? " " + p.Nickname : " local")}") ?? Array.Empty<string>()));
                int expect = Math.Min(8, 2 + bots); // (P8: up to 8 seats)
                if (launch.GetValueOrDefault("net") != "online") fail = "the launch isn't an online match";
                else if (served && (OnlineMatch.Current != host || host.Net.IsHost || hs == null || hs.LocalSeat < 0)) fail = "OnlineMatch.Current isn't the owned served match";
                else if (!served && (OnlineMatch.Current != host || !host.Net.IsHost || hs == null || hs.LocalSeat != 0)) fail = "OnlineMatch.Current isn't the hosted match as seat 0";
                else if (hs.Players.Count != expect) fail = $"{hs.Players.Count} seats, expected {expect} (2 people + {bots} bots)";
                else if (!joinerStarted) fail = "the joiner never got START";
                else if (FrontendSession.ReturnPage() != hub) fail = $"after the match the menus wouldn't come back to the hub (ReturnPage {FrontendSession.ReturnPage()})";
                // (served: the server's match runs to its time limit before its lobby comes back: -onlinetest served=hub matches=2 checks that)
                if (fail == null && !served) fail = HostRematch(dir, lobby, host, joiner, hs!, requests);
            }
            finally
            {
                joiner?.Dispose();
                OnlineMatch.Current?.Dispose();
                s.Recomp.OnlineRunner?.Dispose();
                Thread.Sleep(500);
                DeleteTestProfiles(uri, dir, (joinerId, "PCJOIN"));
                Console.WriteLine(fail == null ? "PASS onlinecreatetest: CREATE -> setup -> WHO CAN JOIN -> lobby -> a joiner -> START -> the host plays it (net=online) -> RESULTS -> PLAY AGAIN -> the same lobby -> rematch"
                    : "FAIL onlinecreatetest: " + fail);
            }
        }

        // lobbyedit=1: the host's bot controls (the card's seat k = the first bot's: the people first, no open seats) and the
        // joiner's team ask; null = all good
        // talk=1 (owner 2026-10-11: the lobby's TAP TO TALK "doesnt appear to be real"): voice on in push to talk, then the
        // TALK bar tapped where it's drawn on a 1920x1080 canvas (TouchCanvas: the device's layout-region path) turns push to
        // talk on, a second tap off
        private static string? LobbyTalk(FrontendSession s)
        {
            VoiceSettings.Current.SetMode(VoiceMode.PushToTalk);
            VoiceChat.Start();
            if (!RunUntil(s, () => VoiceChat.Current != null, 5)) return "no voice chat followed the lobby";
            Run(s, 30);
            Shot(s, "online_live_lobby_talk");
            s.Build(1920, 1080);
            float x = 1640, y = 957; // the TALK bar's centre (mockup px 1450..1830, 922..992 = canvas px at 1920x1080)
            s.TouchCanvas(x, y);
            Run(s, 10);
            bool on = VoiceChat.Current?.PushToTalkHeld == true;
            Console.WriteLine($"  talk: tap at ({x}, {y}) -> push to talk {(on ? "on" : "off")}");
            if (!on) return "a tap on the lobby's TALK didn't turn push to talk on";
            Shot(s, "online_live_lobby_talking");
            s.Build(1920, 1080);
            s.TouchCanvas(x, y);
            Run(s, 10);
            if (VoiceChat.Current?.PushToTalkHeld == true) return "a second tap on TALK didn't stop push to talk";
            Console.WriteLine("  talk ok: TALK tap on / tap off");
            return null;
        }

        // rulesedit=1: the host changes the made game's mode from its own seat card; null = all good
        private static string? LobbyRulesEdit(FrontendSession s, OnlineMatch host, OnlineMatch joiner, int lobby, Uri uri, OnlineClient jc)
        {
            GameMode before = host.Net.Settings!.Mode;
            if (RulesOnlyEdit(s, host, lobby) is string failed) return failed;
            Shot(s, "online_live_lobby_editbuttons");
            return LobbyWhoEdit(s, host, joiner, lobby, jc, before);
        }

        // EDIT RULES -> the MODE tab -> BOUNTY -> its rules -> SELECT HUNTER -> a pick -> the lobby; the lobby's match and the
        // server's card both say Bounty (the card from this edit's own update, before anything else sends it); null = all good
        // carddrop=1 (-onlinecreatetest, -onlinemenutest): the rules-only edit's card update is lost on the way, as on 12-09;
        // OnlineMenus.KeepCardInStep has to send it again by itself
        private static bool s_cardDrop;

        private static string? RulesOnlyEdit(FrontendSession s, OnlineMatch host, int lobby)
        {
            if (s_cardDrop) MphRecomp.Frontend.RecompMenus.DropCardUpdates = 1;
            s.Recomp.OnCall(s.Menu, 2588, inPause: false); // the GAME panel's EDIT RULES (the host's own card, 2580, does the same)
            if (!RunUntil(s, () => s.Menu.Page?.Index == MultiplayerMenu.HunterPage && s.Menu.PendingPage == -1, 5))
                return $"rulesedit: EDIT RULES didn't open SELECT HUNTER (page {s.Menu.Page?.Index})";
            Run(s, 30);
            s.Multiplayer.OnCall(s.Menu, new MenuAction { TargetPage = 0xFF }, 0, -1); // the MODE tab
            if (!RunUntil(s, () => s.Menu.Page?.Index == MultiplayerMenu.ModePage && s.Menu.PendingPage == -1, 5))
                return $"rulesedit: SELECT HUNTER's MODE tab didn't open the mode page (page {s.Menu.Page?.Index})";
            Run(s, 30);
            Shot(s, "online_live_host_modetab");
            // (owner 2026-10-16: the focused mode's description in its own box under the panel, not over the settings)
            s.Navigate(0, -1); // (from the MODE tab into the modes)
            Run(s, 20);
            s.Navigate(1, 0);
            Run(s, 30);
            Shot(s, "online_live_host_modedesc");
            s.TouchDs(167, 54); // bounty -> its rules
            Run(s, 40);
            if (s.Menu.Page?.Index is not (> MultiplayerMenu.ModePage and < MultiplayerMenu.HunterPage))
                return $"rulesedit: BOUNTY didn't open its rules (page {s.Menu.Page?.Index})";
            Shot(s, "online_live_host_rules");
            s.TouchDs(212, 173); // -> SELECT HUNTER
            if (!RunUntil(s, () => s.Menu.Page?.Index == MultiplayerMenu.HunterPage && s.Menu.PendingPage == -1, 5))
                return $"rulesedit: the rules page didn't go on to SELECT HUNTER (page {s.Menu.Page?.Index})";
            Run(s, 30);
            // (owner 2026-11-22: EDIT RULES = mode, arena, rules, hunter; the pick goes straight back to the lobby, no WHO CAN JOIN)
            s.Multiplayer.OnCall(s.Menu, new MenuAction(), 132, -1); // Samus -> the lobby
            if (!RunUntil(s, () => s.Menu.Page?.Index == lobby && s.Menu.PendingPage == -1, 5))
                return $"rulesedit: the pick didn't come back to the lobby (page {s.Menu.Page?.Index})";
            if (s.Recomp.OnlineRunner != host) return "rulesedit: the hosted game was closed on the way";
            Run(s, 30);
            // the rules-only edit has its own card update (SendGameEdit): the card says Bounty before EDIT LOBBY's UPDATE sends it
            // again (2026-12-10, live RVNZ56: a served lobby's owner changed the arena, the match host took it, the card kept the
            // old one and a joiner without Echoes couldn't join)
            if (!RunUntil(s, () => host.Net.Settings?.Mode == GameMode.Bounty, 5)) return $"rulesedit: the lobby's match is {host.Net.Settings?.Mode}, not Bounty";
            if (!RunUntil(s, () => host.Game.Info.Mode == nameof(GameMode.Bounty), s_cardDrop ? 20 : 5))
                return $"rulesedit: after the rules-only edit the server's card still says {host.Game.Info.Mode} in {host.Game.Info.Arena} (the lobby: {host.Net.Settings?.Mode} in {host.Net.Settings?.Arena})";
            if (s_cardDrop && MphRecomp.Frontend.RecompMenus.DropCardUpdates != 0) return "rulesedit: carddrop=1 but the edit sent no card update to drop";
            Console.WriteLine($"  rulesedit: the rules-only edit reached the server's card ({host.Game.Info.Mode} in {host.Game.Info.Arena})"
                + (s_cardDrop ? ", after its first update was dropped" : ""));
            return null;
        }

        // EDIT LOBBY: back drops a change, UPDATE sends it; the joiner and the card agree on Bounty and the people
        private static string? LobbyWhoEdit(FrontendSession s, OnlineMatch host, OnlineMatch joiner, int lobby, OnlineClient jc, GameMode before)
        {
            // EDIT LOBBY: WHO CAN JOIN on its own; back drops a change, UPDATE sends it
            (int whoPage, _) = RecompMenus.OnlineCreatePages;
            int people = host.Net.People > 0 ? host.Net.People : host.Game.Info.MaxPlayers;
            s.Recomp.OnCall(s.Menu, 2589, inPause: false); // EDIT LOBBY
            if (!RunUntil(s, () => s.Menu.Page?.Index == whoPage && s.Menu.PendingPage == -1, 5))
                return $"rulesedit: EDIT LOBBY didn't open WHO CAN JOIN (page {s.Menu.Page?.Index})";
            if (people < 8) s.Recomp.OnCall(s.Menu, 2566, inPause: false); // PLAYERS + 1, then back: dropped
            Run(s, 10);
            s.Recomp.OnCall(s.Menu, 2571, inPause: false); // WHO CAN JOIN's back arrow
            if (!RunUntil(s, () => s.Menu.Page?.Index == lobby && s.Menu.PendingPage == -1, 5))
                return $"rulesedit: EDIT LOBBY's back didn't return to the lobby (page {s.Menu.Page?.Index})";
            if (s.Recomp.OnlineRunner != host) return "rulesedit: EDIT LOBBY's back closed the hosted game";
            Run(s, 30);
            int peopleNow = host.Net.People > 0 ? host.Net.People : host.Game.Info.MaxPlayers;
            if (peopleNow != people) return $"rulesedit: EDIT LOBBY's back still changed PLAYERS ({people} -> {peopleNow})";
            Console.WriteLine($"  rulesedit: EDIT LOBBY -> PLAYERS + 1 -> back: dropped ({peopleNow} people)");
            s.Recomp.OnCall(s.Menu, 2589, inPause: false); // EDIT LOBBY again
            if (!RunUntil(s, () => s.Menu.Page?.Index == whoPage && s.Menu.PendingPage == -1, 5))
                return $"rulesedit: EDIT LOBBY didn't open WHO CAN JOIN again (page {s.Menu.Page?.Index})";
            bool more = people < 8 && (!host.Served || host.Client.ServerAtLeast(OnlineMatch.SeatsSinceServer));
            if (more) s.Recomp.OnCall(s.Menu, 2566, inPause: false); // PLAYERS + 1: a person's seat more (the bots stay)
            Run(s, 30);
            Shot(s, "online_live_host_whoedit");
            s.Recomp.OnCall(s.Menu, 2570, inPause: false); // UPDATE -> the lobby
            if (!RunUntil(s, () => s.Menu.Page?.Index == lobby && s.Menu.PendingPage == -1, 5))
                return $"rulesedit: UPDATE didn't come back to the lobby (page {s.Menu.Page?.Index})";
            if (s.Recomp.OnlineRunner != host) return "rulesedit: the hosted game was closed on the way";
            // (a served game: the server's match host takes it and its LOBBY comes back)
            if (!RunUntil(s, () => host.Net.Settings?.Mode == GameMode.Bounty, 5)) return $"rulesedit: the hosted match is {host.Net.Settings?.Mode}, not Bounty";
            if (!RunUntil(s, () => joiner.Net.Settings?.Mode == GameMode.Bounty, 5)) return $"rulesedit: the joiner still sees {joiner.Net.Settings?.Mode}";
            if (!RunUntil(s, () => host.Game.Info.Mode == nameof(GameMode.Bounty), 5)) return $"rulesedit: the server's card still says {host.Game.Info.Mode}";
            GamesMsg list = Wait(jc.RequestAsync<GamesMsg>(new ListGamesReq()));
            string? listed = list.Games.FirstOrDefault(g => g.Id == host.Game.Id)?.Info.Mode;
            Console.WriteLine($"  rulesedit: {before} -> {host.Net.Settings.Mode} (joiner sees it; the server's list says {listed ?? "not listed"})");
            if (more)
            {
                int want = people + 1;
                if (!RunUntil(s, () => host.Game.Info.MaxPlayers == want, 5)) return $"rulesedit: the server's card says {host.Game.Info.MaxPlayers} people, not {want}";
                if (!RunUntil(s, () => host.Net.People == want, 5)) return $"rulesedit: the lobby has {host.Net.People} people's seats, not {want}";
                if (!RunUntil(s, () => joiner.Net.People == want, 5)) return $"rulesedit: the joiner sees {joiner.Net.People} people's seats, not {want}";
                Console.WriteLine($"  rulesedit: PLAYERS {people} -> {want} people (the card, the lobby and the joiner agree)");
            }
            else Console.WriteLine($"  rulesedit: PLAYERS not raised ({people} people, server {host.Client.ServerVersion})");
            Run(s, 60);
            Shot(s, "online_live_lobby_rulesedit");
            return null;
        }

        // the card a bot sits on: the people, their open seats (PLAYERS), then the bots (OnlineMenus.SeatsNow)
        private static int BotCard(OnlineMatch host, int ordinal)
        {
            MatchSettings st = host.Net.Settings!;
            int people = Enumerable.Range(0, st.Players.Count).Count(i => !(st.Players[i].Bot || i < host.Net.Lobby.Count && host.Net.Lobby[i].Bot));
            return Math.Max(people, host.Net.People > 0 ? host.Net.People : host.Game.Info.MaxPlayers) + ordinal;
        }

        // botfill=1 (owner 2026-11-22, Wave 1a: the most bots is 8 minus PLAYERS, ADD BOT never changes PLAYERS; one ADD BOT
        // over the corner that says why when no bot fits; ADD BOT again after REMOVE; arrows step every hunter in order,
        // duplicates allowed; the card's tap opens SELECT HUNTER for the bot)
        private static string? BotFill(FrontendSession s, OnlineMatch host, OnlineMatch joiner, int lobby)
        {
            MatchSettings H() => host.Net.IsHost ? host.Net.Settings! : host.Net.OwnerLobby()!; // (served: the match host's lobby)
            MatchSettings S() => host.Net.Settings!;
            // (a served game's owner: its own match has no bot flags, the match host's LOBBY says which seats are)
            int Bots() => Enumerable.Range(0, S().Players.Count).Count(i => S().Players[i].Bot || i < host.Net.Lobby.Count && host.Net.Lobby[i].Bot);
            MatchPlayer Bot(int ordinal) => H().Players.Where(p => p.Bot).ElementAt(ordinal);
            int BotIndex(int ordinal) => Enumerable.Range(0, H().Players.Count).Where(i => H().Players[i].Bot).ElementAt(ordinal);
            bool JoinerSees(Func<MatchSettings, bool> ok) => RunUntil(s, () => joiner.Net.Settings is MatchSettings js && ok(js), 5);
            string Key(MatchPlayer p) => p.Character ?? p.Hunter.ToString();
            int start = Bots(), people = S().Players.Count - start;
            int netPeople = host.Net.People, card = host.Game.Info.MaxPlayers;
            int cap = Math.Max(people, netPeople > 0 ? netPeople : card), most = MatchSettings.MaxSeats - cap;
            Console.WriteLine($"  botfill: {people} people, PLAYERS {cap} (lobby {netPeople}, card {card}), {start} bots: room for {most}");
            // 1. ADD BOT up to 8 - PLAYERS, and not one more
            while (Bots() < most)
            {
                int n = Bots();
                s.Recomp.OnCall(s.Menu, 2830, inPause: false); // ADD BOT
                if (!RunUntil(s, () => Bots() == n + 1, 5)) return $"botfill: ADD BOT stopped at {n} bots, room for {most} ({cap} people's seats)";
                Run(s, 10);
            }
            if (host.Net.People != netPeople || host.Game.Info.MaxPlayers != card) return $"botfill: ADD BOT changed PLAYERS ({netPeople}/{card} -> {host.Net.People}/{host.Game.Info.MaxPlayers})";
            Run(s, 30);
            Shot(s, "online_live_lobby_botfill");
            s.Popup?.Close();
            s.Recomp.OnCall(s.Menu, 2830, inPause: false);
            Run(s, 90);
            if (Bots() != most) return $"botfill: ADD BOT went past 8 - PLAYERS ({Bots()} bots, room for {most})";
            if (host.Net.People != netPeople || host.Game.Info.MaxPlayers != card) return "botfill: the full lobby's ADD BOT changed PLAYERS";
            if (s.Popup != null && !s.Popup.IsOpen) return "botfill: the full lobby's ADD BOT gave no reason";
            Console.WriteLine($"  botfill: {Bots()} bots = 8 - {cap}; one more ADD BOT: refused{(s.Popup?.IsOpen == true ? " with its reason" : "")}, PLAYERS still {cap}");
            Shot(s, "online_live_lobby_botfull_reason");
            s.Popup?.Close();
            Run(s, 10);
            // 1b. EDIT LOBBY with the lobby full of bots (owner's device test 2026-11-22: its PLAYERS counted the bots, and
            // lowering it took bots and people's seats away): PLAYERS there is the people's seats; an UPDATE with nothing
            // changed changes nothing; one seat fewer keeps every bot; one more again puts it back
            {
                (int whoPage, _) = RecompMenus.OnlineCreatePages;
                int Cap() => Math.Max(people, host.Net.People > 0 ? host.Net.People : host.Game.Info.MaxPlayers);
                string? Edit(int press, int want, string what)
                {
                    s.Recomp.OnCall(s.Menu, 2589, inPause: false); // EDIT LOBBY
                    if (!RunUntil(s, () => s.Menu.Page?.Index == whoPage && s.Menu.PendingPage == -1, 5)) return $"botfill: EDIT LOBBY didn't open WHO CAN JOIN (page {s.Menu.Page?.Index})";
                    Run(s, 10);
                    if (press != 0) s.Recomp.OnCall(s.Menu, press, inPause: false);
                    Run(s, 20);
                    if (press == 0) Shot(s, "online_live_whoedit_botfull");
                    s.Recomp.OnCall(s.Menu, 2570, inPause: false); // UPDATE
                    if (!RunUntil(s, () => s.Menu.Page?.Index == lobby && s.Menu.PendingPage == -1, 5)) return $"botfill: UPDATE didn't come back to the lobby (page {s.Menu.Page?.Index})";
                    if (!RunUntil(s, () => Cap() == want, 5) || !RunUntil(s, () => Bots() == most, 3)) return $"botfill: EDIT LOBBY {what}: PLAYERS {Cap()} + {Bots()} bots, expected {want} + {most}";
                    Run(s, 60);
                    if (Cap() != want || Bots() != most) return $"botfill: EDIT LOBBY {what}: settled on PLAYERS {Cap()} + {Bots()} bots, expected {want} + {most}";
                    if (!JoinerSees(js => js.Players.Count == people + most)) return $"botfill: EDIT LOBBY {what}: the joiner sees {joiner.Net.Settings?.Players.Count} seats taken";
                    return null;
                }
                if (Edit(0, cap, "with nothing changed") is string e0) return e0;
                bool fewer = cap > Math.Max(people, 2);
                if (fewer)
                {
                    if (Edit(2565, cap - 1, "PLAYERS - 1") is string e1) return e1;
                    if (Edit(2566, cap, "PLAYERS + 1") is string e2) return e2;
                }
                Console.WriteLine($"  botfill: EDIT LOBBY with {most} bots: UPDATE unchanged keeps PLAYERS {cap} + {most} bots{(fewer ? $"; PLAYERS - 1 -> {cap - 1} + {most} bots, + 1 -> back" : "")}");
            }
            if (most > 0)
            {
                // 2. the first bot's arrows: every hunter in order, whoever else plays it
                Hunter[] order = { Hunter.Samus, Hunter.Kanden, Hunter.Spire, Hunter.Trace, Hunter.Noxus, Hunter.Sylux, Hunter.Weavel };
                int k = BotCard(host, 0);
                var walked = new List<string> { Key(Bot(0)) };
                bool twice = false;
                for (int i = 0; i < 9; i++)
                {
                    MatchPlayer was = Bot(0);
                    s.Recomp.OnCall(s.Menu, 2890 + k, inPause: false); // the right arrow
                    if (!RunUntil(s, () => Key(Bot(0)) != Key(was), 5)) return $"botfill: the right arrow didn't step the bot's hunter (still {Key(was)})";
                    MatchPlayer now = Bot(0);
                    walked.Add(Key(now));
                    int at = Array.IndexOf(order, was.Hunter);
                    if (was.Character == null && at < order.Length - 1 && (now.Character != null || now.Hunter != order[at + 1]))
                    {
                        return $"botfill: the right arrow went {Key(was)} -> {Key(now)}, not {order[at + 1]}";
                    }
                    if (H().Players.Count(p => Key(p) == Key(now)) > 1) twice = true;
                    if (Key(now) == walked[0]) break;
                }
                if (walked[^1] != walked[0]) return "botfill: the right arrow never came back round: " + string.Join(" > ", walked);
                if (!twice) return "botfill: the arrows never showed a hunter another seat plays: " + string.Join(" > ", walked);
                s.Recomp.OnCall(s.Menu, 2880 + k, inPause: false); // the left arrow: the one before
                if (!RunUntil(s, () => Key(Bot(0)) == walked[^2], 5)) return $"botfill: the left arrow didn't step back to {walked[^2]} (on {Key(Bot(0))})";
                string onLeft = Key(Bot(0));
                int index = BotIndex(0);
                if (!JoinerSees(js => js.Players.Count > index && Key(js.Players[index]) == onLeft)) return "botfill: the joiner didn't see the arrows' hunter";
                Console.WriteLine($"  botfill: arrows {string.Join(" > ", walked)}, left -> {onLeft} (same hunter as another seat allowed; joiner sees it)");
                Run(s, 30);
                Shot(s, "online_live_lobby_botarrows");
                // 3. the card's tap: SELECT HUNTER for the bot; back leaves it, a pick sets it (and not the host's own hunter)
                int me = host.Net.IsHost ? 0 : S().LocalSeat;
                string mine = Key(S().Players[me]);
                s.Recomp.OnCall(s.Menu, 2580 + k, inPause: false);
                if (!RunUntil(s, () => s.Menu.Page?.Index == MultiplayerMenu.HunterPage && s.Menu.PendingPage == -1, 5)) return $"botfill: the bot card's tap didn't open SELECT HUNTER (page {s.Menu.Page?.Index})";
                Run(s, 60);
                Shot(s, "online_live_bot_picker");
                s.Press(MenuKeys.B);
                if (!RunUntil(s, () => s.Menu.Page?.Index == lobby && s.Menu.PendingPage == -1, 5)) return $"botfill: back on the bot's SELECT HUNTER didn't return to the lobby (page {s.Menu.Page?.Index})";
                Run(s, 60);
                if (Key(Bot(0)) != onLeft || Bots() != most) return $"botfill: back on the bot's SELECT HUNTER changed the bot ({onLeft} -> {Key(Bot(0))}, {Bots()} bots)";
                // (Samus: the one hunter a fresh test profile has open; the bot on another hunter first)
                Hunter want = Hunter.Samus;
                if (Bot(0).Hunter == want)
                {
                    s.Recomp.OnCall(s.Menu, 2890 + k, inPause: false);
                    if (!RunUntil(s, () => Bot(0).Hunter != want, 5)) return "botfill: the right arrow before the pick did nothing";
                    onLeft = Key(Bot(0));
                    Run(s, 30);
                }
                s.Recomp.OnCall(s.Menu, 2580 + k, inPause: false);
                if (!RunUntil(s, () => s.Menu.Page?.Index == MultiplayerMenu.HunterPage && s.Menu.PendingPage == -1, 5)) return "botfill: the bot card's second tap didn't open SELECT HUNTER";
                Run(s, 30);
                s.Multiplayer.OnCall(s.Menu, new MenuAction(), 132 + Array.IndexOf(order, want), -1);
                Run(s, 30);
                if (s.Menu.Page?.Index == MultiplayerMenu.HunterPage && s.Menu.PendingPage == -1) s.Press(MenuKeys.A); // (its skin chooser: the first)
                if (!RunUntil(s, () => s.Menu.Page?.Index == lobby && s.Menu.PendingPage == -1 && Bot(0).Hunter == want, 8)) return $"botfill: the picker's {want} didn't reach the bot (page {s.Menu.Page?.Index}, bot {Key(Bot(0))})";
                Run(s, 60);
                if (Key(S().Players[me]) != mine) return $"botfill: the bot's pick changed the host's own hunter ({mine} -> {Key(S().Players[me])})";
                if (Bots() != most || S().Players.Count != people + most) return "botfill: the bot's pick changed the seats";
                index = BotIndex(0);
                if (!JoinerSees(js => js.Players.Count > index && js.Players[index].Hunter == want)) return "botfill: the joiner didn't see the picked hunter";
                Console.WriteLine($"  botfill: picker: back kept the bot; picked {want} over {onLeft} (host still {mine}; joiner sees it)");
                // (hd=: this PC has skins: the TROOPER from the picker, a character with a skin)
                if (MultiplayerMenu.CharacterHdRoot != null)
                {
                    s.Recomp.OnCall(s.Menu, 2580 + k, inPause: false);
                    if (!RunUntil(s, () => s.Menu.Page?.Index == MultiplayerMenu.HunterPage && s.Menu.PendingPage == -1, 5)) return "botfill: the bot card's third tap didn't open SELECT HUNTER";
                    Run(s, 60);
                    s.Multiplayer.OnCall(s.Menu, new MenuAction(), 2300 + 7, -1); // the TROOPER's slot
                    Run(s, 30);
                    Shot(s, "online_live_bot_picker_skins");
                    if (s.Menu.Page?.Index == MultiplayerMenu.HunterPage) s.Press(MenuKeys.A); // (its skin chooser: the first skin)
                    if (!RunUntil(s, () => s.Menu.Page?.Index == lobby && s.Menu.PendingPage == -1 && Bot(0).Character == "trooper", 8)) return $"botfill: the picker's TROOPER didn't reach the bot (page {s.Menu.Page?.Index}, bot {Key(Bot(0))})";
                    Run(s, 60);
                    MatchPlayer t = Bot(0);
                    if (string.IsNullOrEmpty(t.Skin)) return "botfill: the picked TROOPER has no skin";
                    index = BotIndex(0);
                    if (!JoinerSees(js => js.Players.Count > index && js.Players[index].Character == "trooper" && js.Players[index].Skin == t.Skin)) return "botfill: the joiner didn't see the TROOPER and its skin";
                    Console.WriteLine($"  botfill: picker: TROOPER in {t.Skin}, named {t.Nickname} (joiner sees character + skin)");
                    Shot(s, "online_live_lobby_bottrooper");
                }
            }
            // 4. REMOVE every bot, then ADD BOT by touch where it's drawn (1920x1080: mockup px = canvas px)
            while (Bots() > 0)
            {
                int n = Bots();
                s.Recomp.OnCall(s.Menu, 2820 + BotCard(host, 0), inPause: false); // REMOVE on the first bot card
                if (!RunUntil(s, () => Bots() == n - 1, 5)) return $"botfill: REMOVE stopped at {n} bots";
                Run(s, 10);
            }
            if (most > 0)
            {
                Run(s, 30);
                Shot(s, "online_live_lobby_nobots");
                s.Build(1920, 1080);
                s.TouchCanvas(1270, 144);
                if (!RunUntil(s, () => Bots() == 1, 5)) return "botfill: a tap on ADD BOT (1270, 144) after every bot was removed added none";
                Run(s, 30);
                // (the right arrow where it's drawn on the new bot's card)
                int k = BotCard(host, 0), seats = cap + 1;
                float cx = 100 + k % 2 * 650, cy = 222 + k / 2 * (seats > 4 ? 170 : 352);
                (float ax, float ay) = seats > 4 ? (cx + 154 + 20, cy + 46 + 30) : (cx + 218 + 24, cy + 128 + 37);
                string before = Key(Bot(0));
                s.Build(1920, 1080);
                s.TouchCanvas(ax, ay);
                if (!RunUntil(s, () => Key(Bot(0)) != before, 5)) return $"botfill: a tap on the bot card's right arrow ({ax}, {ay}) didn't step its hunter";
                Console.WriteLine($"  botfill: removed every bot; ADD BOT by touch works again; arrow by touch {before} -> {Key(Bot(0))} ({(seats > 4 ? "half-height" : "2 x 2")} cards)");
                Run(s, 30);
                Shot(s, "online_live_lobby_onebot");
            }
            // (and back to the bots the game was made with)
            while (Bots() > start)
            {
                int n = Bots();
                s.Recomp.OnCall(s.Menu, 2820 + BotCard(host, 0), inPause: false);
                if (!RunUntil(s, () => Bots() == n - 1, 5)) return "botfill: the last REMOVE did nothing";
            }
            while (Bots() < start)
            {
                int n = Bots();
                s.Recomp.OnCall(s.Menu, 2830, inPause: false);
                if (!RunUntil(s, () => Bots() == n + 1, 5)) return "botfill: ADD BOT didn't put the game's bots back";
            }
            Run(s, 30);
            return null;
        }

        private static string? LobbyEdit(FrontendSession s, OnlineMatch host, OnlineMatch joiner, bool teams)
        {
            MatchSettings H() => host.Net.IsHost ? host.Net.Settings! : host.Net.OwnerLobby()!; // (served: the match host's lobby)
            int BotSeat() => H().Players.FindIndex(p => p.Bot);
            bool JoinerSees(Func<MatchSettings, bool> ok) => RunUntil(s, () => joiner.Net.Settings is MatchSettings js && ok(js), 5);
            int b = BotSeat();
            if (b < 0) return "lobbyedit: no bot in the game";
            int k = BotCard(host, 0); // (the first bot's card: after the people's seats)
            // (the TROOPER's base hunter is Weavel: Weavel > TROOPER keeps the Hunter, so the character counts too)
            string Who(MatchPlayer p) => p.Character ?? p.Hunter.ToString();
            string before = Who(H().Players[b]);
            int level = H().Players[b].BotLevel, count = H().Players.Count;
            s.Recomp.OnCall(s.Menu, 2890 + k, inPause: false); // the bot card's right arrow: its hunter
            if (!RunUntil(s, () => Who(H().Players[BotSeat()]) != before, 5)) return "lobbyedit: the bot card's arrow didn't change its hunter";
            string after = Who(H().Players[BotSeat()]);
            if (!JoinerSees(js => js.Players.Count > b && Who(js.Players[b]) == after)) return "lobbyedit: the joiner didn't see the bot's new hunter";
            Console.WriteLine($"  lobbyedit: bot hunter {before} -> {after} (joiner sees it)");
            s.Recomp.OnCall(s.Menu, 2810 + k, inPause: false); // LEVEL
            if (!RunUntil(s, () => H().Players[BotSeat()].BotLevel == (level + 1) % 3, 5)) return "lobbyedit: LEVEL didn't step the bot's level";
            Console.WriteLine($"  lobbyedit: bot level {level + 1} -> {H().Players[BotSeat()].BotLevel + 1}");
            Run(s, 30);
            Shot(s, "online_live_lobby_botedit");
            s.Recomp.OnCall(s.Menu, 2820 + k, inPause: false); // REMOVE
            if (!RunUntil(s, () => H().Players.Count == count - 1, 5)) return "lobbyedit: REMOVE didn't take the bot out";
            if (!JoinerSees(js => js.Players.Count == count - 1)) return "lobbyedit: the joiner still sees the removed bot";
            Console.WriteLine($"  lobbyedit: REMOVE -> {H().Players.Count} seats (joiner sees it)");
            Run(s, 30);
            Shot(s, "online_live_lobby_botremoved");
            s.Recomp.OnCall(s.Menu, 2830, inPause: false); // ADD BOT (the corner's)
            if (!RunUntil(s, () => H().Players.Count == count && BotSeat() >= 0, 5)) return "lobbyedit: ADD BOT didn't add a bot after REMOVE";
            if (!JoinerSees(js => js.Players.Count == count)) return "lobbyedit: the joiner didn't see the added bot";
            Console.WriteLine($"  lobbyedit: ADD BOT -> {H().Players.Count} seats, {H().Players[BotSeat()].Hunter} (joiner sees it)");
            if (teams)
            {
                int j = joiner.Net.Settings!.LocalSeat;
                int now = H().TeamAssignment()[j];
                int teamCount = H().TeamChoices, asked = (now + 1) % teamCount; // (issue 18: the next team)
                joiner.Net.RequestTeam(asked);
                if (!RunUntil(s, () => H().TeamAssignment()[j] == asked, 5)) return $"lobbyedit: the joiner's team ask ({now} -> {asked}, {H().Mode}) didn't change its team on the host (it has {H().TeamAssignment()[j]}, seat {j}, team field {H().Players[j].Team})";
                if (!JoinerSees(js => js.TeamAssignment()[j] == asked)) return "lobbyedit: the joiner didn't see its new team";
                Console.WriteLine($"  lobbyedit: the joiner asked for team {asked}: host + joiner agree");
                // the host's TEAM on the joiner's card (seat 1) steps to the next team (issue 18, 12-03: orange, green, blue,
                // purple) until the joiner is back on its own
                for (int at = asked, steps = 0; at != now; steps++)
                {
                    if (steps >= teamCount) return "lobbyedit: the host's TEAM never brought the joiner back";
                    int next = (at + 1) % teamCount;
                    s.Recomp.OnCall(s.Menu, 2596 + 1, inPause: false);
                    if (!RunUntil(s, () => H().TeamAssignment()[j] == next, 5)) return $"lobbyedit: the host's TEAM didn't step the joiner to team {next}";
                    if (!JoinerSees(js => js.TeamAssignment()[j] == next)) return $"lobbyedit: the joiner didn't see team {next}";
                    Console.WriteLine($"  lobbyedit: the host's TEAM -> team {next} (joiner sees it)");
                    if (next >= 2) Shot(s, $"online_live_lobby_team{next}");
                    at = next;
                }
                for (int i = 0; i < 3; i++)
                {
                    joiner.Net.LobbyTick(inLobby: true); // (the joiner's LOOK repeats: it mustn't undo the host's swap)
                    Run(s, 70);
                }
                if (H().TeamAssignment()[j] != now) return "lobbyedit: the joiner's repeating LOOK undid the host's TEAM swap";
                Console.WriteLine("  lobbyedit: the host's TEAM swap held through the joiner's LOOKs");
            }
            return null;
        }

        // the menus hosted a match that just ended (no match runs here: both sides end it as their match screens would): back
        // on RESULTS, PLAY AGAIN -> the same game's lobby, the PC joiner back (as Spire) -> START again. Null = all as expected.
        private static string? HostRematch(string dir, int lobby, OnlineMatch host, OnlineMatch joiner, MatchSettings played,
            List<FrontendRequest> requests)
        {
            host.EndMatch();
            joiner.EndMatch();
            MatchResults.Last = new MatchResults
            {
                Mode = played.Mode, LocalSeat = 0,
                Rows = played.Players.Select((p, i) => new MatchResults.Player(i, p.Hunter, p.Nickname ?? "", p.Bot, 0, i, 10 - i, 0, 10 - i, i,
                    0, 0, 0, 0, 0, 0, 0, 0, 50, 0)).ToArray(),
            };
            FrontendSession menus = Session(dir);
            menus.Request = r => requests.Add(r);
            menus.Start(MultiplayerMenu.ResultsPage);
            if (!RunUntil(menus, () => menus.Menu.Page?.Index == MultiplayerMenu.ResultsPage && menus.Menu.PendingPage == -1, 10))
                return $"the menus didn't open on RESULTS (page {menus.Menu.Page?.Index})";
            Run(menus, 30);
            menus.Multiplayer.OnCall(menus.Menu, new MenuAction(), 196, -1); // PLAY AGAIN
            if (!RunUntil(menus, () => menus.Menu.Page?.Index == lobby && menus.Recomp.OnlineHosting == host && menus.Menu.PendingPage == -1, 10))
                return $"PLAY AGAIN didn't bring the host back to its lobby (page {menus.Menu.Page?.Index})";
            if (host.Net.NotBack().Count != 1) return $"the joiner should still be on the results ({host.Net.NotBack().Count} not back)";
            Run(menus, 60);
            Shot(menus, "online_live_rematch_waiting");
            joiner.Net.SetLook(Hunter.Spire, null, null, choosing: false); // (the joiner's PLAY AGAIN: back in the lobby)
            if (!RunUntil(menus, () =>
            {
                joiner.Net.LobbyTick(true);
                return host.Net.NotBack().Count == 0 && host.Net.Settings?.Players.Any(p => p.Remote && p.Hunter == Hunter.Spire) == true
                    && joiner.Net.Settings?.Players.Count == played.Players.Count;
            }, 10))
                return $"the joiner never came back as Spire ({host.Net.Status}; not back {host.Net.NotBack().Count})";
            Run(menus, 60);
            Shot(menus, "online_live_rematch_lobby");
            int starts = requests.Count(r => r.Kind == FrontendRequestKind.StartMatch);
            menus.Recomp.OnCall(menus.Menu, 2591, inPause: false); // START
            if (!RunUntil(menus, () => requests.Count(r => r.Kind == FrontendRequestKind.StartMatch) > starts, 10))
                return "START didn't start the rematch";
            if (!joiner.Net.WaitForStart(5000)) return "the joiner never got the rematch's START";
            MatchSettings js = joiner.Net.Settings!;
            if (js.Players[js.LocalSeat].Hunter != Hunter.Spire) return $"the joiner plays {js.Players[js.LocalSeat].Hunter} in the rematch, not Spire";
            Console.WriteLine($"  rematch: same game {host.Game.Id}, the joiner as Spire, started");
            MatchResults.Last = null;
            return null;
        }

        // live: FRIENDS AND RIVALS / FIND A HUNTER against two PC hunters (A: name search + ADD FRIEND, they accept; B: both
        // enter each other's code; A: a rival request the menus accept on REQUESTS); PASS = both sides' rosters agree
        public static void FriendsTest(string[] args)
        {
            if (!ToolPaths.UseDesktopExtraction()) return;
            Dictionary<string, string> a = Args(args);
            var uri = ToolServer.Of(a);
            // fixed words + digits (random letters can spell words nobody wants on the live server)
            int run = Random.Shared.Next(10000, 100000);
            string nameA = $"TESTA{run}", nameB = $"TESTB{run}", nameC = $"TESTC{run}";
            if (a.ContainsKey("server")) RecompMenus.OnlineServerOverride = uri.ToString(); // (the menus too, not just the PC hunters)
            Console.WriteLine($"onlinefriendstest: {uri}, PC hunters {nameA} and {nameB}");
            string? fail = null;
            FrontendSession s = Session(Path.Combine(Path.GetTempPath(), "online-friends-test-" + Guid.NewGuid().ToString("N")[..6]));
            OnlineClient? ca = null, cb = null, cc = null;
            void Shoot(string name)
            {
                s.Popup?.Close();
                Run(s, 30);
                Shot(s, name);
            }
            try
            {
                (int friendsPage, int addPage) = RecompMenus.OnlineFriendsPages;
                if (friendsPage < 0)
                {
                    fail = "the friends pages aren't installed";
                    return;
                }
                ca = Wait(OnlineClient.ConnectAsync(uri, OnlineIdentity.Create(), nameA, "onlinefriendstest"));
                cb = Wait(OnlineClient.ConnectAsync(uri, OnlineIdentity.Create(), nameB, "onlinefriendstest"));
                PlayerCard meA = ca.Me!, meB = cb.Me!;
                s.Recomp.OpenOnline(s.Menu);
                if (!RunUntil(s, () => s.Recomp.OnlineConnected && s.Recomp.OnlineMeCard?.Code.Length > 0, 20))
                {
                    fail = "the menus didn't connect";
                    return;
                }
                string me = s.Recomp.OnlineMeCard!.Code;
                Console.WriteLine($"  menus: {s.Recomp.OnlineMeCard}, code {FriendCodes.Format(me)}; A {meA} {meA.Code}; B {meB} {meB.Code}");
                RosterMsg? Roster() => s.Recomp.OnlineRoster;
                s.Recomp.OnCall(s.Menu, 2503, inPause: false); // ALL FRIENDS
                if (!RunUntil(s, () => s.Menu.Page?.Index == friendsPage && s.Menu.PendingPage == -1 && Roster() != null, 15))
                {
                    fail = $"ALL FRIENDS didn't open FRIENDS AND RIVALS with a roster (page {s.Menu.Page?.Index})";
                    return;
                }
                Shoot("online_live_friends_empty");

                // 1: FIND A HUNTER > SEARCH NAME, ADD FRIEND; A accepts
                s.Recomp.OnCall(s.Menu, 2604, inPause: false);
                if (!RunUntil(s, () => s.Menu.Page?.Index == addPage && s.Menu.PendingPage == -1, 5))
                {
                    fail = "ADD didn't open FIND A HUNTER";
                    return;
                }
                s.Recomp.OnCall(s.Menu, 2640, inPause: false);
                s.Recomp.OnlineSearch(nameA);
                if (!RunUntil(s, () => s.Recomp.OnlineFound?.Any(c => c.Code == meA.Code) == true, 10))
                {
                    fail = $"searching {nameA} didn't find A ({s.Recomp.OnlineFound?.Count.ToString() ?? "no answer"})";
                    return;
                }
                Shoot("online_live_add_search");
                int row = s.Recomp.OnlineFound!.ToList().FindIndex(c => c.Code == meA.Code);
                s.Recomp.OnCall(s.Menu, 2665 + row, inPause: false); // ADD FRIEND
                if (!RunUntilEvent(s, ca, ev => ev is RequestEvent r && r.From.Code == me && r.Kind == LinkKind.Friend, 10))
                {
                    fail = "A never got the friend request";
                    return;
                }
                Wait(ca.RequestAsync<OkMsg>(new AnswerReq { Code = me, Kind = LinkKind.Friend, Accept = true }));
                if (!RunUntil(s, () => Roster()?.Friends.Any(c => c.Code == meA.Code) == true, 10))
                {
                    fail = "after A accepted, the menus' FRIENDS didn't list A";
                    return;
                }
                Console.WriteLine("  1 ok: search + ADD FRIEND + accept");

                // 2: FRIEND CODE: B enters the menus' code, the menus type B's on the keypad and OK: friends at once
                Wait(cb.RequestAsync<OkMsg>(new AddReq { Code = me, Kind = LinkKind.Friend }));
                s.Recomp.OnCall(s.Menu, 2641, inPause: false);
                foreach (char d in meB.Code) s.Recomp.OnCall(s.Menu, 2650 + (d - '0'), inPause: false);
                if (!RunUntil(s, () => s.Recomp.OnlineCodeName != null, 10))
                {
                    fail = "the typed code was never looked up";
                    return;
                }
                if (s.Recomp.OnlineCodeName != meB.ToString())
                {
                    fail = $"NEW CODE showed '{s.Recomp.OnlineCodeName}', expected {meB.ToString()}";
                    return;
                }
                Shoot("online_live_add_code");
                s.Recomp.OnCall(s.Menu, 2645, inPause: false); // OK
                if (!RunUntil(s, () => Roster()?.Friends.Any(c => c.Code == meB.Code) == true, 10))
                {
                    fail = "after both entered the codes, the menus' FRIENDS didn't list B";
                    return;
                }
                Console.WriteLine("  2 ok: both codes -> friends");

                // 3: A asks to be rivals, the menus accept on REQUESTS (OK on the row). From server 0.7.0 a pair is a friend OR
                // a rival (T3, vanilla): A is a friend, so A's ask is refused and a third hunter C (no link yet) asks instead
                bool oneLink = ca.ServerAtLeast(MatchResultReq.SinceServer);
                OnlineClient rivalAsker = ca;
                PlayerCard rivalCard = meA;
                if (oneLink)
                {
                    try
                    {
                        Wait(ca.RequestAsync<OkMsg>(new AddReq { Code = me, Kind = LinkKind.Rival }));
                        fail = "A (a friend) could ask to be a rival too (server 0.7.0+: friend OR rival)";
                        return;
                    }
                    catch (OnlineException ex) when (ex.Code == "already_friends")
                    {
                        Console.WriteLine("  3a ok: ADD RIVAL from a friend refused (already_friends)");
                    }
                    cc = Wait(OnlineClient.ConnectAsync(uri, OnlineIdentity.Create(), nameC, "onlinefriendstest"));
                    rivalAsker = cc;
                    rivalCard = cc.Me!;
                }
                Wait(rivalAsker.RequestAsync<OkMsg>(new AddReq { Code = me, Kind = LinkKind.Rival }));
                s.Menu.GoTo(friendsPage);
                RunUntil(s, () => s.Menu.Page?.Index == friendsPage && s.Menu.PendingPage == -1, 5);
                s.Recomp.OnCall(s.Menu, 2602, inPause: false);
                if (!RunUntil(s, () => Roster()?.Requests.Any(q => q.Incoming && q.Kind == LinkKind.Rival && q.Player.Code == rivalCard.Code) == true, 10))
                {
                    fail = "the rival request never showed on REQUESTS";
                    return;
                }
                Shoot("online_live_friends_requests");
                s.Recomp.OnCall(s.Menu, 2630, inPause: false); // OK on the first (incoming) row
                if (RecompMenus.ShowRivals)
                {
                    if (!RunUntil(s, () => Roster()?.Rivals.Any(c => c.Code == rivalCard.Code) == true, 10))
                    {
                        fail = $"after OK, the menus' RIVALS didn't list {(oneLink ? "C" : "A")}";
                        return;
                    }
                    Console.WriteLine("  3 ok: rival request accepted");
                }
                else
                {
                    // rivals hidden in the menus (release 0.2.0): the request isn't a row, so OK on row 0 accepts nothing;
                    // the server keeps it until the asker takes it back
                    Run(s, 30);
                    if (Roster()?.Rivals.Any(c => c.Code == rivalCard.Code) == true)
                    {
                        fail = "rivals hidden, but OK on REQUESTS accepted a rival request";
                        return;
                    }
                    Wait(rivalAsker.RequestAsync<OkMsg>(new RemoveReq { Code = me, Kind = LinkKind.Rival }));
                    if (!RunUntil(s, () => Roster()?.Requests.Any(q => q.Kind == LinkKind.Rival) == false, 10))
                    {
                        fail = "the taken-back rival request stayed in the roster";
                        return;
                    }
                    Console.WriteLine("  3 ok: rival request hidden on REQUESTS (not accepted), taken back");
                }
                (int Call, string Name)[] tabs = RecompMenus.ShowRivals
                    ? new[] { (2600, "friends"), (2601, "rivals"), (2602, "requests"), (2603, "recent") }
                    : new[] { (2600, "friends"), (2602, "requests"), (2603, "recent") };
                foreach ((int call, string name) in tabs)
                {
                    s.Recomp.OnCall(s.Menu, call, inPause: false);
                    Shoot("online_live_friends_" + name);
                }
                s.Recomp.OnCall(s.Menu, 2604, inPause: false);
                RunUntil(s, () => s.Menu.Page?.Index == addPage && s.Menu.PendingPage == -1, 5);
                s.Recomp.OnCall(s.Menu, 2642, inPause: false);
                Shoot("online_live_add_recent");

                // 4: HUNTER LICENSE: A uploads one, a tap on A's row on FRIENDS opens it; BLOCK B from B's, then UNBLOCK
                Wait(ca.RequestAsync<OkMsg>(new SetLicenseReq { License = RecompMenus.OnlineLicenseJson(SampleLicense()) }));
                s.Menu.GoTo(friendsPage);
                RunUntil(s, () => s.Menu.Page?.Index == friendsPage && s.Menu.PendingPage == -1, 5);
                s.Recomp.OnCall(s.Menu, 2600, inPause: false);
                Run(s, 10);
                int rowA = Roster()!.Friends.OrderBy(c => c.Presence switch { Presence.Lobby => 0, Presence.Match => 1, Presence.Online => 2, _ => 3 })
                    .ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList().FindIndex(c => c.Code == meA.Code);
                s.Recomp.OnCall(s.Menu, 2610 + rowA, inPause: false); // A's row
                int licensePage = RecompMenus.OnlineLicensePage;
                if (!RunUntil(s, () => s.Menu.Page?.Index == licensePage && s.Recomp.OnlineLicenseCard?.Code == meA.Code
                    && s.Recomp.OnlineLicenseShown?.RankPoints == 512, 10))
                {
                    fail = $"A's row didn't open A's license with A's numbers (page {s.Menu.Page?.Index}, card {s.Recomp.OnlineLicenseCard}, "
                        + $"rank points {s.Recomp.OnlineLicenseShown?.RankPoints.ToString() ?? "none"})";
                    return;
                }
                Shoot("online_live_license");
                s.Recomp.OnCall(s.Menu, 2592, inPause: false); // back
                if (!RunUntil(s, () => s.Menu.Page?.Index == friendsPage && s.Menu.PendingPage == -1, 5))
                {
                    fail = $"back from the license didn't return to FRIENDS AND RIVALS (page {s.Menu.Page?.Index})";
                    return;
                }
                s.Recomp.OnlineOpenLicense(s.Menu, meB);
                RunUntil(s, () => s.Menu.Page?.Index == licensePage && s.Menu.PendingPage == -1 && !s.Recomp.OnlineLicenseLoading, 10);
                s.Recomp.OnCall(s.Menu, 2684, inPause: false); // BLOCK (asks)
                Run(s, 10);
                Yes(s);
                if (!RunUntil(s, () => Roster()?.Blocked.Any(c => c.Code == meB.Code) == true && Roster()?.Friends.All(c => c.Code != meB.Code) == true, 10))
                {
                    fail = "BLOCK on B's license didn't block B (or B is still a friend)";
                    return;
                }
                s.Popup?.Close();
                Shoot("online_live_license_blocked");
                s.Recomp.OnCall(s.Menu, 2684, inPause: false); // UNBLOCK
                if (!RunUntil(s, () => Roster()?.Blocked.All(c => c.Code != meB.Code) == true, 10))
                {
                    fail = "UNBLOCK on B's license didn't unblock B";
                    return;
                }
                s.Popup?.Close();
                // REPORT B's name: a 0.2.0+ server keeps it (yes in the box); an older one gets nothing (the box says it needs an
                // update), and either way the connection stays
                bool reports = cb.ServerAtLeast(ReportReason.SinceServer);
                s.Recomp.OnCall(s.Menu, 2685, inPause: false);
                Run(s, 10);
                if (reports) Yes(s);
                Run(s, 60);
                Shoot("online_live_license_report");
                if (!s.Recomp.OnlineConnected)
                {
                    fail = $"REPORT dropped the menus' connection (server {cb.ServerVersion})";
                    return;
                }
                Console.WriteLine($"  REPORT: server {cb.ServerVersion} {(reports ? "took the report" : "too old: the box says so")}, still connected");
                // the menus' own license went up as they connected
                PlayerCard mine = Wait(cb.RequestAsync<PlayerMsg>(new GetPlayerReq { Code = me })).Player;
                if (mine.License?.Contains("\"RankPoints\"", StringComparison.Ordinal) != true)
                {
                    fail = $"the menus' license isn't on the server ({mine.License ?? "none"})";
                    return;
                }
                Console.WriteLine("  4 ok: a row opens the license (A's numbers), BLOCK / UNBLOCK, the menus' license uploaded");

                // 5: ONLINE SETTINGS' FINDABLE BY NAME off: A can't find the menus by name#tag (a code still finds them); on again
                string meName = OnlineNames.Display(s.Recomp.OnlineMeCard!.Name, s.Recomp.OnlineMeCard.Tag);
                bool Findable() => Wait(ca.RequestAsync<PlayersMsg>(new SearchReq { Query = meName })).Players.Any(c => c.Code == me);
                s.Menu.GoTo(RecompMenus.OnlineSettingsPage);
                RunUntil(s, () => s.Menu.Page?.Index == RecompMenus.OnlineSettingsPage && s.Menu.PendingPage == -1, 5);
                if (!Findable())
                {
                    fail = $"A can't find the menus as {meName} before the switch";
                    return;
                }
                s.Recomp.OnCall(s.Menu, 2700, inPause: false); // FINDABLE BY NAME: off
                Run(s, 60);
                Shoot("online_live_settings_unfindable");
                if (Findable())
                {
                    fail = "FINDABLE BY NAME off, but A still finds the menus by name";
                    return;
                }
                s.Recomp.OnCall(s.Menu, 2700, inPause: false); // on again
                Run(s, 60);
                if (!Findable())
                {
                    fail = "FINDABLE BY NAME on again, but A can't find the menus";
                    return;
                }
                Console.WriteLine($"  5 ok: FINDABLE BY NAME off hides {meName} from search, on shows it again");
                // B was a friend before the block: friends again for the check below (codes both ways)
                Wait(cb.RequestAsync<OkMsg>(new AddReq { Code = me, Kind = LinkKind.Friend }));
                s.Recomp.OnlineOpenLicense(s.Menu, meB);
                RunUntil(s, () => s.Menu.Page?.Index == licensePage && !s.Recomp.OnlineLicenseLoading && Roster()?.Requests.Any(q => q.Incoming && q.Player.Code == meB.Code) == true, 10);
                s.Recomp.OnCall(s.Menu, 2681, inPause: false); // ACCEPT FRIEND
                if (!RunUntil(s, () => Roster()?.Friends.Any(c => c.Code == meB.Code) == true, 10))
                {
                    fail = "ACCEPT FRIEND on B's license didn't make B a friend again";
                    return;
                }
                s.Popup?.Close();

                // both sides agree
                RosterMsg ra = Wait(ca.RequestAsync<RosterMsg>(new RosterReq())), rb = Wait(cb.RequestAsync<RosterMsg>(new RosterReq()));
                if (!ra.Friends.Any(c => c.Code == me)) fail = "A's roster has no menus friend";
                else if (RecompMenus.ShowRivals && !oneLink && !ra.Rivals.Any(c => c.Code == me)) fail = "A's roster has no menus rival";
                else if (oneLink && ra.Rivals.Any(c => c.Code == me)) fail = "A has the menus as a friend AND a rival";
                else if (RecompMenus.ShowRivals && oneLink && !Wait(cc!.RequestAsync<RosterMsg>(new RosterReq())).Rivals.Any(c => c.Code == me)) fail = "C's roster has no menus rival";
                else if (!rb.Friends.Any(c => c.Code == me)) fail = "B's roster has no menus friend";
                else if (Roster()!.Requests.Count != 0) fail = $"{Roster()!.Requests.Count} requests left over";

                // 6: clean up (server 0.2.0+): the menus delete their profile from ONLINE SETTINGS (two yeses), A and B theirs
                if (fail == null && ca.ServerAtLeast(DeleteProfileReq.SinceServer))
                {
                    s.Menu.GoTo(RecompMenus.OnlineSettingsPage);
                    RunUntil(s, () => s.Menu.Page?.Index == RecompMenus.OnlineSettingsPage && s.Menu.PendingPage == -1, 5);
                    s.Recomp.OnCall(s.Menu, 2712, inPause: false); // DELETE ONLINE PROFILE (row 12 since DUCK MUSIC)
                    Run(s, 10);
                    Yes(s);
                    Yes(s);
                    if (!RunUntil(s, () => s.Menu.Page?.Index == MultiplayerMenu.TypePage, 15))
                        fail = $"DELETE ONLINE PROFILE didn't leave ONLINE PLAY (page {s.Menu.Page?.Index})";
                    else if (Wait(ca.RequestAsync<PlayersMsg>(new SearchReq { Query = me })).Players.Count != 0)
                        fail = "the menus' profile is still on the server after DELETE ONLINE PROFILE";
                    else
                    {
                        Wait(ca.RequestAsync<OkMsg>(new DeleteProfileReq()));
                        Wait(cb.RequestAsync<OkMsg>(new DeleteProfileReq()));
                        if (cc != null) Wait(cc.RequestAsync<OkMsg>(new DeleteProfileReq()));
                        Console.WriteLine($"  6 ok: DELETE ONLINE PROFILE (menus), A and B{(cc != null ? " and C" : "")} deleted too");
                    }
                }
                else if (fail == null) Console.WriteLine($"  6 skipped: server {ca.ServerVersion} can't delete profiles (deploy 0.2.0)");
            }
            catch (Exception ex) when (ex is OnlineException or System.Net.WebSockets.WebSocketException or IOException or InvalidOperationException)
            {
                fail = ex.GetType().Name + ": " + ex.Message;
            }
            finally
            {
                if (ca != null) Wait(ca.DisposeAsync().AsTask().ContinueWith(_ => 0));
                if (cb != null) Wait(cb.DisposeAsync().AsTask().ContinueWith(_ => 0));
                if (cc != null) Wait(cc.DisposeAsync().AsTask().ContinueWith(_ => 0));
                Console.WriteLine(fail == null ? "PASS onlinefriendstest: search + ADD FRIEND, both codes, REQUESTS OK; both rosters agree"
                    : "FAIL onlinefriendstest: " + fail);
            }
        }

        // -onlinehubtest [server=]: the Gaming Hub's screens against a 0.10.0+ server (default a local SecondHunt.Server on
        // ws://127.0.0.1:8080/v1/ws, so test results never land on the live boards): three PC hunters play ten reported matches (A wins
        // them all), then the menus open GAMING HUB, a board, the next boards, A's row -> A's license on STATS, FAVOURITES
        public static void HubTest(string[] args)
        {
            if (!ToolPaths.UseDesktopExtraction()) return;
            Dictionary<string, string> a = Args(args);
            var uri = new Uri(a.GetValueOrDefault("server", "ws://127.0.0.1:8080/v1/ws"));
            RecompMenus.OnlineServerOverride = uri.ToString();
            int run = Random.Shared.Next(10000, 100000);
            Console.WriteLine($"onlinehubtest: {uri}");
            string? fail = "it didn't finish";
            string dir = Path.Combine(Path.GetTempPath(), "online-hub-test-" + Guid.NewGuid().ToString("N")[..6]);
            FrontendSession s = Session(dir);
            var pcs = new List<OnlineClient>();
            void Shoot(string name)
            {
                Run(s, 30);
                Shot(s, name);
            }
            try
            {
                foreach (string n in new[] { "HUBA", "HUBB", "HUBC" })
                    pcs.Add(Wait(OnlineClient.ConnectAsync(uri, OnlineIdentity.Create(), n + run, "onlinehubtest")));
                OnlineClient h = pcs[0];
                if (!h.ServerAtLeast(HubReq.SinceServer))
                {
                    fail = $"server {h.ServerVersion} has no Gaming Hub (needs {HubReq.SinceServer})";
                    return;
                }
                var info = new GameInfo { Mode = "Battle", Arena = "Combat Hall", MaxPlayers = 4, Public = true, Version = "onlinehubtest" };
                string id = Wait(h.RequestAsync<GameMsg>(new HostGameReq { Info = info })).Game.Id;
                foreach (OnlineClient g in pcs.Skip(1)) Wait(g.RequestAsync<GameMsg>(new JoinGameReq { GameId = id, Version = "onlinehubtest" }));
                string[] hunters = { "kanden", "samus", "noxus", "trooper" }, arenas = { "mp1_sanctorus", "mp4_highground", "mp9_cryochasm" };
                string[] weapons = { "power_beam", "volt_driver", "imperialist", "shock_coil" };
                for (int m = 0; m < 10; m++)
                {
                    if (m > 0) Wait(h.RequestAsync<OkMsg>(new StartGameReq { Started = false }));
                    Wait(h.RequestAsync<OkMsg>(new StartGameReq { Started = true }));
                    var result = new MatchResultReq
                    {
                        GameId = id, MatchKey = Guid.NewGuid().ToString("N"), Mode = m % 4 == 3 ? "capture" : "battle",
                        Arena = arenas[m % arenas.Length], Seconds = 240 + 30 * m,
                        Rows = pcs.Select((c, i) => new ResultRow
                        {
                            Code = c.Me!.Code, Place = i,
                            Stats = new ResultStats
                            {
                                Hunter = hunters[(i + m) % hunters.Length], Kills = 9 - 3 * i, Deaths = 2 + i, Headshots = 3 - i,
                                AltKills = i == 0 ? 1 : 0, BestStreak = 4 - i, Shots = 30 - 5 * i,
                                Weapons = new() { [weapons[(i + m) % weapons.Length]] = 9 - 3 * i },
                            },
                        }).ToList(),
                    };
                    Wait(h.RequestAsync<OkMsg>(result));
                }
                Console.WriteLine($"  10 matches reported: A {h.Me} won them all, B {pcs[1].Me}, C {pcs[2].Me}");

                (int ghub, int leaders, int _) = s.Recomp.OnlineHubPages;
                s.Recomp.OpenOnline(s.Menu);
                if (!RunUntil(s, () => s.Recomp.OnlineConnected && s.Recomp.OnlineMeCard?.Code.Length > 0, 20))
                {
                    fail = "the menus didn't connect";
                    return;
                }
                Run(s, 30);
                Shoot("online_live_hub_gaming"); // (the hub page with its GAMING HUB button)
                s.Recomp.OnCall(s.Menu, 2400, inPause: false); // GAMING HUB
                if (!RunUntil(s, () => s.Menu.Page?.Index == ghub && s.Recomp.OnlineHubData.Hub?.Matches >= 10, 10))
                {
                    fail = $"GAMING HUB didn't open with the matches (page {s.Menu.Page?.Index}, {s.Recomp.OnlineHubData.Error})";
                    return;
                }
                HubMsg hub = s.Recomp.OnlineHubData.Hub!;
                // A: 10 games, 10 wins, 90 kills, 30 headshots, 100.0% = 40 + 40 + 9 + 1 + 10 Overall Points; star points
                // +4 a match (2 a beaten opponent) = 40, super hunter
                if (!hub.Leaders.TryGetValue(HubCategory.Points, out LeaderRow? top) || top.Value != 100 || top.Rank != 1 || hub.Players < 3
                    || hub.Recent.All(r => r.Code != h.Me!.Code) || hub.Arenas.Count != 3)
                {
                    fail = $"the hub's numbers are off: points #1 {top?.Name} {top?.Value} rank {top?.Rank}, {hub.Players} players, {hub.Recent.Count} recent, {hub.Arenas.Count} arenas";
                    return;
                }
                Shoot("online_live_ghub");
                Console.WriteLine($"  1 ok: GAMING HUB, {hub.Players} players, {hub.Matches} matches, points #1 {top.Name}");

                s.Recomp.OnCall(s.Menu, 2410, inPause: false); // the OVERALL POINTS board
                if (!RunUntil(s, () => s.Menu.Page?.Index == leaders && s.Recomp.OnlineHubData.Board is { Category: HubCategory.Points } b
                    && b.Rows.Count >= 3, 10) || s.Recomp.OnlineHubData.Board!.Rows.All(r => r.Code != h.Me!.Code || r.Place != 1))
                {
                    fail = $"OVERALL POINTS didn't open with A first (page {s.Menu.Page?.Index}, {s.Recomp.OnlineHubData.Error})";
                    return;
                }
                Shoot("online_live_leaders_points");
                s.Recomp.OnCall(s.Menu, 2441, inPause: false); // next board: GAMES PLAYED
                s.Recomp.OnCall(s.Menu, 2441, inPause: false); // WIN RATE
                if (!RunUntil(s, () => s.Recomp.OnlineHubData.Board is { Category: HubCategory.WinRate } b && b.Rows.Count > 0, 10)
                    || s.Recomp.OnlineHubData.Board!.Rows.FindIndex(r => r.Code == h.Me!.Code && r.Place == 1 && r.Value == 1000) is not (>= 0 and var mine))
                {
                    fail = $"WIN RATE didn't show A at 100.0% ({s.Recomp.OnlineHubView.Category}, {s.Recomp.OnlineHubData.Error})";
                    return;
                }
                Shoot("online_live_leaders_winrate");
                Console.WriteLine("  2 ok: LEADERBOARDS: points A first, > > win rate A 100.0%");

                s.Recomp.OnCall(s.Menu, 2450 + mine, inPause: false); // A's row (other test runs' hunters can tie with A on a reused server)
                int licensePage = RecompMenus.OnlineLicensePage;
                if (!RunUntil(s, () => s.Menu.Page?.Index == licensePage && s.Recomp.OnlineHubView.View == 1
                    && s.Recomp.OnlineHubData.Stats?.Code == h.Me.Code, 10))
                {
                    fail = $"A's row didn't open A's license on STATS (page {s.Menu.Page?.Index}, view {s.Recomp.OnlineHubView.View}, {s.Recomp.OnlineHubData.Error})";
                    return;
                }
                StatsMsg st = s.Recomp.OnlineHubData.Stats!;
                if (st.Totals.GetValueOrDefault(HubCategory.Games) != 10 || st.Totals.GetValueOrDefault("wins") != 10
                    || st.Totals.GetValueOrDefault(HubCategory.Shots) != 300 || st.Totals.GetValueOrDefault(HubCategory.RankPoints) != 40
                    || st.Places.GetValueOrDefault(HubCategory.Points) != 1 || st.Arenas.Count != 3)
                {
                    fail = $"A's stats are off: games {st.Totals.GetValueOrDefault(HubCategory.Games)}, wins {st.Totals.GetValueOrDefault("wins")}, "
                        + $"shots {st.Totals.GetValueOrDefault(HubCategory.Shots)}, star points {st.Totals.GetValueOrDefault(HubCategory.RankPoints)}, "
                        + $"points place {st.Places.GetValueOrDefault(HubCategory.Points)}, {st.Arenas.Count} arenas";
                    return;
                }
                Shoot("online_live_license_stats");
                s.Recomp.OnCall(s.Menu, 2472, inPause: false); // FAVOURITES
                Run(s, 10);
                fail = s.Recomp.OnlineHubView.View != 2 ? $"FAVOURITES didn't open (view {s.Recomp.OnlineHubView.View})" : null;
                if (fail == null) Shoot("online_live_license_favourites");
                if (fail == null) Console.WriteLine("  3 ok: A's row -> A's license on STATS (10 games, 10 wins, #1 points), FAVOURITES");
            }
            catch (Exception ex) when (ex is OnlineException or System.Net.WebSockets.WebSocketException or IOException or InvalidOperationException
                or System.Net.Http.HttpRequestException)
            {
                fail = ex.GetType().Name + ": " + ex.Message;
            }
            finally
            {
                foreach (OnlineClient c in pcs)
                {
                    // (the PC hunters leave the server again: their stats, boards and recent rows go with the profile)
                    try { if (c.ServerAtLeast(DeleteProfileReq.SinceServer)) Wait(c.RequestAsync<OkMsg>(new DeleteProfileReq())); }
                    catch (Exception ex) when (ex is OnlineException or System.Net.WebSockets.WebSocketException or IOException
                        or InvalidOperationException) { }
                    Wait(c.DisposeAsync().AsTask().ContinueWith(_ => 0));
                }
                try { Directory.Delete(dir, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                Console.WriteLine(fail == null ? "PASS onlinehubtest: GAMING HUB, LEADERBOARDS and license STATS / FAVOURITES from the server"
                    : "FAIL onlinehubtest: " + fail);
            }
        }

        // after the joined match (no match runs here: both sides end it as their match screens would; results as the match
        // screen would leave them, the joiner first, the host second): back on RESULTS, the menus made again as the shell does;
        // the license counts a Wi-Fi win, head to head against the host; PLAY AGAIN -> the same lobby, waiting; the host back
        // in it sees the menus back; the host's START -> the menus play the rematch. Null = all as expected, else what wasn't.
        private static string? AfterOnlineMatch(string dir, int hub, string hostCode, OnlineMatch host, List<FrontendRequest> requests,
            bool serverRecords)
        {
            host.EndMatch();
            OnlineMatch.Current?.EndMatch();
            var lastLobby = host.Net.Lobby;
            static MatchResults.Player Row(int seat, string name, int place) => new(seat, Hunter.Kanden, name, false, 0, place, 10 - place * 5,
                0, 10 - place * 5, place * 5, 0, 0, 0, 0, 0, 0, 0, 0, 50, 0);
            MatchResults.Last = new MatchResults { Mode = GameMode.Battle, LocalSeat = 1, Rows = new[] { Row(1, "HUNTER", 0), Row(0, "PCHOST", 1) } };
            int page = FrontendSession.ReturnPage();
            if (page != MultiplayerMenu.ResultsPage) return $"after the match the menus wouldn't open on RESULTS (ReturnPage {page})";
            FrontendSession menus = Session(dir);
            menus.Request = r => requests.Add(r);
            menus.Start(page);
            if (!RunUntil(menus, () => menus.Menu.Page?.Index == MultiplayerMenu.ResultsPage && menus.Menu.PendingPage == -1, 10))
                return $"the menus didn't open on RESULTS (page {menus.Menu.Page?.Index})";
            Run(menus, 600);
            Shot(menus, "online_live_results");
            // the host's name on RESULTS (its second row) opens the host's license; back returns to RESULTS
            menus.Recomp.OnCall(menus.Menu, 2694 + 1, inPause: false);
            if (!RunUntil(menus, () => menus.Menu.Page?.Index == RecompMenus.OnlineLicensePage && menus.Recomp.OnlineLicenseCard?.Code == hostCode
                && !menus.Recomp.OnlineLicenseLoading, 10))
                return $"the host's name on RESULTS didn't open the host's license (page {menus.Menu.Page?.Index})";
            Run(menus, 30);
            Shot(menus, "online_live_results_license");
            menus.Recomp.OnCall(menus.Menu, 2592, inPause: false); // back
            if (!RunUntil(menus, () => menus.Menu.Page?.Index == MultiplayerMenu.ResultsPage && menus.Menu.PendingPage == -1, 10))
                return $"back from the license didn't return to RESULTS (page {menus.Menu.Page?.Index})";
            // ADD FRIEND on RESULTS: the host's row has the button, this device's own row none; pressing it sends the host a
            // friend request (the host's roster has it incoming) and the button says "request sent"
            if (!menus.Recomp.ResultsFriendShown(menus.Menu, 1) || menus.Recomp.ResultsFriendShown(menus.Menu, 0))
                return $"RESULTS' ADD FRIEND buttons aren't on the host's row alone (host {menus.Recomp.ResultsFriendShown(menus.Menu, 1)}, own {menus.Recomp.ResultsFriendShown(menus.Menu, 0)})";
            menus.Recomp.OnCall(menus.Menu, 2850 + 1, inPause: false);
            RequestInfo? asked = null;
            if (!RunUntil(menus, () =>
            {
                RosterMsg roster = Wait(host.Client.RequestAsync<RosterMsg>(new RosterReq()));
                asked = roster.Requests.FirstOrDefault(q => q.Incoming && q.Kind == LinkKind.Friend);
                return asked != null && menus.Recomp.ResultsFriendLabel(1) == "request sent";
            }, 10))
                return $"RESULTS' ADD FRIEND didn't send the host a friend request (host's request {asked?.Player.Name ?? "none"}, button {menus.Recomp.ResultsFriendLabel(1)})";
            menus.Popup?.Close(); // (its "sent" notice: the shot shows the button's look)
            Run(menus, 30);
            Shot(menus, "online_live_results_friend");
            Console.WriteLine($"  RESULTS: ADD FRIEND -> the host has {asked!.Player.Name}'s request; the button says request sent");
            // what the other player does while RESULTS stays open shows on the button by itself (owner's two phones 2026-12-27: their
            // request drew no ring, the kept match's friend pushes were dropped; a request taken back has no push: the slow refresh)
            string meCode = asked.Player.Code;
            foreach ((string did, OnlineMsg req, string label) in new (string, OnlineMsg, string)[]
            {
                ("accepts", new AnswerReq { Code = meCode, Kind = LinkKind.Friend, Accept = true }, "friends"),
                ("removes this player", new RemoveReq { Code = meCode, Kind = LinkKind.Friend }, "add friend"),
                ("asks", new AddReq { Code = meCode, Kind = LinkKind.Friend }, "accept friend"),
                ("takes it back", new RemoveReq { Code = meCode, Kind = LinkKind.Friend }, "add friend"),
            })
            {
                Wait(host.Client.RequestAsync<OkMsg>(req));
                if (!RunUntil(menus, () => menus.Recomp.ResultsFriendLabel(1) == label, 14))
                    return $"RESULTS' button didn't follow the host ({did}): it says {menus.Recomp.ResultsFriendLabel(1)}, not {label}";
                Console.WriteLine($"  RESULTS open, the host {did}: the button says {label}");
            }
            menus.Recomp.OnCall(menus.Menu, 2850 + 1, inPause: false); // (asked again, as the steps after this had it)
            if (!RunUntil(menus, () => menus.Recomp.ResultsFriendLabel(1) == "request sent", 10))
                return $"RESULTS' ADD FRIEND didn't ask again (button {menus.Recomp.ResultsFriendLabel(1)})";
            menus.Popup?.Close();
            HunterLicense l = menus.Multiplayer.License;
            if (l.OnlineMatches != 1 || l.WifiWins != 1) return $"RESULTS didn't count a Wi-Fi win ({l.WifiWins} of {l.OnlineMatches} wi-fi, {l.LocalMatches} wireless)";
            // (server 0.7.0+, T3: head to head is the server's, from the host's report; this PC host's faked RESULTS sends none, so
            // the license shows no record. The counted case: -onlinerecordtest)
            var h = menus.Recomp.OnlineHeadToHead(hostCode);
            // (a served game: the match host reports the match it played with nobody at the controls, a tie, once that's over)
            bool asReported = !serverRecords ? h is { Rounds: 1, Victories: 1, Last: RecompMenus.HeadToHead.Victory }
                : h == null || host.Served && h is { Rounds: 1, Victories: 0 };
            if (!asReported)
                return $"head to head against the host isn't {(serverRecords ? "the server's (none, or a served game's tie)" : "1 round, 1 victory")} ({h})";
            Console.WriteLine($"  RESULTS: wi-fi {l.WifiWins} of {l.OnlineMatches}; head to head vs the host {h}");
            menus.Multiplayer.OnCall(menus.Menu, new MenuAction(), 196, -1); // PLAY AGAIN
            (_, int lobby) = RecompMenus.OnlineCreatePages;
            if (!RunUntil(menus, () => menus.Menu.Page?.Index == lobby && menus.Recomp.OnlineInLobby && menus.Menu.PendingPage == -1, 10))
                return $"RESULTS' PLAY AGAIN didn't go back to the game's lobby (page {menus.Menu.Page?.Index})";
            host.BackToLobby();
            // (served: this test left the match early, but the server's match host plays it to the end and takes no START until
            // it's back in its lobby, which its next LOBBY says)
            if (host.Served && !RunUntil(menus, () => !ReferenceEquals(host.Net.Lobby, lastLobby), 40))
                return "the server's match host never came back to its lobby after the match";
            if (!RunUntil(menus, () =>
            {
                host.Net.LobbyTick(true);
                return host.Net.NotBack().Count == 0;
            }, 10))
                return "the host never saw the menus back in the lobby (their LOOK)";
            Run(menus, 60);
            Shot(menus, "online_live_rematch_joiner");
            int starts = requests.Count(r => r.Kind == FrontendRequestKind.StartMatch);
            host.Start();
            if (!RunUntil(menus, () => requests.Count(r => r.Kind == FrontendRequestKind.StartMatch) > starts, 15))
                return "the menus didn't play the rematch after the host's START";
            Console.WriteLine("  rematch: PLAY AGAIN -> the same lobby -> the host's START -> the menus play it");
            MatchResults.Last = null;
            _ = hub;
            return null;
        }

        // the test's hunters off the server (0.2.0+: delete_profile; an older one keeps them): the PC ones by their keys, the
        // menus' by the key in its profile folder (its license name: logging in with another would rename it)
        private static void DeleteTestProfiles(Uri uri, string? menusDir, params (OnlineIdentity Id, string Name)[] pcs)
        {
            var all = pcs.ToList();
            if (menusDir != null && OnlineIdentity.Load(menusDir) is OnlineIdentity menus) all.Add((menus, OnlineNames.Default));
            int deleted = 0;
            foreach ((OnlineIdentity id, string name) in all)
            {
                try
                {
                    OnlineClient c = Wait(OnlineClient.ConnectAsync(uri, id, name, "onlinetests"));
                    if (c.ServerAtLeast(DeleteProfileReq.SinceServer))
                    {
                        Wait(c.RequestAsync<OkMsg>(new DeleteProfileReq()));
                        deleted++;
                    }
                    Wait(c.DisposeAsync().AsTask().ContinueWith(_ => 0));
                }
                catch (Exception ex) when (ex is OnlineException or System.Net.WebSockets.WebSocketException or IOException
                    or InvalidOperationException)
                {
                    Console.WriteLine($"  cleanup: {name}: {ex.Message}");
                }
            }
            Console.WriteLine(deleted > 0 ? $"  cleanup: {deleted} test hunter(s) deleted from the server" : "  cleanup: the server keeps test hunters (before 0.2.0)");
        }

        // the menus keep ticking while a PC client waits for a push
        private static bool RunUntilEvent(FrontendSession s, OnlineClient c, Func<OnlineMsg, bool> match, int seconds)
        {
            bool seen = false;
            return RunUntil(s, () =>
            {
                while (!seen && c.Events.TryDequeue(out OnlineMsg? ev)) seen = match(ev);
                return seen;
            }, seconds);
        }

        public static void Test(string[] args)
        {
            if (!ToolPaths.UseDesktopExtraction()) return;
            Dictionary<string, string> a = Args(args);
            s_cardDrop = a.GetValueOrDefault("carddrop") == "1";
            var uri = ToolServer.Of(a);
            if (a.ContainsKey("server")) RecompMenus.OnlineServerOverride = uri.ToString(); // (the menus too, not just the PC host)
            Console.WriteLine($"onlinemenutest: {uri}, version {OnlineMatch.VersionKey(RomKey)}");
            if (a.TryGetValue("outsider", out string? outsiderSync))
            {
                Outsider(uri, outsiderSync);
                return;
            }
            string? sync = a.GetValueOrDefault("sync"); // (handover=1 sync=<dir> arena=<an Echoes room>: see Outsider)
            if (sync != null) OnlineMatchTool.UseImports(); // (SECONDHUNT_IMPORTS: the Echoes arenas as the server has them)
            // the host: its own key, a 2-player public game
            OnlineIdentity hostId = OnlineIdentity.Create();
            OnlineClient hostClient = Wait(OnlineClient.ConnectAsync(uri, hostId, "PCHOST", "onlinemenutest"));
            MatchSettings template = MatchSettings.Quick(GameMode.Battle, (MatchArenas.Find(a.GetValueOrDefault("arena", "Combat Hall"))?.Name ?? "Combat Hall"), Hunter.Kanden, 0);
            template.Players[0].Nickname = "PCHOST";
            // (a served game's match host plays the match for real, to its time limit: AfterOnlineMatch waits for its end)
            template.TimeLimitSeconds = a.GetValueOrDefault("handover") == "2" ? 30 : 10;
            // (sync=: a third seat, so the server lists the lobby to the outsider while the owner and the menus are both in it)
            OnlineMatch host = Wait(OnlineMatch.HostAsync(hostClient, uri, template, RomKey, sync != null ? 3 : 2));
            Console.WriteLine($"  host {hostClient.Me} opened game {host.Game.Id}");
            string? fail = null;
            var requests = new List<FrontendRequest>();
            string dir = Path.Combine(Path.GetTempPath(), "online-menu-test-" + Guid.NewGuid().ToString("N")[..6]);
            FrontendSession s = Session(dir);
            s.Request = r => requests.Add(r);
            try
            {
                (int hub, int browse, int detail) = RecompMenus.OnlinePages;
                s.Recomp.OpenOnline(s.Menu);
                if (!RunUntil(s, () => s.Recomp.OnlineConnected && s.Recomp.OnlineGames.Any(g => g.Id == host.Game.Id), 20))
                {
                    fail = "the menus didn't connect or didn't list the host's game";
                    return;
                }
                Run(s, 30);
                Shot(s, "online_live_hub");
                s.Menu.GoTo(browse);
                if (!RunUntil(s, () => s.Menu.Page?.Index == browse && s.Recomp.OnlineShownIndex(host.Game.Id) >= 0, 10))
                {
                    fail = "BROWSE didn't show the host's game";
                    return;
                }
                Run(s, 60);
                Shot(s, "online_live_browse");
                int at = s.Recomp.OnlineShownIndex(host.Game.Id);
                for (int i = 0; i < at % 3; i++)
                {
                    s.Navigate(0, -1);
                    Run(s, 6);
                }
                for (int i = 0; i < at / 3; i++)
                {
                    s.Press(MenuKeys.R);
                    Run(s, 6);
                }
                s.Press(MenuKeys.A); // the row -> its details
                if (!RunUntil(s, () => s.Menu.Page?.Index == detail, 5))
                {
                    fail = "the row didn't open the game's details";
                    return;
                }
                Run(s, 60);
                Shot(s, "online_live_detail");
                s.Press(MenuKeys.A); // JOIN (focused as the page comes in): SELECT HUNTER first
                if (!RunUntil(s, () => s.Menu.Page?.Index == MultiplayerMenu.HunterPage && s.Menu.PendingPage == -1, 5))
                {
                    fail = $"JOIN didn't ask for a hunter first (page {s.Menu.Page?.Index})";
                    return;
                }
                Run(s, 30);
                Shot(s, "online_live_join_hunter");
                s.Multiplayer.OnCall(s.Menu, new MenuAction(), 133, -1); // Kanden (a new license has Samus, Kanden, Spire)
                if (!RunUntil(s, () => host.Net.Joined >= 1, 20))
                {
                    fail = $"the host never saw the joiner ({host.Net.Status})";
                    return;
                }
                Console.WriteLine($"  host: {host.Net.Joined} joined ({host.Net.Status}); the menus wait for START");
                Run(s, 60);
                Shot(s, "online_live_waiting");
                if (a.GetValueOrDefault("handover") == "2")
                {
                    // as live RVNZ56: a match first; the owner leaves after it; the menus come back on RESULTS, PLAY AGAIN, then edit
                    host.Start();
                    if (!RunUntil(s, () => requests.Any(r => r.Kind == FrontendRequestKind.StartMatch), 15)) { fail = "handover=2: the match didn't start"; return; }
                    Console.WriteLine("  handover=2: the match runs (30 s on the match host)");
                    host.EndMatch();
                    OnlineMatch.Current?.EndMatch();
                    MatchResults.Last = new MatchResults { Mode = GameMode.Battle, LocalSeat = 1, Rows = Array.Empty<MatchResults.Player>() };
                    Console.WriteLine($"  handover: the PC owner of {host.Game.Id} leaves after the match");
                    host.Dispose();
                    Thread.Sleep(40000); // (the match host's match is over; its lobby is back)
                    FrontendSession menus = Session(dir);
                    menus.Request = r => requests.Add(r);
                    menus.Start(FrontendSession.ReturnPage());
                    if (!RunUntil(menus, () => menus.Menu.Page?.Index == MultiplayerMenu.ResultsPage && menus.Menu.PendingPage == -1, 10)) { fail = $"handover=2: no RESULTS (page {menus.Menu.Page?.Index})"; return; }
                    Run(menus, 60);
                    menus.Multiplayer.OnCall(menus.Menu, new MenuAction(), 196, -1); // PLAY AGAIN
                    (_, int lobbyA) = RecompMenus.OnlineCreatePages;
                    if (!RunUntil(menus, () => menus.Menu.Page?.Index == lobbyA && menus.Menu.PendingPage == -1, 10)) { fail = $"handover=2: PLAY AGAIN didn't reach the lobby (page {menus.Menu.Page?.Index})"; return; }
                    if (!RunUntil(menus, () => menus.Recomp.OnlineRunner is OnlineMatch r && r.Net.IsOwner && r.Net.OwnerLobby() != null, 20))
                    { fail = "handover=2: the menus never owned the lobby after PLAY AGAIN"; return; }
                    OnlineMatch mine = menus.Recomp.OnlineRunner!;
                    Run(menus, 120);
                    Shot(menus, "online_live_handover2_lobby");
                    Console.WriteLine($"  handover=2: the menus own {mine.Game.Id} (card {mine.Game.Info.Mode} in {mine.Game.Info.Arena}, lobby {mine.Net.Settings?.Mode})");
                    fail = RulesOnlyEdit(menus, mine, lobbyA);
                    if (fail == null) Console.WriteLine("PASS onlinemenutest handover=2: after a match the owner left, PLAY AGAIN, the menus' rules edit reached the match and the card");
                    return;
                }
                if (a.GetValueOrDefault("handover") == "1")
                {
                    if (sync != null && (fail = SyncBefore(s, host, sync)) != null) return;
                    fail = Handover(s, host);
                    if (fail == null && sync != null) fail = SyncAfter(s, sync);
                    if (fail == null) Console.WriteLine("PASS onlinemenutest handover=1: the owner left, the menus own the lobby, their rules edit reached the match and the server's card");
                    return;
                }
                if (a.GetValueOrDefault("leave") == "1")
                {
                    (_, int lobbyP) = RecompMenus.OnlineCreatePages;
                    fail = LeaveAsks(s, lobbyP, "guest", () => host.Net.Joined >= 1);
                    if (fail != null) return;
                    // YES leaves: the hub, and the host sees the seat go
                    s.Press(MenuKeys.B);
                    Run(s, 20);
                    Yes(s);
                    if (!RunUntil(s, () => s.Menu.Page?.Index == hub && host.Net.Joined == 0, 10))
                        fail = $"leave (guest): YES didn't leave (page {s.Menu.Page?.Index}, host sees {host.Net.Joined} joined)";
                    else Console.WriteLine("  leave (guest): YES -> the hub; the host's seat freed");
                    if (fail == null) Console.WriteLine("PASS onlinemenutest leave=1: the guest's B / LEAVE ask, NO stays, YES leaves");
                    return;
                }
                host.Start();
                if (!RunUntil(s, () => requests.Any(r => r.Kind == FrontendRequestKind.StartMatch), 15))
                {
                    fail = "the menus didn't start the match after the host's START";
                    return;
                }
                FrontendRequest start = requests.First(r => r.Kind == FrontendRequestKind.StartMatch);
                Dictionary<string, string> launch = MatchSetupText.LaunchArgs(start.Arg!);
                OnlineMatch? joined = OnlineMatch.Current;
                Console.WriteLine($"  StartMatch: {start.Arg}");
                Console.WriteLine($"  launch: {string.Join(" ", launch.Select(p => $"--es {p.Key} {p.Value}"))}");
                if (launch.GetValueOrDefault("net") != "online" || launch.GetValueOrDefault("menu") != "1")
                    fail = "the launch isn't an online match from the menus";
                else if (joined?.Net.Settings is not MatchSettings js || js.LocalSeat != 1 || js.Players.Count != 2)
                    fail = $"OnlineMatch.Current isn't the joined 2-player match as seat 1 ({joined?.Net.Settings?.LocalSeat})";
                else if (js.Players[1].Hunter != Hunter.Kanden)
                    fail = $"the joiner's seat isn't the hunter picked on SELECT HUNTER ({js.Players[1].Hunter}, picked Kanden)";
                if (fail == null) fail = AfterOnlineMatch(dir, hub, hostClient.Me!.Code, host, requests,
                    hostClient.ServerAtLeast(MatchResultReq.SinceServer));
            }
            catch (Exception ex)
            {
                fail = "it crashed: " + ex.Message; // (else the line below said PASS)
                throw;
            }
            finally
            {
                OnlineMatch.Current?.Dispose();
                host.Dispose();
                Thread.Sleep(500);
                DeleteTestProfiles(uri, dir, (hostId, "PCHOST"));
                Console.WriteLine(fail == null ? "PASS onlinemenutest: BROWSE -> details -> JOIN -> SELECT HUNTER -> seat -> host START -> the menus play it (net=online) -> RESULTS -> PLAY AGAIN -> rematch"
                    : "FAIL onlinemenutest: " + fail);
            }
        }

        // handover=1 (2026-12-10, live RVNZ56): the PC owns a served game, the menus joined it; the PC leaves, the server passes
        // the lobby to the menus, and their EDIT RULES changes the match host's lobby and the server's card alike
        private static string? Handover(FrontendSession s, OnlineMatch owner)
        {
            if (!owner.Served || !owner.Net.IsOwner || owner.Net.IsHost)
                return "handover=1 needs a served game the PC owns (a local server with --matchhost)";
            (_, int lobbyP) = RecompMenus.OnlineCreatePages;
            Console.WriteLine($"  handover: the PC owner of {owner.Game.Id} leaves ({owner.Game.Info.Mode} in {owner.Game.Info.Arena})");
            owner.Dispose();
            if (!RunUntil(s, () => s.Recomp.OnlineRunner is OnlineMatch r && r.Net.IsOwner && r.Net.OwnerLobby() != null, 15))
                return $"handover: the menus never owned the lobby (runner {s.Recomp.OnlineRunner?.Game.Id ?? "none"})";
            OnlineMatch mine = s.Recomp.OnlineRunner!;
            Run(s, 60);
            Shot(s, "online_live_handover_lobby");
            Console.WriteLine($"  handover: the menus own {mine.Game.Id} (card host {mine.Game.Host.Name}, {mine.Game.Info.Mode} in {mine.Game.Info.Arena})");
            return RulesOnlyEdit(s, mine, lobbyP);
        }

        // handover=1 sync=<dir> arena=<an Echoes room> + a second process outsider=<dir> (issue log 0.7.0 walk 10, 2026-12-22):
        // the lobby starts in an Echoes arena; a device WITHOUT the Echoes import looks at it from outside; the owner leaves,
        // the menus own the lobby and their edit moves it to another mode and a retail arena; the outsider's card says so and
        // its JOIN gives it a seat (live RVNZ56: the card kept the old arena and that player couldn't join). The two
        // processes meet through files in <dir>: game (id, arena), blocked, after (mode, arena), picked, joined
        private static string? SyncBefore(FrontendSession s, OnlineMatch owner, string sync)
        {
            if (!ExtraArenas.IsExtra(owner.Game.Info.Arena)) return $"sync= needs arena=<an Echoes room> (the lobby is in {owner.Game.Info.Arena})";
            Directory.CreateDirectory(sync);
            foreach (string old in new[] { "game", "blocked", "after", "picked", "joined" }) File.Delete(Path.Combine(sync, old));
            SyncWrite(sync, "game", owner.Game.Id, owner.Game.Info.Arena);
            Console.WriteLine($"  sync: {owner.Game.Id} ({owner.Game.Info.Mode} in {owner.Game.Info.Arena}) waits for the outsider's look from outside");
            if (!RunUntil(s, () => File.Exists(Path.Combine(sync, "blocked")), 180)) return "sync: no outsider said the lobby was closed to it (run outsider=<dir> beside this)";
            Console.WriteLine("  sync: the outsider doesn't list the lobby while it is in the Echoes arena");
            return null;
        }

        private static string? SyncAfter(FrontendSession s, string sync)
        {
            if (s.Recomp.OnlineRunner is not OnlineMatch mine || mine.Net.Settings is not MatchSettings lobby) return "sync: the menus don't own a lobby after the edit";
            if (ExtraArenas.IsExtra(lobby.Arena)) return $"sync: the edit left the lobby in an extra arena ({lobby.Arena}): nothing for a device without the import to join";
            SyncWrite(sync, "after", lobby.Mode.ToString(), lobby.Arena); // (the lobby's own word, not its copy of the card)
            Console.WriteLine($"  sync: the lobby is {lobby.Mode} in {lobby.Arena}; waiting for the outsider's JOIN");
            if (!RunUntil(s, () => mine.Net.Joined >= 1, 180)) return $"sync: the outsider never got a seat ({mine.Net.Status})";
            Run(s, 60);
            Shot(s, "online_live_sync_lobby");
            Console.WriteLine($"  sync: the match host seats the outsider ({mine.Net.Joined} joined; {mine.Net.Status})");
            SyncWrite(sync, "joined", mine.Game.Id);
            Run(s, 180); // (the outsider reads it and leaves)
            return null;
        }

        private static void SyncWrite(string sync, string name, params string[] lines)
        {
            string tmp = Path.Combine(sync, name + ".tmp");
            File.WriteAllLines(tmp, lines);
            File.Move(tmp, Path.Combine(sync, name), overwrite: true);
        }

        // outsider=<dir>: this process is a public app with no imports (a public build counts only the in-app import's
        // folders, EchoesArena.RegisterIfChanged, and this one's folder is new), so it has none of the Echoes arenas
        private static void Outsider(Uri uri, string sync)
        {
            MphRecomp.Config.RecompSettings.PublicBuild = true;
            string dir = Path.Combine(Path.GetTempPath(), "online-menu-test-" + Guid.NewGuid().ToString("N")[..6]);
            Directory.CreateDirectory(dir);
            MphRecomp.Arenas.EchoesArena.ImportRoot = dir;
            FrontendSession s = Session(dir);
            string? fail = null;
            try
            {
                fail = OutsiderRun(s, sync);
            }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or IndexOutOfRangeException)
            {
                fail = ex.Message;
            }
            finally
            {
                OnlineMatch.Current?.Dispose();
                Thread.Sleep(500);
                DeleteTestProfiles(uri, dir);
                Console.WriteLine(fail == null ? "PASS onlinemenutest outsider: without the Echoes import the lobby isn't listed while it is in an Echoes arena; "
                    + "after the new owner's edit the card says the lobby's mode and retail arena, BROWSE lists it and JOIN gives a seat"
                    : "FAIL onlinemenutest outsider: " + fail);
            }
        }

        private static string? OutsiderRun(FrontendSession s, string sync)
        {
            string File_(string name) => Path.Combine(sync, name);
            var clock = Stopwatch.StartNew();
            while (!File.Exists(File_("game")) && clock.Elapsed.TotalSeconds < 180) Thread.Sleep(200);
            if (!File.Exists(File_("game"))) return $"no lobby to look at (start handover=1 sync={sync} arena=<an Echoes room> beside this)";
            string[] game = File.ReadAllLines(File_("game"));
            string id = game[0], echoes = game[1];
            static string Cut(string arena) => arena.Length > 32 ? arena[..32] : arena; // (HubGames.Cut: the card's texts)
            int owned = ExtraArenas.Owned().Count;
            if (owned > 0 || ExtraArenas.CanJoin(echoes)) return $"this process has extra arenas ({owned}; can join {echoes}: {ExtraArenas.CanJoin(echoes)}): it isn't a device without the import";
            Console.WriteLine($"  outsider: a public build with 0 extra arenas; game {id} is in {echoes}");
            (int hub, int browse, int detail) = RecompMenus.OnlinePages;
            (_, int lobby) = RecompMenus.OnlineCreatePages;
            s.Recomp.OpenOnline(s.Menu);
            GameCard? Card() => s.Recomp.OnlineGames.FirstOrDefault(c => c.Id == id);
            if (!RunUntil(s, () => s.Recomp.OnlineConnected && Card() != null, 30)) return "the menus didn't connect, or the server's list doesn't have the lobby";
            GameInfo before = Card()!.Info;
            if (before.Arena != Cut(echoes)) return $"the card says {before.Arena} before the edit, the lobby {echoes}";
            s.Menu.GoTo(browse);
            if (!RunUntil(s, () => s.Menu.Page?.Index == browse && s.Menu.PendingPage == -1, 10)) return $"BROWSE didn't open (page {s.Menu.Page?.Index})";
            Run(s, 90);
            Shot(s, "online_outsider_before");
            if (s.Recomp.OnlineShownIndex(id) >= 0) return $"BROWSE lists the {before.Arena} game on a device without that arena";
            Console.WriteLine($"  outsider: the card says {before.Mode} in {before.Arena}; BROWSE doesn't list it (an arena this device lacks)");
            SyncWrite(sync, "blocked", id);
            // the owner leaves, the new owner edits: the list (read again every 10 s) brings the card as the server has it now
            s.Menu.GoTo(hub);
            if (!RunUntil(s, () => File.Exists(File_("after")), 240)) return "the lobby's process never said what it changed to";
            string[] want = File.ReadAllLines(File_("after"));
            if (!RunUntil(s, () => Card() is GameCard c && c.Info.Mode == want[0] && c.Info.Arena == Cut(want[1]), 45))
                return $"the card says {Card()?.Info.Mode ?? "nothing"} in {Card()?.Info.Arena ?? "(no card)"}; the lobby is {want[0]} in {want[1]}";
            GameInfo now = Card()!.Info;
            if (now.Mode == before.Mode || now.Arena == before.Arena) return $"the edit changed nothing to tell apart ({before.Mode} in {before.Arena} -> {now.Mode} in {now.Arena})";
            Console.WriteLine($"  outsider: the card now says {now.Mode} in {now.Arena} (rules {now.Rules}), as the lobby does");
            s.Menu.GoTo(browse);
            if (!RunUntil(s, () => s.Menu.Page?.Index == browse && s.Recomp.OnlineShownIndex(id) >= 0, 15)) return $"BROWSE doesn't list the {now.Arena} game";
            Run(s, 60);
            Shot(s, "online_outsider_after");
            int at = s.Recomp.OnlineShownIndex(id);
            for (int i = 0; i < at % 3; i++)
            {
                s.Navigate(0, -1);
                Run(s, 6);
            }
            for (int i = 0; i < at / 3; i++)
            {
                s.Press(MenuKeys.R);
                Run(s, 6);
            }
            s.Press(MenuKeys.A); // the row -> its details
            if (!RunUntil(s, () => s.Menu.Page?.Index == detail, 5)) return "the row didn't open the game's details";
            Run(s, 60);
            Shot(s, "online_outsider_detail");
            s.Press(MenuKeys.A); // JOIN: SELECT HUNTER first
            if (!RunUntil(s, () => s.Menu.Page?.Index == MultiplayerMenu.HunterPage && s.Menu.PendingPage == -1, 5))
                return $"JOIN didn't go on to SELECT HUNTER (page {s.Menu.Page?.Index}{(s.Popup?.IsOpen == true ? ", a popup is up" : "")})";
            Run(s, 30);
            s.Multiplayer.OnCall(s.Menu, new MenuAction(), 132, -1); // Samus
            if (!RunUntil(s, () => s.Menu.Page?.Index == lobby && s.Menu.PendingPage == -1, 20)) return $"the pick didn't reach the lobby (page {s.Menu.Page?.Index})";
            SyncWrite(sync, "picked", id);
            if (!RunUntil(s, () => File.Exists(File_("joined")), 60)) return "the lobby's match host never counted this device as joined";
            Run(s, 60);
            Shot(s, "online_outsider_lobby");
            Console.WriteLine($"  outsider: in the lobby of {id} (page {s.Menu.Page?.Index}); the match host seats it");
            return null;
        }

        public static void Host(string[] args)
        {
            if (!ToolPaths.UseDesktopExtraction()) return;
            Dictionary<string, string> a = Args(args);
            var uri = ToolServer.Of(a);
            int joiners = int.Parse(a.GetValueOrDefault("joiners", "1"));
            int bots = int.Parse(a.GetValueOrDefault("bots", "1"));
            float time = float.Parse(a.GetValueOrDefault("time", "120"), System.Globalization.CultureInfo.InvariantCulture);
            int wait = int.Parse(a.GetValueOrDefault("wait", "900"));
            GameMode mode = Enum.Parse<GameMode>(a.GetValueOrDefault("mode", "Battle").Replace(" ", ""), ignoreCase: true);
            RoomMetadata arena = MatchArenas.Find(a.GetValueOrDefault("arena", "Combat Hall")) ?? throw new ArgumentException("no such arena");
            MatchSettings template = MatchSettings.Quick(mode, arena.Name, Hunter.Kanden, bots);
            template.Players[0].Nickname = "PC host";
            template.TimeLimitSeconds = time;
            OnlineClient client = Wait(OnlineClient.ConnectAsync(uri, OnlineIdentity.LoadOrCreate(Path.Combine(OutDir(), "pchost")), "PCHOST",
                "onlinehost"));
            OnlineMatch match = Wait(OnlineMatch.HostAsync(client, uri, template, RomKey, 1 + bots + joiners));
            Console.WriteLine($"onlinehost: {client.Me} hosts game {match.Game.Id} ({mode} in {arena.Name}, version "
                + $"{OnlineMatch.VersionKey(RomKey)}); waiting up to {wait} s for {joiners} joiner(s)");
            try
            {
                var clock = Stopwatch.StartNew();
                int seen = 0;
                while (match.Net.Joined < joiners && clock.Elapsed.TotalSeconds < wait)
                {
                    if (match.Net.Joined != seen) Console.WriteLine($"  {seen = match.Net.Joined} joined ({match.Net.Status})");
                    Thread.Sleep(50);
                }
                if (match.Net.Joined < joiners)
                {
                    Console.WriteLine("onlinehost: nobody joined in time");
                    return;
                }
                Console.WriteLine($"  {match.Net.Joined} joined; START in 3 s");
                Thread.Sleep(3000);
                match.Start();
                MatchSettings settings = match.Net.Settings!;
                Console.WriteLine("  seats " + string.Join(", ", settings.Players.Select((p, i) => $"{i}:{p.Hunter}{(p.Bot ? " bot" : p.Remote ? " " + p.Nickname : " local")}")));
                CampaignHost host = CampaignHost.StartMatch(settings);
                var driver = new MatchNetDriver(match.Net, host);
                var real = Stopwatch.StartNew();
                long frames = 0;
                while (!host.Ended && real.Elapsed.TotalSeconds < time + 20)
                {
                    long due = (long)(real.Elapsed.TotalSeconds * 60);
                    while (frames < due && !host.Ended)
                    {
                        driver.Step(new CampaignInput { SelectWeapon = BeamType.None });
                        frames++;
                    }
                    Thread.Sleep(1);
                }
                Console.WriteLine($"onlinehost: match over after {frames} frames ({driver.StatusLine()})");
                Console.WriteLine(MatchStatus.Scoreboard());
                host.Dispose();
            }
            finally
            {
                match.Dispose();
                Thread.Sleep(500);
            }
        }
    }
}
