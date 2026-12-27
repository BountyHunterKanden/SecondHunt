using System;
using System.Collections.Generic;
using MphRead;
using MphRead.Entities;
using MphRecomp.Import.Retro;
using MphRecomp.Campaign;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// The player's own Hyper Beam shots: where each is drawn, for all it is made of (trails, glows, heads, the
// orb and its spiral). Owner 2026-12-23: "the hyper beam shots kind of lag behind the player both tap shots and charge shots",
// and of the first try (vc 1076) "now the beam just curves when you move". Draw only: the shot, where it lands and what it
// hits are the simulation's; other players' shots and the Pirate Blaster don't come here.
// Third person since 2026-12-25 (owner: "lagging behind the player", "it was third but thats always the look i was testing"):
// the same line from the cannon tip on the body (BlasterTip), as the body carries it (OutsideRide), with no lens.
// - A shot is drawn along ONE straight line in the world, from the muzzle to where it lands (a stream's own curl beside it),
//   so it can't bend: every point goes by how far along the line it is. (vc 1076 moved each point by its own share of the gun's
//   move, which bent the line. Before it, Corruption's lens spread the points from the middle of the screen, which bent it
//   too once a turn had taken the landing point off the middle.)
// - The line's near end is on the muzzle as the gun is drawn in this picture for as long as the shot reaches back to it (the
//   life of its trails), then stays where the gun left it, so the shot flies on and isn't dragged along by the player.
// - It leaves along the gun: while the shot is within CatchUp of the muzzle the far end turns with the gun too, handed over
//   to the landing point by one weight for the whole line, by how far out the shot is (the Pirate Blaster's rule, BoltSeen).
// - A shot past its landing point (who it was aimed at moved) has the line's far end on it.
// - Between steps the shot is carried on (smooth frames) but its trails' start stays on the muzzle: the trails were carried
//   whole, so their start left the gun by up to a step's flight in every picture between two steps.
// - Corruption's lens (vc 690: HyperLensFocus) sets how far along the line and how big each point is drawn, so with the player
//   still the shot is on screen where it was, and as big.
internal sealed partial class CampaignRenderer
{
    sealed class HyperLine
    {
        public required BlasterBolt Bolt;
        public Vector3 From;           // the drawn path's start (GunTipPath: before the lens)
        public float Near, Far;        // its and the landing point's depths in the view it was fired in
        public Matrix4? Gun0;          // seen from outside: the world to the cannon tip's frame when it was fired
        public int Hold = 1;           // ticks it reaches back to the muzzle for
        public int Ticks, Ended;       // since it was fired; since it ended
        public int Id;                 // dev: which shot (DevHyperShape)
        public float Step;             // the length of its first move
        // this picture (PlaceHyperLine)
        public bool Placed, OnGun;
        public Vector3 Fired;          // the near end as it was fired
        public Matrix4 Ride = Matrix4.Identity; // its gun's move since (BoltRide)
        public Vector3 Start, Run;     // the line: its near end, and from there to its far end
        public float Reach = 1, Lens = 1, Depth;
        public Quaternion Turn = Quaternion.Identity;
        public Vector3 Carry, Camera;  // the shot's move past the step; the camera for its ribbons, beside the unmoved path
        public float HeadScale = 1;
    }

    // first person: the shots GunTipPath started on the gun; third: OutsideLine's
    readonly Dictionary<BlasterBolt, HyperLine> _hbLines = new();

    // the ticks a trail's first point lives (RetroSwoosh: a ring of LENG + 1 points)
    static int HyperTrailTicks(Part.Swoosh w) => (w["LENG"]?.I ?? 0) + 1;

    // TickHyperBeamFx, before the tick's new shots
    void TickHyperLines()
    {
        foreach (HyperLine line in _hbLines.Values)
        {
            line.Ticks++;
            if (!line.Bolt.Live) line.Ended++;
        }
    }

