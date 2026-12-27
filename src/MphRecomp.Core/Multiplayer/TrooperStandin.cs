using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using MphRead.Entities;
using MphRecomp.Campaign;
using OpenTK.Mathematics;

namespace MphRecomp.Multiplayer
{
    // The no-import Trooper: Limoki's low-poly pirate (her mesh, uvs, paint and skin weights; credited in README Thanks
    // and THIRD_PARTY_NOTICES) on OUR OWN skeleton with OUR OWN moves, so nothing of Prime 1 ships (owner 2026-12-05
    // "make our own rig that is remarkably similar to the prime 1 pirate rig similarly to how we made dark
    // samus corruption look like echoes corruption animation without the echoes disc"; and the stand-in never wears
    // Weavel's moves: every move is built here).
    //  - The skeleton (Rig): each joint sits where her mesh bends (the seam between two of her weight groups, or a piece's
    //    end cap), not at the Prime rig's numbers; our own names; our own blade tip, gun muzzle and aim points. Tools
    //    -trooperstandin writes recipes/standin/Trooper (body.bin with no clips, body.cfg, body.gx.json, her PNGs) and
    //    checks no joint sits at a Retro CINF position.
    //  - The moves (Moves, TrooperStandin.Moves.cs): DarkSamusFloat's method. Static pose numbers (each measured bone's
    //    turn in whole degrees, the pelvis offset and each foot's ball spot and knee bend in whole cm, at 4-5 key times)
    //    measured once from the Prime 1 pirate's clips in the owner's private reference pack (never in git), and our own
    //    motion between them: Catmull-Rom curves through the keys (wrapping for a loop), the legs reaching their ball
    //    spots by two-bone IK (her leg proportions aren't Prime's), the whole clip set on the measured floor. Built at
    //    load (Make), never fitted per frame.
    // Seats: MatchTrooperStandin (App) draws it for every Trooper seat without an imported body: each trooper look's 1st
    // seat in that look's colours (Repaint), copies and teams on her red paint with LookAlikes' seat tints (GxShader trs /
    // trg, as on an imported trooper). Her first-person arm cannon is her own gun forearm (BodyArmCannon: forearm.R down,
    // muzzle), as the imported Troopers' and Dark Samus's are theirs; the morph ball and Scout Drone stay as they are.
    public static partial class TrooperStandin
    {
        // body.cfg's "game": this body, for BodyClips and NativeBody (drawn at the Trooper's size)
        public const string Game = "standin-trooper";
        public const string Prefix = "trooper:";
        const int Fps = 30;

        public readonly record struct Joint(string Name, string Parent, Vector3 Bind, bool Measured);

        static Joint J(string name, string parent, float x, float y, float z, bool measured) => new(name, parent, new Vector3(x, y, z), measured);

        // y up, +z forward, +x the character's left (MPHGUN1's body space); parents before children. Measured: the bone
        // has a turn in the pose tables (the rest ride their parent: aim points, blade tip, muzzle)
        public static readonly Joint[] Rig =
        {
            J("pelvis", "", 0f, 1.94f, -0.063f, true),
            J("waist", "pelvis", 0f, 1.98f, -0.066f, true),
            J("chest", "waist", 0f, 2.134f, -0.085f, true),
            J("neck", "chest", 0f, 2.686f, 0.166f, true),
            J("head", "neck", 0f, 2.939f, 0.569f, true),
            J("aim_chest", "chest", 0f, 2.864f, -0.141f, false),
            J("aim_head", "head", 0f, 3.172f, 0.751f, false),
            J("clavicle.L", "chest", 0.13f, 2.739f, -0.107f, true),
            J("upperarm.L", "clavicle.L", 0.419f, 2.738f, -0.124f, true),
            J("forearm.L", "upperarm.L", 0.882f, 2.737f, -0.162f, true),
            J("hand.L", "forearm.L", 1.656f, 2.787f, 0.019f, true),
            J("blade_tip", "hand.L", 2.902f, 2.732f, 1.148f, false),
            J("clavicle.R", "chest", -0.13f, 2.739f, -0.107f, true),
            J("upperarm.R", "clavicle.R", -0.419f, 2.738f, -0.124f, true),
            J("forearm.R", "upperarm.R", -0.882f, 2.737f, -0.162f, true),
            J("cannon.R", "forearm.R", -1.651f, 2.734f, 0.017f, true),
            J("muzzle", "cannon.R", -2.172f, 2.713f, 0.015f, false),
            J("thigh.L", "pelvis", 0.235f, 1.94f, -0.063f, true),
            J("shin.L", "thigh.L", 0.232f, 0.968f, 0.143f, true),
            J("foot.L", "shin.L", 0.219f, 0.515f, -0.017f, true),
            J("toe.L", "foot.L", 0.239f, 0.062f, 0.42f, true),
            J("thigh.R", "pelvis", -0.235f, 1.94f, -0.063f, true),
            J("shin.R", "thigh.R", -0.232f, 0.968f, 0.143f, true),
            J("foot.R", "shin.R", -0.219f, 0.515f, -0.017f, true),
            J("toe.R", "foot.R", -0.239f, 0.062f, 0.42f, true),
        };

