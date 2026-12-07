# Bot move solver: one way for bots to learn any map

Part of the bots vanilla parity work, step 3 onward (2026-10-26). The goal: bots keep vanilla difficulty but "naturally
know a map either vanilla or echoes or new custom player map", and never get stuck. This replaces step 3's rule hunting
(one failure, one rule) with a proof per link: before a match, each link is tried with the real physics, and the
move that gets across is stored. At runtime the bot plays that move back.

## What stays vanilla (difficulty)

Combat, aim, target and item choice, route choice (next-hop tables) and the ROM node graphs of vanilla arenas are all
unchanged. Only the way a bot crosses a link it has already chosen is new. Head-on runs at every phase (L0 within
±15%, L1-L2 within ±8%).

## Pipeline (the same for every map)

1. **Graph.**
   - Vanilla: the ROM graph as it is. The solver only labels its links, and adds and removes none.
   - Echoes, First Hunt and custom maps: `ArenaNav.Build`, ours.
     - Its input is any triangle soup: `FhArenaTool.Tris` reads any `_Collision.bin`, and the map maker can hand over
       its own triangles.
     - To add: breakable walls and solid entities in the raycaster's solid set (on 10-26, Crossfire Chaos links went
       through walls).
     - Ideas from Fruity Prime's MIT `MapNodePacker` (keep the notice if code is copied): thin nodes over the graph
       rather than the room, push nodes 1.0 off walls, and drop links checked by `FloorBetween`.
2. **Candidate filter.** `ArenaNav.Walkable`'s thresholds stay, as a cheap pre-filter only. The final decision is the
   simulation's.
3. **Move solver (new).** For each link and each physics group of hunters, it tries a fixed menu, cheapest first:
   - walk
   - walk, then drift onto the node
   - walk off the edge
   - edge jump
   - run-up jump
   - climb jump (jump, then a second press at the top)
   - double jump or Gravity Boost (Echoes moves only)
   - alt-form roll
   - wait for the lift, then walk on
   - ride the jump pad

   Each move runs from a few start offsets with the real player code: `CampaignHost.StartMatch`, `PlacePlayer`, `Step`,
   or BotProbe's `AuditPut` and linkforce grading. The first move that arrives from most offsets wins. The solver
   stores the move id, its parameters (run-up length, press frame) and its margin.
   - Cost, measured 10-26: 764 Fuel Stack links × 1 hunter × 1 try ≈ 3.5 s on PC.
   - Most links pass on a plain walk, so the menu only runs on the rest.
4. **Map faults.** A link no move crosses (for example Oubliette 603, which fails in vanilla too) goes on the owner's
   list (G4). It is never patched per link, and it is never deleted.
5. **Runtime player.** `BotLinkTick` is widened from kind triggers to "play the stored move", for all arenas. It sits
   behind a new switch under HostBotVanillaParity, with its own touch line in the L3+R3 pause.
   - Before a move: a capsule sweep. Only rays exist today.
   - Backstop, in order:
     1. step aside
     2. replay the move
     3. the next-best stored move
     4. mark the link bad for a few seconds and replan
   - The link is never dropped: it is used again next time. This replaces "give up after 2 climbs".
   - Group 1 v6 (stuck fix vertical) stays, as part of the backstop.

## Ship rule

No map data ships. The solve runs on the player's device from their own import: at ROM or Echoes import, next to
ArenaNav, and for custom maps when the editor saves the map (in the background), cached beside the map.

**Shipped tables (owner 2026-12-04 "Shipped tables", session).** The move tables solved on the PC ship with
the app, so a device whose import gave the same graph does no solve at all. A table holds link numbers and move names
only (`from`, `to`, `walk/-`, `jump/0.3`), no geometry.

- **Where.** `src/MphRecomp.Core/Arenas/BotMoves/<archive>.tsv`, embedded as `botmoves/<archive>.tsv`.
- **The key.** `BotMoveTable.Stamp`: a hash of what a match in the arena runs on. That is `arena.json` without its
  notes and layout, the arena's objects, collision and node files, the shipped placement file (as data, so a
  checkout's line endings don't count) and `BotMoveTable.SolveVersion`.
  - Left out of `arena.json`, and nothing else: `Notes`; fields that are null or an empty list (an import from
    before a field existed has none); each pad's measured test landings (`Landed`, `Miss`, `AltLanded`, `AltMiss`),
    which nothing in a match reads and which differ from one import to the next (in-app import against the Tools
    import on one PC, 12-04).
  - Any other field counts, so a new field can only make a table stop matching. It can never make one match wrongly.
  - Checked 12-04: the in-app import and the Tools import give the same stamp (Sidehopper Station), and the Odin
    read the shipped table for 8 of 11 arenas at that point. The other three were the PC's fault, see below.
  - Also left out: a sand crate's `Delta`. It is the crate's draw matrix only, and its last digits differ between
    an import made on the Odin and one made on a PC (Mining Plaza, 12-04).
- **Solve on the importer's output, never on the PC export.** The files under `src/MphRead/bin/Debug/.../files`
  come from the `-echoesarena` export and are not what the app's importer writes (12-04: Spider Complex's objects,
  Main Quarry's graph of 589 links against the importer's 5063). Steps:
  1. `-importcheck arenas all --out <dir> --noplay` runs the app's importer on the PC for all 11 arenas.
  2. `-botprobe linksolve bots=1 "arena=<name>" hunters=samus movetable=parallel workers=6 fhroot=<dir>` per arena.
  3. Copy `<dir>/arenas/<Key>/bot_moves.tsv` to `Arenas/BotMoves/<archive>.tsv`.
  4. Run the release check below with `fhroot=<dir>`.
  Checked 12-04 on the Odin (vc 861, fresh imports): all 11 arenas read the shipped table.
- **Release check.** `-botprobe linksolve bots=1 hunters=samus movetable=check` ends with `MOVETABLE SHIPPED so far
  X/Y` and exit code 3 when an imported arena has no shipped table. Run it before a release, after the last importer
  or placement change.
- **Lookup.** `BotMoveTable.Lines`: a finished table made on the device, else the shipped table with the same stamp,
  else an unfinished one made on the device. A shipped match counts as solved (`NeedsSolve` is false).
