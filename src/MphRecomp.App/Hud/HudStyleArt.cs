using System;
using System.Collections.Generic;
using MphRead.Entities;
using MphRead;
using MphRecomp.Config;
using MphRecomp.Frontend;

namespace MphRecomp.App;

// The HUD editor's part styles (P3, owner 2026-11-15/16: "swap an element for another huds element" and "every element
// that is informative should have a a couple different versions. a smaller one, and then a bare bones minimal one"):
// our own PRIME, COMPACT and MINIMAL versions of the HUD's informative parts, drawn in the hunter's HUD colour with the
// game's HUD font (hudfont, MenuFont) from what the player's HUD shows (MphRead PlayerHostHudState.cs, read only). MPH =
// the game's own items (CampaignRenderer.HudLayout.cs leaves those out while a part has one of these). Sizes are in DS
// pixels (192 = the screen's height) and the part is drawn at the box CampaignRenderer.HudLayout.cs gives it: the
// MPH part's corner (HudStyleArt.Place), then the editor's place / size / opacity. Display only.
internal static class HudStyleArt
{
    // the parts drawn here in PRIME / COMPACT / MINIMAL (the radar and mini map change the game's own items instead)
    public static bool Drawn(string id) => id is "energy" or "ammo" or "missiles" or "points" or "timer" or "nodes" or "capture"
        or "octolith" or "primehunter" or "escape" or "opponent"
        or "target" or "bomb" or "boost" or "doubledamage" or "cloak" or "messages" or "droneburst" or "dronelaser";

    // the parts with a STYLE row in the editor (owner 2026-11-29: "radar doesnt really need any style setting"; and
    // "i think "messages" doesnt need style i think it can be default and just moveable and scaleable and opacity": its
    // COMPACT / MINIMAL art below stays, unused, a saved one draws MPH, HudLayout.Resolve)
    public static bool Styled(string id) => Drawn(id) && id != "messages" || id is "minimap";

    // (owner 2026-11-29: PRIME dropped: "energy can drop the prime and just have mph, compact, and minimal")
    static readonly string[] AllPicks = { HudStyles.Mph, HudStyles.Compact, HudStyles.Minimal };
    static readonly string[] MapPicks = { HudStyles.Prime, HudStyles.Compact, HudStyles.Minimal };
    static readonly string[] SplitPicks = { HudStyles.Compact, HudStyles.Minimal };

    // a part's styles to pick from (the radar and mini map are the Prime HUD's own: no MPH version of them)
    // (MISSILES: split off a COMPACT or MINIMAL AMMO, so those two)
    public static string[] Picks(string id) => id is "radar" or "minimap" ? MapPicks : id == "missiles" ? SplitPicks : AllPicks;

    // the style a part draws in (AUTO = its MPH part; the radar's and mini map's: PRIME)
    // (the radar: always its own; a PRIME saved before 11-29 on a part that has no PRIME now: its MPH part)
    public static string Effective(string id, string style) =>
        id == "radar" ? HudStyles.Prime
        : id == "messages" ? HudStyles.Mph
        : id == "missiles" ? style == HudStyles.Minimal ? HudStyles.Minimal : HudStyles.Compact
        : style == HudStyles.Prime && id != "minimap" ? HudStyles.Mph
        : style != HudStyles.Auto ? style : id == "minimap" ? HudStyles.Prime : HudStyles.Mph;

    // what the parts show this frame (filled once a frame by the renderer)
    public sealed class Frame
    {
        public PlayerEntity.HostHudState State;
        public PlayerEntity.HostHudBar Target, Opponent;
        public readonly List<(string Text, float Alpha, float Y)> Messages = new();
        public float R = 0.5f, G = 1, B = 0.5f; // the hunter's HUD colour
    }

    // a style's size in DS pixels (messages: as wide as the game's, a line each)
    public static (float W, float H) Size(string id, string style, Frame f, float mphWidthDs)
    {
        bool p = style == HudStyles.Prime, c = style == HudStyles.Compact;
        switch (id)
        {
            case "energy": return p ? (92, Tanks(f.State) > 0 ? 21 : 14) : c ? (60, 9) : (22, 8);
            case "ammo": return p ? (48, 14) : c ? (25, 9) : (20, 8); // (COMPACT: as MISSILES', so the two line up)
            case "missiles": return p ? (48, 14) : c ? (25, 9) : (20, 8);
            case "weapon": return p ? (84, 12) : c ? (16, 16) : (26, 8);
            case "points": return p ? (84, 18) : c ? (44, 13) : (36, 8);
            case "timer": return p ? (40, 18) : c ? (30, 13) : (26, 8);
            case "nodes": return c ? (MathF.Max(1, f.State.Nodes) * 8 - 2, 6) : (24, 8);
            case "capture": return c ? (44, 11) : (24, 8);
            case "octolith": return c ? (9, 9) : (5, 5);
            case "primehunter": return c ? (56, 7) : (28, 7);
            case "escape": return p ? (76, 18) : c ? (48, 8) : (40, 8);
            case "opponent":
            case "target": return p ? (100, 15) : c ? (72, 11) : (72, 8);
            case "bomb": return p ? (28, 10) : c ? (20, 7) : (16, 8);
            case "boost": return p ? (10, 10) : c ? (7, 7) : (6, 8);
            case "doubledamage":
            case "cloak": return p ? (76, 14) : c ? (52, 8) : (40, 8);
            case "droneburst":
            case "dronelaser": return p ? (64, 9) : c ? (22, 8) : (14, 8);
            case "messages":
            {
                int lines = style == HudStyles.Minimal ? Math.Min(1, f.Messages.Count) : f.Messages.Count;
                float lh = p ? 12 : c ? 8 : 7;
                return (MathF.Max(mphWidthDs, 64), MathF.Max(1, lines) * lh);
            }
        }
        return (32, 8);
    }

