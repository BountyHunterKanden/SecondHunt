using System;
using System.IO;
using System.Threading.Tasks;
using MphRead;
using MphRecomp.Frontend;
using OpenTK.Mathematics;
using HunterColours = MphRecomp.Multiplayer.HunterColours;
using LookAlikes = MphRecomp.Multiplayer.LookAlikes;
using MatchPlayer = MphRecomp.Multiplayer.MatchPlayer;
using SuitColours = MphRecomp.Multiplayer.SuitColours;
using BeyondSyluxColours = MphRecomp.Multiplayer.BeyondSyluxColours;

namespace MphRecomp.App;

// The character + skin picker's pictures (Core Frontend/CharacterPictures.cs, D9): one skin at a time, as the pages ask
// for them -- hd/<skin> loaded on a worker on its hunter's DS rig (CampaignSuit.TryLoad; the rig model looked up here on
// the GL thread), its GL objects warmed a few ms a frame, then posed with the menus' HD Samus clip and frame (MenuSamus:
// its camera's field of view, face hidden and visor pane opaque per suit) and drawn twice into a 4x multisampled
// framebuffer on a clear background: the whole body, and a close-up of the head (the mockup's framings, in the rig's own
// space: it faces -Z, feet on y = 0). Read back, written as PNGs on a worker, its GL objects freed. FrontendRenderer steps
// it on the GL thread, like ImportItemRender. A stand-in skin (no import: the trooper look-alikes, the low-poly Dark
// Samus) is drawn from its DS model on the CPU instead (StandinPictures: loaded here, drawn on a worker). A lobby colour's
// picture (CharacterPictures.ForColour, the colour picker) is the same pose in that seat colour: an HD body with the
// match's seat tints (as MatchSkins), a DS body (stand-in or vanilla hunter) in its recolour.
internal sealed class CharacterPictureRender
{
    const string Tag = "MPHFrontend";
    const int Samples = 4;
    CharacterPictureJob? _job;
    MenuSamus? _recipe;
    Task<CampaignSuit?>? _load;
    Task<(byte[] Full, byte[] Head)>? _standin;
    CampaignSuit? _model;
    // Limoki's low-poly Trooper (job.StandinTrooper): her body loaded on a worker with its idle pose's box, then drawn here
    Task<(CampaignRetroBody?, (Vector3 Min, Vector3 Max)?)>? _trooperLoad;
    CampaignRetroBody? _trooper;
    (Vector3 Min, Vector3 Max) _trooperBox;
    readonly System.Diagnostics.Stopwatch _clock = new();

