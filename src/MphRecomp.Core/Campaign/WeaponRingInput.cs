using System.Numerics;
using MphRead;
using MphRead.Entities;

namespace MphRecomp.Campaign
{
    // The weapon ring's stick handling (owner queue #9, 2026-10-03; built 2026-10-09). The owner's design: hold the weapon
    // menu button (pad L2) -> a full-circle ring (MphRead PlayerWeaponRing.cs draws it) -> point the right stick at a
    // weapon -> it shows as selected and STAYS selected when the stick goes back to rest -> let go of L2 to equip it. A
    // direction still held when L2 is let go must not turn the camera; moving works all the while. Input-side only: what
    // reaches CampaignInput.WeaponWheel is the remembered slot's direction, so the sim (MphRead's own pick, from
    // CampaignHost.SetWheelPointer) and replays work as before. The pad (CampaignRenderer.BuildInput) and the touch
    // controls' WEAPON button (which plays the pad) both go through it.
    public sealed class WeaponRingInput
    {
        public const float PickRadius = 0.5f; // how far the stick leans to point at a slot (SetWheelPointer's 0.25 squared)
        public const float RestRadius = 0.2f; // how close to the middle counts as back at rest (stick aim comes back)
        // with a weapon that zooms equipped (the Imperialist) the button has to be held this many sim steps (0.2 s; 10
        // was "a touch" short, owner 2026-10-09; 15 a little too long, owner 2026-11-06) before the ring opens; a
        // shorter press is a tap = zoom, so zoom and ring share L2 (owner 2026-10-09). With any other weapon, or with
        // zoom on a button of its own, the ring opens on the press (Hold's tapZooms)
        public const int HoldFrames = 12;
        private int _sector = -1; // the slot picked since the ring opened, -1 none yet
        private bool _open;
        private int _heldFrames;

        // the ring closed with the stick still leaning: the stick doesn't aim until it has been back at rest
        public bool StickAimHeld { get; private set; }

        // T4 N15: the step the ring closes with no slot picked while it shows the Omega Cannon in its middle (MphRead
        // PlayerEntity.HostRingOmegaShown), the Omega Cannon: send it as CampaignInput.SelectWeapon (its own key, as the
        // DS's touch icon equips it). BeamType.None otherwise
        public BeamType CentrePick { get; private set; } = BeamType.None;

        // POWER BEAM IN RING CENTRE (owner 2026-11-30; RecompSettings.RingPowerCentre, set by the app): the middle is the
        // Power Beam, the default pick (let go with nothing picked = the Power Beam), and a held Omega Cannon (the
        // Oubliette's pickup) has its own sector straight up (MphRead PlayerWeaponRing.RingDrawAngle draws the same layout).
        // Input-side only: the sim gets the usual slot directions, and the Power Beam / Omega Cannon as SelectWeapon
        public bool PowerCentre { get; set; }

        // the Omega Cannon's top sector (a pick, and the touch tap on it)
        public const int OmegaSector = -3;

        // the ring's pick right now is the Omega Cannon's top sector (MphRead lights it: PlayerEntity.HostRingOmegaPicked)
        public bool OmegaPicked => _open && _sector == OmegaSector;

        // the ring has the Omega Cannon at its top for this player
        public bool OmegaTop(PlayerEntity player) => PowerCentre && player.HostRingOmegaShown;

        // a direction's slot on the Omega Cannon's layout: slots + 1 even sectors clockwise from straight up, the Omega
        // Cannon's first (OmegaSector), then the slots in their usual clockwise order
        public static int LayoutSector(Vector2 dir)
        {
            int slots = PlayerEntity.WeaponSlotCount;
            float clockwiseFromUp = MphRead.DetMathF.Atan2(dir.X, dir.Y) * 180 / System.MathF.PI;
            float width = 360f / (slots + 1);
            int k = System.Math.Min(slots, (int)(((clockwiseFromUp + 360 + width / 2) % 360) / width));
            return k == 0 ? OmegaSector : PlayerEntity.RingOrder(slots)[k - 1];
        }