- **When to solve again.** Raise `SolveVersion` when the move menu, the solver's grading or the player's movement
  changes. A changed importer, placement file or graph changes the stamp by itself. Either way the old tables stop
  matching, and they must be made again:
  1. For each imported arena: `MphRead.Tools -botprobe linksolve bots=1 "arena=<name>" hunters=samus
     movetable=parallel workers=6` (all 11 arenas took about 80 s on the PC, 12-04).
  2. Copy each `_archives/<archive>/bot_moves.tsv` to `src/MphRecomp.Core/Arenas/BotMoves/<archive>.tsv`.
  3. `-botprobe linksolve bots=1 hunters=samus movetable=check` lists every arena's stamp, its parts and which table
     it has (`here`, `shipped` or `none`). On a device:
     `adb shell am start -S -n com.mphrecomp.app/com.mphrecomp.app.MoveSolveTimeActivity --es check 1`, then
     `logcat -s MPHMoveSolve`. The stamps must match the PC's for the shipped tables to be used.

## Measures (every phase)

- Linkall sweep (`out/link_audit/tools/sweep.sh`, `cmp.awk`): links working and links used.
- Area reach (cmp.awk "reached"), plus a BotTour-style coverage run: % nodes visited; stuck = under 1 unit moved in 5 s.
- Head-on (`headon_v.sh` + `pairboot.py`).
- G3: rules and moves are judged on an arena nobody tuned for.

## Phases

- **P1 solver tool (PC only).** `-botprobe linksolve` writes a per-link move table for all vanilla arenas, and counts
  how many of the 357 failing links (step 3 v6 baseline) have a move. No change to the game.
- **P2 runtime playback.** Switch, capsule sweep, backstop; linkall compare; head-on (more seeds for L1, which was
  +9.8% ttk_h on v6, CI -2..+25).