        public static int Index(string name) => Array.FindIndex(Rig, j => j.Name == name);
        public static int ParentOf(int i) => Rig[i].Parent.Length == 0 ? -1 : Index(Rig[i].Parent);

        // one move: its name (Prefix + name is the clip), loop or one-shot, length (s), the floor its lowest point sits on
        // at the keys (cm), its own travel across the floor (model units per second, the walks; 0 = none) and its keys
        public sealed record Move(string Name, bool Loop, float Duration, int Floor, float Speed, Key[] Keys);

        // a key: its time (s) and its numbers (whole cm and degrees): pelvis offset from its bind spot (x y z), each
        // measured bone's model-space turn (yaw pitch roll: R = Ry Rx Rz, rest = none) in Rig order, then per leg (L, R)
        // its ball spot (model space, x y z) and its knee's bend direction (x y z, x100)
        public sealed record Key(float T, short[] V);

        static Key K(float t, params short[] v) => new(t, v);

        // ---- the clip map ----

#pragma warning disable CA2255 // registers the stand-in's map with BodyClips before any body loads; no other caller needed
        [ModuleInitializer]
        internal static void Init() => BodyClips.Register(For);
#pragma warning restore CA2255

        static readonly object _lock = new();

        static BodyClips? For(NativeBody body)
        {
            if (body.Game != Game || body.Bone("blade_tip") < 0 || body.Bone("muzzle") < 0) return null;
            lock (_lock)
            {
                if (body.Clip(Prefix + "ready") == null) Make(body);
            }
            return Map();
        }

