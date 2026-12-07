using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using MphRecomp.MusicMaker;

namespace MphRead
{
    // Music Studio: a LOCAL web page, laid out like a DAW (Ableton / Pro Tools), for making original songs from the game's
    // own instruments (docs/MUSIC_MAKER.md). The page edits a MakerSong; this server does the real playback with the same
    // MakerRenderer the game would use (the DS sequencer + our mixer and effects) and streams it to the page in float PCM
    // chunks, so what plays in the studio is what the game plays. Mixer moves apply live (/api/mix); note edits restart
    // playback at the playhead (/api/play). Songs save as .shsong (note data only) in Documents\SecondHunt Music.
    // Local only: every sound is read from the user's own import.
    // Run: MphRead.Tools.dll -musicstudio [port]   then open http://localhost:<port>/
    internal static class MusicStudio
    {
        static string _web = "", _songs = "";
        static MakerLibrary _lib = null!;
        static Dictionary<string, MakerLibrary.Program> _programs = new();

        // the one playing session (the page plays one song at a time; requests are handled one by one)
        static MakerRenderer? _play;
        static MakerSong? _playSong;
        static int _playId;

        public static void Run(string[] args)
        {
            if (!ToolPaths.UseDesktopExtraction()) return;
            string repo = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
            _web = Path.Combine(repo, "src", "MphRead.Tools", "MusicStudio");
            _songs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "SecondHunt Music");
            Directory.CreateDirectory(_songs);
            var sw = Stopwatch.StartNew();
            _lib = MakerLibrary.Shared();
            foreach (var b in _lib.Banks)
                foreach (var p in b.Programs)
                    _programs[$"{b.Symbol}:{p.Number}"] = p;
            int port = args.Length > 1 && int.TryParse(args[1], out int pt) ? pt : 8768;
            var listener = new HttpListener();
            listener.Prefixes.Add($"http://localhost:{port}/");
            listener.Start();
            Console.WriteLine($"Music Studio: http://localhost:{port}/  ({_lib.Banks.Count} banks, {_programs.Count} programs, "
                + $"read in {sw.ElapsedMilliseconds} ms; songs: {_songs}; page files: {_web})");
            while (true)
            {
                var ctx = listener.GetContext();
                // a preview renders a whole sound (up to ~16 s of audio, 0.2-0.4 s of work) on its own renderer and only
                // reads the shared library, so it runs off this loop: the playing song's chunks never wait behind it (the
                // slice editor's sample reads and note finding too)
                string ap = ctx.Request.Url?.AbsolutePath ?? "";
                if (ap == "/api/audition" || ap.StartsWith("/api/slice/")) Task.Run(() => Serve(ctx));
                else Serve(ctx);
            }
        }

        static void Serve(HttpListenerContext ctx)
        {
            try { Handle(ctx); }
            catch (Exception ex)
            {
                Console.WriteLine($"  {ctx.Request.Url?.PathAndQuery}: {ex}");
                try { Reply(ctx, 500, "text/plain", Encoding.UTF8.GetBytes(ex.Message)); } catch { }
            }
        }

