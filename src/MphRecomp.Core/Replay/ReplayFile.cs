using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using MphRead;
using MphRead.Entities;
using MphRecomp.Campaign;
using MphRecomp.Multiplayer;

namespace MphRecomp.Replay
{
    // One step of a recorded match: the input that step applied, and the state checksum after it (ReplayState).
    public struct ReplayStep
    {
        public CampaignInput Input;
        public uint Checksum;
    }

    // One seat's result when the match ended (MatchResults: Place 0 = first, by team in team modes)
    public readonly record struct ReplayPlace(int Seat, int Place, int Points);

    // a kill (Death false) or death of one seat at a step: the playback bar's marks (format 18)
    public readonly record struct ReplayMark(int Step, byte Seat, bool Death);

    // One seat's online identity as the match had it (docs/ONLINE_PLAY.md O10: tap a name in REPLAYS -> its license as it
    // was, add friend / rival). FriendCode = the player id (null: no online identity, e.g. a LAN player who never went
    // online); Name the license name, Tag the server's 4 digits (NAME#tag; 0 = not known); LicenseJson that player's own
    // HunterLicense at the match (JSON, HunterLicense's property names). The recording device's seat comes from its own
    // files; in a LAN / online match each other human's device sends its own (ReplayLink) and the host's file carries them all.
    public readonly record struct ReplaySeatIdentity(int Seat, string? FriendCode, string Name, string? LicenseJson, int Tag = 0);

    // What the match host did to a remote seat before a step (format 19; docs/REPLAY_MODE.md R6 / finding 8): applied that
    // seat's NetInput as it came in over the network (Input = NetInput.WriteRecord's bytes: every field, incl. ViewTick for
    // lag compensation), took the seat out (it left or went silent) or let it back in (a rejoin). Playback does the same
    // before the same step, so a LAN / online host's recording re-runs exactly.
    // Format 50 adds Hit: a hit claim the host checked and took (Input = CampaignHost.ClaimRecord's bytes; Seat = the shooter),
    // applied at the start of that step (MphRecomp Net/HitClaims.cs).
    // Format 54 adds Position: a guest's own position the host checked and took (Input = CampaignHost.PositionRecord's bytes),
    // (format 55: and whether its device runs its own knockback, and the speed the host took with it),
    // applied at the start of that step (MphRecomp Net/ClientPosition.cs).
    // Format 93 adds Pickup: a served match's pickup claim the host judged and took (Input = CampaignHost.PickupRecord's
    // bytes: the item's type and place; Seat = the taker), handed to that seat at the start of that step (MphRecomp
    // Net/PickupClaims.cs).
    // Format 95 adds Shot: a served match's seat's new shot events, and whether its device sends them (Input =
    // CampaignHost's shot record: [driven u8][n u8][n x NetShotEvent]), handed to that seat at the start of that step (MphRecomp
    // Net/NetMatchSession.Shots.cs, Fruity P2).
    // Format 96 adds AimCam: a LAN guest's third-person true aim changed (Input = the seat's new HostTrueAimCam, a ushort,
    // little-endian; MphRead PlayerHostAim.cs), set on that seat at the start of that step (CampaignHost.SetRemoteTrueAim).
    public enum ReplayNetKind : byte { Input = 0, Drop = 1, Rejoin = 2, Hit = 3, Position = 4, Pickup = 5, Shot = 6, AimCam = 7 }

    public readonly record struct ReplayNetEvent(int Step, byte Seat, ReplayNetKind Kind, byte[]? Input);

    // The host's shot check of one shot or claimed hit (format 47; MphRecomp Net/ShotCheck.cs, 2026-10-19): what the shooter's
    // device reported against what the host did, at the host step it was settled. Metadata for finding missed-hit bugs: it
    // never changes how a replay plays. Kind: a shot that also went out here (OriginOff / AimOff = how far the two gun
    // positions / directions were apart, in units / degrees), a shot the device fired that never went out here, a hit its
    // screen showed whose victim the host's history had within reach then (VictimOff = how far), one it had elsewhere, or one
    // the history no longer held.
    public enum ReplayShotKind : byte { ShotMatched = 0, ShotLost = 1, ClaimAgrees = 2, ClaimDisagrees = 3, ClaimUnknown = 4 }

    public readonly record struct ReplayShotCheck(int Step, byte Seat, ReplayShotKind Kind, float OriginOff, float AimOff,
        sbyte Victim, float VictimOff);

