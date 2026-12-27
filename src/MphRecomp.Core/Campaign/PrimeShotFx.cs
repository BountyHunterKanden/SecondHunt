using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using MphRecomp.Import.Guns;
using MphRecomp.Import.Retro;
using OpenTK.Mathematics;

namespace MphRecomp.Campaign
{
    // The Power Beam's shots of a Prime cannon, read from its import (<suit>/shot/, Import/Guns/GunShotFx.cs) for
    // the app to run and draw (CampaignRenderer.PrimeShotFx.cs). Each shot is a WPSC:
    //   APSM / APS2  its particle effects; AP11 / AP21 on: the whole effect rides the shot, off: only what it makes next is
    //                made at the shot. DP1C / DP2C: gone at once when the shot ends, else they run out
    //   ASW1-3       its trails (AS11-13 on: riding it)
    //   B1TX, B2TX   squares facing the eye on the shot, TTEX a strip behind it: Echoes' charged shot. Their size (B1SE)
    //                and colour change over the shot's life, so each is run here as an effect of one particle living as
    //                long as the shot; the strip is a pair of them (its near and its far end)
    //   COLR         what a hit shows: an effect and a mark
    // Echoes doubles the colour of the squares and the strip (their texture x colour x 2).
    public sealed class PrimeShotFx
    {
        public sealed class Look
        {
            public uint Main, Second, Impact, BodyImpact, Head, Head2, TailNear, TailFar;
            public bool MainRides, SecondRides, MainGone, SecondGone, TailAdded;
            public bool Bends;  // the picture round it bends for its first second: Prime 1's charged shot, and Echoes' and Corruption's by its RWPE
            public Vector3? Speed; // Corruption: the shot's own (IVEC, metres a frame), which its effects are spread by
            public uint TailTexture;
            public readonly List<(Part.Swoosh Trail, bool Rides)> Trails = new();
            public readonly List<uint> Marks = new();
        }

        public sealed record Sound(short[] Pcm, int Rate, float Volume, int Pitch, int Spread, int LoopStart, int FadeMs = 0);

        public readonly string Dir, Game;
        public readonly RetroParticles Lib;
        public readonly Dictionary<uint, PrimeGunEffects.Model> Models;
        public readonly Dictionary<string, Sound> Sounds = new();
        public Look? Shot, Charged;
        // the smoke off the muzzle after a run of shots (0: none)
        public uint Smoke;

        PrimeShotFx(string dir, string game, RetroParticles lib) => (Dir, Game, Lib, Models) = (dir, game, lib, PrimeGunEffects.LoadModels(dir));

        // a gun folder's, null when it was imported without them
        public static PrimeShotFx? Load(string gunDir)
        {
            string dir = Path.Combine(gunDir, GunShotFx.Dir), cfg = Path.Combine(dir, GunShotFx.Cfg);
            if (!File.Exists(cfg)) return null;
            string[][] lines = File.ReadAllLines(cfg).Select(l => l.Split(' ', StringSplitOptions.RemoveEmptyEntries)).ToArray();
            string game = lines.FirstOrDefault(l => l.Length == 2 && l[0] == "game")?[1] ?? "";
            if (game is not ("mp1" or "mp2" or "mp3")) return null;
            bool mp3 = game == "mp3", echoes = game == "mp2";
            RetroParticles lib = RetroParticles.Load(dir, mp3: mp3, echoes: echoes);
            if (mp3) lib.RetroRules = lib.CorruptionFull = true;
            else if (echoes) lib.EchoesFull = true;
            else lib.Prime1Rules = lib.Prime1Pulls = lib.Prime1Full = true;
            var fx = new PrimeShotFx(dir, game, lib);
            foreach (string[] l in lines)
            {
                if (l.Length == 4 && l[0] == "role" && UInt32.TryParse(l[3], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint id))
                {
                    if (l[1] == "shot") fx.Shot = fx.ReadShot(id, mp3, echoes);
                    else if (l[1] == "chargeshot")
                    {
                        fx.Charged = fx.ReadShot(id, mp3, echoes);
                        if (game == "mp1" && fx.Charged != null) fx.Charged.Bends = true;
                    }
                    else if (l[1] == "smoke" && lib.Get(id) != null) fx.Smoke = id;
                }
                else if (l.Length == 2 && l[0] == "added" && UInt32.TryParse(l[1], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint glow))
                {
                    if (fx.Models.TryGetValue(glow, out PrimeGunEffects.Model? m)) fx.Models[glow] = m with { Added = true };
                }
                else if (l.Length is 6 or 7 && l[0] == "sound")
                {
                    string wav = Path.Combine(dir, l[1] + ".wav");
                    if (!File.Exists(wav) || MusyX.ReadWav(wav, out int rate) is not { Length: > 0 } pcm) continue;
                    fx.Sounds[l[1]] = new Sound(pcm, rate, Single.Parse(l[2], CultureInfo.InvariantCulture), Int32.Parse(l[3], CultureInfo.InvariantCulture),
                        Int32.Parse(l[4], CultureInfo.InvariantCulture), Int32.Parse(l[5], CultureInfo.InvariantCulture),
                        l.Length == 7 ? Int32.Parse(l[6], CultureInfo.InvariantCulture) : 0); // (6 fields: imported before the fade)
                }
            }
            return fx.Shot != null ? fx : null;
        }

