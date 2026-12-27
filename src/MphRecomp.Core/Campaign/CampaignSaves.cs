using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.Json;
using MphRead;

namespace MphRecomp.Campaign
{
    // One adventure save: MphRead's own StorySave (everything the game itself keeps) plus what the host needs to
    // resume -- who is playing, where the gunship is parked, play time.
    public sealed class CampaignSaveFile
    {
        public const int CurrentVersion = 1;

        public int Version { get; set; } = CurrentVersion;
        public Hunter Hunter { get; set; } = Hunter.Samus;
        // an app character played on Hunter's rig (Characters.Trooper.Id = the Trooper on Weavel, owner 2026-10-28) and
        // the skin it wears; null (saves without the fields) = the hunter itself
        public string? Character { get; set; }
        public string? Skin { get; set; }

        // the launch args a front end starts this file with, so the body, gun and colour load as its own from the start
        // (GameActivity, DesktopApp): none for Samus in the default colour. Dark Samus's hunter is Samus: her character says so
        public IEnumerable<(string Key, string Value)> LaunchArgs()
        {
            if (Hunter != Hunter.Samus || Character != null)
            {
                yield return ("hunter", Hunter.ToString());
                if (Character != null) yield return ("character", Character);
                if (Skin != null) yield return ("skin", Skin);
            }
            if (Colour > 0) yield return ("colour", Colour.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }

        // the colour the file plays in (the lobby's colours 0-7, picked on the file select's colour box: 0 = default,
        // 1-3 = MPH's palettes 2-4, 4-7 = Second Hunt's 5th-8th); saves without the field = 0
        public int Colour { get; set; }
        // the landing site the ship was boarded from (the star map's starting cursor)
        public Planet Planet { get; set; } = Planet.CelestialArchives;
        public DateTime SavedAtUtc { get; set; }
        public long PlaySeconds { get; set; }
        // an ending has been reached with this file
        public bool Cleared { get; set; }
        // false for a file just created on the file select (vanilla writes it there, at 0%): starting it runs the new-game
        // intro (briefing + story movie) before the first planet select. Saves without the field count as started.
        public bool Started { get; set; } = true;
        // the planets the star map has already shown (StorySave.Areas bits as of the last planet select; vanilla keeps it
        // at e8c50+0x14): a planet found since gets the "scanning ALIMBIC CLUSTER" box. null (saves without the field) =
        // all found planets already shown
        public int? KnownAreas { get; set; }
        // the connectors walked through, for the Prime-style pause map (AreaMapIndex: vanilla's save +0x30 layout, a word
        // per area half). null (saves without the field) = seeded from the visited rooms on first use
        public uint[]? MapConnectors { get; set; }
        // the door-bounded room pieces (corridors, chambers) Samus has been in, for the maps (MphRecomp.Frontend.CorridorMap
        // keys). null (saves without the field) = every piece of a visited room
        public string[]? MapPieces { get; set; }
        public StorySave Story { get; set; } = null!;
        // a file imported from a DS save: the Hunter License unlocks (arena / hunter bits, HunterLicense.StoryUnlocks) its
        // story already had then. Only the license's own IMPORT brings a DS save's license in (owner 2026-11-07: "make
        // sure the campaign import is not leaking into the license"), so the license counts only what's done since.
        // null = a file made in SH (files imported before the field came in already opened theirs)
        public int? ImportedArenas { get; set; }
        public int? ImportedHunters { get; set; }
        // gameplay mods' mod.campaign values, mod id -> key -> value (LiveMods.CampaignDataForSave); null (saves without
        // the field, or no mod kept anything) = none. Builds without it skip the field.
        public Dictionary<string, Dictionary<string, JsonElement>>? Mods { get; set; }
    }

