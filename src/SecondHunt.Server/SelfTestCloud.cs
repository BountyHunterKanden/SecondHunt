using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using MphRecomp.Online;

namespace SecondHunt.Server
{
    // 0.11.0: CLOUD SAVE (HubCloud.cs, Core Online/CloudSave.cs): the seal opens only for its identity; put, get the same
    // bytes back; compare-and-swap on rev; the put limit (0.13.5: a burst, then one a gap, a day's cap); a put or a delete
    // heard by the player's other watching connections (0.13.5); what isn't a sealed blob or is too big refused; delete;
    // a banned profile refused; delete_profile and a year unseen remove the copy.
    public static partial class SelfTest
    {
        private static async Task Cloud(string dir)
        {
            // the seal (client side)
            OnlineIdentity me = OnlineIdentity.Create(), other = OnlineIdentity.Create();
            byte[] plain = Enumerable.Range(0, 9000).Select(i => (byte)(i * 13)).ToArray();
            byte[] sealedBlob = CloudSeal.Seal(me, plain);
            byte[] tampered = (byte[])sealedBlob.Clone();
            tampered[40] ^= 1;
            Check(CloudSaveRules.LooksSealed(sealedBlob) && CloudSeal.Open(me, sealedBlob)?.SequenceEqual(plain) == true
                && !sealedBlob.Skip(13).Take(64).SequenceEqual(plain.Take(64)),
                "cloud: a sealed profile opens for its identity, and its bytes aren't the plain ones");
            Check(CloudSeal.Open(other, sealedBlob) == null && CloudSeal.Open(me, tampered) == null,
                "cloud: another identity's key, or one changed byte, doesn't open it");

            (WebApplication app, Uri uri) = await Start(Path.Combine(dir, "cloud.db"));
            Store store = app.Services.GetRequiredService<Store>();
            OnlineClient a = await Connect(uri, me, "Cloudy");
            OnlineClient b = await Connect(uri, OnlineIdentity.Create(), "Other");
            Check(CloudSaveRules.Supported(a), $"cloud: the server says {a.ServerVersion} (>= {CloudGetReq.SinceServer})");
            string blob = Convert.ToBase64String(sealedBlob);

            var none = await a.RequestAsync<CloudSaveMsg>(new CloudGetReq());
            Check(none.Rev == 0 && none.Blob == "", "cloud: no copy yet: rev 0");
            // (0.13.4) a copy is kept from the start: no online match needed
            Check(store.Matches(a.Me.Code) == 0 && store.MatchlessCloudCopies() == 0, "cloud: a new player, no match played, no copies yet");
            var put = await a.RequestAsync<CloudPutMsg>(new CloudPutReq { BaseRev = 0, Blob = blob });
            Check(put.Done && store.MatchlessCloudCopies() == 1, "cloud: a copy is kept before any online match (counted as a matchless one)");
            store.AddMatches(new[] { a.Me.Code, b.Me.Code });
            Check(store.MatchlessCloudCopies() == 0, "cloud: after a started match it no longer counts against the matchless cap");
            var got = await a.RequestAsync<CloudSaveMsg>(new CloudGetReq());
            Check(put.Done && put.Rev == 1 && got.Rev == 1 && got.Blob == blob && got.At > 0, "cloud: put, then get gives the same bytes at rev 1");
            var otherGet = await b.RequestAsync<CloudSaveMsg>(new CloudGetReq());
            Check(otherGet.Rev == 0, "cloud: another player sees only their own (none)");

            // a cloud-only connection (another device of the same player) doesn't kick this one, and does only cloud requests
            OnlineClient side = await OnlineClient.ConnectAsync(uri, me, "Cloudy", "selftest", default, "", cloudOnly: true);
            var sideGet = await side.RequestAsync<CloudSaveMsg>(new CloudGetReq());
            string? sideOther = await ErrorOf(() => side.RequestAsync<RosterMsg>(new RosterReq()));
            await side.DisposeAsync();
            await Task.Delay(200);
            var still = await a.RequestAsync<CloudSaveMsg>(new CloudGetReq());
            Check(a.Connected && still.Rev == 1 && sideGet.Blob == blob && sideOther == "cloud_only",
                $"cloud: a cloud-only login reads the copy, leaves the player's connection on, and is refused the rest ({sideOther})");

            // (0.13.3) a side connection's name isn't a rename: another device's licence name doesn't change the player's
            OnlineClient sideNamed = await OnlineClient.ConnectAsync(uri, me, "OtherDev", "selftest", default, "", cloudOnly: true);
            await sideNamed.RequestAsync<CloudSaveMsg>(new CloudGetReq());
            await sideNamed.DisposeAsync();
            Check(store.Get(a.Me.Code)!.Name == a.Me.Name, $"cloud: a cloud-only login under another name leaves the player's name ({store.Get(a.Me.Code)!.Name})");

            // (0.13.5) a burst goes in, then one per gap (in the store: that many requests at once would trip the flood limit)
            store.AgeCloud(a.Me.Code, 3600);
            long rev = 1;
            int went = 0;
            while (went < CloudSaveRules.PutBurst + 10 && store.PutCloud(a.Me.Code, rev, sealedBlob, out long burstRev) == Store.CloudPut.Stored)
            {
                rev = burstRev;
                went++;
            }
            // (a second may tick over while the loop runs: one more then)
            Check(went >= CloudSaveRules.PutBurst && went <= CloudSaveRules.PutBurst + 2, $"cloud: {CloudSaveRules.PutBurst} puts close together go in ({went})");
            Check(await ErrorOf(() => a.RequestAsync<CloudPutMsg>(new CloudPutReq { BaseRev = rev, Blob = blob })) == "too_soon",
                "cloud: the next one is refused");
            store.AgeCloud(a.Me.Code, CloudSaveRules.PutGapSeconds);
            var paced = await a.RequestAsync<CloudPutMsg>(new CloudPutReq { BaseRev = rev, Blob = blob });
            rev = paced.Rev;
            string? again = null;
            for (int i = 0; i < 3 && again == null; i++)
            {
                try
                {
                    rev = (await a.RequestAsync<CloudPutMsg>(new CloudPutReq { BaseRev = rev, Blob = blob })).Rev;
                }
                catch (OnlineException ex)
                {
                    again = ex.Code;
                }
            }
            Check(paced.Done && again == "too_soon", $"cloud: a gap later one more goes in, not a new burst ({again})");
            store.AgeCloud(a.Me.Code, 3600);
            var stale = await a.RequestAsync<CloudPutMsg>(new CloudPutReq { BaseRev = 0, Blob = blob });
            Check(!stale.Done && stale.Rev == rev, "cloud: a put from an older rev is a conflict that answers the rev there now");
            var next = await a.RequestAsync<CloudPutMsg>(new CloudPutReq { BaseRev = rev, Blob = blob });
            Check(next.Done && next.Rev == rev + 1, $"cloud: from the current rev it goes in as rev {rev + 1}");
            rev = next.Rev;

            // (0.13.5) watching: a put or a delete on one connection reaches the player's other watching ones at once, and
            // nobody else's; the one that put isn't told about its own
            store.AgeCloud(a.Me.Code, 3600);
            OnlineClient w1 = await OnlineClient.ConnectAsync(uri, me, "Cloudy", "selftest", default, "", cloudOnly: true);
            OnlineClient w2 = await OnlineClient.ConnectAsync(uri, me, "Cloudy", "selftest", default, "", cloudOnly: true);
            var w1Rev = await w1.RequestAsync<CloudWatchMsg>(new CloudWatchReq());
            await w2.RequestAsync<CloudWatchMsg>(new CloudWatchReq());
            await b.RequestAsync<CloudWatchMsg>(new CloudWatchReq());
            var heard2 = Next<CloudChangedEvent>(w2, x => true, ms: 3000);
            var heard1 = Next<CloudChangedEvent>(w1, x => true, ms: 600);
            var heardB = Next<CloudChangedEvent>(b, x => true, ms: 600);
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var w1Put = await w1.RequestAsync<CloudPutMsg>(new CloudPutReq { BaseRev = rev, Blob = blob });
            CloudChangedEvent? got2 = await heard2;
            long heardMs = sw.ElapsedMilliseconds;
            Check(w1Rev.Rev == rev && w1Put.Done && got2 != null && got2.Rev == rev + 1 && !got2.Gone && await heard1 == null && await heardB == null,
                $"cloud: a put on one watching connection reaches the player's other one ({heardMs} ms), not itself, not another player");
            rev = w1Put.Rev;
            await w1.DisposeAsync();
            var heardMain = Next<CloudChangedEvent>(w2, x => true, ms: 3000);
            var mainPut = await a.RequestAsync<CloudPutMsg>(new CloudPutReq { BaseRev = rev, Blob = blob });
            Check(mainPut.Done && (await heardMain)?.Rev == rev + 1, "cloud: a put on the player's main connection is heard too, and a closed watcher is no trouble");
            rev = mainPut.Rev;

            store.AgeCloud(a.Me.Code, 3600);
            string junk = Convert.ToBase64String(new byte[] { 9 }.Concat(new byte[100]).ToArray());
            string huge = Convert.ToBase64String(new byte[] { 1 }.Concat(new byte[CloudSaveRules.MaxBlob]).ToArray());
            Check(await ErrorOf(() => a.RequestAsync<CloudPutMsg>(new CloudPutReq { BaseRev = rev, Blob = junk })) == "bad_blob"
                && await ErrorOf(() => a.RequestAsync<CloudPutMsg>(new CloudPutReq { BaseRev = rev, Blob = "not base64!" })) == "bad_blob",
                "cloud: a blob that isn't a sealed profile is refused");
            Check(await ErrorOf(() => a.RequestAsync<CloudPutMsg>(new CloudPutReq { BaseRev = rev, Blob = huge })) == "too_big",
                "cloud: a blob over the cap is refused");

            // the day's cap (in the store, as above)
            int today = store.Cloud(a.Me.Code)!.PutsToday;
            long stored = rev;
            for (int i = today; i < CloudSaveRules.PutsPerDay; i++)
            {
                if (i % 20 == 0) store.AgeCloud(a.Me.Code, 3600);
                if (store.PutCloud(a.Me.Code, stored, sealedBlob, out long r) != Store.CloudPut.Stored) break;
                stored = r;
            }
            store.AgeCloud(a.Me.Code, 3600);
            Check(store.Cloud(a.Me.Code)!.PutsToday == CloudSaveRules.PutsPerDay
                && await ErrorOf(() => a.RequestAsync<CloudPutMsg>(new CloudPutReq { BaseRev = stored, Blob = blob })) == "too_many",
                $"cloud: {CloudSaveRules.PutsPerDay} puts a day, then refused (stored rev {stored})");

            // delete: the copy goes, the rev goes up by one (0.13.5), and the player's watching devices hear it
            var heardGone = Next<CloudChangedEvent>(w2, x => true, ms: 3000);
            var del = await a.RequestAsync<OkMsg>(new CloudDeleteReq());
            var after = await a.RequestAsync<CloudSaveMsg>(new CloudGetReq());
            var delAgain = await a.RequestAsync<OkMsg>(new CloudDeleteReq());
            CloudChangedEvent? gone = await heardGone;
            Check(del.Done && after.Blob == "" && after.Rev == stored + 1 && !delAgain.Done && gone is { Gone: true } && gone.Rev == stored + 1,
                "cloud: delete drops the copy, raises the rev (nothing old comes back) and tells the watching devices");
            await w2.DisposeAsync();

            // banned
            OnlineClient c = await Connect(uri, OnlineIdentity.Create(), "Banned");
            store.AddMatches(new[] { c.Me.Code });
            store.Ban(store.Get(c.Me.Code)!, "test", 0);
            Check(await ErrorOf(() => c.RequestAsync<CloudSaveMsg>(new CloudGetReq())) == "banned"
                && await ErrorOf(() => c.RequestAsync<CloudPutMsg>(new CloudPutReq { BaseRev = 0, Blob = blob })) == "banned",
                "cloud: a banned profile can't put or get");

            // delete_profile, and a year unseen
            store.AgeCloud(b.Me.Code, 0);
            await b.RequestAsync<CloudPutMsg>(new CloudPutReq { BaseRev = 0, Blob = blob });
            OnlineIdentity idD = OnlineIdentity.Create();
            OnlineClient d = await Connect(uri, idD, "Gone");
            store.AddMatches(new[] { d.Me.Code });
            await d.RequestAsync<CloudPutMsg>(new CloudPutReq { BaseRev = 0, Blob = blob });
            await d.RequestAsync<OkMsg>(new DeleteProfileReq());
            Check(store.Cloud(d.Me.Code) == null, "cloud: delete_profile removes the copy");
            int purged0 = store.PurgeCloud();
            store.AgeCloud(b.Me.Code, 0, (CloudSaveRules.KeepDays + 1) * 86400L);
            int purged1 = store.PurgeCloud();
            Check(purged0 == 0 && purged1 == 1 && store.Cloud(b.Me.Code) == null && store.Cloud(a.Me.Code) != null,
                "cloud: a copy unseen for a year is purged, a recent one stays");

            await a.DisposeAsync();
            await b.DisposeAsync();
            await c.DisposeAsync();
            await app.StopAsync();
        }
    }
}