        Look? ReadShot(uint id, bool mp3, bool echoes)
        {
            string File_(uint i, string ext) => Path.Combine(Dir, $"{i:x8}.{ext}");
            if (!File.Exists(File_(id, "wpsc"))) return null;
            Wpsc w = Wpsc.Load(File.ReadAllBytes(File_(id, "wpsc")), mp3, echoes);
            uint Known(uint i) => i != 0 && Lib.Get(i) != null ? i : 0;
            var look = new Look
            {
                Main = Known(w.AssetId("APSM")), Second = Known(w.AssetId("APS2")),
                MainRides = w.Flag("AP11"), SecondRides = w.Flag("AP21"), MainGone = w.Flag("DP1C"), SecondGone = w.Flag("DP2C"),
                Bends = (echoes || mp3) && w.Flag("RWPE"),
            };
            if (mp3 && w["IVEC"] is { Kind: "CNST" } v) look.Speed = new Vector3(v.Kid(0)?.F ?? 0, v.Kid(1)?.F ?? 0, v.Kid(2)?.F ?? 0);
            foreach (string t in new[] { "1", "2", "3" })
            {
                uint s = w.AssetId("ASW" + t);
                if (s != 0 && File.Exists(File_(s, "swhc"))) look.Trails.Add((Part.Swoosh.Load(File.ReadAllBytes(File_(s, "swhc")), mp3), w.Flag("AS1" + t)));
            }
            Part.Elem life = w["PSLT"] ?? new Part.Elem { Cat = Part.Cat.Int, Kind = "CNST", I = 128 };
            uint Square(uint key, string tex, Part.Elem? size, Part.Elem? colour, Part.Elem? turn, bool added)
            {
                if (w[tex] is not { Id: not (0 or UInt32.MaxValue) } picture) return 0;
                var p = new Part { Echoes = echoes, Mp3 = mp3 };
                static Part.Elem One() => new() { Cat = Part.Cat.Int, Kind = "CNST", I = 1 };
                p.Props["TEXR"] = picture;
                p.Props["SIZE"] = size ?? new Part.Elem { Cat = Part.Cat.Real, Kind = "CNST", F = 0.5f };
                p.Props["COLR"] = colour;
                p.Props["ROTA"] = turn;
                p.Props["AAPH"] = new Part.Elem { Cat = Part.Cat.Bool, Kind = "BOOL", B = added };
                p.Props["LTME"] = life;
                p.Props["MAXP"] = One();
                p.Props["PSLT"] = One();
                p.Props["GRTE"] = new Part.Elem { Cat = Part.Cat.Real, Kind = "CNST", F = 1 };
                Lib.Add(id ^ key, p);
                return id ^ key;
            }
            look.Head = Square(1, "B1TX", w["B1SE"], w["B1CL"], w["B1RT"], w.Flag("RB1A"));
            look.Head2 = Square(2, "B2TX", w["B2SE"], w["B2CL"], w["B2RT"], w.Flag("RB2A"));
            look.TailNear = Square(3, "TTEX", w["TSZE"], w["TSCL"], null, true);
            look.TailFar = Square(4, "TTEX", w["TLEN"], w["TECL"], null, true);
            look.TailTexture = w.AssetId("TTEX");
            look.TailAdded = w.Flag("RTLA");
            if (w.AssetId("COLR") is uint table and not 0 && File.Exists(File_(table, "crsc")))
            {
                Crsc c = Crsc.Load(File.ReadAllBytes(File_(table, "crsc")), mp3);
                look.Impact = Known(c.DefaultEffect);
                // (Corruption: a living thing's hit throws a few bits off as well; its other surfaces' are the wall's again)
                look.BodyImpact = mp3 && Known(c.BodyEffect) is uint body and not 0 ? body : look.Impact;
                if (c.DefaultDecal is uint mark and not 0 && File.Exists(File_(mark, "dpsc")))
                {
                    Part.Dpsc d = Part.Dpsc.Load(File.ReadAllBytes(File_(mark, "dpsc")), mp3);
                    for (int q = 1; q <= 2; q++)
                    {
                        if (d.Quad(q, echoes, !echoes && !mp3, whole: mp3) is not Part square) continue;
                        Lib.Add(mark ^ (uint)q, square);
                        look.Marks.Add(mark ^ (uint)q);
                    }
                }
            }
            return look;
        }

