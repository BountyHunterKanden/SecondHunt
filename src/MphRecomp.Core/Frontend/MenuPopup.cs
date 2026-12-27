using System;
using System.Collections.Generic;
using System.IO;
using MphRead; // SfxId

// The front end's message box (ov0 USA rev 1: open 0x21263fc, per-frame 0x21266e0; rev 0 0x2125970 / 0x2125c54): a box
// over the touch screen with a message and either a YES / NO pair, the busy spinner, or one check button (Inform). The game's code draws it, not the
// menu data, all from the ROM's own 2D art in _archives/frontend2d: 2box (a BG layer: a 50% stipple over the touch
// screen and the box with its orange border), yes / no (32x32 buttons; image 1 = lit; their frame list is the press
// flash), waiting (the spinner, 5 images) and fontcolors (bank 5 colour 2 = the text's orange).
//
// Measured on BizHawk USA rev 1 (file select COPY / DELETE / create, 2026-10-04): the box comes up whole the frame after
// the touch, no animation. A touched button (or A on the focused one, or B for NO) plays its sprite's frame list -- lit
// on ticks 1-3 and 7-9 -- and acts on the 10th tick; YES then shows the busy box in its place. Keys: A with nothing
// focused, or Left / Right, focus a button first (TOUCH_NEUTRAL); the focused one is lit 2 ticks of every 5. Sounds: YES
// CREATE_CONFIRM_SCR, NO CREATE_CANCEL_SCR (table 0x214798c). The busy box runs its spinner at 5 ticks per image and
// closes by itself when the card write ends (COPY 89 frames, DELETE 85 after the box appears).
namespace MphRecomp.Frontend
{
    public sealed class MenuPopup
    {
        // where the DS draws it: touch-screen pixels, y down (BizHawk; the buttons' x from 0x2127100: 0x5c / 0x84, one
        // centred button 0x70)
        private const int BoxX0 = 41, BoxY0 = 27, BoxX1 = 215, BoxY1 = 149;
        private const int ButtonY = 108, YesX = 92, NoX = 132, SpinnerX = 112, ButtonSize = 32;
        // the message: centred on the box, first line's capitals from y 40, 9 px per line, broken to fit this width (the
        // game's breaks: "do not touch the game / card or the power / button.")
        private const float TextX = 128, TextY = 143, LineHeight = 9;
        private const int WrapWidth = 140;
        private const float Z = 3000;
        // ours: a message too long for the game's box (more than MaxLines at its wrap) gets a wider, taller box sized to
        // its text, centred on the touch screen, drawn as nine slices of the same art so the border keeps its width;
        // the buttons sit the same distance above its bottom edge as in the game's box
        private const int MaxLines = 7, WideX0 = 12, WideX1 = 244, WideWrap = 200, Slice = 12;
        private const int TextTop = 13, ButtonBottom = BoxY1 - ButtonY - ButtonSize, TextGap = 5;

        private enum Mode { Closed, Ask, Busy, Info }

        // ours: what a question box can hold beside its text (the rules page's number pad: MultiplayerMenu.ValueEdit.cs).
        // The box grows to fit it on the left; the text, then the host's own strip (Side), then YES / NO stack on the right.
        // Draw gets its top left and the free strip in DS touch px (y down) and emits menu-space triangles (y = -px);
        // Touch gets a tap on it, relative to its top left
        public sealed class Body
        {
            public int Width { get; init; }
            public int Height { get; init; }
            public Action<List<WidgetTri>, MenuFont, int, int, (int X0, int Y0, int X1, int Y1)>? Draw { get; init; }
            public Action<float, float>? Touch { get; init; }
            // a body that holds one choice (the file select's hunter: FileSelect.CreateFile): Left / Right and L / R step it
            // (-1 / +1) instead of moving the YES / NO focus; A and B keep YES / NO
            public Action<int>? Step { get; init; }
            // a body with more than one choice row (the file select's IMPORT / EXPORT box: FileSelect.Transfer): Up / Down
            // pick the row (-1 = up, +1 = down) that Step then steps
            public Action<int>? Row { get; init; }
            // ours (owner 2026-12-20, the map report box's mockup): the text as a title across the top, the body under it,
            // YES (the check) and NO (the X) at the bottom right, instead of the side column
            public bool Below { get; init; }
            // A while no button is lit: the body's own row takes it (true = taken; false = A focuses YES as before)
            public Func<bool>? Activate { get; init; }
            // a button got lit (Left / Right): the body drops its own highlight
            public Action? Blur { get; init; }
            // a body whose height follows its words as the font wraps them (Below only): px for this font
            public Func<MenuFont, int>? HeightFor { get; init; }
            // a body with a box to type in from a PC keyboard (the report box's note, owner 2026-12-20 "type straight into
            // the box"): true while it takes typing; then characters come to TypeChar and Backspace / Enter to TypeKey
            public Func<bool>? Typing { get; init; }
            public Action<char>? TypeChar { get; init; }
            public Action<bool>? TypeKey { get; init; } // true = Backspace, false = Enter
        }

