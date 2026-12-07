using System;
using System.Collections.Generic;
using MphRead;
using MphRead.Entities;
using MphRead.Formats;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// SETTINGS > LOOK > DISPLAY "smooth frames" (RecompSettings.SmoothFrames, owner 2026-10-18). The game steps 60 times a
// second (OnDrawFrame's accumulator) and MphRead builds its draw list inside the step, so a 120 Hz display (the Odin) or
// a PC running faster than 60 showed every step twice or more: the same picture again. With this on, a picture drawn
// between two steps is carried on past the last one by how far into the next step it falls (_accum, 0 to 1 of a step):
// - the camera: moved and turned on by that share of the last step's own move and turn;
// - every entity that drew in both of the last two steps (hunters, enemies, shots, platforms): moved on by that share of
//   its last step's move. Carried forward, never blended between two steps, so no picture waits for a step to come and
//   an entity reused from a pool can't be smeared from its old self (a move longer than a jump is not carried);
// - what rides the camera (the gun, the arm cannon, the main hunter the camera follows) keeps its place in the picture:
//   it draws with the step's own view.
// Draw only: the step's view goes back on the scene after the draw (MphRead SceneHostSmoothFrames.cs), and nothing the
// game reads changes. Off, every picture is the step's, as before.
// Hooks: SmoothRecordStep (after each step, OnDrawFrame), SmoothBegin / SmoothEnd (around Render), SmoothItemView
// (DrawItem: an item's view by its entity, MphRead RenderItem.HostOwner), SmoothView (the HD suits, skins and bodies),
// GunView (DrawPrimeGun, the arm cannon, the Zero Suit gun tip), SmoothCarry (the custom hunters' fx batches).
internal sealed partial class CampaignRenderer
{
    // longer than this in a step is a cut or a jump (a door, a respawn, a teleport, a cutscene cut), not motion
    const float SmoothCamJump = 3f, SmoothEntityJump = 6f, SmoothTurnJump = 1.2f; // world units, radians

    volatile bool _smoothFrames = !MphRecomp.Config.RecompSettings.PublicBuild; // off in a public build (owner 2026-10-18)
    readonly FramePacing _pacing = new(); // the game's clock, locked to the refresh (FramePacing.cs)
    Scene? _sfScene;
    bool _sfCamPrev, _sfCamCur; // a camera recorded for the step before last / the last step
    Vector3 _sfPos0, _sfPos1, _sfFwd0, _sfFwd1, _sfUp1;
    Vector3 _sfTurn0, _sfTurn1; // the camera's facing without the screen shake, for the carried turn (SteadyFacing)
    Dictionary<EntityBase, Vector3> _sfPrevAt = new(), _sfCurAt = new();
    readonly Dictionary<EntityBase, Vector3> _sfMove = new(); // the last step's move, for entities in both steps
    Dictionary<BeamProjectileEntity, Vector3> _sfLifePrev = new(), _sfLifeCur = new(); // each shot's start, for a pooled shot's new life
    // this picture's
    bool _sfOn;
    float _sfPhase;
    Scene.HostViewState _sfStep;
    static readonly object SmoothNone = new();
    object? _sfBound = SmoothNone; // whose view u_view holds (SmoothItemView)

