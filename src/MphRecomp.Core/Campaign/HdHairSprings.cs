using System;
using System.Collections.Generic;
using System.Diagnostics;
using MphRead.Entities;
using OpenTK.Mathematics;

namespace MphRecomp.Campaign
{
    // An HD trophy hunter's hair moving as Brawl Zero Suit's ponytail does (owner 2026-12-18 on HD Weavel: "oh can we get his
    // hair to act just like zero suit samuss hair"; session). The same damped springs as BrawlZeroSuitRig's ponytail,
    // with her numbers: each hair bone's tip is thrown by how the body moves in the WORLD (turns swing it, running streams it
    // back, jumps and landings bounce it), then laid back on its pose; and the same keep-off-the-body pass (her "keep her
    // ponytail from clipping through her back or neck"), its height map sized to this body instead of hers.
    // A copy, not a share: Zero Suit's rig is shipped and stays untouched. Used by HdTrophyBody for a body with a hair chain.
    public sealed class HdHairSprings
    {
        // dev: on/off (as BrawlZeroSuitRig.Springs / .Hair)
        public static bool Springs = true, Hair = true;
        const float VelSmooth = 0.045f;   // BrawlZeroSuitRig's: seconds the measured speed is smoothed over
        // her ponytail's: frequency (rad/s), damping ratio, how hard the body's motion throws it, streaming back per unit of
        // speed, its reach as a share of its length
        const float Omega = 7.5f, Zeta = 0.25f, Gain = 0.55f, Drag = 0.12f, MaxFrac = 0.9f;
        // (12-19 pass 2 tried a stiffer root, a shorter reach and a softened up/down push for his plume; owner on vc 1051: "its
        // still really stiff feeling and doesnt move like zero suit samus hair does ... when you jump it should act like zero
        // suit samuss by sort of floating for a second and falling like hers does": so every bone has her numbers again. The
        // float is that up/down push: falling, the body's speed keeps changing downward, so the hair is pushed up the whole
        // way down, then drops on the landing.)
        // At rest it hangs (owner 2026-12-19: "in his idle animation or pose it should fall straight down how gravity
        // would naturally pull it down. right now it kind of angles backwards straight out"; and "it should fall straight"):
        // the whole plume as one line from its root, swung down by gravity as one piece (Hang). 12-19 owner on the rope rest
        // (vc 1053): "the end of his pony tail is always bent. the whole thing should be free": a rope lay flat on his
        // back armour (it stands ~19 cm out behind his neck) and hooked down past it. Now each piece only curves this much
        // further down than the one above it (a free ponytail's gentle curve), and the whole line swings from the clip's
        // pose toward straight down (the world's down: the seat only turns about Y, so it is the model's -Y whatever the
        // head does) until it would first press into his helmet or back. The springs then swing it from there, each piece
        // carried by the ones above it (as hers).
        static readonly float CurvePerPiece = MathHelper.DegreesToRadians(8f);
        const float HangStep = 0.026f;   // radians (1.5 degrees) per search step
        Vector3[] _rest = Array.Empty<Vector3>();   // each bone's rest direction this pose (model space), root first
        Vector3 _endLocal;   // the last bone's tip in its own frame (its line carried on by the piece above's length)

        readonly int[] _bones;
        readonly float[] _thick;
        readonly int _points;

        sealed class Sim
        {
            public long Stamp;
            public bool Ready;
            public Vector3[] X = Array.Empty<Vector3>(), V = Array.Empty<Vector3>();
            public Vector3[] TipPrev = Array.Empty<Vector3>(), TipVel = Array.Empty<Vector3>();
        }

        readonly Dictionary<int, Sim> _sims = new();

