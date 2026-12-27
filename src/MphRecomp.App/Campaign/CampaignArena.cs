using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using MphRead;
using MphRead.Entities;
using MphRead.Rendering;
using MphRecomp.Anim;
using MphRecomp.Arenas;
using MphRecomp.Assets;
using MphRecomp.Render;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// An imported Echoes arena drawn with its own look (docs/MP2_MULTIPLAYER_IMPORT.md phase 2): the mesh, Retro
// materials and textures ArenaHdWriter put in _archives/<archive>/hd/, through the GX-TEV shader the HD suit and the
// Prime guns use (plus a second UV set: lightmaps read TEX0, the surfaces TEX1). Opaque materials draw with the opaque
// items (passes 1 and 4 of the frame), blended ones after the translucent passes; the area's sky (if it has one) after
// the opaque world at the far plane, around the camera, in pass 1; the weapon crates that are up (EchoesCrates) after the
// opaque world, the bundle's prop model at each; the breakables that are up (EchoesBreakables) with them, each its own
// placed model; the Dark Water surfaces with the blended materials. Single-mip textures (the lightmap atlases) get no mipmaps. Once it's ready the DS stand-in room
// model is hidden (RoomEntity.Hidden: collision, room parts and everything else stay MphRead's). If the bundle is
// missing or GL fails, the stand-in simply stays.
internal sealed partial class CampaignRenderer
{
    ArenaHdDraw? _arenaHd;
    Task<ArenaHdDraw?>? _arenaHdLoad;
    // Shooting Gallery's turret, its hologram and the slot's ring (EchoesTurret.ImportLook), with their lights
    (TurretLook Look, CrateLight? Light, CrateLight? Holo, CrateLight? Ring)? _turretLook;
    int _arenaHdRoom = -1;
    // the arena's CPU time on the GL thread, its share of MPHPerf's "draw": one MPHArena line every 2 s
    readonly double[] _arenaMs = new double[3];
    double _arenaFrameMs, _arenaMaxMs;
    int _arenaFrames;
    long _arenaLogAt;

    // GL thread, from the frame's passes: pass 0 = the opaque materials, 1 = the blended ones
    void DrawArena(Scene scene, int pass, int restoreDepthFunc)
    {
        if (_host == null || scene != _host.Scene) return;
        BeginArenaHd();
        if (_arenaHd == null)
        {
            if (_arenaHdLoad == null || !_arenaHdLoad.IsCompleted) return;
            _arenaHd = _arenaHdLoad.Result;
            _arenaHdLoad = null;
            if (_arenaHd == null) return;
        }
        ArenaHdDraw hd = _arenaHd;
        ArenaWatch(hd);
        if (!hd.Warm(pass == 0 ? 3 : 0)) return;   // GL objects a few ms per frame; the stand-in draws meanwhile
        if (hd.Failed) return;
        if (scene.Room is RoomEntity room) room.Hidden = true;
        DrawArenaReady(scene, hd, pass, restoreDepthFunc);
    }

    // after a replay's jump (MatchReplay.AfterRestore), before its first step builds a draw list: else the stand-in room was
    // drawn over the HD arena for one picture (owner 2026-12-26, "it would redraw the map")
    void HideArenaStandIn()
    {
        if (_arenaHd is { Failed: false } hd && hd.Warm(0) && _host?.Scene.Room is RoomEntity room) room.Hidden = true;
    }

    // the room's HD bundle read started on a worker (once per room)
    void BeginArenaHd()
    {
        if (_host == null) return;
        if (_arenaHdRoom != _host.RoomId)
        {
            _arenaHdRoom = _host.RoomId;
            _arenaHd = null;
            _arenaHdLoad = null;
            _turretLook = null;
            RoomMetadata? meta = Metadata.GetRoomById(_host.RoomId, noThrow: true);
            if (meta != null && ArenaHdDirFor(meta) is string dir)
            {
                _arenaHdLoad = (_menuBackdrop ? TakeArenaHdAhead(dir) : null) ?? Task.Run(() => ArenaHdDraw.TryLoad(dir));
                if (EchoesTurret.LoadLook(dir) is { } look)
                {
                    _turretLook = (look, EchoesTurret.Light(look.Ambient, look.Lights), EchoesTurret.Light(look.HoloAmbient, look.HoloLights),
                        EchoesTurret.Light(look.RingAmbient, look.RingLights));
                }
            }
        }
    }

    static string? ArenaHdDirFor(RoomMetadata meta) =>
        EchoesArena.IsEchoesRoom(meta.Name) && meta.Archive is string archive
            ? EchoesArena.HdDir(meta.Name) ?? Path.Combine(Paths.FileSystem, "_archives", archive, ArenaHdWriter.Dir)
            : null;

    // the menus' next arena backdrop's HD bundle, read on a worker while a game's pause menu is up (MenuArenaBackdrop.
    // ReadAhead), so the menus' first frame back from the game has only its GL objects to make (owner 11-22: back from a
    // game as instant as launch; Crossfire Chaos's read was 79 ms of that frame on the Odin). No GL in the read.
    static (string Dir, Task<ArenaHdDraw?> Load)? s_arenaHdAhead;

    public static void ReadArenaHdAhead(string arena)
    {
        s_arenaHdAhead = null;
        if (Metadata.GetRoomByName(arena).Item1 is not RoomMetadata meta || ArenaHdDirFor(meta) is not string dir) return;
        s_arenaHdAhead = (dir, Task.Run(() => ArenaHdDraw.TryLoad(dir)));
    }

    public static void DropArenaHdAhead() => s_arenaHdAhead = null;

    static Task<ArenaHdDraw?>? TakeArenaHdAhead(string dir)
    {
        if (s_arenaHdAhead is not { } ahead || ahead.Dir != dir) return null;
        s_arenaHdAhead = null;
        return ahead.Load;
    }

    // GL thread, before a room's first frame (OnSurfaceChanged): the HD bundle read and its GL objects made now, so the
    // match opens on the finished arena, not the DS stand-in with the textures popping in a moment later (owner 11-06:
    // "see like an undetailed view, then textures load in ... can we eliminate all of this"). Adds the load's own time
    // (Odin ~140 ms) to the start; DrawArena's per-frame warm-up stays for anything that misses this.
    void FinishArenaHdNow()
    {
        BeginArenaHd();
        if (_arenaHd == null && _arenaHdLoad != null)
        {
            _arenaHd = _arenaHdLoad.Result;
            _arenaHdLoad = null;
        }
        if (_arenaHd == null) return;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        using (MphRecomp.Diagnostics.CrashCrumb.Step($"arena HD GL warm-up before the first frame ({_host?.Scene.Room?.Meta.Name ?? "?"})")) // (12-10)
        {
            _arenaHd.Warm(30_000);
        }
        if (!_arenaHd.Failed && _host?.Scene.Room is RoomEntity room) room.Hidden = true;
        Log.Info("MPHArena", $"arena: ready before the first frame (GL warm-up {sw.ElapsedMilliseconds} ms)");
    }

    void DrawArenaReady(Scene scene, ArenaHdDraw hd, int pass, int restoreDepthFunc)
    {
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        // the sky only with the frame's first opaque pass (the one restoring LESS); the depth rebuild has colour masked
        bool first = pass == 0 && restoreDepthFunc == GLES30.GlLess;
        if (first) ArenaPerfFrame();
        // (dev: the PC host's held ON/OFF shots, FramePacing.DevHold: the textures' clock held too, so redraws match)
        if (FramePacing.DevHold) _clock.Stop(); else if (!_clock.IsRunning) _clock.Start();
        hd.Draw(scene.ViewMatrix, scene.PerspectiveMatrix, pass, _clock.Elapsed.TotalSeconds, sky: first);
        if (pass == 0) DrawCrates(scene, hd, depthOnly: !first);
        // the props' blended and additive parts (Mining Plaza's lens glass, the lore hologram, glowing crate parts) after
        // every opaque thing: drawn with the opaque pass and writing no depth, the holiday snow and the players painted
        // over them (owner 11-21)
        // (not in the fixes-only release: a public build draws every part in one go below, as before, until the owner has
        // checked the new order)
        // (12-01: moved later again, DrawArenaGlass: the effects drawn after this pass still painted over the lenses)
        bool propsSplit = true; // (every build since 0.6.0-beta: the owner passed it, Beta 6 walk 4)
        // (an arena with Echoes water keeps them here, under the water's view tint and the pickups drawn over it)
        if (pass == 1 && _crates.Count > 0 && propsSplit)
        {
            if (PlayerEntity.HostWater == null && s_glassLate) _glassHd = hd;
            else hd.DrawProps(scene.ViewMatrix, scene.PerspectiveMatrix, _clock.Elapsed.TotalSeconds, _crates, ArenaHdDraw.PropParts.Blended);
        }
        // the occupant's see-through turret after the arena's blended surfaces (water, glass) and the crates: drawn with
        // the opaque pass and writing no depth, the water and the crates painted over it (owner 10-16)
        // (turned with the step's aim, so seen with the step's view: it rides the camera under smooth frames)
        if (pass == 1 && _seatShell.Count > 0) hd.DrawProps(GunView(scene), scene.PerspectiveMatrix, _clock.Elapsed.TotalSeconds, _seatShell);
        // the turret effects' model particles (all additive) last of all: drawn with the opaque pass the water and glass
        // blended over them (the firing rods washed out, the grates showing through: owner 10-16), and the shell's quarter
        // alpha would dim them
        if (pass == 1 && _turretFxProps.Count > 0) hd.DrawProps(scene.ViewMatrix, scene.PerspectiveMatrix, _clock.Elapsed.TotalSeconds, _turretFxProps);
        ArenaGl.UseProgram(_program);
        ArenaGl.BindVertexArray(0);
        ArenaGl.ActiveTexture(GLES30.GlTexture0);
        ArenaGl.Enable(GLES30.GlBlend);
        ArenaGl.BlendFunc(GLES30.GlSrcAlpha, GLES30.GlOneMinusSrcAlpha);
        ArenaGl.Disable(CullFaceCap);
        ArenaGl.DepthMask(pass == 0);
        ArenaGl.DepthFunc(restoreDepthFunc);
        double ms = System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        _arenaMs[first ? 0 : pass == 0 ? 1 : 2] += ms;
        _arenaFrameMs += ms;
    }

    // the props' blended parts (Mining Plaza's lens glass, the lore hologram, glowing crate parts), after everything else
    // in the room: the falling snow, the beams' and the Prime effects and the suits' see-through parts all draw after the
    // arena's blended pass writing no depth, so drawn at that pass the glass let them paint over it from behind (owner
    // 12-01: "the stack of three lenses ... drawing on top of the lens instead of through"). Retro sorts its see-through
    // surfaces and particles together, back to front; the props here are sorted back to front among themselves (the
    // three lenses over each other), and the effects come first. Set by the blended pass (DrawArenaReady)
    ArenaHdDraw? _glassHd;
    // (MPH_GLASS_LATE=0: the 11-21 order, for the perf ON/OFF check)
    static readonly bool s_glassLate = Environment.GetEnvironmentVariable("MPH_GLASS_LATE") != "0";
    Vector3 _glassEye;
    Comparison<(Matrix4 Model, bool Flash, CrateLight? Light, int Pass, float Fade, Vector3? Tint)>? _glassFar;

    void DrawArenaGlass(Scene scene)
    {
        if (_glassHd is not { } hd) return;
        _glassHd = null;
        if (_host == null || scene != _host.Scene || hd.Failed || _crates.Count == 0) return;
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        _glassEye = scene.CameraPosition;
        _glassFar ??= (a, b) => (b.Model.ExtractTranslation() - _glassEye).LengthSquared.CompareTo((a.Model.ExtractTranslation() - _glassEye).LengthSquared);
        _crates.Sort(_glassFar);
        hd.DrawProps(scene.ViewMatrix, scene.PerspectiveMatrix, _clock.Elapsed.TotalSeconds, _crates, ArenaHdDraw.PropParts.Blended);
        ArenaGl.UseProgram(_program);
        ArenaGl.BindVertexArray(0);
        ArenaGl.ActiveTexture(GLES30.GlTexture0);
        ArenaGl.Enable(GLES30.GlBlend);
        ArenaGl.BlendFunc(GLES30.GlSrcAlpha, GLES30.GlOneMinusSrcAlpha);
        ArenaGl.Disable(CullFaceCap);
        ArenaGl.DepthMask(false);
        ArenaGl.DepthFunc(GLES30.GlLequal);
        double ms = System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        _arenaMs[2] += ms;
        _arenaFrameMs += ms;
    }

    // how much of Echoes' underwater fog colour covers the view under water
    const float UnderwaterTint = 0.35f;

    // the camera is inside Pipeline's water (Echoes movement's boxes, PlayerEntity.HostWater) or a map maker water volume
    // (PlayerEntity.HostSwimWater): the view is tinted (DrawArenaUnderwater)
    bool ArenaUnderwater(Scene scene)
    {
        bool swim = PlayerEntity.HostSwimWater;
        if (_host == null || scene != _host.Scene || !swim && (_arenaHd == null || _arenaHd.Failed)) return false;
        return (PlayerEntity.HostEchoesMoves || swim) && PlayerEntity.HostWater is { } water && InWater(water, scene.CameraPosition);
    }

