using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using OpenTK.Mathematics;

namespace MphRecomp.Campaign
{
    // The pose of an HD alt body (Core HdAlt, bodies/SSBB<Hunter>Alt) from its DS alt model's node matrices, shared by the match
    // draw (App CampaignRetroBody.HdAlt.cs, on MphRead's PlayerEntity.HostAltNode) and the animation viewer (RenderActivity, on
    // AltFormDummy's nodes), so both draw the same pose (owner 12-18: "can we add morph ability to the viewer"; moved
    // here out of the App, unchanged). Each bone is put at its DS node's matrix; then body.cfg's joints turn the jointed parts
    // about their own HD joints (Trace's Triskelion, 12-18) and its plants keep claw points where the DS wrist puts
    // them (Weavel's walker, 12-18). body.cfg's orb (Sylux's Lockjaw) is read here too.
    public sealed class HdAltPose
    {
        public NativeBody Body { get; }
        // each bone's DS node index (-1: not a node bone)
        public int[] Nodes { get; }
        public HdAlt.Joint[] Joints { get; }

        // body.cfg "orb x y z node<k> [<DS material> [hot [depth]]]" (HdAlt.Sylux, Route C, owner 12-18 [lockjaw-hd]: "can we do
        // that orb in route c?"): the DS core's centre in bind space and its bone, where our own Beyond Lockjaw orb glows in
        // place of the DS core (Bone -1: none); its halo takes that DS material's animated alpha (its flicker; the Lockjaw's glow
        // quad blinn2), `depth` of the way (1: all of it; owner 12-18 [lockjaw-hd] "the flicker is a little too intense"), and
        // its white-hot middle `hot` of its strength
        public (Vector3 At, int Bone, string? Flicker, float Hot, float Depth) Orb { get; }

        // body.cfg "plant node<wrist> node<forearm> node<upper arm> x y z" (Weavel's walker, owner 12-18: "his "feet"
        // clip through the floor in his idle animation ... more like the vanilla variation with his feet firmly planted on the
        // ground"): the claw's lowest point (bind space). The HD arm's own joints carry the wrist a few cm off where the DS
        // wrist stands, so the claw floats and sinks through the idle; this keeps that point where the DS wrist alone puts it
        // (the wrist moved there with its DS turn) and bends the upper arm and forearm (two-bone, elbow on its own side) to meet it
        readonly (int Wrist, int Fore, int Upper, Vector3 At)[] _plants;
        readonly Matrix4[] _skin, _bind;
        readonly Vector3[] _target;
        // body.cfg "bob <share> <snap>" (walker 4, owner 12-18: "his left arm now stays planted on the ground, but his
        // right one does not. It still kind of bobs up a little bit ... the arms are doing a lot of bending and moving when the
        // vanilla Weevil model just kind of bobs a little bit"): the HD walker's legs stand nearly straight where the DS legs
        // stand bent ~100 degrees, so the same idle bob bent them 15-19 degrees (the DS's own: 2-5). The body (every bone but
        // the planted wrists) is moved by the least shift that leaves each planted leg's shoulder-to-wrist reach at its rest
        // length plus `share` of the DS's change, and a planted claw's lift above the lower one under 2*snap is eased onto the
        // floor (the DS's own right wrist lifts 6.6 mm in the idle)
        readonly float _bobShare = 1f, _bobSnap;

        public HdAltPose(NativeBody body)
        {
            Body = body;
            Nodes = HdAlt.Nodes(body);
            Joints = HdAlt.Joints(body);
            int nb = body.Data.BoneCount;
            _skin = new Matrix4[nb]; _bind = new Matrix4[nb];
            for (int b = 0; b < nb; b++) _bind[b] = body.Data.InvBind[b].Inverted();
            var plants = new List<(int, int, int, Vector3)>();
            var orb = (Vector3.Zero, -1, (string?)null, 1f, 1f);
            string cfg = Path.Combine(body.Dir, "body.cfg");
            if (File.Exists(cfg))
                foreach (string line in File.ReadAllLines(cfg))
                {
                    string[] t = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                    var ci = CultureInfo.InvariantCulture;
                    if (t.Length >= 7 && t[0] == "plant")
                    {
                        int w = body.Data.BoneIndex(t[1]), f = body.Data.BoneIndex(t[2]), u = body.Data.BoneIndex(t[3]);
                        if (w < 0 || f < 0 || u < 0) continue;
                        // all three must be jointed parts (their joints are the arm's shoulder, elbow and wrist)
                        if (Array.FindIndex(Joints, j => j.Bone == w) < 0 || Array.FindIndex(Joints, j => j.Bone == f) < 0
                            || Array.FindIndex(Joints, j => j.Bone == u) < 0) continue;
                        plants.Add((w, f, u, new Vector3(float.Parse(t[4], ci), float.Parse(t[5], ci), float.Parse(t[6], ci))));
                    }
                    else if (t.Length >= 3 && t[0] == "bob")
                    {
                        _bobShare = float.Parse(t[1], ci); _bobSnap = float.Parse(t[2], ci);
                    }
                    else if (t.Length >= 5 && t[0] == "orb")
                        orb = (new Vector3(float.Parse(t[1], ci), float.Parse(t[2], ci), float.Parse(t[3], ci)), body.Data.BoneIndex(t[4]),
                            t.Length > 5 ? t[5] : null, t.Length > 6 ? float.Parse(t[6], ci) : 1f, t.Length > 7 ? float.Parse(t[7], ci) : 1f);
                }
            _plants = plants.ToArray();
            _target = new Vector3[_plants.Length];
            Orb = orb;
        }

