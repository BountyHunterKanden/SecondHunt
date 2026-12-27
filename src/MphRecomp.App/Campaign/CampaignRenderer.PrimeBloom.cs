using System;
using MphRead;
using MphRecomp.Campaign;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// Corruption's bloom, on its Power Beam's flash, shots and hits (12-26; the owner's reference video shows it, and the
// flash and hits looked thin and dark without it). At the end of every frame outside Hyper Mode (rs5mp3_p.dol 0x801aa54c calls
// 0x804852cc with the combat visor on; in Hyper Mode its strength is 0, so the recorded Hyper frames have none) the game:
// - keeps, in the frame's alpha, how much each pixel blooms. PBDM 4-6 and 8-10 write 1, 0.5 or 0.25 there wherever the sprite's
//   own alpha isn't 0 (0x803a3d94: GXSetDstAlpha, alpha compare GREATER 0), whatever its colour adds: RetroBillboard.Glow.
//   PBDM 3 (one / one: the gold sparks and streaks) adds the sprite's own alpha there. 0-2 leave it alone;
// - copies the frame at half size (320 x 224), times that alpha;
// - blurs it across, then down: each pixel 7 and three pairs of bilinear taps 1.5, 3.5 and 5.5 texels away at 5, 3 and 1, over
//   25, times 1.75 a pass; the taps read an RGB565 copy, the middle the frame itself;
// - adds it over the frame, smoothed up to full size.
// Ours is the same on the same 224-line grid, whatever the screen's size. The world is MPH's and marks nothing; the marks here
// are the flash's, the shots' and the hits' alone (the held charge passed without it). Before the HUD, as Corruption's.
// Off, to compare (dev): MPH_DEV_GUNOFF=bloom.
internal sealed partial class CampaignRenderer
{
    const int PrimeBloomLines = 224; // half of Corruption's 448
    const float PrimeBloomReach = 14; // texels the blur carries a mark (6 a pass, a texel for each scaling)

    struct PrimeBloomRun
    {
        public uint Texture;
        public byte AlphaFrom;
        public float Glow; // -1: the sprites' own alpha, added
        public int Start, Verts;
    }

    readonly int[] _pbFbo = new int[3], _pbTex = new int[3]; // the frame, and two of the small ones
    PrimeBloomRun[] _pbRuns = new PrimeBloomRun[32];
    float[] _pbVerts = new float[60 * 128];
    int _pbCount, _pbUsed, _pbMarkProg, _pbHalfProg, _pbBlurProg, _pbAddProg, _pbMarkGlow, _pbHalfSize, _pbBlurDir, _pbW, _pbH, _pbSmallW;
    bool _pbOn, _pbBroken;

    const string PrimeBloomMarkFrag = "#version 300 es\nprecision highp float;\nuniform sampler2D uTex;\nuniform float uGlow;\n"
        + "in vec2 vUv;\nin vec4 vCol;\nout vec4 fragColor;\n"
        + "void main() {\n float a = texture(uTex, vUv).a * vCol.a;\n if (a < 0.5 / 255.0) discard;\n fragColor = vec4(0.0, 0.0, 0.0, uGlow < 0.0 ? a : uGlow);\n}\n";
    // a small texel: the average of the frame under it (16 bilinear taps), colour and mark each, then multiplied
    const string PrimeBloomHalfFrag = "#version 300 es\nprecision highp float;\nuniform sampler2D uTex;\nuniform vec2 uTexel;\n"
        + "in vec2 vUv;\nin vec4 vCol;\nout vec4 fragColor;\n"
        + "void main() {\n vec4 c = vec4(0.0);\n for (int y = 0; y < 4; y++) for (int x = 0; x < 4; x++)\n"
        + "  c += texture(uTex, vUv + (vec2(float(x), float(y)) - 1.5) * 0.25 * uTexel);\n c /= 16.0;\n"
        + " fragColor = vec4(c.rgb * c.a, 1.0);\n}\n";
    const string PrimeBloomBlurFrag = "#version 300 es\nprecision highp float;\nuniform sampler2D uTex;\nuniform vec2 uDir;\n"
        + "in vec2 vUv;\nin vec4 vCol;\nout vec4 fragColor;\n"
        + "vec3 at(int k) {\n ivec2 p = clamp(ivec2(gl_FragCoord.xy) + ivec2(uDir) * k, ivec2(0), textureSize(uTex, 0) - 1);\n"
        + " vec3 v = floor(texelFetch(uTex, p, 0).rgb * vec3(31.875, 63.75, 31.875) + vec3(0.01));\n" // RGB565, and back
        + " return (v * vec3(8.0, 4.0, 8.0) + floor(v / vec3(4.0, 16.0, 4.0))) / 255.0;\n}\n"
        + "vec3 pair(int k) { return at(k) + at(k + 1) + at(-k) + at(-k - 1); }\n"
        + "void main() {\n vec3 c = 7.0 * texelFetch(uTex, ivec2(gl_FragCoord.xy), 0).rgb + 2.5 * pair(1) + 1.5 * pair(3) + 0.5 * pair(5);\n"
        + " fragColor = vec4(c * 1.75 / 25.0, 1.0);\n}\n";
    const string PrimeBloomAddFrag = "#version 300 es\nprecision mediump float;\nuniform sampler2D uTex;\nin vec2 vUv;\nin vec4 vCol;\n"
        + "out vec4 fragColor;\nvoid main() { fragColor = vec4(texture(uTex, vUv).rgb, 0.0); }\n";

