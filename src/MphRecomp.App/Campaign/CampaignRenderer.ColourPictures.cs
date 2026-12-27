using MphRecomp.Frontend;

namespace MphRecomp.App;

// HUNTER COLOUR's colour box (MultiplayerMenu.AskCampaignColour, owner 2026-12-07 #14) shows the file's look in each colour
// (CharacterPictures.ForColour). Only the front end drew those pictures (FrontendRenderer steps CharacterPictureRender and
// sets CharacterPictures.HostRenders), and the campaign runs in its own process, so a colour never drawn in the menus
// stayed "no picture" (owner 2026-12-12, public 0.6.2 on the Odin: "the color picker in campaign ... seems to never draw
// the different colors, at least for samus"). The campaign draws them too: one job at a time, a few ms a frame, only on a
// campaign file (never in a match: its pause doesn't stop the game) and only while the pause menu is up.
internal sealed partial class CampaignRenderer
{
    readonly CharacterPictureRender _colourPictures = new();

    // GL thread, before the pause menu draws (it leaves the window's framebuffer bound and the screen's viewport)
    void StepColourPictures()
    {
        if (PauseMenu?.IsOpen != true || FileColour() == null) return;
        CharacterPictures.HostRenders = true; // (set before the box can open: the pause is up a frame before any row is pressed)
        _colourPictures.Step(_width, _height);
    }
}
