using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MphRecomp.Config;
using MphRecomp.Import;

namespace MphRead
{
    // -importedcontenttest: the ship-safe gate (MphRecomp.Import.ImportedContent; docs/SHIP_SAFE_AUDIT_2026-10-10.md) on a
    // scratch import root holding one imported hd item (a complete record from today's recipe) and one hand folder
    // (hd/Kanden: no recipe, like the Brawl trophies). Public: only the imported one; dev: both. A record from another
    // importer version or recipe is stale (unusable) in both. Exit code = failures.
    public static class ImportedContentTest
    {
        public static int Run(string[] args)
        {
            RecipeStore store = RecipeStore.Embedded();
            ImportRecipe r = store.All.First(x => x.Kind == "hd");
            string root = Path.Combine(Path.GetTempPath(), "importedcontenttest_" + Environment.ProcessId);
            int fails = 0;
            void Check(string what, bool got, bool want)
            {
                Console.WriteLine($"{(got == want ? "PASS" : "FAIL")} {what}: {got} (want {want})");
                if (got != want) fails++;
            }
            string state = Path.Combine(root, "import", r.Game + ".json");
            void Write(string sha1, int importer, string status = "complete")
            {
                File.WriteAllText(state, $"{{\"items\":{{\"{r.Id}\":{{\"status\":\"{status}\",\"recipeSha1\":\"{sha1}\",\"importer\":{importer}}}}}}}");
                File.SetLastWriteTimeUtc(state, DateTime.UtcNow.AddSeconds(++_tick)); // a new mtime each write (the gate caches by it)
            }
            bool saved = RecompSettings.PublicBuild;
            try
            {
                Directory.CreateDirectory(Path.Combine(root, "hd", r.Name));
                Directory.CreateDirectory(Path.Combine(root, "hd", "Kanden"));
                Directory.CreateDirectory(Path.Combine(root, "import"));
                File.WriteAllText(Path.Combine(root, "hd", "Kanden", "Kanden.dae"), "hand-made");
                string hd = Path.Combine(root, "hd");
                Console.WriteLine($"recipe {r.Id} ({r.Game}), importer {ImporterVersions.For("hd")}");

                Write(r.Sha1, ImporterVersions.For("hd"));
                RecompSettings.PublicBuild = true;
                Check("public, imported item", ImportedContent.Usable(hd, r.Name), true);
                Check("public, hand folder hd/Kanden", ImportedContent.Usable(hd, "Kanden"), false);
                Check("public, missing folder", ImportedContent.Usable(hd, "NoSuchSuit"), false);
                Check("public, UsableNames", String.Join(",", ImportedContent.UsableNames(hd, new[] { r.Name, "Kanden" })) == r.Name, true);
                RecompSettings.PublicBuild = false;
                Check("dev, imported item", ImportedContent.Usable(hd, r.Name), true);
                Check("dev, hand folder hd/Kanden", ImportedContent.Usable(hd, "Kanden"), true);

                Write(r.Sha1, 0);
                Check("dev, importer 0 (stale)", ImportedContent.Usable(hd, r.Name), false);
                RecompSettings.PublicBuild = true;
                Check("public, importer 0 (stale)", ImportedContent.Usable(hd, r.Name), false);
                Write("0000000000000000000000000000000000000000", ImporterVersions.For("hd"));
                Check("public, old recipe (stale)", ImportedContent.Usable(hd, r.Name), false);
                Write(r.Sha1, ImporterVersions.For("hd"), "missing");
                Check("public, status missing", ImportedContent.Usable(hd, r.Name), false);
                File.Delete(state);
                Check("public, no state file", ImportedContent.Usable(hd, r.Name), false);
                RecompSettings.PublicBuild = false;
                Check("dev, no state file", ImportedContent.Usable(hd, r.Name), true);

                // OneLook (the front end builds its pages under one): every recipe's answer, and odd names', as without it;
                // a folder made while one is open shows once it is closed
                foreach (bool isPublic in new[] { false, true })
                {
                    RecompSettings.PublicBuild = isPublic;
                    Write(r.Sha1, ImporterVersions.For("hd"));
                    var ask = store.All.Select(x => (x.Kind, x.Name)).Concat(new[] { ("hd", "Kanden"), ("hd", "KANDEN"), ("hd", r.Name.ToLowerInvariant()),
                        ("hd", "NoSuchSuit"), ("hd", ".."), ("hd", "Kanden/x"), ("nokind", "x") }).ToList();
                    List<bool> plain = ask.Select(a => ImportedContent.Usable(root, a.Item1, a.Item2)).ToList(), looked;
                    bool during, after;
                    using (ImportedContent.OneLook())
                    {
                        looked = ask.Select(a => ImportedContent.Usable(root, a.Item1, a.Item2)).ToList();
                        Directory.CreateDirectory(Path.Combine(hd, "MadeMeanwhile"));
                        during = ImportedContent.Usable(hd, "MadeMeanwhile");
                    }
                    after = ImportedContent.Usable(hd, "MadeMeanwhile");
                    Directory.Delete(Path.Combine(hd, "MadeMeanwhile"));
                    Check($"{(isPublic ? "public" : "dev")}, one look: {ask.Count} answers as without it ({plain.Count(b => b)} usable)", plain.SequenceEqual(looked), true);
                    Check($"{(isPublic ? "public" : "dev")}, a folder made during a look", during, false);
                    Check($"{(isPublic ? "public" : "dev")}, the same folder after it", after, !isPublic);
                }
                RecompSettings.PublicBuild = false;

                // the skin picker (Characters.Skins): a hand-pushed Prime 4 suit (no in-app producer yet, audit B5) is listed
                // in a dev build only; the imported suit in both
                Write(r.Sha1, ImporterVersions.For("hd"));
                Directory.CreateDirectory(Path.Combine(hd, "MP4DefaultSuit"));
                File.WriteAllText(Path.Combine(hd, "MP4DefaultSuit", "MP4DefaultSuit.dae"), "hand-pushed");
                File.WriteAllText(Path.Combine(hd, r.Name, r.Name + ".dae"), "imported");
                MphRecomp.Multiplayer.Character samus = MphRecomp.Multiplayer.Characters.All.First(c => c.Known.Contains("MP4DefaultSuit"));
                RecompSettings.PublicBuild = true;
                var pub = MphRecomp.Multiplayer.Characters.Skins(samus, hd);
                Check("public, picker skins: no MP4DefaultSuit", pub.Contains("MP4DefaultSuit"), false);
                Check($"public, picker skins: {r.Name}", pub.Contains(r.Name) || !samus.Known.Contains(r.Name), true);
                RecompSettings.PublicBuild = false;
                Check("dev, picker skins: MP4DefaultSuit", MphRecomp.Multiplayer.Characters.Skins(samus, hd).Contains("MP4DefaultSuit"), true);
                Console.WriteLine($"  public skins: {String.Join(", ", pub)}");

                // ImportRecipe.IsCurrent: an arena imported by 0.6.0 (its recipe text still had session tags) stays usable
                // with today's text, which hashes to 0.6.1's; any other earlier hash is still stale (owner 12-08)
                ImportRecipe spires = store.All.First(x => x.Id == "arenas/M02_Spires");
                const string Spires060 = "cecd09eab5478729e4fddf17e8caa371bd7e3cd3", Spires061 = "989b66b26027ad0b6601d099baecbc7f39877c1c";
                Console.WriteLine($"recipe {spires.Id}: {spires.Sha1}");
                if (spires.Sha1 != Spires061)
                {
                    Console.WriteLine("  (its text is no longer 0.6.1's: the 0.6.0 hash doesn't count, as meant; checks skipped)");
                }
                else
                {
                    Check("IsCurrent: today's hash", spires.IsCurrent(Spires061), true);
                    Check("IsCurrent: 0.6.0's hash", spires.IsCurrent(Spires060), true);
                    Check("IsCurrent: another hash", spires.IsCurrent("0000000000000000000000000000000000000000"), false);
                    Check("IsCurrent: none", spires.IsCurrent(null), false);
                    string arenas = Path.Combine(root, "arenas");
                    Directory.CreateDirectory(Path.Combine(arenas, spires.Name));
                    string mp2 = Path.Combine(root, "import", "mp2.json");
                    File.WriteAllText(mp2, $"{{\"items\":{{\"{spires.Id}\":{{\"status\":\"complete\",\"recipeSha1\":\"{Spires060}\",\"importer\":{ImporterVersions.For("arenas")}}}}}}}");
                    File.SetLastWriteTimeUtc(mp2, DateTime.UtcNow.AddSeconds(++_tick));
                    RecompSettings.PublicBuild = true;
                    Check("public, Spires imported by 0.6.0", ImportedContent.Usable(arenas, spires.Name), true);
                    RecompSettings.PublicBuild = false;
                }
            }
            finally
            {
                RecompSettings.PublicBuild = saved;
                try { Directory.Delete(root, true); } catch (IOException) { }
            }
            Console.WriteLine(fails == 0 ? "importedcontenttest: all PASS" : $"importedcontenttest: {fails} FAIL");
            return fails;
        }

        private static int _tick;
    }
}
