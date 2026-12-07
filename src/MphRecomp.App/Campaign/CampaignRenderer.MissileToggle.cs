using MphRead;
using MphRead.Entities;

namespace MphRecomp.App;

// The MISSILES / POWER button (R1 by default) on a pickup beam (owner 2026-10-15): it goes back to whichever of the two
// the player had on before the pickup beams, then toggles between them as usual. Missiles -> Imperialist -> R1 =
// missiles; Power Beam -> Volt Driver -> Judicator -> R1 = Power Beam. With no missile ammo left it takes the Power Beam.
// LAST BEAM (owner 2026-11-30, RecompSettings.MissileToggleLastBeam, CONTROLS > BUTTONS under MISSILES / POWER): any beam
// -> missiles, and missiles -> the beam you had before them (the Power Beam if that one can't be picked now: no ammo, or
// gone). Input-side only, as above: the weapon goes as SelectWeapon, the game's ammo rules unchanged.
internal sealed partial class CampaignRenderer
{
    PlayerEntity? _baseWeaponPlayer;
    BeamType _baseWeapon = BeamType.PowerBeam;
    BeamType _lastBeam = BeamType.PowerBeam; // the last weapon other than missiles (LAST BEAM)
    bool _missileLastBeam;

    // every input frame: the last of Power Beam / missiles the local player had on (however it was picked)
    void NoteBaseWeapon(PlayerEntity p)
    {
        if (p != _baseWeaponPlayer)
        {
            _baseWeaponPlayer = p;
            _baseWeapon = BeamType.PowerBeam;
            _lastBeam = BeamType.PowerBeam;
        }
        if (p.CurrentWeapon != BeamType.Missile && p.CurrentWeapon != BeamType.None)
        {
            _lastBeam = p.CurrentWeapon;
        }
        if (p.CurrentWeapon == BeamType.PowerBeam || p.CurrentWeapon == BeamType.Missile)
        {
            _baseWeapon = p.CurrentWeapon;
        }
    }

    BeamType MissileToggleWeapon(PlayerEntity p)
    {
        if (_missileLastBeam)
        {
            if (p.CurrentWeapon != BeamType.Missile)
            {
                return BeamType.Missile;
            }
            BeamType back = p == _baseWeaponPlayer ? _lastBeam : BeamType.PowerBeam;
            return back != BeamType.PowerBeam && p.CanEquipWeapon(back) ? back : BeamType.PowerBeam;
        }
        if (p.CurrentWeapon == BeamType.Missile)
        {
            return BeamType.PowerBeam;
        }
        if (p.CurrentWeapon == BeamType.PowerBeam)
        {
            return BeamType.Missile;
        }
        // on a pickup beam
        return _baseWeapon == BeamType.Missile && p.CanEquipWeapon(BeamType.Missile) ? BeamType.Missile : BeamType.PowerBeam;
    }

    // the touch MISSILE button's words for where the toggle goes (null: missiles, its own words)
    static string? ToggleLabel(BeamType b) => b switch
    {
        BeamType.Missile => null,
        BeamType.PowerBeam => "POWER\nBEAM",
        BeamType.VoltDriver => "VOLT\nDRIVER",
        BeamType.Battlehammer => "BATTLE-\nHAMMER",
        BeamType.Imperialist => "IMPERIALIST",
        BeamType.Judicator => "JUDICATOR",
        BeamType.Magmaul => "MAGMAUL",
        BeamType.ShockCoil => "SHOCK\nCOIL",
        BeamType.OmegaCannon => "OMEGA\nCANNON",
        BeamType.PirateBlaster => "PIRATE\nBLASTER",
        BeamType.HyperBeam => "HYPER\nBEAM",
        _ => "POWER\nBEAM",
    };
}
