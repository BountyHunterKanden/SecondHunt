using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using MphRead;
using MphRead.Entities;
using MphRead.Formats;
using MphRead.Sound;
using MphRecomp.Campaign;
using MphRecomp.Import;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// The Power Beam out of a Prime 1, 2 or 3 cannon in that game's look and sound (owner 2026-12-26: each from its own game):
// the shot, the charged shot, their hits and marks, the fire, charge and hit sounds, and the smoke off the muzzle, from
// the cannon's import (Core PrimeShotFx). Look and sound only: speed, damage, timing and where a shot lands are MPH's, whose
// own shot runs on undrawn (PlayerEntity.HostOwnPowerBeamShots). For the player whose cannon it is, and in a match for the
// others in those suits. The shots leave the drawn muzzle and join their real path as the Pirate Blaster's bolts do
// (BlasterBolt, BoltPath, BoltSeen). Their light on the room isn't drawn.
internal sealed partial class CampaignRenderer
{
    const float PrimeShotScale = MphRecomp.Arenas.EchoesArena.DefaultScale; // a metre of theirs in MPH's world
    const int PrimeShotHitCap = 8, PrimeShotGunCap = 3;

    // one running effect; Rides: all of it moves with the shot; Gone: dropped at once when the shot ends
    sealed record PrimeShotPart(RetroParticleSystem Sys, bool Rides, bool Gone, bool Mark = false); // Mark: a hit's on the wall

    sealed class PrimeShot
    {
        public BlasterBolt Bolt = null!;
        public PrimeShotFx Fx = null!;
        public PrimeShotFx.Look Look = null!;
        public float Scale = 1;
        public readonly List<PrimeShotPart> Parts = new();
        public RetroParticleSystem? Head, Head2, Near, Far;
        public readonly List<(RetroSwoosh Trail, bool Rides)> Trails = new();
        public bool Hit;    // a hit's effect and mark: placed once, each ended by its own data
        public Vector3 MarkAt;  // (Prime 1, Echoes: where its mark is, and for how many more steps a new one there isn't added)
        public int MarkNew;
        public EntityBase? Owner;
        public float BendAge = 1;   // the bend's seconds so far, from the shot's start on through its end (DrawPrimeBend)
    }

    sealed class PrimeShotSeat
    {
        public PrimeShotFx? Fx;
        public int Heard;
        public object? Charge;
        public readonly SoundSource Sound = new();
    }

    readonly Dictionary<string, PrimeShotFx?> _psLoaded = new();
    readonly Dictionary<PlayerEntity, PrimeShotSeat> _psSeats = new();
    readonly Dictionary<BeamProjectileEntity, PrimeShot> _psLive = new();
    readonly List<PrimeShot> _psEnding = new();
    readonly List<(BeamProjectileEntity Beam, CollisionResult Col, bool Expired, bool Body)> _psHits = new();
    readonly List<(BeamProjectileEntity Beam, Vector3 At, bool Charged)> _psHitSounds = new();
    readonly SoundSource _psShotSound = new(), _psHitSound = new();
    readonly Queue<(uint Tex, byte From)> _psTextures = new();
    readonly List<RetroModelParticle> _psModels = new(), _psNow = new();
    readonly List<RetroBillboard> _psOne = new();
    readonly PrimeShotFx.SmokeRun _psSmoke = new();
    Action<BeamProjectileEntity, CollisionResult, bool>? _psImpact, _psPrevImpact;
    Action<BeamProjectileEntity>? _psHitSfx, _psPrevHitSfx;
    int _psSeed = 1;
    static readonly bool s_shotOff = !MphRecomp.Config.RecompSettings.PublicBuild && Environment.GetEnvironmentVariable("MPH_DEV_GUNOFF") is "shots" or "all";

    // SUIT BEAM VISUALS on VANILLA (owner 2026-12-26: "with vanilla on there are no prime effects or beams"): MPH's own shots,
    // hits, flash, charge, gun smoke and sounds on the Prime cannons
    volatile bool _primeBeamsOff;

    // the shots of the cannon this player holds, null for MPH's own
    PrimeShotFx? PrimeShotsOf(PlayerEntity p)
    {
        if (s_shotOff || _primeBeamsOff || _gunsRoot == null || p.HostSeated) return null;
        if (_host != null && p == _host.Player)
        {
            return _primeGun && _gun is { HasLook: true, Effects: { } own } ? LoadPrimeShots(Path.GetDirectoryName(own.Dir)!) : null;
        }
        if (_matchSettings == null || p.Hunter != Hunter.Samus || SeatGunSkin(p.SlotIndex, p.Hunter) is not string id) return null;
        string dir = Path.Combine(_gunsRoot, id);
        if (_psLoaded.TryGetValue(dir, out PrimeShotFx? known)) return known;
        return ImportedContent.Usable(_gunsRoot, id, anyRecipe: true) ? LoadPrimeShots(dir) : _psLoaded[dir] = null;
    }

