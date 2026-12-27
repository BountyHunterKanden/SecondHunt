using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;

namespace MphRecomp.Replay
{
    // The replay gate (owner 2026-12-11, "Yes, go ahead"): a replay plays on this build once this build has seen it play
    // exactly (ReplayVerdict.Proven). One this device just played is proven as it's saved (ReplayLibrary.Save); anything
    // else -- recorded by another build (after an update), a friend's, an opened file -- is greyed in REPLAYS like a refused
    // one until the menus have played it here:
    //   - the app (Tick, from the menus only) starts one check at a time in the prepare process (ReplayPrepHost /
    //     ReplayPrepService / the desktop's --replayprep), newest replay first;
    //   - the check is the keyframe prepare itself (ReplayPrep.Run, which checks every step), so a replay proven this way
    //     also seeks instantly; a short one (under ReplayPrep.MinSteps), one past the keyframe budget, PREPARE REPLAYS: OFF,
    //     or one whose keyframes can't be written gets the proof-only pass (ReplayVerify: every step checked, no keyframes);
    //   - a match (or a replay being watched) holds MatchLock: the check stops within a second and goes on from its last
    //     keyframe when the menus are back, so it never delays a match's own prepare or costs it frame time;
    //   - played exactly -> MarkPlayable; differs or refused -> MarkFailed (greyed for good on this build, with why).
    // (The 11-01 verify-first was rolled back for delaying the just-played match's prepare and for WAIT states on every
    // replay. Here a replay this build played never waits, and nothing runs while a match does.)
    public static class ReplayProof
    {
        // the greyed row's reason while it waits (ReplayInfo.Pending)
        public const string PendingText = "this build hasn't checked it plays exactly yet; it plays once the check (in the menus) is done";

        // ---- the app's side ----

        // set by the platform: starts a check of (replay file, its sidecar, mode) in the prepare process. mode: Keyframes or Proof
        public static Action<string, string, string>? Start;
        public const string Keyframes = "menu-keyframes", Proof = "menu-proof";

        // a check settled (a row ungreys, or stays greyed for good): the REPLAYS page re-reads its list
        public static event Action? Changed;

        // a line for the app's log
        public static Action<string>? Log;

        // true while a menus' check runs and no match is on: its process may use every CPU (Android: a second binding
        // without NotForeground, as the background cores ran it ~5x slower than the PC, Odin 12-11); false the moment a
        // match begins. The check's threads stay at background priority, under the menus' own.
        public static Action<bool>? Boost;
        static bool s_boost;
        static readonly object s_boostLock = new();

        static void SetBoost(bool on)
        {
            lock (s_boostLock)
            {
                lock (s_matchLock)
                {
                    if (s_wanted) on = false;
                }
                if (on == s_boost) return;
                s_boost = on;
                try
                {
                    Boost?.Invoke(on);
                }
                catch (Exception ex)
                {
                    Log?.Invoke("replay check: boost " + ex.Message);
                }
            }
        }

        static string LockDir(string dataDir) => Path.Combine(dataDir, "replays", "verdicts");
        public static string MatchLockPath(string dataDir) => Path.Combine(LockDir(dataDir), "match.lock");
        static string JobLockPath(string dataDir) => Path.Combine(LockDir(dataDir), "check.lock");
        static string LastPath(string dataDir) => Path.Combine(LockDir(dataDir), "check.last");

        static FileStream? s_match;
        static readonly object s_matchLock = new();

        // a match or a replay viewer starts (the app's process): held until MatchEnded, or the process's end
        public static void MatchBegan(string dataDir)
        {
            lock (s_matchLock)
            {
                s_wanted = true;
            }
            SetBoost(false);
            lock (s_matchLock)
            {
                if (s_match != null) return;
            }
            // (on a worker: a check probing the lock this instant makes the open fail; it's retried, never on the match's thread)
            Task.Run(async () =>
            {
                for (int i = 0; i < 40; i++)
                {
                    try
                    {
                        Directory.CreateDirectory(LockDir(dataDir));
                        var f = new FileStream(MatchLockPath(dataDir), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                        lock (s_matchLock)
                        {
                            if (s_match == null && s_wanted) { s_match = f; return; }
                        }
                        f.Dispose(); // (ended meanwhile, or held already)
                        return;
                    }
                    catch (IOException)
                    {
                        await Task.Delay(50);
                    }
                    catch (UnauthorizedAccessException)
                    {
                        return;
                    }
                }
            });
        }

        static bool s_wanted;

        public static void MatchEnded()
        {
            lock (s_matchLock)
            {
                s_wanted = false;
                s_match?.Dispose();
                s_match = null;
            }
        }

        // whether a match (or a replay viewer) is running in the app now: MatchLock held
        public static bool MatchRunning(string dataDir) => File.Exists(MatchLockPath(dataDir)) && Held(MatchLockPath(dataDir));

        static bool Held(string path)
        {
            try
            {
                using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None)) { }
                return false;
            }
            catch (FileNotFoundException)
            {
                return false;
            }
            catch (DirectoryNotFoundException)
            {
                return false;
            }
            catch (IOException)
            {
                return true;
            }
            catch (UnauthorizedAccessException)
            {
                return true;
            }
        }

