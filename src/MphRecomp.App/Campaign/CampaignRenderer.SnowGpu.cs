using System;
using MphRecomp.Arenas;
using MphRecomp.Holiday;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// The falling snow's flakes on the GPU (12-11: after CampaignRenderer.SnowFast.cs Phendrana Shorelines' snow still took
// 1.26 ms of the Odin's GL thread a frame, the wrap, roof lookup and quad of up to 7,320 flakes; a low-end phone pays
// several ms). Both snows (DrawPrime1Snow, DrawHolidaySnow) now draw one fixed buffer: each flake's place in the field
// and fall speed, six corners each. The vertex shader does what the loops did, in the same order and in the same 32-bit
// floats: the flake's place fallen, blown and wrapped into the field ahead of the camera, dropped behind the camera or
// past the fog's far edge, the roof / sky test from the room's grid in a small texture (one RGBA texel a cell: the
// height's 16 bits in red and green, "something drawn here" in blue; texelFetch, so no filtering and exact), the fog
// fade, the four corners. A frame costs a dozen uniforms and one draw. The grid's texture is made again when the room's
// grid changes. The fragment shader, flake texture, blend and depth state are the loops' own, so the picture is the
// same. perfoff snowgpu: the CPU loops as before; they also run if the program or the texture can't be made (a grid
// wider than the GPU's biggest texture).
internal sealed partial class CampaignRenderer
{
    const int SnowGpuUnit = 9; // the grid's texture unit: no sampler object is ever bound past unit 1, and users of 2-15 bind their own first
    int _sgProg, _sgVao, _sgVbo, _sgTex, _sgMaxTex;
    bool _sgBroken;
    int _sgUVp, _sgUCam, _sgUFwd, _sgUAx, _sgUAy, _sgUCorner, _sgUDrift, _sgUField, _sgUFog, _sgURoof, _sgURoofSize, _sgUFar;
    readonly float[] _sgMat = new float[16];
    // the grid the texture holds
    object? _sgRoofOf;
    int _sgRoofMode = -1, _sgW, _sgH;
    float _sgX0, _sgZ0, _sgCell = 1, _sgFarR2;
    Vector2 _sgFarMid;

    // (the corner offsets: top left, top right, bottom left; bottom left, top right, bottom right, as Quad writes them)
    const string SnowGpuVert = "#version 300 es\nprecision highp float;\n"
        + "layout(location = 0) in vec4 aFlake;\nlayout(location = 1) in vec2 aCorner;\n"
        + "uniform mat4 uVp;\nuniform vec3 uCam;\nuniform vec3 uFwd;\nuniform vec3 uAx;\nuniform vec3 uAy;\n"
        + "uniform vec3 uCorner;\nuniform vec3 uDrift;\n"
        + "uniform vec4 uField;\n"      // scale, field size, time, brightness
        + "uniform vec4 uFog;\n"        // far edge, far - near, -, -
        + "uniform vec4 uRoof;\n"       // grid x0, z0, cell size, mode (0 Prime roof, 1 holiday sky, 2 holiday far out)
        + "uniform vec4 uRoofSize;\n"   // grid w, h, its middle x, z
        + "uniform float uFar;\n"       // far out: the room's solid middle's radius, squared
        + "uniform highp sampler2D uRoofTex;\n"
        + "out vec2 vUv;\nout vec4 vCol;\n"
        + "void main() {\n"
        + "  vec3 f = aFlake.xyz * uField.x + uDrift - vec3(0.0, aFlake.w * uField.x * uField.z, 0.0) - uCorner;\n"
        + "  f -= floor(f / uField.y) * uField.y;\n"
        + "  vec3 at = uCorner + f;\n"
        + "  vec3 d = at - uCam;\n"
        + "  float dist = length(d);\n"
        + "  vec2 c = floor((at.xz - uRoof.xy) / uRoof.z);\n"
        + "  bool inside = c.x >= 0.0 && c.y >= 0.0 && c.x < uRoofSize.x && c.y < uRoofSize.y;\n"
        + "  vec4 r = texelFetch(uRoofTex, ivec2(clamp(c, vec2(0.0), max(uRoofSize.xy - 1.0, vec2(0.0)))), 0);\n"
        + "  float top = floor(r.x * 255.0 + 0.5) + floor(r.y * 255.0 + 0.5) * 256.0 - 32768.0;\n"
        + "  bool open;\n"
        + "  if (uRoof.w < 0.5) open = !inside || at.y * 8.0 >= top;\n"
        + "  else if (uRoof.w < 1.5) open = inside && at.y * 8.0 >= top;\n"
        + "  else { vec2 m = at.xz - uRoofSize.zw; open = (!inside || r.z < 0.5) && dot(m, m) > uFar; }\n"
        + "  vUv = vec2(aCorner.x * 0.5 + 0.5, 0.5 - aCorner.y * 0.5);\n"
        + "  vCol = vec4(1.0, 1.0, 1.0, uField.w * min(1.0, (uFog.x - dist) / uFog.y));\n"
        + "  if (open && dot(d, uFwd) > 0.0 && dist < uFog.x) gl_Position = uVp * vec4(at + uAx * aCorner.x + uAy * aCorner.y, 1.0);\n"
        + "  else gl_Position = vec4(2.0, 2.0, 2.0, 1.0);\n" // all six corners at one point off the screen: nothing drawn
        + "}\n";

