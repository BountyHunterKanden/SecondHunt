using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MphRead;
using MphRecomp.Anim;
using OpenTK.Mathematics;

// The character + skin picker's pictures (D9, docs/CHARACTERS_AND_SKINS.md; owner 2026-10-08 picks A2 "smooth HD icons"):
// each skin the picker shows is drawn once by the app (CharacterPictureRender, on the GL thread, through the campaign suit's
// own HD code: the skin posed on its hunter's DS rig with the menus' HD Samus clip and frame, as the mockup's pictures) as
// two transparent pictures -- the whole body for SELECT HUNTER's big portrait and the lobby's seat pictures, and a head
// close-up for the round icons -- kept as <data>/cache/characters/<skin>_<stamp>_{full,head}.png (the stamp is its .dae's
// time, so an import made again is drawn again). A skin with no hd/<skin> folder (a native body only: bodies/<id>) has no
// picture; a host that can't render (the PC tools) shows the pictures already there, else the icons' rim alone.
namespace MphRecomp.Frontend
{
    // one skin to draw: its HD folder's root, the rig it's posed on, and the two PNGs to write; Standin: a stand-in skin
    // with no import, drawn from its DS model (StandinPictures)
    public sealed record CharacterPictureJob(string Skin, string HdRoot, Hunter Rig, string Full, string Head, bool Standin = false)
    {
        // a lobby colour's pictures (the colour picker, owner 2026-10-29), cached apart from the skin's own: Copy 0-7 (-1 =
        // the skin's own), Seat the hunter / character / skin it's for. DsModel: drawn from that DS model (a stand-in's, or
        // a vanilla hunter's for ORIGINAL) in the colour's recolour, DsLook's (None = the hunter's own MPH / HunterColours
        // colours), Float = Dark Samus's float; else the HD skin in the seat's tint (CharacterPictureRender)
        public string Key { get; init; } = Skin;
        public int Copy { get; init; } = -1;
        public MphRecomp.Multiplayer.MatchPlayer? Seat { get; init; }
        public string? DsModel { get; init; }
        public bool Float { get; init; }
        public MphRecomp.Multiplayer.LookAlikes.Look DsLook { get; init; } = MphRecomp.Multiplayer.LookAlikes.Look.None;
        // drawn as Limoki's low-poly Trooper (TrooperStandin: her own body on the GPU, CharacterPictureRender) in this
        // look's paint; a copy colour is her red one in that seat colour's tint, as a match draws it. None: not her
        public MphRecomp.Multiplayer.LookAlikes.Look StandinTrooper { get; init; } = MphRecomp.Multiplayer.LookAlikes.Look.None;
        // drawn from its own native body: an HD hunter in his trophy's pose (Campaign/HdTrophyBody: bodies/<skin>, no hd/
        // folder), a Pirate Trooper in its ready stance (TrooperBody)
        public string? BodyDir { get; init; }
        public bool Trooper { get; init; } // BodyDir is a Pirate Trooper's
        public string? Bust => !Trooper && BodyDir != null && Copy < 0 ? BustOf(Head) : null; // the third picture (BustW)
        public static string BustOf(string head) => head[..^"_head.png".Length] + "_bust.png";
    }

    public static class CharacterPictures
    {
        // the pictures' sizes (2:3, the menus' HD Samus recipe aspect); the icon is a square from the head picture
        public const int FullW = 256, FullH = 384, HeadW = 256, HeadH = 384;
        // the head picture's square starts this far down: its middle, where HeadCamera puts the head's middle
        public const float HeadCropTop = (HeadH - HeadW) / 2f / HeadH;
        // v2 (owner 2026-10-09: the TROOPER and DARK SAMUS icons sat off their heads, Echoes' Dark Samus too dark to see):
        // the head framed on its own middle, dark pictures lifted; v3 (owner 2026-10-18: the Early Phazon suit showed Samus's
        // eyes): its visor drawn solid like the other suits' (MenuSamus.json "visor")
        public const string Look = "v3"; // a framing made anew is drawn again (in the pictures' names)
        // the native bodies' own (owner 2026-12-25: the HD hunters in "their trophy pose", the Pirate Troopers in the ready
        // stance the Veteran Trooper mod's picture has), so only theirs are drawn again
        public const string BodyLook = "v5";
        // an HD hunter's head and chest on IMPORT GAMES' tile, the tile's plate's shape (310 x 128); the Brawl card cuts
        // its cells from the middle (owner 2026-12-25: "show more of the face and bust area")
        public const int BustW = 744, BustH = 308;

