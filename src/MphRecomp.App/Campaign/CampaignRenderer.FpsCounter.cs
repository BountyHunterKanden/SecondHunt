using MphRecomp.App.Platform;

namespace MphRecomp.App;

// SETTINGS > VISUALS > GRAPHICS "fps counter" (Platform/FpsCounter.cs) set to IN GAME shows only here, and only while
// nothing covers the play: not over a menu, photo mode, the ship, a movie, the map or a match's results
sealed partial class CampaignRenderer : IPlayScreen
{
    public bool InPlay => _host != null && _error == null && !_menuBackdrop && !PhotoOpen && PauseMenu?.IsOpen != true
        && (_host.Match != null ? _matchResults == null && !MphRead.Entities.PlayerEntity.SideViewOn
            : !ShipOpen && !MovieShowing && !MapOpen);
}
