using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace MphRecomp.Import.Brawl
{
    // Brawl's Europe and Korea discs have no effect/ folder: the effect archives the USA and Japan discs keep loose there sit
    // inside other archives, the same bytes (checked on all seven retail discs, 2026-12-25). This shows those discs with the
    // three archives at the USA paths, so one recipe reads every disc and COPY FILES keeps the same files from each. The
    // recipes' SHA-1s still check every byte read this way. A disc with the effect/ files is returned as it is.
    public sealed class BrawlDiscSource : IFileSource
    {
        // the USA path, the file that holds it on the other discs, and the name of the archive inside
        static readonly (string Path, string Holder, string Name)[] Packed =
        {
            ("effect/fighter/ef_szerosuit.pac", "fighter/szerosuit/FitSZerosuit.pac", "ef_szerosuit"),
            ("effect/final/ef_FinSZerosuit.pac", "fighter/szerosuit/FitSZerosuitFinal.pac", "ef_FinSZerosuit"),
            ("effect/ef_common.pac", "system/common3.pac", "ef_common"),
        };

        readonly IFileSource _disc;
        readonly Dictionary<string, Lazy<byte[]>> _packed = new(StringComparer.OrdinalIgnoreCase);

        BrawlDiscSource(IFileSource disc)
        {
            _disc = disc;
            foreach (var p in Packed)
            {
                if (disc.Contains(p.Path) || !disc.Contains(p.Holder)) continue;
                _packed[p.Path] = new Lazy<byte[]>(() => Inside(disc.ReadFile(p.Holder), p.Name)
                    ?? throw new InvalidDataException($"{p.Holder} has no {p.Name} in it"));
            }
        }

        public static IFileSource For(IFileSource disc)
        {
            var s = new BrawlDiscSource(disc);
            return s._packed.Count > 0 ? s : disc;
        }

        // the archive of that name directly inside a (maybe LZ77-packed) archive
        static byte[]? Inside(byte[] holder, string name)
        {
            foreach (BrawlArchiveEntry e in BrawlArchive.Read(Disc.WiiBanner.Unpack(holder)).Entries)
            {
                if (e.Magic.StartsWith("ARC", StringComparison.Ordinal) && e.Length >= 0x40
                    && BrawlBytes.Ascii(e.Data.Span, 0x10, 48, "archive name") == name) return e.Data.ToArray();
            }
            return null;
        }

        public string GameId => _disc.GameId;
        public string Title => _disc.Title;
        public IEnumerable<string> Paths => _disc.Paths.Concat(_packed.Keys);
        public bool Contains(string path) => _packed.ContainsKey(path) || _disc.Contains(path);
        public long Length(string path) => _packed.TryGetValue(path, out Lazy<byte[]>? b) ? b.Value.Length : _disc.Length(path);
        public byte[] ReadFile(string path) => _packed.TryGetValue(path, out Lazy<byte[]>? b) ? (byte[])b.Value.Clone() : _disc.ReadFile(path);
        public Stream OpenRead(string path) => _packed.TryGetValue(path, out Lazy<byte[]>? b) ? new MemoryStream(b.Value, false) : _disc.OpenRead(path);
        public void Dispose() { }   // the disc belongs to the caller
    }
}
