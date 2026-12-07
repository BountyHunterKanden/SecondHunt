using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using MphRead;
using OpenTK.Mathematics;

namespace MphRecomp.Arenas.Editor
{
    // E8 Quake entities (docs/MAP_EDITOR.md section 4): the point and brush entities of a Quake / Half-Life / Quake 2 / Quake 3
    // .map or .bsp turned into the map maker's markers. Player starts, pickups (item_* / weapon_* / ammo_*, matched to the
    // multiplayer pickups by what they do), lights (colour, reach, spots aimed at their target), doors (func_door: a door
    // object where the brush was), lifts (func_plat and up / down func_doors: a moving platform), teleporters
    // (trigger_teleport / misc_teleporter to their destination), jump pads (trigger_push aimed at a target), kill zones
    // (trigger_hurt doing 100 or more) and Capture flags. The rest (monsters, buttons, trains, sounds) are counted, not kept.
    public static partial class MeshImport
    {
        // the last Load's Quake entities as markers, in the pieces' units before the import's placement: a start point,
        // pickup, pad or teleporter's X Y Z (and TX TY TZ) on the floor under it, a light where it hangs. A door's SX / SY =
        // the Quake door's width and height (the editor picks the door type that fits once the import's scale is known);
        // a light's Radius = its Quake reach (in the pieces' units) and Power its Quake brightness (300 = 1), for thinning
        public static readonly List<MapMarker> Things = new();
        public static int ThingsLeftOut;   // entities of the last Load with no marker to stand for them

        // an entity: its keys and, for a brush entity, the box round its brushes (Quake units, Z up)
        sealed class QuakeEnt
        {
            public readonly Dictionary<string, string> Keys;
            public Vector3d Min = new(double.MaxValue), Max = new(double.MinValue);
            public QuakeEnt(Dictionary<string, string> keys) => Keys = keys;
            public bool HasBox => Min.X <= Max.X;
            public string Class => Keys.TryGetValue("classname", out string? c) ? c.ToLowerInvariant() : "";
            public void Add(Vector3d p)
            {
                Min = Vector3d.ComponentMin(Min, p);
                Max = Vector3d.ComponentMax(Max, p);
            }
        }

        // the brush entities that become a marker instead of their brushes (a door object stands where the door was)
        static bool QuakeReplaced(string cls) => cls.ToLowerInvariant() is "func_door" or "func_door_rotating" or "func_plat";

        static MapMarker Put(MapMarker m, Vector3 at, Vector3? target = null, Vector3? size = null)
        {
            (m.X, m.Y, m.Z) = (at.X, at.Y, at.Z);
            if (target is Vector3 t) (m.TX, m.TY, m.TZ) = (t.X, t.Y, t.Z);
            if (size is Vector3 s) (m.SX, m.SY, m.SZ) = (s.X, s.Y, s.Z);
            return m;
        }

        static Vector3 H(Vector3d p) => new Vector3((float)p.X, (float)p.Z, (float)-p.Y) * QuakeScale;

        static double Num(QuakeEnt e, string key, double fallback)
            => e.Keys.TryGetValue(key, out string? s) && double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : fallback;

        static double[] Nums(QuakeEnt e, string key)
            => e.Keys.TryGetValue(key, out string? s) ? s.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select(t => double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out double v) ? v : 0).ToArray() : Array.Empty<double>();

        static Vector3d? Origin(QuakeEnt e)
        {
            double[] o = Nums(e, "origin");
            return o.Length == 3 ? new Vector3d(o[0], o[1], o[2]) : null;
        }

        // "angle" (or "angles"' yaw) turns counter-clockwise from +X, seen from above; a marker's Yaw faces (sin, 0, -cos)
        static float QuakeYaw(QuakeEnt e)
        {
            double[] angles = Nums(e, "angles");
            double a = angles.Length == 3 ? angles[1] : Num(e, "angle", 0);
            return (float)MathHelper.DegreesToRadians(90 - a);
        }