    // A recorded match (docs/REPLAY_MODE.md). A replay re-runs the match from its inputs, so the file holds what the
    // match started from (settings, both RNG streams, every setting that changes play) and each step's input +
    // checksum. Playback refuses a file it can't play exactly (ReplayPlayer) and stops at the first failed check.
    //   file: "MPHRPLY\0", u16 format, u32 CRC-32 + u32 length of the payload, then the payload deflated.
    //   Steps are stored as given (floats by their exact bits); R2 may pack them tighter.
    //   Format 2 adds Data after AiAspect; format 1 files still load (no Data, so nothing to compare).
    //   Format 3 adds Places after Complete (each seat's result, for the REPLAYS list's win / loss); older files have none.
    //   Format 4 adds Settings.Crates after Places (Echoes arenas' weapon crates); older files read as crates off.
    //   Format 5 adds Settings.Breakables after Crates (Echoes arenas' breakables + Dark Water); older files read as off.
    //   Format 6 adds each seat's Character after Breakables (the Trooper's Shield Wall); older files have none (no Trooper).
    //   Format 7: the same layout; the Trooper wall-clings instead (D17), so a format 6 file with a Trooper is refused.
    //   Format 8: the same layout; the Trooper's alt form is the Scout Drone (D10), so an older file with a Trooper is refused.
    //   Format 9: the same layout; the Trooper splits and merges at once (no Weavel flip), so an older Trooper file is refused.
    //   Format 10: the same layout; the Trooper's drone fires in hold-to-fire bursts, so an older Trooper file is refused.
    //   Format 11: the same layout; the Trooper's drone has its cutting laser (L2), so an older Trooper file is refused.
    //   Format 12: the same layout; the laser steers with his aim, hits 10 a tick and has its own 10 s wait (the burst its
    //   2 s), so an older Trooper file is refused.
    //   Format 13 adds Settings.EchoesMoves after the Characters (Echoes arenas' Echoes movement); older files read as off.
    //   Format 14: the same layout; the Trooper's standing body (drone out) is hit as a whole biped, not Weavel's turret
    //   sphere, so an older Trooper file is refused.
    //   Format 15: the same layout; Pipeline's water moves as Echoes shipped it (no floaty water), so a format 13-14 Pipeline
    //   file with Echoes movement on is refused.
    //   Format 16: the same layout; Pipeline's Gravity Boost starts only on a second press (and stops a fall), so an older
    //   Pipeline file with Echoes movement on is refused.
    //   Format 17 adds Identities after EchoesMoves (O10: each seat's friend code / name / license snapshot, local seat
    //   only so far); metadata only, so it never changes how a match plays -- older files just have none.
    //   Format 18 adds Marks after Identities (each seat's kills and deaths by step, for the playback bar's scrubber);
    //   metadata only too -- an older file's marks are found as it plays.
    //   Format 19 (O10, network matches): each identity carries its Tag; after Marks come Net ("" local, "LAN", "online"),
    //   OwnSeat (the saving device's seat when it isn't the recording's LocalSeat: a guest's copy of the host's file) and
    //   NetEvents (each remote seat's applied input and drop, by step). Older files have none of it (local matches).
    //   Format 20: the same layout; in Echoes arenas a jump just after leaving the floor keeps the double jump
    //   (Settings.EchoesLedgeJump); older files read it as off, so they play exactly.
    //   Format 21 adds each seat's Skin after NetEvents (draw only: a Trooper's skin; older files have none, so their
    //   Troopers show MphRead's Weavel).
    //   Format 22 adds Settings.Abilities after the Skins (a LAN/online match with the Trooper's Wall Cling + Scout Drone
    //   on); older files read it as none, so a network match plays with them off as it did.
    //   Format 23 adds Settings.PirateBlaster after Abilities (the Trooper's affinity weapon, the Pirate Blaster); older
    //   files read it as off, so a Trooper's affinity pickup gives Weavel's Battlehammer as it did.
    //   Format 24: the same layout; Echoes arenas have UA pickups (Settings.EchoesAmmo) and no fall damage on landing from
    //   a jump pad (Settings.EchoesPadNoFall); older files read both as off, so they play exactly.
    //   Format 25: the same layout; the Trooper's Wall Cling needs a jump or a 2-unit fall (Settings.WallClingJumpRule, T5
    //   N10), his Scout Drone flies a jump pad's normal arc (Settings.DronePadArc, T5 N9) and Dark Samus has no walk bob
    //   (Settings.HoverWalk, T5 N13: it moves her muzzle); older files read all three as off, so they play exactly.
    //   Format 26 (T11): each step's input carries the touch controls' stylus (TouchDown + TouchDx/Dy, PlayerTouch.cs), and
    //   a network input record is NetInput's 18 bytes (its touch bytes); older files read the stylus as up (old 15-byte
    //   records are widened), so they play exactly.
    //   Format 27 (T4 N22): the same layout; the Pirate Blaster has its own weapon key (Settings.PirateBlasterKey: D-pad
    //   cycling, a guest's pick on the host); older files read it as off, so they play exactly.
    //   Format 28 (T7 N24): the same layout; bots in Echoes arenas take the graph's double-jump, gap and boost links and
    //   skip items they can't get (Settings.EchoesBotMoves); older files read it as off, so they play exactly.
    //   Format 29 (0.2.0): the same layout; with EXTRA PICKUPS on, arenas carry the owner's baked pickup placements
    //   (Settings.PlacedPickups, Arenas/PlacedPickups.cs); older files read it as off, so they play exactly.
    //   Format 30: the same layout; bots think at vanilla's 30 Hz pace (aim turn step halved per frame, per-tick random
    //   rolls on tick frames, shot leading by the beam's per-tick speed: Settings.BotTickPace); older files read it as off.
    //   Format 31: the same layout; with friendly fire off a teammate's hit is no hit at all (no knockback, invulnerability,
    //   hurt sound or bot reaction: Settings.TeamHitsIgnored); older files read it as off, so they play exactly.
    //   Format 32: the same layout; Dark Samus's morph ball hops on the jump button and holds the bomb button for the Hyper
    //   Ball instead of bombs (Settings.HyperBall, docs/DARK_SAMUS_HYPER.md); older files read it as off, so they play exactly.
    //   Format 33: the same layout; Zero Suit Samus's affinity weapon is the Paralyzer (its charged shot stuns) and she has
    //   90 health (Settings.Paralyzer, docs/ZERO_SUIT_SAMUS.md section 7); older files read it as off, so they play exactly.
    //   Format 34: the same layout; Dark Samus's Hyper Ball plays by Corruption's rules (every enemy in reach zapped in turn,
    //   the ball kicked by its arcs: Settings.HyperBallCorruption); older files read it as off, so they play exactly.
    //   Format 35: the same layout; the Trooper's standing body (drone out) takes headshots in the same zone as any hunter
    //   (Settings.DroneBodyHeadshots); older files read it as off, so they play exactly.
    //   Format 36: the same layout; with EXTRA PICKUPS on, Echoes arenas' weapon crates can also drop the Pirate Blaster
    //   (Settings.CrateBlaster, Arenas/EchoesCrates.cs); older files read it as off, so they play exactly.
    //   Format 37: the same layout; Shooting Gallery's manned turret and bomb slot (Settings.EchoesTurret,
    //   Arenas/EchoesTurret.cs); older files read it as off, so they play exactly.
    //   Format 38: the same layout; continuous shots (Shock Coil) scale their headshot damage like their damage, as the game
    //   does (Settings.ContinuousHeadshots, PlayerEntity.HostContinuousHeadshots); older files read it as off, so they play exactly.
    //   Format 39: the same layout; the zoom as the game does it: zoomed aim speed, zoom step and ease (Settings.VanillaZoom,
    //   PlayerEntity.HostVanillaZoom); older files read it as off, so they play exactly.
    //   Format 40: the same layout; the Shock Coil's ramp kept through one missed tick as the game does (Settings.ShockCoilGrace,
    //   PlayerEntity.HostShockCoilGrace); older files read it as off, so they play exactly.
    //   Format 41: the same layout; bots use Shooting Gallery's turret: they sometimes get in and shoot from it, and roll into
    //   its bomb slot against an enemy in it (Settings.EchoesTurretBots, Arenas/EchoesTurret.cs EchoesTurretBots); older
    //   files read it as off, so they play exactly.
    //   Format 42: the same layout; each step's checksum also covers Shooting Gallery's turret (state, occupant, health,
    //   aim, shots: ReplayState.AddTurret); older files' checksums were taken without it (OldTurretHash), so they verify.
    //   Format 43: the same layout; same-hunter recolours count per character + skin (Settings.RecolorPerSkin,
    //   LookAlikes.SameLookKey); older files read it as off (per look / hunter), so they play exactly.
    //   Format 44: the same layout; Dark Samus's morph ball no longer hops on the jump button (Settings.NoBallJump); older
    //   files read it as off, so their hops play exactly.
    //   Format 45 adds Settings.HyperBall after PirateBlaster, as the match played it: public builds before 0.7.0 have no
    //   Hyper Ball, so null no longer says on; formats 32-44 read it as on (every build had it), so they play exactly.
    //   Format 47 also: the Trooper's drone laser pushes nothing (Settings.DroneLaserNoPush); older files read it as off, so
    //   their laser hits play exactly.
    //   Format 47 adds ShotChecks after the Steps (a host's shot check of each shot and claimed hit its guests reported,
    //   ReplayShotCheck); metadata only, and after the steps so the REPLAYS list's header reads never touch it. Older files
    //   have none. (Format 46 was never released: 46 and 47 are both this branch's.)
    //   Format 48: the Trooper's drone ignores his own standing body, with a 20-frame wait between splits and merges
    //   (Settings.DroneSwitchRule); older files (47 too: test builds recorded some) read it as off, so they play exactly.
    //   Format 49: the drone's burst and laser waits count down while the Trooper is on foot too (Settings.DroneWaitsOnFoot);
    //   older files read it as off, so they play exactly.
    //   Format 50: an online host's hit claims (Settings.HitClaims; NetEvents of kind Hit: each claim it took, put back at its
    //   step); older files read the rule as off (no shot is kept for claims), so they play exactly.
    //   Format 51: the Trooper clings once per airtime (Settings.WallClingOnce) and the Pirate Blaster's bolts deal 10 / 14
    //   (Settings.LighterBlaster); older files read both as off, so they play exactly.
    //   Format 52: splash reaches the Trooper's standing body (Settings.DroneBodySplash); older files read it as off, so they
    //   play exactly.
    //   Format 53: one hit per blast on the Trooper (Settings.BodySplashOnce) and one player per claimed shot
    //   (Settings.ClaimOneHit); older files read both as off, so they play exactly.
    //   Format 54: an online host takes its guests' own positions (Settings.ClientPosition; NetEvents of kind Position: each
    //   one it took, put back at its step); older files read the rule as off and hold none, so they play exactly.
    //   Format 55: a Position event may carry a flags byte (13 bytes: the guest runs its own knockback, so the host hands it
    //   the push instead of pushing its copy, PlayerEntity.NetHandPush) and the speed the host took with it (25 bytes); a
    //   12-byte event is as before (the host pushes). Older files hold only those, so they play exactly; a format 54 app
    //   can't open a 55 file.
    //   Format 56: the Trooper clings only with Jump held after 0.3 s in the air (Settings.WallClingHold) and each Pirate
    //   Blaster bolt costs a shot of UA (Settings.BlasterBoltCost), its bolts dealing 9 / 13 (Settings.LighterBlaster2);
    //   older files read all three as off, so they play exactly.
    //   Format 57: bots walk off a ledge toward a drop-down node under it (Settings.BotDropOff, PlayerAiDropOff.cs) and a
    //   bot's camera shake moves only its view, not its aim (Settings.BotSteadyAim) and a bot switches to its preferred
    //   weapon before checking that the one it holds can charge (Settings.BotSwitchFirst) and a bot holds its shot while
    //   its target is behind a wall (Settings.BotFireSight, PlayerAiSight.cs) and a roaming bot's view eases toward its
    //   path's slope (Settings.BotRoamLook, PlayerAiRoamLook.cs); older files read all five as off, so they play exactly.
    //   Format 58: a Trooper bot wall-clings (Settings.BotWallCling, PlayerAiWallCling.cs) and bots break the Echoes
    //   arenas' crates (Settings.BotCrates, PlayerAiCrates.cs); older files read both as off, so they play exactly.
    //   Format 59: a bot's camera shake knocks its aim again, as a player's does (Settings.BotSteadyAim back off, owner
    //   2026-10-23: bots do what players do); format 57-58 files read it as on, so they play exactly.
    //   Format 60 adds Settings.HyperBeam after HyperBall, as the match played it (Characters.HyperBeamOn: Dark Samus's
    //   affinity weapon is the Hyper Beam, dev only, docs/DARK_SAMUS_HYPER.md H2); older files read it as off, so they play
    //   exactly.
    //   Format 61: the same layout; bots run MphRead's bot code set back to the ROM's where it differed, and FireSight holds
    //   a charge 4 ticks, not 2 s (Settings.BotVanillaParity, bots vanilla-parity review); older files read it as off, so
    //   they play exactly.
    //   Format 62 adds Settings.BotStuckFix after HyperBeam, as the match started (bots in MPH's arenas get unstuck,
    //   PlayerAiUnstick.cs); older files read it as off, so they play exactly.
    //   Format 63 adds Settings.BotSwitchOrder after BotStuckFix, as the match started (bots check their AI exits in
    //   vanilla's order on odd frames too, PlayerAi.UpdatePathWeights); older files read it as off, so they play exactly.
    //   Format 64 adds Settings.BotNodeFlat after BotSwitchOrder, as the match started (bots drop a node they stand over by
    //   horizontal distance, PlayerAi.Func2140584); older files read it as off, so they play exactly.
    //   Format 65 adds Settings.BotStuckSight after BotNodeFlat, as the match started (the stuck fix runs on a bot pinned 3 s
    //   in sight of a foe, PlayerAiUnstick.SightPinned); older files read it as off, so they play exactly.
    //   Format 66 adds Settings.BotBreakWalls after BotStuckSight, as the match started (bots shoot down a breakable wall
    //   across their way, PlayerAiWalls.cs); older files read it as off, so they play exactly.
    //   Format 67 adds Settings.BotStuckVertical after BotBreakWalls, as the match started (the stuck fix's clock waits while
    //   a bot falls or rides a lift, PlayerAiUnstick.BotUnstickTick); older files read it as off, so they play exactly.
    //   Format 68 adds Settings.BotEdgeJump after BotStuckVertical, as the match started (bots jump at a ledge or a wall short
    //   of their next node, PlayerAiEdgeJump.cs); older files read it as off, so they play exactly.
    //   Format 69 adds Settings.BotEdgePadJump after BotEdgeJump, as the match started (a bot thrown by a jump pad jumps when
    //   it comes down short of its node, PlayerAiEdgeJump.BotEdgePadJump); older files read it as off, so they play exactly.
    //   Format 70 adds Settings.BotReleaseControls after BotEdgePadJump, as the match started (a bot lets go of the controls
    //   its buttons no longer drive, PlayerAi.ProcessInput); older files read it as off, so they play exactly.
    //   Format 71 adds Settings.BotLiftGuard after BotReleaseControls, as the match started (no stuck-fix climb into a lift
    //   a bot's route doesn't go up, PlayerAiEdgeJump.LiftGuardBlocks); older files read it as off, so they play exactly.
    //   Format 72 adds Settings.BotUpLifts after BotLiftGuard, then Settings.BotArriveTick, as the match started (only a
    //   gravity volume that pushes up is a lift, PlayerAiEdgeJump.IsLift; a bot's node arrival is checked per 30 Hz tick,
    //   PlayerAi.Func2140584); older files read them as off, so they play exactly.
    //   Format 73 adds Settings.BotEdgeHold after BotArriveTick, as the match started (an edge jump's flight keeps its node
    //   until she lands, PlayerAiEdgeJump.EdgeHold); older files read it as off, so they play exactly.
    //   Format 74 adds each seat's MatchPlayer.ColourPick after BotEdgeHold (an sbyte per seat, -1 = auto: the lobby's colour
    //   pick, LookAlikes.CopyIndices); drawn only, so older files read them as auto and look as they did.
    //   Format 75 adds the gameplay mods the match ran with after the ColourPicks (docs/MOD_API.md §4.13): ModSeed (their
    //   random streams' seed), then a count and per mod its id, version, files' sha256, settings and mod.save data (JSON)
    //   as the match started. Playback needs the same mods (ReplayPlayer.CheckBeforeStart); older files read none.
    //   Format 76: the same layout; homing shots turn at the game's rate, homing / 4 per frame, not MphRead's / 2
    //   (Settings.VanillaHoming, PlayerEntity.HostVanillaHoming); older files read it as off, so they play exactly.
    //   Format 77: the same layout; a hit claim record's flags byte (b[5]) bit 2 = a head upgrade: the host's own copy of the
    //   shot hit the body, the shooter's screen the head (Net/HitClaims.cs HeadUpgrade); older files hold none, so they play
    //   exactly, and an older app refuses 77 instead of dropping the upgrade.
    //   Format 78: the same layout; a bot's climb toward a node above it lands it past the node, and its link jump waits
    //   until the ledge is in reach (Settings.BotLedgeLand, PlayerEntity.HostBotLedgeLand); older files read it as off.
    //   Format 79: the same layout; a grounded bot walking over a drop while its node lies another way steps for the node
    //   (Settings.BotEdgeGuard, PlayerEntity.HostBotEdgeGuard); older files read it as off.
    //   Also from 79: a bot carrying the octolith leaves crates alone, and one with ammo to spare shoots only near crates
    //   without walking to them (Settings.BotCrateNeed, PlayerEntity.HostBotCrateNeed); older files read it as off.
    //   Format 80: the same layout; a bot skips an item while a shut gate stands between it and its closest node
    //   and its item skips go by the item, not the entity id every placed pickup shares (Settings.BotItemWalled,
    //   PlayerEntity.HostBotItemWalled); older files read it as off.
    //   Format 81: the same layout; a grounded bot gives up at once a node further above it than a double jump and steeper
    //   than any floor (Settings.BotOutOfReach, PlayerEntity.HostBotOutOfReach); older files read it as off.
    //   Format 82: the same layout; a grounded bot half a second in one spot under its node gives the node up
    //   (Settings.BotUnderGiveUp, PlayerEntity.HostBotUnderGiveUp); older files read it as off.
    //   Format 83: the same layout; a bot skips items inside a grate's footprint (Settings.BotGrateItems,
    //   PlayerEntity.HostBotGrateItems); older files read it as off.
    //   Format 84: the same layout; a bot beside an item it has got no nearer for a second skips it, and its 3 s "beside
    //   it" count holds within 3.5 (Settings.BotItemNoGain, PlayerEntity.HostBotItemNoGain); older files read it as off.
    //   Format 85: the same layout; Nodes bots' "our node is occupied" checks read the node's seats (Settings.BotNodeOccupied,
    //   PlayerEntity.HostBotNodeOccupied); older files read it as off.
    //   Format 86: the same layout; the Echoes turret keeps its shell off for the player who jumped out while they're still
    //   under the ball's footprint (Settings.TurretLeaverFootprint, EchoesTurret.LeaverFootprint); older files read it as off.
    //   Format 87: the same layout; the Pirate Blaster's bolts deal 10 / 14 again and cost 4 UA each (Settings.BlasterBuff,
    //   PirateBlaster.HostBlasterBuff); older files read it as off.
    //   Format 88: each step's input ends with the move stick's push (CampaignInput.MovePush, a byte: 0 = the whole push,
    //   1..15 = 16ths; PlayerStickPush.cs); older files read it as the whole push, which is how they played.
    //   Format 89: then the move stick's direction (CampaignInput.MoveDir, a byte: 0 = the d-pad's bits steer, 1..120 = its
    //   angle; Input/StickCurve.cs); older files read it as 0, the d-pad's eight directions, which is how they played.
    //   Format 90: the same layout as 89; the Echoes turret's occupant takes no damage while seated, dying only with the
    //   turret (Settings.TurretSeatSafe, PlayerEntity.HostSeatSafe); older files read it as off.
    //   Format 91: the same layout; bots on an Echoes turret errand steer a strafing alt form (Trace, Weavel) the way it
    //   moves and re-plan a route they've lost (Settings.TurretBotNav, PlayerEntity.HostTurretBotNav); older files read it as off.
    //   Format 92: the same layout; a weapon pickup the rules equip switches to it while the gun is rising or lowered too
    //   (Settings.PickupEquipRaise, PlayerEntity.HostPickupEquipRaise); older files read it as off.
    //   Format 93: the same layout; the network events add Pickup (ReplayNetKind: a served match's pickup claim the host took,
    //   MphRecomp Net/PickupClaims.cs), which an older app couldn't read past.
    //   Format 94: the same layout as 93; an item one seat took isn't taken again the same step by another seat in reach
    //   (Settings.PickupOneTaker, PlayerEntity.HostPickupOneTaker); older files read it as off.
    //   Format 95: the same layout as 94; the network events add Shot (ReplayNetKind: a served match's seat's shot events,
    //   MphRecomp Net/NetMatchSession.Shots.cs), which an older app couldn't read past.
    //   Format 96: then the third-person true aim's camera (CampaignInput.TrueAim, a ushort: 0 = vanilla aim; MphRead
    //   PlayerHostAim.cs HostTrueAimCode); the network events add AimCam (a LAN guest's code). Older files read it as 0.
    //   Format 97: the same layout as 96; a Brawl Zero Suit Samus seat's alt form is her army crawl (Settings.ZeroSuitCrawl,
    //   PlayerEntity.HostCrawl); older files read it as off, so her seat rolls the Morph Ball as recorded.
    //   Format 98: the same layout as 97; a Mining Plaza / Main Quarry crate's drop counts the health crates dropped for
    //   that player that is still lying there (Settings.CrateHealthPending, MiningPlazaCrates.PendingHealth); older files
    //   read it as off.
    //   Formats 99 and 100: the same layout as 98; the Trooper's drone waits clear on every spawn
    //   (Settings.DroneWaitsResetOnSpawn, PlayerEntity.HostDroneWaitsResetOnSpawn); older files read it as off, so a life
    //   that started with the last one's waits plays exactly. Two formats because the crates' rule is off in public builds
    //   and on served match hosts (MatchStart, SecondHunt.MatchHost) while this one is on: 99 = this rule on, the crates'
    //   off; 100 = both on (98 = the crates' on, this one off; 97 = both off). SavedFormat picks the one that says both.
    //   Formats 101 and 102: the same layout as 100; a bot standing on a floor that hurts it (lava, acid, Dark Water) gets
    //   off it, and a node on such a floor is reached from beside it (Settings.BotHazardEscape, PlayerEntity.
    //   HostBotHazardEscape, owner 12-01); older files read it as off. 101 = this rule, the crates' and the drone waits' on;
    //   102 = this rule and the drone waits' on, the crates' off (99 / 100 now mean this rule off). The same formats turn on
    //   a bot rolling out of a morph node staying rolled while there's no room to stand (Settings.BotTunnelRoll, PlayerEntity.
    //   HostBotTunnelRoll, owner 12-01 Head Shot's tunnels); the two go on and off together.
    //   Formats 103 and 104: the same layout as 102; Main Quarry's exploding crate hurts the players near it as it breaks
    //   (Settings.CrateBlast, MiningPlazaCrates.Blast, owner 12-01); older files read it as off. 103 = this rule, the hazard
    //   rule, the crates' and the drone waits' on; 104 = the same with the crates' off (101 / 102 now mean this rule off).
    //   The same formats turn on Monitor Station's round platform sinking under a player (Settings.SinkPlatform, Arenas/
    //   Prime1Platform.cs, owner 12-01; older files keep it still); the two go on and off together.
    //   Formats 105 and 106: the same layout as 104; a bot thrown by a jump pad doesn't jump while the throw rises faster than
    //   a jump, nor steer into the ledge's face, and the pad's node counts as reached on the throw (Settings.BotPadThrow,
    //   PlayerEntity.HostBotPadThrow, owner 12-03); older files read it as off. 105 = this rule, the blast, the hazard rule,
    //   the crates' and the drone waits' on; 106 = the same with the crates' off (103 / 104 now mean this rule off).
    //   Formats 107 and 108: the same layout as 106; on an arena with a stored move table a bot plays the move solver's move
    //   along each link it follows (Settings.BotMovePlay, PlayerEntity.HostBotMovePlay, docs/BOT_MOVE_SOLVER.md step 2);
    //   older files read it as off. 107 = this rule and all of 105's on; 108 = the same with the crates' off (105 / 106 now
    //   mean this rule off). Written as played (MatchStart: null = off since 12-04), so 107/108 read back as on.
    //   Formats 109 and 110: the same layout as 108; Main Quarry's two tall crates with blue lights hurt the players near them
    //   as they break, as Prime's do (Settings.TallCrateBlast, MiningPlazaCrates.TallBlast, owner 12-05); older files
    //   read it as off. 109 = this rule and all of 107's on; 110 = the same with the crates' off (107 / 108 now mean this
    //   rule off).
    //   Formats 111 and 112: the same layout as 110; on an imported arena a bot never picks a goal its route table can't
    //   take it to (Settings.BotGoalReach, PlayerEntity.HostBotGoalReach, PlayerAiGoalReach.cs, owner 12-06); older files
    //   read it as off. 111 = this rule and all of 109's on; 112 = the same with the crates' off (109 / 110 now mean this
    //   rule off).
    //   Formats 113 to 116: the same layout as 112; Main Quarry's crane magnet is solid to stand on and its jump pad 3 lands
    //   on it in both crane positions (Settings.QuarryMagnet, MainQuarryCrane.Magnet, owner 12-07); older files
    //   read it as off. 113 = this rule, the goal reach rule and all of 109's on; 114 = the same with the crates' off; 115 =
    //   this rule and all of 109's on with the goal reach rule off; 116 = the same with the crates' off (111 / 112 and
    //   109 / 110 now mean this rule off).
    //   Formats 117 to 122: the same layout as 116; Monitor Station's round platform sinks only while someone is on it and
    //   rises the moment nobody is (Settings.PlatformRise, Prime1Platform.Rise, owner 12-07); older files read it as
    //   off (Prime's whole sink). All six have this rule, the quarry magnet, the tall crates' blast and every rule since 101
    //   on: 117 = the move play and the goal reach off (MatchStart's own match), crates' on; 118 = the same with the crates'
    //   off; 119 / 120 = the move play on, the goal reach off; 121 / 122 = both on (113-116 now mean this rule off). Before
    //   117 a match with the move play off (MatchStart's default since 12-04) could only be stamped 105/106, which read the
    //   tall crates' blast and the quarry magnet as off though the match played them on.
    //   Formats 123 to 128, 153 to 512 and 537 to 896 belong to rules this version doesn't have: such a file is refused.
    //   Formats 129 to 134: the same layout as 122; a human's click inside the last 9 frames of a press-only weapon's
    //   cooldown (Volt Driver, Missile, Judicator, Magmaul) fires the frame the cooldown ends (Settings.ClickBuffer,
    //   PlayerEntity.HostClickBuffer, owner 2026-12-20); older files read it as off (the cart's rule: the click is dropped).
    //   Each is 117-122's match with this rule on: 129 / 130 = the move play and the goal reach off, crates' on / off;
    //   131 / 132 = the move play on, the goal reach off; 133 / 134 = both on (117-122 now mean this rule off).
    //   Formats 135 to 140: the same layout as 134; the Hyper Beam in the beam pool as the Pirate Blaster is (Settings
    //   .HyperBeamPool, PlayerEntity.HostHyperBeamPool, EchoesCrates.Hyper, owner 2026-12-23). Each is 129-134's match with this
    //   rule on, stamped only when the match has the Hyper Beam on: without it the rule changes nothing.
    //   Formats 141 to 152: the same layout as 140; Dark Samus's missiles don't home (Settings.DarkSamusPlainMissiles, owner
    //   2026-12-23). Each is 129-140's match with this rule on, stamped only when a Dark Samus seat has no Hyper Beam for its
    //   affinity (else her missiles never homed and the rule changes nothing), so other matches stay 129-140.
    //   Formats 513 to 536: the same layout as 152; the Trooper can't cling to the placer's invisible walls
    //   (Settings.PlacedWallNoCling, PlayerEntity.HostNoClingEntity, owner 2026-12-25). Each is 129-152's match with this rule on,
    //   stamped only for a match with a Trooper in an arena whose placements have such walls.
    //   Formats 897 to 1664: 129-896 (less 768) played in Main Quarry with the crane's top solid (Settings.QuarryCraneTop off),
    //   as 0.7.0's builds before format 3201 had it. This version stamps them only for such a file saved again.
    //   Formats 1665 to 3200: the same layout as 1664; Mining Plaza's bots pass over a pickup the room has no route to until it
    //   changes, the Deathalt behind the shut gate (Settings.BotItemShut, PlayerEntity.HostBotItemShut, owner 2026-12-26). Each is
    //   129-1664's match with this rule on, stamped only for a match in Mining Plaza.
    //   Formats 3201 to 6272: the same layout as 3200; Main Quarry's crane top (the cab roof, deck, mast and the boom the rope
    //   hangs from) can't be stood on (Settings.QuarryCraneTop, MainQuarryCrane.Roof, owner 2026-12-10). Each is 129-3200's match
    //   with this rule on, stamped only for a match in Main Quarry; every older file reads it as off. The next new rule starts
    //   at 6273.
    //   Attachments (any format, not a format bump): files a match needs beyond the game's own (Attachments), as an
    //   optional block after the ShotChecks, written only when there are some. An older app stops reading before it, so
    //   it still opens the file (and refuses it for the missing arena, as before).
    //   Format 46: the same layout; an online host's lag compensation no longer shifts a homing beam (the Shock Coil, homing
    //   missiles) off its own target or Weavel's turret's shots, and shifts bombs, Lockjaw's lines + snare and the drone's laser
    //   (Settings.LagCompFix, PlayerEntity.HostLagFix);
    //   older files read it as off, so their remote seats' hits play exactly. (A 0.3.5-beta app reads up to 45: it can't open
    //   a format 46 file at all.)
    //   Format 45 also holds a served match's recording (docs/DEDICATED_SERVERS.md section 4: the match host records and sends
    //   each player a copy) with no new field: Settings.ServedHost isn't written but read back from the seats (ReadSettings:
    //   a host's recording whose LocalSeat is a remote player). An app from before that reads it as a host's own seat, which
    //   MatchSettings.Validate refuses at the start, so it saves the file and refuses to play it, never plays it wrong.
    public sealed class ReplayFile
    {
        public const int FormatVersion = 6272;
        // Bump when a code change alters how a match plays: an old replay then is refused instead of drifting.
        // (R2c: golden replays checked on every build say when.)
        // 2 (R1): matches play with Scene.HostDrawFreeSim (Spire's rocks placed whether or not a frame draws).
        // 3 (R2b): matches play with DetMathF.HostDeterministic (the same trig on every device, MphRead/Utility/DetMath.cs).
        // 4 (2026-10-17): entity collision inverts its transform the same way on every device (DetMatrix.Inverted: OpenTK
        //    used SSE3 on PCs, plain arithmetic on ARM), and Shooting Gallery's turret is in each step's checksum (format 42).
        // 5 (2026-10-26): a beam picked up in alt form is equipped as on foot (Shooting latched by firing while morphing,
        //    and the morph's gun UpDown, no longer block the pickup's equip; owner QoL, PlayerProcess.cs).
        // 6 (2026-10-27): a morph ball under a ceiling keeps vanilla's 1x push-out (the 4x hack pushed Trace/Sylux through
        //    Data Shrine's ramp tunnels, PlayerCollision.cs); docs/ACCURACY.md A10.
        // 7 (2026-10-31): in an Echoes arena a face too steep to stand on pushes a player out sideways only (no lift up it,
        //    PlayerCollision.cs; Mining Plaza's centre structure was climbable in jumps); steep = normal Y 0.1..0.5, or up to 0.85 on a face
        //    that isn't Echoes floor material (Prime's floor rule; arenas importer 13).
        // 8 (2026-11-07): Sylux's Lockjaw ride-height spring runs at vanilla's 30 Hz rate (it bobbed ~40% faster with half
        //    the swing; checked against BizHawk, PlayerCollision.cs); docs/ACCURACY.md.
        // 9 (2026-11-07): Trace, Sylux and Weavel's alt forms speed up at vanilla's rate (the whole traction every 60 Hz frame
        //    sped them up ~2x) and top out at vanilla's speed (PlayerInput.cs); docs/ACCURACY.md A12.
        // 10 (2026-11-08): those three alt forms push into a slanted lip or ledge edge at vanilla's whole per-tick traction
        //    (the A12 weighting halved it, so they stuck on edges, PlayerInput.cs); docs/ACCURACY.md A12.
        // 11 (2026-11-08): not into an edge where an upright wall faces the same way (a wall's edge: the push climbed it a
        //    little each frame and dropped back, a bob in corners that never settled, PlayerAltCamMove.cs); ACCURACY A12.
        // 12 (2026-11-08): a part move-stick push walks and rolls at that part of the traction and top speed (PlayerStickPush.cs;
        //    a whole push, keys and bots as before), and the strafing alt forms top out at vanilla's speed (A12's cap was
        //    2-8% slow, PlayerInput.cs); docs/ACCURACY.md A12.
        // 13 (2026-11-08): alt-form friction and Sylux's ride spring drop the remainder like vanilla's fixed point (a ball
        //    coasted and bobbed on forever), and the alt form's face and edge push-out depth is the cart's fx32 math, the edge
        //    depth linear (PlayerInput.cs, PlayerCollision.cs); docs/ACCURACY.md A13.
        // 14 (2026-11-13): Spire's Dialanche climbs a wall it's held into at vanilla's rate (the spikes' push-out was lost and
        //    the lift halved, so straight up barely climbed; checked against BizHawk, PlayerCollision.cs).
        // 15 (2026-11-13): the alt form's camera closes half its height gap to the ball a 30 Hz tick, as vanilla (it closed
        //    three quarters, a bouncy view; the stick steers by this camera), and Spire's ball touches a wall it climbs every
        //    few ticks as vanilla's does, so it spins slower climbing (PlayerCamera.cs, PlayerCollision.cs; BizHawk).
        //    The Hyper Beam's charged release fires a stream, as Corruption's gun does: a shot every 2 ticks for max(0.1,
        //    charge) x 2.5 s, in place of one charged bolt (PlayerHyperBeam.cs, Metadata/HyperBeam.cs; main.dol).
        // 16 (2026-11-14): a charged Hyper Beam shot (the release's stream) flies Corruption's PhazonBurst curl, WIND eased
        //    each frame from its own seeded random, for PSLT 50-80 frames, then bursts; no ricochet (BeamHyperWind.cs; the
        //    WPSC, main.dol).
        // 17 (2026-11-14): that curl's seed is its release's seat, life (the seat's deaths) and count in that life, each
        //    stream shot's the release's and its place in the stream, so every online copy flies it the same (BeamHyperWind.cs).
        // 18 (2026-11-15): the Hyper Beam's press shot flies Corruption's PhazonBeam speed, IVEC 2.5 m a frame x 1.6/2.7 =
        //    1.48 u a tick (it flew 2.0; Metadata/HyperBeam.cs, the WPSC).
        // 19 (2026-11-15): Sylux's next bomb waits vanilla's 4 ticks (8 frames; it was 7, the ammo's stale step cost one frame
        //    in place of one tick), as does his overuse lockout, so fast taps are dropped and Lockjaw doesn't hover (PlayerInput.cs).
        // 20 (2026-11-15): the Hyper Beam's stream fires every tick, as Corruption's every other 60 Hz frame (main.dol
        //    0x8018b0a8; it fired every 2 ticks), so a full release is 75 shots, and a player's charged Hyper Beam shots get
        //    their own 48 slots after the 16 (Metadata/HyperBeam.cs StreamPool, BeamProjectileEntity.ChooseBeamSlot).
        // 21 (2026-11-15): a charged Hyper Beam shot first moves (and can first hit) the frame after it's made, as Corruption's
        //    (main.dol 0x8027351c: the gun fires after the Think pass, the shot made at its LBEAM locator, 0x80071268), so its
        //    hit lands a frame later than it did and it bursts after its PSLT moves (BeamProjectileEntity.cs, BeamHyperWind.cs).
        // 22 (2026-11-18): a Brawl Zero Suit Samus seat's alt form is her army crawl, not the Morph Ball (MphRead
        //    PlayerCrawl.cs, Settings.ZeroSuitCrawl, Characters.CrawlFor; docs/ZERO_SUIT_SAMUS.md section 7).
        public const int CurrentSimVersion = 22;
        // (A replay isn't refused by the version that recorded it: 12-10..12-11 a 0.5.2..0.5.x release range was, then
        // removed by the owner's 12-11 ruling; whether one plays exactly on this build is settled by playing it, ReplayVerdict.)
        private static ReadOnlySpan<byte> Magic => "MPHRPLY\0"u8;

