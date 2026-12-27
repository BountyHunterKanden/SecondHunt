using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using MphRead;
using MphRead.Entities;
using MphRecomp.Import.Guns;
using MphRecomp.Import.Retro;
using OpenTK.Mathematics;

namespace MphRecomp.Campaign
{
    // The Power Beam's muzzle flash and charge glow on a Prime cannon, by its own game's rules (Import/Guns/GunFx.cs has them
    // from the disc; the app draws them, CampaignRenderer.PrimeGunFx.cs). What Prime 1 does with them:
    //   the flash (PowerMuzzle) runs all the time and shows for 1/16 s from a shot, 3 pictures at 60 a second (the
    //   shot's own step counts); it stands still through a charge, and a charged shot shows its last particles burning
    //   out with no new ones (6 frames at most)
    //   the charge fills in 1.8 s; its glow (PowerCharge) starts new 1 s in, with the charge loop, and carries the light
    //   that falls on the cannon, as strong as the charge; the second glow (PowerAuxMuzzle) joins at full charge
    //   all of them at the muzzle, twice their size, moving with the gun
    //   the light beams (Power2nd_1) start with the glow and are gone with the charge; at the cannon's "elbow" locator, turned
    //   with it, twice their size, drawn after the gun
    // The other beams that charge get the light beams too, in the colour the cannon's lights take for the weapon (owner
    // 2026-12-25). Prime has its own for its Wave, Ice and Plasma Beams, on those beams' own cannon models; MPH's beams all
    // use the Power Beam's cannon here, so they use that one's.
    // Echoes keeps that flow (its charge clip begins at 0.25 s); it has no aux glow, and its glow carries no light.
    // Corruption (read from its program, 2026-12-26) starts the glow and the light beams with the charge clip, 0.25 s in;
    // letting go removes both at once; no light here either. Its light beams throw an arc of electricity (an ELSC, 60 frames
    // in), which RetroElectric runs. Its two flashes, PowerMuzzleFlash and a charged shot's own PowerChargeMuzzleFlash, are
    // there all the time, but each makes particles only in the 1/16 s after its shot, and those live their time out
    // (rs5mp3_p.dol 0x801cc7c8), so nothing about the charge cuts them short.
    public sealed class PrimeGunEffects
    {
        const float FlashTime = 0.0625f, ChargeTime = 1.8f;
        readonly float _glowAt = 1f, _clipAt = 0.35f;
        const float Step = 1 / 60f;

        // a model particle's triangles: x y z u v per vertex, Retro's axes
        public sealed record Model(uint Texture, float[] Verts, bool Added = false); // Added: whatever its particle says

        public readonly string Dir;
        public readonly RetroParticles Lib;
        public readonly Dictionary<uint, Model> Models = new();
        // "mp1", "mp2" or "mp3"
        public readonly string Game;
        readonly uint _muzzleId, _auxId, _chargeId, _beamsId, _chargeFlashId;
        RetroParticleSystem? _flash, _aux, _charge, _beams, _chargeFlash;
        // the light beams' arcs: what to start, and on which of their frames
        readonly List<(int Frame, Elsc Arc)> _arcs = new();
        readonly List<RetroElectric> _arcsOn = new();
        int _beamFrame;
        float _flashLeft, _held;
        bool _burnOut; // a charged shot's: the flash's last particles
        bool _flashCharged; // Corruption: which of its two flashes the time is for
        int _seed;

        PrimeGunEffects(string dir, string game, RetroParticles lib, uint muzzle, uint aux, uint charge, uint beams, uint chargeFlash)
        {
            (Dir, Game, Lib, _muzzleId, _auxId, _chargeId, _beamsId, _chargeFlashId) = (dir, game, lib, muzzle, aux, charge, beams, chargeFlash);
            if (game != "mp1") _clipAt = 0.25f;
            if (game != "mp3") return;
            _glowAt = _clipAt;
            foreach (Part.Spawn k in lib.Get(beams)?.Spawns ?? new())
            {
                string arc = Path.Combine(dir, k.Part.ToString("x8") + ".elsc");
                if (File.Exists(arc)) _arcs.Add((k.Frame, Elsc.Load(File.ReadAllBytes(arc), mp3: true)));
            }
        }

