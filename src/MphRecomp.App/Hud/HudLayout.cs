using System;
using System.Collections.Generic;
using MphRecomp.Config;

namespace MphRecomp.App;

// The custom HUD's state between the campaign / match renderer and the HUD editor (owner 2026-11-15, wave 2): the edits
// drawn now (the saved ones, or the editor's working copy while it is open) and, per HUD element, its box as the game
// draws it (Home: screen pixels, Y down). CampaignRenderer.HudLayout.cs fills Homes each frame from the HUD's element
// tags (MphRead Scene.HostHudTag) and applies Edits to the HUD items; HudEditor.cs reads Homes to show and pick the
// parts and writes the profiles (Config/HudProfiles.cs: a master and per hunter, P4).
internal sealed class HudLayout
{
    public const string AllProfile = "all";

    public struct Box
    {
        public float Left, Top, Right, Bottom; // pixels, Y down
        public float CentreX => (Left + Right) / 2;
        public float CentreY => (Top + Bottom) / 2;
        public float Width => Right - Left;
        public float Height => Bottom - Top;
    }

    // the HUD's profiles (Config/HudProfiles.cs: the master "all" + per hunter, PER HUNTER, SAME FOR ALL HUNTERS), the
    // working copy while the editor is open; Edits / Styles / Reticle below are what they make for HunterKey (Resolve)
    public HudProfiles Profiles = new();
    // whose HUD this is (HudProfiles.KeyFor: the hunter played, or the app character on it)
    public string HunterKey = "samus";
    // the main menu's CUSTOMIZE HUD: the hunter picked there (null: the hunter played, CampaignRenderer.HudKeyNow)
    public string? KeyOverride;
    // element id -> the edit drawn now (resolved: the hunter's own, else the master's; plus the editor's helmet / visor)
    public Dictionary<string, LayoutEdit> Edits = new();
    // element id -> its style drawn now (HudStyles; no entry = AUTO)
    public readonly Dictionary<string, string> Styles = new();
    // the helmet + visor parts while the editor is open (their values are settings of their own, HudEditor.SyncScreenParts)
    public readonly Dictionary<string, LayoutEdit> ScreenEdits = new();
    // the editor is open: hidden parts draw faintly, the world behind the HUD is dimmed
    public bool Editing;
    // element id -> where the game draws it, as shipped: the union of its boxes since the screen, hunter or HUD style
    // last changed, so a counter's width or a blinking icon doesn't shift the centre an edit is measured from
    public readonly Dictionary<string, Box> Homes = new();
    // the same in the game's own look, whatever the style (the renderer's), and the boxes of the parts not drawn yet (the
    // editor's spots): what a pair saved before 0.7.0 is placed by (PairCentre)
    public Dictionary<string, Box> MphHomes = new();
    public readonly Dictionary<string, Box> SpotHomes = new();
    // the elements in the order the HUD draws them (the editor's L / R order)
    public readonly List<string> Order = new();
    // the elements drawn in the frame just shown (the editor shows the others as outlines only)
    public readonly HashSet<string> Live = new();
    public int Width, Height;
    // the HUD drawn is the menu editor's ALT FORM view (Scene.HostHudAltShown)
    public bool AltShown;
    // the hunter whose HUD this is (the RETICLE page's preview of the game's reticle)
    public int HunterIndex;
    // bumped on every Resolve (the renderer re-measures its parts when the styles change)
    public int Version;

    // the custom reticle drawn now (resolved; no layers = the game's). The editor's RETICLE page changes the profile's own
    // (HudProfiles.ReticleFor), so set it through the profiles, not here
    public HudReticle Reticle { get; private set; } = new();
    // the IMPERIALIST RETICLE part's (the game's zoom reticle while the Imperialist is held), the same way
    public HudReticle SniperReticle { get; private set; } = new();

    // the reticle of a reticle part ("reticle" or "sniper")
    public HudReticle ReticleOf(string id) => id == "sniper" ? SniperReticle : Reticle;

    public void Load(RecompSettings settings)
    {
        Profiles = HudProfiles.From(settings);
        Resolve();
    }

