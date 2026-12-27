using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Serialization;
using MphRead.Entities;
using MphRead.Formats;
using MphRead.Sound;
using MphRead.Text;

namespace MphRead
{
    public enum MatchState
    {
        InProgress = 0,
        GameOver = 1,
        Ending = 2,
        Disconnected = 3
    }

    public enum TransitionState
    {
        None = 0,
        Start = 1,
        Process = 2,
        End = 3
    }

    public enum EscapeState
    {
        None = 0,
        Event = 1,
        Escape = 2
    }

    public static class GameState
    {
        public static GameMode Mode { get; set; } = GameMode.SinglePlayer;
        public static bool SinglePlayer => Mode == GameMode.SinglePlayer;
        public static bool Multiplayer => Mode != GameMode.SinglePlayer;
        public static bool IsOctolithMode => Mode == GameMode.Capture || Mode == GameMode.Bounty || Mode == GameMode.BountyTeams;
        public static bool MenuPause { get; private set; }
        public static bool DialogPause { get; private set; }
        public static MatchState MatchState { get; set; } = MatchState.InProgress;
        public static TransitionState TransitionState { get; set; } = TransitionState.None;
        public static bool InRoomTransition => TransitionState != TransitionState.None;
        public static EscapeState EscapeState { get; set; } = EscapeState.None;
        public static float EscapeTimer { get; set; } = -1;
        // the ship hatch was opened while an escape timer ran (an embedder's ship menu reads and clears it)
        public static bool BoardedDuringEscape { get; set; }
        // A headless embedder's own ship-on-ground menu (MphRecomp.Core/Campaign/ShipMenu.cs) owns the takeoff
        // cutscene itself (LAUNCH SHIP, played standalone): the hatch's YES should never also play one. Not a
        // user-facing cheat (unlike Cheats.SkipPlanetIntros, below) -- desktop MphRead never sets this.
        public static bool SkipShipTakeoffMovie { get; set; }
        public static bool EscapePaused { get; set; }
        public static int[] EncounterState { get; } = new int[PlayerEntity.SlotCapacity];
        public static bool[] CompletedRandomEncounterRooms { get; } = new bool[66]; // only for the no repeat encounters feature
        public static int TransitionRoomId { get; set; } = -1;
        public static bool TransitionAltForm { get; set; }
        public static int ActivePlayers { get; set; } = 0;
        public static string[] Nicknames { get; } = new string[PlayerEntity.SlotCapacity] { "Player1", "Player2", "Player3", "Player4", "Player5", "Player6", "Player7", "Player8" };
        // recomp STREAMING (SHOW NAME off, owner 10-28): the HUD draws this device's own seats as HUNTER. HideLocalName
        // follows the setting (MphRecomp.Config.StreamerPrivacy), HiddenNames marks the seats whose name is this device's
        // (set at match start); the names themselves stay real for the results, replays and the network.
        public static bool HideLocalName { get; set; }
        public static bool[] HiddenNames { get; } = new bool[PlayerEntity.SlotCapacity];
        public static string ShownNickname(int slot) => HideLocalName && HiddenNames[slot] ? "HUNTER" : Nicknames[slot];
        public static int[] Stars { get; } = new int[PlayerEntity.SlotCapacity];
        public static int[] Standings { get; } = new int[PlayerEntity.SlotCapacity];
        public static int[] TeamStandings { get; } = new int[PlayerEntity.SlotCapacity];
        public static int[] ResultSlots { get; } = new int[PlayerEntity.SlotCapacity]; // ordered by team rank, then by player rank
        public static int PrimeHunter { get; set; } = -1;

        public static bool Teams { get; set; } = false;
        // recomp: up to four teams (SecondHunt issue 18, owner 2026-12-03 "4 teams of 2"; any split, "I want all kind of
        // unbalanced teams allowed"). Vanilla has two (orange 0, green 1); 2 = blue, 3 = purple. With two teams every
        // loop below over MaxTeams does what vanilla's two-team code did (the extra teams are empty).
        public const int MaxTeams = 4;
        public static bool FriendlyFire { get; set; } = false;
        public static int PointGoal { get; set; } = 0; // also used for starting extra lives

        // P8 (owner 2026-10-10): survival's spare lives are one pool per team (TeamDeaths). With 5-8 seats in team play the
        // pool scales with the team's size so each player has what a 2v2 player has: (PointGoal + 1) deaths per two players,
        // never fewer than vanilla's. 1-4 seats: PointGoal, as the game.
        public static int TeamLives(int team)
        {
            if (PlayerEntity.MaxPlayers <= PlayerEntity.VanillaMaxPlayers || !Teams)
            {
                return PointGoal;
            }
            int size = 0;
            for (int i = 0; i < PlayerEntity.MaxPlayers; i++)
            {
                PlayerEntity player = PlayerEntity.Players[i];
                if (player.LoadFlags.TestFlag(LoadFlags.Active) && player.TeamIndex == team)
                {
                    size++;
                }
            }
            return Math.Max(PointGoal, ((PointGoal + 1) * size + 1) / 2 - 1);
        }
        public static float TimeGoal { get; set; } = 0; // also used for starting extra lives
        public static int DamageLevel { get; set; } = 1;
        public static bool OctolithReset { get; set; } = false;
        public static bool RadarPlayers { get; set; } = false;
        public static bool AffinityWeapons { get; set; } = false;

        public static float MatchTime { get; set; } = -1;
        public static bool ForceEndGame { get; set; } = false;

        public static int[] Points { get; } = new int[PlayerEntity.SlotCapacity];
        public static int[] TeamPoints { get; } = new int[PlayerEntity.SlotCapacity];
        public static int[] Kills { get; } = new int[PlayerEntity.SlotCapacity];
        public static int[] TeamKills { get; } = new int[PlayerEntity.SlotCapacity];
        public static int[] Deaths { get; } = new int[PlayerEntity.SlotCapacity];
        public static int[] TeamDeaths { get; } = new int[PlayerEntity.SlotCapacity];
        public static float[] Time { get; } = new float[PlayerEntity.SlotCapacity]; // used for prime hunter time, player survival time
        public static float[] TeamTime { get; } = new float[PlayerEntity.SlotCapacity]; // used for defense time, max team survival time
        public static int[] BeamDamageMax { get; } = new int[PlayerEntity.SlotCapacity];
        public static int[] BeamDamageDealt { get; } = new int[PlayerEntity.SlotCapacity];
        public static int[] DamageCount { get; } = new int[PlayerEntity.SlotCapacity];
        public static int[] AltDamageCount { get; } = new int[PlayerEntity.SlotCapacity];
        public static int[] KillStreak { get; } = new int[PlayerEntity.SlotCapacity];
        public static int[] Suicides { get; } = new int[PlayerEntity.SlotCapacity];
        public static int[] FriendlyKills { get; } = new int[PlayerEntity.SlotCapacity];
        public static int[] HeadshotKills { get; } = new int[PlayerEntity.SlotCapacity];
        public static int[,] BeamKills { get; } = new int[PlayerEntity.SlotCapacity, 9];
        // recomp (Gaming Hub stats): kills with the beams past the vanilla 9 (Pirate Blaster, Hyper Beam, Paralyzer...),
        // indexed by BeamType; the longest run of kills this match; the seconds the match ran
        public static int[,] ExtraBeamKills { get; } = new int[PlayerEntity.SlotCapacity, ExtraBeamSlots];
        public const int ExtraBeamSlots = 16;
        public static int[] BestKillStreak { get; } = new int[PlayerEntity.SlotCapacity];
        // recomp (Gaming Hub stats): shots fired this match (each shot that spawned, where vanilla has its license todo)
        public static int[] ShotsFired { get; } = new int[PlayerEntity.SlotCapacity];
        public static float MatchSeconds { get; set; }

        public static int[] OctolithScores { get; } = new int[PlayerEntity.SlotCapacity]; // field260 in-game
        public static int[] OctolithDrops { get; } = new int[PlayerEntity.SlotCapacity]; // field268 in-game
        public static int[] OctolithStops { get; } = new int[PlayerEntity.SlotCapacity]; // field270 in-game

        public static int[] NodesCaptured { get; } = new int[PlayerEntity.SlotCapacity]; // field260 in-game
        public static int[] NodesLost { get; } = new int[PlayerEntity.SlotCapacity]; // field268 in-game

        public static int[] KillsAsPrime { get; } = new int[PlayerEntity.SlotCapacity]; // field260 in-game
        public static int[] PrimesKilled { get; } = new int[PlayerEntity.SlotCapacity]; // field268 in-game

        public static Action<Scene> ModeState { get; private set; } = ModeStateAdventure;
        // host hook (Second Hunt's gameplay mods, mode.tick): when set, runs each frame in place of ModeState, which it may
        // still call for the mode's own rules
        public static Action<Scene>? HostModeTick { get; set; }
        private static bool _pausingDialog = false;
        private static bool _unpausingDialog = false;
        private static bool _pausingMenu = false;
        private static bool _unpausingMenu = false;

        public static void PauseMenu()
        {
            _pausingMenu = true;
        }

        public static void UnpauseMenu()
        {
            _unpausingMenu = true;
        }

        public static void PauseDialog()
        {
            _pausingDialog = true;
        }

        public static void UnpauseDialog()
        {
            _unpausingDialog = true;
        }

        public static void ApplyPause()
        {
            if (CameraSequence.Current?.Flags.TestFlag(CamSeqFlags.BlockInput) == true)
            {
                return;
            }
            if (_pausingDialog)
            {
                DialogPause = true;
            }
            if (_unpausingDialog)
            {
                DialogPause = false;
            }
            if (_pausingMenu)
            {
                MenuPause = true;
            }
            if (_unpausingMenu)
            {
                MenuPause = false;
            }
            _pausingDialog = false;
            _unpausingDialog = false;
            _pausingMenu = false;
            _unpausingMenu = false;
        }

