using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using MphRecomp.Replay;

namespace MphRead
{
    // -replayoldreleasetest [folder of .mphreplay files] [mode=proof|keyframes]: the replay gate (owner 2026-12-11, "Yes, go
    // ahead"; MphRecomp Replay/ReplayProof.cs). A replay plays on this build once this build has seen it play exactly:
    //   1. no refusal by the version that recorded it (the 12-10 0.5.2..0.5.x rule and the game logic version are gone,
    //      but a modded match, which can't be checked headless, keeps the version check);
    //   2. a match saved here plays at once; a friend's / opened file is greyed (Pending) until checked; a check that
    //      plays it exactly ungreys it, one that differs greys it for good; a match running stops the check (cancelled);
    //   3. with a folder: each file copied into a scratch data folder as a shared one, greyed, then checked by the menus'
    //      own job (ReplayProof.RunJob), and its verdict printed (a drifting one must end greyed, an exact one playable).
    internal static class ReplayOldReleaseTest
    {
        public static void Run(string[] args)
        {
            int fails = 0;
            void Expect(bool ok, string what)
            {
                Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what);
                if (!ok) fails++;
            }
            Trace.Listeners.Clear(); // (MphRead's Debug.Asserts would end this Debug process; the app is a Release build)
            if (!ToolPaths.UseDesktopExtraction()) return;
            MphRecomp.Arenas.EchoesArena.Register(Paths.FileSystem);
            string mode = args.FirstOrDefault(a => a.StartsWith("mode="))?[5..] == "keyframes" ? ReplayProof.Keyframes : ReplayProof.Proof;
            string golden = Path.Combine(ReplayTest.GoldenDir(), "battle-combat-hall-samus" + ReplayLibrary.Extension);
            ReplayFile g = ReplayFile.Load(golden);

            // 1. no refusal by version
            foreach (int sim in new[] { 6, 13, 21, ReplayFile.CurrentSimVersion, 99 })
            {
                foreach (string build in new[] { "0.4.2-beta", "0.5.3-beta", "0.6.2-beta", "dev", "" })
                {
                    ReplayFile h = ReplayFile.Load(golden);
                    h.SimVersion = sim;
                    h.Build = build;
                    Expect(ReplayPlayer.CheckBeforeStart(h) == null, $"sim {sim}, '{build}': not refused by its version");
                }
            }
            ReplayFile modded = ReplayFile.Load(golden);
            modded.Mods.Add(new ReplayMod { Id = "m", Version = "1" });
            modded.SimVersion = ReplayFile.CurrentSimVersion - 1;
            Expect(ReplayPlayer.CheckBeforeStart(modded) is string mv && mv.Contains("game logic version"), "a modded match from another game logic version: still refused (it can't be checked headless)");

