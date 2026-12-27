using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using MphRead;
using MphRead.Entities;
using MphRead.Formats;
using MphRecomp.Arenas;
using MphRecomp.Config;
using MphRecomp.Campaign;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// The placer's "Bot paths" choices (owner 2026-12-03: "is there a way you can maybe have an entry in the dev menu maybe in
// the pickup placer where i can see a visualization of where bots think they can go and a way to edit that?"), dev builds
// only, the last three choices. While any is picked the room's bot graph is drawn in the arena: each node a dot, each
// link a line, bright end to end when bots use it both ways and dim to bright toward where it goes when one way (walk cyan, jump yellow, double jump orange, gap jump pink, boost blue,
// jump pad flight magenta). A node outside the graph's biggest strong part (one a bot can't get back from, or never reach)
// is a big red dot; a node inside a no-bot mark is grey. With a linkforce result for the room next to the placement file
// (<data>/placements/<ROOM>.linkforce.txt: what `-botprobe linkforce` prints), its links are green (ok), red (failed) or
// grey (untested) instead.
//   "NO BOTS HERE": D-up at your feet / Select where you aim puts a red ring (inside one: it grows); D-down deletes the
//                   nearest mark. Matches cut the nodes inside as the room loads (ModeNav, BotMarks.cs): no re-import.
//   "BOTS CAN STAND HERE": the same keys put a green ring; the import keeps the floor there and makes the spot a node
//                   (ArenaNav), so it needs a re-import (the import shows stale once the file ships). A yellow ring is a
//                   stand mark the loaded graph has no node at yet.
//   "HEIGHT LIMIT" (owner 12-04 "no one goes higher than here"): D-up / Select set the room's one limit on that floor (+1),
//                   drawn as a red grid; D-down clears it. Matches cut every node above it as the room loads (ModeNav).
// The marks are the owner's to place (owner 11-21: "i didnt want you deciding where pads were"). Like every placer edit they
// save to <data>/placements/<ROOM>.json at once; matches and Tools read the copy baked into the app.
internal sealed partial class CampaignRenderer
{
    static bool BotPathsOffered => !RecompSettings.PublicBuild;
    bool PlacingNoBot => BotPathsOffered && _placeIndex == BotStart;
    bool PlacingStand => BotPathsOffered && _placeIndex == BotStart + 1;
    bool PlacingCeiling => BotPathsOffered && _placeIndex == BotStart + 2;
    bool PlacingBotPaths => PlacingNoBot || PlacingStand || PlacingCeiling;

    sealed class BotGraphView
    {
        public int Room;
        public NodeData? Data;
        public Vector3[] Nodes = Array.Empty<Vector3>();
        // a link both ways is one entry (TwoWay), drawn once and bright end to end; a one-way link runs dim to bright
        public List<(int A, int B, int Kind, bool TwoWay)> Links = new();
        public bool[] Stranded = Array.Empty<bool>();
        public int StrandedCount;
        // the placement file's marks as this view was built (a mark edit builds it again): nodes inside a no-bot mark, the
        // stand marks and whether the loaded graph has a node at each
        public bool[] Dropped = Array.Empty<bool>();
        public List<(Vector3 Pos, float Radius)> NoBots = new();
        public List<(Vector3 Pos, bool InGraph)> Stands = new();
        // the height limit (owner 12-04), and how many nodes it cuts
        public float? Ceiling;
        public int AboveCount;
        public long ForcedCheckedAt;
        // the linkforce result: per link index, 0 none, 1 ok, 2 failed, 3 untested
        public byte[] Forced = Array.Empty<byte>();
        public string ForcedNote = "";
        public DateTime ForcedStamp;
    }

    BotGraphView? _botView;
    bool _placeStartBotPaths;
    long _botDrawTicks;
    int _botDraws;
    const int KindPad = 9;

