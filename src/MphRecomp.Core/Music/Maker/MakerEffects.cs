using System;
using System.Collections.Generic;
using System.Linq;

namespace MphRecomp.MusicMaker
{
    // The music maker's effects (docs/MUSIC_MAKER.md "Effects"), all ours and all after the DS engine: the DS mixer has
    // no reverb or delay of its own, so these run on the per-track buses (Player.MixFrameLanes) the way a DAW's send
    // effects do. Written from the textbook structures (RBJ biquads, a Schroeder/Moorer comb + all-pass reverb, a
    // feedback delay line, a modulated-delay chorus, a look-ahead limiter); no third-party DSP code.

    // RBJ cookbook biquad, one channel
    public struct Biquad
    {
        double _b0, _b1, _b2, _a1, _a2, _x1, _x2, _y1, _y2;

        public void Reset() => _x1 = _x2 = _y1 = _y2 = 0;

        public float Process(float input)
        {
            double x = input;
            double y = _b0 * x + _b1 * _x1 + _b2 * _x2 - _a1 * _y1 - _a2 * _y2;
            _x2 = _x1;
            _x1 = x;
            _y2 = _y1;
            _y1 = y;
            return (float)y;
        }

        void Set(double b0, double b1, double b2, double a0, double a1, double a2)
        {
            _b0 = b0 / a0;
            _b1 = b1 / a0;
            _b2 = b2 / a0;
            _a1 = a1 / a0;
            _a2 = a2 / a0;
        }

        public void LowShelf(double rate, double hz, double db)
        {
            double a = Math.Pow(10, db / 40), w = 2 * Math.PI * hz / rate, cos = Math.Cos(w);
            double alpha = Math.Sin(w) / 2 * Math.Sqrt(2), s = 2 * Math.Sqrt(a) * alpha;
            Set(a * ((a + 1) - (a - 1) * cos + s), 2 * a * ((a - 1) - (a + 1) * cos), a * ((a + 1) - (a - 1) * cos - s),
                (a + 1) + (a - 1) * cos + s, -2 * ((a - 1) + (a + 1) * cos), (a + 1) + (a - 1) * cos - s);
        }

        public void HighShelf(double rate, double hz, double db)
        {
            double a = Math.Pow(10, db / 40), w = 2 * Math.PI * hz / rate, cos = Math.Cos(w);
            double alpha = Math.Sin(w) / 2 * Math.Sqrt(2), s = 2 * Math.Sqrt(a) * alpha;
            Set(a * ((a + 1) + (a - 1) * cos + s), -2 * a * ((a - 1) + (a + 1) * cos), a * ((a + 1) + (a - 1) * cos - s),
                (a + 1) - (a - 1) * cos + s, 2 * ((a - 1) - (a + 1) * cos), (a + 1) - (a - 1) * cos - s);
        }

        public void Peak(double rate, double hz, double db, double q)
        {
            double a = Math.Pow(10, db / 40), w = 2 * Math.PI * hz / rate, alpha = Math.Sin(w) / (2 * q), cos = Math.Cos(w);
            Set(1 + alpha * a, -2 * cos, 1 - alpha * a, 1 + alpha / a, -2 * cos, 1 - alpha / a);
        }

        public void HighPass(double rate, double hz, double q = 0.7071)
        {
            double w = 2 * Math.PI * Math.Min(hz, rate * 0.49) / rate, alpha = Math.Sin(w) / (2 * q), cos = Math.Cos(w);
            Set((1 + cos) / 2, -(1 + cos), (1 + cos) / 2, 1 + alpha, -2 * cos, 1 - alpha);
        }

        public void LowPass(double rate, double hz, double q = 0.7071)
        {
            double w = 2 * Math.PI * Math.Min(hz, rate * 0.49) / rate, alpha = Math.Sin(w) / (2 * q), cos = Math.Cos(w);
            Set((1 - cos) / 2, 1 - cos, (1 - cos) / 2, 1 + alpha, -2 * cos, 1 - alpha);
        }

        // constant 0 dB peak gain
        public void BandPass(double rate, double hz, double q)
        {
            double w = 2 * Math.PI * Math.Min(hz, rate * 0.49) / rate, alpha = Math.Sin(w) / (2 * q), cos = Math.Cos(w);
            Set(alpha, 0, -alpha, 1 + alpha, -2 * cos, 1 - alpha);
        }
    }