        // the one check the app has started and not seen settle
        static string? s_job;
        static long s_jobSince;
        static bool s_jobSeen;
        static readonly Dictionary<string, int> s_tries = new(StringComparer.Ordinal);
        static Task? s_scan;
        static long s_next;
        static bool s_pruned;
        // a check that ended twice without settling (it crashed its process, or never ran): greyed for good on this build
        const int MaxTries = 2;
        // how long a started check may wait behind other prepares (one process does them one at a time) before it's
        // counted as never run
        const long QueuedMs = 10 * 60 * 1000;

        // every menu frame (RecompMenus.Tick: the menus only, never in a match). prepare: RecompSettings.PrepareReplays
        public static void Tick(string dataDir, string prepare)
        {
            if (Start == null) return;
            long now = Environment.TickCount64;
            if (now < s_next || s_scan is { IsCompleted: false }) return;
            s_next = now + 2000;
            s_scan = Task.Run(() =>
            {
                try
                {
                    Step(dataDir, prepare);
                }
                catch (Exception ex)
                {
                    Log?.Invoke("replay check: " + ex.Message);
                }
                bool busy = s_job != null;
                SetBoost(busy && !MatchRunning(dataDir));
            });
        }

        static void Step(string dataDir, string prepare)
        {
            ReplayData.ReplaysRoot = dataDir;
            if (!s_pruned)
            {
                s_pruned = true;
                ReplayVerdict.PruneOld(TimeSpan.FromDays(90));
            }
            if (MatchRunning(dataDir)) return;
            long now = Environment.TickCount64;
            if (s_job is string job)
            {
                ReplayInfo info = ReplayLibrary.Describe(job, pinned: false);
                if (!File.Exists(job) || !info.Pending)
                {
                    Log?.Invoke($"replay check: {Path.GetFileName(job)} {(info.PlaysHere ? "plays on this build" : File.Exists(job) ? "refused: " + info.Refused : "gone")}");
                    s_job = null;
                    Changed?.Invoke();
                }
                else if (Held(JobLockPath(dataDir)))
                {
                    s_jobSeen = true;
                    return;
                }
                else if (s_jobSeen || now - s_jobSince > QueuedMs)
                {
                    // it ended without settling: stopped for a match (goes on now), or it never finished
                    string last = ReadLast(dataDir, job);
                    if (last != "cancelled")
                    {
                        int tries = s_tries.GetValueOrDefault(job) + 1;
                        s_tries[job] = tries;
                        Log?.Invoke($"replay check: {Path.GetFileName(job)} ended unsettled ({(last.Length > 0 ? last : "no result")}), try {tries}");
                        if (tries >= MaxTries && info.Header != null)
                        {
                            ReplayVerdict.MarkFailed(job, info.Header, "it couldn't be checked on this build (" + (last.Length > 0 ? last : "the check stopped") + ")");
                            Changed?.Invoke();
                        }
                    }
                    s_job = null;
                }
                else
                {
                    return; // (still queued behind another prepare)
                }
            }
            if (ReplayLibrary.Saving) return; // (the match just played isn't marked playable yet: the next look)
            foreach (string path in ReplayLibrary.Recent(dataDir).Concat(ReplayLibrary.Pinned(dataDir)).Concat(ReplayLibrary.Shared(dataDir))
                .OrderByDescending(Path.GetFileName, StringComparer.Ordinal))
            {
                if (s_tries.GetValueOrDefault(path) >= MaxTries || ReplayLibrary.Modded(path)) continue;
                ReplayInfo info = ReplayLibrary.Describe(path, pinned: false);
                if (!info.Pending || info.Header == null) continue;
                string mode = ModeFor(dataDir, info.Steps, prepare);
                string sidecar = "";
                if (mode == Keyframes) sidecar = ReplayPrep.SidecarPath(dataDir, ReplayFile.Load(path));
                s_job = path;
                s_jobSince = now;
                s_jobSeen = false;
                Log?.Invoke($"replay check: {Path.GetFileName(path)} ({info.Header.Build}, {info.Steps} steps): {(mode == Keyframes ? "keyframes" : "proof only")}");
                Start!(Path.GetFullPath(path), sidecar, mode);
                return;
            }
        }

        // keyframes (the proof and instant seek in one pass) unless PREPARE REPLAYS is OFF, the replay is too short to
        // prepare, or its keyframes would push the sidecars past ~3/4 of what ReplayPrep.Prune keeps (the newest come first,
        // so they get the keyframes; older ones are only proven, and prepared at their first opening as before)
        public static string ModeFor(string dataDir, int steps, string prepare)
        {
            if (prepare == "off" || steps < ReplayPrep.MinSteps) return Proof;
            long used = 0;
            try
            {
                string dir = ReplayPrep.Dir(dataDir);
                // (this build's only: another build's are never read again, and Prune takes them first, as the least recently written)
                if (Directory.Exists(dir)) used = new DirectoryInfo(dir).GetFiles("*" + ReplayPrep.Extension)
                    .Where(f => KeyframeSidecar.OfThisBuild(f.FullName)).Sum(f => f.Length);
            }
            catch (IOException)
            {
            }
            return used + steps * SidecarBytesPerStep > ReplayPrep.KeepBytes * 3 / 4 ? Proof : Keyframes;
        }

