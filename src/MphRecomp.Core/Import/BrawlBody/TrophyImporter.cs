using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading;
using MphRecomp.Assets;
using MphRecomp.Import.Brawl;
using MphRecomp.Render;

namespace MphRecomp.Import.BrawlBody
{
    // The HD Brawl hunters on the user's device (a "bodies" item with "game": "ssbb"; owner 2026-12-24: in 0.7.0): the
    // trophy file off the user's own disc + the shipped recipe (TrophyRecipe) -> bodies/<Name>/ as KandenProof -hdbody wrote
    // it on the PC: body.bin, body.cfg, body.brres (the trophy's own file, for its GX programs) and its textures.
    // An alt form ("form", HdAltMaterials) gets body.gx.json and its painted textures (AltTextures) in place of body.brres.
    //   recipes/bodies/<Name>.json   game, discId, trophy (the disc file), sha1 (of it), recipe (<Name>.trophy), recipeSha1;
    //                                ds (the MPH models it also takes shapes from), form (an alt's), paint (a biped's painted texture)
    public static class TrophyImporter
    {
        public static IEnumerable<(string Path, string Sha1)> Sources(ImportRecipe r)
        {
            yield return (r.Str("trophy"), r.Str("sha1"));
        }

        static byte[] Shipped(ImportRecipe r)
        {
            string name = r.Str("recipe");
            using Stream s = typeof(TrophyImporter).Assembly.GetManifestResourceStream("recipes/bodies/" + name)
                ?? throw new FileNotFoundException($"{r.Id}: {name} is not in this app");
            var b = new byte[s.Length];
            s.ReadExactly(b);
            // (the .json names its hash, so a changed recipe makes the earlier import stale like any other)
            string sha = Convert.ToHexString(SHA1.HashData(b)).ToLowerInvariant();
            if (sha != r.Str("recipeSha1")) throw new InvalidDataException($"{r.Id}: {name} is {sha}, its .json says {r.Str("recipeSha1")}");
            return b;
        }

        public static void Run(ImportContext ctx, ImportRecipe r, string outDir, Action<float, string> progress, CancellationToken ct)
        {
            // each hunter leaves 50-300 MB of meshes and pixels behind; let go of the last one's first (14 in a row had
            // reached 1.4 GB on the Odin, too much for a small phone)
            GC.Collect();
            string path = r.Str("trophy");
            progress(0, Path.GetFileName(path));
            byte[] file = ctx.File(path);
            TrophyRecipe recipe;
            using (var ms = new MemoryStream(Shipped(r))) recipe = TrophyRecipe.Load(ms);
            BrawlResFile res = BrawlResFile.Read(file);
            TrophyMesh trophy = TrophyMesh.Read(res);
            // (its parts that are the player's own MPH: Weavel's gun, an alt form)
            foreach (string model in (r.OptStr("ds") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)) trophy.AddDs(model);
            ct.ThrowIfCancellationRequested();
            progress(0.2f, "body");
            File.WriteAllBytes(Path.Combine(outDir, "body.bin"), recipe.Build(trophy));
            File.WriteAllText(Path.Combine(outDir, "body.cfg"), recipe.Cfg);
            string brres = Path.Combine(outDir, "body.brres");
            File.WriteAllBytes(brres, file);
            Dictionary<string, BrawlTexture> textures = BrawlTextures.ReadResources(res).ToDictionary(t => t.Name, StringComparer.Ordinal);
            BrawlTexture Texture(string n) => textures.TryGetValue(n, out BrawlTexture? t) ? t : throw new InvalidDataException($"{path} lacks texture {n}");

            // the textures its materials draw with
            var names = new SortedSet<string>(StringComparer.Ordinal);
            string? form = r.OptStr("form");
            if (form == null)
            {
                List<GxMaterial> all = Mdl0Gx.Read(brres);
                foreach (string name in trophy.Materials.Concat(recipe.Groups.Select(g => g.Material)).Distinct(StringComparer.Ordinal))
                {
                    if (Mdl0Gx.Find(brres, all, name) is not GxMaterial m) continue;   // (a DS part's own)
                    foreach (var unit in GxShader.Pack(m).Units) if (unit?.Name is { Length: > 0 } n) names.Add(n);
                }
            }
            else
            {
                // an alt form: its materials as a file of their own, its painted textures, and the trophy's that they name
                JsonObject gx = HdAltMaterials.Make(form, brres);
                File.WriteAllText(Path.Combine(outDir, "body.gx.json"), gx.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
                File.Delete(brres);
                foreach (JsonNode? m in gx["materials"]!.AsArray()) foreach (JsonNode? l in m!["layers"]!.AsArray()) names.Add((string)l!["name"]!);
                if (form == "Weavel") names.Remove("alt_trail");   // (his DS trail has no triangles in the accepted body)
            }
            // (paint: a biped's own painted texture, Weavel's DS gun)
            foreach (AltTextures.Picture p in AltTextures.Paint(form ?? r.OptStr("paint") ?? "", Texture))
            {
                ct.ThrowIfCancellationRequested();
                progress(0.4f, p.Name);
                PngOut.Write(Path.Combine(outDir, p.Name + ".png"), p.Rgba, p.W, p.H);
                names.Remove(p.Name);
            }
            int done = 0;
            foreach (string n in names)
            {
                ct.ThrowIfCancellationRequested();
                progress(0.5f + 0.5f * done++ / names.Count, n);
                BrawlTexture t = Texture(n);
                var rgba = (byte[])t.Rgba.Clone();
                // GX I4 / I8: the intensity in all four channels (an alt form was accepted without)
                if (form == null && Mdl0Gx.IsIntensity(t.Format)) for (int i = 0; i < rgba.Length; i += 4) rgba[i + 3] = rgba[i];
                PngOut.Write(Path.Combine(outDir, n + ".png"), rgba, t.Width, t.Height);
            }
            progress(1, "");
        }
    }
}
