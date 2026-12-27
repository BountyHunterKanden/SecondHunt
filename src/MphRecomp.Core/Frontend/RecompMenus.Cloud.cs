using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using MphRecomp.Online;
using MphRecomp.Profile;

// SECOND HUNT SETTINGS > APP > FILES: CLOUD SAVE (docs/PROFILE_SYNC.md Phase 2, owner 2026-11-17). OFF by default; on, this
// device keeps an encrypted copy of the profile (the pack EXPORT PROFILE writes) on the online hub and syncs with it.
// The syncing is Profile/CloudSync.cs (a worker: a change goes up when it is saved, another device's put is fetched when
// the hub says so) and Profile/CloudMerge.cs (the merge). Here: the row, its boxes, and handing a fetched copy to the
// merge on the menu thread once no box is open.
namespace MphRecomp.Frontend
{
    public sealed partial class RecompMenus
    {
        private bool _cloudBusy;

        private RowModel CloudSaveRow() => new()
        {
            Label = "cloud save",
            Description = CloudSaveOffHint,
            Describe = CloudSaveStatusHint,
            Value = () => _settings.CloudSave ? "ON" : "OFF",
            Step = _ => ToggleCloudSave(),
            Disabled = () => _inPause || _cloudBusy || _profileBusy
        };

        // each value's own hint (owner 2026-12-15 "Yes, fix all three": a hint describes only the value the row is on)
        private const string CloudSaveOffHint = "nothing is sent to the online server: your license, settings and campaign files stay on this device.";

        private const string CloudSaveOnHint = "an encrypted copy of your license, settings and campaign files is kept on the online server and synced with your other devices that have this on, as you change them.";
        private string _cloudStatus = "";
        private long _cloudStatusTick;

        // on: where the sync stands first (asked once a second: it reads the identity file), then what it does
        private string CloudSaveStatusHint()
        {
            if (!_settings.CloudSave) return CloudSaveOffHint;
            if (CloudSync.Current is not CloudSync cloud) return CloudSaveOnHint;
            long now = Environment.TickCount64;
            if (_cloudStatus == "" || now - _cloudStatusTick >= 1000)
            {
                _cloudStatus = cloud.Status();
                _cloudStatusTick = now;
            }
            return _cloudStatus + "\n" + CloudSaveOnHint;
        }

        // RESTORE took a backup code (OnlineMenus.Settings.cs): say so, and when that hunter has a cloud save, offer it
        // here in the same box, so moving to a new device is one flow (the code, then one yes) and not a second trip
        // to APP > FILES
        private void RestoredCloudOffer()
        {
            const string done = "done.\n\nthis device plays as that hunter now.";
            CloudSync? cloud = CloudSync.Current;
            MenuPopup? popup = Import.Popup;
            if (popup == null) return;
            if (cloud == null || !cloud.Allowed || _settings.CloudSave || _cloudBusy)
            {
                popup.Inform(done); // (cloud save already on: the pull asks by itself)
                return;
            }
            _cloudBusy = true;
            bool stopped = false;
            popup.BusyCancel("looking for that hunter's cloud save...", () =>
            {
                stopped = true;
                Import.Popup?.Close();
                CloudNotice(done);
            });
            Task.Run(async () =>
            {
                ProfileManifest? there = null;
                try
                {
                    CloudSync.Pulled pulled = await cloud.FetchAsync();
                    if (pulled.Plain != null) there = ProfilePack.Read(new MemoryStream(pulled.Plain)).Manifest;
                }
                catch (Exception ex)
                {
                    Console.Error.WriteLine($"cloud save: no offer after restore ({ex.GetType().Name}: {ex.Message})");
                }
                _profilePosted.Enqueue(() =>
                {
                    _cloudBusy = false;
                    if (stopped) return;
                    Import.Popup?.Close();
                    if (there == null)
                    {
                        CloudNotice(done);
                        return;
                    }
                    string when = there.CreatedUtc == default ? "" : $" from {there.CreatedUtc.ToLocalTime():yyyy-MM-dd HH:mm}";
                    CloudAsk($"this device plays as that hunter now.\n\nit has a cloud save{when} ({there.Name.ToLowerInvariant()}, rank {there.RankLevel}).\nbring it here and keep this device in sync? its settings replace these; you're asked about any campaign file both have.",
                        yes =>
                        {
                            if (!yes) return;
                            _settings.CloudSave = true;
                            SaveSettings();
                            cloud.Restart(agreed: true);
                            ProfileLog("cloud save: on (offered after restore)");
                        }, evenOff: true);
                });
            });
        }

