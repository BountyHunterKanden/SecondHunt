using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using MphRead.Entities;
using MphRead.Formats;
using MphRecomp.Arenas;
using MphRecomp.Campaign;
using MphRecomp.Multiplayer;
using OpenTK.Mathematics;

namespace MphRead
{
    // -modeofftest file=<a Main Gyro Chamber placement file> out=<scratch dir> [bots=<seconds>]: the placer's "Off in a
    // mode" (owner 2026-12-03: "remove some jump pads in main gyro chamber for capture only") and the "Pad octolith rule"
    // (owner 2026-12-03: "allow me to choose a pads octalith behavior"), headless (thread 8ca935). The import no longer
    // makes the elevators' pads (the owner places their own), so the test adds two placed pads where they stood, set to
    // "carrier rides". The file goes in as the shipped one (with two test Capture bases, bottom and top), the arena is
    // imported with it (so the bots' graph has its placed pads and the carrier's set), then: the editor switches the
    // arena's Launch Player pad and the first placed pad off in Capture, switches pads' octolith rule, saves and reads it
    // back; a Battle match keeps both pads, a Capture match drops both and no bot route crosses them; a carrier rides the
    // two "rides" pads, is bunted on a placed pad left too heavy and on an arena pad the file makes too heavy; and bots
    // play Capture with the edits.
    internal static class ModeOffTest
    {
        static string? Arg(string[] args, string key)
        {
            foreach (string a in args) if (a.StartsWith(key + "=", StringComparison.Ordinal)) return a[(key.Length + 1)..];
            return null;
        }

        static Vector3 LaunchPad = new(40.57f, -20.6f, -178.02f);      // the arena's Launch Player (bottom -> top)
        static Vector3 ElevatorIPad = new(44.12f, -20.62f, -128.25f);  // bottom -> middle (-6.66)
        static Vector3 ElevatorPad = new(37.01f, -6.64f, -128.25f);    // middle -> top (1.92)

