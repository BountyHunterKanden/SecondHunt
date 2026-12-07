using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MphRead;
using NCSFCommon.NC;

namespace MphRecomp.MusicMaker
{
    // Every instrument the music maker can play, read from the user's own import (data/sound/sound_data.sdat: the same
    // archive the game's songs come from). A bank is one song's instrument set (SBNK) and its sample packs (up to 4 SWAR
    // slots); a program is one instrument in it: a single sample, a key split (different samples across the keyboard) or
    // a drum kit (one sound per key). Nothing here is written anywhere: it is read once and shared.
    public sealed class MakerLibrary
    {
        public sealed record Program(int Number, int Record, string Kind, int LowKey, int HighKey, int RootKey,
            int Samples, bool Sustains, string Name, LoopSlices? Loop = null);

        // a "drum kit" that is really one drum loop cut into equal pieces, one per key in order (BANK_OREGANO 01/02: a
        // 2-bar 128 BPM loop in 16 eighth notes). Played one after another on the song's grid the pieces join up into
        // the loop again; one key alone is a 0.2 s cut-out. StepTicks/Tempo come from the game's own song when it plays
        // the kit (FromSong), else from the piece length as eighth notes.
        public sealed record LoopSlices(int Count, int StepTicks, int Tempo, double SliceSeconds, bool FromSong);

        public sealed record Bank(int Index, string Symbol, string Title, string[] Songs, Program[] Programs);

        public string SdatPath { get; }
        public IReadOnlyList<Bank> Banks { get; }

        readonly SDAT _sdat;
        readonly Dictionary<string, int> _bankBySymbol = new(StringComparer.OrdinalIgnoreCase);
        readonly SBNK?[] _sbnks;
        readonly SWAR?[] _swars;
        readonly ushort[][] _bankArchives;
        readonly List<(int Bank, ReadOnlyMemory<byte> Data)> _seqs = new(); // every song's sequence, with its bank

        static MakerLibrary? _shared;
        static string? _sharedPath;
        static readonly object Gate = new();

        // the user's import of MPH (Paths.FileSystem); null when there is no import
        public static string DefaultSdatPath => Paths.Combine(Paths.FileSystem, "data", "sound", "sound_data.sdat");

        public static MakerLibrary Shared(string? path = null)
        {
            path ??= DefaultSdatPath;
            lock (Gate)
            {
                if (_shared is null || _sharedPath != path)
                {
                    _shared = new MakerLibrary(path);
                    _sharedPath = path;
                }
                return _shared;
            }
        }

        public MakerLibrary(string sdatPath)
        {
            SdatPath = sdatPath;
            byte[] bytes = File.ReadAllBytes(sdatPath);
            _sdat = new SDAT();
            _sdat.Read(Path.GetFileName(sdatPath), bytes, failOnMissingFiles: false);

            var bankInfos = _sdat.INFOSection.BANKRecord.Entries;
            var arcInfos = _sdat.INFOSection.WAVEARCRecord.Entries;
            var seqInfos = _sdat.INFOSection.SEQRecord.Entries;
            _sbnks = new SBNK?[bankInfos.Length];
            _bankArchives = new ushort[bankInfos.Length][];
            _swars = new SWAR?[arcInfos.Length];
            for (int i = 0; i < arcInfos.Length; i++)
                _swars[i] = arcInfos[i].Entry?.SWAR;

            // which songs use each bank, with the game's own names where the sound test has one
            var names = SongNames();
            var songsByBank = new Dictionary<int, List<string>>();
            for (int i = 0; i < seqInfos.Length; i++)
            {
                var e = seqInfos[i].Entry;
                if (e is null) continue;
                string sym = e.OriginalFilename ?? $"SEQ {i}";
                string label = names.TryGetValue(sym, out string? nice) ? nice : Pretty(sym, "SEQ_");
                if (!songsByBank.TryGetValue(e.Bank, out var list)) songsByBank[e.Bank] = list = new();
                if (!list.Contains(label)) list.Add(label);
                if (e.SSEQ is { } sseq) _seqs.Add((e.Bank, sseq.Data));
            }

            var banks = new List<Bank>();
            for (int i = 0; i < bankInfos.Length; i++)
            {
                var e = bankInfos[i].Entry;
                if (e?.SBNK is null) continue;
                _sbnks[i] = e.SBNK;
                _bankArchives[i] = e.WaveArchives.ToArray();
                string sym = e.OriginalFilename ?? $"BANK {i}";
                _bankBySymbol[sym] = i;
                string[] songs = songsByBank.TryGetValue(i, out var l) ? l.ToArray() : Array.Empty<string>();
                if (songs.Length == 0) continue; // BANK_DUMMY: no song plays it
                string title = songs[0].Split(", ")[0];
                var programs = new List<Program>();
                var entries = e.SBNK.Entries;
                for (int p = 0; p < entries.Length; p++)
                {
                    var entry = entries[p];
                    if (entry.Record == 0 || entry.Instruments.Length == 0) continue;
                    programs.Add(Describe(p, entry, title, i));
                }
                if (programs.Count > 0)
                    banks.Add(new Bank(i, sym, title, songs, programs.ToArray()));
            }
            Banks = banks;
        }