    // a pair saved as one part before 0.7.0 (LayoutEdit.Pair): the old box's size in this style, and this half's centre from
    // the old box's centre (DS pixels)
    public static (float W, float H, float X, float Y) OldPair(string id, string style)
    {
        bool p = style == HudStyles.Prime, c = style == HudStyles.Compact;
        return id switch
        {
            "bomb" => p ? (44, 10, -8, 0) : c ? (30, 7, -5, 0) : (24, 8, -4, 0),
            "boost" => p ? (44, 10, 15, 0) : c ? (30, 7, 10.5f, 0) : (24, 8, 8, 0),
            "droneburst" => p ? (64, 20, 0, -5.5f) : c ? (48, 8, -13, 0) : (40, 8, -13, 0),
            _ => p ? (64, 20, 0, 5.5f) : c ? (48, 8, 13, 0) : (40, 8, 7, 0),
        };
    }

    // where a style's box goes from the game's (MPH) box: the same corner of it, by the screen half it's in (a part in
    // the middle third stays centred), so a bigger or smaller version grows away from the screen's edge
    public static HudLayout.Box Place(HudLayout.Box mph, float w, float h, int screenW, int screenH)
    {
        float cx = mph.CentreX, cy = mph.CentreY;
        float left = cx < screenW / 3f ? mph.Left : cx > screenW * 2 / 3f ? mph.Right - w : cx - w / 2;
        float top = cy < screenH / 2f ? mph.Top : mph.Bottom - h;
        // (on screen, a little in from its edges)
        float m = screenH / 96f;
        left = Math.Clamp(left, m, MathF.Max(m, screenW - m - w));
        top = Math.Clamp(top, m, MathF.Max(m, screenH - m - h));
        return new HudLayout.Box { Left = left, Top = top, Right = left + w, Bottom = top + h };
    }

    // ---- drawing ----

    // one part at (x, y) (its box's top-left, pixels), u pixels per DS pixel (the screen's and the editor's size)
    public static void Emit(UiDrawList list, MenuFont font, string id, string style, Frame f, float x, float y, float u, float alpha, float boxW)
    {
        var d = new Pen(list, font, x, y, u, alpha, f.R, f.G, f.B);
        bool p = style == HudStyles.Prime, c = style == HudStyles.Compact;
        PlayerEntity.HostHudState s = f.State;
        switch (id)
        {
            case "energy": Energy(d, s, p, c); break;
            case "ammo": Ammo(d, s, p, c); break;
            case "missiles": Missiles(d, s, p, c); break;
            case "weapon": Weapon(d, s, p, c); break;
            case "points": Points(d, s, p, c); break;
            case "timer": Timer(d, s, p, c); break;
            case "nodes": Nodes(d, s, c); break;
            case "capture": Capture(d, s, c); break;
            case "octolith": Octolith(d, s, c); break;
            case "primehunter": PrimeHunter(d, s, c); break;
            case "escape": Escape(d, s, p, c); break;
            case "opponent": Bar(d, f.Opponent, p, c, id == "opponent"); break;
            case "target": Bar(d, f.Target, p, c, false); break;
            case "bomb": Bombs(d, s, p, c); break;
            case "boost": Boost(d, s, p, c); break;
            case "doubledamage": Timed(d, s.DoubleDamage, "DOUBLE DAMAGE", "DD", p, c); break;
            case "cloak": Timed(d, s.Cloak, "CLOAK", "CLK", p, c); break;
            case "droneburst": Dial(d, "BURST", s.DroneBurst, p, c); break;
            case "dronelaser": Dial(d, "LASER", s.DroneLaser, p, c); break;
            case "messages": Messages(d, f, style, boxW); break;
        }
    }

