using System;
using System.Collections.Generic;
using System.Linq;
using MphRead;
using MphRead.Entities;

namespace MphRead
{
    // -hudviewtest: the main-menu HUD editor's view with no map (CampaignHost.StartHudView, owner 2026-11-29): each hunter
    // in a scene with no room, stepped as the app steps it. PASS: every hunter's HUD records its parts (energy, weapon,
    // reticle, points), the match never ends (no clock: 20 s of steps), and it loads and goes again for every hunter in a
    // row (the editor's hunter switch). Then each mode of the editor's MODE pick (owner 2026-11-29: "needs to be able to
    // edit elements specific to other game modes"): that mode's own parts draw (stand-ins with no room: control points,
    // the octolith, the prime hunter's crown, double damage, cloak, the clock), the match never ends, and POINTS draws even
    // with TRY CONTROLS' points-off left on. Last, edits saved under the old MATCH INFO ("match") carry onto its parts.
    // -hudviewtest map: the old map view, two hunters
    internal static class HudViewTest
    {
        static bool Step(MphRecomp.Campaign.CampaignHost host, int steps, HashSet<string> ids, out int items)
        {
            items = 0;
            PlayerEntity.HostSpawnAtOnce = true;
            for (int i = 0; i < steps; i++)
            {
                host.Step(default);
                if (i == 5 || i == steps - 1)
                {
                    Scene scene = host.Scene;
                    for (int r = 0; r < scene.HudElementRangeCount; r++) ids.Add(scene.GetHudElementRange(r).Id);
                    items = scene.HudItemCount;
                }
            }
            PlayerEntity.HostSpawnAtOnce = false;
            return GameState.MatchState == MatchState.InProgress;
        }

