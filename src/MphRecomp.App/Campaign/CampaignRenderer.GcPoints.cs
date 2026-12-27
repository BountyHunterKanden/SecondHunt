using System;
using MphRead;
using MphRead.Entities;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace MphRecomp.App;

// Garbage collections where nobody can see them (owner 2026-12-04, after a 51 ms hitch 30 s into an Ice Hive
// match on the Odin: "do whatever you need to do to prevent any hitches like this they will be worse on lower end devices").
// Mono's nursery collection stops the game thread for the whole collection plus the GC bridge's Java GC (48 ms in one sim
// step on the Odin, 18:31:37). It came from the room warm-up's upload garbage (~45 MB in the match's first second, after
// the build's own forced GC) plus ~0.5 MB/s of play, filling the 64 MB nursery (gc_environment.txt) mid-fight.
// So the nursery is emptied at moments the screen holds still and nothing is being played:
// - a match's PRESS FIRE screens (before the first spawn and after a death: the main player waits on FIRE). The room
//   warm-up also runs on a big budget there (RoomWarmGl), so the first spawn finds it all up and collected;
// - the pause menu and Select's map (the game waits under them).
// Only when enough garbage built up (a stop costs about the same however much is in the nursery).
// 12-23 (a 48 ms hitch 22 s into an Odin match): on Mono GetTotalAllocatedBytes(false) stands still between
// collections (sgen-alloc.c: the running threads' bytes are added up only at a collection or a precise call), so "enough
// garbage" was never seen in play and the PRESS FIRE point missed the whole load. The precise count is asked for instead:
// it stops the threads for a moment but collects nothing, and only at a hidden moment, at most every GcPointAskSeconds.
internal sealed partial class CampaignRenderer
{
    const long GcPointMinBytes = 8L << 20;
    const double GcPointAskSeconds = 0.5; // between two precise counts while a hidden moment lasts
    long _gcPointBase = -1; // total allocated at the last nursery collection we saw
    int _gcPointCount = -1;
    long _gcPointQueued; // sound is being queued ahead for the collection since then (GameAudio.Ahead.cs; 0: none due)
    long _gcPointMade;
    const double GcPointQueueSeconds = 0.05; // the longest the collection waits for it
    long _gcPointAsked; // the last precise count's timestamp (0: none in this hidden moment)

    // a match's main player on a PRESS FIRE screen: not alive, its death wait over (or never spawned yet)
    bool MainWaitsToSpawn()
    {
        if (_host == null || _menuBackdrop || !GameState.Multiplayer || PlayerEntity.HostNoLocalSeat || PlayerEntity.HostSpawnAtOnce) return false;
        PlayerEntity main = PlayerEntity.Main;
        return main.Health == 0 && main.RespawnTimer == 0 && !_host.Ended;
    }

    // after the frame's picture and the room warm-up, every frame
    void GcPointFrame(bool menuOpen)
    {
        ThreadAllocProbe.Report("game"); // dev probe: allocations by thread, every 10 s (launch arg allocprobe 1)
        int count = GC.CollectionCount(0);
        if (count != _gcPointCount)
        {
            // a collection happened (ours or the runtime's), which also brought the cheap count up to date: count from here
            _gcPointCount = count;
            _gcPointBase = GC.GetTotalAllocatedBytes(false);
        }
        string? where = menuOpen ? "pause menu" : MapOpen ? "map" : MainWaitsToSpawn() && RoomWarmIdle ? "press FIRE screen" : null;
        if (where == null)
        {
            if (_gcPointQueued != 0)
            {
                _gcPointQueued = 0;
                GameSfxPlayer.EndAhead();
            }
            _gcPointAsked = 0; // the next hidden moment asks on its first frame (a quick FIRE leaves only a few)
            return;
        }
        if (_gcPointQueued != 0)
        {
            if (GameSfxPlayer.QueuedAhead || Stopwatch.GetElapsedTime(_gcPointQueued).TotalSeconds >= GcPointQueueSeconds) GcPointCollect(where);
            return;
        }
        if (_gcPointAsked != 0 && Stopwatch.GetElapsedTime(_gcPointAsked).TotalSeconds < GcPointAskSeconds) return;
        _gcPointAsked = Stopwatch.GetTimestamp();
        long made = GC.GetTotalAllocatedBytes(true) - _gcPointBase;
        if (made < GcPointMinBytes) return;
        // the collection stops the sound mixer too: enough sound queued first, then it runs a frame or two later
        _gcPointMade = made;
        _gcPointQueued = Stopwatch.GetTimestamp();
        GameSfxPlayer.QueueAhead(200);
    }

    void GcPointCollect(string where)
    {
        _gcPointQueued = 0;
        long made = _gcPointMade;
        long t0 = Stopwatch.GetTimestamp();
        GC.Collect(0, GCCollectionMode.Forced, blocking: true);
        GameSfxPlayer.EndAhead();
        Log.Info("MPHPerf", $"gc point ({where}): nursery collected, {made / (1 << 20)} MB since the last, {Stopwatch.GetElapsedTime(t0).TotalMilliseconds:0} ms");
        _gcPointCount = GC.CollectionCount(0);
        _gcPointBase = GC.GetTotalAllocatedBytes(false);
    }
}
