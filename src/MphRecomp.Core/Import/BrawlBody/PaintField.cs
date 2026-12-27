using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;

namespace MphRecomp.Import.BrawlBody
{
    // One channel of a texture as numbers, and the filters the HD alt forms' textures are painted with (AltTextures). The
    // textures were first made on a PC with numpy and scipy.ndimage: each filter here gives what its scipy namesake gives.
    public sealed class PaintField
    {
        public enum Edge { Mirror, Wrap, Hold }   // a texture's edge: turned back (abc|cba), tiling, or its last texel held

        public readonly int H, W;
        public readonly double[] V;
        public PaintField(int h, int w) { H = h; W = w; V = new double[h * w]; }
        public PaintField(int h, int w, Func<int, double> f) : this(h, w) { Parallel.For(0, h, y => { for (int i = y * w; i < (y + 1) * w; i++) V[i] = f(i); }); }
        public PaintField Map(Func<double, double> f) => new(H, W, i => f(V[i]));
        public PaintField Clip(double lo, double hi) => new(H, W, i => Math.Clamp(V[i], lo, hi));

        static int At(int i, int n, Edge e)
        {
            if (e == Edge.Hold) return Math.Clamp(i, 0, n - 1);
            if (e == Edge.Wrap) return ((i % n) + n) % n;
            i = ((i % (2 * n)) + 2 * n) % (2 * n);
            return i < n ? i : 2 * n - 1 - i;
        }

        // ndi.zoom(order=3, grid_mode=True): the cubic spline through the texels, read at the new texels' middles
        public PaintField Zoom(int up, Edge e) => Zoom(up, e, e);
        public PaintField Zoom(int up, Edge down, Edge across)
        {
            var wide = new PaintField(H, W * up);
            Parallel.For(0, H, y => Spline(V, y * W, 1, W, wide.V, y * W * up, 1, up, across));
            var all = new PaintField(H * up, W * up);
            Parallel.For(0, W * up, x => Spline(wide.V, x, W * up, H, all.V, x, W * up, up, down));
            return all;
        }

        static void Spline(double[] from, int f0, int fs, int n, double[] to, int t0, int ts, int up, Edge e)
        {
            const int Pad = 24;   // the filter's reach: 0.268^24
            double z = Math.Sqrt(3) - 2;
            var c = new double[n + 2 * Pad];
            for (int i = 0; i < c.Length; i++) c[i] = 6 * from[f0 + At(i - Pad, n, e) * fs];
            for (int i = 1; i < c.Length; i++) c[i] += z * c[i - 1];
            c[^1] = z / (z * z - 1) * c[^1];
            for (int i = c.Length - 2; i >= 0; i--) c[i] = z * (c[i + 1] - c[i]);
            for (int i = 0; i < n * up; i++)
            {
                double x = (i + 0.5) / up - 0.5 + Pad;
                int k = (int)Math.Floor(x);
                double t = x - k, s = 1 - t;
                to[t0 + i * ts] = (s * s * s * c[k - 1] + (3 * t * t * t - 6 * t * t + 4) * c[k] + (3 * s * s * s - 6 * s * s + 4) * c[k + 1] + t * t * t * c[k + 2]) / 6;
            }
        }

        // ndi.gaussian_filter (cut at 4 sigma)
        public PaintField Blur(double sigma, Edge e)
        {
            int r = (int)(4 * sigma + 0.5);
            var k = new double[r + 1];
            double sum = 0;
            for (int i = 0; i <= r; i++) { k[i] = Math.Exp(-0.5 * i * i / (sigma * sigma)); sum += i == 0 ? k[i] : 2 * k[i]; }
            for (int i = 0; i <= r; i++) k[i] /= sum;
            var a = new PaintField(H, W);
            Parallel.For(0, H, () => new double[W + 2 * r], (y, _, line) =>
            {
                for (int x = 0; x < line.Length; x++) line[x] = V[y * W + At(x - r, W, e)];
                for (int x = 0; x < W; x++)
                {
                    double v = k[0] * line[x + r];
                    for (int i = 1; i <= r; i++) v += k[i] * (line[x + r - i] + line[x + r + i]);
                    a.V[y * W + x] = v;
                }
                return line;
            }, _ => { });
            var b = new PaintField(H, W);
            Parallel.For(0, H, y =>
            {
                Span<double> to = b.V.AsSpan(y * W, W);
                for (int i = 0; i <= r; i++)
                {
                    ReadOnlySpan<double> p = a.V.AsSpan(At(y - i, H, e) * W, W), q = a.V.AsSpan(At(y + i, H, e) * W, W);
                    if (i == 0) for (int x = 0; x < W; x++) to[x] = k[0] * p[x];
                    else for (int x = 0; x < W; x++) to[x] += k[i] * (p[x] + q[x]);
                }
            });
            return b;
        }

