using System.Diagnostics;
using MphRead.Formats;
using OpenTK.Mathematics;

namespace MphRead.Entities
{
    public partial class OctolithFlagEntity : EntityBase
    {
        private readonly OctolithFlagEntityData _data;
        public OctolithFlagEntityData Data => _data;
        private readonly Vector3 _basePosition = Vector3.Zero;
        public Vector3 BasePosition => _basePosition;
        private readonly bool _bounty = false;
        // recomp: false outside Capture/Bounty, where vanilla shows no octolith (e.g. Sic Transit's flags are on the
        // Defender layer too); without this the hidden flag could still be picked up, dropped and reset
        private readonly bool _modeActive = false;

        private PlayerEntity? _carrier = null;
        public PlayerEntity? Carrier => _carrier;
        private PlayerEntity? _lastCarrier = null;
        private bool _atBase = false;
        public bool AtBase => _atBase;
        private bool _grounded = false;
        private float _resetTimer = 0;
        private float _gravity = 0;

        public NodeData3? ClosestNode { get; set; } = null;
        public NodeData3? BaseClosestNode { get; set; } = null;

        public OctolithFlagEntity(OctolithFlagEntityData data, Scene scene) : base(EntityType.OctolithFlag, scene)
        {
            _data = data;
            Id = data.Header.EntityId;
            SetTransform(data.Header.FacingVector, data.Header.UpVector, data.Header.Position);
            GameMode mode = GameState.Mode;
            Recolor = mode == GameMode.Capture ? CaptureTeams.Of(data.TeamId) & 1 : 2; // recomp: was data.TeamId (blue / pink: GetModelRecolor)
            _bounty = mode != GameMode.Capture;
            _modeActive = mode == GameMode.Capture || mode == GameMode.Bounty || mode == GameMode.BountyTeams;
            if (_modeActive)
            {
                SetUpModel("octolith_ctf");
                SetUpModel(mode == GameMode.Capture ? "flagbase_ctf" : "flagbase_bounty");
                _basePosition = Position;
                SetAtBase();
            }
        }

        // recomp: the team whose octolith this is: in Capture its side's colour (CaptureTeams), else the arena data's
        public int HostTeam => _bounty ? _data.TeamId : CaptureTeams.Of(_data.TeamId);

        private void SetAtBase()
        {
            Position = _basePosition.AddY(1.25f);
            _atBase = true;
            _grounded = true;
            _resetTimer = 0;
            _gravity = 0;
            if (_carrier != null)
            {
                _carrier.OctolithFlag = null;
                _carrier = null;
            }
            _lastCarrier = null;
            ClosestNode = BaseClosestNode;
        }

        public override void GetVectors(out Vector3 position, out Vector3 up, out Vector3 facing)
        {
            position = _basePosition;
            up = UpVector;
            facing = FacingVector;
        }

        public override void GetPosition(out Vector3 position)
        {
            position = _basePosition;
        }