        // one sim step of the button itself (before Step): true while the ring is open (held HoldFrames or longer).
        // `zoom` is true on the step a tap is let go with a weapon that zooms equipped: send CampaignButtons.Zoom for that
        // one step (MphRead toggles the zoom on its press). `tapZooms` = this press shares its button with zoom (the
        // binds put both on it); false = zoom has a button of its own, so there's no tap to wait for and the ring opens
        // at once (owner 2026-11-02: no ring delay in any control scheme when the two are on different buttons)
        public bool Hold(bool held, PlayerEntity player, out bool zoom, bool tapZooms = true)
        {
            zoom = false;
            bool canZoom = tapZooms && player.EquipInfo.Weapon != null
                && (player.EquipInfo.Weapon.Flags & MphRead.WeaponFlags.CanZoom) != 0;
            if (held)
            {
                // without a weapon that zooms (or a tap that zooms) there's nothing to wait for: the ring opens at once
                // (owner 2026-10-09)
                if (!canZoom)
                {
                    _heldFrames = HoldFrames;
                }
                else if (_heldFrames < HoldFrames)
                {
                    _heldFrames++;
                }
                return _heldFrames >= HoldFrames;
            }
            zoom = _heldFrames > 0 && _heldFrames < HoldFrames && canZoom;
            _heldFrames = 0;
            return false;
        }

        // one sim step: `open` = the weapon menu button is held, `stick` = the right stick (+X right, +Y up), `tap` = a slot
        // tapped on the ring this step (the touch controls; -1 = its middle, which drops the pick; -2 = none; OmegaSector = the
        // Omega Cannon's top sector). Returns the
        // direction to send as CampaignInput.WeaponWheel (zero = nothing picked).
        public Vector2 Step(bool open, Vector2 stick, PlayerEntity player, int tap = -2)
        {
            bool leaning = stick.LengthSquared() > RestRadius * RestRadius;
            CentrePick = BeamType.None;
            if (open)
            {
                if (!_open)
                {
                    _sector = -1;
                }
                _open = true;
                StickAimHeld = false;
                bool omegaTop = OmegaTop(player);
                if (stick.LengthSquared() > PickRadius * PickRadius)
                {
                    int sector = omegaTop ? LayoutSector(stick) : CampaignHost.WheelSector(stick);
                    // a slot you have no weapon for (MphRead greys it) doesn't take the pick away from one you have
                    if (sector == OmegaSector || player.AvailableWeapons[CampaignHost.WheelWeapon(sector)])
                    {
                        _sector = sector;
                    }
                }
                if (tap == -1)
                {
                    _sector = -1;
                }
                else if (tap == OmegaSector && omegaTop)
                {
                    _sector = OmegaSector;
                }
                else if (tap >= 0 && player.AvailableWeapons[CampaignHost.WheelWeapon(tap)])
                {
                    _sector = tap;
                }
                if (_sector == OmegaSector && !omegaTop)
                {
                    _sector = -1; // (the Omega Cannon went: its sector with it)
                }
                return _sector < 0 ? Vector2.Zero : CampaignHost.WheelDirection(_sector);
            }
            if (_open)
            {
                _open = false;
                StickAimHeld = leaning;
                if (PowerCentre)
                {
                    if (_sector == OmegaSector && player.CurrentWeapon != BeamType.OmegaCannon)
                    {
                        CentrePick = BeamType.OmegaCannon;
                    }
                    else if (_sector == -1 && player.CurrentWeapon != BeamType.PowerBeam
                        && player.AvailableWeapons[BeamType.PowerBeam])
                    {
                        CentrePick = BeamType.PowerBeam;
                    }
                }
                else if (_sector < 0 && player.HostRingOmegaShown && player.CurrentWeapon != BeamType.OmegaCannon)
                {
                    CentrePick = BeamType.OmegaCannon;
                }
            }
            else if (!leaning)
            {
                StickAimHeld = false;
            }
            _sector = -1;
            return Vector2.Zero;
        }

        // everything let go (a dialog, the pause menu, a new room's player)
        public void Reset()
        {
            _sector = -1;
            _open = false;
            _heldFrames = 0;
            CentrePick = BeamType.None;
            StickAimHeld = false;
        }
    }
}
