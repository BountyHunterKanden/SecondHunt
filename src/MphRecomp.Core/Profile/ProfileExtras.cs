using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MphRecomp.Profile
{
    // The player's small files beside recomp_settings.json that ride a profile pack with the settings (2026-12-14,
    // docs/PROFILE_SYNC.md section 16), each as one "File.<name>" key of the pack's settings.json, so CLOUD SAVE's
    // three-way merge (ProfileSettingsKeys.Merge) treats a file as it treats a setting: one this device changed since
    // the last sync stays, the others take the cloud's. The two lists (movies seen, muted players) never shrink
    // through a sync: both sides' entries are kept. A build before this ignores the keys.
    public static class ProfileExtras
    {
        public const string MoviesKey = "File.MoviesSeen", MutesKey = "File.OnlineMutes", RulesKey = "File.ExtraRules",
            OnlineKey = "File.OnlineSettings", HeadToHeadKey = "File.HeadToHead";

        // (key, file, a list both sides add to)
        private static readonly (string Key, string File, bool Union)[] Files =
        {
            (MoviesKey, "movies_seen.json", true),      // Frontend/MovieGallery.cs
            (MutesKey, "online_mutes.json", true),      // Online/PlayerMutes.cs
            (RulesKey, "extra_rules.json", false),      // Multiplayer/ExtraRules.cs
            (OnlineKey, "online_settings.json", false), // Frontend/OnlineMenus.Settings.cs
            // (2026-12-14) the rounds and victories against each friend or rival: both devices' matches count
            (HeadToHeadKey, "online_head_to_head.json", true), // Frontend/OnlineMenus.License.cs
        };

        private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

        // the files' names (CLOUD SAVE's worker watches them: Profile/CloudSync.cs)
        public static IEnumerable<string> FileNames() => Files.Select(f => f.File);

        // the files of this folder as keys of `settings` (ProfileSettingsKeys.Pick)
        public static void AddTo(JsonObject settings, string? dir)
        {
            if (dir == null) return;
            foreach ((string key, string file, bool union) in Files)
            {
                if (Read(Path.Combine(dir, file)) is not JsonObject o) continue;
                settings[key] = union ? Normal(key, o) : o;
            }
        }

        // After a pack's settings are applied. take: the settings.json to take (CLOUD SAVE: the merge's; IMPORT
        // PROFILE: the pack's); incoming: the pack's own settings.json, whose lists are added here whatever the merge
        // said. Returns the log.
        // then: the settings.json of the last sync (CLOUD SAVE's base; null at an import or a first sync): with it the
        // head-to-head counts add up what each side played since, without it the larger count stays.
        public static List<string> Apply(string? take, string? incoming, string? dir, string? then = null)
        {
            List<string> log = new();
            if (dir == null) return log;
            JsonObject? t = Parse(take), i = Parse(incoming), was = Parse(then);
            foreach ((string key, string file, bool union) in Files)
            {
                string path = Path.Combine(dir, file);
                JsonObject? here = Read(path);
                JsonObject? next = null;
                if (union)
                {
                    if (i?[key] is JsonObject theirs)
                    {
                        next = key == HeadToHeadKey ? HeadToHead(here, theirs, was?[key] as JsonObject) : Both(key, here, theirs);
                    }
                }
                else if (t?[key] is JsonObject theirs)
                {
                    next = (JsonObject)theirs.DeepClone();
                }
                if (next == null || (here != null && (union ? Normal(key, here) : here).ToJsonString() == next.ToJsonString())) continue;
                Directory.CreateDirectory(dir);
                string tmp = path + ".tmp";
                File.WriteAllText(tmp, next.ToJsonString(Options));
                ProfilePack.MoveOver(tmp, path);
                log.Add($"profile: {file} {(union ? "added to" : "taken")}");
            }
            return log;
        }

        private static JsonObject? Parse(string? json)
        {
            try
            {
                return json == null ? null : JsonNode.Parse(json) as JsonObject;
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static JsonObject? Read(string path)
        {
            try
            {
                return File.Exists(path) ? JsonNode.Parse(ProfilePack.ReadSharedText(path)) as JsonObject : null; // (shared: the worker reads while the game saves)
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                return null;
            }
        }

        // a list file in one order, so two devices holding the same entries hash the same
        private static JsonObject Normal(string key, JsonObject o) => Both(key, null, o);

        // head to head: friend code -> { Rounds, Victories, Last }. With the last sync's counts (was), each side's rounds
        // since are added; an opponent one side removed since stays removed unless the other played them again. Without
        // (an import, a first sync, Normal's a == null): the larger count of each.
        private static JsonObject HeadToHead(JsonObject? here, JsonObject theirs, JsonObject? was)
        {
            static (int Rounds, int Victories, string Last)? One(JsonObject? o, string code)
            {
                if (o?[code] is not JsonObject e) return null;
                int N(string name) => e[name] is JsonValue v && v.TryGetValue(out int n) ? Math.Clamp(n, 0, 1_000_000) : 0;
                string last = e["Last"] is JsonValue l && l.TryGetValue(out string? s) && s is "victory" or "defeat" or "tie" ? s : "";
                return (N("Rounds"), N("Victories"), last);
            }
            SortedSet<string> codes = new(StringComparer.Ordinal);
            foreach (JsonObject? o in new[] { here, theirs })
            {
                if (o == null) continue;
                foreach (var kv in o)
                {
                    if (kv.Key.Length is > 0 and <= 32 && (codes.Count < 4000 || codes.Contains(kv.Key))) codes.Add(kv.Key);
                }
            }
            JsonObject result = new();
            foreach (string code in codes)
            {
                var h = One(here, code);
                var c = One(theirs, code);
                var w = One(was, code);
                (int Rounds, int Victories, string Last) r;
                if (h == null || c == null)
                {
                    var only = (h ?? c)!.Value;
                    // (the other side had it at the last sync and removed it since, and this side hasn't played them since)
                    if (w != null && only.Rounds <= w.Value.Rounds && only.Victories <= w.Value.Victories) continue;
                    r = only;
                }
                else if (w == null)
                {
                    r = (Math.Max(h.Value.Rounds, c.Value.Rounds), Math.Max(h.Value.Victories, c.Value.Victories),
                        c.Value.Rounds > h.Value.Rounds ? c.Value.Last : h.Value.Last);
                }
                else
                {
                    int hr = Math.Max(0, h.Value.Rounds - w.Value.Rounds), cr = Math.Max(0, c.Value.Rounds - w.Value.Rounds);
                    int hv = Math.Max(0, h.Value.Victories - w.Value.Victories), cv = Math.Max(0, c.Value.Victories - w.Value.Victories);
                    r = (w.Value.Rounds + hr + cr, w.Value.Victories + hv + cv, cr > 0 && hr == 0 ? c.Value.Last : h.Value.Last);
                }
                JsonObject e = new() { ["Rounds"] = r.Rounds, ["Victories"] = r.Victories };
                if (r.Last != "") e["Last"] = r.Last;
                result[code] = e;
            }
            return result;
        }

        private static JsonObject Both(string key, JsonObject? a, JsonObject b)
        {
            if (key == HeadToHeadKey) return HeadToHead(a, b, null);
            JsonObject result = new();
            if (key == MoviesKey)
            {
                SortedSet<int> seen = new();
                foreach (JsonObject? o in new[] { a, b })
                {
                    if (o?["Seen"] is not JsonArray list) continue;
                    foreach (JsonNode? n in list)
                    {
                        if (n is JsonValue v && v.TryGetValue(out int m) && m is >= 0 and < 36) seen.Add(m);
                    }
                }
                result["Seen"] = new JsonArray(seen.Select(m => (JsonNode)JsonValue.Create(m)).ToArray());
                return result;
            }
            // muted players: friend code -> { Chat, Voice }; muted on either side stays muted
            SortedDictionary<string, (bool Chat, bool Voice)> mutes = new(StringComparer.Ordinal);
            foreach (JsonObject? o in new[] { a, b })
            {
                if (o == null) continue;
                foreach (var kv in o)
                {
                    if (kv.Value is not JsonObject e || kv.Key.Length is 0 or > 32 || mutes.Count >= 4000 && !mutes.ContainsKey(kv.Key)) continue;
                    bool chat = Flag(e, "Chat"), voice = Flag(e, "Voice");
                    if (!chat && !voice) continue;
                    mutes.TryGetValue(kv.Key, out var was);
                    mutes[kv.Key] = (was.Chat || chat, was.Voice || voice);
                }
            }
            foreach (var kv in mutes) result[kv.Key] = new JsonObject { ["Chat"] = kv.Value.Chat, ["Voice"] = kv.Value.Voice };
            return result;

            static bool Flag(JsonObject e, string name) => e[name] is JsonValue v && v.TryGetValue(out bool b) && b;
        }
    }
}
