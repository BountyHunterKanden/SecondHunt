using System;
using System.Collections.Generic;
using MphRead;
using MphRead.Entities;
using MphRead.Formats;
using MphRecomp.Campaign;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// The Hyper Beam's orb shot (MphRead BeamHyperOrb.cs): what a full charge fires for anyone but Dark Samus. Owner 12-23:
// "one of the normal shots, but with a large blue orb leading the shot, and with two smaller orbs that orbit the beam in a
// spiral as it fires" -- our own design, drawn with the textures her Corruption import brings (bodies/MP3DarkSamus/hyper);
// without the import MphRead draws its own (DrawHyperOrb) and this file does nothing.
// - Every part comes from how far along its path the shot is (HyperOrbShot.Along, moved on with the frame's own carry), not
//   from stored trail points: the spiral stays put in the world while the orbs run along it, at any frame rate.
// - The path is the bolt's (BoltDrawn / GunTipPath: from the drawn gun, easing onto the simulation's line), first person
//   on the shot's own straight line from the muzzle, as the press bolt's trails are (HyperLine). Drawing only.
// - At a hit the two orbs spiral out over the surface round a flash, over Corruption's own Hyper Beam impact and mark.
// - Sound: "chargefire" (2.07 s, made for a whole stream) cut to one shot's length; the bolt's impact sound, lower.
internal sealed partial class CampaignRenderer
{
    // the shot's parts, in the simulation's units (a hunter is 1.6 high)
    const float OrbSize = 1.6f, OrbSmallSize = 0.4f;    // across, the textures' own soft edge included
    const float OrbBeamLength = 7, OrbSpiralLength = 9;  // behind the big orb
    const float OrbStep = 0.25f;                         // between two points of the spiral's ribbon
    const float OrbGrow = 3, OrbGrowFrom = 0.4f, OrbGrowOwn = 0.18f; // full size this far out; its size at the gun (own view)
    const float OrbFar = 0.015f, OrbFarMost = 50;         // its shooter's view: this much bigger a unit out, so it stays an orb
    const float OrbNear = 0.8f, OrbClear = 9;             // a hit this close to the camera is small and faint (it hides less), whole from OrbClear on
    const int OrbHitTicks = 20, OrbFadeTicks = 9;
    const uint OrbGlowTex = 0x1ba7513c, OrbBallTex = 0xbd50b934, OrbSmallTex = 0x93420810, OrbSparkTex = 0x005afad3;
    static readonly Vector4 OrbShade = new(0.01f, 0.10f, 0.55f, 0.95f), OrbBlue = new(0.10f, 0.38f, 1, 1),
        OrbDeep = new(0.12f, 0.34f, 1, 1), OrbSky = new(0.30f, 0.70f, 1, 1), OrbWhite = new(0.85f, 0.95f, 1, 1);

    sealed class HyperOrbShot
    {
        public required BlasterBolt Bolt;
        public BeamProjectileEntity? Beam; // while it flies
        public float Along;                // the simulation's distance from the muzzle
        public Vector3 Shift;              // the drawn path's start off the simulation's, gone FadeAt along; Hide: BoltPath's
        public float FadeAt = 1, Hide;
        public int Ended = -1;             // ticks since it hit or ran out (its beam and spiral run on into there)
        public bool Hit;
    }

    sealed class HyperOrbHit
    {
        public Vector3 Pos, Normal, X, Y;
        public float Turn, Seen = 1; // Seen: how much of it is drawn (OrbNear)
        public int Age;
    }

    readonly Dictionary<BlasterBolt, HyperOrbShot> _hoShots = new();
    readonly List<HyperOrbHit> _hoHits = new();
    readonly List<Vector3> _hoHitSounds = new();
    readonly List<BlasterBolt> _hoGone = new();
    readonly List<(Vector3 P, float S, float Left)> _hoLine = new(); // a ribbon being laid: where, the lens's scale, what is left
    int _hoWarm;
    static readonly HyperShotLook HyperOrbLook = new(); // (no systems or trails of Corruption's: all drawn here)

