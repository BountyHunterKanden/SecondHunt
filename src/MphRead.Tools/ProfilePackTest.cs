using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.Json;
using MphRecomp.Campaign;
using MphRecomp.Config;
using MphRecomp.Frontend;
using MphRecomp.Online;
using MphRecomp.Profile;

namespace MphRead
{
    // -profilepacktest: the .shprofile file (docs/PROFILE_SYNC.md Phase 1). A pack goes round two devices (temp folders):
    // a blank device takes it all; re-importing doesn't count anything twice; two devices' matches add up; rank never goes
    // down; a tampered license brings only its name and unlocks; device-local settings stay; a save both devices changed
    // is a conflict and the one replaced goes to before_sync; one unchanged here is taken without asking; speedrun splits
    // and the hunters-unlocked marker come along; a file that isn't a pack is refused. Needs the desktop ROM extraction.
    internal static class ProfilePackTest
    {
        public static void Run()
        {
            if (!ToolPaths.UseDesktopExtraction()) return; // (a campaign save's logbook reads the game's scan strings)
            int fails = 0;
            void Check(bool ok, string what)
            {
                Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {what}");
                if (!ok) fails++;
            }
            string root = Path.Combine(Path.GetTempPath(), "profilepacktest-" + Guid.NewGuid().ToString("N")[..8]);
            try
            {
                Device a = new(Path.Combine(root, "a")), b = new(Path.Combine(root, "b"));
                OnlineIdentity one = OnlineIdentity.Create(); // (a, b and c are one hunter's devices)
                one.Save(a.Profile);
                one.Save(b.Profile);
                string pack = Path.Combine(root, "a.shprofile"), back = Path.Combine(root, "b.shprofile");

                var unsorted = ProfileSettingsKeys.Unsorted().ToList();
                Check(unsorted.Count == 0 || Report(unsorted), "every setting is synced or device-local");

                a.License.Name = "SAMUS";
                a.License.RankPoints = 400;
                a.License.RankLevel = 3;
                a.License.OnlineMatches = 50;
                a.License.LocalMatches = 10;
                a.License.BipedKills = 300;
                a.License.HunterMatches[2] = 60;
                a.License.Hunters |= 1 << 3;
                a.License.WifiBestKillStreak = 9;
                a.License.Save(a.Profile);
                a.Settings.MouseSens = 3.25f;
                a.Settings.SfxVolume = 4;
                a.Settings.RenderScale = 50;
                a.Settings.FrameRate = 30;
                var saveA = a.Saves.CreateNew(1);
                saveA.PlaySeconds = 3600;
                a.Saves.Save(1, saveA);
                File.WriteAllText(SpeedrunFile.PathFor(a.SavesDir, 1), "{\"Version\":1}");
                File.WriteAllBytes(a.Saves.UnlockMarkerPath, Array.Empty<byte>());

                ProfileManifest m = ProfilePack.Write(pack, a.License, a.Settings, a.SavesDir, a.Profile, "test");
                Check(m.Slots.Count == 1 && m.HuntersUnlocked && m.RankLevel == 3 && m.Sections.Contains("saves"), "the manifest lists the license, settings, slot 1, the marker");
                using (ZipArchive z = ZipFile.OpenRead(pack))
                {
                    Check(z.GetEntry("license.json") != null && z.GetEntry("saves/campaign1.json") != null && z.GetEntry("saves/speedrun1.json") != null
                        && z.Entries.All(e => !e.FullName.Contains("online_identity")), "the pack holds the files, never online_identity.json");
                }

                // a blank device takes it all
                b.Settings.RenderScale = 75;
                b.Settings.FrameRate = 120;
                ProfileImport p = ProfilePack.Read(pack);
                ProfilePack.Plan(p, b.SavesDir, b.Profile);
                Check(p.Slots.Single().Action == SlotAction.Take, "a slot missing here is taken");
                ProfilePack.Apply(p, b.License, b.Settings, b.SavesDir, b.Profile, b.Hunter);
                Check(b.License.Name == "SAMUS" && b.License.RankLevel == 3 && b.License.RankPoints == 400, "name and rank come over");
                Check(b.License.Matches == 60 && b.License.BipedKills == 300 && b.License.HunterMatches[2] == 60 && b.License.WifiBestKillStreak == 9,
                    "the counters and best streaks come over");
                Check(b.License.HunterOpen((Hunter)3) && b.License.FavoriteHunter == 2, "unlocks and the favourite from the counts");
                Check(Math.Abs(b.Settings.MouseSens - 3.25f) < 0.001f && b.Settings.SfxVolume == 4, "synced settings come over");
                Check(b.Settings.RenderScale == 75 && b.Settings.FrameRate == 120, "device-local settings are untouched");
                Check(File.Exists(Path.Combine(b.SavesDir, "campaign1.json")) && b.Saves.Summarize(1).PlaySeconds == 3600, "the save comes over");
                Check(File.Exists(SpeedrunFile.PathFor(b.SavesDir, 1)) && File.Exists(b.Saves.UnlockMarkerPath), "its splits and the unlock marker come over");

                // the same pack again counts nothing twice
                p = ProfilePack.Read(pack);
                ProfilePack.Plan(p, b.SavesDir, b.Profile);
                Check(p.Slots.Single().Action == SlotAction.Same, "an identical save is left alone");
                ProfilePack.Apply(p, b.License, b.Settings, b.SavesDir, b.Profile, b.Hunter);
                Check(b.License.Matches == 60 && b.License.BipedKills == 300, "re-importing doesn't double-count");

                // both play on: the counts add up, rank is the higher
                b.License.LocalMatches += 5;
                b.License.BipedKills += 20;
                b.License.RankPoints = 300; // (lower than a's)
                b.License.SavedAt = DateTime.UtcNow.AddMinutes(-5);
                a.License.OnlineMatches += 7;
                a.License.SavedAt = DateTime.UtcNow;
                ProfilePack.Write(back, b.License, b.Settings, b.SavesDir, b.Profile, "test");
                p = ProfilePack.Read(back);
                ProfilePack.Plan(p, a.SavesDir, a.Profile);
                ProfilePack.Apply(p, a.License, a.Settings, a.SavesDir, a.Profile, a.Hunter);
                Check(a.License.Matches == 72 && a.License.BipedKills == 320, $"two devices' counts add up ({a.License.Matches} matches, 72 expected)");
                Check(a.License.RankPoints == 400 && a.License.RankLevel == 3, "rank never goes down");
                // and round again: still no double count either way
                p = ProfilePack.Read(back);
                ProfilePack.Apply(p, a.License, null, a.SavesDir, a.Profile, a.Hunter);
                Check(a.License.Matches == 72, "the same pack twice still adds nothing");
                ProfilePack.Write(pack, a.License, a.Settings, a.SavesDir, a.Profile, "test");
                p = ProfilePack.Read(pack);
                ProfilePack.Apply(p, b.License, null, b.SavesDir, b.Profile, b.Hunter);
                Check(b.License.Matches == 72 && b.License.BipedKills == 320, "back the other way, both devices agree");

                // a tampered license: name and unlocks only
                Device c = new(Path.Combine(root, "c"));
                one.Save(c.Profile);
                string tampered = Path.Combine(root, "t.shprofile");
                Rewrite(pack, tampered, "license.json", s => System.Text.RegularExpressions.Regex.Replace(s, "\"RankPoints\":\\s*400", "\"RankPoints\": 850"));
                p = ProfilePack.Read(tampered);
                Check(HunterLicense.Check(p.LicenseJson!) != HunterLicense.FileCheck.Signed, "an edited license fails its check");
                c.License.SavedAt = DateTime.MinValue;
                ProfilePack.Apply(p, c.License, null, c.SavesDir, c.Profile, c.Hunter);
                Check(c.License.RankPoints == 0 && c.License.Matches == 0 && c.License.Name == "SAMUS" && c.License.HunterOpen((Hunter)3),
                    "a tampered license brings its name and unlocks only");

                // a save both devices changed is a conflict; one only the pack changed is taken
                ProfilePack.Write(pack, a.License, a.Settings, a.SavesDir, a.Profile, "test");
                p = ProfilePack.Read(pack);
                ProfilePack.Apply(p, b.License, null, b.SavesDir, b.Profile, b.Hunter); // (in step)
                var fa = a.Saves.Load(1)!;
                fa.PlaySeconds = 7200;
                a.Saves.Save(1, fa);
                ProfilePack.Write(pack, a.License, a.Settings, a.SavesDir, a.Profile, "test");
                p = ProfilePack.Read(pack);
                ProfilePack.Plan(p, b.SavesDir, b.Profile);
                Check(p.Slots.Single().Action == SlotAction.Take, "a save unchanged here since the last sync is taken without asking");
                var fb = b.Saves.Load(1)!;
                fb.PlaySeconds = 5400;
                b.Saves.Save(1, fb);
                ProfilePack.Plan(p, b.SavesDir, b.Profile);
                SlotPlan conflict = p.Slots.Single();
                Check(conflict.Action == SlotAction.Conflict && !conflict.UseIncoming, "a save both devices changed is a conflict (starting at this device's)");
                ProfilePack.Apply(p, null, null, b.SavesDir, b.Profile, b.Hunter);
                Check(b.Saves.Summarize(1).PlaySeconds == 5400, "kept: this device's stays");
                conflict.UseIncoming = true;
                ProfilePack.Apply(p, null, null, b.SavesDir, b.Profile, b.Hunter);
                string before = Path.Combine(b.SavesDir, ProfilePack.BeforeSyncFolder);
                Check(b.Saves.Summarize(1).PlaySeconds == 7200, "taken: the pack's replaces it");
                Check(Directory.Exists(before) && Directory.GetFiles(before, "campaign1_*.json").Length == 1, "the one replaced is kept in before_sync");

                // a license is one hunter's: another hunter's file (or an old one that names nobody) gives saves and settings,
                // never rank, unlocks or numbers
                Check(m.Code == a.Hunter && ProfilePack.Read(pack).Manifest.Code == a.Hunter, "an exported file names its hunter");
                Device x = new(Path.Combine(root, "x")), y = new(Path.Combine(root, "y"));
                OnlineIdentity.Create().Save(x.Profile); // (another hunter; y has never been online)
                foreach (Device other in new[] { x, y })
                {
                    other.License.Name = "OTHER";
                    other.License.RankPoints = 5;
                    other.License.OnlineMatches = 2;
                    other.Settings.SfxVolume = 1;
                    string before0 = other.License.SignedJson();
                    ProfileImport theirs = ProfilePack.Read(pack);
                    ProfilePack.Plan(theirs, other.SavesDir, other.Profile);
                    var lines = ProfilePack.Apply(theirs, other.License, other.Settings, other.SavesDir, other.Profile, other.Hunter);
                    Check(other.License.SignedJson() == before0 && lines.Any(l => l.Contains("license left out")),
                        $"{(other == x ? "another hunter" : "a device with no hunter")}: the file's license changes nothing (rank {other.License.RankPoints}, matches {other.License.Matches})");
                    Check(other.Saves.Summarize(1).Readable && other.Settings.SfxVolume == a.Settings.SfxVolume, "...its saves and settings still come over");
                }
                using (MemoryStream old = new())
                {
                    ProfilePack.WriteTo(old, a.License, a.Settings, a.SavesDir, "test", null);
                    Device z = new(Path.Combine(root, "z"));
                    one.Save(z.Profile);
                    ProfilePack.Apply(ProfilePack.Read(new MemoryStream(old.ToArray())), z.License, null, z.SavesDir, z.Profile, z.Hunter);
                    Check(z.License.Matches == 0 && z.License.RankPoints == 0, "a file that names no hunter (before 2026-12-14) gives no license either");
                }

                // the manifest's code is plain text: a friend's file with that line changed to your own code is still the
                // friend's license (it names its hunter under its signature), and so is a friend's license file copied in
                {
                    Device f = new(Path.Combine(root, "forge"));
                    OnlineIdentity cheat = OnlineIdentity.Create();
                    cheat.Save(f.Profile);
                    f.License.RankPoints = 5;
                    string before1 = f.License.SignedJson();
                    ProfileImport forged = ProfilePack.Read(pack);
                    forged.Manifest.Code = cheat.FriendCode;
                    ProfilePack.Plan(forged, f.SavesDir, f.Profile);
                    var lines = ProfilePack.Apply(forged, f.License, null, f.SavesDir, f.Profile, cheat.FriendCode);
                    Check(!ProfilePack.SameHunter(forged, cheat.FriendCode) && f.License.SignedJson() == before1 && lines.Any(l => l.Contains("license left out")),
                        "a friend's file with its hunter code changed to yours: the license changes nothing");
                    Check(ProfilePack.SameHunter(ProfilePack.Read(pack), a.Hunter), "...and your own file still merges");

                    string d1 = Path.Combine(root, "named"), d2 = Path.Combine(root, "copied");
                    Directory.CreateDirectory(d1);
                    Directory.CreateDirectory(d2);
                    one.Save(d1);
                    HunterLicense plain = JsonSerializer.Deserialize<HunterLicense>(a.License.SignedJson())!;
                    plain.Hunter = "";
                    File.WriteAllText(Path.Combine(d1, HunterLicense.FileName), plain.SignedJson());
                    HunterLicense named = HunterLicense.Load(d1);
                    Check(named.Hunter == one.FriendCode && named.Matches == a.License.Matches
                        && File.ReadAllText(Path.Combine(d1, HunterLicense.FileName)).Contains(one.FriendCode),
                        "a license from before this names its hunter at the first load, and keeps its numbers");
                    cheat.Save(d2);
                    File.WriteAllText(Path.Combine(d2, HunterLicense.FileName), a.License.PackJson(a.Hunter));
                    HunterLicense copied = HunterLicense.Load(d2);
                    Check(copied.NothingEarned && copied.Hunter == cheat.FriendCode && File.Exists(Path.Combine(d2, HunterLicense.AsideFile(a.Hunter!))),
                        $"a friend's license file copied onto a device: not played on (rank {copied.RankPoints}), kept aside under its own hunter");
                    Check(HunterLicense.Load(d2).Hunter == cheat.FriendCode && HunterLicense.Load(d1).Matches == a.License.Matches, "...and both load the same again");
                }

                // RESTORE to another hunter: this device's license is kept aside and never added in; that hunter starts
                // clean here, and gets exactly its own numbers; going back brings the old license back as it was
                Device r = new(Path.Combine(root, "r"));
                r.License.Name = "TRACE";
                r.License.RankPoints = 250;
                r.License.OnlineMatches = 73;
                r.License.BipedKills = 39;
                r.License.Hunters |= 1 << 3;
                string traceJson = r.License.SignedJson();
                HunterLicense weavel = HunterLicense.ForHunter(r.License, r.Profile, "111111111111", a.Hunter!, out _);
                Check(weavel.Matches == 0 && weavel.RankPoints == 0 && weavel.BipedKills == 0 && weavel.NothingEarned && weavel.StartsClean
                    && (weavel.Hunters & (1 << 3)) == 0 && weavel.SkinChoice.Count == 0, "restore to another hunter: the license starts clean (no numbers, unlocks or choices of the hunter that was here)");
                Check(File.ReadAllText(Path.Combine(r.Profile, HunterLicense.AsideFile("111111111111"))) == traceJson, "...and the old hunter's license is kept aside, whole");
                ProfilePack.Apply(ProfilePack.Read(pack), weavel, null, r.SavesDir, null, a.Hunter);
                Check(weavel.Name == a.License.Name && !weavel.StartsClean && !weavel.SignedJson().Contains("NothingEarned"), $"...the hunter's own copy gives its name ({weavel.Name})");
                Check(weavel.Matches == a.License.Matches && weavel.BipedKills == a.License.BipedKills && weavel.RankPoints == a.License.RankPoints,
                    $"...then the hunter's own copy gives exactly its numbers ({weavel.Matches} matches, not {a.License.Matches + 73})");
                HunterLicense traceBack = HunterLicense.ForHunter(weavel, r.Profile, a.Hunter!, "111111111111", out _);
                Check(traceBack.Hunter == "111111111111" && Unnamed(traceBack) == traceJson, "restoring the first hunter again brings its license back as it was");
                static string Unnamed(HunterLicense l) { HunterLicense c = JsonSerializer.Deserialize<HunterLicense>(l.SignedJson())!; c.Hunter = ""; return c.SignedJson(); }
                Check(File.Exists(Path.Combine(r.Profile, HunterLicense.AsideFile(a.Hunter!))), "...with the other one kept aside in turn");

                // RESTORE on a new device (no hunter yet; OnlineMenus.Settings.cs Restore, 2026-12-26): its own numbers stay, but
                // its default name, saved after the hunter's copy, doesn't win over the hunter's own name
                Device fresh = new(Path.Combine(root, "fresh"));
                fresh.License.LocalMatches = 2;
                fresh.License.SavedAt = a.License.SavedAt.AddMinutes(1);
                fresh.License.Hunter = a.Hunter!;
                fresh.License.StartsClean = true;
                ProfilePack.Apply(ProfilePack.Read(pack), fresh.License, null, fresh.SavesDir, null, a.Hunter);
                Check(fresh.License.Name == a.License.Name && !fresh.License.StartsClean, $"restore on a new device: the hunter's own copy gives the name ({fresh.License.Name})");
                Check(fresh.License.Matches == a.License.Matches + 2, $"...and the matches already played there stay ({fresh.License.Matches})");

                // not a pack
                string junk = Path.Combine(root, "junk.shprofile");
                File.WriteAllText(junk, "not a zip");
                Check(Refused(junk), "a file that isn't a zip is refused");
                using (ZipArchive z = ZipFile.Open(Path.Combine(root, "empty.shprofile"), ZipArchiveMode.Create)) z.CreateEntry("hello.txt");
                Check(Refused(Path.Combine(root, "empty.shprofile")), "a zip without a manifest is refused");

                // ---- the small files beside the settings ride with them (ProfileExtras, 2026-12-14) ----
                string xa = Path.Combine(root, "xa"), xb = Path.Combine(root, "xb");
                Directory.CreateDirectory(xa);
                Directory.CreateDirectory(xb);
                File.WriteAllText(Path.Combine(xa, "movies_seen.json"), "{\"Seen\":[3,1]}");
                File.WriteAllText(Path.Combine(xb, "movies_seen.json"), "{\"Seen\":[7,1]}");
                File.WriteAllText(Path.Combine(xa, "online_mutes.json"), "{\"111111111111\":{\"Chat\":true,\"Voice\":false}}");
                File.WriteAllText(Path.Combine(xb, "online_mutes.json"), "{\"111111111111\":{\"Chat\":false,\"Voice\":true},\"222222222222\":{\"Chat\":true,\"Voice\":true}}");
                File.WriteAllText(Path.Combine(xa, "extra_rules.json"), "{\"Pickups\":false,\"Characters\":true,\"Arenas\":true}");
                MphRecomp.Config.RecompSettings xs = new();
                string fromA = ProfileSettingsKeys.Pick(xs, xa), bThen = ProfileSettingsKeys.Pick(xs, xb);
                Check(fromA.Contains(ProfileExtras.MoviesKey) && fromA.Contains(ProfileExtras.RulesKey) && !fromA.Contains(ProfileExtras.OnlineKey),
                    "extras: a pack's settings carry the files that are there, and only those");
                Check(!ProfileSettingsKeys.Pick(xs).Contains("File."), "extras: none without a profile folder");
                // b's first sync with a's copy
                ProfileExtras.Apply(ProfileSettingsKeys.Merge(bThen, null, fromA), fromA, xb);
                string movies = File.ReadAllText(Path.Combine(xb, "movies_seen.json")), mutes = File.ReadAllText(Path.Combine(xb, "online_mutes.json"));
                Check(System.Text.RegularExpressions.Regex.Replace(movies, @"\s", "") == "{\"Seen\":[1,3,7]}", "extras: movies seen on either device are seen on both");
                Check(mutes.Contains("222222222222") && System.Text.RegularExpressions.Regex.Replace(mutes, @"\s", "").Contains("\"111111111111\":{\"Chat\":true,\"Voice\":true}"),
                    "extras: a player muted on either device stays muted, in both ways");
                Check(File.ReadAllText(Path.Combine(xb, "extra_rules.json")).Contains("\"Pickups\": false"), "extras: the extra rules come over");
                Check(ProfileExtras.Apply(ProfileSettingsKeys.Merge(ProfileSettingsKeys.Pick(xs, xb), fromA, fromA), fromA, xb).Count == 0,
                    "extras: the same copy again changes nothing");
                // b changes its rules; a's older copy must not undo that, and a's later change must come
                File.WriteAllText(Path.Combine(xb, "extra_rules.json"), "{\"Pickups\":true,\"Characters\":false,\"Arenas\":true}");
                ProfileExtras.Apply(ProfileSettingsKeys.Merge(ProfileSettingsKeys.Pick(xs, xb), fromA, fromA), fromA, xb);
                Check(File.ReadAllText(Path.Combine(xb, "extra_rules.json")).Contains("\"Characters\":false"), "extras: rules changed on this device since the last sync stay");
                string bPut = ProfileSettingsKeys.Pick(xs, xb);
                ProfileExtras.Apply(ProfileSettingsKeys.Merge(ProfileSettingsKeys.Pick(xs, xa), fromA, bPut), bPut, xa);
                Check(File.ReadAllText(Path.Combine(xa, "extra_rules.json")).Contains("\"Characters\": false"), "extras: ... and reach the other device");
                Check(ProfileSettingsKeys.Pick(xs, xa) == ProfileSettingsKeys.Pick(xs, xb), "extras: both devices end the same");
                MphRecomp.Config.RecompSettings xr = new();
                Check(ProfileSettingsKeys.Apply(xr, bPut).Count == 0, "extras: the settings themselves ignore the file keys");
            }
            finally
            {
                try
                {
                    Directory.Delete(root, true);
                }
                catch (Exception)
                {
                }
            }
            Console.WriteLine(fails == 0 ? "profilepacktest: all passed" : $"profilepacktest: {fails} FAILED");
            Environment.ExitCode = fails == 0 ? 0 : 1;

            static bool Report(System.Collections.Generic.List<string> keys)
            {
                Console.WriteLine("  unsorted: " + string.Join(", ", keys));
                return false;
            }
            static bool Refused(string path)
            {
                try
                {
                    ProfilePack.Read(path);
                    return false;
                }
                catch (InvalidDataException)
                {
                    return true;
                }
            }
            static void Rewrite(string from, string to, string entry, Func<string, string> edit)
            {
                File.Copy(from, to, true);
                using ZipArchive z = ZipFile.Open(to, ZipArchiveMode.Update);
                ZipArchiveEntry e = z.GetEntry(entry)!;
                string text;
                using (StreamReader r = new(e.Open())) text = r.ReadToEnd();
                e.Delete();
                using StreamWriter w = new(z.CreateEntry(entry).Open(), Encoding.UTF8);
                w.Write(edit(text));
            }
        }

        private sealed class Device
        {
            public readonly string Profile, SavesDir;
            public readonly HunterLicense License = new();
            public readonly RecompSettings Settings = new();
            public readonly CampaignSaves Saves;

            public Device(string dir)
            {
                Profile = dir;
                SavesDir = Path.Combine(dir, "saves");
                Directory.CreateDirectory(SavesDir);
                Saves = new CampaignSaves(SavesDir);
            }

            public string? Hunter => OnlineIdentity.Load(Profile)?.FriendCode;
        }
    }
}