        // numpy.percentile (between two values: their mix)
        public static double Percentile(IEnumerable<double> values, double p)
        {
            double[] s = values.ToArray();
            Array.Sort(s);
            double x = p / 100 * (s.Length - 1);
            int i = (int)Math.Floor(x);
            return i + 1 < s.Length ? s[i] + (s[i + 1] - s[i]) * (x - i) : s[i];
        }

        // drops the joined-up patches (side by side, not corner to corner) of "on" smaller than size
        static void DropSmall(bool[] b, int h, int w, bool on, double size)
        {
            var seen = new bool[b.Length];
            var patch = new List<int>();
            for (int s = 0; s < b.Length; s++)
            {
                if (seen[s] || b[s] != on) continue;
                patch.Clear(); patch.Add(s); seen[s] = true;
                for (int q = 0; q < patch.Count; q++)
                {
                    int i = patch[q], x = i % w;
                    void Go(int j) { if (!seen[j] && b[j] == on) { seen[j] = true; patch.Add(j); } }
                    if (x > 0) Go(i - 1);
                    if (x < w - 1) Go(i + 1);
                    if (i >= w) Go(i - w);
                    if (i < b.Length - w) Go(i + w);
                }
                if (patch.Count < size) foreach (int i in patch) b[i] = !on;
            }
        }

        // a clean field of "this >= threshold" at up times the size: specks and pinholes under speck texels dropped, its edge
        // softened by soft texels
        public PaintField Cut(double threshold, int up, double speck, double soft, Edge e)
        {
            bool[] b = Array.ConvertAll(Zoom(up, e).V, v => v >= threshold);
            double size = speck * up * (speck * up);
            DropSmall(b, H * up, W * up, true, size);
            DropSmall(b, H * up, W * up, false, size);
            return new PaintField(H * up, W * up, i => b[i] ? 1 : 0).Blur(soft * up, e);
        }

        // each texel outside "where" takes its nearest texel inside's value
        public PaintField Spread(bool[] where)
        {
            if (!where.Contains(true)) return this;
            return new PaintField(H, W, i =>
            {
                if (where[i]) return V[i];
                int y = i / W, x = i % W, best = -1, d = int.MaxValue;
                for (int j = 0; j < where.Length; j++)
                {
                    if (!where[j]) continue;
                    int dy = j / W - y, dx = j % W - x, q = dy * dy + dx * dx;
                    if (q < d || q == d && j % W < best % W) { d = q; best = j; }   // (a tie: the leftmost, then the topmost, as scipy)
                }
                return V[best];
            });
        }

        // the distance of each texel to the nearest "to" texel, tiling
        public static PaintField Distance(bool[] to, int h, int w)
        {
            // down each column, then along each row over the columns' squares (the lowest of the parabolas)
            var col = new double[h * w];
            Parallel.For(0, w, x =>
            {
                int last = -1;
                for (int pass = 0; pass < 2; pass++)
                    for (int y = 0; y < h; y++) { if (to[y * w + x]) last = 0; else if (last >= 0) last++; col[y * w + x] = last < 0 ? 1e9 : last; }
                last = -1;
                for (int pass = 0; pass < 2; pass++)
                    for (int y = h - 1; y >= 0; y--) { if (to[y * w + x]) last = 0; else if (last >= 0) last++; if (last >= 0) col[y * w + x] = Math.Min(col[y * w + x], last); }
            });
            var r = new PaintField(h, w);
            Parallel.For(0, h, y =>
            {
                int n = 3 * w, k = -1;
                var v = new int[n]; var z = new double[n + 1];
                double F(int q) { double c = col[y * w + q % w]; return c * c; }
                for (int q = 0; q < n; q++)
                {
                    double s = double.NegativeInfinity;
                    while (k >= 0 && (s = (F(q) + (double)q * q - F(v[k]) - (double)v[k] * v[k]) / (2.0 * (q - v[k]))) <= z[k]) k--;
                    k++; v[k] = q; z[k] = k == 0 ? double.NegativeInfinity : s; z[k + 1] = double.PositiveInfinity;
                }
                k = 0;
                for (int q = w; q < 2 * w; q++)
                {
                    while (z[k + 1] < q) k++;
                    r.V[y * w + q - w] = Math.Sqrt((double)(q - v[k]) * (q - v[k]) + F(v[k]));
                }
            });
            return r;
        }

        // numpy.interp
        public static double Ramp(double x, ReadOnlySpan<double> xs, ReadOnlySpan<double> ys)
        {
            if (x <= xs[0]) return ys[0];
            for (int i = 1; i < xs.Length; i++) if (x < xs[i]) return ys[i - 1] + (ys[i] - ys[i - 1]) * (x - xs[i - 1]) / (xs[i] - xs[i - 1]);
            return ys[^1];
        }
    }

