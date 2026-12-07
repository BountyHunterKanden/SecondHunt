using System;
using MphRecomp.Arenas.Editor;
using OpenTK.Mathematics;

namespace MphRead
{
    // -mmsurvey socket: E7b wall sockets (BlockWorld.FindSocket / Carve) on made-up walls: fits on either face and along
    // either axis with the right depth, spot and facing; the carve empties just the opening; each refusal gives its reason
    internal static class MapSocketTest
    {
        const int Floor = 104, Face = 200;

        // a floor, and a wall across X at x = Face.. (thick steps), z from z0 to z1, tall steps high
        static BlockWorld Wall(int thick, int tall = 48, int z0 = 150, int z1 = 250, bool floor = true, bool alongZ = false)
        {
            var w = new BlockWorld();
            if (floor) w.FillArea(new Vector3i(100, Floor - 4, 100), new Vector3i(300, Floor - 1, 300), 1, true);
            Vector3i min = new Vector3i(Face, Floor, z0), max = new Vector3i(Face + thick - 1, Floor + tall - 1, z1);
            if (alongZ)
            {
                min = new Vector3i(z0, Floor, Face);
                max = new Vector3i(z1, Floor + tall - 1, Face + thick - 1);
            }
            w.FillArea(min, max, 1, true);
            return w;
        }

        static Vector3 Hit(float x, float y, float z) => BlockWorld.ToWorld(new Vector3(x, y, z));

        public static void Run()
        {
            int fails = 0;
            void Check(bool ok, string what)
            {
                Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what);
                if (!ok) fails++;
            }
            bool Solid(BlockWorld w, int x, int y, int z) => w.LeafAt(new Vector3i(x, y, z)).Leaf.Solid;
            const float W = 4.5f, H = 3.5f;   // an Alimbic door's gap: 18 x 14 steps

            // 1 unit thick, aimed from -X
            BlockWorld w1 = Wall(4);
            BlockWorld.Socket k = w1.FindSocket(Hit(Face, 110.5f, 200), 0, 0, W, H);
            Check(k.Refused == null, "a door fits a 1-unit wall: " + (k.Refused ?? "fits"));
            Check(MathF.Abs(k.Depth - 1) < 0.01f, $"its depth is the wall's: {k.Depth}");
            Check(k.Min == new Vector3i(Face, Floor, 191) && k.Max == new Vector3i(Face + 3, Floor + 13, 208), $"the opening's cells: {k.Min} .. {k.Max}");
            Vector3 spot = BlockWorld.ToWorld(new Vector3(Face + 2, Floor, 200));
            Check((k.Bottom - spot).Length < 0.01f, $"it stands on the floor, half way through: {k.Bottom} (want {spot})");
            Check(k.Normal == new Vector3(-1, 0, 0) && MathF.Abs(k.Yaw - 3 * MathF.PI / 2) < 0.001f, $"faces the aimer: normal {k.Normal}, yaw {k.Yaw:0.###}");
            long v0 = w1.Version;
            Check(w1.Carve(k), "carves");
            Check(w1.Version != v0, "the carve bumps the world's version");
            bool open = true;
            for (int x = Face; x < Face + 4; x++)
            {
                for (int y = Floor; y < Floor + 14; y++)
                {
                    for (int z = 191; z <= 208; z++) open &= !Solid(w1, x, y, z);
                }
            }
            Check(open, "the opening is empty all the way through");
            Check(Solid(w1, Face, Floor + 14, 200) && Solid(w1, Face, Floor, 190) && Solid(w1, Face, Floor, 209) && Solid(w1, Face, Floor - 1, 200),
                "the wall above and beside it and the floor stay");
            Check(w1.FindSocket(Hit(Face, 110.5f, 200), 0, 0, W, H).Refused is string again, "the same spot again is refused (the opening is there)");

            // from the other face (+X)
            BlockWorld w2 = Wall(4);
            k = w2.FindSocket(Hit(Face + 4, 110.5f, 200), 0, 1, W, H);
            Check(k.Refused == null && k.Min.X == Face && k.Max.X == Face + 3 && MathF.Abs(k.Yaw - MathF.PI / 2) < 0.001f,
                $"from the other face: {k.Refused ?? "fits"}, x {k.Min.X}..{k.Max.X}, yaw {k.Yaw:0.###}");

            // along Z, aimed from +Z
            BlockWorld w3 = Wall(8, alongZ: true);
            k = w3.FindSocket(Hit(200, 110.5f, Face + 8), 2, 1, W, H);
            Check(k.Refused == null && MathF.Abs(k.Depth - 2) < 0.01f && MathF.Abs(k.Yaw - MathF.PI) < 0.001f && k.Normal == new Vector3(0, 0, 1),
                $"a 2-unit wall along Z: {k.Refused ?? "fits"}, depth {k.Depth}, yaw {k.Yaw:0.###}");
            Check(w3.Carve(k) && !Solid(w3, 200, Floor, Face) && !Solid(w3, 200, Floor, Face + 7), "carves through it");