        // a question whose body is taking PC typing (Body.Typing)
        public bool TakesText => _mode == Mode.Ask && _pressed < 0 && _body?.Typing?.Invoke() == true;
        public void TypeChar(char c) { if (TakesText) _body!.TypeChar?.Invoke(c); }
        public void TypeKey(bool backspace) { if (TakesText) _body!.TypeKey?.Invoke(backspace); }

        private const int SideWidth = 2 * ButtonSize + 8;

        private readonly int _box;
        private readonly int[,] _buttons; // [button, image]
        private readonly (int Image, int Ticks)[] _press;
        private readonly int[] _spinner;
        private readonly (int Image, int Ticks)[] _spin;
        private readonly (float R, float G, float B) _textColour;

        private Mode _mode;
        private string _text = "";
        private Action<bool>? _answered;
        private Action<bool>? _pressedCb; // (ours) the moment YES / NO is pressed, before its flash: Ask's `pressed`
        private Action? _done;
        private Action? _cancel; // a busy box the player can stop (BusyCancel)
        private Func<string?>? _while; // BusyWhile's check, each tick: the box's text, null = done
        private int _tick, _busyTicks;
        private int _focus = -1, _focusTick;
        private int _pressed = -1, _pressTick;
        private int _buttonY = ButtonY; // this frame's button row (the grown box moves it); Touch reads it
        private int _yesX = YesX, _noX = NoX; // (a box with a body moves them too)
        private Body? _body;
        private int _bodyX, _bodyY, _bodyHeight;
        // ours (owner 2026-12-20, the map card's REPORT THIS MAP): a message's own labelled button left of the check
        // (Inform with extraLabel), pressed as button 2; and a message longer than the screen holds scrolls (Up / Down,
        // the wheel, a tap on its arrows) instead of running out of its box
        private string? _extraLabel;
        private Action? _extra;
        private int _scroll, _scrollMax;
        private int _upY = -1, _downY = -1, _arrowX;
        private const int ExtraX0 = 50, ExtraX1 = 150, ExtraCheckX = 162, ArrowSize = 12;
        private const int MaxShown = 14; // the tallest box's text lines: (188 - TextTop - TextGap - buttons) / LineHeight

        // the menu's sound player (raw MphRead sfx ids, scripts flagged 0x4000)
        public Action<int, string>? Sound { get; set; }

        public bool IsOpen => _mode != Mode.Closed;
        // true while the box is still the question holding `body` (not answered, nor replaced by another box)
        public bool Holds(Body body) => _mode == Mode.Ask && _body == body;
        // the message text's colour (fontcolors bank 5 colour 2), for a body drawn to match
        public (float R, float G, float B) TextColour => _textColour;

        private MenuPopup(int box, int[,] buttons, (int, int)[] press, int[] spinner, (int, int)[] spin, (float, float, float) textColour)
        {
            _box = box;
            _buttons = buttons;
            _press = press;
            _spinner = spinner;
            _spin = spin;
            _textColour = textColour;
        }

