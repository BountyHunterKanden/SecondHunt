using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using MphRead;
using MphRead.Entities;
using MphRead.Formats;
using MphRecomp.Arenas.Editor;
using MphRecomp.Multiplayer;
using OpenTK.Mathematics;

namespace MphRecomp.Arenas
{
    // The owner's pickup placements baked into real matches (release 0.2.0, owner 2026-10-11: "i have now placed all
    // arenas where i want and excluded where i dont want"). Each arena the owner placed has a file in Arenas/Placements
    // (PickupPlacement.FileData, made with the dev placement editor and shipped inside this library: never read from
    // <data>/placements, the editor's own folder). Under the EXTRA PICKUPS rule (MatchSettings.PirateBlaster) a match
    // gets all of its arena's file: the placed pickups (MphRead's own item spawners, at the respawn the file gives),
    // the Echoes affinity crates, and the arena's own spawners and crates the owner deleted taken out. Rule off: only a
    // file's plain health/missile/UA spots (IsExtra: every vanilla arena's file holds none, so they stay exactly vanilla).
    // They join the room's entities as it loads (SceneSetup.HostExtraEntities), last after everything else, so their
    // ids are the same on every device; LAN/online guests build the same spawners from the same data and mirror the
    // host's items by those ids (Net/ItemSync). Crates follow EchoesCrates' rule (none where a match has no crates:
    // LAN/online, until crates are synced). Old replays (format < 29: Settings.PlacedPickups false) play without them.
    public static class PlacedPickups
    {
        // this match has them (set by MatchStart before the arena loads); crates too
        public static bool Enabled { get; set; }
        public static bool CratesEnabled { get; set; }
        // the files' player spawns: every match but the dev solo run (its editor shows the device's own file) unless it
        // asks for the placements
        public static bool SpawnsEnabled { get; set; } = true;
        // a file's plain health/missile/UA spots (IsExtra false) in every match, whatever EXTRA PICKUPS says (owner
        // 2026-10-31: the rule gates only the new beams and the ammo placed next to them; Mining Plaza has no pickups of
        // its own). Same solo rule as the spawns' (the editor shows the device's own file there)
        public static bool BaseEnabled { get; set; }
        // a file's Hyper Beams only where the match has the beam (Characters.HyperBeamOn; replays from public
        // builds before 0.7.0 don't)
        public static bool HyperBeamEnabled { get; set; } = true;

        // on with EXTRA PICKUPS, unless the settings turn them off; never in the dev solo run (its placement editor
        // loads the device's own files: SoloArena, PickupPlacer) unless the run asks for them (TRY CONTROLS sets true)
        public static bool For(MatchSettings settings) =>
            (settings.PirateBlaster ?? true) && (settings.Solo ? settings.PlacedPickups == true : settings.PlacedPickups ?? true);

        // MatchStart, before the arena loads (the entity hook lives in EchoesArena's static constructor: run it here, as a
        // vanilla-only session may never have touched an Echoes arena)
        public static void Setup(MatchSettings settings)
        {
            System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(EchoesArena).TypeHandle);
            Enabled = For(settings);
            CratesEnabled = Enabled && EchoesCrates.For(settings);
            HyperBeamEnabled = Characters.HyperBeamOn(settings);
            SpawnsEnabled = !settings.Solo || settings.PlacedPickups == true;
            BaseEnabled = settings.Solo ? settings.PlacedPickups == true : settings.PlacedPickups ?? true;
            // the dev solo run walks through Mining Plaza's Luminoth gate (owner 2026-10-31: to place pickups behind it)
            MiningPlazaGate.Solo = settings.Solo;
        }

        // the beams EXTRA PICKUPS adds
        static bool NewBeam(string item) =>
            item is nameof(ItemType.PirateBlaster) or nameof(ItemType.HyperBeam) or nameof(ItemType.Paralyzer) or nameof(ItemType.AffinityWeapon);

        // how near a new beam its UA counts as that beam's ammo (the shipped files: 1.3-7.5)
        const float BeamAmmoRadius = 10;

