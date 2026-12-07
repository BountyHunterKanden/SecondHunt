using MphRecomp.App.Gl;

namespace MphRecomp.App;

// TEXTURE FILTER (VISUALS > GRAPHICS; RecompSettings.SmoothTextures; GitHub issue #21, 2026-12-03; every build since
// 0.6.0-beta, owner passed Beta 6 walk #15 on 2026-12-06): the DS models' textures sampled nearest (the DS's own pixels,
// the default) or bilinear. The HD imports (Prime/Echoes arenas, suits, guns) set their own filtering and aren't touched.
// The HUD and the menus stay sharp (HUD FILTER removed, owner 2026-12-06 "i dont like smooth hud lets get rid of that";
// SMOOTH MENUS removed 2026-10-26).
// How: the world's draw items bind their own nine sampler objects (_itemSamplers, one per wrap pair, the same wraps as
// _samplers), whose filter follows TEXTURE FILTER; the HUD, the pause map's DS layers and the custom reticle keep
// _samplers (always nearest). A change is applied on the GL thread at the next draw item: one compare a call, sampler
// parameters set only when the setting changed (no GL query, no per-frame state change).
// The hooks: CampaignRenderer.cs DrawItem (ItemSampler in place of _samplers[...]), CampaignView.cs ViewGlReset
// (TextureFilterGlReset), CampaignRenderScale.cs LoadRenderScale (LoadTextureFilters: live after the pause menu).
// Alpha ramps stay pixel (owner 12-06, Celestial Gateway door): a DS A3I5/A5I3 texture (alpha between clear and
// solid; MPH's other formats are only clear or solid) is a glow ramp, and MPH leans on its exact rows: the door shield's
// middle samples v = 1.0 on its 8x32 ramp, which wraps to the clear row 0; bilinear blends the solid row 31 in, a flat
// half-clear sheet over the door. Those textures bind _itemPixelSamplers (always nearest); smoothing an 8x32 ramp gains nothing.
internal sealed partial class CampaignRenderer
{
    readonly int[] _itemSamplers = new int[9]; // [xRepeat * 3 + yRepeat], made on first use after a GL reset
    readonly int[] _itemPixelSamplers = new int[9]; // the same wraps, always nearest: alpha-ramp textures
    bool _boundRamp; // BindTexture (unit 0): the bound texture is an alpha ramp
    volatile bool _smoothTextures; // the setting's value, set wherever it loads
    int _tfApplied = -1; // 1 textures smooth, 0 pixel, as last set on the samplers; -1 = not yet

    // LoadRenderScale (ReloadAimFromSettings): at launch and after the pause menu
    void LoadTextureFilters(MphRecomp.Config.RecompSettings s) => _smoothTextures = s.SmoothTextures;

    // dev launch arg texturefilter 0|1 (ON/OFF measurements): this run's filter, the file untouched; -1 = none. A public
    // build ignores it (its row is the switch there)
    static int s_texFilterArg = -1;

    // ConfigureRenderScale (ConfigureView): each launch
    static void ConfigureTextureFilters(LaunchArgs args) =>
        s_texFilterArg = MphRecomp.Config.RecompSettings.PublicBuild ? -1
            : args.Get("texturefilter") is "0" ? 0 : args.Get("texturefilter") is "1" ? 1 : -1;

    // ViewGlReset: a new GL context took the sampler objects with it
    void TextureFilterGlReset()
    {
        System.Array.Clear(_itemSamplers);
        System.Array.Clear(_itemPixelSamplers);
        _tfApplied = -1;
        GLES30.ForgetState(); // (and GLES30's tracked framebuffer / viewport / scissor: read from the new context once)
    }

    // BindTexture, on an upload: any alpha strictly between clear and solid
    static bool HasAlphaRamp(MphRead.ColorRgba[] pixels, int count)
    {
        for (int i = 0; i < count; i++)
        {
            byte a = pixels[i].Alpha;
            if (a != 0 && a != 255) return true;
        }
        return false;
    }

    // DrawItem: the sampler for a world item's wrap pair (GL thread); ramp = an alpha-ramp texture, kept pixel
    int ItemSampler(int wrapIndex, bool ramp)
    {
        bool tex = s_texFilterArg >= 0 ? s_texFilterArg == 1 : _smoothTextures;
        int want = tex ? 1 : 0;
        if (want != _tfApplied) ApplyTextureFilters(want);
        return ramp && tex ? _itemPixelSamplers[wrapIndex] : _itemSamplers[wrapIndex];
    }

    void ApplyTextureFilters(int want)
    {
        if (_itemSamplers[0] == 0)
        {
            GLES30.GlGenSamplers(9, _itemSamplers, 0);
            GLES30.GlGenSamplers(9, _itemPixelSamplers, 0);
            for (int x = 0; x < 3; x++)
            {
                for (int y = 0; y < 3; y++)
                {
                    int s = _itemSamplers[x * 3 + y];
                    GLES30.GlSamplerParameteri(s, GLES30.GlTextureWrapS, Wrap(x));
                    GLES30.GlSamplerParameteri(s, GLES30.GlTextureWrapT, Wrap(y));
                    int p = _itemPixelSamplers[x * 3 + y];
                    GLES30.GlSamplerParameteri(p, GLES30.GlTextureWrapS, Wrap(x));
                    GLES30.GlSamplerParameteri(p, GLES30.GlTextureWrapT, Wrap(y));
                    GLES30.GlSamplerParameteri(p, GLES30.GlTextureMinFilter, GLES30.GlNearest);
                    GLES30.GlSamplerParameteri(p, GLES30.GlTextureMagFilter, GLES30.GlNearest);
                }
            }
        }
        int tex = want == 1 ? GLES30.GlLinear : GLES30.GlNearest;
        for (int i = 0; i < 9; i++)
        {
            GLES30.GlSamplerParameteri(_itemSamplers[i], GLES30.GlTextureMinFilter, tex);
            GLES30.GlSamplerParameteri(_itemSamplers[i], GLES30.GlTextureMagFilter, tex);
        }
        if (_tfApplied != want) Log.Info("MPHView", $"texture filter {(want == 1 ? "smooth" : "pixel")}");
        _tfApplied = want;
    }
}