        public static void Setup(Scene scene)
        {
            if (Mode == GameMode.BattleTeams || Mode == GameMode.SurvivalTeams || Mode == GameMode.Capture
                || Mode == GameMode.BountyTeams || Mode == GameMode.NodesTeams || Mode == GameMode.DefenderTeams)
            {
                Teams = true;
                for (int i = 0; i < PlayerEntity.MaxPlayers; i++)
                {
                    PlayerEntity player = PlayerEntity.Players[i];
                    if (player.LoadFlags.TestFlag(LoadFlags.Active))
                    {
                        player.Team = player.TeamIndex switch { 0 => Team.Orange, 2 => Team.Blue, 3 => Team.Purple, _ => Team.Green };
                        // todo: allow other colors (and I guess disable the emission then too)
                        // recomp: the 3rd/4th team keep an MPH team palette for anything not drawn by the host (its own
                        // colours are drawing only: MphRecomp LookAlikes / HunterColours): blue on green's, purple on orange's
                        player.Recolor = player.TeamIndex is 0 or 3 ? 4 : 5;
                    }
                }
            }
            ModeState = ModeStateAdventure;
            if (Mode == GameMode.Battle || Mode == GameMode.BattleTeams)
            {
                PointGoal = 7;
                MatchTime = 7 * 60;
                ModeState = ModeStateBattle;
            }
            else if (Mode == GameMode.Survival || Mode == GameMode.SurvivalTeams)
            {
                PointGoal = 2; // spare lives
                MatchTime = 15 * 60;
                ModeState = ModeStateSurvival;
            }
            else if (Mode == GameMode.Bounty || Mode == GameMode.BountyTeams)
            {
                PointGoal = 3;
                MatchTime = 15 * 60;
                ModeState = ModeStateBounty;
            }
            else if (Mode == GameMode.Capture)
            {
                PointGoal = 5;
                MatchTime = 15 * 60;
                ModeState = ModeStateCapture;
            }
            else if (Mode == GameMode.Defender || Mode == GameMode.DefenderTeams)
            {
                TimeGoal = 1.5f * 60;
                MatchTime = 15 * 60;
                ModeState = ModeStateDefender;
            }
            else if (Mode == GameMode.Nodes || Mode == GameMode.NodesTeams)
            {
                PointGoal = 70;
                MatchTime = 15 * 60;
                ModeState = ModeStateNodes;
            }
            else if (Mode == GameMode.PrimeHunter)
            {
                TimeGoal = 1.5f * 60;
                MatchTime = 15 * 60;
                ModeState = ModeStatePrimeHunter;
            }
            if (CameraSequence.Intro != null)
            {
                CameraSequence.Intro.Initialize();
                CameraSequence.Intro.SetUp(PlayerEntity.Main.CameraInfo, transitionTime: 0);
                CameraSequence.Intro.Flags |= CamSeqFlags.Loop;
                scene.SetFade(FadeType.FadeInBlack, 20 / 30f, overwrite: true);
            }
            ForceEndGame = false;
            _tempoChanged = false;
            _stateChanged = false;
            _lastAlarmTime = 0;
            _nextAlarmIndex = 0;
        }

        // host hook (Second Hunt's Hunter License, at "update license info"): each frame's time
        public static Action<float>? HostLicenseTime { get; set; }

        public static void UpdateTime(Scene scene)
        {
            // todo: update license info etc.
            HostLicenseTime?.Invoke(scene.FrameTime);
            if (MatchState == MatchState.InProgress)
            {
                MatchSeconds += scene.FrameTime; // recomp (Gaming Hub stats)
            }
            // (recomp: not in the menu HUD editor's view, Scene.HostHudStandIn: its clock stands, owner 2026-11-29 "no clock")
            if (MatchTime > 0 && !scene.HostHudStandIn)
            {
                MatchTime = MathF.Max(MatchTime - scene.FrameTime, 0);
            }
        }

        private static bool _tempoChanged = false;
        private static bool _stateChanged = false;
        private static float _matchEndTime = 0;
        private static float _lastAlarmTime = 0;
        private static int _nextAlarmIndex = 0;
        private static readonly IReadOnlyList<float> _alarmIntervals = new float[4]
        {
            1 / 30f, 8 / 30f, 15 / 30f, 6 / 30f
        };

        public static void ProcessFrame(Scene scene)
        {
            if (Multiplayer && CameraSequence.Current?.IsIntro == true)
            {
                Debug.Assert(CameraSequence.Current.CamInfoRef == PlayerEntity.Main.CameraInfo);
                CameraSequence.Current.Process();
            }
            if (MatchState == MatchState.InProgress)
            {
                // todo: process dialogs or something for 1P
                // recomp: the game's in-progress sound update (rev 1 ARM9 0x2055510-0x20555BC) is the last-minute music
                // tempo and the ALARM countdown, both done further down
                for (int i = 0; i < scene.MessageQueue.Count; i++)
                {
                    MessageInfo message = scene.MessageQueue[i];
                    if (message.Message == Message.Complete && message.ExecuteFrame == scene.FrameCount)
                    {
                        MatchTime = 0;
                    }
                }
                // todo: update MP playtime to license info
                if (Multiplayer && !Features.AllowInvalidTeams)
                {
                    bool invalid = PlayerEntity.MaxPlayers < 2;
                    if (!invalid && Teams)
                    {
                        bool[] teams = new bool[MaxTeams];
                        for (int i = 0; i < PlayerEntity.MaxPlayers; i++)
                        {
                            PlayerEntity player = PlayerEntity.Players[i];
                            if (player.LoadFlags.TestFlag(LoadFlags.Active))
                            {
                                teams[player.TeamIndex] = true;
                            }
                        }
                        invalid = teams.Count(t => t) < 2; // recomp: any two teams (was !teams[0] || !teams[1])
                    }
                    if (invalid)
                    {
                        MatchTime = 0;
                        CameraSequence.Current?.End();
                        // todo: state bits/disconnect message?
                        // recomp: music/SFX: MatchTime 0 takes the match end below, which stops them as the game does
                    }
                }
                if (HostModeTick != null) HostModeTick(scene); else ModeState(scene);
                if (SinglePlayer && EscapeTimer != -1)
                {
                    // bugfix?: this fade check seems to count things like the Omega Cannon flash
                    if (!EscapePaused && !MenuPause && !DialogPause && scene.FadeType == FadeType.None
                        && CameraSequence.Current?.Flags.TestFlag(CamSeqFlags.BlockInput) != true)
                    {
                        EscapeTimer -= scene.FrameTime;
                        if (EscapeState == EscapeState.Escape)
                        {
                            Music.UpdateEscapeMusic();
                        }
                        else
                        {
                            UpdateEventSounds(EscapeTimer);
                        }
                    }
                    if (EscapeTimer <= 0)
                    {
                        if (EscapeState == EscapeState.Escape && PlayerEntity.Main.Health > 0)
                        {
                            scene.SendMessage(Message.Death, null!, PlayerEntity.Main, 0, 0);
                        }
                        EscapeTimer = -1;
                    }
                }
                if (MatchTime != 0 && !ForceEndGame)
                {
                    // recomp: a negative match time never runs out (no time limit: the dev Solo arena); it read as under a
                    // minute here, so the last-minute tempo and the alarm ran the whole match
                    // recomp: First Hunt's own countdown beeps (FirstHuntMission.StepMatch), no tempo change
                    if (Multiplayer && MatchTime > 0 && !PlayerEntity.HostFirstHunt)
                    {
                        var time = TimeSpan.FromSeconds(MatchTime);
                        if (time.TotalMinutes < 1 && time.Seconds <= 59 && !_tempoChanged)
                        {
                            Music.UpdateTempo(307, 900 / 30f);
                            _tempoChanged = true;
                        }
                        if (time.TotalMinutes < 1 && time.Seconds <= 9)
                        {
                            float comparison = 1;
                            if (time.Seconds <= 5)
                            {
                                if (Features.HalfSecondAlarm)
                                {
                                    comparison = 0.5f;
                                }
                                else
                                {
                                    comparison = _alarmIntervals[_nextAlarmIndex];
                                }
                            }
                            if (_lastAlarmTime == 0 || scene.ElapsedTime - _lastAlarmTime >= comparison)
                            {
                                Sfx.Instance.PlaySample((int)SfxId.ALARM, source: null, loop: false,
                                    noUpdate: false, recency: -1, sourceOnly: false, cancellable: false);
                                _lastAlarmTime = scene.ElapsedTime;
                                _nextAlarmIndex++;
                                if (_nextAlarmIndex >= _alarmIntervals.Count)
                                {
                                    _nextAlarmIndex = 0;
                                }
                            }
                        }
                    }
                }
                else
                {
                    PlayerEntity.Main.HudEndDisrupted();
                    if ((Mode == GameMode.Survival || Mode == GameMode.SurvivalTeams) && !ForceEndGame)
                    {
                        for (int i = 0; i < PlayerEntity.MaxPlayers; i++)
                        {
                            PlayerEntity player = PlayerEntity.Players[i];
                            // the game also checks if the player's time is greater than or equal to the time goal,
                            // which in survival is always zero, so the check isn't needed
                            if (player.LoadFlags.TestFlag(LoadFlags.Active)
                                && (player.Health > 0 || TeamDeaths[player.TeamIndex] <= TeamLives(player.TeamIndex)))
                            {
                                Time[i] = -1;
                                TeamTime[player.TeamIndex] = -1;
                            }
                        }
                        UpdateState();
                    }
                    // todo: 1P time up? isn't that handled by death countdown etc.?
                    MatchState = MatchState.GameOver;
                    if (GameEvents.Any) GameEvents.Raise("match_end", Mode.ToString()); // recomp: mod event (GameEvents.cs)
                    MatchTime = 90 / 30f;
                    if (PlayerEntity.HostFirstHunt)
                    {
                        // recomp: a First Hunt deathmatch (docs/FIRST_HUNT_PORT.md P5) goes straight to its 5 s banner (cart
                        // 0x202e460: no winner camera), with its own jingle (FirstHuntMission.StepMatch)
                        MatchState = MatchState.Ending;
                        MatchTime = 150 / 30f;
                        FirstHuntMission.MatchOver(PlayerEntity.Main);
                    }
                    scene.SetFade(FadeType.None, length: 0, overwrite: true);
                    _stateChanged = true;
                    _matchEndTime = scene.GlobalElapsedTime;
                    // recomp: the game's match end (rev 1 ARM9 0x205547C) stops every sample channel at once, sourceless
                    // one-shots included (0x2072488 -> 0x207256C(0)), then the free SFX scripts (0x206F4C8), the 3D
                    // sources (0x2074448), the voice stream queue (0x2070B6C, cut with no fade) and the player's long
                    // SFX (0x21041A8). 1P also fades the free stream over 15 frames (0x207206C(15)); our one stream
                    // queue is already cut. Audio only, so match state and replays don't change.
                    Sfx.Instance.StopFreeSfxScripts();
                    Sfx.Instance.StopAllSound(force: !PlayerEntity.HostFirstHunt);
                    if (!PlayerEntity.HostFirstHunt)
                    {
                        Sfx.Instance.StopStreams(0);
                    }
                    PlayerEntity.Main.StopLongSfx();
                    if (!GameState.SinglePlayer && !PlayerEntity.HostFirstHunt)
                    {
                        Music.PlaySeq(SeqId.TIMEOUT);
                    }
                }
            }
            else if (MatchState == MatchState.GameOver)
            {
                PlayerEntity winner = PlayerEntity.Players[ResultSlots[0]];
                if (winner.Health > 0 && winner.LoadFlags.TestFlag(LoadFlags.Active)
                    && winner.LoadFlags.TestFlag(LoadFlags.Spawned))
                {
                    if (_stateChanged)
                    {
                        _stateChanged = false;
                        winner.SetUpMatchEndCamera();
                    }
                    PlayerEntity.Main.UpdateMatchEndCamera(winner, scene.GlobalElapsedTime - _matchEndTime);
                }
                else
                {
                    EnsureIntroCamSeq();
                }
                if (MatchTime == 0)
                {
                    MatchState = MatchState.Ending;
                    MatchTime = 150 / 30f;
                    // todo: update license info, stop SFX
                }
            }
            else if (MatchState == MatchState.Ending)
            {
                EnsureIntroCamSeq();
                // todo: more stuff?
                if (MatchTime == 0)
                {
                    MatchTime = -1;
                    scene.SetFade(FadeType.FadeOutBlack, 20 / 30f, overwrite: true, AfterFade.Exit);
                }
            }
        }

