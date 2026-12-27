using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using MphRead;

namespace MphRecomp.App;

// Sound over the garbage collections the app asks for itself. A collection stops every managed thread, the mixer too, and
// the low-latency track holds only 8 ms (two bursts), so a stop longer than that was heard as a skip: the full collection
// at the end of every room load, which falls into BEGIN GAME's sound while a match builds during the menus' lead-in, and
// the nursery's at PRESS FIRE and the pause menu. Their moment is known, so the mixer first queues as much sound as the
// track can take (80 ms on the Odin), the collection runs under it, and the track goes back to the size it had: the queue
// plays off by itself with no gap, and sound in play is as quick as before.
internal sealed partial class GameSfxPlayer
{
    const int AheadMs = 80;
    const int AheadWaitMs = 40; // the longest a collection waits for the queue (the mixer fills it in a few ms)
    const int HandOverMs = 2500; // a screen's last sounds ring on for 1.5 s after the next screen's player opened

    static readonly List<GameSfxPlayer> s_live = new();

    long _aheadUntil, _ringUntil; // Environment.TickCount64: the queue is held deep until then (a collection; a hand-over)
    volatile bool _aheadFull; // the queue has filled since it went deep
    // the mixer thread's own
    bool _aheadOn;
    int _aheadLeft; // frames to write until it's full

    // every room load ends in a full collection (Scene.OnLoad): under queued sound whenever a player exists
    static GameSfxPlayer() => Scene.HostCollect = CollectUnderSound;

    void JoinLive()
    {
        lock (s_live)
        {
            HandOver();
            s_live.Add(this);
        }
    }

    // another screen takes over: the players open now belong to the one being left, only its last sounds ring on in them.
    // The mixer can be held up while the next screen opens (27 ms on the Odin), so those are queued ahead too. Asked for
    // as the menus start a match, before the match screen is made, and by every new player
    public static void HandOver()
    {
        lock (s_live)
        {
            foreach (GameSfxPlayer p in s_live) Volatile.Write(ref p._ringUntil, Environment.TickCount64 + HandOverMs);
        }
    }

    void LeaveLive()
    {
        lock (s_live) s_live.Remove(this);
    }

    // the mixer thread, before each chunk
    void StepAhead(IPcmTrack track)
    {
        long now = Environment.TickCount64;
        bool want = now < Volatile.Read(ref _aheadUntil) || now < Volatile.Read(ref _ringUntil);
        if (want != _aheadOn)
        {
            _aheadOn = want;
            _aheadLeft = track.HoldAhead(want ? _mixRate * AheadMs / 1000 : 0);
        }
        if (!want) return;
        if (_aheadLeft > 0) _aheadLeft -= _mixChunkFrames;
        else _aheadFull = true;
    }

    // a collection is coming within ms: every running player queues ahead
    internal static void QueueAhead(int ms)
    {
        long until = Environment.TickCount64 + ms;
        lock (s_live)
        {
            foreach (GameSfxPlayer p in s_live)
            {
                if (!p._aheadOn) p._aheadFull = false;
                Volatile.Write(ref p._aheadUntil, until);
            }
        }
    }

    internal static bool QueuedAhead
    {
        get
        {
            lock (s_live)
            {
                foreach (GameSfxPlayer p in s_live)
                {
                    if (!p._aheadFull && !p._mixTrackPaused && !p._mixStop) return false;
                }
            }
            return true;
        }
    }

    // the collection is over: back to the low-latency size
    internal static void EndAhead()
    {
        lock (s_live)
        {
            foreach (GameSfxPlayer p in s_live) Volatile.Write(ref p._aheadUntil, 0);
        }
    }

    // (a loading thread: it can wait the few ms the queue takes)
    static void CollectUnderSound(Action collect)
    {
        long t0 = Stopwatch.GetTimestamp();
        QueueAhead(2000);
        try
        {
            while (!QueuedAhead && Stopwatch.GetElapsedTime(t0).TotalMilliseconds < AheadWaitMs) Thread.Sleep(1);
            double waited = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
            bool full = QueuedAhead;
            collect();
            Log.Info("MPHPerf", $"room load collected in {Stopwatch.GetElapsedTime(t0).TotalMilliseconds - waited:0} ms, "
                + $"sound queued ahead in {waited:0} ms{(full ? "" : " (not full)")}");
        }
        finally
        {
            EndAhead();
        }
    }
}
