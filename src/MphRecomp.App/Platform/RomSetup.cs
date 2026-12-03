using System.Text;

namespace MphRecomp.App;

// First launch: nothing of the game ships with the app, so before the front end can draw anything the player picks
// their own ROM and it is unpacked into the app's own storage (MphRead's Extract). The hosts' setup screens (Android:
// RomSetupActivity; Windows: RomSetupScreen) show the file picker and these steps' messages.
internal static class RomSetup
{
    // the marker a finished unpack leaves in filesDir (the hosts go straight to the game when it's there)
    public static string MarkerPath(string filesDir) => Path.Combine(filesDir, ".extracted");

    public static bool IsExtracted(string filesDir) => File.Exists(MarkerPath(filesDir));

    public static string? Unsupported(string romPath)
    {
        using var rom = File.OpenRead(romPath);
        return MphRecomp.Import.HuntersCartridge.Inspect(rom, out _, out _, allowEurope: false);
    }

    public static string Describe(string root) => MphRecomp.Import.HuntersCartridge.Describe(root);

    // Unpacks the ROM into filesDir (MphRead's working directory), reporting MphRead's own progress lines; true when
    // done (the marker is written). Runs on a worker thread.
    public static bool Extract(string romPath, string filesDir, Action<string> log, bool allowEurope = false)
    {
        try
        {
            using var rom = File.OpenRead(romPath);
            if (MphRecomp.Import.HuntersCartridge.Inspect(rom, out string root, out string checksum, allowEurope) is string reason)
            {
                log(reason);
                return false;
            }
            Directory.CreateDirectory(filesDir);
            Directory.SetCurrentDirectory(filesDir);
            TextWriter prev = Console.Out;
            Console.SetOut(new ForwardWriter(log));
            try
            {
                log("Extracting…");
                MphRead.Extract.Setup(romPath, selectImportedVersion: true);
            }
            finally
            {
                Console.SetOut(prev);
            }
            string tree = Path.Combine(filesDir, "files");
            string mine = Path.Combine(tree, root);
            int count = Directory.Exists(mine) ? Directory.GetFiles(mine, "*", SearchOption.AllDirectories).Length : 0;
            if (count == 0)
            {
                log("Nothing was extracted -- is this a Metroid Prime Hunters ROM?");
                return false;
            }
            File.WriteAllText(MarkerPath(filesDir), $"version={MphRead.AppInfo.Version}\nrom={root}\nsha1={checksum}\nfiles={count}");
            log($"Done: {Describe(root)} ({root}), {count} files.");
            return true;
        }
        catch (Exception ex)
        {
            log("Extraction failed: " + ex.Message);
            return false;
        }
    }

    sealed class ForwardWriter : TextWriter
    {
        readonly Action<string> _sink;
        readonly StringBuilder _line = new();
        public ForwardWriter(Action<string> sink) => _sink = sink;
        public override Encoding Encoding => Encoding.UTF8;

        public override void Write(char c)
        {
            if (c == '\n')
            {
                _sink(_line.ToString());
                _line.Clear();
            }
            else if (c != '\r')
            {
                _line.Append(c);
            }
        }

        public override void Write(string? s)
        {
            if (string.IsNullOrEmpty(s)) return;
            foreach (char c in s) Write(c);
        }
    }
}
