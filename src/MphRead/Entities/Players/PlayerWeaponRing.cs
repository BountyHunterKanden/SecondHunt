using System;
using MphRead.Hud;

namespace MphRead.Entities
{
    // recomp: the weapon ring (owner queue #9, 2026-10-03; built 2026-10-09). The DS lays the six weapons along one curved
    // line in the top-right corner, and the stick's six directions didn't match where each one sat. With the ring on, the
    // same six slots (box + icon, the ROM's own sprites) sit on a full circle in the middle of the screen, each in the
    // direction the right stick points to pick it (MphRecomp CampaignHost.WheelSector: clockwise from straight up, Volt
    // Driver, Battlehammer, Imperialist, Judicator, Magmaul, Shock Coil). Draw-only: the pick is still MphRead's own
    // (UpdateWeaponSelect from the host's pointer), so play and replays don't change.
    // With the Pirate Blaster on (WeaponSlotCount 7, owner 2026-10-09) there are seven ~51-degree slots, turned so the
    // blaster and the Volt Driver straddle straight up and the Judicator sits straight down (PlayerPirateBlaster.cs).
    // With the Hyper Beam too (WeaponSlotCount 8, owner 2026-11-14 "Ring A"): eight 45-degree slots, the Hyper Beam straight
    // up, then the vanilla six clockwise in their order (the Judicator straight down) and the blaster last, up-left.
    public partial class PlayerEntity
    {
        // set by the app while its sim step runs (CampaignRenderer.SetPlayerHooks); off = MphRead's own corner arc
        public static bool HostWeaponRing { get; set; }

        private const float _weaponRingRadius = 60; // DS pixels from the screen's middle to each slot's middle

        private void DrawWeaponRing()
        {
            _scene.HostHudDialog(true); // a centred 4:3 box: DS pixels stay square, so the ring is round on a wide screen
            int slots = WeaponSlotCount;
            bool omegaTop = HostRingOmegaTop;
            for (int i = 0; i < slots; i++)
            {
                float angle = omegaTop ? RingDrawAngle(i, slots) : RingSlotAngle(i, slots);
                float x = 128 + _weaponRingRadius * MathF.Sin(angle);
                float y = 96 - _weaponRingRadius * MathF.Cos(angle);
                DrawRingSlot(_selectBoxInsts[i], x, y);
                DrawRingSlot(_weaponSelectInsts[i], x, y);
            }
            if (HostRingPowerCentre)
            {
                DrawRingPowerCentre(omegaTop);
            }
            else
            {
                DrawRingOmega();
            }
            _scene.HostHudDialog(false);
        }

        // recomp (owner 2026-11-30): POWER BEAM IN RING CENTRE (the app's setting, set while its sim step runs). The ring's
        // middle is the Power Beam, lit while no slot is picked: letting go with nothing picked equips it (the app's
        // WeaponRingInput.CentrePick). The Omega Cannon, when held (the Oubliette's pickup), moves out of the middle to a
        // sector of its own straight up, the other slots spread evenly clockwise after it in their usual order
        // (RingDrawAngle; the app's input uses the same layout, WeaponRingInput.LayoutSector). Draw only: the sim still
        // gets the usual slot directions, so play and replays don't change.
        public static bool HostRingPowerCentre { get; set; }

        // the app: the Omega Cannon's top sector is the pick (it lights; MphRead's own pick is then nothing)
        public static bool HostRingOmegaPicked { get; set; }

        // this frame's ring has the Omega Cannon at its top (the main player holds it, Power Beam in the middle)
        private bool HostRingOmegaTop => HostRingPowerCentre && HostRingOmegaShown;

        private HudObjectInstance? _ringPowerIcon;
        private HudObjectInstance? _ringPowerBox;

        private void DrawRingPowerCentre(bool omegaTop)
        {
            if (omegaTop && SetUpRingOmega())
            {
                _ringOmegaBox!.SetIndex(HostRingOmegaPicked ? 2 : 1, _scene);
                DrawRingSlot(_ringOmegaBox, 128, 96 - _weaponRingRadius);
                DrawRingSlot(_ringOmegaIcon!, 128, 96 - _weaponRingRadius);
            }
            if (!_availableWeapons[BeamType.PowerBeam])
            {
                return;
            }
            if (_ringPowerIcon == null)
            {
                if (SetUpRingIcon(BeamType.PowerBeam) is not { } power)
                {
                    return;
                }
                (_ringPowerIcon, _ringPowerBox) = power;
            }
            bool lit = _hudPreviousWeaponSelection < 0 && !(omegaTop && HostRingOmegaPicked);
            _ringPowerBox!.SetIndex(lit ? 2 : 1, _scene);
            DrawRingSlot(_ringPowerBox, 128, 96);
            DrawRingSlot(_ringPowerIcon, 128, 96);
        }

