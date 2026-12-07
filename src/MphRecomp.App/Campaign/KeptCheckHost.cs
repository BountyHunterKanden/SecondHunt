using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using MphRead;
using MphRecomp.Arenas;
using MphRecomp.Import;

namespace MphRecomp.App;

// The import copies' check in its own process (owner 2026-12-07 "cant we make this happen on install or something instead
// of when the game is loaded" -> "Yes, build it"; KeptCheckFiles says how the processes talk). Android runs it in its
// :keptcheck process (KeptCheckService, from the app or right after an update installs), the desktop as this app again
// with --keptcheck; both at background priority and with bot navigation on at most two cores, so a game being played in
// front keeps its frames (Odin vc 891 2026-12-07: in the game's process it took 6 cores for 9.4 s in Celestial Gateway).
public static class KeptCheckHost
{
    const string Tag = "MPHKeptCheck";

    // the check, here: game files set up as MoveSolveHost's; token = the run's (KeptCheckFiles.NewToken), written to the done
    // file when it ends however it ends; stopped = the platform's own stop (Android's job stopped). Returns why it ended.
    public static string Run(string filesDir, string dataDir, string token, Func<bool>? stopped = null)
    {
        var sw = Stopwatch.StartNew();
        long since = KeptCheckFiles.TokenTicks(token);
        string why;
        FileStream? held = null;
        try
        {
            // another run (the install's, or the app's) holds the lock: wait for it, then do what it left (usually nothing)
            bool waited = false;
            while ((held = KeptCheckFiles.TryLock(dataDir, out bool busy)) == null && busy)
            {
                if (KeptCheckFiles.StopAsked(dataDir, since) || stopped?.Invoke() == true) throw new OperationCanceledException();
                waited = true;
                Thread.Sleep(200);
            }
            if (waited) Log.Info(Tag, $"waited {sw.Elapsed.TotalSeconds:0.0} s for another run");
            if (KeptCheckFiles.StopAsked(dataDir, since) || stopped?.Invoke() == true) throw new OperationCanceledException();
            using var cts = new CancellationTokenSource();
            using var watch = new Timer(_ =>
            {
                try { if (KeptCheckFiles.StopAsked(dataDir, since) || stopped?.Invoke() == true) cts.Cancel(); }
                catch (ObjectDisposedException) { }
            }, null, 200, 200);
            Scene.Headless = true;
            Directory.SetCurrentDirectory(filesDir);
            Paths.UpdatePaths();
            Paths.ChooseMphPath();
            EchoesArena.ImportRoot = dataDir;
            EchoesArena.EnsureRegistered();
            ArenaNav.Cores = Math.Min(ArenaNav.Cores, 2);
            var games = new MphRecomp.Frontend.ImportGames(dataDir) { Log = l => Log.Info(Tag, l) };
            int lacking = games.RunKeptCheckHere(cts.Token);
            why = $"done, {lacking} item(s) need the rom";
        }
        catch (OperationCanceledException) { why = "stopped"; }
        catch (Exception ex) { why = "failed: " + ex; }
        finally
        {
            try { KeptCheckFiles.WriteDone(dataDir, token); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            held?.Dispose();
        }
        Log.Info(Tag, $"copies' check {why} in {sw.Elapsed.TotalSeconds:0.0} s ({token})");
        return why;
    }
}