    // numpy's default_rng as the Dialanche's rock noise was drawn with it: PCG64 (XSL RR 128/64) and the ziggurat normals, so the
    // same seed gives the same rock. Only the seeds in use, by the state numpy starts each from.
    public sealed class PaintRandom
    {
        UInt128 _state;
        readonly UInt128 _inc;
        uint? _half;

        public PaintRandom(int seed)
        {
            (_state, _inc) = seed switch
            {
                7 => (new UInt128(0x9d0aecc4e7b18891, 0x9ae2415a6b292038), new UInt128(0xc4751896ce8acebf, 0x66887f5ac070d959)),
                11 => (new UInt128(0x6b00d0fb170ad4f8, 0xa9bbfcf88690096e), new UInt128(0x05f8ac07ffe071c3, 0xb00016928186734b)),
                12 => (new UInt128(0xd8883e496d47dfac, 0x6cc161e471a4e179), new UInt128(0x6a860436549d7887, 0x43aa67dd1e6eb5ab)),
                _ => throw new ArgumentOutOfRangeException(nameof(seed)),
            };
        }

        static readonly UInt128 Mult = new(2549297995355413924UL, 4865540595714422341UL);

        ulong Next()
        {
            _state = _state * Mult + _inc;
            ulong hi = (ulong)(_state >> 64), lo = (ulong)_state;
            return System.Numerics.BitOperations.RotateRight(hi ^ lo, (int)(hi >> 58));
        }

        uint Next32()
        {
            if (_half is uint h) { _half = null; return h; }
            ulong n = Next();
            _half = (uint)(n >> 32);
            return (uint)n;
        }

        double Unit() => (Next() >> 11) * (1.0 / 9007199254740992.0);
        public double Uniform(double lo, double hi) => lo + (hi - lo) * Unit();
        public double[] Uniform(double lo, double hi, int n) { var r = new double[n]; for (int i = 0; i < n; i++) r[i] = Uniform(lo, hi); return r; }

        // choice(values): Lemire's bounded draw on 32 bits
        public double Choice(double[] values)
        {
            uint n = (uint)values.Length;
            ulong m = (ulong)Next32() * n;
            if ((uint)m < n) { uint t = (uint)(-(int)n) % n; while ((uint)m < t) m = (ulong)Next32() * n; }
            return values[m >> 32];
        }

        const double R = 3.6541528853610087963519472518, InvR = 0.27366123732975827203338247596;
        static readonly ulong[] Ki = new ulong[256];
        static readonly double[] Wi = new double[256], Fi = new double[256];

        static PaintRandom()
        {
            // Marsaglia and Tsang's tables, 256 steps of equal area, 52-bit draws
            const double M = 4503599627370496.0;
            double f = Math.Exp(-0.5 * R * R), tail = 0;
            // the tail's area by its continued fraction
            for (int i = 200; i > 0; i--) tail = i / (R + tail);
            double area = R * f + f / (R + tail), dn = R, tn = R, q = area / f;
            Ki[0] = (ulong)(dn / q * M); Ki[1] = 0;
            Wi[0] = q / M; Wi[255] = dn / M; Fi[0] = 1; Fi[255] = f;
            for (int i = 254; i >= 1; i--)
            {
                dn = Math.Sqrt(-2 * Math.Log(area / dn + Math.Exp(-0.5 * dn * dn)));
                Ki[i + 1] = (ulong)(dn / tn * M);
                tn = dn;
                Fi[i] = Math.Exp(-0.5 * dn * dn); Wi[i] = dn / M;
            }
        }

        public double Normal()
        {
            for (; ; )
            {
                ulong r = Next();
                int idx = (int)(r & 0xff);
                r >>= 8;
                bool minus = (r & 1) != 0;
                ulong rabs = (r >> 1) & 0x000fffffffffffff;
                double x = rabs * Wi[idx];
                if (minus) x = -x;
                if (rabs < Ki[idx]) return x;
                if (idx == 0)
                {
                    for (; ; )
                    {
                        double xx = -InvR * Math.Log(1 - Unit()), yy = -Math.Log(1 - Unit());
                        if (yy + yy > xx * xx) return ((rabs >> 8) & 1) != 0 ? -(R + xx) : R + xx;
                    }
                }
                if ((Fi[idx - 1] - Fi[idx]) * Unit() + Fi[idx] < Math.Exp(-0.5 * x * x)) return x;
            }
        }

        public PaintField Normals(int h, int w) { var f = new PaintField(h, w); for (int i = 0; i < f.V.Length; i++) f.V[i] = Normal(); return f; }
    }
}
