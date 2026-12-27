using System;
using System.Collections.Generic;

// Places the DS menu's two screens on one screen of ANY aspect ratio. The menu engine produces triangles in menu space
// (both DS screens, Y up, the seam at y = 0); a layout cuts that space into regions and puts each region on the canvas
// with an anchor (a point of the canvas as a fraction of its size), a pivot (the matching point of the region), an
// offset and a scale. Sizes are in canvas UNITS: the canvas is always VirtualHeight units tall and as wide as its
// aspect ratio makes it (426.7 at 16:9, 533 at 20:9, 320 at 4:3), so anchoring to edges is what makes a layout adapt.
// Each menu item goes wholly to the first region that contains its centre, so no widget or label is ever cut in two.
namespace MphRecomp.Frontend
{
    public enum LayoutKind { SideBySide, Overlay, MainFamily, Stacked, Setup, Ending }

    public sealed class LayoutRegion
    {
        public string Name { get; init; } = "";
        // source rectangle in menu space (Y up)
        public float X0 { get; init; }
        public float Y0 { get; init; }
        public float X1 { get; init; }
        public float Y1 { get; init; }
        // destination: canvas anchor (0..1, Y down), region pivot (0..1 from the region's top-left), offset + scale
        public float AnchorX { get; init; } = 0.5f;
        public float AnchorY { get; init; } = 0.5f;
        public float PivotX { get; init; } = 0.5f;
        public float PivotY { get; init; } = 0.5f;
        public float OffsetX { get; init; }
        public float OffsetY { get; init; }
        public float Scale { get; init; } = 1;
        // only texts (true) or only widgets (false) go to this region; null: both
        public bool? Texts { get; init; }
        // a bottom band (the description band) that narrows and moves sideways to fit between the bottom corners' contents
        // on narrow canvases instead of running under them (a user's ~1.41:1 tablet, 2026-11-14: the file select's band
        // ran under SAVE DATA and MOVIES)
        public bool FitBetweenCorners { get; init; }
        // the menu x range this region's items actually draw in, when it's much narrower than the region (the band fit's
        // bounds); null: X0..X1
        public float? ContentX0 { get; init; }
        public float? ContentX1 { get; init; }

        public bool Contains(float x, float y) => x >= X0 && x <= X1 && y >= Y0 && y <= Y1;
    }

    // A resolved placement: canvas pixel = (menu point - SrcOrigin) * (Sx, -Sy) + Dst
    public readonly record struct Placement(float SrcX, float SrcY, float Scale, float DstX, float DstY)
    {
        public (float X, float Y) ToCanvas(float x, float y) => (DstX + (x - SrcX) * Scale, DstY - (y - SrcY) * Scale);
        public (float X, float Y) ToMenu(float cx, float cy) => (SrcX + (cx - DstX) / Scale, SrcY - (cy - DstY) / Scale);
    }

    public sealed class MenuLayout
    {
        public const float VirtualHeight = 240;

        public LayoutKind Kind { get; }
        public IReadOnlyList<LayoutRegion> Regions { get; }

        // the canvas width (units) the composition needs at its regions' own scales: a narrower canvas shrinks every
        // region's scale and offset by the same factor (0 = never)
        private readonly float _needWidth;

        private MenuLayout(LayoutKind kind, IReadOnlyList<LayoutRegion> regions, float needWidth = 0)
        {
            Kind = kind;
            Regions = regions;
            _needWidth = needWidth;
        }

        // the two DS screens in menu space
        public const float TopY0 = 0, TopY1 = 192, BottomY0 = -192, BottomY1 = 0;

        // Pick a layout for a page from its data: the pages that carry the game's logo (title, main menu, options,
        // file select, records...) get the combined main-menu composition; the boot logos overlay; the rest sit side
        // by side until they get their own composition.
        // `dual`: the player chose the side-by-side menu layout in RECOMP SETTINGS
        public static MenuLayout For(MenuFile file, MenuPage page, bool dual = false)
        {
            if (page.Index == 0) return Stacked(); // the white screen shows both screens at once (Nintendo / ACTIMAGINE)
            if (page.Index <= 5) return Overlay();
            if (page.Index == FrontendSession.OptionsPage && RecompMenus.OptionsWidened) return Options(dual);
            // one wide screen in either menu layout: the cards don't fit a DS screen
            if (RecompMenus.IsImportCardsPage(page)) return ImportCards();
            bool extra = false; // the recomp's own additions to a ROM page, placed right of the touch screen
            foreach (MenuItem item in page.Items)
            {
                if (item.X >= 256) extra = true;
            }
            if (dual) return SideBySide(extra);
            // 14..17 are overlays the menu shows on top of its logo pages (BEGIN GAME and its fade, the connection
            // pages): they go where the logo pages' controls go
            if (page.Index >= 14 && page.Index <= 17) return MainFamily();
            if (MultiplayerMenu.IsSetupPage(page)) return Setup(modePage: page.Index == MultiplayerMenu.ModePage, backArrow: page.Index != MultiplayerMenu.ResultsPage);
            if (MultiplayerMenu.IsCardPage(page)) return License();
            if (RecompMenus.IsReplaysPage(page)) return Replays();
            if (RecompMenus.IsOnlinePage(page)) return Replays(online: true); // ONLINE PLAY's pages: the same widened setup look (OnlineMenus.cs)
            if (RecompMenus.IsSectionMenuPage(page)) return Replays(); // CONTROLS' and SECOND HUNT SETTINGS' section pages (RecompMenus.Controls.cs)
            // the credits (6-12) and the ending's results (49 / 50) as one screen each (owner 2026-10-07, Reports R3 / R6)
            if (page.Index is >= GameEnding.CreditsPage and <= 12) return Credits();
            if (page.Index is GameEnding.GoodPage or GameEnding.BadPage) return EndingResults();
            // the keypad and the name keyboard (owner 2026-10-07 ~22:27: "the enter address [and the keyboard] should both be
            // wide one screen as well")
            if (MultiplayerMenu.IsKeypadPage(page)) return Keypad();
            if (MultiplayerMenu.IsKeyboardPage(page)) return Keyboard();
            foreach (MenuItem item in page.Items)
            {
                foreach (MenuItemState s in item.States)
                {
                    if (s.WidgetIndex >= 0 && file.Widgets[s.WidgetIndex].ModelPath.EndsWith("toplogo_Model.bin", StringComparison.OrdinalIgnoreCase))
                    {
                        return MainFamily(actionsAboveRight: page.Index == FileSelect.Page, pagingLeft: page.Index == MovieGallery.SecondPage,
                            deleteAll: RecompMenus.IsSongListPage(page));
                    }
                }
            }
            return SideBySide(extra);
        }

