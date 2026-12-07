using Stopwatch = System.Diagnostics.Stopwatch;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Android.App;
using Android.Content.PM;
using Android.OS;
using Android.Util;
using Android.Widget;
using MphRecomp.Arenas;

namespace MphRecomp.App;

// Any-map plan step A (docs/BOT_MOVE_SOLVER.md, 12-04): what the bot move solve costs on this device, per
// imported arena, as the import would run it (BotMoveSolver.SolveParallel over the :movesolve worker processes). Dev only:
//   adb shell am start -S -n com.mphrecomp.app/com.mphrecomp.app.MoveSolveTimeActivity
//       [--es arenas all|<name>,<name>] [--es workers N] [--es keep 1] [--es check 1]
// check 1 (12-04, shipped tables): no solve; each arena's graph stamp, its parts, and which table it has (made
// here, shipped with the app, or none), to compare with the PC's `-botprobe linksolve movetable=check`.
// workers: default one per core but one (MoveSolveService.Workers); 1 = one process (the per-core speed). keep 1 leaves
// the tables made (bot_moves.tsv beside arena.json; inert while BotMovePlay is off), else they are deleted after.
// Results: logcat -s MPHMoveSolve (each worker's line: links, seconds, frames played).
[Activity(Name = "com.mphrecomp.app.MoveSolveTimeActivity", Label = "mph-recomp move solve timing",
    Exported = BuildFlags.ExportDevActivities, ScreenOrientation = ScreenOrientation.Landscape)]
public class MoveSolveTimeActivity : Activity
{
    TextView _text = null!;
    readonly StringBuilder _lines = new();

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        _text = new TextView(this) { TextSize = 12 };
        _text.SetPadding(32, 32, 32, 32);
        var scroll = new ScrollView(this);
        scroll.AddView(_text);
        SetContentView(scroll);
        Window?.AddFlags(Android.Views.WindowManagerFlags.KeepScreenOn);
        string external = GetExternalFilesDir(null)?.AbsolutePath ?? FilesDir!.AbsolutePath;
        string arenas = Intent?.GetStringExtra("arenas") ?? "all";
        int workers = int.TryParse(Intent?.GetStringExtra("workers"), out int w) ? System.Math.Clamp(w, 1, MoveSolveService.MaxWorkers) : MoveSolveService.Workers;
        bool keep = Intent?.GetStringExtra("keep") == "1";
        _check = Intent?.GetStringExtra("check") == "1";
        Directory.SetCurrentDirectory(FilesDir!.AbsolutePath);
        MphRead.Paths.UpdatePaths();
        MphRead.Paths.ChooseMphPath();
        EchoesArena.ImportRoot = external;
        EchoesArena.InstallStaged(Path.Combine(external, "arenas"));
        new Thread(() => Run(arenas, workers, keep), 16 * 1024 * 1024).Start();
    }

    bool _check;

    void Run(string arenas, int workers, bool keep)
    {
        try
        {
            EchoesArena.EnsureRegistered();
            var rooms = MphRecomp.Multiplayer.MatchArenas.All.Where(r => BotMoveTable.ArenaDir(r.Id) != null
                && (arenas == "all" || arenas.Split(',').Contains(r.Name) || arenas.Split(',').Contains(r.InGameName))).ToList();
            Show($"move solve timing: {rooms.Count} arena(s), {workers} worker(s), {System.Environment.ProcessorCount} cores, {Build.Model}");
            var all = Stopwatch.StartNew();
            foreach (MphRead.RoomMetadata room in rooms)
            {
                string dir = BotMoveTable.ArenaDir(room.Id)!;
                if (_check)
                {
                    var found = BotMoveTable.Lines(dir);
                    Show($"MOVETABLE\t{room.InGameName}\t{BotMoveTable.Stamp(dir)}\t{found?.Where ?? "none"}\t{(found?.Complete == true ? "done" : "-")}"
                        + $"\t{(found?.Lines.Count ?? 1) - 1} links\t{BotMoveTable.For(room.Id)?.Count ?? 0} moves\tneeds solve {BotMoveTable.NeedsSolve(room.Id)}\t{BotMoveTable.StampParts(dir)}\t{BotMoveTable.InfoParts(dir)}");
                    continue;
                }
                string table = Path.Combine(dir, BotMoveTable.FileName);
                if (File.Exists(table)) File.Delete(table);
                var sw = Stopwatch.StartNew();
                string? why = BotMoveSolver.SolveParallel(room.Id, workers, Show);
                string note = File.Exists(table) ? File.ReadLines(table).First() : "(no table)";
                Show($"{room.InGameName} ({room.Name}): {why ?? "done"} in {sw.Elapsed.TotalSeconds:0.0} s; stamp {BotMoveTable.Stamp(dir)[..8]}; {note}");
                if (!keep && File.Exists(table)) File.Delete(table);
            }
            Show($"move solve timing: all done in {all.Elapsed.TotalSeconds:0.0} s");
        }
        catch (System.Exception ex)
        {
            Show($"ERROR {ex}");
        }
    }

    void Show(string line)
    {
        Log.Info("MPHMoveSolve", line);
        lock (_lines)
        {
            _lines.AppendLine(line);
        }
        RunOnUiThread(() =>
        {
            lock (_lines)
            {
                _text.Text = _lines.ToString();
            }
        });
    }
}