- **P3 Echoes and First Hunt.** ArenaNav graph plus the solver, with the G3 transfer test on an untouched arena.
- **P4 map maker.** .shmap to ArenaNav to the solver at save time; coverage report in the editor.
- **P5 on-device bake** at import, then an Odin install (owner's OK).

## P1 results (10-26)

Tool: `-botprobe linksolve` (`src/MphRead.Tools/BotProbeLinkSolve.cs`). It drives the human seat with `CampaignInput`
and grades arrival with a copy of vanilla `IsNodeInRange`. Output is in `out/link_audit/solve_p1b/` (one file per
hunter, plus `summary.txt`).

- All links: 19,268 links over 10 vanilla arenas. Each hunter has a working move for 19,025 to 19,146 of them.
- **The 357 failing links: 307 have a move for at least one hunter, 306 for all 7.** All seven hunters give nearly the
  same result.
- Samus's move on the failing links:

  | Move | Links |
  |---|---|
  | Edge jump (`ledgejump`) | 269 |
  | Plain walk | 24 |
  | Jump | 5 |
  | Walk through a way-in chain | 3 |
  | Roll | 2 |
  | Wait | 2 |
  | Run-up jump | 1 |
  | Coast | 1 |
  | None | 50 |

  On the 24 plain-walk links, the bot's own steering fails where a straight walk works.
- Per arena (failing / solved by any hunter / solved by all hunters):

  | Arena | Failing | Any | All |
  |---|---|---|---|
  | Alinos Gateway | 5 | 5 | 5 |
  | Alinos Perch | 20 | 19 | 19 |
  | Arcterra Gateway | 34 | 27 | 27 |
  | Celestial Gateway | 26 | 8 | 8 |
  | Compression Chamber | 29 | 27 | 27 |
  | Fuel Stack | 45 | 42 | 42 |
  | Harvester | 38 | 31 | 31 |
  | Oubliette | 27 | 19 | 18 |
  | Subterranean | 33 | 32 | 32 |
  | Weapons Complex | 100 | 97 | 97 |

**Owner list (G4).** The 50 links with no move, by what the walk run ended on (Samus, `solve_p1b_unsolved_samus32.txt`):

- **Teleporter at the node.** Celestial Gateway ring nodes 83-94: links 353, 354, 355, 359, 361, 363, 370, 372, 374,
  378, 380, 384, 385. Every third ring node (83, 86, 89, 92) throws the player 23 units up within one frame. A link out
  of one can't start, and a link into one ends 22.5 above the node. This could be a rule (G1): when the node sits in a
  teleporter's volume, count stepping into the volume as arriving.
- **Target below a floor.** The straight line stops on a floor 8-14 units above the node:
  - Harvester 222, 223, 276
  - Weapons Complex 431, 435, 886
  - Celestial Gateway 68, 527, 534
  - Oubliette 116, 649

  The way down is a detour the link doesn't contain, so a vanilla bot steering straight stops there too.
- **Hazard node.** Harvester 174, 178, 182, 186 (Navigation to Hazard, 8-9 up): the player dies on the way.
- **Narrow edge or fall.** The player falls off on the way:
  - Arcterra Gateway 231, 232, 235, 740, all around nodes 49, 50 and 164 (MaxDistance 0.5)
  - Arcterra Gateway 720
  - Oubliette 17, 19, 24, 637 (nodes 4 and 157, a fall of about 25)
  - Alinos Perch 770
  - Compression Chamber 479, 484
  - Oubliette 598 (and 599 for Weavel only; the other six roll it)
- **Close but outside the range.** The player stops near the node but not within its MaxDistance:
  - Arcterra Gateway 41 (1.8 away), 181 (1.1 away)
  - Oubliette 175 (7.2 away, 4.9 up)
  - Subterranean 951
  - Fuel Stack 620, 682 (jump-pad flights from an Aerial start)
- **Death or bad start.**
  - Fuel Stack 424: the player dies 0.8 short.
  - Celestial Gateway 700, 724: the alt-form start isn't valid.

**Proposed first P2 rule (G1/G2).** Edge jump: when the next node is a step up or across a gap, and the bot is at the
edge or against a wall, jump. It uses only link and geometry properties. It covers 269 links across all 10 arenas,
none of them tuned for.

## P3 (Echoes and First Hunt, from 10-28)

**G3 arena: First Hunt MP5** (`FH MP5`, the prototype arena in the dev menu). It was picked before any P3 tuning: all six
Echoes arenas were tuned in the jitter and wall work, and First Hunt MP1-MP3 in the First Hunt thread. MP5 never had a
bot run. Nothing is tuned on it; it is only measured.

**Tool changes (PC only, no game change).**
- BotProbe `fhroot=<First Hunt import root>` and `arena=fh` run the First Hunt rooms.
- The solver menu has double jump (run-up 2, press at 0.6) and Gravity Boost (straight, at a ledge). These are tried
  only where the host has Echoes moves.
- A try that ends in the Shooting Gallery's manned turret counts as failed, and the player is unseated before the next
  start. Without this, every start after link 439 snapped back to the seat (503 false "moved at start" failures).
- `-botprobe fhroot=<root> navscc=<key>` (`BotProbeNavScc.cs`) prints the nodes ArenaNav keeps from the spawn anchors,
  against a build anchored on every floor sample.

**Echoes (`out/link_audit/solve_p3_echoes2/`, 7 hunters, all moves).** All seven hunters agree (Weavel differs on one
Crossfire Chaos link). 5,346 of 5,413 links solved (98.8%).

| Arena | Links | Solved | Not walk |
|---|---|---|---|
| Sidehopper Station | 1053 | 1041 | jump 4, coast 1 |
| Spires | 911 | 905 | jump 16, roll 2, coast 1, edge jump 1 |
| Crossfire Chaos | 864 | 848 | edge jump 6, jump 5, roll 3, climb 1 |
| Pipeline | 932 | 930 | edge jump 14, Gravity Boost 4, jump 4, roll 1 |
| Spider Complex | 696 | 685 | jump 2, coast 1, run-up 1 |
| Shooting Gallery | 957 | 937 | edge jump 16, jump 12, climb 11 |

The new Echoes moves solve 3 more links (Pipeline, Gravity Boost); the turret fix takes Shooting Gallery from 442 to 937.
Of the 67 unsolved links (`unsolved_samus.tsv`), 19 in Shooting Gallery go into nodes 189, 191 and 193 and end 5-9
above them in the air: something at those nodes throws the player up (not yet checked what).

**First Hunt (`out/link_audit/solve_p3_fh/`, 7 hunters).** The hunters differ on 2 links only.

| Arena | Links | Solved (Samus) | Not walk |
|---|---|---|---|
| Trooper Module | 918 | 918 | none |
| Assault Cradle | 1562 | 1540 | edge jump 24, roll 22, jump 8, coast 6, wait 2 |
| Ancient Vestige | 191 | 185 | jump 5, edge jump 3, roll 1 |
| Regulator | 196 | 196 | edge jump 1 |
| Morph Ball | 12 | 12 | none |
| MP5 (G3) | 12 | 12 | none (a 4-node graph, below) |

The 28 unsolved links (`unsolved_samus.tsv`) are graph faults, not missing moves:
- Drops of 5-7.5 that end about 6 above the node: the target is under a floor (Ancient Vestige 34, 104, 109, 167, 185;
  Assault Cradle 582, 601, 906, 913, 1102, 1269, 1524, 1525).
- Step-ups of 2.9 into Assault Cradle nodes 279, 281, 293 and 295 (12 links): too high for a First Hunt jump.
- Assault Cradle 1552 and 1557 (7.9 up), Ancient Vestige 166 (level, ends 4.8 short).

Trooper Module is all walk, yet its bots were stuck 16% of a 120 s run at (-4, 4, -36). That is steering or behaviour,
not a missing move.

**G3 result: MP5 fails at the graph, before the solver.** ArenaNav keeps the strongly connected part that holds the
most anchors, and the import's anchors are the 4 spawns. On MP5 that part is 4 nodes on one corner perch at y 4.4. The
main floor is a 45-node part at y 5.2 (found by anchoring on all 629 floor samples), and each spawn is 10.5 from it, but
it holds no spawn, so it is never chosen. The baseline bot run matches: 11% stuck, 31 deaths, 25 falls out of the
arena in 120 s. The moves transfer; the graph choice doesn't.

Proposed fix (owner decision; it changes `ArenaNav.Build`, game code): rank the parts by how many anchors can reach
them, then by the anchors inside, then by size. Check first that every tuned Echoes and First Hunt MP1-3 graph comes out
identical. Since MP5 motivated the fix, a fresh G3 would then be Regulator or Morph Ball (never bot-tuned).

The same fault shows on both of those (`navscc`): Morph Ball keeps 4 nodes by its spawns against a 122-node part from
floor anchors, and Regulator keeps 37 nodes around one spawn (x 155-178) while its 6 spawns run from x 0 to 249. Their
12 and 196 solved links are small graphs, not good ones. So either is a fair G3 only after the fix, measured on its
new graph.

**Owner 2026-10-28: PARKED.** Morph Ball and Regulator won't host bot matches for now (they'll be player races later),
and MP5 (the unused prototype blockout, dev menu only) is left out of bot work. So the `ArenaNav.Build` component fix
is parked: nothing bots play needs it, since MP1-3 and the Echoes arenas have sound graphs. Pick it up if bots ever go
to oddly built maps (map maker, randomizer). G3 has no untuned real arena left; it stays open until the owner names one.
Owner, later 10-28: First Hunt maps stay gated out of the public build, so all First Hunt bot work is parked too:
removing MP5 from the game, and Trooper Module's 16% stuck.

## Considered and set aside for now

- **DotRecast** (C#, zlib, so it could be borrowed): navmesh plus `DtJumpLinkBuilder`, which fits jump arcs off
  navmesh edges.
  - Not needed while ArenaNav covers candidates, and vanilla AI wants a node graph, not a navmesh.
  - Revisit if ArenaNav misses jumps on custom maps: its edge-sampling idea could go into ArenaNav without the library.
- **Fruity Prime** has no move or link solver and no unstick logic. Its bots are vanilla AI on generated `_Node.bin`
  files.
  - Its BotTour coverage metric and AltFormProbe's trial pattern (drive a non-main slot; set PrevPosition and Position
    on reset) are worth copying.
  - Fruity-Prime-private has no licence grant: borrow nothing from it.
- **Quake 3 AAS** (GPL, ideas only): typed links checked by predicting the real movement. That is this plan's pattern.

## Status and the rest of the plan (2026-11-16)

Owner, 2026-11-16: "i just want bots that intuitively know any new area like a human would but without changing their
vanilla difficulty or behavior", and a GO to finish this plan.

**Where it stands.**
- P1 (solver tool) and P3 (Echoes and First Hunt solve) are done, PC only: `BotProbeLinkSolve.cs`, `BotProbeNavScc.cs`,
  `BotProbePadSolve.cs`.