        // under EXTRA PICKUPS only: a new beam, or UA placed by one in the same file; everything else is the arena's own
        public static bool IsExtra(PickupPlacement.PickupSpot spot, PickupPlacement.FileData file)
        {
            if (NewBeam(spot.Item)) return true;
            if (spot.Item is not (nameof(ItemType.UASmall) or nameof(ItemType.UABig))) return false;
            Vector3 pos = V(spot.Pos);
            return file.Pickups.Any(b => NewBeam(b.Item) && (V(b.Pos) - pos).Length <= BeamAmmoRadius);
        }

        static Dictionary<int, PickupPlacement.FileData>? _files;

        // the shipped files by room id
        public static IReadOnlyDictionary<int, PickupPlacement.FileData> Files
        {
            get
            {
                if (_files != null) return _files;
                var files = new Dictionary<int, PickupPlacement.FileData>();
                var prints = new Dictionary<int, string>();
                var texts = new Dictionary<int, byte[]>();
                Assembly asm = typeof(PlacedPickups).Assembly;
                foreach (string res in asm.GetManifestResourceNames().OrderBy(n => n, StringComparer.Ordinal))
                {
                    string n = res.Replace('\\', '/');
                    if (!n.StartsWith("placements/", StringComparison.Ordinal) || !n.EndsWith(".json", StringComparison.OrdinalIgnoreCase)) continue;
                    using Stream st = asm.GetManifestResourceStream(res)!;
                    using var mem = new MemoryStream();
                    st.CopyTo(mem);
                    byte[] bytes = mem.ToArray();
                    PickupPlacement.FileData? data = JsonSerializer.Deserialize(bytes, MphRecomp.Config.StartJson.Default.Placement);
                    if (data != null)
                    {
                        files[data.RoomId] = data;
                        prints[data.RoomId] = $"{MphRecomp.Replay.ReplayFile.Crc32(bytes):x8}/{bytes.Length}";
                        texts[data.RoomId] = bytes;
                    }
                }
                _prints = prints;
                _texts = texts;
                return _files = files;
            }
        }

        static Dictionary<int, string>? _prints;
        static Dictionary<int, byte[]>? _texts;

        // The same file under the other line endings counts as the same (invisible players, 2026-11-24: a public match
        // host's High Ground replay was refused by the dev Tools). Public builds come from a git checkout with CRLF
        // placement files, the main tree's are LF: same spots, another crc and length.
        public static bool SamePlacementText(int roomId, string print)
        {
            _ = Files;
            return _texts != null && _texts.TryGetValue(roomId, out byte[]? bytes) && SameText(bytes, print);
        }

        static bool SameText(byte[] bytes, string print)
        {
            var lf = new List<byte>(bytes.Length);
            var crlf = new List<byte>(bytes.Length + 64);
            foreach (byte b in bytes)
            {
                if (b == 13) continue;
                lf.Add(b);
                if (b == 10) crlf.Add(13);
                crlf.Add(b);
            }
            foreach (List<byte> form in new[] { lf, crlf })
            {
                byte[] f = form.ToArray();
                if ($"{MphRecomp.Replay.ReplayFile.Crc32(f):x8}/{f.Length}" == print) return true;
            }
            return false;
        }

        // The Echoes multiplayer maps' files of the public builds up to 0.6.2 (LF, CRLF), before the owner's mode markers and
        // pad octolith rules went in (2026-12-25, for 0.7.0): the rest of each file is unchanged, and those only matter in the
        // modes the markers are for. So a replay of any other mode (all those builds could play there) plays on as it was
        static readonly Dictionary<int, string[]> s_beforeModes = new()
        {
            [1001] = new[] { "5b5706cd/408", "99c7eac3/433" }, // SIDEHOPPER_STATION
            [1002] = new[] { "ff8bf514/382", "3a4d6e30/407" }, // SPIRES
            [1003] = new[] { "56180f82/608", "f5df7907/648" }, // CROSSFIRE_CHAOS
            [1004] = new[] { "3418398a/389", "b2d61c47/414" }, // PIPELINE
            [1005] = new[] { "c92c555f/392", "0a11f1d6/417" }, // SPIDER_COMPLEX
            [1006] = new[] { "04eedbfe/404", "b0e26e30/429" }, // SHOOTING_GALLERY
        };