    // the player's middle is on the other side of the water's surface from the camera (in it with the camera out, or the
    // other way round); false without water. The solid parts write depth, so what's drawn before the surface is covered
    // where the surface is in front of the body and kept where the body is in front of it
    bool AcrossWater(Scene scene, PlayerEntity p)
    {
        if (PlayerEntity.HostWater is not { } water || !(PlayerEntity.HostEchoesMoves || PlayerEntity.HostSwimWater)) return false;
        Vector3 mid = p.Position;
        if (!p.IsAltForm) mid.Y += (Fixed.ToFloat(p.Values.MinPickupHeight) + Fixed.ToFloat(p.Values.MaxPickupHeight)) / 2;
        return InWater(water, mid) != InWater(water, scene.CameraPosition);
    }

    // the suits' and skins' see-through and glowing parts of the seats across the surface (AcrossWater), before the arena's
    // blended surfaces: drawn after them with the other seats' they stayed whole over the water while the body faded into
    // it (owner 12-23, Dark Samus's shoulders in Pipeline). In the back layer's state, left as it was
    void DrawSeatsAcrossWater(Scene scene)
    {
        if (PlayerEntity.HostWater == null || _host == null || scene != _host.Scene) return;
        bool any = false;
        foreach (PlayerEntity p in PlayerEntity.Players) any |= p != null && AcrossWater(scene, p);
        if (!any) return;
        DrawSuit(scene, SuitPass.Translucent, across: true);
        DrawSuit(scene, SuitPass.Additive, across: true);
        if (_skins.Count > 0 || _bodies.Count > 0)
        {
            bool drew = DrawSkinSeats(scene, SuitPass.Translucent, across: true);
            drew |= DrawSkinSeats(scene, SuitPass.Additive, across: true);
            if (drew) RestoreMphGl();
        }
        GLES30.GlDepthMask(false);
        GLES30.GlDepthFunc(GLES30.GlLequal);
    }

    // under water (ArenaUnderwater) the view takes Echoes' underwater fog colour (WATR UnderwaterFogColor): after everything
    // in the room, the suits' and skins' see-through parts too, under the HUD. The map maker's water volumes (no Echoes look
    // of their own) take the same tint
    void DrawArenaUnderwater()
    {
        if (DrawPrime1Underwater()) return; // Prime 1 rooms: their own fog colour + multiply filter (CampaignRenderer.Prime1Fx.cs)

        float[] fog = EchoesArena.WaterFog;
        GLES30.GlDisable(GLES30.GlDepthTest);
        GLES30.GlUseProgram(_hudProgram);
        GLES30.GlBindVertexArray(_hudVao);
        GLES30.GlUniform1f(HU("view_width"), _width);
        GLES30.GlUniform1f(HU("view_height"), _height);
        GLES30.GlUniform4f(HU("fade_color"), fog[0], fog[1], fog[2], UnderwaterTint);
        DrawHudQuad(-1, 1, 1, -1);
        GLES30.GlUniform4f(HU("fade_color"), 0, 0, 0, 0);
        GLES30.GlUseProgram(_program);
        GLES30.GlBindVertexArray(0);
        GLES30.GlEnable(GLES30.GlDepthTest);
    }

    // the item pickups held out of the room's layers while Echoes water is up, drawn after the water (WaterPickups)
    readonly List<RenderItem> _pickOpaque = new(), _pickTrans = new(), _restOpaque = new(), _restDecal = new(), _restTrans = new();

    // with Echoes water in the arena, item pickups (health, ammo, weapons) leave the room's layers and draw after the
    // water's surface and the underwater tint (DrawWaterPickups): a pickup always looks as it does next to it above
    // water, from either side of the surface (owner 10-31: through the surface a health pickup's glow was lost). False
    // (lists untouched) anywhere else.
    bool SplitWaterPickups(Scene scene, ref IReadOnlyList<RenderItem> opaque, ref IReadOnlyList<RenderItem> decal,
        ref IReadOnlyList<RenderItem> trans)
    {
        _pickOpaque.Clear();
        _pickTrans.Clear();
        if (_host == null || scene != _host.Scene || _arenaHd == null || _arenaHd.Failed) return false;
        if (!PlayerEntity.HostEchoesMoves || PlayerEntity.HostWater == null) return false;
        static bool Pickup(RenderItem item) => item.HostOwner is ItemInstanceEntity;
        bool any = false;
        for (int i = 0; i < opaque.Count && !any; i++) any = Pickup(opaque[i]);
        for (int i = 0; i < trans.Count && !any; i++) any = Pickup(trans[i]);
        if (!any) return false;
        static void Split(IReadOnlyList<RenderItem> all, List<RenderItem> rest, List<RenderItem>? picks)
        {
            rest.Clear();
            for (int i = 0; i < all.Count; i++)
            {
                if (!Pickup(all[i])) rest.Add(all[i]);
                else picks?.Add(all[i]);
            }
        }
        Split(opaque, _restOpaque, _pickOpaque);
        Split(decal, _restDecal, null); // (a pickup has no decal parts)
        Split(trans, _restTrans, _pickTrans);
        opaque = _restOpaque;
        decal = _restDecal;
        trans = _restTrans;
        return true;
    }

    // the held-out pickups (SplitWaterPickups) over the finished room, its water and tint, in the room's own phases
    // (LayeredDraw) against its depth: solids, then the see-through parts by stencil ownership, back layer then front
    void DrawWaterPickups(Scene scene)
    {
        GlesLayerGl gl = _layerGl;
        GLES30.GlUseProgram(_program);
        GLES30.GlEnable(GLES30.GlDepthTest);
        GLES30.GlEnable(GLES30.GlBlend);
        GLES30.GlBlendFunc(GLES30.GlSrcAlpha, GLES30.GlOneMinusSrcAlpha);
        gl.SetAlphaFilter(LayerAlphaFilter.SolidOnly);
        gl.SetColorWrites(true);
        gl.SetDepthWrites(true);
        gl.SetDepthFunc(LayerDepthFunc.Less);
        for (int i = 0; i < _pickOpaque.Count; i++) DrawItem(_pickOpaque[i], scene);
        if (_pickTrans.Count > 0)
        {
            gl.SetStencilTest(true);
            gl.SetStencilWriteMask(0xFF);
            GLES30.GlClearStencil(0);
            GLES30.GlClear(GLES30.GlStencilBufferBit);
            gl.SetAlphaFilter(LayerAlphaFilter.SeeThroughOnly);
            gl.SetDepthFunc(LayerDepthFunc.LessOrEqual);
            gl.SetDepthWrites(false);
            gl.SetColorWrites(false);
            gl.SetStencilOp(LayerStencilOp.Keep, LayerStencilOp.Keep, LayerStencilOp.Replace);
            for (int i = 0; i < _pickTrans.Count; i++)
            {
                gl.SetItemStencilFunc(LayerStencilFunc.Greater, _pickTrans[i].PolygonId, 0xFF);
                DrawItem(_pickTrans[i], scene);
            }
            gl.SetColorWrites(true);
            gl.SetStencilOp(LayerStencilOp.Keep, LayerStencilOp.Keep, LayerStencilOp.Keep);
            for (int i = 0; i < _pickTrans.Count; i++)
            {
                gl.SetItemStencilFunc(LayerStencilFunc.NotEqual, _pickTrans[i].PolygonId, 0xFF);
                DrawItem(_pickTrans[i], scene);
            }
            for (int i = 0; i < _pickTrans.Count; i++)
            {
                gl.SetItemStencilFunc(LayerStencilFunc.Equal, _pickTrans[i].PolygonId, 0xFF);
                DrawItem(_pickTrans[i], scene);
            }
            gl.SetStencilTest(false);
        }
        gl.SetAlphaFilter(LayerAlphaFilter.Off);
        gl.SetDepthWrites(true);
        GLES30.GlDisable(CullFaceCap);
    }

    readonly List<(Matrix4 Model, bool Flash, CrateLight? Light, int Pass, float Fade, Vector3? Tint)> _crates = new();
    // one Mining Plaza piece list, reused (its pillars/gate/crates fill it: no per-frame iterators, 2026-11-01)
    readonly List<(Matrix4 Model, int Pass, CrateLight? Light, float Fade)> _pieces = new();
    // the turret as its occupant sees it (see-through, no depth write): drawn last, with the blended pass (DrawArena)
    readonly List<(Matrix4 Model, bool Flash, CrateLight? Light, int Pass, float Fade, Vector3? Tint)> _seatShell = new();
    // the turret effects' model particles: drawn after the blended pass too (DrawArena)
    readonly List<(Matrix4 Model, bool Flash, CrateLight? Light, int Pass, float Fade, Vector3? Tint)> _turretFxProps = new();
    float _holoFade = -1, _ringFade = -1, _fadeAt;   // the turret's hologram/glow and slot ring, faded in and out (AddTurret)

    // Echoes' weapon crates that are up, spinning about the vertical (EchoesCrateEntity.Spin), and the breakables that
    // are up (their models placed already), red while just hit, lit as Echoes lights them there; with both opaque
    // passes (the depth rebuild has colour masked: depth only)
    void DrawCrates(Scene scene, ArenaHdDraw hd, bool depthOnly = false)
    {
        if (!hd.HasProps && !hd.HasPlaced) return;
        _crates.Clear();
        _seatShell.Clear();
        _turretFxProps.Clear();
        _presents.Clear();
        bool turret = false, crates = false;
        bool holiday = MphRecomp.Holiday.HolidaySnow.Enabled;
        foreach (EnemyInstanceEntity e in scene.GetEnemyInstanceEntities())
        {
            if (e is EchoesTurretEntity t)
            {
                if (hd.HasPlaced && _turretLook is { } look) AddTurret(look, t);
                turret = true;
                continue;
            }
            crates |= e is EchoesCrateEntity or MiningPlazaCrateEntity;
            if (e is EchoesCrateEntity { Up: true } c && hd.HasProps)
            {
                // HOLIDAY MODE: a present in its place (CampaignRenderer.HolidayPresents.cs)
                if (holiday) AddPresent(hd, Matrix4.CreateRotationY(c.Spin) * Matrix4.CreateTranslation(c.Position), ArenaHdWriter.PropPass, c.Flash, c.Light, 1, c.Position,
                    MphRecomp.Holiday.HolidayPresentModels.EchoesCrate);
                else _crates.Add((Matrix4.CreateRotationY(c.Spin) * Matrix4.CreateTranslation(c.Position), c.Flash, c.Light, ArenaHdWriter.PropPass, 1, null));
            }
            else if (e is EchoesBreakableEntity { Up: true } br && hd.HasPlaced)
            {
                _crates.Add((Matrix4.Identity, br.Flash, br.Light, br.Pass, 1, null));
            }
            else if (e is MiningPlazaPillarEntity pl && hd.HasPlaced)
            {
                // Mining Plaza's pillars: each piece standing, falling or fallen (its model placed standing)
                _pieces.Clear();
                pl.AddPieces(_pieces);
                foreach ((Matrix4 m, int pass, CrateLight? light, float fade) in _pieces) _crates.Add((m, false, light, pass, fade, null));
            }
            else if (e is MiningPlazaGateEntity gt && hd.HasPlaced)
            {
                // Mining Plaza's Luminoth gate: shut, lowering or open, and its holograms spinning until it opens
                _pieces.Clear();
                gt.AddPieces(_pieces);
                foreach ((Matrix4 m, int pass, CrateLight? light, float fade) in _pieces) _crates.Add((m, false, light, pass, fade, null));
            }
            else if (e is MainQuarryCraneEntity cr && hd.HasPlaced)
            {
                // Main Quarry's crane: at rest or swinging, the wall standing or broken
                _pieces.Clear();
                cr.AddPieces(_pieces);
                foreach ((Matrix4 m, int pass, CrateLight? light, float fade) in _pieces) _crates.Add((m, false, light, pass, fade, null));
            }
            else if (e is Prime1PlatformEntity pf && hd.HasPlaced)
            {
                // Monitor Station's round platform: on top, sinking under a player or rising back (Prime1Platform.cs)
                _pieces.Clear();
                pf.AddPieces(_pieces);
                foreach ((Matrix4 m, int pass, CrateLight? light, float fade) in _pieces) _crates.Add((m, false, light, pass, fade, null));
            }
            else if (e is MiningPlazaCrateEntity sc && hd.HasPlaced)
            {
                // Mining Plaza's sand crates: swaying, flinching (red flash) or growing back
                _pieces.Clear();
                sc.AddPieces(_pieces);
                foreach ((Matrix4 m, int pass, CrateLight? light, float fade) in _pieces)
                {
                    // HOLIDAY MODE: every breakable crate is a present (Mining Plaza's sand crates, Main Quarry's, Monitor
                    // Station's: owner 2026-11-30), one box and wrapping however the crate's frames sway
                    // (keyed by its middle, as its burst is: the entity's Position is zeroed)
                    // (only Mining Plaza's swaying sand plants, the crates with flinch frames, become the regular cube; Prime
                    // 1's crates keep their own box, so Main Quarry's tall crate is a tall present: owner 2026-12-01)
                    if (holiday) AddPresent(hd, m, sc.Spot.Ready.Length > 0 ? sc.Spot.Ready[0] : pass, sc.Flash, light, fade,
                        sc.Spot.Center.Length == 3 ? MiningPlazaCrates.V(sc.Spot.Center) : sc.Origin, PresentKind(sc.Spot), regular: sc.Spot.Flinch.Length > 0);
                    else _crates.Add((m, sc.Flash, light, pass, fade, null));
                }
            }
        }
        // the arena's static actor models (Spires' pillars: solid in the collision, not in the render mesh; T6 N3)
        if (hd.HasPlaced && _host != null && !PerfOff.SkipStatics)
        {
            foreach ((int pass, CrateLight? light, EchoesArena.StaticSpot? spin) in EchoesStatics.For(_host.RoomId))
            {
                _crates.Add((spin != null ? EchoesStatics.Model(spin, _clock.Elapsed.TotalSeconds) : Matrix4.Identity, false, light, pass, 1, null));
            }
        }
        // the dev placer's props, and the placer's live preview of one (CampaignRenderer.PlacedProps.cs)
        if (hd.HasPlaced) AddPlacedProps(scene);
        // the turret off (LAN and online until it syncs): drawn lowered, as it waits
        if (!turret && hd.HasPlaced && _turretLook is { } idle) AddTurret(idle, null);
        // the turret effects' model particles (CampaignRenderer.TurretFx.cs)
        if (hd.HasPlaced) AddTurretModels(_crates, _turretFxProps);
        // the sand crates' flying pieces (CampaignRenderer.SandCrateFx.cs)
        if (hd.HasPlaced) AddSandBits(_crates);
        // (dev measuring, PerfOff skipprops: the colour pass left out)
        if (_crates.Count > 0 && !(PerfOff.SkipPropColour && !depthOnly)) hd.DrawProps(scene.ViewMatrix, scene.PerspectiveMatrix, _clock.Elapsed.TotalSeconds, _crates,
            ArenaHdDraw.PropParts.Opaque, depthOnly); // (the blended parts draw later, see the draw pass; every build since 0.6.0-beta)
        if (holiday) AddPresentBits(scene, _presents);
        if (_presents.Count > 0) hd.DrawPresents(scene.ViewMatrix, scene.PerspectiveMatrix, _presents);
        else if (holiday && crates && !depthOnly) hd.WarmPresents(); // (its crates aren't up yet: they come later)
    }

