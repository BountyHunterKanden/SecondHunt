using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using OpenTK.Mathematics;

namespace MphRecomp.Frontend
{
    // The menus' arena backdrop's camera per arena (LOOK > MENUS ARENA BACKGROUND, owner 2026-11-20: "a fixed shot from a
    // chosen position"). The owner takes them in the dev launcher's MENU BACKGROUND SHOTS (owner 11-20: "a dev entry for
    // me to go in every map and free cam fly and press a button", CampaignRenderer.MenuShotPick.cs), saved to
    // <data>/menu_shots.json; those win over the built-in Shots below. An arena with neither is seen from one of its
    // player spawns, a little behind and above it, looking along it.
    // A picked shot can carry a depth of field (owner 2026-11-21: "a depth of field setting in the menu background shot
    // picker ... only if that depth of field will apply when the actual map is displayed live on menu"): "focus", the
    // distance in world units that stays sharp, "blur", 0 (none) to MaxBlur, and "range" (owner 11-21 "yes add range":
    // "the area that can be in focus is really narrow"), how much nearer and farther than focus stays sharp too, 0 (only
    // focus; a file from before has none) to MaxRange. The backdrop draws it live (CampaignRenderer.Dof.cs), so the
    // menus' blur behind the pages has it too.
    public static class MenuBackdropShots
    {
        public const float Fov = 60;
        public const float SpawnEyeUp = 1.4f, SpawnEyeBack = 1.5f, SpawnLookDown = 0.12f;
        public const float MinFocus = 0.5f, MaxFocus = 300, DefaultFocus = 12, MaxBlur = 10, MaxRange = 50;

