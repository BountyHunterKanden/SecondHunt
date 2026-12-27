using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;

// Crash breadcrumbs (owner 2026-12-10 "build all five", item c): a crash in the GPU driver kills the app with no C#
// report, and the log only says which step STARTED, never that it was still running, and the riskiest steps (a shader
// compile, a new model's first draw) log nothing while they run. So the few risky one-time steps say so here: Step
// writes crumb.txt (the steps running now and the last one that finished) synchronously at their start and end, and the
// next start reads the last run's file (Previous) into its crash report when that run ended without closing (Android
// CrashLog.ReportLastExit, Desktop DesktopCrashLog.ReportUncleanExit). One-time steps only, never a per-frame one: each
// is a small file write (a fraction of a millisecond next to a compile's 10-90 ms).
namespace MphRecomp.Diagnostics
{
    public static class CrashCrumb
    {
        public const string FileName = "crumb.txt";
        static readonly object _gate = new();
        static readonly List<(string What, DateTimeOffset Since)> _open = new(); // newest last; any thread
        static string? _path, _run;
        static string _lastDone = "";

        // the last run's crumb file as it was left (null: none, or no Init yet)
        public static string? Previous { get; private set; }

        // the app's main process, once at start: reads the last run's file, then starts this run's
        public static void Init(string dir, string runId)
        {
            lock (_gate)
            {
                try
                {
                    Directory.CreateDirectory(dir);
                    string path = Path.Combine(dir, FileName);
                    Previous = File.Exists(path) ? File.ReadAllText(path) : null;
                    _path = path;
                    _run = runId;
                    WriteLocked();
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _path = null; // no crumbs this run; the game goes on
                }
            }
        }

        // using (CrashCrumb.Step("GL program x: compiling")) { ... }
        public static Scope Step(string what)
        {
            if (_path == null) return default;
            var since = DateTimeOffset.Now;
            lock (_gate)
            {
                _open.Add((what, since));
                WriteLocked();
            }
            return new Scope(what);
        }

        public readonly struct Scope : IDisposable
        {
            readonly string? _what;
            internal Scope(string what) => _what = what;

            public void Dispose()
            {
                string? what = _what;
                if (what == null || _path == null) return;
                lock (_gate)
                {
                    int i = _open.FindLastIndex(o => ReferenceEquals(o.What, what));
                    if (i >= 0) _open.RemoveAt(i);
                    _lastDone = $"{what} ({Stamp(DateTimeOffset.Now)})";
                    WriteLocked();
                }
            }
        }

        static void WriteLocked()
        {
            if (_path == null) return;
            try
            {
                File.WriteAllText(_path, Text(_run ?? "?", _open, _lastDone));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // (a full disk or a locked file: this crumb is lost, the next write tries again)
            }
        }

        internal static string Text(string run, IReadOnlyList<(string What, DateTimeOffset Since)> open, string lastDone)
        {
            var sb = new System.Text.StringBuilder();
            sb.Append("run ").Append(run).Append('\n');
            if (open.Count == 0) sb.Append("running: nothing marked\n");
            for (int i = open.Count - 1; i >= 0; i--)
            {
                sb.Append("running: ").Append(open[i].What).Append(" (since ").Append(Stamp(open[i].Since)).Append(")\n");
            }
            sb.Append("last finished: ").Append(lastDone.Length == 0 ? "(none yet)" : lastDone).Append('\n');
            return sb.ToString();
        }

        // a crash report's lines for the last run's file: what it says, and whether it is the crashed run's
        public static string Describe(string? previous, string? crashedRunId)
        {
            if (previous == null) return "(no breadcrumb file: the run before had none)\n";
            string run = "";
            foreach (string line in previous.Split('\n'))
            {
                if (line.StartsWith("run ", StringComparison.Ordinal)) { run = line[4..].Trim(); break; }
            }
            string note = crashedRunId != null && run.Length > 0 && run != crashedRunId
                ? $"(from run {run}, not the crashed run {crashedRunId}: that run never got as far as writing one)\n" : "";
            return note + previous.TrimEnd('\n') + "\n"
                + (previous.Contains("running: nothing marked", StringComparison.Ordinal)
                    ? "(nothing marked as running: the crash came outside the marked steps; the log's last lines say where)\n"
                    : "(\"running\" = that step had started and not finished when the app died)\n");
        }

        static string Stamp(DateTimeOffset t) => t.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz", CultureInfo.InvariantCulture);
    }
}
