using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using MphRecomp.Online;

namespace SecondHunt.Server
{
    // The map list (server 0.13.0, HubMaps.cs; docs/MAP_EDITOR.md 9.3 L1 + L2): one row per uploaded public copy (maps; the
    // files are in the maps folder beside the database), what the owner took down (map_takedowns: kept for repeat uploaders
    // and the record) and each upload's time (map_uploads: the daily limit). Map reports go in the reports table with
    // target "map:<map id>" (AddMapReport), so `secondhunt-admin reports` shows them with the rest.
    public sealed partial class Store
    {
        // State: 0 = announced (the copy's file not in yet), 1 = the copy is in, its pack isn't, 2 = listed
        public sealed record MapRow(string Token, string MapId, int Version, string Uploader, string Creator, string Title, string Author,
            string Card, long Bytes, string? Pack, long PackBytes, long At, int Downloads, int State, long WantBytes, long WantPackBytes);

        public const int MapAnnounced = 0, MapWaitingPack = 1, MapListed = 2;

        private void CreateMapTables()
        {
            Exec(@"CREATE TABLE IF NOT EXISTS maps(
                     token TEXT PRIMARY KEY, map_id TEXT NOT NULL, version INTEGER NOT NULL, uploader TEXT NOT NULL,
                     creator TEXT NOT NULL, title TEXT NOT NULL, author TEXT NOT NULL, search TEXT NOT NULL, card TEXT NOT NULL,
                     bytes INTEGER NOT NULL, pack TEXT, pack_bytes INTEGER NOT NULL, at INTEGER NOT NULL,
                     downloads INTEGER NOT NULL DEFAULT 0, state INTEGER NOT NULL, want_bytes INTEGER NOT NULL,
                     want_pack_bytes INTEGER NOT NULL);
                   CREATE INDEX IF NOT EXISTS maps_map_id ON maps(map_id);
                   CREATE INDEX IF NOT EXISTS maps_uploader ON maps(uploader);
                   CREATE INDEX IF NOT EXISTS maps_listed ON maps(state, at);
                   CREATE TABLE IF NOT EXISTS map_takedowns(
                     map_id TEXT NOT NULL, token TEXT NOT NULL, pack TEXT, uploader TEXT NOT NULL, creator TEXT NOT NULL,
                     title TEXT NOT NULL, at INTEGER NOT NULL, note TEXT);
                   CREATE INDEX IF NOT EXISTS map_takedowns_uploader ON map_takedowns(uploader);
                   CREATE TABLE IF NOT EXISTS map_uploads(uploader TEXT NOT NULL, at INTEGER NOT NULL);
                   CREATE INDEX IF NOT EXISTS map_uploads_uploader ON map_uploads(uploader, at);");
        }

        private const string MapColumns = "token, map_id, version, uploader, creator, title, author, card, bytes, pack, pack_bytes, at, "
            + "downloads, state, want_bytes, want_pack_bytes";

        private List<MapRow> MapRows(string sql, params (string, object?)[] args)
        {
            var list = new List<MapRow>();
            using var cmd = Command(sql, args);
            using var r = cmd.ExecuteReader();
            while (r.Read())
            {
                list.Add(new MapRow(r.GetString(0), r.GetString(1), r.GetInt32(2), r.GetString(3), r.GetString(4), r.GetString(5), r.GetString(6),
                    r.GetString(7), r.GetInt64(8), r.IsDBNull(9) ? null : r.GetString(9), r.GetInt64(10), r.GetInt64(11), r.GetInt32(12),
                    r.GetInt32(13), r.GetInt64(14), r.GetInt64(15)));
            }
            return list;
        }

        // an upload announced (map_upload): a row waiting for its files; logged for the daily limit
        public void AddMapUpload(string token, string uploader, long bytes, string? pack, long packBytes)
        {
            lock (_lock)
            {
                long now = Now;
                Exec("DELETE FROM maps WHERE token = $t AND state < 2", ("$t", token));
                Exec($"INSERT INTO maps({MapColumns}, search) VALUES($t, '', 0, $u, '', '', '', '', 0, $p, 0, $a, 0, 0, $b, $pb, '')",
                    ("$t", token), ("$u", uploader), ("$p", pack), ("$a", now), ("$b", bytes), ("$pb", packBytes));
                Exec("INSERT INTO map_uploads(uploader, at) VALUES($u, $a)", ("$u", uploader), ("$a", now));
            }
        }

