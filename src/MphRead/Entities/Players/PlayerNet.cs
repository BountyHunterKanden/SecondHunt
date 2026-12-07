using System;
using MphRead.Formats.Culling;
using OpenTK.Mathematics;

namespace MphRead.Entities
{
    // Network play (MphRecomp's multiplayer host). A remote human seat is fed by the host every frame -- its buttons
    // through its own Controls.*.HostDown, its view through an ABSOLUTE yaw/pitch target that ProcessHostInput turns
    // into this frame's aim delta. Absolute targets can't drift when a packet is lost: any error is gone next frame.
    // Nothing here does anything unless the host marks a seat HostRemote.
    public partial class PlayerEntity
    {
        public bool HostRemote { get; set; }

        // the remote player's view: yaw in degrees (the gun vector's heading, atan2(x, z)) and pitch in the game's own
        // aim units (_aimY, degrees, clamped by the game); only applied while the epoch matches (see NetAimEpoch)
        public float HostRemoteYaw { get; set; }
        public float HostRemotePitch { get; set; }
        public int HostRemoteAimEpoch { get; set; } = -1;

        // bumps whenever the game re-aims the player itself (spawn, respawn, teleport): a client's target from before
        // that is stale and is ignored until the client adopts the new view and echoes the new epoch
        public int NetAimEpoch { get; private set; }

        // Fruity P4 (NetPlayerLifecycle's LifeId, docs/FRUITY_PORT.md): bumps at each spawn only (never 0), sent in the
        // snapshot's lives block; a device stamps its inputs with the life it sees, and the host drops inputs stamped with
        // a life the seat no longer has (NetMatchSession.Lives.cs)
        public ushort NetLifeId { get; private set; }

        public float NetYaw => MathHelper.RadiansToDegrees(MathF.Atan2(_gunVec1.X, _gunVec1.Z));
        public float NetPitch => _aimY;
        public Vector3 NetAimVector => _gunVec1;

        // host aim deltas (mouse units, as HostAimX/Y) that move the current aim onto the remote target this frame;
        // mirrors UpdateAimX/Y: degrees = -delta / 4 * sensitivity (zoomed sensitivity scales with the FOV: ZoomAimFactor)
        private (float X, float Y) HostRemoteAimDelta()
        {
            if (HostRemoteAimEpoch != NetAimEpoch)
            {
                return (0, 0);
            }
            float sensitivity = ZoomAimFactor();
            float yaw = HostRemoteYaw - NetYaw;
            yaw -= 360 * MathF.Floor((yaw + 180) / 360); // shortest way round
            float pitch = HostRemotePitch - _aimY;
            // the wire quantises the target (~0.006 deg yaw, 0.01 deg pitch): once there, send nothing, or the
            // residual would count as input every frame and keep the idle sway from ever starting
            if (MathF.Abs(yaw) < 0.02f)
            {
                yaw = 0;
            }
            if (MathF.Abs(pitch) < 0.02f)
            {
                pitch = 0;
            }
            if (Controls.InvertAimX)
            {
                yaw = -yaw;
            }
            if (Controls.InvertAimY)
            {
                pitch = -pitch;
            }
            return (-4 * yaw / sensitivity, -4 * pitch / sensitivity);
        }

        // ---- match client: this scene mirrors a host ----

        // Set on a match client: damage only ever comes from the host (NetApply), never from this scene's own beams,
        // bombs or hazards.
        public static bool NetClient { get; set; }
        // recomp: set by the client's match loop while a switch made on this device waits for the host (0.2.0)
        public static bool NetWeaponPending { get; set; }
        private bool _netPrevAltForm; // recomp: the last applied snapshot's alt form (Weavel's split cost, NetApply)
        private int _netMergeAheadFrames; // recomp: snapshots in a row still showing Weavel's drone after this device merged
        private static bool _netApplyingDamage;
        private static bool _netHeadShown; // recomp: this device's prediction already showed the hit's HEADSHOT! (NetApply)
        public static bool NetDamageAllowed => !NetClient || _netApplyingDamage;
        // recomp (11-24, Discord "says i was killed but still alive"): host hits replayed here whose death differs from the
        // host's (killed here while alive there, or the other way; the damage level was applied a second time); the tests
        // fail past 0 (-onlinetest FALSEDEATHS)
        public static int NetFalseDeaths { get; set; }
        // (11-25) host hits replayed here that split Weavel's damage with his turret a second time, and the turret deaths
        // that caused here (-onlinetest TURRETSPLITS)
        public static int NetTurretSplits { get; set; }
        public static int NetTurretDeaths { get; set; }
        // (11-27, owner's online match: a turret killed on the host stayed up here until Weavel unmorphed) the host's word
        // on this seat as last applied: its turret up (online extras) and its alt form; -onlinetest GHOSTTURRETS checks a
        // turret up here against them
        public bool NetHostTurretUp { get; private set; }
        public bool NetHostAltForm => _netPrevAltForm;
        // host: PlayerNetState.Turret for the snapshot (not in NetCapture: see there)
        public byte NetTurretFlag => Flags2.TestFlag(PlayerFlags2.Halfturret) ? PlayerNetState.Turret : (byte)0;

        // the buttons that were down this frame, the same for bots and humans (bots set their Controls too)
        public ushort NetControlBits()
        {
            PlayerControls c = Controls;
            int bits = 0;
            if (c.MoveUp.IsDown || c.RollUp.IsDown) bits |= NetControls.Up;
            if (c.MoveDown.IsDown || c.RollDown.IsDown) bits |= NetControls.Down;
            if (c.MoveLeft.IsDown || c.RolltLeft.IsDown) bits |= NetControls.Left;
            if (c.MoveRight.IsDown || c.RollRight.IsDown) bits |= NetControls.Right;
            if (c.Shoot.IsDown) bits |= NetControls.Shoot;
            if (c.Jump.IsDown) bits |= NetControls.Jump;
            if (c.Morph.IsDown) bits |= NetControls.Morph;
            if (c.Boost.IsDown) bits |= NetControls.Boost;
            if (c.AltAttack.IsDown) bits |= NetControls.AltAttack;
            if (c.Zoom.IsDown) bits |= NetControls.Zoom;
            return (ushort)bits;
        }

