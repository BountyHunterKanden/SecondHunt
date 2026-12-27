using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using MphRecomp.Online;
using MphRecomp.Profile;

// SECOND HUNT SETTINGS > APP > FILES: EXPORT PROFILE / IMPORT PROFILE (docs/PROFILE_SYNC.md Phase 1, owner 2026-11-16).
// The license, the synced settings and the saves in one .shprofile file (Profile/ProfilePack.cs), taken to another device
// by hand: export saves it where the DS save export does (Android Downloads/Second Hunt, the PC's Downloads), import
// opens the platform's file picker.
namespace MphRecomp.Frontend
{
    public sealed partial class RecompMenus
    {
        // the live license (FrontendSession: the multiplayer menu's; it lives in ProfileDir)
        public Func<HunterLicense?>? ProfileLicense { get; set; }
        // hands a written file to the platform (FrontendSession: the DS save export's request)
        public Action<string>? ExportFile { get; set; }
        // after an import: the multiplayer menu re-reads what it shows from the license
        public Action? ProfileImported { get; set; }

        // the small files a pack brought (ProfileExtras) are read again, so nothing here saves an old copy over them
        private void ReloadProfileExtras()
        {
            _onlineSettings = null;
            MultiplayerMenu.ReloadExtraRules();
            MphRecomp.Online.PlayerMutes.Current.Reload();
        }

        private readonly ConcurrentQueue<Action> _profilePosted = new();
        private bool _profileBusy;

        private RowModel ExportProfileRow() => new()
        {
            Label = "export\nprofile",
            Description = "save your hunter license, settings and campaign files as one file, to import on another device.",
            Value = () => "SAVE",
            Step = _ => ExportProfile(),
            Action = true,
            Disabled = () => _inPause || _profileBusy
        };

        private RowModel ImportProfileRow() => new()
        {
            Label = "import\nprofile",
            Description = "bring in a profile file from another device: its license is merged with this one, its settings and campaign files replace these (you're asked about any file both devices changed).",
            Value = () => "OPEN",
            Step = _ => ImportProfile(),
            Action = true,
            Disabled = () => _inPause || _profileBusy
        };

        // the way back from a sync or an import that took the wrong file: the newest replaced (or deleted) copy of each
        // save, offered one by one. The one in its place now is kept the same way, so a yes here can be undone here.
        private RowModel ReplacedFilesRow() => new()
        {
            Label = "replaced\nfiles",
            Description = "bring back a campaign file that was deleted, or that cloud save or import profile replaced, on this device. the file it replaces is kept too.",
            Value = () => "OPEN",
            Step = _ => ReplacedFiles(),
            Action = true,
            Disabled = () => _inPause || _profileBusy || _cloudBusy
        };

        private void ReplacedFiles()
        {
            MenuPopup? popup = Import.Popup;
            if (popup == null) return;
            if (SavesDir == null)
            {
                popup.Inform(FrontendSession.WorkInProgressText);
                return;
            }
            Queue<ReplacedSave> list;
            try
            {
                list = new(ProfilePack.Replaced(SavesDir));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                popup.Inform($"the replaced files couldn't be read: {ex.Message.ToLowerInvariant()}");
                return;
            }
            if (list.Count == 0)
            {
                popup.Inform("no replaced files on this device.");
                return;
            }
            int total = list.Count, at = 0;
            Next();

            // one box per kept copy, the one kept last first: which file, when it was kept (not when it was last saved),
            // what is in it, and what is in its place now
            void Next()
            {
                if (list.Count == 0) return;
                ReplacedSave r = list.Dequeue();
                at++;
                string name = r.Slot > 0 ? $"campaign file {r.Slot}" : "the first hunt records";
                string now = File.Exists(Path.Combine(SavesDir, r.File)) ? "the one there now is kept, and comes up here next time"
                    : r.Slot > 0 ? "that file is empty now" : "there are none now";
                popup.Ask($"{name}, kept {r.ReplacedUtc.ToLocalTime():yyyy-MM-dd HH:mm} ({at} of {total}):\n{r.What}\nbring it back? ({now})", yes =>
                {
                    if (yes)
                    {
                        try
                        {
                            ProfileLog(ProfilePack.BringBack(SavesDir, r));
                        }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                        {
                            ProfileLog($"profile: {r.File} not brought back ({ex.Message})");
                            popup.Inform($"it couldn't be brought back: {ex.Message.ToLowerInvariant()}");
                            return;
                        }
                    }
                    Next();
                });
            }
        }

        private void TickProfile()
        {
            while (_profilePosted.TryDequeue(out Action? a)) a();
        }

        private void ProfileLog(string line)
        {
            Console.Error.WriteLine(line);
            if (_settingsPath != null) Config.RecompSettings.ChangeLog(_settingsPath, line);
        }