        private static void EnsureIntroCamSeq()
        {
            if (Multiplayer && CameraSequence.Current == null && CameraSequence.Intro != null)
            {
                CameraSequence.Intro.SetUp(PlayerEntity.Main.CameraInfo, transitionTime: 0);
                PlayerEntity.Main.CameraInfo.Update();
                CameraSequence.Intro.Flags |= CamSeqFlags.Loop;
            }
        }

        public static AreaState GetAreaState(int areaId, StorySave? save = null)
        {
            if (save == null)
            {
                save = StorySave;
            }
            if (save == null)
            {
                return AreaState.None;
            }
            return (AreaState)(((int)save.BossFlags >> (2 * areaId)) & 3);
        }

        public static bool QueuedOublietteUnlockMessage { get; set; }

        public static void ModeStateAdventure(Scene scene)
        {
            PlayerEntity.Main.SaveStatus();
            if ((StorySave.Areas & 0x100) == 0)
            {
                if (QueuedOublietteUnlockMessage && scene.FadeType == FadeType.FadeInBlack && !scene.MoviePlaying)
                {
                    StorySave.Areas |= 0x100;
                    StorySave.CurrentOctoliths = 0;
                    // GUNSHIP TRANSMISSION severe timefield disruption detected in the vicinity of the ALIMBIC CLUSTER.
                    PlayerEntity.Main.ShowDialog(DialogType.Okay, messageId: 43);
                    QueuedOublietteUnlockMessage = false;
                }
                for (int i = 0; i < scene.MessageQueue.Count; i++)
                {
                    MessageInfo message = scene.MessageQueue[i];
                    if (message.Message == Message.UnlockOubliette && message.ExecuteFrame == scene.FrameCount)
                    {
                        if (StorySave.CurrentOctoliths == 0xFF)
                        {
                            scene.StartMovie(Movie.OublietteUnlock, FadeType.FadeOutInWhite, 20 / 30f, FadeType.FadeOutInBlack, 5 / 30f);
                            GameState.QueuedOublietteUnlockMessage = true;
                        }
                        else
                        {
                            foreach (CamSeqEntity entity in scene.GetCamSeqEntities())
                            {
                                scene.SendMessage(Message.Activate, null!, entity, param1: 0, param2: 0);
                                break;
                            }
                        }
                        break;
                    }
                }
            }
            if (PlayerEntity.Main.Health > 0)
            {
                for (int i = 0; i < scene.MessageQueue.Count; i++)
                {
                    MessageInfo message = scene.MessageQueue[i];
                    if (message.Message == Message.Checkpoint && message.ExecuteFrame == scene.FrameCount)
                    {
                        Debug.Assert(scene.Room != null);
                        scene.SendMessage(Message.SetActive, null!, message.Sender, param1: 0, param2: 0);
                        StorySave.CheckpointEntityId = message.Sender.Id;
                        StorySave.CheckpointRoomId = scene.Room.RoomId;
                        UpdateCleanSave(force: false);
                        break;
                    }
                }
                for (int i = 0; i < scene.MessageQueue.Count; i++)
                {
                    MessageInfo message = scene.MessageQueue[i];
                    if (message.Message == Message.LoadOubliette && message.ExecuteFrame == scene.FrameCount)
                    {
                        TransitionRoomId = 91; // Gorea_b1
                        scene.StartMovie(Movie.Gorea1Intro, FadeType.FadeOutInWhite, 10 / 30f, FadeType.FadeOutInWhite, 10 / 30f);
                        break;
                    }
                }
            }
            // game timer (arm9 0x2054980): the game adds the time to story +0x1094 in Gorea 1's room (91), +0x1098 in Gorea 2's
            // (92) and the rest elsewhere; the results page after an ending shows Gorea 1 + 2 (ov0 0x211e538). The rest of the
            // play time is the host's own. todo: the boss records (top three times kept in the options save)
            int timerRoom = scene.Room?.RoomId ?? -1;
            if (timerRoom == 91)
            {
                StorySave.Stats.Gorea1Time += scene.FrameTime;
            }
            else if (timerRoom == 92)
            {
                StorySave.Stats.Gorea2Time += scene.FrameTime;
            }
        }

        private static void EndIfPointGoalReached()
        {
            if (PointGoal <= 0)
            {
                return;
            }
            for (int i = 0; i < PlayerEntity.MaxPlayers; i++)
            {
                PlayerEntity player = PlayerEntity.Players[i];
                if (player.LoadFlags.TestFlag(LoadFlags.Active) && TeamPoints[player.TeamIndex] >= PointGoal)
                {
                    // deal with multiple nodes points on the same frame
                    TeamPoints[player.TeamIndex] = PointGoal;
                    MatchTime = 0;
                    break;
                }
            }
        }

        public static void ModeStateBattle(Scene scene)
        {
            EndIfPointGoalReached();
        }

        public static void ModeStateSurvival(Scene scene)
        {
            RadarPlayers = false;
            int playersAlive = 0;
            int botsAlive = 0;
            bool[] teamsAlive = new bool[MaxTeams];
            for (int i = 0; i < PlayerEntity.MaxPlayers; i++)
            {
                PlayerEntity player = PlayerEntity.Players[i];
                if (player.LoadFlags.TestFlag(LoadFlags.Active)
                    && (player.Health > 0 || TeamDeaths[player.TeamIndex] <= TeamLives(player.TeamIndex)))
                {
                    Time[i] += scene.FrameTime;
                    if (player.IsBot)
                    {
                        botsAlive++;
                    }
                    else
                    {
                        playersAlive++;
                    }
                    if (Teams)
                    {
                        Debug.Assert(player.TeamIndex >= 0 && player.TeamIndex < MaxTeams);
                        teamsAlive[player.TeamIndex] = true;
                    }
                }
            }
            // recomp: fewer than two teams standing (was !teamsAlive[0] || !teamsAlive[1]: the same with two teams)
            if (playersAlive == 0 || playersAlive + botsAlive < 2 || Teams && teamsAlive.Count(t => t) < 2)
            {
                MatchTime = 0;
                for (int i = 0; i < PlayerEntity.MaxPlayers; i++)
                {
                    PlayerEntity player = PlayerEntity.Players[i];
                    if (player.LoadFlags.TestFlag(LoadFlags.Active)
                        && (player.Health > 0 || TeamDeaths[player.TeamIndex] <= TeamLives(player.TeamIndex)))
                    {
                        Time[i] = -1; // MAX
                    }
                }
            }
            else if (playersAlive + botsAlive == 2 && PlayerEntity.PlayerCount > 2)
            {
                RadarPlayers = true;
            }
        }

        public static void ModeStateCapture(Scene scene)
        {
            EndIfPointGoalReached();
        }

        public static void ModeStateBounty(Scene scene)
        {
            EndIfPointGoalReached();
        }

        public static void ModeStateDefender(Scene scene)
        {
            for (int i = 0; i < PlayerEntity.MaxPlayers; i++)
            {
                PlayerEntity player = PlayerEntity.Players[i];
                if (player.LoadFlags.TestFlag(LoadFlags.Active) && TeamTime[player.TeamIndex] >= TimeGoal)
                {
                    MatchTime = 0;
                    break;
                }
            }
        }

        public static void ModeStateNodes(Scene scene)
        {
            EndIfPointGoalReached();
        }

        public static void ModeStatePrimeHunter(Scene scene)
        {
            if (PrimeHunter == -1)
            {
                return;
            }
            PlayerEntity player = PlayerEntity.Players[PrimeHunter];
            if (!player.LoadFlags.TestFlag(LoadFlags.Active))
            {
                PrimeHunter = -1;
                return;
            }
            if (scene.FrameCount % (10 * 2) == 0) // todo: FPS stuff
            {
                player.TakeDamage(1, DamageFlags.NoDmgInvuln, direction: null, source: null);
            }
            if (PrimeHunter != -1)
            {
                Time[PrimeHunter] += scene.FrameTime;
                if (Time[PrimeHunter] >= TimeGoal)
                {
                    MatchTime = 0;
                }
            }
        }

        private static bool _whiteoutStarted = false;
        private static bool _gameOverShown = false;
        public static int QueuedOctolithMessageId { get; set; } = -1;