    // What a file-select screen shows for one save slot (CampaignSaves.Summarize).
    public sealed class CampaignSlotSummary
    {
        public int Slot { get; init; }
        // a save file is there (it may still fail to read: see Readable / Error)
        public bool Exists { get; init; }
        public bool Readable { get; init; }
        public string? Error { get; init; }
        public Hunter Hunter { get; init; }
        public string? Character { get; init; }
        public string? Skin { get; init; }
        // where the gunship is parked
        public Planet Planet { get; init; }
        public long PlaySeconds { get; init; }
        public DateTime SavedAtUtc { get; init; }
        // an ending was reached with this file
        public bool Cleared { get; init; }
        public bool Started { get; init; } = true;
        // MphRead's StorySave.GetCompletionPercentage (scans, weapons, artifacts, octoliths, expansions), 0-100
        public int CompletionPercent { get; init; }
        public int Octoliths { get; init; }
        public int OctolithTotal => 8;
        // the DS file select's "MISSILE EXPANSION -", "UA EXPANSION -" and "ENERGY TANK -" lines (collected counts; the ROM
        // text shows no total). Derived from the capacities the way MphRead's completion formula does: each pickup adds a
        // fixed amount (PlayerProcess: energy tank +EnergyTank from 99, missile +100 from 50, UA +300 from 400).
        // The ROM places 9 missile expansions, 12 UA expansions and 8 energy tanks (two of them in Gorea's rooms).
        public int MissileExpansions { get; init; }
        public int UaExpansions { get; init; }
        public int EnergyTanks { get; init; }
        // the star map: every planet with unlocked / visited / octoliths / artifacts / area states
        public IReadOnlyList<PlanetStatus> Planets { get; init; } = Array.Empty<PlanetStatus>();
    }

    // Adventure saves as JSON files, campaign<slot>.json in one folder. Written with Utf8JsonWriter and read with
    // JsonDocument, field by field: no reflection, so it works in a trimmed Android build. The "Story" object uses
    // MphRead's own property names and its byte-arrays-as-numbers layout, so it matches the saves desktop MphRead
    // writes (GameState.CommitSave). Writes go to a temp file first, and the previous save is kept as .bak.
    public sealed class CampaignSaves
    {
        public string Directory { get; }

        public CampaignSaves(string directory)
        {
            Directory = directory;
        }

        public string PathFor(int slot) => Path.Combine(Directory, $"campaign{slot}.json");

        public bool Exists(int slot) => File.Exists(PathFor(slot));

        // null when there is no save in the slot; throws if the file is there but unreadable
        public CampaignSaveFile? Load(int slot)
        {
            string path = PathFor(slot);
            if (!File.Exists(path))
            {
                return null;
            }
            return FromJson(File.ReadAllText(path));
        }

        public bool TryLoad(int slot, out CampaignSaveFile? file, out string? error)
        {
            file = null;
            error = null;
            try
            {
                file = Load(slot);
                return file != null;
            }
            catch (Exception ex) when (ex is JsonException or InvalidDataException or KeyNotFoundException
                or InvalidOperationException or IOException or FormatException or OverflowException or ArgumentException)
            {
                error = $"{ex.GetType().Name}: {ex.Message}";
                return false;
            }
        }

        public void Save(int slot, CampaignSaveFile file)
        {
            System.IO.Directory.CreateDirectory(Directory);
            string path = PathFor(slot);
            string temp = path + ".tmp";
            File.WriteAllText(temp, ToJson(file));
            if (File.Exists(path))
            {
                File.Copy(path, path + ".bak", overwrite: true);
            }
            MphRecomp.Profile.ProfilePack.MoveOver(temp, path); // (CLOUD SAVE's worker may be reading it)
            if (file.Cleared)
            {
                MarkHuntersUnlocked();
            }
            MphRecomp.Profile.CloudSync.Changed($"campaign file {slot} saved"); // (CLOUD SAVE: it goes up now)
        }

        // Before a DS save import replaces a file: a copy of it in before_import/, named by slot and time, that no later save
        // touches (the .bak above goes with the slot's next save; 10-31, a player lost a file that way). Null = the slot
        // was empty.
        public string? KeepBeforeImport(int slot)
        {
            string path = PathFor(slot);
            if (!File.Exists(path)) return null;
            string dir = Path.Combine(Directory, "before_import");
            System.IO.Directory.CreateDirectory(dir);
            string copy = Path.Combine(dir, $"campaign{slot}_{DateTime.Now:yyyy-MM-dd_HHmmss}.json");
            File.Copy(path, copy, overwrite: true);
            return copy;
        }

