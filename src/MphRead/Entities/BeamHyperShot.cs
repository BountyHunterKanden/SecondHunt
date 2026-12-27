using System;
using System.Buffers;
using MphRead.Formats;
using OpenTK.Mathematics;

namespace MphRead.Entities
{
    // recomp: the Hyper Beam's press shot and Dark Samus's stream without the Corruption import, from MPH's own particles
    // and trail (owner 12-23: "make them blue and if you can get the shape and size to somehow match too and have the
    // streaming streak the tap shots do"). Shaped after Corruption's, as the app draws them with the import
    // (docs/DARK_SAMUS_HYPER.md): the press shot a white ball in a blue glow, behind it a blue tube with a white core as long
    // as the shot flies in HyperTailTicks; a stream shot a smaller ball and a tapering ribbon along the way it curled.
    // Draw only. The orb shot has its own (BeamHyperOrb.cs).
    public partial class BeamProjectileEntity
    {
        // Corruption's trails keep 10 frames of their shot's way (their SWHC's LENG), and end with it
        private const int HyperTailTicks = 10;
        // (the press shot's tube shows a step or two longer: its points are laid from where the shot was)
        private const int HyperTapTicks = 12;
        private const int HyperTapSegments = 6;
        private const float HyperCatchUp = 6;
        private const int HyperFlashTicks = 9;
        private const int HyperSpikes = 30;
        private static readonly Vector3 _hyperBlue = new Vector3(0.16f, 0.4f, 1);
        private static readonly Vector3 _hyperSky = new Vector3(0.3f, 0.7f, 1);
        private static readonly Vector3 _hyperPale = new Vector3(0.7f, 0.88f, 1);

        // the main player's own shot: how far his muzzle has gone from where it was fired, while the streak
        // still reaches back to it; then it stays, so the streak's near end neither trails behind the gun nor drags after it
        private Vector3 _hyperLead;
        // Dark Samus's own press shot or release, not one of the stream's shots after it (set per shot in Spawn)
        private bool _hyperRelease;

        // the main player's own, seen from outside: the lead already runs from the cannon as it's drawn, so a host's own shift
        // to a body's cannon (HostDrawShift: a Trooper's arm) would move it twice. Draw only
        private void HyperTakeShift()
        {
            if (HostDrawShift != null && HostDrawHide <= 0 && Beam == BeamType.HyperBeam
                && Owner is PlayerEntity { IsMainPlayer: true, HyperMuzzleSeen: Vector3 cannon } player
                && player.Flags2.TestFlag(PlayerFlags2.DrawnThirdPerson) && Vector3.DistanceSquared(cannon, player.Position) < 9)
            {
                HostDrawShift = null;
            }
        }

        private void DrawHyperShot()
        {
            bool stream = Flags.TestFlag(BeamFlags.Charged);
            float flown = Vector3.Distance(Position, SpawnPosition);
            if (flown < 1e-3f)
            {
                return;
            }
            bool hit = Flags.TestFlag(BeamFlags.Collided);
            // (a shot that hit stays 4 DS frames: its streak runs on into the hit)
            float ended = hit ? Math.Clamp((4 / 30f - Lifespan) * 60, 0, HyperTailTicks) : 0;
            float age = Age * 60 + ended; // (its age stops when it hits)
            if (age <= (stream ? HyperTailTicks : HyperTapTicks) + 0.5f)
            {
                HyperFollow();
            }
            DrawHyperFlash(stream, age);
            if (hit && ended < 8)
            {
                // a flash where it lands, over the Judicator's shards
                float left = 1 - ended / 8, size = (stream ? 0.6f : 1) * (1.3f - 0.3f * left);
                Vector3 off = _scene.CameraPosition - Position;
                HyperGlow(Position + off * MathF.Min(0.4f, 0.3f / MathF.Max(off.Length, 0.1f)), 0.8f * size, 0.6f * size * left, 0.95f * left, null);
            }
            if (stream)
            {
                DrawHyperStream(flown, hit, ended, age);
            }
            else
            {
                DrawHyperTap(flown, hit, ended);
            }
        }