        private void ToggleCloudSave()
        {
            CloudSync? cloud = CloudSync.Current;
            MenuPopup? popup = Import.Popup;
            if (cloud == null || popup == null)
            {
                popup?.Inform(FrontendSession.WorkInProgressText);
                return;
            }
            if (!_settings.CloudSave)
            {
                if (!CloudSeal.Available)
                {
                    popup.Inform("this device can't encrypt a cloud save.");
                    return;
                }
                // (a player who never went online has no hunter yet: the cloud save is kept under one, so it is made now;
                // its backup code is in online play > settings, as always)
                OnlineIdentity.LoadOrCreate(cloud.ProfileDir);
                if (ProfileLicense?.Invoke() is HunterLicense mine)
                {
                    mine.EnsureProfileDevice(); // (this device's share of the play counters goes by it)
                    mine.Save(cloud.ProfileDir);
                }
                _settings.CloudSave = true;
                SaveSettings();
                cloud.Restart();
                ProfileLog("cloud save: on");
                return;
            }
            _settings.CloudSave = false;
            SaveSettings();
            cloud.Stop();
            ProfileLog("cloud save: off");
            CloudAsk("cloud save is off on this device.\nalso delete the copy on the server? (cloud save turns off on your other devices too; each keeps its own files)", yes =>
            {
                if (!yes) return;
                _cloudBusy = true;
                Task.Run(async () =>
                {
                    string? error = null;
                    try
                    {
                        await cloud.DeleteAsync();
                    }
                    catch (Exception ex)
                    {
                        error = ex is OnlineException oe ? oe.Message : "no connection";
                    }
                    _profilePosted.Enqueue(() =>
                    {
                        _cloudBusy = false;
                        if (error != null) ProfileLog($"cloud save: delete failed ({error})");
                        CloudNotice(error == null ? "the cloud copy is deleted." : $"the cloud copy couldn't be deleted: {error.ToLowerInvariant()}");
                    });
                });
            }, evenOff: true);
        }

        // A cloud save message stays until the player has dismissed it: a page change closes any open box without its
        // callback (FrontendSession's Redirect), and the start-up screens change page by themselves, so the box was gone
        // before it could be read (owner 2026-12-14). It is shown again on the next page until it is answered.
        private string? _cloudNotice;
        private void CloudNotice(string text) => _cloudNotice = text;

        // a cloud save question (the first sync, a file changed on both sides, RESTORE's offer, "also delete the copy?"):
        // asked again until it is answered, for the same reason. EvenOff: it is still asked with CLOUD SAVE off (the
        // offer to turn it on, the question that follows turning it off); a sync's own question is dropped then.
        private (string Text, Action<bool> Answered, bool EvenOff)? _cloudAsk;
        private void CloudAsk(string text, Action<bool> answered, bool evenOff = false) => _cloudAsk = (text, answered, evenOff);

        // every menu frame. The syncing itself is CloudSync's worker (a change goes up when it is saved; another device's
        // put is fetched when the hub says so). Here: the boxes, and merging a fetched copy once nothing else is on screen.
        private void TickCloud()
        {
            CloudSync? cloud = CloudSync.Current;
            if (cloud != null && _settings.CloudSave)
            {
                // (the license names this device's share of the play counters by a device id: made and saved here, on the
                // license's own thread, when the worker finds the file without one)
                if (ProfileLicense?.Invoke() is HunterLicense mine && (mine.ProfileDevice == "" || cloud.TakeNeedsDevice()))
                {
                    mine.EnsureProfileDevice();
                    mine.Save(cloud.ProfileDir);
                }
                if (cloud.TakeNotice() is string said) CloudNotice(said);
            }
            if (_cloudNotice is string notice && !_inPause && Import.Popup is { IsOpen: false } box)
            {
                box.Inform(notice, () => _cloudNotice = null);
                return;
            }
            if (_cloudAsk is { } ask)
            {
                if (!ask.EvenOff && (cloud == null || !_settings.CloudSave)) _cloudAsk = null; // (turned off meanwhile: nothing to ask)
                else if (!_inPause && Import.Popup is { IsOpen: false } q)
                {
                    q.Ask(ask.Text, yes =>
                    {
                        _cloudAsk = null;
                        ask.Answered(yes);
                    });
                }
                return; // (no merge while a question waits)
            }
            if (cloud == null || !_settings.CloudSave || _cloudBusy || _profileBusy || _inPause || Import.Popup is not { IsOpen: false }) return;
            if (ProfileLicense?.Invoke() == null || SavesDir == null) return;
            if (cloud.TakePulled() is not CloudSync.Pulled pulled) return;
            CloudMerge.Run(cloud, pulled, new CloudMerge.Host
            {
                License = () => ProfileLicense?.Invoke(),
                Settings = _settings,
                SaveSettings = SaveSettings,
                SavesDir = SavesDir,
                ProfileDir = cloud.ProfileDir,
                Log = ProfileLog,
                Notice = CloudNotice,
                Ask = (text, answered) => CloudAsk(text, answered),
                TurnOff = () =>
                {
                    _settings.CloudSave = false;
                    SaveSettings();
                },
                Applied = () =>
                {
                    ReloadProfileExtras();
                    ProfileImported?.Invoke();
                    ShowControlValues();
                },
            });
        }
    }
}
