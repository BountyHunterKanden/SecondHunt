using System;
using System.Linq;
using MphRead.Entities;
using MphRead.Formats;
using SixLabors.ImageSharp;
using MphRecomp.Campaign;
using OpenTK.Mathematics;

namespace MphRead
{
    // Discord 12-03 (The Map Cartographer, owner's videos 2026-12-03 15-32-06 / 15-39-53): in Fault Line (UNIT4_RM5)'s big
    // round room, Trace's ball slips through a barrier and Trace (biped) sinks through the floor beside the force-field walls.
    //
    //   -tracefaultline list [room]          force fields + platforms in the room
    internal static class TraceFaultLineTest
    {
        public static void Run(string[] args)
        {
            if (!ToolPaths.UseDesktopExtraction())
            {
                return;
            }
            string mode = args.Length >= 2 ? args[1] : "list";
            string room = args.Length >= 3 ? args[2] : "UNIT4_RM5";
            // "public" anywhere: as a public build (the biped ceiling-push cap is gated off there); "nocap": cap off in a dev build
            if (Array.IndexOf(args, "public") >= 0) MphRecomp.Config.RecompSettings.PublicBuild = true;
            if (Array.IndexOf(args, "nocap") >= 0) MphRecomp.Arenas.EchoesMovement.CeilingPushCap = false;
            bool capOff = Array.IndexOf(args, "public") >= 0 || Array.IndexOf(args, "nocap") >= 0;
            args = args.Where(a => a != "public" && a != "nocap").ToArray();
            Hunter hunter = Environment.GetEnvironmentVariable("TRACEFL_HUNTER") is string hn ? Enum.Parse<Hunter>(hn, true) : Hunter.Trace;
            CampaignHost host = CampaignHost.Start(room, hunter: hunter);
            if (capOff) PlayerEntity.HostCeilingPushCap = false; // (a campaign room load doesn't go through EchoesMovement.Extra)
            try
            {
                for (int i = 0; i < 60; i++) host.Step(default);
                if (mode == "list")
                {
                    List(host);
                }
                else if (mode == "map")
                {
                    Map(host, args);
                }
                else if (mode == "fall")
                {
                    Fall(host, args);
                }
                else if (mode == "ffpass")
                {
                    FfPass(host, args);
                }
                else if (mode == "lid")
                {
                    Lid(host, args);
                }
                else if (mode == "lidup")
                {
                    LidUp(host, args);
                }
                else if (mode == "ledge")
                {
                    Ledge(host, args);
                }
                else if (mode == "col")
                {
                    for (int i = 3; i + 1 < args.Length; i += 2)
                    {
                        float x = F(args[i]), z = F(args[i + 1]);
                        Console.WriteLine($"column ({x}, {z}): " + String.Join("  ", Column(host.Scene, x, z, 60, -40)
                            .Select(h => $"{h.Y:0.00} n({h.N.X:0.00},{h.N.Y:0.00},{h.N.Z:0.00})")));
                    }
                }
            }
            finally
            {
                host.Dispose();
            }
        }