        public int SimVersion { get; set; } = CurrentSimVersion;
        // read from a file older than format 9 with a Trooper seat (an older Trooper: Shield Wall, or Wall Cling with
        // Weavel's alt form): refused by ReplayPlayer.CheckBeforeStart
        public bool OldTrooper { get; private set; }
        // read from a format 13-15 file of Pipeline with Echoes movement on (older water / boost): refused like OldTrooper
        public bool OldEchoesWater { get; private set; }
        // read from a file older than format 42: its checksums leave out the turret (ReplayState.Capture turretState)
        public bool OldTurretHash { get; private set; }
        public string Build { get; set; } = "";
        public string Platform { get; set; } = DescribePlatform();
        public MatchSettings Settings { get; set; } = new();
        // the RNG streams when the match's setup began (ReplayRecorder.RngAtStart)
        public uint Rng1 { get; set; }
        public uint Rng2 { get; set; }
        public float AiAspect { get; set; }
        // the arena's files that shape play, as the recording device had them (ReplayData; "" = not recorded)
        public string Data { get; set; } = "";
        // MphRead's Bugfixes / Features / Cheats values as the match ran (their Commit() strings)
        public SortedDictionary<string, string> Options { get; } = new(StringComparer.Ordinal);
        public List<ReplayStep> Steps { get; } = new();
        // the match ran to its end; a cut file (crash, battery) is still exact up to where it stops
        public bool Complete { get; set; }
        // how each seat placed (a complete match; empty = not known: an incomplete match, or a file older than format 3)
        public List<ReplayPlace> Places { get; } = new();
        // each known seat's online identity (format 17; O10). Empty on an older file, or when none is known yet.
        public List<ReplaySeatIdentity> Identities { get; } = new();
        public List<ReplayMark> Marks { get; } = new();
        // format 18 or newer: Marks is the whole match's (older: none, found as it plays)
        public bool HasMarks { get; set; } = true;
        // format 19: the match's network ("" = a local match, "LAN", "online"); the saving device's own seat (-1 = the
        // recording's LocalSeat: it recorded the match itself); what the host applied to remote seats, in step order
        public string Net { get; set; } = "";
        public int OwnSeat { get; set; } = -1;
        public List<ReplayNetEvent> NetEvents { get; } = new();
        public List<ReplayShotCheck> ShotChecks { get; } = new();
        // format 75: the gameplay mods the match ran with (cosmetic mods aren't recorded), and their random seed
        public List<ReplayMod> Mods { get; } = new();
        public ulong ModSeed { get; set; }
        // files the match needs beyond the game's own (by name), carried so the replay plays on a device without them;
        // an optional block at the end of any format (see the format notes)
        public List<ReplayAttachment> Attachments { get; } = new();
        public const int MaxAttachments = 8;
        public const int MaxAttachmentBytes = 8 << 20;
        static readonly byte[] AttachmentTag = "ATT1"u8.ToArray();
        // a network input of another size than this build's (NetInput.RecordSize), or an event it doesn't know: refused by ReplayPlayer.CheckBeforeStart
        public bool OldNetInput { get; private set; }

