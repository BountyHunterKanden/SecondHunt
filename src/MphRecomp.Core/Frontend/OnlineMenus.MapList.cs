using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.Linq;
using System.Threading.Tasks;
using MphRecomp.Arenas.Editor;
using MphRecomp.Online;

namespace MphRecomp.Frontend
{
    // MAP LIST (docs/MAP_EDITOR.md 9.3 L1 + L2; server 0.13.0, MphRecomp.Online.MapList): the players' maps on our server,
    // from the online hub's frame button left of HUNTER HUB. Left: SEARCH (the name keyboard), NEW / TOP / MINE, a page of
    // rows (title, maker, version, downloads) and PREV / NEXT. Right: the picked map's card (as the lobby's: credits,
    // licence, the maker's statement, remix) with GET (into received/ through MapShare.Store / StorePack: the same checks
    // as a host's copy), REPORT (9.3 L2, MapListLink.Report) and, on the player's own uploads, UNLIST. Each request opens
    // its own short connection (MapListLink), only when the player asks: nothing runs on its own and nothing in a match.
    public sealed partial class RecompMenus
    {
        private const int MlOpenCall = 4000, MlRowCall = 4001, MlSearchCall = 4010, MlSortCall = 4011, MlPrevCall = 4015, MlNextCall = 4016;
        private const int MlGetCall = 4017, MlReportCall = 4018, MlUnlistCall = 4019;
        private const int MlFirstCall = 4000, MlLastCall = 4019;
        private const int MlRows = MapListRules.PageSize / 2 - 2; // 8 a screen (a server page of 20 is two screens and a bit)
        private static readonly string[] MlSorts = { MapListRules.SortNew, MapListRules.SortTop, "mine" };

        // the frame button (menu units, as HUNTER HUB's), left of it
        private const float MlButtonX0 = 238, MlButtonX1 = 312;

        private static int s_onMapList = -1;
        private static bool IsMapListPage(int page) => page >= 0 && page == s_onMapList;

        private int _hMapList = -1, _mlPanel = -1, _mlSide = -1, _mlTitle = -1, _mlSearch = -1, _mlPrev = -1, _mlNext = -1;
        private int _mlGet = -1, _mlReport = -1, _mlUnlist = -1;
        private readonly int[] _mlRow = Unset(MlRows), _mlSort = Unset(3);

        private static string s_mlQuery = "", s_mlSortBy = MapListRules.SortNew;
        private int _mlServerPage, _mlOffset, _mlPick;
        private MapListMsg? _ml;
        private bool _mlLoading, _mlTyping;
        private string? _mlError, _mlNote, _mlBusy; // _mlBusy: the token on its way down
        private int _mlAsk; // (a newer request's answer wins)

        // the server has the map list (and the device can make maps); the PC preview shows it
        private bool MapListOn => MapShare.On && (_previewMe != null || Conn?.ServerAtLeast(MapListRules.SinceServer) == true);

        internal (int Page, int Button, int Rows) OnlineMapListPages => (s_onMapList, _hMapList, _ml?.Maps.Count ?? -1);
        internal (MapListMsg? List, string? Error, string? Note) OnlineMapListData => (_ml, _mlError, _mlNote);
        internal bool OnlineMapListOn => MapListOn;

        // the PC preview's page (-onlinemenu): sample maps, no server
        internal void OnlinePreviewMapList(MapListMsg list)
        {
            _ml = list;
            _mlServerPage = _mlOffset = _mlPick = 0;
            _mlLoading = false;
            _mlError = _mlNote = null;
            Redraw();
        }

        // ---- install ----

