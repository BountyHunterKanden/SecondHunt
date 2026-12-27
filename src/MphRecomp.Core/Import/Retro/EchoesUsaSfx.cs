using System.Collections.Generic;

namespace MphRecomp.Import.Retro
{
    // The MusyX sound number the USA Echoes disc's sound table (AudioGrp.pak ATBL b7c1b3a7) gives each game sound id our
    // Echoes importers write down. The later discs (Japan, Europe, Trilogy) carry the same sounds under other numbers (the
    // table was renumbered: grapple fire 3149 -> 517), so the files record the USA number and every disc writes the same
    // grapple.json / pillar.json / arena.json notes / enemy fx.cfg (owner 2026-12-11: one output per item whatever the disc,
    // USA 1.0 canonical). Sound ids and numbers only; the sounds themselves are rendered from the player's own disc with that
    // disc's numbering. A no-op on the USA disc (these are its values).
    public static class EchoesUsaSfx
    {
        static readonly Dictionary<uint, int> Usa = new()
        {
            // Mining Plaza's pillars, gate and sand crates (MiningPlazaPillars.SoundIds)
            [0x35b] = 3594, [0x35a] = 2356, [0x200f] = 2304, [0x330] = 3593,
            [99] = 2448, [720] = 2471, [251] = 2458, [338] = 2447, [0x535] = 2347, [0x4b7] = 3333,
            // the grapple beam (EchoesGrapple.SoundIds) and the spider ball loop (EchoesSpider.LoopId)
            [0x258a] = 3149, [0x2589] = 3148, [0x2641] = 3199,
            // the Grenchler's and the Splinter's animation sounds (EnemyImportKind fx.cfg)
            [315] = 1236, [7650] = 1175, [7651] = 1176, [7659] = 1177, [7672] = 1180, [7674] = 1181, [7679] = 1178, [7680] = 1179,
            [7683] = 1225, [7684] = 1183, [7685] = 1184, [7688] = 1185, [7689] = 1186, [7691] = 1217, [7692] = 1218, [7694] = 1220,
            [7695] = 1221, [7696] = 1222, [7697] = 1223, [7700] = 1224, [8267] = 828, [8268] = 829, [8274] = 830, [8275] = 831,
            [8278] = 822, [8279] = 823, [8280] = 824, [8281] = 832, [8282] = 833, [8283] = 834, [8284] = 835, [8287] = 825,
            [8305] = 827, [8914] = 1233,
        };

        // the number to write for an Echoes sound id the disc's table translated to m (m when the id isn't one of ours)
        public static int Number(uint id, int m) => m >= 0 && Usa.TryGetValue(id, out int u) ? u : m;
    }
}
