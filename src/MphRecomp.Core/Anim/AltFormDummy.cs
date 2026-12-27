using System;
using MphRead;
using MphRead.Entities;
using OpenTK.Mathematics;

namespace MphRecomp.Anim
{
    // A hunter's alt form for the animation viewer (RenderActivity animview; owner 12-18: "can we add morph ability to
    // the viewer ive been looking at all the hunters in? the one that has the side by side views?"): the DS alt model
    // (Metadata.HunterModels[h][2]) driven the way MphRead's PlayerEntity drives it, ported from PlayerInput / PlayerProcess /
    // PlayerDraw (the parts that pick and move its clips and turn it), on the viewer's HunterDummy for position, speed and
    // facing (the dummy keeps its biped walk; this reads where it is). Its node matrices are what PlayerEntity.HostAltNode gives
    // a match, so the viewer poses the HD alt body on them (Core HdAltPose) and draws the DS model from its matrix stack.
    //   Trace / Weavel: idle, the four move clips, the turn clip, the lunge (Fire: Attack clip, the dummy thrown forward and up,
    //   ends on landing, then the cooldown). Noxus: the spin (wobble, tilt from acceleration, spin speed from the attack hold),
    //   Fire held = the blade Extend frames. Spire: the roll from the speed, Fire = the rock attack (PlayerDraw
    //   UpdateSpireAltAttack / DrawSpireAltAttack). Kanden: the segment trail (UpdateStinglarvaSegments), Fire = the bomb's tail
    //   out and back in (TailOut / TailIn on the bomb cooldown). Sylux: his idle clip (bombs and the orb are not drawn here).
    //   Left out: spider tracks, damage flash, sounds, effects.
    public sealed class AltFormDummy
    {
        public Hunter Hunter { get; }
        public ModelInstance Inst { get; }
        public Model Model => Inst.Model;
        readonly PlayerValues _v;

        // the game's player position in alt form (the alt sphere sits on the floor: feet + radius - its centre's height)
        public Vector3 Position;
        // the posed nodes (world, as PlayerEntity.HostAltNode) and the matrix stack (world; the DS skinned draw's palette)
        public Matrix4[] Nodes = Array.Empty<Matrix4>();
        public float[] Stack = Array.Empty<float>();
        public bool Attacking => _attack;

        Matrix4 _xf = Matrix4.Identity;                // _modelTransform (its turn; Row3 = Position at Pose)
        Vector3 _prevSpeed;
        bool _attack;
        int _attackCooldown, _bombCooldown;
        // Noxus
        float _wobble, _tiltX, _tiltZ, _spinSpeed, _spinRot; int _attackTime;
        // Spire
        Vector3 _spireFacing, _spireUp = Vector3.UnitY;
        // Kanden
        readonly Vector3[] _segPos = new Vector3[5];
        readonly Matrix4[] _segMtx = new Matrix4[5];
        long _frame, _ticks;

        public AltFormDummy(Hunter hunter)
        {
            Hunter = hunter;
            Inst = Read.GetModelInstance(Metadata.HunterModels[hunter][2]);
            _v = Metadata.PlayerValues[(int)hunter];
            if (hunter == Hunter.Kanden) PlayerEntity.GenerateKandenAltNodeDistances();
        }

        public float FeetToPosition => Fixed.ToFloat(_v.AltColRadius) - Fixed.ToFloat(_v.AltColYPos);

        Vector3 PositionOf(HunterDummy d) => d.Feet + new Vector3(0, FeetToPosition, 0);