            // a morph ball gap and a field fit too
            Check(Wall(4).FindSocket(Hit(Face, 104.5f, 200), 0, 0, 1.5f, 2).Refused == null, "a morph door fits");
            Check(Wall(4).FindSocket(Hit(Face, 104.5f, 200), 0, 0, 4, 4).Refused == null, "a force field fits");

            // refusals
            void Refused(BlockWorld w, Vector3 hit, int a, int s, float width, float height, string want, string what)
            {
                string? why = w.FindSocket(hit, a, s, width, height).Refused;
                Check(why != null && why.Contains(want), $"{what}: {why ?? "(it fitted)"}");
            }
            Refused(Wall(4), Hit(Face, 110.5f, 200), 1, 1, W, H, "aim at a wall", "a floor aim");
            Refused(Wall(20), Hit(Face, 110.5f, 200), 0, 0, W, H, "too thick", "a 5-unit wall");
            Refused(Wall(4, tall: 8), Hit(Face, 106.5f, 200), 0, 0, W, H, "only 2 tall", "a 2-unit-tall wall");
            Refused(Wall(4, z0: 195, z1: 205), Hit(Face, 110.5f, 200), 0, 0, W, H, "not enough wall", "a 2.75-unit-wide wall");
            Refused(Wall(4, floor: false), Hit(Face, 110.5f, 200), 0, 0, W, H, "no floor", "no floor");
            BlockWorld holed = Wall(4);
            holed.SetSolid(new Vector3i(Face, Floor + 5, 202), 1, false);
            Refused(holed, Hit(Face, 110.5f, 200), 0, 0, W, H, "hole", "a hole in the opening");
            BlockWorld blocked = Wall(4);
            blocked.FillArea(new Vector3i(Face + 4, Floor, 195), new Vector3i(Face + 20, Floor + 20, 205), 1, true);
            Refused(blocked, Hit(Face, 110.5f, 200), 0, 0, W, H, "too thick", "a block right behind (one 6.25-unit solid)");
            BlockWorld front = Wall(4);
            front.FillArea(new Vector3i(Face - 3, Floor + 6, 198), new Vector3i(Face - 1, Floor + 8, 202), 1, true);
            Refused(front, Hit(Face, 110.5f, 200), 0, 0, W, H, "room in front", "a block in front");
            BlockWorld behind = Wall(4);
            behind.FillArea(new Vector3i(Face + 6, Floor, 100), new Vector3i(Face + 30, Floor + 40, 300), 1, true);
            k = behind.FindSocket(Hit(Face, 110.5f, 200), 0, 0, W, H);
            Check(k.Refused == null && MathF.Abs(k.Depth - 1) < 0.01f, $"a gap behind, then more wall: it cuts the first wall only ({k.Refused ?? "fits"}, depth {k.Depth})");

            // windows (owner 2026-11-26): the glass pane's opening sits round the aim, needs no floor, and a thick wall alerts
            const float PW = 5.75f, PH = 4.5f;   // the Weapons Complex pane's opening (5.9 x 4.7 cut to whole steps inside it)
            BlockWorld ww = Wall(16, floor: false);
            k = ww.FindSocket(Hit(Face, Floor + 24, 200), 0, 0, PW, PH, window: true);
            Check(k.Refused == null && k.Min.Y == Floor + 15 && k.Max.Y == Floor + 32, $"a window fits a 4-unit wall with no floor, round the aim: {k.Refused ?? "fits"}, y {k.Min.Y}..{k.Max.Y}");
            Check(MathF.Abs(k.Depth - 4) < 0.01f && ww.Carve(k) && !Solid(ww, Face + 15, Floor + 24, 200) && Solid(ww, Face, Floor + 14, 200) && Solid(ww, Face, Floor + 33, 200),
                "it cuts through 4 units and leaves the wall below and above");
            string? thick = Wall(20, floor: false).FindSocket(Hit(Face, Floor + 24, 200), 0, 0, PW, PH, window: true).Refused;
            Check(thick != null && thick.Contains("too thick for a window"), $"a 5-unit wall alerts: {thick ?? "(it fitted)"}");
            string? low = Wall(16, tall: 12, floor: false).FindSocket(Hit(Face, Floor + 6, 200), 0, 0, PW, PH, window: true).Refused;
            Check(low != null, $"a wall shorter than the pane is refused: {low ?? "(it fitted)"}");
            // the G glass window reaches 8 cells: a deeper wall alerts instead of leaving wall behind the glass
            Check(Wall(8).WindowTooThick(new Vector3i(Face, Floor + 8, 200), 1, 0, 0, 2, 2) == 0, "G window: a 2-unit wall at grid 0.25 fits (8 cells)");
            Check(Wall(9).WindowTooThick(new Vector3i(Face, Floor + 8, 200), 1, 0, 0, 2, 2) == 4, "G window: a 9-cell wall is too thick in all 4 columns");
            Check(Wall(9).WindowTooThick(new Vector3i(Face + 8, Floor + 8, 200), 1, 0, 1, 2, 2) == 4, "G window: the same from the other face");

            Console.WriteLine(fails == 0 ? "wall sockets: all pass" : $"wall sockets: {fails} FAIL");
            Environment.ExitCode = fails == 0 ? 0 : 1;
        }
    }
}