        private const int NetFhChargeBit = 1 << 8; // First Hunt: the Power Beam / Volt Driver / Missile charges, bits 8-10

        public PlayerNetState NetCapture()
        {
            int weapons = 0;
            for (int i = 0; i < 14; i++) // recomp: 0-8 + bit 11 (the Pirate Blaster) + bit 13 (the Paralyzer); 9-10 are never held
            {
                if (_availableWeapons[i])
                {
                    weapons |= 1 << i;
                }
            }
            if (HostFirstHunt) // recomp: First Hunt's charges (a second pickup) ride in bits 8-10, never held there
            {
                for (int i = 0; i < 3; i++)
                {
                    if (_availableCharges[i]) weapons |= NetFhChargeBit << i;
                }
            }
            return new PlayerNetState
            {
                Flags = (byte)((LoadFlags.TestFlag(LoadFlags.Active) ? PlayerNetState.Active : 0)
                    | (LoadFlags.TestFlag(LoadFlags.Spawned) ? PlayerNetState.Spawned : 0)
                    | (IsAltForm ? PlayerNetState.AltForm : 0)),
                Position = Position,
                Speed = Speed,
                Facing = _facingVector,
                Up = _upVector,
                Yaw = NetYaw,
                Pitch = NetPitch,
                AimEpoch = (byte)NetAimEpoch,
                LifeId = NetLifeId,
                Health = (ushort)Math.Max(_health, 0),
                Weapon = (sbyte)CurrentWeapon,
                Weapons = (ushort)weapons,
                Ammo0 = (short)_ammo[0],
                Ammo1 = (short)_ammo[1],
                Controls = NetControlBits(),
                LastAttacker = NetLastAttacker,
                LastBeam = (sbyte)((int)NetLastBeam | (NetLastDrone ? NetDroneBeamBit : 0) | (NetLastTurret ? NetTurretBeamBit : 0)
                    | (NetLastCharged ? NetChargedBeamBit : 0)),
                LastFlags = (byte)NetLastFlags,
                // the ragdoll's launch while dead (the snapshot's throws block: a guest's body falls exactly as here)
                HasThrow = _health == 0 && NetThrowSet,
                ThrowSpeed = NetThrowSpeed,
                ThrowPush = NetThrowPush,
                // the pose its ragdoll started from and, once the host's lies still, where (the ragdolls block)
                HasDeathPose = _health == 0 && NetDeathPoseSet,
                DeathPose = NetDeathPoseNow
            };
        }

        // the last hit this player took (host): who, with what, how -- a client's kill messages need them
        public sbyte NetLastAttacker { get; private set; } = -1;
        public BeamType NetLastBeam { get; private set; } = BeamType.Platform;
        public DamageFlags NetLastFlags { get; private set; }
        // the hit was the Scout Drone's (its blaster shots or laser): the kill message says (SENTRY DRONE). It rides in
        // LastBeam's 0x40 bit (beams are 0..13, Platform = no beam, -1 none) so the snapshot layout stays as it was
        public bool NetLastDrone { get; private set; }
        private const int NetDroneBeamBit = 0x40;
        private static bool _netDamageDrone;
        // the hit was Shooting Gallery's turret's (shots or entry kill): (HEAVY TURRET), in LastBeam's 0x20 bit the same way
        public bool NetLastTurret { get; private set; }
        private const int NetTurretBeamBit = 0x20;
        private static bool _netDamageTurret;
        // the hit was a charged shot: a client's ragdoll twitches for a charged Volt Driver kill (PlayerRagdoll.cs), in
        // LastBeam's 0x10 bit the same way (owner 2026-11-09, "I want this to happen online")
        public bool NetLastCharged { get; private set; }
        private const int NetChargedBeamBit = 0x10;
        private static bool _netDamageCharged;
        private static PlayerEntity? _netDamageAttacker;
        private static BeamType _netDamageBeam = BeamType.Platform;

        private void NetRecordHit(PlayerEntity? attacker, BeamProjectileEntity? beam, DamageFlags flags)
        {
            NetLastAttacker = (sbyte)(attacker?.SlotIndex ?? -1);
            NetLastBeam = beam?.Beam ?? BeamType.Platform;
            NetLastDrone = DroneHit(attacker, beam);
            NetLastTurret = TurretHit(beam);
            NetLastCharged = beam != null && beam.Flags.TestFlag(BeamFlags.Charged);
            NetLastFlags = flags & (DamageFlags.Headshot | DamageFlags.Burn | DamageFlags.Deathalt | DamageFlags.Halfturret);
        }

        // no last hit: a rejoin, and Weavel's split (HalfturretEntity.Initialize), whose health cost isn't a hit; a client
        // that took that drop as damage would credit the last attacker again (its opponent health box, owner 2026-10-31)
        internal void NetClearLastHit()
        {
            NetLastAttacker = -1;
            NetLastBeam = BeamType.Platform;
            NetLastDrone = false;
            NetLastTurret = false;
            NetLastCharged = false;
            NetLastFlags = 0;
        }

        private int _netFormMismatch;
        private int _netWeaponMismatch;

