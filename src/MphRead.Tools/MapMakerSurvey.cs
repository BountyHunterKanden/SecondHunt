using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MphRead.Formats;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;

namespace MphRead
{
    // MAP MAKER E1 survey, headless (docs/MAP_EDITOR.md sections 4b and 5):
    //   -mmsurvey tex out=<dir>     every distinct texture the multiplayer rooms use: a numbered contact sheet per room + a table
    //   -mmsurvey guard             (E10a) the game-room guard (MapGuard) on moved copies of game rooms and on made-up shapes
    //   -mmsurvey mats              (E2) the rooms' see-through and animated materials: alpha, render mode, texcoord slides
    //   -mmsurvey publish file=<.shmap> out=<mapmaker folder>   (E10b) publish a project into <folder>/public, as the editor does
    //   -mmsurvey socket            (E7b) wall sockets on made-up walls: fit, carve, refusal reasons
    //   -mmsurvey solid             (brush tools B1) free solids: slices, face pushes, save / publish, needs-map-maker, copies, mirror
    //   -mmsurvey carvemap out=<mapmaker folder>  (B3) the two-room carved doorway map for the LAN test, walked, then written
    //   -mmsurvey carvetest out=<mapmaker folder>  (B3) the owner's hand-test project: every carve setup pre-built in a row
    //   -mmsurvey thinwall          walls / floors / a ceiling 0.25 .. 0.02 thick, published, run into by every hunter (MinThick test)
    //   -mmsurvey carvewalk         (B3) a carved doorway and carved floor, published, walked and rolled by Samus in a real match
    //   -mmsurvey figure            (E7b) the scale figure: Samus baked in her idle pose, her height and size
    //   -mmsurvey arena             (E7b) start from a game arena: every MP room as a base, with its starts and pickups
    //   -mmsurvey elemnodes [file=<room>|all]  every element part of the MP arenas (or one room, or every room): size, triangles, see-through / glow
    //   -mmsurvey meshload file=<f> an import file (glTF/OBJ/DAE/.map/.bsp) as the editor reads it: pieces, material words, Quake things
    //   -mmsurvey portals file=<.shproj|.shmap>  a project built as PLAY builds it (or a published map as a shared match does): its auto room portals
    internal static class MapMakerSurvey
    {
        // -mmsurvey portals file=<.shproj>: compile a project as PLAY does and print the room portals it found (B1 fall-into-black)
        static void Portals(string file, string outDir)
        {
            if (file.EndsWith(".shmap", StringComparison.OrdinalIgnoreCase))
            {
                // a published map, built as a shared match builds it (MapPublish.Load + Compile)
                MphRecomp.Arenas.Editor.MapPublish.Compile(MphRecomp.Arenas.Editor.MapPublish.Load(file), Path.GetFullPath(outDir),
                    MphRecomp.Arenas.Editor.TextureLibrary.Load(), false);
                foreach (var pts in MphRecomp.Arenas.Editor.MapCompiler.LastPortals)
                    Console.WriteLine("portal: " + string.Join("  ", pts.Select(p => $"({p.X:0.##},{p.Y:0.##},{p.Z:0.##})")));
                return;
            }
            var doc = MphRecomp.Arenas.Editor.MapDocument.Load(file) ?? throw new ArgumentException($"can't read {file}");
            var tex = MphRecomp.Arenas.Editor.TextureLibrary.Load();
            var spawn = doc.Markers.FirstOrDefault(m => m.Kind == MphRecomp.Arenas.Editor.MapMarker.Spawn);
            var at = spawn != null ? new OpenTK.Mathematics.Vector3(spawn.X, spawn.Y, spawn.Z) : OpenTK.Mathematics.Vector3.Zero;
            MphRecomp.Arenas.Editor.MapCompiler.Compile(doc.World, Path.GetFullPath(outDir), at, 0, tex, lavaDamage: doc.LavaDamage, autoPortals: doc.AutoPortals,
                markers: doc.Markers);
            foreach (var pts in MphRecomp.Arenas.Editor.MapCompiler.LastPortals)
                Console.WriteLine("portal: " + string.Join("  ", pts.Select(p => $"({p.X:0.##},{p.Y:0.##},{p.Z:0.##})")));
            PortalWalls(doc, tex);
            for (int i = 0; i < doc.Markers.Count; i++)
            {
                if (!doc.Markers[i].IsSolid) continue;
                var t = new List<MphRecomp.Arenas.Editor.BlockMesher.Tri>();
                MphRecomp.Arenas.Editor.ShapeMesher.Add(t, doc.Markers[i], i, null);
                var mid = t.Aggregate(OpenTK.Mathematics.Vector3.Zero, (s, x) => s + x.A + x.B + x.C) / (3 * t.Count);
                foreach (var x in t)
                {
                    var c = (x.A + x.B + x.C) / 3;
                    Console.WriteLine($"solid {i} tri n ({x.Normal.X:0.##},{x.Normal.Y:0.##},{x.Normal.Z:0.##}) at ({c.X:0.##},{c.Y:0.##},{c.Z:0.##}) {(OpenTK.Mathematics.Vector3.Dot(x.Normal, c - mid) > 0 ? "out" : "IN")}");
                }
            }
        }

