using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using MphRecomp.Frontend;

namespace MphRead
{
    // -menupagestest <data folder> <out file> [first]: every menu page as it opens, to compare two builds: its number, items,
    // positions, links, texts, sounds, the list pages' rows, and what is drawn at a few frames. Each page opens in menus loaded
    // fresh for it (as if it were the first one opened). "first": also how long each page's opening took.
    internal static class MenuPagesTest
    {
        const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;

        public static void Run(string[] args)
        {
            if (!ToolPaths.UseDesktopExtraction()) { Console.WriteLine("menu pages: no extraction, nothing ran"); return; }
            string dir = args[1];
            if (args[2] == "icons") { Icons(dir); return; }
            RecompMenus.OnlineNoticeSkipped = true;
            var sb = new StringBuilder();
            FrontendSession Load() => FrontendSession.Load(Paths.FileSystem, settingsPath: Path.Combine(dir, "recomp_settings.json"),
                modsDir: Path.Combine(dir, "mods"), savesDir: Path.Combine(dir, "saves"));
            TextWriter console = Console.Out;
            Console.SetOut(TextWriter.Null);
            FrontendSession s = Load();
            int pages = s.Menu.File.Pages.Count;
            // the page constants the other code goes by
            foreach (PropertyInfo p in typeof(RecompMenus).GetProperties(Any).Where(p => p.PropertyType == typeof(int) && p.Name.EndsWith("Page")).OrderBy(p => p.Name))
                sb.AppendLine($"{p.Name} = {p.GetValue(s.Recomp)}");
            foreach (string f in new[] { "_pageSound", "_items", "_pageMusic" })
                sb.AppendLine($"sounds {f}: " + Flat(typeof(MenuSounds).GetField(f, Any)!.GetValue(s.Menu.Sounds)));
            for (int page = 0; page < pages; page++)
            {
                if (page > 0) s = Load();
                var clock = Stopwatch.StartNew();
                try { s.Menu.Enter(page); }
                catch (Exception ex) { sb.AppendLine($"== page {page}: enter: {ex.GetType().Name} {ex.Message}"); continue; }
                double ms = clock.Elapsed.TotalMilliseconds;
                sb.AppendLine($"== page {page}");
                if (args.Contains("first")) console.WriteLine(FormattableString.Invariant($"page {page}: opened in {ms:0.0} ms"));
                foreach (int frames in new[] { 1, 20, 70 })
                {
                    try
                    {
                        for (int i = 0; i < frames; i++) s.Tick();
                        s.Build(1920, 1080);
                        sb.AppendLine($"   after {frames} more: page {s.Menu.Page?.Index}, drawn {Hash(s.DrawList)}");
                    }
                    catch (Exception ex) { sb.AppendLine($"   after {frames} more: {ex.GetType().Name} {ex.Message}"); }
                }
                MenuPage? at = s.Menu.Page;
                if (at == null) continue;
                sb.Append("   states: ");
                for (int i = 0; i < s.Menu.ItemCount; i++) sb.Append((int)s.Menu.ItemState(i)).Append(' ');
                sb.AppendLine();
                foreach (MenuItem it in at.Items)
                {
                    sb.Append($"   [{it.Index}] {it.X},{it.Y} d{it.Depth} w{it.Delay} f{it.Flags:X}");
                    foreach (MenuItemState st in it.States)
                        sb.Append(st.Text != null ? $" {st.Code}:\"{s.Menu.Strings[st.Text.StringId].Replace("\n", "\\n")}\"#{st.Text.StringId}" : $" {st.Code}:{st.WidgetIndex}");
                    foreach (MenuLink l in it.Links) sb.Append($" ({l.Event}>{l.Target}:{l.State})");
                    foreach (MenuAction a in it.Actions) sb.Append($" <{a.Kind} {a.TargetPage} {a.Item} {string.Join(",", a.Calls.Select(c => $"{c.A}/{c.B}"))} {a.RectX},{a.RectY},{a.RectW},{a.RectH}>");
                    sb.AppendLine();
                }
                // a list page's rows, all of them
                object? rows = typeof(RecompMenus).GetMethod("RowsFor", Any)!.Invoke(s.Recomp, new object[] { at.Index });
                if (rows != null)
                {
                    foreach (object row in (IEnumerable)rows.GetType().GetField("Rows", Any)!.GetValue(rows)!)
                    {
                        object? Get(string n) => row.GetType().GetProperty(n, Any)?.GetValue(row) ?? row.GetType().GetField(n, Any)?.GetValue(row);
                        string value; try { value = (Get("Value") as Func<string>)?.Invoke() ?? "-"; } catch (Exception ex) { value = ex.GetType().Name; }
                        sb.AppendLine($"   row {Get("Label")}|{Get("Hint")}|{value}|{Get("Section")}|{(Get("Disabled") as Func<bool>)?.Invoke()}".Replace("\n", "\\n"));
                    }
                }
            }
            Console.SetOut(console);
            // the whole graph as the last load built it
            sb.AppendLine(MenuDump.Describe(s.Menu.File, s.Menu.Strings));
            File.WriteAllText(args[2], sb.ToString());
            Console.WriteLine($"menu pages: {pages} pages opened, {sb.Length} characters written");
        }

