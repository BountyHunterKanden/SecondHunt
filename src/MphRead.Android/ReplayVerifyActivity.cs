using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using Android.App;
using Android.Content.PM;
using Android.OS;
using Android.Util;
using Android.Widget;
using MphRecomp.Replay;

namespace MphRecomp.App;

// Replay mode R2b (docs/REPLAY_MODE.md): plays replays with no drawing, as fast as the sim runs, and says whether each
// is exact on this device (Core ReplayVerify; the same lines as Tools -replayverify on the PC, to diff). Dev only:
//   adb shell am start -S -n com.mphrecomp.app/com.mphrecomp.app.ReplayVerifyActivity [--es dir <dir>] [--es dump a-b]
// dir: default <external files>/replays/golden (push tests/replays/*.mphreplay there); every .mphreplay in it, by name.
// dump a-b: each step's raw state (ReplayState.Dump) under MPHReplayDump. Results: logcat -s MPHReplay.
[Activity(Name = "com.mphrecomp.app.ReplayVerifyActivity", Label = "mph-recomp replay verify",
    Exported = BuildFlags.ExportDevActivities, ScreenOrientation = ScreenOrientation.Landscape)]
public class ReplayVerifyActivity : Activity
{
    TextView _text = null!;
    readonly StringBuilder _lines = new();

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        _text = new TextView(this) { TextSize = 14 };
        _text.SetPadding(32, 32, 32, 32);
        var scroll = new ScrollView(this);
        scroll.AddView(_text);
        SetContentView(scroll);
        Window?.AddFlags(Android.Views.WindowManagerFlags.KeepScreenOn);
        string external = GetExternalFilesDir(null)?.AbsolutePath ?? FilesDir!.AbsolutePath;
        string dir = Intent?.GetStringExtra("dir") ?? Path.Combine(external, "replays", "golden");
        string? dumpArg = Intent?.GetStringExtra("dump");
        int dumpFrom = -1, dumpTo = -1;
        if (!string.IsNullOrEmpty(dumpArg))
        {
            string[] range = dumpArg.Split('-');
            dumpFrom = int.Parse(range[0]);
            dumpTo = int.Parse(range[^1]);
        }
        // the ROM paths and imported arenas, as the dev launcher sets them up for a match (MainActivity.Arenas)
        Directory.SetCurrentDirectory(FilesDir!.AbsolutePath);
        MphRead.Paths.UpdatePaths();
        MphRead.Paths.ChooseMphPath();
        MphRecomp.Arenas.EchoesArena.ImportRoot = external;
        MphRecomp.Arenas.EchoesArena.InstallStaged(Path.Combine(external, "arenas"));
        // a big stack, as the GL thread a match normally runs on
        new Thread(() => Run(dir, dumpFrom, dumpTo), 16 * 1024 * 1024).Start();
    }

    void Run(string dir, int dumpFrom, int dumpTo)
    {
        string[] files;
        try
        {
            files = Directory.Exists(dir)
                ? Directory.GetFiles(dir, "*" + ReplayLibrary.Extension).OrderBy(f => f, System.StringComparer.Ordinal).ToArray()
                : File.Exists(dir) ? new[] { dir } : System.Array.Empty<string>();
        }
        catch (System.Exception ex)
        {
            // e.g. a folder adb made (shell's, rwxrws---) that Android 13 won't list for the app: a result, not a crash
            Show($"verify: can't read {dir}: {ex.GetType().Name}: {ex.Message}");
            return;
        }
        Show($"verifying {files.Length} replay(s) in {dir} on {ReplayFile.DescribePlatform()}");
        if (Intent?.GetStringExtra("steptime") == "1")
        {
            StepTime(files); // dev measure: --es steptime 1
            return;
        }
        int exact = 0;
        foreach (string path in files)
        {
            string line;
            try
            {
                ReplayVerify.Result r = ReplayVerify.Run(ReplayFile.Load(path), dumpFrom < 0 ? null : (step, scene) =>
                {
                    if (step >= dumpFrom && step <= dumpTo)
                    {
                        foreach (string l in ReplayState.Dump(scene, step).Split('\n'))
                        {
                            Log.Info("MPHReplayDump", l);
                        }
                    }
                });
                exact += r.Exact ? 1 : 0;
                line = $"verify {Path.GetFileName(path)}: {r.Verdict}";
            }
            catch (System.Exception ex)
            {
                line = $"verify {Path.GetFileName(path)}: ERROR {ex.GetType().Name}: {ex.Message}";
                Log.Error("MPHReplay", ex.ToString());
            }
            Show(line);
        }
        Show($"verify: {exact}/{files.Length} exact on {ReplayFile.DescribePlatform()}");
    }

    // dev measure (12-06, Mining Plaza dips): each replay twice (the first run warms caches), each
    // step's time on this device (between afterStep calls: the step and its check) and its bots' AI (Scene.HostStepTimer)
    void StepTime(string[] files)
    {
        foreach (string path in files)
        {
            for (int run = 1; run <= 2; run++)
            {
                System.Array.Clear(MphRead.Entities.PlayerEntity.HostPadRidePhaseTicks);
                System.Array.Clear(MphRead.Entities.PlayerEntity.HostPadRideCounts);
                MphRead.Entities.PlayerEntity.HostPadRideTicks = 0;
                MphRead.Entities.PlayerEntity.HostPadRideTicksMax = 0;
                var wall = new List<(int Step, double Ms, double Ai)>();
                double ai = 0;
                long last = System.Diagnostics.Stopwatch.GetTimestamp();
                MphRead.Scene.HostStepTimer = (name, ms) => { if (name.StartsWith("bot AI")) ai += ms; };
                string verdict;
                try
                {
                    System.Action<int, MphRead.Scene> after = (step, scene) =>
                    {
                        long now = System.Diagnostics.Stopwatch.GetTimestamp();
                        wall.Add((step, System.Diagnostics.Stopwatch.GetElapsedTime(last, now).TotalMilliseconds, ai));
                        ai = 0;
                        last = now;
                    };
                    // --es kf <sidecar>: past a changed arena file, the device's keyframes put the recorded state back each second
                    // (as Tools -replaysteptime ... force); a keyframe's load isn't counted in a step's time
                    verdict = Intent?.GetStringExtra("kf") is string kf
                        ? RunKf(ReplayFile.Load(path), kf, after, () => { last = System.Diagnostics.Stopwatch.GetTimestamp(); ai = 0; })
                        : ReplayVerify.Run(ReplayFile.Load(path), after).Verdict;
                }
                finally
                {
                    MphRead.Scene.HostStepTimer = null;
                }
                var w = wall.Where(x => x.Step > 120).ToList();
                double[] ms = w.Select(x => x.Ms).OrderBy(x => x).ToArray();
                double[] am = w.Select(x => x.Ai).OrderBy(x => x).ToArray();
                if (ms.Length == 0) { Show($"steptime: no steps ({wall.Count} in all): {verdict}"); continue; }
                Show($"steptime run {run} {Path.GetFileName(path)}: {verdict}");
                Show($"  {ms.Length} steps past 2 s: step median {ms[ms.Length / 2]:0.00} ms, p99 {ms[(int)(ms.Length * 0.99)]:0.00}, p999 {ms[(int)(ms.Length * 0.999)]:0.00}, max {ms[^1]:0.00}; over 8.3 ms {ms.Count(x => x > 8.33)}, over 16.7 ms {ms.Count(x => x > 16.7)}");
                Show($"  bots' AI a step: median {am[am.Length / 2]:0.00} ms, p99 {am[(int)(am.Length * 0.99)]:0.00}, max {am[^1]:0.00}; every-30th steps' AI median {w.Where(x => x.Step % 30 == 0).Select(x => x.Ai).OrderBy(x => x).ElementAtOrDefault(w.Count(x => x.Step % 30 == 0) / 2):0.00}");
                {
                    double tk = System.Diagnostics.Stopwatch.Frequency / 1000.0;
                    long[] ph = MphRead.Entities.PlayerEntity.HostPadRidePhaseTicks;
                    Show($"  pad ride plans {MphRead.Entities.PlayerEntity.HostPadRideCounts[0]}: {MphRead.Entities.PlayerEntity.HostPadRideTicks / tk:0.0} ms in all (flights {ph[0] / tk:0.0}, room checks {ph[1] / tk:0.0}), longest {MphRead.Entities.PlayerEntity.HostPadRideTicksMax / tk:0.00} ms");
                }
                Show("  by 10 s (step median/p90, ai median): " + string.Join(", ", wall.GroupBy(x => x.Step / 600).Select(g =>
                {
                    double[] gm = g.Select(x => x.Ms).OrderBy(x => x).ToArray();
                    double[] ga = g.Select(x => x.Ai).OrderBy(x => x).ToArray();
                    return $"{g.Key * 10}s {gm[gm.Length / 2]:0.0}/{gm[(int)(gm.Length * 0.9)]:0.0} ai {ga[ga.Length / 2]:0.0}";
                })));
                Show("  slowest: " + string.Join(", ", w.OrderByDescending(x => x.Ms).Take(16).OrderBy(x => x.Step).Select(x => $"{x.Step} {x.Ms:0.0} (ai {x.Ai:0.0})")));
            }
        }
        Show("steptime done");
    }

    // dev measure (12-07): a replay fed by its keyframe sidecar, as Tools ReplayTest.BotTrace.cs BotTraceKeyframes
    // with force: plays past the arena checks (a re-import's new bot paths), and from a step that parts from the device's
    // state, the next keyframe puts it back
    string RunKf(ReplayFile file, string sidecar, System.Action<int, MphRead.Scene> afterStep, System.Action seeked)
    {
        var records = new SortedList<int, (int Anchor, int Raw, byte[] Data)>();
        SimSnapshot.KeyframeIdentity? identity = null;
        using (var r = new BinaryReader(File.OpenRead(sidecar), Encoding.UTF8))
        {
            r.ReadBytes(8); // MPHKFS1
            int version = r.ReadInt32();
            r.ReadString(); // build
            r.ReadInt32(); r.ReadInt32(); r.ReadUInt64(); r.ReadInt32(); r.ReadInt32(); // objects, leaves, signature, every, whole
            if (version >= 3) identity = SimSnapshot.KeyframeIdentity.Read(r);
            ulong[] prefixes = ReplayPrep.PrefixHashes(file);
            while (r.BaseStream.Position + (version >= 4 ? 24 : 16) <= r.BaseStream.Length)
            {
                int step = r.ReadInt32(), anchor = r.ReadInt32(), raw = r.ReadInt32(), length = r.ReadInt32();
                if (version >= 4)
                {
                    ulong prefix = r.ReadUInt64();
                    if (step < 0) continue;
                    if (length < 0 || r.BaseStream.Position + length > r.BaseStream.Length) break;
                    byte[] data = r.ReadBytes(length);
                    int k = step / ReplayPrep.Every;
                    if (k < prefixes.Length && prefixes[k] == prefix) records[step] = (anchor, raw, data);
                    continue;
                }
                if (step < 0 || r.BaseStream.Position + length > r.BaseStream.Length) break;
                records[step] = (anchor, raw, r.ReadBytes(length));
            }
        }
        if (records.Count == 0) return "kf: no keyframes for this replay in " + sidecar;
        string notes = "";
        if (ReplayPlayer.CheckBeforeStart(file) is string before) notes += " (played anyway: " + before + ")";
        var player = new ReplayPlayer(file);
        MphRecomp.Campaign.CampaignHost host = player.Start(collectDrawItems: false);
        try
        {
            if (player.CheckAfterStart() is string after) notes += " (played anyway: " + after + ")";
            SimSnapshot.KeyframeBase kbase = ReplayCheckpoints.KeyframeBase(host);
            SimSnapshot.KeyframeMap? map = null;
            if (identity != null && (identity.ObjectCount != kbase.ObjectCount || identity.LeafCount != kbase.LeafCount))
            {
                (map, string? whyNot) = SimSnapshot.KeyframeMap.Build(identity, kbase);
                if (map == null) notes += " (walk differs, no match by name: " + whyNot + ")";
            }
            var loader = new SimSnapshot.KeyframeLoader(kbase, map);
            byte[] Unpack(int step)
            {
                byte[] d = ReplayPrep.Decompress(records[step].Data, records[step].Raw);
                if (map == null) System.BitConverter.TryWriteBytes(d.AsSpan(24), kbase.Signature);
                return d;
            }
            string? Seek(int target)
            {
                int at = -1;
                foreach (int k in records.Keys)
                {
                    if (k > target) break;
                    if (records[k].Anchor < 0 || records.ContainsKey(records[k].Anchor)) at = k;
                }
                if (at < 0) return $"no keyframe at or before {target}";
                int anchor = records[at].Anchor;
                string? why = anchor >= 0 ? loader.Load(Unpack(anchor)) : null;
                why ??= loader.Load(Unpack(at));
                if (why != null) return $"keyframe {at} refused: {why}";
                foreach (MphRead.Entities.PlayerEntity p in MphRead.Entities.PlayerEntity.Players) p.HostAfterRestore();
                player.Rewind(at);
                return null;
            }
            bool exact = true;
            int fails = 0, off = 0, seeks = 0;
            string? free = null; // (a keyframe this build can't load: played on from there with no more, the bots on their own; deterministic, so builds that differ only in speed play the same match)
            while (!host.Ended && player.Position < file.Steps.Count)
            {
                MphRecomp.Campaign.CampaignInput input = file.Steps[player.Position].Input;
                player.BeforeStep();
                host.Step(input);
                bool ok = player.Check(host.Scene);
                afterStep(player.Position, host.Scene);
                if (!ok) off++;
                if (exact && !ok)
                {
                    exact = false;
                    fails++;
                }
                if (!exact && free == null && records.ContainsKey(player.Position))
                {
                    if (Seek(player.Position) is string why) { free = $" (played on freely from step {player.Position}: {why})"; continue; }
                    seeks++;
                    seeked();
                    exact = true;
                }
            }
            return $"kf: done at step {player.Position} of {file.Steps.Count}, {fails} stretches parted from the device, {off} steps off its state, {seeks} keyframe loads{free}{notes}; pad ride plans {MphRead.Entities.PlayerEntity.HostPadRideCounts[0]}";
        }
        finally
        {
            host.Dispose();
        }
    }

    void Show(string line)
    {
        Log.Info("MPHReplay", line);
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
