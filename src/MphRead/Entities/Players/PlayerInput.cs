using System;
using MphRead.Formats;
using OpenTK.Mathematics;
using OpenTK.Windowing.GraphicsLibraryFramework;

namespace MphRead.Entities
{
    public partial class PlayerEntity
    {
        private readonly float[] _pastAimX = new float[8];
        private readonly float[] _pastAimY = new float[8];
        private float _buttonAimX = 0;
        private float _buttonAimY = 0;
        private const float _maxButtonAimX = 8;
        private const float _maxButtonAimY = 8;
        // vanilla accuracy: 2 on a jump, so the frame after it keeps the jump frame's gravity (see ProcessMovement)
        private byte _gravityHold = 0;
        // vanilla accuracy: this frame's horizontal friction step on foot, sqrt of the per-tick factor (see ProcessMovement)
        private float _walkFriction = 1;
        // vanilla accuracy: the strafe/walk camera tilts (_field684/_field688) do tilt = (tilt + Field114) * 0.9 per 30 Hz
        // tick. Two 60 Hz frames of tilt = (tilt + Field114 * _tiltAdd) * _tiltDecay give exactly that at every tick end;
        // MphRead's "+ Field114 / 2, * 0.9" per frame leaned only half as far (27 vs 54 degrees) and settled twice as fast.
        // Measured against the game in an emulator: docs/ACCURACY.md A2.
        private static readonly float _tiltDecay = MathF.Sqrt(0.9f);
        private static readonly float _tiltAdd = 0.9f / (0.9f + MathF.Sqrt(0.9f));

        private void ProcessInput()
        {
            TouchTick(); // recomp: the touch controls' stylus (PlayerTouch.cs)
            NetShotEventsAge(); // recomp: Fruity P2, a host's seat's shot events from its device wait only so long (PlayerNetShotEvents.cs)
            if (_health > 0)
            {
                if (Flags1.TestFlag(PlayerFlags1.FreeLook))
                {
                    Flags1 |= PlayerFlags1.FreeLookPrevious;
                }
                else
                {
                    Flags1 &= ~PlayerFlags1.FreeLookPrevious;
                }
                Flags1 &= ~PlayerFlags1.FreeLook;
                Flags1 &= ~PlayerFlags1.Walking;
                Flags1 &= ~PlayerFlags1.Strafing;
                if (!IsBot)
                {
                    ProcessTouchInput();
                    // todo: actual pause menu should require pressed
                    if (GameState.Multiplayer && !Flags1.TestFlag(PlayerFlags1.WeaponMenuOpen) && Controls.Pause.IsDown)
                    {
                        _showScoreboard = true;
                    }
                    else
                    {
                        _showScoreboard = false;
                    }
                }
                UpdateParalyzerStun(); // recomp: Zero Suit's stun counts down (PlayerParalyzer.cs)
                if (_frozenTimer > 0)
                {
                    _frozenTimer--;
                    _timeSinceFrozen = 0;
                    if (_frozenTimer == 0)
                    {
                        _soundSource.PlaySfx(SfxId.SHOTGUN_BREAK_FREEZE);
                        if (IsAltForm)
                        {
                            CreateIceBreakEffectAlt();
                        }
                        else if (IsMainPlayer)
                        {
                            CreateIceBreakEffectGun();
                        }
                        else if (Flags2.TestFlag(PlayerFlags2.DrawnThirdPerson))
                        {
                            int lod = Flags2.TestFlag(PlayerFlags2.Lod1) ? 1 : 0;
                            CreateIceBreakEffectBiped(_bipedModelLods[lod].Model);
                        }
                    }
                }
                if (_frozenGfxTimer > 0)
                {
                    _frozenGfxTimer--;
                    if (HudViewer && _frozenGfxTimer == 0) // recomp: HudViewer, was IsMainPlayer
                    {
                        _drawIceLayer = false;
                    }
                }
                if (_timeSinceFrozen != UInt16.MaxValue)
                {
                    _timeSinceFrozen++;
                }
            }
            else
            {
                _showScoreboard = GameState.Multiplayer && Controls.Pause.IsDown;
                NetFireReady(); // recomp: Fruity P2, shots its device fired before it saw this death still leave the body
            }
            if (HostAnyShieldWall)
            {
                ShieldWallTick(); // recomp: the Trooper's Shield Wall (PlayerShield.cs)
            }
            if (HostSeated)
            {
                SeatInput(); // recomp: in Shooting Gallery's turret (PlayerEchoesSeat.cs)
            }
            else if (IsAltForm || IsMorphing)
            {
                ProcessAlt();
            }
            else
            {
                ProcessBiped();
            }
            SlotAfterInput(); // recomp: the turret's bomb slot holds a ball there (PlayerEchoesSeat.cs)
        }

        // recomp: the Pirate Blaster, the Paralyzer and the Hyper Beam after the Shock Coil (9 -> 12 entries; the wrap
        // indexes below follow the length; a weapon the player doesn't hold is skipped, so matches without them cycle as
        // before)
        private static readonly BeamType[] _weaponOrder = new BeamType[12]
        {
            /* 0 */ BeamType.PowerBeam,
            /* 1 */ BeamType.Missile,
            /* 2 */ BeamType.VoltDriver,
            /* 3 */ BeamType.Battlehammer,
            /* 4 */ BeamType.Imperialist,
            /* 5 */ BeamType.Judicator,
            /* 6 */ BeamType.Magmaul,
            /* 7 */ BeamType.ShockCoil,
            /* 8 */ BeamType.PirateBlaster,
            /* 9 */ BeamType.Paralyzer,
            /* 10 */ BeamType.HyperBeam,
            /* 11 */ BeamType.OmegaCannon
        };

        private void ProcessTouchInput()
        {
            // the game explicitly checks for Samus, and doesn't check if the weapon menu is open
            if (GameState.SinglePlayer && Controls.ScanVisor.IsPressed && !Flags1.TestFlag(PlayerFlags1.WeaponMenuOpen)
                && !IsAltForm && !IsMorphing)
            {
                if (ScanVisor)
                {
                    SwitchVisors(reset: false);
                }
                else
                {
                    // todo?: play SFX for the "hold scan" feature
                    SwitchVisors(reset: false);
                    UpdateZoom(zoom: false);
                }
            }
            if ((GameState.Multiplayer || _weaponSlots[2] != BeamType.OmegaCannon) && Controls.WeaponMenu.IsDown)
            {
                Flags1 |= PlayerFlags1.NoAimInput;
                Flags1 |= PlayerFlags1.WeaponMenuOpen;
                _showScoreboard = false;
            }
            bool selected = false;
            if (!Controls.WeaponMenu.IsDown)
            {
                EndWeaponMenu(ref selected);
            }
            if (!selected)
            {
                if (Controls.PowerBeam.IsPressed)
                {
                    if (CurrentWeapon != BeamType.PowerBeam)
                    {
                        TryEquipWeapon(BeamType.PowerBeam, debug: true);
                    }
                }
                else if (Controls.Missile.IsPressed)
                {
                    if (CurrentWeapon != BeamType.Missile)
                    {
                        TryEquipWeapon(BeamType.Missile, debug: true);
                    }
                }
                else if (Controls.VoltDriver.IsPressed)
                {
                    if (CurrentWeapon != BeamType.VoltDriver)
                    {
                        TryEquipWeapon(BeamType.VoltDriver, debug: true);
                    }
                }
                else if (Controls.Battlehammer.IsPressed)
                {
                    if (CurrentWeapon != BeamType.Battlehammer)
                    {
                        TryEquipWeapon(BeamType.Battlehammer, debug: true);
                    }
                }
                else if (Controls.Imperialist.IsPressed)
                {
                    if (CurrentWeapon != BeamType.Imperialist)
                    {
                        TryEquipWeapon(BeamType.Imperialist, debug: true);
                    }
                }
                else if (Controls.Judicator.IsPressed)
                {
                    if (CurrentWeapon != BeamType.Judicator)
                    {
                        TryEquipWeapon(BeamType.Judicator, debug: true);
                    }
                }
                else if (Controls.Magmaul.IsPressed)
                {
                    if (CurrentWeapon != BeamType.Magmaul)
                    {
                        TryEquipWeapon(BeamType.Magmaul, debug: true);
                    }
                }
                else if (Controls.ShockCoil.IsPressed)
                {
                    if (CurrentWeapon != BeamType.ShockCoil)
                    {
                        TryEquipWeapon(BeamType.ShockCoil, debug: true);
                    }
                }
                else if (Controls.OmegaCannon.IsPressed)
                {
                    if (CurrentWeapon != BeamType.OmegaCannon)
                    {
                        TryEquipWeapon(BeamType.OmegaCannon, debug: true);
                    }
                }
                // recomp: a direct pick of the Pirate Blaster (D-pad / mouse wheel cycling, a LAN or online guest's pick on
                // the host); off for matches recorded before it (HostPirateBlasterKey)
                else if (HostPirateBlasterKey && Controls.PirateBlaster.IsPressed)
                {
                    if (CurrentWeapon != BeamType.PirateBlaster)
                    {
                        TryEquipWeapon(BeamType.PirateBlaster);
                    }
                }
                // recomp: and of the Hyper Beam (HostHyperBeamPool)
                else if (HostHyperBeamPool && Controls.HyperBeam.IsPressed)
                {
                    if (CurrentWeapon != BeamType.HyperBeam)
                    {
                        TryEquipWeapon(BeamType.HyperBeam);
                    }
                }
                else if (Controls.AffinitySlot.IsPressed)
                {
                    BeamType weapon = _weaponSlots[2];
                    if (weapon != BeamType.None && CurrentWeapon != weapon)
                    {
                        TryEquipWeapon(weapon);
                    }
                }
                else if (Controls.ScrollAllWeapons || CurrentWeapon != BeamType.PowerBeam && CurrentWeapon != BeamType.Missile)
                {
                    int currentIndex = -1;
                    for (int i = 0; i < _weaponOrder.Length; i++)
                    {
                        if (_weaponOrder[i] == CurrentWeapon)
                        {
                            currentIndex = i;
                        }
                    }
                    int nextIndex = currentIndex;
                    BeamType nextBeam = CurrentWeapon;
                    if (Controls.NextWeapon.IsPressed)
                    {
                        do
                        {
                            nextIndex++;
                            if (Controls.ScrollAllWeapons && nextIndex > _weaponOrder.Length - 1)
                            {
                                nextIndex = 0;
                            }
                            else if (!Controls.ScrollAllWeapons && nextIndex > _weaponOrder.Length - 2)
                            {
                                nextIndex = 2;
                            }
                            nextBeam = _weaponOrder[nextIndex];
                        }
                        while (nextIndex != currentIndex && !_availableWeapons[nextBeam]);
                    }
                    else if (Controls.PrevWeapon.IsPressed)
                    {
                        do
                        {
                            nextIndex--;
                            if (Controls.ScrollAllWeapons && nextIndex < 0)
                            {
                                nextIndex = _weaponOrder.Length - 1;
                            }
                            else if (!Controls.ScrollAllWeapons && nextIndex < 2)
                            {
                                nextIndex = _weaponOrder.Length - 2;
                            }
                            nextBeam = _weaponOrder[nextIndex];
                        }
                        while (nextIndex != currentIndex && !_availableWeapons[nextBeam]);
                    }
                    if (nextBeam != CurrentWeapon)
                    {
                        TryEquipWeapon(nextBeam);
                    }
                }
            }
        }

        private void EndWeaponMenu(ref bool selected)
        {
            if (WeaponSelection != BeamType.None)
            {
                if (WeaponSelection != CurrentWeapon)
                {
                    TryEquipWeapon(WeaponSelection);
                    selected = true;
                }
                else if (SoundViewer && Flags1.TestFlag(PlayerFlags1.WeaponMenuOpen)) // recomp: SoundViewer (MphRead: IsMainPlayer)
                {
                    _soundSource.PlayFreeSfx(SfxId.BEAM_SWITCH_FAIL);
                }
                WeaponSelection = CurrentWeapon;
            }
            Flags1 &= ~PlayerFlags1.NoAimInput;
            Flags1 &= ~PlayerFlags1.WeaponMenuOpen;
        }

        private void UpdateAimFacing()
        {
            if (GrappleViewHold()) // recomp: on an Echoes grapple's rope the view is the swing's (PlayerGrapple.cs)
            {
                return;
            }
            float dot = Vector3.Dot(_gunVec1, _facingVector);
            if (dot < Fixed.ToFloat(3956))
            {
                Vector3 temp1 = (_facingVector - _gunVec1 * dot).Normalized();
                _facingVector = Fixed.ToFloat(3956) * _gunVec1 + Fixed.ToFloat(1060) * temp1;
            }
            Vector3 temp2 = _gunVec1 - _facingVector;
            _facingVector += temp2 * 0.1f;
            _facingVector = _facingVector.Normalized();
        }

        // recomp: the aim's speed factor while zoomed (1 otherwise). The game (rev 1 arm9 0x020277F4 aim Y, 0x02027E68 aim X)
        // MULTIPLIES the aim by 1 + Field70 * (half FOV - NormalFov), with the zoom's current (still easing) half FOV: 0.30 at
        // the Imperialist's 12 degrees, 0.07 at 3 (close to the focal-length scaling modern shooters use). MphRead divided by
        // -Field70 * (FOV - NormalFov * 2), which made the aim ~10x fast as the zoom began and 0.72 at full zoom. Off
        // (HostVanillaZoom) only for replays recorded before the fix (MphRecomp MatchSettings.VanillaZoom), so they play exactly.
        public float ZoomAimFactor()
        {
            if (!EquipInfo.Zoomed)
            {
                return 1;
            }
            if (HostVanillaZoom)
            {
                if (CameraInfo.Fov <= 0)
                {
                    return 1;
                }
                float factor = 1 + Fixed.ToFloat(Values.Field70) * (CameraInfo.Fov / 2 - Fixed.ToFloat(Values.NormalFov));
                return MathF.Max(factor, 0.01f); // (under 0.4 degrees half the game's would turn negative; no arena gets there)
            }
            float fovFactor = CameraInfo.Fov - Fixed.ToFloat(Values.NormalFov) * 2;
            if (fovFactor != 0) // zero will occur when the camera info is overridden to normal FOV due to cam seq
            {
                return 1 / (-Fixed.ToFloat(Values.Field70) * fovFactor);
            }
            return 1;
        }

        // recomp: the game's zoom timing at 60 Hz (see ZoomAimFactor for when it's off)
        public bool HostVanillaZoom { get; set; } = true;

        // recomp: ZOOM STEP (MphRecomp's controls option, owner 2026-10-17), from the player's input each step (MphRecomp
        // CampaignButtons.ZoomStep / ZoomIn / ZoomOut, so replays and the host see it as the player had it). On: vanilla's two
        // zooms, the second one only when the player asks for it. The zoom press goes to the first zoom (the weapon's), then
        // to the target zoom if it's ready (HostZoomTargetReady), else back out; zoom in takes the target zoom when it's ready
        // (refused otherwise) and zoom out steps back. In the target zoom the depth is vanilla's own, every frame; when the
        // target leaves vanilla's cone the view goes back to the first zoom and the target zoom ends (owner: press again for
        // the next target, never an auto zoom). Off: vanilla (the target zoom is automatic).
        private bool _hostZoomStep, _hostZoomIn, _hostZoomOut, _hostZoomInPrev, _hostZoomOutPrev;
        private bool _hostZoomTarget; // ZOOM STEP's target zoom is on

        public void HostZoomButtons(bool step, bool zoomIn, bool zoomOut)
        {
            _hostZoomStep = step;
            _hostZoomIn = zoomIn;
            _hostZoomOut = zoomOut;
        }

        // the zoom press (Controls.Zoom) and the zoom in / out presses, with ZOOM STEP on
        private void HostZoomStepPresses()
        {
            bool inPressed = _hostZoomIn && !_hostZoomInPrev, outPressed = _hostZoomOut && !_hostZoomOutPrev;
            _hostZoomInPrev = _hostZoomIn;
            _hostZoomOutPrev = _hostZoomOut;
            if (Controls.Zoom.IsPressed)
            {
                if (!EquipInfo.Zoomed)
                {
                    _hostZoomTarget = false;
                    UpdateZoom(true);
                }
                else if (!_hostZoomTarget && HostZoomTargetReady)
                {
                    HostZoomTarget(true);
                }
                else
                {
                    UpdateZoom(false);
                }
            }
            else if (EquipInfo.Zoomed && inPressed)
            {
                if (HostZoomTargetReady && !_hostZoomTarget) HostZoomTarget(true);
            }
            else if (EquipInfo.Zoomed && outPressed)
            {
                if (_hostZoomTarget) HostZoomTarget(false);
                else UpdateZoom(false);
            }
            if (!EquipInfo.Zoomed) _hostZoomTarget = false;
        }

        // the target zoom on or off, with the zoom's own in / out sound (2026-10-19; sound only, the main player's)
        private void HostZoomTarget(bool on)
        {
            _hostZoomTarget = on;
            if (SoundViewer) _soundSource.PlayFreeSfx(on ? SfxId.SNIPER_ZOOM_IN : SfxId.SNIPER_ZOOM_OUT);
        }

