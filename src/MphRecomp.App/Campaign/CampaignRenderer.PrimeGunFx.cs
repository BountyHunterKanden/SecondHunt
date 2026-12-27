using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using MphRead;
using MphRead.Entities;
using MphRecomp.Campaign;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// A Prime cannon's lights and its Power Beam's own flash and charge glow, from the disc (Core PrimeGunEffects; owner
// 2026-12-25: "have the lights coming out in the same way as it does in prime 1"). MPH's own are hidden while these draw
// (PlayerEntity.HostOwnPowerBeamGlow). Prime draws them before the gun, so the gun covers them wherever it is: here they
// come after the room's see-through surfaces, held no nearer than just past the muzzle, behind the gun's depth.
internal sealed partial class CampaignRenderer
{
    readonly List<RetroBillboard> _gunBoards = new();
    readonly List<RetroModelParticle> _gunFxModels = new();
    readonly List<RetroElectric.Line> _gunArcs = new();
    PrimeGunEffects? _gunFxListed;
    // dev: MPH_DEV_GUNOFF=light (no charge light) / all (the look before 2026-12-25's lights and effects too), for comparisons
    static readonly string s_gunOff = MphRecomp.Config.RecompSettings.PublicBuild ? "" : Environment.GetEnvironmentVariable("MPH_DEV_GUNOFF") ?? "";

    RoomMetadata? _gunExposedRoom;
    string _gunExposedGame = "";
    float _gunExposure = 1;

    // DrawPrimeGun: the lights the player stands in, and the charge's, for a gun with its own game's rules
    void PrimeGunLights(Scene scene, CampaignGun? arm)
    {
        CampaignGun gun = _gun!;
        PlayerEntity p = _host!.Player;
        PrimeGunDriver? driver = gun.Viewmodel.Driver;
        gun.Lights = driver != null && gun.HasLook ? p.HostLights : null;
        if (_gunExposedRoom != scene.Room?.Meta || _gunExposedGame != gun.Game) // (a campaign keeps one RoomEntity for all its rooms)
        {
            (_gunExposedRoom, _gunExposedGame) = (scene.Room?.Meta, gun.Game);
            _gunExposure = GunRoomLight.Exposure(scene.Room?.Meta.Name, gun.Game);
        }
        gun.Exposure = _gunExposure;
        gun.OwnLights = gun.HasLook && p.CurrentWeapon == BeamType.PowerBeam;
        gun.ChargeLight = default;
        if (gun.Effects != null) WarmPrimeGunFx(gun.Effects);
        if (s_gunOff == "all") gun.Lights = null;
        if (s_gunOff == "" && !_primeBeamsOff && driver != null && gun.Viewmodel.MuzzleBone >= 0 && gun.Effects is PrimeGunEffects fx && fx.Light(out Vector3 colour, out float atMetre))
        {
            Matrix4 view = GunView(scene);
            float depth = PrimeGunDepth(driver, view);
            Vector3 at = driver.FxMatrix(gun.Viewmodel.MuzzleBone, view, depth).Row3.Xyz;
            gun.ChargeLight = new Vector4(at, atMetre * depth * depth); // (the picture's metres are `depth` units long)
            gun.ChargeColour = colour;
        }
        if (arm != null) arm.Exposure = gun.Exposure;
        if (arm != null) (arm.Lights, arm.OwnLights, arm.ChargeLight, arm.ChargeColour) = (gun.Lights, gun.OwnLights, gun.ChargeLight, gun.ChargeColour);
    }

