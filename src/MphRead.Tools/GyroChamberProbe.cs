using System;
using System.Collections.Generic;
using System.Linq;
using MphRead.Entities;
using MphRead.Formats;
using MphRecomp.Arenas;
using OpenTK.Mathematics;

namespace MphRead
{
    // -gyroprobe <replay> [from=<s>] [to=<s>] [seat=<n>] [every=<frames>] (owner 2026-12-01, Main Gyro Chamber): plays a
    // replay WITHOUT the arena-file check (the Odin's import can differ from this PC's by a few polygons; the trace is then
    // close, not exact, and says where it stopped matching) and prints the seat's position, speed and standing flag, each
    // of its shots' last spot (where it hit) and, on a shot, the beam ray's first hit along the aim with that surface's
    // terrain and plane. For the 12-01 "glass windows I shot at 0:11/0:12" and "I clip through the platform edge at 0:14"
    internal static class GyroChamberProbe
    {
        static string? Arg(string[] args, string key) => args.FirstOrDefault(a => a.StartsWith(key + "="))?[(key.Length + 1)..];

        public static void Run(string[] args)
        {
            if (args.Length < 2) { Console.WriteLine("usage: -gyroprobe <replay> [from=] [to=] [seat=] [every=] [root=] | -gyroprobe tris x,y,z [r=]"); return; }
            if (args[1] == "tris") { Tris(args); return; }
            if (args[1] == "glass") { Glass(args); return; }
            if (args[1] == "floors") { Floors(args); return; }
            if (args[1] == "ring") { Ring(args); return; }
            if (args[1] == "box") { InBox(args); return; }
            if (args[1] == "prop") { Prop(args); return; }
            if (args[1] == "capglass") { CapGlass(args); return; }
            float from = Arg(args, "from") is string f ? float.Parse(f) : 0, to = Arg(args, "to") is string t ? float.Parse(t) : 9999;
            int every = Arg(args, "every") is string e ? int.Parse(e) : 6;
            if (!ToolPaths.UseDesktopExtraction()) return;
            if (Arg(args, "root") is string root) { EchoesArena.ImportRoot = root; EchoesArena.RegisterImported(root); }
            else EchoesArena.Register(Paths.FileSystem);
            var file = MphRecomp.Replay.ReplayFile.Load(args[1]);
            int seat = Arg(args, "seat") is string s ? int.Parse(s) : file.Settings.LocalSeat;
            Console.WriteLine($"{file.Settings.Mode} in {file.Settings.Arena}, {file.Steps.Count} steps, seat {seat}, {file.Platform} ({file.Build})");
            if (MphRecomp.Replay.ReplayPlayer.CheckBeforeStart(file) is string refused) { Console.WriteLine("REFUSED: " + refused); return; }
            var player = new MphRecomp.Replay.ReplayPlayer(file);
            using MphRecomp.Campaign.CampaignHost host = player.Start();
            if (player.CheckAfterStart() is string why) Console.WriteLine("(file check would refuse: " + why + "; playing anyway)");
            if (Arg(args, "rays") == "1")
            {
                // straight through each window opening (ring side z -156 -> cannon room z -140), at heights over the sill
                foreach (float x in new[] { 29.5f, 31f, 33f, 35f, 36.5f, 44.5f, 46f, 48f, 50f, 51.5f })
                {
                    var line = new System.Text.StringBuilder($"  x {x,5:0.0}:");
                    foreach (float y in new[] { -6.0f, -5.5f, -5f, -4f, -3f, -2f, -1.5f })
                    {
                        var res = new CollisionResult();
                        Vector3 a = new(x, y, -158), bb = new(x, y, -138);
                        TestFlags tf = Arg(args, "beams") == "1" ? TestFlags.Beams : TestFlags.Players;
                        line.Append(CollisionDetection.CheckBetweenPoints(a, bb, tf, host.Scene, ref res)
                            ? $" [{y}: hit z {res.Position.Z:0.0} {res.Terrain} 0x{(ushort)res.Flags:x4} n({res.Plane.X:0.00},{res.Plane.Y:0.00},{res.Plane.Z:0.00}){(res.EntityCollision != null ? " ENT" : "")}]" : $" [{y}: clear]");
                    }
                    Console.WriteLine(line);
                }
                return;
            }
            var shots = new Dictionary<BeamProjectileEntity, Vector3>();
            int firstFail = -1;
            while (!host.Ended && player.Position < file.Steps.Count)
            {
                int step = player.Position;
                MphRecomp.Campaign.CampaignInput input = file.Steps[step].Input;
                player.BeforeStep();
                host.Step(input);
                if (!player.Check(host.Scene) && firstFail < 0)   // (always checked: Check moves the position on)
                {
                    firstFail = step;
                    Console.WriteLine($"  step {step} ({step / 60f:0.00} s): differs from the recording ({player.Failure}); later lines are approximate");
                }
                float sec = step / 60f;
                if (sec > to) break;
                PlayerEntity me = PlayerEntity.Players[seat];
                bool inside = sec >= from;
                var live = new HashSet<BeamProjectileEntity>();
                foreach (EntityBase ent in host.Scene.Entities)
                {
                    if (ent is BeamProjectileEntity b && b.Owner == me) { live.Add(b); shots[b] = b.Position; }
                }
                foreach (BeamProjectileEntity gone in shots.Keys.Where(k => !live.Contains(k)).ToList())
                {
                    Vector3 p = shots[gone];
                    if (inside) Console.WriteLine($"  {sec,6:0.00} s shot ended at ({p.X:0.00}, {p.Y:0.00}, {p.Z:0.00}){Surface(host.Scene, p)}");
                    shots.Remove(gone);
                }
                if (!inside) continue;
                bool fire = seat == file.Settings.LocalSeat && input.Buttons.HasFlag(MphRecomp.Campaign.CampaignButtons.Shoot);
                if (step % every == 0 || fire && step % 2 == 0)
                {
                    Console.WriteLine($"  {sec,6:0.00} s f{step} pos ({me.Position.X:0.00}, {me.Position.Y:0.00}, {me.Position.Z:0.00}) speed ({me.Speed.X:0.000}, {me.Speed.Y:0.000}, {me.Speed.Z:0.000})"
                        + $" stand {me.Flags1.TestFlag(PlayerFlags1.Standing)} alt {me.IsAltForm} hp {me.Health}{(fire ? " FIRE" : "")}");
                }
            }
            Console.WriteLine(firstFail < 0 ? $"exact to step {player.Position}" : $"differs from step {firstFail}");
        }

