using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace MphRecomp.MusicMaker
{
    // The music maker's song (docs/MUSIC_MAKER.md): note data, instrument picks and mix settings only. It never holds ROM
    // audio: instruments are named by the SDAT bank symbol + program, and each player's own import supplies the sounds,
    // so a .shsong file can be shared like a map maker map. Saved as camelCase JSON (.shsong); the studio page edits the
    // same shape.
    //
    // Time is in sequence ticks, 48 per quarter note (the SSEQ clock). Everything a DS sequence can say lives in the
    // compiled SSEQ (SseqCompiler); the mixer (fader, pan, mute/solo, sends, EQ) and the effects run on our side of the
    // engine (MakerRenderer), live, without recompiling.
    public sealed class MakerSong
    {
        public const int TicksPerBeat = 48;
        public const int MaxTracks = 16;
        public const int MaxReturns = 8;
        public const int CurrentVersion = 2; // 2: return tracks (sends + effect chains) replaced the fixed reverb/delay/chorus

        public int Version { get; set; } = CurrentVersion;
        public string Title { get; set; } = "Untitled";
        public string Author { get; set; } = "";
        public int Tempo { get; set; } = 120;              // BPM (the SSEQ tempo word), 20..400 here
        public int BeatsPerBar { get; set; } = 4;
        public int BeatUnit { get; set; } = 4;
        public bool Loop { get; set; } = true;             // the game loops music; WAV export plays it Loops times
        public long LoopStart { get; set; }
        public long LoopEnd { get; set; } = 16 * TicksPerBeat; // also the song's end when Loop is off
        public List<AutoPoint> TempoPoints { get; set; } = new(); // optional tempo changes (Value = BPM), step-wise
        public List<MakerTrack> Tracks { get; set; } = new();
        // return tracks (a DAW's send/return buses): each holds an effect chain; tracks send to them by index
        public List<MakerReturn> Returns { get; set; } = MakerReturn.Defaults();
        public MasterSettings Master { get; set; } = new();

        public long TicksPerBar => (long)BeatsPerBar * TicksPerBeat * 4 / Math.Max(1, BeatUnit);

        // where the song ends: the loop end, or the last clip end rounded up to a bar when that is later
        public long EndTick
        {
            get
            {
                long end = LoopEnd;
                if (!Loop)
                {
                    long last = Tracks.SelectMany(t => t.Clips).Select(c => c.Start + c.Length).DefaultIfEmpty(0).Max();
                    long bar = TicksPerBar;
                    end = Math.Max(end, (last + bar - 1) / bar * bar);
                }
                return Math.Max(end, 1);
            }
        }

        public static readonly JsonSerializerOptions Json = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            DefaultIgnoreCondition = JsonIgnoreCondition.Never,
            WriteIndented = true,
            AllowTrailingCommas = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            NumberHandling = JsonNumberHandling.AllowReadingFromString,
        };

        public string ToJson() => JsonSerializer.Serialize(this, Json);

        public static MakerSong FromJson(string json)
        {
            var song = JsonSerializer.Deserialize<MakerSong>(json, Json) ?? new MakerSong();
            song.Normalize();
            return song;
        }

        public static MakerSong Load(string path) => FromJson(File.ReadAllText(path));

        public void Save(string path) => File.WriteAllText(path, ToJson());

        // clamp everything into the ranges the compiler and renderer accept, so a hand-edited or newer file still plays
        public void Normalize()
        {
            Tempo = Math.Clamp(Tempo, 20, 400);
            BeatsPerBar = Math.Clamp(BeatsPerBar, 1, 16);
            BeatUnit = BeatUnit is 2 or 4 or 8 or 16 ? BeatUnit : 4;
            LoopStart = Math.Max(0, LoopStart);
            if (LoopEnd <= LoopStart) LoopEnd = LoopStart + TicksPerBar;
            Tracks ??= new();
            if (Tracks.Count > MaxTracks) Tracks.RemoveRange(MaxTracks, Tracks.Count - MaxTracks);
            Master ??= new();
            Returns ??= new();
            // a version 1 song had three fixed send effects set on the master: they become return tracks A-C
            // (a file written before "version" existed reads as the default 2: its old master fields give it away)
            bool legacyMaster = Master.ReverbReturn is not null || Master.DelayReturn is not null || Master.ChorusReturn is not null
                || Master.ReverbSize is not null || Master.DelayBeats is not null || Master.ChorusRateHz is not null;
            if (Version < 2 || legacyMaster) Returns = MakerReturn.FromLegacy(Master);
            Version = CurrentVersion;
            Master.Normalize();
            if (Returns.Count > MaxReturns) Returns.RemoveRange(MaxReturns, Returns.Count - MaxReturns);
            foreach (var r in Returns) r.Normalize(Returns.Count);
            MakerReturn.BreakCycles(Returns);
            TempoPoints ??= new();
            foreach (var p in TempoPoints) p.Value = Math.Clamp(p.Value, 20, 400);
            foreach (var t in Tracks) t.Normalize(Returns.Count);
        }
    }

    public sealed class MakerTrack
    {
        public string Name { get; set; } = "Track";
        public string Color { get; set; } = "#4fa3e0";
        public InstrumentRef Instrument { get; set; } = new();

        // mixer (ours, live): fader in dB, balance -1..1, sends 0..1
        public double VolumeDb { get; set; }
        public double Pan { get; set; }
        public bool Mute { get; set; }
        public bool Solo { get; set; }
        public List<double> Sends { get; set; } = new(); // 0..1 per return track (Returns[i])
        public TrackEq Eq { get; set; } = new();
        // the track's own effect chain (ours, live): after the EQ, before the fader and sends; empty by default
        public List<MakerDevice> Devices { get; set; } = new();

        // version 1's fixed sends (returns A Reverb, B Delay, C Chorus); read, moved into Sends, never written
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? ReverbSend { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? DelaySend { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? ChorusSend { get; set; }

        // sequence settings (compiled into the SSEQ, so the DS engine plays them)
        public int Transpose { get; set; }          // semitones
        public int BendRange { get; set; } = 2;     // semitones for a full pitch bend
        public int Priority { get; set; } = 64;     // who keeps a voice when all 16 are busy
        public int Attack { get; set; } = -1;       // -1 = the instrument's own envelope, else 0..127
        public int Decay { get; set; } = -1;
        public int Sustain { get; set; } = -1;
        public int Release { get; set; } = -1;
        public int VibratoDepth { get; set; }       // 0..127 (0 = off)
        public int VibratoSpeed { get; set; } = 16; // 0..127
        public int VibratoType { get; set; }        // 0 pitch, 1 volume, 2 pan
        public int VibratoRange { get; set; } = 1;
        public int VibratoDelay { get; set; }       // ticks before it starts
        public bool Portamento { get; set; }
        public int PortamentoTime { get; set; }     // 0 = over the note's length, else 1..255
        public bool Mono { get; set; }              // one note at a time (each note waits for the last)

        public List<MakerClip> Clips { get; set; } = new();
        public TrackAutomation Automation { get; set; } = new();

        public double Send(int i) => i >= 0 && i < Sends.Count ? Sends[i] : 0;

        public void Normalize(int returns = 3)
        {
            Instrument ??= new();
            Eq ??= new();
            Clips ??= new();
            Automation ??= new();
            Sends ??= new();
            Devices ??= new();
            if (Devices.Count > 8) Devices.RemoveRange(8, Devices.Count - 8);
            foreach (var d in Devices) d.Normalize();
            int legacy = 0;
            foreach (double? v in new[] { ReverbSend, DelaySend, ChorusSend })
            {
                if (v is { } x)
                {
                    while (Sends.Count <= legacy) Sends.Add(0);
                    Sends[legacy] = x;
                }
                legacy++;
            }
            ReverbSend = DelaySend = ChorusSend = null;
            while (Sends.Count < returns) Sends.Add(0);
            if (Sends.Count > returns) Sends.RemoveRange(returns, Sends.Count - returns);
            for (int i = 0; i < Sends.Count; i++) Sends[i] = Math.Clamp(Sends[i], 0, 1);
            Automation.Normalize();
            MixParams.Clamp(Automation.Mix, MixParams.Track(returns, Devices));
            VolumeDb = Math.Clamp(VolumeDb, -60, 6);
            Pan = Math.Clamp(Pan, -1, 1);
            Eq.Normalize();
            Transpose = Math.Clamp(Transpose, -48, 48);
            BendRange = Math.Clamp(BendRange, 0, 24);
            Priority = Math.Clamp(Priority, 0, 127);
            Attack = Attack < 0 ? -1 : Math.Min(Attack, 127);
            Decay = Decay < 0 ? -1 : Math.Min(Decay, 127);
            Sustain = Sustain < 0 ? -1 : Math.Min(Sustain, 127);
            Release = Release < 0 ? -1 : Math.Min(Release, 127);
            VibratoDepth = Math.Clamp(VibratoDepth, 0, 127);
            VibratoSpeed = Math.Clamp(VibratoSpeed, 0, 127);
            VibratoType = Math.Clamp(VibratoType, 0, 2);
            VibratoRange = Math.Clamp(VibratoRange, 0, 127);
            VibratoDelay = Math.Clamp(VibratoDelay, 0, 32767);
            PortamentoTime = Math.Clamp(PortamentoTime, 0, 255);
            foreach (var c in Clips)
            {
                c.Notes ??= new();
                c.Start = Math.Max(0, c.Start);
                c.Length = Math.Max(1, c.Length);
                foreach (var n in c.Notes)
                {
                    n.Key = Math.Clamp(n.Key, 0, 127);
                    n.Velocity = Math.Clamp(n.Velocity, 1, 127);
                    n.Length = Math.Max(1, n.Length);
                    n.Tick = Math.Max(0, n.Tick);
                }
            }
        }
    }

    // which sound a track plays: a program of one of the ROM's banks, or one of the DS's own tone generators
    public sealed class InstrumentRef
    {
        public string Kind { get; set; } = "square"; // "rom", "square" (PSG pulse, voices 8-13), "noise" (PSG, 14-15)
        public string Bank { get; set; } = "";        // SDAT bank symbol, e.g. BANK_GUMBO ("rom")
        public int Program { get; set; }              // program in that bank ("rom")
        public int Duty { get; set; } = 4;            // pulse width 0..6 = 12.5%..87.5% ("square")
        public SliceSpec? Slice { get; set; }         // "slice": one note cut from a sample of Bank/Program (MakerSlice)

        public string Key => Kind switch
        {
            "rom" => $"rom:{Bank}:{Program}",
            "square" => $"square:{Math.Clamp(Duty, 0, 6)}",
            "slice" when Slice is { } s => $"slice:{Bank}:{Program}:{s.SourceKey}:{s.Start}:{s.End}:{s.LoopStart}:{s.RootKey}:{s.Tune}:{s.FadeMs}",
            _ => "noise",
        };
    }

    // a slice: part of one ROM sample played as an instrument of its own (docs/MUSIC_MAKER.md "Slices"), e.g. a single
    // trumpet note cut out of a recorded phrase. Only these numbers are saved; the audio is cut from the user's own import
    // each time the song loads, like every other sound here.
    public sealed class SliceSpec
    {
        public int SourceKey { get; set; } = 60; // a key of the source program: picks its sample (the key split region)
        public int Start { get; set; }           // first sample frame of the cut, in the source sample
        public int End { get; set; }             // end frame (exclusive); with a loop, the loop's end
        public int LoopStart { get; set; } = -1; // frame the held part loops back to (from End); -1 = plays once and stops
        public int RootKey { get; set; } = 60;   // the key that plays the slice at its own pitch
        public int Tune { get; set; }            // cents added to the pitch (-100..100), to put the slice on its key
        public int FadeMs { get; set; } = 40;    // crossfade into the loop point, ms
        public string Name { get; set; } = "";   // the user's name for it ("Results trumpet D5")
    }

    public sealed class MakerClip
    {
        public string Name { get; set; } = "";
        public string Color { get; set; } = "";
        public long Start { get; set; }               // song tick
        public long Length { get; set; } = 4 * MakerSong.TicksPerBeat;
        public List<MakerNote> Notes { get; set; } = new(); // Tick relative to the clip start; notes past Length are cut
    }

    public sealed class MakerNote
    {
        public long Tick { get; set; }
        public long Length { get; set; } = 12;
        public int Key { get; set; } = 60;
        public int Velocity { get; set; } = 100;
    }

    public sealed class AutoPoint
    {
        public long Tick { get; set; }
        public double Value { get; set; }
    }

    // per-track automation lanes, song ticks, linear between points.
    // The DS lanes are compiled into the sequence (as steps, so the game's own engine plays them): volume 0..127 (the SSEQ
    // lane volume, on top of the fader), pan -64..63, pitch bend -128..127, expression 0..127.
    // Mix holds the mixer's lanes (ours, played by MakerRenderer, smooth, no recompile), keyed by MixParams name:
    // "volumeDb", "pan", "send:0", "eq.low", ...
    public sealed class TrackAutomation
    {
        public List<AutoPoint> Volume { get; set; } = new();
        public List<AutoPoint> Pan { get; set; } = new();
        public List<AutoPoint> Pitch { get; set; } = new();
        public List<AutoPoint> Expression { get; set; } = new();
        public Dictionary<string, List<AutoPoint>> Mix { get; set; } = new();

        public void Normalize()
        {
            Mix ??= new();
            Volume ??= new();
            Pan ??= new();
            Pitch ??= new();
            Expression ??= new();
            foreach (var p in Volume) p.Value = Math.Clamp(p.Value, 0, 127);
            foreach (var p in Pan) p.Value = Math.Clamp(p.Value, -64, 63);
            foreach (var p in Pitch) p.Value = Math.Clamp(p.Value, -128, 127);
            foreach (var p in Expression) p.Value = Math.Clamp(p.Value, 0, 127);
        }
    }

    // 3-band EQ per track (dB), 0 = off
    public sealed class TrackEq
    {
        public double Low { get; set; }    // shelf at 250 Hz
        public double Mid { get; set; }    // bell at MidHz
        public double MidHz { get; set; } = 1200;
        public double High { get; set; }   // shelf at 5 kHz
        public double LowCutHz { get; set; } // high-pass, 0 = off

        public bool On => Low != 0 || Mid != 0 || High != 0 || LowCutHz > 0;

        public void Normalize()
        {
            Low = Math.Clamp(Low, -24, 24);
            Mid = Math.Clamp(Mid, -24, 24);
            High = Math.Clamp(High, -24, 24);
            MidHz = Math.Clamp(MidHz, 100, 10000);
            LowCutHz = LowCutHz <= 0 ? 0 : Math.Clamp(LowCutHz, 20, 2000);
        }
    }

    public sealed class MasterSettings
    {
        public double VolumeDb { get; set; } = -3;
        public bool Limiter { get; set; } = true;
        public bool DcBlock { get; set; } = true;
        public string Quality { get; set; } = "hq"; // "hq" (48 kHz, sinc, smoothing, exact pitch) or "ds" (32728 Hz, none)
        public Dictionary<string, List<AutoPoint>> Automation { get; set; } = new(); // "volumeDb"

        // version 1's send effects, read once into return tracks (MakerReturn.FromLegacy) and never written again
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? ReverbReturn { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? ReverbSize { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? ReverbDamping { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? ReverbWidth { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? ReverbPreDelayMs { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? ReverbLowCutHz { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? DelayReturn { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? DelayBeats { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? DelayFeedback { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? DelayToneHz { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public bool? DelayPingPong { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? DelayToReverb { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? ChorusReturn { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? ChorusRateHz { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] public double? ChorusDepthMs { get; set; }

        public bool Hq => Quality != "ds";

        public void Normalize()
        {
            VolumeDb = Math.Clamp(VolumeDb, -60, 6);
            Quality = Quality == "ds" ? "ds" : "hq";
            Automation ??= new();
            MixParams.Clamp(Automation, MixParams.Master);
            ReverbReturn = ReverbSize = ReverbDamping = ReverbWidth = ReverbPreDelayMs = ReverbLowCutHz = null;
            DelayReturn = DelayBeats = DelayFeedback = DelayToneHz = DelayToReverb = null;
            DelayPingPong = null;
            ChorusReturn = ChorusRateHz = ChorusDepthMs = null;
        }
    }

    // A return track: what the tracks send to it runs through its effect chain (in order), then its own fader and balance
    // into the master. It can send on to other return tracks too (Sends, by index), never in a loop (BreakCycles).
    public sealed class MakerReturn
    {
        public string Name { get; set; } = "Return";
        public string Color { get; set; } = "#7f8ce0";
        public double VolumeDb { get; set; }
        public double Pan { get; set; }
        public bool Mute { get; set; }
        // solo (as Ableton's): while any return is soloed only the soloed returns reach the master, and the tracks' own
        // sound is silenced (a soloed track still plays) while their sends keep feeding the returns
        public bool Solo { get; set; }
        public List<double> Sends { get; set; } = new();
        public List<MakerDevice> Devices { get; set; } = new();
        public Dictionary<string, List<AutoPoint>> Automation { get; set; } = new(); // "volumeDb", "pan", "send:1", "dev:0:size"

        public double Send(int i) => i >= 0 && i < Sends.Count ? Sends[i] : 0;

        public void Normalize(int returns)
        {
            Name = string.IsNullOrWhiteSpace(Name) ? "Return" : Name;
            Sends ??= new();
            Devices ??= new();
            Automation ??= new();
            VolumeDb = Math.Clamp(VolumeDb, -60, 6);
            Pan = Math.Clamp(Pan, -1, 1);
            while (Sends.Count < returns) Sends.Add(0);
            if (Sends.Count > returns) Sends.RemoveRange(returns, Sends.Count - returns);
            for (int i = 0; i < Sends.Count; i++) Sends[i] = Math.Clamp(Sends[i], 0, 1);
            if (Devices.Count > 8) Devices.RemoveRange(8, Devices.Count - 8);
            foreach (var d in Devices) d.Normalize();
            MixParams.Clamp(Automation, MixParams.Return(this, returns));
        }

        // a return can't send to itself, and sends that would close a loop (A -> B -> A) are dropped, later ones first,
        // so the buses always run in one order with no feedback between them
        public static void BreakCycles(List<MakerReturn> returns)
        {
            int n = returns.Count;
            var edges = new List<int>[n];
            for (int i = 0; i < n; i++) edges[i] = new();
            bool Reaches(int from, int to)
            {
                var seen = new bool[n];
                var stack = new Stack<int>();
                stack.Push(from);
                while (stack.Count > 0)
                {
                    int x = stack.Pop();
                    if (x == to) return true;
                    if (seen[x]) continue;
                    seen[x] = true;
                    foreach (int y in edges[x]) stack.Push(y);
                }
                return false;
            }
            for (int i = 0; i < n; i++)
                for (int j = 0; j < n; j++)
                {
                    if (returns[i].Send(j) <= 0) continue;
                    if (i == j || Reaches(j, i)) { returns[i].Sends[j] = 0; continue; }
                    edges[i].Add(j);
                }
        }

        // the order the buses run in: a return comes after every return that sends to it
        public static int[] Order(List<MakerReturn> returns)
        {
            int n = returns.Count;
            var done = new bool[n];
            var order = new List<int>();
            void Visit(int i, int depth)
            {
                if (done[i] || depth > n) return;
                for (int j = 0; j < n; j++)
                    if (j != i && returns[j].Send(i) > 0) Visit(j, depth + 1);
                if (!done[i]) { done[i] = true; order.Add(i); }
            }
            for (int i = 0; i < n; i++) Visit(i, 0);
            return order.ToArray();
        }

        static MakerDevice Dev(string type, params (string, double)[] values)
        {
            var d = new MakerDevice { Type = type };
            foreach (var (k, v) in values) d.Params[k] = v;
            d.Normalize();
            return d;
        }

        static double Db(double gain) => gain <= 0.001 ? -60 : 20 * Math.Log10(gain);

        // A Reverb, B Delay (which also feeds the reverb), C Chorus: version 1's fixed effects, with its settings
        public static List<MakerReturn> FromLegacy(MasterSettings m)
        {
            double dRet = m.DelayReturn ?? 0.7;
            var list = new List<MakerReturn>
            {
                new()
                {
                    Name = "Reverb", Color = "#4fa3e0", VolumeDb = Db(m.ReverbReturn ?? 0.8),
                    Devices = { Dev("reverb", ("size", m.ReverbSize ?? 0.6), ("damping", m.ReverbDamping ?? 0.45), ("width", m.ReverbWidth ?? 1),
                        ("preDelayMs", m.ReverbPreDelayMs ?? 12), ("lowCutHz", m.ReverbLowCutHz ?? 120)) },
                },
                new()
                {
                    Name = "Delay", Color = "#e0a54f", VolumeDb = Db(dRet),
                    Devices = { Dev("delay", ("beats", m.DelayBeats ?? 0.75), ("feedback", m.DelayFeedback ?? 0.35), ("toneHz", m.DelayToneHz ?? 4500),
                        ("pingPong", m.DelayPingPong ?? true ? 1 : 0)) },
                    // version 1 fed the reverb before the delay's return level; this send comes after the fader
                    Sends = { Math.Clamp((m.DelayToReverb ?? 0.2) / Math.Max(dRet, 0.05), 0, 1), 0, 0 },
                },
                new()
                {
                    Name = "Chorus", Color = "#6fe0a5", VolumeDb = Db(m.ChorusReturn ?? 0.8),
                    Devices = { Dev("chorus", ("rateHz", m.ChorusRateHz ?? 0.6), ("depthMs", m.ChorusDepthMs ?? 3)) },
                },
            };
            foreach (var r in list) r.Normalize(list.Count);
            return list;
        }

        public static List<MakerReturn> Defaults() => FromLegacy(new MasterSettings());
    }

    // one effect in a return track's chain; Params by the device type's FxParam keys (MakerDevices)
    public sealed class MakerDevice
    {
        public string Type { get; set; } = "reverb";
        public bool On { get; set; } = true;
        public Dictionary<string, double> Params { get; set; } = new();

        public double Get(string key) => Params.TryGetValue(key, out double v) ? v : MakerDevices.Default(Type, key);

        public void Normalize()
        {
            Params ??= new();
            if (!MakerDevices.Types.TryGetValue(Type ?? "", out var spec)) return; // a newer file's device: kept, bypassed
            var clean = new Dictionary<string, double>();
            foreach (var p in spec.Params)
                clean[p.Key] = p.Clamp(Params.TryGetValue(p.Key, out double v) ? v : p.Default);
            Params = clean;
        }
    }
}