        public static void UpdateFrame(Scene scene)
        {
            PromptType prompt = PlayerEntity.Main.DialogPromptType;
            ConfirmState confirm = PlayerEntity.Main.DialogConfirmState;

            void Quit()
            {
                scene.SetFade(FadeType.FadeOutBlack, length: 10 / 30f, overwrite: true, AfterFade.Exit);
                Music.Stop(fadeTime: 10 / 30f);
                Sfx.Instance.PlaySample((int)SfxId.QUIT_GAME, source: null, loop: false,
                    noUpdate: false, recency: -1, sourceOnly: false, cancellable: false);
            }

            if (prompt != PromptType.Any && confirm != ConfirmState.Okay)
            {
                Sfx.Instance.StopFreeSfxScripts();
                if (confirm == ConfirmState.Yes)
                {
                    if (prompt == PromptType.ShipHatch)
                    {
                        // yes to ship hatch (enter)
                        EnterShip(); // the game does this in the cockpit
                        Debug.Assert(scene.Room != null);
                        Movie movieId = scene.Room.RoomId switch
                        {
                            27 => Movie.AlinosTakeoff,
                            45 => Movie.CATakeoff,
                            65 => Movie.VDOTakeoff,
                            77 => Movie.ArcterraTakeoff,
                            _ => Movie.None
                        };
                        if (movieId != Movie.None && !Cheats.SkipPlanetIntros && !SkipShipTakeoffMovie)
                        {
                            scene.StartMovie(movieId, FadeType.FadeOutInWhite, 20 / 30f,
                                FadeType.FadeOutBlack, 5 / 30f, afterMovieAction: AfterMovie.EndGame);
                        }
                        else
                        {
                            scene.SetFade(FadeType.FadeOutWhite, length: 20 / 30f, overwrite: true, AfterFade.EnterShip);
                        }
                        Music.Stop(fadeTime: 20 / 30f);
                        // recomp: no SFX fade here in the game either (rev 1): its yes branch only stops the music over 20
                        // frames and plays RETURN_TO_SHIP_YES; the room's sounds end with the scene
                        Sfx.Instance.PlaySample((int)SfxId.RETURN_TO_SHIP_YES, source: null, loop: false,
                            noUpdate: false, recency: -1, sourceOnly: false, cancellable: false);
                    }
                    else if (prompt == PromptType.GameOver)
                    {
                        // yes to game over (continue)
                        RestoreCleanSave();
                        Debug.Assert(scene.Room != null);
                        if (Cheats.ContinueFromCurrentRoom)
                        {
                            if (StorySave.CheckpointRoomId != scene.Room.RoomId)
                            {
                                StorySave.CheckpointEntityId = -1;
                            }
                            StorySave.CheckpointRoomId = scene.Room.RoomId;
                        }
                        else if (StorySave.CheckpointRoomId == -1)
                        {
                            StorySave.CheckpointEntityId = -1;
                            if (scene.AreaId == 0 || scene.AreaId == 1) // Alinos 1/2
                            {
                                StorySave.CheckpointRoomId = 27; // UNIT1_LAND
                            }
                            else if (scene.AreaId == 2 || scene.AreaId == 3) // CA 1/2
                            {
                                StorySave.CheckpointRoomId = 45; // UNIT2_LAND
                            }
                            else if (scene.AreaId == 4 || scene.AreaId == 5) // VDO 1/2
                            {
                                StorySave.CheckpointRoomId = 65; // UNIT3_LAND
                            }
                            else if (scene.AreaId == 6 || scene.AreaId == 7) // Arcterra 1/2
                            {
                                StorySave.CheckpointRoomId = 77; // UNIT4_LAND
                            }
                            else if (scene.AreaId == 8) // Oubliette
                            {
                                StorySave.CheckpointRoomId = 89; // Gorea_Land
                            }
                        }
                        if (StorySave.CheckpointRoomId == -1)
                        {
                            Quit();
                        }
                        // if CheckpointEntityId isn't set, we'll still spawn, just using the respawn point code path
                        TransitionRoomId = StorySave.CheckpointRoomId;
                        Sfx.Instance.PlaySample((int)SfxId.MENU_CONFIRM, source: null, loop: false,
                            noUpdate: false, recency: -1, sourceOnly: false, cancellable: false);
                        scene.SetFade(FadeType.FadeOutWhite, length: 10 / 30f, overwrite: true, AfterFade.LoadRoom);
                        UnpauseDialog();
                        PlayerEntity.Main.RestartLongSfx(force: true);
                    }
                }
                else if (prompt == PromptType.GameOver)
                {
                    // no to game over (quit)
                    Quit();
                }
                else
                {
                    // no to ship hatch (resume)
                    PlayerEntity.Main.RestartLongSfx();
                    Sfx.Instance.PlaySample((int)SfxId.RETURN_TO_SHIP_NO, source: null, loop: false,
                        noUpdate: false, recency: -1, sourceOnly: false, cancellable: false);
                    UnpauseDialog();
                }
                PlayerEntity.Main.DialogPromptType = PromptType.Any;
                PlayerEntity.Main.DialogConfirmState = ConfirmState.Okay;
            }
            if (!DialogPause)
            {
                if (PlayerEntity.Main.Health > 0)
                {
                    for (int i = 0; i < scene.MessageQueue.Count; i++)
                    {
                        MessageInfo message = scene.MessageQueue[i];
                        if (message.Message == Message.ShipHatch && message.ExecuteFrame == scene.FrameCount)
                        {
                            Debug.Assert(scene.Room != null);
                            // boarding ends a running escape: vanilla's ship init checks this (rev 0 0x2110a1c) and
                            // turns EXIT SHIP off for that visit; the reset below comes first here, so keep it (the host reads it)
                            BoardedDuringEscape |= EscapeState == EscapeState.Escape && EscapeTimer != -1;
                            ResetEscapeState(updateSounds: false); // skdebug
                            PlayerEntity.Main.DialogPromptType = PromptType.ShipHatch;
                            StorySave.CheckpointEntityId = message.Sender.Id;
                            StorySave.CheckpointRoomId = scene.Room.RoomId;
                            UpdateCleanSave(force: true);
                            // HUNTER GUNSHIP enter your ship?
                            PlayerEntity.Main.ShowDialog(DialogType.YesNo, messageId: 1);
                            Sfx.Instance.StopFreeSfxScripts();
                            Sfx.Instance.PlayScript((int)SfxId.RETURN_TO_SHIP_SCR, source: null,
                                noUpdate: false, recency: -1, sourceOnly: false, cancellable: false);
                            break;
                        }
                    }
                    for (int i = 0; i < scene.MessageQueue.Count; i++)
                    {
                        MessageInfo message = scene.MessageQueue[i];
                        if (message.Message == Message.EscapeUpdate1 && message.ExecuteFrame == scene.FrameCount)
                        {
                            UpdateEscapeState((int)message.Param1 * 30, (int)message.Param2);
                        }
                    }
                    for (int i = 0; i < scene.MessageQueue.Count; i++)
                    {
                        MessageInfo message = scene.MessageQueue[i];
                        if (message.Message == Message.EscapeUpdate2 && message.ExecuteFrame == scene.FrameCount)
                        {
                            UpdateEscapeState((int)message.Param1, (int)message.Param2);
                        }
                    }
                    for (int i = 0; i < scene.MessageQueue.Count; i++)
                    {
                        MessageInfo message = scene.MessageQueue[i];
                        if (message.Message == Message.ShowPrompt && message.ExecuteFrame == scene.FrameCount)
                        {
                            int promptType = (int)message.Param2;
                            if (promptType == 0)
                            {
                                PlayerEntity.Main.ShowDialog(DialogType.Okay, messageId: (int)message.Param1);
                            }
                            else if (promptType == 1)
                            {
                                PlayerEntity.Main.ShowDialog(DialogType.YesNo, messageId: (int)message.Param1);
                            }
                        }
                    }
                }
                for (int i = 0; i < scene.MessageQueue.Count; i++)
                {
                    MessageInfo message = scene.MessageQueue[i];
                    if (message.Message == Message.ShowWarning && message.ExecuteFrame == scene.FrameCount)
                    {
                        int messageId = (int)message.Param1;
                        int duration = (int)message.Param2;
                        if (duration == 0)
                        {
                            duration = 15;
                        }
                        PlayerEntity.Main.ShowDialog(DialogType.Overlay, messageId, param1: duration, param2: 1);
                    }
                }
                for (int i = 0; i < scene.MessageQueue.Count; i++)
                {
                    MessageInfo message = scene.MessageQueue[i];
                    if (message.Message == Message.ShowOverlay && message.ExecuteFrame == scene.FrameCount)
                    {
                        int messageId = (int)message.Param1;
                        int duration = (int)message.Param2;
                        PlayerEntity.Main.ShowDialog(DialogType.Overlay, messageId, param1: duration, param2: 0);
                    }
                }
            }
            // start displaying dialog during the fade back in after the movie
            if (QueuedOctolithMessageId != -1 && scene.FadeType == FadeType.FadeInWhite && !scene.MoviePlaying)
            {
                // OCTOLITH ACQUIRED you obtained an OCTOLITH!
                PlayerEntity.Main.ShowDialog(DialogType.Event, messageId: 7, param1: (int)EventType.Octolith);
                scene.SendMessage(Message.ShowPrompt, PlayerEntity.Main, null, param1: QueuedOctolithMessageId, param2: 0, delay: 1);
                QueuedOctolithMessageId = -1;
            }
            float countdown = PlayerEntity.Main.DeathCountdown;
            if (SinglePlayer && PlayerEntity.Main.Health == 0 && countdown > 0)
            {
                if (countdown >= 145 / 30f)
                {
                    _whiteoutStarted = false;
                    _gameOverShown = false;
                    if (EscapeState == EscapeState.Escape)
                    {
                        // EMERGENCY security system activated.
                        PlayerEntity.Main.ShowDialog(DialogType.Hud, messageId: 120, param1: 69, param2: 1);
                    }
                    else
                    {
                        // EMERGENCY POWER SUIT energy is depleted.
                        PlayerEntity.Main.ShowDialog(DialogType.Hud, messageId: 116, param1: 45, param2: 1);
                    }
                }
                else if (countdown <= 1 / 30f && !_gameOverShown)
                {
                    PlayerEntity.Main.CameraInfo.SetShake(0);
                    //ENERGY DEPLETED continue from last checkpoint?
                    PlayerEntity.Main.DialogPromptType = PromptType.GameOver;
                    PlayerEntity.Main.ShowDialog(DialogType.YesNo, messageId: 2);
                    ResetEscapeState(updateSounds: true); // the game does when reloading the room
                    _gameOverShown = true;
                }
                else if (countdown <= 50 / 30f && !_whiteoutStarted)
                {
                    PlayerEntity.Main.BeginWhiteout();
                    _whiteoutStarted = true;
                }
            }
        }

