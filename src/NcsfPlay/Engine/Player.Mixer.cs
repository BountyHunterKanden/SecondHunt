using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using NCSFPlayer.Engine;

namespace NCSFPlayer;

// Spec Part 8: per-sample mixing, sample production, sinc interpolation, voice advance and smoothing ramps.
public sealed partial class Player
{
    /// <summary>Spec 8.1: one stereo output frame from every sounding voice.</summary>
    public (float Left, float Right) MixFrame(ushort voiceMutes)
    {
        float left = 0f;
        float right = 0f;
        bool smoothing = this.Smoothing;
        for (int i = 0; i < 16; i++)
        {
            var v = this.voices[i];
            if (!v.Active || !v.Enabled)
                continue;
            bool muted = ((voiceMutes >> i) & 1) != 0;
            float x = muted ? 0f : this.Produce(v);
            this.Advance(v);
            if (!muted)
            {
                if (smoothing)
                {
                    left += x * v.GainL;
                    right += x * v.GainR;
                }
                else
                {
                    x = Tables.Scale127(x, v.OutLevel) * Tables.Divider(v.OutDivider);
                    left += Tables.Scale127(x, (byte)(127 - v.OutPan));
                    right += Tables.Scale127(x, v.OutPan);
                }
            }
        }
        return (left, right);
    }

    /// <summary>
    /// ncsf-change: <see cref="MixFrame" /> over a run of frames with no tick between them, a voice at a time (interleaved
    /// stereo, buf overwritten). Every frame still adds its voices in the same order, so the samples are the same bits.
    /// </summary>
    public void MixFrames(ushort voiceMutes, Span<float> buf)
    {
        buf.Clear();
        for (int i = 0; i < 16; i++)
        {
            var v = this.voices[i];
            if (v.Active && v.Enabled)
                this.MixVoice(v, ((voiceMutes >> i) & 1) != 0, buf);
        }
    }

    void MixVoice(Voice v, bool muted, Span<float> buf)
    {
        bool smoothing = this.Smoothing;
        bool sample = v.OutFormat != 3;
        bool sinc = sample && this.Interpolation != Interpolation.None;
        ReadOnlySpan<float> data = sample && !sinc ? v.OutSample!.Data : default;
        float[]? window = v.Window;
        int step = v.Increment > 1 ? (int)(8192 / v.Increment) : 8192;
        double end = v.OutEnd, loopLength = v.OutLoopLength;
        bool loops = v.OutLoopMode == 1;
        double pos = v.Position, inc = smoothing ? v.RampInc : v.Increment;
        float gainL = v.GainL, gainR = v.GainR;
        int ramp = smoothing ? v.RampLeft : 0;
        for (int f = 0; f + 1 < buf.Length; f += 2)
        {
            float x;
            if (muted || pos < 0)
                x = 0f;
            else if (sinc)
                x = Sinc(window!, pos, step);
            else if (sample)
                x = data[(int)pos];
            else
            {
                v.Position = pos;
                x = this.Produce(v);
            }

            // (Advance)
            double next = pos + inc;
            if (ramp > 0)
            {
                if (--ramp == 0)
                {
                    gainL = v.TargetL;
                    gainR = v.TargetR;
                    inc = v.TargetInc;
                }
                else
                {
                    gainL += v.StepL;
                    gainR += v.StepR;
                    inc += v.RampIncStep;
                }
            }
            if (sinc && pos < 0 && next >= 0)
            {
                MakeWindow(v);
                window = v.Window;
            }
            pos = next;
            bool ended = false;
            if (sample && pos >= end)
            {
                if (loops)
                {
                    while (pos >= end)
                        pos -= loopLength;
                }
                else
                    ended = true;
            }

            if (!muted)
            {
                if (smoothing)
                {
                    buf[f] += x * gainL;
                    buf[f + 1] += x * gainR;
                }
                else
                {
                    x = Tables.Scale127(x, v.OutLevel) * Tables.Divider(v.OutDivider);
                    buf[f] += Tables.Scale127(x, (byte)(127 - v.OutPan));
                    buf[f + 1] += Tables.Scale127(x, v.OutPan);
                }
            }
            if (ended)
            {
                VoiceEnd(v);
                v.Window = null;
                break;
            }
        }
        v.Position = pos;
        if (smoothing)
        {
            v.GainL = gainL;
            v.GainR = gainR;
            v.RampInc = inc;
            v.RampLeft = ramp;
        }
    }

