using System;
using MphRead.Formats;
using OpenTK.Mathematics;

namespace MphRead.Entities
{
    // recomp: the Hyper Ball in the campaign (owner 2026-12-27 "hyper ball should stay"): Dark Samus has no bombs there either,
    // so it does to the adventure's enemies what a bomb does, by the match rules' reach, wait and damage
    // (PlayerHyperBall.cs). Only in GameMode.SinglePlayer with HostHyperBall (CampaignHost.ApplySeatRules): matches and
    // their replays never get here.
    // - every enemy a bomb could hurt and in reach is zapped in turn, one a frame (hunters first)
    // - one that is latched on to her lets go, as for a bomb, and zapping it off costs no UA: with an empty pool she would
    //   have no way to get rid of it
    // - Slench's roll ends sooner under it (Enemies/41_Slench.cs), the ball doors open by themselves (DoorEntity.cs)
    public partial class PlayerEntity
    {
        public bool HyperBallStory => HostHyperBall && GameState.SinglePlayer;
        private bool HyperBallFree => HyperBallStory && AttachedEnemy != null;

        public EnemyInstanceEntity? HyperBallZappedEnemy { get; private set; } // this frame's (the draw side's red arc, tests)

        private const int _hyperLegEnemy = -2;
        private const int _hyperEnemyCap = 16; // the most that wait at once: one is zapped a frame and waits under two
        private readonly EnemyInstanceEntity?[] _hyperEnemies = new EnemyInstanceEntity?[_hyperEnemyCap];
        private readonly float[] _hyperEnemyWait = new float[_hyperEnemyCap];

        private void HyperBallEnemiesReset()
        {
            Array.Clear(_hyperEnemies);
            Array.Clear(_hyperEnemyWait);
            HyperBallZappedEnemy = null;
        }

        private bool HyperBallEnemyWaits(EnemyInstanceEntity enemy)
        {
            return Array.IndexOf(_hyperEnemies, enemy) >= 0;
        }

        private void HyperBallZapEnemies()
        {
            if (!HyperBallStory)
            {
                return;
            }
            for (int i = 0; i < _hyperEnemyCap; i++)
            {
                if (_hyperEnemies[i] != null && (_hyperEnemyWait[i] -= 1 / 60f) <= 0)
                {
                    _hyperEnemies[i] = null;
                }
            }
            int free = Array.IndexOf(_hyperEnemies, null);
            if (HyperBallZapped != null || free < 0)
            {
                return;
            }
            Vector3 center = Volume.SpherePosition;
            var reach = new CollisionVolume(center, _corRange);
            EnemyInstanceEntity? target = null;
            float best = Single.MaxValue;
            foreach (EnemyInstanceEntity enemy in _scene.GetEnemyInstanceEntities())
            {
                // (a bomb's own checks, BombEntity.Process and EnemyInstanceEntity.TakeDamage; Gorea's second form shrugs
                // bombs off by their entity type)
                if (enemy.Health == 0 || !enemy.Flags.TestFlag(EnemyFlags.CollideBeam)
                    || enemy.Flags.TestAny(EnemyFlags.Invincible | EnemyFlags.NoBombDamage)
                    || enemy.EnemyType == EnemyType.GoreaSealSphere2 || HyperBallEnemyWaits(enemy))
                {
                    continue;
                }
                CollisionResult unused = default;
                if (enemy != AttachedEnemy && !CollisionDetection.CheckVolumesOverlap(reach, enemy.HurtVolume, ref unused))
                {
                    continue;
                }
                float d = enemy == AttachedEnemy ? -1 : Vector3.DistanceSquared(center, enemy.HurtVolume.GetCenter());
                if (d < best)
                {
                    best = d;
                    target = enemy;
                }
            }
            if (target == null)
            {
                return;
            }
            _hyperEnemies[free] = target;
            _hyperEnemyWait[free] = _corZapWait;
            HyperBallZappedEnemy = target;
            HyperLegToEnemy(target);
            if (!HostOwnHyperBallSfx)
            {
                _soundSource.PlaySfx(SfxId.ELECTRICITY);
            }
            if (target == AttachedEnemy && target is Enemies.Enemy02Entity temroid)
            {
                temroid.HitByHyperBall(); // (lets go unhurt, as for a bomb)
                return;
            }
            int damage = _corZapDamage * (_doubleDmgTimer > 0 ? 2 : 1);
            target.TakeDamage((uint)damage, this);
            HyperBallDealt += damage;
        }

        private void HyperLegToEnemy(EnemyInstanceEntity target)
        {
            uint seed = (uint)(_hyperLegClock * 31 + target.Id + 17) * 0x9E3779B9u;
            Vector3 vel = HyperLegDir(ref seed) * (4 * HyperRand(ref seed));
            HyperLegAdd(target.HurtVolume.GetCenter(), Vector3.Zero, vel, 5 + (int)(HyperRand(ref seed) * 7), _hyperLegEnemy, target);
        }
    }
}