        // fall [room] x0 x1 z0 z1 cell [frames=40] [ylo=-5] [yhi=6]: Trace (biped) stood on each floor spot (highest floor in ylo..yhi)
        // that has a wall or drop within 1 (a neighbour column's floor 0.5+ higher or missing), walked each of 8 ways for `frames`
        // steps. FAIL = a step from standing goes down more than 0.5 and she ends up below the floor she stood on (the clip in
        // the owner's video 15-39-53: walking beside a wall she sinks straight through)
        private static void Fall(CampaignHost host, string[] args)
        {
            float x0 = F(args[3]), x1 = F(args[4]), z0 = F(args[5]), z1 = F(args[6]), cell = F(args[7]);
            int frames = args.Length > 8 ? int.Parse(args[8]) : 40;
            float ylo = args.Length > 9 ? F(args[9]) : -5, yhi = args.Length > 10 ? F(args[10]) : 6;
            Console.WriteLine($"  public {MphRecomp.Config.RecompSettings.PublicBuild}, ceiling cap {PlayerEntity.HostCeilingPushCap}");
            float Floor(float x, float z)
            {
                foreach (var hit in Column(host.Scene, x, z, yhi + 2.5f, ylo - 1))
                {
                    if (hit.N.Y > 0.5f) return hit.Y >= ylo && hit.Y <= yhi ? hit.Y : float.NaN;
                }
                return float.NaN;
            }
            PlayerEntity me = host.Player;
            int spots = 0, runs = 0, fails = 0;
            var failSpots = new System.Collections.Generic.List<string>();
            for (float x = x0; x <= x1; x += cell)
            {
                for (float z = z0; z <= z1; z += cell)
                {
                    float fy = Floor(x, z);
                    if (float.IsNaN(fy)) continue;
                    bool edge = false;
                    for (int k = 0; k < 8 && !edge; k++)
                    {
                        float a = k * MathF.PI / 4;
                        float ny = Floor(x + MathF.Sin(a), z + MathF.Cos(a));
                        edge = float.IsNaN(ny) || ny > fy + 0.5f;
                    }
                    if (!edge) continue;
                    spots++;
                    for (int d = 0; d < 8; d++)
                    {
                        float a = d * MathF.PI / 4;
                        var move = new System.Numerics.Vector2(MathF.Round(MathF.Sin(a), 3), MathF.Round(MathF.Cos(a), 3));
                        me.Health = Math.Max(me.Health, 99);
                        host.PlacePlayer(new Vector3(x, fy + 0.6f, z), new Vector3(0, 0, -1));
                        me.Speed = Vector3.Zero;
                        for (int f = 0; f < 10; f++) host.Step(default);
                        if (!me.Flags1.TestFlag(PlayerFlags1.Standing)) continue;
                        runs++;
                        float startY = me.Position.Y;
                        string? note = null;
                        for (int f = 0; f < frames; f++)
                        {
                            Vector3 before = me.Position;
                            bool stood = me.Flags1.TestFlag(PlayerFlags1.Standing);
                            host.Step(new CampaignInput { Move = move });
                            float dy = me.Position.Y - before.Y;
                            if (stood && dy < -0.5f && note == null)
                            {
                                note = $"step {f} from {before} down {dy:0.00} to {me.Position}";
                            }
                        }
                        // below the floor she stood on, with that floor (or one) still over her
                        float under = Floor(me.Position.X, me.Position.Z);
                        bool fell = note != null && me.Position.Y < startY - 1.5f;
                        if (fell)
                        {
                            fails++;
                            failSpots.Add($"  FALL spot ({x:0.00}, {fy:0.00}, {z:0.00}) move {move}: {note}; ends {me.Position} health {me.Health}");
                        }
                    }
                }
            }
            foreach (string s in failSpots.Take(60)) Console.WriteLine(s);
            Console.WriteLine($"{(fails == 0 ? "PASS" : "FAIL")} {spots} edge spots, {runs} walks, {fails} shoved through");
        }