        // the faces the room portals don't count as walls (by texture, surface and terrain), and the portals found when every
        // collided face is a wall: a portal in the first list and not the second runs through a see-through face
        static void PortalWalls(MphRecomp.Arenas.Editor.MapDocument doc, MphRecomp.Arenas.Editor.TextureLibrary tex)
        {
            var baked = MphRecomp.Arenas.Editor.MapCompiler.Bake(doc.World, tex, doc.Markers, null, doc.LavaDamage);
            var tris = MphRecomp.Arenas.Editor.BlockMesher.Build(doc.World, tex, merge: true);
            tris.AddRange(MphRecomp.Arenas.Editor.ShapeMesher.Build(doc.Markers, tex));
            if (tris.Count != baked.Collision.Count)
            {
                Console.WriteLine($"walls: {tris.Count} faces vs {baked.Collision.Count} collided (meshes or a split collision): not listed");
                return;
            }
            var groups = new Dictionary<string, int>();
            for (int i = 0; i < tris.Count; i++)
            {
                if (baked.Wall[i]) continue;
                var t = tris[i];
                var e = t.Tex != 0 ? tex.Get(t.Tex) : null;
                string key = $"tex {t.Tex} {e?.Name ?? "-"} ({e?.Category}{(e?.Blended == true ? ", blended" : "")}{(e?.Translucent == true ? ", see-through texels" : "")}) "
                    + $"surf {t.Surf} terrain {baked.Collision[i].Terrain}";
                groups[key] = groups.GetValueOrDefault(key) + 1;
            }
            Console.WriteLine($"walls: {baked.Wall.Count(w => w)} of {tris.Count} collided faces; not walls: {tris.Count - baked.Wall.Count(w => w)}");
            foreach (var g in groups.OrderByDescending(g => g.Value)) Console.WriteLine($"  not a wall: {g.Value} x {g.Key}");
            OpenTK.Mathematics.Vector3 lo = baked.Min, hi = baked.Max;
            List<(OpenTK.Mathematics.Vector3, OpenTK.Mathematics.Vector3, OpenTK.Mathematics.Vector3)> Faces(bool all) => Enumerable.Range(0, tris.Count)
                .Where(i => all || baked.Wall[i]).Select(i => (tris[i].A, tris[i].B, tris[i].C)).ToList();
            if (Environment.GetEnvironmentVariable("MM_PORTAL_SLICES") == "1")
            {
                // the faces whose front point (RoomParts: the middle + 1.5 cells along the normal) lies inside a whole solid block
                int bad = 0;
                var backed = (bool[])typeof(MphRecomp.Arenas.Editor.RoomParts).GetMethod("BackToBack", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static)!
                    .Invoke(null, new object[] { Faces(true) })!;
                for (int i = 0; i < tris.Count; i++)
                {
                    var t = tris[i];
                    if (backed[i]) continue;
                    var nn = OpenTK.Mathematics.Vector3.Cross(t.B - t.A, t.C - t.A);
                    if (nn.LengthSquared < 1e-12f) continue;
                    nn = nn.Normalized();
                    var mid = (t.A + t.B + t.C) / 3;
                    var f = mid + nn * 0.375f;
                    var s = (f - MphRecomp.Arenas.Editor.BlockWorld.Origin) / MphRecomp.Arenas.Editor.BlockWorld.Unit;
                    var st = new OpenTK.Mathematics.Vector3i((int)MathF.Floor(s.X), (int)MathF.Floor(s.Y), (int)MathF.Floor(s.Z));
                    if (!MphRecomp.Arenas.Editor.BlockWorld.InWorld(st, 1)) continue;
                    var (leaf, lmin, lsize) = doc.World.LeafAt(st);
                    if (!leaf.Solid || !leaf.IsFull) continue;
                    if (bad++ < 40)
                    {
                        var wmin = MphRecomp.Arenas.Editor.BlockWorld.ToWorld(lmin);
                        Console.WriteLine($"  front in a solid: face {i} n ({nn.X:0.##},{nn.Y:0.##},{nn.Z:0.##}) A ({t.A.X:0.##},{t.A.Y:0.##},{t.A.Z:0.##}) B ({t.B.X:0.##},{t.B.Y:0.##},{t.B.Z:0.##}) "
                            + $"C ({t.C.X:0.##},{t.C.Y:0.##},{t.C.Z:0.##}) tex {t.Tex} -> block at ({wmin.X:0.##},{wmin.Y:0.##},{wmin.Z:0.##}) size {lsize * 0.25f:0.##}{(leaf.IsFull ? "" : " dented")}");
                    }
                }
                Console.WriteLine($"  {bad} faces have their front point inside a solid block");
            }
            foreach (bool all in new[] { false, true })
            {
                var watch = System.Diagnostics.Stopwatch.StartNew();
                var r = MphRecomp.Arenas.Editor.RoomParts.Build(Faces(all), new List<(OpenTK.Mathematics.Vector3, OpenTK.Mathematics.Vector3)>(), true, lo, hi,
                    new List<MphRecomp.Arenas.ArenaModelWriter.Corner>(), out _);
                Console.WriteLine($"{(all ? "every collided face a wall" : "walls only")}: {r?.Portals.Count ?? 0} portals ({watch.ElapsedMilliseconds} ms)");
                foreach (var q in r?.Portals ?? new List<MphRead.Formats.Collision.Portal>())
                    Console.WriteLine("  portal: " + string.Join("  ", q.Points.Select(p => $"({p.X:0.##},{p.Y:0.##},{p.Z:0.##})")));
                if (all || r?.G is not { } g || Environment.GetEnvironmentVariable("MM_PORTAL_SLICES") != "1") continue;
                // a cut across each portal through its middle: # wall, letters = regions (capital = open air), | the portal
                foreach (var q in r.Portals)
                {
                    var mid = q.Points.Aggregate(OpenTK.Mathematics.Vector3.Zero, (s, p) => s + p) / q.Points.Count;
                    var n = new OpenTK.Mathematics.Vector3(q.Plane.X, q.Plane.Y, q.Plane.Z);
                    Console.WriteLine($"  cut at ({mid.X:0.##},{mid.Y:0.##},{mid.Z:0.##}) across normal ({n.X:0},{n.Y:0},{n.Z:0}): rows y top->bottom, cols along the normal");
                    var names = new Dictionary<int, char>();
                    for (float y = mid.Y + 4; y >= mid.Y - 5; y -= g.H)
                    {
                        var sb = new System.Text.StringBuilder($"  {y,6:0.00} ");
                        for (float a = -5; a <= 5; a += g.H)
                        {
                            var p = new OpenTK.Mathematics.Vector3(mid.X, y, mid.Z) + n * a;
                            var c = g.CellOf(p);
                            if (!g.In(c.X, c.Y, c.Z)) { sb.Append(' '); continue; }
                            int i = g.Index(c.X, c.Y, c.Z);
                            if (g.Wall[i] != 0) { sb.Append('#'); continue; }
                            int l = g.Label[i];
                            if (l < 0) { sb.Append('|'); continue; }
                            if (!names.TryGetValue(l, out char ch)) names[l] = ch = (char)('a' + names.Count % 26);
                            sb.Append(g.Air[l] ? char.ToUpperInvariant(ch) : ch);
                        }
                        Console.WriteLine(sb.ToString());
                    }
                    Console.WriteLine("  the blocks there: S whole solid, s dented solid, . empty");
                    for (float y = mid.Y + 4; y >= mid.Y - 5; y -= g.H)
                    {
                        var sb = new System.Text.StringBuilder($"  {y,6:0.00} ");
                        for (float a = -5; a <= 5; a += g.H)
                        {
                            var p = new OpenTK.Mathematics.Vector3(mid.X, y, mid.Z) + n * a + new OpenTK.Mathematics.Vector3(g.H / 2);
                            var s = (p - MphRecomp.Arenas.Editor.BlockWorld.Origin) / MphRecomp.Arenas.Editor.BlockWorld.Unit;
                            var st = new OpenTK.Mathematics.Vector3i((int)MathF.Floor(s.X), (int)MathF.Floor(s.Y), (int)MathF.Floor(s.Z));
                            if (!MphRecomp.Arenas.Editor.BlockWorld.InWorld(st, 1)) { sb.Append(' '); continue; }
                            var leaf = doc.World.LeafAt(st).Leaf;
                            sb.Append(!leaf.Solid ? '.' : leaf.IsFull ? 'S' : 's');
                        }
                        Console.WriteLine(sb.ToString());
                    }
                }
            }
        }