        HdHairSprings(NativeBody body, int[] bones, string[] backBones)
        {
            _bones = bones;
            _points = bones.Length;
            _thick = BuildBack(body, backBones) ? HairThickness(body) : Array.Empty<float>();
            HdGun g = body.Data;
            Vector3 a = BindAt(g, bones[^2]), b = BindAt(g, bones[^1]);
            _endLocal = Vector3.TransformPosition(b + (b - a), g.InvBind[bones[^1]]);
        }

        // the hair chain (root first) and the bones whose skin it is kept off; null when the body has no such chain
        public static HdHairSprings? For(NativeBody body, string[] chain, string[] backBones)
        {
            // HD Weavel's plume in 4 pieces when the body carries the two added bones (weavel_hair_bones.py: hair_1b between
            // hair and hair_2, hair_3 past hair_2), so it can bend over the back of his helmet and hang as her 3-bone ponytail
            if (chain.Length == 2 && chain[0] == "hair" && chain[1] == "hair_2" && body.Bone("hair_1b") >= 0 && body.Bone("hair_3") >= 0)
            {
                chain = new[] { "hair", "hair_1b", "hair_2", "hair_3" };
            }
            var bones = new int[chain.Length];
            for (int i = 0; i < chain.Length; i++)
            {
                bones[i] = body.Bone(chain[i]);
                if (bones[i] < 0) return null;
            }
            return bones.Length >= 2 ? new HdHairSprings(body, bones, backBones) : null;
        }

        public void AfterPose(NativeBody body, PlayerEntity? p)
        {
            if (p != null && p.IsAltForm) return;
            CacheBack(body);
            Hang(body);
            if (Springs && p != null) Spring(body, p);
        }

        // BrawlZeroSuitRig.Spring, for this one chain
        void Spring(NativeBody body, PlayerEntity p)
        {
            Sim sim;
            lock (_sims)
            {
                if (!_sims.TryGetValue(p.SlotIndex, out sim!)) _sims[p.SlotIndex] = sim = new Sim();
            }
            long now = Stopwatch.GetTimestamp();
            float dt = sim.Ready ? Math.Min(0.05f, (now - sim.Stamp) / (float)Stopwatch.Frequency) : 0;
            sim.Stamp = now;
            if (sim.X.Length != _points)
            {
                sim.X = new Vector3[_points];
                sim.V = new Vector3[_points];
                sim.TipPrev = new Vector3[_points];
                sim.TipVel = new Vector3[_points];
                sim.Ready = false;
            }
            var facing = new Vector3(p.Field70, 0, p.Field74);
            float heading = facing.LengthSquared > 1e-8f ? MathF.Atan2(facing.X, facing.Z) : 0;
            Matrix4 toWorld = Matrix4.CreateScale(body.Scale) * Matrix4.CreateRotationY(heading) * Matrix4.CreateTranslation(p.Position);
            Matrix4 toModel = toWorld.Inverted();
            bool reset = !sim.Ready;
            // (turning a bone rebuilds every bone under it from the clip's pose (NativeBody.SetWorld), so each piece's rest
            // is put back here: its Hang direction carried by the springs' turns of the pieces above, as hers carries the
            // clip's)
            Matrix4 carry = Matrix4.Identity;
            for (int k = 0; k < _bones.Length; k++)
            {
                int bone = _bones[k];
                const float omega = Omega, damping = 2 * Zeta * Omega;
                Vector3 root = At(body, bone), cur = Tip(body, k);
                Vector3 tip = root + Vector3.TransformVector(_rest[k], carry).Normalized() * (cur - root).Length;
                Vector3 rootW = Vector3.TransformPosition(root, toWorld), tipW = Vector3.TransformPosition(tip, toWorld);
                float len = (tipW - rootW).Length;
                if (len < 1e-6f) continue;
                Vector3 raw = dt > 0 ? (tipW - sim.TipPrev[k]) / dt : Vector3.Zero;
                Vector3 vel = sim.TipVel[k] + (raw - sim.TipVel[k]) * (dt > 0 ? 1 - MathF.Exp(-dt / VelSmooth) : 0);
                if (reset || (tipW - sim.TipPrev[k]).Length > 1.5f)
                {
                    sim.X[k] = sim.V[k] = Vector3.Zero;
                    vel = Vector3.Zero;
                }
                else if (dt > 0)
                {
                    Vector3 dv = vel - sim.TipVel[k];
                    if (dv.Length > 20) dv = Vector3.Zero;
                    sim.V[k] -= dv * (Gain * len * omega / 3f);
                    var horiz = new Vector3(vel.X, 0, vel.Z);
                    Vector3 bias = -horiz * (Drag * len);
                    int steps = Math.Max(1, (int)MathF.Ceiling(dt * 240));
                    float h = dt / steps;
                    for (int s = 0; s < steps; s++)
                    {
                        Vector3 acc = -(omega * omega) * (sim.X[k] - bias) - damping * sim.V[k];
                        sim.V[k] += acc * h;
                        sim.X[k] += sim.V[k] * h;
                    }
                    float max = MaxFrac * len;
                    if (sim.X[k].Length > max)
                    {
                        sim.X[k] = sim.X[k].Normalized() * max;
                        sim.V[k] *= 0.5f;
                    }
                }
                sim.TipPrev[k] = tipW;
                sim.TipVel[k] = vel;
                Vector3 want = Vector3.TransformPosition(tipW + sim.X[k], toModel);
                if (Hair && _thick.Length == _bones.Length) want = Clear(body, root, want, _thick[k]);
                    TurnOnto(body, bone, cur - root, want - root);
                carry *= DsRetarget.Onto(tip - root, want - root);
            }
            sim.Ready = true;
        }

