using System;
using MphRead;
using MphRead.Entities;
using MphRead.Formats;
using OpenTK.Mathematics;

namespace MphRecomp.Campaign
{
    [Flags]
    public enum CampaignButtons
    {
        None = 0,
        Shoot = 1 << 0,
        Jump = 1 << 1,
        Morph = 1 << 2,
        Boost = 1 << 3,
        AltAttack = 1 << 4, // morph ball bomb / hunter alt attack
        Zoom = 1 << 5,
        ScanVisor = 1 << 6,
        Scan = 1 << 7,
        NextWeapon = 1 << 8,
        PrevWeapon = 1 << 9,
        WeaponMenu = 1 << 10,
        AffinitySlot = 1 << 11, // the last special (non-Power/Missile) weapon
        // ZOOM STEP (owner 2026-10-17, MphRead PlayerEntity.HostZoomButtons): the option on (every step it is), and its zoom
        // in / zoom out buttons (fit the online input's 16 bits)
        ZoomIn = 1 << 12,
        ZoomOut = 1 << 13,
        ZoomStep = 1 << 14,
        // SPIDER BALL (owner 2026-11-06, docs/SPIDER_BALL.md; MphRead PlayerEntity.HostSpiderButton): held in alt form on an
        // Echoes spider track (the online input's last bit; replays from before never set it)
        Spider = 1 << 15,
        // ALT HOP (owner 2026-11-12, MphRead PlayerEntity.HostAltHopButton): the campaign's alt-form hop, its own button
        // (jump boosts Samus's ball). Campaign only: past the online input's 16 bits, and matches never hop
        AltHop = 1 << 16,
    }

    // One frame of player intent for the campaign sim. Movement is digital like the DS d-pad the game was built
    // around (a stick past the dead zone counts as a press); aim is a delta in the game's mouse units.
    public struct CampaignInput
    {
        public System.Numerics.Vector2 Move; // X = strafe (+right), Y = forward (+fwd)
        public System.Numerics.Vector2 AimDelta; // X = yaw, Y = pitch
        public CampaignButtons Buttons;
        public BeamType SelectWeapon; // held to pick a weapon directly; None = no change
        // stick direction for the weapon wheel while WeaponMenu is held (six 60-degree sectors, clockwise from up:
        // Volt Driver, Battlehammer, Imperialist, Judicator, Magmaul, Shock Coil)
        public System.Numerics.Vector2 WeaponWheel;
        // a dialog button to press this frame (OK / YES / NO / page arrows -- touch buttons on the DS); null = none.
        // Nullable on purpose: HostDialogButton.Okay is 0, so a plain field left unset tapped OK on every frame, which
        // closed the scan dialog of anything already in the logbook (its OK is live at once) the frame it opened
        public HostDialogButton? DialogButton;
        // T11: the stylus on the touch controls' touch area (MatchTouchOverlay.cs) and the whole DS touch-screen pixels it
        // moved since the last step: vanilla's touch roll, flick boost and double-tap jump (PlayerEntity PlayerTouch.cs)
        public bool TouchDown;
        public sbyte TouchDx, TouchDy;
        // how far the move stick is pushed (Input/StickCurve.cs): 0 = all the way, vanilla's digital press (keys, d-pad,
        // CLASSIC, bots, old replays); 1..15 = that many 16ths of the press, so a part tilt walks or rolls gentler.
        // Move then holds only the digital direction; full tilt stays exactly vanilla
        public byte MovePush;
        // the move stick's own direction (Input/StickCurve.cs MoveDir, owner 2026-11-08 "360 movement"): 0 = none, the
        // d-pad's bits in Move steer as vanilla (keys, d-pad, CLASSIC, old replays); 1..120 = its angle in 3-degree steps
        public byte MoveDir;
        // the third-person camera's true aim (MphRead PlayerHostAim.cs, owner 2026-11-13): 0 = none, vanilla's aim (first
        // person, held in, online, bots, old replays); else PlayerEntity.HostTrueAimCode(side, the app's camera distance)
        public ushort TrueAim;

