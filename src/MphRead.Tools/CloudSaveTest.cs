using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Tasks;
using MphRecomp.Campaign;
using MphRecomp.Config;
using MphRecomp.Frontend;
using MphRecomp.Online;
using MphRecomp.Profile;

namespace MphRead
{
    // -cloudsavetest [server=ws://...:8790/v1/ws iddir=<folder>]: CLOUD SAVE (docs/PROFILE_SYNC.md Phase 2). Offline: the seal
    // opens only for its identity; the settings merge keeps what this device changed since the last sync and takes the
    // rest; Plan with the cloud's "seen" hashes; the content hash ignores device-local settings; EVERY WRITER of synced
    // data raises CloudSync's signal (a synced file with no writer listed here fails); the rank's ledger; head to head.
    // With server= (a local SecondHuntServer or the TEST hub only): two devices of one player, each with the game's own
    // worker (CloudSync) and merge (CloudMerge) and a stand-in for the menus' frame, both running: a change saved on one
    // is on the other, timed; no put answers a put; a file written with no signal; both changing at once; a campaign
    // file changed on both; one in a game; no connection; off + delete. Needs the desktop ROM extraction. ~1 minute.
    internal static class CloudSaveTest
    {
        public static void Run(string[] args)
        {
            if (!ToolPaths.UseDesktopExtraction()) return;
            string? server = args.FirstOrDefault(a => a.StartsWith("server=", StringComparison.Ordinal))?[7..];
            string? idDir = args.FirstOrDefault(a => a.StartsWith("iddir=", StringComparison.Ordinal))?[6..];
            if (args.Contains("replay") && server != null && idDir != null)
            {
                Replay(new Uri(server), idDir).GetAwaiter().GetResult();
                return;
            }
            if (args.Contains("peek") && server != null && idDir != null)
            {
                Peek(new Uri(server), idDir).GetAwaiter().GetResult();
                return;
            }
            int fails = 0;
            void Check(bool ok, string what)
            {
                Console.WriteLine($"{(ok ? "PASS" : "FAIL")} {what}");
                if (!ok) fails++;
            }
            string root = Path.Combine(Path.GetTempPath(), "cloudsavetest-" + Guid.NewGuid().ToString("N")[..8]);
            try
            {
                Offline(root, Check);
                if (server != null) Online(root, new Uri(server), idDir, Check).GetAwaiter().GetResult();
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
            Console.WriteLine(fails == 0 ? "cloudsavetest: all passed" : $"cloudsavetest: {fails} FAILED");
            Environment.ExitCode = fails == 0 ? 0 : 1;
        }

        private static void Offline(string root, Action<bool, string> Check)
        {
            OnlineIdentity me = OnlineIdentity.Create(), other = OnlineIdentity.Create();
            byte[] plain = Enumerable.Range(0, 5000).Select(i => (byte)i).ToArray();
            byte[] blob = CloudSeal.Seal(me, plain);
            Check(CloudSeal.Open(me, blob)?.SequenceEqual(plain) == true && CloudSeal.Open(other, blob) == null
                && CloudSaveRules.LooksSealed(blob), "the seal opens for its identity only");
            Check(!CloudSeal.Seal(me, plain).SequenceEqual(blob), "each seal has its own nonce");

            // settings merge: here changed MouseSens since the last sync, the cloud changed SfxVolume and MouseSens
            RecompSettings then = new() { MouseSens = 2f, SfxVolume = 3 };
            RecompSettings here = new() { MouseSens = 4f, SfxVolume = 3 };
            RecompSettings cloud = new() { MouseSens = 9f, SfxVolume = 6 };
            string merged = ProfileSettingsKeys.Merge(ProfileSettingsKeys.Pick(here), ProfileSettingsKeys.Pick(then), ProfileSettingsKeys.Pick(cloud));
            RecompSettings result = new() { MouseSens = 4f, SfxVolume = 3 };
            ProfileSettingsKeys.Apply(result, merged);
            Check(Math.Abs(result.MouseSens - 4f) < 0.001f && result.SfxVolume == 6, "merge: this device's change stays, the cloud's other change comes over");
            JsonObject first = (JsonObject)JsonNode.Parse(ProfileSettingsKeys.Merge(ProfileSettingsKeys.Pick(here), null, ProfileSettingsKeys.Pick(cloud)))!;
            Check(first.Count == ((JsonObject)JsonNode.Parse(ProfileSettingsKeys.Pick(cloud))!).Count, "merge: the first sync takes all the cloud's");
            Check(ProfileSettingsKeys.DeviceLocal.Contains(nameof(RecompSettings.CloudSave)) && !first.ContainsKey(nameof(RecompSettings.CloudSave)),
                "CLOUD SAVE itself is device-local, never synced");

            // content hash: changes with a synced setting or a save, not with a device-local one
            Device a = new(Path.Combine(root, "off"));
            string h0 = ProfilePack.ContentHash(a.License, a.Settings, a.SavesDir);
            a.Settings.RenderScale = 33;
            string h1 = ProfilePack.ContentHash(a.License, a.Settings, a.SavesDir);
            a.Settings.SfxVolume = 1;
            string h2 = ProfilePack.ContentHash(a.License, a.Settings, a.SavesDir);
            a.Saves.Save(1, a.Saves.CreateNew(1));
            string h3 = ProfilePack.ContentHash(a.License, a.Settings, a.SavesDir);
            Check(h0 == h1 && h1 != h2 && h2 != h3, "the content hash ignores device-local settings and follows synced ones and saves");

            // the game time runs on in the menus: alone it is nothing to put, and saving it doesn't make this device
            // the one "saved last" (12-14: three puts in 25 s on the Odin with nothing changed)
            a.License.Save(a.Profile);
            DateTime savedAt = a.License.SavedAt;
            string hSaved = ProfilePack.ContentHash(a.License, a.Settings, a.SavesDir), jSaved = a.License.PutJson();
            a.License.TotalSeconds += 30;
            System.Threading.Thread.Sleep(20);
            a.License.Save(a.Profile, timeOnly: true);
            Check(ProfilePack.ContentHash(a.License, a.Settings, a.SavesDir) == hSaved,
                $"the content hash ignores the menus' running game time (differs: {SettingsDiff(jSaved, a.License.PutJson())})");
            Check(a.License.SavedAt == savedAt, "saving the menus' game time doesn't move the license's saved-at");
            a.License.TotalSeconds += 30;
            a.License.Save(a.Profile); // (any other save that finds only the time moved)
            Check(a.License.SavedAt == savedAt && ProfilePack.ContentHash(a.License, a.Settings, a.SavesDir) == hSaved,
                "an ordinary save with only the game time moved doesn't move saved-at or the content hash");
            a.License.HeadshotKills += 1;
            a.License.Save(a.Profile);
            Check(a.License.SavedAt > savedAt, "a save with a real change moves saved-at");
            a.License.HeadshotKills -= 1;
            a.License.Save(a.Profile);
            hSaved = ProfilePack.ContentHash(a.License, a.Settings, a.SavesDir);
            jSaved = a.License.PutJson();
            savedAt = a.License.SavedAt;
            a.License.TotalSeconds += 30;
            a.License.Save(a.Profile, timeOnly: true);
            Check(JsonSerializer.Deserialize<HunterLicense>(a.License.PackJson())!.TotalSeconds == a.License.TotalSeconds,
                "the game time still travels in the pack");
            a.License.HeadshotKills += 1;
            Check(ProfilePack.ContentHash(a.License, a.Settings, a.SavesDir) != hSaved, "the content hash follows a license count");
            a.License.HeadshotKills -= 1;

            // two devices with different streaks under way and game time: after a merge they are the same license
            // to the "nothing to put" check, whichever side merges
            HunterLicense older = new() { Name = "one", WifiKillStreak = 4, WirelessWinStreak = 2, TotalSeconds = 50 };
            older.EnsureProfileDevice();
            older.SavedAt = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
            HunterLicense newer = new() { Name = "two", WifiKillStreak = 1, WirelessWinStreak = 7, TotalSeconds = 20 };
            newer.EnsureProfileDevice();
            newer.SavedAt = new DateTime(2026, 1, 2, 0, 0, 0, DateTimeKind.Utc);
            HunterLicense fromNewer = JsonSerializer.Deserialize<HunterLicense>(newer.PackJson())!;
            HunterLicense fromOlder = JsonSerializer.Deserialize<HunterLicense>(older.PackJson())!;
            older.MergeProfile(fromNewer, true);
            Check(older.WifiKillStreak == 1 && older.WirelessWinStreak == 7 && older.Name == "two", "merge: the streaks under way come from the side saved last");
            Check(older.NeutralJson() == HunterLicense.NeutralJson(newer.PackJson()), "merge: the older side then holds what the newer put (nothing to put back)");
            newer.MergeProfile(fromOlder, true);
            Check(newer.WifiKillStreak == 1 && newer.WirelessWinStreak == 7 && newer.Name == "two", "merge: the side saved last keeps its own streaks");
            older.TotalSeconds += 40; // (menus)
            Check(older.NeutralJson() == HunterLicense.NeutralJson(newer.PackJson()), "merge: game time run since doesn't make them differ");

            // a deleted or copied file changes the content hash
            {
                string hBefore = ProfilePack.ContentHash(a.License, a.Settings, a.SavesDir);
                a.Saves.Copy(1, 3);
                string hCopy = ProfilePack.ContentHash(a.License, a.Settings, a.SavesDir);
                a.Saves.Delete(3);
                string hGone = ProfilePack.ContentHash(a.License, a.Settings, a.SavesDir);
                Check(hCopy != hBefore && hGone != hCopy && hGone == hBefore, "the content hash follows a copied and a deleted file");
            }
            Writers(root, Check);
            Ledger(Check);

            // Plan with the cloud's seen hashes: unchanged here since the sync -> taken; changed both sides -> conflict
            using MemoryStream ms = new();
            Device b = new(Path.Combine(root, "off-b"));
            var f = a.Saves.Load(1)!;
            f.PlaySeconds = 100;
            a.Saves.Save(1, f);
            b.Saves.Save(1, b.Saves.CreateNew(1));
            Dictionary<string, string> seen = ProfilePack.SaveHashes(b.SavesDir);
            ProfilePack.WriteTo(ms, a.License, a.Settings, a.SavesDir, "test", me.FriendCode);
            ProfileImport p = ProfilePack.Read(new MemoryStream(ms.ToArray()));
            ProfilePack.Plan(p, b.SavesDir, seen);
            Check(p.Slots.Single().Action == SlotAction.Take, "plan: a slot unchanged here since the last cloud sync is taken");
            var fb = b.Saves.Load(1)!;
            fb.PlaySeconds = 50;
            b.Saves.Save(1, fb);
            ProfilePack.Plan(p, b.SavesDir, seen);
            Check(p.Slots.Single().Action == SlotAction.Conflict, "plan: a slot changed on both sides is asked");

            // a save deleted on one device: the pack says so (name + the hash it had), a device holding exactly that file
            // deletes it too (into before_sync), one that changed it since keeps it; REPLACED FILES brings it back
            Device c = new(Path.Combine(root, "off-c")), d = new(Path.Combine(root, "off-d")), e = new(Path.Combine(root, "off-e"));
            var fc = c.Saves.CreateNew(2);
            fc.PlaySeconds = 777;
            c.Saves.Save(2, fc);
            string slot2 = Path.Combine(c.SavesDir, "campaign2.json");
            byte[] was = File.ReadAllBytes(slot2);
            Directory.CreateDirectory(d.SavesDir);
            Directory.CreateDirectory(e.SavesDir);
            File.WriteAllBytes(Path.Combine(d.SavesDir, "campaign2.json"), was);
            File.WriteAllBytes(Path.Combine(e.SavesDir, "campaign2.json"), was);
            var fe = e.Saves.Load(2)!;
            fe.PlaySeconds = 999;
            e.Saves.Save(2, fe);
            Dictionary<string, string> gone = new() { ["campaign2.json"] = ProfilePack.Hash(was), ["campaign3.json"] = "00" };
            c.Saves.Delete(2);
            using MemoryStream ms2 = new();
            ProfileManifest m2 = ProfilePack.WriteTo(ms2, c.License, c.Settings, c.SavesDir, "test", me.FriendCode, gone);
            Check(m2.Deleted.Count == 2 && m2.Deleted[0].File == "campaign2.json", "a pack names the saves deleted since the last sync");
            ProfileImport p2 = ProfilePack.Read(new MemoryStream(ms2.ToArray()));
            Check(p2.Manifest.Deleted.Count == 2 && p2.Slots.Count == 0 && !p2.Saves.ContainsKey("campaign2.json"), "the deleted list reads back, and the file isn't in the pack");
            List<string> dl = ProfilePack.ApplyDeleted(p2, d.SavesDir);
            Check(!File.Exists(Path.Combine(d.SavesDir, "campaign2.json")) && dl.Count == 1
                && Directory.GetFiles(Path.Combine(d.SavesDir, ProfilePack.BeforeSyncFolder), "campaign2_*.json").Length == 1,
                "a device with the same file deletes it too, and keeps it in before_sync");
            List<string> el = ProfilePack.ApplyDeleted(p2, e.SavesDir);
            Check(File.Exists(Path.Combine(e.SavesDir, "campaign2.json")) && el.Single().Contains("changed here"), "a device that changed the file since keeps it");
            c.Saves.Save(2, c.Saves.CreateNew(2));
            using MemoryStream ms3 = new();
            Check(ProfilePack.WriteTo(ms3, c.License, c.Settings, c.SavesDir, "test", me.FriendCode, gone).Deleted.Single().File == "campaign3.json",
                "a new file in the slot ends its deleted mark");
            List<ReplacedSave> back = ProfilePack.Replaced(d.SavesDir);
            Check(back.Count == 1 && back[0].Slot == 2, "replaced files: the deleted one is listed");
            ProfilePack.BringBack(d.SavesDir, back[0]);
            Check(File.ReadAllBytes(Path.Combine(d.SavesDir, "campaign2.json")).SequenceEqual(was), "replaced files: bringing it back restores it byte for byte");
            d.Saves.Save(2, d.Saves.CreateNew(2));
            ProfilePack.BringBack(d.SavesDir, ProfilePack.Replaced(d.SavesDir)[0]);
            Check(File.ReadAllBytes(Path.Combine(d.SavesDir, "campaign2.json")).SequenceEqual(was)
                && Directory.GetFiles(Path.Combine(d.SavesDir, ProfilePack.BeforeSyncFolder), "campaign2_*.json").Length == 2,
                "replaced files: the one it replaces is kept too");
            // the file select's DELETE on this device: listed too, first, under the time of the delete (the file's own time
            // is when it was last saved; owner 2026-12-15: "i deleted 3 but its offering file one with yesterdays time")
            File.SetLastWriteTimeUtc(Path.Combine(d.SavesDir, "campaign2.json"), DateTime.UtcNow.AddDays(-3));
            d.Saves.Delete(2);
            List<ReplacedSave> afterDelete = ProfilePack.Replaced(d.SavesDir);
            Check(afterDelete.Count >= 1 && afterDelete[0].Slot == 2 && (DateTime.UtcNow - afterDelete[0].ReplacedUtc).Duration() < TimeSpan.FromMinutes(1)
                && File.ReadAllBytes(afterDelete[0].Path).SequenceEqual(was),
                "replaced files: a file deleted on this device is listed first, under the time of the delete");
            Check(afterDelete.Count(k => k.Slot == 2) == 2, "replaced files: every kept copy is listed, the same content once");
            ProfilePack.BringBack(d.SavesDir, afterDelete[0]);
            Check(File.ReadAllBytes(Path.Combine(d.SavesDir, "campaign2.json")).SequenceEqual(was)
                && ProfilePack.Replaced(d.SavesDir).All(k => !File.ReadAllBytes(k.Path).SequenceEqual(was)),
                "replaced files: the copy that is in place again isn't offered");

            // RESTORE gives this device another hunter: the sync record (rev, settings base, hashes) starts over, so the
            // first sync with that hunter's copy asks and an equal rev isn't "in sync"; the same hunter keeps the record
            Device g = new(Path.Combine(root, "off-g"));
            g.Settings.CloudSave = true;
            me.Save(g.Profile);
            File.WriteAllText(Path.Combine(g.Profile, CloudSync.StateFile), JsonSerializer.Serialize(new CloudSyncState
            {
                Code = me.FriendCode, Rev = 7, PushedHash = "x", SettingsBase = "{}", Hashes = new() { ["campaign1.json"] = "AA" },
            }));
            CloudSync cg = g.Sync(new Uri("ws://127.0.0.1:9/v1/ws"));
            cg.IdentityChanged();
            Check(cg.Rev == 7 && cg.SettingsBase == "{}", "the same hunter: the sync record stays");
            other.Save(g.Profile);
            cg.IdentityChanged();
            Check(cg.Rev == 0 && cg.SettingsBase == null && cg.Hashes.Count == 0, "another hunter (RESTORE): the sync record starts over");
            Check(JsonSerializer.Deserialize<CloudSyncState>(File.ReadAllText(Path.Combine(g.Profile, CloudSync.StateFile)))!.Code == other.FriendCode,
                "cloud_save.json names the hunter it is for");
            // (a put sealed for one hunter never goes up after the device became another: the worker resets the record first)
            cg.Close("test", 0);
            File.WriteAllText(Path.Combine(g.Profile, CloudSync.StateFile), JsonSerializer.Serialize(new CloudSyncState
            {
                Code = other.FriendCode, Rev = 7, PushedHash = "x", SettingsBase = "{}",
            }));
            me.Save(g.Profile);
            CloudSync g2 = g.Sync(new Uri("ws://127.0.0.1:9/v1/ws"));
            Check(WaitFor(() => g2.Rev == 0, 5000) >= 0, "the worker resets the record when the device plays as another hunter");
            // no connection: the row says so, in words
            Check(WaitFor(() => g2.Status().Contains("no connection"), 15000) >= 0, $"status: no connection is named ({g2.Status().Split('\n')[0]})");
            File.Delete(Path.Combine(g.Profile, OnlineIdentity.FileName));
            Check(g2.Status().StartsWith("not saving yet", StringComparison.Ordinal), "status: no online identity yet says why nothing is saved");
            g2.Close("test", 0);
        }

        // ms until it holds (polled every 5 ms), -1 = not within the time
        private static long WaitFor(Func<bool> done, int ms)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (sw.ElapsedMilliseconds < ms)
            {
                if (done()) return sw.ElapsedMilliseconds;
                System.Threading.Thread.Sleep(5);
            }
            return done() ? sw.ElapsedMilliseconds : -1;
        }

