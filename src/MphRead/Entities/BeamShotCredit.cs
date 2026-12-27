using System;
using MphRead.Formats;

namespace MphRead.Entities
{
    // recomp (2026-12-12, true RESULTS efficiency; owner: "i think we should fix it to give "true" efficiency. can we do this
    // without changing math or values but just "fix" how its presented or counted?"): counting only, no damage or weapon value
    // changes. RESULTS efficiency is 100 * BeamDamageDealt / BeamDamageMax (MphRecomp MatchResults). The game counts a shot's
    // body damage as fired at spawn, then adds each hit's real damage as dealt (headshot damage, the Shock Coil lock-on bonus
    // added after spawn, every splash hit, the Weavel Halfturret's beams that were never counted as fired), clamped to fired
    // (rev 1 arm9 0x20418A0 / 0x20422C4 / 0x2017558), so those cover misses: Yaba's 100% with missed Shock Coil and
    // Imperialist shots (Discord 12-08). Now each shot carries an allowance, the amount it added to BeamDamageMax, and its hits
    // add at most that: a direct hit adds what is left of it, a splash hit what it dealt up to what is left. Everything of one
    // shot shares the one allowance: its beam, a bounce off a wall (the ricochet re-Spawn, not counted as fired again), the
    // charged Judicator's ice wave, and an online hit claim's stand-in. Rulings 12-12 ("go with your recommendation on the
    // zero-damage hits"): a direct hit on a player that range falloff rounds to 0 still counts; a teammate never counts;
    // spawn-protected and immune targets stay misses (TakeDamage's early returns). The sim never reads these, so replays are
    // unchanged; keyframes carry the allowance (a plain object the snapshot walks, shared references kept).
    public sealed class ShotCredit
    {
        public int Left;

        public ShotCredit(int left)
        {
            Left = left;
        }
    }

    public partial class BeamProjectileEntity
    {
        // this beam's shot's allowance (null: nothing to credit, e.g. a Halfturret's or an enemy's beam)
        public ShotCredit? HostShotCredit { get; set; }

        // set around CheckSplashDamage: a hit taken now is a splash hit (adds what it dealt, up to what is left)
        internal bool HostCreditSplash { get; private set; }

        // set around a claimed head upgrade (BeamHitClaims.HostClaimHit already != 0): the body hit already took the allowance
        internal bool HostCreditOff { get; set; }

        // what a hit dealing `dealt` adds to the shooter's BeamDamageDealt, taken from the shot's allowance
        internal int HostTakeShotCredit(int dealt)
        {
            ShotCredit? credit = HostShotCredit;
            if (credit == null || credit.Left <= 0 || HostCreditOff)
            {
                return 0;
            }
            int add = HostCreditSplash ? Math.Clamp(dealt, 0, credit.Left) : credit.Left;
            credit.Left -= add;
            return add;
        }

        // Spawn: the allowance of a new shot that added `counted` to BeamDamageMax (or a bounce's parent shot's own)
        private static ShotCredit? HostNewShotCredit(EntityBase owner, int counted, ShotCredit? parent, bool bounce)
        {
            if (bounce)
            {
                return parent;
            }
            return owner.Type == EntityType.Player && counted > 0 ? new ShotCredit(counted) : null;
        }
    }

    public partial class PlayerEntity
    {
        // TakeDamage, a beam hit that got past its early returns: what it adds to the shooter's BeamDamageDealt (the shot's
        // allowance, BeamShotCredit.cs), kept to their BeamDamageMax as the game does (rev 1 arm9 0x2017558). A teammate
        // never counts, friendly fire on or off (owner ruling 12-12)
        private void HostCountBeamDealt(PlayerEntity attacker, BeamProjectileEntity beam, uint damage)
        {
            if (GameState.Teams && attacker.TeamIndex == TeamIndex)
            {
                return;
            }
            int add = beam.HostTakeShotCredit((int)Math.Min(damage, Int32.MaxValue));
            if (add > 0)
            {
                GameState.BeamDamageDealt[attacker.SlotIndex] = Math.Min(
                    GameState.BeamDamageDealt[attacker.SlotIndex] + add,
                    GameState.BeamDamageMax[attacker.SlotIndex]
                );
            }
        }

        // a direct beam hit whose range falloff left 0 damage (ProcessCollision / a claimed hit skip TakeDamage then): it counts
        // as a hit (owner ruling 12-12) when TakeDamage would have taken it, i.e. past the same early returns: a downed
        // player, a match client (the host counts), a seated turret occupant, a cutscene, spawn protection, a bot's Bit13 and
        // an immune hunter stay misses. Counting only: no damage, sound, flash or invulnerability
        internal void HostCreditZeroHit(BeamProjectileEntity beam)
        {
            if (_health == 0 || !NetDamageAllowed || HostSeated && HostSeatSafe && !_netApplyingDamage
                || IsMainPlayer && CameraSequence.Current?.BlockInput == true
                || _spawnInvulnTimer > 0 || IsBot && AiData.Flags2.TestFlag(AiFlags2.Bit13)
                || BeamEffectiveness[PirateBlaster.BaseIndex(beam.Beam)] == Effectiveness.Zero)
            {
                return;
            }
            PlayerEntity? attacker = beam.Owner switch
            {
                PlayerEntity p => p,
                HalfturretEntity t => t.Owner,
                _ => null
            };
            if (attacker != null && attacker != this)
            {
                HostCountBeamDealt(attacker, beam, 0);
            }
        }
    }
}
