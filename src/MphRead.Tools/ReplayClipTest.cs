using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using MphRecomp.Campaign;
using MphRecomp.Multiplayer;
using MphRecomp.Replay;

namespace MphRead
{
    // Replay clipping (SecondHunt issue 18, Core ReplayClip.cs):
    //   -replaycliptest [<file>|<golden name>[,..]|all]
    //       cuts 40%..70% of each replay into a clip as the replay bar's CLIP does (ReplayLibrary.SaveClip), then checks:
    //       it's a FAVORITE named "Clip ...", it reads back with its start (whole and header-only), its steps are the
    //       match's to its end, the REPLAYS row says its own length and doesn't say "ended early", it plays exactly from
    //       the start to its end, a clip of the clip keeps the whole match's length, a too-short range is refused; and,
    //       for a replay long enough to prepare, the MATCH's prepared keyframes (a child process, as the app's) cover the
    //       clip, so a viewer loads one at the clip's start and plays the clip from there exactly. Exit 0 = all pass.
    internal static partial class ReplayTest
    {
        public static void ClipTest(string[] args)
        {
            string target = args.Length > 1 && !args[1].Contains('=') ? args[1] : "all";
            if (!Setup()) return;
            var files = new List<string>();
            if (target == "all") files.AddRange(Goldens.Select(g => Path.Combine(GoldenDir(), g.Name + ReplayLibrary.Extension)));
            else if (File.Exists(target)) files.Add(target);
            else files.AddRange(target.Split(',').Select(t => Path.Combine(GoldenDir(), t + ReplayLibrary.Extension)));
            int pass = 0, fail = 0;
            foreach (string path in files)
            {
                ReplayFile file = ReplayFile.Load(path);
                string name = Path.GetFileNameWithoutExtension(path);
                if (MatchArenas.Find(file.Settings.Arena) == null)
                {
                    Console.WriteLine($"SKIP   {name}: arena not installed");
                    continue;
                }
                string? result;
                try
                {
                    result = ClipOne(path, file);
                }
                catch (Exception ex)
                {
                    result = ex.ToString();
                }
                Console.WriteLine($"{(result == null ? "PASS" : "FAIL")}   {name}" + (result != null ? ": " + result : ""));
                if (result == null) pass++; else fail++;
            }
            Console.WriteLine($"{(fail == 0 ? "PASS" : "FAIL")}: {pass}/{pass + fail} replays clip exactly");
            Environment.ExitCode = fail == 0 ? 0 : 1;
        }