        // The two DS screens next to each other; with `extra`, smaller, and the recomp's column after the touch screen.
        // needWidth: both screens (and the column) shrink to fit a canvas narrower than 16:9, as the other layouts do --
        // without it a 4:3 window cut the touch screen off past DS x ~183 (page 57's down arrow drawn and tapped off the
        // canvas, -menutapcheck 2026-10-14)
        public static MenuLayout SideBySide(bool extra = false)
        {
            if (!extra)
            {
                return new(LayoutKind.SideBySide, new[]
                {
                    new LayoutRegion { Name = "top", X0 = 0, Y0 = TopY0, X1 = 256, Y1 = TopY1, AnchorX = 0.5f, PivotX = 1, OffsetX = -4, Scale = 0.82f },
                    new LayoutRegion { Name = "bottom", X0 = 0, Y0 = BottomY0, X1 = 256, Y1 = BottomY1, AnchorX = 0.5f, PivotX = 0, OffsetX = 4, Scale = 0.82f },
                }, needWidth: 2 * (256 * 0.82f + 4));
            }
            const float s = 0.68f;
            return new(LayoutKind.SideBySide, new[]
            {
                new LayoutRegion { Name = "top", X0 = 0, Y0 = TopY0, X1 = 256, Y1 = TopY1, AnchorX = 0.5f, PivotX = 1, OffsetX = -4 - 38 * s, Scale = s },
                new LayoutRegion { Name = "bottom", X0 = 0, Y0 = BottomY0, X1 = 256, Y1 = BottomY1, AnchorX = 0.5f, PivotX = 0, OffsetX = 4 - 38 * s, Scale = s },
                new LayoutRegion { Name = "extra", X0 = 256, Y0 = BottomY0, X1 = 332, Y1 = BottomY1, AnchorX = 0.5f, PivotX = 0, OffsetX = 4 + 218 * s, Scale = s },
            }, needWidth: 2 * (294 * s + 4));
        }

        // The two screens one above the other, as the DS holds them, fitting the canvas height.
        public static MenuLayout Stacked() => new(LayoutKind.Stacked, new[]
        {
            new LayoutRegion { Name = "top", X0 = 0, Y0 = TopY0, X1 = 256, Y1 = TopY1, PivotY = 1, Scale = 0.62f },
            new LayoutRegion { Name = "bottom", X0 = 0, Y0 = BottomY0, X1 = 256, Y1 = BottomY1, PivotY = 0, Scale = 0.62f },
        });

        public static MenuLayout Overlay() => new(LayoutKind.Overlay, new[]
        {
            new LayoutRegion { Name = "top", X0 = 0, Y0 = TopY0, X1 = 256, Y1 = TopY1, Scale = 1.2f },
            new LayoutRegion { Name = "bottom", X0 = 0, Y0 = BottomY0, X1 = 256, Y1 = BottomY1, Scale = 1.2f },
        });