        // a pickup's MphRead ItemType for a Quake item, or -1. Armour is health here, shells / nails / cells / bullets are
        // UA, rockets and grenades missiles; the weapons go by how they play (spread -> Shock Coil, rapid -> Volt Driver,
        // lobbed -> Magmaul, splash -> Battlehammer, hitscan -> Imperialist, beams -> Judicator, the BFG -> the Omega Cannon)
        static int QuakePickup(string cls, int flags)
        {
            bool big = (flags & 1) != 0;   // Quake's "large box" flag on ammo
            if (cls.StartsWith("weapon_"))
            {
                string w = cls[7..];
                return (int)(w switch
                {
                    "shotgun" or "supershotgun" or "sshotgun" => ItemType.ShockCoil,
                    "nailgun" or "supernailgun" or "machinegun" or "chaingun" or "hyperblaster" or "plasmagun" or "9mmar" or "mp5"
                        or "9mmhandgun" or "glock" or "nailgun2" => ItemType.VoltDriver,
                    "grenadelauncher" or "handgrenade" or "grenades" or "prox_launcher" or "satchel" or "snark" or "tripmine" => ItemType.Magmaul,
                    "rocketlauncher" or "rpg" => ItemType.Battlehammer,
                    "railgun" or "crossbow" or "357" or "python" => ItemType.Imperialist,
                    "lightning" or "gauss" or "egon" or "hornetgun" => ItemType.Judicator,
                    "bfg" => ItemType.OmegaCannon,
                    _ => ItemType.AffinityWeapon,
                });
            }
            if (cls.StartsWith("ammo_"))
            {
                return (int)(cls.Contains("rocket") || cls.Contains("grenade") || cls.Contains("rpg") ? ItemType.MissileSmall : ItemType.UASmall);
            }
            return (int)(cls switch
            {
                "item_health" => (flags & 1) != 0 ? ItemType.HealthSmall : (flags & 2) != 0 ? ItemType.HealthBig : ItemType.HealthMedium,
                "item_health_small" or "item_armor_shard" => ItemType.HealthSmall,
                "item_health_large" or "item_healthkit" or "item_armor1" or "item_armor_jacket" or "item_armor_combat" or "item_battery"
                    or "item_armor_green" => ItemType.HealthMedium,
                "item_health_mega" or "item_armor2" or "item_armorinv" or "item_armor_body" or "item_armor_yellow" or "item_armor_red"
                    or "item_power_shield" or "item_power_screen" => ItemType.HealthBig,
                "item_shells" or "item_spikes" or "item_cells" or "item_bullets" or "item_nails" => big ? ItemType.UABig : ItemType.UASmall,
                "item_rockets" or "item_grenades" => big ? ItemType.MissileBig : ItemType.MissileSmall,
                "item_artifact_super_damage" or "item_quad" => ItemType.DoubleDamage,
                "item_artifact_invisibility" or "item_invis" or "item_invisibility" => ItemType.Cloak,
                "item_artifact_invulnerability" or "item_invulnerability" or "item_haste" or "item_regen" or "item_enviro"
                    or "item_artifact_envirosuit" or "item_flight" or "item_battlesuit" => ItemType.Deathalt,
                _ => ItemType.None,
            });
        }

