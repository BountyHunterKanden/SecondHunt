using System;
using System.Collections.Generic;
using MphRead.Formats;
using MphRead.Hud;
using MphRead.Text;

namespace MphRead.Entities
{
    // recomp (owner 2026-11-15/16, the custom HUD editor's P3 styles: "every element that is informative should have a a
    // couple different versions. a smaller one, and then a bare bones minimal one"): what each HUD part shows, for a host
    // that draws its own versions of the parts (MphRecomp.App Hud/HudStyleArt.cs). Read only: nothing here changes the
    // player, the HUD's timers or the match, so the sim, replays and netplay are the same with or without it.
    public partial class PlayerEntity
    {
        public struct HostHudState
        {
            public int Health, HealthMax, EnergyTank;
            public bool Tanks;              // the campaign's tanks (a match has two bars: 0-99 and 100-199)
            public bool AmmoShown;          // the weapon uses ammo (the game draws the ammo bar)
            public int Ammo, AmmoMax, AmmoType;
            public int Missiles, MissilesMax;  // the MISSILES part (PlayerHud HostMissilesOwn): shots left, most
            public bool MissilesInHand;        // the missiles are the weapon in hand (SPLIT MISSILES marks which part is)
            public BeamType Weapon;
            public string? WeaponIconFile;  // this hunter's hud_weaponicon (its own colours: the game's per-hunter recolour)
            public bool HasBombs, HasBoost, BoostReady;
            public int Bombs;               // 0-3 left
            public float DoubleDamage, Cloak; // seconds left (0: none)
            public float EscapeTime;        // seconds (-1: no escape)
            public string ScoreLabel, ScoreText; // the mode's score (POINTS 3 / 7)
            public float MatchTime;         // seconds left (-1: no time limit)
            public float DroneBurst, DroneLaser; // 1 = ready, 0..1 refilling, -1 = in use
            public bool DronesSwapped;
            // the modes' own parts (owner 2026-11-29: MATCH INFO split into POINTS, CONTROL POINTS and the rest)
            public int Nodes, NodeStates, NodesHeld; // CONTROL POINTS: how many, 2 bits each (0 nobody, 1 theirs, 2 ours), ours
            public float Capture;                    // CAPTURE PROGRESS: 0..1 (-1: not capturing)
            public float Octolith;                   // OCTOLITH: 1 carried, 0.5 a teammate's, 0 none
            public bool PrimeHunter;                 // PRIME HUNTER: you are
        }

        // the last target / opponent health bar drawn (PlayerHud.cs DrawTargetHealthbar, DrawOpponent)
        public struct HostHudBar
        {
            public string Name;
            public int Current, Max, Low;
        }

        private HostHudBar _hostTargetBar, _hostOpponentBar;
        public HostHudBar HostTargetBar => _hostTargetBar;
        public HostHudBar HostOpponentBar => _hostOpponentBar;