        // the ring's slots in clockwise order from straight up (their usual angles), for the Omega Cannon's layout
        private static readonly int[][] _ringOrder = new int[9][];

        public static int[] RingOrder(int slots)
        {
            if (_ringOrder[slots] is { } order)
            {
                return order;
            }
            order = new int[slots];
            for (int i = 0; i < slots; i++)
            {
                order[i] = i;
            }
            Array.Sort(order, (a, b) => Wrap(RingSlotAngle(a, slots)).CompareTo(Wrap(RingSlotAngle(b, slots))));
            _ringOrder[slots] = order;
            return order;

            static float Wrap(float a) => a < -0.001f ? a + 2 * MathF.PI : a >= 2 * MathF.PI - 0.001f ? a - 2 * MathF.PI : a;
        }

        // with the Omega Cannon at the top: slot `slot`'s direction (slots + 1 even sectors, the Omega Cannon's first)
        public static float RingDrawAngle(int slot, int slots)
        {
            int k = Array.IndexOf(RingOrder(slots), slot);
            return (k + 1) * 2 * MathF.PI / (slots + 1);
        }

        // a slot's direction on the ring, radians clockwise from straight up (MphRecomp CampaignHost.WheelDirection's)
        public static float RingSlotAngle(int slot, int slots)
        {
            if (slots == 8)
            {
                return slot == 7 ? 0 : (slot + 1) * MathF.PI / 4;
            }
            return slots == 7 ? (slot + 0.5f) * 2 * MathF.PI / 7 : slot * MathF.PI / 3;
        }

        // recomp (T4 N15, owner 2026-10-10: "How does Omega cannet get selected again"): while the Omega Cannon sits in the
        // third slot (vanilla keeps it there while you use the Power Beam or missiles, and its touch icon brings it back)
        // the ring shows it in its middle; letting go of the ring with no other slot picked equips it (the app's
        // WeaponRingInput.CentrePick, sent as the Omega Cannon's own key). Lit while no slot is picked. Draw only.
        // (11-13 Omega Cannon reports, "it isn't in the ring even though I got the pickup") Shown while it's held, wherever
        // it is: one picked up firing the third slot's weapon goes in no slot (vanilla), and a network client's third
        // slot isn't the host's (the snapshot has no slots)
        private HudObjectInstance? _ringOmegaIcon;
        private HudObjectInstance? _ringOmegaBox;

        public bool HostRingOmegaShown => _availableWeapons[BeamType.OmegaCannon];

        private void DrawRingOmega()
        {
            if (!HostRingOmegaShown || !SetUpRingOmega())
            {
                return;
            }
            bool lit = _hudPreviousWeaponSelection < 0 && CurrentWeapon != BeamType.OmegaCannon;
            _ringOmegaBox!.SetIndex(lit ? 2 : 1, _scene);
            DrawRingSlot(_ringOmegaBox, 128, 96);
            DrawRingSlot(_ringOmegaIcon!, 128, 96);
        }

        private bool SetUpRingOmega()
        {
            if (_ringOmegaIcon != null)
            {
                return true;
            }
            if (SetUpRingIcon(BeamType.OmegaCannon) is not { } omega)
            {
                return false;
            }
            (_ringOmegaIcon, _ringOmegaBox) = omega;
            return true;
        }

