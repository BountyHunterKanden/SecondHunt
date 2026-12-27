using System.Text;
using Android.Content;
using Android.Runtime;
using LogFormat = MphRecomp.App.Platform.LogFormat;

namespace MphRecomp.App;

// The app's Application: installs the crash log before any activity starts (public beta audit S2).
[Application(Name = "com.mphrecomp.app.MphApp")]
public class MphApp : Application
{
    public MphApp(IntPtr handle, JniHandleOwnership ownership) : base(handle, ownership) { }

    public override void OnCreate()
    {
        base.OnCreate();
        // every text format (setup lines, settings, saves, net messages) is invariant, like the PC tools: a Finnish
        // phone wrote -1 as "−1" (U+2212) and crashed match start (10-16); the UI is English, so nothing visible changes
        System.Globalization.CultureInfo.DefaultThreadCurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        CrashLog.Install(this);
        AndroidPlatform.Install(this); // the shared app layer's logging, audio output, images and caches
        VoiceAndroid.Install(this); // online voice chat (O8): follows online games, idle otherwise
        // device bans (10-09): ANDROID_ID, scrambled before it's sent; a ban then survives clearing data / reinstalling
        MphRecomp.Online.DeviceTag.SetRawId(Android.Provider.Settings.Secure.GetString(ContentResolver, Android.Provider.Settings.Secure.AndroidId));
        MphRecomp.Config.RecompSettings.PublicBuild = BuildFlags.Public;
        MphRecomp.Frontend.RecompMenus.PadConnected = MatchTouchOverlay.HasGameController; // (the settings tabs' L1 / R1)
        MphRecomp.Config.RecompSettings.AppId = PackageName ?? MphRecomp.Config.RecompSettings.AppId;
        InstallUpdateHost();
        // dev builds: `adb push` a one-line test_server.txt (a test hub's ws:// URL) into the external files dir and the
        // online menus use that hub instead of the public one (the netcode phase tests, 11-13); the public app never reads it
        if (!BuildFlags.Public) MphRecomp.Frontend.RecompMenus.OnlineServerOverride = TestServer();
        // dev builds: an `adb push`ed player_host.txt (any content) makes this device host its online games itself, as when the
        // server can't serve them (the fallback netcode's phone tests, 11-27; OnlineMatch.DevPlayerHost)
        if (!BuildFlags.Public) MphRecomp.Multiplayer.Net.OnlineMatch.DevPlayerHost = DevFileExists("player_host.txt");
        CrashLog.LogRun(this); // the log's MPHRun lines: run id, build, device, ROM, settings (log parity 11-16)
        if (!BuildFlags.Public) DevCrashTest();
    }

    // dev builds: an `adb push`ed crash_test.txt (its content: seconds to wait, default 10) makes the game's process die in
    // native code once, inside a breadcrumb step, to check the next start's crash report (12-10, CrashLog.ReportLastExit:
    // the exit reason, the tombstone, the breadcrumbs). The file goes first, so it crashes once, never in a loop
    void DevCrashTest()
    {
        try
        {
            if (OperatingSystem.IsAndroidVersionAtLeast(28) && Application.ProcessName != PackageName) return;
            string path = Path.Combine(GetExternalFilesDir(null)?.AbsolutePath ?? FilesDir!.AbsolutePath, "crash_test.txt");
            if (!File.Exists(path)) return;
            // once per pushed file: an adb-pushed file belongs to the shell and the app may not delete it (seen on the
            // Odin 12-10), so its time goes in the app's own files first and a file already tried is left alone
            string stamp = File.GetLastWriteTimeUtc(path).Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture);
            string tried = Path.Combine(FilesDir!.AbsolutePath, "crash_test_tried.txt");
            if (File.Exists(tried) && File.ReadAllText(tried).Trim() == stamp)
            {
                Android.Util.Log.Info("MPHCrash", "crash_test.txt: already tried (push it again to crash again)");
                return;
            }
            File.WriteAllText(tried, stamp);
            int seconds = int.TryParse(File.ReadAllText(path).Trim(), out int s) && s > 0 ? s : 10;
            try { File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            Android.Util.Log.Warn("MPHCrash", $"crash_test.txt: a native crash in {seconds} s (dev test)");
            new Thread(() =>
            {
                Thread.Sleep(seconds * 1000);
                using (MphRecomp.Diagnostics.CrashCrumb.Step("dev crash test (crash_test.txt): libc abort()"))
                {
                    LibcAbort();
                }
            }) { IsBackground = true, Name = "crash-test" }.Start();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Android.Util.Log.Warn("MPHCrash", "crash_test.txt: not run: " + ex.Message);
        }
    }

