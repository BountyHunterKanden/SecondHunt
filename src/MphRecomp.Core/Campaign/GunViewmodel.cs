using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using MphRead;
using MphRead.Entities;
using OpenTK.Mathematics;

namespace MphRecomp.Campaign
{
    // A Metroid Prime first-person arm cannon (exported from the owner's own disc by gun_export.py: skeleton, skinned
    // per-material vertices in GxShader's layout, every animation sampled per key -- already in MPH's gun space:
    // X left, Y up, Z forward) driven by MPH's own gun state, to be drawn in place of the game's SamusGun.
    public sealed class HdGun
    {
        public sealed class Material
        {
            public int[] Palette = Array.Empty<int>();   // palette slot -> bone index
            public float[] Vertices = Array.Empty<float>(); // 19 floats per vertex (see GxShader / gun_export.py)
            public int VertexCount;
        }

        public sealed class Anim
        {
            public string Name = "";
            public float Duration, Tick;
            public int Keys;
            public float[] Frames = Array.Empty<float>(); // [key][bone] quat xyzw + translation xyz
        }

        public int BoneCount;
        public int[] Parent = Array.Empty<int>();
        public Vector3[] Bind = Array.Empty<Vector3>();
        // model space -> bone space at bind (row vectors). MPHGUN1: a translation (Retro binds carry no rotation);
        // MPHGUN2 (Beyond): the full inverse bind matrix, rotations and all
        public Matrix4[] InvBind = Array.Empty<Matrix4>();
        // floats per bone per key: 7 = quat + translation (MPHGUN1), 10 = + scale xyz (MPHGUN2)
        public int KeyStride = 7;
        // Retro's own V over textures stored upside down (GunWriter's guns, MPHGUN1): the draw samples (u, 1 - v), as
        // CampaignRetroBody.FlipV does for the bodies. Beyond's guns (MPHGUN2) are written turned already (Gun4Builder)
        public bool RetroV;

        // every material's vertices back to back as the gun's draw uploads them, V turned where RetroV says so
        public float[] DrawVertices()
        {
            var all = new float[Materials.Sum(m => m.Vertices.Length)];
            int at = 0;
            foreach (Material m in Materials)
            {
                Array.Copy(m.Vertices, 0, all, at, m.Vertices.Length);
                at += m.Vertices.Length;
            }
            if (RetroV) for (int i = 7; i < all.Length; i += FloatsPerVertex) all[i] = 1 - all[i];
            return all;
        }
        // gun.cfg "root <16 floats>": model space -> the Prime-1-shaped gun space the placement expects (row vectors);
        // "muzzle x y z": where the muzzle sits at rest in that space, for guns with no LBEAM bone
        public Matrix4 Root = Matrix4.Identity;
        public Vector3? Muzzle;
        public string[] Names = Array.Empty<string>();
        public Material[] Materials = Array.Empty<Material>();
        public readonly Dictionary<string, Anim> Anims = new();
        public int[] Order = Array.Empty<int>(); // parents before children
        // gun.cfg next to gun.bin: "lights <material ...>" (the materials that take MPH's per-weapon light colour) and
        // "scale <s>" (the Prime gun's size in MPH's gun space; muzzles are aligned regardless)
        public int[] LightMaterials = Array.Empty<int>();
        public float Scale = 0.6f;
        // "glow <unit>": a gun whose lights share their materials with the plating (Beyond's: an incandescence map added
        // in its own TEV stage) -- only what that texture unit reads takes the colour, in every material that has it
        public int GlowUnit = -1;
        // "updown hold": MPH's raise/lower state (unmorphing, the idle lowering) holds the pose the gun was in, for a gun
        // with no raise of its own (Sylux's coil: its switch-in clip is a strike recovery, owner 2026-10-17)
        public bool UpDownHold;

        // how a material takes MPH's light colour: 0 not at all, 1 the whole material, 2 only texture unit GlowUnit
        public float TintMode(int material, bool hasGlowLayer)
        {
            if (Array.IndexOf(LightMaterials, material) >= 0) return 1;
            return GlowUnit >= 0 && hasGlowLayer ? 2 : 0;
        }

