using System;
using System.Collections.Generic;
using MphRead;
using MphRead.Entities;
using OpenTK.Mathematics;

namespace MphRecomp.Campaign
{
    // A Prime arm cannon run by its own game's rules instead of MPH's gun timing (owner 2026-12-24: each cannon is to
    // look and move as in its own game). Everything it plays and every number it places the gun with was read from the
    // user's disc at import (HdGun.PrimeRules: GunImporter's gun.cfg lines and motion.bin); this class only decides when.
    //
    // What Second Hunt does           -> what the gun plays (Prime 1; its clips never stretched, each at its own length)
    //   a shot                        -> the game's shot clip, from its start
    //   charge starts                 -> the charge-up clip, then the charge loop from when the game's beam is charged
    //   a charged shot                -> the charged-shot clip, then the rest pose
    //   missiles selected             -> MPH's own opening on the Prime gun (PrimeBeamSwitch), held open at its end
    //   a missile fired               -> the missile shot clip, then the reload clip, held at its end
    //   missiles put away             -> MPH's own closing, the same way (both the game's own clips without MPH's)
    //   another beam selected         -> MPH's own beam switch on the Prime gun (PrimeBeamSwitch; owner 2026-12-26): Prime 1's
    //                                    Power Beam has no beam-change clip, the game wipes the model
    //   back from the alt form        -> the gun is drawn up over DrawTime, turning up from the holster angle
    //   MPH lowers its gun (a while   -> the game's own lowering clip, held; its way back when MPH raises the gun again
    //   without input)                   (MPH holds the next shot back until its gun is up: the lowering has to show)
    // The whole gun also rides the game's arm-motion rig (its GBSE_SDK locator): the idle clip while standing calm, one
    // of the wander clips (picked again every WanderTime of walking) while moving without firing; a clip keeps looping
    // through firing, jumping and turning, as in the game. Standing calm for long brings the game's idle fidgets on
    // that rig, and after HolsterAfter the gun is lowered by its holster clip until the player does anything.
    // Second Hunt's missiles are a selected weapon and Prime's are a button, so "missiles selected" is where the game's
    // open clip goes; in the game it follows a fidget, and a missile press plays the shot clip straight away.
    // The fidgets that show Samus's left arm play on it (PrimeLeftArm) beside the gun's own clip (major sets 0-3) or the
    // arm-motion rig's (major sets 4 and 5, minor set 1); a gun imported without the arm passes them over.
    // Not here yet: hit reactions, free look, the lock-on reach and the walk bob.
    //
    // Echoes (rules "mp2") differs where its own game does (its beam switch and hatch are MPH's as well):
    //   a missile fired               -> from a closed gun the game's first-shot clip (the hatch opens in it), from an open
    //                                    one the shot clip; the reload clip follows only while missiles are left
    //   the arm-motion rig            -> a wander clip while moving or turning with no fire (again every WanderTime),
    //                                    else the idle clip at once
    //   idle fidgets                  -> none in multiplayer, as in the game. In the campaign one timer (25 s, then 20..30)
    //                                    runs whatever the player does; when it ends the fidget plays if the player is
    //                                    standing still with no fire, else it is dropped and the timer starts over. The
    //                                    gun is lowered 105 s after the last fire the same way.
    //   a fidget or lowered gun       -> the way back at three times the speed when a fire button broke it off (for the
    //   broken off                       length of the gun's raise clip), at its own speed when moving did
    // In the game the hatch also shuts 7 s after the last missile; here it stays open while missiles are the weapon.
    //
    // Corruption (rules "mp3"): its flow is on the disc as the arm's state tables (SamusRightArmFSM and its WeaponMode
    // and HolsterMode tables); which clip a state plays is taken from the action table by the state's name.
    //   charge starts                 -> the charge-up clip, the charge loop when that clip ends (ChargeUpBeam -AnimOverR->
    //                                    ChargeLoopBeam)
    //   a missile fired               -> the first-shot clip from a closed gun, else the shot clip; the reload clip always
    //                                    follows (FireMissile -AnimOverR-> ReloadMissile)
    //   the lowered gun               -> the lower and raise clips are actions of their own; only MPH's lowering shows
    //                                    them: the game lowers its gun when its code asks, not after a time
    //   clip changes                  -> the blends of its SAND table (Import Sand3); most hold the clip being left still
    //   the arm-motion rig            -> its base pose when the gun comes to rest, then one idle clip, looped, from when a
    //                                    countdown that runs only at rest ends (every CorruptionIdleEvery). Walking and
    //                                    firing leave it alone (our reading of the arm's idle code)
    //   idle fidgets                  -> none: the disc still has the gun's fidget clips, but the game never plays them
    // In the game the hatch shuts 8 s after the last missile (MissileActive -Delay 8-> CloseMissile); as above it stays
    // open here while missiles are the weapon. The model size (ModelScale) is the older games': Corruption's own is
    // not on the disc.
    // Draw only: nothing in here reads or changes the simulation (its own Random, never the scene's).
    public sealed class PrimeGunDriver
    {
        // the size the game builds its first-person gun models at, and its time to draw the gun
        public const float ModelScale = 2f;
        public const float DrawTime = 0.45f;
        // the game restarts its wander clip this often while the player keeps moving
        const float WanderTime = 8f;
        // "moving" and "turning" as far as the idle rules go (MPH units a step; radians a second, the game's own 0.1)
        const float MovingSpeed = 0.01f, TurningRate = 0.1f;
        // MPH's standing flag drops for single steps while a player stands still (seen step by step in Tools -guntest
        // prime): on the ground = it was set within this many steps
        const int GroundSteps = 6;
        // the game's fidget timing, seconds of standing calm: the first of each kind after FidgetFirst, later ones after
        // a random wait in these ranges, none before CalmFor; the gun is lowered after HolsterAfter without a shot
        const float FidgetFirst = 20, MinorMin = 20, MinorMax = 29, MajorMin = 20, MajorMax = 30, CalmFor = 20, HolsterAfter = 105;
        // the game's minor fidget sets 0..4 and major sets 0..5; minor set 1 and every major show the left arm
        const int MinorSets = 5, MajorSets = 6, LeftArmMinorSet = 1;
        // Echoes: one fidget timer, first after this long, then a random wait MajorMin..MajorMax; a way back broken off by
        // fire runs this many times faster
        const float EchoesFidgetFirst = 25, FastBack = 3;
        // seconds of a held charge in the games: the charge-up clip starts at ChargeClipAt (Echoes: EchoesChargeClipAt),
        // the beam counts as charged, and the charge loop starts, at ChargedAt
        // Corruption: the countdown to the arm's idle clip
        const float CorruptionIdleEvery = 8;
        const float ChargeClipAt = 0.35f, EchoesChargeClipAt = 0.25f, ChargedAt = 1f;