        public void HostHudRead(ref HostHudState s)
        {
            s.Health = _health;
            s.HealthMax = _healthMax;
            s.EnergyTank = Values.EnergyTank;
            s.Tanks = GameState.SinglePlayer;
            WeaponInfo info = HostAmmoInfo();
            s.Weapon = CurrentWeapon;
            s.MissilesInHand = CurrentWeapon == BeamType.Missile;
            // SPLIT MISSILES (HostMissilesOwn: the missiles are the MISSILES part's): missiles in hand leave AMMO on the beam
            // used before them, its icon and its ammo, until another beam is picked (owner 2026-11-30)
            bool lastBeam = HostMissilesOwn && CurrentWeapon == BeamType.Missile && PreviousWeapon != BeamType.Missile
                && PirateBlaster.IsPlayerBeam(PreviousWeapon);
            if (lastBeam)
            {
                s.Weapon = PreviousWeapon;
                info = PirateBlaster.Info(PreviousWeapon);
            }
            s.WeaponIconFile = _hudObjects?.WeaponIcon;
            s.AmmoShown = info != null && info.AmmoCost != 0 && (lastBeam || _ammoBarMeter?.BarInst.Enabled == true) && !HostAmmoIsMissiles(info);
            WeaponInfo missile = Weapons.Current[(int)BeamType.Missile];
            int cost = Math.Max(1, (int)missile.AmmoCost);
            s.Missiles = HostAmmoAmount(missile) / cost;
            s.MissilesMax = Math.Max(1, _ammoMax[missile.AmmoType] / cost);
            if (s.AmmoShown)
            {
                s.AmmoType = info!.AmmoType;
                s.Ammo = HostAmmoAmount(info) / info.AmmoCost;
                s.AmmoMax = Math.Max(1, _ammoMax[info.AmmoType] / info.AmmoCost);
            }
            s.HasBombs = _abilities.TestFlag(AbilityFlags.Bombs) && Hunter != Hunter.Kanden;
            s.HasBoost = _abilities.TestFlag(AbilityFlags.Boost);
            s.BoostReady = _altAttackCooldown == 0;
            s.Bombs = _bombAmmo;
            s.DoubleDamage = _doubleDmgTimer / 60f; // (900 * 2 frames at 60 = 30 s)
            s.Cloak = _cloakTimer > 0 && Flags2.TestFlag(PlayerFlags2.Cloaking) ? _cloakTimer / 60f : 0;
            s.EscapeTime = GameState.SinglePlayer ? GameState.EscapeTimer : -1;
            s.MatchTime = GameState.Multiplayer ? GameState.MatchTime : -1;
            s.ScoreLabel = "";
            s.ScoreText = "";
            if (GameState.Multiplayer)
            {
                int id = GameState.Mode switch
                {
                    GameMode.Battle or GameMode.BattleTeams => 212,
                    GameMode.Survival or GameMode.SurvivalTeams => 213,
                    _ => -1,
                };
                s.ScoreLabel = id >= 0 ? Strings.GetHudMessage(id) : GameState.Mode switch
                {
                    GameMode.Bounty or GameMode.BountyTeams or GameMode.Capture => "OCTOLITHS",
                    GameMode.Nodes or GameMode.NodesTeams => "NODES",
                    GameMode.PrimeHunter => "PRIME TIME",
                    GameMode.Defender or GameMode.DefenderTeams => "TIME",
                    _ => "",
                };
                s.ScoreText = SlotIndex >= 0 ? FormatModeScore(SlotIndex) : "";
            }
            bool standIn = _scene.HostHudStandIn; // (the menu HUD editor's view: stand-ins, Scene.HostHudStandIn)
            if (standIn && s.DoubleDamage <= 0) s.DoubleDamage = 30;
            if (standIn && s.Cloak <= 0) s.Cloak = 30;
            bool nodes = GameState.Mode is GameMode.Nodes or GameMode.NodesTeams;
            s.Nodes = nodes ? _hostNodeCount : 0;
            s.NodeStates = nodes ? _hostNodeStates : 0;
            s.NodesHeld = nodes ? _hostNodesHeld : 0;
            s.Capture = !nodes ? -1 : _nodesHudState == 1 ? _nodesProgressAmount / 40f : standIn ? 0.6f : -1;
            s.Octolith = 0;
            if (GameState.IsOctolithMode)
            {
                if (OctolithFlag != null || standIn) s.Octolith = 1;
                else if (GameState.Teams)
                {
                    foreach (OctolithFlagEntity flag in _scene.GetOctolithFlagEntities())
                    {
                        if (flag.Carrier != null && flag.Carrier.TeamIndex == TeamIndex) { s.Octolith = 0.5f; break; }
                    }
                }
            }
            s.PrimeHunter = GameState.Mode == GameMode.PrimeHunter && (_hudIsPrimeHunter || standIn);
            s.DronesSwapped = HostDroneDialsSwapped;
            s.DroneBurst = _droneFireState != 0 ? -1 : 1 - Math.Clamp(_droneCooldown / (float)_droneBurstWaitFrames, 0, 1);
            s.DroneLaser = _droneLaserFrame >= 0 ? -1 : 1 - Math.Clamp(_droneLaserWait / (float)_droneLaserWaitFrames, 0, 1);
        }

