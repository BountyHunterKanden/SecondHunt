using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using MphRead;
using MphRead.Entities;
using MphRead.Formats;
using MphRecomp.Multiplayer;
using MphRecomp.Render;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// Multiplayer skins (docs/CHARACTERS_AND_SKINS.md): every seat whose MatchPlayer.Skin is imported on this device wears it
// -- the local player, bots and remote players alike (Samus's suits on her rig, the troopers on Weavel's). One CampaignSuit
// per distinct skin, shared by every seat wearing it, loaded on a worker thread while the arena loads and given its GL
// objects before the first frame (as the campaign's suit: StartGearLoad / FinishGearLoad); a skin that isn't there, fails,
// or is still loading leaves that seat to MphRead's own DS model. Drawing only: the match is the same with or without them.
// A skin with a native Retro body imported (bodies/<skin>/: Import/Bodies/BodyImporter, D22 -- the Trooper on his own
// Prime 1 pirate rig) draws that instead of the HD suit's body: its own skeleton and clips (CampaignRetroBody); the HD
// suit keeps the morph ball.
//   --es skins <seat:skin,...>  (dev builds, local matches) e.g. "0:MP1VariaSuit,1:MP1WaveTrooper": that seat wears the
//                               skin, its hunter switched to the skin's rig (a trooper skin's seat plays the Trooper:
//                               Weavel + the Shield Wall); "1:trooper" = the Trooper in Weavel's own DS model (no skin)
internal sealed partial class CampaignRenderer
{
    // per MphRead player slot (= the match seat): the skin it wears, and the loads by skin id
    readonly string?[] _seatSkin = new string?[16]; // (more than MphRead's MaxPlayers will ever be)
    readonly Dictionary<string, Task<CampaignSuit?>> _skinLoads = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, CampaignSuit> _skins = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, Task<CampaignRetroBody?>> _bodyLoads = new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<string, CampaignRetroBody> _bodies = new(StringComparer.OrdinalIgnoreCase);

    MatchSettings? CampaignCharacterSeat()
    {
        // a Sylux file (owner 2026-11-08): his seat, so CAMPAIGN SYLUX TYPE draws Beyond's body and Lockjaw; built for his
        // own look too, so a switch on resume finds the seat set up
        if (CampaignSylux)
        {
            var sylux = new MatchSettings { Mode = GameMode.SinglePlayer, LocalSeat = 0, PirateBlaster = false };
            sylux.Players.Add(new MatchPlayer { Hunter = _hunter, Skin = CampaignSyluxSkin, ColourPick = _colour });
            return sylux;
        }
        // (the Trooper on Weavel, Dark Samus on Samus: PirateBlaster off below, so neither has their match weapon here)
        if (!CampaignDarkSamus && (_character == null || _hunter != Characters.Trooper.Base
            || !string.Equals(_character, Characters.Trooper.Id, StringComparison.OrdinalIgnoreCase)))
        {
            // a file in another colour (the file select's colour box, 12-03): the hunter's own seat, so the 5th-8th's sets
            // go on MPH's model (HunterColours) and the seat's variant is known (Samus's suit: DrawSuit). Her skin stays
            // null: the campaign's own suit (_suit) draws her, not a seat skin
            if (_colour <= 0 || _character != null) return null;
            var plain = new MatchSettings { Mode = GameMode.SinglePlayer, LocalSeat = 0, PirateBlaster = false };
            plain.Players.Add(new MatchPlayer { Hunter = _hunter, ColourPick = _colour });
            return plain;
        }
        var settings = new MatchSettings { Mode = GameMode.SinglePlayer, LocalSeat = 0, PirateBlaster = false };
        settings.Players.Add(new MatchPlayer { Hunter = _hunter, Character = _character, Skin = _characterSkin, ColourPick = _colour });
        return settings;
    }