        // Brings this (client-side) player to the host's state. Damage, death and respawn go through the game's own
        // TakeDamage / Spawn so the flash, sounds, death and spawn effects play; then the host's exact numbers win.
        // pose: false for the local player unless it drifted past poseTolerance (it runs on its own input).
        // returns true when the pose was moved onto the host's
        public bool NetApply(in PlayerNetState s, bool pose, float poseTolerance = 0)
        {
            if ((s.Flags & PlayerNetState.Active) == 0 || !LoadFlags.TestFlag(LoadFlags.Active))
            {
                return false;
            }
            // recomp: Weavel's split (the Trooper's Scout Drone) takes half the health as a cost, not a hit: the snapshot it
            // first shows in alt form in isn't replayed as damage (no flinch, hurt sound or flash; 0.2.0 owner report)
            bool altNow = (s.Flags & PlayerNetState.AltForm) != 0;
            bool split = altNow && !_netPrevAltForm && Hunter == Hunter.Weavel && s.Health > 0 && _health - s.Health <= _health / 2 + 1;
            _netPrevAltForm = altNow;
            // recomp: and the merge: a seat that merged here ahead of the host (its own input) has its health back while the
            // host's snapshots still show the drone for a round trip: not a hit either (no hurt flash or sound; 0.2.0 owner
            // report); at most ~0.5 s, so a host that never merged still wins
            // (merged here: ExitAltForm took the half back and cleared Halfturret; the unmorph still counts as alt form)
            bool mergedHere = Hunter == Hunter.Weavel && !Flags2.TestFlag(PlayerFlags2.Halfturret)
                && (!IsAltForm || Flags1.TestFlag(PlayerFlags1.Unmorphing));
            // (the counts here are 30 Hz snapshots' worth: NetApplyTicks / NetApplyScale, PlayerNetPosition.cs)
            bool mergedAhead = altNow && mergedHere && s.Health < _health && _netMergeAheadFrames < 30 * NetApplyScale;
            _netMergeAheadFrames = altNow && mergedHere ? _netMergeAheadFrames + NetApplyTicks : 0;
            NetOmegaShotBeforeDeath(s, HostFirstHunt ? s.Weapons & (NetFhChargeBit - 1) : s.Weapons); // recomp (PlayerNetConfirm.cs)
            if (split || mergedAhead)
            {
            }
            else if (s.Health < _health && (s.Flags & PlayerNetState.Spawned) == 0 && s.Health == 0)
            {
                // the host set this seat up afresh (it rejoined: no health, not spawned yet) while it still lives here
                // (the local seat isn't taken out and back in): no death, no kill message; it waits for the host's
                // spawn like the seat there (release 0.2.0 F1: "X killed you" on a rejoin)
                _health = 0;
                LoadFlags &= ~LoadFlags.Spawned;
            }
            else if (s.Health < _health)
            {
                _netApplyingDamage = true;
                _netDamageAttacker = s.LastAttacker >= 0 && s.LastAttacker < MaxPlayers ? Players[s.LastAttacker] : null;
                _netDamageDrone = s.LastBeam >= 0 && (s.LastBeam & NetDroneBeamBit) != 0;
                _netDamageTurret = s.LastBeam >= 0 && (s.LastBeam & NetTurretBeamBit) != 0;
                _netDamageCharged = s.LastBeam >= 0 && (s.LastBeam & NetChargedBeamBit) != 0;
                _netDamageThrow = s.HasThrow ? (s.ThrowSpeed, s.ThrowPush) : null;
                _netDeathPose = s.HasDeathPose ? s.DeathPose : null;
                _netDamageBeam = (BeamType)(s.LastBeam >= 0
                    ? s.LastBeam & ~(NetDroneBeamBit | NetTurretBeamBit | NetChargedBeamBit) : s.LastBeam);
                if (_netDamageBeam == BeamType.OmegaCannon) _netDamageAttacker?.NetOmegaBlastDue(); // recomp (PlayerNetConfirm.cs)
                // recomp: this device's own hits it already showed (PlayerNetPredict.cs): no second flash or HEADSHOT!
                (bool predicted, bool predictedHead) = NetConfirmPredicted(_health - s.Health);
                ushort flashBefore = _timeSinceDamage;
                DamageFlags netFlags = DamageFlags.IgnoreInvuln | (DamageFlags)s.LastFlags;
                // (only the HEADSHOT! message is skipped: the flag stays, so a killing headshot still reads YOUR HEADSHOT
                // KILLED %s! and counts as a headshot kill; owner 2026-11-04, it read YOU KILLED %s! on guests)
                _netHeadShown = predictedHead;
                try
                {
                    TakeDamage((uint)(_health - s.Health), netFlags, direction: null, source: null);
                    if (predicted && _health > 0) _timeSinceDamage = flashBefore;
                    if (_health == 0 && s.Health > 0 || _health > 0 && s.Health == 0)
                    {
                        NetFalseDeaths++;
                        Console.WriteLine(_health == 0 ? $"[net] seat {SlotIndex} {Hunter} died here but lives on the host ({s.Health} health)"
                            : $"[net] seat {SlotIndex} {Hunter} died on the host but not here ({_health} health left here)");
                    }
                }
                finally
                {
                    _netApplyingDamage = false;
                    _netHeadShown = false;
                    _netDamageAttacker = null;
                    _netDamageDrone = false;
                    _netDamageTurret = false;
                    _netDamageCharged = false;
                    _netDamageThrow = null;
                    _netDeathPose = null;
                }
            }
            else if (s.Health > 0 && _health == 0 && (s.Flags & PlayerNetState.Spawned) != 0)
            {
                Spawn(s.Position, s.Facing, s.Up, NetSpawnNodeRef(_scene, s.Position), respawn: true);
                pose = true;
            }
            // recomp: (the local seat split ahead of the host: its older snapshot doesn't put the cost back)
            if ((_health > 0 || s.Health == 0) && !(s.Health > _health && !altNow && Flags2.TestFlag(PlayerFlags2.Halfturret)) && !mergedAhead)
            {
                _health = s.Health;
            }
            // recomp: the host's body at rest, for this device's body to ease onto (PlayerRagdollNet.cs)
            if (NetClient && !NetRagdollRest && _health == 0 && s.HasDeathPose && s.DeathPose.HasRest)
            {
                NetRestFromHost(s.DeathPose);
            }
            int gained = 0;
            int heldBits = HostFirstHunt ? s.Weapons & (NetFhChargeBit - 1) : s.Weapons;
            bool omegaSpent = _availableWeapons[BeamType.OmegaCannon] && (heldBits & (1 << (int)BeamType.OmegaCannon)) == 0;
            for (int i = 0; i < 14; i++) // recomp: + the Pirate Blaster (bit 11) + the Paralyzer (bit 13)
            {
                bool held = (heldBits & (1 << i)) != 0;
                if (held && !_availableWeapons[i])
                {
                    gained |= 1 << i;
                }
                _availableWeapons[i] = held;
            }
            NetWeaponsGained(gained); // recomp: their charge (PlayerNetConfirm.cs)
            // recomp (11-13): the snapshot has no weapon slots, so an Omega Cannon the confirmed pickup here didn't put in the
            // third slot (one it missed, or one picked up firing the third slot's weapon: vanilla puts it nowhere) was
            // in no slot here while the host had it there for the affinity button and the touch icon
            if (NetClient && this == Main && _availableWeapons[BeamType.OmegaCannon] && _weaponSlots[2] != BeamType.OmegaCannon)
            {
                _weaponSlots[2] = BeamType.OmegaCannon;
            }
            if (HostFirstHunt)
            {
                for (int i = 0; i < 3; i++)
                {
                    _availableCharges[i] = (s.Weapons & (NetFhChargeBit << i)) != 0;
                }
            }
            _ammo[0] = s.Ammo0;
            _ammo[1] = s.Ammo1;
            // recomp: the host's snapshot drops the Omega Cannon after its shot (the client leaves that unequip to the host:
            // PlayerInput.cs): replay it here so the third slot and the next weapon match the host's. (11-13) A puppet keeps
            // it until its relayed shot has run here (PlayerNetConfirm.cs NetOmegaHold)
            bool omegaHeld = false;
            if (omegaSpent && NetClient && CurrentWeapon == BeamType.OmegaCannon && _health > 0 && s.Health > 0)
            {
                _availableWeapons[BeamType.OmegaCannon] = true;
                omegaHeld = this != Main && NetOmegaHold();
                if (omegaHeld)
                {
                    WeaponInfo omega = Weapons.Current[(int)BeamType.OmegaCannon];
                    _ammo[omega.AmmoType] = Math.Max(_ammo[omega.AmmoType], omega.AmmoCost); // (the snapshot's is after the shot)
                }
                else
                {
                    UnequipOmegaCannon();
                }
            }
            else
            {
                _netOmegaSpentFrame = -1;
            }
            // a puppet takes the host's weapon at once; the local player's own switch reaches the host a round trip
            // later, so only a mismatch that outlasts that is corrected
            if (s.Weapon >= 0 && s.Weapon != (sbyte)CurrentWeapon && _health > 0 && !omegaHeld)
            {
                // recomp: nothing asked of the host from here: its weapon (pickup auto-equip, empty switch) is taken at once.
                // (11-13) NetWeaponPending is the local player's select: a puppet (smoothed: no pose) doesn't wait for it
                if (pose || this != Main || !NetWeaponPending || (_netWeaponMismatch += NetApplyTicks) > 30 * NetApplyScale)
                {
                    // recomp: the host's empty switch (this device leaves it to the host: PlayerProcess.cs) brings its
                    // AMMO DEPLETED! here, as the switch would have locally (owner report, 0.3.7: not always showing)
                    if (NetClient && IsMainPlayer && PirateBlaster.IsPlayerBeam(CurrentWeapon) && CurrentWeapon != BeamType.OmegaCannon)
                    {
                        WeaponInfo was = PirateBlaster.Info(CurrentWeapon);
                        int wasAmmo = _ammo[was.AmmoType];
                        if (wasAmmo >= 0 && wasAmmo < was.AmmoCost)
                        {
                            ShowNoAmmoMessage();
                        }
                    }
                    TryEquipWeapon((BeamType)s.Weapon, silent: true);
                    _netWeaponMismatch = 0;
                }
            }
            else
            {
                _netWeaponMismatch = 0;
            }
            // the relayed Morph press normally switches forms here too; correct only a mismatch that persists
            // (recomp: the local seat waits for its own switch's round trip first, then a set time: PlayerNetConfirm.cs)
            bool altForm = (s.Flags & PlayerNetState.AltForm) != 0;
            if (altForm != IsAltForm && !IsMorphing && !IsUnmorphing && _health > 0)
            {
                bool localSeat = this == Main && !HostNoLocalSeat;
                if ((localSeat ? NetFormCorrectionDue() : (_netFormMismatch += NetApplyTicks) > 10 * NetApplyScale) && TrySwitchForms(force: true))
                {
                    _netFormMismatch = 0;
                    _netFormMismatchSince = -1;
                    if (localSeat) NetFormForced?.Invoke(this, altForm);
                }
            }
            else
            {
                _netFormMismatch = 0;
                _netFormMismatchSince = -1;
            }
            NetHostTurretUp = (s.Flags & PlayerNetState.Turret) != 0; // (online: the extras' word follows)
            NetFollowTurret(ref _netTurretFlag, NetHostTurretUp, altNow); // recomp (11-27)
            // a seat that hasn't spawned on the host yet (or here) has no pose to take
            bool spawned = (s.Flags & PlayerNetState.Spawned) != 0 && LoadFlags.TestFlag(LoadFlags.Spawned);
            if (spawned && (pose || (poseTolerance > 0
                && (s.Position - Position).LengthSquared > poseTolerance * poseTolerance)))
            {
                Vector3 prev = Position;
                Position = s.Position;
                PrevPosition = s.Position;
                Speed = s.Speed;
                _facingVector = s.Facing;
                _upVector = s.Up;
                NodeRef = NetSnapNodeRef(_scene, NodeRef, prev, s.Position, ref _netPartMisses);
                return true;
            }
            return false;
        }
    }