    // after each step: the camera and where each entity that drew is
    void SmoothRecordStep()
    {
        Scene? scene = _host?.Scene;
        if (scene == null) return;
        if (scene != _sfScene)
        {
            _sfScene = scene;
            _sfCamPrev = _sfCamCur = false;
            _sfCurAt.Clear();
            _sfLifeCur.Clear();
        }
        LookRecordStep(); // the aim, for the aim view's carry (CampaignLookAhead.cs)
        Matrix4 world = scene.ViewMatrix.Inverted();
        _sfPos0 = _sfPos1;
        _sfFwd0 = _sfFwd1;
        _sfCamPrev = _sfCamCur;
        _sfPos1 = world.Row3.Xyz;
        _sfFwd1 = -world.Row2.Xyz.Normalized();
        _sfUp1 = world.Row1.Xyz.Normalized();
        _sfTurn0 = _sfTurn1;
        _sfTurn1 = SteadyFacing(scene, _sfFwd1);
        _sfCamCur = true;
        (_sfPrevAt, _sfCurAt) = (_sfCurAt, _sfPrevAt);
        _sfCurAt.Clear();
        foreach (PlayerEntity p in PlayerEntity.Players)
        {
            if (p != null && p.LoadFlags.TestFlag(LoadFlags.Active)) _sfCurAt[p] = p.Position; // HD looks draw without items
        }
        RecordOwners(scene.OpaqueItems); // the translucent list repeats these
        RecordOwners(scene.DecalItems);
        // shots the app draws its own way (the Pirate Blaster's bolts, the Paralyzer's, the Scout Drone's streaks) have no MphRead items
        foreach (BeamProjectileEntity b in _blasterBolts.Keys) _sfCurAt.TryAdd(b, b.Position);
        foreach (BeamProjectileEntity b in _paraShots.Keys) _sfCurAt.TryAdd(b, b.Position);
        foreach (BeamProjectileEntity b in _hbBolts.Keys) _sfCurAt.TryAdd(b, b.Position);
        foreach (PlayerEntity p in _fxSeats.Keys)
        {
            if (p.DroneBeams is not BeamProjectileEntity[] beams) continue;
            foreach (BeamProjectileEntity b in beams)
            {
                if (b.HostOwnLook && b.Lifespan > 0) _sfCurAt.TryAdd(b, b.Position);
            }
        }
        _sfMove.Clear();
        (_sfLifePrev, _sfLifeCur) = (_sfLifeCur, _sfLifePrev);
        _sfLifeCur.Clear();
        foreach (KeyValuePair<EntityBase, Vector3> at in _sfCurAt)
        {
            // a shot taken over for a new one (rapid fire reuses the oldest live shot: ChooseBeamSlot) starts at the muzzle,
            // not from its last life's spot; carried along that "move" it drew behind the shooter for a picture
            if (at.Key is BeamProjectileEntity b)
            {
                _sfLifeCur[b] = b.SpawnPosition;
                if (_sfLifePrev.TryGetValue(b, out Vector3 life) && life != b.SpawnPosition) continue;
            }
            if (!_sfPrevAt.TryGetValue(at.Key, out Vector3 was)) continue;
            Vector3 move = at.Value - was;
            float d2 = move.LengthSquared;
            if (d2 > 0 && d2 < SmoothEntityJump * SmoothEntityJump)
            {
                if (at.Key is BeamProjectileEntity shot) move = ShotCarryToHunter(shot, move, scene);
                _sfMove[at.Key] = move;
            }
        }
    }

    // a shot's carry stops at the first hunter it would reach (owner 2026-10-31: the Pirate Blaster's bolts looked like they
    // landed and flew on through the target): carried a step past its last spot, a bolt that hits in the next step drew
    // inside or past the target first. Same body tests as the sim's hit (BeamProjectileEntity: biped cylinder, alt form sphere)
    static Vector3 ShotCarryToHunter(BeamProjectileEntity b, Vector3 move, Scene scene)
    {
        if (b.Flags.TestFlag(BeamFlags.Collided)) return move;
        Vector3 from = b.Position, to = from + move;
        float best = 1, len2 = move.LengthSquared;
        foreach (PlayerEntity player in scene.GetPlayerEntities())
        {
            if (player.Health == 0 || player.HostSeated || b.Owner == player || b.Owner == player.Halfturret) continue;
            CollisionResult res = default;
            float radii = player.Volume.SphereRadius + b.CylinderRadius;
            bool hit;
            if (player.IsAltForm)
            {
                hit = CollisionDetection.CheckCylinderOverlapSphere(from, to, player.Volume.SpherePosition, radii, ref res);
            }
            else
            {
                float minY = Fixed.ToFloat(player.Values.MinPickupHeight);
                hit = CollisionDetection.CheckCylindersOverlap(from, to, player.Position.AddY(minY), Vector3.UnitY,
                    Fixed.ToFloat(player.Values.MaxPickupHeight) - minY, radii, ref res);
            }
            if (hit) best = Math.Min(best, Math.Clamp(Vector3.Dot(res.Position - from, move) / len2, 0, 1));
        }
        return move * best;
    }

