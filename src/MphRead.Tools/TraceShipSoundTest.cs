using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using MphRead.Entities;
using MphRead.Formats;
using MphRead.Sound;
using MphRecomp.Campaign;
using OpenTK.Mathematics;

namespace MphRead
{
    // Discord 12-01 ("You can hear Traces alt forms footsteps inside the ship"): Trace crawls onto the gunship hatch, the
    // prompt pauses the game with her crawl loop playing (muted by StopLongSfx), YES ends the room. The App's mixer
    // (GameSfxPlayer) has no ShutDown, so before the fix nothing stopped that loop, and the cockpit view's Sfx.Load
    // cleared the mute: the crawl played on in the ship. This boards the ship as Trace in alt form while crawling,
    // with a mixer stand-in that, like GameSfxPlayer, keeps whatever isn't stopped, and checks that no sourced loop
    // is left once the host is disposed (CampaignHost.Dispose -> EntityBase.HostStopSounds).
    //
    //   -traceshipsound [room] [hunter]     default UNIT2_LAND, Trace
    internal static class TraceShipSoundTest
    {
        private sealed class LoopLog : SfxInstanceBase
        {
            public readonly Dictionary<(SoundSource Source, int Id), float> Loops = new();

            public override void PlayDgn(int id, SoundSource? source, bool loop, bool noUpdate,
                float recency, bool cancellable, float amountA, float amountB)
            {
                if (loop && source != null)
                {
                    Loops[(source, id)] = amountA;
                }
            }

            public override int PlaySample(int id, SoundSource? source, bool? loop, bool noUpdate,
                float recency, bool sourceOnly, bool cancellable)
            {
                if (loop == true && source != null)
                {
                    Loops[(source, id)] = 1;
                }
                return -1;
            }

            public override void StopSoundFromSource(SoundSource source, bool force)
            {
                foreach (var key in Loops.Keys.Where(k => ReferenceEquals(k.Source, source)).ToList())
                {
                    Loops.Remove(key);
                }
            }

            public override void StopSoundFromSource(SoundSource source, int id)
            {
                Loops.Remove((source, id));
            }

            public override void StopSoundById(int id)
            {
                foreach (var key in Loops.Keys.Where(k => k.Id == id).ToList())
                {
                    Loops.Remove(key);
                }
            }

            public override void StopAllSound(bool force = false)
            {
                Loops.Clear();
            }

            public string Describe() => Loops.Count == 0 ? "none"
                : String.Join(", ", Loops.Select(l => $"0x{l.Key.Id:X} amount {l.Value:0}"));
        }

        private static (EntityBase Entity, Vector3 Point)? FindHatch(Scene scene)
        {
            foreach (EntityBase entity in scene.Entities)
            {
                if (entity is TriggerVolumeEntity trigger && (trigger.Data.ParentMessage == Message.ShipHatch
                    || trigger.Data.ChildMessage == Message.ShipHatch))
                {
                    return (trigger, trigger.Volume.GetCenter());
                }
                if (entity is AreaVolumeEntity area && area.Data.InsideMessage == Message.ShipHatch)
                {
                    var volume = (CollisionVolume)typeof(AreaVolumeEntity)
                        .GetField("_volume", BindingFlags.NonPublic | BindingFlags.Instance)!.GetValue(area)!;
                    return (area, volume.GetCenter());
                }
            }
            return null;
        }