        // ---- kept off the body (BrawlZeroSuitRig's back height map) ----
        // His skin on the back bones, at bind, seen from behind: cells across (x) and up (y), each holding the hindmost
        // point and the bone it moves with. "Behind" is the side the hair hangs to (_back: +1 when it hangs to +z), so the
        // depth used below is d = -_back * z (lower = further back, as her z). The grid spans that skin's own box (hers was
        // fixed in her units: 20 x 40 cells, `Through` 4.3 cells wide).
        const int BackCols = 20, BackRows = 40;
        float _cellX, _cellY, _x0, _y0, _through, _back = 1;
        float[] _backZ = Array.Empty<float>();
        int[] _backBone = Array.Empty<int>();
        int[] _backBones = Array.Empty<int>();

        float D(Vector3 q) => -_back * q.Z;

        bool BuildBack(NativeBody body, string[] names)
        {
            HdGun g = body.Data;
            Vector3 r0 = BindAt(g, _bones[0]), r1 = BindAt(g, _bones[^1]);
            _back = r1.Z >= r0.Z ? 1 : -1;
            var set = new List<int>();
            foreach (string n in names)
            {
                if (body.Bone(n) >= 0) set.Add(body.Bone(n));
            }
            if (set.Count == 0) return false;
            // the skin's box
            float xa = float.MaxValue, xb = float.MinValue, ya = float.MaxValue, yb = float.MinValue;
            var tris = new List<(Vector3 A, Vector3 B, Vector3 C, int Da, int Db, int Dc)>();
            var pos = new Vector3[3];
            var dom = new int[3];
            foreach (HdGun.Material m in g.Materials)
            {
                for (int tri = 0; tri + 2 < m.VertexCount; tri += 3)
                {
                    bool ok = true;
                    for (int v = 0; v < 3 && ok; v++)
                    {
                        int o = (tri + v) * HdGun.FloatsPerVertex;
                        pos[v] = new Vector3(m.Vertices[o], m.Vertices[o + 1], m.Vertices[o + 2]);
                        float best = 0;
                        dom[v] = -1;
                        for (int k = 0; k < 4; k++)
                        {
                            int slot = (int)m.Vertices[o + 11 + k];
                            float w = m.Vertices[o + 15 + k];
                            if (w > best && slot >= 0 && slot < m.Palette.Length) { best = w; dom[v] = m.Palette[slot]; }
                        }
                        ok = dom[v] >= 0 && set.Contains(dom[v]);
                    }
                    if (!ok) continue;
                    tris.Add((pos[0], pos[1], pos[2], dom[0], dom[1], dom[2]));
                    foreach (Vector3 q in pos) { xa = Math.Min(xa, q.X); xb = Math.Max(xb, q.X); ya = Math.Min(ya, q.Y); yb = Math.Max(yb, q.Y); }
                }
            }
            if (tris.Count == 0) return false;
            _x0 = xa; _y0 = ya;
            _cellX = Math.Max(1e-4f, (xb - xa) / BackCols * 1.0001f);
            _cellY = Math.Max(1e-4f, (yb - ya) / BackRows * 1.0001f);
            _through = 4.3f * _cellX;
            _backZ = new float[BackCols * BackRows];
            _backBone = new int[BackCols * BackRows];
            Array.Fill(_backZ, float.NaN);
            Array.Fill(_backBone, -1);
            foreach ((Vector3 a, Vector3 b, Vector3 c, int da, int db, int dc) in tris)
            {
                float span = Math.Max((b - a).Length, Math.Max((c - a).Length, (c - b).Length));
                int steps = Math.Clamp((int)MathF.Ceiling(span / (0.5f * Math.Min(_cellX, _cellY))), 1, 64);
                for (int i = 0; i <= steps; i++)
                {
                    for (int j = 0; i + j <= steps; j++)
                    {
                        float u = i / (float)steps, w2 = j / (float)steps;
                        Vector3 q = a + (b - a) * u + (c - a) * w2;
                        int cell = Cell(q);
                        if (cell < 0 || !float.IsNaN(_backZ[cell]) && D(q) >= _backZ[cell]) continue;
                        _backZ[cell] = D(q);
                        _backBone[cell] = u > 0.5f ? db : w2 > 0.5f ? dc : da;
                    }
                }
            }
            var used = new HashSet<int>(_backBone);
            used.Remove(-1);
            _backBones = new int[used.Count];
            used.CopyTo(_backBones);
            return _backBones.Length > 0;
        }