    void RecordOwners(IReadOnlyList<RenderItem> items)
    {
        for (int i = 0; i < items.Count; i++)
        {
            if (items[i].HostOwner is EntityBase e && !_sfCurAt.ContainsKey(e)) _sfCurAt[e] = e.Position;
        }
    }

    // before Render: the carried view on the scene
    void SmoothBegin(Scene? scene)
    {
        _sfOn = false;
        _sfBound = SmoothNone;
        SmoothCount();
        if (scene == null || scene != _sfScene || _host == null || MovieShowing) return;
        float phase = (float)(_accum * 60);
        // past 1.25 the steps have stopped (a cutscene holds them, the end): the step's picture
        bool smooth = _smoothFrames && phase > 0 && phase <= 1.25f;
        phase = smooth ? Math.Min(phase, 1) : 0;
        Matrix4 view = scene.ViewMatrix;
        Vector3 carry = Vector3.Zero;
        if (smooth && _sfCamPrev && _sfCamCur && CameraSequence.Current == null && !ReplayFreeCam) // (a replay's free cam: its own view each picture)
        {
            Vector3 move = _sfPos1 - _sfPos0;
            bool moves = move.LengthSquared < SmoothCamJump * SmoothCamJump;
            // the turn from the views without the shake: the shake's jump carried on overshot it by half on the picture
            // between steps and came back on the next step, so the third-person view shook harder than first person's
            // (owner 2026-12-04 video, Beta 6 #3). The step's own view (shake held) is what's turned
            Vector3 axis = Vector3.Cross(_sfTurn0, _sfTurn1);
            float sin = axis.Length, angle = MathF.Atan2(sin, Vector3.Dot(_sfTurn0, _sfTurn1));
            bool turns = sin > 1e-5f && angle < SmoothTurnJump;
            if (moves || turns)
            {
                if (moves) carry = move * phase;
                Vector3 pos = _sfPos1 + carry, fwd = _sfFwd1, up = _sfUp1;
                if (turns && !TurnLevel(_sfTurn0, _sfTurn1, phase, ref fwd, ref up)) // level, no roll (TurnLevel)
                {
                    axis /= sin;
                    fwd = Rotate(fwd, axis, angle * phase);
                    up = Rotate(up, axis, angle * phase);
                }
                view = Matrix4.LookAt(pos, pos + fwd, up);
            }
        }
        // the aim view (CampaignLookAhead.cs): turned to the aim, the aim's own turn carried in place of the camera's
        bool look = LookView(scene, phase, carry, ref view);
        if (!smooth && !look) return;
        _sfPhase = phase;
        _sfStep = scene.HostPresentView(view);
        _sfOn = true;
        if (smooth) _sfCarried++;
    }

    // logcat / log.txt MPHSmooth, every 600 pictures: how many were carried pictures between steps
    int _sfPictures, _sfCarried;

    void SmoothCount()
    {
        if (++_sfPictures < 600) return;
        Log.Info("MPHSmooth", $"{(_smoothFrames ? "on" : "off")}: {_sfCarried} of {_sfPictures} pictures carried, {_sfMove.Count} entities moving; {_pacing.Report()}; {CadenceReport()}");
        _sfPictures = _sfCarried = 0;
    }

