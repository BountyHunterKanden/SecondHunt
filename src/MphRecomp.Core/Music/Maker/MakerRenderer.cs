using System;
using System.Collections.Generic;
using System.Linq;
using NCSFPlayer;

namespace MphRecomp.MusicMaker
{
    // Plays a MakerSong: the combined bank (BankBuilder) and the compiled sequence (SseqCompiler) run on NcsfPlay's DS
    // sequencer exactly as a game song does, and each track's voices come out on their own bus (Player.MixFrameLanes) for
    // the mixer: EQ, the track's own effect chain, fader, balance, mute/solo and the sends to the return tracks (each an
    // effect chain, run in send order), then the master (DC block, gain, limiter). Mixer and effect settings change live (UpdateMix), and their
    // automation lanes play here too, smoothly, every 32 samples; notes, instruments and the DS lanes need a new renderer
    // (the studio swaps one in at the playhead).
    //
    // Single-threaded, like the Player it drives. Nothing here is shared with the game's music player.
    public sealed class MakerRenderer
    {
        public int SampleRate { get; }
        public SseqCompiler.Result Compiled { get; }
        public int TrackCount { get; }
        public int[] Programs { get; }
        public long EndTick => Compiled.EndTick;

        // peaks: 16 tracks, master L/R (16, 17), then the return tracks (18..)
        public const int PeakCount = 18 + MakerSong.MaxReturns;
        const int Block = 32;

        readonly MakerSong _song;
        readonly Player _player = new();
        readonly double _tickSamples;
        readonly int _samplesPerTick;
        readonly bool _smoothing;
        readonly float _ease; // one-pole step per block towards a new gain (~8 ms)
        double _tickPhase;
        long _framesOut;
        int _tailFrames = -1;
        int _blockPos = Block;

        // mixer state per track: the knob values (automation writes them), the gains they make, smoothed per block
        readonly double[] _vol = new double[16], _pan = new double[16];
        readonly bool[] _audible = new bool[16];
        readonly TrackEq[] _eqLive = Enumerable.Range(0, 16).Select(_ => new TrackEq()).ToArray();
        readonly bool[] _eqDirty = new bool[16];
        readonly TrackEqFx[] _eq = Enumerable.Range(0, 16).Select(_ => new TrackEqFx()).ToArray();
        readonly Ramp[] _gL = new Ramp[16], _gR = new Ramp[16];
        readonly Ramp[] _dry = new Ramp[16]; // the track's own sound to the master (0 while only returns are soloed)
        readonly Chain[] _chain = Enumerable.Range(0, 16).Select(_ => new Chain()).ToArray();
        double[][] _sendVal = Array.Empty<double[]>();
        Ramp[][] _send = Array.Empty<Ramp[]>();
        readonly float[] _laneL = new float[16], _laneR = new float[16];
        readonly float[] _peaks = new float[PeakCount];

        Bus[] _buses = Array.Empty<Bus>();
        int[] _order = Array.Empty<int>();
        double _masterVol;
        Ramp _mGain;
        int _tempoSet = -1;

        readonly List<(List<AutoPoint> Pts, bool Log, Action<double> Apply)> _lanes = new();
        readonly MasterFx _master;

        struct Ramp
        {
            public float Target, Cur, Start, Step;
            public float At(int k) => Start + Step * k;
        }

        // a track's own effect chain: rebuilt only where its device types changed, so the others' tails ring on
        sealed class Chain
        {
            public string Shape = "";
            public List<MakerDevice> Devs = new();
            public IMakerFx?[] Fx = Array.Empty<IMakerFx?>();
            public bool[] Dirty = Array.Empty<bool>();
            public bool Active; // a device is on: the track runs every sample (its tails ring on after the notes)
        }

        sealed class Bus
        {
            public MakerReturn R = new();
            public IMakerFx?[] Fx = Array.Empty<IMakerFx?>();
            public bool[] FxDirty = Array.Empty<bool>();
            public string Shape = "";
            public double Vol, Pan;
            public double[] SendVal = Array.Empty<double>();
            public Ramp GL, GR, Dry;
            public Ramp[] Send = Array.Empty<Ramp>();
            public float InL, InR;
        }

