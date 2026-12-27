using System;
using System.IO;
using System.Linq;
using MphRecomp.Multiplayer;
using MphRecomp.Online;
using MphRecomp.Replay;

namespace MphRead
{
    // -replayyouseattest [folder of .mphreplay files]: which seat REPLAYS calls "you" (ReplayInfo.LocalSeat, 12-11, unprimed's
    // report: a replay AB shared showed AB's seat as "you", so they looked like a player in a match they weren't in).
    // A replay this device saved: the seat it played, whatever the friend codes say. One from someone else (replays/shared/):
    // only the seat with this device's friend code, none when it wasn't in the match (no "you", no win/loss).
    // Builds its own files in a temp folder; with a folder, each file there is also read as shared and its seats printed.
    internal static class ReplayYouSeatTest
    {
        public static void Run(string[] args)
        {
            int fails = 0;
            void Expect(bool ok, string what)
            {
                Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what);
                if (!ok) fails++;
            }
            string dir = Path.Combine(Path.GetTempPath(), "replayyouseat-" + Guid.NewGuid().ToString("N")[..8]);
            try
            {
                Directory.CreateDirectory(ReplayLibrary.RecentDir(dir));
                // no identity yet (never went online): a shared file has no "you"
                byte[] sent = Build(ownSeat: 4, codes: new[] { "111111111111", "222222222222", "333333333333", "444444444444", "555555555555" });
                ReplayLibrary.SaveShared(dir, sent, "sender");
                ReplayInfo none = ReplayLibrary.List(dir).Single(i => i.Shared);
                Expect(none.LocalSeat == -1 && none.LocalPlace == null, $"shared, never online: no \"you\" ({none.LocalSeat}), no win/loss");

                OnlineIdentity me = OnlineIdentity.Create();
                me.Save(dir);
                string mine = me.FriendCode;

                // A: saved here (the sender's own file): its own seat, whatever the codes
                File.WriteAllBytes(Path.Combine(ReplayLibrary.RecentDir(dir), "20261122-161814 Battle own" + ReplayLibrary.Extension), sent);
                // C: shared, this device was seat 2; E: shared, no identities (offline / older file); D: saved here, no identities
                ReplayLibrary.SaveShared(dir, Build(ownSeat: 0, codes: new[] { "111111111111", "222222222222", mine, "444444444444" }), "friend");
                ReplayLibrary.SaveShared(dir, Build(ownSeat: 1, codes: null), "offline");
                File.WriteAllBytes(Path.Combine(ReplayLibrary.RecentDir(dir), "20261122-161815 Battle offline" + ReplayLibrary.Extension), Build(ownSeat: 1, codes: null));
                // F: saved here by a served match host (no seat of its own): the seat with this device's code
                File.WriteAllBytes(Path.Combine(ReplayLibrary.RecentDir(dir), "20261122-161816 Battle served" + ReplayLibrary.Extension),
                    Build(ownSeat: -1, codes: new[] { "111111111111", "222222222222", "333333333333", mine }, servedHost: true));

                var list = ReplayLibrary.List(dir);
                ReplayInfo own = list.Single(i => !i.Shared && i.Title.EndsWith("own"));
                ReplayInfo sharedOut = list.Single(i => i.Shared && i.Title.Contains("sender"));
                ReplayInfo sharedIn = list.Single(i => i.Shared && i.Title.Contains("friend"));
                ReplayInfo sharedOld = list.Single(i => i.Shared && i.Title.Contains("offline"));
                ReplayInfo ownOld = list.Single(i => !i.Shared && i.Title.EndsWith("offline"));
                ReplayInfo served = list.Single(i => !i.Shared && i.Title.EndsWith("served"));

                Expect(own.LocalSeat == 4 && own.LocalPlace == 4 && own.IsOwnSeat(4), $"saved here: seat 5 is \"you\" ({own.LocalSeat}), its place shown");
                Expect(sharedOut.LocalSeat == -1 && sharedOut.LocalPlace == null && !Enumerable.Range(0, 5).Any(sharedOut.IsOwnSeat),
                    $"shared, not in it: no \"you\" ({sharedOut.LocalSeat}), no win/loss, no seat counted as this device's");
                Expect(sharedIn.LocalSeat == 2 && sharedIn.LocalPlace == 2 && sharedIn.IsOwnSeat(2) && !sharedIn.IsOwnSeat(0),
                    $"shared, in it as seat 3: seat 3 is \"you\" ({sharedIn.LocalSeat}), not the sender's seat 1");
                Expect(sharedOld.LocalSeat == -1, $"shared, no friend codes in it: no \"you\" ({sharedOld.LocalSeat})");
                Expect(ownOld.LocalSeat == 1, $"saved here, no friend codes in it: its own seat 2 ({ownOld.LocalSeat})");
                Expect(served.LocalSeat == 3, $"saved here by a served host: the seat with this device's code, 4 ({served.LocalSeat})");
            }
            finally
            {
                try { Directory.Delete(dir, recursive: true); } catch (IOException) { }
            }

            if (args.Length >= 2 && Directory.Exists(args[1]))
            {
                if (!ToolPaths.UseDesktopExtraction()) return; // reading a real file looks up its arena's game files
                foreach (string path in Directory.GetFiles(args[1], "*" + ReplayLibrary.Extension).OrderBy(p => p))
                {
                    ReplayInfo info = ReplayLibrary.Describe(path, pinned: false) with { Shared = true, MyCode = "000000000000" };
                    string seats = string.Join(", ", Enumerable.Range(0, info.Players.Count)
                        .Select(s => (info.Identity(s)?.Name ?? info.Players[s].Nickname ?? "?") + (s == info.LocalSeat ? " (you)" : "")));
                    Console.WriteLine($"  {Path.GetFileName(path)}: saved by seat {(info.Header?.ViewerSeat ?? -1) + 1}; as a stranger's shared file: {seats}");
                    Expect(info.LocalSeat == -1, $"{Path.GetFileName(path)}: no seat is \"you\" for someone who wasn't in it");
                }
            }
            Console.WriteLine(fails == 0 ? "replay you seat test: PASS" : $"replay you seat test: {fails} FAIL");
            Environment.ExitCode = fails == 0 ? 0 : 1;
        }

        // a header-only replay: players, places by seat (seat N placed N), one identity per seat when codes are given
        private static byte[] Build(int ownSeat, string[]? codes, bool servedHost = false)
        {
            int n = codes?.Length ?? 4;
            var file = new ReplayFile { Complete = true, Net = codes != null ? "online" : "", OwnSeat = ownSeat };
            file.Settings.Mode = MphRead.GameMode.Battle;
            file.Settings.Arena = "MP3 PROVING GROUND";
            file.Settings.LocalSeat = servedHost ? 0 : Math.Max(ownSeat, 0);
            for (int i = 0; i < n; i++)
            {
                file.Settings.Players.Add(new MatchPlayer { Nickname = "P" + (i + 1), Remote = servedHost }); // (a served host: every seat remote, so ReadSettings sets ServedHost)
                file.Places.Add(new ReplayPlace(i, i, 10 - i));
                if (codes != null) file.Identities.Add(new ReplaySeatIdentity(i, codes[i], "P" + (i + 1), null, 1000 + i));
            }
            var bytes = new MemoryStream();
            file.Write(bytes);
            return bytes.ToArray();
        }
    }
}
