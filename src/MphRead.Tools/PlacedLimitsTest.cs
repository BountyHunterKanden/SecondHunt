using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MphRead.Entities;
using MphRead.Formats;
using MphRecomp.Arenas;
using MphRecomp.Campaign;
using MphRecomp.Multiplayer;
using MphRecomp.Replay;
using OpenTK.Mathematics;

namespace MphRead
{
    // -placedlimitstest [arena=Combat Hall]: the placer's invisible walls refuse the Trooper's cling and its max height stops
    // jumps, pads and alt forms (owner 2026-12-25), headless, in real matches with a made-up placement file:
    //   - rule on (the default): the Trooper jumping at a placed wall with Jump held never clings, the wall still stops him;
    //     rule off (as replays from before it): he does cling, so the script would have shown it
    //   - both recordings, saved and loaded, replay exactly, stamped 513+ (on) and below (off)
    //   - max height: a jump, a jump pad and a morph ball on the pad never take the top of the body past it, and do without
    //     it; one under the player's own head neither moves nor sinks him
    //   - the placer sets, saves, reads back and clears it, and an unset one isn't in the file
    internal static class PlacedLimitsTest
    {
        public static void Run(string[] args)
        {
            System.Diagnostics.Trace.Listeners.Clear();
            if (!ToolPaths.UseDesktopExtraction()) return;
            string name = args.FirstOrDefault(a => a.StartsWith("arena=", StringComparison.Ordinal))?[6..] ?? "Combat Hall";
            RoomMetadata arena = MatchArenas.Find(name) ?? throw new ArgumentException($"no arena {name}");
            int fails = 0;
            void Check(bool ok, string what) { if (!ok) fails++; Console.WriteLine($"    {(ok ? "ok  " : "FAIL")} {what}"); }
            MatchSettings Settings(bool? rule, bool solo = false, bool placed = true)
            {
                var s = new MatchSettings { Mode = GameMode.Battle, Arena = arena.Name, TimeLimitSeconds = 36000, PlacedWallNoCling = rule, Solo = solo, PlacedPickups = solo ? placed : null };
                s.Players.Add(new MatchPlayer { Hunter = Characters.Trooper.Base, Nickname = "Player1", Character = Characters.Trooper.Id });
                if (!solo) s.Players.Add(new MatchPlayer { Hunter = Hunter.Samus, Bot = true, BotLevel = 0, Recolor = 1 });
                return s;
            }
            var idle = new CampaignInput { SelectWeapon = BeamType.None };
            CampaignHost Start(MatchSettings s, ReplayRecorder? rec = null)
            {
                CampaignHost h = CampaignHost.StartMatch(s);
                rec?.Started(h.Scene);
                int settled = 0;
                for (int i = 0; i < 900 && settled < 60; i++) // in (Shoot spawns him), then down on the floor
                {
                    bool alive = h.Player.Health > 0;
                    settled = alive ? settled + 1 : 0;
                    var go = new CampaignInput { SelectWeapon = BeamType.None, Buttons = !alive && i % 2 == 0 ? CampaignButtons.Shoot : 0 };
                    h.Step(go);
                    rec?.Step(go, h.Scene);
                }
                if (settled < 60) throw new InvalidOperationException("he never spawned");
                return h;
            }
            string dir = Path.Combine(Path.GetTempPath(), "mph_placedlimits_" + Environment.ProcessId);
            Directory.CreateDirectory(dir);
            var files = (Dictionary<int, PickupPlacement.FileData>)PlacedPickups.Files;
            int roomId = Metadata.GetRoomByName(arena.Name).Item2;
            files.TryGetValue(roomId, out PickupPlacement.FileData? shipped);
            var file = new PickupPlacement.FileData { RoomId = roomId };
            files[roomId] = file;
            static float[] A(Vector3 v) => new[] { v.X, v.Y, v.Z };
            try
            {
                // the same spawn every start (the same random seed): an open way from it
                Vector3 start, ahead = Vector3.Zero;
                using (CampaignHost h = Start(Settings(null)))
                {
                    start = h.Player.Position;
                    for (int k = 0; k < 16 && ahead == Vector3.Zero; k++)
                    {
                        float yaw = k * MathF.PI / 8;
                        var d = new Vector3(MathF.Sin(yaw), 0, MathF.Cos(yaw));
                        CollisionResult res = default;
                        if (!CollisionDetection.CheckBetweenPoints(start.AddY(0.8f), start.AddY(0.8f) + d * 7, TestFlags.Players, h.Scene, ref res)
                            && CollisionDetection.CheckBetweenPoints(start.AddY(0.8f) + d * 4, start.AddY(-1.5f) + d * 4, TestFlags.Players, h.Scene, ref res)) ahead = d;
                    }
                }
                Check(ahead != Vector3.Zero, $"an open way from {start}");
                var across = new Vector3(-ahead.Z, 0, ahead.X);
                Vector3 floor = start.AddY(-0.5f), mid = floor + ahead * 4;
                file.Walls = new() { new PickupPlacement.WallSpotData { A = A(mid + across * 14), B = A(mid - across * 14) } };
                foreach (bool on in new[] { true, false })
                {
                    MatchSettings s = Settings(on ? null : false);
                    var rec = new ReplayRecorder(s, "placedlimitstest");
                    int clings; float far = 0, lastTurn = 9; int sign = 1;
                    using (CampaignHost h = Start(s, rec))
                    {
                        PlayerEntity me = h.Player;
                        // turn to the wall by script (a recording holds inputs only), then run and jump at it, Jump held in the air
                        for (int i = 0; i < 900; i++)
                        {
                            var input = new CampaignInput { SelectWeapon = BeamType.None };
                            Vector3 aim = me.NetAimVector;
                            float turn = MathF.Atan2(aim.X * ahead.Z - aim.Z * ahead.X, aim.X * ahead.X + aim.Z * ahead.Z);
                            // (which way a drag turns him: the way that brought him nearer last step)
                            if (MathF.Abs(turn) > lastTurn + 0.001f) sign = -sign;
                            lastTurn = MathF.Abs(turn);
                            if (lastTurn > 0.03f) input.AimDelta = new System.Numerics.Vector2(sign * MathF.Sign(turn) * MathF.Min(20, lastTurn * 60), 0);
                            if (i >= 200)
                            {
                                input.Move.Y = 1;
                                if (i % 90 >= 10) input.Buttons |= CampaignButtons.Jump;
                            }
                            h.Step(input);
                            rec.Step(input, h.Scene);
                            far = MathF.Max(far, Vector3.Dot(me.Position - start, ahead));
                        }
                        clings = me.WallClings;
                    }
                    Check(far > 2.5f && far < 4, $"rule {(on ? "on" : "off")}: the wall stops him ({far:0.00} of 4 out)");
                    Check(on ? clings == 0 : clings > 0, $"rule {(on ? "on: no cling" : "off: clings, as before")} ({clings})");
                    string path = Path.Combine(dir, on ? "on.mphr" : "off.mphr");
                    rec.File.Save(path);
                    int format = BitConverter.ToUInt16(File.ReadAllBytes(path), 8);
                    ReplayFile back = ReplayFile.Load(path);
                    string? why = ReplayPlayer.CheckBeforeStart(back);
                    int steps = 0;
                    if (why == null)
                    {
                        var player = new ReplayPlayer(back);
                        using CampaignHost replay = player.Start();
                        why = player.CheckAfterStart();
                        while (why == null && player.TryNext(out CampaignInput input))
                        {
                            replay.Step(input);
                            if (!player.Check(replay.Scene)) why = player.Failure ?? $"failed at step {player.FailedAt}";
                            else steps++;
                        }
                    }
                    Check(why == null && steps == back.Steps.Count && format >= 513 == on, $"its replay: format {format}, {steps} of {back.Steps.Count} steps exact {why}");
                }
                // max height: a standing jump, a pad straight ahead, the alt form on the pad
                file.Walls = null;
                file.JumpPads = new() { new PickupPlacement.JumpPadSpotData { Pos = A(floor + ahead * 2), Target = A(floor + ahead * 6) } };
                float body = 0;
                (float Top, float Low, float End) Rise(float? max, int kind)
                {
                    file.MaxHeight = max;
                    using CampaignHost h = Start(Settings(null, solo: true));
                    PlayerEntity me = h.Player;
                    float top = float.MinValue, low = float.MaxValue;
                    if (kind == 2)
                    {
                        for (int i = 0; i < 90; i++) h.Step(i < 2 ? new CampaignInput { SelectWeapon = BeamType.None, Buttons = CampaignButtons.Morph } : idle);
                        Check(me.IsAltForm, "in the alt form");
                    }
                    else body = me.BodyTop;
                    if (kind > 0) h.PlacePlayer(start + ahead * 2, ahead);
                    for (int i = 0; i < 150; i++)
                    {
                        var input = new CampaignInput { SelectWeapon = BeamType.None };
                        if (kind == 0 && i % 60 is > 2 and < 30) input.Buttons = CampaignButtons.Jump;
                        h.Step(input);
                        top = MathF.Max(top, me.Position.Y + me.BodyTop);
                        low = MathF.Min(low, me.Position.Y);
                    }
                    return (top, low, me.Position.Y);
                }
                string[] kinds = { "a jump", "a jump pad", "the alt form on a pad" };
                for (int kind = 0; kind < 3; kind++)
                {
                    float free = Rise(null, kind).Top;
                    float limit = (free + start.Y + (kind == 2 ? 0.5f : body)) / 2;
                    (float held, float low, _) = Rise(limit, kind);
                    Check(held <= limit + 0.001f && held > limit - 0.1f && free > limit + 0.1f, $"{kinds[kind]}: top {free:0.00} free, {held:0.00} under a max of {limit:0.00}");
                    Check(low > start.Y - 0.6f, $"... never below the floor (lowest {low:0.00}, start {start.Y:0.00})");
                }
                (float t, float l, float e) = Rise(start.Y - 1, 0);
                Check(MathF.Abs(e - start.Y) < 0.05f && l > start.Y - 0.05f && t < start.Y + body + 0.05f, $"a max under his feet: he stays put and can't jump (low {l:0.00}, top {t - body:0.00}, start {start.Y:0.00})");
                file.JumpPads.Clear();
                file.MaxHeight = null;
                using (CampaignHost h = Start(Settings(null, solo: true, placed: false)))
                {
                    var placer = new PickupPlacement(h.Scene, h.RoomId, dir);
                    placer.Save();
                    Check(!File.ReadAllText(placer.Path!).Contains("MaxHeight\": "), "unset: not in the file");
                    placer.SetMaxHeight(12.345f);
                    placer.Save();
                }
                using (CampaignHost h = Start(Settings(null, solo: true, placed: false)))
                {
                    Check(PlayerEntity.HostMaxHeight == null, "a new run starts without one");
                    var placer = new PickupPlacement(h.Scene, h.RoomId, dir);
                    Check(placer.MaxHeight is 12.34f or 12.35f && PlayerEntity.HostMaxHeight == placer.MaxHeight, $"read back by the placer, live ({placer.MaxHeight})");
                    placer.SetMaxHeight(null);
                    placer.Save();
                    Check(PlayerEntity.HostMaxHeight == null && !File.ReadAllText(placer.Path!).Contains("MaxHeight\": "), "cleared, out of the file");
                }
            }
            finally
            {
                if (shipped != null) files[roomId] = shipped; else files.Remove(roomId);
                try { Directory.Delete(dir, true); } catch (IOException) { }
            }
            Console.WriteLine(fails == 0 ? "  PASS" : $"  FAILED {fails}");
        }
    }
}
