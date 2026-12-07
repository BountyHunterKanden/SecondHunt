using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using OpenTK.Mathematics;

namespace MphRecomp.Arenas
{
    // Ray queries against an arena's collision triangles (MPH units, Y up), bucketed on an XZ grid.
    public sealed class ArenaRaycaster
    {
        const float Cell = 4;
        readonly Vector3[] _a, _b, _c, _n;
        // (owner 12-03, the Odin's import still 40 s at bot navigation): the grid flat, cell (x, z) at (x - _x0) * _nz +
        // (z - _z0), its triangles _cellTris[_cellStart[c] .. _cellStart[c + 1]) in the old order (ascending); and each
        // triangle's box, a hair wider, so a cast skips the ones it can't touch before the full test (same hits, same order)
        readonly int _x0, _z0, _nx, _nz;
        readonly int[] _cellStart, _cellTris;
        readonly float[] _loX, _loY, _loZ, _hiX, _hiY, _hiZ;
        const float BoxPad = 1e-3f;

        public int TriangleCount => _a.Length;
        public Vector3 Min { get; }
        public Vector3 Max { get; }

        public ArenaRaycaster(IReadOnlyList<(Vector3 A, Vector3 B, Vector3 C)> tris)
        {
            int n = tris.Count;
            _a = new Vector3[n]; _b = new Vector3[n]; _c = new Vector3[n]; _n = new Vector3[n];
            _loX = new float[n]; _loY = new float[n]; _loZ = new float[n]; _hiX = new float[n]; _hiY = new float[n]; _hiZ = new float[n];
            var min = new Vector3(float.MaxValue); var max = new Vector3(float.MinValue);
            for (int i = 0; i < n; i++)
            {
                (Vector3 a, Vector3 b, Vector3 c) = tris[i];
                _a[i] = a; _b[i] = b; _c[i] = c;
                _n[i] = Vector3.Cross(b - a, c - a).Normalized();
                Vector3 lo = Vector3.ComponentMin(a, Vector3.ComponentMin(b, c)), hi = Vector3.ComponentMax(a, Vector3.ComponentMax(b, c));
                min = Vector3.ComponentMin(min, lo); max = Vector3.ComponentMax(max, hi);
                _loX[i] = lo.X - BoxPad; _loY[i] = lo.Y - BoxPad; _loZ[i] = lo.Z - BoxPad;
                _hiX[i] = hi.X + BoxPad; _hiY[i] = hi.Y + BoxPad; _hiZ[i] = hi.Z + BoxPad;
            }
            Min = min; Max = max;
            if (n == 0)
            {
                _nx = _nz = 0;
                _cellStart = new int[1];
                _cellTris = Array.Empty<int>();
                return;
            }
            _x0 = Key(min.X); _z0 = Key(min.Z);
            _nx = Key(max.X) - _x0 + 1; _nz = Key(max.Z) - _z0 + 1;
            // each triangle in every cell its box covers, as before: counted, then filled in ascending order
            var count = new int[_nx * _nz + 1];
            for (int pass = 0; pass < 2; pass++)
            {
                for (int i = 0; i < n; i++)
                {
                    Vector3 a = _a[i], b = _b[i], c = _c[i];
                    Vector3 lo = Vector3.ComponentMin(a, Vector3.ComponentMin(b, c)), hi = Vector3.ComponentMax(a, Vector3.ComponentMax(b, c));
                    for (int x = Key(lo.X); x <= Key(hi.X); x++)
                    {
                        for (int z = Key(lo.Z); z <= Key(hi.Z); z++)
                        {
                            int cell = (x - _x0) * _nz + (z - _z0);
                            if (pass == 0) count[cell + 1]++;
                            else _cellTris![count[cell]++] = i;
                        }
                    }
                }
                if (pass == 0)
                {
                    for (int k = 1; k < count.Length; k++) count[k] += count[k - 1];
                    _cellStart = (int[])count.Clone();
                    _cellTris = new int[count[^1]];
                }
            }
            _cellStart ??= new int[1];
            _cellTris ??= Array.Empty<int>();
        }

        static int Key(float v) => (int)MathF.Floor(v / Cell);
        [ThreadStatic] static int[]? _seen;
        [ThreadStatic] static int _stamp;

        // first hit along from -> to: (t in 0..1, triangle normal), or null
        public (float T, Vector3 Normal)? Cast(Vector3 from, Vector3 to)
        {
            Vector3 d = to - from;
            Vector3 lo = Vector3.ComponentMin(from, to), hi = Vector3.ComponentMax(from, to);
            float best = float.MaxValue; Vector3 bestN = default;
            int x0 = Key(lo.X), x1 = Key(hi.X), z0 = Key(lo.Z), z1 = Key(hi.Z);
            bool many = (x1 - x0 + 1) * (z1 - z0 + 1) > 1;
            // (cells off the grid hold nothing)
            int cx0 = Math.Max(x0, _x0), cx1 = Math.Min(x1, _x0 + _nx - 1), cz0 = Math.Max(z0, _z0), cz1 = Math.Min(z1, _z0 + _nz - 1);
            // a triangle in several cells is tested once: marked with this cast's stamp in the thread's own array (was a new
            // HashSet a cast; owner 12-02, the bot scan's 7 GB of garbage hitched the menu during an import)
            int[]? seen = null;
            int stamp = 0;
            if (many)
            {
                seen = _seen;
                if (seen == null || seen.Length < _a.Length) _seen = seen = new int[Math.Max(_a.Length, 1024)];
                if (++_stamp == int.MaxValue)
                {
                    Array.Clear(seen);
                    _stamp = 1;
                }
                stamp = _stamp;
            }
            for (int x = cx0; x <= cx1; x++)
            {
                for (int z = cz0; z <= cz1; z++)
                {
                    int cell = (x - _x0) * _nz + (z - _z0);
                    for (int k = _cellStart[cell], end = _cellStart[cell + 1]; k < end; k++)
                    {
                        int i = _cellTris[k];
                        if (many)
                        {
                            if (seen![i] == stamp) continue;
                            seen[i] = stamp;
                        }
                        // a hit on [from, to] lies in both boxes; one past `to` can't beat it or make one
                        if (_hiX[i] < lo.X || _loX[i] > hi.X || _hiY[i] < lo.Y || _loY[i] > hi.Y || _hiZ[i] < lo.Z || _loZ[i] > hi.Z) continue;
                        if (Intersect(from, d, i, out float t) && t < best) { best = t; bestN = _n[i]; }
                    }
                }
            }
            return best <= 1 ? (best, bestN) : null;
        }

        // Moller-Trumbore, both faces
        bool Intersect(Vector3 o, Vector3 d, int i, out float t)
        {
            t = 0;
            Vector3 e1 = _b[i] - _a[i], e2 = _c[i] - _a[i];
            Vector3 p = Vector3.Cross(d, e2);
            float det = Vector3.Dot(e1, p);
            if (MathF.Abs(det) < 1e-9f) return false;
            float inv = 1 / det;
            Vector3 s = o - _a[i];
            float u = Vector3.Dot(s, p) * inv;
            if (u < 0 || u > 1) return false;
            Vector3 q = Vector3.Cross(s, e1);
            float v = Vector3.Dot(d, q) * inv;
            if (v < 0 || u + v > 1) return false;
            t = Vector3.Dot(e2, q) * inv;
            return t >= 0;
        }

        // the floor under p within maxDrop (walkable: normal up), or null
        public Vector3? FloorBelow(Vector3 p, float maxDrop, float minUp = 0.7f)
        {
            (float T, Vector3 Normal)? hit = Cast(p, p - new Vector3(0, maxDrop, 0));
            if (hit is not { } h || h.Normal.Y < minUp) return null;
            return p - new Vector3(0, maxDrop * h.T, 0);
        }
    }

    // A bot navigation graph for an arena, generated from its collision, written as MphRead NodeData version 6:
    // one set of Navigation nodes (id = index) and, per node, a run-length next-hop table over destination ids
    // ((run length, next node) pairs, as PlayerAi.Func213A1A8 reads it). The neighbour list (Offset2) is left empty.
    public static class ArenaNav
    {
        // 2 (2026-10-09, owner: bots "stuck rapidly moving back and forth"): one strongly connected graph (every pair has a
        // route), lips crossed, ledges up to JumpRise linked; arena.json NavVersion, which also turns on PlayerAiUnstick
        // (2026-10-10, still 2: long drops, slides down steep slopes, no way across a pad, pockets retried with longer
        // links; the files differ but say the same thing to the game)
        // 3 (2026-10-10, T7, owner: "Do bots know they have double jump and gravity boost in echoes maps"): links a bot
        // takes with Echoes' double jump (a ledge up to DoubleRise, a gap up to GapMax across) or the Gravity Boost (up
        // out of water), listed by kind in arena.json NavLinks for the bots' link following (PlayerAiUnstick)
        // (2026-10-31, still 3: a jump up a ledge may leave from a step back when the ledge overhangs its foot
        // (TakeOff), pockets retried with long walks along walkways narrower than the grid; owner "bots are never going
        // above the first floor" in Mining Plaza)
        public const int Version = 3;
        public const float Spacing = 4.5f;     // MPH graphs: edges 3-16 units, median 4-6
        const float Height = 1.6f;             // a hunter, -0.5..1.1 around its position
        const float StepUp = 0.6f, MaxDrop = 4f, Sample = 0.5f, LongDrop = 40f;
        // a hunter's jump rises ~2.4 (Samus: speed 1228 / gravity 77, fx32 per DS frame); links may climb one ledge this
        // high, walked into: MPH's bot jumps when it is held against a wall on the ground (PlayerAi _horizColTimer)
        const float JumpRise = 1.9f, JumpCost = 3f;
        // measured (Tools -echoesarena jumpreach, every hunter alike): a jump rises 2.54, Echoes' double jump (second press
        // at the top) 4.75; running (0.24 a step) a double jump carries ~10 across before it is back down to its take-off
        // height (9.7 landing 2 higher); the Gravity Boost held 60 steps lifts 5.6 out of Pipeline's cave (9.5 held long).
        // DoubleRise 3.9 -> 3.6 (2026-10-31, owner: a Noxus bot "stuck trying to jump up a ledge" in Mining Plaza):
        // a bot jumps at the ledge's foot, against the wall, with no run-up; -botprobe linkforce there: every double link up
        // to 3.6 made it, all of 3.7-3.9 bounced off the lip
        const float DoubleRise = 3.6f, GapMax = 4.5f, GapRise = 1.5f, GapDrop = 3f, BoostRise = 7f, MoveCost = 6f;
        // a pad's trigger (ArenaCannons.PadRadius 1.5) plus a hunter's body
        const float PadKeepOut = 2f;
        // how far back from the foot of a ledge a jump up it may leave (TakeOff)
        const float TakeOffBack = 1.2f;