    /// <summary>
    /// ncsf-change (not part of the spec): <see cref="MixFrame" /> with each voice added to the bus of the track slot it
    /// plays for (16 entries each), so a caller can process tracks apart (Second Hunt's music maker: per-track effect
    /// sends). Voices advance exactly as in MixFrame; a song mixed with one or the other renders the same notes.
    /// </summary>
    public void MixFrameLanes(ushort voiceMutes, Span<float> laneLeft, Span<float> laneRight)
    {
        bool smoothing = this.Smoothing;
        for (int i = 0; i < 16; i++)
        {
            var v = this.voices[i];
            if (!v.Active || !v.Enabled)
                continue;
            bool muted = ((voiceMutes >> i) & 1) != 0;
            float x = muted ? 0f : this.Produce(v);
            this.Advance(v);
            if (muted)
                continue;
            int bus = v.Bus is >= 0 and < 16 ? v.Bus : 0;
            if (smoothing)
            {
                laneLeft[bus] += x * v.GainL;
                laneRight[bus] += x * v.GainR;
            }
            else
            {
                x = Tables.Scale127(x, v.OutLevel) * Tables.Divider(v.OutDivider);
                laneLeft[bus] += Tables.Scale127(x, (byte)(127 - v.OutPan));
                laneRight[bus] += Tables.Scale127(x, v.OutPan);
            }
        }
    }

    /// <summary>
    /// ncsf-change: how many voices are sounding now (the music maker's voice meter; 16 is the DS's limit).
    /// </summary>
    public int SoundingVoices
    {
        get
        {
            int n = 0;
            foreach (var v in this.voices)
                if (v.Active && v.Enabled)
                    n++;
            return n;
        }
    }

    /// <summary>Spec 8.2.</summary>
    float Produce(Voice v)
    {
        if (v.Position < 0)
            return 0f;

        if (v.OutFormat != 3)
        {
            if (this.Interpolation == Interpolation.None)
                return v.OutSample!.Data[(int)v.Position];
            return Sinc(v.Window!, v.Position, v.Increment > 1 ? (int)(8192 / v.Increment) : 8192);
        }

        if (v.Number < 8)
            return 0f;
        if (v.Number < 14)
            return Tables.Square(v.OutDuty, (int)v.Position & 7);

        uint p = (uint)v.Position;
        if (v.NoiseSteps != p)
        {
            for (uint i = v.NoiseSteps; i < p; i++)
            {
                if ((v.NoiseShift & 1) != 0)
                {
                    v.NoiseShift = (ushort)((v.NoiseShift >> 1) ^ 0x6000);
                    v.NoiseOut = -1f;
                }
                else
                {
                    v.NoiseShift >>= 1;
                    v.NoiseOut = 1f;
                }
            }
            v.NoiseSteps = p;
        }
        return v.NoiseOut;
    }

