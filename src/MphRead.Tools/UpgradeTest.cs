using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using MphRecomp.Config;
using MphRecomp.Frontend;
using MphRecomp.Import;

namespace MphRead
{
    // -upgradetest: what a player imported with the last public release still works in this build (owner 2026-12-25: "We
    // need to make sure that nothing like this slips past release"). Every item that release offered, stamped as it stamped
    // it (UpgradeStamps.cs), must still be offered and used by a public build; and an update that fails must leave the
    // import before it in use. docs/RELEASE.md section 5.
    // -upgradetest stamps <version>: this source's own list, for UpgradeStamps.cs (run on the release's tag once it's cut)
    internal static class UpgradeTest
    {
        // releases with a sample of their saved files in UpgradeSamples/, written by that release's own code with every value
        // off its default (settings with the binds and the HUD, license)
        private static readonly string[] SavedBy = { "0.6.2" };

        // what an update may change in a saved file, once, and what it becomes: only with the owner's word
        private static readonly Dictionary<string, string> Changed = new()
        {
            ["PrepareReplays"] = "\"during\"", // 0.7.0, PC: "after" was only ever the default there (RecompSettings.Migrate)
        };

        // everything that release saved is still there after this build has loaded and saved it
        private static void Saves(string version, string dir, Action<bool, string> check)
        {
            string Sample(string file)
            {
                string name = $"UpgradeSamples.{version}.{file}";
                using Stream? s = typeof(UpgradeTest).Assembly.GetManifestResourceStream(name);
                if (s == null) { check(false, $"{name} isn't in this build"); return "{}"; }
                using var r = new StreamReader(s);
                return r.ReadToEnd();
            }
            Directory.CreateDirectory(dir);
            int values = 0;
            void Same(string file, string at, JsonElement was, JsonElement now)
            {
                if (was.ValueKind == JsonValueKind.Object && now.ValueKind == JsonValueKind.Object)
                {
                    foreach (JsonProperty p in was.EnumerateObject())
                    {
                        string to = at.Length == 0 ? p.Name : at + "." + p.Name;
                        if (file == "license" && to is "Signature" or "SavedAt") continue;
                        if (!now.TryGetProperty(p.Name, out JsonElement v)) check(false, $"{version} {file}: {to} is gone");
                        else Same(file, to, p.Value, v);
                    }
                    return;
                }
                if (was.ValueKind == JsonValueKind.Array && now.ValueKind == JsonValueKind.Array && was.GetArrayLength() == now.GetArrayLength())
                {
                    for (int i = 0; i < was.GetArrayLength(); i++) Same(file, $"{at}[{i}]", was[i], now[i]);
                    return;
                }
                values++;
                string want = file == "settings" && Changed.TryGetValue(at, out string? c) ? c : was.GetRawText();
                check(now.GetRawText() == want, $"{version} {file}: {at} was {want}, is {now.GetRawText()}");
            }

            string path = Path.Combine(dir, "recomp_settings.json"), old = Sample("settings.json");
            File.WriteAllText(path, old);
            RecompSettings s = RecompSettings.Load(path);
            ControlBinds.Tidy(s);
            s.Save(path);
            using (JsonDocument a = JsonDocument.Parse(old), b = JsonDocument.Parse(File.ReadAllText(path))) Same("settings", "", a.RootElement, b.RootElement);

            old = Sample("license.json");
            File.WriteAllText(Path.Combine(dir, "hunter_license.json"), old);
            check(HunterLicense.Check(old) == HunterLicense.FileCheck.Signed, $"{version} license: its signature isn't accepted");
            HunterLicense.Load(dir).Save(dir);
            using (JsonDocument a = JsonDocument.Parse(old), b = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "hunter_license.json")))) Same("license", "", a.RootElement, b.RootElement);
            check(values > 200, $"{version}: only {values} saved values compared");
            Console.WriteLine($"  {version}: {values} saved values compared (settings, binds, HUD, license)");
        }

        public static void Run(string[] args)
        {
            RecipeStore store = RecipeStore.Embedded();
            RecompSettings.PublicBuild = true;
            var offered = store.All.Where(r => ImportGames.Offered(new ImportItemInfo { Id = r.Id, Kind = r.Kind, Name = r.Name })).ToList();
            if (args.Length > 1 && args[1] == "stamps")
            {
                foreach (ImportRecipe r in offered.OrderBy(r => r.Id, StringComparer.Ordinal))
                    Console.WriteLine($"{r.Game} {r.Id} {r.Sha1} {ImporterVersions.For(r.Kind)}");
                return;
            }
            int fails = 0, passed = 0;
            void Check(bool ok, string what)
            {
                if (ok) { passed++; return; }
                fails++;
                Console.WriteLine($"  FAIL {what}");
            }
            string root = Path.Combine(Path.GetTempPath(), "mph-upgradetest-" + Guid.NewGuid().ToString("N"));
            try
            {
                foreach ((string version, string list) in UpgradeStamps.Releases)
                {
                    string data = Path.Combine(root, version);
                    var items = list.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(l => l.Split(' ')).ToList();
                    foreach (var game in items.GroupBy(i => i[0]))
                    {
                        Directory.CreateDirectory(Path.Combine(data, "import"));
                        foreach (string[] i in game) Directory.CreateDirectory(Path.Combine(data, i[1]));
                        File.WriteAllText(Path.Combine(data, "import", game.Key + ".json"), "{\"items\":{" + String.Join(",", game.Select(i =>
                            $"\"{i[1]}\":{{\"status\":\"complete\",\"recipeSha1\":\"{i[2]}\",\"message\":\"done\",\"importer\":{i[3]}}}")) + "}}");
                    }
                    int before = fails;
                    foreach (string[] i in items)
                    {
                        string[] id = i[1].Split('/');
                        Check(offered.Any(r => r.Id == i[1]), $"{version}: {i[1]} isn't offered any more");
                        Check(ImportedContent.Usable(data, id[0], id[1]), $"{version}: {i[1]} imported then isn't used now (stamp {i[2]})");
                    }
                    var svc = new ImportService(data, store);
                    int stale = svc.Games.SelectMany(g => g.Items).Count(i => i.Status == ItemImportStatus.Stale && ImportGames.Offered(i));
                    Console.WriteLine($"  {version}: {items.Count} items it offered, {(fails == before ? "all still used" : "some lost")}; {stale} shown as an update");
                    if (stale > 0) Console.WriteLine("    update shown: " + String.Join(", ", svc.Games.SelectMany(g => g.Items).Where(i => i.Status == ItemImportStatus.Stale && ImportGames.Offered(i)).Select(i => i.Id)));
                }

                foreach (string version in SavedBy) Saves(version, Path.Combine(root, "saves" + version), Check);

                // an update that fails: a disc folder with nothing in it. The import before it stays in use, a second failure
                // too; clearing the item takes it away
                (string Version, string List) last = UpgradeStamps.Releases[^1];
                string one = last.List.Split('\n').First(l => l.StartsWith("mp3 bodies/", StringComparison.Ordinal)).Split(' ')[1];
                string[] parts = one.Split('/');
                string to = Path.Combine(root, last.Version), disc = Path.Combine(root, "disc");
                Directory.CreateDirectory(Path.Combine(disc, "MP3"));
                File.WriteAllText(Path.Combine(disc, "MP3", "empty.pak"), "");
                File.WriteAllText(Path.Combine(to, one, "old.txt"), "old");
                for (int n = 1; n <= 2; n++)
                {
                    ImportReport rep = new ImportService(to, store).Import("mp3", disc, null, default, new[] { one });
                    Check(rep.Items.Single().Status != ItemImportStatus.Complete, "the empty disc folder imported something");
                    Check(File.Exists(Path.Combine(to, one, "old.txt")) && ImportedContent.Usable(to, parts[0], parts[1]), $"{one}: gone after failed update {n}");
                }
                ItemImportStatus shown = new ImportService(to, store).Games.SelectMany(g => g.Items).First(i => i.Id == one).Status;
                Check(shown is ItemImportStatus.Failed or ItemImportStatus.HashMismatch, $"a failed update shows as {shown}");
                new ImportService(to, store).Remove("mp3", new[] { one });
                Check(!ImportedContent.Usable(to, parts[0], parts[1]), "a cleared item is still used");
            }
            finally
            {
                RecompSettings.PublicBuild = false;
                if (Directory.Exists(root)) Directory.Delete(root, true);
            }
            Console.WriteLine(fails == 0 ? $"UPGRADETEST PASS ({passed} checks)" : $"UPGRADETEST FAIL ({fails} of {fails + passed})");
            Environment.ExitCode = fails == 0 ? 0 : 1;
        }
    }
}