        private static string? ClipOne(string path, ReplayFile file)
        {
            int count = file.Steps.Count;
            int from = count * 4 / 10, to = count * 7 / 10;
            if (to - from < ReplayClip.MinSteps) return $"too short to clip ({count} steps)";
            string dir = Path.Combine(Path.GetTempPath(), "mph-clip");
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            Directory.CreateDirectory(dir);
            // (a clip plays only if its match was proven on this build; the goldens are, by -replaygolden)
            ReplayData.ReplaysRoot = dir;
            ReplayVerdict.MarkPlayable(path, file, "test: a golden replay");

            string clipPath = ReplayLibrary.SaveClip(dir, path, file, from, to, new DateTime(2026, 12, 3, 12, 0, 0));
            if (!ReplayLibrary.IsPinned(dir, clipPath)) return "the clip isn't among the favorites (pinned/)";
            ReplayFile clip = ReplayFile.Load(clipPath);
            if (clip.Steps.Count != to) return $"the clip has {clip.Steps.Count} steps, not {to}";
            if (!ReplayClip.IsClip(clip) || ReplayClip.From(clip) != from) return $"the clip starts at {ReplayClip.From(clip)}, not {from}";
            if (ReplayPrep.PrefixHash(clip, to) != ReplayPrep.PrefixHash(file, to)) return "the clip's steps aren't the match's";
            if (clip.Options.Count(o => !ReplayClip.IsClipKey(o.Key)) != file.Options.Count
                || file.Options.Any(o => !clip.Options.TryGetValue(o.Key, out string? v) || v != o.Value)) return "the clip's settings aren't the match's";
            if (clip.Marks.Any(m => m.Step > to) || clip.NetEvents.Any(e => e.Step >= to) || clip.ShotChecks.Any(c => c.Step >= to))
                return "the clip keeps marks or events past its end";
            if (clip.Marks.Count != file.Marks.Count(m => m.Step <= to)) return "the clip lost marks before its end";
            ReplayFile header = ReplayFile.LoadHeader(clipPath, out int headerSteps);
            if (ReplayClip.From(header, headerSteps) != from) return "the header-only read doesn't see the clip's start";
            ReplayInfo info = ReplayLibrary.Describe(clipPath, pinned: true);
            if (!info.IsClip || info.Seconds != (to - from) / 60 || !info.Complete || !info.Title.StartsWith("Clip ", StringComparison.Ordinal))
                return $"the REPLAYS row: clip {info.IsClip}, {info.Seconds} s (not {(to - from) / 60}), complete {info.Complete}, title \"{info.Title}\"";
            if (info.Refused != null) return "the REPLAYS row refuses it: " + info.Refused;
            Console.WriteLine($"       clip {ReplayClip.Range(from, to)} of {ReplayClip.Clock(count)}: \"{info.Title}\", "
                + $"{new FileInfo(clipPath).Length / 1024} KB (the match {new FileInfo(path).Length / 1024} KB)");

            ReplayVerify.Result verified = ReplayVerify.Run(clip);
            if (!verified.Exact) return "the clip from its start: " + verified.Verdict;

            // a clip of the clip: its own start, the whole match's length kept
            string inner = ReplayLibrary.SaveClip(dir, clipPath, clip, from + 60, to, new DateTime(2026, 12, 3, 12, 0, 1));
            ReplayFile innerFile = ReplayFile.Load(inner);
            if (ReplayClip.From(innerFile) != from + 60 || innerFile.Options[ReplayClip.OfKey] != count.ToString(System.Globalization.CultureInfo.InvariantCulture))
                return "a clip of the clip lost its start or the match's length";
            if (ReplayLibrary.TitleOf(inner).StartsWith("Clip Clip", StringComparison.Ordinal)) return "a clip of a clip is named \"Clip Clip\"";
            try
            {
                ReplayClip.Cut(file, from, from + ReplayClip.MinSteps - 1);
                return "a clip under a second was made";
            }
            catch (ArgumentException)
            {
            }

            if (!ReplayPrep.Worth(file))
            {
                Console.WriteLine($"       ({count} steps: too short to prepare, keyframes not checked)");
                return null;
            }
            // the match's keyframes, prepared as the app does (another process), serve the clip
            string sidecar = Path.Combine(dir, ReplayPrep.Key(file) + ReplayPrep.Extension);
            (int code, string output) = RunChild("-replaypreptest", path, "prep=" + sidecar);
            if (code != 0) return "the match's prepare failed: " + output.Split('\n').LastOrDefault(l => l.Trim().Length > 0);
            if (ReplayPrep.Key(clip) != ReplayPrep.Key(file)) return "the clip's keyframe key isn't the match's";
            if (ReplayPrep.SidecarPath(dir, clip) != ReplayPrep.SidecarPath(dir, file)) return "the clip looks for its keyframes elsewhere";
            if (ReplayPrep.NeedsPrep(sidecar, clip)) return "the clip would be prepared again";
            using (KeyframeSidecar? s = KeyframeSidecar.Open(sidecar))
            {
                if (s == null || !s.Covers(clip)) return "the match's keyframes don't cover the clip";
            }
            var player = new ReplayPlayer(clip);
            CampaignHost host = player.Start(collectDrawItems: true, viewWidth: 1280, viewHeight: 720);
            try
            {
                if (player.CheckAfterStart() is string after) return "the viewer refuses the clip: " + after;
                using var kf = new ReplayKeyframes(host, sidecar, clip);
                var sw = Stopwatch.StartNew();
                int at = kf.Before(from);
                if (at < from - 2 * ReplayPrep.Every) return $"the nearest keyframe to the clip's start {from} is at {at}";
                if (!kf.Load(at)) return $"keyframe {at} refused: {kf.LastRefusal}";
                foreach (MphRead.Entities.PlayerEntity p in MphRead.Entities.PlayerEntity.Players) p.HostAfterRestore();
                player.Rewind(at);
                while (player.Position < from && player.TryNext(out CampaignInput input))
                {
                    host.Step(input);
                    if (!player.Check(host.Scene)) return $"the seek to the clip's start differs at step {player.FailedAt}";
                }
                double openMs = sw.Elapsed.TotalMilliseconds;
                while (!host.Ended && player.TryNext(out CampaignInput input))
                {
                    host.Step(input);
                    if (!player.Check(host.Scene)) return $"the clip differs at step {player.FailedAt}";
                }
                if (player.Position != to) return $"the clip stopped at {player.Position}, not {to}";
                Console.WriteLine($"       opened at its start from the match's keyframe at step {at} in {openMs:0} ms; played to its end exactly");
            }
            finally
            {
                host.Dispose();
            }
            return null;
        }
    }
}