        // What the game itself does with this gun, read from the user's disc at import (GunImporter's extra gun.cfg lines
        // and motion.bin): which clip each gun action plays, the arm-motion rig the gun hangs on, the blend between clips
        // and the gun's place in front of the camera. Null for a gun imported before 2026-12-24 (or from a game whose
        // rules aren't imported yet): GunViewmodel then keeps its older MPH-state mapping. PrimeGunDriver runs these.
        public sealed class PrimeRules
        {
            public string Game = "";
            public readonly Dictionary<string, string[]> Clips = new();   // action -> its clip(s) in Anims, played in order
            public string[] Wander = Array.Empty<string>();             // arm-motion clips (in Motion.Anims)
            public string Idle = "", Base = "";
            public readonly List<(string Rig, int Type, int Set, string Clip, bool Loop)> Fidgets = new();
            public string GunFidgetEnd = "";                             // the gun's way back from a fidget broken off
            // a change that has clips of its own: from -> these in order -> to
            public readonly Dictionary<(string Rig, string From, string To), string[]> Via = new();
            public readonly Dictionary<string, (int Kind, float Seconds)> Blend = new();   // rig -> its default change
            public readonly Dictionary<(string Rig, string From, string To), (int Kind, float Seconds)> BlendPairs = new();
            public readonly Dictionary<(string Rig, string To), (int Kind, float Seconds)> BlendTo = new();
            // Retro units and axes (X right, Y forward, Z up), as the disc's tweaks give them
            public Vector3 GunPos;
            public float HolsterTime, NotFiringTime, HolsterAngle, Extend, Fov;
            public bool HasPlacement, HasFov;
            public HdGun? Motion;
            // Samus's left arm for the fidgets that show it (arm.bin / arm.cfg, Import LeftArmImporter; PrimeLeftArm plays
            // it) and its way back from one broken off. Null for a gun imported before it was: those fidgets are passed over
            public HdGun? LeftArm;
            public string ArmFidgetEnd = "";

            public static readonly string[] Actions =
            {
                "base", "shoot", "chargeUp", "chargeLoop", "chargeShoot", "fromMissile", "toMissile", "missileShoot", "missileReload",
            };
            // Echoes' gun also has: the first missile out of a closed gun, and the way back up from the lowered gun
            public static readonly string[] EchoesActions = { "missileFirstShoot", "fromHolster" };
            // Corruption's gun: the lowering and the way back up are actions of their own
            public static readonly string[] CorruptionActions = { "missileFirstShoot", "fromHolster", "toHolster" };

            // the blend from one clip of a rig to another: seconds, 0 for a cut
            public float BlendTime(string rig, string from, string to) => BlendTime(rig, from, to, out _);

            // held: the clip being left stands still during the blend (Ancs.HeldBlend), else both keep playing
            public float BlendTime(string rig, string from, string to, out bool held)
            {
                held = false;
                // the game's order: the listed pair, else the clip's own way in, else the rig's default
                if (!BlendPairs.TryGetValue((rig, from, to), out (int Kind, float Seconds) b) && !BlendTo.TryGetValue((rig, to), out b)
                    && !Blend.TryGetValue(rig, out b)) return 0;
                held = b.Kind == (int)Import.Retro.Ancs.HeldBlend;
                return held || b.Kind is 1 or 2 ? MathF.Max(b.Seconds, 0) : 0;
            }
        }

        public PrimeRules? Prime;

        public const int FloatsPerVertex = 19;

        public int BoneIndex(string name) => Array.IndexOf(Names, name);

        // how wide the barrel's end is (half of it, in the model's own units): the furthest any of its points within 0.05 of
        // the muzzle, or past it, stands from the barrel's middle line; 0 with no muzzle bone
        float _muzzleRadius = -1;
        public float MuzzleRadius
        {
            get
            {
                if (_muzzleRadius >= 0) return _muzzleRadius;
                int muzzle = BoneIndex("LBEAM");
                float far = 0;
                if (muzzle >= 0)
                {
                    Vector3 at = Bind[muzzle];
                    foreach (Material m in Materials)
                        for (int i = 0; i + 2 < m.Vertices.Length; i += FloatsPerVertex)
                            if (m.Vertices[i + 2] > at.Z - 0.05f) far = MathF.Max(far, new Vector2(m.Vertices[i] - at.X, m.Vertices[i + 1] - at.Y).Length);
                }
                return _muzzleRadius = far;
            }
        }

        public static HdGun Load(string path) => Load(path, cfg: true);

