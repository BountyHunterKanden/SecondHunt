using System;
using System.IO;

namespace MphRecomp.Import.Disc
{
    public enum DiscImageFormat { Unknown, GameCubeIso, WiiIso, Wbfs, Wia, Rvz }

    // Opens whatever ROM the user picked, as the game's file tree (IFileSource): GameCube .iso/.gcm (GcDisc),
    // Wii .iso, .wbfs, and .wia/.rvz of either platform. A Wii disc gives its DATA partition's file system. Plain Wii
    // images need the user's own common key file; WIA/RVZ images never do (Dolphin stores partition data decrypted).
    // The stream is read in place (SAF content:// streams included) and must be seekable. Any of these inside a .zip is
    // read in place too (ZipDisc: owner 2026-12-11), so every importer and tool takes zipped discs.
    public static class DiscImage
    {
        public static readonly string[] Extensions = { ".iso", ".gcm", ".wbfs", ".wia", ".rvz" };
        // what a file picker should offer: the images, and a .zip holding one
        public static readonly string[] ArchiveExtensions = { ".zip" };

        // the first n bytes of the image (inside a .zip: of the disc in it); null when the stream is too short
        static byte[]? Head(Stream s, int n)
        {
            if (!s.CanSeek || s.Length < 0x80) return null;
            if (ZipDisc.IsZip(s))
            {
                try
                {
                    byte[] z = ZipDisc.Peek(s, n);
                    return z.Length < n ? null : z;
                }
                catch (InvalidDataException) { return null; }
            }
            if (s.Length < n) return null;
            long pos = s.Position;
            try
            {
                var h = new byte[n];
                s.Seek(0, SeekOrigin.Begin);
                s.ReadExactly(h);
                return h;
            }
            finally { s.Position = pos; }
        }

        public static DiscImageFormat Detect(Stream s)
        {
            byte[]? h = Head(s, 0x20);
            if (h == null) return DiscImageFormat.Unknown;
            {
                uint magic = Be.U32(h, 0);
                if (magic == WiaReader.RvzMagic) return DiscImageFormat.Rvz;
                if (magic == WiaReader.WiaMagic) return DiscImageFormat.Wia;
                if (magic == WbfsReader.Magic) return DiscImageFormat.Wbfs;
                if (Be.U32(h, 0x1C) == GcDisc.Magic) return DiscImageFormat.GameCubeIso;
                if (Be.U32(h, 0x18) == WiiDisc.Magic) return DiscImageFormat.WiiIso;
                return DiscImageFormat.Unknown;
            }
        }

        // an opened disc's revision (its header's version byte); 0 for a source that isn't a disc
        public static int RevisionOf(IFileSource s) => s switch { GcDisc g => g.Revision, FstFileSystem f => f.Revision, _ => 0 };

        // the platform without opening the whole image (for "this is a GameCube disc, not ..." messages)
        public static DiscPlatform? PlatformOf(Stream s)
        {
            switch (Detect(s))
            {
                case DiscImageFormat.GameCubeIso: return DiscPlatform.GameCube;
                case DiscImageFormat.WiiIso:
                case DiscImageFormat.Wbfs: return DiscPlatform.Wii;
                case DiscImageFormat.Rvz:
                case DiscImageFormat.Wia:
                {
                    byte[]? h = Head(s, 0x4C);   // wia_disc_t.disc_type at 0x48
                    if (h == null) return null;
                    uint t = Be.U32(h, 0x48);
                    return t == 1 ? DiscPlatform.GameCube : t == 2 ? DiscPlatform.Wii : null;
                }
                default: return null;
            }
        }

        // keys: the user's own Wii common key file, only for plain .iso / .wbfs Wii images (else WiiKeyRequiredException)
        public static IFileSource Open(Stream s, WiiCommonKeys? keys = null, bool leaveOpen = true)
        {
            if (ZipDisc.IsZip(s))
            {
                // the disc inside, read in place; disposing the image disposes it (and the zip's stream unless leaveOpen)
                Stream inner = ZipDisc.OpenInner(s, leaveOpen, out _);
                try
                {
                    return Open(inner, keys, leaveOpen: false);
                }
                catch
                {
                    inner.Dispose();
                    throw;
                }
            }
            switch (Detect(s))
            {
                case DiscImageFormat.GameCubeIso:
                    return new GcDisc(s, leaveOpen);
                case DiscImageFormat.Rvz:
                case DiscImageFormat.Wia:
                {
                    var wia = new WiaReader(s, leaveOpen);
                    try
                    {
                        if (wia.Platform == DiscPlatform.GameCube) return new FstFileSystem(wia, DiscPlatform.GameCube, wia);
                        return new WiiDisc(wia, ownsReader: true).OpenFileSystem(disposeDisc: true);
                    }
                    catch
                    {
                        wia.Dispose();
                        throw;
                    }
                }
                case DiscImageFormat.Wbfs:
                {
                    var wbfs = new WbfsReader(s, leaveOpen);
                    try
                    {
                        return new WiiDisc(wbfs, keys, wbfs).OpenFileSystem(disposeDisc: true);
                    }
                    catch
                    {
                        wbfs.Dispose();
                        throw;
                    }
                }
                case DiscImageFormat.WiiIso:
                {
                    var disc = new WiiDisc(s, keys, leaveOpen);
                    try
                    {
                        return disc.OpenFileSystem(disposeDisc: true);
                    }
                    catch
                    {
                        disc.Dispose();
                        throw;
                    }
                }
                default:
                    throw new InvalidDataException("not a GameCube or Wii ROM (.iso, .gcm, .wbfs, .wia, .rvz)");
            }
        }

        public static IFileSource Open(string path, WiiCommonKeys? keys = null)
        {
            var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.RandomAccess);
            try
            {
                return Open(f, keys, leaveOpen: false);
            }
            catch
            {
                f.Dispose();
                throw;
            }
        }
    }
}
