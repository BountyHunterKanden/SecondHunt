namespace MphRecomp.App;

// Whether the menus' A is held down right now (a controller's A, or Enter / Space on a PC keyboard). The menus get their
// buttons as presses (MenuKeys); the HUD editor's DRAW page also needs to know when A is let go: its PEN / ERASER draw
// only while A is held (owner 2026-12-12: "pen and eraser need to not be toggles but something you press/click or hold
// to use"). Set by the hosts where they read the buttons (SecondHunt.Desktop DesktopInput, Android CampaignActivity /
// GameActivity), read on the render thread.
// Also the direction held on the D-pad / left stick (owner 2026-12-12: "holding dpad or direction should keep moving
// cursor while drawing"): the menus get a direction once a push (Navigate); the DRAW page repeats its cursor while the
// direction is still held (HudEditor.Draw.cs DrawRepeat). A PC keyboard's arrows repeat by themselves (key repeat).
// Also L / R held (owner 2026-12-12: "there should be a way to adjust size as a whole, and height, and width, of a shape
// brush with control pad or keyboard"): with a shape picked, a tap of L / R makes it smaller / bigger, and L or R held with
// the D-pad changes its width (left / right) or height (up / down) (HudEditor.Draw.cs DrawPress / DrawNavigate).
public static class MenuHold
{
    static volatile bool s_pad, s_key;
    static volatile int s_shoulders;       // L / R held: bits 1 2 the controller (every poll / key down-up), 4 8 the keyboard
    static volatile int s_axisX, s_axisY;  // the D-pad HAT / left stick (dy +1 = up)
    static volatile int s_keys;            // the D-pad sent as keys (Android DPAD_UP / DOWN / LEFT / RIGHT): bits 1 2 4 8

    // a controller's A (Desktop: every poll; Android: key down / up)
    public static void Pad(bool down) => s_pad = down;

    // the keyboard's Enter / Space (Desktop)
    public static void Key(bool down) => s_key = down;

    public static bool A => s_pad || s_key;

    // a controller's L / R (Desktop: every poll)
    public static void Shoulders(bool l, bool r) => s_shoulders = (s_shoulders & 12) | (l ? 1 : 0) | (r ? 2 : 0);

    // one of them down / up as a key: `keyboard` false = a controller's L1 / R1 sent as keys (Android), true = the PC
    // keyboard's Q / E / Page Up / Page Down
    public static void ShoulderKey(bool right, bool down, bool keyboard = false)
    {
        int bit = (right ? 2 : 1) << (keyboard ? 2 : 0);
        s_shoulders = down ? s_shoulders | bit : s_shoulders & ~bit;
    }

    public static bool Shoulder => s_shoulders != 0;

    // the D-pad's HAT or the left stick, as the menus step them (-1, 0, 1; dy +1 = up): every poll / motion event
    public static void Dir(int dx, int dy)
    {
        s_axisX = dx;
        s_axisY = dy;
    }

    // a D-pad sent as keys: 0 up, 1 down, 2 left, 3 right (Android key down / up)
    public static void DpadKey(int which, bool down)
    {
        if (which < 0 || which > 3) return;
        int bit = 1 << which;
        s_keys = down ? s_keys | bit : s_keys & ~bit;
    }

    // the direction held now (dy +1 = up)
    public static int DirX
    {
        get
        {
            int k = s_keys, x = ((k & 8) != 0 ? 1 : 0) - ((k & 4) != 0 ? 1 : 0);
            return x != 0 ? x : s_axisX;
        }
    }

    public static int DirY
    {
        get
        {
            int k = s_keys, y = ((k & 1) != 0 ? 1 : 0) - ((k & 2) != 0 ? 1 : 0);
            return y != 0 ? y : s_axisY;
        }
    }
}