        // EnterAltForm + the alt branch of the form switch (PlayerProcess): the turn from the facing, each hunter's first clip,
        // Kanden's segments laid out behind him
        public void Enter(HunterDummy d)
        {
            Position = PositionOf(d);
            Vector3 f = d.Facing;
            _xf = PlayerEntity.GetTransformMatrix(f, Vector3.UnitY);
            _prevSpeed = d.Speed;
            _attack = false; _attackCooldown = 0; _bombCooldown = 0; _attackTime = 0;
            switch (Hunter)
            {
            case Hunter.Spire:
                Inst.SetAnimation((int)SpireAltAnim.Attack, AnimFlags.Paused);
                break;
            case Hunter.Noxus:
                _spinSpeed = Fixed.ToFloat(_v.AltMinSpinAccel);
                _tiltX = _tiltZ = _spinRot = _wobble = 0;
                Inst.SetAnimation((int)NoxusAltAnim.Extend, AnimFlags.Paused);
                break;
            case Hunter.Weavel: Inst.SetAnimation((int)WeavelAltAnim.Idle); break;
            case Hunter.Kanden: Inst.SetAnimation((int)KandenAltAnim.Idle, AnimFlags.Paused); break;
            case Hunter.Trace: Inst.SetAnimation((int)TraceAltAnim.Idle); break;
            case Hunter.Sylux: Inst.SetAnimation((int)SyluxAltAnim.Idle); break;
            }
            if (Hunter == Hunter.Kanden)
            {
                _segPos[0] = Position;
                _segMtx[0] = PlayerEntity.GetTransformMatrix(f, Vector3.UnitY, Position);
                for (int i = 1; i < _segPos.Length; i++)
                {
                    _segPos[i] = _segPos[i - 1] + f * -PlayerEntity.KandenAltNodeDistances[i - 1];
                    Matrix4 m = _segMtx[0];
                    m.Row3.Xyz = _segPos[i];
                    _segMtx[i] = m;
                }
            }
        }