        // One rig's playback: the clip playing (with the clips queued after it) over the clips it is still blending away
        // from. A change to another clip blends in over the disc's blend time for that pair while both keep playing (or, for
        // a blend the disc marks so, while the clip being left stands still), and a
        // change during a blend stacks on top of it, as the game's transitions nest.
        internal sealed class Track
        {
            public const int MaxLayers = 4;
            readonly HdGun.PrimeRules _rules;
            readonly string _rig;
            // bottom first; the last is the clip playing. Weight: how far this layer has blended in over the ones below
            public readonly HdGun.Anim[] Clips = new HdGun.Anim[MaxLayers];
            public readonly float[] Times = new float[MaxLayers], Weights = new float[MaxLayers];
            readonly bool[] _loops = new bool[MaxLayers], _holds = new bool[MaxLayers];
            readonly float[] _blendLeft = new float[MaxLayers], _blendLength = new float[MaxLayers];
            public int Count { get; private set; }
            readonly List<HdGun.Anim> _queue = new();
            // a change with clips of its own: from the clip playing -> those clips -> the clip asked for
            readonly Dictionary<(HdGun.Anim From, HdGun.Anim To), HdGun.Anim[]> _via = new();
            bool _loopLast, _fresh;
            HdGun.Anim[]? _asked;

            public Track(HdGun.PrimeRules rules, string rig, HdGun g, HdGun.Anim start)
            {
                _rules = rules; _rig = rig;
                Clips[0] = start; Weights[0] = 1; Count = 1;
                foreach (KeyValuePair<(string Rig, string From, string To), string[]> kv in rules.Via)
                {
                    if (kv.Key.Rig != rig || !g.Anims.TryGetValue(kv.Key.From, out HdGun.Anim? from) || !g.Anims.TryGetValue(kv.Key.To, out HdGun.Anim? to)
                        || !Array.TrueForAll(kv.Value, g.Anims.ContainsKey)) continue;
                    _via[(from, to)] = Array.ConvertAll(kv.Value, n => g.Anims[n]);
                }
            }

            // `clip` plays in place of the game's `own`: reached by the same clips in between
            public void StandIn(HdGun.Anim clip, HdGun.Anim own)
            {
                foreach (((HdGun.Anim from, HdGun.Anim to), HdGun.Anim[] via) in new List<KeyValuePair<(HdGun.Anim From, HdGun.Anim To), HdGun.Anim[]>>(_via))
                    if (to == own) _via[(from, clip)] = via;
            }

            // the last clip has played to its end (never for a looped one)
            public bool Done => _queue.Count == 0 && !_loops[Count - 1] && Times[Count - 1] >= Clips[Count - 1].Duration - 0.001f;

            public HdGun.Anim Clip => Clips[Count - 1];
            public float Time
            {
                get => Times[Count - 1];
                set => Times[Count - 1] = value;
            }

            // `clips` in order, each at its own length; the last one looped or held at its end
            public void Play(HdGun.Anim[] clips, bool loopLast = false, float at = 0)
            {
                // the game ignores a second request for the animation it has only just started
                if (_fresh && _asked != null && clips.Length == _asked.Length && clips[0] == _asked[0] && clips[^1] == _asked[^1]) return;
                _fresh = true; _asked = clips;
                _queue.Clear();
                _loopLast = loopLast;
                if (_via.TryGetValue((Clip, clips[0]), out HdGun.Anim[]? via))
                {
                    for (int i = 1; i < via.Length; i++) _queue.Add(via[i]);
                    _queue.AddRange(clips);
                    Start(via[0], 0);
                    return;
                }
                for (int i = 1; i < clips.Length; i++) _queue.Add(clips[i]);
                Start(clips[0], at);
            }

            // more clips after the ones playing (the last of all looped or held)
            public void Then(HdGun.Anim[] clips, bool loopLast = false)
            {
                _queue.AddRange(clips);
                _loopLast = loopLast;
                _loops[Count - 1] = false;
            }

            void Start(HdGun.Anim clip, float at)
            {
                float blend = _rules.BlendTime(_rig, Clip.Name, clip.Name, out bool held);
                if (blend <= 0) Count = 0; // a cut
                else if (Count == MaxLayers)
                {
                    for (int i = 1; i < Count; i++) Move(i, i - 1);
                    Count--;
                    Weights[0] = 1;
                }
                int k = Count++;
                Clips[k] = clip; Times[k] = at; _loops[k] = _loopLast && _queue.Count == 0;
                _blendLeft[k] = _blendLength[k] = k == 0 ? 0 : blend;
                Weights[k] = k == 0 ? 1 : 0;
                _holds[k] = k > 0 && held;
            }

            void Move(int from, int to)
            {
                Clips[to] = Clips[from]; Times[to] = Times[from]; Weights[to] = Weights[from]; _loops[to] = _loops[from]; _holds[to] = _holds[from];
                _blendLeft[to] = _blendLeft[from]; _blendLength[to] = _blendLength[from];
            }

            // the clip playing alone, now
            public void Cut()
            {
                Move(Count - 1, 0);
                Count = 1; Weights[0] = 1; _blendLeft[0] = 0;
            }