        // how a link is taken (arena.json NavLinks; walking links aren't listed). LinkBridge: a cooked bridge (AddBridges) that
        // isn't a walk, played by its proven move (PlayerEntity.NavKindBridge, PlayerAiUnstick BotLinkTick; 12-07 [bot-cook-ship])
        public const int LinkJump = 1, LinkDouble = 2, LinkGap = 3, LinkBoost = 4, LinkBridge = 5;

        static readonly Dictionary<int, int> _versions = new();

        // an arena registered (info) or gone (null)
        internal static void SetRoom(int roomId, EchoesArena.Info? info)
        {
            lock (_versions)
            {
                if (info == null) _versions.Remove(roomId);
                else _versions[roomId] = info.NavVersion;
                if (info?.NavLinks is { Count: > 0 } list) _links[roomId] = list.Where(l => l.Length >= 3).ToDictionary(l => (l[0], l[1]), l => l[2]);
                else _links.Remove(roomId);
            }
        }

        // this room's bots get MphRead's unstick rule: an Echoes arena whose nav file this version (or later) made
        public static bool Unstick(int roomId)
        {
            lock (_versions) return _versions.TryGetValue(roomId, out int v) && v >= 2;
        }

        public sealed class Graph
        {
            public List<Vector3> Nodes = new();
            public List<List<(int To, float Cost)>> Edges = new();
            public int[,] Next = new int[0, 0];
            // the links taken with a jump, double jump, gap jump or boost: [from, to, kind] (node ids of the written file)
            public List<int[]> Links = new();
            internal Dictionary<(int, int), int> Kinds = new();
            // per room state, over the same Nodes (BuildSets): the next hops of each, written as MPH's node data sets
            // (null: one set, Next)
            public List<int[,]>? Sets;
            // the top set bit is "carrying an octolith" (the second half of Sets avoids the placed pads), not a room state:
            // written flagged in the set index list (0x8000), PlayerAi sets it per bot
            public bool Carrier;
            // the bot paths plan's cook (docs/BOT_MATCH_BEHAVIOUR_PLAN.md steps 2-3, 12-07 [bot-cook-ship]), when Build had
            // seeds: the graph before its one part was kept, with every part that holds a seed (the PC cook's bridge search
            // reads it, ArenaCook.Search), and the check's list: each seed the kept part leaves out (seed index, why)
            public Graph? Cook;
            public List<(int Seed, string Why)> Listed = new();
            // (BuildSets) the seeds the room as a match starts leaves out but a later room state's kept part has (seed, state):
            // reached once the room changes (Mining Plaza's gate, 12-07 [cook-fixes]), so not on the check list
            public List<(int Seed, int State)> LaterState = new();
        }

        // the bots' link kinds per room (arena.json NavLinks): (from, to) -> kind; null = none listed
        static readonly Dictionary<int, Dictionary<(int, int), int>> _links = new();

        public static IReadOnlyDictionary<(int, int), int>? Links(int roomId)
        {
            lock (_versions) return _links.TryGetValue(roomId, out Dictionary<(int, int), int>? l) ? l : null;
        }

        // jumps: one-way flights (jump pads: pad -> landing); the pad's node leaves only by its flight. water: boxes (min,
        // max) whose floors a bot leaves with the Gravity Boost (Pipeline's flooded cave). heavyFrom: jumps from this index on
        // are the map editor's placed pads, which an octolith carrier is too heavy to ride (JumpPadEntity.HostHeavyCarry);
        // carrier: the graph for a bot carrying one, which never steps on those pads nor crosses them (owner 2026-11-01).
        // noBots: boxes with no floor samples (the map maker's no-bot and kill volumes, Q3), so bots never path into them
        // human: the scan that offers what a human can do (docs/BOT_MOVE_SOLVER.md step 1, Prime 1 rooms first): floor as
        // MPH stands on it (normal over 0.5, PlayerCollision's "solid landing", not the 0.7 kept for the tuned arenas), a
        // ledge jumped onto over floor that runs on under it, climbs up to the measured double jump (4.75, not the 3.6
        // a bot made from the wall's foot); the move solver decides which are real
        public static Graph Build(ArenaRaycaster ray, IReadOnlyList<Vector3> anchors, float killHeight,
            IReadOnlyList<(Vector3 From, Vector3 To)>? jumps = null, IReadOnlyList<(Vector3 Min, Vector3 Max)>? water = null,
            Vector2? gridOrigin = null, bool echoesMoves = true, float padReach = 0, int heavyFrom = int.MaxValue, bool carrier = false,
            IReadOnlyList<(Vector3 Min, Vector3 Max)>? noBots = null, float spacing = Spacing, bool keepAll = false, bool human = false,
            IReadOnlyList<Vector3>? stand = null, IReadOnlyList<Vector3>? seeds = null, IReadOnlyList<(Vector3 From, Vector3 To, bool Walk)>? bridges = null)
        {
            bool was = _human;
            _human = human;
            _times?.Clear();
            try
            {
                if (!human)
                {
                    return BuildScan(ray, anchors, killHeight, jumps, water, gridOrigin, echoesMoves, padReach, heavyFrom, carrier, noBots, spacing, keepAll, stand: stand,
                        seeds: seeds, bridges: bridges);
                }
                // the human scan: floor sampled fine (narrow ledges and walkways), then thinned back to about MPH's spacing,
                // keeping each way between the walk parts (a jump, a drop, a bridge) by its own two ends
                Graph fine = BuildScan(ray, anchors, killHeight, jumps, water, gridOrigin, echoesMoves, padReach, heavyFrom, carrier, noBots,
                    MathF.Min(spacing, FineSpacing), keepAll, hops: false, stand: stand, seeds: seeds);
                (List<Vector3> nodes, List<(Vector3 A, Vector3 B, int Kind)> ways) = Thin(fine, jumps, spacing / 1.5f, stand);
                return BuildScan(ray, anchors, killHeight, jumps, water, gridOrigin, echoesMoves, padReach, heavyFrom, carrier, noBots,
                    spacing, keepAll, given: nodes, forced: ways, seeds: seeds, bridges: bridges);
            }
            finally
            {
                _human = was;
            }
        }

        [ThreadStatic] static bool _human;

        // recomp (owner 12-02, a Prime room's re-import sat minutes at "bot navigation" on one core): the scan's per-column,
        // per-node and per-destination work runs on every core; each result is kept in its slot and applied in the old
        // order, so the graph is the same, byte for byte (Tools -navtime checks it). Off: one thread, as before.
        public static bool Threads { get; set; } = true;
        // how many workers at most when on: two cores left free and the workers below normal, for the menu drawn over an
        // import (owner 12-02, vc 824 on every core hitched the menu and its loading icon; as the snow build, HolidayGround)
        public static int Cores { get; set; } = Math.Max(1, Environment.ProcessorCount - 2);
        // the last Build's time per stage on this thread (the import logs it)
        [ThreadStatic] static System.Text.StringBuilder? _times;
        public static string LastTimes => _times?.ToString() ?? "";

        static void Stage(System.Diagnostics.Stopwatch sw, string name)
        {
            (_times ??= new System.Text.StringBuilder()).Append(_times.Length > 0 ? ", " : "").Append(name).Append(' ').Append(sw.ElapsedMilliseconds);
            sw.Restart();
        }

