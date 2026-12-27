using System;
using System.Diagnostics;
using System.IO;
using MphRecomp.Campaign;
using MphRecomp.Campaign.Retro;
using MphRecomp.Render;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// An imported Retro enemy's body (docs/ENEMY_IMPORT.md E1; enemies/<Name>/body, the "enemies" import kind): one clip clock
// per enemy, stepped after each sim step on the clip its Core logic picked (EchoesSplinter.Clip), drawn with the native
// bodies (CampaignRenderer's MatchRetroEnemies.cs)
internal sealed partial class CampaignRetroBody
{
    public static CampaignRetroBody? TryLoadEnemy(string enemiesRoot, string name)
    {
        string dir = Path.Combine(enemiesRoot, name, MphRecomp.Import.Enemies.EnemyImportKind.BodyDir);
        if (!NativeBody.Exists(dir) || !MphRecomp.Import.ImportedContent.Usable(enemiesRoot, name)) return null;
        string stamp = RetroBodyKeep.Stamp(dir); // the last match's, if its folder is unchanged (RetroBodyKeep.cs, owner 12-19)
        if (RetroBodyKeep.Take(dir, stamp) is CampaignRetroBody kept) return kept;
        long t0 = Stopwatch.GetTimestamp();
        try
        {
            NativeBody body = NativeBody.Load(dir);
            if (BodyClips.For(body) is not BodyClips clips)
            {
                Log.Warn(Tag, $"enemy {name}: no clip map for its clips");
                return null;
            }
            var b = new CampaignRetroBody("enemy:" + name, dir, body, clips) { KeepStamp = stamp };
            _ = b.Fx; // its effects and sounds read here on the loader's worker, not on the first frame it plays them
            Log.Info(Tag, $"enemy {name}: {body.Data.BoneCount} bones, {body.Data.Anims.Count} clips, effects; loaded in {Stopwatch.GetElapsedTime(t0).TotalMilliseconds:0} ms");
            return b;
        }
        catch (Exception ex)
        {
            Log.Error(Tag, $"enemy {name}: load failed: {ex.Message}");
            return null;
        }
    }

    public void TickEnemy(EchoesSplinter e)
    {
        AnimatorOf(e).Step(new BodyClips.Choice(e.Clip + "#" + e.ClipSerial, e.Clip, e.ClipLoop), Dt);
    }

    public void DrawEnemy(EchoesSplinter e, Matrix4 view, Matrix4 proj, SuitPass pass, bool flash)
    {
        if (!_anims.ContainsKey(e)) return;
        Draw(AnimatorOf(e), null, EchoesSplinter.ModelMatrix(Body, e.Position, e.Yaw), view, proj, pass, 1f, flash);
    }

    // a gone enemy's clock
    public void ForgetEnemy(object e) => _anims.Remove(e);

    // its fx/ holds Echoes PARTs (the enemies import is Echoes-only so far and names its items MP2<Name>): read as Echoes'
    // (Prime 1's reader stops at their INDM, and the effects were dropped)
    bool FxEchoes => Id.StartsWith("enemy:MP2", StringComparison.Ordinal);

    // the clip this enemy's body plays now, its time and length (its clip events: CampaignRenderer.EnemyFx.cs), or null
    public (string Clip, float Time, float Duration)? EnemyClock(EchoesSplinter e)
        => _anims.TryGetValue(e, out NativeBodyAnimator? a) && a.Playing.Length > 0 ? (a.Playing, a.Time, ClipSeconds(a.Playing)) : null;

    // this enemy posed as it draws: its model -> world matrix (Body.World then holds its bones until the next pose), or null
    public Matrix4? PoseEnemy(EchoesSplinter e)
        => _anims.TryGetValue(e, out NativeBodyAnimator? a) && a.Pose(null) ? EchoesSplinter.ModelMatrix(Body, e.Position, e.Yaw) : null;
}