        private void InstallMapList(Func<int, MenuAction[], MenuPage> addFramePage, Func<int, float, float, float, float, int, MenuItem> input,
            Func<int, float, float, MenuItem> panelAt, Action<MenuPage, int> back, MenuItem title, MenuPage hub)
        {
            MenuItem Px(MenuPage page, float x, float y, float w, float h, int call) => page.AddItem(i => input(i, Mx(x), My(y), Mx(x + w), My(y + h), call));
            _hMapList = hub.AddItem(i => input(i, MlButtonX0, StButtonTop + 1, MlButtonX1, StButtonBottom - 1, MlOpenCall)).Index;

            MenuPage ml = addFramePage(s_onHub, new[] { Call(MenuKeys.R, MlNextCall), Call(MenuKeys.L, MlPrevCall) });
            s_onMapList = ml.Index;
            _mlPanel = ml.AddItem(i => panelAt(i, Mx(70), Mx(1150))).Index;
            _mlSide = ml.AddItem(i => panelAt(i, Mx(1190), Mx(1850))).Index;
            back(ml, s_onHub);
            _mlTitle = ml.AddItem(i => Clone(title, i, 0, 0, stringId: _strings.Add("MAP LIST"))).Index;
            _mlSearch = Px(ml, 100, 250, 600, 60, MlSearchCall).Index;
            for (int s = 0; s < _mlSort.Length; s++) _mlSort[s] = Px(ml, MlSortX(s), 250, 130, 60, MlSortCall + s).Index;
            for (int r = 0; r < MlRows; r++) _mlRow[r] = Px(ml, 100, MlRowY(r), 1020, 64, MlRowCall + r).Index;
            _mlPrev = Px(ml, 100, 920, 220, 60, MlPrevCall).Index;
            _mlNext = Px(ml, 900, 920, 220, 60, MlNextCall).Index;
            _mlUnlist = Px(ml, 1220, 830, 600, 60, MlUnlistCall).Index;
            _mlGet = Px(ml, 1220, 910, 290, 70, MlGetCall).Index;
            _mlReport = Px(ml, 1530, 910, 290, 70, MlReportCall).Index;
        }

        private void ApplyMapListSounds(Action<int, int, int, int> like)
        {
            like(s_onHub, _hMapList, MultiplayerMenu.CreateJoinPage, _soundListRow);
            foreach (int r in _mlRow.Append(_mlSearch).Append(_mlGet).Append(_mlReport).Append(_mlUnlist))
                like(s_onMapList, r, MultiplayerMenu.CreateJoinPage, _soundListRow);
            foreach (int a in _mlSort.Append(_mlPrev).Append(_mlNext)) like(s_onMapList, a, OptionBoxPage, _soundToggle);
        }

        private static float MlSortX(int s) => 730 + 140 * s;
        private static float MlRowY(int r) => 330 + 72 * r;

        // ---- showing ----

        private int MlCount => _ml == null ? 0 : Math.Clamp(_ml.Maps.Count - _mlOffset, 0, MlRows);
        private MapListing? MlPicked => _ml != null && _mlOffset + _mlPick < _ml.Maps.Count && _mlPick < MlCount ? _ml.Maps[_mlOffset + _mlPick] : null;
        private bool MlMore => _ml != null && (_mlOffset + MlRows < _ml.Maps.Count || _ml.More);
        private bool MlLess => _mlOffset > 0 || _mlServerPage > 0;

        private void EnterMapList(MenuEngine menu)
        {
            bool typed = _mlTyping;
            _mlTyping = false;
            if (!typed && _lastPage == s_onHub)
            {
                _mlNote = null;
                FetchMapList(0);
            }
            ShowMapList(menu, focus: !typed);
            if (typed) menu.SetState(_mlSearch, MenuState.Focused);
        }

        private void ShowMapList(MenuEngine menu, bool focus)
        {
            int count = MlCount;
            int lost = -2;
            void Keep(int item, bool on, int r)
            {
                if (!on && item >= 0 && menu.ItemState(item) == MenuState.Focused) lost = r;
                Show(menu, item, on);
            }
            for (int r = 0; r < MlRows; r++) Keep(_mlRow[r], r < count, r);
            Keep(_mlPrev, MlLess, -1);
            Keep(_mlNext, MlMore, -1);
            MapListing? m = MlPicked;
            Keep(_mlGet, m != null, -1);
            Keep(_mlReport, m != null, -1);
            Keep(_mlUnlist, m?.Own == true, -1);
            int f = menu.FocusedItem();
            int row = Array.IndexOf(_mlRow, f);
            if (row >= 0 && row < count) _mlPick = row;
            if (lost >= 0 && count > 0) menu.Focus(_mlRow[Math.Min(lost, count - 1)]);
            else if (focus || lost == -1 || f < 0) menu.Focus(count > 0 ? _mlRow[Math.Min(_mlPick, count - 1)] : _mlSearch);
        }

