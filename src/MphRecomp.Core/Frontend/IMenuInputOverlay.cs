namespace MphRecomp.Frontend
{
    // A tool drawn over the front end's menus that takes all their input while it's up (FrontendSession.InputOverlay):
    // the App's main-menu CUSTOMIZE HUD (MenuHudPreview.cs), the same calls the pause overlay passes its HUD editor
    public interface IMenuInputOverlay
    {
        void Press(MenuKeys keys);
        void Navigate(int dx, int dy);
        void Touch(float x, float y);
        void Touch(float x, float y, int kind);
        void Pinch(float span, int kind); // two fingers: span apart (px); 0 the second down, 1 moved, 2 lifted
        void ScrollWheel(float notches);
        void ScrollStick(float y);
    }
}