        // -gyroprobe tris x,y,z [r=2] [arena=M08_MainGyroChamber]: the room's own collision triangles (raw Echoes flags) and
        // render triangles (material flags, blend) with a corner within r MPH units of a spot (MPH coords: Echoes (x, z, -y) x scale)
        static void Tris(string[] args)
        {
            float[] c = args[2].Split(',').Select(v => float.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            var at = new Vector3(c[0], c[1], c[2]);
            float r = Arg(args, "r") is string rs ? float.Parse(rs, System.Globalization.CultureInfo.InvariantCulture) : 2;
            EchoesArena.Def def = EchoesArena.Find(Arg(args, "arena") ?? "M08_MainGyroChamber") ?? throw new ArgumentException("arena");
            string disc = System.IO.Path.GetFullPath(System.IO.Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "brawl_extract", "prime", "echoes_widescreen.iso"));
            using MphRecomp.Import.IFileSource gc = MphRecomp.Import.Disc.DiscImage.Open(disc);
            var pak = new MphRecomp.Import.Retro.Pak(gc.ReadFile(def.Pak), def.Pak);
            var area = MphRecomp.Import.Retro.Mrea.Read(pak.Get(def.Mrea));
            const float s = 1.6f / 2.7f;
            Vector3 M(float x, float y, float z) => new Vector3(x, z, -y) * s;
            var col = area.ReadCollision();
            Console.WriteLine($"collision within {r} of ({at.X}, {at.Y}, {at.Z}):");
            for (int t = 0; t < col.TriangleCount; t++)
            {
                Vector3 V(int k) { int i = col.Triangles[3 * t + k]; return M(col.Vertices[3 * i], col.Vertices[3 * i + 1], col.Vertices[3 * i + 2]); }
                Vector3 a = V(0), b = V(1), d = V(2);
                if (MathF.Min((a - at).Length, MathF.Min((b - at).Length, (d - at).Length)) > r) continue;
                Vector3 n = Vector3.Cross(b - a, d - a).Normalized();
                ulong fl = col.TriangleFlags[t];
                Console.WriteLine($"  c{t} {MphRecomp.Import.Retro.Mrea.Collision.SurfaceOf(fl)} flags {fl:x16} n ({n.X:0.00}, {n.Y:0.00}, {n.Z:0.00})"
                    + $" ({a.X:0.00}, {a.Y:0.00}, {a.Z:0.00}) ({b.X:0.00}, {b.Y:0.00}, {b.Z:0.00}) ({d.X:0.00}, {d.Y:0.00}, {d.Z:0.00})");
            }
            var geo = area.ReadGeometry();
            var mats = new Dictionary<int, int>();
            var box = new Dictionary<int, (Vector3 Lo, Vector3 Hi)>();
            for (int t = 0; t < geo.TriangleCount; t++)
            {
                Vector3 P(int k) { int i = geo.Triangles[3 * t + k].P; return M(geo.Positions[3 * i], geo.Positions[3 * i + 1], geo.Positions[3 * i + 2]); }
                Vector3 a = P(0), b = P(1), d = P(2);
                if (MathF.Min((a - at).Length, MathF.Min((b - at).Length, (d - at).Length)) > r) continue;
                int m = geo.TriangleMaterial[t];
                mats[m] = mats.GetValueOrDefault(m) + 1;
                var lo = Vector3.ComponentMin(a, Vector3.ComponentMin(b, d)); var hi = Vector3.ComponentMax(a, Vector3.ComponentMax(b, d));
                box[m] = box.TryGetValue(m, out var bx) ? (Vector3.ComponentMin(bx.Lo, lo), Vector3.ComponentMax(bx.Hi, hi)) : (lo, hi);
            }
            Console.WriteLine("render triangles by material:");
            foreach ((int m, int n) in mats.OrderBy(kv => kv.Key))
            {
                var mt = geo.Materials[m];
                Console.WriteLine($"  mat {m}: {n} tris, flags 0x{mt.Flags:x}, blend src {mt.BlendSrc} dst {mt.BlendDst}, tex {string.Join("/", mt.TexIds.Select(x => x.ToString("x8")))}"
                    + $" box ({box[m].Lo.X:0.00}, {box[m].Lo.Y:0.00}, {box[m].Lo.Z:0.00})..({box[m].Hi.X:0.00}, {box[m].Hi.Y:0.00}, {box[m].Hi.Z:0.00})");
            }
        }

