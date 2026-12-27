using System;
using MphRead;
using MphRead.Entities;
using OpenTK.Mathematics;

namespace MphRecomp.Campaign
{
    // The beam switch of a Prime 1 cannon (owner 2026-12-26: MPH's own switch on the Prime gun, using the part its missile
    // clip already stretches). Prime 1 has no clip for it, so this puts one together from the two games' own data:
    //   when and how much  -> MPH's SamusGun switch clip, read from the player's ROM: how far its "nozzle" node has slid
    //                         (0..1 of its furthest) and how far it has turned about the barrel, frame by frame
    //   what moves, how far -> the Prime gun's beam-to-missile clip: from its rest pose to the pose it is stretched to just
    //                         before its four muzzle petals start to open (MPH's stay shut in the switch as well)
    // Both barrels stretch out and close again, the end piece turning about 90 degrees and back (compared side by side).
    // The missile hatch opens and closes with MPH's motion too (owner 2026-12-26): its two clips give when the barrel
    // slides, when the end piece turns and when the four petals fold (MPH's "noz1".."noz4"); the Prime gun's own
    // missile-open clip gives where each part ends up. One difference is kept: MPH's barrel draws back in with the hatch
    // open, a Prime gun holds its open hatch stretched out (its missile shot and reload start there), so it stays out
    // from the furthest point of the opening to the furthest point of the closing.
    // Echoes and Corruption cannons take both the same way (owner 2026-12-26, same bone names on all three games' guns).
    // Their open clip slides the four end pieces out and back where Prime 1's folds them, and turns the muzzle 45 degrees
    // on the way: that is their own open pose, so the hatch ends in it; the beam switch, which stays shut, leaves it out.
    // The missile charge (owner 2026-12-26: vanilla's, 1:1; the Prime games have none): MPH's two clips give the timing,
    // the end piece spinning one turn as the charge builds and one a second at full charge, how far the barrel, its rings
    // and the side panels are out, and the shake of the whole gun; the Prime gun's own charge-up clip gives where barrel,
    // rings and panels go, its open hatch where the petals stand.
    // Draw only.
    public static class PrimeBeamSwitch
    {
        public const string ClipName = "beamSwitch";
        const float Tick = 1 / 30f; // MPH's gun clips run at 30 frames a second

        // per frame: how far the end piece has slid (0..1 of its furthest) and turned (radians about the barrel, muzzle
        // forward), and how far its petals are folded open (0..1). The same for every gun
        readonly record struct Pose(float Slide, float Turn, float Fold);
        static readonly Lazy<Pose[]?> _switch = new(() => ReadMph(GunAnimation.Switch));
        static readonly Lazy<Pose[]?> _open = new(() => ReadMph(GunAnimation.MissileOpen));
        static readonly Lazy<Pose[]?> _close = new(() => ReadMph(GunAnimation.MissileClose));

        static Pose[]? ReadMph(GunAnimation animation)
        {
            try
            {
                // (a gun loads on a worker thread: a copy of its own)
                ModelInstance inst = Read.GetModelInstance(Metadata.HunterModels[Hunter.Samus][3], noCache: true);
                Model model = inst.Model;
                int nozzle = -1, petal = -1;
                for (int i = 0; i < model.Nodes.Count; i++)
                {
                    if (model.Nodes[i].Name == "nozzle") nozzle = i;
                    // (the four fold alike; one of the others also spins about itself in MPH's clips)
                    else if (model.Nodes[i].Name == "noz1") petal = i;
                }
                if (nozzle < 0 || petal < 0) return null;
                int parent = model.Nodes[nozzle].ParentIndex;
                inst.SetAnimation(Metadata.GunAnimationIds[(int)Hunter.Samus, (int)animation, 0], slot: 0, SetFlags.Node);
                var frames = new Pose[inst.AnimInfo.FrameCount[0]];
                if (frames.Length < 2) return null;
                var petals = new Matrix4[frames.Length];
                Matrix4 rest = Matrix4.Identity;
                float far = 0, forward = 1;
                for (int f = 0; f < frames.Length; f++)
                {
                    inst.AnimInfo.Frame[0] = f;
                    model.AnimateNodes(0, false, Matrix4.Identity, model.Scale, inst.AnimInfo);
                    Matrix4 end = model.Nodes[nozzle].Animation;
                    petals[f] = model.Nodes[petal].Animation * end.Inverted();
                    Matrix4 local = parent >= 0 ? end * model.Nodes[parent].Animation.Inverted() : end;
                    if (f == 0) rest = local.Inverted();
                    Matrix4 moved = local * rest;
                    frames[f] = new Pose(MathF.Abs(local.M43 + rest.M43), MathF.Atan2(moved.M12, moved.M11), 0);
                    if (frames[f].Slide <= far) continue;
                    far = frames[f].Slide;
                    // the end piece slides out of the muzzle, which in these nodes' axes is along -Z: a turn seen from
                    // behind the gun has the other sign there than in the Prime gun's (muzzle along +Z)
                    forward = MathF.Sign(local.M43 + rest.M43);
                }
                if (far <= 0) return null;
                // folded: from the shut end of the clip (0) to its open end (1)
                bool closes = animation == GunAnimation.MissileClose, folds = closes || animation == GunAnimation.MissileOpen;
                Matrix4 shut = petals[closes ? ^1 : 0];
                float full = folds ? Angle(shut, petals[closes ? 0 : ^1]) : 0;
                if (folds && full < 0.1f) return null;
                for (int f = 0; f < frames.Length; f++)
                    frames[f] = frames[f] with { Slide = frames[f].Slide / far, Turn = frames[f].Turn * forward, Fold = folds ? MathF.Min(Angle(shut, petals[f]) / full, 1) : 0 };
                return frames;
            }
            catch (Exception ex)
            {
                Console.WriteLine($"prime gun: MPH's {animation} clip could not be read: " + ex.Message);
                return null;
            }
        }