        public static void Run(string[] args)
        {
            System.Diagnostics.Trace.Listeners.Clear();
            if (!ToolPaths.UseDesktopExtraction()) return;
            string src = Arg(args, "file") ?? throw new ArgumentException("file=<placement file> needed");
            string outDir = Arg(args, "out") ?? throw new ArgumentException("out=<scratch dir> needed");
            int botSeconds = Arg(args, "bots") is string bs ? int.Parse(bs) : 240;
            int fails = 0;
            void Check(bool ok, string what) { if (!ok) fails++; Console.WriteLine($"    {(ok ? "ok  " : "FAIL")} {what}"); }

            var opts = new JsonSerializerOptions { WriteIndented = true };
            PickupPlacement.FileData file = JsonSerializer.Deserialize<PickupPlacement.FileData>(File.ReadAllText(src))!;
            Vector3 placed1 = V(file.JumpPads[0].Pos), placed2 = V(file.JumpPads[1].Pos), placed2Target = V(file.JumpPads[1].Target);
            if (file.JumpPads.Any(j => j.Carry == true)) throw new ArgumentException("give a file with no pad set to carrier rides");
            // the elevators' pads, as the owner might place them: bottom -> middle, middle -> top, an octolith carrier rides
            Vector3 elevatorITarget = new(42.42f, -6.66f, -132.38f), elevatorTarget = new(33.86f, 1.92f, -131.41f);
            file.JumpPads.Add(new() { Pos = A(ElevatorIPad), Target = A(elevatorITarget), Carry = true });
            file.JumpPads.Add(new() { Pos = A(ElevatorPad), Target = A(elevatorTarget), Carry = true });
            // Capture's bases: TEAM 1 on the top floor's north end, TEAM 2 on the bottom floor (a carrier home from the
            // bottom must climb, and Launch Player is off in Capture: Elevator I, then Elevator)
            file.Modes = new()
            {
                new() { Kind = ModeKinds.Capture, Team = 0, Pos = new[] { 36.0f, 1.924f, -147.5f } },
                new() { Kind = ModeKinds.Capture, Team = 1, Pos = new[] { 37.0f, -20.602f, -166.5f } },
            };
            var files = (Dictionary<int, PickupPlacement.FileData>)PlacedPickups.Files;
            files.TryGetValue(file.RoomId, out PickupPlacement.FileData? shipped);
            string root = Path.Combine(outDir, "imp_placed");
            string dir = Path.Combine(outDir, "placer");
            try
            {
                files[file.RoomId] = file;
                // the in-app importer (the recipe's tuned pads, as the device imports), with the file as shipped
                string repo = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
                string disc = Arg(args, "disc") ?? Path.Combine(repo, "brawl_extract", "prime", "echoes_retail.rvz");
                var store = MphRecomp.Import.RecipeStore.FromDirectory(Path.Combine(repo, "recipes"));
                var recipe = store.All.First(r => r.Kind == EchoesArena.ImportKind && r.Name == "M08_MainGyroChamber");
                var rep = new MphRecomp.Import.ImportService(root, store).Import("mp2", disc, new Progress(), default, new List<string> { recipe.Id });
                Console.WriteLine($"  imported with the file as shipped: {string.Join(", ", rep.Items.Select(i => $"{i.Id} {i.Status} {i.Message}"))}");
                EchoesArena.ImportRoot = root;
                EchoesArena.RegisterImported(root);
                EchoesArena.Def def = EchoesArena.Find("M08_MainGyroChamber") ?? throw new InvalidOperationException("no Gyro");
                var idle = new CampaignInput { SelectWeapon = BeamType.None };
                CampaignHost Start(GameMode mode, int bots, bool solo)
                {
                    var settings = MatchSettings.Quick(mode, def.Room, Hunter.Samus, bots);
                    settings.TimeLimitSeconds = 36000;
                    settings.PointGoal = 999;
                    settings.Solo = solo;
                    var h = CampaignHost.StartMatch(settings);
                    for (int i = 0; i < 600 && (i < 3 || h.Player.Position == Vector3.Zero); i++) h.Step(idle);
                    for (int i = 0; i < 60; i++) h.Step(idle);
                    return h;
                }
                JumpPadEntity? PadAt(CampaignHost h, Vector3 p) =>
                    Pads(h).FirstOrDefault(e => (e.Position - p).Length < 1f);

                // ---- the editor: the solo placer run, with the file as the device's
                Console.WriteLine("  editor:");
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, PickupPlacement.FileName(file.Room)), JsonSerializer.Serialize(file, opts));
                using (CampaignHost host = Start(GameMode.Battle, 0, solo: true))
                {
                    // where the tuned pads stand (a tuning run may move one out of its cannon)
                    Console.WriteLine($"    pads in the room: {string.Join(" ", Pads(host).Select(e => $"({e.Position.X:0.0},{e.Position.Y:0.0},{e.Position.Z:0.0})"))}");
                    Vector3 Snap(Vector3 near) => Pads(host).OrderBy(e => (e.Position - near).Length).First(e => (e.Position - near).Length < 6).Position;
                    LaunchPad = Snap(LaunchPad);   // the placed ones stand where the file says
                    Console.WriteLine($"    pads: Launch Player {LaunchPad}, Elevator I {ElevatorIPad}, Elevator {ElevatorPad}");
                    var placer = new PickupPlacement(host.Scene, host.RoomId, dir);
                    Check(placer.LastError == null, "no error: " + placer.LastError);
                    Check(Pads(host).Count == file.JumpPads.Count + 1, $"the import's only pad is Launch Player ({Pads(host).Count} pads, {file.JumpPads.Count} placed)");
                    Check(placer.NearestOffable(ElevatorIPad)?.Label.StartsWith("your jump pad") == true, "the pad at Elevator I is a placed one: " + placer.NearestOffable(ElevatorIPad)?.Label);
                    PickupPlacement.Target? a = placer.NearestOffable(LaunchPad), b = placer.NearestOffable(placed1);
                    Check(a?.Entity is JumpPadEntity && a.Value.Label.StartsWith("arena's jump pad"), "nearest at Launch Player: " + a?.Label);
                    Check(b?.Entity is JumpPadEntity && b.Value.Label.StartsWith("your jump pad"), "nearest at the first placed pad: " + b?.Label);
                    if (a?.Entity is not JumpPadEntity || b?.Entity is not JumpPadEntity) throw new InvalidOperationException("no pads");
                    var padA = (JumpPadEntity)a.Value.Entity;
                    var padB = (JumpPadEntity)b.Value.Entity;
                    Check(placer.ToggleOff(padA, "Capture") && placer.ToggleOff(padB, "Capture"), "both switched off in Capture");
                    Check(placer.OffCount("Capture") == 2 && placer.OffCount("Battle") == 0, $"off counts: Capture {placer.OffCount("Capture")}, Battle {placer.OffCount("Battle")}");
                    placer.ShowOff("Capture");
                    Check(padA.Hidden && !padA.Active && padB.Hidden && !padB.Active, "shown as Capture: both hidden and not launching");
                    placer.ShowOff("Battle");
                    Check(!padA.Hidden && padA.Active && !padB.Hidden && padB.Active, "shown as Battle: both back");
                    // a third toggled on and off again leaves nothing behind
                    PickupPlacement.Target? c = placer.NearestOffable(ElevatorPad);
                    if (c != null) { placer.ToggleOff(c.Value.Entity, "Nodes"); placer.ToggleOff(c.Value.Entity, "Nodes"); }
                    Check(placer.OffCount("Nodes") == 0, "on and off again: nothing kept");
                    placer.ShowOff(null);

                    // the pad octolith rule: placed pads start too heavy, the arena's ride; each switched and back
                    JumpPadEntity? eI = PadAt(host, ElevatorIPad), p2 = PadAt(host, placed2);
                    if (eI == null || p2 == null) throw new InvalidOperationException("no Elevator I or second placed pad");
                    Check(placer.CarrierRides(eI) && !eI.HostHeavyCarry, "a placed pad read as carrier rides: rides");
                    Check(!placer.CarrierRides(p2) && p2.HostHeavyCarry, "a placed pad left out: too heavy");
                    Check(placer.CarrierRides(padA) && !padA.HostHeavyCarry, "the arena's Launch Player: rides");
                    Check(placer.NearestAnyPad(LaunchPad)?.Entity == padA && placer.NearestAnyPad(placed2)?.Entity == p2, "the nearest pad found at an arena pad and a placed one");
                    Check(placer.ToggleCarry(p2) && !p2.HostHeavyCarry && placer.CarrierRides(p2), "placed pad switched: rides");
                    Check(!placer.ToggleCarry(p2) && p2.HostHeavyCarry, "and back: too heavy");
                    Check(!placer.ToggleCarry(padA) && padA.HostHeavyCarry && !placer.CarrierRides(padA), "Launch Player switched: too heavy");
                    Check(placer.Save(), "saved: " + placer.LastError);
                }
                string saved = File.ReadAllText(Path.Combine(dir, PickupPlacement.FileName(file.Room)));
                Check(saved.Contains("\"ModeOff\"") && saved.Contains("\"Skip\""), "the file holds ModeOff and a pad's Skip");
                Check(saved.Contains("\"HeavyPads\"") && saved.Split("\"Carry\": true").Length == 3, "the file holds HeavyPads and the two pads' Carry");
                using (CampaignHost host = Start(GameMode.Battle, 0, solo: true))
                {
                    var placer = new PickupPlacement(host.Scene, host.RoomId, dir);
                    Check(placer.OffCount("Capture") == 2, $"read back in a new solo run ({placer.OffCount("Capture")} off in Capture)");
                    JumpPadEntity? pa = PadAt(host, LaunchPad), pb = PadAt(host, placed1), pe = PadAt(host, ElevatorPad), p2 = PadAt(host, placed2);
                    Check(pa != null && pb != null && placer.IsOff(pa, "Capture") && placer.IsOff(pb, "Capture") && !placer.IsOff(pa, "Battle"), "both still off in Capture only");
                    Check(pa != null && pe != null && p2 != null && !placer.CarrierRides(pa) && pa.HostHeavyCarry && placer.CarrierRides(pe) && !pe.HostHeavyCarry
                        && !placer.CarrierRides(p2), "octolith rules read back: Launch Player too heavy, Elevator rides, the second placed pad too heavy");
                    // Launch Player back to rides: the matches below test the file without HeavyPads (a variant tests it)
                    if (pa != null) Check(placer.ToggleCarry(pa) && placer.Save(), "Launch Player back to rides, saved");
                }
                saved = File.ReadAllText(Path.Combine(dir, PickupPlacement.FileName(file.Room)));
                Check(!saved.Contains("\"HeavyPads\""), "no HeavyPads left in the file");
                PickupPlacement.FileData edited = JsonSerializer.Deserialize<PickupPlacement.FileData>(saved)!;
                files[file.RoomId] = edited;

