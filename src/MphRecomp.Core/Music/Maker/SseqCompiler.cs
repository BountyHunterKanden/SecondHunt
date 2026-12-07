using System;
using System.Collections.Generic;
using System.Linq;
using NCSFCommon.NC;

namespace MphRecomp.MusicMaker
{
    // Turns a MakerSong into the SSEQ program the DS sequencer (NcsfPlay's Player) plays: one lane per track, opened from
    // lane 0 (0xFE mask + 0x93), each lane setting up its instrument and then running a time-ordered list of notes and
    // automation steps with explicit waits (0x80). Lanes are polyphonic (0xC7 0: a note doesn't wait for its length);
    // a Mono track instead plays legato on one voice (0xC8 tie), the DS's own mono mode, so portamento glides between
    // notes. A looping song jumps back (0x94) to a label at the loop start, re-stating every automated value there.
    //
    // Command reference: NcsfPlay/Engine/Player.Sequence.cs (the interpreter this output runs on).
    public static class SseqCompiler
    {
        public sealed record Result(SSEQ Sseq, byte[] Data, int MaxVoices, int[] TrackSlots, long EndTick);

        const int AutoStep = 6; // ticks between automation steps (a 32nd note at 48 per beat)

        public static Result Compile(MakerSong song, IReadOnlyList<int> programs)
        {
            int count = Math.Clamp(song.Tracks.Count, 1, MakerSong.MaxTracks);
            long end = song.EndTick;
            bool loop = song.Loop && song.LoopEnd > song.LoopStart;
            long loopStart = loop ? Math.Min(song.LoopStart, end - 1) : -1;

            var bodies = new List<byte[]>();
            var labels = new List<int>();
            for (int i = 0; i < count; i++)
            {
                MakerTrack? track = i < song.Tracks.Count ? song.Tracks[i] : null;
                int program = i < programs.Count ? programs[i] : -1;
                var (body, label) = Track(song, track, program, i == 0, end, loopStart);
                bodies.Add(body);
                labels.Add(label);
            }

            // header: open lanes 1..n-1 from lane 0
            var data = new List<byte>();
            ushort mask = (ushort)((1 << count) - 1);
            data.Add(0xFE);
            data.Add((byte)mask);
            data.Add((byte)(mask >> 8));
            int headerSize = 3 + 5 * (count - 1);
            var starts = new int[count];
            int pos = headerSize;
            for (int i = 0; i < count; i++)
            {
                starts[i] = pos;
                pos += bodies[i].Length;
            }
            for (int i = 1; i < count; i++)
            {
                data.Add(0x93);
                data.Add((byte)i);
                Add24(data, starts[i]);
            }
            for (int i = 0; i < count; i++)
            {
                byte[] body = bodies[i];
                // patch the loop jump (relative label -> absolute offset); the jump's operand is the body's last 3 bytes
                if (loop)
                {
                    int target = starts[i] + labels[i];
                    body[^3] = (byte)target;
                    body[^2] = (byte)(target >> 8);
                    body[^1] = (byte)(target >> 16);
                }
                data.AddRange(body);
            }

            byte[] bytes = data.ToArray();
            var sseq = new SSEQ("MAKER_SONG", "MAKER_SONG");
            sseq.ReplaceData(bytes);
            int[] slots = Enumerable.Range(0, count).ToArray();
            return new Result(sseq, bytes, MaxPolyphony(song, end), slots, end);
        }

