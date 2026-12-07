using System;
using System.Collections.Generic;
using System.Buffers.Binary;
using System.Linq;
using NCSFCommon.NC;

namespace MphRecomp.MusicMaker
{
    // Slices (docs/MUSIC_MAKER.md "Slices"): one note cut out of a ROM sample and played as an instrument of its own. Some
    // of the game's samples are whole recorded phrases (BANK_RESULTS 04: three trumpet phrases, 3.4-3.9 s each), and the
    // DS plays a sample by speeding it up or slowing it down, so a phrase can't be played as a melody. A slice takes one
    // note of the phrase, loops its held part (so it lasts as long as the key is held, at any pitch, like a synth patch)
    // and tunes it to a key.
    //
    // This finds the notes in a sample (pitch per 10 ms, split where the pitch jumps or a new note starts), says whether
    // each one is a clean single pitch (nothing from the note before still ringing under it) and finds a loop in its held
    // part. Build makes the slice's sample: plain 16-bit PCM, cut, crossfaded into the loop and tuned through the sample's
    // own timer, so the DS plays it like any other sample. Everything here reads the shared library and writes nothing.
    public static class MakerSlice
    {
        // one sample of a program: the keys that play it, its own root key, rate, length and loop
        public sealed record Region(int LowKey, int HighKey, int RootKey, int Rate, int Frames, bool Loops, int LoopStart);

        // what a stretch of a sample holds: its pitch (key + cents), how steady and how clean it is, and a loop for it
        public sealed record Measure(int Start, int End, int Key, double Cents, double Hz, double Purity, double StrayDb,
            double FundDb, bool Clean, string Why, int LoopStart, int LoopEnd, double LoopScore);

        // a stray pitch this loud next to the note (dB under its loudest harmonic) means another note is in the cut
        public const double CleanStrayDb = -14;
        public const double CleanPurity = 0.85;
        // the note's own pitch (its 1st harmonic) this far under its loudest harmonic: two notes sounding together, read
        // as the lower pitch they share (D5 over G4 reads as G3: both are harmonics of it)
        public const double MissingFundDb = -20;

        public static List<Region> Regions(MakerLibrary lib, string bank, int program)
        {
            var list = new List<Region>();
            var sbnk = lib.GetBank(bank);
            if (sbnk is null || program < 0 || program >= sbnk.Entries.Length) return list;
            foreach (var part in sbnk.Entries[program].Instruments)
            {
                if (part.Record != 1 || Wave(lib, bank, part) is not { } wav) continue;
                list.Add(new Region(part.LowNote, part.HighNote, part.NoteNumber, wav.SampleRate, wav.Data.Length, wav.Loop != 0,
                    wav.Loop != 0 ? (int)wav.LoopOffset : -1));
            }
            return list;
        }

        // the sample a key of a program plays (and its key region), or null
        public static (SWAV Wave, SBNKInstrument Part)? Source(MakerLibrary lib, string bank, int program, int key)
        {
            var sbnk = lib.GetBank(bank);
            if (sbnk is null || program < 0 || program >= sbnk.Entries.Length) return null;
            foreach (var part in sbnk.Entries[program].Instruments)
            {
                if (key < part.LowNote || key > part.HighNote) continue;
                if (part.Record != 1 || Wave(lib, bank, part) is not { } wav) return null;
                return (wav, part);
            }
            return null;
        }

        static SWAV? Wave(MakerLibrary lib, string bank, SBNKInstrument part) =>
            lib.GetArchive(bank, part.SWAR) is { } swar && swar.SWAVs.TryGetValue(part.SWAV, out var wav) && wav is not null
            && wav.SampleRate > 0 && wav.Data.Length > 16 ? wav : null;

        // ------------------------------------------------------------------------------------------------- the slice sample

