using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MphRecomp.Arenas;
using MphRecomp.Arenas.Editor;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// Map maker survey batch 2 (docs/MAP_EDITOR.md 10d): a ruler and overlays (SURFACES > VIEW AIDS).
// - Ruler (a click tool): click a spot, then another; the line between them shows its length, how far across and how far
//   up, ticked every unit, with a hunter's jump for scale in the status line. A third click starts again; Esc clears it.
// - Jump from the aim: a hunter's running jump drawn from the aimed floor the way the camera faces (rises 2.54, measured
//   by Tools -echoesarena jumpreach; it lands about 7.9 across at its take-off height at the run speed of 0.24 a frame).
// - Room portals and the bots' map: what the last build found (PLAY builds it; "Work them out now" builds a throwaway copy
//   with bots). Portals are orange outlines, the bots' map cyan links between its nodes (jumps yellow). They say "changed
//   since" once the map is edited after that build.
public sealed partial class MapEditorScreen
{
    Vector3? _rulerA, _rulerB;
    public bool ShowJumpArc, ShowPortals, ShowBotMap;
    long _overlayVersion = -1;                      // EditVersion when the shown portals / bots' map were built
    IReadOnlyList<IReadOnlyList<Vector3>> _portals = Array.Empty<IReadOnlyList<Vector3>>();
    ArenaNav.Graph? _botMap;
    ArenaNav.Graph? _hopsFor;                       // the graph _hops was worked out for
    List<(int, int)> _hops = new();

    const float JumpRise = 2.54f;                   // a hunter's jump (ArenaNav: measured, every hunter alike)
    const float JumpGravity = 77f / 4096;           // units / frame^2 (Samus: gravity 77 fx32 per DS frame)
    const float RunSpeed = 0.24f;                   // units / frame running (ArenaNav's measured run)

    bool RulerTool => ClickTool.StartsWith("ruler", StringComparison.Ordinal);
    public bool HasRuler => _rulerA != null;
    public void ClearRuler() => _rulerA = _rulerB = null;

    void RulerClick()
    {
        if (!_hasSel)
        {
            Say("ruler: click a spot on a block (a floor, wall or ceiling)");
            return;
        }
        if (_rulerA == null || _rulerB != null)
        {
            (_rulerA, _rulerB) = (_hitPoint, null);
            Say("ruler: now click the second spot", 4);
        }
        else
        {
            _rulerB = _hitPoint;
            Say(RulerText!, 8);
        }
    }

    // the far end: the second click, else (measuring) where the aim is now
    Vector3? RulerEnd => _rulerB ?? (_rulerA != null && _hasSel && RulerTool ? _hitPoint : null);

    string? RulerText
    {
        get
        {
            if (_rulerA is not Vector3 a || RulerEnd is not Vector3 b) return null;
            Vector3 d = b - a;
            float across = new Vector2(d.X, d.Z).Length;
            string jump = d.Y > JumpRise ? "too high for a jump" : across <= JumpReach(d.Y) ? "a running jump makes it" : "too far for a running jump";
            return $"RULER: {d.Length:0.##} units   across {across:0.##}   up {d.Y:0.##}   ({jump}; a jump rises {JumpRise}, a hunter is 1.6 tall)";
        }
    }

    // how far across a running jump gets before it is back down to `up` above its take-off (null-safe: up > rise = 0)
    static float JumpReach(float up)
    {
        float v = MathF.Sqrt(2 * JumpGravity * JumpRise);
        float disc = v * v - 2 * JumpGravity * up;
        if (disc < 0) return 0;
        float t = (v + MathF.Sqrt(disc)) / JumpGravity;   // the later time it passes that height
        return t * RunSpeed;
    }

