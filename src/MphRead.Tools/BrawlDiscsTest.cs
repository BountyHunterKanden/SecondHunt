using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using MphRecomp.Import;
using MphRecomp.Import.Brawl;
using MphRecomp.Import.Disc;

namespace MphRead
{
    // -brawldiscs <a Brawl disc image, or a folder of them (looked through)> [more ...] --out <folder> [--accepted <bodies>]
    // The HD hunters from every retail Super Smash Bros. Brawl disc (owner 2026-12-25: "support all discs just like we do with
    // the full prime series ... and get the same hunters"): each image is opened by the app's own reader, named from its header,
    // its six trophy files checked against the recipes, then all 14 parts imported (ImportService, the embedded recipes) as
    // IMPORT GAMES does. Every part must come out byte for byte the same from every disc, and with --accepted its body.bin must
    // match the accepted one (TrophyRecipeTool.SameBody). A disc not in the list below is named and fails.
    // Zero Suit Samus and her Paralyzer (owner 2026-12-25: "all discs will make the same ZSS and paralyzer and effects and that the
    // copy files feature will copy everything needed to update later"): the import keeps its files as COPY FILES does in a
    // version without her; the disc is closed and the Paralyzer's effects and sounds are made from the copies alone. The
    // copies must be the same files from every disc, all but the two in RegionFiles, and what they make must be the same.
    // The full check of the bodies' textures against the accepted ones is -trophyimporttest.
    internal static class BrawlDiscsTest
    {
        // every retail disc Redump lists (2026-11-14): the ID, the header's revision, its serials. No USA disc of revision 0 is known
        static readonly (string Id, int Revision, string Name)[] Retail =
        {
            ("RSBE01", 1, "USA Rev 1 (RVL-RSBE-USA)"),
            ("RSBE01", 2, "USA / Canada Rev 2 (RVL-RSBE-USA-2, -E0)"),
            ("RSBP01", 0, "Europe / Australia (RVL-RSBP-EUR)"),
            ("RSBP01", 1, "Europe / Australia Rev 1 (RVL-RSBP-EUR, -1, -E0)"),
            ("RSBJ01", 0, "Japan (RVL-RSBJ-JPN)"),
            ("RSBJ01", 1, "Japan Rev 1 (RVL-RSBJ-JPN-1, -E0)"),
            ("RSBK01", 0, "Korea (RVL-RSBK-KOR-E0)"),
        };

        // The revision in the disc's own header, the one Redump and Dolphin go by. The app's reader has the copy inside the Wii
        // partition, which on Europe Rev 1 still says 0 (no Brawl recipe looks at it). Null for a container not read here
        static int? DiscRevision(string path)
        {
            using FileStream f = File.OpenRead(path);
            var h = new byte[0x60];
            if (f.ReadAtLeast(h, h.Length, throwOnEndOfStream: false) < h.Length) return null;
            string magic = System.Text.Encoding.ASCII.GetString(h, 0, 3);
            return magic is "RVZ" or "WIA" ? h[0x58 + 7] : magic == "RSB" ? h[7] : null;
        }

        // kept files that differ by region: her move data (only its sound numbers) and Brawl's sounds (her voice; the Paralyzer's
        // seven sounds are the same)
        static readonly string[] RegionFiles = { "FitSZerosuit.pac", "smashbros_sound.brsar" };
        static readonly string[] Paralyzer = { "brawl/Paralyzer", "brawl/ParalyzerSounds" };

        // what the dev body bodies/SSBBZeroSuit is made of: its textures, her own clips and the face tracks
        static readonly string[] ZeroSuitTextures = { "FB", "Fit_Nsam_EyeHigh", "Fit_Nsam_EyeIris", "Fit_Nsam_EyeWhite", "Fit_Nsam_EyeYellow",
            "Fit_Nsam_atama", "Fit_Nsam_body", "Fit_Nsam_kao", "Fit_Nsam_koutoubu", "Fit_Nsam_maegami", "Fit_Nsam_matsuge", "Fit_Nsam_pony",
            "Glow", "Spe", "paralyzer" };
        static readonly string[] ZeroSuitClips = { "Wait1", "Wait2", "Wait3", "WalkSlow", "WalkMiddle", "WalkFast", "Dash", "Run",
            "Squat", "SquatWait", "SquatF", "SquatB", "SquatRv" };
        static readonly string[] ZeroSuitFaces = { "Wait1", "Wait2", "DamageN1", "DamageN2", "DamageHi1", "DamageAir1", "DamageElec", "JumpF", "DownWaitU" };