        public const float MoveDeadZone = 0.35f;

        public static float PushScale(byte push) => push == 0 || push >= 16 ? 1 : push / 16f;
    }

    // Hosts MphRead's own adventure simulation (Scene + RoomEntity transitions + GameState/StorySave + all entity
    // logic) with no GL, audio or OpenTK input: Scene.Headless. The presentation layer (Android renderer, HUD)
    // reads the scene's entities; the sim never knows it is being drawn. One room change after another happens
    // inside the same scene, exactly as in MphRead (connector corridors, teleporters, movies' after-actions).
    // Saves stay with the host: MphRead runs with save slot 0 (never touches disk) on the StorySave given here.
    // partial: a multiplayer match starts through the same host (MphRecomp.Core/Multiplayer/MatchStart.cs)
    public sealed partial class CampaignHost : IDisposable
    {
        public Scene Scene { get; }
        public PlayerEntity Player => PlayerEntity.Main;
        public int RoomId => Scene.RoomId;
        public long Frame { get; private set; }
        // a prompt / scan result / item dialog is up and the game is paused on it (answer with DialogButton)
        public bool DialogPaused => GameState.DialogPause;
        public DialogType Dialog => Player.DialogType;
        public bool WeaponMenuOpen => Player.Flags1.TestFlag(PlayerFlags1.WeaponMenuOpen);
        // set when MphRead asks to close its window: entering the ship, game over quit, or the ending
        public bool Ended { get; private set; }

        private CampaignHost(Scene scene)
        {
            Scene = scene;
        }

