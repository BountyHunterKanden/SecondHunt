using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using MphRecomp.Import;
using MphRecomp.Import.Disc;

namespace MphRead
{
    // -importeditions [mp1/trilogy|mp2/trilogy|mp3/corruption|mp1/europe|mp2/europe|all] [--write] [--out <dir>]
    //                 [--mp1 <disc>] [--mp2 <disc>] [--mp3 <disc>] [--trilogy <disc>] [--corruption <disc>]
    //                 [--mp1-europe <disc>] [--mp2-europe <disc>] [-v]
    //   new|<game>/<new edition> --measure: the 2026-12-11 discs (US Rev 1/2, Korea, Japan, Europe Prime 3 and Trilogy;
    //   defaults under Desktop/remaining dumps) compared item by item against the US import, with every differing file's
    //   sizes and changed-byte count; nothing written or checked. A disc whose id is the game's own (GM8E Rev 1/2/Korea,
    //   R3MP for Prime 3) is read as a candidate edition under a stand-in id so its own hashes are used.
    // The editions (MphRecomp.Core Import/Editions.cs: a game's files on another disc) and their golden check: every
    // recipe of the game is imported from its original disc and from the edition's disc, and an item counts for the
    // edition only when both folders come out byte-identical -- and only with its whole group (Group: arm cannons, HD
    // models, multiplayer data): a group with any item that differs is left to the game's own disc. Check (default): the edition files in recipes/editions/
    // must list exactly those items, and an import through them must make the listed ones and refuse the rest.
    // --write: (re)write recipes/editions/<game>/<edition>.json from the comparison (the file hashes the recipes read,
    // on both discs, and the identical items).
    internal static class ImportEditions
    {
        sealed record Spec(string Game, string Edition, string Title, string Platform, string DiscFolder, string RecipeFolder,
            string DiscArg, string DiscDefault, string[] Extensions, string DiscPrefix, bool New = false, int Revision = -1);

        static readonly string Dumps = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Desktop", "remaining dumps");
        static string Dump(string name, string ext) => Path.Combine(Dumps, name, name + ext);

        static readonly string[] WiiExtensions = { ".rvz", ".wia", ".iso", ".wbfs" };
        static readonly string[] GcExtensions = { ".iso", ".gcm", ".rvz", ".wia" };

        static readonly Spec[] Specs =
        {
            new("mp1", "trilogy", "Metroid Prime Trilogy", "Wii", "MP1/", "", "--trilogy", "trilogy.rvz", WiiExtensions, "R3M"),
            new("mp2", "trilogy", "Metroid Prime Trilogy", "Wii", "MP2/", "", "--trilogy", "trilogy.rvz", WiiExtensions, "R3M"),
            new("mp3", "corruption", "Metroid Prime 3: Corruption", "Wii", "", "MP3/", "--corruption", "corruption.rvz", WiiExtensions, "RM3"),
            // the European GameCube discs (GM8P01, G2MP01): same layout as the US discs, some files changed
            new("mp1", "europe", "Metroid Prime (Europe)", "GameCube", "", "", "--mp1-europe", "mp1_europe.rvz", GcExtensions, "GM8P"),
            new("mp2", "europe", "Metroid Prime 2: Echoes (Europe)", "GameCube", "", "", "--mp2-europe", "echoes_europe.rvz", GcExtensions, "G2MP"),
            // 2026-12-11 all-region work: measured with --measure (no edition files yet)
            new("mp1", "usrev1", "Metroid Prime (USA Rev 1)", "GameCube", "", "", "--mp1-rev1", Dump("PrimeUSRev1", ".rvz"), GcExtensions, "GM8E", true, 1),
            new("mp1", "usrev2", "Metroid Prime (USA Rev 2)", "GameCube", "", "", "--mp1-rev2", Dump("PrimeUSRev2", ".rvz"), GcExtensions, "GM8E", true, 2),
            new("mp1", "korea", "Metroid Prime (Korea)", "GameCube", "", "", "--mp1-korea", Dump("PrimeKorea", ".iso"), GcExtensions, "GM8E", true, 0x30),
            new("mp1", "japan", "Metroid Prime (Japan)", "GameCube", "", "", "--mp1-japan", Dump("PrimeJapan", ".iso"), GcExtensions, "GM8J", true),
            new("mp2", "japan", "Metroid Prime 2: Echoes (Japan)", "GameCube", "", "", "--mp2-japan", Dump("EchoesJapan", ".iso"), GcExtensions, "G2MJ", true),
            new("mp3", "corruption-europe", "Metroid Prime 3: Corruption (Europe)", "Wii", "", "MP3/", "--corruption-europe", Dump("CorruptionEurope", ".rvz"), WiiExtensions, "RM3P", true),
            new("mp3", "corruption-japan", "Metroid Prime 3: Corruption (Japan)", "Wii", "", "MP3/", "--corruption-japan", Dump("CorruptionJapan", ".rvz"), WiiExtensions, "RM3J", true),
            new("mp1", "trilogy-europe", "Metroid Prime Trilogy (Europe)", "Wii", "MP1/", "", "--trilogy-europe", Dump("TrilogyEurope", ".rvz"), WiiExtensions, "R3MP", true),
            new("mp2", "trilogy-europe", "Metroid Prime Trilogy (Europe)", "Wii", "MP2/", "", "--trilogy-europe", Dump("TrilogyEurope", ".rvz"), WiiExtensions, "R3MP", true),
            new("mp3", "trilogy-europe", "Metroid Prime Trilogy (Europe)", "Wii", "", "", "--trilogy-europe", Dump("TrilogyEurope", ".rvz"), WiiExtensions, "R3MP", true),
        };