    /// <summary>Spec 8.3 sinc(V).</summary>
    static float Sinc(float[] window, double position, int step)
    {
        int ip = (int)position;
        double frac = position - ip;
        int shift = (int)(frac * 8192); // (frac is never negative, so this is its floor)
        if (step == 8192)
        {
            // the weights are the same for every voice at this fraction: SincTables.Rows holds them in order
            ref float w = ref MemoryMarshal.GetReference(window.AsSpan(ip + 1, 16));
            ref float r = ref MemoryMarshal.GetReference(SincTables.Rows.AsSpan(shift * 16, 16));
            float sum = 0f;
            sum += w * r;
            sum += Unsafe.Add(ref w, 1) * Unsafe.Add(ref r, 1);
            sum += Unsafe.Add(ref w, 2) * Unsafe.Add(ref r, 2);
            sum += Unsafe.Add(ref w, 3) * Unsafe.Add(ref r, 3);
            sum += Unsafe.Add(ref w, 4) * Unsafe.Add(ref r, 4);
            sum += Unsafe.Add(ref w, 5) * Unsafe.Add(ref r, 5);
            sum += Unsafe.Add(ref w, 6) * Unsafe.Add(ref r, 6);
            sum += Unsafe.Add(ref w, 7) * Unsafe.Add(ref r, 7);
            sum += Unsafe.Add(ref w, 8) * Unsafe.Add(ref r, 8);
            sum += Unsafe.Add(ref w, 9) * Unsafe.Add(ref r, 9);
            sum += Unsafe.Add(ref w, 10) * Unsafe.Add(ref r, 10);
            sum += Unsafe.Add(ref w, 11) * Unsafe.Add(ref r, 11);
            sum += Unsafe.Add(ref w, 12) * Unsafe.Add(ref r, 12);
            sum += Unsafe.Add(ref w, 13) * Unsafe.Add(ref r, 13);
            sum += Unsafe.Add(ref w, 14) * Unsafe.Add(ref r, 14);
            sum += Unsafe.Add(ref w, 15) * Unsafe.Add(ref r, 15);
            return sum / SincTables.RowSums[shift];
        }
        float[] kernel = SincTables.Kernel;
        float[] taper = SincTables.Window;
        int adj = shift * step / 8192;

        Span<float> k = stackalloc float[16];
        float ksum = 0f;
        for (int j = 8; j >= -7; j--)
        {
            float kj = kernel[Math.Abs(adj - j * step)] * taper[Math.Abs(shift - j * 8192)];
            k[j + 7] = kj;
            ksum += kj;
        }

        float acc = 0f;
        for (int j = -7; j <= 8; j++)
            acc += window[ip + j + 8] * k[j + 7];
        return acc / ksum;
    }

    /// <summary>Spec 8.3: the padded sample copy the sinc reads from. Cached on the sample (it only depends on the
    /// sample and its loop), so a note start doesn't allocate a copy of the whole sample.</summary>
    static void MakeWindow(Voice v)
    {
        var sample = v.OutSample!;
        long key = v.OutLoopMode == 1 ? v.OutLoopStart : -1;
        if (sample.WindowCache is { } cached && cached.Key == key)
        {
            v.Window = cached.Window;
            return;
        }
        ReadOnlySpan<float> data = sample.Data;
        int n = data.Length;
        float[] window = new float[n + 16];
        for (int i = 0; i < 8; i++)
            window[i] = data[0];
        data.CopyTo(window.AsSpan(8));
        if (v.OutLoopMode == 1)
            for (int i = 0; i < 8; i++)
                window[n + 8 + i] = data[(int)v.OutLoopStart + i];
        v.Window = window;
        sample.WindowCache = new NCSFCommon.NC.SWAV.SincWindow(window, key);
    }

    /// <summary>Spec 8.4.</summary>
    void Advance(Voice v)
    {
        bool smoothing = this.Smoothing;
        double next = v.Position + (smoothing ? v.RampInc : v.Increment);

        if (smoothing && v.RampLeft > 0)
        {
            v.RampLeft -= 1;
            if (v.RampLeft == 0)
            {
                v.GainL = v.TargetL;
                v.GainR = v.TargetR;
                v.RampInc = v.TargetInc;
            }
            else
            {
                v.GainL += v.StepL;
                v.GainR += v.StepR;
                v.RampInc += v.RampIncStep;
            }
        }

        if (v.OutFormat != 3 && this.Interpolation != Interpolation.None && v.Position < 0 && next >= 0)
            MakeWindow(v);

        v.Position = next;

        if (v.OutFormat != 3 && v.Position >= v.OutEnd)
        {
            if (v.OutLoopMode == 1)
            {
                while (v.Position >= v.OutEnd)
                    v.Position -= v.OutLoopLength;
            }
            else
            {
                VoiceEnd(v);
                v.Window = null;
            }
        }
    }

    /// <summary>
    /// ncsf-change (music maker, additive): after running ticks without mixing to reach a start point (play from the
    /// middle), end every voice except notes starting now and held tones that loop (pads, PSG). The skipped frames were never mixed, so one-shot
    /// hits and releasing notes would otherwise all start together at the start point. Nothing calls this for game songs.
    /// </summary>
    public void EndSkippedVoices()
    {
        foreach (var v in this.voices)
        {
            if (!v.Active)
                continue;
            // a note the last tick started (its start is still pending) plays from here as it should
            bool starting = v.StartPending || v.PendingStart;
            bool held = v.Phase != EnvelopePhase.Release
                && (v.Kind != VoiceKind.Sample || (v.Sample is { } s && s.Loop != 0));
            if (!starting && !held)
            {
                v.ClearPending();
                v.Enabled = false;
                VoiceEnd(v);
            }
        }
    }