        // a weapon's ring icon and its box (the weapon menu's own sprites)
        private (HudObjectInstance Icon, HudObjectInstance Box)? SetUpRingIcon(BeamType beam)
        {
            HudObject select = HudInfo.GetHudObject(_hudObjects.WeaponSelect);
            HudObject box = HudInfo.GetHudObject(_hudObjects.SelectBox);
            int size = select.Width * select.Height;
            int frame = PirateBlaster.BaseIndex(beam);
            var icon = new HudObjectInstance(select.Width, select.Height);
            if (size > 0 && select.CharacterData.Count >= (frame + 1) * size)
            {
                icon.SetCharacterData(select.CharacterData, frame, _scene); // the weapon menu's own frame for it
                icon.SetPaletteData(select.PaletteData, _scene);
            }
            else
            {
                // (no Omega frame in the menu's sprite: the top screen's weapon icon, which has one)
                HudObject top = HudInfo.GetHudObject(_hudObjects.WeaponIcon);
                if (top.AnimParams.Count <= frame)
                {
                    return null;
                }
                icon = new HudObjectInstance(top.Width, top.Height);
                icon.SetCharacterData(top.CharacterData, top.AnimParams[frame].ImageIndex, _scene);
                icon.SetPaletteData(top.PaletteData, _scene);
            }
            icon.Enabled = true;
            icon.Alpha = 0.722f;
            var boxInst = new HudObjectInstance(box.Width, box.Height);
            boxInst.SetCharacterData(box.CharacterData, _scene);
            boxInst.SetPaletteData(HudInfo.GetHudObject(_hudObjects.SelectIcon).PaletteData, _scene);
            boxInst.Enabled = true;
            return (icon, boxInst);
        }

        // the corner arc with seven or eight slots (WeaponSlotCount 7/8, ring off): the DS's six slot spots (PlayerHud's
        // positions, top-left corners around the radial's anchor 224, 38) as angle + distance, spread evenly from the first
        // to the last over the slots, the distance read off the vanilla six at each angle (8: the Hyper Beam last, by the
        // blaster)
        private static readonly (float Angle, float Radius)[] _arcSpots7 = MakeArcSpots(7);
        private static readonly (float Angle, float Radius)[] _arcSpots8 = MakeArcSpots(8);

        private static (float, float)[] MakeArcSpots(int count)
        {
            (float X, float Y)[] vanilla = { (201, 156), (161, 152), (122, 142), (90, 109), (81, 70), (77, 32) };
            var polar = new (float A, float R)[6];
            for (int i = 0; i < 6; i++)
            {
                float dx = 224 - vanilla[i].X;
                float dy = vanilla[i].Y - 38;
                polar[i] = (MathF.Atan2(dx, dy), MathF.Sqrt(dx * dx + dy * dy));
            }
            var spots = new (float, float)[count];
            for (int i = 0; i < count; i++)
            {
                float a = polar[0].A + (polar[5].A - polar[0].A) * i / (count - 1);
                int k = 0;
                while (k < 4 && polar[k + 1].A < a)
                {
                    k++;
                }
                float t = Math.Clamp((a - polar[k].A) / (polar[k + 1].A - polar[k].A), 0, 1);
                spots[i] = (a, polar[k].R + (polar[k + 1].R - polar[k].R) * t);
            }
            return spots;
        }

        private void DrawWeaponArc7()
        {
            (float Angle, float Radius)[] spots = WeaponSlotCount == 8 ? _arcSpots8 : _arcSpots7;
            for (int i = 0; i < spots.Length; i++)
            {
                (float a, float r) = spots[i];
                float x = 224 - r * MathF.Sin(a);
                float y = 38 + r * MathF.Cos(a);
                DrawArcSlot(_selectBoxInsts[i], x, y);
                DrawArcSlot(_weaponSelectInsts[i], x, y);
            }
        }

        private void DrawArcSlot(HudObjectInstance inst, float x, float y)
        {
            float oldX = inst.PositionX;
            float oldY = inst.PositionY;
            inst.PositionX = x / 256f;
            inst.PositionY = y / 192f;
            _scene.DrawHudObject(inst, mode: 1);
            inst.PositionX = oldX;
            inst.PositionY = oldY;
        }

        // one sprite centred on (x, y) in DS pixels, then back where MphRead keeps it (its corner arc)
        private void DrawRingSlot(HudObjectInstance inst, float x, float y)
        {
            float oldX = inst.PositionX;
            float oldY = inst.PositionY;
            inst.PositionX = (x - inst.Width / 2f) / 256f;
            inst.PositionY = (y - inst.Height / 2f) / 192f;
            _scene.DrawHudObject(inst, mode: 1);
            inst.PositionX = oldX;
            inst.PositionY = oldY;
        }
    }
}
