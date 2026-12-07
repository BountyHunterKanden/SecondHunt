using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using MphRead.Formats;
using MphRecomp.Arenas;
using MphRecomp.Campaign;
using MphRecomp.Import;
using MphRecomp.Multiplayer;
using OpenTK.Mathematics;

namespace MphRead
{
    // -botmarkstest out=<scratch dir> [disc=<echoes disc>]: the placer's "Bot paths" marks (owner 2026-12-03: "a
    // visualization of where bots think they can go and a way to edit that"), headless, on Main Gyro Chamber (thread 5f02d3).
    // The marks here are test fixtures in scratch files only, never shipped (owner 11-21: "i didnt want you deciding where
    // pads were"); they go on a copy of the shipped file with the owner's own marks taken off. The owner's shipped marks
    // (Monitor Station, baked 12-04) are checked as they are, in a match of their own. Checks: the editor adds, grows, deletes and saves marks (a file whose marks are all gone has no mark keys);
    // a match whose shipped file has a no-bot mark cuts the nodes inside as the room loads (ModeNav): no route from a node
    // left passes through one, and a route to one goes to the nearest node left; a stand mark folds into the arena recipe's
    // SHA-1 (the import shows stale) and the re-import makes a node there.
    internal static class BotMarksTest
    {
        static string? Arg(string[] args, string key)
        {
            foreach (string a in args) if (a.StartsWith(key + "=", StringComparison.Ordinal)) return a[(key.Length + 1)..];
            return null;
        }

        static string Recipe = "M08_MainGyroChamber";   // recipe=P1_MonitorStation: a Prime room (ArenaNav's human scan)