        // the seat this device played (a guest's copy of the host's file: its own, else the recording's)
        public int ViewerSeat => OwnSeat >= 0 ? OwnSeat : Settings.LocalSeat;

        // STREAMING (SHOW NAME off): whether a seat is this device's player: the seat with this device's friend code, else
        // the seat it played. By seat, never by name, so a stranger with the same nickname doesn't show as HUNTER too
        // (which would give the streamer's name away).
        public bool IsOwnSeat(int seat)
        {
            foreach (ReplaySeatIdentity id in Identities)
            {
                if (id.FriendCode != null && MphRecomp.Config.StreamerPrivacy.IsOwnCode(id.FriendCode)) return id.Seat == seat;
            }
            return seat == ViewerSeat && !(Settings.ServedHost && OwnSeat < 0);
        }

        public static string DescribePlatform() =>
            $"{RuntimeInformation.OSDescription.Trim()} {RuntimeInformation.ProcessArchitecture} {RuntimeInformation.FrameworkDescription}";

        public void Write(Stream stream)
        {
            var payload = new MemoryStream();
            using (var w = new BinaryWriter(payload, System.Text.Encoding.UTF8, leaveOpen: true))
            {
                w.Write(SimVersion);
                w.Write(Build);
                w.Write(Platform);
                WriteSettings(w, Settings);
                w.Write(Rng1);
                w.Write(Rng2);
                w.Write(AiAspect);
                w.Write(Data);
                w.Write(Options.Count);
                foreach ((string key, string value) in Options)
                {
                    w.Write(key);
                    w.Write(value);
                }
                w.Write(Complete);
                w.Write(Places.Count);
                foreach (ReplayPlace place in Places)
                {
                    w.Write(place.Seat);
                    w.Write(place.Place);
                    w.Write(place.Points);
                }
                WriteOpt(w, Settings.Crates);
                WriteOpt(w, Settings.Breakables);
                WriteCharacters(w, Settings);
                WriteOpt(w, Settings.EchoesMoves);
                w.Write(Identities.Count);
                foreach (ReplaySeatIdentity id in Identities)
                {
                    w.Write(id.Seat);
                    w.Write(id.FriendCode != null);
                    if (id.FriendCode != null) w.Write(id.FriendCode);
                    w.Write(id.Name);
                    w.Write(id.LicenseJson != null);
                    if (id.LicenseJson != null) w.Write(id.LicenseJson);
                    w.Write(id.Tag);
                }
                w.Write(Marks.Count);
                foreach (ReplayMark mark in Marks)
                {
                    w.Write(mark.Step);
                    w.Write(mark.Seat);
                    w.Write(mark.Death);
                }
                w.Write(Net);
                w.Write(OwnSeat);
                w.Write(NetEvents.Count);
                int lastStep = 0;
                foreach (ReplayNetEvent e in NetEvents)
                {
                    w.Write7BitEncodedInt(e.Step - lastStep); // (in step order: the gap since the last one)
                    lastStep = e.Step;
                    w.Write(e.Seat);
                    w.Write((byte)e.Kind);
                    if (e.Kind is ReplayNetKind.Input or ReplayNetKind.Hit or ReplayNetKind.Position or ReplayNetKind.Pickup
                        or ReplayNetKind.Shot or ReplayNetKind.AimCam)
                    {
                        byte[] input = e.Input ?? Array.Empty<byte>();
                        w.Write((byte)input.Length);
                        w.Write(input);
                    }
                }
                w.Write(Settings.Players.Count);
                foreach (MatchPlayer p in Settings.Players)
                {
                    w.Write(p.Skin ?? "");
                }
                WriteOpt(w, Settings.Abilities);
                WriteOpt(w, Settings.PirateBlaster); // format 23
                w.Write(Characters.HyperBallOn(Settings)); // format 45: as MatchStart played it
                w.Write(Characters.HyperBeamOn(Settings)); // format 60: as MatchStart played it
                w.Write(Settings.BotStuckFix ?? true); // format 62: as MatchStart started it
                w.Write(Settings.BotSwitchOrder ?? true); // format 63: as MatchStart started it
                w.Write(Settings.BotNodeFlat ?? true); // format 64: as MatchStart started it
                w.Write(Settings.BotStuckSight ?? true); // format 65: as MatchStart started it
                w.Write(Settings.BotBreakWalls ?? true); // format 66: as MatchStart started it
                w.Write(Settings.BotStuckVertical ?? true); // format 67: as MatchStart started it
                w.Write(Settings.BotEdgeJump ?? true); // format 68: as MatchStart started it
                w.Write(Settings.BotEdgePadJump ?? true); // format 69: as MatchStart started it
                w.Write(Settings.BotReleaseControls ?? true); // format 70: as MatchStart started it
                w.Write(Settings.BotLiftGuard ?? true); // format 71: as MatchStart started it
                w.Write(Settings.BotUpLifts ?? true); // format 72: as MatchStart started it
                w.Write(Settings.BotArriveTick ?? true); // format 72
                w.Write(Settings.BotEdgeHold ?? true); // format 73: as MatchStart started it
                foreach (MatchPlayer p in Settings.Players) w.Write((sbyte)Math.Clamp(p.ColourPick, -1, LookAlikes.Colours - 1)); // format 74
                w.Write(ModSeed); // format 75
                w.Write(Mods.Count);
                foreach (ReplayMod m in Mods)
                {
                    w.Write(m.Id);
                    w.Write(m.Version);
                    w.Write(m.Sha);
                    w.Write(m.Settings.Count);
                    foreach (var kv in m.Settings)
                    {
                        w.Write(kv.Key);
                        w.Write(kv.Value);
                    }
                    w.Write(m.Data);
                }
                w.Write(Steps.Count);
                int layout = SavedFormat(Settings); // (the layout the stamp reads: a re-saved older file keeps its own)
                foreach (ReplayStep step in Steps)
                {
                    WriteInput(w, step.Input, layout);
                    w.Write(step.Checksum);
                }
                w.Write(ShotChecks.Count); // format 47
                foreach (ReplayShotCheck c in ShotChecks)
                {
                    w.Write(c.Step);
                    w.Write(c.Seat);
                    w.Write((byte)c.Kind);
                    w.Write(c.OriginOff);
                    w.Write(c.AimOff);
                    w.Write(c.Victim);
                    w.Write(c.VictimOff);
                }
                if (Attachments.Count > 0)
                {
                    w.Write(AttachmentTag);
                    w.Write(Attachments.Count);
                    foreach (ReplayAttachment a in Attachments)
                    {
                        w.Write(a.Name);
                        w.Write(a.Bytes.Length);
                        w.Write(a.Bytes);
                    }
                }
            }
            byte[] data = payload.ToArray();
            using var head = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true);
            head.Write(Magic);
            head.Write((ushort)SavedFormat(Settings));
            head.Write(Crc32(data));
            head.Write(data.Length);
            head.Flush();
            using (var deflate = new DeflateStream(stream, CompressionLevel.Optimal, leaveOpen: true))
            {
                deflate.Write(data);
            }
        }

