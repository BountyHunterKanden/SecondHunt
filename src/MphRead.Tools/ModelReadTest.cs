using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using MphRead.Formats;
using MphRecomp.Render;
using OpenTK.Mathematics;

namespace MphRead
{
    // -modelread out=<file> [set=models|rooms|menus|effects|entities|anims|standins]: a hash of everything the game's file readers
    // make of the ROM's files (each model's, room's, effect's and entity file's every field, plus its decoded textures and
    // meshes; anims: every model's nodes and matrix stack on every frame of its animations), one line each, to compare two
    // builds of the readers with a plain diff. time=1: no hashes, how long each set takes
    internal static class ModelReadTest
    {
        public static void Run(string[] args)
        {
            if (!ToolPaths.UseDesktopExtraction()) return;
            string outPath = args.FirstOrDefault(a => a.StartsWith("out="))?[4..] ?? "";
            string set = args.FirstOrDefault(a => a.StartsWith("set="))?[4..] ?? "";
            bool time = args.Contains("time=1");
            var lines = new List<string>();
            void Do(string kind, IEnumerable<(string Name, Func<object?> Read)> items)
            {
                if (set != "" && set != kind) return;
                var sw = new Stopwatch();
                int n = 0;
                long bytes = 0;
                foreach ((string name, Func<object?> read) in items)
                {
                    object? result;
                    long b = GC.GetAllocatedBytesForCurrentThread();
                    sw.Start();
                    try { result = read(); }
                    catch (Exception ex) { result = "threw " + ex.GetType().Name; }
                    sw.Stop();
                    bytes += GC.GetAllocatedBytesForCurrentThread() - b;
                    n++;
                    if (!time) lines.Add($"{kind} {name} {Hash(result):x16}");
                }
                Console.WriteLine($"{kind}: {n} read in {sw.Elapsed.TotalMilliseconds:0} ms, {bytes / 1048576.0:0.0} MB of garbage and data");
            }
            object WithDecoded(Model m, bool room)
            {
                var pixels = new List<object?>();
                foreach (Material material in m.Materials)
                {
                    if (material.TextureId == -1) continue;
                    for (int r = 0; r < m.Recolors.Count; r++)
                    {
                        try { pixels.Add(m.GetPixels(material.TextureId, material.PaletteId, r)); }
                        catch (Exception ex) { pixels.Add("threw " + ex.GetType().Name); }
                    }
                }
                foreach (Mesh mesh in m.Meshes)
                {
                    try { pixels.Add(DsDisplayList.Decode(m, mesh, room)); }
                    catch (Exception ex) { pixels.Add("threw " + ex.GetType().Name); }
                }
                return new object[] { m, pixels };
            }
            Read.ClearCache();
            Do("models", Metadata.ModelMetadata.Keys.Order(StringComparer.Ordinal).Select(k => (k,
                (Func<object?>)(() => WithDecoded(Read.GetModelInstance(k, noCache: true).Model, false)))));
            Do("models", Metadata.FirstHuntModels.Keys.Order(StringComparer.Ordinal).Select(k => ("fh/" + k,
                (Func<object?>)(() => WithDecoded(Read.GetModelInstance(k, firstHunt: true, noCache: true).Model, false)))));
            Do("menus", new[] { MetaDir.Hud, MetaDir.Stage, MetaDir.MainMenu, MetaDir.Logo }.SelectMany(dir => (dir switch
            {
                MetaDir.Hud => Metadata.HudModels, MetaDir.Stage => Metadata.TouchToStartModels, MetaDir.MainMenu => Metadata.FrontendModels,
                _ => Metadata.LogoModels
            }).Keys.Order(StringComparer.Ordinal).Select(k => (dir + "/" + k,
                (Func<object?>)(() => WithDecoded(Read.GetModelInstance(k, dir: dir, noCache: true).Model, false))))));
            Do("rooms", Metadata.RoomList.Select(r => (r.Name, (Func<object?>)(() => WithDecoded(Read.ReadRoomModelUncached(r), true)))));
            Do("effects", Enumerable.Range(1, Metadata.Effects.Count - 1).Select(i => ("effect " + i,
                (Func<object?>)(() => Read.LoadEffect(i, persistent: true)))));
            Do("entities", Metadata.RoomList.Where(r => r.EntityPath != null).Select(r => (r.Name,
                (Func<object?>)(() => Read.GetEntities(r.EntityPath!, -1, r.FirstHunt)))));
            if (set == "standins")
            {
                // the models the app builds itself, in every look-alike colour, and the fitted ice of some bodies; again=N:
                // each built that many times over
                int again = int.Parse(args.FirstOrDefault(a => a.StartsWith("again="))?[6..] ?? "1");
                MphRecomp.Multiplayer.LookAlikes.Register();
                string[] own = MphRecomp.Multiplayer.DarkSamusStandin.ModelNames.Concat(new[] { "Weavel_lod0", "Samus_lod0", "SamusGun" }).ToArray();
                string[] iced = { "DarkSamusStandin_lod0", "Kanden_lod0", "Trace_lod0", "Sylux_lod0", "Nox_lod0", "Spire_lod0", "Weavel_lod0" };
                for (int i = 0; i < again; i++)
                {
                    if (i > 0) lines.Clear();
                    Read.ClearCache();
                    Do("standins", own.Concat(iced.Select(b => FittedIce.NameFor(b, false))).Concat(iced.Select(b => FittedIce.NameFor(b, true)))
                        .Select(k => (k, (Func<object?>)(() => WithDecoded(Read.GetModelInstance(k).Model, false)))));
                }
            }
            if (set == "anims")
            {
                var sw = new Stopwatch();
                Model? Get(string k, bool fh)
                {
                    try { return Read.GetModelInstance(k, firstHunt: fh, noCache: true).Model; }
                    catch (Exception) { return null; } // (not on this ROM)
                }
                foreach (Model m in Metadata.ModelMetadata.Keys.Order(StringComparer.Ordinal).Select(k => Get(k, false))
                    .Concat(Metadata.FirstHuntModels.Keys.Order(StringComparer.Ordinal).Select(k => Get(k, true))).OfType<Model>())
                {
                    _hash = 14695981039346656037;
                    try { Poses(m, time ? sw : null); }
                    catch (Exception ex) { DetMathF.HostDeterministic = false; lines.Add($"{m.Name} threw"); if (time) Console.WriteLine(m.Name + " " + ex.GetType().Name); }
                    lines.Add($"{m.Name} {m.AnimationGroups.Node.Count} {_hash:x16}");
                }
                if (time) Console.WriteLine($"{_poses} poses in {sw.Elapsed.TotalMilliseconds:0} ms, {sw.Elapsed.TotalMicroseconds / _poses:0.00} us each");
            }
            if (outPath != "") File.WriteAllLines(outPath, lines);
        }