    // DrawGunBoards, after a run whose sprites mark the frame: kept, to be marked once everything is drawn (nothing else of
    // ours writes the frame's alpha as Corruption does, so the marks go on last, against the same depth)
    void PrimeBloomKeep(uint tex, byte alphaFrom, float glow, int verts)
    {
        if (_pbCount == _pbRuns.Length) Array.Resize(ref _pbRuns, _pbCount * 2);
        int start = _pbUsed, floats = verts * 10;
        while (start + floats > _pbVerts.Length) Array.Resize(ref _pbVerts, _pbVerts.Length * 2);
        Array.Copy(_fxVerts, 0, _pbVerts, start, floats);
        _pbUsed += floats;
        _pbRuns[_pbCount++] = new PrimeBloomRun { Texture = tex, AlphaFrom = alphaFrom, Glow = glow, Start = start, Verts = verts };
    }

    // most: how many of the four shaders may be made now (PrimeBloomAhead: one)
    bool PrimeBloomPrograms(int most = 4)
    {
        if (!_u.ContainsKey("primebloom"))
        {
            _pbMarkProg = _pbHalfProg = _pbBlurProg = _pbAddProg = _pbW = _pbH = 0;
            Array.Clear(_pbFbo);
            Array.Clear(_pbTex);
            _pbBroken = false;
            _u["primebloom"] = 1;
        }
        if (_pbBroken) return false;
        if (_pbAddProg != 0) return true;
        bool Make(ref int prog, string frag, string name)
        {
            if (prog != 0) return true;
            if (most-- <= 0) return false;
            prog = CampaignGlCache.Program(FxVert, frag, name);
            if (prog == 0)
            {
                _pbBroken = true;
                return false;
            }
            GLES30.GlUseProgram(prog);
            GLES30.GlUniform1i(GLES30.GlGetUniformLocation(prog, "uTex"), 0);
            return true;
        }
        bool all = Make(ref _pbMarkProg, PrimeBloomMarkFrag, "Prime 3 bloom's marks")
            && Make(ref _pbHalfProg, PrimeBloomHalfFrag, "Prime 3 bloom's small picture")
            && Make(ref _pbBlurProg, PrimeBloomBlurFrag, "Prime 3 bloom's blur")
            && Make(ref _pbAddProg, PrimeBloomAddFrag, "Prime 3 bloom");
        if (all)
        {
            _pbMarkGlow = GLES30.GlGetUniformLocation(_pbMarkProg, "uGlow");
            _pbHalfSize = GLES30.GlGetUniformLocation(_pbHalfProg, "uTexel");
            _pbBlurDir = GLES30.GlGetUniformLocation(_pbBlurProg, "uDir");
        }
        GLES30.GlUseProgram(_program);
        return all;
    }