    string BotPathsLabel() => PlacingNoBot
        ? $"Bot paths: NO BOTS HERE ({_placer?.NoBotCount ?? 0} red rings; matches cut the bot nodes inside as the room loads)"
        : PlacingStand
        ? $"Bot paths: BOTS CAN STAND HERE ({_placer?.BotStandCount ?? 0} green rings; the arena's import keeps them: re-import)"
        : $"Bot paths: HEIGHT LIMIT ({(_placer?.BotCeiling is float c ? $"at height {c:0.0}, the red grid" : "none set")}; matches cut every bot node above it as the room loads)";

    // PlacerStep while a Bot paths choice is picked: true when the file changed
    bool BotPathsStep(PickupPlacement placer, PlayerEntity p, bool pressUp, bool pressSelect, bool pressDown)
    {
        if (PlacingCeiling) return BotCeilingStep(placer, p, pressUp, pressSelect, pressDown);
        if (pressUp || pressSelect)
        {
            Vector3? at = pressUp ? placer.SpotAtFeet(p) : placer.SpotAtAim(p.CameraInfo.Position, p.NetAimVector, out _);
            if (at is not Vector3 spot)
            {
                _placeNote = "your aim reaches no floor: nothing marked";
                return false;
            }
            if (PlacingNoBot)
            {
                float r = placer.AddNoBot(spot);
                _placeNote = $"no bots here: ({spot.X:0.0}, {spot.Y:0.0}, {spot.Z:0.0}), radius {r:0.0}";
            }
            else
            {
                placer.AddBotStand(spot);
                _placeNote = $"bots can stand here: ({spot.X:0.0}, {spot.Y:0.0}, {spot.Z:0.0})";
            }
            _botView = null;   // (the view again: what the marks strand)
            return true;
        }
        if (pressDown)
        {
            if (placer.NearestBotMark(p.Position) is var (stand, index, distance))
            {
                placer.DeleteBotMark(stand, index);
                _placeNote = $"deleted the {(stand ? "stand" : "no-bot")} mark {distance:0.0} away";
                _botView = null;
                return true;
            }
            _placeNote = "no mark within reach";
        }
        return false;
    }

    // the HEIGHT LIMIT choice (owner 12-04 "no one goes higher than here"): one per room, set on a floor, cleared with D-down
    bool BotCeilingStep(PickupPlacement placer, PlayerEntity p, bool pressUp, bool pressSelect, bool pressDown)
    {
        if (pressUp || pressSelect)
        {
            Vector3? at = pressUp ? placer.SpotAtFeet(p) : placer.SpotAtAim(p.CameraInfo.Position, p.NetAimVector, out _);
            if (at is not Vector3 spot)
            {
                _placeNote = "your aim reaches no floor: no limit set";
                return false;
            }
            float c = placer.SetBotCeiling(spot.Y);
            _placeNote = $"height limit: {c:0.0} (the floor at {spot.Y:0.0} + {BotMarks.CeilingRise:0.0}); no bot node above it";
            _botView = null;
            return true;
        }
        if (pressDown)
        {
            if (placer.BotCeiling == null)
            {
                _placeNote = "no height limit to clear";
                return false;
            }
            placer.ClearBotCeiling();
            _placeNote = "height limit cleared";
            _botView = null;
            return true;
        }
        return false;
    }

    string BotPathsControls(Vector3 at)
    {
        if (PlacingCeiling)
        {
            BotGraphView? cv = _botView;
            string cut = cv?.Ceiling is float lim ? $"limit {lim:0.0}: {cv.AboveCount} of {cv.Nodes.Length} nodes above it (grey), {cv.StrandedCount} stranded (big red)" : "no limit set";
            return $"\nD-UP: the limit on the floor at your feet   SELECT: on the floor you aim at   D-DOWN: clear it   (you're at height {at.Y:0.0})"
                + $"\n{cut}   it sits {BotMarks.CeilingRise:0.0} above the floor you set it on; players aren't limited"
                + "\nthe limit counts in matches once this room's placement file is baked into the app";
        }
        string near = _placer?.NearestBotMark(at) is var (stand, _, d) ? $"{(stand ? "stand" : "no-bot")} mark {d:0.0}" : "no mark near";
        BotGraphView? v = _botView;
        string graph = v == null ? "graph: none loaded"
            : $"graph: {v.Nodes.Length} nodes, {v.Links.Count} links, {v.StrandedCount} stranded (big red)" + (v.ForcedNote != "" ? "   " + v.ForcedNote : "");
        return $"\nD-UP: at your feet   SELECT: where you aim{(PlacingNoBot ? " (inside a ring: it grows)" : "")}   D-DOWN: delete the nearest mark ({near})"
            + $"\n{graph}   lines: walk cyan, jump yellow, double orange, gap pink, boost blue, pad magenta"
            + "\nmarks count in matches once this room's placement file is baked into the app";
    }