        // the weapon whose ammo the HUD shows: the one held, or in the menu HUD editor's view (Scene.HostHudStandIn) with a
        // weapon that uses none (the Power Beam at a spawn), the Volt Driver's universal ammo as AMMO's stand-in (owner
        // 2026-11-29: "it seems ammo is not an element that can be edited")
        private WeaponInfo HostAmmoInfo()
        {
            WeaponInfo info = EquipInfo.Weapon;
            if (_scene.HostHudStandIn && (info == null || info.AmmoCost == 0)) return Weapons.Current[(int)BeamType.VoltDriver];
            return info!;
        }

        // that weapon's ammo (the stand-in's: full)
        private int HostAmmoAmount(WeaponInfo info)
        {
            int amount = _ammo[info.AmmoType];
            return amount == 0 && _scene.HostHudStandIn ? _ammoMax[info.AmmoType] : amount;
        }

        // CONTROL POINTS as DrawNodesIcons drew them this frame (PlayerHud.cs; read by HostHudRead)
        private int _hostNodeCount, _hostNodeStates, _hostNodesHeld;

        private void HostNodesBegin()
        {
            _hostNodeCount = _hostNodeStates = _hostNodesHeld = 0;
        }

        private void HostNoteNode(int frame, bool ours)
        {
            if (_hostNodeCount < 15)
            {
                int state = frame == 4 ? 2 : frame == 2 ? 1 : 0;
                _hostNodeStates |= state << (_hostNodeCount * 2);
            }
            _hostNodeCount++;
            if (ours) _hostNodesHeld++;
        }

        // the menu HUD editor's view has no room, so no nodes: three stand-ins (ours, nobody's, theirs) where DrawNodesIcons
        // puts three, and its NODES line
        private void HostDrawStandInNodes()
        {
            int[] frames = { 4, 0, 2 };
            float startX = (16 * frames.Length / 2) - 12;
            float posX = 0;
            for (int i = 0; i < frames.Length; i++)
            {
                _nodesInst.PositionX = (_hudObjects.NodeIconPosX + startX - posX + _objShiftX) / 256f;
                _nodesInst.PositionY = (_hudObjects.NodeIconPosY - 8 + _objShiftY) / 192f;
                _nodesInst.SetIndex(frames[i], _scene);
                _scene.DrawHudObject(_nodesInst);
                HostNoteNode(frames[i], ours: i == 0);
                posX += 16;
            }
            string text = Strings.GetHudMessage(8); // NODES
            DrawText2D(_hudObjects.NodeTextPosX + _objShiftX, _hudObjects.NodeTextPosY + _objShiftY, Align.Center, 0, text);
        }

