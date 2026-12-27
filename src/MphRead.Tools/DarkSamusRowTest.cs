using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using MphRecomp.Campaign;
using MphRecomp.Config;
using MphRecomp.Frontend;
using MphRecomp.Multiplayer;

namespace MphRead
{
    // -darksamusrow: Dark Samus as a campaign file's hunter (owner 2026-12-27 "Add her first"). The new-file box offers her
    // with and without an import; her file saves, loads, copies and starts as her (LaunchArgs: her hunter is Samus, so a check
    // on the hunter alone started her as Samus); the campaign's seat rules are hers; CAMPAIGN DARK SAMUS TYPE follows the
    // Trooper's rules. Samus, Trooper and Sylux files are checked for no change. Makes its own data folder.
    internal static partial class CampaignSim
    {
        public static void DarkSamusRow()
        {
            int pass = 0, fail = 0;
            void Check(string name, bool ok)
            {
                if (ok) pass++; else fail++;
                Console.WriteLine($"  {(ok ? "PASS" : "FAIL")}: {name}");
            }
            const BindingFlags inst = BindingFlags.NonPublic | BindingFlags.Instance;
            object? Labelled(RecompMenus menus, string label) =>
                ((IList)typeof(RecompMenus).GetMethod("SettingRows", inst)!.Invoke(menus, null)!).Cast<object>()
                    .FirstOrDefault(r => (string?)r.GetType().GetField("Label")!.GetValue(r) == label);
            object? Row(RecompMenus menus) => Labelled(menus, "campaign dark\nsamus type");
            string Value(object row) => ((Func<string>)row.GetType().GetField("Value")!.GetValue(row)!)();
            void Step(object row, int s) => ((Action<int>)row.GetType().GetField("Step")!.GetValue(row)!)(s);
            List<(string Name, string? Character, string? Skin)> Picks(string? hd)
            {
                string? was = MultiplayerMenu.CharacterHdRoot;
                MultiplayerMenu.CharacterHdRoot = hd;
                try
                {
                    var picks = (IEnumerable)typeof(FileSelect).GetMethod("CampaignPicks", inst)!.Invoke(new FileSelect(null), null)!;
                    T Get<T>(object p, string name) => (T)p.GetType().GetProperty(name)!.GetValue(p)!;
                    return picks.Cast<object>().Select(p => (Get<string>(p, "Name"), Get<string?>(p, "Character"), Get<string?>(p, "Skin"))).ToList();
                }
                finally
                {
                    MultiplayerMenu.CharacterHdRoot = was;
                }
            }
            string Args(CampaignSaveFile file) => String.Join(" ", file.LaunchArgs().Select(a => $"{a.Key}={a.Value}"));

            if (!ToolPaths.UseDesktopExtraction()) return; // (a campaign save's story reads the ROM's scan strings)
            string root = Path.Combine(Path.GetTempPath(), "mph_darksamusrow_" + Environment.ProcessId);
            string data = Path.Combine(root, "data"), empty = Path.Combine(root, "empty"), savesDir = Path.Combine(root, "saves");
            string settingsPath = Path.Combine(data, "s.json"), hd = Path.Combine(data, "hd"), noHd = Path.Combine(empty, "hd");
            string ds = Characters.DarkSamus.Id, low = Characters.DarkSamusStandinSkin;
            try
            {
                foreach (string id in new[] { "MP2DarkSamus", "MP3DarkSamus", "MP2DarkSamusFinal" })
                {
                    Directory.CreateDirectory(Path.Combine(hd, id));
                    File.WriteAllText(Path.Combine(hd, id, id + ".dae"), "");
                }
                Directory.CreateDirectory(noHd);
                Directory.CreateDirectory(savesDir);

                // the new-file box
                var picks = Picks(hd);
                Console.WriteLine("  picks: " + String.Join(", ", picks.Select(p => p.Name + (p.Skin != null ? $" ({p.Skin})" : ""))));
                Check("the box starts on Samus and ends TROOPER, DARK SAMUS", picks[0].Name == "SAMUS" && picks[0].Character == null
                    && picks.Skip(7).Select(p => p.Name).SequenceEqual(new[] { "TROOPER", "DARK SAMUS" }));
                Check("imported: she wears her first import", picks[^1] == ("DARK SAMUS", ds, "MP2DarkSamus"));
                Check("nothing imported: she is offered in the low-poly look", Picks(noHd)[^1] == ("DARK SAMUS", ds, low));
                Check("no hd folder at all: the same", Picks(null)[^1] == ("DARK SAMUS", ds, low));

                // her file
                var saves = new CampaignSaves(savesDir);
                saves.CreateNew(1, Hunter.Samus, ds, "MP2DarkSamus", 5);
                Check("her file loads as her", saves.TryLoad(1, out CampaignSaveFile? file, out _) && file!.Hunter == Hunter.Samus
                    && file.Character == ds && file.Skin == "MP2DarkSamus" && file.Colour == 5);
                Check($"it starts as her ({Args(file!)})", Args(file!) == "hunter=Samus character=darksamus skin=MP2DarkSamus colour=5");
                CampaignSlotSummary sum = saves.Summarize(1);
                Check("the file select reads it as hers", sum.Character == ds && sum.Skin == "MP2DarkSamus");
                saves.Copy(1, 2);
                Check("a copy is hers too", saves.TryLoad(2, out CampaignSaveFile? copy, out _) && Args(copy!) == Args(file!));
                saves.Save(1, file!);
                Check("saved again it is still hers", saves.TryLoad(1, out CampaignSaveFile? again, out _) && Args(again!) == Args(file!));

                // the others start as they did
                Check("a Samus file starts with no args", Args(new CampaignSaveFile()) == "");
                Check("a Samus file in a colour: the colour alone", Args(new CampaignSaveFile { Colour = 3 }) == "colour=3");
                Check("a Trooper file", Args(new CampaignSaveFile { Hunter = Hunter.Weavel, Character = "trooper", Skin = "MP1IceTrooper" })
                    == "hunter=Weavel character=trooper skin=MP1IceTrooper");
                Check("a Sylux file", Args(new CampaignSaveFile { Hunter = Hunter.Sylux }) == "hunter=Sylux");

                // CAMPAIGN DARK SAMUS TYPE
                saves.Delete(1);
                saves.Delete(2);
                var settings = new RecompSettings();
                var menus = new RecompMenus(null!, null!, settings, settingsPath, modsDir: null);
                Check("no saves folder: the row is hidden", Row(menus) == null);
                menus.SavesDir = savesDir;
                saves.CreateNew(1, Hunter.Samus, ds, "MP2DarkSamus");
                Check("her file but the hunters not unlocked: the row is hidden", Row(menus) == null);
                saves.Delete(1);
                saves.CreateNew(2);
                File.WriteAllText(saves.UnlockMarkerPath, "");
                Check("unlocked but only a Samus file: the row is hidden", Row(menus) == null);
                saves.CreateNew(3, Hunter.Samus, ds, "MP2DarkSamus");
                object? row = Row(menus);
                Check("unlocked with her file: the row is there", row != null);
                if (row != null)
                {
                    var seen = new List<string>();
                    for (int i = 0; i < 5; i++)
                    {
                        seen.Add(Value(row));
                        Step(row, 1);
                    }
                    Console.WriteLine("  steps: " + String.Join(" -> ", seen));
                    Check("her imports, then LOW-POLY, round to the first", seen.SequenceEqual(new[] { "ECHOES", "CORRUPTION", "OVERCHARGED", "LOW-POLY", "ECHOES" }));
                    settings.DarkSamusSkin = low;
                    settings.Save(settingsPath);
                    Check("the setting saves and loads", RecompSettings.Load(settingsPath).DarkSamusSkin == low);
                    settings.DarkSamusSkin = "junk";
                    Check("an unknown setting shows her first", Value(row) == "ECHOES");
                }
                Check("what is worn: the picked one here, her first else, the low-poly one with no import",
                    Characters.CampaignDarkSamusSkin("mp3darksamus", hd) == "MP3DarkSamus" && Characters.CampaignDarkSamusSkin("junk", hd) == "MP2DarkSamus"
                    && Characters.CampaignDarkSamusSkin("MP2DarkSamus", noHd) == low && Characters.CampaignDarkSamusSkin(low, hd) == low);
                menus.CampaignPlays = () => null;
                Check("in a Samus campaign: SAMUS SUIT is there, her row isn't", Row(menus) == null && Labelled(menus, "samus\nsuit") != null);
                menus.CampaignPlays = () => Characters.Trooper.Id;
                Check("in a Trooper campaign: her row is hidden", Row(menus) == null);
                menus.CampaignPlays = () => ds;
                Check("in her campaign: her row is there, SAMUS SUIT isn't", Row(menus) != null && Labelled(menus, "samus\nsuit") == null);
                menus.CampaignPlays = null;
                var bare = new RecompMenus(null!, null!, new RecompSettings(), Path.Combine(empty, "s.json"), modsDir: null) { SavesDir = savesDir };
                Check("nothing imported: no row (one look only)", Row(bare) == null);

                // the campaign's seat: her rules, then none of them on a Samus file
                using (CampaignHost.Start("UNIT2_LAND", hunter: Hunter.Samus, character: ds))
                {
                    var me = Entities.PlayerEntity.Main;
                    Check("in the campaign: Hyper Ball, hover walk, her body, plain missiles, no Hyper Beam", me.HostHyperBall && me.HostHoverWalk
                        && me.HostDarkSamusBody && me.HostPlainMissiles && me.HostAffinityBeam == null);
                }
                using (CampaignHost.Start("UNIT2_LAND"))
                {
                    var me = Entities.PlayerEntity.Main;
                    Check("a Samus campaign after hers has none of them", !me.HostHyperBall && !me.HostHoverWalk && !me.HostDarkSamusBody
                        && !me.HostPlainMissiles && me.HostAffinityBeam == null);
                }
            }
            finally
            {
                try { Directory.Delete(root, recursive: true); } catch { }
            }
            Console.WriteLine($"  {pass}/{pass + fail} passed");
            if (fail > 0) Environment.ExitCode = 1;
        }
    }
}