        // The hunter pick for new files: earned by reaching an ending once. A marker file keeps it after that save is
        // deleted; saves cleared before the unlock existed set it on the first check.
        public string UnlockMarkerPath => Path.Combine(Directory, "campaign_hunters_unlocked");

        public bool HuntersUnlocked()
        {
            if (File.Exists(UnlockMarkerPath))
            {
                return true;
            }
            for (int slot = 1; slot <= 3; slot++)
            {
                if (TryLoad(slot, out CampaignSaveFile? file, out _) && file!.Cleared)
                {
                    MarkHuntersUnlocked();
                    return true;
                }
            }
            return false;
        }

        private void MarkHuntersUnlocked()
        {
            try
            {
                System.IO.Directory.CreateDirectory(Directory);
                File.WriteAllText(UnlockMarkerPath, "");
                MphRecomp.Profile.CloudSync.Changed("the campaign's hunters unlocked");
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                // the cleared save still unlocks it on the next check
            }
        }

        // the file select's "create a new game in this slot?" YES: a fresh file at 0% (not started)
        public CampaignSaveFile CreateNew(int slot, Hunter hunter = Hunter.Samus, string? character = null, string? skin = null, int colour = 0)
        {
            var story = new StorySave();
            RepairLogbook(story);
            var file = new CampaignSaveFile
            {
                Hunter = hunter,
                Character = character,
                Skin = skin,
                Colour = colour,
                Planet = Planet.CelestialArchives,
                SavedAtUtc = DateTime.UtcNow,
                PlaySeconds = 0,
                Started = false,
                KnownAreas = 0,
                Story = story
            };
            Save(slot, file);
            return file;
        }

        // the file select's DELETE: the slot is empty afterwards; the file itself is kept as .bak, like a save's previous
        // version (vanilla erases the block outright)
        public void Delete(int slot)
        {
            string path = PathFor(slot);
            if (File.Exists(path))
            {
                // (also kept in before_sync/ under the time of the delete, so APP > FILES > REPLACED FILES offers it on the
                // device that deleted it as it does on the others CLOUD SAVE deletes it on; owner 2026-12-15: "i deleted 3
                // but its offering file one". The .bak goes with the slot's next save.)
                try
                {
                    MphRecomp.Profile.ProfilePack.KeepBeforeSync(Directory, Path.GetFileName(path), DateTime.Now.ToString("yyyy-MM-dd_HHmmss"));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Console.Error.WriteLine($"campaign saves: no kept copy of {Path.GetFileName(path)} ({ex.Message})");
                }
                lock (MphRecomp.Profile.ProfilePack.FileGate) File.Move(path, path + ".bak", overwrite: true); // (CLOUD SAVE's worker may be reading it)
                MphRecomp.Profile.CloudSync.Changed($"campaign file {slot} deleted"); // (CLOUD SAVE: a delete goes up now, as a save does; 12-14 it waited for the app to close)
            }
        }

        // the file select's COPY: the save as it is, into another slot (vanilla copies the save block)
        public void Copy(int from, int to)
        {
            System.IO.Directory.CreateDirectory(Directory);
            string path = PathFor(to);
            string temp = path + ".tmp";
            File.Copy(PathFor(from), temp, overwrite: true);
            if (File.Exists(path))
            {
                File.Copy(path, path + ".bak", overwrite: true);
            }
            MphRecomp.Profile.ProfilePack.MoveOver(temp, path); // (CLOUD SAVE's worker may be reading it)
            MphRecomp.Profile.CloudSync.Changed($"campaign file {from} copied to {to}"); // (CLOUD SAVE: so does a copy)
        }

