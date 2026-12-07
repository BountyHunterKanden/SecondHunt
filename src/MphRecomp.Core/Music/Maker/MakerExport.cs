using System;
using System.IO;

namespace MphRecomp.MusicMaker
{
    // Offline renders of a MakerSong: a 16-bit stereo WAV of the whole song (a looping song plays its loop `loops` times
    // and then fades out over the last loop's final 4 seconds; a non-looping one plays to the end and its tails).
    public static class MakerExport
    {
        public static byte[] RenderWav(MakerLibrary lib, MakerSong song, int loops = 2, int maxSeconds = 600)
        {
            var r = new MakerRenderer(lib, song);
            int rate = r.SampleRate;
            long totalTicks = song.Loop
                ? song.LoopStart + (song.LoopEnd - song.LoopStart) * Math.Max(1, loops)
                : long.MaxValue;
            using var pcm = new MemoryStream();
            var buf = new float[rate / 10 * 2];
            long maxFrames = (long)maxSeconds * rate;
            long frames = 0;
            int fadeFrames = rate * 4;
            long fadeStart = -1;
            while (frames < maxFrames)
            {
                int n = r.Render(buf);
                if (n == 0) break;
                if (song.Loop && fadeStart < 0 && r.Ticks >= totalTicks - TicksFor(song, rate, fadeFrames))
                    fadeStart = frames;
                for (int i = 0; i < n; i++)
                {
                    float g = 1;
                    if (fadeStart >= 0)
                        g = Math.Max(0, 1 - (float)(frames + i - fadeStart) / fadeFrames);
                    WriteSample(pcm, buf[2 * i] * g);
                    WriteSample(pcm, buf[2 * i + 1] * g);
                }
                frames += n;
                if (fadeStart >= 0 && frames - fadeStart >= fadeFrames) break;
                if (n < buf.Length / 2) break;
            }
            return Wav(pcm.ToArray(), rate);
        }

        static long TicksFor(MakerSong song, int rate, int frames)
        {
            double seconds = (double)frames / rate;
            return (long)(seconds * song.Tempo / 60 * MakerSong.TicksPerBeat);
        }

        static void WriteSample(Stream s, float v)
        {
            short x = (short)Math.Clamp((int)Math.Round(v * 32767), short.MinValue, short.MaxValue);
            s.WriteByte((byte)x);
            s.WriteByte((byte)(x >> 8));
        }

        public static byte[] Wav(byte[] pcm16, int rate, int channels = 2)
        {
            using var ms = new MemoryStream();
            using var w = new BinaryWriter(ms);
            w.Write("RIFF"u8);
            w.Write(36 + pcm16.Length);
            w.Write("WAVE"u8);
            w.Write("fmt "u8);
            w.Write(16);
            w.Write((short)1);
            w.Write((short)channels);
            w.Write(rate);
            w.Write(rate * channels * 2);
            w.Write((short)(channels * 2));
            w.Write((short)16);
            w.Write("data"u8);
            w.Write(pcm16.Length);
            w.Write(pcm16);
            w.Flush();
            return ms.ToArray();
        }
    }
}
