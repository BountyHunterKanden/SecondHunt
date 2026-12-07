using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MphRead.Entities;
using MphRecomp.Arenas;
using OpenTK.Mathematics;

namespace MphRead
{
    // The bots' graph built on one thread and on every core (ArenaNav.Threads, owner 12-02: a Prime room's re-import sat
    // minutes at "bot navigation"): the time of each and whether the two graphs are the same, byte for byte (the nodes
    // file, the links with their kinds, every edge and its cost). Rooms are imported ones, as the import builds them
    // (PRIME rooms with the human scan).
    //
    //   -navtime rooms=<room name>;<room name>... [cores=N]   exit 1 when any pair differs; also prints each build's garbage
    //   (MB allocated, GCs) and a 16 ms "frame" thread's worst gap (owner 12-02: the re-import hitched the menu)
    internal static class NavTimeTest
    {
        public static void Run(string[] args)
        {
            string rooms = args.Skip(1).FirstOrDefault(a => a.StartsWith("rooms="))?[6..] ?? "PRIME PHENDRANA SHORELINES";
            if (args.Skip(1).FirstOrDefault(a => a.StartsWith("cores=")) is { } c) ArenaNav.Cores = int.Parse(c[6..]);
            Paths.UpdatePaths(); Paths.ChooseMphPath();
            int reg = EchoesArena.Register(Paths.FileSystem);
            Console.WriteLine($"files {Paths.FileSystem}, {reg} arenas registered, {Environment.ProcessorCount} cores");
            int failed = 0;
            foreach (string room in rooms.Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                RoomMetadata meta = Metadata.GetRoomByName(room).Item1 ?? throw new ArgumentException($"no room {room}");
                var col = Formats.Collision.Collision.GetCollision(meta, roomLayerMask: -1);
                var cinfo = (Formats.Collision.MphCollisionInfo)col.Info;
                var tris = new List<(Vector3, Vector3, Vector3)>();
                foreach (Formats.Collision.CollisionData data in cinfo.Data)
                {
                    var pts = Enumerable.Range(0, data.PointIndexCount).Select(i => cinfo.Points[cinfo.PointIndices[data.PointStartIndex + i]]).ToList();
                    for (int j = 1; j + 1 < pts.Count; j++) tris.Add((pts[0], pts[j], pts[j + 1]));
                }
                var ray = new ArenaRaycaster(tris);
                string archive = Path.GetDirectoryName(Path.Combine(Paths.FileSystem, meta.CollisionPath))!;
                EchoesArena.Info info = System.Text.Json.JsonSerializer.Deserialize<EchoesArena.Info>(File.ReadAllText(Path.Combine(archive, "arena.json")))!;
                List<Vector3> spawns = Read.GetEntities(meta.EntityPath!, -1, firstHunt: false)
                    .Where(e => e.Type == EntityType.PlayerSpawn).Select(e => e.Position).ToList();
                var water = (info.Fluids ?? new()).Where(f => f.Kind == "water")
                    .Select(f => (new Vector3(f.Min[0], f.Min[1], f.Min[2]), new Vector3(f.Max[0], f.Max[1], f.Max[2]))).ToList();
                bool human = room.StartsWith("PRIME ");
                // the import's jump pads (its cannons; a shipped placement file's pads are left out)
                var jumps = info.Cannons.Where(c => !c.Dropped).Select(c => (c.PadV, c.TargetV)).ToList();
                ArenaNav.Graph Build(bool threads)
                {
                    ArenaNav.Threads = threads;
                    // a stand-in for the menu's render thread (owner 12-02: the re-import hitched the menu and its loading
                    // icon): wakes every 16 ms and allocates a little, as a frame does; its longest gap = the worst frame
                    bool done = false;
                    long worst = 0, late = 0;
                    var frame = new System.Threading.Thread(() =>
                    {
                        var tick = System.Diagnostics.Stopwatch.StartNew();
                        while (!System.Threading.Volatile.Read(ref done))
                        {
                            System.Threading.Thread.Sleep(16);
                            _ = new byte[256];
                            long gap = tick.ElapsedMilliseconds;
                            tick.Restart();
                            worst = Math.Max(worst, gap);
                            if (gap > 50) late++;
                        }
                    }) { IsBackground = true, Name = "frame probe" };
                    GC.Collect();
                    long bytes = GC.GetTotalAllocatedBytes(true);
                    int gc0 = GC.CollectionCount(0), gc2 = GC.CollectionCount(2);
                    frame.Start();
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    ArenaNav.Graph g = ArenaNav.Build(ray, spawns, info.KillHeight, jumps, water, human: human);
                    long ms = sw.ElapsedMilliseconds;
                    System.Threading.Volatile.Write(ref done, true);
                    frame.Join();
                    Console.WriteLine($"  {room} {(threads ? $"{ArenaNav.Cores} cores" : "one thread")}: {g.Nodes.Count} nodes, {g.Links.Count} links, {jumps.Count} pads, "
                        + $"{ms} ms ({ArenaNav.LastTimes})");
                    Console.WriteLine($"    allocated {(GC.GetTotalAllocatedBytes(true) - bytes) / (1024 * 1024)} MB, GCs {GC.CollectionCount(0) - gc0} (gen2 {GC.CollectionCount(2) - gc2}); "
                        + $"frame probe worst {worst} ms, {late} gaps over 50 ms");
                    return g;
                }
                ArenaNav.Graph one = Build(false), all = Build(true);
                ArenaNav.Threads = true;
                bool same = ArenaNav.Write(one).AsSpan().SequenceEqual(ArenaNav.Write(all))
                    && one.Links.Count == all.Links.Count && one.Links.Zip(all.Links).All(p => p.First.SequenceEqual(p.Second))
                    && one.Edges.Count == all.Edges.Count && one.Edges.Zip(all.Edges).All(p => p.First.SequenceEqual(p.Second));
                Console.WriteLine($"  {room}: {(same ? "SAME graph" : "DIFFERENT graph")}");
                // ref=<folder>: the graph kept there (written on the first run) must come out again, byte for byte, after a
                // speed change (owner 12-03, the Odin's import still 40 s)
                if (args.Skip(1).FirstOrDefault(a => a.StartsWith("ref=")) is { } refArg)
                {
                    Directory.CreateDirectory(refArg[4..]);
                    string kept = Path.Combine(refArg[4..], room.Replace(' ', '_') + ".nav");
                    byte[] now = ArenaNav.Write(all).Concat(all.Links.SelectMany(l => l).SelectMany(BitConverter.GetBytes))
                        .Concat(all.Edges.SelectMany(e => e).SelectMany(e => BitConverter.GetBytes(e.To).Concat(BitConverter.GetBytes(e.Cost)))).ToArray();
                    if (!File.Exists(kept)) { File.WriteAllBytes(kept, now); Console.WriteLine($"  {room}: kept as {kept}"); }
                    else
                    {
                        bool asKept = File.ReadAllBytes(kept).AsSpan().SequenceEqual(now);
                        Console.WriteLine($"  {room}: {(asKept ? "SAME as kept" : "DIFFERENT from kept")} {kept}");
                        if (!asKept) failed++;
                    }
                }
                if (!same) failed++;
            }
            Console.WriteLine(failed == 0 ? "PASS" : $"FAIL: {failed} room(s) differ");
            Environment.Exit(failed == 0 ? 0 : 1);
        }
    }
}