            // 2. the gate on one data folder
            string data = Path.Combine(Path.GetTempPath(), "mph-gate-test");
            if (Directory.Exists(data)) Directory.Delete(data, recursive: true);
            Directory.CreateDirectory(data);
            ReplayData.ReplaysRoot = data;
            string mine = ReplayLibrary.Save(data, ReplayFile.Load(golden), new DateTime(2026, 12, 11, 12, 0, 0));
            Expect(ReplayLibrary.Describe(mine, false) is { PlaysHere: true, Pending: false }, "a match saved here plays at once");
            string friends = ReplayLibrary.SaveShared(data, File.ReadAllBytes(golden), "a friend");
            ReplayInfo waiting = ReplayLibrary.Describe(friends, false);
            Expect(waiting is { PlaysHere: false, Pending: true }, "a friend's replay is greyed until checked: " + waiting.Refused);
            string served = ReplayLibrary.Save(data, ReplayFile.Load(golden), new DateTime(2026, 12, 11, 12, 1, 0), playedHere: false);
            Expect(ReplayLibrary.Describe(served, false).Pending, "a served copy taken later from the mailbox is greyed until checked");
            // a match running: the check stops at once, nothing settled
            ReplayProof.MatchBegan(data);
            var wait = Stopwatch.StartNew();
            while (!ReplayProof.MatchRunning(data) && wait.ElapsedMilliseconds < 3000) System.Threading.Thread.Sleep(20);
            Expect(ReplayProof.MatchRunning(data), "the match lock is seen");
            string? during = ReplayProof.RunJob(data, ReplayFile.Load(friends), friends, "", ReplayProof.Proof);
            Expect(during == "cancelled" && ReplayLibrary.Describe(friends, false).Pending, "a check during a match stops: " + during);
            ReplayProof.MatchEnded();
            Expect(!ReplayProof.MatchRunning(data), "the match lock let go");
            // the check proves it
            var sw = Stopwatch.StartNew();
            string? proven = ReplayProof.RunJob(data, ReplayFile.Load(friends), friends, "", ReplayProof.Proof, l => Console.WriteLine("         " + l));
            Expect(proven == null && ReplayLibrary.Describe(friends, false).PlaysHere, $"the check proves an exact one ({sw.Elapsed.TotalSeconds:0.0} s): {proven ?? "proven"}");
            // keyframes mode: proven and its sidecar complete (instant seek)
            string kfPath = ReplayLibrary.SaveShared(data, File.ReadAllBytes(Path.Combine(ReplayTest.GoldenDir(), "bounty-fault-line-weavel" + ReplayLibrary.Extension)), "kf");
            ReplayFile kf = ReplayFile.Load(kfPath);
            string sidecar = ReplayPrep.SidecarPath(data, kf);
            sw.Restart();
            string? kfDone = ReplayProof.RunJob(data, kf, kfPath, sidecar, ReplayProof.Keyframes, l => Console.WriteLine("         " + l));
            Expect(kfDone == null && ReplayLibrary.Describe(kfPath, false).PlaysHere && !ReplayPrep.NeedsPrep(sidecar, kf),
                $"keyframes mode proves it and leaves its keyframes complete ({sw.Elapsed.TotalSeconds:0.0} s, {kf.Steps.Count} steps): {kfDone ?? "proven"}");
            // the keyframes budget counts this build's sidecars only (an update leaves the last build's behind, never read again)
            string otherBuild = Path.Combine(ReplayPrep.Dir(data), "0000000000000000" + ReplayPrep.Extension);
            using (var w = new BinaryWriter(File.Create(otherBuild), System.Text.Encoding.UTF8))
            {
                w.Write(System.Text.Encoding.ASCII.GetBytes("MPHKFS1\0"));
                w.Write(4);
                w.Write("another build");
                w.Write(new byte[1 << 20]);
            }
            Expect(KeyframeSidecar.OfThisBuild(sidecar) && !KeyframeSidecar.OfThisBuild(otherBuild),
                "the keyframes budget tells this build's sidecar from another build's");
            Expect(ReplayProof.ModeFor(data, 36000, "during") == ReplayProof.Keyframes && ReplayProof.ModeFor(data, 36000, "off") == ReplayProof.Proof
                && ReplayProof.ModeFor(data, 300, "during") == ReplayProof.Proof, "keyframes for a long match, proof only when PREPARE is off or it's short");

            // a drifting one: greyed for good
            string bad = ReplayLibrary.SaveShared(data, File.ReadAllBytes(golden), "drift");
            ReplayFile badFile = ReplayFile.Load(bad);
            int at = badFile.Steps.Count / 2;
            ReplayStep st = badFile.Steps[at];
            st.Checksum ^= 0x5A5A5A5Au;
            badFile.Steps[at] = st;
            badFile.Save(bad);
            string? drift = ReplayProof.RunJob(data, ReplayFile.Load(bad), bad, "", ReplayProof.Proof);
            ReplayInfo badInfo = ReplayLibrary.Describe(bad, false);
            Expect(drift != null && badInfo is { PlaysHere: false, Pending: false }, "a drifting one is greyed for good: " + badInfo.Refused);
            // a mark written on a play-through that later differs: the failure wins
            ReplayVerdict.MarkFailed(mine, ReplayFile.Load(mine), 120);
            Expect(ReplayLibrary.Describe(mine, false) is { PlaysHere: false, Pending: false }, "seen to differ later: refused, not playable");