        // ffpass [room] <ff id> [frames=45]: Trace's ball started 0.8..4 in front of a force field (both sides, across its width),
        // pointed at it within +-60 deg, rolling and/or lunging (alt attack) at it. FAIL = a run ends on the other side.
        private static void FfPass(CampaignHost host, string[] args)
        {
            int id = int.Parse(args[3]);
            int frames = args.Length > 4 ? int.Parse(args[4]) : 45;
            ForceFieldEntity? ff = null;
            foreach (EntityBase e in host.Scene.Entities) if (e is ForceFieldEntity f && f.Id == id) ff = f;
            if (ff == null) { Console.WriteLine($"FAIL no force field #{id}"); return; }
            Console.WriteLine($"  public {MphRecomp.Config.RecompSettings.PublicBuild}, FF #{id} active {ff.Active} at {ff.Position} plane {ff.Plane} w {ff.Width:0.00} h {ff.Height:0.00}");
            PlayerEntity me = host.Player;
            Vector3 n = ff.Plane.Xyz;
            float Side(Vector3 p) => Vector3.Dot(p, n) - ff.Plane.W;
            int runs = 0, passes = 0;
            var lines = new System.Collections.Generic.List<string>();
            // TRACEFF_ONE="sign along dist angle how": only that run, every step printed
            float[]? one = Environment.GetEnvironmentVariable("TRACEFF_ONE")?.Split(' ').Select(F).ToArray();
            foreach (float sign in new[] { 1f, -1f })
            {
                for (float along = -ff.Width + 0.5f; along <= ff.Width - 0.5f; along += 0.5f)
                {
                    foreach (float dist in new[] { 0.8f, 1.5f, 2.5f, 4f })
                    {
                        Vector3 start = ff.Position + ff.RightVector * along + n * (sign * dist);
                        float fy = float.NaN;
                        foreach (var hit in Column(host.Scene, start.X, start.Z, start.Y + 1, start.Y - ff.Height - 2))
                        {
                            if (hit.N.Y > 0.5f) { fy = hit.Y; break; }
                        }
                        if (float.IsNaN(fy)) continue;
                        foreach (int angle in new[] { -60, -30, 0, 30, 60 })
                        {
                            foreach (int how in new[] { 0, 1, 2 }) // roll, lunge once, roll + lunge every 20
                            {
                                if (one != null && (one[0] != sign || MathF.Abs(one[1] - along) > 0.01f || one[2] != dist || one[3] != angle || one[4] != how)) continue;
                                me.Health = Math.Max(me.Health, 99);
                                Vector3 face = -n * sign;
                                float ar = MathHelper.DegreesToRadians(angle);
                                face = new Vector3(face.X * MathF.Cos(ar) - face.Z * MathF.Sin(ar), 0, face.X * MathF.Sin(ar) + face.Z * MathF.Cos(ar)).Normalized();
                                if (me.IsAltForm)
                                {
                                    host.Step(new CampaignInput { Buttons = CampaignButtons.Morph });
                                    for (int f = 0; f < 120 && (me.IsAltForm || me.IsUnmorphing); f++) host.Step(default);
                                }
                                host.PlacePlayer(new Vector3(start.X, fy + 0.6f, start.Z), face);
                                me.Speed = Vector3.Zero;
                                for (int f = 0; f < 6; f++) host.Step(default);
                                host.Step(new CampaignInput { Buttons = CampaignButtons.Morph });
                                for (int f = 0; f < 90 && !me.IsAltForm; f++) host.Step(default);
                                if (!me.IsAltForm) continue;
                                // the ball keeps the biped's facing: push straight ahead (camera-relative stick: up)
                                host.PlacePlayer(new Vector3(start.X, me.Position.Y, start.Z), face);
                                me.Speed = Vector3.Zero;
                                runs++;
                                float startSide = Side(me.Position);
                                float worst = startSide * sign;
                                string? crossed = null;
                                for (int f = 0; f < frames; f++)
                                {
                                    var b = CampaignButtons.None;
                                    if (how == 1 && f == 2 || how == 2 && f % 20 == 2) b = CampaignButtons.AltAttack;
                                    host.Step(new CampaignInput { Move = how == 1 ? default : new System.Numerics.Vector2(0, 1), Buttons = b });
                                    float sd = Side(me.Position) * sign;
                                    if (one != null) Console.WriteLine($"    {f}: pos {me.Position} speed {me.Speed} side {sd:0.00} {me.Flags1 & (PlayerFlags1.Standing | PlayerFlags1.CollidingLateral)} alt {me.IsAltForm}");
                                    if (sd < worst) worst = sd;
                                    // through the field itself: inside its rectangle when it crossed (not under it into a pit)
                                    Vector3 rel = me.Position - ff.Position;
                                    bool inside = MathF.Abs(Vector3.Dot(rel, ff.UpVector)) <= ff.Height && MathF.Abs(Vector3.Dot(rel, ff.RightVector)) <= ff.Width;
                                    if (sd < -0.3f && crossed == null && inside) crossed = $"step {f} at {me.Position} side {sd:0.00} speed {me.Speed}";
                                }
                                if (crossed != null)
                                {
                                    passes++;
                                    lines.Add($"  PASSED side {sign} along {along:0.0} dist {dist} angle {angle} how {how}: {crossed}; ends {me.Position}");
                                }
                            }
                        }
                    }
                }
            }
            foreach (string l in lines.Take(40)) Console.WriteLine(l);
            Console.WriteLine($"{(passes == 0 ? "PASS" : "FAIL")} FF #{id}: {runs} runs, {passes} ended on the other side");
        }