    // Edits / Styles / Reticle for HunterKey, from the profiles (after any change to them)
    public void Resolve()
    {
        Edits = new Dictionary<string, LayoutEdit>();
        Styles.Clear();
        foreach (string id in Profiles.Ids(HunterKey))
        {
            if (Profiles.Edit(HunterKey, id) is LayoutEdit e && !e.IsDefault) Edits[id] = e;
            string style = Profiles.Style(HunterKey, id);
            // (a PRIME saved before 11-29 on a part that has no PRIME now draws its MPH part, as the editor shows it)
            if (style == HudStyles.Prime && id is not ("radar" or "minimap")) style = HudStyles.Auto;
            // (MESSAGES has no STYLE since 11-29: a COMPACT / MINIMAL saved before draws the game's own)
            if (id == "messages") style = HudStyles.Auto;
            if (style != HudStyles.Auto) Styles[id] = style;
        }
        // (MISSILES is always ours, never the game's look: COMPACT unless MINIMAL is picked)
        Styles["missiles"] = HudStyleArt.Effective("missiles", Style("missiles"));
        foreach ((string id, LayoutEdit e) in ScreenEdits) Edits[id] = e;
        Reticle = Profiles.Reticle(HunterKey);
        SniperReticle = Profiles.Reticle(HunterKey, "sniper");
        Version++;
    }

    // dev test (MPH_DEV_HUDSTYLE=prime|compact|minimal|mph): every part in that style (the master's, not saved)
    public void DevStyleAll(string style)
    {
        if (!HudStyles.Valid(style)) return;
        foreach (string id in Parts)
        {
            if (!HudStyleArt.Styled(id)) continue;
            string s = style == HudStyles.Mph && !HudStyleArt.Drawn(id) ? HudStyles.Auto : style;
            Profiles.SetStyle(AllProfile, id, s == HudStyleArt.Effective(id, HudStyles.Auto) ? HudStyles.Auto : s);
        }
        Resolve();
    }

    public void SetHunter(string key)
    {
        if (key == HunterKey) return;
        HunterKey = key;
        Resolve();
    }

    public string Style(string id) => Styles.TryGetValue(id, out string? s) ? s : HudStyles.Auto;

    // the parts that ship hidden: TIMER (owner 2026-11-29: "did we determine that the match timer never appears in vanilla?
    // if so can this be hidden by default?": the game shows its clock only over the held scoreboard). SHOW turns one on
    // (LayoutEdit.Shown), RESET hides it again
    public static bool ShipsHidden(string id) => id is "timer" or "missiles";

    // MISSILES split off AMMO (owner 2026-11-29: "by default it should be part of ammo like it is normally and then only
    // when ammo is compact or minimal should there be the option to split it ... a check box when editing ammo that says
    // split missile"): AMMO's SPLIT MISSILES box, offered while AMMO is COMPACT or MINIMAL, saves as MISSILES shown; the
    // split counts only while AMMO keeps one of those styles (back on MPH, the missiles are in AMMO again)
    public bool SplitAllowed => HudStyleArt.Effective("ammo", Style("ammo")) is HudStyles.Compact or HudStyles.Minimal;
    public bool MissilesSplit => SplitAllowed && !IsHidden("missiles");

    // hidden now (the edit drawn, or as it ships)
    public bool IsHidden(string id) =>
        Edits.TryGetValue(id, out LayoutEdit? e) ? e.Hidden || ShipsHidden(id) && !e.Shown : ShipsHidden(id);

    // the editor's SAVE (the pause's and the main menu's): the profiles into the settings (the helmet + visor parts are
    // HelmetOpacity / VisorOpacity, already written)
    public void SaveTo(RecompSettings settings) => Profiles.SaveTo(settings);

    public static Dictionary<string, LayoutEdit> Clone(Dictionary<string, LayoutEdit>? edits)
    {
        Dictionary<string, LayoutEdit> copy = new();
        if (edits == null) return copy;
        foreach ((string id, LayoutEdit edit) in edits)
        {
            if (edit != null && !edit.IsDefault) copy[id] = edit.Copy();
        }
        return copy;
    }

    // the element's box as drawn with its edit (the editor's ring and picking; the renderer moves items the same way)
    public Box Drawn(string id)
    {
        Box home = Homes[id];
        if (!Edits.TryGetValue(id, out LayoutEdit? edit)) return home;
        (float cx, float cy) = Centre(id, home, edit);
        float s = edit.Scale;
        return new Box
        {
            Left = cx - home.Width / 2 * s,
            Right = cx + home.Width / 2 * s,
            Top = cy - home.Height / 2 * s,
            Bottom = cy + home.Height / 2 * s,
        };
    }