        // -gyroprobe glass [bit=30] [mat=72]: the room's collision triangles with a flag bit, grouped into pieces that share
        // corners, and its render triangles of one material grouped the same way (each piece's box, MPH units)
        static void Glass(string[] args)
        {
            int bit = Arg(args, "bit") is string bs ? int.Parse(bs) : 30, mat = Arg(args, "mat") is string ms ? int.Parse(ms) : 72;
            EchoesArena.Def def = EchoesArena.Find(Arg(args, "arena") ?? "M08_MainGyroChamber") ?? throw new ArgumentException("arena");
            string disc = System.IO.Path.GetFullPath(System.IO.Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "brawl_extract", "prime", "echoes_widescreen.iso"));
            using MphRecomp.Import.IFileSource gc = MphRecomp.Import.Disc.DiscImage.Open(disc);
            var pak = new MphRecomp.Import.Retro.Pak(gc.ReadFile(def.Pak), def.Pak);
            var area = MphRecomp.Import.Retro.Mrea.Read(pak.Get(def.Mrea));
            const float s = 1.6f / 2.7f;
            Vector3 M(float x, float y, float z) => new Vector3(x, z, -y) * s;
            void Pieces(string what, List<(Vector3 A, Vector3 B, Vector3 C)> tris)
            {
                int[] comp = Enumerable.Repeat(-1, tris.Count).ToArray();
                static bool Share((Vector3 A, Vector3 B, Vector3 C) p, (Vector3 A, Vector3 B, Vector3 C) q)
                {
                    foreach (Vector3 u in new[] { p.A, p.B, p.C }) foreach (Vector3 v in new[] { q.A, q.B, q.C }) if ((u - v).LengthSquared < 1e-4f) return true;
                    return false;
                }
                int n = 0;
                for (int i = 0; i < tris.Count; i++)
                {
                    if (comp[i] >= 0) continue;
                    var todo = new Stack<int>(); todo.Push(i); comp[i] = n;
                    while (todo.Count > 0) { int k = todo.Pop(); for (int j = 0; j < tris.Count; j++) if (comp[j] < 0 && Share(tris[k], tris[j])) { comp[j] = n; todo.Push(j); } }
                    n++;
                }
                Console.WriteLine($"{what}: {tris.Count} triangles in {n} pieces");
                for (int c = 0; c < n; c++)
                {
                    var mine = Enumerable.Range(0, tris.Count).Where(i => comp[i] == c).ToList();
                    Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
                    foreach (int i in mine) foreach (Vector3 v in new[] { tris[i].A, tris[i].B, tris[i].C }) { lo = Vector3.ComponentMin(lo, v); hi = Vector3.ComponentMax(hi, v); }
                    Vector3 e0 = new(lo.X / s, -hi.Z / s, lo.Y / s), e1 = new(hi.X / s, -lo.Z / s, hi.Y / s);
                    Console.WriteLine($"  piece {c}: {mine.Count} tris, MPH ({lo.X:0.00}, {lo.Y:0.00}, {lo.Z:0.00})..({hi.X:0.00}, {hi.Y:0.00}, {hi.Z:0.00}); Echoes ({e0.X:0.0}, {e0.Y:0.0}, {e0.Z:0.0})..({e1.X:0.0}, {e1.Y:0.0}, {e1.Z:0.0})");
                }
            }
            var col = area.ReadCollision();
            var ct = new List<(Vector3, Vector3, Vector3)>();
            for (int t = 0; t < col.TriangleCount; t++)
            {
                if ((col.TriangleFlags[t] & (1UL << bit)) == 0) continue;
                Vector3 V(int k) { int i = col.Triangles[3 * t + k]; return M(col.Vertices[3 * i], col.Vertices[3 * i + 1], col.Vertices[3 * i + 2]); }
                ct.Add((V(0), V(1), V(2)));
            }
            Pieces($"collision with flag bit {bit}", ct);
            var geo = area.ReadGeometry();
            var rt = new List<(Vector3, Vector3, Vector3)>();
            for (int t = 0; t < geo.TriangleCount; t++)
            {
                if (geo.TriangleMaterial[t] != mat) continue;
                Vector3 P(int k) { int i = geo.Triangles[3 * t + k].P; return M(geo.Positions[3 * i], geo.Positions[3 * i + 1], geo.Positions[3 * i + 2]); }
                rt.Add((P(0), P(1), P(2)));
            }
            Pieces($"render material {mat}", rt);
        }

        // -gyroprobe floors x0,z0,x1,z1 [y=top] [step=1]: the floor heights under a grid (MPH units), from the room's own
        // collision, each column's floors top down (to see what is behind a window)
        static void Floors(string[] args)
        {
            float[] b = args[2].Split(',').Select(v => float.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            float top = Arg(args, "y") is string ys ? float.Parse(ys, System.Globalization.CultureInfo.InvariantCulture) : 10;
            float step = Arg(args, "step") is string ss ? float.Parse(ss, System.Globalization.CultureInfo.InvariantCulture) : 1;
            EchoesArena.Def def = EchoesArena.Find(Arg(args, "arena") ?? "M08_MainGyroChamber") ?? throw new ArgumentException("arena");
            string disc = System.IO.Path.GetFullPath(System.IO.Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "brawl_extract", "prime", "echoes_widescreen.iso"));
            using MphRecomp.Import.IFileSource gc = MphRecomp.Import.Disc.DiscImage.Open(disc);
            var pak = new MphRecomp.Import.Retro.Pak(gc.ReadFile(def.Pak), def.Pak);
            var area = MphRecomp.Import.Retro.Mrea.Read(pak.Get(def.Mrea));
            const float s = 1.6f / 2.7f;
            Vector3 M(float x, float y, float z) => new Vector3(x, z, -y) * s;
            var col = area.ReadCollision();
            var tris = new List<(Vector3, Vector3, Vector3)>();
            for (int t = 0; t < col.TriangleCount; t++)
            {
                Vector3 V(int k) { int i = col.Triangles[3 * t + k]; return M(col.Vertices[3 * i], col.Vertices[3 * i + 1], col.Vertices[3 * i + 2]); }
                tris.Add((V(0), V(1), V(2)));
            }
            var ray = new ArenaRaycaster(tris);
            for (float z = b[1]; z <= b[3] + 1e-3f; z += step)
            {
                var line = new System.Text.StringBuilder($"  z {z,7:0.0}:");
                for (float x = b[0]; x <= b[2] + 1e-3f; x += step)
                {
                    var fl = new List<string>();
                    float y = top;
                    for (int g = 0; g < 4 && ray.FloorBelow(new Vector3(x, y, z), 40, 0.5f) is Vector3 f; g++) { fl.Add($"{f.Y:0.0}"); y = f.Y - 0.3f; }
                    line.Append($" [{x:0}:{(fl.Count == 0 ? "-" : string.Join("/", fl))}]");
                }
                Console.WriteLine(line);
            }
        }

