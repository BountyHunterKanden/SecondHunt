using System;
using System.Diagnostics;

namespace MphRecomp.App;

// GL-thread CPU time and managed allocation per frame section, one MPHPerf "cpusplit" line a second (Mining Plaza frame
// dips, 2026-11-01): MPHPerf's pace line has sim + draw only, and the draw half held ~5 ms nobody could place.
// Sections: pre (input, menus, audio), sim (the steps), post (talk, gear, movie), clear (Render up to glClear's return: a
// frame waiting on the swap chain's next buffer waits here), setup (uniforms, quads, gun/body/skins setup), then the GPU
// timer's passes (opaque ... hud, CampaignRenderer.GpuMark), overlays (ship/map/replay bar/menu + the GPU timer's
// readback), tail (status line, eviction) and simlooks (a step's app-side looks after the host's step: viewmodel, smooth
// frames, suit, skins). Dev only: launch arg cpusplit 1 (MatchReplayBench.ConfigureBench).
internal sealed partial class CampaignRenderer
{
    bool _cpuSplit;
    const int CpuSegs = 16, CpuSegClear = 3, CpuSegSetup = 4, CpuSegOverlays = 13, CpuSegTail = 14, CpuSegSimLooks = 15;
    static readonly string[] CpuSegNames = { "pre", "sim", "post", "clear", "setup", "opaque", "decal", "stencil", "depth",
        "behind", "front", "suit", "hud", "overlays", "tail", "simlooks" };
    readonly long[] _cpuTicks = new long[CpuSegs], _cpuAlloc = new long[CpuSegs];
    int _cpuCur = -1, _cpuFrames, _cpuSecond = -1, _cpuClearSlow;
    long _cpuMarkTick, _cpuMarkAlloc, _cpuFrameClear;
    double _cpuClearMax;

    // named parts inside a section (dev, 12-11 Gyro perf review): CpuSub("name") books the time since the last CpuSub or
    // CpuMark to that name; the cpusplit line lists them after the sections ("; parts name ms ...")
    readonly System.Collections.Generic.Dictionary<string, long> _cpuSubTicks = new();
    long _cpuSubTick;

    // one slow frame's own sections and parts, a "cpusplit slow frame" line (12-23, the first spawn's frame: a second's
    // average hides it)
    const double CpuSlowMs = 12;
    readonly long[] _cpuFrameTicks = new long[CpuSegs];
    readonly System.Collections.Generic.List<(string Name, long Ticks, long Alloc)> _cpuFrameSubs = new();
    long _cpuSubAllocAt;

    void CpuSlowFrame()
    {
        double Ms(long ticks) => ticks * 1000.0 / Stopwatch.Frequency;
        long total = 0;
        foreach (long t in _cpuFrameTicks) total += t;
        if (Ms(total) >= CpuSlowMs)
        {
            var sb = new System.Text.StringBuilder(400);
            sb.Append(FormattableString.Invariant($"cpusplit slow frame, room {_host?.RoomId ?? -1}: {Ms(total):0.0} ms ="));
            for (int i = 0; i < CpuSegs; i++)
            {
                if (Ms(_cpuFrameTicks[i]) >= 0.2) sb.Append(FormattableString.Invariant($" {CpuSegNames[i]} {Ms(_cpuFrameTicks[i]):0.0}"));
            }
            sb.Append("; parts");
            foreach ((string name, long ticks, long alloc) in _cpuFrameSubs)
            {
                if (Ms(ticks) >= 0.2 || alloc >= 16384) sb.Append(FormattableString.Invariant($" {name} {Ms(ticks):0.0}")).Append(alloc >= 1024 ? $" ({alloc / 1024} KB)" : "");
            }
            Log.Info("MPHPerf", sb.ToString());
        }
        Array.Clear(_cpuFrameTicks);
        _cpuFrameSubs.Clear();
    }

    void CpuSub(string name)
    {
        if (!_cpuSplit) return;
        long t = Stopwatch.GetTimestamp();
        long a = GC.GetAllocatedBytesForCurrentThread();
        _cpuFrameSubs.Add((name, t - _cpuSubTick, a - _cpuSubAllocAt));
        _cpuSubAllocAt = GC.GetAllocatedBytesForCurrentThread();
        _cpuSubTicks[name] = (_cpuSubTicks.TryGetValue(name, out long v) ? v : 0) + t - _cpuSubTick;
        _cpuSubTick = t;
    }

    // a sim step's parts (12-11 sim cost thread): the scene's dev step timer (Scene.HostStepTimer: each entity type's
    // Process, the bots' AI, then the rest of the step by name, "draw list: ..." = building the step's draw items) goes
    // into the same "parts" list, as "s:<name>"; players and bots are summed ("s:bot players" = the bots' Process, "s:bot AI")
    bool _cpuStepTimer;
    readonly System.Collections.Generic.Dictionary<string, long> _cpuSubAlloc = new();
    long _cpuStepAllocAt;