    // GL thread, every frame the menus are up
    public void Step(int screenW, int screenH)
    {
        try
        {
            if (_job == null)
            {
                if (!CharacterPictures.TryTake(out CharacterPictureJob job)) return;
                _job = job;
                _clock.Restart();
                if (job.StandinTrooper != LookAlikes.Look.None)
                {
                    LookAlikes.Look look = job.StandinTrooper;
                    _trooperLoad = Task.Run(() => LoadTrooper(look));
                    return;
                }
                if (job.BodyDir != null)
                {
                    _trooperLoad = Task.Run(() => LoadTrophy(job));
                    return;
                }
                if (job.DsModel != null)
                {
                    Model? cm = ColourModel(job, out int rc);
                    if (cm == null)
                    {
                        Log.Info(Tag, $"character picture: {job.Key}: no recolour {job.Copy} on {job.DsModel}");
                        End(false);
                        return;
                    }
                    _standin = Task.Run(() => StandinPictures.DrawColour(cm, job.Rig, job.Float, rc));
                    return;
                }
                if (job.Standin)
                {
                    Model? ds = StandinPictures.Load(job.Skin);
                    if (ds == null)
                    {
                        Log.Info(Tag, $"character picture: {job.Skin}: no stand-in model");
                        End(false);
                        return;
                    }
                    _standin = Task.Run(() => StandinPictures.Draw(ds, job.Skin));
                    return;
                }
                Model rig = CampaignSuit.HunterModel(job.Rig); // (GL thread only)
                _load = Task.Run(() => CampaignSuit.TryLoad(job.HdRoot, job.Skin, rig, asBuilt: false));
                return;
            }
            if (_trooperLoad != null || _trooper != null)
            {
                StepTrooper(screenW, screenH);
                return;
            }
            if (_standin != null)
            {
                if (!_standin.IsCompleted) return;
                (byte[] sFull, byte[] sHead) = _standin.Result; // (a failed draw throws here: the rim stays)
                _standin = null;
                CharacterPictureJob drawn = _job;
                Log.Info(Tag, $"character picture: {drawn.Key} (DS model) drawn in {_clock.ElapsedMilliseconds} ms");
                _job = null;
                Task.Run(() => CharacterPictures.Finished(drawn, Write(drawn, sFull, sHead)));
                return;
            }
            if (_load != null)
            {
                if (!_load.IsCompleted) return;
                _model = _load.Result;
                _load = null;
                if (_model == null || !_model.HasBody)
                {
                    Log.Info(Tag, $"character picture: {_job.Key}: nothing to draw");
                    _model?.DeleteGl();
                    _model = null;
                    End(false);
                    return;
                }
            }
            if (_model == null || !_model.Warm(4)) return;
            CharacterPictureJob done = _job;
            _recipe ??= MenuSamus.Load();
            string[] hide = _recipe.HideFor(done.Skin), opaque = _recipe.OpaqueFor(done.Skin);
            if (done.Copy > 0 && done.Seat != null) ColourTints(_model, done.Seat, done.Skin, CharacterPictures.VariantOf(done.Copy));
            (Vector3 eye, Vector3 target) = HeadCamera(done, _model, _recipe);
            byte[]? full = Render(_model, _recipe, new Vector3(-1.6f, 0.86f, -5.4f), new Vector3(0, 0.84f, 0),
                CharacterPictures.FullW, CharacterPictures.FullH, hide, opaque);
            byte[]? head = full == null ? null : Render(_model, _recipe, eye, target, CharacterPictures.HeadW, CharacterPictures.HeadH, hide, opaque);
            _model.DeleteGl();
            _model = null;
            GLES30.GlViewport(0, 0, screenW, screenH);
            if (full == null || head == null)
            {
                End(false);
                return;
            }
            // a dark skin (Echoes' Dark Samus) lifted, each picture on its own
            float liftFull = CharacterPictures.Lift(full), liftHead = CharacterPictures.Lift(head);
            if (liftFull < 1 || liftHead < 1) Log.Info(Tag, $"character picture: {done.Key} lifted (gamma {liftFull:0.00} / {liftHead:0.00})");
            Log.Info(Tag, $"character picture: {done.Key} drawn in {_clock.ElapsedMilliseconds} ms");
            _job = null;
            Task.Run(() => CharacterPictures.Finished(done, Write(done, full, head)));
        }
        catch (Exception ex)
        {
            Log.Error(Tag, "character picture failed (the icon's rim stays): " + ex);
            _model?.DeleteGl();
            _model = null;
            _trooper?.DeleteGl();
            _trooper = null;
            End(false);
        }
    }

    void End(bool ok)
    {
        if (_job != null) CharacterPictures.Finished(_job, ok);
        _job = null;
        _load = null;
        _standin = null;
        _trooperLoad = null;
    }

    // a worker: her body in a look's paint (Plasma: her own red) and its idle pose's box; null body = nothing to draw
    static (CampaignRetroBody?, (Vector3 Min, Vector3 Max)?) LoadTrooper(LookAlikes.Look look)
    {
        string? dir = MphRecomp.Multiplayer.TrooperStandin.Folder(AppPlatform.CacheDir);
        if (dir == null)
        {
            Log.Warn(Tag, "character picture: trooper stand-in missing: " + MphRecomp.Multiplayer.TrooperStandin.LastMessage);
            return (null, null);
        }
        CampaignRetroBody? body = CampaignRetroBody.TryLoadShipped(dir, "picture:" + look,
            look == LookAlikes.Look.PlasmaTrooper ? null : (name, px) => MphRecomp.Multiplayer.TrooperStandin.Repaint(look, name, px));
        return body == null ? (null, null) : (body, body.StillBox());
    }