        // the app renders the jobs (it sets this); else nothing is queued
        public static bool HostRenders { get; set; }

        // bumped when an import ends (or anything is deleted): the menus queue every skin's pictures again, so they're
        // drawn in the background on the IMPORT GAMES page instead of on SELECT HUNTER's first visit
        public static int Generation { get; private set; }

        public static void Invalidate()
        {
            Forget();
            Generation++;
        }

        // per skin: its pictures ("" = none); jobs queued or rendering are in s_pending
        private static readonly ConcurrentDictionary<string, (string Full, string Head)> s_known = new(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentDictionary<string, bool> s_pending = new(StringComparer.OrdinalIgnoreCase);
        private static readonly ConcurrentQueue<CharacterPictureJob> s_jobs = new();

        // where a device keeps them: <data>/cache/characters (<data> = the folder of recomp_settings.json, beside hd/)
        public static string Dir(string dataRoot) => Path.Combine(dataRoot, "cache", "characters");

        // a skin's pictures (full body, head), or null: ORIGINAL, no HD folder, or not drawn yet (the first call queues it)
        public static (string Full, string Head)? For(string? hdRoot, string? picturesDir, string? skin)
        {
            if (hdRoot == null || picturesDir == null || string.IsNullOrEmpty(skin) || MphRecomp.Multiplayer.Characters.IsOriginal(skin)) return null;
            if (s_known.TryGetValue(skin, out var known)) return known.Full.Length > 0 ? known : null;
            string? dae = Dae(hdRoot, skin);
            // a Trooper skin this device draws as Limoki's low-poly Trooper (her own skins; a trooper not imported here):
            // her picture (owner 2026-12-05: "do the lobby pictures too")
            var trooper = dae == null ? TrooperStandinLook(hdRoot, skin) : MphRecomp.Multiplayer.LookAlikes.Look.None;
            // no HD body: a stand-in skin (the low-poly Dark Samus) not imported as a native body either gets its pictures
            // from its DS model (owner 2026-10-27), the rest none
            bool standin = dae == null && trooper == MphRecomp.Multiplayer.LookAlikes.Look.None && StandinPictures.Of(skin) != null
                && !MphRecomp.Multiplayer.Characters.Imported(hdRoot, skin);
            string? body = dae == null ? TrophyBody(hdRoot, skin) : TrooperBody(hdRoot, skin);
            bool pirate = dae != null && body != null;
            if (dae == null && !standin && body == null && trooper == MphRecomp.Multiplayer.LookAlikes.Look.None)
            {
                s_known[skin] = ("", "");
                return null;
            }
            string stamp = (body ?? dae) is string made ? File.GetLastWriteTimeUtc(made).Ticks.ToString("x")
                : trooper != MphRecomp.Multiplayer.LookAlikes.Look.None ? MphRecomp.Multiplayer.TrooperStandin.PictureStamp : StandinPictures.Stamp;
            string stem = Path.Combine(picturesDir, $"{skin}_{stamp}_{(body != null ? BodyLook : Look)}");
            (string Full, string Head) pics = (stem + "_full.png", stem + "_head.png");
            if (File.Exists(pics.Full) && File.Exists(pics.Head) && (body == null || pirate || File.Exists(CharacterPictureJob.BustOf(pics.Head))))
            {
                s_known[skin] = pics;
                return pics;
            }
            s_known[skin] = ("", "");
            if (HostRenders && s_pending.TryAdd(skin, true))
            {
                Hunter rig = MphRecomp.Anim.TrophyRigs.TryHunterFor(skin, out Hunter h) ? h : Hunter.Samus;
                s_jobs.Enqueue(new CharacterPictureJob(skin, hdRoot, rig, pics.Full, pics.Head, standin) { StandinTrooper = trooper, BodyDir = Path.GetDirectoryName(body), Trooper = pirate });
            }
            return null;
        }

        // the look a Trooper skin is drawn in as Limoki's low-poly Trooper here (MatchTrooperStandin's rule): her own skins
        // always, a trooper skin while this device hasn't imported it; None otherwise
        private static MphRecomp.Multiplayer.LookAlikes.Look TrooperStandinLook(string hdRoot, string skin)
        {
            var own = MphRecomp.Multiplayer.TrooperStandin.LookOfSkin(skin);
            if (own != MphRecomp.Multiplayer.LookAlikes.Look.None) return own;
            return StandinPictures.Of(skin) is { } of && MphRecomp.Multiplayer.TrooperStandin.IsLook(of.Look)
                && !MphRecomp.Multiplayer.Characters.Imported(hdRoot, skin) ? of.Look : MphRecomp.Multiplayer.LookAlikes.Look.None;
        }

        // an HD hunter imported from Brawl (HdTrophyBody's skins): its body.bin, null when it isn't one or isn't imported here
        private static string? TrophyBody(string hdRoot, string skin)
        {
            if (MphRecomp.Campaign.HdTrophyBody.OfSkin(skin) == null || !MphRecomp.Multiplayer.Characters.Imported(hdRoot, skin)) return null;
            string file = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(hdRoot)) ?? "", "bodies", skin, "body.bin");
            return File.Exists(file) ? file : null;
        }