    // which look a shot takes: a stream's burst, the orb's, else the press bolt's
    HyperShotLook HyperLookOf(BeamProjectileEntity b)
        => b.HyperOrb ? HyperOrbLook : b.Flags.TestFlag(BeamFlags.Charged) && _hbBurst != null ? _hbBurst : _hbBeam!;

    void StartHyperOrb(BlasterBolt bolt, BeamProjectileEntity b)
    {
        var orb = new HyperOrbShot { Bolt = bolt, Beam = b, Shift = bolt.Shift, FadeAt = bolt.FadeAt };
        if (bolt.ArmPath)
        {
            orb.Shift = b.HostDrawShift ?? Vector3.Zero;
            orb.FadeAt = b.HostDrawFadeAt > 0 ? b.HostDrawFadeAt : BeamProjectileEntity.HostDrawFade;
            orb.Hide = b.HostDrawHide;
        }
        _hoShots[bolt] = orb;
    }

    // TickHyperBeamFx, first: a tick on for the ended ones
    void TickHyperOrbs()
    {
        for (int i = _hoHits.Count - 1; i >= 0; i--)
        {
            if (++_hoHits[i].Age > OrbHitTicks) _hoHits.RemoveAt(i);
        }
        _hoGone.Clear();
        foreach ((BlasterBolt bolt, HyperOrbShot orb) in _hoShots)
        {
            if (orb.Ended >= 0 && ++orb.Ended > OrbSpiralLength + 1) _hoGone.Add(bolt);
        }
        foreach (BlasterBolt bolt in _hoGone) _hoShots.Remove(bolt);
    }

    void MoveHyperOrb(BlasterBolt bolt, BeamProjectileEntity b)
    {
        if (_hoShots.TryGetValue(bolt, out HyperOrbShot? orb)) orb.Along = MathF.Max(0, Vector3.Dot(b.Position - bolt.Spawn, bolt.SimDir));
    }

    // a hit: the shot stopped there, the impact, Corruption's own under it
    void HyperOrbImpact(RetroParticles lib, BlasterBolt? bolt, Vector3 pos, Vector3 n)
    {
        // a hit right in front of the camera would hide who it hit: a smaller, fainter one there
        float seen = _host == null ? 1 : 0.25f + 0.75f * Math.Clamp(((pos - _host.Scene.CameraPosition).Length - OrbNear) / (OrbClear - OrbNear), 0, 1);
        float turn = 0;
        if (bolt != null && _hoShots.TryGetValue(bolt, out HyperOrbShot? orb))
        {
            orb.Along = MathF.Max(0, Vector3.Dot(pos - bolt.Spawn, bolt.SimDir));
            orb.Hit = true;
            turn = MathF.Tau * orb.Along / BeamProjectileEntity.HyperOrbTurn;
        }
        Vector3 x = Vector3.Cross(n, MathF.Abs(n.Y) < 0.95f ? Vector3.UnitY : Vector3.UnitX).Normalized();
        if (_hoHits.Count < 16) _hoHits.Add(new HyperOrbHit { Pos = pos, Normal = n, X = x, Y = Vector3.Cross(x, n), Turn = turn, Seen = seen });
        HyperImpact(lib, _hbBeam!, pos, n, 2.6f * seen);
    }

    void EndHyperOrb(BlasterBolt bolt)
    {
        if (!_hoShots.TryGetValue(bolt, out HyperOrbShot? orb) || orb.Ended >= 0) return;
        orb.Ended = 0;
        // stopped on something with no hit effect: the viewer's own player (MPH draws none on them). Its ball goes at once too,
        // or it would hang over a first-person view while it faded
        if (orb.Beam is { } b && b.SpawnPosition == bolt.Spawn && b.Flags.TestFlag(BeamFlags.Collided) && b.Lifespan > 0) orb.Hit = true;
        orb.Beam = null;
    }

