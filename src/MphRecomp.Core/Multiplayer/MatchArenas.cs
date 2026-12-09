using System.Collections.Generic;
using System.Linq;
using MphRead;

namespace MphRecomp.Multiplayer
{
    // What a mode's entity layer in an arena holds (the ROM's own entity data), which decides whether the mode can
    // be played there: every mode needs spawn points; octolith modes need their flags and bases; nodes/defender
    // need capture nodes.
    public readonly record struct ArenaCensus(int Spawns, int Flags, int Bases, int Nodes)
    {
        public bool Supports(GameMode mode) => Spawns >= 2 && mode switch
        {
            GameMode.Capture => Flags >= 2 && Bases >= 2,
            GameMode.Bounty or GameMode.BountyTeams => Flags >= 1 && Bases >= 1,
            GameMode.Nodes or GameMode.NodesTeams or GameMode.Defender or GameMode.DefenderTeams => Nodes >= 1,
            _ => true
        };
    }

    // The retail multiplayer arenas: MphRead's room table ids 93-119 (Data Shrine .. Oubliette, including both
    // Transfer Lock variants, then Stasis Bunker, room 119, whose table name is "E3 FIRST HUNT": a retail arena the
    // license opens, in the ROM's arena list; it was left out until the 2026-10-21 hotfix, so RANDOM could pick it and
    // the match failed to start). The later multiplayer entries are unused leftovers (E3 / "early" rooms, First Hunt
    // levels) and aren't offered. Imported arenas (Echoes, Core/Arenas) follow, once registered as host rooms.
    public static class MatchArenas
    {
        public const int FirstId = 93;
        public const int LastId = 119;

        static readonly IReadOnlyList<RoomMetadata> _retail = Metadata.RoomList
            .Where(r => r.Multiplayer && !r.FirstHunt && r.Id >= FirstId && r.Id <= LastId)
            .OrderBy(r => r.Id)
            .ToList();

        public static IReadOnlyList<RoomMetadata> All
        {
            get
            {
                MphRecomp.Arenas.EchoesArena.EnsureRegistered();
                MphRecomp.Arenas.FirstHuntArena.EnsureRegistered();
                IReadOnlyList<RoomMetadata> host = Metadata.HostRooms;   // one snapshot (another thread may register meanwhile)
                return host.Count == 0 ? _retail : _retail.Concat(host.Where(r => r.Multiplayer).OrderBy(ListOrder)).ToList();
            }
        }

        // the imported arenas in one fixed order, whatever order they were registered in: Echoes (M01..M08), then Prime 1,
        // then the rest as registered (OrderBy is stable). A re-import registers its arenas again at the end, which put
        // Spires after the Prime arenas in the arena list (0.6.1 on the owner's Odin, 12-08); lists use room ids, never
        // positions, so the order is display only
        static int ListOrder(RoomMetadata r)
        {
            foreach (MphRecomp.Arenas.EchoesArena.Def d in MphRecomp.Arenas.EchoesArena.All)
            {
                if (d.Id == r.Id) return (d.Archive.StartsWith("prime_", System.StringComparison.Ordinal) ? 1 : 0) * 100_000 + d.Id;
            }
            return 200_000;
        }

        public static bool IsArena(string name) => All.Any(r => r.Name == name);

        public static RoomMetadata? Find(string nameOrInGameName)
        {
            return All.FirstOrDefault(r => r.Name == nameOrInGameName)
                ?? All.FirstOrDefault(r => string.Equals(r.InGameName, nameOrInGameName, System.StringComparison.OrdinalIgnoreCase))
                ?? All.FirstOrDefault(r => string.Equals(r.Name, nameOrInGameName, System.StringComparison.OrdinalIgnoreCase));
        }

        private static readonly Dictionary<(string, GameMode, int), ArenaCensus> _census = new();

        // Needs the ROM's files (Paths set up): reads the arena's entity file on the layer the mode loads for that
        // many players (Metadata.GetMultiplayerEntityLayer, as SceneSetup does).
        public static ArenaCensus Census(RoomMetadata arena, GameMode mode, int players = 4)
        {
            if (MphRecomp.Arenas.Editor.MapShare.Census(arena.Name, mode) is ArenaCensus shared) return shared;
            if (_census.TryGetValue((arena.Name, mode, players), out ArenaCensus cached))
            {
                return cached;
            }
            int layer = Metadata.GetMultiplayerEntityLayer(mode, players);
            int spawns = 0, flags = 0, bases = 0, nodes = 0;
            if (arena.EntityPath != null)
            {
                foreach (Entity entity in Read.GetEntities(arena.EntityPath, layer, firstHunt: false))
                {
                    switch (entity.Type)
                    {
                    case EntityType.PlayerSpawn: spawns++; break;
                    case EntityType.OctolithFlag: flags++; break;
                    case EntityType.FlagBase: bases++; break;
                    case EntityType.NodeDefense: nodes++; break;
                    }
                }
            }
            // the dev placement editor's mode elements replace the room's own for this mode (PlacedPickups.Extra)
            if (MphRecomp.Arenas.PlacedPickups.Files.TryGetValue(arena.Id, out MphRecomp.Arenas.PickupPlacement.FileData? file)
                && MphRecomp.Arenas.PickupPlacement.HasModeElements(file, mode))
            {
                (flags, bases, nodes) = MphRecomp.Arenas.PickupPlacement.ModeCounts(file, mode);
            }
            var census = new ArenaCensus(spawns, flags, bases, nodes);
            _census[(arena.Name, mode, players)] = census;
            return census;
        }

        public static bool Supports(RoomMetadata arena, GameMode mode, int players = 4) => Census(arena, mode, players).Supports(mode);

        // P8: advice for 5-8 player lobbies, not a limit. One spawn point per player (5-8 players load the 4-player
        // entity layer); arenas with fewer still work (respawns wait for a free point) but crowd. Never below 4 = vanilla.
        public static int RecommendedMaxPlayers(RoomMetadata arena, GameMode mode)
            => System.Math.Clamp(Census(arena, mode, MphRead.Entities.PlayerEntity.SlotCapacity).Spawns,
                MphRead.Entities.PlayerEntity.VanillaMaxPlayers, MphRead.Entities.PlayerEntity.SlotCapacity);
    }
}