        public static void UpdateBossFlags(int areaId)
        {
            uint flags = (uint)StorySave.BossFlags;
            flags &= (uint)~(3 << (2 * areaId));
            flags |= (uint)(1 << (2 * areaId));
            StorySave.BossFlags = (BossFlags)flags;
        }

        private static void EnterShip()
        {
            // update flags for the end of the escape sequence
            StorySave.TriggerState[2] &= 0x7F;
            if (StorySave.BossFlags.TestAny(BossFlags.Unit1B1Kill))
            {
                StorySave.BossFlags &= ~BossFlags.Unit1B1Kill;
                StorySave.BossFlags |= BossFlags.Unit1B1Done;
            }
            if (StorySave.BossFlags.TestAny(BossFlags.Unit1B2Kill))
            {
                StorySave.BossFlags &= ~BossFlags.Unit1B2Kill;
                StorySave.BossFlags |= BossFlags.Unit1B2Done;
            }
            if (StorySave.BossFlags.TestAny(BossFlags.Unit2B1Kill))
            {
                StorySave.BossFlags &= ~BossFlags.Unit2B1Kill;
                StorySave.BossFlags |= BossFlags.Unit2B1Done;
            }
            if (StorySave.BossFlags.TestAny(BossFlags.Unit2B2Kill))
            {
                StorySave.BossFlags &= ~BossFlags.Unit2B2Kill;
                StorySave.BossFlags |= BossFlags.Unit2B2Done;
            }
            if (StorySave.BossFlags.TestAny(BossFlags.Unit3B1Kill))
            {
                StorySave.BossFlags &= ~BossFlags.Unit3B1Kill;
                StorySave.BossFlags |= BossFlags.Unit3B1Done;
            }
            if (StorySave.BossFlags.TestAny(BossFlags.Unit3B2Kill))
            {
                StorySave.BossFlags &= ~BossFlags.Unit3B2Kill;
                StorySave.BossFlags |= BossFlags.Unit3B2Done;
            }
            if (StorySave.BossFlags.TestAny(BossFlags.Unit4B1Kill))
            {
                StorySave.BossFlags &= ~BossFlags.Unit4B1Kill;
                StorySave.BossFlags |= BossFlags.Unit4B1Done;
            }
            if (StorySave.BossFlags.TestAny(BossFlags.Unit4B2Kill))
            {
                StorySave.BossFlags &= ~BossFlags.Unit4B2Kill;
                StorySave.BossFlags |= BossFlags.Unit4B2Done;
            }
        }

        public static void ResetEscapeState(bool updateSounds)
        {
            EscapeState = EscapeState.None;
            EscapeTimer = -1;
            EscapePaused = false;
            if (updateSounds)
            {
                UpdateEventSounds(timer: -1);
            }
        }

        // dev "escape at the ship": the same start as the room scripts' escape (voice, music, trigger bit), without the boss
        public static void StartEscapeForTesting(int seconds) => UpdateEscapeState(seconds * 30, (int)EscapeState.Escape);

        private static void UpdateEscapeState(int frames, int stateId)
        {
            var state = (EscapeState)stateId;
            float time = frames / 30f;
            if (state == EscapeState.None)
            {
                EscapeTimer = -1;
                UpdateEventSounds(timer: -1);
            }
            else if (time == 0)
            {
                EscapePaused = !EscapePaused;
                if (EscapeTimer >= 0) Console.WriteLine($"escape countdown {(EscapePaused ? "paused" : "running")} at {EscapeTimer:0} s");
            }
            else if (EscapeState != state || EscapeTimer == -1)
            {
                EscapeTimer = time;
                EscapePaused = false;
                Console.WriteLine($"escape countdown started: {state}, {time:0} s"); // (Discord 12-15: the log couldn't tell)
                if (state == EscapeState.Escape)
                {
                    Sfx.QueueStream(VoiceId.VOICE_EVACUATE);
                    Sfx.QueueStream(VoiceId.VOICE_EVACUATE, delay: 3);
                    Sfx.QueueStream(VoiceId.VOICE_EVACUATE, delay: 6);
                    Music.PlayMusic(MusicId.SEQ_OREGANO_M55);
                    Music.UpdateTempo(245, 0); // 95.7%
                    StorySave.TriggerState[2] |= 0x80;
                }
                else
                {
                    UpdateEventSounds(timer: -1);
                }
            }
            EscapeState = state;
        }

        private static bool _playedTimedEventSfx = false;

        private static void UpdateEventSounds(float timer)
        {
            Music.UpdateEventMusic(timer);
            if (timer > 165 / 30f)
            {
                _playedTimedEventSfx = false;
            }
            else if (timer >= 0 && !_playedTimedEventSfx)
            {
                PlayerEntity.Main.PlayTimedSfx(SfxId.PUZZLE_TIMER1_SCR);
                _playedTimedEventSfx = true;
            }
            else if (timer < 0)
            {
                PlayerEntity.Main.StopTimedSfx(SfxId.PUZZLE_TIMER1_SCR);
                _playedTimedEventSfx = false;
            }
        }

        // recomp: voices false = only the standings and team sums (a match's RESULTS capture: a match client's last points can
        // come after the frame's own UpdateState, release 0.2.0 F1), no "one kill to win" / "eliminated"
        private static readonly int[] _prevTeamPoints = new int[PlayerEntity.SlotCapacity], _prevTeamDeaths = new int[PlayerEntity.SlotCapacity];
        public static void UpdateState(bool voices = true)
        {
            if (PlayerEntity.PlayerCount == 0)
            {
                return;
            }
            // recomp: no garbage per step (the players' view boxed, two arrays made)
            ArraySegment<PlayerEntity> players = PlayerEntity.Players;
            int[] prevTeamPoints = _prevTeamPoints, prevTeamDeaths = _prevTeamDeaths;
            Array.Clear(prevTeamPoints);
            Array.Clear(prevTeamDeaths);
            for (int i = 0; i < PlayerEntity.MaxPlayers; i++)
            {
                prevTeamPoints[i] = TeamPoints[i];
                prevTeamDeaths[i] = TeamDeaths[i];
                TeamPoints[i] = 0;
                TeamDeaths[i] = 0;
                TeamKills[i] = 0;
                if (Mode == GameMode.Survival || Mode == GameMode.SurvivalTeams)
                {
                    TeamTime[i] = 0;
                }
            }
            for (int i = 0; i < PlayerEntity.MaxPlayers; i++)
            {
                PlayerEntity player = players[i];
                if (!player.LoadFlags.TestFlag(LoadFlags.Initial) || player.TeamIndex == -1)
                {
                    continue;
                }
                TeamPoints[player.TeamIndex] += Points[i];
                TeamDeaths[player.TeamIndex] += Deaths[i];
                TeamKills[player.TeamIndex] += Kills[i];
                if (Mode == GameMode.Survival || Mode == GameMode.SurvivalTeams)
                {
                    // recomp: -1 is "still standing" (the game's MAX), so it beats any time; the plain max let a team
                    // that was out rank above one still alive in team survival (found for issue 18, 12-03)
                    if (TeamTime[player.TeamIndex] != -1 && (Time[i] == -1 || TeamTime[player.TeamIndex] < Time[i]))
                    {
                        TeamTime[player.TeamIndex] = Time[i];
                    }
                }
                else if (Mode == GameMode.Defender || Mode == GameMode.DefenderTeams)
                {
                    Time[i] = TeamTime[player.TeamIndex];
                }
            }
            if (Mode == GameMode.Battle || Mode == GameMode.BattleTeams || Mode == GameMode.Capture || Mode == GameMode.Bounty
                || Mode == GameMode.BountyTeams || Mode == GameMode.Nodes || Mode == GameMode.NodesTeams)
            {
                int teamPoints = TeamPoints[PlayerEntity.Main.TeamIndex];
                if (voices && teamPoints != prevTeamPoints[PlayerEntity.Main.TeamIndex] && teamPoints == PointGoal - 1) // recomp: MainCuesHeard
                {
                    Sfx.QueueStream(VoiceId.VOICE_ONE_KILL_TO_WIN, delay: 1);
                }
            }
            else if (Mode == GameMode.Survival || Mode == GameMode.SurvivalTeams)
            {
                int opponents = 0;
                int lastTeam = -1;
                for (int i = 0; i < PlayerEntity.MaxPlayers; i++)
                {
                    PlayerEntity player = players[i];
                    if (!player.LoadFlags.TestAny(LoadFlags.Active))
                    {
                        continue;
                    }
                    if (player.Health > 0 || TeamDeaths[player.TeamIndex] <= TeamLives(player.TeamIndex))
                    {
                        if (player.TeamIndex != PlayerEntity.Main.TeamIndex)
                        {
                            opponents++;
                            lastTeam = player.TeamIndex;
                        }
                    }
                    if (voices && TeamDeaths[player.TeamIndex] > TeamLives(player.TeamIndex) && player.RespawnTimer == PlayerEntity.RespawnTime)
                    {
                        Sfx.QueueStream(VoiceId.VOICE_ELIMINATED);
                    }
                }
                if (PlayerEntity.Main.LoadFlags.TestAny(LoadFlags.Active) && opponents == 1 && lastTeam != -1)
                {
                    int teamDeaths = TeamDeaths[lastTeam];
                    if (voices && teamDeaths != prevTeamDeaths[lastTeam] && teamDeaths == TeamLives(lastTeam)) // recomp: MainCuesHeard
                    {
                        Sfx.QueueStream(VoiceId.VOICE_ONE_KILL_TO_WIN, delay: 1);
                    }
                }
            }
            ActivePlayers = 0;
            if (Teams)
            {
                int a = 0;
                for (int t = 0; t < MaxTeams; t++) // recomp: MaxTeams (was 2)
                {
                    for (int p = 0; p < PlayerEntity.MaxPlayers; p++)
                    {
                        PlayerEntity player = players[p];
                        if (player.TeamIndex == t)
                        {
                            Standings[p] = 3;
                            if (player.LoadFlags.TestFlag(LoadFlags.Active))
                            {
                                ResultSlots[a++] = p;
                                ActivePlayers++;
                            }
                        }
                    }
                }
            }
            else
            {
                int a = 0;
                for (int p = 0; p < PlayerEntity.MaxPlayers; p++)
                {
                    Standings[p] = 3;
                    if (players[p].LoadFlags.TestFlag(LoadFlags.Active))
                    {
                        ResultSlots[a++] = p;
                        ActivePlayers++;
                    }
                }
            }
            for (int index = 0; index < ActivePlayers; index++)
            {
                for (int nextIndex = index + 1; nextIndex < ActivePlayers; nextIndex++)
                {
                    int slot = ResultSlots[index];
                    int nextSlot = ResultSlots[nextIndex];
                    int teamIndex = players[slot].TeamIndex;
                    int nextTeamIndex = players[nextSlot].TeamIndex;
                    // the game passes team_ids[wslot/nslot] instead of the player fields to CompareTeams
                    // recomp: two teams compare by team only, teammates by player (was "team behind || player behind", so
                    // a losing-team player who outscored a winner sorted above him: teams interleaved on the scoreboard,
                    // a TEAM header per switch, and ResultSlots[0] could be on the losing team; owner 2026-10-11)
                    if (Teams && teamIndex != nextTeamIndex
                        ? CompareTeams(teamIndex, nextTeamIndex) < 0
                        : ComparePlayers(slot, nextSlot) < 0)
                    {
                        ResultSlots[index] = nextSlot;
                        ResultSlots[nextIndex] = slot;
                    }
                }
            }
            if (Teams)
            {
                int v47 = 0;
                // recomp: each team's place = how many teams beat it (ties share). With two teams this is vanilla's
                // v48 = CompareTeams(0, 1): -1 -> {1, 0}, 0 -> {0, 0}, 1 -> {0, 1}
                int[] v57 = new int[MaxTeams];
                bool[] present = new bool[MaxTeams];
                for (int i = 0; i < ActivePlayers; i++)
                {
                    present[players[ResultSlots[i]].TeamIndex] = true;
                }
                for (int t = 0; t < MaxTeams; t++)
                {
                    for (int u = 0; u < MaxTeams; u++)
                    {
                        if (u != t && present[t] && present[u] && CompareTeams(t, u) < 0)
                        {
                            v57[t]++;
                        }
                    }
                }
                for (int i = 0; i < ActivePlayers - 1; i++)
                {
                    int slot = ResultSlots[i];
                    int nextSlot = ResultSlots[i + 1];
                    int teamIndex = players[slot].TeamIndex;
                    Standings[slot] = v57[teamIndex];
                    TeamStandings[slot] = v47;
                    if (teamIndex != players[nextSlot].TeamIndex)
                    {
                        if (ComparePlayers(slot, nextSlot) != 0)
                        {
                            v47++;
                        }
                    }
                    else
                    {
                        v47 = 0;
                    }
                }
                // recomp: the last row's seat (it indexed by row, so a winner in seat ActivePlayers - 1 took the losing team's
                // place and the real last seat kept 3: one device read "tied for 2nd", another "last place", release 0.2.0 F1)
                int index = ActivePlayers - 1;
                Standings[ResultSlots[index]] = v57[players[ResultSlots[index]].TeamIndex];
                TeamStandings[ResultSlots[index]] = v47;
            }
            else
            {
                int index;
                int v47 = 0;
                for (index = 0; index < ActivePlayers - 1; index++)
                {
                    int slot = ResultSlots[index];
                    Standings[slot] = v47;
                    if (ComparePlayers(slot, ResultSlots[index + 1]) != 0)
                    {
                        v47 = index + 1;
                    }
                }
                Standings[ResultSlots[index]] = v47;
            }
            // todo: update license info
        }

