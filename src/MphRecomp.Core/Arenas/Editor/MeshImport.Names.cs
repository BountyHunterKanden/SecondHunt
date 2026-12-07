using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using MphRead;
using OpenTK.Mathematics;

namespace MphRecomp.Arenas.Editor
{
    // Map maker survey batch 3 (docs/MAP_EDITOR.md 10d): Blender object names as markers, Blender lamps as lights, and the
    // file's own credit line. An Empty (an object with no shape) named "spawn", "pickup_missile", "pad_a" ... becomes that
    // marker at its origin, facing the way it faces; a mesh object with such a name becomes the marker at its box (its
    // shape is left out). A name counts only when every word in it means something ("light_fixture" stays a shape), and a
    // pad / teleporter mesh only with its "to_<tag>" partner, so ordinary objects aren't swallowed by accident. Blender's
    // lamps (glTF KHR_lights_punctual, Collada lights) become light markers whatever their names. Everything goes into
    // Things, which the editor places with the import like a Quake map's entities.
    public static partial class MeshImport
    {
        // the last Load's credit text from the file itself: glTF asset.copyright (Blender's export "Copyright" field),
        // Collada's contributor author / copyright, a Quake map's worldspawn message and author; "" when it has none
        // (9.2 F: cleaned and capped, MapLicence.CreditMax characters, no control characters)
        public static string Credit { get => s_credit; private set => s_credit = MapLicence.Clean(value, MapLicence.CreditMax); }
        static string s_credit = "";
        // 9.2 H: a Quake map's worldspawn title (message), cleaned; "" for other files
        public static string QuakeTitle { get; private set; } = "";
        // the last Load's notes on names that looked like markers but weren't ("pickup_banana: no such pickup")
        public static readonly List<string> NameNotes = new();
        // the names read as markers, for the editor's message
        public static readonly List<string> NamedMarkers = new();
        // each Thing's key for re-importing (MapEditorScreen.Reimport): the Blender name, or kind + item + spot for a
        // Quake entity; unique within one Load
        public static readonly Dictionary<MapMarker, string> ThingKeys = new(ReferenceEqualityComparer.Instance);

        // an Empty or a lamp the readers found (file units, Y up, after the node transforms)
        sealed class Spot
        {
            public string Name = "";
            public Vector3 At, Forward = Vector3.UnitZ, Size = new(2);
            public int Lamp = -1;              // MapLighting type for a lamp, -1 = an Empty
            public Vector3 Color = Vector3.One;
            public float Range, Cone;          // a lamp's range (0 = none given) and a spot's half angle (degrees)
        }

        static readonly List<Spot> _spots = new();

        static void ClearNames()
        {
            _spots.Clear();
            NameNotes.Clear();
            NamedMarkers.Clear();
            ThingKeys.Clear();
            Credit = "";
            QuakeTitle = "";
        }

        // an Empty's spot from its node transform: the origin, the facing (Blender's -Y at no turn, glTF's +Z after the
        // Y-up turn: the way a character faces the Front view) and its size (an Empty's cube is 2 across at scale 1)
        static Spot EmptySpot(string name, Matrix4 world, Vector3 localForward)
        {
            Vector3 at = Vector3.TransformPosition(Vector3.Zero, world);
            Vector3 f = Vector3.TransformVector(localForward, world);
            var size = new Vector3(Vector3.TransformVector(Vector3.UnitX, world).Length, Vector3.TransformVector(Vector3.UnitY, world).Length,
                Vector3.TransformVector(Vector3.UnitZ, world).Length) * 2;
            return new Spot { Name = name, At = at, Forward = f, Size = size };
        }

        static void AddEmpty(string name, Matrix4 world, Vector3 localForward) => _spots.Add(EmptySpot(name, world, localForward));

        static void AddLamp(string name, Matrix4 world, Vector3 localDir, int type, Vector3 color, float range, float cone)
        {
            Spot s = EmptySpot(name, world, localDir);
            (s.Lamp, s.Color, s.Range, s.Cone) = (type, color, range, cone);
            _spots.Add(s);
        }

        // ---- the name's meaning ----

        sealed class NameMeaning
        {
            public string Kind = "";
            public int Item;                // ItemType for a pickup, the team for a flag, the colour for a light, the volume type
            public string Tag = "";         // pad / tele / to: the tag pairing them
            public bool Target;             // a "to_<tag>" landing / exit spot
            public int LightType = MapLighting.PointType;
            public float Reach;             // a light's reach in file units (0 = the default)
        }