        // Body.World from the DS node matrices (node k's world matrix; n of them), then the HD joints and plants
        public void Pose(Func<int, Matrix4> node, int n)
        {
            Matrix4[] world = Body.World;
            for (int b = 0; b < Nodes.Length; b++)
            {
                int k = Nodes[b];
                world[b] = k >= 0 && k < n ? node(k) : node(0);
            }
            if (Joints.Length > 0) TurnAtHdJoints();
        }

        // the orb's place in the world (Orb) in the pose Pose set, or null (none)
        public Vector3? OrbAt() => Orb.Bone >= 0 ? Vector3.TransformPosition(Orb.At, Body.Data.InvBind[Orb.Bone] * Body.World[Orb.Bone]) : null;

        // each jointed part takes its DS node's turn (and size) about its own HD joint, that joint carried where its parent part
        // puts it, in place of the DS node's matrix as it is
        void TurnAtHdJoints()
        {
            int nb = Body.World.Length;
            // the DS skin of every part (bind space -> where the DS node puts it)
            for (int b = 0; b < nb; b++) _skin[b] = Body.Data.InvBind[b] * Body.World[b];
            if (_plants.Length > 0) Settle();
            foreach (HdAlt.Joint j in Joints)
            {
                Matrix4 turn = _skin[j.Bone];
                turn.Row3 = new Vector4(0, 0, 0, 1); // the DS node's turn and size alone
                Vector3 to = Vector3.TransformPosition(j.At, _skin[j.Parent]);
                _skin[j.Bone] = Matrix4.CreateTranslation(-j.At) * turn * Matrix4.CreateTranslation(to);
                Body.World[j.Bone] = _bind[j.Bone] * _skin[j.Bone];
            }
            for (int i = 0; i < _plants.Length; i++) PlantHdClaw(_plants[i], _target[i]);
        }

        Vector3 JointAt(int b) => Joints[Array.FindIndex(Joints, j => j.Bone == b)].At;

        // each claw's target (where the DS wrist alone puts it), eased to the floor, and the body's bob shift ("bob")
        void Settle()
        {
            int nb = _skin.Length;
            float low = float.MaxValue;
            for (int i = 0; i < _plants.Length; i++)
            {
                _target[i] = Vector3.TransformPosition(_plants[i].At, _skin[_plants[i].Wrist]);
                low = Math.Min(low, _target[i].Y);
            }
            if (_bobSnap > 0)
                for (int i = 0; i < _plants.Length; i++)
                {
                    float dy = _target[i].Y - low, h = _bobSnap;
                    _target[i].Y = low + (dy <= 2 * h ? dy * dy / (4 * h) : dy - h);
                }
            if (_bobShare != 1f)
            {
                // the planted legs (claw within 1 cm of the lower): shoulder (on the upper arm's parent), wrist target, reach wanted
                Span<Vector3> sh = stackalloc Vector3[2], wt = stackalloc Vector3[2];
                Span<float> want = stackalloc float[2];
                int m = 0;
                for (int i = 0; i < _plants.Length && m < 2; i++)
                {
                    var pl = _plants[i];
                    if (_target[i].Y - low > 0.01f) continue;
                    HdAlt.Joint up = Joints[Array.FindIndex(Joints, j => j.Bone == pl.Upper)];
                    sh[m] = Vector3.TransformPosition(up.At, _skin[up.Parent]);
                    wt[m] = Vector3.TransformPosition(JointAt(pl.Wrist), _skin[pl.Wrist]) + _target[i] - Vector3.TransformPosition(pl.At, _skin[pl.Wrist]);
                    float rest = (JointAt(pl.Wrist) - up.At).Length;
                    want[m] = rest + _bobShare * ((wt[m] - sh[m]).Length - rest);
                    m++;
                }
                // least shift meeting those reaches (Gauss-Newton, minimum-norm steps)
                Vector3 t = Vector3.Zero;
                for (int it = 0; it < 4 && m > 0; it++)
                {
                    Vector3 g0 = wt[0] - sh[0] - t; float l0 = g0.Length; if (l0 < 1e-6f) break;
                    g0 /= -l0; float r0 = l0 - want[0];
                    if (m == 1) { t -= g0 * (r0 / (Vector3.Dot(g0, g0) + 1e-6f)); continue; }
                    Vector3 g1 = wt[1] - sh[1] - t; float l1 = g1.Length; if (l1 < 1e-6f) break;
                    g1 /= -l1; float r1 = l1 - want[1];
                    float a = Vector3.Dot(g0, g0) + 1e-6f, b = Vector3.Dot(g0, g1), c = Vector3.Dot(g1, g1) + 1e-6f, det = a * c - b * b;
                    if (Math.Abs(det) < 1e-9f) break;
                    float y0 = (c * r0 - b * r1) / det, y1 = (a * r1 - b * r0) / det;
                    t -= g0 * y0 + g1 * y1;
                }
                if (t.LengthSquared > 0)
                    for (int b = 0; b < nb; b++)
                    {
                        if (Array.FindIndex(_plants, p => p.Wrist == b) >= 0) continue;
                        _skin[b].Row3 += new Vector4(t, 0);
                        Body.World[b] = _bind[b] * _skin[b];
                    }
            }
        }