        private static int ComparePlayers(int slot1, int slot2)
        {
            int points1 = Points[slot1];
            int points2 = Points[slot2];
            float time1 = Time[slot1];
            float time2 = Time[slot2];
            if (Mode == GameMode.Survival || Mode == GameMode.SurvivalTeams)
            {
                if (time1 == -1)
                {
                    time1 = Single.MaxValue;
                }
                if (time2 == -1)
                {
                    time2 = Single.MaxValue;
                }
            }
            int deaths1 = Deaths[slot1];
            int deaths2 = Deaths[slot2];
            int kills1 = Kills[slot1];
            int kills2 = Kills[slot2];
            if (Mode == GameMode.Battle || Mode == GameMode.BattleTeams)
            {
                if (points1 == points2 && deaths1 == deaths2)
                {
                    return 0;
                }
                if (points1 < points2 || points1 == points2 && deaths1 > deaths2)
                {
                    return -1;
                }
                return 1;
            }
            if (Mode == GameMode.Survival || Mode == GameMode.SurvivalTeams)
            {
                if (time1 == time2 && deaths1 == deaths2)
                {
                    return 0;
                }
                if (time1 < time2 || time1 == time2 && deaths1 > deaths2)
                {
                    return -1;
                }
                return 1;
            }
            if (Mode == GameMode.Defender || Mode == GameMode.DefenderTeams)
            {
                if (time1 == time2 && kills1 == kills2)
                {
                    return 0;
                }
                if (time1 < time2 || time1 == time2 && kills1 < kills2)
                {
                    return -1;
                }
                return 1;
            }
            if (Mode == GameMode.Capture || Mode == GameMode.Nodes || Mode == GameMode.NodesTeams
                || Mode == GameMode.Bounty || Mode == GameMode.BountyTeams)
            {
                if (points1 == points2 && kills1 == kills2)
                {
                    return 0;
                }
                if (points1 < points2 || points1 == points2 && kills1 < kills2)
                {
                    return -1;
                }
                return 1;
            }
            if (Mode == GameMode.PrimeHunter)
            {
                if (time1 == time2 && kills1 == kills2)
                {
                    return 0;
                }
                if (time1 < time2 || time1 == time2 && kills1 < kills2)
                {
                    return -1;
                }
                return 1;
            }
            return 0;
        }

        private static int CompareTeams(int slot1, int slot2)
        {
            int points1 = TeamPoints[slot1];
            int points2 = TeamPoints[slot2];
            float time1 = TeamTime[slot1];
            float time2 = TeamTime[slot2];
            if (Mode == GameMode.Survival || Mode == GameMode.SurvivalTeams)
            {
                if (time1 == -1)
                {
                    time1 = Single.MaxValue;
                }
                if (time2 == -1)
                {
                    time2 = Single.MaxValue;
                }
            }
            int deaths1 = TeamDeaths[slot1];
            int deaths2 = TeamDeaths[slot2];
            int kills1 = TeamKills[slot1];
            int kills2 = TeamKills[slot2];
            if (Mode == GameMode.BattleTeams)
            {
                if (points1 == points2 && deaths1 == deaths2)
                {
                    return 0;
                }
                if (points1 < points2 || points1 == points2 && deaths1 > deaths2)
                {
                    return -1;
                }
                return 1;
            }
            if (Mode == GameMode.SurvivalTeams)
            {
                if (time1 == time2 && deaths1 == deaths2)
                {
                    return 0;
                }
                if (time1 < time2 || time1 == time2 && deaths1 > deaths2)
                {
                    return -1;
                }
                return 1;
            }
            if (Mode == GameMode.DefenderTeams)
            {
                if (time1 == time2 && kills1 == kills2)
                {
                    return 0;
                }
                if (time1 < time2 || time1 == time2 && kills1 < kills2)
                {
                    return -1;
                }
                return 1;
            }
            // recomp: BountyTeams (vanilla 0x205B644 tests 9, 7, 11; was BattleTeams, already handled above, so team bounty
            // always compared 0 and both teams read "tied for 1st place")
            if (Mode == GameMode.Capture || Mode == GameMode.NodesTeams || Mode == GameMode.BountyTeams)
            {
                if (points1 == points2 && kills1 == kills2)
                {
                    return 0;
                }
                if (points1 < points2 || points1 == points2 && kills1 < kills2)
                {
                    return -1;
                }
                return 1;
            }
            return 0;
        }

        public static void CompleteRandomEncounter(int roomId)
        {
            if (roomId >= 27 && roomId <= 92)
            {
                CompletedRandomEncounterRooms[roomId - 27] = true;
            }
        }

        private static StorySave _cleanStorySave = null!;
        public static StorySave StorySave { get; private set; } = null!;

        // the map maker's PLAY room (a multiplayer match): doors, force fields, platforms, triggers and artifacts
        // keep their room state here for the match, as a campaign room keeps it in the story save
        public static int FreeRoomId { get; set; } = -1;
        public static bool IsFreeRoom(int roomId) => FreeRoomId >= 0 && roomId == FreeRoomId;
        public static readonly Dictionary<int, int> FreeRoomState = new Dictionary<int, int>();


        // for hosts that own save persistence (Menu.SaveSlot 0): adopt a story save after the scene is constructed
        // and before the room is added, and make it the clean (continue-from) snapshot too
        public static void UseStorySave(StorySave save)
        {
            _cleanStorySave ??= new StorySave();   // the map maker's PLAY adopts a save before any Reset made the clean copy
            StorySave = save;
            UpdateCleanSave(force: true);
        }

        public static void UpdateCleanSave(bool force)
        {
            if (!force && EscapeTimer != -1 && EscapeState == EscapeState.Escape)
            {
                return;
            }
            StorySave.CopyTo(_cleanStorySave);
        }

