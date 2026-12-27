using System.IO;
using MphRead;
using MphRead.Entities;

namespace MphRecomp.App;

// A skin's own first-person gun (owner 2026-10-17: Prime 4 Sylux's Shock Coil, "the arm cannon slice and all the
// animations from third person into that first person perspective"): when the main seat of a match wears a skin with a gun
// of its own (<external files>/guns/<skin>/, from recipes/guns/<skin>.json: guns/MP4Sylux, cut from the Beyond body's
// forearm), CampaignGun draws it in place of that hunter's MPH gun (Metadata.HunterModels[hunter][3]: SyluxGun), as the
// Prime gun replaces SamusGun. A public build draws it
// too once imported (owner 2026-10-17; IMPORT GAMES offers it: ImportGames.OfferedGuns). A Samus seat in one of her Prime
// suits holds that suit's arm cannon the same way (owner 2026-12-25: "the suits that Samus has should correspond with the
// arm cannons"), in every build since the owner passed the cannons (2026-12-26: "everything passes these are good and done now").
internal sealed partial class CampaignRenderer
{
    string? _skinGunSeen;
    bool _skinGunOn; // the main seat's gun is its skin's (else the Prime gun only ever replaces SamusGun)

    // the skin whose gun a match seat holds: its own, or its Samus suit's (SuitColours.GunOf)
    string? SeatGunSkin(int i, Hunter hunter)
    {
        string? id = i >= 0 && i < _seatSkin.Length ? _seatSkin[i] : null;
        if (hunter != Hunter.Samus || id == null) return id;
        if (!MphRecomp.Multiplayer.SuitColours.IsSuit(id) && !MphRecomp.Multiplayer.SuitColours.IsPalette(id)) return null;
        return MphRecomp.Multiplayer.SuitColours.GunOf(id);
    }

    // Render, before the gun's draw is decided: the main seat's skin gun loads once its skin is known (and again if the
    // seat changes skin)
    void UpdateSkinGun()
    {
        // (the seat's team / copy colours on it: Prime 4 Sylux's, MatchSkins.SeatTint)
        // (a Prime suit's cannon keeps its game's colours in every seat, as the Prime games keep them in every suit; the
        // suits' colour groups, SuitTint, are fitted to their bodies and blotch the cannon)
        if (_gun != null) (_gun.SeatTint, _gun.SeatTint2) = _skinGunOn && _host?.Player is PlayerEntity sp ? (SeatTint(sp), SeatTint2(sp)) : (default, default);
        // (and a Sylux campaign file: CAMPAIGN SYLUX TYPE, MatchSkins.CampaignCharacterSeat)
        if (_matchSettings == null && !CampaignSylux || _gunsRoot == null || _host?.Player is not PlayerEntity p) return;
        int i = p.SlotIndex;
        if (!PickSkinGun(SeatGunSkin(i, p.Hunter))) return;
        // the gun loaded so far isn't this one: MPH's own draws until the new one is in (a Sylux file's start had the
        // MP1 Power Suit cannon loaded, and it drew in place of SyluxGun while the Shock Coil loaded, owner 2026-11-11)
        _gun?.DeleteGl();
        _gun = null;
        StartGearLoad(gun: true);
    }

    // campaign start, before the first gear load (OnSurfaceChanged): a Sylux file's skin gun is known from its seat
    // already, so the first frame shows the Shock Coil instead of MPH's SyluxGun (or a Samus cannon) while it loads
    void PickSkinGunAtStart()
    {
        if (_gunsRoot == null) return;
        if (CampaignSylux) PickSkinGun(_seatSkin[0]);
        // (a match: the local seat's, so its cannon is there from the first frame too)
        else if (_matchSettings is { } m && m.LocalSeat >= 0 && m.LocalSeat < m.Players.Count) PickSkinGun(SeatGunSkin(m.LocalSeat, m.Players[m.LocalSeat].Hunter));
    }

    // the gun dir for the seat's skin (null: MPH's own gun); true when it changed
    bool PickSkinGun(string? id)
    {
        if (id == _skinGunSeen) return false;
        _skinGunSeen = id;
        string? dir = id != null ? Path.Combine(_gunsRoot!, id) : null;
        // only a gun the import made (a public build; a dev build also takes a hand-pushed one): ImportedContent. A gun
        // imported from an earlier recipe still shows, drawn as it was (HdGun.Prime is null without the game-rule lines),
        // while IMPORT GAMES marks it out of date: an update never takes away a gun the release before showed.
        if (dir != null && (!File.Exists(Path.Combine(dir, "gun.bin")) || !MphRecomp.Import.ImportedContent.Usable(_gunsRoot!, id!, anyRecipe: true))) dir = null;
        if (dir == _gunDir) return false;
        _gunDir = dir;
        _skinGunOn = dir != null;
        if (dir != null) Log.Info("MPHCampaign", $"skin gun: {id} in place of {(_matchSettings == null ? Metadata.HunterModels[_hunter][3] : MphGunModel)}");
        return true;
    }

    // the MPH first-person gun model the Prime gun replaces: the main player's own (SyluxGun, ...) under a skin's gun,
    // else SamusGun (another hunter keeps MPH's gun, as before skin guns)
    string MphGunModel => _skinGunOn && _host?.Player is PlayerEntity p ? Metadata.HunterModels[p.Hunter][3] : "SamusGun";
}