        // room name -> eye, target (world units), vertical FOV in degrees, depth of field (Blur 0 = none). The owner's picks
        // from the dev picker, every arena in the backdrop's pool (27 retail + 11 imported; Odin menu_shots.json pulled
        // 2026-11-30, owner: "i have completed all picks for the map backgrounds"), so every install has them. A
        // menu_shots.json on the device still wins (the picker keeps working); an arena added later falls back to a spawn.
        readonly record struct Shot(Vector3 Eye, Vector3 Target, float Fov, float Focus = DefaultFocus, float Blur = 0, float Range = 0);
        static readonly Dictionary<string, Shot> Shots = new(StringComparer.OrdinalIgnoreCase)
        {
            ["MP1 SANCTORUS"] = new(new(8.3314705f, 5.889677f, -14.281811f), new(7.818025f, 5.7876906f, -13.42977f), 59.27524f, 20.218544f, 3f, 3f),
            ["MP2 HARVESTER"] = new(new(27.441746f, 35.980286f, 65.4764f), new(26.920538f, 35.599117f, 64.71282f), 66.6932f, 51.794872f, 4f, 30f),
            ["MP3 PROVING GROUND"] = new(new(-5.7734575f, 10.375659f, 18.65075f), new(-5.488759f, 10.097439f, 17.733395f), 86.3558f, 27.571507f, 4f, 20f),
            ["MP4 HIGHGROUND - EXPANDED"] = new(new(-8.592208f, 21.209993f, 11.305048f), new(-8.066502f, 20.886396f, 10.518334f), 87.34645f, 37.778248f, 4f, 30f),
            ["MP4 HIGHGROUND"] = new(new(5.2075586f, 5.2033525f, -0.6681523f), new(4.7174854f, 5.6409535f, 0.0857268f), 88.97961f, 17.0017f, 3f, 12f),
            ["MP5 FUEL SLUICE"] = new(new(-7.0296435f, 1.3698264f, 0.08632287f), new(-6.030701f, 1.3255185f, 0.07403257f), 52.003952f, 16.878809f, 1f, 5f),
            ["MP6 HEADSHOT"] = new(new(-52.04926f, 46.409744f, 24.896315f), new(-51.153664f, 46.13092f, 24.549665f), 96.972824f, 36.956272f, 4f, 12f),
            ["MP7 PROCESSOR CORE"] = new(new(5.0537066f, 9.155195f, -9.140034f), new(4.63381f, 8.989532f, -8.247709f), 110f, 22.680647f, 5f, 20f),
            ["MP8 FIRE CONTROL"] = new(new(8.13962f, 16.072193f, 7.529036f), new(7.4135513f, 15.829025f, 6.8858457f), 92.09996f, 28.031216f, 4f, 20f),
            ["MP9 CRYOCHASM"] = new(new(19.870184f, 40.182697f, -33.306206f), new(19.502876f, 39.8302f, -32.44549f), 85.56508f, 19.070055f, 4f, 12f),
            ["MP10 OVERLOAD"] = new(new(-13.49888f, 10.790032f, 5.422673f), new(-12.687263f, 10.565971f, 4.8831615f), 60f, 33.78043f, 4f, 20f),
            ["MP11 BREAKTHROUGH"] = new(new(20.516678f, 2.9855402f, 1.2239785f), new(19.522123f, 3.0154274f, 1.1241359f), 72.64547f, 24.66013f, 4f, 20f),
            ["MP12 SIC TRANSIT"] = new(new(9.7908745f, 14.796599f, 16.212458f), new(9.136642f, 14.520308f, 15.508438f), 60f, 5.219669f, 4f, 12f),
            ["MP13 ACCELERATOR"] = new(new(-1.671234f, 30.405035f, -8.875132f), new(-1.4234066f, 29.631296f, -8.292115f), 96.349686f, 27.096613f, 2f, 12f),
            ["MP14 OUTER REACH"] = new(new(31.176666f, 24.691824f, 15.66425f), new(30.35271f, 24.265106f, 15.291411f), 60f, 28.425835f, 4f, 3f),
            ["CTF1 FAULT LINE - EXPANDED"] = new(new(16.754133f, 3.38129f, -5.7591224f), new(15.861615f, 3.546274f, -5.3393707f), 87.29537f, 32.33121f, 2f, 20f),
            ["CTF1_FAULT LINE"] = new(new(-57.15923f, 22.329779f, 4.3398814f), new(-56.264454f, 22.177294f, 3.920208f), 78.360245f, 34.6676f, 2f, 20f),
            ["AD1 TRANSFER LOCK BT"] = new(new(45.676502f, 20.545137f, -26.956795f), new(45.360493f, 20.078205f, -26.130894f), 71.9515f, 82.537476f, 4f, 50f),
            ["AD1 TRANSFER LOCK DM"] = new(new(8.416125f, 19.518106f, 11.85989f), new(7.4965353f, 19.31326f, 11.524641f), 62.98083f, 37.964725f, 2f, 12f),
            ["AD2 MAGMA VENTS"] = new(new(-26.616318f, 0.43249762f, 7.721691f), new(-25.751553f, 0.83119047f, 7.416364f), 84.340675f),
            ["AD2 ALINOS PERCH"] = new(new(-11.499245f, 13.917433f, 7.8748507f), new(-10.551646f, 13.829994f, 7.5675864f), 81.00954f, 15.511992f, 3f, 3f),
            ["UNIT1 ALINOS LANDFALL"] = new(new(61.72023f, 2.7756305f, -18.62174f), new(62.59374f, 3.1656594f, -18.330431f), 83.69068f, 37.58099f, 3f, 20f),
            ["UNIT2 LANDING BAY"] = new(new(19.451984f, 5.512639f, 2.5228782f), new(18.519526f, 5.4933662f, 2.1621146f), 95.68886f, 44.457672f, 2f, 30f),
            ["UNIT 3 VESPER STARPORT"] = new(new(21.276728f, 1.2863907f, 15.630361f), new(20.36373f, 1.3247429f, 15.224205f), 95.972824f, 13.187875f, 4f, 8f),
            ["UNIT 4 ARCTERRA BASE"] = new(new(-12.733711f, 36.826466f, 15.96992f), new(-12.222418f, 36.20911f, 15.372048f), 84.7058f, 19.631378f, 4f, 8f),
            ["Gorea Prison"] = new(new(-13.026794f, 45.078316f, 8.892875f), new(-12.272571f, 44.71491f, 8.345992f), 61.68183f, 17.792896f, 4f),
            ["E3 FIRST HUNT"] = new(new(9.658372f, 0.79066855f, -1.672097f), new(8.783735f, 0.95487857f, -1.2159768f), 92.99893f, 25.441902f, 2f, 20f),
            ["ECHOES SIDEHOPPER STATION"] = new(new(112.908035f, 26.563189f, -25.52971f), new(112.142006f, 26.548332f, -24.88708f), 72.37225f),
            ["ECHOES SPIRES"] = new(new(-20.62155f, 15.675013f, 73.91447f), new(-20.459908f, 15.561764f, 72.934135f), 60f, 180.16292f, 1f, 50f),
            ["ECHOES CROSSFIRE CHAOS"] = new(new(-7.042976f, 5.91526f, -31.986843f), new(-6.567076f, 5.6294346f, -31.155085f), 110f, 24.714418f, 3f, 12f),
            ["ECHOES PIPELINE"] = new(new(36.210556f, 5.5856295f, 6.94389f), new(36.592052f, 5.6161847f, 6.020025f), 83.02265f, 24.563936f, 7f, 20f),
            ["ECHOES SPIDER COMPLEX"] = new(new(-10.642863f, 11.853377f, 18.188131f), new(-10.090586f, 11.549789f, 17.411715f), 99.00689f, 18.33061f, 3f, 8f),
            ["ECHOES SHOOTING GALLERY"] = new(new(4.8044786f, 8.933753f, 17.567955f), new(4.2748733f, 8.7504425f, 16.739756f), 72.66312f, 22.163805f, 1f, 8f),
            ["ECHOES MINING PLAZA"] = new(new(-215.59625f, -6.6233096f, 29.091314f), new(-214.62462f, -6.5002003f, 29.293268f), 55.04071f, 24.303665f, 2f, 12f),
            ["PRIME MAIN QUARRY"] = new(new(54.723175f, 11.079954f, -50.491833f), new(55.452564f, 11.327524f, -49.854103f), 71.69803f, 35.524765f, 4f, 30f),
            ["PRIME MONITOR STATION"] = new(new(149.08305f, 14.316816f, 147.97725f), new(148.60867f, 14.556313f, 148.82437f), 68.679146f, 19.085749f, 4f, 8f),
            ["PRIME PHENDRANA SHORELINES"] = new(new(-36.054188f, -0.41818985f, 93.42498f), new(-36.831383f, -0.11054379f, 92.87605f), 67.3681f, 24.34554f, 3f, 8f),
            ["ECHOES MAIN GYRO CHAMBER"] = new(new(44.858845f, 6.022753f, -145.72437f), new(44.516136f, 5.619678f, -146.57294f), 87.04459f, 21.957287f, 3f, 8f),
        };