        public static void RestoreCleanSave()
        {
            // todo: save and restore more fields
            ushort prevFoundOctos = StorySave.FoundOctoliths;
            ushort prevCurOctos = StorySave.CurrentOctoliths;
            uint prevLostOctos = StorySave.LostOctoliths;
            byte[] prevAreaHunters = StorySave.AreaHunters.ToArray();
            _cleanStorySave.CopyTo(StorySave);
            int curCurCount = 0;
            int prevCurCount = 0;
            for (int i = 0; i < 8; i++)
            {
                if ((StorySave.CurrentOctoliths & (1 << i)) != 0)
                {
                    curCurCount++;
                }
                if ((prevCurOctos & (1 << i)) != 0)
                {
                    prevCurCount++;
                }
            }
            if (curCurCount > prevCurCount)
            {
                // octolith has been lost -- need to restore values from the dirty save
                StorySave.FoundOctoliths = prevFoundOctos;
                StorySave.CurrentOctoliths = prevCurOctos;
                StorySave.LostOctoliths = prevLostOctos;
            }
            prevAreaHunters.CopyTo(StorySave.AreaHunters, index: 0);
        }

        private const string _saveFolder = "Savedata";
        private static readonly JsonSerializerOptions _jsonOpt = new JsonSerializerOptions(JsonSerializerDefaults.General)
        {
            WriteIndented = true,
            Converters = { new ByteArrayConverter() }
        };

        private static string GetSavePath(byte slot)
        {
            return Paths.Combine(_saveFolder, $"save{slot:000}.json");
        }

        private static string GetSettingsPath()
        {
            return Paths.Combine(_saveFolder, $"settings.json");
        }

        public static void LoadSave()
        {
            StorySave = ReadSave();
        }

        public static StorySave ReadSave()
        {
            StorySave? save = null;
            if (Menu.SaveSlot != 0)
            {
                string path = GetSavePath(Menu.SaveSlot);
                if (File.Exists(path))
                {
                    save = JsonSerializer.Deserialize<StorySave>(File.ReadAllText(path), _jsonOpt);
                }
            }
            return save ?? new StorySave();
        }

        public static void CommitSave()
        {
            if (Menu.SaveSlot == 0)
            {
                return;
            }
            if (!Directory.Exists(_saveFolder))
            {
                Directory.CreateDirectory(_saveFolder);
            }
            StorySave.Weapons &= 0xFF;
            if (StorySave.WeaponSlots[2] == (int)BeamType.OmegaCannon)
            {
                StorySave.WeaponSlots[2] = (int)BeamType.None;
            }
            for (int r = 91; r <= 92; r++)
            {
                for (int b = 0; b < 60; b++)
                {
                    StorySave.RoomState[r - 27][b] = 0;
                }
            }
            File.WriteAllText(GetSavePath(Menu.SaveSlot), JsonSerializer.Serialize(StorySave, _jsonOpt));
        }

        internal sealed class ByteArrayConverter : JsonConverter<byte[]>
        {
            public override byte[]? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
            {
                short[]? sByteArray = JsonSerializer.Deserialize<short[]>(ref reader, options);
                if (sByteArray == null)
                {
                    return null;
                }
                byte[] value = new byte[sByteArray.Length];
                for (int i = 0; i < sByteArray.Length; i++)
                {
                    value[i] = (byte)sByteArray[i];
                }
                return value;
            }

            public override void Write(Utf8JsonWriter writer, byte[] value, JsonSerializerOptions options)
            {
                writer.WriteStartArray();
                foreach (byte val in value)
                {
                    writer.WriteNumberValue(val);
                }
                writer.WriteEndArray();
            }
        }

        private class SerializedSettings
        {
            public IReadOnlyDictionary<string, string>? Bugfixes { get; set; }
            public IReadOnlyDictionary<string, string>? Features { get; set; }
            public IReadOnlyDictionary<string, string>? Cheats { get; set; }
            public MenuSettings? MenuSettings { get; set; }
        }

        public static MenuSettings LoadSettings()
        {
            string path = GetSettingsPath();
            if (File.Exists(path))
            {
                SerializedSettings? settings = JsonSerializer.Deserialize<SerializedSettings>(File.ReadAllText(path), _jsonOpt);
                if (settings != null)
                {
                    if (settings.Bugfixes != null)
                    {
                        Bugfixes.Load(settings.Bugfixes);
                    }
                    if (settings.Features != null)
                    {
                        Features.Load(settings.Features);
                    }
                    if (settings.Cheats != null)
                    {
                        Cheats.Load(settings.Cheats);
                    }
                    if (settings.MenuSettings != null)
                    {
                        return settings.MenuSettings;
                    }
                }
            }
            return new MenuSettings();
        }

        public static void CommitSettings(MenuSettings menuSettings)
        {
            // sktodo: commit menu options, including save slot
            if (!Directory.Exists(_saveFolder))
            {
                Directory.CreateDirectory(_saveFolder);
            }
            var settings = new SerializedSettings
            {
                Bugfixes = Bugfixes.Commit(),
                Features = Features.Commit(),
                Cheats = Cheats.Commit(),
                MenuSettings = menuSettings
            };
            File.WriteAllText(GetSettingsPath(), JsonSerializer.Serialize(settings, _jsonOpt));
        }

        public static void Reset()
        {
            _cleanStorySave = new StorySave();
            LoadSave();
            CommitSave();
            UpdateCleanSave(force: true);
            MatchState = MatchState.InProgress;
            MatchSeconds = 0; // recomp (Gaming Hub stats)
            TransitionState = TransitionState.None;
            TransitionRoomId = -1;
            TransitionAltForm = false;
            ActivePlayers = 0;
            for (int i = 0; i < PlayerEntity.SlotCapacity; i++)
            {
                Standings[i] = 0;
                TeamStandings[i] = 0;
                ResultSlots[i] = 0;
                Points[i] = 0;
                TeamPoints[i] = 0;
                Kills[i] = 0;
                TeamKills[i] = 0;
                Deaths[i] = 0;
                TeamDeaths[i] = 0;
                Time[i] = 0;
                TeamTime[i] = 0;
                BeamDamageMax[i] = 0;
                BeamDamageDealt[i] = 0;
                DamageCount[i] = 0;
                AltDamageCount[i] = 0;
                Kills[i] = 0;
                Suicides[i] = 0;
                FriendlyKills[i] = 0;
                HeadshotKills[i] = 0;
                // a streak only ended on death or a teammate kill, so the last match's run carried into the next
                // match's first kills ("5 in a row" on a first kill)
                KillStreak[i] = 0;
                OctolithScores[i] = 0;
                OctolithDrops[i] = 0;
                OctolithStops[i] = 0;
                NodesCaptured[i] = 0;
                NodesLost[i] = 0;
                KillsAsPrime[i] = 0;
                PrimesKilled[i] = 0;
                for (int j = 0; j < 9; j++)
                {
                    BeamKills[i, j] = 0;
                }
                for (int j = 0; j < ExtraBeamSlots; j++)
                {
                    ExtraBeamKills[i, j] = 0;
                }
                BestKillStreak[i] = 0;
                ShotsFired[i] = 0;
            }
            PrimeHunter = -1;
            Teams = false;
            FriendlyFire = false;
            PointGoal = 0;
            TimeGoal = 0;
            DamageLevel = 1;
            OctolithReset = false;
            RadarPlayers = false;
            AffinityWeapons = false;
            MatchTime = -1;
            PlayerEntity.Reset();
            CamSeqEntity.Current = null;
            CameraSequence.Current = null;
            MenuPause = false;
            DialogPause = false;
            _pausingDialog = false;
            _unpausingDialog = false;
            _pausingMenu = false;
            _unpausingMenu = false;
            EscapeState = EscapeState.None;
            EscapeTimer = -1;
            EscapePaused = false;
            QueuedOctolithMessageId = -1;
            QueuedOublietteUnlockMessage = false;
        }
    }

    public class StorySave
    {
        // use jagged arrays since 2D arrays can't be serialized out of the box
        public byte[][] RoomState { get; init; } // 66 x 60
        public byte[] VisitedRooms { get; init; } = new byte[9];
        public byte[] TriggerState { get; init; } = new byte[4];
        public byte[] Logbook { get; init; } = new byte[68];
        public byte[][] EnemyEncounters { get; init; } // 9 x 8
        public int ScanCount { get; set; }
        public int EquipmentCount { get; set; }
        public int CheckpointEntityId { get; set; } = -1;
        public int CheckpointRoomId { get; set; } = -1;
        public int Health { get; set; }
        public int HealthMax { get; set; }
        public int[] Ammo { get; init; } = new int[2];
        public int[] AmmoMax { get; init; } = new int[2];
        public int[] WeaponSlots { get; init; } = new int[3];
        public ushort Weapons { get; set; }
        public uint Artifacts { get; set; }
        public ushort FoundOctoliths { get; set; }
        public ushort CurrentOctoliths { get; set; }
        public uint LostOctoliths { get; set; } = UInt32.MaxValue;
        public ushort Areas { get; set; } = 0xC; // Celestial Archives 1 & 2
        public BossFlags BossFlags { get; set; } = BossFlags.None;
        public byte[] AreaHunters { get; init; } = new byte[4];
        public byte DefeatedHunters { get; set; }
        public SaveStats Stats { get; init; } = new SaveStats();

        public StorySave()
        {
            RoomState = new byte[66][];
            for (int i = 0; i < RoomState.Length; i++)
            {
                RoomState[i] = new byte[60];
            }
            EnemyEncounters = new byte[8][];
            for (int i = 0; i < EnemyEncounters.Length; i++)
            {
                EnemyEncounters[i] = new byte[8];
            }
            PlayerValues values = Metadata.PlayerValues[0];
            Health = HealthMax = values.EnergyTank - 1;
            Ammo[0] = AmmoMax[0] = 400;
            Ammo[1] = 0;
            AmmoMax[1] = 50;
            Weapons = (ushort)(WeaponUnlockBits.PowerBeam | WeaponUnlockBits.Missile);
            if (Cheats.StartWithAllUpgrades)
            {
                Health = HealthMax = 799;
                Ammo[0] = AmmoMax[0] = 4000;
                Ammo[1] = 950;
                AmmoMax[1] = 950;
                Weapons = 0xFF;
            }
            WeaponSlots[0] = (int)BeamType.PowerBeam;
            WeaponSlots[1] = (int)BeamType.Missile;
            WeaponSlots[2] = (int)BeamType.None;
            // todo: initialize more fields
            // scan ids are ScanLog record numbers, which start at 1 (L001 = SCAN VISOR)
            UpdateLogbook(1); // SCAN VISOR
            UpdateLogbook(2); // THERMAL POSITIONER
            UpdateLogbook(3); // ARM CANNON
            UpdateLogbook(4); // POWER BEAM
            UpdateLogbook(5); // MISSILE LAUNCHER
            UpdateLogbook(6); // MORPH BALL
            UpdateLogbook(7); // MORPH BALL BOMB
            UpdateLogbook(27); // JUMP BOOTS
            UpdateLogbook(29); // CHARGE SHOT
            if (Cheats.StartWithAllOctoliths)
            {
                FoundOctoliths = CurrentOctoliths = 0xFF;
            }
        }