        public MakerRenderer(MakerLibrary lib, MakerSong song)
        {
            song.Normalize();
            _song = song;
            bool hq = song.Master.Hq;
            SampleRate = hq ? 48000 : 32728;
            _smoothing = hq;
            _ease = (float)(1 - Math.Exp(-Block / (0.008 * SampleRate)));

            var bank = new BankBuilder(lib);
            Programs = song.Tracks.Select(t => bank.Add(t.Instrument)).ToArray();
            bank.Finish();
            Compiled = SseqCompiler.Compile(song, Programs);
            TrackCount = Compiled.TrackSlots.Length;

            _player.ChannelMask = 0xFFFF;
            _player.SampleRate = (uint)SampleRate;
            _player.Interpolation = hq ? Interpolation.Sinc : Interpolation.None;
            _player.Smoothing = hq;
            _player.ExactPitch = hq;
            _player.TrackMutes = 0;
            _player.Begin(Compiled.Sseq, Player.DecibelSquare(127));
            _player.Bank = bank.Bank;
            _player.SetWaveArchive(0, bank.Samples);
            _player.RunTick();

            _tickSamples = (double)Player.TickSeconds * SampleRate;
            _samplesPerTick = (int)Math.Ceiling(_tickSamples);
            if (_smoothing) _player.BeginRamps(_samplesPerTick);

            _master = new MasterFx(SampleRate);
            UpdateMix(song);
            Settle();
        }

        // sequence ticks played so far (counts on through loops)
        public long Ticks => _player.SequenceTicks;

        long Fold(long t)
        {
            if (_song.Loop && _song.LoopEnd > _song.LoopStart && t >= _song.LoopEnd)
                t = _song.LoopStart + (t - _song.LoopStart) % (_song.LoopEnd - _song.LoopStart);
            return t;
        }

        // where in the song the playhead is (folded back into the loop)
        public long SongTick => Fold(_player.SequenceTicks);

        // the song tick being heard now, to a fraction (automation reads it)
        double SongPos()
        {
            long whole = Math.Max(0, _player.SequenceTicks - 1);
            return Fold(whole) + Math.Clamp(_tickPhase / _tickSamples, 0, 1);
        }

        public int Voices => _player.SoundingVoices;

        // true once a non-looping song has ended and its tails have died away
        public bool Finished { get; private set; }

        // the studio's transport: a non-looping song never finishes, the playhead rolls on into silence past its end
        // until the user stops (a DAW's timeline); exports and tests leave it off and stop after the tails
        public bool KeepRolling { get; set; }

        // run the sequencer up to a song tick without making sound (playing from the middle). Held looping notes (pads,
        // PSG) carry on from the playhead, like a DAW's note chase; one-shot hits and releasing notes from before it are
        // dropped (they were never mixed, so they would otherwise all start together at the playhead).
        public void SkipTo(long tick)
        {
            if (_player.SequenceTicks >= tick) return;
            while (_player.SequenceTicks < tick)
                _player.RunTick(); // (on past the end too: the player ticks on after its last lane, see Render)
            _player.EndSkippedVoices();
            if (_smoothing) _player.BeginRamps(_samplesPerTick);
            Settle();
        }

        bool SequenceDone()
        {
            for (int i = 0; i < TrackCount; i++)
                if (_player.GetTrack(i) is not null) return false;
            return true;
        }