        public static void Run(string[] args)
        {
            if (!ToolPaths.UseDesktopExtraction())
            {
                return;
            }
            if (args.Length > 1 && args[1] == "reticles")
            {
                Reticles();
                return;
            }
            if (args.Length > 2 && args[1] == "weaponicons")
            {
                WeaponIcons(args[2]);
                return;
            }
            if (args.Length > 1 && args[1] == "icons")
            {
                Icons();
                return;
            }
            bool pass = true;
            Scene.HostHudElementsOn = true;
            bool map = args.Length > 1 && args[1] == "map";
            var hunters = new[] { Hunter.Samus, Hunter.Kanden, Hunter.Trace, Hunter.Sylux, Hunter.Noxus, Hunter.Spire, Hunter.Weavel, Hunter.Guardian };
            foreach (Hunter hunter in map ? hunters.Take(2) : hunters.Concat(hunters))
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var host = map ? MphRecomp.Campaign.CampaignHost.StartMenuBackdrop("MP8 FIRE CONTROL", 1920, 1080, hunter)
                    : MphRecomp.Campaign.CampaignHost.StartHudView(hunter, 1920, 1080);
                long load = sw.ElapsedMilliseconds;
                var ids = new HashSet<string>();
                bool inProgress = Step(host, 1200, ids, out int items);
                // (the map view: no ammo bar with the Power Beam at a spawn; the menu view: AMMO's and OPPONENT's stand-ins, 11-29)
            string[] want = map ? new[] { "energy", "weapon", "reticle", "points" } : new[] { "energy", "weapon", "reticle", "points", "ammo", "opponent" };
                string[] missing = want.Where(w => !ids.Contains(w)).ToArray();
                Console.WriteLine($"{hunter}: load {load} ms ({MphRecomp.Campaign.CampaignHost.LoadTimes}), {items} HUD items, parts "
                    + string.Join(",", ids.OrderBy(x => x)) + $", match {GameState.MatchState}, energy {host.Player.Health}"
                    + (missing.Length > 0 ? " MISSING " + string.Join(",", missing) : ""));
                if (missing.Length > 0 || !inProgress || items == 0) pass = false;
                host.Dispose();
            }
            if (!map)
            {
                // every mode of the editor's MODE pick, on two hunters (their HUD layouts differ)
                var modes = new (GameMode Mode, string[] Want)[]
                {
                    (GameMode.Battle, new[] { "points", "timer", "doubledamage", "cloak" }),
                    (GameMode.Survival, new[] { "points", "timer" }),
                    (GameMode.Bounty, new[] { "points", "octolith", "timer" }),
                    (GameMode.Capture, new[] { "points", "octolith", "timer" }),
                    (GameMode.Defender, new[] { "points", "timer" }),
                    (GameMode.Nodes, new[] { "points", "nodes", "capture", "timer" }),
                    (GameMode.PrimeHunter, new[] { "points", "primehunter", "timer" }),
                };
                foreach (Hunter hunter in new[] { Hunter.Samus, Hunter.Sylux })
                {
                    foreach ((GameMode mode, string[] want) in modes)
                    {
                        PlayerEntity.HostHideScore = true; // (TRY CONTROLS left it on: the view turns it off)
                        var host = MphRecomp.Campaign.CampaignHost.StartHudView(hunter, 1920, 1080, mode);
                        var ids = new HashSet<string>();
                        bool inProgress = Step(host, 600, ids, out int items);
                        var state = new PlayerEntity.HostHudState();
                        host.Player.HostHudRead(ref state);
                        string[] missing = want.Where(w => !ids.Contains(w)).ToArray();
                        Console.WriteLine($"{hunter} {mode}: parts {string.Join(",", ids.OrderBy(x => x))}, score '{state.ScoreLabel} {state.ScoreText}',"
                            + $" time {state.MatchTime}, nodes {state.Nodes} (ours {state.NodesHeld}), capture {state.Capture:0.00},"
                            + $" octolith {state.Octolith}, prime {state.PrimeHunter}, teams {GameState.Teams}, match {GameState.MatchState}"
                            + (missing.Length > 0 ? " MISSING " + string.Join(",", missing) : ""));
                        if (missing.Length > 0 || !inProgress || items == 0 || ids.Contains("match")) pass = false;
                        host.Dispose();
                    }
                }
                // IMPERIALIST RETICLE (owner 2026-11-29): holding the Imperialist, the reticle is its own part, "sniper"
                foreach (Hunter hunter in new[] { Hunter.Trace, Hunter.Samus })
                {
                    var host = MphRecomp.Campaign.CampaignHost.StartHudView(hunter, 1920, 1080);
                    Step(host, 30, new HashSet<string>(), out _);
                    host.Player.HostGiveAllWeapons();
                    bool equipped = host.Player.HostEquipWeapon(BeamType.Imperialist);
                    var ids = new HashSet<string>();
                    Step(host, 120, ids, out _);
                    bool ok = equipped && host.Player.HostSniperReticle && ids.Contains("sniper") && !ids.Contains("reticle");
                    Console.WriteLine($"{hunter} holding the Imperialist: equipped {equipped}, sniper reticle {host.Player.HostSniperReticle},"
                        + $" parts {string.Join(",", ids.OrderBy(x => x))}{(ok ? "" : " WRONG")}");
                    if (!ok) pass = false;
                    host.Dispose();
                }
                // the pause editor's boxes for the parts not drawn yet (PlayerEntity.HostHudSpots), in a mode with them all
                {
                    var host = MphRecomp.Campaign.CampaignHost.StartHudView(Hunter.Samus, 1920, 1080, GameMode.Nodes);
                    var spots = new List<(string Id, float X, float Y, int Align, float W, float H)>();
                    host.Player.HostHudSpots(spots);
                    Console.WriteLine("spots (Nodes): " + string.Join(" ", spots.Select(s => $"{s.Id}@{s.X:0},{s.Y:0}")));
                    if (!spots.Any(s => s.Id == "timer") || !spots.Any(s => s.Id == "nodes") || !spots.Any(s => s.Id == "ammo")) pass = false;
                    host.Dispose();
                }
                pass &= MatchSplitCheck();
            }
            Scene.HostHudElementsOn = false;
            Console.WriteLine(pass ? "PASS" : "FAIL");
        }