        static readonly (string Game, string From, string To)[] SongRenames =
        {
            ("mp2", "Audio/zonbihei32-2.dsp", "Audio/zonbihei-japan32.dsp"),
        };

        static bool Measure;
        // files the owner lets a later disc make differently (2026-12-25 "yes accept the arm difference"): Samus's Echoes Varia
        // left arm, re-modelled by Retro on every later disc (looks only; same bones and clips). Every other file of the
        // item must still match, and its print must be one the shipped prints list under "also"
        static readonly (string Item, string File)[] Accepted = { ("guns/MP2VariaSuit", "arm.bin") };

        // --only <id,id,...>: just these items (ids or names), for a quick measure of one route
        static string[]? Only;
        // one import of each original disc per run (every edition compares against it)
        static readonly Dictionary<string, (string Dir, ImportReport Report)> Originals = new();

        // a disc read under a stand-in id, so a disc whose id is the game's own can be tried as a candidate edition
        sealed class StandIn : IFileSource
        {
            readonly IFileSource _d;
            public StandIn(IFileSource d, string id) { _d = d; GameId = id; }
            public string GameId { get; }
            public string Title => _d.Title;
            public IEnumerable<string> Paths => _d.Paths;
            public bool Contains(string path) => _d.Contains(path);
            public long Length(string path) => _d.Length(path);
            public byte[] ReadFile(string path) => _d.ReadFile(path);
            public Stream OpenRead(string path) => _d.OpenRead(path);
            public void Dispose() { }
        }

        sealed class Quiet : IProgress<(string item, float fraction, string message)>
        {
            public bool Verbose;
            public void Report((string item, float fraction, string message) v)
            {
                if (Verbose && v.fraction >= 0) Console.WriteLine($"      {v.item}: {v.message}");
            }
        }

        public static int Run(string[] args)
        {
            string repo = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
            string Arg(string k, string d) { int i = Array.IndexOf(args, k); return i > 0 && i + 1 < args.Length ? args[i + 1] : d; }
            string which = args.Length >= 2 && !args[1].StartsWith("-") ? args[1] : "all";
            bool write = args.Contains("--write"), verbose = args.Contains("-v");
            Measure = args.Contains("--measure");
            string onlyArg = Arg("--only", "");
            // --only takes item ids, names or whole kinds ("tracks", "hd")
            Only = onlyArg.Length > 0 ? onlyArg.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) : null;
            if (!ToolPaths.UseDesktopExtraction()) return 1;   // the hd rig fit reads MPH's own hunter models
            string prime = Path.Combine(repo, "brawl_extract", "prime");
            string recipesDir = Path.Combine(repo, "recipes");
            string outRoot = Path.GetFullPath(Arg("--out", Path.Combine(Path.GetTempPath(), "mph-importeditions", DateTime.Now.ToString("yyyyMMdd-HHmmss"))));
            var original = new Dictionary<string, string>
            {
                ["mp1"] = Arg("--mp1", Path.Combine(prime, "mp1.iso")),
                // the retail G2ME01 image (echoes_widescreen.iso is a patched copy: most items refuse it)
                ["mp2"] = Arg("--mp2", Path.Combine(prime, "echoes_retail.rvz")),
                ["mp3"] = Arg("--mp3", Path.Combine(prime, "trilogy.rvz")),
            };
            RecipeStore store = RecipeStore.FromDirectory(recipesDir);
            if (Only != null) Only = store.All.Where(r => Only.Contains(r.Id) || Only.Contains(r.Name) || Only.Contains(r.Kind)).Select(r => r.Id).ToArray();
            { int fi = Array.IndexOf(args, "--files"); if (fi > 0 && fi + 1 < args.Length) Files = args[fi + 1].Split(','); }
            if (which == "prints") return Prints(args, store, recipesDir, original, outRoot, write, verbose);
            if (which == "rebuilds") return Rebuilds(args, recipesDir, original["mp2"], write);
            int failed = 0, ran = 0;
            // all: every edition that ships (the 12-11 discs once their edition files are written); new: the 12-11 discs
            bool Ships(Spec s) => !s.New || File.Exists(Path.Combine(recipesDir, "editions", s.Game, s.Edition + ".json"));
            foreach (Spec spec in Specs.Where(s => (which == "all" && Ships(s)) || (which == "new" && s.New) || which == s.Game + "/" + s.Edition))
            {
                string disc = Arg(spec.DiscArg, Path.Combine(prime, spec.DiscDefault));
                Console.WriteLine($"  == {spec.Game}/{spec.Edition}: {spec.Title} ({disc}) vs the original ({original[spec.Game]})");
                if (!File.Exists(disc) || !File.Exists(original[spec.Game]))
                {
                    Console.WriteLine("    [SKIP] a disc image is missing");
                    continue;
                }
                ran++;
                failed += Edition(spec, disc, original[spec.Game], store, recipesDir, Path.Combine(outRoot, spec.Game + "-" + spec.Edition), write, verbose, outRoot) ? 0 : 1;
            }
            Console.WriteLine($"  SUMMARY: {ran - failed}/{ran} editions {(write ? "written" : Measure ? "measured" : "PASS")}; output {outRoot}");
            return failed == 0 ? 0 : 1;
        }