        public static bool SameInMode(int roomId, string print, GameMode mode) =>
            s_beforeModes.TryGetValue(roomId, out string[]? old) && old.Contains(print)
            && Files.TryGetValue(roomId, out PickupPlacement.FileData? file) && !PickupPlacement.HasModeElements(file, mode);

        // The files that changed for 0.7.0 (the owner's Hyper Beam spots and Shorelines walls, 2026-12-27) as public 0.6.2 has
        // them (Placements/Old): a replay from before plays on the layout it was recorded on (owner 2026-12-11: a replay that
        // can play exactly always may)
        static Dictionary<int, (PickupPlacement.FileData File, byte[] Bytes)>? _old;

        static Dictionary<int, (PickupPlacement.FileData File, byte[] Bytes)> Old
        {
            get
            {
                if (_old != null) return _old;
                var old = new Dictionary<int, (PickupPlacement.FileData File, byte[] Bytes)>();
                Assembly asm = typeof(PlacedPickups).Assembly;
                foreach (string res in asm.GetManifestResourceNames())
                {
                    if (!res.Replace('\\', '/').StartsWith("placements_old/", StringComparison.Ordinal)) continue;
                    using Stream st = asm.GetManifestResourceStream(res)!;
                    using var mem = new MemoryStream();
                    st.CopyTo(mem);
                    if (JsonSerializer.Deserialize(mem.ToArray(), MphRecomp.Config.StartJson.Default.Placement) is { } data)
                    {
                        old[data.RoomId] = (data, mem.ToArray());
                    }
                }
                return _old = old;
            }
        }

        // rooms whose first file came with 0.7.0: a replay without a placed print there had none
        static readonly int[] s_newIn063 = { 119 }; // (Stasis Bunker)

        // a replay's print is this room's 0.6.2 file
        public static bool IsOld(int roomId, string print) => Old.TryGetValue(roomId, out var old) && SameText(old.Bytes, print);

        // the room a replay is being set up in, and the file it was recorded on (null: none); ReplayData.Use sets it around
        // the match's setup. Room -1: every room has its own file
        static int _replayRoom = -1;
        static PickupPlacement.FileData? _replayFile;

        // recorded: the replay's print of the file (null: it has none)
        public static void ForReplay(int roomId, string? recorded)
        {
            EndReplay();
            if (recorded == null ? Old.ContainsKey(roomId) || s_newIn063.Contains(roomId) : IsOld(roomId, recorded))
            {
                _replayFile = Old.TryGetValue(roomId, out var old) ? old.File : null;
                _replayRoom = roomId;
            }
        }

        public static void EndReplay()
        {
            _replayRoom = -1;
            _replayFile = null;
        }

        // the room is being set up on a file other than the app's own (a cache of what follows from the file asks)
        public static bool OldLayout(int roomId) => roomId == _replayRoom;

        // the file a match being set up in this room runs on (null: none)
        public static PickupPlacement.FileData? At(int roomId) => roomId == _replayRoom ? _replayFile : Files.GetValueOrDefault(roomId);

        // a room's shipped placement file as "<crc32>/<length>" (null: none); a replay's arena fingerprint holds it
        // (ReplayData), as the placed spawns, pads and pickups are part of the match
        public static string? FileFingerprint(int roomId)
        {
            _ = Files;
            return _prints != null && _prints.TryGetValue(roomId, out string? print) ? print : null;
        }

        // the spawners this load made, to place in their room part once the room is in the scene (ResolveNodes)
        static readonly List<EntityBase> _placed = new();

        static Vector3 V(float[] v) => v is { Length: 3 } ? new Vector3(v[0], v[1], v[2]) : Vector3.Zero;