    public partial class PlayerEntity
    {
        // recomp (online match client, MphRecomp Net/RemoteSmoothing.cs, 2026-10-19): another seat placed on a pose blended
        // between two of the host's snapshots (drawn a few frames in the past rather than snapped and run on), as NetApply's
        // pose; its aim too. A seat not spawned here keeps its own until NetApply spawns it
        public void NetSetPose(Vector3 position, Vector3 speed, Vector3 facing, Vector3 up, float yaw, float pitch)
        {
            if (!LoadFlags.TestFlag(LoadFlags.Spawned) || _health == 0)
            {
                return;
            }
            Vector3 prev = Position;
            Position = position;
            PrevPosition = position;
            Speed = speed;
            _facingVector = facing;
            _upVector = up;
            NodeRef = NetSnapNodeRef(_scene, NodeRef, prev, position, ref _netPartMisses);
            HostRemoteYaw = yaw;
            HostRemotePitch = pitch;
        }

        // online match client (2026-10-19): the local seat set onto the host's pose and speed outright, once the caller has
        // judged it too far off (NetApply's own pose step, without the rest of NetApply). false = nothing to take yet
        public bool NetSnapPose(in PlayerNetState s)
        {
            if ((s.Flags & PlayerNetState.Spawned) == 0 || !LoadFlags.TestFlag(LoadFlags.Spawned))
            {
                return false;
            }
            Vector3 prev = Position;
            Position = s.Position;
            PrevPosition = s.Position;
            Speed = s.Speed;
            _facingVector = s.Facing;
            _upVector = s.Up;
            NodeRef = NetSnapNodeRef(_scene, NodeRef, prev, s.Position, ref _netPartMisses);
            return true;
        }

