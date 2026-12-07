using System;
using System.Collections.Generic;
using System.IO;
using MphRead.Entities;
using MphRecomp.Arenas.Editor;
using MphRecomp.Campaign;
using MphRecomp.Multiplayer;
using OpenTK.Mathematics;

namespace MphRead
{
    // -mmsurvey thinwall: can a free solid be thinner than the old SolidMesher.MinThick (0.25; 0.05 since this test passed) and still hold up in play? (owner
    // 2026-11-27 [8a1962b7], "what is wrong with being able to have a wall that thin?" -> "Yes, test it"). A map of free
    // solids, published and built as a shared match builds it (MapPublish, the LAN share path, as carvewalk does), then:
    //   walls 0.25 / 0.1 / 0.05 / 0.02 thick: every hunter walks into each, then boosts into it in alt form; she must stop
    //            short of the wall's middle (never through)
    //   floors:  thin platforms; Samus drops onto each from high up (on foot and as the ball) and must land on top
    //   ceiling: a thin slab low overhead; Samus jumps into it and must stay under it (a free jump beside it goes higher)
    // The fastest step each run made is printed beside the thickness (how far a frame moves her against how thin the wall is)
    internal static class MapThinWallTest
    {
        static int _fails;

        static void Check(bool ok, string what)
        {
            Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what);
            if (!ok) _fails++;
        }

        static MapMarker Solid(Vector3 at, Vector3 size) => MapSolidTest.Solid(at, size, 0, 0, 0);

        static readonly float[] Walls = { 0.25f, 0.1f, 0.05f, 0.02f };
        static float WallX(int i) => -30 + 10 * i;
        static readonly float[] Floors = { 0.1f, 0.05f, 0.02f };
        static float FloorX(int i) => 12 + 7 * i;
        const float WallZ = -6, PadY = 3, SlabX = 34, SlabY = 2.6f, SlabT = 0.05f;