        // ledge [room] <ff id> [cell=0.5] [frames=60]: a biped jumping at a horizontal force field from the floor under and around it
        // (owner 12-03, Subterranean UNIT4_RM2 #37: Trace jumps to get on top, meets its side or edge, and sinks through the
        // floor). Each floor spot from 1.5 outside the rectangle to its middle, 8 headings, walking with a jump on step 0 / every
        // 20 / standing jump; FAIL = she ends a step more than 1.2 under the floor she started on while a floor face is still
        // above her there (through the floor, not off a ledge). TRACELEDGE_ONE="x z dir how" prints every step of one run.
        private static void Ledge(CampaignHost host, string[] args)
        {
            int id = int.Parse(args[3]);
            float cell = args.Length > 4 ? F(args[4]) : 0.5f;
            int frames = args.Length > 5 ? int.Parse(args[5]) : 60;
            ForceFieldEntity? ff = null;
            foreach (EntityBase e in host.Scene.Entities) if (e is ForceFieldEntity f && f.Id == id) ff = f;
            if (ff == null) { Console.WriteLine($"FAIL no force field #{id}"); return; }
            float top = ff.Position.Y;
            PlayerEntity me = host.Player;
            Console.WriteLine($"  public {MphRecomp.Config.RecompSettings.PublicBuild}, ceiling cap {PlayerEntity.HostCeilingPushCap}, FF #{id} y {top:0.00} w {ff.Width:0.00} h {ff.Height:0.00}");
            float[]? one = Environment.GetEnvironmentVariable("TRACELEDGE_ONE")?.Split(' ').Select(F).ToArray();
            int runs = 0, fails = 0;
            var lines = new System.Collections.Generic.List<string>();
            for (float u = -ff.Width - 1.5f; u <= ff.Width + 1.5f; u += cell)
            {
                for (float v = -ff.Height - 1.5f; v <= ff.Height + 1.5f; v += cell)
                {
                    Vector3 at = ff.Position + ff.RightVector * u + ff.UpVector * v;
                    // the floor under the field's height, at most 4 below it
                    var floors = Column(host.Scene, at.X, at.Z, top - 0.3f, top - 4).Where(h => h.N.Y > 0.7f).ToList();
                    if (floors.Count == 0) continue;
                    float floor = floors[0].Y;
                    for (int d = 0; d < 8; d++)
                    {
                        for (int how = 0; how < 3; how++) // walk + jump at once, walk + jump every 20, standing jump every 20
                        {
                            if (one != null && (MathF.Abs(one[0] - at.X) > 0.05f || MathF.Abs(one[1] - at.Z) > 0.05f || one[2] != d || one[3] != how)) continue;
                            me.Health = Math.Max(me.Health, 99);
                            if (me.IsAltForm)
                            {
                                host.Step(new CampaignInput { Buttons = CampaignButtons.Morph });
                                for (int f = 0; f < 120 && (me.IsAltForm || me.IsUnmorphing); f++) host.Step(default);
                            }
                            float a = d * MathF.PI / 4;
                            host.PlacePlayer(new Vector3(at.X, floor + 0.6f, at.Z), new Vector3(MathF.Sin(a), 0, MathF.Cos(a)));
                            me.Speed = Vector3.Zero;
                            for (int f = 0; f < 8; f++) host.Step(default);
                            float startY = me.Position.Y;
                            if (startY < floor - 0.2f || startY > floor + 1.2f) continue;
                            runs++;
                            string? through = null;
                            for (int f = 0; f < frames; f++)
                            {
                                var b = (how == 0 && f == 0 || how > 0 && f % 20 == 0) ? CampaignButtons.Jump : CampaignButtons.None;
                                Vector3 before = me.Position;
                                host.Step(new CampaignInput { Move = how == 2 ? default : new System.Numerics.Vector2(0, 1), Buttons = b });
                                if (one != null) Console.WriteLine($"    {f}: pos {me.Position} speed {me.Speed} {me.Flags1 & PlayerFlags1.Standing}");
                                if (through == null && me.Position.Y < startY - 1.2f
                                    && Column(host.Scene, me.Position.X, me.Position.Z, startY + 0.5f, me.Position.Y).Any(h => h.N.Y > 0.7f && h.Y > me.Position.Y + 0.3f && h.Y < startY + 0.2f))
                                {
                                    through = $"step {f} from {before} to {me.Position} speed {me.Speed}";
                                }
                            }
                            if (through != null)
                            {
                                fails++;
                                lines.Add($"  THROUGH at ({at.X:0.00}, {at.Z:0.00}) floor {floor:0.00} dir {d} how {how}: {through}");
                            }
                        }
                    }
                }
            }
            foreach (string l in lines.Take(30)) Console.WriteLine(l);
            Console.WriteLine($"{(fails == 0 ? "PASS" : "FAIL")} FF #{id} jumped at as {me.Hunter}: {runs} runs, {fails} through the floor");
        }

