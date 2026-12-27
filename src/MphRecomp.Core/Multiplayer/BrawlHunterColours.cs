using System;
using System.Collections.Generic;

namespace MphRecomp.Multiplayer
{
    // The HD hunters imported from Brawl (Campaign/HdTrophyBody's skins): their team and copy colours, as Prime 4 Sylux's are
    // done (BeyondSyluxColours: the shader's team tint w 7+k and two-tone copy w 9+k). A copy's body and lights colours follow
    // the same hunter's own seat palettes (2-4 MPH's, 5-8 HunterColours), so the nth Kanden reads as the same colour
    // whichever Kanden he wears. Greys stay grey. Lights: the hue his lights have on the HD body
    public static class BrawlHunterColours
    {
        // his lights' hue on the HD body (+ Luminance / Faint / Visor: how his body takes the colour, GxShader tLum / tSyl), then
        // (body, lights) for copies 2-8
        sealed record Set(float Lights, ((float R, float G, float B) Body, (float R, float G, float B) Lights)[] Copies);
        const float Luminance = 400, Faint = 800, Visor = 1200;

        static readonly Dictionary<string, Set> Sets = new(StringComparer.OrdinalIgnoreCase)
        {
            ["SSBBKanden"] = new(60 + Faint, new[] // 1 yellow and black
            {
                ((0.52f, 0.15f, 0.72f), (1f, 0.25f, 1f)), // 2 purple, magenta lights
                ((0.88f, 0.12f, 0.08f), (1f, 0.18f, 0.1f)), // 3 red
                ((0.13f, 0.22f, 0.88f), (0.15f, 0.85f, 1f)), // 4 blue, cyan
                ((0.1f, 0.58f, 0.22f), (0.25f, 1f, 0.45f)), // 5 green
                ((0.88f, 0.4f, 0.08f), (1f, 0.68f, 0.15f)), // 6 orange, amber
                ((0.58f, 0.06f, 0.3f), (1f, 0.25f, 0.5f)), // 7 wine, pink
                ((0.84f, 0.78f, 0.82f), (1f, 1f, 1f)), // 8 pale grey, white
            }),
            ["SSBBNoxus"] = new(195, new[] // 1 violet, cyan lights
            {
                ((0.42f, 0.18f, 0.54f), (1f, 0.85f, 0.2f)), // 2 dark purple, yellow
                ((0.1f, 0.38f, 0.38f), (0.1f, 1f, 0.85f)), // 3 dark teal, aqua
                ((0.5f, 0.58f, 0.6f), (1f, 0.85f, 0.9f)), // 4 grey-teal, pale pink
                ((0.62f, 0.18f, 0.26f), (1f, 0.9f, 0.2f)), // 5 maroon, yellow
                ((0.66f, 0.55f, 0.2f), (1f, 0.3f, 0.15f)), // 6 tan, red
                ((0.92f, 0.92f, 0.95f), (0.2f, 0.75f, 1f)), // 7 white, blue
                ((0.25f, 0.6f, 0.2f), (0.9f, 0.95f, 0.2f)), // 8 green, yellow
            }),
            ["SSBBTrace"] = new(330, new[] // 1 red, pink eye
            {
                ((0.2f, 0.44f, 0.48f), (1f, 0.9f, 0.2f)), // 2 teal, yellow
                ((0.62f, 0.54f, 0.08f), (0.3f, 1f, 0.85f)), // 3 gold, aqua
                ((0.36f, 0.2f, 0.88f), (1f, 0.2f, 1f)), // 4 indigo, magenta
                ((0.18f, 0.32f, 0.98f), (1f, 0.6f, 0.2f)), // 5 blue, orange
                ((0.1f, 0.62f, 0.2f), (0.9f, 0.3f, 0.9f)), // 6 green, purple
                ((0.86f, 0.83f, 0.89f), (0.2f, 0.75f, 1f)), // 7 white, cyan
                ((0.2f, 0.19f, 0.25f), (1f, 0.85f, 0.15f)), // 8 black, yellow
            }),
            ["SSBBWeavel"] = new(30 + Visor, new[] // 1 olive, amber visor
            {
                ((0.8f, 0.14f, 0.16f), (1f, 0.75f, 0.15f)), // 2 red, amber
                ((0.15f, 0.36f, 0.88f), (1f, 0.45f, 0.1f)), // 3 blue, orange
                ((0.8f, 0.72f, 0.08f), (0.1f, 1f, 1f)), // 4 yellow, cyan
                ((0.94f, 0.92f, 0.84f), (1f, 0.4f, 0.05f)), // 5 ivory, orange
                ((0.44f, 0.13f, 0.82f), (1f, 0.8f, 0.1f)), // 6 purple, gold
                ((0.1f, 0.78f, 0.66f), (1f, 0.1f, 0.6f)), // 7 teal, pink
                ((0.26f, 0.25f, 0.17f), (0.1f, 1f, 1f)), // 8 dark olive, cyan
            }),
            ["SSBBSylux"] = new(120, new[] // 1 blue, green lights
            {
                ((0.13f, 0.44f, 0.17f), (1f, 1f, 0.1f)), // 2 green, yellow
                ((0.5f, 0.18f, 0.62f), (1f, 0.1f, 1f)), // 3 purple, magenta
                ((0.17f, 0.15f, 0.24f), (0.1f, 1f, 1f)), // 4 near black, cyan
                ((0.88f, 0.26f, 0.36f), (1f, 0.08f, 0.08f)), // 5 rose, red
                ((0.35f, 0.42f, 0.88f), (0.92f, 1f, 0.92f)), // 6 blue, white
                ((0.92f, 0.5f, 0.24f), (1f, 0.52f, 0.08f)), // 7 orange
                ((0.35f, 0.42f, 0.88f), (0.08f, 0.18f, 1f)), // 8 blue, deep blue
            }),
            ["SSBBSpire"] = new(200 + Luminance, new[] // 1 orange-yellow crystals
            {
                ((0.14f, 0.7f, 0.16f), (0.14f, 0.7f, 0.16f)), // 2 green
                ((0.74f, 0.42f, 0.76f), (0.74f, 0.42f, 0.76f)), // 3 mauve
                ((0.17f, 0.64f, 0.75f), (0.17f, 0.64f, 0.75f)), // 4 teal
                ((0.95f, 0.05f, 0.04f), (0.95f, 0.05f, 0.04f)), // 5 red
                ((0.05f, 0.3f, 0.95f), (0.05f, 0.3f, 0.95f)), // 6 blue
                ((0.52f, 0.05f, 0.9f), (0.52f, 0.05f, 0.9f)), // 7 purple
                ((0.82f, 0.92f, 0.97f), (0.82f, 0.92f, 0.97f)), // 8 ice white
            }),
        };