        // One slot for a file-select screen; never throws (a damaged file comes back Exists, !Readable, Error).
        public CampaignSlotSummary Summarize(int slot)
        {
            if (!Exists(slot))
            {
                return new CampaignSlotSummary { Slot = slot };
            }
            if (!TryLoad(slot, out CampaignSaveFile? file, out string? error))
            {
                return new CampaignSlotSummary { Slot = slot, Exists = true, Error = error ?? "the file disappeared" };
            }
            StorySave story = file!.Story;
            return new CampaignSlotSummary
            {
                Slot = slot,
                Exists = true,
                Readable = true,
                Hunter = file.Hunter,
                Character = file.Character,
                Skin = file.Skin,
                Planet = file.Planet,
                PlaySeconds = file.PlaySeconds,
                SavedAtUtc = file.SavedAtUtc,
                Cleared = file.Cleared,
                Started = file.Started,
                CompletionPercent = Math.Clamp(story.GetCompletionPercentage(), 0, 100),
                Octoliths = story.CountFoundOctoliths(),
                MissileExpansions = Math.Max(0, (story.AmmoMax[1] - 50) / 100),
                UaExpansions = Math.Max(0, (story.AmmoMax[0] - 400) / 300),
                EnergyTanks = Math.Max(0, story.HealthMax / Metadata.PlayerValues[0].EnergyTank),
                Planets = ShipNavigation.StarMap(story)
            };
        }

        // Slots first .. first+count-1 (the front end's files A/B/C are slots 1-3).
        public IReadOnlyList<CampaignSlotSummary> SummarizeSlots(int first = 1, int count = 3)
        {
            var list = new List<CampaignSlotSummary>(count);
            for (int slot = first; slot < first + count; slot++)
            {
                list.Add(Summarize(slot));
            }
            return list;
        }

        // A detached copy of a story save (the live one belongs to the running scene).
        public static StorySave Clone(StorySave save)
        {
            var copy = new StorySave();
            using JsonDocument doc = JsonDocument.Parse(StoryToJson(save));
            ReadStory(doc.RootElement, copy);
            return copy;
        }

        // ---------------------------------------------------------------- JSON

        private static readonly JsonWriterOptions _writerOptions = new JsonWriterOptions { Indented = true };

        public static string ToJson(CampaignSaveFile file)
        {
            using var stream = new MemoryStream();
            using (var w = new Utf8JsonWriter(stream, _writerOptions))
            {
                w.WriteStartObject();
                w.WriteNumber("Version", file.Version);
                w.WriteString("Hunter", file.Hunter.ToString());
                if (file.Character != null) w.WriteString("Character", file.Character);
                if (file.Skin != null) w.WriteString("Skin", file.Skin);
                if (file.Colour > 0) w.WriteNumber("Colour", file.Colour);
                w.WriteString("Planet", file.Planet.ToString());
                w.WriteString("SavedAtUtc", file.SavedAtUtc);
                w.WriteNumber("PlaySeconds", file.PlaySeconds);
                w.WriteBoolean("Cleared", file.Cleared);
                w.WriteBoolean("Started", file.Started);
                if (file.KnownAreas is int known) w.WriteNumber("KnownAreas", known);
                if (file.MapConnectors is uint[] connectors)
                {
                    w.WriteStartArray("MapConnectors");
                    foreach (uint word in connectors) w.WriteNumberValue(word);
                    w.WriteEndArray();
                }
                if (file.MapPieces is string[] pieces)
                {
                    w.WriteStartArray("MapPieces");
                    foreach (string piece in pieces) w.WriteStringValue(piece);
                    w.WriteEndArray();
                }
                w.WritePropertyName("Story");
                WriteStory(w, file.Story);
                if (file.ImportedArenas is int importedArenas) w.WriteNumber("ImportedArenas", importedArenas);
                if (file.ImportedHunters is int importedHunters) w.WriteNumber("ImportedHunters", importedHunters);
                if (file.Mods is { Count: > 0 } mods)
                {
                    w.WriteStartObject("Mods");
                    foreach (var mod in mods)
                    {
                        w.WriteStartObject(mod.Key);
                        foreach (var kv in mod.Value)
                        {
                            w.WritePropertyName(kv.Key);
                            kv.Value.WriteTo(w);
                        }
                        w.WriteEndObject();
                    }
                    w.WriteEndObject();
                }
                w.WriteEndObject();
            }
            return Encoding.UTF8.GetString(stream.ToArray());
        }