        public static void Run(string[] args)
        {
            string mode = args.Length > 1 ? args[1] : "tex";
            string outDir = "mmsurvey";
            string? file = null;
            foreach (string arg in args.Skip(2))
            {
                if (arg.StartsWith("out=")) outDir = arg[4..];
                else if (arg.StartsWith("file=")) file = arg[5..];
                else throw new ArgumentException($"unknown option {arg}");
            }
            if (!ToolPaths.UseDesktopExtraction()) return;
            Directory.CreateDirectory(outDir);
            if (mode == "tex") Textures(outDir);
            else if (mode == "anim") Anims();
            else if (mode == "mats") Mats();
            else if (mode == "dims") MapMakerDims.Run();
            else if (mode == "guard") MapGuardTest.Run();
            else if (mode == "guardcopies") MapGuardTest.CopySweep();   // guard false refusals [01f182ac]
            else if (mode == "guardfile") MapGuardTest.Files(file ?? "");   // guard false refusals [01f182ac]
            else if (mode == "licence") MapLicenceTest.Run(outDir);   // 9.2 licence safeguards
            else if (mode == "share") MapShareTest.Run(outDir);
            else if (mode == "sharepack") MapSharePackTest.Run(outDir);   // 9.3 T3 [5ff6a948]: the pack travels with the map, START waits, replays
            else if (mode == "list") MapListTest.Run(outDir);   // 9.3 L1 + L2: the map list end to end on a local hub
            else if (mode == "listremote") MapListTest.Remote(outDir, file ?? "");   // 9.3 L1: times on the test hub (file=<ws url>; live only with MAPLIST_LIVE=1)
            else if (mode == "listremotesteps") MapListTest.RemoteSteps(outDir, file ?? "");   // 9.3 L1: an upload's steps timed, cold + warm (same file=/out= rules)
            else if (mode == "listremoteclean") MapListTest.RemoteClean(outDir, file ?? "");   // 9.3 L1: deletes listremote's profiles and so its map (same file= and out=)
            else if (mode == "listfuzz") MapListTest.Fuzz(outDir, int.TryParse(file, out int lf) ? lf : 300);   // 9.3 L1: hostile uploads (file=<cases>)
            else if (mode == "replay") MapReplayTest.Run(outDir);
            else if (mode == "served") MapServedTest.Run(outDir);   // 9.3 S1 [827632c2-child]: custom maps in served matches
            else if (mode == "servedfuzz") MapServedTest.Fuzz(outDir, int.TryParse(file, out int n) ? n : 3000);   // 9.3 S1: the loader fuzz (file=<cases>)
            else if (mode == "servedcaps") MapServedTest.Caps(outDir);   // 9.3 S1: the headless check build of the worst-case map
            else if (mode == "servedreplay") MapServedTest.ReplayProbe(file ?? "");   // 9.3 S1: a recording's carried maps
            else if (mode == "packgolden") MapPackTest.Golden(outDir);   // 9.3 T1
            else if (mode == "pack") MapPackTest.Run(outDir);   // 9.3 T1
            else if (mode == "packbig") MapPackTest.Big(outDir);   // 9.3 T1
            else if (mode == "import2") MapImportT2Test.Run(outDir);   // 9.3 T2
            else if (mode == "import2file") MapImportT2Test.File1(file ?? "", outDir);   // 9.3 T2
            else if (mode == "collisionlimit") MapPackTest.CollisionLimit(outDir);   // collision point limit at PUBLISH / F5
            else if (mode == "socket") MapSocketTest.Run();
            else if (mode == "solid") { MapSolidTest.Run(); MapSolidDragTest.Run(); MapSolidCarveTest.Run(); }   // B1 + B2 [20691a0e] + B3 [8a1962b7]
            else if (mode == "blockcarve") MapBlockCarveTest.Run();   // B4 [44a67de5]
            else if (mode == "blocksplit") MapBlockSplitTest.Run();   // a bent block split into eighths keeps its shape [6d34a35d]
            else if (mode == "lavapit") MapLavaPitTest.Run();   // lava pits: banks on a floor thinner than the grid, drawn pits [6d34a35d]
            else if (mode == "window") MapWindowTest.Run();   // G windows: glass as thick as the wall, or a set thickness [6d34a35d]
            else if (mode == "solidshadow") MapSolidShadowTest.Run(file);   // free-solid shadows [72c1bb01] (file=<today's MphRecomp.Core.dll>)
            else if (mode == "solidshadowtest") MapSolidShadowTest.MakeTestMap(outDir);   // free-solid shadows [72c1bb01]: the owner's LAN test map
            else if (mode == "carvewalk") MapCarveWalkTest.Run();
            else if (mode == "thinwall") MapThinWallTest.Run();
            else if (mode == "carvemap") MapCarveWalkTest.MakeMap(outDir);
            else if (mode == "carvetest") MapCarveWalkTest.MakeTestProject(outDir);   // B3: the owner's hand-test project   // B3 [8a1962b7]: the LAN test map, walked before it's written   // B3 [8a1962b7]: Samus walks / rolls a carved doorway and floor seams (published copy)
            else if (mode == "blockcarvemap") MapCarveWalkTest.MakeBlockMap(outDir);   // B4 [44a67de5]: the LAN test map, walked before it's written
            else if (mode == "blockcarvetest") MapCarveWalkTest.MakeBlockTestProject(outDir);   // B4 [44a67de5]: the owner's hand-test project
            else if (mode == "figure") Figure();
            else if (mode == "arena") Arena();
            else if (mode == "elemconvert") ElemConvert();
            else if (mode == "sharemaps") MapShareTest.TimingMaps(outDir);
            else if (mode == "publish") MapShareTest.PublishFile(file ?? throw new ArgumentException("publish needs file=<.shmap>"), outDir);
            else if (mode == "elemnodes") ElemNodes(file);
            else if (mode == "meshload") MeshLoad(file ?? throw new ArgumentException("meshload needs file=<mesh or .map/.bsp>"));
            else if (mode == "portals") Portals(file ?? throw new ArgumentException("portals needs file=<.shproj>"), outDir);
            else throw new ArgumentException($"unknown mode {mode}");
        }

