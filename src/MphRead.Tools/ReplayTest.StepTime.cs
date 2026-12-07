using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using MphRecomp.Campaign;
using MphRecomp.Replay;

namespace MphRead
{
    // -replaysteptime <file> [sidecar] [from step] [to step]: plays a recorded match (from a device's keyframe sidecar when
    // given, as -replaybotskf does, so the state matches the device's) and times each step's parts with
    // Scene.HostStepTimer: each entity's Process, the bots' visibility pass, each bot's AI. Prints the slowest steps and
    // what took their time, then the match's totals per part (owner 2026-12-06 "trace them however you need to we need
    // smooth matches on all imported maps and with snow": the Odin's Mining Plaza steps of 22-25 ms against ~3.5)
    internal static partial class ReplayTest
    {
        public static void StepTime(string[] args)
        {
            if (args.Length < 2)
            {
                Console.WriteLine("usage: -replaysteptime <file> [sidecar|-] [from step] [to step]");
                return;
            }
            string? sidecar = args.Length > 2 && args[2] != "-" ? args[2] : null;
            int from = args.Length > 3 && Int32.TryParse(args[3], out int f0) ? f0 : 0;
            int to = args.Length > 4 && Int32.TryParse(args[4], out int t0) ? t0 : Int32.MaxValue;
            var cur = new Dictionary<string, double>();
            var whole = new Dictionary<string, double>();
            var steps = new List<(int Step, double Wall, double Parts, string Top)>();
            long wallStart = 0, fl0 = 0, rc0 = 0;
            double tick = Stopwatch.Frequency / 1000.0;
            int lastFrame = -1;
            int[] gc0 = new int[3];
            ulong fp = 0;
            var fpLines = new List<string>();
            // this thread's CPU cycles a step (QueryThreadCycleTime: no time switched out, so other sessions' runs filling the
            // PC's cores don't show; wall times then carry 10-30 ms of noise)
            var cpu = new List<(int Step, double Ms, string Top)>();
            ulong cycStart = 0;
            double cycPerMs = 0;
            for (int i = 0; i < 20; i++)
            {
                long w0 = Stopwatch.GetTimestamp();
                QueryThreadCycleTime(GetCurrentThread(), out ulong c0);
                while (Stopwatch.GetElapsedTime(w0).TotalMilliseconds < 5) { }
                QueryThreadCycleTime(GetCurrentThread(), out ulong c1);
                cycPerMs = Math.Max(cycPerMs, (c1 - c0) / Stopwatch.GetElapsedTime(w0).TotalMilliseconds);
            }
            void Close()
            {
                if (lastFrame < 0) return;
                double wall = Stopwatch.GetElapsedTime(wallStart).TotalMilliseconds;
                QueryThreadCycleTime(GetCurrentThread(), out ulong cycNow);
                double parts = cur.Values.Sum();
                string top = String.Join(", ", cur.OrderByDescending(kv => kv.Value).Take(4).Select(kv => $"{kv.Key} {kv.Value:0.00}"));
                long fl = Entities.PlayerEntity.HostPadRidePhaseTicks[0] - fl0, rc = Entities.PlayerEntity.HostPadRidePhaseTicks[1] - rc0;
                if (fl + rc > 0) top += $" [pad flights {fl / tick:0.00}, room {rc / tick:0.00}]";
                int g0 = GC.CollectionCount(0) - gc0[0], g1 = GC.CollectionCount(1) - gc0[1], g2 = GC.CollectionCount(2) - gc0[2];
                if (g0 + g1 + g2 > 0) top += $" [GC {g0}/{g1}/{g2}]";
                if (lastFrame >= from && lastFrame <= to) steps.Add((lastFrame, wall, parts, top));
                if (lastFrame >= from && lastFrame <= to) cpu.Add((lastFrame, (cycNow - cycStart) / cycPerMs, top));
                cur.Clear();
            }
            bool probe = args[1] == "probe";
            // padlog: every route pad ride's plan lines (as -botprobe padlog=2), with the step, inside [from, to]
            if (args.Contains("padlog"))
            {
                Entities.PlayerEntity.HostPadRideLog = (pl, s) =>
                {
                    if (lastFrame >= from && lastFrame <= to) Console.WriteLine($"  step {lastFrame} ride {pl.SlotIndex} {pl.Hunter} {s}");
                };
            }
            Scene.HostStepTimer = (name, ms) =>
            {
                if (name == "#step")
                {
                    if (probe)
                    {
                        Close();
                        if (lastFrame >= 0)
                        {
                            // the match's fingerprint: every player's position, speed and health after each step (a change that
                            // keeps behaviour gives the same hash)
                            for (int pi = 0; pi < Entities.PlayerEntity.PlayerCount; pi++)
                            {
                                var pl = Entities.PlayerEntity.Players[pi];
                                fp = fp * 31 + (uint)BitConverter.SingleToInt32Bits(pl.Position.X); fp = fp * 31 + (uint)BitConverter.SingleToInt32Bits(pl.Position.Y);
                                fp = fp * 31 + (uint)BitConverter.SingleToInt32Bits(pl.Position.Z); fp = fp * 31 + (uint)BitConverter.SingleToInt32Bits(pl.Speed.X);
                                fp = fp * 31 + (uint)BitConverter.SingleToInt32Bits(pl.Speed.Y); fp = fp * 31 + (uint)BitConverter.SingleToInt32Bits(pl.Speed.Z);
                                fp = fp * 31 + (uint)pl.Health;
                            }
                            if (lastFrame % 600 == 0) fpLines.Add($"fingerprint step {lastFrame}: {fp:x16}");
                        }
                        lastFrame = (int)ms;
                        fl0 = Entities.PlayerEntity.HostPadRidePhaseTicks[0];
                        rc0 = Entities.PlayerEntity.HostPadRidePhaseTicks[1];
                        wallStart = Stopwatch.GetTimestamp(); QueryThreadCycleTime(GetCurrentThread(), out cycStart);
                        gc0[0] = GC.CollectionCount(0); gc0[1] = GC.CollectionCount(1); gc0[2] = GC.CollectionCount(2);
                    }
                    return;
                }
                cur[name] = cur.GetValueOrDefault(name) + ms;
                whole[name] = whole.GetValueOrDefault(name) + ms;
            };
            void Before(CampaignHost host)
            {
                Close();
                lastFrame = (int)host.Frame;
                wallStart = Stopwatch.GetTimestamp(); QueryThreadCycleTime(GetCurrentThread(), out cycStart);
                fl0 = Entities.PlayerEntity.HostPadRidePhaseTicks[0];
                rc0 = Entities.PlayerEntity.HostPadRidePhaseTicks[1];
            }
            void Report()
            {
                Close();
                lastFrame = -1;
                if (steps.Count == 0)
                {
                    Console.WriteLine("no steps timed");
                    return;
                }
                double[] sorted = steps.Select(s => s.Parts).OrderBy(x => x).ToArray();
                double median = sorted[sorted.Length / 2];
                Console.WriteLine($"{steps.Count} steps timed: parts median {median:0.000} ms, p99 {sorted[(int)(sorted.Length * 0.99)]:0.000}, max {sorted[^1]:0.000}");
                {
                    double[] cs = cpu.Select(x => x.Ms).OrderBy(x => x).ToArray();
                    Console.WriteLine($"cpu a step ({cycPerMs / 1000:0} MHz): median {cs[cs.Length / 2]:0.000} ms, p99 {cs[(int)(cs.Length * 0.99)]:0.000}, p999 {cs[(int)(cs.Length * 0.999)]:0.000}, max {cs[^1]:0.000}; over 2 ms {cs.Count(x => x > 2)}, over 4 ms {cs.Count(x => x > 4)}");
                    Console.WriteLine("slowest steps by cpu:");
                    foreach (var c in cpu.OrderByDescending(x => x.Ms).Take(15).OrderBy(x => x.Step))
                        Console.WriteLine($"  cpu step {c.Step} ({c.Step / 60f:0.0} s): {c.Ms:0.00} ms | {c.Top}");
                }
                Console.WriteLine("slowest steps by wall:");
                foreach (var s in steps.OrderByDescending(s => s.Wall).Take(12).OrderBy(s => s.Step))
                {
                    Console.WriteLine($"  wall step {s.Step} ({s.Step / 60f:0.0} s): parts {s.Parts:0.00} ms, wall {s.Wall:0.00} | {s.Top}");
                }
                Console.WriteLine("slowest steps (parts = timed parts; wall = the whole step with the replay's checks):");
                foreach (var s in steps.OrderByDescending(s => s.Parts).Take(40).OrderBy(s => s.Step))
                {
                    Console.WriteLine($"  step {s.Step} ({s.Step / 60f:0.0} s): parts {s.Parts:0.00} ms, wall {s.Wall:0.00} | {s.Top}");
                }
                double tk = Stopwatch.Frequency / 1000.0;
                int[] rc = Entities.PlayerEntity.HostPadRideCounts;
                Console.WriteLine($"pad ride plans: {rc[0]} made, {rc[1]} land, {rc[2]} none; {Entities.PlayerEntity.HostPadRideTicks / tk:0.0} ms in all"
                    + $" (flights {Entities.PlayerEntity.HostPadRidePhaseTicks[0] / tk:0.0}, room checks {Entities.PlayerEntity.HostPadRidePhaseTicks[1] / tk:0.0}),"
                    + $" longest {Entities.PlayerEntity.HostPadRideTicksMax / tk:0.00} ms");
                Console.WriteLine("match totals per part (ms over all steps):");
                foreach (var kv in whole.OrderByDescending(kv => kv.Value).Take(25))
                {
                    Console.WriteLine($"  {kv.Key}: {kv.Value:0.0} ms, {kv.Value / steps.Count:0.000} a step");
                }
            }
            if (probe)
            {
                // -replaysteptime probe <-botprobe args>: a headless bot match (BotProbe), timed the same way;
                // -replaysteptime probe list: the imported arenas (host rooms) by name
                if (args.Length > 2 && args[2] == "list")
                {
                    Scene.HostStepTimer = null;
                    if (!Setup()) return;
                    foreach (var r in MphRecomp.Multiplayer.MatchArenas.All.Where(r => r.Id > MphRecomp.Multiplayer.MatchArenas.LastId))
                        Console.WriteLine($"{r.Name}	{r.InGameName}");
                    return;
                }
                try
                {
                    from = 120;
                    // old sweep scripts still pass raycount/rays/verify (their probes are gone): accepted and ignored
                    string[] probeArgs = new[] { "-botprobe" }.Concat(args.Skip(2).Where(a => a != "warm" && a != "rays" && a != "raycount" && a != "verify")).ToArray();
                    if (args.Contains("warm"))
                    {
                        // the same match once untimed first, so the timed one has no first-call JIT in it (the Odin's build is AOT)
                        var timer = Scene.HostStepTimer;
                        Scene.HostStepTimer = null;
                        var keep = Console.Out;
                        Console.SetOut(System.IO.TextWriter.Null);
                        try { BotProbe.Run(probeArgs); }
                        finally { Console.SetOut(keep); }
                        Scene.HostStepTimer = timer;
                        Array.Clear(Entities.PlayerEntity.HostPadRidePhaseTicks);
                        Array.Clear(Entities.PlayerEntity.HostPadRideCounts);
                        Entities.PlayerEntity.HostPadRideTicks = 0;
                        Entities.PlayerEntity.HostPadRideTicksMax = 0;
                    }
                    fp = 0;
                    fpLines.Clear();
                    BotProbe.Run(probeArgs);
                    Report();
                    foreach (string l in fpLines) Console.WriteLine(l);
                    Console.WriteLine($"fingerprint final: {fp:x16}");
                }
                finally
                {
                    Scene.HostStepTimer = null;
                }
                return;
            }
            if (args.Contains("files"))
            {
                if (!Setup()) return;
                ReplayFile f = ReplayFile.Load(args[1]);
                Console.WriteLine($"recorded: {f.Data}");
                Console.WriteLine($"here:     {MphRecomp.Replay.ReplayData.Fingerprint(f.Settings.Arena, f.Settings.Mode)}");
                return;
            }
            try
            {
                if (sidecar != null)
                {
                    KfBeforeStep = Before;
                    KfDone = _ => Report();
                    KfForce = args.Contains("force");
                    BotTraceKeyframes(new[] { "-replaybotskf", args[1], sidecar, (from / 60f).ToString(System.Globalization.CultureInfo.InvariantCulture), to == Int32.MaxValue ? "99999" : (to / 60f).ToString(System.Globalization.CultureInfo.InvariantCulture),
                        args.FirstOrDefault(a => a.StartsWith("trace="))?.Substring(6) ?? "0" });
                    return;
                }
                if (!Setup())
                {
                    return;
                }
                ReplayFile file = ReplayFile.Load(args[1]);
                Console.WriteLine($"{file.Settings.Mode} in {file.Settings.Arena}, {file.Steps.Count} steps");
                _beforeStep = Before;
                Run r = Replay(file, View.NoDraw, types: false, reference: null, stopOnFail: false);
                Console.WriteLine(r.Verdict());
                Report();
            }
            finally
            {
                Scene.HostStepTimer = null;
                Entities.PlayerEntity.HostPadRideLog = null;
                KfBeforeStep = null;
                KfDone = null;
                KfForce = false;
                _beforeStep = null;
            }
        }
    
        [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern bool QueryThreadCycleTime(IntPtr thread, out ulong cycles);
        [System.Runtime.InteropServices.DllImport("kernel32.dll")] private static extern IntPtr GetCurrentThread();
    }
}