        public static CampaignSaveFile FromJson(string json)
        {
            using JsonDocument doc = JsonDocument.Parse(json);
            JsonElement root = doc.RootElement;
            int version = root.GetProperty("Version").GetInt32();
            if (version < 1 || version > CampaignSaveFile.CurrentVersion)
            {
                throw new InvalidDataException($"unsupported campaign save version {version}");
            }
            var story = new StorySave();
            ReadStory(root.GetProperty("Story"), story);
            RepairLogbook(story);
            return new CampaignSaveFile
            {
                Version = version,
                Hunter = Enum.Parse<Hunter>(root.GetProperty("Hunter").GetString()!),
                Character = root.TryGetProperty("Character", out JsonElement character) ? character.GetString() : null,
                Skin = root.TryGetProperty("Skin", out JsonElement skin) ? skin.GetString() : null,
                Colour = root.TryGetProperty("Colour", out JsonElement colour) && colour.TryGetInt32(out int c) ? Math.Clamp(c, 0, 7) : 0,
                Planet = Enum.Parse<Planet>(root.GetProperty("Planet").GetString()!),
                SavedAtUtc = root.GetProperty("SavedAtUtc").GetDateTime(),
                PlaySeconds = root.GetProperty("PlaySeconds").GetInt64(),
                Cleared = root.GetProperty("Cleared").GetBoolean(),
                Started = !root.TryGetProperty("Started", out JsonElement started) || started.GetBoolean(),
                KnownAreas = root.TryGetProperty("KnownAreas", out JsonElement known) ? known.GetInt32() : null,
                MapConnectors = root.TryGetProperty("MapConnectors", out JsonElement cons) && cons.ValueKind == JsonValueKind.Array
                    ? cons.EnumerateArray().Select(e => e.GetUInt32()).ToArray() : null,
                MapPieces = root.TryGetProperty("MapPieces", out JsonElement pieces) && pieces.ValueKind == JsonValueKind.Array
                    ? pieces.EnumerateArray().Select(e => e.GetString() ?? "").ToArray() : null,
                Story = story,
                ImportedArenas = root.TryGetProperty("ImportedArenas", out JsonElement importedArenas) ? importedArenas.GetInt32() : null,
                ImportedHunters = root.TryGetProperty("ImportedHunters", out JsonElement importedHunters) ? importedHunters.GetInt32() : null,
                Mods = root.TryGetProperty("Mods", out JsonElement mods) ? ReadMods(mods) : null
            };
        }

        static Dictionary<string, Dictionary<string, JsonElement>>? ReadMods(JsonElement mods)
        {
            if (mods.ValueKind != JsonValueKind.Object) return null;
            var result = new Dictionary<string, Dictionary<string, JsonElement>>();
            foreach (JsonProperty mod in mods.EnumerateObject())
            {
                if (mod.Value.ValueKind != JsonValueKind.Object) continue;
                var values = new Dictionary<string, JsonElement>();
                foreach (JsonProperty kv in mod.Value.EnumerateObject()) values[kv.Name] = kv.Value.Clone();
                result[mod.Name] = values;
            }
            return result;
        }

        // Saves made with MphRead's old new-game setup (fixed 2026-10-01) carry the starting equipment by table position
        // -- bits 0-6, 26, 28 -- where scanning marks scan ids = record numbers. That exact pattern (bit 0 is never a
        // scan: there's no record L000) is moved to SCAN VISOR..MORPH BALL BOMB (1-7), JUMP BOOTS (27), CHARGE SHOT (29);
        // 26 / 28 (PORTAL / OMEGA CANNON, never meant) are cleared, and the scan / equipment counts are recounted.
        public static void RepairLogbook(StorySave story)
        {
            foreach (int id in new[] { 0, 1, 2, 3, 4, 5, 6, 26, 28 })
            {
                if (!story.CheckLogbook(id)) return;
            }
            void Clear(int id) => story.Logbook[id / 8] &= (byte)~(1 << (id % 8));
            void Set(int id) => story.Logbook[id / 8] |= (byte)(1 << (id % 8));
            Clear(0);
            Clear(26);
            Clear(28);
            foreach (int id in new[] { 1, 2, 3, 4, 5, 6, 7, 27, 29 })
            {
                Set(id);
            }
            int scans = 0, equipment = 0;
            foreach (var entry in MphRead.Text.Strings.ReadStringTable(MphRead.Text.StringTables.ScanLog))
            {
                if (!story.CheckLogbook(entry)) continue;
                int category = MphRead.Text.Strings.GetScanEntryCategory(Int32.Parse(entry.Id[1..]));
                if (category < 3) scans++;
                else if (category == 3) equipment++;
            }
            story.ScanCount = scans;
            story.EquipmentCount = equipment;
        }