        // the archive as read (checks only; never change it)
        public SDAT Sdat => _sdat;

        public SBNK? GetBank(string symbol) => _bankBySymbol.TryGetValue(symbol, out int i) ? _sbnks[i] : null;

        // the SDAT wave archive that sits in a bank's slot (0..3), or null
        public SWAR? GetArchive(string symbol, int slot)
        {
            if (!_bankBySymbol.TryGetValue(symbol, out int i) || slot is < 0 or > 3) return null;
            ushort arc = _bankArchives[i][slot];
            return arc < _swars.Length ? _swars[arc] : null;
        }

        // a stable id for a wave archive in a bank slot, so two banks sharing an archive share its samples
        public int ArchiveId(string symbol, int slot)
        {
            if (!_bankBySymbol.TryGetValue(symbol, out int i) || slot is < 0 or > 3) return -1;
            ushort arc = _bankArchives[i][slot];
            return arc == 0xFFFF ? -1 : arc;
        }

        public bool Has(InstrumentRef r) => r.Kind switch
        {
            "rom" => GetBank(r.Bank) is { } b && r.Program >= 0 && r.Program < b.Entries.Length && b.Entries[r.Program].Record != 0,
            "slice" => r.Slice is { } s && MakerSlice.Source(this, r.Bank, r.Program, s.SourceKey) is not null,
            _ => true,
        };

        // whether the sound a key plays holds while the note is held (a looping sample or PSG), or is a one-shot that plays
        // its sample once and stops; anything unknown counts as holding
        public bool SustainsAt(InstrumentRef r, int key)
        {
            if (r.Kind == "slice") return r.Slice is not { LoopStart: < 0 };
            if (r.Kind != "rom" || GetBank(r.Bank) is not { } bank || r.Program < 0 || r.Program >= bank.Entries.Length)
                return true;
            foreach (var part in bank.Entries[r.Program].Instruments)
            {
                if (key < part.LowNote || key > part.HighNote) continue;
                if (part.Record != 1) return true;
                return GetArchive(r.Bank, part.SWAR) is { } swar && swar.SWAVs.TryGetValue(part.SWAV, out var wav)
                    && wav is not null && wav.Loop != 0;
            }
            return true;
        }