- P2 shipped as general rules rather than stored-move playback: edge jump (`PlayerAiEdgeJump.cs`, BOT EDGE JUMP), pad
  jump, edge hold, lift guard, up-lifts and arrive tick, each behind its own MatchSettings switch, with difficulty
  checked in band (Parity48, 10-29). The stored-move player (`BotLinkTick` playing the solver's move) is not built.
- The pad-throw guard (session df3e13, 11-16) sits unported in worktree `vigilant-kilby-787b58` (19/923 misses vs 37/924;
  the zero bar is unmet). Its own next idea is a per-pad stick schedule solved offline, which is this plan's pattern.
- P4 (map maker) and P5 (on-device solve) are not started.
  - 12-04: P5 is built but off, P4 is not built. See "Turn on when the map maker ships".

**The gap the Prime 1 rooms show: the graph, before the solver.** The solver only tries links that `ArenaNav.Build`
offers, and ArenaNav samples floors 4.5 apart and caps a climb at DoubleRise 3.6. Monitor Station (id 1009) came out
with no strong component (2 nodes kept, bots idle), so two jump pads were placed by hand
(`Placements/PRIME_MONITOR_STATION.json`). The owner rejects that: "i didnt want you deciding where pads were". A 1-unit
probe over the real collision found the pad ledges reachable only with hops up to ~6 per step (4.5/3.5/6.0/3.5 and
5.8/4.7/5.3), above the measured double jump (4.75). The owner says both ledges can be reached on foot, so the probe
misses something (narrow platforms, steep slopes, a move). The owner's on-foot replay of the climb is the test case.

**Steps (in order; each is PC first, then the owner's look on the Odin).**
1. **Scan finds every human route.** Change ArenaNav (or a pass before it) so the candidates cover what a human can do:
   floor sampled finer where it is narrow (small platforms, walkways; thin the nodes back to MPH spacing after), climbs
   offered up to what the solver can prove (the measured double jump and run-up arcs, not the 3.6 cap), and the
   component choice fixed (rank parts by the anchors that can reach them, the parked 10-28 fix). The solver decides
   which candidates are real. Test: the owner's Monitor Station replay route appears as solved links; then remove the
   placed pads and the room must still have one strong component. Every tuned Echoes / First Hunt graph is checked
   unchanged or better (linkall, navscc).
2. **Bots play the stored moves.** `BotLinkTick` widened to "play the solver's move" (move id, run-up, press frame),
   behind a new MatchSettings switch (off in campaign; replay format bump), with the backstop from the Pipeline section
   (step aside, replay, next-best move, mark bad and replan; never drop the link). Vanilla ROM graphs and every combat,
   aim, target and route choice stay vanilla. Difficulty: head-on and Parity48-style runs on vs off, L0-L2, inside the
   bands. Stuck and coverage: BotTour-style % nodes visited, stuck = under 1 unit moved in 5 s; the bar is zero stuck
   on the test arenas (owner rule: eliminate, not reduce). The G3 transfer test runs on an arena nobody tuned.
3. **Custom maps (P4).** The map maker runs ArenaNav plus the solver when a map is saved (background), caches the table
   beside the map, and shows a coverage report (unreached floor, links no move crosses) in the editor.
4. **On-device solve at import (P5).** The solve runs on the player's device next to ArenaNav at ROM / Echoes / Prime
   import; no map data ships. Then an Odin install.

**Step 1 results (2026-11-21, PC, pads deleted for good).** The owner's word: Monitor Station has an on-foot route
(their replay: climb from 1:11, top platform at 1:37, at 1:42 across a walkway and a jump to the far pad ledge), so the
pads stay out of `PRIME_MONITOR_STATION.json` and the scan must find the route.
- ArenaNav human mode (Prime 1 rooms only, `EchoesArena.cs` passes `human: p1 != null`): fine scan at 1.5, `Footing`
  (3 of 4 floor hits around a node), `Thin` back to MPH spacing, then long on-foot jump bridges (`Bridges`: up to 15
  across and 1.5 up, offered only where walking round costs over 2.5x the straight line).
- Solver moves `long/ledge` and `long/runup2` (the second press waits until the bot falls back below its take-off).
- Monitor Station (617 nodes, 5779 links, full solve): the big strong part is 410 nodes (was 322) and holds both old pad
  bottoms, both pad landings and the spawn floor. The replay route is solved leg by leg, including the climb
  (105.7,26 -> 110.2,30) and the walkway jump 125 -> 155 (`long/ledge`, 3 of 3). Left out: the y60-66 tops (28/24/11
  nodes); the scan offers no link to or from them, likely roof.
- Phendrana Shorelines (397 nodes, 4497 links): 389 nodes in one strong part, every pool-floor node in it. Only 38 of the
  ~400 pool exits are plain walks; the rest need a solved jump, ledge jump or climb. Today's live AI doesn't play those
  moves, which is where bots park on the pool floor (WETLOG: ~10 s stands at -40,88 and -49,98; Kanden 17.2 s, Spire
  20.6 s of 120 under water). That is step 2's job.
- Echoes and First Hunt graphs: unchanged by construction (the human-scan code only runs for Prime 1 rooms).
- Live bots on Monitor Station still don't climb to the deck: they follow the graph with vanilla link handling, so the
  solved climbs wait for step 2's stored-move player.

## Turn on when the map maker ships (owner 2026-12-04)

Owner, 12-04: "document it as something to turn on when map maker ships". Until then the on-device solve stays off.

- **Why it is needed.** The tables shipped with the app (Ship rule above) cover the 11 arenas we can solve ahead of
  time. A map made on a player's device has no shipped table, so its bots only get solved moves if the device solves
  it. The same solve is the fallback for a shipped arena whose import doesn't match its table on some device.
- **Why it can wait.** Every arena a player can reach today has a shipped table (Odin, 12-04: 11 of 11). With the
  switch off, an arena with no matching table plays as it did before tables existed.
- **The switch.** `BotMoveSolver.AtImportOn` in `Core/Arenas/BotMoveSolver.cs` (false). It gates the import's
  after-step (`EchoesArenaImportKind.After` in `Core/Import/Echoes/EchoesImportKinds.cs`), which already skips an
  arena that has a table (`BotMoveTable.NeedsSolve`), so with shipped tables it costs nothing in the normal case.
- **What is built.** The solve on the device with worker processes and resume (`SolveArena`, `SolveWorker`,
  `SolveParallel`), and the dev screen that times it (`MoveSolveTimeActivity`).
- **What is not built.** P4: a map maker map does not reach the solver. `BotMoveTable.ArenaDir` only knows the
  Echoes and Prime arenas, and nothing runs the solve when a map is saved, published or received.
- **Before flipping it.**
  1. Wire P4: a map maker map gets its graph (`ArenaNav`), a table folder and a solve at save or first play.
  2. Time one map maker map on the Odin and show the owner. The last numbers are for the shipped arenas: 587 s for
     10 arenas with 6 workers (12-04). About 45 minutes of import was ruled out by the owner.
  3. Decide where the wait goes (at save, at publish, or in the background) with the owner.
  4. Run the release check (`movetable=check`) so the shipped arenas still read their shipped tables and never solve.

## The "any map" plan (owner GO 2026-12-04, session)

Owner: "okay go with your recommendation ... i want the best possible plan to get bots to understand how to navigate any
map at all". The owner picked the following in a question widget (the owner-rulings block in memory
`project_bots_vanilla_parity.md` has them verbatim):

- **Dead links: drop and list.** On ArenaNav graphs (imported and custom maps), a link the solver proves no hunter
  crosses comes out of routing and is listed as a fault in the placer's Bot paths view. Vanilla ROM graphs stay
  untouched. This replaces Pipeline item 4's "never deleted" for our own scan's candidates.
- **Solve at import, made fast.** The owner asked "is there a way to reduce that time and do it at import". The solve
  runs inside the import, not in the background afterwards.
- **Don't wait for marks.** Build the unmarked scan first. The owner's Bot paths marks are an answer key later: a spot
  the owner marks that the scan missed is a scan bug, fixed by a general rule, never by the mark.

Step 2 as of 12-04: built, off by default (`MatchSettings.BotMovePlay`, replays 105/106 off and 107/108 on). It gained
little on its own (Gyro +1 link; Monitor 76.1% -> 78.1%) because both rooms are capped by their graphs. Hence this plan.

### Order of work

**A. Make the solve fast enough to run at import (first, because it decides whether "at import" holds).**
Measured 12-04 on PC: one core, Samus, per-link wall time (`-botprobe linksolve`, the last column of the S lines):
- **Main Gyro Chamber:** 450 links (the graph grew from 412 since 12-03), 87.6 s in all, 150 MB peak.
  - Walk links take 0.04 s each, 18% of the time.
  - The 36 links with no move take 55% of the time (1.4-2.5 s each).
- **Monitor Station, part 0/6** (cap 40): 945 links, 113.4 s, 152 MB peak. That gives about 11 min for the whole room
  on one PC core, measured with the stall exit (the 15-20 min estimate was too high).
  - No-move links take 65% of the time. Of that, 19 points are "bad start" (her from-node is unstandable) and 23 points
    are "stood" (blocked).
  - Walk links take 26% of the time.
- **The Odin:** "Odin2 Portal", `nproc` 7, 11.5 GB RAM. Its per-core speed against the PC is NOT measured yet; that is
  A's first measurement.
1. **One biped solve covers every hunter.** Checked 12-04 in `MphRead/Metadata/Player.cs`: all 8 hunters share every
   biped movement value (walk speed cap, acceleration, jump speed, gravity). Their values differ only in alt form,
   weapons and Guardian's fields. So the biped menu is solved once, with Samus. Roll links get a verify-only pass per
   alt form (try the stored roll, search only where it fails). The Prime Hunter role's speed boost is a match state,
   which the backstop covers.
2. **Node checks once per node, not per link.** A start spot she can't stand on fails the same way for every link
   leaving that node; today it is retried for every move and every link. Cache it per (node, offset, form). Nodes with
   no valid spot at all are the first thing step C drops.
3. **Geometric "can't" before simulating.** A target higher than the jump's reach (apex from JumpSpeed and gravity,
   plus the climb and double-jump margins where those moves exist) or below the kill height is "none" with no play.