    /// <summary>
    /// Switch the output sample rate and interpolation mid-song (between frames), keeping every voice where it is: the
    /// per-frame increments and the remaining smoothing ramps are rescaled to the new rate, and switching to sinc gives
    /// each sounding sample voice the window it would have made when it started. Not part of the spec: a song played
    /// at one setting from start to end never calls this.
    /// </summary>
    public void ChangeOutput(uint sampleRate, Interpolation interpolation)
    {
        if (sampleRate == this.SampleRate && interpolation == this.Interpolation)
            return;
        double s = (double)this.SampleRate / sampleRate; // increments are source samples per output frame
        double frames = (double)sampleRate / this.SampleRate;
        bool toSinc = interpolation != Interpolation.None && this.Interpolation == Interpolation.None;
        for (int i = 0; i < 16; i++)
        {
            var v = this.voices[i];
            v.Increment *= s;
            v.TargetInc *= s;
            v.RampInc *= s;
            if (v.RampLeft > 0)
            {
                int left = (int)Math.Round(v.RampLeft * frames);
                if (left <= 0)
                {
                    v.GainL = v.TargetL;
                    v.GainR = v.TargetR;
                    v.RampInc = v.TargetInc;
                    v.RampLeft = 0;
                }
                else
                {
                    v.StepL = (v.TargetL - v.GainL) / left;
                    v.StepR = (v.TargetR - v.GainR) / left;
                    v.RampIncStep = (v.TargetInc - v.RampInc) / left;
                    v.RampLeft = left;
                }
            }
            else
                v.RampIncStep *= s;
            // a voice past its lead-in has no window yet (or a stale one) when it started without interpolation
            if (toSinc && v.OutFormat != 3 && v.OutSample is not null && v.Position >= 0)
                MakeWindow(v);
        }
        this.SampleRate = sampleRate;
        this.Interpolation = interpolation;
    }

    /// <summary>
    /// Turn smoothing and exact pitch on or off mid-song (like <see cref="ChangeOutput" />, not part of the spec):
    /// smoothing starts from the voices' current levels instead of ramping from stale ones, and every voice's increment
    /// is recomputed on the next tick.
    /// </summary>
    public void ChangeFixes(bool smoothing, bool exactPitch)
    {
        if (exactPitch != this.ExactPitch)
        {
            foreach (var v in this.voices)
                v.LastTimer = 0; // a timer never matches 0, so the next update sets the increment again
            this.ExactPitch = exactPitch;
        }
        if (smoothing && !this.Smoothing)
            foreach (var v in this.voices)
            {
                float g = Tables.Scale127(1f, v.OutLevel) * Tables.Divider(v.OutDivider);
                v.TargetL = v.GainL = Tables.Scale127(g, (byte)(127 - v.OutPan));
                v.TargetR = v.GainR = Tables.Scale127(g, v.OutPan);
                v.TargetInc = v.RampInc = v.Increment;
                v.RampLeft = 0;
                v.WasOn = v.Active && v.Enabled;
            }
        this.Smoothing = smoothing;
    }

    /// <summary>Spec 8.5: smoothing ramps, called after each tick and once before the first frame.</summary>
    public void BeginRamps(int samplesPerTick)
    {
        for (int i = 0; i < 16; i++)
        {
            var v = this.voices[i];
            float g = Tables.Scale127(1f, v.OutLevel) * Tables.Divider(v.OutDivider);
            v.TargetL = Tables.Scale127(g, (byte)(127 - v.OutPan));
            v.TargetR = Tables.Scale127(g, v.OutPan);
            v.TargetInc = v.Increment;

            bool on = v.Active && v.Enabled;
            if (on && !v.WasOn)
            {
                v.GainL = v.TargetL;
                v.GainR = v.TargetR;
                v.RampInc = v.TargetInc;
                v.RampLeft = 0;
            }
            else
            {
                v.StepL = (v.TargetL - v.GainL) / samplesPerTick;
                v.StepR = (v.TargetR - v.GainR) / samplesPerTick;
                v.RampIncStep = (v.TargetInc - v.RampInc) / samplesPerTick;
                v.RampLeft = samplesPerTick;
            }
            v.WasOn = on;
        }
    }
}