        // the mixer, the return tracks and their effects, and the mixer automation, from a song (live while playing)
        public void UpdateMix(MakerSong song)
        {
            if (!ReferenceEquals(song, _song)) song.Normalize();
            int n = Math.Min(song.Tracks.Count, _song.Tracks.Count);
            for (int i = 0; i < n; i++)
            {
                var a = _song.Tracks[i];
                var b = song.Tracks[i];
                a.VolumeDb = b.VolumeDb; a.Pan = b.Pan; a.Mute = b.Mute; a.Solo = b.Solo;
                a.Sends = b.Sends; a.Eq = b.Eq; a.Devices = b.Devices; a.Automation.Mix = b.Automation.Mix;
            }
            _song.Returns = song.Returns;
            _song.Master = song.Master;

            int nr = _song.Returns.Count;
            // return buses: rebuilt only where the chain changed, so the others' tails ring on
            var buses = new Bus[nr];
            for (int r = 0; r < nr; r++)
            {
                var ret = _song.Returns[r];
                string shape = string.Join(",", ret.Devices.Select(d => d.Type));
                var bus = r < _buses.Length && _buses[r].Shape == shape ? _buses[r] : new Bus
                {
                    Shape = shape,
                    Fx = ret.Devices.Select(d => MakerDevices.Create(d.Type, SampleRate)).ToArray(),
                };
                bus.R = ret;
                bus.FxDirty = new bool[ret.Devices.Count];
                if (bus.Send.Length != nr)
                {
                    var old = bus.Send;
                    bus.Send = new Ramp[nr];
                    Array.Copy(old, bus.Send, Math.Min(old.Length, nr));
                }
                bus.SendVal = new double[nr];
                buses[r] = bus;
            }
            _buses = buses;
            _order = MakerReturn.Order(_song.Returns);
            if (_send.Length != 16 || _send[0].Length != nr)
            {
                var old = _send;
                _send = new Ramp[16][];
                for (int i = 0; i < 16; i++)
                {
                    _send[i] = new Ramp[nr];
                    if (i < old.Length) Array.Copy(old[i], _send[i], Math.Min(old[i].Length, nr));
                }
                _sendVal = Enumerable.Range(0, 16).Select(_ => new double[nr]).ToArray();
            }

            // the knob values, then the lanes that drive some of them
            bool solo = _song.Tracks.Any(t => t.Solo);
            _returnSolo = _song.Returns.Any(r => r.Solo);
            for (int i = 0; i < 16; i++)
            {
                var ch = _chain[i];
                if (i >= _song.Tracks.Count)
                {
                    _audible[i] = false;
                    ch.Devs = new();
                    ch.Fx = Array.Empty<IMakerFx?>();
                    ch.Dirty = Array.Empty<bool>();
                    ch.Shape = "";
                    ch.Active = false;
                    continue;
                }
                var t = _song.Tracks[i];
                _audible[i] = !t.Mute && (!solo || t.Solo);
                _dryOn[i] = !_returnSolo || t.Solo;
                string shape = string.Join(",", t.Devices.Select(d => d.Type));
                if (ch.Shape != shape || ch.Fx.Length != t.Devices.Count)
                {
                    ch.Shape = shape;
                    ch.Fx = t.Devices.Select(d => MakerDevices.Create(d.Type, SampleRate)).ToArray();
                }
                ch.Devs = t.Devices;
                ch.Dirty = new bool[t.Devices.Count];
                ch.Active = false;
                for (int d = 0; d < ch.Fx.Length; d++)
                {
                    ch.Fx[d]?.Set(t.Devices[d], TempoNow());
                    if (ch.Fx[d] is not null && t.Devices[d].On) ch.Active = true;
                }
                _vol[i] = t.VolumeDb;
                _pan[i] = t.Pan;
                for (int r = 0; r < nr; r++) _sendVal[i][r] = t.Send(r);
                var e = _eqLive[i];
                (e.Low, e.Mid, e.MidHz, e.High, e.LowCutHz) = (t.Eq.Low, t.Eq.Mid, t.Eq.MidHz, t.Eq.High, t.Eq.LowCutHz);
                _eq[i].Set(e, SampleRate);
            }
            foreach (var bus in _buses)
            {
                bus.Vol = bus.R.VolumeDb;
                bus.Pan = bus.R.Pan;
                for (int r = 0; r < nr; r++) bus.SendVal[r] = bus.R.Send(r);
                for (int d = 0; d < bus.Fx.Length; d++) bus.Fx[d]?.Set(bus.R.Devices[d], TempoNow());
            }
            _masterVol = _song.Master.VolumeDb;
            _master.Limiter = _song.Master.Limiter;
            _master.DcBlock = _song.Master.DcBlock;
            _tempoSet = -1;
            BindLanes();
            _blockPos = Block; // new targets from the next sample
        }

        int TempoNow() => SseqCompiler.TempoAt(_song, SongTick);

        bool _returnSolo;
        readonly bool[] _dryOn = new bool[16];