        // throws InvalidDataException for anything that isn't an intact replay file of this format
        public static ReplayFile Read(Stream stream) => Read(stream, headerOnly: false, out _);

        // everything but the steps (Steps stays empty; `steps` = how many the file holds), for the REPLAYS list (R3):
        // only the start of the payload is inflated and the checksum isn't checked (Read checks it before playing)
        public static ReplayFile ReadHeader(Stream stream, out int steps) => Read(stream, headerOnly: true, out steps);

        public static ReplayFile LoadHeader(string path, out int steps)
        {
            using FileStream fs = File.OpenRead(path);
            return ReadHeader(fs, out steps);
        }

        private static ReplayFile Read(Stream stream, bool headerOnly, out int stepCount)
        {
            using var head = new BinaryReader(stream, System.Text.Encoding.UTF8, leaveOpen: true);
            byte[] magic = head.ReadBytes(Magic.Length);
            if (!magic.AsSpan().SequenceEqual(Magic))
            {
                throw new InvalidDataException("not a replay file");
            }
            int format = head.ReadUInt16();
            if (format < 1 || format > FormatVersion)
            {
                throw new InvalidDataException($"replay format {format} (this build reads up to {FormatVersion})");
            }
            if (!Known(format))
            {
                throw new InvalidDataException($"replay format {format} (its match had rules this build doesn't have)");
            }
            uint crc = head.ReadUInt32();
            int length = head.ReadInt32();
            if (length < 0 || length > 256 << 20)
            {
                throw new InvalidDataException("damaged replay file (length)");
            }
            if (headerOnly)
            {
                using var deflate = new DeflateStream(stream, CompressionMode.Decompress, leaveOpen: true);
                using var hr = new BinaryReader(deflate, System.Text.Encoding.UTF8);
                try
                {
                    return ReadBody(hr, format, headerOnly: true, out stepCount);
                }
                catch (Exception ex) when (ex is EndOfStreamException or ArgumentException or OverflowException or FormatException
                    or IndexOutOfRangeException)
                {
                    throw new InvalidDataException("damaged replay file (cut short)");
                }
            }
            // (grown as it unpacks, not the header's length up front: a shared file's header is the sender's word)
            byte[] data;
            using (var deflate = new DeflateStream(stream, CompressionMode.Decompress, leaveOpen: true))
            using (var unpacked = new MemoryStream())
            {
                byte[] chunk = new byte[64 << 10];
                while (unpacked.Length < length)
                {
                    int n = deflate.Read(chunk, 0, (int)Math.Min(chunk.Length, length - unpacked.Length));
                    if (n <= 0)
                    {
                        throw new InvalidDataException("damaged replay file (cut short)");
                    }
                    unpacked.Write(chunk, 0, n);
                }
                data = unpacked.ToArray();
            }
            if (Crc32(data) != crc)
            {
                throw new InvalidDataException("damaged replay file (checksum)");
            }
            using var r = new BinaryReader(new MemoryStream(data), System.Text.Encoding.UTF8);
            try
            {
                return ReadBody(r, format, headerOnly: false, out stepCount);
            }
            catch (Exception ex) when (ex is EndOfStreamException or ArgumentException or OverflowException or FormatException
                or IndexOutOfRangeException)
            {
                // (a file put together by hand, its checksum made to match)
                throw new InvalidDataException("damaged replay file (contents)");
            }
        }