        // lidup [room] <ff id> [cell=2]: the ball thrown up into a horizontal force field from under it (the owner's video
        // 15-32-06: Trace's ball rises out of the Fire Spawn pit through the lid). At each spot of the rectangle the ball's
        // centre starts 0.5, 1.5 or 3 under the field with an upward speed of 0.2..1.6 a step, no input, 40 steps.
        // FAIL = its centre ends a step more than 0.2 over the field inside the rectangle.
        private static void LidUp(CampaignHost host, string[] args)
        {
            int id = int.Parse(args[3]);
            float cell = args.Length > 4 ? F(args[4]) : 2;
            ForceFieldEntity? ff = null;
            foreach (EntityBase e in host.Scene.Entities) if (e is ForceFieldEntity f && f.Id == id) ff = f;
            if (ff == null) { Console.WriteLine($"FAIL no force field #{id}"); return; }
            float top = ff.Position.Y;
            PlayerEntity me = host.Player;
            bool Inside(Vector3 p)
            {
                Vector3 rel = p - ff.Position;
                return MathF.Abs(Vector3.Dot(rel, ff.UpVector)) <= ff.Height && MathF.Abs(Vector3.Dot(rel, ff.RightVector)) <= ff.Width;
            }
            host.PlacePlayer(new Vector3(ff.Position.X, 0.6f, ff.Position.Z), Vector3.UnitZ);
            for (int f = 0; f < 8; f++) host.Step(default);
            host.Step(new CampaignInput { Buttons = CampaignButtons.Morph });
            for (int f = 0; f < 90 && !me.IsAltForm; f++) host.Step(default);
            if (!me.IsAltForm) { Console.WriteLine("FAIL couldn't morph"); return; }
            float off = Fixed.ToFloat(me.Values.AltColYPos);
            int runs = 0, fails = 0;
            var lines = new System.Collections.Generic.List<string>();
            for (float u = -ff.Width + 0.5f; u <= ff.Width - 0.5f; u += cell)
            {
                for (float v = -ff.Height + 0.5f; v <= ff.Height - 0.5f; v += cell)
                {
                    Vector3 at = ff.Position + ff.RightVector * u + ff.UpVector * v;
                    foreach (float below in new[] { 0.5f, 1.5f, 3f })
                    {
                        foreach (float vy in new[] { 0.2f, 0.4f, 0.6f, 0.8f, 1.0f, 1.2f, 1.6f })
                        {
                            me.Health = Math.Max(me.Health, 99);
                            if (!me.IsAltForm) break;
                            var start = new Vector3(at.X, top - below - off, at.Z);
                            host.PlacePlayer(start, Vector3.UnitZ);
                            me.PrevPosition = start;
                            me.Speed = new Vector3(0, vy, 0);
                            runs++;
                            string? over = null;
                            for (int f = 0; f < 40; f++)
                            {
                                host.Step(default);
                                Vector3 c = me.Position.AddY(off);
                                if (over == null && c.Y > top + 0.2f && Inside(c)) over = $"step {f} centre {c}";
                            }
                            if (over != null)
                            {
                                fails++;
                                lines.Add($"  UP THROUGH at ({at.X:0.0}, {at.Z:0.0}) from {below} under, speed {vy}: {over}");
                            }
                        }
                    }
                }
            }
            foreach (string l in lines.Take(20)) Console.WriteLine(l);
            Console.WriteLine($"{(fails == 0 ? "PASS" : "FAIL")} FF #{id} from below as {me.Hunter} (centre {off:0.00} over origin): {runs} runs, {fails} up through");
        }

