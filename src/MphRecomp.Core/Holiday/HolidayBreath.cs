using System;
using System.Collections.Generic;
using MphRead;
using MphRead.Effects;
using MphRead.Entities;
using MphRead.Formats;
using OpenTK.Mathematics;

namespace MphRecomp.Holiday
{
    // HOLIDAY MODE's breath (owner 2026-11-20, changed 2026-11-30: "these need to be way smaller ... it only doesnt show if
    // the map is entirely in doors"): every few seconds a small puff of the game's own smoke in front of each hunter's
    // visor, anywhere on a map with open sky somewhere (its indoor parts too), never on a fully indoor map. A cosmetic
    // effect (Renderer.HostCosmetic.cs: its own pools and random numbers), so play, replays and online are unchanged.
    public static class HolidayBreath
    {
        static int _puff = 39; // steamSamusShip
        const float Every = 3.2f, Spread = 1.4f; // seconds between puffs: Every to Every + Spread
        const float Ahead = 0.45f, AheadMain = 0.7f, Down = 0.15f, DownMain = 0.3f;
        // steamSamusShip's steam lives a few seconds and grows into a cloud over the view; a breath plays its whole grow
        // and fade in this long instead (the particle's curves run over its Lifespan)
        static float _life = 1.2f;
        // the puff's size against the effect's own (its particles' size and spread; HostCosmeticAfter)
        static float _size = 0.4f;

        static readonly Random _random = new(); // (when puffs come: not the game's random numbers)
        static readonly Dictionary<int, float> _next = new();
        static readonly List<(EffectElementEntry Entry, float Born)> _puffs = new(); // (Born: a pool slot used again is someone else's)
        // each puff particle's birth and the size this file last gave it (the effect sets its own size again each frame;
        // a size still at ours wasn't, and isn't shrunk twice)
        static readonly Dictionary<EffectParticle, (float Born, float Size)> _shrunk = new();
        static Scene? _scene;

        public static void Frame(Scene scene, bool mapHasSky)
        {
            if (scene != _scene)
            {
                _scene = scene;
                _next.Clear();
                _puffs.Clear();
                _shrunk.Clear();
            }
            Shorten();
            if (!mapHasSky)
            {
                return;
            }
            float now = scene.ElapsedTime;
            var players = PlayerEntity.Players; // (var: as an IReadOnlyList it was boxed every step)
            for (int i = 0; i < players.Count && i < PlayerEntity.PlayerCount; i++)
            {
                PlayerEntity player = players[i];
                // your own shows too (owner 2026-12-05: always in third person, back on in first person to judge the smaller
                // puffs; replaces 11-20 "only other players' breath shows")
                if (player == null || !player.LoadFlags.TestFlag(LoadFlags.Active) || player.Health <= 0 || player.IsAltForm)
                {
                    continue;
                }
                if (!_next.TryGetValue(i, out float next) || next > now + Every + Spread)
                {
                    _next[i] = now + (float)_random.NextDouble() * Every; // (out of step with each other)
                    continue;
                }
                if (now < next)
                {
                    continue;
                }
                _next[i] = now + Every + (float)_random.NextDouble() * Spread;
                Vector3 head = player.CameraInfo.Position;
                Vector3 facing = player.CameraInfo.Facing;
                // in a cutscene the sequence moves your camera (PlayerCamera.UpdateCamera returns early), so your breath comes
                // from your hunter's head (the first-person eye height, UpdateCameraFirst), not the cutscene camera (owner
                // 2026-12-12: "the breath in holiday mode shows in cut scenes as if the camera is you")
                bool camSeq = player.IsMainPlayer && CameraSequence.Current != null;
                if (camSeq)
                {
                    head = player.Position + new Vector3(0, Fixed.ToFloat(player.Values.AimYOffset), 0);
                    facing = player.FacingVector;
                }
                // the first-person view's spot (further out, lower: in front of the visor); in third person your hunter's head
                bool main = player.IsMainPlayer && !camSeq && !player.Flags2.TestFlag(PlayerFlags2.DrawnThirdPerson);
                Vector3 at = head + facing * (main ? AheadMain : Ahead) - new Vector3(0, main ? DownMain : Down, 0);
                if (scene.HostSpawnCosmeticEffect(_puff, Matrix4.CreateTranslation(at)) is EffectElementEntry puff)
                {
                    _puffs.Add((puff, puff.CreationTime));
                }
            }
        }

        // after the cosmetic effects ran, before they're drawn (Scene.HostCosmeticAfter): the puffs at _size, their size and
        // how far their particles drift
        public static void After(Scene scene)
        {
            if (scene != _scene || _size == 1)
            {
                return;
            }
            if (_puffs.Count == 0)
            {
                _shrunk.Clear();
                return;
            }
            foreach ((EffectElementEntry puff, float born) in _puffs)
            {
                if (puff.CreationTime != born)
                {
                    continue;
                }
                foreach (EffectParticle p in puff.Particles)
                {
                    bool fresh = !_shrunk.TryGetValue(p, out var had) || had.Born != p.CreationTime;
                    if (fresh)
                    {
                        p.Speed *= _size;
                    }
                    if (fresh || p.Scale != had.Size)
                    {
                        p.Scale *= _size;
                    }
                    _shrunk[p] = (p.CreationTime, p.Scale);
                }
            }
        }

        static void Shorten()
        {
            for (int i = _puffs.Count - 1; i >= 0; i--)
            {
                (EffectElementEntry puff, float born) = _puffs[i];
                if (puff.CreationTime != born || (puff.Expired && puff.Particles.Count == 0))
                {
                    _puffs.RemoveAt(i);
                    continue;
                }
                foreach (EffectParticle p in puff.Particles)
                {
                    if (p.Lifespan > _life)
                    {
                        p.Lifespan = _life;
                        p.ExpirationTime = p.CreationTime + _life;
                    }
                }
            }
        }
    }
}
