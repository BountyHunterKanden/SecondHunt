using System;
using System.Collections.Generic;
using System.Reflection;
using MphRecomp.Holiday;

namespace MphRead
{
    // HOLIDAY MODE sleigh bells: the campaign picks (owner 12-04) ring on the right sequence ticks (Core Music/HolidayBells.cs).
    //   -bellcheck   prints PASS/FAIL per case; exit code 1 on any failure
    public static class HolidayBellsTest
    {
        static int _fail;

        public static void Run(string[] args)
        {
            var hits = new List<(long Tick, float Weight)>();
            const int Bar = 192;

            // The Archives (YELLOW): snare tick 48, clap tick 132, no clap in song bar 15, loop of 42 bars back to bar 1
            HolidayBells.Song arch = HolidayBells.ForSeq(5)!;
            HolidayBells.HitTicks(arch, 0, Bar, hits);
            Check("Archives bar 0 = 48 (1.0), 132 (0.8)", Same(hits, (48, 1), (132, 0.8f)));
            HolidayBells.HitTicks(arch, 15 * Bar, 16 * Bar, hits);
            Check("Archives song bar 15 = snare only", Same(hits, (15 * Bar + 48, 1)));
            HolidayBells.HitTicks(arch, 57 * Bar, 58 * Bar, hits); // second pass: 57 -> song bar 15
            Check("Archives after the loop, bar 57 (song bar 15) = snare only", Same(hits, (57 * Bar + 48, 1)));
            HolidayBells.HitTicks(arch, 43 * Bar, 44 * Bar, hits); // -> song bar 1
            Check("Archives bar 43 (song bar 1) = snare + clap", Same(hits, (43 * Bar + 48, 1), (43 * Bar + 132, 0.8f)));

            // Arcterra (BLUE M14): 128 count (24-tick beats), 2 and 4; Quarters in 128-bars 34..71; loop 54 64-bars to bar 1
            HolidayBells.Song arc = HolidayBells.ForSeq(13)!;
            HolidayBells.HitTicks(arc, 0, 96, hits);
            Check("Arcterra 128-bar 0 = 24, 72", Same(hits, (24, 1), (72, 1)));
            HolidayBells.HitTicks(arc, 33 * 96, 34 * 96, hits);
            Check("Arcterra 128-bar 33 (64-bar 17) = 2 and 4", Same(hits, (33 * 96 + 24, 1), (33 * 96 + 72, 1)));
            HolidayBells.HitTicks(arc, 34 * 96, 35 * 96, hits);
            Check("Arcterra 128-bar 34 (64-bar 18 = tick 3264) = Quarters", hits.Count == 4 && hits[0].Tick == 3264 && hits[3].Tick == 3264 + 72);
            HolidayBells.HitTicks(arc, 71 * 96, 72 * 96, hits);
            Check("Arcterra 128-bar 71 (64-bar 36) = Quarters", hits.Count == 4);
            HolidayBells.HitTicks(arc, 72 * 96, 73 * 96, hits);
            Check("Arcterra 128-bar 72 (64-bar 37, 2:15) = 2 and 4", hits.Count == 2);
            Check("Arcterra loop: 128-bar 108 -> 2, 140 -> 34", HolidayBells.SongBar(arc, 108) == 2 && HolidayBells.SongBar(arc, 140) == 34);
            HolidayBells.HitTicks(arc, 140 * 96, 141 * 96, hits);
            Check("Arcterra second pass, 128-bar 140 = Quarters", hits.Count == 4);

            // Pursuit (INTRO_KANDEN): 1 and 3 from bar 4 (tick 576)
            HolidayBells.Song pur = HolidayBells.ForSeq(25)!;
            HolidayBells.HitTicks(pur, 0, 4 * Bar, hits);
            Check("Pursuit bars 0-3 = 576, 672 only", Same(hits, (576, 1), (672, 1)));
            // hunter fights (GUMBO): 2 and 4 from bar 3
            HolidayBells.HitTicks(HolidayBells.ForSeq(20)!, 0, 3 * Bar, hits);
            Check("Hunters bars 0-2 = 432, 528 only", Same(hits, (2 * Bar + 48, 1), (2 * Bar + 144, 1)));
            // Fuel Stack unchanged: eighths from tick 528
            HolidayBells.HitTicks(HolidayBells.ForSeq(55)!, 0, 600, hits);
            Check("Fuel Stack first hits 528, 552, 576", hits.Count == 3 && hits[0].Tick == 528 && hits[1].Tick == 552);

            // quiet songs and "none"
            HolidayBells.HitTicks(HolidayBells.ForSeq(54)!, 0, Bar, hits);
            Check("Desolation Quarters at 0.6", hits.Count == 4 && Math.Abs(hits[1].Weight - 0.6f) < 1e-4);
            Check("Shadows quiet", HolidayBells.ForSeq(18)!.Gain < 1);
            foreach (int none in new[] { 0, 57, 56, 14, 9, 19, 15 })
                Check($"seq {none} has no bells", HolidayBells.ForSeq(none) == null);
            HolidayBells.HitTicks(HolidayBells.ForSeq(52)!, 0, Bar, hits);
            Check("Escape (both mixes) 2 and 4", Same(hits, (48, 1), (144, 1)));

            // mixes: the bells follow Music.CurrentMusicId within one song file
            FieldInfo cur = typeof(Music).GetField("_currentMusicId", BindingFlags.NonPublic | BindingFlags.Static)!;
            object before = cur.GetValue(null)!;
            HolidayBells.Song alinos = HolidayBells.ForSeq(12)!;
            cur.SetValue(null, MusicId.SEQ_RED_M13);
            Check("RED M13 -> Alinos 2 and 4", HolidayBells.Live(12, alinos)!.Pattern == "24");
            cur.SetValue(null, MusicId.SEQ_RED_M60);
            Check("RED M60 -> Elders 1 and 3, quiet", HolidayBells.Live(12, alinos) is { Pattern: "13", Gain: < 1 });
            Check("M60 on another file -> that file's own", HolidayBells.Live(13, arc) == arc);
            cur.SetValue(null, MusicId.SEQ_BLUE_M44);
            HolidayBells.HitTicks(new HolidayBells.Voices(arc, 13).Song, 0, Bar, hits);
            Check("BLUE M44 -> puzzle 1 and 3 on 48-tick beats", Same(hits, (0, 1), (96, 1)));
            cur.SetValue(null, MusicId.SEQ_GOREA_1_M21);
            Check("GOREA_1 M21 -> Seal Sphere Quarters", HolidayBells.Live(45, HolidayBells.ForSeq(45))!.Pattern == "q");
            cur.SetValue(null, MusicId.SEQ_GOREA_1_M24);
            Check("GOREA_1 weapon phase -> Gorea 2 and 4", HolidayBells.Live(45, HolidayBells.ForSeq(45))!.Pattern == "24");
            cur.SetValue(null, before);

            Console.WriteLine(_fail == 0 ? "bellcheck: ALL PASS" : $"bellcheck: {_fail} FAILED");
            Environment.ExitCode = _fail == 0 ? 0 : 1;
        }

        static bool Same(List<(long Tick, float Weight)> got, params (long Tick, float Weight)[] want)
        {
            if (got.Count != want.Length) return false;
            for (int i = 0; i < want.Length; i++)
                if (got[i].Tick != want[i].Tick || Math.Abs(got[i].Weight - want[i].Weight) > 1e-4) return false;
            return true;
        }

        static void Check(string name, bool ok)
        {
            if (!ok) _fail++;
            Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {name}");
        }
    }
}
