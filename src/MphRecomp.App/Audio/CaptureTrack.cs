using System;
using System.Collections.Generic;
using System.Threading;
using MphRecomp.App.Platform;

namespace MphRecomp.App;

// R7 VIDEO EXPORT's music (VideoEncoder.cs, MatchReplay.Export.cs): the music players' tracks (GameMusicPlayer, the
// streamed music of StreamMusicPlayer) are made through CaptureTrack.Wrap. Normally it only passes everything on to the
// platform's track. While a video exports (AudioCapture.Active) their writes go into this track's own queue instead,
// and the export takes them out at the video's pace (AudioCapture.Mix, once a picture), so the music runs on the
// export's clock, not the speakers'. The pumps don't change: a full queue blocks their writes as a full track does, and a
// paused track still takes nothing. The sound effects are mixed on the export's thread instead (GameSfxPlayer.MixExport).
internal sealed class CaptureTrack : IPcmTrack
{
    readonly IPcmTrack _inner;
    readonly int _rate, _channels;
    readonly object _lock = new();
    readonly float[] _fifo; // interleaved, a ring: _count samples from _read
    int _read, _count;
    volatile float _gain = 1;
    volatile bool _playing, _released;
    long _headBase, _consumed; // the head reported while captured: where the real track was + what the export took
    double _phase; // the export's place between two of this track's frames (resampling)
    bool _dry; // gave nothing last time it was waited for: not waited for again until it writes

    CaptureTrack(IPcmTrack inner, int rate, int channels, int bufferFrames)
    {
        _inner = inner;
        _rate = rate;
        _channels = Math.Max(1, channels);
        _fifo = new float[Math.Max(bufferFrames, rate / 10) * _channels];
    }

    public static IPcmTrack Wrap(IPcmTrack inner, int rate, int channels, int bufferFrames)
    {
        var t = new CaptureTrack(inner, rate, channels, bufferFrames);
        AudioCapture.Register(t);
        return t;
    }

    public int Write(float[] data, int offset, int count, bool blocking)
    {
        if (!AudioCapture.Active) return _inner.Write(data, offset, count, blocking);
        int done = Queue(data, null, offset, count, blocking);
        // the export ended mid-write: the rest to the speakers
        if (done < count && blocking && _playing && !_released && !AudioCapture.Active) done += Math.Max(0, _inner.Write(data, offset + done, count - done, blocking));
        return done;
    }

    public int Write(short[] data, int offset, int count, bool blocking)
    {
        if (!AudioCapture.Active) return _inner.Write(data, offset, count, blocking);
        int done = Queue(null, data, offset, count, blocking);
        if (done < count && blocking && _playing && !_released && !AudioCapture.Active) done += Math.Max(0, _inner.Write(data, offset + done, count - done, blocking));
        return done;
    }

    // into the queue as far as it fits (blocking: waits for room while the export runs)
    int Queue(float[]? f, short[]? s, int offset, int count, bool blocking)
    {
        if (!_playing) return 0; // (a paused track takes nothing: the pumps wait for Play)
        int done = 0;
        lock (_lock)
        {
            while (done < count && AudioCapture.Active && _playing && !_released)
            {
                int space = _fifo.Length - _count;
                space -= space % _channels;
                if (space == 0)
                {
                    if (!blocking) break;
                    Monitor.Wait(_lock, 50);
                    continue;
                }
                int n = Math.Min(space, count - done);
                for (int i = 0; i < n; i++)
                {
                    int at = (_read + _count + i) % _fifo.Length;
                    _fifo[at] = f != null ? f[offset + done + i] : s![offset + done + i] / 32768f;
                }
                _count += n;
                done += n;
                _dry = false;
                Monitor.PulseAll(_lock);
            }
        }
        return done;
    }

    internal void BeginCapture()
    {
        lock (_lock)
        {
            _read = _count = 0;
            _phase = 0;
            _dry = false;
            _consumed = 0;
            _headBase = _inner.PlaybackHeadPosition & 0xFFFFFFFFL;
        }
    }

    internal void EndCapture()
    {
        lock (_lock)
        {
            _read = _count = 0;
            Monitor.PulseAll(_lock);
        }
    }

