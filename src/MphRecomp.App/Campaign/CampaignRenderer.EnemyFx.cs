using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using MphRead.Sound;
using MphRecomp.Campaign;
using MphRecomp.Campaign.Retro;
using MphRecomp.Import.Effects;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// Imported Retro enemies' clip effects and sounds (owner 2026-11-28, Splinter on the Odin: "it also made no sounds"): the
// events the enemy import writes into enemies/<Name>/body/fx/fx.cfg (Echoes' inline ANCS event sets: the footstep dust on
// its ankles and legs, the cocoon and landing puffs; the walk, cry, land and death sounds), played as the clip each enemy's
// body draws crosses their times. The drone's machinery does the rest (CampaignRenderer.DroneFx.cs): the effects are its
// DroneFxLive systems, stepped in TickDroneFx and drawn in DrawDroneFx, carried with the enemy's smooth frames; the sounds
// go through PlayDroneSound from where the enemy stands. Drawing and sound only: the logic is Core's (EchoesSplinter).
internal sealed partial class CampaignRenderer
{
    sealed class EnemyFxSeat
    {
        public string Clip = "";
        public float Time;
        public readonly SoundSource Sound = new();
        public readonly List<DroneFxLive> Riding = new(); // its effects that follow a bone
    }

    readonly Dictionary<EchoesSplinter, EnemyFxSeat> _enemyFx = new();

    // TickRetroEnemies, after the enemy's clip clock stepped (before TickDroneFx steps the systems)
    void TickEnemyFx(EchoesSplinter s, CampaignRetroBody b)
    {
        if (b.Fx is not (RetroParticles lib, BodyFx.Config cfg) || b.EnemyClock(s) is not (string clip, float t, float dur)) return;
        if (_fxTexListed.Add(b) && Directory.Exists(b.FxDir))
        {
            foreach (string png in Directory.GetFiles(b.FxDir, "*.png"))
            {
                if (!UInt32.TryParse(Path.GetFileNameWithoutExtension(png), System.Globalization.NumberStyles.HexNumber, null, out uint id)) continue;
                _fxTexFile.TryAdd(id, png);
                _fxTexRepeat.Add(id); // sampled repeating, as Retro loads every particle texture (as the turret's: TurretFx)
            }
        }
        if (!_enemyFx.TryGetValue(s, out EnemyFxSeat? seat)) _enemyFx[s] = seat = new EnemyFxSeat { Clip = "", Time = 0 };
        seat.Sound.Update(s.Position, DroneSfxRange);
        // the span of clip time this step covered: a new clip from its start, a loop's wrap in two pieces
        bool fresh = clip != seat.Clip;
        bool wrapped = !fresh && t < seat.Time;
        float from = seat.Time;
        seat.Clip = clip;
        seat.Time = t;
        bool Crossed(float at) => fresh ? at <= t
            : wrapped ? at > from && at <= dur || at <= t
            : at > from && at <= t;
        Matrix4? model = null;
        bool posed = false;
        (BodyFx.Event[] events, BodyFx.Sound[] sounds) = EnemyFxOfClip(cfg, clip);
        foreach (BodyFx.Event e in events)
        {
            if (!Crossed(e.Time) || lib.Get(e.Part) == null) continue;
            int bone = b.Body.Bone(e.Bone);
            if (bone < 0) continue;
            if (!posed)
            {
                model = b.PoseEnemy(s);
                posed = true;
            }
            if (model is not Matrix4 m) break;
            float scale = e.Scale > 0 ? e.Scale : 1;
            var fx = new DroneFxLive
            {
                Sys = new RetroParticleSystem(lib, e.Part, BoneFrame(b, bone, m, scale), follow: e.Mode == 2, seed: Environment.TickCount ^ bone ^ s.Id),
                Body = b, Bone = bone, Mode = e.Mode, EmitLeft = Math.Max(1, e.Frames), Scale = scale, Carry = s,
            };
            _fxLive.Add(fx);
            if (e.Mode != 0) seat.Riding.Add(fx);
        }
        if (_sfx != null)
        {
            foreach (BodyFx.Sound sd in sounds)
            {
                if (Crossed(sd.Time)) PlayDroneSound(b.FxSounds, sd.Id, seat.Sound);
            }
        }
        // the ones on a bone move with it
        seat.Riding.RemoveAll(fx => !_fxLive.Contains(fx));
        if (seat.Riding.Count > 0)
        {
            if (!posed) model = b.PoseEnemy(s);
            if (model is Matrix4 m)
            {
                foreach (DroneFxLive fx in seat.Riding) fx.Sys.Transform = BoneFrame(b, fx.Bone, m, fx.Scale);
            }
        }
    }

    // a body's clip events and sounds for one clip, in their order (TickEnemyFx ran down all of them, 194 for the
    // Splinter, for each enemy each step: the Splinter's effects cost, 2026-11-28)
    readonly Dictionary<BodyFx.Config, Dictionary<string, (BodyFx.Event[], BodyFx.Sound[])>> _enemyFxByClip = new(ReferenceEqualityComparer.Instance);

    (BodyFx.Event[] Events, BodyFx.Sound[] Sounds) EnemyFxOfClip(BodyFx.Config cfg, string clip)
    {
        if (!_enemyFxByClip.TryGetValue(cfg, out Dictionary<string, (BodyFx.Event[], BodyFx.Sound[])>? byClip))
            _enemyFxByClip[cfg] = byClip = new Dictionary<string, (BodyFx.Event[], BodyFx.Sound[])>(StringComparer.Ordinal);
        if (!byClip.TryGetValue(clip, out (BodyFx.Event[], BodyFx.Sound[]) of))
            byClip[clip] = of = (cfg.Events.Where(e => e.Clip == clip).ToArray(), cfg.Sounds.Where(s => s.Clip == clip).ToArray());
        return of;
    }

    // TickRetroEnemies: a gone enemy's effects (those riding it go with it, the rest finish where they are)
    void ForgetEnemyFx(EchoesSplinter s)
    {
        if (!_enemyFx.Remove(s, out EnemyFxSeat? seat)) return;
        foreach (DroneFxLive fx in seat.Riding)
        {
            if (fx.Mode == 2) _fxLive.Remove(fx);
            else fx.Sys.Emitting = false;
        }
    }
}