        // Logo across the top, the touch screen's controls in the middle, the top screen's description band at the
        // bottom, and the touch screen's footer row (back / save / paging) pinned to the canvas corners.
        // actionsAboveRight: the file select's COPY / DELETE (the middle of its footer row, under the description band
        // otherwise) go in a row above MOVIES, DELETE over it, in the game's left-to-right order; the corner starts at x 166
        // there, so DELETE (x 160.5) stays in the middle. SAVE DATA (FileSelect.BindTransfer) sits under the footer in
        // menu space (x ~172, 64 lower: nothing else is there, so its touch area can't cover DELETE's, owner 2026-11-07:
        // "when you press delete on a save it brings up the import screen"), and "footer-saves" draws it in the corner
        // row under COPY, 11 menu pixels further left than footer-right would (x 161 lines up with COPY's x 94 in
        // footer-mid); x 0..512 holds it through its slide in from off screen.
        // pagingLeft: MOVIES' second page, whose PREVIOUS arrow (x ~148-179) sits left of its label (x 187): the corner
        // takes both, so the arrow stays beside its label (it fell in the footer's middle before)
        // deleteAll: the song list, whose DELETE ALL reaches y -156 (its top edge took no taps; as ImportCards)
        public static MenuLayout MainFamily(bool actionsAboveRight = false, bool pagingLeft = false, bool deleteAll = false) => new(LayoutKind.MainFamily, Present(new[]
        {
            new LayoutRegion { Name = "footer-left", X0 = 0, Y0 = -192, X1 = 64, Y1 = -160, AnchorX = 0, AnchorY = 1, PivotX = 0, PivotY = 1, OffsetX = 6, OffsetY = -4, Scale = 0.9f, ContentX1 = 40 },
            new LayoutRegion { Name = "footer-right", X0 = pagingLeft ? 140 : actionsAboveRight ? 166 : 176, Y0 = -192, X1 = 256, Y1 = deleteAll ? -156 : -160, AnchorX = 1, AnchorY = 1, PivotX = 1, PivotY = 1, OffsetX = -6, OffsetY = -4, Scale = 0.9f },
            actionsAboveRight
                // x 161 (DELETE) lands where footer-right puts x 228 (MOVIES): 13 menu pixels further in than its right edge
                ? new LayoutRegion { Name = "footer-mid", X0 = 64, Y0 = -192, X1 = 176, Y1 = -160, AnchorX = 1, AnchorY = 1, PivotX = 1, PivotY = 1, OffsetX = -6 - 13 * 0.9f, OffsetY = -4 - 40 * 0.9f, Scale = 0.9f }
                : new LayoutRegion { Name = "footer-mid", X0 = 64, Y0 = -192, X1 = 176, Y1 = -160, AnchorX = 0.5f, AnchorY = 1, PivotX = 0.5f, PivotY = 1, OffsetY = -4, Scale = 0.9f },
            actionsAboveRight
                ? new LayoutRegion { Name = "footer-saves", X0 = 0, Y0 = -192 - FileSelect.TransferDrop, X1 = 512, Y1 = -160 - FileSelect.TransferDrop, AnchorX = 1, AnchorY = 1, PivotX = 0.5f, PivotY = 1, OffsetX = -6 - FileSelect.TransferShift * 0.9f, OffsetY = -4, Scale = 0.9f, ContentX0 = FileSelect.TransferContentX0, ContentX1 = FileSelect.TransferContentX1 }
                : null,
            new LayoutRegion { Name = "extra", X0 = 256, Y0 = -160, X1 = 332, Y1 = 0, AnchorX = 1, AnchorY = 0, PivotX = 1, PivotY = 0, OffsetX = -8, OffsetY = 64, Scale = 0.76f },
            new LayoutRegion { Name = "controls", X0 = 0, Y0 = -160, X1 = 256, Y1 = 0, AnchorX = 0.5f, AnchorY = 0, PivotX = 0.5f, PivotY = 0, OffsetY = 64, Scale = 0.76f },
            new LayoutRegion { Name = "logo", X0 = 0, Y0 = 60, X1 = 256, Y1 = 192, AnchorX = 0.5f, AnchorY = 0, PivotX = 0.5f, PivotY = 0, Scale = 0.5f },
            new LayoutRegion { Name = "info", X0 = 0, Y0 = 0, X1 = 256, Y1 = 60, AnchorX = 0.5f, AnchorY = 1, PivotX = 0.5f, PivotY = 1, OffsetY = -2, Scale = 0.86f, FitBetweenCorners = true },
        }));

        // a layout's regions without the ones it leaves out (null)
        private static LayoutRegion[] Present(LayoutRegion?[] regions) => Array.FindAll(regions, r => r != null)!;

        // The multiplayer setup pages (frame group 7, CREATE OR JOIN to the lobby) as ONE combined screen (owner
        // 2026-10-07): the touch screen's controls in the middle, the top screen's left boxes (SETTINGS / DESCRIPTION,
        // ADVANCED) pinned to the left edge and its right boxes (GAME MODE, ARENA with the preview, PLAYERS) to the right,
        // the menus' backdrop over the whole canvas. Below ~20:9 everything shrinks together to fit the width.
        public const float SetupSplitX = 124;
        // the mode page's description box (MultiplayerMenu.ModeDescription.cs): its scale, and its width in menu units (the
        // mode panel's on the canvas: x -4.3..258.1 at the touch scale)
        public const float SetupDescScale = 0.9f, SetupDescWidth = 262.4f * 1.1f / SetupDescScale;