    // a frame with no glow, once a Corruption cannon is held or its shots are loaded: its shaders, one a frame, then its
    // pictures and a first small copy off the screen. Made with the first shot they held that frame up (12-20 ms on the PC)
    void PrimeBloomAhead()
    {
        if (_pbW != 0 && _u.ContainsKey("primebloom") || s_gunOff == "bloom" || _primeBeamsOff) return;
        bool wanted = _primeGun && _gun is { HasLook: true, Effects.Game: "mp3" };
        foreach (PrimeShotFx? fx in _psLoaded.Values) wanted |= fx?.Game == "mp3";
        if (!wanted || !FxGl() || !PrimeBloomPrograms(most: 1)) return;
        (int x, int y, int w, int h) = GLES30.Viewport();
        int screen = GLES30.DrawFramebuffer();
        if (w < 16 || h < 16 || !PrimeBloomAllocate(w, h, screen)) return;
        bool scissor = GLES30.ScissorOn();
        if (scissor) GLES30.GlDisable(GLES30.GlScissorTest);
        GLES30.GlBindFramebuffer(GLES30.GlDrawFramebuffer, _pbFbo[0]);
        GLES30.GlBlitFramebuffer(x, y, x + 16, y + 16, 0, 0, 16, 16, GLES30.GlColorBufferBit, GLES30.GlNearest);
        GLES30.GlBindFramebuffer(GLES30.GlFramebuffer, screen);
        if (scissor) GLES30.GlEnable(GLES30.GlScissorTest);
    }

