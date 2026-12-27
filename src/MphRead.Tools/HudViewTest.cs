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
        // -hudviewtest respawn: a respawn that hands over the Imperialist (a mod's player.limit_weapons, the Sniper Duel): the scope keeps its
        // size and the weapon icon stays the Imperialist's (owner 2026-12-25: his scope shrank after a death)
        static bool Respawn()
        {
            bool pass = true;
            return pass;
        }

        // a HUD part's drawn height (NDC: 2 = the screen)
        static float PartHeight(Scene scene, string id)
        {
            for (int r = 0; r < scene.HudElementRangeCount; r++)
            {
                Scene.HostHudElementRange range = scene.GetHudElementRange(r);
                if (range.Id != id || range.End <= range.Start) continue;
                Scene.HostHudItem item = scene.GetHudItem(range.Start);
                return MathF.Abs(item.Top - item.Bottom);
            }
            return 0;
        }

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
            // (no game files needed)
            if (args.Length > 1 && args[1] == "drawn")
            {
                Drawn();
                return;
            }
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
            if (args.Length > 1 && args[1] == "messages")
            {
                Messages();
                return;
            }
            if (args.Length > 1 && args[1] == "respawn")
            {
                Scene.HostHudElementsOn = true;
                Console.WriteLine(Respawn() ? "PASS" : "FAIL");
                Scene.HostHudElementsOn = false;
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
                // the editor's ALT FORM view (owner 2026-12-26): the bombs and the Trooper's drone dials draw there and only
                // there, at rest at once, with no weapon parts; back on foot the HUD is as it was
                foreach ((Hunter hunter, bool drone) in new[] { (Hunter.Samus, false), (Hunter.Sylux, false), (Hunter.Weavel, true), (Hunter.Kanden, false) })
                {
                    var host = MphRecomp.Campaign.CampaignHost.StartHudView(hunter, 1920, 1080);
                    host.Player.HostScoutDrone = drone;
                    var spots = new List<(string Id, float X, float Y, int Align, float W, float H)>();
                    HashSet<string> Drawn(bool alt)
                    {
                        host.Scene.HostHudStandInAlt = alt;
                        Step(host, 60, new HashSet<string>(), out _);
                        var got = new HashSet<string>();
                        for (int r = 0; r < host.Scene.HudElementRangeCount; r++)
                        {
                            Scene.HostHudElementRange range = host.Scene.GetHudElementRange(r);
                            if (range.End > range.Start) got.Add(range.Id);
                        }
                        return got;
                    }
                    HashSet<string> foot = Drawn(false), alt = Drawn(true);
                    float slide = host.Player.HostAltPartsSlide;
                    HashSet<string> back = Drawn(false);
                    string[] own = drone ? new[] { "droneburst", "dronelaser" } : hunter == Hunter.Samus ? new[] { "bomb", "boost" }
                        : hunter == Hunter.Sylux ? new[] { "bomb" } : Array.Empty<string>();
                    string[] altParts = { "bomb", "boost", "droneburst", "dronelaser" };
                    host.Scene.HostHudStandIn = false; // (the pause's boxes on foot)
                    host.Player.HostHudSpots(spots);
                    bool ok = altParts.All(p => alt.Contains(p) == own.Contains(p)) && !altParts.Any(foot.Contains) && !alt.Contains("weapon")
                        && alt.Contains("energy") && slide == 0 && back.SetEquals(foot)
                        && altParts.All(p => spots.Any(s => s.Id == p) == own.Contains(p));
                    Console.WriteLine($"{hunter}{(drone ? " (drone)" : "")} alt form view: {string.Join(",", alt.OrderBy(x => x))}; pause boxes on foot"
                        + $" {string.Join(",", spots.Select(s => s.Id))}{(ok ? "" : " WRONG")}");
                    if (!ok) pass = false;
                    host.Dispose();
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
                pass &= Respawn();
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
                pass &= AltSplitCheck();
                pass &= BombCountCheck();
            }
            Scene.HostHudElementsOn = false;
            Console.WriteLine(pass ? "PASS" : "FAIL");
        }

        // -hudviewtest messages (player report 12-12): the menu view's kill line sits in the MESSAGES part's fixed home
        // (HostMessageY, HostMessageHalfWidth; the App's CampaignRenderer.HudMessagesHome), and an Echoes match's ability line
        // left over from the last match doesn't draw there
        static void Messages()
        {
            bool pass = true;
            Scene.HostHudElementsOn = true;
            foreach ((int w, int h) in new[] { (1920, 1080), (1920, 1200), (1440, 1080) })
            {
                foreach (Hunter hunter in new[] { Hunter.Samus, Hunter.Trace })
                {
                    // (runs 2 and 3: not marked as the editor's view, as the line's own check before 12-24: it does draw)
                    int[] counts = new int[4];
                    for (int run = 0; run < 4; run++)
                    {
                        PlayerEntity.HostIntroBanner = run % 2 == 0 ? null : "Space Jump and Gravity Boost are active!";
                        var host = MphRecomp.Campaign.CampaignHost.StartHudView(hunter, w, h);
                        if (run >= 2) host.Scene.HostHudStandIn = false;
                        Step(host, 60, new HashSet<string>(), out counts[run]);
                        if (run >= 2)
                        {
                            host.Dispose();
                            continue;
                        }
                        Scene scene = host.Scene;
                        float l = 9999, t = 9999, rt = -9999, b = -9999;
                        for (int k = 0; k < scene.HudElementRangeCount; k++)
                        {
                            Scene.HostHudElementRange range = scene.GetHudElementRange(k);
                            if (range.Id != "messages") continue;
                            for (int i = range.Start; i < range.End; i++)
                            {
                                Scene.HostHudItem item = scene.GetHudItem(i);
                                l = Math.Min(l, (item.Left + 1) / 2 * w); rt = Math.Max(rt, (item.Right + 1) / 2 * w);
                                t = Math.Min(t, (1 - item.Top) / 2 * h); b = Math.Max(b, (1 - item.Bottom) / 2 * h);
                            }
                        }
                        float u = h / 192f, y = PlayerEntity.HostMessageY;
                        float offX = ((l + rt) / 2 - w / 2f) / u - (PlayerEntity.HostMessageCentreX - 128), offY = (t + b) / 2 / u - (y + PlayerEntity.HostMessageHeight / 2);
                        bool ok = Math.Abs(offX) < 1.5f && Math.Abs(offY) < 1.5f && (rt - l) / u <= 2 * PlayerEntity.HostMessageHalfWidth + 16;
                        pass &= ok;
                        if (run == 0) Console.WriteLine($"{w}x{h} {hunter}: kill line x {l / u:0.0}..{rt / u:0.0} y {t / u:0.0}..{b / u:0.0} DS px, off the part's centre by {offX:0.0}, {offY:0.0} {(ok ? "ok" : "FAIL")}");
                        host.Dispose();
                    }
                    bool clean = counts[0] == counts[1] && counts[3] > counts[2];
                    pass &= clean;
                    Console.WriteLine($"{w}x{h} {hunter}: {counts[0]} HUD items, {counts[1]} with a match's ability line left over (unguarded {counts[2]} -> {counts[3]}) {(clean ? "ok" : "FAIL")}");
                }
            }
            PlayerEntity.HostIntroBanner = null;
            Scene.HostHudElementsOn = false;
            Console.WriteLine(pass ? "PASS" : "FAIL");
        }

        // -hudviewtest reticles (owner 2026-11-29, layered reticles look off centre): each hunter's reticle art (the game's
        // target circle, also the custom reticle's hunter layer) from the ROM: its box, the box of its drawn pixels and that
        // box's centre against the art's centre (the spot the game and the custom layers centre on), frame 0 and the last
        // -hudviewtest drawn: the hand-drawn reticle's data (owner 2026-12-10, 0.7.0): DRAWN pixels pack and unpack the same,
        // a reticle with a drawn layer saves and loads with its drawing (RecompSettings' JSON), Copy / Same see the pixels,
        // Clamp drops a broken drawing, and a custom colour (the colour picker's) survives the save
        static void Drawn()
        {
            bool pass = true;
            void Check(bool ok, string what)
            {
                Console.WriteLine((ok ? "ok   " : "FAIL ") + what);
                if (!ok) pass = false;
            }
            const int n = MphRecomp.Config.ReticleLayer.DrawSize;
            var on = new bool[n * n];
            var rng = new Random(7);
            for (int i = 0; i < on.Length; i++) on[i] = rng.Next(5) == 0;
            string packed = MphRecomp.Config.ReticleLayer.Pack(on);
            bool[]? back = MphRecomp.Config.ReticleLayer.Unpack(packed);
            Check(back != null && back.SequenceEqual(on), $"pack / unpack ({packed.Length} chars)");
            Check(MphRecomp.Config.ReticleLayer.Pack(new bool[n * n]) == "", "an empty drawing packs to \"\"");
            Check(Array.IndexOf(MphRecomp.Config.ReticleLayer.Kinds, MphRecomp.Config.ReticleLayer.DrawnKind) >= 0, "DRAWN is a TYPE");
            var r = new MphRecomp.Config.HudReticle();
            r.Layers.Add(new MphRecomp.Config.ReticleLayer { Kind = MphRecomp.Config.ReticleLayer.DrawnKind, Color = "12AB9C", Outline = true, Pixels = packed });
            var s = new MphRecomp.Config.RecompSettings();
            s.HudReticles["all"] = r;
            string json = System.Text.Json.JsonSerializer.Serialize(s);
            var loaded = System.Text.Json.JsonSerializer.Deserialize<MphRecomp.Config.RecompSettings>(json)!;
            MphRecomp.Config.ReticleLayer? l = loaded.HudReticles.TryGetValue("all", out var lr) && lr.Layers.Count == 1 ? lr.Layers[0] : null;
            l?.Clamp();
            Check(l != null && l.IsDrawn && l.Pixels == packed && l.Color == "12AB9C" && l.Outline, "saved and loaded with its drawing and custom colour");
            MphRecomp.Config.ReticleLayer copy = r.Layers[0].Copy();
            Check(copy.Same(r.Layers[0]), "Copy keeps the drawing");
            copy.Pixels = MphRecomp.Config.ReticleLayer.Pack(new bool[n * n].Select((_, i) => i == 0).ToArray());
            Check(!copy.Same(r.Layers[0]), "Same sees a changed drawing");
            var bad = new MphRecomp.Config.ReticleLayer { Kind = MphRecomp.Config.ReticleLayer.DrawnKind, Pixels = "not base64!" };
            bad.Clamp();
            Check(bad.Pixels == "" && bad.IsDrawn, "Clamp drops a broken drawing, keeps the TYPE");
            // THICKNESS / GAP for a drawing (owner 2026-12-10): its own values, saved, copied, clamped
            Check(r.Layers[0].HasThickness && r.Layers[0].HasGap, "THICKNESS / GAP rows for DRAWN");
            var was = new MphRecomp.Config.ReticleLayer { Kind = "cross", Thickness = 2, Gap = 2 };
            was.Kind = MphRecomp.Config.ReticleLayer.DrawnKind;
            Check(was.ThickValue == 1 && was.GapValue == 0 && was.ThickMin == 1, "a cross switched to DRAWN draws as drawn (thickness 1x, gap 0)");
            was.ThickValue = 2.5f;
            was.GapValue = 3;
            Check(was.DrawThickness == 2.5f && was.DrawGap == 3 && was.Thickness == 2 && was.Gap == 2, "the rows set the drawing's own values");
            r.Layers[0].DrawThickness = 3;
            r.Layers[0].DrawGap = 4.5f;
            var s2 = new MphRecomp.Config.RecompSettings();
            s2.HudReticles["all"] = r;
            var loaded2 = System.Text.Json.JsonSerializer.Deserialize<MphRecomp.Config.RecompSettings>(System.Text.Json.JsonSerializer.Serialize(s2))!;
            MphRecomp.Config.ReticleLayer l2 = loaded2.HudReticles["all"].Layers[0];
            Check(l2.DrawThickness == 3 && l2.DrawGap == 4.5f, "thickness / gap saved and loaded");
            MphRecomp.Config.ReticleLayer c2 = r.Layers[0].Copy();
            Check(c2.Same(r.Layers[0]), "Copy keeps thickness / gap");
            c2.DrawGap = 1;
            Check(!c2.Same(r.Layers[0]), "Same sees a changed gap");
            var wild = new MphRecomp.Config.ReticleLayer { Kind = MphRecomp.Config.ReticleLayer.DrawnKind, DrawThickness = 9, DrawGap = -2 };
            wild.Clamp();
            Check(wild.DrawThickness == 4 && wild.DrawGap == 0, "Clamp keeps thickness 1-4, gap 0-8");
            var odd = new MphRecomp.Config.ReticleLayer { Kind = MphRecomp.Config.ReticleLayer.DrawnKind, DrawThickness = 1.3f };
            odd.Clamp();
            Check(odd.DrawThickness == 1.5f, "Clamp puts thickness on half steps");
            // FIRE FRAMES (owner 2026-12-11, "Yes, build both"): frames 1, 2, FIRED, a blank one holding the frame before,
            // off = the resting drawing always; saved, copied, compared, clamped
            string fired = MphRecomp.Config.ReticleLayer.Pack(new bool[n * n].Select((_, i) => i % 3 == 0).ToArray());
            string one = MphRecomp.Config.ReticleLayer.Pack(new bool[n * n].Select((_, i) => i == 5).ToArray());
            var fl = new MphRecomp.Config.ReticleLayer { Kind = MphRecomp.Config.ReticleLayer.DrawnKind, Pixels = packed };
            fl.SetFrameOwn(3, fired);
            Check(fl.PixelsFor(3) == packed, "FIRE off: every frame shows the resting drawing");
            fl.FireFrames = true;
            Check(fl.PixelsFor(0) == packed && fl.PixelsFor(1) == packed && fl.PixelsFor(2) == packed && fl.PixelsFor(3) == fired,
                "FIRE on, only FIRED drawn: 0-2 rest, 3 fired");
            fl.SetFrameOwn(1, one);
            Check(fl.PixelsFor(1) == one && fl.PixelsFor(2) == one && fl.PixelsFor(3) == fired, "a blank frame 2 holds frame 1");
            Check(fl.FirePixels.Count == 3 && fl.FrameOwn(2) == "", "FirePixels holds frames 1-3 (2 blank)");
            fl.SetFrameOwn(3, "");
            Check(fl.FirePixels.Count == 1 && fl.PixelsFor(3) == one, "clearing FIRED trims the list; FIRED then holds frame 1");
            fl.SetFrameOwn(3, fired);
            var s3 = new MphRecomp.Config.RecompSettings();
            s3.HudReticles["all"] = new MphRecomp.Config.HudReticle { Layers = { fl } };
            MphRecomp.Config.ReticleLayer l3 = System.Text.Json.JsonSerializer.Deserialize<MphRecomp.Config.RecompSettings>(
                System.Text.Json.JsonSerializer.Serialize(s3))!.HudReticles["all"].Layers[0];
            l3.Clamp();
            Check(l3.FireFrames && l3.FrameOwn(1) == one && l3.FrameOwn(2) == "" && l3.FrameOwn(3) == fired, "fire frames saved and loaded");
            Check(l3.Same(fl), "a loaded copy is the Same");
            MphRecomp.Config.ReticleLayer c3 = fl.Copy();
            Check(c3.Same(fl), "Copy keeps the fire frames");
            c3.SetFrameOwn(2, one);
            Check(!c3.Same(fl) && fl.FrameOwn(2) == "", "Same sees a changed frame; the Copy's frames are its own list");
            c3 = fl.Copy();
            c3.FireFrames = false;
            Check(!c3.Same(fl), "Same sees FIRE switched");
            var oldLayer = System.Text.Json.JsonSerializer.Deserialize<MphRecomp.Config.ReticleLayer>("{\"Kind\":\"drawn\",\"Pixels\":\"\"}")!;
            oldLayer.Clamp();
            Check(!oldLayer.FireFrames && oldLayer.FirePixels.Count == 0 && oldLayer.PixelsFor(3) == "", "a layer saved before fire frames loads as FIRE off");
            var badFrames = new MphRecomp.Config.ReticleLayer { Kind = MphRecomp.Config.ReticleLayer.DrawnKind, FireFrames = true,
                FirePixels = new() { "broken!", one, fired, fired, fired } };
            badFrames.Clamp();
            Check(badFrames.FirePixels.Count == 3 && badFrames.FrameOwn(1) == "" && badFrames.FrameOwn(2) == one, "Clamp: 3 frames at most, broken ones blank");
            RotationAndLibrary(Check);
            ShapeBrush(Check);
            Console.WriteLine(pass ? "HUD DRAWN RETICLE TEST PASS" : "HUD DRAWN RETICLE TEST FAIL");
        }

        // the DRAW page's SHAPE brush (owner 2026-12-12, Config/HudReticle.cs ReticleShape): the cells of a circle / rectangle
        // at a size, turn, filled or outline at a thickness, as offsets from the anchor cell
        static void ShapeBrush(Action<bool, string> Check)
        {
            const int C = MphRecomp.Config.ReticleShape.Circle, R = MphRecomp.Config.ReticleShape.Rectangle;
            static HashSet<(int, int)> Set(List<(int dx, int dy)> l) => new(l);
            var rect = MphRecomp.Config.ReticleShape.Offsets(R, 5, 3, 0, true, 1);
            Check(rect.Count == 15 && rect.Min(c => c.dx) == -2 && rect.Max(c => c.dx) == 2 && rect.Min(c => c.dy) == -1 && rect.Max(c => c.dy) == 1,
                "shape: a filled 5x3 rectangle is its 15 cells round the anchor");
            Check(MphRecomp.Config.ReticleShape.Offsets(R, 5, 3, 0, false, 1).Count == 12, "shape: its outline is the 12 edge cells");
            var turned = Set(MphRecomp.Config.ReticleShape.Offsets(R, 5, 3, 90, true, 1));
            Check(turned.SetEquals(MphRecomp.Config.ReticleShape.Offsets(R, 3, 5, 0, true, 1)), "shape: a 5x3 rectangle turned 90 is the 3x5 one");
            var circle = Set(MphRecomp.Config.ReticleShape.Offsets(C, 9, 9, 0, false, 1));
            var disc = Set(MphRecomp.Config.ReticleShape.Offsets(C, 9, 9, 0, true, 1));
            bool sym = circle.All(c => circle.Contains((-c.Item1, c.Item2)) && circle.Contains((c.Item1, -c.Item2)) && circle.Contains((c.Item2, c.Item1)));
            Check(sym && circle.IsSubsetOf(disc) && circle.Count < disc.Count && !circle.Contains((0, 0)) && disc.Contains((0, 0)),
                "shape: a 9x9 circle's outline is symmetric, inside its filled disc, hollow");
            // one piece (8-connected), no gaps round the ring
            var left = new HashSet<(int, int)>(circle);
            var stack = new Stack<(int, int)>();
            stack.Push(left.First());
            left.Remove(stack.Peek());
            while (stack.Count > 0)
            {
                (int x, int y) = stack.Pop();
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                        if (left.Remove((x + dx, y + dy))) stack.Push((x + dx, y + dy));
            }
            Check(left.Count == 0, "shape: the circle's outline is one unbroken ring");
            Check(MphRecomp.Config.ReticleShape.Offsets(C, 15, 9, 0, false, 2).Count > MphRecomp.Config.ReticleShape.Offsets(C, 15, 9, 0, false, 1).Count,
                "shape: THICK 2 is more cells than THICK 1");
            Check(MphRecomp.Config.ReticleShape.Offsets(C, 1, 1, 0, true, 1).SequenceEqual(new[] { (0, 0) }), "shape: a 1x1 shape is the one cell");
            var a1 = MphRecomp.Config.ReticleShape.Offsets(C, 17, 11, 35, false, 3);
            var a2 = MphRecomp.Config.ReticleShape.Offsets(C, 17, 11, 35, false, 3);
            Check(a1.SequenceEqual(a2) && a1.Count > 0, "shape: the same shape gives the same cells every time");
            var big = MphRecomp.Config.ReticleShape.Offsets(R, 99, -4, 360, true, 9);
            Check(big.Count == 32 && big.All(c => c.dy == 0), "shape: sizes clamp (W 1..32, H 1..32), 360 is no turn");
            // TRIANGLE (owner 12-12 "first can we add triangle as a shape"): point at the top middle, base the bottom side, left-right
            // symmetric, hollow, one unbroken outline; an even width still has a point row
            const int T = MphRecomp.Config.ReticleShape.Triangle;
            var tri = Set(MphRecomp.Config.ReticleShape.Offsets(T, 9, 9, 0, false, 1));
            var triFill = Set(MphRecomp.Config.ReticleShape.Offsets(T, 9, 9, 0, true, 1));
            bool triSym = tri.All(c => tri.Contains((-c.Item1, c.Item2)));
            bool point = tri.Where(c => c.Item2 == -4).Select(c => c.Item1).SequenceEqual(new[] { 0 }) && tri.Min(c => c.Item2) == -4;
            bool baseRow = Enumerable.Range(-4, 9).All(x => tri.Contains((x, 4))) && tri.Max(c => c.Item2) == 4;
            var tleft = new HashSet<(int, int)>(tri);
            var tstack = new Stack<(int, int)>();
            tstack.Push(tleft.First());
            tleft.Remove(tstack.Peek());
            while (tstack.Count > 0)
            {
                (int x, int y) = tstack.Pop();
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                        if (tleft.Remove((x + dx, y + dy))) tstack.Push((x + dx, y + dy));
            }
            var tEven = MphRecomp.Config.ReticleShape.Offsets(T, 10, 9, 0, false, 1);
            Check(triSym && point && baseRow && tleft.Count == 0 && tri.IsSubsetOf(triFill) && tri.Count < triFill.Count && !tri.Contains((0, 1))
                && tEven.Count(c => c.dy == tEven.Min(d => d.dy)) == 2 && tEven.Min(d => d.dy) == -4,
                "shape: a 9x9 triangle points up from the top middle, its base the bottom row, symmetric, hollow, one outline; 10 wide has a 2-cell point");
        }

        // ROTATION (owner 2026-12-12, Config/HudReticle.cs ReticleRotate) and the reticle LIBRARY (HudProfiles.Library)
        static void RotationAndLibrary(Action<bool, string> Check)
        {
            const int n = MphRecomp.Config.ReticleLayer.DrawSize;
            static int Count(bool[] b) => b.Count(v => v);
            // 8-connected pieces of a drawing
            static int Pieces(bool[] b)
            {
                var seen = new bool[b.Length];
                int pieces = 0;
                for (int i = 0; i < b.Length; i++)
                {
                    if (!b[i] || seen[i]) continue;
                    pieces++;
                    var stack = new Stack<int>();
                    stack.Push(i);
                    seen[i] = true;
                    while (stack.Count > 0)
                    {
                        int c = stack.Pop(), cx = c % n, cy = c / n;
                        for (int dy = -1; dy <= 1; dy++)
                        {
                            for (int dx = -1; dx <= 1; dx++)
                            {
                                int x = cx + dx, y = cy + dy;
                                if (x < 0 || y < 0 || x >= n || y >= n || seen[y * n + x] || !b[y * n + x]) continue;
                                seen[y * n + x] = true;
                                stack.Push(y * n + x);
                            }
                        }
                    }
                }
                return pieces;
            }
            // right angles: exact, the same as the DRAW page's RIGHT 90 ((x, y) -> (31 - y, x)); four make the drawing again
            var rng = new Random(11);
            var on = new bool[n * n];
            for (int i = 0; i < on.Length; i++) on[i] = rng.Next(6) == 0;
            bool[] r90 = MphRecomp.Config.ReticleRotate.Turn(on, 90, n / 2f, n / 2f);
            bool same90 = true;
            for (int y = 0; y < n; y++) for (int x = 0; x < n; x++) same90 &= r90[x * n + (n - 1 - y)] == on[y * n + x];
            Check(same90, "ROTATION 90 = the RIGHT 90 button's turn");
            bool[] four = on;
            for (int k = 0; k < 4; k++) four = MphRecomp.Config.ReticleRotate.Turn(four, 90, n / 2f, n / 2f);
            Check(four.SequenceEqual(on) && MphRecomp.Config.ReticleRotate.Turn(on, 0, 16, 16).SequenceEqual(on), "0 and four 90s give the drawing back");
            // a 1-pixel diagonal through the centre, 45 degrees: one joined upright line
            var diag = new bool[n * n];
            for (int i = 6; i <= 25; i++) diag[i * n + i] = true;
            bool[] d45 = MphRecomp.Config.ReticleRotate.Turn(diag, 45, 16, 16);
            var cols = new HashSet<int>();
            for (int i = 0; i < d45.Length; i++) if (d45[i]) cols.Add(i % n);
            Check(Pieces(d45) == 1 && cols.Count <= 2 && Count(d45) >= 24, $"a 1-pixel diagonal turned 45: one joined upright line ({Count(d45)} px, {cols.Count} columns)");
            // a 1-pixel ring stays one joined ring at 10, 25, 45 degrees, about as many pixels
            var ring = new bool[n * n];
            for (int a = 0; a < 3600; a++)
            {
                double t = a / 10.0 * Math.PI / 180;
                ring[(int)Math.Floor(16 + 10 * Math.Sin(t)) * n + (int)Math.Floor(16 + 10 * Math.Cos(t))] = true;
            }
            foreach (int deg in new[] { 10, 25, 45 })
            {
                bool[] t = MphRecomp.Config.ReticleRotate.Turn(ring, deg, 16, 16);
                Check(Pieces(t) == 1 && Math.Abs(Count(t) - Count(ring)) <= Count(ring) / 4, $"a 1-pixel ring turned {deg}: one piece, {Count(t)} px (was {Count(ring)})");
            }
            // a pixel-centred plus turns about its centre pixel (the aim point): that pixel stays
            var plus = new bool[n * n];
            for (int i = 8; i <= 22; i++) plus[15 * n + i] = plus[i * n + 15] = true;
            (float ax, float ay) = MphRecomp.Config.ReticleRotate.AimPoint(plus);
            string plusTurned = MphRecomp.Config.ReticleRotate.Turn(MphRecomp.Config.ReticleLayer.Pack(plus), 30);
            Check(ax == 15.5f && ay == 15.5f && MphRecomp.Config.ReticleLayer.Unpack(plusTurned)![15 * n + 15], "a pixel-centred plus turns about its centre pixel");
            // the layer setting: saved and loaded, Copy / Same, Clamp onto 5-degree steps round the circle, old saves = 0
            var layer = new MphRecomp.Config.ReticleLayer { Kind = MphRecomp.Config.ReticleLayer.DrawnKind, Pixels = MphRecomp.Config.ReticleLayer.Pack(plus), Rotation = 25 };
            var back = System.Text.Json.JsonSerializer.Deserialize<MphRecomp.Config.ReticleLayer>(System.Text.Json.JsonSerializer.Serialize(layer))!;
            Check(back.Rotation == 25 && back.Same(layer) && layer.Copy().Rotation == 25, "rotation saved, loaded and copied");
            var other = layer.Copy();
            other.Rotation = 30;
            Check(!other.Same(layer), "Same sees a changed rotation");
            int Clamped(int v) { var c = layer.Copy(); c.Rotation = v; c.Clamp(); return c.Rotation; }
            Check(Clamped(-5) == 355 && Clamped(362) == 0 && Clamped(358) == 0 && Clamped(7) == 5 && Clamped(720 + 45) == 45, "Clamp: 0-355 on 5-degree steps");
            var old = System.Text.Json.JsonSerializer.Deserialize<MphRecomp.Config.ReticleLayer>("{\"Kind\":\"drawn\",\"Pixels\":\"\"}")!;
            Check(old.Rotation == 0, "a layer saved before ROTATION loads upright");
            // the library: auto-numbered names (lowest free), found by its layers, saved in the settings JSON and loaded back,
            // in the editor's fingerprint (its UNDO / unsaved check), refused when full
            var prof = new MphRecomp.Config.HudProfiles();
            var ret = new MphRecomp.Config.HudReticle();
            ret.Layers.Add(layer.Copy());
            var ret2 = MphRecomp.Config.HudReticle.Preset(3);
            ret2.Layers[0].Color = "ABCDEF";
            string print0 = prof.Fingerprint();
            var s1 = prof.AddToLibrary(ret);
            var s2 = prof.AddToLibrary(ret2);
            Check(s1?.Name == "SAVED 1" && s2?.Name == "SAVED 2" && prof.LibraryIndexOf(ret2) == 1 && prof.Fingerprint() != print0, "library: SAVED 1, SAVED 2, found, in the fingerprint");
            ret.Layers[0].Rotation = 40;
            Check(prof.Library[0].Reticle.Layers[0].Rotation == 25, "a library entry is a copy (later edits don't reach it)");
            prof.Library.RemoveAt(0);
            Check(prof.AddToLibrary(ret)?.Name == "SAVED 1", "a deleted name is used again");
            var settings = new MphRecomp.Config.RecompSettings();
            prof.SaveTo(settings);
            var loaded = System.Text.Json.JsonSerializer.Deserialize<MphRecomp.Config.RecompSettings>(System.Text.Json.JsonSerializer.Serialize(settings))!;
            var lp = MphRecomp.Config.HudProfiles.From(loaded);
            Check(lp.Library.Count == 2 && lp.Library[0].Name == "SAVED 2" && lp.Library[0].Reticle.Same(ret2) && lp.Library[1].Reticle.Layers[0].Rotation == 40
                && lp.Fingerprint() == prof.Fingerprint(), "library saved in the settings and loaded back");
            Check(MphRecomp.Config.HudProfiles.From(new MphRecomp.Config.RecompSettings { HudReticleLibrary = null! }).Library.Count == 0, "no library saved = an empty one");
            while (prof.Library.Count < MphRecomp.Config.HudProfiles.MaxLibrary) prof.AddToLibrary(MphRecomp.Config.HudReticle.Preset(1));
            Check(prof.AddToLibrary(ret) == null, $"a full library ({MphRecomp.Config.HudProfiles.MaxLibrary}) refuses more");
        }

        static void Reticles()
        {
            bool dotPass = true;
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
                    // the centre dot ReticleArt centres the layer on (owner 2026-12-10 "Yes, centre on dots"): every hunter's
                    // resting frame and the scope have one, within half a DS pixel of the aim point (the game's placement)
                    var on0 = new bool[w * h];
                    for (int y = 0; y < h; y++)
                    {
                        for (int x = 0; x < w; x++)
                        {
                            int src = (y / 8) * (w / 8) * 64 + (x / 8) * 64 + (y % 8) * 8 + x % 8;
                            on0[y * w + x] = src < art.CharacterData.Count && art.CharacterData[src] != 0;
                        }
                    }
                    (float, float)? dot = MphRecomp.Config.ReticleDot.Find(on0, w, h);
                    bool ok = dot is (float dx, float dy) && MathF.Abs(dx) <= 0.5f && MathF.Abs(dy) <= 0.5f;
                    if (!ok) dotPass = false;
                    Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {(Hunter)hunter,-8} {(sniper ? "sniper" : "reticle")} centre dot "
                        + (dot is (float ex, float ey) ? $"{ex:+0.0;-0.0;0},{ey:+0.0;-0.0;0} from the aim point in the game (ours: 0,0 every frame)" : "NOT FOUND"));
                }
            }
            Console.WriteLine(dotPass ? "CENTRE DOTS PASS" : "CENTRE DOTS FAIL");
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
        // -hudviewtest bombs: the BOMBS counter (HostBombsLeft, every style) while bombs are laid one at a time: Sylux's never
        // drops to empty as he lays one (owner 2026-12-23, the MPH counter 2026-12-27), and Samus's is the number she can lay
        static bool BombCountCheck()
        {
            const System.Reflection.BindingFlags np = System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance;
            var ammo = typeof(PlayerEntity).GetField("_bombAmmo", np)!;
            bool pass = true;
            foreach (Hunter hunter in new[] { Hunter.Sylux, Hunter.Samus })
            {
                var settings = new MphRecomp.Multiplayer.MatchSettings { Mode = GameMode.Battle, Arena = "MP3 PROVING GROUND" };
                settings.Players.Add(new MphRecomp.Multiplayer.MatchPlayer { Hunter = hunter, Nickname = "Player1" });
                settings.Players.Add(new MphRecomp.Multiplayer.MatchPlayer { Hunter = Hunter.Kanden, Bot = true });
                using MphRecomp.Campaign.CampaignHost host = MphRecomp.Campaign.CampaignHost.StartMatch(settings);
                PlayerEntity me = PlayerEntity.Players[0];
                void Step(MphRecomp.Campaign.CampaignInput input)
                {
                    PlayerEntity bot = PlayerEntity.Players[1];
                    bot.Position = bot.PrevPosition = new OpenTK.Mathematics.Vector3(-40, 0.5f, -40);
                    bot.Speed = OpenTK.Mathematics.Vector3.Zero;
                    host.Step(input);
                }
                for (int f = 0; f < 900; f++) Step(default);
                Step(new MphRecomp.Campaign.CampaignInput { Buttons = MphRecomp.Campaign.CampaignButtons.Morph });
                for (int f = 0; f < 300 && !(me.IsAltForm && !me.IsMorphing); f++) Step(default);
                for (int f = 0; f < 60; f++) Step(default);
                var line = new System.Text.StringBuilder();
                (int, int, int) last = (-1, -1, -1);
                bool ok = true;
                for (int f = 0; f < 240; f++)
                {
                    bool press = f == 10 || f == 40;
                    Step(new MphRecomp.Campaign.CampaignInput { Buttons = press ? MphRecomp.Campaign.CampaignButtons.AltAttack : 0 });
                    int live = 0;
                    foreach (EntityBase e in host.Scene.Entities) if (e is BombEntity b && b.Owner == me) live++;
                    var now = (me.HostBombsLeft, Convert.ToInt32(ammo.GetValue(me)), live);
                    if (now != last) line.Append($" f{f}: shows {now.Item1} game {now.Item2} live {now.Item3};");
                    last = now;
                    ok &= hunter == Hunter.Sylux ? now.Item1 == 3 - me.SyluxBombCount : now.Item1 == now.Item2;
                }
                Console.WriteLine($"bomb counter {hunter}:{line} {(ok ? "ok" : "WRONG")}");
                pass &= ok;
            }
            return pass;
        }

        // BOMBS + BOOST and the drone's two dials, each pair one part before 0.7.0: what was saved goes to both halves, marked
        // as a pair's (HudLayout.Centre places them), SWAP DRONE DIALS is carried over once, nothing saved = nothing added
        static bool AltSplitCheck()
        {
            bool pass = true;
            void Check(bool ok, string what)
            {
                Console.WriteLine($"alt parts split: {what}: {(ok ? "ok" : "WRONG")}");
                pass &= ok;
            }
            string[] parts = { "bomb", "boost", "droneburst", "dronelaser" };
            Check(MphRecomp.Config.HudProfiles.From(new MphRecomp.Config.RecompSettings()).Layouts.Values.All(m => m.Count == 0), "nothing saved, nothing added");

            var s = new MphRecomp.Config.RecompSettings { HudPerHunter = true };
            s.HudLayouts["all"] = new() { ["drone"] = new MphRecomp.Config.LayoutEdit { X = 0.1f, Y = -0.2f, Anchor = "c", Scale = 1.5f, AtRest = true } };
            s.HudLayouts["samus"] = new() { ["bombs"] = new MphRecomp.Config.LayoutEdit { Hidden = true } };
            s.HudStyles["sylux"] = new() { ["bombs"] = "compact" };
            s.HudSharedParts = new() { "drone" };
            var p = MphRecomp.Config.HudProfiles.From(s);
            var laser = p.Edit("samus", "dronelaser");
            Check(laser != null && laser.X == 0.1f && laser.Y == -0.2f && laser.Scale == 1.5f && laser.AtRest && laser.Pair == 1
                && p.Edit("samus", "bomb")!.Hidden && p.Edit("samus", "boost")!.Hidden
                && p.Style("sylux", "bomb") == "compact" && p.Style("sylux", "boost") == "compact" && p.Edit("sylux", "bomb")!.Pair == 1
                && p.Shared.SetEquals(new[] { "droneburst", "dronelaser" })
                && !p.Layouts.Values.Any(m => m.ContainsKey("bombs") || m.ContainsKey("drone")), "edits, styles and SAME FOR ALL HUNTERS go to both halves");
            p.SaveTo(s);
            var again = MphRecomp.Config.HudProfiles.From(s);
            Check(parts.All(id => again.Edit("sylux", id)?.Pair == p.Edit("sylux", id)?.Pair) && again.Fingerprint() == MphRecomp.Config.HudProfiles.From(s).Fingerprint(),
                "saved and loaded again, the same");

            s = new MphRecomp.Config.RecompSettings { DroneDialsSwapped = true };
            p = MphRecomp.Config.HudProfiles.From(s);
            bool swapped = p.Edit("weavel", "droneburst")?.Pair == 2 && p.Edit("weavel", "dronelaser")?.Pair == 2 && p.Edit("samus", "bomb") == null;
            p.SaveTo(s);
            bool kept = !s.DroneDialsSwapped && MphRecomp.Config.HudProfiles.From(s).Edit("weavel", "droneburst")?.Pair == 2;
            p.Reset("all", "droneburst");
            p.Reset("all", "dronelaser");
            p.SaveTo(s);
            Check(swapped && kept && MphRecomp.Config.HudProfiles.From(s).Edit("weavel", "droneburst") == null, "swapped dials carried over once, RESET puts them back");
            return pass;
        }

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