        // Starts a campaign session in a story room (e.g. "UNIT2_LAND"). setupSave runs on the fresh or supplied
        // StorySave before the room loads (boss flags, weapons, visited rooms...) so it decides the entity layer.
        // collectDrawItems: a renderer will draw this session -- build MphRead's draw list every frame (see
        // Scene.CollectDrawItems); the viewport size drives the camera frustum and portal culling.
        // arriving: false for a landing room you're RETURNING to on foot (the ship menu's EXIT SHIP) -- no landing
        // movie, no landing camseq/forced-inactive-spawn skip (Cheats.SkipPlanetIntros, restored after the room
        // loads either way). Every session also disables the hatch's own takeoff movie (GameState.SkipShipTakeoffMovie):
        // a ship-menu LAUNCH SHIP action is expected to play that cutscene itself (see MoviePlayer.Open, used the same
        // standalone way the front end plays its own movies), never the hatch's YES by itself.
        // character: an app character on the hunter's rig (Characters.Trooper.Id with Hunter.Weavel = the Trooper, owner
        // 2026-10-28: his Wall Cling and Scout Drone, Weavel's own affinity weapon, no Pirate Blaster); null = the hunter itself.
        // holdSpawn: the main player stays unspawned until ReleaseSpawn (the cockpit view: vanilla spawns her, effect and
        // PLAYER_SPAWN, when she steps out of the ship, not when the room loads under the cockpit).
        public static CampaignHost Start(string roomName, StorySave? save = null, Action<StorySave>? setupSave = null,
            Hunter hunter = Hunter.Samus, bool collectDrawItems = false, int viewWidth = 256, int viewHeight = 192,
            bool arriving = true, bool holdSpawn = false, string? character = null, int recolor = 0)
        {
            Scene.Headless = true;
            PlayerEntity.HostNoLocalSeat = false; // (only a served match host has none: MatchStart)
            PlayerEntity.HostHoldMainSpawn = holdSpawn;
            PlayerEntity.HostBotTickPace = true; // hunter encounters' bots at vanilla's tick pace (a replay may have turned it off)
            PlayerEntity.HostBotDropOff = false; // vanilla bot steering at drop-down nodes (a match may have turned it on)
            PlayerEntity.HostBotSteadyAim = false;
            PlayerEntity.HostBotSwitchFirst = false;
            PlayerEntity.HostBotFireSight = false;
            PlayerEntity.HostBotRoamLook = false;
            PlayerEntity.HostBotWallCling = false;
            PlayerEntity.HostBotCrates = false;
            PlayerEntity.HostBotVanillaParity = true; // vanilla's own bot code (fixes MphRead's differences from the ROM)
            PlayerEntity.HostBotStuckFix = false;
            PlayerEntity.HostBotSwitchOrder = false;
            PlayerEntity.HostBotNodeFlat = false;
            PlayerEntity.HostBotStuckSight = false;
            PlayerEntity.HostBotBreakWalls = false;
            PlayerEntity.HostBotStuckVertical = false;
            PlayerEntity.HostBotLedgeLand = false;
            PlayerEntity.HostBotEdgeGuard = false;
            PlayerEntity.HostBotCrateNeed = false;
            PlayerEntity.HostBotItemWalled = false;
            PlayerEntity.HostBotItemShut = false;
            PlayerEntity.HostBotOutOfReach = false;
            PlayerEntity.HostBotUnderGiveUp = false;
            PlayerEntity.HostBotGrateItems = false;
            PlayerEntity.HostBotItemNoGain = false;
            PlayerEntity.HostBotHazardEscape = false;
            PlayerEntity.HostBotTunnelRoll = false;
            PlayerEntity.HostBotNodeOccupied = false;
            PlayerEntity.HostPickupEquipRaise = false; // (the game's pickup equip: a match's rule, MatchStart)
            PlayerEntity.HostClickBuffer = true; // (owner 12-20: mashing fires at the cap here too; a match sets its own, MatchStart)
            PlayerEntity.HostPickupOneTaker = false; // (the game's pickup check: a match's rule, MatchStart)
            PlayerEntity.HostBotEdgeJump = false;
            PlayerEntity.HostBotEdgePadJump = false;
            PlayerEntity.HostBotReleaseControls = true; // vanilla: one button set, nothing left held across a morph
            PlayerEntity.HostBotLiftGuard = false;
            PlayerEntity.HostBotUpLifts = false;
            PlayerEntity.HostBotArriveTick = false;
            PlayerEntity.HostBotEdgeHold = false;
            PlayerEntity.HostBotPadThrow = false;
            PlayerEntity.HostBotMovePlay = false;
            PlayerEntity.HostBotGoalReach = false;
            Scene.CollectDrawItems = collectDrawItems;
            // populates Music's internal seq/room tables; without it, the first room's Music.TryPlayRoomMusic (called
            // during scene setup below) throws on the still-null tables -- desktop callers get this from Renderer.cs,
            // which headless hosts never run. Safe before a host is registered: MusicPlayer.Load no-ops with no
            // playback device (and no Host set yet), same as it always has under Scene.Headless.
            MphRead.Music.Init();
            Menu.SaveSlot = 0;
            // MphRead's default hands out any weapon on its direct key (a desktop testing convenience)
            Cheats.FreeWeaponSelect = false;
            MphRead.Entities.PlayerEntity.MaxPlayers = MphRead.Entities.PlayerEntity.VanillaMaxPlayers; // (a match may have set 8: P8)
            CampaignHost? host = null;
            var scene = new Scene(new Vector2i(viewWidth, viewHeight), null!, null!, _ => { }, () =>
            {
                if (host != null)
                {
                    host.Ended = true;
                }
            });
            host = new CampaignHost(scene);
            if (save != null)
            {
                GameState.UseStorySave(save);
            }
            if (setupSave != null)
            {
                setupSave(GameState.StorySave);
                GameState.UpdateCleanSave(force: true);
            }
            // recolor: the file's colour as MPH's palette (CampaignSaveFile.Colour % 4; 4-7 add Second Hunt's sets on top,
            // MatchSkins). A room load carries it (RoomEntity.LoadRoom), and a hunter encounter of the same hunter in that
            // palette takes another (SceneSetup / EnemyPlacement)
            scene.AddPlayer(hunter, Math.Clamp(recolor, 0, 3));
            host._seatRules = true;
            host._hunter = hunter;
            host._character = character;
            host.ApplySeatRules();
            bool skipBefore = Cheats.SkipPlanetIntros;
            Cheats.SkipPlanetIntros = !arriving;
            scene.AddRoom(roomName, GameMode.SinglePlayer);
            scene.OnLoad();
            Cheats.SkipPlanetIntros = skipBefore;
            GameState.SkipShipTakeoffMovie = true;
            return host;
        }

