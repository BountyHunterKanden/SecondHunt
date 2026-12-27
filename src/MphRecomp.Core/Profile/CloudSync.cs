using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using MphRecomp.Config;
using MphRecomp.Frontend;
using MphRecomp.Online;

namespace MphRecomp.Profile
{
    // CLOUD SAVE (docs/PROFILE_SYNC.md Phase 2): this device's side of the hub's sealed profile copy (Online/CloudSave.cs).
    //
    // One mechanism (2026-12-14, the owner: "EVERY setting should be synced RIGHT away when its changed ... saved
    // campaigns should get synced right away ... not be retrying over and over"):
    //  - Every save of synced data calls CloudSync.Changed (the save calls themselves: RecompSettings.Save,
    //    HunterLicense.Save, CampaignSaves, the small profile files). There are no "sync points" and no delay.
    //  - One worker (Loop) wakes on that signal. It reads the FILES (not the game's live objects: no clash with the menus'
    //    thread, no cost to a frame), and when their ContentHash isn't what was last put, packs, seals and puts them.
    //    Changes made while a put is on its way go up as one put right after it. Every BackstopMs it also looks at the
    //    files' sizes and times, so a writer nobody hooked still goes up within that time.
    //  - While CLOUD SAVE is on and the game is in front, the worker holds one cloud-only connection to the hub and
    //    watches the copy (CloudWatchReq, server 0.13.5): a put from another device arrives as a CloudChangedEvent, the
    //    worker fetches it at once, and the menus merge it (CloudMerge, on their thread: it changes the live license and
    //    settings and may ask). No polling, no pull timer.
    //  - No retry loops. A put is tried once; a conflict is a pull; the hub's "too soon" (not met in practice: the game
    //    paces itself inside the limit) waits that limit out. The one thing waited on is a named cause, no connection:
    //    the worker reconnects (2 s, doubling to 30 s) while the game is in front, the CLOUD SAVE row says so, and the
    //    player gets one box when changes are waiting on it.
    // cloud_save.json in the profile folder keeps the last synced rev and what was in it; never in a pack.
    public sealed class CloudSync
    {
        public const string StateFile = "cloud_save.json";
        // puts this device may make close together, then one every PutRefillMs (inside the hub's limit for the hunter,
        // CloudSaveRules: 30 then one a second). A put takes one round trip and changes made meanwhile ride in the next,
        // so a player changing settings one after another never waits on this; a slider dragged for many seconds ends
        // at one put a second, its last value up within that second.
        public const int PutBucket = 20, PutRefillMs = 1000;
        public const int MaxMergePutsInRow = 4;

        // the app's one (FrontendSession sets it up)
        public static CloudSync? Current { get; set; }

        // (a delegate and not a list: the replay keyframes compare the statics and leave hooks out, ReplayCheckpoints.cs)
        private static Action<string>? s_changed;

        // THE signal: something synced was just saved (every save call of synced data ends here). Any thread; cheap:
        // it sets a flag and wakes the worker, which does the reading and the sending.
        public static void Changed(string what) => s_changed?.Invoke(what);

        // (-cloudsavetest: every writer of synced data must raise the signal)
        public static event Action<string>? Signal
        {
            add => s_changed += value;
            remove => s_changed -= value;
        }

        private readonly string _profileDir, _savesDir;
        private readonly string? _settingsPath;
        private readonly Func<HunterLicense?> _license;
        private readonly Func<RecompSettings?> _settings;
        private readonly Func<Uri> _server;
        private readonly string _app;
        private readonly object _lock = new();
        private readonly SemaphoreSlim _wake = new(0, 1);
        private readonly ManualResetEventSlim _idle = new(true);
        private CloudSyncState _state;

        // ---- the worker's own (only Loop touches these) ----
        private OnlineClient? _link;
        private string _linkCode = "";
        private long _remoteRev = -1; // the rev the hub has, as last heard (-1: not heard this connection)
        private long _nextConnectTick, _lastPingTick, _notBeforeTick, _offlineSince;
        private int _connectFailures;
        private string _lastSig = "";
        private double _tokens = PutBucket;
        private long _tokenTick = Environment.TickCount64;
        private int _retryInMs;
        private int _mergePuts;
        private long _mergePutTick;
        private bool _connectedOnce;

        // ---- shared (under _lock) ----
        private bool _dirty = true; // (app start: look at the files once)
        private string _what = "app start";
        private long _changedTick;
        private Pulled? _pulled; // fetched, waiting for the menus to merge it
        private bool _merging; // the menus have it: nothing is put until they are done
        private long _mergeFailedRev = -1;
        private bool _adoptPut;
        private bool _unsynced;
        private bool _held; // the copy there is from a newer game: nothing put over it this run
        private bool _stopped; // a named stop for this run (the day's limit, a merge loop)
        private bool _oldServer;
        private bool _needsDevice;
        private string? _lastNeutral; // ProfilePack.NeutralHash at the last put or pull this run (the log's "changed:")
        private string? _lastError;
        private string? _notice;
        private bool _offlineNoticed;
        private bool _firstSyncAgreed;
        private bool _foreground = true;
        private long _backgroundTick;
        private bool _relink;
        private bool _closed;
        private int _puts, _pulls;
        private long _lastPutMs, _lastHeardMs;

