using System;
using System.Globalization;
using MphRead;
using MphRecomp.Campaign;
using MphRecomp.Render;
using OpenTK.Mathematics;

// The room's own light and fog on the bodies drawn here (CampaignRetroBody, CampaignSuit), owner 2026-12-24: "the actual
// lighting from the game hits them and they look like they belong in the game more". Their materials keep the look their
// own games give them (the fixed viewer light); GunPrograms.Room then multiplies each pixel by the two lights MphRead lights
// that player with (PlayerEntity.HostLights: the room's, eased towards the light volumes it walks through) and puts the
// room's fog over it. What glows by itself keeps its brightness. Off (every uniform 0) wherever no player is being drawn:
// menus, pictures, the animation viewer.
static class BodyRoomLight
{
    // MPH_ROOMLIGHT (dev): 0 = off (the look before), or "gain,ambient,diffuse,floor,colour"
    static float[] s_k = Knobs(Environment.GetEnvironmentVariable("MPH_ROOMLIGHT"));

    // the same as a match's dev launch arg (roomlight 0: ON / OFF frame cost on a device); none: as built
    public static void Dev(string? knobs)
    {
        if (knobs != null) s_k = Knobs(knobs);
    }

    static float[] Knobs(string? knobs)
    {
        float[] k = { 1.0f, 0.5f, 0.85f, 0.45f, 0.85f };
        string[]? v = knobs?.Split(',');
        for (int i = 0; v != null && i < v.Length && i < k.Length; i++)
        {
            if (float.TryParse(v[i], NumberStyles.Float, CultureInfo.InvariantCulture, out float f)) k[i] = f;
        }
        return k;
    }

    static bool _on;
    static Vector3 _amb, _d0, _c0, _d1, _c1;
    static bool _fogOn;
    static Vector3 _fog;
    static float _fogNear, _fogFar;

    static float Luma(Vector3 c) => c.X * 0.299f + c.Y * 0.587f + c.Z * 0.114f;

    // the next bodies' light: a player's own (its lights) in this scene
    public static void Set(Scene scene, LightInfo l)
    {
        _on = s_k[0] > 0;
        if (!_on) return;
        (_d0, _d1) = (l.Light1Vector, l.Light2Vector);
        Vector3 c0 = Colour(l.Light1Color), c1 = Colour(l.Light2Color);
        (_c0, _c1) = (c0 * (s_k[0] * s_k[2]), c1 * (s_k[0] * s_k[2]));
        _amb = (c0 + c1) * (s_k[0] * s_k[1]);
        // a dark room's body stays readable: its ambient no darker than the floor, in the room's colour
        float have = Luma(_amb);
        if (have < s_k[3]) _amb = have > 0.02f ? _amb * (s_k[3] / have) : new Vector3(s_k[3]);
        _fogOn = scene.FogEnabled && scene.FogMax > scene.FogMin;
        _fog = scene.FogColor.Xyz;
        (_fogNear, _fogFar) = (scene.FogMin, scene.FogMax);
    }

    // a light's colour, a little nearer grey: MPH's saturated lights on its low-colour textures, not on these
    static Vector3 Colour(Vector3 c) => Vector3.Lerp(new Vector3(Luma(c)), c, s_k[4]);

    public static void Clear() => _on = false;

    // a program's uniforms (Use), then each material's way of taking them (Material; plain: the damage flash, unlit)
    public static void Use(UniformNames u, int prog)
    {
        GLES30.GlUniform4f(u.Get(prog, "uRoomAmb"), _amb.X, _amb.Y, _amb.Z, _on ? 1 : 0);
        if (!_on) return;
        GLES30.GlUniform3f(u.Get(prog, "uRoomD0"), _d0.X, _d0.Y, _d0.Z);
        GLES30.GlUniform3f(u.Get(prog, "uRoomC0"), _c0.X, _c0.Y, _c0.Z);
        GLES30.GlUniform3f(u.Get(prog, "uRoomD1"), _d1.X, _d1.Y, _d1.Z);
        GLES30.GlUniform3f(u.Get(prog, "uRoomC1"), _c1.X, _c1.Y, _c1.Z);
        GLES30.GlUniform3f(u.Get(prog, "uRoomFogCol"), _fog.X, _fog.Y, _fog.Z);
        GLES30.GlUniform3f(u.Get(prog, "uRoomFog"), _fogNear, _fogFar, _fogOn ? 1 : 0);
    }

    public static void Material(UniformNames u, int prog, GxShader.Params p, bool plain)
    {
        if (!_on) return;
        (bool lit, int fog) = GunPrograms.RoomMode(p);
        GLES30.GlUniform2f(u.Get(prog, "uRoomMode"), lit && !plain ? 1 : 0, fog);
    }
}