        // one 60 Hz step, before the dummy's own Tick (a lunge sets its speed, as the game's input step does before movement)
        public void Input(HunterDummy d, in DummyInput input)
        {
            const float dz = 0.38f; // the dummy's stick -> digital directions
            Vector3 f = d.Facing;
            if (Hunter is Hunter.Trace or Hunter.Weavel)
            {
                AnimationInfo info = Inst.AnimInfo;
                int animId = -1;
                AnimFlags animFlags = AnimFlags.None;
                // UpdateAnimation: turning in place plays the turn clip, reversed one way (the game's aim delta is positive
                // for left turns; the dummy's TurnX is positive for right ones)
                if (d.Grounded && MathF.Abs(input.TurnX) > 0.3f)
                {
                    animId = (int)WeavelAltAnim.Turn; // or TraceAltAnim.MoveBackward (5 for both, as the game)
                    if (input.TurnX < 0)
                    {
                        animFlags = AnimFlags.Reverse;
                        if (info.Index[0] == animId) { info.Flags[0] &= ~AnimFlags.NoLoop; info.Flags[0] |= AnimFlags.Reverse; }
                    }
                    else if (info.Index[0] == animId) info.Flags[0] &= ~(AnimFlags.NoLoop | AnimFlags.Reverse);
                }
                if (Hunter != Hunter.Trace || !_attack)
                {
                    if (input.MoveX > dz) animId = 4;       // MoveRight
                    else if (input.MoveX < -dz) animId = 2; // MoveLeft
                    if (input.MoveY > dz) animId = 3;       // MoveForward
                    else if (input.MoveY < -dz) animId = 5; // MoveBackward (5 for Weavel too, as the game passes it)
                    if (animId is 2 or 3 or 4 || animId == 5 && MathF.Abs(input.MoveY) > dz) animFlags = AnimFlags.None;
                }
                if (_attack || _attackCooldown > 0)
                {
                    if (d.Standing && _ticks > 2) EndAttack();
                }
                else if (input.Fire)
                {
                    _attack = true; _ticks = 0;
                    float h = Fixed.ToFloat(_v.LungeHSpeed), v = Fixed.ToFloat(_v.LungeVSpeed);
                    if (f.X * d.Speed.X + f.Z * d.Speed.Z < h) { d.Speed.X = f.X * h; d.Speed.Z = f.Z * h; }
                    if (d.Speed.Y < v) d.Speed.Y = Math.Min(d.Speed.Y + v, v);
                    animId = 1; // Attack
                    animFlags = AnimFlags.NoLoop;
                }
                if (animId != -1)
                {
                    if ((info.Index[0] != 1 || info.Flags[0].HasFlag(AnimFlags.Ended)) && animId != info.Index[0]) Inst.SetAnimation(animId, animFlags);
                }
                else if (info.Index[0] != 0 && (!info.Flags[0].HasFlag(AnimFlags.NoLoop) || info.Flags[0].HasFlag(AnimFlags.Ended)))
                    Inst.SetAnimation(0);
                if (_attackCooldown > 0) _attackCooldown--;
            }
            else if (Hunter == Hunter.Noxus)
            {
                if (input.FireHeld)
                {
                    if (input.Fire || _attackTime == 0)
                    {
                        _attackTime = 1;
                        Inst.SetAnimation((int)NoxusAltAnim.Extend, AnimFlags.NoLoop);
                    }
                    else if (_attackTime > 0)
                    {
                        _attackTime++;
                        int startup = _v.AltAttackStartup * 2;
                        if (_attackTime >= startup) { _attackTime = startup; _attack = true; }
                    }
                    Inst.AnimInfo.Frame[0] = (_attackTime / 2 * Inst.AnimInfo.FrameCount[0] - 1) / _v.AltAttackStartup;
                }
                else if (_attackTime > 0) EndAttack();
            }
            else if (Hunter == Hunter.Spire)
            {
                if (_attack)
                {
                    if (Inst.AnimInfo.Flags[0].HasFlag(AnimFlags.Ended)) EndAttack();
                }
                else if (input.Fire)
                {
                    _attack = true;
                    Inst.SetAnimation((int)SpireAltAnim.Attack, AnimFlags.NoLoop);
                    _spireUp = Vector3.UnitY;
                    Vector3 cross = Vector3.Cross(f, _spireUp);
                    _spireFacing = Vector3.Cross(_spireUp, cross).Normalized();
                }
            }
            else if (Hunter == Hunter.Kanden)
            {
                // SpawnBomb: the tail goes out with the bomb; PlayerProcess brings it back in 20 frames before the cooldown ends
                if (input.Fire && _bombCooldown == 0)
                {
                    Inst.SetAnimation((int)KandenAltAnim.TailOut, AnimFlags.NoLoop);
                    _bombCooldown = _v.BombCooldown * 2;
                }
                if (_bombCooldown > 0)
                {
                    _bombCooldown--;
                    if (_bombCooldown == 10 * 2) Inst.SetAnimation((int)KandenAltAnim.TailIn, AnimFlags.NoLoop);
                }
            }
        }

        void EndAttack()
        {
            if (Hunter is Hunter.Trace or Hunter.Weavel)
            {
                if (_attack) _attackCooldown = _v.AltAttackCooldown * 2;
            }
            else if (Hunter == Hunter.Noxus && _attackTime > 0)
            {
                Inst.SetAnimation((int)NoxusAltAnim.Extend, AnimFlags.Paused);
                _attackTime = 0;
            }
            _attack = false;
        }