    // a worker: an HD hunter in his trophy's pose (owner 2026-12-25; HdTrophyPose), else his own body in the pose a match
    // stands him in (HdTrophyBody, through BodyClips.For)
    static (CampaignRetroBody?, (Vector3 Min, Vector3 Max)?) LoadTrophy(CharacterPictureJob job)
    {
        if (job.Trooper)
        {
            // a Pirate Trooper: its own body in its ready stance, as the Veteran Trooper mod's picture (LoadCharacter)
            CampaignRetroBody? pirate = CampaignRetroBody.TryLoadShipped(job.BodyDir!, "picture:" + job.Key, null);
            return pirate == null ? (null, null) : (pirate, pirate.StillBox());
        }
        CampaignRetroBody? body = CampaignRetroBody.TryLoadTrophyPose(job.BodyDir!, "picture:" + job.Key, job.Skin)
            ?? CampaignRetroBody.TryLoadShipped(job.BodyDir!, "picture:" + job.Key, null);
        return body == null ? (null, null) : (body, body.StillBox());
    }

    // GL thread: her pictures, framed as the stand-ins' (StandinPictures.Render: the whole height from the HD pictures'
    // side, the head close-up on her head joint), in the seat colour's tint for a copy (as MatchSkins tints a copy's body)
    void StepTrooper(int screenW, int screenH)
    {
        CharacterPictureJob job = _job!;
        if (_trooperLoad != null)
        {
            if (!_trooperLoad.IsCompleted) return;
            (CampaignRetroBody? loaded, (Vector3 Min, Vector3 Max)? box) = _trooperLoad.Result;
            _trooperLoad = null;
            if (loaded == null || box == null)
            {
                Log.Info(Tag, $"character picture: {job.Key}: no trooper stand-in to draw");
                End(false);
                return;
            }
            (_trooper, _trooperBox) = (loaded, box.Value);
        }
        CampaignRetroBody body = _trooper!;
        if (body.Failed)
        {
            _trooper = null;
            End(false);
            return;
        }
        if (!body.Warm(4)) return;
        bool brawl = job.BodyDir != null && !job.Trooper;
        if (job.Copy > 0)
        {
            LookAlikes.Variant v = CharacterPictures.VariantOf(job.Copy);
            body.SeatTint = LookAlikes.BodyTint(false, v) is { } t ? new Vector4(t.R, t.G, t.B, t.W) : Vector4.Zero;
            var l = LookAlikes.BodyLight(false, v);
            body.SeatTint2 = new Vector4(l.R, l.G, l.B, -1);
            if (brawl) (body.SeatTint, body.SeatTint2) = CampaignRenderer.BrawlTint(job.Skin, v);
        }
        string chestBone = "chest", headBone = "head";
        float rise = TrooperHeadRise;
        if (brawl) (chestBone, headBone, rise) = (MphRecomp.Campaign.HdTrophyBody.B + "Spine1", MphRecomp.Campaign.HdTrophyBody.B + "Head1", 0);
        if (job.Trooper) (chestBone, headBone, rise) = ("Spine_2", "Head_1", 0);
        _recipe ??= MenuSamus.Load();
        float fovY = _recipe.FovY, tan = MathF.Tan(fovY * MathF.PI / 360f);
        (Vector3 min, Vector3 max) = _trooperBox;
        // the full body from the HD pictures' side (in front, a little to its right: -1.6, 0.02, -5.4 for a body facing -Z;
        // her model faces +Z, checked on the PC by a turn round her: the chest bone points aside in her ready stance)
        Vector3 mid = (min + max) / 2, facing = Vector3.UnitZ, side = Vector3.Cross(Vector3.UnitY, facing);
        float aspect = CharacterPictures.FullW / (float)CharacterPictures.FullH;
        Vector3 dir = (facing * 5.4f + side * 1.6f + Vector3.UnitY * 0.02f).Normalized();
        Vector3 right = Vector3.Cross(-dir, Vector3.UnitY).Normalized(), up = Vector3.Cross(right, -dir);
        Vector3 target = mid;
        float half = MathF.Max(max.Y - min.Y, MathF.Max(max.X - min.X, max.Z - min.Z) / aspect) / 2 * TrooperFill;
        if (body.StillSpan(right, up) is (float r0, float r1, float u0, float u1))
        {
            // her whole height; her blade, held out to the side, may run off the edge (all of it would leave her small):
            // her chest as near the middle as the frame allows, no empty strip on either side
            half = MathF.Max((u1 - u0) / 2, (r1 - r0) / 2 / aspect * (brawl ? 1 : TrooperBlade)) * TrooperFill; // (an HD hunter whole: his gun arm is his look)
            float w = half * aspect, chest = body.StillJoint(chestBone) is { } c ? Vector3.Dot(c, right) : (r0 + r1) / 2;
            float rc = w * 2 >= r1 - r0 ? (r0 + r1) / 2 : Math.Clamp(chest, r0 + w, r1 - w);
            target = right * rc + up * ((u0 + u1) / 2) + dir * Vector3.Dot(mid, dir);
        }
        byte[]? full = RenderWith((v, p) => body.DrawStill(v, p), target + dir * (half / tan), target, fovY, CharacterPictures.FullW, CharacterPictures.FullH);
        byte[]? head = null, bust = null;
        (Vector3, Vector3)? headBox = body.StillBoneBox(headBone);
        if (full != null && headBox is (Vector3 hMin, Vector3 hMax))
        {
            // the head bone carries her face plate and the top of her shoulders: its upper part, her crest in frame
            Vector3 hSize = hMax - hMin, center = (hMin + hMax) / 2 + Vector3.UnitY * hSize.Y * rise;
            float radius = MathF.Max(hSize.X, MathF.Max(hSize.Y, hSize.Z)) / 2 * TrooperHead;
            (Vector3 eye, Vector3 headAt) = CharacterPictures.HeadCamera(center, facing, radius, fovY);
            Log.Info(Tag, $"character picture: {job.Key}: box {min} .. {max}, head {hMin} .. {hMax}, radius {radius:0.###}, full half {half:0.###}");
            head = RenderWith((v, p) => body.DrawStill(v, p), eye, headAt, fovY, CharacterPictures.HeadW, CharacterPictures.HeadH);
        }
        // an HD hunter's close-up from the full picture's side, round the middle his bust is framed on: a trophy turns its head,
        // so the head bone's own box sat it at the edge (Noxus) or looked down on it (Spire)
        if (brawl && full != null && body.StillJoint(headBone) is Vector3 look)
        {
            (float across, float below, float half2) = MphRecomp.Campaign.HdTrophyPose.Close(job.Skin);
            byte[]? CloseUp(float turn)
            {
                float a = -turn * MathF.PI / 180;
                var from = new Vector3(dir.X * MathF.Cos(a) + dir.Z * MathF.Sin(a), dir.Y, dir.Z * MathF.Cos(a) - dir.X * MathF.Sin(a));
                Vector3 at = look + Vector3.Cross(-from, Vector3.UnitY).Normalized() * across - up * below;
                return RenderWith((v, p) => body.DrawStill(v, p), at + from * (half2 * CharacterPictures.HeadH / CharacterPictures.HeadW / tan), at, fovY,
                    CharacterPictures.HeadW, CharacterPictures.HeadH);
            }
            head = CloseUp(MphRecomp.Campaign.HdTrophyPose.CloseTurn(job.Skin));
        }
        if (job.Bust != null && body.StillJoint(headBone) is Vector3 face)
        {
            // head and chest, by eye per hunter (each head's size and place differ), from the full picture's side
            (float across, float below, float bustHalf) = MphRecomp.Campaign.HdTrophyPose.Bust(job.Skin);
            Vector3 at = face + right * across - up * below;
            bust = RenderWith((v, p) => body.DrawStill(v, p), at + dir * (bustHalf / tan), at, fovY, CharacterPictures.BustW, CharacterPictures.BustH);
            if (bust != null) CharacterPictures.Lift(bust);
        }
        body.DeleteGl();
        _trooper = null;
        GLES30.GlViewport(0, 0, screenW, screenH);
        if (full == null || head == null || (job.Bust != null && bust == null))
        {
            End(false);
            return;
        }
        CharacterPictures.Lift(full);
        CharacterPictures.Lift(head);
        Log.Info(Tag, $"character picture: {job.Key} (trooper stand-in) drawn in {_clock.ElapsedMilliseconds} ms");
        _job = null;
        Task.Run(() => CharacterPictures.Finished(job, Write(job, full, head, bust)));
    }

