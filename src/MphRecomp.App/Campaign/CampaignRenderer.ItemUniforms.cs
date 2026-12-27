using System;
using System.Collections.Generic;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// Dev switches for perf ON/OFF checks (12-11 Gyro perf review): launch arg `perfoff a,b` (MatchReplayBench.ConfigureBench)
// or env MPH_PERFOFF=a,b on PC turns the named saving off for the run. Names: itemcache (the uniform cache below),
// gxdepth (the arena's depth-only rebuild program, CampaignArena.cs), holiday (HOLIDAY MODE's snow off for this run, to
// measure as a player with it off), skipdraw (a frame's earlier sim steps build their draw list again). Nothing here is a setting; with no names given every saving is on.
internal static class PerfOff
{
    static HashSet<string> s_names = Parse(Environment.GetEnvironmentVariable("MPH_PERFOFF"));
    static HashSet<string> Parse(string? csv) => new((csv ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries
        | StringSplitOptions.TrimEntries), StringComparer.OrdinalIgnoreCase);
    public static void Set(string? csv)
    {
        if (string.IsNullOrEmpty(csv)) return;
        s_names = Parse(csv);
        ItemCache = !s_names.Contains("itemcache");
        GxDepth = !s_names.Contains("gxdepth");
        Holiday = !s_names.Contains("holiday");
        PropStamp = !s_names.Contains("propstamp");
        SnowFast = !s_names.Contains("snowfast");
        SnowGpu = !s_names.Contains("snowgpu");
        SkipStatics = s_names.Contains("skipstatics");
        SkipNonFast = s_names.Contains("skipnonfast");
        SkipPropColour = s_names.Contains("skipprops");
        PropFast = !s_names.Contains("propfast");
        SkipDraw = !s_names.Contains("skipdraw");
        foreach (string n in s_names) if (n.StartsWith("hold", StringComparison.OrdinalIgnoreCase) && int.TryParse(n.AsSpan(4), out int ms)) HoldMs = ms;
        Log.Info("MPHPerf", $"perfoff: {string.Join(",", s_names)}");
    }
    public static bool ItemCache = !s_names.Contains("itemcache");
    // (skipdraw: a frame's earlier sim steps build no draw list, CampaignRenderer.SkipDraw.cs, 12-11)
    public static bool SkipDraw = !s_names.Contains("skipdraw");
    // (hold<ms>, dev measuring only: each frame held that long, untimed, so a fast device runs a slow GPU's 2+ steps a frame)
    public static int HoldMs;
    public static bool GxDepth = !s_names.Contains("gxdepth");
    public static bool Holiday = !s_names.Contains("holiday");
    // (propstamp: an arena prop's uniforms sent once per prop and program, CampaignArena.cs DrawProps)
    public static bool PropStamp = !s_names.Contains("propstamp");
    // (snowfast: the falling snow's flake loops, CampaignRenderer.SnowFast.cs)
    public static bool SnowFast = !s_names.Contains("snowfast");
    // (snowgpu: the falling snow's flakes in a vertex shader, CampaignRenderer.SnowGpu.cs; off = the CPU loops above)
    public static bool SnowGpu = !s_names.Contains("snowgpu");
    // dev measuring only (12-11 arena draw ideas): what a part of the arena costs, by leaving it out (skipstatics:
    // the arena's static actor models; skipnonfast: the opaque world batches off the lightmap fast path; skipprops: the
    // props' opaque colour pass). The picture is wrong with a skip on; nothing here is a setting. (Trials measured and
    // dropped on the Odin: props front to back, props' depth before the world's colour, the non-fast batches in the
    // depth pre-pass: no GPU gain at 4K)
    public static bool SkipStatics = s_names.Contains("skipstatics");
    public static bool SkipNonFast = s_names.Contains("skipnonfast");
    public static bool SkipPropColour = s_names.Contains("skipprops");
    // (propfast: an arena prop's per-draw setup cut, CampaignArena.cs DrawProps: a still static (identity model) on the
    // frame's view x projection, a prop with nothing for this call skipped before any math, a material's uniforms not sent
    // again to a program that last drew the same material; off = every prop set up as before)
    public static bool PropFast = !s_names.Contains("propfast");
}

