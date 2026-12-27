using System;
using System.Collections.Generic;
using MphRecomp.Config;

namespace MphRecomp.Frontend
{
    // VISUALS > GRAPHICS on a PC: SCREEN MODE and WINDOW SIZE (owner 2026-12-24: "Always open on main, add screen mode and
    // window size"). The window is the PC app's (SecondHunt.Desktop WindowPrefs) and so is the choice, kept in its
    // window.json: a window is per PC, not part of a profile. The app fills the hooks in; Android leaves them null: no rows.
    public sealed partial class RecompMenus
    {
        // full screen (borderless) now, or about to be
        public static Func<bool>? ScreenFull { get; set; }
        public static Action<bool>? ScreenSetFull { get; set; }
        // the window's size in words, and a step through the sizes that fit the monitor
        public static Func<string>? WindowSizeName { get; set; }
        public static Action<int>? WindowSizeStep { get; set; }

        private static void AddScreenRows(List<RowModel> rows)
        {
            if (ScreenFull is not { } full || ScreenSetFull is not { } set) return;
            rows.Add(new RowModel
            {
                Label = "screen\nmode",
                Description = "full screen or a window.",
                Value = () => full() ? "FULL SCREEN" : "WINDOWED",
                Step = _ => set(!full())
            });
            if (full() || WindowSizeName is not { } name || WindowSizeStep is not { } step) return; // (full screen is the monitor's size)
            rows.Add(new RowModel
            {
                Label = "window\nsize",
                Description = "the size of the game's picture in its window.",
                Value = name,
                Step = step
            });
        }

        private bool? _screenWas;

        // F11 / Alt+Enter with VISUALS open: its rows again (WINDOW SIZE comes and goes)
        private void TickScreen()
        {
            if (ScreenFull == null) return;
            bool now = ScreenFull();
            bool changed = _screenWas is bool was && was != now;
            _screenWas = now;
            if (!changed || _lookPage is not { } sp || _drawMenu is not { } menu || menu.Page?.Index != sp.Page || menu.PendingPage != -1) return;
            Rebuild(sp);
            ShowSection(menu, sp);
        }
    }
}