        // Every writer of synced data raises the signal from its own save call, and every synced file has a writer here:
        // a new synced file (ProfileExtras, ProfilePack.SyncedSavePaths) with no line below fails this.
        private static void Writers(string root, Action<bool, string> Check)
        {
            string dir = Path.Combine(root, "writers"), saves = Path.Combine(dir, "saves"), settingsPath = Path.Combine(dir, "recomp_settings.json");
            Directory.CreateDirectory(saves);
            List<string> heard = new();
            Action<string> listen = what =>
            {
                lock (heard) heard.Add(what);
            };
            HashSet<string> covered = new(StringComparer.OrdinalIgnoreCase);
            CloudSync.Signal += listen;
            try
            {
                void Writer(string what, Action write, params string[] files)
                {
                    lock (heard) heard.Clear();
                    DateTime before = DateTime.UtcNow.AddSeconds(-2);
                    write();
                    int n;
                    lock (heard) n = heard.Count;
                    bool wrote = files.All(f => File.Exists(f) && File.GetLastWriteTimeUtc(f) >= before);
                    Check(n > 0 && wrote, $"writer: {what} signals a put{(wrote ? "" : " (FILE NOT WRITTEN: " + string.Join(", ", files.Select(Path.GetFileName)) + ")")}");
                    foreach (string f in files) covered.Add(Path.GetFullPath(f));
                }
                void Quiet(string what, Action write)
                {
                    lock (heard) heard.Clear();
                    write();
                    int n;
                    lock (heard) n = heard.Count;
                    Check(n == 0, $"writer: {what} signals nothing");
                }
                RecompSettings settings = new();
                settings.Save(settingsPath);
                Writer("a setting saved", () =>
                {
                    settings.SfxVolume = settings.SfxVolume == 2 ? 3 : 2;
                    settings.Save(settingsPath);
                }, settingsPath);
                Quiet("a settings save that changes nothing", () => settings.Save(settingsPath));
                HunterLicense license = new();
                license.EnsureProfileDevice();
                Writer("the license saved", () =>
                {
                    license.HeadshotKills++;
                    license.Save(dir);
                }, Path.Combine(dir, HunterLicense.FileName));
                Quiet("the license's running game time", () =>
                {
                    license.TotalSeconds += 5;
                    license.Save(dir, timeOnly: true);
                });
                CampaignSaves cs = new(saves);
                for (int slot = 1; slot <= 3; slot++)
                {
                    int s = slot;
                    Writer($"campaign file {s} saved", () => cs.Save(s, cs.CreateNew(s)), Path.Combine(saves, $"campaign{s}.json"));
                    Writer($"speedrun splits {s} saved", () => new SpeedrunFile().Save(SpeedrunFile.PathFor(saves, s)), SpeedrunFile.PathFor(saves, s));
                }
                Writer("a campaign file copied", () => cs.Copy(1, 3), Path.Combine(saves, "campaign3.json"));
                Writer("a campaign file deleted", () => cs.Delete(3));
                Quiet("deleting an empty slot", () => cs.Delete(3));
                Writer("the campaign's hunters unlocked", () =>
                {
                    var f = cs.CreateNew(2);
                    f.Cleared = true;
                    cs.Save(2, f);
                }, cs.UnlockMarkerPath);
                covered.Add(Path.GetFullPath(Path.Combine(saves, ProfilePack.FirstHuntFile))); // (checked above, except in the public source)
                Writer("a movie seen", () => new MovieGallery { ProfileDir = dir }.MarkPlayed("05_test.mods"), Path.Combine(dir, MovieGallery.FileName));
                Writer("a player muted", () =>
                {
                    CloudSync holder = new(dir, saves, settingsPath, () => license, () => settings, () => new Uri("ws://127.0.0.1:9/v1/ws"), "cloudsavetest");
                    PlayerMutes.Load(dir).Set("123412341234", true, false);
                    holder.Close("test", 0);
                }, Path.Combine(dir, PlayerMutes.FileName));
                Writer("the extra rules saved", () => new MphRecomp.Multiplayer.ExtraRules { Pickups = true }.Save(dir), Path.Combine(dir, MphRecomp.Multiplayer.ExtraRules.FileName));
                Writer("the online settings saved", () => new RecompMenus.OnlineSettingsFile { Findable = false }.Save(dir),
                    Path.Combine(dir, RecompMenus.OnlineSettingsFile.FileName));
                Writer("a head-to-head record saved", () => RecompMenus.HeadToHeadStore.Load(dir).Set("123412341234", new RecompMenus.HeadToHead(3, 2, "victory")),
                    Path.Combine(dir, RecompMenus.HeadToHeadStore.FileName));
                // REPLACED FILES > bring back
                string before = Path.Combine(saves, ProfilePack.BeforeSyncFolder);
                Directory.CreateDirectory(before);
                File.Copy(Path.Combine(saves, "campaign1.json"), Path.Combine(before, $"campaign3_{DateTime.UtcNow:yyyyMMdd-HHmmss}.json"));
                List<ReplacedSave> kept = ProfilePack.Replaced(saves);
                if (kept.Count == 1) Writer("a replaced file brought back", () => ProfilePack.BringBack(saves, kept[0]), Path.Combine(saves, "campaign3.json"));
                else Check(false, $"writer: a replaced file brought back (the kept file wasn't listed: {kept.Count})");

                // every synced file has a writer above
                List<string> synced = new() { Path.Combine(dir, HunterLicense.FileName), settingsPath };
                synced.AddRange(ProfileExtras.FileNames().Select(f => Path.Combine(dir, f)));
                synced.AddRange(ProfilePack.SyncedSavePaths(saves));
                List<string> none = synced.Where(f => !covered.Contains(Path.GetFullPath(f))).Select(f => Path.GetFileName(f)!).ToList();
                Check(none.Count == 0, $"every synced file ({synced.Count}) has a writer that signals{(none.Count == 0 ? "" : ": NONE FOR " + string.Join(", ", none))}");
            }
            finally
            {
                CloudSync.Signal -= listen;
            }
        }