        public override bool Process()
        {
            base.Process();
            if (!_modeActive)
            {
                return true;
            }
            // todo?: lots of wifi stuff
            bool pickedUp = false;
            if (_carrier == null && !PlayerEntity.NetClient) // (network client: the host's events, OctolithFlagNet)
            {
                foreach (PlayerEntity player in _scene.GetPlayerEntities())
                {
                    if (player.Health == 0 || player.IsAltForm || player.IsMorphing
                        || !_bounty && player.TeamIndex == HostTeam && _atBase)
                    {
                        continue;
                    }
                    float max = Fixed.ToFloat(player.Values.MaxPickupHeight);
                    float min = Fixed.ToFloat(player.Values.MinPickupHeight);
                    float radius = Fixed.ToFloat(player.Values.BipedColRadius);
                    var cylPos = new Vector3(Position.X, Position.Y - max - 1.25f, Position.Z);
                    float cylHeight = max - min + 0.5f;
                    float radii = radius + 0.5f;
                    CollisionResult discard = default;
                    if (CollisionDetection.CheckCylinderBetweenPoints(player.PrevPosition, player.Position,
                        cylPos, cylHeight, radii, ref discard))
                    {
                        pickedUp = OnTouched(player);
                        break;
                    }
                }
                if (!_atBase && _carrier == null)
                {
                    _resetTimer += _scene.FrameTime;
                    if (_resetTimer >= 20)
                    {
                        Reset();
                    }
                }
            }
            if (_carrier != null)
            {
                _atBase = false;
                _grounded = true;
                _resetTimer = 0;
                ClosestNode = _carrier.ClosestNode;
                Position = new Vector3(
                    _carrier.Position.X + -0.35f * _carrier.Field70,
                    _carrier.Position.Y + 1.05f,
                    _carrier.Position.Z + -0.35f * _carrier.Field74
                );
                if (!PlayerEntity.NetClient && (_carrier.Health <= 0 || _carrier.IsAltForm || _carrier.IsMorphing
                    || !_carrier.LoadFlags.TestFlag(LoadFlags.Active)))
                {
                    bool reset = _carrier.Health == 0 && GameState.OctolithReset;
                    OnDropped(reset);
                }
                else if (pickedUp)
                {
                    OnPickedUp();
                }
            }
            if (_grounded)
            {
                _gravity = 0;
            }
            else
            {
                Vector3 prevPos = Position;
                (float gravity, float displacement) = ConstantAcceleration(-0.02f, _gravity);
                Position = Position.AddY(displacement);
                _gravity = gravity;
                ClosestNode = null;
                var results = new CollisionResult[16];
                int count = CollisionDetection.CheckSphereBetweenPoints(prevPos, Position, radius: 1.25f,
                    limit: 16, includeOffset: false, TestFlags.None, _scene, results);
                for (int i = 0; i < count; i++)
                {
                    CollisionResult result = results[i];
                    if (result.Plane.Y > Fixed.ToFloat(1401))
                    {
                        Vector3 pos = Position.AddY(-1.25f);
                        float dist = result.Plane.W - Vector3.Dot(pos, result.Plane.Xyz);
                        Position += result.Plane.Xyz * dist;
                        _grounded = true;
                    }
                }
                Debug.Assert(_scene.Room != null);
                if (Position.Y < _scene.Room.Meta.KillHeight && !PlayerEntity.NetClient)
                {
                    Reset();
                }
            }
            return true;
        }

        private void OnPickedUp()
        {
            Debug.Assert(_carrier != null);
            if (!_bounty)
            {
                if (PlayerEntity.Main.TeamIndex == HostTeam)
                {
                    // recomp: the main player's side's cues, none in a replay's free cam (MainCuesHeard; also below)
                    _soundSource.QueueStream(VoiceId.VOICE_OCTO_PICKUP, delay: 1, expiration: 2);
                    PlayerEntity.Main.StartFlagCarrySfx();
                    if (PlayerEntity.MainCuesHeard) Music.PlayRoomMusic(_scene.RoomId, track: 1);
                }
                else if (PlayerEntity.MainCuesHeard)
                {
                    _soundSource.PlayFreeSfx(SfxId.FLAG_ACQUIRED);
                }
            }
            else
            {
                Music.PlayRoomMusic(_scene.RoomId, track: 1);
                if (_carrier == PlayerEntity.Main)
                {
                    _soundSource.QueueStream(VoiceId.VOICE_OCTO_PICKUP, delay: 1, expiration: 2);
                    if (PlayerEntity.MainCuesHeard) _soundSource.PlayFreeSfx(SfxId.FLAG_ACQUIRED);
                }
                else
                {
                    _soundSource.QueueStream(VoiceId.VOICE_OCTO_PICKUP, delay: 1, expiration: 2);
                    PlayerEntity.Main.StartFlagCarrySfx();
                }
                if (_carrier == PlayerEntity.HudOwner) // recomp: HudOwner (a replay's watched seat; else Main), was Main (the message was in the Main block)
                {
                    PlayerEntity.Main.QueueHudMessage(128, 133, 90 / 30f, 1, 202); // return to base
                }
            }
        }

