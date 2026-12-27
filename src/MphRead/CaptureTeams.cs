using System;
using System.Collections.Generic;
using MphRead.Hud;

namespace MphRead
{
    // recomp: Capture's two teams can be any two of the four colours (owner 2026-12-23: "can we keep a two team limit but
    // change the octalith color depending on the teams"). An arena's octoliths, bases and team spawns belong to side 0 or 1
    // (vanilla orange / green); PlayerEntity.TeamIndex is the colour (0 orange, 1 green, 2 blue, 3 pink). The match's lower
    // colour plays side 0, the higher side 1, so orange v green is exactly vanilla's. MatchStart sets it before the room
    // loads (its entities are made before GameState.Setup).
    public static class CaptureTeams
    {
        public static int Low { get; private set; } = 0;
        public static int High { get; private set; } = 1;

        // the two colours a match plays with; fewer than two used (a solo run, seats not on a team yet): vanilla's pair
        // where it fits, else orange beside the one used
        public static (int Low, int High) Pair(IEnumerable<int> teams)
        {
            int a = -1, b = -1;
            foreach (int t in teams)
            {
                if (t < 0 || t == a || t == b) continue;
                if (a < 0) a = t;
                else if (b < 0) b = t;
            }
            if (a < 0) return (0, 1);
            if (b < 0) b = a == 0 ? 1 : 0;
            return (Math.Min(a, b), Math.Max(a, b));
        }

        public static void Set(IEnumerable<int>? teams) => (Low, High) = teams == null ? (0, 1) : Pair(teams);

        // a side's team (the arena data's TeamId), and a team's side
        public static int Of(int side) => side == 0 ? Low : High;
        public static int SideOf(int team) => team == High ? 1 : 0;
        public static int Other(int team) => team == Low ? High : Low;

        // the octolith HUD sprites (radar_octolithLARGE / SMALL): frame 3 orange, 4 green; blue and pink are the orange frame
        // in the 2nd / 3rd palette of HudPalettes
        public static int HudFrame(int team) => team == 1 ? 4 : 3;
        public static int HudPalette(int team) => team is 2 or 3 ? team - 1 : 0; // (nobody = 4 or up: the sheet's own)

        // the node HUD sprite (rad_NodesOG, teams only): frame 2 orange, 4 green; blue and pink as above (owner 2026-12-23
        // "Fix the icons": they were drawn green)
        public static int NodeFrame(int team) => team == 1 ? 4 : 2;

        // the sprite's palette, then a blue and a pink copy: its colours turned to HunterColours' team hues, greys kept
        public static IReadOnlyList<ColorRgba> HudPalettes(IReadOnlyList<ColorRgba> source)
        {
            var list = new List<ColorRgba>(48);
            foreach (float hue in new[] { -1f, 220f, 320f })
            {
                for (int i = 0; i < 16; i++)
                {
                    ColorRgba c = i < source.Count ? source[i] : new ColorRgba();
                    list.Add(hue < 0 ? c : Turned(c, hue));
                }
            }
            return list;
        }

        private static ColorRgba Turned(ColorRgba c, float hue)
        {
            float max = Math.Max(c.Red, Math.Max(c.Green, c.Blue)), min = Math.Min(c.Red, Math.Min(c.Green, c.Blue));
            if (max <= 0 || (max - min) / max < 0.2f) return c;
            byte Channel(float n)
            {
                float k = (n + hue / 60f) % 6;
                return (byte)MathF.Round(max - (max - min) * Math.Clamp(Math.Min(k, 4 - k), 0, 1));
            }
            return new ColorRgba(Channel(5), Channel(3), Channel(1), c.Alpha);
        }
    }
}