        // a gun folder's effects, null when it was imported without them
        public static PrimeGunEffects? Load(string gunDir)
        {
            string dir = Path.Combine(gunDir, GunFx.Dir), cfg = Path.Combine(dir, GunFx.Cfg);
            if (!File.Exists(cfg)) return null;
            string game = "mp1";
            foreach (string line in File.ReadAllLines(cfg)) if (line.StartsWith("game ")) game = line[5..].Trim();
            RetroParticles lib = RetroParticles.Load(dir, mp3: game == "mp3", echoes: game == "mp2");
            if (game == "mp2") lib.EchoesFull = true;
            else if (game == "mp3") lib.RetroRules = lib.CorruptionFull = true;
            else lib.Prime1Rules = lib.Prime1Pulls = true;
            uint Id(string role)
            {
                foreach (string line in File.ReadAllLines(cfg))
                {
                    string[] w = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (w.Length == 2 && w[0] == role && UInt32.TryParse(w[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint id)
                        && lib.Get(id) != null) return id;
                }
                return 0;
            }
            var fx = new PrimeGunEffects(dir, game, lib, Id("muzzle"), Id("aux"), Id("charge"), Id("beams"), Id("chargeflash"));
            if (fx._muzzleId == 0 || fx._chargeId == 0) return null;
            foreach ((uint id, Model m) in LoadModels(dir)) fx.Models[id] = m;
            return fx;
        }

        // a folder's model particles' models (GunFx's .fxm)
        public static Dictionary<uint, Model> LoadModels(string dir)
        {
            var models = new Dictionary<uint, Model>();
            foreach (string f in Directory.GetFiles(dir, "*.fxm"))
            {
                if (!UInt32.TryParse(Path.GetFileNameWithoutExtension(f), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint id)) continue;
                using var r = new BinaryReader(File.OpenRead(f));
                if (Encoding.ASCII.GetString(r.ReadBytes(GunFx.ModelMagic.Length)) != GunFx.ModelMagic) continue;
                uint tex = r.ReadUInt32();
                var v = new float[r.ReadInt32() * 5];
                for (int i = 0; i < v.Length; i++) v[i] = r.ReadSingle();
                models[id] = new Model(tex, v);
            }
            return models;
        }

        // the light beams' textures: their systems', from _beamsId down
        public IEnumerable<uint> BeamTextures()
        {
            var seen = new HashSet<uint>();
            var left = new Stack<uint>();
            left.Push(_beamsId);
            while (left.TryPop(out uint id))
            {
                if (!seen.Add(id) || Lib.Get(id) is not { } part) continue;
                if (part["TEXR"] is { Id: not (0 or UInt32.MaxValue) } tex) yield return tex.Id;
                foreach (var k in part.Spawns) left.Push(k.Part);
            }
        }

        public float ChargeFactor => Math.Min(1, _held / ChargeTime);
        public bool FlashOn => _flashLeft > 0 || _burnOut || Corruption && (_flash?.LiveParticles > 0 || _chargeFlash?.LiveParticles > 0);
        bool Corruption => Game == "mp3";
        public float GlowAt => _glowAt;
        public bool GlowOn => _charge != null;
        public bool AuxOn => _aux != null && _held >= ChargeTime;
        public bool Any => FlashOn || GlowOn;
        public bool BeamsOn => _beams != null;
        // the light beams in the weapon's colour, not the disc's own (every weapon but the Power Beam)
        public bool BeamsTinted { get; private set; }

        // one 60 Hz step with the player's gun state
        public void Update(PlayerEntity player)
        {
            bool power = player.CurrentWeapon == BeamType.PowerBeam && player.Health > 0;
            bool beam = player.CurrentWeapon != BeamType.Missile && player.Health > 0;
            bool charging = beam && player.GunAnimation is GunAnimation.Charging or GunAnimation.FullCharge;
            bool shot = power && player.Flags1.TestFlag(PlayerFlags1.ShotUncharged);
            bool chargedShot = power && player.Flags1.TestFlag(PlayerFlags1.ShotCharged);
            Advance(charging && beam && !chargedShot, shot, power, player.GunAnimation == GunAnimation.FullCharge, chargedShot);
        }

        // charging: the charge is held (its clip, 0.35 s into it, has begun); shot: an uncharged one went out this step;
        // chargedShot: a charged one did
        public void Advance(bool charging, bool shot, bool power = true, bool full = false, bool chargedShot = false)
        {
            if (Corruption) CorruptionFlash(shot, chargedShot, power);
            else PrimeFlash(charging, shot, power, chargedShot);
            if (!charging)
            {
                _held = 0;
                _charge = _aux = _beams = null;
                _arcsOn.Clear();
                return;
            }
            BeamsTinted = !power;
            _held = _held == 0 ? (full ? Math.Max(1, _glowAt) : _clipAt) : _held + Step;
            if (_held < _glowAt) return;
            if (_beamsId != 0)
            {
                if (_beams == null) (_beams, _beamFrame) = (New(_beamsId), 0);
                foreach ((int frame, Elsc arc) in _arcs)
                {
                    if (frame == _beamFrame) _arcsOn.Add(new RetroElectric(arc, ++_seed) { Sheet = Lib.TextureSize(arc.Texture) ?? (0, 0) });
                }
                _beamFrame++;
                _beams.Step();
                foreach (RetroElectric e in _arcsOn) e.Step();
            }
            if (!power)
            {
                _charge = _aux = null;
                return;
            }
            if (_charge == null)
            {
                _charge = New(_chargeId);
                if (_auxId != 0) _aux = New(_auxId);
            }
            _charge.Step();
            _aux?.Step();
        }

        void CorruptionFlash(bool shot, bool chargedShot, bool power)
        {
            if (!power)
            {
                _flash = _chargeFlash = null;
                _flashLeft = 0;
                return;
            }
            _flash ??= New(_muzzleId, kidsFirst: true);
            if (_chargeFlashId != 0) _chargeFlash ??= New(_chargeFlashId, kidsFirst: true);
            if (shot || chargedShot) (_flashLeft, _flashCharged) = (FlashTime, chargedShot && _chargeFlash != null);
            // (4 steps make particles: the time is counted down on the steps after the shot's own. Taken off on the shot's step
            // too it was 3, and the core burned out a frame early: the game shows it for 6 frames, 1-2-3-3-2-1 of them at once)
            _flash.Emitting = _flashLeft > 0 && !_flashCharged;
            _flash.Step();
            if (_chargeFlash != null)
            {
                _chargeFlash.Emitting = _flashLeft > 0 && _flashCharged;
                _chargeFlash.Step();
            }
            _flashLeft = Math.Max(0, _flashLeft - Step);
        }

        void PrimeFlash(bool charging, bool shot, bool power, bool chargedShot)
        {
            if (_flash == null) _flash = New(_muzzleId);
            if (chargedShot && _chargeFlashId == 0) _burnOut = true;
            else if (!power || charging || shot) _burnOut = false;
            _flash.Emitting = !_burnOut;
            if (!charging) _flash.Step();
            if (_flash.LiveParticles == 0) _burnOut = false;
            bool ownFlash = chargedShot && _chargeFlashId != 0;
            if (ownFlash) _chargeFlash = New(_chargeFlashId);
            else if (shot || charging || !power) _chargeFlash = null;
            _chargeFlash?.Step();
            _flashLeft = !power || charging || chargedShot && !ownFlash ? 0 : Math.Max(0, (shot || ownFlash ? FlashTime : _flashLeft) - Step);
            if (_flashLeft == 0) _chargeFlash = null;
        }

        RetroParticleSystem New(uint id, bool kidsFirst = false) => new(Lib, id, Matrix4.Identity, follow: true, seed: ++_seed) { KidsFirst = kidsFirst };

        public void Reset()
        {
            _flash = _aux = _charge = _beams = _chargeFlash = null;
            _arcsOn.Clear();
            _held = _flashLeft = 0;
            _burnOut = false;
        }

        // what shows now, placed by `at` (the muzzle's Retro axes in metres -> world), in Prime's order
        public void Collect(in Matrix4 at, List<RetroBillboard> boards, List<RetroModelParticle> models)
        {
            Matrix4 m = Matrix4.CreateScale(2) * at;
            void Add(RetroParticleSystem? s)
            {
                if (s == null) return;
                Place(s, m);
                s.CollectAgain(boards);
                s.CollectModels(models);
            }
            if (AuxOn) Add(_aux);
            if (Corruption) foreach (ref RetroBillboard b in CollectionsMarshal.AsSpan(boards)) b.Glow = 0; // (part of the held charge: below)
            if (Corruption)
            {
                Add(_flash);
                Add(_chargeFlash);
                // the held charge passed with the owner without Corruption's bloom (12-26): left as it is
                int held = boards.Count;
                Add(_charge);
                foreach (ref RetroBillboard b in CollectionsMarshal.AsSpan(boards)[held..]) b.Glow = 0;
            }
            else if (GlowOn) Add(_charge);
            else if (FlashOn) Add(_chargeFlash ?? _flash);
        }

        // the light beams, placed by `at` (the elbow's Retro axes in metres -> world), with the glints Echoes' and Corruption's
        // have and Corruption's arcs (Prime 1's are all squares)
        public void CollectBeams(in Matrix4 at, List<RetroModelParticle> models, List<RetroBillboard> boards, List<RetroElectric.Line> arcs)
        {
            if (_beams == null) return;
            Matrix4 place = Matrix4.CreateScale(2) * at;
            Place(_beams, place);
            _beams.CollectModels(models);
            if (Game == "mp1") return;
            _beams.CollectAgain(boards);
            foreach (RetroElectric e in _arcsOn)
            {
                e.Transform = place;
                e.Collect(arcs);
            }
        }

        static void Place(RetroParticleSystem s, in Matrix4 m) => s.Place(m);

        // the charge's light: its colour times the charge, and its strength at one metre (it falls off with the distance
        // squared); false without one
        public bool Light(out Vector3 colour, out float atMetre)
        {
            colour = default;
            atMetre = 0;
            if (_charge == null || !_charge.PointLight(out colour, out atMetre)) return false;
            colour *= ChargeFactor;
            return true;
        }
    }
}