    // DrawSkins (MatchSkins.cs), before the effects are drawn: each line for this picture
    void PlaceHyperLines(Scene scene, SuitPass pass)
    {
        if (pass != SuitPass.Additive || _host == null || scene != _host.Scene || _hbLines.Count == 0) return;
        foreach ((BeamProjectileEntity beam, BlasterBolt bolt) in _hbBolts)
        {
            if (_hbLines.TryGetValue(bolt, out HyperLine? line)) PlaceHyperLine(line, SmoothCarry(beam, scene).Row3.Xyz, scene);
        }
        foreach (BlasterBolt bolt in _hbDying)
        {
            if (_hbLines.TryGetValue(bolt, out HyperLine? line)) PlaceHyperLine(line, Vector3.Zero, scene);
        }
    }

    // third person: the player's own shot starts on the cannon tip its body is seen firing from (BoltPath's), and its line's
    // near end stays there while the body moves on. Without it the trails were left in the air where the shot was fired
    void OutsideLine(BlasterBolt bolt, BeamProjectileEntity b, PlayerEntity p)
    {
        if (_host == null || p != _host.Player || OutsideTip(p) is not Matrix4 tip) return;
        if (bolt.ArmPath)
        {
            // a Trooper's arm or Zero Suit Samus's gun (DrawShotFromArm): its line from the tip is the same kind (BeamProjectile-
            // Entity.HostShifted), so it's taken over as this bolt's own and rides too. One shown only past a wall stays as it is
            if (b.HostDrawShift is not Vector3 shift || b.HostDrawHide > 0 || b.HostDrawFadeAt <= 0) return;
            bolt.ArmPath = false;
            bolt.Shift = shift;
            bolt.FadeAt = b.HostDrawFadeAt;
        }
        bolt.Shooter = p;
        // (Lens 1: HyperOnLine is then the plain share of the way at any depths, so Near and Far only have to be positive)
        _hbLines[bolt] = new HyperLine { Bolt = bolt, From = bolt.Spawn + bolt.Shift, Near = 1, Far = 1 + bolt.FadeAt, Gun0 = tip.Inverted() };
    }

    // the cannon tip on the body as the step has it, along the aim
    static Matrix4? OutsideTip(PlayerEntity p)
    {
        if (!p.IsMainPlayer || !p.Flags2.TestFlag(PlayerFlags2.DrawnThirdPerson) || p.Health <= 0 || p.IsAltForm
            || p.IsMorphing || p.IsUnmorphing || BlasterTip(p) is not Vector3 tip) return null;
        Vector3 aim = p.NetAimVector.LengthSquared > 1e-6f ? p.NetAimVector.Normalized() : Vector3.UnitZ;
        return HyperBoltFrame(aim, tip, 1);
    }

    // BoltRide's for a shot seen from outside: where the body has carried its cannon tip since, in this picture
    Matrix4? OutsideRide(HyperLine line, Scene scene) =>
        line.Bolt.Shooter is PlayerEntity p && _host != null && p == _host.Player && OutsideTip(p) is Matrix4 tip
            ? line.Gun0!.Value * tip * SmoothCarry(p, scene) : null;

    void PlaceHyperLine(HyperLine line, Vector3 carry, Scene scene)
    {
        BlasterBolt bolt = line.Bolt;
        Matrix4 view = scene.ViewMatrix;
        line.Carry = carry;
        Matrix4? gun = line.Ticks > line.Hold ? null : line.Gun0 != null ? OutsideRide(line, scene) : BoltRide(bolt, scene);
        line.OnGun = gun != null;
        if (gun != null || !line.Placed)
        {
            Matrix4 ride = gun ?? Matrix4.Identity;
            // the muzzle: the screen point the lens shows the path's start at
            line.Ride = ride;
            line.Lens = line.Gun0 != null ? 1 : HyperLensFocus(scene);
            line.Start = OnLens(Vector3.TransformPosition(line.From, ride), view, line.Lens);
            if (!line.Placed) line.Fired = Vector3.TransformPosition(line.Start, ride.Inverted());
            line.Placed = true;
        }
        // how far out the shot is, in the simulation's terms: the line reaches at least there
        float head = HyperAlong(bolt, bolt.Pos + carry, out _);
        line.Reach = MathF.Max(bolt.FadeAt, head);
        line.Depth = line.Far + line.Reach - bolt.FadeAt;
        Vector3 end = bolt.Spawn + bolt.SimDir * line.Reach;
        float t = Math.Clamp((head + line.Ended) / bolt.CatchUp, 0, 1), w = 1 - t * t * (3 - 2 * t);
        if (w > 0) end = Vector3.Lerp(end, Vector3.TransformPosition(end, line.Ride), w);
        line.Run = end - line.Start;
        line.Turn = TurnTo(bolt.Spawn + bolt.SimDir * line.Reach - line.Fired, line.Run);
        line.Camera = line.Fired + Vector3.Transform(view.Inverted().Row3.Xyz - line.Start, line.Turn.Inverted());
        HyperOnLine(line, bolt.Pos + carry, out line.HeadScale);
    }