    // a track's 3-band EQ + low cut, stereo
    public sealed class TrackEqFx
    {
        Biquad _cutL, _cutR, _lowL, _lowR, _midL, _midR, _highL, _highR;
        bool _cut, _low, _mid, _high, _set;
        double _kLow, _kMid, _kMidHz, _kHigh, _kCut, _kRate;

        public bool On { get; private set; }

        public void Set(TrackEq eq, double rate)
        {
            if (_set && eq.Low == _kLow && eq.Mid == _kMid && eq.MidHz == _kMidHz && eq.High == _kHigh && eq.LowCutHz == _kCut && rate == _kRate)
                return;
            bool wasOn = On;
            _set = true;
            (_kLow, _kMid, _kMidHz, _kHigh, _kCut, _kRate) = (eq.Low, eq.Mid, eq.MidHz, eq.High, eq.LowCutHz, rate);
            _cut = eq.LowCutHz > 0;
            _low = eq.Low != 0;
            _mid = eq.Mid != 0;
            _high = eq.High != 0;
            On = _cut || _low || _mid || _high;
            if (_cut) { _cutL.HighPass(rate, eq.LowCutHz); _cutR.HighPass(rate, eq.LowCutHz); }
            if (_low) { _lowL.LowShelf(rate, 250, eq.Low); _lowR.LowShelf(rate, 250, eq.Low); }
            if (_mid) { _midL.Peak(rate, eq.MidHz, eq.Mid, 0.9); _midR.Peak(rate, eq.MidHz, eq.Mid, 0.9); }
            if (_high) { _highL.HighShelf(rate, 5000, eq.High); _highR.HighShelf(rate, 5000, eq.High); }
            if (!wasOn && On)
            {
                _cutL.Reset(); _cutR.Reset(); _lowL.Reset(); _lowR.Reset();
                _midL.Reset(); _midR.Reset(); _highL.Reset(); _highR.Reset();
            }
        }

        public void Process(ref float l, ref float r)
        {
            if (_cut) { l = _cutL.Process(l); r = _cutR.Process(r); }
            if (_low) { l = _lowL.Process(l); r = _lowR.Process(r); }
            if (_mid) { l = _midL.Process(l); r = _midR.Process(r); }
            if (_high) { l = _highL.Process(l); r = _highR.Process(r); }
        }
    }

    // Stereo reverb: pre-delay, low cut, 8 damped feedback combs in parallel per side (the right side's lengths a little
    // longer for width), then 4 all-passes in series per side to thicken the echo density.
    public sealed class ReverbFx
    {
        static readonly double[] CombMs = { 24.7, 26.3, 28.1, 29.9, 31.6, 33.2, 34.9, 36.4 };
        static readonly double[] AllPassMs = { 5.1, 7.7, 9.9, 12.6 };
        const double SpreadMs = 0.53;
        const float InputGain = 0.02f;

        readonly double _rate;
        readonly float[][] _combL, _combR, _apL, _apR;
        readonly int[] _combPosL, _combPosR, _apPosL, _apPosR;
        readonly float[] _storeL, _storeR;
        readonly float[] _pre;
        int _prePos, _preLen;
        Biquad _cut;
        bool _cutOn;
        float _feedback, _damp, _wet1, _wet2;

        public ReverbFx(double rate)
        {
            _rate = rate;
            _combL = Lines(CombMs, 0);
            _combR = Lines(CombMs, SpreadMs);
            _apL = Lines(AllPassMs, 0);
            _apR = Lines(AllPassMs, SpreadMs);
            _combPosL = new int[8];
            _combPosR = new int[8];
            _apPosL = new int[4];
            _apPosR = new int[4];
            _storeL = new float[8];
            _storeR = new float[8];
            _pre = new float[(int)(rate * 0.21) + 1];
        }

        float[][] Lines(double[] ms, double extra)
        {
            var lines = new float[ms.Length][];
            for (int i = 0; i < ms.Length; i++)
                lines[i] = new float[Math.Max(1, (int)Math.Round((ms[i] + extra) * _rate / 1000))];
            return lines;
        }