        static BodyClips Map()
        {
            string C(string n) => Prefix + n;
            var m = new BodyClips { Idle = C("ready"), WallIn = C("wall_in"), WallLoop = C("wall_hang"), WallOut = C("wall_out") };
            foreach (PlayerAnimation a in new[] { PlayerAnimation.Idle, PlayerAnimation.Spawn, PlayerAnimation.Flourish, PlayerAnimation.Turn,
                PlayerAnimation.Charge, PlayerAnimation.Shoot, PlayerAnimation.ChargeShoot, PlayerAnimation.Unmorph, PlayerAnimation.Morph })
            {
                m.Set(a, C("ready"), true);
            }
            m.Set(PlayerAnimation.WalkForward, C("run"), true);
            m.Set(PlayerAnimation.WalkBackward, C("backward"), true);
            m.Set(PlayerAnimation.WalkLeft, C("strafe_left"), true);
            m.Set(PlayerAnimation.WalkRight, C("strafe_right"), true);
            foreach (PlayerAnimation j in new[] { PlayerAnimation.JumpNeutral, PlayerAnimation.JumpBack, PlayerAnimation.JumpForward,
                PlayerAnimation.JumpLeft, PlayerAnimation.JumpRight })
            {
                m.Set(j, C("jump_air"), true);
            }
            foreach (PlayerAnimation l in new[] { PlayerAnimation.LandNeutral, PlayerAnimation.LandLeft, PlayerAnimation.LandRight })
            {
                m.Set(l, C("land"), false);
            }
            m.Set(PlayerAnimation.DamageFront, C("hit_front"), false);
            m.Set(PlayerAnimation.DamageBack, C("hit_back"), false);
            m.Set(PlayerAnimation.DamageLeft, C("hit_left"), false);
            m.Set(PlayerAnimation.DamageRight, C("hit_right"), false);
            // upper body over the legs from the waist: gun up and firing, the charge held, a flinch when hit
            m.TorsoRoot = "waist";
            m.AimBone = "waist";
            m.WallPin = ("upperarm.L", "forearm.L", "hand.L");   // the blade arm, hooked in above
            m.ShotKicks = true;
            m.SetTorso(PlayerAnimation.Shoot, C("shoot"), false);
            m.SetTorso(PlayerAnimation.ChargeShoot, C("shoot"), false); // (one kick)
            m.SetTorso(PlayerAnimation.Charge, C("gun_hold"), true);
            m.TorsoStill.Add(PlayerAnimation.Charge); // (the gun up, not firing)
            m.TorsoEnd[PlayerAnimation.ChargeShoot] = BodyClips.TapShot;
            m.SetTorso(PlayerAnimation.DamageFront, C("flinch_1"), false);
            m.SetTorso(PlayerAnimation.DamageBack, C("flinch_2"), false);
            m.SetTorso(PlayerAnimation.DamageLeft, C("flinch_1"), false);
            m.SetTorso(PlayerAnimation.DamageRight, C("flinch_2"), false);
            // the DEATH look's RAGDOLL: a bone for each of the DS rig's drivers
            m.Ragdoll = new[]
            {
                ("pelvis", "Pelvis"), ("waist", "Spine_1"), ("chest", "Spine_2"), ("head", "Head_1"),
                ("upperarm.L", "L_shoulder"), ("forearm.L", "L_elbow"), ("hand.L", "L_wrist"),
                ("upperarm.R", "R_shoulder"), ("forearm.R", "R_elbow"), ("cannon.R", "R_wrist"),
                ("thigh.L", "L_hip"), ("shin.L", "L_knee"), ("foot.L", "L_ankle"),
                ("thigh.R", "R_hip"), ("shin.R", "R_knee"), ("foot.R", "R_ankle"),
            };
            return m;
        }

        // ---- her files, shipped in this library ----

        // recipes/standin/Trooper, embedded (MphRecomp.Core.csproj): the body as Tools -trooperstandin emit wrote it
        static readonly string[] Files = { "body.bin", "body.cfg", "body.gx.json", "Body.png", "Glow.png" };
        static readonly object _folderLock = new();
        static string? _folder;
        public static string? LastMessage { get; private set; }

        // the folder the app loads her from (NativeBody.Load and the body's PNGs read files): the embedded files written
        // once under root (a cache folder), named by their hash so an update gets a fresh copy; null when they're missing
        public static string? Folder(string root)
        {
            lock (_folderLock)
            {
                if (_folder != null) return _folder;
                _folder = ExtractShipped(root, "Trooper", "Trooper", Files, out string? message);
                LastMessage = message;
                return _folder;
            }
        }

        // a shipped body's embedded files (recipes/standin/<recipe>/) written once under root/standin/<cache>-<hash>, an
        // older version's copy deleted; null (and why) when one is missing. Also Limoki's arm cannon (TrooperStandinArm)
        internal static string? ExtractShipped(string root, string recipe, string cache, string[] files, out string? message)
        {
            message = null;
            try
            {
                System.Reflection.Assembly asm = typeof(TrooperStandin).Assembly;
                string[] names = asm.GetManifestResourceNames();
                var data = new byte[files.Length][];
                using var sha = System.Security.Cryptography.SHA1.Create();
                for (int i = 0; i < files.Length; i++)
                {
                    string want = "recipes/standin/" + recipe + "/" + files[i];
                    string? res = Array.Find(names, n => n.Replace('\\', '/') == want);
                    if (res == null)
                    {
                        message = $"{want} isn't in the app";
                        return null;
                    }
                    using System.IO.Stream st = asm.GetManifestResourceStream(res)!;
                    using var ms = new System.IO.MemoryStream();
                    st.CopyTo(ms);
                    data[i] = ms.ToArray();
                    sha.TransformBlock(data[i], 0, data[i].Length, null, 0);
                }
                sha.TransformFinalBlock(Array.Empty<byte>(), 0, 0);
                string dir = System.IO.Path.Combine(root, "standin", cache + "-" + Convert.ToHexString(sha.Hash!)[..8].ToLowerInvariant());
                string done = System.IO.Path.Combine(dir, ".done");
                if (!System.IO.File.Exists(done))
                {
                    System.IO.Directory.CreateDirectory(dir);
                    for (int i = 0; i < files.Length; i++) System.IO.File.WriteAllBytes(System.IO.Path.Combine(dir, files[i]), data[i]);
                    System.IO.File.WriteAllText(done, "");
                    // (an older version's copy goes)
                    foreach (string old in System.IO.Directory.GetDirectories(System.IO.Path.GetDirectoryName(dir)!, cache + "-*"))
                    {
                        if (old != dir) try { System.IO.Directory.Delete(old, true); } catch (System.IO.IOException) { }
                    }
                }
                return dir;
            }
            catch (Exception ex)
            {
                message = ex.Message;
                return null;
            }
        }