        // every element part of the MP arenas (or of one room: file=<room>): size, triangles, see-through / glow / additive
        // batches, for picking the map maker's starter elements
        static void ElemNodes(string? only)
        {
            foreach (RoomMetadata meta in MphRecomp.Arenas.Editor.MapElements.Rooms().Where(r => only == "all" || (only != null ? r.Name == only : r.Multiplayer)))
            {
                Model model;
                try { model = Read.GetRoomModelInstance(meta.Name).Model; }
                catch (Exception e) { Console.WriteLine($"{meta.Name}: {e.Message}"); continue; }
                Console.WriteLine($"== {meta.Name} ({meta.InGameName})");
                foreach (var part in MphRecomp.Arenas.Editor.MapElements.Parts(meta.Name))
                {
                    if (part.Node == null) continue;
                    int at = MphRecomp.Arenas.Editor.MapElements.NodeIndex(model, part.Node);
                    var mats = new SortedSet<string>();
                    int see = 0;
                    if (at >= 0)
                    {
                        foreach (int mesh in model.Nodes[at].GetAllMeshIds(model.Nodes, root: true))
                        {
                            Material m = model.Materials[model.Meshes[mesh].MaterialId];
                            bool s = m.Alpha < 31 || m.RenderMode == RenderMode.Translucent;
                            if (s) see++;
                            mats.Add(s ? $"{m.Name}(a{m.Alpha} {m.RenderMode})" : m.Name);
                        }
                    }
                    var p = MphRecomp.Arenas.Editor.MapElements.Get(meta.Name, part.Node);
                    string size = p == null ? "draws nothing" : $"{p.Size.X:0.0} x {p.Size.Y:0.0} x {p.Size.Z:0.0}  tris {p.Tris}";
                    Console.WriteLine($"  {part.Label,-34} {size,-30} see {see}  {string.Join(" ", mats)}");
                }
            }
        }