        static void Handle(HttpListenerContext ctx)
        {
            string path = ctx.Request.Url!.AbsolutePath;
            var q = ctx.Request.QueryString;
            bool post = ctx.Request.HttpMethod == "POST";
            switch (path)
            {
                case "/api/library": Json(ctx, Library()); return;
                case "/api/devices": Json(ctx, Devices()); return;
                case "/api/normalize" when post: // an older or hand-edited song in today's shape (version 1 -> return tracks)
                    Reply(ctx, 200, "application/json; charset=utf-8", Encoding.UTF8.GetBytes(MakerSong.FromJson(Body(ctx)).ToJson()));
                    return;
                case "/api/templates": Json(ctx, MakerTemplates.List.Select(t => new { id = t.Id, name = t.Name })); return;
                case "/api/template": Song(ctx, MakerTemplates.Make(q["id"] ?? "empty", _lib)); return;
                case "/api/songs":
                    Json(ctx, new
                    {
                        folder = _songs,
                        songs = Directory.GetFiles(_songs, "*.shsong").OrderByDescending(File.GetLastWriteTimeUtc)
                            .Select(f => new { name = Path.GetFileNameWithoutExtension(f), modified = File.GetLastWriteTime(f).ToString("yyyy-MM-dd HH:mm") }),
                    });
                    return;
                case "/api/load":
                    Song(ctx, MakerSong.Load(SongPath(q["name"] ?? "")));
                    return;
                case "/api/save" when post:
                {
                    var song = MakerSong.FromJson(Body(ctx));
                    string file = SongPath(q["name"] ?? song.Title);
                    song.Save(file);
                    Json(ctx, new { path = file, name = Path.GetFileNameWithoutExtension(file) });
                    return;
                }
                case "/api/check" when post:
                {
                    var song = MakerSong.FromJson(Body(ctx));
                    var r = new MakerRenderer(_lib, song);
                    Json(ctx, new { warnings = Warnings(song, r), maxVoices = r.Compiled.MaxVoices });
                    return;
                }
                case "/api/play" when post:
                {
                    using var doc = JsonDocument.Parse(Body(ctx));
                    var song = MakerSong.FromJson(doc.RootElement.GetProperty("song").GetRawText());
                    long from = doc.RootElement.TryGetProperty("fromTick", out var ft) ? ft.GetInt64() : 0;
                    var sw = Stopwatch.StartNew();
                    var r = new MakerRenderer(_lib, song);
                    // a looping song plays from inside its loop; a non-looping one may start in the silence after it
                    bool loops = song.Loop && song.LoopEnd > song.LoopStart;
                    from = Math.Clamp(from, 0, loops ? Math.Max(0, song.EndTick - 1) : song.EndTick + 64 * song.TicksPerBar);
                    r.KeepRolling = true;
                    r.SkipTo(from);
                    _play = r;
                    _playSong = song;
                    _playId++;
                    Json(ctx, new
                    {
                        id = _playId, rate = r.SampleRate, tick = r.SongTick, warnings = Warnings(song, r),
                        maxVoices = r.Compiled.MaxVoices, compileMs = sw.Elapsed.TotalMilliseconds,
                    });
                    return;
                }
                case "/api/pcm":
                    Pcm(ctx, int.Parse(q["id"] ?? "0"), int.Parse(q["frames"] ?? "4800"));
                    return;
                case "/api/mix" when post:
                    if (_play is not null && int.Parse(q["id"] ?? "0") == _playId)
                    {
                        var song = MakerSong.FromJson(Body(ctx));
                        if (song.Master.Hq == _playSong!.Master.Hq) _play.UpdateMix(song);
                    }
                    Json(ctx, new { ok = true });
                    return;
                case "/api/stop" when post:
                    _play = null;
                    _playSong = null;
                    Json(ctx, new { ok = true });
                    return;
                case "/api/log" when post: // the page's errors and self-test results, into this console
                    Console.WriteLine($"  page: {Body(ctx)}");
                    Json(ctx, new { ok = true });
                    return;
                case "/api/audition" when post:
                    Audition(ctx);
                    return;
                case "/api/slice/source":
                case "/api/slice/notes":
                case "/api/slice/measure":
                    SliceApi(ctx, path, q);
                    return;
                case "/api/export" when post:
                {
                    var song = MakerSong.FromJson(Body(ctx));
                    int loops = int.TryParse(q["loops"], out int l) ? Math.Clamp(l, 1, 8) : 2;
                    byte[] wav = MakerExport.RenderWav(_lib, song, loops);
                    ctx.Response.Headers["Content-Disposition"] = $"attachment; filename=\"{SafeName(song.Title)}.wav\"";
                    Reply(ctx, 200, "audio/wav", wav);
                    return;
                }
            }
            string rel = path == "/" ? "index.html" : path.TrimStart('/');
            string page = Path.GetFullPath(Path.Combine(_web, rel));
            if (!page.StartsWith(_web, StringComparison.OrdinalIgnoreCase) || !File.Exists(page)) { Reply(ctx, 404, "text/plain", Encoding.UTF8.GetBytes("not found")); return; }
            string type = Path.GetExtension(page) switch { ".html" => "text/html", ".js" => "text/javascript", ".css" => "text/css", _ => "application/octet-stream" };
            Reply(ctx, 200, type + "; charset=utf-8", File.ReadAllBytes(page));
        }

