using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using MphRecomp.Multiplayer;
using MphRecomp.Replay;

namespace MphRead
{
    // R7 VIDEO EXPORT (docs/REPLAY_MODE.md; App MatchReplay.Export.cs, Desktop VideoEncoderWindows.cs):
    //   -videoexporttest [<golden name>] [exe=<SecondHunt.exe>] [keep=<dir>]
    //       cuts a 10 s clip from a golden replay (as the bar's CLIP does), has the PC app export it (a background, silent
    //       run: --replay <clip> --videoexport <out.mp4>) three ways -- 1080p with the HUD, 720p without, and 720p with a
    //       DIRECTOR path at 1/2x -- then checks each: the run's numbers (pictures = steps, or 2x steps at 1/2x; sound =
    //       1/60 s a picture) and the MP4 itself (a video and a sound track, the video's sample count = the pictures, its
    //       size, and the two tracks' lengths within 60 ms: AAC's own lead-in is ~21 ms). keep=<dir> keeps the videos
    //       (and a picture from each, <video>.png). Exit 0 = all pass.
    internal static partial class ReplayTest
    {
        public static void VideoExportTest(string[] args)
        {
            if (!Setup()) return;
            string? name = args.Skip(1).FirstOrDefault(a => !a.Contains('='));
            string? exeArg = args.FirstOrDefault(a => a.StartsWith("exe="))?[4..];
            string? keep = args.FirstOrDefault(a => a.StartsWith("keep="))?[5..];
            string exe = exeArg ?? FindDesktopExe();
            if (!File.Exists(exe))
            {
                Console.WriteLine($"FAIL: no SecondHunt.exe at {exe} (build SecondHunt.Desktop Release, or exe=<path>)");
                Environment.ExitCode = 1;
                return;
            }
            string path = "";
            ReplayFile? file = null;
            foreach (var g in Goldens.Where(g => name == null || g.Name == name))
            {
                string p = Path.Combine(GoldenDir(), g.Name + ReplayLibrary.Extension);
                if (!File.Exists(p)) continue;
                ReplayFile f = ReplayFile.Load(p);
                if (MatchArenas.Find(f.Settings.Arena) == null || f.Steps.Count < 1800) continue;
                (path, file) = (p, f);
                break;
            }
            if (file == null)
            {
                Console.WriteLine("FAIL: no golden replay to cut a clip from (arena installed, 30 s or more)");
                Environment.ExitCode = 1;
                return;
            }
            string dir = Path.Combine(Path.GetTempPath(), "mph-videoexport");
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            Directory.CreateDirectory(dir);
            string outDir = keep != null ? Path.GetFullPath(keep) : Path.Combine(dir, "out");
            Directory.CreateDirectory(outDir);
            int from = file.Steps.Count * 4 / 10, to = from + 600;
            string clip = ReplayLibrary.SaveClip(dir, path, file, from, to, new DateTime(2026, 12, 3, 20, 0, 0));
            // the same 10 s with a DIRECTOR path: watching seat 0 in first person at 1/2x from its start
            var keys = new List<DirectorKey> { new() { Step = from, Shot = DirectorShot.FirstPerson, Seat = 0, Speed = 0.5f } };
            string slow = ReplayLibrary.SaveClip(dir, path, file, from, to, new DateTime(2026, 12, 3, 20, 0, 1), keys);
            Console.WriteLine($"clip {ReplayClip.Range(from, to)} of {Path.GetFileNameWithoutExtension(path)}; exporting with {exe}");

            var runs = new (string Label, string Clip, bool Hd, bool Hud, int Speed)[]
            {
                ("1080p, HUD", clip, true, true, 1),
                ("720p, no HUD", clip, false, false, 1),
                ("720p, DIRECTOR 1/2x", slow, false, true, 2),
            };
            int pass = 0, fail = 0;
            foreach (var r in runs)
            {
                string mp4 = Path.Combine(outDir, $"export_{(r.Hd ? 1080 : 720)}_{(r.Hud ? "hud" : "nohud")}_x{r.Speed}.mp4");
                string? result;
                try
                {
                    result = ExportOne(exe, r.Clip, mp4, r.Hd, r.Hud, to - from, r.Speed);
                }
                catch (Exception ex)
                {
                    result = ex.ToString();
                }
                Console.WriteLine($"{(result == null ? "PASS" : "FAIL")}   {r.Label}" + (result != null ? ": " + result : ""));
                if (result == null) pass++; else fail++;
            }
            if (keep == null) Directory.Delete(dir, recursive: true);
            Console.WriteLine($"{(fail == 0 ? "PASS" : "FAIL")}: {pass}/{pass + fail} exports match their clip");
            Environment.ExitCode = fail == 0 ? 0 : 1;
        }

