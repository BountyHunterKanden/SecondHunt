using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using MphRecomp.Multiplayer;
using MphRecomp.Online;
using MphRecomp.Config;

// ADD FRIEND on RESULTS (owner GO 2026-11-16, docs/IDEAS_SURVEY.md): after an online match each other human's row gets a
// round button (pad, touch, mouse) through the friends path the license uses (LinkAction: ADD, ACCEPT their request, take
// ours back, REMOVE). Look (owner 2026-12-26: "how it was originally was still the best ... clean up the original version and
// build off it"): the original's orange person disc, one size and one line at the right end of every name cell, no square
// behind it. "+" beside the person = a press adds them (a white ring slowly pulsing round it = they
// asked you), two people = friends (both owner 12-26), one dim = you asked, one dim with a red bar = blocked (only someone blocked during or after the match: the server keeps blocked
// players out of each other's games; unblock on their license). The words come in a tag over the row's name while its button
// is focused or was just pressed.
// The names are centred in the rest of the cell (MultiplayerMenu.ResultsNameRoom). No button for bots, this device's own row
// or a hunter whose card the match didn't bring; offline RESULTS unchanged. The roster comes over the connection RESULTS kept
// for PLAY AGAIN (a login of its own would cut it). 5-8 players (compact RESULTS): the buttons and the names' taps move with
// their rows as MultiplayerMenu.LayoutResults8 moves the names.
namespace MphRecomp.Frontend
{
    public sealed partial class RecompMenus
    {
        private const int ResFriendCall = 2850; // + RESULTS' shown row (0-7)
        private const int ResNameMoreCall = 2858; // + shown row - 4: the names' taps for rows 5-8 (compact RESULTS)
        private const int ResFriendFirstCall = ResFriendCall, ResFriendLastCall = 2869;

        // the button: the name cell's right end (DS x; the cell is 0..79)
        private const float ResFriendX = 64, ResFriendX1 = 79;

        // a shown row's place in the name column, menu y: its whole cell, or its half of one in compact RESULTS
        private static (float Top, float Bottom) ResRowRect(int row, bool compact)
        {
            float mid = ResCellY[compact ? row / 2 : row % 4] - 189; // (the cell: 16 above the row's text line, 11 below)
            return !compact ? (mid + 16, mid - 11) : row % 2 == 0 ? (mid + 16, mid + 3) : (mid + 2, mid - 11);
        }

        private static bool ResCompact(MatchResults? r) => r != null && r.Rows.Count > 4;

        private readonly int[] _resFriend = Unset(8); // RESULTS' rows' ADD FRIEND buttons
        private readonly int[] _resNameMore = Unset(4); // the names' taps of rows 5-8
        private int _resFriendRow = -1; // the button last pressed (its label stays until another is focused)

        private static readonly float[] ResCellY = { 117, 89, 61, 33 }; // (MultiplayerMenu.LayoutResults8's cells)

        private void InstallResultFriends(Func<int, float, float, float, float, int, MenuItem> input,
            Func<int, float, float, float, float, int, MenuItem> touch)
        {
            if (_file.Pages.Count <= MultiplayerMenu.ResultsPage) return;
            MenuPage results = _file.Pages[MultiplayerMenu.ResultsPage];
            for (int k = 0; k < _resNameMore.Length; k++)
            {
                float y = ResultRowY[k] - 192;
                int call = ResNameMoreCall + k;
                _resNameMore[k] = results.AddItem(i => touch(i, 30, y + 12, 106, y - 4, call)).Index;
            }
            // (the buttons after every name tap: the topmost item takes a touch, and the names' rectangles reach under them)
            for (int row = 0; row < _resFriend.Length; row++)
            {
                _resFriend[row] = results.AddItem(ResFriendItem(input, row, compact: false)).Index;
            }
            _resFriendInput = input;
        }

        private Func<int, float, float, float, float, int, MenuItem>? _resFriendInput;

        private static Func<int, MenuItem> ResFriendItem(Func<int, float, float, float, float, int, MenuItem> input, int row, bool compact)
        {
            (float top, float bottom) = ResRowRect(row, compact);
            return i => input(i, ResFriendX, top, ResFriendX1, bottom, ResFriendCall + row);
        }

        private void ApplyResultsFriendSounds(Action<int, int, int, int> like)
        {
            foreach (int b in _resFriend) like(MultiplayerMenu.ResultsPage, b, OptionBoxPage, _soundToggle);
        }