    // a DS-pixel pen over the part's box
    readonly struct Pen
    {
        public readonly UiDrawList List;
        public readonly MenuFont Font;
        public readonly float X, Y, U, A, R, G, B;

        public Pen(UiDrawList list, MenuFont font, float x, float y, float u, float a, float r, float g, float b)
        {
            List = list; Font = font; X = x; Y = y; U = u; A = a; R = r; G = g; B = b;
        }

        // a box in DS pixels from the part's top-left
        public void Rect(float x0, float y0, float x1, float y1, float r, float g, float b, float a) =>
            List.Quad(-1, MathF.Round(X + x0 * U), MathF.Round(Y + y0 * U), MathF.Round(X + x1 * U), MathF.Round(Y + y1 * U),
                0, 0, 1, 1, r, g, b, a * A);

        public void Hud(float x0, float y0, float x1, float y1, float a = 1) => Rect(x0, y0, x1, y1, R, G, B, a);

        // text with its top-left (align 0) / right (1) / centre (2) at (x, y), size = the glyph cell's DS height (8 = the
        // game's HUD text)
        public void Text(string text, float x, float y, int align, float size, float r, float g, float b, float a = 1) =>
            Font.EmitCanvas(text, MathF.Round(X + x * U), MathF.Round(Y + y * U), align, size * U / MenuFont.Cell, r, g, b, a * A, List);

        public void HudText(string text, float x, float y, int align, float size, float a = 1) => Text(text, x, y, align, size, R, G, B, a);
        public void White(string text, float x, float y, int align, float size, float a = 1) => Text(text, x, y, align, size, 1, 1, 1, a);
        public void Red(string text, float x, float y, int align, float size) => Text(text, x, y, align, size, 1, 0.32f, 0.26f);

        // a bar: the dim track and the fill (red when low)
        public void Meter(float x0, float y0, float x1, float y1, float frac, bool low)
        {
            frac = Math.Clamp(frac, 0, 1);
            Rect(x0, y0, x1, y1, R * 0.3f, G * 0.3f, B * 0.3f, 0.75f);
            float fx = x0 + (x1 - x0) * frac;
            if (frac > 0)
            {
                if (low) Rect(x0, y0, fx, y1, 1, 0.32f, 0.26f, 1);
                else Rect(x0, y0, fx, y1, R, G, B, 1);
            }
        }

        // a thin outline
        public void Frame(float x0, float y0, float x1, float y1, float a = 0.8f)
        {
            float t = 1 / MathF.Max(1, U) * MathF.Max(1, MathF.Round(U / 3)); // about a third of a DS pixel, at least one pixel
            Hud(x0, y0, x1, y0 + t, a);
            Hud(x0, y1 - t, x1, y1, a);
            Hud(x0, y0, x0 + t, y1, a);
            Hud(x1 - t, y0, x1, y1, a);
        }

        // the same pen, drawing at 40% (SPLIT MISSILES: the part not in hand; owner 2026-12-01 "the one on focus being
        // clear and the one not in focus being dimmer ... doesnt need the line")
        public Pen Dim() => new(List, Font, X, Y, U, A * 0.4f, R, G, B);

        // a dark backing for the part's text to read over the world
        public void Back(float x0, float y0, float x1, float y1, float a = 0.45f) => Rect(x0, y0, x1, y1, 0, 0, 0, a);
    }

    // the numbers drawn each frame, made once (no per-frame strings for them)
    static readonly string[] s_num = new string[1000], s_num2 = new string[100], s_nodes = new string[256], s_pct = new string[101];

    static string Num(int n)
    {
        if (n < 0 || n >= 1000) return n.ToString();
        return s_num[n] ??= n.ToString();
    }

    static string Num2(int n)
    {
        if (n < 0 || n >= 100) return Num(n);
        return s_num2[n] ??= n.ToString("00");
    }

    static int Tanks(in PlayerEntity.HostHudState s) => s.EnergyTank > 0 ? Math.Max(0, (s.HealthMax - 1) / s.EnergyTank) : 0;

