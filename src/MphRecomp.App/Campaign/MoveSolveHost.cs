using System;
using System.IO;
using MphRead;
using MphRecomp.Arenas;

namespace MphRecomp.App;

// A bot move solver worker's process (any-map plan A5, docs/BOT_MOVE_SOLVER.md): the game files set up as a headless
// match start needs them (as ReplayPrepHost.Run), then its share of the room's links (BotMoveSolver.SolveWorker).
// Android runs it in a :movesolveK service (MoveSolveService.cs).
public static class MoveSolveHost
{
    public static string? Worker(string filesDir, string dataDir, int roomId, int worker)
    {
        try
        {
            Scene.Headless = true;
            Directory.SetCurrentDirectory(filesDir);
            Paths.UpdatePaths();
            Paths.ChooseMphPath();
            EchoesArena.ImportRoot = dataDir; // (the app has installed any staged arenas: six workers must not race at it)
            EchoesArena.EnsureRegistered();
            return BotMoveSolver.SolveWorker(roomId, worker, log: l => Log.Info("MPHMoveSolve", l));
        }
        catch (Exception ex)
        {
            Log.Warn("MPHMoveSolve", $"worker {worker} failed: {ex}");
            return ex.Message;
        }
    }
}