        // the names' tap areas, rows 0-7 (0-3 OnlineMenus.License.cs's)
        private int ResultNameTap(int row) => row < 4 ? _resultName[row] : _resNameMore[row - 4];

        // a row's item where compact RESULTS puts it (as LayoutResults8 does its names), or back at its own row
        private static void PlaceResultRow(MenuEngine menu, int item, int row, bool compact, float pivotX)
        {
            if (item < 0) return;
            float py = ResCellY[row % 4] - 189;
            float ty = ResCellY[row / 2] - 189 + (row % 2 == 0 ? 7 : -7);
            if (compact) menu.SetItemTransform(item, 0.8f, pivotX, py, 0, ty - py);
            else menu.ClearItemTransform(item);
        }

        // the hunter on RESULTS' shown row, when it's an online match's other human and the match brought their card
        private static PlayerCard? ResultCard(MatchResults? r, int row, bool others)
        {
            if (!MultiplayerMenu.OnlineResults || r == null || s_matchCards == null) return null;
            MatchResults.Player?[] shown = MultiplayerMenu.ResultsShown(r);
            if (row >= shown.Length || shown[row] is not MatchResults.Player p || p.Bot) return null;
            if (others && p.Seat == r.LocalSeat) return null;
            return s_matchCards.TryGetValue(p.Seat, out PlayerCard? c) ? c : null;
        }

        // RESULTS coming in (fetch: and the roster, for the buttons' looks)
        private void ShowResultFriends(MenuEngine menu, bool fetch = true)
        {
            if (menu.Page?.Index != MultiplayerMenu.ResultsPage) return;
            MatchResults? r = MatchResults.Last;
            bool compact = ResCompact(r);
            string? me = MeCard?.Code;
            bool any = false;
            for (int row = 0; row < _resFriend.Length; row++)
            {
                PlayerCard? c = ResultCard(r, row, others: true);
                // (public since 0.7.0: owner 2026-12-26 "open add friend")
                bool on = c != null && c.Code != me && (row < 4 || compact);
                if (fetch && _resFriend[row] >= 0 && _resFriendInput != null)
                    menu.Page.ReplaceItem(_resFriend[row], ResFriendItem(_resFriendInput, row, compact)); // (its touch area: this row's)
                Show(menu, _resFriend[row], on);
                any |= on;
            }
            Multiplayer?.ResultsNameRoom(menu, any ? ResDiscX - ResDisc / 2 - 1.5f : -1, compact);
            if (fetch)
            {
                _resFriendRow = -1;
                if (any) _onlineMenu = menu; // (Redraw and the popups' answers reach RESULTS)
                if (any) FetchResultsRoster();
            }
        }

        private void FetchResultsRoster()
        {
            if (_previewMe != null) return;
            OnlineClient? client = Conn;
            if (client == null || !client.Connected)
            {
                if (Kept == null && !_connecting) RefreshOnline(lists: true);
                return;
            }
            FetchRosterOn(client);
        }

        // RefreshOnline on RESULTS' kept match: the roster over its connection (a login now would cut it); false = no kept match
        private bool KeptRoster(bool lists)
        {
            if (Kept is not { Client: { Connected: true } client }) return false;
            if (lists) FetchRosterOn(client);
            return true;
        }

        // (TickLobby) RESULTS or a license open over a match's connection: the buttons follow the other player's request, answer or
        // removal as the server pushes it, and one taken back (no push) at the slow refresh, as the friends pages do. Before, the
        // roster was only read as RESULTS opened (owner's two phones 2026-12-27: no ring for a request sent after that)
        private void RefreshMatchRoster(OnlineClient client, int page, bool links)
        {
            if (page != s_onLicense && !(page == MultiplayerMenu.ResultsPage && MultiplayerMenu.OnlineResults)) return;
            if (!client.Connected || _previewMe != null || !RefreshDue(links)) return;
            _nextRefresh = Environment.TickCount64 + RefreshEveryMs;
            FetchRosterOn(client);
        }

        private void FetchRosterOn(OnlineClient client)
        {
            Task.Run(async () =>
            {
                try
                {
                    RosterMsg roster = await client.RequestAsync<RosterMsg>(new RosterReq());
                    Post(() =>
                    {
                        _roster = WithFakeFriends(roster);
                        Redraw();
                    });
                }
                catch (Exception ex) when (ex is OnlineException or System.Net.WebSockets.WebSocketException or OperationCanceledException
                    or ObjectDisposedException or InvalidOperationException)
                {
                    // (the buttons keep the card's own friend flag)
                }
            });
        }