        // the return tracks' effect devices and their knobs (MakerDevices), and the mixer knobs a lane can automate
        static object Devices() => new
        {
            types = MakerDevices.Types.Select(kv => new
            {
                type = kv.Key, label = kv.Value.Label, help = kv.Value.Help,
                @params = kv.Value.Params.Select(p => new
                {
                    key = p.Key, label = p.Label, min = p.Min, max = p.Max, def = p.Default, unit = p.Unit, log = p.Log, kind = p.Kind,
                    choices = p.Choices is null ? null : p.Choices.Select((v, i) => new object[] { v, p.ChoiceLabels?[i] ?? v.ToString() }),
                }),
            }),
            track = MixParams.Track(0).Select(Mp),
            master = MixParams.Master.Select(Mp),
            maxReturns = MakerSong.MaxReturns,
            defaultReturns = MakerReturn.Defaults(),
        };

        static object Mp(MixParam p) => new { key = p.Key, label = p.Label, min = p.Min, max = p.Max, def = p.Default, unit = p.Unit, log = p.Log };

        static object Library() => new
        {
            sdat = _lib.SdatPath,
            banks = _lib.Banks.Select(b => new
            {
                symbol = b.Symbol, title = b.Title, songs = b.Songs,
                programs = b.Programs.Select(p => new
                {
                    number = p.Number, kind = p.Kind, lowKey = p.LowKey, highKey = p.HighKey, rootKey = p.RootKey,
                    samples = p.Samples, sustains = p.Sustains, name = p.Name,
                    loop = p.Loop is { } l ? new { count = l.Count, stepTicks = l.StepTicks, tempo = l.Tempo, seconds = l.SliceSeconds, fromSong = l.FromSong } : null,
                }),
            }),
        };

        // the next chunk of the playing song: float32 stereo, interleaved; the headers say where the playhead is
        static void Pcm(HttpListenerContext ctx, int id, int frames)
        {
            if (_play is null || id != _playId) { Reply(ctx, 410, "text/plain", Encoding.UTF8.GetBytes("stopped")); return; }
            frames = Math.Clamp(frames, 256, 48000);
            long tickStart = _play.SongTick;
            var buf = new float[frames * 2];
            int n = _play.Render(buf);
            float[] peaks = _play.TakePeaks();
            var h = ctx.Response.Headers;
            h["X-Tick-Start"] = tickStart.ToString();
            h["X-Tick-End"] = _play.SongTick.ToString();
            h["X-Voices"] = _play.Voices.ToString();
            h["X-Done"] = _play.Finished ? "1" : "0";
            h["X-Peaks"] = string.Join(",", peaks.Select(p => p.ToString("0.####", System.Globalization.CultureInfo.InvariantCulture)));
            h["Access-Control-Expose-Headers"] = "*";
            Reply(ctx, 200, "application/octet-stream", MemoryMarshal.AsBytes(buf.AsSpan(0, n * 2)).ToArray());
        }

