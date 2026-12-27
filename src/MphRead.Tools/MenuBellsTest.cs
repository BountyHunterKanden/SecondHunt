using System;
using System.Reflection;
using MphRead.Entities;
using MphRecomp.Holiday;

namespace MphRead
{
    // -menubellstest: HOLIDAY MODE's sleigh bells stay off in the menus (owner 2026-12-10: "no sleigh bells in the editor
    // they shouldnt play in the menu at all"). The HUD editor's roomless view and an indoor-only backdrop arena (Gorea
    // Prison) each step their frames with holiday mode on: PASS when the bells' target stays 0 and the scene is logged as
    // a menu scene. Before the fix both read as "indoor only, bells always on".
    // -menubellstest control: the same with the menu mark taken off again, to show the old ringing (expect FAIL)
    internal static class MenuBellsTest
    {
        static readonly FieldInfo s_target = typeof(HolidayBells).GetField("_target", BindingFlags.NonPublic | BindingFlags.Static)!;

        public static void Run(string[] args)
        {
            if (!ToolPaths.UseDesktopExtraction())
            {
                return;
            }
            bool pass = true;
            _control = args.Length > 1 && args[1] == "control";
            HolidaySnow.Apply("on");
            HolidayBells.Apply();
            pass &= Case("HUD editor view (no room)", () => MphRecomp.Campaign.CampaignHost.StartHudView(Hunter.Samus, 1920, 1080));
            pass &= Case("backdrop Gorea Prison (indoor only)", () => MphRecomp.Campaign.CampaignHost.StartMenuBackdrop("Gorea Prison", 1920, 1080));
            Console.WriteLine($"menubellstest: {(pass ? "PASS" : "FAIL")}");
            Environment.ExitCode = pass ? 0 : 1;
        }

        static bool _control;

        static bool Case(string what, Func<MphRecomp.Campaign.CampaignHost> start)
        {
            var host = start();
            if (_control)
            {
                object table = typeof(HolidayBells).GetField("_menuScenes", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!;
                table.GetType().GetMethod("Remove")!.Invoke(table, new object[] { host.Scene });
            }
            float most = 0;
            PlayerEntity.HostSpawnAtOnce = true;
            for (int i = 0; i < 300; i++)
            {
                host.Step(default);
                most = MathF.Max(most, (float)s_target.GetValue(null)!);
            }
            PlayerEntity.HostSpawnAtOnce = false;
            bool ok = most == 0;
            Console.WriteLine($"menubellstest: {what}: room {host.Scene.RoomId}, bells target at most {most} over 300 frames -> {(ok ? "PASS" : "FAIL")}");
            return ok;
        }
    }

    // -bellloops <folder>: every imported song with sleigh bells in <folder> (tracks/<name>/ as the import keeps them, and
    // EchoesArenaMusic/*.dsp as the Echoes arenas play them): its loop start as the music player sees it and the second
    // the stream seconds its first bells ring on, to check against docs/HOLIDAY_BELLS.md's grid
    internal static class BellLoopsCheck
    {
        public static void Run(string[] args)
        {
            string root = args[1];
            foreach (MphRecomp.PrimeMusic.Track t in MphRecomp.PrimeMusic.TrackCatalog.All)
            {
                if (!System.IO.Directory.Exists(MphRecomp.PrimeMusic.TrackCatalog.Folder(root, t.Name))) continue;
                MphRecomp.PrimeMusic.IMusicStream m = MphRecomp.PrimeMusic.TrackCatalog.Open(root, t);
                Print(t.Name, HolidayBells.For(m), m.Loops ? m.LoopStart : 0, m.SampleRate, m.Loops ? m.LoopEnd : m.SampleCount);
            }
            string echoes = System.IO.Path.Combine(root, "EchoesArenaMusic");
            if (System.IO.Directory.Exists(echoes))
            {
                foreach (string file in System.IO.Directory.GetFiles(echoes, "*.dsp"))
                {
                    var s = new MphRecomp.Import.Retro.RetroStream(System.IO.File.ReadAllBytes(file));
                    HolidayBells.Tag(s, file);
                    Print("EchoesArena_" + System.IO.Path.GetFileNameWithoutExtension(file), HolidayBells.For(s),
                        s.Loops ? s.LoopStart : 0, s.SampleRate, s.Loops ? s.LoopEnd : s.SampleCount);
                }
            }
        }

        static void Print(string name, HolidayBells.Song? song, int loopStart, int rate, int loopEnd)
        {
            if (song == null) return;
            double ls = loopStart / (double)rate;
            // where the bells ring, through the player's own path (Voices.Times from 10 s after the loop start, as
            // StreamMusicPlayer feeds it): the first hits in stream seconds
            var voices = new HolidayBells.Voices(song, loopStart: ls);
            double from = ls + 10;
            voices.Times(from, from + 60 / song.Bpm * song.Bpb * 2, 0, rate);
            var ringing = (System.Collections.IList)typeof(HolidayBells.Voices).GetField("_ringing", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(voices)!;
            var hits = new System.Collections.Generic.List<string>();
            foreach (object r in ringing) hits.Add((from + (long)r.GetType().GetField("Item1")!.GetValue(r)! / (double)rate).ToString("F4"));
            Console.WriteLine($"bellloops: {name} loop {ls:F4}-{loopEnd / (double)rate:F3} rate {rate} pattern {song.Pattern} bpm {song.Bpm} "
                + $"bpb {song.Bpb} t0 {song.T0:F4} nudge {song.NudgeMs} hits {string.Join(",", hits)}");
        }
    }
}
