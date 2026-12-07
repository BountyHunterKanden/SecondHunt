using System;
using System.IO;
using System.Linq;
using MphRecomp.Arenas.Editor;
using MphRecomp.Campaign;
using MphRecomp.Multiplayer;
using MphRecomp.Replay;

namespace MphRead
{
    // -mmsurvey replay: a replay of a custom map carries the map (ReplayFile.Attachments), so it plays on a device that
    // never had it. Records a bot match on a published map, moves to a map maker folder without it ("another device"),
    // then: the list's header-only check, the list keeping the carried map, an exact playback, and a tampered map refused
    internal static class MapReplayTest
    {
        public static void Run(string root)
        {
            int fails = 0;
            void Check(bool ok, string what)
            {
                Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what);
                if (!ok) fails++;
            }
            string dir = Path.GetFullPath(Path.Combine(root, "mapreplay"));
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            string recorder = Path.Combine(dir, "recorder"), viewer = Path.Combine(dir, "viewer"), third = Path.Combine(dir, "third");
            Directory.CreateDirectory(Path.Combine(recorder, "public"));
            MapShare.RootOverride = recorder;
            MapShare.Forget();

            var doc = new MapDocument { Name = "Replay Test" };
            for (int i = 0; i < 4; i++)
            {
                doc.Markers.Add(new MapMarker { Kind = MapMarker.Spawn, X = -12 + 8 * i, Y = 0.5f, Z = 6 * (i % 2) });
            }
            doc.MapVersion = 1;
            MapPublish.Result pub = MapPublish.Publish(doc, TextureLibrary.Load(), Path.Combine(recorder, "public"));
            byte[] map = File.ReadAllBytes(pub.Path);
            string token = MapShare.Token(map);
            MapShare.Register(force: true);
            Check(MapShare.Get(token) != null, "the published map is listed: " + token);

            // record (bots from seat 1; seat 0 stands still)
            MatchSettings settings = MatchSettings.Quick(GameMode.Battle, token, Hunter.Samus, 3, botLevel: 2);
            var rec = new ReplayRecorder(settings, "mapreplay");
            CampaignHost host = CampaignHost.StartMatch(settings);
            rec.Started(host.Scene);
            while (!host.Ended && host.Frame < 1800)
            {
                var input = new CampaignInput();
                host.Step(input);
                rec.Step(input, host.Scene);
            }
            rec.End(host.Ended);
            Check(rec.File.Attachments.Count == 1 && rec.File.Attachments[0].Name == token
                && rec.File.Attachments[0].Bytes.AsSpan().SequenceEqual(map), $"the recording carries the map ({rec.File.Attachments.Sum(a => a.Bytes.Length)} bytes)");
            string path = Path.Combine(dir, "custom.mphreplay");
            rec.File.Save(path);

            // a game arena's recording carries nothing (its file is as before)
            var plain = new ReplayRecorder(MatchSettings.Quick(GameMode.Battle, "MP3 PROVING GROUND", Hunter.Samus, 1), "mapreplay");
            plain.Started(CampaignHost.StartMatch(plain.File.Settings).Scene);
            Check(plain.File.Attachments.Count == 0, "a game arena's recording carries nothing");

            // another device: its map maker folder doesn't have the map
            Directory.CreateDirectory(viewer);
            MapShare.RootOverride = viewer;
            MapShare.Forget();
            MapShare.Register(force: true);
            Check(!MapShare.Known(token), "the viewer doesn't have the map");
            ReplayFile header = ReplayFile.LoadHeader(path, out _);
            Check(header.Attachments.Count == 0 && ReplayPlayer.CheckBeforeStart(header) is string why1 && why1.Contains("isn't on this device"),
                "a header alone is refused (it stops before the map)");
            ReplayInfo info = ReplayLibrary.Describe(path, pinned: false);
            Check(info.PlaysHere, "the list keeps the carried map and offers it: " + (info.Refused ?? "plays"));
            Check(info.Arena == "REPLAY TEST", "the list names it: " + info.Arena);
            Check(Directory.Exists(MapShare.Received!) && Directory.GetFiles(MapShare.Received!, "*" + MapDocument.PublicExtension).Length == 1,
                "the map is kept in received/");

            // play it back
            ReplayFile file = ReplayFile.Load(path);
            string? why = ReplayPlayer.CheckBeforeStart(file);
            int steps = 0;
            if (why == null)
            {
                var player = new ReplayPlayer(file);
                CampaignHost replay = player.Start();
                why = player.CheckAfterStart();
                while (why == null && !replay.Ended && player.TryNext(out CampaignInput input))
                {
                    replay.Step(input);
                    if (!player.Check(replay.Scene))
                    {
                        why = player.Failure ?? $"failed at step {player.FailedAt}";
                        break;
                    }
                    steps++;
                }
                if (why == null && steps != file.Steps.Count) why = $"stopped after {steps} of {file.Steps.Count} steps";
            }
            Check(why == null, $"plays back exactly on the viewer ({steps} steps)" + (why != null ? ": " + why : ""));

            // a third device, the carried map tampered with: not kept, refused
            Directory.CreateDirectory(third);
            MapShare.RootOverride = third;
            MapShare.Forget();
            MapShare.Register(force: true);
            ReplayFile bad = ReplayFile.Load(path);
            byte[] spoiled = (byte[])bad.Attachments[0].Bytes.Clone();
            spoiled[spoiled.Length / 2] ^= 0x55;
            bad.Attachments[0] = new ReplayAttachment(token, spoiled);
            string badPath = Path.Combine(dir, "tampered.mphreplay");
            bad.Save(badPath);
            Check(ReplayPlayer.CheckBeforeStart(ReplayFile.Load(badPath)) is string why2 && why2.Contains("isn't on this device"), "a tampered map is refused");
            Check(!Directory.Exists(MapShare.Received!) || Directory.GetFiles(MapShare.Received!, "*" + MapDocument.PublicExtension).Length == 0, "and not kept");

            MapShare.RootOverride = null;
            MapShare.Forget();
            Directory.Delete(dir, recursive: true);
            Console.WriteLine(fails == 0 ? "map replay: all pass" : $"map replay: {fails} FAIL");
            Environment.ExitCode = fails == 0 ? 0 : 1;
        }
    }
}