    // ENERGY. PRIME: the energy tanks over ENERGY, its number and a long bar (Metroid Prime); COMPACT: the number and a short
    // bar; MINIMAL: the number
    static void Energy(Pen d, in PlayerEntity.HostHudState s, bool p, bool c)
    {
        int health = Math.Max(0, s.Health), max = Math.Max(1, s.HealthMax);
        bool low = health < 25;
        if (p)
        {
            int tanks = Tanks(s); // (a match's 100-199 is one tank, as the game's second bar)
            float y = 0;
            if (tanks > 0)
            {
                int full = s.EnergyTank > 0 ? health / s.EnergyTank : 0;
                for (int t = 0; t < tanks; t++)
                {
                    float x = t * 7;
                    if (t < full) d.Hud(x, 0, x + 5, 5);
                    else { d.Back(x, 0, x + 5, 5, 0.5f); d.Frame(x, 0, x + 5, 5, 0.9f); }
                }
                y = 7;
            }
            int shown = tanks > 0 && s.EnergyTank > 0 ? health % s.EnergyTank : health;
            d.HudText("ENERGY", 0, y + 1, 0, 6);
            string n = Num2(shown);
            if (low) d.Red(n, 92, y - 1, 1, 9);
            else d.White(n, 92, y - 1, 1, 9);
            float frac = tanks > 0 && s.EnergyTank > 0 ? shown / (float)(s.EnergyTank - 1) : health / (float)max;
            d.Meter(0, y + 9, 92, y + 13, frac, low);
            return;
        }
        string num = Num(health);
        if (c)
        {
            if (low) d.Red(num, 0, 0, 0, 8);
            else d.White(num, 0, 0, 0, 8);
            // (one combined bar: all the energy over the max, owner 2026-12-06 "acts like two different bars instead of one
            // combined one, you could have over one hundred health and the bar could look almost empty")
            d.Meter(24, 2.5f, 60, 6.5f, Math.Min(1f, health / (float)max), low);
            return;
        }
        if (low) d.Red(num, 0, 0, 0, 8);
        else d.White(num, 0, 0, 0, 8);
    }

    // AMMO (the weapon's shots left)
    // (WEAPON merged in, owner 2026-11-30: "in compact be indicated with the current compact weapon symbol next to the
    // amount like missile and then take missile out if missile is split": COMPACT = the weapon's bare icon, then its
    // count if it uses ammo; with SPLIT MISSILES the missile is the MISSILES part's, so AMMO shows nothing while it's
    // picked; MINIMAL = the count, or the weapon's short name for one with no ammo, so it's never blank)
    static void Ammo(Pen d, in PlayerEntity.HostHudState s, bool p, bool c)
    {
        if (!p)
        {
            // (with SPLIT MISSILES the state names the beam before the missiles, owner 2026-11-30: PlayerHostHudState; only
            // with none before them, nothing)
            if (PlayerEntity.HostMissilesOwn && s.Weapon == BeamType.Missile) return;
            if (PlayerEntity.HostMissilesOwn && s.MissilesInHand) d = d.Dim(); // (SPLIT MISSILES: not in hand, Pen.Dim)
            string? count = s.AmmoShown ? Num(s.Ammo) : null;
            bool empty = s.AmmoShown && s.Ammo * 4 <= s.AmmoMax;
            if (c)
            {
                IconCount(d, s.Weapon, s.WeaponIconFile, count, empty);
                return;
            }
            string text = count ?? WeaponShort(s.Weapon);
            if (empty) d.Red(text, 0, 0, 0, 8);
            else d.White(text, 0, 0, 0, 8);
            return;
        }
        if (!s.AmmoShown) return;
        bool low = s.Ammo * 4 <= s.AmmoMax;
        string n = Num(s.Ammo);
        if (p)
        {
            d.HudText(s.AmmoType == 1 ? "MISSILE" : "AMMO", 0, 1, 0, 6);
            if (low) d.Red(n, 48, -1, 1, 9);
            else d.White(n, 48, -1, 1, 9);
            d.Meter(0, 9, 48, 13, s.Ammo / (float)s.AmmoMax, low);
            return;
        }
        if (c)
        {
            if (low) d.Red(n, 0, 0, 0, 8);
            else d.White(n, 0, 0, 0, 8);
            d.Meter(20, 2.5f, 40, 6.5f, s.Ammo / (float)s.AmmoMax, low);
            return;
        }
        if (low) d.Red(n, 0, 0, 0, 8);
        else d.White(n, 0, 0, 0, 8);
    }

    // MISSILES (PlayerHud HostMissilesOwn): as AMMO, the missiles' count; COMPACT leads with the missile's bare icon in the
    // hunter's colours, the COMPACT weapon's art (owner 2026-11-29 "missile compact should have the missile icon")
    static void Missiles(Pen d, in PlayerEntity.HostHudState s, bool p, bool c)
    {
        if (!s.MissilesInHand) d = d.Dim(); // (not in hand, Pen.Dim)
        if (c && !p)
        {
            IconCount(d, BeamType.Missile, s.WeaponIconFile, Num(s.Missiles), s.Missiles * 4 <= s.MissilesMax);
            return;
        }
        // (MINIMAL: the count)
        string n = Num(s.Missiles);
        if (s.Missiles * 4 <= s.MissilesMax) d.Red(n, 0, 0, 0, 8);
        else d.White(n, 0, 0, 0, 8);
    }