        static bool Edition(Spec spec, string disc, string originalDisc, RecipeStore store, string recipesDir, string outDir, bool write, bool verbose, string outRoot)
        {
            List<ImportRecipe> recipes = store.ForGame(spec.Game).Where(r => Only == null || Only.Contains(r.Id) || Only.Contains(r.Name)).ToList();
            string edOut = Path.Combine(outDir, "edition");
            if (Directory.Exists(edOut)) Directory.Delete(edOut, true);
            var progress = new Quiet { Verbose = verbose };

            // 1. the original disc, as the app imports it (once per run)
            var sw = Stopwatch.StartNew();
            if (!Originals.TryGetValue(spec.Game, out (string Dir, ImportReport Report) o))
            {
                string dir = Path.Combine(outRoot, "original-" + spec.Game);
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
                o = Originals[spec.Game] = (dir, new ImportService(dir, store).Import(spec.Game, originalDisc, progress, default, Only));
            }
            string origOut = o.Dir;
            ImportReport orig = o.Report;
            Console.WriteLine($"    original: {orig.Items.Count(i => i.Status == ItemImportStatus.Complete)}/{orig.Items.Count} in {sw.Elapsed.TotalSeconds:0} s");

            // 2. the edition's disc through a candidate edition that vouches for every item (the file hashes read from it)
            var files = new List<(string Name, string Sha1, string EditionSha1)>();
            using var discStream = File.OpenRead(disc);
            using IFileSource raw = DiscImage.Open(discStream);
            // a disc carrying the game's own id is tried under a stand-in id (else the import would use the recipes' hashes)
            bool standIn = ImportService.IsGameDisc(spec.Game, raw.GameId);
            string prefix = standIn ? "EDTN" : spec.DiscPrefix;
            Console.WriteLine($"    disc id {raw.GameId} rev {DiscImage.RevisionOf(raw)}{(standIn ? " (the game's own id: read as a stand-in edition)" : "")}");
            // --measure on the other Corruption discs: try the names the US Corruption disc keeps files under (its edition's
            // "editionName"s), so a file stored under another name isn't counted as missing
            var aliases = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            string corr = Path.Combine(recipesDir, "editions", "mp3", "corruption.json");
            if (spec.Game == "mp3" && spec.RecipeFolder == "MP3/" && File.Exists(corr))
            {
                using var jd = System.Text.Json.JsonDocument.Parse(File.ReadAllText(corr));
                foreach (var f in jd.RootElement.GetProperty("files").EnumerateArray())
                    if (f.TryGetProperty("editionName", out var en)) aliases[f.GetProperty("name").GetString()!] = en.GetString()!;
            }
            // songs a later disc keeps under another name (its own mix; labelled below): Echoes' Dark Trooper is
            // Audio/zonbihei-japan32.dsp on the Japanese and Trilogy discs (Europe has the US file)
            foreach ((string game, string from, string to) in SongRenames)
                if (game == spec.Game && !raw.Contains(spec.DiscFolder + from) && raw.Contains(spec.DiscFolder + to)) aliases[from] = to;
            using (IFileSource src = new EditionSource(raw, spec.DiscFolder, spec.RecipeFolder, aliases))
            {
                var kinds = new ImportService(edOut, store);
                foreach (ImportRecipe r in recipes)
                {
                    foreach ((string path, string sha1) in kinds.SourcesOf(r))
                    {
                        if (files.Any(f => f.Name.Equals(path, StringComparison.OrdinalIgnoreCase) && f.Sha1 == sha1)) continue;
                        string ed = src.Contains(path) ? Sha1(src.ReadFile(path)) : "";
                        files.Add((path, sha1, ed));
                        if (ed.Length == 0)
                        {
                            Console.WriteLine($"    {path}: not on the {spec.Title} disc");
                            if (Measure)
                            {
                                string stem = Path.GetFileNameWithoutExtension(path);
                                stem = stem.Substring(0, Math.Min(6, stem.Length));
                                foreach (string p in raw.Paths.Where(p => Path.GetFileName(p).StartsWith(stem, StringComparison.OrdinalIgnoreCase)).Take(12))
                                    Console.WriteLine($"        on the disc: {p} ({raw.Length(p)} bytes)");
                            }
                        }
                        else if (Measure && ed != sha1) Console.WriteLine($"    file differs: {path} ({src.Length(path)} bytes)");
                    }
                }
            }
            var candidate = Build(spec, files.Where(f => f.EditionSha1.Length > 0), recipes.Select(r => r.Id), prefix, aliases);
            var svc = new ImportService(edOut, store);
            svc.Editions.Clear();
            svc.Editions.Add(ImportEdition.Parse(spec.Game + "/" + spec.Edition, candidate));
            sw.Restart();
            ImportReport ed1 = standIn ? svc.Import(spec.Game, new StandIn(raw, prefix + "01"), progress, default, Only) : svc.Import(spec.Game, disc, progress, default, Only);
            Console.WriteLine($"    {spec.Edition}: {ed1.Items.Count(i => i.Status == ItemImportStatus.Complete)}/{ed1.Items.Count} in {sw.Elapsed.TotalSeconds:0} s");

            // 3. the items both discs make the same
            var same = new List<string>();
            foreach (ImportRecipe r in recipes)
            {
                string a = Path.Combine(origOut, r.Kind, r.Name), b = Path.Combine(edOut, r.Kind, r.Name);
                string? diff = orig.Items.First(i => i.Id == r.Id).Status != ItemImportStatus.Complete ? "the original disc didn't make it"
                    : ed1.Items.First(i => i.Id == r.Id).Status != ItemImportStatus.Complete ? ed1.Items.First(i => i.Id == r.Id).Message
                    : CompareDirs(a, b, r.Id);
                if (diff == null) same.Add(r.Id);
                Console.WriteLine($"    {(diff == null ? "SAME" : "DIFF")} {r.Id}{(diff == null ? "" : ": " + diff)}");
                if (Measure && diff != null && Directory.Exists(a) && Directory.Exists(b)) DiffDetail(a, b);
            }
            Console.WriteLine($"    {same.Count}/{recipes.Count} identical");
            // songs that this disc makes but that come out different (its own mix or encoding): made from this disc and
            // labelled (owner 2026-12-11 songs pick "Import, labelled"): the song list shows e.g. "bryyo (europe mix)"
            var labelled = recipes.Where(r => r.Kind == "tracks" && !same.Contains(r.Id)
                    && ed1.Items.First(i => i.Id == r.Id).Status == ItemImportStatus.Complete)
                .ToDictionary(r => r.Id, r => MixLabel(spec));
            foreach (string id in labelled.Keys) Console.WriteLine($"    LABELLED {id}: \"{labelled[id]}\"");
            // a disc is taken for a group only when it makes ALL of it (owner 2026-10-07: "only accepts a disc for each
            // grouping of imports for a game that it can grab the full group from"; Echoes' multiplayer arenas + music
            // come from the GameCube disc)
            var whole = new List<string>(labelled.Keys);
            foreach (IGrouping<string, ImportRecipe> grp in recipes.GroupBy(Group))
            {
                bool all = grp.All(r => same.Contains(r.Id));
                if (all) whole.AddRange(grp.Select(r => r.Id));
                Console.WriteLine($"    group {grp.Key}: {grp.Count(r => same.Contains(r.Id))}/{grp.Count()} identical"
                    + (all ? "" : $" -> needs {spec.Game}'s own disc (the whole group must come out the same)"));
            }

            string path1 = Path.Combine(recipesDir, "editions", spec.Game, spec.Edition + ".json");
            if (Measure) return true;
            if (write)
            {
                // only the files the identical items read
                var used = new HashSet<(string, string)>();
                var kinds = new ImportService(edOut, store);
                foreach (ImportRecipe r in recipes.Where(r => whole.Contains(r.Id)))
                    foreach ((string p, string h) in kinds.SourcesOf(r)) used.Add((p.ToLowerInvariant(), h));
                Directory.CreateDirectory(Path.GetDirectoryName(path1)!);
                File.WriteAllText(path1, Build(spec, files.Where(f => used.Contains((f.Name.ToLowerInvariant(), f.Sha1))), whole, null, aliases, labelled));
                Console.WriteLine($"    wrote {path1}");
                return true;
            }

            // 4. check: the shipped edition lists exactly the identical items, and an import through it makes those and
            // refuses the rest
            if (!File.Exists(path1)) { Console.WriteLine($"    FAIL: no {path1} (run with --write)"); return false; }
            ImportEdition shipped = ImportEdition.Parse(spec.Game + "/" + spec.Edition, File.ReadAllText(path1));
            // --only: the check covers just those items (a disc checked group by group where there is little room for the output)
            var listedHere = shipped.Items.Where(id => Only == null || recipes.Any(r => r.Id == id)).ToList();
            var extra = listedHere.Except(whole).ToList();
            var missing = whole.Except(shipped.Items).ToList();
            foreach (string id in labelled.Keys.Where(id => !shipped.Labelled.ContainsKey(id) && shipped.Items.Contains(id)))
            { extra.Add(id); Console.WriteLine($"    FAIL {id}: comes out different but the edition doesn't label it"); }
            var partial = recipes.GroupBy(Group).Where(g => g.Any(r => shipped.Items.Contains(r.Id)) && !g.All(r => shipped.Items.Contains(r.Id)))
                .Select(g => g.Key).ToList();
            if (extra.Count > 0) Console.WriteLine($"    FAIL: the edition lists {String.Join(", ", extra)}, whose group no longer comes out the same");
            if (partial.Count > 0) Console.WriteLine($"    FAIL: the edition lists part of group(s) {String.Join(", ", partial)}");
            if (missing.Count > 0) Console.WriteLine($"    NOTE: now identical but not listed (run --write): {String.Join(", ", missing)}");
            // with every edition loaded (as the app has them), this disc is read through this edition and no other
            string? picked;
            using (Stream ps = File.OpenRead(disc)) using (IFileSource pd = DiscImage.Open(ps))
                picked = new ImportService(Path.Combine(outDir, "pick"), store).EditionOf(spec.Game, pd);
            if (picked == null && shipped.Identity) Console.WriteLine("    picker: the app reads it as the game's own disc (this edition changes nothing: same files)");
            else if (picked != shipped.Id) { extra.Add("(picker)"); Console.WriteLine($"    FAIL: the app reads this disc as {picked ?? "the game's own disc"}, not {shipped.Id}"); }
            else Console.WriteLine($"    picker: the app reads it as {picked}");
            string chkOut = Path.Combine(outDir, "check");
            if (Directory.Exists(chkOut)) Directory.Delete(chkOut, true);
            var chk = new ImportService(chkOut, store);
            chk.Editions.Clear();
            chk.Editions.Add(shipped);
            ImportReport rep = chk.Import(spec.Game, disc, progress, default, Only);
            int bad = 0;
            foreach (ImportItemInfo i in rep.Items)
            {
                bool listed = shipped.Items.Contains(i.Id);
                bool ok = listed ? i.Status == ItemImportStatus.Complete && (shipped.Labelled.ContainsKey(i.Id)
                        ? File.Exists(Path.Combine(chkOut, i.Kind, i.Name, MphRecomp.PrimeMusic.TrackCatalog.LabelFile))
                        : CompareDirs(Path.Combine(origOut, i.Kind, i.Name), Path.Combine(chkOut, i.Kind, i.Name), i.Id) == null)
                    : i.Status == ItemImportStatus.HashMismatch;
                if (!ok) { bad++; Console.WriteLine($"    FAIL {i.Id}: {i.Status} {i.Message}"); }
            }
            bool pass = extra.Count == 0 && partial.Count == 0 && bad == 0;
            Console.WriteLine($"    {(pass ? "PASS" : "FAIL")}: {listedHere.Count} items made from {spec.Title}, {rep.Items.Count - listedHere.Count} refused (need the original disc)");
            return pass;
        }

        // -importeditions prints [--write]: the output prints of the maps and hunters (Core Import/OutputPrints.cs) from each
        // game's canonical disc (--mp1 USA 1.0, --mp2 USA, --mp3 Trilogy USA). Check: recipes/prints/<game>/outputs.json must
        // hold exactly today's prints at today's stamps (a recipe or importer change makes a print stale: run --write).
        // -importeditions rebuilds [--write]: the USA collision of the rooms later Echoes discs re-cut (Sidehopper Station,
        // Spires), as a table of references into the later disc's own room (Import/Retro/CollisionRebuild.cs). --write makes
        // recipes/rebuilds/mp2/collision.json from the USA disc and the first later disc; the check rebuilds the USA
        // collision from every later disc found and compares it bit for bit (and a USA disc must be left alone).
        static int Rebuilds(string[] args, string recipesDir, string usaDisc, bool write)
        {
            string Arg(string k, string d) { int i = Array.IndexOf(args, k); return i > 0 && i + 1 < args.Length ? args[i + 1] : d; }
            var later = new List<(string Name, string Disc, string Folder)>
            {
                ("japan", Arg("--mp2-japan", Dump("EchoesJapan", ".iso")), ""),
                ("trilogy", Arg("--trilogy", Path.Combine(Path.GetDirectoryName(usaDisc)!, "trilogy.rvz")), "MP2/"),
                ("trilogy-europe", Arg("--trilogy-europe", Dump("TrilogyEurope", ".rvz")), "MP2/"),
                ("europe", Arg("--mp2-europe", Path.Combine(Path.GetDirectoryName(usaDisc)!, "echoes_europe.rvz")), ""),
            };
            var rooms = MphRecomp.Arenas.EchoesArena.All.Where(d => d.Key is "M01_SidehopperStation" or "M02_Spires").ToList();
            static MphRecomp.Import.Retro.Pak Metroid6(string disc, string folder)
            {
                using IFileSource d = DiscImage.Open(disc);
                string path = d.Paths.First(p => p.StartsWith(folder, StringComparison.OrdinalIgnoreCase) && p.EndsWith("Metroid6.pak", StringComparison.OrdinalIgnoreCase)
                    && (folder.Length > 0 || !p.Contains('/')));
                return new MphRecomp.Import.Retro.Pak(d.ReadFile(path), "Metroid6.pak");
            }
            static (MphRecomp.Import.Retro.Mrea.Collision Col, float[] Geo) Room(MphRecomp.Import.Retro.Pak pak, uint mrea)
            {
                var m = MphRecomp.Import.Retro.Mrea.Read(pak.Get(mrea));
                return (m.ReadCollision(), m.ReadGeometry().Positions);
            }
            Console.WriteLine($"  == rebuilds: USA {usaDisc}");
            if (!File.Exists(usaDisc)) { Console.WriteLine("    [SKIP] the USA disc is missing"); return 1; }
            var usaPak = Metroid6(usaDisc, "");
            var usa = rooms.ToDictionary(d => d.Key, d => Room(usaPak, d.Mrea));
            string file = Path.Combine(recipesDir, MphRecomp.Import.Retro.CollisionRebuild.Folder, "mp2", MphRecomp.Import.Retro.CollisionRebuild.File);
            var tables = File.Exists(file) && !write ? MphRecomp.Import.Retro.CollisionRebuild.Parse(File.ReadAllText(file)) : new Dictionary<string, MphRecomp.Import.Retro.CollisionRebuild.Table>();
            int bad = 0, seen = 0;
            foreach ((string name, string disc, string folder) in later)
            {
                if (!File.Exists(disc)) { Console.WriteLine($"    [SKIP] {name}: {disc} is missing"); continue; }
                seen++;
                var pak = Metroid6(disc, folder);
                foreach (var d in rooms)
                {
                    var (col, geo) = Room(pak, d.Mrea);
                    string h = MphRecomp.Import.Retro.CollisionRebuild.Hash(col);
                    if (!tables.TryGetValue(d.Key, out var tab))
                    {
                        if (!write) { bad++; Console.WriteLine($"    FAIL {d.Key}: no table (run --write)"); continue; }
                        tab = MphRecomp.Import.Retro.CollisionRebuild.Make(usa[d.Key].Col, col, geo);
                        tables[d.Key] = tab;
                        Console.WriteLine($"    made {d.Key} from {name}: {tab.Added.Count} added triangles, order {tab.Order.Split(' ').Length} parts");
                    }
                    else if (!tab.From.Contains(h))
                    {
                        if (write && h != tab.Usa) { tab.From = tab.From.Append(h).ToArray(); Console.WriteLine($"    {d.Key}: {name} has another collision; added"); }
                        else if (h != tab.Usa) { bad++; Console.WriteLine($"    FAIL {d.Key}: {name}'s collision {h[..8]} is not in the table"); continue; }
                    }
                    var rebuilt = h == tab.Usa ? col : MphRecomp.Import.Retro.CollisionRebuild.Apply(tab, col, geo);
                    bool same = MphRecomp.Import.Retro.CollisionRebuild.Hash(rebuilt) == tab.Usa;
                    if (!same) bad++;
                    Console.WriteLine($"    {(same ? "SAME" : "FAIL")} {d.Key} from {name}: {col.TriangleCount} -> {rebuilt.TriangleCount} triangles{(h == tab.Usa ? " (already the USA collision)" : "")}");
                }
            }
            foreach (var d in rooms)
            {
                if (!tables.TryGetValue(d.Key, out var tab)) continue;
                bool usaOk = MphRecomp.Import.Retro.CollisionRebuild.Hash(usa[d.Key].Col) == tab.Usa;
                if (!usaOk) bad++;
                Console.WriteLine($"    {(usaOk ? "SAME" : "FAIL")} {d.Key} on the USA disc: {(usaOk ? "left alone" : "the table's USA hash does not match the USA disc")}");
            }
            if (seen == 0) { bad++; Console.WriteLine("    FAIL no later disc found"); }
            if (write && bad == 0)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(file, MphRecomp.Import.Retro.CollisionRebuild.Write(tables.Select(kv => (kv.Key, kv.Value))));
                Console.WriteLine($"    wrote {file}");
            }
            Console.WriteLine($"  SUMMARY rebuilds: {(bad == 0 ? "PASS" : bad + " FAIL")}{(write && bad == 0 ? " (written)" : "")}");
            return bad == 0 ? 0 : 1;
        }

        static string[] Files = Array.Empty<string>();

        static int Prints(string[] args, RecipeStore store, string recipesDir, Dictionary<string, string> original, string outRoot, bool write, bool verbose)
        {
            int bad = 0;
            foreach (string game in new[] { "mp1", "mp2", "mp3" })
            {
                string disc = original[game];
                Console.WriteLine($"  == prints {game}: {disc}");
                if (!File.Exists(disc)) { Console.WriteLine("    [SKIP] the disc image is missing"); continue; }
                string dir = Path.Combine(outRoot, "prints-" + game);
                if (Directory.Exists(dir)) Directory.Delete(dir, true);
                var only = store.ForGame(game).Where(r => OutputPrints.Kinds.Contains(r.Kind)).Select(r => r.Id).ToArray();
                var svc = new ImportService(dir, store);
                ImportReport rep = svc.Import(game, disc, new Quiet { Verbose = verbose }, default, only);
                var now = new List<(string, OutputPrints.Entry)>();
                foreach (ImportItemInfo i in rep.Items)
                {
                    ImportRecipe r = store.All.First(x => x.Id == i.Id);
                    if (i.Status != ItemImportStatus.Complete || i.Print.Length == 0) { bad++; Console.WriteLine($"    FAIL {i.Id}: {i.Status} {i.Message}"); continue; }
                    now.Add((i.Id, new OutputPrints.Entry(r.Sha1 + ":" + ImporterVersions.For(r.Kind), i.PrintFiles, i.Print, OutputPrints.Platform)));
                    // --files <id,id>: each file as the print takes it, to compare with a device log's "import <id>: file" lines
                    if (Files.Contains(i.Id))
                        foreach ((string f, string sha1) in OutputPrints.FileHashes(Path.Combine(dir, r.Kind, r.Name))) Console.WriteLine($"    {i.Id}: file {f} {sha1}");
                }
                string file = Path.Combine(recipesDir, OutputPrints.Folder, game, OutputPrints.File);
                bad += AcceptedPrints(game, store, args, original, dir, outRoot, now);
                string text = OutputPrints.Write(now);
                if (write)
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                    File.WriteAllText(file, text);
                    Console.WriteLine($"    wrote {file}: {now.Count} items");
                    continue;
                }
                OutputPrints shipped = File.Exists(file) ? OutputPrints.Parse(File.ReadAllText(file)) : new OutputPrints();
                foreach ((string id, OutputPrints.Entry e) in now)
                {
                    if (!shipped.Items.TryGetValue(id, out OutputPrints.Entry? s)) { bad++; Console.WriteLine($"    FAIL {id}: no print (run --write)"); }
                    else if (s.Stamp != e.Stamp) { bad++; Console.WriteLine($"    FAIL {id}: stale print (recipe or importer changed; run --write)"); }
                    else if (s.Made != e.Made) { bad++; Console.WriteLine($"    FAIL {id}: printed on {s.Made}, checked on {e.Made}"); }
                    else if (!s.Also.OrderBy(x => x).SequenceEqual(e.Also.OrderBy(x => x))) { bad++; Console.WriteLine($"    FAIL {id}: the other discs' accepted prints changed (run --write)"); }
                    else if (s.Print != e.Print) { bad++; Console.WriteLine($"    FAIL {id}: the USA disc now makes {e.Files} files, print {e.Print[..8]}; shipped {s.Files}, {s.Print[..8]}"); }
                }
                foreach (string id in shipped.Items.Keys.Except(now.Select(n => n.Item1))) { bad++; Console.WriteLine($"    FAIL {id}: printed but not made"); }
                Console.WriteLine($"    {now.Count} items printed");
            }
            Console.WriteLine($"  SUMMARY prints: {(bad == 0 ? "PASS" : bad + " FAIL")}{(write ? " (written)" : "")}");
            return bad == 0 ? 0 : 1;
        }

        // the accepted items' prints from every other disc at hand, added to their entries ("also"). Only the accepted files
        // may differ from the USA disc's; no disc at hand is a failure, so --write can't quietly drop the accepted version
        static int AcceptedPrints(string game, RecipeStore store, string[] args, Dictionary<string, string> original, string usaDir, string outRoot,
            List<(string Id, OutputPrints.Entry E)> now)
        {
            int bad = 0;
            foreach (string id in Accepted.Select(a => a.Item).Distinct())
            {
                int at = now.FindIndex(n => n.Id == id);
                if (at < 0) continue;
                var also = new SortedSet<string>(StringComparer.Ordinal);
                int discs = 0;
                foreach (Spec spec in Specs.Where(s => s.Game == game))
                {
                    int ai = Array.IndexOf(args, spec.DiscArg);
                    string disc = ai > 0 && ai + 1 < args.Length ? args[ai + 1] : Path.Combine(Path.GetDirectoryName(original[game])!, spec.DiscDefault);
                    if (!File.Exists(disc)) { Console.WriteLine($"    {id}: no {spec.Title} disc at hand"); continue; }
                    string dir = Path.Combine(outRoot, "accepted-" + game + "-" + spec.Edition);
                    if (Directory.Exists(dir)) Directory.Delete(dir, true);
                    var svc = new ImportService(dir, store);
                    svc.Prints.Items.Remove(id);   // made even where the shipped print doesn't know it yet
                    ImportItemInfo i = svc.Import(game, disc, new Quiet(), default, new[] { id }).Items.First(x => x.Id == id);
                    string[] kn = id.Split('/');
                    string? diff = i.Status != ItemImportStatus.Complete ? $"{i.Status} {i.Message}"
                        : CompareDirs(Path.Combine(usaDir, kn[0], kn[1]), Path.Combine(dir, kn[0], kn[1]), id);
                    if (diff != null) { bad++; Console.WriteLine($"    FAIL {id} from {spec.Title}: {diff}"); continue; }
                    discs++;
                    if (i.Print != now[at].E.Print) also.Add(i.Print);
                    Console.WriteLine($"    {id} from {spec.Title}: print {i.Print[..8]}");
                }
                if (discs == 0) { bad++; Console.WriteLine($"    FAIL {id}: no other disc to print its accepted version from"); }
                now[at] = (id, now[at].E with { Also = also.ToArray() });
            }
            return bad;
        }

        // a game's import groups: its arm cannons, its HD models, its multiplayer data (Echoes' arenas + their music);
        // each Prime song is its own (owner 2026-10-14: songs import and delete one at a time, docs/PRIME_MUSIC.md)
        static string Group(ImportRecipe r) => r.Kind is "arenas" or "music" ? "multiplayer" : r.Kind == "tracks" ? r.Id : r.Kind;

        // a labelled song's mark: which disc's mix it is
        static string MixLabel(Spec spec) => spec.Edition switch
        {
            "usrev1" => "Rev 1 mix",
            "usrev2" => "Rev 2 mix",
            "korea" => "Korea mix",
            "japan" => "Japan mix",
            "europe" => "Europe mix",
            "trilogy" => "Trilogy mix",
            "trilogy-europe" => "Trilogy Europe mix",
            "corruption" => "Corruption mix",
            "corruption-europe" => "Corruption Europe mix",
            "corruption-japan" => "Corruption Japan mix",
            _ => spec.Edition + " mix",
        };

        static string Build(Spec spec, IEnumerable<(string Name, string Sha1, string EditionSha1)> files, IEnumerable<string> items, string? prefix = null,
            IReadOnlyDictionary<string, string>? aliases = null, IReadOnlyDictionary<string, string>? labelled = null)
        {
            static string Q(string s) => "\"" + s.Replace("\\", "\\\\").Replace("\"", "\\\"") + "\"";
            var sb = new StringBuilder();
            sb.Append("{\n");
            sb.Append($"  \"game\": {Q(spec.Game)},\n  \"title\": {Q(spec.Title)},\n  \"platform\": {Q(spec.Platform)},\n");
            sb.Append($"  \"discPrefixes\": [ {Q(prefix ?? spec.DiscPrefix)} ],\n");
            // a disc carrying the game's own id is told apart by its header revision (not on a measuring stand-in)
            if (prefix == null && spec.Revision >= 0) sb.Append($"  \"revisions\": [ {spec.Revision} ],\n");
            sb.Append($"  \"discFolder\": {Q(spec.DiscFolder)},\n  \"recipeFolder\": {Q(spec.RecipeFolder)},\n");
            sb.Append($"  \"extensions\": [ {String.Join(", ", spec.Extensions.Select(Q))} ],\n");
            sb.Append("  \"files\": [\n");
            sb.Append(String.Join(",\n", files.OrderBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ThenBy(f => f.Sha1, StringComparer.Ordinal)
                .Select(f => $"    {{ \"name\": {Q(f.Name)}, \"sha1\": {Q(f.Sha1)}, \"editionSha1\": {Q(f.EditionSha1)}"
                    + (aliases != null && aliases.TryGetValue(f.Name, out string? al) ? $", \"editionName\": {Q(al)}" : "") + " }")));
            sb.Append("\n  ],\n  \"items\": [\n");
            sb.Append(String.Join(",\n", items.OrderBy(i => i, StringComparer.Ordinal).Select(i => "    " + Q(i))));
            sb.Append("\n  ]");
            if (labelled is { Count: > 0 })
                sb.Append(",\n  \"labelled\": {\n" + String.Join(",\n", labelled.OrderBy(l => l.Key, StringComparer.Ordinal).Select(l => $"    {Q(l.Key)}: {Q(l.Value)}")) + "\n  }");
            sb.Append("\n}\n");
            return sb.ToString();
        }

        // null when both folders hold the same files with the same bytes
        static string? CompareDirs(string a, string b, string item = "")
        {
            if (!Directory.Exists(a) || !Directory.Exists(b)) return "folder missing";
            // every file under the item, subfolders too (2026-12-07: Main Quarry's prime1_fx/*.wav were not compared)
            var fa = Directory.GetFiles(a, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(a, f)).OrderBy(f => f, StringComparer.Ordinal).ToList();
            var fb = Directory.GetFiles(b, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(b, f)).OrderBy(f => f, StringComparer.Ordinal).ToList();
            if (!fa.SequenceEqual(fb)) return $"file lists differ ({fa.Count} vs {fb.Count})";
            var diff = fa.Where(f => !File.ReadAllBytes(Path.Combine(a, f!)).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(b, f!)))).ToList();
            foreach (string f in diff.Where(f => Accepted.Contains((item, f))).ToList())
            {
                diff.Remove(f);
                Console.WriteLine($"    ACCEPTED {item}: {f} is this disc's own (owner 2026-12-25)");
            }
            return diff.Count == 0 ? null : $"{diff.Count} file(s) differ: {String.Join(", ", diff.Take(3))}";
        }

        // --measure: each differing file of an item, with both sizes and how many bytes differ (same length) -- the size
        // of what would have to change to make the edition's copy the original's
        static void DiffDetail(string a, string b)
        {
            var fa = Directory.GetFiles(a, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(a, f)).ToHashSet(StringComparer.Ordinal);
            var fb = Directory.GetFiles(b, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(b, f)).ToHashSet(StringComparer.Ordinal);
            foreach (string f in fa.Except(fb).OrderBy(f => f, StringComparer.Ordinal)) Console.WriteLine($"        only original: {f}");
            foreach (string f in fb.Except(fa).OrderBy(f => f, StringComparer.Ordinal)) Console.WriteLine($"        only edition: {f}");
            foreach (string f in fa.Intersect(fb).OrderBy(f => f, StringComparer.Ordinal))
            {
                byte[] x = File.ReadAllBytes(Path.Combine(a, f)), y = File.ReadAllBytes(Path.Combine(b, f));
                if (x.AsSpan().SequenceEqual(y)) continue;
                int n = 0, first = -1;
                for (int i = 0; i < Math.Min(x.Length, y.Length); i++) if (x[i] != y[i]) { n++; if (first < 0) first = i; }
                Console.WriteLine($"        {f}: {x.Length} vs {y.Length} bytes, {n} of the common bytes differ (first at {first})");
            }
        }

        static string Sha1(byte[] b) => Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(b)).ToLowerInvariant();
    }
}