        void PlantHdClaw((int Wrist, int Fore, int Upper, Vector3 At) pl, Vector3 target)
        {
            Matrix4[] sk = _skin;
            Vector3 d = target - Vector3.TransformPosition(pl.At, sk[pl.Wrist]);
            Vector3 s = Vector3.TransformPosition(JointAt(pl.Upper), sk[pl.Upper]);
            Vector3 e = Vector3.TransformPosition(JointAt(pl.Fore), sk[pl.Fore]);
            Vector3 w = Vector3.TransformPosition(JointAt(pl.Wrist), sk[pl.Wrist]);
            Vector3 wt = w + d;
            float a = (e - s).Length, b = (w - e).Length;
            Vector3 n = Vector3.Cross(e - s, w - s);
            if (a < 1e-5f || b < 1e-5f || n.LengthSquared < 1e-12f || (wt - s).LengthSquared < 1e-10f) return;
            n.Normalize();
            Vector3 u = (wt - s).Normalized();
            float l = Math.Clamp((wt - s).Length, Math.Abs(a - b) + 1e-4f, a + b - 1e-4f);
            wt = s + u * l;
            float ca = (a * a + l * l - b * b) / (2 * a * l), sa = MathF.Sqrt(Math.Max(0f, 1f - ca * ca));
            Vector3 pv = Vector3.Cross(n, u);
            float sg = Vector3.Dot(pv, e - s) < 0 ? -1f : 1f;
            Vector3 es = s + a * (u * ca + pv * (sa * sg));
            sk[pl.Upper] = sk[pl.Upper] * Matrix4.CreateTranslation(-s) * Arc(e - s, es - s) * Matrix4.CreateTranslation(s);
            sk[pl.Fore] = sk[pl.Fore] * Matrix4.CreateTranslation(-e) * Arc(w - e, wt - es) * Matrix4.CreateTranslation(es);
            sk[pl.Wrist] = sk[pl.Wrist] * Matrix4.CreateTranslation(d);
            foreach (int k in new[] { pl.Upper, pl.Fore, pl.Wrist }) Body.World[k] = _bind[k] * sk[k];
        }

        // the turn taking direction x onto y (row vectors, as OpenTK's)
        static Matrix4 Arc(Vector3 x, Vector3 y)
        {
            x.Normalize(); y.Normalize();
            Vector3 v = Vector3.Cross(x, y);
            float c = Vector3.Dot(x, y);
            if (c < -0.9999f) return Matrix4.Identity;
            float k = 1f / (1f + c);
            return new Matrix4(
                c + k * v.X * v.X, v.Z + k * v.X * v.Y, -v.Y + k * v.X * v.Z, 0,
                -v.Z + k * v.X * v.Y, c + k * v.Y * v.Y, v.X + k * v.Y * v.Z, 0,
                v.Y + k * v.X * v.Z, -v.X + k * v.Y * v.Z, c + k * v.Z * v.Z, 0,
                0, 0, 0, 1);
        }
    }
}