        // SceneSetup.HostExtraEntities: an arena's placed spawners and crates after every other entity, ids past theirs;
        // the arena's deleted spawners and crates left out. A file's player spawns (Mining Plaza 2026-10-31) are the
        // arena's spawns in every multiplayer match, whatever EXTRA PICKUPS says: they replace all of the room's own. Its
        // jump pads (the editor's pad mode, 2026-10-31) go in under the same rule, added to the room's own
        public static IReadOnlyList<EntityBase> Extra(Scene scene, int roomId, IReadOnlyList<EntityBase> entities)
        {
            _placed.Clear();
            PlayerEntity.HostOctolithSpawnClear = 0;
            PlayerEntity.HostMaxHeight = null;
            if (!GameState.Multiplayer || At(roomId) is not PickupPlacement.FileData file) return entities;
            if (SpawnsEnabled) PlayerEntity.HostMaxHeight = file.MaxHeight; // (the placer's "Max height", owner 2026-12-25)
            bool spawns = SpawnsEnabled && file.Spawns.Count > 0;
            bool pads = SpawnsEnabled && file.JumpPads.Count > 0;
            bool props = SpawnsEnabled && file.Props is { Count: > 0 };
            bool walls = SpawnsEnabled && file.Walls is { Count: > 0 };
            bool baseSpots = !Enabled && BaseEnabled && file.Pickups.Any(p => !IsExtra(p, file));
            bool modes = SpawnsEnabled && PickupPlacement.HasModeElements(file, GameState.Mode);
            // the arena's own pads and pickups the file switches off in this mode (owner 2026-12-03, "Off in a mode")
            bool modeOff = SpawnsEnabled && file.ModeOff is { Count: > 0 };
            // the arena's own pads the file makes too heavy for an octolith carrier (owner 2026-12-03, "Pad octolith rule")
            bool heavy = SpawnsEnabled && file.HeavyPads is { Count: > 0 };
            if (!Enabled && !spawns && !pads && !baseSpots && !modes && !props && !walls && !modeOff && !heavy) return entities;
            bool echoes = EchoesArena.All.Any(d => d.Id == roomId);
            var list = new List<EntityBase>(entities);
            int id = entities.Count == 0 ? 0 : entities.Max(e => e.Id) + 1;
            if (modeOff)
            {
                GameMode mode = GameState.Mode;
                list.RemoveAll(e => e is JumpPadEntity && PickupPlacement.ArenaOff(file, PickupPlacement.ModeOffPad, e.Position, mode)
                    || e is ItemSpawnEntity && PickupPlacement.ArenaOff(file, PickupPlacement.ModeOffItem, e.Position, mode));
            }
            if (heavy)
            {
                foreach (EntityBase e in list)
                {
                    if (e is JumpPadEntity jpe && PickupPlacement.ArenaHeavy(file, jpe.Position)) jpe.HostHeavyCarry = true;
                }
            }
            if (Enabled || baseSpots) id = AddPickups(scene, file, echoes, entities, list, id);
            if (spawns)
            {
                list.RemoveAll(e => e is PlayerSpawnEntity);
                PlayerEntity.HostOctolithSpawnClear = file.OctolithSpawnClear;
                // each mode's own set (the file's tags; untagged: all of them, every mode)
                bool teamSpawns = file.Spawns.Any(sp => sp.Team != null);
                foreach (PickupPlacement.SpawnSpotData sp in file.Spawns)
                {
                    if (!sp.In(GameState.Mode, teamSpawns)) continue;
                    int team = GameState.Mode == GameMode.Capture ? sp.Team ?? -1 : -1;
                    PlayerSpawnEntityData data = PickupPlacement.SpawnData(id++, V(sp.Pos), PickupPlacement.Level(V(sp.Facing)), team);
                    list.Add(new PlayerSpawnEntity(data, echoes ? ArenaModelWriter.RoomNode : "", scene));
                }
            }
            if (pads)
            {
                foreach (PickupPlacement.JumpPadSpotData jp in file.JumpPads)
                {
                    // (its id taken all the same, so the rest keep theirs in every mode)
                    if (PickupPlacement.Off(jp.Skip, GameState.Mode)) { id++; continue; }
                    JumpPadEntity? pad = PickupPlacement.MakeJumpPad(id++, V(jp.Pos), V(jp.Target), echoes,
                        echoes ? ArenaModelWriter.RoomNode : "", scene, out _);
                    if (pad == null) continue;
                    // an octolith carrier only gets bunted off it (owner 2026-11-01), unless the file lets one ride it
                    // (the placer's "Pad octolith rule", owner 2026-12-03)
                    pad.HostHeavyCarry = jp.Carry != true;
                    list.Add(pad);
                    // aimed again once the room is in (Aim)
                    Vector3 from = V(jp.Pos), to = V(jp.Target);
                    pad.HostAim = p => Aim(p, scene, from, to);
                    if (!echoes) _placed.Add(pad);
                }
            }
            // the placer's props (Main Gyro Chamber's Cliff Crate, owner 2026-12-01): solid, under the same rule as the pads
            if (props && echoes)
            {
                foreach (PickupPlacement.PropSpotData pr in file.Props!)
                {
                    if (PickupPlacement.Off(pr.Skip, GameState.Mode)) { if (PlacedProps.Find(roomId, pr.Name) != null) id++; continue; }
                    if (PlacedProps.Find(roomId, pr.Name) is { } model) list.Add(new PlacedPropEntity(id++, model, V(pr.Pos), pr.Yaw, scene));
                }
            }
            // the placer's invisible walls (owner 2026-12-02): solid to players, under the same rule as the pads
            if (walls)
            {
                foreach (PickupPlacement.WallSpotData w in file.Walls!)
                {
                    if (PickupPlacement.Off(w.Skip, GameState.Mode)) { id++; continue; }
                    list.Add(new PlacedWallEntity(id++, V(w.A), V(w.B), w.Height, scene));
                }
            }
            // the editor's mode elements (owner 2026-11-01): the mode's octoliths, bases and nodes replace the room's own
            if (modes)
            {
                list.RemoveAll(e => e is OctolithFlagEntity or FlagBaseEntity or NodeDefenseEntity);
                foreach (PickupPlacement.ModeSpotData m in file.Modes)
                {
                    foreach (EntityBase e in PickupPlacement.ModeEntities(m, GameState.Mode, ref id, scene))
                    {
                        list.Add(e);
                        _placed.Add(e);
                    }
                }
            }
            return list;
        }