        static readonly (string Word, ItemType Item)[] PickupWords =
        {
            ("health", ItemType.HealthMedium), ("healthmedium", ItemType.HealthMedium), ("mediumhealth", ItemType.HealthMedium),
            ("healthsmall", ItemType.HealthSmall), ("smallhealth", ItemType.HealthSmall),
            ("healthbig", ItemType.HealthBig), ("bighealth", ItemType.HealthBig), ("healthlarge", ItemType.HealthBig),
            ("missile", ItemType.MissileSmall), ("missiles", ItemType.MissileSmall), ("missilesmall", ItemType.MissileSmall), ("smallmissiles", ItemType.MissileSmall),
            ("missilebig", ItemType.MissileBig), ("bigmissile", ItemType.MissileBig), ("bigmissiles", ItemType.MissileBig), ("missilesbig", ItemType.MissileBig),
            ("ua", ItemType.UASmall), ("uasmall", ItemType.UASmall), ("smallua", ItemType.UASmall), ("ammo", ItemType.UASmall),
            ("uabig", ItemType.UABig), ("bigua", ItemType.UABig), ("ammobig", ItemType.UABig),
            ("voltdriver", ItemType.VoltDriver), ("volt", ItemType.VoltDriver), ("battlehammer", ItemType.Battlehammer),
            ("imperialist", ItemType.Imperialist), ("judicator", ItemType.Judicator), ("magmaul", ItemType.Magmaul),
            ("shockcoil", ItemType.ShockCoil), ("affinity", ItemType.AffinityWeapon), ("affinityweapon", ItemType.AffinityWeapon),
            ("omega", ItemType.OmegaCannon), ("omegacannon", ItemType.OmegaCannon), ("doubledamage", ItemType.DoubleDamage),
            ("cloak", ItemType.Cloak), ("deathalt", ItemType.Deathalt),
        };

        // the pickup names as the guide lists them
        public static string PickupWordList => "health, health_small, health_big, missile, missile_big, ua, ua_big, voltdriver, battlehammer, "
            + "imperialist, judicator, magmaul, shockcoil, affinity, omega, doubledamage, cloak, deathalt";