        public static bool Is(string? skin) => skin != null && Sets.ContainsKey(skin);

        static int? CopyOf(LookAlikes.Variant v) => v switch
        {
            LookAlikes.Variant.Second => 0, LookAlikes.Variant.Third => 1, LookAlikes.Variant.Fourth => 2, LookAlikes.Variant.Fifth => 3,
            LookAlikes.Variant.Sixth => 4, LookAlikes.Variant.Seventh => 5, LookAlikes.Variant.Eighth => 6, _ => null,
        };

        // uTint for a variant; null = drawn as imported (the 1st)
        public static (float R, float G, float B, float W)? Tint(string skin, LookAlikes.Variant v)
        {
            if (!Sets.TryGetValue(skin, out Set? s)) return null;
            if (LookAlikes.IsTeam(v))
            {
                var c = LookAlikes.TeamColor(v);
                float k = v == LookAlikes.Variant.OrangeTeam ? 1.8f : 1f;
                return (c.R * k, c.G * k, c.B * k, 7.9f);
            }
            if (CopyOf(v) is not int n) return null;
            var b = s.Copies[n].Body;
            return (b.R, b.G, b.B, 9.9f);
        }

        // uTint2: a copy's lights colour, and in w the lights' hue + 1 (the shader's flag that greys stay grey, teams too)
        public static (float R, float G, float B, float W) Lights(string skin, LookAlikes.Variant v)
        {
            if (Tint(skin, v) == null) return default;
            Set s = Sets[skin];
            var l = CopyOf(v) is int n ? s.Copies[n].Lights : (0f, 0f, 0f);
            return (l.Item1, l.Item2, l.Item3, s.Lights + 1);
        }
    }
}