    // the program and the flakes' buffer, made again after a new GL context (it empties _u); false: use the CPU loop
    bool SnowGpuGl()
    {
        if (!PerfOff.SnowGpu || _sgBroken) return false;
        if (!_u.ContainsKey("snowgpu"))
        {
            _sgProg = _sgVao = _sgVbo = _sgTex = 0;
            _sgRoofOf = null;
            _u["snowgpu"] = 1;
        }
        if (_sgProg != 0) return true;
        var one = new int[1];
        GLES30.GlGetIntegerv(0x8B4C, one, 0); // GL_MAX_VERTEX_TEXTURE_IMAGE_UNITS (16 or more in GLES 3.0; asked once, not per frame)
        int vertexUnits = one[0];
        GLES30.GlGetIntegerv(0x0D33, one, 0); // GL_MAX_TEXTURE_SIZE
        _sgMaxTex = one[0];
        if (vertexUnits < 1 || (_sgProg = CampaignGlCache.Program(SnowGpuVert, FxFrag, "Falling snow")) == 0)
        {
            _sgBroken = true;
            _sgProg = 0;
            Log.Warn("MPHArena", $"snow gpu: not available (vertex texture units {vertexUnits}), the flakes stay on the CPU");
            return false;
        }
        // the uniforms' places, looked up once (a per-frame lookup makes the CPU wait for the GPU)
        int U(string name) => GLES30.GlGetUniformLocation(_sgProg, name);
        _sgUVp = U("uVp"); _sgUCam = U("uCam"); _sgUFwd = U("uFwd"); _sgUAx = U("uAx"); _sgUAy = U("uAy");
        _sgUCorner = U("uCorner"); _sgUDrift = U("uDrift"); _sgUField = U("uField"); _sgUFog = U("uFog");
        _sgURoof = U("uRoof"); _sgURoofSize = U("uRoofSize"); _sgUFar = U("uFar");
        GLES30.GlUseProgram(_sgProg);
        GLES30.GlUniform1i(U("uRoofTex"), SnowGpuUnit);
        GLES30.GlUseProgram(_program);
        // the flakes: the loops' own (the same seed and order as LoadPrime1Fx and DrawHolidaySnow: a place in the field in
        // metres, then a fall speed of 2-4 m/s; a room with fewer flakes draws the first of them)
        var rng = new Random(0x5e0f);
        var verts = new float[P1SnowMax * 36];
        ReadOnlySpan<float> corners = stackalloc float[] { -1, 1, 1, 1, -1, -1, -1, -1, 1, 1, 1, -1 };
        for (int i = 0, o = 0; i < P1SnowMax; i++)
        {
            float x = rng.NextSingle() * P1SnowField, y = rng.NextSingle() * P1SnowField, z = rng.NextSingle() * P1SnowField;
            float fall = 2 + 2 * rng.NextSingle();
            for (int k = 0; k < 6; k++)
            {
                verts[o++] = x; verts[o++] = y; verts[o++] = z; verts[o++] = fall;
                verts[o++] = corners[k * 2]; verts[o++] = corners[k * 2 + 1];
            }
        }
        GLES30.GlGenVertexArrays(1, one, 0); _sgVao = one[0];
        GLES30.GlGenBuffers(1, one, 0); _sgVbo = one[0];
        GLES30.GlBindVertexArray(_sgVao);
        GLES30.GlBindBuffer(GLES30.GlArrayBuffer, _sgVbo);
        GLES30.GlBufferData(GLES30.GlArrayBuffer, verts.Length * 4, verts, GLES30.GlStaticDraw);
        GLES30.GlEnableVertexAttribArray(0);
        GLES30.GlVertexAttribPointer(0, 4, GLES30.GlFloat, false, 24, 0);
        GLES30.GlEnableVertexAttribArray(1);
        GLES30.GlVertexAttribPointer(1, 2, GLES30.GlFloat, false, 24, 16);
        GLES30.GlBindVertexArray(0);
        return true;
    }