        // the shots taken with the dev picker: <data>/menu_shots.json, {"<room>": {"eye": [x, y, z], "target": [x, y, z], "fov": f}}
        public const string FileName = "menu_shots.json";
        static Dictionary<string, (Vector3 Eye, Vector3 Target, float Fov)> _picked = new(StringComparer.OrdinalIgnoreCase);
        static Dictionary<string, (float Focus, float Blur, float Range)> _pickedDof = new(StringComparer.OrdinalIgnoreCase);

        public static bool HasShot(string arena) => _picked.ContainsKey(arena) || Shots.ContainsKey(arena);
        public static int PickedCount => _picked.Count;

        // (re)reads <dir>/menu_shots.json; a missing or broken file is no picks
        public static void LoadPicked(string? dir)
        {
            var picked = new Dictionary<string, (Vector3, Vector3, float)>(StringComparer.OrdinalIgnoreCase);
            var dof = new Dictionary<string, (float, float, float)>(StringComparer.OrdinalIgnoreCase);
            try
            {
                string path = Path.Combine(dir ?? "", FileName);
                if (dir != null && File.Exists(path) && JsonNode.Parse(File.ReadAllText(path)) is JsonObject all)
                {
                    foreach (var kv in all)
                    {
                        if (kv.Value is not JsonObject o || Vec(o["eye"]) is not Vector3 eye || Vec(o["target"]) is not Vector3 target) continue;
                        float fov = o["fov"] is JsonValue f && f.TryGetValue(out float fv) ? fv : Fov;
                        float blur = o["blur"] is JsonValue b && b.TryGetValue(out float bv) ? Math.Clamp(bv, 0, MaxBlur) : 0;
                        float focus = o["focus"] is JsonValue fo && fo.TryGetValue(out float fcv) ? Math.Clamp(fcv, MinFocus, MaxFocus) : DefaultFocus;
                        float range = o["range"] is JsonValue ra && ra.TryGetValue(out float rv) ? Math.Clamp(rv, 0, MaxRange) : 0;
                        if (blur > 0) dof[kv.Key] = (focus, blur, range); // (a file from before has none)
                        picked[kv.Key] = (eye, target, fov);
                    }
                }
            }
            catch (Exception)
            {
            }
            _picked = picked;
            _pickedDof = dof;
        }