    // the effects' textures made ready one a frame from the gun's first frame, so the first charge doesn't load them mid-fight
    readonly Queue<(uint Tex, byte From)> _gunFxTextures = new();
    void WarmPrimeGunFx(PrimeGunEffects fx)
    {
        if (_gunFxListed != fx)
        {
            _gunFxListed = fx;
            _gunFxTextures.Clear();
            foreach (string png in Directory.GetFiles(fx.Dir, "*.png"))
            {
                if (!UInt32.TryParse(Path.GetFileNameWithoutExtension(png), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint t)) continue;
                _fxTexFile.TryAdd(t, png);
                _fxTexRepeat.Add(t); // (repeating, as Retro samples them)
                _gunFxTextures.Enqueue((t, 0));
            }
            foreach (uint t in fx.BeamTextures()) _gunFxTextures.Enqueue((t, FxGrey));
            foreach ((uint t, byte from) in fx.Lib.AlphaCopies()) _gunFxTextures.Enqueue((t, from));
        }
        if (_gunFxTextures.Count > 0 && FxGl())
        {
            (uint tex, byte from) = _gunFxTextures.Dequeue();
            FxTexture(tex, from);
        }
    }

    // the window depth (-1..1) just past the held cannon's muzzle; null with no Prime cannon in view
    float? PrimeGunHeldDepth(Scene scene)
    {
        if (!_gunActive || GunWaitsForWarp || _host == null || _host.Player.HostSeated || _gun is not { } gun
            || gun.Viewmodel.Driver is not PrimeGunDriver driver || gun.Viewmodel.MuzzleBone < 0) return null;
        Matrix4 view = GunView(scene), proj = PrimeGunProjection(scene, driver);
        Vector3 at = driver.FxMatrix(gun.Viewmodel.MuzzleBone, view, PrimeGunDepth(driver, view)).Row3.Xyz;
        float muzzle = MathF.Max(0.02f, -Vector3.TransformPosition(at, view).Z) * 1.02f;
        return (proj.M43 - muzzle * proj.M33) / muzzle;
    }

    // over: Panini's, drawn on the finished picture before the gun
    void DrawPrimeGunFx(Scene scene, bool over = false)
    {
        if (s_gunOff == "all" || _primeBeamsOff || !_gunActive || GunWaitsForWarp || _host == null || _host.Player.HostSeated) return;
        if (_gun is not { Effects: { } fx } gun || !fx.Any && _psSmoke.Sys == null || gun.Viewmodel.Driver is not PrimeGunDriver driver || gun.Viewmodel.MuzzleBone < 0) return;
        if (!FxGl()) return;
        Matrix4 view = GunView(scene), proj = PrimeGunProjection(scene, driver);
        Matrix4 at = driver.FxMatrix(gun.Viewmodel.MuzzleBone, view, PrimeGunDepth(driver, view));
        _gunBoards.Clear();
        _gunFxModels.Clear();
        int steam = -1;
        _steamWide = 0;
        fx.Collect(at, _gunBoards, _gunFxModels);
        if (_psSmoke.Sys is { } smoke) // (off the muzzle after a run of shots: CampaignRenderer.PrimeShotFx.cs)
        {
            // in the gun's own frame, as both games draw it (CPowerBeam::PreRenderGunFx): it rises along the gun's up
            // (Corruption moves it with the gun but keeps it upright: 0x801cc468)
            float m = at.Row2.Xyz.Length;
            smoke.Place(fx.Game == "mp3" ? new Matrix4(new Vector4(m, 0, 0, 0), new Vector4(0, 0, -m, 0), new Vector4(0, m, 0, 0), at.Row3) : at);
            int puffs = _gunBoards.Count;
            smoke.CollectAgain(_gunBoards);
            // out of the barrel and off its top only (owner 12-26: "it should only come out of the barrel and out the top"):
            // the disc's puffs are wider than the barrel and centred on it, so they showed beside and below it as well.
            // Each is lifted by half its own size, its lower edge where the disc has its middle
            Vector3 rise = fx.Game == "mp3" ? Vector3.UnitY : at.Row2.Xyz.Normalized();
            foreach (ref RetroBillboard puff in CollectionsMarshal.AsSpan(_gunBoards)[puffs..]) puff.Position += rise * 0.5f * puff.Size;
            steam = puffs;
            // and nothing of them beside it (owner 12-26: "it should be only rising from the area where the arm cannon actually
            // is"): two to three barrels wide, they are cut to the barrel's own width where they leave it, wider with the
            // height (our own choice: the games let them stand out on both sides)
            (int sx, int sy, int sw, int sh) = GLES30.Viewport();
            var side = new Vector3(view.M11, view.M21, view.M31) * (gun.Gun.MuzzleRadius * PrimeGunDriver.ModelScale * m);
            Vector4 foot = FxClip(view * proj, at.Row3.Xyz), edge = FxClip(view * proj, at.Row3.Xyz + side);
            if (foot.W > 1e-4f && edge.W > 1e-4f)
            {
                Vector2 Px(Vector4 c) => new((c.X / c.W + 1) * 0.5f * sw, (c.Y / c.W + 1) * 0.5f * sh);
                _steamAt = Px(foot);
                _steamWide = (Px(edge) - _steamAt).Length;
            }
        }
        if (_gunBoards.Count == 0 && _gunFxModels.Count == 0) return;
        Matrix4 vp = view * proj;
        float muzzle = MathF.Max(0.02f, -Vector3.TransformPosition(at.Row3.Xyz, view).Z) * 1.02f;
        float held = (proj.M43 - muzzle * proj.M33) / muzzle; // the window depth (-1..1) there
        BeginGunFx(depthTest: !over);
        DrawGunModels(_gunFxModels, fx.Models, vp, held);
        _pbOn = fx.Game == "mp3";
        if (steam < 0) DrawGunBoards(view, proj, held, null);
        else
        {
            float wide = _steamWide;
            _steamWide = 0;
            DrawGunBoards(view, proj, held, null, 0, steam);
            _steamWide = wide;
            DrawGunBoards(view, proj, held, null, steam);
            _steamWide = 0;
        }
        _pbOn = false;
        EndGunFx(over);
    }