        // what an object's name means, or null for an ordinary object; why = a note when the first word is a marker word
        // but the rest isn't understood
        static NameMeaning? Meaning(string name, out string? why)
        {
            why = null;
            string low = name.ToLowerInvariant().Trim();
            int dot = low.LastIndexOf('.');
            if (dot > 0 && low[(dot + 1)..].All(char.IsDigit)) low = low[..dot];   // Blender's .001 on duplicates
            string[] words = new string(low.Select(ch => char.IsLetterOrDigit(ch) ? ch : ' ').ToArray()).Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (words.Length == 0) return null;
            string first = words[0].TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9');   // spawn1, pad2
            string[] rest = words[1..];
            string[] named = rest.Where(w => !w.All(char.IsDigit)).ToArray();   // numbering words left out (spawn_2)
            string tagged = string.Join("_", words[0].Length > first.Length ? rest.Prepend(words[0][first.Length..]) : rest);
            switch (first)
            {
            case "spawn" or "start" or "playerstart" or "spawnpoint":
                return named.Length == 0 ? new NameMeaning { Kind = MapMarker.Spawn } : null;
            case "pickup" or "item":
            {
                string joined = string.Concat(named);
                foreach ((string w, ItemType item) in PickupWords)
                {
                    if (w == joined) return new NameMeaning { Kind = MapMarker.Item, Item = (int)item };
                }
                why = $"{name}: no pickup called \"{string.Join("_", named)}\" (pickups: {PickupWordList})";
                return null;
            }
            case "pad" or "jumppad":
                return new NameMeaning { Kind = MapMarker.Pad, Tag = tagged };
            case "tele" or "teleport" or "teleporter":
                return new NameMeaning { Kind = MapMarker.Tele, Tag = tagged };
            case "to" or "land" or "landing" or "exit":
                if (tagged.Length == 0) return null;
                return new NameMeaning { Kind = "", Target = true, Tag = tagged };
            case "light" or "lamp":
            {
                var m = new NameMeaning { Kind = MapMarker.Light };
                for (int i = 0; i < rest.Length; i++)
                {
                    string w = rest[i];
                    int colour = Array.FindIndex(MapLighting.Colors, c => c.Name.Equals(w, StringComparison.OrdinalIgnoreCase));
                    if (colour >= 0) m.Item = colour;
                    else if (w == "spot") m.LightType = MapLighting.SpotType;
                    else if (w == "sun") m.LightType = MapLighting.SunType;
                    else if (w.StartsWith("reach") && w.Length > 5 && float.TryParse(w[5..], NumberStyles.Float, CultureInfo.InvariantCulture, out float r)) m.Reach = r;
                    else if (w == "reach" && i + 1 < rest.Length && float.TryParse(rest[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out float r2)) { m.Reach = r2; i++; }
                    else if (w.All(char.IsDigit)) continue;
                    else
                    {
                        why = $"{name}: \"{w}\" isn't a light word (colours {string.Join(" ", MapLighting.Colors.Select(c => c.Name.ToLowerInvariant()))}, spot, sun, reach12)";
                        return null;
                    }
                }
                return m;
            }
            case "flag":
            {
                string team = string.Concat(named);
                if (team is "orange" or "red" or "team0") return new NameMeaning { Kind = MapMarker.Flag, Item = 0 };
                if (team is "green" or "blue" or "team1") return new NameMeaning { Kind = MapMarker.Flag, Item = 1 };
                why = $"{name}: a flag needs its team (flag_orange or flag_green)";
                return null;
            }
            case "octolith" or "octo":
                return named.Length == 0 ? new NameMeaning { Kind = MapMarker.Octo } : null;
            case "drop" or "dropoff":
                return named.Length == 0 ? new NameMeaning { Kind = MapMarker.Drop } : null;
            case "node":
                return named.Length == 0 ? new NameMeaning { Kind = MapMarker.Node } : null;
            case "defend" or "defender":
                return named.Length == 0 ? new NameMeaning { Kind = MapMarker.Defend } : null;
            case "killzone":
                return named.Length == 0 ? new NameMeaning { Kind = MapMarker.Volume, Item = MapMarker.VolKill } : null;
            case "kill" when named.Length == 1 && named[0] == "zone":
                return new NameMeaning { Kind = MapMarker.Volume, Item = MapMarker.VolKill };
            case "nobots":
                return named.Length == 0 ? new NameMeaning { Kind = MapMarker.Volume, Item = MapMarker.VolNoBots } : null;
            }
            return null;
        }

        // the file's marker names -> Things. Mesh objects named as markers are taken out of raw (their box is the spot).
        // floors: the import's own up-facing triangles, to stand floor things on
        static void NameThings(List<(string Obj, string Mat, List<Vector3> Pos)> raw)
        {
            // every name in the file, for pairing pads with their "to_" spots
            var spots = new List<(Spot S, NameMeaning? M, bool Mesh)>();
            foreach (Spot s in _spots)
            {
                string? why = null;
                NameMeaning? m = s.Lamp >= 0 ? null : Meaning(s.Name, out why);
                if (s.Lamp < 0 && m == null)
                {
                    if (why != null) NameNotes.Add(why);
                    continue;
                }
                spots.Add((s, m, false));
            }
            var meshNames = new Dictionary<string, NameMeaning>();
            foreach (string obj in raw.Select(r => r.Obj).Distinct())
            {
                if (Meaning(obj, out string? why) is NameMeaning m) meshNames[obj] = m;
                else if (why != null) NameNotes.Add(why + " (kept as a shape)");
            }
            var targets = new HashSet<string>(spots.Where(s => s.M?.Target == true).Select(s => s.M!.Tag));
            foreach (NameMeaning m in meshNames.Values) if (m.Target) targets.Add(m.Tag);
            foreach ((string obj, NameMeaning m) in meshNames.ToList())
            {
                // a mesh called pad / tele counts only with its partner: "pad_floor" with no "to_floor" is a shape
                if (m.Kind is MapMarker.Pad or MapMarker.Tele && !targets.Contains(m.Tag)) meshNames.Remove(obj);
            }
            foreach ((string obj, NameMeaning m) in meshNames)
            {
                Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
                foreach ((string o, _, List<Vector3> pos) in raw)
                {
                    if (o != obj) continue;
                    foreach (Vector3 p in pos)
                    {
                        lo = Vector3.ComponentMin(lo, p);
                        hi = Vector3.ComponentMax(hi, p);
                    }
                }
                if (lo.X > hi.X) continue;
                bool hangs = m.Kind == MapMarker.Light;
                var s = new Spot { Name = obj, At = hangs ? (lo + hi) / 2 : new Vector3((lo.X + hi.X) / 2, lo.Y, (lo.Z + hi.Z) / 2), Size = hi - lo };
                spots.Add((s, m, true));
            }
            raw.RemoveAll(r => meshNames.ContainsKey(r.Obj));

            var floors = Floors(raw);
            Dictionary<string, Spot> to = spots.Where(s => s.M?.Target == true).GroupBy(s => s.M!.Tag).ToDictionary(g => g.Key, g => g.First().S);
            var used = new HashSet<string>();
            foreach ((Spot s, NameMeaning? m, bool mesh) in spots)
            {
                if (m?.Target == true) continue;
                MapMarker t;
                if (s.Lamp >= 0) t = LampMarker(s);
                else
                {
                    t = new MapMarker { Kind = m!.Kind, ItemType = m.Item };
                    Vector3 at = m.Kind is MapMarker.Light or MapMarker.Volume || mesh ? s.At : Drop(floors, s.At);
                    (t.X, t.Y, t.Z) = (at.X, at.Y, at.Z);
                    t.Yaw = YawOf(s.Forward);
                    if (m.Kind == MapMarker.Light)
                    {
                        t.LightType = m.LightType;
                        t.Radius = m.Reach > 0 ? m.Reach : MapLighting.DefaultRadius;
                        t.Power = 1;
                        if (m.LightType != MapLighting.PointType) AimLight(t, s.Forward);
                    }
                    else if (m.Kind == MapMarker.Volume)
                    {
                        Vector3 size = mesh ? s.Size : Vector3.ComponentMax(s.Size, new Vector3(0.5f));
                        (t.SX, t.SY, t.SZ) = (size.X, size.Y, size.Z);
                        if (!mesh) t.Y -= size.Y / 2;   // an Empty's box is round its origin; a volume stands on its bottom
                        t.Yaw = 0;
                    }
                    else if (m.Kind is MapMarker.Pad or MapMarker.Tele)
                    {
                        Vector3 land = to.TryGetValue(m.Tag, out Spot? dest) ? Drop(floors, dest.At) : at;
                        (t.TX, t.TY, t.TZ) = (land.X, land.Y, land.Z);
                        if (m.Kind == MapMarker.Tele && dest != null) t.Yaw = YawOf(dest.Forward);
                        if (dest == null && m.Tag.Length > 0) NameNotes.Add($"{s.Name}: no \"to_{m.Tag}\" spot, so it lands on itself (pick it and set the landing)");
                    }
                }
                Things.Add(t);
                string key = s.Name;
                for (int n = 2; used.Contains(key); n++) key = $"{s.Name} ({n})";
                used.Add(key);
                ThingKeys[t] = "name:" + key;
                NamedMarkers.Add(s.Name);
            }
        }

        // a Blender lamp as a light: its colour (the nearest of the map's), reach (its range, else the default), a spot's
        // cone and aim, a sun's way
        static MapMarker LampMarker(Spot s)
        {
            Vector3 c = s.Color;
            float top = MathF.Max(c.X, MathF.Max(c.Y, c.Z));
            c = top > 0 ? c / top : Vector3.One;
            int colour = 0;
            float bestD = float.MaxValue;
            for (int i = 0; i < MapLighting.Colors.Length; i++)
            {
                float d = (MapLighting.Colors[i].Color - c).LengthSquared;
                if (d < bestD) (bestD, colour) = (d, i);
            }
            var m = new MapMarker
            {
                Kind = MapMarker.Light, ItemType = colour, X = s.At.X, Y = s.At.Y, Z = s.At.Z, LightType = s.Lamp,
                Radius = s.Range > 0 ? s.Range : MapLighting.DefaultRadius, Power = 1,
            };
            if (s.Lamp != MapLighting.PointType) AimLight(m, s.Forward);
            if (s.Lamp == MapLighting.SpotType && s.Cone > 0) m.Cone = MapLighting.Cones.OrderBy(k => MathF.Abs(k - s.Cone)).First();
            return m;
        }

        // a spot / sun's way (Y up): Yaw like a start point's facing, Pitch up from level
        static void AimLight(MapMarker m, Vector3 dir)
        {
            if (dir.LengthSquared < 1e-12f) dir = -Vector3.UnitY;
            dir = dir.Normalized();
            m.Yaw = MathF.Atan2(dir.X, -dir.Z);
            m.Pitch = MathF.Asin(Math.Clamp(dir.Y, -1, 1));
        }

        // a marker's Yaw faces (sin, 0, -cos)
        static float YawOf(Vector3 f)
        {
            if (f.X * f.X + f.Z * f.Z < 1e-12f) return 0;
            float yaw = MathF.Atan2(f.X, -f.Z);
            return yaw < 0 ? yaw + MathF.Tau : yaw;
        }

        static List<(Vector3 A, Vector3 B, Vector3 C)> Floors(List<(string Obj, string Mat, List<Vector3> Pos)> raw)
        {
            var floors = new List<(Vector3, Vector3, Vector3)>();
            foreach ((_, string mat, List<Vector3> pos) in raw)
            {
                int flags = Material(mat, null).Flags;
                if ((flags & (FlagNoClip | FlagWater)) != 0) continue;
                for (int i = 0; i + 2 < pos.Count; i += 3)
                {
                    Vector3 n = Vector3.Cross(pos[i + 1] - pos[i], pos[i + 2] - pos[i]);
                    if (n.Y > 0.3f * n.Length) floors.Add((pos[i], pos[i + 1], pos[i + 2]));
                }
            }
            return floors;
        }

        // the floor under p, at most 2 file units down (an Empty set on the floor in Blender sits on it, or a little over)
        static Vector3 Drop(List<(Vector3 A, Vector3 B, Vector3 C)> floors, Vector3 p)
        {
            float best = float.MinValue, top = p.Y + 0.25f;
            foreach ((Vector3 a, Vector3 b, Vector3 c) in floors)
            {
                float d = (b.Z - c.Z) * (a.X - c.X) + (c.X - b.X) * (a.Z - c.Z);
                if (MathF.Abs(d) < 1e-9f) continue;
                float u = ((b.Z - c.Z) * (p.X - c.X) + (c.X - b.X) * (p.Z - c.Z)) / d;
                float v = ((c.Z - a.Z) * (p.X - c.X) + (a.X - c.X) * (p.Z - c.Z)) / d;
                if (u < -1e-4f || v < -1e-4f || u + v > 1 + 1e-4f) continue;
                float y = u * a.Y + v * b.Y + (1 - u - v) * c.Y;
                if (y <= top && y > best && y >= p.Y - 2) best = y;
            }
            return best > float.MinValue ? new Vector3(p.X, best, p.Z) : p;
        }

        // a key's coordinate: rounded to the key's 0.01 and never "-0" (a spot on an axis keeps one key whatever its sign)
        public static float KeyCoord(float v) => MathF.Round(v, 2) + 0f;

        static float K(float v) => KeyCoord(v);

        // keys for the Things that have none yet (Quake entities): kind, item and spot in the file, unique
        static void KeyThings()
        {
            var used = new HashSet<string>(ThingKeys.Values);
            foreach (MapMarker t in Things)
            {
                if (ThingKeys.ContainsKey(t)) continue;
                string key = FormattableString.Invariant($"{t.Kind}{t.ItemType}@{K(t.X):0.##};{K(t.Y):0.##};{K(t.Z):0.##}");
                string k = key;
                for (int n = 2; used.Contains(k); n++) k = $"{key} ({n})";
                used.Add(k);
                ThingKeys[t] = k;
            }
        }

        // a Quake map's worldspawn "message" (its title) and an author key, as its credit
        static void QuakeCredit(List<QuakeEnt> ents)
        {
            QuakeEnt? world = ents.FirstOrDefault(e => e.Class == "worldspawn");
            if (world == null) return;
            string Key(params string[] names) => names.Select(n => world.Keys.TryGetValue(n, out string? v) ? v.Trim() : "").FirstOrDefault(v => v.Length > 0) ?? "";
            string title = Key("message").Replace("\\n", " ").Replace('\n', ' ').Trim();
            string author = Key("author", "_author", "mapauthor", "_mapauthor", "_creator");
            QuakeTitle = MapLicence.Clean(title, MapLicence.CreditMax);
            Credit = title.Length > 0 && author.Length > 0 ? $"{title} by {author}" : title.Length > 0 ? title : author.Length > 0 ? $"by {author}" : "";
        }
    }
}