        // recomp: zoomed, vanilla would zoom past the first zoom now (a target in its cone, far enough away): ZOOM STEP's target
        // zoom can be taken, and its HUD icon is lit (PlayerZoomReady.cs)
        public bool HostZoomTargetReady
        {
            get
            {
                if (!EquipInfo.Zoomed || EquipInfo.Weapon == null)
                {
                    return false;
                }
                float first = Fixed.ToFloat(EquipInfo.Weapon.ZoomFov);
                return ZoomTargetHalfFov(first) < first;
            }
        }

        // vanilla's target zoom (the game's own check, from the zoom update below): the half FOV that fits 3 units either side
        // of the farthest target in the cone (players, enemies, objects that take weapon zoom), or `first` (the weapon's
        // zoom) if none goes past it
        private float ZoomTargetHalfFov(float first)
        {
            float zoomFov = first;
            Vector3 facing = _facingVector;

            void CheckZoomTargets(EntityType type)
            {
                foreach (EntityBase entity in _scene.Entities)
                {
                    if (entity.Type != type || entity == this || !entity.GetTargetable())
                    {
                        continue;
                    }
                    if (entity.Type == EntityType.Object
                        && !((ObjectEntity)entity).Data.EffectFlags.TestFlag(ObjEffFlags.WeaponZoom))
                    {
                        continue;
                    }
                    entity.GetPosition(out Vector3 position);
                    Vector3 between = position - Position;
                    float dot = Vector3.Dot(between, facing);
                    if (dot > 1 && dot / between.Length >= Fixed.ToFloat(4074))
                    {
                        float angle = MathHelper.RadiansToDegrees(MathF.Atan2(3, dot));
                        if (angle < zoomFov)
                        {
                            zoomFov = angle;
                        }
                    }
                }
            }

            CheckZoomTargets(EntityType.Player);
            CheckZoomTargets(EntityType.EnemyInstance);
            CheckZoomTargets(EntityType.Object);
            return zoomFov;
        }

        // recomp: TRY CONTROLS (MphRecomp SoloArena.cs): every weapon but the Omega Cannon, its charge, and full ammo; the
        // Pirate Blaster too where the match has it (its number is after the Omega Cannon's; it has no charge)
        public void HostGiveAllWeapons()
        {
            for (BeamType beam = BeamType.PowerBeam; beam < BeamType.OmegaCannon; beam++)
            {
                _availableWeapons[beam] = true;
                _availableCharges[beam] = true;
            }
            if (HostSevenWeaponSlots)
            {
                _availableWeapons[BeamType.PirateBlaster] = true;
            }
            if (HostEightWeaponSlots)
            {
                _availableWeapons[BeamType.HyperBeam] = true;
            }
            _ammo[0] = _ammoMax[0];
            _ammo[1] = _ammoMax[1];
        }

        private void UpdateAimY(float amount)
        {
            if (Controls.InvertAimY)
            {
                amount *= -1;
            }
            float sensitivity = 1; // itodo: this
            sensitivity *= ZoomAimFactor(); // recomp: was MphRead's own zoomed formula, see ZoomAimFactor
            amount *= sensitivity;
            // unimpl-controls: these calculations are different when exact aim is not set
            float prevAim = _aimY;
            _aimY += amount;
            if (IsAltForm)
            {
                _aimY = Math.Clamp(_aimY, -25, 5);
            }
            else
            {
                _aimY = Math.Clamp(_aimY, -85, 85);
            }
            float diff = MathHelper.DegreesToRadians(_aimY - prevAim);
            Matrix4 transform = GetTransformMatrix(_gunVec1, Vector3.UnitY);
            Vector3 vector;
            if (diff <= 0)
            {
                vector = new Vector3(0, MathF.Sin(diff), MathF.Cos(diff));
            }
            else
            {
                vector = new Vector3(0, -MathF.Sin(-diff), MathF.Cos(-diff));
            }
            _gunVec1 = Matrix.Vec3MultMtx3(vector, transform).Normalized();
            _aimPosition = CameraInfo.Position + _gunVec1 * Fixed.ToFloat(Values.AimDistance);
            UpdateAimFacing();
        }

        private void UpdateAimX(float amount)
        {
            if (Controls.InvertAimX)
            {
                amount *= -1;
            }
            float sensitivity = 1; // itodo: this
            sensitivity *= ZoomAimFactor(); // recomp: was MphRead's own zoomed formula, see ZoomAimFactor
            amount *= sensitivity;
            // unimpl-controls: these calculations are different when exact aim is not set
            float sin;
            float cos;
            float angle = MathHelper.DegreesToRadians(amount);
            if (amount <= 0)
            {
                sin = MathF.Sin(angle);
                cos = MathF.Cos(angle);
            }
            else
            {
                sin = -MathF.Sin(-angle);
                cos = MathF.Cos(-angle);
            }
            float x = _gunVec1.X;
            float z = _gunVec1.Z;
            _gunVec1.X = x * cos + z * sin;
            _gunVec1.Z = x * -sin + z * cos;
            _gunVec1 = _gunVec1.Normalized();
            _aimPosition = CameraInfo.Position + _gunVec1 * Fixed.ToFloat(Values.AimDistance);
            if (EquipInfo.Zoomed && !GrappleViewActive) // recomp: + the grapple's view (UpdateAimFacing)
            {
                _facingVector = _gunVec1;
            }
            else
            {
                UpdateAimFacing();
            }
        }

        private void UpdateHudShiftY(float amount)
        {
            if (HudViewer) // recomp: HudViewer, was IsMainPlayer
            {
                float sum = 0;
                for (int i = 6; i >= 0; i--)
                {
                    float past = _pastAimY[i];
                    sum += past;
                    _pastAimY[i + 1] = past;
                }
                _pastAimY[0] = amount;
                if (Features.HudSway)
                {
                    float average = (sum + amount) / 8;
                    _hudShiftY = Math.Clamp(-MathF.Round(average), -8, 8);
                }
                else
                {
                    _hudShiftY = 0;
                }
                _objShiftY = -_hudShiftY / 2;
            }
        }

        private void UpdateHudShiftX(float amount)
        {
            if (HudViewer) // recomp: HudViewer, was IsMainPlayer
            {
                float sum = 0;
                for (int i = 6; i >= 0; i--)
                {
                    float past = _pastAimX[i];
                    sum += past;
                    _pastAimX[i + 1] = past;
                }
                _pastAimX[0] = amount;
                if (Features.HudSway)
                {
                    float average = (sum + amount) / 8;
                    _hudShiftX = Math.Clamp(MathF.Round(average), -8, 8);
                }
                else
                {
                    _hudShiftX = 0;
                }
                _objShiftX = _hudShiftX / 2;
            }
        }

        private const float IdleAimDeadZone = 0.05f;