    PrimeShotFx? LoadPrimeShots(string dir)
    {
        if (_psLoaded.TryGetValue(dir, out PrimeShotFx? fx)) return fx;
        try
        {
            fx = PrimeShotFx.Load(dir);
        }
        catch (Exception ex)
        {
            Log.Warn("MPHCampaign", $"cannon shots: {Path.GetFileName(dir)} failed to load, MPH's kept: {ex.Message}");
            fx = null;
        }
        if (fx != null)
        {
            foreach (string png in Directory.GetFiles(fx.Dir, "*.png"))
            {
                if (!UInt32.TryParse(Path.GetFileNameWithoutExtension(png), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint t)) continue;
                _fxTexFile.TryAdd(t, png);
                _fxTexRepeat.Add(t);
                _psTextures.Enqueue((t, 0));
            }
            foreach ((uint t, byte from) in fx.Lib.AlphaCopies()) _psTextures.Enqueue((t, from));
            Log.Info("MPHCampaign", $"cannon shots: {Path.GetFileName(dir)} ({fx.Game}), {fx.Lib.Count} effects, {fx.Models.Count} models, {fx.Sounds.Count} sounds");
        }
        return _psLoaded[dir] = fx;
    }

    // TickSkins (MatchSkins.cs), once a 60 Hz step
    void TickPrimeShots()
    {
        // hits of last step: the table's effect and mark, facing out of the surface
        foreach ((BeamProjectileEntity beam, CollisionResult col, bool expired, bool body) in _psHits)
        {
            _psLive.TryGetValue(beam, out PrimeShot? shot);
            if (shot != null) shot.Bolt.Pos = col.Position;
            // a shot in the air when the cannon is changed lands as the one that fired it (its effects are only in that one's data)
            if (expired || beam.Owner is not PlayerEntity by || !_psSeats.TryGetValue(by, out PrimeShotSeat? of) || (shot?.Fx ?? of.Fx) is not { } fx) continue;
            bool charged = beam.Flags.TestFlag(BeamFlags.Charged);
            PrimeShotFx.Look look = shot?.Look ?? (charged ? fx.Charged : null) ?? fx.Shot!;
            Vector3 n = col.Plane.Xyz.LengthSquared > 1e-6f ? col.Plane.Xyz.Normalized() : -beam.Direction;
            Vector3 spot = col.Position + n * (0.01f * PrimeShotScale);
            bool prime1 = fx.Game == "mp1", closeRule = prime1 || fx.Game == "mp2", mp3 = fx.Game == "mp3";
            Matrix4 at = PrimeShotFrame(n, spot, charged && fx.Game == "mp2" ? PrimeShotSize(beam) : 1), burst = at;
            // Corruption (rs5mp3_p.dol 0x80071a50): as big whatever the charge; in first person 0.2 to 1 times nearer than 6 m;
            // and told how far the eye is, for the parts shown only near or far
            float eyeAway = _host != null ? (_host.Player.CameraInfo.Position - spot).Length / PrimeShotScale : 0;
            if (mp3 && eyeAway < 6 && _host is { Player: { } own } && !own.IsAltForm && !own.Flags2.TestFlag(PlayerFlags2.DrawnThirdPerson))
            {
                burst = PrimeShotFrame(n, spot, 0.2f + 0.8f * eyeAway / 6);
            }
            // Prime 1: as big whatever the charge. Prime 1 and Echoes: seen in first person from nearer than 4 m the effect is
            // smaller, 0.25 to 1 times, and a second mark within 0.1 m and 0.75 s of one isn't added
            if (closeRule && _host is { Player: { } eye } && !eye.IsAltForm && !eye.Flags2.TestFlag(PlayerFlags2.DrawnThirdPerson))
            {
                float metres = (eye.CameraInfo.Position - spot).Length / PrimeShotScale;
                if (metres < 4) burst = PrimeShotFrame(n, spot, (charged && !prime1 ? PrimeShotSize(beam) : 1) * (0.25f + 0.75f * metres / 4));
            }
            bool marked = closeRule && _psEnding.Exists(k => k.MarkNew > 0 && (k.MarkAt - spot).LengthSquared < 0.01f * PrimeShotScale * PrimeShotScale);
            var hit = new PrimeShot { Fx = fx, Look = look, Hit = true };
            void Mark(uint id, in Matrix4 where, bool mark = true) => hit.Parts.Add(new PrimeShotPart(
                new RetroParticleSystem(fx.Lib, id, where, follow: false, seed: _psSeed++) { External = mp3 ? new[] { 0, 0, 0, eyeAway, 0 } : null, KidsFirst = mp3 },
                false, false, mark));
            if ((body ? look.BodyImpact : look.Impact) is uint burstId and not 0) Mark(burstId, burst, mark: false);
            if (!marked) foreach (uint q in look.Marks) Mark(q, at);
            if (closeRule && !marked && look.Marks.Count > 0) (hit.MarkAt, hit.MarkNew) = (spot, 45);
            if (hit.Parts.Count > 0 && _psEnding.Count < 96) _psEnding.Add(hit);
        }
        _psHits.Clear();
        bool any = false;
        foreach (PlayerEntity p in PlayerEntity.Players)
        {
            if (p == null) continue;
            if (!_psSeats.TryGetValue(p, out PrimeShotSeat? seat)) _psSeats[p] = seat = new PrimeShotSeat { Heard = p.HostPowerBeamShots };
            PrimeShotFx? fx = PrimeShotsOf(p);
            p.HostOwnPowerBeamShots = fx != null;
            p.HostOwnPowerBeamSfx = fx != null && _sfx != null && fx.Sounds.ContainsKey("fire") && fx.Sounds.ContainsKey("chargefire");
            p.HostOwnPowerBeamHitSfx = fx != null && _sfx != null && fx.Sounds.ContainsKey("hit") && fx.Sounds.ContainsKey("chargehit");
            if (fx != null) (seat.Fx, any) = (fx, true);
            PrimeShotSounds(p, seat, fx);
            if (p == _host?.Player && fx == null) _psSmoke.Reset();
            if (p == _host?.Player && fx != null)
            {
                bool power = p.CurrentWeapon == BeamType.PowerBeam && p.Health > 0;
                if (!power) _psSmoke.Reset();
                else _psSmoke.Step(fx, p.Flags1.TestFlag(PlayerFlags1.ShotUncharged), p.Controls.Shoot.IsDown,
                    p.GunAnimation is GunAnimation.Charging or GunAnimation.FullCharge);
            }
            if (p.EquipInfo.Beams is not BeamProjectileEntity[] beams) continue;
            foreach (BeamProjectileEntity b in beams)
            {
                bool alive = b.HostPowerBeamLook && b.Lifespan > 0 && !b.Flags.TestFlag(BeamFlags.Collided);
                _psLive.TryGetValue(b, out PrimeShot? shot);
                if (shot != null && (!alive || b.SpawnPosition != shot.Bolt.Spawn || b.Age < shot.Bolt.Age))
                {
                    EndPrimeShot(shot);
                    _psLive.Remove(b);
                    shot = null;
                }
                if (!alive || seat.Fx == null) continue;
                if (shot == null) _psLive[b] = shot = StartPrimeShot(b, seat.Fx);
                shot.Bolt.Age = shot.BendAge = b.Age;
                shot.Bolt.Pos = BoltDrawn(shot.Bolt, b);
                StepPrimeShot(shot, PrimeShotFrame(shot.Bolt.Dir, shot.Bolt.Pos, shot.Scale));
            }
        }
        for (int i = _psEnding.Count - 1; i >= 0; i--)
        {
            PrimeShot shot = _psEnding[i];
            StepPrimeShot(shot, null);
            shot.BendAge += 1 / 60f;
            if (shot.MarkNew > 0) shot.MarkNew--;
            shot.Parts.RemoveAll(s_psDone);
            shot.Trails.RemoveAll(t => t.Trail.Done);
            if (shot.Parts.Count == 0 && shot.Trails.Count == 0 && (shot.Hit || !shot.Look.Bends || shot.BendAge >= 1)) _psEnding.RemoveAt(i);
        }
        if (!any && _psLive.Count == 0) _psTextures.Clear();
        PrimeHitSounds();
    }

