using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using MphRecomp.Config;
using MphRecomp.Frontend;

namespace MphRead
{
    // -filecolourrow: the campaign pause's HUNTER COLOUR row (FILE COLOUR until 12-07) (owner 2026-12-03 "can the user adjust color or skin at at any
    // time? just not hunter?"). It shows only when the pause has a campaign file's colour (RecompMenus.CampaignColour), shows
    // DEFAULT / COLOUR 2..8, and steps the colour through 0-7 both ways, wrapping, via CampaignColourSet.
    internal static partial class CampaignSim
    {
        public static void FileColourRow()
        {
            int pass = 0, fail = 0;
            void Check(string name, bool ok)
            {
                if (ok) pass++; else fail++;
                Console.WriteLine($"  {(ok ? "PASS" : "FAIL")}: {name}");
            }
            object? Row(RecompMenus menus)
            {
                var rows = (IList)typeof(RecompMenus).GetMethod("SettingRows", BindingFlags.NonPublic | BindingFlags.Instance)!.Invoke(menus, null)!;
                foreach (object r in rows)
                {
                    if ((string?)r.GetType().GetField("Label")!.GetValue(r) == "hunter\ncolour") return r;
                }
                return null;
            }
            string Value(object row) => ((Func<string>)row.GetType().GetField("Value")!.GetValue(row)!)();
            void Step(object row, int s) => ((Action<int>)row.GetType().GetField("Step")!.GetValue(row)!)(s);

            string settingsPath = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "mph_filecolourrow_" + Environment.ProcessId + ".json");
            var menus = new RecompMenus(null!, null!, new RecompSettings(), settingsPath, modsDir: null);
            Check("the front end (no campaign pause): the row is hidden", Row(menus) == null);
            menus.CampaignColour = () => null;
            Check("a pause with no campaign file (a match, First Hunt): the row is hidden", Row(menus) == null);
            int colour = 0;
            menus.CampaignColour = () => colour;
            menus.CampaignColourSet = c => colour = c;
            object? row = Row(menus);
            Check("a campaign file's pause: the row is there", row != null);
            Check("HUNTER COLOUR is a press (it opens the colour box; owner 2026-12-07 #14)", row != null && (bool)row.GetType().GetField("Action")!.GetValue(row)!);
            if (row != null)
            {
                var seen = new List<string>();
                for (int i = 0; i < 9; i++)
                {
                    seen.Add($"{Value(row)} ({colour})");
                    Step(row, 1);
                }
                Console.WriteLine("  steps: " + String.Join(" -> ", seen));
                Check("DEFAULT, COLOUR 2 .. COLOUR 8, then back to DEFAULT", seen[0] == "DEFAULT (0)" && seen[1] == "COLOUR 2 (1)"
                    && seen[7] == "COLOUR 8 (7)" && seen[8] == "DEFAULT (0)");
                colour = 0;
                Step(row, -1);
                Check("left from DEFAULT wraps to COLOUR 8", colour == 7 && Value(row) == "COLOUR 8");
                Step(row, -1);
                Check("left again: COLOUR 7", colour == 6);
            }
            var labels = new List<string>();
            var headers = new List<string>();
            foreach (var (header, ls) in ((string Header, string[] Labels)[])typeof(RecompMenus).GetField("CampaignSections", BindingFlags.NonPublic | BindingFlags.Static)!.GetValue(null)!)
            {
                headers.Add(header);
                if (header == "PLAYER") labels.AddRange(ls);
            }
            Check("CAMPAIGN's PLAYER section names the row", labels.Contains("hunter\ncolour"));
            Check("the section is PLAYER, no SAMUS section left (owner 2026-12-07)", headers.Contains("PLAYER") && !headers.Contains("SAMUS"));
            // the Fusion Suit's disc palettes as SAMUS SUIT (owner 2026-12-26: their colour picker did nothing)
            foreach (string suit in new[] { "MP1FusionSuit", "MP1FusionSuitVaria", "MP1FusionSuitGravity", "MP1FusionSuitPhazon" })
            {
                var looks = new List<string>();
                for (int c = 0; c < MphRecomp.Multiplayer.LookAlikes.Colours; c++)
                {
                    var (id, k) = MphRecomp.Multiplayer.SuitColours.FileLook(suit, c);
                    var v = CharacterPictures.VariantOf(k);
                    string drawn = MphRecomp.Multiplayer.SuitColours.Palette(id, v);
                    bool tinted = drawn == id && MphRecomp.Multiplayer.SuitColours.IsSuit(id) && MphRecomp.Multiplayer.SuitColours.For(id, v) != null;
                    looks.Add(tinted ? $"{drawn}+{v}" : drawn);
                }
                Console.WriteLine($"  {suit}: {String.Join(", ", looks)}");
                Check($"{suit}: colour 1 is the suit itself, the 8 colours are 8 looks", looks[0] == suit && new HashSet<string>(looks).Count == 8);
            }
            Check("another suit keeps its own colours", MphRecomp.Multiplayer.SuitColours.FileLook("MP1VariaSuit", 3) == ("MP1VariaSuit", 3));
            try { System.IO.File.Delete(settingsPath); } catch { }
            Console.WriteLine($"  {pass}/{pass + fail} passed");
        }
    }
}