        private bool OnTouched(PlayerEntity player)
        {
            if (_lastCarrier != null && player.TeamIndex != _lastCarrier.TeamIndex)
            {
                GameState.OctolithStops[player.SlotIndex]++;
            }
            if (!_bounty && player.TeamIndex == HostTeam)
            {
                if (!_atBase)
                {
                    _soundSource.PlayFreeSfx(SfxId.FLAG_RESET2);
                    // your octolith reset! / enemy octolith reset!
                    int messageId = PlayerEntity.HudOwner.TeamIndex == HostTeam ? 201 : 207; // recomp: HudOwner (a replay's watched seat; else Main), was Main
                    PlayerEntity.Main.QueueHudMessage(128, 133, 60 / 30f, 1, messageId);
                }
                NetEvent(NetEventKind.Return, player);
                if (GameEvents.Any) GameEvents.Raise("octolith_return", player.SlotIndex, HostTeam); // recomp: mod event (GameEvents.cs)
                SetAtBase();
                return false;
            }
            if (_carrier != null)
            {
                _carrier.OctolithFlag = null;
            }
            player.OctolithFlag = this;
            _carrier = player;
            _lastCarrier = player;
            NetEvent(NetEventKind.Pickup, player);
            if (GameEvents.Any) GameEvents.Raise("octolith_pickup", player.SlotIndex, HostTeam, _bounty); // recomp: mod event (GameEvents.cs)
            _atBase = false;
            _grounded = true;
            _resetTimer = 0;
            return true;
        }

        private void Reset()
        {
            NetEvent(NetEventKind.Reset, null);
            SetAtBase();
            int messageId;
            if (!_bounty)
            {
                if (PlayerEntity.Main.TeamIndex == HostTeam)
                {
                    messageId = 201; // your octolith reset!
                    if (PlayerEntity.MainCuesHeard) _soundSource.PlayFreeSfx(SfxId.FLAG_RESET2); // recomp: MainCuesHeard
                }
                else
                {
                    messageId = 207; // enemy octolith reset!
                    if (PlayerEntity.MainCuesHeard) _soundSource.PlayFreeSfx(SfxId.FLAG_RESET1); // recomp: MainCuesHeard
                }
            }
            else
            {
                messageId = 257; // octolith reset!
                _soundSource.PlayFreeSfx(SfxId.FLAG_RESET2);
            }
            if (!_bounty && PlayerEntity.HudOwner != PlayerEntity.Main)
            {
                messageId = PlayerEntity.HudOwner.TeamIndex == HostTeam ? 201 : 207; // recomp: the watched seat's side (sounds stay Main's)
            }
            PlayerEntity.Main.QueueHudMessage(128, 133, 60 / 30f, 1, messageId);
        }

        private void OnDropped(bool reset)
        {
            Debug.Assert(_carrier != null);
            NetEvent(reset ? NetEventKind.DropReset : NetEventKind.Drop, _carrier);
            GameState.OctolithDrops[_carrier.SlotIndex]++;
            int messageId;
            if (!_bounty)
            {
                if (PlayerEntity.Main.TeamIndex == HostTeam)
                {
                    // recomp: the main player's side's cues, none in a replay's free cam (MainCuesHeard; also below)
                    if (reset)
                    {
                        messageId = 201; // your octolith reset!
                        if (PlayerEntity.MainCuesHeard) _soundSource.PlayFreeSfx(SfxId.FLAG_RESET2);
                    }
                    else
                    {
                        messageId = 230; // the enemy dropped your octolith!
                        _soundSource.QueueStream(VoiceId.VOICE_OCTO_RESET, delay: 1, expiration: 2);
                    }
                }
                else if (reset)
                {
                    messageId = 207; // enemy octolith reset!
                    if (PlayerEntity.MainCuesHeard) _soundSource.PlayFreeSfx(SfxId.FLAG_RESET1);
                }
                else
                {
                    messageId = 231; // your team dropped the octolith!
                    if (PlayerEntity.MainCuesHeard) _soundSource.PlayFreeSfx(SfxId.FLAG_DROPPED);
                }
            }
            else if (reset)
            {
                messageId = 257; // octolith reset!
                _soundSource.PlayFreeSfx(SfxId.FLAG_RESET2);
            }
            else
            {
                _soundSource.QueueStream(VoiceId.VOICE_OCTO_RESET, delay: 1, expiration: 2);
                messageId = 229; // the octolith has been dropped!
                _soundSource.PlayFreeSfx(SfxId.FLAG_DROPPED);
            }
            if (!_bounty && PlayerEntity.HudOwner != PlayerEntity.Main)
            {
                // recomp: the watched seat's side (sounds stay Main's)
                messageId = PlayerEntity.HudOwner.TeamIndex == HostTeam ? (reset ? 201 : 230) : (reset ? 207 : 231);
            }
            PlayerEntity.Main.QueueHudMessage(128, 133, 60 / 30f, 1, messageId);
            PlayerEntity.Main.StopFlagCarrySfx();
            Music.PlayRoomMusic(_scene.RoomId, track: 0);
            if (reset)
            {
                SetAtBase();
            }
            else
            {
                _grounded = false;
                _atBase = false;
                if (_carrier != null)
                {
                    _carrier.OctolithFlag = null;
                    _carrier = null;
                }
                _resetTimer = 0;
            }
        }