        // lid [room] <ff id> [frames=60] [cell=1]: a horizontal force field walked on as a floor (Fault Line #52 over the chasm).
        // Trace on top of it at each spot of its rectangle, as a biped and as the ball, moving each of 8 ways, the ball also
        // lunging (alt attack) and morphing on it. FAIL = a run ends under the field inside its rectangle.
        private static void Lid(CampaignHost host, string[] args)
        {
            int id = int.Parse(args[3]);
            int frames = args.Length > 4 ? int.Parse(args[4]) : 60;
            float cell = args.Length > 5 ? F(args[5]) : 1;
            ForceFieldEntity? ff = null;
            foreach (EntityBase e in host.Scene.Entities) if (e is ForceFieldEntity f && f.Id == id) ff = f;
            if (ff == null) { Console.WriteLine($"FAIL no force field #{id}"); return; }
            float top = ff.Position.Y;
            Console.WriteLine($"  public {MphRecomp.Config.RecompSettings.PublicBuild}, FF #{id} active {ff.Active} top y {top:0.00} w {ff.Width:0.00} h {ff.Height:0.00}");
            PlayerEntity me = host.Player;
            bool Inside(Vector3 p)
            {
                Vector3 rel = p - ff.Position;
                return MathF.Abs(Vector3.Dot(rel, ff.UpVector)) <= ff.Height && MathF.Abs(Vector3.Dot(rel, ff.RightVector)) <= ff.Width;
            }
            int runs = 0, fails = 0;
            int[] formRuns = new int[2], formFails = new int[2];
            var lines = new System.Collections.Generic.List<string>();
            // TRACELID_ONE="form u v dir how": only that run, every step printed
            float[]? one = Environment.GetEnvironmentVariable("TRACELID_ONE")?.Split(' ').Select(F).ToArray();
            foreach (int form in new[] { 0, 1 }) // biped, ball
            {
                for (float u = -ff.Width + 0.5f; u <= ff.Width - 0.5f; u += cell)
                {
                    for (float v = -ff.Height + 0.5f; v <= ff.Height - 0.5f; v += cell)
                    {
                        Vector3 at = ff.Position + ff.RightVector * u + ff.UpVector * v;
                        for (int d = 0; d < 8; d++)
                        {
                            foreach (int how in form == 0 ? new[] { 0, 3 } : new[] { 0, 1, 2 }) // biped: walk, walk + jump; ball: roll, lunge, roll + lunge every 15
                            {
                                if (one != null && (one[0] != form || MathF.Abs(one[1] - u) > 0.05f || MathF.Abs(one[2] - v) > 0.05f || one[3] != d || one[4] != how)) continue;
                                me.Health = Math.Max(me.Health, 99);
                                if (me.IsAltForm)
                                {
                                    host.Step(new CampaignInput { Buttons = CampaignButtons.Morph });
                                    for (int f = 0; f < 120 && (me.IsAltForm || me.IsUnmorphing); f++) host.Step(default);
                                }
                                float a = d * MathF.PI / 4;
                                var face = new Vector3(MathF.Sin(a), 0, MathF.Cos(a));
                                host.PlacePlayer(new Vector3(at.X, top + 0.6f, at.Z), face);
                                me.Speed = Vector3.Zero;
                                for (int f = 0; f < 8; f++) host.Step(default);
                                if (form == 1)
                                {
                                    host.Step(new CampaignInput { Buttons = CampaignButtons.Morph });
                                    for (int f = 0; f < 90 && !me.IsAltForm; f++)
                                    {
                                        host.Step(default);
                                        if (one != null) Console.WriteLine($"    morph {f}: pos {me.Position} speed {me.Speed} sphere {me.Volume.SpherePosition} r {me.Volume.SphereRadius:0.00} {me.Flags1 & PlayerFlags1.Standing}");
                                    }
                                    for (int f = 0; f < 6; f++)
                                    {
                                        host.Step(default);
                                        if (one != null) Console.WriteLine($"    ball {f}: pos {me.Position} speed {me.Speed} sphere {me.Volume.SpherePosition} r {me.Volume.SphereRadius:0.00} {me.Flags1 & PlayerFlags1.Standing}");
                                    }
                                    if (!me.IsAltForm) continue;
                                }
                                if (me.Position.Y < top - 0.6f) { lines.Add($"  under already after {(form == 1 ? "morph" : "landing")} at {at}: {me.Position}"); fails++; continue; }
                                runs++;
                                formRuns[form]++;
                                string? under = null;
                                for (int f = 0; f < frames; f++)
                                {
                                    var b = CampaignButtons.None;
                                    if (form == 1 && (how == 1 && f == 2 || how == 2 && f % 15 == 2)) b = CampaignButtons.AltAttack;
                                    if (form == 0 && how == 3 && f % 20 == 0) b = CampaignButtons.Jump;
                                    Vector3 before = me.Position;
                                    host.Step(new CampaignInput { Move = form == 1 && how == 1 ? default : new System.Numerics.Vector2(0, 1), Buttons = b });
                                    if (one != null) Console.WriteLine($"    {f}: pos {me.Position} speed {me.Speed} sphere {me.Volume.SpherePosition} r {me.Volume.SphereRadius:0.00} {me.Flags1 & PlayerFlags1.Standing}");
                                    if (under == null && me.Position.Y < top - 0.3f && Inside(me.Position))
                                    {
                                        under = $"step {f} from {before} to {me.Position} speed {me.Speed}";
                                    }
                                }
                                if (under != null)
                                {
                                    fails++;
                                    formFails[form]++;
                                    lines.Add($"  THROUGH {(form == 0 ? "biped" : "ball")} at ({at.X:0.0}, {at.Z:0.0}) dir {d} how {how}: {under}");
                                }
                            }
                        }
                    }
                }
            }
            foreach (string l in lines.Take(40)) Console.WriteLine(l);
            Console.WriteLine($"  {host.Player.Hunter}: biped {formFails[0]}/{formRuns[0]} through, alt form {formFails[1]}/{formRuns[1]} through");
            Console.WriteLine($"{(fails == 0 ? "PASS" : "FAIL")} FF #{id} as a floor: {runs} runs, {fails} through");
        }