            // 3. real files
            if (args.Length >= 2 && Directory.Exists(args[1]))
            {
                foreach (string path in Directory.GetFiles(args[1], "*.mphreplay").OrderBy(p => p))
                {
                    string copy = ReplayLibrary.SaveShared(data, File.ReadAllBytes(path), "test");
                    ReplayInfo before = ReplayLibrary.Describe(copy, false);
                    string build = before.Header?.Build ?? "?";
                    if (!before.Pending)
                    {
                        Console.WriteLine($"  {Path.GetFileName(path)} ({build}, sim {before.Header?.SimVersion}): refused up front: {before.Refused}");
                        continue;
                    }
                    ReplayFile f = ReplayFile.Load(copy);
                    string kfSide = mode == ReplayProof.Keyframes ? ReplayPrep.SidecarPath(data, f) : "";
                    sw.Restart();
                    string? r = ReplayProof.RunJob(data, f, copy, kfSide, mode);
                    ReplayInfo after = ReplayLibrary.Describe(copy, false);
                    Console.WriteLine($"  {Path.GetFileName(path)} ({build}, sim {f.SimVersion}, {f.Steps.Count} steps, {sw.Elapsed.TotalSeconds:0.0} s): "
                        + (after.PlaysHere ? "PLAYS" : "GREYED: " + after.Refused) + (r != null ? $" [{r}]" : ""));
                    Expect(!after.Pending, $"{Path.GetFileName(path)}: settled");
                }
            }
            // 4. samestart=<a>,<b>: two matches from the same start (one sidecar key, ReplayPrep.Key's first steps): with a's
            // keyframes kept, b's live prepare (as the match is played) must go on from where they part, not wait for a's
            // last keyframe (Odin 12-11: the match's own keyframes held back to its end, REPLAYSELFTEST's seek 2.4 s)
            if (args.FirstOrDefault(x => x.StartsWith("samestart="))?[10..].Split(',') is [string sa, string sb])
            {
                ReplayFile fa = ReplayFile.Load(sa), whole = ReplayFile.Load(sb), fb = ReplayFile.Load(sb);
                int parts = 0;
                while (parts < Math.Min(fa.Steps.Count, whole.Steps.Count) && fa.Steps[parts].Checksum == whole.Steps[parts].Checksum) parts++;
                string side = ReplayPrep.SidecarPath(data, fa);
                Directory.CreateDirectory(Path.GetDirectoryName(side)!);
                Expect(ReplayPrep.Key(fa) == ReplayPrep.Key(whole), $"samestart: one sidecar key (they part at step {parts})");
                Expect(ReplayPrep.Run(fa, side, log: l => { }) == null, "samestart: a prepared");
                fb.Steps.RemoveRange(ReplayPrep.KeySteps, fb.Steps.Count - ReplayPrep.KeySteps);
                int resumedAt = -1, fedAt = -1;
                var swb = Stopwatch.StartNew();
                string? rb = ReplayPrep.Run(fb, side, more: () =>
                {
                    if (fb.Steps.Count >= whole.Steps.Count) return false;
                    fb.Steps.Add(whole.Steps[fb.Steps.Count]);
                    return true;
                }, log: l =>
                {
                    if (l.StartsWith("going on from the keyframe at step ") && int.TryParse(l[35..].Split(' ')[0], out int at))
                    {
                        resumedAt = at;
                        fedAt = fb.Steps.Count;
                    }
                });
                Console.WriteLine($"  samestart: b went on from step {resumedAt} with {fedAt} of {whole.Steps.Count} steps in, {swb.Elapsed.TotalSeconds:0.0} s");
                Expect(rb == null, "samestart: b prepared: " + (rb ?? "ok"));
                Expect(resumedAt > 0 && resumedAt <= parts && fedAt <= parts + ReplayPrep.Every,
                    $"samestart: b went on from a's keyframes once it parted (at {parts}), not at a's end");
            }
            try { Directory.Delete(data, recursive: true); } catch (IOException) { }
            Console.WriteLine(fails == 0 ? "replay gate test: PASS" : $"replay gate test: {fails} FAIL");
            Environment.ExitCode = fails == 0 ? 0 : 1;
        }
    }
}