        // (owner 2026-10-16: the back arrow in the bottom left corner, as HUNTER LICENSE's and REPLAYS'; on the mode page
        // the descriptions in a box of their own under the panel, a little smaller than the touch screen, the box's top 3
        // canvas units under the panel's bottom edge)
        public static MenuLayout Setup(bool modePage = false, bool backArrow = true)
        {
            const float touch = 1.1f, side = 0.7f, margin = 4;
            var regions = new List<LayoutRegion>
            {
                // (the back arrow: x 10..30, y -182..-162 on every setup page; the rules pages' OK at x 196+ stays)
                new LayoutRegion { Name = "back", X0 = 0, Y0 = BottomY0, X1 = 40, Y1 = -158, AnchorX = 0, AnchorY = 1, PivotX = 0, PivotY = 1, OffsetX = 6, OffsetY = -4, Scale = 0.9f },
            };
            // (RESULTS has no back arrow: its 8th player's name, compact at x 38, y -161, went to the corner instead, 2026-12-26)
            if (!backArrow) regions.Clear();
            if (modePage)
            {
                const float top = MultiplayerMenu.DescPanelBottom - 1.5f, panelBottom = -MultiplayerMenu.DescPanelBottom + BottomY0 / 2;
                regions.Add(new LayoutRegion
                {
                    Name = "description", X0 = 40, Y0 = -230, X1 = 216, Y1 = top, AnchorX = 0.5f, AnchorY = 0.5f, PivotX = 0.5f, PivotY = 0,
                    OffsetY = panelBottom * touch + 3, Scale = SetupDescScale,
                });
            }
            regions.Add(new LayoutRegion { Name = "controls", X0 = 0, Y0 = BottomY0, X1 = 256, Y1 = BottomY1, AnchorX = 0.5f, AnchorY = 0.5f, Scale = touch });
            regions.Add(new LayoutRegion { Name = "left", X0 = 0, Y0 = TopY0, X1 = SetupSplitX, Y1 = TopY1, AnchorX = 0, PivotX = 0, OffsetX = margin, Scale = side });
            regions.Add(new LayoutRegion { Name = "right", X0 = SetupSplitX, Y0 = TopY0, X1 = 256, Y1 = TopY1, AnchorX = 1, PivotX = 1, OffsetX = -margin, Scale = side });
            return new(LayoutKind.Setup, regions, needWidth: 256 * touch + 256 * side + 4 * margin);
        }

        // HUNTER LICENSE (page 60 as the multiplayer menu's card) as ONE combined screen (owner 2026-10-07: "I wanted a 16:9
        // screen"; 2026-10-08: "center everything ... center the license, reduce the size of the ranking points and next rank
        // info area ... put the edit name button in the corner in the right opposite the back button", "completely
        // eliminating the you are part"): the whole top screen (title, card, tabs, ranking points) in the middle at the
        // setup pages' touch scale (MultiplayerMenu.BindCard narrows the ranking box and hides "you are:"), the back arrow
        // and EDIT NAME in the bottom corners as the main menus' footer, IMPORT LICENSE (owner 2026-11-06: BindCard clones EDIT NAME
        // MultiplayerMenu.ImportDx to the right, off the touch screen; 11-07: "it should be next to edit name") just left of EDIT NAME. The touch screen's empty roster panel (no roster
        // yet) has no region, so it isn't drawn; a one-point region at the popup's centre puts the game's box in the middle
        // of the canvas. Kind Setup: the same backdrop over the whole canvas. Below its width it all shrinks to fit.
        public static MenuLayout License()
        {
            const float scale = 1.1f;
            return new(LayoutKind.Setup, new[]
            {
                new LayoutRegion { Name = "back", X0 = 0, Y0 = -192, X1 = 64, Y1 = -150, AnchorX = 0, AnchorY = 1, PivotX = 0, PivotY = 1, OffsetX = 6, OffsetY = -4, Scale = 0.9f },
                // EDIT NAME (label x 81..135, y -193..-185, its icon above): 10 menu px in from the corner, as back's icon
                new LayoutRegion { Name = "edit", X0 = 70, Y0 = -203, X1 = 145, Y1 = -145, AnchorX = 1, AnchorY = 1, PivotX = 1, PivotY = 1, OffsetX = -6, OffsetY = -4, Scale = 0.9f },
                // IMPORT LICENSE (its icon x 270..345, the label wrapped to two lines under it): 50 canvas px in from the edge, between EDIT NAME
                // and the ranking box (Odin 11-07: at -75.5 it sat on the box's right end)
                new LayoutRegion { Name = "import", X0 = 260, Y0 = -203, X1 = 355, Y1 = -145, AnchorX = 1, AnchorY = 1, PivotX = 1, PivotY = 1, OffsetX = -50, OffsetY = -4, Scale = 0.9f },
                new LayoutRegion { Name = "popup", X0 = 127.5f, Y0 = -88.5f, X1 = 128.5f, Y1 = -87.5f, Scale = scale },
                new LayoutRegion { Name = "card", X0 = 0, Y0 = TopY0, X1 = 256, Y1 = TopY1, Scale = scale },
                // (needWidth: from IMPORT LICENSE past the ranking box to the back arrow's side; at the card's own 290 it sat on
                // the box's right end on 4:3 screens, in public 0.6.2 too)
            }, needWidth: 393) { _cornersNeed = 403 };
        }