        // the four trooper looks' bodies: Plasma wears her paint as she made it (red); Power, Ice and Wave take their look's
        // colours (LookAlikes' trooper schemes: plates on her paint, lights on her glow) on her red only, at the same
        // brightness, her greys and black kept. A copy or team seat draws on the red one, tinted (GxShader trs / trg)
        public static readonly LookAlikes.Look[] Looks = { LookAlikes.Look.PowerTrooper, LookAlikes.Look.IceTrooper, LookAlikes.Look.WaveTrooper, LookAlikes.Look.PlasmaTrooper };
        public static bool IsLook(LookAlikes.Look look) => Array.IndexOf(Looks, look) >= 0;

        // her own skins, one per look (Looks' order), picked on any device as LOW-POLY DARK SAMUS is (owner 2026-12-05
        // "make it so it can be picked like limokis low poly dark samus even if you have the import"): listed after
        // the trooper skins (Characters.Skins), never imported, so every device draws her. "MP1...Trooper" so Trooper.Claims
        // takes them on older clients too (they draw the Power look-alike)
        public static readonly string[] Skins = { "MP1LowPolyPowerTrooper", "MP1LowPolyIceTrooper", "MP1LowPolyWaveTrooper", "MP1LowPolyPlasmaTrooper" };

        // a stand-in skin's look, else None
        public static LookAlikes.Look LookOfSkin(string? skin)
        {
            if (skin == null) return LookAlikes.Look.None;
            for (int i = 0; i < Skins.Length; i++) if (Skins[i].Equals(skin, StringComparison.OrdinalIgnoreCase)) return Looks[i];
            return LookAlikes.Look.None;
        }

        public static bool IsSkin(string? skin) => LookOfSkin(skin) != LookAlikes.Look.None;

        // in her pictures' names (CharacterPictures): a new framing draws them again
        public const string PictureStamp = "lowpoly2"; // (2: her corrected glow, 2026-12-18)

        // a texture's pixels (RGBA bytes, as the app uploads them) for a look; the same array when it keeps her paint
        public static int[] Repaint(LookAlikes.Look look, string texture, int[] px)
        {
            if (look == LookAlikes.Look.PlasmaTrooper || !IsLook(look)) return px;
            var (plates, lights) = LookAlikes.TrooperColours(look);
            var c = texture.Equals("Glow", StringComparison.OrdinalIgnoreCase) ? lights : plates;
            float cm = MathF.Max(c.R, MathF.Max(c.G, c.B));
            var o = new int[px.Length];
            for (int i = 0; i < px.Length; i++)
            {
                int v = px[i];
                float r = (v & 0xFF) / 255f, g = ((v >> 8) & 0xFF) / 255f, b = ((v >> 16) & 0xFF) / 255f;
                float l = MathF.Max(r, MathF.Max(g, b)), s = l > 0 ? (l - MathF.Min(r, MathF.Min(g, b))) / l : 0;
                // her red: saturated and red-hued (her greys and black stay)
                float k = Smooth(0.25f, 0.45f, s) * Smooth(0.03f, 0.08f, l) * (r >= g && r >= b ? 1 : 0);
                if (k <= 0)
                {
                    o[i] = v;
                    continue;
                }
                float nr = r + (c.R / cm * l - r) * k, ng = g + (c.G / cm * l - g) * k, nb = b + (c.B / cm * l - b) * k;
                o[i] = (int)((uint)v & 0xFF000000u) | B8(nr) | B8(ng) << 8 | B8(nb) << 16;
            }
            return o;
            static int B8(float x) => Math.Clamp((int)MathF.Round(x * 255), 0, 255);
            static float Smooth(float a, float b, float x) { float t = Math.Clamp((x - a) / (b - a), 0, 1); return t * t * (3 - 2 * t); }
        }