        public static void Run(string[] args)
        {
            System.Diagnostics.Trace.Listeners.Clear();
            if (!ToolPaths.UseDesktopExtraction()) return;
            string outDir = Arg(args, "out") ?? throw new ArgumentException("out=<scratch dir> needed");
            Recipe = Arg(args, "recipe") ?? Recipe;
            int fails = 0;
            void Check(bool ok, string what) { if (!ok) fails++; Console.WriteLine($"    {(ok ? "ok  " : "FAIL")} {what}"); }

            var files = (Dictionary<int, PickupPlacement.FileData>)PlacedPickups.Files;
            EchoesArena.Def def0 = EchoesArena.All.First(d => d.Key == Recipe);
            int roomId = def0.Id;
            files.TryGetValue(roomId, out PickupPlacement.FileData? shipped);
            if (shipped == null) throw new InvalidOperationException("no shipped placement file for " + Recipe);
            var opts = new JsonSerializerOptions { WriteIndented = true };
            string shippedText = JsonSerializer.Serialize(shipped, opts);
            PickupPlacement.FileData Copy() => JsonSerializer.Deserialize<PickupPlacement.FileData>(shippedText)!;
            // the shipped file without the owner's marks: the fixtures below start from it
            PickupPlacement.FileData Bare() { PickupPlacement.FileData f = Copy(); f.NoBots = null; f.BotStands = null; f.BotCeiling = null; return f; }
            string bareText = JsonSerializer.Serialize(Bare(), opts);
            string repo = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
            if (!Directory.Exists(Path.Combine(repo, "recipes"))) repo = Arg(args, "repo") ?? throw new ArgumentException("repo=<checkout> needed (built elsewhere)");
            string game = RecipeStore.FromDirectory(Path.Combine(repo, "recipes")).All.First(r => r.Kind == EchoesArena.ImportKind && r.Name == Recipe).Game;
            string disc = Arg(args, "disc") ?? Path.Combine(repo, "brawl_extract", "prime", game == "mp1" ? "mp1.iso" : "echoes_retail.rvz");
            string rootA = Path.Combine(outDir, "imp_plain"), rootB = Path.Combine(outDir, "imp_stand"), dir = Path.Combine(outDir, "placer");
            ImportRecipe RecipeNow() => RecipeStore.FromDirectory(Path.Combine(repo, "recipes")).All.First(r => r.Kind == EchoesArena.ImportKind && r.Name == Recipe);
            void Import(string root)
            {
                var store = RecipeStore.FromDirectory(Path.Combine(repo, "recipes"));
                var rep = new ImportService(root, store).Import(game, disc, new Progress(), default, new List<string> { EchoesArena.ImportKind + "/" + Recipe });
                Console.WriteLine($"  imported into {Path.GetFileName(root)}: {string.Join(", ", rep.Items.Select(i => $"{i.Id} {i.Status} {i.Message}"))}");
                EchoesArena.ImportRoot = root;
                EchoesArena.RegisterImported(root);
            }
            var idle = new CampaignInput { SelectWeapon = BeamType.None };
            CampaignHost Start(int bots, bool solo)
            {
                EchoesArena.Def def = EchoesArena.Find(Recipe) ?? throw new InvalidOperationException("no " + Recipe);
                var settings = MatchSettings.Quick(GameMode.Battle, def.Room, Hunter.Samus, bots);
                settings.TimeLimitSeconds = 36000;
                settings.Solo = solo;
                var h = CampaignHost.StartMatch(settings);
                for (int i = 0; i < 600 && (i < 3 || h.Player.Position == Vector3.Zero); i++) h.Step(idle);
                for (int i = 0; i < 30; i++) h.Step(idle);
                return h;
            }
            try
            {
                // ---- the shipped file: the owner's marks (12-04: shipped files may hold them), then the fixtures' mark-free copy
                List<(Vector3, float)> ownerNoBots = BotMarks.NoBots(shipped);
                float? ownerCeiling = BotMarks.Ceiling(shipped);
                Console.WriteLine($"  the shipped {Recipe} file: {ownerNoBots.Count} no-bot marks, {BotMarks.Stands(shipped).Count} stand marks, height limit {(ownerCeiling is float c ? c.ToString("0.00") : "none")}");
                files[roomId] = Bare();
                Check(BotMarks.Stands(files[roomId]).Count == 0 && BotMarks.NoBots(files[roomId]).Count == 0 && BotMarks.Ceiling(files[roomId]) == null, "the fixtures' copy has no marks");
                ImportRecipe plain = RecipeNow();
                Check(BotMarks.StampRecipe(Recipe, plain.Sha1) == plain.Sha1, "no stand marks: the recipe's SHA-1 unchanged");
                Import(rootA);

                // ---- the editor
                Console.WriteLine("  editor:");
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, PickupPlacement.FileName(shipped.Room)), bareText);
                List<Vector3> nodes;
                using (CampaignHost host = Start(0, solo: true))
                {
                    var placer = new PickupPlacement(host.Scene, host.RoomId, dir);
                    Check(placer.LastError == null, "no error: " + placer.LastError);
                    nodes = host.Scene.Room!.NodeData!.Data[0][0].Select(n => n.Position).ToList();
                    Vector3 at = nodes[nodes.Count / 2];
                    Check(placer.AddNoBot(at) == BotMarks.NoBotRadius && placer.NoBotCount == 1, "a no-bot mark added");
                    Check(placer.AddNoBot(at + new Vector3(1, 0, 0)) == BotMarks.NoBotRadius + BotMarks.NoBotGrow && placer.NoBotCount == 1, "inside it: it grows");
                    placer.AddBotStand(at + new Vector3(0, 0, 9));
                    Check(placer.BotStandCount == 1, "a stand mark added");
                    Check(placer.Save(), "saved: " + placer.LastError);
                    string text = File.ReadAllText(placer.Path!);
                    Check(text.Contains("\"NoBots\"") && text.Contains("\"BotStands\""), "the file holds NoBots and BotStands");
                    Check(placer.NearestBotMark(at + new Vector3(0, 0, 9)) is (true, 0, _), "the nearest mark by the stand is the stand");
                    Check(placer.NearestBotMark(at + new Vector3(3, 0, 0)) is (false, 0, _), "inside the grown ring: the no-bot mark");
                    // the height limit (owner 12-04): one per room, set on a floor + CeilingRise, cleared
                    float lim = placer.SetBotCeiling(at.Y);
                    Check(MathF.Abs(lim - (at.Y + BotMarks.CeilingRise)) < 0.01f && placer.BotCeiling == lim, $"height limit set: {lim:0.00}");
                    Check(placer.SetBotCeiling(at.Y + 2) > lim, "set again: it replaces the last");
                    Check(placer.Save() && File.ReadAllText(placer.Path!).Contains("\"BotCeiling\""), "the file holds BotCeiling");
                    placer.ClearBotCeiling();
                    Check(placer.BotCeiling == null, "height limit cleared");
                    placer.DeleteBotMark(true, 0);
                    placer.DeleteBotMark(false, 0);
                    Check(placer.Save() && placer.NoBotCount == 0 && placer.BotStandCount == 0, "both deleted, saved");
                    text = File.ReadAllText(placer.Path!);
                    Check(!text.Contains("NoBots") && !text.Contains("BotStands") && !text.Contains("BotCeiling"), "no mark keys left in the file");
                }

