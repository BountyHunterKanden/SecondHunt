using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using MphRecomp.MusicMaker;
using NCSF123;
using NCSFCommon.NC;
using NCSFPlayer;

namespace MphRead
{
    // Music maker checks (docs/MUSIC_MAKER.md). "-musicmakertest md5" renders the game's own songs through the normal
    // NcsfPlay path and prints an md5 per song and mode: run it before and after any NcsfPlay change and the lists must
    // match, so the maker's engine additions can't change how vanilla music sounds.
    internal static class MusicMakerTest
    {
        public static void Run(string[] args)
        {
            if (!ToolPaths.UseDesktopExtraction()) return;
            string what = args.Length > 1 ? args[1] : "md5";
            if (what == "md5") Md5(args);
            else if (what == "list") List();
            else if (what == "samples") Samples(args.Length > 2 ? args[2] : "");
            else if (what == "dumpwav" && args.Length > 4 && args[2] == "all")
            {
                foreach (var b in MphRecomp.MusicMaker.MakerLibrary.Shared().Banks)
                    foreach (var p in b.Programs) DumpWav(b.Symbol, p.Number, Path.Combine(args[4], b.Symbol));
            }
            else if (what == "dumpwav" && args.Length > 4) DumpWav(args[2], int.Parse(args[3]), args[4]);
            else if (what == "slice" && args.Length > 4) Slices(args[2], int.Parse(args[3]), int.Parse(args[4]));
            else if (what == "check") Check(args);
            else Console.WriteLine($"  unknown check '{what}'");
        }