        static HdGun Load(string path, bool cfg)
        {
            using var r = new BinaryReader(File.OpenRead(path));
            string magic = Encoding.ASCII.GetString(r.ReadBytes(8));
            if (magic != "MPHGUN1\0" && magic != "MPHGUN2\0")
            {
                throw new InvalidDataException($"{path}: not a gun.bin");
            }
            bool v2 = magic == "MPHGUN2\0";
            var g = new HdGun { KeyStride = v2 ? 10 : 7, RetroV = !v2 };
            string Str() => Encoding.Latin1.GetString(r.ReadBytes(r.ReadByte()));
            g.BoneCount = r.ReadInt32();
            g.Parent = new int[g.BoneCount]; g.Bind = new Vector3[g.BoneCount]; g.Names = new string[g.BoneCount];
            g.InvBind = new Matrix4[g.BoneCount];
            for (int i = 0; i < g.BoneCount; i++)
            {
                g.Parent[i] = r.ReadInt32();
                if (v2)
                {
                    var f = new float[16];
                    for (int k = 0; k < 16; k++) f[k] = r.ReadSingle();
                    g.InvBind[i] = new Matrix4(f[0], f[1], f[2], f[3], f[4], f[5], f[6], f[7], f[8], f[9], f[10], f[11], f[12], f[13], f[14], f[15]);
                    g.Bind[i] = g.InvBind[i].Inverted().ExtractTranslation();
                }
                else
                {
                    g.Bind[i] = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
                    g.InvBind[i] = Matrix4.CreateTranslation(-g.Bind[i]);
                }
                g.Names[i] = Str();
            }
            g.Materials = new Material[r.ReadInt32()];
            for (int m = 0; m < g.Materials.Length; m++)
            {
                var mat = new Material { Palette = new int[r.ReadInt32()] };
                for (int k = 0; k < mat.Palette.Length; k++)
                {
                    mat.Palette[k] = r.ReadInt32();
                }
                mat.VertexCount = r.ReadInt32();
                mat.Vertices = new float[mat.VertexCount * FloatsPerVertex];
                for (int k = 0; k < mat.Vertices.Length; k++)
                {
                    mat.Vertices[k] = r.ReadSingle();
                }
                g.Materials[m] = mat;
            }
            int anims = r.ReadInt32();
            for (int a = 0; a < anims; a++)
            {
                var an = new Anim { Name = Str(), Duration = r.ReadSingle(), Tick = r.ReadSingle(), Keys = r.ReadInt32() };
                an.Frames = new float[an.Keys * g.BoneCount * g.KeyStride];
                for (int k = 0; k < an.Frames.Length; k++)
                {
                    an.Frames[k] = r.ReadSingle();
                }
                g.Anims[an.Name] = an;
            }
            var order = new List<int>();
            var done = new bool[g.BoneCount];
            void Visit(int b)
            {
                if (done[b]) return;
                if (g.Parent[b] >= 0) Visit(g.Parent[b]);
                done[b] = true; order.Add(b);
            }
            for (int b = 0; b < g.BoneCount; b++) Visit(b);
            g.Order = order.ToArray();
            string cfgPath = Path.Combine(Path.GetDirectoryName(path) ?? "", "gun.cfg");
            if (cfg && File.Exists(cfgPath))
            {
                var inv = System.Globalization.CultureInfo.InvariantCulture;
                var rules = new PrimeRules();
                string armCfg = Path.Combine(Path.GetDirectoryName(path) ?? "", "arm.cfg"), armPath = Path.ChangeExtension(armCfg, ".bin");
                bool arm = File.Exists(armCfg) && File.Exists(armPath);
                foreach (string line in arm ? File.ReadAllLines(cfgPath).Concat(File.ReadAllLines(armCfg)) : File.ReadAllLines(cfgPath))
                {
                    string[] t = line.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                    if (t.Length >= 2 && t[0] == "game") rules.Game = t[1];
                    else if (t.Length >= 3 && t[0] == "clip") rules.Clips[t[1]] = t[2..];
                    else if (t.Length >= 3 && t[0] == "motion" && t[1] == "wander") rules.Wander = t[2..];
                    else if (t.Length >= 3 && t[0] == "motion" && t[1] == "idle") rules.Idle = t[2];
                    else if (t.Length >= 3 && t[0] == "motion" && t[1] == "base") rules.Base = t[2];
                    else if (t.Length >= 5 && t[0] == "fidget") rules.Fidgets.Add((t[1], Int32.Parse(t[2], inv), Int32.Parse(t[3], inv), t[4], t.Length >= 6 && t[5] == "loop"));
                    else if (t.Length >= 3 && t[0] == "fidgetend" && t[1] == "gun") rules.GunFidgetEnd = t[2];
                    else if (t.Length >= 3 && t[0] == "fidgetend" && t[1] == "arm") rules.ArmFidgetEnd = t[2];
                    else if (t.Length >= 7 && t[0] == "blend")
                    {
                        rules.BlendPairs[(t[1], t[2], t[3])] = (Int32.Parse(t[4], inv), Single.Parse(t[5], inv));
                        rules.Via[(t[1], t[2], t[3])] = t[6..];
                    }
                    else if (t.Length == 4 && t[0] == "blend") rules.Blend[t[1]] = (Int32.Parse(t[2], inv), Single.Parse(t[3], inv));
                    else if (t.Length == 5 && t[0] == "blendto") rules.BlendTo[(t[1], t[2])] = (Int32.Parse(t[3], inv), Single.Parse(t[4], inv));
                    else if (t.Length == 6 && t[0] == "blend") rules.BlendPairs[(t[1], t[2], t[3])] = (Int32.Parse(t[4], inv), Single.Parse(t[5], inv));
                    else if (t.Length >= 4 && t[0] == "gunpos")
                    {
                        rules.GunPos = new Vector3(Single.Parse(t[1], inv), Single.Parse(t[2], inv), Single.Parse(t[3], inv));
                        rules.HasPlacement = true;
                    }
                    else if (t.Length >= 4 && t[0] == "holster")
                    {
                        rules.HolsterTime = Single.Parse(t[1], inv); rules.NotFiringTime = Single.Parse(t[2], inv); rules.HolsterAngle = Single.Parse(t[3], inv);
                    }
                    else if (t.Length >= 2 && t[0] == "extend") rules.Extend = Single.Parse(t[1], inv);
                    else if (t.Length >= 2 && t[0] == "fov")
                    {
                        rules.Fov = Single.Parse(t[1], inv); rules.HasFov = true;
                    }
                    if (t.Length >= 2 && t[0] == "lights")
                    {
                        g.LightMaterials = t[1..].Select(x => Int32.Parse(x)).ToArray();
                    }
                    else if (t.Length >= 2 && t[0] == "scale")
                    {
                        g.Scale = Single.Parse(t[1], System.Globalization.CultureInfo.InvariantCulture);
                    }
                    else if (t.Length >= 2 && t[0] == "updown" && t[1] == "hold")
                    {
                        g.UpDownHold = true;
                    }
                    else if (t.Length >= 2 && t[0] == "glow")
                    {
                        g.GlowUnit = Int32.Parse(t[1]);
                    }
                    else if (t.Length >= 17 && t[0] == "root")
                    {
                        float[] f = t[1..17].Select(x => Single.Parse(x, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
                        g.Root = new Matrix4(f[0], f[1], f[2], f[3], f[4], f[5], f[6], f[7], f[8], f[9], f[10], f[11], f[12], f[13], f[14], f[15]);
                    }
                    else if (t.Length >= 4 && t[0] == "muzzle")
                    {
                        float F(string x) => Single.Parse(x, System.Globalization.CultureInfo.InvariantCulture);
                        g.Muzzle = new Vector3(F(t[1]), F(t[2]), F(t[3]));
                    }
                }
                // the game's rules count only when all of them came through: every action's clip, the arm-motion rig with
                // its clips, the placement and the field of view
                string motionPath = Path.Combine(Path.GetDirectoryName(path) ?? "", "motion.bin");
                if (rules.Game.Length > 0 && rules.HasPlacement && rules.HasFov && File.Exists(motionPath)
                    && PrimeRules.Actions.All(a => rules.Clips.TryGetValue(a, out string[]? c) && c.All(g.Anims.ContainsKey))
                    && (rules.Game != "mp2" || PrimeRules.EchoesActions.All(a => rules.Clips.TryGetValue(a, out string[]? c) && c.All(g.Anims.ContainsKey)))
                    && (rules.Game != "mp3" || PrimeRules.CorruptionActions.All(a => rules.Clips.TryGetValue(a, out string[]? c) && c.All(g.Anims.ContainsKey))))
                {
                    HdGun motion = Load(motionPath, cfg: false);
                    if (rules.Game == "mp2") motion.SmoothSteps(EchoesStep);
                    if (motion.BoneIndex("GBSE_SDK") >= 0 && motion.Anims.ContainsKey(rules.Idle) && motion.Anims.ContainsKey(rules.Base)
                        && (rules.Game == "mp3" ? rules.Blend.ContainsKey("gun") : rules.Wander.Length > 0) && rules.Wander.All(motion.Anims.ContainsKey))
                    {
                        rules.Motion = motion;
                        g.Prime = rules;
                        if (arm)
                        {
                            HdGun left = Load(armPath, cfg: false);
                            if (rules.Game == "mp2") left.SmoothSteps(EchoesStep);
                            if (left.Anims.ContainsKey(rules.ArmFidgetEnd)
                                && rules.Fidgets.All(f => f.Rig != "arm" || left.Anims.ContainsKey(f.Clip))) rules.LeftArm = left;
                        }
                    }
                }
            }
            return g;
        }

        // the local (rotation, translation) of a bone at time t, interpolated between keys
        public void Sample(Anim a, float t, int bone, out Quaternion rot, out Vector3 trans) => Sample(a, t, bone, out rot, out trans, out _);

        // Echoes' disc keeps the arm's positions in whole steps of 0.001, so a slow sway stands still and then hops: a few
        // pixels at our resolution. Each position is eased toward its neighbours by at most half a step, so it stays one the
        // disc's number stands for; turns, clip ends and clips stored any finer are left as they are. (The easing is ours.)
        public const float EchoesStep = 0.001f;
        public void SmoothSteps(float step)
        {
            int row = BoneCount * KeyStride;
            foreach (Anim a in Anims.Values)
            {
                for (int c = 0; c < row; c++)
                {
                    if (c % KeyStride is < 4 or > 6 || a.Keys < 3) continue;
                    var disc = new float[a.Keys];
                    bool moves = false, whole = true;
                    for (int k = 0; k < a.Keys; k++)
                    {
                        disc[k] = a.Frames[k * row + c];
                        float d = k > 0 ? MathF.Abs(disc[k] - disc[k - 1]) / step : 0;
                        moves |= d > 0.5f;
                        whole &= MathF.Abs(d - MathF.Round(d)) < 0.02f;
                    }
                    if (!moves || !whole) continue;
                    var eased = (float[])disc.Clone();
                    // each pass spreads a hop a little further along its run (runs here are up to a second or so)
                    for (int pass = 0; pass < 400; pass++)
                    {
                        for (int k = 1; k < a.Keys - 1; k++)
                            eased[k] = Math.Clamp((eased[k - 1] + eased[k + 1]) / 2, disc[k] - step / 2, disc[k] + step / 2);
                    }
                    for (int k = 0; k < a.Keys; k++) a.Frames[k * row + c] = eased[k];
                }
            }
        }

        // ... and its scale (1 for MPHGUN1)
        public void Sample(Anim a, float t, int bone, out Quaternion rot, out Vector3 trans, out Vector3 scale)
        {
            t = Math.Clamp(t, 0, a.Duration);
            float kf = a.Tick > 0 ? t / a.Tick : 0;
            int lo = Math.Min((int)kf, a.Keys - 1), hi = Math.Min(lo + 1, a.Keys - 1);
            float f = Math.Clamp(kf - lo, 0, 1);
            int o0 = (lo * BoneCount + bone) * KeyStride, o1 = (hi * BoneCount + bone) * KeyStride;
            var q0 = new Quaternion(a.Frames[o0], a.Frames[o0 + 1], a.Frames[o0 + 2], a.Frames[o0 + 3]);
            var q1 = new Quaternion(a.Frames[o1], a.Frames[o1 + 1], a.Frames[o1 + 2], a.Frames[o1 + 3]);
            rot = Quaternion.Slerp(q0, q1, f);
            trans = Vector3.Lerp(new Vector3(a.Frames[o0 + 4], a.Frames[o0 + 5], a.Frames[o0 + 6]),
                new Vector3(a.Frames[o1 + 4], a.Frames[o1 + 5], a.Frames[o1 + 6]), f);
            scale = KeyStride < 10 ? Vector3.One : Vector3.Lerp(new Vector3(a.Frames[o0 + 7], a.Frames[o0 + 8], a.Frames[o0 + 9]),
                new Vector3(a.Frames[o1 + 7], a.Frames[o1 + 8], a.Frames[o1 + 9]), f);
        }
    }

    public sealed class GunViewmodel
    {
        public readonly HdGun Gun;
        readonly HdGun.Anim _base, _shoot, _chargeUp, _chargeLoop, _chargeShoot, _missOpen, _missShoot, _missAway, _toHolster, _fromHolster;
        readonly bool[] _hatchBones; // bones the missile hatch moves (from the end of missile-open)
        // a missile charge of its own (a Prime 4 recipe's "missileChargeUp/Loop/Shoot", from and back to the missiles-open
        // pose; owner 2026-10-17: missile and beam charges look different) -- without them, the beam's charge + hatch open
        readonly HdGun.Anim? _missChargeUp, _missChargeLoop, _missChargeShoot;
        public readonly Matrix4[] World;
        public readonly int MuzzleBone, ChargeBone;

        HdGun.Anim? _oneShot;
        float _oneShotTime, _loopTime;
        GunAnimation _prevState = GunAnimation.Idle;
        int _prevFrame;
        HdGun.Anim? _lastAnim;   // the last pose drawn outside MPH's raise/lower state (HdGun.UpDownHold)
        float _lastTime;
        bool _lastHatch, _holding;
        // a continuous beam held down (Shock Coil): MPH restarts its shot every frame, which shows as the shot frozen
        // part way and finishing on release (owner 2026-10-17, vanilla) -- Prime's shot is held at its furthest pose
        readonly float _shootPeak;
        int _sinceContinuous = 99;
        public string Playing { get; private set; } = "";

        // the game's own rules for this gun (HdGun.PrimeRules), when its import carries them: it poses the gun and places
        // it in front of the camera in place of Update's MPH-state mapping and ModelMatrix's MPH placement
        public readonly PrimeGunDriver? Driver;

        public GunViewmodel(HdGun gun, string beam = "power")
        {
            Gun = gun;
            HdGun.Anim Get(params string[] names)
            {
                foreach (string n in names)
                {
                    if (gun.Anims.TryGetValue(n, out HdGun.Anim? a)) return a;
                }
                throw new KeyNotFoundException($"gun animation {names[0]}");
            }
            _base = Get(beam + "BasePosition", "powerBasePosition");
            _shoot = Get(beam + "Shoot");
            _chargeUp = Get(beam + "ChargeUp");
            _chargeLoop = Get(beam + "ChargeLoop");
            _chargeShoot = Get(beam + "ChargeShoot", "new" + char.ToUpper(beam[0]) + beam[1..] + "ChargeShoot");
            _missOpen = Get(beam + "MissleOpen");
            _missShoot = Get("genericMissleShoot");
            _missAway = Get(beam + "MissleAway");
            _toHolster = Get(beam + "ToHolster");
            _fromHolster = Get(beam + "FromHolster");
            gun.Anims.TryGetValue("missileChargeUp", out _missChargeUp);
            gun.Anims.TryGetValue("missileChargeLoop", out _missChargeLoop);
            gun.Anims.TryGetValue("missileChargeShoot", out _missChargeShoot);
            World = new Matrix4[gun.BoneCount];
            // the hatch: bones whose pose at the end of missile-open differs from the resting pose
            _hatchBones = new bool[gun.BoneCount];
            for (int b = 0; b < gun.BoneCount; b++)
            {
                gun.Sample(_base, 0, b, out Quaternion r0, out Vector3 t0);
                gun.Sample(_missOpen, _missOpen.Duration, b, out Quaternion r1, out Vector3 t1);
                float dot = r0.X * r1.X + r0.Y * r1.Y + r0.Z * r1.Z + r0.W * r1.W;
                float angle = 2 * MathF.Acos(Math.Clamp(MathF.Abs(dot), 0, 1));
                _hatchBones[b] = angle > 0.05f || (t1 - t0).Length > 0.005f;
            }
            float best = -1;
            for (int k = 0; k <= 30; k++)
            {
                float t = _shoot.Duration * k / 30;
                float far = 0;
                for (int b = 0; b < gun.BoneCount; b++)
                {
                    gun.Sample(_shoot, 0, b, out Quaternion r0, out Vector3 t0);
                    gun.Sample(_shoot, t, b, out Quaternion r1, out Vector3 t1);
                    float dot = r0.X * r1.X + r0.Y * r1.Y + r0.Z * r1.Z + r0.W * r1.W;
                    far = MathF.Max(far, 2 * MathF.Acos(Math.Clamp(MathF.Abs(dot), 0, 1)) + (t1 - t0).Length);
                }
                if (far > best)
                {
                    best = far; _shootPeak = t;
                }
            }
            MuzzleBone = gun.BoneIndex("LBEAM");
            ChargeBone = gun.BoneIndex("LCHRG");
            // last: the driver poses the gun through this viewmodel
            if (gun.Prime != null) Driver = new PrimeGunDriver(this, gun.Prime);
        }

        public int HatchBoneCount { get { int n = 0; foreach (bool h in _hatchBones) if (h) n++; return n; } }

        // advance with MPH's gun state (read after the simulation step)
        public void Update(PlayerEntity player, float dt)
        {
            if (Driver != null)
            {
                Driver.Update(player, dt);
                return;
            }
            GunAnimation state = player.GunAnimation;
            int frame = player.GunAnimFrame, count = player.GunAnimFrameCount;
            float ratio = count > 1 ? Math.Clamp(frame / (float)(count - 1), 0, 1) : 0;
            bool restarted = state != _prevState || frame < _prevFrame;
            GunAnimation was = _prevState;
            _prevState = state; _prevFrame = frame;
            bool fired = player.Flags1.TestFlag(PlayerFlags1.ShotUncharged) || player.Flags1.TestFlag(PlayerFlags1.ShotCharged);
            _sinceContinuous = fired && player.EquipInfo.Weapon != null && player.EquipInfo.Weapon.Flags.TestFlag(WeaponFlags.Continuous)
                ? 0 : Math.Min(_sinceContinuous + 1, 99);
            bool streaming = _sinceContinuous <= 4 && _oneShot == _shoot;
            // shots play out on Prime's own clock (MPH's shot state is shorter than Prime's shot animation)
            if (restarted)
            {
                HdGun.Anim? start = state switch
                {
                    GunAnimation.Shot => _shoot,
                    GunAnimation.ChargeShot => _chargeShoot,
                    // a full missile charge let go: MPH plays its missile shot; the charge's own release when there is one
                    GunAnimation.MissileShot when was == GunAnimation.FullChargeMissile && _missChargeShoot != null => _missChargeShoot,
                    GunAnimation.MissileShot or GunAnimation.Unknown9 => _missShoot,
                    _ => null
                };
                if (start != null && !(streaming && start == _shoot))
                {
                    _oneShot = start; _oneShotTime = 0;
                }
                else if (state != GunAnimation.Idle)
                {
                    _oneShot = null;
                }
            }
            if (restarted && state is GunAnimation.FullCharge or GunAnimation.FullChargeMissile) _loopTime = 0; // the loop from its start: where the charge-up ended
            _loopTime += dt;
            _holding = state == GunAnimation.UpDown && Gun.UpDownHold && _lastAnim != null;
            if (_holding)
            {
                _oneShot = null;
                Pose(_lastAnim!, _lastTime, _lastHatch);
                return;
            }
            if (_oneShot != null)
            {
                _oneShotTime += dt;
                if (streaming) _oneShotTime = MathF.Min(_oneShotTime, _shootPeak);
                bool holdEnd = _oneShot == _missShoot;
                if (_oneShotTime < _oneShot.Duration || holdEnd && state is GunAnimation.MissileShot or GunAnimation.Unknown9)
                {
                    Pose(_oneShot, MathF.Min(_oneShotTime, _oneShot.Duration));
                    return;
                }
                _oneShot = null;
            }
            switch (state)
            {
            case GunAnimation.Charging:
                Pose(_chargeUp, ratio * _chargeUp.Duration); break;
            case GunAnimation.FullCharge:
                Pose(_chargeLoop, _loopTime % _chargeLoop.Duration); break;
            case GunAnimation.MissileOpen:
                Pose(_missOpen, ratio * _missOpen.Duration); break;
            case GunAnimation.MissileClose:
                Pose(_missAway, ratio * _missAway.Duration); break;
            case GunAnimation.ChargingMissile when _missChargeUp != null:
                Pose(_missChargeUp, ratio * _missChargeUp.Duration); break;
            case GunAnimation.FullChargeMissile when _missChargeLoop != null:
                Pose(_missChargeLoop, _loopTime % _missChargeLoop.Duration); break;
            case GunAnimation.ChargingMissile:
                Pose(_chargeUp, ratio * _chargeUp.Duration, hatchOpen: true); break;
            case GunAnimation.FullChargeMissile:
                Pose(_chargeLoop, _loopTime % _chargeLoop.Duration, hatchOpen: true); break;
            case GunAnimation.Switch:
                if (ratio < 0.5f) Pose(_toHolster, ratio * 2 * _toHolster.Duration);
                else Pose(_fromHolster, (ratio - 0.5f) * 2 * _fromHolster.Duration);
                break;
            case GunAnimation.UpDown:
                Pose(_fromHolster, ratio * _fromHolster.Duration); break;
            case GunAnimation.MissileShot or GunAnimation.Unknown9:
                Pose(_missShoot, _missShoot.Duration); break;
            default:
                Pose(_base, 0); break;
            }
        }

        // world pose; hatchOpen: the missile hatch bones held at the end of missile-open (MPH's charging-missile states,
        // which Prime has no animation for) while the rest follows the given animation
        void Pose(HdGun.Anim a, float t, bool hatchOpen = false)
        {
            Playing = hatchOpen ? a.Name + " + hatch open" : a.Name;
            if (!_holding)
            {
                _lastAnim = a; _lastTime = t; _lastHatch = hatchOpen;
            }
            HdGun g = Gun;
            foreach (int b in g.Order)
            {
                Quaternion r; Vector3 p, s;
                if (hatchOpen && _hatchBones[b]) g.Sample(_missOpen, _missOpen.Duration, b, out r, out p, out s);
                else g.Sample(a, t, b, out r, out p, out s);
                Matrix4 local = Matrix4.CreateFromQuaternion(r) * Matrix4.CreateTranslation(p);
                if (s != Vector3.One)
                {
                    local = Matrix4.CreateScale(s) * local;
                }
                World[b] = g.Parent[b] >= 0 ? local * World[g.Parent[b]] : local;
            }
        }

        // PrimeGunDriver: `count` clips at their times, bottom first, each blended over the ones below by its weight (the
        // first one's is not used); hatch as Pose's
        internal void PoseLayers(int count, HdGun.Anim[] clips, float[] times, float[] weights, bool hatchOpen, string playing)
        {
            Playing = playing;
            HdGun g = Gun;
            foreach (int bone in g.Order)
            {
                Quaternion r; Vector3 p, s;
                if (hatchOpen && _hatchBones[bone]) g.Sample(_missOpen, _missOpen.Duration, bone, out r, out p, out s);
                else
                {
                    g.Sample(clips[0], times[0], bone, out r, out p, out s);
                    for (int i = 1; i < count; i++)
                    {
                        g.Sample(clips[i], times[i], bone, out Quaternion r1, out Vector3 p1, out Vector3 s1);
                        float w = weights[i];
                        r = Quaternion.Slerp(r, r1, w); p = Vector3.Lerp(p, p1, w); s = Vector3.Lerp(s, s1, w);
                    }
                }
                Matrix4 local = Matrix4.CreateFromQuaternion(r) * Matrix4.CreateTranslation(p);
                if (s != Vector3.One)
                {
                    local = Matrix4.CreateScale(s) * local;
                }
                World[bone] = g.Parent[bone] >= 0 ? local * World[g.Parent[bone]] : local;
            }
        }

        // the shot clip's furthest pose (a continuous beam holds there)
        internal float ShootPeak(HdGun.Anim shoot)
        {
            if (shoot == _shoot) return _shootPeak;
            return shoot.Duration * 0.5f;
        }

        // one animation alone at time t, not driven by MPH's gun state (Tools -guntest clips)
        public void PoseClip(string anim, float t) => Pose(Gun.Anims[anim], t);

        // bone position in gun space
        public Vector3 BonePosition(int bone) => bone >= 0 ? World[bone].ExtractTranslation() : Vector3.Zero;

        // skin matrices for one material's palette, row-vector (OpenTK) layout, 16 floats each -- uploaded untransposed
        public void FillPalette(int material, float[] dst) => FillPalette(Gun, World, material, dst);

        internal static void FillPalette(HdGun gun, Matrix4[] world, int material, float[] dst)
        {
            int[] pal = gun.Materials[material].Palette;
            for (int k = 0; k < pal.Length; k++)
            {
                int b = pal[k];
                Matrix4 m = gun.InvBind[b] * world[b];
                int o = k * 16;
                dst[o] = m.M11; dst[o + 1] = m.M12; dst[o + 2] = m.M13; dst[o + 3] = m.M14;
                dst[o + 4] = m.M21; dst[o + 5] = m.M22; dst[o + 6] = m.M23; dst[o + 7] = m.M24;
                dst[o + 8] = m.M31; dst[o + 9] = m.M32; dst[o + 10] = m.M33; dst[o + 11] = m.M34;
                dst[o + 12] = m.M41; dst[o + 13] = m.M42; dst[o + 14] = m.M43; dst[o + 15] = m.M44;
            }
        }

        // model -> world: uniform scale, then shift so the Prime muzzle bone lands on MPH's muzzle, then MPH's gun matrix
        // (the muzzle flash, charge glow and beam spawn all come from MPH's muzzle point)
        public Matrix4 ModelMatrix(PlayerEntity player, float scale, Vector3 restMuzzle)
        {
            float mphMuzzleForward = Fixed.ToFloat(player.Values.MuzzleOffset); // the hunter's (Samus's 1548 / 4096: Metadata Player.cs)
            Vector3 shift = new Vector3(0, 0, mphMuzzleForward) - restMuzzle * scale;
            return Gun.Root * Matrix4.CreateScale(scale) * Matrix4.CreateTranslation(shift) * player.GunDrawTransform;
        }

        // MPH's own first-person gun among the scene's draw items (the host draws the Prime gun in its place): SamusGun, or
        // the hunter's own (`gunModel`: a skin's gun, CampaignRenderer's MatchSkinGun.cs)
        public static bool IsMphGunItem(Scene scene, RenderItem item, string gunModel = "SamusGun")
        {
            return item.Type == RenderItemType.Mesh && item.ListId >= 1 && item.ListId <= scene.HostMeshes.Count
                && scene.HostMeshes[item.ListId - 1].Model.Name == gunModel;
        }

        // the colour MPH gives the gun's lights for the current weapon: its per-weapon material animation (slot 1)
        // drives material "lambert10" (Power/Volt/Missile amber, Battlehammer green, Imperialist red, Judicator violet,
        // Magmaul orange, Shock Coil blue); SyluxGun's is "VLight_Material" (the same per beam, the Power Beam green).
        // False when MPH drew no first-person gun this frame.
        public static bool TryMphLightColour(Scene scene, out Vector3 colour, string gunModel = "SamusGun")
        {
            colour = Vector3.One;
            bool drawn = false;
            foreach (IReadOnlyList<RenderItem> list in new[] { scene.OpaqueItems, scene.DecalItems, scene.TranslucentItems })
            {
                for (int i = 0; i < list.Count; i++)
                {
                    RenderItem item = list[i];
                    if (!IsMphGunItem(scene, item, gunModel))
                    {
                        continue;
                    }
                    drawn = true;
                    (Model model, Mesh mesh, bool _) = scene.HostMeshes[item.ListId - 1];
                    if (model.Materials[mesh.MaterialId].Name is "lambert10" or "VLight_Material")
                    {
                        colour = item.Diffuse;
                        return true;
                    }
                }
            }
            return drawn;
        }

        // where the muzzle bone sits at rest (the base pose)
        public Vector3 RestMuzzle()
        {
            Pose(_base, 0);
            return Gun.Muzzle ?? Vector3.TransformPosition(BonePosition(MuzzleBone), Gun.Root);
        }
    }
}
