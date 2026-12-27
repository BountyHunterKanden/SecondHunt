using System;
using System.Collections.Generic;
using System.Text.Json;

namespace MphRecomp.Config
{
    // The HUD editor's part styles (P3, owner 2026-11-15/16: "swap an element for another huds element" + "every element
    // that is informative should have a a couple different versions. a smaller one, and then a bare bones minimal one"):
    // MPH = the game's own part, PRIME = our Prime-style version, COMPACT = a smaller one, MINIMAL = the bare bones.
    // AUTO = the part as the HUD setting ships it (MPH; the radar and mini map: PRIME when the Prime HUD shows them).
    public static class HudStyles
    {
        public const string Auto = "auto", Mph = "mph", Prime = "prime", Compact = "compact", Minimal = "minimal";
        // (owner 2026-11-29: "i kind of want to eliminate the prime style": PRIME stays only as the mini map's own look)
        public static readonly string[] Picks = { Mph, Compact, Minimal };

        public static string Name(string style) => style switch
        {
            Mph => "MPH",
            Prime => "PRIME",
            Compact => "COMPACT",
            Minimal => "MINIMAL",
            _ => "AUTO",
        };

        public static bool Valid(string? style) => style is Auto or Mph or Prime or Compact or Minimal;
    }

    // The HUD's profiles (P4, owner 2026-11-16 + 2026-11-23: "an option to have a per hunter profile or one master profile
    // for all hunters and options to keep element static or variable (change per hunter)"; "I also want master options for
    // each so if one player wants all hunters to have a corresponding element look the same, they can"). Laid out like the
    // per-hero settings of the popular hero shooters: "all" is the master every hunter starts from; a hunter's profile holds
    // only what that hunter changed (an entry it doesn't have = the master's). PerHunter off = ONE HUD FOR ALL HUNTERS (the
    // master only, as before P4); on, each part draws from the hunter's profile unless the part is in Shared (SAME FOR ALL
    // HUNTERS: that part is the master's for everyone). The helmet frame and visor tint are settings of their own
    // (RecompSettings.HelmetOpacity / VisorOpacity), the same for every hunter. Saved in RecompSettings HudLayouts /
    // HudStyles / HudReticles (by profile key), HudPerHunter and HudSharedParts.
    public sealed class HudProfiles
    {
        public const string All = "all";
        // every playable hunter, the app's characters too (the Trooper plays on Weavel, Dark Samus and Zero Suit Samus on Samus)
        public static readonly string[] HunterKeys = { "samus", "kanden", "trace", "sylux", "noxus", "spire", "weavel", "trooper", "darksamus", "zerosuit" };

        public static string HunterName(string key) => key switch
        {
            All => "ALL HUNTERS",
            "darksamus" => "DARK SAMUS",
            "zerosuit" => "ZERO SUIT SAMUS",
            _ => key.ToUpperInvariant(),
        };

        // the profile key of a hunter (MphRead's Hunter order: Samus Kanden Trace Sylux Noxus Spire Weavel), or of an app
        // character played on one (Characters.Trooper.Id "trooper", Characters.DarkSamus.Id "darksamus")
        public static string KeyFor(int hunter, string? character)
        {
            if (string.Equals(character, "trooper", StringComparison.OrdinalIgnoreCase)) return "trooper";
            if (string.Equals(character, "darksamus", StringComparison.OrdinalIgnoreCase)) return "darksamus";
            if (string.Equals(character, "zerosuit", StringComparison.OrdinalIgnoreCase)) return "zerosuit";
            return hunter >= 0 && hunter < 7 ? HunterKeys[hunter] : HunterKeys[0];
        }

        // the MphRead hunter a key plays on
        public static int HunterOf(string key) => key switch
        {
            "trooper" => 6,
            "darksamus" or "zerosuit" => 0,
            _ => Math.Clamp(Array.IndexOf(HunterKeys, key), 0, 6),
        };

        public Dictionary<string, Dictionary<string, LayoutEdit>> Layouts { get; private set; } = new();
        public Dictionary<string, Dictionary<string, string>> Styles { get; private set; } = new();
        public Dictionary<string, HudReticle> Reticles { get; private set; } = new();
        // the IMPERIALIST RETICLE part's own reticle (the game's zoom reticle while the Imperialist is held; owner
        // 2026-11-29 "the imp reticle needs to be specifically editable ... in the hud editor"), kept like Reticles
        public Dictionary<string, HudReticle> SniperReticles { get; private set; } = new();
        // the player's reticle LIBRARY (owner 2026-12-12, Config/HudReticle.cs SavedReticle): one list for every hunter and
        // both reticle parts, saved with the editor's SAVE like the rest (so its UNDO and EXIT cover it too)
        public List<SavedReticle> Library { get; private set; } = new();
        public const int MaxLibrary = 32;
        public const string LibraryPrefix = "SAVED ";