        // between two poses of a part, in radians
        static float Angle(Matrix4 a, Matrix4 b)
        {
            Quaternion q = a.ExtractRotation() * b.ExtractRotation().Inverted();
            return 2 * MathF.Acos(MathF.Min(MathF.Abs(q.W), 1));
        }

        // the missile hatch by MPH's clips, open or close; null when either game's part of it is missing: the gun then
        // keeps its own clip. Under the name of the clip it stands in for, whose entries in the game's blend table it takes
        public static HdGun.Anim? BuildHatch(HdGun gun, HdGun.Anim rest, HdGun.Anim toMissile, HdGun.Anim standsFor, bool close)
        {
            int nozzle = gun.BoneIndex("nozzle_SDK");
            if (nozzle < 0 || gun.KeyStride != 7 || (close ? _close : _open).Value is not Pose[] mph) return null;
            int peak = 0;
            for (int f = 0; f < mph.Length; f++) if (mph[f].Slide > mph[peak].Slide) peak = f;
            mph = (Pose[])mph.Clone();
            for (int f = 0; f < mph.Length; f++) if (close ? f < peak : f > peak) mph[f] = mph[f] with { Slide = 1 };
            // both ends exactly the gun's own poses: what plays before and after starts there
            mph[0] = close ? new Pose(1, 0, 1) : default;
            mph[^1] = close ? default : new Pose(1, 0, 1);
            return Make(gun, standsFor.Name, rest, toMissile, toMissile.Duration, nozzle, mph, hatch: true);
        }

        // Out: the end piece, Rings: the rings behind it, Panels: the side panels (0..1 of a full charge); Shake: the whole
        // gun, in lengths of the end piece's slide
        readonly record struct ChargePose(float Out, float Turn, float Rings, float Panels, Vector2 Shake);
        static readonly Lazy<(ChargePose[] Up, ChargePose[] Full)?> _charge = new(ReadCharge);