    // COMPACT MISSILES / AMMO: a weapon's bare icon (owner 2026-11-29 "get rid of the bar and make the number and missile
    // icon closer": the icon's drawn pixels only, the art's empty margin trimmed, as tall as the count), then the count
    // (if any) a pixel after it, no meter
    static void IconCount(Pen d, BeamType w, string? file, string? count, bool low)
    {
        float after = 0;
        if (WeaponIcon(d.List, w, file) is UiTexture icon)
        {
            (float u0, float v0, float u1, float v1) = IconInk(w, file);
            float aw = (u1 - u0) * icon.Width, ah = (v1 - v0) * icon.Height;
            float k = MathF.Min(8f / ah, 9f / aw), iw = aw * k, ih = ah * k;
            float y0 = -1.5f + (8 - ih) / 2; // (level with the digits, drawn from 1.5 above the box top)
            d.List.Quad(icon.Id, MathF.Round(d.X), MathF.Round(d.Y + y0 * d.U), MathF.Round(d.X + iw * d.U),
                MathF.Round(d.Y + (y0 + ih) * d.U), u0, v0, u1, v1, 1, 1, 1, d.A);
            after = iw + 1;
        }
        else if (count == null)
        {
            count = WeaponShort(w); // (no ROM HUD art: its short name)
        }
        if (count == null) return;
        if (low) d.Red(count, after, 0, 0, 8);
        else d.White(count, after, 0, 0, 8);
    }

    // which art a weapon's icon is: the Pirate Blaster and the Hyper Beam their own, the Paralyzer the Power Beam's, the rest
    // their beam's frame (WeaponIcon draws it, IconInk trims it: both must use this)
    static (int Beam, bool Blaster) IconArt(BeamType w)
    {
        bool blaster = w == BeamType.PirateBlaster;
        return (w == BeamType.Paralyzer ? 0 : (int)w, blaster);
    }

    // a weapon icon's drawn pixels as texture fractions (u0, v0, u1, v1), worked out once per icon
    static readonly Dictionary<(int, string), (float, float, float, float)> s_iconInk = new();

    static (float, float, float, float) IconInk(BeamType w, string? file)
    {
        if (s_iconInk.TryGetValue(((int)w, file ?? ""), out (float, float, float, float) ink)) return ink;
        ink = (0, 0, 1, 1);
        try
        {
            // (the same art WeaponIcon draws: before 0.7.0 this built beam (int)w as a vanilla frame, so the Pirate Blaster's
            // box came from another ROM frame and its three bolts drew about a third of the size, AB's report 12-09)
            (int beam, bool blaster) = IconArt(w);
            (int iw, int ih, byte[] px) = WeaponIconArt.Build(beam, blaster, file);
            int x0 = iw, y0 = ih, x1 = -1, y1 = -1;
            for (int y = 0; y < ih; y++)
            {
                for (int x = 0; x < iw; x++)
                {
                    if (px[(y * iw + x) * 4 + 3] == 0) continue;
                    x0 = Math.Min(x0, x); x1 = Math.Max(x1, x); y0 = Math.Min(y0, y); y1 = Math.Max(y1, y);
                }
            }
            if (x1 >= 0) ink = (x0 / (float)iw, y0 / (float)ih, (x1 + 1) / (float)iw, (y1 + 1) / (float)ih);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
        }
        s_iconInk[((int)w, file ?? "")] = ink;
        return ink;
    }

    static string WeaponName(BeamType w) => w switch
    {
        BeamType.PowerBeam => "POWER BEAM",
        BeamType.VoltDriver => "VOLT DRIVER",
        BeamType.Missile => "MISSILE",
        BeamType.Battlehammer => "BATTLEHAMMER",
        BeamType.Imperialist => "IMPERIALIST",
        BeamType.Judicator => "JUDICATOR",
        BeamType.Magmaul => "MAGMAUL",
        BeamType.ShockCoil => "SHOCK COIL",
        BeamType.OmegaCannon => "OMEGA CANNON",
        BeamType.PirateBlaster => "PIRATE BLASTER",
        BeamType.HyperBeam => "HYPER BEAM",
        BeamType.Paralyzer => "PARALYZER",
        _ => "",
    };

    static string WeaponShort(BeamType w) => w switch
    {
        BeamType.PowerBeam => "PWR",
        BeamType.VoltDriver => "VOLT",
        BeamType.Missile => "MSL",
        BeamType.Battlehammer => "HMR",
        BeamType.Imperialist => "IMP",
        BeamType.Judicator => "JUD",
        BeamType.Magmaul => "MAG",
        BeamType.ShockCoil => "SHK",
        BeamType.OmegaCannon => "OMG",
        BeamType.PirateBlaster => "PIR",
        BeamType.HyperBeam => "HYP",
        BeamType.Paralyzer => "PAR",
        _ => "",
    };