    PrimeShot StartPrimeShot(BeamProjectileEntity b, PrimeShotFx fx)
    {
        Vector3 dir = b.Direction.LengthSquared > 1e-6f ? b.Direction.Normalized() : Vector3.UnitZ;
        var bolt = new BlasterBolt { Spawn = b.SpawnPosition, Age = b.Age, Dir = dir, SimDir = dir };
        bolt.Lead = MathF.Max(0, Vector3.Dot(b.Position - b.SpawnPosition, dir));
        if (b.Owner is PlayerEntity { IsMainPlayer: true } op && !op.Flags2.TestFlag(PlayerFlags2.DrawnThirdPerson))
        {
            bolt.OwnView = true;
            bolt.Shooter = op;
            bolt.Gun0 = op.GunDrawTransform.Inverted();
        }
        BoltPath(bolt, b);
        bolt.Pos = bolt.First = BoltDrawn(bolt, b);
        bolt.HasFirst = true;
        bool charged = b.Flags.TestFlag(BeamFlags.Charged) && fx.Charged != null;
        PrimeShotFx.Look look = charged ? fx.Charged! : fx.Shot!;
        var shot = new PrimeShot { Bolt = bolt, Fx = fx, Look = look, Scale = charged ? PrimeShotSize(b) : 1, Owner = b.Owner, BendAge = b.Age };
        Matrix4 at = PrimeShotFrame(bolt.Dir, bolt.Pos, shot.Scale);
        RetroParticleSystem? New(uint id, bool rides) => id == 0 ? null : new RetroParticleSystem(fx.Lib, id, at, follow: rides, seed: _psSeed++) { KidsFirst = fx.Game == "mp3", Speed = look.Speed };
        if (New(look.Main, look.MainRides) is { } main) shot.Parts.Add(new PrimeShotPart(main, look.MainRides, look.MainGone));
        if (New(look.Second, look.SecondRides) is { } second) shot.Parts.Add(new PrimeShotPart(second, look.SecondRides, look.SecondGone));
        (shot.Head, shot.Head2, shot.Near, shot.Far) = (New(look.Head, true), New(look.Head2, true), New(look.TailNear, true), New(look.TailFar, true));
        foreach ((MphRecomp.Import.Retro.Part.Swoosh d, bool rides) in look.Trails)
        {
            var trail = new RetroSwoosh(d, _psSeed++) { Path = !rides };
            if (!rides) trail.Place(at);
            shot.Trails.Add((trail, rides));
        }
        return shot;
    }

