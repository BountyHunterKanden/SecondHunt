using MphRead.Formats;

namespace MphRead
{
    public partial class Scene
    {
        // recomp (sim cost, 12-11): with HostSkipDrawList, a step the player will never see (the app's
        // earlier steps of a frame that runs two or more) still keeps what the next drawn picture carries over from it:
        // players' charge/muzzle effects are placed at this step's gun (PlayerSkipDraw.cs) and the host's cosmetic
        // effects (holiday snow) age. Off (the default, and a replay seek's unseen steps): MphRead's skip as before.
        // Checked by MphRead.Tools -drawskiptest (each built step's draw list and HUD equal with and without skips).
        public bool HostSkipDrawLooks { get; set; }
    }
}

namespace MphRead.Entities
{
    public partial class PlayerEntity
    {
        // a skipped step (Scene.HostSkipDrawLooks): Draw places the charge/muzzle effects at the gun's pose (PlayerDraw.cs),
        // and they spawn this step's particles there, so a player that has one draws (its items are thrown away with
        // the step's list); one without has nothing the next picture keeps but Draw's two flags, set here as Draw sets them
        internal void HostSkippedDraw()
        {
            if (_chargeEffect != null || _muzzleEffect != null)
            {
                Draw();
                HostTagFx();
                return;
            }
            HostSkippedDrawFlags();
        }

        // Draw's Lod1 and DrawnThirdPerson, which the next step's play reads: a frozen biped's thaw shatters its ice on the
        // drawn LOD's nodes (PlayerInput.cs), and those effects draw from Rng1, which the match checks. Same early returns,
        // LOD distance and drawn test as PlayerDraw.cs Draw (lines ~139-228), with nothing animated or listed.
        private void HostSkippedDrawFlags()
        {
            if (IsMainPlayer && HostHideMainPlayer || SlotIndex == HostHideSeat || HostSeated)
            {
                return;
            }
            if (Flags2.TestFlag(PlayerFlags2.HideModel) && !KeptWhileDead)
            {
                return;
            }
            Flags2 &= ~PlayerFlags2.Lod1;
            if (!IsMainPlayer && !Features.MaxPlayerDetail
                && (Position - Main.CameraInfo.Position).LengthSquared >= 3 * 3)
            {
                Flags2 |= PlayerFlags2.Lod1;
            }
            Flags2 &= ~PlayerFlags2.DrawnThirdPerson;
            if (IsMainPlayer || HostFirstPersonView || IsVisible(NodeRef) || HostDrawAnyPart)
            {
                bool drawBiped = !IsMainPlayer && !HostFirstPersonView || CameraType != CameraType.First
                    || CameraSequence.Current != null || _camSwitchTimer < Values.CamSwitchTime * 2
                    || IsMainPlayer && (HostShowMainBiped || HostMainSpectated);
                if (IsAltForm || drawBiped)
                {
                    Flags2 |= PlayerFlags2.DrawnThirdPerson;
                }
            }
        }
    }
}