        public void Set(double size, double damping, double width, double preDelayMs, double lowCutHz)
        {
            _feedback = (float)(0.7 + 0.28 * Math.Clamp(size, 0, 1));
            _damp = (float)(0.05 + 0.5 * Math.Clamp(damping, 0, 1));
            _wet1 = (float)((1 + width) / 2);
            _wet2 = (float)((1 - width) / 2);
            _preLen = Math.Clamp((int)(preDelayMs * _rate / 1000), 0, _pre.Length - 1);
            _cutOn = lowCutHz > 0;
            if (_cutOn) _cut.HighPass(_rate, lowCutHz);
        }

        public void Process(float inL, float inR, out float outL, out float outR)
        {
            float x = (inL + inR) * 0.5f;
            if (_preLen > 0)
            {
                _pre[_prePos] = x;
                int read = _prePos - _preLen;
                if (read < 0) read += _pre.Length;
                x = _pre[read];
                if (++_prePos == _pre.Length) _prePos = 0;
            }
            if (_cutOn) x = _cut.Process(x);
            x *= InputGain;

            float l = 0, r = 0;
            for (int i = 0; i < 8; i++)
            {
                l += Comb(_combL[i], ref _combPosL[i], ref _storeL[i], x);
                r += Comb(_combR[i], ref _combPosR[i], ref _storeR[i], x);
            }
            for (int i = 0; i < 4; i++)
            {
                l = AllPass(_apL[i], ref _apPosL[i], l);
                r = AllPass(_apR[i], ref _apPosR[i], r);
            }
            outL = l * _wet1 + r * _wet2;
            outR = r * _wet1 + l * _wet2;
        }

        float Comb(float[] buf, ref int pos, ref float store, float x)
        {
            float y = buf[pos];
            store = y * (1 - _damp) + store * _damp;
            buf[pos] = x + store * _feedback;
            if (++pos == buf.Length) pos = 0;
            return y;
        }

        static float AllPass(float[] buf, ref int pos, float x)
        {
            float b = buf[pos];
            buf[pos] = x + b * 0.5f;
            if (++pos == buf.Length) pos = 0;
            return b - x;
        }
    }

    // Tempo-synced stereo delay: the repeats go through a low-pass (each one a little darker) and, in ping-pong, bounce
    // between the sides.
    public sealed class DelayFx
    {
        readonly double _rate;
        readonly float[] _l, _r;
        int _pos, _len;
        float _feedback, _lpCoef, _lpL, _lpR;
        bool _ping;

        public DelayFx(double rate)
        {
            _rate = rate;
            int max = (int)(rate * 12.5) + 1; // 4 beats at 20 BPM
            _l = new float[max];
            _r = new float[max];
        }

        public void Set(double beats, double feedback, double toneHz, bool pingPong, double tempo)
        {
            double seconds = beats * 60 / Math.Max(20, tempo);
            _len = Math.Clamp((int)Math.Round(seconds * _rate), 1, _l.Length - 1);
            _feedback = (float)Math.Clamp(feedback, 0, 0.95);
            _lpCoef = (float)Math.Exp(-2 * Math.PI * toneHz / _rate);
            _ping = pingPong;
        }

        public void Process(float inL, float inR, out float outL, out float outR)
        {
            int read = _pos - _len;
            if (read < 0) read += _l.Length;
            float dl = _l[read], dr = _r[read];
            _lpL = dl + (_lpL - dl) * _lpCoef;
            _lpR = dr + (_lpR - dr) * _lpCoef;
            if (_ping)
            {
                // the input enters on the left; each repeat crosses over
                _l[_pos] = (inL + inR) * 0.5f + _lpR * _feedback;
                _r[_pos] = _lpL * _feedback;
            }
            else
            {
                _l[_pos] = inL + _lpL * _feedback;
                _r[_pos] = inR + _lpR * _feedback;
            }
            if (++_pos == _l.Length) _pos = 0;
            outL = _lpL;
            outR = _lpR;
        }
    }

    // Two-tap chorus per side: short delays swept by sine LFOs a quarter turn apart, linear interpolation.
    public sealed class ChorusFx
    {
        readonly double _rate;
        readonly float[] _l, _r;
        int _pos;
        double _phase, _step, _depth;
        const double BaseMs = 11;

