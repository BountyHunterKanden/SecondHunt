using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using MphRead;
using MphRecomp.Import;
using MphRecomp.Import.Retro;
using MphRecomp.PrimeMusic;
using OpenTK.Mathematics;

namespace MphRecomp.Arenas
{
    using Anim = MphRecomp.Import.Retro.Anim;

    // Main Gyro Chamber (Echoes' Sanctuary Fortress room, Metroid5.pak MREA 73342a54) as a multiplayer arena (thread 6a6158,
    // owner 2026-11-16). The room is frozen as the campaign leaves it, before the rest of EchoesArena.Import reads it
    // (Freeze rewrites the script objects' transforms, Active and layers):
    //   the two elevators down (their lower waypoints); no pads on them (12-03: the owner places their own with the placer;
    //   the import's ElevatorPads, a pad on each to its top stop, came out)
    //   the three glass panels gone, whole and broken (owner 2026-11-16: "remove them so that it leaves holes that can be
    //   jumped through"); the centre sphere broken (gone: its bottom pieces stay), the L2 pickup gone
    //   the gyro rings at the pose they stop at (the outer ring on its Lower gyro waypoint; the inner one as authored)
    //   the spinner door open, the Echo Gate in front of the morph ball cannon down (its waypoint), its Echo Locks gone
    //   the cannon's own pieces gone: ArenaCannons.Find turns its SPFN and ball slot into a jump pad to its landing
    //   no spider ball (EchoesArena skips the spider track flags here; the BALWs and the hint go)
    // The five doors are sealed with Echoes' lock look as Mining Plaza's (door closed, Door Lock, shield, own box; the
    // two Missile Locks too). The morph ball tunnels are open: the Cliff Crates that plugged their mouths (11-16) are gone
    // (owner 2026-12-01: "remove all the crates i had you add to the morph ball tunnels"); the crate is a dev placer item
    // instead. The two glass windows the owner shot out (12-01) are gone too (Panes); the one at MPH x 43-53 is back in
    // Capture matches only (owner 12-04, ModeGlass).
    internal static class MainGyroChamber
    {
        public const string Key = "M08_MainGyroChamber";
        public const string MusicKey = TrackCatalog.Kind + ":MP2SanctuaryFortress";

        const uint OuterRing = 0x0024001d, Elevator = 0x00240203, ElevatorI = 0x002401e9, EchoGate = 0x1c240358, SpinnerDoor = 0x00240006;
        static readonly uint[] Doors = { 0x00240003, 0x00240090, 0x00240095, 0x0024009b, 0x002400f4 };
        static readonly uint[] MissileLocks = { 0x0024004e, 0x00240102 };
        const uint CrateModel = 0x120ae46a;   // Sanctuary's Cliff Crate (Metroid5.pak)
        static readonly uint[] Dropped =
        {
            0x00240017,                                         // Center Sphere
            0x08240111, 0x08240088,                             // the L2 pickup's platform and pickup
            0x08240061, 0x08240069, 0x0824006b, 0x0824006c,     // the morph ball cannon's pieces
            0x1c240329, 0x1c24033f, 0x1c24034b, 0x1c240351,     // the Echo Gate's Echo Locks
            0x002402d1,                                         // HINT 'Spiderball'
            0x00240089, 0x0024008d, 0x00240154, 0x00240153,     // the cannon's and the ring's glass, whole and broken
            0x002402bc,                                         // 'Window behind first puzzle'
        };
        // each elevator: its frozen bottom (Echoes z), its top stop (Echoes z) and its model's footprint middle (Echoes x, y)
        static readonly (uint Id, string Name, float Down, float Top, Vector2 Middle)[] Elevators =
        {
            (Elevator, "Elevator", -11.2f, 3.2f, new Vector2(62.46f, 216.43f)),
            (ElevatorI, "Elevator I", -34.8f, -11.2f, new Vector2(74.46f, 216.43f)),
        };
        static readonly string[] LightFx = { "Glow", "holo" };   // Echoes metres: the platforms are 10 x 10

        const uint LockAncs = 0x9486a701, ShieldModel = 0x6b78fd92;
        const string LockClip = "closed_lock";
        const uint AnimParamsId = 0xe25fb08c, BoxId = 0xf344c0b0, OffsetId = 0x2e686c2a, ModelId = 0xc27ffa8f, DclnId = 0x0fc966dc;
        const uint SolidId = 0x1d8dd846;