        // the copy's file is in and checked: its facts (and listed at once when it names no pack, or its pack is in)
        public void SetMapFacts(string token, MapCopyCheck.Facts f, string card, long bytes, bool listed)
        {
            lock (_lock)
            {
                string search = $"{f.Title} {f.Author} {f.MapId}".ToLowerInvariant();
                Exec(@"UPDATE maps SET map_id = $m, version = $v, creator = $c, title = $ti, author = $au, search = $s, card = $card, bytes = $b,
                       pack = $p, state = $st, at = $a WHERE token = $t",
                    ("$t", token), ("$m", f.MapId), ("$v", f.MapVersion), ("$c", f.Creator), ("$ti", f.Title), ("$au", f.Author), ("$s", search),
                    ("$card", card), ("$b", bytes), ("$p", f.Pack), ("$st", listed ? MapListed : MapWaitingPack), ("$a", Now));
            }
        }

        public void SetMapListed(string token, long packBytes)
        {
            lock (_lock)
            {
                Exec("UPDATE maps SET state = 2, pack_bytes = $pb, at = $a WHERE token = $t", ("$t", token), ("$pb", packBytes), ("$a", Now));
            }
        }

        public MapRow? Map(string token)
        {
            lock (_lock)
            {
                List<MapRow> rows = MapRows($"SELECT {MapColumns} FROM maps WHERE token = $t", ("$t", token));
                return rows.Count > 0 ? rows[0] : null;
            }
        }

        // every row of a map id (any version, any state)
        public List<MapRow> MapVersions(string mapId)
        {
            lock (_lock)
            {
                return MapRows($"SELECT {MapColumns} FROM maps WHERE map_id = $m ORDER BY version DESC", ("$m", mapId));
            }
        }

        // the creator key a map id belongs to (the first to list it, or a takedown's); null = a new map id
        public string? MapCreator(string mapId)
        {
            lock (_lock)
            {
                using var cmd = Command("SELECT creator FROM maps WHERE map_id = $m AND creator <> '' UNION ALL SELECT creator FROM map_takedowns "
                    + "WHERE map_id = $m LIMIT 1", new (string, object?)[] { ("$m", mapId) });
                return cmd.ExecuteScalar() as string;
            }
        }

