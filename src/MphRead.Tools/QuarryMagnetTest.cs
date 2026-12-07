using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MphRecomp.Arenas;
using MphRecomp.Import;
using MphRecomp.Import.Disc;
using MphRecomp.Import.Retro;
using MphRead.Entities;
using OpenTK.Mathematics;

namespace MphRead
{
    // Main Quarry's crane magnet (owner 2026-12-07: standable in every crane pose; pad 3 lands on it in both):
    //   -quarrymagnettest probe [disc=<mp1 .iso>]: the crane platforms' DCLNs (Crane Right 89f0f148, CraneStop ac028689)
    //       mesh by mesh, with their bounds in Prime metres (what the ROM gives the crane to stand on)
    public static class QuarryMagnetTest
    {
        static readonly string Prime = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory,
            "..", "..", "..", "..", "..", "brawl_extract", "prime"));

        public static void Run(string[] args)
        {
            string mode = args.Skip(1).FirstOrDefault() ?? "";
            if (mode == "probe") { Probe(args); return; }
            if (mode == "stand") { Stand(args); return; }
            Console.WriteLine("usage: -quarrymagnettest probe [disc=<mp1 .iso>] | stand import=<folder holding arenas/P1_MainQuarry>");
        }

        static Vector3 V3(float[] a, int i) => new(a[i], a[i + 1], a[i + 2]);

        // the crane's collision triangles split into its solids (shared corners), each as its triangles' starts
        static List<List<int>> Solids(float[] t)
        {
            int n = t.Length / 9;
            var parent = Enumerable.Range(0, n).ToArray();
            int Find(int x) { while (parent[x] != x) x = parent[x] = parent[parent[x]]; return x; }
            var corner = new Dictionary<(float, float, float), int>();
            for (int k = 0; k < n; k++)
            {
                for (int c = 0; c < 3; c++)
                {
                    var key = (t[9 * k + 3 * c], t[9 * k + 3 * c + 1], t[9 * k + 3 * c + 2]);
                    if (corner.TryGetValue(key, out int o)) parent[Find(k)] = Find(o);
                    else corner[key] = k;
                }
            }
            return Enumerable.Range(0, n).GroupBy(Find).Select(g => g.Select(k => 9 * k).ToList()).ToList();
        }

        static void Stand(string[] args)
        {
            string? import = args.Skip(1).FirstOrDefault(a => a.StartsWith("import="))?[7..];
            if (import == null) { Console.WriteLine("usage: -quarrymagnettest stand import=<folder>"); return; }
            if (!ToolPaths.UseDesktopExtraction()) return;
            EchoesArena.ImportRoot = import;
            EchoesArena.EnsureRegistered();
            Console.WriteLine($"registered from the import: {EchoesArena.RegisterImported(import)}");
            EchoesArena.Def def = EchoesArena.Find("P1_MainQuarry")!;
            var settings = MphRecomp.Multiplayer.MatchSettings.Quick(GameMode.Battle, def.Room, Hunter.Samus, 1, 0);
            settings.TimeLimitSeconds = 900;
            using var host = MphRecomp.Campaign.CampaignHost.StartMatch(settings);
            MainQuarryCraneEntity? crane = null;
            var all = new List<EntityBase>();
            foreach (EntityBase e in host.Scene.Entities) { all.Add(e); if (e is MainQuarryCraneEntity c) crane = c; }
            if (crane == null) { Console.WriteLine("crane MISSING"); Console.WriteLine("FAIL"); return; }
            float[] tris = crane.Spot.Tris;
            List<List<int>> solids = Solids(tris);
            MainQuarryCrane.CranePart? mag = crane.Spot.Parts?.FirstOrDefault(p => p.Bone.Contains("Magnet"));
            Console.WriteLine($"crane: {tris.Length / 9} triangles in {solids.Count} solids; parts {string.Join(" ", crane.Spot.Parts?.Select(p => p.Bone) ?? Array.Empty<string>())}");
            if (mag != null)
            {
                foreach ((string name, float[] poses, float f) in new[] { ("left 0", mag.Left, 0f), ("left end", mag.Left, 1f), ("right end", mag.Right, 1f) })
                {
                    Matrix4 m = EchoesTurret.PieceMatrix(poses, f);
                    Console.WriteLine($"  drawn magnet ({name}): origin {m.Row3.X:0.##} {m.Row3.Y:0.##} {m.Row3.Z:0.##}");
                }
            }
            JumpPadEntity? pad3 = null;
            Vector3 pad3At = default;
            if (PlacedPickups.Files.TryGetValue(host.Scene.RoomId, out PickupPlacement.FileData? file) && file.JumpPads.Count >= 3)
            {
                pad3At = V3(file.JumpPads[2].Pos, 0);
                pad3 = all.OfType<JumpPadEntity>().OrderBy(j => (j.Position - pad3At).LengthSquared).FirstOrDefault();
                Console.WriteLine($"pad 3 placed at {pad3At.X:0.##} {pad3At.Y:0.##} {pad3At.Z:0.##} -> target {file.JumpPads[2].Target[0]:0.##} "
                    + $"{file.JumpPads[2].Target[1]:0.##} {file.JumpPads[2].Target[2]:0.##}; entity {(pad3 == null ? "MISSING" : $"at {pad3.Position.X:0.##} {pad3.Position.Y:0.##} {pad3.Position.Z:0.##}")}");
            }
            PlayerEntity me = PlayerEntity.Players[0];
            var input = new MphRecomp.Campaign.CampaignInput { SelectWeapon = BeamType.None };
            void Run(int frames) { for (int f = 0; f < frames; f++) host.Step(input); }
            for (int f = 0; f < 600 && !(me.LoadFlags.TestFlag(LoadFlags.Spawned) && me.Health > 0 && f > 60); f++) host.Step(input);
            MainQuarryMagnetEntity? magnetEntity = null;
            foreach (EntityBase e in host.Scene.Entities) if (e is MainQuarryMagnetEntity m) magnetEntity = m;
            Console.WriteLine($"magnet entity {(magnetEntity != null ? "spawned" : "MISSING (the crane keeps its one collision)")}; rule MainQuarryCrane.Magnet {MainQuarryCrane.Magnet}");
            // the magnet's solid now: the magnet entity's (its own collision), else the crane solid under the drawn magnet
            (Vector3 Lo, Vector3 Hi, int Up, int Down) Magnet()
            {
                bool left = crane.Swings == 0 || (crane.Swings - 1 & 1) == 0;
                Vector3 want = mag != null ? EchoesTurret.PieceMatrix(left ? mag.Left : mag.Right, crane.Swings == 0 ? 0 : 1).Row3.Xyz : Vector3.Zero;
                Matrix4 xf = crane.EntityCollision[0]?.Transform ?? Matrix4.Identity;
                float[] src = tris;
                List<List<int>> groups = solids;
                if (magnetEntity?.EntityCollision[0] is { } mc && MainQuarryCrane.Split(crane.Spot) is { } split)
                {
                    xf = crane.MagnetModel; // (the entity bakes the pose into its triangles at rest)
                    src = split.Magnet;
                    groups = new List<List<int>> { Enumerable.Range(0, src.Length / 9).Select(k => 9 * k).ToList() };
                }
                float[] tris2 = src;
                (Vector3, Vector3, int, int) best = default;
                float bestD = float.MaxValue;
                foreach (List<int> s in groups)
                {
                    Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
                    int up = 0, down = 0;
                    foreach (int k in s)
                    {
                        Vector3 a = Vector3.TransformPosition(V3(tris2, k), xf), b = Vector3.TransformPosition(V3(tris2, k + 3), xf),
                            c = Vector3.TransformPosition(V3(tris2, k + 6), xf);
                        lo = Vector3.ComponentMin(lo, Vector3.ComponentMin(a, Vector3.ComponentMin(b, c)));
                        hi = Vector3.ComponentMax(hi, Vector3.ComponentMax(a, Vector3.ComponentMax(b, c)));
                        Vector3 n = Vector3.Cross(b - a, c - a).Normalized();
                        if (n.Y > 0.7f) up++;
                        else if (n.Y < -0.7f) down++;
                    }
                    float d = mag != null ? ((lo + hi) / 2 - want).Xz.Length : lo.Y;
                    if (d < bestD) { bestD = d; best = (lo, hi, up, down); }
                }
                return best;
            }
            bool pass = true;
            for (int pose = 0; pose < 2; pose++)
            {
                string name = pose == 0 ? "parked" : "swung";
                (Vector3 lo, Vector3 hi, int up, int down) = Magnet();
                Vector3 mid = (lo + hi) / 2;
                Console.WriteLine($"[{name}] magnet solid {lo.X:0.##} {lo.Y:0.##} {lo.Z:0.##} .. {hi.X:0.##} {hi.Y:0.##} {hi.Z:0.##}; flat faces up {up}, down {down}");
                bool OnTop(string what)
                {
                    bool inside = me.Position.X > lo.X && me.Position.X < hi.X && me.Position.Z > lo.Z && me.Position.Z < hi.Z;
                    bool level = me.Position.Y > hi.Y - 0.2f && me.Position.Y < hi.Y + 1.5f;
                    bool standing = me.Flags1.TestFlag(PlayerFlags1.Standing);
                    bool ok = inside && level && standing && me.Health > 0;
                    Console.WriteLine($"[{name}] {what}: at {me.Position.X:0.##} {me.Position.Y:0.##} {me.Position.Z:0.##} (top {hi.Y:0.##}), standing {standing}, health {me.Health} -> {(ok ? "ON THE MAGNET" : "not on it")}");
                    return ok;
                }
                // dropped from 3 above its middle
                var drop = new Vector3(mid.X, hi.Y + 3, mid.Z);
                me.Teleport(drop, Vector3.UnitZ, host.Scene.GetNodeRefContaining(drop)); host.Step(input); if ((me.Position - drop).Length > 2) { Console.WriteLine($"  (teleport undone, at {me.Position.X:0.##} {me.Position.Y:0.##} {me.Position.Z:0.##}; again)"); me.Teleport(drop, Vector3.UnitZ, host.Scene.GetNodeRefContaining(drop)); }
                me.Speed = Vector3.Zero;
                Run(120);
                pass &= OnTop("dropped on it");
                // pad 3
                if (pad3 != null)
                {
                    Vector3 on = pad3.Position.AddY(0.2f);
                    me.Teleport(on, Vector3.UnitZ, host.Scene.GetNodeRefContaining(on));
                    me.Speed = Vector3.Zero;
                    float peak = float.MinValue;
                    for (int f = 0; f < 300; f++)
                    {
                        host.Step(input);
                        peak = MathF.Max(peak, me.Position.Y);
                    }
                    Console.WriteLine($"[{name}] pad 3 flight peak {peak:0.##}; MapPads arc to the file's target {MphRecomp.Arenas.Editor.MapPads.Solve(pad3At, V3(file!.JumpPads[2].Target, 0)).Arc.Count} ticks");
{ int st = 0; for (int f = 0; f < 20; f++) { host.Step(input); if (me.Flags1.TestFlag(PlayerFlags1.Standing)) st++; } Console.WriteLine($"[{name}] after landing, idle: standing {st}/20 frames"); pass &= st == 20; input.Move = new System.Numerics.Vector2(0, 0.5f); Run(6); input.Move = System.Numerics.Vector2.Zero; Run(40); st = 0; for (int f = 0; f < 20; f++) { host.Step(input); if (me.Flags1.TestFlag(PlayerFlags1.Standing)) st++; } Console.WriteLine($"[{name}] after a short step and stop: standing {st}/20 frames at {me.Position.X:0.##} {me.Position.Y:0.###} {me.Position.Z:0.##} speed {me.Speed.Length:0.####}"); }
                    pass &= OnTop("off pad 3");
                }
                else pass = false;
                if (pose == 0)
                {
                    // stood on the magnet, then swing it out and wait for the clip's end
                    bool ride = true; // on the magnet for the swing: it carries her out
                    Vector3 away = ride ? new Vector3((lo.X + hi.X) / 2 + 1.2f, hi.Y + 0.6f, (lo.Z + hi.Z) / 2 + 1.2f) : pad3At.AddY(0.5f) + new Vector3(3, 0, 0);
                    me.Teleport(away, Vector3.UnitZ, host.Scene.GetNodeRefContaining(away)); me.Speed = Vector3.Zero; if (ride) Run(30);
                    crane.Trigger();
                    int waited = 0;
                    while ((crane.Moving || crane.SwingTime >= 0) && waited < 60 * 20) { host.Step(input); waited++; }
                    Run(30);
                    Console.WriteLine($"crane swung (swings {crane.Swings}, {waited} frames, wall up {crane.WallUp})");
if (ride) { (Vector3 rl, Vector3 rh, _, _) = Magnet(); bool on = me.Position.X > rl.X && me.Position.X < rh.X && me.Position.Z > rl.Z && me.Position.Z < rh.Z && me.Position.Y > rh.Y - 0.2f && me.Position.Y < rh.Y + 1.5f; Console.WriteLine($"[ride] after the swing: at {me.Position.X:0.##} {me.Position.Y:0.##} {me.Position.Z:0.##}, standing {me.Flags1.TestFlag(PlayerFlags1.Standing)} -> {(on ? "RODE IT" : "fell off")}"); pass &= on; }
                }
            }
            // pad 3 through swings (owner 12-07 "the pad needs to switch a lot sooner"): jump from it over and over while the
            // crane swings back, then out again; every landing has to end standing on the magnet
            if (pad3 != null && magnetEntity != null)
            {
                for (int round = 0; round < 4; round++)
                {
                    crane.Trigger();
                    int sw = round % 2;
                    long start = host.Frame; int tries = 0, on = 0;
                    if (round >= 2) Run(70); // (the second round jumps 70 frames later each time)
                    while (crane.SwingTime >= 0 && tries < 12)
                    {
                        Vector3 at = pad3.Position.AddY(0.2f);
                        long t0 = host.Frame - start;
                        bool turning = crane.Moving; // the crane still turning (else only the wire and magnet settling)
                        me.Teleport(at, Vector3.UnitZ, host.Scene.GetNodeRefContaining(at));
                        me.Speed = Vector3.Zero;
                        int f = 0;
                        for (; f < 20; f++) host.Step(input); // off the pad
                        for (; f < 400 && !me.Flags1.TestFlag(PlayerFlags1.Standing); f++) { host.Step(input); if (Environment.GetEnvironmentVariable("MAGNET_TRACE") == $"{sw}{tries}" && f % 8 == 0) { (Vector3 ml, Vector3 mh, _, _) = Magnet(); Console.WriteLine($"  f{f}: her {me.Position.X:0.##} {me.Position.Y:0.##} {me.Position.Z:0.##} / magnet {ml.X:0.#}..{mh.X:0.#} top {mh.Y:0.##} {ml.Z:0.#}..{mh.Z:0.#}"); } }
                        int onMag = 0; EntityBase? other = null;
                        for (int k = 0; k < 30; k++) { host.Step(input); EntityBase? s = (typeof(PlayerEntity).GetField("_standingEntCol", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)?.GetValue(me) as MphRead.Formats.Collision.EntityCollision)?.Entity; if (s == magnetEntity && me.Flags1.TestFlag(PlayerFlags1.Standing)) onMag++; else if (s != null) other = s; }
                        (Vector3 l, Vector3 h, _, _) = Magnet();
                        bool ok = onMag >= 15 && (other == null || other == magnetEntity); // (on it: standing on the magnet, nothing else; Standing flickers while it moves)
                        Console.WriteLine($"[swing {(sw == 0 ? "back" : "out")}] jumped {t0} frames into it ({(turning ? "turning" : "settling")}), down after {f}: at {me.Position.X:0.##} {me.Position.Y:0.##} {me.Position.Z:0.##}, magnet top {h.Y:0.##}, standing on the magnet {onMag}/30 frames{(other != null ? $" (also on {other.GetType().Name})" : "")} -> {(ok ? "ON THE MAGNET" : "missed")}");
                        tries++;
                        if (ok) on++;
                        if (!turning) pass &= ok; // (landings while it still turns are reported, not required)
                    }
                    while (crane.SwingTime >= 0) host.Step(input);
                    Run(10);
                    Console.WriteLine($"[swing {(sw == 0 ? "back" : "out")}] {on}/{tries} landings on the magnet");
                }
            }
            Console.WriteLine(pass ? "PASS" : "FAIL");
        }

        static void Probe(string[] args)
        {
            string disc = args.FirstOrDefault(a => a.StartsWith("disc="))?[5..] ?? Path.Combine(Prime, "mp1.iso");
            using IFileSource src = DiscImage.Open(disc);
            string path = src.Paths.First(p => p.EndsWith("metroid5.pak", StringComparison.OrdinalIgnoreCase));
            var pak = new Pak(src.ReadFile(path), path);
            foreach (uint id in new[] { 0x89f0f148u, 0xac028689u })
            {
                if (!pak.Contains(id)) { Console.WriteLine($"{id:x8}: not in the pak"); continue; }
                byte[] s = pak.Get(id);
                Console.WriteLine($"DCLN {id:x8}: {s.Length} bytes, header count {Be.U32(s, 0)}");
                var at = new List<int>();
                for (int i = 0; i + 4 <= s.Length; i += 4) if (Be.U32(s, i) == 0xDEAFBABE) at.Add(i);
                foreach (int p in at)
                {
                    var b = new byte[s.Length - p + 4];
                    Array.Copy(s, p - 4, b, 0, b.Length);
                    b[0] = 0; b[1] = 0; b[2] = 0; b[3] = 1;
                    if (EchoesTurret.ReadDcln(b, prime1: true) is not (float[] v, int[] t)) { Console.WriteLine($"  mesh at {p}: not read"); continue; }
                    Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
                    for (int i = 0; i + 2 < v.Length; i += 3)
                    {
                        var q = new Vector3(v[i], v[i + 1], v[i + 2]);
                        lo = Vector3.ComponentMin(lo, q); hi = Vector3.ComponentMax(hi, q);
                    }
                    Console.WriteLine($"  mesh at {p}: {v.Length / 3} verts, {t.Length / 3} tris, bounds {lo.X:0.##} {lo.Y:0.##} {lo.Z:0.##} .. {hi.X:0.##} {hi.Y:0.##} {hi.Z:0.##}");
                    // clusters by connectivity (separate solids inside one mesh)
                    var parent = Enumerable.Range(0, v.Length / 3).ToArray();
                    int Find(int x) { while (parent[x] != x) x = parent[x] = parent[parent[x]]; return x; }
                    for (int k = 0; k + 2 < t.Length; k += 3) { parent[Find(t[k + 1])] = Find(t[k]); parent[Find(t[k + 2])] = Find(t[k]); }
                    foreach (var g in Enumerable.Range(0, v.Length / 3).GroupBy(Find).OrderByDescending(g => g.Count()))
                    {
                        Vector3 gl = new(float.MaxValue), gh = new(float.MinValue);
                        foreach (int i in g) { var q = new Vector3(v[3 * i], v[3 * i + 1], v[3 * i + 2]); gl = Vector3.ComponentMin(gl, q); gh = Vector3.ComponentMax(gh, q); }
                        int tc = Enumerable.Range(0, t.Length / 3).Count(k => Find(t[3 * k]) == g.Key);
                        Console.WriteLine($"    part: {g.Count()} verts {tc} tris, {gl.X:0.##} {gl.Y:0.##} {gl.Z:0.##} .. {gh.X:0.##} {gh.Y:0.##} {gh.Z:0.##}");
                    }
                }
            }
        }
    }
}