        void BindLanes()
        {
            _lanes.Clear();
            int nr = _song.Returns.Count;
            for (int i = 0; i < Math.Min(16, _song.Tracks.Count); i++)
            {
                int ti = i;
                foreach (var (key, pts) in _song.Tracks[i].Automation.Mix)
                {
                    if (pts.Count == 0) continue;
                    Action<double>? set = key switch
                    {
                        "volumeDb" => v => _vol[ti] = v,
                        "pan" => v => _pan[ti] = v,
                        "eq.low" => v => { _eqLive[ti].Low = v; _eqDirty[ti] = true; },
                        "eq.mid" => v => { _eqLive[ti].Mid = v; _eqDirty[ti] = true; },
                        "eq.midHz" => v => { _eqLive[ti].MidHz = v; _eqDirty[ti] = true; },
                        "eq.high" => v => { _eqLive[ti].High = v; _eqDirty[ti] = true; },
                        "eq.lowCutHz" => v => { _eqLive[ti].LowCutHz = v; _eqDirty[ti] = true; },
                        _ when key.StartsWith("send:") && int.TryParse(key[5..], out int s) && s < nr => v => _sendVal[ti][s] = v,
                        _ when key.StartsWith("dev:") => DeviceLane(_chain[ti], key),
                        _ => null,
                    };
                    if (set is not null && key.StartsWith("dev:")) { _lanes.Add((pts, LaneLog(_chain[ti].Devs, key), set)); continue; }
                    if (set is not null) _lanes.Add((pts, key == "eq.midHz", set));
                }
            }
            foreach (var bus in _buses)
            {
                var b = bus;
                foreach (var (key, pts) in b.R.Automation)
                {
                    if (pts.Count == 0) continue;
                    if (key == "volumeDb") _lanes.Add((pts, false, v => b.Vol = v));
                    else if (key == "pan") _lanes.Add((pts, false, v => b.Pan = v));
                    else if (key.StartsWith("send:") && int.TryParse(key[5..], out int s) && s < nr) _lanes.Add((pts, false, v => b.SendVal[s] = v));
                    else if (key.StartsWith("dev:"))
                    {
                        string[] parts = key.Split(':', 3);
                        if (parts.Length != 3 || !int.TryParse(parts[1], out int d) || d >= b.R.Devices.Count) continue;
                        var dev = b.R.Devices[d];
                        var p = MakerDevices.Param(dev.Type, parts[2]);
                        if (p is null || !p.Automatable) continue;
                        string pk = parts[2];
                        _lanes.Add((pts, p.Log, v => { dev.Params[pk] = v; b.FxDirty[d] = true; }));
                    }
                }
            }
            if (_song.Master.Automation.TryGetValue("volumeDb", out var mv) && mv.Count > 0)
                _lanes.Add((mv, false, v => _masterVol = v));
        }

        // a track device's knob lane ("dev:<index>:<key>"): writes the knob, the chain re-reads it at the next block
        static Action<double>? DeviceLane(Chain ch, string key)
        {
            string[] parts = key.Split(':', 3);
            if (parts.Length != 3 || !int.TryParse(parts[1], out int d) || d < 0 || d >= ch.Devs.Count || d >= ch.Dirty.Length) return null;
            var dev = ch.Devs[d];
            var p = MakerDevices.Param(dev.Type, parts[2]);
            if (p is null || !p.Automatable) return null;
            string pk = parts[2];
            return v => { dev.Params[pk] = v; ch.Dirty[d] = true; };
        }

        static bool LaneLog(List<MakerDevice> devs, string key)
        {
            string[] parts = key.Split(':', 3);
            return parts.Length == 3 && int.TryParse(parts[1], out int d) && d >= 0 && d < devs.Count && MakerDevices.Param(devs[d].Type, parts[2])?.Log == true;
        }

        static float Gain(double db) => db <= -60 ? 0 : (float)Math.Pow(10, db / 20);

