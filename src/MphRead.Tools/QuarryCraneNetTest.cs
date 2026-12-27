using System;
using System.Collections.Generic;
using System.Linq;
using MphRecomp.Arenas;
using MphRead.Entities;
using OpenTK.Mathematics;

namespace MphRead
{
    // Main Quarry's crane top (owner 2026-12-10: the top of the crane where the rope comes from must not be standable):
    //   -quarrycranenet top import=<folder holding arenas/P1_MainQuarry>: the arm's solids, their upward faces, and whether a
    //       player dropped on each place of the arm's top can stand there (parked and swung)
    //   -quarrycranenet stamp: the replay formats (3201 on = the rule, 897 = the top solid), saved, read back and saved again
    public static class QuarryCraneNetTest
    {
        public static void Run(string[] args)
        {
            string mode = args.Skip(1).FirstOrDefault() ?? "";
            if (mode == "top") { Top(args); return; }
            if (mode == "stamp") { Stamp(); return; }
            if (mode == "faces") { Faces(args); return; }
            Console.WriteLine("usage: -quarrycranenet top import=<folder holding arenas/P1_MainQuarry>");
        }

        static void Stamp()
        {
            EchoesArena.EnsureRegistered();
            bool ok = true;
            foreach (bool quarry in new[] { true, false })
            foreach (bool top in new[] { true, false })
            {
                string arena = quarry ? EchoesArena.Find("P1_MainQuarry")!.Room : MphRecomp.Multiplayer.MatchArenas.Find("Combat Hall")!.Name;
                var file = new MphRecomp.Replay.ReplayFile { Settings = MphRecomp.Multiplayer.MatchSettings.Quick(GameMode.Battle, arena, Hunter.Samus, 1, 0) };
                file.Settings.CrateHealthPending = true;
                file.Settings.HyperBeam = false;
                file.Settings.QuarryCraneTop = top ? null : false;
                int want = !quarry ? 129 : top ? 3201 : 897;
                for (int pass = 1; pass <= 2; pass++)
                {
                    using var stream = new System.IO.MemoryStream();
                    file.Write(stream);
                    int format = BitConverter.ToUInt16(stream.ToArray(), 8);
                    stream.Position = 0;
                    file = MphRecomp.Replay.ReplayFile.Read(stream);
                    bool back = file.Settings.QuarryCraneTop ?? true;
                    bool good = format == want && back == (quarry && top) && (file.Settings.ClickBuffer ?? true) && (file.Settings.QuarryMagnet ?? true);
                    ok &= good;
                    Console.WriteLine($"[stamp] {arena}, crane top rule {(top ? "on" : "off")}, save {pass}: format {format}, read back {(back ? "on" : "off")}{(good ? "" : $"  FAIL: want {want}")}");
                }
            }
            Console.WriteLine(ok ? "PASS" : "FAIL");
            if (!ok) Environment.ExitCode = 1;
        }

        static Vector3 V3(float[] a, int i) => new(a[i], a[i + 1], a[i + 2]);

        internal static (MphRecomp.Campaign.CampaignHost Host, MainQuarryCraneEntity Crane)? Start(string[] args, int bots = 0)
        {
            string? import = args.Skip(1).FirstOrDefault(a => a.StartsWith("import="))?[7..];
            if (import == null) { Console.WriteLine("usage: ... import=<folder>"); return null; }
            if (!ToolPaths.UseDesktopExtraction()) return null;
            EchoesArena.ImportRoot = import;
            EchoesArena.EnsureRegistered();
            EchoesArena.RegisterImported(import);
            EchoesArena.Def def = EchoesArena.Find("P1_MainQuarry")!;
            var settings = MphRecomp.Multiplayer.MatchSettings.Quick(GameMode.Battle, def.Room, Hunter.Samus, 1 + bots, 0);
            settings.TimeLimitSeconds = 900;
            if (args.Contains("roof=0")) settings.QuarryCraneTop = false;
            var host = MphRecomp.Campaign.CampaignHost.StartMatch(settings);
            MainQuarryCraneEntity? crane = null;
            foreach (EntityBase e in host.Scene.Entities) if (e is MainQuarryCraneEntity c) crane = c;
            if (crane == null) { Console.WriteLine("crane MISSING\nFAIL"); host.Dispose(); return null; }
            return (host, crane);
        }