    // model particles and squares of a texture; held: HoldBehindMuzzle's depth
    void DrawGunModels(List<RetroModelParticle> particles, Dictionary<uint, PrimeGunEffects.Model> models, in Matrix4 vp, float? held)
    {
        if (particles.Count == 0) return;
        // the ball's near side only, as Prime draws a particle's model: with its far side added on top it was twice as bright
        // through the whole charge, so full charge showed as one more layer switching on, not as Prime's flash
        GLES30.GlEnable(CullFaceCap);
        GLES30.GlFrontFace(GLES30.GlCcw);
        foreach (RetroModelParticle m in particles)
        {
            if (m.Color.W <= 0.002f) continue;
            if (m.Model == 0 && m.Texture != 0) // (a square of a texture: Echoes' orb has them)
            {
                int q = 0;
                Quad(ref q, m.Transform * vp, new Vector3(-0.5f, 0, -0.5f), new Vector3(0.5f, 0, -0.5f), new Vector3(-0.5f, 0, 0.5f), new Vector3(0.5f, 0, 0.5f), m.Color, uv: m.Uv);
                if (held is float back) HoldBehindMuzzle(q, back);
                GLES30.GlDisable(CullFaceCap);
                DrawRun(m.Texture, m.Additive, q, alphaFrom: m.AlphaFrom);
                GLES30.GlEnable(CullFaceCap);
                continue;
            }
            if (!models.TryGetValue(m.Model, out PrimeGunEffects.Model? mesh)) continue;
            float[] v = mesh.Verts;
            int n = 0;
            while (_fxVerts.Length < v.Length * 2) Array.Resize(ref _fxVerts, _fxVerts.Length * 2);
            Matrix4 mvp = m.Transform * vp;
            for (int i = 0; i < v.Length; i += 5) VertAt(ref n, FxClip(mvp, new Vector3(v[i], v[i + 1], v[i + 2])), (v[i + 3], v[i + 4]), m.Color);
            if (held is float near) HoldBehindMuzzle(n, near);
            GLES30.GlCullFace(new Matrix3(mvp.Row0.Xyw, mvp.Row1.Xyw, mvp.Row2.Xyw).Determinant * mvp.Row3.W < 0 ? GLES30.GlBack : GLES30.GlFront);
            DrawRun(mesh.Texture, m.Additive || mesh.Added, n);
        }
        GLES30.GlCullFace(GLES30.GlBack);
        GLES30.GlDisable(CullFaceCap);
    }

