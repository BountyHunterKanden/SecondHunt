using System;
using MphRead;
using MphRead.Entities;
using MphRead.Formats;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// SETTINGS > LOOK > VIEW "aim view" (RecompSettings.AimView, owner 2026-11-02: a player's touch and gyro lag report, "we want
// this to work for anyone in any case"; SecondHunt issue #11 "Static reticle"). The game's first-person view looks along
// the hunter's facing, which eases after the aim (_gunVec1) by a tenth twice a step: a flick left the view 2-12 degrees
// behind the aim for 50-180 ms at any refresh rate, and the reticle slid off the centre while it caught up.
// - INSTANT (default): each picture turns the step's view about the eye by the turn from the facing to the aim, so the
//   view is where the aim is now (the walk's bob and tilt kept); the reticle is placed again for the turned view.
//   (A STATIC option that also took the walk's nod off the view was dropped the same day: no difference to see.)
// - CLASSIC: the game's own eased view.
// With smooth frames on, each picture between steps also turns by the aim the next step will get (the aim preview, owner
// 2026-11-15 "a full fledged feature ... in our own way"): the mouse's and the gyro's turn waiting for the step, looked at
// and left in place (PadState.PeekAim, GyroAim.PeekDegrees), and the right stick's push now for the picture's share of the
// step, put through the game's own turn (PlayerInput UpdateAimY then UpdateAimX: a quarter degree a unit, the zoom's
// factor, the pitch held to 85 degrees). So a picture shows the aim of the moment, not of the last step, and stops when
// the hand does (a guess from the last turn ran on past a stop). With no aim coming in (input off) the aim's own last turn
// is carried on by the picture's share instead, in place of the camera's turn. Draw only, like smooth frames: the gun, the arm cannon and the main hunter keep the step's view
// (GunView, RidesCamera), the game reads nothing new, and replays and online play are unchanged.
// Hooks: LookRecordStep (SmoothRecordStep), LookView (SmoothBegin), LookReticleShift (DrawHud), LookCullWiden
// (Scene.HostDrawCullWiden). The room's portal culling found the walls to draw from the step's view only, so walls at the
// edge of the turned view popped in (owner 2026-11-02, Alinos Gateway): the draw list now comes from a frustum widened by
// the turn, and the room then finds the step's own visibility again for the game's logic (enemies, doors, sounds), so
// replays and online are unchanged. The entities' draws (doors, platforms, pickups, objects) use the widened parts too
// (Scene.HostDrawVisibility, owner 2026-11-02 "still a little pop in"); the hunters' draws and anything the game reads
// keep the step's.
internal sealed partial class CampaignRenderer
{
    volatile string _aimView = "instant";
    bool _lookOn; // this picture is turned to the aim
    bool _lookHave0, _lookHave1;
    Vector3 _lookGun0, _lookGun1; // the aim after the step before last / the last step
    Vector3 _lookEye, _lookCarry, _lookCarryAxis; // this picture: the step's eye, smooth frames' move, the aim's carried turn
    float _lookCarryAngle;
    // the aim preview's sources, as the last step took them (BuildInput, GyroAimDelta): its aim came in, the right stick
    // aimed, the mouse aimed, the gyro's scale (0 = off)
    bool _lookInput, _lookStick, _lookMouse, _lookStylus;
    float _lookGyroScale;

    // after each step (SmoothRecordStep): the aim, for smooth frames' carry
    void LookRecordStep()
    {
        _lookGun0 = _lookGun1;
        _lookHave0 = _lookHave1;
        _lookHave1 = LookPlayer(_sfScene) != null;
        if (_lookHave1) _lookGun1 = PlayerEntity.Main.NetAimVector.Normalized();
    }

    // the main hunter when this scene's view is their own first-person eyes, else null
    PlayerEntity? LookPlayer(Scene? scene)
    {
        if (_aimView == "classic" || scene == null || scene != _sfScene || _host == null || MovieShowing) return null;
        if (CameraSequence.Current != null || ReplayFreeCam || PlayerEntity.HostFirstPersonSeat >= 0) return null;
        if (scene.HostView != null || scene.HostCameraOffset != Vector3.Zero) return null;
        PlayerEntity? main = PlayerEntity.Main;
        if (main == null || !main.IsMainPlayer || main.CameraType != CameraType.First || main.Health == 0) return null;
        if (main.IsAltForm || main.IsMorphing || main.IsUnmorphing) return null;
        return main;
    }

