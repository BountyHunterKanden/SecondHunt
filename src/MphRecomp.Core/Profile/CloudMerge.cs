using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using MphRecomp.Config;
using MphRecomp.Frontend;
using MphRecomp.Online;

namespace MphRecomp.Profile
{
    // CLOUD SAVE: another device's copy, fetched by CloudSync's worker, merged into this device (docs/PROFILE_SYNC.md).
    // Runs on the menus' thread (RecompMenus.TickCloud): it changes the live license and settings and may ask. The
    // license by MergeProfile, the settings key by key against the last synced ones, a campaign file both sides changed
    // asked, the replaced one kept in saves/before_sync/. Every way out ends the merge in CloudSync (Adopt, Hold,
    // MergeFailed, EndMerge or Stop): until then nothing is put.
    // Here and not in RecompMenus so -cloudsavetest runs the game's own merge, with its own answers in place of the boxes.
    public static class CloudMerge
    {
        public sealed class Host
        {
            public required Func<HunterLicense?> License { get; init; }
            public required RecompSettings Settings { get; init; } // the live ones
            public required Action SaveSettings { get; init; }
            public required string SavesDir { get; init; }
            public required string ProfileDir { get; init; }
            public Action<string> Log { get; init; } = _ => { };
            public Action<string> Notice { get; init; } = _ => { }; // a box to read
            public required Action<string, Action<bool>> Ask { get; init; } // a question, kept until it is answered
            public required Action TurnOff { get; init; } // CLOUD SAVE off on this device, saved
            public Action Applied { get; init; } = () => { }; // the menus show what changed
        }

        public const string DeletedElsewhere = "cloud save was turned off and its copy deleted on another of your devices.\nthis device keeps its license, settings and campaign files, and cloud save is off here now.\nturn it on again to start a new copy.";
        private const string NewerGame = "your cloud save was made by a newer second hunt. update this one to sync with it.";