        public ChorusFx(double rate)
        {
            _rate = rate;
            int n = (int)(rate * 0.04) + 4;
            _l = new float[n];
            _r = new float[n];
        }

        public void Set(double rateHz, double depthMs)
        {
            _step = 2 * Math.PI * rateHz / _rate;
            _depth = Math.Clamp(depthMs, 0.2, 12) * _rate / 1000;
        }

        public void Process(float inL, float inR, out float outL, out float outR)
        {
            _l[_pos] = inL;
            _r[_pos] = inR;
            double baseD = BaseMs * _rate / 1000;
            outL = 0.5f * (Tap(_l, baseD + _depth * Math.Sin(_phase)) + Tap(_l, baseD + _depth * Math.Sin(_phase + Math.PI)));
            outR = 0.5f * (Tap(_r, baseD + _depth * Math.Sin(_phase + Math.PI / 2))
                + Tap(_r, baseD + _depth * Math.Sin(_phase + 3 * Math.PI / 2)));
            _phase += _step;
            if (_phase > 2 * Math.PI) _phase -= 2 * Math.PI;
            if (++_pos == _l.Length) _pos = 0;
        }

        float Tap(float[] buf, double delay)
        {
            double at = _pos - delay;
            while (at < 0) at += buf.Length;
            int i = (int)at;
            float f = (float)(at - i);
            float a = buf[i], b = buf[(i + 1) % buf.Length];
            return a + (b - a) * f;
        }
    }

    // Master output: DC block, gain, then a look-ahead limiter (stereo-linked: sees each peak 2 ms early and turns the
    // mix down just enough, recovering over 80 ms) so loud passages never clip.
    public sealed class MasterFx
    {
        const float Ceiling = 0.97f;
        readonly double _rate;
        readonly float[] _dl, _dr, _need;
        int _pos;
        float _gain = 1, _release;
        double _dcCoef, _dcInL, _dcInR, _dcOutL, _dcOutR;
        public bool Limiter = true, DcBlock = true;
        public float OutputGain = 1;

        public MasterFx(double rate)
        {
            _rate = rate;
            int n = Math.Max(1, (int)(rate * 0.002));
            _dl = new float[n];
            _dr = new float[n];
            _need = new float[n];
            Array.Fill(_need, 1f);
            _release = (float)(1 - Math.Exp(-1 / (0.08 * rate)));
            _dcCoef = Math.Exp(-2 * Math.PI * 10 / rate);
        }

        public int LatencyFrames => Limiter ? _dl.Length : 0;

        public void Process(ref float l, ref float r)
        {
            if (DcBlock)
            {
                double yl = l - _dcInL + _dcCoef * _dcOutL, yr = r - _dcInR + _dcCoef * _dcOutR;
                _dcInL = l;
                _dcInR = r;
                _dcOutL = yl;
                _dcOutR = yr;
                l = (float)yl;
                r = (float)yr;
            }
            l *= OutputGain;
            r *= OutputGain;
            if (!Limiter)
            {
                l = Math.Clamp(l, -1, 1);
                r = Math.Clamp(r, -1, 1);
                return;
            }
            float peak = Math.Max(Math.Abs(l), Math.Abs(r));
            _need[_pos] = peak > Ceiling ? Ceiling / peak : 1;
            float target = 1;
            foreach (float g in _need) target = Math.Min(target, g);
            _gain = target < _gain ? target : _gain + (target - _gain) * _release;
            float ol = _dl[_pos], or = _dr[_pos];
            _dl[_pos] = l;
            _dr[_pos] = r;
            if (++_pos == _dl.Length) _pos = 0;
            l = Math.Clamp(ol * _gain, -1, 1);
            r = Math.Clamp(or * _gain, -1, 1);
        }
    }

    // ------------------------------------------------------------------------------------------------ devices + params

