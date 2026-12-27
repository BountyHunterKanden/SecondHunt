using System;
using System.Collections.Generic;
using System.Linq;
using MphRead.Entities;
using MphRead.Formats;
using MphRecomp.Arenas;
using MphRecomp.Campaign;
using MphRecomp.Multiplayer;
using OpenTK.Mathematics;

namespace MphRead
{
    // -echoesmodestest root=<import dir> [arena=<name>] [mode=] [seconds=90] [where] [bots]: the owner's baked mode markers on the six Echoes
    // multiplayer maps (2026-12-25, "bake those into the maps for 0.6.3"), headless. Per map: the modes it offers, every
    // marker on solid floor, its heavy pads found on the arena's own pads, a match of each mode with bots loads the markers
    // and nothing of its own, and the bots play it (points scored, reported); a replay of the public builds' file still
    // passes in Battle and not in a mode the markers are for.
    internal static class EchoesModesTest
    {
        static string? Arg(string[] args, string key) =>
            args.FirstOrDefault(a => a.StartsWith(key + "=", StringComparison.Ordinal))?[(key.Length + 1)..];

        public static void Run(string[] args)
        {
            System.Diagnostics.Trace.Listeners.Clear();
            if (!ToolPaths.UseDesktopExtraction()) return;
            string root = Arg(args, "root") ?? throw new ArgumentException("root=<import dir> needed");
            int seconds = int.Parse(Arg(args, "seconds") ?? "90");
            EchoesArena.ImportRoot = root;
            EchoesArena.RegisterImported(root);
            int fails = 0;
            void Check(bool ok, string what) { if (!ok) fails++; Console.WriteLine($"    {(ok ? "ok  " : "FAIL")} {what}"); }
            static Vector3 V(float[] v) => new(v[0], v[1], v[2]);
            var old = new Dictionary<int, string> { [1001] = "5b5706cd/408", [1002] = "ff8bf514/382", [1003] = "56180f82/608",
                [1004] = "3418398a/389", [1005] = "c92c555f/392", [1006] = "04eedbfe/404" };
            GameMode[] modes = { GameMode.Capture, GameMode.BountyTeams, GameMode.Bounty, GameMode.Nodes, GameMode.Defender };
            foreach (EchoesArena.Def def in EchoesArena.All.Where(d => old.ContainsKey(d.Id)))
            {
                if (Arg(args, "arena") is string only && !def.InGameName.Contains(only, StringComparison.OrdinalIgnoreCase)) continue;
                RoomMetadata? meta = MatchArenas.Find(def.Room);
                if (meta == null) { Check(false, $"{def.InGameName} not imported in root"); continue; }
                PickupPlacement.FileData file = PlacedPickups.Files[def.Id];
                Console.WriteLine($"  {def.InGameName}: offers " + string.Join(", ", modes.Where(m => MatchArenas.Supports(meta, m))));
                Check(PlacedPickups.SameInMode(def.Id, old[def.Id], GameMode.Battle) && !PlacedPickups.SameInMode(def.Id, old[def.Id], GameMode.Nodes)
                    && !PlacedPickups.SameInMode(def.Id, "00000000/1", GameMode.Battle), "a 0.6.2 replay's file passes in Battle only");
                Check((BotMarks.StampRecipe(def.Key, "x") != "x") == (file.HeavyPads is { Count: > 0 }),
                    file.HeavyPads != null ? "heavy pads: an import from before them is offered the update (the carriers' routes); it still plays (-upgradetest)" : "no heavy pads: an older import stays current");
                foreach (GameMode mode in modes.Where(m => MatchArenas.Supports(meta, m) && (Arg(args, "mode") ?? m.ToString()) == m.ToString()))
                {
                    var s = MatchSettings.Quick(mode, def.Room, Hunter.Samus, 3);
                    s.TimeLimitSeconds = seconds;
                    s.PointGoal = 999;
                    using CampaignHost h = CampaignHost.StartMatch(s);
                    for (int i = 0; i < 5; i++) h.Step(new CampaignInput { SelectWeapon = BeamType.None });
                    var all = new List<EntityBase>();
                    foreach (EntityBase e in h.Scene.Entities) all.Add(e);
                    int flags = all.Count(e => e is OctolithFlagEntity), bases = all.Count(e => e is FlagBaseEntity),
                        nodes = all.Count(e => e is NodeDefenseEntity);
                    Check((flags, bases, nodes) == PickupPlacement.ModeCounts(file, mode), $"{mode}: {flags} octoliths, {bases} bases, {nodes} nodes, as placed");
                    foreach (EntityBase e in all.Where(e => e is OctolithFlagEntity or FlagBaseEntity or NodeDefenseEntity))
                    {
                        CollisionResult res = default;
                        if (!CollisionDetection.CheckBetweenPoints(e.Position.AddY(0.5f), e.Position.AddY(-1.9f), TestFlags.Players, h.Scene, ref res))
                            Check(false, $"{mode}: {e.Type} at {e.Position} has no floor under it");
                    }
                    if (file.HeavyPads != null)
                        Check(all.Count(e => e is JumpPadEntity { HostHeavyCarry: true }) >= file.HeavyPads.Count(p => p != null), $"{mode}: its {file.HeavyPads.Count} heavy pads are marked");
                    int[] kept = new int[4];
                    long taken = 0;
                    var trail = new List<string>();
                    while (!h.Ended && h.Frame < seconds * 60 + 300)
                    {
                        h.Step(new CampaignInput { SelectWeapon = BeamType.None });
                        for (int p = 0; p < 4; p++) kept[p] = Math.Max(kept[p], GameState.Points[p]);
                        if (PlayerEntity.Players.Any(p => p.OctolithFlag != null)) taken++;
                        if (args.Contains("bots") && h.Frame % 300 == 0) // where every bot is
                            trail.Add($"{h.Frame / 60}s:" + string.Join("", Enumerable.Range(1, 3).Select(k => PlayerEntity.Players[k]).Select(p => $"({p.Position.X:0},{p.Position.Y:0},{p.Position.Z:0})")));
                        if (h.Frame % (args.Contains("where") ? 180 : 600) == 0) // who carries, how far from the drop, and how far he came in 10 s
                            foreach (PlayerEntity p in PlayerEntity.Players.Where(p => p.OctolithFlag != null && p.Health > 0))
                            {
                                float d = all.Where(e => e is FlagBaseEntity).Select(e => (e.Position - p.Position).Length).DefaultIfEmpty(0).Min();
                                trail.Add($"{h.Frame / 60}s:{p.SlotIndex}@{d:0}u" + (args.Contains("where") ? $"({p.Position.X:0.0},{p.Position.Y:0.0},{p.Position.Z:0.0}{(p.IsAltForm ? " alt" : "")})" : ""));
                            }
                    }
                    Console.WriteLine($"         {mode}: {seconds} s of bots, points {string.Join("/", kept)}, an octolith carried {taken / 60f:0.0} s, defended {string.Join("/", GameState.TeamTime.Take(4).Select(t => $"{t:0}"))}, carriers (distance to a base) {string.Join(" ", trail)}");
                }
            }
            Console.WriteLine(fails == 0 ? "  PASS" : $"  FAILED {fails}");
        }
    }
}