        private static ReplayFile ReadBody(BinaryReader r, int format, bool headerOnly, out int steps)
        {
            bool craneTop = format >= 3201; // (3201-6272: 129-3200 with Settings.QuarryCraneTop on)
            if (craneTop) format -= 3072;
            bool itemShut = format >= 1665; // (1665-3200: 129-1664 with Settings.BotItemShut on)
            if (itemShut) format -= 1536;
            if (format > 896) format -= 768; // (897-1664: Main Quarry with its crane top solid, Settings.QuarryCraneTop off below)
            bool noWallCling = format >= 513; // (513-536: 129-152 with Settings.PlacedWallNoCling on)
            if (noWallCling) format -= 384;
            bool plainMissiles = format >= 141; // (141-152: 129-140 with Settings.DarkSamusPlainMissiles on)
            if (plainMissiles) format -= 12;
            var file = new ReplayFile
            {
                SimVersion = r.ReadInt32(),
                Build = r.ReadString(),
                Platform = r.ReadString(),
                Settings = ReadSettings(r),
                Rng1 = r.ReadUInt32(),
                Rng2 = r.ReadUInt32(),
                AiAspect = r.ReadSingle()
            };
            if (format >= 2)
            {
                file.Data = r.ReadString();
            }
            int options = r.ReadInt32();
            for (int i = 0; i < options; i++)
            {
                string key = r.ReadString();
                file.Options[key] = r.ReadString();
            }
            file.Complete = r.ReadBoolean();
            if (format >= 3)
            {
                int places = r.ReadInt32();
                for (int i = 0; i < places; i++)
                {
                    file.Places.Add(new ReplayPlace(r.ReadInt32(), r.ReadInt32(), r.ReadInt32()));
                }
            }
            file.Settings.Crates = format >= 4 ? (r.ReadBoolean() ? r.ReadBoolean() : null) : false;
            file.Settings.Breakables = format >= 5 ? (r.ReadBoolean() ? r.ReadBoolean() : null) : false;
            if (format >= 6)
            {
                ReadCharacters(r, file.Settings);
                // older Troopers (format 6: Shield Wall; 7: Weavel's alt form; 8: Weavel's flip; 13: his standing body's
                // turret sphere): their matches can't play the same any more
                file.OldTrooper = format < 14 && file.Settings.Players.Any(p => p.Character != null);
            }
            file.Settings.EchoesMoves = format >= 13 ? (r.ReadBoolean() ? r.ReadBoolean() : null) : false;
            file.Settings.EchoesLedgeJump = format >= 20 ? null : false; // not written: on from format 20
            file.Settings.EchoesAmmo = format >= 24 ? null : false; // not written: on from format 24
            file.Settings.EchoesPadNoFall = format >= 24 ? null : false; // not written: on from format 24
            file.Settings.WallClingJumpRule = format >= 25 ? null : false; // not written: on from format 25
            file.Settings.DronePadArc = format >= 25 ? null : false; // not written: on from format 25
            file.Settings.HoverWalk = format >= 25 ? null : false; // not written: on from format 25
            file.Settings.PirateBlasterKey = format >= 27 ? null : false; // not written: on from format 27
            file.Settings.EchoesBotMoves = format >= 28 ? null : false; // not written: on from format 28
            file.Settings.PlacedPickups = format >= 29 ? null : false; // not written: on from format 29
            file.Settings.BotTickPace = format >= 30 ? null : false; // not written: on from format 30
            file.Settings.TeamHitsIgnored = format >= 31 ? null : false; // not written: on from format 31
            file.Settings.HyperBall = format >= 32; // on from format 32 (from format 45 the file says, after PirateBlaster)
            file.Settings.Paralyzer = format >= 33 ? null : false; // not written: on from format 33
            file.Settings.HyperBallCorruption = format >= 34 ? null : false; // not written: on from format 34
            file.Settings.DroneBodyHeadshots = format >= 35 ? null : false; // not written: on from format 35
            file.Settings.CrateBlaster = format >= 36 ? null : false; // not written: on from format 36
            file.Settings.EchoesTurret = format >= 37 ? null : false; // not written: on from format 37
            file.Settings.ContinuousHeadshots = format >= 38 ? null : false; // not written: on from format 38
            file.Settings.VanillaZoom = format >= 39 ? null : false; // not written: on from format 39
            file.Settings.ShockCoilGrace = format >= 40 ? null : false; // not written: on from format 40
            file.Settings.VanillaHoming = format >= 76 ? null : false; // not written: on from format 76
            file.Settings.BotLedgeLand = format >= 78 ? null : false; // not written: on from format 78
            file.Settings.BotEdgeGuard = format >= 79 ? null : false; // not written: on from format 79
            file.Settings.BotCrateNeed = format >= 79 ? null : false; // not written: on from format 79
            file.Settings.BotItemWalled = format >= 80 ? null : false; // not written: on from format 80
            file.Settings.BotOutOfReach = format >= 81 ? null : false; // not written: on from format 81
            file.Settings.BotUnderGiveUp = format >= 82 ? null : false; // not written: on from format 82
            file.Settings.BotGrateItems = format >= 83 ? null : false; // not written: on from format 83
            file.Settings.BotItemNoGain = format >= 84 ? null : false; // not written: on from format 84
            file.Settings.BotNodeOccupied = format >= 85 ? null : false; // not written: on from format 85
            file.Settings.TurretLeaverFootprint = format >= 86 ? null : false; // not written: on from format 86
            file.Settings.BlasterBuff = format >= 87 ? null : false; // not written: on from format 87
            file.Settings.TurretSeatSafe = format >= 90 ? null : false; // not written: on from format 90
            file.Settings.TurretBotNav = format >= 91 ? null : false; // not written: on from format 91
            file.Settings.PickupEquipRaise = format >= 92 ? null : false; // not written: on from format 92
            file.Settings.PickupOneTaker = format >= 94 ? null : false; // not written: on from format 94
            file.Settings.ZeroSuitCrawl = format >= 97 ? null : false; // not written: on from format 97
            file.Settings.CrateHealthPending = format == 98 || format == 100 || format == 101 || format == 103 || format == 105 || format == 107 || format == 109 || format == 111 || format == 113 || format == 115 || format == 117 || format == 119 || format == 121 || format == 123 || format == 125 || format == 127 || format == 129 || format == 131 || format == 133 || format == 135 || format == 137 || format == 139; // not written: on in 98, 100, 101, 103, 105, 107, 109, 111, 113, 115, 117, 119 and 121, off in 99, 102, 104, 106, 108, 110, 112, 114, 116, 118, 120 and 122 (said outright: a public build plays null as off)
            file.Settings.EchoesTurretBots = format >= 41 ? null : false; // not written: on from format 41
            file.Settings.RecolorPerSkin = format >= 43 ? null : false; // not written: on from format 43
            file.Settings.NoBallJump = format >= 44 ? null : false; // not written: on from format 44
            file.Settings.DroneLaserNoPush = format >= 47 ? null : false; // not written: on from format 47
            file.Settings.DroneSwitchRule = format >= 48 ? null : false; // not written: on from format 48
            file.Settings.DroneWaitsOnFoot = format >= 49 ? null : false; // not written: on from format 49
            file.Settings.DroneWaitsResetOnSpawn = format >= 99 ? null : false; // not written: on from format 99 (99 and 100)
            file.Settings.BotHazardEscape = format >= 101 ? null : false; // not written: on from format 101 (101 and 102)
            file.Settings.BotTunnelRoll = format >= 101 ? null : false; // (the same formats)
            file.Settings.CrateBlast = format >= 103 ? null : false; // not written: on from format 103 (103 and 104)
            file.Settings.SinkPlatform = format >= 103 ? null : false; // (the same formats)
            file.Settings.BotPadThrow = format >= 105 ? null : false; // not written: on from format 105 (105 and 106)
            file.Settings.BotMovePlay = format >= 107 && format != 117 && format != 118 && format != 123 && format != 124 && format != 129 && format != 130 && format != 135 && format != 136; // not written: on from format 107 (107 and 108), written as played (off in 117 and 118)
            file.Settings.TallCrateBlast = format >= 109 ? null : false; // not written: on from format 109 (109 and 110)
            file.Settings.BotGoalReach = format is (>= 111 and <= 114) or 121 or 122 or 127 or 128 or 133 or 134 or 139 or 140; // not written: on in 111-114, 121 and 122, written as played (off in 115-120)
            file.Settings.QuarryMagnet = format >= 113 ? null : false; // not written: on from format 113 (113 to 122)
            file.Settings.QuarryCraneTop = craneTop ? null : false; // not written: on in formats 3201 to 6272
            file.Settings.PlatformRise = format >= 117 ? null : false; // not written: on from format 117 (117 to 128)
            file.Settings.ClickBuffer = format >= 129 ? null : false; // not written: on from format 129 (129 to 134)
            file.Settings.BotItemShut = itemShut; // not written: on in formats 1665 to 3200 (kept as true, so a copy keeps its format)
            file.Settings.PlacedWallNoCling = noWallCling; // not written: on in formats 513 to 536 (kept as true, so a copy keeps its format)
            file.Settings.DarkSamusPlainMissiles = plainMissiles ? null : false; // not written: on in formats 141 to 152
            file.Settings.HyperBeamPool = format >= 135 ? null : false; // not written: on from format 135 (135 to 140)
            file.Settings.HitClaims = format >= 50 ? null : false; // not written: on from format 50
            file.Settings.WallClingOnce = format >= 51 ? null : false; // not written: on from format 51
            file.Settings.LighterBlaster = format >= 51 ? null : false; // not written: on from format 51
            file.Settings.DroneBodySplash = format >= 52 ? null : false; // not written: on from format 52
            file.Settings.BodySplashOnce = format >= 53 ? null : false; // not written: on from format 53
            file.Settings.ClaimOneHit = format >= 53 ? null : false; // not written: on from format 53
            file.Settings.ClientPosition = format >= 54 ? null : false; // not written: on from format 54
            file.Settings.WallClingHold = format >= 56 ? null : false; // not written: on from format 56
            file.Settings.BlasterBoltCost = format >= 56 ? null : false; // not written: on from format 56
            file.Settings.LighterBlaster2 = format >= 56 ? null : false; // not written: on from format 56
            file.Settings.BotDropOff = format >= 57 ? null : false; // not written: on from format 57
            file.Settings.BotSteadyAim = format is 57 or 58; // not written: on in formats 57-58 only
            file.Settings.BotSwitchFirst = format >= 57 ? null : false; // not written: on from format 57
            file.Settings.BotFireSight = format >= 57 ? null : false; // not written: on from format 57
            file.Settings.BotRoamLook = format >= 57 ? null : false; // not written: on from format 57
            file.Settings.BotWallCling = format >= 58 ? null : false; // not written: on from format 58
            file.Settings.BotCrates = format >= 58 ? null : false; // not written: on from format 58
            file.Settings.BotVanillaParity = format >= 61 ? null : false; // not written: on from format 61
            file.Settings.LagCompFix = format >= 46 ? null : false; // not written: on from format 46
            file.OldTurretHash = format < 42;
            file.OldEchoesWater = format < 16 && file.Settings.EchoesMoves != false
                && file.Settings.Arena == MphRecomp.Arenas.EchoesArena.Find("M04_Pipeline")?.Room;
            if (format >= 17)
            {
                int identities = r.ReadInt32();
                for (int i = 0; i < identities; i++)
                {
                    int seat = r.ReadInt32();
                    string? friendCode = r.ReadBoolean() ? r.ReadString() : null;
                    string name = r.ReadString();
                    string? licenseJson = r.ReadBoolean() ? r.ReadString() : null;
                    int tag = format >= 19 ? r.ReadInt32() : 0;
                    file.Identities.Add(new ReplaySeatIdentity(seat, friendCode, name, licenseJson, tag));
                }
            }
            file.HasMarks = format >= 18;
            if (format >= 18)
            {
                int marks = r.ReadInt32();
                for (int i = 0; i < marks; i++)
                {
                    file.Marks.Add(new ReplayMark(r.ReadInt32(), r.ReadByte(), r.ReadBoolean()));
                }
            }
            if (format >= 19)
            {
                file.Net = r.ReadString();
                file.OwnSeat = r.ReadInt32();
                int events = r.ReadInt32();
                int step = 0;
                for (int i = 0; i < events; i++)
                {
                    step += r.Read7BitEncodedInt();
                    byte seat = r.ReadByte();
                    var kind = (ReplayNetKind)r.ReadByte();
                    byte[]? input = kind == ReplayNetKind.Input || kind == ReplayNetKind.Hit && format >= 50
                        || kind == ReplayNetKind.Position && format >= 54 || kind == ReplayNetKind.Pickup && format >= 93
                        || kind == ReplayNetKind.Shot && format >= 95 || kind == ReplayNetKind.AimCam && format >= 96
                        ? r.ReadBytes(r.ReadByte()) : null;
                    if (format < 26 && input != null && input.Length == MphRecomp.Multiplayer.Net.NetInput.OldRecordSize)
                    {
                        input = MphRecomp.Multiplayer.Net.NetInput.UpgradeOldRecord(input); // (no touch bytes: the stylus up)
                    }
                    if (kind == ReplayNetKind.Hit && format >= 50)
                    {
                        if (input!.Length != MphRecomp.Campaign.CampaignHost.ClaimRecordSize) file.OldNetInput = true;
                    }
                    else if (kind == ReplayNetKind.Position && format >= 54)
                    {
                        if (!MphRecomp.Campaign.CampaignHost.IsPositionRecord(input!)) file.OldNetInput = true;
                    }
                    else if (kind == ReplayNetKind.Pickup && format >= 93)
                    {
                        if (input!.Length != MphRecomp.Campaign.CampaignHost.PickupRecordSize) file.OldNetInput = true;
                    }
                    else if (kind == ReplayNetKind.Shot && format >= 95)
                    {
                        if (!MphRecomp.Campaign.CampaignHost.IsShotRecord(input!)) file.OldNetInput = true;
                    }
                    else if (kind == ReplayNetKind.AimCam && format >= 96)
                    {
                        if (input!.Length != 2) file.OldNetInput = true;
                    }
                    else if (input != null && input.Length != MphRecomp.Multiplayer.Net.NetInput.RecordSize || kind > ReplayNetKind.Rejoin)
                    {
                        file.OldNetInput = true; // (a network input or event this build doesn't have)
                    }
                    file.NetEvents.Add(new ReplayNetEvent(step, seat, kind, input));
                }
            }
            if (format >= 21)
            {
                int seats = r.ReadInt32();
                for (int i = 0; i < seats; i++)
                {
                    string skin = r.ReadString();
                    if (i < file.Settings.Players.Count) file.Settings.Players[i].Skin = skin.Length == 0 ? null : skin;
                }
            }
            file.Settings.Abilities = format >= 22 ? (r.ReadBoolean() ? r.ReadBoolean() : null) : null;
            file.Settings.PirateBlaster = format >= 23 ? (r.ReadBoolean() ? r.ReadBoolean() : null) : false;
            if (format >= 45) file.Settings.HyperBall = r.ReadBoolean();
            file.Settings.HyperBeam = format >= 60 ? r.ReadBoolean() : false;
            file.Settings.BotStuckFix = format >= 62 ? r.ReadBoolean() : false;
            file.Settings.BotSwitchOrder = format >= 63 ? r.ReadBoolean() : false;
            file.Settings.BotNodeFlat = format >= 64 ? r.ReadBoolean() : false;
            file.Settings.BotStuckSight = format >= 65 ? r.ReadBoolean() : false;
            file.Settings.BotBreakWalls = format >= 66 ? r.ReadBoolean() : false;
            file.Settings.BotStuckVertical = format >= 67 ? r.ReadBoolean() : false;
            file.Settings.BotEdgeJump = format >= 68 ? r.ReadBoolean() : false;
            file.Settings.BotEdgePadJump = format >= 69 ? r.ReadBoolean() : false;
            file.Settings.BotReleaseControls = format >= 70 ? r.ReadBoolean() : false;
            file.Settings.BotLiftGuard = format >= 71 ? r.ReadBoolean() : false;
            file.Settings.BotUpLifts = format >= 72 ? r.ReadBoolean() : false;
            file.Settings.BotArriveTick = format >= 72 ? r.ReadBoolean() : false;
            file.Settings.BotEdgeHold = format >= 73 ? r.ReadBoolean() : false;
            if (format >= 74)
                foreach (MatchPlayer p in file.Settings.Players)
                {
                    int pick = r.ReadSByte();
                    p.ColourPick = pick >= 0 && pick < LookAlikes.Colours ? pick : -1;
                }
            if (format >= 75)
            {
                file.ModSeed = r.ReadUInt64();
                int mods = r.ReadInt32();
                if (mods < 0 || mods > 1000) throw new InvalidDataException("damaged replay file (mods)");
                for (int i = 0; i < mods; i++)
                {
                    var m = new ReplayMod { Id = r.ReadString(), Version = r.ReadString(), Sha = r.ReadString() };
                    int count = r.ReadInt32();
                    if (count < 0 || count > 10000) throw new InvalidDataException("damaged replay file (mod settings)");
                    for (int j = 0; j < count; j++) m.Settings[r.ReadString()] = r.ReadString();
                    m.Data = r.ReadString();
                    file.Mods.Add(m);
                }
            }
            steps = r.ReadInt32();
            // (each step is at least its 4-byte checksum: a count past what's left is a made-up file)
            if (steps < 0 || r.BaseStream.CanSeek && steps > (r.BaseStream.Length - r.BaseStream.Position) / 4)
            {
                throw new InvalidDataException("damaged replay file (steps)");
            }
            if (headerOnly)
            {
                return file;
            }
            file.Steps.Capacity = steps;
            for (int i = 0; i < steps; i++)
            {
                file.Steps.Add(new ReplayStep { Input = ReadInput(r, format), Checksum = r.ReadUInt32() });
            }
            if (format >= 47)
            {
                int checks = r.ReadInt32();
                for (int i = 0; i < checks; i++)
                {
                    file.ShotChecks.Add(new ReplayShotCheck(r.ReadInt32(), r.ReadByte(), (ReplayShotKind)r.ReadByte(), r.ReadSingle(),
                        r.ReadSingle(), r.ReadSByte(), r.ReadSingle()));
                }
            }
            // (only a whole unpacked payload has a length: the header-only read returned before the steps)
            if (r.BaseStream.CanSeek && r.BaseStream.Length - r.BaseStream.Position >= AttachmentTag.Length + 4
                && r.ReadBytes(AttachmentTag.Length).AsSpan().SequenceEqual(AttachmentTag))
            {
                int count = r.ReadInt32();
                if (count < 0 || count > MaxAttachments)
                {
                    throw new InvalidDataException("damaged replay file (attachments)");
                }
                for (int i = 0; i < count; i++)
                {
                    string name = r.ReadString();
                    int length = r.ReadInt32();
                    if (length < 0 || length > MaxAttachmentBytes || length > r.BaseStream.Length - r.BaseStream.Position)
                    {
                        throw new InvalidDataException("damaged replay file (attachments)");
                    }
                    file.Attachments.Add(new ReplayAttachment(name, r.ReadBytes(length)));
                }
            }
            return file;
        }

