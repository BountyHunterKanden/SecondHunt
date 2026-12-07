using MphRead.Entities;

namespace MphRead
{
    // recomp (owner 2026-11-29: the main-menu HUD editor loads no map): the half of AddRoom a scene with players and no
    // room still needs, so its main player's HUD runs as a match's does (MphRecomp CampaignHost.StartHudView). Players in,
    // the match's HUD values (GameState.Setup), the player's own camera. No room: Scene.OnUpdateFrame runs no match rules
    // (no clock, no GAME OVER), no room music. The mode is GameState.Mode (the editor's MODE pick). Call after AddPlayer and SceneSetup.HostLoadHudView, before OnLoad.
    public partial class Scene
    {
        public void HostStartWithoutRoom()
        {
            GameState.Setup(this);
            PlayerEntity.PlayerAiData.InitializeGlobals();
            // (not Menu.ApplyMultiplayerSettings: the last match's rules would carry in, its teams on a free-for-all
            // mode's view; the view shows the mode's own goals and clock, which never run)
            HostHudStandIn = true; // (no room: the mode parts' stand-ins, HUD/HostHudElements.cs)
            for (int i = 0; i < PlayerEntity.Players.Count; i++)
            {
                PlayerEntity player = PlayerEntity.Players[i];
                if (player.LoadFlags.TestFlag(LoadFlags.SlotActive))
                {
                    InsertEntityByType(player);
                }
            }
            _cameraMode = PlayerEntity.Main.LoadFlags.TestFlag(LoadFlags.Active) ? CameraMode.Player : CameraMode.Roam;
            _inputMode = _cameraMode == CameraMode.Player ? InputMode.All : InputMode.CameraOnly;
        }
    }
}