        // -hudviewtest reticles (owner 2026-11-29, layered reticles look off centre): each hunter's reticle art (the game's
        // target circle, also the custom reticle's hunter layer) from the ROM: its box, the box of its drawn pixels and that
        // box's centre against the art's centre (the spot the game and the custom layers centre on), frame 0 and the last
        static void Reticles()
        {
            for (int hunter = 0; hunter < MphRead.Hud.HudElements.HunterObjects.Count; hunter++)
            {
                foreach (bool sniper in new[] { false, true })
                {
                    var o = MphRead.Hud.HudElements.HunterObjects[hunter];
                    MphRead.Hud.HudObject art = MphRead.Hud.HudInfo.GetHudObject(sniper ? o.SniperReticle : o.Reticle);
                    int w = art.Width, h = art.Height, frames = Math.Max(1, art.CharacterData.Count / Math.Max(1, w * h));
                    foreach (int frame in frames > 1 ? new[] { 0, frames - 1 } : new[] { 0 })
                    {
                        int x0 = w, y0 = h, x1 = -1, y1 = -1;
                        int tilesX = w / 8;
                        for (int y = 0; y < h; y++)
                        {
                            for (int x = 0; x < w; x++)
                            {
                                int src = frame * w * h + (y / 8) * tilesX * 64 + (x / 8) * 64 + (y % 8) * 8 + x % 8;
                                if (src >= art.CharacterData.Count || art.CharacterData[src] == 0) continue;
                                x0 = Math.Min(x0, x); y0 = Math.Min(y0, y); x1 = Math.Max(x1, x); y1 = Math.Max(y1, y);
                            }
                        }
                        // centres in pixel-edge units (the art's centre = w/2, h/2); off = drawn centre - art centre
                        float cx = (x0 + x1 + 1) / 2f, cy = (y0 + y1 + 1) / 2f;
                        // the mirror line that maps most drawn pixels onto drawn pixels, each axis (half-pixel steps)
                        bool On(int x, int y) => x >= 0 && y >= 0 && x < w && y < h
                            && frame * w * h + (y / 8) * tilesX * 64 + (x / 8) * 64 + (y % 8) * 8 + x % 8 is int i
                            && i < art.CharacterData.Count && art.CharacterData[i] != 0;
                        (float, float) Mirror(bool vertical)
                        {
                            float best = 0, bestScore = -1, total = 0;
                            for (int y = 0; y < h; y++) for (int x = 0; x < w; x++) if (On(x, y)) total++;
                            for (int c2 = (vertical ? h : w) - 8; c2 <= (vertical ? h : w) + 8; c2++) // c2 = 2 * line
                            {
                                int hit = 0;
                                for (int y = 0; y < h; y++)
                                {
                                    for (int x = 0; x < w; x++)
                                    {
                                        if (!On(x, y)) continue;
                                        if (vertical ? On(x, c2 - 1 - y) : On(c2 - 1 - x, y)) hit++;
                                    }
                                }
                                if (hit > bestScore) { bestScore = hit; best = c2 / 2f; }
                            }
                            return (best, total > 0 ? bestScore / total : 0);
                        }
                        (float mx, float sx) = Mirror(false);
                        (float my, float sy) = Mirror(true);
                        Console.WriteLine($"{(Hunter)hunter,-8} {(sniper ? "sniper" : "reticle")} frame {frame}/{frames}: art {w}x{h}, drawn x {x0}-{x1} y {y0}-{y1}"
                            + $" box off {cx - w / 2f:+0.0;-0.0;0},{cy - h / 2f:+0.0;-0.0;0}; mirror off {mx - w / 2f:+0.0;-0.0;0} ({sx:P0}),{my - h / 2f:+0.0;-0.0;0} ({sy:P0})");
                    }
                }
            }
        }

        // -hudviewtest icons (owner 2026-11-29, "the cloak and double damage seem to be a bit off screen"): each hunter's
        // DOUBLE DAMAGE / CLOAK art (box and drawn rows) where the game puts it (pos - 16), against the 192-line screen
        // each hunter's weapon icon (hud_weaponicon) for each beam: the ROM frame as drawn, and the palette indices it uses,
        // to a PNG (rows: hunters; columns: beams) at 4x on grey
        static void WeaponIcons(string png)
        {
            int n = MphRead.Hud.HudElements.HunterObjects.Count;
            const int s = 4, beams = 9;
            using var img = new SixLabors.ImageSharp.Image<SixLabors.ImageSharp.PixelFormats.Rgba32>(beams * 40 * s, n * 40 * s,
                new SixLabors.ImageSharp.PixelFormats.Rgba32(60, 60, 60));
            for (int hunter = 0; hunter < n; hunter++)
            {
                var o = MphRead.Hud.HudElements.HunterObjects[hunter];
                MphRead.Hud.HudObject art = MphRead.Hud.HudInfo.GetHudObject(o.WeaponIcon);
                int w = art.Width, h = art.Height;
                for (int beam = 0; beam < beams; beam++)
                {
                    int image = beam < art.AnimParams.Count ? art.AnimParams[beam].ImageIndex : 0;
                    byte[] idx = MphRecomp.Frontend.HudPortraits.Linear(art.CharacterData.Skip(image * w * h).Take(w * h).ToArray(), w, h);
                    var counts = new SortedDictionary<int, int>();
                    for (int y = 0; y < h; y++)
                    {
                        for (int x = 0; x < w; x++)
                        {
                            byte i = idx[y * w + x];
                            if (i == 0 || i >= art.PaletteData.Count) continue;
                            counts[i] = counts.GetValueOrDefault(i) + 1;
                            MphRead.ColorRgba c = art.PaletteData[i];
                            for (int dy = 0; dy < s; dy++)
                                for (int dx = 0; dx < s; dx++)
                                    img[beam * 40 * s + x * s + dx, hunter * 40 * s + y * s + dy] = new SixLabors.ImageSharp.PixelFormats.Rgba32(c.Red, c.Green, c.Blue);
                        }
                    }
                    if (beam == 0)
                    {
                        Console.WriteLine($"{(Hunter)hunter,-8} {o.WeaponIcon} {w}x{h} power beam image {image}: "
                            + string.Join(" ", counts.Select(kv => { var c = art.PaletteData[kv.Key]; return $"{kv.Key}:{c.Red:X2}{c.Green:X2}{c.Blue:X2}x{kv.Value}"; })));
                        Console.WriteLine("  palette " + string.Join(" ", art.PaletteData.Take(16).Select(c => $"{c.Red:X2}{c.Green:X2}{c.Blue:X2}")));
                    }
                }
            }
            SixLabors.ImageSharp.ImageExtensions.SaveAsPng(img, png);
        }