        // one 60 Hz step, after the dummy's own Tick: UpdateAltTransform and the clip's frames (every other step, as
        // EntityBase.UpdateAnimFrames)
        public void Step(HunterDummy d)
        {
            _ticks++;
            _frame++;
            Position = PositionOf(d);
            Vector3 speed = d.Speed;
            Vector3 f = d.Facing;
            if (Hunter == Hunter.Noxus)
            {
                _wobble += (5 - _wobble) / 32 / 2;
                _wobble = Math.Clamp(_wobble, Fixed.ToFloat(_v.AltMinWobble), Fixed.ToFloat(_v.AltMaxWobble));
                _tiltX -= _tiltX / 8 / 2;
                _tiltZ -= _tiltZ / 8 / 2;
                _tiltX += -(_tiltX + Fixed.ToFloat(25) * (speed.X - _prevSpeed.X)) / 32 / 2;
                _tiltZ += -(_tiltZ + Fixed.ToFloat(25) * (speed.Z - _prevSpeed.Z)) / 32 / 2;
                float minAccel = Fixed.ToFloat(_v.AltMinSpinAccel), maxAccel = Fixed.ToFloat(_v.AltMaxSpinAccel);
                _spinSpeed += (minAccel + (_attackTime * (maxAccel - minAccel) / (_v.AltAttackStartup * 2)) - _spinSpeed) / 32 / 2;
                _spinSpeed = Math.Clamp(_spinSpeed, Fixed.ToFloat(_v.AltMinSpinSpeed), Fixed.ToFloat(_v.AltMaxSpinSpeed));
                _spinRot += _spinSpeed / 2;
                while (_spinRot > 360) _spinRot -= 360;
                Matrix4 transform = DetMatrix.CreateRotationX(MathHelper.DegreesToRadians(_wobble)) * DetMatrix.CreateRotationY(MathHelper.DegreesToRadians(_spinRot));
                float mag = MathF.Sqrt(_tiltX * _tiltX + _tiltZ * _tiltZ);
                if (mag != 0)
                {
                    var axis = new Vector3(_tiltZ / mag, 0, -_tiltX / mag);
                    float angle = Math.Min(mag * Fixed.ToFloat(_v.AltTiltAngleMax), Fixed.ToFloat(_v.AltTiltAngleCap));
                    transform *= DetMatrix.CreateFromAxisAngle(axis, MathHelper.DegreesToRadians(angle));
                }
                _xf = transform;
            }
            else if (Hunter == Hunter.Kanden) StinglarvaSegments(d, f, speed);
            else if (Hunter == Hunter.Spire)
            {
                float r = Fixed.ToFloat(_v.AltColRadius);
                var axis = new Vector3(r * (speed.Z / 2), 0, -r * (speed.X / 2));
                float mag = axis.Length;
                if (mag > 0)
                {
                    axis /= mag;
                    Matrix4 t = _xf * DetMatrix.CreateFromAxisAngle(axis, mag / (r * r));
                    t.Row2.Xyz = Vector3.Cross(t.Row0.Xyz, t.Row1.Xyz);
                    t.Row1.Xyz = Vector3.Cross(t.Row2.Xyz, t.Row0.Xyz);
                    t.Row0.Xyz = t.Row0.Xyz.Normalized();
                    t.Row1.Xyz = t.Row1.Xyz.Normalized();
                    t.Row2.Xyz = t.Row2.Xyz.Normalized();
                    _xf = t;
                }
            }
            else _xf = PlayerEntity.GetTransformMatrix(new Vector3(f.X, 0, f.Z), Vector3.UnitY);
            _prevSpeed = speed;
            if (_frame % 2 == 0) Inst.UpdateAnimFrames();
        }