        private void ExportProfile()
        {
            HunterLicense? license = ProfileLicense?.Invoke();
            if (Import.Popup == null) return;
            if (ExportFile == null || license == null || SavesDir == null || ProfileDir == null)
            {
                Import.Popup.Inform(FrontendSession.WorkInProgressText);
                return;
            }
            try
            {
                string path = Path.Combine(Path.GetTempPath(), ProfilePack.FileNameFor(license.Name, DateTime.Now));
                ProfileManifest m = ProfilePack.Write(path, license, _settings, SavesDir, ProfileDir, Update.UpdateHost.AppVersion);
                license.Save(ProfileDir); // (its ProfileDevice id, made on the first export)
                ProfileLog($"profile: exported {Path.GetFileName(path)} (rank {m.RankLevel}, {m.Slots.Count} campaign files{(m.FirstHunt ? ", first hunt" : "")})");
                ExportFile(path);
                // (said in the menu too: the platform's own word is a toast on Android and an Explorer window on a PC)
                Import.Popup.Inform($"profile saved to this device's downloads:\n{Path.GetFileName(path).ToLowerInvariant()}\n\nopen it with import profile on your other device.");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                ProfileLog($"profile: export failed ({ex.Message})");
                Import.Popup.Inform($"the profile couldn't be saved: {ex.Message.ToLowerInvariant()}");
            }
        }

        private void ImportProfile()
        {
            MenuPopup? popup = Import.Popup;
            if (popup == null) return;
            if (ImportHost.Pick == null || ProfileLicense?.Invoke() == null || SavesDir == null || ProfileDir == null)
            {
                popup.Inform("this version of the game can't open a file picker.");
                return;
            }
            _profileBusy = true;
            ImportHost.Pick(new ImportPickRequest(ImportPickKind.Profile, "profile", "SECOND HUNT PROFILE", new[] { ProfilePack.Extension }),
                picked => _profilePosted.Enqueue(() =>
                {
                    _profileBusy = false;
                    if (picked == null) return;
                    ProfileImport p;
                    try
                    {
                        using Stream? s = ImportHost.Open(picked.Token);
                        if (s == null) throw new FileNotFoundException(picked.Name);
                        if (s.Length > ProfilePack.MaxSize) throw new InvalidDataException("too big for a profile");
                        p = ProfilePack.Read(s);
                        ProfilePack.Plan(p, SavesDir!, ProfileDir!);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
                    {
                        ProfileLog($"profile: {picked.Name} refused ({ex.Message})");
                        popup.Inform($"{picked.Name.ToLowerInvariant()} isn't a second hunt profile: {ex.Message.ToLowerInvariant()}.");
                        return;
                    }
                    AskProfile(popup, p);
                }));
        }

        // the questions, one box after another: the summary, then each campaign file both devices changed
        private void AskProfile(MenuPopup popup, ProfileImport p)
        {
            ProfileManifest m = p.Manifest;
            // (a license only merges into its own hunter's: ProfilePack.Apply)
            bool mine = ProfilePack.SameHunter(p, OnlineIdentity.Load(ProfileDir)?.FriendCode);
            List<string> parts = new()
            {
                mine ? $"license: {m.Name.ToLowerInvariant()}, rank {m.RankLevel} (merged with yours)"
                    : "license: not brought over. it belongs to another hunter.\nto bring it, restore that hunter's backup code here first (online play, settings).",
            };
            if (p.SettingsJson != null) parts.Add("settings: controls, looks, sound");
            if (p.Slots.Count > 0) parts.Add($"saves: {p.Slots.Count} file{(p.Slots.Count == 1 ? "" : "s")}");
            string when = m.CreatedUtc == default ? "" : $" from {m.CreatedUtc.ToLocalTime():yyyy-MM-dd HH:mm}";
            popup.Ask($"import this profile{when}?\n\n" + string.Join("\n", parts), yes =>
            {
                if (!yes) return;
                Queue<SlotPlan> conflicts = new(p.Slots.Where(s => s.Action == SlotAction.Conflict));
                Next();

                void Next()
                {
                    if (conflicts.Count == 0)
                    {
                        Finish(popup, p);
                        return;
                    }
                    SlotPlan c = conflicts.Dequeue();
                    string name = c.Slot > 0 ? $"campaign file {c.Slot}" : "the first hunt records";
                    popup.Ask($"{name} is different on this device and in the file.\nthis device: {c.Here}\nthe file: {c.There}\nuse the file's? yes = the file, no = this device.\nthe other one is kept: app, files, replaced files.",
                        take =>
                        {
                            c.UseIncoming = take;
                            Next();
                        });
                }
            });
        }

        private void Finish(MenuPopup popup, ProfileImport p)
        {
            HunterLicense? license = ProfileLicense?.Invoke();
            List<string> log;
            try
            {
                log = ProfilePack.Apply(p, license, _settings, SavesDir!, ProfileDir!, OnlineIdentity.Load(ProfileDir)?.FriendCode);
                log.AddRange(ProfileExtras.Apply(p.SettingsJson, p.SettingsJson, ProfileDir));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or JsonException)
            {
                ProfileLog($"profile: import failed ({ex.Message})");
                popup.Inform($"the profile couldn't be imported: {ex.Message.ToLowerInvariant()}");
                return;
            }
            license?.Save(ProfileDir);
            SaveSettings();
            foreach (string line in log) ProfileLog(line);
            ReloadProfileExtras();
            ProfileImported?.Invoke();
            ShowControlValues();
            int taken = p.Slots.Count(s => s.UseIncoming && s.Action is SlotAction.Take or SlotAction.Conflict);
            popup.Inform("profile imported." + (taken > 0 ? $" {taken} save file{(taken == 1 ? "" : "s")} taken from it." : "")
                // (said only for another hunter's file: this hunter's own device has its friends and card already. Owner 2026-12-15)
                + (ProfilePack.SameHunter(p, OnlineIdentity.Load(ProfileDir)?.FriendCode) ? ""
                    : "\nfriends and your online card come with your backup code (online play)."));
        }
    }
}