        // one lane's program; returns the bytes and the loop label's offset in them (-1 without a loop)
        static (byte[] Body, int Label) Track(MakerSong song, MakerTrack? t, int program, bool first, long end, long loopStart)
        {
            var b = new List<byte>();
            var auto = t?.Automation ?? new TrackAutomation();

            // set-up
            if (first)
                Word(b, 0xE1, song.Tempo);
            Byte(b, 0xC7, 0); // notes don't wait for their length
            if (program >= 0)
            {
                b.Add(0x81);
                Vlq(b, program);
            }
            Byte(b, 0xC1, (int)Math.Round(ValueAt(auto.Volume, 0, 127)));
            Byte(b, 0xC0, (int)Math.Round(ValueAt(auto.Pan, 0, 0)) + 64);
            Byte(b, 0xD5, (int)Math.Round(ValueAt(auto.Expression, 0, 127)));
            Byte(b, 0xC4, (byte)(sbyte)Math.Round(ValueAt(auto.Pitch, 0, 0)));
            if (t is not null)
            {
                Byte(b, 0xC3, (byte)(sbyte)t.Transpose);
                Byte(b, 0xC5, t.BendRange);
                Byte(b, 0xC6, t.Priority);
                if (t.Attack >= 0) Byte(b, 0xD0, t.Attack);
                if (t.Decay >= 0) Byte(b, 0xD1, t.Decay);
                if (t.Sustain >= 0) Byte(b, 0xD2, t.Sustain);
                if (t.Release >= 0) Byte(b, 0xD3, t.Release);
                Byte(b, 0xCC, t.VibratoType);
                Byte(b, 0xCB, t.VibratoSpeed);
                Byte(b, 0xCD, t.VibratoRange);
                Word(b, 0xE0, t.VibratoDelay);
                Byte(b, 0xCA, t.VibratoDepth);
                Byte(b, 0xCF, t.PortamentoTime);
                Byte(b, 0xCE, t.Portamento ? 1 : 0);
            }

            // the timeline: (tick, order, bytes); order 0 = a setting change, 1 = tie off, 2 = tie on, 3 = a note
            var events = new List<(long Tick, int Order, byte[] Bytes)>();
            if (first)
                foreach (var p in song.TempoPoints.Where(p => p.Tick > 0 && p.Tick < end))
                    events.Add((p.Tick, 0, WordCmd(0xE1, (int)Math.Round(p.Value))));
            AddAutomation(events, auto.Volume, 0xC1, v => (byte)Math.Round(v), end);
            AddAutomation(events, auto.Pan, 0xC0, v => (byte)(Math.Round(v) + 64), end);
            AddAutomation(events, auto.Expression, 0xD5, v => (byte)Math.Round(v), end);
            AddAutomation(events, auto.Pitch, 0xC4, v => (byte)(sbyte)Math.Round(v), end);

            if (t is not null && program >= 0)
            {
                var notes = Notes(t, end);
                if (t.Mono)
                    AddMono(events, notes);
                else
                    foreach (var n in notes)
                        events.Add((n.Tick, 3, NoteCmd(n.Key, n.Velocity, n.Length)));
            }

            events.Sort((x, y) => x.Tick != y.Tick ? x.Tick.CompareTo(y.Tick) : x.Order.CompareTo(y.Order));

            long now = 0;
            int label = -1;
            bool labelled = loopStart < 0;
            void PlaceLabel()
            {
                label = b.Count;
                labelled = true;
                // re-state what the automation (and tempo) says at the loop start, for every pass after the first
                if (first)
                    Word(b, 0xE1, TempoAt(song, loopStart));
                if (auto.Volume.Count > 0) Byte(b, 0xC1, (int)Math.Round(ValueAt(auto.Volume, loopStart, 127)));
                if (auto.Pan.Count > 0) Byte(b, 0xC0, (int)Math.Round(ValueAt(auto.Pan, loopStart, 0)) + 64);
                if (auto.Expression.Count > 0) Byte(b, 0xD5, (int)Math.Round(ValueAt(auto.Expression, loopStart, 127)));
                if (auto.Pitch.Count > 0) Byte(b, 0xC4, (byte)(sbyte)Math.Round(ValueAt(auto.Pitch, loopStart, 0)));
                if (t?.Mono == true) Byte(b, 0xC8, 0); // a legato note held over the loop end lets go
            }
            foreach (var e in events)
            {
                if (!labelled && e.Tick >= loopStart)
                {
                    Wait(b, loopStart - now);
                    now = loopStart;
                    PlaceLabel();
                }
                if (e.Tick > now)
                {
                    Wait(b, e.Tick - now);
                    now = e.Tick;
                }
                b.AddRange(e.Bytes);
            }
            if (!labelled)
            {
                Wait(b, loopStart - now);
                now = loopStart;
                PlaceLabel();
            }
            Wait(b, end - now);
            if (loopStart >= 0)
            {
                b.Add(0x94);
                b.Add(0);
                b.Add(0);
                b.Add(0); // patched by Compile
            }
            else
            {
                if (t?.Mono == true) Byte(b, 0xC8, 0);
                b.Add(0xFF);
            }
            return (b.ToArray(), label);
        }

        public readonly record struct Note(long Tick, long Length, int Key, int Velocity);

        // the track's notes in song time, cut to their clip and to the song's end
        public static List<Note> Notes(MakerTrack t, long end)
        {
            var list = new List<Note>();
            foreach (var c in t.Clips)
                foreach (var n in c.Notes)
                {
                    if (n.Tick >= c.Length) continue;
                    long at = c.Start + n.Tick;
                    if (at >= end) continue;
                    long len = Math.Min(Math.Min(n.Length, c.Length - n.Tick), end - at);
                    if (len <= 0) continue;
                    list.Add(new Note(at, len, Math.Clamp(n.Key, 0, 127), Math.Clamp(n.Velocity, 1, 127)));
                }
            list.Sort((x, y) => x.Tick != y.Tick ? x.Tick.CompareTo(y.Tick) : y.Key.CompareTo(x.Key));
            return list;
        }