        // tests: how often the files are looked at with no signal (the backstop), and how long a paused app keeps its link
        public int BackstopMs { get; set; } = 2000;
        public int BackgroundGraceMs { get; set; } = 5000;
        public int PingMs { get; set; } = 20_000;

        public CloudSync(string profileDir, string savesDir, string? settingsPath, Func<HunterLicense?> license,
            Func<RecompSettings?> settings, Func<Uri> server, string app)
        {
            _profileDir = profileDir;
            _savesDir = savesDir;
            _settingsPath = settingsPath;
            _license = license;
            _settings = settings;
            _server = server;
            _app = app;
            _state = LoadState(profileDir);
            s_changed += Wake;
            PlayerMutes.MutesSaved = () => Changed("the mute list saved"); // (Online/ is compiled by the server too: a hook)
            Task.Run(Loop);
        }

        // (public builds too since 0.7.0; a hub older than cloud save answers that it has none yet)
        public bool Allowed => CloudSeal.Available;
        public bool Enabled => Allowed && _settings()?.CloudSave == true;
        public string SavesDir => _savesDir;
        public string ProfileDir => _profileDir;
        // the last synced settings (the merge's base) and save hashes (Plan's "seen"), and rev
        public string? SettingsBase { get { lock (_lock) return _state.SettingsBase; } }
        public IReadOnlyDictionary<string, string> Hashes { get { lock (_lock) return new Dictionary<string, string>(_state.Hashes); } }
        public long Rev { get { lock (_lock) return _state.Rev; } }
        public DateTime SyncedUtc { get { lock (_lock) return _state.SyncedUtc; } }
        public string? LastError { get { lock (_lock) return _lastError; } }
        public bool Held { get { lock (_lock) return _held; } }
        // tests and the log: how many puts and pulls this run, how long the last put took, and how long after the hub's
        // event the last pull was in hand
        public int Puts => Volatile.Read(ref _puts);
        public int Pulls => Volatile.Read(ref _pulls);
        public long LastPutMs => Interlocked.Read(ref _lastPutMs);
        public long LastHeardMs => Interlocked.Read(ref _lastHeardMs);
        public bool Linked => _link is { Connected: true };
        // nothing here is waiting to go up, and nothing fetched is waiting to be merged
        public bool InStep { get { lock (_lock) return !_unsynced && !_dirty && _pulled == null && !_merging; } }
        public bool Unsynced { get { lock (_lock) return _unsynced || _dirty; } }

        // The record in cloud_save.json belongs to one hunter (its friend code). RESTORE or DELETE ONLINE PROFILE gives this
        // device another: the record starts over, so the first sync with that hunter's copy asks, nothing sealed for the
        // old one goes up, and an equal rev isn't taken for "in sync". A record from before the code was kept is this
        // hunter's. True when it started over. (under no lock)
        private bool SameHunter(OnlineIdentity id)
        {
            lock (_lock)
            {
                if (_state.Code == id.FriendCode) return true;
                if (_state.Code == "")
                {
                    _state.Code = id.FriendCode;
                    SaveState();
                    return true;
                }
                _state = new CloudSyncState { Code = id.FriendCode };
                ResetRun();
                SaveState();
            }
            Log("cloud save: this device plays as another hunter now: its sync record starts over");
            return false;
        }

        // (under _lock) a new record: nothing fetched, held or stopped carries over
        private void ResetRun()
        {
            _pulled = null;
            _merging = false;
            _mergeFailedRev = -1;
            _adoptPut = false;
            _held = false;
            _stopped = false;
            _lastError = null;
            _dirty = true;
            _relink = true;
        }

        // RESTORE took a backup code, or the online profile was deleted (OnlineMenus.Settings.cs): the next sync is a first one
        public void IdentityChanged()
        {
            if (OnlineIdentity.Load(_profileDir) is OnlineIdentity id)
            {
                SameHunter(id);
            }
            else
            {
                lock (_lock)
                {
                    _state = new CloudSyncState();
                    ResetRun();
                    SaveState();
                }
            }
            Release();
        }

        // ---- signals ----

        private void Wake(string what)
        {
            lock (_lock)
            {
                _dirty = true;
                _what = what;
                if (_changedTick == 0) _changedTick = Environment.TickCount64;
                _idle.Reset();
            }
            Release();
        }