        private void ProcessBiped()
        {
            if (IsMainPlayer && GameState.SinglePlayer && CameraSequence.Current != null)
            {
                _timeIdle = 0;
            }
            if (EquipInfo.SmokeLevel < EquipInfo.Weapon.SmokeDrain)
            {
                EquipInfo.SmokeLevel = 0;
            }
            else
            {
                EquipInfo.SmokeLevel -= EquipInfo.Weapon.SmokeDrain;
            }
            Vector3 speedDelta = Vector3.Zero;
            PlayerAnimation anim1 = PlayerAnimation.None;
            PlayerAnimation anim2 = PlayerAnimation.None;
            AnimFlags animFlags1 = AnimFlags.None;
            AnimFlags animFlags2 = AnimFlags.None;
            if (_frozenTimer == 0 && _health > 0 && !_field6D0)
            {
                if (Biped1Anim == PlayerAnimation.Turn || FirstHuntLeftTurn(Biped1Anim)) // recomp: + First Hunt's left turn
                {
                    if (Biped1Frame <= Biped1FrameCount / 2)
                    {
                        Biped1Flags |= AnimFlags.Reverse;
                    }
                    else
                    {
                        Biped1Flags &= ~AnimFlags.Reverse;
                    }
                    Biped1Flags |= AnimFlags.NoLoop;
                }
                if (Biped2Anim == PlayerAnimation.Turn || FirstHuntLeftTurn(Biped2Anim)) // recomp: + First Hunt's left turn
                {
                    if (Biped2Frame <= Biped2FrameCount / 2)
                    {
                        Biped2Flags |= AnimFlags.Reverse;
                    }
                    else
                    {
                        Biped2Flags &= ~AnimFlags.Reverse;
                    }
                    Biped2Flags |= AnimFlags.NoLoop;
                }
                if (Controls.MouseAim && !Flags1.TestFlag(PlayerFlags1.NoAimInput) && !IsBot)
                {
                    float aimY = -Input.MouseDeltaY / 4f; // itodo: x and y sensitivity
                    float aimX = -Input.MouseDeltaX / 4f;
                    if (CameraSequence.Current?.Flags.TestFlag(CamSeqFlags.BlockInput) == true
                        || _scene.FrameAdvance || _scene.FrameAdvanceLastFrame) // skdebug
                    {
                        aimX = aimY = 0;
                    }
                    if (Controls.KeyboardAim && (Controls.AimLeft.IsDown || Controls.AimRight.IsDown
                        || Controls.AimUp.IsDown || Controls.AimDown.IsDown))
                    {
                        aimX = aimY = 0;
                    }
                    // recomp: a gyro's drift (~0.001 a frame on a still device) isn't input, or the idle Flourish never comes (0.05 = 3 deg/s; one mouse pixel = 0.25)
                    if (MathF.Abs(aimX) > IdleAimDeadZone || MathF.Abs(aimY) > IdleAimDeadZone)
                    {
                        Input.HasInput = true;
                    }
                    UpdateHudShiftY(aimY);
                    UpdateHudShiftX(aimX);
                    UpdateAimY(aimY);
                    UpdateAimX(aimX);
                    if (Flags1.TestFlag(PlayerFlags1.Grounded))
                    {
                        // sktodo: threshold values
                        if (aimX > 3)
                        {
                            _timeIdle = 0;
                            anim1 = PlayerAnimation.Turn;
                            animFlags1 = AnimFlags.Reverse;
                            FirstHuntTurnLeft(ref anim1, ref animFlags1); // recomp: First Hunt has its own clip (PlayerFirstHunt.cs)
                            if (Biped2Anim == PlayerAnimation.Turn)
                            {
                                _bipedModel2.AnimInfo.Flags[0] &= ~AnimFlags.NoLoop;
                                _bipedModel2.AnimInfo.Flags[0] |= AnimFlags.Reverse;
                            }
                            if (Biped1Anim == PlayerAnimation.Turn)
                            {
                                _bipedModel1.AnimInfo.Flags[0] &= ~AnimFlags.NoLoop;
                                _bipedModel1.AnimInfo.Flags[0] |= AnimFlags.Reverse;
                            }
                        }
                        else if (aimX < -3)
                        {
                            _timeIdle = 0;
                            anim1 = PlayerAnimation.Turn;
                            if (Biped2Anim == PlayerAnimation.Turn)
                            {
                                _bipedModel2.AnimInfo.Flags[0] &= ~AnimFlags.NoLoop;
                                _bipedModel2.AnimInfo.Flags[0] &= ~AnimFlags.Reverse;
                            }
                            if (Biped1Anim == PlayerAnimation.Turn)
                            {
                                _bipedModel1.AnimInfo.Flags[0] &= ~AnimFlags.NoLoop;
                                _bipedModel1.AnimInfo.Flags[0] &= ~AnimFlags.Reverse;
                            }
                        }
                    }
                }
                if (Controls.KeyboardAim || IsBot)
                {
                    UpdateAimX(_buttonAimX);
                    UpdateAimY(_buttonAimY);
                    if (!IsBot)
                    {
                        // itodo: button aim (see free cam code for FPS-independent stuff)
                    }
                }
                if (HostShieldWall)
                {
                    ShieldWallInput(); // recomp: plant/drop the Trooper's barrier + its firing slit (PlayerShield.cs)
                }
                bool jumping = false;
                if (HostWallCling && WallClingInput())
                {
                    jumping = true; // recomp: the Trooper's wall jump (PlayerWallCling.cs)
                }
                if (!Flags2.TestAny(PlayerFlags2.BipedLock | PlayerFlags2.BipedStuck) && !ShieldWallLocked && !WallClingHeld && !ParalyzerStunned
                    && !(HostGrapplePoints != null && GrappleSwinging)) // recomp: stunned = no moving or jumping; on a grapple rope too (PlayerGrapple.cs)
                {
                    // unimpl-controls: the game also tests for either the free strafe flag, or the strafe button held
                    // and later, for up/down, it tests for either flag, or the look button not held

                    // recomp: sign = the axis's part of the press, +-1 on the d-pad (360-degree stick, PlayerStickPush.cs)
                    void MoveRightLeft(PlayerAnimation walkAnim, float sign)
                    {
                        Flags1 |= PlayerFlags1.Strafing;
                        Flags1 |= PlayerFlags1.MovingBiped;
                        if (Flags1.TestFlag(PlayerFlags1.Standing))
                        {
                            Flags1 |= PlayerFlags1.Walking;
                        }
                        else
                        {
                            Flags1 &= ~PlayerFlags1.Walking;
                        }
                        float traction = Fixed.ToFloat(Values.StrafeBipedTraction);
                        if (_jumpPadControlLockMin > 0)
                        {
                            traction *= Fixed.ToFloat(Values.JumpPadSlideFactor);
                        }
                        else if (Flags1.TestFlag(PlayerFlags1.Standing) && _slipperiness != 0)
                        {
                            traction *= Metadata.TractionFactors[_slipperiness];
                        }
                        if (_jumpPadControlLockMin <= 0)
                        {
                            traction *= MovePushScale; // recomp: a part stick push (PlayerStickPush.cs)
                        }
                        speedDelta.X -= _field78 * traction * sign;
                        speedDelta.Z -= _field7C * traction * sign;
                        if (!Controls.MoveUp.IsDown && !Controls.MoveDown.IsDown
                            && Flags1.TestFlag(PlayerFlags1.Grounded) && _timeSinceJumpPad > 7 * 2) // todo: FPS stuff
                        {
                            anim1 = walkAnim;
                        }
                        if (!EquipInfo.Zoomed)
                        {
                            _field684 += Fixed.ToFloat(Values.Field114) * sign * _tiltAdd;
                            _field684 = Math.Clamp(_field684, -180, 180);
                        }
                    }

                    void MoveForwardBack(PlayerAnimation walkAnim, float sign)
                    {
                        Flags1 |= PlayerFlags1.MovingBiped;
                        if (Flags1.TestFlag(PlayerFlags1.Standing))
                        {
                            Flags1 |= PlayerFlags1.Walking;
                        }
                        else
                        {
                            Flags1 &= ~PlayerFlags1.Walking;
                        }
                        float traction = Fixed.ToFloat(Values.WalkBipedTraction);
                        if (_jumpPadControlLockMin > 0)
                        {
                            traction *= Fixed.ToFloat(Values.JumpPadSlideFactor);
                        }
                        else if (Flags1.TestFlag(PlayerFlags1.Standing) && _slipperiness != 0)
                        {
                            traction *= Metadata.TractionFactors[_slipperiness];
                        }
                        if (_jumpPadControlLockMin <= 0)
                        {
                            traction *= MovePushScale;
                        }
                        speedDelta.X += _field70 * traction * sign;
                        speedDelta.Z += _field74 * traction * sign;
                        if (Flags1.TestFlag(PlayerFlags1.Grounded) && _timeSinceJumpPad > 7 * 2) // todo: FPS stuff
                        {
                            anim1 = walkAnim;
                        }
                        if (!EquipInfo.Zoomed)
                        {
                            _field688 += Fixed.ToFloat(Values.Field114) * sign * _tiltAdd;
                            _field688 = Math.Clamp(_field688, -180, 180);
                        }
                    }

                    float moveRight = MoveRightAxis, moveForward = MoveForwardAxis; // recomp: the d-pad's, or the stick's (PlayerStickPush.cs)
                    if (moveRight > 0)
                    {
                        MoveRightLeft(PlayerAnimation.WalkRight, sign: moveRight);
                    }
                    else if (moveRight < 0)
                    {
                        MoveRightLeft(PlayerAnimation.WalkLeft, sign: moveRight);
                    }
                    if (_field684 < Fixed.ToFloat(500) && _field684 > Fixed.ToFloat(-500))
                    {
                        _field684 = 0;
                    }
                    else
                    {
                        _field684 *= _tiltDecay;
                    }
                    if (moveForward > 0)
                    {
                        MoveForwardBack(PlayerAnimation.WalkForward, sign: moveForward);
                    }
                    else if (moveForward < 0)
                    {
                        MoveForwardBack(PlayerAnimation.WalkBackward, sign: moveForward);
                    }
                    if (_field688 < Fixed.ToFloat(500) && _field688 > Fixed.ToFloat(-500))
                    {
                        _field688 = 0;
                    }
                    else
                    {
                        _field688 *= _tiltDecay;
                    }
                    if (Cheats.UnlimitedJumps)
                    {
                        Flags1 &= ~PlayerFlags1.UsedJump;
                    }
                    // unimpl-controls: in the up/down code path, the game processes aim reset if that flag is off
                    // unimpl-controls: the aim input disable flag is also checked by the game
                    // recomp: under water in an Echoes arena an air press is the Gravity Boost's (PlayerEchoesMoves.cs)
                    // recomp: map maker water: each press under water is a stroke up (PlayerEchoesMoves.cs SwimPress)
                    if (_jumpPadControlLockMin == 0 && (Controls.Jump.IsPressed || TouchJumpPressed)
                        && (!Flags1.TestFlag(PlayerFlags1.UsedJump) || HostSwimWater && EchoesSubmerged)
                        && !(HostEchoesMoves && EchoesMovesAirPress()) && !(HostSwimWater && SwimPress()))
                    {
                        // recomp: double tap jump is hard coded as an alternate condition to the jump input (TouchJumpPressed)
                        jumping = true;
                        // recomp: in an Echoes arena a jump just after leaving the floor is still a ground jump (PlayerEchoesMoves.cs)
                        if (!(HostEchoesMoves ? EchoesMovesGroundJump() : Flags1.TestFlag(PlayerFlags1.Standing))
                            || !_abilities.TestFlag(AbilityFlags.SpaceJump))
                        {
                            Flags1 |= PlayerFlags1.UsedJump;
                        }
                        if (IsPrimeHunter)
                        {
                            Speed = Speed.WithY(0.35f); // todo: FPS stuff?
                        }
                        else
                        {
                            Speed = Speed.WithY(Fixed.ToFloat(Values.JumpSpeed)); // todo: FPS stuff?
                        }
                        _gravityHold = 2;
                        _timeSinceGrounded = 8 * 2; // todo: FPS stuff
                        PlayHunterSfx(HunterSfx.Jump);
                    }
                }
                // unimpl-controls: the game attempts to play free look SFX, but they don't exist
                // --> it does this in between L/R/U/D and jump, while we have jump in the condition above
                if (jumping || _timeSinceJumpPad == 1)
                {
                    animFlags1 = AnimFlags.NoLoop;
                    if (Controls.MoveUp.IsDown)
                    {
                        anim1 = PlayerAnimation.JumpForward;
                    }
                    else if (Controls.MoveDown.IsDown)
                    {
                        anim1 = PlayerAnimation.JumpBack;
                    }
                    else if (Controls.MoveLeft.IsDown)
                    {
                        anim1 = PlayerAnimation.JumpLeft;
                    }
                    else if (Controls.MoveRight.IsDown)
                    {
                        anim1 = PlayerAnimation.JumpRight;
                    }
                    else
                    {
                        anim1 = PlayerAnimation.JumpNeutral;
                    }
                }
            }
            ProcessMovement();
            UpdateCamera();
            UpdateAimVecs();
            if (_frozenTimer == 0 && _health > 0 && !_field6D0)
            {
                bool scanInput = false;
                if (ScanVisor)
                {
                    scanInput = true;
                    if (!_scanning && Controls.Scan.IsPressed || _scanning && Controls.Scan.IsDown)
                    {
                        UpdateScanning(scanning: true);
                    }
                    else
                    {
                        UpdateScanning(scanning: false);
                        if (Controls.Scan != Controls.Shoot
                            && (Controls.Shoot.IsPressed || Controls.Morph.IsPressed))
                        {
                            SwitchVisors(reset: false);
                            scanInput = false;
                        }
                    }
                    if (EquipInfo.ChargeLevel > 0)
                    {
                        EquipInfo.ChargeLevel = 0;
                        StopBeamChargeSfx(CurrentWeapon);
                    }
                }
                if (!scanInput && !IsUnmorphing)
                {
                    if (!Controls.Shoot.IsDown)
                    {
                        Flags2 &= ~PlayerFlags2.Shooting;
                    }
                    else if (Controls.Shoot.IsPressed || !Flags2.TestFlag(PlayerFlags2.NoShotsFired))
                    {
                        Flags2 |= PlayerFlags2.Shooting;
                        Flags2 &= ~PlayerFlags2.NoShotsFired;
                    }
                    if (!_availableCharges[CurrentWeapon] || !EquipWeapon.Flags.TestFlag(WeaponFlags.CanCharge))
                    {
                        EquipInfo.ChargeLevel = 0;
                    }
                    else
                    {
                        bool releaseCharge = false;
                        if (!Flags2.TestFlag(PlayerFlags2.Shooting) || EquipInfo.Ammo < EquipWeapon.ChargeCost)
                        {
                            releaseCharge = true; // charge released/insufficient
                        }
                        else
                        {
                            if (EquipInfo.ChargeLevel > 0 && GunAnimation != GunAnimation.MissileClose)
                            {
                                // the game doesn't need this condition, but we do because "the next frame will
                                // overwrite it" type stuff isn't guaranteed to get in ahead of the audio system
                                if ((CurrentWeapon != BeamType.PowerBeam
                                    || EquipInfo.ChargeLevel >= EquipInfo.Weapon.MinCharge * 2) // todo: FPS stuff
                                    && !HyperBeamRapidCharge) // recomp: Hyper Mode rapid fire hums no charge (PlayerHyperBeam.cs)
                                {
                                    PlayBeamChargeSfx(CurrentWeapon);
                                }
                                if (Biped2Flags.TestFlag(AnimFlags.Ended) || Biped2Anim == PlayerAnimation.Charge
                                    || Biped2Anim == PlayerAnimation.Shoot && Biped2Frame > 8)
                                {
                                    anim2 = PlayerAnimation.Charge;
                                }
                            }
                            if (EquipInfo.ChargeLevel >= EquipWeapon.FullCharge * 2) // todo: FPS stuff
                            {
                                EquipInfo.SmokeLevel += EquipWeapon.SmokeChargeAmount;
                                EquipInfo.SmokeLevel = (ushort)Math.Min(EquipInfo.SmokeLevel, EquipWeapon.SmokeStart * 2); // todo: FPS stuff
                            }
                            else
                            {
                                EquipInfo.ChargeLevel++;
                                int minCharge = EquipWeapon.MinCharge * 2; // todo: FPS stuff
                                if (EquipInfo.ChargeLevel > minCharge)
                                {
                                    int fullCharge = EquipWeapon.FullCharge * 2; // todo: FPS stuff
                                    int chargeCost = EquipWeapon.ChargeCost * 2; // todo: FPS stuff
                                    int minCost = EquipWeapon.MinChargeCost * 2; // todo: FPS stuff
                                    int cost = minCost + (chargeCost - minCost) * (EquipInfo.ChargeLevel - minCharge) / (fullCharge - minCharge);
                                    if (EquipInfo.Ammo < cost / 2) // todo: FPS stuff
                                    {
                                        EquipInfo.ChargeLevel--;
                                    }
                                }
                            }
                            // todo?: auto release
                        }
                        if (releaseCharge)
                        {
                            StopBeamChargeSfx(CurrentWeapon);
                            if (EquipInfo.ChargeLevel >= EquipWeapon.MinCharge * 2 // todo: FPS stuff
                                && !HyperBeamRapidCharge) // recomp: releasing Hyper Mode rapid fire fires nothing more
                            {
                                TryFireWeapon();
                                anim2 = PlayerAnimation.ChargeShoot;
                                animFlags2 = AnimFlags.NoLoop;
                            }
                            EquipInfo.ChargeLevel = 0;
                        }
                    }
                    if (EquipWeapon.Flags.TestFlag(WeaponFlags.CanZoom)) // (recomp: the Trooper's barrier is off while a zooming weapon is equipped, PlayerShield.cs)
                    {
                        if (_hostZoomStep)
                        {
                            HostZoomStepPresses(); // recomp: ZOOM STEP's tiers
                        }
                        else if (Controls.Zoom.IsPressed)
                        {
                            UpdateZoom(!EquipInfo.Zoomed);
                        }
                        if (EquipInfo.Zoomed && CameraSequence.Current == null)
                        {
                            // note: the game does this during cam seqs, resulting in the FOV thrashing a bit, but it has no visible effect
                            // since the sin/cos values for projection are set aside in the cam info update that's already occurred above.
                            float zoomFov = Fixed.ToFloat(EquipInfo.Weapon.ZoomFov);
                            if (!_hostZoomStep || _hostZoomTarget) // (recomp: ZOOM STEP takes the target zoom only when asked)
                            {
                                float target = ZoomTargetHalfFov(zoomFov); // (recomp: the game's target check, moved there)
                                if (_hostZoomStep && target >= zoomFov)
                                {
                                    HostZoomTarget(false); // recomp: the target left the cone: back to the first zoom
                                }
                                zoomFov = target;
                            }
                            zoomFov *= 2;
                            float currentFov = CameraInfo.Fov;
                            // recomp: the game steps 2 degrees of half FOV a 30 Hz tick (0x02025E98), 2 of full FOV a 60 Hz frame;
                            // MphRead stepped 4 (twice as fast)
                            float fovStep = HostVanillaZoom ? 2 : 2 * 2;
                            if (zoomFov > currentFov)
                            {
                                currentFov += fovStep;
                                if (currentFov > zoomFov)
                                {
                                    currentFov = zoomFov;
                                }
                            }
                            else if (zoomFov < currentFov)
                            {
                                currentFov -= fovStep;
                                if (currentFov < zoomFov)
                                {
                                    currentFov = zoomFov;
                                }
                            }
                            CameraInfo.Fov = currentFov;
                        }
                    }
                    bool paralyzerPending = ParalyzerPendingShot(); // recomp: a Paralyzer press inside its cooldown (PlayerParalyzer.cs)
                    // recomp (11-13): a network client's copy of another seat fires its Omega Cannon when the host's snapshot says it fired (PlayerNetConfirm.cs)
                    if (NetOmegaPuppetShot() ?? ((Controls.Shoot.IsPressed && EquipInfo.ChargeLevel <= 1 * 2 // todo: FPS stuff
                        || EquipWeapon.Flags.TestFlag(WeaponFlags.RepeatFire) && Flags2.TestFlag(PlayerFlags2.Shooting)
                        && (!EquipWeapon.Flags.TestFlag(WeaponFlags.CanCharge) || EquipInfo.ChargeLevel < EquipWeapon.MinCharge * 2) // todo: FPS stuff
                        || paralyzerPending)
                        && !BotSightHold())) // recomp: a bot holds its uncharged / repeat shot while its target is behind a wall (PlayerAiSight.cs)
                    {
                        if (TryFireWeapon())
                        {
                            _paralyzerPressPending = false; // recomp
                            anim2 = PlayerAnimation.Shoot;
                            animFlags2 |= AnimFlags.NoLoop;
                            if (Biped2Anim == PlayerAnimation.Shoot)
                            {
                                SetBiped2Animation(PlayerAnimation.Shoot, Biped2Flags);
                            }
                        }
                    }
                    // recomp: Fruity P2, a match host's seat fires the shots its device fired (its trigger fires none: PlayerNetShotEvents.cs)
                    if (NetFireReady() > 0)
                    {
                        _paralyzerPressPending = false;
                        anim2 = PlayerAnimation.Shoot;
                        animFlags2 |= AnimFlags.NoLoop;
                        if (Biped2Anim == PlayerAnimation.Shoot)
                        {
                            SetBiped2Animation(PlayerAnimation.Shoot, Biped2Flags);
                        }
                    }
                    // the game doesn't require pressed here, but presumably the control scheme would have the pressed flag
                    // todo: use the ability flag for the morph touch button too, even though the game doesn't
                    if (!Flags2.TestFlag(PlayerFlags2.BipedStuck) && !ShieldWallLocked && !ParalyzerStunned && _abilities.TestFlag(AbilityFlags.AltForm)
                        && Controls.Morph.IsPressed || IsMainPlayer && CameraSequence.Current?.ForceAlt == true)
                    {
                        if (TrySwitchForms() && HudViewer && IsMorphing) // recomp: HudViewer, was IsMainPlayer
                        {
                            // the game only does this when using the touch screen button, but this is equivalent,
                            // and we want to call this beause it updates the reticle expansion
                            HudOnMorphStart();
                        }
                        anim1 = PlayerAnimation.Morph;
                        anim2 = PlayerAnimation.Morph;
                    }
                }
                if (_jumpPadSameArc && JumpPadEntity.HostSameArcSteer && Flags1.TestFlag(PlayerFlags1.UsedJumpPad) && SameArcSteer(speedDelta, _field70, _field74, out Vector3 sameArcFb))
                {
                    speedDelta = sameArcFb; // host hook (Echoes arenas): left/right steered across the push, forward/back left to MPH's rule, see SameArcSteer
                }
                if (HostWallCling)
                {
                    speedDelta = WallClingSteer(speedDelta); // recomp: a wall jump's kick-off (PlayerWallCling.cs)
                }
                speedDelta = KnockSteerCut(speedDelta); // recomp: an Echoes turret shot's knockback (PlayerEchoesSeat.cs)
                float magBefore = MathF.Sqrt(Speed.X * Speed.X + Speed.Z * Speed.Z);
                Speed += speedDelta; // todo: FPS stuff?
                float magAfter = MathF.Sqrt(Speed.X * Speed.X + Speed.Z * Speed.Z);
                // recomp: a part stick push tops out at that part of the speed (PlayerStickPush.cs); a jump pad's flight
                // keeps the whole cap, and speed already above it (air momentum) is kept as vanilla keeps it
                float walkCap = _hSpeedCap;
                if (_jumpPadControlLockMin <= 0 && !Flags1.TestFlag(PlayerFlags1.UsedJumpPad))
                {
                    walkCap *= MovePushScale;
                }
                if (magAfter > magBefore && magAfter > walkCap)
                {
                    float factor;
                    if (magBefore <= walkCap)
                    {
                        factor = walkCap / magAfter;
                    }
                    else
                    {
                        factor = magBefore / magAfter;
                    }
                    Speed = Speed.WithX(Speed.X * factor).WithZ(Speed.Z * factor);
                }
                if (EquipInfo.Zoomed)
                {
                    Vector3 diff = _gunVec1 - _facingVector;
                    // recomp: the game's 0x4CC / 4096 a 30 Hz tick (0x02026100) is 1 - sqrt(1 - 0.2998) = 0.1632 a 60 Hz frame
                    _facingVector += diff * (HostVanillaZoom ? 0.1632f : 0.3f / 2); // todo: FPS stuff
                    _facingVector = _facingVector.Normalized();
                }
                if (anim1 == PlayerAnimation.None)
                {
                    if (Flags1.TestFlag(PlayerFlags1.Grounded))
                    {
                        if (Biped1Anim == PlayerAnimation.Idle)
                        {
                            if (++_timeIdle > 300 * 2 && _timeSinceInput > 300 * 2) // todo: FPS stuff
                            {
                                SetBiped1Animation(PlayerAnimation.Flourish, AnimFlags.NoLoop);
                            }
                        }
                        else if (!Biped1Flags.TestFlag(AnimFlags.NoLoop) || Biped1Flags.TestFlag(AnimFlags.Ended))
                        {
                            _timeIdle = 0;
                            SetBiped1Animation(PlayerAnimation.Idle, AnimFlags.None);
                        }
                    }
                }
                else if (anim1 != Biped1Anim || anim1 == PlayerAnimation.JumpForward || anim1 == PlayerAnimation.JumpBack
                    || anim1 == PlayerAnimation.JumpLeft || anim1 == PlayerAnimation.JumpRight || anim1 == PlayerAnimation.JumpNeutral)
                {
                    SetBiped1Animation(anim1, animFlags1);
                }
                if (anim2 == PlayerAnimation.None)
                {
                    if ((!Biped2Flags.TestFlag(AnimFlags.NoLoop) || Biped2Flags.TestFlag(AnimFlags.Ended)) && Biped2Anim != Biped1Anim)
                    {
                        SetBiped2Animation(Biped1Anim, Biped1Flags);
                        _bipedModel2.AnimInfo.Frame[0] = Biped1Frame;
                    }
                }
                else if (anim2 != Biped2Anim)
                {
                    SetBiped2Animation(anim2, animFlags2);
                }
            }
        }