        private static string Plain(FieldInfo f) => f.Name.TrimStart('_', '<').Split('>')[0].ToLowerInvariant();

        // every node animation of a model, on every frame, both ways the game walks them, with the platform's sines and
        // DetMath's: the nodes' matrices and the matrix stack
        private static object? Poses(Model m, Stopwatch? only)
        {
            var parent = new Matrix4(0.6f, 0.1f, -0.7f, 0, -0.2f, 0.95f, 0.03f, 0, 0.71f, 0.2f, 0.65f, 0, 12.5f, -3.25f, 40.125f, 1);
            var results = new List<float[]>();
            foreach (bool det in new[] { false, true })
            {
                DetMathF.HostDeterministic = det;
                for (int g = -1; g < m.AnimationGroups.Node.Count; g++)
                {
                    NodeAnimationGroup? group = g < 0 ? null : m.AnimationGroups.Node[g];
                    var info = new AnimationInfo();
                    info.Node.Group = group;
                    for (int f = 0; f < Math.Max(1, group?.FrameCount ?? 1); f++)
                    {
                        info.Frame[0] = f;
                        for (int way = 0; way < 4; way++)
                        {
                            only?.Start();
                            m.ComputeNodeMatrices(0);
                            if (way < 2) m.AnimateNodes(0, way == 0, parent, m.Scale, info);
                            else m.AnimateNodes2(0, way == 2, parent, m.Scale, info);
                            m.UpdateMatrixStack();
                            only?.Stop();
                            if (only != null) { _poses++; continue; }
                            foreach (Node n in m.Nodes) { Matrix4 a = n.Animation, t = n.Transform; Mix(a); Mix(t); }
                            foreach (float v in m.MatrixStackValues) Mix(BitConverter.SingleToUInt32Bits(v));
                        }
                    }
                }
            }
            DetMathF.HostDeterministic = false;
            return null;
        }