        // the entities as markers (Things), with the import's triangles to stand the floor things on
        static void QuakeThings(List<QuakeEnt> ents, List<(string Obj, string Mat, List<Vector3> Pos)> raw)
        {
            Things.Clear();
            ThingsLeftOut = 0;
            QuakeCredit(ents);   // survey batch 3: the map's title / author for the publish credits
            var named = new Dictionary<string, QuakeEnt>(StringComparer.OrdinalIgnoreCase);
            foreach (QuakeEnt e in ents)
            {
                if (e.Keys.TryGetValue("targetname", out string? tn)) named.TryAdd(tn, e);
            }
            Vector3d? Target(QuakeEnt e) => e.Keys.TryGetValue("target", out string? t) && named.TryGetValue(t, out QuakeEnt? to)
                ? Origin(to) ?? (to.HasBox ? (to.Min + to.Max) / 2 : null) : null;
            QuakeEnt? TargetEnt(QuakeEnt e) => e.Keys.TryGetValue("target", out string? t) && named.TryGetValue(t, out QuakeEnt? to) ? to : null;

            // the floors: solid triangles facing up, for dropping a thing onto the floor under it
            var floors = new List<(Vector3 A, Vector3 B, Vector3 C)>();
            foreach ((_, string mat, List<Vector3> pos) in raw)
            {
                if (mat.Contains("(noclip)") || mat.Contains("(water)") || mat.Contains("(lava)") || mat.Contains("(acid)")) continue;
                for (int i = 0; i + 2 < pos.Count; i += 3)
                {
                    Vector3 n = Vector3.Cross(pos[i + 1] - pos[i], pos[i + 2] - pos[i]);
                    if (n.Y > 0.3f * n.Length) floors.Add((pos[i], pos[i + 1], pos[i + 2]));
                }
            }
            // the highest floor under p, at most 512 units down (Quake origins float over the floor; Quake 1 items stand on it)
            Vector3 Drop(Vector3 p)
            {
                float best = float.MinValue, top = p.Y + 0.1f, reach = 512 * QuakeScale;
                foreach ((Vector3 a, Vector3 b, Vector3 c) in floors)
                {
                    float d = (b.Z - c.Z) * (a.X - c.X) + (c.X - b.X) * (a.Z - c.Z);
                    if (MathF.Abs(d) < 1e-9f) continue;
                    float u = ((b.Z - c.Z) * (p.X - c.X) + (c.X - b.X) * (p.Z - c.Z)) / d;
                    float v = ((c.Z - a.Z) * (p.X - c.X) + (a.X - c.X) * (p.Z - c.Z)) / d;
                    if (u < -1e-4f || v < -1e-4f || u + v > 1 + 1e-4f) continue;
                    float y = u * a.Y + v * b.Y + (1 - u - v) * c.Y;
                    if (y <= top && y > best && y >= p.Y - reach) best = y;
                }
                return best > float.MinValue ? new Vector3(p.X, best, p.Z) : p;
            }
            Vector3 BottomMiddle(QuakeEnt e) => H(new Vector3d((e.Min.X + e.Max.X) / 2, (e.Min.Y + e.Max.Y) / 2, e.Min.Z));
            Vector3 Size(QuakeEnt e) => new Vector3((float)(e.Max.X - e.Min.X), (float)(e.Max.Z - e.Min.Z), (float)(e.Max.Y - e.Min.Y)) * QuakeScale;

            // touching func_doors open together in Quake: one door object for the lot
            var doors = new List<QuakeEnt>();
            foreach (QuakeEnt e in ents.Where(e => e.Class is "func_door" or "func_door_rotating" && e.HasBox && !Vertical(e)))
            {
                QuakeEnt? with = doors.FirstOrDefault(d => d.Min.X <= e.Max.X + 1 && d.Max.X >= e.Min.X - 1 && d.Min.Y <= e.Max.Y + 1
                    && d.Max.Y >= e.Min.Y - 1 && d.Min.Z <= e.Max.Z + 1 && d.Max.Z >= e.Min.Z - 1);
                if (with == null)
                {
                    with = new QuakeEnt(e.Keys);
                    doors.Add(with);
                }
                with.Add(e.Min);
                with.Add(e.Max);
            }
            foreach (QuakeEnt d in doors)
            {
                Vector3 size = Size(d);
                bool alongX = size.X >= size.Z;   // the door spans X: it faces along Z
                Things.Add(Put(new MapMarker
                {
                    Kind = MapMarker.Object, ItemType = MapMarker.ObjDoor, Yaw = alongX ? 0 : MathF.PI / 2,
                    SX = alongX ? size.X : size.Z, SY = size.Y,
                }, BottomMiddle(d)));
            }

            foreach (QuakeEnt e in ents)
            {
                string cls = e.Class;
                Vector3d? o = Origin(e);
                int flags = (int)Num(e, "spawnflags", 0);
                if (cls is "worldspawn" or "func_group" or "" || cls is "func_door" or "func_door_rotating" && !Vertical(e)) continue;
                if (cls is "info_player_start" or "info_player_deathmatch" or "team_ctf_redspawn" or "team_ctf_bluespawn"
                    or "team_ctf_redplayer" or "team_ctf_blueplayer" && o is Vector3d so)
                {
                    Things.Add(Put(new MapMarker { Kind = MapMarker.Spawn, Yaw = QuakeYaw(e) }, Drop(H(so - new Vector3d(0, 0, 23)))));   // origin = the player box's middle, 24 over the feet
                }
                else if (cls is "team_ctf_redflag" or "team_ctf_blueflag" or "item_flag_team1" or "item_flag_team2" && o is Vector3d fo)
                {
                    Things.Add(Put(new MapMarker { Kind = MapMarker.Flag, ItemType = cls is "team_ctf_redflag" or "item_flag_team1" ? 0 : 1 }, Drop(H(fo))));
                }
                else if ((cls.StartsWith("item_") || cls.StartsWith("weapon_") || cls.StartsWith("ammo_")) && o is Vector3d io
                    && QuakePickup(cls, flags) is int item and >= 0)
                {
                    Things.Add(Put(new MapMarker { Kind = MapMarker.Item, ItemType = item }, Drop(H(io))));
                }
                else if (cls.StartsWith("light") && cls is not ("light_environment" or "light_sun") && o is Vector3d lo)
                {
                    Things.Add(QuakeLight(e, lo, Target(e)));
                }
                else if (cls is "func_plat" or "func_door" or "func_door_rotating" && e.HasBox)
                {
                    // a lift: Quake's func_plat is drawn raised and starts lowered by its height; a door moving up or down
                    // goes its height less its lip
                    Vector3 start = BottomMiddle(e), end = start;
                    double z = e.Max.Z - e.Min.Z;
                    if (cls == "func_plat") start.Y -= (float)(Num(e, "height", z - 8) * QuakeScale);
                    else end.Y += (float)((z - Num(e, "lip", 8)) * QuakeScale * (Num(e, "angle", -1) == -2 ? -1 : 1));
                    double wait = Num(e, "wait", 3);
                    Things.Add(Put(new MapMarker
                    {
                        Kind = MapMarker.Object, ItemType = MapMarker.ObjPlatform,
                        Speed = (float)(Num(e, "speed", cls == "func_plat" ? 150 : 100) * QuakeScale), Wait = (float)Math.Clamp(wait < 0 ? 3 : wait, 0.5, 30),
                        Once = wait < 0,
                    }, start, end));
                }
                else if (cls is "trigger_teleport" or "misc_teleporter" && Target(e) is Vector3d dest)
                {
                    Vector3 at = e.HasBox ? Drop(BottomMiddle(e) + new Vector3(0, 0.1f, 0)) : o is Vector3d mo ? Drop(H(mo)) : default;
                    QuakeEnt to = TargetEnt(e)!;
                    Things.Add(Put(new MapMarker { Kind = MapMarker.Tele, Yaw = QuakeYaw(to) }, at, Drop(H(dest))));
                }
                else if (cls == "trigger_push" && e.HasBox && Target(e) is Vector3d apex)
                {
                    // Quake 3's jump pads fly to their target's height over it: the pad lands on the floor under the target
                    Things.Add(Put(new MapMarker { Kind = MapMarker.Pad }, Drop(BottomMiddle(e) + new Vector3(0, 0.1f, 0)), Drop(H(apex))));
                }
                else if (cls == "trigger_push" && e.HasBox && PushLanding(e) is Vector3 land)
                {
                    // Quake 1 / 2's pushes have no target: they throw at "speed" x 10 along "angle", so the pad aims where that lands
                    Things.Add(Put(new MapMarker { Kind = MapMarker.Pad }, Drop(BottomMiddle(e) + new Vector3(0, 0.1f, 0)), land));
                }
                else if (cls == "trigger_hurt" && e.HasBox && Num(e, "dmg", 5) >= 100)
                {
                    Things.Add(Put(new MapMarker { Kind = MapMarker.Volume, ItemType = MapMarker.VolKill }, BottomMiddle(e), null, Size(e)));
                }
                else if (!(cls.StartsWith("info_") || cls.StartsWith("target_") || cls.StartsWith("path_") || cls is "misc_teleporter_dest"))
                {
                    ThingsLeftOut++;   // monsters, buttons, trains, sounds, triggers that only steer the game's logic
                }
            }

            // where a target-less trigger_push's throw comes down (Quake's 800 units/s² gravity), or null for one that only
            // pushes sideways or down
            Vector3? PushLanding(QuakeEnt e)
            {
                double[] angles = Nums(e, "angles");
                double angle = Num(e, "angle", 0);
                Vector3d dir;
                if (angles.Length == 3)
                {
                    double pi = MathHelper.DegreesToRadians(-angles[0]), ya = MathHelper.DegreesToRadians(angles[1]);
                    dir = new Vector3d(Math.Cos(pi) * Math.Cos(ya), Math.Cos(pi) * Math.Sin(ya), Math.Sin(pi));
                }
                else if (angle == -1) dir = Vector3d.UnitZ;
                else if (angle == -2) dir = -Vector3d.UnitZ;
                else dir = new Vector3d(Math.Cos(MathHelper.DegreesToRadians(angle)), Math.Sin(MathHelper.DegreesToRadians(angle)), 0);
                Vector3 v = H(dir * Num(e, "speed", 1000) * 10);
                if (v.Y <= 0) return null;
                Vector3 p = BottomMiddle(e) + new Vector3(0, 0.1f, 0);
                float g = 800 * QuakeScale, dt = 1 / 30f;
                for (int i = 0; i < 300; i++)
                {
                    Vector3 was = p;
                    p += v * dt - new Vector3(0, g * dt * dt / 2, 0);
                    v.Y -= g * dt;
                    if (v.Y >= 0) continue;
                    Vector3 f = Drop(new Vector3(p.X, was.Y, p.Z));   // the floor under this step, found from where it began
                    if (f.Y < was.Y && p.Y <= f.Y) return f;
                }
                return null;
            }

            // a func_door moving up or down (angle -1 / -2) is a lift
            static bool Vertical(QuakeEnt e) => e.Keys.TryGetValue("angle", out string? a) && a.Trim() is "-1" or "-2";
        }