                // ---- the owner's own marks, as shipped: the match cuts them at load
                if (ownerNoBots.Count > 0 || ownerCeiling != null)
                {
                    Console.WriteLine("  the owner's shipped marks in a match:");
                    files[roomId] = Copy();
                    MatchRoutes($"in {ownerNoBots.Count} no-bot marks", p => BotMarks.Inside(ownerNoBots, p) || BotMarks.Above(ownerCeiling, p), "in the owner's marks or above the limit");
                }

                // ---- a no-bot mark in the shipped file: the match cuts it at load
                Console.WriteLine("  no-bot mark in a match:");
                // a node with neighbours on its level (a walkway, not a ledge end): the middle node of the list
                Vector3 mark = nodes[nodes.Count / 2];
                PickupPlacement.FileData withNoBot = Bare();
                withNoBot.NoBots = new() { new PickupPlacement.NoBotData { Pos = new[] { mark.X, mark.Y, mark.Z }, Radius = 3f } };
                files[roomId] = withNoBot;
                var marks = BotMarks.NoBots(withNoBot);
                MatchRoutes("1 no-bot marks", p => BotMarks.Inside(marks, p), "inside the mark");

                // ---- a height limit in the shipped file (owner 12-04 "no one goes higher than here"): the match cuts every
                // node above it at load, the same way
                Console.WriteLine("  height limit in a match:");
                List<float> ys = nodes.Select(q => q.Y).OrderBy(y => y).ToList();
                float limit = ys[ys.Count * 3 / 4] + 0.01f;   // the top quarter above it
                PickupPlacement.FileData withCeiling = Bare();
                withCeiling.BotCeiling = limit;
                files[roomId] = withCeiling;
                MatchRoutes("above the height limit", p => BotMarks.Above(limit, p), $"above the limit {limit:0.00}");