    // the turret's parts in its state's clip: lowered while free (the hologram spinning over it), rising as a player gets
    // in, raised (recoiling after a shot) and its barrel turned with the aim, lowering as they leave or it's destroyed; red
    // while just hit; the slot's ring while the slot is armed. The hologram and its glow fade in over 1 s when the turret
    // comes free and out over 0.2 s when it's taken, the ring in and out over 1 s (Echoes' fades on them: the actors'
    // alpha, drawn additive, so here their colour scaled). Its occupant sees the whole model at a quarter alpha, depth
    // written off: the turret RSO's PreRender (0x7a8) gives the actor CModelFlags(5, 0, 1, (1, 1, 1, 0.25)) in the
    // occupant's own viewport only (a negative Fade to DrawProps: see-through at that alpha)
    const float SeatAlpha = 0.25f;

    // the turret seen from its occupant's own eyes (drawn see-through, SeatAlpha): a replay watched from third person, the
    // free cam or another seat sees it solid, and from another seat's eyes in the turret, that seat's (owner 2026-11-10:
    // "the turret is transparent in replays")
    bool SeenFromSeat(EchoesTurretEntity t) => t.Occupant is { } occupant && (_replayPlayer == null || WatchingOwnView
        ? occupant == PlayerEntity.Main : occupant.SlotIndex == PlayerEntity.HostFirstPersonSeat);

    void AddTurret((TurretLook Look, CrateLight? Light, CrateLight? Holo, CrateLight? Ring) l, EchoesTurretEntity? t)
    {
        TurretLook look = l.Look;
        EchoesTurretEntity.TurretState state = t?.State ?? EchoesTurretEntity.TurretState.Free;
        float seconds = (float)_clock.Elapsed.TotalSeconds;
        float dt = Math.Clamp(seconds - _fadeAt, 0, 0.1f);
        _fadeAt = seconds;
        bool holoOn = state == EchoesTurretEntity.TurretState.Free, ringOn = t is { Armed: true };
        bool seat = t != null && SeenFromSeat(t);
        _holoFade = _holoFade < 0 ? (holoOn ? 1 : 0) : Math.Clamp(_holoFade + (holoOn ? dt / 1.0f : -dt / 0.2f), 0, 1);
        _ringFade = _ringFade < 0 ? (ringOn ? 1 : 0) : Math.Clamp(_ringFade + (ringOn ? dt : -dt) / 1.0f, 0, 1);
        foreach (TurretPiece p in look.Pieces)
        {
            if (p.Holo)
            {
                if (_holoFade > 0 && p.Spin != null && look.HoloTime > 0)
                {
                    _crates.Add((EchoesTurret.PieceMatrix(p.Spin, seconds % look.HoloTime / look.HoloTime), false, l.Holo, p.Pass, _holoFade, null));
                }
                continue;
            }
            // its clip by the turret's state, the whole head turned and pitched with the aim (EchoesTurret.PieceNow)
            Matrix4 m = EchoesTurret.PieceNow(look, p, t);
            // (no hit flash in the occupant's view: PreRender's flags replace the actor's, damage colour included; the
            // shell round their camera tinted the whole screen)
            if (seat) _seatShell.Add((m, false, l.Light, p.Pass, -SeatAlpha, null));
            else _crates.Add((m, t?.Flash ?? false, l.Light, p.Pass, 1, null));
        }
        if (_ringFade > 0 && look.RingPass >= 0) _crates.Add((Matrix4.Identity, false, l.Ring, look.RingPass, _ringFade, null));
        if (_holoFade > 0 && look.GlowPass >= 0) _crates.Add((Matrix4.Identity, false, l.Holo, look.GlowPass, _holoFade, null));
    }

    // the frame's first arena call: closes the last frame, logs every 2 s
    void ArenaPerfFrame()
    {
        if (_arenaFrames > 0) _arenaMaxMs = Math.Max(_arenaMaxMs, _arenaFrameMs);
        _arenaFrameMs = 0;
        long now = System.Diagnostics.Stopwatch.GetTimestamp();
        if (_arenaLogAt == 0) _arenaLogAt = now;
        if (_arenaFrames > 0 && System.Diagnostics.Stopwatch.GetElapsedTime(_arenaLogAt, now).TotalSeconds >= 2)
        {
            int n = _arenaFrames;
            Log.Info("MPHArena", $"arena CPU {(_arenaMs[0] + _arenaMs[1] + _arenaMs[2]) / n:0.00} ms/frame (opaque {_arenaMs[0] / n:0.00} + depth rebuild "
                + $"{_arenaMs[1] / n:0.00} + blended {_arenaMs[2] / n:0.00}), max {_arenaMaxMs:0.0} ms; {n} frames"
                + (_arenaHd is { } ph && ph.PropsDrawn + ph.PropsCulled > 0 ? $"; props {ph.PropsDrawn / n} drawn, {ph.PropsCulled / n} out of view a frame" : "")
                + (OccFrames > 0 ? $"; occlusion {OccTestedSum / OccFrames} boxes, {OccCulledSum / OccFrames} hidden a frame" : ""));
            OccTestedSum = OccCulledSum = OccFrames = 0;
            if (_arenaHd is { } pc) pc.PropsDrawn = pc.PropsCulled = 0;
            if (_arenaHd is { } watched) ArenaCheckShared(watched);
            Array.Clear(_arenaMs);
            _arenaMaxMs = 0;
            _arenaFrames = 0;
            _arenaLogAt = now;
        }
        _arenaFrames++;
    }

    // OnSurfaceCreated: a new context, every GL name is gone
    void ArenaGlReset()
    {
        s_arenaGlGen++;
        _arenaHd?.ResetGl();
    }

    // the newest GL context's generation: an arena watched on an older one (a renderer whose context is gone) ignores
    // deletes, which are another context's names
    static int s_arenaGlGen;
    Action<int>? _arenaDeleteHook;

    // The arena's textures keep their GL names for the whole match. Owner 10-08 01:27: Sidehopper's planet showed a
    // station texture although the files, the material and its program were right, i.e. the planet's name held another
    // texture. Watch for it: a name of ours freed by anyone else (GLES30.TextureDeleted, with who freed it) or held by
    // one of MPH's texture tables (every 2 s) is logged and our texture goes up again under a fresh name.
    void ArenaWatch(ArenaHdDraw hd)
    {
        _arenaDeleteHook ??= ArenaTextureDeleted;
        if (GLES30.TextureDeleted != _arenaDeleteHook)
        {
            GLES30.TextureDeleted = _arenaDeleteHook;
        }
        hd.GlGen = s_arenaGlGen;
        hd.ReclaimStolen();
    }

    void ArenaTextureDeleted(int name)
    {
        ArenaHdDraw? hd = _arenaHd;
        if (hd == null || hd.GlGen != s_arenaGlGen || !hd.Owns(name, out string? png)) return;
        Log.Warn("MPHArena", $"arena: texture {png} (GL {name}) freed by another owner; it goes up again. Freed at:\n{Environment.StackTrace}");
        hd.MarkStolen(name);
    }

    void ArenaCheckShared(ArenaHdDraw hd)
    {
        foreach (KeyValuePair<int, GpuTexture> kv in _textures)
        {
            if (hd.Owns(kv.Value.Tex, out string? png) && hd.MarkStolen(kv.Value.Tex))
            {
                Log.Warn("MPHArena", $"arena: texture {png} (GL {kv.Value.Tex}) is also MPH's texture binding {kv.Key}; it goes up again");
            }
        }
        foreach (KeyValuePair<int, int> kv in _hudSpriteTex)
        {
            if (hd.Owns(kv.Value, out string? png) && hd.MarkStolen(kv.Value))
            {
                Log.Warn("MPHArena", $"arena: texture {png} (GL {kv.Value}) is also HUD sprite {kv.Key}'s; it goes up again");
            }
        }
        if (_warpTex != 0 && hd.Owns(_warpTex, out string? warp) && hd.MarkStolen(_warpTex))
        {
            Log.Warn("MPHArena", $"arena: texture {warp} (GL {_warpTex}) is also the view warp's target; it goes up again");
        }
    }
}

internal sealed partial class ArenaHdDraw
{
    const string Tag = "MPHArena";

    sealed class Batch
    {
        public int Start, Count, Pass;
        public GxMaterial Gx = null!;
        public GxShader.Params P = null!;
        public readonly string?[] Png = new string?[8];
        public readonly int[] Tex = new int[8];
        // the fast path (most opaque Echoes surfaces): lightmap x texture (+ an added glow texture); null = GX program
        public string? FastLm, FastTex, FastGlow;
        public int TexLm, TexD, TexG;
        public bool Fast => FastLm != null;
        // every other material: its own TEV program (ArenaGxSpec) once linked; null = the GX interpreter
        public string? SpecSrc;
        public Spec? Spec;
        // a prop's (DrawProps: crates, the turret, the effects' model particles): its own TEV programs too, plain and with
        // the brightness recolour (uTint: a model particle's colour, the red hit flash), never shared with the world's
        public string? PropSrc, PropTintSrc;
        public Spec? PropSpec, PropTintSpec;
    }

    // a linked ArenaGxSpec program and its uniforms; per-frame ones re-sent when the frame or the sky/world MVP changes,
    // the material's when another batch (or a scrolling one) uses the program
    sealed class Spec
    {
        public int Prog, Mvp, ViewRot, SceneAmb, ColCtrl, AlpCtrl, Attn, ChanMat, ChanAmb, TgMode, TexMtx, Reg, Konst;
        public int Tint = -1, Exposure = -1, NumLights = -1, LightDir = -1, LightCol = -1; // (a prop's)
        public int[] Units = Array.Empty<int>();
        public long Stamp = -1, PropStamp = -1;
        public bool Sky;
        public Batch? Last;
        // (perfoff propfast off: the material last sent, and a prop's uniforms last sent in this DrawProps call, so props
        // that share them (the statics: one view, often one lighting) don't send them again)
        public GxMaterial? LastGx;
        public long PropCall = -1;
        public bool PropIdent;
        public CrateLight? PropLight;
        public Vector4 PropTint;
        public float PropExp;
    }

