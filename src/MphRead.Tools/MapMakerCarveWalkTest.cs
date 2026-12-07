using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MphRead.Entities;
using MphRecomp.Arenas.Editor;
using MphRecomp.Campaign;
using MphRecomp.Multiplayer;
using OpenTK.Mathematics;

namespace MphRead
{
    // -mmsurvey carvewalk: brush tools B3 (owner GO 2026-11-27 [8a1962b7], "PLAY through a carved doorway and over a carved
    // floor's seams (morph ball too)"). A map of free solids is carved (SolidCarve), PUBLISHED (MapPublish: baked, optimized,
    // the inner faces between pieces dropped), loaded back and built as a shared match builds it (MapPublish.Compile, the
    // LAN share path), and Samus is driven through it in a real match (CampaignHost.StartMatch, forward on the stick):
    //   doorway: she walks (and rolls) through a doorway carved in a wall; the same wall uncarved stops her
    //   seams:   she walks (and rolls) over a floor carved round a pit, across the seams between its pieces, as far and as
    //            level as on the whole floor beside it; straight at the pit she falls in (the hole is real)
    internal static class MapCarveWalkTest
    {
        static int _fails;

        static void Check(bool ok, string what)
        {
            Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what);
            if (!ok) _fails++;
        }

        static MapMarker Solid(Vector3 at, Vector3 size) => MapSolidTest.Solid(at, size, 0, 0, 0);

        static List<MapMarker> Carve(MapMarker cutter, MapMarker target, string what)
        {
            SolidCarve.Result r = SolidCarve.Carve(cutter, target, out List<MapMarker> pieces, out string? why);
            Check(r == SolidCarve.Result.Carved, $"{what}: carved into {pieces.Count} pieces ({r}{(why != null ? ", " + why : "")})");
            return pieces;
        }

        // each run its own match (a ball that glances off a wall and rolls away mustn't spoil the next run): from `at` with the
        // stick held at `move` for `frames` steps; where she ended, the furthest -z she got, the furthest +x, the lowest and
        // highest she was. Player 2 is parked out of the way at `park`
        internal static (Vector3 End, float MinZ, float MaxX, float Lo, float Hi) Drive(MatchSettings settings, bool ball, Vector3 at, int frames,
            System.Numerics.Vector2 move, Vector3? park = null, Func<int, CampaignButtons>? buttons = null, Action<PlayerEntity, int>? onStep = null,
            bool placeAfterMorph = true)
        {
            Vector3 parkAt = park ?? new Vector3(-22, 0.05f, 10);
            using CampaignHost host = CampaignHost.StartMatch(settings);
            void Step(CampaignInput input)
            {
                PlayerEntity.Players[1].Position = PlayerEntity.Players[1].PrevPosition = parkAt;
                host.Step(input);
            }
            for (int f = 0; f < 600; f++) Step(default);   // past the match's start
            PlayerEntity me = PlayerEntity.Players[0];
            void Place()
            {
                for (int f = 0; f < 20; f++)
                {
                    me.Position = me.PrevPosition = at;
                    me.Speed = Vector3.Zero;
                    Step(default);
                }
            }
            Place();
            if (ball)
            {
                for (int f = 0; f < 120 && !me.IsAltForm && !me.IsMorphing; f++) Step(new CampaignInput { Buttons = f % 2 == 0 ? CampaignButtons.Morph : 0 });
                for (int f = 0; f < 300 && !(me.IsAltForm && !me.IsMorphing); f++) Step(default);
                // (Weavel's halfturret: putting him back on the spot puts the turret on his body, a debug assert)
                if (placeAfterMorph) Place();
                if (!me.IsAltForm) Check(false, $"morph ball at {at}: didn't morph");
            }
            float lo = float.MaxValue, hi = float.MinValue, minZ = at.Z, maxX = at.X;
            var trace = new System.Text.StringBuilder();
            for (int f = 0; f < frames; f++)
            {
                Step(new CampaignInput { Move = move, Buttons = buttons?.Invoke(f) ?? 0 });
                onStep?.Invoke(me, f);
                if (f % 15 == 0) trace.Append($" {f}:({me.Position.X:0.00},{me.Position.Y:0.00},{me.Position.Z:0.00})");
                minZ = MathF.Min(minZ, me.Position.Z);
                maxX = MathF.Max(maxX, me.Position.X);
                if (f > 10)
                {
                    lo = MathF.Min(lo, me.Position.Y);
                    hi = MathF.Max(hi, me.Position.Y);
                }
            }
            if (Environment.GetEnvironmentVariable("MM_WALK_TRACE") == "1") Console.WriteLine($"    trace {at} alt={me.IsAltForm}:{trace}");
            return (me.Position, minZ, maxX, lo, hi);
        }