    // her framing, by eye on the PC against the HD troopers' pictures
    const float TrooperFill = 1.08f; // the full picture: her height and a little room
    const float TrooperBlade = 0.7f; // the share of her width (blade out) the full picture keeps in when that's wider than her height
    const float TrooperHead = 1.25f; // the head close-up's radius over her head bone's own half size
    const float TrooperHeadRise = 0.2f; // the close-up's middle above her head bone's, a share of its height (its crest)

    // a colour job's DS body: a private copy of the model with that colour's recolour built on (LookAlikes' set for a
    // stand-in's look, HunterColours' 5th-8th for a vanilla hunter; MPH's own 1st-4th are its recolours 0-3), or null
    static Model? ColourModel(CharacterPictureJob job, out int recolor)
    {
        recolor = -1;
        if (job.Float && !MphRecomp.Multiplayer.DarkSamusStandin.Available) return null;
        LookAlikes.Variant v = CharacterPictures.VariantOf(job.Copy);
        if (job.DsLook != LookAlikes.Look.None) LookAlikes.Register(new[] { (job.DsLook, v) });
        else HunterColours.Install();
        Model m = Read.GetModelInstance(job.DsModel!, false, MetaDir.Models, noCache: true).Model;
        recolor = job.DsLook != LookAlikes.Look.None ? LookAlikes.RecolorFor(job.DsLook, v, job.DsModel!)
            : job.Copy < HunterColours.Copies ? job.Copy : HunterColours.RecolorFor(job.DsModel!, job.Copy - HunterColours.Copies);
        return recolor >= 0 && recolor < m.Recolors.Count ? m : null;
    }