        // the maker's own checks; exit code 1 on any FAIL
        static void Check(string[] args)
        {
            string outDir = args.Length > 2 ? args[2] : Path.GetTempPath();
            var lib = MakerLibrary.Shared();
            int fails = 0;
            void Report(bool ok, string what)
            {
                Console.WriteLine($"  {(ok ? "PASS" : "FAIL")} {what}");
                if (!ok) fails++;
            }

            // 1. lossless bank: every game song played on a combined bank (all its programs copied, samples renumbered into
            // one SWAR) renders byte-identical to the same song on its own bank + archives
            int same = 0, skipped = 0, total = 0;
            var seqs = lib.Sdat.INFOSection.SEQRecord.Entries.ToArray();
            var banks = lib.Sdat.INFOSection.BANKRecord.Entries.ToArray();
            foreach (var (_, entry) in seqs)
            {
                if (entry?.SSEQ is null || entry.Bank >= banks.Length || banks[entry.Bank].Entry?.SBNK is null) continue;
                var info = banks[entry.Bank].Entry!;
                string sym = info.OriginalFilename!;
                if (UsesRandom(entry.SSEQ.Data.Span)) { skipped++; continue; }
                total++;
                foreach (var interp in new[] { Interpolation.None, Interpolation.Sinc })
                {
                    var a = new Player { Bank = info.SBNK! };
                    for (int slot = 0; slot < 4; slot++)
                        if (lib.GetArchive(sym, slot) is { } arc) a.SetWaveArchive(slot, arc);
                    var builder = new BankBuilder(lib);
                    for (int prog = 0; prog < info.SBNK!.Entries.Length; prog++)
                    {
                        int got = info.SBNK.Entries[prog].Record == 0 ? builder.AddEmpty()
                            : builder.Add(new InstrumentRef { Kind = "rom", Bank = sym, Program = prog });
                        if (got != prog) Console.WriteLine($"      {sym} program {prog} landed at {got}");
                    }
                    builder.Finish();
                    var b = new Player { Bank = builder.Bank };
                    b.SetWaveArchive(0, builder.Samples);
                    string ha = PlayerMd5(a, entry.SSEQ, interp, 6), hb = PlayerMd5(b, entry.SSEQ, interp, 6);
                    if (ha == hb) same++;
                    else Console.WriteLine($"      differs: {entry.OriginalFilename} ({interp}) {ha} vs {hb}");
                }
            }
            Report(same == total * 2, $"combined bank lossless: {same}/{total * 2} song renders identical ({skipped} songs with random commands skipped)");

            // 2. the demo song: compiles, plays every track, stays in range, JSON round trip
            var demo = MakerTemplates.Demo(lib);
            string json = demo.ToJson();
            Report(MakerSong.FromJson(json).ToJson() == json, "song JSON round trip");
            var r = new MakerRenderer(lib, MakerTemplates.Demo(lib));
            Report(r.Programs.All(p => p >= 0), $"demo instruments all found ({string.Join(",", r.Programs)})");
            int tenth = r.SampleRate / 10;
            var buf = new float[tenth * 2];
            double sumSq = 0;
            float peak = 0;
            bool nan = false;
            int maxVoices = 0;
            var trackPeak = new float[16];
            int seconds = 16;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            for (int part = 0; part < seconds * 10; part++)
            {
                int n = r.Render(buf);
                maxVoices = Math.Max(maxVoices, r.Voices);
                float[] pk = r.TakePeaks();
                for (int i = 0; i < 16; i++) trackPeak[i] = Math.Max(trackPeak[i], pk[i]);
                for (int i = 0; i < n * 2; i++)
                {
                    if (float.IsNaN(buf[i])) nan = true;
                    sumSq += buf[i] * buf[i];
                    peak = Math.Max(peak, Math.Abs(buf[i]));
                }
            }
            double secs = sw.Elapsed.TotalSeconds;
            double rms = Math.Sqrt(sumSq / (seconds * r.SampleRate * 2.0));
            Report(!nan && peak <= 1f && rms > 0.01, $"demo render: rms {20 * Math.Log10(rms):F1} dBFS, peak {peak:F3}, no NaN");
            for (int i = 0; i < demo.Tracks.Count; i++)
                Report(trackPeak[i] > 0.001f, $"track '{demo.Tracks[i].Name}' sounds (peak {trackPeak[i]:F3})");
            Report(maxVoices <= 16, $"voices at most {maxVoices} of 16 (compiler's estimate {r.Compiled.MaxVoices})");
            Report(secs < seconds * 0.5, $"speed: {seconds} s of HQ + effects in {secs:F2} s ({seconds / secs:F0}x real time)");
            Report(r.Ticks > demo.LoopEnd, $"loop: {r.Ticks} ticks played past the loop end {demo.LoopEnd}, song tick {r.SongTick}");

            // 3. a non-looping song finishes (end + 4 s of tails)
            var once = MakerTemplates.Demo(lib);
            once.Loop = false;
            var ro = new MakerRenderer(lib, once);
            long frames = 0;
            var chunk = new float[4800 * 2];
            while (!ro.Finished && frames < ro.SampleRate * 60L)
                frames += ro.Render(chunk);
            double expect = (double)once.EndTick / MakerSong.TicksPerBeat * 60 / once.Tempo + 4;
            Report(ro.Finished && Math.Abs(frames / (double)ro.SampleRate - expect) < 0.5,
                $"no-loop song ends after {frames / (double)ro.SampleRate:F2} s (expected ~{expect:F2} s incl. 4 s tail)");

            // 3b. playing from the middle (the studio's play-from-here and restart-on-edit): it sounds like the song does at
            // that point, not a pile-up of every skipped note starting at once
            foreach (long at in new long[] { 199, 384, 560 })
            {
                var full = new MakerRenderer(lib, MakerTemplates.Demo(lib));
                var c1 = new float[480 * 2];
                while (full.Ticks < at) full.Render(c1);
                full.TakePeaks();
                var c2 = new float[4800 * 2];
                full.Render(c2);
                float fullPeak = full.TakePeaks()[16..].Max();
                var skip = new MakerRenderer(lib, MakerTemplates.Demo(lib));
                skip.SkipTo(at);
                skip.Render(c2);
                float skipPeak = skip.TakePeaks()[16..].Max();
                Report(skipPeak <= fullPeak * 1.3f + 0.02f && skip.Voices <= full.Voices + 3,
                    $"play from tick {at}: first 0.1 s peak {skipPeak:F3} vs {fullPeak:F3} playing through, voices {skip.Voices} vs {full.Voices}");
            }

            // 3c. an instrument this import doesn't have (a song from another revision): that track is silent, the rest plays
            var missing = MakerTemplates.Demo(lib);
            missing.Tracks[0].Instrument = new InstrumentRef { Kind = "rom", Bank = "BANK_NOT_THERE", Program = 3 };
            missing.Tracks[1].Instrument = new InstrumentRef { Kind = "rom", Bank = "BANK_GUMBO", Program = 999 };
            var rm = new MakerRenderer(lib, missing);
            var cm = new float[48000 * 2];
            rm.Render(cm);
            float[] pm = rm.TakePeaks();
            Report(rm.Programs[0] < 0 && rm.Programs[1] < 0 && pm[0] == 0 && pm[1] == 0 && pm[2] > 0.001f,
                $"missing instruments: those tracks silent (programs {rm.Programs[0]}, {rm.Programs[1]}), the pad still plays ({pm[2]:F3})");

            // 3d. a held note running into the end of a non-looping song lets go there (it froze and held before 11-27, as
            // the player stopped ticking after its last lane ended), and the studio's playhead rolls on into the silence
            // compared with the same note let go a bar before the end (an ordinary release mid-song)
            foreach (bool mono in new[] { false, true })
            {
                (float Before, float After, int Voices, long Rolled, bool Finished) Held(int endBar)
                {
                    var held = MakerTemplates.Empty();
                    held.Loop = false;
                    held.Tracks.Clear();
                    long bar = held.TicksPerBar;
                    var pulse = new MakerTrack { Name = "Held", Mono = mono, Instrument = new InstrumentRef { Kind = "square", Duty = 4 } };
                    var hc = new MakerClip { Name = "Held", Start = (endBar - 1) * bar, Length = bar };
                    hc.Notes.Add(new MakerNote { Tick = 0, Length = bar, Key = 60, Velocity = 110 });
                    pulse.Clips.Add(hc);
                    held.Tracks.Add(pulse);
                    var rh = new MakerRenderer(lib, held) { KeepRolling = true };
                    long noteEnd = endBar * bar;
                    var ch = new float[480 * 2];
                    float before = 0, after = 0;
                    while (rh.SongTick < noteEnd - MakerSong.TicksPerBeat / 2) { rh.Render(ch); before = Math.Max(before, rh.TakePeaks()[16]); }
                    while (rh.SongTick < noteEnd + MakerSong.TicksPerBeat) rh.Render(ch);
                    rh.TakePeaks();
                    for (int i = 0; i < 10; i++) { rh.Render(ch); after = Math.Max(after, rh.TakePeaks()[16]); }
                    for (int i = 0; i < 200; i++) rh.Render(ch); // 2 s on
                    return (before, after, rh.Voices, rh.SongTick - noteEnd, rh.Finished);
                }
                var atEnd = Held(8);   // the song's end (Empty: 8 bars)
                var mid = Held(7);     // a bar before it
                Report(atEnd.Before > 0.01f && Math.Abs(atEnd.After - mid.After) <= 0.1f * mid.After + 1e-5f && atEnd.Voices == 0
                        && !atEnd.Finished && atEnd.Rolled > 2 * MakerSong.TicksPerBeat,
                    $"{(mono ? "mono" : "poly")} note held to the song end lets go like mid-song: peak {atEnd.Before:F3} before,"
                    + $" a beat after {atEnd.After:F5} vs {mid.After:F5} mid-song, {atEnd.Voices} voices 2 s on;"
                    + $" playhead rolls {atEnd.Rolled} ticks past the end");
            }

            // 3e. slices (docs/MUSIC_MAKER.md "Slices"): BANK_RESULTS 04's low sample is a trumpet phrase; its first note (D5)
            // is found and is clean, the slurred D5->G4 in the next sample is not; a slice of the D5 plays on pitch at other
            // keys, holds as long as the key is held (the note itself is 1.4 s), lets go, and survives a save
            if (MakerSlice.Source(lib, "BANK_RESULTS", 4, 36) is { } rs && MakerSlice.Source(lib, "BANK_RESULTS", 4, 37) is { } rs2)
            {
                var found = MakerSlice.FindNotes(rs.Wave);
                double rate0 = rs.Wave.SampleRate;
                var d5 = found.FirstOrDefault();
                Report(d5 is not null && d5.Key == 74 && d5.Clean && d5.Start < rate0 * 0.05 && d5.LoopStart >= 0,
                    $"slice notes: {found.Count} in Results 04 low; first {(d5 is null ? "none" : $"{MakerLibrary.Note(d5.Key)} {d5.Cents:+0;-0} c at {d5.Start / rate0:0.000}-{d5.End / rate0:0.000} s, {(d5.Clean ? "clean" : d5.Why)}, loop {d5.LoopStart / rate0:0.000}-{d5.LoopEnd / rate0:0.000} s")}");
                var found2 = MakerSlice.FindNotes(rs2.Wave);
                double rate2 = rs2.Wave.SampleRate;
                var slur = found2.Where(n => n.End > rate2 * 0.95 && n.Start < rate2 * 1.4).ToList();
                Report(slur.Count > 0 && slur.All(n => !n.Clean),
                    $"slurred D5->G4 (Results 04, key 37, 0.95-1.4 s) flagged: {string.Join(", ", slur.Select(n => $"{MakerLibrary.Note(n.Key)} {(n.Clean ? "CLEAN" : n.Why)}"))}");
                if (d5 is not null)
                {
                    var spec = new SliceSpec { SourceKey = 36, Start = d5.Start, End = d5.LoopEnd, LoopStart = d5.LoopStart, RootKey = d5.Key, Tune = -(int)Math.Round(d5.Cents), Name = "check" };
                    var inst = new InstrumentRef { Kind = "slice", Bank = "BANK_RESULTS", Program = 4, Slice = spec };
                    foreach (int key in new[] { 62, 74, 86 })
                    {
                        var song1 = MakerTemplates.Empty();
                        song1.Loop = false;
                        song1.Tempo = 120;
                        song1.Master.Quality = "hq";
                        song1.Tracks.Clear();
                        var tr = new MakerTrack { Name = "Slice", Instrument = inst };
                        var cl = new MakerClip { Start = 0, Length = 6 * MakerSong.TicksPerBeat };
                        cl.Notes.Add(new MakerNote { Tick = 0, Length = 6 * MakerSong.TicksPerBeat, Key = key, Velocity = 110 }); // 3 s
                        tr.Clips.Add(cl);
                        song1.Tracks.Add(tr);
                        song1.Returns.Clear();
                        var r1 = new MakerRenderer(lib, song1);
                        int sr = r1.SampleRate;
                        var st = new float[sr * 9 / 2 * 2];
                        int got = r1.Render(st);
                        var mono1 = new float[got];
                        for (int i = 0; i < got; i++) mono1[i] = (st[2 * i] + st[2 * i + 1]) * 0.5f;
                        double Rms(double a, double b)
                        {
                            int i0 = (int)(a * sr), i1 = Math.Min(got, (int)(b * sr));
                            double e = 0;
                            for (int i = i0; i < i1; i++) e += mono1[i] * mono1[i];
                            return i1 > i0 ? Math.Sqrt(e / (i1 - i0)) : 0;
                        }
                        double pitch = MakerSlice.MedianKey(mono1.AsSpan(sr, sr * 3 / 2), sr);
                        double sEarly = Rms(0.4, 0.9), sLate = Rms(2.4, 2.9), gone = Rms(4.2, 4.5);
                        // the level wobble while held, against the source note's own wobble over its loop (a brass note
                        // swells by itself; a bad loop seam adds jumps on top), windows matched to the playback speed
                        double lo = double.MaxValue, hi = 0;
                        for (double t = 0.5; t < 2.9; t += 0.02) { double v = Rms(t, t + 0.02); lo = Math.Min(lo, v); hi = Math.Max(hi, v); }
                        double swing = 20 * Math.Log10(hi / Math.Max(lo, 1e-9));
                        var srcData = rs.Wave.Data;
                        int win = Math.Max(16, (int)(0.02 * rate0 * Math.Pow(2, (key - d5.Key) / 12.0)));
                        double slo = double.MaxValue, shi = 0;
                        for (int i = d5.LoopStart; i + win <= d5.LoopEnd; i += win / 2)
                        {
                            double e = 0;
                            for (int j = 0; j < win; j++) e += srcData[i + j] * srcData[i + j];
                            double v = Math.Sqrt(e / win);
                            slo = Math.Min(slo, v); shi = Math.Max(shi, v);
                        }
                        double srcSwing = 20 * Math.Log10(shi / Math.Max(slo, 1e-9));
                        Report(Math.Abs(pitch - key) * 100 <= 15 && sLate > 0.5 * sEarly && gone < 0.05 * sEarly && swing <= srcSwing + 3,
                            $"slice of D5 at {MakerLibrary.Note(key)}: pitch {(pitch - key) * 100:+0.0;-0.0;0} c off, held level {sLate / sEarly:0.00} of the start at 2.4-2.9 s,"
                            + $" level swing while held {swing:0.0} dB (the note's own {srcSwing:0.0} dB), {gone / sEarly:0.000} 1.2 s after the key is let go"
                            + $" (source release {rs.Part.ReleaseRate})");
                    }
                    // a WAV to listen to: a melody on the slice, short and long notes (held ones run past the note's 1.4 s)
                    var tune = MakerTemplates.Empty();
                    tune.Loop = false;
                    tune.Tempo = 100;
                    tune.Tracks.Clear();
                    var tt = new MakerTrack { Name = "Trumpet slice", Instrument = inst, ReverbSend = 0.25 };
                    var tcl = new MakerClip { Start = 0, Length = 8 * tune.TicksPerBar };
                    int tk = 0;
                    foreach (var (k, beats) in new[] { (62, 1.0), (66, 1.0), (69, 1.0), (74, 5.0), (72, 0.5), (71, 0.5), (69, 1.0), (67, 2.0), (66, 0.5), (64, 0.5), (62, 6.0) })
                    {
                        int len = (int)(beats * MakerSong.TicksPerBeat);
                        tcl.Notes.Add(new MakerNote { Tick = tk, Length = len - 4, Key = k, Velocity = 105 });
                        tk += len;
                    }
                    tt.Clips.Add(tcl);
                    tune.Tracks.Add(tt);
                    Directory.CreateDirectory(outDir);
                    string sliceWav = Path.Combine(outDir, "music_maker_slice.wav");
                    File.WriteAllBytes(sliceWav, MakerExport.RenderWav(lib, tune, loops: 1));
                    Console.WriteLine($"  wrote {sliceWav}");

                    var round = new MakerSong();
                    round.Tracks.Add(new MakerTrack { Instrument = inst });
                    var back = MakerSong.FromJson(round.ToJson());
                    Report(back.Tracks[0].Instrument.Key == inst.Key && back.Tracks[0].Instrument.Slice?.Name == "check",
                        $"slice saves and loads as numbers: {back.Tracks[0].Instrument.Key}");
                }
            }
            else Report(false, "slices: BANK_RESULTS 04 not in this import");

            // 4. effects: the delay's first repeat lands DelayBeats later; the reverb rings and dies away
            var delay = new DelayFx(48000);
            delay.Set(0.5, 0.5, 20000, false, 120);
            int firstEcho = -1;
            for (int i = 0; i < 48000; i++)
            {
                delay.Process(i == 0 ? 1 : 0, i == 0 ? 1 : 0, out float dl, out _);
                if (firstEcho < 0 && dl > 0.5f) firstEcho = i;
            }
            Report(Math.Abs(firstEcho - 12000) <= 2, $"delay 1/2 beat at 120 BPM repeats at sample {firstEcho} (expect 12000)");
            var rev = new ReverbFx(48000);
            rev.Set(1, 0.45, 1, 0, 0);
            double early = 0, late = 0;
            bool revNan = false;
            for (int i = 0; i < 48000 * 12; i++)
            {
                rev.Process(i == 0 ? 1 : 0, i == 0 ? 1 : 0, out float rl, out float rr);
                if (float.IsNaN(rl) || float.IsNaN(rr)) revNan = true;
                if (i < 24000) early += rl * rl;
                else if (i >= 48000 * 11) late += rl * rl;
            }
            Report(!revNan && early > 0 && late < early * 1e-4, $"reverb (largest room) rings then decays: late/early energy {late / Math.Max(early, 1e-30):E1}");

            // 4b. return tracks + mixer automation (docs/MUSIC_MAKER.md "Return tracks", "Mixer automation")
            ReturnChecks(lib, Report);

            // 4c. loop-slice kits (docs/MUSIC_MAKER.md "Loop slices")
            LoopSliceChecks(lib, Report);

            // 4d. track effect chains and return solo (docs/MUSIC_MAKER.md "Track effects", "Return solo")
            TrackFxChecks(lib, Report);

            // 5. a WAV to listen to
            Directory.CreateDirectory(outDir);
            string wav = Path.Combine(outDir, "music_maker_demo.wav");
            File.WriteAllBytes(wav, MakerExport.RenderWav(lib, MakerTemplates.Demo(lib), loops: 2));
            Console.WriteLine($"  wrote {wav}");
            Console.WriteLine(fails == 0 ? "  MUSICMAKER CHECK PASS" : $"  MUSICMAKER CHECK FAIL ({fails})");
            Environment.ExitCode = fails == 0 ? 0 : 1;
        }