        // automation, then each gain's target, and a ramp for this block
        void BeginBlock()
        {
            if (_lanes.Count > 0)
            {
                double pos = SongPos();
                foreach (var (pts, log, apply) in _lanes) apply(MixParams.ValueAt(pts, pos, log));
                for (int i = 0; i < 16; i++)
                {
                    if (_eqDirty[i]) { _eqDirty[i] = false; _eq[i].Set(_eqLive[i], SampleRate); }
                    var ch = _chain[i];
                    for (int d = 0; d < ch.Dirty.Length; d++)
                        if (ch.Dirty[d]) { ch.Dirty[d] = false; ch.Fx[d]?.Set(ch.Devs[d], TempoNow()); }
                }
                foreach (var bus in _buses)
                    for (int d = 0; d < bus.Fx.Length; d++)
                        if (bus.FxDirty[d]) { bus.FxDirty[d] = false; bus.Fx[d]?.Set(bus.R.Devices[d], TempoNow()); }
            }
            int nr = _buses.Length;
            for (int i = 0; i < TrackCount && i < 16; i++)
            {
                // balance: turning one side down, the other stays at unity
                float g = _audible[i] ? Gain(_vol[i]) : 0;
                double pan = Math.Clamp(_pan[i], -1, 1);
                Step(ref _gL[i], g * (float)Math.Min(1, 1 - pan));
                Step(ref _gR[i], g * (float)Math.Min(1, 1 + pan));
                Step(ref _dry[i], _dryOn[i] ? 1 : 0);
                for (int r = 0; r < nr; r++) Step(ref _send[i][r], (float)Math.Clamp(_sendVal[i][r], 0, 1));
            }
            foreach (var bus in _buses)
            {
                float g = bus.R.Mute ? 0 : Gain(bus.Vol);
                double pan = Math.Clamp(bus.Pan, -1, 1);
                Step(ref bus.GL, g * (float)Math.Min(1, 1 - pan));
                Step(ref bus.GR, g * (float)Math.Min(1, 1 + pan));
                Step(ref bus.Dry, !_returnSolo || bus.R.Solo ? 1 : 0); // a soloed-out return still feeds the returns it sends to
                for (int r = 0; r < nr; r++) Step(ref bus.Send[r], (float)Math.Clamp(bus.SendVal[r], 0, 1));
            }
            Step(ref _mGain, Gain(_masterVol));
        }

        void Step(ref Ramp r, float target)
        {
            r.Target = target;
            r.Start = r.Cur;
            float next = Math.Abs(target - r.Cur) < 1e-5f ? target : r.Cur + (target - r.Cur) * _ease;
            r.Step = (next - r.Cur) / Block;
            r.Cur = next;
        }

        // jump every gain to its target (a fresh start: no fade in)
        void Settle()
        {
            BeginBlock();
            for (int i = 0; i < 16; i++) { Snap(ref _gL[i]); Snap(ref _gR[i]); Snap(ref _dry[i]); }
            foreach (var row in _send) for (int r = 0; r < row.Length; r++) Snap(ref row[r]);
            foreach (var bus in _buses)
            {
                Snap(ref bus.GL);
                Snap(ref bus.GR);
                Snap(ref bus.Dry);
                for (int r = 0; r < bus.Send.Length; r++) Snap(ref bus.Send[r]);
            }
            Snap(ref _mGain);
            _blockPos = Block;
        }

        static void Snap(ref Ramp r)
        {
            r.Cur = r.Start = r.Target;
            r.Step = 0;
        }