    static Vector4 Tinted(Vector4 c, Vector3? tint)
        => tint is Vector3 t ? new Vector4(t * MathF.Max(c.X, MathF.Max(c.Y, c.Z)), c.W) : c;

    // _gunBoards, in their order; held: HoldBehindMuzzle's depth; tint: their brightness in this colour instead of their own
    // (start, end: only those of the list; end -1: to its end)
    void DrawGunBoards(in Matrix4 view, in Matrix4 proj, float? held, Vector3? tint, int start = 0, int end = -1)
    {
        Matrix4 vp = view * proj;
        var right = new Vector3(view.M11, view.M21, view.M31);
        var up = new Vector3(view.M12, view.M22, view.M32);
        var fwd = -new Vector3(view.M13, view.M23, view.M33);
        Vector3 cam = view.Inverted().Row3.Xyz;
        float linePx = 2f / 448f / MathF.Max(1e-3f, proj.M22); // a pixel of Prime's 448-line picture at distance 1
        Span<RetroBillboard> boards = CollectionsMarshal.AsSpan(_gunBoards)[start..(end < 0 ? _gunBoards.Count : end)];
        _gunCopied = false;
        for (int from = 0; from < boards.Length;)
        {
            ref readonly RetroBillboard first = ref boards[from];
            RetroBlend mode = first.Mode;
            int n = 0, i = from;
            for (; i < boards.Length && boards[i].Texture == first.Texture && boards[i].Mode == mode && boards[i].AlphaFrom == first.AlphaFrom
                && boards[i].Glow == first.Glow && (i == from || !first.Behind && !boards[i].Behind); i++)
            {
                ref readonly RetroBillboard bb = ref boards[i];
                Vector4 col = Tinted(bb.Color, tint);
                if (bb.LineWidthPx > 0)
                {
                    // the streaks drawn into the ball (as DrawHyperFx's LINE: the picture's first corner at the start, its last
                    // at the end)
                    Vector3 d = bb.LineEnd - bb.Position;
                    if (d.LengthSquared < 1e-10f) continue;
                    Vector3 side = Vector3.Cross(d, cam - (bb.Position + bb.LineEnd) / 2);
                    side = side.LengthSquared > 1e-12f ? side.Normalized() : right;
                    Vector3 sa = side * (bb.LineWidthPx * 0.5f * linePx * (cam - bb.Position).Length);
                    Vector3 sb = side * (bb.LineWidthPx * 0.5f * linePx * (cam - bb.LineEnd).Length);
                    Vector4 uv = bb.Uv == default ? new Vector4(0, 0, 1, 1) : bb.Uv;
                    while ((n + 6) * 10 > _fxVerts.Length) Array.Resize(ref _fxVerts, _fxVerts.Length * 2);
                    Vert(ref n, vp, bb.Position + sa, (uv.X, uv.Y), col); Vert(ref n, vp, bb.LineEnd + sb, (uv.Z, uv.W), col);
                    Vert(ref n, vp, bb.Position - sa, (uv.X, uv.Y), col); Vert(ref n, vp, bb.Position - sa, (uv.X, uv.Y), col);
                    Vert(ref n, vp, bb.LineEnd + sb, (uv.Z, uv.W), col); Vert(ref n, vp, bb.LineEnd - sb, (uv.Z, uv.W), col);
                }
                else if (bb.Fore != Vector3.Zero)
                {
                    Vector3 f = bb.Fore / 2, r = Vector3.Cross(bb.Fore, fwd) * bb.Width / 2;
                    if (bb.FullWidth && r.LengthSquared > 1e-14f) r *= bb.Fore.Length * bb.Width / 2 / r.Length;
                    Quad(ref n, vp, bb.Position - f + r, bb.Position + f + r, bb.Position - f - r, bb.Position + f - r, col, uv: bb.Uv);
                }
                else
                {
                    float rad = MathHelper.DegreesToRadians(bb.Rotation);
                    float c = MathF.Cos(rad) * bb.Size / 2, s = MathF.Sin(rad) * bb.Size / 2;
                    Vector3 ax = right * c + up * s, ay = -right * s + up * c;
                    Quad(ref n, vp, bb.Position - ax + ay, bb.Position + ax + ay, bb.Position - ax - ay, bb.Position + ax - ay, col, uv: bb.Uv);
                }
            }
            if (held is float back) HoldBehindMuzzle(n, back);
            if (n > 0 && first.Behind) DrawThroughBoard(first, mode, n);
            else if (n > 0)
            {
                DrawRun(first.Texture, mode, n, alphaFrom: tint != null ? FxGrey : first.AlphaFrom);
                if (_pbOn && (first.Glow > 0 || mode == RetroBlend.AddOne)) PrimeBloomKeep(first.Texture, first.AlphaFrom, mode == RetroBlend.AddOne ? -1 : first.Glow, n); // (CampaignRenderer.PrimeBloom.cs)
            }
            from = i;
        }
    }

