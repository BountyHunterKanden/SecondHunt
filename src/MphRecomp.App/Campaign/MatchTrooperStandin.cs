using System;
using System.IO;
using System.Threading.Tasks;
using MphRead.Entities;
using MphRecomp.Multiplayer;

namespace MphRecomp.App;

// Limoki's no-import Trooper (Core TrooperStandin: her mesh on our own rig, our own moves) for every Trooper seat whose
// skin isn't drawn here (no imported body or HD suit for it), in place of the Weavel look-alike body. Loaded with the
// native bodies (MatchSkins' _bodyLoads / _bodies, keyed "standin:<look>") and drawn as one (BodyOf): each trooper
// look's 1st seat in that look's repaint, a copy or team seat on her red paint under its seat tint (SeatTint /
// SeatTint2, as an imported trooper). The seat keeps its look-alike recolour on what MphRead still draws: the morph
// ball, the first-person gun, the Scout Drone.
internal sealed partial class CampaignRenderer
{
    // per seat: the trooper look its stand-in wears (None: not a stand-in seat)
    readonly LookAlikes.Look[] _seatTrooperStandin = System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Repeat(LookAlikes.Look.None, 16));
    bool _trooperStandinOff; // dev: trooperstandin=0, the Weavel look-alike as before

    // (made once: BodyOf asks every frame, many times)
    static readonly System.Collections.Generic.Dictionary<LookAlikes.Look, string> _trooperStandinKeys =
        System.Linq.Enumerable.ToDictionary(TrooperStandin.Looks, l => l, l => "standin:" + l);
    static string TrooperStandinKey(LookAlikes.Look look) => _trooperStandinKeys[look];
    // her first-person arm cannon per look (Core TrooperStandinArm, owner 2026-12-18), loaded beside each body
    static readonly System.Collections.Generic.Dictionary<LookAlikes.Look, string> _trooperArmKeys =
        System.Linq.Enumerable.ToDictionary(TrooperStandin.Looks, l => l, l => "standinarm:" + l);

    // StartSkinLoads (GL thread, with the room load): the bodies its seats need, on workers
    void StartTrooperStandinLoads(string? hdRoot, string? bodiesRoot)
    {
        Array.Fill(_seatTrooperStandin, LookAlikes.Look.None);
        if (_trooperStandinOff) return;
        for (int i = 0; i < _seatTrooperStandin.Length; i++)
        {
            LookAlikes.Look look = _seatLook[i];
            if (!TrooperStandin.IsLook(look)) continue;
            string? id = _seatSkin[i];
            if (id != null && (CampaignRetroBody.Imported(bodiesRoot, id) || hdRoot != null && Characters.Imported(hdRoot, id))) continue;
            _seatTrooperStandin[i] = look;
            StartTrooperStandinLoad(look);
            StartTrooperStandinLoad(LookAlikes.Look.PlasmaTrooper); // (copies and teams: the colour can change in the campaign)
        }
    }

    void StartTrooperStandinLoad(LookAlikes.Look look)
    {
        StartTrooperArmLoad(look);
        string key = TrooperStandinKey(look);
        if (_bodyLoads.ContainsKey(key) || _bodies.ContainsKey(key)) return;
        _bodyLoads[key] = Task.Factory.StartNew(() =>
        {
            string? dir = TrooperStandin.Folder(AppPlatform.CacheDir);
            if (dir == null)
            {
                Log.Error("MPHCampaign", $"skins: trooper stand-in missing, seats wear the look-alike: {TrooperStandin.LastMessage}");
                return null;
            }
            return CampaignRetroBody.TryLoadShipped(dir, key, look == LookAlikes.Look.PlasmaTrooper ? null : (name, px) => TrooperStandin.Repaint(look, name, px));
        }, TaskCreationOptions.LongRunning);
    }

    void StartTrooperArmLoad(LookAlikes.Look look)
    {
        string key = _trooperArmKeys[look];
        if (_bodyLoads.ContainsKey(key) || _bodies.ContainsKey(key)) return;
        _bodyLoads[key] = Task.Factory.StartNew(() =>
        {
            string? dir = TrooperStandinArm.Folder(AppPlatform.CacheDir);
            if (dir == null)
            {
                Log.Error("MPHCampaign", $"skins: trooper stand-in arm cannon missing, the cut from her body instead: {TrooperStandinArm.LastMessage}");
                return null;
            }
            return CampaignRetroBody.TryLoadShipped(dir, key, look == LookAlikes.Look.PlasmaTrooper ? null : (name, px) => TrooperStandin.Repaint(look, name, px));
        }, TaskCreationOptions.LongRunning);
    }

    // MatchArmCannon: a stand-in seat's first-person cannon -- her own arm in the seat's look (null: the cut from her body)
    CampaignRetroBody? TrooperArmOf(PlayerEntity p)
    {
        int seat = p.SlotIndex;
        if (seat < 0 || seat >= _seatTrooperStandin.Length) return null;
        LookAlikes.Look look = _seatTrooperStandin[seat];
        if (look == LookAlikes.Look.None) return null;
        if (_seatVariant[seat] != LookAlikes.Variant.First) look = LookAlikes.Look.PlasmaTrooper;
        return _bodies.TryGetValue(_trooperArmKeys[look], out CampaignRetroBody? b) && !b.Failed && b.Cannon != null ? b : null;
    }

    // BodyOf's fallback: the seat's stand-in in its look (the look's 1st seat) or the red one under its tint (a copy or team)
    CampaignRetroBody? TrooperStandinOf(int seat)
    {
        LookAlikes.Look look = _seatTrooperStandin[seat];
        if (look == LookAlikes.Look.None) return null;
        if (_seatVariant[seat] != LookAlikes.Variant.First) look = LookAlikes.Look.PlasmaTrooper;
        return _bodies.TryGetValue(TrooperStandinKey(look), out CampaignRetroBody? b) && !b.Failed ? b : null;
    }

    static bool IsTrooperStandin(CampaignRetroBody? b) => b != null && b.Id.StartsWith("standin:", StringComparison.Ordinal);
}