        // REPLAYS' list and details pages (RecompMenus.Replays.cs, Replay mode; owner 2026-10-08: the setup look without its
        // side panels, "we can take up more space there", and "a setting in the corner to turn replays on or off"): the
        // touch screen widened to x -60..316 (the CREATE OR JOIN panel stretched across it) in the middle at the setup
        // pages' touch scale, the back arrow and the record-replays setting in the bottom corners as HUNTER LICENSE's
        // footer. Kind Setup: the same backdrop over the whole canvas. Below its width it all shrinks to fit.
        public static MenuLayout Replays(bool online = false)
        {
            const float scale = 1.1f, margin = 4;
            var regions = new List<LayoutRegion>
            {
                // (back ends at y -160 as the other footers: at -164 the arrow's top edge took no taps, and its touch box, which
                // reaches y -156, no longer counted as this region's, so it also took taps where the rows would have put it. The
                // online 8-seat lobby's bottom-left TEAM box, centre y -158, stays with its card)
                new LayoutRegion { Name = "back", X0 = 0, Y0 = -192, X1 = 64, Y1 = -160, AnchorX = 0, AnchorY = 1, PivotX = 0, PivotY = 1, OffsetX = 6, OffsetY = -4, Scale = 0.9f },
                new LayoutRegion { Name = "corner", X0 = 330, Y0 = -200, X1 = 462, Y1 = -182, AnchorX = 1, AnchorY = 1, PivotX = 1, PivotY = 1, OffsetX = -6, OffsetY = -4, Scale = scale },
                new LayoutRegion { Name = "rows", X0 = -60, Y0 = -188, X1 = 316, Y1 = -4, Scale = scale },
            };
            // ONLINE PLAY's hub: MAP LIST's button (frame x 238..312, y -185..-198) left of HUNTER HUB, placed exactly as the
            // corner (the same origin x 462 / y -200, anchor, offset and scale; PivotX 2.32 = (462 - 230) / 100). Only
            // below the rows (y < -188), where nothing else had a region, so no other item moves (9.3 L1)
            if (online)
                regions.Add(new LayoutRegion { Name = "corner-left", X0 = 230, Y0 = -200, X1 = 330, Y1 = -188, AnchorX = 1, AnchorY = 1, PivotX = 2.32f, PivotY = 1, OffsetX = -6, OffsetY = -4, Scale = scale });
            return new(LayoutKind.Setup, regions.ToArray(), needWidth: 376 * scale + 2 * margin);
        }

        // IMPORT GAMES as five game cards (RecompMenus.ImportCards.cs; owner 2026-10-08, mockup B): the touch screen widened
        // to x -60..316 as REPLAYS' in the middle at the setup pages' touch scale (the cards and the title), the back arrow
        // and DELETE ALL in the bottom corners as the main menus' footer. The logo and the description band have no region,
        // so they aren't drawn. Kind MainFamily: the main menus' backdrop. Below its width it all shrinks to fit.
        public static MenuLayout ImportCards()
        {
            const float scale = 1.1f, margin = 4;
            return new(LayoutKind.MainFamily, new[]
            {
                new LayoutRegion { Name = "footer-left", X0 = 0, Y0 = -192, X1 = 64, Y1 = -160, AnchorX = 0, AnchorY = 1, PivotX = 0, PivotY = 1, OffsetX = 6, OffsetY = -4, Scale = 0.9f },
                // (from x 150, not 176, and up to y -156: DELETE COPIES beside DELETE ALL is x 152..200, both y -188..-156, and a
                // tap only counts inside its region; from 176 only its right half took taps, and it answered in the middle of the
                // page too (owner 2026-12-25; -footertaptest import))
                new LayoutRegion { Name = "footer-right", X0 = 150, Y0 = -192, X1 = 256, Y1 = -156, AnchorX = 1, AnchorY = 1, PivotX = 1, PivotY = 1, OffsetX = -6, OffsetY = -4, Scale = 0.9f },
                new LayoutRegion { Name = "cards", X0 = -60, Y0 = -188, X1 = 316, Y1 = -4, Scale = scale },
            }, needWidth: 376 * scale + 2 * margin);
        }

        // OPTIONS (page 21) with its panel widened for IMPORT GAMES' own button (owner 2026-10-08: "make the options menu box
        // bigger and add a dedicated importer button"; RecompMenus.AddOptionsButtons): the main menus' composition with the
        // touch screen's controls region widened to x -60..316 as REPLAYS' (no "extra" column: the panel's right end is in
        // it). Side by side, the widened touch screen shrinks to a DS screen's width beside the top screen.
        public const float OptionsX0 = -60, OptionsX1 = 316;
        // footer-right starts at x 150, not 176: the privacy / code of conduct / 13+ line sits right-aligned there and is
        // wider than the ROM footer (owner 2026-10-10; RecompMenus.OnlineRules.cs). A tap only counts inside its region
        public const float OptionsFooterRightX0 = 150;
        // (where that line starts: the description band keeps clear of the line, not of the whole region)
        private const float OptionsFooterTextX0 = 157;