    // Corruption's arcs out of the light beams, as DrawHyperFx draws its lightning: lines so many pixels of a 448-line picture
    // wide, the texture's part running along them, blended as the arc says
    void DrawGunArcs(in Matrix4 view, in Matrix4 proj, Vector3? tint)
    {
        Matrix4 vp = view * proj;
        Vector3 cam = view.Inverted().Row3.Xyz, right = new(view.M11, view.M21, view.M31);
        float linePx = 2f / 448f / MathF.Max(1e-3f, proj.M22);
        foreach (RetroElectric.Line line in _gunArcs)
        {
            Vector3[] pts = line.Points;
            Vector4 col = Tinted(line.Color, tint), uv = line.Uv;
            Vector3 Side(int k)
            {
                Vector3 to = cam - pts[k], side = Vector3.Cross(pts[Math.Min(k + 1, pts.Length - 1)] - pts[Math.Max(k - 1, 0)], to);
                return (side.LengthSquared > 1e-14f ? side.Normalized() : right) * (line.WidthPx * 0.5f * linePx * to.Length);
            }
            (float, float) At(int k) => (MathHelper.Lerp(uv.X, uv.Z, k / (pts.Length - 1f)), MathHelper.Lerp(uv.Y, uv.W, k / (pts.Length - 1f)));
            int n = 0;
            while (pts.Length * 60 > _fxVerts.Length) Array.Resize(ref _fxVerts, _fxVerts.Length * 2);
            Vector3 sa = Side(0);
            for (int k = 0; k + 1 < pts.Length; k++)
            {
                Vector3 a = pts[k], b = pts[k + 1], sb = Side(k + 1);
                (float U, float V) ta = At(k), tb = At(k + 1);
                Vert(ref n, vp, a + sa, ta, col); Vert(ref n, vp, b + sb, tb, col); Vert(ref n, vp, a - sa, ta, col);
                Vert(ref n, vp, a - sa, ta, col); Vert(ref n, vp, b + sb, tb, col); Vert(ref n, vp, b - sb, tb, col);
                sa = sb;
            }
            DrawRun(line.Texture, line.Blend, n, white: line.Texture == 0, alphaFrom: tint != null && line.Texture != 0 ? FxGrey : (byte)0);
        }
    }

    // a sprite the room shows through (Echoes' and Corruption's CIND / TIND): the finished picture behind it, bent by the
    // texture's alpha (across) and brightness (down), 128 for none, one pixel of a 448-line picture a step, never past the
    // sprite's own square; times the sprite's texture and colour. The picture is copied once for the sprites of a draw
    int _gtProg, _gtFbo, _gtTex, _gtW, _gtH, _gtArea, _gtSize, _gtStep, _gtSteam;
    // the steam off the muzzle: the middle of the barrel's end (pixels), half its width there; 0: not steam
    Vector2 _steamAt;
    float _steamWide;
    bool _gtBroken, _gunCopied;

    void GunFxGlReset()
    {
        _gtProg = _gtFbo = _gtTex = _gtW = _gtH = 0;
        _gtBroken = false;
    }