        // online match client (O5 reconciliation, MphRecomp Net/ClientPrediction): moves the local player by part of the
        // error the host measured against this device's own prediction (and its speed by the speed error); nothing else
        public void NetCorrect(Vector3 delta, Vector3 speedDelta)
        {
            if (!LoadFlags.TestFlag(LoadFlags.Spawned) || _health == 0)
            {
                return;
            }
            Vector3 prev = Position;
            Position = prev + delta;
            PrevPosition += delta;
            Speed += speedDelta;
            NodeRef = NetSnapNodeRef(_scene, NodeRef, prev, Position, ref _netPartMisses);
        }

        // The room part after a network move from prev to cur. A step walks the portals it crossed, as the game does; a
        // jump (a joiner's first snap onto the host's spawn, a big correction) can pass through walls and miss the portal,
        // keeping the old part, and then the room draws only what that part sees (Council Chamber black on a joiner,
        // 10-10): it takes the part the spot is in (NetSpawnNodeRef: a spawn point's own part, else the geometry
        // there; GetNodeRefByPosition's planes gave the wrong part at 10 of Council Chamber's 14 spawns). -noderefsnaptest
        // A jump that isn't onto a spawn keeps the part it walked into while that part has geometry there: the lookup
        // alone was wrong on 6.9% of real play frames in Council Chamber (overlapping parts), so a lag correction there
        // drew the room black for that player (online Bounty, 10-15). -noderefsnaptest replay=<file>
        // A step whose walked part has no geometry at the spot takes the lookup's part where that has geometry: a puppet's
        // step-by-step walk never looked again, so once in a wrong part it stayed there and was drawn only while that part
        // was in view (Stasis Bunker 11-18: Trace in part 7, standing where only part 3 has geometry, for minutes; gone as
        // the other phone's camera turned). Where parts overlap (Harvester's 0/1/2) a wrong part still has geometry, so a
        // walked part that is off its own portal planes (RoomEntity.PartHoldsSpot) for 5 s while the lookup's part holds
        // the spot takes that one too; not sooner: real walks sit off their part's planes for up to ~3 s (Highground
        // Expanded 7 vs 11). misses = that seat's run of such frames. -noderefsnaptest replay=<file> "puppet chain"
        public static NodeRef NetSnapNodeRef(Scene scene, NodeRef current, Vector3 prev, Vector3 cur)
        {
            int misses = 0;
            return NetSnapNodeRef(scene, current, prev, cur, ref misses);
        }

        public static NodeRef NetSnapNodeRef(Scene scene, NodeRef current, Vector3 prev, Vector3 cur, ref int misses)
        {
            if (current.PartIndex != -1 && (cur - prev).LengthSquared <= 1)
            {
                NodeRef stepped = scene.UpdateNodeRef(current, prev, cur);
                if (scene.PartHoldsSpot(stepped.PartIndex, cur, slack: 1))
                {
                    misses = 0;
                    return stepped;
                }
                NodeRef there = scene.GetNodeRefContaining(cur);
                if (there.PartIndex == stepped.PartIndex)
                {
                    return stepped;
                }
                if (!scene.PartHasGeometryAt(stepped.PartIndex, cur) && scene.PartHasGeometryAt(there.PartIndex, cur)
                    || scene.PartHoldsSpot(there.PartIndex, cur) && ++misses >= 5 * 60)
                {
                    misses = 0;
                    return there;
                }
                return stepped;
            }
            misses = 0;
            if (NearestSpawnNodeRef(scene, cur) is { PartIndex: not -1 } spawn)
            {
                return spawn;
            }
            if (current.PartIndex != -1)
            {
                NodeRef walked = scene.UpdateNodeRef(current, prev, cur);
                if (scene.PartHasGeometryAt(walked.PartIndex, cur))
                {
                    return walked;
                }
            }
            NodeRef at = scene.GetNodeRefContaining(cur);
            return at.PartIndex != -1 || current.PartIndex == -1 ? at : scene.UpdateNodeRef(current, prev, cur);
        }