        // null when this extraction has no _archives/frontend2d (the file select then works without its message boxes)
        public static MenuPopup? Load(string fileSystemRoot, UiTextureCache textures)
        {
            string dir = Path.Combine(fileSystemRoot, "_archives", "frontend2d");
            try
            {
                DsImage bg = DsGraphics.LoadBg(Path.Combine(dir, "2box.bin"));
                int box = textures.GetOrAdd("frontend2d/2box", () => Crop(bg, BoxX0, BoxY0, BoxX1 - BoxX0, BoxY1 - BoxY0)).Id;
                DsSprite yes = DsGraphics.LoadSprite(Path.Combine(dir, "yes.bin"));
                DsSprite no = DsGraphics.LoadSprite(Path.Combine(dir, "no.bin"));
                var buttons = new int[2, 2];
                for (int image = 0; image < 2; image++)
                {
                    buttons[0, image] = Texture(textures, "yes", yes, image);
                    buttons[1, image] = Texture(textures, "no", no, image);
                }
                DsSprite waiting = DsGraphics.LoadSprite(Path.Combine(dir, "waiting.bin"));
                var spinner = new int[waiting.ImageCount];
                for (int image = 0; image < spinner.Length; image++)
                {
                    spinner[image] = Texture(textures, "waiting", waiting, image);
                }
                (byte r, byte g, byte b) = DsGraphics.LoadSprite(Path.Combine(dir, "fontcolors.bin")).Colour(5, 2);
                return new MenuPopup(box, buttons, yes.Frames, spinner, waiting.Frames, (r / 255f, g / 255f, b / 255f));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or IndexOutOfRangeException)
            {
                Console.Error.WriteLine("menu popup: no frontend2d art (" + ex.Message + ")");
                return null;
            }
        }

        private static int Texture(UiTextureCache textures, string name, DsSprite sprite, int image)
            => textures.GetOrAdd($"frontend2d/{name}/{image}", () =>
            {
                DsImage im = sprite.Image(image, 0);
                return (im.Width, im.Height, im.Rgba);
            }).Id;

        private static (int, int, byte[]) Crop(DsImage image, int x0, int y0, int w, int h)
        {
            var rgba = new byte[w * h * 4];
            for (int y = 0; y < h; y++)
            {
                Array.Copy(image.Rgba, ((y0 + y) * image.Width + x0) * 4, rgba, y * w * 4, w * 4);
            }
            return (w, h, rgba);
        }

        // a question with YES / NO; `answered` runs once the pressed button's flash ends (true = YES)
        public void Ask(string text, Action<bool> answered)
        {
            Open(Mode.Ask, text);
            _answered = answered;
        }

        // ours: as Ask, and `pressed` runs the moment a button is pressed (true = YES), before its flash and `answered`
        // (the pause's QUIT: the game starts handing over to the menus during the flash, owner 2026-11-21)
        public void Ask(string text, Action<bool> answered, Action<bool> pressed)
        {
            Ask(text, answered);
            _pressedCb = pressed;
        }

        // ours: a question that holds a host-drawn body (Body) beside its text and YES / NO
        public void Ask(string text, Body body, Action<bool> answered)
        {
            Open(Mode.Ask, text);
            _answered = answered;
            _body = body;
        }

        // a message with the game's single centred check button (its x 0x70, the one-button layout): A, B or a tap on the
        // check closes it after the press flash, then runs `closed`
        public void Inform(string text, Action? closed = null)
        {
            Open(Mode.Info, text);
            _done = closed;
        }

        // ours: a message with the check and a labelled button of its own left of it (the map card's REPORT THIS MAP);
        // B or the check closes it (then `closed`), the labelled button (a tap, Left then A) closes it and runs `extra`
        public void Inform(string text, string extraLabel, Action extra, Action? closed = null)
        {
            Open(Mode.Info, text);
            _done = closed;
            _extraLabel = extraLabel;
            _extra = extra;
        }

        // the message scrolled by `lines` (+ = down, on to later lines); false when it doesn't scroll
        public bool Scroll(int lines)
        {
            if (_mode == Mode.Closed || _scrollMax <= 0) return false;
            int was = _scroll;
            _scroll = Math.Clamp(_scroll + lines, 0, _scrollMax);
            if (_scroll != was) Sound?.Invoke((int)SfxId.TOUCH_NEUTRAL, "popup scroll");
            return true;
        }

        // a message with the spinner that closes itself after `ticks` menu ticks, then runs `done`
        public void Busy(string text, int ticks, Action done)
        {
            Open(Mode.Busy, text);
            _busyTicks = ticks;
            _done = done;
        }

        // a busy box the player can stop (ours: IMPORT GAMES): the spinner and the NO button in the YES / NO pair's places.
        // NO (B, A on it, a tap) runs `cancel` after its press flash; the box then stays up with the spinner alone until the
        // host puts something else in it
        public void BusyCancel(string text, Action cancel)
        {
            Open(Mode.Busy, text);
            _busyTicks = int.MaxValue;
            _cancel = cancel;
        }

        // ours (9.3 T3, START waiting for a custom map to reach the guests): BusyCancel whose text `check` gives each tick;
        // when it gives null the box closes and `done` runs. NO runs `cancel` and closes the box
        public void BusyWhile(string text, Func<string?> check, Action done, Action cancel)
        {
            BusyCancel(text, () =>
            {
                _mode = Mode.Closed;
                cancel();
            });
            _while = check;
            _done = done;
        }