        // a picked shot's depth of field; Blur 0 = none (no shot, a spawn's view, or none set)
        // (the device's menu_shots.json wins, as in For: a shot picked there without blur has none)
        public static (float Focus, float Blur, float Range) DofFor(string arena)
        {
            if (_picked.ContainsKey(arena)) return _pickedDof.TryGetValue(arena, out var d) ? d : (DefaultFocus, 0, 0);
            if (Shots.TryGetValue(arena, out Shot s) && s.Blur > 0)
            {
                return (Math.Clamp(s.Focus, MinFocus, MaxFocus), Math.Min(s.Blur, MaxBlur), Math.Clamp(s.Range, 0, MaxRange));
            }
            return (DefaultFocus, 0, 0);
        }

        // the same for the camera a backdrop was given (For): the picked or built-in shot it is, else none
        public static (float Focus, float Blur, float Range) DofFor((Vector3 Eye, Vector3 Target, float Fov) shot)
        {
            foreach (var kv in _picked)
            {
                if (kv.Value == shot) return DofFor(kv.Key);
            }
            foreach (var kv in Shots)
            {
                if (!_picked.ContainsKey(kv.Key) && (kv.Value.Eye, kv.Value.Target, kv.Value.Fov) == shot) return DofFor(kv.Key);
            }
            return (DefaultFocus, 0, 0);
        }

        static Vector3? Vec(JsonNode? n) => n is JsonArray { Count: 3 } a
            && a[0] is JsonValue x && x.TryGetValue(out float fx) && a[1] is JsonValue y && y.TryGetValue(out float fy)
            && a[2] is JsonValue z && z.TryGetValue(out float fz) ? new Vector3(fx, fy, fz) : null;

        // the dev picker's SHOT: this arena's camera into <dir>/menu_shots.json (replacing its last one); the file's count
        public static int SavePicked(string dir, string arena, Vector3 eye, Vector3 target, float fov, float focus = DefaultFocus,
            float blur = 0, float range = 0)
        {
            LoadPicked(dir);
            _picked[arena] = (eye, target, fov);
            if (blur > 0) _pickedDof[arena] = (Math.Clamp(focus, MinFocus, MaxFocus), Math.Min(blur, MaxBlur), Math.Clamp(range, 0, MaxRange));
            else _pickedDof.Remove(arena);
            var all = new JsonObject();
            foreach (var kv in _picked)
            {
                var o = new JsonObject
                {
                    ["eye"] = new JsonArray(kv.Value.Eye.X, kv.Value.Eye.Y, kv.Value.Eye.Z),
                    ["target"] = new JsonArray(kv.Value.Target.X, kv.Value.Target.Y, kv.Value.Target.Z),
                    ["fov"] = kv.Value.Fov,
                };
                if (_pickedDof.TryGetValue(kv.Key, out var d))
                {
                    o["focus"] = d.Focus;
                    o["blur"] = d.Blur;
                    if (d.Range > 0) o["range"] = d.Range;
                }
                all[kv.Key] = o;
            }
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, FileName);
            File.WriteAllText(path + ".tmp", all.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            File.Move(path + ".tmp", path, overwrite: true);
            return _picked.Count;
        }

        // spawn >= 0: that spawn's view even if the arena has a shot (the preview sheet)
        public static (Vector3 Eye, Vector3 Target, float Fov) For(string arena, IReadOnlyList<(Vector3 Position, Vector3 Facing)> spawns, Random rng,
            int spawn = -1)
        {
            if (spawn < 0 && _picked.TryGetValue(arena, out var picked)) return picked;
            if (spawn < 0 && Shots.TryGetValue(arena, out Shot shot)) return (shot.Eye, shot.Target, shot.Fov);
            if (spawns.Count == 0) return (new Vector3(0, 5, 10), Vector3.Zero, Fov);
            return FromSpawn(spawns[spawn >= 0 ? spawn % spawns.Count : rng.Next(spawns.Count)]);
        }

        public static (Vector3 Eye, Vector3 Target, float Fov) FromSpawn((Vector3 Position, Vector3 Facing) spawn)
        {
            Vector3 flat = new(spawn.Facing.X, 0, spawn.Facing.Z);
            flat = flat.LengthSquared > 1e-6f ? flat.Normalized() : Vector3.UnitZ;
            Vector3 eye = spawn.Position + Vector3.UnitY * SpawnEyeUp - flat * SpawnEyeBack;
            Vector3 target = eye + flat * 10 - Vector3.UnitY * (10 * SpawnLookDown);
            return (eye, target, Fov);
        }
    }
}
