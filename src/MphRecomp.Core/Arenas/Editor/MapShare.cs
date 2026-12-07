using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using MphRead;
using MphRecomp.Multiplayer;
using OpenTK.Mathematics;

namespace MphRecomp.Arenas.Editor
{
    // E10b SHARING (docs/MAP_EDITOR.md 9): the public copies (.shmap) on this device as arenas of the LAN / online lobby.
    // Each copy is one arena named by its token, "SHMAP_" + the first 12 hex digits of the file's SHA-256: the network's
    // arena field carries the token, so two devices name the same map only when they hold the same bytes (the map hash of
    // the join check: ExtraArenas.Owned names the tokens this device has, Lacking blocks START for a joiner without it).
    // Until a match the arena is a placeholder host room (no files: the lobby shows its title, MatchArenas.Census counts
    // its markers); the match start builds the real room from the copy (Prepare: MapCompiler's one PLAY room). A joiner
    // that lacks the host's map fetches it over the session (MapShareLink) into received/, where a newer version of the
    // same map id replaces the older one (9.1).
    public static class MapShare
    {
        public const string Prefix = "SHMAP_";
        public const int FirstId = 1300, IdRange = 600;   // placeholder room ids (past the imports' 1000-1299)
        public const int MaxBytes = 32 * 1024 * 1024;     // a copy past this isn't offered or taken

        // the map maker's folder: public/ (this device's own published copies), received/ (fetched from a host), play/
        // (the room a match builds); default = the in-app imports' folder + mapmaker (Desktop: DesktopPaths.Root/mapmaker)
        public static string? RootOverride { get; set; }
        public static string? Root => RootOverride ?? (EchoesArena.ImportRoot is string r ? Path.Combine(r, "mapmaker") : null);
        public static string? Received => Root is string r ? Path.Combine(r, "received") : null;

        public sealed class Entry
        {
            public string Token = "", Path = "", Title = "", MapId = "";
            public string? Pack;   // 9.3 T3: the texture pack's hash its public.json names (the file <hash>.shpack beside it), or null
            public int Version, Id;
            public long Bytes;
            public int Spawns, CaptureOrange, CaptureGreen, Octos, Drops, Nodes, Defends;
            public List<string>? Modes;
        }

        private static readonly object s_lock = new();
        private static readonly Dictionary<string, (long Length, long Stamp, Entry? Map)> s_files = new();   // by path
        private static Dictionary<string, Entry> s_maps = new();                                            // by token
        private static long s_scannedAt = long.MinValue;

        // counts each change to the list (a map received or removed): the lobby rebuilds its arena list
        public static int Version { get; private set; }
        // a map came in since the last Register (Store runs on the network's thread; the rooms change on the game's)
        public static bool Dirty => s_dirty;
        private static volatile bool s_dirty;
        private static readonly HashSet<string> s_stored = new();
        // 9.3 T3: where each copy this device has sits and the pack it names (by token: listed, fetched or found)
        private static readonly Dictionary<string, (string Path, string? Pack)> s_copies = new();

        // this device has that map (or has just received it: the list gets it at the next Register)
        public static bool Has(string token)
        {
            lock (s_lock) return s_maps.ContainsKey(token) || s_stored.Contains(token);
        }

        // the Wave 1b gate (owner 2026-11-23: ships with 1b, gated until the owner has tested it): off in a public build,
        // where no arena is a map share token, so every hook (lobby, match start, replays) sees ordinary arena names
        public static bool On => !MphRecomp.Config.RecompSettings.PublicBuild;

        public static bool IsToken(string? arena) => On && arena != null && arena.StartsWith(Prefix, StringComparison.Ordinal);
        public static string Token(ReadOnlySpan<byte> bytes) => MphRecomp.Online.MapCopyCheck.Token(bytes);   // (the server map list names it the same way)

        public static Entry? Get(string? token)
        {
            if (!IsToken(token)) return null;
            lock (s_lock) return s_maps.TryGetValue(token!, out Entry? e) ? e : null;
        }

        // the name a screen shows for a map's token, upper case like a room's InGameName: the list's (its version too when
        // two are listed), else the title its host sent (MapShareLink: before the file comes, or for a game this device
        // hasn't fetched), else "CUSTOM MAP"; never the token
        public static string Label(string token)
        {
            if (MatchArenas.Find(token)?.InGameName is { Length: > 0 } listed) return listed;
            lock (s_lock) return s_titles.TryGetValue(token, out string? t) ? t : "CUSTOM MAP";
        }