        // the main player's own shot, while it still reaches back to the gun: its near end goes where the muzzle is now
        private void HyperFollow()
        {
            if (Owner is not PlayerEntity { IsMainPlayer: true } player)
            {
                return;
            }
            if (!player.Flags2.TestFlag(PlayerFlags2.DrawnThirdPerson))
            {
                _hyperLead = player.HostFxMuzzlePosition - SpawnPosition;
            }
            // (seen from outside: the cannon on the body, owner 12-25)
            else if (player.HyperMuzzleSeen is Vector3 cannon && Vector3.DistanceSquared(cannon, player.Position) < 9)
            {
                _hyperLead = cannon - SpawnPosition;
            }
        }

        // a point of the streak: the lead whole at the muzzle, none of it at the ball, so a straight streak stays straight
        // (the ball itself leaves with the gun and is on its true path HyperCatchUp out, as the import's: HyperLine)
        private Vector3 HyperLed(Vector3 point, float flown)
        {
            float t = Math.Clamp(flown / HyperCatchUp, 0, 1);
            float ball = 1 - t * t * (3 - 2 * t);
            float near = Math.Clamp(1 - Vector3.Distance(point, SpawnPosition) / flown, 0, 1);
            return point + _hyperLead * (near + (1 - near) * ball);
        }

        // at the muzzle, over the Judicator's flash: a white burst in a blue glow, a press shot's with spikes flying out of it,
        // a stream's its newest shot's. Drawn with the shooter's move between steps, as muzzle effects are, not the shot's
        private void DrawHyperFlash(bool stream, float age)
        {
            bool release = stream && _hyperRelease;
            stream &= !release;
            float left = 1 - age / (stream ? 3 : HyperFlashTicks);
            if (left <= 0)
            {
                return;
            }
            Vector3 at = HostShifted(SpawnPosition) + _hyperLead;
            float size = stream ? 0.95f : 0.5f + 0.6f * MathF.Sin(MathF.PI * Math.Clamp(0.25f + 0.75f * age / HyperFlashTicks, 0, 1));
            // (a release's is the smaller one, as the import's)
            // (sized for a gun beside the camera: bigger on one seen from outside)
            float big = release ? 0.85f : 1;
            if (Owner is PlayerEntity { HyperMuzzleSeen: Vector3 tip })
            {
                big *= 2.2f;
                if (Vector3.DistanceSquared(tip, at) < 4)
                {
                    at = tip; // (at the cannon as it's drawn)
                }
            }
            HyperGlow(at, 0.16f * size * big, 0.11f * size * big, 0.95f, Owner);
            if (stream)
            {
                return;
            }
            Vector3 view = _scene.CameraPosition - at;
            Vector3 right = Vector3.Cross(view, Vector3.UnitY);
            right = right.LengthSquared > 1e-6f ? right.Normalized() : Vector3.UnitX;
            Vector3 up = Vector3.Cross(right, view).Normalized();
            Span<Vector3> way = stackalloc Vector3[3];
            EntityBase? last = _scene.HostItemOwner;
            _scene.HostItemOwner = Owner;
            for (int i = 0; i < HyperSpikes; i++)
            {
                // (spread by the golden angle and a length each, the same every shot: nothing random)
                float turn = i * 2.39996f;
                float reach = (0.13f + 0.07f * (i * 7 % HyperSpikes) / HyperSpikes) * big * (0.52f + 0.28f * (1 - left));
                Vector3 dir = right * MathF.Cos(turn) + up * MathF.Sin(turn);
                float from = reach * (1 - left) * 0.7f;
                way[0] = at + dir * (from + reach * 0.55f);
                way[1] = at + dir * (from + reach * (0.95f + 0.15f * (1 - left)));
                way[2] = at + dir * (from + reach * 0.2f);
                // out from its widest to a point, and in to nothing
                Vector3 color = i % 3 != 0 ? _hyperPale : _hyperSky;
                float alpha = 0.95f * MathF.Min(1, left * 2);
                HyperRibbon(way[..2], 0.01f, 0.003f, color, alpha, core: true, fade: 0.7f, open: false);
                way[1] = way[2];
                HyperRibbon(way[..2], 0.01f, 0.003f, color, alpha, core: true, fade: 0.9f, open: false);
            }
            _scene.HostItemOwner = last;
        }

