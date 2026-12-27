using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using MphRecomp.Diagnostics;

namespace MphRead
{
    // -crashreporttest: the crash report pieces (owner 2026-12-10 "build all five"), headless:
    // - Tombstone: a tombstone.proto message with every field the report reads, plus fields and wire types it must skip
    //   (registers, memory maps, a fixed64, a fixed32, an unknown field), comes out as signal, fault address, abort message,
    //   cause, the crashing thread's frames and the last log lines; a cut message says it couldn't be read, no throw;
    // - CrashCrumb: steps open and close in crumb.txt; the next Init's Previous is the file as left; Describe notes a run
    //   that isn't the crashed one and "nothing marked";
    // - PcExitCheck.Judge: an older build's log (no exit check line), a clean close, a C# crash report, a run that died;
    // - PcExitCheck.CrashEvents: wevtutil's text -> only this exe's events since the run began, without machine/user lines;
    // - on Windows, the real wevtutil runs the query (its syntax) and exits 0.
    internal static class CrashReportTest
    {
        static int _fails;

        static void Check(bool ok, string what)
        {
            Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what);
            if (!ok) _fails++;
        }

        public static void Run(string[] args)
        {
            TombstoneCase();
            CrumbCase();
            JudgeCase();
            EventsCase();
            if (OperatingSystem.IsWindows()) WevtutilCase();
            Console.WriteLine(_fails == 0 ? "crashreporttest: all pass" : $"crashreporttest: {_fails} FAIL");
            Environment.ExitCode = _fails == 0 ? 0 : 1;
        }

        // ---- a tiny protobuf writer for the test message ----
        sealed class Pb
        {
            readonly List<byte> _b = new();
            public byte[] Bytes => _b.ToArray();
            void V(ulong v) { while (v >= 0x80) { _b.Add((byte)(v | 0x80)); v >>= 7; } _b.Add((byte)v); }
            public Pb U(int f, ulong v) { V((ulong)(f << 3)); V(v); return this; }
            public Pb S(int f, string s) => B(f, Encoding.UTF8.GetBytes(s));
            public Pb M(int f, Pb m) => B(f, m.Bytes);
            public Pb B(int f, byte[] d) { V((ulong)(f << 3 | 2)); V((ulong)d.Length); _b.AddRange(d); return this; }
            public Pb F64(int f, ulong v) { V((ulong)(f << 3 | 1)); _b.AddRange(BitConverter.GetBytes(v)); return this; }
            public Pb F32(int f, uint v) { V((ulong)(f << 3 | 5)); _b.AddRange(BitConverter.GetBytes(v)); return this; }
        }