        int Cell(Vector3 q)
        {
            int cx = (int)MathF.Floor((q.X - _x0) / _cellX), cy = (int)MathF.Floor((q.Y - _y0) / _cellY);
            return cx < 0 || cy < 0 || cx >= BackCols || cy >= BackRows ? -1 : cy * BackCols + cx;
        }

        // each hair bone's thickness: the mean distance of the skin it moves (mostly) from its line
        float[] HairThickness(NativeBody body)
        {
            HdGun g = body.Data;
            int n = _bones.Length;
            var sum = new float[n];
            var cnt = new int[n];
            var a = new Vector3[n];
            var e = new Vector3[n];
            for (int j = 0; j < n; j++) a[j] = BindAt(g, _bones[j]);
            for (int j = 0; j < n; j++) e[j] = j + 1 < n ? a[j + 1] : j > 0 ? a[j] + (a[j] - a[j - 1]) : a[j];
            foreach (HdGun.Material m in g.Materials)
            {
                for (int v = 0; v < m.VertexCount; v++)
                {
                    int o = v * HdGun.FloatsPerVertex;
                    int slot = (int)m.Vertices[o + 11];
                    if (m.Vertices[o + 15] < 0.5f || slot < 0 || slot >= m.Palette.Length) continue;
                    int j = Array.IndexOf(_bones, m.Palette[slot]);
                    if (j < 0) continue;
                    var q = new Vector3(m.Vertices[o], m.Vertices[o + 1], m.Vertices[o + 2]);
                    Vector3 d = e[j] - a[j];
                    float s = d.LengthSquared > 1e-8f ? Math.Clamp(Vector3.Dot(q - a[j], d) / d.LengthSquared, 0, 1) : 0;
                    sum[j] += (q - (a[j] + d * s)).Length;
                    cnt[j]++;
                }
            }
            var r = new float[n];
            for (int j = 0; j < n; j++) r[j] = cnt[j] > 0 ? sum[j] / cnt[j] : 0;
            return r;
        }