        // ---- the moves, built at load ----

        // every move into the body's clips (Prefix + name) and the walks' speeds
        public static void Make(NativeBody body)
        {
            HdGun g = body.Data;
            if (g.KeyStride != 7 || g.BoneCount != Rig.Length) throw new InvalidOperationException($"trooper stand-in: {g.BoneCount} bones, the rig has {Rig.Length}");
            for (int i = 0; i < Rig.Length; i++)
            {
                if (g.Names[i] != Rig[i].Name) throw new InvalidOperationException($"trooper stand-in: bone {i} is {g.Names[i]}, the rig's {Rig[i].Name}");
            }
            foreach (Move mv in Moves)
            {
                g.Anims[Prefix + mv.Name] = Build(g, mv);
                if (mv.Speed > 0) body.Speeds[Prefix + mv.Name] = mv.Speed;
            }
        }

        // one frame: each bone's model-space turn and its model position
        public sealed class Pose
        {
            public readonly Quaternion[] R = new Quaternion[Rig.Length];
            public readonly Vector3[] P = new Vector3[Rig.Length];
        }

        public static HdGun.Anim Build(HdGun g, Move mv)
        {
            List<Pose> frames = Frames(mv);
            // the clip set on its measured floor: its skinned lowest point averaged over the keys
            double sum = 0;
            foreach (Key k in mv.Keys) sum += Lowest(g, frames[Math.Min(FrameOf(k.T), frames.Count - 1)]);
            float dy = mv.Floor / 100f - (float)(sum / mv.Keys.Length);
            int n = Rig.Length;
            int keys = frames.Count + (mv.Loop ? 1 : 0);   // a loop ends on its first frame again
            var data = new float[keys * n * 7];
            for (int f = 0; f < keys; f++)
            {
                Pose p = frames[f % frames.Count];
                for (int i = 0; i < n; i++)
                {
                    int parent = ParentOf(i);
                    Quaternion q = parent < 0 ? p.R[i] : Quaternion.Invert(p.R[parent]) * p.R[i];
                    q.Normalize();
                    Vector3 t = parent < 0 ? p.P[i] + new Vector3(0, dy, 0) : Rig[i].Bind - Rig[parent].Bind;
                    int o = (f * n + i) * 7;
                    data[o] = q.X; data[o + 1] = q.Y; data[o + 2] = q.Z; data[o + 3] = q.W;
                    data[o + 4] = t.X; data[o + 5] = t.Y; data[o + 6] = t.Z;
                }
            }
            const float tick = 1f / Fps;
            return new HdGun.Anim { Name = Prefix + mv.Name, Keys = keys, Tick = tick, Duration = (keys - 1) * tick, Frames = data };
        }

        static int FrameOf(float t) => (int)Math.Round(t * (double)Fps, MidpointRounding.ToEven);