    void RulerLines(List<float> lines)
    {
        if (_rulerA is not Vector3 a) return;
        var col = new Vector3(1, 0.95f, 0.3f);
        CubeLines(lines, a - new Vector3(0.08f), a + new Vector3(0.08f), col);
        if (RulerEnd is not Vector3 b) return;
        CubeLines(lines, b - new Vector3(0.08f), b + new Vector3(0.08f), col);
        Line(lines, a, b, col);
        // the across and up parts, dimmer
        var foot = new Vector3(b.X, a.Y, b.Z);
        Line(lines, a, foot, col * 0.55f);
        Line(lines, foot, b, col * 0.55f);
        // a tick every unit along it
        float len = (b - a).Length;
        if (len < 0.01f) return;
        Vector3 dir = (b - a) / len;
        Vector3 side = MathF.Abs(dir.Y) > 0.9f ? Vector3.UnitX : Vector3.Normalize(Vector3.Cross(dir, Vector3.UnitY));
        for (int k = 1; k < len && k < 200; k++)
        {
            Vector3 p = a + dir * k;
            float s = k % 4 == 0 ? 0.25f : 0.12f;
            Line(lines, p - side * s, p + side * s, col);
        }
    }

    // a running jump from the aimed floor, the way the camera faces: up to its top, then down until 4 under the take-off
    void JumpArcLines(List<float> lines)
    {
        if (!ShowJumpArc || !_hasSel || _selAxis != 1 || _selSide != 1) return;
        var flat = new Vector3(MathF.Sin(_yaw), 0, -MathF.Cos(_yaw));
        Vector3 o = _hitPoint + new Vector3(0, 0.05f, 0);
        float v = MathF.Sqrt(2 * JumpGravity * JumpRise);
        var col = new Vector3(0.45f, 1, 0.45f);
        Vector3 last = o;
        for (int f = 1; f < 120; f++)
        {
            float y = v * f - JumpGravity * f * f / 2;
            Vector3 p = o + flat * (RunSpeed * f) + new Vector3(0, y, 0);
            if (y < -4) break;
            Line(lines, last, p, y >= 0 ? col : col * 0.5f);
            last = p;
        }
        // the top and the landing at take-off height
        float reach = JumpReach(0);
        Vector3 top = o + flat * (reach / 2) + new Vector3(0, JumpRise, 0), land = o + flat * reach;
        Line(lines, top - new Vector3(0, 0.3f, 0), top + new Vector3(0, 0.3f, 0), col);
        Ring(lines, land, 0.5f, col);
        Line(lines, new Vector3(o.X, o.Y + JumpRise, o.Z), top, col * 0.4f);
    }

    public string OverlayStateText => _overlayVersion < 0 ? "not worked out yet (PLAY or Work them out now)"
        : _overlayVersion == EditVersion ? $"{_portals.Count} portals, {_botMap?.Nodes.Count ?? 0} bot nodes"
        : $"{_portals.Count} portals, {_botMap?.Nodes.Count ?? 0} bot nodes (changed since: work them out again)";

    // after any build (PLAY or the overlay's own): keep what it found
    void TakeOverlay(bool bots)
    {
        _portals = MapCompiler.LastPortals;
        if (bots) _botMap = MapCompiler.LastBotGraph;
        _overlayVersion = EditVersion;
    }

    // a throwaway build with bots (a temp folder, deleted after), for the overlays
    public void WorkOutOverlays()
    {
        string folder = Path.Combine(Path.GetTempPath(), "SecondHunt-mapmaker-overlay-" + Environment.ProcessId);
        try
        {
            MapMarker? first = _doc.Markers.FirstOrDefault(m => m.Kind == MapMarker.Spawn);
            Vector3 spawn = first != null ? MarkerPos(first) + new Vector3(0, 0.05f, 0) : _cam;
            Directory.CreateDirectory(folder);
            var clock = System.Diagnostics.Stopwatch.StartNew();
            MapCompiler.Compile(_world, folder, spawn, first?.Yaw ?? _yaw, _textures, lavaDamage: _doc.LavaDamage, autoPortals: _doc.AutoPortals, bots: true,
                markers: _doc.Markers, killHeight: _doc.KillHeight, lighting: MapLighting.From(_doc), sky: _doc.Sky, music: _doc.Music, title: _doc.Name);
            TakeOverlay(true);
            ShowPortals = ShowBotMap = true;
            Say($"worked out in {clock.Elapsed.TotalSeconds:0.0} s: {_portals.Count} room portals (orange), {_botMap?.Nodes.Count ?? 0} bot nodes (cyan; jumps yellow)", 6);
        }
        catch (Exception ex)
        {
            Say("couldn't work them out: " + ex.Message, 6);
        }
        finally
        {
            try { Directory.Delete(folder, true); } catch { }
        }
    }