    // an HD body's seat colour, as a match draws it (MatchSkins' SeatTint / SeatTint2 / SuitTint, mirrored): a Trooper or
    // Dark Samus body's tint and lights colour, Prime 4 Sylux's own copy colours, a Samus suit's SuitColours
    static void ColourTints(CampaignSuit s, MatchPlayer seat, string skin, LookAlikes.Variant v)
    {
        LookAlikes.Look kind = LookAlikes.For(seat);
        Vector4 tint, tint2;
        if (kind == LookAlikes.Look.None)
        {
            bool sylux = BeyondSyluxColours.Is(skin);
            tint = sylux && BeyondSyluxColours.Tint(v) is { } st ? new Vector4(st.R, st.G, st.B, st.W) : Vector4.Zero;
            var sl = sylux ? BeyondSyluxColours.Light(v) : (0f, 0f, 0f);
            tint2 = new Vector4(sl.Item1, sl.Item2, sl.Item3, sylux ? BeyondSyluxColours.LightHue(v) : 0);
        }
        else
        {
            tint = LookAlikes.BodyTint(kind == LookAlikes.Look.DarkSamus, v) is { } t ? new Vector4(t.R, t.G, t.B, t.W) : Vector4.Zero;
            var l = LookAlikes.BodyLight(kind == LookAlikes.Look.DarkSamus, v);
            tint2 = new Vector4(l.R, l.G, l.B, kind == LookAlikes.Look.DarkSamus ? 0 : -1);
        }
        if (kind == LookAlikes.Look.None && seat.Hunter == Hunter.Samus && SuitColours.IsSuit(skin) && SuitColours.For(skin, v) is { } c)
        {
            (tint, tint2) = (new Vector4(c.Tint.R, c.Tint.G, c.Tint.B, c.Tint.W), new Vector4(c.Second.R, c.Second.G, c.Second.B, 0));
            s.SeatTint3 = new Vector4(c.Lights.R, c.Lights.G, c.Lights.B, c.Lights.ChestRef);
            s.SeatHue = new Vector4(c.Hue.Main, c.Hue.Second, c.Hue.Third, c.Hue.Lights);
            s.SeatRef = new Vector4(c.Ref.Main, c.Ref.Second, c.Ref.Grey, c.Ref.Greys);
            s.SeatChest = new Vector4(c.Chest.R, c.Chest.G, c.Chest.B, c.Chest.Hue);
        }
        (s.SeatTint, s.SeatTint2) = (tint, tint2);
    }