        private void DrawHyperTap(float flown, bool hit, float ended)
        {
            Vector3 dir = (Position - SpawnPosition) / flown;
            float step = hit || Velocity.LengthSquared < 1e-4f ? 1.4815f : Velocity.Length;
            float length = step * (HyperTapTicks - ended);
            float fade = 0.95f * (1 - ended / HyperTapTicks);
            Span<Vector3> way = stackalloc Vector3[HyperTapSegments];
            // between steps the streak moves on with the ball, up to a step: so it starts a step out, and while it still
            // reaches back to the muzzle a short piece that stays with the gun joins the two
            bool attached = flown <= length;
            float near = attached ? step : flown - length;
            if (flown - near > 0.05f)
            {
                for (int i = 0; i < way.Length; i++)
                {
                    way[i] = HyperLed(Position - dir * ((flown - near) * i / (way.Length - 1)), flown);
                }
                // (after a hit it narrows as it runs out, so no stub of it is left on the wall)
                float wide = hit ? fade * fade : 1;
                HyperRibbon(way, 0.36f * wide, 0.2f * wide, _hyperBlue, 0.9f * fade * wide, core: false);
                HyperRibbon(way, 0.26f * wide, 0.1f * wide, Vector3.One, fade, core: true, fade: 0.8f);
            }
            if (attached && !hit)
            {
                EntityBase? last = _scene.HostItemOwner;
                _scene.HostItemOwner = Owner;
                float reach = MathF.Min(flown, step * 2);
                way[0] = HyperLed(SpawnPosition + dir * reach, flown);
                way[1] = HyperLed(SpawnPosition, flown);
                HyperRibbon(way[..2], 0.23f, 0.2f, _hyperBlue, 0.75f * fade, core: false);
                _scene.HostItemOwner = last;
            }
            if (!hit)
            {
                HyperGlow(HyperLed(Position, flown), 1.05f * HyperOpen(flown), 0.75f * HyperOpen(flown), 0.95f, this);
            }
        }

        private void DrawHyperStream(float flown, bool hit, float ended, float age)
        {
            // PastPositions: one every other tick
            Span<Vector3> way = stackalloc Vector3[HyperTailTicks / 2 + 1];
            int points = 0;
            Vector3 last = Position;
            for (int i = -1; i < HyperTailTicks / 2 && points < way.Length; i++)
            {
                Vector3 at = i < 0 ? Position : PastPositions[i];
                if (i < 0 || Vector3.DistanceSquared(at, last) > 1e-4f)
                {
                    way[points++] = HyperLed(at, flown);
                    last = at;
                }
            }
            if (points > 1)
            {
                float fade = 1 - ended / HyperTailTicks;
                // whole while its tail is on the gun, then thinning out to nothing at the tail, as Corruption's
                float off = Math.Clamp((age - HyperTailTicks / 2) / (HyperTailTicks / 2), 0, 1);
                float end = 1 - 0.85f * off;
                HyperRibbon(way[..points], 0.46f, 0.36f * end, _hyperBlue, 0.7f * fade, core: false, fade: 0.3f + 0.7f * off);
                HyperRibbon(way[..points], 0.34f, 0.26f * end, Vector3.One, 0.95f * fade, core: true, fade: 0.55f + 0.45f * off);
            }
            if (!hit)
            {
                HyperGlow(HyperLed(Position, flown), 0.5f * HyperOpen(flown), 0.34f * HyperOpen(flown), 0.95f, this);
            }
        }

        // a white ball in a blue glow (alpha under 1: the DS pass for solid pixels would draw the core under the glow)
        private void HyperGlow(Vector3 at, float glow, float core, float alpha, EntityBase? carrier)
        {
            HyperGlow(_scene, at, glow, core, alpha, carrier);
        }

        // (also the charge at the cannon: PlayerEntity.DrawHyperCharge)
        internal static void HyperGlow(Scene scene, Vector3 at, float glow, float core, float alpha, EntityBase? carrier)
        {
            EntityBase? last = scene.HostItemOwner;
            scene.HostItemOwner = carrier;
            HyperQuad(scene, at, glow, _hyperBlue, alpha, core: false);
            HyperQuad(scene, at, core, Vector3.One, alpha, core: true);
            scene.HostItemOwner = last;
        }