        private static float F(string s) => float.Parse(s, System.Globalization.CultureInfo.InvariantCulture);

        // every collision face a vertical line crosses, top down
        private static System.Collections.Generic.List<(float Y, Vector3 N)> Column(Scene scene, float x, float z, float top, float bottom)
        {
            var hits = new System.Collections.Generic.List<(float Y, Vector3 N)>();
            float y = top;
            for (int i = 0; i < 40 && y > bottom; i++)
            {
                CollisionResult res = default;
                if (!CollisionDetection.CheckBetweenPoints(new Vector3(x, y, z), new Vector3(x, bottom, z), TestFlags.None, scene, ref res))
                {
                    break;
                }
                hits.Add((res.Position.Y, res.Plane.Xyz));
                y = res.Position.Y - 0.02f;
            }
            return hits;
        }

        // map [room] x0 x1 z0 z1 cell png: top view, each cell coloured by its highest floor (normal Y > 0.5) under y 40;
        // force fields drawn white (active) / grey (off), the player red
        private static void Map(CampaignHost host, string[] args)
        {
            float x0 = F(args[3]), x1 = F(args[4]), z0 = F(args[5]), z1 = F(args[6]), cell = F(args[7]);
            string png = args[8];
            int w = (int)((x1 - x0) / cell), h = (int)((z1 - z0) / cell);
            using var img = new SixLabors.ImageSharp.Image<SixLabors.ImageSharp.PixelFormats.Rgba32>(w, h);
            float lo = float.MaxValue, hi = float.MinValue;
            var tops = new float[w, h];
            for (int i = 0; i < w; i++)
            {
                for (int j = 0; j < h; j++)
                {
                    tops[i, j] = float.NaN;
                    foreach (var hit in Column(host.Scene, x0 + (i + 0.5f) * cell, z0 + (j + 0.5f) * cell, 40, -40))
                    {
                        if (hit.N.Y > 0.5f) { tops[i, j] = hit.Y; break; }
                    }
                    if (!float.IsNaN(tops[i, j])) { lo = MathF.Min(lo, tops[i, j]); hi = MathF.Max(hi, tops[i, j]); }
                }
            }
            for (int i = 0; i < w; i++)
            {
                for (int j = 0; j < h; j++)
                {
                    float t = tops[i, j];
                    if (float.IsNaN(t)) { img[i, j] = new SixLabors.ImageSharp.PixelFormats.Rgba32(0, 0, 0); continue; }
                    float k = (t - lo) / MathF.Max(0.01f, hi - lo);
                    // low blue -> green -> high yellow, 1-unit bands darker
                    float band = (t - MathF.Floor(t)) < 0.1f ? 0.7f : 1;
                    img[i, j] = new SixLabors.ImageSharp.PixelFormats.Rgba32((byte)(255 * k * band), (byte)(200 * band), (byte)(255 * (1 - k) * band));
                }
            }
            foreach (EntityBase e in host.Scene.Entities)
            {
                if (e is ForceFieldEntity ff)
                {
                    var c = ff.Active ? new SixLabors.ImageSharp.PixelFormats.Rgba32(255, 255, 255) : new SixLabors.ImageSharp.PixelFormats.Rgba32(128, 128, 128);
                    for (float u = -ff.Width; u <= ff.Width; u += cell / 2)
                    {
                        for (float v = -ff.Height; v <= ff.Height; v += cell / 2)
                        {
                            Vector3 p = ff.Position + ff.RightVector * u + ff.UpVector * v;
                            int pi = (int)((p.X - x0) / cell), pj = (int)((p.Z - z0) / cell);
                            if (pi >= 0 && pi < w && pj >= 0 && pj < h) img[pi, pj] = c;
                        }
                    }
                    Console.WriteLine($"  FF #{ff.Id} at ({ff.Position.X:0.0}, {ff.Position.Y:0.0}, {ff.Position.Z:0.0}) right {ff.RightVector} up {ff.UpVector}");
                }
            }
            Console.WriteLine($"floors {lo:0.00}..{hi:0.00}, {w}x{h} px, x {x0}..{x1} (left to right), z {z0}..{z1} (top to bottom)");
            img.SaveAsPng(png);
        }