    // how evenly the 60 Hz steps reached the screen (owner 2026-12-06, an 8-bot Mining Plaza judder on public 0.5.3: the real
    // clock showed a step for 1 or 3 refreshes at 120 Hz, and put 2 steps in one picture). A step is shown from its picture
    // until the next step's, for the refreshes those pictures stayed up (each picture's real interval: a missed refresh
    // keeps it 2; counting pictures called a steady 60 fps on a 120 Hz screen uneven). Even = every step shown
    // DisplayHz / 60 refreshes (only counted when that's a whole number: 60, 120, 180, 240 Hz); skipped = steps never
    // drawn (2+ in one picture)
    int _cadShown = -1, _cadSteps, _cadUneven, _cadSkipped;

    void CadenceCount(int steps)
    {
        float hz = FramePacing.DisplayHz;
        if (_cadShown >= 0)
        {
            // the picture before this one just left the screen
            _cadShown += Math.Max(1, (int)Math.Round(_pacing.LastInterval * hz));
        }
        if (steps == 0)
        {
            return;
        }
        float ratio = hz / 60f;
        int even = (int)MathF.Round(ratio);
        if (_cadShown > 0 && even >= 1 && MathF.Abs(ratio - even) < 0.05f)
        {
            _cadSteps++;
            if (_cadShown != even) _cadUneven++;
        }
        _cadSkipped += steps - 1;
        _cadShown = 0;
    }

    string CadenceReport()
    {
        float ratio = FramePacing.DisplayHz / 60f;
        int even = (int)MathF.Round(ratio);
        string s = _cadSteps == 0
            ? $"steps shown: not counted (display {FramePacing.DisplayHz:0.#} Hz), {_cadSkipped} never drawn"
            : $"steps shown {even} pictures each: {_cadSteps - _cadUneven} of {_cadSteps} (uneven {_cadUneven}), {_cadSkipped} never drawn";
        _cadSteps = _cadUneven = _cadSkipped = 0;
        return s;
    }

    void SmoothEnd(Scene? scene)
    {
        if (!_sfOn) return;
        _sfOn = false;
        scene?.HostRestoreView(_sfStep);
    }

    // the step's camera facing without the screen shake when the view is the main hunter's camera (first or third person:
    // Renderer.TransformCamera draws CameraInfo.DrawView, moved by HostCameraOffset); else the drawn view's (stepFwd)
    static Vector3 SteadyFacing(Scene scene, Vector3 stepFwd)
    {
        PlayerEntity? main = PlayerEntity.Main;
        if (scene.HostView != null || CameraSequence.Current != null || main == null) return stepFwd;
        Matrix4 steady = main.CameraInfo.UnshakenView;
        if (!(MathF.Abs(steady.Determinant) > 1e-3f)) return stepFwd;
        Vector3 fwd = -steady.Inverted().Row2.Xyz;
        return fwd.LengthSquared > 1e-8f ? fwd.Normalized() : stepFwd;
    }

    static Vector3 Rotate(Vector3 v, Vector3 axis, float angle) // Rodrigues, axis unit length
    {
        float c = MathF.Cos(angle), s = MathF.Sin(angle);
        return v * c + Vector3.Cross(axis, v) * s + axis * (Vector3.Dot(axis, v) * (1 - c));
    }