        // the move's frames (before the floor): turns through the keys, then the legs onto their ball spots
        public static List<Pose> Frames(Move mv)
        {
            int n = Rig.Length, m = mv.Keys.Length;
            int nf = (int)Math.Round(mv.Duration * (double)Fps, MidpointRounding.ToEven) + (mv.Loop ? 0 : 1);
            var measured = new List<int>();
            for (int i = 0; i < n; i++) if (Rig[i].Measured) measured.Add(i);
            int legsAt = 3 + 3 * measured.Count;
            // per key: each measured bone's turn (w >= 0), the pelvis offset, the legs' targets (m)
            var kq = new Vector4[m, n];
            var kp = new Vector3[m];
            var kl = new Vector3[m, 4];   // ball L, knee L, ball R, knee R
            for (int k = 0; k < m; k++)
            {
                short[] v = mv.Keys[k].V;
                kp[k] = new Vector3(v[0], v[1], v[2]) / 100f;
                for (int b = 0; b < measured.Count; b++)
                {
                    Quaternion q = Euler(v[3 + 3 * b], v[4 + 3 * b], v[5 + 3 * b]);
                    if (q.W < 0) q = new Quaternion(-q.X, -q.Y, -q.Z, -q.W);
                    kq[k, measured[b]] = new Vector4(q.X, q.Y, q.Z, q.W);
                }
                for (int s = 0; s < 4; s++) kl[k, s] = new Vector3(v[legsAt + 3 * s], v[legsAt + 3 * s + 1], v[legsAt + 3 * s + 2]) / 100f;
            }
            var frames = new List<Pose>(nf);
            var idx = new int[4];
            for (int f = 0; f < nf; f++)
            {
                double t = f / (double)Fps;
                float u;
                if (mv.Loop)
                {
                    int i = 0;
                    for (int k = 0; k < m; k++) if (mv.Keys[k].T <= t + 1e-9) i = k;
                    float next = i + 1 < m ? mv.Keys[i + 1].T : mv.Keys[0].T + mv.Duration;
                    u = (float)((t - mv.Keys[i].T) / (next - mv.Keys[i].T));
                    idx[0] = (i - 1 + m) % m; idx[1] = i; idx[2] = (i + 1) % m; idx[3] = (i + 2) % m;
                }
                else
                {
                    int i;
                    if (t <= mv.Keys[0].T) { i = 0; u = 0; }
                    else if (t >= mv.Keys[m - 1].T) { i = m - 2; u = 1; }
                    else
                    {
                        i = 0;
                        for (int k = 0; k < m - 1; k++) if (mv.Keys[k].T <= t + 1e-9) i = k;
                        u = (float)((t - mv.Keys[i].T) / (mv.Keys[i + 1].T - mv.Keys[i].T));
                    }
                    idx[0] = Math.Max(i - 1, 0); idx[1] = i; idx[2] = i + 1; idx[3] = Math.Min(i + 2, m - 1);
                }
                var R = new Quaternion[n];
                for (int b = 0; b < n; b++)
                {
                    if (!Rig[b].Measured)
                    {
                        int parent = ParentOf(b);
                        R[b] = parent >= 0 ? R[parent] : Quaternion.Identity;   // points ride their bone
                        continue;
                    }
                    // aligned to the one before (the shorter way round), through the four keys
                    var qs = new Vector4[4];
                    qs[0] = kq[idx[0], b];
                    for (int c = 1; c < 4; c++)
                    {
                        Vector4 q = kq[idx[c], b];
                        qs[c] = Vector4.Dot(q, qs[c - 1]) >= 0 ? q : -q;
                    }
                    Vector4 r = Catmull(qs[0], qs[1], qs[2], qs[3], u);
                    r.Normalize();
                    R[b] = new Quaternion(r.X, r.Y, r.Z, r.W);
                }
                Vector3 pv = Catmull(kp[idx[0]], kp[idx[1]], kp[idx[2]], kp[idx[3]], u);
                var legs = new Vector3[4];
                for (int s = 0; s < 4; s++) legs[s] = Catmull(kl[idx[0], s], kl[idx[1], s], kl[idx[2], s], kl[idx[3], s], u);
                frames.Add(Posed(R, pv, legs));
            }
            return frames;
        }