        // -gyroprobe ring x0,z0,x1,z1 [step=0.25] [id=0024001d] [y=5]: a room actor's collision mesh (DCLN) against its
        // drawn model (CMDL), both at the actor's frozen spot (Outer Ring: on its Lower gyro waypoint), as floor heights
        // per grid cell "collision/render" (MPH units); "-" = no floor. Where render has a floor and collision none, you fall
        static void Ring(string[] args)
        {
            float[] b = args[2].Split(',').Select(v => float.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            float step = Arg(args, "step") is string ss ? float.Parse(ss, System.Globalization.CultureInfo.InvariantCulture) : 0.25f;
            float top = Arg(args, "y") is string ys ? float.Parse(ys, System.Globalization.CultureInfo.InvariantCulture) : 5;
            uint id = Arg(args, "id") is string ids ? Convert.ToUInt32(ids, 16) : 0x0024001d;
            EchoesArena.Def def = EchoesArena.Find(Arg(args, "arena") ?? "M08_MainGyroChamber") ?? throw new ArgumentException("arena");
            string disc = System.IO.Path.GetFullPath(System.IO.Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "brawl_extract", "prime", "echoes_widescreen.iso"));
            using MphRecomp.Import.IFileSource gc = MphRecomp.Import.Disc.DiscImage.Open(disc);
            var pak = new MphRecomp.Import.Retro.Pak(gc.ReadFile(def.Pak), def.Pak);
            var area = MphRecomp.Import.Retro.Mrea.Read(pak.Get(def.Mrea));
            const float s = 1.6f / 2.7f;
            Vector3 M(Vector3 e) => new Vector3(e.X, e.Z, -e.Y) * s;
            var o = area.ReadScripts().First(x => x.Id == id);
            float[] xf = (float[])o.Transform.Clone();
            if (id == 0x0024001d) { xf[0] = 68.46f; xf[1] = 277.299f; xf[2] = -12.234f; }
            Console.WriteLine($"{o.Type} {o.Name} {o.Id:x8} at ({xf[0]}, {xf[1]}, {xf[2]}) rot ({xf[3]}, {xf[4]}, {xf[5]}) scale ({xf[6]}, {xf[7]}, {xf[8]})");
            uint dcln = o.Root.Find(0x0fc966dc)!.U32, model = o.Root.Find(0xc27ffa8f)!.U32;
            var read = typeof(EchoesTurret).GetMethod("ReadDcln", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!;
            var dv = ((float[] Verts, int[] Tris)?)read.Invoke(null, new object[] { pak.Get(dcln), false, Arg(args, "wound") != "0" });
            var g = MphRecomp.Import.Retro.Cmdl.Load(pak.Get, model);
            List<(Vector3, Vector3, Vector3)> Tris(float[] v, IEnumerable<int> idx, float[] x)
            {
                var res = new List<(Vector3, Vector3, Vector3)>(); int[] ia = idx.ToArray();
                Vector3 P(int i) => M(ArenaHdWriter.Place(x, new Vector3(v[3 * i], v[3 * i + 1], v[3 * i + 2])));
                for (int k = 0; k + 2 < ia.Length; k += 3) res.Add((P(ia[k]), P(ia[k + 1]), P(ia[k + 2])));
                return res;
            }
            void Box(string what, List<(Vector3 A, Vector3 B, Vector3 C)> t)
            {
                Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
                foreach (var q in t) foreach (Vector3 v in new[] { q.A, q.B, q.C }) { lo = Vector3.ComponentMin(lo, v); hi = Vector3.ComponentMax(hi, v); }
                Console.WriteLine($"  {what}: {t.Count} tris, MPH ({lo.X:0.00}, {lo.Y:0.00}, {lo.Z:0.00})..({hi.X:0.00}, {hi.Y:0.00}, {hi.Z:0.00})");
            }
            var ct = Tris(dv!.Value.Verts, dv.Value.Tris, xf);
            var rt = Tris(g.Positions, g.Triangles.Select(c => c.P), xf);
            Box($"collision {dcln:x8}", ct);
            Box($"render {model:x8}", rt);
            var cr = ct;
            var rr = rt;
            {
                // the DCLN's own winding (normal = (b-a) x (c-a), as the area's collision is read): flat tops up, bottoms
                // down, walls by whether they face the ring's centre line (inner wall) or away (outer); and how many the
                // "away from the mesh middle" flip (MainGyroChamber.Seals) turns over
                Vector3 mid = Vector3.Zero; int nv = 0;
                foreach (var q in ct) { mid += q.Item1 + q.Item2 + q.Item3; nv += 3; }
                mid /= nv;
                int up = 0, down = 0, wallIn = 0, wallOut = 0, flipped = 0, other = 0; float upY = 0, downY = 0, inR = 0, outR = 0;
                foreach (var (a, bb, c) in ct)
                {
                    Vector3 n = Vector3.Cross(bb - a, c - a); if (n.LengthSquared < 1e-10f) continue; n.Normalize();
                    Vector3 cen = (a + bb + c) / 3;
                    if (Vector3.Dot(n, cen - mid) < 0) flipped++;
                    if (n.Y > 0.9f) { up++; upY += cen.Y; } else if (n.Y < -0.9f) { down++; downY += cen.Y; }
                    else if (MathF.Abs(n.Y) < 0.3f)
                    {
                        var rad = new Vector2(cen.X - mid.X, cen.Z - mid.Z);
                        if (Vector2.Dot(rad, new Vector2(n.X, n.Z)) < 0) { wallIn++; inR += rad.Length; } else { wallOut++; outR += rad.Length; }
                    }
                    else other++;
                }
                Console.WriteLine($"  own winding: {up} face up, {down} face down, {wallOut} walls face out, {wallIn} walls face the centre, {other} slopes (up faces at y {upY / Math.Max(1, up):0.00}, down at {downY / Math.Max(1, down):0.00}; centre-facing walls at radius {inR / Math.Max(1, wallIn):0.00}, outward ones {outR / Math.Max(1, wallOut):0.00}); the mesh-middle flip turns {flipped} over (middle ({mid.X:0.00}, {mid.Y:0.00}, {mid.Z:0.00}))");
            }
            // the highest triangle under (x, z) below top, either winding (a plain vertical line test)
            string F(List<(Vector3 A, Vector3 B, Vector3 C)> r, float x, float z)
            {
                float best = float.MinValue;
                foreach (var (a, bb, c) in r)
                {
                    float d = (bb.Z - c.Z) * (a.X - c.X) + (c.X - bb.X) * (a.Z - c.Z);
                    if (MathF.Abs(d) < 1e-9f) continue;
                    float l1 = ((bb.Z - c.Z) * (x - c.X) + (c.X - bb.X) * (z - c.Z)) / d;
                    float l2 = ((c.Z - a.Z) * (x - c.X) + (a.X - c.X) * (z - c.Z)) / d;
                    float l3 = 1 - l1 - l2;
                    if (l1 < -1e-4f || l2 < -1e-4f || l3 < -1e-4f) continue;
                    float y = l1 * a.Y + l2 * bb.Y + l3 * c.Y;
                    if (y <= top && y > best) best = y;
                }
                return best == float.MinValue ? "-" : $"{best:0.00}";
            }
            // slice=1: every crossing (not just the top one) along the line from (x0,z0) to (x1,z1), each side on its own row
            string All(List<(Vector3 A, Vector3 B, Vector3 C)> r, float x, float z)
            {
                var ys = new List<float>();
                foreach (var (a, bb, c) in r)
                {
                    float d = (bb.Z - c.Z) * (a.X - c.X) + (c.X - bb.X) * (a.Z - c.Z);
                    if (MathF.Abs(d) < 1e-9f) continue;
                    float l1 = ((bb.Z - c.Z) * (x - c.X) + (c.X - bb.X) * (z - c.Z)) / d;
                    float l2 = ((c.Z - a.Z) * (x - c.X) + (a.X - c.X) * (z - c.Z)) / d;
                    float l3 = 1 - l1 - l2;
                    if (l1 < -1e-4f || l2 < -1e-4f || l3 < -1e-4f) continue;
                    ys.Add(l1 * a.Y + l2 * bb.Y + l3 * c.Y);
                }
                return ys.Count == 0 ? "-" : string.Join(",", ys.Distinct().OrderByDescending(y => y).Select(y => y.ToString("0.00")));
            }
            if (Arg(args, "slice") == "1")
            {
                int n = (int)MathF.Ceiling(new Vector2(b[2] - b[0], b[3] - b[1]).Length / step);
                for (int i = 0; i <= n; i++)
                {
                    float x = b[0] + (b[2] - b[0]) * i / n, z = b[1] + (b[3] - b[1]) * i / n;
                    Console.WriteLine($"  ({x:0.00}, {z:0.00}) col {All(cr, x, z)}  |  ren {All(rr, x, z)}");
                }
                return;
            }
            for (float z = b[1]; z <= b[3] + 1e-3f; z += step)
            {
                var line = new System.Text.StringBuilder($"  z {z,8:0.00}:");
                for (float x = b[0]; x <= b[2] + 1e-3f; x += step) line.Append($" [{x:0.00}: {F(cr, x, z)}/{F(rr, x, z)}]");
                Console.WriteLine(line);
            }
        }

        // -gyroprobe box x0,y0,z0,x1,y1,z1 [pad=0.5]: the room's collision triangles whose middle is in an Echoes box
        // (Echoes coords), with flags and normal (MPH), grouped by flags, to choose what a hole drops
        static void InBox(string[] args)
        {
            float[] b = args[2].Split(',').Select(v => float.Parse(v, System.Globalization.CultureInfo.InvariantCulture)).ToArray();
            float pad = Arg(args, "pad") is string ps ? float.Parse(ps, System.Globalization.CultureInfo.InvariantCulture) : 0.5f;
            EchoesArena.Def def = EchoesArena.Find(Arg(args, "arena") ?? "M08_MainGyroChamber") ?? throw new ArgumentException("arena");
            string disc = System.IO.Path.GetFullPath(System.IO.Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "brawl_extract", "prime", "echoes_widescreen.iso"));
            using MphRecomp.Import.IFileSource gc = MphRecomp.Import.Disc.DiscImage.Open(disc);
            var pak = new MphRecomp.Import.Retro.Pak(gc.ReadFile(def.Pak), def.Pak);
            var area = MphRecomp.Import.Retro.Mrea.Read(pak.Get(def.Mrea));
            const float s = 1.6f / 2.7f;
            Vector3 M(Vector3 e) => new Vector3(e.X, e.Z, -e.Y) * s;
            var col = area.ReadCollision();
            var lo = new Vector3(b[0], b[1], b[2]) - new Vector3(pad); var hi = new Vector3(b[3], b[4], b[5]) + new Vector3(pad);
            var groups = new SortedDictionary<ulong, List<string>>();
            var geo = area.ReadGeometry();
            int glassMat = Arg(args, "mat") is string gm ? int.Parse(gm) : 72;
            var glass = new List<(Vector3, Vector3, Vector3)>();
            for (int t = 0; t < geo.TriangleCount; t++)
            {
                if (geo.TriangleMaterial[t] != glassMat) continue;
                Vector3 G(int k) { int i = geo.Triangles[3 * t + k].P; return new Vector3(geo.Positions[3 * i], geo.Positions[3 * i + 1], geo.Positions[3 * i + 2]); }
                glass.Add((G(0), G(1), G(2)));
            }
            // distance (Echoes metres) from a point to the nearest glass triangle
            float ToGlass(Vector3 p)
            {
                float best = float.MaxValue;
                foreach (var (a, bb, c) in glass) best = MathF.Min(best, (p - Closest(p, a, bb, c)).Length);
                return best;
            }
            for (int t = 0; t < col.TriangleCount; t++)
            {
                Vector3 E(int k) { int i = col.Triangles[3 * t + k]; return new Vector3(col.Vertices[3 * i], col.Vertices[3 * i + 1], col.Vertices[3 * i + 2]); }
                Vector3 a = E(0), bb = E(1), c = E(2), mid = (a + bb + c) / 3;
                if (mid.X < lo.X || mid.Y < lo.Y || mid.Z < lo.Z || mid.X > hi.X || mid.Y > hi.Y || mid.Z > hi.Z) continue;
                Vector3 n = Vector3.Cross(M(bb) - M(a), M(c) - M(a)).Normalized();
                ulong fl = col.TriangleFlags[t];
                if (!groups.TryGetValue(fl, out var l)) groups[fl] = l = new();
                float far = MathF.Max(ToGlass(a), MathF.Max(ToGlass(bb), ToGlass(c)));
                l.Add($"c{t} mid E({mid.X:0.0},{mid.Y:0.0},{mid.Z:0.0}) n({n.X:0.00},{n.Y:0.00},{n.Z:0.00}) glass {ToGlass(mid):0.00} corners {far:0.00}");
            }
            foreach (var (fl, l) in groups)
            {
                Console.WriteLine($"flags {fl:x16} {MphRecomp.Import.Retro.Mrea.Collision.SurfaceOf(fl)}: {l.Count}");
                foreach (string x in l.Take(40)) Console.WriteLine("    " + x);
            }
        }