        public static MenuLayout Options(bool dual)
        {
            const float width = OptionsX1 - OptionsX0;
            if (dual)
            {
                const float s = 0.82f;
                return new(LayoutKind.SideBySide, new[]
                {
                    new LayoutRegion { Name = "top", X0 = 0, Y0 = TopY0, X1 = 256, Y1 = TopY1, AnchorX = 0.5f, PivotX = 1, OffsetX = -4, Scale = s },
                    new LayoutRegion { Name = "bottom", X0 = OptionsX0, Y0 = BottomY0, X1 = OptionsX1, Y1 = BottomY1, AnchorX = 0.5f, PivotX = 0, OffsetX = 4, Scale = s * 256 / width },
                }, needWidth: 2 * (256 * s + 4));
            }
            const float controls = 0.76f, margin = 8;
            return new(LayoutKind.MainFamily, new[]
            {
                new LayoutRegion { Name = "footer-left", X0 = 0, Y0 = -192, X1 = 64, Y1 = -160, AnchorX = 0, AnchorY = 1, PivotX = 0, PivotY = 1, OffsetX = 6, OffsetY = -4, Scale = 0.9f },
                new LayoutRegion { Name = "footer-right", X0 = OptionsFooterRightX0, Y0 = -192, X1 = 256, Y1 = -160, AnchorX = 1, AnchorY = 1, PivotX = 1, PivotY = 1, OffsetX = -6, OffsetY = -4, Scale = 0.9f, ContentX0 = OptionsFooterTextX0 },
                new LayoutRegion { Name = "footer-mid", X0 = 64, Y0 = -192, X1 = 176, Y1 = -160, AnchorX = 0.5f, AnchorY = 1, PivotX = 0.5f, PivotY = 1, OffsetY = -4, Scale = 0.9f },
                new LayoutRegion { Name = "controls", X0 = OptionsX0, Y0 = -160, X1 = OptionsX1, Y1 = 0, AnchorX = 0.5f, AnchorY = 0, PivotX = 0.5f, PivotY = 0, OffsetY = 64, Scale = controls },
                new LayoutRegion { Name = "logo", X0 = 0, Y0 = 60, X1 = 256, Y1 = 192, AnchorX = 0.5f, AnchorY = 0, PivotX = 0.5f, PivotY = 0, Scale = 0.5f },
                new LayoutRegion { Name = "info", X0 = 0, Y0 = 0, X1 = 256, Y1 = 60, AnchorX = 0.5f, AnchorY = 1, PivotX = 0.5f, PivotY = 1, OffsetY = -2, Scale = 0.86f, FitBetweenCorners = true },
            }, needWidth: width * controls + 2 * margin);
        }

        // compositions shown to the owner before they're switched on (the tools' FE_PROPOSE=1)
        public static bool Proposals { get; set; }

        // The ending's results page (49 good / 50 bad) as ONE screen (owner 2026-10-07, Reports R6: "combine them so [we]
        // have all elements on one screen and for the background cycle back and forth between the two every five seconds
        // with a one and a half second fade"): the touch screen (the numbers, OK) at the canvas's full height, the top
        // screen's title band ("congratulations", "mission complete!") along its top, and behind them both DS pictures in
        // turn at the touch screen's size (the second one has the numbers' boxes drawn in: FrontendSession.DrawBackground).
        public const float EndingTitleY1 = 40;

        // The credits (pages 6-12) as ONE screen (owner 2026-10-07, Reports R3: "combine them like the nintendo presents
        // intro video did. they blended both screens ... put the text on one wide screen and make it left and right
        // columns"): their art (the logo and flare animations, drawn across both DS screens) blended into one, both
        // screens' parts in the middle of the canvas as Overlay() does for the boot logos; the top screen's text the left
        // column and the touch screen's the right, as wide as the canvas allows.
        public static MenuLayout Credits()
        {
            const float column = 0.82f, art = 1.2f;
            return new(LayoutKind.Overlay, new[]
            {
                new LayoutRegion { Name = "left", X0 = 0, Y0 = TopY0, X1 = 256, Y1 = TopY1, AnchorX = 0.5f, PivotX = 1, OffsetX = -4, Scale = column, Texts = true },
                new LayoutRegion { Name = "right", X0 = 0, Y0 = BottomY0, X1 = 256, Y1 = BottomY1, AnchorX = 0.5f, PivotX = 0, OffsetX = 4, Scale = column, Texts = true },
                new LayoutRegion { Name = "top art", X0 = 0, Y0 = TopY0, X1 = 256, Y1 = TopY1, Scale = art, Texts = false },
                new LayoutRegion { Name = "bottom art", X0 = 0, Y0 = BottomY0, X1 = 256, Y1 = BottomY1, Scale = art, Texts = false },
            });
        }

        public static MenuLayout EndingResults()
        {
            const float scale = 1.2f, half = 96 * scale;
            return new(LayoutKind.Ending, new[]
            {
                new LayoutRegion { Name = "numbers", X0 = 0, Y0 = BottomY0, X1 = 256, Y1 = BottomY1, Scale = scale },
                new LayoutRegion { Name = "title", X0 = 0, Y0 = TopY0, X1 = 256, Y1 = EndingTitleY1, PivotY = 0, OffsetY = -half, Scale = scale },
            });
        }

