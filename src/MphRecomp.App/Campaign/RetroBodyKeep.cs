using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace MphRecomp.App;

// The native bodies a match loaded, kept for the next match (owner 2026-12-19: lobby START -> map load hitched
// and the menus' sound skipped with six HD (SSBB) seats: ~13 bodies (hunter, alt form, bomb / turret) were read and decoded
// from disk on 13 threads at every tap, and their allocations set off 110-130 ms stop-the-world .NET collections during the
// lead-in, which stop the menus' frame and their sound mixer too). A kept body keeps its CPU side (body, batches, vertices,
// decoded pixels: 1-25 MB each, an HD alt form's textures 12-24 MB) and makes its GL objects again in the next match's context (CampaignRetroBody.ResetGl).
// Taken once (one match draws it), given back as the match shuts down; a body whose folder changed (a new import or a
// pushed body) is read again. Same idea as Read's kept hunter models.
internal static class RetroBodyKeep
{
    // the most kept, least recently used dropped first: a twentieth of the device's memory, 160-640 MB (six HD seats keep
    // ~13 bodies, a few hundred MB; the Odin's 11 GB keeps ~560 MB, a 3 GB phone 160 MB)
    static readonly long MaxBytes = Math.Clamp(DeviceMemory() / 20, 160L << 20, 640L << 20);

    static long DeviceMemory()
    {
        try
        {
            if (File.Exists("/proc/meminfo")) // Android, Linux
                foreach (string line in File.ReadLines("/proc/meminfo"))
                    if (line.StartsWith("MemTotal:", StringComparison.Ordinal))
                        return long.Parse(line.Split(' ', StringSplitOptions.RemoveEmptyEntries)[1], System.Globalization.CultureInfo.InvariantCulture) * 1024;
            return GC.GetGCMemoryInfo().TotalAvailableMemoryBytes;
        }
        catch
        {
            return 0;
        }
    }

    sealed class Entry
    {
        public CampaignRetroBody Body = null!;
        public string Stamp = "";
        public long Used;
    }

    static readonly Dictionary<string, Entry> s_kept = new(StringComparer.OrdinalIgnoreCase);
    static readonly object s_lock = new();
    static long s_clock;

    // the folder's files (names, sizes, times): a body read from a folder that changed since isn't handed back
    public static string Stamp(string dir)
    {
        try
        {
            var sb = new StringBuilder();
            string[] files = Directory.GetFiles(dir);
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            foreach (string f in files)
            {
                var fi = new FileInfo(f);
                sb.Append(fi.Name).Append(':').Append(fi.Length).Append(':').Append(fi.LastWriteTimeUtc.Ticks).Append(';');
            }
            return sb.ToString();
        }
        catch
        {
            return "";
        }
    }

    // a worker (the body loads): the kept body for this folder, made ready for a new match, or null (read it)
    public static CampaignRetroBody? Take(string dir, string stamp)
    {
        if (stamp == "") return null;
        CampaignRetroBody? body;
        lock (s_lock)
        {
            if (!s_kept.TryGetValue(dir, out Entry? e)) return null;
            s_kept.Remove(dir);
            if (e.Stamp != stamp || e.Body.Failed) return null;
            body = e.Body;
        }
        body.ReuseInNewMatch();
        Log.Info("MPHCampaign", $"body {body.Id}: kept from the last match (not read again)");
        return body;
    }

    // the match's shutdown: its bodies back for the next match
    public static void Give(IEnumerable<CampaignRetroBody> bodies)
    {
        int dropped = 0;
        long total = 0;
        lock (s_lock)
        {
            foreach (CampaignRetroBody b in bodies)
            {
                if (b.Failed || b.KeepStamp is not string stamp || stamp == "" || !b.HasCpuCopy) continue;
                s_kept[b.KeepDir] = new Entry { Body = b, Stamp = stamp, Used = ++s_clock };
            }
            foreach (Entry e in s_kept.Values) total += e.Body.KeptBytes;
            while (total > MaxBytes && s_kept.Count > 0)
            {
                string? oldest = null;
                long at = long.MaxValue;
                foreach (var (k, e) in s_kept) if (e.Used < at) { at = e.Used; oldest = k; }
                if (oldest == null) break;
                total -= s_kept[oldest].Body.KeptBytes;
                s_kept.Remove(oldest);
                dropped++;
            }
            Log.Info("MPHCampaign", $"bodies kept for the next match: {s_kept.Count}, {total / 1048576.0:0} MB of {MaxBytes >> 20} MB"
                + (dropped > 0 ? $" ({dropped} dropped, over the cap)" : ""));
        }
    }
}

internal sealed partial class CampaignRenderer
{
    // ShutdownOnce: this match's native bodies (MatchSkins' _bodies, and loads that finished but weren't in place yet)
    // kept for the next match
    void KeepBodiesForNextMatch()
    {
        try
        {
            var give = new List<CampaignRetroBody>(_bodies.Values);
            foreach (var t in _bodyLoads.Values) if (t.IsCompletedSuccessfully && t.Result is CampaignRetroBody b) give.Add(b);
            RetroBodyKeep.Give(give);
        }
        catch (Exception ex)
        {
            Log.Warn("MPHCampaign", "keeping the bodies: " + ex.Message);
        }
    }
}