    void DrawThroughBoard(in RetroBillboard bb, RetroBlend mode, int n)
    {
        if (_gtBroken) return;
        (int vx, int vy, int w, int h) = GLES30.Viewport();
        if (w < 16 || h < 16) return;
        // the sprite's square on the screen, in pixels of the picture
        float x0 = w, y0 = h, x1 = 0, y1 = 0;
        for (int i = 0; i < n; i++)
        {
            float cw = _fxVerts[i * 10 + 3];
            if (cw <= 1e-5f) return;
            float x = (_fxVerts[i * 10] / cw + 1) * 0.5f * w, y = (_fxVerts[i * 10 + 1] / cw + 1) * 0.5f * h;
            (x0, y0, x1, y1) = (MathF.Min(x0, x), MathF.Min(y0, y), MathF.Max(x1, x), MathF.Max(y1, y));
        }
        (x0, y0, x1, y1) = (MathF.Max(0, x0), MathF.Max(0, y0), MathF.Min(w, x1), MathF.Min(h, y1));
        if (x1 - x0 < 1 || y1 - y0 < 1) return;
        if (!GunFxCopy(vx, vy, w, h)) return;
        if (FxTexture(bb.Texture) is not int tex || bb.Warp != 0 && FxTexture(bb.Warp) == null) return;
        int warp = bb.Warp != 0 ? FxTexture(bb.Warp)!.Value : 0;
        DrawBent(x0 + 0.5f, y0 + 0.5f, x1 - 0.5f, y1 - 0.5f, vx, vy, w, h, bb.WarpHalf ? 2 : 1, warp, tex, mode, n);
    }

    // _fxVerts' first n with the copied picture (GunFxCopy) behind them showing through, taken from inside the area, bent by the
    // texture warp (0: not bent), steps pixels of a 448-line picture for each of its levels, across times that sideways
    void DrawBent(float x0, float y0, float x1, float y1, int vx, int vy, int w, int h, float steps, int warp, int tex, RetroBlend mode, int n, float across = 1)
    {
        GLES30.GlUseProgram(_gtProg);
        GLES30.GlUniform4f(_gtArea, x0, y0, x1, y1);
        GLES30.GlUniform4f(_gtSize, vx, vy, w, h);
        float step = warp != 0 ? steps * 255f * h / 448f : 0;
        GLES30.GlUniform4f(_gtStep, step * across, step, 0, 0);
        GLES30.GlUniform4f(_gtSteam, _steamAt.X, _steamAt.Y, _steamWide, 0);
        GLES30.GlBindSampler(1, 0);
        GLES30.GlBindSampler(2, 0);
        GLES30.GlActiveTexture(GLES30.GlTexture0 + 1);
        GLES30.GlBindTexture(GLES30.GlTexture2d, _gtTex);
        GLES30.GlActiveTexture(GLES30.GlTexture0 + 2);
        GLES30.GlBindTexture(GLES30.GlTexture2d, warp != 0 ? warp : _fxWhite);
        GLES30.GlActiveTexture(GLES30.GlTexture0);
        DrawRun(0, mode, n, gl: tex);
        GLES30.GlUseProgram(_fxProg);
    }