    // at: the live shot's place; null: an ended one, run out where it is
    static void StepPrimeShot(PrimeShot shot, Matrix4? at)
    {
        foreach (PrimeShotPart k in shot.Parts)
        {
            if (at is Matrix4 m) k.Sys.Transform = m;
            k.Sys.Step();
        }
        if (at != null)
        {
            shot.Head?.Step();
            shot.Head2?.Step();
            shot.Near?.Step();
            shot.Far?.Step();
        }
        foreach ((RetroSwoosh trail, bool rides) in shot.Trails)
        {
            if (at is Matrix4 m && !rides) trail.Place(m);
            trail.Step();
        }
    }

    static readonly Predicate<PrimeShotPart> s_psDone = k => Dropped(k, k.Sys.Done), s_psGone = k => Dropped(k, k.Gone);
    static bool Dropped(PrimeShotPart k, bool gone)
    {
        if (gone) k.Sys.Recycle();
        return gone;
    }

    void EndPrimeShot(PrimeShot shot)
    {
        shot.Parts.RemoveAll(s_psGone);
        foreach (PrimeShotPart k in shot.Parts) k.Sys.Emitting = false;
        foreach ((RetroSwoosh trail, _) in shot.Trails) trail.Emitting = false;
        (shot.Head, shot.Head2, shot.Near, shot.Far) = (null, null, null, null);
        shot.Bolt.Live = false;
        _psEnding.Add(shot);
    }

    // a charged shot is as big as its charge (Prime 1 and Echoes; Corruption's taken to be the same)
    static float PrimeShotSize(BeamProjectileEntity b) => b.HostPowerBeamCharge > 0 ? b.HostPowerBeamCharge : 1;

    // Retro's axes (Y forward, Z up) in metres along a shot
    static Matrix4 PrimeShotFrame(Vector3 dir, Vector3 at, float scale) => BoltFrame(dir, at, scale * PrimeShotScale / BlasterFxScale);