        // a Quake light: "light" (or Half-Life's "_light" r g b brightness) its brightness, which in Quake is also how far it
        // reaches; "_color" its colour (0-1 or 0-255); aimed at its target, or by "mangle" / "angles" + "pitch", a spot
        static MapMarker QuakeLight(QuakeEnt e, Vector3d at, Vector3d? target)
        {
            double[] hl = Nums(e, "_light");
            double value = hl.Length == 4 ? hl[3] : Num(e, "light", hl.Length == 1 ? hl[0] : 300);
            double[] col = Nums(e, "_color");
            if (col.Length != 3 && hl.Length >= 3) col = hl[..3];
            Vector3 c = col.Length == 3 ? new Vector3((float)col[0], (float)col[1], (float)col[2]) : Vector3.One;
            float top = MathF.Max(c.X, MathF.Max(c.Y, c.Z));
            c = top > 0 ? c / top : Vector3.One;
            int colour = 0;
            float bestD = float.MaxValue;
            for (int i = 0; i < MapLighting.Colors.Length; i++)
            {
                float d = (MapLighting.Colors[i].Color - c).LengthSquared;
                if (d < bestD) (bestD, colour) = (d, i);
            }
            value = Math.Abs(value);
            var m = new MapMarker
            {
                Kind = MapMarker.Light, ItemType = colour, Radius = (float)(Math.Clamp(value, 60, 1000) * QuakeScale),
                Power = (float)(value / 300),
            };
            Put(m, H(at));
            double[] mangle = Nums(e, "mangle");
            double[] angles = Nums(e, "angles");
            Vector3d? dir = target is Vector3d t && (t - at).LengthSquared > 1 ? (t - at).Normalized() : null;
            if (dir == null && (mangle.Length == 3 || e.Class == "light_spot"))
            {
                // yaw from +X counter-clockwise, pitch up from level (Half-Life's light_spot: "pitch" -90 = straight down)
                double yaw = mangle.Length == 3 ? mangle[0] : angles.Length == 3 ? angles[1] : Num(e, "angle", 0);
                double pitch = mangle.Length == 3 ? mangle[1] : Num(e, "pitch", angles.Length == 3 ? -angles[0] : -90);
                double y = MathHelper.DegreesToRadians(yaw), p = MathHelper.DegreesToRadians(pitch);
                dir = new Vector3d(Math.Cos(p) * Math.Cos(y), Math.Cos(p) * Math.Sin(y), Math.Sin(p));
            }
            if (dir is Vector3d dv)
            {
                m.LightType = MapLighting.SpotType;
                m.Yaw = (float)Math.Atan2(dv.X, dv.Y);
                m.Pitch = (float)Math.Asin(Math.Clamp(dv.Z, -1, 1));
                double cone = Num(e, "_cone2", Num(e, "_cone", target is Vector3d tt ? MathHelper.RadiansToDegrees(Math.Atan2(Num(e, "radius", 64), Math.Max((tt - at).Length, 1))) : 30));
                m.Cone = MapLighting.Cones.OrderBy(k => Math.Abs(k - cone)).First();
            }
            return m;
        }
    }
}