        public static string StoryToJson(StorySave save)
        {
            using var stream = new MemoryStream();
            using (var w = new Utf8JsonWriter(stream, _writerOptions))
            {
                WriteStory(w, save);
            }
            return Encoding.UTF8.GetString(stream.ToArray());
        }

        private static void WriteStory(Utf8JsonWriter w, StorySave s)
        {
            w.WriteStartObject();
            w.WritePropertyName("RoomState");
            w.WriteStartArray();
            foreach (byte[] room in s.RoomState)
            {
                WriteBytes(w, null, room);
            }
            w.WriteEndArray();
            WriteBytes(w, "VisitedRooms", s.VisitedRooms);
            WriteBytes(w, "TriggerState", s.TriggerState);
            WriteBytes(w, "Logbook", s.Logbook);
            w.WritePropertyName("EnemyEncounters");
            w.WriteStartArray();
            foreach (byte[] area in s.EnemyEncounters)
            {
                WriteBytes(w, null, area);
            }
            w.WriteEndArray();
            w.WriteNumber("ScanCount", s.ScanCount);
            w.WriteNumber("EquipmentCount", s.EquipmentCount);
            w.WriteNumber("CheckpointEntityId", s.CheckpointEntityId);
            w.WriteNumber("CheckpointRoomId", s.CheckpointRoomId);
            w.WriteNumber("Health", s.Health);
            w.WriteNumber("HealthMax", s.HealthMax);
            WriteInts(w, "Ammo", s.Ammo);
            WriteInts(w, "AmmoMax", s.AmmoMax);
            WriteInts(w, "WeaponSlots", s.WeaponSlots);
            w.WriteNumber("Weapons", s.Weapons);
            w.WriteNumber("Artifacts", s.Artifacts);
            w.WriteNumber("FoundOctoliths", s.FoundOctoliths);
            w.WriteNumber("CurrentOctoliths", s.CurrentOctoliths);
            w.WriteNumber("LostOctoliths", s.LostOctoliths);
            w.WriteNumber("Areas", s.Areas);
            w.WriteNumber("BossFlags", (int)s.BossFlags);
            WriteBytes(w, "AreaHunters", s.AreaHunters);
            w.WriteNumber("DefeatedHunters", s.DefeatedHunters);
            w.WritePropertyName("Stats");
            w.WriteStartObject();
            w.WriteNumber("HunterKills", s.Stats.HunterKills);
            w.WriteNumber("Deaths", s.Stats.Deaths);
            w.WriteNumber("EnemyHunterDeaths", s.Stats.EnemyHunterDeaths);
            w.WriteNumber("EnemyKills", s.Stats.EnemyKills);
            w.WriteNumber("Gorea1Time", s.Stats.Gorea1Time);
            w.WriteNumber("Gorea2Time", s.Stats.Gorea2Time);
            w.WriteEndObject();
            w.WriteEndObject();
        }

        private static void WriteBytes(Utf8JsonWriter w, string? name, byte[] values)
        {
            if (name != null)
            {
                w.WritePropertyName(name);
            }
            w.WriteStartArray();
            foreach (byte value in values)
            {
                w.WriteNumberValue(value);
            }
            w.WriteEndArray();
        }

        private static void WriteInts(Utf8JsonWriter w, string name, int[] values)
        {
            w.WritePropertyName(name);
            w.WriteStartArray();
            foreach (int value in values)
            {
                w.WriteNumberValue(value);
            }
            w.WriteEndArray();
        }