            public void Advance(float dt)
            {
                _fresh = false;
                int top = Count - 1, still = 0;
                for (int i = 1; i < Count; i++)
                {
                    if (_holds[i] && _blendLeft[i] > 0) still = i; // the layers under this one stand still
                }
                for (int i = still; i < Count; i++)
                {
                    Times[i] += dt;
                    float length = Clips[i].Duration;
                    if (_loops[i])
                    {
                        if (length > 0) Times[i] %= length;
                    }
                    else if (Times[i] >= length)
                    {
                        if (i == top && _queue.Count > 0)
                        {
                            float over = Times[i] - length;
                            Times[i] = length;
                            HdGun.Anim next = _queue[0];
                            _queue.RemoveAt(0);
                            Start(next, MathF.Min(over, next.Duration));
                            break; // the layers moved; the new one starts at `over` already
                        }
                        Times[i] = length;
                    }
                }
                int full = 0;
                for (int i = 1; i < Count; i++)
                {
                    if (_blendLeft[i] <= 0) continue;
                    _blendLeft[i] -= dt;
                    Weights[i] = _blendLength[i] > 0 ? Math.Clamp(1 - _blendLeft[i] / _blendLength[i], 0, 1) : 1;
                }
                for (int i = Count - 1; i >= 1; i--)
                {
                    if (_blendLeft[i] <= 0) { full = i; break; }
                }
                if (full > 0)
                {
                    // everything under a layer that has fully blended in is gone
                    for (int i = full; i < Count; i++) Move(i, i - full);
                    Count -= full;
                    Weights[0] = 1;
                }
            }
        }

        readonly GunViewmodel _vm;
        readonly HdGun.PrimeRules _rules;
        readonly HdGun _motionRig;
        readonly HdGun.Anim[] _base, _shoot, _chargeUp, _chargeLoop, _chargeShoot, _fromMissile, _toMissile, _missileShoot, _missileReload;
        readonly HdGun.Anim[] _motionBase, _motionIdle;
        readonly HdGun.Anim[][] _motionWander;
        // the arm-motion rig's minor fidgets by set (null: none), and the gun's holster clip and its way back
        readonly HdGun.Anim[]?[] _minor = new HdGun.Anim[]?[MinorSets];
        readonly bool[] _minorLoop = new bool[MinorSets];
        // the major fidgets by set: the gun's clip, or the arm-motion rig's
        readonly HdGun.Anim[]?[] _majorGun = new HdGun.Anim[]?[MajorSets], _majorMotion = new HdGun.Anim[]?[MajorSets];
        public readonly PrimeLeftArm? Arm;
        readonly int _elbow;
        readonly HdGun.Anim[]? _holster, _gunFidgetEnd;
        readonly HdGun.Anim[]? _missileCharge, _missileFull; // MPH's missile charge on this gun (PrimeBeamSwitch); null: the gun's own charge
        readonly HdGun.Anim[]? _beamSwitch; // (PrimeBeamSwitch); null: a beam change plays nothing
        // Echoes: its rules, the first missile's clip, and the length of the gun's raise clip
        readonly bool _echoes, _corruption;
        readonly HdGun.Anim[]? _missileFirst;
        readonly float _raiseLength;
        readonly HashSet<HdGun.Anim> _chargeClips = new();
        readonly int _gbse;
        readonly Matrix4[] _motionWorld;
        readonly Track _gun, _motion;
        readonly Random _random = new(12345);

        GunAnimation _prev = GunAnimation.Idle;
        int _prevFrame;
        bool _missiles, _charging, _dead, _mphLowered;
        int _sinceContinuous = 99, _sinceFired = 99, _sinceGround;
        float _wanderLeft, _lift, _yaw;
        bool _haveYaw;
        enum Rest { None, Idle, Wander }
        Rest _rest = Rest.None;
        // the idle fidgets: Starting = picked, the arm at its base pose for a step before the clip (the game loads it)
        enum Fidget { None, Starting, Playing, Holster }
        Fidget _fidget = Fidget.None;
        int _fidgetSet, _fidgetTimers = 3, _fidgetDue;
        bool _fidgetMajor;
        HdGun.Anim? _gunFidget; // the gun's own clip of the fidget playing
        float _calm, _minorTimer, _majorTimer, _minorDelay = FidgetFirst, _majorDelay = FidgetFirst, _holsterTimer;
        // Echoes: the fidget waiting for its moment (0 none, 1 minor, 2 major, 3 the lowered gun), its timer, and how
        // long the gun's clips still run fast
        int _pending, _pendingSet;
        float _fidgetTimer, _fidgetDelay = EchoesFidgetFirst, _fastLeft, _loopIn;
        bool _inRestPose = true;
        // Corruption: the gun has come to rest, and the countdown to the idle clip
        bool _atRest;
        float _idleIn;

        // the arm-motion rig's locator in gun space at the game's model size: what the whole gun is moved by
        public Matrix4 GunLocal { get; private set; } = Matrix4.Identity;
        // 1 = holstered (the gun turned down by the holster angle), 0 = drawn
        public float Lift => _lift;
        public bool MissilesOpen => _missiles;
        // Tools -guntest: the campaign's idle rules in a match too (Echoes has no fidgets in multiplayer)
        public bool CampaignIdle;
        public string MotionPlaying => _motion.Clip.Name;
        public int NotCalm { get; private set; }
        public string FidgetState => _fidget == Fidget.None ? "" : _fidget == Fidget.Holster ? "holstered" : (_fidgetMajor ? "major fidget " : "fidget ") + _fidgetSet;

