using System.Collections.Generic;
using System.Linq;

namespace MphRecomp.MusicMaker
{
    // Starter songs for the studio's New menu (and the checks): an empty song, and a short demo that shows every kind of
    // track (a ROM drum kit, a ROM bass and pad, a PSG lead with mono glide + vibrato, PSG noise hats) with sends and
    // automation, so a new user hears the kit straight away.
    public static class MakerTemplates
    {
        const int B = MakerSong.TicksPerBeat;

        public static MakerSong Empty()
        {
            var song = new MakerSong { Title = "New song", Tempo = 120, LoopStart = 0, LoopEnd = 8 * 4 * B };
            song.Tracks.Add(new MakerTrack
            {
                Name = "Lead", Color = "#e0a54f",
                Instrument = new InstrumentRef { Kind = "square", Duty = 2 },
                Clips = { new MakerClip { Name = "Clip", Start = 0, Length = 4 * 4 * B } },
            });
            return song;
        }

        public static MakerSong Demo(MakerLibrary? lib)
        {
            var song = new MakerSong { Title = "Demo", Author = "Second Hunt", Tempo = 128, LoopStart = 0, LoopEnd = 4 * 4 * B };

            InstrumentRef Rom(string bank, int program, InstrumentRef fallback) =>
                lib is not null && lib.Has(new InstrumentRef { Kind = "rom", Bank = bank, Program = program })
                    ? new InstrumentRef { Kind = "rom", Bank = bank, Program = program } : fallback;

            // drums: kick on the beat, snare on 2 and 4 (the kit's lowest keys)
            var drums = new MakerTrack
            {
                Name = "Drums", Color = "#e05f4f", VolumeDb = -2, Sends = { 0.12, 0, 0 },
                Instrument = Rom("BANK_GUMBO", 0, new InstrumentRef { Kind = "noise" }),
            };
            var dclip = new MakerClip { Name = "Beat", Start = 0, Length = 4 * 4 * B };
            for (int beat = 0; beat < 16; beat++)
            {
                dclip.Notes.Add(new MakerNote { Tick = beat * B, Length = B / 2, Key = 36, Velocity = beat % 4 == 0 ? 120 : 100 });
                if (beat % 2 == 1)
                    dclip.Notes.Add(new MakerNote { Tick = beat * B, Length = B / 2, Key = 38, Velocity = 105 });
            }
            drums.Clips.Add(dclip);

            // bass: root notes in eighths over A minor - F - C - G
            int[] roots = { 45, 41, 36, 43 };
            var bass = new MakerTrack
            {
                Name = "Bass", Color = "#4fa3e0", VolumeDb = -4,
                Instrument = Rom("BANK_GUMBO", 11, new InstrumentRef { Kind = "square", Duty = 4 }),
            };
            var bclip = new MakerClip { Name = "Bass", Start = 0, Length = 4 * 4 * B };
            for (int bar = 0; bar < 4; bar++)
                for (int e = 0; e < 8; e++)
                    bclip.Notes.Add(new MakerNote { Tick = bar * 4 * B + e * B / 2, Length = B / 2 - 4, Key = roots[bar] - 12 + (e == 6 ? 12 : 0), Velocity = e % 2 == 0 ? 110 : 85 });
            bass.Clips.Add(bclip);

            // pad: held triads, swelling in over the first bar
            int[][] chords = { new[] { 57, 60, 64 }, new[] { 53, 57, 60 }, new[] { 55, 60, 64 }, new[] { 55, 59, 62 } };
            var pad = new MakerTrack
            {
                Name = "Pad", Color = "#9b6fe0", VolumeDb = -8, Sends = { 0.5, 0, 0.4 },
                Instrument = Rom("BANK_CHUTNEY", 1, new InstrumentRef { Kind = "square", Duty = 6 }),
                Automation = new TrackAutomation { Volume = { new AutoPoint { Tick = 0, Value = 40 }, new AutoPoint { Tick = 4 * B, Value = 127 } } },
            };
            var pclip = new MakerClip { Name = "Chords", Start = 0, Length = 4 * 4 * B };
            for (int bar = 0; bar < 4; bar++)
                foreach (int k in chords[bar])
                    pclip.Notes.Add(new MakerNote { Tick = bar * 4 * B, Length = 4 * B - 2, Key = k, Velocity = 90 });
            pad.Clips.Add(pclip);

            // lead: PSG pulse, mono with glide and a delayed vibrato, into the delay
            var lead = new MakerTrack
            {
                Name = "Lead", Color = "#e0a54f", VolumeDb = -10, Sends = { 0.25, 0.45, 0 },
                Instrument = new InstrumentRef { Kind = "square", Duty = 2 },
                Mono = true, Portamento = true, PortamentoTime = 20,
                VibratoDepth = 30, VibratoSpeed = 24, VibratoDelay = 24, Release = 100,
            };
            var lclip = new MakerClip { Name = "Hook", Start = 2 * 4 * B, Length = 2 * 4 * B };
            int[] melody = { 72, 76, 79, 76, 74, 72, 71, 67 };
            for (int i = 0; i < melody.Length; i++)
                lclip.Notes.Add(new MakerNote { Tick = i * B, Length = B, Key = melody[i], Velocity = 100 });
            lead.Clips.Add(lclip);

            // hats: PSG noise sixteenths, accents on the off-beats
            var hats = new MakerTrack
            {
                Name = "Hats", Color = "#6fe0a5", VolumeDb = -16, Pan = 0.3,
                Instrument = new InstrumentRef { Kind = "noise" }, Release = 127, Decay = 110, Sustain = 0,
            };
            var hclip = new MakerClip { Name = "Hats", Start = 0, Length = 4 * 4 * B };
            for (int s = 0; s < 64; s++)
                hclip.Notes.Add(new MakerNote { Tick = s * B / 4, Length = B / 8, Key = 96, Velocity = s % 4 == 2 ? 110 : 60 });
            hats.Clips.Add(hclip);

            song.Tracks.AddRange(new[] { drums, bass, pad, lead, hats });
            song.Normalize();
            return song;
        }

        public static IReadOnlyList<(string Id, string Name)> List { get; } = new[] { ("empty", "Empty song"), ("demo", "Demo song") };

        public static MakerSong Make(string id, MakerLibrary? lib) => id == "demo" ? Demo(lib) : Empty();
    }
}
