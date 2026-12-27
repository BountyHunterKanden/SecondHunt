using MphRead;
using MphRead.Entities;
using MphRecomp.Multiplayer;
using OpenTK.Mathematics;

namespace MphRecomp.Campaign
{
    // A multiplayer match runs on the same headless host as the campaign: MphRead's own match logic (GameState's
    // mode states, scoring, match end camera and fade), bot AI (PlayerAi) and HUD, stepped with the same
    // CampaignInput for the local seat. Everything that draws or plays a campaign session draws or plays a match.
    public sealed partial class CampaignHost
    {
        // The match this host is running (null for a campaign session).
        public MatchSettings? Match { get; private set; }

        public static CampaignHost StartMatch(MatchSettings settings, bool collectDrawItems = false,
            int viewWidth = 256, int viewHeight = 192)
        {
            // (9.3 S1: a custom map that came in during the lobby, not listed yet: its placeholder room first)
            if (MphRecomp.Arenas.Editor.MapShare.IsToken(settings.Arena) && MatchArenas.Find(settings.Arena) == null)
            {
                MphRecomp.Arenas.Editor.MapShare.Register(force: true);
            }
            settings.Validate();
            if (MatchSettings.IsFirstHuntArena(settings.Arena))
            {
                return StartFirstHuntMatch(settings, collectDrawItems, viewWidth, viewHeight); // recomp: First Hunt (FirstHuntStart.cs)
            }
            PlayerEntity.HostFirstHunt = false; // (a First Hunt game before: its values, before the players initialize)
            Scene.Headless = true;
            Scene.CollectDrawItems = collectDrawItems;
            MphRead.Music.Init(); // see Start: the arena's music setup needs the tables
            Menu.SaveSlot = 0;
            Cheats.FreeWeaponSelect = false;
            // same float results on every device (replays and LAN play across devices; MphRead/Utility/DetMath.cs)
            DetMathF.HostDeterministic = true;
            PlayerEntity.HostClaimOneHit = settings.ClaimOneHit ?? true;
            PlayerEntity.HostGuardianAltForm = true; // a Guardian seat morphs (Samus's ball, the game's own Guardian values; PlayerGuardian.cs)
            BeamProjectileEntity.HostBodySplashOnce = settings.BodySplashOnce ?? true;
            PlayerEntity.HostBotDropOff = settings.BotDropOff ?? true; // (bots over a drop-down node: PlayerAiDropOff.cs)
            PlayerEntity.HostBotSteadyAim = settings.BotSteadyAim ?? false; // (on: a bot's shake moves its view only, formats 57-58)
            PlayerEntity.HostBotSwitchFirst = settings.BotSwitchFirst ?? true; // (PlayerAi.cs Func214380C)
            PlayerEntity.HostBotFireSight = settings.BotFireSight ?? true; // (PlayerAiSight.cs)
            PlayerEntity.HostBotRoamLook = settings.BotRoamLook ?? true; // (PlayerAiRoamLook.cs)
            PlayerEntity.HostBotWallCling = settings.BotWallCling ?? true; // (PlayerAiWallCling.cs)
            PlayerEntity.HostBotCrates = settings.BotCrates ?? true; // (PlayerAiCrates.cs)
            PlayerEntity.HostBotVanillaParity = settings.BotVanillaParity ?? true; // (PlayerAi.cs)
            PlayerEntity.HostBotStuckFix = settings.BotStuckFix ?? true; // (PlayerAi.cs, PlayerAiUnstick.cs)
            PlayerEntity.HostBotSwitchOrder = settings.BotSwitchOrder ?? true; // (PlayerAi.cs UpdatePathWeights)
            PlayerEntity.HostBotNodeFlat = settings.BotNodeFlat ?? true; // (PlayerAi.cs Func2140584)
            PlayerEntity.HostBotStuckSight = settings.BotStuckSight ?? true; // (PlayerAiUnstick.cs SightPinned)
            PlayerEntity.HostBotBreakWalls = settings.BotBreakWalls ?? true; // (PlayerAiWalls.cs)
            PlayerEntity.HostBotStuckVertical = settings.BotStuckVertical ?? true; // (PlayerAiUnstick.cs BotUnstickTick)
            PlayerEntity.HostBotLedgeLand = settings.BotLedgeLand ?? true; // (PlayerAiUnstick.cs BotClimb)
            PlayerEntity.HostBotEdgeGuard = settings.BotEdgeGuard ?? true; // (PlayerAiEdgeJump.cs BotEdgeGuard)
            PlayerEntity.HostBotCrateNeed = settings.BotCrateNeed ?? true; // (PlayerAiCrates.cs CrateStep)
            PlayerEntity.HostBotItemWalled = settings.BotItemWalled ?? true; // (PlayerAiUnstick.cs BotItemSkipped)
            PlayerEntity.HostBotItemShut = settings.BotItemShut ?? Replay.ReplayFile.RoomOpensLater(settings); // (PlayerAiItemShut.cs; Mining Plaza only, as the replay file says)
            PlayerEntity.HostBotOutOfReach = settings.BotOutOfReach ?? true; // (PlayerAiUnstick.cs BotUnstick)
            PlayerEntity.HostBotUnderGiveUp = settings.BotUnderGiveUp ?? true; // (PlayerAiUnstick.cs BotUnstick)
            PlayerEntity.HostBotGrateItems = settings.BotGrateItems ?? true; // (PlayerAiUnstick.cs BotItemSkipped)
            PlayerEntity.HostBotItemNoGain = settings.BotItemNoGain ?? true; // (PlayerAiUnstick.cs BotItemTick)
            PlayerEntity.HostBotHazardEscape = settings.BotHazardEscape ?? true; // (PlayerAiHazard.cs)
            PlayerEntity.HostBotTunnelRoll = settings.BotTunnelRoll ?? true; // (PlayerAiTunnel.cs)
            MphRecomp.Arenas.MiningPlazaCrates.Blast = settings.CrateBlast ?? true; // (Main Quarry's exploding crate)
            MphRecomp.Arenas.MiningPlazaCrates.TallBlast = settings.TallCrateBlast ?? true; // (Main Quarry's tall crates)
            MphRecomp.Arenas.MainQuarryCrane.Magnet = settings.QuarryMagnet ?? true; // (Main Quarry's crane magnet + pad 3)
            MphRecomp.Arenas.MainQuarryCrane.Roof = settings.QuarryCraneTop ?? true; // (... and its top can't be stood on)
            MphRecomp.Arenas.Prime1Platform.Sink = settings.SinkPlatform ?? true; // (Monitor Station's sinking platform)
            MphRecomp.Arenas.Prime1Platform.Rise = settings.PlatformRise ?? true; // (... only while someone is on it)
            PlayerEntity.HostBotNodeOccupied = settings.BotNodeOccupied ?? true; // (PlayerAi.cs Nodes checks)
            MphRecomp.Arenas.EchoesTurret.LeaverFootprint = settings.TurretLeaverFootprint ?? true; // (EchoesTurret.cs LeaverOut)
            PlayerEntity.HostSeatSafe = settings.TurretSeatSafe ?? true; // (PlayerEntity.TakeDamage)
            PlayerEntity.HostTurretBotNav = settings.TurretBotNav ?? true; // (PlayerEchoesSeat TurretErrand, EchoesTurretBots.Go)
            PlayerEntity.HostPickupEquipRaise = settings.PickupEquipRaise ?? true; // (PlayerProcess.cs PickUpWeapon)
            PlayerEntity.HostClickBuffer = settings.ClickBuffer ?? true; // (PlayerParalyzer.cs ClickPendingShot)
            PlayerEntity.HostNoClingEntity = settings.PlacedWallNoCling ?? true ? e => e is MphRecomp.Arenas.PlacedWallEntity : null; // (PlayerWallCling.cs)
            PlayerEntity.HostPickupOneTaker = settings.PickupOneTaker ?? true; // (PlayerProcess.cs PickUpItems)
            MphRecomp.Arenas.MiningPlazaCrates.PendingHealth = settings.CrateHealthPending ?? true; // (MiningPlazaCrates.PickDrops; every build since 0.6.0-beta, owner passed it, Beta 6 walk 5)
            PlayerEntity.HostBotEdgeJump = settings.BotEdgeJump ?? true; // (PlayerAiEdgeJump.cs)
            PlayerEntity.HostBotEdgePadJump = settings.BotEdgePadJump ?? true;
            PlayerEntity.HostBotReleaseControls = settings.BotReleaseControls ?? true; // (PlayerAi.cs ProcessInput)
            PlayerEntity.HostBotLiftGuard = settings.BotLiftGuard ?? true; // (PlayerAiEdgeJump.cs LiftGuardBlocks)
            PlayerEntity.HostBotUpLifts = settings.BotUpLifts ?? true; // (PlayerAiEdgeJump.cs IsLift)
            PlayerEntity.HostBotArriveTick = settings.BotArriveTick ?? true; // (PlayerAi.cs Func2140584)
            PlayerEntity.HostBotEdgeHold = settings.BotEdgeHold ?? true; // (PlayerAiEdgeJump.cs EdgeHold)
            PlayerEntity.HostBotPadThrow = settings.BotPadThrow ?? true; // (PlayerAiPadThrow.cs PadThrowGuard)
            PlayerEntity.HostBotMovePlay = settings.BotMovePlay ?? false; // (PlayerAiMovePlay.cs; its table: EchoesMovement.Extra) off unless asked: no measured gain yet (12-03), the owner's call
            PlayerEntity.HostBotGoalReach = settings.BotGoalReach ?? false; // (PlayerAiGoalReach.cs; imported arenas only) off unless asked (owner 12-06 "Off for now"): it clears no-route goals but three arenas' idle flags rose (docs/BOT_MATCH_BEHAVIOUR_PLAN.md Phase 3 step 1)
            PlayerEntity.HostHitClaims = settings.HitClaims ?? true; // (only a host's remote seats keep shots: Net/HitClaims.cs)
            bool lighterBlaster = settings.LighterBlaster ?? true; // (the blaster's bolt damage: PirateBlaster.cs)
            bool blasterBuff = settings.BlasterBuff ?? true; // (10 / 14 again and 4 UA a bolt, 2026-11-07)
            bool lighterBlaster2 = (settings.LighterBlaster2 ?? true) && !blasterBuff; // (9 / 13 instead of 10 / 14, 2026-10-20)
            PirateBlaster.HostBlasterBuff = blasterBuff;
            PirateBlaster.HostBoltDamage = !lighterBlaster ? 0 : lighterBlaster2 ? PirateBlaster.LighterBolt2 : PirateBlaster.LighterBolt;
            PirateBlaster.HostBoltHeadshot = !lighterBlaster ? 0
                : lighterBlaster2 ? PirateBlaster.LighterHeadshot2 : PirateBlaster.LighterHeadshot;
            PirateBlaster.HostBoltCost = settings.BlasterBoltCost ?? true; // (each bolt pays a shot of UA: PirateBlaster.cs)
            PlayerEntity.HostDroneLaserNoPush = settings.DroneLaserNoPush ?? true; // (no push from the drone's laser: MatchSettings)
            PlayerEntity.HostLagFix = settings.LagCompFix ?? true; // (an online host's lag compensation, 2026-10-19: MatchSettings)
            PlayerEntity.ResetSeatPings(); // (a network match's driver fills them: Net/SeatPings.cs; none in a local match or replay)
            // the game's 4 seats, or 8 for a match of 5-8 (P8, MphRead PlayerSlots.cs): set before the scene makes the players
            PlayerEntity.MaxPlayers = PlayerEntity.MaxPlayersFor(settings.Players.Count);
            CampaignHost? host = null;
            long loadStart = System.Diagnostics.Stopwatch.GetTimestamp(); // (MatchLoadTimes)
            var scene = new Scene(new Vector2i(viewWidth, viewHeight), null!, null!, _ => { }, () =>
            {
                if (host != null)
                {
                    host.Ended = true;
                }
            });
            host = new CampaignHost(scene) { Match = settings };
            double sceneMs = System.Diagnostics.Stopwatch.GetElapsedTime(loadStart).TotalMilliseconds;
            // the DEATH look (owner 2026-11-07, Anim/DeathCollapse.cs): First Hunt's collapse added to this scene's fresh
            // hunter models, this device's look only (the clip a death plays isn't sent or recorded)
            PlayerEntity.HostDeathCollapse = MphRecomp.Anim.DeathCollapse.Root is string fhRoot
                && !MatchSettings.IsFirstHuntArena(settings.Arena) && MphRecomp.Anim.DeathCollapse.Prepare(fhRoot);
            // (the ragdoll is DEATH's RAGDOLL alone, no First Hunt import: PlayerRagdoll.cs)
            PlayerEntity.HostRagdoll = MphRecomp.Anim.DeathCollapse.Ragdoll && !MatchSettings.IsFirstHuntArena(settings.Arena);
            PlayerEntity.MainPlayerIndex = settings.LocalSeat;
            PlayerEntity.NetClient = settings.IsClient;
            PlayerEntity.NetRagdollRest = false; // (a network match's host sets it: MatchNetDriver)
            PlayerEntity.HostNoLocalSeat = settings.ServedHost && !settings.IsClient; // (a served match host: docs/DEDICATED_SERVERS.md)
            int[]? teams = MatchSettings.IsTeamMode(settings.Mode) ? settings.TeamAssignment() : null;
            CaptureTeams.Set(settings.Mode == GameMode.Capture ? teams : null); // (its bases' colours, before the room loads)
            settings.AssignRecolors(); // (the same hunter twice: palettes 0-3; every device and replay works it out the same)
            // the Trooper's Wall Cling + Scout Drone (Characters.cs, MphRead PlayerWallCling.cs / PlayerScoutDrone.cs; the
            // parked Shield Wall, PlayerShield.cs, only in its test): local matches and replays for now
            bool abilities = Characters.AbilitiesFor(settings);
            PlayerEntity.HostAnyShieldWall = false;
            PlayerEntity.HostSevenWeaponSlots = settings.PirateBlaster != false; // the weapon ring's 7th slot (the Pirate Blaster)
            // ... and its 8th, the Hyper Beam (a pickup for everyone where it's on: Characters.HyperBeamOn)
            PlayerEntity.HostEightWeaponSlots = PlayerEntity.HostSevenWeaponSlots && Characters.HyperBeamOn(settings);
            System.Array.Clear(GameState.HiddenNames);
            for (int i = 0; i < settings.Players.Count; i++)
            {
                MatchPlayer seat = settings.Players[i];
                scene.AddPlayer(seat.Hunter, seat.Recolor, teams?[i] ?? -1);
                // AddPlayer makes every seat after the first a bot; the seat list decides (bot, remote human or local)
                PlayerEntity player = PlayerEntity.Players[i];
                player.HostShieldWall = abilities && Characters.HasShieldWall(seat);
                player.HostWallCling = abilities && Characters.HasWallCling(seat);
                player.HostWallClingJumpRule = settings.WallClingJumpRule ?? true;
                player.HostWallClingOnce = settings.WallClingOnce ?? true;
                player.HostWallClingHold = settings.WallClingHold ?? true;
                player.HostDronePadArc = settings.DronePadArc ?? true;
                player.HostDroneSwitchRule = settings.DroneSwitchRule ?? true;
                player.HostDroneWaitsOnFoot = settings.DroneWaitsOnFoot ?? true;
                player.HostDroneWaitsResetOnSpawn = settings.DroneWaitsResetOnSpawn ?? true;
                player.ResetHitClaims(); // (its shots numbered from 1: Net/HitClaims.cs)
                player.HostDroneBodyHeadshots = settings.DroneBodyHeadshots ?? true;
                player.HostDroneBodySplash = settings.DroneBodySplash ?? true;
                player.HostContinuousHeadshots = settings.ContinuousHeadshots ?? true;
                player.HostShockCoilGrace = settings.ShockCoilGrace ?? true;
                player.HostVanillaHoming = settings.VanillaHoming ?? true;
                player.HostVanillaZoom = settings.VanillaZoom ?? true;
                player.HostHoverWalk = Characters.IsDarkSamus(seat) && (settings.HoverWalk ?? true);
                // her Hyper Ball, in place of bombs (public builds too since 0.7.0), and the ball hop of old replays
                bool hyperBall = Characters.IsDarkSamus(seat) && Characters.HyperBallOn(settings);
                player.HostBallJump = hyperBall && settings.NoBallJump == false; // hop removed (owner 10-18); old replays keep it
                player.HostHyperBall = hyperBall;
                player.HostAltHop = false; // (the campaign's alt-form hop only: PlayerAltHop.cs)
                player.HostHyperBallCorruption = hyperBall && (settings.HyperBallCorruption ?? true);
                player.HostSoloUa = settings.Solo; // the dev solo run: full UA for her Hyper Ball (no pickups to grab first)
                player.HostPirateBlasterKey = settings.PirateBlasterKey ?? true;
                player.HostHyperBeamPool = settings.HyperBeamPool ?? true;
                player.HostPlainMissiles = Characters.IsDarkSamus(seat) && (settings.DarkSamusPlainMissiles ?? true);
                player.HostDarkSamusBody = Characters.IsDarkSamus(seat);
                player.HostTeamHitsIgnored = settings.TeamHitsIgnored ?? true; // friendly fire off: no hit at all (old replays: vanilla's)
                player.HostScoutDrone = abilities && Characters.HasScoutDrone(seat);
                player.HostCrawl = abilities && Characters.CrawlFor(settings, seat); // Brawl Zero Suit's army crawl
                player.HostAffinityBeam = Characters.AffinityBeamFor(settings, seat); // recomp: the Trooper's Pirate Blaster
                player.HostHealthPercent = Characters.HealthPercentFor(settings, seat); // Zero Suit: 90 (no armour)
                PlayerEntity.HostAnyShieldWall |= player.HostShieldWall;
                player.IsBot = seat.Bot;
                player.HostRemote = seat.Remote;
                if (seat.Remote)
                {
                    // the game's own network flags: a seat that WAS connected and no longer is drops out of the match
                    player.LoadFlags |= LoadFlags.Connected | LoadFlags.WasConnected;
                }
                player.BotLevel = seat.Bot ? System.Math.Clamp(seat.BotLevel, 0, 2) : 0;
                // (a nameless bot: its character's name for TROOPER / DARK SAMUS, D7, LookAlikes.cs)
                string? character = LookAlikes.On ? LookAlikes.CharacterName(seat) : null;
                GameState.Nicknames[i] = seat.Nickname ?? (seat.Bot ? character ?? seat.Hunter.ToString() : $"Player{i + 1}");
                // the scoreboard's rank stars (PlayerHud / PlayerScoreboard8 draw GameState.Stars): each seat's Hunter License
                // level as the lobby carried it (0-4); a bot or an unknown level shows the first (rank audit, 2026-12-03:
                // nothing set it before, so every player showed one star)
                GameState.Stars[i] = seat.Bot ? 0 : System.Math.Clamp(seat.RankLevel, 0, 4);
                // STREAMING (SHOW NAME off): this device's own seat, never a name match (a replay sets its own: MatchReplay)
                GameState.HiddenNames[i] = i == settings.LocalSeat && !seat.Bot && !(settings.ServedHost && !settings.IsClient);
            }
            // Echoes arenas' weapon crates join the room's entities as it loads (off in LAN matches and old replays)
            MphRecomp.Arenas.EchoesCrates.Enabled = MphRecomp.Arenas.EchoesCrates.For(settings);
            MphRecomp.Arenas.EchoesCrates.Blaster = (settings.CrateBlaster ?? true) && (settings.PirateBlaster ?? true);
            MphRecomp.Arenas.EchoesCrates.Hyper = (settings.HyperBeamPool ?? true) && (settings.PirateBlaster ?? true) && Characters.HyperBeamOn(settings);
            MphRecomp.Arenas.EchoesBreakables.Enabled = MphRecomp.Arenas.EchoesBreakables.For(settings);
            MphRecomp.Arenas.EchoesBreakables.Mirror = settings.IsClient; // (a client follows the host's, Net/NetWorld.cs)
            // and Shooting Gallery's turret (old replays: off; a client follows the host's, Net/NetWorld.cs)
            MphRecomp.Arenas.EchoesTurret.Enabled = MphRecomp.Arenas.EchoesTurret.For(settings);
            MphRecomp.Arenas.EchoesTurret.Mirror = settings.IsClient;
            MphRecomp.Arenas.EchoesTurretBots.On = settings.EchoesTurretBots ?? true;   // (old replays: off)
            // and Echoes movement there (double jump, water, Gravity Boost, spider ball; old replays: off)
            MphRecomp.Arenas.EchoesMovement.Enabled = MphRecomp.Arenas.EchoesMovement.For(settings);
            MphRecomp.Arenas.EchoesMovement.LedgeJump = settings.EchoesLedgeJump ?? true;
            MphRecomp.Arenas.EchoesMovement.PadNoFall = settings.EchoesPadNoFall ?? true;
            MphRecomp.Arenas.EchoesMovement.BotMoves = settings.EchoesBotMoves ?? true;   // T7
            PlayerEntity.HostBotTickPace = settings.BotTickPace ?? true;   // bots at vanilla's tick pace (old replays: off)
            // and UA pickups there (old replays: none)
            MphRecomp.Arenas.EchoesAmmo.Enabled = MphRecomp.Arenas.EchoesAmmo.For(settings);
            // and the owner's baked pickup placements in any arena, with EXTRA PICKUPS (old replays: none)
            MphRecomp.Arenas.PlacedPickups.Setup(settings);
            string room = settings.Arena;
            room = MphRecomp.Arenas.Editor.MapShare.Prepare(room, System.Linq.Enumerable.Any(settings.Players, p => p.Bot));
            double setupMs = System.Diagnostics.Stopwatch.GetElapsedTime(loadStart).TotalMilliseconds;
            scene.AddRoom(room, settings.Mode, settings.Players.Count);
            double roomMs = System.Diagnostics.Stopwatch.GetElapsedTime(loadStart).TotalMilliseconds;
            MphRecomp.Arenas.PlacedPickups.ResolveNodes(scene);
            // AddRoom's GameState.Setup applied the mode's defaults; the match's own rules go on top
            if (settings.PointGoal is int points) GameState.PointGoal = points;
            if (settings.TimeLimitSeconds is float time) GameState.MatchTime = time;
            if (settings.TimeGoalSeconds is float goal) GameState.TimeGoal = goal;
            if (settings.DamageLevel is int damage) GameState.DamageLevel = System.Math.Clamp(damage, 0, 2);
            if (settings.FriendlyFire is bool ff) GameState.FriendlyFire = ff;
            if (settings.OctolithReset is bool reset) GameState.OctolithReset = reset;
            if (settings.RadarPlayers is bool radar) GameState.RadarPlayers = radar;
            if (settings.AffinityWeapons is bool affinity) GameState.AffinityWeapons = affinity;
            MphRecomp.Mods.LiveMods.MatchSetup(); // gameplay mods' mode.setup (offline only: no gameplay mods run online)
            scene.OnLoad();
            double totalMs = System.Diagnostics.Stopwatch.GetElapsedTime(loadStart).TotalMilliseconds;
            MatchLoadTimes = $"scene {sceneMs:0} ms, players {setupMs - sceneMs:0} ms, room {roomMs - setupMs:0} ms"
                + $" (hunters {SceneSetup.HostHunterResourceMs:0} ms), onload {totalMs - roomMs:0} ms, total {totalMs:0} ms";
            return host;
        }

        // where the last StartMatch's time went (2026-11-21, faster match loading): logged by the App with its
        // "MPHCampaign started" line and printed by MphRead.Tools -matchloadtime
        public static string MatchLoadTimes = "";
    }
}
