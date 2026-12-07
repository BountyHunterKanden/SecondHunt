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
internal sealed partial class CampaignRenderer
{
    const long GcPointMinBytes = 8L << 20;
    const double GcPointMinSeconds = 20; // when the runtime can't say how much was made (see GcPointFrame)
    long _gcPointBase = -1; // total allocated at the last nursery collection we saw
    int _gcPointCount = -1;
    long _gcPointAt; // its timestamp
    bool _gcPointBytesKnown;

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
        int count = GC.CollectionCount(0);
        long total = GC.GetTotalAllocatedBytes(false);
        if (count != _gcPointCount)
        {
            // a collection happened (ours or the runtime's): count from here
            _gcPointCount = count;
            _gcPointBase = total;
            _gcPointAt = Stopwatch.GetTimestamp();
            return;
        }
        long made = total - _gcPointBase;
        if (made > 0) _gcPointBytesKnown = true;
        bool due = _gcPointBytesKnown ? made >= GcPointMinBytes : Stopwatch.GetElapsedTime(_gcPointAt).TotalSeconds >= GcPointMinSeconds;
        if (!due) return;
        string? where = menuOpen ? "pause menu" : MapOpen ? "map" : MainWaitsToSpawn() && RoomWarmIdle ? "press FIRE screen" : null;
        if (where == null) return;
        long t0 = Stopwatch.GetTimestamp();
        GC.Collect(0, GCCollectionMode.Forced, blocking: true);
        Log.Info("MPHPerf", $"gc point ({where}): nursery collected, {made / (1 << 20)} MB since the last, {Stopwatch.GetElapsedTime(t0).TotalMilliseconds:0} ms");
        _gcPointCount = GC.CollectionCount(0);
        _gcPointBase = GC.GetTotalAllocatedBytes(false);
        _gcPointAt = Stopwatch.GetTimestamp();
    }
}
