using System;
using System.Collections;
using System.IO;
using System.Linq;
using System.Reflection;
using MphRecomp.Frontend;

namespace MphRead
{
    // -songbacktest: SONG LIST's back arrow lands on the page and row you left (owner 2026-12-10: "when players hit the
    // back arrow can they be on the page they were for the music picker"). Headless, HUNTERS (no import needed): go to
    // the HUNTERS game's second page of areas, open an area there, come back (B is a page action to the list's own back
    // page, done here with GoTo) and check the list is on that page with that row focused; the same for the games list;
    // and that opening a list fresh still starts at its top.
    internal static class SongBackTest
    {
        const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        const int RowNext = 1100, PageNext = 1400;

        public static void Run()
        {
            if (!ToolPaths.UseDesktopExtraction()) return;
            RecompMenus.OnlineNoticeSkipped = true;
            string dir = Path.Combine(Path.GetTempPath(), "song-back-test");
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.CreateDirectory(dir);
            try
            {
                FrontendSession s = FrontendSession.Load(Paths.FileSystem, settingsPath: Path.Combine(dir, "recomp_settings.json"));
                s.Request = _ => { };
                RecompMenus r = s.Recomp;
                Type t = typeof(RecompMenus);
                object Get(object o, string name) => o.GetType().GetField(name, Any)!.GetValue(o)!;
                t.GetField("_stepMenu", Any)!.SetValue(r, s.Menu);
                Type pickType = t.GetField("_songPick", Any)!.FieldType;
                t.GetField("_songPick", Any)!.SetValue(r, Enum.Parse(pickType, "Lists"));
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
                void Go(int page) { s.Menu.GoTo(page); Settle(page); }
                object games = Get(r, "_songFilterRows"), areas = Get(r, "_songGameRows"), songs = Get(r, "_songAreaRows");
                int gamesPage = (int)Get(games, "Page"), areasPage = (int)Get(areas, "Page"), songsPage = (int)Get(songs, "Page");
                int Offset(object rows) => (int)Get(rows, "Offset");
                int[] Box(object rows) => (int[])Get(rows, "Box");
                int FocusedSlot(object rows) => Array.FindIndex(Box(rows), b => s.Menu.ItemState(b) == MenuState.Focused);
                IList Rows(object rows) => (IList)Get(rows, "Rows");
                bool Opens(object rows, int i) => i < Rows(rows).Count && Rows(rows)[i] is { } m
                    && (bool)Get(m, "Action") && m.GetType().GetField("Counts", Any)!.GetValue(m) != null;

                // the games list, then HUNTERS (its row: the one whose label names it)
                Go(gamesPage);
                int hunters = Enumerable.Range(0, Rows(games).Count).FirstOrDefault(i => Opens(games, i) && ((string)Get(Rows(games)[i]!, "Label")).Contains("hunters"), -1);
                Expect(hunters >= 0, $"games list: a HUNTERS row ({hunters})");
                if (hunters < 0) { Console.WriteLine("song back test: FAIL (no HUNTERS row)"); Environment.ExitCode = 1; return; }
                int huntersSlot = hunters - Offset(games);
                r.OnCall(s.Menu, RowNext + huntersSlot, false);
                Settle(areasPage);
                Expect(s.Menu.Page?.Index == areasPage && Offset(areas) == 0, $"HUNTERS opens at its top (offset {Offset(areas)})");

                // its second page of areas, an area there
                var starts = (System.Collections.Generic.List<int>)Get(areas, "Starts");
                Console.WriteLine($"  HUNTERS: {Rows(areas).Count} rows, pages start at {string.Join(",", starts)}");
                Expect(starts.Count >= 2, "HUNTERS has a second page of areas (needed for this check)");
                if (starts.Count >= 2)
                {
                    r.OnCall(s.Menu, PageNext, false);
                    for (int f = 0; f < 10; f++) s.Tick();
                    int page2 = Offset(areas);
                    Expect(page2 == starts[1], $"R: second page (offset {page2})");
                    int slot = Enumerable.Range(0, Box(areas).Length).Last(k => Opens(areas, page2 + k));
                    string label = (string)Get(Rows(areas)[page2 + slot]!, "Label");
                    r.OnCall(s.Menu, RowNext + slot, false);
                    Settle(songsPage);
                    Expect(s.Menu.Page?.Index == songsPage, $"area '{label.Replace('\n', ' ')}' (slot {slot}) opened");
                    Go(areasPage); // B
                    Expect(Offset(areas) == page2 && FocusedSlot(areas) == slot,
                        $"back: HUNTERS on page offset {Offset(areas)} (want {page2}), focus slot {FocusedSlot(areas)} (want {slot})");
                    // back again: the games list on the HUNTERS row
                    Go(gamesPage);
                    Expect(Offset(games) == hunters - huntersSlot && FocusedSlot(games) == huntersSlot,
                        $"back: games list focus slot {FocusedSlot(games)} (want {huntersSlot})");
                    // fresh in again: HUNTERS from the top
                    r.OnCall(s.Menu, RowNext + huntersSlot, false);
                    Settle(areasPage);
                    Expect(Offset(areas) == 0, $"HUNTERS opened again from the games list: its top (offset {Offset(areas)})");
                    // leaving SONG LIST and coming in again: the games list's top
                    Go(gamesPage == 0 ? 1 : 0);
                    Go(gamesPage);
                    int first = FocusedSlot(games);
                    Expect(Offset(games) == 0 && first <= 1, $"SONG LIST entered again from outside: its top (focus slot {first})");
                }
                Console.WriteLine(fails == 0 ? "song back test: PASS" : $"song back test: FAIL ({fails})");
                Environment.ExitCode = fails == 0 ? 0 : 1;
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }
    }
}