    // one knob of an effect device. Kind: "range" (automatable), "choice" (Choices), "toggle" (0/1)
    public sealed record FxParam(string Key, string Label, double Min, double Max, double Default, string Unit = "", bool Log = false,
        string Kind = "range", double[]? Choices = null, string[]? ChoiceLabels = null)
    {
        public bool Automatable => Kind == "range";

        public double Clamp(double v)
        {
            if (double.IsNaN(v)) return Default;
            if (Kind == "toggle") return v >= 0.5 ? 1 : 0;
            if (Kind == "choice" && Choices is { Length: > 0 })
            {
                double best = Choices[0];
                foreach (double c in Choices) if (Math.Abs(c - v) < Math.Abs(best - v)) best = c;
                return best;
            }
            return Math.Clamp(v, Min, Max);
        }
    }

    public sealed record FxType(string Label, string Help, FxParam[] Params);

    // an effect device's live state: Set reads the device's params (again whenever they change or are automated)
    public interface IMakerFx
    {
        void Set(MakerDevice d, double tempo);
        void Process(ref float l, ref float r);
    }

    // the effect devices a return track can hold (docs/MUSIC_MAKER.md "Return tracks"): the page builds its device panels
    // from this table, Normalize clamps to it, and automation lanes are made for its "range" knobs
    public static class MakerDevices
    {
        static readonly double[] Beats = { 0.25, 1.0 / 3, 0.5, 0.75, 2.0 / 3, 1, 1.5, 2, 4 };
        static readonly string[] BeatLabels = { "1/16", "1/8 T", "1/8", "1/8 dotted", "1/4 T", "1/4", "1/4 dotted", "1/2", "1 bar" };
        static readonly FxParam Mix = new("mix", "Dry/wet", 0, 1, 1, "%");

        public static readonly Dictionary<string, FxType> Types = new()
        {
            ["reverb"] = new("Reverb", "A room: 8 damped combs + 4 all-passes per side", new FxParam[]
            {
                new("size", "Size", 0, 1, 0.6, "%"),
                new("damping", "Damping", 0, 1, 0.45, "%"),
                new("width", "Width", 0, 1, 1, "%"),
                new("preDelayMs", "Pre-delay", 0, 200, 12, "ms"),
                new("lowCutHz", "Low cut", 0, 1000, 120, "Hz"),
                Mix,
            }),
            ["delay"] = new("Delay", "Tempo-synced echoes, each one darker", new FxParam[]
            {
                new("beats", "Time", 0.25, 4, 0.75, "", Kind: "choice", Choices: Beats, ChoiceLabels: BeatLabels),
                new("feedback", "Feedback", 0, 0.95, 0.35, "%"),
                new("toneHz", "Tone", 300, 20000, 4500, "Hz", Log: true),
                new("pingPong", "Ping-pong", 0, 1, 1, Kind: "toggle"),
                Mix,
            }),
            ["chorus"] = new("Chorus", "Two swept short delays per side: thickens and widens", new FxParam[]
            {
                new("rateHz", "Rate", 0.05, 8, 0.6, "Hz", Log: true),
                new("depthMs", "Depth", 0.2, 12, 3, "ms"),
                Mix,
            }),
            ["filter"] = new("Filter", "Low-pass, high-pass or band-pass with resonance: automate the cutoff for sweeps", new FxParam[]
            {
                new("mode", "Type", 0, 2, 0, "", Kind: "choice", Choices: new double[] { 0, 1, 2 }, ChoiceLabels: new[] { "Low-pass", "High-pass", "Band-pass" }),
                new("cutoffHz", "Cutoff", 20, 20000, 2000, "Hz", Log: true),
                new("resonance", "Resonance", 0.5, 12, 0.707, "Q", Log: true),
                Mix,
            }),
            ["eq"] = new("EQ", "Low cut, low shelf (250 Hz), mid bell, high shelf (5 kHz)", new FxParam[]
            {
                new("lowCutHz", "Low cut", 0, 2000, 0, "Hz"),
                new("low", "Low", -24, 24, 0, "dB"),
                new("mid", "Mid", -24, 24, 0, "dB"),
                new("midHz", "Mid freq", 100, 10000, 1200, "Hz", Log: true),
                new("high", "High", -24, 24, 0, "dB"),
            }),
        };

        public static double Default(string type, string key)
        {
            if (Types.TryGetValue(type ?? "", out var t))
                foreach (var p in t.Params) if (p.Key == key) return p.Default;
            return 0;
        }