    [System.Runtime.InteropServices.DllImport("libc", EntryPoint = "abort")]
    static extern void LibcAbort();

    string? TestServer()
    {
        try
        {
            string path = Path.Combine(GetExternalFilesDir(null)?.AbsolutePath ?? FilesDir!.AbsolutePath, "test_server.txt");
            if (!File.Exists(path)) return null;
            string url = File.ReadAllText(path).Trim();
            if (!Uri.TryCreate(url, UriKind.Absolute, out Uri? uri) || (uri.Scheme != "ws" && uri.Scheme != "wss")) return null;
            Android.Util.Log.Info("MPHOnline", "test server " + url);
            return url;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
    }

    bool DevFileExists(string name)
    {
        try
        {
            bool on = File.Exists(Path.Combine(GetExternalFilesDir(null)?.AbsolutePath ?? FilesDir!.AbsolutePath, name));
            if (on) Android.Util.Log.Info("MPHOnline", name + ": this device hosts its online games itself");
            return on;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    // RECOMP SETTINGS > UPDATES (Core Update/): this build's version and its installer (AndroidUpdater)
    void InstallUpdateHost()
    {
        try
        {
            string name = PackageName!;
            Android.Content.PM.PackageInfo info = OperatingSystem.IsAndroidVersionAtLeast(33)
                ? PackageManager!.GetPackageInfo(name, Android.Content.PM.PackageManager.PackageInfoFlags.Of(0L))!
                : PackageManager!.GetPackageInfo(name, 0)!;
            MphRecomp.Update.UpdateHost.AppVersion = info.VersionName ?? "0.0.0";
        }
        catch (Exception ex) { Android.Util.Log.Warn("MPHUpdate", "no version name: " + ex.Message); }
        MphRecomp.Update.UpdateHost.Platform = MphRecomp.Update.UpdatePlatform.Android;
        // dev builds: `adb push` a one-line update_feed.txt (a test server's base URL) into the external files dir
        MphRecomp.Update.UpdateHost.DevFeedFile = BuildFlags.Public
            ? null
            : Path.Combine(GetExternalFilesDir(null)?.AbsolutePath ?? FilesDir!.AbsolutePath, "update_feed.txt");
        Context app = ApplicationContext!;
        MphRecomp.Update.UpdateHost.Installer = new AndroidUpdater(app); // the game installs updates itself (owner 10-06)
        MphRecomp.Update.UpdateHost.OpenUrl = url =>
        {
            try
            {
                var view = new Intent(Intent.ActionView, Android.Net.Uri.Parse(url));
                view.AddFlags(ActivityFlags.NewTask); // started from the application, not an activity
                if (MphRecomp.Frontend.RecompMenus.DiscordInviteCode(url) != null)
                {
                    // a Discord invite opens in the Discord app when it's installed (its own invite screen), else the browser
                    try { app.StartActivity(new Intent(view).SetPackage("com.discord")); return; }
                    catch (ActivityNotFoundException) { }
                }
                app.StartActivity(view);
            }
            catch (ActivityNotFoundException) { Android.Util.Log.Warn("MPHUpdate", "no browser for " + url); }
        };
    }
}

// Crash reports for beta testers (public beta audit S2). An exception that would kill the app is written, with the
// build, the device and this process's last log lines, to <external files>/crash/crash-<time>.txt; then the app dies
// exactly as before (nothing is swallowed or retried). The owner pulls them from
// /sdcard/Android/data/com.mphrecomp.app/files/crash/; testers share the newest from the app (ShareIntent: plain text,
// so no FileProvider is needed; the UI's "share log" entry, S29). Keeps the newest 10. Only this process's own log is
// read (logcat --pid), so no other app's data ends up in a report.
public static class CrashLog
{
    const string Tag = "MPHCrash";
    const int Keep = 10;
    static string? _dir;
    static string _header = "";
    static string _app = "(version unknown)", _system = "";
    static string? _gameDir, _settingsPath;
    static Exception? _last;
    static int _writing;

    public static string? Folder => _dir;

    public static void Install(Context context)
    {
        try
        {
            _dir = Path.Combine(context.GetExternalFilesDir(null)?.AbsolutePath ?? context.FilesDir!.AbsolutePath, "crash");
            _header = Header(context);
            string ext = context.GetExternalFilesDir(null)?.AbsolutePath ?? context.FilesDir!.AbsolutePath;
            _gameDir = context.FilesDir?.AbsolutePath;
            _settingsPath = Path.Combine(ext, "recomp_settings.json");
        }
        catch (Exception e) { Android.Util.Log.Warn(Tag, "crash log not set up: " + e.Message); }
        // the same exception can arrive through both: the JNI boundary first (a throw inside a Java callback such as
        // GLSurfaceView.Renderer.OnDrawFrame), then the AppDomain as the process goes down
        AndroidEnvironment.UnhandledExceptionRaiser += (_, e) => Write(e.Exception, "unhandled, crossing into Java");
        AppDomain.CurrentDomain.UnhandledException += (_, e) =>
            Write(e.ExceptionObject as Exception, e.IsTerminating ? "unhandled" : "unhandled, not terminating");
        // not fatal (the runtime ignores these): log only
        TaskScheduler.UnobservedTaskException += (_, e) => Android.Util.Log.Warn(Tag, "unobserved task exception: " + e.Exception);
    }

    // the run's MPHRun lines in its log (LogFormat: the same lines as Windows), once the app layer's log is up
    public static void LogRun(Context context)
    {
        try { LogFormat.LogRun(_app, _system, _gameDir, _settingsPath); }
        catch (Exception e) { Android.Util.Log.Warn(Tag, "run lines not written: " + e.Message); }
    }

    // a report's first lines: what it is, when, the run
    static void Title(StringBuilder sb, string what)
    {
        sb.AppendLine($"MPH Recomp {what}, {LogFormat.Stamp()}");
        sb.AppendLine($"run: {LogFormat.RunId}, started {LogFormat.Stamp(LogFormat.Started)}");
    }

    // the newest report's path, or null
    public static string? LatestPath()
    {
        if (_dir == null || !System.IO.Directory.Exists(_dir)) return null;
        return System.IO.Directory.GetFiles(_dir, "crash-*.txt").OrderByDescending(f => f, StringComparer.Ordinal).FirstOrDefault();
    }

    // a report newer than the last one the player was shown (for a "the game closed unexpectedly, share the report?"
    // prompt on the next start); MarkSeen after offering it
    public static bool HasUnseen()
    {
        string? latest = LatestPath();
        if (latest == null) return false;
        string seen = Path.Combine(_dir!, "seen.txt");
        return !File.Exists(seen) || File.ReadAllText(seen).Trim() != Path.GetFileName(latest);
    }

    public static void MarkSeen()
    {
        string? latest = LatestPath();
        if (latest != null) File.WriteAllText(Path.Combine(_dir!, "seen.txt"), Path.GetFileName(latest));
    }

    // a share carrying the newest report as plain text (GameActivity's sheet), or null if there is none
    public static Intent? ShareIntent(out string full)
    {
        full = "";
        string? latest = LatestPath();
        if (latest == null) return null;
        var send = new Intent(Intent.ActionSend);
        send.SetType("text/plain");
        send.PutExtra(Intent.ExtraSubject, "MPH Recomp crash report " + Path.GetFileNameWithoutExtension(latest));
        full = File.ReadAllText(latest);
        send.PutExtra(Intent.ExtraText, ForIntent(full));
        return send;
    }

    // a share intent's text goes through the Binder (about 1 MB for the whole process, less for the share sheet): the
    // Odin's 3000-line log was 530 KB and the sheet failed with TransactionTooLargeException (2026-10-23). The intent
    // carries the report's top (build + device) and its newest lines; "Save to Downloads" writes the whole text
    const int IntentTextMax = 100_000, IntentTextHead = 2_000;

    internal static string ForIntent(string text)
    {
        if (text.Length <= IntentTextMax) return text;
        int headEnd = text.IndexOf('\n', IntentTextHead);
        if (headEnd < 0 || headEnd > IntentTextHead + 500) headEnd = IntentTextHead;
        int tailStart = text.Length - (IntentTextMax - headEnd);
        int tailLine = text.IndexOf('\n', tailStart);
        if (tailLine >= 0) tailStart = tailLine + 1;
        return text.Substring(0, headEnd) + $"\n... ({tailStart - headEnd:N0} characters left out of the middle; Save to Downloads has the whole log) ...\n" + text.Substring(tailStart);
    }

    // RECOMP SETTINGS > SHARE LOG (2026-10-19, a device can share its log without a crash): this run's report
    // now -- the build, the device and this process's last log lines (the match's network and prediction lines with them) --
    // kept beside the crash reports as log-<time>.txt and shared as plain text, as a crash report is
    public static Intent? ShareLogIntent(out string full)
    {
        full = "";
        try
        {
            string text = full = LogReport();
            var send = new Intent(Intent.ActionSend);
            send.SetType("text/plain");
            send.PutExtra(Intent.ExtraSubject, $"MPH Recomp log {DateTime.Now:yyyy-MM-dd HH:mm}");
            send.PutExtra(Intent.ExtraText, ForIntent(text));
            return send;
        }
        catch (Exception e)
        {
            Android.Util.Log.Warn(Tag, "log report failed: " + e.Message);
            return null;
        }
    }

    // this run's report now (SHARE LOG's text; SAVE LOG writes it to Downloads: GameActivity.SaveLog), also kept beside the
    // crash reports as log-<time>.txt
    public static string LogReport()
    {
        var sb = new StringBuilder();
        // (no "no crash" here: players share a log after something went wrong, and the run before is often the crash)
        Title(sb, "log (shared by the player)");
        sb.Append(_header);
        try
        {
            foreach (string line in LogFormat.RunLines(_app, _system, _gameDir, _settingsPath).Skip(3))
            {
                sb.AppendLine(line); // rom and settings, as they are now
            }
        }
        catch (Exception e) { sb.AppendLine("settings: (unreadable: " + e.Message + ")"); }
        // the whole run from the app's log file (11-04: logcat's shared buffer had dropped the start of a match by the
        // time SHARE LOG was tapped); logcat's last lines when there's no file
        string? whole = AndroidFileLog.ReadAll();
        if (whole != null)
        {
            // the run before too (11-06): players often restart after a bad match and share from the new run. It goes
            // first so the file reads in order, and ForIntent's cut takes its middle before this run's lines
            string? previous = AndroidFileLog.ReadPrevious(PreviousRunMax);
            if (previous != null)
            {
                sb.AppendLine().AppendLine("--- the run before this one (" + AndroidFileLog.PreviousPath + ") ---").AppendLine(previous);
            }
            string? service = AndroidFileLog.ReadService(ServiceLogMax);
            if (service != null)
            {
                sb.AppendLine().AppendLine("--- replay keyframe service, its latest run (" + AndroidFileLog.ServicePath + ") ---").AppendLine(service);
            }
            sb.AppendLine().AppendLine("--- this run's log (" + AndroidFileLog.Path + ") ---").AppendLine(whole);
        }
        else
        {
            sb.AppendLine().AppendLine("--- last log lines (this process only) ---").AppendLine(LastLogLines(LogLines));
        }
        string text = sb.ToString();
        if (_dir != null)
        {
            System.IO.Directory.CreateDirectory(_dir);
            File.WriteAllText(Path.Combine(_dir, $"log-{DateTime.Now:yyyyMMdd-HHmmss}.txt"), text);
            foreach (string old in System.IO.Directory.GetFiles(_dir, "log-*.txt").OrderByDescending(f => f, StringComparer.Ordinal).Skip(Keep))
            {
                try { File.Delete(old); } catch { }
            }
        }
        return text;
    }

    // (a whole match's network lines, a few hundred KB: too big for a share intent's text, see ForIntent)
    const int LogLines = 3000; // (logcat fallback only)
    const int ServiceLogMax = 1_000_000;
    const int PreviousRunMax = 8_000_000; // chars of the run before (a long session's whole log is a few MB at most)

    static void Write(Exception? ex, string kind)
    {
        if (ex == null || _dir == null || ReferenceEquals(ex, _last)) return;
        if (Interlocked.Exchange(ref _writing, 1) == 1) return;
        try
        {
            _last = ex;
            System.IO.Directory.CreateDirectory(_dir);
            var sb = new StringBuilder();
            Title(sb, "crash report");
            sb.AppendLine($"kind: {kind}; thread: {Thread.CurrentThread.Name ?? "(unnamed)"} #{Environment.CurrentManagedThreadId}");
            sb.Append(_header);
            sb.AppendLine().AppendLine(ex.ToString());
            string? tail = AndroidFileLog.ReadAll(200_000); // (the log file's last ~200 KB; logcat's when there's no file)
            sb.AppendLine().AppendLine("--- last log lines (this process only) ---").AppendLine(tail ?? LastLogLines(400));
            string path = Path.Combine(_dir, $"crash-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
            File.WriteAllText(path, sb.ToString());
            Android.Util.Log.Error(Tag, "crash report written: " + path);
            Prune();
        }
        catch (Exception e)
        {
            try { Android.Util.Log.Error(Tag, "crash report failed: " + e.Message); } catch { }
        }
        finally { Interlocked.Exchange(ref _writing, 0); }
    }

    // (owner 12-10 "build all five", item a) the start after a native crash, an ANR or a kill on screen: Android's record of
    // how the game's last process ended becomes a crash report, as a C# crash's is (a GPU driver crash killed AB's app at
    // every start and OPEN CRASH LOG said "Nothing has crashed", 12-07). With it: (b) a native crash's tombstone read
    // (signal, abort message, the crashing thread's libraries and functions: Core Diagnostics/Tombstone), (c) what the
    // game was doing (CrashCrumb), and that run's log tail. The main menu then offers it (FrontendSession.TickCrashNotice).
    // Once per exit (exit_seen.txt); not when that run's C# report already exists (a .NET crash ends in abort() too).
    public static void ReportLastExit(Context context)
    {
        if (_dir == null || !OperatingSystem.IsAndroidVersionAtLeast(30)) return;
        try
        {
            var am = (Android.App.ActivityManager?)context.GetSystemService(Context.ActivityService);
            var exits = am?.GetHistoricalProcessExitReasons(context.PackageName, 0, 8);
            Android.App.ApplicationExitInfo? last = exits?.Where(e => e.ProcessName == context.PackageName)
                .OrderByDescending(e => e.Timestamp).FirstOrDefault();
            if (last == null) return;
            System.IO.Directory.CreateDirectory(_dir);
            string seenPath = Path.Combine(_dir, "exit_seen.txt");
            long seen = File.Exists(seenPath) && long.TryParse(File.ReadAllText(seenPath).Trim(), out long sn) ? sn : 0;
            if (last.Timestamp <= seen) return;
            File.WriteAllText(seenPath, last.Timestamp.ToString(System.Globalization.CultureInfo.InvariantCulture));
            int reason = (int)last.Reason;
            bool onScreen = last.Importance <= 125; // IMPORTANCE_FOREGROUND (100) or FOREGROUND_SERVICE (125)
            if (!(reason is 5 or 6 || (reason is 2 or 3 or 9 or 13 && onScreen))) return;
            // the run that ended: the log before this one (AndroidFileLog rotated it at this start)
            string? head = AndroidFileLog.ReadHead(AndroidFileLog.PreviousPath, 4000);
            (string? run, DateTimeOffset? started) = head != null ? MphRecomp.Diagnostics.PcExitCheck.Title(head) : (null, null);
            DateTime ended = DateTimeOffset.FromUnixTimeMilliseconds(last.Timestamp).UtcDateTime;
            if (started is DateTimeOffset st && System.IO.Directory.GetFiles(_dir, "crash-*.txt").Any(f =>
            {
                DateTime w = File.GetLastWriteTimeUtc(f);
                return w >= st.UtcDateTime && w <= ended.AddSeconds(10);
            }))
            {
                Android.Util.Log.Info(Tag, $"last run {run} ended ({AndroidFileLog.ExitReasonName(reason)}) after its C# crash report: no second report");
                return;
            }
            string name = AndroidFileLog.ExitReasonName(reason);
            var sb = new StringBuilder();
            Title(sb, $"crash report (written at the next start: {name})");
            sb.AppendLine($"crashed run: {run ?? "(its log has no title)"}{(started is DateTimeOffset s0 ? ", started " + LogFormat.Stamp(s0) : "")}");
            sb.AppendLine($"how it ended (Android's record): {name} at {LogFormat.Stamp(DateTimeOffset.FromUnixTimeMilliseconds(last.Timestamp).ToLocalTime())}, "
                + $"status {last.Status}{(reason == 5 ? " (the signal)" : "")}, importance {last.Importance}{(onScreen ? " (on screen)" : "")}, "
                + $"pss {last.Pss / 1024} MB, rss {last.Rss / 1024} MB" + (string.IsNullOrEmpty(last.Description) ? "" : ", " + last.Description));
            sb.Append(_header);
            if (reason is 5 or 6 && OperatingSystem.IsAndroidVersionAtLeast(31))
            {
                byte[]? trace = null;
                try
                {
                    using Stream? stream = last.TraceInputStream;
                    if (stream != null)
                    {
                        using var ms = new MemoryStream();
                        stream.CopyTo(ms);
                        trace = ms.ToArray();
                    }
                }
                catch (Exception ex) when (ex is IOException or Java.Lang.Exception) { sb.AppendLine("(its trace couldn't be read: " + ex.Message + ")"); }
                if (trace == null || trace.Length == 0) sb.AppendLine().AppendLine("(Android kept no trace for it)");
                else if (reason == 5) sb.AppendLine().AppendLine("--- the native crash (Android's tombstone) ---").Append(MphRecomp.Diagnostics.Tombstone.Describe(trace));
                else
                {
                    string text = Encoding.UTF8.GetString(trace, 0, Math.Min(trace.Length, 150_000));
                    sb.AppendLine().AppendLine("--- the ANR's thread dump (Android's" + (trace.Length > 150_000 ? ", its first 150 KB" : "") + ") ---").AppendLine(text);
                }
            }
            sb.AppendLine().AppendLine("--- what the game was doing (breadcrumbs) ---").Append(MphRecomp.Diagnostics.CrashCrumb.Describe(MphRecomp.Diagnostics.CrashCrumb.Previous, run));
            string? tail = AndroidFileLog.ReadPrevious(200_000);
            sb.AppendLine().AppendLine($"--- the crashed run's log, its last 200 KB ({Path.GetFileName(AndroidFileLog.PreviousPath)}) ---").AppendLine(tail ?? "(no log file)");
            string path = Path.Combine(_dir, $"crash-{DateTime.Now:yyyyMMdd-HHmmss}.txt");
            File.WriteAllText(path, sb.ToString());
            Android.Util.Log.Warn(Tag, $"last run {run} ended without closing ({name}): crash report written: {path}");
            Prune();
        }
        catch (Exception ex)
        {
            try { Android.Util.Log.Warn(Tag, "last exit not reported: " + ex.Message); } catch { }
        }
    }

    static string Header(Context context)
    {
        var sb = new StringBuilder();
        try
        {
            string name = context.PackageName!;
            Android.Content.PM.PackageInfo info = OperatingSystem.IsAndroidVersionAtLeast(33)
                ? context.PackageManager!.GetPackageInfo(name, Android.Content.PM.PackageManager.PackageInfoFlags.Of(0L))!
                : context.PackageManager!.GetPackageInfo(name, 0)!;
            _app = $"{name} {info.VersionName} (vc {info.LongVersionCode}, {(BuildFlags.Public ? "public" : "dev")} build)";
        }
        catch { }
        sb.AppendLine("app: " + _app);
        string device = $"{Android.OS.Build.Manufacturer} {Android.OS.Build.Model} ({Android.OS.Build.Device}, {Android.OS.Build.Hardware})";
        string android = $"{Android.OS.Build.VERSION.Release} (API {(int)Android.OS.Build.VERSION.SdkInt}), "
            + $"abis {string.Join(",", Android.OS.Build.SupportedAbis ?? Array.Empty<string>())}";
        sb.AppendLine("device: " + device);
        sb.AppendLine("android: " + android);
        _system = $"{device}, Android {android}, {Environment.ProcessorCount} CPUs";
        return sb.ToString();
    }

    static string LastLogLines(int lines)
    {
        try
        {
            var psi = new System.Diagnostics.ProcessStartInfo("logcat", $"-d -t {lines} --pid={Android.OS.Process.MyPid()}")
            {
                RedirectStandardOutput = true,
                UseShellExecute = false,
            };
            using var p = System.Diagnostics.Process.Start(psi);
            if (p == null) return "(logcat unavailable)";
            Task<string> read = p.StandardOutput.ReadToEndAsync();
            if (!read.Wait(2000))
            {
                try { p.Kill(); } catch { }
                return "(logcat timed out)";
            }
            return read.Result;
        }
        catch (Exception e) { return "(logcat unavailable: " + e.Message + ")"; }
    }

    static void Prune()
    {
        foreach (string old in System.IO.Directory.GetFiles(_dir!, "crash-*.txt").OrderByDescending(f => f, StringComparer.Ordinal).Skip(Keep))
        {
            try { File.Delete(old); } catch { }
        }
    }
}
