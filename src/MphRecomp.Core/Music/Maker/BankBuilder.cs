using System;
using System.Collections.Generic;
using NCSFCommon.NC;

namespace MphRecomp.MusicMaker
{
    // Builds the one instrument bank a music maker song plays (docs/MUSIC_MAKER.md "Combined bank"). A DS sequence plays
    // one SBNK with up to 4 sample packs, but a song here can take each track's instrument from a different game song.
    // So: copy each picked program out of its own bank, gather every sample those copies use into one new SWAR (slot 0),
    // and point the copies at their new sample numbers. The PSG pulse and noise instruments are made here outright.
    //
    // Everything is built in memory from the shared, read-only MakerLibrary objects; the SWAVs themselves are shared, not
    // copied. Nothing the game's own songs load is touched.
    public sealed class BankBuilder
    {
        public SBNK Bank { get; } = new("MAKER_BANK");
        public SWAR Samples { get; } = new("MAKER_WAVE");

        readonly MakerLibrary _lib;
        readonly List<SBNKInstrumentEntry> _entries = new();
        readonly Dictionary<string, int> _programByKey = new();
        readonly Dictionary<(int Archive, uint Swav), uint> _sampleIndex = new();
        readonly Dictionary<uint, SWAV> _samples = new();

        public BankBuilder(MakerLibrary lib) => _lib = lib;

        // the program number in the combined bank for this instrument (added on first use); -1 when the import doesn't
        // have it (a song made on another revision, say): that track stays silent instead of failing the song
        public int Add(InstrumentRef r)
        {
            string key = r.Key;
            if (_programByKey.TryGetValue(key, out int have)) return have;
            SBNKInstrumentEntry? entry = r.Kind switch
            {
                "rom" => CopyRom(r),
                "square" => Psg(2, (ushort)Math.Clamp(r.Duty, 0, 6)),
                "noise" => Psg(3, 0),
                "slice" => Slice(r),
                _ => null,
            };
            if (entry is null)
            {
                _programByKey[key] = -1;
                return -1;
            }
            int program = _entries.Count;
            _entries.Add(entry);
            _programByKey[key] = program;
            return program;
        }

        // an empty program slot (plays nothing), to keep program numbers lined up with a game bank (the lossless check)
        public int AddEmpty()
        {
            _entries.Add(new SBNKInstrumentEntry { Record = 0 });
            return _entries.Count - 1;
        }

        // call once every instrument is added
        public void Finish()
        {
            if (_entries.Count == 0)
                _entries.Add(Psg(2, 4)); // a bank needs at least one entry
            Bank.ReplaceInstruments(_entries.ToArray());
            Samples.ReplaceSWAVs(new Dictionary<uint, SWAV>(_samples));
        }

        SBNKInstrumentEntry? CopyRom(InstrumentRef r)
        {
            var bank = _lib.GetBank(r.Bank);
            if (bank is null || r.Program < 0 || r.Program >= bank.Entries.Length) return null;
            var source = bank.Entries[r.Program];
            if (source.Record == 0 || source.Instruments.Length == 0) return null;

            // a deep copy through the entry's own byte layout, so the shared bank is never changed
            byte[] buf = new byte[source.DataSize + 16];
            source.WriteData(buf);
            var copy = new SBNKInstrumentEntry { Record = source.Record };
            copy.ReadInstruments(buf);

            foreach (var part in copy.Instruments)
            {
                if (part.Record != 1) continue; // PSG parts (in a kit) need no samples
                int archive = _lib.ArchiveId(r.Bank, part.SWAR);
                SWAR? swar = _lib.GetArchive(r.Bank, part.SWAR);
                if (archive < 0 || swar is null || !swar.SWAVs.TryGetValue(part.SWAV, out var wav)) return null;
                if (!_sampleIndex.TryGetValue((archive, part.SWAV), out uint index))
                {
                    index = (uint)_samples.Count;
                    _sampleIndex[(archive, part.SWAV)] = index;
                    _samples[index] = wav;
                }
                part.SWAR = 0;
                part.SWAV = (ushort)index;
            }
            return copy;
        }

        // a slice (MakerSlice): its own PCM16 sample, cut from the source sample, in the combined SWAR; the source key
        // region's attack and pan. A looping slice holds at full level while the note is held (decay 127, sustain 127) and
        // lets go like a synth patch: with the source's release when the source sample looped too, else 110 (a one-shot
        // phrase's release never mattered in the game: BANK_RESULTS 04 has 2, which would ring on for many seconds). A
        // one-shot slice keeps the source envelope as it is. The track's envelope settings override any of these.
        SBNKInstrumentEntry? Slice(InstrumentRef r)
        {
            if (r.Slice is not { } spec || MakerSlice.Source(_lib, r.Bank, r.Program, spec.SourceKey) is not { } src) return null;
            SWAV? wav = MakerSlice.Build(src.Wave, spec);
            if (wav is null) return null;
            uint index = (uint)_samples.Count;
            _samples[index] = wav;
            var p = src.Part;
            bool holds = wav.Loop != 0;
            return Record1(index, (byte)Math.Clamp(spec.RootKey, 0, 127), p.AttackRate, holds ? (byte)127 : p.DecayRate,
                holds ? (byte)127 : p.SustainLevel, holds && src.Wave.Loop == 0 ? (byte)110 : p.ReleaseRate, p.Pan);
        }

        static SBNKInstrumentEntry Record1(uint swav, byte root, byte attack, byte decay, byte sustain, byte release, byte pan)
        {
            byte[] buf = { (byte)swav, (byte)(swav >> 8), 0, 0, root, attack, decay, sustain, release, pan };
            var entry = new SBNKInstrumentEntry { Record = 1 };
            entry.ReadInstruments(buf);
            return entry;
        }

        // a PSG instrument: record 2 = pulse (SWAV = duty), 3 = noise. Root key 60: the PSG base timer (8006) plays a
        // 261.6 Hz pulse, middle C. Full attack, no decay, a short release; a track's envelope settings override these.
        static SBNKInstrumentEntry Psg(byte record, ushort duty)
        {
            byte[] buf = new byte[10];
            buf[0] = (byte)duty;
            buf[1] = (byte)(duty >> 8);
            buf[2] = 0;
            buf[3] = 0;
            buf[4] = 60;   // root key
            buf[5] = 127;  // attack
            buf[6] = 127;  // decay
            buf[7] = 127;  // sustain
            buf[8] = 110;  // release
            buf[9] = 64;   // pan (centre)
            var entry = new SBNKInstrumentEntry { Record = record };
            entry.ReadInstruments(buf);
            return entry;
        }
    }
}