        // a page of the listed maps (search: every word in the title, author or map id), newest or most downloaded first
        public (List<MapRow> Rows, int Total) ListMaps(string query, bool top, int page, int size, string? uploader)
        {
            lock (_lock)
            {
                var where = new List<string> { "state = 2" };
                var args = new List<(string, object?)>();
                if (uploader != null)
                {
                    where.Add("uploader = $u");
                    args.Add(("$u", uploader));
                }
                string[] words = (query ?? "").ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Take(6).ToArray();
                for (int i = 0; i < words.Length; i++)
                {
                    // (LIKE's own characters escaped: a search for "50%" finds "50%")
                    where.Add($"search LIKE $w{i} ESCAPE '\\'");
                    args.Add(($"$w{i}", "%" + words[i].Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_") + "%"));
                }
                string w = "WHERE " + string.Join(" AND ", where);
                int total;
                using (var count = Command("SELECT COUNT(*) FROM maps " + w, args.ToArray()))
                {
                    total = Convert.ToInt32(count.ExecuteScalar());
                }
                args.Add(("$l", size));
                args.Add(("$o", Math.Max(0, page) * size));
                List<MapRow> rows = MapRows($"SELECT {MapColumns} FROM maps {w} ORDER BY {(top ? "downloads DESC, at DESC" : "at DESC")} LIMIT $l OFFSET $o",
                    args.ToArray());
                return (rows, total);
            }
        }

        public int MapsListedBy(string uploader)
        {
            lock (_lock)
            {
                using var cmd = Command("SELECT COUNT(*) FROM maps WHERE uploader = $u AND state = 2", new (string, object?)[] { ("$u", uploader) });
                return Convert.ToInt32(cmd.ExecuteScalar());
            }
        }

        public int MapUploadsSince(string uploader, long since)
        {
            lock (_lock)
            {
                using var cmd = Command("SELECT COUNT(*) FROM map_uploads WHERE uploader = $u AND at > $s",
                    new (string, object?)[] { ("$u", uploader), ("$s", since) });
                return Convert.ToInt32(cmd.ExecuteScalar());
            }
        }

        // the bytes the map list holds (copies and packs, a pack counted once)
        public long MapBytes()
        {
            lock (_lock)
            {
                using var cmd = Command(@"SELECT COALESCE((SELECT SUM(MAX(bytes, want_bytes)) FROM maps), 0)
                    + COALESCE((SELECT SUM(b) FROM (SELECT MAX(MAX(pack_bytes, want_pack_bytes)) AS b FROM maps WHERE pack IS NOT NULL GROUP BY pack)), 0)",
                    Array.Empty<(string, object?)>());
                return Convert.ToInt64(cmd.ExecuteScalar());
            }
        }

        // another row (not this token) has this pack in (its file is kept while any row needs it)
        public bool MapPackHeld(string pack, string? notToken = null)
        {
            lock (_lock)
            {
                using var cmd = Command("SELECT COUNT(*) FROM maps WHERE pack = $p AND state = 2 AND token <> $t",
                    new (string, object?)[] { ("$p", pack), ("$t", notToken ?? "") });
                return Convert.ToInt64(cmd.ExecuteScalar()) > 0;
            }
        }

        public bool MapPackUsed(string pack)
        {
            lock (_lock)
            {
                using var cmd = Command("SELECT COUNT(*) FROM maps WHERE pack = $p", new (string, object?)[] { ("$p", pack) });
                return Convert.ToInt64(cmd.ExecuteScalar()) > 0;
            }
        }

        public void AddMapDownload(string token)
        {
            lock (_lock)
            {
                Exec("UPDATE maps SET downloads = downloads + 1 WHERE token = $t", ("$t", token));
            }
        }

        public bool DeleteMap(string token)
        {
            lock (_lock)
            {
                using var cmd = Command("DELETE FROM maps WHERE token = $t", new (string, object?)[] { ("$t", token) });
                return cmd.ExecuteNonQuery() > 0;
            }
        }

        // uploads whose files never came (announced over an hour ago and not listed)
        public List<MapRow> StaleMapUploads(long before)
        {
            lock (_lock)
            {
                return MapRows($"SELECT {MapColumns} FROM maps WHERE state < 2 AND at < $b", ("$b", before));
            }
        }

        public List<MapRow> ListedMaps()
        {
            lock (_lock)
            {
                return MapRows($"SELECT {MapColumns} FROM maps WHERE state = 2");
            }
        }

        public HashSet<string> MapTokens()
        {
            lock (_lock)
            {
                return MapRows($"SELECT {MapColumns} FROM maps").Select(m => m.Token).ToHashSet(StringComparer.Ordinal);
            }
        }

        public void PurgeMapUploads()
        {
            lock (_lock)
            {
                Exec("DELETE FROM map_uploads WHERE at < $s", ("$s", Now - 2 * 86400));
            }
        }

        // ---- 9.3 L2: takedowns ----

        public sealed record TakedownRow(string MapId, string Token, string? Pack, string Uploader, string Creator, string Title, long At, string? Note);

        public void AddTakedown(TakedownRow t)
        {
            lock (_lock)
            {
                Exec("INSERT INTO map_takedowns(map_id, token, pack, uploader, creator, title, at, note) VALUES($m, $t, $p, $u, $c, $ti, $a, $n)",
                    ("$m", t.MapId), ("$t", t.Token), ("$p", t.Pack), ("$u", t.Uploader), ("$c", t.Creator), ("$ti", t.Title), ("$a", t.At), ("$n", t.Note));
            }
        }

        // how many of this profile's maps were taken down (distinct map ids)
        public int TakedownsOf(string uploader)
        {
            lock (_lock)
            {
                using var cmd = Command("SELECT COUNT(DISTINCT map_id) FROM map_takedowns WHERE uploader = $u",
                    new (string, object?)[] { ("$u", uploader) });
                return Convert.ToInt32(cmd.ExecuteScalar());
            }
        }

        public List<TakedownRow> Takedowns(int limit = 50)
        {
            lock (_lock)
            {
                var list = new List<TakedownRow>();
                using var cmd = Command("SELECT map_id, token, pack, uploader, creator, title, at, note FROM map_takedowns ORDER BY at DESC LIMIT $l",
                    new (string, object?)[] { ("$l", limit) });
                using var r = cmd.ExecuteReader();
                while (r.Read())
                {
                    list.Add(new TakedownRow(r.GetString(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetString(2), r.GetString(3), r.GetString(4),
                        r.GetString(5), r.GetInt64(6), r.IsDBNull(7) ? null : r.GetString(7)));
                }
                return list;
            }
        }

        // ---- 9.3 L2: map reports (in the reports table) ----

        public const string MapTargetPrefix = "map:";

        public static string MapTarget(string mapId) => MapTargetPrefix + mapId;

        // false = the same reporter, map and reason again today; too_many_reports past the daily cap (shared with player reports)
        public bool AddMapReport(string reporter, string mapId, string name, string reason, string evidence)
            => AddReportRow(reporter, MapTarget(mapId), name, reason, evidence);

        public static readonly JsonSerializerOptions MapJson = new();
    }
}
