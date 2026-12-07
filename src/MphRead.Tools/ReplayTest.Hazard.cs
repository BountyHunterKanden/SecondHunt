using System;
using System.Collections.Generic;
using System.Reflection;
using MphRead.Entities;
using MphRecomp.Arenas;
using MphRecomp.Campaign;
using MphRecomp.Replay;

namespace MphRead
{
    // -replayhazard <file> [seat@fromSec-toSec]: plays a replay and lists every stretch a bot stood on a floor that hurt it
    // (MPH lava for non-Spire, acid / Damaging floor, Echoes Dark Water pools) for 0.5 s or more; with seat@from-to also a
    // line per frame for that seat with the AI's jump state (owner 12-01: Trace sat in Monitor Station's lava at 2:27 and in
    // Shooting Gallery's acid at 2:35)
    internal static partial class ReplayTest
    {
        public static void HazardTrace(string[] args)
        {
            if (args.Length < 2)
            {
                Console.WriteLine("usage: -replayhazard <file> [seat@fromSec-toSec]");
                return;
            }
            int dSeat = -1;
            float dFrom = 0, dTo = 0;
            if (args.Length > 2)
            {
                dSeat = Int32.Parse(args[2].Split('@')[0]);
                dFrom = Single.Parse(args[2].Split('@')[1].Split('-')[0]);
                dTo = Single.Parse(args[2].Split('-')[1]);
            }
            if (!Setup())
            {
                return;
            }
            ReplayFile file = ReplayFile.Load(args[1]);
            Console.WriteLine($"{file.Settings.Mode} in {file.Settings.Arena}, {file.Steps.Count} steps, local seat {file.Settings.LocalSeat}");
            var tracker = new BotHazard.Tracker();
            // item stalls, BotProbe's rule: beside its target item (3.5 m across) 1.5 s with no gain of a quarter unit
            var stallItem = new ItemInstanceEntity?[8];
            var stallFrom = new int[8];
            var stallBest = new float[8];
            int stalls = 0;
            int StallSteps = int.TryParse(Environment.GetEnvironmentVariable("MPH_STALL_STEPS"), out int ss) ? ss : 90; // (dev: a shorter stall)
            _beforeStep = host =>
            {
                tracker.Step(host, (int)host.Frame, line => Console.WriteLine(line));
                for (int i = 0; i < 8 && i < PlayerEntity.MaxPlayers; i++)
                {
                    PlayerEntity q = PlayerEntity.Players[i];
                    ItemInstanceEntity? it = q.IsBot ? q.AiData.HostTargetItem : null;
                    if (it == null || q.Health == 0 || GameState.MatchState != MatchState.InProgress || it != stallItem[i]
                        || (it.Position - q.Position).Xz.Length > 3.5f || (it.Position - q.Position).Length < stallBest[i] - 0.25f)
                    {
                        stallItem[i] = it;
                        stallFrom[i] = (int)host.Frame;
                        stallBest[i] = it == null ? 0 : (it.Position - q.Position).Length;
                    }
                    else if ((int)host.Frame - stallFrom[i] == StallSteps)
                    {
                        stalls++;
                        Console.WriteLine($"  item stall s{i} {q.Hunter} f{host.Frame} ({host.Frame / 3600}:{host.Frame / 60 % 60:00}) at {q.Position.X:0.0} {q.Position.Y:0.0} {q.Position.Z:0.0} item {it.ItemType} {it.Position.X:0.0} {it.Position.Y:0.0} {it.Position.Z:0.0}");
                    }
                }
                float t = host.Frame / 60f;
                if (dSeat >= 0 && t >= dFrom && t <= dTo)
                {
                    PlayerEntity p = PlayerEntity.Players[dSeat];
                    Console.WriteLine(PlayerEntity.HostBotTraceLine(p, (int)host.Frame) + " | " + BotHazard.Detail(p, host) + " | " + p.AiData.HostNavDebug);
                }
            };
            try
            {
                Run r = Replay(file, View.NoDraw, types: false, reference: null, stopOnFail: false);
                Console.WriteLine(r.Verdict());
                Console.WriteLine($"ITEM STALLS {stalls}");
                Console.WriteLine($"HAZARD TOTAL sits {tracker.Sits} (0.5 s+), long {tracker.Long} (2 s+), frames {tracker.Frames}");
            }
            finally
            {
                _beforeStep = null;
            }
        }
    }