    // SmoothBegin: the picture's view turned to the aim (phase: the share of the next step to carry the aim's turn by, 0
    // without smooth frames; carry: smooth frames' camera move for this picture). False leaves the view alone.
    bool LookView(Scene scene, float phase, Vector3 carry, ref Matrix4 view)
    {
        _lookOn = false;
        if (LookPlayer(scene) is not PlayerEntity main) return false;
        Vector3 facing = main.FacingVector, aim = main.NetAimVector;
        if (facing.LengthSquared < 1e-6f || aim.LengthSquared < 1e-6f) return false;
        facing.Normalize();
        aim.Normalize();
        _lookCarryAngle = 0;
        // not while a replay plays: its steps take the recorded aim, so the watcher's live stick, gyro and mouse must not
        // turn the picture (owner 2026-11-22 "gyro and stick influence aim in replays again"; found 11-21 [d1c1740c]).
        // Replays keep the recorded aim's own last turn below, as before the preview.
        if (phase > 0 && _lookInput && !ReplayPlaying)
        {
            Vector3 ahead = LookPreviewAim(main, aim, LookPendingAim(phase));
            Vector3 axis = Vector3.Cross(aim, ahead);
            float sin = axis.Length;
            if (sin > 1e-6f)
            {
                _lookCarryAxis = axis / sin;
                _lookCarryAngle = MathF.Atan2(sin, Vector3.Dot(aim, ahead));
                aim = ahead;
            }
        }
        else if (phase > 0 && _lookHave0 && _lookHave1)
        {
            Vector3 axis = Vector3.Cross(_lookGun0, _lookGun1);
            float sin = axis.Length, angle = MathF.Atan2(sin, Vector3.Dot(_lookGun0, _lookGun1));
            if (sin > 1e-5f && angle < SmoothTurnJump)
            {
                _lookCarryAxis = axis / sin;
                _lookCarryAngle = angle * phase;
                aim = Rotate(aim, _lookCarryAxis, _lookCarryAngle).Normalized();
            }
        }
        Matrix4 world = scene.ViewMatrix.Inverted();
        _lookEye = world.Row3.Xyz;
        _lookCarry = carry;
        Vector3 pos = world.Row3.Xyz + carry, fwd = -world.Row2.Xyz.Normalized(), up = world.Row1.Xyz.Normalized();
        // turned level (pitch, then yaw about the world's up), not along the shortest arc: that rolled the picture when
        // looking low (owner 2026-11-22, finRatman "the camera is rocking around when turning"; TurnLevel)
        Vector3 turnAxis = Vector3.Cross(facing, aim);
        float turnSin = turnAxis.Length;
        if (turnSin > 1e-6f && !TurnLevel(facing, aim, 1, ref fwd, ref up))
        {
            turnAxis /= turnSin;
            float turn = MathF.Atan2(turnSin, Vector3.Dot(facing, aim));
            fwd = Rotate(fwd, turnAxis, turn);
            up = Rotate(up, turnAxis, turn);
        }
        view = Matrix4.LookAt(pos, pos + fwd, up);
        _lookOn = true;
        return true;
    }

    // the aim the next step will get so far, in MphRead's mouse units (BuildInput's sum, looked at, not taken): the stick's
    // push now for the picture's share of the step, the mouse's and the gyro's waiting turn
    System.Numerics.Vector2 LookPendingAim(float phase)
    {
        var d = System.Numerics.Vector2.Zero;
        if (_lookStick) d += StickAim(Pad) * phase;
        if (_lookMouse) d += PointerAim(Pad.PeekAim());
        if (_lookStylus) d += StylusAimPreview(Pad.PeekStylusAim()); // TOUCH AIM: STYLUS (the plain rule; issue 13 gap 5)
        IGyroAimSource? g = _gyro;
        if (_lookGyroScale > 0 && g != null && g.Running) d += MphRecomp.Input.GyroAim.ToMphAim(g.Aim.PeekDegrees() * _lookGyroScale);
        return float.IsFinite(d.X) && float.IsFinite(d.Y) ? d : default;
    }