        public static int Run()
        {
            _fails = 0;
            Console.WriteLine("solid carve walk (B3):");
            if (!ToolPaths.UseDesktopExtraction()) { Console.WriteLine("  FAIL no game data"); return 1; }
            string dir = Path.Combine(Path.GetTempPath(), "mmcarvewalk-" + Environment.ProcessId);
            Directory.CreateDirectory(dir);
            try
            {
                // the course runs toward -z (a start point's yaw 0 faces -z). Floor: one solid 48 x 1 x 40, top at 0
                //   x = 0:   a wall 8 x 4 x 1 at z = -6, a 2 x 3 doorway carved through it
                //   x = -14: the same wall, not carved (she must stop at it)
                //   x = 14:  a 2 x 2 pit carved through the floor at z = -8 (the floor becomes 4 pieces round it): runs across
                //            and along the seams, each against the same run on one piece; and straight into the pit
                MapMarker floor = Solid(new Vector3(0, -1, -8), new Vector3(48, 1, 40));
                MapMarker wall = Solid(new Vector3(0, 0, -6), new Vector3(8, 4, 1));
                MapMarker whole = Solid(new Vector3(-14, 0, -6), new Vector3(8, 4, 1));
                List<MapMarker> door = Carve(Solid(new Vector3(0, 0, -6), new Vector3(2, 3, 2)), wall, "doorway");
                List<MapMarker> floorPieces = Carve(Solid(new Vector3(14, -1.5f, -8), new Vector3(2, 2, 2)), floor, "pit in the floor");
                foreach (MapMarker m in floorPieces)
                {
                    var pts = MapSolidTest.Tris(m).SelectMany(t => new[] { t.A, t.B, t.C }).ToList();
                    Vector3 lo = pts.Aggregate(Vector3.ComponentMin), hi = pts.Aggregate(Vector3.ComponentMax);
                    Console.WriteLine($"  floor piece x {lo.X:0.##}..{hi.X:0.##} z {lo.Z:0.##}..{hi.Z:0.##}");
                }
                var doc = new MapDocument { Name = "Carve Walk", World = new BlockWorld(), MapVersion = 1 };
                doc.Markers.AddRange(floorPieces);
                doc.Markers.AddRange(door);
                doc.Markers.Add(whole);
                doc.Markers.Add(new MapMarker { Kind = MapMarker.Spawn, X = 0, Y = 0, Z = 4, Yaw = 0 });
                TextureLibrary? tex = TextureLibrary.Load();
                MapPublish.Result pub = MapPublish.Publish(doc, tex, Path.Combine(dir, "public"));
                Console.WriteLine($"  published: {pub.Bytes} bytes; {pub.Report}");
                MapPublish.Loaded map = MapPublish.Load(pub.Path);
                string room = MapPublish.Compile(map, Path.Combine(dir, "play"), tex, bots: false);
                GameState.FreeRoomId = MapCompiler.RoomId;
                GameState.FreeRoomState.Clear();
                if (GameState.StorySave == null) GameState.UseStorySave(new StorySave());
                Console.WriteLine($"  built {room}: {map.Baked.Drawn.Count} drawn triangles, {map.Baked.Collision.Count} collision polygons");

                var settings = new MatchSettings { Mode = GameMode.Battle, Arena = room };
                settings.Players.Add(new MatchPlayer { Hunter = Hunter.Samus, Nickname = "Player1" });
                settings.Players.Add(new MatchPlayer { Hunter = Hunter.Kanden, Nickname = "Player2" });   // a match needs 2; parked out of the way
                (Vector3 End, float MinZ, float MaxX, float Lo, float Hi) Drive(bool ball, float x, float z0, int frames, float side = 0)
                    => MapCarveWalkTest.Drive(settings, ball, new Vector3(x, 0.05f, z0), frames, side != 0 ? new System.Numerics.Vector2(side, 0) : new System.Numerics.Vector2(0, 1));
                static string P(Vector3 v) => $"({v.X:0.00}, {v.Y:0.00}, {v.Z:0.00})";

                foreach (bool ball in new[] { false, true })
                {
                    string form = ball ? "morph ball" : "on foot";
                    var through = Drive(ball, 0, -1, 150);
                    Check(through.End.Z < -8.5f && MathF.Abs(through.End.X) < 0.4f && through.Hi - through.Lo < 0.02f,
                        $"{form}: through the carved doorway to {P(through.End)}, height {through.Lo:0.000}..{through.Hi:0.000}");
                    var blocked = Drive(ball, -14, -1, 150);
                    Check(blocked.MinZ > -5.6f, $"{form}: the uncarved wall stops her (furthest z {blocked.MinZ:0.00}; the wall's face is at -5.5)");
                    // the floor's pieces (printed above): x < 13 and x > 15 whole length, the strip between cut at the pit, so
                    // the seams run along z at x = 13 and x = 15. Sideways (strafe / roll right) at z = -3 from x = 9 crosses
                    // both (the ball turns as it rolls, the same curve either way); the same run 15 to the left stays on one
                    // piece and must end 15 to the left. Then forward along the x = 15 seam itself (stopping short of the pit),
                    // against the same run at x = 5
                    var level = Drive(ball, -4, -3, 100, side: 1);
                    var across = Drive(ball, 11, -3, 100, side: 1);
                    float gap = (across.End - level.End - new Vector3(15, 0, 0)).Length;
                    Check(across.MaxX > 15.6f && gap < 0.05f && across.Hi - across.Lo < 0.02f,
                        $"{form}: sideways over both seams (x 13 and 15, furthest x {across.MaxX:0.00}): ends {P(across.End)}, {gap:0.000} from the one-piece run's end"
                        + $" {P(level.End)} + 15; height {across.Lo:0.000}..{across.Hi:0.000}");
                    var plain = Drive(ball, 5, 2, 60);
                    var along = Drive(ball, 15, 2, 60);
                    float dp = 2 - plain.End.Z, dg = 2 - along.End.Z;
                    Check(MathF.Abs(dg - dp) < 0.02f * dp && along.Hi - along.Lo < 0.02f && MathF.Abs(along.End.X - 15) < 0.05f,
                        $"{form}: along the x = 15 seam {dg:0.00} units (one piece {dp:0.00}), height {along.Lo:0.000}..{along.Hi:0.000}, ends {P(along.End)}");
                    var pit = Drive(ball, 14, -4, 90);
                    Check(pit.Lo < -1.5f, $"{form}: straight at the pit she falls in (lowest y {pit.Lo:0.00})");
                }
                GameState.FreeRoomId = -1;
                Blocks(dir);
            }
            catch (Exception e)
            {
                Check(false, "crashed: " + e);
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch (IOException) { }
            }
            Console.WriteLine(_fails == 0 ? "solid carve walk: all ok" : $"solid carve walk: {_fails} FAILED");
            return _fails;
        }