        private bool TryFireWeapon()
        {
            if (ShieldWallStaggered)
            {
                return false; // recomp: staggering after the Trooper's barrier broke (PlayerShield.cs)
            }
            if (!Flags2.TestFlag(PlayerFlags2.Cloaking))
            {
                _cloakTimer = 0;
            }
            if (AttachedEnemy != null)
            {
                return false;
            }
            if (NetTriggerHeld())
            {
                return false; // recomp: Fruity P2, a match host's seat its device's shot events fire, not its trigger (PlayerNetShotEvents.cs)
            }
            bool pressed = Controls.Shoot.IsPressed;
            bool hostShot = NetOmegaPuppetShot() == true; // recomp: a puppet's Omega Cannon shot the host already fired (PlayerNetConfirm.cs)
            hostShot |= _netFiringEvent != null; // recomp: Fruity P2, a shot its device fired (the device judged the cooldown and gun)
            if (pressed || CurrentWeapon != BeamType.PowerBeam)
            {
                _autofireCooldown = (ushort)(EquipWeapon.AutofireCooldown * 2); // todo: FPS stuff
                _powerBeamAutofire = 0;
            }
            else
            {
                if (_powerBeamAutofire < UInt16.MaxValue)
                {
                    _powerBeamAutofire++;
                }
                // basically adds 0, 1, or 2 to the base autofire cooldown depending on how long the PB has repeated fire
                // --> could add more, but the min charge is reaached quickly
                int pbAuto = Math.Min(_powerBeamAutofire / 2, 90); // todo: FPS stuff
                pbAuto = (int)(pbAuto * 15 / 90f);
                if (HostFirstHunt)
                {
                    pbAuto = 0; // recomp: First Hunt's held Power Beam keeps its rate (weapon +0x5; FirstHunt/PlayerFirstHunt.cs)
                }
                _autofireCooldown = (ushort)((pbAuto + EquipWeapon.AutofireCooldown) * 2); // todo: FPS stuff
            }
            if ((_timeSinceShot < EquipWeapon.ShotCooldown * 2 // todo: FPS stuff
                || !pressed && _timeSinceShot < _autofireCooldown)
                && (!IsBot || !AiData.Flags2.TestFlag(AiFlags2.Bit20)) && !hostShot)
            {
                NetCountShot(NetShotCooldown, pressed); // recomp: network play's shot report (PlayerNetShots.cs)
                return false;
            }
            if (GunAnimation == GunAnimation.UpDown && !hostShot)
            {
                NetCountShot(NetShotGunLowered, pressed);
                return false;
            }
            Vector3 origin = _muzzlePos;
            Vector3 shotVec = _aimPosition - _muzzlePos;
            if (_disruptedTimer > 0 && _netFiringEvent == null) // recomp: + not a device's shot event (its device's aim was disrupted already)
            {
                // random values between -3 and 3
                shotVec.X += Fixed.ToFloat((int)Rng.GetRandomInt2(24576) - 12288);
                shotVec.Y += Fixed.ToFloat((int)Rng.GetRandomInt2(24576) - 12288);
                shotVec.Z += Fixed.ToFloat((int)Rng.GetRandomInt2(24576) - 12288);
            }
            shotVec = shotVec.Normalized();
            NetEventShotRay(ref origin, ref shotVec); // recomp: Fruity P2, a device's shot event leaves where and as it left there
            WeaponInfo curWeapon = EquipInfo.Weapon;
            if (IsPrimeHunter && CurrentWeapon != BeamType.HyperBeam) // recomp: its affinity row's stream is Dark Samus's alone (owner 12-23), who holds that row already
            {
                // todo?: make this more solid to avoid e.g. the battlehammer ammo cost thing
                EquipInfo.Weapon = PirateBlaster.Info(CurrentWeapon, affinity: true); // recomp: was Weapons.Current[+ 9]
            }
            if (IsBot && GameState.SinglePlayer)
            {
                UpdateAdventureModeBotWeapon();
            }
            BeamSpawnFlags flags = BeamSpawnFlags.NoMuzzle;
            if (_doubleDmgTimer > 0)
            {
                flags |= BeamSpawnFlags.DoubleDamage;
            }
            else if (IsPrimeHunter)
            {
                flags |= BeamSpawnFlags.PrimeHunter;
            }
            ShotLogFire(shotVec); // recomp dev: TRY CONTROLS shot log (PlayerShotLog.cs)
            _hitClaimFiring = true; // recomp: the beams spawned here are this shot's (PlayerHitClaims.cs)
            BeamResultFlags result = BeamProjectileEntity.Spawn(this, EquipInfo, origin, shotVec, flags, NodeRef, _scene); // recomp: origin, was _muzzlePos
            _hitClaimFiring = false;
            if (result == BeamResultFlags.NoSpawn)
            {
                EquipInfo.Weapon = curWeapon;
                PlayBeamEmptySfx(EquipInfo.Weapon.Beam);
                NetCountShot(NetShotNoSpawn, pressed);
                return false;
            }
            // recomp: Fruity P2, a device's own shot goes to the host as an event; the event's number goes in the shot check's log
            NetCountShot(-1, pressed, origin, shotVec, _netFiringEvent?.Seq ?? NetLogShotEvent(curWeapon, origin, shotVec));
            NetLogHostShot(curWeapon, origin, shotVec); // recomp: Fruity P2, a served host's snapshots carry it to the clients' copies
            if (GameEvents.Any) GameEvents.Raise("fire", SlotIndex, curWeapon.Beam.ToString(), EquipInfo.ChargeLevel >= curWeapon.MinCharge * 2); // recomp: mod event (GameEvents.cs)
            // todo: update license stats
            GameState.ShotsFired[SlotIndex]++; // recomp (Gaming Hub): SHOTS FIRED
            _timeSinceShot = 0;
            OnPirateBlasterShot(curWeapon); // recomp: the Pirate Blaster's burst (PlayerPirateBlaster.cs)
            if (HudViewer) // recomp: HudViewer, was IsMainPlayer
            {
                HudOnFiredShot();
            }
            if (CurrentWeapon == BeamType.Missile)
            {
                Flags1 |= PlayerFlags1.ShotMissile;
            }
            if (EquipInfo.ChargeLevel < EquipWeapon.MinCharge * 2) // todo: FPS stuff
            {
                Flags1 |= PlayerFlags1.ShotUncharged;
            }
            else
            {
                Flags1 |= PlayerFlags1.ShotCharged;
            }
            if (_muzzleEffect == null || !EquipWeapon.Flags.TestFlag(WeaponFlags.Continuous))
            {
                if (_muzzleEffect != null)
                {
                    _scene.UnlinkEffectEntry(_muzzleEffect);
                    _muzzleEffect = null;
                }
                // recomp: the shot's own flash instead (BeamHyperShot.cs)
                _hyperOwnFlash = CurrentWeapon == BeamType.HyperBeam && (HyperBeam.Streams(EquipInfo.Weapon)
                    || EquipInfo.ChargeLevel < EquipInfo.Weapon.FullCharge * 2); // (all but the orb shot's) todo: FPS stuff
                int effectId = Metadata.MuzzleEffectIds[ChargeFxIndex]; // recomp: ChargeFxIndex, the Hyper Beam's in blue
                _muzzleEffect = _scene.SpawnEffectGetEntry(effectId, _gunVec2, _gunVec1, FxMuzzlePos); // recomp: HostFxMuzzle
                // recomp: the Pirate Blaster's first bolt with the Prime look hides the Power Beam's yellow tip blast too, as
                // bolts 2-3 do (PlayerPirateBlaster.cs; release 0.2.0 F4: "yellow first then red ... can it just be red?")
                if (_muzzleEffect != null && (!IsMainPlayer || CurrentWeapon == BeamType.PirateBlaster && HostOwnPirateBlasterLook
                    || _hyperOwnFlash || HostOwnBeamLook(CurrentWeapon))) // recomp: the app's Brawl / Corruption look

                {
                    _muzzleEffect.SetDrawEnabled(false);
                }
            }
            bool charged;
            if (EquipInfo.Weapon.Flags.TestFlag(WeaponFlags.PartialCharge))
            {
                charged = Flags1.TestFlag(PlayerFlags1.ShotCharged);
            }
            else
            {
                charged = EquipInfo.ChargeLevel >= EquipInfo.Weapon.FullCharge * 2; // todo: FPS stuff
            }
            bool continuous = EquipInfo.Weapon.Flags.TestFlag(WeaponFlags.Continuous);
            bool homing = result.TestFlag(BeamResultFlags.Homing);
            float amountA = 0x3FFF * _shockCoilTimer / (30f * 2); // todo: FPS stuff
            PlayBeamShotSfx(EquipInfo.Weapon.Beam, charged, continuous, homing, amountA);
            if (EquipInfo.Weapon.Beam == BeamType.Imperialist && EquipInfo.Ammo >= EquipInfo.Weapon.AmmoCost)
            {
                _soundSource.PlaySfx(SfxId.SNIPER_RELOAD);
            }
            EquipInfo.Weapon = curWeapon;
            // recomp: a network client leaves the unequip to the host (PlayerNet.cs NetApply replays it when the host's
            // snapshot drops the cannon): its own switch to the next weapon was pushed with this shot's press and reached
            // the host first, so the host never fired and kept the cannon (Discord report 11-12: guest's cannon unusable).
            // (11-13) A puppet fires it only once the host's snapshot dropped it, and unequips it here
            if (!NetClient || NetOmegaShotHere())
            {
                UnequipOmegaCannon(); // todo?: set the flag if wifi
            }
            return true;
        }

        public void ResetAdventureModeBotWeapon()
        {
            EquipInfo.DrawFuncIds[0] = 255;
            EquipInfo.DrawFuncIds[1] = 255;
            EquipInfo.DmgDirTypes[0] = 255;
            EquipInfo.DmgDirTypes[1] = 255;
            EquipInfo.UnchargedDamage = UInt16.MaxValue;
            EquipInfo.HeadshotDamage = UInt16.MaxValue;
            EquipInfo.MinChargeDamage = UInt16.MaxValue;
            EquipInfo.ChargedDamage = UInt16.MaxValue;
            EquipInfo.MinChargeHeadshotDamage = UInt16.MaxValue;
            EquipInfo.ChargedHeadshotDamage = UInt16.MaxValue;
            EquipInfo.SplashDamage = UInt16.MaxValue;
            EquipInfo.MinChargeSplashDamage = UInt16.MaxValue;
            EquipInfo.ChargedSplashDamage = UInt16.MaxValue;
            EquipInfo.HomingTolerance = Int32.MaxValue;
            EquipInfo.InfiniteAmmo = false;
        }

        private void UpdateAdventureModeBotWeapon()
        {
            int encounter = GameState.EncounterState[SlotIndex];
            if (encounter == 1 || encounter == 3 || encounter == 4)
            {
                if (Hunter == Hunter.Kanden)
                {
                    EquipInfo.HomingTolerance = 4006;
                }
                else if (Hunter == Hunter.Spire || Hunter == Hunter.Weavel)
                {
                    EquipInfo.DmgDirTypes[0] = 0;
                    EquipInfo.DmgDirTypes[1] = 0;
                }
            }
            int index;
            if (Hunter == Hunter.Guardian)
            {
                index = 0;
                if (EquipInfo.Weapon.Beam == BeamType.Magmaul)
                {
                    EquipInfo.DrawFuncIds[0] = 22;
                    EquipInfo.DrawFuncIds[1] = 22;
                }
            }
            else if (encounter == 1 || encounter == 3 || encounter == 4)
            {
                index = 1;
            }
            else if (BotLevel == 0)
            {
                index = 2;
            }
            else if (BotLevel == 1)
            {
                index = 3;
            }
            else // if (BotLevel == 2)
            {
                // note: the game uses index 3, not index 4, for out-of-range bot levels
                index = 4;
            }
            if (encounter == 3 && Hunter == Hunter.Trace)
            {
                EquipInfo.UnchargedDamage = 50;
                EquipInfo.HeadshotDamage = 50;
            }
            else if (EquipInfo.Weapon.Beam != BeamType.OmegaCannon) // the game doesn't have this check
            {
                Weapons.BotWeaponValues values = Weapons.BotWeapons[index][(int)EquipInfo.Weapon.Beam];
                EquipInfo.UnchargedDamage = values.UnchargedDamage;
                EquipInfo.HeadshotDamage = values.UnchargedDamage;
                EquipInfo.MinChargeDamage = values.ChargedDamage;
                EquipInfo.ChargedDamage = values.ChargedDamage;
                EquipInfo.MinChargeHeadshotDamage = values.ChargedDamage;
                EquipInfo.ChargedHeadshotDamage = values.ChargedDamage;
                EquipInfo.SplashDamage = values.SplashDamage;
                EquipInfo.MinChargeSplashDamage = values.ChargedSplashDamage;
                EquipInfo.ChargedSplashDamage = values.ChargedSplashDamage;
            }
            EquipInfo.InfiniteAmmo = true;
        }