    // the aim turned by mouse units d by the game's own rule (PlayerInput.UpdateAimY, then UpdateAimX)
    static Vector3 LookPreviewAim(PlayerEntity main, Vector3 aim, System.Numerics.Vector2 d)
    {
        if (d == System.Numerics.Vector2.Zero) return aim;
        float factor = main.ZoomAimFactor();
        float pitch = -d.Y / 4f * factor * (main.Controls.InvertAimY ? -1 : 1);
        float yaw = -d.X / 4f * factor * (main.Controls.InvertAimX ? -1 : 1);
        if (main.HostSeated)
        {
            // Shooting Gallery's turret seat: only the turn the seat will take (none until it's under control, none past
            // the barrel's limits; PlayerEchoesSeat.cs), else the pictures turn and each step puts them back (owner 11-21)
            Vector2 seat = main.HostSeatPreviewTurn(yaw, pitch);
            yaw = seat.X;
            pitch = seat.Y;
        }
        else
        {
            float now = MathHelper.RadiansToDegrees(MathF.Asin(Math.Clamp(aim.Y, -1f, 1f)));
            pitch = Math.Clamp(now + pitch, -85, 85) - now;
        }
        Vector3 side = Vector3.Cross(aim, Vector3.UnitY);
        if (pitch != 0 && side.LengthSquared > 1e-8f) aim = Rotate(aim, side.Normalized(), MathHelper.DegreesToRadians(pitch));
        if (yaw != 0) aim = Rotate(aim, Vector3.UnitY, MathHelper.DegreesToRadians(yaw));
        return aim.Normalized();
    }

    const float LookCullMargin = 0.15f; // radians (~9 degrees): the walk's nod, the eye's carry

    // Scene.HostDrawCullWiden, as the step builds its draw list: how far the pictures until the next step can turn from
    // the step's view (the facing-to-aim turn, plus the aim's carried turn with smooth frames)
    float LookCullWiden(Scene scene)
    {
        if (LookPlayer(scene) is not PlayerEntity main) return SmoothCullWiden(scene);
        Vector3 facing = main.FacingVector, aim = main.NetAimVector;
        if (facing.LengthSquared < 1e-6f || aim.LengthSquared < 1e-6f) return 0;
        facing.Normalize();
        aim.Normalize();
        float widen = MathF.Acos(Math.Clamp(Vector3.Dot(facing, aim), -1f, 1f));
        if (_smoothFrames && _lookHave1)
            widen += MathF.Min(MathF.Acos(Math.Clamp(Vector3.Dot(_lookGun1, aim), -1f, 1f)), SmoothTurnJump);
        return widen + LookCullMargin;
    }

    // the same for a view smooth frames turns on its own (alt form, a third-person camera, a replay's watched hunter): the
    // carried pictures turn on by up to 1.25 of the camera's last turn (SmoothBegin), so walls at the edge of a fast turn
    // popped in (issue 13 gap 4). Nothing while the camera holds still
    float SmoothCullWiden(Scene scene)
    {
        if (!_smoothFrames || !_sfCamCur || scene != _sfScene || CameraSequence.Current != null || ReplayFreeCam) return 0;
        Vector3 fwd = -scene.ViewMatrix.Inverted().Row2.Xyz.Normalized();
        float turn = MathF.Acos(Math.Clamp(Vector3.Dot(_sfFwd1, fwd), -1f, 1f));
        return turn < 0.002f || turn >= SmoothTurnJump ? 0 : turn * 1.25f + 0.02f;
    }

    // DrawHud: how far to move the reticle (NDC) to where the aim lands in the turned view
    bool LookReticleShift(Scene scene, out float dx, out float dy)
    {
        dx = dy = 0;
        if (!_lookOn || !_sfOn || scene != _sfScene || scene.HostReticleItem < 0) return false;
        // the step's aim point turned about the eye by the same carry as the view, so the reticle keeps its place in the
        // view between steps (placed at the step's point it fell behind each picture and snapped back each step: on a
        // 120 Hz screen a second, jumpy reticle trailing the first, owner 2026-11-02)
        Vector3 aimAt = scene.HostReticleAim;
        if (_lookCarryAngle != 0) aimAt = _lookEye + Rotate(aimAt - _lookEye, _lookCarryAxis, _lookCarryAngle);
        aimAt += _lookCarry;
        Matrix.ProjectPosition(aimAt, scene.ViewMatrix, scene.PerspectiveMatrix, out Vector2 pos);
        Vector2 at = Scene.HostWarpScreenPos(pos); // the Panini view, as PlayerHud places it
        Vector2 was = scene.HostReticleAt;
        dx = (at.X - was.X) * scene.HostHudNdcPerX;
        dy = -2 * (at.Y - was.Y);
        return true;
    }
}