    // WEAPON. PRIME: its name over a line, with a marker; COMPACT: the short name in a box; MINIMAL: the short name
    static void Weapon(Pen d, in PlayerEntity.HostHudState s, bool p, bool c)
    {
        if (p)
        {
            string name = WeaponName(s.Weapon);
            if (name.Length == 0) return;
            d.Hud(0, 1, 5, 6);
            d.White(name, 8, 0, 0, 7.5f);
            d.Hud(8, 10, 84, 10.75f, 0.8f);
            return;
        }
        string sh = WeaponShort(s.Weapon);
        if (sh.Length == 0) return;
        // COMPACT: the beam's bare symbol, as the Hunter Hub shows it (owner 2026-11-29; Core WeaponIconArt)
        if (c && WeaponIcon(d.List, s.Weapon, s.WeaponIconFile) is UiTexture icon)
        {
            float k = MathF.Min(16f / icon.Width, 16f / icon.Height), iw = icon.Width * k, ih = icon.Height * k;
            float x0 = (16 - iw) / 2, y0 = (16 - ih) / 2;
            d.List.Quad(icon.Id, MathF.Round(d.X + x0 * d.U), MathF.Round(d.Y + y0 * d.U), MathF.Round(d.X + (x0 + iw) * d.U),
                MathF.Round(d.Y + (y0 + ih) * d.U), 0, 0, 1, 1, 1, 1, 1, d.A);
            return;
        }
        if (c)
        {
            d.Back(0, 0, 40, 11);
            d.Frame(0, 0, 40, 11);
            d.White(sh, 20, 1.5f, 2, 8);
            return;
        }
        d.White(sh, 0, 0, 0, 8);
    }

    static bool s_iconsMissing;

    // a weapon's COMPACT icon and its trim made ahead (CampaignRenderer.HudStyleWarm, before the first spawn and the first
    // pick of each weapon draw them)
    public static void WarmIcon(UiDrawList list, BeamType w, string? file)
    {
        if (WeaponIcon(list, w, file) != null) IconInk(w, file);
    }
    static readonly System.Collections.Generic.Dictionary<(int, bool, string), string> s_iconKeys = new();

    // the weapon's Hunter Hub icon (the Paralyzer: the Power Beam's) in this hunter's colours (file: its
    // hud_weaponicon, as the game's weapon icon), null with no ROM HUD
    static UiTexture AddWeaponIcon(UiDrawList list, string key, int beam, bool blaster, string? file) =>
        list.Textures.GetOrAdd(key, () => WeaponIconArt.Build(beam, blaster, file)); // (apart: its lambda is garbage per call)

    static UiTexture? WeaponIcon(UiDrawList list, BeamType w, string? file)
    {
        (int beam, bool blaster) = IconArt(w);
        if (s_iconsMissing || !blaster && beam != (int)BeamType.HyperBeam && (beam < 0 || beam > 8)) return null;
        try
        {
            // (the key made once per icon: no string per frame)
            if (!s_iconKeys.TryGetValue((beam, blaster, file ?? ""), out string? key))
            {
                key = "hud weapon icon " + (blaster ? "blaster" : beam.ToString()) + " " + file;
                s_iconKeys[(beam, blaster, file ?? "")] = key;
            }
            return list.Textures.TryGet(key, out UiTexture? made) ? made : AddWeaponIcon(list, key, beam, blaster, file);
        }
        catch (Exception ex) when (ex is not OutOfMemoryException)
        {
            s_iconsMissing = true;
            return null;
        }
    }

    // (the text kept until the second changes: no new string each frame)
    static int s_clockAt = -1;
    static string s_clock = "";

    static string Clock(float seconds)
    {
        int t = Math.Max(0, (int)MathF.Ceiling(seconds));
        if (t != s_clockAt)
        {
            s_clockAt = t;
            s_clock = (t / 60) + ":" + (t % 60).ToString("00");
        }
        return s_clock;
    }

    // POINTS: the mode's score (points, lives, octoliths, or time held: the game's own label). COMPACT: the label small
    // over the score; MINIMAL: the score
    static void Points(Pen d, in PlayerEntity.HostHudState s, bool p, bool c)
    {
        if (s.ScoreText.Length == 0) return;
        if (p)
        {
            d.HudText(s.ScoreLabel, 0, 0, 0, 6);
            d.White(s.ScoreText, 0, 8, 0, 9);
            return;
        }
        if (c)
        {
            d.HudText(s.ScoreLabel, 0, 0, 0, 5);
            d.White(s.ScoreText, 0, 6, 0, 7);
            return;
        }
        d.White(s.ScoreText, 0, 0, 0, 8);
    }

    // TIMER: the match's time left (the game's own shows only over the scoreboard; these show in play too, PlayerHud's
    // HostMatchTimeAlways). COMPACT: TIME over the clock; MINIMAL: the clock. Red under 10 seconds, as the game's
    static void Timer(Pen d, in PlayerEntity.HostHudState s, bool p, bool c)
    {
        if (s.MatchTime < 0) return;
        string t = Clock(s.MatchTime);
        bool low = s.MatchTime < 10;
        float w = p ? 40 : c ? 30 : 26;
        if (p || c)
        {
            d.HudText("TIME", w / 2, 0, 2, p ? 6 : 5);
            if (low) d.Red(t, w / 2, p ? 8 : 6, 2, p ? 9 : 7);
            else d.White(t, w / 2, p ? 8 : 6, 2, p ? 9 : 7);
            return;
        }
        if (low) d.Red(t, w / 2, 0, 2, 8);
        else d.White(t, w / 2, 0, 2, 8);
    }

