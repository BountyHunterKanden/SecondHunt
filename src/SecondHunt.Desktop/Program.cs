using MphRecomp.App.Platform;
using MphRecomp.Config;
using MphRecomp.Update;

namespace SecondHunt.Desktop;

internal static class Program
{
#if MPH_LINUX
    [System.Runtime.InteropServices.DllImport("libc")]
    static extern int setenv(string name, string value, int overwrite);
#endif

    [STAThread] // the ROM file picker
    static int Main(string[] args)
    {
        // every text format is invariant, like the PC tools and the Android app (10-16: Finnish -1 = "−1" crash)
        System.Globalization.CultureInfo.DefaultThreadCurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        // after an in-game update: wait for the old process, clear its *.old files (DesktopUpdater)
        args = DesktopUpdater.AfterUpdate(args);
        // dev builds: --padtest [seconds] prints what SDL3 sees of the first pad (thread D, D6a)
        if (!BuildFlags.Public && args.Contains("--padtest")) return Sdl3Pads.Test(args);
        AppOptions options = AppOptions.Parse(args);
#if MPH_PUBLIC
        options.Launch = null; // a public build starts at the menus only (the launch shortcuts are for dev builds)
#endif
#if !MPH_LINUX
        System.Windows.Forms.Application.EnableVisualStyles(); // (the first start's data folder question: a task dialog)
#endif
#if MPH_LINUX
        // .NET ends the process without a word at its first encryption when there is no OpenSSL (2026-12-26): said here first
        // Newer systems (Fedora 45) have only OpenSSL 4, which .NET 9 uses when this variable names it, but doesn't look for.
        // (setenv: .NET's own SetEnvironmentVariable doesn't reach its native code)
        bool ssl = new[] { "libssl.so.3", "libssl.so.1.1" }.Any(f => System.Runtime.InteropServices.NativeLibrary.TryLoad(f, out _));
        if (!ssl && System.Runtime.InteropServices.NativeLibrary.TryLoad("libssl.so.4", out _))
            ssl = setenv("CLR_OPENSSL_VERSION_OVERRIDE", "4", 0) == 0;
        if (!ssl)
        {
            const string NoSsl = "Second Hunt needs OpenSSL, which isn't installed here.\n\nInstall the package named openssl or libssl3 with your system's software manager, then start the game again.";
            if (options.Background) Console.Error.WriteLine(NoSsl);
            else LinuxDialogs.Message(NoSsl, BuildFlags.AppName, error: true);
            return 1;
        }
#endif
        // a fresh install asks where its files go; a test run or replay prepare never does
        DesktopPaths.Init(options.Data, ask: !options.Background && !args.Contains("--replayprep") && !args.Contains("--movesolve")
            && !args.Contains("--keptcheck"));
        // --replayprep <replay> --sidecar <file>: this app as a replay's keyframe prepare, started by the game itself at a
        // low priority (ReplayPrepHost; thread B fast seeking): no window, its own log, gone when done
        int prep = Array.IndexOf(args, "--replayprep"), side = Array.IndexOf(args, "--sidecar");
        if (prep >= 0 && side >= 0 && prep + 1 < args.Length && side + 1 < args.Length)
        {
            DesktopLog.Init(DesktopPaths.Logs, "log-replayprep");
            RecompSettings.DesktopHost = true;
            DesktopLog.RunInfo();
            int modeAt = Array.IndexOf(args, "--mode"); // (the menus' check: MphRecomp Replay/ReplayProof.cs)
            string mode = modeAt >= 0 && modeAt + 1 < args.Length ? args[modeAt + 1] : "";
            return MphRecomp.App.ReplayPrepHost.Run(DesktopPaths.Game, DesktopPaths.Root, args[prep + 1], args[side + 1], mode: mode) == null ? 0 : 1;
        }
        // --keptcheck <token>: this app as the import copies' check after an update (KeptCheckHost, owner 2026-12-07), started
        // by the game at idle priority as soon as it starts: no window, its own log, gone when done
        int kept = Array.IndexOf(args, "--keptcheck");
        if (kept >= 0 && kept + 1 < args.Length)
        {
            DesktopLog.Init(DesktopPaths.Logs, "log-keptcheck");
            RecompSettings.DesktopHost = true;
            RecompSettings.PublicBuild = BuildFlags.Public; // (the items IMPORT GAMES offers)
            return MphRecomp.App.KeptCheckHost.Run(DesktopPaths.Game, DesktopPaths.Root, args[kept + 1]).StartsWith("done", StringComparison.Ordinal) ? 0 : 1;
        }
        // --movesolve <room> --worker <k>: this app as one of an arena import's bot move solve workers (BotMoveSolver.SolveWorker,
        // any-map plan A5, 12-04), started by the import at a low priority: no window, its own log, gone when done
        int solve = Array.IndexOf(args, "--movesolve"), worker = Array.IndexOf(args, "--worker");
        if (solve >= 0 && worker >= 0 && solve + 1 < args.Length && worker + 1 < args.Length
            && int.TryParse(args[solve + 1], out int solveRoom) && int.TryParse(args[worker + 1], out int solveWorker))
        {
            DesktopLog.Init(DesktopPaths.Logs, $"log-movesolve{solveWorker}");
            RecompSettings.DesktopHost = true;
            return MphRecomp.App.MoveSolveHost.Worker(DesktopPaths.Game, DesktopPaths.Root, solveRoom, solveWorker) == null ? 0 : 1;
        }
        DesktopLog.Init(DesktopPaths.Logs);
        DesktopCrashLog.Install();
        DesktopCrashLog.StartExitCheck(); // breadcrumbs, the exit check, the last run's report if it died (12-10)
        RecompSettings.PublicBuild = BuildFlags.Public;
        RecompSettings.DesktopHost = true;
        MphRecomp.Frontend.RecompMenus.PadConnected = () => DesktopInput.PadSeen;
        // the last run crashed: "share its crash report?" on the main menu, as on Android (owner 12-10 "Yes, add it")
        MphRecomp.Frontend.FrontendSession.CrashUnseen = DesktopCrashLog.HasUnseen;
        MphRecomp.Frontend.FrontendSession.CrashSeen = DesktopCrashLog.MarkSeen;
        MphRecomp.Frontend.RecompMenus.PadGyro = () => DesktopInput.PadGyroSeen;
        // SETTINGS > APP > FILES (GitHub #12): AppData or the game folder; a move happens at the next start
        MphRecomp.Frontend.RecompMenus.DataFolderPlace = () => DesktopPaths.Place;
        MphRecomp.Frontend.RecompMenus.DataFolderAsk = DesktopPaths.MoveQuestion;
        MphRecomp.Frontend.RecompMenus.DataFolderMove = DesktopPaths.RequestMove;
        RecompSettings.AppId = BuildFlags.AppName;
        DesktopLog.RunInfo(); // the log's MPHRun lines: run id, build, system, ROM, settings
        // RECOMP SETTINGS > UPDATES (Core Update/): this build's version and its installer; a dev build reads a test
        // server's base URL from update_feed.txt in its data folder
        UpdateHost.AppVersion = BuildFlags.Version;
        UpdateHost.Platform = UpdatePlatform.Windows;
        UpdateHost.DevFeedFile = BuildFlags.Public ? null : Path.Combine(DesktopPaths.Root, "update_feed.txt");
#if MPH_LINUX
        // an AppImage is one file the player keeps where they like, so the game doesn't replace it: a new version offers
        // its download page (Installer null). The signed update file has no Linux entry; the PC build's says there is one
#else
        UpdateHost.Installer = new DesktopUpdater(args); // the game installs updates itself (owner 10-06)
#endif
        UpdateHost.OpenUrl = url =>
        {
            try
            {
                // a Discord invite opens in the Discord app when it's installed (its own invite screen, no browser step)
                string? invite = MphRecomp.Frontend.RecompMenus.DiscordInviteCode(url);
                if (invite != null && DiscordAppInstalled()) url = "discord://-/invite/" + invite;
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
            }
            catch (Exception ex) { Log.Warn("MPHUpdate", $"couldn't open {url}: {ex.Message}"); }
        };
        // this app draws and plays everything itself: MphRead's own window, sound device and OpenAL stay closed
        MphRead.Scene.Headless = true;
        foreach (string note in DesktopPaths.Notes) Log.Info("MPHDesktop", note);
        Log.Info("MPHDesktop", $"data folder: {DesktopPaths.Root}");
        if (DesktopPaths.MoveResult is string moved && !options.Background)
        {
#if MPH_LINUX
            LinuxDialogs.Message(moved, BuildFlags.AppName);
#else
            System.Windows.Forms.MessageBox.Show(moved, BuildFlags.AppName, System.Windows.Forms.MessageBoxButtons.OK,
                System.Windows.Forms.MessageBoxIcon.Information);
#endif
        }
        try
        {
            DesktopPlatform.Install(options.Sound);
            using (var app = new DesktopApp(options))
            {
                DesktopImport.Install(app.Defer); // IMPORT GAMES' file dialog (between frames, on this STA thread)
                app.Run();
                MphRecomp.Frontend.FrontendSession.CloudFlush("app quit", wait: true); // (CLOUD SAVE: a last put)
            }
            DesktopPlatform.Shutdown();
            if (DesktopPaths.RestartPending) Restart(args);
            return 0;
        }
        catch (Exception ex)
        {
            string? report = DesktopCrashLog.Write(ex, "unhandled (main loop)");
            Log.Error("MPHDesktop", ex.ToString());
            string crash = $"{BuildFlags.AppName} closed because of an error:\n\n{ex.Message}\n\n"
                + (report != null ? $"A crash report was saved to\n{report}" : "No crash report could be saved.");
#if MPH_LINUX
            if (!options.Background) LinuxDialogs.Message(crash, BuildFlags.AppName, error: true);
            else Console.Error.WriteLine(crash);
#else
            System.Windows.Forms.MessageBox.Show(crash,
                BuildFlags.AppName, System.Windows.Forms.MessageBoxButtons.OK, System.Windows.Forms.MessageBoxIcon.Error);
#endif
            return 1;
        }
    }