        public static FxParam? Param(string type, string key)
        {
            if (Types.TryGetValue(type ?? "", out var t))
                foreach (var p in t.Params) if (p.Key == key) return p;
            return null;
        }

        public static IMakerFx? Create(string type, double rate) => type switch
        {
            "reverb" => new ReverbDevice(rate),
            "delay" => new DelayDevice(rate),
            "chorus" => new ChorusDevice(rate),
            "filter" => new FilterDevice(rate),
            "eq" => new EqDevice(rate),
            _ => null,
        };

        sealed class ReverbDevice : IMakerFx
        {
            readonly ReverbFx _fx;
            float _mix = 1;
            public ReverbDevice(double rate) => _fx = new ReverbFx(rate);
            public void Set(MakerDevice d, double tempo)
            {
                _fx.Set(d.Get("size"), d.Get("damping"), d.Get("width"), d.Get("preDelayMs"), d.Get("lowCutHz"));
                _mix = (float)d.Get("mix");
            }
            public void Process(ref float l, ref float r)
            {
                _fx.Process(l, r, out float wl, out float wr);
                l = l * (1 - _mix) + wl * _mix;
                r = r * (1 - _mix) + wr * _mix;
            }
        }

        sealed class DelayDevice : IMakerFx
        {
            readonly DelayFx _fx;
            float _mix = 1;
            public DelayDevice(double rate) => _fx = new DelayFx(rate);
            public void Set(MakerDevice d, double tempo)
            {
                _fx.Set(d.Get("beats"), d.Get("feedback"), d.Get("toneHz"), d.Get("pingPong") >= 0.5, tempo);
                _mix = (float)d.Get("mix");
            }
            public void Process(ref float l, ref float r)
            {
                _fx.Process(l, r, out float wl, out float wr);
                l = l * (1 - _mix) + wl * _mix;
                r = r * (1 - _mix) + wr * _mix;
            }
        }

        sealed class ChorusDevice : IMakerFx
        {
            readonly ChorusFx _fx;
            float _mix = 1;
            public ChorusDevice(double rate) => _fx = new ChorusFx(rate);
            public void Set(MakerDevice d, double tempo)
            {
                _fx.Set(d.Get("rateHz"), d.Get("depthMs"));
                _mix = (float)d.Get("mix");
            }
            public void Process(ref float l, ref float r)
            {
                _fx.Process(l, r, out float wl, out float wr);
                l = l * (1 - _mix) + wl * _mix;
                r = r * (1 - _mix) + wr * _mix;
            }
        }

        sealed class FilterDevice : IMakerFx
        {
            readonly double _rate;
            Biquad _l, _r;
            float _mix = 1;
            double _mode = -1, _hz, _q;
            public FilterDevice(double rate) => _rate = rate;
            public void Set(MakerDevice d, double tempo)
            {
                double mode = d.Get("mode"), hz = d.Get("cutoffHz"), q = d.Get("resonance");
                _mix = (float)d.Get("mix");
                if (mode == _mode && hz == _hz && q == _q) return;
                if (mode != _mode) { _l.Reset(); _r.Reset(); }
                (_mode, _hz, _q) = (mode, hz, q);
                switch ((int)mode)
                {
                    case 1: _l.HighPass(_rate, hz, q); _r.HighPass(_rate, hz, q); break;
                    case 2: _l.BandPass(_rate, hz, q); _r.BandPass(_rate, hz, q); break;
                    default: _l.LowPass(_rate, hz, q); _r.LowPass(_rate, hz, q); break;
                }
            }
            public void Process(ref float l, ref float r)
            {
                float fl = _l.Process(l), fr = _r.Process(r);
                l = l * (1 - _mix) + fl * _mix;
                r = r * (1 - _mix) + fr * _mix;
            }
        }

        sealed class EqDevice : IMakerFx
        {
            readonly double _rate;
            readonly TrackEqFx _fx = new();
            readonly TrackEq _eq = new();
            public EqDevice(double rate) => _rate = rate;
            public void Set(MakerDevice d, double tempo)
            {
                _eq.LowCutHz = d.Get("lowCutHz");
                _eq.Low = d.Get("low");
                _eq.Mid = d.Get("mid");
                _eq.MidHz = d.Get("midHz");
                _eq.High = d.Get("high");
                _fx.Set(_eq, _rate);
            }
            public void Process(ref float l, ref float r) { if (_fx.On) _fx.Process(ref l, ref r); }
        }
    }