    bool GunFxCopy(int vx, int vy, int w, int h)
    {
        if (_gunCopied) return true;
        int screen = GLES30.DrawFramebuffer();
        var ids = new int[1];
        if (_gtProg == 0)
        {
            _gtProg = CampaignGlCache.Program(FxVert, GunThroughFrag, "Prime cannon effects (the room through them)");
            if (_gtProg == 0)
            {
                _gtBroken = true;
                return false;
            }
            GLES30.GlUseProgram(_gtProg);
            foreach ((string name, int unit) in new[] { ("uTex", 0), ("uRoom", 1), ("uBend", 2) }) GLES30.GlUniform1i(GLES30.GlGetUniformLocation(_gtProg, name), unit);
            _gtArea = GLES30.GlGetUniformLocation(_gtProg, "uArea");
            _gtSize = GLES30.GlGetUniformLocation(_gtProg, "uSize");
            _gtStep = GLES30.GlGetUniformLocation(_gtProg, "uStep");
            _gtSteam = GLES30.GlGetUniformLocation(_gtProg, "uSteam");
        }
        GLES30.GlActiveTexture(GLES30.GlTexture0);
        if (w != _gtW || h != _gtH)
        {
            if (_gtTex != 0) GLES30.GlDeleteTextures(1, new[] { _gtTex }, 0);
            GLES30.GlGenTextures(1, ids, 0);
            _gtTex = ids[0];
            GLES30.GlBindTexture(GLES30.GlTexture2d, _gtTex);
            GLES30.GlTexImage2D(GLES30.GlTexture2d, 0, GLES30.GlRgba, w, h, 0, GLES30.GlRgba, GLES30.GlUnsignedByte, (byte[]?)null);
            GLES30.GlTexParameteri(GLES30.GlTexture2d, GLES30.GlTextureMinFilter, GLES30.GlLinear);
            GLES30.GlTexParameteri(GLES30.GlTexture2d, GLES30.GlTextureMagFilter, GLES30.GlLinear);
            GLES30.GlTexParameteri(GLES30.GlTexture2d, GLES30.GlTextureWrapS, GLES30.GlClampToEdge);
            GLES30.GlTexParameteri(GLES30.GlTexture2d, GLES30.GlTextureWrapT, GLES30.GlClampToEdge);
            if (_gtFbo == 0)
            {
                GLES30.GlGenFramebuffers(1, ids, 0);
                _gtFbo = ids[0];
            }
            GLES30.GlBindFramebuffer(GLES30.GlFramebuffer, _gtFbo);
            GLES30.GlFramebufferTexture2D(GLES30.GlFramebuffer, GLES30.GlColorAttachment0, GLES30.GlTexture2d, _gtTex, 0);
            int status = GLES30.GlCheckFramebufferStatus(GLES30.GlFramebuffer);
            GLES30.GlBindFramebuffer(GLES30.GlFramebuffer, screen);
            if (status != GL_FRAMEBUFFER_COMPLETE)
            {
                Log.Error("MPHView", $"cannon effects' copy {w}x{h} incomplete (0x{status:X}); left out");
                _gtBroken = true;
                return false;
            }
            (_gtW, _gtH) = (w, h);
        }
        bool scissor = GLES30.ScissorOn();
        if (scissor) GLES30.GlDisable(GLES30.GlScissorTest);
        GLES30.GlBindFramebuffer(GLES30.GlReadFramebuffer, screen);
        GLES30.GlBindFramebuffer(GLES30.GlDrawFramebuffer, _gtFbo);
        GLES30.GlBlitFramebuffer(vx, vy, vx + w, vy + h, 0, 0, w, h, GLES30.GlColorBufferBit, GLES30.GlNearest);
        GLES30.GlBindFramebuffer(GLES30.GlFramebuffer, screen);
        GLES30.GlViewport(vx, vy, w, h);
        if (scissor) GLES30.GlEnable(GLES30.GlScissorTest);
        return _gunCopied = true;
    }

    const string GunThroughFrag = "#version 300 es\nprecision highp float;\nuniform sampler2D uTex, uRoom, uBend;\n"
        + "uniform vec4 uArea, uSize, uStep, uSteam;\nin vec2 vUv;\nin vec4 vCol;\nout vec4 fragColor;\n"
        + "void main() {\n vec2 bend = (texture(uBend, vUv).ar - 128.0 / 255.0) * uStep.xy;\n"
        + " vec2 at = clamp(gl_FragCoord.xy - uSize.xy + vec2(bend.x, -bend.y), uArea.xy, uArea.zw);\n"
        + " fragColor = texture(uTex, vUv) * vCol * vec4(texture(uRoom, at / uSize.zw).rgb, 1.0);\n"
        // (up the screen from the barrel's end: no wider than it there, a third of a pixel more on each side for every pixel
        // up; below its middle only within its round end)
        + " if (uSteam.z > 0.0) {\n  vec2 d = gl_FragCoord.xy - uSize.xy - uSteam.xy;\n"
        + "  float wide = uSteam.z + 0.35 * max(d.y, 0.0);\n"
        + "  fragColor.a *= 1.0 - smoothstep(0.55 * wide, wide, length(vec2(d.x, min(d.y, 0.0))));\n }\n}\n";