        // an import file as the editor reads it: each piece, its triangles and what its material name sets; the Quake things
        static void MeshLoad(string path)
        {
            var pieces = MphRecomp.Arenas.Editor.MeshImport.Load(path);
            foreach (var p in pieces)
            {
                var (tex, surf, flags) = MphRecomp.Arenas.Editor.MeshImport.Material(p.Material, null);
                Console.WriteLine($"  {p.Name,-28} mat '{p.Material}' tris {p.Pos.Length / 9} -> tex {tex} surf {surf} flags {flags}");
            }
            var things = MphRecomp.Arenas.Editor.MeshImport.Things;
            Console.WriteLine($"{pieces.Count} pieces; {things.Count} things ("
                + string.Join(", ", things.GroupBy(t => t.Kind).Select(g => $"kind {g.Key} x{g.Count()}"))
                + $"), {MphRecomp.Arenas.Editor.MeshImport.ThingsLeftOut} left out");
            Environment.ExitCode = pieces.Count > 0 ? 0 : 1;
        }

        static void Figure()
        {
            MphRecomp.Arenas.Editor.MapElements.Piece? p = MphRecomp.Arenas.Editor.MapElements.Figure();
            bool ok = p != null && MathF.Abs(p.Size.Y - MphRecomp.Arenas.Editor.MapElements.FigureHeight) < 0.15f && p.Size.X < 1.5f && p.Size.Z < 1.5f;
            Console.WriteLine(p == null ? "scale figure: FAIL (no model)"
                : $"scale figure: {(ok ? "pass" : "FAIL")}: {p.Tris} triangles, {p.Batches.Count} batches, {p.Size.X:0.##} x {p.Size.Y:0.##} x {p.Size.Z:0.##}, min {p.Min}, max {p.Max}");
            Environment.ExitCode = ok ? 0 : 1;
        }