        private void ResultsFriendCall(MenuEngine menu, int call)
        {
            MatchResults? r = MatchResults.Last;
            if (call >= ResNameMoreCall)
            {
                if (ResultCard(r, 4 + call - ResNameMoreCall, others: false) is PlayerCard who) OpenLicense(menu, who);
                return;
            }
            int row = call - ResFriendCall;
            if (ResultCard(r, row, others: true) is not PlayerCard c) return;
            _resFriendRow = row;
            if (Blocked(c))
            {
                string name = StreamerPrivacy.Display(c.Name, c.Tag);
                Import.Popup?.Inform($"you blocked {name}.\n\nunblock them on their hunter license first.");
                return;
            }
            LinkAction(c, LinkKind.Friend);
        }

        // (-onlinemenutest) RESULTS' row's button shown / what its label says
        public bool ResultsFriendShown(MenuEngine menu, int row) => row >= 0 && row < _resFriend.Length && _resFriend[row] >= 0
            && menu.ItemState(_resFriend[row]) != MenuState.Hidden;

        // the middle of a row's button on the DS screen (y down), and the row whose button was last pressed (-1 = none yet)
        internal static (float X, float Y) ResultsFriendAt(int row, bool compact)
        {
            (float top, float bottom) = ResRowRect(row, compact);
            return ((ResFriendX + ResFriendX1) / 2, -(top + bottom) / 2);
        }

        internal int ResultsFriendPressed => _resFriendRow;

        internal void ResultsFriendFocus(MenuEngine menu, int row) => menu.Focus(_resFriend[row]);

        public string? ResultsFriendLabel(int row) =>
            ResultCard(MatchResults.Last, row, others: true) is PlayerCard c ? FriendLookLabel(FriendLook(c)) : null;

        private enum ResFriendLook { Add, Accept, Sent, Friends, Blocked }

        private ResFriendLook FriendLook(PlayerCard c) => Blocked(c) ? ResFriendLook.Blocked
            : Linked(c, LinkKind.Friend) ? ResFriendLook.Friends : IncomingFrom(c, LinkKind.Friend) ? ResFriendLook.Accept
            : Sent(c, LinkKind.Friend) ? ResFriendLook.Sent : ResFriendLook.Add;

        private static string FriendLookLabel(ResFriendLook look) => look switch
        {
            ResFriendLook.Accept => "accept friend",
            ResFriendLook.Sent => "request sent",
            ResFriendLook.Friends => "friends",
            ResFriendLook.Blocked => "blocked",
            _ => "add friend",
        };