    // the shafts of light out of the cannon while it charges, after the gun as Prime draws them, so the gun's own shape hides
    // what is behind it; in the weapon's colour for every beam but the Power Beam, as the cannon's lights are (_gunTint)
    void DrawPrimeGunBeams(Scene scene, bool over = false)
    {
        if (s_gunOff == "all" || _primeBeamsOff || !_gunActive || GunWaitsForWarp || _host == null || _host.Player.HostSeated) return;
        if (_gun is not { Effects: { BeamsOn: true } fx } gun || gun.Viewmodel.Driver is not PrimeGunDriver { HasElbow: true } driver) return;
        if (!FxGl()) return;
        Matrix4 view = GunView(scene), proj = PrimeGunProjection(scene, driver), vp = view * proj;
        _gunFxModels.Clear();
        _gunBoards.Clear();
        _gunArcs.Clear();
        fx.CollectBeams(driver.ElbowFxMatrix(view, PrimeGunDepth(driver, view)), _gunFxModels, _gunBoards, _gunArcs);
        if (_gunFxModels.Count == 0 && _gunBoards.Count == 0 && _gunArcs.Count == 0) return;
        BeginGunFx(depthTest: true);
        Vector3 tint = _gunTint / MathF.Max(0.01f, MathF.Max(_gunTint.X, MathF.Max(_gunTint.Y, _gunTint.Z)));
        foreach (RetroModelParticle m in _gunFxModels)
        {
            if (m.Model != 0 || m.Color.W <= 0.002f) continue; // (all squares of a texture in the particle's XZ plane, laid as DrawTurretSquares)
            Vector4 c = m.Color;
            if (fx.BeamsTinted) c = new Vector4(tint * MathF.Max(c.X, MathF.Max(c.Y, c.Z)), c.W);
            int n = 0;
            Quad(ref n, m.Transform * vp, new Vector3(-0.5f, 0, -0.5f), new Vector3(0.5f, 0, -0.5f), new Vector3(-0.5f, 0, 0.5f), new Vector3(0.5f, 0, 0.5f), c, uv: m.Uv);
            DrawRun(m.Texture, m.Additive, n, alphaFrom: fx.BeamsTinted ? FxGrey : m.AlphaFrom);
        }
        if (_gunBoards.Count > 0) DrawGunBoards(view, proj, null, fx.BeamsTinted ? tint : null);
        if (_gunArcs.Count > 0) DrawGunArcs(view, proj, fx.BeamsTinted ? tint : null);
        EndGunFx(over);
    }

    void BeginGunFx(bool depthTest)
    {
        GLES30.GlUseProgram(_fxProg);
        GLES30.GlBindVertexArray(_fxVao);
        GLES30.GlBindBuffer(GLES30.GlArrayBuffer, _fxVbo);
        GLES30.GlActiveTexture(GLES30.GlTexture0);
        GLES30.GlEnable(GLES30.GlBlend);
        if (depthTest) GLES30.GlEnable(GLES30.GlDepthTest); else GLES30.GlDisable(GLES30.GlDepthTest);
        GLES30.GlDepthFunc(GLES30.GlLequal);
        GLES30.GlDepthMask(false);
        GLES30.GlDisable(CullFaceCap);
    }

    void EndGunFx(bool over)
    {
        GLES30.GlEnable(GLES30.GlDepthTest);
        GLES30.GlDepthMask(over);
        GLES30.GlDepthFunc(over ? GLES30.GlLess : GLES30.GlLequal);
        GLES30.GlBlendFunc(GLES30.GlSrcAlpha, GLES30.GlOneMinusSrcAlpha);
        GLES30.GlBindVertexArray(0);
        GLES30.GlUseProgram(_program);
    }

    void HoldBehindMuzzle(int verts, float held)
    {
        for (int i = 0; i < verts; i++)
        {
            int o = i * 10;
            float w = _fxVerts[o + 3];
            if (w > 0 && _fxVerts[o + 2] < held * w) _fxVerts[o + 2] = held * w;
        }
    }
}