        Program Describe(int number, SBNKInstrumentEntry entry, string title, int bankIndex)
        {
            var parts = entry.Instruments;
            int low = parts[0].LowNote, high = parts[^1].HighNote;
            int root = parts[0].NoteNumber;
            bool sustains = false;
            int samples = 0;
            double longest = 0; // seconds, the longest one-shot sample at its own pitch
            foreach (var part in parts)
            {
                if (part.Record == 1)
                {
                    samples++;
                    ushort arc = part.SWAR < 4 ? _bankArchives[bankIndex][part.SWAR] : (ushort)0xFFFF;
                    if (arc < _swars.Length && _swars[arc] is { } swar && swar.SWAVs.TryGetValue(part.SWAV, out var wav)
                        && wav is not null)
                    {
                        if (wav.Loop != 0) sustains = true;
                        else if (wav.SampleRate > 0) longest = Math.Max(longest, wav.Data.Length / (double)wav.SampleRate);
                    }
                }
                else if (part.Record is 2 or 3)
                {
                    sustains = true;
                }
            }
            string kind = entry.Record switch
            {
                16 => "drums",
                17 => "split",
                2 => "pulse",
                3 => "noise",
                _ => sustains ? "tone" : "hit",
            };
            // a rough role from the root key and whether the sound holds, so the browser reads like a sound list; the user
            // can rename any program in the studio (names are kept per user, not in the song)
            // a one-shot over 1.5 s is a recorded phrase or effect rather than a hit (BANK_RESULTS 04: 3.4-3.9 s each)
            string role = !sustains && longest > 1.5 ? "Long one-shot"
                : root < 52 ? (sustains ? "Bass" : "Low hit") : root > 78 ? (sustains ? "High tone" : "High hit")
                : sustains ? "Tone" : "Hit";
            var loop = kind == "drums" ? FindLoopSlices(number, parts, bankIndex) : null;
            if (loop is not null) kind = "slices";
            string what = kind switch
            {
                "slices" => $"Loop slices {Note(low)}-{Note(high)} ({loop!.Count} x {StepName(loop.StepTicks)}, {loop.Tempo} BPM)",
                "drums" => $"Drum kit {Note(low)}-{Note(high)}",
                "split" => parts.Length > 1 ? $"{role} (x{parts.Length} split)" : role,
                "pulse" => "PSG pulse",
                "noise" => "PSG noise",
                _ => role,
            };
            return new Program(number, entry.Record, kind, low, high, root, samples, sustains, $"{title} {number:D2} {what}", loop);
        }

        public static string StepName(int ticks) => ticks switch
        {
            96 => "1/2", 48 => "1/4", 32 => "1/4T", 24 => "1/8", 16 => "1/8T", 12 => "1/16", 8 => "1/16T", 6 => "1/32",
            _ => $"{ticks} ticks",
        };

        // a kit whose pieces are all one-shots of exactly the same length (4 or more): a chopped loop, not separate hits
        // (the 30 real kits in MPH all have pieces of different lengths)
        LoopSlices? FindLoopSlices(int number, ReadOnlySpan<SBNKInstrument> parts, int bankIndex)
        {
            if (parts.Length < 4) return null;
            int frames = -1, rate = -1;
            foreach (var part in parts)
            {
                if (part.Record != 1 || part.LowNote != part.HighNote) return null;
                ushort arc = part.SWAR < 4 ? _bankArchives[bankIndex][part.SWAR] : (ushort)0xFFFF;
                if (arc >= _swars.Length || _swars[arc] is not { } swar || !swar.SWAVs.TryGetValue(part.SWAV, out var wav)
                    || wav is null || wav.Loop != 0 || wav.SampleRate == 0) return null;
                if (frames < 0) { frames = wav.Data.Length; rate = wav.SampleRate; }
                else if (wav.Data.Length != frames || wav.SampleRate != rate) return null;
            }
            double secs = frames / (double)rate;
            if (GameGrid(bankIndex, number) is var (tempo, step) && tempo > 0 && step > 0)
            {
                // the game's note spacing has to match the piece length (within 3%) for the pieces to join
                double stepSecs = step * 60.0 / (tempo * 48.0);
                if (Math.Abs(stepSecs - secs) <= 0.03 * secs)
                    return new LoopSlices(parts.Length, step, tempo, secs, true);
            }
            int guessStep = 24, guess = (int)Math.Round(30 / secs);
            if (guess > 200) { guessStep = 12; guess = (int)Math.Round(15 / secs); }
            return new LoopSlices(parts.Length, guessStep, Math.Clamp(guess, 20, 400), secs, false);
        }