        // NetSnapNodeRef's run of frames this seat's walked part was off its own planes
        private int _netPartMisses;

        // The room part for a spawn the host placed: the host spawns at a spawn point with that point's own (authored)
        // part, so the nearest one within a few units gives the same; elsewhere the part whose geometry is there
        public static NodeRef NetSpawnNodeRef(Scene scene, Vector3 position)
        {
            NodeRef best = NearestSpawnNodeRef(scene, position);
            return best.PartIndex != -1 ? best : scene.GetNodeRefContaining(position);
        }

        // the authored part of the spawn point within a few units of a spot, else None
        private static NodeRef NearestSpawnNodeRef(Scene scene, Vector3 position)
        {
            NodeRef best = NodeRef.None;
            float bestDist = 3 * 3;
            foreach (PlayerSpawnEntity spawn in scene.GetPlayerSpawnEntities())
            {
                float dist = (spawn.Position - position).LengthSquared;
                if (spawn.NodeRef.PartIndex != -1 && dist < bestDist)
                {
                    bestDist = dist;
                    best = spawn.NodeRef;
                }
            }
            return best;
        }

        // online match host (O5 lag compensation, MphRecomp Net/LagCompensation): how many frames behind the host this
        // remote player's view was when its latest input was sent (0: LAN, bots, the host's own player)
        public int HostLagRewind { get; set; }
        // shooter, target -> where the target stood shooter.HostLagRewind frames ago minus where it stands now; null = off
        public static Func<PlayerEntity, PlayerEntity, Vector3>? HostLagShift { get; set; }
        // recomp host hook (set per match by MatchStart from MatchSettings.LagCompFix; older replays: off): a homing beam isn't
        // shifted off its own target (it is placed on the target as it stands now), Weavel's turret's shots aren't shifted
        // (it aims itself, on the host), and bombs, Sylux's Lockjaw lines and snare and the Trooper's drone laser are tested
        // against where their player saw the target (contact attacks, the slash, lunge, spin and rocks, stay as they are: the
        // bodies touch on the host or they don't). Only matters while
        // HostLagShift is set (an online host's remote seats), so local matches are unchanged either way.
        public static bool HostLagFix { get; set; }

        // a shot by `owner` (a player or Weavel's turret) is tested against `target` this far from where it stands now:
        // where that shooter saw it. Zero unless the host rewinds for that shooter.
        public static Vector3 NetLagShift(EntityBase? owner, PlayerEntity target)
        {
            if (HostLagShift == null)
            {
                return Vector3.Zero;
            }
            // (recomp, HostLagFix: Weavel's turret aims at the targets as they stand on the host: its shots aren't shifted)
            PlayerEntity? shooter = owner as PlayerEntity ?? (HostLagFix ? null : (owner as HalfturretEntity)?.Owner);
            return shooter != null && shooter.HostRemote && shooter.HostLagRewind > 0 && shooter != target
                ? HostLagShift(shooter, target) : Vector3.Zero;
        }

        // ---- online extras (O5, MphRecomp Net/SeatExtras): what a client can't work out from the host's hits ----

        public PlayerNetExtras NetCaptureExtras()
        {
            return new PlayerNetExtras
            {
                Frozen = _frozenTimer,
                Disrupted = _disruptedTimer,
                Burn = _burnTimer,
                BurnedBy = (sbyte)((_burnedBy as PlayerEntity)?.SlotIndex ?? -1),
                DoubleDamage = _doubleDmgTimer,
                Cloak = Flags2.TestFlag(PlayerFlags2.Cloaking) ? _cloakTimer : (ushort)0, // (else Trace's stand-still count)
                Deathalt = _deathaltTimer,
                Turret = Flags2.TestFlag(PlayerFlags2.Halfturret) ? (ushort)Math.Clamp(_halfturret.Health, 0, 65535) : (ushort)0
            };
        }

