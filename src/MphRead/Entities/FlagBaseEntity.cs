using MphRead.Formats;
using OpenTK.Mathematics;

namespace MphRead.Entities
{
    public class FlagBaseEntity : EntityBase
    {
        private readonly FlagBaseEntityData _data;
        public FlagBaseEntityData Data => _data;
        private readonly CollisionVolume _volume;
        private readonly bool _capture = false;
        private readonly bool _modeActive = false; // recomp: see OctolithFlagEntity

        public int HostTeam => CaptureTeams.Of((int)_data.TeamId); // recomp: its side's team in Capture

        public NodeData3? ClosestNode { get; set; } = null;

        // flag base has a model in Bounty, but is invisible in Capture
        protected override Vector4? OverrideColor { get; } = new ColorRgb(15, 207, 255).AsVector4();

        public FlagBaseEntity(FlagBaseEntityData data, Scene scene) : base(EntityType.FlagBase, scene)
        {
            _data = data;
            Id = data.Header.EntityId;
            SetTransform(data.Header.FacingVector, data.Header.UpVector, data.Header.Position);
            _volume = CollisionVolume.Move(_data.Volume, Position);
            // note: an explicit mode check is necessary because e.g. Sic Transit has OctolithFlags/FlagBases
            // enabled in Defender mode according to their layer masks, but they don't appear in-game
            GameMode mode = GameState.Mode;
            if (mode == GameMode.Capture)
            {
                AddPlaceholderModel();
            }
            else if (mode == GameMode.Bounty || mode == GameMode.BountyTeams)
            {
                SetUpModel("flagbase_cap");
            }
            _capture = mode == GameMode.Capture;
            _modeActive = _capture || mode == GameMode.Bounty || mode == GameMode.BountyTeams;
        }

        public override bool Process()
        {
            base.Process();
            if (!_modeActive)
            {
                return true;
            }
            foreach (PlayerEntity player in _scene.GetPlayerEntities())
            {
                if (player.OctolithFlag == null || _capture && player.TeamIndex != HostTeam)
                {
                    continue;
                }
                if (_volume.TestPoint(player.Position))
                {
                    if (_capture && !CheckOwnOctolith(player))
                    {
                        if (player == PlayerEntity.HudOwner) // recomp: HudOwner (a replay's watched seat; else Main), was Main
                        {
                            PlayerEntity.Main.QueueHudMessage(128, 50, 1 / 1000f, 0, 232); // your octolith is missing!
                        }
                        continue;
                    }
                    if (!PlayerEntity.NetClient) // (network client: the host's capture event, OctolithFlagNet)
                    {
                        player.OctolithFlag.OnCaptured();
                    }
                }
            }
            return true;
        }

        private bool CheckOwnOctolith(PlayerEntity player)
        {
            foreach (OctolithFlagEntity octolith in _scene.GetOctolithFlagEntities())
            {
                if (octolith.HostTeam == player.TeamIndex && !octolith.AtBase)
                {
                    return false;
                }
            }
            return true;
        }

        // todo: is_visible
        public override void GetDisplayVolumes()
        {
            if (_scene.ShowVolumes == VolumeDisplay.FlagBase)
            {
                AddVolumeItem(_volume, Vector3.One);
            }
        }
    }
}
