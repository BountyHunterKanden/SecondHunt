using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using MphRecomp.Online;

namespace SecondHunt.Server
{
    // CLOUD SAVE (server 0.11.0; the protocol and the rules: Core Online/CloudSave.cs, docs/PROFILE_SYNC.md Phase 2). The hub
    // keeps one sealed copy of a player's profile (StoreCloud.cs) and never reads it: only its version byte and size are
    // checked. The put limit is CloudSaveRules' (0.13.5: a burst of 30, then 1 a second, 5000 a day), a banned player can't
    // put or get, and an hourly purge drops copies of players gone or not seen for a year. (0.13.5) a put or a delete is
    // pushed to the player's other watching connections (CloudWatch below).
    public sealed partial class Hub
    {
        private Timer? _cloudTimer;

        private void StartCloudTimer() => _cloudTimer = new Timer(_ => PurgeCloudSafe(), null, TimeSpan.FromMinutes(1), TimeSpan.FromHours(1));

        private void PurgeCloudSafe()
        {
            try
            {
                int gone = _store.PurgeCloud();
                if (gone > 0) Console.WriteLine($"cloud: {gone} cloud save(s) purged (player gone or unseen {CloudSaveRules.KeepDays} days)");
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"cloud: purge failed: {ex.Message}");
            }
        }

        // (0.13.5) connections watching a player's copy (a device with CLOUD SAVE on keeps one open while the game is in
        // front). A put or a delete on one is pushed to the others, so a change is on the other device in a second or
        // two, with no polling. Memory only: a restart empties it and the devices watch again when they reconnect.
        private readonly Dictionary<string, List<Session>> _cloudWatch = new();

        private CloudWatchMsg CloudWatch(Session s)
        {
            CloudAllowed(s.Code);
            lock (_cloudWatch)
            {
                if (!_cloudWatch.TryGetValue(s.Code, out List<Session>? list)) _cloudWatch[s.Code] = list = new List<Session>();
                if (!list.Contains(s)) list.Add(s);
                while (list.Count > CloudWatchReq.MaxWatchers) list.RemoveAt(0);
            }
            return new CloudWatchMsg { Rev = _store.Cloud(s.Code)?.Rev ?? 0 };
        }

        private void CloudUnwatch(Session s)
        {
            lock (_cloudWatch)
            {
                if (_cloudWatch.TryGetValue(s.Code, out List<Session>? list) && list.Remove(s) && list.Count == 0) _cloudWatch.Remove(s.Code);
            }
        }

        // after the reply to a put or a delete has gone out: tell the player's other watching connections
        private void CloudTell(Session from, OnlineMsg msg, OnlineMsg reply)
        {
            CloudChangedEvent? ev = msg is CloudPutReq && reply is CloudPutMsg { Done: true } put ? new CloudChangedEvent { Rev = put.Rev }
                : msg is CloudDeleteReq && reply is OkMsg { Done: true } ? new CloudChangedEvent { Rev = _store.Cloud(from.Code)?.Rev ?? 0, Gone = true }
                : null;
            if (ev == null) return;
            Session[] others;
            lock (_cloudWatch)
            {
                if (!_cloudWatch.TryGetValue(from.Code, out List<Session>? list)) return;
                others = list.Where(s => s != from).ToArray();
            }
            foreach (Session s in others) _ = s.Push(new CloudChangedEvent { Rev = ev.Rev, Gone = ev.Gone });
        }

        private void CloudAllowed(string me)
        {
            if (_store.Banned(me)) throw new OnlineException("banned", "a banned profile has no cloud save");
        }

        private CloudSaveMsg CloudGet(string me)
        {
            CloudAllowed(me);
            Store.CloudRow? row = _store.Cloud(me);
            return row?.Blob == null
                ? new CloudSaveMsg { Rev = row?.Rev ?? 0 }
                : new CloudSaveMsg { Rev = row.Rev, At = row.At, Blob = Convert.ToBase64String(row.Blob) };
        }

        private CloudPutMsg CloudPut(string me, CloudPutReq r)
        {
            CloudAllowed(me);
            // (0.13.4: no match needed; a cap on matchless copies guards the disk instead, CloudSaveRules.MatchlessCopies)
            if (_store.Matches(me) < CloudSaveRules.MinMatches && _store.Cloud(me)?.Blob == null
                && _store.MatchlessCloudCopies() >= CloudSaveRules.MatchlessCopies)
            {
                throw new OnlineException("no_matches", "cloud save is full for new players right now: it starts after your first online match");
            }
            if (r.Blob.Length > (CloudSaveRules.MaxBlob + 2) / 3 * 4)
            {
                throw new OnlineException("too_big", "the cloud save is too big");
            }
            byte[] blob;
            try
            {
                blob = Convert.FromBase64String(r.Blob);
            }
            catch (FormatException)
            {
                throw new OnlineException("bad_blob", "not a sealed profile");
            }
            if (blob.Length > CloudSaveRules.MaxBlob)
            {
                throw new OnlineException("too_big", "the cloud save is too big");
            }
            if (!CloudSaveRules.LooksSealed(blob))
            {
                throw new OnlineException("bad_blob", "not a sealed profile");
            }
            switch (_store.PutCloud(me, r.BaseRev, blob, out long rev))
            {
            case Store.CloudPut.TooSoon:
                throw new OnlineException("too_soon", $"cloud save: too many saves close together ({CloudSaveRules.PutBurst}, then one every {CloudSaveRules.PutGapSeconds} s)");
            case Store.CloudPut.TooMany:
                throw new OnlineException("too_many", $"cloud save: {CloudSaveRules.PutsPerDay} saves a day at most");
            case Store.CloudPut.Conflict:
                return new CloudPutMsg { Done = false, Rev = rev };
            default:
                return new CloudPutMsg { Done = true, Rev = rev };
            }
        }
    }
}