        Vector3 Push(NativeBody body, Vector3 p, float thick, out float depth)
        {
            depth = 0;
            for (int i = 0; i < _backBones.Length; i++)
            {
                int b = _backBones[i];
                Matrix4 toPose = _pose[i], fromPose = _poseInv[i];
                Vector3 q = Vector3.TransformPosition(p, fromPose);
                int cell = Cell(q);
                if (cell < 0 || _backBone[cell] != b) continue;
                float wall = _backZ[cell] - thick, z = D(q);
                if (z <= wall || z > _backZ[cell] + _through) continue;
                depth = Math.Max(depth, z - wall);
                q.Z = -_back * wall;
                p = Vector3.TransformPosition(q, toPose);
            }
            return p;
        }

        Vector3 Clear(NativeBody body, Vector3 root, Vector3 want, float thick)
        {
            float len = (want - root).Length;
            Vector3 mid = (root + want) * 0.5f, mid2 = Push(body, mid, thick, out float dm);
            if (dm > 0) want += (mid2 - mid) * 2;
            want = Push(body, want, thick, out _);
            Vector3 d = want - root;
            return d.LengthSquared > 1e-10f ? root + d.Normalized() * len : want;
        }

        // the back bones' skin frames this pose (Push reads them; the hair bones never move them)
        Matrix4[] _pose = Array.Empty<Matrix4>(), _poseInv = Array.Empty<Matrix4>();

        void CacheBack(NativeBody body)
        {
            if (_pose.Length != _backBones.Length)
            {
                _pose = new Matrix4[_backBones.Length];
                _poseInv = new Matrix4[_backBones.Length];
            }
            for (int i = 0; i < _backBones.Length; i++)
            {
                _pose[i] = body.Data.InvBind[_backBones[i]] * body.World[_backBones[i]];
                _poseInv[i] = _pose[i].Inverted();
            }
        }

        // the rest: the chain turned onto one gently curved line from its root (CurvePerPiece), swung from the clip's angle
        // toward straight down in steps until a point along it (each piece's middle and end) first goes deeper into his
        // helmet or back (the back map) than the clip's own line did (+0.5 mm); then each bone turned onto it, root first, so
        // the pieces below are carried. The springs (or nothing, with no player) start from there.
        void Hang(NativeBody body)
        {
            int n = _bones.Length;
            if (_rest.Length != n) _rest = new Vector3[n];
            var len = new float[n];
            Vector3 root = At(body, _bones[0]);
            for (int j = 0; j < n; j++) len[j] = (Tip(body, j) - At(body, _bones[j])).Length;
            Vector3 first = Tip(body, 0) - root, whole = Tip(body, n - 1) - root;
            var h = new Vector3(whole.X, 0, whole.Z);
            if (h.LengthSquared < 1e-10f) h = new Vector3(0, 0, _back);
            h = h.Normalized();
            float a0 = first.LengthSquared > 1e-12f ? MathF.Asin(Math.Clamp(-first.Normalized().Y, -1, 1)) : 0;
            bool clear = Hair && _thick.Length == n && _backBones.Length > 0;
            void Line(float a, Vector3[] dirs)
            {
                for (int j = 0; j < n; j++)
                {
                    float t = Math.Min(MathHelper.PiOver2, a + j * CurvePerPiece);
                    dirs[j] = h * MathF.Cos(t) - Vector3.UnitY * MathF.Sin(t);
                }
            }
            float Depth(Vector3[] dirs, int at)
            {
                Vector3 q = root;
                float most = 0;
                for (int j = 0; j < n; j++)
                {
                    Vector3 e = q + dirs[j] * len[j];
                    Push(body, (q + e) * 0.5f, _thick[j], out float dm);
                    Push(body, e, _thick[j], out float de);
                    most = Math.Max(most, Math.Max(dm, de));
                    q = e;
                }
                return most;
            }
            var cand = new Vector3[n];
            Line(a0, _rest);
            if (clear)
            {
                float base0 = Depth(_rest, 0) + 0.0005f;   // (the springs' Clear pushes out anything deeper: none at rest)
                for (float a = a0 + HangStep; a < MathHelper.PiOver2 + HangStep * 0.5f; a += HangStep)
                {
                    Line(Math.Min(a, MathHelper.PiOver2), cand);
                    if (Depth(cand, 0) > base0) break;
                    Array.Copy(cand, _rest, n);
                }
            }
            else
            {
                Line(MathHelper.PiOver2, _rest);
            }
            for (int j = 0; j < n; j++)
            {
                Vector3 r = At(body, _bones[j]), tip = Tip(body, j);
                Vector3 want = _rest[j] * (tip - r).Length;
                if ((tip - r - want).LengthSquared > 1e-10f) TurnOnto(body, _bones[j], tip - r, want);
            }
        }