        // every upward face of the arm (normal Y over 0.25) above y 30, in the boom's own axes: u from the pivot to the wire's
        // origin (along the boom), w across it
        static void Faces(string[] args)
        {
            if (Start(args) is not { } started) return;
            using var host = started.Host;
            MainQuarryCraneEntity crane = started.Crane;
            float[] arm = MainQuarryCrane.Split(crane.Spot)?.Arm ?? crane.Spot.Tris;
            List<List<int>> solids = MainQuarryCrane.Solids(arm);
            float FacesFrom = float.TryParse(args.FirstOrDefault(a => a.StartsWith("from="))?[5..], out float ff) ? ff : 30;
            float FacesTo = float.TryParse(args.FirstOrDefault(a => a.StartsWith("to="))?[3..], out float ft) ? ft : 99;
            var pivot = new Vector3(crane.Spot.Pivot[0], crane.Spot.Pivot[1], crane.Spot.Pivot[2]);
            Vector3 tip = new(74.72f, 36.75f, -46.12f);
            Vector2 u = (tip - pivot).Xz.Normalized(), w = new(-u.Y, u.X);
            for (int i = 0; i < solids.Count; i++)
            {
                foreach (int k in solids[i])
                {
                    Vector3 a = V3(arm, k), b = V3(arm, k + 3), c = V3(arm, k + 6);
                    Vector3 n = Vector3.Cross(b - a, c - a);
                    if (n.LengthSquared < 1e-12f) continue;
                    n.Normalize();
                    if (n.Y <= 0.25f || (a.Y + b.Y + c.Y) / 3 < FacesFrom || (a.Y + b.Y + c.Y) / 3 > FacesTo) continue;
                    string P(Vector3 v) { Vector2 d = (v - pivot).Xz; return $"(u{Vector2.Dot(d, u):0.00} w{Vector2.Dot(d, w):0.00} y{v.Y:0.00})"; }
                    Console.WriteLine($"  s{i} n(u{Vector2.Dot(n.Xz, u):0.00} w{Vector2.Dot(n.Xz, w):0.00} y{n.Y:0.00}) {P(a)} {P(b)} {P(c)}");
                }
            }
        }