        private bool _seatRules; // (Start only: matches and First Hunt set their own seats through this host)
        private Hunter _hunter;
        private string? _character;
        private PlayerEntity? _ruledSeat;

        // the campaign's per-seat rules. Run at the start and again whenever MphRead builds new seats: a room load that
        // isn't a resume (a teleporter to another room, a reload) resets the player table (RoomEntity.LoadRoom), and the
        // new seats came up without the alt hop, camera-relative alt moves or the Trooper's two (owner 2026-11-09:
        // "why does alt jump stop working when i go back in")
        private void ApplySeatRules()
        {
            // the seats are reused from a match: none of Second Hunt's extras in the adventure (hunter encounters' bots
            // included), then the Trooper's own two on the main player
            PlayerEntity.HostAnyShieldWall = false;
            PlayerEntity.HostSevenWeaponSlots = false;
            PlayerEntity.HostEightWeaponSlots = false;
            foreach (PlayerEntity seat in PlayerEntity.Players)
            {
                if (seat == null) continue;
                seat.HostShieldWall = seat.HostWallCling = seat.HostHoverWalk = seat.HostBallJump = seat.HostAltHop = seat.HostAltCamMove = false;
                seat.HostHyperBall = seat.HostHyperBallCorruption = seat.HostScoutDrone = seat.HostCrawl = seat.HostSoloUa = false;
                seat.HostWallClingJumpRule = seat.HostWallClingOnce = seat.HostWallClingHold = true;
                seat.HostDronePadArc = seat.HostDroneSwitchRule = seat.HostDroneWaitsOnFoot = seat.HostDroneWaitsResetOnSpawn = true;
                seat.HostDroneBodyHeadshots = seat.HostDroneBodySplash = true;
                seat.HostDarkSamusBody = false;
                seat.HostAffinityBeam = null;
                seat.HostPlainMissiles = false;
                seat.HostHealthPercent = 100;
                seat.HostMovePush = 1;
                seat.HostMoveAnalog = false;
            }
            if (_hunter == MphRecomp.Multiplayer.Characters.DarkSamus.Base
                && string.Equals(_character, MphRecomp.Multiplayer.Characters.DarkSamus.Id, StringComparison.OrdinalIgnoreCase))
            {
                PlayerEntity.Players[0].HostPlainMissiles = true;
                PlayerEntity.Players[0].HostDarkSamusBody = true;
                PlayerEntity.Players[0].HostHoverWalk = true; // she hovers: no footsteps, no walk bob, as in a match (PlayerHoverWalk.cs)
                // her Hyper Ball in place of bombs, on the enemies too (owner 2026-12-27, MphRead PlayerHyperBallStory.cs)
                PlayerEntity.Players[0].HostHyperBall = PlayerEntity.Players[0].HostHyperBallCorruption = true;
            }
            if (_hunter == MphRecomp.Multiplayer.Characters.Trooper.Base
                && string.Equals(_character, MphRecomp.Multiplayer.Characters.Trooper.Id, StringComparison.OrdinalIgnoreCase))
            {
                PlayerEntity me = PlayerEntity.Players[0];
                me.HostWallCling = true;
                me.HostScoutDrone = MphRecomp.Multiplayer.Characters.ScoutDroneOn;
            }
            // the alt forms' hop: the other hunters have no bombs for the bomb-jump ledges; Samus gets it too (owner 11-07).
            // SETTINGS > GAME > CAMPAIGN "alt form hop" turns it off, and the rooms get MphRead's jump pads back (owner 11-09)
            if (PlayerEntity.Players[0] is PlayerEntity main)
            {
                main.HostAltHop = SceneSetup.CampaignAltHop;
                main.HostAltCamMove = true; // strafe alt forms move relative to a room's fixed camera (PlayerAltCamMove.cs)
            }
            _ruledSeat = PlayerEntity.Players[0];
        }