        private void ProcessAlt()
        {
            Vector3 speedDelta = Vector3.Zero;
            int animId = -1;
            AnimFlags animFlags = AnimFlags.None;
            Flags1 |= PlayerFlags1.UsedJump;
            if (_frozenTimer == 0 && !ParalyzerStunned && _health > 0) // recomp: a stunned alt form can't roll, attack or unmorph
            {
                // recomp: the game also needs the stylus still (dx4 = dy4 = 0) here (PlayerTouch.cs)
                if ((!Controls.RollRight.IsDown && !Controls.RolltLeft.IsDown && !Controls.RollUp.IsDown && !Controls.RollDown.IsDown
                    && !TouchMoved) || Controls.RollRight.IsPressed || Controls.RolltLeft.IsPressed || Controls.RollUp.IsPressed || Controls.RollDown.IsPressed)
                {
                    Flags1 &= ~PlayerFlags1.AltDirOverride;
                }
                if (_timeSinceMorphCamera > 10 * 2 && !Flags1.TestFlag(PlayerFlags1.AltDirOverride) // todo: FPS stuff
                    && (MathF.Abs(CameraInfo.Field48) >= 1 / 4096f || MathF.Abs(CameraInfo.Field4C) >= 1 / 4096f))
                {
                    _altRollFbX = CameraInfo.Field48;
                    _altRollFbZ = CameraInfo.Field4C;
                    _altRollLrX = CameraInfo.Field50;
                    _altRollLrZ = CameraInfo.Field54;
                }
                // todo?: field35C targeting(?) stuff

                void UpdateAnimation(float aimX, float aimY)
                {
                    if ((Hunter == Hunter.Trace || Hunter == Hunter.Weavel) && Flags1.TestFlag(PlayerFlags1.Grounded))
                    {
                        // sktodo: threshold values
                        if (aimX > 3)
                        {
                            _timeIdle = 0;
                            animId = (int)WeavelAltAnim.Turn; // or TraceAltAnim.MoveBackward
                            animFlags = AnimFlags.Reverse;
                            if (_altModel.AnimInfo.Index[0] == animId)
                            {
                                _altModel.AnimInfo.Flags[0] &= ~AnimFlags.NoLoop;
                                _altModel.AnimInfo.Flags[0] |= AnimFlags.Reverse;
                            }
                        }
                        else if (aimX < -3)
                        {
                            _timeIdle = 0;
                            animId = (int)WeavelAltAnim.Turn; // or TraceAltAnim.MoveBackward
                            if (_altModel.AnimInfo.Index[0] == animId)
                            {
                                _altModel.AnimInfo.Flags[0] &= ~AnimFlags.NoLoop;
                                _altModel.AnimInfo.Flags[0] &= ~AnimFlags.Reverse;
                            }
                        }
                    }
                }

                if (Values.AltFormStrafe != 0)
                {
                    // Trace, Sylux, Weavel
                    if (Controls.MouseAim && !Flags1.TestFlag(PlayerFlags1.NoAimInput) && !IsBot)
                    {
                        float aimY = -Input.MouseDeltaY / 4f; // itodo: x and y sensitivity
                        float aimX = -Input.MouseDeltaX / 4f;
                        if (CameraSequence.Current?.Flags.TestFlag(CamSeqFlags.BlockInput) == true
                            || _scene.FrameAdvance || _scene.FrameAdvanceLastFrame) // skdebug
                        {
                            aimX = aimY = 0;
                        }
                        if (aimX != 0 || aimY != 0)
                        {
                            Input.HasInput = true;
                        }
                        UpdateHudShiftY(aimY);
                        UpdateHudShiftX(aimX);
                        UpdateAimY(aimY);
                        UpdateAimX(aimX);
                        UpdateAnimation(aimX, aimY);
                    }
                    if (Controls.KeyboardAim || IsBot)
                    {
                        UpdateAimX(_buttonAimX);
                        UpdateAimY(_buttonAimY);
                        UpdateAnimation(_buttonAimX, _buttonAimY);
                        if (!IsBot)
                        {
                            // itodo: button aim (see free cam code for FPS-independent stuff)
                        }
                    }
                    if (!Flags2.TestFlag(PlayerFlags2.BipedLock) && (Hunter != Hunter.Trace || !Flags2.TestFlag(PlayerFlags2.AltAttack)))
                    {
                        // unimpl-controls: the game also tests for either the free strafe flag, or the strafe button held
                        // and later, for up/down, it tests for either flag, or the look button not held

                        // per 30 Hz tick vanilla adds the whole traction, caps, then does speed *= factor. Like the rolling forms
                        // below, the friction is split as sqrt(factor) per 60 Hz frame and the traction weighted s / (1 + s), which
                        // lands on vanilla's speed at every tick end. The whole traction every frame (with (1 + factor) / 2
                        // friction) sped Trace, Sylux and Weavel up ~2x as fast as the game: docs/ACCURACY.md A12.
                        float AltStrafeTractionWeight()
                        {
                            return (Flags1.TestFlag(PlayerFlags1.UsedJumpPad) ? 1 : _walkFriction / (1 + _walkFriction)) * MovePushScale;
                        }

                        // recomp: sign = the axis's part of the press, +-1 on the d-pad (360-degree stick, PlayerStickPush.cs)
                        void MoveRightLeft(int walkAnim, float sign)
                        {
                            Flags1 |= PlayerFlags1.Strafing;
                            Flags1 |= PlayerFlags1.MovingBiped;
                            if (Flags1.TestFlag(PlayerFlags1.Standing))
                            {
                                Flags1 |= PlayerFlags1.Walking;
                            }
                            else
                            {
                                Flags1 &= ~PlayerFlags1.Walking;
                            }
                            float traction = Fixed.ToFloat(Values.StrafeBipedTraction);
                            if (_jumpPadControlLockMin > 0)
                            {
                                traction *= Fixed.ToFloat(Values.JumpPadSlideFactor);
                            }
                            traction *= AltStrafeTractionWeight();
                            if (AltCamMoveActive) // recomp: relative to the room's fixed camera (PlayerAltCamMove.cs)
                            {
                                speedDelta.X -= _altRollLrX * traction * sign;
                                speedDelta.Z -= _altRollLrZ * traction * sign;
                                _altCamWish -= new Vector3(_altRollLrX, 0, _altRollLrZ) * sign;
                            }
                            else
                            {
                                speedDelta.X -= _field78 * traction * sign;
                                speedDelta.Z -= _field7C * traction * sign;
                            }
                            if (!EquipInfo.Zoomed)
                            {
                                // todo: update field684 (using sign)
                            }
                            if (Hunter == Hunter.Trace || Hunter == Hunter.Weavel)
                            {
                                animId = walkAnim;
                                animFlags = AnimFlags.None;
                            }
                        }

                        void MoveForwardBack(int walkAnim, float sign)
                        {
                            Flags1 |= PlayerFlags1.MovingBiped;
                            if (Flags1.TestFlag(PlayerFlags1.Standing))
                            {
                                Flags1 |= PlayerFlags1.Walking;
                            }
                            else
                            {
                                Flags1 &= ~PlayerFlags1.Walking;
                            }
                            float traction = Fixed.ToFloat(Values.WalkBipedTraction);
                            if (_jumpPadControlLockMin > 0)
                            {
                                traction *= Fixed.ToFloat(Values.JumpPadSlideFactor);
                            }
                            else if (Flags1.TestFlag(PlayerFlags1.Standing) && _slipperiness != 0)
                            {
                                traction *= Metadata.TractionFactors[_slipperiness];
                            }
                            traction *= AltStrafeTractionWeight();
                            if (AltCamMoveActive) // recomp: relative to the room's fixed camera (PlayerAltCamMove.cs)
                            {
                                speedDelta.X += _altRollFbX * traction * sign;
                                speedDelta.Z += _altRollFbZ * traction * sign;
                                _altCamWish += new Vector3(_altRollFbX, 0, _altRollFbZ) * sign;
                            }
                            else
                            {
                                speedDelta.X += _field70 * traction * sign;
                                speedDelta.Z += _field74 * traction * sign;
                            }
                            if (!EquipInfo.Zoomed)
                            {
                                // todo: update field688 (using sign)
                            }
                            if (Hunter == Hunter.Trace || Hunter == Hunter.Weavel)
                            {
                                animId = walkAnim;
                                animFlags = AnimFlags.None;
                            }
                        }

                        float moveRight = MoveRightAxis, moveForward = MoveForwardAxis; // recomp: the d-pad's, or the stick's (PlayerStickPush.cs)
                        if (moveRight > 0)
                        {
                            MoveRightLeft(walkAnim: 4, sign: moveRight); // TraceAltAnim.MoveRight or WeavelAltAnim.MoveRight
                        }
                        else if (moveRight < 0)
                        {
                            MoveRightLeft(walkAnim: 2, sign: moveRight); // TraceAltAnim.MoveLeft or WeavelAltAnim.MoveLeft
                        }
                        // todo: update field684
                        if (moveForward > 0)
                        {
                            MoveForwardBack(walkAnim: 3, sign: moveForward); // TraceAltAnim.MoveForward or WeavelAltAnim.MoveForward
                        }
                        else if (moveForward < 0)
                        {
                            MoveForwardBack(walkAnim: 5, sign: moveForward); // TraceAltAnim.MoveBackward or WeavelAltAnim.MoveBackward
                        }
                        // todo: update field684
                        // unimpl-controls: in the up/down code path, the game processes aim reset if that flag is off
                    }
                }
                else
                {
                    // Samus, Kanden, Spire, Noxus
                    // recomp: touch roll, before the d-pad's traction like the game (PlayerTouch.cs)
                    speedDelta += TouchRollDelta(traction60: !Flags1.TestFlag(PlayerFlags1.UsedJumpPad));
                    float traction = Fixed.ToFloat(Values.RollAltTraction);
                    if (_jumpPadControlLockMin > 0)
                    {
                        traction *= Fixed.ToFloat(Values.JumpPadSlideFactor);
                    }
                    if (!Flags1.TestFlag(PlayerFlags1.UsedJumpPad))
                    {
                        // per 30 Hz tick vanilla adds the whole traction, caps, then does speed *= factor. With sqrt(factor)
                        // friction per 60 Hz frame (ProcessMovement), adding traction * s / (1 + s) per frame (s = sqrt(factor))
                        // lands on vanilla's speed at every tick end. The whole traction every frame rolled from rest ~2x as
                        // fast as the game, measured in an emulator: docs/ACCURACY.md A8.
                        traction *= _walkFriction / (1 + _walkFriction);
                    }
                    if (_jumpPadControlLockMin <= 0)
                    {
                        traction *= MovePushScale; // recomp: a part stick push (PlayerStickPush.cs)
                    }
                    if (MoveAnalog)
                    {
                        // recomp: the stick's part of each axis (360-degree stick, PlayerStickPush.cs; the roll controls are
                        // the move controls, CampaignHost.ApplyLocalInput); at the d-pad's eight directions the same as below
                        speedDelta.X += (_altRollFbX * HostMoveForward - _altRollLrX * HostMoveRight) * traction;
                        speedDelta.Z += (_altRollFbZ * HostMoveForward - _altRollLrZ * HostMoveRight) * traction;
                    }
                    else
                    {
                        if (Controls.RollUp.IsDown)
                        {
                            speedDelta.X += _altRollFbX * traction;
                            speedDelta.Z += _altRollFbZ * traction;
                        }
                        else if (Controls.RollDown.IsDown)
                        {
                            speedDelta.X -= _altRollFbX * traction;
                            speedDelta.Z -= _altRollFbZ * traction;
                        }
                        if (Controls.RolltLeft.IsDown)
                        {
                            speedDelta.X += _altRollLrX * traction;
                            speedDelta.Z += _altRollLrZ * traction;
                        }
                        else if (Controls.RollRight.IsDown)
                        {
                            speedDelta.X -= _altRollLrX * traction;
                            speedDelta.Z -= _altRollLrZ * traction;
                        }
                    }
                }
                if (!IsMorphing && !SlotBombInput()) // recomp: in the bomb slot the others lay Samus's bomb (PlayerEchoesSeat.cs)
                {
                    if (!HostSlotHeld) // recomp: in the turret's bomb slot she lays bombs (owner D3, PlayerEchoesSeat.cs)
                    {
                        HyperBallInput(); // recomp: Dark Samus's ball hop + Hyper Ball (PlayerHyperBall.cs); no bombs with it
                        AltHopInput(); // recomp: the campaign's hop for alt forms without bombs (PlayerAltHop.cs)
                    }
                    if (_abilities.TestFlag(AbilityFlags.Bombs) && Controls.AltAttack.IsPressed && (!HostHyperBall || HostSlotHeld)
                        && _bombAmmo > 0 && _bombCooldown == 0 && _field35C == null)
                    {
                        SpawnBomb();
                    }
                    if (_abilities.TestFlag(AbilityFlags.NoxusAltAttack))
                    {
                        if (Controls.AltAttack.IsDown)
                        {
                            if (Controls.AltAttack.IsPressed)
                            {
                                _altAttackTime = 1;
                                _altModel.SetAnimation((int)NoxusAltAnim.Extend, AnimFlags.NoLoop);
                            }
                            else if (_altAttackTime > 0)
                            {
                                _altAttackTime++;
                                if (_altAttackTime == 7 * 2) // todo: FPS stuff
                                {
                                    _soundSource.PlaySfx(SfxId.NOX_TOP_ATTACK1);
                                }
                                else
                                {
                                    int startupTime = Values.AltAttackStartup * 2; // todo: FPS stuff
                                    if (_altAttackTime == startupTime / 2)
                                    {
                                        _soundSource.PlaySfx(SfxId.NOX_TOP_ATTACK2, loop: true);
                                    }
                                    else if (_altAttackTime >= startupTime)
                                    {
                                        _altAttackTime = (ushort)startupTime;
                                        Flags2 |= PlayerFlags2.AltAttack;
                                    }
                                }
                            }
                            _altModel.AnimInfo.Frame[0] = (_altAttackTime / 2 * _altModel.AnimInfo.FrameCount[0] - 1)
                                / Values.AltAttackStartup; // todo: FPS stuff ^
                        }
                        else
                        {
                            EndAltAttack();
                        }
                    }
                    if (_abilities.TestFlag(AbilityFlags.SpireAltAttack))
                    {
                        if (Flags2.TestFlag(PlayerFlags2.AltAttack))
                        {
                            if (_altModel.AnimInfo.Flags[0].TestFlag(AnimFlags.Ended))
                            {
                                EndAltAttack();
                            }
                        }
                        else if (Controls.AltAttack.IsPressed)
                        {
                            Flags2 |= PlayerFlags2.AltAttack;
                            _altModel.SetAnimation((int)SpireAltAnim.Attack, AnimFlags.NoLoop);
                            _soundSource.PlaySfx(SfxId.SPIRE_ALT_ATTACK);
                            _spireRockPosR = Position;
                            _spireRockPosL = Position;
                            _spireAltUp = _fieldC0;
                            var cross = Vector3.Cross(_facingVector, _spireAltUp);
                            _spireAltFacing = Vector3.Cross(_spireAltUp, cross).Normalized();
                        }
                    }
                    if (_abilities.TestFlag(AbilityFlags.TraceAltAttack))
                    {
                        if (Flags2.TestFlag(PlayerFlags2.AltAttack) || _altAttackCooldown > 0)
                        {
                            if (Flags1.TestFlag(PlayerFlags1.Standing))
                            {
                                EndAltAttack();
                            }
                        }
                        else if (Controls.AltAttack.IsPressed)
                        {
                            Flags2 |= PlayerFlags2.AltAttack;
                            float attackHSpeed = Fixed.ToFloat(Values.LungeHSpeed);
                            float attackVSpeed = Fixed.ToFloat(Values.LungeVSpeed);
                            float accelX = _field70 * attackHSpeed;
                            float accelZ = _field74 * attackHSpeed;
                            if (_field70 * Speed.X + _field74 * Speed.Z < attackHSpeed)
                            {
                                Speed = Speed.WithX(accelX).WithZ(accelZ);
                            }
                            _accelerationTimer = 6 * 2; // todo: FPS stuff
                            Acceleration = new Vector3(accelX, 0, accelZ);
                            if (Speed.Y < attackVSpeed)
                            {
                                float newYSpeed = Speed.Y + attackVSpeed;
                                if (newYSpeed > attackVSpeed)
                                {
                                    newYSpeed = attackVSpeed;
                                }
                                Speed = Speed.WithY(newYSpeed);
                            }
                            animId = (int)TraceAltAnim.Attack;
                            animFlags = AnimFlags.NoLoop;
                            _soundSource.PlaySfx(SfxId.TRACE_ALT_ATTACK);
                        }
                    }
                    if (HostScoutDrone)
                    {
                        ScoutDroneFire(); // recomp: the Trooper's drone fires its blasters instead (PlayerScoutDrone.cs)
                    }
                    else if (HostCrawl)
                    {
                        CrawlFire(); // recomp: Zero Suit Samus fires her Paralyzer from her army crawl (PlayerCrawl.cs)
                    }
                    else if (_abilities.TestFlag(AbilityFlags.WeavelAltAttack))
                    {
                        if (Flags2.TestFlag(PlayerFlags2.AltAttack) || _altAttackCooldown > 0)
                        {
                            if (Flags1.TestFlag(PlayerFlags1.Standing))
                            {
                                EndAltAttack();
                            }
                        }
                        else if (Controls.AltAttack.IsPressed)
                        {
                            Flags2 |= PlayerFlags2.AltAttack;
                            float attackHSpeed = Fixed.ToFloat(Values.LungeHSpeed);
                            float attackVSpeed = Fixed.ToFloat(Values.LungeVSpeed);
                            if (IsBot && GameState.SinglePlayer && GameState.EncounterState[SlotIndex] == 1)
                            {
                                attackHSpeed = 0.3f;
                                attackVSpeed = 0.45f;
                            }
                            if (_field70 * Speed.X + _field74 * Speed.Z < attackHSpeed)
                            {
                                Speed = Speed.WithX(_field70 * attackHSpeed).WithZ(_field74 * attackHSpeed);
                            }
                            if (Speed.Y < attackVSpeed)
                            {
                                float newYSpeed = Speed.Y + attackVSpeed;
                                if (newYSpeed > attackVSpeed)
                                {
                                    newYSpeed = attackVSpeed;
                                }
                                Speed = Speed.WithY(newYSpeed);
                            }
                            animId = (int)WeavelAltAnim.Attack;
                            animFlags = AnimFlags.NoLoop;
                            _soundSource.PlaySfx(SfxId.WEAVEL_ALT_ATTACK);
                        }
                    }
                    if (_abilities.TestFlag(AbilityFlags.Boost) && AttachedEnemy == null)
                    {
                        // recomp: touch boost (a flick), instead of the button's this frame (PlayerTouch.cs)
                        if (TouchBoost(ref speedDelta))
                        {
                            // (the button's boost waits this frame; its charge is kept, as in the game)
                        }
                        else if (Controls.Boost.IsDown)
                        {
                            // the game plays the boost charge SFX here, but that SFX is empty
                            if (_boostCharge < Values.BoostChargeMax * 2) // todo: FPS stuff
                            {
                                _boostCharge++;
                            }
                        }
                        else
                        {
                            if (_boostCharge > Values.BoostChargeMin * 2) // todo: FPS stuff
                            {
                                if (Features.FullBoostCharge)
                                {
                                    _boostCharge = (ushort)(Values.BoostChargeMax * 2);
                                }
                                if (_boostCharge > 0)
                                {
                                    int sfx = Metadata.HunterSfx[(int)Hunter, (int)HunterSfx.Boost];
                                    _soundSource.PlaySfx(sfx);
                                }
                                float boostHCap = Fixed.ToFloat(Values.BoostSpeedCap) * _boostCharge
                                    / (Values.BoostChargeMax * 2); // todo: FPS stuff
                                if (_hSpeedCap < boostHCap)
                                {
                                    _hSpeedCap = boostHCap;
                                }
                                float factor = Fixed.ToFloat(Values.BoostSpeedMin)
                                    + _boostCharge * (Fixed.ToFloat(Values.BoostSpeedMax) - Fixed.ToFloat(Values.BoostSpeedMin))
                                    / (Values.BoostChargeMax * 2); // todo: FPS stuff
                                speedDelta = speedDelta.AddX(_field70 * factor).AddZ(_field74 * factor);
                                _altAttackCooldown = (ushort)(Values.AltAttackCooldown * 2); // todo: FPS stuff
                                Flags1 |= PlayerFlags1.Boosting;
                                _boostDamage = (ushort)(Values.AltAttackDamage * _boostCharge / (Values.BoostChargeMax * 2)); // todo: FPS stuff
                                if (IsMainPlayer)
                                {
                                    _boostInst.SetAnimation(start: 0, target: 10, frames: 11, afterAnim: 0);
                                }
                                if (_boostEffect != null)
                                {
                                    _scene.UnlinkEffectEntry(_boostEffect);
                                    _boostEffect = null;
                                }
                                _boostEffect = _scene.SpawnEffectGetEntry(136, _gunVec2, _facingVector, Position); // samusDash
                                if (_boostEffect != null)
                                {
                                    _boostEffect.SetElementExtension(true);
                                }
                            }
                            _boostCharge = 0;
                        }
                    }
                }
                if (_jumpPadSameArc && JumpPadEntity.HostSameArcSteer && Flags1.TestFlag(PlayerFlags1.UsedJumpPad) && SameArcSteer(speedDelta, _altRollFbX, _altRollFbZ, out Vector3 sameArcFb))
                {
                    speedDelta = sameArcFb; // host hook (Echoes arenas): left/right steered across the push, forward/back left to MPH's rule, see SameArcSteer
                }
                Vector3 altEdgePush = Vector3.Zero;
                if (Values.AltFormStrafe != 0 && !Flags1.TestFlag(PlayerFlags1.UsedJumpPad) && !AltEdgePushOff && _altEdgeNormal != Vector3.Zero
                    && Vector3.Dot(_altWallNormal.Normalized(), _altEdgeNormal) < 0.7f)
                {
                    // the traction into the last frame's edge at the whole weight, as vanilla's per tick (PlayerAltCamMove.cs)
                    float into = -(speedDelta.X * _altEdgeNormal.X + speedDelta.Z * _altEdgeNormal.Z);
                    if (into > 0)
                    {
                        // vanilla has no part push (d-pad), so a light push still drives into an edge at the whole traction
                        float back = into * ((1 + _walkFriction) / (_walkFriction * MovePushScale) - 1);
                        altEdgePush = -_altEdgeNormal * back; // added past the cap, so sliding along a wall keeps its speed
                    }
                }
                _altEdgeNormal = Vector3.Zero;
                _altWallNormal = Vector3.Zero;
                float magBefore = MathF.Sqrt(Speed.X * Speed.X + Speed.Z * Speed.Z);
                Speed += speedDelta; // todo: FPS stuff?
                float magAfter = MathF.Sqrt(Speed.X * Speed.X + Speed.Z * Speed.Z);
                float capNow = _hSpeedCap;
                // A12 capped the strafe forms at cap * sqrt(factor) here, which measured 2-8% slow against vanilla's top speed
                // (BizHawk, 11-08: Trace .273 vs .288, Sylux .376 vs .384, Weavel .253 vs .273 a tick); the plain cap matches
                // it (.2846, .3839, .2728)
                if (!Flags1.TestFlag(PlayerFlags1.UsedJumpPad))
                {
                    capNow *= MovePushScale; // a part stick push tops out at that part of the speed (PlayerStickPush.cs)
                }
                if (magAfter > magBefore && magAfter > capNow)
                {
                    float factor;
                    if (magBefore <= capNow)
                    {
                        factor = capNow / magAfter;
                    }
                    else
                    {
                        factor = magBefore / magAfter;
                    }
                    Speed = Speed.WithX(Speed.X * factor).WithZ(Speed.Z * factor);
                }
                Speed += altEdgePush;
                if (_field35C != null)
                {
                    Speed = Speed.WithX(0).WithZ(0);
                }
                else if (AttachedEnemy != null)
                {
                    Speed = Speed.WithX(Speed.X / 2).WithZ(Speed.Z / 2);
                }
                // the game doesn't require pressed here, but presumably the control scheme would have the pressed flag
                // the game also doesn't check the ability flag here
                if (_abilities.TestFlag(AbilityFlags.AltForm) && Controls.Morph.IsPressed && !HostSlotHeld // recomp: no unmorphing in the bomb slot
                    || IsMainPlayer && CameraSequence.Current?.ForceBiped == true)
                {
                    TrySwitchForms();
                }
                if (Hunter == Hunter.Trace || Hunter == Hunter.Weavel)
                {
                    AnimationInfo info = _altModel.AnimInfo;
                    if (animId != -1)
                    {
                        if ((info.Index[0] != 1 || info.Flags[0].TestFlag(AnimFlags.Ended)) && animId != info.Index[0])
                        {
                            _altModel.SetAnimation(animId, animFlags);
                        }
                    }
                    else if (info.Index[0] != 0 && (!info.Flags[0].TestFlag(AnimFlags.NoLoop) || info.Flags[0].TestFlag(AnimFlags.Ended)))
                    {
                        _altModel.SetAnimation(0);
                    }
                }
            }
            ProcessMovement();
            UpdateCamera();
        }