        // how the game's own songs play a program of a bank: the tempo when it first plays and the most common gap (ticks)
        // between its notes on one track. A read-only walk of the sequence bytes (SSEQ commands); null if never played.
        (int Tempo, int Step)? GameGrid(int bankIndex, int program)
        {
            var gaps = new Dictionary<int, int>();
            int tempo = 0;
            foreach (var (bank, mem) in _seqs)
            {
                if (bank != bankIndex) continue;
                var d = mem.Span;
                int U24(ReadOnlySpan<byte> b, int i) => b[i] | b[i + 1] << 8 | b[i + 2] << 16;
                var starts = new List<int>();
                int o = 0;
                if (d.Length > 2 && d[0] == 0xFE) o = 3;
                while (o + 4 < d.Length && d[o] == 0x93) { starts.Add(U24(d, o + 2)); o += 5; }
                starts.Insert(0, o);
                var tempos = new List<(long Tick, int Bpm)>();
                long firstNote = long.MaxValue;
                foreach (int start in starts)
                {
                    long t = 0, last = -1;
                    int prog = -1, events = 0, at = start;
                    var stack = new Stack<int>();
                    var jumped = new HashSet<int>();
                    while (at < d.Length && events++ < 20000)
                    {
                        byte c = d[at++];
                        if (c < 0x80)
                        {
                            at++; // velocity
                            ReadVar(d, ref at);
                            if (prog == program)
                            {
                                if (last >= 0 && t > last) gaps[(int)(t - last)] = gaps.GetValueOrDefault((int)(t - last)) + 1;
                                last = t;
                                firstNote = Math.Min(firstNote, t);
                            }
                        }
                        else if (c == 0x80) t += ReadVar(d, ref at);
                        else if (c == 0x81) prog = ReadVar(d, ref at);
                        else if (c == 0x94) { int to = U24(d, at); if (!jumped.Add(to)) break; at = to; }
                        else if (c == 0x95) { stack.Push(at + 3); at = U24(d, at); if (stack.Count > 8) break; }
                        else if (c == 0xFD) { if (stack.Count == 0) break; at = stack.Pop(); }
                        else if (c == 0xFF) break;
                        else if (c == 0xE1) { tempos.Add((t, d[at] | d[at + 1] << 8)); at += 2; }
                        else if (c is 0xE0 or 0xE3) at += 2;
                        else if (c is >= 0xB0 and <= 0xBD) at += 3;
                        else if (c is >= 0xC0 and <= 0xD6) at += 1;
                        else if (c == 0xFE) at += 2;
                        else if (c is 0xA2 or 0xFC) { }
                        else break; // random / variable-argument commands: stop this track rather than guess
                    }
                }
                if (firstNote != long.MaxValue && tempo == 0 && tempos.Count > 0)
                {
                    tempos.Sort();
                    tempo = tempos[0].Bpm;
                    foreach (var (tick, bpm) in tempos) if (tick <= firstNote) tempo = bpm;
                }
            }
            if (gaps.Count == 0) return null;
            return (tempo, gaps.MaxBy(kv => kv.Value).Key);
        }

        static int ReadVar(ReadOnlySpan<byte> d, ref int i)
        {
            int v = 0;
            for (int n = 0; n < 4 && i < d.Length; n++) { byte b = d[i++]; v = (v << 7) | (b & 0x7F); if (b < 0x80) break; }
            return v;
        }

        static readonly string[] NoteNames = { "C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B" };

        public static string Note(int key) => $"{NoteNames[((key % 12) + 12) % 12]}{key / 12 - 1}";

        static string Pretty(string symbol, string prefix)
        {
            string s = symbol.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ? symbol[prefix.Length..] : symbol;
            s = s.Replace('_', ' ').ToLowerInvariant();
            return s.Length == 0 ? symbol : char.ToUpperInvariant(s[0]) + s[1..];
        }

        // SDAT sequence symbol -> the sound test's names (Menu.MusicList): "SEQ_GUMBO" -> "Kanden, Spire, ..."
        static Dictionary<string, string> SongNames()
        {
            var map = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var (type, id, name) in Menu.MusicList)
            {
                string? sym = type switch
                {
                    Menu.MusicType.Seq => "SEQ_" + Enum.GetName(typeof(SeqId), id),
                    Menu.MusicType.Music => Enum.GetName(typeof(MusicId), id) is { } m
                        ? System.Text.RegularExpressions.Regex.Replace(m, @"_M\d+$", "") : null,
                    _ => null,
                };
                if (sym is null) continue;
                if (!map.TryGetValue(sym, out var list)) map[sym] = list = new();
                if (!list.Contains(name)) list.Add(name);
            }
            return map.ToDictionary(kv => kv.Key, kv => string.Join(", ", kv.Value.Take(3)) + (kv.Value.Count > 3 ? ", ..." : ""),
                StringComparer.OrdinalIgnoreCase);
        }
    }
}