    // a point of the drawn path (or beside it) where it's drawn in this picture, and the scale the lens gives it there
    static Vector3 HyperOnLine(HyperLine line, Vector3 at, out float scale)
    {
        float d = HyperAlong(line.Bolt, at, out Vector3 beside), past = MathF.Max(0, d - line.Reach);
        float t = Math.Clamp(d / line.Reach, -0.5f * line.Near / line.Depth, 1);
        // as big as the lens showed it at its own depth, on the line where the lens showed it on the screen
        float s = 1 + (line.Lens - 1) * (1 - t), z = line.Near + (line.Depth - line.Near) * t;
        float r = (1 - t) * s / (z * line.Lens);
        float on = (1 - r * line.Near) / (1 + r * (line.Depth - line.Near));
        scale = s * (line.Near + (line.Depth - line.Near) * on) / z;
        return line.Start + line.Run * (on + past / MathF.Max(1e-3f, line.Run.Length)) + Vector3.Transform(beside, line.Turn) * scale;
    }

    // a trail's point, laid at the step: carried on with the shot, but the first move's as much as they're out, so the trail
    // still starts on the muzzle
    static Vector3 HyperCarried(HyperLine line, Vector3 at)
    {
        if (line.Carry == Vector3.Zero) return at;
        if (!line.OnGun || line.Step <= 1e-4f) return at + line.Carry;
        return at + line.Carry * Math.Clamp(HyperAlong(line.Bolt, at, out _) / line.Step, 0, 1);
    }

    // how far along the simulation's path a point of the drawn one is (BoltDrawn: moved over by Shift, gone at FadeAt), and
    // how far beside it
    static float HyperAlong(BlasterBolt bolt, Vector3 at, out Vector3 beside)
    {
        float d = Vector3.Dot(at - bolt.Spawn, bolt.SimDir), m = Vector3.Dot(bolt.Shift, bolt.SimDir);
        if (d < bolt.FadeAt && m < bolt.FadeAt * 0.9f) d = (d - m) / (1 - m / bolt.FadeAt);
        beside = at - bolt.Spawn - bolt.SimDir * d - bolt.Shift * MathF.Max(0, 1 - d / bolt.FadeAt);
        return d;
    }

    // a point through the lens: its place in the view that much further from the middle
    static Vector3 OnLens(Vector3 at, Matrix4 view, float lens)
    {
        Vector3 v = Vector3.TransformPosition(at, view);
        v.X *= lens;
        v.Y *= lens;
        return Vector3.TransformPosition(v, view.Inverted());
    }

    // the shortest turn from one direction to another
    static Quaternion TurnTo(Vector3 from, Vector3 to)
    {
        if (from.LengthSquared < 1e-8f || to.LengthSquared < 1e-8f) return Quaternion.Identity;
        from.Normalize();
        to.Normalize();
        Vector3 axis = Vector3.Cross(from, to);
        float dot = Vector3.Dot(from, to);
        return dot < -0.9999f ? Quaternion.Identity : new Quaternion(axis, 1 + dot).Normalized();
    }

    // DrawDroneFx: a shot's own particles on its line (they're where the drawn path is, before the lens)
    // rides: they ride the shot (HyperShotLook.MainRides / SecondRides), so they're carried on with it between steps
    static void HyperBoardOnLine(HyperLine line, bool rides, ref RetroBillboard bb)
    {
        Vector3 carry = rides ? line.Carry : Vector3.Zero, at = bb.Position + carry;
        bb.Position = HyperOnLine(line, at, out _);
        bb.Size *= line.HeadScale;
        bb.Fore = Vector3.Transform(bb.Fore, line.Turn) * line.HeadScale;
        if (bb.LineWidthPx > 0) bb.LineEnd = HyperOnLine(line, bb.LineEnd + carry, out _);
    }