        private void SpawnBomb()
        {
            if (GameEvents.Any) GameEvents.Raise("bomb", SlotIndex); // recomp: mod event (GameEvents.cs)
            // todo?: wi-fi condition and alternate function for spawning Lockjaw bombs
            Matrix4 transform = Matrix4.Identity;
            if (Hunter == Hunter.Kanden)
            {
                Matrix4 segMtx = _kandenSegMtx[4];
                transform = GetTransformMatrix(segMtx.Row2.Xyz, segMtx.Row1.Xyz, _kandenSegPos[4]);
            }
            else
            {
                if (Hunter == Hunter.Sylux && SyluxBombCount >= 3)
                {
                    SyluxBombs[2]!.Countdown = 0;
                    SyluxBombs[1]!.Countdown = 0;
                    SyluxBombs[0]!.Countdown = 0;
                    return;
                }
                transform = GetTransformMatrix(Vector3.UnitZ, Vector3.UnitY, Position.AddY(Fixed.ToFloat(-1000)));
            }
            var bomb = BombEntity.Spawn(this, transform, _scene);
            if (bomb != null)
            {
                if (Hunter == Hunter.Sylux)
                {
                    SyluxBombs[SyluxBombCount] = bomb;
                    bomb.BombIndex = SyluxBombCount++;
                    // todo?: wifi stuff
                }
                bomb.NodeRef = NodeRef;
                bomb.Radius = Fixed.ToFloat(Values.BombRadius);
                bomb.SelfRadius = Fixed.ToFloat(Values.BombSelfRadius);
                bomb.Damage = (ushort)Values.BombDamage;
                bomb.EnemyDamage = (ushort)Values.BombEnemyDamage;
                if (IsBot && GameState.SinglePlayer && (Hunter == Hunter.Kanden || Hunter == Hunter.Sylux))
                {
                    int encounter = GameState.EncounterState[SlotIndex];
                    if (encounter == 1 || encounter == 3 || encounter == 4
                        || encounter == 0 && BotLevel == 0)
                    {
                        bomb.Damage = bomb.EnemyDamage = (ushort)(Hunter == Hunter.Kanden ? 2 : 6);
                    }
                    else if (encounter != 0 || BotLevel < 2) // in-game: level !=2
                    {
                        bomb.Damage = bomb.EnemyDamage = (ushort)(Hunter == Hunter.Kanden ? 4 : 3);
                    }
                    else
                    {
                        bomb.Damage = bomb.EnemyDamage = (ushort)(Hunter == Hunter.Kanden ? 8 : 6);
                    }
                }
                if (_doubleDmgTimer > 0)
                {
                    bomb.Damage *= 2;
                    bomb.EnemyDamage *= 2;
                }
                if (_bombAmmo >= 2)
                {
                    _bombRefillTimer = (ushort)(Values.BombRefillTime * 2); // todo: FPS stuff
                }
                _bombAmmo--;
                _bombCooldown = (ushort)(Values.BombCooldown * 2); // todo: FPS stuff
                // recomp: Sylux's ammo is set from the cooldown before it counts down (PlayerProcess), so his next bomb waits
                // one step past the cooldown: one tick in the game, one frame here. One more frame keeps his gap at the
                // game's 4 ticks (8 frames, not 7), so fast taps get dropped like in DS and Lockjaw doesn't hover (owner 11-15)
                if (Hunter == Hunter.Sylux)
                {
                    _bombCooldown++;
                }
                if (Hunter == Hunter.Kanden)
                {
                    _altModel.SetAnimation((int)KandenAltAnim.TailOut, AnimFlags.NoLoop);
                }
                else if (Hunter == Hunter.Sylux && SyluxBombCount == 3)
                {
                    // todo: FPS stuff
                    _bombOveruse += 27 * 2;
                    if (_bombOveruse >= 100 * 2)
                    {
                        _bombCooldown = 150 * 2 + 1; // recomp: + 1, the same stale step as above
                    }
                }
                bomb.PlaySpawnSfx();
            }
        }

        private void EndAltAttack()
        {
            if (Hunter == Hunter.Samus)
            {
                Flags1 &= ~PlayerFlags1.Boosting;
            }
            else if (Hunter == Hunter.Trace || Hunter == Hunter.Weavel)
            {
                if (Flags2.TestFlag(PlayerFlags2.AltAttack))
                {
                    if (IsBot && GameState.SinglePlayer && GameState.EncounterState[SlotIndex] == 1)
                    {
                        _altAttackCooldown = 10 * 2; // todo: FPS stuff
                    }
                    else
                    {
                        _altAttackCooldown = (ushort)(Values.AltAttackCooldown * 2); // todo: FPS stuff
                    }
                }
            }
            else if (Hunter == Hunter.Noxus)
            {
                if (_altAttackTime > 0)
                {
                    _soundSource.StopSfx(SfxId.NOX_TOP_ATTACK1);
                    _soundSource.StopSfx(SfxId.NOX_TOP_ATTACK2);
                    if (_altAttackTime >= Values.AltAttackStartup / 2 * 2) // todo: FPS stuff
                    {
                        _soundSource.PlaySfx(SfxId.NOX_TOP_ATTACK3);
                    }
                    _altModel.SetAnimation((int)NoxusAltAnim.Extend, AnimFlags.Paused);
                    _altAttackTime = 0;
                }
            }
            Flags2 &= ~PlayerFlags2.AltAttack;
        }

        // host hook (Echoes arenas, owner 10-08 ~01:10: "make these long jumps more forgiving on left and right input"): on a
        // same-arc pad's flight the stick's left/right part drifts the hunter across the push (up to the strafe cap) without
        // eating it; its forward/back part (fb, returned for the caller to add) stays MPH's rule: MPH's speed cap turns the
        // flight toward it and back brakes (SameArcCut, MPH's cut measured along the flight). MPH's rule turns the whole
        // flight toward a sideways stick too and eats the push for good, which on Echoes' 3-6x longer jumps dropped a
        // 0.25 s tap ~20 short. fwdX/fwdZ = the stick's forward axis. False (MPH's rule) once the push is gone
        private bool SameArcSteer(Vector3 delta, float fwdX, float fwdZ, out Vector3 fb)
        {
            fb = Vector3.Zero;
            var push = new Vector3(_jumpPadAccel.X, 0, _jumpPadAccel.Z);
            float pushLen = push.Length;
            var fwd = new Vector3(fwdX, 0, fwdZ);
            if (pushLen < 0.01f || fwd.LengthSquared < 0.0001f)
            {
                return false;
            }
            Vector3 along = push / pushLen;
            var steer = new Vector3(delta.X, 0, delta.Z);
            fwd.Normalize();
            fb = fwd * Vector3.Dot(steer, fwd);
            Vector3 sidePart = steer - fb;
            // left/right only across the flight, whichever way the hunter looks (its share along the flight braked whenever
            // the aim was off the line: owner 10-08 "any directional input" fell short)
            steer = sidePart - along * Vector3.Dot(sidePart, along);
            var own = new Vector3(Speed.X + steer.X - push.X, 0, Speed.Z + steer.Z - push.Z);
            float a = Vector3.Dot(own, along);
            Vector3 across = own - along * a;
            float cap = Fixed.ToFloat(Values.StrafeSpeedCap);
            float mag = across.Length;
            if (mag > cap)
            {
                across *= cap / mag;
            }
            own = across + along * a;
            Speed = new Vector3(push.X + own.X, Speed.Y + delta.Y, push.Z + own.Z);
            return true;
        }

        // host hook (Echoes arenas): MPH's push cut (own speed against the push takes half of it off the push) along the
        // flight instead of per world axis, so drifting across never cuts it; leaves Speed = the hunter's own speed like
        // MPH's exclusion. False (MPH's per-axis rule) once the push is gone
        private bool SameArcCut()
        {
            var push = new Vector3(_jumpPadAccel.X, 0, _jumpPadAccel.Z);
            float pushLen = push.Length;
            if (pushLen < 0.01f)
            {
                return false;
            }
            Vector3 along = push / pushLen;
            var own = new Vector3(Speed.X - push.X, 0, Speed.Z - push.Z);
            float a = Vector3.Dot(own, along);
            if (a < 0 && pushLen + a > 0)
            {
                _jumpPadAccel += along * (a / 2); // todo: FPS stuff
                own -= along * a;
            }
            Speed = Speed.WithX(own.X).WithZ(own.Z);
            return true;
        }