        // fills interleaved stereo; returns the frames written (fewer only when a non-looping song has finished)
        public int Render(Span<float> stereo)
        {
            int frames = stereo.Length / 2;
            int tempoNow = TempoNow();
            if (tempoNow != _tempoSet)
            {
                _tempoSet = tempoNow;
                foreach (var bus in _buses)
                    for (int d = 0; d < bus.Fx.Length; d++)
                        if (bus.R.Devices[d].Type == "delay") bus.Fx[d]?.Set(bus.R.Devices[d], tempoNow);
                foreach (var ch in _chain)
                    for (int d = 0; d < ch.Fx.Length; d++)
                        if (ch.Devs[d].Type == "delay") ch.Fx[d]?.Set(ch.Devs[d], tempoNow);
            }
            int nr = _buses.Length;
            for (int f = 0; f < frames; f++)
            {
                if (Finished) return f;
                if (_blockPos >= Block) { BeginBlock(); _blockPos = 0; }
                int k = ++_blockPos;
                Array.Clear(_laneL);
                Array.Clear(_laneR);
                _player.MixFrameLanes(0, _laneL, _laneR);

                float outL = 0, outR = 0;
                for (int i = 0; i < TrackCount; i++)
                {
                    float l0 = _laneL[i], r0 = _laneR[i];
                    var ch = _chain[i];
                    float l, r;
                    if (ch.Active)
                    {
                        // EQ, the track's effects, then the fader (Ableton's order: a fade-out fades the echoes too)
                        l = l0; r = r0;
                        if (_eq[i].On) _eq[i].Process(ref l, ref r);
                        var devs = ch.Devs;
                        for (int d = 0; d < ch.Fx.Length; d++)
                            if (devs[d].On) ch.Fx[d]?.Process(ref l, ref r);
                        l *= _gL[i].At(k);
                        r *= _gR[i].At(k);
                    }
                    else
                    {
                        if (l0 == 0 && r0 == 0) continue;
                        l = l0 * _gL[i].At(k); r = r0 * _gR[i].At(k);
                        if (_eq[i].On) _eq[i].Process(ref l, ref r);
                    }
                    float dry = _dry[i].At(k);
                    outL += l * dry;
                    outR += r * dry;
                    var sends = _send[i];
                    for (int b = 0; b < nr; b++)
                    {
                        float s = sends[b].At(k);
                        if (s <= 0) continue;
                        _buses[b].InL += l * s;
                        _buses[b].InR += r * s;
                    }
                    float p = Math.Max(Math.Abs(l), Math.Abs(r));
                    if (p > _peaks[i]) _peaks[i] = p;
                }

                foreach (int b in _order)
                {
                    var bus = _buses[b];
                    float l = bus.InL, r = bus.InR;
                    bus.InL = bus.InR = 0;
                    var devs = bus.R.Devices;
                    for (int d = 0; d < bus.Fx.Length; d++)
                        if (devs[d].On) bus.Fx[d]?.Process(ref l, ref r);
                    l *= bus.GL.At(k);
                    r *= bus.GR.At(k);
                    float bd = bus.Dry.At(k);
                    outL += l * bd;
                    outR += r * bd;
                    for (int j = 0; j < nr; j++)
                    {
                        float s = bus.Send[j].At(k);
                        if (s <= 0 || j == b) continue;
                        _buses[j].InL += l * s;
                        _buses[j].InR += r * s;
                    }
                    float p = Math.Max(Math.Abs(l), Math.Abs(r));
                    if (18 + b < PeakCount && p > _peaks[18 + b]) _peaks[18 + b] = p;
                }

                _master.OutputGain = _mGain.At(k);
                _master.Process(ref outL, ref outR);
                stereo[2 * f] = outL;
                stereo[2 * f + 1] = outR;
                if (Math.Abs(outL) > _peaks[16]) _peaks[16] = Math.Abs(outL);
                if (Math.Abs(outR) > _peaks[17]) _peaks[17] = Math.Abs(outR);
                _framesOut++;

                _tickPhase += 1;
                if (_tickPhase >= _tickSamples)
                {
                    _tickPhase -= _tickSamples;
                    // the player keeps ticking after the last lane has ended, as the DS's does: its voices still count
                    // down their note lengths and run their releases (without this a note sounding at the end froze
                    // there and held), and the tick count runs on into the silence after the song
                    bool done = SequenceDone();
                    _player.RunTick();
                    if (_smoothing) _player.BeginRamps(_samplesPerTick);
                    if (done && _tailFrames < 0 && !KeepRolling)
                        _tailFrames = SampleRate * 4; // let the release, reverb and delay ring out
                }
                if (_tailFrames >= 0 && --_tailFrames <= 0)
                    Finished = true;
            }
            return frames;
        }

        // the loudest sample per track (16), master L/R (16, 17) and per return track (18..) since the last call, then reset
        public float[] TakePeaks()
        {
            float[] copy = (float[])_peaks.Clone();
            Array.Clear(_peaks);
            return copy;
        }
    }
}