        public PrimeGunDriver(GunViewmodel vm, HdGun.PrimeRules rules)
        {
            _vm = vm; _rules = rules;
            HdGun gun = vm.Gun;
            HdGun.Anim[] Clip(string action) => Array.ConvertAll(rules.Clips[action], n => gun.Anims[n]);
            _base = Clip("base"); _shoot = Clip("shoot"); _chargeUp = Clip("chargeUp"); _chargeLoop = Clip("chargeLoop");
            _chargeShoot = Clip("chargeShoot"); _fromMissile = Clip("fromMissile"); _toMissile = Clip("toMissile");
            _missileShoot = Clip("missileShoot"); _missileReload = Clip("missileReload");
            _echoes = rules.Game == "mp2";
            _corruption = rules.Game == "mp3";
            if (_corruption) _missileFirst = Clip("missileFirstShoot");
            HdGun.Anim? hatchOpen = null;
            HdGun.Anim ownOpen = _toMissile[0];
            if (PrimeBeamSwitch.Build(gun, _base[0], ownOpen) is HdGun.Anim sw) _beamSwitch = new[] { sw };
            // the missile hatch opens and closes with MPH's motion (owner 2026-12-26), both or neither
            hatchOpen = PrimeBeamSwitch.BuildHatch(gun, _base[0], ownOpen, ownOpen, close: false);
            HdGun.Anim? hatchClose = PrimeBeamSwitch.BuildHatch(gun, _base[0], ownOpen, _fromMissile[0], close: true);
            if (hatchOpen != null && hatchClose != null)
            {
                _toMissile = new[] { hatchOpen };
                _fromMissile = new[] { hatchClose };
                // the missile charge is MPH's as well (owner 2026-12-26)
                HdGun.Anim? up = PrimeBeamSwitch.BuildCharge(gun, _base[0], ownOpen, _chargeUp[^1], full: false, spinOnly: _echoes || _corruption);
                HdGun.Anim? full = PrimeBeamSwitch.BuildCharge(gun, _base[0], ownOpen, _chargeUp[^1], full: true, spinOnly: _echoes || _corruption);
                if (up != null && full != null) { _missileCharge = new[] { up }; _missileFull = new[] { full }; }
            }
            else hatchOpen = null;
            if (_echoes)
            {
                _missileFirst = Clip("missileFirstShoot");
                foreach (HdGun.Anim a in Clip("fromHolster")) _raiseLength += a.Duration;
            }
            _motionRig = rules.Motion!;
            _motionBase = new[] { _motionRig.Anims[rules.Base] };
            _motionIdle = new[] { _motionRig.Anims[rules.Idle] };
            _chargeClips.UnionWith(_chargeUp);
            _chargeClips.UnionWith(_chargeLoop);
            _motionWander = Array.ConvertAll(rules.Wander, n => new[] { _motionRig.Anims[n] });
            foreach ((string rig, int type, int set, string clip, bool loop) in rules.Fidgets)
            {
                if (rig == "motion" && type == 0 && set >= 0 && set < MinorSets && _motionRig.Anims.TryGetValue(clip, out HdGun.Anim? m))
                {
                    _minor[set] = new[] { m }; _minorLoop[set] = loop;
                }
                else if (rig == "gun" && type == 0 && set == 0 && gun.Anims.TryGetValue(clip, out HdGun.Anim? h)) _holster = new[] { h };
                else if (type == 1 && set >= 0 && set < MajorSets)
                {
                    // the game's split: sets 4 and 5 are the arm-motion rig's, the others the gun's
                    if (rig == "gun" && set < 4 && gun.Anims.TryGetValue(clip, out HdGun.Anim? mg)) _majorGun[set] = new[] { mg };
                    else if (rig == "motion" && set >= 4 && _motionRig.Anims.TryGetValue(clip, out HdGun.Anim? mm)) _majorMotion[set] = new[] { mm };
                }
            }
            if (rules.LeftArm != null) Arm = new PrimeLeftArm(rules.LeftArm, rules, MinorSets, MajorSets);
            _elbow = gun.BoneIndex("elbow");
            if (gun.Anims.TryGetValue(rules.GunFidgetEnd, out HdGun.Anim? end)) _gunFidgetEnd = new[] { end };
            _gbse = _motionRig.BoneIndex("GBSE_SDK");
            _motionWorld = new Matrix4[_motionRig.BoneCount];
            _gun = new Track(rules, "gun", gun, _base[0]);
            if (hatchOpen != null) _gun.StandIn(hatchOpen, ownOpen);
            if (_corruption)
            {
                // the lowered gun comes back by its raise clip, to rest or on to the open hatch: the blend table has it
                // in between (HdGun.PrimeRules.Via)
                _holster = Clip("toHolster");
                _gunFidgetEnd = _base;
            }
            _motion = new Track(rules, "motion", _motionRig, _motionBase[0]);
            PoseAll();
        }