        static (ChargePose[] Up, ChargePose[] Full)? ReadCharge()
        {
            try
            {
                ModelInstance inst = Read.GetModelInstance(Metadata.HunterModels[Hunter.Samus][3], noCache: true);
                Model model = inst.Model;
                int Node(string name)
                {
                    for (int i = 0; i < model.Nodes.Count; i++) if (model.Nodes[i].Name == name) return i;
                    return -1;
                }
                int nozzle = Node("nozzle"), ring = Node("ring1"), panel = Node("g1"), gun = Node("gun");
                if (nozzle < 0 || ring < 0 || panel < 0 || gun < 0) return null;
                Matrix4 Local(int node)
                {
                    int parent = model.Nodes[node].ParentIndex;
                    return parent >= 0 ? model.Nodes[node].Animation * model.Nodes[parent].Animation.Inverted() : model.Nodes[node].Animation;
                }
                (Matrix4 Nozzle, Vector3 Ring, Vector3 Panel, Vector3 Gun)[] Frames(GunAnimation animation)
                {
                    inst.SetAnimation(Metadata.GunAnimationIds[(int)Hunter.Samus, (int)animation, 0], slot: 0, SetFlags.Node);
                    var frames = new (Matrix4, Vector3, Vector3, Vector3)[inst.AnimInfo.FrameCount[0]];
                    for (int f = 0; f < frames.Length; f++)
                    {
                        inst.AnimInfo.Frame[0] = f;
                        model.AnimateNodes(0, false, Matrix4.Identity, model.Scale, inst.AnimInfo);
                        frames[f] = (Local(nozzle), Local(ring).ExtractTranslation(), Local(panel).ExtractTranslation(), Local(gun).ExtractTranslation());
                    }
                    return frames;
                }
                var up = Frames(GunAnimation.ChargingMissile);
                var full = Frames(GunAnimation.FullChargeMissile);
                if (up.Length < 2 || full.Length < 2) return null;
                // against the charge's first frame (the open hatch at rest) and its last (all the way out)
                var rest = up[0];
                Matrix4 shut = rest.Nozzle.Inverted();
                float slide = up[^1].Nozzle.M43 - rest.Nozzle.M43, rings = (up[^1].Ring - rest.Ring).Length, panels = (up[^1].Panel - rest.Panel).Length;
                if (slide == 0 || rings == 0 || panels == 0) return null;
                float forward = MathF.Sign(slide); // (which way the muzzle points in MPH's axes: ReadMph)
                ChargePose[] Poses((Matrix4 Nozzle, Vector3 Ring, Vector3 Panel, Vector3 Gun)[] frames) => Array.ConvertAll(frames, f =>
                {
                    Matrix4 moved = f.Nozzle * shut;
                    Vector3 shake = (f.Gun - rest.Gun) / MathF.Abs(slide);
                    return new ChargePose((f.Nozzle.M43 - rest.Nozzle.M43) / slide, MathF.Atan2(moved.M12, moved.M11) * forward,
                        (f.Ring - rest.Ring).Length / rings, (f.Panel - rest.Panel).Length / panels, new Vector2(shake.X * forward, shake.Y));
                });
                return (Poses(up), Poses(full));
            }
            catch (Exception ex)
            {
                Console.WriteLine("prime gun: MPH's missile charge clips could not be read: " + ex.Message);
                return null;
            }
        }

        // spinOnly (Echoes and Corruption, owner 2026-12-26: "instead of just rotating"): the end piece and the rings behind it
        // stay where the open hatch has them for the whole charge and only the turn is MPH's. With MPH's slide their end piece,
        // which doesn't fold open as Prime 1's does, drew in towards the player and jumped back out once a second.
        // full: the loop at full charge, else the charge building up (both run on MPH's own frame). Null when
        // either game's part of it is missing: the gun then keeps its own charge clips
        public static HdGun.Anim? BuildCharge(HdGun gun, HdGun.Anim rest, HdGun.Anim toMissile, HdGun.Anim chargeUp, bool full, bool spinOnly)
        {
            int nozzle = gun.BoneIndex("nozzle_SDK"), elbow = gun.BoneIndex("elbow");
            if (nozzle < 0 || elbow < 0 || gun.KeyStride != 7 || _charge.Value is not (ChargePose[] up, ChargePose[] loop)) return null;
            ChargePose[] mph = full ? loop : up;
            // (a loop runs on into its first frame again)
            int keys = full ? mph.Length + 1 : mph.Length;
            var clip = new HdGun.Anim { Name = full ? "missileChargeLoop" : "missileCharge", Tick = Tick, Keys = keys, Duration = (keys - 1) * Tick };
            clip.Frames = new float[keys * gun.BoneCount * gun.KeyStride];
            gun.Sample(rest, 0, nozzle, out _, out Vector3 n0);
            gun.Sample(chargeUp, chargeUp.Duration, nozzle, out _, out Vector3 n1);
            float slide = (n1 - n0).Length;
            for (int b = 0; b < gun.BoneCount; b++)
            {
                gun.Sample(rest, 0, b, out Quaternion r0, out Vector3 p0);
                gun.Sample(chargeUp, chargeUp.Duration, b, out Quaternion r1, out Vector3 p1);
                gun.Sample(toMissile, toMissile.Duration, b, out Quaternion rOpen, out Vector3 pOpen);
                bool petal = gun.Parent[b] == nozzle;
                bool ring = gun.Names[b].StartsWith("gRing", StringComparison.Ordinal) || gun.Names[b] == "gCenterExt_SDK";
                for (int f = 0; f < keys; f++)
                {
                    ChargePose m = mph[f % mph.Length];
                    float t = b == nozzle ? m.Out : ring ? m.Rings : m.Panels;
                    Quaternion r = petal ? rOpen : Quaternion.Slerp(r0, r1, t);
                    Vector3 p = petal ? pOpen : Vector3.Lerp(p0, p1, t);
                    if (spinOnly && (b == nozzle || ring)) (r, p) = (rOpen, pOpen);
                    if (b == nozzle) r = rOpen * Quaternion.FromAxisAngle(Vector3.UnitZ, m.Turn);
                    if (b == elbow) p += new Vector3(m.Shake.X, m.Shake.Y, 0) * slide;
                    int o = (f * gun.BoneCount + b) * gun.KeyStride;
                    clip.Frames[o] = r.X; clip.Frames[o + 1] = r.Y; clip.Frames[o + 2] = r.Z; clip.Frames[o + 3] = r.W;
                    clip.Frames[o + 4] = p.X; clip.Frames[o + 5] = p.Y; clip.Frames[o + 6] = p.Z;
                }
            }
            return clip;
        }

