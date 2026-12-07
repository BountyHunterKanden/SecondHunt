using System;
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using MphRecomp.Config;
using MphRecomp.Frontend;

namespace MphRead
{
    // -sectionrowstest: CONTROLS and a settings tab on Android (owner 2026-12-07: dragging CONTROLS' scroll bar to the bottom
    // froze for a moment). A focus move, the wheel and a drag of the bar keep the rows the page has (RecompMenus.Rebuild
    // keepEntries) instead of making every settings row again for each row passed. Checks: the drag reaches the end, the
    // D-pad reaches the last row, the kept rows are the rows the page would make now (so the old full rebuild gave the same
    // view), and times a drag both ways.
    internal static class SectionRowsTest
    {
        public static void Run(string[] args)
        {
            int pass = 0, fail = 0;
            void Check(string name, bool ok)
            {
                if (ok) pass++; else fail++;
                Console.WriteLine($"  {(ok ? "PASS" : "FAIL")}: {name}");
            }
            if (!ToolPaths.UseDesktopExtraction()) return; // (the menus come from the ROM)
            const BindingFlags Any =BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static;
            Type rt = typeof(RecompMenus);
            string dir = Path.Combine(Path.GetTempPath(), "mph_sectionrows_" + Environment.ProcessId);
            Directory.CreateDirectory(dir);
            bool desktop = RecompSettings.DesktopHost;
            try
            {
                RecompSettings.DesktopHost = false; // (Android: CONTROLS carries the device rows, made from every settings row)
                RecompMenus.OnlineNoticeSkipped = true;
                FrontendSession s = FrontendSession.Load(Paths.FileSystem, settingsPath: Path.Combine(dir, "recomp_settings.json"));
                RecompMenus r = s.Recomp;
                object Section(int page) => rt.GetMethod("SectionFor", Any)!.Invoke(r, new object[] { page })!;
                T Get<T>(object sp, string f) => (T)sp.GetType().GetField(f, Any)!.GetValue(sp)!;
                IList Entries(object sp) => Get<IList>(sp, "Entries");
                int MaxScroll(object sp) => (int)rt.GetMethod("MaxScroll", Any)!.Invoke(null, new object[] { Entries(sp) })!;
                (float Top, float Bottom, float Thumb, float At) Bar(object sp) =>
                    ((float, float, float, float))rt.GetMethod("ScrollBar", Any)!.Invoke(null, new[] { sp })!;
                string Shape(IList entries) => string.Join("|", entries.Cast<object>().Select(e =>
                    e.GetType().GetField("Kind")!.GetValue(e) + ":" + e.GetType().GetField("Label")!.GetValue(e)));
                void Tick(int n) { for (int i = 0; i < n; i++) s.Tick(); }
                MethodInfo rebuild = rt.GetMethod("Rebuild", Any)!;

                void Page(string name, int page)
                {
                    s.Menu.GoTo(page);
                    for (int i = 0; i < 600 && (s.Menu.Page?.Index != page || s.Menu.PendingPage != -1); i++) s.Tick();
                    Tick(10);
                    object sp = Section(page);
                    int rows = Entries(sp).Count, max = MaxScroll(sp);
                    Console.WriteLine($"{name} (page {s.Menu.Page?.Index}): {rows} rows, scrolls to {max}");
                    Check($"{name}: on its page and it scrolls", s.Menu.Page?.Index == page && max > 0);

                    // the bar dragged from its top to its bottom in 60 moves, as a finger does
                    var (top, bottom, thumb, at) = Bar(sp);
                    float x = 303.5f, y0 = at - 1;
                    var newMs = new double[60];
                    int grabbed = r.SectionGrab(s.Menu, x, y0);
                    for (int i = 0; i < 60; i++)
                    {
                        float y = y0 - (y0 - (bottom - 2)) * (i + 1) / 60f;
                        long t = Stopwatch.GetTimestamp();
                        r.SectionDrag(s.Menu, y);
                        newMs[i] = Stopwatch.GetElapsedTime(t).TotalMilliseconds;
                        s.Tick();
                    }
                    Check($"{name}: the thumb took the drag (kind {grabbed}) and it ends at the last row (scroll {Get<int>(sp, "Scroll")} of {max})",
                        grabbed == 2 && Get<int>(sp, "Scroll") == max);
                    Check($"{name}: the kept rows are the rows the page makes now",
                        Shape(Entries(sp)) == Shape((IList)Get<Delegate>(sp, "Source").DynamicInvoke()!));
                    // the old way: every row the drag passed made all the rows again
                    var oldMs = new double[60];
                    for (int i = 0; i < 60; i++)
                    {
                        long t = Stopwatch.GetTimestamp();
                        rebuild.Invoke(r, new object[] { sp, true, false });
                        oldMs[i] = Stopwatch.GetElapsedTime(t).TotalMilliseconds;
                    }
                    Console.WriteLine($"  drag step (PC): now {newMs.Average():0.000} ms avg, {newMs.Max():0.00} max; "
                        + $"rows made each step (before) {oldMs.Average():0.000} ms avg, {oldMs.Max():0.00} max");

                    // back up with the wheel, then the D-pad down every row to the last
                    r.SectionScrollBy(s.Menu, -1000);
                    Tick(2);
                    Check($"{name}: the wheel goes back to the top", Get<int>(sp, "Scroll") == 0);
                    int last = -1;
                    IList entries = Entries(sp);
                    for (int i = entries.Count - 1; i >= 0 && last < 0; i--)
                    {
                        object kind = entries[i]!.GetType().GetField("Kind")!.GetValue(entries[i])!;
                        if ((bool)rt.GetMethod("Focusable", Any)!.Invoke(null, new[] { entries[i] })!) last = i;
                    }
                    var moveMs = new System.Collections.Generic.List<double>();
                    for (int i = 0; i < entries.Count + 5; i++)
                    {
                        long t = Stopwatch.GetTimestamp();
                        s.Navigate(0, -1); // (menu y is up: down the list)
                        s.Tick();
                        moveMs.Add(Stopwatch.GetElapsedTime(t).TotalMilliseconds);
                    }
                    int focus = Get<int>(sp, "Focus");
                    Check($"{name}: the D-pad reaches the last row (focus {focus}, last {last}) with it in view",
                        focus == last && Get<int>(sp, "Scroll") == max);
                    Console.WriteLine($"  D-pad move + frame (PC): {moveMs.Average():0.000} ms avg, {moveMs.Max():0.00} max");
                }

                Page("CONTROLS", r.ControlsMenuPage);
                object look = rt.GetField("_lookPage", Any)!.GetValue(r)!;
                Page("LOOK", Get<int>(look, "Page"));

                // each page's frame on PC (Tick + Build), the settings tabs against the main menu: where a steady per-frame
                // cost sits (the Odin ran the settings tabs at ~36 ms a frame, the main menu at ~8)
                foreach (int page in new[] { 5 }.Concat(r.SectionMenuPages))
                {
                    s.Menu.GoTo(page);
                    for (int i = 0; i < 600 && (s.Menu.Page?.Index != page || s.Menu.PendingPage != -1); i++) s.Tick();
                    for (int i = 0; i < 30; i++) { s.Tick(); s.Build(1920, 1080); }
                    var tick = new double[120];
                    var build = new double[120];
                    for (int i = 0; i < 120; i++)
                    {
                        long t = Stopwatch.GetTimestamp();
                        s.Tick();
                        long b = Stopwatch.GetTimestamp();
                        s.Build(1920, 1080);
                        tick[i] = (b - t) * 1000.0 / Stopwatch.Frequency;
                        build[i] = Stopwatch.GetElapsedTime(b).TotalMilliseconds;
                    }
                    Console.WriteLine($"  frame on page {s.Menu.Page?.Index} (PC): tick {tick.Average():0.000} ms, build {build.Average():0.000} ms "
                        + $"(max {tick.Max() + build.Max():0.00})");
                }
            }
            finally
            {
                RecompSettings.DesktopHost = desktop;
                try { Directory.Delete(dir, true); } catch (IOException) { }
            }
            Console.WriteLine($"sectionrowstest: {pass} passed, {fail} failed");
        }
    }
}