        // a Pirate Trooper's own native body (bodies/<skin>, imported beside its HD suit), null where only the suit is here
        private static string? TrooperBody(string hdRoot, string skin)
        {
            if (!MphRecomp.Multiplayer.Characters.IsTrooperSkin(skin)) return null;
            string file = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(hdRoot)) ?? "", "bodies", skin, "body.bin");
            return File.Exists(file) ? file : null;
        }

        private static string? Dae(string hdRoot, string skin)
        {
            string folder = Path.Combine(hdRoot, skin);
            try
            {
                return Directory.Exists(folder) ? Directory.EnumerateFiles(folder, "*.dae").FirstOrDefault() : null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine("character picture: " + folder + " unreadable (" + ex.Message + ")");
                return null;
            }
        }

        // in the colour pictures' names: new seat colours draw them again
        public const string ColourLook = "k8"; // (k8 11-08: Dark Suit copies with the re-hued opaque visor, copy 2 white; k7 11-06: DS stand-in trooper copies keep his black armour; k6 11-06: Overcharged Dark Samus keeps her insides and phazon sparkle, as in a match; k5 11-06: brighter violet/green/pink Dark Samus lights; k4 11-06: Dark Samus copies with derived lights; k2 10-30: Prime 4 Sylux drawn with her lights hue; k3 10-31: troopers keep their black)

        // the key a seat's colour `copy` is cached under (its picture is the same for every seat with that skin)
        public static string ColourKey(MphRecomp.Multiplayer.MatchPlayer seat, int copy) =>
            "c" + copy + "~" + (MphRecomp.Multiplayer.Characters.IsOriginal(seat.Skin) ? "orig-" + seat.Hunter.ToString().ToLowerInvariant() : seat.Skin);

        // a seat's pictures in lobby colour `copy` (0 = its default, 1-7 its copy colours: LookAlikes.Colours), posed as its
        // own picture, or null: a native body only, or not drawn yet (the first call queues it). Colour 0 of a skin is its
        // own picture (For); ORIGINAL is the hunter's DS model in MPH's colours
        public static (string Full, string Head)? ForColour(string? hdRoot, string? picturesDir, MphRecomp.Multiplayer.MatchPlayer seat, int copy)
        {
            if (hdRoot == null || picturesDir == null || copy < 0 || copy >= MphRecomp.Multiplayer.LookAlikes.Colours) return null;
            string? skin = seat.Skin;
            bool original = string.IsNullOrEmpty(skin) || MphRecomp.Multiplayer.Characters.IsOriginal(skin);
            if (!original && copy == 0) return For(hdRoot, picturesDir, skin);
            string key = ColourKey(seat, copy);
            if (s_known.TryGetValue(key, out var known)) return known.Full.Length > 0 ? known : null;
            string? dae = original ? null : Dae(hdRoot, skin!);
            // the Fusion Suit's copies wear the disc's Varia / Gravity / Phazon palettes where imported (as MatchSkins)
            string draw = skin ?? "";
            if (dae != null && MphRecomp.Multiplayer.SuitColours.Palette(skin!, VariantOf(copy)) is var pal && pal != skin
                && MphRecomp.Multiplayer.Characters.Imported(hdRoot, pal) && Dae(hdRoot, pal) is string palDae)
            {
                (draw, dae) = (pal, palDae);
            }
            string? dsModel = null, stamp, body = null;
            Hunter rig = seat.Hunter;
            bool floatPose = false;
            var look = MphRecomp.Multiplayer.LookAlikes.Look.None;
            var trooper = MphRecomp.Multiplayer.LookAlikes.Look.None;
            bool pirate = false;
            if (dae != null && (body = TrooperBody(hdRoot, draw)) != null)
            {
                stamp = File.GetLastWriteTimeUtc(body).Ticks.ToString("x");
                pirate = true;
            }
            else if (dae != null)
            {
                stamp = File.GetLastWriteTimeUtc(dae).Ticks.ToString("x");
                rig = MphRecomp.Anim.TrophyRigs.TryHunterFor(draw, out Hunter h) ? h : Hunter.Samus;
            }
            else if (!original && (body = TrophyBody(hdRoot, skin!)) != null)
            {
                stamp = File.GetLastWriteTimeUtc(body).Ticks.ToString("x");
            }
            else if (!original && TrooperStandinLook(hdRoot, skin!) != MphRecomp.Multiplayer.LookAlikes.Look.None)
            {
                // her red body in the colour's tint (a copy seat's stand-in, MatchTrooperStandin)
                trooper = MphRecomp.Multiplayer.LookAlikes.Look.PlasmaTrooper;
                stamp = MphRecomp.Multiplayer.TrooperStandin.PictureStamp;
            }
            else if (original && MphRecomp.Multiplayer.LookAlikes.For(seat) == MphRecomp.Multiplayer.LookAlikes.Look.None
                && Metadata.HunterModels.TryGetValue(seat.Hunter, out var models) && models.Count > 0)
            {
                dsModel = models[0];
                stamp = StandinPictures.Stamp;
            }
            else if (!original && StandinPictures.Of(skin) is { } of && !MphRecomp.Multiplayer.Characters.Imported(hdRoot, skin!))
            {
                (dsModel, rig, floatPose) = (of.Model, of.Rig, of.Float);
                look = of.Look != MphRecomp.Multiplayer.LookAlikes.Look.None ? of.Look : MphRecomp.Multiplayer.LookAlikes.Look.DarkSamus;
                stamp = StandinPictures.Stamp;
            }
            else
            {
                s_known[key] = ("", "");
                return null;
            }
            string stem = Path.Combine(picturesDir, $"{key}_{stamp}_{(body != null ? BodyLook : Look)}{ColourLook}");
            (string Full, string Head) pics = (stem + "_full.png", stem + "_head.png");
            if (File.Exists(pics.Full) && File.Exists(pics.Head))
            {
                s_known[key] = pics;
                return pics;
            }
            s_known[key] = ("", "");
            if (HostRenders && s_pending.TryAdd(key, true))
            {
                var who = new MphRecomp.Multiplayer.MatchPlayer { Hunter = seat.Hunter, Character = seat.Character, Skin = seat.Skin };
                s_jobs.Enqueue(new CharacterPictureJob(original ? "" : draw, hdRoot, rig, pics.Full, pics.Head)
                {
                    Key = key, Copy = copy, Seat = who, DsModel = dsModel, Float = floatPose, DsLook = look, StandinTrooper = trooper,
                    BodyDir = Path.GetDirectoryName(body), Trooper = pirate,
                });
            }
            return null;
        }


        // a lobby colour's drawn variant (LookAlikes: copies 4-7 are Fifth-Eighth)
        public static MphRecomp.Multiplayer.LookAlikes.Variant VariantOf(int copy) =>
            copy < 4 ? (MphRecomp.Multiplayer.LookAlikes.Variant)copy : (MphRecomp.Multiplayer.LookAlikes.Variant)(copy + 2);

        public static bool Pending(string skin) => s_pending.ContainsKey(skin);

        // the app's side (GL thread): the next skin to draw
        public static bool TryTake(out CharacterPictureJob job)
        {
            if (s_jobs.TryDequeue(out CharacterPictureJob? j))
            {
                job = j;
                return true;
            }
            job = null!;
            return false;
        }

        // a job ended: its pictures written (ok) or not (then the icon's rim alone until the next import)
        public static void Finished(CharacterPictureJob job, bool ok)
        {
            s_known[job.Key] = ok && File.Exists(job.Full) && File.Exists(job.Head) ? (job.Full, job.Head) : ("", "");
            s_pending.TryRemove(job.Key, out _);
        }

        // an import ended or something was deleted: look again (a queued job stays queued)
        public static void Forget()
        {
            foreach (string key in s_known.Keys)
            {
                if (!s_pending.ContainsKey(key)) s_known.TryRemove(key, out _);
            }
        }

        // ---- the head close-up's framing (v2): on the posed head's own middle, whatever the rig or the idle's head turn ----

        public const string HeadJoint = "Head_1";
        // the camera: HeadTurn to the head's left of straight on and HeadRise above (the mockups' Samus three-quarter view),
        // far enough that the head's size (HeadRadius) is HeadFill of the icon's round window (the square's inner rim)
        private const float HeadTurn = 16f, HeadRise = 4f, HeadFill = 0.95f; // (a trooper's crest in, a Samus helmet about as v1 had it)

        // a skin's head landmarks (trophy units) from the .joints.txt the importer writes beside its .dae: the head's middle
        // (Head_1.center, else the joint) and a point straight ahead of it (Head_1.fwd), each with the joint itself; null without
        public static (Vector3 Center, Vector3 Joint, Vector3? Ahead)? HeadLandmarks(string folder)
        {
            try
            {
                string? dae = Directory.Exists(folder) ? Directory.EnumerateFiles(folder, "*.dae").FirstOrDefault() : null;
                string? file = dae == null ? null : TrophyLandmarks.PathFor(dae);
                if (file == null || !File.Exists(file)) return null;
                var joints = TrophyLandmarks.Load(file).Joints;
                if (!joints.TryGetValue(HeadJoint, out Vector3 joint)) return null;
                Vector3 center = joints.TryGetValue(HeadJoint + ".center", out Vector3 c) ? c : joint;
                return (center, joint, joints.TryGetValue(HeadJoint + ".fwd", out Vector3 f) ? f : null);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or FormatException)
            {
                Console.Error.WriteLine("character picture: " + folder + ": no head landmarks (" + ex.Message + ")");
                return null;
            }
        }

        // the head in a pose (world: sk's FK on the rig's lengths): its middle, the way it faces and its size (rig space); null
        // without a head joint
        public static (Vector3 Center, Vector3 Facing, float Radius)? PosedHead(TrophyRig rig, DsSkeleton sk, Matrix4[] world,
            (Vector3 Center, Vector3 Joint, Vector3? Ahead) head)
        {
            int bone = sk.IndexOf(HeadJoint);
            if (bone < 0 || bone >= rig.InvBind.Length || bone >= world.Length) return null;
            Vector3 c = Posed(rig, world, bone, head.Center);
            Vector3 facing = head.Ahead is Vector3 a ? Posed(rig, world, bone, a) - Posed(rig, world, bone, head.Joint) : -Vector3.UnitZ;
            return (c, facing, HeadRadius(rig, world, bone, c));
        }

        // a point of the trophy (trophy units) carried by `bone`, where a pose (world: the DS skeleton's FK) puts it in the
        // rig's space; a straightened rig's (BindPos) first moved as that bone's own vertices were
        public static Vector3 Posed(TrophyRig rig, Matrix4[] world, int bone, Vector3 trophy)
        {
            Vector3 at = Vector3.TransformPosition(trophy, rig.TrophyToRig);
            if (rig.BindPos != null)
            {
                Vector3 shift = Vector3.Zero;
                int n = 0;
                foreach (int v in OwnVertices(rig, bone))
                {
                    shift += rig.BindPos[v] - Vector3.TransformPosition(rig.Vertices[v], rig.TrophyToRig);
                    n++;
                }
                if (n > 0) at += shift / n;
            }
            return Vector3.TransformPosition(at, rig.InvBind[bone] * world[bone]);
        }

        // the head's size: how far from its posed middle 95% of the vertices the head bone alone carries lie (the rest: a
        // pirate's crest, Dark Samus's spikes); 0 without any. (Not the median: a Samus helmet's hidden face inside counts.)
        public static float HeadRadius(TrophyRig rig, Matrix4[] world, int bone, Vector3 center)
        {
            Matrix4 skin = rig.InvBind[bone] * world[bone];
            var d = new List<float>();
            foreach (int v in OwnVertices(rig, bone))
            {
                Vector3 bind = rig.BindPos?[v] ?? Vector3.TransformPosition(rig.Vertices[v], rig.TrophyToRig);
                d.Add((Vector3.TransformPosition(bind, skin) - center).Length);
            }
            if (d.Count == 0) return 0;
            d.Sort();
            return d[Math.Min(d.Count - 1, d.Count * 95 / 100)];
        }

        private static IEnumerable<int> OwnVertices(TrophyRig rig, int bone)
        {
            for (int v = 0; v < rig.Vertices.Length; v++)
            {
                if (rig.Hidden.Length > v && rig.Hidden[v]) continue;
                for (int k = 0; k < 4; k++)
                {
                    if (rig.Bones[v * 4 + k] == bone && rig.Weights[v * 4 + k] >= 0.99f)
                    {
                        yield return v;
                        break;
                    }
                }
            }
        }

        // the head close-up's camera (rig space, y up): looking at the head's middle along its own facing (level), turned
        // HeadTurn to its left and HeadRise above; the head's middle lands in the middle of the picture (the icon's square)
        public static (Vector3 Eye, Vector3 Target) HeadCamera(Vector3 center, Vector3 facing, float radius, float fovY)
        {
            Vector3 f = new(facing.X, 0, facing.Z);
            f = f.LengthSquared > 1e-8f ? f.Normalized() : -Vector3.UnitZ; // (the rig faces -Z)
            Vector3 left = Vector3.Cross(Vector3.UnitY, f);
            float turn = HeadTurn * MathF.PI / 180f, rise = HeadRise * MathF.PI / 180f;
            Vector3 dir = (f * MathF.Cos(turn) + left * MathF.Sin(turn)) * MathF.Cos(rise) + Vector3.UnitY * MathF.Sin(rise);
            // the round window's radius: the inner rim (50.5 of the 128 px icon) of the square (106 px), of the picture's half height
            float window = 50.5f / 53f * HeadW / HeadH;
            float dist = MathF.Max(radius, 0.05f) / (MathF.Tan(fovY * MathF.PI / 360f) * window * HeadFill);
            return (center + dir * dist, center);
        }

        // ---- dark pictures lifted (v2): a picture whose body's mean brightness is under LiftBelow is brightened to LiftTo
        // by a gamma on its brightness alone (dark parts lifted most, colours and glows kept); brighter pictures untouched.
        // Each picture on its own: Echoes' Dark Samus is lifted, the Phazon Suit's portrait but not its brighter close-up ----

        private const float LiftBelow = 0.2f, LiftTo = 0.27f;

        // RGBA, alpha = the body; the gamma it was given (1 = left as is). minGamma caps the lift (the stand-ins' low-poly
        // Dark Samus turns vivid purple at the full lift)
        public static float Lift(byte[] px, float minGamma = 0.3f)
        {
            var hist = new int[256];
            int n = 0;
            for (int i = 0; i < px.Length; i += 4)
            {
                if (px[i + 3] >= 128) hist[Luma(px, i)]++;
                n += px[i + 3] >= 128 ? 1 : 0;
            }
            if (n == 0) return 1;
            float Mean(float g)
            {
                double s = 0;
                for (int l = 0; l < 256; l++) if (hist[l] > 0) s += hist[l] * Math.Pow(l / 255.0, g);
                return (float)(s / n);
            }
            if (Mean(1) >= LiftBelow) return 1;
            float lo = minGamma, hi = 1f; // the mean falls as the gamma rises
            for (int it = 0; it < 24; it++)
            {
                float mid = (lo + hi) / 2;
                if (Mean(mid) > LiftTo) lo = mid; else hi = mid;
            }
            float gamma = (lo + hi) / 2;
            // per brightness: the factor that takes it to its lifted brightness, on all three colours
            var gain = new float[256];
            for (int l = 1; l < 256; l++) gain[l] = (float)(Math.Pow(l / 255.0, gamma) * 255 / l);
            for (int i = 0; i < px.Length; i += 4)
            {
                float k = gain[Luma(px, i)];
                if (k <= 0) continue;
                px[i] = (byte)Math.Min(255, (int)(px[i] * k + 0.5f));
                px[i + 1] = (byte)Math.Min(255, (int)(px[i + 1] * k + 0.5f));
                px[i + 2] = (byte)Math.Min(255, (int)(px[i + 2] * k + 0.5f));
            }
            return gamma;
        }

        private static int Luma(byte[] px, int i) => Math.Min(255, (int)(0.299f * px[i] + 0.587f * px[i + 1] + 0.114f * px[i + 2] + 0.5f));
    }
}