        static Mrea.ScriptObject? Obj(List<Mrea.ScriptObject> scripts, uint id) => scripts.FirstOrDefault(o => o.Id == id);

        static Vector3? Vec(Mrea.ScriptObject o, uint prop) =>
            o.Root.Find(prop) is { Data.Length: >= 12 } p ? new Vector3(Be.F32(p.Data, 0), Be.F32(p.Data, 4), Be.F32(p.Data, 8)) : null;

        // ---- the frozen room ----

        static Mrea.Property? Editor(Mrea.ScriptObject o, uint id) => o.Root.Find(Mrea.ScriptObject.EditorPropertiesId)?.Find(id);

        static void SetXf(Mrea.ScriptObject o, int index, float v)
        {
            if (Editor(o, Mrea.ScriptObject.TransformId) is { Data.Length: >= 36 } x) BinaryPrimitives.WriteSingleBigEndian(x.Data.AsSpan(4 * index), v);
        }

        static void Enable(Mrea.ScriptObject o, bool on)
        {
            if (Editor(o, Mrea.ScriptObject.ActiveId) is { Data.Length: >= 1 } a) a.Data[0] = (byte)(on ? 1 : 0);
            if (on) o.Layer = 0;
        }

        public static void Freeze(List<Mrea.ScriptObject> scripts, List<string> notes)
        {
            var done = new List<string>();
            void At(uint id, string what, Action<Mrea.ScriptObject> f)
            {
                if (Obj(scripts, id) is { } o) { f(o); done.Add(what); }
                else notes.Add($"Main Gyro Chamber: {what} ({id:x8}) not in the room");
            }
            // the outer ring on its Lower gyro waypoint (00240014/20 cycle it, 00240270/72 slow it to this)
            At(OuterRing, "outer ring at rest", o => { SetXf(o, 0, 68.46f); SetXf(o, 1, 277.299f); SetXf(o, 2, -12.234f); });
            foreach (var e in Elevators) At(e.Id, $"{e.Name} down", o => SetXf(o, 2, e.Down));
            At(EchoGate, "Echo Gate down", o => { SetXf(o, 0, 73.2f); SetXf(o, 1, 298.9f); SetXf(o, 2, -42.8f); Enable(o, true); });
            At(SpinnerDoor, "spinner door open", o => SetXf(o, 3, 135));
            int dropped = scripts.RemoveAll(o => Array.IndexOf(Dropped, o.Id) >= 0 || o.Type == "BALW");
            notes.Add($"Main Gyro Chamber: frozen ({string.Join(", ", done)}); {dropped} objects dropped (sphere, L2 pickup, cannon pieces, Echo Locks, spider walls, hint, glass)");
        }

        // ---- collision ----