        // the rank's ledger and the head-to-head counts: two devices' matches both count, a loss stays lost
        private static void Ledger(Action<bool, string> Check)
        {
            HunterLicense Dev(int points)
            {
                HunterLicense l = new() { RankPoints = points };
                l.EnsureProfileDevice();
                l.SavedAt = DateTime.UtcNow;
                return JsonSerializer.Deserialize<HunterLicense>(l.PackJson())!; // (as loaded: nothing but what a file holds)
            }
            HunterLicense Copy(HunterLicense l) => JsonSerializer.Deserialize<HunterLicense>(l.PackJson())!;
            void Match(HunterLicense l, int delta)
            {
                l.RankPoints += delta; // (what RecordMatch does: the points, and the ledger's side of it)
                if (delta > 0) l.RankUp += delta;
                else l.RankDown -= delta;
                l.SavedAt = DateTime.UtcNow;
            }
            // one license on two devices, in step at 100 points
            HunterLicense a = Dev(100), b = Copy(a);
            b.ProfileDevice = "";
            b.EnsureProfileDevice();
            b.MergeProfile(Copy(a), true);
            a.MergeProfile(Copy(b), true);
            Check(a.RankPoints == 100 && b.RankPoints == 100, $"ledger: two devices in step at 100 ({a.RankPoints}, {b.RankPoints})");
            Match(a, +10);
            Match(b, -8);
            HunterLicense fromA = Copy(a), fromB = Copy(b);
            b.MergeProfile(fromA, true);
            a.MergeProfile(fromB, true);
            Check(a.RankPoints == 102 && b.RankPoints == 102, $"ledger: a win on one device and a loss on the other both count (102: {a.RankPoints}, {b.RankPoints})");
            Check(a.NeutralJson() == b.NeutralJson(), "ledger: both devices then hold the same license (nothing to put back)");
            Match(b, -30);
            a.MergeProfile(Copy(b), true);
            Check(a.RankPoints == 72, $"ledger: a loss on one device is a loss on the other after the sync, not undone by the larger number ({a.RankPoints})");
            b.MergeProfile(Copy(a), true);
            b.MergeProfile(Copy(a), true);
            a.MergeProfile(Copy(b), true);
            Check(a.RankPoints == 72 && b.RankPoints == 72, $"ledger: merging again changes nothing ({a.RankPoints}, {b.RankPoints})");
            // a license from before the ledger (no RankBase): its points are its base
            HunterLicense old = new() { RankPoints = 150 };
            old.EnsureProfileDevice();
            var oldJson = System.Text.Json.Nodes.JsonNode.Parse(old.PackJson())!.AsObject();
            oldJson.Remove("RankUp");
            oldJson.Remove("RankDown");
            HunterLicense fresh = Dev(0);
            fresh.MergeProfile(JsonSerializer.Deserialize<HunterLicense>(oldJson.ToJsonString())!, true);
            Check(fresh.RankPoints == 150, $"ledger: a license from before the ledger brings its points ({fresh.RankPoints})");

            // head to head: both devices' rounds since the last sync add up; without a last sync the larger stays
            string dir = Path.Combine(Path.GetTempPath(), "cloudsavetest-h2h-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(dir);
            try
            {
                string H(params (string Code, int Rounds, int Victories, string Last)[] rows)
                {
                    var o = new System.Text.Json.Nodes.JsonObject();
                    foreach (var r in rows) o[r.Code] = new System.Text.Json.Nodes.JsonObject { ["Rounds"] = r.Rounds, ["Victories"] = r.Victories, ["Last"] = r.Last };
                    return new System.Text.Json.Nodes.JsonObject { [ProfileExtras.HeadToHeadKey] = o }.ToJsonString();
                }
                string file = Path.Combine(dir, RecompMenus.HeadToHeadStore.FileName);
                RecompMenus.HeadToHeadStore.Load(dir).Set("111", new RecompMenus.HeadToHead(7, 4, "defeat")); // here: 2 more rounds, 1 more win
                string then = H(("111", 5, 3, "victory"), ("222", 2, 0, "defeat"));
                string cloud = H(("111", 6, 3, "defeat"), ("333", 1, 1, "victory")); // there: 1 more round; 222 removed; 333 new
                ProfileExtras.Apply(cloud, cloud, dir, then);
                var got = RecompMenus.HeadToHeadStore.Load(dir);
                Check(got.Get("111") is { Rounds: 8, Victories: 4 } && got.Get("333") is { Rounds: 1 } && got.Get("222") == null,
                    $"head to head: both devices' rounds since the last sync add up ({got.Get("111")}, 333 {got.Get("333")}, 222 {got.Get("222")})");
                File.Delete(file);
                RecompMenus.HeadToHeadStore.Load(dir).Set("111", new RecompMenus.HeadToHead(7, 4, "defeat"));
                ProfileExtras.Apply(cloud, cloud, dir);
                got = RecompMenus.HeadToHeadStore.Load(dir);
                Check(got.Get("111") is { Rounds: 7, Victories: 4 } && got.Get("333") != null, $"head to head: with no last sync the larger count stays ({got.Get("111")})");
            }
            finally
            {
                Directory.Delete(dir, true);
            }
        }

        // One of the player's devices: its own folder, the game's worker and merge, and a stand-in for the menus' frame
        // (RecompMenus.TickCloud) on its own thread at 60 a second. Gate: the "menu thread"; the test changes the live
        // license and settings under it, as the menus do on theirs.
        private sealed class Dev
        {
            public readonly string Name, Profile, SavesDir, SettingsPath;
            public readonly HunterLicense License;
            public readonly RecompSettings Settings;
            public readonly CampaignSaves Saves;
            public readonly CloudSync Cloud;
            public readonly object Gate = new();
            public readonly List<string> Asked = new(), Notices = new(), Log = new();
            public Func<string, bool> Answer = _ => true;
            public volatile bool MenusUp = true; // false: in a game (no merge until the menus are back)
            public Uri Server;
            private (string Text, Action<bool> Answered)? _ask;
            private volatile bool _stop;

            public Dev(string name, string dir, OnlineIdentity id, Uri server)
            {
                Name = name;
                Profile = dir;
                Server = server;
                SavesDir = Path.Combine(dir, "saves");
                SettingsPath = Path.Combine(dir, "recomp_settings.json");
                Directory.CreateDirectory(SavesDir);
                id.Save(dir);
                Saves = new CampaignSaves(SavesDir);
                License = new HunterLicense { Name = name };
                License.Save(dir);
                Settings = new RecompSettings();
                Settings.Save(SettingsPath);
                Cloud = new CloudSync(dir, SavesDir, SettingsPath, () => License, () => Settings, () => Server, "cloudsavetest");
                new System.Threading.Thread(() =>
                {
                    while (!_stop)
                    {
                        lock (Gate) Tick();
                        System.Threading.Thread.Sleep(16);
                    }
                }) { IsBackground = true }.Start();
            }

            // CLOUD SAVE's row turned on (RecompMenus.ToggleCloudSave)
            public void TurnOn()
            {
                lock (Gate)
                {
                    License.EnsureProfileDevice();
                    License.Save(Profile);
                    Settings.CloudSave = true;
                    Settings.Save(SettingsPath);
                    Cloud.Restart();
                }
            }

            public void Do(Action change)
            {
                lock (Gate) change();
            }

            public void Close()
            {
                _stop = true;
                Cloud.Close("test", 0);
            }

            private void Tick()
            {
                if (Settings.CloudSave)
                {
                    if (License.ProfileDevice == "" || Cloud.TakeNeedsDevice())
                    {
                        License.EnsureProfileDevice();
                        License.Save(Profile);
                    }
                    if (Cloud.TakeNotice() is string said) Notices.Add(said);
                }
                if (!MenusUp) return;
                if (_ask is { } ask)
                {
                    _ask = null;
                    Asked.Add(ask.Text);
                    ask.Answered(Answer(ask.Text));
                    return;
                }
                if (!Settings.CloudSave) return;
                if (Cloud.TakePulled() is not CloudSync.Pulled pulled) return;
                CloudMerge.Run(Cloud, pulled, new CloudMerge.Host
                {
                    License = () => License,
                    Settings = Settings,
                    SaveSettings = () => Settings.Save(SettingsPath),
                    SavesDir = SavesDir,
                    ProfileDir = Profile,
                    Log = Log.Add,
                    Notice = Notices.Add,
                    Ask = (text, answered) => _ask = (text, answered),
                    TurnOff = () =>
                    {
                        Settings.CloudSave = false;
                        Settings.Save(SettingsPath);
                    },
                });
            }
        }

        // two devices of one player against a real hub (a local one, or the test hub only), both running
        private static async Task Online(string root, Uri server, string? idDir, Action<bool, string> Check)
        {
            const int Prompt = 3000; // "right away": the bound every arrival is held to, in ms (the times are printed)
            idDir ??= Path.Combine(root, "id");
            OnlineIdentity id = OnlineIdentity.LoadOrCreate(idDir);
            string nameThere;
            await using (OnlineClient c = await OnlineClient.ConnectAsync(server, id, "CLOUDA", "cloudsavetest", default, "", cloudOnly: true))
            {
                Console.WriteLine($"  identity {c.Me.Code} on {server} (server {c.ServerVersion})");
                Check(CloudSaveRules.Supported(c), $"the hub has cloud save with the watch (server {c.ServerVersion}, needs {CloudWatchReq.SinceServer})");
                if (!CloudSaveRules.Supported(c)) return;
                nameThere = c.Me.Name;
            }
            // (server 0.13.3) another device's cloud connection, under that device's licence name, isn't a rename
            await using (OnlineClient c = await OnlineClient.ConnectAsync(server, id, "CLOUDB", "cloudsavetest", default, "", cloudOnly: true))
            {
                Check(c.Me.Name == nameThere, $"a cloud connection under another name leaves the hunter's name ({c.Me.Name})");
            }
            Dev a = new("CLOUDA", Path.Combine(root, "a"), id, server), b = new("CLOUDB", Path.Combine(root, "b"), id, server);
            List<long> times = new();
            try
            {
                await a.Cloud.DeleteAsync(); // (a clean start; the hub's rev goes on)
                a.Do(() =>
                {
                    a.License.OnlineMatches = 5;
                    a.License.RankPoints = 100;
                    a.License.Save(a.Profile);
                    a.Settings.MouseSens = 3.25f;
                    a.Settings.SfxVolume = 4;
                    a.Settings.RenderScale = 50; // (this device's own: never synced)
                    a.Settings.Save(a.SettingsPath);
                    var s1 = a.Saves.CreateNew(1);
                    s1.PlaySeconds = 1234;
                    a.Saves.Save(1, s1);
                });

                // ---- on ----
                var sw = System.Diagnostics.Stopwatch.StartNew();
                a.TurnOn();
                long t = WaitFor(() => a.Cloud.Rev > 0 && a.Cloud.InStep && a.Cloud.Puts == 1, 15000);
                Check(t >= 0 && a.Cloud.LastError == null, $"a: turned on, the first put is up in {t} ms (rev {a.Cloud.Rev}; {a.Cloud.LastError ?? "ok"})");
                if (t < 0) return;
                b.Do(() =>
                {
                    b.Settings.RenderScale = 100;
                    b.Settings.Save(b.SettingsPath);
                });
                b.TurnOn();
                t = WaitFor(() => b.Cloud.InStep && b.Cloud.Rev >= a.Cloud.Rev && b.Saves.Summarize(1).PlaySeconds == 1234, 15000);
                Check(t >= 0 && b.Asked.Count == 1 && b.Asked[0].Contains("sync with it?"), $"b: turned on, asked once whether to sync with the copy, merged in {t} ms");
                Check(b.Saves.Summarize(1).PlaySeconds == 1234 && Math.Abs(b.Settings.MouseSens - 3.25f) < 0.001f && b.License.OnlineMatches == 5
                    && b.License.RankPoints == 100 && b.Settings.RenderScale == 100 && a.Settings.RenderScale == 50,
                    $"b: license, file 1 and settings came over; each keeps its own resolution ({b.License.Name}, {b.Saves.Summarize(1).PlaySeconds} s, sens {b.Settings.MouseSens}, {b.License.RankPoints} pts)");
                Settle();
                Check(a.Cloud.Rev == b.Cloud.Rev && a.Cloud.Puts + b.Cloud.Puts <= 3, $"both in step at rev {a.Cloud.Rev} after {a.Cloud.Puts} + {b.Cloud.Puts} puts");

                // ---- every kind of change, saved on one device, is on the other: timed from the save call ----
                void Travels(string what, Dev from, Dev to, Action change, Func<bool> arrived)
                {
                    Settle();
                    int putsFrom = from.Cloud.Puts, putsTo = to.Cloud.Puts;
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    from.Do(change);
                    long ms = WaitFor(() =>
                    {
                        lock (to.Gate) return arrived();
                    }, 10000);
                    if (ms >= 0) ms = clock.ElapsedMilliseconds;
                    Settle();
                    int back = to.Cloud.Puts - putsTo, sent = from.Cloud.Puts - putsFrom;
                    if (ms >= 0) times.Add(ms);
                    Check(ms >= 0 && ms <= Prompt && sent == 1 && back == 0 && a.Cloud.Rev == b.Cloud.Rev,
                        $"{what}: on {to.Name} {(ms < 0 ? "NEVER" : ms + " ms")} after {from.Name} saved it ({sent} put, {back} put back; {from.Cloud.LastError ?? to.Cloud.LastError ?? "ok"})");
                }
                Travels("a setting", a, b, () =>
                {
                    a.Settings.MusicVolume = 5;
                    a.Settings.Save(a.SettingsPath);
                }, () => b.Settings.MusicVolume == 5);
                Travels("a setting the other way", b, a, () =>
                {
                    b.Settings.SfxVolume = 7;
                    b.Settings.Save(b.SettingsPath);
                }, () => a.Settings.SfxVolume == 7);
                Travels("the license (a match's counts)", a, b, () =>
                {
                    a.License.HeadshotKills += 3;
                    a.License.Save(a.Profile);
                }, () => b.License.HeadshotKills == 3);
                Travels("a new campaign file", a, b, () => a.Saves.CreateNew(2), () => File.Exists(Path.Combine(b.SavesDir, "campaign2.json")));
                Travels("a campaign save in progress", b, a, () =>
                {
                    var f = b.Saves.Load(2)!;
                    f.PlaySeconds = 333;
                    b.Saves.Save(2, f);
                }, () => a.Saves.Summarize(2).PlaySeconds == 333);
                Travels("a deleted campaign file", a, b, () => a.Saves.Delete(2), () => !File.Exists(Path.Combine(b.SavesDir, "campaign2.json")));
                List<ReplacedSave> keptB = ProfilePack.Replaced(b.SavesDir);
                Check(keptB.Any(k => k.Slot == 2), $"the file deleted from the other device is kept in REPLACED FILES here ({keptB.Count} kept)");
                if (keptB.FirstOrDefault(k => k.Slot == 2) is ReplacedSave bring)
                {
                    Travels("a file brought back from REPLACED FILES", b, a, () => ProfilePack.BringBack(b.SavesDir, bring),
                        () => File.Exists(Path.Combine(a.SavesDir, "campaign2.json")) && a.Saves.Summarize(2).PlaySeconds == 333);
                }
                Travels("speedrun splits", a, b, () => new SpeedrunFile().Save(SpeedrunFile.PathFor(a.SavesDir, 1)), () => File.Exists(SpeedrunFile.PathFor(b.SavesDir, 1)));
                Travels("the first hunt records", a, b, () => MphRecomp.FirstHunt.FirstHuntSave.Load(Path.Combine(a.SavesDir, ProfilePack.FirstHuntFile)).Save(),
                    () => File.Exists(Path.Combine(b.SavesDir, ProfilePack.FirstHuntFile)));
                Travels("a movie seen", a, b, () => new MovieGallery { ProfileDir = a.Profile }.MarkPlayed("05_test.mods"), () => File.Exists(Path.Combine(b.Profile, MovieGallery.FileName)));
                Travels("a muted player", b, a, () => PlayerMutes.Load(b.Profile).Set("123412341234", true, false), () => PlayerMutes.Load(a.Profile).Chat("123412341234"));
                Travels("the extra rules", a, b, () => new MphRecomp.Multiplayer.ExtraRules { Pickups = false }.Save(a.Profile),
                    () => File.Exists(Path.Combine(b.Profile, MphRecomp.Multiplayer.ExtraRules.FileName)) && !MphRecomp.Multiplayer.ExtraRules.Load(b.Profile).Pickups);
                Travels("the online settings", a, b, () => new RecompMenus.OnlineSettingsFile { Findable = false }.Save(a.Profile),
                    () => !RecompMenus.OnlineSettingsFile.Load(b.Profile).Findable);
                Travels("a head-to-head record", a, b, () => RecompMenus.HeadToHeadStore.Load(a.Profile).Set("123412341234", new RecompMenus.HeadToHead(3, 2, "victory")),
                    () => RecompMenus.HeadToHeadStore.Load(b.Profile).Get("123412341234") is { Rounds: 3, Victories: 2 });

                // a per-device setting goes nowhere and costs no put
                Settle();
                int puts = a.Cloud.Puts + b.Cloud.Puts;
                a.Do(() =>
                {
                    a.Settings.RenderScale = 75;
                    a.Settings.Save(a.SettingsPath);
                });
                System.Threading.Thread.Sleep(1500);
                Check(a.Cloud.Puts + b.Cloud.Puts == puts && b.Settings.RenderScale == 100, "a per-device setting (resolution) isn't sent and stays each device's own");

                // a slider dragged: 25 saves in half a second are a few puts, never a wait, and the last value lands
                Settle();
                puts = a.Cloud.Puts;
                var drag = System.Diagnostics.Stopwatch.StartNew();
                for (int i = 1; i <= 25; i++)
                {
                    int v = i;
                    a.Do(() =>
                    {
                        a.Settings.MouseSens = 5f + v * 0.1f;
                        a.Settings.Save(a.SettingsPath);
                    });
                    System.Threading.Thread.Sleep(20);
                }
                t = WaitFor(() => Math.Abs(b.Settings.MouseSens - 7.5f) < 0.001f, 10000);
                long dragMs = drag.ElapsedMilliseconds;
                Settle();
                Check(t >= 0 && t <= Prompt && a.Cloud.Puts - puts <= CloudSync.PutBucket + 2 && a.Cloud.LastError == null,
                    $"25 saves in a row: the last value is on b {t} ms after the last save, in {a.Cloud.Puts - puts} puts ({dragMs} ms in all; {a.Cloud.LastError ?? "no wait, no refusal"})");

                // a file written by something that raises no signal still goes up (the worker looks every BackstopMs)
                Settle();
                var blind = System.Diagnostics.Stopwatch.StartNew();
                File.Copy(Path.Combine(a.SavesDir, "campaign1.json"), Path.Combine(a.SavesDir, "campaign3.json"));
                t = WaitFor(() => File.Exists(Path.Combine(b.SavesDir, "campaign3.json")), 10000);
                Check(t >= 0 && t <= a.Cloud.BackstopMs + Prompt, $"a file written with no signal is on b in {t} ms (looked for every {a.Cloud.BackstopMs} ms)");

                // both devices change something in the same instant: both keep both, in step, nothing asked
                Settle();
                int asked = a.Asked.Count + b.Asked.Count;
                puts = a.Cloud.Puts + b.Cloud.Puts;
                var both = System.Diagnostics.Stopwatch.StartNew();
                Parallel.Invoke(() => a.Do(() =>
                {
                    a.Settings.MouseSens = 9f;
                    a.Settings.Save(a.SettingsPath);
                }), () => b.Do(() =>
                {
                    b.Settings.SfxVolume = 2;
                    b.Settings.Save(b.SettingsPath);
                }));
                t = WaitFor(() => Math.Abs(b.Settings.MouseSens - 9f) < 0.001f && a.Settings.SfxVolume == 2 && a.Cloud.InStep && b.Cloud.InStep, 10000);
                Settle();
                Check(t >= 0 && t <= Prompt && a.Cloud.Rev == b.Cloud.Rev && a.Asked.Count + b.Asked.Count == asked && a.Cloud.Puts + b.Cloud.Puts - puts <= 3
                    && Math.Abs(a.Settings.MouseSens - 9f) < 0.001f && b.Settings.SfxVolume == 2,
                    $"both change different settings at once: both have both in {t} ms, {a.Cloud.Puts + b.Cloud.Puts - puts} puts, nothing asked");

                // ---- b away (the app in the background, link let go): each plays; then b is back ----
                b.Cloud.BackgroundGraceMs = 100;
                b.Cloud.Background("test: b leaves the screen");
                Check(WaitFor(() => !b.Cloud.Linked, 5000) >= 0, "b in the background lets its connection go");
                a.Do(() =>
                {
                    var f = a.Saves.Load(1)!;
                    f.PlaySeconds = 2000;
                    a.Saves.Save(1, f);
                    a.License.RankPoints += 10; // (a won match: RecordMatch's points and the ledger's side of it)
                    a.License.RankUp += 10;
                    a.License.OnlineMatches += 1;
                    a.License.Save(a.Profile);
                });
                b.Do(() =>
                {
                    var f = b.Saves.Load(1)!;
                    f.PlaySeconds = 3000;
                    b.Saves.Save(1, f);
                    b.License.RankPoints -= 8; // (a lost match)
                    b.License.RankDown += 8;
                    b.License.OnlineMatches += 1;
                    b.License.Save(b.Profile);
                });
                Check(WaitFor(() => a.Cloud.InStep, 5000) >= 0, "a's changes are up while b is away");
                b.Answer = text => !text.Contains("campaign file 1"); // (keep this device's file 1)
                asked = b.Asked.Count;
                var backClock = System.Diagnostics.Stopwatch.StartNew();
                b.Cloud.Foreground();
                t = WaitFor(() => b.Cloud.InStep && a.Cloud.InStep && a.Cloud.Rev == b.Cloud.Rev && a.Saves.Summarize(1).PlaySeconds == 3000, 15000);
                Settle();
                Check(t >= 0 && b.Asked.Count == asked + 1 && b.Asked[^1].Contains("campaign file 1"),
                    $"b back in front: synced both ways in {t} ms, asked once about the file both changed ({b.Asked.Count - asked} question)");
                Check(b.Saves.Summarize(1).PlaySeconds == 3000 && a.Saves.Summarize(1).PlaySeconds == 3000,
                    $"the answer (this device's) holds on both ({a.Saves.Summarize(1).PlaySeconds}, {b.Saves.Summarize(1).PlaySeconds})");
                Check(ProfilePack.Replaced(a.SavesDir).Any(k => k.Slot == 1), "the file that lost is kept in REPLACED FILES on the device that had it (nothing lost)");
                Check(a.License.RankPoints == 102 && b.License.RankPoints == 102 && a.License.OnlineMatches == 7 && b.License.OnlineMatches == 7,
                    $"rank: a's win and b's loss both count on both (102 pts, 7 matches: {a.License.RankPoints}/{a.License.OnlineMatches}, {b.License.RankPoints}/{b.License.OnlineMatches})");
                b.Answer = _ => true;
                b.Cloud.BackgroundGraceMs = 5000;

                // ---- b in a game (no menus): a's change is fetched at once and merged when the menus are back; b's own
                // save meanwhile waits behind that merge, then goes up ----
                Settle();
                b.MenusUp = false;
                a.Do(() =>
                {
                    a.Settings.MusicVolume = 8;
                    a.Settings.Save(a.SettingsPath);
                });
                t = WaitFor(() => b.Cloud.HasPulled, 5000);
                Check(t >= 0 && t <= Prompt && b.Settings.MusicVolume == 5, $"b in a game: a's change is fetched in {t} ms and waits for the menus");
                b.Do(() =>
                {
                    var f = b.Saves.Load(1)!;
                    f.PlaySeconds = 3100;
                    b.Saves.Save(1, f);
                });
                System.Threading.Thread.Sleep(500);
                Check(a.Saves.Summarize(1).PlaySeconds == 3000, "b's save made in the game waits behind the copy it hasn't merged (KNOWN LIMIT: goes up at the next menu)");
                var menus = System.Diagnostics.Stopwatch.StartNew();
                b.MenusUp = true;
                t = WaitFor(() => b.Settings.MusicVolume == 8 && a.Saves.Summarize(1).PlaySeconds == 3100, 10000);
                Settle();
                Check(t >= 0 && t <= Prompt && a.Cloud.Rev == b.Cloud.Rev, $"b back in the menus: merged and its save is on a in {t} ms");

                // ---- no connection: said once, kept here, goes up by itself when the connection is back ----
                Settle();
                Uri real = b.Server;
                b.Server = new Uri("ws://127.0.0.1:9/v1/ws");
                b.Cloud.BackgroundGraceMs = 100;
                b.Cloud.Background("test: b loses its connection");
                WaitFor(() => !b.Cloud.Linked, 5000);
                b.Cloud.BackgroundGraceMs = 5000;
                b.Cloud.Foreground();
                b.Do(() =>
                {
                    b.Settings.SfxVolume = 9;
                    b.Settings.Save(b.SettingsPath);
                });
                t = WaitFor(() => b.Cloud.Status().Contains("no connection. your changes are kept"), 15000);
                Check(t >= 0 && b.Cloud.Unsynced, $"no connection: the row says so in {t} ms ({b.Cloud.Status().Split('\n')[0]})");
                t = WaitFor(() => b.Notices.Count > 0, 20000);
                System.Threading.Thread.Sleep(3000);
                Check(t >= 0 && b.Notices.Count == 1 && b.Notices[0].Contains("can't reach"), $"no connection with a change waiting: the player is told once ({b.Notices.Count} box)");
                b.Server = real;
                var again = System.Diagnostics.Stopwatch.StartNew();
                t = WaitFor(() => a.Settings.SfxVolume == 9, 40000);
                Settle();
                Check(t >= 0 && b.Cloud.LastError == null, $"the connection back: b's change is on a {t} ms later, by itself (it looks again after 2 s, doubling to 30 s)");

                // ---- the app closed and started again: the record on disk is in step, nothing is put ----
                Settle();
                puts = a.Cloud.Puts + b.Cloud.Puts;
                long revBefore = a.Cloud.Rev;
                CloudSync restarted = new(a.Profile, a.SavesDir, a.SettingsPath, () => a.License, () => a.Settings, () => server, "cloudsavetest");
                Check(restarted.Rev == revBefore && restarted.SettingsBase == a.Cloud.SettingsBase, "cloud_save.json keeps the rev and the base");
                t = WaitFor(() => restarted.Linked && restarted.InStep, 10000);
                System.Threading.Thread.Sleep(1000);
                Check(t >= 0 && restarted.Puts == 0 && restarted.Pulls == 0 && a.Cloud.Puts + b.Cloud.Puts == puts,
                    $"a second start of the app with nothing changed connects in {t} ms and puts nothing ({restarted.Puts} puts, {restarted.Pulls} pulls)");
                restarted.Close("test", 0);

                // ---- off, and the copy deleted: the other device is told, turns off, keeps its files ----
                Settle();
                int filesB = Directory.GetFiles(b.SavesDir).Length;
                puts = b.Cloud.Puts;
                var off = System.Diagnostics.Stopwatch.StartNew();
                a.Do(() =>
                {
                    a.Settings.CloudSave = false;
                    a.Settings.Save(a.SettingsPath);
                    a.Cloud.Stop();
                });
                bool deleted = await a.Cloud.DeleteAsync();
                t = WaitFor(() => !b.Settings.CloudSave, 10000);
                if (t >= 0) t = off.ElapsedMilliseconds;
                System.Threading.Thread.Sleep(1500);
                Check(deleted && t >= 0 && t <= Prompt && b.Notices.Count == 2 && b.Notices[^1] == CloudMerge.DeletedElsewhere,
                    $"a turns off and deletes the copy: b is off and told why {t} ms later");
                CloudSync.Pulled gone = await a.Cloud.FetchAsync();
                Check(gone.Empty && b.Cloud.Puts == puts && Directory.GetFiles(b.SavesDir).Length == filesB && b.License.RankPoints == 102,
                    $"the copy stays deleted (b doesn't put it back) and b keeps its files ({filesB})");

                // ---- on again: a new copy; b joins it again and is asked ----
                a.TurnOn();
                t = WaitFor(() => a.Cloud.Rev > gone.Rev && a.Cloud.InStep, 15000);
                Check(t >= 0, $"a on again: a new copy is up in {t} ms (rev {a.Cloud.Rev})");
                asked = b.Asked.Count;
                b.TurnOn();
                t = WaitFor(() => b.Cloud.InStep && b.Cloud.Rev == a.Cloud.Rev && b.Asked.Count == asked + 1, 15000);
                Settle();
                Check(t >= 0 && a.Cloud.Rev == b.Cloud.Rev, $"b on again: asked once, in step in {t} ms (rev {b.Cloud.Rev})");

                Check(a.Cloud.LastError == null && b.Cloud.LastError == null, $"no refusal, limit or error on either device at the end ({a.Cloud.LastError ?? b.Cloud.LastError ?? "none"})");
                if (times.Count > 0)
                {
                    times.Sort();
                    Console.WriteLine($"  a change saved on one device was on the other in: least {times[0]} ms, middle {times[times.Count / 2]} ms, most {times[^1]} ms ({times.Count} kinds of change)");
                }
                Console.WriteLine($"  puts in all: a {a.Cloud.Puts}, b {b.Cloud.Puts}; pulls: a {a.Cloud.Pulls}, b {b.Cloud.Pulls}; {sw.Elapsed.TotalSeconds:0} s");

                // leave nothing on the hub
                a.Do(() =>
                {
                    a.Settings.CloudSave = false;
                    a.Cloud.Stop();
                });
                b.Do(() =>
                {
                    b.Settings.CloudSave = false;
                    b.Cloud.Stop();
                });
                Check(await a.Cloud.DeleteAsync() && (await a.Cloud.FetchAsync()).Empty, "delete drops the copy");
            }
            finally
            {
                foreach (string line in a.Log.Concat(b.Log).Where(l => l.Contains("couldn't") || l.Contains("can't"))) Console.WriteLine("  log: " + line);
                a.Close();
                b.Close();
            }

            // both devices have nothing waiting, twice in a row a moment apart
            void Settle()
            {
                int calm = 0;
                var sw = System.Diagnostics.Stopwatch.StartNew();
                while (calm < 8 && sw.ElapsedMilliseconds < 15000)
                {
                    bool ok = (!a.Settings.CloudSave || a.Cloud.InStep) && (!b.Settings.CloudSave || b.Cloud.InStep)
                        && (!a.Settings.CloudSave || !b.Settings.CloudSave || a.Cloud.Rev == b.Cloud.Rev);
                    calm = ok ? calm + 1 : 0;
                    System.Threading.Thread.Sleep(25);
                }
            }
        }

        // -cloudsavetest peek server=... iddir=<folder with online_identity.json>: reads that hunter's cloud copy and says
        // what is in it and whether each campaign file reads here. Changes nothing on the hub.
        private static async Task Peek(Uri server, string idDir)
        {
            Device d = new(idDir);
            CloudSync.Pulled got = await d.Sync(server).FetchAsync();
            Console.WriteLine($"rev {got.Rev}, empty {got.Empty}, unopenable {got.Unopenable}, newer {got.Newer}, {got.Plain?.Length ?? 0} bytes");
            if (got.Plain == null) return;
            ProfileImport p = ProfilePack.Read(new MemoryStream(got.Plain));
            Console.WriteLine($"manifest: app {p.Manifest.App}, code {p.Manifest.Code}, license {p.LicenseJson?.Length ?? -1} chars, settings {p.SettingsJson?.Length ?? -1} chars");
            foreach (var kv in p.Saves)
            {
                string note = "";
                if (kv.Key.StartsWith("campaign", StringComparison.Ordinal))
                {
                    try
                    {
                        CampaignSaves.FromJson(System.Text.Encoding.UTF8.GetString(kv.Value));
                        note = "reads";
                    }
                    catch (Exception ex)
                    {
                        note = $"DOES NOT READ: {ex.GetType().Name}: {ex.Message}";
                    }
                }
                Console.WriteLine($"  {kv.Key}: {kv.Value.Length} bytes, hash {ProfilePack.Hash(kv.Value)[..12]} {note}");
            }
            string empty = Path.Combine(Path.GetTempPath(), "cloudpeek-" + Guid.NewGuid().ToString("N")[..8]);
            Directory.CreateDirectory(empty);
            ProfilePack.Plan(p, empty, new Dictionary<string, string>());
            foreach (SlotPlan s in p.Slots) Console.WriteLine($"  plan {s.File}: {s.Action} ({s.There})");
            Directory.Delete(empty, true);
        }

        // -cloudsavetest replay server=... iddir=<a COPY of a device's profile folder>: the game's own pull and merge on
        // that copy, saying at each step what differs (ProfilePack.NeutralDiff) and what makes the put's hash move.
        // Reads the hub only: nothing is put. The copy is changed (the merge is applied to it).
        private static async Task Replay(Uri server, string dir)
        {
            string saves = Path.Combine(dir, "saves"), settingsPath = Path.Combine(dir, "recomp_settings.json");
            HunterLicense license = HunterLicense.Load(dir);
            RecompSettings settings = RecompSettings.Load(settingsPath);
            CloudSync sync = new(dir, saves, settingsPath, () => license, () => settings, () => server, "cloudsavetest");
            Console.WriteLine($"device: license device {license.ProfileDevice}, saved at {license.SavedAt:O}, state rev {sync.Rev}");
            CloudSync.Pulled got = await sync.FetchAsync();
            Console.WriteLine($"cloud: rev {got.Rev}");
            if (got.Plain == null) return;
            ProfileImport p = ProfilePack.Read(new MemoryStream(got.Plain));
            ProfilePack.Plan(p, saves, sync.Hashes);
            string cloudSettings = p.SettingsJson!;
            string? cloudNeutral = ProfilePack.NeutralHash(p, cloudSettings);
            string before = ProfilePack.NeutralHash(license, settings, saves, dir);
            Console.WriteLine($"1. before the merge, device vs cloud: {ProfilePack.NeutralDiff(before, cloudNeutral)}");
            string here = ProfileSettingsKeys.Pick(settings, dir);
            Console.WriteLine($"   device vs its last-synced settings base: {SettingsDiff(here, sync.SettingsBase)}");
            Console.WriteLine($"   cloud vs the device's settings base:     {SettingsDiff(cloudSettings, sync.SettingsBase)}");
            p.SettingsJson = ProfileSettingsKeys.Merge(here, sync.SettingsBase, cloudSettings);
            string code = OnlineIdentity.Load(dir)!.FriendCode;
            foreach (string line in ProfilePack.Apply(p, license, settings, saves, null, code)) Console.WriteLine("   " + line);
            foreach (string line in ProfileExtras.Apply(p.SettingsJson, cloudSettings, dir)) Console.WriteLine("   " + line);
            license.Save(dir);
            settings.Save(settingsPath);
            string after = ProfilePack.NeutralHash(license, settings, saves, dir);
            Console.WriteLine($"2. after the merge, device vs cloud:  {ProfilePack.NeutralDiff(after, cloudNeutral)}");
            // what a later put would see
            string h1 = ProfilePack.ContentHash(license, settings, saves, dir), j1 = license.PackJson();
            license.Save(dir);
            settings.Save(settingsPath);
            string h2 = ProfilePack.ContentHash(license, settings, saves, dir), j2 = license.PackJson();
            Console.WriteLine($"3. saved again with nothing changed: hash {(h1 == h2 ? "same" : "MOVED")}; license fields that moved: {SettingsDiff(j1, j2)}");
            HunterLicense l2 = HunterLicense.Load(dir);
            RecompSettings s2 = RecompSettings.Load(settingsPath);
            string h3 = ProfilePack.ContentHash(l2, s2, saves, dir);
            Console.WriteLine($"4. loaded again from disk (a relaunch): hash {(h2 == h3 ? "same" : "MOVED")}; license: {SettingsDiff(j2, l2.PackJson())}; settings: {SettingsDiff(ProfileSettingsKeys.Pick(settings, dir), ProfileSettingsKeys.Pick(s2, dir))}");
            l2.Save(dir);
            s2.Save(settingsPath);
            string h4 = ProfilePack.ContentHash(l2, s2, saves, dir);
            Console.WriteLine($"5. the relaunched game saves: hash {(h3 == h4 ? "same" : "MOVED")}; license: {SettingsDiff(l2.PackJson(), HunterLicense.Load(dir).PackJson())}");
        }

        // the top-level keys whose values differ between two JSON objects
        private static string SettingsDiff(string? a, string? b)
        {
            if (a == null || b == null) return "(one side missing)";
            var oa = System.Text.Json.Nodes.JsonNode.Parse(a)!.AsObject();
            var ob = System.Text.Json.Nodes.JsonNode.Parse(b)!.AsObject();
            List<string> keys = new();
            foreach (string k in oa.Select(kv => kv.Key).Union(ob.Select(kv => kv.Key)).OrderBy(k => k, StringComparer.Ordinal))
            {
                string va = oa[k]?.ToJsonString() ?? "(none)", vb = ob[k]?.ToJsonString() ?? "(none)";
                if (va != vb) keys.Add(va.Length + vb.Length < 60 ? $"{k} {va} / {vb}" : k);
            }
            return keys.Count == 0 ? "nothing" : string.Join(", ", keys);
        }

        private static Dictionary<string, string> HashesOf(ProfileImport p)
        {
            Dictionary<string, string> h = new();
            foreach ((string file, _) in ProfilePack.SaveFiles())
            {
                if (p.Saves.TryGetValue(file, out byte[]? data)) h[file] = ProfilePack.Hash(data);
            }
            return h;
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

            public CloudSync Sync(Uri server) => new(Profile, SavesDir, null, () => License, () => Settings, () => server, "cloudsavetest");
        }
    }
}