        // the sound host this scene's steps played on (Dispose stops the scene's own sounds there)
        private MphRead.Sound.SfxInstanceBase? _sfxHost;

        public void Step(in CampaignInput input)
        {
            if (Ended)
            {
                return;
            }
            if (MphRead.Sound.Sfx.Instance is MphRead.Sound.SfxInstanceBase sfxHost)
            {
                _sfxHost = sfxHost;
            }
            if (_seatRules && !ReferenceEquals(PlayerEntity.Players[0], _ruledSeat))
            {
                ApplySeatRules();
            }
            // (ALT FORM HOP changed in the pause: the hop follows at once, the rooms' pads at the next room load)
            if (_seatRules && PlayerEntity.Players[0] is PlayerEntity hopSeat && hopSeat.HostAltHop != SceneSetup.CampaignAltHop)
            {
                hopSeat.HostAltHop = SceneSetup.CampaignAltHop;
            }
            // a served match host (docs/DEDICATED_SERVERS.md) has no player of its own: seat 0 is a remote player whose
            // relayed input SetRemoteInput already set, so this device's (empty) input mustn't overwrite it
            if (!PlayerEntity.HostNoLocalSeat)
            {
                ApplyLocalInput(input);
            }
            // the desktop window applies pending dialog/menu pauses right before each update frame
            GameState.ApplyPause();
            ApplyClaimedHits(); // an online host's hit claims it took (Multiplayer/MatchHitClaims.cs)
            ApplyClaimedPickups(); // a served host's pickup claims it took (Multiplayer/MatchPickupClaims.cs)
            ApplyRemoteShots(); // and the shots its guests' devices fired (Multiplayer/MatchShotEvents.cs)
            ApplyClientPositions(); // and its guests' own positions it took (Multiplayer/MatchClientPosition.cs)
            LagFrame(); // a match host's N4 lag compensation (Multiplayer/MatchRemote.cs)
            Scene.OnUpdateFrame();
            EnemyPlacement.Tick(Scene); // Hard Mode's buffs, waves and door gates (Campaign/EnemyPlacement.cs)
            PlayerEntity.HostBotDemoStep(); // dev bot demos + the exit-order readout (PlayerAiDemo.cs, Bots vanilla-parity)
            CarryWeapon();
            // Renderer.OnUpdateFrame only calls these `if (!Headless)` (they drive the desktop OpenAL/SoundFlow
            // pump, which doesn't exist here) -- but Music.UpdateMusic is also where a *queued* PlaySeq (PlayMusic,
            // TryPlayRoomMusic, PlayPausedMusic -- anything that fades the old track out first) actually loads the
            // next one; skipping it left every queued room-music change stuck forever after its own Stop(). Sfx.Update
            // drives GameSfxPlayer's free-sfx-script delays the same way. Both are no-ops with no host registered.
            MphRead.Sound.Sfx.Update(1 / 60f);
            MphRead.Music.UpdateMusic();
            Frame++;
        }

        // an alt form held into a direction that hasn't moved for half a second: where (logcat "[altstuck]", owner
        // 2026-11-08: Sylux stops on platform edges in the Ice Hive), at most every 2 s
        private int _altStuckFrames;
        private long _altStuckLogged = -999;

        private void LogAltStuck(System.Numerics.Vector2 move)
        {
            PlayerEntity p = Player;
            bool held = p.IsAltForm && !p.IsMorphing && move.Length() > CampaignInput.MoveDeadZone;
            _altStuckFrames = held && p.Speed.Xz.Length < 0.01f ? _altStuckFrames + 1 : 0;
            if (_altStuckFrames >= 30 && Frame - _altStuckLogged >= 120)
            {
                _altStuckLogged = Frame;
                Console.WriteLine($"[altstuck] {p.Hunter} pos {p.Position.X:0.00},{p.Position.Y:0.00},{p.Position.Z:0.00} speed {p.Speed.X:0.000},{p.Speed.Y:0.000},{p.Speed.Z:0.000} stick {move.X:0.00},{move.Y:0.00} facing {p.FacingVector.X:0.00},{p.FacingVector.Z:0.00}");
            }
        }

