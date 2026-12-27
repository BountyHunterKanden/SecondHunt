using System.Collections.Concurrent;
using System.Text;
using Android.Content;
using AndroidLog = Android.Util.Log;
using AppLog = MphRecomp.App.Platform.Log;
using LogFormat = MphRecomp.App.Platform.LogFormat;

namespace MphRecomp.App;

// The app's own log file on Android (owner 11-04): logcat is a shared ring buffer and the system's own lines push ours
// out within minutes, so a whole match was never recoverable. Everything the app logs (Log.* and Console.WriteLine)
// still goes to logcat and is also written to <external files>/logs/log.txt with the wall-clock time; the last few runs
// are kept as log.1.txt (newest) .. log.4.txt. `adb pull /sdcard/Android/data/<package>/files/logs`.
// Lines are written by a background thread, so the game and render threads never wait on the disk.
// The main process also copies its own logcat lines that didn't come through here (11-04, "are we losing anything":
// ART's GC lines, Choreographer's "Skipped N frames", OpenGLRenderer / libEGL, the audio HAL, native crashes, and the
// Android-side lines that call Android.Util.Log directly, e.g. RenderActivity's MPHRender) into the file, each marked
// "[logcat]", so the file has everything the old pid-filtered logcat SHARE LOG had.
// (11-06) Each run's file starts with the date, pid and process, every line carries its thread id like logcat's
// threadtime, and lines dropped on a full queue leave a "N lines dropped" marker. (11-16, log parity) Lines are
// LogFormat's, the same as Windows: "2026-11-14T10:52:03.417-06:00  tid L tag: message", the title line has the run id,
// and MphApp writes the run's MPHRun lines (app, device, ROM, settings) first thing.
// The main process also writes how the app's last processes ended (Android 11+ exit reasons: crash, native crash, ANR,
// low memory, killed, swiped away), since a dying process can't log its own last moments and logcat's --pid never
// had the system's side of it.
internal static class AndroidFileLog
{
    const int KeepRuns = 4; // older runs besides this one
    const long MaxBytes = 64L * 1024 * 1024; // per run; a runaway logger stops at this, the game goes on
    // a line on its way to the file: its parts, put together by the writer thread as they're written (12-23: made into strings
    // on the game's thread, and again for logcat and for _echo, the log was most of the garbage left in a match); Text = a
    // whole line as it is
    readonly record struct FileLine(string? Text, DateTimeOffset Time, int Tid, char Level, string Tag, string Message);

    static readonly BlockingCollection<FileLine> _lines = new(new ConcurrentQueue<FileLine>(), 20000);
    static string? _path;
    static volatile bool _copying;
    static int _dropped; // lines lost to a full queue since the last marker
    // lines Write put in the file that logcat will echo (EchoKey of tag + line -> how many still to come), so the copy skips
    // them. Its own lock.
    static readonly Dictionary<ulong, int> _echo = new();
    static readonly System.Text.RegularExpressions.Regex _logcatLine =
        new(@"^(\d\d)-(\d\d) (\S+)\s+\d+\s+(\d+) (\w) (.*?)\s*: (.*)$", System.Text.RegularExpressions.RegexOptions.Compiled);

    public static string? Path => _path;

