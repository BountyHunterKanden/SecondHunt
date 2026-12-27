using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using MphRead.Entities;
using MphRead.Hud;
using MphRecomp.Campaign;
using MphRecomp.Multiplayer;
using OpenTK.Mathematics;

namespace MphRead
{
    // -nodeiconstest [arena=<Nodes arena>]: Nodes with four teams (owner 2026-12-23 "Fix the icons"): the HUD's node icons,
    // both BONUS icons and the radar's nodes as they were drawn, in each team's own colour for a player of each team;
    // orange and green pixel for pixel the game's own sheet. COMPACT's ours / theirs too. Then Nodes without teams: ours /
    // theirs as in the game
    internal static class NodeIconsTest
    {
        const BindingFlags Priv = BindingFlags.NonPublic | BindingFlags.Instance;

        public static int Run(string[] args)
        {
            System.Diagnostics.Trace.Listeners.Clear();
            if (!ToolPaths.UseDesktopExtraction()) return 2;
            string arena = args.FirstOrDefault(a => a.StartsWith("arena="))?[6..] ?? "MP1 SANCTORUS";
            int fails = 0;
            void Check(bool ok, string what) { if (!ok) fails++; Console.WriteLine($"  {(ok ? "ok  " : "FAIL")} {what}"); }
            HunterColours.Install();
            Scene.HostHudElementsOn = true;
            PlayerEntity.HostPrimeHud = PlayerEntity.HostPrimeRadar = true;

            // a sheet's frame as MphRead paints it (index 0 clear), recoloured or not
            static string Paint(HudObject sheet, int frame, Func<ColorRgba, ColorRgba>? turn = null) =>
                string.Join(";", Enumerable.Range(frame * 64, 64).Select(i => sheet.CharacterData[i])
                    .Select(n => n == 0 ? "-" : Text(turn == null ? sheet.PaletteData[n] : turn(sheet.PaletteData[n]))));
            static string Text(ColorRgba c) => $"{c.Red},{c.Green},{c.Blue}";
            static string Drawn(Scene.HostHudSprite s) => string.Join(";", s.Pixels.Take(64).Select(c => c.Alpha == 0 ? "-" : Text(c)));

            string[] names = { "orange", "green", "blue", "pink" };
            foreach (bool teams in new[] { true, false })
            {
                HudObject sheet = HudInfo.GetHudObject(teams ? HudElements.NodesOG : HudElements.NodesRB);
                IReadOnlyList<ColorRgba> pal = CaptureTeams.HudPalettes(sheet.PaletteData);
                string Icon(int team) => team < 0 ? Paint(sheet, 0) : team == 1 ? Paint(sheet, 4) : team == 0 ? Paint(sheet, 2)
                    : Paint(sheet, 2, c => pal[(team - 1) * 16 + Enumerable.Range(0, 16).First(i => Text(sheet.PaletteData[i]) == Text(c))]);
                if (teams)
                {
                    ColorRgba blue = pal[16 + 7], pink = pal[32 + 7];
                    Check(blue.Blue > blue.Red && blue.Blue > blue.Green && pink.Red > pink.Green && pink.Blue > pink.Green,
                        $"blue icon is {Text(blue)}, pink icon is {Text(pink)}, orange is {Text(pal[7])}");
                }
                for (int me = 0; me < (teams ? 4 : 1); me++)
                {
                    Console.WriteLine(teams ? $"four teams, watching {names[me]}:" : "no teams:");
                    var s = MatchSettings.Quick(teams ? GameMode.NodesTeams : GameMode.Nodes, arena, Hunter.Samus, 3);
                    if (teams) for (int i = 0; i < 4; i++) s.Players[i].Team = (me + i) % 4;
                    using CampaignHost host = CampaignHost.StartMatch(s, collectDrawItems: true);
                    var idle = new CampaignInput();
                    for (int i = 0; i < 900 && (i < 3 || host.Player.Position == Vector3.Zero || host.Player.Health <= 0); i++) host.Step(idle);
                    for (int i = 0; i < 30; i++) host.Step(idle);
                    PlayerEntity p = host.Player;
                    NodeDefenseEntity[] nodes = Nodes(host);
                    FieldInfo owner = typeof(NodeDefenseEntity).GetField("_currentTeam", Priv)!, by = typeof(NodeDefenseEntity).GetField("_occupyingTeam", Priv)!,
                        blink = typeof(NodeDefenseEntity).GetField("_blinkTimer", Priv)!;
                    Check(nodes.Length > 0 && p.TeamIndex == (teams ? me : 0), $"{nodes.Length} nodes, team index {p.TeamIndex}");
                    MethodInfo process = typeof(PlayerEntity).GetMethod("ProcessHudNodes", Priv)!;
                    // the radar leaves out what is past its reach
                    int near = 0;
                    void Near() { float reach = Convert.ToSingle(typeof(PlayerEntity).GetField("_radarReachUnits", Priv | BindingFlags.Static)!.GetValue(p)); near = nodes.Count(n => (n.Position - p.Position).Xz.Length < reach); }
                    // the nodes' state for one step's HUD: the match's own process may change it, so it is set again and the
                    // HUD drawn by hand
                    Dictionary<string, List<string>> Hud(Action<NodeDefenseEntity, int> set)
                    {
                        foreach (NodeDefenseEntity n in nodes) Own(n, NodeDefenseEntity.NoTeam); // (the match scores for a node's capturer: none here)
                        host.Step(idle);
                        for (int i = 0; i < nodes.Length; i++) set(nodes[i], i);
                        process.Invoke(p, null);
                        int from = host.Scene.HudItemCount;
                        var got = new Dictionary<string, List<string>>();
                        List<string> Take(string id, string method)
                        {
                            int start = host.Scene.HudItemCount;
                            typeof(PlayerEntity).GetMethod(method, Priv)!.Invoke(p, null);
                            var list = new List<string>();
                            for (int i = start; i < host.Scene.HudItemCount; i++)
                            {
                                int sprite = host.Scene.GetHudItem(i).SpriteIndex;
                                if (sprite >= 0 && host.Scene.HudSprites[sprite] is { Width: 8, Height: 8 } hs) list.Add(Drawn(hs));
                            }
                            return got[id] = list;
                        }
                        Take("bonus", "DrawNodesBonuses");
                        Take("icons", "DrawNodesIcons");
                        Take("radar", "DrawPrimeHud");
                        Near();
                        return got;
                    }
                    void Own(NodeDefenseEntity n, int team, int taking = -1)
                    {
                        owner.SetValue(n, team);
                        by.SetValue(n, taking < 0 ? NodeDefenseEntity.NoTeam : taking);
                        blink.SetValue(n, taking < 0 ? 0f : 0.1f);
                    }
                    int Seen(List<string> items, string icon) => items.Count(x => x == icon);
                    int States() { var st = new PlayerEntity.HostHudState(); p.HostHudRead(ref st); return st.NodeStates; }
                    int Colours() { var st = new PlayerEntity.HostHudState(); p.HostHudRead(ref st); return st.NodeTeams; }
                    int count = nodes.Length;
                    for (int team = 0; team < 4; team++)
                    {
                        string want = teams ? Icon(team) : Paint(sheet, team == p.TeamIndex ? 4 : 2);
                        string who = teams ? names[team] : $"seat {team}";
                        var held = Hud((n, _) => Own(n, team));
                        int states = Enumerable.Range(0, count).Sum(i => (team == p.TeamIndex ? 2 : 1) << (i * 2));
                        Check(Seen(held["icons"], want) == count && Seen(held["radar"], want) == near, $"all {who}'s: icons {Seen(held["icons"], want)} of {count}, radar {Seen(held["radar"], want)} of {near} in reach");
                        Check(States() == states, $"all {who}'s: COMPACT shows them as {(team == p.TeamIndex ? "ours" : "theirs")}");
                        int colours = teams ? Enumerable.Range(0, count).Sum(i => team << (i * 2)) : -1;
                        Check(Colours() == colours, $"all {who}'s: COMPACT's colour is {(teams ? "the team's" : "ours / theirs")}");
                        // the enemy's BONUS flashes: some of these steps draw it
                        int bonus = 0;
                        for (int i = 0; i < 40; i++) bonus = Math.Max(bonus, Seen(Hud((n, _) => Own(n, team))["bonus"], want));
                        Check(count < 2 || bonus == 1, $"all {who}'s: BONUS icon in its colour");
                        var taking = Hud((n, _) => Own(n, NodeDefenseEntity.NoTeam, team));
                        Check(Seen(taking["icons"], want) == count && Seen(taking["radar"], want) == near, $"being taken by {who}: icons {Seen(taking["icons"], want)} of {count}, radar {Seen(taking["radar"], want)} of {near} in reach");
                    }
                    var none = Hud((n, _) => Own(n, NodeDefenseEntity.NoTeam));
                    Check(Seen(none["icons"], Paint(sheet, 0)) == count && Seen(none["radar"], Paint(sheet, 0)) == near && States() == 0, $"nobody's: grey (radar {near} in reach)");
                    Check(near > 0, "the radar has a node to show");
                    if (teams)
                    {
                        var mixed = Hud((n, i) => Own(n, i % 4));
                        Check(Enumerable.Range(0, 4).All(t => Seen(mixed["icons"], Icon(t)) == Enumerable.Range(0, count).Count(i => i % 4 == t)), "one team's each, side by side");
                    }
                }
            }
            Console.WriteLine(fails == 0 ? "NODEICONS PASS" : $"NODEICONS: {fails} FAILED");
            return fails == 0 ? 0 : 1;
        }

        static NodeDefenseEntity[] Nodes(CampaignHost h)
        {
            var list = new List<NodeDefenseEntity>();
            foreach (EntityBase e in h.Scene.Entities) if (e is NodeDefenseEntity { Type: EntityType.NodeDefense } n) list.Add(n);
            return list.ToArray();
        }
    }
}
