using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace MphRecomp.Import.Disc
{
    // A disc image inside a .zip, read in place: no temp copy (owner 2026-12-11: "Read in place", ".zip only", no .7z).
    // The zip's one disc entry (.iso/.gcm/.wbfs/.wia/.rvz; the largest if there are several) becomes a seekable stream
    // that DiscImage opens like the file itself. Stored entries are a window over the zip; Deflate (method 8) and
    // Deflate64 (method 9, what Windows writes for files over 2 GB) entries are inflated by our own decoder (Inflater
    // below), which keeps a resume point (input bit position + the last window of output) every few MB, so a seek
    // backwards only re-inflates from the nearest point before it. ZIP64 archives (entries over 4 GB: Trilogy) are read.
    public static class ZipDisc
    {
        const uint LocalSig = 0x04034b50, CentralSig = 0x02014b50, EndSig = 0x06054b50, End64Sig = 0x06064b50, End64LocSig = 0x07064b50;

        sealed record Entry(string Name, int Method, int Flags, long CompressedSize, long Size, long HeaderOffset);

        // a zip archive (local file header magic at the start)
        public static bool IsZip(Stream s)
        {
            if (!s.CanSeek || s.Length < 30) return false;
            long pos = s.Position;
            try
            {
                var b = new byte[4];
                s.Seek(0, SeekOrigin.Begin);
                s.ReadExactly(b);
                return BitConverter.ToUInt32(b, 0) == LocalSig;
            }
            finally { s.Position = pos; }
        }

        // the first bytes of the disc inside (for DiscImage.Detect / PlatformOf): inflates only what it returns
        public static byte[] Peek(Stream s, int count)
        {
            long pos = s.Position;
            try
            {
                using Stream inner = OpenInner(s, leaveOpen: true, out _);
                var b = new byte[(int)Math.Min(count, inner.Length)];
                inner.ReadExactly(b);
                return b;
            }
            finally { s.Position = pos; }
        }

        // the disc entry as a seekable stream; leaveOpen: whether disposing it leaves the zip's stream open
        public static Stream OpenInner(Stream s, bool leaveOpen, out string name)
        {
            Entry e = FindDisc(s);
            name = e.Name;
            if ((e.Flags & 1) != 0) throw new InvalidDataException($"{e.Name}: the .zip is password-protected; unzip it first");
            var lh = new byte[30];
            s.Seek(e.HeaderOffset, SeekOrigin.Begin);
            s.ReadExactly(lh);
            if (BitConverter.ToUInt32(lh, 0) != LocalSig) throw new InvalidDataException("not a readable .zip (bad local header)");
            long data = e.HeaderOffset + 30 + BitConverter.ToUInt16(lh, 26) + BitConverter.ToUInt16(lh, 28);
            if (data + e.CompressedSize > s.Length) throw new InvalidDataException($"{e.Name}: the .zip is cut short (incomplete download?)");
            return e.Method switch
            {
                0 => new ZipEntryStream(s, leaveOpen, data, e.Size, e.Size, deflate64: null),
                8 => new ZipEntryStream(s, leaveOpen, data, e.CompressedSize, e.Size, deflate64: false),
                9 => new ZipEntryStream(s, leaveOpen, data, e.CompressedSize, e.Size, deflate64: true),
                _ => throw new InvalidDataException($"{e.Name}: the .zip uses compression method {e.Method}; only stored, Deflate and Deflate64 zips can be read (re-zip it, or unzip it)"),
            };
        }

        static Entry FindDisc(Stream s)
        {
            List<Entry> entries = Central(s);
            var discs = entries.Where(e => DiscImage.Extensions.Contains(Path.GetExtension(e.Name).ToLowerInvariant()) && !e.Name.EndsWith("/")).ToList();
            if (discs.Count == 0)
            {
                throw new InvalidDataException("this .zip holds no disc image (.iso, .gcm, .wbfs, .wia or .rvz)");
            }
            return discs.OrderByDescending(e => e.Size).First();
        }

        // the central directory (ZIP64 aware)
        static List<Entry> Central(Stream s)
        {
            long len = s.Length;
            int tail = (int)Math.Min(len, 0xFFFF + 22 + 20);
            var t = new byte[tail];
            s.Seek(len - tail, SeekOrigin.Begin);
            s.ReadExactly(t);
            int end = -1;
            for (int i = tail - 22; i >= 0; i--) if (BitConverter.ToUInt32(t, i) == EndSig) { end = i; break; }
            if (end < 0) throw new InvalidDataException("not a readable .zip (no end of central directory; incomplete download?)");
            long count = BitConverter.ToUInt16(t, end + 10);
            long cdSize = BitConverter.ToUInt32(t, end + 12);
            long cdOff = BitConverter.ToUInt32(t, end + 16);
            if ((count == 0xFFFF || cdSize == 0xFFFFFFFF || cdOff == 0xFFFFFFFF) && end >= 20 && BitConverter.ToUInt32(t, end - 20) == End64LocSig)
            {
                long e64 = (long)BitConverter.ToUInt64(t, end - 20 + 8);
                var z = new byte[56];
                s.Seek(e64, SeekOrigin.Begin);
                s.ReadExactly(z);
                if (BitConverter.ToUInt32(z, 0) != End64Sig) throw new InvalidDataException("not a readable .zip (bad ZIP64 end record)");
                count = (long)BitConverter.ToUInt64(z, 32);
                cdSize = (long)BitConverter.ToUInt64(z, 40);
                cdOff = (long)BitConverter.ToUInt64(z, 48);
            }
            if (cdOff + cdSize > len || cdSize > 64 << 20) throw new InvalidDataException("not a readable .zip (bad central directory)");
            var cd = new byte[cdSize];
            s.Seek(cdOff, SeekOrigin.Begin);
            s.ReadExactly(cd);
            var list = new List<Entry>();
            int p = 0;
            for (long n = 0; n < count && p + 46 <= cd.Length; n++)
            {
                if (BitConverter.ToUInt32(cd, p) != CentralSig) throw new InvalidDataException("not a readable .zip (bad central directory entry)");
                int flags = BitConverter.ToUInt16(cd, p + 8), method = BitConverter.ToUInt16(cd, p + 10);
                long csize = BitConverter.ToUInt32(cd, p + 20), size = BitConverter.ToUInt32(cd, p + 24);
                int nameLen = BitConverter.ToUInt16(cd, p + 28), extraLen = BitConverter.ToUInt16(cd, p + 30), commentLen = BitConverter.ToUInt16(cd, p + 32);
                long off = BitConverter.ToUInt32(cd, p + 42);
                string name = ((flags & 0x800) != 0 ? Encoding.UTF8 : Encoding.Latin1).GetString(cd, p + 46, nameLen);
                // ZIP64 extra field: the 0xFFFFFFFF fields, in order size, compressed size, offset
                int x = p + 46 + nameLen, xEnd = x + extraLen;
                while (x + 4 <= xEnd)
                {
                    int id = BitConverter.ToUInt16(cd, x), sz = BitConverter.ToUInt16(cd, x + 2);
                    if (id == 1)
                    {
                        int q = x + 4;
                        if (size == 0xFFFFFFFF && q + 8 <= x + 4 + sz) { size = (long)BitConverter.ToUInt64(cd, q); q += 8; }
                        if (csize == 0xFFFFFFFF && q + 8 <= x + 4 + sz) { csize = (long)BitConverter.ToUInt64(cd, q); q += 8; }
                        if (off == 0xFFFFFFFF && q + 8 <= x + 4 + sz) { off = (long)BitConverter.ToUInt64(cd, q); }
                    }
                    x += 4 + sz;
                }
                list.Add(new Entry(name, method, flags, csize, size, off));
                p += 46 + nameLen + extraLen + commentLen;
            }
            return list;
        }
    }

    // one zip entry as a read-only seekable stream: a window over the zip (stored) or our inflater with resume points
    sealed class ZipEntryStream : Stream
    {
        readonly Stream _zip;
        readonly bool _leaveOpen;
        readonly long _data, _csize, _length;
        readonly bool? _deflate64;   // null: stored
        long _pos;
        Inflater? _inf;
        // resume points, in output order; one every _spacing bytes of output, taken at a Deflate block start
        readonly List<Inflater.Point> _points = new();
        readonly long _spacing;

        public ZipEntryStream(Stream zip, bool leaveOpen, long data, long csize, long length, bool? deflate64)
        {
            _zip = zip; _leaveOpen = leaveOpen; _data = data; _csize = csize; _length = length; _deflate64 = deflate64;
            // at most ~1024 points (32 MB of windows for Deflate, 64 MB for Deflate64), at least one per 2 MB
            _spacing = Math.Max(2L << 20, length / 1024);
        }

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => _length;
        public override long Position { get => _pos; set => _pos = value; }

        public override long Seek(long offset, SeekOrigin origin)
        {
            _pos = origin switch { SeekOrigin.Begin => offset, SeekOrigin.Current => _pos + offset, _ => _length + offset };
            return _pos;
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override int Read(Span<byte> dst)
        {
            if (_pos >= _length || dst.Length == 0) return 0;
            if (dst.Length > _length - _pos) dst = dst[..(int)(_length - _pos)];
            int n;
            if (_deflate64 == null)
            {
                _zip.Position = _data + _pos;
                n = _zip.Read(dst);
            }
            else
            {
                Inflater inf = At(_pos);
                n = inf.Read(dst);
                if (n == 0) throw new InvalidDataException("the .zip's disc image ends early (damaged .zip?)");
            }
            _pos += n;
            return n;
        }

        // an inflater whose output is at pos: the current one if pos is a little ahead of it, else from the nearest point
        Inflater At(long pos)
        {
            if (_inf == null || _inf.Out > pos || pos - _inf.Out > _spacing)
            {
                Inflater.Point? best = null;
                for (int i = _points.Count - 1; i >= 0; i--) if (_points[i].Out <= pos) { best = _points[i]; break; }
                if (_inf == null || _inf.Out > pos || (best != null && best.Out > _inf.Out))
                {
                    _inf ??= new Inflater(_zip, _data, _csize, _deflate64 == true, OnBlock);
                    if (best != null) _inf.Restore(best); else _inf.Reset();
                }
            }
            _inf.Skip(pos - _inf.Out);
            return _inf;
        }

        void OnBlock(Inflater inf)
        {
            long last = _points.Count > 0 ? _points[^1].Out : 0;
            if (inf.Out >= last + _spacing) _points.Add(inf.Save());
        }

        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing && !_leaveOpen) _zip.Dispose();
            base.Dispose(disposing);
        }
    }

    // RFC 1951 Deflate (and PKWARE Deflate64) decoder over a byte range of a stream, able to save its state at a block
    // start (input bit position + the last window of output) and resume from it
    sealed class Inflater
    {
        public sealed record Point(long Bit, long Out, byte[] Window);

        readonly Stream _s;
        readonly long _start, _clen;
        readonly bool _d64;
        readonly int _mask;
        readonly byte[] _win;
        readonly Action<Inflater> _onBlock;
        long _out;
        // input: _ibuf holds compressed bytes [_iabs, _iabs + _ilen) of the range
        readonly byte[] _ibuf = new byte[1 << 16];
        int _ipos, _ilen;
        long _iabs;
        ulong _bits;
        int _nbits;
        // 0 block header next, 1 stored, 2 Huffman, 3 done
        int _state;
        bool _final;
        int _stored, _copyLen, _copyDist;
        int[] _lit = new int[1 << 15], _dist = new int[1 << 15];
        int _litBits, _distBits;

        static readonly int[] LenBase = { 3, 4, 5, 6, 7, 8, 9, 10, 11, 13, 15, 17, 19, 23, 27, 31, 35, 43, 51, 59, 67, 83, 99, 115, 131, 163, 195, 227, 258 };
        static readonly int[] LenExtra = { 0, 0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 2, 2, 2, 2, 3, 3, 3, 3, 4, 4, 4, 4, 5, 5, 5, 5, 0 };
        static readonly int[] DistBase = { 1, 2, 3, 4, 5, 7, 9, 13, 17, 25, 33, 49, 65, 97, 129, 193, 257, 385, 513, 769, 1025, 1537, 2049, 3073, 4097, 6145, 8193, 12289, 16385, 24577, 32769, 49153 };
        static readonly int[] DistExtra = { 0, 0, 0, 0, 1, 1, 2, 2, 3, 3, 4, 4, 5, 5, 6, 6, 7, 7, 8, 8, 9, 9, 10, 10, 11, 11, 12, 12, 13, 13, 14, 14 };
        static readonly int[] ClOrder = { 16, 17, 18, 0, 8, 7, 9, 6, 10, 5, 11, 4, 12, 3, 13, 2, 14, 1, 15 };

        public Inflater(Stream s, long start, long clen, bool deflate64, Action<Inflater> onBlock)
        {
            _s = s; _start = start; _clen = clen; _d64 = deflate64; _onBlock = onBlock;
            _win = new byte[deflate64 ? 1 << 16 : 1 << 15];
            _mask = _win.Length - 1;
        }

        public long Out => _out;

        public void Reset()
        {
            _out = 0; _state = 0; _final = false; _copyLen = 0; _stored = 0;
            SeekInput(0);
        }

        public Point Save()
        {
            int n = (int)Math.Min(_out, _win.Length);
            var w = new byte[n];
            for (int i = 0; i < n; i++) w[i] = _win[(int)((_out - n + i) & _mask)];
            return new Point((_iabs + _ipos) * 8 - _nbits, _out, w);
        }

        public void Restore(Point p)
        {
            _out = p.Out; _state = 0; _final = false; _copyLen = 0; _stored = 0;
            for (int i = 0; i < p.Window.Length; i++) _win[(int)((p.Out - p.Window.Length + i) & _mask)] = p.Window[i];
            SeekInput(p.Bit >> 3);
            int skip = (int)(p.Bit & 7);
            if (skip > 0) { Need(skip); Drop(skip); }
        }

        void SeekInput(long byteOff)
        {
            _iabs = byteOff; _ipos = 0; _ilen = 0; _bits = 0; _nbits = 0;
        }

        public void Skip(long n)
        {
            if (n <= 0) return;
            Span<byte> tmp = stackalloc byte[8192];
            while (n > 0)
            {
                int k = Read(tmp[..(int)Math.Min(tmp.Length, n)]);
                if (k == 0) throw new InvalidDataException("the .zip's disc image ends early (damaged .zip?)");
                n -= k;
            }
        }

        // input bits, least significant first
        void Need(int n)
        {
            while (_nbits < n)
            {
                if (_ipos >= _ilen)
                {
                    _iabs += _ilen; _ipos = 0;
                    long left = _clen - _iabs;
                    if (left <= 0)
                    {
                        // past the end: zero padding, only legal for the lookahead of the last code
                        _bits |= 0UL << _nbits; _nbits += 8;
                        if (_nbits > 64 + 32) throw new InvalidDataException("the .zip's compressed data is cut short");
                        continue;
                    }
                    _s.Position = _start + _iabs;
                    _ilen = _s.Read(_ibuf, 0, (int)Math.Min(_ibuf.Length, left));
                    if (_ilen <= 0) throw new InvalidDataException("the .zip is cut short");
                }
                while (_nbits <= 56 && _ipos < _ilen) { _bits |= (ulong)_ibuf[_ipos++] << _nbits; _nbits += 8; }
            }
        }

        void Drop(int n) { _bits >>= n; _nbits -= n; }

        int Bits(int n)
        {
            if (n == 0) return 0;
            Need(n);
            int v = (int)(_bits & ((1UL << n) - 1));
            Drop(n);
            return v;
        }

        int Decode(int[] table, int maxBits)
        {
            Need(maxBits);
            int e = table[(int)(_bits & ((1UL << maxBits) - 1))];
            int len = e & 15;
            if (len == 0) throw new InvalidDataException("the .zip's compressed data is damaged (bad code)");
            Drop(len);
            return e >> 4;
        }

        // canonical Huffman code lengths -> lookup table indexed by the next maxBits input bits; returns maxBits
        static int Build(ReadOnlySpan<byte> lengths, ref int[] table)
        {
            int max = 0;
            Span<int> count = stackalloc int[16];
            foreach (byte l in lengths) { count[l]++; if (l > max) max = l; }
            if (max == 0) max = 1;
            count[0] = 0;
            Span<int> next = stackalloc int[16];
            int code = 0;
            for (int b = 1; b <= 15; b++) { code = (code + count[b - 1]) << 1; next[b] = code; }
            int size = 1 << max;
            if (table.Length < size) table = new int[size];
            Array.Clear(table, 0, size);
            for (int sym = 0; sym < lengths.Length; sym++)
            {
                int l = lengths[sym];
                if (l == 0) continue;
                int c = next[l]++;
                int r = 0;
                for (int i = 0; i < l; i++) { r = (r << 1) | (c & 1); c >>= 1; }
                for (int i = r; i < size; i += 1 << l) table[i] = (sym << 4) | l;
            }
            return max;
        }

        void Fixed()
        {
            Span<byte> l = stackalloc byte[288];
            for (int i = 0; i < 144; i++) l[i] = 8;
            for (int i = 144; i < 256; i++) l[i] = 9;
            for (int i = 256; i < 280; i++) l[i] = 7;
            for (int i = 280; i < 288; i++) l[i] = 8;
            _litBits = Build(l, ref _lit);
            Span<byte> d = stackalloc byte[32];
            d.Fill(5);
            _distBits = Build(d, ref _dist);
        }

        void Dynamic()
        {
            int hlit = Bits(5) + 257, hdist = Bits(5) + 1, hclen = Bits(4) + 4;
            Span<byte> cl = stackalloc byte[19];
            for (int i = 0; i < hclen; i++) cl[ClOrder[i]] = (byte)Bits(3);
            int[] clt = new int[1 << 7];
            int clBits = Build(cl, ref clt);
            Span<byte> lens = stackalloc byte[hlit + hdist];
            for (int i = 0; i < hlit + hdist;)
            {
                int sym = Decode(clt, clBits);
                if (sym < 16) { lens[i++] = (byte)sym; continue; }
                int rep; byte val = 0;
                if (sym == 16)
                {
                    if (i == 0) throw new InvalidDataException("the .zip's compressed data is damaged (bad lengths)");
                    val = lens[i - 1]; rep = 3 + Bits(2);
                }
                else if (sym == 17) rep = 3 + Bits(3);
                else rep = 11 + Bits(7);
                if (i + rep > lens.Length) throw new InvalidDataException("the .zip's compressed data is damaged (bad lengths)");
                for (int k = 0; k < rep; k++) lens[i++] = val;
            }
            _litBits = Build(lens[..hlit], ref _lit);
            _distBits = Build(lens[hlit..], ref _dist);
        }

        public int Read(Span<byte> dst)
        {
            int o = 0;
            while (o < dst.Length)
            {
                if (_copyLen > 0)
                {
                    int k = Math.Min(_copyLen, dst.Length - o);
                    for (int i = 0; i < k; i++)
                    {
                        byte b = _win[(int)((_out - _copyDist) & _mask)];
                        _win[(int)(_out & _mask)] = b;
                        _out++;
                        dst[o++] = b;
                    }
                    _copyLen -= k;
                    continue;
                }
                switch (_state)
                {
                    case 3:
                        return o;
                    case 0:
                        if (_final) { _state = 3; return o; }
                        _onBlock(this);
                        _final = Bits(1) == 1;
                        int type = Bits(2);
                        if (type == 0)
                        {
                            Drop(_nbits & 7);
                            int len = Bits(16), nlen = Bits(16);
                            if ((len ^ 0xFFFF) != nlen) throw new InvalidDataException("the .zip's compressed data is damaged (stored block)");
                            _stored = len; _state = 1;
                        }
                        else if (type == 1) { Fixed(); _state = 2; }
                        else if (type == 2) { Dynamic(); _state = 2; }
                        else throw new InvalidDataException("the .zip's compressed data is damaged (block type 3)");
                        break;
                    case 1:
                        if (_stored == 0) { _state = 0; break; }
                        {
                            int k = Math.Min(_stored, dst.Length - o);
                            for (int i = 0; i < k; i++)
                            {
                                byte b = (byte)Bits(8);
                                _win[(int)(_out & _mask)] = b;
                                _out++;
                                dst[o++] = b;
                            }
                            _stored -= k;
                        }
                        break;
                    case 2:
                        while (o < dst.Length && _copyLen == 0)
                        {
                            int sym = Decode(_lit, _litBits);
                            if (sym < 256)
                            {
                                byte b = (byte)sym;
                                _win[(int)(_out & _mask)] = b;
                                _out++;
                                dst[o++] = b;
                            }
                            else if (sym == 256) { _state = 0; break; }
                            else
                            {
                                int li = sym - 257;
                                if (li >= 29) throw new InvalidDataException("the .zip's compressed data is damaged (bad length)");
                                int len = _d64 && li == 28 ? 3 + Bits(16) : LenBase[li] + Bits(LenExtra[li]);
                                int di = Decode(_dist, _distBits);
                                if (di >= (_d64 ? 32 : 30)) throw new InvalidDataException("the .zip's compressed data is damaged (bad distance)");
                                int dist = DistBase[di] + Bits(DistExtra[di]);
                                if (dist > _out || dist > _win.Length) throw new InvalidDataException("the .zip's compressed data is damaged (distance too far)");
                                _copyLen = len; _copyDist = dist;
                            }
                        }
                        break;
                }
            }
            return o;
        }
    }
}