        static void Arena()
        {
            int fails = 0;
            foreach (RoomMetadata meta in Metadata.RoomList.Where(r => r.Multiplayer && !r.FirstHunt && r.Name.StartsWith("MP")))
            {
                (List<MphRecomp.Arenas.Editor.MapMarker> ms, string? refused) = MphRecomp.Arenas.Editor.MapElements.ArenaBase(meta.Name);
                int el = ms.Count(m => m.Kind == MphRecomp.Arenas.Editor.MapMarker.Element);
                int sp = ms.Count(m => m.Kind == MphRecomp.Arenas.Editor.MapMarker.Spawn);
                int it = ms.Count(m => m.Kind == MphRecomp.Arenas.Editor.MapMarker.Item);
                var pads = ms.Where(m => m.Kind == MphRecomp.Arenas.Editor.MapMarker.Pad).ToList();
                int tp = ms.Count(m => m.Kind == MphRecomp.Arenas.Editor.MapMarker.Tele);
                int doors = ms.Count(m => m.Kind == MphRecomp.Arenas.Editor.MapMarker.Object && m.ItemType == MphRecomp.Arenas.Editor.MapMarker.ObjDoor);
                int fields = ms.Count(m => m.Kind == MphRecomp.Arenas.Editor.MapMarker.Object && m.ItemType == MphRecomp.Arenas.Editor.MapMarker.ObjField);
                // every pad has a landing apart from the pad itself (a floor it comes down on, or its flight's high point)
                int missed = pads.Count(m => MathF.Abs(m.TX - m.X) + MathF.Abs(m.TY - m.Y) + MathF.Abs(m.TZ - m.Z) < 0.5f);
                var ids = ms.Where(m => m.Kind == MphRecomp.Arenas.Editor.MapMarker.Object).Select(m => m.Id).ToList();
                bool ok = refused == null && el == 1 && ms[0].Kind == MphRecomp.Arenas.Editor.MapMarker.Element && ms[0].Part == null && sp >= 2
                    && missed == 0 && ids.Distinct().Count() == ids.Count;
                MphRecomp.Arenas.Editor.MapElements.Piece? p = ok ? MphRecomp.Arenas.Editor.MapElements.Get(ms[0]) : null;
                if (p != null)
                {
                    // placed where the game has it: the transform moves nothing
                    OpenTK.Mathematics.Matrix4 t = MphRecomp.Arenas.Editor.MapElements.Transform(p, ms[0]);
                    ok &= (t - OpenTK.Mathematics.Matrix4.Identity).Row3.Xyz.Length < 0.01f && MathF.Abs(t.M11 - 1) < 0.001f;
                }
                else ok = false;
                if (!ok) fails++;
                Console.WriteLine($"  {(ok ? "ok  " : "FAIL")} {meta.Name}: {refused ?? $"{el} element, {sp} starts, {it} pickups, {pads.Count} pads ({missed} no landing), {tp} teleporters, {doors} doors, {fields} fields"}");
                foreach (var m in pads) Console.WriteLine($"       pad ({m.X:0.#}, {m.Y:0.#}, {m.Z:0.#}) lands ({m.TX:0.#}, {m.TY:0.#}, {m.TZ:0.#})");
            }
            // the campaign rooms: their doors, force fields and teleporters (no MP room has any), ids unique, sizes sane
            int rooms = 0, doorsAll = 0, fieldsAll = 0, telesAll = 0, bad = 0;
            foreach (RoomMetadata meta in Metadata.RoomList.Where(r => !r.Multiplayer && !r.FirstHunt && r.EntityPath != null))
            {
                (List<MphRecomp.Arenas.Editor.MapMarker> ms, string? refused) = MphRecomp.Arenas.Editor.MapElements.ArenaBase(meta.Name);
                if (refused != null) continue;
                rooms++;
                var objs = ms.Where(m => m.Kind == MphRecomp.Arenas.Editor.MapMarker.Object).ToList();
                doorsAll += objs.Count(m => m.ItemType == MphRecomp.Arenas.Editor.MapMarker.ObjDoor);
                var ff = objs.Where(m => m.ItemType == MphRecomp.Arenas.Editor.MapMarker.ObjField).ToList();
                fieldsAll += ff.Count;
                telesAll += ms.Count(m => m.Kind == MphRecomp.Arenas.Editor.MapMarker.Tele);
                bool roomOk = objs.Select(m => m.Id).Distinct().Count() == objs.Count && ff.All(m => m.SX > 0.5f && m.SY > 0.5f)
                    && objs.All(m => m.Lock >= 0 && m.Lock <= 10);
                if (!roomOk)
                {
                    bad++;
                    Console.WriteLine($"  FAIL {meta.Name}: object ids or field sizes");
                }
            }
            Console.WriteLine($"  {(bad == 0 ? "ok  " : "FAIL")} campaign rooms: {rooms} rooms, {doorsAll} doors, {fieldsAll} force fields, {telesAll} teleporters");
            fails += bad;
            Console.WriteLine(fails == 0 ? "arena bases: all pass" : $"arena bases: {fails} FAIL");
            Environment.ExitCode = fails == 0 ? 0 : 1;
        }