        // The join-by-address keypad (page 61, Vanilla multiplayer menu; Reports R3) as ONE screen: the touch screen
        // (ENTER ADDRESS, the keys, back and OK) in the middle at DS size, the top screen's YOUR ADDRESS box pinned left and
        // HOST ADDRESS right (as Setup's side boxes), its "enter the address..." band under the keys. Kind Setup: the menus'
        // backdrop over the whole canvas. Below ~18:9 it all shrinks together to fit the width.
        public static MenuLayout Keypad()
        {
            const float keys = 1, side = 0.7f, band = 0.9f, margin = 4;
            const float keysCentreY = margin + 96 * keys; // (the side boxes level with the keys)
            return new(LayoutKind.Setup, new[]
            {
                new LayoutRegion { Name = "keys", X0 = 0, Y0 = BottomY0, X1 = 256, Y1 = BottomY1, AnchorX = 0.5f, AnchorY = 0, PivotX = 0.5f, PivotY = 0, OffsetY = margin, Scale = keys },
                new LayoutRegion { Name = "band", X0 = 0, Y0 = 12, X1 = 256, Y1 = 52, AnchorX = 0.5f, AnchorY = 1, PivotX = 0.5f, PivotY = 1, OffsetY = -margin, Scale = band },
                new LayoutRegion { Name = "left", X0 = 0, Y0 = 52, X1 = 128, Y1 = TopY1, AnchorX = 0, AnchorY = 0, PivotX = 0, OffsetX = margin, OffsetY = keysCentreY, Scale = side },
                new LayoutRegion { Name = "right", X0 = 128, Y0 = 52, X1 = 256, Y1 = TopY1, AnchorX = 1, AnchorY = 0, PivotX = 1, OffsetX = -margin, OffsetY = keysCentreY, Scale = side },
            }, needWidth: 256 * keys + 256 * side + 4 * margin);
        }

        // The name keyboard (page 62, Vanilla multiplayer menu; Reports R3) as ONE screen: the touch screen (the
        // name box, CANCEL / OK, the keys) at the top at DS size, the top screen's "enter the new name..." band under it;
        // the top screen's empty grid has no region, so it isn't drawn: the mask's grid tiles (35 DS px squares centred on the
        // seam and at y 35, both screens) fall outside both regions, whose edges stop half a pixel short of those centres
        // (the keys region's top kept at the seam's place by its offset).
        public static MenuLayout Keyboard()
        {
            const float keys = 1, band = 0.9f, margin = 4, seam = 0.5f;
            // (kind MainFamily: the same backdrop as Setup, without Setup's per-triangle split of wide top-screen items, which
            // would cut the band's two lines apart)
            return new(LayoutKind.MainFamily, new[]
            {
                new LayoutRegion { Name = "keys", X0 = 0, Y0 = BottomY0, X1 = 256, Y1 = BottomY1 - seam, AnchorX = 0.5f, AnchorY = 0, PivotX = 0.5f, PivotY = 0, OffsetY = margin + seam * keys, Scale = keys },
                new LayoutRegion { Name = "band", X0 = 0, Y0 = 12, X1 = 256, Y1 = 34.5f, AnchorX = 0.5f, AnchorY = 1, PivotX = 0.5f, PivotY = 1, OffsetY = -margin, Scale = band },
            });
        }

        // Resolve the regions for a canvas of `width` x `height` pixels.
        // (kept while the canvas size stays: Resolve runs every frame, and its new array was menu garbage, 2026-11-11;
        // the regions are init-only, so the same size gives the same placements)
        private Placement[]? _resolved;
        private float _resolvedWidth, _resolvedHeight, _resolvedEdge;

        // The strip along the canvas's left and right edges (canvas pixels) that a touch screen may keep for itself: Android's
        // back swipe, a camera cutout, a phone's own edge rejection. The buttons pinned to a side (the back arrow and the
        // rest of the footer) start past it, and since taps are read through the same Placement they are drawn with, the
        // button and its touch area move together on every screen (Discord 12-23: a phone took taps on the back arrow only
        // on its right end). Set by the Android host (TouchEdges.cs); 0 on PC, where nothing moves.
        public static float EdgeMargin { get; set; }
        // how far in from the canvas edge a side-pinned region's contents start as laid out: OffsetX 6 + 10 menu units at 0.9
        private const float EdgeContent = 15;
        // (the most a side moves, units: a ~55 dp cutout on a phone; past it the corners would run into the middle)
        private const float EdgeShiftMax = 16;
        // the canvas width (units) under which this layout's corners and middle leave no room for the corners to move in:
        // there the whole page shrinks by as much instead (HUNTER LICENSE: EDIT NAME beside the ranking box). 0 = has room
        private float _cornersNeed;

        // Does a tap at menu point (mx, my) of region `region` reach the touch rectangle (x0, y0)..(x1, y1)? A rectangle belongs
        // to the region its centre is in, and takes taps only where that region draws it. One that spans regions (a third or
        // more of it past its own, or half a touch screen big: "touch anywhere") takes them in each. Before 12-23 any rectangle reaching 4
        // units past its region did, so a button's overhang also answered where the next region is drawn: ONLINE PLAY's back
        // arrow under the age line, MULTIPLAYER's license button in the footer's middle (-menutapcheck's "ghosts").
        public bool Takes(Placement[] places, int region, float mx, float my, float x0, float y0, float x1, float y1)
        {
            const float slack = 4, own = 0.67f;
            int home = RegionOf((x0 + x1) / 2, (y0 + y1) / 2);
            if (home < 0 || home == region) return true;
            LayoutRegion r = Regions[home];
            if (x0 >= r.X0 - slack && x1 <= r.X1 + slack && y0 >= r.Y0 - slack && y1 <= r.Y1 + slack) return false;
            float inX = MathF.Min(x1, r.X1 + slack) - MathF.Max(x0, r.X0 - slack), inY = MathF.Min(y1, r.Y1 + slack) - MathF.Max(y0, r.Y0 - slack);
            float size = (x1 - x0) * (y1 - y0);
            if (inX * inY < own * size || size >= 256 * 192 / 2) return true;
            (float cx, float cy) = places[region].ToCanvas(mx, my);
            (float hx, float hy) = places[home].ToMenu(cx, cy);
            return hx >= x0 && hx <= x1 && hy >= y0 && hy <= y1;
        }