        private void Open(Mode mode, string text)
        {
            _mode = mode;
            _text = text;
            _tick = 0;
            _focus = -1;
            _pressed = -1;
            _buttonY = ButtonY;
            _yesX = YesX;
            _noX = NoX;
            _body = null;
            _answered = null;
            _pressedCb = null;
            _done = null;
            _cancel = null;
            _while = null;
            _extraLabel = null;
            _extra = null;
            _scroll = _scrollMax = 0;
        }

        // new text in the open box, buttons and state kept (the update download's progress in its busy box)
        public void SetText(string text)
        {
            if (_mode != Mode.Closed) _text = text;
        }

        // closed from outside (the page went away): no callbacks
        public void Close() => _mode = Mode.Closed;

        public void Tick()
        {
            if (_mode == Mode.Closed) return;
            _tick++;
            _focusTick++;
            if (_mode == Mode.Ask && _pressed >= 0 && ++_pressTick >= PressTicks)
            {
                bool yes = _pressed == 0;
                Action<bool>? answered = _answered;
                _mode = Mode.Closed;
                answered?.Invoke(yes); // may open the busy box straight away
            }
            else if (_mode == Mode.Info && _pressed >= 0 && ++_pressTick >= PressTicks)
            {
                Action? after = _pressed == 2 ? _extra : _done;
                _mode = Mode.Closed;
                after?.Invoke(); // (the labelled button's action may open the next box straight away)
            }
            else if (_mode == Mode.Busy && _pressed == 1 && ++_pressTick >= PressTicks)
            {
                Action? cancel = _cancel;
                _cancel = null;
                _pressed = -1;
                cancel?.Invoke();
            }
            else if (_mode == Mode.Busy && _while != null && _pressed < 0)
            {
                if (_while() is string text) _text = text;
                else
                {
                    Action? done = _done;
                    _mode = Mode.Closed;
                    _while = null;
                    done?.Invoke();
                }
            }
            else if (_mode == Mode.Busy && _tick >= _busyTicks)
            {
                Action? done = _done;
                _mode = Mode.Closed;
                done?.Invoke();
            }
        }

        private int PressTicks
        {
            get
            {
                int total = 0;
                foreach ((int _, int ticks) in _press) total += ticks;
                return Math.Max(1, total);
            }
        }

        // ---- input: while open the box takes every key and touch ----

        public void Press(MenuKeys keys)
        {
            if (_mode == Mode.Info && _pressed < 0 && (keys & (MenuKeys.Up | MenuKeys.Down)) != 0)
            {
                Scroll((keys & MenuKeys.Up) != 0 ? -1 : 1);
                return;
            }
            if (_mode == Mode.Info && _pressed < 0 && _extra != null && (keys & (MenuKeys.Left | MenuKeys.Right)) != 0)
            {
                SetFocus((keys & MenuKeys.Left) != 0 ? 2 : 0);
                return;
            }
            if (_mode == Mode.Info && _pressed < 0 && (keys & (MenuKeys.A | MenuKeys.B)) != 0)
            {
                PressButton((keys & MenuKeys.A) != 0 && _focus == 2 ? 2 : 0); // the check: A or B takes it (A the labelled button when it's lit)
                return;
            }
            if (_mode == Mode.Busy && _cancel != null && _pressed < 0)
            {
                // NO is the only button: B presses it, A focuses it first, as in a question
                if ((keys & MenuKeys.B) != 0) PressButton(1);
                else if ((keys & MenuKeys.A) != 0)
                {
                    if (_focus < 0) SetFocus(1);
                    else PressButton(1);
                }
                else if ((keys & (MenuKeys.Left | MenuKeys.Right)) != 0) SetFocus(1);
                return;
            }
            if (_mode != Mode.Ask || _pressed >= 0) return;
            if (_body?.Row != null && (keys & (MenuKeys.Up | MenuKeys.Down)) != 0)
            {
                RowBody((keys & MenuKeys.Up) != 0 ? -1 : 1);
                return;
            }
            if (_body?.Step != null && (keys & (MenuKeys.Left | MenuKeys.L)) != 0)
            {
                StepBody(-1);
                return;
            }
            if (_body?.Step != null && (keys & (MenuKeys.Right | MenuKeys.R)) != 0)
            {
                StepBody(1);
                return;
            }
            if ((keys & MenuKeys.B) != 0) PressButton(1);
            else if ((keys & MenuKeys.A) != 0 && _focus < 0 && _body?.Activate?.Invoke() == true)
            {
                Sound?.Invoke((int)SfxId.TOUCH_NEUTRAL, "popup body");
            }
            else if ((keys & MenuKeys.A) != 0)
            {
                if (_focus < 0) SetFocus(0);
                else PressButton(_focus);
            }
            else if ((keys & MenuKeys.Left) != 0) Navigate(-1);
            else if ((keys & MenuKeys.Right) != 0) Navigate(1);
        }