        // the two parts that are a reticle of layers: RETICLE and IMPERIALIST RETICLE
        public static bool IsReticle(string? id) => id is "reticle" or "sniper";

        Dictionary<string, HudReticle> ReticleMap(string id) => id == "sniper" ? SniperReticles : Reticles;
        public bool PerHunter { get; set; }
        public HashSet<string> Shared { get; private set; } = new();

        static bool Global(string id) => id is "helmet" or "visor";

        // the profile a part draws from for this hunter ("all" for the master)
        public string Source(string key, string id) =>
            !PerHunter || key == All || Global(id) || Shared.Contains(id) ? All : key;

        public bool IsShared(string id) => Global(id) || Shared.Contains(id);

        public LayoutEdit? Edit(string key, string id)
        {
            string from = Source(key, id);
            if (from != All && Layouts.TryGetValue(from, out var own) && own.TryGetValue(id, out LayoutEdit? e)) return e;
            return Layouts.TryGetValue(All, out var all) && all.TryGetValue(id, out LayoutEdit? m) ? m : null;
        }

        public string Style(string key, string id)
        {
            string from = Source(key, id);
            if (from != All && Styles.TryGetValue(from, out var own) && own.TryGetValue(id, out string? s)) return s;
            return Styles.TryGetValue(All, out var all) && all.TryGetValue(id, out string? m) ? m : HudStyles.Auto;
        }

        public HudReticle Reticle(string key, string id = "reticle")
        {
            string from = Source(key, id);
            Dictionary<string, HudReticle> map = ReticleMap(id);
            if (from != All && map.TryGetValue(from, out HudReticle? own) && own != null) return own;
            return map.TryGetValue(All, out HudReticle? m) && m != null ? m : Empty;
        }

        static readonly HudReticle Empty = new();

        // every part id with an edit or style for this hunter (the master's and its own)
        public IEnumerable<string> Ids(string key)
        {
            var ids = new HashSet<string>();
            foreach (string p in new[] { All, key })
            {
                if (Layouts.TryGetValue(p, out var l)) ids.UnionWith(l.Keys);
                if (Styles.TryGetValue(p, out var s)) ids.UnionWith(s.Keys);
            }
            return ids;
        }

        // ---- writes (the editor) ----

        // the part's edit to change for this hunter: the profile it draws from, made if missing (a hunter's starts as the
        // master's, so a change starts from what's on screen)
        public LayoutEdit EditFor(string key, string id)
        {
            string from = Source(key, id);
            Dictionary<string, LayoutEdit> map = Map(Layouts, from);
            if (!map.TryGetValue(id, out LayoutEdit? e))
            {
                e = from != All && Edit(All, id) is LayoutEdit m ? m.Copy() : new LayoutEdit();
                map[id] = e;
            }
            return e;
        }

        // the master's default edits go (an entry that changes nothing); a hunter keeps an explicit default (it means "as
        // shipped" there, not "the master's")
        public void Tidy(string key, string id)
        {
            string from = Source(key, id);
            if (from == All && Layouts.TryGetValue(All, out var all) && all.TryGetValue(id, out LayoutEdit? e) && e.IsDefault) all.Remove(id);
        }

        public void SetStyle(string key, string id, string style)
        {
            string from = Source(key, id);
            Dictionary<string, string> map = Map(Styles, from);
            if (from == All && style == HudStyles.Auto) map.Remove(id);
            else map[id] = style;
        }

        // RESET: the part as shipped for whoever it draws from
        public void Reset(string key, string id)
        {
            string from = Source(key, id);
            if (from == All)
            {
                if (Layouts.TryGetValue(All, out var l)) l.Remove(id);
                if (Styles.TryGetValue(All, out var s)) s.Remove(id);
                if (IsReticle(id)) ReticleMap(id).Remove(All);
                return;
            }
            Map(Layouts, from)[id] = new LayoutEdit();
            Map(Styles, from)[id] = HudStyles.Auto;
            if (IsReticle(id)) ReticleMap(id)[from] = new HudReticle();
        }