        public static int Run()
        {
            _fails = 0;
            Console.WriteLine("thin walls (MinThick test):");
            if (!ToolPaths.UseDesktopExtraction()) { Console.WriteLine("  FAIL no game data"); return 1; }
            string dir = Path.Combine(Path.GetTempPath(), "mmthinwall-" + Environment.ProcessId);
            Directory.CreateDirectory(dir);
            try
            {
                // the course runs toward -z. Floor: one solid 90 x 1 x 40, top at 0
                var doc = new MapDocument { Name = "Thin Walls", World = new BlockWorld(), MapVersion = 1 };
                doc.Markers.Add(Solid(new Vector3(0, -1, -8), new Vector3(90, 1, 40)));
                for (int i = 0; i < Walls.Length; i++) doc.Markers.Add(Solid(new Vector3(WallX(i), 0, WallZ), new Vector3(8, 4, Walls[i])));
                for (int i = 0; i < Floors.Length; i++) doc.Markers.Add(Solid(new Vector3(FloorX(i), PadY, WallZ), new Vector3(5, Floors[i], 5)));
                doc.Markers.Add(Solid(new Vector3(SlabX, SlabY, WallZ), new Vector3(6, SlabT, 6)));
                doc.Markers.Add(new MapMarker { Kind = MapMarker.Spawn, X = 0, Y = 0, Z = 8, Yaw = 0 });
                TextureLibrary? tex = TextureLibrary.Load();
                MapPublish.Result pub = MapPublish.Publish(doc, tex, Path.Combine(dir, "public"));
                Console.WriteLine($"  published: {pub.Bytes} bytes; {pub.Report}");
                MapPublish.Loaded map = MapPublish.Load(pub.Path);
                string room = MapPublish.Compile(map, Path.Combine(dir, "play"), tex, bots: false);
                GameState.FreeRoomId = MapCompiler.RoomId;
                GameState.FreeRoomState.Clear();
                if (GameState.StorySave == null) GameState.UseStorySave(new StorySave());
                Console.WriteLine($"  built {room}: {map.Baked.Drawn.Count} drawn triangles, {map.Baked.Collision.Count} collision polygons");

                var forward = new System.Numerics.Vector2(0, 1);
                var still = System.Numerics.Vector2.Zero;
                MatchSettings Settings(Hunter h)
                {
                    var s = new MatchSettings { Mode = GameMode.Battle, Arena = room };
                    s.Players.Add(new MatchPlayer { Hunter = h, Nickname = "Player1" });
                    s.Players.Add(new MatchPlayer { Hunter = h == Hunter.Kanden ? Hunter.Samus : Hunter.Kanden, Nickname = "Player2" });
                    return s;
                }
                static string P(Vector3 v) => $"({v.X:0.00}, {v.Y:0.00}, {v.Z:0.00})";

                // walls: the front face is at WallZ + t/2; never past WallZ (the middle) and she got to it (within 1.5)
                for (int h = 0; h <= (int)Hunter.Weavel; h++)
                {
                    var hunter = (Hunter)h;
                    MatchSettings settings = Settings(hunter);
                    for (int i = 0; i < Walls.Length; i++)
                    {
                        if (hunter != Hunter.Samus && i == 0) continue;   // 0.25 (allowed today): the control, Samus only
                        float t = Walls[i], x = WallX(i);
                        foreach (bool alt in new[] { false, true })
                        {
                            float fastest = 0, minZ = float.MaxValue;
                            Vector3 last = default;
                            // only in front of the wall counts (Noxus's alt slides along it and round its end)
                            Action<PlayerEntity, int> watch = (me, f) =>
                            {
                                if (f > 0) fastest = MathF.Max(fastest, new Vector2(me.Position.X - last.X, me.Position.Z - last.Z).Length);
                                last = me.Position;
                                if (MathF.Abs(me.Position.X - x) < 3.4f) minZ = MathF.Min(minZ, me.Position.Z);
                            };
                            // alt form: Boost held 30 frames then let go (the boost fires on release), stick forward throughout
                            var run = MapCarveWalkTest.Drive(settings, alt, new Vector3(x, 0.05f, alt ? 4 : 0), alt ? 180 : 150, forward,
                                buttons: alt ? f => f < 30 ? CampaignButtons.Boost : 0 : null, onStep: watch,
                                placeAfterMorph: hunter != Hunter.Weavel);   // he morphs where he stands (his halfturret)
                            bool reached = minZ < WallZ + t / 2 + 1.5f;
                            Check(minZ > WallZ && reached,
                                $"{hunter} {(alt ? "alt form, boosting" : "on foot")} into a {t} wall: furthest z in front of it {minZ:0.000} (face {WallZ + t / 2:0.000},"
                                + $" middle {WallZ:0.0}){(reached ? "" : " NEVER REACHED IT")}, fastest step {fastest:0.000}, ends {P(run.End)}");
                        }
                    }
                }

                // floors: dropped from 20 above; she must end on top of the pad (not on the ground under it)
                MatchSettings samus = Settings(Hunter.Samus);
                for (int i = 0; i < Floors.Length; i++)
                {
                    float t = Floors[i], x = FloorX(i), top = PadY + t;
                    foreach (bool ball in new[] { false, true })
                    {
                        float fastest = 0, lastY = 0;
                        Action<PlayerEntity, int> watch = (me, f) =>
                        {
                            if (f > 0) fastest = MathF.Max(fastest, lastY - me.Position.Y);
                            lastY = me.Position.Y;
                        };
                        // the ball morphs on the ground first (Drive), then is put up high
                        var run = MapCarveWalkTest.Drive(samus, ball, new Vector3(x, top + 20, WallZ), 200, still, onStep: watch);
                        Check(run.End.Y > top - 0.2f && run.Lo > top - 0.6f,
                            $"Samus {(ball ? "morph ball" : "on foot")} dropped 20 onto a {t} floor (top {top:0.00}): ends {P(run.End)}, lowest {run.Lo:0.000}, fastest fall step {fastest:0.000}");
                    }
                }

                // ceiling: a jump in the open goes higher than the slab's underside; under the slab she must stay below it
                Func<int, CampaignButtons> jump = f => f < 12 ? CampaignButtons.Jump : 0;
                var free = MapCarveWalkTest.Drive(samus, false, new Vector3(SlabX - 8, 0.05f, WallZ), 90, still, buttons: jump);
                var under = MapCarveWalkTest.Drive(samus, false, new Vector3(SlabX, 0.05f, WallZ), 90, still, buttons: jump);
                // (her position is her middle, 0.5 over her feet: the slab stops her head well before her middle reaches it)
                Check(under.Hi > 0.7f && under.Hi < free.Hi - 0.2f && under.End.Y < 0.6f,
                    $"Samus jumps into a {SlabT} ceiling (underside {SlabY}): her middle peaks at {under.Hi:0.000} against {free.Hi:0.000} in the open, ends {P(under.End)}");
                GameState.FreeRoomId = -1;
            }
            catch (Exception e)
            {
                Check(false, "crashed: " + e);
            }
            finally
            {
                try { Directory.Delete(dir, true); } catch (IOException) { }
            }
            Console.WriteLine(_fails == 0 ? "thin walls: all ok" : $"thin walls: {_fails} FAILED");
            return _fails;
        }
    }
}
