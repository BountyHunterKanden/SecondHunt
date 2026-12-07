using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MphRecomp.Multiplayer;
using MphRecomp.Replay;

namespace MphRead
{
    // The replay theater's camera path (Core ReplayDirector.cs, docs/REPLAY_MODE.md "Theater"):
    //   -replaydirectortest [<replay with a camera path>]
    //       checks the path's maths (the camera sits on each key at its step, glides between free keys without
    //       overshooting or jumping, turns the short way round, cuts at seat keys, holds after the last key), its text
    //       (Write/Read round trip, junk and other versions refused), Within (a clip keeps its range's keys, the one in
    //       effect at its start moved there with the pose it has then), then saves a golden replay's clip with a path as
    //       the replay bar's SAVE does and checks the clip keeps it, a clip of the clip trims it, and the clip still plays
    //       exactly (the path is drawing only). With a file, also prints its path. Exit 0 = all pass.
    internal static partial class ReplayTest
    {
        public static void DirectorTest(string[] args)
        {
            var fails = new List<string>();
            void Check(bool ok, string what)
            {
                Console.WriteLine($"{(ok ? "PASS" : "FAIL")}   {what}");
                if (!ok) fails.Add(what);
            }
            static DirectorKey Free(int step, float x, float yaw, float fov = ReplayDirector.DefaultFov, float speed = 1)
                => new DirectorKey { Step = step, Shot = DirectorShot.Free, X = x, Y = 2, Z = -x, Yaw = yaw, Pitch = 0.1f, Fov = fov, Speed = speed };

            // the maths
            var keys = new List<DirectorKey> { Free(100, 0, 0), Free(200, 10, 0.5f, 60), Free(400, 30, 1.0f, 40, 0.5f),
                new DirectorKey { Step = 500, Shot = DirectorShot.ThirdPerson, Seat = 2 }, Free(600, -5, 0) };
            Check(ReplayDirector.Sample(new List<DirectorKey>(), 50) == null, "no keys: no director camera");
            bool onKeys = keys.Where(k => k.Shot == DirectorShot.Free).All(k => ReplayDirector.Sample(keys, k.Step) is DirectorSample s
                && Math.Abs(s.X - k.X) < 1e-4 && Math.Abs(s.Yaw - k.Yaw) < 1e-4 && Math.Abs(s.Fov - k.Fov) < 1e-3);
            Check(onKeys, "the camera sits on each free key at its step");
            Check(ReplayDirector.Sample(keys, 20) is DirectorSample b && b.X == 0 && b.Key == 0, "before the first key: the first key's camera");
            double worstJump = 0, lo = double.MaxValue, hi = double.MinValue;
            float prev = 0;
            for (double st = 100; st <= 400; st += 0.25)
            {
                DirectorSample s = ReplayDirector.Sample(keys, st)!.Value;
                if (st > 100) worstJump = Math.Max(worstJump, Math.Abs(s.X - prev));
                prev = s.X;
                lo = Math.Min(lo, s.X);
                hi = Math.Max(hi, s.X);
            }
            Check(lo >= -1e-4 && hi <= 30 + 1e-4, $"the glide stays between its keys (x {lo:0.###}..{hi:0.###} of 0..30)");
            Check(worstJump < 0.2, $"the glide never jumps (largest move in a quarter step {worstJump:0.###})");
            var midA = ReplayDirector.Sample(keys, 150)!.Value;
            Check(midA.X > 0 && midA.X < 10 && midA.Fov < ReplayDirector.DefaultFov && midA.Fov > 60, "half way, the spot and lens are between the keys");
            Check(ReplayDirector.Sample(keys, 550) is DirectorSample seat && seat.Shot == DirectorShot.ThirdPerson && seat.Seat == 2,
                "a seat key cuts to that player");
            Check(ReplayDirector.Sample(keys, 399.9) is DirectorSample sp && sp.Speed == 1 && ReplayDirector.Sample(keys, 400)!.Value.Speed == 0.5f,
                "a key's speed starts at its step");
            Check(ReplayDirector.Sample(keys, 9000) is DirectorSample end && end.X == -5 && end.Key == 4, "after the last key: it holds");
            // short way round: from just under +pi to just over -pi is a small turn through pi, not a spin through 0
            var wrap = new List<DirectorKey> { Free(0, 0, 3.0f), Free(100, 0, -3.0f) };
            float wy = ReplayDirector.Sample(wrap, 50)!.Value.Yaw;
            Check(Math.Abs(Math.Abs(wy) - MathF.PI) < 0.05, $"it turns the short way round (half way yaw {wy:0.###}, not near 0)");

            // the text
            string text = ReplayDirector.Write(keys);
            List<DirectorKey>? back = ReplayDirector.Read(text);
            Check(back != null && ReplayDirector.Write(back) == text && back.Count == keys.Count
                && back.Zip(keys).All(p => p.First.Step == p.Second.Step && p.First.Shot == p.Second.Shot && p.First.X == p.Second.X
                    && p.First.Yaw == p.Second.Yaw && p.First.Fov == p.Second.Fov && p.First.Seat == p.Second.Seat && p.First.Speed == p.Second.Speed),
                "a path reads back exactly as written");
            Check(ReplayDirector.Read("2;" + text[2..]) == null && ReplayDirector.Read("1;5,0,x") == null && ReplayDirector.Read("1;5,0,NaN,0,0,0,0,78,-1,-1,1") == null
                && ReplayDirector.Read("") == null, "junk, another version and a broken key are refused");
            var put = keys.Select(k => k.Copy()).ToList();
            ReplayDirector.Put(put, Free(210, 99, 0), near: 30);
            Check(put.Count == keys.Count && put[1].X == 99, "a key placed on another replaces it");

            // a clip's range
            List<DirectorKey> within = ReplayDirector.Within(keys, 150, 520);
            var at150 = ReplayDirector.Sample(keys, 150)!.Value;
            Check(within.Count == 4 && within[0].Step == 150 && Math.Abs(within[0].X - at150.X) < 1e-4 && within[3].Shot == DirectorShot.ThirdPerson,
                "a clip keeps its range's keys, the one in effect at its start moved there as it is then");
            Check(ReplayDirector.Within(keys, 650, 700).Count == 1 && ReplayDirector.Within(keys, 0, 50).Count == 0,
                "after the last key the last one carries in; before the first, none");

            // a clip saved with a path, from a golden replay
            string? golden = Goldens.Select(g => Path.Combine(GoldenDir(), g.Name + ReplayLibrary.Extension))
                .FirstOrDefault(p => File.Exists(p) && MatchArenas.Find(ReplayFile.Load(p).Settings.Arena) != null);
            if (golden == null || !Setup())
            {
                Check(false, "no golden replay with its arena installed to save a clip from");
            }
            else
            {
                ReplayFile file = ReplayFile.Load(golden);
                int count = file.Steps.Count, from = count * 3 / 10, to = count * 8 / 10;
                var path = new List<DirectorKey> { Free(from - 60, 0, 0), Free(from + 120, 5, 1), new DirectorKey { Step = from + 240, Shot = DirectorShot.FirstPerson, Seat = 1 },
                    Free(to + 30, 9, 2) };
                string dir = Path.Combine(Path.GetTempPath(), "mph-director");
                if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
                Directory.CreateDirectory(dir);
                string clipPath = ReplayLibrary.SaveClip(dir, golden, file, from, to, new DateTime(2026, 12, 3, 12, 0, 0), path);
                ReplayFile clip = ReplayFile.Load(clipPath);
                List<DirectorKey> saved = ReplayDirector.Of(clip);
                Check(saved.Count == 3 && saved[0].Step == from && saved[2].Shot == DirectorShot.FirstPerson,
                    $"the saved clip keeps its camera path ({saved.Count} keys)");
                string inner = ReplayLibrary.SaveClip(dir, clipPath, clip, from + 180, to, new DateTime(2026, 12, 3, 12, 0, 1));
                List<DirectorKey> innerKeys = ReplayDirector.Of(ReplayFile.Load(inner));
                Check(innerKeys.Count == 2 && innerKeys[0].Step == from + 180 && innerKeys[1].Step == from + 240,
                    $"a clip of the clip trims the path to its range ({innerKeys.Count} keys)");
                string bare = ReplayLibrary.SaveClip(dir, golden, file, from, to, new DateTime(2026, 12, 3, 12, 0, 2), new List<DirectorKey>());
                Check(!ReplayFile.Load(bare).Options.ContainsKey(ReplayDirector.OptionKey), "a clip saved with no keys has no path");
                ReplayVerify.Result verified = ReplayVerify.Run(clip);
                Check(verified.Exact, "the clip with a path still plays exactly: " + verified.Verdict);
                Directory.Delete(dir, recursive: true);
            }

            if (args.Length > 1 && File.Exists(args[1]))
            {
                List<DirectorKey> its = ReplayDirector.Of(ReplayFile.Load(args[1]));
                Console.WriteLine($"{Path.GetFileName(args[1])}: {its.Count} camera keys");
                foreach (DirectorKey k in its)
                {
                    Console.WriteLine($"       step {k.Step}: {k.Shot} seat {k.Seat} at ({k.X:0.#}, {k.Y:0.#}, {k.Z:0.#}) yaw {k.Yaw * 180 / MathF.PI:0} pitch {k.Pitch * 180 / MathF.PI:0} "
                        + $"lens {k.Fov:0} look {k.LookAt} speed {ReplayDirector.SpeedText(k.Speed)}");
                }
            }
            Console.WriteLine(fails.Count == 0 ? "PASS: the theater's camera path" : $"FAIL: {fails.Count} checks");
            Environment.ExitCode = fails.Count == 0 ? 0 : 1;
        }
    }
}
