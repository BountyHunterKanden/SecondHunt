using System;
using System.IO;
using MphRecomp.Import;
using MphRecomp.Import.Disc;
using MphRecomp.Import.Switch;

namespace MphRead
{
    // -discbanner <disc or .xci> <out.png> [prod.keys]: a disc's own title picture as IMPORT GAMES' card shows it
    // (ImportBanners, WiiBanner); a Switch game's icon is written as the JPEG it is
    public static class BannerTool
    {
        public static int Run(string[] args)
        {
            using var s = new FileStream(args[1], FileMode.Open, FileAccess.Read, FileShare.Read);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            if (SwitchGame.Detect(s) != SwitchFileFormat.Unknown)
            {
                byte[]? icon = SwitchGame.Icon(s, SwitchKeys.FromFile(args[3]));
                if (icon != null) File.WriteAllBytes(args[2] + ".jpg", icon);
                Console.WriteLine($"icon: {icon?.Length ?? 0} bytes, {clock.ElapsedMilliseconds} ms");
                return icon == null ? 1 : 0;
            }
            // (an opening.bnr on its own: the game's ID after the PNG)
            bool alone = args[1].EndsWith(".bnr", StringComparison.OrdinalIgnoreCase);
            using IFileSource? disc = alone ? null : DiscImage.Open(s);
            byte[] bnr = disc?.ReadFile("opening.bnr") ?? File.ReadAllBytes(args[1]);
            string id = disc?.GameId ?? args[3];
            // (out.bnr / out.txt: the disc's opening.bnr itself / its file list with sizes, no picture)
            if (args[2].EndsWith(".bnr", StringComparison.OrdinalIgnoreCase)) { File.WriteAllBytes(args[2], bnr); return 0; }
            // (out.pac <path>: that file of the disc, as it is)
            if (args[2].EndsWith(".pac", StringComparison.OrdinalIgnoreCase) && disc != null) { File.WriteAllBytes(args[2], disc.ReadFile(args[3])); return 0; }
            if (args[2].EndsWith(".txt", StringComparison.OrdinalIgnoreCase) && disc is FstFileSystem fs)
            {
                File.WriteAllLines(args[2], System.Linq.Enumerable.Select(fs.Files, f => $"{f.Path}\t{f.Size}"));
                return 0;
            }
            byte[]? rgba = MphRecomp.Frontend.ImportBanners.Decode(bnr);
            bool cube = rgba != null;
            rgba ??= WiiBanner.Decode(bnr, id);
            Console.WriteLine($"{id}: {(cube ? "GameCube" : rgba != null ? "Wii" : "no")} banner, {clock.ElapsedMilliseconds} ms");
            if (rgba == null) return 1;
            MphRecomp.Import.PngOut.Write(args[2], rgba, cube ? 96 : WiiBanner.Width, cube ? 32 : WiiBanner.Height);
            return 0;
        }
    }
}
