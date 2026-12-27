using System;
using System.IO;
using System.Text;

namespace MphRecomp.Replay
{
    // Owner 2026-11-01: "if a replay can't be played I don't want it to be playable at all". A replay that doesn't match
    // this build is refused up front by its header and data fingerprint (ReplayPlayer.CheckBeforeStart, ReplayData).
    // Should one still be seen not to play exactly -- by the viewer reaching a differing step, or by the background
    // prepare (ReplayPrep.Run) -- that is written here, and from then on the REPLAYS list and the open path refuse it with
    // the step named, up front.
    //   <data>/replays/verdicts/<key>.txt   (key = this build + the replay file as it is on disk; another build re-checks)
    public static class ReplayVerdict
    {
        static string? Dir => ReplayData.ReplaysRoot is string root ? Path.Combine(root, "replays", "verdicts") : null;

        static string Key(string path, ReplayFile header)
        {
            var info = new FileInfo(path);
            ulong h = 14695981039346656037UL;
            void Add(ReadOnlySpan<byte> b)
            {
                foreach (byte x in b) h = (h ^ x) * 1099511628211UL;
            }
            Add(Encoding.UTF8.GetBytes(ReplayPrep.BuildId));
            Add(Encoding.UTF8.GetBytes(header.Build));
            Add(BitConverter.GetBytes(info.Length));
            Add(BitConverter.GetBytes(info.LastWriteTimeUtc.Ticks));
            Add(BitConverter.GetBytes(header.Rng1));
            Add(BitConverter.GetBytes(header.Rng2));
            return h.ToString("x16");
        }

        // null = not known to differ on this build; else why it can't be played
        public static string? Refused(string path, ReplayFile header)
        {
            try
            {
                if (Dir is not string dir || !File.Exists(path)) return null;
                string file = Path.Combine(dir, Key(path, header) + ".txt");
                return File.Exists(file) ? File.ReadAllText(file) : null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        // (a viewer or prepare that saw step `step` differ) marks the replay unplayable on this build
        public static void MarkFailed(string path, ReplayFile header, int step) =>
            MarkFailed(path, header, $"it doesn't play exactly as recorded on this build (differs from {Clock(step)})");

        // the same with the reason given (a prepare refused after the match started, or one that threw)
        public static void MarkFailed(string path, ReplayFile header, string why)
        {
            try
            {
                if (Dir is not string dir || !File.Exists(path)) return;
                Directory.CreateDirectory(dir);
                string key = Key(path, header);
                File.WriteAllText(Path.Combine(dir, key + ".txt"), why);
                File.Delete(Path.Combine(dir, key + ".ok")); // (seen to differ: that wins over any earlier "plays")
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        // ---- proven on this build (owner 2026-12-11, "Yes, go ahead": a replay plays on this build once this build has
        // seen it play exactly; until then it's greyed like a refused one, never opened) ----
        //   <data>/replays/verdicts/<key>.ok   one line: how it was proven
        // Written by ReplayLibrary.Save (a match this device recorded, or took part in and got the host's file of, on this
        // build: the same code that played it), SaveClip (cut from a replay that played here), and every prepare or proof
        // pass that played it to its end exactly (ReplayProof.RunJob: the keyframe prepare, or the proof-only pass). A
        // friend's replay, an opened file and anything recorded by another build wait for the menus' check (ReplayProof).

        // whether this build has seen it play exactly (and not since seen it differ)
        public static bool Proven(string path, ReplayFile header)
        {
            try
            {
                if (Dir is not string dir || !File.Exists(path)) return false;
                var ok = new FileInfo(Path.Combine(dir, Key(path, header) + ".ok"));
                if (!ok.Exists) return false;
                // (still in use: kept from PruneOld)
                if (ok.LastWriteTimeUtc < DateTime.UtcNow.AddDays(-30)) ok.LastWriteTimeUtc = DateTime.UtcNow;
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return false;
            }
        }

        public static void MarkPlayable(string path, ReplayFile header, string how)
        {
            try
            {
                if (Dir is not string dir || !File.Exists(path)) return;
                Directory.CreateDirectory(dir);
                string key = Key(path, header);
                if (File.Exists(Path.Combine(dir, key + ".txt"))) return; // (seen to differ on this build: stays refused)
                File.WriteAllText(Path.Combine(dir, key + ".ok"), how);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        // the marks of replays and builds long gone (none read for `age`; Proven keeps a used one fresh): a mark is ~100
        // bytes, but every build writes its own for every replay
        public static void PruneOld(TimeSpan age)
        {
            try
            {
                if (Dir is not string dir || !Directory.Exists(dir)) return;
                DateTime before = DateTime.UtcNow - age;
                foreach (FileInfo f in new DirectoryInfo(dir).GetFiles())
                {
                    if (f.Extension is ".ok" or ".txt" && f.LastWriteTimeUtc < before)
                    {
                        try { f.Delete(); } catch (IOException) { }
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }

        // a step as m:ss at the sim's 60 steps a second
        public static string Clock(int step)
        {
            int s = step / 60;
            return $"{s / 60}:{s % 60:00}";
        }
    }
}
