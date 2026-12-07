using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MphRecomp.Arenas.Editor;
using MphRecomp.Replay;

namespace MphRead
{
    // -mmsurvey licence: docs/MAP_EDITOR.md 9.2's safeguards without the screen. B: an import converted to blocks still
    // counts (credited, the statement asked). A: PUBLISH refuses a map with imports until the rights statement and its
    // source line are there, and asks again for a new import. C: ALLOW REMIX is off by default and needs the second
    // statement. F: licence lines (a same-name .txt beside the file), capped and cleaned, credits too; the map info card.
    // G: a remix keeps the source's credit lines. H: id's own levels refused from a .bsp (and Quake 2 / 3 / mission packs),
    // a Quake 1 level from its GPL .map allowed with the GPL notice. D: a blocked token or map id left out of the list,
    // refused by Store and not taken from a replay
    internal static class MapLicenceTest
    {
        public static void Run(string root)
        {
            int fails = 0;
            void Check(bool ok, string what)
            {
                Console.WriteLine((ok ? "  ok   " : "  FAIL ") + what);
                if (!ok) fails++;
            }
            string? Refused(MapDocument doc, string folder)
            {
                try
                {
                    MapPublish.Publish(doc, s_textures, folder);
                    return null;
                }
                catch (MapGuard.Refused r)
                {
                    return r.Message;
                }
            }
            string dir = Path.GetFullPath(Path.Combine(root, "licence"));
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
            string pub = Path.Combine(dir, "public"), spare = Path.Combine(dir, "spare");
            Directory.CreateDirectory(pub);
            Directory.CreateDirectory(spare);
            MapShare.RootOverride = dir;
            s_textures = TextureLibrary.Load();
            try
            {
                // ---- F: cleaning and caps ----
                string noisy = "CC BY 4.0\u0007 by\tJane‮\u0000 " + new string('x', 400);
                string clean = MapLicence.Clean(noisy, MapLicence.LineMax);
                Check(clean.Length <= MapLicence.LineMax && clean.All(c => !char.IsControl(c) && c != '‮') && clean.StartsWith("CC BY 4.0 by Jane "),
                    $"licence text cleaned and capped ({clean.Length} <= {MapLicence.LineMax})");
                string glb = Path.Combine(dir, "castle.glb");
                File.WriteAllBytes(glb, new byte[] { 1 });
                File.WriteAllText(Path.Combine(dir, "castle.txt"), "\n\n  CC BY 4.0, castle by Jane, from example.org \u0001" + new string('z', 9000) + "\nsecond line\n");
                string beside = MapLicence.LicenceBeside(glb);
                Check(beside.StartsWith("CC BY 4.0, castle by Jane, from example.org") && beside.Length <= MapLicence.LineMax && !beside.Contains('\u0001'),
                    $"the .txt beside the file fills the licence line, capped ({beside.Length})");

                // ---- a map with no imports: nothing asked, nothing new written ----
                MapDocument plain = Map("Plain Map");
                Check(!MapLicence.HasImports(plain) && MapLicence.Refusal(plain) == null, "no imports: no statement asked");
                MapPublish.Result plainOut = MapPublish.Publish(plain, s_textures, spare);
                MapPublish.Info plainInfo = MapPublish.Load(plainOut.Path).Info;
                Check(plainInfo.Rights == null && plainInfo.Licence == null && plainInfo.RemixRights == null, "no imports: the copy has no rights fields");

                // ---- B + A: a converted import is still an import ----
                MapDocument doc = Map("Licence Castle");
                doc.Imports = new List<MapImport>
                {
                    new() { Group = "castle.glb", File = "castle.glb", Kind = "mesh", Credit = "castle by Jane", Converted = true, Licence = beside },
                    new() { Group = "tower.glb", File = "tower.glb", Kind = "mesh", Credit = "tower by Ann " + new string((char)7, 3) + new string('y', 300), Converted = true },
                };
                Check(MapLicence.HasImports(doc) && MapLicence.ImportGroups(doc).SequenceEqual(new[] { "castle.glb", "tower.glb" }),
                    "B: a converted import (no mesh pieces left) still counts as an import");
                string? noStatement = Refused(doc, pub);
                Check(noStatement != null && noStatement.Contains("I made this or have permission"), $"A: publish refused without the statement ({noStatement})");
                doc.Rights = new MapRights { Groups = { "castle.glb", "tower.glb" } };
                string? noSource = Refused(doc, pub);
                Check(noSource != null && noSource.Contains("Source / permission"), $"A: publish refused without a source line ({noSource})");
                doc.Rights.Source = "my own model, CC BY 4.0";
                Check(!doc.AllowRemix, "C: allow remix is off by default");
                doc.AllowRemix = true;
                string? noRemix = Refused(doc, pub);
                Check(noRemix != null && noRemix.Contains("second statement"), $"C: remix with imports refused without the second statement ({noRemix})");
                doc.Rights.RemixGroups.AddRange(new[] { "castle.glb", "tower.glb" });
                string? ok = Refused(doc, pub);
                Check(ok == null, $"A + C: publishes with both statements ({ok ?? "ok"})");
                string castlePath = Directory.GetFiles(pub, "*" + MapDocument.PublicExtension).Single();
                MapPublish.Info info = MapPublish.Load(castlePath).Info;
                Check(info.Credits.Any(c => c.Contains("castle by Jane")), "B: the converted import is credited: " + string.Join(" | ", info.Credits));
                string? tower = info.Credits.FirstOrDefault(c => c.Contains("tower by Ann"));
                Check(tower != null && tower.Length <= MapLicence.CreditMax + 32 && tower.All(c => !char.IsControl(c)), $"F: an import's credit text is capped and cleaned in the copy ({tower?.Length})");
                Check(info.Rights == MapLicence.Statement && info.RightsSource == "my own model, CC BY 4.0" && info.RemixRights == MapLicence.RemixStatement,
                    "A + C: the statements are in the signed Info");
                Check(info.Licence != null && info.Licence.Any(l => l.StartsWith("castle.glb: CC BY 4.0")), "F: the licence line is in the signed Info");
                Check(info.Settings.Rights == null && info.Settings.InheritedCredits == null, "the settings copy carries no project-only rights");
                // a new import asks again
                doc.Markers.Add(new MapMarker { Kind = MapMarker.Mesh, Room = "tower.obj", X = 0, Y = 0, Z = 0 });
                Check(!MapLicence.RightsCovered(doc) && Refused(doc, spare) is string again && again.Contains("I made this"),
                    "A: a new import (tower.obj) asks the statement again");
                doc.Markers.RemoveAt(doc.Markers.Count - 1);

                // ---- F: the card ----
                List<string> card = MapLicence.Card(info);
                Check(card[0] == "Licence Castle" && card.Any(l => l.StartsWith("by ")) && card.Contains("credits:") && card.Contains("licence:")
                    && card.Contains("remix: allowed") && card[^1] == MapLicence.ReportLine, "F: the card: " + string.Join(" / ", card));
                // (the message box holds about 14 wrapped lines: every line is one, the report two)
                Check(card.Where(l => l != MapLicence.ReportLine).All(l => l.Length <= MapLicence.CardLineMax) && card.Count + 1 <= 14,
                    $"F: card fits the box ({card.Count + 1} lines)");
                var many = new MapPublish.Info { Settings = info.Settings, MapVersion = 1, Rights = info.Rights, RightsSource = new string('s', 300),
                    Credits = Enumerable.Range(0, 9).Select(i => "imported: f" + i + ".glb (" + new string('c', 200) + ")").ToList(),
                    Licence = Enumerable.Range(0, 9).Select(i => new string('l', 200)).ToList() };
                List<string> full = MapLicence.Card(many);
                Check(full.Count + 1 <= 14 && full.Contains("+ 7 more") && full.Contains("+ 8 more")
                    && full.Where(l => l != MapLicence.ReportLine).All(l => l.Length <= MapLicence.CardLineMax),
                    $"F: the longest card fits ({full.Count + 1} lines): " + string.Join(" / ", full));

                // ---- G: a remix keeps the credits ----
                MapDocument? remix = MapPublish.Remix(castlePath);
                Check(remix != null && remix.InheritedCredits != null && remix.InheritedCredits.Any(c => c.Contains("castle by Jane")) && remix.Credits == null,
                    "G: the remix inherits the credit lines, locked (not in its own Credits)");
                if (remix != null)
                {
                    remix.Name = "Licence Castle Remix";
                    remix.Credits = new List<string> { "remix by Bob" };
                    remix.Rights = new MapRights { Groups = MapLicence.ImportGroups(remix), Source = "the original's CC BY 4.0" };
                    remix.Rights.RemixGroups = MapLicence.ImportGroups(remix);
                    string? remixOut = Refused(remix, spare);
                    string? remixPath = Directory.GetFiles(spare, "*" + MapDocument.PublicExtension).FirstOrDefault(p => p.Contains("remix", StringComparison.OrdinalIgnoreCase));
                    MapPublish.Info? ri = remixPath != null ? MapPublish.Load(remixPath).Info : null;
                    Check(remixOut == null && ri != null && ri.Credits.Any(c => c.Contains("castle by Jane")) && ri.Credits.Contains("remix by Bob")
                        && ri.Licence != null && ri.Licence.Any(l => l.StartsWith("castle.glb: CC BY 4.0")),
                        $"G: the remix's copy keeps the source's credit and licence lines ({remixOut ?? "ok"}): {string.Join(" | ", ri?.Credits ?? new List<string>())}");
                }

                // ---- H: id's levels ----
                (string File, string? Title, int? Game)[] names =
                {
                    ("e1m1.bsp", null, 1), ("E1M1.map", null, 1), ("start.bsp", "Introduction", 1), ("start.bsp", null, null),
                    ("mymap.bsp", "The Slipgate Complex", 1), ("castle.map", "My Castle", null), ("e1m1.glb", null, null),
                    ("base1.bsp", "Outer Base", 2), ("q2dm1.bsp", null, 2), ("q3dm17.bsp", "The Longest Yard", 3), ("hip1m1.bsp", null, 0),
                    ("r1m1.bsp", null, 0), ("b_shell0.bsp", null, 1) /* (id's pak0 box models) */, ("dm4.bsp", "The Bad Place", 1),
                };
                foreach ((string file, string? title, int? game) in names)
                {
                    MapLicence.IdLevelInfo? id = MapLicence.IdLevel(file, title);
                    Check(id?.Game == game, $"H: {file}{(title != null ? $" \"{title}\"" : "")} -> {(id == null ? "not id's" : $"{id.Name} (game {id.Game})")}");
                }
                MapDocument q = Map("Quake Test");
                q.Imports = new List<MapImport> { new() { Group = "e1m1.bsp", File = "e1m1.bsp", Kind = "mesh", Converted = true, Title = "the Slipgate Complex" } };
                q.Rights = new MapRights { Groups = { "e1m1.bsp" }, Source = "id Software", RemixGroups = { "e1m1.bsp" } };
                q.AllowRemix = true;
                string? bsp = Refused(q, spare);
                Check(bsp != null && bsp.Contains("E1M1") && bsp.Contains("PLAY"), $"H: e1m1 from a .bsp refused at publish, private play pointed to ({bsp})");
                q.Imports[0].Group = q.Imports[0].File = "e1m1.map";
                q.Rights = new MapRights { Groups = { "e1m1.map" }, Source = "id Software's GPL Quake map source", RemixGroups = { "e1m1.map" } };
                q.AllowRemix = false;
                string? gplNoRemix = Refused(q, spare);
                Check(gplNoRemix != null && gplNoRemix.Contains("ALLOW REMIX"), $"H: e1m1 from the GPL .map needs remix on ({gplNoRemix})");
                q.AllowRemix = true;
                string? gpl = Refused(q, spare);
                List<string> gplLines = MapLicence.LicenceLines(q);
                Check(gpl == null && gplLines.Any(l => l.Contains("GPL")), $"H: e1m1 from the GPL .map publishes with the GPL notice ({gpl ?? "ok"}): {string.Join(" | ", gplLines)}");
                q.Imports[0].Group = q.Imports[0].File = "q3dm17.map";
                q.Imports[0].Title = "The Longest Yard";
                q.Rights = new MapRights { Groups = { "q3dm17.map" }, Source = "x", RemixGroups = { "q3dm17.map" } };
                string? q3 = Refused(q, spare);
                Check(q3 != null && q3.Contains("Quake 3"), $"H: a Quake 3 level refused even from a .map ({q3})");

                // ---- E: a game element converted to blocks (owner 2026-11-28 [927d4f94]) ----
                MapDocument ce = Map("Element Test");
                string? plainEl = Refused(ce, spare);
                Check(plainEl == null, $"E: a map with no converted element publishes ({plainEl ?? "ok"})");
                ce.ConvertedElements = new List<string> { "Combat Hall (unit2_rm1)", "stone pedestal" };
                string? el = Refused(ce, spare);
                Check(el != null && el.Contains("stone pedestal") && el.Contains("1 more") && el.Contains("Ctrl+Z") && el.Contains("PLAY"),
                    $"E: a converted element is refused at publish, naming it, with undo and private play pointed to ({el})");
                string cePath = Path.Combine(dir, "element-test" + MapDocument.Extension);
                ce.Save(cePath);
                Check(MapDocument.Load(cePath) is { ConvertedElements.Count: 2 }, "E: the mark is kept when the map is saved and opened");
                ce.ConvertedElements = null;
                string? undone = Refused(ce, spare);
                Check(undone == null, $"E: with the convert undone it publishes again ({undone ?? "ok"})");

                // ---- D: the blocklist ----
                MapShare.Register(force: true);
                byte[] bytes = File.ReadAllBytes(castlePath);
                string token = MapShare.Token(bytes);
                Check(MapShare.Get(token) != null, $"D: {token} listed before it's blocked");
                Check(MapBlocklist.Set(new[] { token.ToLowerInvariant(), "../not a token", "# a note" }) && MapBlocklist.Entries.Count == 1,
                    "D: the server's list replaces the device's (junk lines dropped, token upper-cased)");
                Check(File.Exists(MapBlocklist.FilePath!) && File.ReadAllText(MapBlocklist.FilePath!).Contains(token), "D: saved to mapmaker/blocked.txt");
                MapShare.Register(force: true);
                Check(MapShare.Get(token) == null && MapShare.Maps.All(m => m.Token != token), "D: a blocked token is left out of the list (Scan)");
                Check(MapShare.Store(bytes, token) == null, "D: Store refuses a blocked token");
                string received = MapShare.Received!;
                int before = Directory.Exists(received) ? Directory.GetFiles(received).Length : 0;
                MapShare.FromReplay(new[] { new ReplayAttachment(token, bytes) });
                int after = Directory.Exists(received) ? Directory.GetFiles(received).Length : 0;
                Check(after == before, $"D: a replay's copy of a blocked map isn't taken ({before} -> {after} files in received/)");
                MapBlocklist.Set(new[] { info.MapId.ToUpperInvariant() });
                Check(MapShare.Store(bytes, token) == null, $"D: Store refuses a blocked map id ({info.MapId})");
                MapShare.Register(force: true);
                Check(MapShare.Get(token) == null, "D: a blocked map id is left out of the list");
                MapBlocklist.Set(Array.Empty<string>());
                MapShare.Register(force: true);
                Check(MapShare.Get(token) != null && MapShare.Store(bytes, token) == token, "D: an emptied list brings it back (listed, stored)");
            }
            finally
            {
                MapBlocklist.Set(Array.Empty<string>());
                MapShare.RootOverride = null;
            }
            Console.WriteLine(fails == 0 ? "MAP LICENCE TEST PASS" : $"MAP LICENCE TEST FAIL ({fails})");
            if (fails > 0) Environment.ExitCode = 1;
        }

        static TextureLibrary? s_textures;

        static MapDocument Map(string name)
        {
            var doc = new MapDocument { Name = name, Author = "Tester", Modes = new List<string> { "Battle" }, MapVersion = 1 };
            for (int i = 0; i < 4; i++)
            {
                doc.Markers.Add(new MapMarker { Kind = MapMarker.Spawn, X = -12 + 8 * i, Y = 0.5f, Z = 6 * (i % 2) });
            }
            return doc;
        }
    }
}