        // ---- fetching ----

        private void FetchMapList(int serverPage)
        {
            if (_previewMe != null) return;
            int ask = ++_mlAsk;
            _mlLoading = true;
            _mlError = null;
            string query = s_mlQuery, sort = s_mlSortBy;
            bool mine = sort == "mine";
            var clock = Stopwatch.StartNew();
            Task.Run(async () =>
            {
                try
                {
                    MapListMsg m = await MapListLink.RunAsync((c, _) => MapList.ListAsync(c, query, mine ? MapListRules.SortNew : sort, serverPage, mine));
                    Console.WriteLine($"map list: page {serverPage} ({sort}{(query.Length > 0 ? ", \"" + query + "\"" : "")}): {m.Maps.Count} of {m.Total} in {clock.ElapsedMilliseconds} ms");
                    Post(() =>
                    {
                        if (ask != _mlAsk) return;
                        _ml = m;
                        _mlServerPage = serverPage;
                        _mlOffset = 0;
                        _mlPick = 0;
                        _mlLoading = false;
                        if (_onlineMenu?.Page?.Index == s_onMapList) ShowMapList(_onlineMenu, false);
                        Redraw();
                    });
                }
                catch (Exception ex) when (ex is OnlineException or System.Net.WebSockets.WebSocketException or OperationCanceledException
                    or ObjectDisposedException or InvalidOperationException or System.Net.Http.HttpRequestException or System.IO.IOException)
                {
                    Console.WriteLine($"map list: page {serverPage} failed: {ex.Message}");
                    Post(() =>
                    {
                        if (ask != _mlAsk) return;
                        _mlError = MapListLink.Why(ex);
                        _mlLoading = false;
                        Redraw();
                    });
                }
            });
        }

        // GET: the copy and its pack into received/ (the checks a host's copy gets), then the lobby's arena list has it
        private void GetMap(MapListing m)
        {
            if (_mlBusy != null) return;
            if (MapShare.Has(m.Token) && !MapShare.PackMissing(m.Token))
            {
                _mlNote = "it's on this device already: pick it as the arena in a lobby.";
                return;
            }
            _mlBusy = m.Token;
            _mlNote = "downloading " + Fit(m.Title.ToLowerInvariant(), 24) + "...";
            var clock = Stopwatch.StartNew();
            Task.Run(async () =>
            {
                string note;
                try
                {
                    (byte[] map, byte[]? pack) = await MapListLink.RunAsync((c, server) => MapList.DownloadAsync(c, server, m.Token));
                    long fetched = clock.ElapsedMilliseconds;
                    string? kept = MapShare.Store(map, m.Token);
                    string? packKept = kept != null && pack != null ? MapShare.StorePack(pack, m.Token) : null;
                    Console.WriteLine($"map list: GET {m.Token} {m.MapId} v{m.Version}: {map.Length / 1024} KB + pack {(pack?.Length ?? 0) / 1024} KB"
                        + $" in {fetched} ms, kept in {clock.ElapsedMilliseconds - fetched} ms ({(kept != null ? "ok" : "refused")}{(pack != null ? packKept != null ? ", pack ok" : ", pack refused" : "")})");
                    note = kept == null ? "the map didn't pass this device's checks: it wasn't kept."
                        : pack != null && packKept == null ? "got it, but its texture pack didn't pass the checks: it plays with the library look."
                        : "got it: pick it as the arena when you host a lobby.";
                }
                catch (Exception ex) when (ex is OnlineException or System.Net.WebSockets.WebSocketException or OperationCanceledException
                    or ObjectDisposedException or InvalidOperationException or System.Net.Http.HttpRequestException or System.IO.IOException)
                {
                    Console.WriteLine($"map list: GET {m.Token} failed: {ex.Message}");
                    note = "couldn't download it: " + MapListLink.Why(ex) + ".";
                }
                Post(() =>
                {
                    _mlBusy = null;
                    _mlNote = note;
                    Redraw();
                });
            });
        }

        private void UnlistMap(MapListing m)
        {
            Import.Popup?.Ask($"take {Fit(m.Title.ToLowerInvariant(), 28)} off the map list?\n\nplayers who have it keep it. you can upload it again from the map maker's PUBLISH.", yes =>
            {
                if (!yes) return;
                Task.Run(async () =>
                {
                    string note;
                    try
                    {
                        bool done = await MapListLink.RunAsync((c, _) => MapList.UnlistAsync(c, m.Token));
                        note = done ? "taken off the map list." : "it wasn't on the list any more.";
                    }
                    catch (Exception ex) when (ex is OnlineException or System.Net.WebSockets.WebSocketException or OperationCanceledException
                        or ObjectDisposedException or InvalidOperationException or System.IO.IOException)
                    {
                        note = "couldn't take it off: " + MapListLink.Why(ex) + ".";
                    }
                    Post(() =>
                    {
                        _mlNote = note;
                        FetchMapList(_mlServerPage);
                        Redraw();
                    });
                });
            });
        }

        // ---- calls ----

        private void MapListCall(MenuEngine menu, int call)
        {
            switch (call)
            {
            case MlOpenCall:
                if (MapListOn) menu.GoTo(s_onMapList);
                return;
            case >= MlRowCall and < MlRowCall + MlRows:
                _mlPick = call - MlRowCall;
                ShowMapList(menu, false);
                if (menu.Page != null) menu.Focus(_mlGet);
                return;
            case MlSearchCall:
                if (EditText == null)
                {
                    Import.Popup?.Inform(FrontendSession.WorkInProgressText);
                    return;
                }
                _mlTyping = true; // (the hub's connection stays up on the keyboard's page)
                EditText(menu, s_mlQuery, MapListRules.QueryMax, s_onMapList, text =>
                {
                    if (text == null) return;
                    s_mlQuery = text.Trim();
                    FetchMapList(0);
                }, prompt: "search the map list:\ntitle, maker or map id.");
                return;
            case >= MlSortCall and < MlSortCall + 3:
                s_mlSortBy = MlSorts[call - MlSortCall];
                FetchMapList(0);
                return;
            case MlPrevCall:
                if (_mlOffset > 0) _mlOffset = Math.Max(0, _mlOffset - MlRows);
                else if (_mlServerPage > 0) FetchMapList(_mlServerPage - 1);
                _mlPick = 0;
                ShowMapList(menu, false);
                return;
            case MlNextCall:
                if (_ml != null && _mlOffset + MlRows < _ml.Maps.Count) _mlOffset += MlRows;
                else if (_ml?.More == true) FetchMapList(_mlServerPage + 1);
                _mlPick = 0;
                ShowMapList(menu, false);
                return;
            case MlGetCall:
                if (MlPicked is MapListing g) GetMap(g);
                return;
            case MlReportCall:
                if (MlPicked is MapListing r && Import.Popup != null)
                {
                    MapListLink.Report(Import.Popup, new MapReportReq { Token = r.Token, MapId = r.MapId, Title = r.Title, Author = r.Author,
                        Creator = r.Creator, Where = "list" });
                }
                return;
            case MlUnlistCall:
                if (MlPicked is MapListing u && u.Own) UnlistMap(u);
                return;
            }
        }

        // ---- drawing ----

        private void DrawMapListButton(Dictionary<int, List<WidgetTri>> glows)
        {
            if (_hMapList < 0 || !MapListOn) return;
            Fill(MlButtonX0, StButtonTop, MlButtonX1, StButtonBottom, 0, 0, 0, 0.43f, _hMapList);
            Box(MlButtonX0, StButtonTop, MlButtonX1, StButtonBottom, _hMapList);
            Glow(glows, _hMapList, MlButtonX0, StButtonTop, MlButtonX1, StButtonBottom, _hMapList);
            const string label = "map list";
            float size = MathF.Min(1, (MlButtonX1 - MlButtonX0 - 4) / MathF.Max(1, _drawMenu!.Font.Measure(label)));
            TextS(label, (MlButtonX0 + MlButtonX1) / 2, StButtonTop - (StButtonTop - StButtonBottom - 8 * size) / 2, 2, Orange, _hMapList, size);
        }

        private void Button(int item, float x, float y, float w, float h, string label, Dictionary<int, List<WidgetTri>> glows, bool dim = false)
        {
            Fill(Mx(x), My(y), Mx(x + w), My(y + h), 0, 0, 0, 0.43f, item);
            Box(Mx(x), My(y), Mx(x + w), My(y + h), item);
            Glow(glows, item, Mx(x), My(y), Mx(x + w), My(y + h), item);
            TextS(label, Mx(x + w / 2), My(y + h / 2 - 14), 2, dim ? OnGrey : Orange, item, SizeM);
        }

        private void DrawMapList(Dictionary<int, List<WidgetTri>> glows)
        {
            int tag = _mlTitle;
            // the card follows the focused row (D-pad / stick), not only a pressed one
            int focusRow = Array.IndexOf(_mlRow, _drawMenu!.FocusedItem());
            if (focusRow >= 0 && focusRow < MlCount) _mlPick = focusRow;
            HubHeader(74, 1146, 200, "maps", tag);
            HubHeader(1194, 1846, 200, "map card", tag);
            // SEARCH and the sort tabs
            Fill(Mx(100), My(250), Mx(700), My(310), 0, 0, 0, 0.35f, _mlSearch);
            Box(Mx(100), My(250), Mx(700), My(310), _mlSearch);
            Glow(glows, _mlSearch, Mx(100), My(250), Mx(700), My(310), _mlSearch);
            TextS(s_mlQuery.Length > 0 ? "search: " + Fit(s_mlQuery.ToLowerInvariant(), 26) : "search...", Mx(116), My(266), 0,
                s_mlQuery.Length > 0 ? White : OnGrey, _mlSearch, SizeM);
            string[] sortNames = { "new", "top", "mine" };
            for (int s = 0; s < _mlSort.Length; s++)
            {
                int item = _mlSort[s];
                bool on = s_mlSortBy == MlSorts[s];
                Fill(Mx(MlSortX(s)), My(250), Mx(MlSortX(s) + 130), My(310), on ? HeaderBar.R : 0, on ? HeaderBar.G : 0, on ? HeaderBar.B : 0, on ? 1 : 0.35f, item);
                Box(Mx(MlSortX(s)), My(250), Mx(MlSortX(s) + 130), My(310), item);
                Glow(glows, item, Mx(MlSortX(s)), My(250), Mx(MlSortX(s) + 130), My(310), item);
                TextS(sortNames[s], Mx(MlSortX(s) + 65), My(266), 2, on ? Dark : Pale, item, SizeM);
            }
            if (_previewMe == null && HubOffline() is (string first, string second) && _ml == null)
            {
                HubNote(first, second, 610, 520, tag);
                return;
            }
            if (_ml == null || _mlLoading && _ml.Maps.Count == 0)
            {
                HubNote(_mlError != null ? "can't load the map list." : "loading...", _mlError ?? "", 610, 520, tag);
                return;
            }
            int count = MlCount;
            for (int r = 0; r < count; r++)
            {
                MapListing m = _ml.Maps[_mlOffset + r];
                int item = _mlRow[r];
                float y = MlRowY(r);
                bool picked = r == _mlPick;
                Fill(Mx(100), My(y), Mx(1120), My(y + 64), 0, 0, 0, picked ? 0.55f : 0.35f, item);
                Box(Mx(100), My(y), Mx(1120), My(y + 64), item);
                Glow(glows, item, Mx(100), My(y), Mx(1120), My(y + 64), item);
                TextS(Fit(m.Title.ToLowerInvariant(), 30), Mx(116), My(y + 6), 0, m.Own ? Cyan : White, item, SizeM);
                TextS(Fit($"by {m.Author.ToLowerInvariant()} - v{m.Version}", 40), Mx(116), My(y + 36), 0, Pale, item, SizeX);
                TextS(m.Downloads.ToString("N0", CultureInfo.InvariantCulture) + (m.Downloads == 1 ? " download" : " downloads"), Mx(1104), My(y + 6), 1, Pale, item, SizeX);
                if (MapShare.Has(m.Token)) TextS("on this device", Mx(1104), My(y + 36), 1, Cyan, item, SizeX);
            }
            if (count == 0)
            {
                HubNote(s_mlSortBy == "mine" ? "you haven't uploaded a map yet." : s_mlQuery.Length > 0 ? "no maps match." : "no maps yet.",
                    s_mlSortBy == "mine" ? "upload one from the map maker's publish." : "", 610, 520, tag);
            }
            int shownFrom = _mlServerPage * MapListRules.PageSize + _mlOffset;
            if (count > 0) TextS($"{shownFrom + 1}-{shownFrom + count} of {_ml.Total}", Mx(610), My(936), 2, Pale, tag, SizeX);
            if (MlLess) Button(_mlPrev, 100, 920, 220, 60, "< prev", glows);
            if (MlMore) Button(_mlNext, 900, 920, 220, 60, "next >", glows);

            // the picked map's card
            if (MlPicked is not MapListing p)
            {
                if (_mlNote != null) DrawNote(tag);
                return;
            }
            float cy = 254;
            void Line(string text, (float R, float G, float B) colour, float size, float step = 34)
            {
                if (cy > 790) return;
                TextS(Fit(text, 36), Mx(1220), My(cy), 0, colour, tag, size); // (36 at SizeX fills the card's width; 40 ran past its edge)
                cy += step;
            }
            Line(p.Title.ToLowerInvariant(), White, SizeS, 52);
            Line($"by {p.Author.ToLowerInvariant()} - v{p.Version}", Pale, SizeM);
            Line("uploaded by " + HubName(p.Uploader.Name, p.Uploader.Tag), Pale, SizeX);
            Line(Size(p.Bytes + p.PackBytes) + (p.Pack != null ? " with its texture pack" : ", library textures"), Pale, SizeX);
            if (p.Modes.Count > 0) Line("modes: " + string.Join(", ", p.Modes).ToLowerInvariant(), Pale, SizeX, 44);
            void List(string head, List<string> items, int max)
            {
                if (items.Count == 0) return;
                Line(head, Orange, SizeX);
                foreach (string c in items.Take(max)) Line(c.StartsWith("imported: ", StringComparison.OrdinalIgnoreCase) ? c["imported: ".Length..] : c, White, SizeX);
                if (items.Count > max) Line($"+ {items.Count - max} more", OnGrey, SizeX);
            }
            List("credits:", p.Credits, MapLicence.CardCredits);
            List("licence:", p.Licence, MapLicence.CardLicence);
            if (p.Rights) Line("maker: made it or has permission", Pale, SizeX);
            if (p.Rights && !string.IsNullOrWhiteSpace(p.RightsSource)) Line("source: " + p.RightsSource, Pale, SizeX);
            Line(p.AllowRemix ? "remix: allowed" : "remix: not allowed", Pale, SizeX);
            if (_mlNote != null) DrawNote(tag);
            if (p.Own) Button(_mlUnlist, 1220, 830, 600, 60, "unlist (take off the list)", glows);
            bool have = MapShare.Has(p.Token);
            Button(_mlGet, 1220, 910, 290, 70, _mlBusy == p.Token ? "getting..." : have ? "on device" : "get", glows, dim: have || _mlBusy != null);
            Button(_mlReport, 1530, 910, 290, 70, "report", glows);
        }

        private void DrawNote(int tag) => TextS(Fit(_mlNote!, 46), Mx(1520), My(_ml?.Maps.Count > 0 && MlPicked?.Own == true ? 790 : 860), 2, Cyan, tag, SizeX);

        private static string Size(long bytes) => bytes >= 1 << 20 ? $"{bytes / (double)(1 << 20):0.0} MB" : $"{Math.Max(1, bytes / 1024)} KB";
    }
}