        // the turns placed down the hierarchy, each leg reaching its ball spot (two-bone IK, the knee along its bend)
        static Pose Posed(Quaternion[] R, Vector3 pv, Vector3[] legs)
        {
            for (int side = 0; side < 2; side++)
            {
                string sd = side == 0 ? "L" : "R";
                int th = Index("thigh." + sd), sh = Index("shin." + sd), ft = Index("foot." + sd), to = Index("toe." + sd);
                Vector3[] at = Places(R, pv);
                Vector3 H = at[th];
                Vector3 ball = legs[2 * side], pole = legs[2 * side + 1];
                Vector3 A = ball - Vector3.Transform(Rig[to].Bind - Rig[ft].Bind, R[ft]);
                float a = (Rig[sh].Bind - Rig[th].Bind).Length, b = (Rig[ft].Bind - Rig[sh].Bind).Length;
                Vector3 dvec = A - H;
                float dl = dvec.Length;
                Vector3 dir = dvec / dl;
                float dc = Math.Clamp(dl, Math.Abs(a - b) + 1e-4f, a + b - 1e-4f);
                float along = (a * a - b * b + dc * dc) / (2 * dc), h = MathF.Sqrt(Math.Max(0, a * a - along * along));
                Vector3 pd = pole - Vector3.Dot(pole, dir) * dir;
                pd = pd.Length > 1e-6f ? pd.Normalized() : Vector3.UnitZ;
                Vector3 K = H + dir * along + pd * h;
                R[th] = Onto(Vector3.Transform(Rig[sh].Bind - Rig[th].Bind, R[th]), K - H) * R[th];
                R[sh] = Onto(Vector3.Transform(Rig[ft].Bind - Rig[sh].Bind, R[sh]), H + dir * dc - K) * R[sh];
            }
            var p = new Pose();
            Array.Copy(R, p.R, R.Length);
            Vector3[] P = Places(R, pv);
            Array.Copy(P, p.P, P.Length);
            return p;
        }

        // each bone's model position: the pelvis at its bind spot + offset, the rest down from their parents
        static Vector3[] Places(Quaternion[] R, Vector3 pv)
        {
            var P = new Vector3[Rig.Length];
            for (int i = 0; i < Rig.Length; i++)
            {
                int parent = ParentOf(i);
                P[i] = parent < 0 ? Rig[i].Bind + pv : P[parent] + Vector3.Transform(Rig[i].Bind - Rig[parent].Bind, R[parent]);
            }
            return P;
        }

        // the skinned mesh's lowest point in a pose (her corners, bind space, translation-only binds)
        static float Lowest(HdGun g, Pose p)
        {
            float low = Single.MaxValue;
            foreach (HdGun.Material mat in g.Materials)
            {
                for (int v = 0; v < mat.VertexCount; v++)
                {
                    int o = v * HdGun.FloatsPerVertex;
                    var pos = new Vector3(mat.Vertices[o], mat.Vertices[o + 1], mat.Vertices[o + 2]);
                    float y = 0;
                    for (int k = 0; k < 4; k++)
                    {
                        float w = mat.Vertices[o + 15 + k];
                        if (w <= 0) continue;
                        int bone = mat.Palette[(int)mat.Vertices[o + 11 + k]];
                        y += w * (Vector3.Transform(pos - g.Bind[bone], p.R[bone]).Y + p.P[bone].Y);
                    }
                    low = Math.Min(low, y);
                }
            }
            return low;
        }

        // R = Ry(yaw) Rx(pitch) Rz(roll), whole degrees
        static Quaternion Euler(int yaw, int pitch, int roll) =>
            Quaternion.FromAxisAngle(Vector3.UnitY, MathHelper.DegreesToRadians(yaw))
            * Quaternion.FromAxisAngle(Vector3.UnitX, MathHelper.DegreesToRadians(pitch))
            * Quaternion.FromAxisAngle(Vector3.UnitZ, MathHelper.DegreesToRadians(roll));

        // the shortest turn taking direction u onto v
        static Quaternion Onto(Vector3 u, Vector3 v)
        {
            u.Normalize(); v.Normalize();
            Vector3 c = Vector3.Cross(u, v);
            float s = c.Length;
            if (s < 1e-9f) return Quaternion.Identity;
            return Quaternion.FromAxisAngle(c / s, MathF.Atan2(s, Vector3.Dot(u, v)));
        }

        static Vector4 Catmull(Vector4 p0, Vector4 p1, Vector4 p2, Vector4 p3, float f) =>
            0.5f * (2 * p1 + (-p0 + p2) * f + (2 * p0 - 5 * p1 + 4 * p2 - p3) * (f * f) + (-p0 + 3 * p1 - 3 * p2 + p3) * (f * f * f));

        static Vector3 Catmull(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, float f) =>
            0.5f * (2 * p1 + (-p0 + p2) * f + (2 * p0 - 5 * p1 + 4 * p2 - p3) * (f * f) + (-p0 + 3 * p1 - 3 * p2 + p3) * (f * f * f));
    }
}