        private static long _poses;

        private static void Mix(Matrix4 m)
        {
            for (int r = 0; r < 4; r++) for (int c = 0; c < 4; c++) Mix(BitConverter.SingleToUInt32Bits(m[r, c]));
        }

        private static ulong _hash;
        private static Dictionary<object, int> _seen = null!;
        private static readonly Dictionary<Type, FieldInfo[]> _fields = new();

        private static ulong Hash(object? value)
        {
            _hash = 14695981039346656037;
            _seen = new Dictionary<object, int>(ReferenceEqualityComparer.Instance);
            Add(value);
            return _hash;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static void Mix(ulong v)
        {
            _hash = (_hash ^ v) * 1099511628211;
            _hash ^= _hash >> 29;
        }

        private static void MixBytes<T>(ReadOnlySpan<T> values) where T : struct
        {
            Mix((ulong)values.Length);
            foreach (byte b in MemoryMarshal.AsBytes(values)) Mix(b);
        }

        private static void Add(object? value)
        {
            switch (value)
            {
            case null: Mix(0x9E37); return;
            case string s: MixBytes(s.AsSpan()); return;
            case float f: Mix(BitConverter.SingleToUInt32Bits(f)); return;
            case double d: Mix((ulong)BitConverter.DoubleToInt64Bits(d)); return;
            case bool or byte or sbyte or short or ushort or int or uint or long or char:
                Mix((ulong)value.GetHashCode()); return;
            case ulong u: Mix(u); return;
            case Enum e: Mix((ulong)Convert.ToInt64(e)); return;
            case Delegate or Type: return;
            case RenderInstruction ins:
                Mix((ulong)ins.Code);
                Mix((ulong)ins.Arguments.Count);
                for (int i = 0; i < ins.Arguments.Count; i++) Mix(ins.Arguments[i]);
                return;
            case IReadOnlyList<TextureData> t:
                Mix((ulong)t.Count);
                foreach (TextureData p in t) Mix(p.Data | (ulong)p.Alpha << 32);
                return;
            case IReadOnlyList<ColorRgba> c:
                Mix((ulong)c.Count);
                foreach (ColorRgba p in c) Mix(p.ToUint());
                return;
            case IReadOnlyList<float> fs: MixBytes<float>(fs.ToArray()); return;
            }
            Type type = value.GetType();
            if (!type.IsValueType)
            {
                if (_seen.TryGetValue(value, out int id)) { Mix((ulong)id); return; }
                _seen.Add(value, _seen.Count);
            }
            if (value is IDictionary map)
            {
                var pairs = new List<(string Key, object? Value)>();
                foreach (DictionaryEntry e in map) pairs.Add((e.Key.ToString() ?? "", e.Value));
                Mix((ulong)pairs.Count);
                foreach ((string key, object? v) in pairs.OrderBy(p => p.Key, StringComparer.Ordinal)) { Add(key); Add(v); }
                return;
            }
            if (value is IEnumerable list)
            {
                ulong n = 0;
                foreach (object? item in list) { Add(item); n++; }
                Mix(n);
                return;
            }
            if (!_fields.TryGetValue(type, out FieldInfo[]? fields))
            {
                var all = new List<FieldInfo>();
                for (Type? t = type; t != null && t != typeof(object); t = t.BaseType)
                    all.AddRange(t.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly));
                _fields[type] = fields = all.Where(f => !(typeof(Model).IsAssignableFrom(type) && Plain(f) is "id" or "nodes" or "rawmeshes" or "rawmaterials" or "nodekey")
                        && !(type == typeof(Node) && (Plain(f).StartsWith("rest") || Plain(f) == "transformversion"))
                        && !(type == typeof(NodeAnimationGroup) && Plain(f) is "table" or "maps"))
                    .OrderBy(Plain, StringComparer.Ordinal).ToArray();
            }
            foreach (FieldInfo f in fields) Add(f.GetValue(value));
        }
    }
}
