using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using MphRecomp.Import;
using MphRecomp.Import.Disc;

namespace MphRead
{
    // -ziptest <zip> [<the same disc unzipped>]: a disc inside a .zip (Core Import/Disc/ZipDisc.cs, owner 2026-12-11 "read in
    // place") reads exactly like the plain image. With the plain image: the image bytes compared in full (sequential) and
    // at 300 random offsets (backwards seeks use the resume points), then every file of the game tree by SHA-1. Without:
    // opens it, prints the disc id and file count, and times a full read of every file.
    internal static class ZipDiscTest
    {
        public static int Run(string[] args)
        {
            if (args.Length < 2) { Console.WriteLine("usage: -ziptest <zip> [<plain image>]"); return 1; }
            string zip = args[1];
            string? plain = args.Length >= 3 && !args[2].StartsWith("-") ? args[2] : null;
            int fails = 0;
            var sw = Stopwatch.StartNew();
            using (var zf = File.OpenRead(zip))
            using (Stream inner = ZipDisc.OpenInner(zf, leaveOpen: true, out string name))
            {
                Console.WriteLine($"  {Path.GetFileName(zip)}: {name}, {inner.Length} bytes, {DiscImage.Detect(zf)} ({DiscImage.PlatformOf(zf)})");
                if (plain != null)
                {
                    using var pf = File.OpenRead(plain);
                    if (pf.Length != inner.Length)
                    {
                        Console.WriteLine($"  (image sizes differ: {inner.Length} vs {pf.Length}; skipping the raw compare)");
                    }
                    else
                    {
                        var a = new byte[1 << 20]; var b = new byte[1 << 20];
                        long off = 0;
                        while (off < pf.Length)
                        {
                            int n = (int)Math.Min(a.Length, pf.Length - off);
                            inner.Position = off; inner.ReadExactly(a, 0, n);
                            pf.Position = off; pf.ReadExactly(b, 0, n);
                            if (!a.AsSpan(0, n).SequenceEqual(b.AsSpan(0, n))) { Console.WriteLine($"  FAIL sequential: differs in [{off}, {off + n})"); fails++; break; }
                            off += n;
                        }
                        Console.WriteLine($"  sequential compare of {pf.Length} bytes: {(fails == 0 ? "same" : "DIFFERENT")} in {sw.Elapsed.TotalSeconds:0.0} s");
                        var rng = new Random(1211);
                        var t = Stopwatch.StartNew();
                        for (int i = 0; i < 300; i++)
                        {
                            long o = (long)(rng.NextDouble() * (pf.Length - 1));
                            int n = (int)Math.Min(1 + rng.Next(256 << 10), pf.Length - o);
                            inner.Position = o; inner.ReadExactly(a, 0, n);
                            pf.Position = o; pf.ReadExactly(b, 0, n);
                            if (!a.AsSpan(0, n).SequenceEqual(b.AsSpan(0, n))) { Console.WriteLine($"  FAIL random read {i}: [{o}, {o + n})"); fails++; break; }
                        }
                        Console.WriteLine($"  300 random reads: {(fails == 0 ? "same" : "DIFFERENT")}, {t.Elapsed.TotalMilliseconds / 300:0.0} ms each");
                    }
                }
            }
            sw.Restart();
            using (IFileSource z = DiscImage.Open(zip))
            {
                var paths = z.Paths.OrderBy(p => p, StringComparer.Ordinal).ToList();
                Console.WriteLine($"  game tree: {z.GameId} '{z.Title}', {paths.Count} files");
                using IFileSource? p = plain != null ? DiscImage.Open(plain) : null;
                if (p != null && !paths.SequenceEqual(p.Paths.OrderBy(x => x, StringComparer.Ordinal)))
                {
                    Console.WriteLine("  FAIL: file lists differ"); fails++;
                }
                long bytes = 0;
                foreach (string path in paths)
                {
                    byte[] d = z.ReadFile(path);
                    bytes += d.Length;
                    if (p != null && !SHA1.HashData(d).AsSpan().SequenceEqual(SHA1.HashData(p.ReadFile(path))))
                    {
                        Console.WriteLine($"  FAIL: {path} differs"); fails++;
                    }
                }
                Console.WriteLine($"  read every file ({bytes} bytes){(p != null ? ", compared by SHA-1" : "")} in {sw.Elapsed.TotalSeconds:0.0} s");
            }
            Console.WriteLine(fails == 0 ? "  PASS" : $"  FAIL ({fails})");
            return fails == 0 ? 0 : 1;
        }
    }
}