    // the room's graph as loaded (after the load-time cuts), set 0 (the room's first state, no octolith carried), read as
    // the bots' AI reads it (PlayerAi Func213A0A4, AuditLinks): each list on its own, a node's links the distinct next
    // hops of its route table (runs of one hop; a hop is an index into the same list)
    BotGraphView? BotView(Scene scene)
    {
        if (_host == null || scene.Room?.NodeData is not NodeData data || data.Data.Count == 0) return null;
        if (_botView is { } old && old.Room == _host.RoomId && ReferenceEquals(old.Data, data))
        {
            BotForced(old);
            return old;
        }
        var view = new BotGraphView { Room = _host.RoomId, Data = data };
        var all = new List<NodeData3>();
        var lists = new List<(int Start, IReadOnlyList<NodeData3> List)>();
        foreach (IReadOnlyList<NodeData3> list in data.Data[0])
        {
            lists.Add((all.Count, list));
            all.AddRange(list);
        }
        int n = all.Count;
        view.Nodes = new Vector3[n];
        for (int i = 0; i < n; i++) view.Nodes[i] = all[i].Position;
        IReadOnlyDictionary<(int, int), int>? kinds = ArenaNav.Links(_host.RoomId);
        var pads = new List<Vector3>();
        foreach (JumpPadEntity pad in scene.GetJumpPadEntities()) pads.Add(pad.Position);
        var edges = new List<int>[n];
        foreach ((int start, IReadOnlyList<NodeData3> list) in lists)
        {
            for (int li = 0; li < list.Count; li++)
            {
                int i = start + li;
                NodeData3 node = list[li];
                var to = new List<int>();
                int at = node.Index1, covered = 0;
                while (covered < list.Count && at + 1 < node.Values.Count)
                {
                    int run = node.Values[at], hop = node.Values[at + 1];
                    if (hop < list.Count && hop != li && !to.Contains(start + hop)) to.Add(start + hop);
                    if (run <= 0) break;
                    covered += run;
                    at += 2;
                }
                edges[i] = to;
                bool onPad = false;
                foreach (Vector3 pp in pads) onPad |= (pp - node.Position).LengthSquared < 1;
                foreach (int j in to)
                {
                    int kind = onPad ? KindPad : kinds != null && kinds.TryGetValue((node.Id, all[j].Id), out int k) ? k : 0;
                    view.Links.Add((i, j, kind, false));
                }
            }
        }
        // a link both ways: one entry (its jump kind if either way is one; fewer to draw, and the one-way links stand out)
        {
            var dir = new Dictionary<(int, int), int>();
            foreach ((int a, int b, int k, _) in view.Links) dir[(a, b)] = k;
            var merged = new List<(int, int, int, bool)>();
            foreach ((int a, int b, int k, _) in view.Links)
            {
                bool both = dir.TryGetValue((b, a), out int back);
                if (both && a > b) continue;
                merged.Add((a, b, both ? Math.Max(k, back) : k, both));
            }
            view.Links = merged;
        }
        // the biggest strong part: the rest are stranded (reached but no way back, or never reached). With the file's no-bot
        // marks as a match cuts them (ModeNav: no way onto a node inside one), so a mark that cuts a room in two shows at once
        List<(Vector3, float)> noBots = _placer != null ? BotMarks.NoBots(_placer.Data) : new();
        float? ceiling = BotMarks.Ceiling(_placer?.Data);   // (and the height limit, cut the same way)
        var dropped = new bool[n];
        for (int i = 0; i < n; i++)
        {
            bool above = BotMarks.Above(ceiling, view.Nodes[i]);
            if (above) view.AboveCount++;
            dropped[i] = above || BotMarks.Inside(noBots, view.Nodes[i]);
        }
        view.Ceiling = ceiling;
        var kept = new List<int>[n];
        for (int i = 0; i < n; i++) kept[i] = dropped[i] ? new List<int>() : edges[i].FindAll(j => !dropped[j]);
        int[] comp = StrongParts(n, kept, out int parts);
        var size = new int[Math.Max(1, parts)];
        for (int i = 0; i < n; i++) if (!dropped[i]) size[comp[i]]++;
        int biggest = 0;
        for (int c = 1; c < parts; c++) if (size[c] > size[biggest]) biggest = c;
        view.Dropped = dropped;
        view.NoBots = noBots;
        foreach (Vector3 s in _placer != null ? BotMarks.Stands(_placer.Data) : new())
            view.Stands.Add((s, Array.Exists(view.Nodes, q => (q - s).LengthSquared < 0.25f)));
        view.Stranded = new bool[n];
        for (int i = 0; i < n; i++)
        {
            view.Stranded[i] = !dropped[i] && comp[i] != biggest;
            if (view.Stranded[i]) view.StrandedCount++;
        }
        view.Forced = new byte[view.Links.Count];
        BotForced(view);
        Log.Info("MPHPlace", $"bot paths: room {_host.RoomId}: {n} nodes, {view.Links.Count} links, {view.StrandedCount} stranded"
            + (ceiling is float lim ? $", height limit {lim.ToString("0.00", CultureInfo.InvariantCulture)}: {view.AboveCount} nodes above it" : "") + $"; {view.ForcedNote}");
        return _botView = view;
    }