    // a mixer knob that can be automated (a lane in TrackAutomation.Mix, MakerReturn.Automation or Master.Automation)
    public sealed record MixParam(string Key, string Label, double Min, double Max, double Default, string Unit = "", bool Log = false);

    public static class MixParams
    {
        public static string Letter(int i) => ((char)('A' + i)).ToString();

        static readonly MixParam Volume = new("volumeDb", "Volume", -60, 6, 0, "dB");
        static readonly MixParam Balance = new("pan", "Pan", -1, 1, 0);

        public static MixParam[] Track(int returns, List<MakerDevice>? devices = null)
        {
            var list = new List<MixParam> { Volume, Balance };
            for (int i = 0; i < returns; i++) list.Add(new($"send:{i}", $"Send {Letter(i)}", 0, 1, 0, "%"));
            list.Add(new("eq.lowCutHz", "EQ low cut", 0, 2000, 0, "Hz"));
            list.Add(new("eq.low", "EQ low", -24, 24, 0, "dB"));
            list.Add(new("eq.mid", "EQ mid", -24, 24, 0, "dB"));
            list.Add(new("eq.midHz", "EQ mid freq", 100, 10000, 1200, "Hz", true));
            list.Add(new("eq.high", "EQ high", -24, 24, 0, "dB"));
            if (devices is not null) AddDevices(list, devices);
            return list.ToArray();
        }

        public static MixParam[] Return(MakerReturn r, int returns)
        {
            var list = new List<MixParam> { Volume, Balance };
            for (int i = 0; i < returns; i++) list.Add(new($"send:{i}", $"Send {Letter(i)}", 0, 1, 0, "%"));
            AddDevices(list, r.Devices);
            return list.ToArray();
        }

        // an effect chain's automatable knobs: "dev:<index>:<key>"
        static void AddDevices(List<MixParam> list, List<MakerDevice> devices)
        {
            for (int d = 0; d < devices.Count; d++)
            {
                if (!MakerDevices.Types.TryGetValue(devices[d].Type ?? "", out var t)) continue;
                foreach (var p in t.Params)
                    if (p.Automatable) list.Add(new($"dev:{d}:{p.Key}", $"{t.Label} {p.Label}", p.Min, p.Max, p.Default, p.Unit, p.Log));
            }
        }

        public static readonly MixParam[] Master = { new("volumeDb", "Volume", -60, 6, -3, "dB") };

        // keep only lanes the owner still has (a deleted return's sends, a removed device's knobs go), in range, in order
        public static void Clamp(Dictionary<string, List<AutoPoint>> lanes, MixParam[] spec)
        {
            foreach (string key in lanes.Keys.ToList())
            {
                var p = Array.Find(spec, x => x.Key == key);
                var pts = lanes[key];
                if (p is null || pts is null || pts.Count == 0) { lanes.Remove(key); continue; }
                foreach (var pt in pts)
                {
                    pt.Tick = Math.Max(0, pt.Tick);
                    pt.Value = double.IsNaN(pt.Value) ? p.Default : Math.Clamp(pt.Value, p.Min, p.Max);
                }
                pts.Sort((a, b) => a.Tick.CompareTo(b.Tick));
            }
        }

        // a lane's value at a song tick: linear between points (log for Hz knobs), flat before the first and after the last
        public static double ValueAt(List<AutoPoint> pts, double tick, bool log)
        {
            if (tick <= pts[0].Tick) return pts[0].Value;
            for (int i = 1; i < pts.Count; i++)
            {
                if (tick > pts[i].Tick) continue;
                var a = pts[i - 1];
                var b = pts[i];
                if (b.Tick == a.Tick) return b.Value;
                double f = (tick - a.Tick) / (b.Tick - a.Tick);
                if (log && a.Value > 0 && b.Value > 0) return a.Value * Math.Pow(b.Value / a.Value, f);
                return a.Value + (b.Value - a.Value) * f;
            }
            return pts[^1].Value;
        }
    }
}