        // dy: +1 = up, -1 = down (as FrontendSession.Navigate)
        public void Navigate(int dx, int dy = 0)
        {
            if (_mode == Mode.Info && _pressed < 0)
            {
                if (dy != 0) Scroll(-Math.Sign(dy));
                else if (dx != 0 && _extra != null) SetFocus(dx < 0 ? 2 : 0);
                return;
            }
            if (_mode == Mode.Busy && _cancel != null && _pressed < 0)
            {
                SetFocus(1);
                return;
            }
            if (_mode != Mode.Ask || _pressed >= 0) return;
            if (_body?.Row != null && dx == 0 && dy != 0)
            {
                RowBody(-Math.Sign(dy));
                return;
            }
            if (_body?.Step != null)
            {
                if (dx != 0) StepBody(Math.Sign(dx));
                return;
            }
            if (_focus < 0) SetFocus(0);
            else if (dx < 0) SetFocus(0);
            else if (dx > 0) SetFocus(1);
        }

        // a touch at DS touch-screen pixel (x, y), y down
        public void Touch(float x, float y)
        {
            if (_mode == Mode.Info)
            {
                if (_pressed >= 0) return;
                if (_scrollMax > 0 && x >= _arrowX - 4 && x < _arrowX + ArrowSize + 4)
                {
                    if (y >= _upY - 4 && y < _upY + ArrowSize + 4) { Scroll(-3); return; }
                    if (y >= _downY - 4 && y < _downY + ArrowSize + 4) { Scroll(3); return; }
                }
                int checkX = _extra != null ? ExtraCheckX : SpinnerX;
                if (y < _buttonY || y >= _buttonY + ButtonSize) return;
                if (x >= checkX && x < checkX + ButtonSize) PressButton(0);
                else if (_extra != null && x >= ExtraX0 && x < ExtraX1) PressButton(2);
                return;
            }
            if (_mode == Mode.Busy)
            {
                if (_cancel != null && _pressed < 0 && y >= _buttonY && y < _buttonY + ButtonSize && x >= NoX && x < NoX + ButtonSize) PressButton(1);
                return;
            }
            if (_mode != Mode.Ask || _pressed >= 0) return;
            if (_body != null && x >= _bodyX && x < _bodyX + _body.Width && y >= _bodyY && y < _bodyY + (_body.Below ? _bodyHeight : _body.Height))
            {
                _body.Touch?.Invoke(x - _bodyX, y - _bodyY);
                return;
            }
            if (y < _buttonY || y >= _buttonY + ButtonSize) return;
            if (x >= _yesX && x < _yesX + ButtonSize) PressButton(0);
            else if (x >= _noX && x < _noX + ButtonSize) PressButton(1);
        }

        private void StepBody(int d)
        {
            _body!.Step!(d);
            Sound?.Invoke((int)SfxId.TOUCH_NEUTRAL, "popup step");
        }

        private void RowBody(int d)
        {
            _body!.Row!(d);
            _focus = -1;
            Sound?.Invoke((int)SfxId.TOUCH_NEUTRAL, "popup row");
        }

        private void SetFocus(int button)
        {
            if (_focus == button) return;
            _focus = button;
            if (button >= 0) _body?.Blur?.Invoke();
            _focusTick = 0;
            Sound?.Invoke((int)SfxId.TOUCH_NEUTRAL, "popup focus");
        }

        private void PressButton(int button)
        {
            _pressed = button;
            _pressTick = 0;
            _focus = -1;
            Sound?.Invoke(button != 1 ? (int)SfxId.CREATE_CONFIRM_SCR : (int)SfxId.CREATE_CANCEL_SCR, button == 0 ? "popup YES" : button == 2 ? "popup " + _extraLabel : "popup NO");
            if (_mode == Mode.Ask) _pressedCb?.Invoke(button == 0);
        }