        private void Release()
        {
            try
            {
                if (_wake.CurrentCount == 0) _wake.Release();
            }
            catch (SemaphoreFullException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
        }

        // the main hub connection came up (OnlineMenus): if the hub was too old for cloud save before, look again
        public void HubConnected(bool supported)
        {
            lock (_lock)
            {
                if (supported && _oldServer)
                {
                    _oldServer = false;
                    _lastError = null;
                }
            }
            Release();
        }

        // RESTORE's offer was taken (RecompMenus.Cloud.cs): the first sync doesn't ask "sync with it?" again
        public bool TakeFirstSyncAgreed()
        {
            lock (_lock)
            {
                bool agreed = _firstSyncAgreed;
                _firstSyncAgreed = false;
                return agreed;
            }
        }

        // the app left the screen (Android's pause): what's waiting goes up now, and the connection is let go a little
        // later (another of the app's screens opening is a pause and a resume: the grace keeps the link through it).
        // Android cuts a background app's network at once under battery saver, so nothing is expected of it after that.
        // (no wait here: this runs on Android's UI thread at every screen change)
        public void Background(string why)
        {
            lock (_lock)
            {
                _foreground = false;
                _backgroundTick = Environment.TickCount64;
            }
            if (Enabled) Wake(why);
        }

        // back in front: connect again at once (the hub answers with the rev there, so what another device saved
        // meanwhile comes in right away)
        public void Foreground()
        {
            lock (_lock)
            {
                if (!_foreground && Environment.TickCount64 - _backgroundTick > BackgroundGraceMs) _relink = true;
                _foreground = true;
                _dirty = true;
            }
            _nextConnectTick = 0;
            Release();
        }

        // look at the files now and wait a little for the put (the app quitting)
        public void Flush(string why, int waitMs = 3000)
        {
            if (!Enabled) return;
            Wake(why);
            try
            {
                _idle.Wait(waitMs);
            }
            catch (ObjectDisposedException)
            {
            }
        }

        // the app is quitting: a last look, then the connection is closed
        public void Close(string why, int waitMs = 3000)
        {
            Flush(why, waitMs);
            lock (_lock) _closed = true;
            s_changed -= Wake;
            Release();
        }

        // ---- the worker ----

        private async Task Loop()
        {
            while (true)
            {
                bool closed;
                lock (_lock) closed = _closed;
                if (closed)
                {
                    await CloseLink();
                    _idle.Set();
                    return;
                }
                _retryInMs = 0;
                try
                {
                    await Step();
                }
                catch (Exception ex)
                {
                    // (not expected: each part names its own failures) said once, the link dropped, tried again from clean
                    Fail($"cloud save: {ex.GetType().Name}: {ex.Message}");
                    await CloseLink();
                }
                bool again;
                lock (_lock)
                {
                    again = _dirty && _retryInMs == 0;
                    if (!again) _idle.Set(); // (Flush waits on this: set under the lock Wake resets it in)
                }
                if (again) continue;
                int wait = _retryInMs > 0 ? Math.Min(_retryInMs, BackstopMs) : BackstopMs;
                try
                {
                    await _wake.WaitAsync(wait);
                }
                catch (ObjectDisposedException)
                {
                    return;
                }
            }
        }

        private async Task Step()
        {
            long now = Environment.TickCount64;
            bool held, old, stopped, foreground, relink;
            long backgroundTick;
            lock (_lock)
            {
                (held, old, stopped, foreground, backgroundTick, relink) = (_held, _oldServer, _stopped, _foreground, _backgroundTick, _relink);
                _relink = false;
            }
            if (relink) await CloseLink();
            if (!Enabled || held || old || stopped)
            {
                await CloseLink();
                lock (_lock) _dirty = false;
                return;
            }
            OnlineIdentity? id = OnlineIdentity.Load(_profileDir);
            if (id == null)
            {
                lock (_lock) _dirty = false;
                return; // (none yet: CLOUD SAVE's row makes one when it is turned on)
            }
            if (!SameHunter(id) || _link != null && _linkCode != id.FriendCode) await CloseLink();

            // 1. what this device has that isn't up yet
            CheckLocal();

            if (!foreground && now - backgroundTick > BackgroundGraceMs)
            {
                await CloseLink(); // (off the screen: Foreground connects again)
                return;
            }

            // 2. the one connection
            if (_link is not { Connected: true })
            {
                await CloseLink();
                if (now < _nextConnectTick)
                {
                    _retryInMs = (int)Math.Max(50, _nextConnectTick - now);
                    return;
                }
                if (!await Connect(id)) return;
            }
            else if (now - _lastPingTick >= PingMs)
            {
                // (a link that died quietly, a phone changing networks, shows here and not at the next change)
                _lastPingTick = now;
                try
                {
                    await _link!.RequestAsync<OkMsg>(new PingReq());
                }
                catch (Exception ex) when (IsConnectionLoss(ex))
                {
                    await CloseLink();
                    _retryInMs = 50;
                    return;
                }
            }
            OnlineClient link = _link!;

            // 3. what the hub said meanwhile
            long heardTick = 0;
            while (link.Events.TryDequeue(out OnlineMsg? ev))
            {
                if (ev is CloudChangedEvent changed && changed.Rev != _remoteRev)
                {
                    _remoteRev = changed.Rev;
                    heardTick = Environment.TickCount64;
                }
            }

            // 4. another device's copy: fetch it for the menus to merge
            long rev;
            lock (_lock)
            {
                if (_pulled != null || _merging) return; // (nothing is put until the merge is done)
                rev = _state.Rev;
                if (_remoteRev != rev && _remoteRev == _mergeFailedRev) return; // (said already; a new rev there tries again)
            }
            if (_remoteRev != rev)
            {
                Pulled? pulled = await Fetch(link, id);
                if (pulled == null) return;
                if (heardTick != 0) Interlocked.Exchange(ref _lastHeardMs, Environment.TickCount64 - heardTick);
                Interlocked.Increment(ref _pulls);
                lock (_lock) _pulled = pulled;
                PulledReady?.Invoke();
                return;
            }

            // 5. this device's changes
            bool unsynced;
            lock (_lock) unsynced = _unsynced;
            if (unsynced) await Put(link, id);
        }

        // the menus may be told a copy is waiting (tests drive their merge from it); they also ask each frame (TakePulled)
        public event Action? PulledReady;

        // the synced files' names, sizes and times: a change nobody signalled shows here
        private string StatSignature()
        {
            StringBuilder sb = new();
            void Add(string path)
            {
                try
                {
                    FileInfo f = new(path);
                    if (f.Exists) sb.Append(f.Name).Append(':').Append(f.Length).Append(':').Append(f.LastWriteTimeUtc.Ticks).Append(';');
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                }
            }
            Add(Path.Combine(_profileDir, HunterLicense.FileName));
            if (_settingsPath != null) Add(_settingsPath);
            foreach (string file in ProfileExtras.FileNames()) Add(Path.Combine(_profileDir, file));
            foreach (string path in ProfilePack.SyncedSavePaths(_savesDir)) Add(path);
            return sb.ToString();
        }

        private (HunterLicense? License, RecompSettings? Settings) ReadFiles()
        {
            HunterLicense? license = HunterLicense.ReadForSync(_profileDir);
            RecompSettings? settings = _settingsPath != null ? RecompSettings.ReadForSync(_settingsPath) : _settings();
            return (license, settings);
        }

        private void CheckLocal()
        {
            string sig = StatSignature();
            bool dirty;
            lock (_lock)
            {
                dirty = _dirty;
                _dirty = false;
                if (!dirty && sig == _lastSig) return;
                if (!dirty)
                {
                    _what = "a file changed on disk";
                    if (_changedTick == 0) _changedTick = Environment.TickCount64;
                }
            }
            _lastSig = sig;
            try
            {
                string hash;
                lock (ProfilePack.FileGate) // (no save moves a file into place under this read)
                {
                    (HunterLicense? license, RecompSettings? settings) = ReadFiles();
                    if (settings == null) return;
                    if (license == null || license.ProfileDevice == "")
                    {
                        lock (_lock) _needsDevice = true; // (the menus give the license its device id and save it: TickCloud)
                        return;
                    }
                    hash = ProfilePack.ContentHash(license, settings, _savesDir, _profileDir);
                }
                lock (_lock)
                {
                    _unsynced = hash != _state.PushedHash;
                    if (!_unsynced) _changedTick = 0;
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                // (a file being written this instant: the writer's own signal, or the backstop, looks again)
                _lastSig = "";
                _retryInMs = 200;
            }
        }

        private static bool IsConnectionLoss(Exception ex) => ex is IOException or System.Net.WebSockets.WebSocketException or TimeoutException
            or OperationCanceledException or System.Net.Http.HttpRequestException or System.Net.Sockets.SocketException
            || ex is OnlineException { Code: "disconnected" or "timeout" };

        private async Task<bool> Connect(OnlineIdentity id)
        {
            long now = Environment.TickCount64;
            OnlineClient? c = null;
            try
            {
                string name = OnlineNames.Clean(_license()?.Name);
                using CancellationTokenSource cts = new(TimeSpan.FromSeconds(15));
                c = await OnlineClient.ConnectAsync(_server(), id, name, _app, cts.Token, cloudOnly: true);
                if (!CloudSaveRules.Supported(c))
                {
                    string version = c.ServerVersion;
                    await c.DisposeAsync();
                    lock (_lock) _oldServer = true;
                    Fail($"cloud save: the online server doesn't have cloud save yet (it is {version}, cloud save needs {CloudWatchReq.SinceServer})");
                    return false;
                }
                c.EventReceived += _ => Release();
                CloudWatchMsg watch = await c.RequestAsync<CloudWatchMsg>(new CloudWatchReq());
                _link = c;
                _linkCode = id.FriendCode;
                _remoteRev = watch.Rev;
                _lastPingTick = now;
                _connectFailures = 0;
                _offlineSince = 0;
                lock (_lock)
                {
                    if (_lastError?.StartsWith("cloud save: no connection", StringComparison.Ordinal) == true) _lastError = null;
                }
                long rev = Rev;
                if (!_connectedOnce || watch.Rev != rev) Log($"cloud save: connected (the copy there is rev {watch.Rev}, this device has rev {rev})");
                _connectedOnce = true;
                return true;
            }
            catch (OnlineException ex) when (!IsConnectionLoss(ex))
            {
                if (c != null) await c.DisposeAsync();
                Fail($"cloud save: refused ({ex.Code}: {ex.Message})");
                _nextConnectTick = now + 60_000; // (banned, or the hub restarting: not a thing to hammer at)
                _retryInMs = 60_000;
                return false;
            }
            catch (Exception ex) when (IsConnectionLoss(ex))
            {
                if (c != null) await c.DisposeAsync();
                // the named cause: no connection. Tried again while the game is in front, 2 s then doubling to 30 s.
                if (_offlineSince == 0) _offlineSince = now;
                int delay = Math.Min(30_000, 2000 << Math.Min(_connectFailures, 4));
                _connectFailures++;
                _nextConnectTick = Environment.TickCount64 + delay;
                _retryInMs = delay;
                bool waiting;
                lock (_lock) waiting = _unsynced;
                Fail(waiting ? "cloud save: no connection. your changes are kept on this device and go up when it is back"
                    : "cloud save: no connection. it syncs when it is back");
                lock (_lock)
                {
                    if (waiting && !_offlineNoticed && Environment.TickCount64 - _offlineSince >= 6000)
                    {
                        _offlineNoticed = true;
                        _notice = "cloud save can't reach the online server.\nyour changes are kept on this device and go up by themselves when the connection is back.";
                    }
                }
                return false;
            }
        }

        private async Task CloseLink()
        {
            OnlineClient? c = _link;
            _link = null;
            _remoteRev = -1;
            if (c == null) return;
            try
            {
                await c.DisposeAsync();
            }
            catch (Exception)
            {
            }
        }

        // Newer: sealed by a newer game than this one knows (left alone, as a pack from a newer game is)
        public sealed record Pulled(long Rev, byte[]? Plain, bool Empty, bool Unopenable, bool Newer = false);

        private static Pulled Open(OnlineIdentity id, CloudSaveMsg m)
        {
            if (m.Blob == "") return new Pulled(m.Rev, null, true, false);
            byte[]? plain;
            bool newer = false;
            try
            {
                byte[] blob = Convert.FromBase64String(m.Blob);
                newer = blob.Length > 0 && blob[0] > CloudSaveRules.BlobVersion;
                plain = newer ? null : CloudSeal.Open(id, blob);
            }
            catch (FormatException)
            {
                plain = null;
            }
            return new Pulled(m.Rev, plain, false, plain == null && !newer, newer);
        }

        private async Task<Pulled?> Fetch(OnlineClient link, OnlineIdentity id)
        {
            try
            {
                CloudSaveMsg m = await link.RequestAsync<CloudSaveMsg>(new CloudGetReq());
                _remoteRev = m.Rev;
                return Open(id, m);
            }
            catch (OnlineException ex) when (!IsConnectionLoss(ex))
            {
                Fail($"cloud save: refused ({ex.Code}: {ex.Message})");
                lock (_lock) _stopped = true;
                return null;
            }
            catch (Exception ex) when (IsConnectionLoss(ex))
            {
                await CloseLink(); // (the next step connects again and hears the rev there)
                _retryInMs = 50;
                return null;
            }
        }

        // (CLOUD SAVE is off: RESTORE's offer looks at the hunter's copy before turning it on) one short connection
        public async Task<Pulled> FetchAsync()
        {
            OnlineIdentity id = OnlineIdentity.Load(_profileDir) ?? throw new OnlineException("no_identity", "no online identity yet");
            SameHunter(id);
            await using OnlineClient c = await ConnectOnceAsync(id);
            return Open(id, await c.RequestAsync<CloudSaveMsg>(new CloudGetReq()));
        }

        private bool TakeToken()
        {
            long now = Environment.TickCount64;
            _tokens = Math.Min(PutBucket, _tokens + (now - _tokenTick) / (double)PutRefillMs);
            _tokenTick = now;
            if (_tokens < 1)
            {
                _retryInMs = (int)Math.Max(50, (1 - _tokens) * PutRefillMs);
                return false;
            }
            _tokens -= 1;
            return true;
        }

        private sealed record PutPlan(string Hash, string Why, long BaseRev, long ChangedTick, byte[] Blob, string Neutral, string Changed,
            Dictionary<string, string> SaveHashes, string PickedSettings);

        // what a put sends, read from the files (under ProfilePack.FileGate: no save moves a file into place meanwhile).
        // null: nothing to put, or not now (_retryInMs says when).
        private PutPlan? Prepare(OnlineIdentity id, long now)
        {
            (HunterLicense? license, RecompSettings? settings) = ReadFiles();
            if (license == null || settings == null || license.ProfileDevice == "") return null;
            string hash, why;
            long baseRev, changedTick;
            bool afterMerge;
            Dictionary<string, string> deleted;
            try
            {
                hash = ProfilePack.ContentHash(license, settings, _savesDir, _profileDir);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                _retryInMs = 200;
                return null;
            }
            lock (_lock)
            {
                if (hash == _state.PushedHash)
                {
                    _unsynced = false;
                    _changedTick = 0;
                    return null;
                }
                afterMerge = _adoptPut;
                why = afterMerge ? "after a pull" : _what;
            }
            // two devices answering each other's puts with nothing new of the player's between them is a bug, not a
            // sync: stopped and said, never left running (2026-12-14: that used up the hunter's allowance)
            if (afterMerge)
            {
                _mergePuts = now - _mergePutTick < 60_000 ? _mergePuts + 1 : 1;
                _mergePutTick = now;
                if (_mergePuts > MaxMergePutsInRow)
                {
                    lock (_lock) _stopped = true;
                    Fail("cloud save: stopped. this device and another kept sending each other the same save; nothing is lost. restart second hunt to sync again");
                    return null;
                }
            }
            else
            {
                _mergePuts = 0;
            }
            if (!TakeToken()) return null;
            byte[] blob;
            string neutral, changed;
            Dictionary<string, string> saveHashes;
            string pickedSettings;
            try
            {
                // (for the log: what this put holds that the last one, or the copy pulled, didn't)
                neutral = ProfilePack.NeutralHash(license, settings, _savesDir, _profileDir);
                lock (_lock)
                {
                    changed = _lastNeutral == null ? "first this run"
                        : neutral == _lastNeutral ? "only this device's own license fields (when saved, shares)"
                        : ProfilePack.NeutralDiff(neutral, _lastNeutral);
                    // a save synced before and gone from this device now was deleted here: the pack says so, so the other
                    // devices delete it too instead of putting it back (a file back in its place ends that)
                    foreach (var kv in _state.Hashes)
                    {
                        if (!File.Exists(Path.Combine(_savesDir, kv.Key))) _state.Deleted[kv.Key] = kv.Value;
                    }
                    foreach (string file in new List<string>(_state.Deleted.Keys))
                    {
                        if (File.Exists(Path.Combine(_savesDir, file))) _state.Deleted.Remove(file);
                    }
                    deleted = new Dictionary<string, string>(_state.Deleted);
                    baseRev = _state.Rev;
                    changedTick = _changedTick;
                }
                using MemoryStream ms = new();
                ProfilePack.WriteTo(ms, license, settings, _savesDir, Update.UpdateHost.AppVersion, id.FriendCode, deleted, _profileDir);
                byte[] plain = ms.ToArray();
                if (plain.Length + CloudSaveRules.MinBlob > CloudSaveRules.MaxBlob)
                {
                    Fail($"cloud save: the profile is too big for the cloud ({plain.Length / 1024} KB)");
                    lock (_lock) _unsynced = false; // (said; a change tries again)
                    return null;
                }
                blob = CloudSeal.Seal(id, plain);
                saveHashes = ProfilePack.SaveHashes(_savesDir);
                pickedSettings = ProfileSettingsKeys.Pick(settings, _profileDir);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                _retryInMs = 200; // (a file being written this instant)
                return null;
            }
            return new PutPlan(hash, why, baseRev, changedTick, blob, neutral, changed, saveHashes, pickedSettings);
        }

        private async Task Put(OnlineClient link, OnlineIdentity id)
        {
            long now = Environment.TickCount64;
            if (now < _notBeforeTick)
            {
                _retryInMs = (int)(_notBeforeTick - now);
                return;
            }
            PutPlan? plan;
            lock (ProfilePack.FileGate) plan = Prepare(id, now);
            if (plan == null) return;
            (string hash, string why, long baseRev, long changedTick, byte[] blob, string neutral, string changed,
                Dictionary<string, string> saveHashes, string pickedSettings) = plan;
            Stopwatch sw = Stopwatch.StartNew();
            try
            {
                CloudPutMsg r = await link.RequestAsync<CloudPutMsg>(new CloudPutReq { BaseRev = baseRev, Blob = Convert.ToBase64String(blob) });
                long ms = sw.ElapsedMilliseconds;
                long sinceChange = changedTick == 0 ? ms : Environment.TickCount64 - changedTick;
                if (r.Done)
                {
                    lock (_lock)
                    {
                        _state.Rev = r.Rev;
                        _state.PushedHash = hash;
                        _state.Hashes = saveHashes;
                        _state.SettingsBase = pickedSettings;
                        _state.SyncedUtc = DateTime.UtcNow;
                        _state.LastPutUnix = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
                        _lastNeutral = neutral;
                        _lastError = null;
                        _unsynced = false;
                        _adoptPut = false;
                        _changedTick = _dirty ? Environment.TickCount64 : 0;
                        SaveState();
                    }
                    _remoteRev = r.Rev;
                    Interlocked.Exchange(ref _lastPutMs, sinceChange);
                    Interlocked.Increment(ref _puts);
                    Log($"cloud save: put rev {r.Rev} ({why}; changed: {changed}; {blob.Length / 1024} KB, {ms} ms, {sinceChange} ms after the change)");
                }
                else
                {
                    _remoteRev = r.Rev; // (the next step fetches it; the menus merge; then this device's change goes up)
                    Log($"cloud save: the cloud has rev {r.Rev} (this device had {baseRev}): getting it first");
                    _retryInMs = 1;
                }
            }
            catch (OnlineException ex) when (!IsConnectionLoss(ex))
            {
                switch (ex.Code)
                {
                case "too_soon":
                    // (the hub's limit, shared by this hunter's devices: not met by a player's own changes)
                    _notBeforeTick = Environment.TickCount64 + 1500;
                    _retryInMs = 1500;
                    Log($"cloud save: put waits 1.5 s ({why}): too many close together for this hunter");
                    break;
                case "too_many":
                    lock (_lock) _stopped = true;
                    Fail("cloud save: the server's limit of saves for today is used up. your changes are kept on this device and go up tomorrow");
                    break;
                case "no_matches":
                    lock (_lock) _stopped = true;
                    Fail("cloud save: the server is full for new players right now; it starts after your first online match");
                    break;
                default:
                    lock (_lock) _stopped = true;
                    Fail($"cloud save: refused ({ex.Code}: {ex.Message})");
                    break;
                }
            }
            catch (Exception ex) when (IsConnectionLoss(ex))
            {
                await CloseLink(); // (the change stays waiting; the next step connects again: the named cause, no connection)
                _retryInMs = 50;
            }
        }

        // ---- the menus' side (RecompMenus.Cloud.cs, CloudMerge) ----

        // a fetched copy waiting to be merged: taking it holds every put until Adopt, Hold, MergeFailed or EndMerge
        public Pulled? TakePulled()
        {
            lock (_lock)
            {
                if (_pulled == null || _merging) return null;
                Pulled p = _pulled;
                _pulled = null;
                _merging = true;
                return p;
            }
        }

        public bool HasPulled { get { lock (_lock) return _pulled != null && !_merging; } }

        // the license on disk has no device id yet (it names this device's share of the play counters): the menus make it
        public bool TakeNeedsDevice()
        {
            lock (_lock)
            {
                bool needs = _needsDevice;
                _needsDevice = false;
                return needs;
            }
        }

        // something the player should read once (no connection with changes waiting)
        public string? TakeNotice()
        {
            lock (_lock)
            {
                string? n = _notice;
                _notice = null;
                return n;
            }
        }

        // a merge that took nothing and changed nothing in the record (the copy fetched is the one already synced)
        public void EndMerge()
        {
            lock (_lock)
            {
                _merging = false;
                _dirty = true;
            }
            Release();
        }

        // the merge couldn't be done (a file not writable): said once; that rev isn't fetched again this run
        public void MergeFailed(long rev, string line)
        {
            lock (_lock)
            {
                _merging = false;
                _mergeFailedRev = rev;
            }
            Fail(line);
            Release();
        }

        // after a pull was merged (or there was nothing to take): the cloud's rev, settings and save hashes are the base
        // now. cloudNeutral: ProfilePack.NeutralHash of the copy pulled. When this device's files give the same after the
        // merge, the cloud already holds everything here and nothing is put; else the worker puts the result (from rev).
        public void Adopt(long rev, string? cloudSettings, IReadOnlyDictionary<string, string>? cloudHashes, string why,
            IEnumerable<ProfileDeleted>? cloudDeleted = null, string? cloudNeutral = null)
        {
            string? sameHash = null;
            try
            {
                (HunterLicense? l, RecompSettings? s) = ReadFiles();
                if (cloudNeutral != null && l != null && s != null && l.ProfileDevice != "")
                {
                    string mine = ProfilePack.NeutralHash(l, s, _savesDir, _profileDir);
                    if (mine == cloudNeutral) sameHash = ProfilePack.ContentHash(l, s, _savesDir, _profileDir);
                    else Log($"cloud save: this device has what rev {rev} lacks ({ProfilePack.NeutralDiff(mine, cloudNeutral)})");
                    lock (_lock) _lastNeutral = cloudNeutral; // (the put's own "changed" line compares with the cloud's copy)
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                sameHash = null; // (can't tell: put)
            }
            lock (_lock)
            {
                _state.Rev = rev;
                // (the cloud's deleted saves ride on in this device's puts, for the devices that haven't pulled yet)
                foreach (ProfileDeleted d in cloudDeleted ?? Array.Empty<ProfileDeleted>()) _state.Deleted[d.File] = d.Hash;
                if (cloudSettings != null) _state.SettingsBase = cloudSettings;
                if (cloudHashes != null) _state.Hashes = new Dictionary<string, string>(cloudHashes);
                _state.PushedHash = sameHash ?? ""; // (the merge's result goes up, unless the cloud's copy already is it)
                _state.SyncedUtc = DateTime.UtcNow;
                if (sameHash != null) _lastError = null;
                _merging = false;
                _mergeFailedRev = -1;
                _adoptPut = sameHash == null && why == "after a pull";
                _unsynced = sameHash == null;
                _dirty = true;
                _what = why;
                SaveState();
            }
            if (sameHash != null) Log($"cloud save: in step with rev {rev} (nothing to put)");
            Release();
        }

        // the copy there is from a newer game: leave it alone this run
        public void Hold(string why)
        {
            lock (_lock)
            {
                _held = true;
                _merging = false;
                _pulled = null;
            }
            Fail(why);
            Release();
        }

        // CLOUD SAVE turned on: the first sync starts from nothing (every slot both sides have and differ is asked)
        public void Restart(bool agreed = false)
        {
            lock (_lock)
            {
                _state = new CloudSyncState { Code = OnlineIdentity.Load(_profileDir)?.FriendCode ?? "" };
                ResetRun();
                _firstSyncAgreed = agreed;
                _oldServer = false;
                _offlineNoticed = false;
                SaveState();
            }
            _nextConnectTick = 0;
            Release();
        }

        // turned off, the copy deleted (when the player said so): this device's record of it goes too. The hub raises the
        // rev and tells the hunter's other devices, which turn their CLOUD SAVE off and keep their own files.
        public async Task<bool> DeleteAsync()
        {
            OnlineIdentity id = OnlineIdentity.Load(_profileDir) ?? throw new OnlineException("no_identity", "no online identity yet");
            await using OnlineClient c = await ConnectOnceAsync(id);
            OkMsg ok = await c.RequestAsync<OkMsg>(new CloudDeleteReq());
            lock (_lock)
            {
                _state = new CloudSyncState();
                ResetRun();
                SaveState();
            }
            Log("cloud save: the cloud copy deleted");
            return ok.Done;
        }

        // turned off: nothing more is put, the connection is closed (the worker sees Enabled false)
        public void Stop()
        {
            lock (_lock)
            {
                _pulled = null;
                _merging = false;
                _unsynced = false;
            }
            Release();
        }

        private async Task<OnlineClient> ConnectOnceAsync(OnlineIdentity id)
        {
            string name = OnlineNames.Clean(_license()?.Name);
            using CancellationTokenSource cts = new(TimeSpan.FromSeconds(15));
            OnlineClient c = await OnlineClient.ConnectAsync(_server(), id, name, _app, cts.Token, cloudOnly: true);
            if (!CloudSaveRules.Supported(c))
            {
                string version = c.ServerVersion;
                await c.DisposeAsync();
                throw new OnlineException("old_server", $"the online server doesn't have cloud save yet (it is {version})");
            }
            return c;
        }

        private void Fail(string line)
        {
            lock (_lock)
            {
                if (_lastError == line) return; // (once, not at every step)
                _lastError = line;
            }
            Log(line);
        }

        private void Log(string line)
        {
            Console.Error.WriteLine(line);
            if (_settingsPath != null) RecompSettings.ChangeLog(_settingsPath, line);
        }

        // the CLOUD SAVE row's hint, while it's on: where the sync stands, in the player's words
        public string Status()
        {
            if (OnlineIdentity.Load(_profileDir) == null) return "not saving yet: turn cloud save off and on again.";
            lock (_lock)
            {
                if (_held) return "not syncing: your cloud save is from a newer second hunt. update this one.";
                if (_oldServer) return "not syncing: the online server doesn't have cloud save yet.";
                if (_lastError?.StartsWith("cloud save: no connection", StringComparison.Ordinal) == true)
                {
                    return _unsynced || _dirty ? "not synced: no connection. your changes are kept on this device and go up when it is back."
                        : "no connection. it syncs when it is back.";
                }
                if (_lastError != null)
                {
                    string why = _lastError.StartsWith("cloud save: ", StringComparison.Ordinal) ? _lastError[12..] : _lastError;
                    return "not synced: " + why + ".";
                }
                if (_pulled != null || _merging) return "getting your cloud save...";
                if (_unsynced) return "saving to the cloud...";
                if (_state.SyncedUtc == default) return "waiting for the first sync.";
                TimeSpan ago = DateTime.UtcNow - _state.SyncedUtc;
                string when = ago.TotalMinutes < 2 ? "just now" : ago.TotalHours < 1 ? $"{(int)ago.TotalMinutes} minutes ago"
                    : ago.TotalHours < 48 ? $"{(int)ago.TotalHours} hour{((int)ago.TotalHours == 1 ? "" : "s")} ago"
                    : _state.SyncedUtc.ToLocalTime().ToString("yyyy-MM-dd");
                return $"synced {when}. changes go up as you make them.";
            }
        }

        // ---- cloud_save.json ----

        private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

        private static CloudSyncState LoadState(string dir)
        {
            try
            {
                string path = Path.Combine(dir, StateFile);
                if (File.Exists(path)) return JsonSerializer.Deserialize<CloudSyncState>(File.ReadAllText(path), Options) ?? new();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
            {
                Console.Error.WriteLine($"cloud save: {StateFile} unreadable ({ex.Message}): starting over");
            }
            return new();
        }

        // (under _lock)
        private void SaveState()
        {
            try
            {
                Directory.CreateDirectory(_profileDir);
                string path = Path.Combine(_profileDir, StateFile), tmp = path + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(_state, Options));
                File.Move(tmp, path, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"cloud save: {StateFile} not written ({ex.Message})");
            }
        }
    }

    public sealed class CloudSyncState
    {
        public string Code { get; set; } = ""; // the friend code of the hunter this record is for ("" = from before it was kept)
        public long Rev { get; set; }
        public string PushedHash { get; set; } = "";
        public string? SettingsBase { get; set; }
        public Dictionary<string, string> Hashes { get; set; } = new();
        // saves deleted (here or on another device) since they were synced: name -> the hash they had (ProfilePack.ApplyDeleted)
        public Dictionary<string, string> Deleted { get; set; } = new();
        public long LastPutUnix { get; set; }
        public DateTime SyncedUtc { get; set; }
    }
}
