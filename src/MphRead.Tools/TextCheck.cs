using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Reflection;
using MphRead.Entities;
using MphRead.Formats;
using MphRead.Hud;
using MphRead.Text;
using MphRecomp.Campaign;
using OpenTK.Mathematics;

namespace MphRead
{
    // -textcheck [room=UNIT2_LAND]: every string in every string table through the campaign HUD's real text code on a
    // live player: WrapText into each buffer size the game uses, DrawText2D in all four alignments (whole and typed-out),
    // a HUD message for every HUD string, every GameMessages id as an overlay, okay box and event box, and every scan
    // text through the scan pages. Debug.Assert failures are counted instead of ending the process. Exit code = failures.
    internal static partial class CampaignSim
    {
        private delegate Vector2 DrawText2DFn(PlayerEntity p, float x, float y, Align type, int palette,
            ReadOnlySpan<char> text, ColorRgba? color, float alpha, float fontSpacing, int maxLength);

        private sealed class ThrowingTraceListener : TraceListener
        {
            public override void Fail(string? message, string? detailMessage)
            {
                throw new InvalidOperationException($"Debug.Assert: {message} {detailMessage}");
            }

            public override void Write(string? message) { }
            public override void WriteLine(string? message) { }
        }

        public static void TextCheck(string[] args)
        {
            if (!ToolPaths.UseDesktopExtraction())
            {
                return;
            }
            Trace.Listeners.Clear();
            Trace.Listeners.Add(new ThrowingTraceListener());
            string room = args.Length >= 2 ? args[1] : "UNIT2_LAND";
            using CampaignHost host = CampaignHost.Start(room, collectDrawItems: true);
            int landing = 0;
            for (; landing < 3000 && (landing < 300 || CameraSequence.Current != null); landing++) host.Step(default);
            for (int i = 0; i < 60; i++) host.Step(default);
            PlayerEntity p = host.Player;
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.NonPublic;
            Type t = typeof(PlayerEntity);
            MethodInfo wrap = t.GetMethod("WrapText", flags)!;
            var draw = (DrawText2DFn)Delegate.CreateDelegate(typeof(DrawText2DFn), null, t.GetMethod("DrawText2D", flags)!);
            MethodInfo pages = t.GetMethod("BufferDialogPages", flags)!;
            FieldInfo msg1 = t.GetField("_overlayMessage1", flags)!, msg2 = t.GetField("_overlayMessage2", flags)!;
            FieldInfo scanning = t.GetField("_scanningEntity", flags)!;
            var buf1 = (char[])t.GetField("_overlayBuffer1", flags)!.GetValue(p)!;
            var buf2 = (char[])t.GetField("_overlayBuffer2", flags)!.GetValue(p)!;

            int calls = 0, fail = 0, asserts = 0, nonAscii = 0;
            var failures = new List<string>();
            void Try(string what, Action action)
            {
                calls++;
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    Exception e = ex is TargetInvocationException tie && tie.InnerException != null ? tie.InnerException : ex;
                    if (e.Message.StartsWith("Debug.Assert"))
                    {
                        asserts++;
                    }
                    fail++;
                    if (failures.Count < 40)
                    {
                        string where = e.StackTrace?.Split('\n').FirstOrDefault()?.Trim() ?? "";
                        failures.Add($"{what}: {e.GetType().Name} {e.Message} {where}");
                    }
                }
            }
            void Step(int frames, bool advance = false)
            {
                for (int i = 0; i < frames; i++)
                {
                    host.Step(new CampaignInput { DialogButton = advance && i % 5 == 0 ? HostDialogButton.Advance : HostDialogButton.None });
                }
            }

            // 1) every string: wrap into each buffer the game wraps into, then draw it every way the HUD draws text
            (int Size, int Width, int Tiles)[] wraps = { (256, 142, 0), (256, 256, 0), (256, 200, 0), (512, 256, 0),
                (512, 128, 0), (1024, 200, 90), (1024, 160, 90) };
            Align[] aligns = { Align.Left, Align.Right, Align.Center, Align.PadCenter };
            int strings = 0, longest = 0;
            string longestId = "";
            foreach (string table in StringTables.All)
            {
                IReadOnlyList<StringTableEntry> entries = Strings.ReadStringTable(table);
                foreach (StringTableEntry entry in entries)
                {
                    foreach (string value in new[] { entry.Value1, entry.Value2 })
                    {
                        if (String.IsNullOrEmpty(value))
                        {
                            continue;
                        }
                        strings++;
                        if (value.Any(c => c >= 0x80))
                        {
                            nonAscii++;
                        }
                        if (value.Length > longest)
                        {
                            (longest, longestId) = (value.Length, $"{table} {entry.Id}");
                        }
                        string id = $"{table} {entry.Id}";
                        foreach (Align align in aligns)
                        {
                            Try($"{id} draw {align}", () => draw(p, 128, 96, align, 0, value, null, 1, -1, -1));
                            for (int max = 0; max <= value.Length; max += Math.Max(1, value.Length / 12))
                            {
                                int m = max;
                                Try($"{id} draw {align} max {m}", () => draw(p, 128, 96, align, 0, value, null, 1, 8, m));
                            }
                        }
                        foreach ((int size, int width, int tiles) in wraps)
                        {
                            char[] dest = new char[size];
                            Try($"{id} wrap {size}/{width}", () => wrap.Invoke(p, new object[] { value, width, dest, tiles }));
                            foreach (Align align in aligns)
                            {
                                Try($"{id} wrapped {size}/{width} draw {align}", () => draw(p, 128, 96, align, 0, dest, null, 1, -1, -1));
                            }
                        }
                    }
                }
            }
            Console.WriteLine($"  strings: {strings} ({nonAscii} with non-ASCII bytes), longest {longest} ({longestId})");
            Step(30);