    readonly string _dir;
    readonly List<Batch> _batches = new();
    // each pass's batches in arena.bin order: a prop draws its pass's few, not a walk over all ~600 (Mining Plaza's ~170
    // prop draws a frame took 2.2 ms of the Odin's GL thread that way)
    readonly Dictionary<int, Batch[]> _byPass = new();
    // each pass's box in its model's space (DrawProps skips a prop whose box is out of the view: Mining Plaza's ~170 prop
    // draws a frame were all drawn wherever the camera looked)
    readonly Dictionary<int, (Vector3 Lo, Vector3 Hi)> _passBox = new();
    // each pass's parts: opaque, blended, opaque alpha-tested (DrawProps skips a prop with nothing for its call)
    readonly Dictionary<int, (bool Opaque, bool Blended, bool HoledOpaque)> _passParts = new();
    // the depth rebuild's still props (identity model: the statics), their opaque ranges drawn together at the call's end
    readonly List<(int Start, int Count)> _depthRanges = new();
    long _propCall;
    public int PropsDrawn, PropsCulled; // since the last MPHArena line
    float[] _verts = Array.Empty<float>();
    int _floats;
    float[]? _vertBuf;
    readonly Dictionary<string, (int[] Px, int W, int H)?> _pixels = new();
    List<string> _texOrder = new();
    readonly Dictionary<string, int> _texIds = new();
    readonly Dictionary<string, int> _u = new();
    readonly HashSet<string> _noMips = new();   // single-mip textures on the disc (the lightmap atlases): no mipmaps
    int _prog, _vao, _vbo, _white, _step;
    bool _glReady;
    double _warmMs;
    readonly float[] _m16 = new float[16], _viewRot = new float[9], _identity = new float[16], _skyMvp = new float[16];
    int _skyTriangles;
    int _fastProg, _fastMvp, _fastGlow, _depthProg, _depthMvp;
    // the depth rebuild's depth-only program for the GX-shaded surfaces (the props, the world's own-program batches): the
    // same vertex program (Vert, so the same depths as their colour pass and the blended parts drawn over them) and no
    // shading. The rebuild has colour masked, so a full TEV program there only cost time: Main Gyro Chamber's ~70 props
    // (42 static actors, the doors' seals) shaded a second time took ~2.4 ms of a Redmi 15's GL thread a frame (AB, 12-07)
    int _gxDepthProg, _gxDepthMvp;
    // (MPH_ARENA_DEPTHONLY=0: the rebuild shades them all again, as before 12-11, for the perf ON/OFF check)
    static readonly bool s_gxDepthOff = Environment.GetEnvironmentVariable("MPH_ARENA_DEPTHONLY") == "0";
    bool _fastOk;
    readonly List<(int Start, int Count)> _fastRanges = new();
    // the blended pass's batches in Retro's order (Read): the see-through world surfaces without Retro's depth-sort flag
    // (0x10) first, as Retro draws them with the solid world, then the depth-sorted ones and the fluid surfaces. Retro
    // sorts its water with the sorted surfaces, back to front: with one flat fluid surface that's the sorted surfaces on
    // the far side of its plane, the fluid, then those on the camera's side (_blendOrderUnder: the camera under it).
    // Monitor Station's lava is a fluid (y 12.29) under the walkway's glass floor (mat 282, sorted, y 13.3-15.5): drawn
    // after everything, it painted over the glass (owner 12-01 and again 12-02 on vc 822: "lava still draws on top of
    // the walk way glass panels instead of under/through it")
    Batch[] _blendOrder = Array.Empty<Batch>();
    Batch[] _blendOrderUnder = Array.Empty<Batch>();
    // the fluid surfaces' height when they're one flat plane (NaN: none, or several heights: fluids last, as before)
    float _fluidY = float.NaN;
    Batch[] _allBatches = Array.Empty<Batch>(); // (_batches as an array: no enumerator to pick between the two)
    readonly List<string> _specOrder = new();
    readonly Dictionary<string, Spec?> _specs = new();
    long _stamp;
    int _curProg;
    // GL state this Draw call has set (MPH's passes change it between calls); wrap modes stay with the texture objects
    long _progStamp = -1, _propStamp;
    bool _progSky;
    int _active, _blend, _blendSrc, _blendDst, _depthMask, _depthFunc;
    readonly int[] _unitTex = new int[8];
    readonly Dictionary<int, (int S, int T)> _wrap = new();
    readonly float[] _scroll = new float[72];
    // every GL name this arena's textures hold -> its PNG (CampaignRenderer.ArenaWatch), and the ones another owner
    // freed or holds too, to go up again under fresh names
    readonly Dictionary<int, string> _texNames = new();
    readonly HashSet<int> _stolen = new();
    const string WhiteName = "(white)";
    public int GlGen;

    public bool Failed { get; private set; }

    static readonly string[] TexUniform = { "uTex0", "uTex1", "uTex2", "uTex3", "uTex4", "uTex5", "uTex6", "uTex7" };
    static readonly float[] NoLights = new float[12];
    // a prop's own program: its source marked after #version, so the cache never hands it a world program to share
    static string PropProgram(string frag)
    {
        int nl = frag.IndexOf('\n') + 1;
        return frag[..nl] + "// prop\n" + frag[nl..];
    }

    // GxShader's vertex program + a second UV set (texgen mode 2 = aUv1), made here so GxShader.cs stays as it is
    static readonly string Vert = PatchVert(GxShader.Vert);

    static string PatchVert(string v)
    {
        const string attr = "layout(location=5) in vec4 aWeights;\n";
        const string src = "vec3 src = uTgMode[i] == 0 ? vec3(aUv, 1.0) :";
        if (!v.Contains(attr) || !v.Contains(src)) throw new InvalidOperationException("GxShader.Vert changed: the arena's second UV set can't be patched in");
        return v.Replace(attr, attr + "layout(location=6) in vec2 aUv1;\n")
            .Replace(src, "vec3 src = uTgMode[i] == 2 ? vec3(aUv1, 1.0) : uTgMode[i] == 0 ? vec3(aUv, 1.0) :");
    }

    // The fast path: Retro's lightmapped TEV (stage 0 REG0 = RASC + C1 x lightmap with RASC 0 and C1 white, stage 1
    // REG0 x texture, [stage 2 + glow texture]) as a small program. No discard, so the GPU's early depth test works;
    // positions invariant so the depth-only pre-pass and the colour pass produce the same depths.
    const string FastVert = "#version 300 es\n" +
        "layout(location=0) in vec3 aPos; layout(location=2) in vec2 aUv; layout(location=6) in vec2 aUv1;\n" +
        "uniform mat4 uMvp; out vec2 vUv0; out vec2 vUv1;\n" +
        "invariant gl_Position;\n" +
        "void main(){ gl_Position = uMvp * vec4(aPos, 1.0); vUv0 = aUv; vUv1 = aUv1; }\n";
    const string FastFrag = "#version 300 es\n" +
        "precision highp float;\n" +
        "in vec2 vUv0; in vec2 vUv1; uniform sampler2D uLm, uTex, uGlowTex; uniform int uGlow; out vec4 o;\n" +
        "void main(){ vec3 c = clamp(texture(uLm, vUv0).rgb, 0.0, 1.0) * texture(uTex, vUv1).rgb;\n" +
        "  if (uGlow == 1) c += texture(uGlowTex, vUv1).rgb;\n" +
        "  o = vec4(clamp(c, 0.0, 1.0), 1.0); }\n";
    internal const string DepthVert = "#version 300 es\n" +
        "layout(location=0) in vec3 aPos; uniform mat4 uMvp;\n" +
        "invariant gl_Position;\n" +
        "void main(){ gl_Position = uMvp * vec4(aPos, 1.0); }\n";
    internal const string DepthFrag = "#version 300 es\n" +
        "precision mediump float; out vec4 o; void main(){ o = vec4(0.0); }\n";

    // which materials the fast path draws as GX would: opaque, lit (no light reaches it), no alpha test, the exact
    // lightmap TEV above, lightmap on TEX0 and textures on TEX1 with no animation
    static (string Lm, string Tex, string? Glow)? FastOf(JsonElement jm)
    {
        if (jm.GetProperty("pass").GetInt32() != 0 || jm.GetProperty("alphaTest").GetBoolean() || !jm.GetProperty("lit").GetBoolean()) return null;
        var st = jm.GetProperty("stages").EnumerateArray().ToArray();
        var layers = jm.GetProperty("layers").EnumerateArray().ToArray();
        if (st.Length is not (2 or 3)) return null;
        static int[] C(JsonElement s) => s.GetProperty("c").EnumerateArray().Select(e => e.GetInt32()).ToArray();
        static bool Plain(JsonElement s) => s.GetProperty("cop").GetInt32() == 0 && s.GetProperty("cscale").GetInt32() == 0 && s.GetProperty("cbias").GetInt32() == 0;
        if (!C(st[0]).SequenceEqual(new[] { 15, 4, 8, 10 }) || st[0].GetProperty("cdest").GetInt32() != 1 || st[0].GetProperty("ras").GetInt32() != 0) return null;
        if (!C(st[1]).SequenceEqual(new[] { 15, 2, 8, 15 }) || st[1].GetProperty("cdest").GetInt32() != 0) return null;
        if (st.Length == 3 && (!C(st[2]).SequenceEqual(new[] { 15, 8, 12, 0 }) || st[2].GetProperty("cdest").GetInt32() != 0)) return null;
        if (!st.All(Plain)) return null;
        string? Layer(JsonElement s, int uv)
        {
            int t = s.GetProperty("texmap").GetInt32();
            if (t < 0 || t >= layers.Length) return null;
            JsonElement l = layers[t];
            bool still = !l.GetProperty("env").GetBoolean() && l.GetProperty("scroll").EnumerateArray().All(e => e.GetDouble() == 0)
                && !l.TryGetProperty("strip", out _);
            return still && l.GetProperty("uv").GetInt32() == uv ? l.GetProperty("name").GetString() : null;
        }
        string? lm = Layer(st[0], 0), tex = Layer(st[1], 1), glow = st.Length == 3 ? Layer(st[2], 1) : null;
        if (lm == null || tex == null || st.Length == 3 && glow == null) return null;
        return (lm, tex, glow);
    }

    ArenaHdDraw(string dir) { _dir = dir; }