        public static void Run(string[] args)
        {
            if (!ToolPaths.UseDesktopExtraction())
            {
                return;
            }
            string room = args.Length >= 2 ? args[1] : "UNIT2_LAND";
            Hunter hunter = args.Length >= 3 ? Enum.Parse<Hunter>(args[2], ignoreCase: true) : Hunter.Trace;
            var log = new LoopLog();
            CampaignHost host = CampaignHost.Start(room, hunter: hunter);
            bool disposed = false;
            try
            {
                for (int i = 0; i < 1000; i++) host.Step(default);
                (EntityBase Entity, Vector3 Point)? hatch = FindHatch(host.Scene);
                if (hatch == null)
                {
                    Console.WriteLine($"FAIL no ship hatch in {room}");
                    return;
                }
                Sfx.SetHost(log);
                Console.WriteLine($"  hatch {hatch.Value.Entity.Type} #{hatch.Value.Entity.Id} at {hatch.Value.Point}, flags "
                    + (hatch.Value.Entity is AreaVolumeEntity av ? av.Data.TriggerFlags.ToString()
                    : hatch.Value.Entity is TriggerVolumeEntity tv ? tv.Data.TriggerFlags.ToString() : "?"));
                // stand in the hatch, NO at the prompt, morph, crawl out and back in until the prompt comes up mid-crawl
                host.PlacePlayer(hatch.Value.Point, -Vector3.UnitZ);
                int f = 0;
                for (; f < 300 && !host.DialogPaused; f++) host.Step(default);
                for (int i = 0; i < 60 && host.DialogPaused; i++, f++)
                {
                    host.Step(new CampaignInput { DialogButton = i % 10 == 0 ? HostDialogButton.No : null });
                }
                for (int i = 0; i < 90 && !host.Player.IsAltForm; i++, f++)
                {
                    host.Step(new CampaignInput { Buttons = i == 0 ? CampaignButtons.Morph : CampaignButtons.None });
                }
                Console.WriteLine($"  {hunter} alt form {host.Player.IsAltForm} at {host.Player.Position} after {f} frames");
                bool prompted = false;
                float loopAtPrompt = 0;
                int LegFrames = Int32.TryParse(Environment.GetEnvironmentVariable("TRACESHIP_LEG"), out int lf) ? lf : 14;
                for (int leg = 0; leg < 16 && !prompted; leg++)
                {
                    // out one way, then back the other, a different heading each pair
                    float angle = leg / 2 * MathF.PI / 4;
                    float sign = leg % 2 == 0 ? 1 : -1;
                    var move = new System.Numerics.Vector2(MathF.Sin(angle) * sign, MathF.Cos(angle) * sign);
                    for (int i = 0; i < LegFrames; i++, f++)
                    {
                        host.Step(new CampaignInput { Move = move });
                        if (host.DialogPaused && host.Dialog == DialogType.YesNo)
                        {
                            prompted = true;
                            loopAtPrompt = log.Loops.Count == 0 ? 0 : log.Loops.Values.Max();
                            break;
                        }
                    }
                    if (Environment.GetEnvironmentVariable("TRACESHIP_DBG") == "1")
                    {
                        Console.WriteLine($"    leg {leg} move {move} -> {host.Player.Position} (hatch {(host.Player.Position - hatch.Value.Point).Length:0.00} away) dialog {host.DialogPaused}");
                    }
                }
                Console.WriteLine($"  prompt mid-crawl: {prompted} (frame {f}), loops then: {log.Describe()}, SfxMute {Sfx.SfxMute}");
                if (!prompted)
                {
                    Console.WriteLine("FAIL the hatch prompt never came up while crawling");
                    return;
                }
                for (int i = 0; i < 1200 && !host.Ended; i++, f++)
                {
                    host.Step(new CampaignInput { DialogButton = i % 10 == 0 ? HostDialogButton.Yes : null });
                }
                Console.WriteLine($"  session ended: {host.Ended} (frame {f})");
                string before = log.Describe();
                Console.WriteLine($"  loops alive when the room ends (what the App's mixer kept before the fix): {before}");
                host.Dispose();
                disposed = true;
                string after = log.Describe();
                Console.WriteLine($"  loops alive after CampaignHost.Dispose: {after}");
                bool ok = host.Ended && loopAtPrompt > 0 && log.Loops.Count == 0;
                Console.WriteLine(ok ? "PASS crawl loop playing at the prompt, stopped when the room ended"
                    : $"FAIL ended {host.Ended}, loop at prompt {loopAtPrompt:0}, left after dispose: {after}");
            }
            finally
            {
                if (!disposed) host.Dispose();
            }
        }
    }
}
