using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using MphRead.Entities;
using MphRead.Formats.Collision;
using MphRead.Formats.Culling;
using MphRecomp.Campaign;
using OpenTK.Mathematics;

namespace MphRead
{
    // -replayportalprobe <replay> maproot=<dir with public/> [from=<step>] [to=<step>] (owner 11-28: parts of a Quake map's
    // house didn't draw depending on the view): each step in range, the camera's room part, the parts the game's portal walk
    // (RoomEntity.UpdateRoomParts, the step's own frustum) marks visible, how many of the 32 frustum items it used, and the
    // parts whose geometry is in the view and reachable through portals in the view but weren't drawn. The room's own walk
    // is run again after, so the replay plays as recorded.
    internal static class PortalProbe
    {
        const BindingFlags F = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        static readonly FieldInfo _active = typeof(RoomEntity).GetField("_activeRoomParts", F)!;
        static readonly FieldInfo _index = typeof(RoomEntity).GetField("_roomFrustumIndex", F)!;
        static readonly FieldInfo _portals = typeof(RoomEntity).GetField("_portals", F)!;
        static readonly FieldInfo _models = typeof(RoomEntity).GetField("_models", F)!;
        static readonly MethodInfo _clear = typeof(RoomEntity).GetMethod("ClearRoomPartState", F)!;
        static readonly MethodInfo _walk = typeof(RoomEntity).GetMethod("UpdateRoomParts", F)!;
        static readonly FieldInfo _view = typeof(Scene).GetField("_viewMatrix", F)!;
        static readonly FieldInfo _fFov = typeof(Scene).GetField("_frustumFov", F)!;
        static int _from, _to, _every;
        static int _steps, _full, _missing;
        static readonly Dictionary<int, int> _missCount = new();
        static List<(Vector3 Min, Vector3 Max)>[]? _partBoxes;