        // the reticle to change for this hunter (its own; a hunter's starts as the master's)
        public HudReticle ReticleFor(string key, string id = "reticle")
        {
            string from = Source(key, id);
            Dictionary<string, HudReticle> map = ReticleMap(id);
            if (map.TryGetValue(from, out HudReticle? own) && own != null) return own;
            HudReticle made = from != All ? Reticle(All, id).Copy() : new HudReticle();
            map[from] = made;
            return made;
        }

        public void SetReticle(string key, HudReticle reticle, string id = "reticle") => ReticleMap(id)[Source(key, id)] = reticle;

        // SAME FOR ALL HUNTERS on a part: on = every hunter draws the master's, which takes this hunter's look (what's on
        // screen stays); off = each hunter's own again (a hunter with none still draws the master's)
        public void SetShared(string key, string id, bool on)
        {
            if (Global(id)) return;
            if (!on)
            {
                Shared.Remove(id);
                return;
            }
            if (Shared.Contains(id)) return;
            if (PerHunter && key != All) CopyToMaster(key, id);
            Shared.Add(id);
        }

        // a part of this hunter's into the master (its edit, style, and for the reticle its layers)
        void CopyToMaster(string key, string id)
        {
            LayoutEdit? e = Edit(key, id);
            string style = Style(key, id);
            HudReticle? r = IsReticle(id) ? Reticle(key, id).Copy() : null;
            if (e != null && !e.IsDefault) Map(Layouts, All)[id] = e.Copy();
            else if (Layouts.TryGetValue(All, out var l)) l.Remove(id);
            if (style != HudStyles.Auto) Map(Styles, All)[id] = style;
            else if (Styles.TryGetValue(All, out var st)) st.Remove(id);
            if (r != null) ReticleMap(id)[All] = r;
        }

        // MAKE EVERY HUNTER LIKE THIS ONE: this hunter's whole HUD becomes the master and the hunters' own changes go
        public void MakeAllLike(string key, IEnumerable<string> parts)
        {
            if (key != All && PerHunter)
            {
                var ids = new HashSet<string>(Ids(key)) { "reticle", "sniper" };
                ids.UnionWith(parts);
                foreach (string id in ids) if (!Global(id)) CopyToMaster(key, id);
            }
            foreach (string p in new List<string>(Layouts.Keys)) if (p != All) Layouts.Remove(p);
            foreach (string p in new List<string>(Styles.Keys)) if (p != All) Styles.Remove(p);
            foreach (string p in new List<string>(Reticles.Keys)) if (p != All) Reticles.Remove(p);
            foreach (string p in new List<string>(SniperReticles.Keys)) if (p != All) SniperReticles.Remove(p);
        }

        // RESET EVERY HUNTER: no edits, styles or reticles anywhere (PER HUNTER and SAME FOR ALL HUNTERS stay as set)
        public void ResetEverything()
        {
            Layouts.Clear();
            Styles.Clear();
            Reticles.Clear();
            SniperReticles.Clear();
        }

        // ---- the reticle library ----

        // the entry this reticle is (-1: none)
        public int LibraryIndexOf(HudReticle r)
        {
            for (int i = 0; i < Library.Count; i++)
            {
                if (Library[i].Reticle.Same(r)) return i;
            }
            return -1;
        }

        // a copy of the reticle into the library under the lowest free "SAVED n"; null when the library is full
        public SavedReticle? AddToLibrary(HudReticle r)
        {
            if (Library.Count >= MaxLibrary) return null;
            var used = new HashSet<int>();
            foreach (SavedReticle e in Library)
            {
                if (e.Name.StartsWith(LibraryPrefix, StringComparison.Ordinal) && int.TryParse(e.Name.AsSpan(LibraryPrefix.Length), out int k)) used.Add(k);
            }
            int n = 1;
            while (used.Contains(n)) n++;
            var saved = new SavedReticle { Name = LibraryPrefix + n, Reticle = r.Copy() };
            Library.Add(saved);
            return saved;
        }

        // whether a hunter has any change of its own (the settings page's hunter list)
        public bool HasOwn(string key) =>
            key != All && ((Layouts.TryGetValue(key, out var l) && l.Count > 0) || (Styles.TryGetValue(key, out var s) && s.Count > 0)
                || Reticles.ContainsKey(key) || SniperReticles.ContainsKey(key));

        static Dictionary<string, T> Map<T>(Dictionary<string, Dictionary<string, T>> maps, string profile)
        {
            if (!maps.TryGetValue(profile, out var map))
            {
                map = new Dictionary<string, T>();
                maps[profile] = map;
            }
            return map;
        }

        // ---- copies and storage ----