        // one note on a track's instrument and settings (dry: no sends), for the browser, the piano keys and the
        // computer/MIDI keyboard. Body: { track: {...MakerTrack}, key, velocity, seconds, quality }
        static void Audition(HttpListenerContext ctx)
        {
            using var doc = JsonDocument.Parse(Body(ctx));
            var root = doc.RootElement;
            var track = root.TryGetProperty("track", out var tr)
                ? JsonSerializer.Deserialize<MakerTrack>(tr.GetRawText(), MakerSong.Json) ?? new MakerTrack() : new MakerTrack();
            int key = root.TryGetProperty("key", out var k) ? k.GetInt32() : 60;
            int vel = root.TryGetProperty("velocity", out var v) ? v.GetInt32() : 100;
            double seconds = root.TryGetProperty("seconds", out var s) ? Math.Clamp(s.GetDouble(), 0.05, 8) : 0.6;
            // full: a one-shot plays to the end of its sample (at a low key that's longer: the DS plays a sample slower to
            // pitch it down); a held sound holds for seconds either way
            bool full = root.TryGetProperty("full", out var fu) && fu.ValueKind == JsonValueKind.True;
            string quality = root.TryGetProperty("quality", out var qy) ? qy.GetString() ?? "hq" : "hq";
            bool oneShot = !_lib.SustainsAt(track.Instrument, Math.Clamp(key + track.Transpose, 0, 127));
            if (full && oneShot) seconds = 12;

            var song = new MakerSong { Title = "audition", Tempo = 120, Loop = false };
            song.Master.Quality = quality;
            song.Returns.Clear(); // dry: no return tracks
            track.Clips.Clear();
            track.Automation = new TrackAutomation();
            track.Mute = track.Solo = false;
            track.VolumeDb = 0;
            track.Sends.Clear();
            long len = Math.Max(1, (long)Math.Round(seconds * song.Tempo / 60 * MakerSong.TicksPerBeat));
            track.Clips.Add(new MakerClip { Start = 0, Length = len, Notes = { new MakerNote { Tick = 0, Length = len, Key = key, Velocity = vel } } });
            song.LoopEnd = len;
            song.Tracks.Add(track);
            var r = new MakerRenderer(_lib, song) { KeepRolling = true };
            // the note held for its length, then its own release until the voice has gone silent (a one-shot sample stops
            // by itself at its end); only a sound still going at the cap gets a 50 ms fade
            int cap = (int)((seconds + 4) * r.SampleRate), step = r.SampleRate / 100;
            var buf = new float[(cap + step) * 2];
            int n = 0;
            long noteEnd = len;
            while (n < cap)
            {
                n += r.Render(buf.AsSpan(n * 2, step * 2));
                if (n >= 3 * step && r.Voices == 0 && (oneShot || r.SongTick >= noteEnd)) break;
            }
            if (r.Voices > 0)
            {
                int fade = Math.Min(n, r.SampleRate / 20);
                for (int i = 0; i < fade; i++)
                {
                    float g = (float)i / fade;
                    buf[2 * (n - 1 - i)] *= g;
                    buf[2 * (n - 1 - i) + 1] *= g;
                }
            }
            ctx.Response.Headers["X-OneShot"] = oneShot ? "1" : "0";
            ctx.Response.Headers["X-Rate"] = r.SampleRate.ToString();
            Reply(ctx, 200, "application/octet-stream", MemoryMarshal.AsBytes(buf.AsSpan(0, n * 2)).ToArray());
        }

        // the slice editor (docs/MUSIC_MAKER.md "Slices"): ?bank&program&key picks the sample a key of a program plays.
        //   source:  the sample as float32 mono (headers: rate, root key, its key range, its own loop), for the waveform
        //            and for playing the raw cut in the page
        //   notes:   the notes found in it, each with pitch, purity, stray pitch, clean or why not, and a loop; and the
        //            program's samples (regions) for the sample picker
        //   measure: the same for the user's own cut (&start&end, frames)
        static readonly Dictionary<string, object> _sliceNotes = new();

        static void SliceApi(HttpListenerContext ctx, string path, System.Collections.Specialized.NameValueCollection q)
        {
            string bank = q["bank"] ?? "";
            int program = int.TryParse(q["program"], out int pg) ? pg : -1;
            int key = int.TryParse(q["key"], out int k) ? Math.Clamp(k, 0, 127) : 60;
            if (MakerSlice.Source(_lib, bank, program, key) is not { } src)
            {
                Reply(ctx, 404, "text/plain", Encoding.UTF8.GetBytes("no sample at that key"));
                return;
            }
            var wav = src.Wave;
            switch (path)
            {
                case "/api/slice/source":
                {
                    var h = ctx.Response.Headers;
                    h["X-Rate"] = wav.SampleRate.ToString();
                    h["X-Root"] = src.Part.NoteNumber.ToString();
                    h["X-Low"] = src.Part.LowNote.ToString();
                    h["X-High"] = src.Part.HighNote.ToString();
                    h["X-Loop"] = wav.Loop != 0 ? wav.LoopOffset.ToString() : "-1";
                    h["Access-Control-Expose-Headers"] = "*";
                    Reply(ctx, 200, "application/octet-stream", MemoryMarshal.AsBytes(wav.Data).ToArray());
                    return;
                }
                case "/api/slice/notes":
                {
                    string ck = $"{bank}:{program}:{src.Part.LowNote}";
                    object? notes;
                    lock (_sliceNotes)
                        _sliceNotes.TryGetValue(ck, out notes);
                    if (notes is null)
                    {
                        notes = MakerSlice.FindNotes(wav);
                        lock (_sliceNotes) _sliceNotes[ck] = notes;
                    }
                    Json(ctx, new { rate = wav.SampleRate, frames = wav.Data.Length, notes, regions = MakerSlice.Regions(_lib, bank, program) });
                    return;
                }
                default:
                {
                    int start = int.TryParse(q["start"], out int a) ? a : 0;
                    int end = int.TryParse(q["end"], out int b) ? b : wav.Data.Length;
                    bool loop = q["loop"] != "0";
                    Json(ctx, MakerSlice.MeasureRange(wav, start, end, loop));
                    return;
                }
            }
        }

