using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using MphRecomp.Arenas;
using MphRecomp.Config;
using MphRecomp.Mods;

namespace MphRead
{
    // -startjsontest [data folder]: the build-time JSON readers (StartJson) read every shipped placement, every arena.json and
    // every mod.json there exactly as the library's own do, fail on the same bad files, and know every type the files can hold
    internal static class StartJsonTest
    {
        static int _checked, _failed;

        public static void Run(string[] args)
        {
            Assembly asm = typeof(PlacedPickups).Assembly;
            foreach (string res in asm.GetManifestResourceNames().Where(n => n.StartsWith("placements/") && n.EndsWith(".json")))
            {
                using var rd = new StreamReader(asm.GetManifestResourceStream(res)!);
                Same(res, rd.ReadToEnd(), StartJson.Default.Placement);
            }
            int shipped = _checked;
            if (args.Length > 1)
            {
                foreach (string f in Directory.EnumerateFiles(args[1], "arena.json", SearchOption.AllDirectories)) Same(f, File.ReadAllText(f), StartJson.Default.ArenaInfo);
                foreach (string f in Directory.EnumerateFiles(args[1], "mod.json", SearchOption.AllDirectories)) Same(f, File.ReadAllText(f), StartJson.Default.ModManifest);
            }
            int files = _checked;
            foreach (string bad in new[] { "", "null", "[]", "{", "{}", "{\"id\":3}", "{\"Id\":3}", "{\"Scale\":\"1\"}", "{\"RoomId\":1.5}", "{\"scale\":2}", "{\"Scale\":2,}", "{\"Scale\":2}//x" })
            {
                Same("bad " + bad, bad, StartJson.Default.Placement);
                Same("bad " + bad, bad, StartJson.Default.ArenaInfo);
                Same("bad " + bad, bad, StartJson.Default.ModManifest);
            }
            Full(StartJson.Default.Placement);
            Full(StartJson.Default.ArenaInfo);
            Full(StartJson.Default.ModManifest);
            Types(typeof(EchoesArena.Info), new());
            Types(typeof(PickupPlacement.FileData), new());
            Types(typeof(ModManifest), new());
            Console.WriteLine($"start json: {shipped} shipped placements, {files - shipped} files, {_checked - files} made texts and types, {_failed} failed");
            if (_failed > 0 || shipped == 0) Environment.ExitCode = 1;
        }

        static void Same<T>(string name, string text, JsonTypeInfo<T> made)
        {
            _checked++;
            string Read(Func<T?> read)
            {
                try { return JsonSerializer.Serialize(read()); } catch (JsonException ex) { return "JsonException " + ex.Message; }
            }
            string a = Read(() => JsonSerializer.Deserialize<T>(text)), b = Read(() => JsonSerializer.Deserialize(text, made));
            if (a == b) return;
            _failed++;
            Console.WriteLine($"FAIL {name}: {a[..Math.Min(200, a.Length)]} / {b[..Math.Min(200, b.Length)]}");
        }

        // a file with every field of its type set, then the same one with a comment, a comma too many and each value of a wrong type
        static void Full<T>(JsonTypeInfo<T> made)
        {
            string text = JsonSerializer.Serialize((T)Filled(typeof(T))!);
            string name = "full " + typeof(T).Name;
            Same(name, text, made);
            if (JsonSerializer.Serialize(JsonSerializer.Deserialize(text, made)) != text) { _failed++; Console.WriteLine($"FAIL {name}: not read back whole"); }
            Same(name + " + comment", "/* x */ " + text, made);
            Same(name + " + comma", text[..^1] + ",}", made);
            Same(name + " + field", text[..^1] + ",\"NotAField\":{\"x\":[1,2]}}", made);
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text, @"(?<="":)(true|false|-?[\d.]+|""[^""]*"")"))
            {
                foreach (string v in new[] { "null", "\"y\"", "2.5", "[]", "true" }) Same($"{name} {v} at {m.Index}", text[..m.Index] + v + text[(m.Index + m.Length)..], made);
            }
        }

        static object? Filled(Type t)
        {
            t = Nullable.GetUnderlyingType(t) ?? t;
            if (t == typeof(string)) return "x";
            if (t == typeof(bool)) return true;
            if (t.IsEnum) return Enum.GetValues(t).GetValue(Enum.GetValues(t).Length - 1);
            if (t.IsPrimitive) return Convert.ChangeType(3, t);
            if (t.IsArray)
            {
                Array made = Array.CreateInstance(t.GetElementType()!, 2);
                for (int i = 0; i < 2; i++) made.SetValue(Filled(t.GetElementType()!), i);
                return made;
            }
            object o = Activator.CreateInstance(t, nonPublic: true)!;
            if (o is System.Collections.IDictionary d) { d.Add(Filled(t.GetGenericArguments()[0])!, Filled(t.GetGenericArguments()[1])); return o; }
            if (o is System.Collections.IList l) { for (int i = 0; i < 2; i++) l.Add(Filled(t.GetGenericArguments()[0])); return o; }
            foreach (JsonPropertyInfo p in JsonSerializerOptions.Default.GetTypeInfo(t).Properties.Where(p => p.Set != null)) p.Set!(o, Filled(p.PropertyType));
            return o;
        }

        // every type a file's properties can hold has a reader, and each has the same properties
        static void Types(Type type, System.Collections.Generic.HashSet<Type> seen)
        {
            if (!seen.Add(type)) return;
            _checked++;
            JsonTypeInfo? made = StartJson.Default.GetTypeInfo(type);
            JsonTypeInfo own = JsonSerializerOptions.Default.GetTypeInfo(type);
            string Names(JsonTypeInfo i) => string.Join(",", i.Properties.Where(p => p.Set != null).Select(p => p.Name + ":" + p.PropertyType.Name).OrderBy(n => n, StringComparer.Ordinal));
            if (made == null || made.Kind != own.Kind || Names(made) != Names(own))
            {
                _failed++;
                Console.WriteLine($"FAIL {type}: {(made == null ? "no reader" : Names(made))} / {Names(own)}");
                return;
            }
            foreach (JsonPropertyInfo p in own.Properties.Where(p => p.Set != null)) Types(p.PropertyType, seen);
            foreach (Type t in type.IsArray ? new[] { type.GetElementType()! } : type.IsGenericType ? type.GetGenericArguments() : Type.EmptyTypes) Types(t, seen);
        }
    }
}