        static void Icons()
        {
            for (int hunter = 0; hunter < MphRead.Hud.HudElements.HunterObjects.Count; hunter++)
            {
                var o = MphRead.Hud.HudElements.HunterObjects[hunter];
                foreach ((string name, string file, int x, int y) in new[] { ("dbldmg", o.DoubleDamage, o.DblDmgPosX, o.DblDmgPosY),
                    ("cloak", o.Cloaking, o.CloakPosX, o.CloakPosY) })
                {
                    MphRead.Hud.HudObject art = MphRead.Hud.HudInfo.GetHudObject(file);
                    int w = art.Width, h = art.Height, tilesX = w / 8, y0 = h, y1 = -1;
                    for (int py = 0; py < h; py++)
                    {
                        for (int px = 0; px < w; px++)
                        {
                            int src = (py / 8) * tilesX * 64 + (px / 8) * 64 + (py % 8) * 8 + px % 8;
                            if (src < art.CharacterData.Count && art.CharacterData[src] != 0) { y0 = Math.Min(y0, py); y1 = Math.Max(y1, py); }
                        }
                    }
                    int top = y - 16;
                    Console.WriteLine($"{(Hunter)hunter,-8} {name,-6} at {x},{y}: art {w}x{h} ({art.CharacterData.Count / Math.Max(1, w * h)} frames), box y {top}-{top + h},"
                        + $" drawn y {top + y0}-{top + y1 + 1}{(top + y1 + 1 > 192 ? $" OFF SCREEN by {top + y1 + 1 - 192}" : "")}");
                }
            }
        }

        // MATCH INFO saved before the split: POINTS keeps its place, the other parts its size / opacity / hide only; the
        // style reaches every part (TIMER only COMPACT / MINIMAL); SAME FOR ALL reaches them all; a part saved on its own
        // keeps its own
        static bool MatchSplitCheck()
        {
            var s = new MphRecomp.Config.RecompSettings();
            s.HudLayouts["all"] = new() { ["match"] = new MphRecomp.Config.LayoutEdit { X = 0.1f, Y = 0.2f, Anchor = "tl", Scale = 1.5f, Opacity = 0.5f } };
            s.HudLayouts["kanden"] = new()
            {
                ["match"] = new MphRecomp.Config.LayoutEdit { Hidden = true },
                ["nodes"] = new MphRecomp.Config.LayoutEdit { Scale = 0.7f },
            };
            s.HudStyles["all"] = new() { ["match"] = "minimal" };
            s.HudStyles["kanden"] = new() { ["match"] = "mph" };
            s.HudSharedParts = new() { "match" };
            var p = MphRecomp.Config.HudProfiles.From(s);
            var all = p.Layouts["all"];
            var kanden = p.Layouts["kanden"];
            bool ok = !all.ContainsKey("match") && all["points"].X == 0.1f && all["points"].Scale == 1.5f
                && all["nodes"].X == null && all["nodes"].Scale == 1.5f && all["nodes"].Opacity == 0.5f
                && kanden["octolith"].Hidden && kanden["points"].Hidden && kanden["nodes"].Scale == 0.7f && !kanden["nodes"].Hidden
                && p.Styles["all"]["timer"] == "minimal" && p.Styles["all"]["points"] == "minimal"
                && !p.Styles["kanden"].ContainsKey("timer") && p.Styles["kanden"]["nodes"] == "mph"
                && p.Shared.Contains("points") && p.Shared.Contains("timer") && !p.Shared.Contains("match");
            Console.WriteLine("MATCH INFO carry-over: " + (ok ? "ok" : "WRONG"));
            return ok;
        }
    }
}