    // after the drone and the blaster set these plainly each step, before the Hyper Beam and the Paralyzer chain theirs on
    // (theirs are never taken as the ones to hand on to: they hand on to ours, ChainHyperBeamImpact)
    void ChainPrimeShotImpact()
    {
        if (_psLoaded.Count == 0) return;
        _psImpact ??= OnPrimeShotHit;
        _psHitSfx ??= OnPrimeShotHitSfx;
        var impact = BeamProjectileEntity.HostImpact;
        if (impact != _psImpact && (impact == null || impact != _hbImpact && impact != _paraImpact))
        {
            _psPrevImpact = impact;
            BeamProjectileEntity.HostImpact = _psImpact;
        }
        else if (impact != _psImpact) ChainBehind(ref _hbPrevImpact, ref _paraPrevImpact);
        var sound = BeamProjectileEntity.HostHitSfx;
        if (sound != _psHitSfx && (sound == null || sound != _hbHitSfx && sound != _paraHitSfx))
        {
            _psPrevHitSfx = sound;
            BeamProjectileEntity.HostHitSfx = _psHitSfx;
        }
        else if (sound != _psHitSfx) ChainBehindSfx(ref _hbPrevHitSfx, ref _paraPrevHitSfx);
    }

    // nothing set them afresh this step, so the last in the chain is the Hyper Beam's or the Paralyzer's: ours goes under it
    void ChainBehind(ref Action<BeamProjectileEntity, CollisionResult, bool>? hyper, ref Action<BeamProjectileEntity, CollisionResult, bool>? para)
    {
        ref var under = ref hyper;
        if (BeamProjectileEntity.HostImpact == _paraImpact && para != _hbImpact) under = ref para;
        if (under == _psImpact) return;
        _psPrevImpact = under;
        under = _psImpact;
    }

    void ChainBehindSfx(ref Action<BeamProjectileEntity>? hyper, ref Action<BeamProjectileEntity>? para)
    {
        ref var under = ref hyper;
        if (BeamProjectileEntity.HostHitSfx == _paraHitSfx && para != _hbHitSfx) under = ref para;
        if (under == _psHitSfx) return;
        _psPrevHitSfx = under;
        under = _psHitSfx;
    }

    void OnPrimeShotHit(BeamProjectileEntity beam, CollisionResult col, bool expired)
    {
        if (!beam.HostPowerBeamLook) _psPrevImpact?.Invoke(beam, col, expired);
        else if (_psHits.Count < 64) _psHits.Add((beam, col, expired, beam.HostHitBody));
    }

    void OnPrimeShotHitSfx(BeamProjectileEntity beam)
    {
        if (!beam.HostPowerBeamLook) _psPrevHitSfx?.Invoke(beam);
        else if (_psHitSounds.Count < 64) _psHitSounds.Add((beam, beam.Position, beam.Flags.TestFlag(BeamFlags.Charged)));
    }

    int PrimeShotRate(PrimeShotFx.Sound s) => HyperBeamRate((s.Pcm, s.Rate, s.Volume, s.Pitch, s.Spread, s.LoopStart));

    void PrimeHitSounds()
    {
        foreach ((BeamProjectileEntity beam, Vector3 at, bool charged) in _psHitSounds)
        {
            if (_sfx == null || beam.Owner is not PlayerEntity by || !_psSeats.TryGetValue(by, out PrimeShotSeat? seat)) continue;
            if (seat.Fx?.Sounds.GetValueOrDefault(charged ? "chargehit" : "hit") is not { } s) continue;
            HyperSfxPlace(_psHitSound, at, false);
            HyperSfxOneShot(s.Pcm, PrimeShotRate(s), DroneSfxVolume * s.Volume, _psHitSound, PrimeShotHitCap);
        }
        _psHitSounds.Clear();
    }

