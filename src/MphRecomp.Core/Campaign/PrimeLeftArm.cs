using System;
using MphRead.Entities;
using OpenTK.Mathematics;

namespace MphRecomp.Campaign
{
    // Samus's left arm in a Prime cannon's idle fidgets (looking at the hand, working the gun's panel, holding the gun up):
    // the disc's own arm model and clips (Import LeftArmImporter's arm.bin / arm.cfg). PrimeGunDriver decides when, and
    // plays the gun's or the arm-motion rig's clip beside it; this poses the arm and says where it is.
    //   shown       from the step a fidget starts until the arm's own clip is over; after a fidget broken off, until its
    //               way back (the disc's clip and blend) is over
    //   placement   the game's: at Offset from the gun's place in front of the camera, at the gun's model size. It doesn't
    //               ride the arm-motion rig. Once the fidget is over the gun's elbow locator turns it (Elbow)
    // Draw only, like the driver.
    public sealed class PrimeLeftArm
    {
        // Retro axes (X right, Y forward, Z up), the same in Prime 1 and Echoes: a number of the games' code, not of the
        // disc's tweaks
        static readonly Vector3 Offset = new(-0.9f, -0.4f, 0.4f);

        public readonly HdGun Rig;
        readonly PrimeGunDriver.Track _track;
        readonly HdGun.Anim[] _back;
        readonly HdGun.Anim[]?[] _minor, _major;
        readonly Matrix4[] _world;

        public bool Active { get; private set; }
        public string Playing => Active ? _track.Clip.Name : "";
        // the gun's elbow locator, moving the arm when the fidget isn't playing any more; identity while it is
        public Matrix4 Elbow = Matrix4.Identity;

        public PrimeLeftArm(HdGun rig, HdGun.PrimeRules rules, int minorSets, int majorSets)
        {
            Rig = rig;
            _world = new Matrix4[rig.BoneCount];
            _back = new[] { rig.Anims[rules.ArmFidgetEnd] };
            _minor = new HdGun.Anim[]?[minorSets];
            _major = new HdGun.Anim[]?[majorSets];
            foreach ((string name, int type, int set, string clip, bool _) in rules.Fidgets)
            {
                HdGun.Anim[]?[] sets = type == 0 ? _minor : _major;
                if (name == "arm" && set >= 0 && set < sets.Length) sets[set] = new[] { rig.Anims[clip] };
            }
            // the pose the game makes the arm in, which its first fidget blends in from
            _track = new PrimeGunDriver.Track(rules, "arm", rig, _back[0]);
            Pose();
        }

        public bool Has(bool major, int set) => (major ? _major : _minor)[set] != null;

        public void Play(bool major, int set)
        {
            _track.Play((major ? _major : _minor)[set]!);
            Elbow = Matrix4.Identity;
            Active = true;
        }

        // the fidget is broken off
        public void GoBack()
        {
            if (Active && _track.Clip != _back[0]) _track.Play(_back);
        }

        // gone at once (a death, the alt form)
        public void Hide()
        {
            if (!Active) return;
            Active = false;
            _track.Play(_back);
            _track.Cut();
        }

        public void Advance(float dt)
        {
            if (!Active) return;
            _track.Advance(dt);
            if (_track.Done && _track.Count == 1) Active = false;
            else Pose();
        }

        // one clip alone (Tools stills)
        public void PoseClip(bool major, int set, float t)
        {
            Play(major, set);
            _track.Cut();
            _track.Time = t;
            Pose();
        }

        void Pose()
        {
            HdGun g = Rig;
            foreach (int bone in g.Order)
            {
                g.Sample(_track.Clips[0], _track.Times[0], bone, out Quaternion r, out Vector3 p);
                for (int i = 1; i < _track.Count; i++)
                {
                    g.Sample(_track.Clips[i], _track.Times[i], bone, out Quaternion r1, out Vector3 p1);
                    r = Quaternion.Slerp(r, r1, _track.Weights[i]);
                    p = Vector3.Lerp(p, p1, _track.Weights[i]);
                }
                Matrix4 local = Matrix4.CreateFromQuaternion(r) * Matrix4.CreateTranslation(p);
                _world[bone] = g.Parent[bone] >= 0 ? local * _world[g.Parent[bone]] : local;
            }
        }

        // the arm in the frame of the gun's place in front of the camera (this project's axes: X left, Y up, Z forward)
        public Matrix4 GunFrame() => Matrix4.CreateScale(PrimeGunDriver.ModelScale)
            * Matrix4.CreateTranslation(-Offset.X, Offset.Z, Offset.Y) * Elbow;

        public void FillPalette(int material, float[] dst) => GunViewmodel.FillPalette(Rig, _world, material, dst);
    }
}
