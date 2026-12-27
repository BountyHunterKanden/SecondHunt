using System;
using MphRead.Formats;
using OpenTK.Mathematics;

namespace MphRead.Entities
{
    // recomp: the Hyper Beam's charged shot from anyone but Dark Samus (owner 12-23: "one of the normal shots, but with a
    // large blue orb leading the shot, and with two smaller orbs that orbit the beam in a spiral as it fires"; our own
    // design, not Corruption's, docs/DARK_SAMUS_HYPER.md). In the sim it is a plain straight shot (Metadata/HyperBeam.cs
    // WeaponMP's charged row: nothing random, so every online copy and replay flies it the same). The orbs are draw only:
    // where they are comes from how far along its path the shot is, so both looks (this file's from MPH's own particles, the
    // app's CampaignRenderer.HyperOrbFx.cs with the Corruption import) turn alike.
    public partial class BeamProjectileEntity
    {
        // an orb shot (set per shot in Spawn)
        public bool HyperOrb { get; private set; }

        // the two small orbs' spiral: units of flight a turn takes (at the shot's 1 u a tick, ticks a turn), its radius
        // round the beam, and the flight it opens out over from the muzzle
        public const float HyperOrbTurn = 9;
        public const float HyperOrbRadius = 0.75f;
        public const float HyperOrbOpen = 2.5f;
        // how far behind the big orb's middle the small ones fly, round the beam
        public const float HyperOrbLag = 0.7f;

        // small orb `which` (0, 1: opposite each other) off the shot's line, `along` units from the muzzle
        public static Vector3 HyperOrbOffset(Vector3 dir, float along, int which)
        {
            Vector3 up = MathF.Abs(dir.Y) < 0.95f ? Vector3.UnitY : Vector3.UnitX;
            Vector3 right = Vector3.Cross(dir, up).Normalized();
            up = Vector3.Cross(right, dir);
            float open = Math.Clamp(along / HyperOrbOpen, 0, 1);
            open = open * (2 - open) * HyperOrbRadius;
            float turn = MathF.Tau * along / HyperOrbTurn + (which == 0 ? 0 : MathF.PI);
            return (right * MathF.Cos(turn) + up * MathF.Sin(turn)) * open;
        }

        private static readonly Vector3 _orbGlow = new Vector3(0.12f, 0.4f, 1);
        private static readonly Vector3 _orbSky = new Vector3(0.45f, 0.75f, 1);
        private const int OrbBodyPuffs = 7;
        private const int OrbSpiralPuffs = 7;
        private const float OrbBeamLength = 6;

        // the look from MPH's own ice charge glow, blue flame ball and trail (no Corruption import): 26 of the scene's 200 single particles a shot
        private void DrawHyperOrb()
        {
            if (Flags.TestFlag(BeamFlags.Collided) || Direction.LengthSquared < 1e-6f)
            {
                return;
            }
            Vector3 dir = Direction.Normalized();
            float along = MathF.Max(0, Vector3.Dot(Position - SpawnPosition, dir));
            // the main player's own rides his gun while its beam reaches back to it, as the press shot's streak does (BeamHyper-
            // Shot.cs); one shown only past a wall stays on its path
            if (along <= OrbBeamLength + 0.5f && HostDrawHide <= 0)
            {
                HyperFollow();
            }
            Vector3 At(float back) => HyperLed(HostShifted(SpawnPosition + dir * MathF.Max(0, along - back)), MathF.Max(along, 1e-3f));
            // the beam: the shot's own trail, longer, over a tapering row of puffs (the trail is flat: thin seen end on)
            Vector3 last = BackPosition;
            Vector3 colour = Color;
            Vector3 head = Position;
            Position = At(0);
            BackPosition = At(OrbBeamLength);
            Color = _orbSky;
            DrawTrail1(0.07f);
            Position = head;
            BackPosition = last;
            Color = colour;
            for (int i = OrbBodyPuffs; i > 0; i--)
            {
                float back = i * 0.4f;
                if (back < along)
                {
                    float left = 1 - i / (OrbBodyPuffs + 1f);
                    _scene.AddSingleParticle(SingleType.IceCharge, At(back), _orbGlow, alpha: 0.8f * left, scale: 0.12f + 0.3f * left, hostOwner: this);
                }
            }
            for (int which = 0; which < 2; which++)
            {
                // the spiral it leaves, then the small orb
                for (int i = OrbSpiralPuffs; i > 0; i--)
                {
                    float back = HyperOrbLag + i * 0.5f;
                    if (back < along)
                    {
                        float left = 1 - i / (OrbSpiralPuffs + 1f);
                        _scene.AddSingleParticle(SingleType.IceCharge, At(back) + HyperOrbOffset(dir, along - back, which), _orbSky,
                            alpha: 0.9f * left, scale: 0.05f + 0.1f * left, hostOwner: this);
                    }
                }
                Vector3 orb = At(HyperOrbLag) + HyperOrbOffset(dir, MathF.Max(0, along - HyperOrbLag), which);
                _scene.AddSingleParticle(SingleType.IceCharge, orb, Vector3.One, alpha: 0.96f, scale: 0.22f, hostOwner: this);
            }
            // the big orb (alpha under 1: the DS pass for solid pixels would draw the cores under the glows)
            Vector3 big = At(0);
            _scene.AddSingleParticle(SingleType.IceCharge, big, _orbGlow, alpha: 0.9f, scale: 0.85f, hostOwner: this);
            _scene.AddSingleParticle(SingleType.Butane, big, Vector3.One, alpha: 0.96f, scale: 0.6f, hostOwner: this);
            _scene.AddSingleParticle(SingleType.IceCharge, big + (_scene.CameraPosition - big).Normalized() * 0.1f, Vector3.One, alpha: 0.96f, scale: 0.3f, hostOwner: this);
        }
    }
}