    // the cannon's: a shot as it is fired, and the charge held: from where its clip begins, as in
    // each game (MPH's own Charging animation, UpdateGunAnimation), and faded out by the sound's own time once let go
    void PrimeShotSounds(PlayerEntity p, PrimeShotSeat seat, PrimeShotFx? fx)
    {
        int shots = p.HostPowerBeamShots;
        bool fired = shots > seat.Heard;
        seat.Heard = shots;
        bool on = fx != null && _sfx != null && p.HostOwnPowerBeamSfx;
        if (!on && seat.Charge == null) return;
        bool self = p.IsMainPlayer && !p.IsAltForm && !PlayerEntity.HostMainSoundsPlaced;
        Vector3 at = BlasterTip(p) ?? p.Position;
        if (on && fired && fx!.Sounds.TryGetValue(p.HostPowerBeamLastCharged ? "chargefire" : "fire", out PrimeShotFx.Sound? s))
        {
            HyperSfxPlace(_psShotSound, at, self);
            HyperSfxOneShot(s.Pcm, PrimeShotRate(s), DroneSfxVolume * s.Volume, _psShotSound, PrimeShotGunCap);
        }
        bool charging = on && p.Health > 0 && !p.IsAltForm && p.CurrentWeapon == BeamType.PowerBeam
            && p.EquipInfo.ChargeLevel >= Math.Max(p.EquipInfo.Weapon.MinCharge * 2, 1);
        HyperSfxPlace(seat.Sound, at, self);
        if (!charging)
        {
            if (seat.Charge != null) _sfx?.FadePcm(seat.Charge, fx?.Sounds.GetValueOrDefault("charge")?.FadeMs ?? 0);
            seat.Charge = null;
        }
        else if (seat.Charge != null) _sfx!.MovePcm(seat.Charge, DroneSfxVolume * (fx!.Sounds.GetValueOrDefault("charge")?.Volume ?? 1), seat.Sound);
        else if (fx!.Sounds.TryGetValue("charge", out PrimeShotFx.Sound? hum))
        {
            seat.Charge = _sfx!.PlayPcmLoop(hum.Pcm, PrimeShotRate(hum), DroneSfxVolume * hum.Volume, seat.Sound, hum.LoopStart);
        }
    }

    // DrawSkins (MatchSkins.cs), with the other see-through effects
    void DrawPrimeShots(Scene scene, SuitPass pass)
    {
        if (pass != SuitPass.Additive || _host == null || scene != _host.Scene) return;
        if (_psTextures.Count > 0 && FxGl())
        {
            (uint tex, byte from) = _psTextures.Dequeue();
            FxTexture(tex, from);
        }
        if (_psLive.Count == 0 && _psEnding.Count == 0 || !FxGl()) return;
        Matrix4 view = scene.ViewMatrix, proj = scene.PerspectiveMatrix, vp = view * proj;
        Vector3 camera = view.Inverted().Row3.Xyz;
        BeginGunFx(depthTest: true);
        _pbOn = true; // (only Corruption's sprites say how much they bloom: CampaignRenderer.PrimeBloom.cs)
        // the bend only on the screen of the player who fired it (owner 2026-12-26): this device's, or the one whose view a
        // split screen or a replay draws; nobody's in a free camera
        PlayerEntity? eyes = PlayerEntity.HostNoViewer ? null : PlayerEntity.HostHudSeat ?? (PlayerEntity.HostMainSpectated ? null : _host.Player);
        // (a shot that has landed or run out too: DrawPrimeBend)
        foreach (PrimeShot shot in _psEnding) if (!shot.Hit && Bent(shot)) DrawPrimeBend(shot, null, scene, vp);
        foreach ((BeamProjectileEntity beam, PrimeShot shot) in _psLive) if (Bent(shot)) DrawPrimeBend(shot, beam, scene, vp);
        bool Bent(PrimeShot shot) => shot.Look.Bends && shot.BendAge < 1 && eyes != null && shot.Owner == eyes;
        // Corruption draws every mark on the walls before any effect (rs5mp3_p.dol 0x8026fa74): the black scorch over the
        // flash halved its white middle
        _psModels.Clear();
        foreach (PrimeShot shot in _psEnding)
        {
            if (!shot.Hit || shot.Fx.Game != "mp3") continue;
            foreach (PrimeShotPart k in shot.Parts) if (k.Mark) k.Sys.CollectModels(_psModels);
            DrawGunModels(_psModels, shot.Fx.Models, vp, null);
            _psModels.Clear();
        }
        // (every shot's sprites drawn together at the end: the see-through ones share one copy of the picture)
        _gunBoards.Clear();
        foreach (PrimeShot shot in _psEnding) DrawPrimeShot(shot, null, scene, vp, camera);
        foreach ((BeamProjectileEntity beam, PrimeShot shot) in _psLive) DrawPrimeShot(shot, beam, scene, vp, camera);
        if (_gunBoards.Count > 0) DrawGunBoards(view, proj, null, null);
        _pbOn = false;
        EndGunFx(false);
        GLES30.GlDepthMask(true); // (MphRead's own state back, as DrawBlasterFx leaves it)
        GLES30.GlEnable(GLES30.GlBlend);
        GLES30.GlDisable(CullFaceCap);
    }