    // worker thread: the mesh, the materials and every texture decoded; null when there's no bundle (or it's broken)
    public static ArenaHdDraw? TryLoad(string dir)
    {
        string mesh = Path.Combine(dir, ArenaHdWriter.Mesh), json = Path.Combine(dir, ArenaHdWriter.Materials);
        if (!File.Exists(mesh) || !File.Exists(json))
        {
            Log.Info(Tag, $"arena: no HD bundle in {dir} (the DS stand-in stays)");
            return null;
        }
        try
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var d = new ArenaHdDraw(dir);
            d.Read(mesh, json);
            d.DecodeAll();
            Log.Info(Tag, $"arena: {Path.GetFileName(Path.GetDirectoryName(dir))}: {d._verts.Length / d._floats / 3} triangles ({d._skyTriangles} sky), "
                + $"{d._batches.Count} batches, {d._texOrder.Count} textures read in {sw.ElapsedMilliseconds} ms");
            return d;
        }
        catch (Exception ex)
        {
            Log.Error(Tag, $"arena: HD bundle in {dir} unreadable (the DS stand-in stays): {ex}");
            return null;
        }
    }

    void Read(string mesh, string json)
    {
        List<GxMaterial> mats = GxJson.Read(json);
        // which texcoords read the second UV set, per material
        var uv1 = new List<List<int>>();
        var fast = new List<(string Lm, string Tex, string? Glow)?>();
        var depthSort = new List<bool>(); // Retro's flag 0x10 per material (no flags saved: sorted, the old order)
        using (JsonDocument doc = JsonDocument.Parse(File.ReadAllText(json)))
        {
            foreach (JsonElement jm in doc.RootElement.GetProperty("materials").EnumerateArray())
            {
                fast.Add(FastOf(jm));
                depthSort.Add(!jm.TryGetProperty("flags", out JsonElement jf) || jf.ValueKind != JsonValueKind.Number || (jf.GetInt64() & 0x10) != 0);
                var list = new List<int>();
                foreach (JsonElement jl in jm.GetProperty("layers").EnumerateArray())
                {
                    if (jl.TryGetProperty("uv", out JsonElement u) && u.GetInt32() == 1) list.Add(jl.GetProperty("texcoord").GetInt32());
                }
                uv1.Add(list);
            }
            if (doc.RootElement.TryGetProperty("mips", out JsonElement mips))
            {
                foreach (JsonProperty t in mips.EnumerateObject()) if (t.Value.GetInt32() <= 1) _noMips.Add(Path.Combine(_dir, t.Name + ".png"));
            }
        }
        using var r = new BinaryReader(File.OpenRead(mesh));
        string magic = System.Text.Encoding.ASCII.GetString(r.ReadBytes(8));
        if (magic != "MPHARN1\0") throw new InvalidDataException($"not an arena mesh ({magic})");
        _floats = r.ReadInt32();
        int count = r.ReadInt32(), batches = r.ReadInt32();
        var seen = new HashSet<string>();
        var sortedBatch = new HashSet<Batch>();
        for (int i = 0; i < batches; i++)
        {
            int mat = r.ReadInt32(), start = r.ReadInt32(), n = r.ReadInt32(), pass = r.ReadInt32();
            GxMaterial m = mats[mat];
            // Retro's TEV register 1 scales the lightmap (white: the lightmap as baked); no scene light reaches the
            // lit channels, so the lightmaps light the world as Echoes' own areas look
            m.Reg[2] = System.Numerics.Vector4.One;
            GxShader.Params p = GxShader.Pack(m);
            foreach (int tc in uv1[mat]) if (tc >= 0 && tc < 8 && p.TgMode[tc] == 0) p.TgMode[tc] = 2;
            var b = new Batch { Start = start, Count = n, Pass = pass, Gx = m, P = p };
            if (depthSort[mat]) sortedBatch.Add(b);
            if (pass == ArenaHdWriter.SkyPass) _skyTriangles += n / 3;
            if (pass == ArenaHdWriter.PropPass) HasProps = true;
            if (pass >= ArenaHdWriter.FirstPlacedPass) HasPlaced = true;
            if (fast[mat] is { } f)
            {
                b.FastLm = Path.Combine(_dir, f.Lm + ".png");
                b.FastTex = Path.Combine(_dir, f.Tex + ".png");
                b.FastGlow = f.Glow is string g ? Path.Combine(_dir, g + ".png") : null;
            }
            // (the fluid surfaces too: on the interpreter, Pipeline's water a few units from the ball camera took a Redmi
            // 15's GPU from ~25 to 240 ms a frame, 10-31)
            else if ((pass < ArenaHdWriter.PropPass || pass == ArenaHdWriter.FluidPass) && ArenaGxSpec.Frag(p) is string spec)
            {
                b.SpecSrc = spec;
                if (!_specOrder.Contains(spec)) _specOrder.Add(spec);
            }
            // props: on the interpreter, the turret seat's shell and the lift rings around the camera took the Odin's GPU
            // from 4 to 10 ms a frame, and 45-55 ms as the lower rings rose through the camera (owner 10-16: "awful frame
            // dips" getting in, sitting in and getting out). The marker line keeps them apart from the world's programs.
            if (pass >= ArenaHdWriter.PropPass && pass != ArenaHdWriter.FluidPass && ArenaGxSpec.Frag(p) is string plain
                && ArenaGxSpec.Frag(p, tintMode: 1) is string tinted)
            {
                b.PropSrc = PropProgram(plain);
                b.PropTintSrc = PropProgram(tinted);
                if (!_specOrder.Contains(b.PropSrc)) _specOrder.Add(b.PropSrc);
                if (!_specOrder.Contains(b.PropTintSrc)) _specOrder.Add(b.PropTintSrc);
            }
            for (int u = 0; u < 8; u++)
            {
                if (p.Units[u]?.Name is string name)
                {
                    b.Png[u] = Path.Combine(_dir, name + ".png");
                    if (seen.Add(b.Png[u]!)) _texOrder.Add(b.Png[u]!);
                }
            }
            _batches.Add(b);
        }
        foreach (IGrouping<int, Batch> g in _batches.GroupBy(b => b.Pass)) _byPass[g.Key] = g.ToArray();
        foreach (var (pass, bs) in _byPass)
            _passParts[pass] = (bs.Any(b => !b.P.Blend), bs.Any(b => b.P.Blend), bs.Any(b => !b.P.Blend && b.P.AlphaTest[3] != 0));
        _allBatches = _batches.ToArray();
        // the fast batches' vertex ranges, neighbours merged, for the depth-only passes
        foreach (Batch b in _batches)
        {
            if (!b.Fast) continue;
            if (_fastRanges.Count > 0 && _fastRanges[^1].Start + _fastRanges[^1].Count == b.Start) _fastRanges[^1] = (_fastRanges[^1].Start, _fastRanges[^1].Count + b.Count);
            else _fastRanges.Add((b.Start, b.Count));
        }
        _verts = new float[count * _floats];
        byte[] raw = r.ReadBytes(_verts.Length * 4);
        Buffer.BlockCopy(raw, 0, _verts, 0, raw.Length);
        _vertBuf = _verts;
        foreach (Batch b in _batches)
        {
            if (b.Pass < ArenaHdWriter.PropPass || b.Count == 0) continue;
            (Vector3 lo, Vector3 hi) = _passBox.TryGetValue(b.Pass, out var box) ? box : (new Vector3(float.MaxValue), new Vector3(float.MinValue));
            for (int v = b.Start; v < b.Start + b.Count; v++)
            {
                var pos = new Vector3(_verts[v * _floats], _verts[v * _floats + 1], _verts[v * _floats + 2]);
                lo = Vector3.ComponentMin(lo, pos);
                hi = Vector3.ComponentMax(hi, pos);
            }
            _passBox[b.Pass] = (lo, hi);
        }
        BlendOrder(sortedBatch);
    }

    // _blendOrder / _blendOrderUnder / _fluidY (needs _verts)
    void BlendOrder(HashSet<Batch> sortedBatch)
    {
        (float Lo, float Hi) YRange(Batch b)
        {
            float lo = float.MaxValue, hi = float.MinValue;
            for (int v = b.Start; v < b.Start + b.Count; v++)
            {
                float y = _verts[v * _floats + 1];
                lo = MathF.Min(lo, y);
                hi = MathF.Max(hi, y);
            }
            return (lo, hi);
        }
        Batch[] unsorted = _batches.Where(b => b.Pass is 1 or 2 && !sortedBatch.Contains(b)).ToArray();
        Batch[] sorted = _batches.Where(b => b.Pass is 1 or 2 && sortedBatch.Contains(b)).ToArray();
        Batch[] fluids = _batches.Where(b => b.Pass == ArenaHdWriter.FluidPass && b.Count > 0).ToArray();
        _fluidY = float.NaN;
        if (fluids.Length > 0)
        {
            float lo = float.MaxValue, hi = float.MinValue;
            foreach (Batch f in fluids) { (float l, float h) = YRange(f); lo = MathF.Min(lo, l); hi = MathF.Max(hi, h); }
            if (hi - lo < 0.01f) _fluidY = (lo + hi) / 2;
        }
        // (MPH_FLUID_SORT=0: fluids last, the 12-01 order, for the perf ON/OFF check)
        if (Environment.GetEnvironmentVariable("MPH_FLUID_SORT") == "0") _fluidY = float.NaN;
        if (float.IsNaN(_fluidY))
        {
            _blendOrder = _blendOrderUnder = unsorted.Concat(sorted).Concat(fluids).ToArray();
            return;
        }
        // a sorted surface's side of the plane: its middle height
        var above = new List<Batch>();
        var below = new List<Batch>();
        foreach (Batch b in sorted)
        {
            (float l, float h) = YRange(b);
            ((l + h) / 2 >= _fluidY ? above : below).Add(b);
        }
        _blendOrder = unsorted.Concat(below).Concat(fluids).Concat(above).ToArray();
        _blendOrderUnder = unsorted.Concat(above).Concat(fluids).Concat(below).ToArray();
        Log.Info(Tag, $"arena: blended order: {unsorted.Length} unsorted, {below.Count} sorted under the fluid at y {_fluidY:0.##}, {above.Count} over it");
    }

    void DecodeAll()
    {
        var read = new (int[] Px, int W, int H)?[_texOrder.Count];
        Parallel.For(0, _texOrder.Count, new ParallelOptions { MaxDegreeOfParallelism = 4 }, i => read[i] = Decode(_texOrder[i]));
        for (int i = 0; i < _texOrder.Count; i++) _pixels[_texOrder[i]] = read[i];
    }

    static (int[] Px, int W, int H)? Decode(string png)
    {
        if (!File.Exists(png)) return null;
        try
        {
            return AppPlatform.DecodeImage(png);
        }
        catch (Exception ex)
        {
            Log.Warn(Tag, $"arena: texture {Path.GetFileName(png)} failed: {ex.Message}");
            return null;
        }
    }

    // a few GL steps for about budgetMs (at least one when budgetMs > 0); true once ready (or failed)
    public bool Warm(double budgetMs)
    {
        if (_glReady || Failed) return true;
        if (budgetMs <= 0) return false;
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            do Step();
            while (!_glReady && System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds < budgetMs);
        }
        catch (Exception ex)
        {
            Log.Error(Tag, $"arena: GL setup failed (the DS stand-in stays): {ex}");
            Failed = true;
        }
        _warmMs += System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        return _glReady || Failed;
    }

    // 0 the programs, 1 the vertex buffer, then one texture per step, one TEV program per step, then the batches' tables
    void Step()
    {
        if (_step == 0)
        {
            _prog = CampaignGlCache.Program(Vert, GxShader.Frag, "GX (arena)");
            if (_prog == 0) throw new InvalidOperationException("the arena's GX program did not link");
            // the uniforms no arena draw changes (uniforms are the program's own state; nothing else uses this program)
            GLES30.GlUseProgram(_curProg = _prog);
            if (_identity[0] == 0) { _identity[0] = _identity[5] = _identity[10] = _identity[15] = 1; }
            GLES30.GlUniform1i(U("uSkin"), 0);
            GLES30.GlUniformMatrix4fv(U("uModel"), 1, false, _identity, 0);
            GLES30.GlUniform1i(U("uNumLights"), 0);
            GLES30.GlUniform3fv(U("uLightDir"), 4, NoLights, 0);
            GLES30.GlUniform3fv(U("uLightCol"), 4, NoLights, 0);
            GLES30.GlUniform3fv(U("uLightSpecCol"), 4, NoLights, 0);
            GLES30.GlUniform3fv(U("uLightSpecK"), 4, NoLights, 0);
            GLES30.GlUniform1f(U("uExposure"), 1f);
            GLES30.GlUniform1i(U("uRawEnvNormal"), 0);
            GLES30.GlUniform4f(U("uTint"), 0, 0, 0, 0);
            for (int t = 0; t < 8; t++) GLES30.GlUniform1i(U(TexUniform[t]), t);
            _fastProg = CampaignGlCache.Program(FastVert, FastFrag, "arena lightmap");
            _depthProg = CampaignGlCache.Program(DepthVert, DepthFrag, "arena depth");
            _fastOk = _fastProg != 0 && _depthProg != 0;
            if (!_fastOk) Log.Warn(Tag, "arena: the fast programs did not link; every surface goes through the GX program");
            else
            {
                _fastMvp = GLES30.GlGetUniformLocation(_fastProg, "uMvp");
                _fastGlow = GLES30.GlGetUniformLocation(_fastProg, "uGlow");
                GLES30.GlUseProgram(_fastProg);
                GLES30.GlUniform1i(GLES30.GlGetUniformLocation(_fastProg, "uLm"), 0);
                GLES30.GlUniform1i(GLES30.GlGetUniformLocation(_fastProg, "uTex"), 1);
                GLES30.GlUniform1i(GLES30.GlGetUniformLocation(_fastProg, "uGlowTex"), 2);
                _depthMvp = GLES30.GlGetUniformLocation(_depthProg, "uMvp");
            }
            _gxDepthProg = CampaignGlCache.Program(Vert, DepthFrag, "arena depth (GX positions)");
            if (_gxDepthProg != 0)
            {
                GLES30.GlUseProgram(_gxDepthProg);
                GLES30.GlUniform1i(GLES30.GlGetUniformLocation(_gxDepthProg, "uSkin"), 0);
                _gxDepthMvp = GLES30.GlGetUniformLocation(_gxDepthProg, "uMvp");
                GLES30.GlUseProgram(_curProg);
            }
        }
        else if (_step == 1)
        {
            if (_vertBuf == null) _vertBuf = _verts;
            var ids = new int[1];
            GLES30.GlGenVertexArrays(1, ids, 0); _vao = ids[0];
            GLES30.GlGenBuffers(1, ids, 0); _vbo = ids[0];
            GLES30.GlBindVertexArray(_vao);
            GLES30.GlBindBuffer(GLES30.GlArrayBuffer, _vbo);
            GLES30.GlBufferData(GLES30.GlArrayBuffer, _verts.Length * 4, _vertBuf, GLES30.GlStaticDraw);
            // pos, normal, uv0 (aUv), colour (aColor), uv1 (aUv1); no bones (uSkin 0)
            (int Loc, int Size, int Off)[] attrs = { (0, 3, 0), (1, 3, 3), (2, 2, 6), (6, 2, 8), (3, 3, 10) };
            foreach ((int loc, int size, int off) in attrs)
            {
                GLES30.GlEnableVertexAttribArray(loc);
                GLES30.GlVertexAttribPointer(loc, size, GLES30.GlFloat, false, _floats * 4, off * 4);
            }
            GLES30.GlBindVertexArray(0);
        }
        else if (_step - 2 < _texOrder.Count)
        {
            string png = _texOrder[_step - 2];
            (int[] Px, int W, int H)? img = _pixels.TryGetValue(png, out var pre) ? pre : Decode(png);
            _texIds[png] = img.HasValue ? Upload(img.Value.Px, img.Value.W, img.Value.H, !_noMips.Contains(png)) : White();
            if (img.HasValue) _texNames[_texIds[png]] = png;
        }
        else if (_step - 2 - _texOrder.Count < _specOrder.Count)
        {
            int i = _step - 2 - _texOrder.Count;
            _specs[_specOrder[i]] = LinkSpec(_specOrder[i], i);
        }
        else
        {
            foreach (Batch b in _batches)
            {
                for (int u = 0; u < 8; u++) b.Tex[u] = b.Png[u] is string png && _texIds.TryGetValue(png, out int t) ? t : White();
                int Id(string? png) => png != null && _texIds.TryGetValue(png, out int t) ? t : White();
                if (b.Fast) { b.TexLm = Id(b.FastLm); b.TexD = Id(b.FastTex); b.TexG = b.FastGlow != null ? Id(b.FastGlow) : White(); }
                b.Spec = b.SpecSrc != null && _specs.TryGetValue(b.SpecSrc, out Spec? s) ? s : null;
                b.PropSpec = b.PropSrc != null && _specs.TryGetValue(b.PropSrc, out Spec? ps) ? ps : null;
                b.PropTintSpec = b.PropTintSrc != null && _specs.TryGetValue(b.PropTintSrc, out Spec? pt) ? pt : null;
            }
            _pixels.Clear();
            _vertBuf = null;
            _glReady = true;
            Log.Info(Tag, $"arena: GL ready (program {_prog}, {_texIds.Count} textures as GL {(_texNames.Count > 0 ? _texNames.Keys.Min() : 0)}.."
                + $"{(_texNames.Count > 0 ? _texNames.Keys.Max() : 0)}, {_warmMs:0} ms of GL work; "
                + $"fast path {(_fastOk ? _batches.Count(b => b.Fast) : 0)} of {_batches.Count(b => b.Pass == 0)} opaque batches; "
                + $"own TEV programs {_specs.Values.Count(s => s != null)} of {_specOrder.Count} for {_batches.Count(b => b.Spec != null)} of "
                + $"{_batches.Count(b => !(b.Fast && _fastOk))} other batches; props on their own {_batches.Count(b => b.PropSpec != null && b.PropTintSpec != null)} "
                + $"of {_batches.Count(b => b.Pass >= ArenaHdWriter.PropPass && b.Pass != ArenaHdWriter.FluidPass)})");
        }
        _step++;
    }

    int U(string n) => _u.TryGetValue(n, out int l) ? l : _u[n] = GLES30.GlGetUniformLocation(_prog, n);

    // Every per-frame GL call goes straight to the driver (ArenaGl) and only when the state differs from what this call
    // already set: through GLES30 (JNI, arrays copied into new Java arrays) Sidehopper took ~1,000 calls a frame.
    public void Draw(Matrix4 view, Matrix4 proj, int pass, double seconds, bool sky)
    {
        _stamp++;
        HunterRig.ToArray(view * proj, _m16);
        _viewRot[0] = view.M11; _viewRot[1] = view.M12; _viewRot[2] = view.M13;
        _viewRot[3] = view.M21; _viewRot[4] = view.M22; _viewRot[5] = view.M23;
        _viewRot[6] = view.M31; _viewRot[7] = view.M32; _viewRot[8] = view.M33;
        // what MPH's passes may have changed since the last call
        _curProg = _active = _blend = _blendSrc = _blendDst = _depthMask = _depthFunc = -1;
        Array.Fill(_unitTex, -1);
        for (int t = 0; t < 8; t++) ArenaGl.BindSampler(t, 0); // MPH's sampler objects would override the layers' wrap modes
        // Back faces culled, as Retro does (the sky's rule below; the caller turns culling off again). Echoes builds thin
        // walls as two back-to-back faces in one plane: unculled they z-fought (Sidehopper's railings by the planet
        // flickered dark, owner 10-08 01:57; 730 of its 14,377 triangles, 13-64 in the other arenas). All 6 arenas'
        // world triangles wind counter-clockwise toward their normals, as the sky (all but 100 of Sidehopper's).
        ArenaGl.Enable(0x0B44); // GL_CULL_FACE
        ArenaGl.CullFace(0x0405); // GL_BACK
        ArenaGl.FrontFace(0x0901); // GL_CCW
        ArenaGl.BindVertexArray(_vao);
        bool fast = pass == 0 && _fastOk;
        if (fast)
        {
            // depth only first (the colour pass's pre-pass, or the frame's depth rebuild), then the colour pass shades
            // each pixel once
            Use(_depthProg);
            ArenaGl.UniformMatrix4(_depthMvp, 1, _m16);
            Blend(null);
            DepthMask(true);
            DepthFunc(GLES30.GlLequal);
            if (sky) ArenaGl.ColorMask(false, false, false, false);
            foreach ((int start, int count) in _fastRanges) ArenaGl.DrawArrays(GLES30.GlTriangles, start, count);
            if (sky)
            {
                ArenaGl.ColorMask(true, true, true, true);
                Use(_fastProg);
                ArenaGl.UniformMatrix4(_fastMvp, 1, _m16);
                int glowOn = -1;
                foreach (Batch b in _batches)
                {
                    if (!b.Fast) continue;
                    Tex(0, b.TexLm);
                    Tex(1, b.TexD);
                    int on = b.FastGlow != null ? 1 : 0;
                    if (on == 1) Tex(2, b.TexG);
                    if (on != glowOn) ArenaGl.Uniform1i(_fastGlow, glowOn = on);
                    ArenaGl.DrawArrays(GLES30.GlTriangles, b.Start, b.Count);
                }
            }
        }
        // (the camera under the fluid's plane: the sorted surfaces over it first)
        Batch[] blended = pass != 0 && !float.IsNaN(_fluidY) && Matrix4.Invert(view).Row3.Y < _fluidY ? _blendOrderUnder : _blendOrder;
        // (the depth rebuild, colour masked: the opaque own-program batches' depth only, alpha-tested ones keep their
        // program for their holes)
        bool depthOnly = pass == 0 && !sky && _gxDepthProg != 0 && !s_gxDepthOff && PerfOff.GxDepth;
        bool depthMvpSet = false;
        foreach (Batch b in pass == 0 ? _allBatches : blended)
        {
            // the blended pass: the world's blended materials and the fluid surfaces (in Retro's order: _blendOrder)
            if (pass == 0 && (b.Pass != 0 || fast && b.Fast)) continue;
            if (pass == 0 && PerfOff.SkipNonFast) continue; // (dev measuring: the opaque batches off the fast path left out)
            if (depthOnly && !b.P.Blend && b.P.AlphaTest[3] == 0)
            {
                Use(_gxDepthProg);
                if (!depthMvpSet) { ArenaGl.UniformMatrix4(_gxDepthMvp, 1, _m16); depthMvpSet = true; }
                Blend(null);
                DepthMask(true);
                DepthFunc(GLES30.GlLequal);
                ArenaGl.DrawArrays(GLES30.GlTriangles, b.Start, b.Count);
                continue;
            }
            Bind(b, seconds, sky: false);
            Blend(b.P);
            DepthMask(!b.P.Blend);
            DepthFunc(GLES30.GlLequal);
            ArenaGl.DrawArrays(GLES30.GlTriangles, b.Start, b.Count);
        }
        if (sky && _skyTriangles > 0) DrawSky(view, proj, seconds);
    }

    // the bundle has a prop model (the weapon crate: arena.bin pass 4), placed breakable models (passes 6 and up)
    public bool HasProps { get; private set; }
    public bool HasPlaced { get; private set; }

    readonly float[] _propMvp = new float[16], _propRot = new float[9], _propDir = new float[12], _propCol = new float[12];

    // the prop model (pass 4), or a placed model (its own pass), at each placement (model matrix; flash: tinted red, as
    // MphRead's enemies flash when hit; light:
    // Echoes' lighting there (EchoesCrates.Lighting): its ambient + up to 4 directional lights, the normals turned with
    // the model; none (an import before it) = lit like the sky: lights off, ambient white), after the opaque world:
    // depth tested and written, back faces culled. On its own TEV programs (else the GX interpreter); call right after Draw with the
    // same view
    readonly HashSet<int> _fadeLogged = new();

    public enum PropParts { All, Opaque, Blended }

    public void DrawProps(Matrix4 view, Matrix4 proj, double seconds, List<(Matrix4 Model, bool Flash, CrateLight? Light, int Pass, float Fade, Vector3? Tint)> props,
        PropParts parts = PropParts.All, bool depthOnly = false)
    {
        if (!_glReady || Failed) return;
        _curProg = _active = _blend = _blendSrc = _blendDst = _depthMask = _depthFunc = -1;
        Array.Fill(_unitTex, -1);
        ArenaGl.Enable(0x0B44); // GL_CULL_FACE
        ArenaGl.CullFace(0x0405); // GL_BACK
        ArenaGl.FrontFace(0x0901); // GL_CCW
        ArenaGl.BindVertexArray(_vao);
        // the tint now set on the interpreter (w 0: none): a model particle's colour and the red hit flash both set it, so
        // it's compared whole
        Vector4 tintNow = new(-1);
        bool exposed = false; // the interpreter's uExposure left below 1 (a fading prop)
        // (propfast, 12-11: the statics are 42 props of ~3 batches in Main Gyro Chamber, ~0.5 ms of the Odin's
        // arena CPU; a still one (identity model) takes the view's own matrices, one with no part for this call is passed
        // over before any math, its depth-rebuild ranges go out together, and its uniforms aren't sent again when the
        // program holds them)
        bool quick = PerfOff.PropFast;
        long call = ++_propCall;
        Matrix4 viewProj = view * proj;
        _depthRanges.Clear();
        foreach ((Matrix4 model, bool flash, CrateLight? light, int pass, float fade, Vector3? tint) in props)
        {
            bool ident = quick && model == Matrix4.Identity;
            if (quick && tint == null && fade >= 0 && parts != PropParts.All
                && !(_passParts.TryGetValue(pass, out var pp) && (parts == PropParts.Blended ? pp.Blended : pp.Opaque)))
                continue;
            Matrix4 mv = ident ? view : model * view, mvp = ident ? viewProj : mv * proj;
            if (_passBox.TryGetValue(pass, out var box) && OutOfView(mvp, box.Lo, box.Hi))
            {
                PropsCulled++;
                continue;
            }
            PropsDrawn++;
            long propStamp = ++_propStamp; // (this prop's uniforms on a program: Spec.PropStamp)
            HunterRig.ToArray(mvp, _propMvp);
            // (the depth rebuild: colour masked, so the opaque parts' depth only, on the GX vertex program: see _gxDepthProg)
            bool propDepth = depthOnly && _gxDepthProg != 0 && !s_gxDepthOff && PerfOff.GxDepth && tint == null && fade >= 0;
            if (propDepth && ident && _passParts.TryGetValue(pass, out var dp) && !dp.HoledOpaque && _byPass.TryGetValue(pass, out Batch[]? still))
            {
                foreach (Batch b in still)
                {
                    if (b.P.Blend) continue;
                    if (_depthRanges.Count > 0 && _depthRanges[^1].Start + _depthRanges[^1].Count == b.Start)
                        _depthRanges[^1] = (_depthRanges[^1].Start, _depthRanges[^1].Count + b.Count);
                    else _depthRanges.Add((b.Start, b.Count));
                }
                continue;
            }
            if (propDepth)
            {
                if (!_byPass.TryGetValue(pass, out Batch[]? depthBatches)) continue;
                bool mvpSet = false;
                foreach (Batch b in depthBatches)
                {
                    if (b.P.Blend) continue;
                    if (b.P.AlphaTest[3] != 0) { propDepth = false; break; } // (holes: the whole prop on its programs below)
                    Use(_gxDepthProg);
                    if (!mvpSet) { ArenaGl.UniformMatrix4(_gxDepthMvp, 1, _propMvp); mvpSet = true; }
                    Blend(null);
                    DepthMask(true);
                    DepthFunc(GLES30.GlLequal);
                    ArenaGl.DrawArrays(GLES30.GlTriangles, b.Start, b.Count);
                }
                if (propDepth) continue;
            }
            // the normal's way to the camera through the model's turn (as _viewRot holds the view's)
            _propRot[0] = mv.M11; _propRot[1] = mv.M12; _propRot[2] = mv.M13;
            _propRot[3] = mv.M21; _propRot[4] = mv.M22; _propRot[5] = mv.M23;
            _propRot[6] = mv.M31; _propRot[7] = mv.M32; _propRot[8] = mv.M33;
            Vector3 amb = light?.Ambient ?? Vector3.One;
            int n = light == null ? 0 : Math.Min(4, light.Dirs.Length);
            for (int i = 0; i < n; i++)
            {
                Vector3 d = Vector3.TransformVector(light!.Dirs[i], view).Normalized(), c = light.Colors[i];
                _propDir[3 * i] = d.X; _propDir[3 * i + 1] = d.Y; _propDir[3 * i + 2] = d.Z;
                _propCol[3 * i] = c.X; _propCol[3 * i + 1] = c.Y; _propCol[3 * i + 2] = c.Z;
            }
            // (a model particle: the material times its colour, w -1, as Retro's Additive(col) adds a KONST x CPREV stage;
            // the brightness recolour turned the firing rods teal where Echoes' are pure green: owner 10-16)
            Vector4 want = tint is Vector3 tc ? new Vector4(tc, -1) : new Vector4(1, 0.25f, 0.2f, flash ? 1 : 0);
            bool see = fade < 0;   // (the turret's occupant: the whole model blended at -fade, AddTurret)
            if (see) GLES30.GlBlendColor(0, 0, 0, -fade);
            float exposure = fade < 1 && !see ? fade : 1; // (a fading additive prop: its colour scaled)
            bool progSet = false; // this prop's uniforms on the interpreter
            if (!_byPass.TryGetValue(pass, out Batch[]? passBatches)) continue;
            foreach (Batch b in passBatches)
            {
                // (a blended part: one drawn with no depth write below)
                if (parts != PropParts.All && (tint != null || see || b.P.Blend) != (parts == PropParts.Blended)) continue;
                if (fade < 1 && !see && tint == null && _fadeLogged.Add(pass))
                    Log.Info("MPHArena", $"faded prop pass {pass}: blend {b.P.Blend} {b.P.BlendSrc}/{b.P.BlendDst} (additive fades by colour)");
                if ((want.W != 0 ? b.PropTintSpec : b.PropSpec) is Spec s)
                {
                    // its own TEV program: this prop's uniforms on every draw (a program can serve several props a frame)
                    // (once per prop and program: a prop's other parts on the same program found them set, 12-11;
                    // perfoff propstamp sends them for every part as before)
                    Use(s.Prog);
                    if (quick && s.PropStamp != propStamp)
                    {
                        s.PropStamp = propStamp;
                        bool fresh = s.PropCall != call;
                        s.PropCall = call;
                        if (fresh || !ident || !s.PropIdent)
                        {
                            ArenaGl.UniformMatrix4(s.Mvp, 1, _propMvp);
                            ArenaGl.UniformMatrix3(s.ViewRot, 1, _propRot);
                        }
                        s.PropIdent = ident;
                        if (fresh || !ReferenceEquals(light, s.PropLight))
                        {
                            ArenaGl.Uniform3f(s.SceneAmb, amb.X, amb.Y, amb.Z);
                            ArenaGl.Uniform1i(s.NumLights, n);
                            if (n > 0)
                            {
                                ArenaGl.Uniform3fv(s.LightDir, 4, _propDir);
                                ArenaGl.Uniform3fv(s.LightCol, 4, _propCol);
                            }
                            s.PropLight = light;
                        }
                        if (s.Tint >= 0 && (fresh || want != s.PropTint)) GLES30.GlUniform4f(s.Tint, want.X, want.Y, want.Z, want.W);
                        s.PropTint = want;
                        if (fresh || exposure != s.PropExp) GLES30.GlUniform1f(s.Exposure, exposure);
                        s.PropExp = exposure;
                    }
                    else if (!quick && (s.PropStamp != propStamp || !PerfOff.PropStamp))
                    {
                        s.PropStamp = propStamp;
                        ArenaGl.UniformMatrix4(s.Mvp, 1, _propMvp);
                        ArenaGl.UniformMatrix3(s.ViewRot, 1, _propRot);
                        ArenaGl.Uniform3f(s.SceneAmb, amb.X, amb.Y, amb.Z);
                        ArenaGl.Uniform1i(s.NumLights, n);
                        if (n > 0)
                        {
                            ArenaGl.Uniform3fv(s.LightDir, 4, _propDir);
                            ArenaGl.Uniform3fv(s.LightCol, 4, _propCol);
                        }
                        if (s.Tint >= 0) GLES30.GlUniform4f(s.Tint, want.X, want.Y, want.Z, want.W);
                        GLES30.GlUniform1f(s.Exposure, exposure);
                    }
                    SpecMaterial(b, s, seconds);
                }
                else
                {
                    Use(_prog);
                    if (!progSet)
                    {
                        ArenaGl.UniformMatrix4(U("uMvp"), 1, _propMvp);
                        ArenaGl.UniformMatrix3(U("uViewRot"), 1, _propRot);
                        ArenaGl.Uniform3f(U("uSceneAmb"), amb.X, amb.Y, amb.Z);
                        ArenaGl.Uniform1i(U("uNumLights"), n);
                        if (n > 0)
                        {
                            ArenaGl.Uniform3fv(U("uLightDir"), 4, _propDir);
                            ArenaGl.Uniform3fv(U("uLightCol"), 4, _propCol);
                        }
                        if (want != tintNow)
                        {
                            GLES30.GlUniform4f(U("uTint"), want.X, want.Y, want.Z, want.W);
                            tintNow = want;
                        }
                        if (exposure < 1 || exposed) GLES30.GlUniform1f(U("uExposure"), exposure);
                        exposed = exposure < 1;
                        progSet = true;
                    }
                    Material(b, seconds);
                }
                if (tint != null)
                {
                    // an additive model particle (Retro's PMAB: added, depth-tested, no depth write, whatever its material)
                    BlendAdditive();
                    DepthMask(false);
                }
                else if (see)
                {
                    BlendSeeThrough(b.P);
                    DepthMask(false);
                }
                else
                {
                    Blend(b.P);
                    DepthMask(!b.P.Blend);
                }
                DepthFunc(GLES30.GlLequal);
                ArenaGl.DrawArrays(GLES30.GlTriangles, b.Start, b.Count);
            }
        }
        if (_depthRanges.Count > 0)
        {
            // (the still props' depth, as each would have drawn it: the GX depth program at the view's own matrices)
            HunterRig.ToArray(viewProj, _propMvp);
            Use(_gxDepthProg);
            ArenaGl.UniformMatrix4(_gxDepthMvp, 1, _propMvp);
            Blend(null);
            DepthMask(true);
            DepthFunc(GLES30.GlLequal);
            foreach ((int start, int count) in _depthRanges) ArenaGl.DrawArrays(GLES30.GlTriangles, start, count);
        }
        Use(_prog);
        if (exposed) GLES30.GlUniform1f(U("uExposure"), 1);
        if (tintNow.W != 0) GLES30.GlUniform4f(U("uTint"), 0, 0, 0, 0);
        ArenaGl.Uniform1i(U("uNumLights"), 0); // the world draws with no lights (its lightmaps)
        _progStamp = -1; // the world's MVP, view turn and ambient go back on with its next draw
        ArenaGl.Disable(0x0B44);
    }

    // a box (model space) all outside one of the view's six clip planes; a box around the camera never is
    static bool OutOfView(in Matrix4 mvp, Vector3 lo, Vector3 hi)
    {
        int all = 0x3F;
        for (int i = 0; i < 8; i++)
        {
            Vector4 c = new Vector4((i & 1) != 0 ? hi.X : lo.X, (i & 2) != 0 ? hi.Y : lo.Y, (i & 4) != 0 ? hi.Z : lo.Z, 1) * mvp;
            int o = 0;
            if (c.X < -c.W) o |= 1;
            if (c.X > c.W) o |= 2;
            if (c.Y < -c.W) o |= 4;
            if (c.Y > c.W) o |= 8;
            if (c.Z < -c.W) o |= 16;
            if (c.Z > c.W) o |= 32;
            all &= o;
            if (all == 0) return false;
        }
        return true;
    }

    // Retro's sky: the area's sky model around the camera (translation only), lights off and the ambient white (its lit
    // materials show their texture as is). Drawn after the arena's opaque world at the far plane (depth range 1..1, LEQUAL,
    // no depth write), so only the pixels the world leaves open are shaded: drawn first under the world it shaded the
    // whole screen in several layers (Sidehopper's 11-texture sky: GPU 7 ms vs Pipeline's 2.9 with none, Odin 18:29).
    // Back faces culled, as Retro does: unculled, the far side of Sidehopper's planet and cloud spheres drew over their
    // near side ("really mangled", owner 18:03). All 1820 sky triangles wind counter-clockwise toward their normals.
    void DrawSky(Matrix4 view, Matrix4 proj, double seconds)
    {
        // the camera's position goes into the MVP: GxShader.Vert applies uModel to skinned vertices only
        Vector3 eye = view.Inverted().ExtractTranslation();
        HunterRig.ToArray(Matrix4.CreateTranslation(eye) * view * proj, _skyMvp);
        DepthFunc(GLES30.GlLequal);
        ArenaGl.DepthRangef(1, 1);
        DepthMask(false);
        ArenaGl.Enable(0x0B44); // GL_CULL_FACE
        ArenaGl.CullFace(0x0405); // GL_BACK
        ArenaGl.FrontFace(0x0901); // GL_CCW
        foreach (Batch b in _batches)
        {
            if (b.Pass != ArenaHdWriter.SkyPass) continue;
            Bind(b, seconds, sky: true);
            Blend(b.P);
            ArenaGl.DrawArrays(GLES30.GlTriangles, b.Start, b.Count);
        }
        ArenaGl.DepthRangef(0, 1);
        ArenaGl.Disable(0x0B44);
    }

    void Use(int prog)
    {
        if (_curProg != prog) ArenaGl.UseProgram(_curProg = prog);
    }

    // a texture on a unit, unless it's already there
    void Tex(int unit, int tex)
    {
        if (_unitTex[unit] == tex) return;
        Active(unit);
        ArenaGl.BindTexture(GLES30.GlTexture2d, _unitTex[unit] = tex);
    }

    void Active(int unit)
    {
        if (_active != unit) ArenaGl.ActiveTexture(GLES30.GlTexture0 + (_active = unit));
    }

    // a layer's wrap modes on the texture just put on this unit (texture state: set again only when they change)
    void TexWrap(int unit, GxLayer L)
    {
        int tex = _unitTex[unit];
        var w = (Wrap(L.WrapS), Wrap(L.WrapT));
        if (_wrap.TryGetValue(tex, out var cur) && cur == w) return;
        Active(unit);
        ArenaGl.TexParameteri(GLES30.GlTexture2d, GLES30.GlTextureWrapS, w.Item1);
        ArenaGl.TexParameteri(GLES30.GlTexture2d, GLES30.GlTextureWrapT, w.Item2);
        _wrap[tex] = w;
    }

    void BlendAdditive()
    {
        if (_blend != 1)
        {
            ArenaGl.Enable(GLES30.GlBlend);
            _blend = 1;
        }
        if (_blendSrc != GLES30.GlSrcAlpha || _blendDst != GLES30.GlOne) ArenaGl.BlendFunc(_blendSrc = GLES30.GlSrcAlpha, _blendDst = GLES30.GlOne);
    }

    // a see-through prop's blend: over the frame at the blend colour's alpha (an additive material stays added, scaled)
    void BlendSeeThrough(GxShader.Params P)
    {
        if (_blend != 1)
        {
            ArenaGl.Enable(GLES30.GlBlend);
            _blend = 1;
        }
        int dst = P.Blend && DstFactor(P.BlendDst) == GLES30.GlOne ? GLES30.GlOne : GLES30.GlOneMinusConstantAlpha;
        if (_blendSrc != GLES30.GlConstantAlpha || _blendDst != dst) ArenaGl.BlendFunc(_blendSrc = GLES30.GlConstantAlpha, _blendDst = dst);
    }

    // the material's blend (null: blending off)
    void Blend(GxShader.Params? P)
    {
        int on = P?.Blend == true ? 1 : 0;
        if (on != _blend)
        {
            if (on == 1) ArenaGl.Enable(GLES30.GlBlend);
            else ArenaGl.Disable(GLES30.GlBlend);
            _blend = on;
        }
        if (on == 0) return;
        int src = SrcFactor(P!.BlendSrc), dst = DstFactor(P.BlendDst);
        if (src != _blendSrc || dst != _blendDst) ArenaGl.BlendFunc(_blendSrc = src, _blendDst = dst);
    }

    void DepthMask(bool on)
    {
        if ((on ? 1 : 0) != _depthMask) ArenaGl.DepthMask(on);
        _depthMask = on ? 1 : 0;
    }

    void DepthFunc(int func)
    {
        if (func != _depthFunc) ArenaGl.DepthFunc(_depthFunc = func);
    }

    // the batch's program and material: its own TEV program when it has one (per-frame uniforms on its first draw of
    // the Draw call, or when it goes from world to sky; the material's when the program last drew another batch), else
    // the GX interpreter
    void Bind(Batch b, double seconds, bool sky)
    {
        GxShader.Params P = b.P;
        if (b.Spec is not Spec s)
        {
            Use(_prog);
            if (_progStamp != _stamp || _progSky != sky)
            {
                ArenaGl.UniformMatrix4(U("uMvp"), 1, sky ? _skyMvp : _m16);
                ArenaGl.UniformMatrix3(U("uViewRot"), 1, _viewRot);
                float amb = sky ? 1 : 0;
                ArenaGl.Uniform3f(U("uSceneAmb"), amb, amb, amb);
                _progStamp = _stamp;
                _progSky = sky;
            }
            Material(b, seconds);
            return;
        }
        Use(s.Prog);
        if (s.Stamp != _stamp || s.Sky != sky)
        {
            ArenaGl.UniformMatrix4(s.Mvp, 1, sky ? _skyMvp : _m16);
            ArenaGl.UniformMatrix3(s.ViewRot, 1, _viewRot);
            float amb = sky ? 1 : 0;
            ArenaGl.Uniform3f(s.SceneAmb, amb, amb, amb);
            s.Stamp = _stamp;
            s.Sky = sky;
        }
        SpecMaterial(b, s, seconds);
    }

    // a batch's material on its own TEV program (the program in use): its uniforms when the program last drew another
    // batch (or it scrolls), its textures
    void SpecMaterial(Batch b, Spec s, double seconds)
    {
        GxShader.Params P = b.P;
        // (propfast: another batch of the same material finds its uniforms set; its params are packed from the material
        // alone, Load)
        if ((PerfOff.PropFast ? s.LastGx != b.Gx : s.Last != b) || P.Scrolls)
        {
            s.LastGx = b.Gx;
            ArenaGl.Uniform4iv(s.ColCtrl, 2, P.ColCtrl); ArenaGl.Uniform4iv(s.AlpCtrl, 2, P.AlpCtrl);
            ArenaGl.Uniform2iv(s.Attn, 2, P.Attn);
            ArenaGl.Uniform4fv(s.ChanMat, 2, P.ChanMat); ArenaGl.Uniform4fv(s.ChanAmb, 2, P.ChanAmb);
            ArenaGl.Uniform1iv(s.TgMode, 8, P.TgMode);
            ArenaGl.UniformMatrix3(s.TexMtx, 8, TexMtx(b, seconds));
            ArenaGl.Uniform4fv(s.Reg, 4, P.Reg); ArenaGl.Uniform4fv(s.Konst, 4, P.Konst);
            s.Last = b;
        }
        foreach (int u in s.Units)
        {
            Tex(u, b.Tex[u]);
            if (P.Units[u] is GxLayer L) TexWrap(u, L);
        }
    }

    // GxShader.ScrolledTexMtx into a reused buffer (no garbage per draw)
    float[] TexMtx(Batch b, double seconds)
    {
        GxShader.Params P = b.P;
        if (!P.Scrolls) return P.TexMtx;
        Array.Copy(P.TexMtx, _scroll, 72);
        for (int i = 0; i < 8; i++)
        {
            var L = b.Gx.Layers[i];
            if (L == null || !L.Moves) continue;
            System.Numerics.Vector2 d = L.UvShift(seconds); // (scroll + filmstrip)
            _scroll[i * 9 + 6] += d.X;
            _scroll[i * 9 + 7] += d.Y;
        }
        return _scroll;
    }

    // one ArenaGxSpec program (linked, or its saved binary): samplers on their own units and the uniforms no arena draw
    // changes; null keeps its materials on the GX interpreter
    Spec? LinkSpec(string frag, int i)
    {
        int prog = CampaignGlCache.Program(Vert, frag, $"arena TEV {i}");
        if (prog == 0)
        {
            Log.Warn(Tag, $"arena: TEV program {i} did not link; its materials stay on the GX program");
            return null;
        }
        int L(string n) => GLES30.GlGetUniformLocation(prog, n);
        var s = new Spec
        {
            Prog = prog, Mvp = L("uMvp"), ViewRot = L("uViewRot"), SceneAmb = L("uSceneAmb"), ColCtrl = L("uColCtrl"), AlpCtrl = L("uAlpCtrl"),
            Attn = L("uAttn"), ChanMat = L("uChanMat"), ChanAmb = L("uChanAmb"), TgMode = L("uTgMode"), TexMtx = L("uTexMtx"),
            Reg = L("uReg"), Konst = L("uKonst"),
            Tint = L("uTint"), Exposure = L("uExposure"), NumLights = L("uNumLights"), LightDir = L("uLightDir"), LightCol = L("uLightCol"),
        };
        GLES30.GlUseProgram(_curProg = prog);
        var units = new List<int>();
        for (int u = 0; u < 8; u++)
        {
            int loc = L(TexUniform[u]);
            if (loc < 0) continue;
            GLES30.GlUniform1i(loc, u);
            units.Add(u);
        }
        s.Units = units.ToArray();
        if (_identity[0] == 0) { _identity[0] = _identity[5] = _identity[10] = _identity[15] = 1; }
        GLES30.GlUniform1i(L("uSkin"), 0);
        GLES30.GlUniformMatrix4fv(L("uModel"), 1, false, _identity, 0);
        GLES30.GlUniform1i(L("uNumLights"), 0);
        GLES30.GlUniform3fv(L("uLightDir"), 4, NoLights, 0);
        GLES30.GlUniform3fv(L("uLightCol"), 4, NoLights, 0);
        GLES30.GlUniform3fv(L("uLightSpecCol"), 4, NoLights, 0);
        GLES30.GlUniform3fv(L("uLightSpecK"), 4, NoLights, 0);
        GLES30.GlUniform1f(L("uExposure"), 1f);
        GLES30.GlUniform1i(L("uRawEnvNormal"), 0);
        return s;
    }

    void Material(Batch b, double seconds)
    {
        GxShader.Params P = b.P;
        ArenaGl.Uniform1i(U("uNumStages"), P.NumStages);
        ArenaGl.Uniform4iv(U("uCabcd"), 8, P.Cabcd); ArenaGl.Uniform4iv(U("uCmod"), 8, P.Cmod);
        ArenaGl.Uniform4iv(U("uAabcd"), 8, P.Aabcd); ArenaGl.Uniform4iv(U("uAmod"), 8, P.Amod);
        ArenaGl.Uniform4iv(U("uDst"), 8, P.Dst); ArenaGl.Uniform4iv(U("uKsel"), 8, P.Ksel);
        ArenaGl.Uniform1iv(U("uRasChan"), 8, P.RasChan); ArenaGl.Uniform4iv(U("uSwap"), 4, P.Swap);
        ArenaGl.Uniform4fv(U("uReg"), 4, P.Reg); ArenaGl.Uniform4fv(U("uKonst"), 4, P.Konst);
        ArenaGl.Uniform4iv(U("uColCtrl"), 2, P.ColCtrl); ArenaGl.Uniform4iv(U("uAlpCtrl"), 2, P.AlpCtrl);
        ArenaGl.Uniform2iv(U("uAttn"), 2, P.Attn);
        ArenaGl.Uniform4fv(U("uChanMat"), 2, P.ChanMat); ArenaGl.Uniform4fv(U("uChanAmb"), 2, P.ChanAmb);
        ArenaGl.Uniform1iv(U("uTgMode"), 8, P.TgMode);
        ArenaGl.UniformMatrix3(U("uTexMtx"), 8, TexMtx(b, seconds));
        ArenaGl.Uniform4iv(U("uAlphaTest"), 1, P.AlphaTest); ArenaGl.Uniform2fv(U("uAlphaRef"), 1, P.AlphaRef);
        ArenaGl.Uniform1i(U("uBlendAlpha"), P.Blend ? 1 : 0);
        ArenaGl.Uniform1i(U("uNmap"), P.NmapUnit + 1); ArenaGl.Uniform1i(U("uNmapTc"), P.NmapCoord);
        for (int u = 0; u < 8; u++)
        {
            Tex(u, b.Tex[u]);
            if (P.Units[u] is GxLayer L) TexWrap(u, L);
        }
    }

    static int Wrap(int w) => w == 0 ? GLES30.GlClampToEdge : w == 2 ? GLES30.GlMirroredRepeat : GLES30.GlRepeat;
    static int SrcFactor(int f) => f switch
    {
        0 => GLES30.GlZero, 1 => GLES30.GlOne, 2 => GLES30.GlDstColor, 3 => GLES30.GlOneMinusDstColor,
        4 => GLES30.GlSrcAlpha, 5 => GLES30.GlOneMinusSrcAlpha, 6 => GLES30.GlDstAlpha, _ => GLES30.GlOneMinusDstAlpha,
    };
    static int DstFactor(int f) => f switch
    {
        0 => GLES30.GlZero, 1 => GLES30.GlOne, 2 => GLES30.GlSrcColor, 3 => GLES30.GlOneMinusSrcColor,
        4 => GLES30.GlSrcAlpha, 5 => GLES30.GlOneMinusSrcAlpha, 6 => GLES30.GlDstAlpha, _ => GLES30.GlOneMinusDstAlpha,
    };



    int White()
    {
        if (_white == 0)
        {
            _white = Upload(new[] { unchecked((int)0xFFFFFFFF) }, 1, 1, false);
            _texNames[_white] = WhiteName;
        }
        return _white;
    }

    // a GL name one of this arena's textures holds (its PNG's file name)
    public bool Owns(int name, out string? png)
    {
        png = name != 0 && _texNames.TryGetValue(name, out string? p) ? Path.GetFileName(p) : null;
        return png != null;
    }

    // true the first time a name is reported
    public bool MarkStolen(int name) => _texNames.ContainsKey(name) && _stolen.Add(name);

    // GL thread, before drawing: each texture whose name another owner freed or holds goes up again under a fresh name
    // (from its PNG), and the batches follow it
    public void ReclaimStolen()
    {
        if (_stolen.Count == 0 || !_glReady) return;
        foreach (int old in _stolen)
        {
            if (!_texNames.Remove(old, out string? png)) continue;
            int fresh;
            if (png == WhiteName)
            {
                _white = 0;
                fresh = White();
            }
            else
            {
                (int[] Px, int W, int H)? img = Decode(png);
                if (img == null)
                {
                    Log.Warn(Tag, $"arena: {Path.GetFileName(png)} could not be read again; it stays on GL {old}");
                    continue;
                }
                fresh = Upload(img.Value.Px, img.Value.W, img.Value.H, !_noMips.Contains(png));
                _texIds[png] = fresh;
                _texNames[fresh] = png;
            }
            _wrap.Remove(old);
            foreach (Batch b in _batches)
            {
                for (int u = 0; u < 8; u++) if (b.Tex[u] == old) b.Tex[u] = fresh;
                if (b.TexLm == old) b.TexLm = fresh;
                if (b.TexD == old) b.TexD = fresh;
                if (b.TexG == old) b.TexG = fresh;
            }
            Log.Info(Tag, $"arena: {Path.GetFileName(png)} up again as GL {fresh} (was {old})");
        }
        _stolen.Clear();
    }

    static int Upload(int[] px, int w, int h, bool mipmap)
    {
        var ids = new int[1];
        GLES30.GlGenTextures(1, ids, 0);
        GLES30.GlBindTexture(GLES30.GlTexture2d, ids[0]);
        GLES30.GlTexImage2D(GLES30.GlTexture2d, 0, GLES30.GlRgba, w, h, 0, GLES30.GlRgba, GLES30.GlUnsignedByte, px);
        if (mipmap) GLES30.GlGenerateMipmap(GLES30.GlTexture2d);
        GLES30.GlTexParameteri(GLES30.GlTexture2d, GLES30.GlTextureMinFilter, mipmap ? GLES30.GlLinearMipmapLinear : GLES30.GlLinear);
        GLES30.GlTexParameteri(GLES30.GlTexture2d, GLES30.GlTextureMagFilter, GLES30.GlLinear);
        return ids[0];
    }

    // a new EGL context: every GL name is gone; the pixels are read again from the PNGs (Step falls back to Decode)
    public void ResetGl()
    {
        _prog = _vao = _vbo = _white = 0;
        _fastProg = _depthProg = _curProg = _gxDepthProg = 0;
        _fastOk = false;
        _specs.Clear();
        foreach (Batch b in _batches) b.Spec = b.PropSpec = b.PropTintSpec = null;
        _step = 0;
        _glReady = false;
        ResetPresentsGl();
        Failed = false;
        _u.Clear();
        _texIds.Clear();
        _texNames.Clear();
        _stolen.Clear();
        _wrap.Clear();
        _progStamp = -1;
    }
}