        // Starts each the way the hit or pickup would have here (sound, ice layer, HUD static, burn effect), ends it by
        // leaving one frame on the timer so the game's own countdown ends it (thaw, cloak off), and otherwise keeps the
        // timers within a few frames of the host's. A turret's health follows the host's while both have one up; its death
        // is the host's: once the host's has gone while it's still in alt form (NetFollowTurret).
        public void NetApplyExtras(in PlayerNetExtras e)
        {
            NetHostTurretUp = e.Turret > 0;
            if (!LoadFlags.TestFlag(LoadFlags.Active) || !LoadFlags.TestFlag(LoadFlags.Spawned) || _health == 0)
            {
                return;
            }
            const int drift = 4;
            if (e.Frozen > 0 && _frozenTimer == 0)
            {
                _soundSource.PlaySfx(SfxId.SHOTGUN_FREEZE);
                if (IsMainPlayer)
                {
                    ResetCombatVisor();
                    _drawIceLayer = true;
                }
                _frozenTimer = e.Frozen;
                _frozenGfxTimer = (ushort)(e.Frozen + 5 * 2);
                EndAltAttack();
            }
            else if (e.Frozen == 0 && _frozenTimer > 1)
            {
                _frozenTimer = 1;
            }
            else if (e.Frozen > 0 && Math.Abs(e.Frozen - _frozenTimer) > drift)
            {
                _frozenTimer = e.Frozen;
            }
            if (e.Disrupted > 0 && _disruptedTimer == 0)
            {
                _disruptedTimer = e.Disrupted;
                if (IsMainPlayer)
                {
                    HudOnDisrupted();
                    _soundSource.PlaySfx(SfxId.LOB_DISRUPT);
                }
            }
            else if (e.Disrupted == 0 || Math.Abs(e.Disrupted - _disruptedTimer) > drift)
            {
                _disruptedTimer = e.Disrupted;
            }
            if (e.Burn > 0 && _burnTimer == 0)
            {
                _burnedBy = e.BurnedBy >= 0 && e.BurnedBy < MaxPlayers ? Players[e.BurnedBy] : null;
                _burnTimer = e.Burn;
                CreateBurnEffect();
            }
            else if (e.Burn == 0 && _burnTimer > 1)
            {
                _burnTimer = 1;
            }
            else if (e.Burn > 0 && Math.Abs(e.Burn - _burnTimer) > drift)
            {
                _burnTimer = e.Burn;
            }
            if (e.DoubleDamage > 0 && _doubleDmgTimer == 0)
            {
                _doubleDmgTimer = e.DoubleDamage;
                if (IsMainPlayer)
                {
                    // (a First Hunt match: the cart's own sound, as its pickup plays on the host)
                    if (SoundViewer) _soundSource.PlayFreeSfx(HostFirstHunt ? FirstHuntSounds.Sfx(39, SfxId.DOUBLE_DAMAGE_POWER_UP) : (int)SfxId.DOUBLE_DAMAGE_POWER_UP);
                    UpdateDoubleDamageSfx(index: 0, play: true);
                    UpdateDoubleDamageSpeed(1);
                }
            }
            else if (e.DoubleDamage == 0 && _doubleDmgTimer > 1)
            {
                _doubleDmgTimer = 1;
            }
            else if (e.DoubleDamage > 0 && Math.Abs(e.DoubleDamage - _doubleDmgTimer) > drift)
            {
                _doubleDmgTimer = e.DoubleDamage;
            }
            bool cloaking = Flags2.TestFlag(PlayerFlags2.Cloaking);
            if (e.Cloak > 0 && !cloaking)
            {
                _cloakTimer = e.Cloak;
                Flags2 |= PlayerFlags2.Cloaking;
                if (IsMainPlayer)
                {
                    if (SoundViewer) _soundSource.PlayFreeSfx(SfxId.CLOAK_POWER_UP); // recomp: SoundViewer, also above and below
                    UpdateCloakSfx(index: 0, play: true);
                }
            }
            else if (e.Cloak == 0 && cloaking && _cloakTimer > 1)
            {
                _cloakTimer = 1;
            }
            else if (e.Cloak > 0 && Math.Abs(e.Cloak - _cloakTimer) > drift)
            {
                _cloakTimer = e.Cloak;
            }
            if (e.Deathalt > 0 && _deathaltTimer == 0)
            {
                _deathaltTimer = e.Deathalt;
                if (IsMainPlayer && SoundViewer)
                {
                    _soundSource.PlayFreeSfx(SfxId.DOUBLE_DAMAGE_POWER_UP);
                }
            }
            else if (e.Deathalt == 0 && _deathaltTimer > 1)
            {
                _deathaltTimer = 1;
            }
            else if (e.Deathalt > 0 && Math.Abs(e.Deathalt - _deathaltTimer) > drift)
            {
                _deathaltTimer = e.Deathalt;
            }
            if (e.Turret > 0 && Flags2.TestFlag(PlayerFlags2.Halfturret) && _halfturret.Health > 0)
            {
                _halfturret.Health = e.Turret;
            }
            NetFollowTurret(ref _netTurretExtras, e.Turret > 0, _netPrevAltForm); // recomp (11-27)
        }

        // recomp (11-27, owner's online match: a turret killed on the host stood here, firing blanks and soaking up aim, until
        // Weavel unmorphed): since 11-25 a client's turret takes no share of a replayed hit (TakeDamage), so it dies at the
        // host's word. The host's word on this seat's turret: the snapshot's Turret flag (LAN, and a host that sends it) and
        // the extras' turret health (online); each counts only once it showed this turret up, so a host that never sends
        // one (an older host's flag) or a split here ahead of the host (its snapshots show none yet) does nothing. Once
        // shown up, the host still in alt form with no turret = it died there: it dies here too, the game's own way. Not on
        // a merge: the host leaves alt form the same frame (ExitAltForm) and the form change merges here. A few snapshots'
        // grace for a late one.
        private struct NetTurretWatch
        {
            public bool Seen;
            public int Gone;
        }

        private NetTurretWatch _netTurretFlag, _netTurretExtras;
        public static int NetGhostTurretKills { get; set; } // (turrets this followed the host's death of; log only)
        public static bool NetTurretFollow { get; set; } = true; // (false: A/B, -onlinetest / -lantest turretfollow=0)

        private void NetFollowTurret(ref NetTurretWatch w, bool hostUp, bool hostAlt)
        {
            if (_health == 0 || !Flags2.TestFlag(PlayerFlags2.Halfturret) || _halfturret.Health <= 0 || !NetTurretFollow)
            {
                w = default;
                return;
            }
            if (hostUp)
            {
                w.Seen = true;
                w.Gone = 0;
                return;
            }
            if (!w.Seen || !hostAlt)
            {
                w.Gone = 0;
                return;
            }
            w.Gone += NetApplyTicks;
            if (w.Gone >= 3 * NetApplyScale)
            {
                w = default;
                NetGhostTurretKills++;
                _halfturret.Die();
            }
        }