        public HudProfiles Copy()
        {
            var c = new HudProfiles { PerHunter = PerHunter, Shared = new HashSet<string>(Shared) };
            foreach ((string p, var map) in Layouts)
            {
                var m = new Dictionary<string, LayoutEdit>();
                foreach ((string id, LayoutEdit e) in map) if (e != null) m[id] = e.Copy();
                c.Layouts[p] = m;
            }
            foreach ((string p, var map) in Styles) c.Styles[p] = new Dictionary<string, string>(map);
            foreach ((string p, HudReticle r) in Reticles) if (r != null) c.Reticles[p] = r.Copy();
            foreach ((string p, HudReticle r) in SniperReticles) if (r != null) c.SniperReticles[p] = r.Copy();
            foreach (SavedReticle e in Library) if (e != null) c.Library.Add(e.Copy());
            return c;
        }

        public static HudProfiles From(RecompSettings s)
        {
            var src = new HudProfiles
            {
                Layouts = s.HudLayouts ?? new(),
                Styles = s.HudStyles ?? new(),
                Reticles = s.HudReticles ?? new(),
                SniperReticles = s.HudSniperReticles ?? new(),
                Library = s.HudReticleLibrary ?? new(),
                PerHunter = s.HudPerHunter,
                Shared = new HashSet<string>(s.HudSharedParts ?? new List<string>()),
            };
            HudProfiles c = src.Copy();
            foreach (var map in c.Styles.Values)
            {
                foreach (string id in new List<string>(map.Keys)) if (!HudStyles.Valid(map[id])) map.Remove(id);
            }
            foreach (HudReticle r in c.Reticles.Values) r.Clamp();
            foreach (HudReticle r in c.SniperReticles.Values) r.Clamp();
            c.Library.RemoveAll(e => e.Reticle == null || e.Reticle.Layers == null);
            if (c.Library.Count > MaxLibrary) c.Library.RemoveRange(MaxLibrary, c.Library.Count - MaxLibrary);
            foreach (SavedReticle e in c.Library)
            {
                e.Name ??= "";
                e.Reticle.Clamp();
            }
            c.SplitMatchInfo();
            c.SplitAltParts(s.DroneDialsSwapped);
            return c;
        }

        // the alt form's parts, split 2026-12-26 (owner: "the blaster and laser should be separate elements"; BOOST off BOMBS
        // so BOMBS is the same part on every hunter): what was saved under "bombs" and "drone" goes to both halves, marked
        // LayoutEdit.Pair so each still draws where it did. SWAP DRONE DIALS (dropped) becomes a mark too; SaveTo turns it off
        static readonly (string Old, string[] Parts)[] AltParts =
        {
            ("bombs", new[] { "bomb", "boost" }), ("drone", new[] { "droneburst", "dronelaser" }),
        };

        void SplitAltParts(bool dialsSwapped)
        {
            foreach ((string old, string[] parts) in AltParts)
            {
                bool swapped = dialsSwapped && old == "drone", used = swapped;
                int pair = swapped ? 2 : 1;
                foreach (var map in Layouts.Values)
                {
                    if (!map.Remove(old, out LayoutEdit? e) || e == null) continue;
                    used = true;
                    foreach (string id in parts)
                    {
                        if (map.ContainsKey(id)) continue;
                        LayoutEdit n = e.Copy();
                        n.Pair = pair;
                        map[id] = n;
                    }
                }
                foreach (var map in Styles.Values)
                {
                    if (!map.Remove(old, out string? st) || st == null) continue;
                    used = true;
                    foreach (string id in parts) map.TryAdd(id, st);
                }
                if (Shared.Remove(old)) Shared.UnionWith(parts);
                if (!used) continue;
                // (a style with no edit has its old place too)
                foreach (string id in parts) Map(Layouts, All).TryAdd(id, new LayoutEdit { Pair = pair });
            }
        }

        // the parts MATCH INFO ("match") split into (owner 2026-11-29: "match info should be split i think it should be changed
        // to points and just control points"; and the clock its own TIMER part)
        public static readonly string[] MatchParts = { "points", "nodes", "capture", "octolith", "primehunter", "timer" };

