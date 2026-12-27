using System;
using System.Collections.Generic;
using System.Linq;
using MphRecomp.Arenas;
using MphRead.Entities;
using OpenTK.Mathematics;

namespace MphRead
{
    // Monitor Station's sinking round platform (Arenas/Prime1Platform.cs;, owner 12-01; rise rule, owner
    // 12-07 "rise when no one is on it"):
    //   -platformsinktest import=<folder holding arenas/P1_MonitorStation>: Battles from that import; Samus is put on the
    //       platform's top.
    //   [rise] (today's rule, Prime1Platform.Rise): it starts down at once; taken off it mid-way down, it turns up within a
    //       frame; put back on mid-way up, it turns down within a frame; taken off again it comes to rest on top. Then she
    //       stays on it: it reaches the bottom (she ends standing in the lava over it) and stays there, turning no more, until
    //       she's off. A guest's copy fed the host's NetState 4 frames late every 2nd frame (Net/NetWorld.cs) keeps within 2 of its ~8 cm steps of the host's late place, and
    //       both end on top.
    //   [prime] (PlatformRise off: replays before format 117): Prime's whole sink, as before: it carries her down (she ends
    //       at the lava floor or lower), rises while nobody is in its box, and comes to rest on top once she's off it.
    //   [still] (SinkPlatform off: replays before format 103): it never moves.
    //   [stamp] saved and read back, each rule comes back as it played, with the format that says so.
    public static class PlatformSinkTest
    {
        public static void Run(string[] args)
        {
            string? import = args.Skip(1).FirstOrDefault(a => a.StartsWith("import="))?[7..];
            if (import == null)
            {
                Console.WriteLine("usage: -platformsinktest import=<folder>");
                return;
            }
            if (!ToolPaths.UseDesktopExtraction()) return;
            EchoesArena.ImportRoot = import;
            EchoesArena.EnsureRegistered();
            Console.WriteLine($"registered from the import: {EchoesArena.RegisterImported(import)}");
            bool pass = Rise() & Once(sink: true) & Once(sink: false)
                & Stamp(null, null, 135) & Stamp(null, false, 105) & Stamp(false, false, 101)
                & Stamp(null, null, 137, play: true) & Stamp(null, false, 115, play: true) & Stamp(null, null, 139, play: true, reach: true); // (135-139: 117-121 + the click buffer, Hyper Beam and give-up fixes)
            Console.WriteLine(pass ? "PASS" : "FAIL");
        }

        // the replay stamp (crates' rule on, as in this dev build; the move play and the goal reach as asked, null = off as
        // MatchStart plays them). A rise-on file must also read the tall crates' blast and the quarry magnet back on (before
        // 117 a move-play-off match stamped 105, which reads both off)
        static bool Stamp(bool? sink, bool? rise, int want, bool? play = null, bool? reach = null)
        {
            EchoesArena.Def def = EchoesArena.Find(Prime1Room.MonitorStationKey)!;
            var file = new MphRecomp.Replay.ReplayFile { Settings = MphRecomp.Multiplayer.MatchSettings.Quick(GameMode.Battle, def.Room, Hunter.Samus, 1, 0) };
            file.Settings.CrateHealthPending = true;
            file.Settings.SinkPlatform = sink;
            file.Settings.PlatformRise = rise;
            file.Settings.BotMovePlay = play;
            file.Settings.BotGoalReach = reach;
            using var stream = new System.IO.MemoryStream();
            file.Write(stream);
            int format = BitConverter.ToUInt16(stream.ToArray(), 8);
            stream.Position = 0;
            MphRecomp.Multiplayer.MatchSettings back = MphRecomp.Replay.ReplayFile.Read(stream).Settings;
            bool riseOn = (rise ?? true) && (sink ?? true);
            bool riseBack = (back.PlatformRise ?? true) && (back.SinkPlatform ?? true);
            bool good = format == want && (back.SinkPlatform ?? true) == (sink ?? true) && riseBack == riseOn
                && (back.BotMovePlay ?? false) == (play ?? false) && (back.BotGoalReach ?? false) == (reach ?? false)
                && back.CrateHealthPending == true
                && (!riseOn || ((back.TallCrateBlast ?? true) && (back.QuarryMagnet ?? true)));
            Console.WriteLine($"[stamp] sink {On(sink)}, rise {On(rise)}, move play {On(play ?? false)}, goal reach {On(reach ?? false)}: format {format}, read back "
                + $"sink {On(back.SinkPlatform)}, rise {On(back.PlatformRise)}, move play {On(back.BotMovePlay ?? false)}, goal reach {On(back.BotGoalReach ?? false)}, "
                + $"tall blast {On(back.TallCrateBlast)}, magnet {On(back.QuarryMagnet)}, crates {On(back.CrateHealthPending)}{(good ? "" : $"  FAIL: want {want}")}");
            return good;
        }