        public void OnCaptured()
        {
            Debug.Assert(_carrier != null);
            NetEvent(NetEventKind.Capture, _carrier);
            if (GameEvents.Any) GameEvents.Raise("octolith_capture", _carrier.SlotIndex, _bounty); // recomp: mod event (GameEvents.cs)
            if (!_bounty)
            {
                // recomp: vanilla (rev 1 ov9_3 0x212e060) compares the carrier's team with the main player's; upstream
                // compared the octolith's own team, which swapped the score and scored-on sounds
                if (!PlayerEntity.MainCuesHeard)
                {
                    // recomp: the main player's side's cues, none in a replay's free cam (MainCuesHeard; also below)
                }
                else if (_carrier.TeamIndex == PlayerEntity.Main.TeamIndex)
                {
                    _soundSource.QueueStream(VoiceId.VOICE_OCTO_SCORE, delay: 40 / 30f);
                    _soundSource.PlayFreeSfx(SfxId.SCORE);
                }
                else
                {
                    _soundSource.PlayFreeSfx(SfxId.SCORED_ON);
                }
            }
            else
            {
                if (!PlayerEntity.MainCuesHeard)
                {
                }
                else if (Bugfixes.CorrectBountySfx && _carrier.TeamIndex == PlayerEntity.Main.TeamIndex
                    || !Bugfixes.CorrectBountySfx && _carrier.IsMainPlayer)
                {
                    _soundSource.QueueStream(VoiceId.VOICE_BOUNTY, delay: 40 / 30f);
                    _soundSource.PlayFreeSfx(SfxId.SCORE);
                }
                else
                {
                    _soundSource.PlayFreeSfx(SfxId.SCORED_ON);
                }
                PlayerEntity.Main.QueueHudMessage(128, 133, 90 / 30f, 1, 203); // bounty received
            }
            PlayerEntity.Main.StopFlagCarrySfx();
            Music.PlayRoomMusic(_scene.RoomId, track: 0);
            GameState.Points[_carrier.SlotIndex]++;
            GameState.OctolithScores[_carrier.SlotIndex]++;
            SetAtBase();
        }

        // todo: is_visible for base and flag
        protected override Matrix4 GetModelTransform(ModelInstance inst, int index)
        {
            Matrix4 transform = base.GetModelTransform(inst, index);
            if (index == 1)
            {
                transform.Row3.Xyz = _basePosition;
            }
            return transform;
        }

        protected override int GetModelRecolor(ModelInstance inst, int index)
        {
            if (index == 1 && _bounty)
            {
                return 0;
            }
            // recomp: a blue / pink team's octolith and base in Capture: the two sets MphRecomp HunterColours adds last
            int count = inst.Model.Recolors.Count;
            if (!_bounty && HostTeam >= 2 && count >= (index == 0 ? 5 : 4))
            {
                return count - 4 + HostTeam;
            }
            return base.GetModelRecolor(inst, index);
        }
    }
}