        public int InitRoomState(int roomId, int entityId, bool active,
            int activeState = 3, int inactiveState = 1)
        {
            if (GameState.IsFreeRoom(roomId) && entityId != -1)
            {
                if (!GameState.FreeRoomState.ContainsKey(entityId))
                {
                    GameState.FreeRoomState[entityId] = (active ? activeState : inactiveState) & 3;
                }
                return GameState.FreeRoomState[entityId] - 1;
            }
            if (entityId == -1 || roomId < 27)
            {
                return 0;
            }
            if (roomId > 92 || entityId > 239) // skdebug
            {
                return 1;
            }
            roomId -= 27;
            activeState &= 3;
            inactiveState &= 3;
            (int byteIndex, int pairIndex) = Math.DivRem(entityId, 4);
            pairIndex *= 2;
            int pairMask = 3 << pairIndex;
            if ((RoomState[roomId][byteIndex] & pairMask) == 0)
            {
                RoomState[roomId][byteIndex] &= (byte)~pairMask;
                RoomState[roomId][byteIndex] |= (byte)((active ? activeState : inactiveState) << pairIndex);
            }
            return GetRoomState(roomId + 27, entityId);
        }

        public int GetRoomState(int roomId, int entityId)
        {
            if (GameState.IsFreeRoom(roomId) && entityId != -1)
            {
                return GameState.FreeRoomState.TryGetValue(entityId, out int free) ? free - 1 : -1;
            }
            if (entityId == -1 || roomId < 27 || roomId > 92)
            {
                return 0;
            }
            if (entityId > 239) // skdebug
            {
                return 1;
            }
            roomId -= 27;
            (int byteIndex, int pairIndex) = Math.DivRem(entityId, 4);
            pairIndex *= 2;
            return ((RoomState[roomId][byteIndex] >> pairIndex) & 3) - 1;
        }

        public void SetRoomState(int roomId, int entityId, int state)
        {
            if (GameState.IsFreeRoom(roomId) && entityId != -1)
            {
                GameState.FreeRoomState[entityId] = state & 3;
                return;
            }
            if (entityId == -1 || roomId < 27 || roomId > 92 || entityId > 239)
            {
                return;
            }
            roomId -= 27;
            state &= 3;
            (int byteIndex, int pairIndex) = Math.DivRem(entityId, 4);
            pairIndex *= 2;
            int pairMask = 3 << pairIndex;
            RoomState[roomId][byteIndex] &= (byte)~pairMask;
            RoomState[roomId][byteIndex] |= (byte)(state << pairIndex);
            return;
        }

        public bool CheckVisitedRoom(int roomId)
        {
            if (roomId < 27 || roomId > 92)
            {
                return false;
            }
            roomId -= 27;
            (int byteIndex, int bitIndex) = Math.DivRem(roomId, 8);
            return (VisitedRooms[byteIndex] & (1 << bitIndex)) != 0;
        }

        public void SetVisitedRoom(int roomId)
        {
            if (roomId < 27 || roomId > 92)
            {
                return;
            }
            roomId -= 27;
            (int byteIndex, int bitIndex) = Math.DivRem(roomId, 8);
            VisitedRooms[byteIndex] |= (byte)(1 << bitIndex);
        }

        public bool CheckFoundOctolith(int areaId)
        {
            return (FoundOctoliths & (1 << areaId)) != 0;
        }

        public int CountFoundOctoliths()
        {
            int count = 0;
            for (int i = 0; i < 8; i++)
            {
                if (CheckFoundOctolith(i))
                {
                    count++;
                }
            }
            return count;
        }

        public void UpdateFoundOctolith(int areaId)
        {
            FoundOctoliths |= (ushort)(1 << areaId);
            CurrentOctoliths |= (ushort)(1 << areaId);
        }

        public bool CheckFoundArtifact(int artifactId, int modelId)
        {
            return (Artifacts & (1 << (artifactId + 3 * modelId))) != 0;
        }

        public int CountFoundArtifacts(int modelId)
        {
            int count = 0;
            for (int i = 0; i < 3; i++)
            {
                if (CheckFoundArtifact(i, modelId))
                {
                    count++;
                }
            }
            return count;
        }

        public void UpdateFoundArtifact(int artifactId, int modelId)
        {
            Artifacts |= (uint)(1 << (artifactId + 3 * modelId));
        }

        public int GetEnemyOctolithDrop(int hunter)
        {
            for (int i = 0; i < 8; i++)
            {
                if (((LostOctoliths >> (4 * i)) & 15) == hunter)
                {
                    return i;
                }
            }
            return 8;
        }

        public void UpdateLogbook(int scanId)
        {
            Debug.Assert(scanId >= 0 && scanId < 68 * 8);
            int index = scanId / 8;
            byte bit = (byte)(1 << (scanId % 8));
            if ((Logbook[index] & bit) == 0)
            {
                Logbook[index] |= bit;
                int category = Strings.GetScanEntryCategory(scanId);
                if (category < 3)
                {
                    // lore, bioform, object
                    ScanCount++;
                }
                else if (category == 3)
                {
                    // equipment
                    EquipmentCount++;
                }
            }
        }

        public bool CheckLogbook(int scanId)
        {
            Debug.Assert(scanId >= 0 && scanId < 68 * 8);
            int index = scanId / 8;
            byte bit = (byte)(1 << (scanId % 8));
            return (Logbook[index] & bit) != 0;
        }

        // a ScanLog record's scan id is its own number ("L032" = 32), not its position: the table skips numbers
        public bool CheckLogbook(StringTableEntry entry)
        {
            return Int32.TryParse(entry.Id.AsSpan(1), out int scanId) && CheckLogbook(scanId);
        }

        public int GetLogbookCount(bool unlockedOnly, params char[] categories)
        {
            IReadOnlyList<StringTableEntry> logbook = Strings.ReadStringTable(StringTables.ScanLog);
            int result = 0;
            for (int i = 0; i < logbook.Count; i++)
            {
                StringTableEntry entry = logbook[i];
                if (categories.Any(c => c == entry.Category) && (!unlockedOnly || CheckLogbook(entry)))
                {
                    result++;
                }
            }
            return result;
        }

        public int GetMaxScanCount()
        {
            // 215 = 82 lore + 58 bioform + 75 object
            return GetLogbookCount(unlockedOnly: false, 'L', 'B', 'O');
        }

        public int GetCompletionPercentage()
        {
            int maxScans = GetMaxScanCount();
            if (maxScans == 0)
            {
                return 0;
            }
            int count = ScanCount;
            for (int i = 1; i < 8; i++)
            {
                if (i == 2)
                {
                    continue;
                }
                if ((Weapons & (1 << i)) != 0)
                {
                    count++;
                }
            }
            for (int i = 0; i < 8; i++)
            {
                for (int j = 0; j < 3; j++)
                {
                    if ((Artifacts & (1 << (i * 3 + j))) != 0)
                    {
                        count++;
                    }
                }
            }
            for (int i = 0; i < 8; i++)
            {
                if ((FoundOctoliths & (1 << i)) != 0)
                {
                    count++;
                }
            }
            int etankCount = HealthMax / Metadata.PlayerValues[0].EnergyTank;
            int missileCount = (AmmoMax[1] - 50) / 100;
            int uaCount = (AmmoMax[0] - 400) / 300;
            count += etankCount + missileCount + uaCount;
            // 66 = 7 etanks + 12 missiles + 9 UA + 6 weapons + 24 artifacts + 8 Octoliths
            return 100 * count / (maxScans + 66);
        }

        public void CopyTo(StorySave other)
        {
            for (int i = 0; i < RoomState.Length; i++)
            {
                byte[] source = RoomState[i];
                Array.Copy(source, other.RoomState[i], source.Length);
            }
            for (int i = 0; i < EnemyEncounters.Length; i++)
            {
                byte[] source = EnemyEncounters[i];
                Array.Copy(source, other.EnemyEncounters[i], source.Length);
            }
            VisitedRooms.CopyTo(other.VisitedRooms, index: 0);
            TriggerState.CopyTo(other.TriggerState, index: 0);
            Logbook.CopyTo(other.Logbook, index: 0);
            other.ScanCount = ScanCount;
            other.EquipmentCount = EquipmentCount;
            other.CheckpointEntityId = CheckpointEntityId;
            other.CheckpointRoomId = CheckpointRoomId;
            other.Health = Health;
            other.HealthMax = HealthMax;
            Ammo.CopyTo(other.Ammo, index: 0);
            AmmoMax.CopyTo(other.AmmoMax, index: 0);
            WeaponSlots.CopyTo(other.WeaponSlots, index: 0);
            other.Weapons = Weapons;
            other.Artifacts = Artifacts;
            other.Artifacts = Artifacts;
            other.FoundOctoliths = FoundOctoliths;
            other.CurrentOctoliths = CurrentOctoliths;
            other.LostOctoliths = LostOctoliths;
            other.Areas = Areas;
            other.BossFlags = BossFlags;
            AreaHunters.CopyTo(other.AreaHunters, index: 0);
            other.DefeatedHunters = DefeatedHunters;
        }

        public class SaveStats
        {
            public uint HunterKills { get; set; }
            public uint Deaths { get; set; }
            public uint EnemyHunterDeaths { get; set; }
            // todo: this should probably be stored globally and not deleted along with the save slot
            public uint EnemyKills { get; set; }
            // seconds spent in Gorea 1's and Gorea 2's rooms (story +0x1094 / +0x1098; ModeStateAdventure)
            public float Gorea1Time { get; set; }
            public float Gorea2Time { get; set; }
        }
    }
}