        // this device's own player: its buttons, aim, touch and dialog presses for the next frame
        private void ApplyLocalInput(in CampaignInput input)
        {
            PlayerControls c = Player.Controls;
            c.MoveUp.HostDown = input.Move.Y > CampaignInput.MoveDeadZone;
            c.MoveDown.HostDown = input.Move.Y < -CampaignInput.MoveDeadZone;
            c.MoveRight.HostDown = input.Move.X > CampaignInput.MoveDeadZone;
            c.MoveLeft.HostDown = input.Move.X < -CampaignInput.MoveDeadZone;
            MphRecomp.Input.StickCurve.ToPlayer(Player, input.MovePush, input.MoveDir); // a part push, any direction (PlayerStickPush.cs)
            LogAltStuck(input.Move);
            // the morph ball reads its own roll controls (MphRead binds them to the same keys as walking)
            c.RollUp.HostDown = c.MoveUp.HostDown;
            c.RollDown.HostDown = c.MoveDown.HostDown;
            c.RollRight.HostDown = c.MoveRight.HostDown;
            c.RolltLeft.HostDown = c.MoveLeft.HostDown;
            CampaignButtons b = input.Buttons;
            c.Shoot.HostDown = (b & CampaignButtons.Shoot) != 0;
            c.Jump.HostDown = (b & CampaignButtons.Jump) != 0;
            c.Morph.HostDown = (b & CampaignButtons.Morph) != 0;
            c.Boost.HostDown = (b & CampaignButtons.Boost) != 0;
            c.AltAttack.HostDown = (b & CampaignButtons.AltAttack) != 0;
            c.Zoom.HostDown = (b & CampaignButtons.Zoom) != 0;
            c.ScanVisor.HostDown = (b & CampaignButtons.ScanVisor) != 0;
            c.Scan.HostDown = (b & CampaignButtons.Scan) != 0;
            c.NextWeapon.HostDown = (b & CampaignButtons.NextWeapon) != 0;
            c.PrevWeapon.HostDown = (b & CampaignButtons.PrevWeapon) != 0;
            c.WeaponMenu.HostDown = (b & CampaignButtons.WeaponMenu) != 0;
            c.AffinitySlot.HostDown = (b & CampaignButtons.AffinitySlot) != 0;
            Player.HostZoomButtons((b & CampaignButtons.ZoomStep) != 0, (b & CampaignButtons.ZoomIn) != 0, (b & CampaignButtons.ZoomOut) != 0);
            Player.HostSpiderButton = (b & CampaignButtons.Spider) != 0;
            Player.HostAltHopButton = (b & CampaignButtons.AltHop) != 0;
            Player.HostTrueAimCam = input.TrueAim;
            c.PowerBeam.HostDown = input.SelectWeapon == BeamType.PowerBeam;
            c.VoltDriver.HostDown = input.SelectWeapon == BeamType.VoltDriver;
            c.Missile.HostDown = input.SelectWeapon == BeamType.Missile;
            c.Battlehammer.HostDown = input.SelectWeapon == BeamType.Battlehammer;
            c.Imperialist.HostDown = input.SelectWeapon == BeamType.Imperialist;
            c.Judicator.HostDown = input.SelectWeapon == BeamType.Judicator;
            c.Magmaul.HostDown = input.SelectWeapon == BeamType.Magmaul;
            c.ShockCoil.HostDown = input.SelectWeapon == BeamType.ShockCoil;
            c.OmegaCannon.HostDown = input.SelectWeapon == BeamType.OmegaCannon;
            c.PirateBlaster.HostDown = input.SelectWeapon == BeamType.PirateBlaster;
            c.HyperBeam.HostDown = input.SelectWeapon == BeamType.HyperBeam;
            // The cart's aim is fixed point and can't hold NaN/infinity; one such float here poisons the camera facing
            // for good (black screen) and, on the next step, the position (fall through the floor, every item in reach).
            PlayerEntity.HostAimX = float.IsFinite(input.AimDelta.X) ? input.AimDelta.X : 0;
            PlayerEntity.HostAimY = float.IsFinite(input.AimDelta.Y) ? input.AimDelta.Y : 0;
            if (!float.IsFinite(input.AimDelta.X) || !float.IsFinite(input.AimDelta.Y)) NoteBadAim(input.AimDelta);
            Player.HostTouchDown = input.TouchDown; // T11: the touch controls' stylus (PlayerTouch.cs)
            Player.HostTouchDx = input.TouchDx;
            Player.HostTouchDy = input.TouchDy;
            PlayerEntity.HostDialogPress = input.DialogButton ?? HostDialogButton.None;
            SetWheelPointer(input.WeaponWheel);
        }