    // after the room, the gun and its effects: the glow over them. over: the state DrawPrimeGunFx's leaves
    void DrawPrimeBloom(bool over = false)
    {
        int runs = _pbCount, used = _pbUsed;
        _pbCount = _pbUsed = 0;
        if (runs == 0)
        {
            PrimeBloomAhead();
            return;
        }
        if (s_gunOff == "bloom" || !FxGl() || !PrimeBloomPrograms()) return;
        int screen = GLES30.DrawFramebuffer();
        (int vx, int vy, int vw, int vh) = GLES30.Viewport();
        if (vw < 16 || vh < 16) return;
        if ((vw != _pbW || vh != _pbH) && !PrimeBloomAllocate(vw, vh, screen)) return;
        // the marks' place on the screen
        Vector2 min = new(float.MaxValue), max = new(float.MinValue);
        for (int o = 0; o < used; o += 10)
        {
            float w = _pbVerts[o + 3];
            if (w <= 1e-5f)
            {
                (min, max) = (-Vector2.One, Vector2.One);
                break;
            }
            var at = new Vector2(_pbVerts[o] / w, _pbVerts[o + 1] / w);
            min = Vector2.ComponentMin(min, at);
            max = Vector2.ComponentMax(max, at);
        }
        min = Vector2.ComponentMax(min * 0.5f + new Vector2(0.5f), Vector2.Zero);
        max = Vector2.ComponentMin(max * 0.5f + new Vector2(0.5f), Vector2.One);
        if (min.X >= max.X || min.Y >= max.Y) return; // off the screen
        var texel = new Vector2(1f / _pbSmallW, 1f / PrimeBloomLines);
        // whole small texels, so none is averaged with what lies past the marks
        Vector2 a = new(MathF.Floor(min.X / texel.X) * texel.X, MathF.Floor(min.Y / texel.Y) * texel.Y);
        Vector2 b = new(MathF.Min(1, MathF.Ceiling(max.X / texel.X) * texel.X), MathF.Min(1, MathF.Ceiling(max.Y / texel.Y) * texel.Y));
        Vector2 a2 = Vector2.ComponentMax(a - texel * PrimeBloomReach, Vector2.Zero), b2 = Vector2.ComponentMin(b + texel * PrimeBloomReach, Vector2.One);
        BeginGunFx(depthTest: false);
        GLES30.GlBindSampler(0, 0);
        GLES30.GlDisable(GLES30.GlBlend);
        // the marks, in the frame's alpha
        GLES30.GlColorMask(false, false, false, true);
        GLES30.GlUseProgram(_pbMarkProg);
        GLES30.GlUniform1f(_pbMarkGlow, 0);
        GLES30.GlBlendFunc(GLES30.GlOne, GLES30.GlOne);
        GLES30.GlBindTexture(GLES30.GlTexture2d, _fxWhite);
        PrimeBloomQuad(a - texel * 2, b + texel * 2);
        GLES30.GlEnable(GLES30.GlDepthTest);
        for (int i = 0; i < runs; i++)
        {
            ref readonly PrimeBloomRun run = ref _pbRuns[i];
            if (FxTexture(run.Texture, run.AlphaFrom) is not int tex) continue;
            GLES30.GlBindTexture(GLES30.GlTexture2d, tex);
            GLES30.GlUniform1f(_pbMarkGlow, run.Glow);
            if (run.Glow < 0) GLES30.GlEnable(GLES30.GlBlend); else GLES30.GlDisable(GLES30.GlBlend);
            Array.Copy(_pbVerts, run.Start, _fxVerts, 0, run.Verts * 10);
            GLES30.GlBufferData(GLES30.GlArrayBuffer, run.Verts * 10 * 4, _fxVerts, GLES30.GlDynamicDraw);
            GLES30.GlDrawArrays(GLES30.GlTriangles, 0, run.Verts);
        }
        GLES30.GlDisable(GLES30.GlBlend);
        GLES30.GlDisable(GLES30.GlDepthTest);
        // the frame there, small, times its marks; blurred across and down
        bool scissor = GLES30.ScissorOn();
        if (scissor) GLES30.GlDisable(GLES30.GlScissorTest);
        int x0 = Math.Max(0, (int)(a.X * vw) - 1), y0 = Math.Max(0, (int)(a.Y * vh) - 1);
        int x1 = Math.Min(vw, (int)MathF.Ceiling(b.X * vw) + 1), y1 = Math.Min(vh, (int)MathF.Ceiling(b.Y * vh) + 1);
        GLES30.GlBindFramebuffer(GLES30.GlReadFramebuffer, screen);
        GLES30.GlBindFramebuffer(GLES30.GlDrawFramebuffer, _pbFbo[0]);
        GLES30.GlColorMask(true, true, true, true);
        GLES30.GlBlitFramebuffer(vx + x0, vy + y0, vx + x1, vy + y1, x0, y0, x1, y1, GLES30.GlColorBufferBit, GLES30.GlNearest);
        GLES30.GlViewport(0, 0, _pbSmallW, PrimeBloomLines);
        GLES30.GlClearColor(0, 0, 0, 1);
        GLES30.GlBindFramebuffer(GLES30.GlFramebuffer, _pbFbo[1]);
        GLES30.GlClear(GLES30.GlColorBufferBit);
        GLES30.GlUseProgram(_pbHalfProg);
        GLES30.GlUniform2f(_pbHalfSize, texel.X, texel.Y);
        GLES30.GlBindTexture(GLES30.GlTexture2d, _pbTex[0]);
        PrimeBloomQuad(a, b);
        GLES30.GlUseProgram(_pbBlurProg);
        for (int k = 0; k < 2; k++)
        {
            GLES30.GlBindFramebuffer(GLES30.GlFramebuffer, _pbFbo[2 - k]);
            GLES30.GlClear(GLES30.GlColorBufferBit);
            GLES30.GlUniform2f(_pbBlurDir, 1 - k, k);
            GLES30.GlBindTexture(GLES30.GlTexture2d, _pbTex[1 + k]);
            PrimeBloomQuad(a2, b2);
        }
        // over the frame; its alpha there back to whole
        GLES30.GlBindFramebuffer(GLES30.GlFramebuffer, screen);
        GLES30.GlViewport(vx, vy, vw, vh);
        if (scissor) GLES30.GlEnable(GLES30.GlScissorTest);
        GLES30.GlEnable(GLES30.GlBlend);
        GLES30.GlBlendFunc(GLES30.GlOne, GLES30.GlOne);
        GLES30.GlUseProgram(_pbAddProg);
        GLES30.GlBindTexture(GLES30.GlTexture2d, _pbTex[1]);
        PrimeBloomQuad(a2, b2);
        GLES30.GlDisable(GLES30.GlBlend);
        GLES30.GlColorMask(false, false, false, true);
        GLES30.GlUseProgram(_pbMarkProg);
        GLES30.GlUniform1f(_pbMarkGlow, 1);
        GLES30.GlBindTexture(GLES30.GlTexture2d, _fxWhite);
        PrimeBloomQuad(a - texel * 2, b + texel * 2);
        GLES30.GlColorMask(true, true, true, true);
        GLES30.GlEnable(GLES30.GlBlend);
        EndGunFx(over);
    }