    // Shorelines' roof grid (Roofed): the first surface from above per cell, a flake under it isn't drawn
    bool SnowGpuRoof(Prime1Fx.Snow snow)
    {
        if (!SnowGpuGl()) return false;
        if (ReferenceEquals(_sgRoofOf, snow) && _sgRoofMode == 0) return true;
        int w = snow.Roof.Length == 0 ? 0 : snow.RoofW, h = snow.Roof.Length == 0 ? 0 : snow.RoofH;
        if (w > _sgMaxTex || h > _sgMaxTex) return false;
        long from = System.Diagnostics.Stopwatch.GetTimestamp();
        var px = new int[Math.Max(1, w * h)];
        for (int i = 0; i < w * h; i++) px[i] = SnowGpuTexel(snow.Roof[i], snow.Roof[i] != Prime1Fx.NoRoof);
        if (w * h == 0) px[0] = SnowGpuTexel(Prime1Fx.NoRoof, false);
        SnowGpuUpload(px, w, h, from);
        (_sgRoofOf, _sgRoofMode, _sgW, _sgH) = (snow, 0, w, h);
        (_sgX0, _sgZ0, _sgCell, _sgFarMid, _sgFarR2) = (snow.RoofX0, snow.RoofZ0, snow.RoofCellSize, Vector2.Zero, 0);
        return true;
    }

    // a holiday room's sky map (RoofMap.SnowsAt: over a cell open to the sky and above everything in it, or anywhere in the
    // gap between two outdoor areas, sent as a cell with its top at the very bottom; far only, Head Shot: RoofMap.FarOut, nothing drawn over or under and past the room's solid middle)
    bool SnowGpuRoof(HolidaySnow.RoofMap map, bool farOnly)
    {
        if (!SnowGpuGl()) return false;
        int mode = farOnly ? 2 : 1;
        if (ReferenceEquals(_sgRoofOf, map) && _sgRoofMode == mode) return true;
        if (map.W > _sgMaxTex || map.H > _sgMaxTex || map.W < 1 || map.H < 1 || map.Top.Length < map.W * map.H) return false;
        long from = System.Diagnostics.Stopwatch.GetTimestamp();
        var px = new int[map.W * map.H];
        for (int i = 0; i < px.Length; i++)
            px[i] = SnowGpuTexel(map.Open[i] ? map.Top[i] : map.Gap.Length > 0 && map.Gap[i] ? short.MinValue : short.MaxValue,
                map.Top[i] != HolidaySnow.NoRoof);
        SnowGpuUpload(px, map.W, map.H, from);
        (_sgRoofOf, _sgRoofMode, _sgW, _sgH) = (map, mode, map.W, map.H);
        (_sgX0, _sgZ0, _sgCell) = (map.X0, map.Z0, map.Cell);
        _sgFarMid = new Vector2(map.X0 + map.W * map.Cell / 2, map.Z0 + map.H * map.Cell / 2);
        _sgFarR2 = farOnly ? map.FarRadius * map.FarRadius : 0;
        return true;
    }

    // (RGBA bytes in memory: red the low byte)
    static int SnowGpuTexel(short top, bool drawn) => (top + 32768) | (drawn ? 0xff0000 : 0) | unchecked((int)0xff000000);