    // "chargefire" as one shot's: whole to 0.35 s, gone by 1.1 s (it holds to 0.8 s for the stream it was made for)
    void MakeHyperOrbSound()
    {
        if (!_hbSounds.TryGetValue("chargefire", out var list)) return;
        var cut = new List<(short[], int, float, int, int, int)>();
        foreach (var s in list)
        {
            int from = (int)(s.Rate * 0.35f), to = Math.Min(s.Pcm.Length, (int)(s.Rate * 1.1f));
            var pcm = new short[to];
            for (int i = 0; i < to; i++)
            {
                float left = i < from ? 1 : 1 - (i - from) / (float)Math.Max(1, to - from);
                pcm[i] = (short)(s.Pcm[i] * left * left);
            }
            cut.Add((pcm, s.Rate, s.Volume, s.Pitch, s.Spread, 0));
        }
        _hbSounds["orbfire"] = cut;
    }

    void PlayHyperOrbHits()
    {
        if (_sfx != null && _hbSounds.TryGetValue("hit", out var sounds))
        {
            foreach (Vector3 at in _hoHitSounds)
            {
                var s = sounds[_hyperRand.Next(sounds.Count)];
                HyperSfxPlace(_hbHitSound, at, false);
                HyperSfxOneShot(s.Pcm, (int)(HyperBeamRate(s) * 0.7f), DroneSfxVolume * MathF.Min(1, s.Volume * 1.6f), _hbHitSound, HyperSfxHitCap);
            }
        }
        _hoHitSounds.Clear();
    }

    void ResetHyperOrbs()
    {
        _hoShots.Clear();
        _hoHits.Clear();
        _hoHitSounds.Clear();
    }

    // the drawn path `d` units along
    static Vector3 OrbPath(HyperOrbShot orb, float d)
    {
        if (d < orb.Hide) d = orb.Hide;
        Vector3 point = orb.Bolt.Spawn + orb.Bolt.SimDir * d;
        float ease = 1 - d / orb.FadeAt;
        return ease > 0 ? point + orb.Shift * ease : point;
    }