    void DrawPrimeShot(PrimeShot shot, BeamProjectileEntity? beam, Scene scene, in Matrix4 vp, Vector3 camera)
    {
        _psModels.Clear();
        Matrix4 at = default;
        Vector3 pos = default, dir = default;
        if (beam != null)
        {
            BoltSeen(shot.Bolt, beam, scene, out pos, out dir);
            at = PrimeShotFrame(dir, pos, shot.Scale);
            DrawPrimeTail(shot, pos, dir, vp, camera);
            AddPrimeHead(shot.Head, at);
            AddPrimeHead(shot.Head2, at);
        }
        foreach ((RetroSwoosh trail, bool rides) in shot.Trails)
        {
            if (rides && beam == null) continue;
            _blasterVerts.Clear();
            trail.Triangles(rides ? at : beam != null ? SmoothCarry(beam, scene) : Matrix4.Identity, _blasterVerts, camera);
            if (_blasterVerts.Count == 0) continue;
            if (_blasterVerts.Count * 10 > _fxVerts.Length) Array.Resize(ref _fxVerts, Math.Max(_fxVerts.Length * 2, _blasterVerts.Count * 10));
            int n = 0;
            foreach (RetroSwoosh.Vertex v in _blasterVerts) Vert(ref n, vp, v.Pos, (v.Uv.X, v.Uv.Y), v.Color);
            DrawRun(trail.Texture, shot.Fx.Game == "mp3" ? trail.Mode.Blend : trail.Additive ? RetroBlend.Add : RetroBlend.Alpha, n, white: trail.Texture == 0);
        }
        if (shot.Fx.Game == "mp3")
        {
            int first = _gunBoards.Count, from = first;
            foreach (PrimeShotPart k in shot.Parts)
            {
                if (k.Mark) continue;
                if (beam != null && k.Rides) k.Sys.Place(at);
                k.Sys.CollectInOrder(_gunBoards, _psModels);
            }
            if (_psModels.Count == 0) return; // (no models: with the rest)
            // the models between the sprites, each where Corruption draws it
            for (int m = 0; m < _psModels.Count;)
            {
                int upTo = _psModels[m].Before;
                if (upTo > from) DrawGunBoards(scene.ViewMatrix, scene.PerspectiveMatrix, null, null, from, upTo);
                from = Math.Max(from, upTo);
                _psNow.Clear();
                for (; m < _psModels.Count && _psModels[m].Before == upTo; m++) _psNow.Add(_psModels[m]);
                DrawGunModels(_psNow, shot.Fx.Models, vp, null);
            }
            DrawGunBoards(scene.ViewMatrix, scene.PerspectiveMatrix, null, null, from);
            _gunBoards.RemoveRange(first, _gunBoards.Count - first);
            return;
        }
        foreach (PrimeShotPart k in shot.Parts)
        {
            if (beam != null && k.Rides) k.Sys.Place(at);
            k.Sys.CollectAgain(_gunBoards);
            k.Sys.CollectModels(_psModels);
        }
        DrawGunModels(_psModels, shot.Fx.Models, vp, null);
    }