        public static void Seals(Pak pak, List<Mrea.ScriptObject> scripts, Func<float, float, float, Vector3> map,
            Action<Vector3, Vector3, Vector3, Mrea.Surface> solid, List<string> notes)
        {
            int count = 0;
            void Tri(Vector3 a, Vector3 b, Vector3 c, Vector3 inside, Mrea.Surface s)
            {
                Vector3 n = Vector3.Cross(b - a, c - a);
                if (n.LengthSquared < 1e-10f) return;
                if (Vector3.Dot(n, (a + b + c) / 3 - inside) < 0) (b, c) = (c, b);
                solid(a, b, c, s);
                count++;
            }
            Vector3 M(Vector3 e) => map(e.X, e.Y, e.Z);
            void Box(float[] xf, Vector3 lo, Vector3 hi, Mrea.Surface s)
            {
                Vector3 C(int k) => M(ArenaHdWriter.Place(xf, new Vector3((k & 1) != 0 ? hi.X : lo.X, (k & 2) != 0 ? hi.Y : lo.Y, (k & 4) != 0 ? hi.Z : lo.Z)));
                Vector3 mid = M(ArenaHdWriter.Place(xf, (lo + hi) / 2));
                int[][] faces = { new[] { 0, 2, 6, 4 }, new[] { 1, 5, 7, 3 }, new[] { 0, 4, 5, 1 }, new[] { 2, 3, 7, 6 }, new[] { 0, 1, 3, 2 }, new[] { 4, 6, 7, 5 } };
                foreach (int[] f in faces)
                {
                    Tri(C(f[0]), C(f[1]), C(f[2]), mid, s);
                    Tri(C(f[0]), C(f[2]), C(f[3]), mid, s);
                }
            }
            bool OwnBox(uint id, Mrea.Surface s)
            {
                if (Obj(scripts, id) is not { } o || Vec(o, BoxId) is not Vector3 size || size.X * size.Y * size.Z <= 0) return false;
                Vector3 off = Vec(o, OffsetId) ?? Vector3.Zero;
                Box(o.Transform, off - size / 2, off + size / 2, s);
                return true;
            }
            foreach (uint d in Doors.Concat(MissileLocks))
            {
                if (!OwnBox(d, Mrea.Surface.Metal)) notes.Add($"Main Gyro Chamber: {d:x8} has no collision box; left open");
            }
            notes.Add($"Main Gyro Chamber: {count} sealing collision triangles (5 doors, 2 Missile Locks)");
            int before = count;
            var solidOnes = new List<string>();
            foreach (Mrea.ScriptObject o in RoomActors(scripts))
            {
                if (o.Root.Find(DclnId) is not { Data.Length: >= 4 } dp || dp.U32 == uint.MaxValue) continue;
                if (o.Type == "ACTR" && o.Root.Find(SolidId) is not { Data: [not 0, ..] }) continue;
                if (MeshTris(pak, o, dp.U32, map) is { } tris)
                {
                    // in the mesh's own facing (ReadDcln wound), not turned away from its middle: the Outer Ring is a
                    // ring, its middle in the hole, so that turned its inner wall and bevels into the ring and you fell
                    // through its inner edge into it (owner 12-01, replay 20261201-220901 at 0:14)
                    foreach ((Vector3 a, Vector3 b, Vector3 c, _) in tris)
                    {
                        if (Vector3.Cross(b - a, c - a).LengthSquared < 1e-10f) continue;
                        solid(a, b, c, Mrea.Surface.Metal);
                        count++;
                    }
                    solidOnes.Add($"{o.Name} {o.Id:x8}");
                }
                else notes.Add($"Main Gyro Chamber: {o.Name} {o.Id:x8} collision {dp.U32:x8} not read; not solid");
            }
            notes.Add($"Main Gyro Chamber: {count - before} room actor collision triangles ({string.Join(", ", solidOnes)})");
        }

        // a collision mesh (DCLN) at an object's transform as MPH triangles with the mesh's middle (as MiningPlaza.MeshTris)
        static List<(Vector3 A, Vector3 B, Vector3 C, Vector3 Mid)>? MeshTris(Pak pak, Mrea.ScriptObject o, uint mesh, Func<float, float, float, Vector3> map)
        {
            if (!pak.Contains(mesh) || EchoesTurret.ReadDcln(pak.Get(mesh), wound: true) is not (float[] v, int[] t)) return null;
            float[] xf = o.Transform;
            if ((MathF.Abs(xf[6] - 1) > 0.01f || MathF.Abs(xf[7] - 1) > 0.01f || MathF.Abs(xf[8] - 1) > 0.01f)
                && o.Root.Find(ModelId) is { Data.Length: >= 4 } mp && pak.Contains(mp.U32))
            {
                (Vector3 mlo, Vector3 mhi) = Bounds(Cmdl.Load(pak.Get, mp.U32));
                var lo = new Vector3(float.MaxValue);
                var hi = new Vector3(float.MinValue);
                for (int i = 0; i + 2 < v.Length; i += 3)
                {
                    lo = Vector3.ComponentMin(lo, new Vector3(v[i], v[i + 1], v[i + 2]));
                    hi = Vector3.ComponentMax(hi, new Vector3(v[i], v[i + 1], v[i + 2]));
                }
                var sc = new Vector3(xf[6], xf[7], xf[8]);
                if (((hi - lo) - (mhi - mlo) * sc).Length < ((hi - lo) - (mhi - mlo)).Length)
                {
                    xf = (float[])xf.Clone();
                    xf[6] = xf[7] = xf[8] = 1;
                }
            }
            Vector3 P(int i)
            {
                Vector3 e = ArenaHdWriter.Place(xf, new Vector3(v[3 * i], v[3 * i + 1], v[3 * i + 2]));
                return map(e.X, e.Y, e.Z);
            }
            Vector3 mid = Vector3.Zero;
            for (int i = 0; i < v.Length / 3; i++) mid += P(i);
            mid /= Math.Max(1, v.Length / 3);
            var res = new List<(Vector3, Vector3, Vector3, Vector3)>();
            bool mirrored = xf[6] * xf[7] * xf[8] < 0;   // a mirroring scale turns every face over; keep them facing out
            for (int k = 0; k + 2 < t.Length; k += 3) res.Add(mirrored ? (P(t[k]), P(t[k + 2]), P(t[k + 1]), mid) : (P(t[k]), P(t[k + 1]), P(t[k + 2]), mid));
            return res;
        }