        static void TombstoneCase()
        {
            Console.WriteLine("Tombstone:");
            Pb Frame(ulong rel, string file, string fn, ulong off, string build) =>
                new Pb().U(1, rel).U(2, rel + 0x7000000000).U(3, 0x7ffff000).S(4, fn).U(5, off).S(6, file).U(7, 0).S(8, build);
            var thread = new Pb().U(1, 4321).S(2, "GLThread 77")
                .M(3, new Pb().S(1, "x0").U(2, 5)) // a register (skipped)
                .M(4, Frame(0x1a2b3c, "/vendor/lib64/egl/libGLESv2_adreno.so", "", 0, "abc123"))
                .M(4, Frame(0x4455, "/data/app/~~x/lib/arm64/libmonosgen-2.0.so", "mono_jit_runtime_invoke", 64, ""))
                .S(7, "a note");
            var other = new Pb().U(1, 4300).S(2, "main").M(4, Frame(0x10, "/system/lib64/libc.so", "__epoll_pwait", 8, ""));
            var logs = new Pb().S(1, "main")
                .M(2, new Pb().S(1, "12-10 21:00:00.100").U(2, 4300).U(3, 4321).U(4, 6).S(5, "Adreno-GSL").S(6, "gsl_ldd_control: ioctl fd 42 failed\n"));
            var pb = new Pb()
                .U(1, 3) // arch
                .S(2, "Xiaomi/creek/creek:15/AP3A/1:user/release-keys")
                .S(4, "2026-12-10 21:00:00.123456789-0600")
                .U(5, 4300).U(6, 4321).U(7, 10234)
                .S(9, "com.mphrecomp.app")
                .M(10, new Pb().U(1, 11).S(2, "SIGSEGV").U(3, 1).S(4, "SEGV_MAPERR").U(8, 1).U(9, 0xdeadbeef))
                .S(14, "")
                .M(15, new Pb().S(1, "null pointer dereference"))
                .M(16, new Pb().U(1, 4300).M(2, other))
                .M(16, new Pb().U(1, 4321).M(2, thread))
                .M(17, new Pb().U(1, 0x1000).S(7, "/system/lib64/libc.so")) // memory map (skipped)
                .M(18, logs)
                .F64(30, 0x1122334455667788).F32(31, 7).U(99, 1); // fields a newer Android might add
            string d = Tombstone.Describe(pb.Bytes);
            Console.Write(Indent(d));
            Check(d.Contains("signal: SIGSEGV (11), SEGV_MAPERR (1), fault address 0xdeadbeef"), "signal, code and fault address");
            Check(d.Contains("cause: null pointer dereference"), "cause");
            Check(d.Contains("crashing thread: \"GLThread 77\" (tid 4321), 2 frames"), "the crashing thread (tid 6), not another");
            Check(d.Contains("#00 pc 001a2b3c  /vendor/lib64/egl/libGLESv2_adreno.so (BuildId: abc123)"), "frame 0: driver library, build id");
            Check(d.Contains("#01 pc 00004455  /data/app/~~x/lib/arm64/libmonosgen-2.0.so (mono_jit_runtime_invoke+64)"), "frame 1: function + offset");
            Check(d.Contains("Adreno-GSL: gsl_ldd_control: ioctl fd 42 failed"), "the record's log lines");
            Check(!d.Contains("__epoll_pwait"), "other threads' frames left out");
            var abort = new Pb().U(6, 1).S(14, "FORTIFY: pthread_mutex_lock called on a destroyed mutex").M(10, new Pb().U(1, 6).S(2, "SIGABRT"));
            string a = Tombstone.Describe(abort.Bytes);
            Check(a.Contains("abort message: FORTIFY") && a.Contains("SIGABRT (6)") && a.Contains("isn't in the record"), "abort message; a record without threads");
            byte[] cut = pb.Bytes[..(pb.Bytes.Length / 2)];
            string c = Tombstone.Describe(cut);
            Check(c.Contains("couldn't be read") || c.Contains("signal: SIGSEGV"), "a cut record: no throw");
        }