    // recomp dev (12-01): what counts as a floor that hurts a bot standing on it, and a per-seat stretch counter, shared by
    // -replayhazard and -botprobe ("hazard" line). Reads only.
    internal static class BotHazard
    {
        private static readonly FieldInfo _terrain = typeof(PlayerEntity).GetField("_standTerrain", BindingFlags.NonPublic | BindingFlags.Instance)!;
        private static readonly FieldInfo _horizCol = typeof(PlayerEntity).GetField("_horizColTimer", BindingFlags.NonPublic | BindingFlags.Instance)!;

        // the floor under a standing seat hurts it this step (PlayerProcess's OnAcid / OnLava rule, EchoesFluidEntity's pools)
        public static string? Hurting(PlayerEntity p, CampaignHost host)
        {
            if (p.Health <= 0 || !p.Flags1.TestFlag(PlayerFlags1.Standing))
            {
                return null;
            }
            if (p.Flags1.TestFlag(PlayerFlags1.OnAcid))
            {
                return "acid";
            }
            if (p.Flags1.TestFlag(PlayerFlags1.OnLava) && p.Hunter != Hunter.Spire)
            {
                return "lava";
            }
            foreach (EntityBase e in host.Scene.Entities)
            {
                if (e is EchoesFluidEntity f && f.InPool(p))
                {
                    return "darkwater";
                }
            }
            return null;
        }

        public static string Detail(PlayerEntity p, CampaignHost host)
        {
            return $"sb {p.SyluxBombCount} hurt {Hurting(p, host) ?? "-"} ter {_terrain.GetValue(p)} hcol {_horizCol.GetValue(p)} f1 {p.Flags1}";
        }

        public sealed class Tracker
        {
            private readonly int[] _from = new int[8];
            private readonly string?[] _kind = new string?[8];
            private readonly int[] _hp = new int[8];
            private readonly OpenTK.Mathematics.Vector3[] _at = new OpenTK.Mathematics.Vector3[8];
            public int Sits, Long, Frames;
            public readonly List<string> Lines = new();

            public Tracker()
            {
                Array.Fill(_from, -1);
            }

            public void Step(CampaignHost host, int frame, Action<string>? print)
            {
                for (int i = 0; i < PlayerEntity.MaxPlayers && i < 8; i++)
                {
                    PlayerEntity p = PlayerEntity.Players[i];
                    if (!p.IsBot || !p.LoadFlags.TestFlag(LoadFlags.Active))
                    {
                        continue;
                    }
                    // a short hop off the floor (Standing drops for a few steps) doesn't end a stretch: 20 steps' grace
                    string? kind = GameState.MatchState == MatchState.InProgress ? Hurting(p, host) : null;
                    if (kind != null)
                    {
                        Frames++;
                        if (_from[i] < 0)
                        {
                            _from[i] = frame;
                            _kind[i] = kind;
                            _hp[i] = p.Health;
                            _at[i] = p.Position;
                        }
                        _lastOn[i] = frame;
                        _safe[i] = 0;
                    }
                    // the stretch ends on a safe floor (standing 20 steps off the hazard), on death, or after 3 s in the air; hops
                    // inside the lava (Monitor Station seed 15: 70 s of hops, each stand under 0.5 s) stay one stretch
                    else if (_from[i] >= 0 && (p.Flags1.TestFlag(PlayerFlags1.Standing) ? ++_safe[i] > 20 : frame - _lastOn[i] > 180) || _from[i] >= 0 && p.Health <= 0)
                    {
                        int len = _lastOn[i] - _from[i];
                        if (len >= 30)
                        {
                            Sits++;
                            if (len >= 120) Long++;
                            string line = $"  sit s{i} {p.Hunter} on {_kind[i]} f{_from[i]}-{_lastOn[i]} ({len / 60f:0.0} s, {_from[i] / 3600}:{_from[i] / 60 % 60:00}) at {_at[i].X:0.0} {_at[i].Y:0.0} {_at[i].Z:0.0} hp {_hp[i]}->{p.Health}"
                                + $" end {p.Position.X:0.0} {p.Position.Y:0.0} {p.Position.Z:0.0} {(p.Health <= 0 ? "DIED" : "")}";
                            Lines.Add(line);
                            print?.Invoke(line);
                        }
                        _from[i] = -1;
                        _safe[i] = 0;
                    }
                }
            }

            private readonly int[] _lastOn = new int[8];
            private readonly int[] _safe = new int[8];
        }
    }
}
