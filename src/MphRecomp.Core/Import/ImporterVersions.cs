using System;
using System.Collections.Generic;

namespace MphRecomp.Import
{
    // MR1 V0 (docs/MULTIPLAYER_RELIABILITY.md section 2): one number per import kind. Bump a kind's number whenever a
    // change to its importer changes what it writes; every item made by an older number then reads as stale (UPDATE on
    // IMPORT GAMES) and isn't used until it's imported again (ImportedContent.Usable, owner decision D3). Each import
    // stamps the number into <root>/import/<game>.json ("importer"); a missing stamp reads as 1, so installs from before
    // the stamps aren't forced to re-import (D4).
    //
    // History (newest last; one line per bump):
    //   all kinds  1  the importers as of 2026-10-10 (stamps introduced): guns, hd, bodies (incl. fx/), arenas (incl.
    //                 ArenaNav v2 + pockets), music
    //   arenas     2  2026-10-10 (T6 + T7): Spires' pillars drawn (Info.Statics: actor models solid in the collision but
    //                 not in the render mesh); ArenaNav v3: NavLinks (jump/double/gap/boost links), Pipeline flooded cave
    //                 in the graph (96 -> 183 nodes)
    //   arenas     3  2026-10-16: Shooting Gallery's manned turret (EchoesTurret: arena.json Turret, hd/turret.json, the
    //                 turret's, hologram's and slot ring's placed passes in arena.bin)
    //   arenas     4  2026-10-16: the turret's Echoes sounds (EchoesTurret.ImportSounds: hd/turret_<role>.wav, turret.json
    //                 Sounds; the recipe's audioPak, AudioGrp.pak)
    //   arenas     5  2026-10-16: the turret's Echoes effects, shot look, seat HUD and hologram glow (EchoesTurret.ImportFx /
    //                 ImportHud: hd/turret_fx/; the recipe's hudPak, NoARAM.pak), the slot's hint cameras, the Player Kill box
    //   arenas     6  2026-10-16: the turret lift's solid base (arena.json Turret BaseMin/BaseMax/BaseRise/BaseTime, Echoes'
    //                 'Dummy Base' PLAT)
    //   arenas     7  2026-10-16: the turret effects' model particles (PMDL: the lift rings' and smoke's CMDLs placed in
    //                 arena.bin, turret.json ModelPasses)
    //   arenas     8  2026-10-16: Shooting Gallery's grates break in Echoes' own debris (turret.json Fx role grate, kind
    //                 debris: the DebrisExtended pieces' CMDLs placed in arena.bin, their death PART; sound turret_grate.wav)
    //   arenas     9  2026-10-17: Sidehopper Station's grates break the same way (a turret.json of no pieces: grate Fx + sound
    //                 only); the turret's animation events' real durations (ball glow on while raised + ballglowdown, muzzle 2,
    //                 smoke 10 frames)
    //   arenas    10  2026-10-30: the grapple points (arena.json Grapples) and the grapple beam's Echoes effects + sounds
    //                 (hd/grapple.json, hd/grapple_fx/; Sidehopper Station + Shooting Gallery read SamGunFx.pak)
    //   arenas    11  2026-10-31: ArenaNav jumps up overhanging ledges (TakeOff) + long pocket walks: Mining Plaza's upper floors
    //                 and east bridge in the bots' graph (141 -> 195 nodes), Spider Complex +94 walk links, rest unchanged
    //   arenas    12  2026-10-31: ArenaNav DoubleRise 3.9 -> 3.6 (double-jump ledge links a bot can't make dropped; a Noxus
    //                 bot stuck at Mining Plaza's 3.7 ledge), Mining Plaza 195 -> 199 nodes
    //   arenas    13  2026-10-31: collision marks faces that aren't Echoes floor material (CollisionFlags.Bit12), which a
    //                 player can't stand on below a 0.85 slope (Mining Plaza's centre structure was climbable)
    //   arenas    14  2026-10-31: Mining Plaza's Luminoth gate opens mid-match (arena.json Gate: gate/hologram/glow passes, collision,
    //                 Echoes' Gate Control timeline; pillar.json the gate's dust + sounds)
    //   arenas    15  2026-10-31: Mining Plaza's gate jingle (recipe "jingle": Audio/evt_x_event_00.dsp -> pillar_gate_jingle.wav)
    //   arenas    16  2026-11-01: Mining Plaza's lore hologram and translator rings spin (arena.json Statics SpinXf/Axis/Degrees/Period)
    //   arenas    17  2026-11-01: Mining Plaza's sand crates (arena.json SandCrates: ready/flinch frame passes, collision, debris
    //                 pieces; pillar.json the crates' trail/flash/dust/debris effects + break/bounce sounds)
    //   arenas    18  2026-11-01: Mining Plaza's bot graph rides the shipped placement file's jump pads (and its spawns anchor it)
    //   arenas    19  2026-11-01: Mining Plaza's graph adds node data sets for octolith carriers, never routed over the placed jump pads
    //   arenas    20  2026-11-01: Mining Plaza's sand crates baked at 30 fps (was 12): smoother sway and flinch
    //   arenas    21  2026-11-06: spider ball tracks kept in the collision (CollisionFlags.SpiderTrack, Echoes bit 61:
    //                 Sidehopper Station 14 faces, Spider Complex 638; docs/SPIDER_BALL.md)
    //   arenas    22  2026-11-06: the spider ball's Echoes look (recipe "spiderFxPak": TestAnim.pak -> hd/spider_fx/, EchoesSpider.ImportFx)
    //                 and Spider Complex's loop sound (its recipe now lists AudioGrp.pak)
    //   arenas    23  2026-12-04: no importer change of its own. Catch-up for changes since 11-06 that changed what the importer
    //                 writes without a bump (Spider Complex's pads and objects, Mining Plaza's sand crates, Main Quarry's route
    //                 graph), so every import is today's and matches the app's shipped bot move table (BotMoveTable.Stamp;
    //                 docs/BOT_MOVE_SOLVER.md Ship rule)
    //   arenas    24  2026-12-07 [bot-cook-ship]: the bot paths cook in the import (docs/BOT_MATCH_BEHAVIOUR_PLAN.md steps 2-3,
    //                 ArenaCook.cs): pickups, mode markers and stand marks are seeds, and the links the PC cook proved
    //                 (Arenas/BotBridges) join their islands, so every arena's route graph and shipped bot move table change
    //   arenas    25  2026-12-07 [cook-fixes]: Monitor Station's sinking platform is floor for the bot graph (owner "treat it as
    //                 solid ground"), a placement file with spawns drops the room's own spawns as seeds (as in a match), and
    //                 the tables are re-solved with the pad throw rule (BotMoveTable.SolveVersion 4)
    //   arenas    26  2026-12-07 [cook-fixes]: Main Gyro Chamber's elevator pads re-aimed by the owner (placement file), and Main
    //                 Quarry's pad 3 (aimed at the crane's magnet) is no bot's way (owner "Yes, after the install"); both re-cooked
    //   bodies     2  2026-10-19: the Scout Drone bodies' Prime deploy alert (fx/sfx_632.wav; MusyX Loop renders its four beeps)
    //   (bodies    3  2026-11-13, dev builds only (vc 665): made all 12 bodies stale for one body's change. Retired: an item
    //                 stamped 3 counts as 2 (Retired below). That change, the Hyper Beam's Corruption wall marks, now makes only
    //                 its own item stale: recipes/bodies/MP3DarkSamus.json names the decal, "hyperfx": { "decal": ... }.)
    //   enemies    2  2026-11-28: Echoes enemy sound ids masked to their low 16 bits (Splinter's jump, scrape and death cries
    //                 were flagged 0x2000xxxx and went unexported: fx/sfx_7680/7684/7691.wav)
    // A change that only one recipe's items need goes in that recipe instead (its text is hashed: ImportRecipe.Sha1), so
    // nothing else is rebuilt.
    public static class ImporterVersions
    {
        static readonly Dictionary<string, int> Kinds = new(StringComparer.Ordinal)
        {
            ["guns"] = 1,
            ["hd"] = 1,
            ["bodies"] = 2,
            ["arenas"] = 26,
            ["music"] = 1,
            ["enemies"] = 2,
        };

        // numbers only dev builds ever stamped, and the current number they stand for
        static readonly Dictionary<(string Kind, int Stamp), int> Retired = new()
        {
            [("bodies", 3)] = 2,
        };

        public static int For(string kind) => Kinds.TryGetValue(kind, out int v) ? v : 1;

        // an item's importer stamp is today's for its kind (or a retired number standing for it)
        public static bool Matches(string kind, int stamp) =>
            stamp == For(kind) || Retired.TryGetValue((kind, stamp), out int now) && now == For(kind);
    }
}