        // Owner queue #8b (2026-10-03): the beam wasn't kept through a full room load -- a portal, a boss door whose
        // cutscene loads the room, a movie's room load. Each one makes a NEW main player (RoomEntity.LoadRoom), and
        // MphRead's spawn always equips the Power Beam; in vanilla you come out holding what you went in with. The new
        // player re-equips it once spawned (silently, as the spawn's own equip; only if it's still available with ammo).
        // Not after a death (the old player at 0 energy: game over / checkpoint) and not in a match.
        private PlayerEntity? _weaponPlayer;
        private BeamType _weaponHeld = BeamType.PowerBeam;
        private BeamType _weaponCarry = BeamType.None;
        // the last carry: the weapon taken through a full room load, what the new player spawned with, whether it got it
        // (Tools -campaignportal ... weapon=<beam>)
        public (BeamType Wanted, BeamType Spawned, bool Equipped)? LastWeaponCarry { get; private set; }

        private void CarryWeapon()
        {
            PlayerEntity p = Player;
            if (!GameState.SinglePlayer)
            {
                return;
            }
            if (!ReferenceEquals(p, _weaponPlayer))
            {
                _weaponCarry = _weaponPlayer != null && _weaponPlayer.Health > 0 ? _weaponHeld : BeamType.None;
                _weaponPlayer = p;
            }
            if (!p.LoadFlags.TestFlag(LoadFlags.Spawned) || p.Health <= 0)
            {
                return;
            }
            if (_weaponCarry != BeamType.None)
            {
                BeamType spawned = p.CurrentWeapon;
                bool ok = spawned == _weaponCarry || p.HostEquipWeapon(_weaponCarry);
                LastWeaponCarry = (_weaponCarry, spawned, ok);
                _weaponCarry = BeamType.None;
            }
            _weaponHeld = p.CurrentWeapon;
        }

        // The DS radial lives in the touch screen's top-right corner: six 15-degree sectors in the quarter below-left
        // of (224, 38), measured from straight down toward the left. A stick's full circle maps onto it -- sector
        // s of six 60-degree stick sectors becomes a pointer in the middle of the radial's sector s.
        private void SetWheelPointer(System.Numerics.Vector2 stick)
        {
            float ratioX = Scene.Size.X / 256f;
            float ratioY = Scene.Size.Y / 192f;
            float px = 224, py = 38; // neutral: on the anchor, which selects nothing
            if (stick.LengthSquared() > 0.25f)
            {
                int sector = WheelSector(stick);
                // seven or eight slots (the Pirate Blaster, the Hyper Beam: PlayerEntity.WeaponSlotCount): the quarter in
                // seven or eight
                float width = 90f / PlayerEntity.WeaponSlotCount;
                float q = (sector * width + width / 2) * MathF.PI / 180;
                px = 224 - 40 * DetMathF.Sin(q);
                py = 38 + 40 * DetMathF.Cos(q);
            }
            PlayerEntity.HostPointerX = px * ratioX;
            PlayerEntity.HostPointerY = py * ratioY;
        }