        // the nearest point of a triangle to p (Ericson, Real-Time Collision Detection 5.1.5)
        internal static Vector3 Closest(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
        {
            Vector3 ab = b - a, ac = c - a, ap = p - a;
            float d1 = Vector3.Dot(ab, ap), d2 = Vector3.Dot(ac, ap);
            if (d1 <= 0 && d2 <= 0) return a;
            Vector3 bp = p - b; float d3 = Vector3.Dot(ab, bp), d4 = Vector3.Dot(ac, bp);
            if (d3 >= 0 && d4 <= d3) return b;
            float vc = d1 * d4 - d3 * d2;
            if (vc <= 0 && d1 >= 0 && d3 <= 0) return a + ab * (d1 / (d1 - d3));
            Vector3 cp = p - c; float d5 = Vector3.Dot(ab, cp), d6 = Vector3.Dot(ac, cp);
            if (d6 >= 0 && d5 <= d6) return c;
            float vb = d5 * d2 - d1 * d6;
            if (vb <= 0 && d2 >= 0 && d6 <= 0) return a + ac * (d2 / (d2 - d6));
            float va = d3 * d6 - d5 * d4;
            if (va <= 0 && d4 - d3 >= 0 && d5 - d6 >= 0) return b + (c - b) * ((d4 - d3) / (d4 - d3 + d5 - d6));
            float den = 1 / (va + vb + vc);
            return a + ab * (vb * den) + ac * (vc * den);
        }

        // the nearest collision surface to a spot: a short beam-ray probe in the six axis directions
        static string Surface(Scene scene, Vector3 p)
        {
            CollisionResult best = default;
            float bestD = float.MaxValue;
            foreach (Vector3 d in new[] { Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitZ })
            {
                var res = new CollisionResult();
                if (CollisionDetection.CheckBetweenPoints(p - d * 0.5f, p + d * 1.0f, TestFlags.Beams, scene, ref res))
                {
                    float dist = (res.Position - p).Length;
                    if (dist < bestD) { bestD = dist; best = res; }
                }
            }
            return bestD == float.MaxValue ? " (no surface near)"
                : $" -> surface {best.Terrain} flags 0x{(ushort)best.Flags:x4} plane ({best.Plane.X:0.00}, {best.Plane.Y:0.00}, {best.Plane.Z:0.00}, {best.Plane.W:0.00}) {(best.EntityCollision != null ? "ENTITY" : "room")}";
        }

        // -gyroprobe prop root=<import dir> (owner 2026-12-01): the dev placer's Cliff Crate, headless: the room has it, one
        // placed in front of the player is solid as its box, lit, saved and read back in a new match, and deleted for good
        static void Prop(string[] args)
        {
            System.Diagnostics.Trace.Listeners.Clear();
            if (!ToolPaths.UseDesktopExtraction()) return;
            string root = Arg(args, "root") ?? throw new ArgumentException("root=<import dir> needed");
            EchoesArena.ImportRoot = root;
            EchoesArena.RegisterImported(root);
            EchoesArena.Def def = EchoesArena.Find(MainGyroChamber.Key) ?? throw new InvalidOperationException("no Main Gyro Chamber");
            string dir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "mph_proptest_" + Environment.ProcessId);
            int fails = 0;
            void Check(bool ok, string what) { if (!ok) fails++; Console.WriteLine($"    {(ok ? "ok  " : "FAIL")} {what}"); }
            var idle = new MphRecomp.Campaign.CampaignInput { SelectWeapon = BeamType.None };
            MphRecomp.Campaign.CampaignHost Start()
            {
                var settings = MphRecomp.Multiplayer.MatchSettings.Quick(GameMode.Battle, def.Room, Hunter.Samus, 0);
                settings.TimeLimitSeconds = 36000;
                settings.PointGoal = 999;
                settings.Solo = true;
                var h = MphRecomp.Campaign.CampaignHost.StartMatch(settings);
                for (int i = 0; i < 600 && (i < 3 || h.Player.Position == Vector3.Zero); i++) h.Step(idle);
                return h;
            }
            bool Hit(MphRecomp.Campaign.CampaignHost h, Vector3 a, Vector3 b, out Vector3 at)
            {
                MphRead.Formats.CollisionResult res = default;
                bool hit = MphRead.Formats.CollisionDetection.CheckBetweenPoints(a, b, MphRead.Formats.TestFlags.None, h.Scene, ref res);
                at = res.Position;
                return hit;
            }
            Vector3 floor, center;
            float yaw;
            using (var host = Start())
            {
                var placer = new PickupPlacement(host.Scene, host.RoomId, dir);
                Check(placer.LastError == null, "no error: " + placer.LastError);
                Check(placer.CanPlaceProp(PlacedProps.CliffCrate), "the room has the Cliff Crate prop");
                PlayerEntity p = host.Player;
                yaw = PlacedProps.Yaw(p.NetAimVector) + 0.4f;
                var ahead = new Vector3(MathF.Sin(yaw), 0, MathF.Cos(yaw));
                Vector3 from = p.Position;
                foreach (EntityBase x in host.Scene.Entities) if (x is PlayerSpawnEntity sp && from == Vector3.Zero) from = sp.Position;
                Vector3? f = null;
                for (int k = 0; k < 16 && f == null; k++)
                {
                    yaw = PlacedProps.Yaw(p.NetAimVector) + 0.4f + k * MathF.PI / 8;
                    ahead = new Vector3(MathF.Sin(yaw), 0, MathF.Cos(yaw));
                    if (placer.FloorBelow(from.AddY(0.5f) + ahead * 2.5f, 4f) is Vector3 g && MathF.Abs(g.Y - from.Y) < 0.3f) f = g;
                }
                Check(f != null, $"a floor in front of {from} (player {p.Position})");
                floor = f ?? p.Position;
                PlacedPropEntity? e = placer.AddProp(PlacedProps.CliffCrate, floor, yaw);
                Check(e != null, "placed");
                if (e == null) { Console.WriteLine($"  FAILED {fails}"); return; }
                for (int i = 0; i < 3; i++) host.Step(idle);
                center = e.Center;
                Console.WriteLine($"    crate at floor {floor}, centre {center}, yaw {yaw:0.00}, pass {e.Model.Pass}, light {(e.Light != null ? "yes" : "none")}");
                Check(e.Light != null, "lit from the import's samples");
                Check(MathF.Abs(center.Y - floor.Y - 0.495f) < 0.05f, "stands on the floor (centre half its height up)");
                // solid: a ray from a metre out at its middle stops on its face; from above, on its top
                Vector3 side = new Vector3(MathF.Cos(yaw), 0, -MathF.Sin(yaw));
                bool sideHit = Hit(host, center + side * 1.5f, center, out Vector3 sideAt);
                Check(sideHit && (sideAt - center).Length is > 0.4f and < 0.55f, $"solid from the side (hit {sideAt}, {(sideAt - center).Length:0.00} from its middle)");
                bool topHit = Hit(host, center.AddY(1.5f), center, out Vector3 topAt);
                Check(topHit && MathF.Abs(topAt.Y - (floor.Y + 0.989f)) < 0.03f, $"solid on top (hit y {topAt.Y:0.000}, top {floor.Y + 0.989f:0.000})");
                Check(placer.Nearest(center)?.Entity == e, "nearest = the crate: " + placer.Nearest(center)?.Label);
                Check(placer.Save(), "saved: " + placer.LastError);
                string text = System.IO.File.ReadAllText(placer.Path!);
                Check(text.Contains("\"Props\"") && text.Contains(PlacedProps.CliffCrate), "the file holds it");
            }
            using (var host = Start())
            {
                var placer = new PickupPlacement(host.Scene, host.RoomId, dir);
                Check(placer.PropCount == 1, $"read back in a new match ({placer.PropCount})");
                PlacedPropEntity? e = null;
                foreach (EnemyInstanceEntity x in host.Scene.GetEnemyInstanceEntities()) if (x is PlacedPropEntity pp) e = pp;
                Check(e != null && (e.Center - center).Length < 0.01f && MathF.Abs(e.Yaw - yaw) < 0.001f, "same spot and facing");
                Check(Hit(host, center.AddY(1.5f), center, out _), "still solid");
                if (e != null) placer.Delete(e);
                bool left = false;
                foreach (EnemyInstanceEntity x in host.Scene.GetEnemyInstanceEntities()) if (x == e) left = true;
                Check(placer.PropCount == 0 && !left, "deleted");
                Check(!Hit(host, center.AddY(1.5f), center.AddY(0.3f), out _), "not solid once deleted");
                Check(placer.Save(), "saved");
                Check(!System.IO.File.ReadAllText(placer.Path!).Contains("\"Props\""), "the file has no Props left (an older file's shape)");
            }
            try { System.IO.Directory.Delete(dir, true); } catch (System.IO.IOException) { }
            Console.WriteLine(fails == 0 ? "  PASS" : $"  FAILED {fails}");
        }
        // -gyroprobe capglass root=<import dir> [bots=N] (owner 2026-12-04, ModeGlass): the window at MPH x 43-53 is back in
        // Capture only. Headless: a Capture match has the pane (solid to players and shots from both sides, the bots'
        // routes through it found again); a Battle match has none and the opening is clear; the other window is open in both
        static void CapGlass(string[] args)
        {
            System.Diagnostics.Trace.Listeners.Clear();
            if (!ToolPaths.UseDesktopExtraction()) return;
            string root = Arg(args, "root") ?? throw new ArgumentException("root=<import dir> needed");
            int bots = Arg(args, "bots") is string bs ? int.Parse(bs) : 0;
            EchoesArena.ImportRoot = root;
            EchoesArena.RegisterImported(root);
            EchoesArena.Def def = EchoesArena.Find(MainGyroChamber.Key) ?? throw new InvalidOperationException("no Main Gyro Chamber");
            int fails = 0;
            void Check(bool ok, string what) { if (!ok) fails++; Console.WriteLine($"    {(ok ? "ok  " : "FAIL")} {what}"); }
            var idle = new MphRecomp.Campaign.CampaignInput { SelectWeapon = BeamType.None };
            IReadOnlyList<ModeGlass.Pane> panes = ModeGlass.For(def.Id, GameMode.Capture);
            Check(panes.Count == 1, $"the import has one Capture pane ({panes.Count})");
            Check(ModeGlass.For(def.Id, GameMode.Battle).Count == 0 && ModeGlass.For(def.Id, GameMode.Bounty).Count == 0, "none in Battle or Bounty");
            if (panes.Count == 0) { Console.WriteLine($"  FAILED {fails}"); return; }
            float[] t = panes[0].Tris;
            Vector3 mid = Vector3.Zero;
            for (int i = 0; i < t.Length / 3; i++) mid += new Vector3(t[3 * i], t[3 * i + 1], t[3 * i + 2]);
            mid /= t.Length / 3;
            // through the pane: along its first triangle's facing
            Vector3 n = Vector3.Cross(new Vector3(t[3], t[4], t[5]) - new Vector3(t[0], t[1], t[2]), new Vector3(t[6], t[7], t[8]) - new Vector3(t[0], t[1], t[2])).Normalized();
            // the other window (PaneBoxes' first): the same spot mirrored across the room's middle plane x (Echoes 68.46)
            float midX = 68.46f * 0.5925926f;
            Vector3 other = new Vector3(2 * midX - mid.X, mid.Y, mid.Z), otherN = new Vector3(-n.X, n.Y, n.Z);
            Console.WriteLine($"    pane middle {mid}, facing {n}; pass {panes[0].Pass}, {t.Length / 9} triangles, terrain {panes[0].Terrain}");
            bool Hit(MphRecomp.Campaign.CampaignHost h, Vector3 a, Vector3 b, MphRead.Formats.TestFlags flags)
            {
                MphRead.Formats.CollisionResult res = default;
                return MphRead.Formats.CollisionDetection.CheckBetweenPoints(a, b, flags, h.Scene, ref res);
            }
            foreach (GameMode mode in new[] { GameMode.Capture, GameMode.Battle })
            {
                Console.WriteLine($"  {mode}:");
                var settings = MphRecomp.Multiplayer.MatchSettings.Quick(mode, def.Room, Hunter.Samus, bots);
                settings.TimeLimitSeconds = 36000;
                settings.PointGoal = 999;
                using var host = MphRecomp.Campaign.CampaignHost.StartMatch(settings);
                for (int i = 0; i < 600 && (i < 3 || host.Player.Position == Vector3.Zero); i++) host.Step(idle);
                int count = 0;
                foreach (EnemyInstanceEntity x in host.Scene.GetEnemyInstanceEntities()) if (x is ModeGlassEntity) count++;
                bool cap = mode == GameMode.Capture;
                Check(count == (cap ? 1 : 0), $"{count} pane entit{(count == 1 ? "y" : "ies")} in the match");
                foreach ((string what, MphRead.Formats.TestFlags flags) in new[] { ("players", MphRead.Formats.TestFlags.Players), ("shots", MphRead.Formats.TestFlags.Beams) })
                {
                    bool fwd = Hit(host, mid - n * 1.5f, mid + n * 1.5f, flags), back = Hit(host, mid + n * 1.5f, mid - n * 1.5f, flags);
                    Check(fwd == cap && back == cap, $"{what}: through the pane's middle {(cap ? "stopped" : "clear")} both ways (in {fwd}, out {back})");
                    bool o1 = Hit(host, other - otherN * 1.5f, other + otherN * 1.5f, flags), o2 = Hit(host, other + otherN * 1.5f, other - otherN * 1.5f, flags);
                    Check(!o1 && !o2, $"{what}: the other window clear both ways (in {o1}, out {o2})");
                }
                Console.WriteLine($"    mode nav: {(ModeNav.LastNote.Length > 0 ? ModeNav.LastNote : "(none)")}");
                if (bots > 0)
                {
                    // the bots play: none ends up pressed against the pane
                    int near = 0, frames = 30 * 120;
                    for (int i = 0; i < frames; i++)
                    {
                        host.Step(idle);
                        foreach (PlayerEntity pl in PlayerEntity.Players)
                        {
                            if (pl.IsBot && pl.Health > 0 && (pl.Position - mid).Length < 2.5f) near++;
                        }
                    }
                    Console.WriteLine($"    {bots} bots, {frames / 30} s: {near} bot-frames within 2.5 units of the pane's middle ({near / 30f:0.0} bot-seconds)");
                }
            }
            Console.WriteLine(fails == 0 ? "  PASS" : $"  FAILED {fails}");
        }
    }
}
