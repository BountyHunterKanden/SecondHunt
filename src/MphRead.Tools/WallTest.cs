using System;
using System.IO;
using MphRead.Entities;
using MphRead.Formats;
using MphRecomp.Arenas;
using MphRecomp.Campaign;
using MphRecomp.Multiplayer;
using OpenTK.Mathematics;

namespace MphRead
{
    // -walltest root=<import dir> [arena=P1_PhendranaShorelines]: the dev placer's invisible walls (PlacedWalls, owner
    // 2026-12-02), headless: a wall placed across the player's way stops a player ray and the player walking into it, lets
    // a shot's ray through, is saved and read back in a new solo run, goes into a real match from a shipped-style file
    // (PlacedPickups.Extra), and is gone once deleted (thread 6d511f)
    internal static class WallTest
    {
        static string? Arg(string[] args, string key)
        {
            foreach (string a in args) if (a.StartsWith(key + "=", StringComparison.Ordinal)) return a[(key.Length + 1)..];
            return null;
        }

        public static void Run(string[] args)
        {
            System.Diagnostics.Trace.Listeners.Clear();
            if (!ToolPaths.UseDesktopExtraction()) return;
            string root = Arg(args, "root") ?? throw new ArgumentException("root=<import dir> needed");
            EchoesArena.ImportRoot = root;
            EchoesArena.RegisterImported(root);
            EchoesArena.Def def = EchoesArena.Find(Arg(args, "arena") ?? Prime1Room.ShorelinesKey) ?? throw new InvalidOperationException("no such arena");
            string dir = Path.Combine(Path.GetTempPath(), "mph_walltest_" + Environment.ProcessId);
            int fails = 0;
            void Check(bool ok, string what) { if (!ok) fails++; Console.WriteLine($"    {(ok ? "ok  " : "FAIL")} {what}"); }
            var idle = new CampaignInput { SelectWeapon = BeamType.None };
            CampaignHost Start(bool solo)
            {
                var settings = MatchSettings.Quick(GameMode.Battle, def.Room, Hunter.Samus, solo ? 0 : 1);
                settings.TimeLimitSeconds = 36000;
                settings.PointGoal = 999;
                settings.Solo = solo;
                var h = CampaignHost.StartMatch(settings);
                for (int i = 0; i < 600 && (i < 3 || h.Player.Position == Vector3.Zero); i++) h.Step(idle);
                for (int i = 0; i < 60; i++) h.Step(idle);   // settled on the floor
                return h;
            }
            bool Hit(CampaignHost h, Vector3 a, Vector3 b, TestFlags flags, out Vector3 at)
            {
                CollisionResult res = default;
                bool hit = CollisionDetection.CheckBetweenPoints(a, b, flags, h.Scene, ref res);
                at = res.Position;
                return hit;
            }
            Console.WriteLine($"  {def.InGameName}:");
            // stand=x,y,z;x,y,z;... : where a hunter dropped there from 1 up settles (the floor DrawnFloor left, thread 6d511f)
            if (Arg(args, "stand") is string stand)
            {
                using CampaignHost host = Start(solo: true);
                foreach (string s in stand.Split(';', StringSplitOptions.RemoveEmptyEntries))
                {
                    float[] v = Array.ConvertAll(s.Split(','), x => float.Parse(x, System.Globalization.CultureInfo.InvariantCulture));
                    var at = new Vector3(v[0], v[1], v[2]);
                    // the floors a straight-down ray meets there (players' collision)
                    var hits = new System.Collections.Generic.List<string>();
                    Vector3 from = at.AddY(10);
                    for (int k = 0; k < 6; k++)
                    {
                        if (!Hit(host, from, at.AddY(-30), TestFlags.Players, out Vector3 h)) break;
                        hits.Add(h.Y.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture));
                        from = h.AddY(-0.05f);
                    }
                    host.PlacePlayer(at.AddY(1), Vector3.UnitZ);
                    string trace = "";
                    for (int i = 0; i < 150; i++) { host.Step(idle); if (i % 30 == 0) trace += $" {host.Player.Position.Y:0.00}"; }
                    Vector3 p = host.Player.Position;
                    Console.WriteLine($"    from {at}: floors down [{string.Join(" ", hits)}]; y{trace} -> settled at ({p.X:0.00}, {p.Y:0.00}, {p.Z:0.00})");
                }
                return;
            }
            Vector3 a, b, start, ahead;
            int roomId;
            using (CampaignHost host = Start(solo: true))
            {
                var placer = new PickupPlacement(host.Scene, host.RoomId, dir);
                Check(placer.LastError == null, "no error: " + placer.LastError);
                PlayerEntity p = host.Player;
                roomId = host.RoomId;
                start = p.Position;
                // a way along the floor with nothing in it for 4 units: the wall goes across it 2.5 out
                ahead = Vector3.Zero;
                for (int k = 0; k < 16 && ahead == Vector3.Zero; k++)
                {
                    float yaw = k * MathF.PI / 8;
                    var dirv = new Vector3(MathF.Sin(yaw), 0, MathF.Cos(yaw));
                    if (!Hit(host, start.AddY(1), start.AddY(1) + dirv * 4, TestFlags.Players, out _)
                        && placer.FloorBelow(start.AddY(0.5f) + dirv * 2.5f, 3f) is Vector3 g && MathF.Abs(g.Y - start.Y) < 0.5f) ahead = dirv;
                }
                Check(ahead != Vector3.Zero, $"an open way from the spawn {start}");
                var across = new Vector3(-ahead.Z, 0, ahead.X);
                Vector3 mid = start + ahead * 2.5f;
                a = placer.FloorBelow((mid + across * 3).AddY(1), 4) ?? mid + across * 3;
                b = placer.FloorBelow((mid - across * 3).AddY(1), 4) ?? mid - across * 3;
                Check(placer.AddWall(a, a + across * 0.2f) == null, "two marks too close: no wall");
                PlacedWallEntity? w = placer.AddWall(a, b);
                Check(w != null && placer.WallCount == 1, $"placed {a} -> {b}");
                for (int i = 0; i < 3; i++) host.Step(idle);
                Check(Hit(host, start.AddY(1), start.AddY(1) + ahead * 4, TestFlags.Players, out Vector3 at), $"a player's ray stops on it ({at}, {(at - start).Xz.Length:0.00} out)");
                Check(!Hit(host, start.AddY(1), start.AddY(1) + ahead * 4, TestFlags.Beams, out _), "a shot's ray goes through");
                Check(Hit(host, start.AddY(15), start.AddY(15) + ahead * 4, TestFlags.Players, out _), "still there 15 up");
                Check(placer.NearestWall(start + ahead * 2)?.Entity == w, "nearest wall = it: " + placer.NearestWall(start + ahead * 2)?.Label);
                // walk into it for 3 s, facing it
                var walk = new CampaignInput { SelectWeapon = BeamType.None, Move = new System.Numerics.Vector2(0, 1) };
                float best = 0;
                host.PlacePlayer(start, ahead);
                for (int i = 0; i < 180; i++)
                {
                    host.Step(walk);
                    best = MathF.Max(best, Vector3.Dot(p.Position - start, ahead));
                }
                Check(best > 1.2f && best < 2.5f, $"walking into it stops at it ({best:0.00} of 2.5 out, wall {PlacedWalls.Thickness / 2} thick each side)");
                Check(placer.Save(), "saved: " + placer.LastError);
                string text = File.ReadAllText(placer.Path!);
                Check(text.Contains("\"Walls\""), "the file holds it");
            }
            using (CampaignHost host = Start(solo: true))
            {
                var placer = new PickupPlacement(host.Scene, host.RoomId, dir);
                Check(placer.WallCount == 1, $"read back in a new solo run ({placer.WallCount})");
                Check(Hit(host, start.AddY(1), start.AddY(1) + ahead * 4, TestFlags.Players, out _), "still solid");
                PlacedWallEntity? w = null;
                foreach (EnemyInstanceEntity x in host.Scene.GetEnemyInstanceEntities()) if (x is PlacedWallEntity pw) w = pw;
                if (w != null) placer.Delete(w);
                int markers = 0;
                foreach (EntityBase x in host.Scene.Entities) if (x is PlacedWallMarker) markers++;
                Check(placer.WallCount == 0 && markers == 0, $"deleted (markers left {markers})");
                Check(!Hit(host, start.AddY(1), start.AddY(1) + ahead * 4, TestFlags.Players, out _), "not solid once deleted");
                Check(placer.Save(), "saved");
                Check(!File.ReadAllText(placer.Path!).Contains("\"Walls\""), "the file has no Walls left (an older file's shape)");
            }
            // a real match: the file's walls come in through PlacedPickups.Extra (as a shipped file's would)
            var file = new PickupPlacement.FileData { RoomId = roomId };
            file.Walls = new() { new PickupPlacement.WallSpotData { A = new[] { a.X, a.Y, a.Z }, B = new[] { b.X, b.Y, b.Z } } };
            var files = (System.Collections.Generic.Dictionary<int, PickupPlacement.FileData>)PlacedPickups.Files;
            files.TryGetValue(file.RoomId, out PickupPlacement.FileData? shipped);
            files[file.RoomId] = file;
            try
            {
                using CampaignHost host = Start(solo: false);
                int n = 0;
                foreach (EnemyInstanceEntity x in host.Scene.GetEnemyInstanceEntities()) if (x is PlacedWallEntity) n++;
                int markers = 0;
                foreach (EntityBase x in host.Scene.Entities) if (x is PlacedWallMarker) markers++;
                Check(n == 1 && markers == 0, $"in a real match: the wall, no marker ({n}, {markers})");
                Check(Hit(host, start.AddY(1), start.AddY(1) + ahead * 4, TestFlags.Players, out _), "solid in the match");
            }
            finally
            {
                if (shipped != null) files[file.RoomId] = shipped; else files.Remove(file.RoomId);
            }
            try { Directory.Delete(dir, true); } catch (IOException) { }
            Console.WriteLine(fails == 0 ? "  PASS" : $"  FAILED {fails}");
        }
    }
}