        public void Update(PlayerEntity player, float dt)
        {
            GunAnimation state = player.GunAnimation;
            int frame = player.GunAnimFrame;
            bool changed = state != _prev;
            bool again = !changed && frame < _prevFrame
                && state is GunAnimation.Shot or GunAnimation.ChargeShot or GunAnimation.MissileShot or GunAnimation.Unknown9 or GunAnimation.Switch;
            int prevFrame = _prevFrame;
            _prev = state; _prevFrame = frame;

            // a death puts the gun back as a new life starts with it: closed, at rest, no clip half played
            if (player.Health <= 0 && !_dead)
            {
                _missiles = _charging = false; _inRestPose = true;
                _gun.Play(_base);
                _gun.Cut();
                Arm?.Hide();
            }
            _dead = player.Health <= 0;

            bool fired = player.Flags1.TestFlag(PlayerFlags1.ShotUncharged) || player.Flags1.TestFlag(PlayerFlags1.ShotCharged);
            _sinceFired = fired ? 0 : Math.Min(_sinceFired + 1, 9999);
            // a beam held down (Shock Coil) restarts MPH's shot every step: one shot clip, held at its furthest pose
            _sinceContinuous = fired && player.EquipInfo.Weapon != null && player.EquipInfo.Weapon.Flags.TestFlag(WeaponFlags.Continuous)
                ? 0 : Math.Min(_sinceContinuous + 1, 99);
            bool streaming = _sinceContinuous <= 4 && _gun.Clip == _shoot[0];

            // Echoes takes no shot until a lowered gun is up again: fire brings it up at speed, and the shot that Second
            // Hunt fires meanwhile shows no clip of its own
            bool raising = false;
            if (changed || again)
            {
                // anything the gun does next is at its own speed again
                if (state is not (GunAnimation.Idle or GunAnimation.UpDown)) _fastLeft = 0;
                if (_echoes && _fidget == Fidget.Holster && !_mphLowered && state is GunAnimation.Shot or GunAnimation.ChargeShot
                    or GunAnimation.MissileShot or GunAnimation.Unknown9 or GunAnimation.Charging or GunAnimation.ChargingMissile)
                {
                    _missiles = player.CurrentWeapon == BeamType.Missile;
                    ResetIdle(fast: true);
                    raising = true;
                }
                if (raising)
                {
                    _charging = state is GunAnimation.Charging or GunAnimation.ChargingMissile;
                    if (_charging) _loopIn = ChargedAt - EchoesChargeClipAt;
                }
                else switch (state)
                {
                case GunAnimation.Shot:
                    _charging = false;
                    if (!streaming) _gun.Play(_shoot);
                    break;
                case GunAnimation.ChargeShot:
                    _charging = false;
                    _gun.Play(_chargeShoot);
                    if (_chargeShoot[^1] != _base[^1]) _gun.Then(_base);
                    break;
                case GunAnimation.MissileShot or GunAnimation.Unknown9:
                    _charging = false;
                    bool spinning = InMissileCharge;
                    if (_echoes)
                    {
                        _gun.Play(_missiles ? _missileShoot : _missileFirst!);
                        WeaponInfo? w = player.EquipInfo.Weapon;
                        if (w == null || player.EquipInfo.GetAmmo == null || player.EquipInfo.GetAmmo() >= w.AmmoCost) _gun.Then(_missileReload);
                    }
                    else if (_corruption)
                    {
                        _gun.Play(_missiles ? _missileShoot : _missileFirst!);
                        _gun.Then(_missileReload);
                    }
                    else
                    {
                        _gun.Play(_missileShoot);
                        _gun.Then(_missileReload);
                    }
                    if (spinning) _gun.Cut(); // out of the spin at once, as MPH's: a blend would wind it back
                    _missiles = true;
                    break;
                case GunAnimation.MissileOpen:
                    // MPH also returns here after a missile charge or shot with the hatch already open: no second opening
                    if (!_missiles) _gun.Play(_toMissile);
                    else if (_charging) _gun.Play(new[] { _toMissile[^1] }, at: _toMissile[^1].Duration);
                    _missiles = true; _charging = false;
                    break;
                case GunAnimation.MissileClose:
                    if (_missiles) _gun.Play(_fromMissile);
                    _missiles = false; _charging = false;
                    break;
                case GunAnimation.ChargingMissile or GunAnimation.FullChargeMissile when _missileCharge != null:
                    _charging = true; // (the clips: below)
                    break;
                case GunAnimation.Charging or GunAnimation.ChargingMissile:
                    if (!_charging)
                    {
                        _gun.Play(_chargeUp);
                        if (_corruption) _gun.Then(_chargeLoop, loopLast: true); // its loop follows the clip, not a clock
                        else _loopIn = ChargedAt - (_echoes ? EchoesChargeClipAt : ChargeClipAt);
                    }
                    _charging = true;
                    break;
                case GunAnimation.FullCharge or GunAnimation.FullChargeMissile:
                    if (!_charging)
                    {
                        _gun.Play(_chargeLoop, loopLast: true);
                        _loopIn = 0;
                    }
                    _charging = true;
                    break;
                case GunAnimation.Switch:
                    // a gun left open closes; without a switch clip, one left mid-charge goes back to its rest pose
                    if (_missiles) _gun.Play(_fromMissile);
                    else if (_beamSwitch != null)
                    {
                        _gun.Play(_beamSwitch);
                        // out of a fidget or the lowered gun it goes straight into the switch, as MPH's does
                        _gunFidget = null; _inRestPose = true;
                    }
                    else if (_charging) _gun.Play(_base);
                    _missiles = false; _charging = false;
                    break;
                case GunAnimation.Idle:
                    if (_charging) _gun.Play(_base); // the charge let go of without a shot
                    _charging = false;
                    break;
                }
            }
            // a missile charge plays MPH's motion; a gun still coming up from the holster (Echoes) finishes that first
            if (_missileCharge != null && _charging && state is GunAnimation.ChargingMissile or GunAnimation.FullChargeMissile)
            {
                _loopIn = 0;
                bool full = state == GunAnimation.FullChargeMissile;
                HdGun.Anim[] want = full ? _missileFull! : _missileCharge;
                if (_gun.Clip != want[0] && _fastLeft <= 0)
                {
                    bool on = InMissileCharge;
                    _gun.Play(want, loopLast: full);
                    if (on) _gun.Cut(); // one spin runs on into the other
                    _missiles = true;
                    _gunFidget = null; _inRestPose = true;
                }
            }
            // the charge loop takes over from the charge-up clip when the game's beam counts as charged
            if (!_charging) _loopIn = 0;
            else if (_loopIn > 0 && (_loopIn -= dt) <= 0) _gun.Play(_chargeLoop, loopLast: true);
            // MPH's own lowered gun (its raise/lower clip run backwards when nothing has been pressed for a while, forwards
            // again at the next input): shown by the game's lowering clip and its way back, each at its own speed
            bool lowered = _mphLowered;
            if (state != GunAnimation.UpDown) lowered = false;
            else if (changed) lowered = frame * 2 > player.GunAnimFrameCount;
            else if (frame != prevFrame) lowered = frame < prevFrame;
            if (lowered && !_mphLowered) Lower();
            else if (!lowered && _mphLowered && _fidget == Fidget.Holster)
            {
                // up again as the game does it: to rest, or opened again with missiles selected
                _missiles = player.CurrentWeapon == BeamType.Missile && _toMissile.Length > 0;
                // (Echoes: MPH doesn't say which input raised its gun; moving alone is the one that isn't a fire button)
                ResetIdle(fast: _echoes && !Moving(player));
            }
            _mphLowered = lowered;

            // the hatch never stays open on another weapon, whatever order MPH's gun states came in
            if (_missiles && player.CurrentWeapon != BeamType.Missile && state != GunAnimation.MissileClose)
            {
                _gun.Play(_fromMissile);
                _missiles = false;
            }
            // the game's order in a step: the fire, then the idle rules, then the clips move on
            if (_corruption) UpdateIdleCorruption(player, dt, fired);
            else if (_echoes) UpdateIdleEchoes(player, dt, fired);
            else UpdateIdle(player, dt, fired);
            _gun.Advance(_fastLeft > 0 ? dt * FastBack : dt);
            _fastLeft = MathF.Max(0, _fastLeft - dt);
            if (InMissileCharge && state is GunAnimation.ChargingMissile or GunAnimation.FullChargeMissile) _gun.Time = MissileChargeTime(_gun.Clip, frame, prevFrame);
            _motion.Advance(dt);
            Arm?.Advance(dt);
            if (streaming) _gun.Time = MathF.Min(_gun.Time, _vm.ShootPeak(_shoot[0]));

            // out of the alt form the gun comes up from the holster angle
            if (player.IsAltForm || player.IsMorphing || player.IsUnmorphing)
            {
                _lift = 1;
                Arm?.Hide();
            }
            else _lift = MathF.Max(0, _lift - dt / DrawTime);

            PoseAll();
        }

        // The arm-motion rig's clip and the idle fidgets, by the game's rules (our reading of its gun idle update):
        // nothing here changes a clip that is playing unless the rule below says so.
        static bool Moving(PlayerEntity player)
        {
            Vector3 speed = player.Speed;
            return MathF.Sqrt(speed.X * speed.X + speed.Z * speed.Z) > MovingSpeed;
        }