        private void ProcessMovement()
        {
            if (_accelerationTimer > 0)
            {
                _accelerationTimer--;
                Speed += Acceleration / 2; // todo: FPS stuff
            }
            if (HostWallCling)
            {
                WallClingHold(); // recomp: nothing moves the Trooper on a wall (PlayerWallCling.cs)
            }
            AltCamMoveFace(); // recomp: strafe alt forms face the held direction under a room camera (PlayerAltCamMove.cs)
            var hSpeed = new Vector3(Speed.X, 0, Speed.Z);
            float hSpeedMag = hSpeed.Length;
            if (hSpeedMag == 0)
            {
                _hSpeedMag = 0;
            }
            else
            {
                hSpeed /= hSpeedMag;
                if (Values.AltFormStrafe == 0)
                {
                    if (hSpeedMag > Fixed.ToFloat(Values.Field5C)) // todo: FPS stuff?
                    {
                        _field80 = hSpeed.X;
                        _field84 = hSpeed.Z;
                    }
                    if ((IsAltForm || IsMorphing) && hSpeedMag > Fixed.ToFloat(Values.Field58)) // todo: FPS stuff?
                    {
                        _field70 = hSpeed.X;
                        _field74 = hSpeed.Z;
                        _facingVector = new Vector3(_field70, 0, _field74);
                        _gunVec1 = _facingVector;
                        float add = _gunVec1.X * Fixed.ToFloat(Values.AimDistance);
                        _aimPosition = Position.AddX(add).AddZ(add);
                    }
                }
                if (IsAltForm)
                {
                    float altMin = Fixed.ToFloat(Values.AltMinHSpeed); // todo: FPS stuff?
                    if (_hSpeedCap <= altMin)
                    {
                        _hSpeedCap = altMin;
                    }
                    else if (hSpeedMag >= _hSpeedCap)
                    {
                        _hSpeedCap -= Fixed.ToFloat(Values.AltHSpeedCapIncrement) / 2; // todo: FPS stuff
                    }
                    else
                    {
                        _hSpeedCap = hSpeedMag;
                    }
                }
                else
                {
                    bool strafing = Flags1.TestFlag(PlayerFlags1.Strafing);
                    _hSpeedCap = Fixed.ToFloat(strafing ? Values.StrafeSpeedCap : Values.WalkSpeedCap); // todo: FPS stuff?
                }
                if (IsPrimeHunter && !IsAltForm)
                {
                    _hSpeedCap = 0.4f; // todo: FPS stuff?
                }
                if (HostCrawling)
                {
                    _hSpeedCap = CrawlSpeedCap; // recomp: her army crawl, a quarter of her walk (PlayerCrawl.cs)
                }
                _hSpeedMag = hSpeedMag;
            }
            // todo: check how much of this overwrites stuff done above
            float hMag = MathF.Sqrt(_facingVector.X * _facingVector.X + _facingVector.Z * _facingVector.Z);
            _field70 = _facingVector.X / hMag;
            _field74 = _facingVector.Z / hMag;
            _gunVec2 = new Vector3(_field74, 0, -_field70);
            _field78 = _gunVec2.X;
            _field7C = _gunVec2.Z;
            _upVector = Vector3.Cross(_facingVector, _gunVec2).Normalized();
            if (Values.AltFormStrafe != 0)
            {
                _field80 = _field70;
                _field84 = _field74;
            }
            _aimPosition = _gunVec1 * Fixed.ToFloat(Values.AimDistance);
            _aimPosition += CameraInfo.Position;
            // unimpl-controls: this calculation is different when exact aim is not set
            hMag = MathF.Sqrt(_gunVec1.X * _gunVec1.X + _gunVec1.Z * _gunVec1.Z);
            _aimY = MathHelper.RadiansToDegrees(MathF.Atan2(_gunVec1.Y, hMag));
            if (_aimY > 75 || _aimY < -75)
            {
                UpdateAimY(0);
            }
            if (Flags1.TestFlag(PlayerFlags1.UsedJumpPad) && _jumpPadKeepPush && IsAltForm)
            {
                // host hook (First Hunt pads): FH holds the ball's flight to its top speed (_hSpeedCap) every tick before
                // the push comes off, so it flies at about that speed (a boost raises it); measured in BizHawk on the cart
                float padMag = MathF.Sqrt(Speed.X * Speed.X + Speed.Z * Speed.Z);
                if (padMag > _hSpeedCap && padMag > 0)
                {
                    float f = _hSpeedCap / padMag;
                    Speed = new Vector3(Speed.X * f, Speed.Y, Speed.Z * f);
                }
            }
            if (Flags1.TestFlag(PlayerFlags1.UsedJumpPad) && _jumpPadSameArc && JumpPadEntity.HostSameArcSteer && SameArcCut())
            {
                // host hook (Echoes arenas): the push excluded and cut along the flight only, see SameArcCut
            }
            else if (Flags1.TestFlag(PlayerFlags1.UsedJumpPad))
            {
                // basically exclude the jump pad speed for the rest of the speed calc, then restore it below
                float prevX = Speed.X;
                Speed = Speed.AddX(-_jumpPadAccel.X);
                if (!_jumpPadKeepPush && (prevX <= 0 && Speed.X > 0 || prevX > 0 && Speed.X < 0))
                {
                    _jumpPadAccel.X += Speed.X / 2; // todo: FPS stuff
                    Speed = Speed.WithX(0);
                }
                float prevZ = Speed.Z;
                Speed = Speed.AddZ(-_jumpPadAccel.Z);
                if (!_jumpPadKeepPush && (prevZ <= 0 && Speed.Z > 0 || prevZ > 0 && Speed.Z < 0))
                {
                    _jumpPadAccel.Z += Speed.Z / 2; // todo: FPS stuff
                    Speed = Speed.WithZ(0);
                }
            }
            float slideSfxAmount = 0;
            float speedFactor;
            if (IsAltForm || IsMorphing)
            {
                if (Flags2.TestFlag(PlayerFlags2.AltAttack) && (Hunter == Hunter.Trace || Hunter == Hunter.Weavel))
                {
                    speedFactor = 0.96f;
                }
                else if (HostFhBallRules && IsAltForm)
                {
                    // host hook (First Hunt rooms): FH's ball keeps 0.98 of its speed a tick, on the floor and in the air
                    // (MPH: 0.965 / 0.85); measured in BizHawk on the cart (pad flights and rolling out)
                    speedFactor = 0.98f;
                }
                else if (Flags1.TestFlag(PlayerFlags1.Standing))
                {
                    speedFactor = Fixed.ToFloat(Values.AltGroundSpeedFactor);
                }
                else
                {
                    speedFactor = Fixed.ToFloat(Values.AirSpeedFactor);
                }
            }
            else if (Flags1.TestFlag(PlayerFlags1.Standing))
            {
                if (Flags1.TestFlag(PlayerFlags1.Strafing))
                {
                    speedFactor = Fixed.ToFloat(Values.StrafeSpeedFactor);
                }
                else if (Flags1.TestFlag(PlayerFlags1.Walking))
                {
                    speedFactor = Fixed.ToFloat(Values.WalkSpeedFactor);
                }
                else
                {
                    speedFactor = Fixed.ToFloat(Values.StandSpeedFactor);
                }
            }
            else
            {
                speedFactor = Fixed.ToFloat(Values.AirSpeedFactor);
            }
            if (Flags1.TestFlag(PlayerFlags1.Standing) && _slipperiness != 0)
            {
                speedFactor += (1 - speedFactor) * Metadata.SlipSpeedFactors[_slipperiness];
                if (!Flags1.TestFlag(PlayerFlags1.MovingBiped))
                {
                    slideSfxAmount = 0xFFFF * _hSpeedMag / Fixed.ToFloat(Values.WalkSpeedCap);
                }
            }
            UpdateSlidingSfx(slideSfxAmount);
            if (Flags1.TestFlag(PlayerFlags1.UsedJumpPad))
            {
                Vector3 speedMul = Speed.WithX(Speed.X * speedFactor).WithZ(Speed.Z * speedFactor);
                Speed += (speedMul - Speed) / 2; // todo: FPS stuff
                _walkFriction = 1;
            }
            else
            {
                // per 30 Hz tick vanilla does speed *= factor, then position += speed. With the friction split as sqrt(factor) per
                // frame and each frame moving speed * sqrt(factor) / 2 (the position step below), full speed covers exactly
                // vanilla's distance per tick; (1 + factor) / 2 per frame walked ~7% fast on the ground, ~9% in the air.
                // Walking keeps its traction whole on every frame: halving it (or ticking the walk at 30 Hz) made her stick in
                // floor creases MphRead's 60 Hz collision gets her out of. Measured against the game in an emulator:
                // docs/ACCURACY.md A7. Left over: top speed in 2 frames vs vanilla's 3 ticks, ~9% shorter stops.
                // The alt forms use the same split, with their traction weighted per frame (the roll and strafe controls above):
                // docs/ACCURACY.md A8 (rolling), A12 (Trace, Sylux, Weavel).
                _walkFriction = MathF.Sqrt(speedFactor);
                Speed = Speed.WithX(Speed.X * _walkFriction).WithZ(Speed.Z * _walkFriction);
                if (IsAltForm || IsMorphing)
                {
                    // vanilla's fixed-point multiply drops the remainder (toward zero, each axis on its own), so a slow ball loses at
                    // least 1/4096 a tick and comes to a stop: on ice exactly 1/4096 a tick (BizHawk taps both ways). Floats only ever
                    // shrink it, so the ball crept on after a tap and the rest bob drifted sideways. Dropping the remainder on a
                    // half-unit grid each 60 Hz frame loses vanilla's unit a tick; docs/ACCURACY.md A13
                    Speed = Speed.WithX(MathF.Truncate(Speed.X * 8192) / 8192).WithZ(MathF.Truncate(Speed.Z * 8192) / 8192);
                }
            }
            if (Flags1.TestFlag(PlayerFlags1.UsedJumpPad))
            {
                Speed = Speed.AddX(_jumpPadAccel.X);
                Speed = Speed.AddZ(_jumpPadAccel.Z);
            }
            if (Flags1.TestFlag(PlayerFlags1.Standing) && _timeSinceJumpPad > 5 * 2) // todo: FPS stuff
            {
                _lastJumpPad = null;
                Flags1 &= ~PlayerFlags1.UsedJumpPad;
                _jumpPadControlLock = 0;
                _jumpPadControlLockMin = 0;
            }
            if (IsAltForm)
            {
                Flags2 |= PlayerFlags2.AltFormGravity;
            }
            else if (Speed.Y <= 0.01f)
            {
                Flags2 &= ~PlayerFlags2.AltFormGravity;
            }
            // vanilla picks gravity once per 30 Hz tick, so a jump's whole first tick (this frame and the next) runs
            // on the gravity she had when she pressed it: none if she was standing. Measured against the game in an
            // emulator (docs/ACCURACY.md A1): without this the arc starts half a tick of gravity early.
            bool holdGravity = _gravityHold == 1;
            if (_gravityHold > 0)
            {
                _gravityHold--;
            }
            float gravityStep = 0;
            // recomp: held on an Echoes spider track, the track is its ground (PlayerSpiderBall.cs)
            bool spider = HostSpiderBall && SpiderStep();
            // recomp: the Trooper's drone hovers instead of falling (PlayerScoutDrone.cs); attached to a track it can't
            bool droneHover = !spider && HostScoutDrone && ScoutDroneHover();
            // recomp: on an Echoes grapple point's rope the swing is her gravity (PlayerGrapple.cs)
            bool grappling = HostGrapplePoints != null && GrappleStep();
            if (_health > 0)
            {
                if (_jumpPadControlLock == 0 && !Flags2.TestFlag(PlayerFlags2.BipedStuck) && !WallClingHeld && !droneHover && !grappling && !spider)
                {
                    if (holdGravity)
                    {
                        // keep the jump frame's _gravity
                    }
                    else if (Flags2.TestFlag(PlayerFlags2.GravityOverride))
                    {
                        Flags2 &= ~PlayerFlags2.GravityOverride;
                    }
                    else
                    {
                        if (_jumpPadSameArc && Flags1.TestFlag(PlayerFlags1.UsedJumpPad) && !Flags1.TestFlag(PlayerFlags1.Standing))
                        {
                            // host hook (Echoes arenas): a same-arc pad's flight falls at the biped's gravity in every form
                            _gravity = Fixed.ToFloat(Values.BipedGravity);
                        }
                        else if (DronePadArcOn && Flags1.TestFlag(PlayerFlags1.UsedJumpPad) && !Flags1.TestFlag(PlayerFlags1.Standing)
                            && Speed.Y <= 0)
                        {
                            // recomp: the Trooper's Scout Drone coming down from a pad falls at the biped's gravity, not the
                            // alt forms' 3x (PlayerScoutDrone.cs, T5 N9)
                            _gravity = Fixed.ToFloat(Values.BipedGravity);
                        }
                        else if (IsAltForm || Flags2.TestFlag(PlayerFlags2.AltFormGravity))
                        {
                            if (Flags1.TestFlag(PlayerFlags1.Standing) && _slipperiness == 0 && Values.AltFormStrafe != 0)
                            {
                                _gravity = 0;
                            }
                            else if (Flags1.TestFlag(PlayerFlags1.Standing))
                            {
                                _gravity = Fixed.ToFloat(Values.AltGroundGravity);
                            }
                            else
                            {
                                _gravity = Fixed.ToFloat(Values.AltAirGravity);
                            }
                        }
                        else if (Flags1.TestFlag(PlayerFlags1.Standing) && _slipperiness == 0)
                        {
                            _gravity = 0;
                        }
                        else
                        {
                            _gravity = Fixed.ToFloat(Values.BipedGravity);
                        }
                    }
                    // recomp: Echoes arenas' Gravity Boost under water (PlayerEchoesMoves.cs)
                    gravityStep = (HostEchoesMoves ? EchoesMovesGravity(_gravity) : HostSwimWater ? SwimMovesGravity(_gravity) : _gravity) / 2; // todo: FPS stuff
                    Speed = Speed.AddY(gravityStep);
                }
                // vanilla (30 Hz) does speed += g, then position += speed. Our two 60 Hz halves of that are speed += g/2,
                // then position += speed/2 plus g/8, which puts her exactly where vanilla does at the end of each tick.
                Vector3 position = Position + Speed / 2; // todo: FPS stuff
                position.Y += gravityStep / 4;
                // the horizontal half of the walking scheme above (1 on jump pads)
                position.X += Speed.X * (_walkFriction - 1) / 2;
                position.Z += Speed.Z * (_walkFriction - 1) / 2;
                if (AttachedEnemy?.EnemyType == EnemyType.Quadtroid)
                {
                    position.X = Position.X;
                    position.Z = Position.Z;
                }
                Position = position;
                // unimpl-controls: the game does more calculation here if exact aim is off
                // --> does so outside of the _health > 0 condition, before the player collision check (which is inside another _health > 0)
                CheckPlayerCollision();
            }
            // recomp: attached to a spider track the segments lie on it (no sag toward world down)
            if (Hunter == Hunter.Kanden && IsAltForm && Flags1.TestFlag(PlayerFlags1.Standing) && !SpiderAttached)
            {
                for (int i = 1; i < _kandenSegPos.Length; i++)
                {
                    _kandenSegPos[i] = _kandenSegPos[i].AddY(-0.1f / 2); // todo: FPS stuff
                }
            }
            if (_standingEntCol != null)
            {
                Vector3 position = Matrix.Vec3MultMtx4(Position, _standingEntCol.Inverse2);
                Position = Matrix.Vec3MultMtx4(position, _standingEntCol.Transform);
                // recomp (campaign): a standing biped has no gravity (_gravity 0 above), so the carry is all that keeps her on
                // the platform, and its float round trip (last transform's inverse, then this one) can leave her a hair above
                // the top. The sphere test skips a face the sphere ends past (CollisionDetection dot2 > radius), so she lost
                // contact, hung over a platform moving down, got no carry and slid back until she fell onto it again (Docking
                // Bay: off 8 of every 9 frames for ~17 frames, 1.56 u behind; Discord 2026-11-30 "standing on moving objects
                // moves me a little", owner queue #14). One fx32 unit down keeps the contact; the push-out puts her back on
                // the top. Matches and replays keep MPH's step. Tools -accuracy ride
                if (_gravity == 0 && GameState.Mode == GameMode.SinglePlayer)
                {
                    Position = Position.AddY(-1 / 4096f);
                }
            }
            if (!Flags1.TestFlag(PlayerFlags1.CollidingLateral))
            {
                _horizColTimer = 0;
            }
            else if (_horizColTimer != UInt16.MaxValue)
            {
                _horizColTimer++;
            }
            Terrain prevTerrain = _standTerrain;
            bool standingPrev = Flags1.TestFlag(PlayerFlags1.Standing);
            bool noUnmorphPev = Flags1.TestFlag(PlayerFlags1.NoUnmorph);
            Flags1 &= ~PlayerFlags1.Standing;
            Flags1 &= ~PlayerFlags1.StandingPrevious;
            Flags1 &= ~PlayerFlags1.NoUnmorph;
            Flags1 &= ~PlayerFlags1.NoUnmorphPrevious;
            Flags1 &= ~PlayerFlags1.OnLava;
            Flags1 &= ~PlayerFlags1.OnAcid;
            Flags2 &= ~PlayerFlags2.SpireClimbing;
            Flags1 &= ~PlayerFlags1.CollidingLateral;
            Flags1 &= ~PlayerFlags1.NoUnmorph;
            Flags1 &= ~PlayerFlags1.CollidingEntity;
            Flags1 &= ~PlayerFlags1.Standing;
            if (standingPrev)
            {
                Flags1 |= PlayerFlags1.StandingPrevious;
            }
            if (noUnmorphPev)
            {
                Flags1 |= PlayerFlags1.NoUnmorphPrevious;
            }
            Vector3 prevC0 = _fieldC0;
            _fieldC0 = Vector3.Zero;
            CheckCollision();
            if (_field449 > 0 && _field449 < 30 * 2) // todo: FPS stuff
            {
                _fieldC0 = prevC0;
            }
            else if (_fieldC0 != Vector3.Zero)
            {
                _fieldC0 = _fieldC0.Normalized();
            }
            else
            {
                _fieldC0 = Vector3.UnitY;
            }
            if (HostSpiderBall)
            {
                SpiderAfterCollision();
            }
            if (_standTerrain != prevTerrain)
            {
                StopTerrainSfx(prevTerrain);
            }
            if (Flags1.TestFlag(PlayerFlags1.Standing) && !Flags1.TestFlag(PlayerFlags1.StandingPrevious))
            {
                // landing
                _timeStanding = 0;
                if (PrevSpeed.Y >= 0)
                {
                    _field44C = 0;
                }
                else
                {
                    _field44C = -PrevSpeed.Y * 0.35f;
                    if (_field44C > Fixed.ToFloat(800))
                    {
                        _field44C = Fixed.ToFloat(800);
                    }
                    if (PrevSpeed.Y < -0.65f)
                    {
                        CameraInfo.SetShake(Fixed.ToFloat(204));
                    }
                }
            }
            else if (_timeStanding != UInt16.MaxValue)
            {
                _timeStanding++;
            }
            if (IsAltForm)
            {
                UpdateAltTransform();
            }
            if (Flags1.TestFlag(PlayerFlags1.Grounded))
            {
                Flags1 |= PlayerFlags1.GroundedPrevious;
            }
            else
            {
                Flags1 &= ~PlayerFlags1.GroundedPrevious;
            }
            if (Flags1.TestFlag(PlayerFlags1.Standing) || Flags2.TestFlag(PlayerFlags2.SpireClimbing))
            {
                _timeBeforeLanding = _timeSinceGrounded;
                _timeSinceGrounded = 0;
                Flags1 |= PlayerFlags1.Grounded;
            }
            else if (_timeSinceGrounded < 90 * 2) // todo: FPS stuff
            {
                _timeSinceGrounded++;
                if (_timeSinceGrounded >= 8 * 2) // todo: FPS stuff
                {
                    Flags1 &= ~PlayerFlags1.Grounded;
                    _walkSfxTimer = 0;
                    _walkSfxIndex = 0;
                }
            }
            if (HostWallCling)
            {
                WallClingAfterCollision(); // recomp: the Trooper starts, keeps or leaves a wall (PlayerWallCling.cs)
            }
            bool burning = false;
            if (_health > 0 && (_burnTimer > 0 || Hunter != Hunter.Spire
                && Flags1.TestFlag(PlayerFlags1.OnLava) && Flags1.TestFlag(PlayerFlags1.Grounded)))
            {
                burning = true;
            }
            UpdateBurningSfx(burning);
            if ((!IsAltForm || Hunter == Hunter.Weavel) && Flags1.TestFlag(PlayerFlags1.Grounded))
            {
                UpdateWalkingSfx();
            }
        }