        // a region pinned to a side that has the touch screen's buttons in it (the top screen's side boxes take no touch)
        private static bool EdgeButtons(LayoutRegion r) => r.AnchorX is 0 or 1 && r.Y1 <= BottomY1;

        public Placement[] Resolve(float width, float height)
        {
            float edge = EdgeMargin;
            if (_resolved != null && _resolvedWidth == width && _resolvedHeight == height && _resolvedEdge == edge) return _resolved;
            _resolvedWidth = width;
            _resolvedHeight = height;
            _resolvedEdge = edge;
            return _resolved = ResolveNew(width, height, edge);
        }

        private Placement[] ResolveNew(float width, float height, float edge)
        {
            float unit = height / VirtualHeight;
            float fit = _needWidth > 0 ? MathF.Min(1, width / unit / _needWidth) : 1;
            float shift = Math.Clamp(edge - EdgeContent * unit * fit, 0, EdgeShiftMax * unit);
            if (shift > 0 && _cornersNeed > 0) fit *= MathF.Min(1, (width - 2 * shift) / MathF.Min(width, _cornersNeed * unit));
            var result = new Placement[Regions.Count];
            for (int i = 0; i < Regions.Count; i++)
            {
                LayoutRegion r = Regions[i];
                float scale = r.Scale * unit * fit;
                float srcX = r.X0 + r.PivotX * (r.X1 - r.X0);
                float srcY = r.Y1 - r.PivotY * (r.Y1 - r.Y0);
                float dstX = r.AnchorX * width + r.OffsetX * unit * fit;
                if (shift > 0 && EdgeButtons(r)) dstX += r.AnchorX == 0 ? shift : -shift;
                float dstY = r.AnchorY * height + r.OffsetY * unit * fit;
                result[i] = new Placement(srcX, srcY, scale, dstX, dstY);
            }
            for (int i = 0; i < Regions.Count; i++)
            {
                if (Regions[i].FitBetweenCorners) result[i] = FitBand(i, result, width, unit * fit);
            }
            return result;
        }

        // A band's placement narrowed (and moved sideways) to fit between the contents of the bottom-left and bottom-right
        // corner regions it would otherwise run under. Only shrinks: where it fits, it stays as placed.
        private Placement FitBand(int index, Placement[] placed, float width, float unit)
        {
            LayoutRegion band = Regions[index];
            Placement p = placed[index];
            (float bx0, float top) = p.ToCanvas(band.X0, band.Y1);
            (float bx1, float bottom) = p.ToCanvas(band.X1, band.Y0);
            float left = 0, right = width;
            for (int j = 0; j < Regions.Count; j++)
            {
                LayoutRegion r = Regions[j];
                if (j == index || r.AnchorY != 1 || r.AnchorX == 0.5f) continue;
                (float x0, float y0) = placed[j].ToCanvas(r.ContentX0 ?? r.X0, r.Y1);
                (float x1, float y1) = placed[j].ToCanvas(r.ContentX1 ?? r.X1, r.Y0);
                if (y1 <= top || y0 >= bottom) continue; // not level with the band
                if (r.AnchorX < 0.5f) left = MathF.Max(left, x1);
                else right = MathF.Min(right, x0);
            }
            float gap = 4 * unit;
            float room = right - left - 2 * gap, w = bx1 - bx0;
            if (room <= 0 || (bx0 >= left + gap && bx1 <= right - gap)) return p;
            float scale = w > room ? p.Scale * room / w : p.Scale;
            float half = (band.X1 - band.X0) * scale / 2;
            float lo = left + gap + half, hi = right - gap - half;
            // (when shrunk to fit exactly, lo and hi can cross by a rounding error)
            float centre = lo >= hi ? (left + right) / 2 : Math.Clamp((bx0 + bx1) / 2, lo, hi);
            return new Placement(p.SrcX, p.SrcY, scale, centre + (p.SrcX - (band.X0 + band.X1) / 2) * scale, p.DstY);
        }

        public int RegionOf(float x, float y) => RegionOf(x, y, text: null);

        // text: whether the item is a text (regions for only texts or only widgets skip the other); null: any region
        public int RegionOf(float x, float y, bool? text)
        {
            for (int i = 0; i < Regions.Count; i++)
            {
                if (text != null && Regions[i].Texts is bool only && only != text) continue;
                if (Regions[i].Contains(x, y)) return i;
            }
            return -1;
        }
    }
}