    // where an element's centre goes: its stored place, else where it ships
    public (float x, float y) Centre(string id, Box home, LayoutEdit edit)
    {
        if (edit.Pair != 0 && Partner(id) is string partner && MphHome(id) is Box own)
        {
            // half of a pair saved as one part before 0.7.0: the old box's place, then this half's in it, at its size
            Box two = own;
            Box other = MphHome(partner) ?? own;
            two = new Box { Left = MathF.Min(own.Left, other.Left), Top = MathF.Min(own.Top, other.Top),
                Right = MathF.Max(own.Right, other.Right), Bottom = MathF.Max(own.Bottom, other.Bottom) };
            string style = HudStyleArt.Effective(id, Style(id));
            float dx, dy;
            if (style == HudStyles.Mph)
            {
                Box at = edit.Pair == 2 ? other : own;
                (dx, dy) = (at.CentreX - two.CentreX, at.CentreY - two.CentreY);
            }
            else
            {
                float u = Height / 192f;
                (float w, float h, float ox, float oy) = HudStyleArt.OldPair(id, style);
                (dx, dy) = (ox * u, oy * u);
                two.Bottom += SlideDs * u; // (as HudStyleBox places it)
                two = HudStyleArt.Place(two, w * u, h * u, Width, Height);
            }
            (float px, float py) = PlacedCentre(id, two, edit);
            return (px + dx * edit.Scale, py + dy * edit.Scale);
        }
        return PlacedCentre(id, home, edit);
    }

    static string? Partner(string id) => id switch
    {
        "bomb" => "boost", "boost" => "bomb", "droneburst" => "dronelaser", "dronelaser" => "droneburst", _ => null
    };

    Box? MphHome(string id) => MphHomes.TryGetValue(id, out Box b) || SpotHomes.TryGetValue(id, out b) ? b : null;

    (float x, float y) PlacedCentre(string id, Box home, LayoutEdit edit)
    {
        // (an alt form part saved before 0.7.0: their box was the whole slide, its middle half the slide under the part's own)
        float half = Slides(id) && !edit.AtRest && HudStyleArt.Effective(id, Style(id)) == HudStyles.Mph ? SlideDs / 2 * Height / 192f : 0;
        if (!edit.Moved || !Movable(id)) return (home.CentreX, home.CentreY + half * (1 - edit.Scale));
        (float x, float y) = LayoutEdit.Place(edit.Anchor, edit.X!.Value, edit.Y!.Value, Width, Height);
        return (x, y - half * edit.Scale);
    }

    // the parts that slide in from below the screen on a morph (PlayerHud UpdateBoostBombs), and how far (DS pixels)
    public static bool Slides(string id) => id is "bomb" or "boost" or "droneburst" or "dronelaser";
    public const float SlideDs = 48;

    // the reticle stays on the aim (the aim view moves it, CampaignLookAhead.cs): it can be sized, faded or hidden only
    // (the IMPERIALIST RETICLE as well)
    public static bool Movable(string id) => !HudProfiles.IsReticle(id) && !Screen(id);

    // the helmet frame and the visor tint (owner 2026-11-23: two parts, the LOOK rows moved in here): full-screen layers,
    // not HUD items, so they only fade or hide; their values stay RecompSettings.HelmetOpacity / VisorOpacity (one place:
    // the readout lock and profile sync keep working), which the editor writes as you change them (HudEditor.SyncScreenParts)
    public const string Helmet = "helmet", Visor = "visor";
    public static bool Screen(string id) => id is Helmet or Visor;
    public static bool Sizable(string id) => !Screen(id);

    // every part of the HUD the editor knows (the settings page's "every part" rows; helmet / visor are settings of their own)
    // (MATCH INFO split, owner 2026-11-29: POINTS, CONTROL POINTS and the other modes' own parts, HudProfiles.MatchParts)
    public static readonly string[] Parts = { "energy", "ammo", "missiles", "reticle", "sniper", "radar", "minimap", "points", "timer",
        "nodes", "capture", "octolith", "primehunter", "messages", "escape", "opponent", "bomb", "boost", "droneburst", "dronelaser", "doubledamage", "cloak",
        "target" };

    public static string Name(string id) => id switch
    {
        "energy" => "ENERGY",
        "ammo" => "AMMO",
        "missiles" => "MISSILES",
        "weapon" => "WEAPON",
        "reticle" => "RETICLE",
        "sniper" => "IMPERIALIST RETICLE",
        "radar" => "RADAR",
        "minimap" => "MINI MAP",
        "points" => "POINTS",
        "timer" => "TIMER",
        "nodes" => "CONTROL POINTS",
        "capture" => "CAPTURE PROGRESS",
        "octolith" => "OCTOLITH",
        "primehunter" => "PRIME HUNTER",
        "messages" => "MESSAGES",
        "escape" => "ESCAPE TIMER",
        "opponent" => "OPPONENT",
        "bomb" => "BOMBS",
        "boost" => "BOOST",
        "droneburst" => "DRONE BLASTER",
        "dronelaser" => "DRONE LASER",
        "doubledamage" => "DOUBLE DAMAGE",
        "cloak" => "CLOAK",
        "target" => "TARGET",
        "helmet" => "HELMET FRAME",
        "visor" => "VISOR TINT",
        _ => id.ToUpperInvariant()
    };
}