    // the head close-up's camera (v2): on the posed head's own middle, facing and size (CharacterPictures.HeadCamera, from
    // the skin's .joints.txt); a skin without head landmarks keeps the mockup's framings: Samus's rig (her suits, Echoes'
    // Dark Samus) from her left, a little above; Corruption's Dark Samus from the front; the troopers on Weavel's rig
    static (Vector3 Eye, Vector3 Target) HeadCamera(CharacterPictureJob job, CampaignSuit model, MenuSamus recipe)
    {
        if (CharacterPictures.HeadLandmarks(Path.Combine(job.HdRoot, job.Skin)) is { } marks
            && model.StillHead(recipe.Clip, recipe.Frame, marks) is { } head && head.Radius > 0)
        {
            return CharacterPictures.HeadCamera(head.Center, head.Facing, head.Radius, recipe.FovY);
        }
        Log.Info(Tag, $"character picture: {job.Skin}: no head landmarks, the mockup's framing");
        if (job.Rig == Hunter.Weavel) return (new Vector3(-0.3f, 1.52f, -1.9f), new Vector3(0.02f, 1.46f, 0));
        if (job.Skin.Equals("MP3DarkSamus", StringComparison.OrdinalIgnoreCase)) return (new Vector3(0, 1.5f, -2.2f), new Vector3(0, 1.45f, 0));
        return (new Vector3(-0.45f, 1.45f, -1.35f), new Vector3(0, 1.42f, 0));
    }

    static byte[]? Render(CampaignSuit model, MenuSamus recipe, Vector3 eye, Vector3 target, int w, int h, string[] hide, string[] opaque)
        => RenderWith((view, proj) => model.DrawStill(recipe.Clip, recipe.Frame, view, proj, hide, opaque), eye, target, recipe.FovY, w, h);