        // null when either game's part of it is missing: the gun then plays nothing for a beam change
        public static HdGun.Anim? Build(HdGun gun, HdGun.Anim rest, HdGun.Anim toMissile)
        {
            int nozzle = gun.BoneIndex("nozzle_SDK");
            if (nozzle < 0 || gun.KeyStride != 7 || _switch.Value is not Pose[] mph) return null;
            int stretched = 0;
            for (int k = 1; k < toMissile.Keys && !PetalsMove(gun, rest, toMissile, k, nozzle); k++) stretched = k;
            if (stretched == 0) return null;

            return Make(gun, ClipName, rest, toMissile, stretched * toMissile.Tick, nozzle, mph, hatch: false);
        }

        // every bone between its rest pose and its pose `at` seconds into the missile-open clip: the petals as far as MPH's
        // are folded, all else as far as MPH's end piece has slid, and the end piece turned with MPH's (on top of the open
        // pose's own turn, when it is the hatch that moves)
        static HdGun.Anim Make(HdGun gun, string name, HdGun.Anim rest, HdGun.Anim toMissile, float at, int nozzle, Pose[] mph, bool hatch)
        {
            var clip = new HdGun.Anim { Name = name, Tick = Tick, Keys = mph.Length, Duration = (mph.Length - 1) * Tick };
            clip.Frames = new float[clip.Keys * gun.BoneCount * gun.KeyStride];
            for (int b = 0; b < gun.BoneCount; b++)
            {
                gun.Sample(rest, 0, b, out Quaternion r0, out Vector3 p0);
                gun.Sample(toMissile, at, b, out Quaternion r1, out Vector3 p1);
                bool petal = gun.Parent[b] == nozzle;
                if (b == nozzle && !hatch) r1 = r0;
                for (int f = 0; f < clip.Keys; f++)
                {
                    float t = petal ? mph[f].Fold : mph[f].Slide;
                    Quaternion r = Quaternion.Slerp(r0, r1, t);
                    Vector3 p = Vector3.Lerp(p0, p1, t);
                    if (b == nozzle) r *= Quaternion.FromAxisAngle(Vector3.UnitZ, mph[f].Turn);
                    int o = (f * gun.BoneCount + b) * gun.KeyStride;
                    clip.Frames[o] = r.X; clip.Frames[o + 1] = r.Y; clip.Frames[o + 2] = r.Z; clip.Frames[o + 3] = r.W;
                    clip.Frames[o + 4] = p.X; clip.Frames[o + 5] = p.Y; clip.Frames[o + 6] = p.Z;
                }
            }
            return clip;
        }

        static bool PetalsMove(HdGun gun, HdGun.Anim rest, HdGun.Anim clip, int key, int nozzle)
        {
            for (int b = 0; b < gun.BoneCount; b++)
            {
                if (gun.Parent[b] != nozzle) continue;
                gun.Sample(rest, 0, b, out Quaternion r0, out _);
                gun.Sample(clip, key * clip.Tick, b, out Quaternion r1, out _);
                if (MathF.Abs(r0.X * r1.X + r0.Y * r1.Y + r0.Z * r1.Z + r0.W * r1.W) < 0.9999f) return true;
            }
            return false;
        }
    }
}