        // the room's active default-layer actors and platforms (after Freeze: the frozen ones are among them)
        static IEnumerable<Mrea.ScriptObject> RoomActors(List<Mrea.ScriptObject> scripts) =>
            scripts.Where(o => o.Active && o.Layer == 0 && o.Type is "ACTR" or "PLAT" && Array.IndexOf(MissileLocks, o.Id) < 0);

        static (Vector3 Lo, Vector3 Hi) Bounds(Cmdl g)
        {
            var lo = new Vector3(float.MaxValue);
            var hi = new Vector3(float.MinValue);
            for (int i = 0; i + 2 < g.Positions.Length; i += 3)
            {
                var p = new Vector3(g.Positions[i], g.Positions[i + 1], g.Positions[i + 2]);
                lo = Vector3.ComponentMin(lo, p);
                hi = Vector3.ComponentMax(hi, p);
            }
            return (lo, hi);
        }

        // ---- the look ----

        public static void Looks(Pak pak, List<Mrea.ScriptObject> scripts, Func<float, float, float, Vector3> map,
            ArenaRaycaster ray, IReadOnlyList<Mrea.Light> lights, EchoesArena.Info info, List<ArenaHdWriter.Placed> placed)
        {
            var drawn = new List<string>();
            void Add(string name, ArenaHdWriter.Placed pl, Vector3 middle)
            {
                info.Statics ??= new();
                if (info.Statics.Any(st => st.Name == name)) return;
                int pass = ArenaHdWriter.FirstPlacedPass + (info.Breakables?.Count ?? 0) + info.Statics.Count;
                (float[] amb, List<float[]> lit) = EchoesCrates.Lighting(lights, middle, map, ray);
                info.Statics.Add(new EchoesArena.StaticSpot { Name = name, Pass = pass, Ambient = amb, Lights = lit });
                placed.Add(pl with { Pass = pass });
                drawn.Add(name);
            }
            void Model(Mrea.ScriptObject o, uint model, string name)
            {
                if (!pak.Contains(model)) return;
                (Vector3 lo, Vector3 hi) = Bounds(Cmdl.Load(pak.Get, model));
                Add(name, new ArenaHdWriter.Placed(model, o.Transform, 0), ArenaHdWriter.Place(o.Transform, (lo + hi) / 2));
            }
            void Posed(Mrea.ScriptObject o, uint ancsId, int character, Func<Ancs.AnimSet, Ancs.MetaAnim?> clip, string name)
            {
                if (!pak.Contains(ancsId)) return;
                Ancs ancs = Ancs.Parse(pak.Get(ancsId));
                if (character >= ancs.Characters.Count || ancs.Set == null || clip(ancs.Set) is not { } meta) return;
                Ancs.Character ch = ancs.Characters[character];
                uint animId = meta.Kind == "Play" || meta.Children.Count == 0 ? meta.AnimId : Ancs.Prims(meta).FirstOrDefault()?.AnimId ?? uint.MaxValue;
                if (!pak.Contains(animId) || !pak.Contains(ch.Cinf) || !pak.Contains(ch.Cmdl)) return;
                Cinf sk = Cinf.Load(pak.Get(ch.Cinf));
                Anim anim = Anim.Load(pak.Get(animId), echoes: true);
                var pose = new Dictionary<uint, Matrix4>();
                foreach ((uint bone, (double[] q, double[] p)) in EchoesTurret.Pose(sk, anim, 0))
                {
                    Cinf.Bone b = sk.Bones[bone];
                    pose[bone] = Matrix4.CreateTranslation(-(float)b.X, -(float)b.Y, -(float)b.Z)
                        * Matrix4.CreateFromQuaternion(new Quaternion((float)q[0], (float)q[1], (float)q[2], (float)q[3]))
                        * Matrix4.CreateTranslation((float)p[0], (float)p[1], (float)p[2]);
                }
                (Vector3 lo, Vector3 hi) = Bounds(Cmdl.Load(pak.Get, ch.Cmdl));
                Add(name, new ArenaHdWriter.Placed(ch.Cmdl, o.Transform, 0) { Skin = ch.Cskr, Pose = pose }, ArenaHdWriter.Place(o.Transform, (lo + hi) / 2));
            }
            void Door(Mrea.ScriptObject o)
            {
                if (o.Root.Find(AnimParamsId) is not { Data.Length: >= 12 } ap) return;
                int clip = (int)Be.U32(ap.Data, 8);
                Posed(o, Be.U32(ap.Data, 0), (int)Be.U32(ap.Data, 4), s => clip < s.Anims.Count ? s.Anims[clip].Anim : null, $"{o.Name} door {o.Id:x8}");
            }
            foreach (uint d in Doors)
            {
                if (Obj(scripts, d) is not { } o) continue;
                Door(o);
                Posed(o, LockAncs, 0, s => s.Anims.FirstOrDefault(a => a.Name == LockClip).Anim, $"Door Lock {o.Id:x8}");
                Model(o, ShieldModel, $"Door Shield {o.Id:x8}");
            }
            foreach (uint id in MissileLocks)
            {
                if (Obj(scripts, id) is { } o && o.Root.Find(ModelId) is { Data.Length: >= 4 } mp && mp.U32 != uint.MaxValue) Model(o, mp.U32, $"{o.Name} {o.Id:x8}");
            }
            info.Notes.Add($"Main Gyro Chamber: {drawn.Count} sealing models drawn: {string.Join(", ", drawn)}");
            drawn.Clear();
            foreach (Mrea.ScriptObject o in RoomActors(scripts))
            {
                if (LightFx.Any(n => o.Name.Contains(n, StringComparison.OrdinalIgnoreCase))) continue;   // (light effects, as AddStatics)
                string name = $"{o.Name} {o.Id:x8}";
                if (o.Root.Find(AnimParamsId) is { Data.Length: >= 12 } ap && Be.U32(ap.Data, 0) is uint ancs && ancs != uint.MaxValue && pak.Contains(ancs))
                {
                    int clip = (int)Be.U32(ap.Data, 8);
                    Posed(o, ancs, (int)Be.U32(ap.Data, 4), s => clip < s.Anims.Count ? s.Anims[clip].Anim : null, name);
                }
                else if (o.Root.Find(ModelId) is { Data.Length: >= 4 } mp && mp.U32 != uint.MaxValue) Model(o, mp.U32, name);
            }
            info.Notes.Add($"Main Gyro Chamber: {drawn.Count} room actor models drawn: {string.Join(", ", drawn)}");
        }