        public static int Run(string[] args)
        {
            var discs = new List<string>();
            string? outRoot = null, accepted = null;
            for (int i = 1; i < args.Length; i++)
            {
                if (args[i] == "--out") outRoot = Path.GetFullPath(args[++i]);
                else if (args[i] == "--accepted") accepted = Path.GetFullPath(args[++i]);
                else if (Directory.Exists(args[i])) discs.AddRange(Directory.GetFiles(Path.GetFullPath(args[i]), "*.*", SearchOption.AllDirectories)
                    .Where(f => Path.GetExtension(f).ToLowerInvariant() is ".rvz" or ".wia" or ".zip").Order(StringComparer.Ordinal));
                else discs.Add(Path.GetFullPath(args[i]));
            }
            if (outRoot == null || discs.Count == 0) { Console.WriteLine("-brawldiscs <disc or folder> [...] --out <folder> [--accepted <bodies>]"); return 1; }
            RecipeStore store = RecipeStore.Embedded();
            List<ImportRecipe> items = store.ForGame("ssbb").Where(r => r.Kind == "bodies").ToList();
            if (!ToolPaths.UseDesktopExtraction()) return 1;   // (the alt forms take shapes from the player's MPH)
            int bad = 0;
            void Check(bool ok, string what) { Console.WriteLine($"  {(ok ? "PASS" : "FAIL")} {what}"); if (!ok) bad++; }
            var seen = new HashSet<string>();
            Dictionary<string, string>? first = null, firstKept = null, firstBeam = null;
            string firstName = "";
            foreach (string path in discs)
            {
                string name;
                using (IFileSource src = DiscImage.Open(path))
                {
                    int rev = DiscRevision(path) ?? DiscImage.RevisionOf(src);
                    name = Retail.FirstOrDefault(r => r.Id == src.GameId && r.Revision == rev).Name ?? "";
                    Console.WriteLine($"{Path.GetFileName(path)}: {src.GameId} revision {rev}, {(name.Length > 0 ? name : "not a known retail disc")}");
                    Check(name.Length > 0, "a known retail disc");
                    seen.Add(name);
                    foreach ((string file, string sha1) in items.Select(r => (r.Str("trophy"), r.Str("sha1"))).Distinct())
                    {
                        using Stream s = src.OpenRead(file);
                        string h = Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(s)).ToLowerInvariant();
                        Check(h == sha1, $"{file} {h[..8]}{(h == sha1 ? "" : ", the recipes' " + sha1[..8])}");
                    }
                }
                string root = Path.Combine(outRoot, Path.GetFileNameWithoutExtension(path));
                var clock = Stopwatch.StartNew();
                // the page's own service, as a public build (which doesn't offer her) makes it
                bool wasPublic = MphRecomp.Config.RecompSettings.PublicBuild;
                ImportReport rep;
                try
                {
                    MphRecomp.Config.RecompSettings.PublicBuild = true;
                    ImportService service = MphRecomp.Frontend.ImportGames.MakeService(root);
                    service.KeepSources = true;
                    rep = service.Import("ssbb", path, null, default, items.Select(r => r.Id).ToList());
                    CheckZeroSuitParts(root, "all hunters");
                    // the player's own order: one hunter imported with no copies, COPY FILES pressed later (ImportGames.KeepCopy
                    // runs an import of no item with KeepSources on), then one more item from the disc
                    string one = root + "_one";
                    ImportService single = MphRecomp.Frontend.ImportGames.MakeService(one);
                    single.Import("ssbb", path, null, default, new[] { items[0].Id });
                    Check(!single.HasKept("ssbb"), "no copies before COPY FILES");
                    single.KeepSources = true;
                    ImportReport copy = single.Import("ssbb", path, null, default, Array.Empty<string>());
                    Check(copy.KeepError == "" && single.HasKept("ssbb"), "COPY FILES made the copies" + (copy.KeepError is { Length: > 0 } ke ? ": " + ke : ""));
                    CheckZeroSuitParts(one, "COPY FILES button");
                    single.Import("ssbb", path, null, default, new[] { items[^1].Id });
                    CheckZeroSuitParts(one, "one more item after");
                    Check(!copy.Items.Any(i => i.Id.Contains("ZeroSuit", StringComparison.OrdinalIgnoreCase) || i.Id.StartsWith("brawl/"))
                        && !MphRecomp.Frontend.ImportGames.Offered(new ImportItemInfo { Id = "brawl/Paralyzer", Kind = "brawl", Name = "Paralyzer" }), "nothing of hers listed");
                    Directory.Delete(one, true);
                }
                finally { MphRecomp.Config.RecompSettings.PublicBuild = wasPublic; }
                int done = rep.Items.Count(i => i.Status == ItemImportStatus.Complete);
                Check(done == items.Count, $"{done} of {items.Count} parts imported in {clock.ElapsedMilliseconds / 1000.0:F1} s (disc {rep.DiscId})");
                foreach (ImportItemInfo i in rep.Items.Where(i => i.Status != ItemImportStatus.Complete)) Console.WriteLine($"    {i.Id}: {i.Status} {i.Message}");
                Dictionary<string, string> made = rep.Items.Where(i => i.Status == ItemImportStatus.Complete)
                    .ToDictionary(i => i.Name, i => OutputPrints.Of(Path.Combine(root, "bodies", i.Name)).Print);
                foreach ((string part, string print) in made) Console.WriteLine($"    {part} {print}");
                if (first == null) { first = made; firstName = Path.GetFileName(path); }
                else
                {
                    string[] differ = items.Select(r => r.Name).Where(n => first.GetValueOrDefault(n) is not string a || made.GetValueOrDefault(n) != a).ToArray();
                    Check(differ.Length == 0, $"every file of every part the same as from {firstName}{(differ.Length == 0 ? "" : ": not " + string.Join(" ", differ))}");
                }
                CheckZeroSuit(root);
                if (accepted != null)
                {
                    foreach (string n in made.Keys)
                    {
                        string a = Path.Combine(accepted, n, "body.bin");
                        Check(File.Exists(a) && TrophyRecipeTool.SameBody(File.ReadAllBytes(a), File.ReadAllBytes(Path.Combine(root, "bodies", n, "body.bin"))), $"{n} matches the accepted body");
                    }
                }
                Directory.Delete(root, true);   // about 250 MB a disc; the prints above say what was in it
            }
            // every part her dev body is made of (ZeroSuitBrawl.cs), looked up by name in the copies alone
            void CheckZeroSuitParts(string root, string when)
            {
                using KeptSource? k = SourceKeep.Open(root, "ssbb");
                if (k == null) { Check(false, $"copies made ({when})"); return; }
                var lacks = new List<string>();
                Dictionary<string, HashSet<string>> In(string file)
                {
                    var found = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
                    string? path = k.Paths.FirstOrDefault(p => p.EndsWith("fighter/szerosuit/" + file, StringComparison.OrdinalIgnoreCase));
                    if (path == null) { lacks.Add(file); return found; }
                    using Stream s = k.OpenRead(path);
                    using var m = new MemoryStream();
                    s.CopyTo(m);
                    var inside = new List<string>();
                    void Look(ReadOnlyMemory<byte> pac, int depth)
                    {
                        BrawlArchive arc = BrawlArchive.Read(pac);
                        foreach (BrawlArchiveEntry e in arc.Entries)
                        {
                            ReadOnlyMemory<byte> data = arc.DataOf(e);
                            if (data.Length >= 4 && data.Span[0] is 0x10 or 0x11) data = MphRecomp.Import.Disc.WiiBanner.Unpack(data.ToArray());
                            string magic = data.Length < 4 ? "" : Convert.ToHexString(data.Span[..4]);
                            inside.Add($"{e.Kind}:{magic}:{data.Length}");
                            if (magic == "41524300" && depth < 3) Look(data, depth + 1);   // "ARC": an archive in the archive
                            if (magic != "62726573") continue;   // "bres"
                            foreach (BrawlResFolder f in BrawlResFile.Read(data).Folders)
                            {
                                if (!found.TryGetValue(f.Name, out HashSet<string>? names)) found[f.Name] = names = new HashSet<string>(StringComparer.Ordinal);
                                names.UnionWith(f.Items.Select(i => i.Name));
                            }
                        }
                    }
                    Look(m.ToArray(), 0);
                    if (found.Count == 0) Console.WriteLine($"    {file}: {string.Join(" ", inside.Take(20))}");
                    return found;
                }
                void Need(Dictionary<string, HashSet<string>> found, string file, string folder, IEnumerable<string> names)
                {
                    foreach (string n in names) if (!found.TryGetValue(folder, out HashSet<string>? has) || !has.Contains(n)) lacks.Add($"{file} {folder} {n}");
                }
                HashSet<string>? textures = null;
                for (int c = 0; c <= 5; c++)   // her suit and its five recolours
                {
                    string file = $"FitSZerosuit{c:00}.pac";
                    Dictionary<string, HashSet<string>> found = In(file);
                    Need(found, file, BrawlResFile.Models, new[] { $"FitSZerosuit{c:00}", "WpnSZerosuitParalyzer" });
                    if (c == 0) Need(found, file, BrawlResFile.Textures, ZeroSuitTextures);
                    textures ??= found.GetValueOrDefault(BrawlResFile.Textures);
                }
                Dictionary<string, HashSet<string>> motion = In("FitSZerosuitMotionEtc.pac");
                Need(motion, "MotionEtc", BrawlResFile.MeshAnimations, ZeroSuitClips);
                Need(motion, "MotionEtc", "AnmVis(NW4R)", ZeroSuitFaces);
                int clips = motion.GetValueOrDefault(BrawlResFile.MeshAnimations)?.Count ?? 0;
                Check(lacks.Count == 0, $"copies ({when}): Zero Suit's 6 suits, Paralyzer, {textures?.Count ?? 0} textures, {clips} animations"
                    + (lacks.Count == 0 ? "" : $": {lacks.Count} missing: {string.Join(", ", lacks.Take(12))}"));
            }
            void CheckZeroSuit(string root)
            {
                Dictionary<string, string> kept;
                using (KeptSource? k = SourceKeep.Open(root, "ssbb"))
                {
                    if (k == null) { Check(false, "files kept"); return; }
                    kept = k.Paths.ToDictionary(p => p, p =>
                    {
                        using Stream s = k.OpenRead(p);
                        return Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(s)).ToLowerInvariant();
                    }, StringComparer.OrdinalIgnoreCase);
                }
                foreach (string f in RegionFiles) Console.WriteLine($"    {f} {kept.FirstOrDefault(k => k.Key.EndsWith("/" + f, StringComparison.OrdinalIgnoreCase)).Value}");
                ImportReport beam = new ImportService(root, store).RebuildFromKept("ssbb", null, default, Paralyzer);
                foreach (ImportItemInfo i in beam.Items) Check(i.Status == ItemImportStatus.Complete, $"{i.Id} made from the copies alone{(i.Status == ItemImportStatus.Complete ? "" : ": " + i.Message)}");
                Check(beam.Items.Count == Paralyzer.Length, "both Paralyzer items made");
                Dictionary<string, string> made = beam.Items.Where(i => i.Status == ItemImportStatus.Complete)
                    .ToDictionary(i => i.Id, i => OutputPrints.Of(Path.Combine(root, "brawl", i.Name)).Print);
                foreach ((string part, string print) in made) Console.WriteLine($"    {part} {print}");
                Console.WriteLine($"    {kept.Count} files kept, print {Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(System.Text.Encoding.UTF8.GetBytes(string.Join("\n", kept.Where(k => !RegionFiles.Any(f => k.Key.EndsWith("/" + f, StringComparison.OrdinalIgnoreCase))).OrderBy(k => k.Key, StringComparer.Ordinal).Select(k => k.Key + " " + k.Value))))).ToLowerInvariant()} without the two regional ones");
                if (firstKept == null) { firstKept = kept; firstBeam = made; }
                else
                {
                    string[] differ = kept.Keys.Union(firstKept.Keys, StringComparer.OrdinalIgnoreCase).Where(p => kept.GetValueOrDefault(p) != firstKept.GetValueOrDefault(p)
                        && !(RegionFiles.Any(f => p.EndsWith("/" + f, StringComparison.OrdinalIgnoreCase)) && kept.ContainsKey(p) && firstKept.ContainsKey(p))).ToArray();
                    Check(differ.Length == 0, $"the same {kept.Count} files kept as from {firstName}{(differ.Length == 0 ? "" : ": not " + string.Join(" ", differ))}");
                    Check(Paralyzer.All(p => made.GetValueOrDefault(p) is string a && a == firstBeam!.GetValueOrDefault(p)), $"the same Paralyzer effects and sounds as from {firstName}");
                }
            }
            string[] missing = Retail.Select(r => r.Name).Where(n => !seen.Contains(n)).ToArray();
            Console.WriteLine($"retail discs not in this run: {(missing.Length == 0 ? "none" : string.Join(", ", missing))}");
            Console.WriteLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
            return bad == 0 ? 0 : 1;
        }
    }
}