        // ---- drawing: triangles in menu space (Y up, the touch screen below y = 0), for the host to place ----

        public void Collect(List<WidgetTri> output, MenuFont font)
        {
            if (_mode == Mode.Closed) return;
            int lines = font.Lines(_text, WrapWidth).Count;
            if (_body != null)
            {
                CollectWithBody(output, font);
                return;
            }
            _scrollMax = 0;
            if (lines <= MaxLines)
            {
                _buttonY = ButtonY;
                Quad(output, _box, BoxX0, BoxY0, BoxX1, BoxY1);
                font.Emit(_text, TextX, TextY, align: 2, WrapWidth, LineHeight, _textColour.R, _textColour.G, _textColour.B, 1, Z + 1, output);
            }
            else
            {
                List<string> all = font.Lines(_text, WideWrap);
                lines = Math.Min(all.Count, MaxShown);
                int height = TextTop + (int)(lines * LineHeight) + TextGap + ButtonSize + ButtonBottom;
                int y0 = Math.Max(2, (192 - height) / 2), y1 = Math.Min(190, y0 + height);
                _buttonY = y1 - ButtonBottom - ButtonSize;
                NineSlice(output, _box, WideX0, y0, WideX1, y1);
                string shown = _text;
                if (all.Count > MaxShown)
                {
                    // (ours) taller than the screen: a window of its lines, arrows at the right to scroll it
                    _scrollMax = all.Count - MaxShown;
                    _scroll = Math.Clamp(_scroll, 0, _scrollMax);
                    shown = string.Join("\n", all.GetRange(_scroll, MaxShown));
                    _arrowX = WideX1 - Slice - ArrowSize + 4;
                    _upY = y0 + TextTop - 2;
                    _downY = y0 + TextTop + (int)(MaxShown * LineHeight) - ArrowSize + 2;
                    ScrollArrow(output, _arrowX, _upY, up: true, lit: _scroll > 0);
                    ScrollArrow(output, _arrowX, _downY, up: false, lit: _scroll < _scrollMax);
                }
                // Emit's y is the text file's (Y up from the touch screen's bottom) less one line: first line's top at y0 + TextTop
                font.Emit(shown, TextX, 192 - (y0 + TextTop) - LineHeight, align: 2, all.Count > MaxShown ? 0 : WideWrap, LineHeight,
                    _textColour.R, _textColour.G, _textColour.B, 1, Z + 1, output);
            }
            int buttonY = _buttonY;
            if (_mode == Mode.Ask)
            {
                for (int button = 0; button < 2; button++)
                {
                    int x = button == 0 ? YesX : NoX;
                    Quad(output, _buttons[button, ButtonImage(button)], x, buttonY, x + ButtonSize, buttonY + ButtonSize);
                }
            }
            else if (_mode == Mode.Info && _extra != null)
            {
                Quad(output, _buttons[0, ButtonImage(0)], ExtraCheckX, buttonY, ExtraCheckX + ButtonSize, buttonY + ButtonSize);
                // the labelled button: the box's own art at button size, its words white while lit or pressed
                NineSlice(output, _box, ExtraX0, buttonY, ExtraX1, buttonY + ButtonSize);
                bool lit = _pressed == 2 ? ButtonImage(2) != 0 : _focus == 2;
                (float r, float g, float b) = lit ? (1f, 1f, 1f) : _textColour;
                int labelLines = font.Lines(_extraLabel!, ExtraX1 - ExtraX0 - 16).Count;
                float top = buttonY + (ButtonSize - labelLines * LineHeight) / 2 + 1;
                font.Emit(_extraLabel!, (ExtraX0 + ExtraX1) / 2f, 192 - top - LineHeight, align: 2, ExtraX1 - ExtraX0 - 16, LineHeight, r, g, b, 1, Z + 1, output);
            }
            else if (_mode == Mode.Info)
            {
                Quad(output, _buttons[0, ButtonImage(0)], SpinnerX, buttonY, SpinnerX + ButtonSize, buttonY + ButtonSize);
            }
            else if (_cancel != null || _pressed == 1)
            {
                // a busy box that can be stopped: the spinner where YES goes, NO in its own place
                Quad(output, _spinner[SpinnerImage()], YesX, buttonY, YesX + ButtonSize, buttonY + ButtonSize);
                Quad(output, _buttons[1, ButtonImage(1)], NoX, buttonY, NoX + ButtonSize, buttonY + ButtonSize);
            }
            else
            {
                Quad(output, _spinner[SpinnerImage()], SpinnerX, buttonY, SpinnerX + ButtonSize, buttonY + ButtonSize);
            }
        }