        static string FindDesktopExe()
        {
            string src = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
            return Path.Combine(src, "SecondHunt.Desktop", "bin", "Release", "net9.0-windows", "SecondHunt.exe");
        }

        static string? ExportOne(string exe, string clip, string mp4, bool hd, bool hud, int steps, int framesPerStep)
        {
            string stats = mp4 + ".json";
            File.Delete(mp4);
            File.Delete(stats);
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = false };
            // a background, silent window (--quit-after: DesktopApp's AppOptions): it never takes focus or plays
            foreach (string a in new[] { "--replay", clip, "--videoexport", mp4, "--videoexporthd", hd ? "1" : "0",
                "--videoexporthud", hud ? "1" : "0", "--videoexportshot", "1", "--quit-after", "200000" })
            {
                psi.ArgumentList.Add(a);
            }
            var sw = Stopwatch.StartNew();
            using Process p = Process.Start(psi)!;
            try
            {
                while (!File.Exists(stats))
                {
                    if (p.HasExited) return $"the app closed (exit {p.ExitCode}) before the export finished";
                    if (sw.Elapsed.TotalMinutes > 10) return "no export after 10 minutes";
                    System.Threading.Thread.Sleep(250);
                }
                System.Threading.Thread.Sleep(200); // (the file's writer closing it)
            }
            finally
            {
                if (!p.HasExited)
                {
                    p.Kill();
                    p.WaitForExit();
                }
            }
            using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(stats));
            JsonElement j = doc.RootElement;
            if (!j.GetProperty("ok").GetBoolean()) return "not saved: " + j.GetProperty("error").GetString();
            int frames = j.GetProperty("frames").GetInt32(), ran = j.GetProperty("steps").GetInt32();
            long audio = j.GetProperty("audioFrames").GetInt64();
            int rate = j.GetProperty("audioRate").GetInt32(), w = j.GetProperty("width").GetInt32(), h = j.GetProperty("height").GetInt32();
            long ms = j.GetProperty("ms").GetInt64();
            if (ran != steps) return $"ran {ran} steps, not the clip's {steps}";
            if (frames != steps * framesPerStep) return $"{frames} pictures for {steps} steps (expected {steps * framesPerStep})";
            if (audio != (long)frames * rate / 60) return $"{audio} sound frames for {frames} pictures at {rate} Hz (expected {(long)frames * rate / 60})";
            if ((w, h) != (hd ? (1920, 1080) : (1280, 720))) return $"made at {w}x{h}";
            // the arena's music is in it (also at 1/2x, where the effects are muted as on the bar; and from a clip opened
            // on a prepared keyframe, which once had none)
            int musicPeak = j.GetProperty("musicPeak").GetInt32(), sfxPeak = j.GetProperty("sfxPeak").GetInt32();
            if (musicPeak < 100) return $"no music in it (loudest music sample {musicPeak}, effects {sfxPeak})";
            Mp4Info m = Mp4Info.Read(mp4);
            if (m.Video is not { } v) return "the MP4 has no video track";
            if (m.Audio is not { } a2) return "the MP4 has no sound track";
            if (v.Samples != frames) return $"the MP4 has {v.Samples} pictures, not {frames}";
            if ((m.Width, m.Height) != (w, h)) return $"the MP4's picture is {m.Width}x{m.Height}";
            double vs = v.Seconds, as_ = a2.Seconds;
            if (Math.Abs(vs - frames / 60.0) > 0.02) return $"the video lasts {vs:0.000} s, not {frames / 60.0:0.000}";
            if (Math.Abs(vs - as_) > 0.06) return $"the video lasts {vs:0.000} s, the sound {as_:0.000} s";
            Console.WriteLine($"       {Path.GetFileName(mp4)}: {frames} pictures {w}x{h}, video {vs:0.000} s, sound {as_:0.000} s "
                + $"({a2.Samples} AAC frames, peaks music {musicPeak} effects {sfxPeak}), {new FileInfo(mp4).Length / 1024} KB, made in {ms / 1000.0:0.0} s "
                + $"({frames * 1000.0 / Math.Max(1, ms):0.0} pictures/s)");
            return null;
        }

        // just enough of an MP4's boxes: each track's kind, time scale, length and sample count, and the picture's size
        sealed class Mp4Info
        {
            public sealed record Track(string Kind, uint TimeScale, ulong Duration, uint Samples)
            {
                public double Seconds => TimeScale == 0 ? 0 : Duration / (double)TimeScale;
            }

            public Track? Video, Audio;
            public int Width, Height;

            public static Mp4Info Read(string path)
            {
                byte[] b = File.ReadAllBytes(path);
                var info = new Mp4Info();
                foreach (var (type, start, end) in Boxes(b, 0, b.Length))
                {
                    if (type != "moov") continue;
                    foreach (var (t2, s2, e2) in Boxes(b, start, end))
                    {
                        if (t2 != "trak") continue;
                        string kind = "";
                        uint scale = 0, samples = 0;
                        ulong duration = 0;
                        int tw = 0, th = 0;
                        foreach (var (t3, s3, e3) in Boxes(b, s2, e2))
                        {
                            if (t3 == "tkhd")
                            {
                                // (the size is the box's last 8 bytes, 16.16 fixed point)
                                tw = (int)(U32(b, e3 - 8) >> 16);
                                th = (int)(U32(b, e3 - 4) >> 16);
                            }
                            if (t3 != "mdia") continue;
                            foreach (var (t4, s4, e4) in Boxes(b, s3, e3))
                            {
                                if (t4 == "mdhd")
                                {
                                    bool v1 = b[s4] == 1;
                                    scale = U32(b, s4 + (v1 ? 20 : 12));
                                    duration = v1 ? ((ulong)U32(b, s4 + 24) << 32) | U32(b, s4 + 28) : U32(b, s4 + 16);
                                }
                                else if (t4 == "hdlr")
                                {
                                    kind = Encoding.ASCII.GetString(b, s4 + 8, 4);
                                }
                                else if (t4 == "minf")
                                {
                                    foreach (var (t5, s5, e5) in Boxes(b, s4, e4))
                                    {
                                        if (t5 != "stbl") continue;
                                        foreach (var (t6, s6, _) in Boxes(b, s5, e5))
                                        {
                                            if (t6 == "stsz") samples = U32(b, s6 + 8);
                                        }
                                    }
                                }
                            }
                        }
                        var track = new Track(kind, scale, duration, samples);
                        if (kind == "vide")
                        {
                            info.Video = track;
                            (info.Width, info.Height) = (tw, th);
                        }
                        else if (kind == "soun")
                        {
                            info.Audio = track;
                        }
                    }
                }
                return info;
            }

            // the boxes in [start, end): type, content start, end
            static IEnumerable<(string Type, int Start, int End)> Boxes(byte[] b, int start, int end)
            {
                int at = start;
                while (at + 8 <= end)
                {
                    long size = U32(b, at);
                    string type = Encoding.ASCII.GetString(b, at + 4, 4);
                    int header = 8;
                    if (size == 1)
                    {
                        size = (long)(((ulong)U32(b, at + 8) << 32) | U32(b, at + 12));
                        header = 16;
                    }
                    else if (size == 0)
                    {
                        size = end - at;
                    }
                    if (size < header || at + size > end) yield break;
                    yield return (type, at + header, (int)(at + size));
                    at += (int)size;
                }
            }

            static uint U32(byte[] b, int at) => (uint)(b[at] << 24 | b[at + 1] << 16 | b[at + 2] << 8 | b[at + 3]);
        }
    }
}