        // UpdateStinglarvaSegments (off spider tracks)
        void StinglarvaSegments(HunterDummy d, Vector3 f, Vector3 speed)
        {
            const int cycle = 13 * 2;
            float hSpeed = MathF.Sqrt(speed.X * speed.X + speed.Z * speed.Z);
            float f78 = f.Z, f7C = -f.X; // the game's _field78 / _field7C: the facing's right-angle
            float angle = 359f * (_frame % cycle) / (cycle - 1);
            float factor = 0.3f * MathF.Sin(MathHelper.DegreesToRadians(angle)) * hSpeed;
            _segPos[0] = Position + new Vector3(f78 * factor, 0, f7C * factor);
            Vector3 dir = speed.LengthSquared > 0.02f ? new Vector3(speed.X + f.X / 4, speed.Y, speed.Z + f.Z / 4) : new Vector3(f.X, 0, f.Z);
            dir = dir.Normalized();
            if (Vector3.Dot(dir, _segMtx[0].Row2.Xyz) < Fixed.ToFloat(-5)) dir.X += Fixed.ToFloat(5);
            dir = _segMtx[0].Row2.Xyz + 0.3f * (dir - _segMtx[0].Row2.Xyz);
            dir = dir.Normalized();
            if (dir.X != 0 || dir.Z != 0) _segMtx[0] = PlayerEntity.GetTransformMatrix(dir, Vector3.UnitY);
            else _segMtx[0] = PlayerEntity.GetTransformMatrix(new Vector3(-f.X, 0, -f.Z), new Vector3(dir.X, dir.Y, 0));
            _segMtx[0].Row3.Xyz = _segPos[0];
            for (int i = 1; i < _segPos.Length; i++)
            {
                angle += 85;
                while (angle >= 360) angle -= 360;
                factor = 0.12f * MathF.Sin(MathHelper.DegreesToRadians(angle)) * hSpeed;
                Vector3 segPos = _segPos[i] + new Vector3(f78 * factor, 0, f7C * factor);
                _segPos[i] = segPos;
                dir = (_segPos[i - 1] - segPos).Normalized();
                Matrix4 prev = _segMtx[i - 1];
                float dot = Vector3.Dot(dir, prev.Row2.Xyz);
                if (dot < Fixed.ToFloat(2896))
                {
                    Vector3 axis = Vector3.Cross(dir, prev.Row2.Xyz);
                    float mag = axis.Length;
                    axis /= mag;
                    float atan = MathF.Atan2(mag, dot) - MathHelper.DegreesToRadians(45);
                    dir = Matrix.Vec3MultMtx3(dir, DetMatrix.CreateFromAxisAngle(axis, atan));
                }
                _segMtx[i] = PlayerEntity.GetTransformMatrix(dir, _segMtx[0].Row1.Xyz);
                _segPos[i] = _segPos[i - 1] - dir * PlayerEntity.KandenAltNodeDistances[i - 1];
                _segMtx[i].Row3.Xyz = _segPos[i];
            }
        }

        // the DS model posed as PlayerDraw poses it now (the shared model: copy out before posing another), its materials'
        // animated alpha with it; Nodes and Stack hold the result
        public void Pose()
        {
            Model m = Model;
            m.AnimateMaterials(Inst.AnimInfo);
            if (Hunter == Hunter.Kanden)
            {
                for (int i = 0; i < _segMtx.Length && i < m.Nodes.Count; i++) m.Nodes[i].Animation = _segMtx[i];
            }
            else if (Hunter == Hunter.Spire && _attack)
            {
                // UpdateSpireAltAttack + DrawSpireAltAttack: the clip about the facing at the start, the boulder (node 0) rolling
                m.AnimateNodes(0, false, PlayerEntity.GetTransformMatrix(_spireFacing, _spireUp), Vector3.One, Inst.AnimInfo);
                Matrix4 xf = _xf; xf.Row3.Xyz = Position;
                m.Nodes[0].Animation = xf;
                for (int i = 1; i < m.Nodes.Count; i++)
                {
                    Matrix4 a = m.Nodes[i].Animation;
                    a.Row3.Xyz += Position;
                    m.Nodes[i].Animation = a;
                }
            }
            else
            {
                // EntityBase.UpdateTransforms(inst, _modelTransform, ...)
                Matrix4 xf = _xf; xf.Row3.Xyz = Position;
                m.ComputeNodeMatrices(0);
                m.AnimateNodes(0, false, xf, m.Scale, Inst.AnimInfo);
            }
            m.UpdateMatrixStack();
            if (Nodes.Length != m.Nodes.Count) Nodes = new Matrix4[m.Nodes.Count];
            for (int i = 0; i < Nodes.Length; i++) Nodes[i] = m.Nodes[i].Animation;
            int n = m.NodeMatrixIds.Count * 16;
            if (Stack.Length != n) Stack = new float[n];
            for (int i = 0; i < n; i++) Stack[i] = m.MatrixStackValues[i];
        }

        // a DS material's animated alpha in the last Pose (1: no such material)
        public float MaterialAlpha(string name)
        {
            foreach (Material mt in Model.Materials) if (mt.Name == name) return mt.CurrentAlpha;
            return 1;
        }
    }
}
