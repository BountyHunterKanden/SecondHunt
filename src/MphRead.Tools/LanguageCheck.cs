using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using MphRead.Entities;
using MphRead.Text;
using MphRecomp.Campaign;
using MphRecomp.Config;
using MphRecomp.Frontend;

namespace MphRead
{
    // Run against an actual import. All settings and saves used here are disposable.
    internal static class LanguageCheck
    {
        public static void CheckCartridge(string path)
        {
            // Damage copies in memory, leaving the cartridge on disk untouched.
            byte[] data = File.ReadAllBytes(path);
            using var rom = new MemoryStream(data);
            string? Inspect(out string key)
            {
                rom.Position = 0;
                return MphRecomp.Import.HuntersCartridge.Inspect(rom, out key, out _);
            }
            Check(Inspect(out string key) == null, "original cartridge");
            data[0x1D] ^= 1;
            Check(Inspect(out _) != null, "bad header CRC");
            data[0x1D] ^= 1;
            data[0x1E] ^= 0x80;
            Check(Inspect(out _) != null, "unsupported revision");
            data[0x1E] ^= 0x80;
            if (key == Ver.AMHP1)
            {
                Check(MphRecomp.Import.HuntersCartridge.Inspect(rom, out _, out _, allowEurope: false) != null,
                    "USA-only import");
                data[^1] ^= 1;
                Check(Inspect(out _) != null, "European payload fingerprint");
            }
            rom.SetLength(0x160);
            Check(Inspect(out _) != null, "missing filesystem");
            rom.SetLength(0x15F);
            Check(Inspect(out _) != null, "incomplete header");
            Console.WriteLine($"{key} cartridge checks passed.");
        }