    public void ConfigureSkins(LaunchArgs args)
    {
        // the adventure has no match: a one-seat stand-in when its player is an app character (the Trooper), for the
        // body, arm cannon and drone draws only (never kept as _matchSettings)
        MatchSettings? settings = _matchSettings ?? CampaignCharacterSeat();
        if (settings == null)
        {
            // a campaign file in its default colour: the 5th-8th sets still go on its models, so the pause menu's FILE
            // COLOUR can change to one of them in play (ChangeColour; owner 2026-12-03). Not a First Hunt level (its own models)
            if (_matchSettings == null && _fhLevel == null) HunterColours.Install();
            return;
        }
        // the 5th-8th seat with the same hunter: four more colours on MPH's models as they load (HunterColours.cs)
        HunterColours.Install();
        // no-import look-alikes (D5, MphRecomp.Core LookAlikes.cs): their palette sets go on MPH's models as they load, worn
        // wherever a seat's skin isn't drawn here (owner OK 2026-10-09). Dev: --es lookalikes 1 = even where the skin is
        // imported (pictures next to the real looks), 0 = off
        LookAlikes.Force = !MphRecomp.Config.RecompSettings.PublicBuild && args.Get("lookalikes") == "1";
        bool looksOn = _looksOn = LookAlikes.On = MphRecomp.Config.RecompSettings.PublicBuild || args.Get("lookalikes") != "0";
        string? dev = args.Get("skins");
        CampaignRetroBody.LogClips = !MphRecomp.Config.RecompSettings.PublicBuild && args.Get("bodylog") == "1";
        // dev: --es zspose bind = Zero Suit held in one clip for every move (her bind pose = T-pose; or any clip name), no arm hold
        if (!MphRecomp.Config.RecompSettings.PublicBuild) MphRecomp.Campaign.ZeroSuitBody.Pose = args.Get("zspose");
        // dev: --es zsaim arm = Brawl Zero Suit (bodies/SSBBZeroSuit) takes her hits on her gun arm only, not her upper body
        if (!MphRecomp.Config.RecompSettings.PublicBuild) MphRecomp.Campaign.BrawlZeroSuitBody.Aim = args.Get("zsaim") == "arm" ? "arm" : "upper";
        // dev: --es zsupright <deg> = Zero Suit's chest tilt back on Weavel's rig (CampaignSuit.Straighten; 0 = Weavel's own)
        if (!MphRecomp.Config.RecompSettings.PublicBuild && float.TryParse(args.Get("zsupright"), System.Globalization.NumberStyles.Float,
            System.Globalization.CultureInfo.InvariantCulture, out float zsUp)) CampaignSuit.ZeroSuitUprightDeg = zsUp;
        if (!string.IsNullOrEmpty(dev) && !MphRecomp.Config.RecompSettings.PublicBuild && _netSession == null && !settings.IsClient)
        {
            foreach (string part in dev.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                string[] f = part.Split(':', 2); // (a mod's id has a colon of its own)
                if (f.Length != 2 || !int.TryParse(f[0], out int seat) || seat < 0 || seat >= settings.Players.Count) continue;
                MatchPlayer p = settings.Players[seat];
                if (Characters.IsOriginal(f[1]))
                {
                    p.Skin = null;
                    continue;
                }
                if (f[1].Equals(Characters.Trooper.Id, StringComparison.OrdinalIgnoreCase))
                {
                    p.Skin = null;
                    if (!ReplayPlaying)
                    {
                        p.Hunter = Characters.Trooper.Base;
                        p.Character = Characters.Trooper.Id;
                    }
                }
                else
                {
                    p.Skin = f[1];
                    if (!ReplayPlaying)
                    {
                        // (a replay keeps its seats as recorded: hunters and characters change play)
                        p.Hunter = Characters.HunterFor(f[1], CampaignSuit.RigHunter(f[1])); // (Zero Suit: Samus on Weavel's rig)
                        p.Character = Characters.IdFor(p.Hunter, p.Skin);
                    }
                }
                if (seat == settings.LocalSeat) _hunter = p.Hunter;
            }
        }
        for (int i = 0; i < _seatSkin.Length; i++)
        {
            _seatSkin[i] = i < settings.Players.Count && !LookAlikes.Force ? Characters.Normalize(settings.Players[i].Hunter, settings.Players[i].Skin) : null;
            _seatKind[i] = i < settings.Players.Count ? LookAlikes.For(settings.Players[i]) : LookAlikes.Look.None;
            _seatLook[i] = looksOn ? _seatKind[i] : LookAlikes.Look.None;
            _seatVariant[i] = i < settings.Players.Count ? LookAlikes.VariantFor(settings, i) : LookAlikes.Variant.First;
            _seatName[i] = looksOn && i < settings.Players.Count ? LookAlikes.CharacterName(settings.Players[i]) : null;
            SetSeatPictureSkin(i, i < settings.Players.Count ? settings.Players[i] : null); // its HUD portrait (MatchPortraits.cs)
            if (_seatLook[i] != LookAlikes.Look.None) Log.Info("MPHCampaign", $"skins: seat {i} look-alike {_seatLook[i]} {_seatVariant[i]} (where its skin isn't drawn)");
            if (_seatSkin[i] != null) Log.Info("MPHCampaign", $"skins: seat {i} ({settings.Players[i].Hunter}) wears {_seatSkin[i]}");
            _seatShieldRecolor[i] = i < settings.Players.Count ? ShieldRecolor(settings.Players[i].Skin) : 0;
            if (i < settings.Players.Count && Characters.HasWallCling(settings.Players[i]))
            {
                Log.Info("MPHCampaign", $"skins: seat {i} plays the Trooper (Wall Cling + Scout Drone{(Characters.AbilitiesFor(settings) ? "" : ": off in network matches")})");
            }
        }
        // dev pictures: --es lookvariant "<seat>:<0-9>,..." draws that seat as the nth of its look / a team (First, Second,
        // Third, Fourth, OrangeTeam, GreenTeam, Fifth-Eighth; a hunter without a look too) in any mode
        string? devVariant = MphRecomp.Config.RecompSettings.PublicBuild ? null : args.Get("lookvariant");
        foreach (string part in (devVariant ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
        {
            string[] f = part.Split(':', 2); // (a mod's id has a colon of its own)
            if (f.Length == 2 && int.TryParse(f[0], out int seat) && int.TryParse(f[1], out int v) && seat >= 0 && seat < _seatVariant.Length)
            {
                _seatVariant[seat] = LookAlikes.VariantOf(v);
                _seatDevVariant[seat] = true;
            }
        }
        // the Fusion Suit's 2nd-4th seat wear the disc's Varia / Gravity / Phazon palettes (where imported)
        if (HdRoot is string palRoot)
        {
            for (int i = 0; i < _seatSkin.Length; i++)
            {
                if (_seatSkin[i] is string sk && SuitColours.Palette(sk, _seatVariant[i]) is var pal && pal != sk && Characters.Imported(palRoot, pal)) _seatSkin[i] = pal;
            }
        }
        // the looks' palette sets in the variants this match's seats wear, once a match has a seat that may wear one
        // (vanilla-only matches load none)
        var wanted = new List<(LookAlikes.Look, LookAlikes.Variant)>();
        for (int i = 0; i < _seatLook.Length; i++)
        {
            if (_seatLook[i] != LookAlikes.Look.None) wanted.Add((_seatLook[i], _seatVariant[i]));
        }
        // (a campaign seat's look in every file colour: FILE COLOUR changes it in play, ChangeColour)
        if (_matchSettings == null && _seatLook[0] != LookAlikes.Look.None)
        {
            for (int c = 0; c < LookAlikes.Colours; c++) wanted.Add((_seatLook[0], ColourVariant(c)));
        }
        if (wanted.Count > 0) LookAlikes.Register(wanted);
        // her morph ball's paint; dev: --es dsball original = her previous ball paint (blue lines B), to compare with her
        // 10-28 repaint (owner 10-28). Her body and ball are built with the skin loads (LoadStandin)
        _standinBallOriginal = !MphRecomp.Config.RecompSettings.PublicBuild && args.Get("dsball") == "original";
        // and she floats on Samus's rig the way her Echoes / Corruption bodies do (PlayerHostFloat.cs); dev: --es dsfloat off,
        // --es dsfloat hover = the feet riding the bob clear of the floor (default: held, toes just into it, as Corruption)
        _floatOff = !MphRecomp.Config.RecompSettings.PublicBuild && args.Get("dsfloat") == "off";
        _trooperStandinOff = !MphRecomp.Config.RecompSettings.PublicBuild && args.Get("trooperstandin") == "0"; // (MatchTrooperStandin.cs)
        PlayerEntity.HostFloatFeetPinned = MphRecomp.Config.RecompSettings.PublicBuild || args.Get("dsfloat") != "hover";
        ConfigureDrones(settings); // the Scout Drone's own body (MatchDrones.cs)
        ConfigureArmCannon(args); // the main player's first-person arm cannon (MatchArmCannon.cs)
    }

    // per seat: the look-alike MphRead's own model wears where the seat's skin isn't drawn here, in its variant (MPH's
    // palette slot: the nth seat with that look, or its team: LookAlikes.Variant); a real (imported) body wears the same
    // variant as a tint (SeatTint). _seatKind = the seat's character look whether or not look-alikes are on
    ModelInstance? _standin; // Limoki's Dark Samus body for her look-alike seats, null = the recolour
    ModelInstance? _standinAlt; // and her morph ball, null = the recoloured Samus ball
    string _standinAltName = DarkSamusStandin.ModelNames[1];
    bool _standinBallOriginal; // dev: her previous ball paint
    bool _floatOff; // dev: Dark Samus look-alike seats walk on Samus's steps as before
    bool _looksOn; // the look-alikes and the Scout Drone's attack fallbacks (CampaignRenderer.DroneFallback.cs)
    readonly LookAlikes.Look[] _seatLook = System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Repeat(LookAlikes.Look.None, 16));
    readonly LookAlikes.Look[] _seatKind = System.Linq.Enumerable.ToArray(System.Linq.Enumerable.Repeat(LookAlikes.Look.None, 16));
    readonly LookAlikes.Variant[] _seatVariant = new LookAlikes.Variant[16];
    // the seats --lookvariant set (dev pictures): a vanilla body takes MPH's own palette for the variant too
    readonly bool[] _seatDevVariant = new bool[16];

    // a Trooper / Dark Samus seat's team or duplicate tint for its real body (zero: none, or another hunter's skin)
    Vector4 SeatTint(PlayerEntity p)
    {
        int i = p.SlotIndex;
        if (i < 0 || i >= _seatKind.Length) return Vector4.Zero;
        if (_seatKind[i] == LookAlikes.Look.None && BrawlHunterColours.Is(_seatSkin[i])) return BrawlTint(_seatSkin[i]!, _seatVariant[i]).Main;
        if (_seatKind[i] == LookAlikes.Look.None) // (Prime 4 Sylux's real body: her own copy colours, BeyondSyluxColours)
            return BeyondSyluxColours.Is(_seatSkin[i]) && BeyondSyluxColours.Tint(_seatVariant[i]) is { } st ? new Vector4(st.R, st.G, st.B, st.W) : Vector4.Zero;
        return LookAlikes.BodyTint(_seatKind[i] == LookAlikes.Look.DarkSamus, _seatVariant[i]) is { } t ? new Vector4(t.R, t.G, t.B, t.W) : Vector4.Zero;
    }
    // an HD hunter from Brawl (his body, alt form, turret and bomb, and his pictures) in a team or copy colour
    internal static (Vector4 Main, Vector4 Lights) BrawlTint(string skin, LookAlikes.Variant v)
    {
        if (BrawlHunterColours.Tint(skin, v) is not { } t) return (Vector4.Zero, Vector4.Zero);
        var l = BrawlHunterColours.Lights(skin, v);
        return (new Vector4(t.R, t.G, t.B, t.W), new Vector4(l.R, l.G, l.B, l.W));
    }
    // ... and a same-look copy's lights colour (the two-tone copies 2-8, GxShader uTint2)
    Vector4 SeatTint2(PlayerEntity p)
    {
        int i = p.SlotIndex;
        if (i < 0 || i >= _seatKind.Length) return Vector4.Zero;
        if (_seatKind[i] == LookAlikes.Look.None && BrawlHunterColours.Is(_seatSkin[i])) return BrawlTint(_seatSkin[i]!, _seatVariant[i]).Lights;
        if (_seatKind[i] == LookAlikes.Look.None)
        {
            var sl = BeyondSyluxColours.Is(_seatSkin[i]) ? BeyondSyluxColours.Light(_seatVariant[i]) : (0f, 0f, 0f);
            return new Vector4(sl.Item1, sl.Item2, sl.Item3, BeyondSyluxColours.Is(_seatSkin[i]) ? BeyondSyluxColours.LightHue(_seatVariant[i]) : 0);
        }
        var l = LookAlikes.BodyLight(_seatKind[i] == LookAlikes.Look.DarkSamus, _seatVariant[i]);
        // (w -1: a trooper's colour goes only on his coloured parts, his black kept: GxShader)
        return new Vector4(l.R, l.G, l.B, _seatKind[i] == LookAlikes.Look.DarkSamus ? 0 : -1);
    }
    // a Samus seat in one of her imported suits: its team / copy colours on the suit (SuitColours: GxShader w 11+k), as
    // the MPH palette other devices draw her in (null: the 1st Samus, another skin or hunter)
    (Vector4 Tint, Vector4 Second, Vector4 Lights, Vector4 Hue, Vector4 Ref, Vector4 Chest)? SuitTint(PlayerEntity p)
    {
        int i = p.SlotIndex;
        if (i < 0 || i >= _seatKind.Length || _seatKind[i] != LookAlikes.Look.None || p.Hunter != Hunter.Samus
            || _seatSkin[i] is not string skin || !SuitColours.IsSuit(skin) || SuitColours.For(skin, _seatVariant[i]) is not { } c) return null;
        return (new Vector4(c.Tint.R, c.Tint.G, c.Tint.B, c.Tint.W), new Vector4(c.Second.R, c.Second.G, c.Second.B, 0),
            new Vector4(c.Lights.R, c.Lights.G, c.Lights.B, c.Lights.ChestRef), new Vector4(c.Hue.Main, c.Hue.Second, c.Hue.Third, c.Hue.Lights),
            new Vector4(c.Ref.Main, c.Ref.Second, c.Ref.Grey, c.Ref.Greys),
            new Vector4(c.Chest.R, c.Chest.G, c.Chest.B, c.Chest.Hue));
    }
    // the campaign's own suit (_suit, RECOMP SETTINGS' suit) in the file's colour (the file select's colour box, 12-03):
    // SuitColours' set for the colour's variant, as SuitTint gives a match seat in that colour; none in the default colour
    // a file colour (0-7, the lobby's) as its variant: First-Fourth, then Fifth-Eighth (LookAlikes.VariantFor)
    static LookAlikes.Variant ColourVariant(int colour) => colour < 4 ? (LookAlikes.Variant)colour : (LookAlikes.Variant)(colour + 2);

    // the campaign file's colour now (the pause menu's FILE COLOUR row; null outside a campaign file)
    public int? FileColour() => _matchSettings == null && _fhLevel == null ? _colour : null;

    // ... and who that file plays, for HUNTER COLOUR's colour box (owner 2026-12-07 #14: "the picker like it was")
    public (Hunter Hunter, string? Character, string? Skin)? FileWho() => FileColour() == null ? null : (_hunter, _character, _characterSkin);

    // the pause menu's FILE COLOUR (owner 2026-12-03 "can the user adjust color or skin at at any time? just not hunter?"):
    // the file's colour changed in play: MPH's palette (Recolor), the seat's variant (the 5th-8th sets, Trooper / Sylux /
    // look-alike tints: SetSkinHooks and the body tints read it every frame), the HD suit's tint (DrawSuit), and the file
    public void ChangeColour(int colour)
    {
        int c = Math.Clamp(colour, 0, LookAlikes.Colours - 1);
        if (c == _colour || FileColour() == null) return;
        _colour = c;
        if (_host?.Player is PlayerEntity p) p.Recolor = CampaignRecolor;
        if (!_seatDevVariant[0]) _seatVariant[0] = ColourVariant(c);
        Log.Info("MPHCampaign", $"file colour: now colour {c + 1}"); // (written to the file on resume: SaveColour)
    }

    // the model the campaign's suit is drawn with in the file's colour: the Fusion Suit's 2nd-4th colours are the disc's Varia /
    // Gravity / Phazon palettes where imported, as in a match (ConfigureSkins) and in the colour box's pictures; one of
    // those picked as the suit itself is a colour of the Fusion Suit (SuitColours.FileLook)
    string? WornSuit(string? suit)
    {
        if (suit == null || HdRoot is not string hd || FileColour() == null) return suit;
        if (SuitColours.IsPalette(suit) && !Characters.Imported(hd, SuitColours.BaseOf(suit))) return suit;
        var (id, colour) = SuitColours.FileLook(suit, _colour);
        string palette = SuitColours.Palette(id, ColourVariant(colour));
        return palette != id && Characters.Imported(hd, palette) ? palette : id;
    }

    void TintCampaignSuit(CampaignSuit suit)
    {
        int colour = SuitColours.FileLook(_suitId ?? suit.Id, _colour).Colour;
        // (a disc palette, on or on its way in, keeps its own colours: WornSuit)
        if (colour > 0 && !SuitColours.IsPalette(_wornSuit) && SuitColours.IsSuit(suit.Id) && SuitColours.For(suit.Id, ColourVariant(colour)) is { } c)
        {
            suit.SeatTint = new Vector4(c.Tint.R, c.Tint.G, c.Tint.B, c.Tint.W);
            suit.SeatTint2 = new Vector4(c.Second.R, c.Second.G, c.Second.B, 0);
            suit.SeatTint3 = new Vector4(c.Lights.R, c.Lights.G, c.Lights.B, c.Lights.ChestRef);
            suit.SeatHue = new Vector4(c.Hue.Main, c.Hue.Second, c.Hue.Third, c.Hue.Lights);
            suit.SeatRef = new Vector4(c.Ref.Main, c.Ref.Second, c.Ref.Grey, c.Ref.Greys);
            suit.SeatChest = new Vector4(c.Chest.R, c.Chest.G, c.Chest.B, c.Chest.Hue);
        }
        else
        {
            suit.SeatTint = suit.SeatTint2 = Vector4.Zero;
        }
    }

    readonly string?[] _seatName = new string?[16]; // D7: the picked character's name (target health bar, RESULTS)

    // the Trooper's barrier in his skin's colour: the ForceField model's palettes (Metadata.DoorPalettes: door type -> palette)
    readonly int[] _seatShieldRecolor = new int[16];

    static int ShieldRecolor(string? skin) => skin?.ToLowerInvariant() switch
    {
        "mp1powertrooper" => Metadata.DoorPalettes[1], // Volt Driver's yellow
        "mp1icetrooper" => Metadata.DoorPalettes[5], // Judicator's ice blue
        "mp1wavetrooper" => Metadata.DoorPalettes[7], // Shock Coil's
        "mp1plasmatrooper" => Metadata.DoorPalettes[6], // Magmaul's red
        _ => Metadata.DoorPalettes[0], // Power Beam's
    };

    string? HdRoot => _gunsRoot != null ? System.IO.Path.Combine(System.IO.Path.GetDirectoryName(_gunsRoot) ?? "", "hd") : null;
    string? BodiesRoot => _gunsRoot != null ? System.IO.Path.Combine(System.IO.Path.GetDirectoryName(_gunsRoot) ?? "", "bodies") : null;

    // Limoki's Dark Samus stand-in (Core DarkSamusStandin.cs) in place of the recoloured Samus, and her morph ball (owner
    // 10-27), built before the room (after the looks' sets: it carries her team / copy colours too), not on the first
    // frame. GL thread, after the ROM's paths are set: ConfigureSkins runs before them on Android, where her build
    // failed and every Dark Samus seat wore the recoloured Samus (owner 11-09). Her model is the only Dark Samus look
    // (owner 11-09); the recolour is drawn only if her build fails, and logs why
    void LoadStandin()
    {
        _standin = _standinAlt = null;
        if (Array.IndexOf(_seatLook, LookAlikes.Look.DarkSamus) < 0) return;
        _standin = DarkSamusStandin.Available ? Read.GetModelInstance(DarkSamusStandin.ModelNames[0]) : null;
        _standinAltName = DarkSamusStandin.ModelNames[_standinBallOriginal && DarkSamusStandin.OriginalBallAvailable ? 2 : 1];
        _standinAlt = DarkSamusStandin.BallAvailable ? Read.GetModelInstance(_standinAltName) : null;
        if (_standin != null) Log.Info("MPHCampaign", $"skins: Dark Samus seats wear Limoki's stand-in{(_standinAlt != null ? " and ball" : "")}");
        if (_standin != null) PlayerEntity.HostWarmFittedIce(_standin.Model);
        else Log.Error("MPHCampaign", $"skins: Dark Samus stand-in didn't build, seats wear the recolour: {DarkSamusStandin.LastMessage ?? "no reason recorded"}");
    }

    // with the match's scene just built, on the thread that built it: her stand-in body and ball go into the scene now, as
    // SceneSetup does for the hunters' own models. Left to the first step that draws them (Scene.UpdateMaterials), her own
    // player's first morph held the match 99 ms for the body and 59 ms for the ball (Odin, 2026-12-23)
    Scene? _standinScene; // the scene that has them (a match built ahead gets them on its worker, any other in FinishSkinLoads)

    void SetUpStandins()
    {
        if (_host == null || _standinScene == _host.Scene) return;
        _standinScene = _host.Scene;
        Scene.HostLateModel ??= (name, ms) => Log.Info("MPHPerf", $"model {name} set up in play: {ms:0.0} ms");
        if (_standin != null) _host.Scene.LoadModel(_standin.Model);
        if (_standinAlt != null) _host.Scene.LoadModel(_standinAlt.Model);
    }

    // GL thread, with the room load (OnSurfaceChanged): each distinct skin on a worker (its hunter's model looked up here)
    void StartSkinLoads()
    {
        LoadStandin();
        StartTrooperStandinLoads(HdRoot, BodiesRoot); // Limoki's no-import Trooper (MatchTrooperStandin.cs)
        // the host-drawn bodies' ice reference (SuitIce.Reference: the reference body posed, read on this thread) now too,
        // not at a skinned seat's first freeze; their fits then run on workers
        if (Array.Exists(_seatSkin, id => id != null))
        {
            SuitIce.Reference("Samus_lod0");
            SuitIce.Reference("Nox_lod0");
        }
        StartRetroEnemyLoads(); // imported Retro enemies Hard Mode can place (MatchRetroEnemies.cs)
        StartHdBombLoads(HdRoot != null ? BodiesRoot : null); // the HD trophy Kanden's tail bomb (MatchHdBomb.cs; first: it also clears an earlier match's)
        StartHdTurretLoads(HdRoot != null ? BodiesRoot : null); // the HD trophy Weavel's Halfturret turret (MatchHdTurret.cs; the same)
        string? hdRoot = HdRoot;
        if (hdRoot == null) return;
        string? bodiesRoot = BodiesRoot;
        StartDroneLoads(bodiesRoot);
        StartLockjawLoads(bodiesRoot); // Beyond Sylux's Prime 4 Lockjaw (MatchLockjaw.cs)
        StartHdAltLoads(bodiesRoot); // the HD trophy Kanden's Stinglarva (MatchHdAlt.cs)
        foreach (string? id in _seatSkin)
        {
            if (id != null && bodiesRoot != null && !_bodyLoads.ContainsKey(id) && !_bodies.ContainsKey(id) && CampaignRetroBody.Imported(bodiesRoot, id))
            {
                string bid = id;
                _bodyLoads[bid] = Task.Factory.StartNew(() => CampaignRetroBody.TryLoad(bodiesRoot, bid), TaskCreationOptions.LongRunning);
            }
            if (id == null || _skinLoads.ContainsKey(id) || _skins.ContainsKey(id)) continue;
            if (!Characters.Imported(hdRoot, id))
            {
                Log.Info("MPHCampaign", $"skins: {id} isn't imported here -- MphRead's own model for its seats");
                continue;
            }
            Model? model = null;
            try { model = CampaignSuit.HunterModel(CampaignSuit.RigHunter(id)); }
            catch (Exception ex) { Log.Warn("MPHCampaign", $"skins: {id}: hunter model: {ex.Message}"); }
            string skin = id;
            _skinLoads[skin] = Task.Factory.StartNew(() => CampaignSuit.TryLoad(hdRoot, skin, model), TaskCreationOptions.LongRunning);
        }
    }

    // after the room (OnSurfaceChanged): wait for the loads and make their GL objects, so the first frame shows them; a
    // load past 5 s goes in during play (UpdateSkins)
    void FinishSkinLoads()
    {
        SetUpStandins();
        if (_skinLoads.Count == 0 && _bodyLoads.Count == 0) return;
        long t0 = Stopwatch.GetTimestamp();
        foreach (var (id, task) in _bodyLoads)
        {
            double left = 5000 - Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            if (left <= 0 || !task.Wait(TimeSpan.FromMilliseconds(left))) break;
            CampaignRetroBody? body = task.IsCompletedSuccessfully ? task.Result : null;
            while (body != null && !body.Failed && !body.Warm(100) && Stopwatch.GetElapsedTime(t0).TotalMilliseconds < 5000)
            {
                System.Threading.Thread.Sleep(1);
            }
        }
        foreach (var (id, task) in _skinLoads)
        {
            double left = 5000 - Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            if (left <= 0 || !task.Wait(TimeSpan.FromMilliseconds(left))) break;
            CampaignSuit? suit = task.IsCompletedSuccessfully ? task.Result : null;
            while (suit != null && !suit.Warm(100) && Stopwatch.GetElapsedTime(t0).TotalMilliseconds < 5000)
            {
                System.Threading.Thread.Sleep(1);
            }
        }
        UpdateSkins();
        Log.Info("MPHCampaign", $"skins before the first frame: {_skins.Count} ready ({_bodies.Count} native bodies), {_skinLoads.Count + _bodyLoads.Count} still loading, "
            + $"{Stopwatch.GetElapsedTime(t0).TotalMilliseconds:0} ms");
    }

    // GL thread, every frame: GL steps for the skins in use and the ones still loading; a loaded one goes in once it draws
    // without a stall
    void UpdateSkins()
    {
        foreach (CampaignSuit s in _skins.Values) s.Warm(WarmBudgetMs);
        UpdateBodies();
        if (_skinLoads.Count == 0) return;
        List<string>? done = null;
        foreach (var (id, task) in _skinLoads)
        {
            if (!task.IsCompleted) continue;
            if (task.IsFaulted || task.Result == null)
            {
                if (task.IsFaulted) Log.Error("MPHCampaign", $"skins: {id} failed: {task.Exception?.GetBaseException().Message}");
                (done ??= new()).Add(id);
                continue;
            }
            if (!task.Result.Warm(WarmBudgetMs)) continue;
            _skins[id] = task.Result;
            (done ??= new()).Add(id);
            Log.Info("MPHCampaign", $"skins: {id} in place (body {task.Result.HasBody}, ball {task.Result.HasBall})");
        }
        if (done != null) foreach (string id in done) _skinLoads.Remove(id);
    }

    // the native bodies' loads, as the suits' below
    void UpdateBodies()
    {
        if (_bodyLoads.Count == 0) return;
        List<string>? done = null;
        foreach (var (id, task) in _bodyLoads)
        {
            if (!task.IsCompleted) continue;
            if (task.IsFaulted || task.Result == null || task.Result.Failed)
            {
                if (task.IsFaulted) Log.Error("MPHCampaign", $"skins: body {id} failed: {task.Exception?.GetBaseException().Message}");
                (done ??= new()).Add(id);
                continue;
            }
            if (!task.Result.Warm(WarmBudgetMs)) continue;
            _bodies[id] = task.Result;
            (done ??= new()).Add(id);
            Log.Info("MPHCampaign", $"skins: {id} in place as a native body");
        }
        if (done != null) foreach (string id in done) _bodyLoads.Remove(id);
    }

    // the seat's native body (its skin's bodies/ folder; a Trooper seat without one: Limoki's stand-in,
    // MatchTrooperStandin.cs), or null
    CampaignRetroBody? BodyOf(PlayerEntity p)
    {
        int i = p.SlotIndex;
        if (i < 0 || i >= _seatSkin.Length) return null;
        if (p.IsMainPlayer && SuitShown) return null;
        if (_seatSkin[i] is string id && _bodies.TryGetValue(id, out CampaignRetroBody? b) && !b.Failed) return b;
        return TrooperStandinOf(i);
    }

    CampaignSuit? SkinOf(PlayerEntity p)
    {
        int i = p.SlotIndex;
        if (i < 0 || i >= _seatSkin.Length || _seatSkin[i] is not string id) return null;
        // the campaign's own suit already draws the main player (a dev-launched Samus match with RECOMP SETTINGS' suit)
        if (p.IsMainPlayer && SuitShown) return null;
        return _skins.TryGetValue(id, out CampaignSuit? s) ? s : null;
    }

    // with SetPlayerHooks: MphRead leaves each skinned seat's body / ball to us while the step collects its draw items
    void SetSkinHooks(bool on)
    {
        foreach (PlayerEntity p in PlayerEntity.Players)
        {
            if (p == null) continue;
            CampaignSuit? s = on ? SkinOf(p) : null;
            bool body = s?.HasBody == true || on && BodyOf(p) != null;
            // (Limoki's no-import Trooper stands in for the body only: the seat keeps its look-alike ball, gun and drone)
            bool standinBody = on && s?.HasBody != true && IsTrooperStandin(BodyOf(p));
            if (p.SlotIndex >= 0 && p.SlotIndex < _seatShieldRecolor.Length) p.HostShieldRecolor = _seatShieldRecolor[p.SlotIndex];
            p.HostOwnBiped = body;
            // its HD suit falls on the DEATH look's ragdoll (CampaignSuit.RagdollPose) when it rides this hunter's DS rig; a
            // native body (CampaignRetroBody) when its clips map its bones to the ragdoll's (BodyClips.Ragdoll: Prime 4
            // Sylux so far), otherwise that seat dies as MPH's
            CampaignRetroBody? nb = on ? BodyOf(p) : null;
            p.HostOwnRagdoll = nb != null ? nb.Clips.Ragdoll != null : s?.HasBody == true && s.BodyRig == p.Hunter;
            // MphRead's own body / ball in the seat's look-alike colours (only where the skin's own aren't drawn)
            LookAlikes.Look look = s == null && (!body || standinBody) && p.SlotIndex >= 0 && p.SlotIndex < _seatLook.Length ? _seatLook[p.SlotIndex] : LookAlikes.Look.None;
            LookAlikes.Variant variant = p.SlotIndex >= 0 && p.SlotIndex < _seatVariant.Length ? _seatVariant[p.SlotIndex] : LookAlikes.Variant.First;
            int phase = LookAlikes.ShimmerPhase(_frame, p.SlotIndex);
            p.HostLookRecolor = LookAlikes.RecolorFor(look, variant, Metadata.HunterModels[p.Hunter][0], phase);
            p.HostGunLookRecolor = LookAlikes.RecolorFor(look, variant, Metadata.HunterModels[p.Hunter][3], phase); // its first-person gun
            // her stand-in body: her own paint as the 1st, her team / copy colours made from it (the ball and gun keep the
            // recolour). Never on a seat with its own native body (Echoes Dark Samus), hooks off too: between the steps her
            // ragdoll is fitted and drawn on that body, and a stand-in left there hid it (she stood when killed, 2026-11-10)
            bool standin = _standin != null && look == LookAlikes.Look.DarkSamus && p.HostLookRecolor >= 0 && (on || BodyOf(p) == null);
            p.HostBodyModel = standin ? _standin : null;
            p.HostFloatPose = !_floatOff && look == LookAlikes.Look.DarkSamus && p.HostLookRecolor >= 0 && p.Hunter == Hunter.Samus;
            p.HostBodyRecolor = standin && variant != LookAlikes.Variant.First
                ? LookAlikes.RecolorFor(look, variant, DarkSamusStandin.ModelNames[0], phase) : -1;
            bool standinAlt = _standinAlt != null && look == LookAlikes.Look.DarkSamus && p.HostLookRecolor >= 0 && p.Hunter == Hunter.Samus;
            p.HostAltModel = standinAlt ? _standinAlt : null;
            p.HostAltRecolor = standinAlt && variant != LookAlikes.Variant.First
                ? LookAlikes.RecolorFor(look, variant, _standinAltName, phase) : -1;
            // Dark Samus's phazon glows ride her shoulder pads (CampaignRenderer.LookAlikeFx.cs); not on Limoki's stand-in
            // (her own shoulders, owner 10-27)
            p.HostTrackNodes = look == LookAlikes.Look.DarkSamus && p.HostLookRecolor >= 0 && !standin ? PhazonNodes : null;
            p.HostDroneLookRecolor = p.SlotIndex >= 0 && p.SlotIndex < _seatLook.Length
                ? LookAlikes.RecolorFor(_seatLook[p.SlotIndex], variant, Metadata.EnemyModelNames[23]) : -1; // the Psycho Bit stand-in (drawn only without the drone's body)
            // the 5th-8th seat with the same hunter (no character look): HunterColours' sets on its body, alt, gun and bombs
            // (and the 3rd/4th team, blue / purple: HunterColours' team sets the same way, 2026-12-03)
            int copy = LookAlikes.NewCopy(variant), teamSet = LookAlikes.NewTeam(variant);
            bool hunterCopy = (copy >= 0 || teamSet >= 0) && p.SlotIndex >= 0 && p.SlotIndex < _seatKind.Length && _seatKind[p.SlotIndex] == LookAlikes.Look.None;
            int CopyRecolor(string model) => teamSet >= 0 ? HunterColours.TeamRecolorFor(model, teamSet) : HunterColours.RecolorFor(model, copy);
            if (hunterCopy)
            {
                p.HostLookRecolor = CopyRecolor(Metadata.HunterModels[p.Hunter][0]);
                p.HostGunLookRecolor = CopyRecolor(Metadata.HunterModels[p.Hunter][3]);
            }
            // a dev picture's 1st-4th / team variant on a vanilla body: MPH's pal_01-04 / team palette (a real match gets it
            // from the seat's Recolor, which --lookvariant leaves at the seat order's; the 1st too, owner 11-09: a 1st in
            // seat 2 wore seat 2's colour)
            else if (copy < 0 && p.SlotIndex >= 0 && p.SlotIndex < _seatDevVariant.Length
                && _seatDevVariant[p.SlotIndex] && look == LookAlikes.Look.None && _seatKind[p.SlotIndex] == LookAlikes.Look.None)
            {
                p.HostLookRecolor = (int)variant;
                p.HostGunLookRecolor = (int)variant;
            }
            // the 2nd-4th Samus's ball by the owner's rule (HunterColours.SamusBalls), MPH's own pal_02-04 on her body
            if (!hunterCopy && p.Hunter == Hunter.Samus && s == null && !body && look == LookAlikes.Look.None
                && p.SlotIndex >= 0 && p.SlotIndex < _seatKind.Length && _seatKind[p.SlotIndex] == LookAlikes.Look.None)
            {
                int ball = HunterColours.SamusBallFor(Metadata.HunterModels[Hunter.Samus][0], p.HostLookRecolor >= 0 ? p.HostLookRecolor : p.Recolor);
                if (ball >= 0) p.HostLookRecolor = ball;
            }
            p.HostBombLookRecolor = hunterCopy && p.Hunter == Hunter.Kanden ? CopyRecolor("KandenAlt_TailBomb") : -1;
            p.HostSyluxTrailRecolor = hunterCopy && p.Hunter == Hunter.Sylux ? CopyRecolor(HunterColours.TrailModel) : -1;
            p.HostSyluxBombColor = hunterCopy && p.Hunter == Hunter.Sylux
                && (teamSet >= 0 ? HunterColours.TeamBombColor(teamSet) : HunterColours.SyluxBombColor(copy)) is var sc
                ? new Vector3(sc.R, sc.G, sc.B) : null;
            p.HostCharacterName = p.SlotIndex >= 0 && p.SlotIndex < _seatName.Length ? _seatName[p.SlotIndex] : null;
            p.HostPortrait = SeatPortrait(p);
            p.HostOwnAlt = s?.HasBall == true || on && (DroneOf(p) != null || LockjawOf(p) != null || CrawlOf(p) != null || HdAltOf(p) != null);
            // a native body's own morph ball trail colour; the Dark Samus look-alike / stand-in takes her ball's blue too
            // (trail, morph sphere, boost glow: owner 10-27, it had gone back to MPH's yellow)
            p.HostTrailColor = on ? BodyOf(p)?.Clips.Trail
                ?? (look == LookAlikes.Look.DarkSamus && p.HostLookRecolor >= 0 ? MphRecomp.Campaign.DarkSamusBody.Trail : (Vector3?)null) : null;
            // her arm cannon's light strips on the Power Beam: deep phazon blue (owner 10-27; MPH's are amber)
            p.HostGunLightColor = on && look == LookAlikes.Look.DarkSamus && p.HostGunLookRecolor >= 0 ? PhazonStrip : null;
            // the Trooper's standing body while his Scout Drone flies (MphRead HalfturretEntity.HostBodyModel): his skin
            if (p.Halfturret is HalfturretEntity t) t.HostBodyByApp = p.HostScoutDrone && body;
        }
    }

    static readonly Vector3 PhazonStrip = new Vector3(20, 80, 255) / 255f;

    // after each sim step: the balls' roll
    void TickSkins()
    {
        foreach (PlayerEntity p in PlayerEntity.Players)
        {
            if (p != null && SkinOf(p) is CampaignSuit s) s.Tick(p);
            if (p != null && BodyOf(p) is CampaignRetroBody b) b.Tick(p);
            if (p != null) TickDrone(p);
            if (p != null) TickLockjaw(p);
            if (p != null) TickCrawl(p); // Brawl Zero Suit Samus's army crawl (MatchCrawl.cs)
        }
        TickRetroEnemies(); // imported Retro enemies Hard Mode placed (MatchRetroEnemies.cs)
        TickBlasterFx(); // the Pirate Blaster's shots in Prime 1's look (CampaignRenderer.BlasterFx.cs; its systems step in TickDroneFx)
        TickPrimeShots(); // a Prime 2 / 3 cannon's Power Beam in its own game's look (CampaignRenderer.PrimeShotFx.cs)
        TickHyperBeamFx(); // the Hyper Beam's shots in Corruption's look (CampaignRenderer.HyperBeamFx.cs; its systems step in TickDroneFx)
        TickTurretFx(); // Shooting Gallery turret's Echoes effects (CampaignRenderer.TurretFx.cs; its systems step in TickDroneFx)
        TickGrappleFx(); // the grapple beam in Echoes' look and sound (CampaignRenderer.GrappleFx.cs; its systems step in TickDroneFx)
        TickSpiderFx(); // the spider ball's Echoes loop and bolt (CampaignRenderer.SpiderFx.cs)
        TickPillarFx(); // Mining Plaza's collapsing pillars in Echoes' look and sound (CampaignRenderer.PillarFx.cs; its systems step in TickDroneFx)
        TickPrime1Fx(); // Prime 1 rooms' snow, splashes and visor runoff (CampaignRenderer.Prime1Fx.cs)
        TickHolidaySnow(); // HOLIDAY MODE's falling snow (CampaignRenderer.HolidaySnow.cs)
        TickQuarryFx(); // Main Quarry's crane and wall sounds, dust and pieces (CampaignRenderer.QuarryFx.cs)
        TickDroneFx(); // the Scout Drone's Prime 1 effects (CampaignRenderer.DroneFx.cs)
        TickDroneFallback(); // ... or MPH's own where the import has none (CampaignRenderer.DroneFallback.cs)
        ChainPrimeShotImpact(); // the Prime 2 / 3 cannons' hits (as the next)
        ChainHyperBeamImpact(); // the Hyper Beam's hits (after the two above set HostImpact, before the Paralyzer chains in)
        TickParalyzerFx(); // the Paralyzer in Brawl's look (CampaignRenderer.ParalyzerFx.cs; after the two above: HostImpact)
        TickHyperFx(); // Dark Samus's Hyper Ball in Corruption's look and sound (CampaignRenderer.HyperFx.cs)
    }

    readonly float[] _ddMtx = new float[9]; // DoubleDamageLook's matrix for the seat being drawn

    // the seat's double damage texture as a GL texture for the custom bodies (0 = off): MphRead runs headless, so its
    // DoubleDmgBindingId is a HostTextures key, uploaded as the room's draw items are (BindTexture)
    int DdGlTexture(PlayerEntity? p, Scene scene) =>
        p != null && p.DoubleDamage && p.DoubleDmgBindingId != 0 && BindTexture(p.DoubleDmgBindingId, scene) ? _textures[p.DoubleDmgBindingId].Tex : 0;

    // recomp: a frozen seat's fitted ice on the body drawn here (SuitIce.cs, PlayerFittedIce.cs): vanilla's shell for the
    // seat's MPH body (Ref; each body fits it to itself) in vanilla's ice texture and lighting; null = none
    readonly IceLook _iceLook = new();
    IceLook? IceOf(PlayerEntity p, Scene scene)
    {
        int id = p.HostIceBindingId;
        if (id == 0 || !BindTexture(id, scene)) return null;
        LightInfo l = p.HostLights;
        _iceLook.Tex = _textures[id].Tex;
        _iceLook.Push = 0;
        _iceLook.Ref = SuitIce.Reference(p.HostBipedModel1.Model.Name);
        _iceLook.Facets = p.HostIceLook == 2;
        (_iceLook.L1, _iceLook.C1, _iceLook.L2, _iceLook.C2) = (l.Light1Vector, l.Light1Color, l.Light2Vector, l.Light2Color);
        (_iceLook.Dif, _iceLook.Amb) = (p.HostIceDiffuse, p.HostIceAmbient);
        return _iceLook;
    }

    void DrawSkins(Scene scene, SuitPass pass)
    {
        CpuSub("before skins");
        DrawArmCannon(scene, pass); // the main player's first-person arm cannon (MatchArmCannon.cs)
        CpuSub("arm cannon");
        PlaceBlasterFx(scene, pass); // the Pirate Blaster bolts' halos placed with their trails (CampaignRenderer.BlasterFx.cs)
        PlaceHyperLines(scene, pass); // the player's own Hyper Beam shots straight from the muzzle (CampaignRenderer.HyperLine.cs)
        DrawPrime1Fx(scene, pass); // Prime 1 rooms' snow (CampaignRenderer.Prime1Fx.cs)
        DrawHolidaySnow(scene, pass); // HOLIDAY MODE's falling snow (CampaignRenderer.HolidaySnow.cs)
        DrawMaxHeight(scene, pass); // the placer's "Max height" grid (PickupPlacer.cs)
        DrawBotPaths(scene, pass); // the placer's Bot paths view, dev builds (PickupPlacer.BotPaths.cs)
        DrawDroneFx(scene, pass); // the Scout Drone's Prime 1 effects (CampaignRenderer.DroneFx.cs)
        DrawPrimeShots(scene, pass); // the Prime 2 / 3 cannons' Power Beam (CampaignRenderer.PrimeShotFx.cs)
        DrawBlasterFx(scene, pass); // the Pirate Blaster shots' swooshes (CampaignRenderer.BlasterFx.cs)
        DrawTurretFx(scene, pass); // the turret slot's Echoes arcs (CampaignRenderer.TurretFx.cs)
        DrawParalyzerFx(scene, pass); // the Paralyzer in Brawl's look (CampaignRenderer.ParalyzerFx.cs)
        // the Hyper Beam's effects and swooshes under Corruption's Hyper Mode grade (CampaignRenderer.HyperGrade.cs)
        bool graded = HyperGradeBegin(scene, pass);
        DrawDroneFx(scene, pass, hyper: true);
        DrawTurretFx(scene, pass, hyper: true); // ... and its PMUS squares, after the core (Corruption's order)
        DrawHyperBeamFx(scene, pass); // the Hyper Beam shots' swooshes (CampaignRenderer.HyperBeamFx.cs)
        if (graded) HyperGradeEnd();
        DrawHyperFx(scene, pass); // Dark Samus's Hyper Ball in Corruption's look (CampaignRenderer.HyperFx.cs)
        DrawSpiderFx(scene, pass); // the spider ball's bolt to the track (CampaignRenderer.SpiderFx.cs)
        DrawDroneFallback(scene, pass); // ... or the fallbacks without the import (CampaignRenderer.DroneFallback.cs)
        DrawLookAlikeFx(scene, pass); // Dark Samus look-alike's phazon glow (CampaignRenderer.LookAlikeFx.cs)
        CpuSub("effects");
        bool enemies = DrawRetroEnemies(scene, pass); // imported Retro enemies Hard Mode placed (MatchRetroEnemies.cs)
        DrawLockjawFx(scene, pass); // Beyond Sylux's Lockjaw orb (CampaignRenderer.LockjawFx.cs)
        if (_skins.Count == 0 && _bodies.Count == 0 || _host == null || scene != _host.Scene)
        {
            if (enemies) RestoreMphGl();
            return;
        }
        bool drew = DrawSkinSeats(scene, pass, across: false) || enemies; // (an enemy's body needs MphRead's state back too)
        if (DrawHdBombs(scene, pass)) drew = true; // the HD trophy Kanden's tail bombs (MatchHdBomb.cs)
        if (DrawHdTurrets(scene, pass)) drew = true; // the HD trophy Weavel's Halfturret turrets (MatchHdTurret.cs)
        CpuSub("seats");
        if (drew) RestoreMphGl();
    }

    // DrawSkins' seats. across: only the see-through and glowing parts of the seats across the water's surface from the
    // camera, drawn before that surface (DrawSeatsAcrossWater, CampaignArena.cs); false: every other seat, and all solid parts
    bool DrawSkinSeats(Scene scene, SuitPass pass, bool across)
    {
        bool drew = false;
        bool seeThrough = pass is SuitPass.Translucent or SuitPass.Additive;
        foreach (PlayerEntity p in PlayerEntity.Players)
        {
            if (p == null || seeThrough && AcrossWater(scene, p) != across) continue;
            CampaignSuit? s = SkinOf(p);
            CampaignRetroBody? nb = BodyOf(p), drone = DroneOf(p);
            // the seat's team / duplicate tint on its real looks while they draw it (shared by every seat wearing them)
            Vector4 tint = SeatTint(p), tint2 = SeatTint2(p);
            if (s != null && SuitTint(p) is { } st) (tint, tint2, s.SeatTint3, s.SeatHue, s.SeatRef, s.SeatChest) = st;
            if (s != null) (s.SeatTint, s.SeatTint2) = (tint, tint2);
            if (nb != null) (nb.SeatTint, nb.SeatTint2) = (tint, tint2);
            if (drone != null) (drone.SeatTint, drone.SeatTint2) = (tint, tint2);
            // ... and its double damage, as MphRead draws it on a vanilla body (PlayerDraw: every lit material)
            int dd = DdGlTexture(p, scene);
            if (dd != 0) DoubleDamageLook.Matrix(scene.LiveFrames, p.DoubleDamageModel.Model.Recolors[0].Textures[0].Width, _ddMtx);
            if (s != null) { s.DdTex = dd; Array.Copy(_ddMtx, s.DdMtx, 9); }
            if (nb != null) { nb.DdTex = dd; Array.Copy(_ddMtx, nb.DdMtx, 9); }
            if (drone != null) { drone.DdTex = dd; Array.Copy(_ddMtx, drone.DdMtx, 9); }
            BodyRoomLight.Set(scene, p.HostLights); // the room's light and fog, as MphRead lights this player
            // its ice is drawn here on a body drawn here (an ice probe's odd seat keeps vanilla's shell, side by side)
            // (the campaign suit's wearer: DrawSuit's)
            if (!(p.IsMainPlayer && SuitShown)) p.HostOwnIce = (nb != null || s != null && s.HasBody) && !(PlayerEntity.HostIceProbe == 2 && (p.SlotIndex & 1) == 1);
            try
            {
                if (s == null && nb == null)
                {
                    if (p.IsAltForm && (DrawDrone(p, scene, pass) || DrawHdAlt(p, scene, pass))) drew = true; // a skinless Trooper's drone; the HD Stinglarva without its body
                    continue;
                }
                bool hasBody = nb != null || s!.HasBody;
                if (p.HostOwnIce && !p.HostIced && p.HostBipedModel1?.Model is { } biped)
                {
                    // (the body's shell fitted ahead of its first freeze, from the match's first frames: waiting until the body
                    // was first seen put your own body's fit, 4.6 MB of garbage, at your first death. 12-23)
                    FittedIce.IceReference? iceRef = SuitIce.Reference(biped.Name);
                    nb?.WarmIce(iceRef);
                    s?.WarmIce(iceRef);
                }
                if (p.HostScoutDrone && hasBody && p.Flags2.TestFlag(PlayerFlags2.Halfturret) && p.Halfturret is HalfturretEntity t
                    && t.Health > 0 && t.HostBodyModel is ModelInstance body)
                {
                    if (nb != null) nb.DrawStanding(t, p.Hunter, SmoothView(t, scene), scene.PerspectiveMatrix, pass, t.HostDamageFlash);
                    else s!.DrawStanding(body.AnimInfo, t.HostBodyPosition, t.FacingVector, SmoothView(t, scene), scene.PerspectiveMatrix, pass,
                        t.HostDamageFlash, t.Owner.CurAlpha); // cloaks with its owner
                    drew = true;
                }
                if (p.IsAltForm && (DrawDrone(p, scene, pass) || DrawLockjaw(p, scene, pass) || DrawCrawl(p, scene, pass) || DrawHdAlt(p, scene, pass)))
                {
                    drew = true;
                    continue;
                }
                if (p.IsAltForm)
                {
                    if (s == null || !s.HasBall || !p.Flags2.TestFlag(PlayerFlags2.DrawnThirdPerson)) continue;
                    s.DrawBall(p, SmoothView(p, scene), scene.PerspectiveMatrix, pass, p.HostDamageFlash, p.CurAlpha);
                    drew = true;
                }
                // (and a replay watching this seat from its eyes, PlayerEntity.HostFirstPersonSeat: T9)
                else if (hasBody && p.HostBipedAlpha > 0
                    && !((p.IsMainPlayer || p.SlotIndex == PlayerEntity.HostFirstPersonSeat) && CameraInBody(scene, p)))
                {
                    IceLook? ice = p.HostOwnIce && p.HostIced ? IceOf(p, scene) : null;
                    if (s != null) s.Ice = ice;
                    if (nb != null) nb.Ice = ice;
                    if (nb != null && !(s != null && s.HasBody && nb.Clips.SuitLegs.Contains((PlayerAnimation)p.HostBipedModel1.AnimInfo.Index[0])))
                    {
                        nb.DrawBody(p, SmoothView(p, scene), scene.PerspectiveMatrix, pass, p.HostBipedAlpha, p.HostDamageFlash);
                    }
                    else s!.DrawBody(p, SmoothView(p, scene), scene.PerspectiveMatrix, pass, p.HostBipedAlpha, p.HostDamageFlash, SuitLift(p, nb));
                    drew = true;
                }
            }
            finally
            {
                if (s != null) (s.SeatTint, s.SeatTint2, s.SeatTint3, s.SeatHue, s.SeatRef, s.SeatChest) = (Vector4.Zero, Vector4.Zero, Vector4.Zero, Vector4.Zero, Vector4.Zero, Vector4.Zero);
                if (nb != null) (nb.SeatTint, nb.SeatTint2) = (Vector4.Zero, Vector4.Zero);
                if (drone != null) (drone.SeatTint, drone.SeatTint2) = (Vector4.Zero, Vector4.Zero);
                if (s != null) (s.DdTex, s.Ice) = (0, null);
                if (nb != null) (nb.DdTex, nb.Ice) = (0, null);
                if (drone != null) drone.DdTex = 0;
                BodyRoomLight.Clear();
            }
        }
        return drew;
    }

    // MphRead's own drawing state back, as DrawSuit leaves it
    void RestoreMphGl()
    {
        GLES30.GlUseProgram(_program);
        GLES30.GlBindVertexArray(0);
        GLES30.GlActiveTexture(GLES30.GlTexture0);
        GLES30.GlEnable(GLES30.GlBlend);
        GLES30.GlBlendFunc(GLES30.GlSrcAlpha, GLES30.GlOneMinusSrcAlpha);
        GLES30.GlDisable(CullFaceCap);
    }

    // a native body's HD-suit states (BodyClips.SuitLegs) keep its hover: whole while jumping, sinking to the floor
    // through the morph and rising from it through the unmorph, so the switch between the two bodies doesn't pop
    static float SuitLift(PlayerEntity p, CampaignRetroBody? nb)
    {
        if (nb == null || nb.Clips.Lift == 0) return 0;
        AnimationInfo a = p.HostBipedModel1.AnimInfo;
        float t = a.FrameCount[0] > 0 ? Math.Clamp((float)a.Frame[0] / a.FrameCount[0], 0, 1) : 1;
        return (PlayerAnimation)a.Index[0] switch
        {
            PlayerAnimation.Morph => nb.Clips.Lift * (1 - t),
            PlayerAnimation.Unmorph => nb.Clips.Lift * t,
            _ => nb.Clips.Lift
        };
    }

    // the camera in or against the local player's own body (the unmorph swing back into the eye): left out, as the
    // campaign suit's body cut (UpdateBodyCut) does for the same GPU reason
    static bool CameraInBody(Scene scene, PlayerEntity p)
    {
        if (CameraSequence.Current != null) return false;
        Vector3 cam = scene.CameraPosition, pos = p.Position;
        float dx = cam.X - pos.X, dz = cam.Z - pos.Z;
        float top = pos.Y + Fixed.ToFloat(p.Values.MaxPickupHeight) + BodyCutAboveTop;
        return MathF.Sqrt(dx * dx + dz * dz) < BodyCutRadius && cam.Y < top && cam.Y > pos.Y - BodyCutBelow;
    }

    void ResetSkinsGl()
    {
        foreach (CampaignSuit s in _skins.Values) s.ResetGl();
        foreach (CampaignRetroBody b in _bodies.Values) b.ResetGl();
        foreach (Task<CampaignRetroBody?> t in _bodyLoads.Values) if (t.IsCompletedSuccessfully) t.Result?.ResetGl();
        foreach (Task<CampaignSuit?> t in _skinLoads.Values) if (t.IsCompletedSuccessfully) t.Result?.ResetGl();
    }
}