        // ---- network play: a seat leaving and coming back mid-match (O5 rejoin) ----

        // A player who dropped out of the match comes back (its app restarted, or it joined again). The game took the
        // player out (ProcessPlayer: Disconnected, not Active, then out of the scene): it's back in the scene, set up
        // afresh with no health, and spawns as after a death (the host's respawn; a client takes the host's spawn). Not
        // processed out yet (the same frame): only the seat comes back, as it was.
        public void NetReconnect()
        {
            bool inScene = false;
            foreach (PlayerEntity p in _scene.GetPlayerEntities())
            {
                if (p == this)
                {
                    inScene = true;
                    break;
                }
            }
            LoadFlags |= LoadFlags.Connected | LoadFlags.Active;
            LoadFlags &= ~LoadFlags.Disconnected;
            if (!inScene)
            {
                LoadFlags &= ~LoadFlags.Spawned;
                _scene.AddEntity(this); // (Initialize: health 0, respawn timers reset)
                // the hit before it left isn't its last hit any more (a client would credit it again)
                NetClearLastHit();
            }
        }

        // online host migration (MphRecomp O5b): a match client that becomes the host turns the old host's bots, puppets
        // here until now, into real bots: the game's own AI from this frame on (fresh targets and paths; the personality the
        // mode gives every bot), at the old host's level. Its buttons are the AI's now, and it isn't a network seat.
        public void NetBecomeBot(int level)
        {
            HostRemote = false;
            HostRemoteAimEpoch = -1;
            HostLagRewind = 0;
            IsBot = true;
            BotLevel = Math.Clamp(level, 0, 2);
            LoadFlags &= ~(LoadFlags.Connected | LoadFlags.WasConnected);
            Formats.AiPersonality.Load(this, GameState.Mode, SlotIndex);
            AiData.InitializeAtLoad();
        }

        // online match client: a seat follows the host's -- out when the host took it out (its player left), back when
        // the host brought it back; only while the match runs (after it, players leaving must stay in the scene: the match
        // end camera may follow one of them as the winner)
        public void NetFollowSeat(bool hostActive)
        {
            if (GameState.MatchState != MatchState.InProgress)
            {
                return;
            }
            if (!hostActive && LoadFlags.TestFlag(LoadFlags.Active) && LoadFlags.TestFlag(LoadFlags.Connected))
            {
                LoadFlags &= ~LoadFlags.Connected;
            }
            else if (hostActive && !LoadFlags.TestFlag(LoadFlags.Active) && LoadFlags.TestFlag(LoadFlags.Disconnected))
            {
                NetReconnect();
            }
        }

        // beams that hit another player, by shooter seat, in this process: on a match client they deal nothing (the
        // host decides), so a client's own count against the host's says how often a hit seen here counted there
        public static int[] NetBeamHits { get; } = new int[16];

        public static void NetCountBeamHit(EntityBase? owner, PlayerEntity target)
        {
            PlayerEntity? shooter = owner as PlayerEntity ?? (owner as HalfturretEntity)?.Owner;
            if (shooter != null && shooter != target && shooter.SlotIndex >= 0 && shooter.SlotIndex < NetBeamHits.Length)
            {
                NetBeamHits[shooter.SlotIndex]++;
                NetLogHitSeen(shooter, target); // recomp: the shot check (PlayerNetShots.cs)
            }
        }
    }

    public static class NetControls
    {
        public const int Up = 1, Down = 2, Left = 4, Right = 8, Shoot = 16, Jump = 32, Morph = 64, Boost = 128,
            AltAttack = 256, Zoom = 512;
    }

    // The timers an online client can't start itself (MphRecomp Net/SeatExtras), in frames; 0 = off. Turret = the health of
    // Weavel's turret while it's up.
    public struct PlayerNetExtras
    {
        public ushort Frozen, Disrupted, Burn, DoubleDamage, Cloak, Deathalt, Turret;
        public sbyte BurnedBy;
    }

    // One player as the host sees it after a frame (MphRecomp's snapshot; serialised by MphRecomp.Core Net/).
    public struct PlayerNetState
    {
        // Turret (11-27): Weavel's turret is up (Halfturret); set by the match host's snapshot only (MatchNet.CaptureSnapshot:
        // NetCapture's flags are in the replays' state hashes, ReplayState.SeatHash); an older host never sets it
        // (NetFollowTurret waits to see it)
        public const byte Active = 1, Spawned = 2, AltForm = 4, Turret = 8;
        public byte Flags;
        public Vector3 Position;
        public Vector3 Speed;
        public Vector3 Facing;
        public Vector3 Up;
        public float Yaw;
        public float Pitch;
        public byte AimEpoch;
        public ushort Health;
        public sbyte Weapon;
        public ushort Weapons;
        public short Ammo0;
        public short Ammo1;
        public ushort Controls;
        public sbyte LastAttacker; // seat, -1 none
        public sbyte LastBeam;
        public byte LastFlags; // DamageFlags: headshot / burn / deathalt / halfturret
        // the ragdoll's launch at the seat's death, while it's dead (not in the seat's bytes: the snapshot's throws block)
        public bool HasThrow;
        public Vector3 ThrowSpeed;
        public Vector3 ThrowPush;
        // the ragdoll's start (and, once the host's lies still, its rest) while it's dead (not in the seat's bytes: the
        // snapshot's ragdolls block)
        public bool HasDeathPose;
        public NetDeathPose DeathPose;
        // Fruity P4: the seat's life and slot generation (not in the seat's bytes: the snapshot's lives block)
        public ushort LifeId;
        public ushort Generation;
    }
}