        static string On(bool? b) => b ?? true ? "on" : "off";

        static (MphRecomp.Campaign.CampaignHost Host, Prime1PlatformEntity? Pf) Start(bool? sink, bool? rise, string tag)
        {
            EchoesArena.Def def = EchoesArena.Find(Prime1Room.MonitorStationKey)!;
            var settings = MphRecomp.Multiplayer.MatchSettings.Quick(GameMode.Battle, def.Room, Hunter.Samus, 1, 0);
            settings.TimeLimitSeconds = 600;
            settings.SinkPlatform = sink;
            settings.PlatformRise = rise;
            var host = MphRecomp.Campaign.CampaignHost.StartMatch(settings);
            Prime1PlatformEntity? pf = null;
            foreach (EntityBase e in host.Scene.Entities)
            {
                if (e is Prime1PlatformEntity p) pf = p;
            }
            Console.WriteLine($"[{tag}] platform {(pf != null ? $"spawned (id {pf.Id}, drop {pf.Spot.Drop:0.###}, speed down {pf.Spot.SpeedDown:0.###} up {pf.Spot.SpeedUp:0.###} a second)" : "MISSING")}");
            return (host, pf);
        }

        // today's rule: turns back mid-way both ways, rests at the bottom while ridden, a guest's copy keeps up
        static bool Rise()
        {
            (MphRecomp.Campaign.CampaignHost host, Prime1PlatformEntity? pf) = Start(null, null, "rise");
            using var _ = host;
            if (pf == null) return false;
            PlayerEntity me = PlayerEntity.Players[0];
            Vector3 top = Prime1Platform.V(pf.Spot.Center);
            Vector3 away = top + new Vector3(12, 6, 0);
            // a guest's copy: not in the scene, fed the host's byte 4 frames late every 2nd frame, a step a frame the way it heads
            var guest = new Prime1PlatformEntity(-1, pf.Spot, null, host.Scene);
            var sent = new Queue<(long Frame, (bool Up, bool Hit, int Breaks) State)>();
            var hostPast = new Queue<float>();
            float step = pf.Spot.Drop / 63, guestWorst = 0;
            const int Late = 4;
            // phases: 0 wait to spawn, 1 on (down), 2 off mid-way down, 3 back on mid-way up, 4 off to the top, 5 on to the
            // bottom and stay, 6 off to the top
            int phase = 0;
            long since = 0;
            float turnUpAt = -1, turnDownAt = -1, bottomStay = -1;
            int turnUpLag = -1, turnDownLag = -1, startLag = -1;
            bool atBottomWhileOn = false, endTop = false;
            int movesAt5 = 0;
            for (int f = 0; f < 60 * 60 && phase < 7; f++)
            {
                long t = host.Frame - since;
                switch (phase)
                {
                case 0:
                    if (me.LoadFlags.TestFlag(LoadFlags.Spawned) && me.Health > 0 && host.Frame > 60)
                    {
                        me.Teleport(top.AddY(0.6f), Vector3.UnitZ, host.Scene.GetNodeRefContaining(top));
                        phase = 1;
                        since = host.Frame;
                    }
                    break;
                case 1:
                    if (startLag < 0 && pf.Offset > 0) startLag = (int)t;
                    if (t >= 90) // 1.5 s down: off it
                    {
                        me.Teleport(away, Vector3.UnitZ, host.Scene.GetNodeRefContaining(away));
                        turnUpAt = pf.Offset;
                        phase = 2;
                        since = host.Frame;
                        Console.WriteLine($"  off it {pf.Offset:0.###} down (of {pf.Spot.Drop:0.###}), heading down {pf.HeadingDown}");
                    }
                    break;
                case 2:
                    if (turnUpLag < 0 && !pf.HeadingDown) { turnUpLag = (int)t; Console.WriteLine($"  {t} frames later: heading up at {pf.Offset:0.###} down"); }
                    if (pf.Offset <= turnUpAt / 2) // half way back up: on again
                    {
                        Vector3 on = top.AddY(0.6f - pf.Offset);
                        me.Teleport(on, Vector3.UnitZ, host.Scene.GetNodeRefContaining(on));
                        turnDownAt = pf.Offset;
                        phase = 3;
                        since = host.Frame;
                        Console.WriteLine($"  back on it rising, {pf.Offset:0.###} down");
                    }
                    break;
                case 3:
                    if (turnDownLag < 0 && pf.HeadingDown) { turnDownLag = (int)t; Console.WriteLine($"  {t} frames later: heading down at {pf.Offset:0.###} down"); }
                    if (t >= 60)
                    {
                        me.Teleport(away, Vector3.UnitZ, host.Scene.GetNodeRefContaining(away));
                        phase = 4;
                        since = host.Frame;
                        Console.WriteLine($"  off it again, {pf.Offset:0.###} down");
                    }
                    break;
                case 4:
                    if (pf.AtTop && t > 30)
                    {
                        Console.WriteLine($"  {t} frames later: at rest on top; on it for the whole ride");
                        me.Teleport(top.AddY(0.6f), Vector3.UnitZ, host.Scene.GetNodeRefContaining(top));
                        movesAt5 = pf.Moves;
                        phase = 5;
                        since = host.Frame;
                    }
                    break;
                case 5:
                    if (pf.Offset >= pf.Spot.Drop - 0.0005f && bottomStay < 0) { bottomStay = t; Console.WriteLine($"  {t} frames on: at the bottom, Samus y {me.Position.Y:0.###} hp {me.Health}"); }
                    if (bottomStay >= 0 && t >= bottomStay + 30)
                    {
                        atBottomWhileOn = pf.Offset >= pf.Spot.Drop - 0.0005f && pf.HeadingDown && pf.Moves - movesAt5 == 1;
                        Console.WriteLine($"  half a second at the bottom: {pf.Offset:0.###} down, heading down {pf.HeadingDown}, turns since she got on {pf.Moves - movesAt5}, Samus y {me.Position.Y:0.###} hp {me.Health}");
                        me.Teleport(away, Vector3.UnitZ, host.Scene.GetNodeRefContaining(away));
                        phase = 6;
                        since = host.Frame;
                    }
                    if (t > 60 * 10) { Console.WriteLine($"  never reached the bottom: {pf.Offset:0.###} down, Samus hp {me.Health}"); phase = 6; since = host.Frame; }
                    break;
                case 6:
                    if (pf.AtTop && t > 30) { endTop = true; phase = 7; Console.WriteLine($"  {t} frames later: back on top"); }
                    break;
                }
                if (phase >= 1 && host.Frame % 20 == 0) Console.WriteLine($"    f{host.Frame} phase {phase}: down {pf.Offset:0.###} heading {(pf.HeadingDown ? "down" : "up")}, guest {guest.Offset:0.###}, Samus y {me.Position.Y:0.###}");
                host.Step(new MphRecomp.Campaign.CampaignInput { SelectWeapon = BeamType.None });
                // the guest: the host's byte after this step, arriving Late frames on, every 2nd frame
                if (host.Frame % 2 == 0) sent.Enqueue((host.Frame, pf.NetState));
                while (sent.Count > 0 && sent.Peek().Frame + Late <= host.Frame)
                {
                    var s = sent.Dequeue().State;
                    guest.NetApply(s.Up, s.Hit, s.Breaks);
                }
                guest.Advance();
                hostPast.Enqueue(pf.Offset);
                if (hostPast.Count > Late + 2)
                {
                    float late = hostPast.Dequeue();
                    if (phase >= 1) guestWorst = MathF.Max(guestWorst, MathF.Min(MathF.Abs(guest.Offset - late), MathF.Abs(guest.Offset - pf.Offset)));
                }
            }
            for (int f = 0; f < 30; f++) // let the guest catch up
            {
                host.Step(new MphRecomp.Campaign.CampaignInput { SelectWeapon = BeamType.None });
                if (host.Frame % 2 == 0) { var s = pf.NetState; guest.NetApply(s.Up, s.Hit, s.Breaks); }
                guest.Advance();
            }
            bool midUp = turnUpAt > 0.5f && turnUpAt < pf.Spot.Drop - 0.5f && turnUpLag is >= 0 and <= 1;
            bool midDown = turnDownAt > 0.25f && turnDownAt < pf.Spot.Drop - 0.5f && turnDownLag is >= 0 and <= 1;
            bool guestGood = guestWorst <= 2 * step && guest.Offset == 0 && pf.Offset == 0;
            Console.WriteLine($"  rise: starts {startLag} frames on; turned up mid-way {midUp} (at {turnUpAt:0.###}, {turnUpLag} frames); turned down mid-way {midDown} "
                + $"(at {turnDownAt:0.###}, {turnDownLag} frames); stays at the bottom while on {atBottomWhileOn}; ends on top {endTop}; guest worst {guestWorst:0.###} "
                + $"(limit {2 * step:0.###}), guest end {guest.Offset:0.###}, turns {pf.Moves}");
            return startLag is >= 0 and <= 2 && midUp && midDown && atBottomWhileOn && endTop && guestGood;
        }

        // Prime's whole sink (rise off) or still (sink off): as before the rise rule
        static bool Once(bool sink)
        {
            (MphRecomp.Campaign.CampaignHost host, Prime1PlatformEntity? pf) = Start(sink ? null : false, false, sink ? "prime" : "still");
            using var _ = host;
            if (pf == null) return false;
            PlayerEntity me = PlayerEntity.Players[0];
            Vector3 top = Prime1Platform.V(pf.Spot.Center);
            bool placed = false, off = false;
            long placedAt = 0;
            int startFrame = -1;
            float lowest = float.MaxValue, maxOffset = 0;
            bool rose = false;
            for (int f = 0; f < 60 * 40; f++)
            {
                var input = new MphRecomp.Campaign.CampaignInput { SelectWeapon = BeamType.None };
                if (!placed && me.LoadFlags.TestFlag(LoadFlags.Spawned) && me.Health > 0 && host.Frame > 60)
                {
                    me.Teleport(top.AddY(0.6f), Vector3.UnitZ, host.Scene.GetNodeRefContaining(top));
                    placed = true;
                    placedAt = host.Frame;
                }
                if (placed && !off)
                {
                    long t = host.Frame - placedAt;
                    if (startFrame < 0 && pf.Moves > 0) { startFrame = (int)t; Console.WriteLine($"  {t} frames on: it starts down"); }
                    if (me.Health > 0) lowest = MathF.Min(lowest, me.Position.Y);
                    if (pf.Offset > maxOffset) maxOffset = pf.Offset;
                    if (pf.Moves >= 2) rose = true;
                    if (t % 60 == 0) Console.WriteLine($"  t {t / 60} s: platform down {pf.Offset:0.###} (moves {pf.Moves}), Samus y {me.Position.Y:0.###} hp {me.Health}");
                    // off it after 15 s: put her on a bridge spot away from it (a spawn)
                    if (t >= 15 * 60)
                    {
                        Vector3 away = top + new Vector3(0, 6, 0) + new Vector3(12, 0, 0);
                        me.Teleport(away, Vector3.UnitZ, host.Scene.GetNodeRefContaining(away));
                        off = true;
                    }
                }
                host.Step(input);
            }
            Console.WriteLine($"  end: moves {pf.Moves}, at top {pf.AtTop}, down {pf.Offset:0.###}; most down {maxOffset:0.###}, Samus lowest y {lowest:0.###} (top {top.Y:0.###})");
            if (!sink) return pf.Moves == 0 && pf.Offset == 0;
            return startFrame is >= 0 and < 30 && maxOffset >= pf.Spot.Drop - 0.001f && lowest < top.Y - 1.5f && rose && pf.AtTop;
        }
    }
}