        static void CrumbCase()
        {
            Console.WriteLine("CrashCrumb:");
            string dir = Path.Combine(Path.GetTempPath(), "mph_crumbtest_" + Environment.ProcessId);
            try
            {
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, CrashCrumb.FileName), "run old0001\nrunning: GL program gx: loading its saved binary / compiling (since x)\nlast finished: (none yet)\n");
                CrashCrumb.Init(dir, "run00002");
                Check(CrashCrumb.Previous?.Contains("run old0001") == true, "Init reads the last run's file");
                string Now() => File.ReadAllText(Path.Combine(dir, CrashCrumb.FileName));
                Check(Now().Contains("run run00002") && Now().Contains("running: nothing marked"), "Init starts this run's file");
                using (CrashCrumb.Step("outer step"))
                {
                    using (CrashCrumb.Step("inner step"))
                    {
                        string mid = Now();
                        Check(mid.IndexOf("running: inner step", StringComparison.Ordinal) >= 0
                            && mid.IndexOf("running: inner step", StringComparison.Ordinal) < mid.IndexOf("running: outer step", StringComparison.Ordinal),
                            "nested steps, newest first");
                    }
                    Check(!Now().Contains("inner step (since") && Now().Contains("last finished: inner step"), "a finished step leaves running");
                }
                Check(Now().Contains("running: nothing marked") && Now().Contains("last finished: outer step"), "all finished");
                string desc = CrashCrumb.Describe(CrashCrumb.Previous, "crashed9");
                Check(desc.Contains("from run old0001, not the crashed run crashed9") && desc.Contains("had started and not finished"), "Describe: another run's file, a running step");
                string idle = CrashCrumb.Describe(Now(), "run00002");
                Check(!idle.Contains("not the crashed run") && idle.Contains("nothing marked as running"), "Describe: the crashed run's file, nothing running");
                Check(CrashCrumb.Describe(null, "x").Contains("no breadcrumb file"), "Describe: no file");
                // the cost of a step (two small file writes), next to a GL program compile's 10-90 ms
                var sw = Stopwatch.StartNew();
                for (int i = 0; i < 200; i++) using (CrashCrumb.Step("timing step " + i)) { }
                double each = sw.Elapsed.TotalMilliseconds / 200;
                Console.WriteLine($"    a step costs {each:0.000} ms here (two writes of crumb.txt)");
                Check(each < 5, "a step costs well under a frame");
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch { }
            }
        }

        static void JudgeCase()
        {
            Console.WriteLine("PcExitCheck.Judge:");
            string title = "--- Second Hunt run ab12cd34, main, pid 9876, started 2026-12-09T21:39:37.120-06:00 ---\n";
            string check = $"2026-12-09T21:39:37.200-06:00  1234 I {PcExitCheck.Tag}: {PcExitCheck.ExitCheckLine}\n";
            string play = "2026-12-09T21:48:40.000-06:00  1234 I MPHMatch: something\n";
            string closed = $"2026-12-09T21:50:00.000-06:00  1234 I {PcExitCheck.Tag}: {PcExitCheck.ClosedLine}\n";
            string report = $"2026-12-09T21:48:43.000-06:00  1234 E MPHCrash: {PcExitCheck.CrashReportLine}C:\\x\\crash\\crash-1.txt\n";
            PcExitCheck.Judgement j = PcExitCheck.Judge(title + play, play);
            Check(j.Ending == PcExitCheck.Ending.NotChecked && j.RunId == "ab12cd34", "an older build's log: not judged (run id still read)");
            Check(j.Started == new DateTimeOffset(2026, 12, 9, 21, 39, 37, 120, TimeSpan.FromHours(-6)), "the run's start from its title");
            Check(PcExitCheck.Judge(title + check, play + closed).Ending == PcExitCheck.Ending.Closed, "closed cleanly");
            Check(PcExitCheck.Judge(title + check, play + closed.TrimEnd('\n')).Ending == PcExitCheck.Ending.Closed, "closed cleanly, last line without a newline");
            string closedAreas = $"2026-12-09T21:50:00.000-06:00     2 I {PcExitCheck.Tag}[app]: {PcExitCheck.ClosedLine}\r\n";
            Check(PcExitCheck.Judge(title + check, play + closedAreas).Ending == PcExitCheck.Ending.Closed, "closed cleanly, the real line's [app] tag and CRLF");
            Check(PcExitCheck.Judge(title + check, play + report).Ending == PcExitCheck.Ending.CrashReported, "a C# crash report");
            Check(PcExitCheck.Judge(title + check, play).Ending == PcExitCheck.Ending.DiedWithoutClosing, "died without closing");
            string quoted = $"2026-12-09T21:48:40.000-06:00  1234 I MPHChat: someone typed {PcExitCheck.Tag}: {PcExitCheck.ClosedLine} in chat x\n";
            Check(PcExitCheck.Judge(title + check, play + quoted).Ending == PcExitCheck.Ending.DiedWithoutClosing, "the words inside another line don't count");
            var t = PcExitCheck.Title("--- MPH Recomp run 0f0f0f0f, main, pid 31337, started 2026-12-07T23:17:00.000+08:00 ---");
            Check(t.Run == "0f0f0f0f" && t.Started?.Offset == TimeSpan.FromHours(8), "Android's title line too");
        }

        static void EventsCase()
        {
            Console.WriteLine("PcExitCheck.CrashEvents:");
            // wevtutil's text Date is local time with a "Z" on it (checked on this PC 12-10), so the sample's are too
            var since = new DateTimeOffset(2026, 12, 10, 21, 39, 37, TimeZoneInfo.Local.GetUtcOffset(new DateTime(2026, 12, 10, 21, 39, 37)));
            string D(DateTimeOffset t) => t.LocalDateTime.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff", System.Globalization.CultureInfo.InvariantCulture) + "Z";
            string text = "Event[0]:\r\n  Log Name: Application\r\n  Source: Application Error\r\n  Date: " + D(since.AddMinutes(9)) + "\r\n"
                + "  Event ID: 1000\r\n  Task: Application Crashing Events\r\n  Level: Error\r\n  User: S-1-5-21\r\n  User Name: PC\\someone\r\n"
                + "  Computer: DESKTOP-SECRET\r\n  Description: \r\nFaulting application name: SecondHunt.exe, version: 0.6.1.0\r\n"
                + "Faulting module name: nvoglv64.dll, version: 31.0.15.5222\r\nException code: 0xc0000005\r\n\r\n"
                + "Event[1]:\r\n  Log Name: Application\r\n  Source: .NET Runtime\r\n  Date: " + D(since.AddMinutes(1)) + "\r\n  Event ID: 1026\r\n"
                + "  Computer: DESKTOP-SECRET\r\n  Description: \r\nApplication: dotnet.exe\r\nException Info: something else\r\n\r\n"
                + "Event[2]:\r\n  Log Name: Application\r\n  Source: .NET Runtime\r\n  Date: " + D(since.AddDays(-9)) + "\r\n  Event ID: 1026\r\n"
                + "  Description: \r\nApplication: SecondHunt.exe\r\nException Info: an old crash\r\n"
                + "Event[3]:\r\n  Log Name: Application\r\n  Source: .NET Runtime\r\n  Date: " + D(since.AddMinutes(-3)) + "\r\n  Event ID: 1026\r\n"
                + "  Description: \r\nApplication: SecondHunt.exe\r\nException Info: before the run (UTC-read would keep it east of Greenwich)\r\n";
            List<string> ev = PcExitCheck.CrashEvents(text, "SecondHunt.exe", since);
            foreach (string e in ev) Console.Write(Indent(e + "\n"));
            Check(ev.Count == 1 && ev[0].Contains("nvoglv64.dll") && ev[0].Contains("0xc0000005"), "this exe's crash since the run began (module, code); not 3 min before");
            Check(ev.Count == 1 && ev[0].Contains("Date: " + since.AddMinutes(9).LocalDateTime.ToString("yyyy-MM-dd HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture)) && ev[0].Contains("(this PC's time)"), "its date read as this PC's time");
            Check(!ev[0].Contains("DESKTOP-SECRET") && !ev[0].Contains("someone") && !ev[0].Contains("S-1-5-21"), "no machine or user lines");
            Check(PcExitCheck.CrashEvents(text, "SecondHunt.exe", since.AddDays(-30)).Count == 3, "an older start takes the older crashes too");
            string q = PcExitCheck.WevtutilArgs(since, since.AddMinutes(10));
            Check(q.Contains("timediff(@SystemTime) <= 660000") && q.Contains("Application Error"), "the query's window: the run's length and a minute");
        }

        static void WevtutilCase()
        {
            Console.WriteLine("wevtutil (this PC):");
            var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "wevtutil.exe"), PcExitCheck.WevtutilArgs(DateTimeOffset.Now.AddDays(-7), DateTimeOffset.Now))
            {
                RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true,
            };
            using Process p = Process.Start(psi)!;
            string output = p.StandardOutput.ReadToEnd();
            string err = p.StandardError.ReadToEnd();
            p.WaitForExit(10_000);
            Check(p.ExitCode == 0, $"the query runs (exit {p.ExitCode}{(err.Length > 0 ? ": " + err.Trim() : "")})");
            int n = 0;
            foreach (string line in output.Split('\n')) if (line.StartsWith("Event[", StringComparison.Ordinal)) n++;
            Console.WriteLine($"    {n} crash events of any program in the last week; dotnet.exe's: {PcExitCheck.CrashEvents(output, "dotnet.exe", DateTimeOffset.Now.AddDays(-7), max: 99).Count}");
        }

        static string Indent(string s) => "    | " + s.TrimEnd('\n').Replace("\n", "\n    | ") + "\n";
    }
}