    // draw(view, proj) into a multisampled w x h picture on a clear background, read back top row first; null: it failed
    static byte[]? RenderWith(Func<Matrix4, Matrix4, bool> draw, Vector3 eye, Vector3 target, float fovY, int w, int h)
    {
        var ids = new int[2];
        GLES30.GlGenFramebuffers(2, ids, 0);
        int msFbo = ids[0], outFbo = ids[1];
        var rbs = new int[3];
        GLES30.GlGenRenderbuffers(3, rbs, 0);
        try
        {
            GLES30.GlBindFramebuffer(GLES30.GlFramebuffer, msFbo);
            GLES30.GlBindRenderbuffer(GLES30.GlRenderbuffer, rbs[0]);
            GLES30.GlRenderbufferStorageMultisample(GLES30.GlRenderbuffer, Samples, GLES30.GlRgba8, w, h);
            GLES30.GlFramebufferRenderbuffer(GLES30.GlFramebuffer, GLES30.GlColorAttachment0, GLES30.GlRenderbuffer, rbs[0]);
            GLES30.GlBindRenderbuffer(GLES30.GlRenderbuffer, rbs[1]);
            GLES30.GlRenderbufferStorageMultisample(GLES30.GlRenderbuffer, Samples, GLES30.GlDepthComponent24, w, h);
            GLES30.GlFramebufferRenderbuffer(GLES30.GlFramebuffer, GLES30.GlDepthAttachment, GLES30.GlRenderbuffer, rbs[1]);
            if (GLES30.GlCheckFramebufferStatus(GLES30.GlFramebuffer) != GLES30.GlFramebufferComplete)
            {
                Log.Warn(Tag, "character picture: framebuffer incomplete");
                return null;
            }
            GLES30.GlViewport(0, 0, w, h);
            GLES30.GlClearColor(0, 0, 0, 0);
            GLES30.GlDepthMask(true);
            GLES30.GlClear(GLES30.GlColorBufferBit | GLES30.GlDepthBufferBit);
            GLES30.GlEnable(GLES30.GlDepthTest);
            Matrix4 view = Matrix4.LookAt(eye, target, Vector3.UnitY);
            Matrix4 proj = Matrix4.CreatePerspectiveFieldOfView(fovY * MathF.PI / 180f, w / (float)h, 0.05f, 100f);
            bool drawn = draw(view, proj);
            GLES30.GlDisable(GLES30.GlDepthTest);
            GLES30.GlDisable(GLES30.GlBlend);
            GLES30.GlDepthMask(true);
            if (!drawn) return null;

            // resolve the samples, then read the picture back
            GLES30.GlBindFramebuffer(GLES30.GlFramebuffer, outFbo);
            GLES30.GlBindRenderbuffer(GLES30.GlRenderbuffer, rbs[2]);
            GLES30.GlRenderbufferStorage(GLES30.GlRenderbuffer, GLES30.GlRgba8, w, h);
            GLES30.GlFramebufferRenderbuffer(GLES30.GlFramebuffer, GLES30.GlColorAttachment0, GLES30.GlRenderbuffer, rbs[2]);
            GLES30.GlBindFramebuffer(GLES30.GlReadFramebuffer, msFbo);
            GLES30.GlBindFramebuffer(GLES30.GlDrawFramebuffer, outFbo);
            GLES30.GlBlitFramebuffer(0, 0, w, h, 0, 0, w, h, GLES30.GlColorBufferBit, GLES30.GlNearest);
            GLES30.GlBindFramebuffer(GLES30.GlFramebuffer, outFbo);
            byte[] raw = new byte[w * h * 4];
            GLES30.GlReadPixels(0, 0, w, h, GLES30.GlRgba, GLES30.GlUnsignedByte, raw);
            // GL's rows run bottom up; the body's own pixels opaque (its blended sheets leave their alpha low), the rest clear
            byte[] px = new byte[raw.Length];
            int row = w * 4;
            for (int y = 0; y < h; y++) Buffer.BlockCopy(raw, (h - 1 - y) * row, px, y * row, row);
            for (int i = 0; i < px.Length; i += 4)
            {
                if (px[i + 3] == 0 && (px[i] | px[i + 1] | px[i + 2]) == 0) continue;
                px[i + 3] = (byte)Math.Max(px[i + 3], (int)Math.Max(px[i], Math.Max(px[i + 1], px[i + 2])));
            }
            return px;
        }
        finally
        {
            GLES30.GlBindFramebuffer(GLES30.GlFramebuffer, 0);
            GLES30.GlDeleteRenderbuffers(3, rbs, 0);
            GLES30.GlDeleteFramebuffers(2, ids, 0);
        }
    }

    // both pictures, then the skin's older pictures (another stamp or look) deleted
    static bool Write(CharacterPictureJob job, byte[] full, byte[] head, byte[]? bust = null)
    {
        try
        {
            string dir = Path.GetDirectoryName(job.Full)!;
            Directory.CreateDirectory(dir);
            foreach ((string? path, byte[]? px, int w, int h) in new (string?, byte[]?, int, int)[]
            {
                (job.Full, full, CharacterPictures.FullW, CharacterPictures.FullH), (job.Head, head, CharacterPictures.HeadW, CharacterPictures.HeadH),
                (job.Bust, bust, CharacterPictures.BustW, CharacterPictures.BustH)
            })
            {
                if (path == null || px == null) continue;
                string tmp = path + ".tmp";
                if (!AppPlatform.EncodePng(tmp, px, w, h)) throw new IOException("the PNG encoder failed");
                File.Move(tmp, path, overwrite: true);
            }
            foreach (string old in Directory.GetFiles(dir, job.Key + "_*.png"))
            {
                if (!string.Equals(old, job.Full, StringComparison.OrdinalIgnoreCase) && !string.Equals(old, job.Head, StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(old, job.Bust, StringComparison.OrdinalIgnoreCase))
                {
                    File.Delete(old);
                }
            }
            Log.Info(Tag, $"character picture: cached {job.Full}");
            return true;
        }
        catch (Exception ex)
        {
            Log.Warn(Tag, "character picture: cache write failed: " + ex.Message);
            return false;
        }
    }
}
