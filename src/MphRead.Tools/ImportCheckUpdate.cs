using System;
using System.IO;
using System.Linq;
using MphRecomp.Frontend;
using MphRecomp.Import;

namespace MphRead
{
    // -importcheck update <game> <root> [-v]
    // UPDATE ALL over an older version's import (docs/RELEASE.md section 5): <root> is an import root the last public
    // release made (its own "-importcheck keep <game> <disc> --out X --recipes embedded" leaves one in X/disc). This build
    // rebuilds every item from the root's kept copy, no disc, and every item that was in use before must still be in use
    // after, whether its rebuild worked or not. An item the older version never had may ask for the disc.
    internal static partial class ImportCheck
    {
        static void Update(string[] args)
        {
            if (args.Length < 4)
            {
                Console.WriteLine("  usage: -importcheck update <game: mp1|mp2|mp3|...> <import root of the older version> [-v]");
                return;
            }
            string game = args[2], root = Path.GetFullPath(args[3]);
            if (!ToolPaths.UseDesktopExtraction()) return;
            ImportService service = ImportGames.MakeService(root);
            bool Used(ImportRecipe r) => ImportedContent.Usable(root, r.Kind, r.Name, anyRecipe: false);
            var recipes = service.Recipes.ForGame(game).ToList();
            var before = recipes.Where(r => Directory.Exists(service.ItemDir(r))).Select(r => r.Id).ToHashSet();
            var usedBefore = recipes.Where(Used).Select(r => r.Id).ToHashSet();
            Console.WriteLine($"  importcheck update {game}: {before.Count} items from the older version, {usedBefore.Count} in use before the update");
            ImportReport report = service.RebuildFromKept(game, new SyncProgress { Verbose = args.Contains("-v") });
            int bad = 0;
            foreach (ImportItemInfo it in report.Items)
            {
                ImportRecipe r = recipes.First(x => x.Id == it.Id);
                bool ok = it.Status == ItemImportStatus.Complete, had = before.Contains(it.Id), used = Used(r);
                bool lost = usedBefore.Contains(it.Id) && !used || ok && !used;
                if (ok && !lost) continue;
                bool fail = lost || had && ImportGames.Offered(it);
                if (fail) bad++;
                Console.WriteLine($"    {(fail ? "FAIL" : "note")} {it.Id}: {it.Status}, {(had ? "had before" : "new")}, {(ImportGames.Offered(it) ? "offered" : "not offered")}, {(used ? "in use" : "NOT in use")} {it.Message}");
            }
            foreach (string id in usedBefore.Where(id => report.Items.All(i => i.Id != id)))
            {
                bad++;
                Console.WriteLine($"    FAIL {id}: the update didn't run it");
            }
            if (usedBefore.Count == 0) { bad++; Console.WriteLine("    FAIL nothing was in use before: not an older version's import root"); }
            Console.WriteLine($"  UPDATE {game}: {report.Items.Count(i => i.Status == ItemImportStatus.Complete)}/{report.Items.Count} rebuilt from the kept copy - {(bad == 0 ? "PASS" : $"FAIL ({bad})")}");
            Environment.ExitCode = bad == 0 ? 0 : 1;
        }
    }
}