                // ---- matches: Battle keeps both pads, Capture drops both and cuts their routes
                Console.WriteLine("  matches:");
                int battlePads, battleNodes;
                using (CampaignHost host = Start(GameMode.Battle, 1, solo: false))
                {
                    battlePads = Pads(host).Count;
                    battleNodes = host.Scene.Room?.NodeData?.Data.Count ?? 0;
                    Check(PadAt(host, LaunchPad) != null && PadAt(host, placed1) != null, $"Battle: Launch Player and the placed pad there ({battlePads} pads, {battleNodes} node sets)");
                    Check(ModeNav.LastNote == "", "Battle: routes as imported");
                    if (Environment.GetEnvironmentVariable("MODEOFF_DUMP") == "1") Dump(host);
                    Check(ArenaHasCarrierSet(host), "the import gave Gyro a carrier's set (placed pads in the file)");
                    NodeData? bnd = host.Scene.Room?.NodeData;
                    if (bnd != null && bnd.Data.Count >= 2)
                    {
                        bool f0 = Flies(bnd, 0, ElevatorIPad, elevatorITarget), f1 = Flies(bnd, 1, ElevatorIPad, elevatorITarget);
                        bool g1 = Flies(bnd, 1, ElevatorPad, elevatorTarget), h0 = Flies(bnd, 0, placed2, placed2Target), h1 = Flies(bnd, 1, placed2, placed2Target);
                        Check(f0 && f1 && g1, $"the carrier's set keeps the two \"rides\" pads' flights (Elevator I {f0}/{f1}, Elevator {g1})");
                        Check(h0 && !h1, $"the carrier's set drops the too-heavy placed pad's flight (plain {h0}, carrier {h1})");
                    }
                }
                using (CampaignHost host = Start(GameMode.Capture, 1, solo: false))
                {
                    int pads = Pads(host).Count;
                    Check(pads == battlePads - 2 && PadAt(host, LaunchPad) == null && PadAt(host, placed1) == null, $"Capture: both gone ({pads} pads)");
                    Check(PadAt(host, placed2) != null && PadAt(host, ElevatorIPad) != null && PadAt(host, ElevatorPad) != null, "Capture: the rest still there");
                    Check(ModeNav.LastNote.StartsWith("2 of 2 pads cut"), "Capture routes: " + ModeNav.LastNote);
                    NodeData? nd = host.Scene.Room?.NodeData;
                    string why = "no node data";
                    Check(nd != null && NoRouteCrosses(nd, new[] { LaunchPad, placed1 }, out why), "no bot route takes a removed pad's flight: " + why);
                    if (Environment.GetEnvironmentVariable("MODEOFF_DUMP") == "1") Dump(host);
                    // the routes left with none: only to the south top platform, which only the removed placed pad reached
                    if (nd != null)
                    {
                        var stranded = Unreachable(nd);
                        Check(stranded.All(v => v.Z < -178 && v.Y > 1), $"none cut off but on the south top platform ({stranded.Count} nodes: {string.Join(" ", stranded.Select(v => $"({v.X:0},{v.Y:0},{v.Z:0})"))})");
                    }

                    // ---- carriers: the enemy's octolith picked up, then each pad stood on
                    Console.WriteLine("  carriers:");
                    PlayerEntity p = host.Player;
                    OctolithFlagEntity? flag = Flags(host).FirstOrDefault(f => f.Data.TeamId != p.TeamIndex);
                    Check(flag != null, $"an enemy octolith (player on team {p.TeamIndex})");
                    if (flag != null)
                    {
                        typeof(OctolithFlagEntity).GetMethod("OnTouched", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(flag, new object[] { p });
                    }
                    Check(p.OctolithFlag != null, "carrying it");
                    (float rise, float across) Ride(Vector3 pad)
                    {
                        host.PlacePlayer(pad.AddY(0.3f), Vector3.UnitZ);
                        float top = p.Position.Y, far = 0;
                        for (int i = 0; i < 240; i++)
                        {
                            host.Step(idle);
                            top = MathF.Max(top, p.Position.Y);
                            far = MathF.Max(far, (p.Position - pad).Xz.Length);
                        }
                        return (top - pad.Y, far);
                    }
                    (float r1, _) = Ride(ElevatorIPad);
                    Check(p.OctolithFlag != null && r1 > 12, $"placed pad at Elevator I, carrier rides: up {r1:0.0} (to the middle, 14 up)");
                    (float r2, _) = Ride(ElevatorPad);
                    Check(p.OctolithFlag != null && r2 > 7.5f, $"placed pad at Elevator, carrier rides: up {r2:0.0} (to the top, 8.6 up)");
                    (_, float a3) = Ride(placed2);
                    Check(p.OctolithFlag != null && a3 < 12, $"a placed pad: the carrier is bunted, {a3:0.0} across (its flight is {(placed2Target - placed2).Xz.Length:0.0})");
                    (float r4, float a4) = Ride(LaunchPad);
                    Check(r4 < 2 && a4 < 3, $"Launch Player, off in Capture: no launch ({r4:0.0} up, {a4:0.0} across)");
                }
                using (CampaignHost host = Start(GameMode.Battle, 1, solo: false))
                {
                    PlayerEntity p = host.Player;
                    host.PlacePlayer(placed2.AddY(0.3f), Vector3.UnitZ);
                    float far = 0;
                    for (int i = 0; i < 240; i++) { host.Step(idle); far = MathF.Max(far, (p.Position - placed2).Xz.Length); }
                    Check(far > 30, $"Battle, not carrying: the placed pad throws {far:0.0} across");
                    foreach ((Vector3 pad, string name) in new[] { (ElevatorIPad, "Elevator I"), (ElevatorPad, "Elevator") })
                    {
                        host.PlacePlayer(pad.AddY(0.3f), Vector3.UnitZ);
                        float top = p.Position.Y;
                        for (int i = 0; i < 240; i++) { host.Step(idle); top = MathF.Max(top, p.Position.Y); }
                        Console.WriteLine($"    Battle, not carrying: {name} rides up {top - pad.Y:0.0}");
                    }
                }

                // ---- an arena pad the file makes too heavy: Launch Player in a file with nothing off
                var heavyFile = JsonSerializer.Deserialize<PickupPlacement.FileData>(saved)!;
                heavyFile.ModeOff = null;
                foreach (var jp in heavyFile.JumpPads) jp.Skip = null;
                heavyFile.HeavyPads = new() { A(LaunchPad) };
                files[file.RoomId] = heavyFile;
                using (CampaignHost host = Start(GameMode.Capture, 1, solo: false))
                {
                    PlayerEntity p = host.Player;
                    JumpPadEntity? la = PadAt(host, LaunchPad);
                    Check(la != null && la.HostHeavyCarry, "HeavyPads: Launch Player marked too heavy in the match");
                    host.PlacePlayer(LaunchPad.AddY(0.3f), Vector3.UnitZ);
                    float top = p.Position.Y;
                    for (int i = 0; i < 240; i++) { host.Step(idle); top = MathF.Max(top, p.Position.Y); }
                    Check(top - LaunchPad.Y > 15, $"not carrying: Launch Player throws {top - LaunchPad.Y:0.0} up");
                    OctolithFlagEntity? flag = Flags(host).FirstOrDefault(f => f.Data.TeamId != p.TeamIndex);
                    if (flag != null) typeof(OctolithFlagEntity).GetMethod("OnTouched", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.Invoke(flag, new object[] { p });
                    host.PlacePlayer(LaunchPad.AddY(0.3f), Vector3.UnitZ);
                    top = p.Position.Y;
                    for (int i = 0; i < 240; i++) { host.Step(idle); top = MathF.Max(top, p.Position.Y); }
                    Check(p.OctolithFlag != null && top - LaunchPad.Y < 3, $"carrying: bunted off it, {top - LaunchPad.Y:0.0} up");
                }
                files[file.RoomId] = edited;

                // ---- bots play Capture with the edits
                Console.WriteLine($"  bots, Capture, {botSeconds} s:");
                using (CampaignHost host = Start(GameMode.Capture, 3, solo: false))
                {
                    var bots = PlayerEntity.Players.Where(x => x.IsBot && x.LoadFlags.TestFlag(LoadFlags.Active)).ToList();
                    var carryLow = new Dictionary<PlayerEntity, float>();
                    int climbs = 0, padStall = 0, maxStall = 0, heavySteps = 0;
                    var nearCut = new Dictionary<PlayerEntity, int>();
                    for (int f = 0; f < botSeconds * 60; f++)
                    {
                        host.Step(idle);
                        foreach (PlayerEntity bot in bots)
                        {
                            if (bot.OctolithFlag != null)
                            {
                                float low = carryLow.TryGetValue(bot, out float l) ? MathF.Min(l, bot.Position.Y) : bot.Position.Y;
                                carryLow[bot] = low;
                                if (low < -15 && bot.Position.Y > 0) { climbs++; carryLow[bot] = bot.Position.Y; }
                                if ((bot.Position - placed2).Length < 1.2f) heavySteps++;
                            }
                            else carryLow.Remove(bot);
                            bool near = (bot.Position - LaunchPad).Length < 1.5f || (bot.Position - placed1).Length < 1.5f;
                            nearCut[bot] = near ? (nearCut.TryGetValue(bot, out int n) ? n + 1 : 1) : 0;
                            if (nearCut[bot] == 300) padStall++;
                            maxStall = Math.Max(maxStall, nearCut[bot]);
                        }
                    }
                    string score = string.Join("-", Enumerable.Range(0, 2).Select(t => GameState.TeamPoints[t]));
                    Console.WriteLine($"    team points {score}; carrier climbs bottom -> top: {climbs}");
                    Check(heavySteps == 0, $"no bot carrier stepped on the placed pad it's too heavy for ({heavySteps / 60f:0.0} s)");
                    Check(padStall == 0, $"no bot stood 5 s on a removed pad's spot (longest {maxStall / 60f:0.0} s)");
                    Check(climbs > 0 || GameState.TeamPoints[0] + GameState.TeamPoints[1] > 0, "a bot carrier climbed from the bottom or a team scored");
                }
            }
            finally
            {
                if (shipped != null) files[file.RoomId] = shipped; else files.Remove(file.RoomId);
                try { Directory.Delete(dir, true); } catch (IOException) { }
            }
            Console.WriteLine(fails == 0 ? "  PASS" : $"  FAILED {fails}");
        }