        // the format a file is stamped with: formats 75-87 share one layout and differ only in rules that aren't written
        // but read from the format, so a loaded older file saved again (a live feed, a shared or renamed copy) keeps the
        // format that turns its rules off, instead of turning them on and drifting
        static int SavedFormat(MatchSettings s)
        {
            bool crates = s.CrateHealthPending ?? true; // (as MatchStart played it)
            // the move play and the goal reach rule as MatchStart played them (null = off: 12-04, owner 12-06 "Off for now").
            // 117/118 = the platform rise and every rule since 101 on but those two (MatchStart's own match); 119/120 = the same
            // with the move play on; 121/122 = with both on. NOT representable: the goal reach on with the move play off,
            // stamped 117/118 = it off (only Tools -botprobe asks for that)
            bool play = s.BotMovePlay ?? false, reach = s.BotGoalReach ?? false;
            int f = !play ? (crates ? 129 : 130) : !reach ? (crates ? 131 : 132) : (crates ? 133 : 134);
            // (117-122: the same match with the click buffer off)
            if (s.HyperBeamPool != false && s.ClickBuffer != false && Characters.HyperBeamOn(s)) f += 6; // (135-140)
            if (s.ClickBuffer == false) f -= 12;
            if (s.PlatformRise == false) f = !play ? (crates ? 105 : 106) : reach ? (crates ? 113 : 114) : (crates ? 115 : 116);
            if (s.QuarryMagnet == false) f = reach ? (crates ? 111 : 112) : (crates ? 109 : 110);
            if (s.TallCrateBlast == false) f = crates ? 107 : 108;
            if (!play && f < 117) f = crates ? 105 : 106; // (107-116 say the move play on)
            if (s.BotPadThrow == false) f = crates ? 103 : 104;
            if (s.CrateBlast == false || s.SinkPlatform == false) f = crates ? 101 : 102; // (the two go together)
            if (s.BotHazardEscape == false || s.BotTunnelRoll == false) f = crates ? 100 : 99; // (the two go together)
            if (s.DroneWaitsResetOnSpawn == false) f = crates ? 98 : 97;
            if (s.ZeroSuitCrawl == false) f = 96;
            if (s.PickupOneTaker == false) f = 93;
            if (s.PickupEquipRaise == false) f = 91;
            if (s.TurretBotNav == false) f = 90;
            if (s.TurretSeatSafe == false) f = Math.Min(f, 89);
            if (s.BlasterBuff == false) f = 86;
            if (s.TurretLeaverFootprint == false) f = Math.Min(f, 85);
            if (s.BotNodeOccupied == false) f = Math.Min(f, 84);
            if (s.BotItemNoGain == false) f = Math.Min(f, 83);
            if (s.BotGrateItems == false) f = Math.Min(f, 82);
            if (s.BotUnderGiveUp == false) f = Math.Min(f, 81);
            if (s.BotOutOfReach == false) f = Math.Min(f, 80);
            if (s.BotItemWalled == false) f = Math.Min(f, 79);
            if (s.BotEdgeGuard == false || s.BotCrateNeed == false) f = Math.Min(f, 78);
            if (s.BotLedgeLand == false) f = Math.Min(f, 77);
            if (s.VanillaHoming == false) f = Math.Min(f, 75);
            if (f >= 129 && s.DarkSamusPlainMissiles != false && s.Players.Any(p => Characters.IsDarkSamus(p)
                && Characters.AffinityBeamFor(s, p) == null)) f += 12; // (141-152)
            if (f >= 129 && (s.PlacedWallNoCling ?? TrooperByPlacedWalls(s))) f += 384; // (513-536)
            if (f >= 129 && Arenas.EchoesArena.Find(s.Arena)?.Key == Arenas.MainQuarry.Key) f += s.QuarryCraneTop == false ? 768 : 3072; // (897-1664, 3201-6272)
            if (f >= 129 && (s.BotItemShut ?? RoomOpensLater(s))) f += 1536; // (1665-3200)
            return f;
        }

        // Mining Plaza, the one arena with room states (its gate opens mid-match): null Settings.BotItemShut changes nothing in any other
        internal static bool RoomOpensLater(MatchSettings s) => Arenas.EchoesArena.Find(s.Arena)?.Key == Arenas.MiningPlaza.Key;

        // a Trooper in an arena whose placements have invisible walls (null Settings.PlacedWallNoCling: it changes nothing in any
        // other match)
        static bool TrooperByPlacedWalls(MatchSettings s) => s.Players.Any(Characters.HasWallCling)
            && Metadata.GetRoomByName(s.Arena) is ({ }, int id)
            && Arenas.PlacedPickups.Files.TryGetValue(id, out Arenas.PickupPlacement.FileData? file) && file.Walls is { Count: > 0 };

        // the formats this build can play (above): the others say rules it doesn't have
        static bool Known(int format)
        {
            if (format > 3200) format -= 3072;
            if (format > 1664) format -= 1536;
            if (format > 896) format -= 768;
            return format is <= 122 or (>= 129 and <= 152) or (>= 513 and <= 536);
        }

        public void Save(string path)
        {
            using FileStream fs = File.Create(path);
            Write(fs);
        }

        public static ReplayFile Load(string path)
        {
            using FileStream fs = File.OpenRead(path);
            return Read(fs);
        }

        // a deep copy, so a caller changing its settings later doesn't change the recording
        public static MatchSettings CopySettings(MatchSettings s)
        {
            var ms = new MemoryStream();
            using (var w = new BinaryWriter(ms, System.Text.Encoding.UTF8, leaveOpen: true))
            {
                WriteSettings(w, s);
            }
            ms.Position = 0;
            using var r = new BinaryReader(ms, System.Text.Encoding.UTF8);
            MatchSettings copy = ReadSettings(r);
            copy.Crates = s.Crates; // stored after Places (format 4), not in the settings block
            copy.Breakables = s.Breakables; // after Crates (format 5)
            copy.EchoesMoves = s.EchoesMoves; // after the Characters (format 13)
            copy.EchoesLedgeJump = s.EchoesLedgeJump; // format 20 (not written)
            copy.EchoesAmmo = s.EchoesAmmo; // format 24 (not written)
            copy.EchoesPadNoFall = s.EchoesPadNoFall; // format 24 (not written)
            copy.WallClingJumpRule = s.WallClingJumpRule; // format 25 (not written)
            copy.DronePadArc = s.DronePadArc; // format 25 (not written)
            copy.HoverWalk = s.HoverWalk; // format 25 (not written)
            copy.PirateBlasterKey = s.PirateBlasterKey; // format 27 (not written)
            copy.EchoesBotMoves = s.EchoesBotMoves; // format 28 (not written)
            copy.PlacedPickups = s.PlacedPickups; // format 29 (not written)
            copy.BotTickPace = s.BotTickPace; // format 30 (not written)
            copy.TeamHitsIgnored = s.TeamHitsIgnored; // format 31 (not written)
            copy.HyperBall = s.HyperBall; // format 32 (written from format 45)
            copy.Paralyzer = s.Paralyzer; // format 33 (not written)
            copy.HyperBeam = s.HyperBeam; // format 60
            copy.BotStuckFix = s.BotStuckFix; // format 62
            copy.BotSwitchOrder = s.BotSwitchOrder; // format 63
            copy.BotNodeFlat = s.BotNodeFlat; // format 64
            copy.BotStuckSight = s.BotStuckSight; // format 65
            copy.BotBreakWalls = s.BotBreakWalls; // format 66
            copy.BotStuckVertical = s.BotStuckVertical; // format 67
            copy.BotEdgeJump = s.BotEdgeJump; // format 68
            copy.BotEdgePadJump = s.BotEdgePadJump; // format 69
            copy.BotReleaseControls = s.BotReleaseControls; // format 70
            copy.BotLiftGuard = s.BotLiftGuard; // format 71
            copy.BotUpLifts = s.BotUpLifts; // format 72
            copy.BotArriveTick = s.BotArriveTick; // format 72
            copy.BotEdgeHold = s.BotEdgeHold; // format 73

            copy.HyperBallCorruption = s.HyperBallCorruption; // format 34 (not written)
            copy.DroneBodyHeadshots = s.DroneBodyHeadshots; // format 35 (not written)
            copy.CrateBlaster = s.CrateBlaster; // format 36 (not written)
            copy.EchoesTurret = s.EchoesTurret; // format 37 (not written)
            copy.ContinuousHeadshots = s.ContinuousHeadshots; // format 38 (not written)
            copy.VanillaZoom = s.VanillaZoom; // format 39 (not written)
            copy.ShockCoilGrace = s.ShockCoilGrace; // format 40 (not written)
            copy.VanillaHoming = s.VanillaHoming; // format 76 (not written)
            copy.BotLedgeLand = s.BotLedgeLand; // format 78 (not written)
            copy.BotEdgeGuard = s.BotEdgeGuard; // format 79 (not written)
            copy.BotCrateNeed = s.BotCrateNeed; // format 79 (not written)
            copy.BotItemWalled = s.BotItemWalled; // format 80 (not written)
            copy.BotOutOfReach = s.BotOutOfReach; // format 81 (not written)
            copy.BotUnderGiveUp = s.BotUnderGiveUp; // format 82 (not written)
            copy.BotGrateItems = s.BotGrateItems; // format 83 (not written)
            copy.BotItemNoGain = s.BotItemNoGain; // format 84 (not written)
            copy.BotHazardEscape = s.BotHazardEscape; // formats 101-102 (not written)
            copy.BotTunnelRoll = s.BotTunnelRoll;
            copy.CrateBlast = s.CrateBlast; // formats 103-104 (not written)
            copy.SinkPlatform = s.SinkPlatform; // (the same)
            copy.BotPadThrow = s.BotPadThrow; // formats 105-106 (not written)
            copy.BotMovePlay = s.BotMovePlay; // formats 107-108 (not written)
            copy.TallCrateBlast = s.TallCrateBlast; // formats 109-110 (not written)
            copy.BotGoalReach = s.BotGoalReach; // formats 111-112 (not written)
            copy.QuarryMagnet = s.QuarryMagnet; // formats 113-122 (not written)
            copy.QuarryCraneTop = s.QuarryCraneTop; // formats 3201-6272 (not written)
            copy.PlatformRise = s.PlatformRise; // formats 117-128 (not written)
            copy.HyperBeamPool = s.HyperBeamPool; // formats 135-140 (not written)
            copy.BotItemShut = s.BotItemShut; // formats 1665-3200 (not written)
            copy.PlacedWallNoCling = s.PlacedWallNoCling; // formats 513-536 (not written)
            copy.DarkSamusPlainMissiles = s.DarkSamusPlainMissiles; // formats 141-152 (not written)
            copy.ClickBuffer = s.ClickBuffer; // formats 129-134 (not written)
            copy.BotNodeOccupied = s.BotNodeOccupied; // format 85 (not written)
            copy.TurretLeaverFootprint = s.TurretLeaverFootprint; // format 86 (not written)
            copy.BlasterBuff = s.BlasterBuff; // format 87 (not written)
            copy.TurretSeatSafe = s.TurretSeatSafe; // format 90 (not written)
            copy.TurretBotNav = s.TurretBotNav; // format 91 (not written)
            copy.PickupEquipRaise = s.PickupEquipRaise; // format 92 (not written)
            copy.PickupOneTaker = s.PickupOneTaker; // format 94 (not written)
            copy.ZeroSuitCrawl = s.ZeroSuitCrawl; // format 97 (not written)
            copy.CrateHealthPending = s.CrateHealthPending; // format 98 (not written)
            copy.EchoesTurretBots = s.EchoesTurretBots; // format 41 (not written)
            copy.RecolorPerSkin = s.RecolorPerSkin; // format 43 (not written)
            copy.NoBallJump = s.NoBallJump; // format 44 (not written)
            copy.LagCompFix = s.LagCompFix; // format 46 (not written)
            copy.DroneLaserNoPush = s.DroneLaserNoPush; // format 47 (not written)
            copy.DroneSwitchRule = s.DroneSwitchRule; // format 48 (not written)
            copy.DroneWaitsOnFoot = s.DroneWaitsOnFoot; // format 49 (not written)
            copy.DroneWaitsResetOnSpawn = s.DroneWaitsResetOnSpawn; // formats 99-100 (not written)
            copy.HitClaims = s.HitClaims; // format 50 (not written)
            copy.WallClingOnce = s.WallClingOnce; // format 51 (not written)
            copy.LighterBlaster = s.LighterBlaster; // format 51 (not written)
            copy.DroneBodySplash = s.DroneBodySplash; // format 52 (not written)
            copy.BodySplashOnce = s.BodySplashOnce; // format 53 (not written)
            copy.ClaimOneHit = s.ClaimOneHit; // format 53 (not written)
            copy.ClientPosition = s.ClientPosition; // format 54 (not written)
            copy.WallClingHold = s.WallClingHold; // format 56 (not written)
            copy.BlasterBoltCost = s.BlasterBoltCost; // format 56 (not written)
            copy.LighterBlaster2 = s.LighterBlaster2; // format 56 (not written)
            copy.BotDropOff = s.BotDropOff; // format 57 (not written)
            copy.BotSteadyAim = s.BotSteadyAim; // formats 57-58 (not written)
            copy.BotSwitchFirst = s.BotSwitchFirst; // format 57 (not written)
            copy.BotFireSight = s.BotFireSight; // format 57 (not written)
            copy.BotRoamLook = s.BotRoamLook; // format 57 (not written)
            copy.BotWallCling = s.BotWallCling; // format 58 (not written)
            copy.BotCrates = s.BotCrates; // format 58 (not written)
            copy.BotVanillaParity = s.BotVanillaParity; // format 61 (not written)
            copy.Abilities = s.Abilities; // after the Skins (format 22)
            copy.PirateBlaster = s.PirateBlaster; // after Abilities (format 23)
            copy.ExtraCharacters = s.ExtraCharacters; // (not recorded: the seats already have them stripped)
            // (ServedHost: read back from the seats by ReadSettings, as a file's is, so the recording and its playback agree)
            for (int i = 0; i < copy.Players.Count && i < s.Players.Count; i++)
            {
                copy.Players[i].Character = s.Players[i].Character; // after Breakables (format 6)
                copy.Players[i].Skin = s.Players[i].Skin; // after NetEvents (format 21)
                copy.Players[i].ColourPick = s.Players[i].ColourPick; // after BotEdgeHold (format 74)
            }
            return copy;
        }