        static void Top(string[] args)
        {
            if (Start(args) is not { } started) return;
            using var host = started.Host;
            MainQuarryCraneEntity crane = started.Crane;
            var input = new MphRecomp.Campaign.CampaignInput { SelectWeapon = BeamType.None };
            PlayerEntity me = PlayerEntity.Players[0];
            for (int f = 0; f < 600 && !(me.LoadFlags.TestFlag(LoadFlags.Spawned) && me.Health > 0 && f > 60); f++) host.Step(input);
            float[] arm = MainQuarryCrane.Split(crane.Spot)?.Arm ?? crane.Spot.Tris;
            List<List<int>> solids = MainQuarryCrane.Solids(arm);
            Console.WriteLine($"arm: {arm.Length / 9} triangles in {solids.Count} solids; pivot {string.Join(" ", crane.Spot.Pivot.Select(v => v.ToString("0.##")))}");
            foreach (MainQuarryCrane.CranePart p in crane.Spot.Parts ?? new())
            {
                Matrix4 m = EchoesTurret.PieceMatrix(p.Left, 0);
                Console.WriteLine($"  part {p.Bone}: origin at rest {m.Row3.X:0.##} {m.Row3.Y:0.##} {m.Row3.Z:0.##}");
            }
            for (int i = 0; i < solids.Count; i++)
            {
                Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
                int up = 0;
                float upLo = float.MaxValue, upHi = float.MinValue;
                foreach (int k in solids[i])
                {
                    Vector3 a = V3(arm, k), b = V3(arm, k + 3), c = V3(arm, k + 6);
                    lo = Vector3.ComponentMin(lo, Vector3.ComponentMin(a, Vector3.ComponentMin(b, c)));
                    hi = Vector3.ComponentMax(hi, Vector3.ComponentMax(a, Vector3.ComponentMax(b, c)));
                    Vector3 n = Vector3.Cross(b - a, c - a);
                    if (n.LengthSquared < 1e-12f) continue;
                    n.Normalize();
                    if (n.Y > 0.25f) { up++; upLo = MathF.Min(upLo, MathF.Min(a.Y, MathF.Min(b.Y, c.Y))); upHi = MathF.Max(upHi, MathF.Max(a.Y, MathF.Max(b.Y, c.Y))); }
                }
                Console.WriteLine($"  solid {i}: {solids[i].Count} tris, {lo.X:0.##} {lo.Y:0.##} {lo.Z:0.##} .. {hi.X:0.##} {hi.Y:0.##} {hi.Z:0.##}; faces up {up}"
                    + (up > 0 ? $" (y {upLo:0.##}..{upHi:0.##})" : ""));
            }
            // swung=1: swing the crane out first (the arm's triangles where its collision is then)
            string state = "parked";
            if (args.Contains("swung=1"))
            {
                crane.Trigger();
                for (int f = 0; f < 60 * 30 && crane.SwingTime >= 0; f++) host.Step(input);
                Matrix4 m = crane.EntityCollision[0]!.Transform;
                arm = (float[])arm.Clone();
                for (int k = 0; k + 2 < arm.Length; k += 3)
                {
                    Vector3 v = Vector3.TransformPosition(new Vector3(arm[k], arm[k + 1], arm[k + 2]), m);
                    arm[k] = v.X; arm[k + 1] = v.Y; arm[k + 2] = v.Z;
                }
                state = $"swung (yaw {crane.Yaw:0.#})";
            }
            // drop a player on a grid over the arm, from 3 above its top: where does she come to stand?
            (Vector3 alo, Vector3 ahi) = MainQuarryCrane.TriBox(arm);
            int stood = 0, tried = 0, held = 0, ground = 0;
            var spots = new List<string>();
            var helds = new List<string>();
            var grounds = new List<string>();
            // on the crane: right above one of its upper faces (any slope), within 2.5 below the player
            bool OnArm(Vector3 p)
            {
                for (int k = 0; k + 8 < arm.Length; k += 9)
                {
                    Vector3 a = V3(arm, k), b = V3(arm, k + 3), c = V3(arm, k + 6);
                    if ((a.Y + b.Y + c.Y) / 3 < 29.6f) continue;
                    float d = (b.X - a.X) * (c.Z - a.Z) - (c.X - a.X) * (b.Z - a.Z);
                    if (MathF.Abs(d) < 1e-6f) continue;
                    float l1 = ((b.X - p.X) * (c.Z - p.Z) - (c.X - p.X) * (b.Z - p.Z)) / d;
                    float l2 = ((c.X - p.X) * (a.Z - p.Z) - (a.X - p.X) * (c.Z - p.Z)) / d;
                    float l3 = 1 - l1 - l2;
                    if (l1 < -0.05f || l2 < -0.05f || l3 < -0.05f) continue;
                    float y = l1 * a.Y + l2 * b.Y + l3 * c.Y;
                    if (y <= p.Y + 0.5f && y >= p.Y - 2.5f) return true;
                }
                return false;
            }
            for (float x = alo.X; x <= ahi.X; x += 1.5f)
            {
                for (float z = alo.Z; z <= ahi.Z; z += 1.5f)
                {
                    var drop = new Vector3(x, ahi.Y + 3, z);
                    me.Teleport(drop, Vector3.UnitZ, host.Scene.GetNodeRefContaining(drop));
                    me.Speed = Vector3.Zero;
                    int f = 0;
                    for (; f < 90; f++) host.Step(input);
                    // still up: give it up to 10 s to come down
                    for (; f < 600 && me.Position.Y > 31 && !me.Flags1.TestFlag(PlayerFlags1.Standing); f++) host.Step(input);
                    tried++;
                    if (me.Position.Y <= 31 || me.Health == 0) continue;
                    string at = $"({x:0.#},{z:0.#})->({me.Position.X:0.##},{me.Position.Y:0.##},{me.Position.Z:0.##})";
                    if (!OnArm(me.Position)) { ground++; grounds.Add(at + (me.Flags1.TestFlag(PlayerFlags1.Standing) ? "" : " air")); }
                    else if (me.Flags1.TestFlag(PlayerFlags1.Standing)) { stood++; spots.Add(at); }
                    else { held++; helds.Add(at + $" {f}f"); }
                }
            }
            Console.WriteLine($"{state}: {stood}/{tried} drops over the arm came to stand on the crane above y 31: {string.Join(" ", spots.Take(40))}");
            Console.WriteLine($"{state}: {held}/{tried} still on the crane above y 31 after 10 s without standing: {string.Join(" ", helds.Take(40))}");
            Console.WriteLine($"{state}: {ground}/{tried} ended above y 31 off the crane (the quarry's own ground): {string.Join(" ", grounds.Take(20))}");
            Console.WriteLine(stood == 0 && held == 0 ? "TOP: nobody stays on the crane top" : "TOP: the crane top still holds players");
        }
    }
}