        // Mono: one voice, legato. Notes that touch or overlap glide on the tied voice; a gap lets the voice go (tie off,
        // which releases it) and the next note starts it again (tie on). A note under a later one is cut where it starts.
        static void AddMono(List<(long, int, byte[])> events, List<Note> notes)
        {
            var mono = new List<Note>();
            foreach (var n in notes)
            {
                if (mono.Count > 0 && mono[^1].Tick == n.Tick) continue; // a chord plays its top note
                if (mono.Count > 0 && mono[^1].Tick + mono[^1].Length > n.Tick)
                    mono[^1] = mono[^1] with { Length = n.Tick - mono[^1].Tick };
                mono.Add(n);
            }
            long heldUntil = -1;
            foreach (var n in mono)
            {
                if (heldUntil < n.Tick)
                {
                    if (heldUntil >= 0) events.Add((heldUntil, 1, ByteCmd(0xC8, 0)));
                    events.Add((n.Tick, 2, ByteCmd(0xC8, 1)));
                }
                events.Add((n.Tick, 3, NoteCmd(n.Key, n.Velocity, n.Length)));
                heldUntil = n.Tick + n.Length;
            }
            if (heldUntil >= 0) events.Add((heldUntil, 1, ByteCmd(0xC8, 0)));
        }

        static void AddAutomation(List<(long, int, byte[])> events, List<AutoPoint> points, byte cmd, Func<double, byte> map,
            long end)
        {
            if (points.Count == 0) return;
            var sorted = points.OrderBy(p => p.Tick).ToList();
            long from = Math.Max(0, sorted[0].Tick), to = Math.Min(end - 1, sorted[^1].Tick);
            int last = map(ValueAt(sorted, 0, 0));
            for (long tick = from - from % AutoStep; tick <= to + AutoStep; tick += AutoStep)
            {
                long at = Math.Min(Math.Max(tick, from), to);
                if (at <= 0 || at >= end) continue;
                int v = map(ValueAt(sorted, at, 0));
                if (v == last) continue;
                last = v;
                events.Add((at, 0, ByteCmd(cmd, v)));
            }
        }

        // linear between points, held before the first and after the last
        public static double ValueAt(List<AutoPoint> points, long tick, double fallback)
        {
            if (points.Count == 0) return fallback;
            AutoPoint? prev = null;
            foreach (var p in points.OrderBy(p => p.Tick))
            {
                if (p.Tick >= tick)
                {
                    if (prev is null || p.Tick == prev.Tick) return p.Value;
                    double f = (double)(tick - prev.Tick) / (p.Tick - prev.Tick);
                    return prev.Value + (p.Value - prev.Value) * f;
                }
                prev = p;
            }
            return prev!.Value;
        }

        public static int TempoAt(MakerSong song, long tick)
        {
            int tempo = song.Tempo;
            foreach (var p in song.TempoPoints.OrderBy(p => p.Tick))
                if (p.Tick <= tick && p.Tick > 0) tempo = (int)Math.Round(p.Value);
            return tempo;
        }

        // the most notes sounding at once (the DS has 16 voices; PSG pulse only 6 and noise 2 of them)
        static int MaxPolyphony(MakerSong song, long end)
        {
            var edges = new List<(long Tick, int Delta)>();
            foreach (var t in song.Tracks)
                foreach (var n in Notes(t, end))
                {
                    edges.Add((n.Tick, 1));
                    edges.Add((n.Tick + n.Length, -1));
                }
            edges.Sort((x, y) => x.Tick != y.Tick ? x.Tick.CompareTo(y.Tick) : x.Delta.CompareTo(y.Delta));
            int now = 0, max = 0;
            foreach (var e in edges)
            {
                now += e.Delta;
                max = Math.Max(max, now);
            }
            return max;
        }

        static byte[] NoteCmd(int key, int vel, long len)
        {
            var l = new List<byte> { (byte)key, (byte)vel };
            Vlq(l, len);
            return l.ToArray();
        }

        static byte[] ByteCmd(byte cmd, int v) => new[] { cmd, (byte)v };

        static byte[] WordCmd(byte cmd, int v) => new[] { cmd, (byte)v, (byte)(v >> 8) };

        static void Byte(List<byte> b, byte cmd, int v)
        {
            b.Add(cmd);
            b.Add((byte)v);
        }

        static void Word(List<byte> b, byte cmd, int v)
        {
            b.Add(cmd);
            b.Add((byte)v);
            b.Add((byte)(v >> 8));
        }

        static void Wait(List<byte> b, long ticks)
        {
            while (ticks > 0)
            {
                long n = Math.Min(ticks, 0x0FFFFFFF);
                b.Add(0x80);
                Vlq(b, n);
                ticks -= n;
            }
        }

        static void Vlq(List<byte> b, long value)
        {
            Span<byte> tmp = stackalloc byte[5];
            int n = 0;
            do
            {
                tmp[n++] = (byte)(value & 0x7F);
                value >>= 7;
            }
            while (value != 0 && n < 5);
            for (int i = n - 1; i >= 0; i--)
                b.Add((byte)(tmp[i] | (i > 0 ? 0x80 : 0)));
        }

        static void Add24(List<byte> b, int v)
        {
            b.Add((byte)v);
            b.Add((byte)(v >> 8));
            b.Add((byte)(v >> 16));
        }
    }
}
