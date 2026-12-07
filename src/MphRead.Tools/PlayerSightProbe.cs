using System;
using System.Collections.Generic;
using System.Linq;
using MphRead.Entities;
using MphRead.Formats;
using MphRead.Formats.Culling;
using MphRecomp.Campaign;
using MphRecomp.Multiplayer;
using OpenTK.Mathematics;

namespace MphRead
{
    // -playersightprobe [arena=High Ground] [steps=36000] [bots=3] [hold=300] (invisible players, High Ground statue report,
    // 2026-11-24). Earlier checks asked "is the puppet in the part the host has it in"; this asks the screen's own question:
    // is a player in plain sight (in the view, clear line from the eye to its head, middle or feet) while the draw leaves
    // its body out (PlayerEntity.Draw's room-part check, read back from Flags2.DrawnThirdPerson). The viewer is each bot's
    // own camera in turn (Scene.HostView, hold steps each), with the app's widened draw walk. Every part here is the
    // host's true one, so anything counted is the room-part cull itself, not the netcode.
    internal static class PlayerSightProbe
    {
        public static void Run(string[] args)
        {
            System.Diagnostics.Trace.Listeners.Clear();
            if (!ToolPaths.UseDesktopExtraction()) return;
            string Arg(string key, string fallback) => args.Skip(1).FirstOrDefault(a => a.StartsWith(key + "="))?[(key.Length + 1)..] ?? fallback;
            string arenaName = Arg("arena", "High Ground");
            int steps = Int32.Parse(Arg("steps", "36000"));
            int bots = Int32.Parse(Arg("bots", "3"));
            int hold = Int32.Parse(Arg("hold", "300"));
            PlayerEntity.HostDrawPlayersAnyPart = Arg("anypart", "1") != "0"; // anypart=0: the room-part cull as before (0.5.2)
            if (Arg("replay", "") is { Length: > 0 } replayPath)
            {
                RunReplay(replayPath, Int32.Parse(Arg("view", "0")));
                return;
            }
            RoomMetadata arena = MatchArenas.Find(arenaName) ?? throw new ArgumentException("no arena " + arenaName);
            MatchSettings settings = MatchSettings.Quick(GameMode.Battle, arena.Name, Hunter.Samus, bots);
            settings.PointGoal = 99;
            settings.TimeLimitSeconds = steps / 60 + 60;
            Scene.HostDrawCullWiden = _ => 0.15f; // as the app (CampaignLookAhead.LookCullWiden is never 0)
            using CampaignHost host = CampaignHost.StartMatch(settings, collectDrawItems: true, viewWidth: 1920, viewHeight: 1080);
            Scene scene = host.Scene;
            int watch = 1;
            scene.HostBeforeCamera = () =>
            {
                PlayerEntity w = PlayerEntity.Players[watch];
                scene.HostView = w.LoadFlags.TestFlag(LoadFlags.Spawned) && w.Health > 0 && w.CameraInfo.NodeRef.PartIndex != -1
                    ? new HostView(w.CameraInfo.Position, w.CameraInfo.Target, w.CameraInfo.UpVector, 0) : null;
            };
            var idle = new CampaignInput { SelectWeapon = BeamType.None };
            int inSight = 0, undrawn = 0, longest = 0;
            var run = new Dictionary<int, (int Start, string What)>();
            var runs = new List<(int Len, string Text)>();
            var spots = new Dictionary<(int Cam, int Part), int>();
            void End(int seat, int step)
            {
                if (run.Remove(seat, out var r))
                {
                    longest = Math.Max(longest, step - r.Start);
                    runs.Add((step - r.Start, $"    step {r.Start} ({r.Start / 3600}:{r.Start / 60 % 60:00}) {(step - r.Start) / 60.0:0.00} s: {r.What}"));
                }
            }
            var clock = System.Diagnostics.Stopwatch.StartNew();
            for (int step = 0; step < steps; step++)
            {
                if (step % hold == 0)
                {
                    foreach (int s in run.Keys.ToList()) End(s, step);
                    watch = 1 + step / hold % bots;
                }
                host.Step(idle);
                if (scene.HostView is not { } view) continue;
                Vector3 facing = (view.Target - view.Position).Normalized();
                for (int i = 0; i < PlayerEntity.MaxPlayers; i++)
                {
                    PlayerEntity p = PlayerEntity.Players[i];
                    // (the idle main player, seat 0, is left out: watched from another seat its body follows first-person rules)
                    if (i == watch || p.IsMainPlayer || !p.LoadFlags.TestFlag(LoadFlags.Active) || !p.LoadFlags.TestFlag(LoadFlags.Spawned) || p.Health == 0
                        || p.Flags2.TestFlag(PlayerFlags2.HideModel))
                    {
                        End(i, step);
                        continue;
                    }
                    Vector3 to = p.Position - view.Position;
                    float dist = to.Length;
                    float angle = dist > 0.01f ? MathHelper.RadiansToDegrees(MathF.Acos(Math.Clamp(Vector3.Dot(to / dist, facing), -1, 1))) : 0;
                    bool clear = false;
                    if (dist < 60 && angle < 35)
                    {
                        foreach (float y in p.IsAltForm ? new[] { 0f, 0.4f } : new[] { 0.9f, 1.6f, 0.2f })
                        {
                            CollisionResult hit = default;
                            if (!CollisionDetection.CheckBetweenPoints(view.Position, p.Position + new Vector3(0, y, 0), TestFlags.Players, scene, ref hit))
                            {
                                clear = true;
                                break;
                            }
                        }
                    }
                    if (!clear)
                    {
                        End(i, step);
                        continue;
                    }
                    inSight++;
                    if (p.Flags2.TestFlag(PlayerFlags2.DrawnThirdPerson))
                    {
                        End(i, step);
                        continue;
                    }
                    undrawn++;
                    int camPart = PlayerEntity.Players[watch].CameraInfo.NodeRef.PartIndex;
                    spots[(camPart, p.NodeRef.PartIndex)] = spots.GetValueOrDefault((camPart, p.NodeRef.PartIndex)) + 1;
                    if (!run.ContainsKey(i))
                    {
                        run[i] = (step, $"seat {i} {p.Hunter}{(p.IsAltForm ? " ALT" : "")} part {p.NodeRef.PartIndex} (geometry there:"
                            + $" {scene.GetNodeRefContaining(p.Position + new Vector3(0, 0.5f, 0)).PartIndex}) at {V(p.Position)}; viewer seat {watch}"
                            + $" part {camPart} at {V(view.Position)}, dist {dist:0.0}, angle {angle:0}, alpha {p.CurAlpha:0.00}");
                    }
                }
            }
            foreach (int s in run.Keys.ToList()) End(s, steps);
            Scene.HostDrawCullWiden = null;
            Console.WriteLine($"  any-part draw {(PlayerEntity.HostDrawPlayersAnyPart ? "ON" : "OFF")}: {clock.Elapsed.TotalMilliseconds / steps:0.0000} ms per step (sim + draw list + the probe's rays)");
            PlayerEntity.HostDrawPlayersAnyPart = true;
            Console.WriteLine($"PLAYERSIGHT {arena.InGameName} ({arena.Name}), {bots} bots, {steps} steps: in plain sight {inSight} player-frames,"
                + $" body NOT drawn {undrawn} ({100.0 * undrawn / Math.Max(1, inSight):0.00}%), {runs.Count} runs, longest {longest / 60.0:0.00} s");
            foreach (var kv in spots.OrderByDescending(k => k.Value).Take(10))
            {
                Console.WriteLine($"  viewer part {kv.Key.Cam} -> player part {kv.Key.Part}: {kv.Value} frames");
            }
            foreach (var r in runs.OrderByDescending(r => r.Len).Take(15)) Console.WriteLine(r.Text);
        }