    void CpuStepTimer()
    {
        _cpuStepTimer = true;
        MphRead.Scene.HostStepTimer = (name, ms) =>
        {
            // (first: the part's garbage, less the name string the caller made for an entity's or a bot's call, 22 + 2 bytes a
            // char, 8-aligned; the step's other names are literals)
            bool madeName = name.IndexOf(':') < 0 && !name.StartsWith("bot visibility");
            long allocNow = GC.GetAllocatedBytesForCurrentThread() - (madeName ? (22 + 2 * name.Length + 7) & ~7 : 0);
            if (name == "#step") { _cpuStepAllocAt = GC.GetAllocatedBytesForCurrentThread(); return; } // (a literal: no string made)
            string key = name.StartsWith("bot AI") ? "s:bot AI" : name.StartsWith("player ") ? (name.EndsWith(" bot") ? "s:bot players" : "s:player " + name.Substring(7)) : "s:" + name;
            _cpuSubTicks[key] = (_cpuSubTicks.TryGetValue(key, out long v) ? v : 0) + (long)(ms * Stopwatch.Frequency / 1000.0);
            _cpuFrameSubs.Add((key, (long)(ms * Stopwatch.Frequency / 1000.0), _cpuStepAllocAt != 0 ? allocNow - _cpuStepAllocAt : 0));
            // the garbage made since the last part, listed after the parts as "; sim alloc KB/s" (the parts that made 16 KB or
            // more that second). The timer's own names (an entity type's ToString a call) make garbage too, so the "sim"
            // section's alloc reads high while it's on, more the more entities: spirit1dm1 1048 KB/s with it, 496 without
            // (Odin 12-20)
            if (_cpuStepAllocAt != 0) _cpuSubAlloc[key] = (_cpuSubAlloc.TryGetValue(key, out long al) ? al : 0) + allocNow - _cpuStepAllocAt;
            _cpuStepAllocAt = GC.GetAllocatedBytesForCurrentThread();
        };
    }

    // closes the running section and starts seg (-1: none)
    void CpuMark(int seg)
    {
        if (!_cpuSplit) return;
        if (!_cpuStepTimer) CpuStepTimer();
        long t = Stopwatch.GetTimestamp(), a = GC.GetAllocatedBytesForCurrentThread();
        _cpuSubTick = t;
        _cpuSubAllocAt = a;
        if (_cpuCur >= 0)
        {
            _cpuTicks[_cpuCur] += t - _cpuMarkTick;
            _cpuFrameTicks[_cpuCur] += t - _cpuMarkTick;
            _cpuAlloc[_cpuCur] += a - _cpuMarkAlloc;
            if (_cpuCur == CpuSegClear) _cpuFrameClear += t - _cpuMarkTick;
        }
        _cpuCur = seg;
        _cpuMarkTick = t;
        _cpuMarkAlloc = a;
    }

    void CpuFrameEnd()
    {
        if (!_cpuSplit) return;
        CpuMark(-1);
        CpuSlowFrame();
        double clearMs = _cpuFrameClear * 1000.0 / Stopwatch.Frequency;
        _cpuFrameClear = 0;
        _cpuFrames++;
        if (clearMs > 2) _cpuClearSlow++;
        _cpuClearMax = Math.Max(_cpuClearMax, clearMs);
        int second = (int)_clock.Elapsed.TotalSeconds;
        if (second == _cpuSecond) return;
        if (_cpuSecond >= 0 && _cpuFrames > 0)
        {
            var sb = new System.Text.StringBuilder(400);
            sb.Append("cpusplit room ").Append(_host?.RoomId ?? -1).Append(": ").Append(_cpuFrames).Append(" frames, ms/frame");
            double total = 0;
            for (int i = 0; i < CpuSegs; i++)
            {
                double ms = _cpuTicks[i] * 1000.0 / Stopwatch.Frequency / _cpuFrames;
                total += ms;
                sb.Append(' ').Append(CpuSegNames[i]).Append(' ').Append(ms.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
            }
            sb.Append(" = ").Append(total.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
            sb.Append("; clear >2 ms ").Append(_cpuClearSlow).Append(" max ").Append(_cpuClearMax.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture));
            sb.Append("; alloc KB/s");
            for (int i = 0; i < CpuSegs; i++)
            {
                if (_cpuAlloc[i] >= 1024) sb.Append(' ').Append(CpuSegNames[i]).Append(' ').Append(_cpuAlloc[i] / 1024);
            }
            if (_cpuSubTicks.Count > 0)
            {
                sb.Append("; parts");
                foreach (var kv in _cpuSubTicks)
                {
                    sb.Append(' ').Append(kv.Key).Append(' ').Append((kv.Value * 1000.0 / Stopwatch.Frequency / _cpuFrames).ToString("0.000", System.Globalization.CultureInfo.InvariantCulture));
                }
                _cpuSubTicks.Clear();
            }
            if (_cpuSubAlloc.Count > 0)
            {
                sb.Append("; sim alloc KB/s");
                foreach (var kv in _cpuSubAlloc)
                {
                    if (kv.Value >= 16 * 1024) sb.Append(' ').Append(kv.Key).Append(' ').Append(kv.Value / 1024);
                }
                _cpuSubAlloc.Clear();
            }
            Log.Info("MPHPerf", sb.ToString());
        }
        _cpuSecond = second;
        _cpuFrames = _cpuClearSlow = 0;
        _cpuClearMax = 0;
        Array.Clear(_cpuTicks);
        Array.Clear(_cpuAlloc);
    }
}