        public static void Run(string[] args)
        {
            string? root = args.FirstOrDefault(a => a.StartsWith("maproot="))?[8..];
            if (root != null) MphRecomp.Arenas.Editor.MapShare.RootOverride = Path.GetFullPath(root);
            _from = int.TryParse(args.FirstOrDefault(a => a.StartsWith("from="))?[5..], out int f) ? f : 0;
            _to = int.TryParse(args.FirstOrDefault(a => a.StartsWith("to="))?[3..], out int t) ? t : int.MaxValue;
            _every = int.TryParse(args.FirstOrDefault(a => a.StartsWith("every="))?[6..], out int e) ? e : 1;
            _rays = args.Contains("rays=1");
            float[]? nv = args.FirstOrDefault(a => a.StartsWith("near="))?[5..].Split(',')
                .Select(s => float.Parse(s, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            if (nv is { Length: 4 }) _near = (new Vector3(nv[0], nv[1], nv[2]), nv[3]);
            if (float.TryParse(args.FirstOrDefault(a => a.StartsWith("widen="))?[6..], System.Globalization.NumberStyles.Float,
                System.Globalization.CultureInfo.InvariantCulture, out float w)) Scene.HostDrawCullWiden = _ => w;
            ReplayTest.StepProbe = Probe;
            ReplayTest.PlayFile(new[] { "-replayplay", args[1], "view=draw" });
            Console.WriteLine($"PORTALPROBE: {_steps} steps, {_full} with the frustum pool full, {_missing} with an in-view part not drawn"
                + (_rays ? $"; draw walk: worst {_worstItems} frustum items, {_lostSteps} step/widen pictures with a seen node not drawn" : ""));
            foreach ((int p, int n) in _missCount.OrderBy(k => k.Key)) Console.WriteLine($"  part {p}: not drawn while in view on {n} steps");
        }

        static void Probe(int step, CampaignHost host)
        {
            if (step < _from || step > _to || (step - _from) % _every != 0) return;
            Scene scene = host.Scene;
            PlayerEntity? main = PlayerEntity.Main;
            if (scene.Room is not RoomEntity room || main == null || main.CameraInfo.NodeRef.PartIndex == -1) return;
            _partBoxes ??= Boxes(room);
            _steps++;
            _clear.Invoke(room, null);
            _walk.Invoke(room, null);
            var active = (bool[])_active.GetValue(room)!;
            int used = (int)_index.GetValue(room)!;
            Vector3 cam = scene.CameraPosition;
            Matrix4 view = (Matrix4)_view.GetValue(scene)!;
            float fov = (float)_fFov.GetValue(scene)!;
            Matrix4 clip = view * scene.GetPerspectiveMatrix(fov > 0 ? fov : MathHelper.DegreesToRadians(60));
            int camPart = main.CameraInfo.NodeRef.PartIndex, boxPart = room.GetNodeRefContaining(cam).PartIndex;
            // parts reachable from the camera's part through portals whose rectangle is in the view (no narrowing, no limits)
            var portals = (System.Collections.IList)_portals.GetValue(room)!;
            var reach = new HashSet<int> { camPart };
            var queue = new Queue<int>(reach);
            while (queue.Count > 0)
            {
                int p = queue.Dequeue();
                foreach (object o in portals)
                {
                    var portal = (Portal)o;
                    if (!portal.Active) continue;
                    int a = portal.NodeRef1.PartIndex, b = portal.NodeRef2.PartIndex;
                    int next = a == p ? b : b == p ? a : -1;
                    if (next < 0 || reach.Contains(next)) continue;
                    if (!InView(clip, portal.Points)) continue;
                    reach.Add(next);
                    queue.Enqueue(next);
                }
            }
            var drawn = Enumerable.Range(0, active.Length).Where(i => active[i]).ToList();
            var miss = reach.Where(p => !active[p] && _partBoxes[p].Any(bx => InView(clip, Corners(bx)))).OrderBy(p => p).ToList();
            if (used >= 32) _full++;
            if (miss.Count > 0)
            {
                _missing++;
                foreach (int p in miss) _missCount[p] = _missCount.GetValueOrDefault(p) + 1;
            }
            Vector3 fwd = -view.Inverted().Row2.Xyz.Normalized();
            Console.WriteLine($"  step {step} ({step / 60f:0.00} s): cam {cam.X:0.0},{cam.Y:0.0},{cam.Z:0.0} look {fwd.X:0.00},{fwd.Y:0.00},{fwd.Z:0.00} "
                + $"part {camPart} (box {boxPart}) items {used} drawn [{string.Join(",", drawn)}] reach [{string.Join(",", reach.OrderBy(p => p))}]"
                + (miss.Count > 0 ? $" NOT DRAWN [{string.Join(",", miss)}]" : ""));
            if (_rays) Rays(scene, room, view, cam, fov > 0 ? fov : MathHelper.DegreesToRadians(60));
            _clear.Invoke(room, null);
            _walk.Invoke(room, null);
        }

        // rays=1: the screen cast as a grid of rays against the room's drawn triangles; a pixel whose first hit is on a
        // node the draw list (CullProbe.Walk: active part + IsNodeVisible on its frustum links) leaves out is a hole
        static bool _rays;
        static (Vector3, float)? _near;
        static List<(Vector3 A, Vector3 B, Vector3 C, string Node)>? _tris;
        static readonly Dictionary<string, (int Opaque, int Clear)> _matHits = new();
        static readonly MethodInfo _cullWalk = typeof(CullProbe).GetMethod("Walk", BindingFlags.Static | BindingFlags.NonPublic)!;
        static readonly FieldInfo _fEye = typeof(Scene).GetField("_frustumCamPos", F)!;
        static readonly MethodInfo _beginDraw = typeof(RoomEntity).GetMethod("BeginHostDrawWalk", F)!;
        static readonly FieldInfo _drawWalk = typeof(RoomEntity).GetField("_hostDrawWalk", F)!;
        static readonly FieldInfo _drawParts = typeof(RoomEntity).GetField("_hostDrawParts", F)!;
        static readonly FieldInfo _drawPartsOn = typeof(RoomEntity).GetField("_hostDrawPartsOn", F)!;
        static int _worstItems, _lostSteps;

        static void Rays(Scene scene, RoomEntity room, Matrix4 view, Vector3 cam, float fov)
        {
            var models = (IReadOnlyList<ModelInstance>)_models.GetValue(room)!;
            Model model = models[0].Model;
            if (_tris == null)
            {
                _tris = new();
                foreach (Node part in model.Nodes)
                {
                    if (part.RoomPartId < 0 || part.ChildIndex == -1) continue;
                    for (int i = part.ChildIndex; i != -1; i = model.Nodes[i].NextIndex)
                    {
                        Node node = model.Nodes[i];
                        if (node.MeshCount == 0) continue;
                        Vector3 mn = new(float.MaxValue), mx = new(float.MinValue);
                        int count = 0;
                        foreach (int id in node.GetMeshIds())
                        {
                            float[] v = MphRecomp.Render.DsDisplayList.Decode(model, model.Meshes[id], isRoom: true);
                            int n = v.Length / MphRecomp.Render.DsDisplayList.Stride;
                            for (int t = 0; t + 2 < n; t += 3)
                            {
                                Vector3 P(int k) { int o = (t + k) * MphRecomp.Render.DsDisplayList.Stride; return new Vector3(v[o], v[o + 1], v[o + 2]) * model.Scale.X; }
                                Vector3 a = P(0), b = P(1), c = P(2);
                                _tris.Add((a, b, c, $"{part.RoomPartId}:{node.Name}|{model.Materials[model.Meshes[id].MaterialId].Name}{(model.Materials[model.Meshes[id].MaterialId].RenderMode == RenderMode.Translucent ? " SEE-THROUGH" : "")}#{model.Materials[model.Meshes[id].MaterialId].Culling.ToString()[0]}"));
                                mn = Vector3.ComponentMin(mn, Vector3.ComponentMin(a, Vector3.ComponentMin(b, c)));
                                mx = Vector3.ComponentMax(mx, Vector3.ComponentMax(a, Vector3.ComponentMax(b, c)));
                                count++;
                            }
                        }
                        bool inside = mn.X >= node.MinBounds.X - 0.01f && mn.Y >= node.MinBounds.Y - 0.01f && mn.Z >= node.MinBounds.Z - 0.01f
                            && mx.X <= node.MaxBounds.X + 0.01f && mx.Y <= node.MaxBounds.Y + 0.01f && mx.Z <= node.MaxBounds.Z + 0.01f;
                        Console.WriteLine($"  node {part.RoomPartId}:{node.Name}: {count} tris, verts {mn} .. {mx}, node box {node.MinBounds} .. {node.MaxBounds}"
                            + (inside ? "" : " VERTS OUTSIDE THE NODE BOX"));
                    }
                }
                // near=x,y,z,r: the drawn triangles whose box comes within r of the point (what a gap is made of)
                if (_near is (Vector3 np, float nr))
                {
                    foreach ((Vector3 a, Vector3 b, Vector3 c, string node) in _tris)
                    {
                        Vector3 lo = Vector3.ComponentMin(a, Vector3.ComponentMin(b, c)) - new Vector3(nr), hi = Vector3.ComponentMax(a, Vector3.ComponentMax(b, c)) + new Vector3(nr);
                        if (np.X < lo.X || np.Y < lo.Y || np.Z < lo.Z || np.X > hi.X || np.Y > hi.Y || np.Z > hi.Z) continue;
                        Vector3 n = Vector3.Cross(b - a, c - a).Normalized();
                        Console.WriteLine($"  near: {node} ({a.X:0.###},{a.Y:0.###},{a.Z:0.###}) ({b.X:0.###},{b.Y:0.###},{b.Z:0.###}) ({c.X:0.###},{c.Y:0.###},{c.Z:0.###}) n ({n.X:0.##},{n.Y:0.##},{n.Z:0.##})");
                    }
                }
            }
            Vector3 eye = (Vector3)_fEye.GetValue(scene)!;
            var drawnNodes = (HashSet<string>)_cullWalk.Invoke(null, new object[] { scene, room, view, cam, eye, fov })!;
            var drawn = drawnNodes.Select(s => { string[] p = s.Split(':'); return $"{p[0]}:{p[2]}"; }).ToHashSet();
            Matrix4 inv = (view * scene.GetPerspectiveMatrix(fov)).Inverted();
            const int W = 96, H = 54;
            var holes = new Dictionary<string, (int Count, Vector3 At)>();
            var seen = new Dictionary<string, int>();
            for (int y = 0; y < H; y++)
            {
                for (int x = 0; x < W; x++)
                {
                    float nx = (x + 0.5f) / W * 2 - 1, ny = (y + 0.5f) / H * 2 - 1;
                    Vector4 far = new Vector4(nx, ny, 1, 1) * inv;
                    Vector3 dir = (far.Xyz / far.W - cam).Normalized();
                    float best = float.MaxValue;
                    string? hit = null;
                    bool culled = false;
                    foreach ((Vector3 a, Vector3 b, Vector3 c, string node) in _tris)
                    {
                        float d = Hit(cam, dir, a, b, c);
                        if (d > 0.01f && d < best)
                        {
                            best = d; hit = node;
                            // the GPU's face cull (CCW front): Back culls a face seen from behind, Front one seen from in front
                            bool front = Vector3.Dot(Vector3.Cross(b - a, c - a), dir) < 0;
                            culled = node.EndsWith("#B") ? !front : node.EndsWith("#F") && front;
                        }
                    }
                    if (hit == null) continue;
                    seen[hit] = seen.GetValueOrDefault(hit) + 1;
                    if (culled) { var k = "FACE-CULLED " + hit; holes.TryGetValue(k, out var hc); holes[k] = (hc.Count + 1, hc.Count == 0 ? cam + dir * best : hc.At); }
                    if (!drawn.Contains(hit.Split((char)124)[0]))
                    {
                        holes.TryGetValue(hit, out var h);
                        holes[hit] = (h.Count + 1, h.Count == 0 ? cam + dir * best : h.At);
                    }
                }
            }
            // the app's draw walk: the step's frustum widened (LookCullWiden: the aim's turn + its last turn + 0.15 rad;
            // Scene.HostDrawFrustum's fov maths), for a range of widens
            float aspect = scene.Size.X / (float)scene.Size.Y;
            foreach (bool drawWalk in new[] { false, true })
            foreach (float widen in new[] { 0.15f, 0.3f, 0.5f, 0.8f, 1.2f })
            {
                float sides = MathF.Min(MathF.Atan(aspect * MathF.Tan(fov / 2)) + widen, MathHelper.DegreesToRadians(85));
                float wfov = MathF.Min(MathF.Max(fov + 2 * widen, 2 * MathF.Atan(MathF.Tan(sides) / aspect)), MathHelper.DegreesToRadians(170));
                if (drawWalk) _beginDraw.Invoke(room, null); // the draw-only walk's rules (RoomEntity._hostDrawWalk)
                var wide = ((HashSet<string>)_cullWalk.Invoke(null, new object[] { scene, room, view, cam, eye, wfov })!)
                    .Select(s => { string[] p = s.Split(':'); return $"{p[0]}:{p[2]}"; }).ToHashSet();
                _drawWalk.SetValue(room, false);
                int items = (int)_index.GetValue(room)!;
                var lost = seen.Keys.Select(k => k.Split((char)124)[0]).Distinct().Where(n => !wide.Contains(n)).ToList();
                if (drawWalk) _worstItems = Math.Max(_worstItems, items);
                if (drawWalk && lost.Count > 0) _lostSteps++;
                Console.WriteLine($"    {(drawWalk ? "draw walk" : "vanilla  ")} widen {widen:0.00}: items {items}{(items >= (drawWalk ? 256 : 32) ? " POOL FULL" : "")}, draws {wide.Count} nodes"
                    + (lost.Count > 0 ? $", SEEN BUT NOT DRAWN: {string.Join(", ", lost)}" : ""));
            }
            // the parts the real draw path (GetDrawInfo, widen= sets Scene.HostDrawCullWiden) left for the last picture
            var real = (bool[])_drawParts.GetValue(room)!;
            var realLost = seen.Keys.Select(k => int.Parse(k.Split(':')[0])).Distinct().Where(p => !real[p]).ToList();
            if ((bool)_drawPartsOn.GetValue(room)!)
                Console.WriteLine($"    real draw parts [{string.Join(",", Enumerable.Range(0, real.Length).Where(i => real[i]))}]"
                    + (realLost.Count > 0 ? $" SEEN BUT NOT DRAWN: {string.Join(",", realLost)}" : ""));
            Console.WriteLine($"    rays: seen {string.Join(", ", seen.OrderByDescending(k => k.Value).Select(k => $"{k.Key} {k.Value}"))}");
            Console.WriteLine($"    draw list: {string.Join(", ", drawn.OrderBy(s => s))}");
            foreach ((string node, (int count, Vector3 at)) in holes)
                Console.WriteLine($"    HOLE: node {node} seen on {count} of {W * H} pixels but not drawn (first at {at})");
        }

        static float Hit(Vector3 o, Vector3 d, Vector3 a, Vector3 b, Vector3 c)
        {
            Vector3 e1 = b - a, e2 = c - a, p = Vector3.Cross(d, e2);
            float det = Vector3.Dot(e1, p);
            if (MathF.Abs(det) < 1e-9f) return -1;
            float inv = 1 / det;
            Vector3 s = o - a;
            float u = Vector3.Dot(s, p) * inv;
            if (u < 0 || u > 1) return -1;
            Vector3 q = Vector3.Cross(s, e1);
            float v = Vector3.Dot(d, q) * inv;
            if (v < 0 || u + v > 1) return -1;
            return Vector3.Dot(e2, q) * inv;
        }

        static List<(Vector3, Vector3)>[] Boxes(RoomEntity room)
        {
            var result = Enumerable.Range(0, 32).Select(_ => new List<(Vector3, Vector3)>()).ToArray();
            var models = (IReadOnlyList<ModelInstance>)_models.GetValue(room)!;
            Model model = models[0].Model;
            foreach (Node part in model.Nodes)
            {
                if (part.RoomPartId < 0 || part.ChildIndex == -1) continue;
                var stack = new Stack<int>();
                stack.Push(part.ChildIndex);
                while (stack.Count > 0)
                {
                    for (int i = stack.Pop(); i != -1; i = model.Nodes[i].NextIndex)
                    {
                        Node node = model.Nodes[i];
                        if (node.ChildIndex != -1) stack.Push(node.ChildIndex);
                        if (node.MeshCount > 0) result[part.RoomPartId].Add((node.MinBounds, node.MaxBounds));
                    }
                }
            }
            for (int p = 0; p < 32; p++)
            {
                if (result[p].Count == 0) continue;
                Vector3 mn = result[p].Aggregate(new Vector3(float.MaxValue), (m, b) => Vector3.ComponentMin(m, b.Item1));
                Vector3 mx = result[p].Aggregate(new Vector3(float.MinValue), (m, b) => Vector3.ComponentMax(m, b.Item2));
                Console.WriteLine($"  part {p}: {result[p].Count} nodes, box {mn} .. {mx}");
            }
            return result;
        }

        static IEnumerable<Vector3> Corners((Vector3 Min, Vector3 Max) b)
        {
            for (int i = 0; i < 8; i++)
                yield return new Vector3((i & 1) != 0 ? b.Max.X : b.Min.X, (i & 2) != 0 ? b.Max.Y : b.Min.Y, (i & 4) != 0 ? b.Max.Z : b.Min.Z);
        }

        // whether a convex point set overlaps the view volume (clip-space: every plane has some point inside)
        static bool InView(Matrix4 clip, IEnumerable<Vector3> points)
        {
            var c = points.Select(p => new Vector4(p, 1) * clip).ToList();
            if (c.All(v => v.X < -v.W) || c.All(v => v.X > v.W) || c.All(v => v.Y < -v.W) || c.All(v => v.Y > v.W)
                || c.All(v => v.Z < -v.W) || c.All(v => v.Z > v.W) || c.All(v => v.W <= 0)) return false;
            return true;
        }
    }
}