    // CONTROL POINTS (Nodes): COMPACT a square for each (with teams each team's colour, as the game's icons; without, ours
    // in the HUD colour and theirs red; nobody's grey); MINIMAL how many are ours of how many
    static void Nodes(Pen d, in PlayerEntity.HostHudState s, bool c)
    {
        if (s.Nodes <= 0) return;
        if (c)
        {
            for (int i = 0; i < s.Nodes && i < 15; i++)
            {
                int st = (s.NodeStates >> (i * 2)) & 3;
                float x = i * 8;
                if (st != 0 && s.NodeTeams >= 0)
                {
                    ColorRgb t = Metadata.TeamColors[(s.NodeTeams >> (i * 2)) & 3];
                    d.Rect(x, 0, x + 6, 6, t.Red / 31f, t.Green / 31f, t.Blue / 31f, 1);
                }
                else if (st == 2) d.Hud(x, 0, x + 6, 6);
                else if (st == 1) d.Rect(x, 0, x + 6, 6, 1, 0.32f, 0.26f, 1);
                else { d.Back(x, 0, x + 6, 6, 0.5f); d.Frame(x, 0, x + 6, 6, 0.6f); }
            }
            return;
        }
        int held = Math.Clamp(s.NodesHeld, 0, 15), all = Math.Clamp(s.Nodes, 0, 15);
        d.White(s_nodes[held * 16 + all] ??= held + "/" + all, 12, 0, 2, 8);
    }

    // CAPTURE PROGRESS (Nodes: taking a control point). COMPACT: a small label over a bar; MINIMAL: the percent
    static void Capture(Pen d, in PlayerEntity.HostHudState s, bool c)
    {
        if (s.Capture < 0) return;
        if (c)
        {
            d.HudText("CAPTURE", 22, 0, 2, 5);
            d.Meter(0, 7, 44, 10.5f, s.Capture, false);
            return;
        }
        int pct = (int)MathF.Round(Math.Clamp(s.Capture, 0, 1) * 100);
        d.White(s_pct[pct] ??= pct + "%", 12, 0, 2, 8);
    }

    // OCTOLITH (Bounty and Capture: you, or on teams a teammate, carry it; the game blinks its icon): COMPACT a diamond,
    // MINIMAL a dot, faint for a teammate's
    static void Octolith(Pen d, in PlayerEntity.HostHudState s, bool c)
    {
        if (s.Octolith <= 0) return;
        float a = s.Octolith;
        if (c)
        {
            // (a diamond out of rows)
            for (int r = 0; r < 9; r++)
            {
                float half = 4.5f - MathF.Abs(r - 4);
                d.Hud(4.5f - half, r, 4.5f + half, r + 1, a);
            }
            return;
        }
        d.Hud(0, 0, 5, 5, a);
    }

    // PRIME HUNTER (you are): COMPACT the words, MINIMAL PRIME
    static void PrimeHunter(Pen d, in PlayerEntity.HostHudState s, bool c)
    {
        if (!s.PrimeHunter) return;
        if (c) d.HudText("PRIME HUNTER", 0, 0, 0, 7);
        else d.HudText("PRIME", 0, 0, 0, 7);
    }

    // ESCAPE TIMER (the campaign's escape sequences)
    static void Escape(Pen d, in PlayerEntity.HostHudState s, bool p, bool c)
    {
        if (s.EscapeTime < 0) return;
        float t = MathF.Max(0, s.EscapeTime);
        int whole = (int)t, cs = (int)((t - whole) * 100);
        string text = (whole / 60) + ":" + (whole % 60).ToString("00") + (p || !c ? "." + cs.ToString("00") : "");
        bool low = t < 10;
        if (p)
        {
            d.HudText("ESCAPE", 0, 0, 0, 6);
            if (low) d.Red(text, 0, 8, 0, 10);
            else d.White(text, 0, 8, 0, 10);
            return;
        }
        if (low) d.Red(text, 0, 0, 0, 8);
        else d.White(text, 0, 0, 0, 8);
    }