        // ---- the dev placer's crate ----

        // Sanctuary's Cliff Crate as a placer prop (owner 2026-12-01, PlacedProps): its model in a pass of its own at its
        // own size, foot at the origin; its box; Echoes' lighting on an 8-unit grid over the room (the sample nearest a placed
        // crate lights it)
        public static void Props(Pak pak, Func<float, float, float, Vector3> map, ArenaRaycaster ray, IReadOnlyList<Mrea.Light> lights,
            EchoesArena.Info info, List<ArenaHdWriter.Placed> placed)
        {
            if (!pak.Contains(CrateModel))
            {
                info.Notes.Add($"Main Gyro Chamber: the Cliff Crate {CrateModel:x8} is not in the pak: no placer crate");
                return;
            }
            (Vector3 lo, Vector3 hi) = Bounds(Cmdl.Load(pak.Get, CrateModel));
            var foot = new Vector3((lo.X + hi.X) / 2, (lo.Y + hi.Y) / 2, lo.Z);
            int pass = placed.Count == 0 ? ArenaHdWriter.FirstPlacedPass : Math.Max(ArenaHdWriter.FirstPlacedPass, placed.Max(p => p.Pass) + 1);
            placed.Add(new ArenaHdWriter.Placed(CrateModel, new[] { -foot.X, -foot.Y, -foot.Z, 0, 0, 0, 1f, 1, 1 }, pass));
            var mlo = new Vector3(float.MaxValue);
            var mhi = new Vector3(float.MinValue);
            for (int i = 0; i < 8; i++)
            {
                Vector3 e = new Vector3((i & 1) != 0 ? hi.X : lo.X, (i & 2) != 0 ? hi.Y : lo.Y, (i & 4) != 0 ? hi.Z : lo.Z) - foot;
                Vector3 m = map(e.X, e.Y, e.Z);
                mlo = Vector3.ComponentMin(mlo, m);
                mhi = Vector3.ComponentMax(mhi, m);
            }
            var prop = new PlacedProps.PropModel { Name = PlacedProps.CliffCrate, Pass = pass, Min = new[] { mlo.X, mlo.Y, mlo.Z }, Max = new[] { mhi.X, mhi.Y, mhi.Z } };
            // the grid: MPH units over the room's box, each point back to Echoes metres for EchoesCrates.Lighting
            const float Step = 8f;
            Vector3 one = map(1, 1, 1);
            float scale = MathF.Abs(one.X);
            Vector3 rmin = new(info.Min[0], info.Min[1], info.Min[2]), rmax = new(info.Max[0], info.Max[1], info.Max[2]);
            static float R(float v) => MathF.Round(v, 3);
            for (float x = rmin.X + Step / 2; x < rmax.X; x += Step)
                for (float y = rmin.Y + Step / 2; y < rmax.Y; y += Step)
                    for (float z = rmin.Z + Step / 2; z < rmax.Z; z += Step)
                    {
                        var echoes = new Vector3(x, -z, y) / scale;
                        (float[] amb, List<float[]> lit) = EchoesCrates.Lighting(lights, echoes, map, ray);
                        var sample = new List<float> { R(x), R(y), R(z), R(amb[0]), R(amb[1]), R(amb[2]) };
                        foreach (float[] l in lit) sample.AddRange(l.Select(R));
                        prop.Light.Add(sample.ToArray());
                    }
            info.Props ??= new();
            info.Props.Add(prop);
            info.Notes.Add($"Main Gyro Chamber: placer prop {PlacedProps.CliffCrate} {CrateModel:x8} in pass {pass}, box "
                + $"{mhi.X - mlo.X:0.00} x {mhi.Y - mlo.Y:0.00} x {mhi.Z - mlo.Z:0.00} units, {prop.Light.Count} lighting samples");
        }

