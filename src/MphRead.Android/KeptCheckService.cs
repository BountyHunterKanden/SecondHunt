using System.Threading;
using Android.App;
using Android.App.Job;
using Android.Content;
using Android.OS;

namespace MphRecomp.App;

// The import copies' check in its own process, :keptcheck (owner 2026-12-07 "cant we make this happen on install or
// something instead of when the game is loaded" -> "Yes, build it"; KeptCheckHost, KeptCheckFiles):
// - right after an update installs, Android tells the app (MY_PACKAGE_REPLACED) and KeptCheckOnUpdate schedules
//   KeptCheckJob, so the check is usually done before the game is opened;
// - the app starts KeptCheckService itself for anything still due (ImportGames.StartElsewhere), bound with
//   NotForeground as :replayprep is (a started-only service was killed for CPU use, 11-06; NotForeground keeps its threads
//   on the background CPUs, out of the game's way).
// Both run KeptCheckHost.Run; its lock file lets only one work at a time.
[Service(Name = "com.mphrecomp.app.KeptCheckService", Process = ":keptcheck", Exported = false)]
public class KeptCheckService : Service
{
    sealed class Connection : Java.Lang.Object, IServiceConnection
    {
        public void OnServiceConnected(ComponentName? name, IBinder? service) { }

        public void OnServiceDisconnected(ComponentName? name) => Release(Application.Context);
    }

    static readonly object _lock = new();
    static Connection? _connection;

    // (the app's process)
    public static void Install(Context context)
    {
        Context app = context.ApplicationContext ?? context;
        MphRecomp.Frontend.ImportGames.StartElsewhere = token =>
        {
            var intent = new Intent(app, typeof(KeptCheckService));
            intent.PutExtra("token", token);
            app.StartService(intent);
            lock (_lock)
            {
                if (_connection != null) return;
                var connection = new Connection();
                if (app.BindService(new Intent(app, typeof(KeptCheckService)), connection, Bind.AutoCreate | Bind.NotForeground)) _connection = connection;
                else Android.Util.Log.Warn("MPHKeptCheck", "can't bind the check");
            }
        };
        MphRecomp.Frontend.ImportGames.ElsewhereEnded = () => Release(app);
    }

    static void Release(Context app)
    {
        lock (_lock)
        {
            if (_connection == null) return;
            try { app.UnbindService(_connection); } catch (System.Exception) { }
            _connection = null;
        }
    }

    // (the :keptcheck process) runs at a time, the service's and the job's
    internal static int Active;

    public override IBinder? OnBind(Intent? intent) => new Binder();

    Thread? _worker;

    public override StartCommandResult OnStartCommand(Intent? intent, StartCommandFlags flags, int startId)
    {
        string? token = intent?.GetStringExtra("token");
        if (token == null || _worker != null) return StartCommandResult.NotSticky;
        string files = FilesDir!.AbsolutePath;
        string external = GetExternalFilesDir(null)?.AbsolutePath ?? files;
        Interlocked.Increment(ref Active);
        // a big stack, as the GL thread a match normally runs on
        _worker = new Thread(() =>
        {
            Process.SetThreadPriority(Android.OS.ThreadPriority.Background);
            KeptCheckHost.Run(files, external, token);
            StopSelf();
            // frees its memory now (an arena's import holds a few hundred MB), unless the install's job is still at work here
            if (Interlocked.Decrement(ref Active) == 0) Process.KillProcess(Process.MyPid());
        }, 16 * 1024 * 1024) { IsBackground = true, Name = "keptcheck" };
        _worker.Start();
        return StartCommandResult.NotSticky; // killed: the app gives up for this launch and the next one starts it again
    }
}

// right after an update installs: the check as a job (JobScheduler: a just-updated app isn't allowed to start a
// background service itself)
[BroadcastReceiver(Name = "com.mphrecomp.app.KeptCheckOnUpdate", Process = ":keptcheck", Exported = true)]
[IntentFilter(new[] { Intent.ActionMyPackageReplaced })]
public class KeptCheckOnUpdate : BroadcastReceiver
{
    public override void OnReceive(Context? context, Intent? intent)
    {
        if (context == null || intent?.Action != Intent.ActionMyPackageReplaced) return;
        try
        {
            var scheduler = (JobScheduler?)context.GetSystemService(Context.JobSchedulerService);
            var job = new JobInfo.Builder(KeptCheckJob.JobId, new ComponentName(context, Java.Lang.Class.FromType(typeof(KeptCheckJob))))
                .SetMinimumLatency(0)
                .SetOverrideDeadline(1000)
                .Build();
            int result = scheduler?.Schedule(job) ?? 0;
            Android.Util.Log.Info("MPHKeptCheck", $"update installed: check scheduled ({(result == JobScheduler.ResultSuccess ? "ok" : "refused")})");
        }
        catch (System.Exception ex) { Android.Util.Log.Warn("MPHKeptCheck", "update installed: check not scheduled: " + ex.Message); }
    }
}

[Service(Name = "com.mphrecomp.app.KeptCheckJob", Process = ":keptcheck", Exported = true, Permission = "android.permission.BIND_JOB_SERVICE")]
public class KeptCheckJob : JobService
{
    public const int JobId = 0x4B43; // "KC"

    volatile bool _stopped;

    public override bool OnStartJob(JobParameters? args)
    {
        string files = FilesDir!.AbsolutePath;
        string external = GetExternalFilesDir(null)?.AbsolutePath ?? files;
        _stopped = false;
        Interlocked.Increment(ref KeptCheckService.Active);
        new Thread(() =>
        {
            Process.SetThreadPriority(Android.OS.ThreadPriority.Background);
            string why = KeptCheckHost.Run(files, external, MphRecomp.Import.KeptCheckFiles.NewToken(), () => _stopped);
            int left = Interlocked.Decrement(ref KeptCheckService.Active);
            if (!_stopped) JobFinished(args, false);
            if (left == 0 && !_stopped && why.StartsWith("done", System.StringComparison.Ordinal))
            {
                Thread.Sleep(500); // (JobFinished reaches the scheduler first)
                Process.KillProcess(Process.MyPid());
            }
        }, 16 * 1024 * 1024) { IsBackground = true, Name = "keptcheck-job" }.Start();
        return true; // working on a thread
    }

    // Android stopped the job (its limits): the check stops at its next item and the job runs again later
    public override bool OnStopJob(JobParameters? args)
    {
        _stopped = true;
        return true;
    }
}