        // what keeps the player from standing calm, one bit each (0 = calm); Tools -guntest prints it
        void ReadCalm(PlayerEntity player, float dt, bool fired, out bool moving, out bool firing)
        {
            moving = Moving(player);
            float yaw = MathF.Atan2(player.Field70, player.Field74);
            float delta = _haveYaw ? yaw - _yaw : 0;
            if (delta > MathF.PI) delta -= MathF.Tau;
            else if (delta < -MathF.PI) delta += MathF.Tau;
            float turn = delta / MathF.Max(dt, 1e-4f);
            _yaw = yaw; _haveYaw = true;
            firing = fired || _sinceFired < 6;
            _sinceGround = player.Flags1.TestFlag(PlayerFlags1.Standing) ? 0 : Math.Min(_sinceGround + 1, 9999);
            NotCalm = (firing ? 1 : 0) | (_charging ? 2 : 0) | (moving ? 4 : 0) | (_sinceGround < GroundSteps ? 0 : 8)
                | (MathF.Abs(turn) > TurningRate ? 16 : 0) | (player.IsAltForm || player.IsMorphing || player.IsUnmorphing ? 32 : 0)
                | (_lift > 0 ? 64 : 0) | (player.ScanVisor ? 128 : 0) | (player.Health <= 0 ? 256 : 0);
        }

        // Echoes' idle rules (our reading of its gun idle update, its fidget timers and the gun's state table on the disc)
        void UpdateIdleEchoes(PlayerEntity player, float dt, bool fired)
        {
            ReadCalm(player, dt, fired, out bool _, out bool firing);
            const int Fire = 1 | 2, Move = 4 | 8 | 16, Away = 32 | 64 | 128 | 256;
            bool input = (NotCalm & Fire) != 0, moving = (NotCalm & Move) != 0, away = (NotCalm & Away) != 0;

            if (_fidget != Fidget.None)
            {
                // broken off by fire, by moving or turning, or by the gun going away; a lowered gun stays until then
                // (one that MPH lowered comes up when MPH raises its own)
                if (_fidget == Fidget.Holster && _mphLowered && !away) return;
                if (input || moving || away) ResetIdle(fast: input);
                else UpdateFidget(dt);
                return;
            }
            // the timers run whatever the player does; no fidgets in the game's multiplayer
            if ((!GameState.Multiplayer || CampaignIdle) && _pending == 0 && !away)
            {
                _holsterTimer = input ? 0 : MathF.Min(_holsterTimer + dt, HolsterAfter + 1);
                _fidgetTimer += dt;
                if (_fidgetTimer > _fidgetDelay)
                {
                    _pending = _random.Next(100) > 50 ? 2 : 1;
                    _fidgetTimer = 0;
                    _fidgetDelay = MajorMin + (MajorMax - MajorMin) * _random.NextSingle();
                    _pendingSet = _random.Next(_pending == 1 ? MinorSets : MajorSets);
                }
                if (_holsterTimer > HolsterAfter) _pending = 3;
            }
            // a fidget waits for the gun to be at rest (not charging, closed, up), and is dropped there unless the player
            // is still: the arm goes to its base pose either way
            if (_pending != 0 && !_charging && !_missiles && !away && (_gun.Done || _gun.Clip == _base[^1]))
            {
                int pending = _pending, set = _pendingSet;
                _pending = 0;
                _motion.Play(_motionBase);
                _rest = Rest.None;
                if (input || moving)
                {
                    _fidgetTimer = _holsterTimer = 0;
                }
                else if (pending == 3)
                {
                    Lower();
                    return;
                }
                else if (HasFidget(pending == 2, set))
                {
                    _fidgetMajor = pending == 2; _fidgetSet = set;
                    _fidget = Fidget.Starting;
                    return;
                }
                // (a fidget that shows the left arm, imported without it: its turn passes with nothing played)
            }
            if (moving && !input)
            {
                if (_wanderLeft <= 0)
                {
                    _wanderLeft = WanderTime;
                    _motion.Play(_motionWander[_random.Next(_motionWander.Length)], loopLast: true);
                    _rest = Rest.Wander;
                }
                _wanderLeft -= dt;
            }
            else if (_rest != Rest.Idle)
            {
                _motion.Play(_motionIdle, loopLast: true);
                _rest = Rest.Idle;
            }
        }

        // Corruption's idle (our reading of the arm's idle code): the rig's base pose as the gun comes to rest, its idle
        // clip when the countdown ends. Nothing else moves the rig.
        void UpdateIdleCorruption(PlayerEntity player, float dt, bool fired)
        {
            ReadCalm(player, dt, fired, out bool _, out bool _);
            const int Input = 1 | 2 | 4 | 8 | 16, Away = 32 | 64 | 128 | 256;
            bool away = (NotCalm & Away) != 0;
            if (_fidget == Fidget.Holster)
            {
                _atRest = false;
                if (!(_mphLowered && !away) && (NotCalm & (Input | Away)) != 0) ResetIdle();
                return;
            }
            if (_charging || _missiles || away || !(_gun.Clip == _base[^1] || _gun.Done))
            {
                _atRest = false;
                return;
            }
            if (!_atRest)
            {
                _atRest = true;
                if (_gun.Clip != _base[^1]) _gun.Play(_base);
                if (_motion.Clip != _motionBase[0]) _motion.Play(_motionBase);
                return;
            }
            if ((_idleIn -= dt) >= 0) return;
            _idleIn = CorruptionIdleEvery;
            if (_motion.Clip != _motionIdle[0]) _motion.Play(_motionIdle, loopLast: true);
        }

        void UpdateIdle(PlayerEntity player, float dt, bool fired)
        {
            ReadCalm(player, dt, fired, out bool moving, out bool firing);
            bool calm = NotCalm == 0;
            if (calm)
            {
                UpdateFidget(dt);
                return;
            }
            bool wander = moving && !firing;
            if (wander)
            {
                if (_wanderLeft <= 0)
                {
                    _wanderLeft = WanderTime;
                    _motion.Play(_motionWander[_random.Next(_motionWander.Length)], loopLast: true);
                    _rest = Rest.Wander;
                }
                _wanderLeft -= dt;
            }
            // walking alone leaves the fidget timers (and a lowered gun) as they are; anything else starts them over
            if (!wander || _fidget == Fidget.Playing) ResetIdle();
        }

