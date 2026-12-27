using System;
using System.IO;
using System.Linq;
using System.Reflection;
using MphRead.Entities;
using MphRecomp.Campaign;
using MphRecomp.Multiplayer;
using MphRecomp.Multiplayer.Net;
using MphRecomp.Replay;
using OpenTK.Mathematics;

namespace MphRead
{
    // -captureteamstest [arena=<Capture arena>]: Capture with any two of the four team colours (owner 2026-12-23, MphRead
    // CaptureTeams.cs): the lobby's rules, the match message + replay file round trips and what an app from before reads,
    // then a real match per pair: each octolith's team and colours, spawns on the own side, an octolith carried home scores
    internal static class CaptureTeamsTest
    {
        static T[] All<T>(CampaignHost h) where T : EntityBase
        {
            var list = new System.Collections.Generic.List<T>();
            foreach (EntityBase e in h.Scene.Entities) if (e is T t) list.Add(t);
            return list.ToArray();
        }

        public static int Run(string[] args)
        {
            System.Diagnostics.Trace.Listeners.Clear();
            if (!ToolPaths.UseDesktopExtraction()) return 2;
            string arena = args.FirstOrDefault(a => a.StartsWith("arena="))?[6..] ?? "MP1 SANCTORUS";
            int fails = 0;
            void Check(bool ok, string what) { if (!ok) fails++; Console.WriteLine($"  {(ok ? "ok  " : "FAIL")} {what}"); }
            static string T(int[] t) => string.Join(",", t);
            MatchSettings Make(params int[] teams)
            {
                var s = MatchSettings.Quick(GameMode.Capture, arena, Hunter.Samus, teams.Length - 1);
                for (int i = 0; i < teams.Length; i++) s.Players[i].Team = teams[i];
                return s;
            }

            Console.WriteLine("teams:");
            void Teams(string want, params int[] picks) =>
                Check(T(Make(picks).TeamAssignment()) == want, $"picks {T(picks)} -> {T(Make(picks).TeamAssignment())} (want {want})");
            Teams("0,1,0,1", -1, -1, -1, -1); // as before
            Teams("1,0,0,1", 1, -1, -1, -1);
            Teams("2,3,2,3", 2, 3, 2, 3);
            Teams("2,0,2,0", 2, -1, 2, -1);
            Teams("0,1,0,1", 0, 1, 2, 3); // from a four-team mode: the first two stay
            Teams("3,1,1,3", 3, 1, -1, -1);
            void Step(string want, int seat, int team, params int[] picks)
            {
                MatchSettings s = Make(picks);
                s.PutTeam(seat, team);
                Check(T(s.TeamAssignment()) == want, $"{T(picks)}: seat {seat} to {team} -> {T(s.TeamAssignment())} (want {want})");
            }
            Step("1,1,0,1", 0, 1, 0, 1, 0, 1); // joins the other side
            Step("2,1,2,1", 0, 2, 0, 1, 0, 1); // a third colour: the whole side
            Step("0,3,0,3", 3, 3, 0, 1, 0, 1);
            Step("2,1,2,1", 0, 2, -1, -1, -1, -1); // nobody had picked
            Step("1,1,0,1", 0, 1, 0, 1, 2, 3); // folded seats keep what they showed

            Console.WriteLine("messages and files:");
            MatchSettings Lan(MatchSettings s)
            {
                var ms = new MemoryStream();
                LanSession.WriteSettings(new BinaryWriter(ms), s);
                ms.Position = 0;
                return LanSession.ReadSettings(new BinaryReader(ms));
            }
            // an app from before: the packed team as it is, 2 and up folded, the smaller side filled
            static int[] OldApp(MatchSettings s) =>
                MatchSettings.FillTeams(GameMode.Battle, s.PackTeams().Select(p => p.Team is 0 or 1 ? p.Team : -1).ToArray());
            foreach (int[] picks in new[] { new[] { 2, 3, 2, 3 }, new[] { 0, 1, 0, 1 }, new[] { 1, 2, 2, 1 }, new[] { 3, -1, -1, 0 }, new[] { -1, -1, -1, -1 }, new[] { 0, 1, 2, 3 } })
            {
                MatchSettings s = Make(picks);
                string want = T(s.TeamAssignment());
                int[] now = s.TeamAssignment();
                (int _, int high) = CaptureTeams.Pair(now);
                Check(T(Lan(s).TeamAssignment()) == want && T(Lan(Lan(s)).TeamAssignment()) == want, $"{T(picks)}: the match message keeps {want}");
                Check(T(ReplayFile.CopySettings(s).TeamAssignment()) == want, $"{T(picks)}: the replay file keeps {want}");
                Check(T(OldApp(s)) == T(now.Select(t => t == high ? 1 : 0).ToArray()), $"{T(picks)}: an older app plays the same sides ({T(OldApp(s))})");
            }
            {
                MatchSettings old = Make(0, 1, 2, 3);
                old.CaptureColours = false; // packed as an older app writes it
                foreach (MatchSettings back in new[] { Lan(old), ReplayFile.CopySettings(old) })
                {
                    Check(back.CaptureColours == false && T(back.TeamAssignment()) == "0,1,0,1" && back.TeamChoices == 2,
                        $"an older app's 0,1,2,3 reads as it played: {T(back.TeamAssignment())}, {back.TeamChoices} colours to pick");
                }
                var battle = MatchSettings.Quick(GameMode.BattleTeams, arena, Hunter.Samus, 3);
                for (int i = 0; i < 4; i++) battle.Players[i].Team = i;
                Check(T(Lan(battle).TeamAssignment()) == "0,1,2,3" && T(ReplayFile.CopySettings(battle).TeamAssignment()) == "0,1,2,3", "Battle Teams with four teams is unchanged");
            }

            HunterColours.Install();
            foreach ((int a, int b) in new[] { (0, 1), (2, 3), (3, 0), (1, 2) })
            {
                Console.WriteLine($"match, seats 0 and 2 on team {a}, 1 and 3 on team {b}:");
                using CampaignHost host = CampaignHost.StartMatch(Make(a, b, a, b));
                var idle = new CampaignInput();
                for (int i = 0; i < 600 && (i < 3 || host.Player.Position == Vector3.Zero); i++) host.Step(idle);
                for (int i = 0; i < 30; i++) host.Step(idle);
                OctolithFlagEntity[] flags = All<OctolithFlagEntity>(host);
                FlagBaseEntity[] bases = All<FlagBaseEntity>(host);
                Check(flags.Length == 2 && flags.Select(f => f.HostTeam).OrderBy(t => t).SequenceEqual(new[] { a, b }.OrderBy(t => t)), $"octoliths of teams {T(flags.Select(f => f.HostTeam).ToArray())}");
                MethodInfo recolor = typeof(OctolithFlagEntity).GetMethod("GetModelRecolor", BindingFlags.NonPublic | BindingFlags.Instance)!;
                foreach (OctolithFlagEntity f in flags)
                {
                    var names = f.GetModels().Take(2).Select((m, k) => m.Model.Recolors[(int)recolor.Invoke(f, new object[] { m, k })!].Name).ToArray();
                    string want = f.HostTeam switch { 0 => "orange_img", 1 => "green_img", 2 => "hc_team0", _ => "hc_team1" };
                    Check(names.All(n => n == want), $"team {f.HostTeam}'s octolith and base drawn in {string.Join(" + ", names)}");
                }
                PlayerEntity p = host.Player;
                Check(p.TeamIndex == a, $"the player is on team {p.TeamIndex}");
                OctolithFlagEntity own = flags.First(f => f.HostTeam == a), enemy = flags.First(f => f.HostTeam == b);
                MethodInfo touch = typeof(OctolithFlagEntity).GetMethod("OnTouched", BindingFlags.NonPublic | BindingFlags.Instance)!;
                touch.Invoke(own, new object[] { p });
                Check(p.OctolithFlag == null, "their own octolith can't be taken");
                touch.Invoke(enemy, new object[] { p });
                Check(p.OctolithFlag == enemy, "the enemy's can");
                int before = GameState.Points[p.SlotIndex];
                FlagBaseEntity home = bases.First(x => x.HostTeam == a), away = bases.First(x => x.HostTeam == b);
                host.PlacePlayer(away.Position.AddY(0.5f), Vector3.UnitZ);
                for (int i = 0; i < 20; i++) host.Step(idle);
                Check(GameState.Points[p.SlotIndex] == before, "no score at the enemy's base");
                if (p.OctolithFlag == null) touch.Invoke(enemy, new object[] { p });
                p.Health = 99;
                bool ownHome = own.AtBase;
                host.PlacePlayer(home.Position.AddY(0.5f), Vector3.UnitZ);
                for (int i = 0; i < 20 && GameState.Points[p.SlotIndex] == before; i++) host.Step(idle);
                Check(GameState.Points[p.SlotIndex] > before, $"carried home: {before} -> {GameState.Points[p.SlotIndex]} points (own octolith home: {ownHome})");
            }
            Console.WriteLine(fails == 0 ? "CAPTURETEAMS PASS" : $"CAPTURETEAMS: {fails} FAILED");
            return fails == 0 ? 0 : 1;
        }
    }
}
