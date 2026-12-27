using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace MphRead
{
    // -logareastest: every log area the code writes has its tags in LogFormat.AreaTags (docs/LOGS.md "Area tags"), so every
    // line in a log can be found by topic. An area missing there writes its lines with no tags: that slipped through twice
    // (MPHGyro/MPHMenu/MPHIce 11-21, MPHKeptCheck/MPHMenuPace/MPHMoveSolve/MPHReplaySelfTest 12-11), so this check fails
    // on the next one. It reads the source (the Tools don't reference the app): Log.*("Area", ...) calls (ours and
    // Android's logcat ones, which the app's file log copies in and tags the same way), LogFormat.Line(..., 'L', "Area", ...)
    // calls and MPH* tag constants.
    public static class LogAreasTest
    {
        static readonly Regex _logCall = new(@"\bLog\.(?:Debug|Info|Warn|Error)\(\s*""(\w+)""", RegexOptions.Compiled);
        static readonly Regex _lineCall = new(@"LogFormat\.Line\([^;]*?'[DIWE]',\s*""(\w+)""", RegexOptions.Compiled | RegexOptions.Singleline);
        static readonly Regex _tagConst = new(@"(?:const|static\s+readonly)\s+string\s+\w*Tag\w*\s*=\s*""(MPH\w+)""", RegexOptions.Compiled);
        static readonly Regex _areaKey = new(@"\[""(\w+)""\]\s*=", RegexOptions.Compiled);

        public static void Run(string[] args)
        {
            string? root = FindRoot();
            if (root == null)
            {
                Console.WriteLine("logareastest: FAIL, src/MphRecomp.App/Platform/LogFormat.cs not found above the current folder");
                Environment.ExitCode = 1;
                return;
            }
            string format = File.ReadAllText(Path.Combine(root, "src", "MphRecomp.App", "Platform", "LogFormat.cs"));
            int start = format.IndexOf("AreaTags =", StringComparison.Ordinal);
            int end = start < 0 ? -1 : format.IndexOf("};", start, StringComparison.Ordinal);
            if (start < 0 || end < 0)
            {
                Console.WriteLine("logareastest: FAIL, AreaTags table not found in LogFormat.cs");
                Environment.ExitCode = 1;
                return;
            }
            var known = new HashSet<string>(_areaKey.Matches(format[start..end]).Select(m => m.Groups[1].Value), StringComparer.Ordinal);

            // area -> where it's written (first few places)
            var used = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
            string src = Path.Combine(root, "src");
            foreach (string file in Directory.EnumerateFiles(src, "*.cs", SearchOption.AllDirectories))
            {
                string rel = Path.GetRelativePath(root, file).Replace('\\', '/');
                if (rel.Contains("/obj/") || rel.Contains("/bin/") || rel.StartsWith("src/MphRead.Tools/", StringComparison.Ordinal))
                {
                    continue; // (build output; the Tools' own console lines aren't the app's log)
                }
                string text = File.ReadAllText(file);
                foreach (Regex re in new[] { _logCall, _lineCall, _tagConst })
                {
                    foreach (Match m in re.Matches(text))
                    {
                        string area = m.Groups[1].Value;
                        int line = 1 + text.AsSpan(0, m.Index).Count('\n');
                        if (!used.TryGetValue(area, out List<string>? at)) used[area] = at = new List<string>();
                        if (at.Count < 3) at.Add($"{rel}:{line}");
                    }
                }
            }

            int missing = 0;
            foreach ((string area, List<string> at) in used)
            {
                if (known.Contains(area)) continue;
                missing++;
                Console.WriteLine($"  MISSING {area}: no AreaTags entry, its lines have no tags ({string.Join(", ", at)})");
            }
            Console.WriteLine($"logareastest: {used.Count} areas written, {known.Count} in AreaTags, {missing} missing");
            Console.WriteLine(missing == 0 ? "logareastest: PASS" : "logareastest: FAIL (add each to LogFormat.AreaTags and docs/LOGS.md)");
            if (missing > 0) Environment.ExitCode = 1;
        }

        static string? FindRoot()
        {
            foreach (string from in new[] { Directory.GetCurrentDirectory(), AppContext.BaseDirectory })
            {
                for (string? dir = from; dir != null; dir = Path.GetDirectoryName(dir))
                {
                    if (File.Exists(Path.Combine(dir, "src", "MphRecomp.App", "Platform", "LogFormat.cs"))) return dir;
                }
            }
            return null;
        }
    }
}