        // all of a file under EXTRA PICKUPS; rule off, only its plain spots (BaseEnabled)
        static int AddPickups(Scene scene, PickupPlacement.FileData file, bool echoes, IReadOnlyList<EntityBase> entities, List<EntityBase> list, int id)
        {
            if (Enabled)
            foreach (PickupPlacement.RemovedItem r in file.RemovedItems)
            {
                list.RemoveAll(e => e is ItemSpawnEntity s && s.Id == r.Id && s.Data.ItemType.ToString() == r.Item);
            }
            if (Enabled)
            foreach (PickupPlacement.RemovedCrate r in file.RemovedCrates)
            {
                EchoesCrateEntity? c = list.OfType<EchoesCrateEntity>().FirstOrDefault(c => (c.Position - V(r.Pos)).LengthSquared < 0.25f);
                if (c != null) list.Remove(c);
            }
            // the arena's own spawners decide the base (vanilla arenas: some have one; Echoes: none), as the editor
            bool hasBase = entities.OfType<ItemSpawnEntity>().FirstOrDefault()?.Data.HasBase is byte b && b != 0;
            foreach (PickupPlacement.PickupSpot spot in file.Pickups)
            {
                if (!Enabled && IsExtra(spot, file)) continue;
                if (!Enum.TryParse(spot.Item, out ItemType type) || type == ItemType.None) continue;
                if (PickupPlacement.Off(spot.Skip, GameState.Mode)) { id++; continue; }   // (off in this mode: its id kept)
                if (type == ItemType.HyperBeam && !HyperBeamEnabled) { id++; continue; }
                int respawn = spot.RespawnSeconds > 0 ? spot.RespawnSeconds : PickupPlacement.RespawnSeconds(type);
                ItemSpawnEntityData data = PickupPlacement.SpawnerData(id++, type, V(spot.Pos), hasBase, (ushort)(respawn * 30));
                // Echoes: the arena's one room node; vanilla: no name, the part is found by position once the room is up
                var spawner = new ItemSpawnEntity(data, echoes ? ArenaModelWriter.RoomNode : null!, scene);
                list.Add(spawner);
                if (!echoes) _placed.Add(spawner);
                if ((int)type < Metadata.Items.Count) SceneSetup.LoadItem(type, scene); // model + effects (Death Alt halo, double damage glow)
            }
            if (Enabled && CratesEnabled && echoes && file.Crates.Count > 0)
            {
                List<EchoesCrateEntity> arenaCrates = list.OfType<EchoesCrateEntity>().ToList();
                foreach (PickupPlacement.CrateSpotData c in file.Crates)
                {
                    ItemType[] pool = c.Pool.Select(n => Enum.TryParse(n, out ItemType t) ? t : ItemType.None).Where(t => t != ItemType.None).ToArray();
                    if (pool.Length == 0) continue;
                    Vector3 pos = V(c.Pos);
                    // lit as the nearest crate Echoes lit, at its scale (as the editor places them)
                    EchoesCrateEntity? near = arenaCrates.OrderBy(a => (a.Position - pos).LengthSquared).FirstOrDefault();
                    list.Add(new EchoesCrateEntity(id++, pos, V(c.Floor), near?.Light, pool, near?.Scale ?? EchoesArena.DefaultScale, scene));
                    foreach (ItemType t in pool) SceneSetup.LoadItem(t, scene);
                }
                scene.LoadEffect(EchoesCrateEntity.BreakEffect, persistent: false);
            }
            return id;
        }