    // the picture pulled in towards a charged shot for its first second, read in each game's own program: Prime 1 mp1.dol
    // 0x802bbbb8 (table 0x802bee50), Echoes 0x80169524 / 0x8026dddc (0x80270ec8), Corruption rs5mp3_p.dol 0x800722bc /
    // 0x8047cf04 (0x8047a8a8). All three have the same numbers: a square of 192 pixels of their 640 x 448 picture on the
    // shot, whatever its distance, the bend strongest at its middle, 0 from 14 texels out of the 32 x 32 table they build
    // for it; 0.75 at the start, falling to 0. None asks whether the shot still flies: it fades on where the shot stopped,
    // the whole second, as the games keep a stopped shot until its effects' own lifetimes are over (PSLT: 128 frames or none
    // in every charged shot; Echoes 0x8025ae48, 0x802d7da8; Corruption 0x80498a84, 0x80359e80).
    // Corruption shows its 640 pixels across a 16:9 screen, the other two across 4:3, so its bend is that much wider than
    // tall. Behind the gun, under the shot's own effects, through anything else in the way, as they draw it
    const uint PrimeBendTexture = 0xfffffff1;
    void DrawPrimeBend(PrimeShot shot, BeamProjectileEntity? beam, Scene scene, in Matrix4 vp)
    {
        if (_gtBroken) return;
        Vector3 pos = shot.Bolt.Pos; // (where it stopped; the beam itself may be another shot by now)
        if (beam != null) BoltSeen(shot.Bolt, beam, scene, out pos, out _);
        Vector4 c = FxClip(vp, pos);
        if (c.W <= 0.02f) return;
        (int vx, int vy, int w, int h) = GLES30.Viewport();
        if (w < 16 || h < 16) return;
        if (!_fxTex.ContainsKey(PrimeBendTexture))
        {
            var px = new int[32 * 32];
            for (int i = 0; i < px.Length; i++)
            {
                var d = new Vector2(i % 32 - 14, i / 32 - 14);
                float r = d.Length;
                d = r > 0 && r <= 14 ? d / r * ((14 - r) / 14) : Vector2.Zero;
                uint across = (uint)Math.Clamp(128 * d.X + 128, 0, 255), down = (uint)Math.Clamp(128 * d.Y + 128, 0, 255);
                px[i] = (int)(across << 24 | down * 0x010101u);
            }
            FxTextureUp(PrimeBendTexture, 0, px, 32, 32);
        }
        float x = c.X / c.W, y = c.Y / c.W, aspect = shot.Fx.Game == "mp3" ? 16 / 9f : 4 / 3f, hx = 96 / 320f * aspect * h / w, hy = 96 / 224f;
        if (x + hx <= -1 || x - hx >= 1 || y + hy <= -1 || y - hy >= 1) return;
        _gunCopied = false;
        if (!GunFxCopy(vx, vy, w, h)) return;
        float z = PrimeGunHeldDepth(scene) ?? -1;
        int n = 0;
        Vector4 At(float sx, float sy) => new(x + sx * hx, y + sy * hy, z, 1);
        VertAt(ref n, At(-1, 1), (0, 0), Vector4.One); VertAt(ref n, At(1, 1), (1, 0), Vector4.One); VertAt(ref n, At(-1, -1), (0, 1), Vector4.One);
        VertAt(ref n, At(-1, -1), (0, 1), Vector4.One); VertAt(ref n, At(1, 1), (1, 0), Vector4.One); VertAt(ref n, At(1, -1), (1, 1), Vector4.One);
        DrawBent(0.5f, 0.5f, w - 0.5f, h - 0.5f, vx, vy, w, h, 0.25f * 0.75f * (1 - shot.BendAge), _fxTex[PrimeBendTexture], _fxWhite, RetroBlend.Alpha, n,
            across: aspect * 448 / 640);
    }

    void AddPrimeHead(RetroParticleSystem? head, in Matrix4 at)
    {
        if (head == null) return;
        head.Place(at);
        _psOne.Clear();
        head.Collect(_psOne);
        foreach (RetroBillboard bb in _psOne) _gunBoards.Add(bb with { Color = new Vector4(bb.Color.Xyz * 2, bb.Color.W) });
    }

    // Echoes' strip behind the charged shot: TSZE / 2 wide, TLEN x TSZE long, one colour at the shot and one at its far end
    void DrawPrimeTail(PrimeShot shot, Vector3 pos, Vector3 dir, in Matrix4 vp, Vector3 camera)
    {
        if (shot.Near == null || shot.Far == null) return;
        RetroBillboard? End(RetroParticleSystem s)
        {
            s.Place(Matrix4.Identity);
            _psOne.Clear();
            s.Collect(_psOne);
            return _psOne.Count > 0 ? _psOne[0] : null;
        }
        if (End(shot.Near) is not { } near || End(shot.Far) is not { } far) return;
        Vector3 side = Vector3.Cross(pos - camera, dir);
        if (side.LengthSquared <= 1e-12f) return;
        float size = near.Size * PrimeShotScale * shot.Scale;
        side = side.Normalized() * (size * 0.25f);
        Vector3 end = pos - dir * (far.Size * size);
        Vector4 a = new(near.Color.Xyz * 2, near.Color.W), b = new(far.Color.Xyz * 2, far.Color.W);
        int n = 0;
        Vert(ref n, vp, pos + side, (1, 0), a); Vert(ref n, vp, end + side, (0, 0), b); Vert(ref n, vp, end - side, (0, 1), b);
        Vert(ref n, vp, pos + side, (1, 0), a); Vert(ref n, vp, end - side, (0, 1), b); Vert(ref n, vp, pos - side, (1, 1), a);
        DrawRun(shot.Look.TailTexture, shot.Look.TailAdded ? RetroBlend.Add : RetroBlend.Alpha, n);
    }

    // a replay restarting its match (ResetDroneFx)
    void ResetPrimeShots()
    {
        foreach (PrimeShotSeat seat in _psSeats.Values) if (seat.Charge != null) _sfx?.StopPcm(seat.Charge);
        _psSeats.Clear();
        _psLive.Clear();
        _psEnding.Clear();
        _psHits.Clear();
        _psHitSounds.Clear();
        _psSmoke.Reset();
    }
}