        static Vector3 V(float[] v) => new(v[0], v[1], v[2]);
        static float[] A(Vector3 v) => new[] { MathF.Round(v.X, 3), MathF.Round(v.Y, 3), MathF.Round(v.Z, 3) };

        // set s: the pad's node has a hop to a node by its landing (its flight is a way in that set)
        static bool Flies(NodeData nd, int s, Vector3 pad, Vector3 target)
        {
            IReadOnlyList<NodeData3> list = nd.Data[s][0];
            int n = list.Count, at = -1;
            for (int i = 0; i < n; i++) if ((list[i].Position - pad).Length < 1f) { at = i; break; }
            if (at < 0) return false;
            NodeData3 node = list[at];
            int k = node.Index1, d = 0;
            while (d < n)
            {
                int run = node.Values[k], hop = node.Values[k + 1];
                if (run <= 0) return false;
                if (hop != at && (list[hop].Position - target).Length < 3f) return true;
                d += run; k += 2;
            }
            return false;
        }

        // set 0's nodes some other node has no route to
        static List<Vector3> Unreachable(NodeData nd)
        {
            IReadOnlyList<NodeData3> list = nd.Data[0][0];
            int n = list.Count;
            var res = new List<Vector3>();
            for (int dst = 0; dst < n; dst++)
            {
                bool lost = false;
                for (int src = 0; src < n && !lost; src++)
                {
                    if (src == dst) continue;
                    NodeData3 node = list[src]; int at = node.Index1, d = 0, hop = src;
                    while (true) { int run = node.Values[at]; if (run <= 0) break; if (dst < d + run) { hop = node.Values[at + 1]; break; } d += run; at += 2; }
                    lost = hop == src;
                }
                if (lost) res.Add(list[dst].Position);
            }
            return res;
        }