        void ResetIdle(bool fast = false)
        {
            // Echoes: the gun's clips run fast for the length of its raise clip (a third of it, at that speed)
            if (fast && _fidget != Fidget.None) _fastLeft = _raiseLength / FastBack;
            _pending = 0; _fidgetTimer = 0;
            // a fidget broken off: the arm back by its base clip, the gun by its own way back
            if (_fidget == Fidget.Playing && !_motion.Done) _motion.Play(_motionBase);
            if (_fidget == Fidget.Playing) Arm?.GoBack();
            if (_gunFidget != null)
            {
                // (a shot that broke it off has its clip playing already: nothing to take back)
                if (_gun.Clip != _gunFidget) _inRestPose = true;
                else if (_gunFidgetEnd != null && !_gun.Done) _gun.Play(_gunFidgetEnd);
                _gunFidget = null;
            }
            if (_fidget == Fidget.Holster && _gunFidgetEnd != null && _holster != null && _gun.Clip == _holster[0] && !_gun.Done) _gun.Play(_gunFidgetEnd);
            _fidget = Fidget.None;
            _fidgetTimers = 3; _fidgetDue = 0;
            _calm = _minorTimer = _majorTimer = _holsterTimer = 0;
            ToRestPose();
            _rest = Rest.None;
        }

        bool InMissileCharge => _missileCharge != null && (_gun.Clip == _missileCharge[0] || _gun.Clip == _missileFull![0]);

        // where a missile charge stands: on MPH's own frame, which it sets by the charge level while the charge builds
        // (UpdateGunAnimation) and runs backwards once that is let go of. MPH's frames last two steps: half a frame on in the
        // second one
        static float MissileChargeTime(HdGun.Anim clip, int frame, int prevFrame)
            => Math.Clamp((frame + (frame == prevFrame ? 0.5f : 0)) * clip.Tick, 0, clip.Duration);

        // a lowered gun, or one that played a fidget, comes back to its rest pose: closed, or open again with missiles
        // selected
        void ToRestPose()
        {
            if (_inRestPose) return;
            _gun.Play(_missiles ? _toMissile : _base);
            _inRestPose = true;
        }

        bool HasFidget(bool major, int set)
        {
            if (!major) return _minor[set] != null && (set != LeftArmMinorSet || Arm != null && Arm.Has(false, set));
            return (_majorGun[set] ?? _majorMotion[set]) != null && Arm != null && Arm.Has(true, set);
        }

        // picked: the arm-motion rig to its base pose, the fidget on the next step
        void StartFidget(bool major, int set)
        {
            _fidgetMajor = major; _fidgetSet = set;
            _motion.Play(_motionBase);
            _rest = Rest.None;
            _fidget = Fidget.Starting;
        }

        // the gun lowered by its own clip and held there; the arm at its base pose under it
        void Lower()
        {
            if (_holster == null || _fidget == Fidget.Holster) return;
            Arm?.GoBack();
            _gunFidget = null;
            _motion.Play(_motionBase);
            _gun.Play(_holster);
            _rest = Rest.None; _inRestPose = false;
            _missiles = _charging = false;
            _fidget = Fidget.Holster;
        }

        // standing calm: the idle clip, and the game's fidget timers
        void UpdateFidget(float dt)
        {
            switch (_fidget)
            {
            case Fidget.Holster:
                return;
            case Fidget.Starting:
                _fidget = Fidget.Playing;
                if (_fidgetMajor && _majorGun[_fidgetSet] is HdGun.Anim[] own)
                {
                    _gun.Play(own);
                    _gunFidget = own[0];
                    _inRestPose = false;
                }
                else if (_fidgetMajor) _motion.Play(_majorMotion[_fidgetSet]!);
                else _motion.Play(_minor[_fidgetSet]!, loopLast: _minorLoop[_fidgetSet]);
                if (_fidgetMajor || _fidgetSet == LeftArmMinorSet) Arm!.Play(_fidgetMajor, _fidgetSet);
                return;
            case Fidget.Playing:
                if (!(_gunFidget != null ? _gun.Done : _motion.Done)) return;
                _fidget = Fidget.None;
                _gunFidget = null;
                ToRestPose();
                return;
            }
            if (_echoes) return; // its timers are in UpdateIdleEchoes
            _calm += dt;
            int now = 0;
            if ((_fidgetTimers & 1) != 0 && (_minorTimer += dt) > _minorDelay) { now |= 1; _minorTimer = 0; }
            if ((_fidgetTimers & 2) != 0 && (_majorTimer += dt) > _majorDelay) { now |= 2; _majorTimer = 0; }
            _holsterTimer += dt;
            if (_holsterTimer > HolsterAfter && _holster != null)
            {
                Lower();
                return;
            }
            if (_calm > CalmFor)
            {
                if ((now & 1) != 0) _fidgetDue |= 1;
                else if ((now & 2) != 0) _fidgetDue |= 2;
            }
            bool minor = (_fidgetDue & 3) == 3 ? _random.Next(100) <= 50 : (_fidgetDue & 1) != 0;
            bool major = !minor && (_fidgetDue & 2) != 0;
            if (minor)
            {
                _fidgetTimers = 2; _fidgetDue &= ~1;
                _minorDelay = MinorMin + (MinorMax - MinorMin) * _random.NextSingle();
                int set = _random.Next(MinorSets);
                if (HasFidget(false, set))
                {
                    StartFidget(false, set);
                    return;
                }
            }
            else if (major)
            {
                _fidgetTimers = 1; _fidgetDue &= ~2;
                _majorDelay = MajorMin + (MajorMax - MajorMin) * _random.NextSingle();
                int set = _random.Next(MajorSets);
                if (HasFidget(true, set))
                {
                    StartFidget(true, set);
                    return;
                }
                // (imported without the left arm: its turn passes with nothing played)
            }
            if (_rest != Rest.Idle)
            {
                _motion.Play(_motionIdle, loopLast: true);
                _rest = Rest.Idle;
            }
        }