        // the smoke off the muzzle: Prime 1 and Echoes count shots in quick succession (one forgotten each 0.2 s, all of them 1 s after
        // the last); 2 s with more than five on the count, and it smokes once the gun has been still for 0.15 s, for 2 s,
        // then runs out
        // Corruption (rs5mp3_p.dol 0x8018533c, 0x801825ec, 0x801cc468): each shot puts 0.2 s on a clock that runs down in real
        // time, so only more than five shots a second fill it; it smokes while the clock is over 1 s and for 2 s after, then
        // runs out. A charge begun empties the clock
        public sealed class SmokeRun
        {
            int _shots;
            float _forget, _still = 2, _hot, _on;
            public RetroParticleSystem? Sys { get; private set; }

            public void Step(PrimeShotFx fx, bool shot, bool trigger, bool charging)
            {
                const float dt = 1 / 60f;
                if (fx.Smoke == 0) return;
                if (fx.Game == "mp3")
                {
                    if (shot) _hot += 0.2f;
                    _hot = charging ? 0 : Math.Max(0, _hot - dt);
                    if (_hot > 1)
                    {
                        Sys ??= new RetroParticleSystem(fx.Lib, fx.Smoke, Matrix4.Identity, follow: true, seed: 1);
                        _on = 2;
                    }
                    else _on = charging ? 0 : Math.Max(0, _on - dt);
                    if (Sys == null) return;
                    Sys.Emitting = _on > 0;
                    Sys.Step();
                    if (!Sys.Emitting && Sys.LiveParticles == 0) Sys = null;
                    return;
                }
                if (_forget >= 0.2f)
                {
                    _forget = 0;
                    if (_shots > 0) _shots--;
                }
                else _forget += dt;
                if (shot) _shots++;
                if (shot || trigger) _still = 0;
                else if (_still < 2)
                {
                    _still += dt;
                    if (_still > 1) (_shots, _hot) = (0, 0);
                }
                if (_shots > 5 && _hot < 2) _hot += dt;
                if (Sys == null)
                {
                    if (_hot <= 2 || _still <= 0.15f) return;
                    Sys = new RetroParticleSystem(fx.Lib, fx.Smoke, Matrix4.Identity, follow: true, seed: 1);
                    _on = 2;
                    return;
                }
                if (_on > 0) _on -= dt;
                else Sys.Emitting = false;
                Sys.Step();
                if (!Sys.Emitting && Sys.LiveParticles == 0) Sys = null;
            }

            public void Reset() => (Sys, _shots, _forget, _still, _hot, _on) = (null, 0, 0, 2, 0, 0);
        }
    }
}
