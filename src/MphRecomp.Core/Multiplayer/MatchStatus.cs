using System.Collections.Generic;
using System.Text;
using MphRead;
using MphRead.Entities;

namespace MphRecomp.Multiplayer
{
    public readonly record struct SeatStatus(int Seat, Hunter Hunter, string Nickname, bool Bot, int Team,
        int Points, int Kills, int Deaths, float Time, int Standing, int Health, bool Active);

    // Read-only view of MphRead's match state (GameState's per-seat arrays) for HUD text, results and tests.
    public static class MatchStatus
    {
        public static MatchState State => GameState.MatchState;
        public static GameMode Mode => GameState.Mode;
        public static float TimeLeft => GameState.MatchTime; // seconds; -1 = no limit / ended
        public static int PointGoal => GameState.PointGoal;

        public static IReadOnlyList<SeatStatus> Seats()
        {
            var list = new List<SeatStatus>();
            for (int i = 0; i < PlayerEntity.MaxPlayers; i++)
            {
                if (PlayerEntity.Players[i].LoadFlags.TestFlag(LoadFlags.SlotActive)) list.Add(Seat(i));
            }
            return list;
        }

        static SeatStatus Seat(int i)
        {
            PlayerEntity p = PlayerEntity.Players[i];
            return new SeatStatus(i, p.Hunter, GameState.Nicknames[i], p.IsBot, p.TeamIndex,
                GameState.Points[i], GameState.Kills[i], GameState.Deaths[i], GameState.Time[i],
                GameState.Standings[i], p.Health, p.LoadFlags.TestFlag(LoadFlags.Active));
        }

        [System.ThreadStatic] static StringBuilder? t_board; // (kept: the developer status text asks twice a second)

        static StringBuilder Padded(this StringBuilder sb, string text, int width)
        {
            sb.Append(text);
            return text.Length < width ? sb.Append(' ', width - text.Length) : sb;
        }

        // The winner's seat once the match is over (GameState.ResultSlots is ordered by team rank, then player rank).
        public static int WinnerSeat => GameState.ResultSlots[0];

        public static string Scoreboard(bool onScreen = false) // onScreen = STREAMING name mask (logs keep real names)
        {
            StringBuilder sb = t_board ??= new StringBuilder(512);
            sb.Clear();
            sb.Append(Mode).Append(' ').Append(State);
            if (TimeLeft >= 0)
            {
                int left = (int)TimeLeft, seconds = left % 60;
                sb.Append(' ').Append(left / 60).Append(seconds < 10 ? ":0" : ":").Append(seconds);
            }
            for (int i = 0; i < PlayerEntity.MaxPlayers; i++)
            {
                if (!PlayerEntity.Players[i].LoadFlags.TestFlag(LoadFlags.SlotActive)) continue;
                SeatStatus s = Seat(i);
                sb.Append("\n#").Append(s.Standing + 1).Append(' ').Padded(onScreen ? GameState.ShownNickname(s.Seat) : s.Nickname, 8)
                    .Append(' ').Padded(s.Hunter.ToString(), 7);
                if (s.Team >= 0 && MatchSettings.IsTeamMode(Mode))
                {
                    sb.Append(s.Team switch { 0 => " orange", 2 => " blue  ", 3 => " pink  ", _ => " green " }); // (4 teams, 2026-12-03)
                }
                sb.Append(" pts ").Append(s.Points).Append(" k ").Append(s.Kills).Append(" d ").Append(s.Deaths);
                if (s.Time != 0)
                {
                    sb.Append($" t {s.Time:0.0}");
                }
                if (s.Bot)
                {
                    sb.Append(" (bot)");
                }
            }
            return sb.ToString();
        }
    }
}
