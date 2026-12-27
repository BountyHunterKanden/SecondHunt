using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json.Nodes;
using MphRecomp.Import;
using MphRecomp.Import.Disc;

namespace MphRead
{
    // -trophyimporttest <folder of accepted bodies> --disc <Brawl disc: .rvz .iso .wbfs, or a folder with toy/fig> --out <folder>
    // The app's own IMPORT GAMES run (ImportService, the embedded recipes) for the HD Brawl hunters, each made body against
    // the accepted one: body.bin (TrophyRecipeTool.Compare), body.cfg, body.brres and every texture's pixels, and that it
    // loads as the app loads it. Then a disc whose trophy file isn't the one the recipe was made on: refused.
    internal static class TrophyImportTest
    {
        // where two material files say different things (numbers as floats)
        static string? Differs(JsonNode? a, JsonNode? b, string at)
        {
            if (a is JsonArray x && b is JsonArray y) return x.Count != y.Count ? $"{at}: {x.Count} / {y.Count}" : Enumerable.Range(0, x.Count).Select(i => Differs(x[i], y[i], $"{at}[{i}]")).FirstOrDefault(d => d != null);
            if (a is JsonObject p && b is JsonObject q)
            {
                string? key = p.Select(k => k.Key).Union(q.Select(k => k.Key)).FirstOrDefault(k => p.ContainsKey(k) != q.ContainsKey(k));
                return key != null ? $"{at}.{key} on one side only" : p.Select(k => Differs(k.Value, q[k.Key], $"{at}.{k.Key}")).FirstOrDefault(d => d != null);
            }
            if (a is null || b is null) return a is null && b is null ? null : at;
            string s = a.ToJsonString(), t = b.ToJsonString();
            if (s == t) return null;
            return double.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, out double u) && double.TryParse(t, System.Globalization.CultureInfo.InvariantCulture, out double v) && Math.Abs(u - v) < 1e-6 ? null : $"{at}: {s} / {t}";
        }