        // MatchStart, after AddRoom: each vanilla spawner drawn and heard with the room part it stands in (the editor's
        // PickupPlacement.NodeAt), before its first item spawns
        // A placed pad's arc is worked out as the room loads (Extra), before the scene has the room, so with no walls to check
        // it against (MapPads.Solve): Main Gyro Chamber's plain arcs hit the ceiling (owner 2026-12-03: "the strength of the
        // pads in gyro in a real match is much greater than when i testing in the solo match"; every other shipped file's
        // pads fly the same arc either way). JumpPadEntity.Initialize (the scene's OnLoad: room and collision in) calls this
        // for the wall-checked launch the placer's solo run gives it (PickupPlacement.MakeJumpPad); a clear arc keeps the
        // very same launch
        static void Aim(JumpPadEntity pad, Scene scene, Vector3 from, Vector3 to)
        {
            MapPads.Launch launch = MapPads.Solve(from, to, (a, b) =>
            {
                var res = new CollisionResult();
                return CollisionDetection.CheckBetweenPoints(a, b, TestFlags.Players, scene, ref res);
            });
            MapPads.Launch plain = MapPads.Solve(from, to);
            Console.WriteLine($"placed pad {pad.Id} ({from.X:0.0} {from.Y:0.0} {from.Z:0.0}): arc speed {plain.Vector.Length:0.00} peak "
                + $"{plain.Arc.Max(q => q.Y):0.0} -> with the walls {launch.Vector.Length:0.00} peak {launch.Arc.Max(q => q.Y):0.0}"
                + (launch.Blocked ? " (blocked either way)" : "") + (launch.TooFar ? " (too far, kept)" : ""));
            // (Tools env PAD_NOAIM=1: the old unchecked arc, to compare)
            if (launch.TooFar || launch.Vector.LengthSquared < 1e-8f || Environment.GetEnvironmentVariable("PAD_NOAIM") == "1") return;
            pad.HostRelaunch((launch.Vector.Normalized() * 4).ToVector3Fx(), new Fixed(Fixed.ToInt(launch.Vector.Length)));
        }

        public static void ResolveNodes(Scene scene)
        {
            foreach (EntityBase s in _placed) s.NodeRef = PickupPlacement.NodeAt(scene, s.Position);
            _placed.Clear();
        }
    }
}