        // B4 (owner GO 2026-11-28 [44a67de5]): the same course in BLOCKS, carved with BlockCarve (the editor's cut) off the
        // grid, so the cut's edge is new free solids against the blocks left round them:
        //   x = 0:   a block wall 8 x 4 x 1 at z = -6, a 2 x 3.1 doorway carved through it 0.1 off the grid
        //   x = -14: the same block wall, not carved
        //   x = 14:  a trench 2 wide carved through the block floor from z -12.1 to -4.02, 0.1 off the grid in x (its end
        //            0.02 past a step: that side grows a step, a 0.27 rim of free solid); the floor is blocks round it
        // walked and rolled: through the doorway; the uncarved wall stops her; forward along the trench beside the seam
        // between the blocks and the rim (x 15.25) as far and as level as on whole blocks; sideways past the trench's end
        // over the rim's seams; straight into the trench she falls. Published and built as a shared match builds it, with no
        // room portals (an open course: a portal would be a false one from block faces pressed against the new solids)
        static void Blocks(string dir)
        {
            Console.WriteLine("block carve walk (B4):");
            var world = new BlockWorld();
            static Vector3i St(Vector3 w) => new((int)MathF.Round((w.X - BlockWorld.Origin.X) / BlockWorld.Unit), (int)MathF.Round((w.Y - BlockWorld.Origin.Y) / BlockWorld.Unit),
                (int)MathF.Round((w.Z - BlockWorld.Origin.Z) / BlockWorld.Unit));
            void Fill(Vector3 lo, Vector3 hi)
            {
                for (float x = lo.X; x < hi.X - 1e-3f; x++)
                    for (float y = lo.Y; y < hi.Y - 1e-3f; y++)
                        for (float z = lo.Z; z < hi.Z - 1e-3f; z++)
                            world.SetSolid(St(new Vector3(x, y, z)), 4, true, merge: false);
            }
            Fill(new Vector3(-24, -1, -28), new Vector3(24, 0, 12));   // floor, top at 0
            Fill(new Vector3(-4, 0, -6.5f), new Vector3(4, 4, -5.5f));   // wall
            Fill(new Vector3(-18, 0, -6.5f), new Vector3(-10, 4, -5.5f));   // the uncarved wall
            world.MergeAll();
            var pieces = new List<MapMarker>();
            void Cut(string what, MapMarker cutter)
            {
                BlockCarve.Plan plan = BlockCarve.Make(world, cutter);
                Check(plan.Why == null && plan.Pieces.Count > 0, $"{what}: {(plan.Why ?? $"{plan.Boxes.Count} boxes of blocks, {plan.Pieces.Count} free solids, {plan.Emptied:0.##} emptied of {plan.Converted:0.##} converted")}");
                BlockCarve.Apply(world, plan);
                pieces.AddRange(plan.Pieces);
            }
            Cut("doorway 0.1 off the grid in the block wall", Solid(new Vector3(0.1f, 0, -6), new Vector3(2, 3.1f, 2)));
            Cut("trench 0.1 off the grid in the block floor", Solid(new Vector3(14.1f, -1.5f, -8.06f), new Vector3(2, 2, 8.08f)));
            // the same trench on the grid at x 6..8 (case 1: blocks emptied, no free solids): the run beside it is the yardstick
            BlockCarve.Plan grid = BlockCarve.Make(world, Solid(new Vector3(7, -1.5f, -8), new Vector3(2, 2, 8)));
            Check(grid.Why == null && grid.Any && grid.Pieces.Count == 0, $"the same trench on the grid: blocks emptied, all still blocks ({grid.Pieces.Count} free solids)");
            BlockCarve.Apply(world, grid);
            var doc = new MapDocument { Name = "Block Carve Walk", World = world, MapVersion = 1 };
            doc.Markers.AddRange(pieces);
            doc.Markers.Add(new MapMarker { Kind = MapMarker.Spawn, X = 0, Y = 0, Z = 4, Yaw = 0 });
            TextureLibrary? tex = TextureLibrary.Load();
            MapPublish.Result pub = MapPublish.Publish(doc, tex, Path.Combine(dir, "public-blocks"));
            Console.WriteLine($"  published: {pub.Bytes} bytes; {pub.Report}");
            MapPublish.Loaded map = MapPublish.Load(pub.Path);
            string room = MapPublish.Compile(map, Path.Combine(dir, "play-blocks"), tex, bots: false);
            Check(MapCompiler.LastPortals.Count == 0, $"no room portals in the open course ({MapCompiler.LastPortals.Count}: none from block faces pressed against the new solids)");
            GameState.FreeRoomId = MapCompiler.RoomId;
            GameState.FreeRoomState.Clear();
            Console.WriteLine($"  built {room}: {map.Baked.Drawn.Count} drawn triangles, {map.Baked.Collision.Count} collision polygons");
            var settings = new MatchSettings { Mode = GameMode.Battle, Arena = room };
            settings.Players.Add(new MatchPlayer { Hunter = Hunter.Samus, Nickname = "Player1" });
            settings.Players.Add(new MatchPlayer { Hunter = Hunter.Kanden, Nickname = "Player2" });
            (Vector3 End, float MinZ, float MaxX, float Lo, float Hi) Drive(bool ball, float x, float z0, int frames, float side = 0)
                => MapCarveWalkTest.Drive(settings, ball, new Vector3(x, 0.05f, z0), frames, side != 0 ? new System.Numerics.Vector2(side, 0) : new System.Numerics.Vector2(0, 1));
            static string P(Vector3 v) => $"({v.X:0.00}, {v.Y:0.00}, {v.Z:0.00})";
            foreach (bool ball in new[] { false, true })
            {
                string form = ball ? "morph ball" : "on foot";
                var through = Drive(ball, 0.1f, -1, 150);
                Check(through.End.Z < -8.5f && MathF.Abs(through.End.X - 0.1f) < 0.4f && through.Hi - through.Lo < 0.02f,
                    $"{form}: through the carved block doorway to {P(through.End)}, height {through.Lo:0.000}..{through.Hi:0.000}");
                var blocked = Drive(ball, -14, -1, 150);
                Check(blocked.MinZ > -5.6f, $"{form}: the uncarved block wall stops her (furthest z {blocked.MinZ:0.00}; its face is at -5.5)");
                // 0.65 from each trench's edge (x 15.1 / 8), from z -4.5 along it: over the seam at x 15.25 against blocks only
                var plain = Drive(ball, 8.65f, -4.5f, 60);
                var along = Drive(ball, 15.75f, -4.5f, 60);
                // and nearer the seam and further out (x 15.6 - 16.2): the floor beside the cut is one polygon
                // (MapCompiler: CollisionSeams), so no lane is pushed
                foreach (float px in new[] { 15.6f, 15.9f, 16.2f })
                {
                    float o = MathF.Abs(Drive(ball, px, -4.5f, 60).End.X - px);
                    Check(o < 0.02f, $"{form}: along the trench at x {px}: {o:0.000} sideways");
                }
                float off = (along.End - plain.End - new Vector3(7.1f, 0, 0)).Length;
                Check(off < 0.05f && along.Hi - along.Lo < 0.02f,
                    $"{form}: along the trench over the block / solid seam (x 15.25) to {P(along.End)}, {off:0.000} from the same run beside the blocks-only trench ({P(plain.End)}) + 7.1; height {along.Lo:0.000}..{along.Hi:0.000}");
                var level = Drive(ball, -4, -3.5f, 100, side: 1);
                var across = Drive(ball, 11, -3.5f, 100, side: 1);
                float gap = (across.End - level.End - new Vector3(15, 0, 0)).Length;
                Check(across.MaxX > 15.6f && gap < 0.05f && across.Hi - across.Lo < 0.02f,
                    $"{form}: sideways past the trench's end over the rim's seams (x 13, 15.25; furthest x {across.MaxX:0.00}): ends {P(across.End)}, {gap:0.000} from the whole-block run's end + 15; height {across.Lo:0.000}..{across.Hi:0.000}");
                var pit = Drive(ball, 14.1f, -2, 90);
                Check(pit.Lo < -1.5f, $"{form}: straight at the trench she falls in (lowest y {pit.Lo:0.00})");
            }
            GameState.FreeRoomId = -1;
        }
        // -mmsurvey carvemap out=<mapmaker folder>: the B3 LAN test map (owner GO 11-27: "a published carved doorway between two
        // rooms, played on the Odin over LAN share"). Two 16 x 16 rooms of free solids (one floor, outer walls 4 tall) share a
        // wall with a 2 x 3 doorway carved through it; two start points in each room facing the doorway. The editable project goes
        // in <folder>, the public copy in <folder>/public, but only after Samus has walked and rolled through the doorway on the
        // public copy as a shared match builds it (both ways), and the wall beside the doorway has stopped her
        public static int MakeMap(string root)
        {
            _fails = 0;
            Console.WriteLine("B3 carved doorway map:");
            string dir = Path.Combine(Path.GetTempPath(), "mmcarvemap-" + Environment.ProcessId);
            Directory.CreateDirectory(dir);
            try
            {
                // rooms along z: A from z 0 to -16, the shared wall z -16 to -17, B from -17 to -33
                var doc = new MapDocument { Name = "B3 carved doorway", World = new BlockWorld(), MapVersion = 1 };
                doc.Markers.Add(Solid(new Vector3(0, -1, -16.5f), new Vector3(18, 1, 35)));
                doc.Markers.Add(Solid(new Vector3(-8.5f, 0, -16.5f), new Vector3(1, 4, 35)));
                doc.Markers.Add(Solid(new Vector3(8.5f, 0, -16.5f), new Vector3(1, 4, 35)));
                doc.Markers.Add(Solid(new Vector3(0, 0, 0.5f), new Vector3(16, 4, 1)));
                doc.Markers.Add(Solid(new Vector3(0, 0, -33.5f), new Vector3(16, 4, 1)));
                MapMarker between = Solid(new Vector3(0, 0, -16.5f), new Vector3(16, 4, 1));
                List<MapMarker> pieces = Carve(Solid(new Vector3(0, 0, -16.5f), new Vector3(2, 3, 2)), between, "doorway in the wall between");
                Check(pieces.Count == 3, $"the wall between is 3 pieces (two sides and a lintel): {pieces.Count}");
                doc.Markers.AddRange(pieces);
                foreach ((float x, float z, float yaw) in new[] { (-3f, -4f, 0f), (3f, -4f, 0f), (-3f, -29f, MathF.PI), (3f, -29f, MathF.PI) })
                    doc.Markers.Add(new MapMarker { Kind = MapMarker.Spawn, X = x, Y = 0, Z = z, Yaw = yaw });
                TextureLibrary? tex = TextureLibrary.Load();
                MapPublish.Result pub = MapPublish.Publish(doc, tex, Path.Combine(dir, "public"));
                Console.WriteLine($"  published: {pub.Bytes} bytes; {pub.Report}");
                MapPublish.Loaded map = MapPublish.Load(pub.Path);
                string room = MapPublish.Compile(map, Path.Combine(dir, "play"), tex, bots: false);
                GameState.FreeRoomId = MapCompiler.RoomId;
                GameState.FreeRoomState.Clear();
                if (GameState.StorySave == null) GameState.UseStorySave(new StorySave());
                Console.WriteLine($"  built {room}: {map.Baked.Drawn.Count} drawn triangles, {map.Baked.Collision.Count} collision polygons");
                var settings = new MatchSettings { Mode = GameMode.Battle, Arena = room };
                settings.Players.Add(new MatchPlayer { Hunter = Hunter.Samus, Nickname = "Player1" });
                settings.Players.Add(new MatchPlayer { Hunter = Hunter.Kanden, Nickname = "Player2" });
                var park = new Vector3(-6, 0.05f, -2);   // room A's corner
                var fwd = new System.Numerics.Vector2(0, 1);
                foreach (bool ball in new[] { false, true })
                {
                    string form = ball ? "morph ball" : "on foot";
                    var ab = Drive(settings, ball, new Vector3(0, 0.05f, -12), 150, fwd, park);
                    Check(ab.End.Z < -20 && MathF.Abs(ab.End.X) < 0.4f && ab.Hi - ab.Lo < 0.02f,
                        $"{form}: room A through the doorway into room B, ends ({ab.End.X:0.00}, {ab.End.Y:0.00}, {ab.End.Z:0.00}), height {ab.Lo:0.000}..{ab.Hi:0.000}");
                    var ba = Drive(settings, ball, new Vector3(0, 0.05f, -21), 150, -fwd, park);
                    Check(ba.End.Z > -13 && MathF.Abs(ba.End.X) < 0.4f && ba.Hi - ba.Lo < 0.02f,
                        $"{form}: back from room B into room A, ends ({ba.End.X:0.00}, {ba.End.Y:0.00}, {ba.End.Z:0.00}), height {ba.Lo:0.000}..{ba.Hi:0.000}");
                    var side = Drive(settings, ball, new Vector3(4, 0.05f, -12), 150, fwd, park);
                    Check(side.MinZ > -16.1f, $"{form}: the wall beside the doorway stops her (furthest z {side.MinZ:0.00}; its face is at -16)");
                }
                GameState.FreeRoomId = -1;
                if (_fails == 0)
                {
                    string pubDir = Path.Combine(root, "public");
                    Directory.CreateDirectory(pubDir);
                    string to = Path.Combine(pubDir, Path.GetFileName(pub.Path));
                    File.Copy(pub.Path, to, true);
                    string proj = Path.Combine(root, MapPublish.SafeName(doc.Name) + MapDocument.Extension);
                    doc.Save(proj);
                    Console.WriteLine($"  wrote {to} and {proj}");
                }
            }
            catch (Exception e)
            {
                Check(false, "crashed: " + e);
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch (IOException) { }
            }
            Console.WriteLine(_fails == 0 ? "B3 carved doorway map: all ok" : $"B3 carved doorway map: {_fails} FAILED (nothing written)");
            return _fails;
        }

        // -mmsurvey carvetest out=<mapmaker folder>: the owner's hand-test project for B3 (owner 11-27 asked for the checklist
        // steps made simple), every setup pre-built on one free-solid floor, in a row left to right as the editor's start camera
        // (0, 8, 20, looking -z) sees them; each cutter sticks 1.5 out in front of its wall so it can be told apart and aimed at:
        //   x -15  1 doorway:   wall 4 x 4 x 1, cutter 2 x 3 x 4 through its middle (carvewalk's doorway, walked and rolled)
        //   x -7.5 2 two walls: front wall and back wall 3 apart, one long cutter through both (Shift+click one: only it is cut)
        //   x 0    3 inside:    wall 5 x 3 x 1, cutter 3 x 2 x 4 through it, a 0.5 cube inside the cutter in front of the wall
        //   x 7.5  4 refused:   front wall cut clean, back wall would keep a 0.02 skin, under MinThick 0.05 (all or nothing: neither is cut)
        //   x 15   5 pit:       a 2 x 3 x 2 cutter through the floor
        // plus a start point in front. Checked: each setup carves (or refuses) as the steps say, before the file is written
        public static int MakeTestProject(string root)
        {
            _fails = 0;
            Console.WriteLine("B3 carve test project:");
            var doc = new MapDocument { Name = "B3 carve test", World = new BlockWorld() };
            MapMarker Add(Vector3 at, Vector3 size)
            {
                MapMarker m = Solid(at, size);
                doc.Markers.Add(m);
                return m;
            }
            MapMarker floor = Add(new Vector3(0, -1, -4), new Vector3(44, 1, 24));
            MapMarker w1 = Add(new Vector3(-15, 0, 0), new Vector3(4, 4, 1)), c1 = Add(new Vector3(-15, 0, 0), new Vector3(2, 3, 4));   // the walked doorway's size
            MapMarker w2f = Add(new Vector3(-7.5f, 0, 0), new Vector3(3, 3, 1)), w2b = Add(new Vector3(-7.5f, 0, -3), new Vector3(3, 3, 1));
            MapMarker c2 = Add(new Vector3(-7.5f, 0, -1.5f), new Vector3(1.5f, 2, 7));
            MapMarker w3 = Add(new Vector3(0, 0, 0), new Vector3(5, 3, 1)), c3 = Add(new Vector3(0, 0, 0), new Vector3(3, 2, 4));
            MapMarker cube = Add(new Vector3(0, 0.5f, 1.25f), new Vector3(0.5f, 0.5f, 0.5f));
            MapMarker w4f = Add(new Vector3(7.5f, 0, 0), new Vector3(3, 3, 1)), w4b = Add(new Vector3(7.5f, 0, -3), new Vector3(3, 3, 1));
            MapMarker c4 = Add(new Vector3(7.5f, 0, -0.74f), new Vector3(1.5f, 2, 5.48f));   // z 2 .. -3.48 (front fully through, the back wall's back 0.02 left)
            MapMarker c5 = Add(new Vector3(15, -1.5f, 0), new Vector3(2, 3, 2));   // pokes 1.5 above the floor
            doc.Markers.Add(new MapMarker { Kind = MapMarker.Spawn, X = 0, Y = 0, Z = 6, Yaw = 0 });

            // what each setup does (the overlap tests SolidCarve's own, as the editor's targets are picked by box overlap)
            bool Meets(MapMarker a, MapMarker b) => SolidCarve.BoxesMeet(a, b);
            SolidCarve.Result R(MapMarker cut, MapMarker t, out List<MapMarker> pieces, out string? why) => SolidCarve.Carve(cut, t, out pieces, out why);
            Check(R(c1, w1, out var p1, out _) == SolidCarve.Result.Carved && p1.Count == 3, $"1 doorway: 3 pieces ({p1.Count})");
            Check(!Meets(c1, floor) || R(c1, floor, out _, out _) == SolidCarve.Result.Miss, "1: the floor under the cutter isn't cut (face touch)");
            SolidCarve.Result r2f = R(c2, w2f, out var p2, out _), r2b = R(c2, w2b, out var p2b, out _);
            Check(r2f == SolidCarve.Result.Carved && r2b == SolidCarve.Result.Carved, $"2 two walls: both can be cut ({p2.Count} + {p2b.Count} pieces)");
            SolidCarve.Result r3 = R(c3, w3, out var p3, out _), r3c = R(c3, cube, out var pc, out _);
            Check(r3 == SolidCarve.Result.Carved && r3c == SolidCarve.Result.Carved && pc.Count == 0,
                $"3 inside: the wall in {p3.Count} pieces, the cube inside the cutter goes ({r3c}, {pc.Count} pieces)");
            Check(R(c4, w4f, out _, out _) == SolidCarve.Result.Carved, "4 refused: the front wall alone would carve");
            Check(R(c4, w4b, out _, out string? why4) == SolidCarve.Result.Refused, $"4 refused: the back wall is refused ({why4})");
            Check(R(c5, floor, out var p5, out _) == SolidCarve.Result.Carved && p5.Count == 4, $"5 pit: the floor in 4 pieces ({p5.Count})");
            foreach ((MapMarker cut, string n) in new[] { (c1, "1"), (c2, "2"), (c3, "3"), (c4, "4") })
                Check(!Meets(cut, floor) || R(cut, floor, out _, out _) == SolidCarve.Result.Miss, $"{n}: its cutter doesn't cut the floor");
            Check(!Meets(c3, w4f) && !Meets(c2, w1) && !Meets(c4, c5), "the setups are apart");
            if (_fails == 0)
            {
                Directory.CreateDirectory(root);
                string proj = Path.Combine(root, "B3-carve-test" + MapDocument.Extension);
                doc.Save(proj);
                Console.WriteLine($"  wrote {proj}");
            }
            Console.WriteLine(_fails == 0 ? "B3 carve test project: all ok" : $"B3 carve test project: {_fails} FAILED (nothing written)");
            return _fails;
        }

        // ---- B4 [44a67de5] ----

        static Vector3i BSt(Vector3 w) => new((int)MathF.Round((w.X - BlockWorld.Origin.X) / BlockWorld.Unit), (int)MathF.Round((w.Y - BlockWorld.Origin.Y) / BlockWorld.Unit),
            (int)MathF.Round((w.Z - BlockWorld.Origin.Z) / BlockWorld.Unit));

        // 1-unit blocks filling lo..hi (whole units)
        static void BFill(BlockWorld world, Vector3 lo, Vector3 hi)
        {
            for (float x = lo.X; x < hi.X - 1e-3f; x++)
                for (float y = lo.Y; y < hi.Y - 1e-3f; y++)
                    for (float z = lo.Z; z < hi.Z - 1e-3f; z++)
                        world.SetSolid(BSt(new Vector3(x, y, z)), 4, true, merge: false);
        }

        // -mmsurvey blockcarvemap out=<mapmaker folder>: the B4 LAN test map (owner GO 11-28: "the Odin check is a published
        // carved map over LAN share"). B3's two rooms in BLOCKS (floor, outer walls 4 tall, the wall between), the wall between
        // carved with a 2 x 3 doorway 0.1 off the grid (so its edge is free solids against the blocks); two start points a room
        // facing the doorway. Written only after Samus has walked and rolled through the doorway both ways on the public copy as a
        // shared match builds it, along beside its edge, and the wall beside it has stopped her
        public static int MakeBlockMap(string root)
        {
            _fails = 0;
            Console.WriteLine("B4 carved block doorway map:");
            string dir = Path.Combine(Path.GetTempPath(), "mmblockcarvemap-" + Environment.ProcessId);
            Directory.CreateDirectory(dir);
            try
            {
                var world = new BlockWorld();
                BFill(world, new Vector3(-9, -1, -34), new Vector3(9, 0, 1));    // floor
                BFill(world, new Vector3(-9, 0, -34), new Vector3(-8, 4, 1));    // side walls
                BFill(world, new Vector3(8, 0, -34), new Vector3(9, 4, 1));
                BFill(world, new Vector3(-8, 0, 0), new Vector3(8, 4, 1));       // end walls
                BFill(world, new Vector3(-8, 0, -34), new Vector3(8, 4, -33));
                BFill(world, new Vector3(-8, 0, -17), new Vector3(8, 4, -16));   // the wall between (z -17 .. -16)
                world.MergeAll();
                BlockCarve.Plan plan = BlockCarve.Make(world, Solid(new Vector3(0.1f, 0, -16.5f), new Vector3(2, 3.1f, 3)));
                Check(plan.Why == null && plan.Pieces.Count > 0, $"the doorway 0.1 off the grid: {plan.Why ?? $"{plan.Pieces.Count} free solids at its edge, {plan.Emptied:0.##} emptied of {plan.Converted:0.##} converted"}");
                BlockCarve.Apply(world, plan);
                var doc = new MapDocument { Name = "B4 carved block doorway", World = world, MapVersion = 1 };
                doc.Markers.AddRange(plan.Pieces);
                foreach ((float x, float z, float yaw) in new[] { (-3f, -4f, 0f), (3f, -4f, 0f), (-3f, -29f, MathF.PI), (3f, -29f, MathF.PI) })
                    doc.Markers.Add(new MapMarker { Kind = MapMarker.Spawn, X = x, Y = 0, Z = z, Yaw = yaw });
                TextureLibrary? tex = TextureLibrary.Load();
                MapPublish.Result pub = MapPublish.Publish(doc, tex, Path.Combine(dir, "public"));
                Console.WriteLine($"  published: {pub.Bytes} bytes; {pub.Report}");
                MapPublish.Loaded map = MapPublish.Load(pub.Path);
                string room = MapPublish.Compile(map, Path.Combine(dir, "play"), tex, bots: false);
                GameState.FreeRoomId = MapCompiler.RoomId;
                GameState.FreeRoomState.Clear();
                if (GameState.StorySave == null) GameState.UseStorySave(new StorySave());
                Console.WriteLine($"  built {room}: {map.Baked.Drawn.Count} drawn triangles, {map.Baked.Collision.Count} collision polygons");
                var settings = new MatchSettings { Mode = GameMode.Battle, Arena = room };
                settings.Players.Add(new MatchPlayer { Hunter = Hunter.Samus, Nickname = "Player1" });
                settings.Players.Add(new MatchPlayer { Hunter = Hunter.Kanden, Nickname = "Player2" });
                var park = new Vector3(-6, 0.05f, -2);
                var fwd = new System.Numerics.Vector2(0, 1);
                foreach (bool ball in new[] { false, true })
                {
                    string form = ball ? "morph ball" : "on foot";
                    var ab = Drive(settings, ball, new Vector3(0.1f, 0.05f, -12), 150, fwd, park);
                    Check(ab.End.Z < -20 && MathF.Abs(ab.End.X - 0.1f) < 0.4f && ab.Hi - ab.Lo < 0.02f,
                        $"{form}: room A through the doorway into room B, ends ({ab.End.X:0.00}, {ab.End.Y:0.00}, {ab.End.Z:0.00}), height {ab.Lo:0.000}..{ab.Hi:0.000}");
                    var ba = Drive(settings, ball, new Vector3(0.1f, 0.05f, -21), 150, -fwd, park);
                    Check(ba.End.Z > -13 && MathF.Abs(ba.End.X - 0.1f) < 0.4f && ba.Hi - ba.Lo < 0.02f,
                        $"{form}: back from room B into room A, ends ({ba.End.X:0.00}, {ba.End.Y:0.00}, {ba.End.Z:0.00}), height {ba.Lo:0.000}..{ba.Hi:0.000}");
                    var side = Drive(settings, ball, new Vector3(4, 0.05f, -12), 150, fwd, park);
                    Check(side.MinZ > -16.1f, $"{form}: the block wall beside the doorway stops her (furthest z {side.MinZ:0.00}; its face is at -16)");
                }
                GameState.FreeRoomId = -1;
                if (_fails == 0)
                {
                    string pubDir = Path.Combine(root, "public");
                    Directory.CreateDirectory(pubDir);
                    string to = Path.Combine(pubDir, Path.GetFileName(pub.Path));
                    File.Copy(pub.Path, to, true);
                    string proj = Path.Combine(root, MapPublish.SafeName(doc.Name) + MapDocument.Extension);
                    doc.Save(proj);
                    Console.WriteLine($"  wrote {to} and {proj}");
                }
            }
            catch (Exception e)
            {
                Check(false, "crashed: " + e);
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch (IOException) { }
            }
            Console.WriteLine(_fails == 0 ? "B4 carved block doorway map: all ok" : $"B4 carved block doorway map: {_fails} FAILED (nothing written)");
            return _fails;
        }

        // -mmsurvey blockcarvetest out=<mapmaker folder>: the owner's hand-test project for B4, every setup pre-built on one
        // BLOCK floor in a row left to right as the start camera (0, 8, 20, looking -z) sees them, each cutter sticking out in
        // front of (or above) what it cuts:
        //   x -16 1 on the grid:  block wall 4 x 4 x 1, cutter 2 x 3 x 4 on the grid: the blocks go, all still blocks
        //   x -10 2 off the grid: the same 0.1 off: the cut's edge becomes free solids (the message counts them)
        //   x -3  3 ramp:         a block ramp, a 2 x 6 x 2 cutter into it off the grid: the bent blocks it touches made whole solids
        //   x 3   4 turned:       block wall, cutter turned 30 degrees: its whole box converted (the message says how much)
        //   x 9   5 pit:          a 2 x 3 x 2 cutter 0.1 off the grid through the floor
        //   x 16  6 Shift pick:   a free solid wall in front of a block wall, one long cutter through both
        // plus a start point in front. Checked: each plan as the steps say, before the file is written
        public static int MakeBlockTestProject(string root)
        {
            _fails = 0;
            Console.WriteLine("B4 carve test project:");
            var world = new BlockWorld();
            BFill(world, new Vector3(-22, -1, -14), new Vector3(22, 0, 8));   // floor, top at 0
            BFill(world, new Vector3(-18, 0, -1), new Vector3(-14, 4, 0));    // 1
            BFill(world, new Vector3(-12, 0, -1), new Vector3(-8, 4, 0));     // 2
            BFill(world, new Vector3(1, 0, -1), new Vector3(5, 4, 0));        // 4
            BFill(world, new Vector3(14, 0, -1), new Vector3(18, 4, 0));      // 6 (the block wall behind)
            world.MergeAll();
            bool ramp = world.Ramp(BSt(new Vector3(-5, 0, -6)), 4, 2, 1, 8, 4, 0, 0, 1);   // 3
            var doc = new MapDocument { Name = "B4 carve test", World = world };
            MapMarker Add(Vector3 at, Vector3 size, float yaw = 0)
            {
                MapMarker m = MapSolidTest.Solid(at, size, yaw);
                doc.Markers.Add(m);
                return m;
            }
            MapMarker c1 = Add(new Vector3(-16, 0, -0.5f), new Vector3(2, 3, 4));
            MapMarker c2 = Add(new Vector3(-9.9f, 0, -0.5f), new Vector3(2, 3.1f, 4));
            MapMarker c3 = Add(new Vector3(-2.7f, 0, -2.3f), new Vector3(2, 6, 2));
            MapMarker c4 = Add(new Vector3(3, 0, -0.5f), new Vector3(2, 3, 4), 30);
            MapMarker c5 = Add(new Vector3(9.1f, -1.5f, -3), new Vector3(2, 3, 2));
            MapMarker w6 = Add(new Vector3(16, 0, 1.5f), new Vector3(4, 3, 1));
            MapMarker c6 = Add(new Vector3(16, 0.5f, 0.5f), new Vector3(1.5f, 2, 5));
            doc.Markers.Add(new MapMarker { Kind = MapMarker.Spawn, X = 0, Y = 0, Z = 6, Yaw = 0 });

            BlockCarve.Plan P(MapMarker c) => BlockCarve.Make(world, c);
            BlockCarve.Plan p1 = P(c1), p2 = P(c2), p3 = P(c3), p4 = P(c4), p5 = P(c5), p6 = P(c6);
            Check(p1.Why == null && p1.Any && p1.Pieces.Count == 0, $"1 on the grid: blocks emptied, no free solids ({p1.Why}, {p1.Pieces.Count})");
            Check(p2.Why == null && p2.Pieces.Count > 0, $"2 off the grid: {p2.Pieces.Count} free solids at the edge ({p2.Why})");
            Check(ramp && p3.Why == null && p3.Bent.Count > 0, $"3 ramp: {p3.Bent.Count} bent blocks made whole solids, the biggest {p3.BentBiggest * BlockWorld.Unit:0.##} ({ramp}, {p3.Why})");
            Check(p4.Why == null && p4.Pieces.Count > 0 && p4.Converted > p4.Emptied + 0.5, $"4 turned: {p4.Converted:0.##} converted, {p4.Emptied:0.##} emptied ({p4.Why})");
            Check(p5.Why == null && p5.Pieces.Count > 0, $"5 pit: {p5.Pieces.Count} free solids at its edge ({p5.Why})");
            Check(p6.Why == null && p6.Any, $"6 Shift pick: the cutter cuts the block wall behind with no picks ({p6.Why})");
            Check(SolidCarve.Carve(c6, w6, out List<MapMarker> pw, out _) == SolidCarve.Result.Carved, $"6 Shift pick: and the free solid wall in front ({pw.Count} pieces)");
            foreach ((MapMarker c, string n) in new[] { (c1, "1"), (c2, "2"), (c3, "3"), (c4, "4"), (c6, "6") })
            {
                (Vector3 lo, _) = BlockCarve.CutterBounds(c);
                Check(lo.Y >= -1e-3f, $"{n}: its cutter stands on the floor (doesn't cut it)");
            }
            if (_fails == 0)
            {
                Directory.CreateDirectory(root);
                string proj = Path.Combine(root, "B4-carve-test" + MapDocument.Extension);
                doc.Save(proj);
                Console.WriteLine($"  wrote {proj}");
            }
            Console.WriteLine(_fails == 0 ? "B4 carve test project: all ok" : $"B4 carve test project: {_fails} FAILED (nothing written)");
            return _fails;
        }
    }
}