        // replay=<file.mphreplay> [view=0] [anypart=0|1]: the same count over a recorded match, from one seat's own camera
        // (a served match's replay holds the match host's true parts; the reporter's High Ground replay, 2026-11-24)
        private static void RunReplay(string path, int watch)
        {
            MphRecomp.Replay.ReplayFile file = MphRecomp.Replay.ReplayFile.Load(path);
            Scene.HostDrawCullWiden = _ => 0.15f;
            int inSight = 0, undrawn = 0, longest = 0, runLen = 0, runStart = 0;
            string runWhat = "";
            var runs = new List<(int Len, string Text)>();
            void End()
            {
                if (runLen > 0) runs.Add((runLen, $"    step {runStart} ({runStart / 3600}:{runStart / 60 % 60:00}) {runLen / 60.0:0.00} s: {runWhat}"));
                longest = Math.Max(longest, runLen);
                runLen = 0;
            }
            MphRecomp.Replay.ReplayVerify.Result r = MphRecomp.Replay.ReplayVerify.Run(file, (step, scene) =>
            {
                Scene.CollectDrawItems = true; // the match start sets it off for a replay check
                PlayerEntity w = PlayerEntity.Players[watch];
                if (scene.HostView is { } view && step > 0)
                {
                    Vector3 facing = (view.Target - view.Position).Normalized();
                    for (int i = 0; i < PlayerEntity.MaxPlayers; i++)
                    {
                        PlayerEntity p = PlayerEntity.Players[i];
                        if (i == watch || !p.LoadFlags.TestFlag(LoadFlags.Active) || !p.LoadFlags.TestFlag(LoadFlags.Spawned) || p.Health == 0
                            || p.Flags2.TestFlag(PlayerFlags2.HideModel) || p.CurAlpha < 0.5f)
                        {
                            continue;
                        }
                        Vector3 to = p.Position - view.Position;
                        float dist = to.Length;
                        float angle = dist > 0.01f ? MathHelper.RadiansToDegrees(MathF.Acos(Math.Clamp(Vector3.Dot(to / dist, facing), -1, 1))) : 0;
                        if (dist >= 60 || angle >= 35) continue;
                        CollisionResult hit = default;
                        if (CollisionDetection.CheckBetweenPoints(view.Position, p.Position + new Vector3(0, p.IsAltForm ? 0.2f : 0.9f, 0), TestFlags.Players, scene, ref hit)) continue;
                        inSight++;
                        if (p.Flags2.TestFlag(PlayerFlags2.DrawnThirdPerson))
                        {
                            End();
                            continue;
                        }
                        undrawn++;
                        if (runLen++ == 0)
                        {
                            runStart = step;
                            runWhat = $"seat {i} {p.Hunter}{(p.IsAltForm ? " ALT" : "")} part {p.NodeRef.PartIndex} at {V(p.Position)}; viewer seat {watch} part {w.CameraInfo.NodeRef.PartIndex}, dist {dist:0.0}, angle {angle:0}";
                        }
                    }
                }
                scene.HostView = w.Health > 0 ? new HostView(w.CameraInfo.Position, w.CameraInfo.Target, Vector3.UnitY, 0) : null;
            });
            End();
            Scene.HostDrawCullWiden = null;
            Console.WriteLine($"PLAYERSIGHT replay {System.IO.Path.GetFileName(path)} ({r.Verdict}), any-part draw {(PlayerEntity.HostDrawPlayersAnyPart ? "ON" : "OFF")}, viewer seat {watch}:"
                + $" middle in plain sight {inSight} player-frames, body NOT drawn {undrawn} ({100.0 * undrawn / Math.Max(1, inSight):0.00}%), {runs.Count} runs, longest {longest / 60.0:0.00} s");
            PlayerEntity.HostDrawPlayersAnyPart = true;
            foreach (var x in runs.OrderByDescending(x => x.Len).Take(12)) Console.WriteLine(x.Text);
        }

        private static string V(Vector3 v) => $"{v.X:0.0},{v.Y:0.0},{v.Z:0.0}";
    }
}