        // edits saved under "match" before the split, onto its parts: POINTS (the score, what MATCH INFO mostly was) takes
        // its place, size, opacity and hide; the others its size, opacity and hide but not its place (they sit elsewhere
        // on the screen); every part its style (TIMER only a COMPACT / MINIMAL one: those showed the clock, MPH never did);
        // SAME FOR ALL HUNTERS on all of them. A part already saved on its own keeps its own
        void SplitMatchInfo()
        {
            const string old = "match";
            foreach (var map in Layouts.Values)
            {
                if (!map.Remove(old, out LayoutEdit? e) || e == null) continue;
                foreach (string id in MatchParts)
                {
                    if (map.ContainsKey(id)) continue;
                    LayoutEdit n = e.Copy();
                    if (id != "points") { n.X = n.Y = null; n.Anchor = null; }
                    if (!n.IsDefault) map[id] = n;
                }
            }
            foreach (var map in Styles.Values)
            {
                if (!map.Remove(old, out string? st) || st == null) continue;
                foreach (string id in MatchParts)
                {
                    if (map.ContainsKey(id)) continue;
                    if (id == "timer" && st is not (HudStyles.Compact or HudStyles.Minimal)) continue;
                    map[id] = st;
                }
            }
            if (Shared.Remove(old)) Shared.UnionWith(MatchParts);
        }

        // into the settings: the master's no-op entries dropped, and a hunter's entries that are the same as the master's
        // (they'd draw the same) dropped too, so a later master change reaches that hunter
        public void SaveTo(RecompSettings s)
        {
            HudProfiles c = Copy();
            foreach ((string p, var map) in c.Layouts)
            {
                foreach (string id in new List<string>(map.Keys))
                {
                    LayoutEdit e = map[id];
                    if (p == All ? e.IsDefault : Same(e, Master(c.Layouts, id) ?? new LayoutEdit())) map.Remove(id);
                }
            }
            foreach ((string p, var map) in c.Styles)
            {
                foreach (string id in new List<string>(map.Keys))
                {
                    string st = map[id];
                    string master = c.Styles.TryGetValue(All, out var m) && m.TryGetValue(id, out string? ms) ? ms : HudStyles.Auto;
                    if (p == All ? st == HudStyles.Auto : st == master) map.Remove(id);
                }
            }
            foreach (Dictionary<string, HudReticle> map in new[] { c.Reticles, c.SniperReticles })
            {
                foreach (string p in new List<string>(map.Keys))
                {
                    HudReticle r = map[p];
                    HudReticle master = map.TryGetValue(All, out HudReticle? m) && m != null ? m : Empty;
                    if (p == All ? r.IsGame : Json(r) == Json(master)) map.Remove(p);
                }
            }
            RemoveEmpty(c.Layouts);
            RemoveEmpty(c.Styles);
            s.HudLayouts = c.Layouts;
            s.HudStyles = c.Styles;
            s.HudReticles = c.Reticles;
            s.HudSniperReticles = c.SniperReticles;
            s.HudReticleLibrary = c.Library;
            s.HudPerHunter = c.PerHunter;
            var shared = new List<string>(c.Shared);
            shared.Sort(StringComparer.Ordinal);
            s.HudSharedParts = shared;
            s.DroneDialsSwapped = false; // (in the layouts now, SplitAltParts)
        }

        static LayoutEdit? Master(Dictionary<string, Dictionary<string, LayoutEdit>> layouts, string id) =>
            layouts.TryGetValue(All, out var all) && all.TryGetValue(id, out LayoutEdit? e) ? e : null;

        static bool Same(LayoutEdit a, LayoutEdit b) =>
            a.X == b.X && a.Y == b.Y && a.Anchor == b.Anchor && a.Scale == b.Scale && a.Opacity == b.Opacity && a.Hidden == b.Hidden && a.Shown == b.Shown && a.Pair == b.Pair
            && (a.AtRest == b.AtRest || !a.Moved && a.Scale == 1);

        static string Json(HudReticle r) => JsonSerializer.Serialize(r);

        // what SaveTo would write, as text: two profiles with the same print save the same (the HUD editor's unsaved check)
        public string Fingerprint()
        {
            var s = new RecompSettings();
            SaveTo(s);
            return JsonSerializer.Serialize(s.HudLayouts) + JsonSerializer.Serialize(s.HudStyles) + JsonSerializer.Serialize(s.HudReticles) + JsonSerializer.Serialize(s.HudSniperReticles)
                + JsonSerializer.Serialize(s.HudReticleLibrary) + s.HudPerHunter + string.Join(",", s.HudSharedParts ?? new List<string>());
        }

        static void RemoveEmpty<T>(Dictionary<string, Dictionary<string, T>> maps)
        {
            foreach (string p in new List<string>(maps.Keys)) if (maps[p].Count == 0) maps.Remove(p);
        }
    }
}