        public static void Run(CloudSync cloud, CloudSync.Pulled pulled, Host host)
        {
            long had = cloud.Rev;
            if (pulled.Empty)
            {
                if (had > 0 && pulled.Rev > had)
                {
                    // (hub 0.13.5: a delete raises the rev) deleted from another device: this one doesn't put it back
                    host.Log($"cloud save: off. the copy was deleted on another device (rev {pulled.Rev}, this device had {had}); this device's files stay");
                    host.TurnOff();
                    cloud.Stop();
                    host.Notice(DeletedElsewhere);
                    return;
                }
                cloud.Adopt(pulled.Rev, null, null, "first put");
                return;
            }
            if (pulled.Newer)
            {
                cloud.Hold($"cloud save: the copy there (rev {pulled.Rev}) is sealed by a newer second hunt; not synced");
                host.Notice(NewerGame);
                return;
            }
            if (pulled.Rev == had)
            {
                cloud.EndMerge();
                return;
            }
            if (pulled.Unopenable)
            {
                host.Log($"cloud save: the copy there (rev {pulled.Rev}) doesn't open with this identity: replaced");
                cloud.Adopt(pulled.Rev, null, null, "replace unopenable");
                return;
            }
            ProfileImport p;
            try
            {
                p = ProfilePack.Read(new MemoryStream(pulled.Plain!));
                ProfilePack.Plan(p, host.SavesDir, cloud.Hashes);
            }
            catch (InvalidDataException ex) when (ex.Message.StartsWith("made by a newer", StringComparison.Ordinal))
            {
                cloud.Hold($"cloud save: the copy there is {ex.Message}; not synced");
                host.Notice(NewerGame);
                return;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or JsonException)
            {
                host.Log($"cloud save: the copy there (rev {pulled.Rev}) can't be read ({ex.Message}): replaced");
                cloud.Adopt(pulled.Rev, null, null, "replace unreadable");
                return;
            }
            if (p.Slots.Any(s => s.Action == SlotAction.Unreadable))
            {
                // (a device only packs a save it can read, and the seal proves the bytes: this game is the one that can't.
                // Going on would put this device's older file over it, and the newer device would take that as the latest)
                cloud.Hold($"cloud save: the copy there (rev {pulled.Rev}, {p.Manifest.App}) has a campaign file this game can't read; not synced ("
                    + string.Join("; ", p.Slots.Where(s => s.Action == SlotAction.Unreadable).Select(s => $"{s.File}: {s.Why}")) + ")");
                host.Notice("your cloud save has a campaign file this second hunt can't read. update this one to sync with it.");
                return;
            }
            foreach (SlotPlan s in p.Slots.Where(s => s.Why != "")) host.Log($"cloud save: {s.File}: {s.Why}");
            IReadOnlyDictionary<string, string> seen = cloud.Hashes;
            Dictionary<string, string> cloudHashes = new();
            foreach ((string file, _) in ProfilePack.SaveFiles())
            {
                if (p.Saves.TryGetValue(file, out byte[]? data)) cloudHashes[file] = ProfilePack.Hash(data);
            }
            // a file only this device changed since the last sync (the cloud's is the one synced then): this one stays
            foreach (SlotPlan s in p.Slots.Where(s => s.Action == SlotAction.Conflict))
            {
                if (seen.TryGetValue(s.File, out string? last) && cloudHashes.TryGetValue(s.File, out string? there) && last == there)
                {
                    s.Action = SlotAction.Same;
                    s.UseIncoming = false;
                }
            }
            string? cloudSettings = p.SettingsJson;
            string? baseSettings = cloud.SettingsBase;
            if (cloudSettings != null)
            {
                try
                {
                    p.SettingsJson = ProfileSettingsKeys.Merge(ProfileSettingsKeys.Pick(host.Settings, host.ProfileDir), baseSettings, cloudSettings);
                }
                catch (JsonException ex)
                {
                    host.Log($"cloud save: the copy's settings can't be read ({ex.Message}): left out");
                    p.SettingsJson = null;
                    cloudSettings = null;
                }
            }
            Queue<SlotPlan> conflicts = new(p.Slots.Where(s => s.Action == SlotAction.Conflict));
            if (baseSettings == null && cloud.TakeFirstSyncAgreed())
            {
                Next(); // (RESTORE's offer already asked)
            }
            else if (baseSettings == null)
            {
                // the first sync on this device with a copy there: say what happens, once
                ProfileManifest m = p.Manifest;
                string when = m.CreatedUtc == default ? "" : $" from {m.CreatedUtc.ToLocalTime():yyyy-MM-dd HH:mm}";
                host.Ask($"a cloud save{when} is on the server ({m.Name.ToLowerInvariant()}, rank {m.RankLevel}).\nsync with it? its license is merged with yours and its settings replace these; you're asked about any campaign file both have.\n(no turns cloud save off)",
                    yes =>
                    {
                        if (yes)
                        {
                            Next();
                            return;
                        }
                        host.TurnOff();
                        cloud.Stop();
                        host.Log("cloud save: off (the first sync was declined)");
                    });
            }
            else
            {
                Next();
            }

            void Next()
            {
                if (!host.Settings.CloudSave)
                {
                    cloud.Stop();
                    return;
                }
                if (conflicts.Count == 0)
                {
                    Finish(cloud, host, p, pulled.Rev, cloudSettings, cloudHashes, baseSettings);
                    return;
                }
                SlotPlan c = conflicts.Dequeue();
                string name = c.Slot > 0 ? $"campaign file {c.Slot}" : "the first hunt records";
                host.Ask($"{name} changed on this device and in your cloud save.\nthis device: {c.Here}\ncloud save: {c.There}\nuse the cloud save's? yes = cloud save, no = this device.\nthe other one is kept: app, files, replaced files.",
                    take =>
                    {
                        c.UseIncoming = take;
                        Next();
                    });
            }
        }

        private static void Finish(CloudSync cloud, Host host, ProfileImport p, long rev, string? cloudSettings, Dictionary<string, string> cloudHashes,
            string? baseSettings)
        {
            HunterLicense? license = host.License();
            string? cloudNeutral = ProfilePack.NeutralHash(p, cloudSettings); // (before Apply: the cloud's own content)
            List<string> log;
            try
            {
                // (the copy opened with this hunter's key, so it is this hunter's: one put before packs named their hunter too)
                string? hunter = OnlineIdentity.Load(host.ProfileDir)?.FriendCode;
                if (p.Manifest.Code == "" && hunter != null) p.Manifest.Code = hunter;
                log = ProfilePack.Apply(p, license, host.Settings, host.SavesDir, null, hunter, trusted: true);
                log.AddRange(ProfileExtras.Apply(p.SettingsJson, cloudSettings, host.ProfileDir, baseSettings));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
            {
                cloud.MergeFailed(rev, $"cloud save: the copy from your other device couldn't be merged here ({ex.Message})");
                return;
            }
            try
            {
                log.AddRange(ProfilePack.ApplyDeleted(p, host.SavesDir));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log.Add($"profile: a deleted file couldn't be moved ({ex.Message}): kept");
            }
            license?.Save(host.ProfileDir);
            host.SaveSettings();
            foreach (string line in log) host.Log(line.Replace("profile:", "cloud save:").Replace("the pack", "the cloud"));
            host.Applied();
            cloud.Adopt(rev, cloudSettings, cloudHashes, "after a pull", p.Manifest.Deleted, cloudNeutral);
        }
    }
}