        // f(i) for every i, on every core (the scan's flags carried onto each worker); in order on this thread when off or
        // while a probe traces
        static T[] Each<T>(int count, Func<int, T> f)
        {
            var r = new T[count];
            if (!Threads || Trace != null || count < 2)
            {
                for (int i = 0; i < count; i++) r[i] = f(i);
                return r;
            }
            bool human = _human;
            System.Threading.Tasks.Parallel.For(0, count, new System.Threading.Tasks.ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Cores) },
                () =>
                {
                    (bool, System.Threading.ThreadPriority) was = (_human, System.Threading.Thread.CurrentThread.Priority);
                    _human = human;
                    try { System.Threading.Thread.CurrentThread.Priority = System.Threading.ThreadPriority.BelowNormal; } catch (Exception) { }
                    return was;
                },
                (i, _, was) => { r[i] = f(i); return was; },
                was =>
                {
                    _human = was.Item1;
                    try { System.Threading.Thread.CurrentThread.Priority = was.Item2; } catch (Exception) { }
                });
            return r;
        }

        // the floor slope stood on (Build's human scan: MPH's own)
        static float Stand => _human ? 0.51f : 0.7f;
        const float HumanDoubleRise = 4.75f, HumanStepUp = 0.9f;

        static Graph BuildScan(ArenaRaycaster ray, IReadOnlyList<Vector3> anchors, float killHeight,
            IReadOnlyList<(Vector3 From, Vector3 To)>? jumps, IReadOnlyList<(Vector3 Min, Vector3 Max)>? water,
            Vector2? gridOrigin, bool echoesMoves, float padReach, int heavyFrom, bool carrier,
            IReadOnlyList<(Vector3 Min, Vector3 Max)>? noBots, float spacing, bool keepAll, bool hops = true,
            IReadOnlyList<Vector3>? given = null, IReadOnlyList<(Vector3 A, Vector3 B, int Kind)>? forced = null,
            IReadOnlyList<Vector3>? stand = null, IReadOnlyList<Vector3>? seeds = null, IReadOnlyList<(Vector3 From, Vector3 To, bool Walk)>? bridges = null)
        {
            var g = new Graph();
            bool Wet(Vector3 p) => water?.Any(w => p.X >= w.Min.X && p.X <= w.Max.X && p.Z >= w.Min.Z && p.Z <= w.Max.Z
                && p.Y >= w.Min.Y - 0.5f && p.Y + 0.5f < w.Max.Y) == true;
            // 1. floor samples on an XZ grid, every walkable level of each column, with headroom
            // echoesMoves false: no double jump or Gravity Boost links (First Hunt's arenas: MPH's own moves only). padReach: a
            // pad floating up to this high over the floor beside it is reached by a jump into its trigger (First Hunt's
            // Assault Cradle: the centre lifts are discs 2.9 up, which Samus jumps into from the floor around: -fharena liftjump)
            // gridOrigin: a point the grid passes through (First Hunt's arenas: their centre, where their narrow doorways sit
            // on the axes); default half a step in from the arena's corner
            float x0 = gridOrigin is { } go ? go.X + MathF.Ceiling((ray.Min.X - go.X) / spacing) * spacing : ray.Min.X + spacing / 2;
            float z0 = gridOrigin is { } gz ? gz.Y + MathF.Ceiling((ray.Min.Z - gz.Y) / spacing) * spacing : ray.Min.Z + spacing / 2;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            string tag = given != null ? "rebuild " : hops ? "" : "fine ";
            if (given != null) g.Nodes.AddRange(given);
            // a floor in a no-bot box (Monitor Station's lava floor, the map maker's no-bot and kill volumes)
            bool Barred(Vector3 f) => noBots?.Any(b => f.X >= b.Min.X && f.X <= b.Max.X && f.Z >= b.Min.Z && f.Z <= b.Max.Z
                && f.Y >= b.Min.Y - 0.5f && f.Y <= b.Max.Y) == true;
            // (12-05, owner "Fix it in the importer") or a floor with one beside it at its level: within 1.4 m, from
            // 0.6 under it to 0.8 over, the bots' own test for a node at a hazard's edge (PlayerAiHazard.cs HazardEdgeKind).
            // Monitor Station's lava has rock slivers and ditches a few cm over its top, where a bot sent to the node stood
            // in the lava beside it (link 365 -> 11: stuck there 30 s, burning) and the hazard layer refused ~200 links
            bool BarredBeside(Vector3 f)
            {
                if (noBots == null || !noBots.Any(b => f.X >= b.Min.X - 1.4f && f.X <= b.Max.X + 1.4f && f.Z >= b.Min.Z - 1.4f && f.Z <= b.Max.Z + 1.4f
                    && f.Y >= b.Min.Y - 1.3f && f.Y <= b.Max.Y + 0.6f))
                {
                    return false;
                }
                for (int i = 0; i < 16; i++)
                {
                    float a = (i % 8) * MathF.PI / 4, d = i < 8 ? 0.8f : 1.4f;
                    var top = new Vector3(f.X + MathF.Cos(a) * d, f.Y + 0.8f, f.Z + MathF.Sin(a) * d);
                    if (ray.Cast(top, top - Vector3.UnitY * 1.4f) is { } h && h.Normal.Y >= Stand
                        && Barred(new Vector3(top.X, top.Y - 1.4f * h.T, top.Z)))
                    {
                        return true;
                    }
                }
                return false;
            }
            // (12-05) or a floor within 0.8 m of a deadly drop: no floor under that spot above the kill height.
            // Spires' nodes 82, 106, 107, 114 sat 0.35-0.7 m from the void on a ledge a jump up from their neighbours; the
            // bot jumped up, ran on past the node and fell to its death (9 links died, with stored moves on or off)
            bool DeadlyBeside(Vector3 f)
            {
                for (int i = 0; i < 16; i++)
                {
                    float a = (i % 8) * MathF.PI / 4, d = i < 8 ? 0.4f : 0.8f;
                    var top = new Vector3(f.X + MathF.Cos(a) * d, f.Y + 0.8f, f.Z + MathF.Sin(a) * d);
                    // (a spot behind a wall, outside the room's shell, has no floor under it either: not a drop)
                    if (ray.Cast(f + Vector3.UnitY * 0.8f, top) is null && ray.Cast(top, new Vector3(top.X, killHeight, top.Z)) is null) return true;
                }
                return false;
            }
            // (a column of the grid per worker, the columns' floors added in the old order)
            List<Vector3> Column(float x)
            {
                var found = new List<Vector3>();
                for (float z = z0; z < ray.Max.Z; z += spacing)
                {
                    float top = ray.Max.Y + 1;
                    while (top > ray.Min.Y)
                    {
                        var from = new Vector3(x, top, z);
                        (float T, Vector3 Normal)? hit = ray.Cast(from, new Vector3(x, ray.Min.Y - 1, z));
                        if (hit is not { } h) break;
                        float y = top - (top - (ray.Min.Y - 1)) * h.T;
                        var floor = new Vector3(x, y, z);
                        if (h.Normal.Y >= Stand && y > killHeight + 0.5f && ray.Cast(floor + Vector3.UnitY * 0.05f, floor + Vector3.UnitY * (Height + 0.3f)) == null
                            && !Barred(floor) && !BarredBeside(floor) && !DeadlyBeside(floor)
                            && (!_human || Footing(ray, floor) || NearStand(stand, floor)))
                        {
                            found.Add(floor);
                        }
                        top = y - 0.05f;
                    }
                }
                return found;
            }
            if (given == null)
            {
                var xs = new List<float>();
                for (float x = x0; x < ray.Max.X; x += spacing) xs.Add(x);
                foreach (List<Vector3> column in Each(xs.Count, k => Column(xs[k]))) g.Nodes.AddRange(column);
                // the owner's "bots can stand here" marks (the placer's Bot paths, BotMarks.cs): each spot a node itself
                foreach (Vector3 s in stand ?? Array.Empty<Vector3>())
                {
                    if (!g.Nodes.Any(p => (p - s).LengthSquared < 0.09f)) g.Nodes.Add(s);
                }
                // (the cook's seeds, 12-07 [bot-cook-ship]) a placed pickup or mode marker with no floor sample beside it, over
                // floor no grid column landed on: a node on the floor right under it (Mining Plaza's spawns between the columns)
                foreach (Vector3 s in seeds ?? Array.Empty<Vector3>())
                {
                    if (g.Nodes.Any(p => Beside(p, s))) continue;
                    if (SeedFloor(ray, s, noBots) is { } f) g.Nodes.Add(f);
                }
            }
            Stage(sw, tag + "floor");
            // pads: the ones ridden; blocked: the carrier's placed pads, kept as nodes (same ids either way) but never walked onto
            // (a jump to its own pad is a pad no bot rides: its landing follows something that moves, so no graph can say where
            // it lands; blocked for every bot. Main Quarry's pad 3 on the crane's magnet, owner 12-07 "Yes, after the install")
            var pads = new List<(int From, int To)>();
            var blocked = new List<(int From, int To)>();
            int jumpIndex = 0;
            foreach ((Vector3 from, Vector3 to) in jumps ?? Array.Empty<(Vector3, Vector3)>())
            {
                g.Nodes.Add(from);
                g.Nodes.Add(to);
                bool heavyHere = jumpIndex++ >= heavyFrom;
                (from == to || carrier && heavyHere ? blocked : pads).Add((g.Nodes.Count - 2, g.Nodes.Count - 1));
            }
            // 2. walk links to nearby nodes (one-way where it's a drop), and jumps up a ledge
            int n = g.Nodes.Count;
            for (int i = 0; i < n; i++) g.Edges.Add(new List<(int, float)>());
            float reach = Spacing * 1.5f;
            // (each node's links found on a worker, kind 0 = a walk, then added in the old order)
            List<(int J, float Cost, int Kind)>[] near = Each(n, i =>
            {
                var found = new List<(int, float, int)>();
                for (int j = 0; j < n; j++)
                {
                    if (i == j) continue;
                    Vector3 a = g.Nodes[i], b = g.Nodes[j];
                    if ((a.Xz - b.Xz).LengthSquared > reach * reach || b.Y - a.Y > reach || a.Y - b.Y > MaxDrop) continue;
                    if (Walkable(ray, a, b) is bool jump)
                    {
                        found.Add((j, (b - a).Length + (jump ? JumpCost : 0), jump ? LinkJump : 0));
                    }
                    // Echoes' moves (version 3): a ledge too high for one jump, out of water with the boost, a gap
                    else if (echoesMoves && Walkable(ray, a, b, rise: _human ? HumanDoubleRise : DoubleRise) == true)
                    {
                        found.Add((j, (b - a).Length + MoveCost, LinkDouble));
                    }
                    else if (echoesMoves && Wet(a) && Walkable(ray, a, b, rise: BoostRise) == true)
                    {
                        found.Add((j, (b - a).Length + MoveCost, LinkBoost));
                    }
                    else if (Walkable(ray, a, b, gap: true) == true)
                    {
                        found.Add((j, (b - a).Length + MoveCost, LinkGap));
                    }
                }
                return found;
            });
            for (int i = 0; i < n; i++)
            {
                foreach ((int j, float cost, int kind) in near[i])
                {
                    g.Edges[i].Add((j, cost));
                    if (kind != 0) g.Kinds[(i, j)] = kind;
                }
            }
            Stage(sw, tag + "links");
            // the human scan's thinned graph: the ways between walk parts the fine scan found, by their own ends
            if (forced != null)
            {
                var at = new Dictionary<Vector3, int>();
                for (int i = 0; i < n; i++) at.TryAdd(g.Nodes[i], i);
                foreach ((Vector3 fa, Vector3 fb, int kind) in forced)
                {
                    if (!at.TryGetValue(fa, out int i) || !at.TryGetValue(fb, out int j) || g.Edges[i].Any(e => e.To == j)) continue;
                    g.Edges[i].Add((j, (fb - fa).Length + (kind == LinkJump ? JumpCost : kind != 0 ? MoveCost : 0)));
                    if (kind != 0) g.Kinds[(i, j)] = kind;
                }
            }
            // long drops: stepping off a ledge to any floor further below (MPH has no fall damage). Without these, a ledge or
            // pad landing left only by a drop over MaxDrop was a pocket the component step threw away (Spider Complex: both
            // pads and their y 23.5 top, the y 5.1 east ledge: 33 of 144 nodes, and bots up there gave up)
            List<(int J, float Cost)>[] drops = Each(n, i =>
            {
                var found = new List<(int, float)>();
                for (int j = 0; j < n; j++)
                {
                    if (i == j) continue;
                    Vector3 a = g.Nodes[i], b = g.Nodes[j];
                    if ((a.Xz - b.Xz).LengthSquared > reach * reach || a.Y - b.Y <= MaxDrop) continue;
                    if (Walkable(ray, a, b, LongDrop) == false) found.Add((j, (b - a).Length));
                }
                return found;
            });
            for (int i = 0; i < n; i++) g.Edges[i].AddRange(drops[i]);
            Stage(sw, tag + "drops");
            foreach ((int from, int to) in pads)
            {
                g.Edges[from].Clear();   // stepping on a pad launches you
                g.Edges[from].Add((to, (g.Nodes[to] - g.Nodes[from]).Length * 0.5f));
            }
            // nor does any other way cross a pad: a floor node 0.6 from Spider Complex's centre pad had bots launched on the
            // way to it, steering back to it in the air and landing on the pad again, over and over
            bool OnPad(Vector3 p, int pad) => (p.Xz - g.Nodes[pad].Xz).Length < PadKeepOut && p.Y > g.Nodes[pad].Y - 0.5f && p.Y < g.Nodes[pad].Y + 1.5f;
            bool Crosses(Vector3 a, Vector3 b, int pad)
            {
                Vector2 d = b.Xz - a.Xz;
                float t = d.LengthSquared > 0 ? Math.Clamp(Vector2.Dot(g.Nodes[pad].Xz - a.Xz, d) / d.LengthSquared, 0, 1) : 0;
                return OnPad(Vector3.Lerp(a, b, t), pad);
            }
            // i -> j would walk over a pad that isn't j (pads themselves leave only by their flight)
            // (a carrier's blocked pad isn't a way even to itself; off one it was standing on, it walks)
            // (plain loops: the lambdas this was made a closure and two delegates a call, millions in the pockets' pairs)
            bool PadInWay(int i, int j)
            {
                foreach ((int from, _) in pads)
                {
                    if (from != j && (from == i || OnPad(g.Nodes[i], from) || Crosses(g.Nodes[i], g.Nodes[j], from))) return true;
                }
                foreach ((int from, _) in blocked)
                {
                    if (from == j || from != i && (OnPad(g.Nodes[i], from) || Crosses(g.Nodes[i], g.Nodes[j], from))) return true;
                }
                return false;
            }
            var padFrom = new bool[n];
            foreach ((int from, _) in pads) padFrom[from] = true;
            for (int i = 0; i < n; i++)
            {
                if (pads.Any(q => q.From == i)) continue;
                g.Edges[i].RemoveAll(e => PadInWay(i, e.To));
            }
            if (padReach > 0)
            {
                foreach ((int pad, _) in pads)
                {
                    Vector3 p = g.Nodes[pad];
                    for (int i = 0; i < n; i++)
                    {
                        Vector3 a = g.Nodes[i];
                        float up = p.Y - a.Y;
                        if (up <= JumpRise || up > padReach || (a.Xz - p.Xz).Length > Spacing || pads.Any(q => q.From == i)
                            || g.Edges[i].Any(e => e.To == pad) || ray.Cast(a + Vector3.UnitY * 0.8f, new Vector3(p.X, a.Y + 0.8f, p.Z)) != null)
                        {
                            continue;
                        }
                        g.Edges[i].Add((pad, (p - a).Length + JumpCost));
                        g.Kinds[(i, pad)] = LinkJump;
                    }
                }
            }
            // the human scan's bridges: between parts no scanned way joins, a jump a human would try (up to the double jump,
            // across, or down), offered when the hunter's box clears an arc over; the move solver proves or drops them
            Stage(sw, tag + "pads");
            if (_human && given == null)
            {
                Bridges(ray, g, n, reach, pads.Select(q => q.From).ToHashSet(), echoesMoves);
                Stage(sw, tag + "bridges");
            }
            // 3. keep what the spawns' component can reach and come back from
            var starts = anchors.Select(p => Nearest(g.Nodes, p)).Where(k => k >= 0).Distinct().ToList();
            // (the cook's bridges, 12-07 [bot-cook-ship]: the links the PC cook proved with the move solver, shipped with the app,
            // ArenaCook.Shipped; an island with a proven way in and out is then part of the kept component)
            if (hops && !keepAll && bridges != null) AddBridges(g, bridges);
            var keep = keepAll ? Enumerable.Repeat(true, n).ToArray() : StrongComponentOf(g, starts);
            // pockets left out: try longer ways down out of them and into them (Spider Complex's east ledge is left only down
            // a narrow ramp, with no floor node in reach on a straight line past the void beside it), then keep again
            if (!keepAll && keep.Contains(false))
            {
                float far = reach * 2.5f;
                bool[] kept = keep;
                List<(int J, float Cost)>[] longer = Each(n, i =>
                {
                    var found = new List<(int, float)>();
                    for (int j = 0; j < n; j++)
                    {
                        if (i == j || kept[i] && kept[j] || padFrom[i]) continue;
                        Vector3 a = g.Nodes[i], b = g.Nodes[j];
                        // (the distance first: the pad test is the dearer one, and both only skip)
                        if ((a.Xz - b.Xz).LengthSquared <= reach * reach || (a.Xz - b.Xz).LengthSquared > far * far || PadInWay(i, j)) continue;
                        if (a.Y - b.Y >= StepUp && Walkable(ray, a, b, LongDrop) == false) found.Add((j, (b - a).Length));
                        // a walkway narrower than the grid, which no row of nodes lands on (Mining Plaza's east bridge,
                        // ~3 wide on a slant between rows 4.5 apart): walked end to end
                        else if (MathF.Abs(a.Y - b.Y) < StepUp && Walkable(ray, a, b) == false) found.Add((j, (b - a).Length));
                    }
                    return found;
                });
                bool added = false;
                for (int i = 0; i < n; i++)
                {
                    g.Edges[i].AddRange(longer[i]);
                    added |= longer[i].Count > 0;
                }
                if (added) keep = StrongComponentOf(g, starts);
                Stage(sw, tag + "pockets");
            }
            // (the cook's seeds) the parts holding a seed: the human scan's fine pass keeps them, so the thinned rebuild has their
            // floor; the last pass hands them to the PC cook (Graph.Cook) and lists each seed the kept part leaves out
            Graph? cook = null;
            List<(int, string)>? listed = null;
            if (!keepAll && seeds is { Count: > 0 })
            {
                bool[] seedKeep = SeedParts(g, keep, seeds);
                if (!hops) keep = seedKeep;
                else
                {
                    listed = Check(ray, g, keep, seeds, noBots);
                    cook = new Graph { Nodes = new List<Vector3>(g.Nodes), Edges = g.Edges.Select(l => l.ToList()).ToList(), Kinds = new Dictionary<(int, int), int>(g.Kinds) };
                    Compact(cook, seedKeep);
                }
            }
            Compact(g, keep);
            g.Cook = cook;
            if (listed != null) g.Listed = listed;
            // 4. next hops: shortest paths to each destination over the reversed graph
            // (keepAll: a probe's look at every part, no routes)
            if (!keepAll && hops)
            {
                g.Next = Hops(g.Nodes.Count, g.Edges);
                Stage(sw, tag + "routes");
            }
            return g;
        }

        const float FineSpacing = 1.5f;
        const int WaysPerPair = 2;

        // floor around one of the owner's "bots can stand here" marks (BotMarks.StandKeep across, a level above or below
        // is another floor): kept whatever its footing
        static bool NearStand(IReadOnlyList<Vector3>? stand, Vector3 p)
        {
            if (stand == null) return false;
            foreach (Vector3 s in stand)
            {
                if ((p.Xz - s.Xz).LengthSquared <= BotMarks.StandKeep * BotMarks.StandKeep && MathF.Abs(p.Y - s.Y) < 1f) return true;
            }
            return false;
        }

        // the fine graph thinned: every end of a way between walk parts (the parts of its plain walk links), then floor
        // nodes no closer than 2/3 of the grid spacing to one already taken; the rebuild links them again with the same checks
        // the human scan: a spot a player can stand still on, not a lone facet or a crease a ray happens to hit: floor
        // MPH stands on, level with it, under at least three of four points a body's half width (0.35) around
        static bool Footing(ArenaRaycaster ray, Vector3 p)
        {
            int held = 0;
            foreach ((float dx, float dz) in new[] { (0.35f, 0f), (-0.35f, 0f), (0f, 0.35f), (0f, -0.35f) })
            {
                var top = new Vector3(p.X + dx, p.Y + 0.35f, p.Z + dz);
                if (ray.Cast(top, top - Vector3.UnitY * 0.7f) is { } h && h.Normal.Y >= Stand) held++;
            }
            return held >= 3;
        }

        static (List<Vector3> Nodes, List<(Vector3 A, Vector3 B, int Kind)> Ways) Thin(Graph fine, IReadOnlyList<(Vector3 From, Vector3 To)>? jumps, float radius,
            IReadOnlyList<Vector3>? stand = null)
        {
            int n = fine.Nodes.Count;
            var kind = new Dictionary<(int, int), int>();
            foreach (int[] l in fine.Links) kind[(l[0], l[1])] = l[2];
            var walks = new List<List<(int To, float Cost)>>();
            for (int i = 0; i < n; i++) walks.Add(fine.Edges[i].Where(e => !kind.ContainsKey((i, e.To))).ToList());
            int[] part = Components(n, walks, out _);
            var padEnds = new HashSet<Vector3>((jumps ?? Array.Empty<(Vector3, Vector3)>()).SelectMany(q => new[] { q.From, q.To }));
            var best = new Dictionary<(int, int), List<(float D, int I, int J)>>();
            for (int i = 0; i < n; i++)
            {
                foreach ((int j, float c) in fine.Edges[i])
                {
                    if (part[i] == part[j] && !kind.ContainsKey((i, j))) continue;
                    if (padEnds.Contains(fine.Nodes[i]) || padEnds.Contains(fine.Nodes[j])) continue;
                    if (part[i] == part[j]) continue; // a jump inside a walk part: the walk is there
                    var key = (part[i], part[j]);
                    if (!best.TryGetValue(key, out var list)) best[key] = list = new List<(float, int, int)>();
                    list.Add((c, i, j));
                }
            }
            var ways = new List<(Vector3, Vector3, int)>();
            var taken = new List<Vector3>();
            var mark = new bool[n];
            foreach (var list in best.Values)
            {
                foreach ((_, int i, int j) in list.OrderBy(w => w.D).Take(WaysPerPair))
                {
                    ways.Add((fine.Nodes[i], fine.Nodes[j], kind.TryGetValue((i, j), out int k) ? k : 0));
                    foreach (int e in new[] { i, j }) if (!mark[e]) { mark[e] = true; taken.Add(fine.Nodes[e]); }
                }
            }
            // the owner's stand marks are kept as they are (BotMarks.cs)
            for (int i = 0; i < n && stand != null; i++)
            {
                if (!mark[i] && stand.Any(s => (s - fine.Nodes[i]).LengthSquared < 0.09f)) { mark[i] = true; taken.Add(fine.Nodes[i]); }
            }
            for (int i = 0; i < n; i++)
            {
                Vector3 p = fine.Nodes[i];
                if (mark[i] || padEnds.Contains(p)) continue;
                if (taken.Any(t => (t.Xz - p.Xz).LengthSquared < radius * radius && MathF.Abs(t.Y - p.Y) < 1.2f)) continue;
                taken.Add(p);
            }
            return (taken, ways);
        }

        const int BridgesPerPair = 4;

        // a long jump across a gap with the second press late in the fall (Monitor Station's walkway to the east ledge, ~14
        // across, the owner's replay 2026-11-21): Echoes' moves only, landing at most LongRise up
        const float LongReach = 15f, LongRise = 1.5f, LongDetour = 2.5f;

        // cost from i over walk links and plain jumps (no Echoes moves, gaps or bridges: links the scan only guesses at),
        // up to limit; beyond it, infinity
        static float[] OnFoot(Graph g, int n, int i, float limit)
        {
            var cost = new float[n];
            Array.Fill(cost, float.PositiveInfinity);
            cost[i] = 0;
            var queue = new PriorityQueue<int, float>();
            queue.Enqueue(i, 0);
            while (queue.TryDequeue(out int u, out float c))
            {
                if (c > cost[u]) continue;
                foreach ((int v, float e) in g.Edges[u])
                {
                    if (v >= n || g.Kinds.TryGetValue((u, v), out int kind) && kind != LinkJump) continue;
                    float nc = c + e;
                    if (nc < cost[v] && nc <= limit) { cost[v] = nc; queue.Enqueue(v, nc); }
                }
            }
            return cost;
        }

        static void Bridges(ArenaRaycaster ray, Graph g, int n, float reach, HashSet<int> pads, bool echoesMoves)
        {
            int[] comp = Components(n, g.Edges, out int parts);
            // which part reaches which (over the parts' graph)
            var next = new HashSet<int>[parts];
            for (int c = 0; c < parts; c++) next[c] = new HashSet<int>();
            for (int i = 0; i < n; i++) foreach ((int j, _) in g.Edges[i]) if (comp[i] != comp[j]) next[comp[i]].Add(comp[j]);
            var reaches = new bool[parts][];
            for (int c = 0; c < parts; c++) reaches[c] = Flood(parts, new List<int> { c }, k => next[k]);
            // the candidates per node on the workers: (j, key, d, whether the arc clears; null where that node's own best
            // already beat it, so the global best, which holds those and more, beats it too), then the old one-by-one pick
            // replayed over them in the old order (same lists, same sort, same trims)
            static void Keep(Dictionary<(int, int), List<(float D, int I, int J)>> into, (int, int) key, float d, int i, int j)
            {
                if (!into.TryGetValue(key, out var list)) into[key] = list = new List<(float, int, int)>();
                list.Add((d, i, j));
                list.Sort((x, y) => x.D.CompareTo(y.D));
                if (list.Count > BridgesPerPair) list.RemoveAt(list.Count - 1);
            }
            static bool Beaten(Dictionary<(int, int), List<(float D, int I, int J)>> best, (int, int) key, float d)
                => best.TryGetValue(key, out var list) && list.Count >= BridgesPerPair && d >= list[^1].D;
            List<(int J, (int, int) Key, float D, bool? Clear)>[] tries = Each(n, i =>
            {
                var found = new List<(int, (int, int), float, bool?)>();
                if (pads.Contains(i)) return found;
                var mine = new Dictionary<(int, int), List<(float D, int I, int J)>>();
                // (a long jump's test: how far i's walks and plain jumps get, up to LongDetour times the jump)
                float[]? around = null;
                for (int j = 0; j < n; j++)
                {
                    if (comp[i] == comp[j]) continue;
                    Vector3 a = g.Nodes[i], b = g.Nodes[j];
                    float h = (a.Xz - b.Xz).Length;
                    // (a long jump is offered where the way around on foot, by walks and plain jumps, is LongDetour times
                    // longer or more, even between parts the scan's untried links join: the owner's walkway jump had the
                    // ledge "reached" down a drop and up a jump the solver dropped)
                    bool far = h > reach;
                    if (far ? !echoesMoves || h > LongReach : reaches[comp[i]][comp[j]]) continue;
                    if (b.Y - a.Y > (far ? LongRise : HumanDoubleRise) || a.Y - b.Y > MaxDrop) continue;
                    if (far)
                    {
                        around ??= OnFoot(g, n, i, LongReach * LongDetour);
                        if (around[j] <= h * LongDetour) continue;
                    }
                    var key = (comp[i], comp[j] + (far ? parts : 0));
                    float d = h + MathF.Max(0, b.Y - a.Y) * 2;
                    if (Beaten(mine, key, d)) { found.Add((j, key, d, null)); continue; }
                    bool clear = ArcClear(ray, a, b);
                    found.Add((j, key, d, clear));
                    if (clear) Keep(mine, key, d, i, j);
                }
                return found;
            });
            var best = new Dictionary<(int, int), List<(float D, int I, int J)>>();
            for (int i = 0; i < n; i++)
            {
                foreach ((int j, (int, int) key, float d, bool? clear) in tries[i])
                {
                    if (Beaten(best, key, d)) continue;
                    if (!(clear ?? ArcClear(ray, g.Nodes[i], g.Nodes[j]))) continue;
                    Keep(best, key, d, i, j);
                }
            }
            foreach (var list in best.Values)
            {
                foreach ((_, int i, int j) in list)
                {
                    g.Edges[i].Add((j, (g.Nodes[j] - g.Nodes[i]).Length + MoveCost));
                    g.Kinds[(i, j)] = LinkDouble;
                }
            }
        }

        // a jump's box clears: up from a to a height over both ends, across, down onto b (a few heights tried, highest last)
        static bool ArcClear(ArenaRaycaster ray, Vector3 a, Vector3 b)
        {
            float top = MathF.Max(a.Y, b.Y);
            for (float over = 0.4f; over <= 1.6f; over += 0.6f)
            {
                float y = top + over;
                if (y - a.Y > HumanDoubleRise + 0.4f) break;
                bool clear = true;
                foreach (float off in new[] { 0.3f, 0.8f, Height })
                {
                    Vector3 a0 = a + Vector3.UnitY * off, b0 = b + Vector3.UnitY * off;
                    Vector3 a1 = new(a.X, y + off, a.Z), b1 = new(b.X, y + off, b.Z);
                    if (ray.Cast(a0, a1) != null || ray.Cast(a1, b1) != null || ray.Cast(b1, b0) != null) { clear = false; break; }
                }
                if (clear) return true;
            }
            return false;
        }

        // strongly connected components (Kosaraju, iterative): each node's part
        internal static int[] Components(int n, List<List<(int To, float Cost)>> edges, out int parts)
        {
            var order = new List<int>(n);
            var seen = new bool[n];
            for (int s = 0; s < n; s++)
            {
                if (seen[s]) continue;
                var stack = new Stack<(int V, int K)>();
                stack.Push((s, 0));
                seen[s] = true;
                while (stack.Count > 0)
                {
                    (int v, int k) = stack.Pop();
                    if (k < edges[v].Count)
                    {
                        stack.Push((v, k + 1));
                        int w = edges[v][k].To;
                        if (!seen[w]) { seen[w] = true; stack.Push((w, 0)); }
                    }
                    else order.Add(v);
                }
            }
            var rev = new List<int>[n];
            for (int i = 0; i < n; i++) rev[i] = new List<int>();
            for (int i = 0; i < n; i++) foreach ((int j, _) in edges[i]) rev[j].Add(i);
            var comp = new int[n];
            Array.Fill(comp, -1);
            parts = 0;
            for (int o = n - 1; o >= 0; o--)
            {
                int s = order[o];
                if (comp[s] >= 0) continue;
                var stack = new Stack<int>();
                stack.Push(s);
                comp[s] = parts;
                while (stack.Count > 0)
                {
                    foreach (int w in rev[stack.Pop()])
                    {
                        if (comp[w] < 0) { comp[w] = parts; stack.Push(w); }
                    }
                }
                parts++;
            }
            return comp;
        }

        internal static int[,] Hops(int n, List<List<(int To, float Cost)>> edges)
        {
            var next = new int[n, n];
            var rev = new List<List<(int, float)>>();
            for (int i = 0; i < n; i++) rev.Add(new List<(int, float)>());
            for (int i = 0; i < n; i++) foreach ((int j, float c) in edges[i]) rev[j].Add((i, c));
            // (a destination per worker; each fills only its own column of next)
            Each(n, dst =>
            {
                var dist = new float[n];
                Array.Fill(dist, float.MaxValue);
                dist[dst] = 0;
                var pq = new PriorityQueue<int, float>();
                pq.Enqueue(dst, 0);
                while (pq.TryDequeue(out int u, out float du))
                {
                    if (du > dist[u]) continue;
                    foreach ((int v, float c) in rev[u])
                    {
                        if (du + c < dist[v]) { dist[v] = du + c; pq.Enqueue(v, dist[v]); }
                    }
                }
                for (int src = 0; src < n; src++)
                {
                    int hop = src;
                    if (src != dst && dist[src] < float.MaxValue)
                    {
                        float best = float.MaxValue;
                        foreach ((int v, float c) in edges[src])
                        {
                            if (dist[v] < float.MaxValue && c + dist[v] < best) { best = c + dist[v]; hop = v; }
                        }
                    }
                    next[src, dst] = hop;
                }
                return 0;
            });
            return next;
        }

        // a room whose collision changes during a match (Mining Plaza's pillars: 2^k states, bit i = pillar i down): one
        // graph per state, on one list of nodes (each state's kept nodes, merged), so MPH's node data sets switch the bots'
        // routes when the room changes (PlayerAi.UpdateNodeDataSetSelection, Room.NodeData.SetSelector). A node a state
        // lacks (a floor the rubble covers, the top of the fallen column while it stands) routes to the nearest one it has.
        public static Graph BuildSets(IReadOnlyList<ArenaRaycaster> rays, IReadOnlyList<Vector3> anchors, float killHeight,
            IReadOnlyList<(Vector3 From, Vector3 To)>? jumps = null, IReadOnlyList<(Vector3 Min, Vector3 Max)>? water = null,
            int heavyFrom = int.MaxValue, IReadOnlyList<Vector3>? stand = null, bool human = false,
            IReadOnlyList<Vector3>? seeds = null, IReadOnlyList<(Vector3 From, Vector3 To, bool Walk)>? bridges = null)
        {
            // placed pads (heavyFrom): the states again as an octolith carrier walks them, one more set bit on top (Carrier)
            // human: each state's graph from the human scan (any-map plan B, 12-04: Echoes rooms too)
            bool carrier = jumps != null && heavyFrom < jumps.Count;
            Graph[] states = rays.Select(r => Build(r, anchors, killHeight, jumps, water, stand: stand, human: human, seeds: seeds, bridges: bridges))
                .Concat(carrier ? rays.Select(r => Build(r, anchors, killHeight, jumps, water, heavyFrom: heavyFrom, carrier: true, stand: stand, human: human,
                    seeds: seeds, bridges: bridges)) : Enumerable.Empty<Graph>())
                .ToArray();
            // (the cook: the first state's, the room as a match starts; Mining Plaza's base state)
            // (the check, 12-07 [cook-fixes], owner on Mining Plaza's Deathalt "the death alt can only be grabbed after that gate
            // opens": a seed counts as reached when any room state's kept part has it; listed only when every state lists it.
            // The carrier's states are the same rooms with fewer pads, so they add nothing here)
            var g = new Graph { Carrier = carrier, Cook = states[0].Cook };
            foreach ((int seed, string why) in states[0].Listed)
            {
                int at = Enumerable.Range(1, rays.Count - 1).FirstOrDefault(s => !states[s].Listed.Any(l => l.Seed == seed));
                if (at > 0) g.LaterState.Add((seed, at));
                else g.Listed.Add((seed, why));
            }
            var maps = new List<int[]>();
            foreach (Graph st in states)
            {
                var map = new int[st.Nodes.Count];
                for (int k = 0; k < st.Nodes.Count; k++)
                {
                    int u = g.Nodes.FindIndex(p => (p - st.Nodes[k]).LengthSquared < 0.01f);
                    if (u < 0) { u = g.Nodes.Count; g.Nodes.Add(st.Nodes[k]); }
                    map[k] = u;
                }
                maps.Add(map);
            }
            int n = g.Nodes.Count;
            g.Sets = new List<int[,]>();
            for (int s = 0; s < states.Length; s++)
            {
                Graph st = states[s];
                int[] map = maps[s];
                var has = new bool[n];
                foreach (int u in map) has[u] = true;
                var edges = new List<List<(int To, float Cost)>>();
                for (int u = 0; u < n; u++) edges.Add(new List<(int, float)>());
                for (int k = 0; k < st.Nodes.Count; k++)
                {
                    foreach ((int to, float c) in st.Edges[k]) edges[map[k]].Add((map[to], c));
                }
                // (Links are in the compacted ids; Kinds still has the grid's)
                foreach (int[] l in st.Links) g.Kinds.TryAdd((map[l[0]], map[l[1]]), l[2]);
                int[,] next = Hops(n, edges);
                // the nodes this state lacks: leave toward the nearest node it has; routes to them go to that node
                var sub = new int[n];
                for (int u = 0; u < n; u++)
                {
                    sub[u] = u;
                    if (has[u]) continue;
                    float best = float.MaxValue;
                    for (int v = 0; v < n; v++)
                    {
                        float d = (g.Nodes[v] - g.Nodes[u]).LengthSquared;
                        if (has[v] && d < best) { best = d; sub[u] = v; }
                    }
                }
                for (int u = 0; u < n; u++)
                {
                    for (int dst = 0; dst < n; dst++)
                    {
                        if (u == dst) next[u, dst] = u;
                        else if (!has[u]) next[u, dst] = sub[u];
                        else if (!has[dst]) next[u, dst] = sub[dst] == u ? u : next[u, sub[dst]];
                    }
                }
                g.Sets.Add(next);
            }
            g.Next = g.Sets[0];
            g.Edges = Enumerable.Range(0, n).Select(_ => new List<(int, float)>()).ToList();
            g.Links = g.Kinds.Select(kv => new[] { kv.Key.Item1, kv.Key.Item2, kv.Value }).ToList();
            return g;
        }

        // feet stay on walkable floor along the way, rising at most a step per sample (or once, up to JumpRise: a ledge
        // MPH's bot jumps onto when it walks into it), with room for the body. Null = no way; else whether it jumps.
        // rise: the one ledge's limit (JumpRise; DoubleRise / BoostRise for Echoes' moves). gap: one stretch with no floor
        // under it (GapMax across, landing at most GapRise up or GapDrop down, room for the arc), jumped from its edge
        // a probe's look at why a walk fails (Tools -botprobe primenav why=); null in the game
        public static Action<string>? Trace;
        public static bool? WalkableProbe(ArenaRaycaster ray, Vector3 a, Vector3 b, float rise, bool gap, bool human = false)
        {
            bool was = _human;
            _human = human;
            try { return Walkable(ray, a, b, rise: rise, gap: gap); } finally { _human = was; }
        }

        [ThreadStatic] static List<Vector3>? _trail;

        static bool? Walkable(ArenaRaycaster ray, Vector3 a, Vector3 b, float maxDrop = MaxDrop, float rise = JumpRise, bool gap = false)
        {
            int steps = Math.Max(1, (int)MathF.Ceiling((b.Xz - a.Xz).Length / Sample));
            Vector3 prev = a;
            // (the thread's one trail, reused: nothing in here walks again while it's in use)
            List<Vector3> trail = _trail ??= new List<Vector3>();
            trail.Clear();
            trail.Add(a);
            bool jumped = false, lip = false;
            float? fellFrom = null;
            Vector3 chest = Vector3.UnitY * 0.8f;
            for (int s = 1; s <= steps; s++)
            {
                Vector3 p = Vector3.Lerp(a, b, s / (float)steps);
                if (gap && !jumped && FloorAt(ray, p, prev.Y + StepUp, maxDrop) == null && SlideAt(ray, p, prev.Y, maxDrop) == null)
                {
                    // no floor here: the first floor further along, within GapMax of the edge and the arc's heights
                    int land = -1;
                    Vector3 lf = default;
                    for (int t = s + 1; t <= steps; t++)
                    {
                        Vector3 q = Vector3.Lerp(a, b, t / (float)steps);
                        if ((q.Xz - prev.Xz).Length > GapMax + Sample) break;
                        // (the human scan: across and down as far as a walk drops, MaxDrop)
                        if (FloorAt(ray, q, prev.Y + GapRise, _human ? MaxDrop : GapDrop) is { Lip: false } gf && gf.F.Y - prev.Y <= GapRise)
                        {
                            land = t;
                            lf = gf.F;
                            break;
                        }
                    }
                    Vector3 head = Vector3.UnitY * 2.6f;
                    if (land < 0 || ray.Cast(prev + chest, lf + chest) != null || ray.Cast(prev + head, lf + head) != null
                        || ray.Cast(prev + chest, prev + head) != null)
                    {
                        { Trace?.Invoke($"fail 1 at {prev}"); return null; }
                    }
                    jumped = true;
                    prev = lf;
                    s = land;
                    continue;
                }
                // the human scan walks up the steepest floor MPH stands on (normal 0.51: 0.84 a sample), not 0.6
                float stepUp = _human ? HumanStepUp : StepUp;
                (Vector3 F, bool Lip)? floor = FloorAt(ray, p, prev.Y + stepUp, maxDrop);
                Vector3 f;
                // the human scan: a ledge over floor that runs on under it, jumped onto when the walk is bound up there
                // (the walk took the floor underneath and ended below b); or the step's way blocked at the chest
                if (_human && !jumped && !lip && !gap && b.Y - prev.Y > StepUp && FloorAt(ray, p, prev.Y + rise) is { Lip: false } ledge
                    && ledge.F.Y - prev.Y > stepUp && ledge.F.Y - b.Y < 0.3f
                    && (floor is not { } under || ledge.F.Y - under.F.Y > StepUp || ray.Cast(prev + chest, under.F + chest) != null)
                    && TakeOff(ray, trail, p, ledge.F, rise))
                {
                    jumped = true;
                    f = ledge.F;
                }
                else if (floor is { } fl && fl.F.Y - prev.Y <= stepUp && !(fl.Lip && (lip || s == steps)))
                {
                    f = fl.F;
                    lip = fl.Lip;
                    if (prev.Y - f.Y > MaxDrop)
                    {
                        // a long fall: off the edge level, then straight down (a slanted ray would clip the ledge's corner)
                        var over = new Vector3(f.X, prev.Y, f.Z);
                        if (ray.Cast(prev + chest, over + chest) != null || ray.Cast(over + chest, f + chest) != null) { Trace?.Invoke($"fail 2 at {prev}"); return null; }
                        fellFrom ??= prev.Y;   // (the first, highest: Mining Plaza's walk falls twice, deck -> -15.9 -> -20.4)
                    }
                    else if (ray.Cast(prev + chest, f + chest) != null) { Trace?.Invoke($"fail 3 at {prev}"); return null; }
                }
                else if (!jumped && SlideAt(ray, p, prev.Y, maxDrop) is { } down)
                {
                    // down a slope too steep to walk: she slides (Spider Complex's east ledge is left only down a ramp of
                    // normal 0.3, and entered down one from the deck; the centre top's rim is a 0.64 bevel)
                    f = down;
                    lip = false;
                    if (ray.Cast(prev + chest, f + chest) != null) { Trace?.Invoke($"fail 4 at {prev}"); return null; }
                }
                else if (!jumped && !lip && !gap && FloorAt(ray, p, prev.Y + rise) is { Lip: false } up && up.F.Y - prev.Y > StepUp
                    && TakeOff(ray, trail, p, up.F, rise))
                {
                    jumped = true;
                    f = up.F;
                }
                else if (_human && !jumped && !lip && !gap && JumpOver(ray, a, b, s, steps, prev, trail, rise) is { } over)
                {
                    // a wall leaning out over its foot: jumped up and on, onto the ledge a sample or few further along
                    jumped = true;
                    (s, f) = over;
                }
                else
                {
                    { Trace?.Invoke($"fail 5 at {prev} -> {p}: step {floor?.F.Y}{(floor?.Lip == true ? " lip" : "")}, up {FloorAt(ray, p, prev.Y + rise)?.F.Y}{(FloorAt(ray, p, prev.Y + rise)?.Lip == true ? " lip" : "")}, jumped {jumped}"); return null; }
                }
                // (12-05) after a long fall the body keeps moving on as it falls: a floor over the end, under the
                // height fallen from, is where it lands. Mining Plaza 174 -> 181 dropped off the deck and walked under a
                // shelf whose corner is over the node; the bot landed on the shelf over the node and stayed there (stuck 30 s)
                if (s == steps && fellFrom is float fh && OverFloor(ray, f, fh)) { Trace?.Invoke($"fail 6 at {f}: a floor over it"); return null; }
                prev = f;
                trail.Add(f);
            }
            if (MathF.Abs(prev.Y - b.Y) >= 0.3f) Trace?.Invoke($"ends at {prev}");
            return MathF.Abs(prev.Y - b.Y) < 0.3f ? jumped : null;
        }

        // the human scan: the first ledge within rise a little past p (up to TakeOffBack on), when the wall in front leans
        // out over its foot; the step taken and the ledge
        static (int S, Vector3 F)? JumpOver(ArenaRaycaster ray, Vector3 a, Vector3 b, int s, int steps, Vector3 prev, List<Vector3> trail, float rise)
        {
            Vector3 p = Vector3.Lerp(a, b, s / (float)steps);
            for (int t = s + 1; t <= steps; t++)
            {
                Vector3 q = Vector3.Lerp(a, b, t / (float)steps);
                if ((q.Xz - p.Xz).Length > TakeOffBack + 0.01f) break;
                if (FloorAt(ray, q, prev.Y + rise) is { Lip: false } up && up.F.Y - prev.Y > StepUp && TakeOff(ray, trail, q, up.F, rise))
                {
                    return (t, up.F);
                }
            }
            return null;
        }

        // where a jump up onto `top` (first floor found at p) leaves from: the last floor walked, or one a little further
        // back when that is tucked under the ledge (Mining Plaza's slabs lean out and overhang their foot, so no jump from
        // the wall's foot had room and the whole upper half of the room was cut off, owner 10-31 "bots are never going
        // above the first floor"); within the reach of the bot's wall check (PlayerAiUnstick.BotWallAhead, 1.2)
        static bool TakeOff(ArenaRaycaster ray, List<Vector3> trail, Vector3 p, Vector3 top, float rise)
        {
            Vector3 chest = Vector3.UnitY * 0.8f;
            for (int k = trail.Count - 1; k >= 0; k--)
            {
                Vector3 t = trail[k];
                if ((t.Xz - p.Xz).Length > TakeOffBack + Sample) break;
                if (top.Y - t.Y > rise) continue;
                if (ray.Cast(t + chest, new Vector3(t.X, top.Y + Height + 0.3f, t.Z)) == null     // room to jump
                    && ray.Cast(new Vector3(t.X, top.Y, t.Z) + chest, top + chest) == null)      // and over
                {
                    return true;
                }
            }
            return false;
        }

        // a floor someone stands on over f, under the height `from` (more than a step over f): what a body falling from
        // `from` towards f lands on first
        // (12-05) over the hunter's body, not one column: her biped radius is 0.5 (Player.cs bipedColRadius
        // 2048). Mining Plaza's shelf corner missed node 181's own column by ~3 cm and the link stayed. A floor in a ring
        // column counts only when it reaches in to her column at its height (not one behind a wall beside her)
        const float BodyRadius = 0.5f;
        static bool OverFloor(ArenaRaycaster ray, Vector3 f, float from)
        {
            if (FloorOver(ray, f.X, f.Z, from, f.Y) is not null) return true;
            for (int i = 0; i < 8; i++)
            {
                float a = i * MathF.PI / 4, x = f.X + MathF.Cos(a) * BodyRadius, z = f.Z + MathF.Sin(a) * BodyRadius;
                if (FloorOver(ray, x, z, from, f.Y) is float y
                    && ray.Cast(new Vector3(x, y + 0.1f, z), new Vector3(f.X, y + 0.1f, f.Z)) is null) return true;
            }
            return false;
        }

        static float? FloorOver(ArenaRaycaster ray, float x, float z, float from, float floorY)
        {
            float top = from - 0.05f, bottom = floorY + StepUp;
            while (top > bottom)
            {
                if (ray.Cast(new Vector3(x, top, z), new Vector3(x, bottom, z)) is not { } h) return null;
                float y = top - (top - bottom) * h.T;
                if (h.Normal.Y >= Stand) return y;
                top = y - 0.05f;
            }
            return null;
        }

        // the walkable floor under p from at most `top` down (a step + MaxDrop); Lip = no floor there but a steep strip
        // with nothing under it, crossed as one sample between floors (a step's bevelled edge: Spires' return pad stands
        // behind a 0.25 step whose bevel reads 0.44 up and cut the north island off). Steep slopes give lips in a row.
        static (Vector3 F, bool Lip)? FloorAt(ArenaRaycaster ray, Vector3 p, float top, float maxDrop = MaxDrop)
        {
            float from = top + 0.05f, bottom = top - StepUp - maxDrop - 0.1f;
            (float T, Vector3 Normal)? hit = ray.Cast(new Vector3(p.X, from, p.Z), new Vector3(p.X, bottom, p.Z));
            if (hit is not { } h) return null;
            float y = from - (from - bottom) * h.T;
            if (h.Normal.Y >= Stand) return (new Vector3(p.X, y, p.Z), false);
            if (h.Normal.Y < 0.25f || ray.Cast(new Vector3(p.X, y - 0.02f, p.Z), new Vector3(p.X, y - StepUp, p.Z)) != null) return null;
            return (new Vector3(p.X, y, p.Z), true);
        }

        // a steep slope (not a wall) under p, below the feet at y: slid down, never climbed
        static Vector3? SlideAt(ArenaRaycaster ray, Vector3 p, float y, float maxDrop)
        {
            float from = y + StepUp + 0.05f, bottom = y - StepUp - maxDrop - 0.1f;
            (float T, Vector3 Normal)? hit = ray.Cast(new Vector3(p.X, from, p.Z), new Vector3(p.X, bottom, p.Z));
            if (hit is not { } h || h.Normal.Y < 0.25f || h.Normal.Y >= Stand) return null;
            float fy = from - (from - bottom) * h.T;
            return fy < y - 0.1f ? new Vector3(p.X, fy, p.Z) : null;
        }

        internal static int Nearest(List<Vector3> nodes, Vector3 p)
        {
            int best = -1; float bd = float.MaxValue;
            for (int i = 0; i < nodes.Count; i++)
            {
                float d = (nodes[i] - p).LengthSquared;
                if (d < bd) { bd = d; best = i; }
            }
            return best;
        }

        // the cook's seeds (docs/BOT_MATCH_BEHAVIOUR_PLAN.md step 2): beside a seed is the match test's REACH rule (3.5 across,
        // 3 up or down), as the Tools check (-navcook check) and BotProbeMatchTest read it
        static bool Beside(Vector3 node, Vector3 seed) => (node.Xz - seed.Xz).LengthSquared <= 3.5f * 3.5f && MathF.Abs(node.Y - seed.Y) <= 3f;

        // the floor right under a seed (a ray from half a metre over it to 3 under), where MPH stands and no no-bot box is
        // (Monitor Station's lava pickup: owner "leave them"); the bridge search's seed floor (NavCookTest.Bridge, 12-06)
        static Vector3? SeedFloor(ArenaRaycaster ray, Vector3 s, IReadOnlyList<(Vector3 Min, Vector3 Max)>? noBots)
        {
            if (ray.Cast(s + Vector3.UnitY * 0.5f, s - Vector3.UnitY * 3f) is not { } h || h.Normal.Y < Stand) return null;
            Vector3 f = s + Vector3.UnitY * 0.5f - Vector3.UnitY * 3.5f * h.T;
            return noBots?.Any(q => f.X >= q.Min.X && f.X <= q.Max.X && f.Z >= q.Min.Z && f.Z <= q.Max.Z && f.Y >= q.Min.Y - 0.5f && f.Y <= q.Max.Y) == true ? null : f;
        }

        // the kept part and every strongly connected part with a node beside a seed
        static bool[] SeedParts(Graph g, bool[] keep, IReadOnlyList<Vector3> seeds)
        {
            int n = g.Nodes.Count;
            int[] comp = Components(n, g.Edges, out _);
            var parts = new HashSet<int>();
            foreach (Vector3 s in seeds)
            {
                if (Enumerable.Range(0, n).Any(i => keep[i] && Beside(g.Nodes[i], s))) continue;
                for (int i = 0; i < n; i++) if (Beside(g.Nodes[i], s)) parts.Add(comp[i]);
            }
            var r = new bool[n];
            for (int i = 0; i < n; i++) r[i] = keep[i] || parts.Contains(comp[i]);
            return r;
        }

        // the check (plan step 2): each seed with no kept node beside it, and why
        static List<(int, string)> Check(ArenaRaycaster ray, Graph g, bool[] keep, IReadOnlyList<Vector3> seeds, IReadOnlyList<(Vector3 Min, Vector3 Max)>? noBots)
        {
            var list = new List<(int, string)>();
            int n = g.Nodes.Count;
            int[]? comp = null;
            for (int k = 0; k < seeds.Count; k++)
            {
                Vector3 s = seeds[k];
                if (Enumerable.Range(0, n).Any(i => keep[i] && Beside(g.Nodes[i], s))) continue;
                int at = Enumerable.Range(0, n).Where(i => Beside(g.Nodes[i], s)).DefaultIfEmpty(-1).First();
                if (at >= 0)
                {
                    comp ??= Components(n, g.Edges, out _);
                    List<Vector3> part = Enumerable.Range(0, n).Where(i => comp[i] == comp[at]).Select(i => g.Nodes[i]).ToList();
                    list.Add((k, $"on a part of {part.Count} nodes (y {part.Min(p => p.Y):0.0}..{part.Max(p => p.Y):0.0}) with no proven way in and out"));
                }
                else if (ray.Cast(s + Vector3.UnitY * 0.5f, s - Vector3.UnitY * 3f) is { } h && h.Normal.Y >= Stand)
                {
                    list.Add((k, "floor under it is a no-bot floor"));
                }
                else list.Add((k, "no floor to stand on (in mid-air, on a steep face or a spider ball track)"));
            }
            return list;
        }

        // the PC cook's proven links (ArenaCook.Shipped): each joins the nodes at its two ends (as written, within 10 cm), at
        // its length so it is its start's next hop toward its end (the AI's links are next hops, and a link that is no next
        // hop isn't in the node file); a jump or climb is listed as LinkBridge, so the bots play its proven move (the scan's
        // LinkDouble trigger jumps near the far node only: a bridge's jump can be anywhere along it, 12-07 trace)
        static void AddBridges(Graph g, IReadOnlyList<(Vector3 From, Vector3 To, bool Walk)> bridges)
        {
            foreach ((Vector3 from, Vector3 to, bool walk) in bridges)
            {
                int i = Nearest(g.Nodes, from), j = Nearest(g.Nodes, to);
                if (i < 0 || j < 0 || i == j || (g.Nodes[i] - from).LengthSquared > 0.01f || (g.Nodes[j] - to).LengthSquared > 0.01f) continue;
                if (g.Edges[i].Any(e => e.To == j)) continue;
                g.Edges[i].Add((j, (g.Nodes[j] - g.Nodes[i]).Length));
                if (!walk) g.Kinds[(i, j)] = LinkBridge;
            }
        }

        // one strongly connected component: every kept node can reach every other, so every route-table entry has a
        // real next hop. (Was: reachable from ANY anchor and reaching ANY anchor, which kept one-way pockets, e.g. a ledge
        // you can only drop off or an island you only leave by pad: up to 36% of pairs had no route, and MPH's bot then
        // gets its own node as the next hop and dithers on it forever, owner 10-09 "rapidly moving back and forth".)
        // The component with the most anchors wins (ties: the bigger one); bots spawned outside it walk or drop into it.
        internal static bool[] StrongComponentOf(Graph g, List<int> anchors)
        {
            int n = g.Nodes.Count;
            var keep = new bool[n];
            var rev = new List<int>[n];
            for (int i = 0; i < n; i++) rev[i] = new List<int>();
            for (int i = 0; i < n; i++) foreach ((int j, _) in g.Edges[i]) rev[j].Add(i);
            int bestAnchors = 0, bestSize = 0;
            var done = new bool[n];
            foreach (int a in anchors)
            {
                if (done[a]) continue;
                bool[] fwd = Flood(n, new List<int> { a }, i => g.Edges[i].Select(e => e.To));
                bool[] back = Flood(n, new List<int> { a }, i => rev[i]);
                var comp = new bool[n];
                int size = 0;
                for (int i = 0; i < n; i++) if (comp[i] = fwd[i] && back[i]) { size++; done[i] = true; }
                int count = anchors.Count(k => comp[k]);
                if (count > bestAnchors || count == bestAnchors && size > bestSize)
                {
                    bestAnchors = count; bestSize = size; keep = comp;
                }
            }
            return keep;
        }

        static bool[] Flood(int n, List<int> start, Func<int, IEnumerable<int>> next)
        {
            var seen = new bool[n];
            var stack = new Stack<int>(start);
            foreach (int s in start) seen[s] = true;
            while (stack.Count > 0)
            {
                foreach (int v in next(stack.Pop()))
                {
                    if (!seen[v]) { seen[v] = true; stack.Push(v); }
                }
            }
            return seen;
        }

        static void Compact(Graph g, bool[] keep)
        {
            var map = new int[g.Nodes.Count];
            var nodes = new List<Vector3>();
            for (int i = 0; i < g.Nodes.Count; i++)
            {
                map[i] = keep[i] ? nodes.Count : -1;
                if (keep[i]) nodes.Add(g.Nodes[i]);
            }
            var edges = new List<List<(int, float)>>();
            var links = new List<int[]>();
            for (int i = 0; i < g.Nodes.Count; i++)
            {
                if (!keep[i]) continue;
                edges.Add(g.Edges[i].Where(e => keep[e.To]).Select(e => (map[e.To], e.Cost)).ToList());
                foreach ((int to, _) in g.Edges[i])
                {
                    if (keep[to] && g.Kinds.TryGetValue((i, to), out int kind)) links.Add(new[] { map[i], map[to], kind });
                }
            }
            g.Nodes = nodes;
            g.Edges = edges;
            g.Links = links;
        }

        public static byte[] Write(Graph g, float maxDistance = 1.2f)
        {
            int n = g.Nodes.Count;
            // one set (every arena but a changing room) keeps the original layout byte for byte; S = 2^bits sets add
            // the set index list (the bits PlayerAi reads from Room.NodeData.SetSelector) and a node table per set
            List<int[,]> sets = g.Sets ?? new List<int[,]> { g.Next };
            int count = sets.Count, bits = 0;
            while ((1 << bits) < count) bits++;
            System.Diagnostics.Debug.Assert(1 << bits == count);
            using var ms = new MemoryStream();
            using var w = new BinaryWriter(ms);
            const int indexOffset = 14;
            int dataOffset = indexOffset + 2 * Math.Max(1, bits);
            int set2 = dataOffset + 8 * count, nodes = set2 + 8 * count;
            w.Write((ushort)6); w.Write((ushort)count); w.Write((uint)indexOffset); w.Write((uint)dataOffset); w.Write((ushort)bits);
            if (bits == 0) w.Write((ushort)0);                     // the (empty) set index list, 2 bytes before the data
            for (int b = 0; b < bits; b++) w.Write((ushort)(g.Carrier && b == bits - 1 ? 0x8000 | b : b));
            for (int s = 0; s < count; s++) { w.Write((uint)(set2 + 8 * s)); w.Write((ushort)1); w.Write((ushort)0x5C); }
            for (int s = 0; s < count; s++) { w.Write((uint)(nodes + 36 * n * s)); w.Write((ushort)n); w.Write((ushort)0x5C); }
            System.Diagnostics.Debug.Assert(ms.Position == nodes);
            // the route runs, after the node tables
            var runs = new List<List<(ushort Run, ushort Hop)>>();
            foreach (int[,] next in sets)
            {
                for (int src = 0; src < n; src++)
                {
                    var list = new List<(ushort, ushort)>();
                    int dst = 0;
                    while (dst < n)
                    {
                        int hop = next[src, dst], run = 1;
                        while (dst + run < n && next[src, dst + run] == hop) run++;
                        list.Add(((ushort)run, (ushort)hop));
                        dst += run;
                    }
                    runs.Add(list);
                }
            }
            int offset = nodes + 36 * n * count;
            for (int s = 0; s < count; s++)
            {
                for (int i = 0; i < n; i++)
                {
                    Vector3 p = g.Nodes[i];
                    w.Write((ushort)0); w.Write((ushort)i); w.Write((ushort)0); w.Write((ushort)0);   // navigation, id, field4, no neighbours
                    w.Write(Fx(p.X)); w.Write(Fx(p.Y)); w.Write(Fx(p.Z));
                    w.Write(Fx(maxDistance));
                    w.Write((uint)offset); w.Write((uint)offset); w.Write(0u);
                    offset += 4 * runs[s * n + i].Count;
                }
            }
            foreach (List<(ushort Run, ushort Hop)> list in runs)
            {
                foreach ((ushort run, ushort hop) in list) { w.Write(run); w.Write(hop); }
            }
            return ms.ToArray();
        }

        static int Fx(float v) => (int)MathF.Round(v * 4096);
    }
}