        // Fills a fresh StorySave (its constructor sizes every array). Arrays are copied element by element and
        // must have the constructor's length.
        private static void ReadStory(JsonElement e, StorySave s)
        {
            JsonElement rooms = e.GetProperty("RoomState");
            CheckLength("RoomState", rooms, s.RoomState.Length);
            int i = 0;
            foreach (JsonElement room in rooms.EnumerateArray())
            {
                ReadBytes($"RoomState[{i}]", room, s.RoomState[i]);
                i++;
            }
            ReadBytes("VisitedRooms", e.GetProperty("VisitedRooms"), s.VisitedRooms);
            ReadBytes("TriggerState", e.GetProperty("TriggerState"), s.TriggerState);
            ReadBytes("Logbook", e.GetProperty("Logbook"), s.Logbook);
            JsonElement encounters = e.GetProperty("EnemyEncounters");
            CheckLength("EnemyEncounters", encounters, s.EnemyEncounters.Length);
            i = 0;
            foreach (JsonElement area in encounters.EnumerateArray())
            {
                ReadBytes($"EnemyEncounters[{i}]", area, s.EnemyEncounters[i]);
                i++;
            }
            s.ScanCount = e.GetProperty("ScanCount").GetInt32();
            s.EquipmentCount = e.GetProperty("EquipmentCount").GetInt32();
            s.CheckpointEntityId = e.GetProperty("CheckpointEntityId").GetInt32();
            s.CheckpointRoomId = e.GetProperty("CheckpointRoomId").GetInt32();
            s.Health = e.GetProperty("Health").GetInt32();
            s.HealthMax = e.GetProperty("HealthMax").GetInt32();
            ReadInts("Ammo", e.GetProperty("Ammo"), s.Ammo);
            ReadInts("AmmoMax", e.GetProperty("AmmoMax"), s.AmmoMax);
            ReadInts("WeaponSlots", e.GetProperty("WeaponSlots"), s.WeaponSlots);
            s.Weapons = e.GetProperty("Weapons").GetUInt16();
            s.Artifacts = e.GetProperty("Artifacts").GetUInt32();
            s.FoundOctoliths = e.GetProperty("FoundOctoliths").GetUInt16();
            s.CurrentOctoliths = e.GetProperty("CurrentOctoliths").GetUInt16();
            s.LostOctoliths = e.GetProperty("LostOctoliths").GetUInt32();
            s.Areas = e.GetProperty("Areas").GetUInt16();
            s.BossFlags = (BossFlags)e.GetProperty("BossFlags").GetInt32();
            ReadBytes("AreaHunters", e.GetProperty("AreaHunters"), s.AreaHunters);
            s.DefeatedHunters = e.GetProperty("DefeatedHunters").GetByte();
            JsonElement stats = e.GetProperty("Stats");
            s.Stats.HunterKills = stats.GetProperty("HunterKills").GetUInt32();
            s.Stats.Deaths = stats.GetProperty("Deaths").GetUInt32();
            s.Stats.EnemyHunterDeaths = stats.GetProperty("EnemyHunterDeaths").GetUInt32();
            s.Stats.EnemyKills = stats.GetProperty("EnemyKills").GetUInt32();
            // the Gorea times (2026-10-07; absent from older saves)
            s.Stats.Gorea1Time = stats.TryGetProperty("Gorea1Time", out JsonElement g1) ? g1.GetSingle() : 0;
            s.Stats.Gorea2Time = stats.TryGetProperty("Gorea2Time", out JsonElement g2) ? g2.GetSingle() : 0;
        }

        private static void CheckLength(string name, JsonElement array, int length)
        {
            if (array.GetArrayLength() != length)
            {
                throw new InvalidDataException($"{name}: expected {length} entries, found {array.GetArrayLength()}");
            }
        }

        private static void ReadBytes(string name, JsonElement array, byte[] target)
        {
            CheckLength(name, array, target.Length);
            int i = 0;
            foreach (JsonElement value in array.EnumerateArray())
            {
                // MphRead writes bytes through a short[] converter
                target[i++] = checked((byte)value.GetInt16());
            }
        }

        private static void ReadInts(string name, JsonElement array, int[] target)
        {
            CheckLength(name, array, target.Length);
            int i = 0;
            foreach (JsonElement value in array.EnumerateArray())
            {
                target[i++] = value.GetInt32();
            }
        }
    }
}