        // ---- spawns ----

        // eight stand-in spawns (the owner places the real ones with the placer): the room's SPWNs, each door's room side,
        // then rings round the chamber's middle
        public static List<(Vector3 Pos, Vector3 Facing)> StandInSpawns(List<Mrea.ScriptObject> scripts, Func<float, float, float, Vector3> map,
            ArenaRaycaster ray)
        {
            var res = new List<(Vector3, Vector3)>();
            void Try(Vector3 p, Vector3 facing)
            {
                if (res.Count >= 8 || ray.FloorBelow(p + Vector3.UnitY * 0.3f, 6f) is not Vector3 f) return;
                if (res.Any(r => (r.Item1 - f).LengthSquared < 4)) return;
                if (ray.Cast(f + Vector3.UnitY * 0.1f, f + Vector3.UnitY * 1.9f) != null) return;
                res.Add((f, facing));
            }
            foreach (Mrea.ScriptObject o in scripts.Where(o => o.Type == "SPWN" && o.Active))
            {
                float[] x = o.Transform;
                float yaw = MathHelper.DegreesToRadians(x[5]);
                Try(map(x[0], x[1], x[2]), map(-MathF.Sin(yaw), MathF.Cos(yaw), 0).Normalized());
            }
            foreach (float step in new[] { 4f, 9f })
            {
                foreach (uint d in Doors)
                {
                    if (Obj(scripts, d) is not { } o) continue;
                    Vector3 a = ArenaHdWriter.Place(o.Transform, new Vector3(-step, 0, 1)), b = ArenaHdWriter.Place(o.Transform, new Vector3(-step - 1, 0, 1));
                    Vector3 pa = map(a.X, a.Y, a.Z), pb = map(b.X, b.Y, b.Z);
                    Vector3 facing = pb - pa;
                    facing.Y = 0;
                    Try(pa, facing.LengthSquared > 0 ? facing.Normalized() : Vector3.UnitZ);
                }
            }
            Vector3 middle = map(68.5f, 277.3f, -11.2f);
            foreach (float r in new[] { 14f, 20f, 26f })
            {
                for (int k = 0; k < 8; k++)
                {
                    float a = k * MathF.PI / 4;
                    Vector3 p = map(68.5f + r * MathF.Cos(a), 277.3f + r * MathF.Sin(a), -11.2f + 1);
                    Vector3 facing = middle - p;
                    facing.Y = 0;
                    Try(p, facing.LengthSquared > 0 ? facing.Normalized() : Vector3.UnitZ);
                }
            }
            return res;
        }