4. **Honest cap accounting.** `Menu()` counts a failed try at its full limit even when the stall exit ended it early,
   which is why `solvecap=40` cut quality (384 vs 393 on Gyro). Count the frames actually played.
5. **Parallel processes.** `linkpart=k/n` already splits a solve, and 6 parts merged cleanly on PC. At import, run N
   solver processes (Android: N service processes like `:replayprep`; desktop: N relaunches), N = cores - 1 (6 on
   the Odin, ~150 MB each, about 1 GB of its 11.5 GB).
6. **Lean sim (measure first).** Step only what can touch the player: collision, platforms, hazards, pads, doors. The
   per-step cost split decides whether this is worth it.
Bar: measure the import's added time on the Odin with every arena, and report it before any install.

**B. The scan offers every human route on every ArenaNav map** (with, who now owns `ArenaNav.cs` and
`EchoesArena.cs` Nav()).
- Turn on human mode (the fine 1.5 scan, Footing, Thin, Bridges, climbs up to what the solver can prove) for Echoes
  rooms and map maker maps too, not only Prime 1 rooms. First Hunt stays parked (owner 10-28), and so do Morph Ball and
  Regulator.
- Find the routes it still misses (for example Monitor's y60-66 tops, where no link is offered) and fix them with
  general rules.
- Bump the arena importer version (`ImporterVersions.cs`) so cards show stale. No bare "re-import".
- Check: every tuned Echoes and Prime graph is unchanged or better (linkall, navscc), and there is one strong
  component.

**C. Drop dead links and nodes at import (option B), after the solve.** Take out links with no move and nodes with no
valid start spot, then re-check strong components so no spawn is stranded. Write the faults beside the table for the
Bot paths view. Pruning can change route choice, so measure L0-L2 bands on and off.

**C as built (2026-12-05, session, PC only).** The drop happens as the room loads, not at import:
`ModeNav.Cut` takes the table's `none` links (`BotMoveTable.Dead`) out of the routes, only with the stored moves on, so
no import or table key changes. A dead link is cut only where a detour exists (both ends stay in one strongly connected
part). Cutting all of them was tried first and rejected: Monitor Station lost 284 nodes and Main Gyro Chamber's graph
would split into 30/23/17, because the solver's "no move" is not proof for the live AI (pad flights, some climbs).
- Main Quarry: 42 cut, 15 kept; linkforce 53 failed of 4999 tested (1.1%), no stuck, no deaths (was 81).
- Monitor Station: 58 cut, 125 kept; 73 failed of 3683 (2.0%), 6 stuck, 2 deaths: no gain. Open there: its graph hangs
  together by dead links after the no-bot marks; nodes on lava (the 266 untested: the hazard escape pulls the bot off
  them); node 267, whose ways in are all dead; a hole beside node 311.
- Not built: dead links listed in the placer's Bot paths view; nodes with no valid start spot.

**Straight-up climb (2026-12-05, session, PC only, not in the shipped tables yet).** The solver's climb moves held the stick into the face all the way up; under a lip that takes the second jump's rise away, so rises the live bot's own climb (`BotClimb`) crosses came out `none` (Monitor Station 32->41, Main Quarry 33->32). Two moves are appended to the menu: `still/wall` (jump once stopped against a face: `Jump: 4`) and `still/0`; `Still` lets the stick go while she rises below the link's end height, then holds it at the node. Solver `none`: Monitor Station 183 -> 144, Main Quarry 57 -> 43. The shipped tables were not re-solved (`SolveVersion` unchanged); to ship the moves, raise it and re-solve all 11. It did not make Monitor Station pass (71 failed of 3713, 5 stuck, 2 died): 50 of its failures are dead links kept as the only way between two parts, which the live bot can't cross either.

**Every dead link cut (2026-12-05, session, owner GO, PC only).** This replaces the detour-only rule above and puts the straight-up climb in the shipped tables (`SolveVersion` 2, all 11 re-solved). With the stored moves on, `ModeNav.Cut` now: cuts every `none` link; leaves out a dead-end node (its ways on reach fewer than `DeadEndNodes` = 5 others) like a no-bot mark's; and sends a goal with no route to the node nearest it that the start still reaches (MPH's bot dithers on its own node otherwise, `ArenaNav.StrongComponentOf`). The solver gives a pad's own links (out of a pad node, two nodes on one spot) the walk, so a flight is never cut. Leaving out every node that can't get back to the biggest part was tried and dropped (141 of Monitor Station's nodes). Linkforce, moves on: Monitor Station 14 failed of 3563 (0.4%), 1 stuck, 0-1 died (was 71, 5, 2); Main Quarry 48 of 5000, none stuck or died. Open: links that start on lava have no solver move (Monitor Station is one-way parts because of it), the hole at node 311, Mining Plaza 174->181.

**No node at a hazard's edge (2026-12-05, session, owner "Fix it in the importer", PC only).** `ArenaNav.BuildScan` already left out floor
samples inside a no-bot box (Monitor Station's lava floor, the map maker's no-bot and kill volumes). It now also leaves out a
sample with such a floor within 1.4 m at its level (8 ways at 0.8 m and 1.4 m, 0.6 under to 0.8 over), the same test the bots
use live (`PlayerAiHazard.cs` `HazardEdgeKind`). Monitor Station: 623 -> 611 nodes, the lava "stuck" link gone, hazard-refused
links 205 -> 177; no other arena's node file changed. Still open there: four drop links to the node at (104.2 13.9 183.8) kill
the bot. Beside that node is a V ditch (a steep wall and a 45 degree slope) over empty space; a player landing in it passes
the wall face and falls out of the room. That is a collision hole, not a graph fault, and the solver reports those links as
"walk ok" because the bot passes within arrival range before it dies (a move that ends in death should count as no move).

**One ditch capped (2026-12-05, session, owner "shouldnt we cap JUST that?", PC only).** The collision hole above is closed
at import: `Prime1Room.DitchPlugs` marks a box on Monitor Station's west shore and `ArenaDitchPlug.cs` puts a flat floor in the
narrow ditch inside it, at the height where the ditch is as wide as a hunter (65 cells, 130 triangles). Run over whole arenas
the same test capped thousands of harmless slots in every arena, so it only runs in marked boxes. Result with stored moves
on: Monitor Station 16 failed of 3682 (0.43%), 0 stuck, 0 died; Main Quarry 48 of 5000. Both pass. Why this one ditch let a
player through while like-shaped slots elsewhere do not is not known.

**Spires and Mining Plaza (2026-12-05, session, PC only).** Two importer rules in `ArenaNav.cs`, both general:
(1) `BuildScan` leaves out a floor sample within 0.8 m of a deadly drop (16 probes at 0.4 and 0.8 m with no floor under them
above the kill height; a probe behind a wall at chest height doesn't count, or every room's shell edge read as a drop). Spires'
nodes 82, 106, 107 and 114 sat 0.35-0.7 m from the void on a ledge a jump up from their neighbours: the bot jumped up, ran on
past the node and fell to its death (the 9 died links). (2) `Walkable` refuses a link that falls more than `MaxDrop` and ends
with a floor over its end, below the height it first fell from (`OverFloor`, end sample only: testing every sample after a
fall cost Main Gyro Chamber 30 nodes). Mining Plaza 174 -> 181 dropped off the deck under a shelf whose corner is over the node,
and the bot stayed on the shelf (the stuck link); Main Gyro Chamber's 83 -> 66 (pinned, landed on the -6.2 floor over the node)
is gone the same way. Node files changed on 6 arenas (Spires 174 -> 168 nodes, Mining Plaza, Main Gyro Chamber, Main Quarry,
Monitor Station 611 -> 606, Phendrana Shorelines); Sidehopper, Crossfire, Pipeline, Spider Complex and Shooting Gallery are byte
for byte the same. All 6 re-solved and re-embedded; the release check is 11/11. Linkforce, stored moves on, failed of tested:
Spires 0 of 879 (was 9 died of 902); Mining Plaza 4 of 1142, 0 stuck (was 5 with 1 stuck); Main Gyro Chamber 2 of 547 (was 2 of
385: the upper deck's routes no longer all go by the refused drops, so 642 route pairs instead of 429 on the same 88 nodes);
Monitor Station 14 of 3518 (was 16); Phendrana Shorelines 7 of 4652 (was 9); Main Quarry 50 of 4979 (was 48 of 5000 at 07:59 and
53 at 01:16, within run-to-run spread). None stuck or died anywhere.

Same day, owner GO ("go ahead and do it"): Mining Plaza 174 -> 181 was still a link, because `OverFloor` looked down the
node's own column only and the shelf corner missed it by about 3 cm at the node's stored position. `OverFloor` now also
tests 8 columns at the hunter's biped radius (0.5, `Player.cs` `bipedColRadius` 2048); a floor found in one of them counts
only if nothing solid stands between it and her column at its height. 174 -> 181 and 177 -> 181 are gone. Node files changed
again on Mining Plaza, Main Gyro Chamber, Main Quarry, Monitor Station and Phendrana Shorelines (Spires and the other 5 the
same); those 5 re-solved and re-embedded, release check 11/11. Linkforce, stored moves on, failed of tested: Mining Plaza 2 of
1134; Main Gyro Chamber 2 of 540; Monitor Station 10 of 3437; Main Quarry 40 of 4945; Phendrana Shorelines 7 of 4637; Spires
unchanged (0 of 879). None stuck or died.

**D. Measure, then step 2 on by default only once the owner has seen it.** Use the step 2 measures (linkforce for 7
hunters to the 1.6% bar, natural give-ups, bands, goldens 10/10, zero stuck). Arenas: Monitor Station, Main Gyro
Chamber, Phendrana Shorelines (the pool exits step 2 was meant for) and the G3 untuned arena, a fresh map maker map.

**D results (2026-12-05, session, PC only, nothing changed in the game).** Tools `-botprobe` on a fresh
`-importcheck` output (fhroot = its root); all three arenas load their shipped tables (`movetable=check`). Run files and
scripts: side-session notes `b8e56d_step_d/`.
- **Linkforce, 7 hunters, failed of tested.** Stored moves on, every hunter passes the 1.6% bar: Monitor Station 8-12 of
  ~3,440 (Spire 47 of 3,576, 1.31%), Phendrana Shorelines 7 of 4,637 for every hunter, Main Gyro Chamber 2 of 540 for every
  hunter. Moves off: Gyro 14 of 619 (2.26%) and Spire on Monitor 126 of 3,755 (3.36%) fail; Monitor's others 1.3-1.5%,
  Shorelines 0.74%. All biped hunters share movement values, so Shorelines and Gyro come out identical per hunter.
- **Stuck.** One stuck link with moves on: Spire, Monitor 179 -> 178 (a 5.5 m gap over lava, table `ledgejump`), in the
  lava under a 4 m face she hopped for 42 s. (Cause CORRECTED in the fix list below: the link is kind 2 (jump-up) going
  2.4 m down, so the kind trigger, which needs the node 0.6 over her feet, never fired, and on kind 1/2 the stored move
  doesn't lead: nothing pressed jump. The "sloped lip / ledge test in the air" reading was wrong.)
- **Spire shows what the hazard layer hides on Monitor.** Spire takes no lava damage (`PlayerAiHazard.cs` 107, 140), so she
  keeps ~140 links that the other six abandon to the lava escape (their 159-177 "untested"). Samus with `hazard=off` fails
  the same links (fell 34, untested 25). They are lava-level climbs and drops: drops onto the 22.4 shelf that pass within
  0.7-0.9 of the node in flight and land in the lava (CORRECTED: the solver's `InRange` already needs her on the ground; these
  failed in the match for lack of steering in the fall, see the fix list), and 4 m climbs off the lava floor (`still/0`). In a match the other hunters are pulled off by the escape.
- **The rest, by class (from each run's end state; #693 and #3124 also frame-traced).** Monitor's core of 7 links fail for
  nearly every hunter: 73 -> 79 dithers on z with no x speed ~100 frames before the jump fires (passes 2.7 s when it fires
  sooner); 482 -> 484 bounces at the node, landing 0.6 under it on every try (the node sits on a rim she can't stand on);
  95 -> 120, 97 -> 105, 63 -> 53 end 0.7-1.6 from the node, pinned at its height (node beside something solid);
  439/438 -> 417 and 390 -> 438 pin at one pocket at (125.6 14.5 170.4). Shorelines: 3 pool exits fail (28 -> 5
  `ledgejump`, 31 -> 30 and 32 -> 28 `climb/ledge` dy 4.7) and 4 drops of 7.8 overshoot their node (closest 0.7-0.9).
  Gyro: 51 -> 34 (a 22 m drop) lands on a mid floor; 81 -> 28 `ledgejump` misses the ledge to the -6.2 floor.
- **Natural matches (bots-only `links`, 3 lineups covering all 7, seeds 1-6, 240 s).** Moves on vs off: give-ups a match
  Gyro 77 -> 43, Shorelines 21 -> 10, Monitor 16.5 -> 14.6; runs reached 70.8 -> 74.4%, 77.1 -> 79.5%, 67.5 -> 70.3%;
  pinned (not fighting) 4 -> 1; no bot still 5 s anywhere. Deaths that aren't kills are flat or lower (Gyro 40 -> 42,
  Monitor 24 -> 22, Shorelines 20 -> 12); kills rise (Gyro +41%) because bots that give up less meet each other more.
- **Bands (head-on, samus/kanden/spire vs the human seat, on vs off, paired bootstrap 90% CI).** Pooled over the three
  arenas: L0 (8 seeds) dps +0.9%, ttk +9.5%; L1 (24 seeds) dps +1.9%, ttk -1.6%, hit +10.7% (+1..+20); L2 (24) dps -1.9%,
  ttk -4.0%, hit +2.8%. Per arena they split. Shorelines is harder (L1 dps +22% (+10..+39), hit +23%; L2 ttk -15%
  (-25..-4)): bots spend less time under water (L1 32.9 -> 27.3 s of 240 per bot, L2 27.4 -> 24.0) and fight from dry land
  more, but still 24-40 s under water. Gyro is softer (L1 hit -24% (-40..-7); L2 dps -11% (-20..-2), engagements -34%):
  bots spend half the time on the middle level where the human seat stays (y -8..-4: 29% -> 14% of bot time; bottom 38 ->
  48%, upper deck 22 -> 32%), a route change, not aim. Monitor stays in band except L1 hit +11% (dps flat).
- **Goldens 10/10 exact (sim 22).** They play with stored moves off; no check covers a moves-on replay round trip
  (`-replaytest` has no `moveplay` switch). That check is needed before moves go on by default.
- **G3: not runnable today.** A map maker map gets the coarse scan (`MapCompiler.cs` 414 passes no `human:`), no table
  (`BotMoveTable.ArenaDir` knows only arena folders) and `-botprobe` cannot load a map maker room, so moves on = moves off
  there; it would test the coarse graph, not step 2. No untuned real arena is left (the 11 imports were tuned in this
  thread; MP5, Regulator and Morph Ball are parked, owner 10-28). G3 becomes possible with step E.

**D fix list (owner "Fix first", then "Yes, fix first", 2026-12-05, session, PC only, nothing installed).**
Each change has a Tools `-botprobe` off switch for comparing; stored moves stay off by default (`MatchStart.cs`).
- *Tried and removed:* the stored move leading a downward kind 1/2 link (Monitor got worse: 4 stuck, Kanden/Sylux
  287->285, Weavel 491->502, Spire 161->181); a line-up to the link's start before a walked drop (no gain: 280->299 still
  fell from the solver's own start, see air steering).
- *Kept:* `HostBotMoveEdge` (`moveedge=off`): on a kind 1/2 link with a stored `ledgejump`, the stored move takes over at
  the edge (on the ground, no floor ahead) and jumps there (`MovePlayEdge`). Fixes Spire 179->178 and the Shorelines pool
  exits (28->5, 31->30, 32->28) for all 7 hunters. `HostBotMoveRunFwd` (`moverunfwd=off`): a stored run-up's jump waits
  until she runs forward along the link (a back-off cut short by no floor behind the node jumped her backwards off Monitor
  287's back edge). `HostBotMoveAirSteer` (`moveair=off`): on a walked link, the stick stays at the node through a fall, as
  the solver's player does every step; the travel driver let go over the node's spot and her run carried her past narrow
  ledges (Shorelines' four 7.8 m drops to the 4.6 ledges, Monitor 491->502).
- *Linkforce, 7 hunters, all three changes on (lf5):* Phendrana Shorelines 0 failed of 4,641 for every hunter (was 7);
  Main Gyro Chamber 1 of 537 (a wall rub; was 2); Monitor Station 5-8 of ~3,475 (was 8-12), Spire 24 of 3,586 (0.67%, was
  47, 1.31%). One stuck: Kanden, Monitor 287->285 (`runup/2`): the back-off is cut short (no floor behind 287), she jumps
  from the node with no run-up, passes 0.5 from 285 at 18.3 and misses its small ledge. The solver passes `runup/2` only
  from starts 2 m back with floor under them, which the match can't reach there. Next: the solver grades a run-up only
  from a back-off the match can make (EdgeFloor along the link from the node), then re-solve Monitor. Monitor's core (73->79
  `jump/0`, 63->53 `still/0`, 482->484 rim, 139->503 wall rub, 95->120 / 97->105 / 56->74 pinned 0.7-1.6 off the node) still
  fails per link, each a match-vs-solver start mismatch needing its own trace; all end "back", none stuck.
- *287->285, the run-up check (12-05, session, reverted).* The solver grading a run-up only from a back-off the
  match can make (`EdgeFloor` along the link from the node) left 287->285 at `runup/2`: the floor behind the node on its
  line is there. The real cause: node 287 sits on a lip, and every start put on it slides 0.7 m sideways off it, not
  grounded. The match backs off from where she stands (0.6 m to the side), where there's no floor behind, while the solver's
  run-up starts 2 m back on the node's line. Tried next and reverted: the match's back-off heading for the solver's start
  spot (from - d*RunUp). The ground behind the lip falls away at her side, she slid off and fell (287->285 'untested',
  closest 3.2), and 287->286 (also `runup/2`) went from ok to 'untested'. With moves off both links fail too: node 287 is
  a spot no body can stand on. The fix belongs to node placement (a standable spot at body width) or to the solver (no
  run-up from a node she can't stand on).
- *Node 287 left out (12-05, session, in).* Owner "Just node 287": `ModeNav.Unstandable` puts one code-side spot (Monitor Station, 102.7 18.3 176.3, r 0.5) in with the no-bot marks at load, so no way leads onto node 287 (ids, ways out, graph files and stamps unchanged; no re-solve). With the stored moves on, the dead-end rule then also leaves out 285 and 286. 287->285 is gone, but in the 7-hunter sweep Samus gets a new stuck at 426->457: it wedges on the lip beside 426 and falls into a pit under 457 (131 21 146). That is the same lip class (about 80 Monitor nodes) and shows up only because the run's carried state shifts; it is ok with the mark off. Owner "Mark 426 too": node 426 (128.2 31.0 149.3) was added the same way. In the next Monitor sweep the Samus stuck was gone, but Noxus got a new wander/stuck at 354->355. That link is ok from a fresh start (the bot walks off east and wanders in carried AI state), so each sweep's one stuck moves with the run state.
- *Checks:* moves-on replay round trip `-replaytest ... moveplay=on fhroot=...` PASS on all three arenas; goldens 10/10
  exact; release check `movetable=check` 11/11 (no solver change, tables unchanged). Bands not re-measured yet (to do once
  the fixes settle). Touch switch for the Odin look: gun-adjust pause -> "BOT STORED MOVES (NEXT MATCH)" (local matches).

**E. Custom maps.** The map maker uses the same pipeline: human scan, the solve when a map is saved or a shared map is
downloaded, and the table stamped by graph hash in the map's folder (`BotMoveTable.ArenaDir` must learn map folders;
custom maps have no `arena.json`). The editor shows unreached floor and dead links as feedback for the map's author.

**F. The owner's marks as answer key.** Once the owner has marked rooms in Bot paths, a tool lists every stand mark the
unmarked scan missed and every no-bot mark the bots still reach.

Then: Odin install and the owner's by-eye look (bots in motion on Monitor, Gyro, Shorelines and a custom map).

**Pad nodes on multi-set files (2026-12-06, session [bot-bridge-search], owner GO, PC only).** The scene gives a jump pad its node only when the node file has one set (`SceneSetup.cs:120-128`), and a placed pad has none until the AI looks one up. On Main Gyro Chamber and Mining Plaza the solver therefore knew no pad nodes and graded pad flights as "moved at start" (none). The solver now looks a pad's node up itself by `PlayerAiPadRide`'s rule (2.5 m across, 2 m up or down) for a link's start; its in-range check keeps the scene-given pad nodes only, as bots in play do. `SolveVersion` 3, all 11 tables re-solved: nine keep the same moves, Gyro's dead links go 32 -> 27 and Mining Plaza's 3 -> 1. `movetable=parallel` workers hung silent on this run (cause not found; they also need `paths.txt` in the build folder), so the tables were made with `movetable=write`, about 4 minutes for all 11.