    // Turns a view (fwd, up) by share of the turn that takes direction from to direction to, as the game turns: a pitch
    // about from's own level side axis, then a yaw about the world's up. The shortest-arc turn (about from x to) tips
    // that axis when the view looks up or down, so a left-right turn also rolled the picture, by about the yaw times
    // the sine of the pitch (looking 45 degrees down, a 10 degree lead rolled it 7 degrees): the "rocking camera when
    // turning, worse when looking low" a player reported on 2026-11-22. False (nothing turned) when from or to is
    // too near straight up or down to have a heading; the caller keeps the step's view then.
    static bool TurnLevel(Vector3 from, Vector3 to, float share, ref Vector3 fwd, ref Vector3 up)
    {
        Vector3 fh = new(from.X, 0, from.Z), th = new(to.X, 0, to.Z);
        if (fh.LengthSquared < 1e-6f || th.LengthSquared < 1e-6f) return false;
        float pitch = MathF.Asin(Math.Clamp(to.Y, -1f, 1f)) - MathF.Asin(Math.Clamp(from.Y, -1f, 1f));
        float yaw = MathF.Atan2(Vector3.Cross(fh, th).Y, Vector3.Dot(fh, th));
        if (pitch != 0)
        {
            Vector3 side = Vector3.Cross(from, Vector3.UnitY).Normalized();
            fwd = Rotate(fwd, side, pitch * share);
            up = Rotate(up, side, pitch * share);
        }
        if (yaw != 0)
        {
            fwd = Rotate(fwd, Vector3.UnitY, yaw * share);
            up = Rotate(up, Vector3.UnitY, yaw * share);
        }
        return true;
    }

    // the entity the camera follows: drawn from the step's view, so it holds its place in the picture (a replay watching
    // a seat from its eyes: that seat's first-person gun, PlayerEntity.HostFirstPersonSeat)
    // Only from the eyes: in alt form or a third-person camera the hunter is seen from outside, and the camera behind it
    // follows with its own lag, so the hunter is carried by its own move like everyone else (issue 13 gap 4; pinned to
    // the step's view it stood still on screen while the carried world moved, then jumped each step)
    bool RidesCamera(EntityBase e, Scene scene) => CameraSequence.Current == null
        && (e == PlayerEntity.Main && scene.HostView == null && FromTheEyes(PlayerEntity.Main, scene)
            || e is PlayerEntity p && p.SlotIndex == PlayerEntity.HostFirstPersonSeat);

    static bool FromTheEyes(PlayerEntity main, Scene scene) => main.CameraType == CameraType.First && !main.IsAltForm
        && !main.IsMorphing && !main.IsUnmorphing && scene.HostCameraOffset == Vector3.Zero;

    // the view to draw an entity's HD look with (the scene's own when smooth frames is off or this isn't a carried picture)
    Matrix4 SmoothView(EntityBase e, Scene scene)
    {
        if (!_sfOn || scene != _sfScene) return scene.ViewMatrix;
        if (RidesCamera(e, scene)) return _sfStep.View;
        return _sfMove.TryGetValue(e, out Vector3 move) ? Matrix4.CreateTranslation(move * _sfPhase) * scene.ViewMatrix : scene.ViewMatrix;
    }

    // the same carry as a world-to-world move, for effects drawn in one batch with the scene's view (the custom hunters'
    // particles, streaks and swooshes): a point of e's moved by it lands where SmoothView(e) draws it. Identity when off.
    Matrix4 SmoothCarry(EntityBase? e, Scene scene)
    {
        if (e == null || !_sfOn || scene != _sfScene) return Matrix4.Identity;
        if (RidesCamera(e, scene)) return _sfStep.View * scene.ViewMatrix.Inverted();
        return _sfMove.TryGetValue(e, out Vector3 move) ? Matrix4.CreateTranslation(move * _sfPhase) : Matrix4.Identity;
    }

    // the Prime gun, the arm cannon, the Zero Suit gun tip: placed from the step's camera, so drawn with its view
    Matrix4 GunView(Scene scene) => _sfOn && scene == _sfScene ? _sfStep.View : scene.ViewMatrix;

    // DrawItem: u_view by the item's entity (set only when it changes from the last item's)
    void SmoothItemView(RenderItem item, Scene scene)
    {
        if (!_sfOn || scene != _sfScene) return;
        object key = item.HostOwner is EntityBase e && (_sfMove.ContainsKey(e) || RidesCamera(e, scene)) ? e : SmoothNone;
        if (key == _sfBound) return;
        _sfBound = key;
        SetMatrix(U("u_view"), key is EntityBase owner ? SmoothView(owner, scene) : scene.ViewMatrix);
    }
}