    // process: the app's process name suffix ("" for the main process, "replayprep" for the keyframe service), so the
    // service doesn't rotate away the game's log
    public static void Install(Context context, string process)
    {
        try
        {
            string dir = System.IO.Path.Combine(context.GetExternalFilesDir(null)?.AbsolutePath ?? context.FilesDir!.AbsolutePath, "logs");
            Directory.CreateDirectory(dir);
            string name = process.Length == 0 ? "log" : "log-" + process;
            string path = System.IO.Path.Combine(dir, name + ".txt");
            for (int i = KeepRuns; i >= 1; i--)
            {
                string from = i == 1 ? path : System.IO.Path.Combine(dir, $"{name}.{i - 1}.txt");
                if (File.Exists(from))
                {
                    File.Move(from, System.IO.Path.Combine(dir, $"{name}.{i}.txt"), overwrite: true);
                }
            }
            var file = new StreamWriter(new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.ReadWrite), new UTF8Encoding(false));
            string app = context.ApplicationInfo?.LoadLabel(context.PackageManager!) ?? context.PackageName ?? "app";
            file.WriteLine(LogFormat.Title(app, $"{(process.Length == 0 ? "main" : process)}, pid {Android.OS.Process.MyPid()}"));
            _path = path;
            var writer = new Thread(() => Drain(file)) { IsBackground = true, Name = "filelog" };
            writer.Start();
            if (process.Length == 0)
            {
                _copying = true;
                new Thread(CopyLogcat) { IsBackground = true, Name = "filelog-logcat" }.Start();
                new Thread(() =>
                {
                    LastExits(context);
                    CrashLog.ReportLastExit(context); // a native crash / ANR / kill in the game: its report now (12-10)
                }) { IsBackground = true, Name = "filelog-exits" }.Start();
            }
        }
        catch (Exception ex)
        {
            AndroidLog.Warn("MPHLog", "log file not opened: " + ex.Message);
        }
    }

    // one line of the app's log: to the file (by the writer thread) and to logcat (now, so logcat has it if the app dies on
    // the next line)
    public static void Write(AppLog.Level level, string tag, string message)
    {
        if (_path != null)
        {
            if (t_tid == 0) t_tid = Android.OS.Process.MyTid();
            Add(new FileLine(null, DateTimeOffset.Now, t_tid, LogFormat.Letter(level), tag, message));
        }
        Logcat(level, tag, message);
    }

    [ThreadStatic] static int t_tid;
    [ThreadStatic] static byte[]? t_logcat; // the line as logcat takes it: tag, 0, text, 0 (UTF-8)
    static bool _noLiblog;

    [System.Runtime.InteropServices.DllImport("log", EntryPoint = "__android_log_write")]
    static extern unsafe int LogcatWrite(int priority, byte* tag, byte* text);

    // a tagged line ("MPHPlay[weapon,omega]", LogFormat) goes under its area, its tags first in the text. Through liblog
    // itself, from one kept buffer a thread: Android.Util.Log needs both parts as new strings
    static unsafe void Logcat(AppLog.Level level, string tag, string message)
    {
        int open = tag.IndexOf('['), area = open < 0 ? tag.Length : open;
        int most = Encoding.UTF8.GetMaxByteCount(tag.Length + message.Length) + 3;
        byte[]? buffer = t_logcat;
        if (buffer == null || buffer.Length < most)
        {
            buffer = new byte[Math.Max(most, 4096)];
            if (buffer.Length <= 65536) t_logcat = buffer;
        }
        int tagLength = Encoding.UTF8.GetBytes(tag.AsSpan(0, area), buffer);
        buffer[tagLength] = 0;
        int text = tagLength + 1, end = text;
        if (area < tag.Length)
        {
            end += Encoding.UTF8.GetBytes(tag.AsSpan(area), buffer.AsSpan(end));
            buffer[end++] = (byte)' ';
        }
        end += Encoding.UTF8.GetBytes(message, buffer.AsSpan(end));
        buffer.AsSpan(text, end - text).Replace((byte)0, (byte)' ');
        buffer[end] = 0;
        if (_path != null && _copying && message.Length < 4000) // (logcat splits longer ones; those few come in twice)
        {
            Expect(buffer.AsSpan(0, tagLength), buffer.AsSpan(text, end - text));
        }
        int priority = level switch { AppLog.Level.Debug => 3, AppLog.Level.Info => 4, AppLog.Level.Warn => 5, _ => 6 };
        if (!_noLiblog)
        {
            try
            {
                fixed (byte* p = buffer) LogcatWrite(priority, p, p + text);
                return;
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                _noLiblog = true;
            }
        }
        AndroidLog.WriteLine((Android.Util.LogPriority)priority, tag[..area], area < tag.Length ? tag[area..] + " " + message : message);
    }

    // the lines logcat will show for this text (one per line of it) are in the file already
    static void Expect(ReadOnlySpan<byte> tag, ReadOnlySpan<byte> text)
    {
        lock (_echo)
        {
            if (_echo.Count > 20000)
            {
                _echo.Clear(); // (logcat dropped some: forget, at worst a few lines twice)
            }
            while (true)
            {
                int nl = text.IndexOf((byte)'\n');
                ulong key = EchoKey(tag, nl < 0 ? text : text[..nl]);
                _echo[key] = _echo.GetValueOrDefault(key) + 1;
                if (nl < 0) return;
                text = text[(nl + 1)..];
            }
        }
    }

    // (FNV-1a; two lines with one key would only leave a logcat line out of the copy)
    static ulong EchoKey(ReadOnlySpan<byte> tag, ReadOnlySpan<byte> line)
    {
        ulong h = 14695981039346656037UL;
        foreach (byte b in tag) h = (h ^ b) * 1099511628211UL;
        h = (h ^ 1) * 1099511628211UL;
        foreach (byte b in line) h = (h ^ b) * 1099511628211UL;
        return h;
    }

    // full queue (disk stuck): the line is dropped and counted, and Drain writes the count once it catches up
    static void Add(string line) => Add(new FileLine(line, default, 0, ' ', "", ""));

    static void Add(in FileLine line)
    {
        if (!_lines.TryAdd(line))
        {
            Interlocked.Increment(ref _dropped);
        }
    }

    // this run's whole log so far (SHARE LOG, crash reports): waits a moment for queued lines to reach the file; null
    // when there's no log file
    public static string? ReadAll(int maxChars = 0)
    {
        if (_path == null)
        {
            return null;
        }
        for (int i = 0; i < 50 && _lines.Count > 0; i++)
        {
            Thread.Sleep(10);
        }
        Thread.Sleep(20); // (the writer flushes once its queue is empty)
        try
        {
            using var reader = new StreamReader(new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite), Encoding.UTF8);
            if (maxChars > 0 && reader.BaseStream.Length > maxChars)
            {
                reader.BaseStream.Seek(-maxChars, SeekOrigin.End);
                reader.ReadLine(); // (a part line)
            }
            return reader.ReadToEnd();
        }
        catch (Exception ex)
        {
            return $"(log file unreadable: {ex.Message})";
        }
    }

    // the run before this one (log.1.txt; its last maxChars when bigger), or null when there's none: SHARE LOG sends it
    // too, since a player often restarts the app after a bad match before sharing
    public static string? PreviousPath => _path == null ? null
        : System.IO.Path.Combine(System.IO.Path.GetDirectoryName(_path)!, System.IO.Path.GetFileNameWithoutExtension(_path) + ".1.txt");

    public static string? ReadPrevious(int maxChars) => ReadTail(PreviousPath, maxChars);

    // the keyframe service's log (its own process, log-replayprep.txt beside this one), for SHARE LOG
    public static string? ServicePath => _path == null ? null : System.IO.Path.Combine(System.IO.Path.GetDirectoryName(_path)!, "log-replayprep.txt");

    public static string? ReadService(int maxChars) => ReadTail(ServicePath, maxChars);

    static string? ReadTail(string? path, int maxChars)
    {
        if (path == null || !File.Exists(path))
        {
            return null;
        }
        try
        {
            using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite), Encoding.UTF8);
            if (reader.BaseStream.Length > maxChars)
            {
                reader.BaseStream.Seek(-maxChars, SeekOrigin.End);
                reader.ReadLine(); // (a part line)
                return $"(its first {reader.BaseStream.Length - maxChars:N0} bytes left out)\n" + reader.ReadToEnd();
            }
            return reader.ReadToEnd();
        }
        catch (Exception ex)
        {
            return $"(log file unreadable: {ex.Message})";
        }
    }

    // `logcat -v threadtime --pid=<ours>` (from this process's first line, then live) into the file, minus the lines
    // Write already put there. Lines look like "MM-DD HH:MM:SS.mmm  pid  tid L tag: message"; they go in as the file's
    // other lines, "<ISO time>  tid L tag: message [logcat]" (their own time, so they can sit a few ms out of order)
    // whether Write already put this logcat line in the file (its EchoKey is waiting): _logcatLine's tag and text, read in
    // place. Only the logcat thread calls it
    static bool Echoed(ReadOnlySpan<byte> line)
    {
        int i = 0;
        for (int field = 0; field < 4; field++) // date, time, pid, tid
        {
            while (i < line.Length && line[i] != ' ') i++;
            while (i < line.Length && line[i] == ' ') i++;
        }
        i += 2; // the level and its space
        if (i >= line.Length) return false;
        int colon = line[i..].IndexOf(": "u8);
        if (colon < 0) return false;
        ulong key = EchoKey(line.Slice(i, colon).TrimEnd((byte)' '), line[(i + colon + 2)..]);
        lock (_echo)
        {
            if (!_echo.TryGetValue(key, out int n)) return false;
            if (n <= 1) _echo.Remove(key);
            else _echo[key] = n - 1;
            return true;
        }
    }

    static void CopyLogcat()
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo("logcat", $"-v threadtime --pid={Android.OS.Process.MyPid()}")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
            };
            using var p = System.Diagnostics.Process.Start(psi);
            if (p == null)
            {
                return;
            }
            // read as bytes, a line at a time in one kept buffer: nearly every line is an echo, found without a string
            Stream logcat = p.StandardOutput.BaseStream;
            var buffer = new byte[65536];
            int have = 0, read;
            while ((read = logcat.Read(buffer, have, buffer.Length - have)) > 0)
            {
                have += read;
                int start = 0, nl;
                while ((nl = buffer.AsSpan(start, have - start).IndexOf((byte)'\n')) >= 0)
                {
                    CopyLine(buffer.AsSpan(start, nl));
                    start += nl + 1;
                }
                if (start == 0 && have == buffer.Length) start = have; // (a line longer than the buffer: left out)
                buffer.AsSpan(start, have - start).CopyTo(buffer);
                have -= start;
            }
        }
        catch (Exception ex)
        {
            AndroidLog.Warn("MPHLog", "logcat copy stopped: " + ex.Message);
        }
    }

    static void CopyLine(ReadOnlySpan<byte> bytes)
    {
        if (Echoed(bytes)) return;
        string line = Encoding.UTF8.GetString(bytes).TrimEnd('\r');
        System.Text.RegularExpressions.Match m = _logcatLine.Match(line);
        if (!m.Success) return; // ("--------- beginning of main" and the like)
        string tag = m.Groups[6].Value, text = m.Groups[7].Value;
        Add(LogFormat.Line(LogcatStamp(m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value), m.Groups[4].Value,
            m.Groups[5].Value[0], tag, text + " [logcat]"));
    }

    // a logcat line's "MM-DD HH:MM:SS.mmm" as LogFormat's ISO time (logcat has no year: this one, or last year's for a
    // December line read in January)
    static string LogcatStamp(string month, string day, string time)
    {
        try
        {
            DateTime now = DateTime.Now;
            DateTime t = DateTime.ParseExact($"{now.Year}-{month}-{day} {time}", "yyyy-MM-dd HH:mm:ss.fff",
                System.Globalization.CultureInfo.InvariantCulture);
            if (t > now.AddDays(1))
            {
                t = t.AddYears(-1);
            }
            return LogFormat.Stamp(new DateTimeOffset(t, TimeZoneInfo.Local.GetUtcOffset(t)));
        }
        catch
        {
            return $"{month}-{day} {time}";
        }
    }

    // the app's last few process exits as Android recorded them (ApplicationExitInfo, API 30+): reason, signal or exit
    // code, memory, and for an ANR the system's thread dump (text; native crashes' trace is a binary tombstone, left out)
    static void LastExits(Context context)
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(30))
        {
            return;
        }
        try
        {
            var am = (Android.App.ActivityManager?)context.GetSystemService(Context.ActivityService);
            var exits = am?.GetHistoricalProcessExitReasons(context.PackageName, 0, 4);
            if (exits == null)
            {
                return;
            }
            foreach (Android.App.ApplicationExitInfo e in exits)
            {
                int reason = (int)e.Reason;
                string name = ExitReasonName(reason);
                Add(LogFormat.Line(LogFormat.Stamp(), "", 'I', "MPHExit", $"{LogFormat.Stamp(DateTimeOffset.FromUnixTimeMilliseconds(e.Timestamp).ToLocalTime())} "
                    + $"{e.ProcessName} pid {e.Pid}: {name}, status {e.Status}, importance {e.Importance}, pss {e.Pss / 1024} MB, rss {e.Rss / 1024} MB"
                    + (string.IsNullOrEmpty(e.Description) ? "" : ", " + e.Description)));
                if (reason == 6 && OperatingSystem.IsAndroidVersionAtLeast(31))
                {
                    using Stream? trace = e.TraceInputStream;
                    if (trace != null)
                    {
                        using var reader = new StreamReader(trace);
                        string text = reader.ReadToEnd();
                        if (text.Length > 200_000)
                        {
                            text = text.Substring(0, 200_000) + "\n(trace cut at 200 KB)";
                        }
                        foreach (string line in text.Split('\n'))
                        {
                            Add(LogFormat.Line(LogFormat.Stamp(), "", 'I', "MPHExit", "  " + line.TrimEnd('\r')));
                        }
                    }
                }
            }
        }
        catch (Exception ex)
        {
            Add(LogFormat.Line(LogFormat.Stamp(), "", 'W', "MPHExit", "exit reasons unavailable: " + ex.Message));
        }
    }

    // ApplicationExitInfo.REASON_* in words (MPHExit lines, CrashLog.ReportLastExit)
    internal static string ExitReasonName(int reason) => reason switch
    {
        1 => "exited itself", 2 => "killed by a signal", 3 => "low memory kill", 4 => "crash (Java/.NET)",
        5 => "native crash", 6 => "ANR (not responding)", 7 => "start-up failed", 8 => "permission changed",
        9 => "too much resource use", 10 => "user requested", 11 => "user stopped (swiped/force stop)",
        12 => "a dependency died", 13 => "other", 14 => "frozen", 15 => "package state changed",
        16 => "app updated", _ => "reason " + reason,
    };

    // a log file's first characters (its title line: the run id and start), or null
    internal static string? ReadHead(string? path, int maxChars)
    {
        if (path == null || !File.Exists(path)) return null;
        try
        {
            using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite), Encoding.UTF8);
            var buf = new char[maxChars];
            int n = reader.ReadBlock(buf, 0, maxChars);
            return new string(buf, 0, n);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    static void Drain(StreamWriter file)
    {
        long bytes = 0;
        try
        {
            foreach (FileLine line in _lines.GetConsumingEnumerable())
            {
                if (bytes > MaxBytes)
                {
                    continue;
                }
                int dropped = Interlocked.Exchange(ref _dropped, 0);
                if (dropped > 0)
                {
                    file.WriteLine(LogFormat.Line(LogFormat.Stamp(), "", 'W', "MPHLog", $"{dropped} lines dropped here (the log queue was full)"));
                }
                if (line.Text is string text)
                {
                    file.WriteLine(text);
                    bytes += text.Length + 1;
                }
                else
                {
                    bytes += LogFormat.WriteLine(file, line.Time, line.Tid, line.Level, line.Tag, line.Message) + 1;
                }
                if (bytes > MaxBytes)
                {
                    file.WriteLine(LogFormat.Line(LogFormat.Stamp(), "", 'W', "MPHLog", $"log file full ({MaxBytes >> 20} MB), the rest of this run is in logcat only"));
                }
                if (_lines.Count == 0)
                {
                    file.Flush(); // a crash or a kill loses at most the lines still queued
                }
            }
        }
        catch (Exception ex)
        {
            AndroidLog.Warn("MPHLog", "log file writer stopped: " + ex.Message);
        }
    }

    // Console.WriteLine (the sim's own debug lines): to logcat as before (tag DOTNET) and to the file
    public sealed class ConsoleWriter : TextWriter
    {
        readonly StringBuilder _line = new();
        public override Encoding Encoding => Encoding.UTF8;

        public override void Write(char value)
        {
            if (value == '\n')
            {
                Emit();
            }
            else if (value != '\r')
            {
                _line.Append(value);
            }
        }

        public override void Write(string? value)
        {
            if (value == null)
            {
                return;
            }
            int start = 0;
            for (int i = 0; i < value.Length; i++)
            {
                if (value[i] == '\n')
                {
                    _line.Append(value, start, i - start);
                    Emit();
                    start = i + 1;
                }
            }
            _line.Append(value, start, value.Length - start);
        }

        public override void WriteLine(string? value)
        {
            Write(value);
            Emit();
        }

        public override void Flush()
        {
            if (_line.Length > 0)
            {
                Emit();
            }
        }

        void Emit()
        {
            int n = _line.Length;
            if (n > 0 && _line[n - 1] == '\r')
            {
                _line.Length = n - 1;
            }
            string text = _line.ToString();
            _line.Clear();
            string tag = LogFormat.ConsoleTag(text); // (network lines get [net])
            AndroidFileLog.Write(AppLog.Level.Info, tag, text);
        }
    }
}