    // Kosaraju over the links (iterative)
    static int[] StrongParts(int n, List<int>[] edges, out int parts)
    {
        var order = new List<int>(n);
        var seen = new bool[n];
        var stack = new Stack<(int Node, int Next)>();
        for (int s = 0; s < n; s++)
        {
            if (seen[s]) continue;
            seen[s] = true;
            stack.Push((s, 0));
            while (stack.Count > 0)
            {
                (int u, int k) = stack.Pop();
                if (k < edges[u].Count)
                {
                    stack.Push((u, k + 1));
                    int v = edges[u][k];
                    if (!seen[v]) { seen[v] = true; stack.Push((v, 0)); }
                }
                else
                {
                    order.Add(u);
                }
            }
        }
        var rev = new List<int>[n];
        for (int i = 0; i < n; i++) rev[i] = new List<int>();
        for (int u = 0; u < n; u++) foreach (int v in edges[u]) rev[v].Add(u);
        var comp = new int[n];
        Array.Fill(comp, -1);
        parts = 0;
        var todo = new Stack<int>();
        for (int k = n - 1; k >= 0; k--)
        {
            int s = order[k];
            if (comp[s] >= 0) continue;
            comp[s] = parts;
            todo.Push(s);
            while (todo.Count > 0)
            {
                int u = todo.Pop();
                foreach (int v in rev[u])
                {
                    if (comp[v] < 0) { comp[v] = parts; todo.Push(v); }
                }
            }
            parts++;
        }
        return comp;
    }

