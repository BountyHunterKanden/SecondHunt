using System.IO;
using System.Threading;
using Android.App;
using Android.Content;
using Android.OS;
using MphRecomp.Arenas;

namespace MphRecomp.App;

// Bot move solver at import (docs/BOT_MOVE_SOLVER.md, any-map plan A5, 12-04): MphRead plays one scene per
// process, so the solve is split over N service processes (:movesolve0..5), each a BotMoveSolver.SolveWorker sharing
// the arena's work folder (it claims blocks of links as it gets free). The app starts them through
// BotMoveSolver.StartWorker and waits for them in BotMoveSolver.SolveParallel. Bound with the app (as :replayprep is: a
// started-only service sat at cached importance and was killed for CPU use, 11-06). Each worker's process ends itself
// once its share is written (about 150 MB apiece).
public abstract class MoveSolveService : Service
{
    public const int MaxWorkers = 6;
    static readonly System.Type[] Types =
    {
        typeof(MoveSolveService0), typeof(MoveSolveService1), typeof(MoveSolveService2),
        typeof(MoveSolveService3), typeof(MoveSolveService4), typeof(MoveSolveService5),
    };

    // workers for this device: one per core but one (the app's own thread keeps a core), 1..MaxWorkers
    public static int Workers => System.Math.Clamp(System.Environment.ProcessorCount - 1, 1, MaxWorkers);

    sealed class Connection : Java.Lang.Object, IServiceConnection
    {
        public void OnServiceConnected(ComponentName? name, IBinder? service) { }

        public void OnServiceDisconnected(ComponentName? name)
        {
            try { Application.Context.UnbindService(this); } catch (System.Exception) { }
        }
    }

    // (the app's process)
    public static void Install(Context context)
    {
        Context app = context.ApplicationContext ?? context;
        BotMoveSolver.Workers = Workers;
        BotMoveSolver.StartWorker = (room, k) =>
        {
            var intent = new Intent(app, Types[k]);
            intent.PutExtra("room", room);
            intent.PutExtra("worker", k);
            app.StartService(intent);
            if (!app.BindService(new Intent(app, Types[k]), new Connection(), Bind.AutoCreate))
            {
                Android.Util.Log.Warn("MPHMoveSolve", $"can't bind worker {k}");
            }
        };
    }

    public override IBinder? OnBind(Intent? intent) => new Binder();

    Thread? _worker;

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        int room = intent?.GetIntExtra("room", -1) ?? -1;
        int k = intent?.GetIntExtra("worker", -1) ?? -1;
        if (room < 0 || k < 0 || _worker != null)
        {
            return StartCommandResult.NotSticky;
        }
        string files = FilesDir!.AbsolutePath;
        string external = GetExternalFilesDir(null)?.AbsolutePath ?? files;
        // a big stack, as the GL thread a match normally runs on
        _worker = new Thread(() =>
        {
            string? why = MoveSolveHost.Worker(files, external, room, k);
            Android.Util.Log.Info("MPHMoveSolve", $"worker {k} room {room}: {why ?? "done"}");
            StopSelf();
            Process.KillProcess(Process.MyPid()); // (frees its memory now; the app's binding lets go on the disconnect)
        }, 16 * 1024 * 1024) { IsBackground = true, Name = "movesolve" };
        _worker.Start();
        return StartCommandResult.NotSticky; // killed: SolveParallel starts it again
    }
}

[Service(Name = "com.mphrecomp.app.MoveSolveService0", Process = ":movesolve0", Exported = false)]
public sealed class MoveSolveService0 : MoveSolveService { }
[Service(Name = "com.mphrecomp.app.MoveSolveService1", Process = ":movesolve1", Exported = false)]
public sealed class MoveSolveService1 : MoveSolveService { }
[Service(Name = "com.mphrecomp.app.MoveSolveService2", Process = ":movesolve2", Exported = false)]
public sealed class MoveSolveService2 : MoveSolveService { }
[Service(Name = "com.mphrecomp.app.MoveSolveService3", Process = ":movesolve3", Exported = false)]
public sealed class MoveSolveService3 : MoveSolveService { }
[Service(Name = "com.mphrecomp.app.MoveSolveService4", Process = ":movesolve4", Exported = false)]
public sealed class MoveSolveService4 : MoveSolveService { }
[Service(Name = "com.mphrecomp.app.MoveSolveService5", Process = ":movesolve5", Exported = false)]
public sealed class MoveSolveService5 : MoveSolveService { }