        // the weapon wheel's six 60-degree sectors of a stick direction, clockwise from straight up (0 = up, centred);
        // DetMathF: the same sector on every device (replays; MphRead/Utility/DetMath.cs)
        // With the Pirate Blaster on (PlayerEntity.WeaponSlotCount 7, owner 2026-10-09): seven ~51-degree sectors from
        // straight up (0 = just right of up: the Volt Driver ... 6 = just left of up: the blaster; the Judicator straight down)
        // With the Hyper Beam too (8, owner 2026-11-14 Ring A): eight 45-degree sectors, the Hyper Beam (7) straight up,
        // then Volt Driver (0) up-right ... the Judicator (3) straight down ... the blaster (6) up-left
        public static int WheelSector(System.Numerics.Vector2 stick)
        {
            float clockwiseFromUp = DetMathF.Atan2(stick.X, stick.Y) * 180 / MathF.PI;
            if (PlayerEntity.WeaponSlotCount == 8)
            {
                int s = Math.Min(7, (int)(((clockwiseFromUp + 360 + 22.5f) % 360) / 45));
                return s == 0 ? 7 : s - 1;
            }
            if (PlayerEntity.WeaponSlotCount == 7)
            {
                return Math.Min(6, (int)(((clockwiseFromUp + 360) % 360) * 7 / 360));
            }
            return (int)(((clockwiseFromUp + 390) % 360) / 60);
        }

        // the weapon in a sector: MphRead's weapon select slot i (PlayerHud: frame 1 for slot 0, i + 2 after; 6 = the blaster)
        public static BeamType WheelWeapon(int sector) => PlayerEntity.WeaponSlotBeam(sector);

        // a sector's middle as a full-lean stick direction (the weapon ring's remembered pick, WeaponRingInput)
        public static System.Numerics.Vector2 WheelDirection(int sector)
        {
            float a = PlayerEntity.RingSlotAngle(sector, PlayerEntity.WeaponSlotCount);
            return new System.Numerics.Vector2(DetMathF.Sin(a), DetMathF.Cos(a));
        }

        public DoorEntity? FindDoor(int entityId)
        {
            foreach (DoorEntity door in Scene.GetDoorEntities())
            {
                if (door.Id == entityId)
                {
                    return door;
                }
            }
            return null;
        }

        // test/debug placement (same call the game's in-room teleporters use)
        public void PlacePlayer(Vector3 position, Vector3 facing)
        {
            Player.Teleport(position, facing, Scene.GetNodeRefContaining(position));
        }

        // the held main player spawns on its next step (at the room's respawn point, as on any arrival)
        public void ReleaseSpawn()
        {
            PlayerEntity.HostHoldMainSpawn = false;
        }

        public void Dispose()
        {
            PlayerEntity.HostHoldMainSpawn = false;
            // the room's own sounds end with it (the game's scene end stops every sound). The App's mixer outlives the
            // scene and Sfx.ShutDown doesn't reach it, so a loop left playing carried on: Trace's crawl, muted under the
            // hatch prompt, came back in the gunship's cockpit view as its room's Sfx.Load cleared the mute (Discord
            // 12-01). Only this scene's sources: a background host's dispose can't cut a live game's sounds. Through the
            // mixer its steps played on: entering the ship, the scene's own cleanup already set Sfx.Instance to null
            try
            {
                if (_sfxHost != null)
                {
                    foreach (EntityBase entity in Scene.Entities)
                    {
                        entity.HostStopSounds(_sfxHost);
                    }
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[host] stop sounds on dispose: {ex.Message}");
            }
            Scene.DoCleanup();
        }

        private static int _badAimNotes;
        private static void NoteBadAim(System.Numerics.Vector2 aim)
        {
            if (_badAimNotes++ < 5) Console.WriteLine($"[aim] non-finite aim delta {aim} dropped");
        }
    }
}