        // dev (Tools): the end of the plume now (model space)
        public Vector3 EndTip(NativeBody body) => Tip(body, _bones.Length - 1);

        // dev (Tools): the back map and hair thickness, and how far the posed hair goes into him (line middle, tip per bone)
        public string Info(NativeBody body)
        {
            CacheBack(body);
            var droop = new List<string>();
            for (int j = 0; j < _bones.Length; j++)
            {
                Vector3 d = Tip(body, j) - At(body, _bones[j]);
                if (d.LengthSquared > 1e-10f) droop.Add($"{MathHelper.RadiansToDegrees(MathF.Asin(Math.Clamp(-d.Normalized().Y, -1, 1))):F0}");
            }
            int cells = 0;
            foreach (float z in _backZ) if (!float.IsNaN(z)) cells++;
            var depth = new List<string>();
            if (_thick.Length == _bones.Length)
            {
                for (int j = 0; j < _bones.Length; j++)
                {
                    Vector3 root = At(body, _bones[j]), tip = Tip(body, j);
                    Push(body, (root + tip) * 0.5f, _thick[j], out float dm);
                    Push(body, tip, _thick[j], out float dt);
                    depth.Add($"{dm:F3}/{dt:F3}");
                }
            }
            return $"hair chain {_bones.Length} bones, back {(_back > 0 ? "+z" : "-z")}, map {cells} cells on {_backBones.Length} bones, cell {_cellX:F3} x {_cellY:F3}, "
                + $"each bone below level (deg) {string.Join(" ", droop)}; thickness {string.Join(", ", Array.ConvertAll(_thick, x => x.ToString("F3")))}; posed hair in (middle/tip) {string.Join(" ", depth)}";
        }

        // where a chain bone's tip is now: its next bone; the last one's, its own bind tip (the line above carried on) as it is turned now
        Vector3 Tip(NativeBody body, int j)
        {
            if (j + 1 < _bones.Length) return At(body, _bones[j + 1]);
            return Vector3.TransformPosition(_endLocal, body.World[_bones[j]]);   // (its own turn shows: hers carried the line on)
        }

        static Vector3 At(NativeBody body, int bone) => body.World[bone].ExtractTranslation();
        static Vector3 BindAt(HdGun g, int bone) => g.InvBind[bone].Inverted().ExtractTranslation();

        static void TurnOnto(NativeBody body, int bone, Vector3 from, Vector3 to)
        {
            if (from.LengthSquared < 1e-12f || to.LengthSquared < 1e-12f) return;
            body.Turn(bone, DsRetarget.Onto(from, to));
        }
    }
}