        // ---- the window ----

        // the Window behind first puzzle (002402bc, dropped) has a curved shell ~1 m thick in the area's own collision
        // (faces at Echoes y 304.3-307.1, open room north of it): its triangles go too, so the hole can be jumped through
        static readonly Vector3 WindowLo = new(54.5f, 303.3f, -11.2f), WindowHi = new(82.5f, 307.6f, -1.2f);

        public static bool WindowHole(Mrea.Collision col, int t, Mrea.Surface surface, List<string> notes)
        {
            Vector3 mid = Vector3.Zero;
            for (int k = 0; k < 3; k++)
            {
                int i = col.Triangles[3 * t + k];
                mid += new Vector3(col.Vertices[3 * i], col.Vertices[3 * i + 1], col.Vertices[3 * i + 2]) / 3;
            }
            if (mid.X < WindowLo.X || mid.Y < WindowLo.Y || mid.Z < WindowLo.Z
                || mid.X > WindowHi.X || mid.Y > WindowHi.Y || mid.Z > WindowHi.Z) return false;
            string key = $"Main Gyro Chamber: window hole, {surface} triangles dropped: ";
            int j = notes.FindIndex(n => n.StartsWith(key));
            if (j < 0) notes.Add(key + "1");
            else notes[j] = key + (int.Parse(notes[j][key.Length..]) + 1);
            return true;
        }

        // ---- the two shot-out windows (owner 12-01, replay 20261201-220901 at 0:11/0:12) ----

        // "i want both of those glass windows gone so you can jump through": the two curved glass panes between the outer
        // ring and the cannon room (the area's own geometry, not actors). Each is drawn as one additive glass material
        // (texture 633f482b, ~5.8 x 3.3 units) and is solid as a pane ~0.5 m thick in the area's collision (two faces,
        // 8 triangles each: c594-609 and c610-625). A pane triangle: in a window's box, each corner within PaneNear of
        // the drawn glass and facing as it does; the opening's rim (sill floor, lintel, jambs) crosses the glass and stays
        static readonly (Vector3 Lo, Vector3 Hi)[] PaneBoxes =
        {
            (new(46.7f, 247.2f, -11.4f), new(64.3f, 256.8f, -1.0f)),   // MPH x 28-38
            (new(72.6f, 247.2f, -11.4f), new(90.2f, 256.8f, -1.0f)),   // MPH x 43-53
        };
        const uint PaneTexture = 0x633f482b;
        const float PaneNear = 0.5f, PaneFacing = 0.9f;
        // the pane that is back in Capture only (owner 2026-12-04: "on main gyro for capture only, can we restore the
        // glass panel window on the left": PaneBoxes' second, MPH x 43-53): out of the arena's collision and look like
        // the other, kept apart for ModeGlass
        const int CapturePane = 1;
        static readonly string[] CapturePaneModes = { nameof(GameMode.Capture) };

        public sealed class Panes
        {
            internal readonly List<(Vector3 A, Vector3 B, Vector3 C, Vector3 N)> Glass = new();
            int _collision, _render, _kept;
            // the Capture pane's collision triangles (MPH units, 9 floats each) and their terrain
            readonly List<float> _keptTris = new();
            MphRead.Terrain _keptTerrain = MphRead.Terrain.Metal;

            static int BoxOf(Vector3 p) => Array.FindIndex(PaneBoxes, b => p.X >= b.Lo.X && p.Y >= b.Lo.Y && p.Z >= b.Lo.Z && p.X <= b.Hi.X && p.Y <= b.Hi.Y && p.Z <= b.Hi.Z);
            static bool InBox(Vector3 p) => BoxOf(p) >= 0;

            static bool IsGlass(Cmdl g, int t, Func<int, Vector3> corner)
            {
                Cmdl.Material m = g.Materials[g.TriangleMaterial[t]];
                return m.BlendSrc == 1 && m.BlendDst == 1 && m.TexIds.Contains(PaneTexture) && InBox((corner(0) + corner(1) + corner(2)) / 3);
            }

            internal static Panes Find(Cmdl geo)
            {
                var res = new Panes();
                for (int t = 0; t < geo.TriangleCount; t++)
                {
                    Vector3 P(int k) { int i = geo.Triangles[3 * t + k].P; return new Vector3(geo.Positions[3 * i], geo.Positions[3 * i + 1], geo.Positions[3 * i + 2]); }
                    if (!IsGlass(geo, t, P)) continue;
                    Vector3 n = Vector3.Cross(P(1) - P(0), P(2) - P(0));
                    if (n.LengthSquared > 1e-10f) res.Glass.Add((P(0), P(1), P(2), n.Normalized()));
                }
                return res;
            }