    // dev only (MPH_DEV_HYPERBEAM_LOG=1 with MPH_DEV_HYPERBEAM=1, ignored in public builds): an own-view shot's trail in each
    // of its first pictures: how far its oldest end is from the drawn muzzle, and how far it bows off the straight line
    // between its ends, in half screen heights (bow3: in the world, units)
    static readonly bool DevHyperLogSet = Environment.GetEnvironmentVariable("MPH_DEV_HYPERBEAM") == "1"
        && Environment.GetEnvironmentVariable("MPH_DEV_HYPERBEAM_LOG") == "1";
    static bool DevHyperLog => DevHyperLogSet && !MphRecomp.Config.RecompSettings.PublicBuild;
    Vector3 _devHyperTip;
    int _devHyperId;
    readonly List<(Vector3 Pos, float Radius, Vector4 Color)> _devHyperSpine = new();
    readonly List<Vector3> _devHyperPts = new();

    void DevHyperTrail(HyperLine line, Scene scene)
    {
        if (line.Bolt.Swooshes.Count == 0) return;
        _devHyperSpine.Clear();
        _devHyperPts.Clear();
        line.Bolt.Swooshes[0].Spine(Matrix4.Identity, _devHyperSpine);
        foreach (var at in _devHyperSpine)
        {
            if (at.Radius >= 0) _devHyperPts.Add(HyperOnLine(line, HyperCarried(line, at.Pos), out _));
        }
        DevHyperShape(line, line.Bolt.Swooshes.Count == _hbBurst?.Swooshes.Count ? "stream" : "press", scene);
    }

    void DevHyperShape(HyperLine line, string kind, Scene scene)
    {
        if (_devHyperPts.Count < 2 || line.Bolt.Logged >= 60 || _host?.Player is not PlayerEntity me) return;
        if (line.Bolt.Logged++ == 0) line.Id = ++_devHyperId;
        Matrix4 proj = scene.PerspectiveMatrix, vp = scene.ViewMatrix * proj;
        float aspect = MathF.Abs(proj.M11) > 1e-6f ? proj.M22 / proj.M11 : 1;
        Vector2 Screen(Vector3 at)
        {
            Vector4 c = new Vector4(at, 1) * vp;
            return c.W > 1e-3f ? new Vector2(c.X / c.W * aspect, c.Y / c.W) : new Vector2(float.NaN);
        }
        Vector3 from = _devHyperPts[^1], run = _devHyperPts[0] - from;
        if (run.LengthSquared > 1e-9f) run.Normalize();
        Vector2 a = Screen(from), b = Screen(_devHyperPts[0]), flat = b - a;
        if (flat.LengthSquared > 1e-9f) flat.Normalize();
        float bow = 0, bow3 = 0;
        foreach (Vector3 at in _devHyperPts)
        {
            Vector2 d = Screen(at) - a;
            bow = MathF.Max(bow, MathF.Abs(d.X * flat.Y - d.Y * flat.X));
            Vector3 off = at - from;
            bow3 = MathF.Max(bow3, (off - run * Vector3.Dot(off, run)).Length);
        }
        Vector2 tip = Screen(Vector3.TransformPosition(_devHyperTip, SmoothCarry(me, scene)));
        Log.Info("MPHMatch", FormattableString.Invariant(
            $"dev: hyper SHAPE {kind} {line.Id} {line.Bolt.Logged} pts {_devHyperPts.Count} live {(line.Bolt.Live ? 1 : 0)} phase {(_sfOn ? _sfPhase : 0):0.00} start {(a - tip).Length:0.0000} bow {bow:0.0000} bow3 {bow3:0.0000} len {(b - a).Length:0.000} head {b.X:0.000},{b.Y:0.000} gun {(line.OnGun ? 1 : 0)} tick {line.Ticks}"));
    }
}