        public static void Run(string gameDirectory)
        {
            string previous = Directory.GetCurrentDirectory();
            string scratch = Directory.CreateTempSubdirectory("SecondHunt-language-").FullName;
            try
            {
                Directory.SetCurrentDirectory(gameDirectory);
                Paths.UpdatePaths();
                Paths.ChooseMphPath();
                Scene.Headless = true;
                Extract.LoadRuntimeData();
                string settings = Path.Combine(scratch, "recomp_settings.json");
                File.WriteAllText(settings, "{\"FrameRate\":90}");
                var saves = new CampaignSaves(Path.Combine(scratch, "saves"));
                var story = new StorySave();
                story.UpdateLogbook(381);
                saves.Save(1, new CampaignSaveFile { Story = story, PlaySeconds = 123 });
                byte[] original = File.ReadAllBytes(saves.PathFor(1));
                var session = FrontendSession.Load(Paths.FileSystem, settingsPath: settings, savesDir: saves.Directory);
                Check(session.Files.Bound && session.Multiplayer.Bound && session.Audio != null, "menu bindings");
                Check(session.Recomp.SettingsPage >= 0, "settings installed");
                session.Start(session.Recomp.SettingsPage);
                session.Menu.Settle();
                var cases = Paths.IsMphEurope
                    ? new[] { ("es", Language.Spanish), ("de", Language.German), ("fr", Language.French),
                              ("it", Language.Italian), ("en-gb", Language.English) }
                    : new[] { ("en", Language.English) };

                var english = MenuStrings.Load(Paths.FileSystem);
                foreach (var (suffix, language) in cases)
                {
                    Check(Scene.Language == language, $"selected {language}");
                    var menu = session.Menu.Strings;
                    var expected = MenuStrings.Load(Paths.FileSystem, suffix);
                    int begin = menu.Strings.ToList().IndexOf("BEGIN GAME");
                    Check(begin >= 0 && menu.Display(begin) == expected[begin], $"official menu ID {begin}");
                    for (int id = 0; id < menu.RomCount; id++)
                    {
                        if (menu[id] == english[id])
                            Check(menu.Display(id) == expected[id], $"localized ROM menu ID {id}");
                    }
                    CheckGameplayTables(suffix);
                    var buffer = new char[512];
                    foreach (var scan in Strings.ReadStringTable(StringTables.ScanLog))
                    {
                        PlayerEntity.WrapText(Font.Normal, scan.Value2, 200, ref buffer);
                        var wrapped = new string(buffer, 0, Array.IndexOf(buffer, '\0'));
                        Check(wrapped.Replace(" ", "").Replace("\n", "") == scan.Value2.Replace(" ", "").Replace("\n", ""),
                            $"complete scan {scan.Id}");
                    }
                    int playerName = menu.Add("");
                    menu.SetLiteral(playerName, "off");
                    Check(menu.Display(playerName) == "off", "player name preserved");
                    string word = Strings.GetScanEntry(1)!.Value1;
                    Check(!string.IsNullOrEmpty(word), "scan log");
                    string accented = expected.Strings.First(t => t.Any(c => c >= 128));
                    string unicode = Encoding.UTF8.GetString(Encoding.Latin1.GetBytes(accented));
                    Check(session.Menu.Font.Measure(accented) == session.Menu.Font.Measure(unicode), "international glyph widths");
                    session.Build(1280, 720);
                    Check(session.DrawList.Vertices.Count > 0, "settings rendered");
                    if (Paths.IsMphEurope)
                    {
                        // The language value is the first focusable row when settings open.
                        session.Navigate(1, 0);
                        session.Tick();
                        string code = language switch
                        {
                            Language.Spanish => "de", Language.German => "fr", Language.French => "it",
                            Language.Italian => "en", _ => "es"
                        };
                        Check(RecompSettings.Load(settings).GameLanguage == code, "language selector saved");
                        var selected = Scene.Language;
                        Scene.Language = Language.English;
                        FrontendSession.Load(Paths.FileSystem, settingsPath: settings, savesDir: saves.Directory);
                        Check(Scene.Language == selected, "selected language after reload");
                    }
                    Check(File.ReadAllBytes(saves.PathFor(1)).SequenceEqual(original), "campaign bytes");
                    Check(saves.TryLoad(1, out var saved, out _) && saved!.PlaySeconds == 123, "campaign reload");
                    Check(saved!.Story.CheckLogbook(381) && saved.Story.ScanCount == story.ScanCount, "saved scan and category");
                    Check(RecompSettings.Load(settings).FrameRate == 90, "previous settings preserved");
                    Console.WriteLine($"{Paths.MphKey} {language}: menu, tables, font, save and settings OK");
                }
                FrontendSession.Load(Paths.FileSystem, settingsPath: settings);
                Check(Scene.Language == cases[0].Item2, "language after restart");
                using CampaignHost host = CampaignHost.Start("UNIT2_C0", collectDrawItems: true);
                for (int i = 0; i < 300; i++) host.Step(default);
                foreach (var (_, language) in cases)
                {
                    Scene.Language = language;
                    PlayerEntity.LoadWeaponNames();
                    host.Player.ShowDialog(DialogType.Okay, messageId: 43);
                    Check(host.Dialog == DialogType.Okay, "opened gunship transmission");
                    for (int i = 0; i < 150; i++) host.Step(default);
                    Check(host.Scene.HudItemCount > 0, "dialog HUD rendered");
                    for (int i = 0; i < 1200 && host.DialogPaused; i++)
                        host.Step(new CampaignInput { DialogButton = i % 10 == 0 ? HostDialogButton.Advance : HostDialogButton.None });
                    Check(!host.DialogPaused, "transmission pages advanced");
                    for (int i = 0; i < 30; i++) host.Step(default);
                    Console.WriteLine($"{Paths.MphKey} {language}: campaign dialogue opened, rendered and dismissed");
                }
            }
            finally
            {
                Directory.SetCurrentDirectory(previous);
                Directory.Delete(scratch, recursive: true);
            }
        }

        private static void CheckGameplayTables(string suffix)
        {
            string folder = suffix switch
            {
                "es" => "stringTables_sp", "de" => "stringTables_gr", "fr" => "stringTables_fr",
                "it" => "stringTables_it", _ => "stringTables"
            };
            int entrySize = Marshal.SizeOf<RawStringTableEntry>();
            foreach (string table in StringTables.All)
            {
                var entries = Strings.ReadStringTable(table);
                var bytes = File.ReadAllBytes(Path.Combine(Paths.FileSystem, folder, table));
                Check(entries.Count == Read.SpanReadUint(bytes, 0), table + " count");
                int offset = table == StringTables.ScanLog ? 8 : 4;
                foreach (var entry in entries)
                {
                    var raw = Read.DoOffset<RawStringTableEntry>(bytes, offset);
                    string text = Read.ReadStringTable(bytes, raw.Offset, raw.Length).Replace("$", "");
                    string actual = entry.Value1 + (entry.Value2.Length > 0 ? "\\" + entry.Value2 : "");
                    if (table == StringTables.GameMessages) actual = entry.Prefix + actual;
                    Check(text == actual || text == actual + "\\", $"{table} {entry.Id} text in {folder}");
                    offset += entrySize;
                }
            }
        }

        private static void Check(bool ok, string description)
        {
            if (!ok) throw new InvalidDataException("Language check failed: " + description);
        }
    }
}