                void MatchRoutes(string noteHas, Func<Vector3, bool> isDropped, string what)
                {
                using (CampaignHost host = Start(1, solo: false))
                {
                    Check(ModeNav.LastNote.Contains(noteHas), "load note: " + ModeNav.LastNote);
                    NodeData nd = host.Scene.Room!.NodeData!;
                    for (int s = 0; s < nd.Data.Count; s++)
                    {
                        IReadOnlyList<NodeData3> list = nd.Data[s][0];
                        int n = list.Count;
                        var drop = Enumerable.Range(0, n).Where(i => isDropped(list[i].Position)).ToHashSet();
                        Check(drop.Count > 0, $"set {s}: {drop.Count} of {n} nodes {what}");
                        int Hop(int src, int dst)
                        {
                            NodeData3 node = list[src]; int at = node.Index1, d = 0;
                            while (true) { int run = node.Values[at], hop = node.Values[at + 1]; if (run <= 0) return src; if (dst < d + run) return hop; d += run; at += 2; }
                        }
                        string bad = "";
                        int walked = 0;
                        for (int src = 0; src < n && bad == ""; src++)
                        {
                            if (drop.Contains(src)) continue;
                            for (int dst = 0; dst < n && bad == ""; dst++)
                            {
                                if (dst == src) continue;
                                int u = src;
                                for (int k = 0; k <= n; k++)
                                {
                                    int h = Hop(u, dst);
                                    if (h == u) break;
                                    if (drop.Contains(h) && !drop.Contains(dst)) { bad = $"{src} -> {dst} passes dropped node {h}"; break; }
                                    if (drop.Contains(h)) { bad = $"{src} -> dropped {dst} steps onto it (or another dropped node {h})"; break; }
                                    u = h;
                                    walked++;
                                }
                            }
                        }
                        Check(bad == "", $"set {s}: no route from a node left steps onto a dropped one ({walked} hops walked) {bad}");
                    }
                }
                }

                // ---- a stand mark in the shipped file: the recipe goes stale, the re-import makes a node there
                Console.WriteLine("  stand mark:");
                // a spot on a walkway between two nodes, away from every node: the midpoint of a level link 3-8 long
                Vector3? stand = null;
                for (int i = 0; i < nodes.Count && stand == null; i++)
                {
                    for (int j = 0; j < nodes.Count && stand == null; j++)
                    {
                        Vector3 a = nodes[i], b = nodes[j];
                        float len = (a - b).Length;
                        if (i == j || MathF.Abs(a.Y - b.Y) > 0.05f || len < 3 || len > 8) continue;
                        Vector3 mid = (a + b) / 2;
                        if (nodes.All(q => (q - mid).Length > 1f)) stand = mid;
                    }
                }
                Check(stand != null, $"a test spot between two level nodes: {stand}");
                if (stand is Vector3 sp)
                {
                    PickupPlacement.FileData withStand = Bare();
                    withStand.BotStands = new() { new[] { sp.X, sp.Y, sp.Z } };
                    files[roomId] = withStand;
                    ImportRecipe stamped = RecipeNow();
                    Check(stamped.Sha1 != plain.Sha1, "with a stand mark the arena recipe's SHA-1 changes");
                    var item = new ImportService(rootA, RecipeStore.FromDirectory(Path.Combine(repo, "recipes"))).Games
                        .First(g => g.Id == game).Items.First(i => i.Name == Recipe);
                    Check(item.Status == ItemImportStatus.Stale, $"the earlier import shows {item.Status} (Stale wanted)");
                    Import(rootB);
                    // (read from each import's own node file: a match here may load another copy of the room)
                    List<Vector3> NodeFile(string root) => ReadNodeData.ReadData(Directory.GetFiles(Path.Combine(root, EchoesArena.ImportKind, Recipe), "*_Node.bin")[0])
                        .Data[0][0].Select(q => q.Position).ToList();
                    List<Vector3> before = NodeFile(rootA), after = NodeFile(rootB);
                    float nearBefore = before.Min(q => (q - sp).Length), near = after.Min(q => (q - sp).Length);
                    Check(nearBefore > 0.5f && near < 0.3f, $"the re-import has a node at the stand ({near:0.00} away; {nearBefore:0.00} in the plain import; {after.Count} nodes, {before.Count} before)");
                }
            }
            finally
            {
                files[roomId] = shipped;
                EchoesArena.ImportRoot = rootA;
                try { Directory.Delete(dir, true); } catch (IOException) { }
            }
            Console.WriteLine(fails == 0 ? "  PASS" : $"  FAILED {fails}");
        }

        sealed class Progress : IProgress<(string item, float fraction, string message)>
        {
            public void Report((string item, float fraction, string message) v) { }
        }
    }
}