        // the box sized to the body plus a side column (the text, the host's strip, YES and NO side by side at the bottom),
        // centred on the touch screen; the body sits Slice in from the top left, as the text and buttons from the edges
        private void CollectWithBody(List<WidgetTri> output, MenuFont font)
        {
            Body body = _body!;
            if (body.Below)
            {
                CollectBelow(output, font, body);
                return;
            }
            int width = Slice + body.Width + Slice + SideWidth + Slice;
            int height = Slice + Math.Max(body.Height, 3 * (int)LineHeight + ButtonSize) + Slice;
            int x0 = (256 - width) / 2, y0 = Math.Max(2, (192 - height) / 2), x1 = x0 + width, y1 = Math.Min(190, y0 + height);
            _bodyX = x0 + Slice;
            _bodyY = y0 + Slice;
            int sideX0 = _bodyX + body.Width + Slice, sideX1 = sideX0 + SideWidth;
            _buttonY = y1 - ButtonBottom - ButtonSize;
            _yesX = sideX0;
            _noX = sideX1 - ButtonSize;
            NineSlice(output, _box, x0, y0, x1, y1);
            int textTop = _bodyY + 1;
            int lines = font.Lines(_text, SideWidth).Count;
            font.Emit(_text, (sideX0 + sideX1) / 2f, 192 - textTop - LineHeight, align: 2, SideWidth, LineHeight,
                _textColour.R, _textColour.G, _textColour.B, 1, Z + 1, output);
            body.Draw?.Invoke(output, font, _bodyX, _bodyY, (sideX0, textTop + (int)(lines * LineHeight) + TextGap, sideX1, _buttonY - TextGap));
            for (int button = 0; button < 2; button++)
            {
                int x = button == 0 ? _yesX : _noX;
                Quad(output, _buttons[button, ButtonImage(button)], x, _buttonY, x + ButtonSize, _buttonY + ButtonSize);
            }
        }

        // Body.Below: the title centred across the top, the body under it, YES and NO at the bottom right
        private void CollectBelow(List<WidgetTri> output, MenuFont font, Body body)
        {
            int width = Slice + body.Width + Slice;
            int titleLines = font.Lines(_text, body.Width).Count;
            _bodyHeight = body.HeightFor?.Invoke(font) ?? body.Height;
            int height = Slice + titleLines * (int)LineHeight + TextGap + _bodyHeight + TextGap + ButtonSize + ButtonBottom;
            int x0 = (256 - width) / 2, y0 = Math.Max(2, (192 - height) / 2), x1 = x0 + width, y1 = Math.Min(190, y0 + height);
            NineSlice(output, _box, x0, y0, x1, y1);
            int textTop = y0 + Slice;
            font.Emit(_text, (x0 + x1) / 2f, 192 - textTop - LineHeight, align: 2, body.Width, LineHeight,
                _textColour.R, _textColour.G, _textColour.B, 1, Z + 1, output);
            _bodyX = x0 + Slice;
            _bodyY = textTop + titleLines * (int)LineHeight + TextGap;
            _buttonY = y1 - ButtonBottom - ButtonSize;
            // the check and the X side by side, centred under the body (as the game's own two-button box)
            int middle = (x0 + x1) / 2;
            _yesX = middle - 4 - ButtonSize;
            _noX = middle + 4;
            body.Draw?.Invoke(output, font, _bodyX, _bodyY, (_bodyX, _buttonY, _yesX - 8, _buttonY + ButtonSize));
            for (int button = 0; button < 2; button++)
            {
                int x = button == 0 ? _yesX : _noX;
                Quad(output, _buttons[button, ButtonImage(button)], x, _buttonY, x + ButtonSize, _buttonY + ButtonSize);
            }
        }

        // a plain rectangle's outline in a colour (the report box's check boxes and type box), 1 px lines
        public static void Outline(List<WidgetTri> output, float x0, float y0, float x1, float y1, float r, float g, float b, float a, float z = Z + 1)
        {
            Fill(output, x0, y0, x1, y0 + 1, r, g, b, a, z);
            Fill(output, x0, y1 - 1, x1, y1, r, g, b, a, z);
            Fill(output, x0, y0, x0 + 1, y1, r, g, b, a, z);
            Fill(output, x1 - 1, y0, x1, y1, r, g, b, a, z);
        }