            // 2) every HUD message string as a queued HUD message (the path the reported crash came from)
            int hud = 0;
            foreach (string table in new[] { StringTables.HudMsgsCommon, StringTables.HudMessagesSP, StringTables.HudMessagesMP })
            {
                foreach (StringTableEntry entry in Strings.ReadStringTable(table))
                {
                    hud++;
                    Try($"{table} {entry.Id} queue", () => p.QueueHudMessage(128, 150, 1, 0, entry.Value1));
                    Try($"{table} {entry.Id} queue 96", () => p.QueueHudMessage(128, 150, 96, 1, 2, entry.Value1));
                    Try($"{table} {entry.Id} frames", () => Step(3));
                }
            }
            Step(60);
            Console.WriteLine($"  HUD messages queued: {hud}");

            // 3) every GameMessages id as an overlay, an okay box and an event box, typed out and paged through
            int dialogs = 0;
            foreach (StringTableEntry entry in Strings.ReadStringTable(StringTables.GameMessages))
            {
                if (entry.Id.Length != 4 || entry.Id[0] != 'M' || !Int32.TryParse(entry.Id[1..], out int id))
                {
                    continue;
                }
                // boxes (okay/event) show value1 as the title and page value2; one-part messages are overlays only
                // (the game asserts value2 is there before paging it)
                DialogType[] types = String.IsNullOrEmpty(entry.Value2) ? new[] { DialogType.Overlay }
                    : new[] { DialogType.Overlay, DialogType.Okay, DialogType.Event };
                foreach (DialogType type in types)
                {
                    dialogs++;
                    Try($"GameMessages {entry.Id} {type}", () =>
                    {
                        p.ShowDialog(type, id, value1: "BATTLEHAMMER", value2: "3");
                        Step(40);
                        for (int i = 0; i < 1200 && host.DialogPaused; i += 5)
                        {
                            Step(5, advance: true);
                        }
                        p.CloseDialogs();
                        if (host.DialogPaused)
                        {
                            GameState.UnpauseDialog();
                        }
                        Step(2);
                    });
                }
            }
            Console.WriteLine($"  dialogs shown: {dialogs}");

            // 4) every scan text through the scan path (PlayerScan.cs: wrap value1 into 256 at width 256, then the pages)
            int scans = 0;
            foreach (StringTableEntry entry in Strings.ReadStringTable(StringTables.ScanLog))
            {
                if (String.IsNullOrEmpty(entry.Value2))
                {
                    continue;
                }
                scans++;
                Try($"ScanLog {entry.Id} scan", () =>
                {
                    scanning.SetValue(p, p); // closing a scan marks what was scanned; no real target here
                    msg1.SetValue(p, entry.Value1);
                    msg2.SetValue(p, entry.Value2);
                    Array.Fill(buf1, '\0');
                    Array.Fill(buf2, '\0');
                    wrap.Invoke(p, new object[] { entry.Value1, 256, buf1, 0 });
                    pages.Invoke(p, null);
                    p.ShowDialog(DialogType.Scan, messageId: 0);
                    Step(40);
                    for (int i = 0; i < 1200 && host.DialogPaused; i += 5)
                    {
                        Step(5, advance: true);
                    }
                    p.CloseDialogs();
                    if (host.DialogPaused)
                    {
                        GameState.UnpauseDialog();
                    }
                    Step(2);
                });
            }
            Console.WriteLine($"  scans paged: {scans}");

            foreach (string f in failures)
            {
                Console.WriteLine($"  FAIL {f}");
            }
            Console.WriteLine($"  {calls} checks, {fail} failed ({asserts} Debug.Assert)");
            Environment.ExitCode = fail;
        }
    }
}