        // "drum kits" that are one loop cut into equal pieces: found (and only those), their grid read from the game's own
        // song, and the pieces laid out in key order at that tempo play as one unbroken loop (gaps at another tempo)
        static void LoopSliceChecks(MakerLibrary lib, Action<bool, string> report)
        {
            var all = lib.Banks.SelectMany(b => b.Programs.Select(p => (b, p))).ToList();
            var loops = all.Where(x => x.p.Loop is not null).ToList();
            foreach (var (b, p) in loops)
                Console.WriteLine($"    {b.Symbol} {p.Number}: {p.Name}; {p.Loop!.SliceSeconds * 1000:F0} ms pieces, grid {(p.Loop.FromSong ? "from the game's song" : "guessed")}");
            int kits = all.Count(x => x.p.Kind == "drums");
            report(loops.Count == 5 && kits == 30, $"loop slices: {loops.Count} kits found (expect 5), {kits} real drum kits left (expect 30)");
            var esc = loops.Where(x => x.b.Symbol == "BANK_OREGANO").Select(x => x.p).ToList();
            report(esc.Count == 2 && esc.All(p => p.Loop is { Count: 16, StepTicks: 24, Tempo: 128, FromSong: true }),
                $"Escape 01/02: 16 pieces on 1/8 notes at 128 BPM, from SEQ_OREGANO ({string.Join("; ", esc.Select(p => p.Name))})");
            if (esc.Count == 0) return;

            // count 2 ms windows of silence while the pieces play, at the loop's own tempo and at 100 BPM
            int Gaps(int tempo, out double seconds)
            {
                var p = esc[0];
                var song = new MakerSong { Title = "loop check", Tempo = tempo, Loop = false, LoopEnd = 2 * 384 };
                song.Returns.Clear();
                var t = new MakerTrack { Name = "loop", Instrument = new InstrumentRef { Kind = "rom", Bank = "BANK_OREGANO", Program = p.Number } };
                var clip = new MakerClip { Start = 0, Length = 384 };
                for (int i = 0; i < 16; i++) clip.Notes.Add(new MakerNote { Tick = i * 24, Length = 24, Key = p.LowKey + i, Velocity = 127 });
                t.Clips.Add(clip);
                song.Tracks.Add(t);
                var r = new MakerRenderer(lib, song);
                var buf = new float[r.SampleRate * 2 * 5];
                int n = r.Render(buf);
                int first = 0;
                while (first < n && Math.Abs(buf[2 * first]) + Math.Abs(buf[2 * first + 1]) < 1e-3f) first++;
                // "silent" = 50 dB under the loop's peak: the master DC filter leaves a faint tail in a real gap, so not 0
                int span = (int)(15.5 * 24 * 60.0 / (tempo * 48.0) * r.SampleRate), w = r.SampleRate / 500, gaps = 0;
                int end = Math.Min(n, first + span);
                float peak = 0;
                for (int k = first; k < end; k++) peak = Math.Max(peak, Math.Abs(buf[2 * k]) + Math.Abs(buf[2 * k + 1]));
                for (int s = first; s + w <= end; s += w)
                {
                    float m = 0;
                    for (int k = s; k < s + w; k++) m = Math.Max(m, Math.Abs(buf[2 * k]) + Math.Abs(buf[2 * k + 1]));
                    if (m < peak * 0.003f) gaps++;
                }
                seconds = span / (double)r.SampleRate;
                return gaps;
            }
            int at128 = Gaps(128, out double s128), at100 = Gaps(100, out double s100);
            // 100 BPM: a 300 ms step for a 235 ms piece, about 15 gaps of 65 ms
            report(at128 == 0 && at100 > 200, $"Escape loop laid out in order: {at128} silent 2 ms windows in {s128:F2} s at 128 BPM (expect 0), {at100} at 100 BPM (gaps expected, ~15 x 65 ms)");
        }

        // a track's own effects (after its EQ, before its fader and sends) and Ableton's return solo: the tracks' own sound
        // goes, their sends keep feeding the soloed returns
        static void TrackFxChecks(MakerLibrary lib, Action<bool, string> report)
        {
            const int beat = MakerSong.TicksPerBeat;
            // one PSG note of `beats` beats on track 0, its send A at `send`; returns A (delay) and B (reverb), no limiter
            MakerSong Song(double beats, double send)
            {
                var song = MakerTemplates.Empty();
                song.Loop = false;
                song.Tempo = 120;
                song.Master.Limiter = false;
                var t = song.Tracks[0];
                t.Instrument = new InstrumentRef { Kind = "square", Duty = 4 };
                t.Clips.Clear();
                var c = new MakerClip { Start = 0, Length = 8 * beat };
                c.Notes.Add(new MakerNote { Tick = 0, Length = (int)(beats * beat), Key = 69, Velocity = 110 });
                t.Clips.Add(c);
                song.Returns.Clear();
                song.Returns.Add(new MakerReturn { Name = "Delay", Devices = { new MakerDevice { Type = "delay" } } });
                song.Returns.Add(new MakerReturn { Name = "Reverb", Devices = { new MakerDevice { Type = "reverb" } } });
                song.Normalize();
                t.Sends[0] = send;
                return song;
            }
            float[] Render(MakerSong song, double seconds)
            {
                var r = new MakerRenderer(lib, song);
                var buf = new float[(int)(r.SampleRate * seconds) * 2];
                r.Render(buf);
                return buf;
            }
            int Rate(MakerSong song) => song.Master.Hq ? 48000 : 32728;
            double Rms(float[] b, int sr, double a, double z)
            {
                int i0 = (int)(a * sr), i1 = Math.Min(b.Length / 2, (int)(z * sr));
                double e = 0;
                for (int i = i0; i < i1; i++) e += b[2 * i] * b[2 * i] + b[2 * i + 1] * b[2 * i + 1];
                return Math.Sqrt(e / Math.Max(1, 2 * (i1 - i0)));
            }
            double MaxDiff(float[] a, float[] b)
            {
                double m = 0;
                for (int i = 0; i < Math.Min(a.Length, b.Length); i++) m = Math.Max(m, Math.Abs(a[i] - b[i]));
                return m;
            }
            string Db(double v) => $"{20 * Math.Log10(Math.Max(v, 1e-12)):0.0} dB";

            // an empty chain, a device switched off and a filter at 0% wet all leave the sound exactly as it was
            var plain = Render(Song(4, 0), 2.5);
            var off = Song(4, 0);
            off.Tracks[0].Devices.Add(new MakerDevice { Type = "reverb", On = false });
            var dryFilter = Song(4, 0);
            dryFilter.Tracks[0].Devices.Add(new MakerDevice { Type = "filter", Params = { ["mix"] = 0 } });
            double dOff = MaxDiff(plain, Render(off, 2.5)), dDry = MaxDiff(plain, Render(dryFilter, 2.5));
            report(dOff == 0 && dDry < 1e-6, $"track effects: a switched-off reverb changes nothing ({dOff:E1}), a 0% wet filter changes nothing ({dDry:E1})");

            // a low-pass on the track takes the square wave's edges off (the sample-to-sample change's energy drops)
            var lp = Song(4, 0);
            lp.Tracks[0].Devices.Add(new MakerDevice { Type = "filter", Params = { ["cutoffHz"] = 300 } });
            var lpBuf = Render(lp, 2.5);
            double Edge(float[] b) { double e = 0; for (int i = 2; i < b.Length; i += 2) { double d = b[i] - b[i - 2]; e += d * d; } return e; }
            double edgeRatio = Edge(lpBuf) / Math.Max(Edge(plain), 1e-12);
            report(edgeRatio < 0.3 && Rms(lpBuf, Rate(lp), 0.2, 1.5) > 1e-3, $"a 300 Hz low-pass on the track: edges at {edgeRatio:P0} of the plain note, still sounding");

            // a delay on the track rings on after a short note (the track isn't skipped once its notes have stopped)
            var echo = Song(0.5, 0);
            echo.Tracks[0].Devices.Add(new MakerDevice { Type = "delay", Params = { ["beats"] = 0.5, ["feedback"] = 0.5, ["mix"] = 0.5 } });
            var echoBuf = Render(echo, 3);
            var shortBuf = Render(Song(0.5, 0), 3);
            double tailFx = Rms(echoBuf, Rate(echo), 1.0, 1.6), tailPlain = Rms(shortBuf, Rate(echo), 1.0, 1.6);
            report(tailFx > 1e-3 && tailFx > 30 * tailPlain, $"a delay on the track rings on after a quarter note: {Db(tailFx)} at 1.0-1.6 s against {Db(tailPlain)} without it");

            // a track device's knob lane: a cutoff swept 200 Hz -> 18 kHz over 4 s is near 1.9 kHz half way (log)
            var sweep = Song(8, 0);
            sweep.Tracks[0].Devices.Add(new MakerDevice { Type = "filter" });
            sweep.Tracks[0].Automation.Mix["dev:0:cutoffHz"] = new() { new AutoPoint { Tick = 0, Value = 200 }, new AutoPoint { Tick = 8 * beat, Value = 18000 } };
            sweep.Normalize();
            var rs = new MakerRenderer(lib, sweep);
            rs.Render(new float[rs.SampleRate * 2 * 2]);
            double cut = sweep.Tracks[0].Devices[0].Get("cutoffHz"), expect = 200 * Math.Sqrt(90);
            report(Math.Abs(cut / expect - 1) < 0.03, $"track filter cutoff lane at 2 s of 4: {cut:0} Hz (expect ~{expect:0})");

            // return solo: without a limiter the mix is linear, so soloing A leaves exactly A's echoes (both - no send)
            var both = Render(Song(1, 1), 3);
            var noSend = Render(Song(1, 0), 3);
            var wetOnly = new float[both.Length];
            for (int i = 0; i < both.Length; i++) wetOnly[i] = both[i] - noSend[i];
            var soloA = Song(1, 1);
            soloA.Returns[0].Solo = true;
            var soloABuf = Render(soloA, 3);
            double dSolo = MaxDiff(soloABuf, wetOnly), wetLevel = Rms(wetOnly, Rate(soloA), 0.5, 2.5);
            report(dSolo < 1e-4 && wetLevel > 1e-3, $"solo return A: the track's own sound goes, its send keeps feeding A (off by {dSolo:E1} from the echoes alone, {Db(wetLevel)})");
            var soloB = Song(1, 1);
            soloB.Returns[1].Solo = true;
            double bLevel = Rms(Render(soloB, 3), Rate(soloB), 0, 3);
            var soloAB = Song(1, 1);
            soloAB.Returns[0].Solo = soloAB.Returns[1].Solo = true;
            double dAB = MaxDiff(Render(soloAB, 3), wetOnly);
            report(bLevel < 1e-6 && dAB < 1e-4, $"solo return B (nothing sent to it): silent ({Db(bLevel)}); A and B soloed together: A's echoes again (off by {dAB:E1})");
            var soloT = Song(1, 1);
            soloT.Returns[0].Solo = true;
            soloT.Tracks[0].Solo = true;
            double dT = MaxDiff(Render(soloT, 3), both);
            report(dT < 1e-6, $"a soloed track with a soloed return: both heard, as with no solo at all (off by {dT:E1})");

            var rt = MakerSong.FromJson(soloT.ToJson());
            var withFx = MakerSong.FromJson(sweep.ToJson());
            report(rt.Returns[0].Solo && !rt.Returns[1].Solo && withFx.Tracks[0].Devices.Count == 1 && withFx.Tracks[0].Automation.Mix.ContainsKey("dev:0:cutoffHz")
                && MakerSong.FromJson("{\"version\":2,\"tracks\":[{\"name\":\"T\"}]}").Tracks[0].Devices.Count == 0,
                "return solo, track effects and their lanes survive a JSON round trip; an older song's tracks have no effects");

            // speed: 16 tracks of held notes for 10 s, with no effects, a reverb on one return, and a reverb on every track
            double Speed(Action<MakerSong> setup, out double seconds)
            {
                var song = Song(20, 0);
                for (int i = 1; i < 16; i++)
                {
                    var t = MakerSong.FromJson(song.ToJson()).Tracks[0];
                    t.Name = $"T{i}";
                    t.Clips[0].Notes[0].Key = 48 + i;
                    song.Tracks.Add(t);
                }
                foreach (var t in song.Tracks) t.Instrument = new InstrumentRef { Kind = "square", Duty = 4 };
                setup(song);
                song.Normalize();
                var r = new MakerRenderer(lib, song);
                var buf = new float[r.SampleRate * 2];
                r.Render(buf); // warm up
                var sw = System.Diagnostics.Stopwatch.StartNew();
                for (int s = 0; s < 10; s++) r.Render(buf);
                seconds = sw.Elapsed.TotalSeconds;
                return 10 / seconds;
            }
            double xNone = Speed(_ => { }, out double tNone);
            double xRet = Speed(s => { foreach (var t in s.Tracks) t.Sends[1] = 0.3; }, out double tRet);
            double xAll = Speed(s => { foreach (var t in s.Tracks) t.Devices.Add(new MakerDevice { Type = "reverb", Params = { ["mix"] = 0.3 } }); }, out double tAll);
            Console.WriteLine($"    speed (PC, 16 tracks, 10 s of song): no effects {tNone * 1000:0} ms ({xNone:0}x real time), one reverb return {tRet * 1000:0} ms ({xRet:0}x), a reverb on all 16 tracks {tAll * 1000:0} ms ({xAll:0}x)");
            report(xAll > 2, $"16 track reverbs still render faster than real time on this PC ({xAll:0.0}x)");
        }

        static void ReturnChecks(MakerLibrary lib, Action<bool, string> report)
        {
            // a version 1 song's fixed effects become return tracks A-C with the same settings and levels
            string v1 = "{\"version\":1,\"tempo\":120,\"master\":{\"reverbReturn\":0.5,\"reverbSize\":0.9,\"delayReturn\":0.5,\"delayToReverb\":0.25,\"delayBeats\":0.5,\"chorusReturn\":0.8},"
                + "\"tracks\":[{\"name\":\"T\",\"reverbSend\":0.3,\"delaySend\":0.2,\"chorusSend\":0.1}]}";
            var old = MakerSong.FromJson(v1);
            string back = old.ToJson();
            report(old.Version == 2 && old.Returns.Count == 3 && old.Returns[0].Name == "Reverb" && Math.Abs(old.Returns[0].VolumeDb + 6.02) < 0.05
                && old.Returns[0].Devices[0].Get("size") == 0.9 && old.Returns[1].Devices[0].Get("beats") == 0.5 && Math.Abs(old.Returns[1].Send(0) - 0.5) < 1e-9
                && old.Tracks[0].Sends.SequenceEqual(new[] { 0.3, 0.2, 0.1 }) && !back.Contains("reverbSend") && !back.Contains("reverbReturn"),
                $"version 1 song -> returns {string.Join("/", old.Returns.Select(r => $"{r.Name} {r.VolumeDb:0.0} dB"))}, sends {string.Join(",", old.Tracks[0].Sends)}, delay->reverb {old.Returns[1].Send(0):0.00}, no old fields written");
            // the first songs had no "version" field at all: their old master fields mark them as version 1
            var noVer = MakerSong.FromJson(v1.Replace("\"version\":1,", ""));
            report(noVer.Version == 2 && noVer.Returns.Count == 3 && noVer.Returns[0].Devices[0].Get("size") == 0.9 && noVer.Tracks[0].Sends.SequenceEqual(new[] { 0.3, 0.2, 0.1 }),
                $"a song without \"version\" (the first saves) migrates the same way: {string.Join("/", noVer.Returns.Select(r => r.Name))}, sends {string.Join(",", noVer.Tracks[0].Sends)}");

            // sends in a loop are dropped; the buses run senders first
            var loopSong = new MakerSong();
            loopSong.Returns[0].Sends[1] = 0.5; // A -> B
            loopSong.Returns[1].Sends[0] = 0.5; // B -> A (version 1's delay->reverb is already this one)
            loopSong.Returns[2].Sends[2] = 1;   // C -> C
            loopSong.Normalize();
            int[] order = MakerReturn.Order(loopSong.Returns);
            report(loopSong.Returns[0].Send(1) == 0.5 && loopSong.Returns[1].Send(0) == 0 && loopSong.Returns[2].Send(2) == 0 && Array.IndexOf(order, 0) < Array.IndexOf(order, 1),
                $"return loops broken: A->B kept, B->A and C->C dropped, order {string.Join(",", order.Select(MixParams.Letter))}");

            // one held PSG note, 4 s; the reverb send automated from 0 to 1: the wet part (the difference against no
            // sends) grows across the note
            MakerSong Held(bool sends)
            {
                var song = MakerTemplates.Empty();
                song.Loop = false;
                song.Tempo = 120;
                var t = song.Tracks[0];
                t.Instrument = new InstrumentRef { Kind = "square", Duty = 4 };
                t.Clips.Clear();
                var c = new MakerClip { Start = 0, Length = 8 * MakerSong.TicksPerBeat };
                c.Notes.Add(new MakerNote { Tick = 0, Length = 8 * MakerSong.TicksPerBeat, Key = 69, Velocity = 110 });
                t.Clips.Add(c);
                song.Returns.RemoveRange(1, 2);
                song.Returns[0].VolumeDb = 0;
                if (sends)
                    t.Automation.Mix["send:0"] = new() { new AutoPoint { Tick = 0, Value = 0 }, new AutoPoint { Tick = 8 * MakerSong.TicksPerBeat, Value = 1 } };
                song.Normalize();
                return song;
            }
            float[] Render(MakerSong song, int seconds, out MakerRenderer r)
            {
                r = new MakerRenderer(lib, song);
                var buf = new float[r.SampleRate * seconds * 2];
                r.Render(buf);
                return buf;
            }
            var wet = Render(Held(true), 4, out var rw);
            var dry = Render(Held(false), 4, out _);
            double Energy(double a, double b)
            {
                int sr = rw.SampleRate, i0 = (int)(a * sr), i1 = (int)(b * sr);
                double e = 0;
                for (int i = i0; i < i1; i++) { double d = wet[2 * i] - dry[2 * i]; e += d * d; }
                return Math.Sqrt(e / Math.Max(1, i1 - i0));
            }
            double e1 = Energy(0.2, 0.7), e2 = Energy(3.2, 3.7);
            report(e2 > 4 * e1 && e2 > 1e-4, $"reverb send automated 0 -> 1: wet level {20 * Math.Log10(Math.Max(e1, 1e-12)):0.0} dBFS early, {20 * Math.Log10(e2):0.0} dBFS late");

            // a device knob lane, log-scaled (Hz): a filter cutoff swept 200 Hz -> 18 kHz is near 1.9 kHz half way
            var fs = Held(false);
            fs.Returns[0].Devices.Add(new MakerDevice { Type = "filter" });
            fs.Returns[0].Automation["dev:1:cutoffHz"] = new() { new AutoPoint { Tick = 0, Value = 200 }, new AutoPoint { Tick = 8 * MakerSong.TicksPerBeat, Value = 18000 } };
            fs.Normalize();
            var rf = new MakerRenderer(lib, fs);
            rf.Render(new float[rf.SampleRate * 2 * 2]);
            double cut = fs.Returns[0].Devices[1].Get("cutoffHz"), expect = 200 * Math.Sqrt(90);
            report(Math.Abs(cut / expect - 1) < 0.03, $"filter cutoff lane at 2 s of 4: {cut:0} Hz (log sweep, expect ~{expect:0})");

            var rt = MakerSong.FromJson(fs.ToJson());
            report(rt.ToJson() == fs.ToJson() && rt.Returns[0].Devices.Count == 2 && rt.Returns[0].Automation.ContainsKey("dev:1:cutoffHz") && rt.Tracks[0].Sends.Count == 1,
                "returns, devices and mixer lanes survive a JSON round trip");
        }

        static bool UsesRandom(ReadOnlySpan<byte> data)
        {
            foreach (byte b in data)
                if (b is 0xA0 or 0xB6) return true;
            return false;
        }

        static string PlayerMd5(Player p, SSEQ sseq, Interpolation interp, int seconds)
        {
            const int rate = 32728;
            p.ChannelMask = 0xFFFF;
            p.SampleRate = rate;
            p.Interpolation = interp;
            p.Begin(sseq, Player.DecibelSquare(127));
            p.RunTick();
            double tick = (double)Player.TickSeconds * rate, phase = 0;
            using var h = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
            var frame = new byte[8];
            for (int i = 0; i < rate * seconds; i++)
            {
                var (l, r) = p.MixFrame(0);
                BitConverter.TryWriteBytes(frame.AsSpan(0, 4), l);
                BitConverter.TryWriteBytes(frame.AsSpan(4, 4), r);
                h.AppendData(frame);
                if (++phase >= tick)
                {
                    phase -= tick;
                    p.RunTick();
                }
            }
            return Convert.ToHexString(h.GetHashAndReset()).ToLowerInvariant()[..12];
        }

        static void List()
        {
            var lib = MphRecomp.MusicMaker.MakerLibrary.Shared();
            foreach (var b in lib.Banks)
            {
                Console.WriteLine($"  [{b.Index}] {b.Symbol} '{b.Title}' songs: {string.Join(" | ", b.Songs)}");
                foreach (var p in b.Programs)
                    Console.WriteLine($"      {p.Number,3} {p.Kind,-6} keys {p.LowKey}-{p.HighKey} root {p.RootKey} samples {p.Samples} {(p.Sustains ? "sustain" : "")}");
            }
            Console.WriteLine($"  banks {lib.Banks.Count}, programs {lib.Banks.Sum(b => b.Programs.Length)}");
        }

        // -musicmakertest samples <text>: every program in banks whose title/symbol/songs contain <text>, with each key
        // region's sample: rate, length in seconds at its root key, loop
        static void Samples(string filter)
        {
            var lib = MphRecomp.MusicMaker.MakerLibrary.Shared();
            foreach (var b in lib.Banks)
            {
                string hay = b.Symbol + " " + b.Title + " " + string.Join(" ", b.Songs);
                if (filter.Length > 0 && hay.IndexOf(filter, StringComparison.OrdinalIgnoreCase) < 0) continue;
                Console.WriteLine($"  [{b.Index}] {b.Symbol} '{b.Title}'");
                var sbnk = lib.GetBank(b.Symbol);
                if (sbnk is null) continue;
                foreach (var p in b.Programs)
                {
                    Console.WriteLine($"    {p.Number:D2} {p.Kind} keys {p.LowKey}-{p.HighKey} root {p.RootKey}");
                    foreach (var part in sbnk.Entries[p.Number].Instruments)
                    {
                        string s = $"      keys {part.LowNote,3}-{part.HighNote,3} root {part.NoteNumber,3} rec {part.Record}";
                        if (part.Record == 1 && lib.GetArchive(b.Symbol, part.SWAR) is { } swar
                            && swar.SWAVs.TryGetValue(part.SWAV, out var wav) && wav is not null)
                            s += $" swar{part.SWAR} wav {part.SWAV,3} type {wav.WaveType} {wav.SampleRate,5} Hz"
                                + $" {wav.Data.Length,7} smp = {wav.Data.Length / (double)wav.SampleRate,6:0.000} s"
                                + (wav.Loop != 0 ? $" loop from {wav.LoopOffset / (double)wav.SampleRate:0.000} s" : " one-shot");
                        Console.WriteLine(s);
                    }
                }
            }
        }

        // -musicmakertest slice <bank symbol> <program> <key>: the program's samples, then the notes the slice tool finds in
        // the one that key plays: start/end in seconds, pitch, purity, stray pitch, clean or why not, and the loop found
        static void Slices(string bank, int program, int key)
        {
            var lib = MphRecomp.MusicMaker.MakerLibrary.Shared();
            foreach (var r in MphRecomp.MusicMaker.MakerSlice.Regions(lib, bank, program))
                Console.WriteLine($"  region keys {r.LowKey}-{r.HighKey} root {r.RootKey} {r.Rate} Hz {r.Frames / (double)r.Rate:0.000} s{(r.Loops ? " loops" : "")}");
            if (MphRecomp.MusicMaker.MakerSlice.Source(lib, bank, program, key) is not { } src) { Console.WriteLine("  no sample at that key"); return; }
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var notes = MphRecomp.MusicMaker.MakerSlice.FindNotes(src.Wave);
            double rate = src.Wave.SampleRate;
            Console.WriteLine($"  key {key}: {notes.Count} note(s) in {sw.ElapsedMilliseconds} ms");
            foreach (var n in notes)
                Console.WriteLine($"    {n.Start / rate,6:0.000}-{n.End / rate,6:0.000} s {MphRecomp.MusicMaker.MakerLibrary.Note(n.Key),-4} {n.Cents,6:+0.0;-0.0} c"
                    + $" purity {n.Purity:0.00} stray {n.StrayDb,5:0.0} fund {n.FundDb,5:0.0} dB {(n.Clean ? "CLEAN" : "not clean: " + n.Why)}"
                    + (n.LoopStart >= 0 ? $" loop {n.LoopStart / rate:0.000}-{n.LoopEnd / rate:0.000} s score {n.LoopScore:0.00}" : " no loop"));
        }

        // -musicmakertest dumpwav <bank symbol> <program> <out dir>: each key region's sample as a mono 16-bit WAV at its
        // own rate (for looking at a sound locally; the files come from the user's own import and stay on this PC)
        static void DumpWav(string bank, int program, string outDir)
        {
            var lib = MphRecomp.MusicMaker.MakerLibrary.Shared();
            var sbnk = lib.GetBank(bank);
            if (sbnk is null || program < 0 || program >= sbnk.Entries.Length) { Console.WriteLine("  no such program"); return; }
            Directory.CreateDirectory(outDir);
            foreach (var part in sbnk.Entries[program].Instruments)
            {
                if (part.Record != 1 || lib.GetArchive(bank, part.SWAR) is not { } swar
                    || !swar.SWAVs.TryGetValue(part.SWAV, out var wav) || wav is null) continue;
                var data = wav.Data;
                string file = Path.Combine(outDir, $"{bank}_{program:D2}_keys{part.LowNote}-{part.HighNote}_root{part.NoteNumber}_wav{part.SWAV}.wav");
                using var fs = File.Create(file);
                using var w = new BinaryWriter(fs);
                int bytes = data.Length * 2;
                w.Write("RIFF"u8); w.Write(36 + bytes); w.Write("WAVE"u8);
                w.Write("fmt "u8); w.Write(16); w.Write((short)1); w.Write((short)1); w.Write((int)wav.SampleRate);
                w.Write(wav.SampleRate * 2); w.Write((short)2); w.Write((short)16);
                w.Write("data"u8); w.Write(bytes);
                foreach (float f in data) w.Write((short)Math.Clamp(Math.Round(f * 32767), -32768, 32767));
                Console.WriteLine($"  {file} ({data.Length / (double)wav.SampleRate:0.000} s, loop {(wav.Loop != 0 ? wav.LoopOffset.ToString() : "none")})");
            }
        }

        // every song, 12 s each, in the plain mode (32728 Hz, no interpolation, no fixes = hardware) and in the game's own
        // HQ mode with every fix the game turns on
        static void Md5(string[] args)
        {
            int seconds = args.Length > 2 && int.TryParse(args[2], out int s) ? s : 12;
            using var all = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
            for (int i = 0; i < Metadata.SequenceFiles.Length; i++)
            {
                string path = Paths.Combine(Paths.FileSystem, "_seq", Metadata.SequenceFiles[i]);
                if (!File.Exists(path)) continue;
                string a = Render(path, 32728, Interpolation.None, fixes: false, seconds, all);
                string b = Render(path, 48000, Interpolation.Sinc, fixes: true, seconds, all);
                Console.WriteLine($"  {i,2} {Metadata.SequenceFiles[i],-34} plain {a}  hq+fixes {b}");
            }
            Console.WriteLine($"  ALL {Convert.ToHexString(all.GetHashAndReset()).ToLowerInvariant()}");
        }

        static string Render(string path, int rate, Interpolation interp, bool fixes, int seconds, IncrementalHash all)
        {
            using var stream = new NCSFPlayerStream(path, (uint)rate, interp, skipSilenceOnStartSec: 5,
                defaultLengthInMS: 115000, defaultFadeInMS: 5000, NCSF123.VolumeType.ReplayGainAlbum, PeakType.ReplayGainTrack,
                playForever: true, 1, channelMutes: 0, 0, ignoreVolume: false);
            if (fixes)
            {
                stream.SquaredSeqVolume = true;
                stream.ExactTempo = true;
                stream.DcBlockHz = 10;
                stream.Limiter = true;
                stream.HighShelfHz = 7000;
                stream.HighShelfDb = 6;
                stream.Player.Smoothing = true;
                stream.Player.ExactPitch = true;
            }
            using var one = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
            var bytes = new byte[rate * 8];
            for (int sec = 0; sec < seconds; sec++)
            {
                int got = stream.Read(bytes, 0, bytes.Length);
                if (got <= 0) break;
                one.AppendData(bytes, 0, got);
                all.AppendData(bytes, 0, got);
            }
            return Convert.ToHexString(one.GetHashAndReset()).ToLowerInvariant()[..12];
        }
    }
}