        // the ice charge glow as a square facing the camera, `half` wide each way
        private static void HyperQuad(Scene scene, Vector3 at, float half, Vector3 color, float alpha, bool core)
        {
            (Material material, int texture, float s, float t) = HyperTexture(scene);
            Vector3[] uvsAndVerts = ArrayPool<Vector3>.Shared.Rent(8);
            uvsAndVerts[0] = new Vector3(0, 0, 0);
            uvsAndVerts[1] = new Vector3(-half, half, 0);
            uvsAndVerts[2] = new Vector3(1, 0, 0);
            uvsAndVerts[3] = new Vector3(half, half, 0);
            uvsAndVerts[4] = new Vector3(1, 1, 0);
            uvsAndVerts[5] = new Vector3(half, -half, 0);
            uvsAndVerts[6] = new Vector3(0, 1, 0);
            uvsAndVerts[7] = new Vector3(-half, -half, 0);
            scene.HostLateItems = core;
            scene.AddRenderItem(RenderItemType.Particle, alpha, scene.HostLateId, color, material.XRepeat, material.YRepeat, s, t,
                Matrix4.CreateTranslation(at), uvsAndVerts, texture, BillboardMode.Sphere);
            scene.HostLateItems = false;
        }

        // the ice charge glow's texture is a quarter of it, mirrored: scale s, t for the whole
        private static (Material, int, float, float) HyperTexture(Scene scene)
        {
            Particle glow = Read.GetSingleParticle(SingleType.IceCharge);
            Material material = glow.Model.Materials[glow.MaterialId];
            return (material, scene.BindGetTexture(glow.Model, material.TextureId, material.PaletteId, 0),
                material.XRepeat == RepeatMode.Mirror ? material.ScaleS : 1, material.YRepeat == RepeatMode.Mirror ? material.ScaleT : 1);
        }

        // a tube along `way` (the ball first), turned to the camera, from `head` to `tail` half wide (narrow at the muzzle:
        // HyperOpen). The ice charge glow's middle row, so its edges are soft; `fade` how far toward the glow's rim its far
        // end goes (1 = to nothing). core: drawn over all the frame's blue
        private void HyperRibbon(ReadOnlySpan<Vector3> way, float head, float tail, Vector3 color, float alpha, bool core,
            float fade = 0.3f, bool open = true)
        {
            if (alpha <= 0)
            {
                return;
            }
            // (a trail's texcoords are drawn as they are, a particle's scaled by the renderer)
            (Material material, int texture, float scaleS, float scaleT) = HyperTexture(_scene);
            int count = 4 * way.Length;
            Vector3[] uvsAndVerts = ArrayPool<Vector3>.Shared.Rent(count);
            Vector3 side = Vector3.UnitY;
            for (int i = 0; i < way.Length; i++)
            {
                Vector3 along = way[Math.Max(i - 1, 0)] - way[Math.Min(i + 1, way.Length - 1)];
                Vector3 across = Vector3.Cross(along, _scene.CameraPosition - way[i]);
                if (across.LengthSquared > 1e-8f)
                {
                    across.Normalize();
                    side = i > 0 && Vector3.Dot(across, side) < 0 ? -across : across;
                }
                float t = i / (way.Length - 1f);
                Vector3 off = side * (head + (tail - head) * t) * (open ? HyperOpen(Vector3.Distance(way[i], SpawnPosition)) : 1);
                Vector3 at = way[i] - way[0];
                float s = (0.5f + 0.5f * fade * t) * scaleS;
                uvsAndVerts[4 * i] = new Vector3(s, 0, 0);
                uvsAndVerts[4 * i + 1] = at - off;
                uvsAndVerts[4 * i + 2] = new Vector3(s, scaleT, 0);
                uvsAndVerts[4 * i + 3] = at + off;
            }
            _scene.HostLateItems = core;
            _scene.AddRenderItem(RenderItemType.TrailMulti, alpha, _scene.HostLateId, color, material.XRepeat, material.YRepeat, 1, 1,
                Matrix4.CreateTranslation(way[0]), uvsAndVerts, texture, trailCount: count);
            _scene.HostLateItems = false;
        }

        // how wide a shot is drawn this far from the muzzle: it leaves narrower than the cannon, as Corruption's does
        private static float HyperOpen(float flown) => Math.Clamp(0.25f + flown / 8, 0, 1);
    }
}