        // a sidecar's size a step, roughly (PC 12-11: 5.9 MB a match-minute)
        const long SidecarBytesPerStep = 1700;

        static string ReadLast(string dataDir, string job)
        {
            try
            {
                string[] lines = File.ReadAllLines(LastPath(dataDir));
                return lines.Length >= 2 && string.Equals(Path.GetFullPath(lines[0]), Path.GetFullPath(job), StringComparison.Ordinal) ? lines[1] : "";
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return "";
            }
        }

        // ---- the prepare process's side ----

        // A check started by Tick: plays `file` (at `path`) once, keyframes or proof only, and writes the verdict. Holds
        // JobLock while it runs; stops ("cancelled") within a second of a match starting. null = proven; else why not.
        public static string? RunJob(string dataDir, ReplayFile file, string path, string sidecar, string mode, Action<string>? log = null)
        {
            ReplayData.ReplaysRoot = dataDir;
            Directory.CreateDirectory(LockDir(dataDir));
            FileStream jobLock;
            try
            {
                jobLock = new FileStream(JobLockPath(dataDir), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (IOException)
            {
                return "another check is running";
            }
            string result;
            using (jobLock)
            {
                try
                {
                    result = RunLocked(dataDir, file, path, sidecar, mode, log) ?? "proven";
                }
                catch (Exception ex)
                {
                    // (the app counts it: twice and it's greyed for good, ReplayProof.Step)
                    log?.Invoke("the check threw: " + ex);
                    result = "error: " + ex.GetType().Name + ": " + ex.Message;
                }
            }
            try
            {
                File.WriteAllLines(LastPath(dataDir), new[] { path, result });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
            return result == "proven" ? null : result;
        }

        static string? RunLocked(string dataDir, ReplayFile file, string path, string sidecar, string mode, Action<string>? log)
        {
            if (ReplayVerdict.Refused(path, file) is string refused) return "refused already: " + refused;
            if (ReplayVerdict.Proven(path, file)) return null;
            int n = 0;
            bool Cancel() => ++n % 60 == 0 && MatchRunning(dataDir);
            if (MatchRunning(dataDir)) return "cancelled";
            if (mode == Keyframes && sidecar.Length > 0 && ReplayPrep.Worth(file))
            {
                string? why = ReplayPrep.Run(file, sidecar, Cancel, null, log);
                if (why == null)
                {
                    ReplayVerdict.MarkPlayable(path, file, "its keyframes were prepared on this build (every step exact)");
                    return null;
                }
                // (a match began, or the viewer's own prepare of it holds the sidecar: the app starts it again later)
                if (why == "cancelled" || why == "another process is preparing it") return "cancelled";
                if (Settle(path, file, why)) return why;
                log?.Invoke($"keyframes stopped ({why}): proving it without them");
            }
            var sw = System.Diagnostics.Stopwatch.StartNew();
            ReplayVerify.Result r = ReplayVerify.Run(file, null, Cancel);
            if (r.Cancelled) return "cancelled";
            log?.Invoke($"proof pass: {r.Verdict}, {sw.Elapsed.TotalSeconds:0.0} s with the load");
            if (r.Refused != null)
            {
                ReplayVerdict.MarkFailed(path, file, r.Refused);
                return "refused: " + r.Refused;
            }
            if (r.FailedAt >= 0)
            {
                ReplayVerdict.MarkFailed(path, file, r.FailedAt);
                return $"differs from the recording at step {r.FailedAt}";
            }
            if (!r.Exact)
            {
                ReplayVerdict.MarkFailed(path, file, $"it doesn't play exactly as recorded on this build (the match ends at {ReplayVerdict.Clock(r.Steps)})");
                return r.Verdict;
            }
            ReplayVerdict.MarkPlayable(path, file, $"played exactly on this build ({r.Steps} steps)");
            return null;
        }

        // a prepare's answer that settles the replay as unplayable here (marked); false = it says nothing either way
        public static bool Settle(string path, ReplayFile file, string why)
        {
            const string differs = "differs from the recording at step ";
            if (why.StartsWith(differs, StringComparison.Ordinal) && int.TryParse(why.AsSpan(differs.Length), out int failedAt))
            {
                ReplayVerdict.MarkFailed(path, file, failedAt);
                return true;
            }
            if (why.StartsWith("refused: ", StringComparison.Ordinal))
            {
                ReplayVerdict.MarkFailed(path, file, why["refused: ".Length..]);
                return true;
            }
            return false;
        }
    }
}