        // format 6: one string per seat ("" = the hunter's own)
        private static void WriteCharacters(BinaryWriter w, MatchSettings s)
        {
            w.Write(s.Players.Count);
            foreach (MatchPlayer p in s.Players)
            {
                w.Write(p.Character ?? "");
            }
        }

        private static void ReadCharacters(BinaryReader r, MatchSettings s)
        {
            int count = r.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                string character = r.ReadString();
                if (i < s.Players.Count)
                {
                    s.Players[i].Character = character.Length == 0 ? null : character;
                }
            }
        }

        private static void WriteSettings(BinaryWriter w, MatchSettings s)
        {
            w.Write((int)s.Mode);
            w.Write(s.Arena);
            w.Write(s.LocalSeat);
            w.Write(s.IsClient);
            WriteOpt(w, s.PointGoal);
            WriteOpt(w, s.TimeLimitSeconds);
            WriteOpt(w, s.TimeGoalSeconds);
            WriteOpt(w, s.DamageLevel);
            WriteOpt(w, s.FriendlyFire);
            WriteOpt(w, s.OctolithReset);
            WriteOpt(w, s.RadarPlayers);
            WriteOpt(w, s.AffinityWeapons);
            w.Write(s.Players.Count);
            (int Team, int Recolor)[] teams = s.PackTeams();
            for (int i = 0; i < s.Players.Count; i++)
            {
                MatchPlayer p = s.Players[i];
                w.Write((int)p.Hunter);
                w.Write(teams[i].Recolor);
                w.Write(teams[i].Team);
                w.Write(p.Bot);
                w.Write(p.Remote);
                w.Write(p.BotLevel);
                w.Write(p.Nickname != null);
                if (p.Nickname != null)
                {
                    w.Write(p.Nickname);
                }
            }
        }

        private static MatchSettings ReadSettings(BinaryReader r)
        {
            var s = new MatchSettings
            {
                Mode = (GameMode)r.ReadInt32(),
                Arena = r.ReadString(),
                LocalSeat = r.ReadInt32(),
                IsClient = r.ReadBoolean(),
                PointGoal = r.ReadBoolean() ? r.ReadInt32() : null,
                TimeLimitSeconds = r.ReadBoolean() ? r.ReadSingle() : null,
                TimeGoalSeconds = r.ReadBoolean() ? r.ReadSingle() : null,
                DamageLevel = r.ReadBoolean() ? r.ReadInt32() : null,
                FriendlyFire = r.ReadBoolean() ? r.ReadBoolean() : null,
                OctolithReset = r.ReadBoolean() ? r.ReadBoolean() : null,
                RadarPlayers = r.ReadBoolean() ? r.ReadBoolean() : null,
                AffinityWeapons = r.ReadBoolean() ? r.ReadBoolean() : null
            };
            int players = r.ReadInt32();
            for (int i = 0; i < players; i++)
            {
                s.Players.Add(new MatchPlayer
                {
                    Hunter = (Hunter)r.ReadInt32(),
                    Recolor = r.ReadInt32(),
                    Team = r.ReadInt32(),
                    Bot = r.ReadBoolean(),
                    Remote = r.ReadBoolean(),
                    BotLevel = r.ReadInt32(),
                    Nickname = r.ReadBoolean() ? r.ReadString() : null
                });
            }
            s.UnpackTeams(); // (Capture's colours: no format of their own, an older file has none)
            // a served match host's (not written: a host's recording whose own seat is a remote player can only be one, since
            // MatchSettings.Validate refuses that seat otherwise; the served host keeps LocalSeat 0 = the first joiner)
            s.ServedHost = !s.IsClient && s.LocalSeat >= 0 && s.LocalSeat < s.Players.Count && s.Players[s.LocalSeat].Remote;
            return s;
        }

        private static void WriteOpt(BinaryWriter w, int? v) { w.Write(v.HasValue); if (v.HasValue) w.Write(v.Value); }
        private static void WriteOpt(BinaryWriter w, float? v) { w.Write(v.HasValue); if (v.HasValue) w.Write(v.Value); }
        private static void WriteOpt(BinaryWriter w, bool? v) { w.Write(v.HasValue); if (v.HasValue) w.Write(v.Value); }

        // (also the live feed's step layout, ReplayFeed.WriteStep / ReadStep, at FormatVersion)
        internal static void WriteInput(BinaryWriter w, in CampaignInput input, int format)
        {
            w.Write(input.Move.X);
            w.Write(input.Move.Y);
            w.Write(input.AimDelta.X);
            w.Write(input.AimDelta.Y);
            w.Write((int)input.Buttons);
            w.Write((sbyte)input.SelectWeapon);
            w.Write(input.WeaponWheel.X);
            w.Write(input.WeaponWheel.Y);
            w.Write(input.DialogButton is HostDialogButton b ? (sbyte)b : (sbyte)-1);
            w.Write(input.TouchDown); // format 26
            w.Write(input.TouchDx);
            w.Write(input.TouchDy);
            if (format >= 88)
            {
                w.Write(input.MovePush);
            }
            if (format >= 89)
            {
                w.Write(input.MoveDir);
            }
            if (format >= 96)
            {
                w.Write(input.TrueAim);
            }
        }

        internal static CampaignInput ReadInput(BinaryReader r, int format)
        {
            var input = new CampaignInput
            {
                Move = new System.Numerics.Vector2(r.ReadSingle(), r.ReadSingle()),
                AimDelta = new System.Numerics.Vector2(r.ReadSingle(), r.ReadSingle()),
                Buttons = (CampaignButtons)r.ReadInt32(),
                SelectWeapon = (BeamType)r.ReadSByte(),
                WeaponWheel = new System.Numerics.Vector2(r.ReadSingle(), r.ReadSingle())
            };
            sbyte dialog = r.ReadSByte();
            input.DialogButton = dialog < 0 ? null : (HostDialogButton)dialog;
            if (format >= 26)
            {
                input.TouchDown = r.ReadBoolean();
                input.TouchDx = r.ReadSByte();
                input.TouchDy = r.ReadSByte();
            }
            if (format >= 88)
            {
                input.MovePush = r.ReadByte();
            }
            if (format >= 89)
            {
                input.MoveDir = r.ReadByte();
            }
            if (format >= 96)
            {
                input.TrueAim = r.ReadUInt16();
            }
            return input;
        }

        private static uint[]? _crcTable;

        public static uint Crc32(ReadOnlySpan<byte> data)
        {
            uint[] table = _crcTable ??= Enumerable.Range(0, 256).Select(n =>
            {
                uint c = (uint)n;
                for (int k = 0; k < 8; k++)
                {
                    c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
                }
                return c;
            }).ToArray();
            uint crc = 0xFFFFFFFFu;
            foreach (byte b in data)
            {
                crc = table[(crc ^ b) & 0xFF] ^ (crc >> 8);
            }
            return ~crc;
        }
    }
    // a gameplay mod a match ran with (ReplayFile format 75): what playback needs to bring back the same mod
    // a file a match needs beyond the game's own; whoever uses it checks it (a custom arena: its hash and signature)
    public sealed record ReplayAttachment(string Name, byte[] Bytes);

    public sealed class ReplayMod
    {
        public string Id { get; set; } = "";
        public string Version { get; set; } = "";
        // sha256 of the mod's files (Mods/ModEntry.ComputeSha): playback refuses a changed mod
        public string Sha { get; set; } = "";
        // its settings' values as the match started
        public SortedDictionary<string, string> Settings { get; } = new(StringComparer.Ordinal);
        // its mod.save data as the match started (a JSON object)
        public string Data { get; set; } = "{}";
    }
}