        public static void ProcessInput(KeyboardState keyboardState, MouseState mouseState, bool noPlayerInput)
        {
            KeyboardState keyboardSnap = keyboardState.GetSnapshot();
            MouseState mouseSnap = mouseState.GetSnapshot();
            for (int i = 0; i < Players.Count; i++)
            {
                PlayerEntity player = Players[i];
                if (player.IsBot)
                {
                    if (player.LoadFlags.TestFlag(LoadFlags.Active))
                    {
                        player.AiData.ProcessInput();
                        player.HyperBallBotInput(); // recomp: Dark Samus's Hyper Ball for her bots (PlayerHyperBall.cs)
                    }
                    continue;
                }
                if (noPlayerInput || i != 0) // todo: multiple input?
                {
                    continue;
                }
                player.Input.HasInput = false;
                KeyboardState? prevKeyboardSnap = player.Input.KeyboardState;
                MouseState? prevMouseSnap = player.Input.MouseState;
                player.Input.PrevKeyboardState = prevKeyboardSnap;
                player.Input.PrevMouseState = prevMouseSnap;
                player.Input.KeyboardState = keyboardSnap;
                player.Input.MouseState = mouseSnap;
                if (player.LoadFlags.TestFlag(LoadFlags.Active))
                {
                    for (int j = 0; j < player.Controls.All.Length; j++)
                    {
                        Keybind control = player.Controls.All[j];
                        if (control.Type == ButtonType.Key)
                        {
                            if (control.Key != Keys.Unknown)
                            {
                                bool prevDown = prevKeyboardSnap?.IsKeyDown(control.Key) ?? false;
                                control.IsDown = keyboardSnap.IsKeyDown(control.Key);
                                control.IsPressed = control.IsDown && !prevDown;
                                control.IsReleased = !control.IsDown && prevDown;
                                if (control.IsDown || control.IsPressed || control.IsReleased)
                                {
                                    player.Input.HasInput = true;
                                }
                            }
                        }
                        else if (control.Type == ButtonType.Mouse)
                        {
                            if (GameState.DialogPause)
                            {
                                continue;
                            }
                            if (control.MouseButton == MouseButton.Left && player._ignoreClick)
                            {
                                control.NeedsRepress = true;
                            }
                            bool down = mouseSnap.IsButtonDown(control.MouseButton);
                            bool prevDown = prevMouseSnap?.IsButtonDown(control.MouseButton) ?? false;
                            if (control.NeedsRepress && !player._ignoreClick)
                            {
                                if (!down || !prevDown)
                                {
                                    control.NeedsRepress = false;
                                }
                            }
                            if (!control.NeedsRepress)
                            {
                                control.IsDown = down;
                                control.IsPressed = control.IsDown && !prevDown;
                                control.IsReleased = !control.IsDown && prevDown;
                                if (control.IsDown || control.IsPressed || control.IsReleased)
                                {
                                    player.Input.HasInput = true;
                                }
                            }
                        }
                        else
                        {
                            // todo?: deal with overflow or whatever
                            float curScrollY = mouseSnap.Scroll.Y;
                            float prevScrollY = prevMouseSnap?.Scroll.Y ?? 0;
                            control.IsDown = control.Type == ButtonType.ScrollUp && curScrollY > prevScrollY
                                || control.Type == ButtonType.ScrollDown && curScrollY < prevScrollY;
                            control.IsPressed = control.IsDown;
                            control.IsReleased = false;
                            if (control.IsDown)
                            {
                                player.Input.HasInput = true;
                            }
                        }
                    }
                }
                player._ignoreClick = false;
                if (mouseSnap.IsButtonDown(MouseButton.Left) && prevMouseSnap?.IsButtonDown(MouseButton.Left) != true)
                {
                    player.Input.ClickX = mouseSnap.X;
                    player.Input.ClickY = mouseSnap.Y;
                    player.Input.HasInput = true;
                }
                else
                {
                    player.Input.ClickX = -1;
                    player.Input.ClickY = -1;
                }
                // todo?: besides the code duplication, input processing like this should work even if
                // there's no player or the player is not active (will need to revisit this for menus)
                if (i == 0 && player._scene.MoviePlaying)
                {
                    bool skipMovie = false;
                    Keybind skipControl = player.Controls.Shoot;
                    if (skipControl.Type == ButtonType.Key)
                    {
                        if (skipControl.Key != Keys.Unknown)
                        {
                            bool prevDown = prevKeyboardSnap?.IsKeyDown(skipControl.Key) ?? false;
                            bool isDown = keyboardSnap.IsKeyDown(skipControl.Key);
                            bool isPressed = isDown && !prevDown;
                            skipMovie = isPressed;
                        }
                    }
                    else if (skipControl.Type == ButtonType.Mouse)
                    {
                        bool prevDown = prevMouseSnap?.IsButtonDown(skipControl.MouseButton) ?? false;
                        bool isDown = mouseSnap.IsButtonDown(skipControl.MouseButton);
                        bool isPressed = isDown && !prevDown;
                        skipMovie = isPressed;
                    }
                    else
                    {
                        // todo?: deal with overflow or whatever
                        float curScrollY = mouseSnap.Scroll.Y;
                        float prevScrollY = prevMouseSnap?.Scroll.Y ?? 0;
                        bool isDown = skipControl.Type == ButtonType.ScrollUp && curScrollY > prevScrollY
                            || skipControl.Type == ButtonType.ScrollDown && curScrollY < prevScrollY;
                        skipMovie = isDown;
                    }
                    if (skipMovie)
                    {
                        player._scene.SkipMovie();
                    }
                }
            }
        }

        // Headless counterpart of ProcessInput: the host sets each Keybind.HostDown (and HostAimX/Y) before the
        // frame; bots still think for themselves. Same edge rules as the keyboard path.
        public static void ProcessHostInput(bool noPlayerInput)
        {
            for (int i = 0; i < Players.Count; i++)
            {
                PlayerEntity player = Players[i];
                if (player.IsBot)
                {
                    if (player.LoadFlags.TestFlag(LoadFlags.Active))
                    {
                        player.AiData.ProcessInput();
                        player.HyperBallBotInput(); // recomp: Dark Samus's Hyper Ball for her bots (PlayerHyperBall.cs)
                    }
                    continue;
                }
                // network play: a remote seat takes its buttons from its own Controls and its view from its absolute
                // target (PlayerNet.cs); the local seat is MainPlayerIndex (0 unless this device is a match client)
                bool remote = player.HostRemote && (i != MainPlayerIndex || HostNoLocalSeat); // (recomp: a served host has no local seat, PlayerServedHost.cs)
                if (!remote && (noPlayerInput || i != MainPlayerIndex))
                {
                    continue;
                }
                player.Input.HasInput = false;
                if (remote)
                {
                    (player.Input.HostAimDeltaX, player.Input.HostAimDeltaY) = player.HostRemoteAimDelta();
                }
                else
                {
                    player.Input.HostAimDeltaX = HostAimX;
                    player.Input.HostAimDeltaY = HostAimY;
                }
                if (player.LoadFlags.TestFlag(LoadFlags.Active))
                {
                    for (int j = 0; j < player.Controls.All.Length; j++)
                    {
                        Keybind control = player.Controls.All[j];
                        bool prevDown = control.IsDown;
                        control.IsDown = control.HostDown;
                        control.IsPressed = control.IsDown && !prevDown;
                        control.IsReleased = !control.IsDown && prevDown;
                        if (control.IsDown || control.IsPressed || control.IsReleased)
                        {
                            player.Input.HasInput = true;
                        }
                    }
                }
                // the DS answers dialogs by tapping OK / YES / NO / the page arrows on the touch screen: a host button
                // press becomes a tap at the centre of that button's rectangle for one frame
                if (remote)
                {
                    continue; // dialogs and movie skips belong to the local seat
                }
                if (HostDialogPress != HostDialogButton.None)
                {
                    HostDialogButton press = HostDialogPress;
                    if (press == HostDialogButton.Advance)
                    {
                        press = player._dialogPageIndex < player._dialogPageCount - 1 ? HostDialogButton.Right : HostDialogButton.Okay;
                    }
                    ButtonInfo info = _buttonInfo[(int)press];
                    player.Input.ClickX = (info.Left + info.Right) / 2 * player._scene.Size.X;
                    player.Input.ClickY = (info.Top + info.Bottom) / 2 * player._scene.Size.Y;
                    HostDialogPress = HostDialogButton.None;
                }
                else
                {
                    player.Input.ClickX = -1;
                    player.Input.ClickY = -1;
                }
                if (i == MainPlayerIndex && player._scene.MoviePlaying && player.Controls.Shoot.IsPressed)
                {
                    player._scene.SkipMovie();
                }
            }
        }

        // host aim deltas for the next frame, in the same units as mouse pixels
        public static float HostAimX { get; set; }
        public static float HostAimY { get; set; }

        // headless: a dialog button to press on the next frame (consumed once)
        public static HostDialogButton HostDialogPress { get; set; } = HostDialogButton.None;

        // headless: the pointer the radial weapon menu reads while it is held, in Scene.Size pixels (the desktop
        // reads the absolute mouse position there; see UpdateWeaponSelect)
        public static float HostPointerX { get; set; }
        public static float HostPointerY { get; set; }

        // host: equip a weapon the player has (and has ammo for) without the switch sound or animation, the way spawning
        // equips the Power Beam. The Android campaign carries the held weapon through a full room load with it (owner
        // queue #8b). False if it isn't available or is out of ammo.
        public bool HostEquipWeapon(BeamType beam)
        {
            if (!PirateBlaster.IsPlayerBeam(beam) || !_availableWeapons[beam])
            {
                return false;
            }
            WeaponInfo info = PirateBlaster.Info(beam);
            int ammo = _ammo[info.AmmoType];
            if (beam != BeamType.PowerBeam && ammo < info.AmmoCost && ammo != -1)
            {
                return false;
            }
            return TryEquipWeapon(beam, silent: true);
        }

        public PlayerControls Controls { get; } = PlayerControls.GetDefault();
        private PlayerInput Input { get; } = new PlayerInput();

        private class PlayerInput
        {
            public KeyboardState? PrevKeyboardState { get; set; }
            public KeyboardState? KeyboardState { get; set; }
            public MouseState? PrevMouseState { get; set; }
            public MouseState? MouseState { get; set; }

            public float HostAimDeltaX { get; set; }
            public float HostAimDeltaY { get; set; }
            public float MouseDeltaX => Scene.Headless ? HostAimDeltaX : (MouseState?.X - PrevMouseState?.X) ?? 0;
            public float MouseDeltaY => Scene.Headless ? HostAimDeltaY : (MouseState?.Y - PrevMouseState?.Y) ?? 0;
            public float ClickX { get; set; } = -1;
            public float ClickY { get; set; } = -1;

            public bool HasInput { get; set; }
        }
    }

    public enum ButtonType
    {
        Key,
        Mouse,
        ScrollUp,
        ScrollDown
    }

    public class Keybind
    {
        public ButtonType Type { get; set; }
        public Keys Key { get; set; }
        public MouseButton MouseButton { get; set; }

        public bool IsPressed { get; set; }
        public bool IsDown { get; set; }
        public bool HostDown { get; set; } // headless: the host's button state for this frame
        public bool IsReleased { get; set; }
        public bool NeedsRepress { get; set; }

        public Keybind(Keys key)
        {
            Type = ButtonType.Key;
            Key = key;
        }

        public Keybind(MouseButton mouseButton)
        {
            Type = ButtonType.Mouse;
            MouseButton = mouseButton;
        }

        public Keybind(ButtonType scrollType)
        {
            if (scrollType != ButtonType.ScrollUp && scrollType != ButtonType.ScrollDown)
            {
                throw new ProgramException("Unexpected control type.");
            }
            Type = scrollType;
        }

        public static bool operator ==(Keybind lhs, Keybind rhs)
        {
            return lhs.Type == rhs.Type && lhs.Key == rhs.Key && lhs.MouseButton == rhs.MouseButton;
        }

        public static bool operator !=(Keybind lhs, Keybind rhs)
        {
            return lhs.Type != rhs.Type || lhs.Key != rhs.Key || lhs.MouseButton != rhs.MouseButton;
        }

        public override bool Equals(object? obj)
        {
            return obj is Keybind other && Type == other.Type && Key == other.Key && MouseButton == other.MouseButton;
        }

        public override int GetHashCode()
        {
            return HashCode.Combine(Type, Key, MouseButton);
        }
    }

    public class PlayerControls
    {
        public bool MouseAim { get; set; }
        public bool KeyboardAim { get; set; }
        public Keybind MoveLeft { get; }
        public Keybind MoveRight { get; }
        public Keybind MoveUp { get; }
        public Keybind MoveDown { get; }
        public Keybind RolltLeft { get; }
        public Keybind RollRight { get; }
        public Keybind RollUp { get; }
        public Keybind RollDown { get; }
        public Keybind AimLeft { get; }
        public Keybind AimRight { get; }
        public Keybind AimUp { get; }
        public Keybind AimDown { get; }
        public Keybind Shoot { get; }
        public Keybind Zoom { get; }
        public Keybind Jump { get; }
        public Keybind Morph { get; }
        public Keybind Boost { get; }
        public Keybind AltAttack { get; }
        public Keybind ScanVisor { get; }
        public Keybind Scan { get; }
        public Keybind NextWeapon { get; }
        public Keybind PrevWeapon { get; }
        public Keybind WeaponMenu { get; }
        public Keybind PowerBeam { get; }
        public Keybind Missile { get; }
        public Keybind VoltDriver { get; }
        public Keybind Battlehammer { get; }
        public Keybind Imperialist { get; }
        public Keybind Judicator { get; }
        public Keybind Magmaul { get; }
        public Keybind ShockCoil { get; }
        public Keybind OmegaCannon { get; }
        public Keybind AffinitySlot { get; }
        public Keybind Pause { get; }
        public Keybind PirateBlaster { get; } = new Keybind(Keys.Unknown); // recomp: host-driven only (HostDown)
        public Keybind HyperBeam { get; } = new Keybind(Keys.Unknown); // recomp: host-driven only (HostDown)

        public bool InvertAimY { get; }
        public bool InvertAimX { get; }
        public bool ScrollAllWeapons { get; }

        public Keybind[] All { get; }

        public PlayerControls(Keybind moveLeft, Keybind moveRight, Keybind moveUp, Keybind moveDown, Keybind rollLeft, Keybind rollRight,
            Keybind rollUp, Keybind rollDown, Keybind aimLeft, Keybind aimRight, Keybind aimUp, Keybind aimDown, Keybind shoot, Keybind zoom,
            Keybind jump, Keybind morph, Keybind boost, Keybind altAttack, Keybind scanVisor, Keybind scan, Keybind nextWeapon,
            Keybind prevWeapon, Keybind weaponMenu, Keybind powerBeam, Keybind missile, Keybind voltDriver, Keybind battlehammer,
            Keybind imperialist, Keybind judicator, Keybind magmaul, Keybind shockCoil, Keybind omegaCannon, Keybind affinitySlot, Keybind pause)
        {
            MouseAim = true;
            KeyboardAim = true;
            ScrollAllWeapons = false;
            MoveLeft = moveLeft;
            MoveRight = moveRight;
            MoveUp = moveUp;
            MoveDown = moveDown;
            RolltLeft = rollLeft;
            RollRight = rollRight;
            RollUp = rollUp;
            RollDown = rollDown;
            AimLeft = aimLeft;
            AimRight = aimRight;
            AimUp = aimUp;
            AimDown = aimDown;
            Shoot = shoot;
            Zoom = zoom;
            Jump = jump;
            Morph = morph;
            Boost = boost;
            AltAttack = altAttack;
            ScanVisor = scanVisor;
            Scan = scan;
            NextWeapon = nextWeapon;
            PrevWeapon = prevWeapon;
            WeaponMenu = weaponMenu;
            PowerBeam = powerBeam;
            Missile = missile;
            VoltDriver = voltDriver;
            Battlehammer = battlehammer;
            Imperialist = imperialist;
            Judicator = judicator;
            Magmaul = magmaul;
            ShockCoil = shockCoil;
            OmegaCannon = omegaCannon;
            AffinitySlot = affinitySlot;
            Pause = pause;
            All = new[]
            {
                moveLeft, moveRight, moveUp, moveDown, rollLeft, rollRight, rollUp, rollDown, aimLeft, aimRight, aimUp, aimDown,
                shoot, zoom, jump, morph, boost, altAttack, scanVisor, scan, nextWeapon, prevWeapon, weaponMenu, powerBeam,
                missile, voltDriver, battlehammer, imperialist, judicator, magmaul, shockCoil, omegaCannon, affinitySlot, pause,
                PirateBlaster, HyperBeam // recomp
            };
        }

        public void ClearAll()
        {
            for (int i = 0; i < All.Length; i++)
            {
                All[i].IsDown = false;
                All[i].IsPressed = false;
                All[i].IsReleased = false;
            }
        }

        public void ClearPressed()
        {
            for (int i = 0; i < All.Length; i++)
            {
                All[i].IsPressed = false;
            }
        }

        public static PlayerControls GetDefault()
        {
            return new PlayerControls(
                moveLeft: new Keybind(Keys.A),
                moveRight: new Keybind(Keys.D),
                moveUp: new Keybind(Keys.W),
                moveDown: new Keybind(Keys.S),
                rollLeft: new Keybind(Keys.A),
                rollRight: new Keybind(Keys.D),
                rollUp: new Keybind(Keys.W),
                rollDown: new Keybind(Keys.S),
                aimLeft: new Keybind(Keys.Left),
                aimRight: new Keybind(Keys.Right),
                aimUp: new Keybind(Keys.Up),
                aimDown: new Keybind(Keys.Down),
                shoot: new Keybind(MouseButton.Left),
                zoom: new Keybind(MouseButton.Right),
                jump: new Keybind(Keys.Space),
                morph: new Keybind(Keys.C),
                boost: new Keybind(Keys.Space),
                altAttack: new Keybind(Keys.Q),
                scanVisor: new Keybind(Keys.E),
                scan: new Keybind(Keys.Q),
                nextWeapon: new Keybind(ButtonType.ScrollDown),
                prevWeapon: new Keybind(ButtonType.ScrollUp),
                weaponMenu: new Keybind(MouseButton.Middle),
                powerBeam: new Keybind(Keys.D1),
                missile: new Keybind(Keys.D2),
                voltDriver: new Keybind(Keys.D3),
                battlehammer: new Keybind(Keys.D4),
                imperialist: new Keybind(Keys.D5),
                judicator: new Keybind(Keys.D6),
                magmaul: new Keybind(Keys.D7),
                shockCoil: new Keybind(Keys.D8),
                omegaCannon: new Keybind(Keys.D9),
                affinitySlot: new Keybind(Keys.Unknown),
                pause: new Keybind(Keys.Tab)
            );
        }
    }
}
