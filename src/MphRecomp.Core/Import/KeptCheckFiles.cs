using System;
using System.IO;

namespace MphRecomp.Import
{
    // The copies' check in its own process (owner 2026-12-07 "cant we make this happen on install or something instead of
    // when the game is loaded" -> "Yes, build it"): an update that changes an importer re-makes those items from the kept
    // files once (ImportService.CheckKept). In the game's own process that took the game's cores (Odin vc 891: Phendrana
    // Shorelines' bot navigation, 9.4 s on 6 cores, in Celestial Gateway's first seconds), so each platform runs it in a
    // process of its own at background priority (Android :keptcheck, started at install and by the app; the desktop this
    // app again with --keptcheck), and the two sides talk through three files in <root>/import:
    //   keptcheck.lock  held (FileShare.None) by the process doing the check, so a second one waits and the app sees it running
    //   keptcheck.done  the token of the last run that ended (done, stopped or failed); the app waits for its own token
    //   keptcheck.stop  ticks of the last stop asked for (an import writes the same manifests); a run started before then stops
    public static class KeptCheckFiles
    {
        static string Dir(string root) => Path.Combine(root, "import");
        static string LockPath(string root) => Path.Combine(Dir(root), "keptcheck.lock");
        static string DonePath(string root) => Path.Combine(Dir(root), "keptcheck.done");
        static string StopPath(string root) => Path.Combine(Dir(root), "keptcheck.stop");

        // a run's token: its start time first, so a stop asked for after the app started it reaches it even before it began
        public static string NewToken() => DateTime.UtcNow.Ticks + "-" + Guid.NewGuid().ToString("N")[..8];

        public static long TokenTicks(string token)
            => Int64.TryParse(token.AsSpan(0, Math.Max(0, token.IndexOf('-'))), out long t) ? t : DateTime.UtcNow.Ticks;

        // the lock, or null while another process holds it (null too when the folder can't be written: then nothing waits on it)
        public static FileStream? TryLock(string root, out bool held)
        {
            held = false;
            try
            {
                Directory.CreateDirectory(Dir(root));
                return new FileStream(LockPath(root), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
            }
            catch (UnauthorizedAccessException) { return null; }
            catch (IOException) { held = true; return null; }
        }

        // a check is running in some process
        public static bool Running(string root)
        {
            using FileStream? l = TryLock(root, out bool held);
            return held;
        }

        public static void WriteDone(string root, string token)
        {
            Directory.CreateDirectory(Dir(root));
            File.WriteAllText(DonePath(root) + ".new", token);
            File.Move(DonePath(root) + ".new", DonePath(root), overwrite: true);
        }

        public static string? ReadDone(string root)
        {
            try { return File.Exists(DonePath(root)) ? File.ReadAllText(DonePath(root)).Trim() : null; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        }

        public static void RequestStop(string root)
        {
            try
            {
                Directory.CreateDirectory(Dir(root));
                File.WriteAllText(StopPath(root), DateTime.UtcNow.Ticks.ToString(System.Globalization.CultureInfo.InvariantCulture));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }

        // a stop was asked for at or after `since` (a token's ticks)
        public static bool StopAsked(string root, long since)
        {
            try
            {
                return File.Exists(StopPath(root)) && Int64.TryParse(File.ReadAllText(StopPath(root)).Trim(), out long t) && t >= since;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        }
    }
}
