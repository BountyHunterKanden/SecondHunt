using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MphRecomp.Frontend
{
    // The license in a profile pack (docs/PROFILE_SYNC.md Phase 1, §4): two devices' licenses merged so nothing counts
    // twice and nothing goes down, however often the same pack goes back and forth.
    //   - Counters (matches, wins, kills, seconds, the per-hunter/weapon/mode/arena/character/skin counts) are kept per
    //     device: ProfileShares holds the other devices' shares as last seen, this device's share is the rest. A merge
    //     keeps each device's larger share and the counters become the sum, so re-importing a pack adds nothing.
    //   - Rank points and the best streaks: the larger. Unlocks, the beaten/100% marks, the notice: either side's.
    //   - The name: the side saved last (SavedAt). The favourites and the hunter of choice are worked out again from
    //     the merged counts. The current streaks, the quit penalty, the cart import's undo record and the last address
    //     stay this device's.
    //   - A pack whose license fails its signature check (hand-edited) gives only its name and unlocks, as an edited
    //     file on load does (ProfileOnly).
    // None of this goes to the server: the online card (OnlineMenus.LicenseJson) is its own list of fields.
    public sealed partial class HunterLicense
    {
        // this install's id in ProfileShares (random, made on the first export or import; not the ban DeviceTag)
        public string ProfileDevice { get; set; } = "";
        // the other devices' counter shares (device id -> counter key -> count)
        public Dictionary<string, Dictionary<string, double>> ProfileShares { get; set; } = new();
        // when this license was last saved (UTC): the name's tie-break
        public DateTime SavedAt { get; set; }

        // RESTORE gives this device another hunter (OnlineMenus.Settings.cs): a license is one hunter's, so this device's is
        // put aside under its hunter's code (and comes back when that hunter is restored here again), and the device goes on
        // with the new hunter's: the one put aside here earlier, or a new one that keeps only this device's name, choices
        // and unlocks. Its rank, records and numbers then come from that hunter's cloud save and online card, never from
        // the hunter that was here before.
        public static string AsideFile(string code) => $"hunter_license.{code}.json";

        // Whose license this is: the hunter's friend code, inside the signature (2026-12-15, owner: "could this allow
        // cheating?"). Before it, a license named nobody: a friend's exported profile with one line of its manifest
        // changed, or a friend's license file copied onto a device, merged or loaded as your own. "" = not named yet (a
        // device that never went online, a file from an older game): Load names it once the device has a hunter. A named
        // license only loads for, and only merges into, its own hunter (Load, ProfilePack.SameHunter).
        public string Hunter { get; set; } = "";

        public static HunterLicense ForHunter(HunterLicense mine, string dir, string oldCode, string newCode, out string log)
        {
            string aside = System.IO.Path.Combine(dir, AsideFile(oldCode));
            System.IO.Directory.CreateDirectory(dir);
            System.IO.File.WriteAllText(aside, mine.SignedJson());
            string back = System.IO.Path.Combine(dir, AsideFile(newCode));
            if (TryReadText(back, out string json) && Check(json) == FileCheck.Signed && JsonSerializer.Deserialize<HunterLicense>(json) is HunterLicense was
                && (was.Hunter == "" || was.Hunter == newCode))
            {
                was.Hunter = newCode;
                log = $"hunter license: hunter {oldCode}'s kept as {AsideFile(oldCode)}; hunter {newCode}'s from this device is back ({was.Matches} matches, {was.RankPoints} points)";
                return was;
            }
            log = $"hunter license: hunter {oldCode}'s kept as {AsideFile(oldCode)} ({mine.Matches} matches, {mine.RankPoints} points); hunter {newCode} starts clean here";
            // (2026-12-14, found in the owner's walk: the device's name, suit choices and unlocks rode along and then
            // merged into the restored hunter everywhere: "Weavel" became "Trace" on both devices. Nothing of the hunter
            // that was here goes on: the name is only what shows until the hunter's own copy or card brings its own)
            return new HunterLicense
            {
                Name = mine.Name, NoticeSeen = mine.NoticeSeen, LastAddress = mine.LastAddress,
                ProfileDevice = mine.ProfileDevice, StartsClean = true, Hunter = newCode,
            };
        }

        // set by ForHunter's clean start: the hunter's own copy (cloud save, a file) gives the name and the choices
        // whatever the save times say; cleared by that merge
        public bool StartsClean { get; set; }

        // nothing played or earned on it (a license ForHunter just started): the hunter's own numbers come in unasked
        [System.Text.Json.Serialization.JsonIgnore] public bool NothingEarned => Matches == 0 && RankPoints == 0 && TotalSeconds == 0;

        // The rank's ledger (2026-12-14): the ranking points as a base plus what matches added (RankUp) and took (RankDown).
        // The two are play counters like the rest (Counters: each device's share is kept and the shares are summed), so
        // two devices' matches both count and a loss on one device stays lost after a sync. Before this the points
        // merged by the larger, and a loss was undone by any device that hadn't seen it. RankBase holds what no match
        // explains (the points a license had before the ledger, an imported DS save's); it merges by the larger.
        // RankPoints = RankBase + RankUp - RankDown always, so the base isn't stored.
        public int RankUp { get; set; }
        public int RankDown { get; set; }
        private int RankBase => RankPoints - RankUp + RankDown;

        // a match's (or a quit penalty's) change to the points
        private void RankEarned(int delta)
        {
            if (delta > 0) RankUp += delta;
            else RankDown -= delta;
        }

        public string EnsureProfileDevice()
        {
            if (string.IsNullOrEmpty(ProfileDevice)) ProfileDevice = Guid.NewGuid().ToString("N")[..16];
            return ProfileDevice;
        }

        // the license as it goes in a pack: signed, without what stays on this device (the last address, the cart
        // import's undo record)
        // hunter: the friend code of the hunter it is packed for (null: as this license names it)
        public string PackJson(string? hunter = null)
        {
            EnsureProfileDevice();
            HunterLicense copy = JsonSerializer.Deserialize<HunterLicense>(JsonSerializer.Serialize(this, Options))!;
            copy.LastAddress = "";
            copy.Imported = null;
            if (!string.IsNullOrEmpty(hunter)) copy.Hunter = hunter;
            return copy.SignedJson();
        }

        // the license without what differs from device to device (whose copy it is, the other devices' shares, when it
        // was saved): two devices in step give the same text. CLOUD SAVE puts after a pull only when this differs.
        public string NeutralJson()
        {
            HunterLicense copy = JsonSerializer.Deserialize<HunterLicense>(JsonSerializer.Serialize(this, Options))!;
            copy.LastAddress = "";
            copy.Imported = null;
            copy.ProfileDevice = "";
            copy.ProfileShares = new();
            copy.SavedAt = default;
            copy.StartsClean = false;
            copy.Hunter = ""; // (one device may have named it before the other)
            copy.TotalSeconds = 0; // (runs on in the menus: see PutJson)
            return JsonSerializer.Serialize(copy, Options);
        }

        // two license files that differ in nothing but the game time (and what follows it: the signature)
        internal static bool SameButTime(string a, string b)
        {
            if (a == b) return true;
            try
            {
                return Timeless(a) == Timeless(b);
            }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException)
            {
                return false;
            }
            static string Timeless(string json)
            {
                JsonObject l = JsonNode.Parse(json)!.AsObject();
                l.Remove("TotalSeconds");
                l.Remove("Signature");
                if (l["ProfileShares"] is JsonObject shares)
                {
                    foreach (var kv in shares) (kv.Value as JsonObject)?.Remove("TotalSeconds");
                }
                return l.ToJsonString();
            }
        }

        // PackJson without the total game time (the license's and each device's share of it), for CLOUD SAVE's "has
        // anything changed since the last put" (ProfilePack.ContentHash). The total runs on every tick in the menus
        // (MultiplayerMenu.TickTime), so with it in, every sync point made a put: three in 25 s on the Odin, 12-14.
        // The time still goes up, inside the next put anything else causes (a match's time comes with its counts).
        public string PutJson()
        {
            JsonObject l = JsonNode.Parse(PackJson())!.AsObject();
            l.Remove("TotalSeconds");
            l.Remove("Hunter"); // (naming the license isn't a change to put)
            l.Remove("Signature"); // (signs the time too)
            if (l["ProfileShares"] is JsonObject shares)
            {
                foreach (var kv in shares) (kv.Value as JsonObject)?.Remove("TotalSeconds");
            }
            return l.ToJsonString();
        }

        public static string? NeutralJson(string? packJson)
        {
            if (packJson == null) return null;
            try
            {
                return JsonSerializer.Deserialize<HunterLicense>(packJson, Options)?.NeutralJson();
            }
            catch (JsonException)
            {
                return null;
            }
        }

        // every counter by a flat key
        public Dictionary<string, double> Counters()
        {
            Dictionary<string, double> c = new()
            {
                ["LocalMatches"] = LocalMatches, ["OnlineMatches"] = OnlineMatches, ["WifiWins"] = WifiWins,
                ["WirelessWins"] = WirelessWins, ["BipedKills"] = BipedKills, ["AltFormKills"] = AltFormKills,
                ["HeadshotKills"] = HeadshotKills, ["Disconnects"] = Disconnects, ["WirelessSeconds"] = WirelessSeconds,
                ["WifiSeconds"] = WifiSeconds, ["TotalSeconds"] = TotalSeconds,
                ["RankUp"] = RankUp, ["RankDown"] = RankDown,
            };
            for (int i = 0; i < HunterMatches.Length; i++) c[$"HunterMatches.{i}"] = HunterMatches[i];
            for (int i = 0; i < WeaponKills.Length; i++) c[$"WeaponKills.{i}"] = WeaponKills[i];
            for (int i = 0; i < ModeMatches.Length; i++) c[$"ModeMatches.{i}"] = ModeMatches[i];
            foreach (var kv in ArenaWins) c[$"ArenaWins.{kv.Key}"] = kv.Value;
            foreach (var kv in ArenaMatches) c[$"ArenaMatches.{kv.Key}"] = kv.Value;
            foreach (var kv in CharacterMatches) c[$"CharacterMatches.{kv.Key}"] = kv.Value;
            foreach (var kv in SkinMatches) c[$"SkinMatches.{kv.Key}"] = kv.Value;
            foreach (string k in c.Where(kv => kv.Value == 0).Select(kv => kv.Key).ToList()) c.Remove(k);
            return c;
        }

        private void SetCounters(Dictionary<string, double> c)
        {
            int I(string k) => (int)Math.Min(int.MaxValue, Math.Round(c.GetValueOrDefault(k)));
            LocalMatches = I("LocalMatches");
            OnlineMatches = I("OnlineMatches");
            WifiWins = I("WifiWins");
            WirelessWins = I("WirelessWins");
            BipedKills = I("BipedKills");
            AltFormKills = I("AltFormKills");
            HeadshotKills = I("HeadshotKills");
            Disconnects = I("Disconnects");
            WirelessSeconds = c.GetValueOrDefault("WirelessSeconds");
            WifiSeconds = c.GetValueOrDefault("WifiSeconds");
            TotalSeconds = c.GetValueOrDefault("TotalSeconds");
            RankUp = I("RankUp");
            RankDown = I("RankDown");
            for (int i = 0; i < HunterMatches.Length; i++) HunterMatches[i] = I($"HunterMatches.{i}");
            for (int i = 0; i < WeaponKills.Length; i++) WeaponKills[i] = I($"WeaponKills.{i}");
            for (int i = 0; i < ModeMatches.Length; i++) ModeMatches[i] = I($"ModeMatches.{i}");
            ArenaWins = Keyed("ArenaWins.").Where(kv => int.TryParse(kv.Key, out _)).ToDictionary(kv => int.Parse(kv.Key), kv => kv.Value);
            ArenaMatches = Keyed("ArenaMatches.").Where(kv => int.TryParse(kv.Key, out _)).ToDictionary(kv => int.Parse(kv.Key), kv => kv.Value);
            CharacterMatches = Keyed("CharacterMatches.").ToDictionary(kv => kv.Key, kv => kv.Value);
            SkinMatches = Keyed("SkinMatches.").ToDictionary(kv => kv.Key, kv => kv.Value);

            IEnumerable<KeyValuePair<string, int>> Keyed(string prefix) => c.Where(kv => kv.Key.StartsWith(prefix, StringComparison.Ordinal) && kv.Value > 0)
                .Select(kv => new KeyValuePair<string, int>(kv.Key[prefix.Length..], I(kv.Key)));
        }

        // this device's own share: what it has less what the other devices are known to have added
        private Dictionary<string, double> OwnShare()
        {
            Dictionary<string, double> own = Counters();
            foreach (var share in ProfileShares.Where(s => s.Key != ProfileDevice).Select(s => s.Value))
            {
                foreach (var kv in share) own[kv.Key] = own.GetValueOrDefault(kv.Key) - kv.Value;
            }
            foreach (string k in own.Keys.ToList())
            {
                if (own[k] <= 0) own.Remove(k);
            }
            return own;
        }

        // Another device's license (a pack's) into this one. signed = its file passed Check. Returns a log line.
        public string MergeProfile(HunterLicense other, bool signed)
        {
            string me = EnsureProfileDevice();
            other.Name = Clean(other.Name);
            if (!signed)
            {
                Arenas |= other.Arenas;
                Hunters |= other.Hunters;
                if (other.SavedAt > SavedAt && other.Name != MultiplayerMenu.DefaultNickname) Name = other.Name;
                return $"profile: merged an unsigned or edited license: name and unlocks only (name {Name})";
            }
            int pointsBefore = RankPoints, matchesBefore = Matches;
            ServerNumbers mineOnline = OnlineNumbers(); // (server 0.13.1: before the counters are summed; HunterLicense.ServerRank.cs)
            List<PendingRank> minePending = (UnsentRank ?? new()).ToList();
            HubNumbers? mineHub = Hub;
            // every device's share: ours, the ones we knew of, the incoming one's and the ones it knew of; each the larger
            Dictionary<string, Dictionary<string, double>> shares = new();
            void Take(string device, Dictionary<string, double> share)
            {
                if (string.IsNullOrEmpty(device)) device = "unknown";
                if (!shares.TryGetValue(device, out var have)) shares[device] = have = new();
                foreach (var kv in share)
                {
                    if (kv.Value > have.GetValueOrDefault(kv.Key)) have[kv.Key] = kv.Value;
                }
            }
            // (before the counters are summed. A license from before the ledger has no gains or losses: its points are its base)
            int rankBase = Math.Max(RankBase, other.RankBase);
            Take(me, OwnShare());
            foreach (var s in ProfileShares) Take(s.Key, s.Value);
            other.ProfileShares ??= new();
            other.HunterMatches = Sized(other.HunterMatches, 7);
            other.WeaponKills = Sized(other.WeaponKills, 9);
            other.ModeMatches = Sized(other.ModeMatches, 7);
            other.ArenaWins ??= new();
            other.ArenaMatches ??= new();
            other.CharacterMatches ??= new();
            other.SkinMatches ??= new();
            Take(other.ProfileDevice, other.OwnShare());
            foreach (var s in other.ProfileShares) Take(s.Key, s.Value);
            Dictionary<string, double> total = new();
            foreach (var kv in shares.Values.SelectMany(s => s))
            {
                total[kv.Key] = total.GetValueOrDefault(kv.Key) + kv.Value;
            }
            SetCounters(total);
            shares.Remove(me);
            ProfileShares = shares;

            // the rank: the larger base, plus every device's gains, less every device's losses (the ledger above)
            RankPoints = Math.Clamp(rankBase + RankUp - RankDown, 0, RankThresholds[4] - 1);
            RankLevel = RankThresholds.Count(t => RankPoints >= t);
            WifiBestWinStreak = Math.Max(WifiBestWinStreak, other.WifiBestWinStreak);
            WifiBestKillStreak = Math.Max(WifiBestKillStreak, other.WifiBestKillStreak);
            WirelessBestWinStreak = Math.Max(WirelessBestWinStreak, other.WirelessBestWinStreak);
            WirelessBestKillStreak = Math.Max(WirelessBestKillStreak, other.WirelessBestKillStreak);
            MergeServerRank(other, mineOnline, minePending, mineHub); // (0.13.6: the newer hub numbers plus both sides' undecided changes, HunterLicense.ServerRank.cs)
            Arenas |= other.Arenas;
            Hunters |= other.Hunters;
            BeatGame |= other.BeatGame;
            Completed |= other.Completed;
            NoticeSeen |= other.NoticeSeen;
            bool theirs = other.SavedAt > SavedAt || StartsClean;
            StartsClean = false;
            if (theirs && other.Name != MultiplayerMenu.DefaultNickname) Name = other.Name;
            // the streaks under way: one current value each, the side saved last (the best streaks merge by max above).
            // Left as each device's own, two devices never held the same license and every pull was answered by a put.
            if (theirs)
            {
                (WifiWinStreak, WifiKillStreak, WirelessWinStreak, WirelessKillStreak) =
                    (other.WifiWinStreak, other.WifiKillStreak, other.WirelessWinStreak, other.WirelessKillStreak);
            }
            foreach (var kv in other.SkinChoice ?? new())
            {
                if (theirs || !SkinChoice.ContainsKey(kv.Key)) SkinChoice[kv.Key] = kv.Value;
            }

            // the favourites from the merged counts (as UndoImport works them out)
            if (HunterMatches.Any(n => n > 0)) FavoriteHunter = TopOwnHunter(); // own counts only: a character's matches aren't its base hunter's
            if (ModeMatches.Any(n => n > 0)) FavoriteMode = Array.IndexOf(ModeMatches, ModeMatches.Max());
            if (WeaponKills.Any(n => n > 0)) FavoriteWeapon = Array.IndexOf(WeaponKills, WeaponKills.Max());
            long Ratio(int room) => ((long)ArenaWins.GetValueOrDefault(room) << 12) / (ArenaMatches.GetValueOrDefault(room) + 1);
            if (ArenaMatches.Count > 0)
            {
                LuckyArena = FirstArenaRoom;
                foreach (int room in ArenaMatches.Keys.Order())
                {
                    if (room is >= FirstArenaRoom and <= LastArenaRoom && Ratio(room) > Ratio(LuckyArena)) LuckyArena = room;
                }
            }
            PickChoice(reset: false);
            ClampChoice();
            return $"profile: merged a license from device {other.ProfileDevice}: rank {RankLevel} ({pointsBefore} -> {RankPoints} pts), "
                + $"matches {matchesBefore} -> {Matches}, name {Name}";

            static int[] Sized(int[]? a, int n) => a?.Length == n ? a : (a ?? Array.Empty<int>()).Concat(new int[n]).Take(n).ToArray();
        }
    }
}