        // a plain filled rectangle in a colour (DS touch px, y down)
        public static void Fill(List<WidgetTri> output, float x0, float y0, float x1, float y1, float r, float g, float b, float a, float z = Z + 1)
        {
            var p0 = new UiVertex(x0, -y0, 0, 0, r, g, b, a);
            var p1 = new UiVertex(x1, -y0, 0, 0, r, g, b, a);
            var p2 = new UiVertex(x1, -y1, 0, 0, r, g, b, a);
            var p3 = new UiVertex(x0, -y1, 0, 0, r, g, b, a);
            output.Add(new WidgetTri { A = p0, B = p1, C = p2, Z = z, TextureId = -1, Item = -1 });
            output.Add(new WidgetTri { A = p0, B = p2, C = p3, Z = z, TextureId = -1, Item = -1 });
        }

        // a scroll arrow (a plain triangle in the text's colour, dim at the end of the text), its box's top left at (x, y)
        private void ScrollArrow(List<WidgetTri> output, float x, float y, bool up, bool lit)
        {
            float a = lit ? 1 : 0.3f;
            (float r, float g, float b) = _textColour;
            float tipY = up ? y + 2 : y + ArrowSize - 2, baseY = up ? y + ArrowSize - 2 : y + 2;
            var tip = new UiVertex(x + ArrowSize / 2f, -tipY, 0, 0, r, g, b, a);
            var left = new UiVertex(x + 1, -baseY, 0, 0, r, g, b, a);
            var right = new UiVertex(x + ArrowSize - 1, -baseY, 0, 0, r, g, b, a);
            output.Add(new WidgetTri { A = tip, B = left, C = right, Z = Z + 1, TextureId = -1, Item = -1 });
        }

        private int ButtonImage(int button)
        {
            if (_pressed == button) return FrameImage(_press, _pressTick, loop: false);
            if (_focus == button) return _focusTick % 5 >= 3 ? 1 : 0;
            return 0;
        }

        private int SpinnerImage() => Math.Clamp(FrameImage(_spin, _tick, loop: true), 0, _spinner.Length - 1);

        private static int FrameImage((int Image, int Ticks)[] frames, int tick, bool loop)
        {
            if (frames.Length == 0) return 0;
            int total = 0;
            foreach ((int _, int ticks) in frames) total += Math.Max(1, ticks);
            if (loop) tick %= total;
            foreach ((int image, int ticks) in frames)
            {
                if (tick < Math.Max(1, ticks)) return image;
                tick -= Math.Max(1, ticks);
            }
            return frames[^1].Image;
        }

        // the box art stretched to (x0, y0)-(x1, y1) with its Slice-px corners unscaled and its edges stretched one way
        private static void NineSlice(List<WidgetTri> output, int texture, float x0, float y0, float x1, float y1)
        {
            const float W = BoxX1 - BoxX0, H = BoxY1 - BoxY0;
            float[] xs = { x0, x0 + Slice, x1 - Slice, x1 }, us = { 0, Slice / W, 1 - Slice / W, 1 };
            float[] ys = { y0, y0 + Slice, y1 - Slice, y1 }, vs = { 0, Slice / H, 1 - Slice / H, 1 };
            for (int row = 0; row < 3; row++)
            {
                for (int col = 0; col < 3; col++)
                {
                    Quad(output, texture, xs[col], ys[row], xs[col + 1], ys[row + 1], us[col], vs[row], us[col + 1], vs[row + 1]);
                }
            }
        }

        private static void Quad(List<WidgetTri> output, int texture, float x0, float y0, float x1, float y1,
            float u0 = 0, float v0 = 0, float u1 = 1, float v1 = 1)
        {
            var p0 = new UiVertex(x0, -y0, u0, v0, 1, 1, 1, 1);
            var p1 = new UiVertex(x1, -y0, u1, v0, 1, 1, 1, 1);
            var p2 = new UiVertex(x1, -y1, u1, v1, 1, 1, 1, 1);
            var p3 = new UiVertex(x0, -y1, u0, v1, 1, 1, 1, 1);
            output.Add(new WidgetTri { A = p0, B = p1, C = p2, Z = Z, TextureId = texture, Item = -1 });
            output.Add(new WidgetTri { A = p0, B = p2, C = p3, Z = Z, TextureId = texture, Item = -1 });
        }
    }
}
