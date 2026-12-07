using System;
using System.Globalization;
using System.IO;

namespace MphRecomp.Replay
{
    // Replay clipping (SecondHunt issue 18, owner 2026-12-03): a part of a replay kept as a replay of its own. A replay is
    // the match's inputs from its start, played again exactly (exact or refused), so a clip keeps the steps up to its end
    // and says where it starts (Options "clip.from"); the viewer opens it there and shows only that part (MatchReplay.cs).
    // It needs no keyframes of its own: a sidecar keyframe fits every replay whose first steps are its own
    // (ReplayPrep.PrefixHash, sidecar v4), and a clip has the match's key, so a clip of a prepared replay seeks at once.
    // "clip.*" options aren't settings: ReplayPlayer.CheckAfterStart skips them. An older build refuses a clip there
    // ("setting clip.from doesn't exist in this build") rather than play it from the match's start.
    public static class ReplayClip
    {
        public const string Prefix = "clip.";
        // the step the clip starts at (the match's own numbering)
        public const string FromKey = "clip.from";
        // the steps the whole match had (for the record: what it was cut from)
        public const string OfKey = "clip.of";
        // a clip is at least a second
        public const int MinSteps = 60;

        public static bool IsClipKey(string key) => key.StartsWith(Prefix, StringComparison.Ordinal);

        public static bool IsClip(ReplayFile file) => file.Options.ContainsKey(FromKey);

        // where the replay starts showing: a clip's first step, else 0 (stepCount: the file's steps, for a header-only read)
        public static int From(ReplayFile file, int stepCount = -1)
        {
            if (!file.Options.TryGetValue(FromKey, out string? v)
                || !int.TryParse(v, NumberStyles.None, CultureInfo.InvariantCulture, out int from)) return 0;
            int steps = stepCount >= 0 ? stepCount : file.Steps.Count;
            return Math.Clamp(from, 0, Math.Max(0, steps - 1));
        }

        // steps from..to of `source` as a new replay: the steps before `to` (the match plays from its start), the network
        // events, shot checks and kill marks they hold, and where the clip starts. Throws ArgumentException for a range
        // shorter than MinSteps or outside the file.
        public static ReplayFile Cut(ReplayFile source, int from, int to)
        {
            int count = source.Steps.Count;
            if (from < 0 || to > count || to - from < MinSteps)
            {
                throw new ArgumentException($"a clip needs at least a second inside the replay ({from}..{to} of {count})");
            }
            // a copy through the file's own writer and reader: everything the format carries, in the layout it was saved in
            var ms = new MemoryStream();
            source.Write(ms);
            ms.Position = 0;
            ReplayFile clip = ReplayFile.Read(ms);
            clip.Steps.RemoveRange(to, clip.Steps.Count - to);
            clip.NetEvents.RemoveAll(e => e.Step >= to); // (an event's step is the one it comes before)
            clip.ShotChecks.RemoveAll(c => c.Step >= to);
            clip.Marks.RemoveAll(m => m.Step > to); // (a mark's step is the count of steps played when it happened)
            if (to < count)
            {
                clip.Complete = false; // (it stops before the match's end; ReplayInfo says "clip", not "ended early")
                clip.Places.Clear(); // how the match ended isn't in it
            }
            int of = source.Options.TryGetValue(OfKey, out string? was)
                && int.TryParse(was, NumberStyles.None, CultureInfo.InvariantCulture, out int whole) ? whole : count;
            clip.Options[FromKey] = from.ToString(CultureInfo.InvariantCulture);
            // the source's camera path (a clip of a clip), kept for the clip's range
            if (source.Options.ContainsKey(ReplayDirector.OptionKey))
            {
                var kept = ReplayDirector.Within(ReplayDirector.Of(source), from, to);
                if (kept.Count > 0) clip.Options[ReplayDirector.OptionKey] = ReplayDirector.Write(kept);
                else clip.Options.Remove(ReplayDirector.OptionKey);
            }
            clip.Options[OfKey] = of.ToString(CultureInfo.InvariantCulture);
            return clip;
        }

        // "1:20 - 1:45" (a step's clock in the match)
        public static string Range(int from, int to) => $"{Clock(from)} - {Clock(to)}";

        public static string Clock(int step)
        {
            int seconds = step / 60;
            return $"{seconds / 60}:{seconds % 60:00}";
        }
    }
}