        // what the DS will do differently from what the page shows: missing sounds, keys a program doesn't cover, more
        // notes at once than the voices that can play them
        static List<string> Warnings(MakerSong song, MakerRenderer r)
        {
            var list = new List<string>();
            long end = song.EndTick;
            var pulse = new List<(long, int)>();
            var noise = new List<(long, int)>();
            var all = new List<(long, int)>();
            for (int i = 0; i < song.Tracks.Count; i++)
            {
                var t = song.Tracks[i];
                var notes = SseqCompiler.Notes(t, end);
                string name = $"\"{t.Name}\"";
                if (r.Programs[i] < 0)
                {
                    list.Add($"{name}: instrument {t.Instrument.Bank} {t.Instrument.Program} isn't in this import (the track is silent)");
                    continue;
                }
                if (t.Instrument.Kind == "rom" && _programs.TryGetValue($"{t.Instrument.Bank}:{t.Instrument.Program}", out var p))
                {
                    int outside = notes.Count(n => n.Key + t.Transpose < p.LowKey || n.Key + t.Transpose > p.HighKey);
                    if (outside > 0)
                        list.Add($"{name}: {outside} note(s) outside the instrument's keys {MakerLibrary.Note(p.LowKey)}-{MakerLibrary.Note(p.HighKey)} (silent)");
                }
                var edges = t.Instrument.Kind switch { "square" => pulse, "noise" => noise, _ => null };
                foreach (var n in notes)
                {
                    edges?.Add((n.Tick, 1));
                    edges?.Add((n.Tick + n.Length, -1));
                    all.Add((n.Tick, 1));
                    all.Add((n.Tick + n.Length, -1));
                }
            }
            int pMax = Peak(pulse), nMax = Peak(noise), aMax = Peak(all);
            if (pMax > 6) list.Add($"up to {pMax} PSG pulse notes at once: the DS has 6 pulse voices (extra notes steal or drop)");
            if (nMax > 2) list.Add($"up to {nMax} PSG noise notes at once: the DS has 2 noise voices");
            if (aMax > 16) list.Add($"up to {aMax} notes at once: the DS has 16 voices (lower-priority notes drop; releases also hold voices)");
            if (song.Tracks.Count == 0) list.Add("no tracks");
            return list;
        }

        static int Peak(List<(long Tick, int Delta)> edges)
        {
            edges.Sort((a, b) => a.Tick != b.Tick ? a.Tick.CompareTo(b.Tick) : a.Delta.CompareTo(b.Delta));
            int now = 0, max = 0;
            foreach (var e in edges) max = Math.Max(max, now += e.Delta);
            return max;
        }

        static string SafeName(string name)
        {
            var chars = (name ?? "").Trim().Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray();
            string s = new string(chars).Trim('.', ' ');
            return s.Length == 0 ? "Untitled" : s.Length > 80 ? s[..80] : s;
        }

        static string SongPath(string name) => Path.Combine(_songs, SafeName(name) + ".shsong");

        static string Body(HttpListenerContext ctx)
        {
            using var sr = new StreamReader(ctx.Request.InputStream, Encoding.UTF8);
            return sr.ReadToEnd();
        }

        static void Song(HttpListenerContext ctx, MakerSong song) => Reply(ctx, 200, "application/json", Encoding.UTF8.GetBytes(song.ToJson()));

        static void Reply(HttpListenerContext ctx, int status, string type, byte[] body)
        {
            ctx.Response.StatusCode = status;
            ctx.Response.ContentType = type;
            ctx.Response.Headers["Cache-Control"] = "no-store";
            ctx.Response.ContentLength64 = body.Length;
            if (ctx.Request.HttpMethod != "HEAD") ctx.Response.OutputStream.Write(body);
            ctx.Response.OutputStream.Close();
        }

        static void Json(HttpListenerContext ctx, object o) => Reply(ctx, 200, "application/json", JsonSerializer.SerializeToUtf8Bytes(o, MakerSong.Json));
    }
}