        // (DrawOnline, RESULTS: after the page's own triangles)
        private void DrawResultsFriends(MenuEngine menu, List<WidgetTri> tris)
        {
            MenuPage page = menu.Page!;
            var mine = new HashSet<int>(_resFriend.Where(b => b >= 0));
            var glows = new Dictionary<int, List<WidgetTri>>();
            for (int t = tris.Count - 1; t >= 0; t--)
            {
                int item = tris[t].Item;
                if (!mine.Contains(item)) continue;
                if (!glows.TryGetValue(item, out List<WidgetTri>? g)) glows[item] = g = new List<WidgetTri>();
                g.Add(tris[t]);
                tris.RemoveAt(t);
            }
            if (menu.PendingPage != -1 || !MultiplayerMenu.OnlineResults) return;
            _drawMenu = menu;
            _out = tris;
            MatchResults? r = MatchResults.Last;
            bool compact = ResCompact(r);
            int focused = menu.FocusedItem();
            int labelRow = -1;
            int n = compact ? 96 : 128; // (twice the disc's pixels at 1080p)
            int Tex(string kind, int people, bool plus) =>
                Derived($"friend disc {kind} {n}", @"multiplayer\friendconfig", src => FriendDisc(src, n, people, plus));
            int addDisc = Tex("add", 1, true), friendsDisc = Tex("friends", 2, false), oneDisc = Tex("one", 1, false);
            for (int row = 0; row < _resFriend.Length; row++)
            {
                int item = _resFriend[row];
                if (item < 0 || item >= page.Items.Count || menu.ItemState(item) == MenuState.Hidden) continue;
                if (ResultCard(r, row, others: true) is not PlayerCard c) continue;
                ResFriendLook look = FriendLook(c);
                if (item == focused) labelRow = row;
                (float top, float bottom) = ResRowRect(row, compact);
                float d = compact ? ResDiscSmall : ResDisc, x = ResDiscX, mid = ResLine(top, bottom, compact);
                Glow(glows, item, x - d / 2 - 1, mid + d / 2 + 1, x + d / 2 + 1, mid - d / 2 - 1, item);
                if (look == ResFriendLook.Accept) FriendAskRing(x, mid, d, n, item);
                int tex = look switch
                {
                    ResFriendLook.Add or ResFriendLook.Accept => addDisc,
                    ResFriendLook.Friends => friendsDisc,
                    _ => oneDisc,
                };
                float shade = look is ResFriendLook.Sent or ResFriendLook.Blocked ? 0.5f : 1;
                if (tex >= 0) Quad(tex, x - d / 2, mid + d / 2, x + d / 2, mid - d / 2, 0, 0, 1, 1, shade, shade, shade, 1, item);
                if (look == ResFriendLook.Blocked) Fill(x - d / 2, mid + d * 0.07f, x + d / 2, mid - d * 0.07f, Red.R, Red.G, Red.B, 1, item);
            }
            if (labelRow < 0 && focused < 0) labelRow = _resFriendRow; // (after a press: what came of it, until another is focused)
            if (labelRow < 0 || ResultCard(r, labelRow, others: true) is not PlayerCard lc) return;
            {
                // the words in a dark tag beside the button, in the gap over the row's own name (it covers no other row's)
                (float top, float bottom) = ResRowRect(labelRow, compact);
                float d = compact ? ResDiscSmall : ResDisc;
                string label = FriendLookLabel(FriendLook(lc));
                const float size = 0.6f, pad = 3, high = MenuFont.Cell * size + 2;
                float w = menu.Font.Measure(label) * size + pad * 2;
                float right = ResDiscX - d / 2 - 3, y1 = ResLine(top, bottom, compact) + (compact ? 3.4f : 5.5f);
                int item = _resFriend[labelRow];
                Fill(right - w, y1 + high, right, y1, 0, 0, 0, 0.85f, item);
                TextS(label, right - w / 2, y1 + high - 1, 2, White, item, size);
            }
        }

        // their request waiting: a ring round the button, slowly breathing in and out (owner 12-26: "not square, circle around it").
        // The menu's red select square goes round the ring when the button is selected
        private void FriendAskRing(float x, float mid, float d, int n, int tag)
        {
            int ring = Derived($"friend ask ring {n}", @"multiplayer\friendconfig", _ => AskRing(n));
            if (ring < 0) return;
            float beat = 0.5f - 0.5f * MathF.Cos(Environment.TickCount64 % ResAskPulseMs / (float)ResAskPulseMs * MathF.Tau);
            float half = d / 2 * (n + AskRingRoom * 2) / n;
            Quad(ring, x - half, mid + half, x + half, mid - half, 0, 0, 1, 1, 1, 1, 1, 0.2f + 0.8f * beat, tag);
        }

        internal const int ResAskPulseMs = 2000;
        private const int AskRingRoom = 20; // the ring's texels outside the disc's, each side

        // white: a line 6 texels thick, 6 off the disc (n texels wide), with a soft glow outside it like the select border's
        private static (int, int, byte[]) AskRing(int n)
        {
            int w = n + AskRingRoom * 2;
            float r0 = n / 2f + 6, r1 = r0 + 6, end = w / 2f;
            byte[] px = new byte[w * w * 4];
            for (int i = 0; i < w * w; i++)
            {
                float dx = i % w + 0.5f - w / 2f, dy = i / w + 0.5f - w / 2f, r = MathF.Sqrt(dx * dx + dy * dy);
                float line = Math.Clamp(r - r0 + 0.5f, 0, 1) * Math.Clamp(r1 - r + 0.5f, 0, 1);
                float glow = r < r1 ? 0 : 0.45f * Math.Clamp((end - r) / (end - r1), 0, 1);
                px[i * 4] = px[i * 4 + 1] = px[i * 4 + 2] = 255;
                px[i * 4 + 3] = (byte)(255 * MathF.Max(line, glow));
            }
            return (w, w, px);
        }

        // the discs' middle and size (DS px): 64 and 48 screen pixels on whole ones at 1920 x 1080 (4.43 a DS pixel), so the figure's
        // two halves come out the same
        private const float ResDiscX = 69.53f, ResDisc = 14.449f, ResDiscSmall = 10.837f;