    void SnowGpuUpload(int[] px, int w, int h, long from)
    {
        var one = new int[1];
        if (_sgTex == 0) { GLES30.GlGenTextures(1, one, 0); _sgTex = one[0]; }
        GLES30.GlActiveTexture(GLES30.GlTexture0 + SnowGpuUnit);
        GLES30.GlBindTexture(GLES30.GlTexture2d, _sgTex);
        GLES30.GlTexImage2D(GLES30.GlTexture2d, 0, GLES30.GlRgba, Math.Max(1, w), Math.Max(1, h), 0, GLES30.GlRgba, GLES30.GlUnsignedByte, px);
        GLES30.GlTexParameteri(GLES30.GlTexture2d, GLES30.GlTextureMinFilter, GLES30.GlNearest);
        GLES30.GlTexParameteri(GLES30.GlTexture2d, GLES30.GlTextureMagFilter, GLES30.GlNearest);
        GLES30.GlTexParameteri(GLES30.GlTexture2d, GLES30.GlTextureWrapS, GLES30.GlClampToEdge);
        GLES30.GlTexParameteri(GLES30.GlTexture2d, GLES30.GlTextureWrapT, GLES30.GlClampToEdge);
        GLES30.GlActiveTexture(GLES30.GlTexture0);
        Log.Info("MPHArena", $"snow gpu: roof grid {w}x{h} made and sent in {System.Diagnostics.Stopwatch.GetElapsedTime(from).TotalMilliseconds:0.0} ms");
    }

    // the draw, after SnowGpuRoof said yes: the loops' values as uniforms, the first `count` flakes, `flake` their texture
    void SnowGpuDraw(in Matrix4 vp, Vector3 cam, Vector3 fwd, Vector3 ax, Vector3 ay, Vector3 corner, Vector3 drift,
        float scale, float field, float t, float bright, float fogNear, float fogFar, int count, int flake)
    {
        GLES30.GlUseProgram(_sgProg);
        GLES30.GlBindVertexArray(_sgVao);
        float[] m = _sgMat;
        m[0] = vp.M11; m[1] = vp.M12; m[2] = vp.M13; m[3] = vp.M14; m[4] = vp.M21; m[5] = vp.M22; m[6] = vp.M23; m[7] = vp.M24;
        m[8] = vp.M31; m[9] = vp.M32; m[10] = vp.M33; m[11] = vp.M34; m[12] = vp.M41; m[13] = vp.M42; m[14] = vp.M43; m[15] = vp.M44;
        GLES30.GlUniformMatrix4fv(_sgUVp, 1, false, m, 0);
        GLES30.GlUniform3f(_sgUCam, cam.X, cam.Y, cam.Z);
        GLES30.GlUniform3f(_sgUFwd, fwd.X, fwd.Y, fwd.Z);
        GLES30.GlUniform3f(_sgUAx, ax.X, ax.Y, ax.Z);
        GLES30.GlUniform3f(_sgUAy, ay.X, ay.Y, ay.Z);
        GLES30.GlUniform3f(_sgUCorner, corner.X, corner.Y, corner.Z);
        GLES30.GlUniform3f(_sgUDrift, drift.X, drift.Y, drift.Z);
        GLES30.GlUniform4f(_sgUField, scale, field, t, bright);
        GLES30.GlUniform4f(_sgUFog, fogFar, fogFar - fogNear, 0, 0);
        GLES30.GlUniform4f(_sgURoof, _sgX0, _sgZ0, _sgCell, _sgRoofMode);
        GLES30.GlUniform4f(_sgURoofSize, _sgW, _sgH, _sgFarMid.X, _sgFarMid.Y);
        GLES30.GlUniform1f(_sgUFar, _sgFarR2);
        GLES30.GlActiveTexture(GLES30.GlTexture0 + SnowGpuUnit);
        GLES30.GlBindTexture(GLES30.GlTexture2d, _sgTex);
        GLES30.GlBindSampler(SnowGpuUnit, 0); // (a sampler object with a mipmap filter would leave the one-level grid incomplete: zeros)
        GLES30.GlActiveTexture(GLES30.GlTexture0);
        GLES30.GlBindSampler(0, 0); // as DrawRun: the MPH passes' nearest-filter sampler object would make the flakes blocky
        GLES30.GlBindTexture(GLES30.GlTexture2d, flake);
        GLES30.GlEnable(GLES30.GlBlend);
        GLES30.GlEnable(GLES30.GlDepthTest);
        GLES30.GlDepthMask(false);
        GLES30.GlDisable(CullFaceCap);
        GLES30.GlBlendFunc(GLES30.GlSrcAlpha, GLES30.GlOne);
        GLES30.GlDrawArrays(GLES30.GlTriangles, 0, Math.Min(count, P1SnowMax) * 6);
        // MphRead's own drawing state back, as the loops leave it
        GLES30.GlDepthMask(true);
        GLES30.GlUseProgram(_program);
        GLES30.GlBindVertexArray(0);
        GLES30.GlBlendFunc(GLES30.GlSrcAlpha, GLES30.GlOneMinusSrcAlpha);
    }
}
