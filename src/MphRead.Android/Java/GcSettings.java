package com.mphrecomp.app;

import android.content.ContentProvider;
import android.content.ContentValues;
import android.content.Context;
import android.content.pm.ProviderInfo;
import android.database.Cursor;
import android.net.Uri;

// Mono's garbage collector settings, set before the runtime starts (12-23; gc_environment.txt before that).
// The nursery is where new objects go; a collection (20-50 ms with the Java GC the bridge runs) comes when it's full. A
// bigger one doesn't make a collection longer (its cost follows what is still in use), it only takes memory, so the game's
// own process gets one by the device's memory: matches are then collected at hidden moments (CampaignRenderer.GcPoints.cs)
// long before it fills. The workers (kept checks, move solves, replay prep) and small devices keep the 64 MB of before.
// Plain Java, in a provider that starts ahead of Mono's own (initOrder above MonoRuntimeProvider's 1999999999): Mono reads
// MONO_GC_PARAMS once, at its start. One subclass per process, as Mono's are: a provider only starts in its own process.
public class GcSettings extends ContentProvider {
    @Override
    public void attachInfo(Context context, ProviderInfo info) {
        int mb = 64;
        try {
            if (getClass() == GcSettings.class && android.os.Process.is64Bit()) {
                android.app.ActivityManager.MemoryInfo memory = new android.app.ActivityManager.MemoryInfo();
                ((android.app.ActivityManager) context.getSystemService(Context.ACTIVITY_SERVICE)).getMemoryInfo(memory);
                long gb10 = memory.totalMem / (1L << 20) * 10 / 1024; // tenths of a GB (an "8 GB" device reports ~7.4)
                mb = gb10 >= 70 ? 256 : gb10 >= 52 ? 128 : 64;
            }
        } catch (Throwable t) {
            android.util.Log.w("MPHPerf", "gc settings: " + t);
        }
        try {
            // (the SDK's default concurrent major collector, kept)
            android.system.Os.setenv("MONO_GC_PARAMS", "major=marksweep-conc,nursery-size=" + mb + "m", true);
        } catch (Throwable t) {
            android.util.Log.w("MPHPerf", "gc settings not set: " + t);
        }
        super.attachInfo(context, info);
    }

    @Override public boolean onCreate() { return true; }
    @Override public Cursor query(Uri uri, String[] p, String s, String[] a, String o) { return null; }
    @Override public String getType(Uri uri) { return null; }
    @Override public Uri insert(Uri uri, ContentValues v) { return null; }
    @Override public int delete(Uri uri, String s, String[] a) { return 0; }
    @Override public int update(Uri uri, ContentValues v, String s, String[] a) { return 0; }

    public static class KeptCheck extends GcSettings { }
    public static class MoveSolve0 extends GcSettings { }
    public static class MoveSolve1 extends GcSettings { }
    public static class MoveSolve2 extends GcSettings { }
    public static class MoveSolve3 extends GcSettings { }
    public static class MoveSolve4 extends GcSettings { }
    public static class MoveSolve5 extends GcSettings { }
    public static class ReplayPrep extends GcSettings { }
}