        // -mmsurvey elemconvert: E8 for an element: a room part's solid triangles turn into blocks at each grid
        static void ElemConvert()
        {
            int fails = 0;
            foreach ((string room, int g) in new[] { ("MP1 SANCTORUS", 4), ("MP7 PROCESSOR CORE", 2), ("MP10 OVERLOAD", 1) })
            {
                IReadOnlyList<MphRecomp.Arenas.Editor.MapElements.PartEntry> parts = MphRecomp.Arenas.Editor.MapElements.Parts(room);
                var m = new MphRecomp.Arenas.Editor.MapMarker { Kind = MphRecomp.Arenas.Editor.MapMarker.Element, Room = room, Part = parts.Count > 1 ? parts[1].Node : null, X = 0, Y = 0, Z = 0 };
                MphRecomp.Arenas.Editor.MapElements.Piece? p = MphRecomp.Arenas.Editor.MapElements.Get(m);
                if (p == null)
                {
                    fails++;
                    Console.WriteLine($"  FAIL {room}: no piece");
                    continue;
                }
                var tris = MphRecomp.Arenas.Editor.MapElements.SourceTris(p, m);
                long cells = MphRecomp.Arenas.Editor.BlockWorld.ConvertCells(tris, g);
                int made = cells <= 4_000_000 ? new MphRecomp.Arenas.Editor.BlockWorld().Convert(tris, g) : -1;
                bool ok = tris.Count > 0 && made > 0;
                if (!ok) fails++;
                Console.WriteLine($"  {(ok ? "ok  " : "FAIL")} {room} part {m.Part ?? "(whole)"} at grid {g}: {tris.Count} triangles, {cells} cells, {made} blocks");
            }
            Console.WriteLine(fails == 0 ? "element convert: all pass" : $"element convert: {fails} FAIL");
            Environment.ExitCode = fails == 0 ? 0 : 1;
        }

        // dump a room's texcoord animation groups (how the game scrolls its lava / water)
        static void Anims()
        {
            foreach (string room in new[] { "MP7 PROCESSOR CORE", "MP3 PROVING GROUND", "MP9 CRYOCHASM" })
            {
                Model model = Read.GetRoomModelInstance(room).Model;
                Console.WriteLine($"{room}: {model.AnimationGroups.Texcoord.Count} texcoord groups");
                for (int g = 0; g < model.AnimationGroups.Texcoord.Count; g++)
                {
                    TexcoordAnimationGroup grp = model.AnimationGroups.Texcoord[g];
                    Console.WriteLine($" group {g}: frames {grp.FrameCount} anims {grp.Count} scales {grp.Scales.Length} rots {grp.Rotations.Length} trans {grp.Translations.Length}");
                    foreach ((string name, TexcoordAnimation a) in grp.Animations)
                    {
                        Console.WriteLine($"  {name}: scaleBlend {a.ScaleBlendS},{a.ScaleBlendT} len {a.ScaleLutLengthS},{a.ScaleLutLengthT} idx {a.ScaleLutIndexS},{a.ScaleLutIndexT}" +
                            $" rot {a.RotateBlendZ} len {a.RotateLutLengthZ} idx {a.RotateLutIndexZ} unused2B {a.Unused2B}" +
                            $" trans blend {a.TranslateBlendS},{a.TranslateBlendT} len {a.TranslateLutLengthS},{a.TranslateLutLengthT} idx {a.TranslateLutIndexS},{a.TranslateLutIndexT}");
                        Console.WriteLine($"    S: {string.Join(' ', grp.Translations.Skip(a.TranslateLutIndexS).Take(Math.Min(6, (int)a.TranslateLutLengthS)))}" +
                            $" ... last {(a.TranslateLutLengthS > 0 ? grp.Translations[a.TranslateLutIndexS + a.TranslateLutLengthS - 1] : 0)}");
                        Console.WriteLine($"    T: {string.Join(' ', grp.Translations.Skip(a.TranslateLutIndexT).Take(Math.Min(6, (int)a.TranslateLutLengthT)))}" +
                            $" ... last {(a.TranslateLutLengthT > 0 ? grp.Translations[a.TranslateLutIndexT + a.TranslateLutLengthT - 1] : 0)}");
                        Console.WriteLine($"    scale S0 {(a.ScaleLutLengthS > 0 ? grp.Scales[a.ScaleLutIndexS] : 0)} T0 {(a.ScaleLutLengthT > 0 ? grp.Scales[a.ScaleLutIndexT] : 0)}");
                    }
                }
            }
        }

