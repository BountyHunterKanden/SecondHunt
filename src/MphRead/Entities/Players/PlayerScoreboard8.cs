using System;
using MphRead.Hud;
using MphRead.Text;

namespace MphRead.Entities
{
    // recomp (P8, 8-player matches): the scoreboard (pause hold / GAME OVER) for a match of 5-8 seats. The game's rows
    // are 28 px each (portrait, name over the rank box), so 8 of them run off the 192 px screen. Compact instead (owner
    // pick 2026-10-10, over the game's rows 4 at a time): one 16 px line per player, name left of the rank box, the value
    // columns where the game has them, centred on the screen. Small portraits left of the names since 2026-12-25 (owner:
    // "smaller portraits would be nice"; until then none).
    // A 1-4 player match never gets here (PlayerHud DrawScoreboard checks MaxPlayers first).
    public partial class PlayerEntity
    {
        private const float _score8RowSpace = 16;
        private const float _score8TeamLineSpace = 14;

        // recomp (2026-12-06, owner's screenshot of 4 teams of 2: the board ran off the top and bottom of the screen and its
        // first rows sat under the clock): three or four 14 px team lines don't fit with 8 rows, so then the team lines
        // close up to 10 px (8 px text), and the rows to 15 px (the 15 px rank boxes just meet) only if that's still too
        // tall. The tallest board (8 seats, 4 teams, GAME OVER) is 186 px; the live one (16 + 10) keeps its first rank
        // box under the clock. Two teams, or none, are as before.
        private const float _score8MaxHeight = 186;

        private float GetScoreboardHeight8()
        {
            (float rowSpace, float teamSpace) = Scoreboard8Spacing();
            return Scoreboard8Height(rowSpace, teamSpace);
        }

        private (float Row, float Team) Scoreboard8Spacing()
        {
            if (Scoreboard8Height(_score8RowSpace, _score8TeamLineSpace) <= _score8MaxHeight)
            {
                return (_score8RowSpace, _score8TeamLineSpace);
            }
            if (Scoreboard8Height(_score8RowSpace, 10) <= _score8MaxHeight)
            {
                return (_score8RowSpace, 10);
            }
            return (15, 10);
        }

        private float Scoreboard8Height(float rowSpace, float teamSpace)
        {
            float height = _scoreStartSpace;
            if (GameState.MatchState == MatchState.Ending)
            {
                height *= 2;
            }
            int curTeam = -1;
            for (int i = 0; i < GameState.ActivePlayers; i++)
            {
                PlayerEntity player = Players[GameState.ResultSlots[i]];
                if (!player.LoadFlags.TestFlag(LoadFlags.Active))
                {
                    continue;
                }
                // (no -_scoreTeamHeaderSpace before the 2nd team: the game's rows have room for it, these lines don't)
                if (GameState.Teams && player.TeamIndex != curTeam)
                {
                    height += teamSpace;
                    curTeam = player.TeamIndex;
                }
                height += rowSpace;
            }
            return height;
        }

        private string Scoreboard8Value1(GameMode mode, float time, int points)
        {
            if (mode == GameMode.Survival || mode == GameMode.SurvivalTeams || mode == GameMode.Defender
                || mode == GameMode.DefenderTeams || mode == GameMode.PrimeHunter)
            {
                return time < 0 ? Strings.GetHudMessage(256) : FormatTime(TimeSpan.FromSeconds(time)); // MAX
            }
            return points.ToString();
        }

        private static string Scoreboard8Value2(GameMode mode, int deaths, int kills)
        {
            if (mode == GameMode.Survival || mode == GameMode.SurvivalTeams
                || mode == GameMode.Battle || mode == GameMode.BattleTeams)
            {
                return deaths.ToString();
            }
            return kills.ToString();
        }