        // where this mode's parts go when they show (DS pixels: the anchor X / Y; align 0 left, 1 right, 2 centred; width
        // and height in DS pixels of height), from this hunter's HUD layout: the HUD editor's boxes for the parts not drawn
        // yet (a pickup not held, the clock that shows only over the scoreboard...), so the pause's editor can still pick
        // them. Approximate: the real box replaces it once the part draws
        public void HostHudSpots(List<(string Id, float X, float Y, int Align, float W, float H)> into)
        {
            into.Clear();
            if (_hudObjects == null) return;
            float sx = _objShiftX, sy = _objShiftY;
            HudObjects o = _hudObjects;
            // MESSAGES: the kill line's spot (owner 2026-11-29: "make it editable in the editor"; messages come and go)
            into.Add(("messages", 128, HostMessageY, 2, 140, 8));
            // RETICLE and IMPERIALIST RETICLE: the one not up now, at the screen's centre (the game's own sizes; owner
            // 2026-11-29 "the imp reticle needs to be specifically editable ... in the hud editor")
            if (_targetCircleObj != null && _sniperCircleObj != null)
            {
                into.Add(("reticle", 128, 96 - _targetCircleObj.Height / 2f, 2, _targetCircleObj.Width, _targetCircleObj.Height));
                into.Add(("sniper", 128, 96 - _sniperCircleObj.Height / 2f, 2, _sniperCircleObj.Width, _sniperCircleObj.Height));
            }
            // AMMO: the bar (DrawMeter: 8 px tiles stacked up from the bar's spot), while the Power Beam is held
            if (_ammoBarMeter != null)
            {
                int tiles = (_ammoBarMeter.Length + 7) / 8;
                float bw = _ammoBarMeter.BarInst?.Width ?? 8;
                into.Add(("ammo", o.AmmoBarPosX + sx, o.AmmoBarPosY + sy - (tiles - 1) * 8, 0, bw, tiles * 8));
                (float mx, float my) = HostMissilesSpot();
                into.Add(("missiles", mx, my - (tiles - 1) * 8, 0, bw, tiles * 8));
            }
            if (GameState.Multiplayer)
            {
                int align = o.ScoreAlign == Align.Left ? 0 : o.ScoreAlign == Align.Right ? 1 : 2;
                into.Add(("points", o.ScorePosX + sx, o.ScorePosY + sy, align, 44, 17));
                (float tx, float ty) = HostClockSpot();
                into.Add(("timer", tx, ty, 1, 28, 18));
                if (GameState.IsOctolithMode) into.Add(("octolith", o.OctolithPosX + sx, o.OctolithPosY + sy, 0, 16, 16));
                if (GameState.Mode == GameMode.PrimeHunter) into.Add(("primehunter", o.PrimePosX - 16 + sx, o.PrimePosY - 16 + sy, 0, 32, 32));
                if (GameState.Mode is GameMode.Nodes or GameMode.NodesTeams)
                {
                    into.Add(("nodes", o.NodeIconPosX + sx, o.NodeIconPosY - 8 + sy, 2, 48, 20));
                    into.Add(("capture", 128, 133, 2, 44, 18));
                }
                into.Add(("doubledamage", o.DblDmgPosX - 16 + sx, o.DblDmgPosY - 16 + sy, 0, 32, 32));
                into.Add(("cloak", o.CloakPosX - 16 + sx, o.CloakPosY - 16 + sy, 0, 32, 32));
                into.Add(("opponent", 128, o.EnemyHealthPosY - 4 + sy, 2, 72, 14));
            }
            else
            {
                into.Add(("escape", 128, 180, 2, 52, 9));
                into.Add(("target", 128, o.EnemyHealthPosY - 4 + sy, 2, 72, 14));
            }
        }

        // the HUD messages showing now (text, alpha), top to bottom
        public void HostHudMessages(List<(string Text, float Alpha, float Y)> into)
        {
            into.Clear();
            for (int i = 0; i < _hudMessageQueue.Count; i++)
            {
                HudMessage message = _hudMessageQueue[i];
                if (message.Lifetime <= 0 || (GameState.DialogPause && message.DialogHide)) continue;
                int length = Array.IndexOf(message.Text, '\0');
                string text = new string(message.Text, 0, length < 0 ? message.Text.Length : length).Trim();
                if (text.Length > 0) into.Add((text, message.Alpha, message.Position.Y));
            }
            if (into.Count == 0 && _scene.HostHudStandIn) into.Add((HostStandInMessage, 1, HostMessageY)); // (the menu editor's stand-in)
            into.Sort((a, b) => a.Y.CompareTo(b.Y));
        }

        // the hunter's HUD colour (the Prime HUD's line colour: its energy bar's main bright colour), once the HUD is set up
        private ColorRgba _hostHudColor;
        private HudObjects? _hostHudColorFor;
        public ColorRgba HostHudColor
        {
            get
            {
                if (_hudObjects == null) return new ColorRgba((byte)127, (byte)255, (byte)127, (byte)255);
                if (!ReferenceEquals(_hostHudColorFor, _hudObjects))
                {
                    _hostHudColorFor = _hudObjects;
                    _hostHudColor = PrimeHudLineColor();
                }
                return _hostHudColor;
            }
        }
    }
}