            // the area's collision triangle t (Echoes coords) is one of the panes
            public bool DropCollision(Mrea.Collision col, int t, List<string> notes)
            {
                if (Glass.Count == 0) return false;
                Vector3 E(int k) { int i = col.Triangles[3 * t + k]; return new Vector3(col.Vertices[3 * i], col.Vertices[3 * i + 1], col.Vertices[3 * i + 2]); }
                Vector3 a = E(0), b = E(1), c = E(2);
                if (!InBox((a + b + c) / 3)) return false;
                Vector3 n = Vector3.Cross(b - a, c - a);
                if (n.LengthSquared < 1e-10f) return false;
                n.Normalize();
                foreach (Vector3 p in new[] { a, b, c })
                {
                    float best = float.MaxValue;
                    Vector3 bestN = Vector3.Zero;
                    foreach (var q in Glass)
                    {
                        float d = (p - Closest(p, q.A, q.B, q.C)).Length;
                        if (d < best) { best = d; bestN = q.N; }
                    }
                    if (best > PaneNear || MathF.Abs(Vector3.Dot(n, bestN)) < PaneFacing) return false;
                }
                _collision++;
                string key = "Main Gyro Chamber: shot-out windows, pane collision triangles dropped: ";
                int j = notes.FindIndex(x => x.StartsWith(key));
                if (j < 0) notes.Add(key + _collision);
                else notes[j] = key + _collision;
                return true;
            }

            // ArenaHdWriter.Write's dropArea: the panes' glass left out of the look
            public bool DropRender(Cmdl g, int t)
            {
                Vector3 P(int k) { int i = g.Triangles[3 * t + k].P; return new Vector3(g.Positions[3 * i], g.Positions[3 * i + 1], g.Positions[3 * i + 2]); }
                if (!IsGlass(g, t, P)) return false;
                _render++;
                return true;
            }

            // a pane collision triangle DropCollision took (t, in the room as a, b, c): the Capture pane's are kept apart
            public void Keep(Mrea.Collision col, int t, Vector3 a, Vector3 b, Vector3 c, MphRead.Terrain terrain)
            {
                Vector3 mid = Vector3.Zero;
                for (int k = 0; k < 3; k++)
                {
                    int i = col.Triangles[3 * t + k];
                    mid += new Vector3(col.Vertices[3 * i], col.Vertices[3 * i + 1], col.Vertices[3 * i + 2]) / 3;
                }
                if (BoxOf(mid) != CapturePane) return;
                _keptTris.AddRange(new[] { a.X, a.Y, a.Z, b.X, b.Y, b.Z, c.X, c.Y, c.Z });
                _keptTerrain = terrain;
            }

            // ArenaHdWriter.Write's areaPass: the Capture pane's glass, drawn in a pass of its own
            public bool KeepRender(Cmdl g, int t)
            {
                Vector3 P(int k) { int i = g.Triangles[3 * t + k].P; return new Vector3(g.Positions[3 * i], g.Positions[3 * i + 1], g.Positions[3 * i + 2]); }
                if (!IsGlass(g, t, P) || BoxOf((P(0) + P(1) + P(2)) / 3) != CapturePane) return false;
                _kept++;
                return true;
            }

            // the Capture pane for ModeGlass, drawn in pass (null: its triangles weren't found)
            public ModeGlass.Pane? CapturePaneIn(int pass) => _keptTris.Count == 0 ? null : new ModeGlass.Pane
            {
                Name = "window, MPH x 43-53", Modes = CapturePaneModes, Pass = pass, Tris = _keptTris.Select(v => MathF.Round(v, 4)).ToArray(),
                Terrain = _keptTerrain.ToString(),
            };

            public string Note => $"Main Gyro Chamber: shot-out windows: {Glass.Count} glass triangles found, {_collision} pane collision triangles dropped, {_render} glass triangles left out of the look"
                + $"; kept for Capture only (mode_glass.json): {_keptTris.Count / 9} collision triangles, {_kept} glass triangles in their own pass";

            // the nearest point of a triangle to p (Ericson, Real-Time Collision Detection 5.1.5)
            static Vector3 Closest(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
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
        }
    }
}
