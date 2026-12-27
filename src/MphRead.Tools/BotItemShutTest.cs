using System;
using System.IO;
using MphRead.Entities;
using MphRecomp.Campaign;
using MphRecomp.Multiplayer;
using MphRecomp.Replay;

namespace MphRead
{
    // Mining Plaza's bots passing over the Death Alt behind the shut gate (PlayerAiItemShut.cs) in replay files:
    //   -botitemshuttest <import root>
    // A match with the rule on and one with it off, each saved, loaded and played exact from its file, saved again with the
    // same format, and not exact with the other rule (so the check can tell). Other arenas' files keep their format.
    internal static class BotItemShutTest
    {
        public static int Run(string[] args)
        {
            if (!ToolPaths.UseDesktopExtraction()) return 1;
            MphRecomp.Arenas.EchoesArena.ImportRoot = args[1];
            int fails = 0;
            void Check(bool ok, string what)
            {
                Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {what}");
                if (!ok) fails++;
            }
            static (int Format, ReplayFile File) Again(ReplayFile file)
            {
                using var stream = new MemoryStream();
                file.Write(stream);
                int format = BitConverter.ToUInt16(stream.ToArray(), 8);
                stream.Position = 0;
                return (format, ReplayFile.Read(stream));
            }
            string arena = MatchArenas.Find("ECHOES MINING PLAZA")!.Name;
            // (the other rule only shows when a bot would have picked the shut-off item: a few line-ups, at least one must differ)
            int[] differed = new int[2];
            foreach ((bool? rule, Hunter hunter) in new (bool?, Hunter)[] { (null, Hunter.Samus), (false, Hunter.Samus), (null, Hunter.Weavel), (false, Hunter.Weavel), (null, Hunter.Trace), (false, Hunter.Trace) })
            {
                bool on = rule != false;
                MatchSettings s = MatchSettings.Quick(GameMode.Battle, arena, hunter, 3, botLevel: 2);
                s.TimeLimitSeconds = 300;
                s.PointGoal = 999;
                s.BotItemShut = rule;
                PlayerEntity.HostItemShutCount = 0;
                var recorder = new ReplayRecorder(s, "itemshut");
                CampaignHost host = CampaignHost.StartMatch(s);
                recorder.Started(host.Scene);
                while (!host.Ended && host.Frame < 12000) // (the gate opens at 9000)
                {
                    var input = new CampaignInput();
                    host.Step(input);
                    recorder.Step(input, host.Scene);
                }
                recorder.End(host.Ended);
                int looks = PlayerEntity.HostItemShutCount;
                (int format, ReplayFile file) = Again(recorder.File);
                (int format2, ReplayFile file2) = Again(file);
                Check(format >= 1665 == on && file.Settings.BotItemShut == on, $"{hunter} rule {(on ? "on (default)" : "off")}, {looks} passed over: format {format}, reads back {file.Settings.BotItemShut}");
                Check(format2 == format && file2.Settings.BotItemShut == on, $"  saved again: format {format2}");
                foreach (bool flipped in new[] { false, true })
                {
                    if (flipped) file2.Settings.BotItemShut = !on;
                    var player = new ReplayPlayer(file2);
                    CampaignHost replay = player.Start();
                    string? bad = player.CheckAfterStart();
                    int n = 0;
                    int before = PlayerEntity.HostItemShutCount;
                    while (bad == null && !replay.Ended && player.TryNext(out CampaignInput input))
                    {
                        replay.Step(input);
                        if (!player.Check(replay.Scene)) bad = player.Failure ?? $"failed at step {player.FailedAt}";
                        n++;
                    }
                    string line = $"{n} of {file2.Steps.Count} steps {bad}";
                    if (!flipped) Check(bad == null, $"  plays exact: {line}");
                    else
                    {
                        Console.WriteLine($"       with the other rule ({PlayerEntity.HostItemShutCount - before} passed over): {line}");
                        if (bad != null) differed[on ? 1 : 0]++;
                    }
                }
            }
            Check(differed[1] > 0 && differed[0] > 0, $"the other rule differs: {differed[1]} of 3 recorded on, {differed[0]} of 3 recorded off");
            foreach (string name in new[] { "Combat Hall", "ECHOES PIPELINE", "PRIME MAIN QUARRY" })
            {
                if (MatchArenas.Find(name) is not { } other)
                {
                    Console.WriteLine($"     ({name}: not found, skipped)");
                    continue;
                }
                (int format, ReplayFile file) = Again(new ReplayFile { Settings = MatchSettings.Quick(GameMode.Battle, other.Name, Hunter.Samus, 3) });
                Check(format < 1665 && file.Settings.BotItemShut == false, $"{name}: format {format}, no new stamp");
            }
            Console.WriteLine(fails == 0 ? "PASS: all" : $"FAIL: {fails}");
            return fails == 0 ? 0 : 1;
        }
    }
}