        // E2 texture library: which materials are glass (alpha below 31 or translucent mode) and which slide
        static void Mats()
        {
            foreach (RoomMetadata meta in Metadata.RoomList.Where(r => r.Multiplayer && !r.FirstHunt && r.Name.StartsWith("MP")))
            {
                Model model;
                try { model = Read.GetRoomModelInstance(meta.Name).Model; }
                catch (Exception e) { Console.WriteLine($"{meta.Name}: {e.Message}"); continue; }
                var slides = new Dictionary<string, string>();
                foreach (TexcoordAnimationGroup grp in model.AnimationGroups.Texcoord)
                {
                    foreach ((string name, TexcoordAnimation a) in grp.Animations)
                    {
                        float s0 = a.TranslateLutLengthS > 1 ? grp.Translations[a.TranslateLutIndexS + a.TranslateLutLengthS - 1] - grp.Translations[a.TranslateLutIndexS] : 0;
                        float t0 = a.TranslateLutLengthT > 1 ? grp.Translations[a.TranslateLutIndexT + a.TranslateLutLengthT - 1] - grp.Translations[a.TranslateLutIndexT] : 0;
                        slides[name] = $"slide s {s0:0.##} t {t0:0.##} over {grp.FrameCount}";
                    }
                }
                foreach (Material m in model.Materials)
                {
                    bool see = m.Alpha < 31 || m.RenderMode == RenderMode.Translucent;
                    bool slide = slides.TryGetValue(m.Name, out string? sl);
                    if (!see && !slide) continue;
                    Console.WriteLine($"{meta.Name}	{m.Name}	tex {m.TextureId}	pal {m.PaletteId}	alpha {m.Alpha}	{m.RenderMode}	{m.PolygonMode}" +
                        $"	{m.Culling}	texgen {m.TexgenMode}	scale {m.ScaleS:0.##},{m.ScaleT:0.##}	{sl}");
                }
            }
        }

        static void Textures(string outDir)
        {
            var seen = new HashSet<string>();
            var table = new List<string>();
            foreach (RoomMetadata meta in Metadata.RoomList.Where(r => r.Multiplayer && !r.FirstHunt && r.Name.StartsWith("MP")))
            {
                Model model;
                try { model = Read.GetRoomModelInstance(meta.Name).Model; }
                catch (Exception e) { Console.WriteLine($"{meta.Name}: {e.Message}"); continue; }
                var items = new List<(int Tex, int Pal, string Mat, IReadOnlyList<ColorRgba> Px, Texture T)>();
                foreach (Material m in model.Materials)
                {
                    if (m.TextureId < 0) continue;
                    Texture t = model.Recolors[0].Textures[m.TextureId];
                    if (items.Any(i => i.Tex == m.TextureId && i.Pal == m.PaletteId)) continue;
                    IReadOnlyList<ColorRgba> px = model.GetPixels(m.TextureId, m.PaletteId, 0);
                    string key = $"{t.Width}x{t.Height}:{string.Join(',', px.Take(64).Select(p => p.Red ^ p.Green ^ p.Blue))}:{px.Count}:{px.Sum(p => p.Red + 3 * p.Green + 7 * p.Blue)}";
                    if (!seen.Add(key)) continue;
                    items.Add((m.TextureId, m.PaletteId, m.Name, px, t));
                }
                if (items.Count == 0) continue;
                const int cell = 136, cols = 8;
                int rows = (items.Count + cols - 1) / cols;
                using var img = new Image<Rgba32>(cols * cell, rows * cell, new Rgba32(40, 0, 40));
                for (int n = 0; n < items.Count; n++)
                {
                    (int tex, int pal, string mat, IReadOnlyList<ColorRgba> px, Texture t) = items[n];
                    table.Add($"{meta.Name}\t#{n}\ttex {tex}\tpal {pal}\t{t.Width}x{t.Height}\t{t.Format}\tmat {mat}");
                    int ox = n % cols * cell + 4, oy = n / cols * cell + 4;
                    int step = Math.Max(1, Math.Max(t.Width, t.Height) / 128);
                    for (int y = 0; y < t.Height / step && y < 128; y++)
                    for (int x = 0; x < t.Width / step && x < 128; x++)
                    {
                        ColorRgba c = px[y * step * t.Width + x * step];
                        img[ox + x, oy + y] = new Rgba32(c.Red, c.Green, c.Blue, 255);
                    }
                }
                img.SaveAsPng(Path.Combine(outDir, $"tex_{meta.Name.Replace(' ', '_')}.png"));
                Console.WriteLine($"{meta.Name}: {items.Count} new textures");
            }
            File.WriteAllLines(Path.Combine(outDir, "textures.tsv"), table);
        }
    }
}