// The arena's per-frame draws, under the short names its renderer is written with (once direct driver imports, when the
// rest went through Android's JNI binding; GLES30 is direct now).
internal static class ArenaGl
{
    public static void UseProgram(int program) => GLES30.GlUseProgram(program);
    public static void Uniform1i(int location, int v0) => GLES30.GlUniform1i(location, v0);
    public static void Uniform3f(int location, float v0, float v1, float v2) => GLES30.GlUniform3f(location, v0, v1, v2);
    public static void BindVertexArray(int array) => GLES30.GlBindVertexArray(array);
    public static void DrawArrays(int mode, int first, int count) => GLES30.GlDrawArrays(mode, first, count);
    public static void ActiveTexture(int texture) => GLES30.GlActiveTexture(texture);
    public static void BindTexture(int target, int texture) => GLES30.GlBindTexture(target, texture);
    public static void TexParameteri(int target, int pname, int param) => GLES30.GlTexParameteri(target, pname, param);
    public static void BindSampler(int unit, int sampler) => GLES30.GlBindSampler(unit, sampler);
    public static void Enable(int cap) => GLES30.GlEnable(cap);
    public static void Disable(int cap) => GLES30.GlDisable(cap);
    public static void BlendFunc(int sfactor, int dfactor) => GLES30.GlBlendFunc(sfactor, dfactor);
    public static void DepthFunc(int func) => GLES30.GlDepthFunc(func);
    public static void DepthRangef(float n, float f) => GLES30.GlDepthRangef(n, f);
    public static void CullFace(int mode) => GLES30.GlCullFace(mode);
    public static void FrontFace(int mode) => GLES30.GlFrontFace(mode);
    public static void DepthMask(bool flag) => GLES30.GlDepthMask(flag);
    public static void ColorMask(bool r, bool g, bool b, bool a) => GLES30.GlColorMask(r, g, b, a);
    public static void Uniform1iv(int location, int count, int[] v) => GLES30.GlUniform1iv(location, count, v, 0);
    public static void Uniform2iv(int location, int count, int[] v) => GLES30.GlUniform2iv(location, count, v, 0);
    public static void Uniform4iv(int location, int count, int[] v) => GLES30.GlUniform4iv(location, count, v, 0);
    public static void Uniform2fv(int location, int count, float[] v) => GLES30.GlUniform2fv(location, count, v, 0);
    public static void Uniform3fv(int location, int count, float[] v) => GLES30.GlUniform3fv(location, count, v, 0);
    public static void Uniform4fv(int location, int count, float[] v) => GLES30.GlUniform4fv(location, count, v, 0);
    // count matrices from the start of v (untransposed, column-major)
    public static void UniformMatrix3(int location, int count, float[] v) => GLES30.GlUniformMatrix3fv(location, count, false, v, 0);
    public static void UniformMatrix4(int location, int count, float[] v) => GLES30.GlUniformMatrix4fv(location, count, false, v, 0);
}
