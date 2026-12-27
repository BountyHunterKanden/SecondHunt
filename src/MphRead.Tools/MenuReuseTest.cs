using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using MphRecomp.Frontend;

namespace MphRead
{
    // -menureusetest <data folder> [part/parts] [notouch]: the menus drawn at 120 Hz with FrontendSession.BuildIfChanged against a full
    // Build of the same moment (every widget posed afresh), vertex for vertex, on every page, idle and with input. A page whose own clock pulses
    // (friend glow, ask ring) may differ between steps: it is listed, and must be right again at the next step.
    internal static class MenuReuseTest
    {
        static (int, UiWrap, UiWrap, UiBlend, UiRect, int, int)[] Batches(FrontendSession s)
            => s.DrawList.Batches.Select(b => (b.TextureId, b.WrapS, b.WrapT, b.Blend, b.Clip, b.Start, b.Count)).ToArray();

        public static void Run(string[] args)
        {
            if (!ToolPaths.UseDesktopExtraction()) { Console.WriteLine("menu reuse: no extraction, nothing ran"); return; }
            string dir = args[1];
            int part = 0, parts = 1;
            if (args.Length > 2) { string[] p = args[2].Split('/'); part = int.Parse(p[0]) - 1; parts = int.Parse(p[1]); }
            RecompMenus.OnlineNoticeSkipped = true;
            RecompMenus.OnlineServerOverride = "ws://127.0.0.1:1/v1/ws"; // (never the real server: each data folder would sign in as a new player)
            bool noTouch = Array.IndexOf(args, "notouch") >= 0; // the test's own check: input the menus aren't told about must be caught
            TextWriter console = Console.Out;
            Console.SetOut(TextWriter.Null);
            FrontendSession Load() => FrontendSession.Load(Paths.FileSystem, settingsPath: Path.Combine(dir, "recomp_settings.json"),
                modsDir: Path.Combine(dir, "mods"), savesDir: Path.Combine(dir, "saves"));
            FrontendSession s = Load();
            int pages = s.Menu.File.Pages.Count, tested = 0, reused = 0, built = 0, bad = 0, failed = 0;
            double fullMs = 0, reuseMs = 0;
            long pictures = 0;
            var notes = new List<string>();
            for (int page = part; page < pages; page += parts)
            {
                s = Load();
                int wrong = 0, wrongAfterStep = 0;
                UiVertex[] had = Array.Empty<UiVertex>(); // the list as last built by BuildIfChanged (the full Build below overwrites it)
                var hadB = Batches(s);
                try
                {
                    s.Menu.Enter(page);
                    for (int i = 0; i < 240; i++) // 2 s
                    {
                        if (i >= 120 && i % 7 == 0) // (7: most land between two steps, where only Touch makes a build)
                        {
                            if (i % 14 == 0) s.Navigate(0, 1); else s.Navigate(1, 0);
                            if (!noTouch) s.Touch();
                        }
                        long frame = s.Frame;
                        s.Update(1 / 120.0);
                        long t0 = Stopwatch.GetTimestamp();
                        bool made = s.BuildIfChanged(1920, 1080);
                        bool timed = i >= 40; // (the page's first pictures decode its art)
                        if (timed) reuseMs += Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
                        if (made) built++; else reused++;
                        if (s.Frame != frame && !made) wrongAfterStep++;
                        if (made) (had, hadB) = (s.DrawList.Vertices.ToArray(), Batches(s));
                        t0 = Stopwatch.GetTimestamp();
                        FrontendSession.RebuildAlways = true; // (every widget posed afresh too, MenuWidgets.KeepLooks)
                        s.Build(1920, 1080);
                        FrontendSession.RebuildAlways = false;
                        if (timed) fullMs += Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
                        if (timed) pictures++;
                        bool same = MemoryMarshal.AsBytes(had.AsSpan()).SequenceEqual(MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(s.DrawList.Vertices)))
                            && hadB.SequenceEqual(Batches(s));
                        if (!same) { if (made) wrongAfterStep++; else wrong++; }
                    }
                    tested++;
                }
                catch (Exception ex) { failed++; notes.Add($"page {page}: {ex.GetType().Name} {ex.Message}"); continue; }
                if (wrong + wrongAfterStep > 0) { bad++; notes.Add($"page {page}: {wrong} reused pictures differ, {wrongAfterStep} built ones differ"); }
            }
            Console.SetOut(console);
            foreach (string n in notes) Console.WriteLine("   " + n);
            Console.WriteLine(FormattableString.Invariant($"menu reuse {part + 1}/{parts}: {tested} pages, {failed} could not open, {built} built, {reused} reused; a picture {fullMs / Math.Max(pictures, 1):0.000} ms before, {reuseMs / Math.Max(pictures, 1):0.000} now => {(bad == 0 ? "PASS" : bad + " pages differ")}"));
        }
    }
}