        private void DrawScoreboard8()
        {
            GameMode mode = GameState.Mode;
            (float rowSpace, float teamSpace) = Scoreboard8Spacing(); // recomp: 3-4 teams close up (above)
            float posY = 96 - Scoreboard8Height(rowSpace, teamSpace) / 2; // centred on the screen
            if (GameState.MatchState == MatchState.Ending)
            {
                string text = Strings.GetHudMessage(219); // GAME OVER
                DrawText2D(128, posY, Align.Center, 0, text, new ColorRgba(0x53F4), fontSpacing: 8);
                posY += _scoreStartSpace;
            }
            string header1;
            if (mode == GameMode.Battle || mode == GameMode.BattleTeams || mode == GameMode.Nodes || mode == GameMode.NodesTeams)
            {
                header1 = Strings.GetHudMessage(225); // points
            }
            else if (mode == GameMode.Capture || mode == GameMode.Bounty || mode == GameMode.BountyTeams)
            {
                header1 = Strings.GetHudMessage(227); // octoliths
            }
            else
            {
                header1 = Strings.GetHudMessage(224); // time
            }
            string header2 = mode == GameMode.Battle || mode == GameMode.BattleTeams
                || mode == GameMode.Survival || mode == GameMode.SurvivalTeams
                ? Strings.GetHudMessage(223) // deaths
                : Strings.GetHudMessage(220); // kills
            // the kills/deaths column sits at 215 unless the ping column (right edge 252: bars, number, "ms" header) needs
            // the room: those are measured from the font, so no device's glyph widths can make them touch (recomp)
            (float value2X, float pingBarsX) = LayoutScoreboardPing(header2,
                s => Scoreboard8Value2(mode, GameState.Deaths[s], GameState.Kills[s]),
                t => Scoreboard8Value2(mode, GameState.TeamDeaths[t], GameState.TeamKills[t]));
            DrawText2D(160, posY, Align.Center, 0, header1, new ColorRgba(0x3FEF), fontSpacing: 8);
            DrawText2D(value2X, posY, Align.Center, 0, header2, new ColorRgba(0x3FEF), fontSpacing: 8);
            if (AnySeatPing())
            {
                DrawText2D(ScoreboardPingRight, posY, Align.Right, 0, "ms", new ColorRgba(0x3FEF), fontSpacing: 8); // recomp: online ping column
            }
            posY += _scoreStartSpace;
            string teamText = Strings.GetHudMessage(222); // team
            int curTeam = -1;
            for (int i = 0; i < GameState.ActivePlayers; i++)
            {
                int slot = GameState.ResultSlots[i];
                PlayerEntity player = Players[slot];
                if (!player.LoadFlags.TestFlag(LoadFlags.Active))
                {
                    continue;
                }
                if (GameState.Teams && player.TeamIndex != curTeam)
                {
                    curTeam = player.TeamIndex;
                    var teamColor = new ColorRgba(Metadata.TeamHudColor(player.TeamIndex)); // recomp: 4 teams
                    float teamY = posY + 1;
                    DrawText2D(46, teamY, Align.Center, 0, $"{teamText} {curTeam + 1}", teamColor, fontSpacing: 8);
                    DrawText2D(160, teamY, Align.Center, 0, Scoreboard8Value1(mode, GameState.TeamTime[curTeam],
                        GameState.TeamPoints[curTeam]), teamColor, fontSpacing: 8);
                    DrawText2D(value2X, teamY, Align.Center, 0, Scoreboard8Value2(mode, GameState.TeamDeaths[curTeam],
                        GameState.TeamKills[curTeam]), teamColor, fontSpacing: 8);
                    posY += teamSpace;
                }
                string value1 = Scoreboard8Value1(mode, GameState.Time[slot], GameState.Points[slot]);
                string value2 = Scoreboard8Value2(mode, GameState.Deaths[slot], GameState.Kills[slot]);
                var color = new ColorRgba(0x7DEF);
                if (player.IsMainPlayer)
                {
                    float pct = _scene.ElapsedTime / (32 / 30f) % 1;
                    float rg = pct <= 0.5f ? Lerp(0, 1, pct * 2) : Lerp(1, 0, (pct - 0.5f) * 2);
                    color = new ColorRgba((byte)(rg * 255), (byte)(rg * 255), 255, 255);
                }
                // small portrait | name | rank box (the game's two halves, 32 px each) | values, on one line
                string name = GameState.ShownNickname(slot);
                if (_score8NameX + MeasureScoreboardText(name) / _scene.HudStretch <= _score8NameRight)
                {
                    DrawScoreboard8Portrait(PortraitOf(player), posY, rowSpace);
                    DrawText2D(_score8NameX, posY + 4, Align.Left, 0, name, color, fontSpacing: 8);
                }
                else // (the widest names on a 4:3 screen: the whole space for the name, as before the portraits)
                {
                    DrawText2D(46, posY + 4, Align.Center, 0, name, color, fontSpacing: 8);
                }
                int stars = GameState.Stars[slot];
                _starsInst.PositionX = 80 / 256f;
                _starsInst.PositionY = posY / 192f;
                _starsInst.SetIndex(stars * 2, _scene);
                _scene.DrawHudObject(_starsInst, mode: 2);
                _starsInst.PositionX = 112 / 256f;
                _starsInst.SetIndex(stars * 2 + 1, _scene);
                _scene.DrawHudObject(_starsInst, mode: 2);
                DrawText2D(160, posY + 4, Align.Center, 0, value1, color, fontSpacing: 8);
                DrawText2D(value2X, posY + 4, Align.Center, 0, value2, color, fontSpacing: 8);
                DrawScoreboardPing(slot, ScoreboardPingRight, posY + 4, pingBarsX); // recomp: online (PlayerScoreboardPing.cs)
                posY += rowSpace;
            }
        }

        private const float _score8PortraitX = 2, _score8NameX = 18, _score8NameRight = 81; // DS px; the rank box starts at 80 (a glyph's last px is its gap)

        // the game board's own portrait (an HD hunter's or a custom character's when it has one), 1 px short of its row's
        // lines above and below, in its own shape on a wide screen, beside the name
        private void DrawScoreboard8Portrait(HudObjectInstance inst, float posY, float rowSpace)
        {
            float size = rowSpace - 2;
            (float scale, bool center) = (inst.Scale, inst.Center);
            inst.Scale = size / inst.Height;
            inst.Center = false;
            // (right edge at _score8PortraitX + size on any screen shape, so it stays next to the name)
            inst.PositionX = (_score8PortraitX + size * (1 - 1 / _scene.HudStretch)) / 256f;
            inst.PositionY = (posY + 1) / 192f;
            _scene.DrawHudObject(inst, mode: 1);
            (inst.Scale, inst.Center) = (scale, center); // (the hit-target box draws the same instance)
        }
    }
}