        // the slice's own sample: 16-bit PCM (the DS's plain sample type), Start..End of the source; with a loop, the
        // held part LoopStart..End repeats, with the audio just before End crossfaded into what comes just before
        // LoopStart so the jump back is seamless. Tuned by the sample's timer (the number the DS divides its clock by).
        // The DS counts loop points in 32-bit words, two 16-bit frames: the loop start moves to an even frame from Start.
        public static SWAV? Build(SWAV source, SliceSpec spec)
        {
            ReadOnlySpan<float> d = source.Data;
            int n = d.Length;
            if (n < 4) return null;
            int rate = source.SampleRate;
            int start = Math.Clamp(spec.Start, 0, n - 2);
            int end = Math.Clamp(spec.End, start + 2, n);
            end = Math.Min(end, start + Math.Min(n - start, rate * 12)); // 12 s at most
            bool loop = spec.LoopStart >= 0;
            int loopStart = 0, loopLen = 0;
            if (loop)
            {
                int off = (Math.Clamp(spec.LoopStart, start, end - 2) - start) & ~1;
                off = Math.Min(off, ushort.MaxValue * 2);
                loopStart = start + off;
                loopLen = (end - loopStart) & ~1;
                if (loopLen < 16) loop = false;
                else end = loopStart + loopLen;
            }
            int total = (end - start + 1) & ~1; // whole words
            var buf = new float[total];
            d[start..end].CopyTo(buf);

            // a 2 ms fade-in when the cut starts inside the sample (no click from a cut through a wave)
            if (start > 0)
            {
                int fin = Math.Min(total, Math.Max(1, rate / 500));
                for (int i = 0; i < fin; i++) buf[i] *= (float)i / fin;
            }
            if (loop)
            {
                int x = Math.Max(0, (int)Math.Round(Math.Clamp(spec.FadeMs, 0, 500) * rate / 1000.0));
                x = Math.Min(x, Math.Min(loopLen / 2, loopStart));
                for (int i = 0; i < x; i++)
                {
                    double t = (i + 1.0) / x;
                    int at = end - x + i;
                    buf[at - start] = (float)(d[at] * (1 - t) + d[loopStart - x + i] * t);
                }
            }
            else if (end < n)
            {
                // cut before the sample's own end: a 10 ms fade-out
                int fout = Math.Min(end - start, Math.Max(1, rate / 100));
                for (int i = 0; i < fout; i++) buf[end - start - 1 - i] *= (float)i / fout;
            }

            // tuning: the DS plays a sample at clock / (2 x timer) per second, so a higher timer = lower pitch
            double timer = source.Time * Math.Pow(2, -Math.Clamp(spec.Tune, -1200, 1200) / 1200.0);
            ushort time = (ushort)Math.Clamp(Math.Round(timer), 1, ushort.MaxValue);
            ushort rateOut = (ushort)Math.Clamp(Math.Round(source.SampleRate * source.Time / (double)time), 1, ushort.MaxValue);

            byte[] bytes = new byte[0x0C + total * 2];
            bytes[0] = 1; // PCM16
            bytes[1] = (byte)(loop ? 1 : 0);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(0x02), rateOut);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(0x04), time);
            BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(0x06), (ushort)(loop ? (loopStart - start) / 2 : 0));
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(0x08), (uint)(loop ? loopLen / 2 : total / 2));
            for (int i = 0; i < total; i++)
                BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(0x0C + 2 * i),
                    (short)Math.Clamp(Math.Round(buf[i] * 32767.0), -32767, 32767));
            return new SWAV().Read(bytes);
        }

        // ------------------------------------------------------------------------------------------------------- analysis

        // pitch per frame (YIN: the lag at which the wave best repeats), how clearly it repeats (1 = a pure periodic
        // tone), and loudness
        sealed class Frames
        {
            public int Hop, Win, From;
            public double[] Hz = Array.Empty<double>(), Clarity = Array.Empty<double>(), Rms = Array.Empty<double>();
            public int Count => Hz.Length;
            public int Pos(int i) => From + i * Hop;
            public double Midi(int i) => Hz[i] > 0 ? 69 + 12 * Math.Log2(Hz[i] / 440) : 0;
            public bool Voiced(int i, double peak) => Hz[i] > 0 && Clarity[i] > 0.75 && Rms[i] > peak * 0.02;
        }

        const double MinHz = 55, MaxHz = 1800;

        static Frames Analyze(ReadOnlySpan<float> x, int rate, int from, int to)
        {
            int tauMin = Math.Max(2, (int)(rate / MaxHz)), tauMax = (int)Math.Ceiling(rate / MinHz);
            int win = Math.Max(2 * tauMax, rate / 40);
            int hop = Math.Max(1, rate / 100);
            var fr = new Frames { Hop = hop, Win = win, From = from };
            var hz = new List<double>();
            var cl = new List<double>();
            var rms = new List<double>();
            var diff = new double[tauMax + 2];
            for (int pos = from; pos + win <= to; pos += hop)
            {
                double e = 0;
                for (int j = 0; j < win; j++) e += x[pos + j] * x[pos + j];
                rms.Add(Math.Sqrt(e / win));
                int maxTau = Math.Min(tauMax, x.Length - pos - win);
                if (maxTau <= tauMin + 2) { hz.Add(0); cl.Add(0); continue; }
                for (int tau = 1; tau <= maxTau; tau++)
                {
                    double s = 0;
                    for (int j = 0; j < win; j++)
                    {
                        double dv = x[pos + j] - x[pos + j + tau];
                        s += dv * dv;
                    }
                    diff[tau] = s;
                }
                // cumulative mean normalised difference; the first dip under 0.15 (else the deepest one)
                double run = 0;
                int best = -1;
                double bestV = double.MaxValue;
                var cm = new double[maxTau + 1];
                for (int tau = 1; tau <= maxTau; tau++)
                {
                    run += diff[tau];
                    cm[tau] = run > 0 ? diff[tau] * tau / run : 1;
                }
                for (int tau = tauMin; tau <= maxTau; tau++)
                {
                    if (cm[tau] < 0.15)
                    {
                        while (tau + 1 <= maxTau && cm[tau + 1] < cm[tau]) tau++;
                        best = tau;
                        bestV = cm[tau];
                        break;
                    }
                    if (cm[tau] < bestV) { bestV = cm[tau]; best = tau; }
                }
                if (best <= tauMin || best >= maxTau) { hz.Add(0); cl.Add(0); continue; }
                double a = cm[best - 1], b = cm[best], c = cm[best + 1];
                double den = a - 2 * b + c;
                double shift = den != 0 ? Math.Clamp(0.5 * (a - c) / den, -0.5, 0.5) : 0;
                hz.Add(rate / (best + shift));
                cl.Add(Math.Clamp(1 - bestV, 0, 1));
            }
            fr.Hz = hz.ToArray();
            fr.Clarity = cl.ToArray();
            fr.Rms = rms.ToArray();
            return fr;
        }

        // the median pitch of a stretch of audio as a fractional MIDI key (0 when none is found); for the checks
        public static double MedianKey(ReadOnlySpan<float> x, int rate)
        {
            var fr = Analyze(x, rate, 0, x.Length);
            if (fr.Count == 0) return 0;
            double peak = fr.Rms.Max();
            var v = Enumerable.Range(0, fr.Count).Where(i => fr.Voiced(i, peak)).Select(fr.Midi).ToList();
            return v.Count == 0 ? 0 : Median(v);
        }

        static double Median(IEnumerable<double> v)
        {
            var a = v.OrderBy(z => z).ToArray();
            if (a.Length == 0) return 0;
            return a.Length % 2 == 1 ? a[a.Length / 2] : (a[a.Length / 2 - 1] + a[a.Length / 2]) / 2;
        }

        // the notes of a sample, in order: split where the pitch moves more than ~half a semitone and stays moved, at a
        // gap, or where the level jumps back up (the same note played again). Notes under 60 ms are dropped.
        public static List<Measure> FindNotes(SWAV wav)
        {
            ReadOnlySpan<float> x = wav.Data;
            int rate = wav.SampleRate;
            var fr = Analyze(x, rate, 0, x.Length);
            var notes = new List<Measure>();
            int n = fr.Count;
            if (n == 0) return notes;
            double peak = fr.Rms.Max();
            var spans = new List<(int S, int E)>();
            int i = 0;
            while (i < n)
            {
                if (!fr.Voiced(i, peak)) { i++; continue; }
                int s = i, last = i, gap = 0;
                var ms = new List<double> { fr.Midi(i) };
                double top = fr.Rms[i];
                int j = i + 1;
                for (; j < n; j++)
                {
                    if (!fr.Voiced(j, peak))
                    {
                        if (++gap > 2) break;
                        continue;
                    }
                    gap = 0;
                    double med = Median(ms.Skip(Math.Max(0, ms.Count - 8)));
                    bool off(int k) => k >= n || !fr.Voiced(k, peak) || Math.Abs(fr.Midi(k) - med) > 0.6;
                    if (Math.Abs(fr.Midi(j) - med) > 0.6)
                    {
                        if (off(j + 1) && off(j + 2)) break; // the pitch moved and stayed: the next note
                        continue; // a one-frame wobble
                    }
                    if (j - 2 >= s && fr.Rms[j] > 2 * fr.Rms[j - 2] && fr.Rms[j - 2] < 0.5 * top) break; // played again
                    ms.Add(fr.Midi(j));
                    top = Math.Max(top, fr.Rms[j]);
                    last = j;
                }
                if (last - s + 1 >= 6) spans.Add((s, last));
                i = Math.Max(j, last + 1);
            }

            for (int k = 0; k < spans.Count; k++)
            {
                var (s, e) = spans[k];
                bool legato = k > 0 && s - spans[k - 1].E <= 3;
                // after silence the note starts at its onset; right after another note, half a window in (the first
                // frame that reads the new pitch is already mostly the new note)
                int start = legato ? fr.Pos(s) + fr.Win / 2 : Onset(x, Math.Max(0, fr.Pos(s) - fr.Hop), fr.Pos(s) + fr.Win / 2);
                int next = k + 1 < spans.Count ? fr.Pos(spans[k + 1].S) + (spans[k + 1].S - e <= 3 ? fr.Win / 2 : 0) : x.Length;
                int end = Math.Min(next, k + 1 < spans.Count && spans[k + 1].S - e <= 3 ? next : Decay(x, fr.Pos(e) + fr.Win / 2, next, rate));
                if (end - start < rate / 20) continue;
                var m = MeasureRange(x, rate, start, end, true);
                if (legato && m.Why.Length == 0 && m.StrayDb > -20)
                    m = m with { Why = "starts right on the note before (may carry a little of it)" };
                notes.Add(m);
            }
            return notes;
        }

        // the first frame from 'from' where the level comes up (a 1 ms peak over 10% of the stretch's peak), less 2 ms
        static int Onset(ReadOnlySpan<float> x, int from, int to)
        {
            to = Math.Min(to, x.Length);
            float pk = 0;
            for (int i = from; i < to; i++) pk = Math.Max(pk, Math.Abs(x[i]));
            for (int i = from; i < to; i++)
                if (Math.Abs(x[i]) > pk * 0.1f) return Math.Max(from, i - 40);
            return from;
        }

        // where a note's tail has died to 1% of its level (or the next note / 0.6 s on)
        static int Decay(ReadOnlySpan<float> x, int from, int limit, int rate)
        {
            limit = Math.Min(limit, Math.Min(x.Length, from + rate * 6 / 10));
            if (from >= limit) return Math.Min(from, x.Length);
            int blk = Math.Max(16, rate / 200);
            float level = 0;
            for (int i = Math.Max(0, from - blk); i < from; i++) level = Math.Max(level, Math.Abs(x[i]));
            for (int i = from; i + blk <= limit; i += blk)
            {
                float pk = 0;
                for (int j = 0; j < blk; j++) pk = Math.Max(pk, Math.Abs(x[i + j]));
                if (pk < level * 0.01f) return i;
            }
            return limit;
        }

        // pitch, purity and a loop for one stretch of a sample (what the slice editor shows for the user's own cut)
        public static Measure MeasureRange(SWAV wav, int start, int end, bool findLoop = true) =>
            MeasureRange(wav.Data, wav.SampleRate, start, end, findLoop);

        static Measure MeasureRange(ReadOnlySpan<float> x, int rate, int start, int end, bool findLoop)
        {
            start = Math.Clamp(start, 0, Math.Max(0, x.Length - 2));
            end = Math.Clamp(end, start + 2, x.Length);
            var fr = Analyze(x, rate, start, end);
            double peak = fr.Count > 0 ? fr.Rms.Max() : 0;
            var voiced = Enumerable.Range(0, fr.Count).Where(i => fr.Voiced(i, peak)).ToList();
            var loud = Enumerable.Range(0, fr.Count).Count(i => fr.Rms[i] > peak * 0.1);
            if (voiced.Count == 0)
                return new Measure(start, end, 60, 0, 0, 0, 0, 0, false, "no steady pitch found (a noise or a hit)", -1, -1, 0);
            double med = Median(voiced.Select(fr.Midi));
            int key = (int)Math.Round(med);
            double cents = Math.Round((med - key) * 100, 1);
            double hz = 440 * Math.Pow(2, (med - 69) / 12);
            double purity = voiced.Count(i => Math.Abs(fr.Midi(i) - med) <= 0.5) / (double)Math.Max(1, loud);
            purity = Math.Min(1, purity);

            // another pitch under the note: look early (where a ringing previous note would be) and through the note
            double stray = -99, fund = 0;
            int w = FftSize(rate, hz);
            int len = end - start;
            var at = new List<int> { start + Math.Min(rate / 50, len / 4) };
            foreach (double q in new[] { 0.25, 0.5, 0.75 })
                at.Add(start + (int)(len * q) - w / 2);
            foreach (int p in at.Distinct())
            {
                int p0 = Math.Clamp(p, start, Math.Max(start, end - Math.Min(w, len)));
                var (sd, fd) = Spectrum(x, rate, p0, Math.Min(w, end - p0), hz, w);
                stray = Math.Max(stray, sd);
                fund = Math.Min(fund, fd);
            }
            stray = Math.Round(stray, 1);
            fund = Math.Round(fund, 1);

            var why = new List<string>();
            if (stray > CleanStrayDb) why.Add($"another pitch rings under it ({stray:0} dB)");
            if (fund < MissingFundDb) why.Add($"two notes at once? ({MakerLibrary.Note(key)} itself is {fund:0} dB)");
            if (purity < CleanPurity) why.Add($"the pitch moves (only {purity:0%} on {MakerLibrary.Note(key)})");
            int ls = -1, le = -1;
            double score = 0;
            if (findLoop)
                (ls, le, score) = FindLoop(x, rate, start, end, hz, fr, med);
            return new Measure(start, end, key, cents, Math.Round(hz, 2), Math.Round(purity, 3), stray, fund, why.Count == 0,
                string.Join("; ", why), ls, le, Math.Round(score, 3));
        }

        static int FftSize(int rate, double hz)
        {
            int w = 1;
            double want = rate * (hz < 150 ? 0.16 : 0.08);
            while (w < want) w <<= 1;
            return Math.Max(256, w);
        }

        // the loudest spectral peak that isn't on one of the note's harmonics, in dB under the loudest harmonic: a note a
        // fifth, fourth or octave away (or any other pitch) sits between them; up to the 6th harmonic. Also the 1st
        // harmonic's level against the loudest one.
        static (double Stray, double Fund) Spectrum(ReadOnlySpan<float> x, int rate, int pos, int count, double f0, int n)
        {
            if (count < 64 || f0 <= 0) return (-99, 0);
            var re = new double[n];
            var im = new double[n];
            for (int i = 0; i < count; i++)
                re[i] = x[pos + i] * (0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (count - 1)));
            Fft(re, im);
            var mag = new double[n / 2];
            for (int k = 0; k < n / 2; k++) mag[k] = Math.Sqrt(re[k] * re[k] + im[k] * im[k]);
            double df = (double)rate / n, top = Math.Min(6.5 * f0, 0.45 * rate);
            double maxH = 0, maxS = 0, h1 = 0;
            for (int k = 2; k < n / 2 - 1; k++)
            {
                double f = k * df;
                if (f < 50 || f > top) continue;
                if (mag[k] < mag[k - 1] || mag[k] < mag[k + 1]) continue;
                double h = Math.Round(f / f0);
                if (h >= 1 && Math.Abs(f - h * f0) <= 0.22 * f0)
                {
                    maxH = Math.Max(maxH, mag[k]);
                    if (h == 1) h1 = Math.Max(h1, mag[k]);
                }
                else maxS = Math.Max(maxS, mag[k]);
            }
            if (maxH <= 0) return (0, 0);
            return (maxS <= 0 ? -99 : 20 * Math.Log10(maxS / maxH), h1 <= 0 ? -99 : 20 * Math.Log10(h1 / maxH));
        }

        static void Fft(double[] re, double[] im)
        {
            int n = re.Length;
            for (int i = 1, j = 0; i < n; i++)
            {
                int bit = n >> 1;
                for (; (j & bit) != 0; bit >>= 1) j ^= bit;
                j ^= bit;
                if (i < j) { (re[i], re[j]) = (re[j], re[i]); (im[i], im[j]) = (im[j], im[i]); }
            }
            for (int len = 2; len <= n; len <<= 1)
            {
                double ang = -2 * Math.PI / len;
                double wr = Math.Cos(ang), wi = Math.Sin(ang);
                for (int i = 0; i < n; i += len)
                {
                    double cr = 1, ci = 0;
                    for (int k = 0; k < len / 2; k++)
                    {
                        int a = i + k, b = i + k + len / 2;
                        double tr = re[b] * cr - im[b] * ci, ti = re[b] * ci + im[b] * cr;
                        re[b] = re[a] - tr; im[b] = im[a] - ti;
                        re[a] += tr; im[a] += ti;
                        double nr = cr * wr - ci * wi;
                        ci = cr * wi + ci * wr;
                        cr = nr;
                    }
                }
            }
        }

        // a loop in the note's held part: the loop end near the end of the steady stretch, the loop start where the wave
        // looks most like it does at the end (normalised correlation of a few periods around both points, and the same
        // level), long loops preferred a little (a long loop keeps the note's own movement; a very short one buzzes).
        // Points are an even number of frames from the cut's start (the DS's word steps).
        static (int Start, int End, double Score) FindLoop(ReadOnlySpan<float> x, int rate, int start, int end, double hz,
            Frames fr, double med)
        {
            if (hz <= 0 || fr.Count < 4) return (-1, -1, 0);
            double peak = fr.Rms.Max();
            var steady = Enumerable.Range(0, fr.Count)
                .Where(i => fr.Voiced(i, peak) && Math.Abs(fr.Midi(i) - med) < 0.35 && fr.Rms[i] > peak * 0.5).ToList();
            if (steady.Count < 3) return (-1, -1, 0);
            int attack = Enumerable.Range(0, fr.Count).First(i => fr.Rms[i] >= peak * 0.7);
            int first = steady.FirstOrDefault(i => i >= attack, steady[0]);
            double period = rate / hz;
            int m = Math.Clamp((int)Math.Round(3 * period), 192, 1024), half = m / 2;
            int fade = rate * 40 / 1000;
            int lo = Math.Max(fr.Pos(first), start + fade + half);
            int hi = Math.Min(fr.Pos(steady[^1]) + fr.Win, end) - half - 1;
            hi = Math.Min(hi, x.Length - half - 1);
            int minLen = Math.Max(rate / 10, (int)(2 * period));
            if (hi - lo < minLen) return (-1, -1, 0);
            double span = hi - lo;
            int bestS = -1, bestE = -1;
            double best = double.MinValue;
            // loop ends spread over the last third of the steady part
            int ends = 10, step = Math.Max(2, (int)(span / 3 / ends));
            for (int c = 0; c < ends; c++)
            {
                int le = hi - c * step;
                le -= (le - start) & 1;
                if (le - minLen < lo) break;
                double eb = 0;
                for (int j = -half; j < half; j++) eb += x[le + j] * x[le + j];
                if (eb <= 0) continue;
                int ls0 = lo + ((lo - start) & 1);
                for (int ls = ls0; ls <= le - minLen; ls += 2)
                {
                    double dot = 0, ea = 0;
                    for (int j = -half; j < half; j++)
                    {
                        double a = x[ls + j];
                        dot += a * x[le + j];
                        ea += a * a;
                    }
                    if (ea <= 0) continue;
                    double ncc = dot / Math.Sqrt(ea * eb);
                    double level = Math.Sqrt(Math.Min(ea, eb) / Math.Max(ea, eb));
                    double score = ncc * level + 0.12 * (le - ls) / span;
                    if (score > best) { best = score; bestS = ls; bestE = le; }
                }
            }
            return bestS < 0 ? (-1, -1, 0) : (bestS, bestE, best);
        }
    }
}