    // a piece of the picture, 0..1 both ways
    void PrimeBloomQuad(Vector2 a, Vector2 b)
    {
        int n = 0;
        void Corner(float u, float v)
        {
            int o = n++ * 10;
            _fxVerts[o] = u * 2 - 1; _fxVerts[o + 1] = v * 2 - 1; _fxVerts[o + 2] = 0; _fxVerts[o + 3] = 1;
            _fxVerts[o + 4] = u; _fxVerts[o + 5] = v;
            _fxVerts[o + 6] = _fxVerts[o + 7] = _fxVerts[o + 8] = _fxVerts[o + 9] = 1;
        }
        Corner(a.X, a.Y); Corner(b.X, a.Y); Corner(a.X, b.Y);
        Corner(a.X, b.Y); Corner(b.X, a.Y); Corner(b.X, b.Y);
        GLES30.GlBufferData(GLES30.GlArrayBuffer, n * 10 * 4, _fxVerts, GLES30.GlDynamicDraw);
        GLES30.GlDrawArrays(GLES30.GlTriangles, 0, n);
    }

    bool PrimeBloomAllocate(int w, int h, int screen)
    {
        if (_pbFbo[0] != 0)
        {
            GLES30.GlDeleteFramebuffers(3, _pbFbo, 0);
            GLES30.GlDeleteTextures(3, _pbTex, 0);
        }
        GLES30.GlActiveTexture(GLES30.GlTexture0);
        GLES30.GlGenFramebuffers(3, _pbFbo, 0);
        GLES30.GlGenTextures(3, _pbTex, 0);
        // Corruption's 320 texels span its 16:9 picture: as many a degree on any screen
        _pbSmallW = Math.Max(16, (int)MathF.Round(320f * w / h * 9 / 16));
        for (int i = 0; i < 3; i++)
        {
            GLES30.GlBindTexture(GLES30.GlTexture2d, _pbTex[i]);
            GLES30.GlTexImage2D(GLES30.GlTexture2d, 0, GLES30.GlRgba, i == 0 ? w : _pbSmallW, i == 0 ? h : PrimeBloomLines, 0, GLES30.GlRgba, GLES30.GlUnsignedByte, (byte[]?)null);
            GLES30.GlTexParameteri(GLES30.GlTexture2d, GLES30.GlTextureMinFilter, GLES30.GlLinear);
            GLES30.GlTexParameteri(GLES30.GlTexture2d, GLES30.GlTextureMagFilter, GLES30.GlLinear);
            GLES30.GlTexParameteri(GLES30.GlTexture2d, GLES30.GlTextureWrapS, GLES30.GlClampToEdge);
            GLES30.GlTexParameteri(GLES30.GlTexture2d, GLES30.GlTextureWrapT, GLES30.GlClampToEdge);
            GLES30.GlBindFramebuffer(GLES30.GlFramebuffer, _pbFbo[i]);
            GLES30.GlFramebufferTexture2D(GLES30.GlFramebuffer, GLES30.GlColorAttachment0, GLES30.GlTexture2d, _pbTex[i], 0);
            if (GLES30.GlCheckFramebufferStatus(GLES30.GlFramebuffer) != GLES30.GlFramebufferComplete) _pbBroken = true;
        }
        GLES30.GlBindFramebuffer(GLES30.GlFramebuffer, screen);
        (_pbW, _pbH) = (w, h);
        if (_pbBroken) Log.Error("MPHView", $"Prime 3 bloom {w}x{h} incomplete; left out");
        return !_pbBroken;
    }
}