    // after SETTINGS > APP > FILES: this exe again, which waits for this process (DesktopUpdater.AfterUpdate) and then moves
    // the data folder; if it can't start, the move happens whenever the game is opened next
    private static void Restart(string[] args)
    {
        try
        {
            // out of the data folder first: the new process inherits a handle to this one's current folder, and a folder
            // that's open can't be moved (11-09: "access is denied" moving PORTABLE -> APPDATA)
            Directory.SetCurrentDirectory(AppContext.BaseDirectory);
            var start = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, OperatingSystem.IsWindows() ? "SecondHunt.exe" : "SecondHunt"))
            {
                UseShellExecute = false,
                WorkingDirectory = AppContext.BaseDirectory
            };
            foreach (string a in args) start.ArgumentList.Add(a);
            start.ArgumentList.Add(DesktopUpdater.AfterUpdateArg);
            start.ArgumentList.Add(Environment.ProcessId.ToString());
            System.Diagnostics.Process.Start(start);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException)
        {
            Log.Warn("MPHDesktop", "restart for the data move failed: " + ex.Message);
        }
    }

    // the Discord app registers discord:// as `"...\Discord.exe" --url -- "%1"` and opens the link's path in its window
    // (discord://-/invite/CODE = its invite screen); an uninstalled app can leave the key behind, so the exe must exist
    private static bool DiscordAppInstalled()
    {
        if (!OperatingSystem.IsWindows()) return false; // (Linux: xdg-open finds the Discord app's handler itself)
        try
        {
            using var key = Microsoft.Win32.Registry.ClassesRoot.OpenSubKey(@"discord\shell\open\command");
            string cmd = (key?.GetValue(null) as string ?? "").Trim();
            string exe = cmd.StartsWith('"') ? cmd.Substring(1, Math.Max(0, cmd.IndexOf('"', 1) - 1)) : cmd.Split(' ')[0];
            return exe.Length > 0 && File.Exists(exe);
        }
        catch (Exception) { return false; }
    }
}