        // the names' line in a row's part of the cell
        private static float ResLine(float top, float bottom, bool compact) => (top + bottom) / 2 - (compact ? 0.766f : 0.31f);

        // the ROM's friend icon (multiplayer\friendconfig: a black person on orange, 12 x 26 px) as a round button: its own orange,
        // and its person traced as clean shapes, since its few soft pixels came out lopsided or fuzzy at this size (owner
        // 2026-12-26: "fully symetrical", "cleaned up a little theyre fuzzy"). One in the middle, two side by side, or one left of a
        // "+" of the same ink
        private static (int, int, byte[]) FriendDisc(UiTexture src, int n, int people, bool plus)
        {
            // (its brightest pixel is the ground's orange)
            int ground = 0;
            for (int i = 0; i < src.Width * src.Height; i++)
            {
                if (src.Rgba[i * 4 + 3] > 128 && src.Rgba[i * 4] > src.Rgba[ground * 4]) ground = i;
            }
            int red = src.Rgba[ground * 4], green = src.Rgba[ground * 4 + 1], blue = src.Rgba[ground * 4 + 2];
            // every straight edge on a whole screen pixel (two texels)
            static float Snap(float v) => 2 * MathF.Round(v / 2);
            float scale = (people == 2 ? 0.56f : 0.68f) * n / 26; // (a pixel of the ROM's person)
            float P(float v) => Snap(v * scale);
            float headX = 2.6f * scale, headY = 2.3f * scale, neck = P(5), round = 2 * scale, outer = P(5.7f), inner = P(3.6f), body = P(2.5f),
                pit = P(9.6f), hand = P(16.2f), fork = P(17), split = MathF.Max(2, P(0.5f)), feet = P(26), my = Snap((n - feet) / 2);
            bool Person(float x, float y)
            {
                x = MathF.Abs(x);
                if (x * x / (headX * headX) + (y - headY) * (y - headY) / (headY * headY) <= 1) return true;
                if (y < neck || y > feet || x > outer) return false;
                if (y < neck + round && x > outer - round) // the shoulder's corner
                    return (x - outer + round) * (x - outer + round) + (y - neck - round) * (y - neck - round) <= round * round;
                if (x > inner) return y <= hand;
                if (x > body) return y <= pit; // (the gap beside the body)
                return y <= fork || x >= split; // body, legs
            }
            float m0 = Snap(n * (people == 2 ? 44 : plus ? 44 : 64) / 128f), m1 = n - m0;
            float cx = Snap(n * 91 / 128f), cy = n / 2f, arm = Snap(n * 18 / 128f), thick = Snap(n * 6 / 128f);
            bool Ink(float x, float y)
            {
                float ax = MathF.Abs(x - cx), ay = MathF.Abs(y - cy);
                return plus && (ax <= arm && ay <= thick || ax <= thick && ay <= arm) || Person(x - m0, y - my)
                    || people == 2 && Person(x - m1, y - my);
            }
            const int sub = 4;
            byte[] px = new byte[n * n * 4];
            for (int y = 0; y < n; y++)
            {
                for (int x = 0; x < n; x++)
                {
                    float inked = 0; // (one shade per screen pixel, two texels: a half pixel made the head lopsided)
                    for (int k = 0; k < sub * sub; k++)
                    {
                        if (Ink(x / 2 * 2 + (k % sub + 0.5f) * 2 / sub, y / 2 * 2 + (k / sub + 0.5f) * 2 / sub)) inked++;
                    }
                    float a = inked / (sub * sub), dx = x + 0.5f - n / 2f, dy = y + 0.5f - n / 2f;
                    int o = (y * n + x) * 4;
                    px[o] = (byte)(red * (1 - a));
                    px[o + 1] = (byte)(green * (1 - a));
                    px[o + 2] = (byte)(blue * (1 - a));
                    px[o + 3] = (byte)(255 * Math.Clamp(n / 2f - MathF.Sqrt(dx * dx + dy * dy) + 0.5f, 0, 1));
                }
            }
            return (n, n, px);
        }

        // (MphRead.Tools -onlineresultsshots) an online match's RESULTS with these hunters' cards, no connection
        internal void OnlinePreviewResults(PlayerCard me, Dictionary<int, PlayerCard> cards, RosterMsg roster)
        {
            _previewMe = me;
            s_matchCards = cards;
            _roster = roster;
        }
    }
}
