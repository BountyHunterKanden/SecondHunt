using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using MphRecomp.Frontend;
using OpenTK.Mathematics;

namespace MphRead
{
    // -menushotstest [menu_shots.json] (no ROM): the menus' arena backdrop shots baked into MenuBackdropShots (owner
    // 2026-11-30: "i have completed all picks for the map backgrounds").
    //   COVERAGE: every retail arena (rooms 93-119) and every imported arena definition has a built-in shot
    //   MATCH (with a file, e.g. one pulled from the Odin): each of its shots is the built-in one, camera and depth of
    //          field, with no device file loaded
    //   FILE WINS: a device menu_shots.json still overrides the built-in camera and depth of field
    internal static class MenuShotsTest
    {
        private static int s_fails;

        private static void Check(string what, bool ok)
        {
            Console.WriteLine($"{(ok ? "PASS" : "FAIL")}  {what}");
            if (!ok) s_fails++;
        }

        private static readonly IReadOnlyList<(Vector3, Vector3)> NoSpawns = Array.Empty<(Vector3, Vector3)>();

        public static void Run(string[] args)
        {
            MenuBackdropShots.LoadPicked(null);
            var retail = Metadata.RoomList.Where(r => r.Multiplayer && !r.FirstHunt
                && r.Id >= MphRecomp.Multiplayer.MatchArenas.FirstId && r.Id <= MphRecomp.Multiplayer.MatchArenas.LastId)
                .Select(r => r.Name).ToList();
            var imported = MphRecomp.Arenas.EchoesArena.All.Select(d => d.Room).ToList();
            var missing = retail.Concat(imported).Where(a => !MenuBackdropShots.HasShot(a)).ToList();
            Check($"{retail.Count} retail + {imported.Count} imported arenas all have a built-in shot"
                + (missing.Count > 0 ? $" (missing: {string.Join(", ", missing)})" : ""), missing.Count == 0);

            if (args.Length >= 2 && File.Exists(args[1]) && JsonNode.Parse(File.ReadAllText(args[1])) is JsonObject all)
            {
                int same = 0;
                foreach (var kv in all)
                {
                    var o = (JsonObject)kv.Value!;
                    Vector3 V(string k) => new((float)o[k]![0]!, (float)o[k]![1]!, (float)o[k]![2]!);
                    float F(string k, float d) => o[k] is JsonValue v ? (float)v : d;
                    var cam = MenuBackdropShots.For(kv.Key, NoSpawns, new Random(0));
                    var dof = MenuBackdropShots.DofFor(kv.Key);
                    float blur = F("blur", 0);
                    bool camOk = cam == (V("eye"), V("target"), F("fov", MenuBackdropShots.Fov));
                    bool dofOk = blur > 0
                        ? dof == (F("focus", MenuBackdropShots.DefaultFocus), blur, F("range", 0))
                        : dof.Blur == 0;
                    bool byCam = MenuBackdropShots.DofFor(cam) == dof;
                    if (camOk && dofOk && byCam) same++;
                    else Check($"{kv.Key}: camera {camOk}, depth of field {dofOk} ({dof}), found by camera {byCam}", false);
                }
                Check($"{same}/{all.Count} shots in {Path.GetFileName(args[1])} match the built-in ones", same == all.Count);
            }

            // a device file still wins
            string dir = Path.Combine(Path.GetTempPath(), "mph_menushotstest");
            Directory.CreateDirectory(dir);
            File.Delete(Path.Combine(dir, MenuBackdropShots.FileName));
            var mine = (new Vector3(1, 2, 3), new Vector3(4, 5, 6), 70f);
            MenuBackdropShots.SavePicked(dir, "MP1 SANCTORUS", mine.Item1, mine.Item2, mine.Item3);
            MenuBackdropShots.LoadPicked(dir);
            Check("a device shot overrides the built-in camera", MenuBackdropShots.For("MP1 SANCTORUS", NoSpawns, new Random(0)) == mine);
            Check("a device shot with no blur has none (built-in blur not used)", MenuBackdropShots.DofFor("MP1 SANCTORUS").Blur == 0
                && MenuBackdropShots.DofFor(mine).Blur == 0);
            Check("other arenas keep their built-in depth of field", MenuBackdropShots.DofFor("MP2 HARVESTER").Blur > 0);
            Directory.Delete(dir, true);
            MenuBackdropShots.LoadPicked(null);

            Console.WriteLine(s_fails == 0 ? "MENUSHOTS PASS" : $"MENUSHOTS FAIL ({s_fails})");
            if (s_fails > 0) Environment.Exit(1);
        }
    }
}