        void PoseAll()
        {
            bool hatch = _missiles && _chargeClips.Contains(_gun.Clip);
            _vm.PoseLayers(_gun.Count, _gun.Clips, _gun.Times, _gun.Weights, hatch, hatch ? _gun.Clip.Name + " + hatch open" : _gun.Clip.Name);

            HdGun m = _motionRig;
            foreach (int bone in m.Order)
            {
                m.Sample(_motion.Clips[0], _motion.Times[0], bone, out Quaternion r, out Vector3 p);
                for (int i = 1; i < _motion.Count; i++)
                {
                    m.Sample(_motion.Clips[i], _motion.Times[i], bone, out Quaternion r1, out Vector3 p1);
                    r = Quaternion.Slerp(r, r1, _motion.Weights[i]); p = Vector3.Lerp(p, p1, _motion.Weights[i]);
                }
                Matrix4 local = Matrix4.CreateFromQuaternion(r) * Matrix4.CreateTranslation(p * ModelScale);
                _motionWorld[bone] = m.Parent[bone] >= 0 ? local * _motionWorld[m.Parent[bone]] : local;
            }
            GunLocal = _motionWorld[_gbse];
            // Prime 1 leaves the arm where it is for as long as it shows; Echoes hands it to the gun's elbow as soon as the
            // fidget is over or broken off
            if (Arm != null && Arm.Active) Arm.Elbow = _echoes && _fidget != Fidget.Playing && _elbow >= 0 ? _vm.World[_elbow] : Matrix4.Identity;
        }

        // one clip of each rig alone (Tools -guntest): the gun's at tGun, the arm motion's at tMotion (null: its rest pose)
        public void PoseClips(string gunClip, float tGun, string? motionClip, float tMotion, float lift = 0)
        {
            _gun.Play(new[] { _vm.Gun.Anims[gunClip] }, at: tGun);
            _gun.Cut();
            _motion.Play(motionClip != null ? new[] { _motionRig.Anims[motionClip] } : _motionBase, at: tMotion);
            _motion.Cut();
            _lift = lift;
            PoseAll();
        }

        // Tools -guntest switch: the beam switch `t` seconds in; false when this gun has none
        public bool PoseSwitch(float t)
        {
            if (_beamSwitch == null) return false;
            _gun.Play(_beamSwitch, at: t);
            _gun.Cut();
            _motion.Play(_motionBase);
            _motion.Cut();
            _lift = 0;
            PoseAll();
            return true;
        }

        // Tools -guntest arm: a fidget with the left arm posed `t` seconds in, or started now if the gun is at rest
        public void PoseFidget(bool major, int set, float t)
        {
            HdGun.Anim[]? own = major ? _majorGun[set] : null;
            HdGun.Anim[] rig = own != null ? _motionBase : major ? _majorMotion[set]! : _minor[set]!;
            _fidget = Fidget.Playing;
            Arm!.PoseClip(major, set, t);
            PoseClips((own ?? _base)[0].Name, own != null ? t : 0, rig[0].Name, own != null ? 0 : t);
            _fidget = Fidget.None;
        }

        public bool TryFidget(bool major, int set)
        {
            if (_fidget != Fidget.None || NotCalm != 0 || !HasFidget(major, set)) return false;
            StartFidget(major, set);
            return true;
        }

        // The gun in the game's camera frame, as this project's gun space has it (X left, Y up, Z forward; the disc's
        // X right / Y forward / Z up position converted the way the model was): the model at the game's size, moved by
        // the arm-motion locator, set at the tweak's gun position and turned down about the eye by the holster lift.
        public Matrix4 CameraMatrix() => FromGunFrame(_vm.Gun.Root * Matrix4.CreateScale(ModelScale) * GunLocal);

        // the muzzle's effects -> world: Retro's axes (X right, Y forward, Z up) in metres at the muzzle, moving with the gun
        public Matrix4 FxMatrix(int muzzleBone, Matrix4 view, float depth)
        {
            Matrix4 m = FromGunFrame(new Matrix4(-1, 0, 0, 0, 0, 0, 1, 0, 0, 1, 0, 0, 0, 0, 0, 1) * GunLocal);
            m.Row3 = new Vector4(CameraPoint(muzzleBone), 1);
            return ToWorld(m, view, depth);
        }

        // the same at the "elbow" locator and turned with it: Prime's light beams while the cannon charges (PrimeGunEffects)
        public bool HasElbow => _elbow >= 0;
        public Matrix4 ElbowFxMatrix(Matrix4 view, float depth)
        {
            Matrix4 turn = _vm.World[_elbow].ClearTranslation().ClearScale();
            Matrix4 m = FromGunFrame(new Matrix4(-1, 0, 0, 0, 0, 0, 1, 0, 0, 1, 0, 0, 0, 0, 0, 1) * turn * GunLocal);
            m.Row3 = new Vector4(CameraPoint(_elbow), 1);
            return ToWorld(m, view, depth);
        }

        // the left arm's, while it shows
        public Matrix4 ArmMatrix(Matrix4 view, float depth) => ToWorld(FromGunFrame(Arm!.GunFrame()), view, depth);

        Matrix4 FromGunFrame(Matrix4 m)
        {
            m *= Matrix4.CreateTranslation(-_rules.GunPos.X, _rules.GunPos.Z, _rules.GunPos.Y);
            if (_lift > 0.01f) m *= Matrix4.CreateRotationX(MathHelper.DegreesToRadians(_rules.HolsterAngle) * _lift);
            return m;
        }

        // model -> world for a view matrix (world -> view, OpenGL's: X right, Y up, Z toward the viewer). `depth` scales
        // the whole arrangement about the eye: the picture is the same at any value, only how far out the gun sits
        // against the room changes (the renderer keeps it where MPH's own gun is, so walls cover it as before).
        public Matrix4 ModelMatrix(Matrix4 view, float depth) => ToWorld(CameraMatrix(), view, depth);

        static Matrix4 ToWorld(Matrix4 camera, Matrix4 view, float depth)
            => camera * Matrix4.CreateScale(-depth, depth, -depth) * view.Inverted();

        // where a bone of the gun is in the camera frame (CameraMatrix's), and the muzzle's rest distance ahead of the eye
        public Vector3 CameraPoint(int bone) => Vector3.TransformPosition(_vm.BonePosition(bone), CameraMatrix());

        public float RestMuzzleAhead(Vector3 restMuzzle) => _rules.GunPos.Y + restMuzzle.Z * ModelScale;

        // the game's field of view, top to bottom, in degrees
        public float FovY => _rules.Fov;
    }
}