// DrawItem's uniforms, sent only when they change (12-11, Main Gyro Chamber on a Redmi 15): a match draws ~200 pickups,
// jump pads and effects up to three times a frame, and each draw looked up ~22 uniform names in a dictionary and made
// ~20 glUniform calls whose values almost never differ from the item before (the room's two lights, the material, the
// billboard matrix, the override switches). The locations are plain fields now, and each value is compared with the one
// this program last got. Only DrawItem sets these uniforms on the scene program (grep "u_matAlpha" etc.), so the copies
// stay true; they're dropped at the start of every frame and whenever the program is remade, so a second renderer on
// the same program (the menus' arena backdrop) can't leave them stale. u_bones with a matrix stack is always sent.
internal sealed partial class CampaignRenderer
{
    int _icProgram = -1;
    int _icLight0Dir, _icLight0Color, _icLight1Dir, _icLight1Color, _icBones, _icBillboard, _icLit, _icDiffuse, _icAmbient,
        _icSpecular, _icEmission, _icAlpha, _icPolyMode, _icTexgen, _icTexMatrix, _icTextured, _icColorOn, _icColor,
        _icPaletteOn, _icPalette;
    static readonly Vector3 IcNone3 = new(float.NaN);
    static readonly Vector4 IcNone4 = new(float.NaN);
    Vector3 _cLight0Dir, _cLight0Color, _cLight1Dir, _cLight1Color, _cDiffuse, _cAmbient, _cSpecular, _cEmission;
    Vector4 _cColor, _cPalette;
    Matrix4 _cBones, _cBillboard, _cTexMatrix;
    bool _cBonesSet, _cBillboardSet, _cTexMatrixSet;
    int _cLit, _cPolyMode, _cTexgen, _cTextured, _cColorOn, _cPaletteOn;
    float _cAlpha;

    // forget what the program holds: the next DrawItem sends everything
    void ItemUniformsReset()
    {
        if (_icProgram != _program)
        {
            _icProgram = _program;
            _icLight0Dir = U("u_light0Dir"); _icLight0Color = U("u_light0Color");
            _icLight1Dir = U("u_light1Dir"); _icLight1Color = U("u_light1Color");
            _icBones = U("u_bones"); _icBillboard = U("u_billboard"); _icLit = U("u_lit");
            _icDiffuse = U("u_matDiffuse"); _icAmbient = U("u_matAmbient"); _icSpecular = U("u_matSpecular");
            _icEmission = U("u_matEmission"); _icAlpha = U("u_matAlpha"); _icPolyMode = U("u_polyMode");
            _icTexgen = U("u_texgen"); _icTexMatrix = U("u_texMatrix"); _icTextured = U("u_textured");
            _icColorOn = U("u_colorOverrideOn"); _icColor = U("u_colorOverride");
            _icPaletteOn = U("u_paletteOverrideOn"); _icPalette = U("u_paletteOverride");
        }
        _cLight0Dir = _cLight0Color = _cLight1Dir = _cLight1Color = _cDiffuse = _cAmbient = _cSpecular = _cEmission = IcNone3;
        _cColor = _cPalette = IcNone4;
        _cBonesSet = _cBillboardSet = _cTexMatrixSet = false;
        _cLit = _cPolyMode = _cTexgen = _cTextured = _cColorOn = _cPaletteOn = int.MinValue;
        _cAlpha = float.NaN;
    }

    // (a NaN copy never equals, so the first value after a reset is always sent)
    static void Ic3(int loc, ref Vector3 have, Vector3 v)
    {
        if (have.X == v.X && have.Y == v.Y && have.Z == v.Z) return;
        have = v;
        GlNative.Uniform3f(loc, v.X, v.Y, v.Z);
    }

    static void Ic4(int loc, ref Vector4 have, Vector4 v)
    {
        if (have.X == v.X && have.Y == v.Y && have.Z == v.Z && have.W == v.W) return;
        have = v;
        GlNative.Uniform4f(loc, v.X, v.Y, v.Z, v.W);
    }

    static void Ic1i(int loc, ref int have, int v)
    {
        if (have == v) return;
        have = v;
        GlNative.Uniform1i(loc, v);
    }

    void IcMatrix(int loc, ref Matrix4 have, ref bool set, in Matrix4 m)
    {
        if (set && have.Row0 == m.Row0 && have.Row1 == m.Row1 && have.Row2 == m.Row2 && have.Row3 == m.Row3) return;
        have = m;
        set = true;
        SetMatrix(loc, m);
    }
}
