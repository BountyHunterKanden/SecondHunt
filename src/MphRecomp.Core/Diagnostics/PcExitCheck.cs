using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

// How the PC game's last run ended (owner 2026-12-10 "build all five", items d and e). A crash in native code (the GPU
// driver, SDL, the sound library) kills the process with no C# report, so OPEN CRASH LOG said "Nothing has crashed"
// (Limoki, 12-09). Now each run logs ExitCheckLine at start and ClosedLine when it closes (Desktop Program: the
// process's exit); the next start reads the run before's log (log.1.txt): the first line there but neither the second
// nor a C# crash report's line means the run died without closing. Windows' own record of a crash (Application Error /
// .NET Runtime events in its Application log: the module that crashed, the exception code, the .NET stack) comes from
// `wevtutil` (Windows' own tool; no new package), and the Desktop writes all of it as a crash report.
namespace MphRecomp.Diagnostics
{
    public static class PcExitCheck
    {
        public const string Tag = "MPHRun";
        public const string ExitCheckLine = "exit check: this run logs \"closed cleanly\" when it closes";
        public const string ClosedLine = "closed cleanly";
        public const string CrashReportLine = "crash report written: "; // DesktopCrashLog.Write's line

        public enum Ending { NotChecked, Closed, CrashReported, DiedWithoutClosing }

        public sealed record Judgement(Ending Ending, string? RunId, DateTimeOffset? Started);

        static readonly Regex _title = new(@"run (\w+), [^,]+, pid \d+, started (\S+) ---", RegexOptions.CultureInvariant);

        // head: the log's first lines (its title, the exit check line); tail: its last lines
        public static Judgement Judge(string head, string tail)
        {
            (string? run, DateTimeOffset? started) = Title(head);
            Ending ending;
            if (!head.Contains(ExitCheckLine, StringComparison.Ordinal)) ending = Ending.NotChecked; // an older build's run
            else if (HasLine(tail, ClosedLine)) ending = Ending.Closed;
            else if (tail.Contains(CrashReportLine, StringComparison.Ordinal)) ending = Ending.CrashReported;
            else ending = Ending.DiedWithoutClosing;
            return new Judgement(ending, run, started);
        }

        // a log's title line (LogFormat.Title, both platforms): its run id and start
        public static (string? Run, DateTimeOffset? Started) Title(string head)
        {
            Match m = _title.Match(head);
            if (!m.Success) return (null, null);
            return (m.Groups[1].Value, DateTimeOffset.TryParseExact(m.Groups[2].Value, "yyyy-MM-dd'T'HH:mm:ss.fffzzz",
                CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTimeOffset t) ? t : null);
        }

        // "<stamp>  <tid> I MPHRun[app]: closed cleanly" (the tag's [areas] optional) as a whole line, not inside another
        // line's text
        static bool HasLine(string text, string message) =>
            Regex.IsMatch(text, $@"(?m)^\S+ +\d+ \w {Regex.Escape(Tag)}(\[[^\]]*\])?: {Regex.Escape(message)}\r?$", RegexOptions.CultureInvariant);

        // wevtutil's query for the crash events since the run started (and a minute's slack)
        public static string WevtutilArgs(DateTimeOffset since, DateTimeOffset now)
        {
            long ms = Math.Max(60_000L, (long)(now - since).TotalMilliseconds + 60_000L);
            return "qe Application /rd:true /c:40 /f:text \"/q:*[System[(Provider[@Name='Application Error'] or "
                + "Provider[@Name='.NET Runtime'] or Provider[@Name='Windows Error Reporting']) and TimeCreated[timediff(@SystemTime) <= "
                + ms.ToString(CultureInfo.InvariantCulture) + "]]]\"";
        }

        // wevtutil /f:text output -> the events that name exeName, oldest first, without the machine and user lines
        public static List<string> CrashEvents(string text, string exeName, DateTimeOffset since, int max = 4, int maxChars = 6000)
        {
            var found = new List<string>();
            foreach (string block in Regex.Split(text, @"(?m)^Event\[\d+\]:\s*$"))
            {
                if (block.Trim().Length == 0 || block.IndexOf(exeName, StringComparison.OrdinalIgnoreCase) < 0) continue;
                // wevtutil's text Date is this PC's local time, though it ends in "Z" (checked 12-10: a crash at 21:12:50
                // local, -06:00, printed "21:12:50.6640000Z"), so it is read as local, and written so in the report
                Match d = Regex.Match(block, @"(?m)^\s*Date:\s*(\S+)");
                DateTime? local = d.Success && DateTime.TryParse(d.Groups[1].Value.TrimEnd('Z'), CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeLocal, out DateTime w) ? w : null;
                if (local is DateTime l && new DateTimeOffset(l) < since.AddSeconds(-5)) continue;
                var sb = new StringBuilder();
                foreach (string raw in block.Split('\n'))
                {
                    string line = raw.TrimEnd('\r');
                    string key = line.TrimStart();
                    if (local is DateTime at && key.StartsWith("Date:", StringComparison.Ordinal))
                    {
                        sb.Append("  Date: ").Append(at.ToString("yyyy-MM-dd HH:mm:ss.fff", CultureInfo.InvariantCulture)).Append(" (this PC's time)\n");
                        continue;
                    }
                    if (key.StartsWith("Computer:", StringComparison.Ordinal) || key.StartsWith("User:", StringComparison.Ordinal)
                        || key.StartsWith("User Name:", StringComparison.Ordinal) || key.StartsWith("Task:", StringComparison.Ordinal)
                        || key.StartsWith("Opcode:", StringComparison.Ordinal) || key.StartsWith("Keyword:", StringComparison.Ordinal)
                        || key.StartsWith("Log Name:", StringComparison.Ordinal)) continue;
                    sb.Append(line).Append('\n');
                }
                string ev = sb.ToString().Trim('\n');
                if (ev.Length > maxChars) ev = ev[..maxChars] + "\n(cut)";
                found.Add(ev);
            }
            found.Reverse(); // (wevtutil /rd:true lists the newest first)
            if (found.Count > max) found.RemoveRange(0, found.Count - max);
            return found;
        }
    }
}