        public static int Run(string[] args)
        {
            string Arg(string k) { int i = Array.IndexOf(args, k); return i > 0 && i + 1 < args.Length ? Path.GetFullPath(args[i + 1]) : throw new ArgumentException(k); }
            string root = Path.GetFullPath(args[1]), outRoot = Arg("--out"), disc = Arg("--disc");
            RecipeStore store = RecipeStore.Embedded();
            List<ImportRecipe> items = store.ForGame("ssbb").Where(r => r.Kind == "bodies" && (Array.IndexOf(args, "--only") is int o and > 0 ? args[o + 1].Split(',').Contains(r.Name) : true)).ToList();
            if (items.Any(r => r.OptStr("ds") != null) && !ToolPaths.UseDesktopExtraction()) return 1;
            var svc = new ImportService(outRoot, store);
            ImportReport Go(string from)
            {
                using IFileSource src = Directory.Exists(from) ? new FolderSource(from) : DiscImage.Open(from);
                return svc.Import("ssbb", src, null, default, items.Select(r => r.Id).ToList());
            }
            var clock = System.Diagnostics.Stopwatch.StartNew();
            ImportReport rep = Go(disc);
            Console.WriteLine($"imported {items.Count} from {disc} in {clock.ElapsedMilliseconds} ms");
            int bad = 0;
            void Check(bool ok, string what) { Console.WriteLine($"  {(ok ? "PASS" : "FAIL")} {what}"); if (!ok) bad++; }
            foreach (ImportItemInfo it in rep.Items)
            {
                Console.WriteLine($"{it.Id}: {it.Status} {it.Message}");
                Check(it.Status == ItemImportStatus.Complete, "imported");
                if (it.Status != ItemImportStatus.Complete) continue;
                string a = Path.Combine(root, it.Name), b = Path.Combine(outRoot, "bodies", it.Name);
                if (!Directory.Exists(a)) { Check(false, "an accepted body to compare with"); continue; }
                Check(TrophyRecipeTool.SameBody(File.ReadAllBytes(Path.Combine(a, "body.bin")), File.ReadAllBytes(Path.Combine(b, "body.bin"))), "body.bin");
                Check(File.ReadAllLines(Path.Combine(a, "body.cfg")).SequenceEqual(File.ReadAllLines(Path.Combine(b, "body.cfg"))), "body.cfg");
                if (File.Exists(Path.Combine(a, "body.gx.json")))
                {
                    var x = JsonNode.Parse(File.ReadAllText(Path.Combine(a, "body.gx.json")))!["materials"]; var y = JsonNode.Parse(File.ReadAllText(Path.Combine(b, "body.gx.json")))!["materials"];
                    string? diff = Differs(x, y, "");
                    Check(diff == null, $"body.gx.json{(diff == null ? "" : ": " + diff)}");
                    Check(!File.Exists(Path.Combine(b, "body.brres")), "no trophy file left behind");
                }
                else Check(File.ReadAllBytes(Path.Combine(a, "body.brres")).AsSpan().SequenceEqual(File.ReadAllBytes(Path.Combine(b, "body.brres"))), "body.brres");
                string[] pa = Directory.GetFiles(a, "*.png").Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal).ToArray(), pb = Directory.GetFiles(b, "*.png").Select(f => Path.GetFileName(f)!).Order(StringComparer.Ordinal).ToArray();
                Check(pa.SequenceEqual(pb), $"{pa.Length} textures ({pb.Length} made{(pa.SequenceEqual(pb) ? "" : ": " + string.Join(" ", pa.Except(pb)) + " / " + string.Join(" ", pb.Except(pa)))})");
                foreach (string n in pa.Intersect(pb))
                {
                    byte[] x = PngOut.Read(Path.Combine(a, n), out int w, out int h), y = PngOut.Read(Path.Combine(b, n), out int w2, out int h2);
                    int most = w == w2 && h == h2 ? 0 : 255; long off = 0, sum = 0, far = 0;
                    if (most == 0) for (int i = 0; i < x.Length; i++) { int d = Math.Abs(x[i] - y[i]); if (d > 0) off++; if (d > 2) far++; sum += d; most = Math.Max(most, d); }
                    // (painted from trophy textures that the app decodes a value apart from the accepted copies)
                    Check(most <= 1 || (n.StartsWith("alt_") || n is "weavel_t.png" or "weavel_g.png") && far < x.Length * (n == "weavel_g.png" ? 0.004 : 0.002), $"{n} {w}x{h}: {off} of {x.Length} values differ, {far} by more than 2, {most} at most, mean {(double)sum / x.Length:F4}");
                }
                // the painters alone: from the accepted copies of the trophy's textures, so only the painting can differ
                ImportRecipe made = items.First(r => r.Name == it.Name);
                if ((made.OptStr("form") ?? made.OptStr("paint")) is "Noxus" or "WeavelTurret" or "WeavelBody")
                    foreach (var p in MphRecomp.Import.BrawlBody.AltTextures.Paint(made.OptStr("form") ?? made.Str("paint"), n =>
                    {
                        byte[] px = PngOut.Read(Path.Combine(a, n + ".png"), out int w, out int h);
                        return new MphRecomp.Import.Brawl.BrawlTexture(n, w, h, 6, px);
                    }))
                    {
                        byte[] x = PngOut.Read(Path.Combine(a, p.Name + ".png"), out _, out _);
                        int[] d = x.Zip(p.Rgba).Select(q => Math.Abs(q.First - q.Second)).ToArray();
                        Check(d.Length == p.Rgba.Length && d.Count(q => q > 1) < d.Length * 0.0001, $"{p.Name} painted from the accepted copies: {d.Count(q => q > 0)} differ, {d.Count(q => q > 1)} by more than 1, {d.Max()} at most");
                    }
                MphRecomp.Campaign.NativeBody body = MphRecomp.Campaign.NativeBody.Load(b);
                Check(body.Data.BoneCount > 0, $"loads: {body.Data.BoneCount} bones");
            }
            // another trophy in the file's place
            string fake = Path.Combine(outRoot, "wrongdisc");
            Directory.CreateDirectory(Path.Combine(fake, "effect"));
            File.WriteAllText(Path.Combine(fake, "effect", "marker.txt"), "");   // (what tells a folder is Brawl's)
            foreach (ImportRecipe r in items)
            {
                string f = Path.Combine(fake, r.Str("trophy"));
                if (File.Exists(f)) continue;
                Directory.CreateDirectory(Path.GetDirectoryName(f)!);
                using IFileSource real = Directory.Exists(disc) ? new FolderSource(disc) : DiscImage.Open(disc);
                byte[] d = real.ReadFile(r.Str("trophy"));
                d[^1] ^= 1;
                File.WriteAllBytes(f, d);
            }
            var other = new ImportService(Path.Combine(outRoot, "wrong"), store);
            using (var src = new FolderSource(fake))
            {
                foreach (ImportItemInfo it in other.Import("ssbb", src, null, default, items.Select(r => r.Id).ToList()).Items)
                    Check(it.Status != ItemImportStatus.Complete, $"{it.Name} from a changed trophy file is refused ({it.Message})");
            }
            Console.WriteLine(bad == 0 ? "PASS" : $"FAIL: {bad}");
            return bad == 0 ? 0 : 1;
        }
    }
}
