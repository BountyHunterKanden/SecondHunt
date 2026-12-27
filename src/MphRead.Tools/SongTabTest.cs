using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using MphRecomp.Frontend;
using MphRecomp.PrimeMusic;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace MphRead
{
    // -songtabtest [png folder]: MATCH MUSIC / MENU MUSIC's PLAYLIST / ALL tabs (owner 2026-12-10: "for the match music
    // and menu music setting rows, there should not be the playlist and all button next to it. what i wanted was tabs
    // you could switch between when you clicked that row ... playlist is the default tab shown. it shows the songs you
    // selected in the picker, just like it already does. the all tab shows all songs for you to pick from, regardless of
    // your playlist"). Headless, HUNTERS songs (no import needed), one area off in both playlists:
    // - SOUND's two rows are 0.6.2's again (A opens the picker; no arrows, no RESET / tab cell);
    // - the picker opens on PLAYLIST with the tabs on its first line (the columns' names hidden), each chip drawn over
    //   its own tap; PLAYLIST leaves the area out, ALL lists it; a tap on the drawn chip, L2 and R2 switch; a song picked
    //   from ALL is saved; the picker opens on PLAYLIST again; MENU MUSIC's tab is its own;
    // - an empty PLAYLIST page keeps its tabs (to switch back); SONG LIST has no tabs;
    // - the lobby MUSIC row is 0.6.2's again: no chips, its arrows go through the playlist.
    // With a folder: pictures of the picker on each tab there.
    internal static class SongTabTest
    {
        const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static;
        const int RowNext = 1100, RowTabPrev = 1026, RowTabNext = 1027;

        public static void Run(string[] args)
        {
            if (!ToolPaths.UseDesktopExtraction()) return;
            RecompMenus.OnlineNoticeSkipped = true;
            string? pictures = args.Length >= 2 ? args[1] : null;
            string dir = Path.Combine(Path.GetTempPath(), "song-tab-test");
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.CreateDirectory(dir);
            try
            {
                File.WriteAllText(Path.Combine(dir, "recomp_settings.json"), "{\"MusicPicker\": true}");
                FrontendSession s = FrontendSession.Load(Paths.FileSystem, settingsPath: Path.Combine(dir, "recomp_settings.json"));
                s.Request = _ => { };
                RecompMenus r = s.Recomp;
                Type t = typeof(RecompMenus);
                object? Get(object o, string name) => o.GetType().GetField(name, Any)!.GetValue(o);
                void Call(string name, params object[] a) => t.GetMethod(name, Any)!.Invoke(r, a);
                t.GetField("_stepMenu", Any)!.SetValue(r, s.Menu);
                Type pickType = t.GetField("_songPick", Any)!.FieldType;
                void Mode(string pick) => t.GetField("_songPick", Any)!.SetValue(r, Enum.Parse(pickType, pick));
                var settings = (MphRecomp.Config.RecompSettings)Get(r, "_settings")!;
                int fails = 0;
                void Expect(bool ok, string what)
                {
                    if (!ok) fails++;
                    Console.WriteLine($"  {(ok ? "ok  " : "FAIL")} {what}");
                }
                void Settle(int page)
                {
                    for (int f = 0; f < 600 && (s.Menu.Page?.Index != page || s.Menu.PendingPage != -1); f++) s.Tick();
                    for (int f = 0; f < 10; f++) s.Tick();
                }
                (float X, float Y)? Drawn(int item)
                {
                    var tris = new List<WidgetTri>();
                    s.Menu.Collect(tris);
                    r.DrawOptions(s.Menu, tris);
                    var mine = tris.Where(x => x.Item == item).SelectMany(x => new[] { x.A, x.B, x.C }).ToList();
                    if (mine.Count == 0) return null;
                    return ((mine.Min(v => v.X) + mine.Max(v => v.X)) / 2, (mine.Min(v => v.Y) + mine.Max(v => v.Y)) / 2);
                }
                void Tap((float X, float Y) at)
                {
                    s.Menu.Touch(at.X, at.Y + 192); // (drawn y is the touch rects' y - 192: MenuEngine.ItemRect)
                    for (int f = 0; f < 10; f++) s.Tick();
                }

                // one HUNTERS area off in both playlists
                string area = MusicCatalog.Categories("mph").First(a => HuntersMusic.All.Count(x => MusicCatalog.Of(x).Category == a) >= 2);
                List<string> off = MusicCatalog.Ids("mph", area).ToList();
                settings.HiddenSongs.AddRange(off);
                settings.MenuHiddenSongs().AddRange(off);
                Console.WriteLine($"  area '{area}' off in both playlists ({off.Count} songs)");

                object filterRows = Get(r, "_songFilterRows")!, gameRows = Get(r, "_songGameRows")!, areaRows = Get(r, "_songAreaRows")!;
                int Page(object rows) => (int)Get(rows, "Page")!;
                int[] Taps(object rows) => (int[])Get(rows, "TabTap")!;
                int TabAt(object rows) => ((Func<int>)Get(rows, "TabAt")!)();
                List<string> Labels(object rows) => ((IList)Get(rows, "Rows")!).Cast<object>().Select(m => ((string)Get(m, "Label")!).Replace('\n', ' ')).ToList();
                string areaLabel = Labels(gameRows).FirstOrDefault() ?? ""; // (filled below)

                // SOUND's rows: 0.6.2's action rows
                var rows = (IList)t.GetMethod("MusicSettingRows", Any)!.Invoke(r, null)!;
                object Row(string label) => rows.Cast<object>().First(m => (string)Get(m, "Label")! == label);
                foreach ((string label, bool menu) in new[] { ("match\nmusic", false), ("menu\nmusic", true) })
                {
                    string name = label.Replace('\n', ' ');
                    object row = Row(label);
                    Expect((bool)Get(row, "Action")! && Get(row, "Reset") == null && row.GetType().GetField("Open", Any) == null
                        && row.GetType().GetField("ResetText", Any) == null, $"{name}: an action row again (A opens the picker), no tab cell, no arrows");
                    string Choice() => menu ? settings.MenuMusic : settings.MatchMusic;

                    // A on the row: the picker, on PLAYLIST
                    if (menu) MusicLibrary.MenuAll = true; else MusicLibrary.MatchAll = true; // (left on ALL last time)
                    ((Action<int>)Get(row, "Step")!)(1);
                    Settle(Page(filterRows));
                    Expect(s.Menu.Page?.Index == Page(filterRows) && (string)Get(filterRows, "Title")! == (menu ? "MENU MUSIC" : "MATCH MUSIC"),
                        $"{name}: A opens the {(menu ? "MENU" : "MATCH")} MUSIC picker");
                    Expect(TabAt(filterRows) == 0, $"{name}: it opens on PLAYLIST (the default)");
                    int[] taps = Taps(filterRows);
                    Expect(taps.Length == 2 && taps.All(i => s.Menu.ItemState(i) != MenuState.Hidden)
                        && s.Menu.ItemState((int)Get(filterRows, "Head1")!) == MenuState.Hidden,
                        $"{name}: the PLAYLIST / ALL tabs on the first line, the columns' names hidden");
                    var c0 = Drawn(taps[0]);
                    var c1 = Drawn(taps[1]);
                    Expect(c0 != null && c1 != null, $"{name}: both tab chips drawn" + (c0 is { } d0 && c1 is { } d1 ? $" (x {d0.X:0.#} and {d1.X:0.#}, y {d0.Y:0.#})" : ""));

                    // HUNTERS on PLAYLIST: no row for the area
                    Call("OpenBrowseGame", "mph");
                    Settle(Page(gameRows));
                    areaLabel = (string)t.GetMethod("SongLabel", Any)!.Invoke(r, new object[] { area })!;
                    string al = areaLabel.Replace('\n', ' ');
                    Expect(TabAt(gameRows) == 0 && !Labels(gameRows).Contains(al), $"{name} PLAYLIST: HUNTERS has no '{area}' row");
                    // a tap on the drawn ALL chip
                    if (Drawn(Taps(gameRows)[1]) is { } all)
                    {
                        Tap(all);
                        Expect(TabAt(gameRows) == 1 && Labels(gameRows).Contains(al), $"{name}: a tap on the drawn ALL chip: ALL, '{area}' listed");
                    }
                    else Expect(false, $"{name}: the ALL chip drawn on the game page");
                    if (Drawn(Taps(gameRows)[0]) is { } pl)
                    {
                        Tap(pl);
                        Expect(TabAt(gameRows) == 0 && !Labels(gameRows).Contains(al), $"{name}: a tap on the drawn PLAYLIST chip: back, '{area}' gone");
                    }
                    else Expect(false, $"{name}: the PLAYLIST chip drawn on the game page");
                    r.OnCall(s.Menu, RowTabNext, false);
                    Expect(TabAt(gameRows) == 1 && Labels(gameRows).Contains(al), $"{name}: R2: ALL");
                    r.OnCall(s.Menu, RowTabPrev, false);
                    Expect(TabAt(gameRows) == 0, $"{name}: L2: PLAYLIST");
                    r.OnCall(s.Menu, RowTabNext, false);

                    // the area on ALL: its songs, one picked
                    Call("OpenBrowseArea", area);
                    Settle(Page(areaRows));
                    var list = (IList)Get(areaRows, "Rows")!;
                    int offset = (int)Get(areaRows, "Offset")!;
                    int slot = Enumerable.Range(0, list.Count - offset).First(i => !(bool)Get(list[offset + i]!, "Heading")!);
                    Expect(TabAt(areaRows) == 1 && list.Count - 1 == off.Count, $"{name} ALL: '{area}' lists its {list.Count - 1} songs");
                    r.OnCall(s.Menu, RowNext + slot, false);
                    for (int f = 0; f < 10; f++) s.Tick();
                    Expect(off.Contains(Choice()), $"{name}: a song not on the playlist picked from ALL ({Choice()})");

                    // an empty PLAYLIST page keeps its tabs
                    Call("OpenBrowseArea", area);
                    Settle(Page(areaRows));
                    r.OnCall(s.Menu, RowTabPrev, false);
                    for (int f = 0; f < 5; f++) s.Tick();
                    Expect(TabAt(areaRows) == 0 && Labels(areaRows).All(x => x == "") && Taps(areaRows).All(i => s.Menu.ItemState(i) != MenuState.Hidden)
                        && s.Menu.ItemState((int)Get(areaRows, "EmptyItem")!) != MenuState.Hidden,
                        $"{name}: '{area}' on PLAYLIST is empty: the empty text, the tabs still there");
                    r.OnCall(s.Menu, RowTabNext, false);
                    Expect(TabAt(areaRows) == 1 && ((IList)Get(areaRows, "Rows")!).Count - 1 == off.Count, $"{name}: and back to ALL from there");

                    // opened again: PLAYLIST
                    ((Action<int>)Get(row, "Step")!)(1);
                    Settle(Page(filterRows));
                    Expect(TabAt(filterRows) == 0, $"{name}: opened again, on PLAYLIST");
                    if (!menu)
                    {
                        MusicLibrary.MatchAll = true;
                        Mode("Menu");
                        Expect(TabAt(filterRows) == 0, "MENU MUSIC's tab is its own (MATCH MUSIC's ALL doesn't move it)");
                        MusicLibrary.MatchAll = false;
                    }
                }
                Expect(off.Contains(settings.MatchMusic) && off.Contains(settings.MenuMusic), "both picks saved");

                // SHUFFLE on ALL shuffles every song, and the row says which shuffle is on (owner 2026-12-10: "shuffle under
                // all should shuffle all and the menu row should idicate whatever shuffle is on if shuffle is on")
                foreach ((string label, bool menu) in new[] { ("match\nmusic", false), ("menu\nmusic", true) })
                {
                    string name = label.Replace('\n', ' ');
                    string Choice() => menu ? settings.MenuMusic : settings.MatchMusic;
                    object row = Row(label);
                    string Value() => ((Func<string>)Get(row, "Value")!)();
                    ((Action<int>)Get(row, "Step")!)(1);
                    Settle(Page(filterRows));
                    int ShuffleSlot()
                    {
                        var l = (IList)Get(filterRows, "Rows")!;
                        return Enumerable.Range(0, l.Count).First(i => ((string)Get(l[i]!, "Label")!).StartsWith("shuffle"));
                    }
                    string RowValue(int slot) => ((Func<string>)Get(((IList)Get(filterRows, "Rows")!)[slot]!, "Value")!)();
                    // PLAYLIST's shuffle
                    int sp = ShuffleSlot();
                    Expect((string)Get(((IList)Get(filterRows, "Rows")!)[sp]!, "Label")! == "shuffle", $"{name} PLAYLIST: its row reads SHUFFLE");
                    r.OnCall(s.Menu, RowNext + sp, false);
                    for (int f = 0; f < 10; f++) s.Tick();
                    Expect(Choice() == MusicLibrary.Shuffle, $"{name}: PLAYLIST's SHUFFLE picks the playlist shuffle");
                    rows = (IList)t.GetMethod("MusicSettingRows", Any)!.Invoke(r, null)!;
                    row = Row(label);
                    string playlistValue = Value();
                    // ALL's shuffle
                    ((Action<int>)Get(row, "Step")!)(1);
                    Settle(Page(filterRows));
                    r.OnCall(s.Menu, RowTabNext, false);
                    int sa = ShuffleSlot();
                    Expect(((string)Get(((IList)Get(filterRows, "Rows")!)[sa]!, "Label")!).Replace('\n', ' ') == "shuffle all", $"{name} ALL: its row reads SHUFFLE ALL");
                    r.OnCall(s.Menu, RowNext + sa, false);
                    for (int f = 0; f < 10; f++) s.Tick();
                    Expect(Choice() == MusicLibrary.ShuffleAll, $"{name}: ALL's SHUFFLE picks the shuffle of every song");
                    rows = (IList)t.GetMethod("MusicSettingRows", Any)!.Invoke(r, null)!;
                    row = Row(label);
                    string allValue = Value(), hint = (string)Get(row, "Description")!;
                    Expect(playlistValue == "SHUFFLE" && allValue == "SHUFFLE ALL" && hint.Contains("shuffle of every song"),
                        $"{name}: the row shows which shuffle is on ('{playlistValue}' / '{allValue}'), its hint too");
                    // the picker again: PLAYLIST's SHUFFLE not marked, ARENA / ORIGINAL MUSIC not marked, ALL's marked
                    ((Action<int>)Get(row, "Step")!)(1);
                    Settle(Page(filterRows));
                    Expect(RowValue(ShuffleSlot()) == "PICK" && RowValue(ShuffleSlot() - 1) == "PICK", $"{name} PLAYLIST: neither its shuffle nor its own music shows PICKED");
                    r.OnCall(s.Menu, RowTabNext, false);
                    Expect(RowValue(ShuffleSlot()) == "PICKED", $"{name} ALL: its SHUFFLE ALL shows PICKED");
                    // what each draws from
                    var rng = new Random(7);
                    string root = Path.GetDirectoryName(Path.Combine(dir, "x"))!;
                    var fromAll = Enumerable.Range(0, 400).Select(_ => MusicLibrary.Resolve(MusicLibrary.ShuffleAll, root, off, null, rng)?.Id).ToList();
                    var fromList = Enumerable.Range(0, 400).Select(_ => MusicLibrary.Resolve(MusicLibrary.Shuffle, root, off, null, rng)?.Id).ToList();
                    Expect(fromAll.Any(x => x != null && off.Contains(x)) && fromAll.All(x => x != null), $"{name}: SHUFFLE ALL draws songs off the playlist too");
                    Expect(fromList.All(x => x != null && !off.Contains(x)), $"{name}: SHUFFLE draws from the playlist only");
                }

                // SONG LIST: no tabs
                Mode("Lists");
                Call("OpenBrowseGame", "mph");
                Settle(Page(gameRows));
                Expect(TabAt(gameRows) == -1 && Taps(gameRows).All(i => s.Menu.ItemState(i) == MenuState.Hidden)
                    && s.Menu.ItemState((int)Get(gameRows, "Head1")!) != MenuState.Hidden, "SONG LIST: no tabs, its ARENA / MENU names");

                // the lobby's MUSIC row: 0.6.2's
                MultiplayerMenu mp = s.Multiplayer;
                Type bound = typeof(MultiplayerMenu).GetNestedType("MatchMusicBound", Any)!;
                Expect(bound.GetField("Tabs", Any) == null && typeof(MultiplayerMenu).GetMethod("DrawMusicTabs", Any) == null,
                    "lobby MUSIC: no PLAYLIST / ALL chips next to it");
                var choices = (Func<MphRecomp.Config.RecompSettings, List<string>>)Delegate.CreateDelegate(typeof(Func<MphRecomp.Config.RecompSettings, List<string>>), mp,
                    typeof(MultiplayerMenu).GetMethod("MusicChoices", Any)!);
                MusicLibrary.MatchAll = true;
                List<string> lp = choices(settings);
                MusicLibrary.MatchAll = false;
                Expect(!lp.Any(off.Contains), $"lobby MUSIC: its arrows go through the playlist ({lp.Count - 2} songs, none of '{area}')");

                if (pictures != null)
                {
                    Directory.CreateDirectory(pictures);
                    void Picture(string name)
                    {
                        s.Build(960, 540);
                        using Image<Rgba32> img = FrontendTool.RasterCanvas(s.DrawList, 960, 540);
                        string path = Path.Combine(pictures, name + ".png");
                        img.SaveAsPng(path);
                        Console.WriteLine($"  picture: {path}");
                    }
                    ((Action<int>)Get(Row("match\nmusic"), "Step")!)(1);
                    Settle(Page(filterRows));
                    Picture("picker_playlist");
                    if (Drawn(Taps(filterRows)[1]) is { } a1) Tap(a1);
                    for (int f = 0; f < 10; f++) s.Tick();
                    Picture("picker_all");
                    Call("OpenBrowseGame", "mph");
                    Settle(Page(gameRows));
                    Picture("picker_all_hunters");
                    r.OnCall(s.Menu, RowTabPrev, false);
                    for (int f = 0; f < 10; f++) s.Tick();
                    Picture("picker_playlist_hunters");
                    int sound = (int)Get(Get(r, "_soundPage")!, "Page")!;
                    s.Menu.GoTo(sound);
                    Settle(sound);
                    Picture("sound_rows");
                    settings.MatchMusic = MusicLibrary.ShuffleAll;
                    settings.MenuMusic = MusicLibrary.Shuffle;
                    s.Menu.GoTo(sound);
                    Settle(sound);
                    for (int f = 0; f < 240; f++) s.Tick(); // (the settings panel opens before its rows draw)
                    Picture("sound_rows_shuffles");
                }
                Console.WriteLine(fails == 0 ? "song tab test: PASS" : $"song tab test: FAIL ({fails})");
                Environment.ExitCode = fails == 0 ? 0 : 1;
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }
    }
}