        private static void List(CampaignHost host)
        {
            Console.WriteLine($"player {host.Player.Position}");
            var all = new System.Collections.Generic.List<EntityBase>();
            foreach (EntityBase e in host.Scene.Entities) all.Add(e);
            foreach (EntityBase e in all.OrderBy(e => e.Id))
            {
                if (e is ForceFieldEntity ff)
                {
                    Console.WriteLine($"  FF #{ff.Id} type {ff.Data.Type} active {ff.Active} pos {ff.Position} plane {ff.Plane} w {ff.Width:0.00} h {ff.Height:0.00}");
                }
                else if (e is PlatformEntity p)
                {
                    Console.WriteLine($"  PLAT #{p.Id} model {p.Data.ModelId} {Metadata.GetPlatformById((int)p.Data.ModelId)?.Name} pos {p.Position} flags {p.Flags} active {p.Active}");
                }
                else if (e is EnemySpawnEntity es)
                {
                    Console.WriteLine($"  SPAWN #{es.Id} {es.Data.EnemyType} pos {es.Position} active {es.Active}");
                }
                else if (e is EnemyInstanceEntity ei)
                {
                    Console.WriteLine($"  ENEMY {ei.GetType().Name} pos {ei.Position}");
                }
                else if (e.Type == EntityType.Door || e.Type == EntityType.Teleporter || e.Type == EntityType.JumpPad
                    || e.Type == EntityType.AreaVolume || e.Type == EntityType.TriggerVolume)
                {
                    Console.WriteLine($"  {e.Type} #{e.Id} pos {e.Position}");
                }
            }
        }
    }
}