        sealed class Progress : IProgress<(string item, float fraction, string message)>
        {
            public void Report((string item, float fraction, string message) v) { }
        }

        static void Dump(CampaignHost h)
        {
            foreach (JumpPadEntity e in Pads(h)) Console.WriteLine($"    pad {e.Id} at {e.Position} active {e.Active} heavy {e.HostHeavyCarry}");
            NodeData nd = h.Scene.Room!.NodeData!;
            IReadOnlyList<NodeData3> list = nd.Data[0][0];
            int n = list.Count;
            int Hop(int src, int dst)
            {
                NodeData3 node = list[src]; int at = node.Index1, d = 0;
                while (true) { int run = node.Values[at], hop = node.Values[at + 1]; if (run <= 0) return src; if (dst < d + run) return hop; d += run; at += 2; }
            }
            for (int i = 0; i < n; i++)
            {
                var hops = new SortedSet<int>(); int none = 0;
                for (int d = 0; d < n; d++) { int x = Hop(i, d); if (x == i && d != i) none++; else if (x != i) hops.Add(x); }
                Console.WriteLine($"    node {i} {list[i].Position}: hops [{string.Join(",", hops)}] unreachable {none}");
            }
        }

        static List<JumpPadEntity> Pads(CampaignHost h) { var l = new List<JumpPadEntity>(); foreach (JumpPadEntity e in h.Scene.GetJumpPadEntities()) l.Add(e); return l; }
        static List<OctolithFlagEntity> Flags(CampaignHost h) { var l = new List<OctolithFlagEntity>(); foreach (OctolithFlagEntity e in h.Scene.GetOctolithFlagEntities()) l.Add(e); return l; }