    // the outline pass's cost (build + draw of every line, a running average over about 60 frames), for the board's
    // ON / OFF perf check (rule 11): --mmscript perf logs it
    double _linesMs;
    int _lineCount;

    void LinesTimed(long start, int floats)
    {
        double ms = (System.Diagnostics.Stopwatch.GetTimestamp() - start) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        _linesMs = _linesMs == 0 ? ms : _linesMs + (ms - _linesMs) / 60;
        _lineCount = floats / (2 * Stride);
    }

    public string PerfText => $"lines pass {_linesMs:0.000} ms a frame (avg), {_lineCount} lines";

    void OverlayLines(List<float> lines)
    {
        if (ShowPortals)
        {
            var col = new Vector3(1, 0.55f, 0.1f);
            foreach (IReadOnlyList<Vector3> p in _portals)
            {
                for (int k = 0; k < p.Count; k++) Line(lines, p[k], p[(k + 1) % p.Count], col);
                if (p.Count >= 4)
                {
                    Line(lines, p[0], p[2], col * 0.5f);
                    Line(lines, p[1], p[3], col * 0.5f);
                }
            }
        }
        if (ShowBotMap && _botMap is ArenaNav.Graph g)
        {
            var node = new Vector3(0.3f, 0.95f, 1);
            var jump = new Vector3(1, 0.85f, 0.2f);
            var up = new Vector3(0, 0.3f, 0);
            var jumps = new HashSet<(int, int)>();
            foreach (int[] l in g.Links) jumps.Add((l[0], l[1]));
            // a graph written as next hops only (ArenaNav's room sets clear Edges): its links are the first hops, worked out
            // once per graph (n x n), not every frame
            if (g.Edges.All(e => e.Count == 0) && g.Next.GetLength(0) == g.Nodes.Count)
            {
                if (_hopsFor != g)
                {
                    _hopsFor = g;
                    var pairs = new HashSet<(int, int)>();
                    int n = g.Nodes.Count;
                    for (int a = 0; a < n; a++)
                    {
                        for (int b = 0; b < n && b < g.Next.GetLength(1); b++)
                        {
                            int w = g.Next[a, b];
                            if (w >= 0 && w < n && w != a) pairs.Add((Math.Min(a, w), Math.Max(a, w)));
                        }
                    }
                    _hops = pairs.ToList();
                }
                foreach ((int a, int b) in _hops)
                {
                    bool j = jumps.Contains((a, b)) || jumps.Contains((b, a));
                    Line(lines, g.Nodes[a] + up, g.Nodes[b] + up, j ? jump : node * 0.6f);
                }
            }
            for (int a = 0; a < g.Nodes.Count; a++)
            {
                Vector3 p = g.Nodes[a] + up;
                Line(lines, p - new Vector3(0.2f, 0, 0), p + new Vector3(0.2f, 0, 0), node);
                Line(lines, p - new Vector3(0, 0, 0.2f), p + new Vector3(0, 0, 0.2f), node);
                if (a >= g.Edges.Count) continue;
                foreach ((int to, float _) in g.Edges[a])
                {
                    if (to < 0 || to >= g.Nodes.Count) continue;
                    bool j = jumps.Contains((a, to)) || jumps.Contains((to, a));
                    if (!j && to < a) continue;   // a walk both ways: once
                    Line(lines, p, g.Nodes[to] + up, j ? jump : node * 0.6f);
                }
            }
        }
    }
}