    // the export's picture: `frames` frames at outRate added into l / r (on PCM16's scale, as the sound effects' mix), from
    // this track's queue at its own rate; waits up to `wait` ms for the pump to catch up (a track that gave nothing
    // isn't waited for again until it writes)
    internal void MixInto(float[] l, float[] r, int frames, int outRate, int wait)
    {
        if (!_playing || _released) return;
        double step = (double)_rate / outRate;
        double end = _phase + step * frames;
        int need = (int)Math.Ceiling(end) + 1;
        lock (_lock)
        {
            long until = Environment.TickCount64 + wait;
            while (_count / _channels < need && !_dry && _playing && !_released)
            {
                long left = until - Environment.TickCount64;
                if (left <= 0)
                {
                    _dry = true;
                    break;
                }
                Monitor.Wait(_lock, (int)left);
            }
            int have = _count / _channels;
            float gain = _gain * 32768f;
            for (int i = 0; i < frames; i++)
            {
                double pos = _phase + i * step;
                int idx = (int)pos;
                if (idx + 1 >= have) break;
                float t = (float)(pos - idx);
                int a = (_read + idx * _channels) % _fifo.Length, b = (_read + (idx + 1) * _channels) % _fifo.Length;
                float sl = _fifo[a] + (_fifo[b] - _fifo[a]) * t;
                float sr = _channels > 1 ? _fifo[(a + 1) % _fifo.Length] + (_fifo[(b + 1) % _fifo.Length] - _fifo[(a + 1) % _fifo.Length]) * t : sl;
                l[i] += sl * gain;
                r[i] += sr * gain;
            }
            int used = Math.Min((int)end, have);
            _phase = used == (int)end ? end - used : 0;
            _read = (_read + used * _channels) % _fifo.Length;
            _count -= used * _channels;
            _consumed += used;
            Monitor.PulseAll(_lock);
        }
    }

    public void Play()
    {
        _playing = true;
        _inner.Play();
    }

    public void Pause()
    {
        _playing = false;
        _inner.Pause();
        lock (_lock) Monitor.PulseAll(_lock);
    }

    public void Stop()
    {
        _playing = false;
        _inner.Stop();
        lock (_lock) Monitor.PulseAll(_lock);
    }

    public void Flush()
    {
        lock (_lock)
        {
            _read = _count = 0;
            _phase = 0;
            Monitor.PulseAll(_lock);
        }
        _inner.Flush();
    }

    public void Release()
    {
        _released = true;
        _playing = false;
        AudioCapture.Unregister(this);
        lock (_lock) Monitor.PulseAll(_lock);
        _inner.Release();
    }

    public bool IsPlaying => _inner.IsPlaying;

    public long PlaybackHeadPosition
    {
        get
        {
            if (!AudioCapture.Active) return _inner.PlaybackHeadPosition;
            lock (_lock) return (_headBase + _consumed) & 0xFFFFFFFFL;
        }
    }

    public void SetVolume(float gain)
    {
        _gain = gain;
        _inner.SetVolume(gain);
    }

    public string Describe() => _inner.Describe();
}

// the tracks a video export takes the music from (CaptureTrack)
internal static class AudioCapture
{
    static readonly List<CaptureTrack> s_tracks = new();
    static volatile bool s_active;

    public static bool Active => s_active;

    internal static void Register(CaptureTrack t)
    {
        lock (s_tracks) s_tracks.Add(t);
    }

    internal static void Unregister(CaptureTrack t)
    {
        lock (s_tracks) s_tracks.Remove(t);
    }

    // the export starts: the music's writes queue up for it from now on
    public static void Begin()
    {
        lock (s_tracks)
        {
            foreach (CaptureTrack t in s_tracks) t.BeginCapture();
            s_active = true;
        }
    }

    public static void End()
    {
        lock (s_tracks)
        {
            s_active = false;
            foreach (CaptureTrack t in s_tracks) t.EndCapture();
        }
    }

    // one picture's music added into l / r (PCM16 scale)
    public static void Mix(float[] l, float[] r, int frames, int outRate)
    {
        CaptureTrack[] tracks;
        lock (s_tracks) tracks = s_tracks.ToArray();
        foreach (CaptureTrack t in tracks) t.MixInto(l, r, frames, outRate, wait: 150);
    }
}