        // ArenaNav.BuildSets writes 2 sets per room state (the plain one and the carrier's)
        static bool ArenaHasCarrierSet(CampaignHost h) => (h.Scene.Room?.NodeData?.Data.Count ?? 0) >= 2;

        // every set's table: no route from a node off the pads reaches a removed pad's node on its way
        static bool NoRouteCrosses(NodeData nd, IReadOnlyList<Vector3> pads, out string why)
        {
            for (int s = 0; s < nd.Data.Count; s++)
            {
                IReadOnlyList<NodeData3> list = nd.Data[s][0];
                int n = list.Count;
                var cut = new HashSet<int>();
                foreach (Vector3 pad in pads)
                {
                    int best = -1; float bd = 1;
                    for (int i = 0; i < n; i++) { float d = (list[i].Position - pad).LengthSquared; if (d <= bd) { bd = d; best = i; } }
                    if (best >= 0) cut.Add(best);
                }
                if (cut.Count == 0) { why = $"set {s}: no pad node found"; return false; }
                int Hop(int src, int dst)
                {
                    NodeData3 node = list[src];
                    int at = node.Index1, d = 0;
                    while (true)
                    {
                        int run = node.Values[at], hop = node.Values[at + 1];
                        if (run <= 0) return src;
                        if (dst < d + run) return hop;
                        d += run; at += 2;
                    }
                }
                for (int src = 0; src < n; src++)
                {
                    if (cut.Contains(src)) continue;
                    for (int dst = 0; dst < n; dst++)
                    {
                        if (cut.Contains(dst)) continue;
                        int u = src;
                        for (int k = 0; k <= n && u != dst; k++)
                        {
                            int h = Hop(u, dst);
                            if (h == u) break;
                            // the removed pad's spot is floor now: walking across it is fine, flying off it isn't
                            if (cut.Contains(u) && MathF.Abs(list[h].Position.Y - list[u].Position.Y) > 1)
                            { why = $"set {s}: {src} -> {dst} flies off pad node {u} to {h}"; return false; }
                            u = h;
                        }
                    }
                }
            }
            why = $"{nd.Data.Count} set(s) walked";
            return true;
        }
    }
}