    // OPPONENT / TARGET: a name and a health bar
    static void Bar(Pen d, PlayerEntity.HostHudBar bar, bool p, bool c, bool player)
    {
        if (bar.Max <= 0) return;
        bool low = bar.Current <= bar.Low;
        float frac = bar.Current / (float)bar.Max;
        string name = bar.Name ?? "";
        if (p)
        {
            d.HudText(name, 0, 0, 0, 6);
            d.White(Num(Math.Max(0, bar.Current)), 100, 0, 1, 6);
            d.Meter(0, 8, 100, 12, frac, low);
            d.Hud(0, 13.5f, 100, 14.25f, 0.5f);
            return;
        }
        if (c)
        {
            d.HudText(name, 0, 0, 0, 6);
            d.Meter(0, 7.5f, 72, 10.5f, frac, low);
            return;
        }
        d.HudText(name, 0, 0, 0, 7);
        string n = Num(Math.Max(0, bar.Current));
        if (low) d.Red(n, 72, 0, 1, 7);
        else d.White(n, 72, 0, 1, 7);
    }

    // BOMBS: the three bombs and the boost
    static void Bombs(Pen d, in PlayerEntity.HostHudState s, bool p, bool c)
    {
        if (!s.HasBombs) return;
        if (p || c)
        {
            float size = p ? 8 : 6, gap = p ? 10 : 7;
            for (int i = 0; i < 3; i++)
            {
                float cx = d.X + (i * gap + size / 2) * d.U, cy = d.Y + (size / 2 + (p ? 1 : 0.5f)) * d.U;
                bool on = i < s.Bombs;
                ReticleArt.Disc(d.List, cx, cy, MathF.Round(size * d.U), on ? 0 : MathF.Max(1, MathF.Round(d.U * 0.6f)), 0,
                    d.R, d.G, d.B, d.A * (on ? 1 : 0.6f));
            }
            return;
        }
        d.White(s.Bombs switch { 0 => "B0", 1 => "B1", 2 => "B2", _ => "B3" }, 0, 0, 0, 8);
    }

    // BOOST (Samus): lit while it's ready
    static void Boost(Pen d, in PlayerEntity.HostHudState s, bool p, bool c)
    {
        if (!s.HasBoost) return;
        if (p || c) d.Meter(0, p ? 3 : 2, p ? 10 : 7, p ? 7 : 5, s.BoostReady ? 1 : 0, false);
        else d.Hud(1, 2, 5, 6, s.BoostReady ? 1 : 0.3f);
    }

    // DOUBLE DAMAGE / CLOAK: the time left (30 s full)
    static void Timed(Pen d, float seconds, string name, string shortName, bool p, bool c)
    {
        if (seconds <= 0) return;
        string n = Num((int)MathF.Ceiling(seconds));
        float frac = seconds / 30f;
        if (p)
        {
            d.HudText(name, 0, 0, 0, 6);
            d.White(n, 76, 0, 1, 6);
            d.Meter(0, 8, 76, 12, frac, false);
            return;
        }
        if (c)
        {
            d.HudText(shortName, 0, 0, 0, 8);
            d.Meter(shortName.Length > 2 ? 22 : 16, 2.5f, 52, 5.5f, frac, false);
            return;
        }
        d.HudText(shortName, 0, 0, 0, 8);
        d.White(n, 40, 0, 1, 8);
    }

    // DRONE (the Trooper's Scout Drone): its burst and laser, ready or refilling
    static void Dial(Pen d, string name, float wait, bool p, bool c)
    {
        float ready = wait < 0 ? 0 : wait;
        if (p)
        {
            d.HudText(name, 0, 0, 0, 6);
            d.Meter(28, 1, 64, 5, ready, false);
            return;
        }
        d.HudText(name == "BURST" ? "B" : "L", 0, 0, 0, 8);
        if (c) d.Meter(7, 2.5f, 22, 5.5f, ready, false);
        else d.Hud(8, 2, 13, 7, ready >= 1 ? 1 : 0.25f);
    }

    // MESSAGES: PRIME each line on a dark strip with a HUD-colour edge; COMPACT smaller text; MINIMAL the newest line only
    static void Messages(Pen d, Frame f, string style, float boxW)
    {
        if (f.Messages.Count == 0) return;
        bool p = style == HudStyles.Prime, c = style == HudStyles.Compact;
        int from = style == HudStyles.Minimal ? f.Messages.Count - 1 : 0;
        float lh = p ? 12 : c ? 8 : 7, size = p ? 8 : c ? 6 : 6;
        float y = 0;
        for (int i = from; i < f.Messages.Count; i++)
        {
            (string text, float alpha, _) = f.Messages[i];
            float a = Math.Clamp(alpha, 0, 1);
            float mid = boxW / 2; // (the game centres its messages)
            if (p)
            {
                float tw = d.Font.MeasureCanvas(text, size / MenuFont.Cell);
                float x0 = mid - tw / 2 - 4.5f, x1 = mid + tw / 2 + 4;
                d.Back(x0, y, x1, y + 10.5f, 0.5f * a);
                d.Hud(x0, y, x0 + 1.25f, y + 10.5f, a);
                d.White(text, mid, y + 1.5f, 2, size, a);
            }
            else if (c) d.HudText(text, mid, y, 2, size, a);
            else d.White(text, mid, y, 2, size, a);
            y += lh;
        }
    }
}