    // a linkforce result for this room (<data>/placements/<ROOM>.linkforce.txt), read again when the file changes
    static readonly Regex ForcedLine = new(@"^\s+(\S+)\s+#\d+\s+\d+\s+\S+\s+\((-?[\d.]+) (-?[\d.]+) (-?[\d.]+)\)\s+->\s+\d+\s+\S+\s+\((-?[\d.]+) (-?[\d.]+) (-?[\d.]+)\)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    void BotForced(BotGraphView view)
    {
        if (_placer?.Path is not string json) return;
        // (looked at once a second: a file check every frame is a system call per frame)
        long now = Environment.TickCount64;
        if (view.ForcedCheckedAt != 0 && now - view.ForcedCheckedAt < 1000) return;
        view.ForcedCheckedAt = now;
        string file = Path.ChangeExtension(json, ".linkforce.txt");
        DateTime stamp = File.Exists(file) ? File.GetLastWriteTimeUtc(file) : default;
        if (stamp == view.ForcedStamp) return;
        view.ForcedStamp = stamp;
        Array.Clear(view.Forced);
        view.ForcedNote = "";
        if (stamp == default) return;
        try
        {
            static string Key(Vector3 v) => string.Create(CultureInfo.InvariantCulture, $"{v.X:0.0} {v.Y:0.0} {v.Z:0.0}");
            var at = new Dictionary<(string, string), int>();
            for (int i = 0; i < view.Links.Count; i++)
            {
                string ka = Key(view.Nodes[view.Links[i].A]), kb = Key(view.Nodes[view.Links[i].B]);
                at.TryAdd((ka, kb), i);
                if (view.Links[i].TwoWay) at.TryAdd((kb, ka), i);
            }
            int ok = 0, failed = 0, untested = 0, unmatched = 0;
            foreach (string line in File.ReadLines(file))
            {
                Match m = ForcedLine.Match(line);
                if (!m.Success || m.Groups[1].Value == "rubbed") continue;
                string F(int g) => float.Parse(m.Groups[g].Value, CultureInfo.InvariantCulture).ToString("0.0", CultureInfo.InvariantCulture);
                if (!at.TryGetValue(($"{F(2)} {F(3)} {F(4)}", $"{F(5)} {F(6)} {F(7)}"), out int i)) { unmatched++; continue; }
                string verdict = m.Groups[1].Value;
                byte got = verdict == "ok" ? (byte)1 : verdict.StartsWith("untested", StringComparison.Ordinal) ? (byte)3 : (byte)2;
                // (a link tried by several hunters: any failure shows)
                // (the worst of its runs shows: failed over untested over ok)
                static int Rank(byte v) => v switch { 1 => 1, 3 => 2, 2 => 3, _ => 0 };
                if (Rank(got) > Rank(view.Forced[i])) view.Forced[i] = got;
            }
            foreach (byte b in view.Forced) { if (b == 1) ok++; else if (b == 2) failed++; else if (b == 3) untested++; }
            view.ForcedNote = $"linkforce: {ok} ok (green), {failed} failed (red), {untested} untested (grey)"
                + (unmatched > 0 ? $", {unmatched} lines match no link here (another import?)" : "");
        }
        catch (Exception ex)
        {
            view.ForcedNote = "linkforce file unreadable: " + ex.Message;
        }
        Log.Info("MPHPlace", $"bot paths: {file}: {view.ForcedNote}");
    }

    static Vector4 BotKindColour(int kind) => kind switch
    {
        ArenaNav.LinkJump => new Vector4(1f, 0.9f, 0.2f, 1),
        ArenaNav.LinkDouble => new Vector4(1f, 0.55f, 0.1f, 1),
        ArenaNav.LinkGap => new Vector4(1f, 0.45f, 0.75f, 1),
        ArenaNav.LinkBoost => new Vector4(0.3f, 0.45f, 1f, 1),
        KindPad => new Vector4(0.95f, 0.25f, 1f, 1),
        _ => new Vector4(0.3f, 0.9f, 1f, 1),
    };

    const float BotLift = 0.2f, BotDrawRange = 45f;

    // DrawSkins (MatchSkins.cs), after DrawHolidaySnow: the graph and the marks, only while a Bot paths choice is picked
    void DrawBotPaths(Scene scene, SuitPass pass)
    {
        if (pass != SuitPass.Additive || !_placing || !PlacingBotPaths || _host == null || scene != _host.Scene || _placer == null) return;
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        if (BotView(scene) is not BotGraphView view) return;
        if (!FxGl()) return;
        Matrix4 vp = scene.ViewMatrix * scene.PerspectiveMatrix;
        Matrix4 viewM = scene.ViewMatrix;
        var right = new Vector3(viewM.M11, viewM.M21, viewM.M31);
        var up = new Vector3(viewM.M12, viewM.M22, viewM.M32);
        var ahead = -new Vector3(viewM.M13, viewM.M23, viewM.M33);
        Vector3 cam = scene.CameraPosition;
        float range2 = BotDrawRange * BotDrawRange;
        var lift = new Vector3(0, BotLift, 0);
        // about the same width on screen near and far
        float Width(Vector3 p) => MathF.Max(0.035f, (p - cam).Length * 0.0035f);
        // near enough and not behind the camera (the per-frame cost is the projecting: Monitor has ~5700 links)
        bool Seen(Vector3 p) { Vector3 d = p - cam; return d.LengthSquared <= range2 && Vector3.Dot(d, ahead) > -2f; }
        int n = 0;
        for (int i = 0; i < view.Links.Count; i++)
        {
            (int a, int b, int kind, bool twoWay) = view.Links[i];
            Vector3 pa = view.Nodes[a] + lift, pb = view.Nodes[b] + lift;
            if (!Seen(pa) && !Seen(pb)) continue;
            Vector4 col = view.Forced[i] switch
            {
                1 => new Vector4(0.25f, 1f, 0.3f, 1),
                2 => new Vector4(1f, 0.15f, 0.1f, 1),
                3 => new Vector4(0.6f, 0.6f, 0.6f, 1),
                _ => BotKindColour(kind),
            };
            if (view.Dropped[a] || view.Dropped[b]) col = new Vector4(0.45f, 0.45f, 0.45f, 0.5f);
            // dim at its start, bright where it goes
            BotRibbon(ref n, vp, pa, pb, cam, Width(pa), Width(pb), twoWay ? col : new Vector4(col.Xyz * 0.35f, col.W * 0.8f), col);
        }
        for (int i = 0; i < view.Nodes.Length; i++)
        {
            Vector3 p = view.Nodes[i] + lift;
            if (!Seen(p)) continue;
            bool dropped = view.Dropped[i];
            Vector4 col = dropped ? new Vector4(0.5f, 0.5f, 0.5f, 0.8f) : view.Stranded[i] ? new Vector4(1f, 0.1f, 0.1f, 1) : new Vector4(0.9f, 1f, 1f, 1);
            float h = (view.Stranded[i] && !dropped ? 3f : 1.6f) * Width(p);
            Quad(ref n, vp, p - right * h + up * h, p + right * h + up * h, p - right * h - up * h, p + right * h - up * h, col);
        }
        // the marks: no-bot rings red, stand rings green (yellow: no node there in the loaded graph)
        foreach ((Vector3 at, float r) in view.NoBots) BotRing(ref n, vp, at + lift, r, cam, Width(at), new Vector4(1f, 0.2f, 0.15f, 0.9f));
        foreach ((Vector3 s, bool inGraph) in view.Stands)
        {
            Vector4 col = inGraph ? new Vector4(0.3f, 1f, 0.35f, 0.9f) : new Vector4(1f, 0.95f, 0.2f, 0.9f);
            BotRing(ref n, vp, s + lift, BotMarks.StandKeep, cam, Width(s), col);
            BotRibbon(ref n, vp, s, s + new Vector3(0, 1.6f, 0), cam, Width(s), Width(s), col, col);
        }
        // the height limit: a faint red sheet with a grid round the camera (snapped, so it doesn't swim as you move)
        if (view.Ceiling is float lim)
        {
            BotLimitSheet(ref n, vp, cam, lim, new Vector4(1f, 0.15f, 0.1f, 0.12f), new Vector4(1f, 0.25f, 0.15f, 0.7f));
        }
        if (n == 0) return;
        BotFlush(n);
        // its own CPU time: one MPHPerf line every 120 draws
        _botDrawTicks += System.Diagnostics.Stopwatch.GetTimestamp() - t0;
        if (++_botDraws >= 120)
        {
            Log.Info("MPHPerf", $"bot paths draw: avg {_botDrawTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency / _botDraws:0.00} ms CPU, {n} verts, {view.Links.Count} links");
            _botDraws = 0;
            _botDrawTicks = 0;
        }
    }

    // a height's sheet and grid round the camera (the bots' height limit red, the players' max height blue)
    void BotLimitSheet(ref int n, in Matrix4 vp, Vector3 cam, float lim, Vector4 sheet, Vector4 line)
    {
        float Width(Vector3 p) => MathF.Max(0.035f, (p - cam).Length * 0.0035f);
        const float Step = 5f;
        float half = BotDrawRange;
        float cx = MathF.Round(cam.X / Step) * Step, cz = MathF.Round(cam.Z / Step) * Step;
        Quad(ref n, vp, new Vector3(cx - half, lim, cz - half), new Vector3(cx + half, lim, cz - half),
            new Vector3(cx - half, lim, cz + half), new Vector3(cx + half, lim, cz + half), sheet);
        for (float o = -half; o <= half + 0.01f; o += Step)
        {
            var a1 = new Vector3(cx + o, lim, cz - half); var b1 = new Vector3(cx + o, lim, cz + half);
            var a2 = new Vector3(cx - half, lim, cz + o); var b2 = new Vector3(cx + half, lim, cz + o);
            BotRibbon(ref n, vp, a1, b1, cam, Width(a1), Width(b1), line, line);
            BotRibbon(ref n, vp, a2, b2, cam, Width(a2), Width(b2), line, line);
        }
    }

    // the n vertices drawn, then MphRead's own drawing state back
    void BotFlush(int n)
    {
        if (n == 0) return;
        GLES30.GlUseProgram(_fxProg);
        GLES30.GlBindVertexArray(_fxVao);
        GLES30.GlBindBuffer(GLES30.GlArrayBuffer, _fxVbo);
        GLES30.GlActiveTexture(GLES30.GlTexture0);
        GLES30.GlEnable(GLES30.GlBlend);
        GLES30.GlEnable(GLES30.GlDepthTest);
        GLES30.GlDepthMask(false);
        GLES30.GlDisable(CullFaceCap);
        DrawRun(0, RetroBlend.Alpha, n, white: true);
        // MphRead's own drawing state back, as DrawHolidaySnow leaves it
        GLES30.GlDepthMask(true);
        GLES30.GlUseProgram(_program);
        GLES30.GlBindVertexArray(0);
        GLES30.GlBlendFunc(GLES30.GlSrcAlpha, GLES30.GlOneMinusSrcAlpha);
    }

    // a line from a to b as a strip facing the camera, its colour running from ca to cb
    void BotRibbon(ref int n, in Matrix4 vp, Vector3 a, Vector3 b, Vector3 cam, float wa, float wb, Vector4 ca, Vector4 cb)
    {
        Vector3 d = b - a;
        Vector3 side = Vector3.Cross(d, (a + b) / 2 - cam);
        if (side.LengthSquared < 1e-8f) return;
        side.Normalize();
        if ((n + 6) * 10 > _fxVerts.Length) Array.Resize(ref _fxVerts, _fxVerts.Length * 2);
        Vector4 a0 = FxClip(vp, a + side * wa), a1 = FxClip(vp, a - side * wa), b0 = FxClip(vp, b + side * wb), b1 = FxClip(vp, b - side * wb);
        VertAt(ref n, a0, (0, 0), ca); VertAt(ref n, b0, (1, 0), cb); VertAt(ref n, a1, (0, 1), ca);
        VertAt(ref n, a1, (0, 1), ca); VertAt(ref n, b0, (1, 0), cb); VertAt(ref n, b1, (1, 1), cb);
    }

    void BotRing(ref int n, in Matrix4 vp, Vector3 at, float r, Vector3 cam, float w, Vector4 col)
    {
        const int Sides = 24;
        for (int k = 0; k < Sides; k++)
        {
            float t0 = MathF.Tau * k / Sides, t1 = MathF.Tau * (k + 1) / Sides;
            Vector3 p0 = at + new Vector3(MathF.Cos(t0) * r, 0, MathF.Sin(t0) * r), p1 = at + new Vector3(MathF.Cos(t1) * r, 0, MathF.Sin(t1) * r);
            BotRibbon(ref n, vp, p0, p1, cam, w, w, col, col);
        }
    }
}