        // -menupagestest <data folder> icons: IMPORT GAMES' icons drawn ahead on a worker (RecompMenus.WarmLists) against the ones
        // its cards draw themselves, dot for dot
        static void Icons(string dir)
        {
            RecompMenus.OnlineNoticeSkipped = true;
            FrontendSession s = FrontendSession.Load(Paths.FileSystem, settingsPath: Path.Combine(dir, "recomp_settings.json"),
                modsDir: Path.Combine(dir, "mods"), savesDir: Path.Combine(dir, "saves"));
            s.Menu.Enter(s.Recomp.ImportPage);
            for (int i = 0; i < 20; i++) s.Tick();
            s.Build(1920, 1080);
            // the medal's S as the cards read it
            var own = ((float, float)[]?)typeof(RecompMenus).GetMethod("MedalS", Any)!.Invoke(s.Recomp, null);
            bool early = ImportCardPictures.SuitAhead != null;
            s.Recomp.WarmLists();
            var clock = Stopwatch.StartNew();
            while (ImportCardPictures.Ready.Count < 17 && clock.Elapsed.TotalSeconds < 20) System.Threading.Thread.Sleep(10);
            (float, float)[]? ahead = ImportCardPictures.SuitAhead?.Item2;
            bool sameS = own != null && ahead != null && own.SequenceEqual(ahead);
            int bad = early || !sameS ? 1 : 0;
            Console.WriteLine($"icons: the suits' S from the worker {(sameS ? "is the cards' own" : "DIFFERS")}, {own?.Length} points{(early ? "; FAIL: made before it was asked for" : "")}");
            foreach ((string Name, int Size, int Samples, bool Off) k in ImportCardPictures.Ready)
            {
                (int Width, int Height, byte[] Rgba) mine = ImportCardPictures.Draw(k.Name, k.Size, k.Samples, k.Off, k.Name == ImportCardPictures.Suit ? own : null);
                (int Width, int Height, byte[] Rgba) taken = ImportCardPictures.Get(k.Name, k.Size, k.Samples, k.Off, k.Name == ImportCardPictures.Suit ? ahead : null);
                if (mine.Width == taken.Width && mine.Height == taken.Height && mine.Rgba.AsSpan().SequenceEqual(taken.Rgba)) continue;
                bad++;
                Console.WriteLine($"   {k}: DIFFERS");
            }
            Console.WriteLine($"icons: {ImportCardPictures.Ready.Count} drawn ahead, {bad} wrong => {(bad == 0 && ImportCardPictures.Ready.Count == 17 ? "PASS" : "FAIL")}");
        }

        static string Flat(object? o) => o switch
        {
            null => "null",
            string t => t,
            IEnumerable e => "[" + string.Join(" ", e.Cast<object?>().Select(Flat)) + "]",
            _ => o.ToString() ?? "",
        };

        static readonly System.Runtime.CompilerServices.ConditionalWeakTable<UiTexture, string> _pixels = new();
        static string Pixels(UiTexture t) => _pixels.GetValue(t, static t => $"{t.Width}x{t.Height} {Convert.ToHexString(SHA1.HashData(t.Rgba))[..12]}");

        static string Hash(UiDrawList d)
        {
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA1);
            foreach (UiVertex v in d.Vertices)
                sha.AppendData(Encoding.ASCII.GetBytes(FormattableString.Invariant($"{v.X:0.00} {v.Y:0.00} {v.U:0.0000} {v.V:0.0000} {v.R:0.00} {v.G:0.00} {v.B:0.00} {v.A:0.00};")));
            foreach (UiBatch b in d.Batches)
                sha.AppendData(Encoding.ASCII.GetBytes($"{(b.TextureId < 0 ? "" : d.Textures[b.TextureId].Key + " " + Pixels(d.Textures[b.TextureId]))} {b.Blend} {b.Count};"));
            return $"{d.Vertices.Count}v {Convert.ToHexString(sha.GetHashAndReset())[..12]}";
        }
    }
}