    // DrawHyperBeamFx, its program and state bound
    void DrawHyperOrbs(Scene scene, in Matrix4 viewProj)
    {
        // its textures one a frame while the first charge builds (this runs for the charge's glow too), so the first shot has no hitch
        if (_hoWarm < 4) FxTexture(_hoWarm++ switch { 0 => OrbGlowTex, 1 => OrbBallTex, 2 => OrbSmallTex, _ => OrbSparkTex });
        if (_hoShots.Count == 0 && _hoHits.Count == 0) return;
        Matrix4 vp = viewProj, view = scene.ViewMatrix;
        Vector3 camera = view.Inverted().Row3.Xyz;
        Vector3 right = new(view.M11, view.M21, view.M31), up = new(view.M12, view.M22, view.M32);
        float phase = _sfOn && scene == _sfScene ? _sfPhase : 0;

        void Board(ref int n, Vector3 at, float size, Vector4 col, float roll = 0, Vector4 uv = default)
        {
            float c = MathF.Cos(roll) * size * 0.5f, s = MathF.Sin(roll) * size * 0.5f;
            Vector3 r = right * c + up * s, u = up * c - right * s;
            Quad(ref n, vp, at - r + u, at + r + u, at - r - u, at + r - u, col, uv: uv);
        }
        // _hoLine as a ribbon turned to the camera (the glow texture's middle column across it), full at Left 1, `thin` of its
        // width and none of its colour at 0. Neighbouring lengths share their corners, so no joint shows in the added light
        void Ribbon(ref int n, float width, float thin, Vector4 col)
        {
            if (_hoLine.Count < 2) return;
            while ((n + 6 * _hoLine.Count) * 10 > _fxVerts.Length) Array.Resize(ref _fxVerts, _fxVerts.Length * 2);
            Vector4 a0 = default, a1 = default, ca = default;
            Vector3 side = right;
            for (int i = 0; i < _hoLine.Count; i++)
            {
                (Vector3 p, float s, float left) = _hoLine[i];
                left = MathF.Max(0, left);
                Vector3 run = _hoLine[Math.Min(i + 1, _hoLine.Count - 1)].P - _hoLine[Math.Max(i - 1, 0)].P;
                Vector3 across = Vector3.Cross(run, camera - p);
                if (across.LengthSquared > 1e-10f) side = across.Normalized();
                Vector3 half = side * (width * s * (thin + (1 - thin) * left) * 0.5f);
                Vector4 b0 = FxClip(vp, p - half), b1 = FxClip(vp, p + half), cb = Fade(col, left);
                if (i > 0)
                {
                    VertAt(ref n, a0, (0.5f, 0), ca); VertAt(ref n, a1, (0.5f, 1), ca); VertAt(ref n, b0, (0.5f, 0), cb);
                    VertAt(ref n, b0, (0.5f, 0), cb); VertAt(ref n, a1, (0.5f, 1), ca); VertAt(ref n, b1, (0.5f, 1), cb);
                }
                (a0, a1, ca) = (b0, b1, cb);
            }
        }
        static Vector4 Fade(Vector4 c, float a) => new(c.X, c.Y, c.Z, c.W * a);

        // a shot's drawn distance along its path this frame, how much of its head is left, how much of its tail
        (float D, float Head, float Gone) Now(HyperOrbShot orb)
        {
            float along = orb.Along, head = 1, gone = 0;
            if (orb.Beam != null) along += Vector3.Dot(SmoothCarry(orb.Beam, scene).Row3.Xyz, orb.Bolt.SimDir);
            else
            {
                gone = orb.Ended + phase;
                head = orb.Hit ? 0 : MathF.Max(0, 1 - gone / OrbFadeTicks);
            }
            float lag = orb.Bolt.Lead * MathF.Max(0, 1 - (along - orb.Bolt.Lead) / orb.Bolt.CatchUp);
            return (MathF.Max(0, along - lag), head, gone);
        }
        Vector3 Seen(HyperOrbShot orb, Vector3 at, out float s)
        {
            s = 1;
            return _hbLines.TryGetValue(orb.Bolt, out HyperLine? line) && line.Placed ? HyperOnLine(line, at, out s) : at;
        }
        float Size(HyperOrbShot orb, float d)
        {
            float from = orb.Bolt.OwnView ? OrbGrowOwn : OrbGrowFrom;
            return (from + (1 - from) * Math.Clamp(d / OrbGrow, 0, 1)) * (orb.Bolt.OwnView ? 1 + OrbFar * MathF.Min(d, OrbFarMost) : 1);
        }

        // the ball's dark blue ground, so it reads against a bright wall too (the rest is all added light)
        int n = 0;
        foreach (HyperOrbShot orb in _hoShots.Values)
        {
            (float d, float head, _) = Now(orb);
            if (head <= 0) continue;
            Vector3 at = Seen(orb, OrbPath(orb, d), out float s);
            Board(ref n, at, OrbSize * 1.3f * s * Size(orb, d) * head, Fade(OrbShade, head));
        }
        DrawRun(OrbGlowTex, RetroBlend.Alpha, n);

        n = 0;
        foreach (HyperOrbShot orb in _hoShots.Values)
        {
            (float d, float head, float gone) = Now(orb);
            // the beam: a wide glow and a white core, both narrowing to nothing behind
            float length = MathF.Min(OrbBeamLength - gone, d - orb.Hide);
            if (length > 0.05f)
            {
                const int parts = 7;
                _hoLine.Clear();
                for (int i = 0; i <= parts; i++)
                {
                    float back = length * i / parts;
                    Vector3 p = Seen(orb, OrbPath(orb, d - back), out float s);
                    _hoLine.Add((p, s * Size(orb, d - back), 1 - (back + gone) / OrbBeamLength));
                }
                if (DevHyperLog && _hbLines.TryGetValue(orb.Bolt, out HyperLine? own))
                {
                    _devHyperPts.Clear();
                    foreach (var q in _hoLine) _devHyperPts.Add(q.P);
                    DevHyperShape(own, "orb", scene);
                }
                Ribbon(ref n, 0.6f, 0.3f, Fade(OrbBlue, 0.7f));
                Ribbon(ref n, 0.18f, 0, Fade(OrbSky, 0.8f));
            }
            // the two orbs' spiral, left in the world where they flew (widening a little as it fades)
            float from = d - BeamProjectileEntity.HyperOrbLag;
            float spiral = MathF.Min(OrbSpiralLength - gone, from - orb.Hide);
            for (int which = 0; which < 2 && spiral > 0.05f; which++)
            {
                int parts = Math.Max(1, (int)MathF.Ceiling(spiral / OrbStep));
                _hoLine.Clear();
                for (int i = 0; i <= parts; i++)
                {
                    float back = spiral * i / parts, left = 1 - (back + gone) / OrbSpiralLength, at = from - back;
                    Vector3 p = OrbPath(orb, at) + BeamProjectileEntity.HyperOrbOffset(orb.Bolt.SimDir, at, which) * (1 + 0.35f * (1 - left));
                    p = Seen(orb, p, out float s);
                    _hoLine.Add((p, s, left));
                }
                Ribbon(ref n, 0.3f, 0.25f, Fade(OrbBlue, 0.8f));
                Ribbon(ref n, 0.1f, 0, Fade(OrbSky, 0.8f));
            }
            if (head <= 0) continue;
            float big = Size(orb, d) * head;
            Vector3 middle = Seen(orb, OrbPath(orb, d), out float bs);
            Board(ref n, middle, OrbSize * 1.8f * bs * big, Fade(OrbBlue, 0.45f * head));
            Board(ref n, middle, OrbSize * 0.36f * bs * big, Fade(OrbWhite, 0.6f * head));
            for (int which = 0; which < 2; which++)
            {
                Board(ref n, SmallAt(orb, d, which, out float s), OrbSmallSize * 2 * s * big, Fade(OrbBlue, 0.7f * head));
            }
        }
        foreach (HyperOrbHit hit in _hoHits)
        {
            float t = Math.Clamp((hit.Age + phase) / OrbHitTicks, 0, 1), left = 1 - t, open = 1 - left * left;
            Vector3 at = hit.Pos + hit.Normal * 0.2f;
            Board(ref n, at, (2.4f + 4.6f * open) * hit.Seen, Fade(OrbBlue, left * left * hit.Seen));
            Board(ref n, at, (1.2f + 1.2f * open) * left * hit.Seen, Fade(OrbWhite, left * hit.Seen));
            // the two orbs thrown out over the surface, still turning, their trails behind them
            for (int which = 0; which < 2; which++)
            {
                _hoLine.Clear();
                for (int i = 0; i <= 8; i++)
                {
                    float back = t - i * 0.05f;
                    if (back < 0) break;
                    _hoLine.Add((OrbThrown(hit, back, which), 1, left * (1 - i / 9f)));
                }
                Ribbon(ref n, 0.34f, 0, OrbSky);
                Board(ref n, OrbThrown(hit, t, which), OrbSmallSize * 3 * left, Fade(OrbSky, left));
            }
        }
        DrawRun(OrbGlowTex, RetroBlend.Add, n);

        // the balls themselves: the big one two of Corruption's swirl turning against each other, crackling
        n = 0;
        foreach (HyperOrbShot orb in _hoShots.Values)
        {
            (float d, float head, _) = Now(orb);
            if (head <= 0) continue;
            Vector3 at = Seen(orb, OrbPath(orb, d), out float s);
            float big = OrbSize * s * Size(orb, d) * head * (1 + 0.05f * MathF.Sin(d * 1.7f));
            Board(ref n, at, big, Fade(OrbDeep, head), d * 0.35f);
            Board(ref n, at, big * 0.8f, Fade(OrbDeep, 0.5f * head), -d * 0.5f);
        }
        foreach (HyperOrbHit hit in _hoHits)
        {
            float t = Math.Clamp((hit.Age + phase) / OrbHitTicks, 0, 1), left = 1 - t;
            Board(ref n, hit.Pos + hit.Normal * 0.25f, OrbSize * (1 + 2.2f * (1 - left * left)) * hit.Seen, Fade(OrbSky, left * left * hit.Seen), t * 2);
        }
        DrawRun(OrbBallTex, RetroBlend.Add, n);

        n = 0;
        foreach (HyperOrbShot orb in _hoShots.Values)
        {
            (float d, float head, _) = Now(orb);
            if (head <= 0) continue;
            for (int which = 0; which < 2; which++)
            {
                Vector3 at = SmallAt(orb, d, which, out float s);
                Board(ref n, at, OrbSmallSize * s * Size(orb, d) * head * 1.2f, Fade(OrbSky, head), d * 0.6f);
                Board(ref n, at, OrbSmallSize * s * Size(orb, d) * head * 0.8f, Fade(OrbSky, head), -d * 0.6f);
            }
        }
        DrawRun(OrbSmallTex, RetroBlend.Add, n);

        n = 0;
        foreach (HyperOrbShot orb in _hoShots.Values)
        {
            (float d, float head, _) = Now(orb);
            if (head <= 0) continue;
            int spark = (int)(d / 2);
            Board(ref n, Seen(orb, OrbPath(orb, d), out float s), OrbSize * 1.5f * s * Size(orb, d) * head, Fade(OrbSky, 0.6f * head), spark * 2.4f, Spark(spark));
        }
        foreach (HyperOrbHit hit in _hoHits)
        {
            float t = Math.Clamp((hit.Age + phase) / OrbHitTicks, 0, 1), left = 1 - t;
            for (int k = 0; k < 3; k++)
            {
                int spark = hit.Age / 2 * 3 + k;
                float turn = hit.Turn + spark * 2.1f;
                Vector3 at = hit.Pos + hit.Normal * 0.25f + (hit.X * MathF.Cos(turn) + hit.Y * MathF.Sin(turn)) * (0.4f + t * 1.7f);
                Board(ref n, at, 1.9f * hit.Seen, Fade(OrbWhite, left * hit.Seen), turn, Spark(spark));
            }
        }
        DrawRun(OrbSparkTex, RetroBlend.Add, n);

        // small orb `which` this frame, through the lens
        Vector3 SmallAt(HyperOrbShot orb, float d, int which, out float s)
        {
            float at = MathF.Max(0, d - BeamProjectileEntity.HyperOrbLag);
            return Seen(orb, OrbPath(orb, at) + BeamProjectileEntity.HyperOrbOffset(orb.Bolt.SimDir, at, which), out s);
        }
        // a tile of the lightning sheet (4 x 4)
        static Vector4 Spark(int k)
        {
            k = (k * 7 & 15);
            float u = (k & 3) * 0.25f, v = (k >> 2) * 0.25f;
            return new Vector4(u, v, u + 0.25f, v + 0.25f);
        }
        static Vector3 OrbThrown(HyperOrbHit hit, float t, int which)
        {
            float open = 1 - (1 - t) * (1 - t), turn = hit.Turn + which * MathF.PI + 4.5f * open;
            return hit.Pos + hit.Normal * (0.15f + 0.5f * t) + (hit.X * MathF.Cos(turn) + hit.Y * MathF.Sin(turn)) * (BeamProjectileEntity.HyperOrbRadius + 2.2f * open);
        }
    }
}