        // a host's word for its map's title (any thread)
        public static void Learn(string token, string title)
        {
            title = new string(title.Where(c => !char.IsControl(c)).Take(MaxTitle).ToArray()).Trim().ToUpperInvariant();
            if (!IsToken(token) || title.Length == 0) return;
            lock (s_lock) s_titles[token] = title;
        }

        // the title this device sends with its map (null = not one of its maps)
        public static string? Title(string token) => Get(token) is Entry e ? (e.Title.Trim().Length > 0 ? e.Title.Trim() : "CUSTOM MAP") : null;

        public const int MaxTitle = 40;
        private static bool s_toldEmpty;
        private static readonly Dictionary<string, string> s_titles = new();   // by token: learned from hosts

        public static IReadOnlyList<Entry> Maps
        {
            get { lock (s_lock) return s_maps.Values.ToList(); }
        }

        // the lobby's arena list (re)built: the copies on this device as placeholder rooms (rescanned at most once a
        // second; a file is read again only when its size or time changes), and the link that fetches a host's map. On the
        // game's thread only (it changes Metadata's rooms)
        public static void Register(bool force = false)
        {
            if (!On) return;
            MapShareLink.Start();
            long now = Environment.TickCount64;
            lock (s_lock)
            {
                if (!force && !s_dirty && s_scannedAt != long.MinValue && now - s_scannedAt < 1000) return;
                s_scannedAt = now;
                s_dirty = false;
            }
            var found = new List<Entry>();
            var seen = new HashSet<string>();
            foreach (string dir in Folders())
            {
                string[] files;
                try { files = Directory.Exists(dir) ? Directory.GetFiles(dir, "*" + MapDocument.PublicExtension) : Array.Empty<string>(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
                foreach (string path in files.OrderBy(f => f, StringComparer.Ordinal))
                {
                    seen.Add(path);
                    // (the warm-up still reading the copies: the list takes the ones it has, never a whole read here)
                    if (s_warming && !Cached(path)) { s_dirty = true; continue; }
                    if (Scan(path) is Entry e && found.All(f => f.Token != e.Token)) found.Add(e);
                }
            }
            SaveIndex(seen);
            if (found.Count < seen.Count || (seen.Count == 0 && !s_toldEmpty))
            {
                s_toldEmpty = true;
                Console.WriteLine($"map share: {found.Count} of {seen.Count} file(s) usable in {Root ?? "(no folder)"}");
            }
            var maps = new Dictionary<string, Entry>();
            var used = new HashSet<int>(Metadata.HostRooms.Where(r => !IsToken(r.Name)).Select(r => r.Id));
            foreach (Entry e in found)
            {
                // (two versions of one map here, a newer one of a joiner's own and the host's older one: both, by version)
                bool twin = found.Any(f => f != e && f.MapId == e.MapId);
                string title = (e.Title.Length > 0 ? e.Title.Trim().ToUpperInvariant() : "CUSTOM MAP") + (twin ? $" V{e.Version}" : "");
                int id = FirstId + (Convert.ToInt32(e.Token.Substring(Prefix.Length, 4), 16) % IdRange);
                while (used.Contains(id)) id = id + 1 >= FirstId + IdRange ? FirstId : id + 1;
                used.Add(id);
                e.Id = id;
                Metadata.AddHostRoom(Placeholder(e, title));
                maps[e.Token] = e;
            }
            bool changed;
            lock (s_lock)
            {
                foreach (string gone in s_maps.Keys.Where(t => !maps.ContainsKey(t)).ToList()) Metadata.RemoveHostRoom(gone);
                changed = !s_maps.Keys.ToHashSet().SetEquals(maps.Keys);
                s_maps = maps;
                foreach (string stale in s_files.Keys.Where(p => !seen.Contains(p)).ToList()) s_files.Remove(stale);
            }
            if (changed)
            {
                Version++;
                Console.WriteLine($"map share: {maps.Count} map(s): " + string.Join(", ", maps.Values.Select(m => $"{m.Title} v{m.Version} {m.Token}")));
            }
        }

        private static IEnumerable<string> Folders()
        {
            if (Root is not string root) yield break;
            yield return Path.Combine(root, "public");
            yield return Path.Combine(root, "received");
        }

        private static Entry? Scan(string path)
        {
            long length, stamp;
            try
            {
                var info = new FileInfo(path);
                length = info.Length;
                stamp = info.LastWriteTimeUtc.Ticks;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
            lock (s_lock)
            {
                if (s_files.TryGetValue(path, out var kept) && kept.Length == length && kept.Stamp == stamp) return kept.Map;
            }
            LoadIndex();
            lock (s_lock)
            {
                if (s_files.TryGetValue(path, out var kept) && kept.Length == length && kept.Stamp == stamp) return kept.Map;
            }
            s_indexDirty = true;
            Entry? e = null;
            try
            {
                if (length <= MaxBytes && MapPublish.IsPublic(path))
                {
                    byte[] bytes = File.ReadAllBytes(path);
                    MapPublish.Loaded map = MapPublish.Load(path);
                    string token = Token(bytes);
                    // 9.2 D: a map taken down after a report is left out of the list (the file stays where it is)
                    if (MapBlocklist.Blocked(token, map.Info.MapId, map.Info.Pack)) Console.WriteLine($"map share: {Path.GetFileName(path)} left out: blocked (taken down after a report)");
                    else
                    {
                        e = Describe(map, token, path, bytes.Length);
                        lock (s_lock) s_copies[token] = (path, e.Pack);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException
                or CryptographicException or FormatException or InvalidOperationException)
            {
                Console.WriteLine($"map share: {Path.GetFileName(path)} left out: {ex.Message}");
            }
            lock (s_lock) s_files[path] = (length, stamp, e);
            return e;
        }

        // ---- the saved summaries (owner 12-04: the Odin's first LOCAL PLAY froze 574 ms reading 8 copies whole) ----
        // what the lobby needs from each copy (Entry: title, ids, marker counts) is worked out once, when the copy is
        // written here (Store, Remember after PUBLISH) or the first time a scan meets it, and kept in mapmaker/share_index.json
        // by path, size and time; a later start reads only that. A copy whose size or time changed, one the file doesn't
        // name, a newer public format or map version, or a blocklist change (Rescan) means a full read again. Only the lobby
        // list comes from here: Prepare, Card, Bytes and the link still read and check the copy itself

        private const string IndexName = "share_index.json";
        private const int IndexFormat = 1;
        private const string NoIndex = "\0";
        private static string? s_indexRoot = NoIndex;   // the folder whose summaries are loaded
        private static volatile bool s_indexDirty;
        private static readonly object s_indexWrite = new();
        private static readonly System.Text.Json.JsonSerializerOptions IndexJson = new() { IncludeFields = true };

        private sealed class IndexFile
        {
            public int Format, PublicFormat, MapVersion;
            public List<IndexRow> Rows = new();
        }

        private sealed class IndexRow
        {
            public string Path = "";
            public long Length, Stamp;
            public Entry? Map;   // null: read and left out (not a public copy, damaged, too big)
        }

        // the copy's summary is in hand and still matches the file (size and time)
        private static bool Cached(string path)
        {
            try
            {
                var info = new FileInfo(path);
                lock (s_lock) return s_files.TryGetValue(path, out var kept) && kept.Length == info.Length && kept.Stamp == info.LastWriteTimeUtc.Ticks;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        }

        private static string? IndexPath => Root is string r ? Path.Combine(r, IndexName) : null;

        private static void LoadIndex()
        {
            string? root = Root;
            lock (s_lock)
            {
                if (s_indexRoot == root) return;
                s_indexRoot = root;
            }
            if (IndexPath is not string file || !File.Exists(file)) return;
            var clock = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                IndexFile? index = System.Text.Json.JsonSerializer.Deserialize<IndexFile>(File.ReadAllBytes(file), IndexJson);
                if (index == null || index.Format != IndexFormat || index.PublicFormat != MapPublish.Format || index.MapVersion != MapDocument.CurrentVersion)
                {
                    s_indexDirty = true;
                    return;
                }
                int used = 0;
                lock (s_lock)
                {
                    foreach (IndexRow row in index.Rows)
                    {
                        if (row.Path.Length == 0 || s_files.ContainsKey(row.Path)) continue;
                        // (a blocklist that grew without a Rescan: that copy is read again)
                        if (row.Map is Entry m && (m.Token.Length == 0 || MapBlocklist.Blocked(m.Token, m.MapId, m.Pack))) continue;
                        s_files[row.Path] = (row.Length, row.Stamp, row.Map);
                        if (row.Map is Entry e) s_copies[e.Token] = (row.Path, e.Pack);
                        used++;
                    }
                }
                Console.WriteLine($"map share: {used} saved summar{(used == 1 ? "y" : "ies")} read in {clock.ElapsedMilliseconds} ms");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or NotSupportedException)
            {
                Console.WriteLine($"map share: saved summaries not used: {ex.Message}");
                s_indexDirty = true;
            }
        }

        // the summaries of the copies in seen (the folders' files) written out, when one changed
        private static void SaveIndex(HashSet<string> seen)
        {
            if (!s_indexDirty || IndexPath is not string file || Root is not string root || !Directory.Exists(root)) return;
            s_indexDirty = false;
            var index = new IndexFile { Format = IndexFormat, PublicFormat = MapPublish.Format, MapVersion = MapDocument.CurrentVersion };
            lock (s_lock)
            {
                foreach (string path in seen.OrderBy(p => p, StringComparer.Ordinal))
                {
                    if (s_files.TryGetValue(path, out var kept)) index.Rows.Add(new IndexRow { Path = path, Length = kept.Length, Stamp = kept.Stamp, Map = kept.Map });
                }
            }
            lock (s_indexWrite)
            {
                try
                {
                    string temp = file + ".tmp";
                    File.WriteAllBytes(temp, System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(index, IndexJson));
                    File.Move(temp, file, overwrite: true);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Console.WriteLine($"map share: can't save the summaries: {ex.Message}");
                    s_indexDirty = true;
                }
            }
        }

        // a copy this device just wrote (Store's received one, after its checks): its summary kept now, so the next list
        // doesn't read it again
        private static void Keep(string path, Entry e)
        {
            try
            {
                var info = new FileInfo(path);
                LoadIndex();
                lock (s_lock) s_files[path] = (info.Length, info.LastWriteTimeUtc.Ticks, e);
                s_indexDirty = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }

        // the menus' start (MenuArenaBackdrop.PickArena): the saved summaries read, and any copy without one (from before
        // they were kept, or put in the folder by hand) read and saved, on a background thread, so the lobby list never
        // waits on it (owner 12-04: "players never got the hitch"). Once per folder; any thread
        private static string? s_warmedRoot = NoIndex;
        private static volatile bool s_warming;
        public static bool Warming => s_warming;

        public static void WarmUp()
        {
            if (!On || Root is not string root) return;
            lock (s_lock)
            {
                if (s_warmedRoot == root) return;
                s_warmedRoot = root;
            }
            s_warming = true;
            var worker = new System.Threading.Thread(() =>
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                int read = 0;
                try
                {
                    LoadIndex();
                    var seen = new HashSet<string>();
                    foreach (string dir in Folders())
                    {
                        string[] files;
                        try { files = Directory.Exists(dir) ? Directory.GetFiles(dir, "*" + MapDocument.PublicExtension) : Array.Empty<string>(); }
                        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
                        foreach (string path in files)
                        {
                            seen.Add(path);
                            bool had;
                            lock (s_lock) had = s_files.ContainsKey(path);
                            Scan(path);
                            if (!had) read++;
                        }
                    }
                    SaveIndex(seen);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"map share: warm-up stopped: {ex.Message}");
                }
                finally
                {
                    s_warming = false;
                    if (read > 0) s_dirty = true;   // (a list built meanwhile picks the rest up at its next Register)
                }
                Console.WriteLine($"map share: warm-up done in {clock.ElapsedMilliseconds} ms ({read} cop{(read == 1 ? "y" : "ies")} read whole, the rest from the summaries)");
            }) { IsBackground = true, Name = "map share warm-up", Priority = System.Threading.ThreadPriority.BelowNormal };
            worker.Start();
        }

        // PUBLISH's new copy in public/ (MapPublish.Publish): read once now, beside the publish, and its summary saved; a
        // copy outside this device's map maker folders is left alone
        public static void Remember(string path)
        {
            if (!On || Root is null) return;
            string? folder = Path.GetDirectoryName(Path.GetFullPath(path));
            if (Folders().FirstOrDefault(d => string.Equals(Path.GetFullPath(d), folder, StringComparison.OrdinalIgnoreCase)) is not string home) return;
            Scan(Path.Combine(home, Path.GetFileName(path)));   // (keyed as the folder scan names it)
            var seen = new HashSet<string>();
            foreach (string dir in Folders())
            {
                try { if (Directory.Exists(dir)) seen.UnionWith(Directory.GetFiles(dir, "*" + MapDocument.PublicExtension)); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            SaveIndex(seen);
            s_dirty = true;
        }

        private static Entry Describe(MapPublish.Loaded map, string token, string path, long bytes)
        {
            MapDocument s = map.Info.Settings;
            int Count(string kind) => s.Markers.Count(m => m.Kind == kind);
            return new Entry
            {
                Token = token, Path = path, Title = s.Name, MapId = map.Info.MapId, Version = map.Info.MapVersion, Bytes = bytes, Pack = map.Info.Pack,
                // (MapCompiler: the first start point, the others more than a unit from it, and a second one beside it when
                // there's only one)
                Spawns = Math.Max(2, Count(MapMarker.Spawn)),
                CaptureOrange = s.Markers.Count(m => m.Kind == MapMarker.Flag && m.ItemType == 0),
                CaptureGreen = s.Markers.Count(m => m.Kind == MapMarker.Flag && m.ItemType == 1),
                Octos = Count(MapMarker.Octo), Drops = Count(MapMarker.Drop), Nodes = Count(MapMarker.Node), Defends = Count(MapMarker.Defend),
                Modes = s.Modes?.ToList(),
            };
        }

        // a placeholder's census for the lobby (MatchArenas.Census): its markers as MapCompiler turns them into entities;
        // a mode MAP SETTINGS turned off has no spawns (not offered). null = not a map share arena
        public static ArenaCensus? Census(string arena, GameMode mode)
        {
            if (Get(arena) is not Entry e) return null;
            string named = mode.ToString().Replace("Teams", "", StringComparison.Ordinal);
            if (e.Modes != null && mode != GameMode.Battle && !e.Modes.Contains(named) && !e.Modes.Contains(mode.ToString())) return new ArenaCensus(0, 0, 0, 0);
            return mode switch
            {
                GameMode.Capture => new ArenaCensus(e.Spawns, e.CaptureOrange + e.CaptureGreen, e.CaptureOrange + e.CaptureGreen, 0),
                GameMode.Bounty or GameMode.BountyTeams => new ArenaCensus(e.Spawns, e.Octos, e.Drops, 0),
                GameMode.Nodes or GameMode.NodesTeams => new ArenaCensus(e.Spawns, 0, 0, e.Nodes),
                GameMode.Defender or GameMode.DefenderTeams => new ArenaCensus(e.Spawns, 0, 0, e.Defends),
                _ => new ArenaCensus(e.Spawns, 0, 0, 0),
            };
        }

        // a placeholder: the title for the menus, no files (nothing reads them before Prepare builds the real room)
        private static RoomMetadata Placeholder(Entry e, string title)
        {
            string archive = e.Token;
            return new RoomMetadata(
                id: e.Id, name: e.Token, inGameName: title, archive: archive,
                modelPath: $"{archive}_Model.bin", animationPath: $"{archive}_Anim.bin", collisionPath: $"{archive}_Collision.bin",
                texturePath: null, entityPath: null, nodePath: null, roomNodeName: null,
                battleTimeLimit: 10 * 1800, timeLimit: 4 * 1800, pointLimit: 0, nodeLayer: 1,
                fogEnabled: false, clearFog: false, fogColor: new ColorRgb(0, 0, 0), fogSlope: 0, fogOffset: 0,
                light1Color: new ColorRgb(31, 31, 29), light1Vector: new Vector3(0.3f, -1, 0.2f),
                light2Color: new ColorRgb(12, 13, 15), light2Vector: new Vector3(-0.3f, -1, -0.2f),
                farClip: 350 * 4096, killHeight: -100 * 4096, size: RoomSize.Large,
                cameraMin: new Vector3(-300), cameraMax: new Vector3(300), playerMin: new Vector3(-300), playerMax: new Vector3(300),
                multiplayer: true, hostFolder: Path.GetDirectoryName(e.Path));
        }

        // a fetched copy: checked against the token it was asked for and verified (signature) before it is kept, as
        // received/<map id>_v<version>.shmap; an older version of the same map id there goes (9.1). The map's token, or null
        public static string? Store(byte[] bytes, string token)
        {
            if (!IsToken(token) || Token(bytes) != token) { Console.WriteLine($"map share: {token}: the file doesn't match its hash"); return null; }
            if (MapBlocklist.Blocked(token)) { Console.WriteLine($"map share: {token} not kept: blocked (taken down after a report)"); return null; }   // 9.2 D
            if (Received is not string dir) return null;
            Directory.CreateDirectory(dir);
            string temp = Path.Combine(dir, token + ".part");
            try
            {
                File.WriteAllBytes(temp, bytes);
                MapPublish.Loaded map = MapPublish.Load(temp);
                if (MapBlocklist.Blocked(token, map.Info.MapId, map.Info.Pack))   // 9.2 D: by its map id (any version); 9.3 L2: or its pack
                {
                    File.Delete(temp);
                    Console.WriteLine($"map share: {token} not kept: map {map.Info.MapId} is blocked (taken down after a report)");
                    return null;
                }
                string name = $"{MapPublish.SafeName(map.Info.MapId)}_v{map.Info.MapVersion}{MapDocument.PublicExtension}";
                string path = Path.Combine(dir, name);
                File.Move(temp, path, overwrite: true);
                Keep(path, Describe(map, token, path, bytes.Length));
                var gonePacks = new HashSet<string>();
                var keptPacks = new HashSet<string>();
                if (map.Info.Pack != null) keptPacks.Add(map.Info.Pack);
                foreach (string other in Directory.GetFiles(dir, "*" + MapDocument.PublicExtension))
                {
                    if (other == path) continue;
                    try
                    {
                        MapPublish.Loaded o = MapPublish.Load(other);
                        if (o.Info.MapId == map.Info.MapId && o.Info.MapVersion < map.Info.MapVersion)
                        {
                            File.Delete(other);
                            if (o.Info.Pack != null) gonePacks.Add(o.Info.Pack);
                            Console.WriteLine($"map share: {Path.GetFileName(other)} replaced by v{map.Info.MapVersion}");
                        }
                        else if (o.Info.Pack != null) keptPacks.Add(o.Info.Pack);
                    }
                    catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException or CryptographicException or FormatException)
                    {
                    }
                }
                // 9.3 T3: an older version's texture pack goes with it (unless another copy here names the same pack)
                foreach (string gone in gonePacks.Where(h => !keptPacks.Contains(h) && IsPackHash(h)))
                {
                    try { File.Delete(Path.Combine(dir, MapTexturePack.FileName(gone))); }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                }
                Console.WriteLine($"map share: received {map.Info.Settings.Name} v{map.Info.MapVersion} ({bytes.Length} bytes) as {name}");
                lock (s_lock)
                {
                    s_stored.Add(token);
                    s_copies[token] = (path, map.Info.Pack);
                }
                Learn(token, map.Info.Settings.Name.Trim().Length > 0 ? map.Info.Settings.Name : "CUSTOM MAP");
                s_dirty = true;
                return token;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException
                or CryptographicException or FormatException or InvalidOperationException)
            {
                Console.WriteLine($"map share: {token} not kept: {ex.Message}");
                try { File.Delete(temp); } catch (IOException) { }
                return null;
            }
        }

        // whether this device has a map, from any thread: the list's, a fetched one, else a look through the folders (a
        // replay's arena before the lobby ever listed the maps: Register runs on the game's thread only). Learns its title
        public static bool Known(string token)
        {
            if (!IsToken(token)) return false;
            if (Has(token)) return true;
            foreach (string dir in Folders())
            {
                string[] files;
                try { files = Directory.Exists(dir) ? Directory.GetFiles(dir, "*" + MapDocument.PublicExtension) : Array.Empty<string>(); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
                foreach (string path in files)
                {
                    if (Scan(path) is Entry e && e.Token == token)
                    {
                        Learn(token, e.Title.Trim().Length > 0 ? e.Title : "CUSTOM MAP");
                        lock (s_lock) s_stored.Add(token);
                        s_dirty = true;
                        return true;
                    }
                }
            }
            return false;
        }

        // a replay's carried maps (ReplayFile.Attachments, the recorder's ReplayAttachments): one this device lacks is
        // checked and kept like a host's copy (Store: its hash, its signature), so the replay plays here. Any thread
        public static void FromReplay(IReadOnlyList<MphRecomp.Replay.ReplayAttachment> attachments)
        {
            foreach (MphRecomp.Replay.ReplayAttachment a in attachments)
            {
                if (!IsToken(a.Name)) continue;
                if (MapBlocklist.Blocked(a.Name)) { Console.WriteLine($"map share: the replay's map {a.Name} not taken: blocked (taken down after a report)"); continue; }   // 9.2 D
                if (!Known(a.Name) && Store(a.Bytes, a.Name) != null) Known(a.Name);
            }
        }

        // the map a replay of this arena carries (null: not a map share arena, or not one of this device's maps)
        public static MphRecomp.Replay.ReplayAttachment? ForReplay(string arena) =>
            IsToken(arena) && (Get(arena) is Entry e ? BytesOf(e, arena) : (Known(arena) ? Find(arena) : null)) is byte[] b
                ? new MphRecomp.Replay.ReplayAttachment(arena, b) : null;

        private static byte[]? Find(string token)
        {
            foreach (string dir in Folders())
            {
                if (!Directory.Exists(dir)) continue;
                foreach (string path in Directory.GetFiles(dir, "*" + MapDocument.PublicExtension))
                {
                    if (Scan(path) is Entry e && e.Token == token) return BytesOf(e, token);
                }
            }
            return null;
        }

        private static byte[]? BytesOf(Entry e, string token)
        {
            try
            {
                byte[] bytes = File.ReadAllBytes(e.Path);
                return Token(bytes) == token ? bytes : null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        }

        // forgets what it learned and fetched this run (tests moving between map maker folders: the next Register rescans)
        public static void Forget()
        {
            lock (s_lock)
            {
                s_stored.Clear();
                s_titles.Clear();
                s_files.Clear();
                s_copies.Clear();
                s_indexRoot = NoIndex;   // (the next scan takes the folder's saved summaries, as a new start would)
            }
            s_dirty = true;
        }

        // 9.2 F: the map info card's lines for a map on this device (null: not a map share arena, or not on this device)
        public static List<string>? Card(string? token)
        {
            if (!IsToken(token)) return null;
            string? path = Get(token)?.Path ?? FindPath(token!);
            if (path == null) return null;
            try
            {
                return MapLicence.Card(MapPublish.Load(path).Info);
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or System.Text.Json.JsonException
                or CryptographicException or FormatException)
            {
                Console.WriteLine($"map share: no card for {token}: {ex.Message}");
                return null;
            }
        }

        // the card as one message for the front end's box (MenuPopup.Inform): null = not a custom map. A copy not here yet
        // (a joiner's, still on its way) says so instead
        public static string? CardText(string? token)
        {
            if (!IsToken(token)) return null;
            return Card(token) is List<string> lines ? string.Join("\n", lines)
                : $"{Label(token!)}\n\nthe map's copy hasn't reached this device yet: its card shows once it has.\n\n{MapLicence.ReportLine}";
        }

        private static string? FindPath(string token)
        {
            foreach (string dir in Folders())
            {
                if (!Directory.Exists(dir)) continue;
                foreach (string path in Directory.GetFiles(dir, "*" + MapDocument.PublicExtension))
                {
                    if (Scan(path) is Entry e && e.Token == token) return path;
                }
            }
            return null;
        }

        // 9.2 D: the blocklist changed: every file is read again at the next Register (a blocked map leaves the list)
        public static void Rescan()
        {
            lock (s_lock)
            {
                s_files.Clear();
                s_stored.Clear();
            }
            // (the saved summaries too: a map let back in must not stay left out after a restart)
            lock (s_indexWrite)
            {
                try { if (IndexPath is string file) File.Delete(file); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            s_indexDirty = true;
            s_dirty = true;
        }

        // the bytes the host sends (null: not one of this device's maps)
        public static byte[]? Bytes(string token)
        {
            return Get(token) is Entry e ? BytesOf(e, token) : null;
        }

        // ---- 9.3 T3: the texture pack travels with the map (MapShareLink) and is kept beside the copy ----

        private static bool IsPackHash(string? h) => h is { Length: 64 } && h.All(Uri.IsHexDigit);

        // where this device's copy of that map is and the pack it names (null: no copy here). Known looks through the
        // folders for a copy the list doesn't have yet (its Scan records it)
        private static (string Path, string? Pack)? Copy(string token)
        {
            if (!IsToken(token)) return null;
            if (Get(token) is Entry e) return (e.Path, e.Pack);
            lock (s_lock) if (s_copies.TryGetValue(token, out var c)) return c;
            if (!Known(token)) return null;
            lock (s_lock) return s_copies.TryGetValue(token, out var found) ? found : null;
        }

        // the hash of the pack that map names (null: no copy here, or a map without a pack)
        public static string? PackOf(string token) => Copy(token)?.Pack is string h && IsPackHash(h) ? h : null;

        static string PackFile(string copyPath, string hash) => Path.Combine(Path.GetDirectoryName(copyPath) ?? ".", MapTexturePack.FileName(hash));

        // the copy names a pack and the pack file isn't beside it (its bytes are checked at match start: ApplyPack)
        public static bool PackMissing(string token)
        {
            if (Copy(token) is not (string path, string pack) || !IsPackHash(pack)) return false;
            try { return !File.Exists(PackFile(path, pack)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException) { return true; }
        }

        // this device can play the map as its maker sees it: the copy, and its pack when it names one
        public static bool HasAll(string token) => Has(token) && !PackMissing(token);

        // the pack the host sends after the map (null: the map names none, or its pack isn't here or doesn't match its hash)
        public static byte[]? PackBytes(string token)
        {
            if (Copy(token) is not (string path, string pack) || !IsPackHash(pack)) return null;
            try
            {
                string file = PackFile(path, pack);
                if (!File.Exists(file) || new FileInfo(file).Length > MapTexturePack.MaxBytes) return null;
                byte[] bytes = File.ReadAllBytes(file);
                return MapTexturePack.Hash(bytes) == pack ? bytes : null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return null; }
        }

        // a fetched pack: kept beside this device's copy of the map only when it is the pack that copy's signed public.json
        // names (its SHA-256) and it reads as a pack. The pack's hash, or null
        public static string? StorePack(byte[] bytes, string token)
        {
            if (Copy(token) is not (string path, string pack) || !IsPackHash(pack))
            {
                Console.WriteLine($"map share: {token}: a texture pack for a map that isn't here or names none");
                return null;
            }
            if (MapBlocklist.Blocked(token, null, pack)) return null;   // 9.2 D; 9.3 L2: a pack taken down
            if (bytes.Length > MapTexturePack.MaxBytes || MapTexturePack.Hash(bytes) != pack)
            {
                Console.WriteLine($"map share: {token}: the texture pack doesn't match its hash");
                return null;
            }
            string file = PackFile(path, pack);
            string temp = file + ".part";
            try
            {
                List<MapTexturePack.PackTexture> list = MapTexturePack.Read(bytes);
                File.WriteAllBytes(temp, bytes);
                File.Move(temp, file, overwrite: true);
                Console.WriteLine($"map share: received the texture pack of {token} ({list.Count} textures, {bytes.Length / 1024} KB)");
                return pack;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or EndOfStreamException)
            {
                Console.WriteLine($"map share: the texture pack of {token} not kept: {ex.Message}");
                try { File.Delete(temp); } catch (IOException) { }
                return null;
            }
        }

        // 9.3 S1: a served match host draws nothing, so it builds the room without the texture library (less memory and
        // time; collision, spawns and objects don't use it)
        public static bool NoTextures { get; set; }

        private static TextureLibrary? s_textures;
        private static bool s_texturesTried;

        // the match start (CampaignHost.StartMatch): a map share arena's room built from its copy, with this player's
        // texture library (the same collision, spawns, pickups and objects on every device), its objects' room state
        // cleared; the room to add. Any other arena comes back as it is
        public static string Prepare(string arena, bool bots)
        {
            if (!IsToken(arena)) return arena;
            Register();
            Entry e = Get(arena) ?? throw new InvalidOperationException($"this device doesn't have the custom map {arena}");
            var whole = System.Diagnostics.Stopwatch.StartNew();
            MapPublish.Loaded map = MapPublish.Load(e.Path);
            if (!s_texturesTried && !NoTextures)
            {
                s_texturesTried = true;
                s_textures = TextureLibrary.Load();
            }
            string folder = Path.Combine(Root ?? Path.GetDirectoryName(e.Path)!, "play");
            Directory.CreateDirectory(folder);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            double before = whole.Elapsed.TotalSeconds;   // (the file read, the textures the first time)
            string room = MapPublish.Compile(map, folder, s_textures, bots);
            GameState.FreeRoomId = MapCompiler.RoomId;
            GameState.FreeRoomState.Clear();
            if (GameState.StorySave == null) GameState.UseStorySave(new StorySave());
            Console.WriteLine($"map share: {e.Title} v{e.Version} ({arena}) built for the match in {clock.Elapsed.TotalSeconds:0.00} s"
                + $" (+{before:0.00} s loading; bot routes {(bots ? "built" : "skipped")})");
            return room;
        }
    }
}
