using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using MphRead;
using MphRead.Entities;
using MphRecomp.Anim;
using MphRecomp.Assets;
using MphRecomp.Arenas;
using MphRecomp.Campaign;
using MphRecomp.Render;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// A native Retro body in a match (docs/CHARACTERS_AND_SKINS.md D22: the Trooper on the Prime 1 pirate rig): the imported
// bodies/<skin>/ folder (Import/Bodies/BodyImporter; the owner's own disc, never bundled) posed by its own clips
// (NativeBody + one NativeBodyAnimator per seat, from MphRead's biped state), drawn where MphRead stands the player in
// place of its DS model and of the HD suit's body (MatchSkins). One per distinct skin, shared by every seat wearing it.
// The GL side is CampaignSuit's: each material on its own TEV program (GunPrograms.SuitFrag) where ArenaGxSpec can
// write one, else the interpreter (with uFade); the opaque parts' depth first; the suits' passes, unmorph fade and red
// damage flash; the trophy viewer's light. Made a step at a time (Warm) from vertices and pixels a worker readied.
internal sealed partial class CampaignRetroBody
{
    const string Tag = "MPHCampaign";
    const float Dt = 1f / 60f; // one MphRead step
    static readonly float[] s_scroll = new float[72]; // the scrolling texture matrices of the draw at hand (GL thread)

    public readonly string Id;
    public readonly NativeBody Body;
    public readonly BodyClips Clips;
    readonly string _dir;
    readonly Dictionary<object, NativeBodyAnimator> _anims = new();
    public bool Failed { get; private set; }

    sealed class Batch
    {
        public int Material, Start, Count, Pass; // pass: 0 opaque, 1 blended, 2 additive
        public int Spec = -1, Prog;
        public int SeatSpec = -1, SeatProg; // ... in its seat's team / copy colours (GunPrograms.SeatTintFrag); 0 = the interpreter
        // a Brawl body's own pixel-engine state (her layered hair: back faces culled, blended shells still writing
        // depth); the Retro bodies draw their opaque parts unculled, blended parts culled as their material says, without depth
        public int Cull;            // GX cull mode: 0 none, 1 front, 2 back, 3 all
        public bool BlendDepth;
        // a Retro body's blended layer laid over its own opaque skin (Echoes Dark Samus body3/body4 over body0/1: same
        // surface, but the export's corners aren't bit-exact, so a <= depth test dropped whole triangles of the black spotted
        // overlay some frames and the blue under it flashed through; owner 12-03): pulled forward as LayeredDraw's decals
        public bool Decal;
        public bool DepthFirst => Pass == 0 && P.AlphaTest[3] != 1;
        public GxMaterial Gx = null!;
        public GxShader.Params P = null!;
        public readonly int[] Tex = new int[8];
        public bool KeepColour;     // Overcharged Dark Samus's insides, bones, skull and hand eye: drawn as imported under a seat tint
        public bool Phazon;         // ... and her phazon: tinted, its sparkle kept
    }

    // Overcharged Dark Samus (owner 2026-11-05): under a seat tint only her blue skin and phazon take the colour, their red
    // veins and the phazon's sparkle kept (GxShader uTintWarm); her insides, bones, skull and hand eye stay as imported
    static readonly string[] OverchargedSkin = { "0aa4aed0", "76c58b0b" };
    static readonly string[] OverchargedPhazon = { "6294e431", "50c52d95" };
    bool _warm;
    readonly ArenaGxSpec.SeatLook _seatLook; // whose team and copy colours it takes: which programs its materials get for them
    bool _drone;                    // the Prime drone (Alpha): seat tints colour only its metal

    readonly List<Batch> _batches = new();
    float[]? _verts;
    readonly Dictionary<string, (int[] Px, int W, int H)> _pixels = new();
    readonly List<string> _texNames = new();
    readonly List<string> _specSrc = new();
    int[] _specProg = Array.Empty<int>();
    int _prog, _depthProg, _vao, _vbo, _cur, _step;
    bool _glReady, _fadeOk, _interpOnly, _seatOnly;
    Vector4 _tint;
    static readonly Vector4 DamageTint = new(1f, 0.28f, 0.22f, 1f);
    // the seat being drawn's team / duplicate tint (LookAlikes.BodyTint; w = 0 none), set by MatchSkins around each draw:
    // the body is shared by every seat wearing it
    public Vector4 SeatTint { get; set; }
    // ... and a same-look copy's lights colour (LookAlikes.BodyLight: GxShader uTint2 with w 9+k)
    public Vector4 SeatTint2 { get; set; }
    // the seat's double damage (CampaignSuit.DdTex / DdMtx: MphRead's DoubleDmgBindingId, 0 = off, DoubleDamageLook)
    public int DdTex { get; set; }
    // recomp: the seat's fitted ice while it's frozen (SuitIce.cs; set by MatchSkins around its body's draw, null = none)
    public IceLook? Ice { get; set; }
    public float[] DdMtx { get; } = new float[9];
    readonly UniformNames _u = new(); // (Gl/UniformNames.cs)
    readonly Dictionary<string, int> _texIds = new();
    readonly float[] _mvp16 = new float[16], _m16 = new float[16], _viewRot = new float[9], _pal = new float[32 * 16];

    static readonly float[] LightDir = Norm3(-50f, 50f, 90f);
    static readonly float[] LightCol = { 0.4f, 0.4f, 0.4f, 0, 0, 0, 0, 0, 0, 0, 0, 0 };
    static readonly float[] LightSpecCol = { 1f, 1f, 1f, 0, 0, 0, 0, 0, 0, 0, 0, 0 };
    static readonly float[] LightSpecK = { 64f, 0f, -63f, 1, 0, 0, 1, 0, 0, 1, 0, 0 };
    static float[] Norm3(float x, float y, float z)
    {
        float l = MathF.Sqrt(x * x + y * y + z * z);
        return new[] { x / l, y / l, z / l, 0, 0, 0, 0, 0, 0, 0, 0, 0 };
    }

    public static string DirOf(string bodiesRoot, string id) => Path.Combine(bodiesRoot, id);

    // (imported and up to date: ImportedContent; a public build uses no body pushed by hand)
    public static bool Imported(string? bodiesRoot, string id) =>
        bodiesRoot != null && NativeBody.Exists(DirOf(bodiesRoot, id)) && MphRecomp.Import.ImportedContent.Usable(bodiesRoot, id);

    // a worker thread: the body, its clip map, its batches and programs (CPU side) and every texture's pixels; null when
    // it isn't there or isn't a body this app knows the clips of
    // (keep: a match's load, kept for the next match; the menus' import pictures pass false)
    public static CampaignRetroBody? TryLoad(string bodiesRoot, string id, bool keep = true)
    {
        string dir = DirOf(bodiesRoot, id);
        if (!Imported(bodiesRoot, id)) return null;
        if (!keep) return Load(dir, id, null);
        // the last match's, if its folder is unchanged (RetroBodyKeep.cs: owner 12-19, START hitched with six HD seats)
        string stamp = RetroBodyKeep.Stamp(dir);
        if (RetroBodyKeep.Take(dir, stamp) is CampaignRetroBody kept) return kept;
        CampaignRetroBody? b = Load(dir, id, null);
        if (b != null) b.KeepStamp = stamp;
        return b;
    }

    // -------- kept across matches (RetroBodyKeep.cs) --------

    // set when the body may be kept for the next match: its pixels and vertices then stay after the GL upload
    public string? KeepStamp { get; private set; }
    public string KeepDir => _dir;
    public bool HasCpuCopy => _verts != null;
    public long KeptBytes
    {
        get
        {
            long n = (_verts?.Length ?? 0) * 4L;
            foreach ((int[] px, _, _) in _pixels.Values) n += px.Length * 4L;
            return n;
        }
    }

    // a worker, before the next match uses it: the last match's seat clocks and poses dropped, its GL objects made again
    // in the new context (the pixels and vertices are still here)
    public void ReuseInNewMatch()
    {
        _anims.Clear();
        _altPose = null;
        _still = null;
        SeatTint = SeatTint2 = Vector4.Zero;
        DdTex = 0;
        Ice = null;
        ResetGl();
    }

    // a body the app ships (Core TrooperStandin: Limoki's no-import Trooper, written to a cache folder), not an import;
    // repaint: each texture's pixels as loaded (its name, RGBA) -> what's drawn
    public static CampaignRetroBody? TryLoadShipped(string dir, string id, Func<string, int[], int[]>? repaint) =>
        NativeBody.Exists(dir) ? Load(dir, id, repaint, true) : null;

    // an HD Brawl hunter's trophy in its own pose, for his still pictures (Core HdTrophyPose); null: draw his body instead
    public static CampaignRetroBody? TryLoadTrophyPose(string dir, string id, string skin)
    {
        try
        {
            if (HdTrophyPose.Load(dir, skin) is not { } pose) return null;
            string file = Path.Combine(dir, "body.brres");
            List<GxMaterial> all = Mdl0Gx.Read(file);
            var mats = new List<GxMaterial>();
            foreach (string name in pose.Materials) mats.Add(Mdl0Gx.Find(file, all, name) ?? throw new InvalidDataException($"body.brres has no material {name}"));
            return new CampaignRetroBody(id, dir, pose.Body, pose.Clips, null, true, mats);
        }
        catch (Exception ex)
        {
            Log.Warn(Tag, $"body {id}: no trophy pose ({ex.Message}), his standing body instead");
            return null;
        }
    }

    static CampaignRetroBody? Load(string dir, string id, Func<string, int[], int[]>? repaint, bool shipped = false)
    {
        long t0 = Stopwatch.GetTimestamp();
        try
        {
            NativeBody body = NativeBody.Load(dir);
            BodyClips? clips = BodyClips.For(body);
            if (clips == null)
            {
                Log.Warn(Tag, $"body {id}: no clip map for its clips -- the HD suit or MphRead's own model instead");
                return null;
            }
            var b = new CampaignRetroBody(id, dir, body, clips, repaint, shipped);
            Log.Info(Tag, $"body {id}: {body.Data.BoneCount} bones, {body.Data.Materials.Length} materials, {body.Data.Anims.Count} clips, "
                + $"height {body.Height:0.00} (scale {body.Scale:0.000}), {b._texNames.Count} textures; loaded in {Stopwatch.GetElapsedTime(t0).TotalMilliseconds:0} ms");
            return b;
        }
        catch (Exception ex)
        {
            Log.Error(Tag, $"body {id}: load failed: {ex.Message}");
            return null;
        }
    }

    // GX colour register 1 as the game's code sets it when it draws this body (body.gx.json has only the material's own
    // registers): Prime 1's Power Trooper glow reads it, the trooper's yellow (as RetroTrophy.Reg1Colour bakes for the HD
    // suit). Only where the material leaves register 1 at 0; uReg[2] = GX register 1 (GxShader)
    static readonly Dictionary<string, float[]> _register1 = new(StringComparer.OrdinalIgnoreCase)
    {
        ["MP1PowerTrooper"] = new[] { 253 / 255f, 239 / 255f, 86 / 255f },
    };

    static void GameRegister1(string id, GxShader.Params p)
    {
        if (!_register1.TryGetValue(id, out float[]? rgb) || p.Reg[8] != 0 || p.Reg[9] != 0 || p.Reg[10] != 0) return;
        p.Reg[8] = rgb[0];
        p.Reg[9] = rgb[1];
        p.Reg[10] = rgb[2];
    }

    CampaignRetroBody(string id, string dir, NativeBody body, BodyClips clips, Func<string, int[], int[]>? repaint = null, bool shipped = false,
        List<GxMaterial>? materials = null)
    {
        Id = id;
        _seatLook = GunPrograms.SeatLookOf(id, shipped);
        _repaint = repaint;
        _dir = dir;
        Body = body;
        Clips = clips;
        List<GxMaterial> mats = materials ?? Materials(dir, body.Data.Materials.Length);
        bool brawl = body.Game == "ssbb";
        int total = 0, at = 0;
        foreach (HdGun.Material m in body.Data.Materials) total += m.Vertices.Length;
        _verts = new float[total];
        for (int m = 0; m < body.Data.Materials.Length; m++)
        {
            HdGun.Material mat = body.Data.Materials[m];
            Array.Copy(mat.Vertices, 0, _verts, at, mat.Vertices.Length);
            GxMaterial gx = mats[m];
            var batch = new Batch
            {
                Material = m, Start = at / HdGun.FloatsPerVertex, Count = mat.VertexCount, Gx = gx, P = GxShader.Pack(gx),
                Pass = gx.Additive ? 2 : gx.BlendEnable ? 1 : 0,
                // a Retro body's blended parts cull as the disc says (owner 10-18: Dark Samus's shoulder glow shimmered:
                // unculled, unsorted, without depth, their far faces drew over the near ones in triangle order)
                Cull = brawl || gx.Additive || gx.BlendEnable ? gx.CullMode & 3 : 0, BlendDepth = brawl && gx.DepthWrite,
                Decal = !brawl && (gx.Additive || gx.BlendEnable) && !gx.DepthWrite,
            };
            GameRegister1(id.StartsWith("picture:", StringComparison.Ordinal) && id.EndsWith(Path.GetFileName(dir), StringComparison.OrdinalIgnoreCase)
                ? Path.GetFileName(dir) : id, batch.P); // (a Trooper's still picture too)
            at += mat.Vertices.Length;
            string? src = GunPrograms.SuitFrag(batch.P);
            if (src != null)
            {
                batch.Spec = _specSrc.IndexOf(src);
                if (batch.Spec < 0)
                {
                    batch.Spec = _specSrc.Count;
                    _specSrc.Add(src);
                }
            }
            // (made with the others at load: a seat's colour is only known in the match, and a link there is a hitch)
            // (Overcharged Dark Samus: her skin and phazon only, the rest keeps its own program: KeepColour)
            if (id.Equals("MP2DarkSamusFinal", StringComparison.OrdinalIgnoreCase))
            {
                _warm = true;
                bool skin = false;
                for (int u = 0; u < 8; u++)
                    if (Array.IndexOf(OverchargedPhazon, batch.P.Units[u]?.Name ?? "") >= 0) batch.Phazon = true;
                    else if (Array.IndexOf(OverchargedSkin, batch.P.Units[u]?.Name ?? "") >= 0) skin = true;
                batch.KeepColour = !skin && !batch.Phazon;
            }
            ArenaGxSpec.SeatLook look = batch.KeepColour ? ArenaGxSpec.SeatLook.None
                : _warm ? batch.Phazon ? ArenaGxSpec.SeatLook.WarmPhazon : ArenaGxSpec.SeatLook.WarmSkin : _seatLook;
            if (look != ArenaGxSpec.SeatLook.None && GunPrograms.SeatTintFrag(batch.P, look) is string seat)
            {
                batch.SeatSpec = _specSrc.IndexOf(seat);
                if (batch.SeatSpec < 0)
                {
                    batch.SeatSpec = _specSrc.Count;
                    _specSrc.Add(seat);
                }
            }
            _batches.Add(batch);
            if (id.Equals("MP1AlphaDrone", StringComparison.OrdinalIgnoreCase))
                _drone = true;
            for (int u = 0; u < 8; u++)
            {
                string name = batch.P.Units[u]?.Name ?? "";
                if (!_texNames.Contains(name)) _texNames.Add(name);
            }
        }
        FlipV(_verts);
        AppendCannon(); // the first-person arm cannon's cut after the body (CampaignArmCannon.cs)
        foreach (string name in _texNames) _pixels[name] = ReadPng(name);
    }

    // each written material's GX program: body.gx.json's (Retro bodies), or a Brawl fighter's (Import/BrawlBody: body.cfg
    // "material <index> <name> [<file>]" = that MDL0 material out of body.brres, or the named .brres beside it)
    static List<GxMaterial> Materials(string dir, int count)
    {
        if (!File.Exists(Path.Combine(dir, "body.brres"))) return GxJson.Read(Path.Combine(dir, "body.gx.json"));
        var files = new Dictionary<string, List<GxMaterial>>(StringComparer.OrdinalIgnoreCase);
        var res = new GxMaterial[count];
        foreach (string line in File.ReadAllLines(Path.Combine(dir, "body.cfg")))
        {
            string[] t = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (t.Length < 3 || t[0] != "material" || !int.TryParse(t[1], out int i) || i < 0 || i >= count) continue;
            string file = t.Length >= 4 ? t[3] : "body.brres";
            if (!files.TryGetValue(file, out List<GxMaterial>? mats)) files[file] = mats = Mdl0Gx.Read(Path.Combine(dir, file));
            res[i] = Mdl0Gx.Find(Path.Combine(dir, file), mats, t[2]) ?? throw new InvalidDataException($"{file} has no material {t[2]}");
        }
        for (int i = 0; i < count; i++) if (res[i] == null) throw new InvalidDataException($"body.cfg names no material {i}");
        return new List<GxMaterial>(res);
    }

    // body.bin keeps Retro's raw V but its PNGs are stored row-flipped (like the trophies'): sample (u, 1 - v) as the HD suits do
    static void FlipV(float[] verts)
    {
        for (int i = 7; i < verts.Length; i += HdGun.FloatsPerVertex) verts[i] = 1 - verts[i];
    }

    readonly Func<string, int[], int[]>? _repaint; // TryLoadShipped's

    (int[] Px, int W, int H) ReadPng(string name)
    {
        string file = Path.Combine(_dir, name + ".png");
        try
        {
            if (name != "" && File.Exists(file) && AppPlatform.DecodeImage(file) is (int[] px, int w, int h)) return (_repaint?.Invoke(name, px) ?? px, w, h);
        }
        catch (Exception ex)
        {
            Log.Warn(Tag, $"body {Id}: texture {name} failed: {ex.Message}");
        }
        return (new[] { unchecked((int)0xFFFFFFFF) }, 1, 1);
    }

    // -------- the seats' clocks --------

    NativeBodyAnimator AnimatorOf(object who) => _anims.TryGetValue(who, out NativeBodyAnimator? a) ? a : _anims[who] = new NativeBodyAnimator(Body, Clips);

    // after each sim step: the player's clip clock, and its standing body's while a Scout Drone flies
    public void Tick(PlayerEntity p)
    {
        NativeBodyAnimator a = AnimatorOf(p);
        FitRagdoll(p, a);
        // frozen: the clip clocks hold (vanilla stops its clips while frozen, PlayerProcess), so no idle plays in the ice
        bool frozen = p.NetFrozen && p.Health > 0;
        if (!frozen) a.Step(p, p.Position, Dt);
        if (LogClips)
        {
            // dev (--es bodylog 1): each seat's clip changes, with its step count, to find poses in a replay
            string now = a.Playing + " | " + a.PlayingTorso;
            _steps[p] = _steps.TryGetValue(p, out int n) ? n + 1 : 1;
            if (!_logged.TryGetValue(p, out string? was) || was != now)
            {
                _logged[p] = now;
                Log.Info(Tag, $"body {Path.GetFileName(Body.Dir)}: seat {p.SlotIndex} step {_steps[p]}: {now}");
            }
        }
        if (p.Halfturret is HalfturretEntity t && p.HostScoutDrone && p.Flags2.TestFlag(PlayerFlags2.Halfturret) && !frozen) AnimatorOf(t).StepStanding(Dt);
    }

    public static bool LogClips;

    // -------- the DEATH look's RAGDOLL (owner 2026-11-08) --------

    // each ragdoll's fit on this body (SuitRagdoll's native fit: the body's pose at death, turned by the ragdoll's drivers)
    readonly ConditionalWeakTable<PlayerRagdoll, SuitRagdoll> _dollFits = new();
    string?[]? _dsNames; // each bone's DS counterpart (Clips.Ragdoll)

    // the step a seat dies, before its clips step on: a new ragdoll takes the body's pose then (the last step's clips) where
    // the draw stood it
    void FitRagdoll(PlayerEntity p, NativeBodyAnimator a)
    {
        if (Clips.Ragdoll == null || p.HostRagdollPose is not PlayerRagdoll doll || _dollFits.TryGetValue(doll, out _)) return;
        DsNames();
        Vector3 facing = a.WallFacing ?? new Vector3(p.Field70, 0, p.Field74);
        Matrix4 model = Body.ModelMatrix(p.Hunter, p.Position, facing, Clips.Lift);
        Matrix4[] bones = a.Pose(p) ? (Matrix4[])Body.World.Clone() : BindWorld();
        var fit = new SuitRagdoll(doll, bones, Body.Data.Parent, _dsNames!, model);
        if (!fit.Ok) Log.Warn(Tag, $"body {Id}: ragdoll: no bone for {fit.Missing}, the seat's body stands");
        _dollFits.AddOrUpdate(doll, fit);
    }

    string?[]? DsNames()
    {
        if (_dsNames == null && Clips.Ragdoll != null)
        {
            _dsNames = new string?[Body.World.Length];
            foreach ((string bone, string ds) in Clips.Ragdoll)
            {
                int i = Body.Bone(bone);
                if (i >= 0 && i < _dsNames.Length) _dsNames[i] = ds;
            }
        }
        return _dsNames;
    }

    // -------- fitted ice (SuitIce.cs, owner 2026-11-09) --------

    Task<IceShell?>? _iceJob;

    // the shell's fit started now, on its worker (MatchSkins, as the body first draws), not at its first freeze: started
    // there, Prime 4 Sylux's first freeze showed no ice for the 0.9 s the fit took on the Odin (owner 2026-11-10)
    public void WarmIce(FittedIce.IceReference? r)
    {
        if (_iceJob == null && r != null) IceShellOf(new IceLook { Ref = r });
    }

    // vanilla's ice shell fitted to this body's bind pose: its pieces by the DS nodes the ragdoll maps its bones to, each
    // on the bone mapped to that node (or the nearest mapped node above it)
    IceShell? IceShellOf(IceLook look)
    {
        if (look.Ref is not FittedIce.IceReference r) return null;
        if (_iceJob != null) return SuitIce.Fit(ref _iceJob, "body " + Id, () => null);
        if (DsNames() is not string?[] ds) return null;
        HdGun d = Body.Data;
        var mats = new HashSet<int>();
        foreach (Batch b in _batches) if (b.Pass != 2) mats.Add(b.Material);
        return SuitIce.Fit(ref _iceJob, "body " + Id, () =>
        {
            // each bone's shell node: its own DS counterpart's, else the nearest one above it
            var node = new int[ds.Length];
            for (int b = 0; b < node.Length; b++)
            {
                int x = b, depth = 0;
                while ((uint)x < (uint)ds.Length && ds[x] == null && depth++ < 64) x = d.Parent[x];
                node[b] = (uint)x < (uint)ds.Length ? Array.IndexOf(r.Names, ds[x]) : -1;
            }
            var clouds = new List<Vector3>[r.Names.Length];
            for (int i = 0; i < clouds.Length; i++) clouds[i] = new List<Vector3>();
            var tris = new List<Vector3[]>();
            const int F = HdGun.FloatsPerVertex;
            foreach (int m in mats)
            {
                HdGun.Material mat = d.Materials[m];
                for (int v = 0; v + 2 < mat.VertexCount; v += 3)
                {
                    var t = new Vector3[3];
                    for (int k = 0; k < 3; k++)
                    {
                        int o = (v + k) * F, j = 0;
                        t[k] = new Vector3(mat.Vertices[o], mat.Vertices[o + 1], mat.Vertices[o + 2]);
                        for (int w = 1; w < 4; w++) if (mat.Vertices[o + 15 + w] > mat.Vertices[o + 15 + j]) j = w;
                        int slot = (int)(mat.Vertices[o + 11 + j] + 0.5f);
                        int bone = (uint)slot < (uint)mat.Palette.Length ? mat.Palette[slot] : -1;
                        int n = (uint)bone < (uint)node.Length ? node[bone] : -1;
                        if (n >= 0) clouds[n].Add(t[k]);
                    }
                    tris.Add(t);
                }
            }
            // each shell node's bone: one mapped to it, else its parent node's
            int BoneOf(int n)
            {
                for (int depth = 0; depth < 64 && (uint)n < (uint)r.Names.Length; depth++, n = r.Parents[n])
                {
                    int b = Array.IndexOf(ds, r.Names[n]);
                    if (b >= 0) return b;
                }
                return 0;
            }
            return new IceShell(FittedIce.ShellOnModel(r, clouds, tris), BoneOf);
        });
    }

    Matrix4[] BindWorld()
    {
        var w = new Matrix4[Body.World.Length];
        for (int i = 0; i < w.Length; i++) w[i] = Matrix4.CreateTranslation(Body.Data.Bind[i]);
        return w;
    }

    // the ragdoll's pose on the body now, into Body.World (false: none, the seat's clips pose it)
    SuitRagdoll? RagdollPose(PlayerEntity? who) => who?.HostRagdollPose is PlayerRagdoll doll && _dollFits.TryGetValue(doll, out SuitRagdoll? fit)
        && fit.Pose(doll, Body.World) ? fit : null;

    // the Trooper's Scout Drone on its own body (Core DroneBody, bodies/MP1AlphaDrone | MP1GammaDrone): one clip clock per
    // seat, stepped after each sim step while that seat's drone flies
    readonly Dictionary<PlayerEntity, DroneBody.Animator> _drones = new();

    public void TickDrone(PlayerEntity p)
    {
        if (!_drones.TryGetValue(p, out DroneBody.Animator? d)) _drones[p] = d = new DroneBody.Animator(Body, Clips);
        string was = d.Playing;
        if (p.NetFrozen && p.Health > 0) return; // frozen: held, as the body's clocks (Tick)
        d.Step(p, Dt);
        if (LogClips && d.Playing != was) Log.Info(Tag, $"body {Id}: seat {p.SlotIndex} drone: {d.Playing}");
    }

    // the drone where MphRead flies it (PlayerScoutDrone's DroneDrawCenter / DroneDrawFacing), pitched toward the aim (the
    // laser's locked aim while it runs)
    public void DrawDrone(PlayerEntity p, Matrix4 view, Matrix4 proj, SuitPass pass, float alpha, bool flash)
    {
        if (!_drones.TryGetValue(p, out DroneBody.Animator? d)) return;
        Draw(d.Clips, null, DroneBody.ModelMatrix(Body, p.DroneDrawCenter, p.DroneDrawFacing, p.DroneDrawAim), view, proj, pass, alpha, flash);
    }
    readonly Dictionary<object, string> _logged = new();
    readonly Dictionary<object, int> _steps = new();

    public string Playing(PlayerEntity p) => _anims.TryGetValue(p, out NativeBodyAnimator? a) ? a.Playing : "";

    // -------- GL --------

    // a few GL steps this frame, for about budgetMs (at least one); true once the body is ready to draw
    public bool GlReady => _glReady;

    public bool Warm(double budgetMs)
    {
        if (_glReady) return true;
        if (Failed) return false;
        long t0 = Stopwatch.GetTimestamp();
        try
        {
            do Step();
            while (!_glReady && Stopwatch.GetElapsedTime(t0).TotalMilliseconds < budgetMs);
        }
        catch (Exception ex)
        {
            Log.Error(Tag, $"body {Id}: GL setup failed -- the HD suit or MphRead's own model instead: {ex}");
            Failed = true;
        }
        return _glReady;
    }

    // a new GL context: everything made again (the pixels and vertices read again first)
    public void ResetGl()
    {
        _prog = _depthProg = _vao = _vbo = _cur = _step = 0;
        _specProg = Array.Empty<int>();
        _glReady = false;
        _u.Clear();
        _texIds.Clear();
        if (_verts == null)
        {
            int total = 0, at = 0;
            foreach (HdGun.Material m in Body.Data.Materials) total += m.Vertices.Length;
            _verts = new float[total];
            foreach (HdGun.Material m in Body.Data.Materials)
            {
                Array.Copy(m.Vertices, 0, _verts, at, m.Vertices.Length);
                at += m.Vertices.Length;
            }
            FlipV(_verts);
            AppendCannon(); // CampaignArmCannon.cs
            foreach (string name in _texNames) _pixels[name] = ReadPng(name);
        }
    }

    void Step()
    {
        int nSpec = _specSrc.Count;
        if (_step == 0)
        {
            _prog = CampaignGlCache.Program(GunPrograms.Vert, GunPrograms.SuitInterpFrag, "GX (body)");
            if (_prog == 0) throw new InvalidOperationException("the GX program did not link");
            _depthProg = CampaignGlCache.Program(GunPrograms.Vert, GunPrograms.DepthFrag, "GX depth (body)");
            _specProg = new int[nSpec];
        }
        else if (_step <= nSpec)
        {
            _specProg[_step - 1] = CampaignGlCache.Program(GunPrograms.Vert, _specSrc[_step - 1], $"GX material {_step} of {nSpec} (body)");
        }
        else if (_step == nSpec + 1)
        {
            var ids = new int[1];
            GLES30.GlGenVertexArrays(1, ids, 0); _vao = ids[0];
            GLES30.GlGenBuffers(1, ids, 0); _vbo = ids[0];
            GLES30.GlBindVertexArray(_vao);
            GLES30.GlBindBuffer(GLES30.GlArrayBuffer, _vbo);
            GLES30.GlBufferData(GLES30.GlArrayBuffer, _verts!.Length * 4, _verts, GLES30.GlStaticDraw);
            int stride = HdGun.FloatsPerVertex * 4;
            int[] size = { 3, 3, 2, 3, 4, 4 }, off = { 0, 3, 6, 8, 11, 15 };
            for (int a = 0; a < 6; a++)
            {
                GLES30.GlEnableVertexAttribArray(a);
                GLES30.GlVertexAttribPointer(a, size[a], GLES30.GlFloat, false, stride, off[a] * 4);
            }
            GLES30.GlBindVertexArray(0);
        }
        else if (_step - nSpec - 2 < _texNames.Count)
        {
            string name = _texNames[_step - nSpec - 2];
            (int[] px, int w, int h) = _pixels[name];
            _texIds[name] = Upload(px, w, h);
        }
        else
        {
            foreach (Batch b in _batches)
            {
                for (int u = 0; u < 8; u++) b.Tex[u] = _texIds[b.P.Units[u]?.Name ?? ""];
                int own = b.Spec >= 0 ? _specProg[b.Spec] : 0;
                b.Prog = own != 0 ? own : _prog;
                b.SeatProg = b.SeatSpec >= 0 ? _specProg[b.SeatSpec] : 0;
            }
            if (KeepStamp == null) // (a body kept for the next match keeps them: RetroBodyKeep.cs)
            {
                _pixels.Clear();
                _verts = null;
            }
            _fadeOk = GLES30.GlGetUniformLocation(_prog, "uFade") >= 0;
            _glReady = true;
            int own2 = 0;
            foreach (Batch b in _batches) if (b.Prog != _prog) own2++;
            Log.Info(Tag, $"body {Id}: GL ready ({own2} of {_batches.Count} materials on their own programs, {_texIds.Count} textures)");
        }
        _step++;
    }

    static int Upload(int[] px, int w, int h)
    {
        var ids = new int[1];
        GLES30.GlGenTextures(1, ids, 0);
        GLES30.GlBindTexture(GLES30.GlTexture2d, ids[0]);
        GLES30.GlTexImage2D(GLES30.GlTexture2d, 0, GLES30.GlRgba, w, h, 0, GLES30.GlRgba, GLES30.GlUnsignedByte, px);
        GLES30.GlGenerateMipmap(GLES30.GlTexture2d);
        GLES30.GlTexParameteri(GLES30.GlTexture2d, GLES30.GlTextureMinFilter, GLES30.GlLinearMipmapLinear);
        GLES30.GlTexParameteri(GLES30.GlTexture2d, GLES30.GlTextureMagFilter, GLES30.GlLinear);
        return ids[0];
    }

    // -------- drawing --------

    // the player's body in its seat's pose where MphRead stands it; alpha / pass / flash as CampaignSuit.DrawBody (the
    // opaque parts move to the Translucent pass while it fades)
    public void DrawBody(PlayerEntity p, Matrix4 view, Matrix4 proj, SuitPass pass, float alpha, bool flash)
    {
        if (!_anims.TryGetValue(p, out NativeBodyAnimator? a)) return;
        // on the wall: the wall clips' own frame (+Z into the wall), so his feet and blade plant on it
        Vector3 facing = a.WallFacing ?? new Vector3(p.Field70, 0, p.Field74);
        Draw(a, p, Body.ModelMatrix(p.Hunter, p.Position, facing, Clips.Lift), view, proj, pass, alpha, flash);
    }

    // the Trooper's standing body while his Scout Drone flies (HalfturretEntity's HostBodyPosition: where a player would be)
    public void DrawStanding(HalfturretEntity t, Hunter hunter, Matrix4 view, Matrix4 proj, SuitPass pass, bool flash)
    {
        if (!_anims.TryGetValue(t, out NativeBodyAnimator? a)) return;
        Draw(a, null, Body.ModelMatrix(hunter, t.HostBodyPosition, t.FacingVector, Clips.Lift), view, proj, pass, t.Owner.CurAlpha, flash); // cloaks with its owner
    }

    // a null: Body.World is already posed (the HD Stinglarva's segments: CampaignRetroBody.HdAlt.cs)
    void Draw(NativeBodyAnimator? a, PlayerEntity? who, Matrix4 model, Matrix4 view, Matrix4 proj, SuitPass pass, float alpha, bool flash)
    {
        if (alpha <= 0f || Failed || !Warm(1000)) return;
        try
        {
            _interpOnly = flash || SeatTint.W > 0 || DdTex != 0;
            _seatOnly = !flash && DdTex == 0 && GunPrograms.SeatTintFits(_seatLook, SeatTint.W, SeatTint2.W);
            _tint = flash ? DamageTint : SeatTint;
            bool rebuild = pass == SuitPass.DepthRebuild;
            int p = rebuild ? 0 : (int)pass;
            bool fade = alpha < 0.999f && _fadeOk;
            bool own = !(fade && p == 0);
            bool moved = fade && p == 1;
            bool ice = Ice != null && who != null && p == 1 && !rebuild; // (the fitted ice over it, in the blended pass: SuitIce.cs)
            if (!(own && Has(p)) && !(moved && Has(0)) && !ice) return;
            if (RagdollPose(who) is SuitRagdoll fit) model = fit.Model; // dead: the ragdoll's pose where it fell from
            else
            {
                if (a != null && !a.Pose(who)) return;
                if (a != null && who != null && LegsToTurret?.Invoke(who) == true) LegsAway(); // the Halfturret morph: his legs are the turret's (CampaignRetroBody.HdTurret.cs)
                if (a != null && who != null && a.GrappleArm(who, model) is Vector3 hand) who.HostGrappleHand = hand; // the Echoes grapple's arm
            }
            Begin(view, proj, model);
            double s = Environment.TickCount64 / 1000.0;
            if (moved) DrawFaded(alpha, s);
            if (own && p == 0 && _depthProg != 0)
            {
                if (!rebuild) GLES30.GlColorMask(false, false, false, false);
                DrawDepth();
                if (!rebuild) GLES30.GlColorMask(true, true, true, true);
                if (!rebuild) DrawPass(0, 1f, s, lequal: true);
                else
                {
                    // pass 4: the alpha-tested parts' depth through their colour programs (the caller masks colour)
                    foreach (Batch b in _batches) if (b.Pass == 0 && !b.DepthFirst && !Fading(b)) Emit(b, 1f, s);
                }
            }
            else if (own) DrawPass(p, fade ? alpha : 1f, s);
            if (ice && IceShellOf(Ice!) is IceShell shell && SuitIce.Begin(Ice!, _mvp16, view, _m16))
            {
                _cur = 0;
                for (int k = 0; k < shell.Bones.Length; k++) HunterRig.ToArray(Body.Data.InvBind[shell.Bones[k]] * Body.World[shell.Bones[k]], _pal, k * 16);
                SuitIce.Bones(_pal, shell.Bones.Length);
                shell.Draw();
                SuitIce.End("body " + Id);
            }
        }
        catch (Exception ex)
        {
            Log.Error(Tag, $"body {Id}: draw failed -- the HD suit or MphRead's own model from now on: {ex}");
            Failed = true;
        }
        finally
        {
            _interpOnly = _seatOnly = false;
            _tint = Vector4.Zero;
            GLES30.GlDisable(0x0B44); // GL_CULL_FACE: as Begin left it
            GLES30.GlActiveTexture(GLES30.GlTexture0);
            GLES30.GlBindVertexArray(0);
        }
    }

    bool Has(int pass)
    {
        foreach (Batch b in _batches) if (Fading(b) ? pass == 1 : b.Pass == pass) return true;
        return false;
    }

    // an opaque part an HD alt form is fading (MaterialFade below 1: the HD Stinglarva's tail leaving as the bomb and fading back,
    // the DS tail_mat's TailOut / TailIn;): drawn in the blended pass, depth then colour at its alpha, and kept out of
    // the opaque pass and its depth (at 0 it would still hide what's behind it)
    bool Fading(Batch b) => b.Pass == 0 && MaterialFade is { } mf && b.Material < mf.Length && mf[b.Material] < 1f;

    void DrawPass(int pass, float fade, double seconds, bool lequal = false)
    {
        foreach (Batch b in _batches)
        {
            bool fading = Fading(b);
            if (fading ? pass != 1 : b.Pass != pass) continue;
            float f = MaterialFade is { } mf && b.Material < mf.Length ? fade * mf[b.Material] : fade; // (the HD alt forms' animated parts: CampaignRetroBody.HdAlt.cs)
            if (f <= 0f) continue;
            if (fading) EmitFading(b, f, seconds);
            else Emit(b, f, seconds, lequal && b.DepthFirst);
        }
    }

    // Fading's part at f: its own depth (colour masked, through its colour program and alpha test), then its colour blended where
    // that depth is (DrawFaded's method for one part)
    void EmitFading(Batch b, float f, double seconds)
    {
        GLES30.GlColorMask(false, false, false, false);
        Emit(b, 1f, seconds);
        GLES30.GlColorMask(true, true, true, true);
        Material(b, f, seconds);
        GLES30.GlEnable(GLES30.GlBlend);
        GLES30.GlBlendFunc(GLES30.GlSrcAlpha, GLES30.GlOneMinusSrcAlpha);
        GLES30.GlDepthMask(false);
        GLES30.GlDepthFunc(GLES30.GlLequal);
        if (b.Decal)
        {
            GLES30.GlEnable(GLES30.GlPolygonOffsetFill);
            GLES30.GlPolygonOffset(-1f, -1f);
        }
        GLES30.GlDrawArrays(GLES30.GlTriangles, b.Start, b.Count);
        if (b.Decal)
        {
            GLES30.GlPolygonOffset(0f, 0f);
            GLES30.GlDisable(GLES30.GlPolygonOffsetFill);
        }
    }

    void DrawDepth()
    {
        foreach (Batch b in _batches)
        {
            if (!b.DepthFirst || Fading(b)) continue;
            Use(_depthProg);
            Palette(_depthProg, b);
            GLES30.GlDisable(GLES30.GlBlend);
            GLES30.GlDepthMask(true);
            GLES30.GlDepthFunc(DepthFunc(b.P.DepthFunc));
            GLES30.GlDrawArrays(GLES30.GlTriangles, b.Start, b.Count);
        }
    }

    // the opaque parts at alpha: depth only, then the colour where that depth is (CampaignSuit.DrawFaded)
    void DrawFaded(float alpha, double seconds)
    {
        if (_depthProg != 0)
        {
            GLES30.GlColorMask(false, false, false, false);
            DrawDepth();
            GLES30.GlColorMask(true, true, true, true);
        }
        GLES30.GlEnable(GLES30.GlBlend);
        GLES30.GlBlendFunc(GLES30.GlZero, GLES30.GlOne);
        GLES30.GlDepthMask(true);
        foreach (Batch b in _batches)
        {
            if (b.Pass != 0 || _depthProg != 0 && b.DepthFirst || Fading(b)) continue; // (Fading's parts: DrawPass(1))
            Material(b, 1f, seconds);
            GLES30.GlDepthFunc(DepthFunc(b.P.DepthFunc));
            GLES30.GlDrawArrays(GLES30.GlTriangles, b.Start, b.Count);
        }
        GLES30.GlBlendFunc(GLES30.GlSrcAlpha, GLES30.GlOneMinusSrcAlpha);
        GLES30.GlDepthMask(false);
        GLES30.GlDepthFunc(GLES30.GlLequal);
        foreach (Batch b in _batches)
        {
            if (b.Pass != 0 || Fading(b)) continue;
            Material(b, alpha, seconds);
            GLES30.GlDrawArrays(GLES30.GlTriangles, b.Start, b.Count);
        }
    }

    void Emit(Batch b, float fade, double seconds, bool lequal = false)
    {
        Material(b, fade, seconds);
        GxShader.Params P = b.P;
        if (P.Blend)
        {
            GLES30.GlEnable(GLES30.GlBlend);
            GLES30.GlBlendFunc(CampaignSuit.FadedSrc(P.BlendSrc, fade), DstFactor(P.BlendDst)); // (additive parts fade too)
            GLES30.GlDepthMask(b.BlendDepth);
        }
        else
        {
            GLES30.GlDisable(GLES30.GlBlend);
            GLES30.GlDepthMask(true);
        }
        if (b.Cull != 0)
        {
            // GX's "inside" = the faces turned away (her export winds the outside counter-clockwise)
            GLES30.GlEnable(0x0B44); // GL_CULL_FACE
            GLES30.GlFrontFace(GLES30.GlCcw);
            GLES30.GlCullFace(b.Cull == 1 ? GLES30.GlFront : b.Cull == 2 ? GLES30.GlBack : 0x0408); // GL_FRONT_AND_BACK
        }
        else GLES30.GlDisable(0x0B44);
        int func = DepthFunc(P.DepthFunc);
        GLES30.GlDepthFunc(lequal && func == GLES30.GlLess ? GLES30.GlLequal : func);
        if (b.Decal)
        {
            GLES30.GlEnable(GLES30.GlPolygonOffsetFill);
            GLES30.GlPolygonOffset(-1f, -1f);
        }
        GLES30.GlDrawArrays(GLES30.GlTriangles, b.Start, b.Count);
        if (b.Decal)
        {
            GLES30.GlPolygonOffset(0f, 0f);
            GLES30.GlDisable(GLES30.GlPolygonOffsetFill);
        }
    }

    int U(int prog, string n) => _u.Get(prog, n);

    static void Put(float[] dst, Matrix4 m)
    {
        dst[0] = m.M11; dst[1] = m.M12; dst[2] = m.M13; dst[3] = m.M14;
        dst[4] = m.M21; dst[5] = m.M22; dst[6] = m.M23; dst[7] = m.M24;
        dst[8] = m.M31; dst[9] = m.M32; dst[10] = m.M33; dst[11] = m.M34;
        dst[12] = m.M41; dst[13] = m.M42; dst[14] = m.M43; dst[15] = m.M44;
    }

    void Begin(Matrix4 view, Matrix4 proj, Matrix4 model)
    {
        Put(_mvp16, view * proj); // OpenTK's layout uploaded untransposed (row vectors), as CampaignGun
        _viewRot[0] = view.M11; _viewRot[1] = view.M12; _viewRot[2] = view.M13;
        _viewRot[3] = view.M21; _viewRot[4] = view.M22; _viewRot[5] = view.M23;
        _viewRot[6] = view.M31; _viewRot[7] = view.M32; _viewRot[8] = view.M33;
        Put(_m16, model);
        _cur = 0;
        for (int t = 0; t < 8; t++) GLES30.GlBindSampler(t, 0); // MPH's sampler objects would override the layers' wraps
        GLES30.GlDisable(0x0B44); // GL_CULL_FACE: drawn unculled, as the trophies and suits
        GLES30.GlBindVertexArray(_vao);
    }

    void Use(int prog)
    {
        if (prog == _cur) return;
        _cur = prog;
        GLES30.GlUseProgram(prog);
        GlUniforms.UniformMatrix4fv(U(prog, "uMvp"), 1, false, _mvp16, 0);
        GlUniforms.UniformMatrix3fv(U(prog, "uViewRot"), 1, false, _viewRot, 0);
        GLES30.GlUniform1i(U(prog, "uSkin"), 1);
        GlUniforms.UniformMatrix4fv(U(prog, "uModel"), 1, false, _m16, 0);
        if (prog == _depthProg) return;
        GLES30.GlUniform3f(U(prog, "uSceneAmb"), 102f / 255f, 100f / 255f, 100f / 255f);
        GLES30.GlUniform1i(U(prog, "uNumLights"), 1);
        GlUniforms.Uniform3fv(U(prog, "uLightDir"), 4, LightDir, 0);
        GlUniforms.Uniform3fv(U(prog, "uLightCol"), 4, LightCol, 0);
        GlUniforms.Uniform3fv(U(prog, "uLightSpecCol"), 4, LightSpecCol, 0);
        GlUniforms.Uniform3fv(U(prog, "uLightSpecK"), 4, LightSpecK, 0);
        GLES30.GlUniform1f(U(prog, "uExposure"), 1f);
        GLES30.GlUniform1i(U(prog, "uRawEnvNormal"), 0);
        BodyRoomLight.Use(_u, prog);
        GLES30.GlUniform4f(U(prog, "uTint"), _tint.X, _tint.Y, _tint.Z, _tint.W);
        GLES30.GlUniform4f(U(prog, "uTint2"), SeatTint2.X, SeatTint2.Y, SeatTint2.Z, SeatTint2.W);
        GLES30.GlUniform1i(U(prog, "uDD"), DdTex != 0 ? 1 : 0);
        GLES30.GlUniform1i(U(prog, "uCls7"), 15); // the double damage texture (GxShader reads it through uCls7)
        GlUniforms.UniformMatrix3fv(U(prog, "uDDMtx"), 1, false, DdMtx, 0);
        for (int t = 0; t < 8; t++) GLES30.GlUniform1i(U(prog, TexUniform[t]), t);
    }

    // (made once, as CampaignSuit's: "uTex" + t made 8 strings at every program switch, every body, every frame)
    static readonly string[] TexUniform = { "uTex0", "uTex1", "uTex2", "uTex3", "uTex4", "uTex5", "uTex6", "uTex7" };

    // this material's bones (its palette slots), in the pose Draw set
    void Palette(int prog, Batch b)
    {
        Body.FillPalette(b.Material, _pal);
        GlUniforms.UniformMatrix4fv(U(prog, "uBones"), Body.Data.Materials[b.Material].Palette.Length, false, _pal, 0);
    }

    void Material(Batch b, float fade, double seconds)
    {
        GxShader.Params P = b.P;
        int prog = _seatOnly && b.KeepColour ? b.Prog : _seatOnly && b.SeatProg != 0 ? b.SeatProg : _interpOnly ? _prog : b.Prog;
        Use(prog);
        Palette(prog, b);
        if (prog == _prog)
        {
            GLES30.GlUniform1i(U(prog, "uNumStages"), P.NumStages);
            GlUniforms.Uniform4iv(U(prog, "uCabcd"), 8, P.Cabcd, 0); GlUniforms.Uniform4iv(U(prog, "uCmod"), 8, P.Cmod, 0);
            GlUniforms.Uniform4iv(U(prog, "uAabcd"), 8, P.Aabcd, 0); GlUniforms.Uniform4iv(U(prog, "uAmod"), 8, P.Amod, 0);
            GlUniforms.Uniform4iv(U(prog, "uDst"), 8, P.Dst, 0); GlUniforms.Uniform4iv(U(prog, "uKsel"), 8, P.Ksel, 0);
            GlUniforms.Uniform1iv(U(prog, "uRasChan"), 8, P.RasChan, 0); GlUniforms.Uniform4iv(U(prog, "uSwap"), 4, P.Swap, 0);
            GlUniforms.Uniform4iv(U(prog, "uAlphaTest"), 1, P.AlphaTest, 0); GlUniforms.Uniform2fv(U(prog, "uAlphaRef"), 1, P.AlphaRef, 0);
            GLES30.GlUniform1i(U(prog, "uBlendAlpha"), P.Blend ? 1 : 0);
            GLES30.GlUniform1i(U(prog, "uNmap"), P.NmapUnit + 1); GLES30.GlUniform1i(U(prog, "uNmapTc"), P.NmapCoord);
            GLES30.GlUniform1i(U(prog, "uTintUnit"), -1);
            bool seat = _tint.W > 2.5f && _tint.W < 10.5f, warm = _warm && seat;
            GLES30.GlUniform1i(U(prog, "uTintWarm"), _drone && seat ? 4 : !warm ? 0 : b.Phazon ? 3 : 1);
            Vector4 t = warm && b.KeepColour ? Vector4.Zero : _tint;
            GLES30.GlUniform4f(U(prog, "uTint"), t.X, t.Y, t.Z, t.W);
        }
        GlUniforms.Uniform4fv(U(prog, "uReg"), 4, P.Reg, 0); GlUniforms.Uniform4fv(U(prog, "uKonst"), 4, P.Konst, 0);
        GlUniforms.Uniform4iv(U(prog, "uColCtrl"), 2, P.ColCtrl, 0); GlUniforms.Uniform4iv(U(prog, "uAlpCtrl"), 2, P.AlpCtrl, 0);
        GlUniforms.Uniform2iv(U(prog, "uAttn"), 2, P.Attn, 0);
        GlUniforms.Uniform4fv(U(prog, "uChanMat"), 2, P.ChanMat, 0); GlUniforms.Uniform4fv(U(prog, "uChanAmb"), 2, P.ChanAmb, 0);
        GlUniforms.Uniform1iv(U(prog, "uTgMode"), 8, P.TgMode, 0);
        GlUniforms.UniformMatrix3fv(U(prog, "uTexMtx"), 8, false, P.Scrolls ? GxShader.ScrolledTexMtx(b.Gx, P, seconds, s_scroll) : P.TexMtx, 0);
        GLES30.GlUniform1f(U(prog, "uFade"), fade);
        BodyRoomLight.Material(_u, prog, P, DdTex != 0 || _tint.W > 0.5f && _tint.W < 1.5f); // (w 1: the damage flash; double damage keeps its own purple)
        for (int u = 0; u < 8; u++)
        {
            GLES30.GlActiveTexture(GLES30.GlTexture0 + u);
            GLES30.GlBindTexture(GLES30.GlTexture2d, b.Tex[u]);
            GxLayer? L = P.Units[u];
            if (L != null)
            {
                GLES30.GlTexParameteri(GLES30.GlTexture2d, GLES30.GlTextureWrapS, Wrap(L.WrapS));
                GLES30.GlTexParameteri(GLES30.GlTexture2d, GLES30.GlTextureWrapT, Wrap(L.WrapT));
            }
        }
        if (prog == _prog && DdTex != 0)
        {
            // double damage: MPH's pickup texture on unit 15, repeating (CampaignSuit.Material)
            GLES30.GlActiveTexture(GLES30.GlTexture0 + 15);
            GLES30.GlBindSampler(15, 0);
            GLES30.GlBindTexture(GLES30.GlTexture2d, DdTex);
            GLES30.GlTexParameteri(GLES30.GlTexture2d, GLES30.GlTextureWrapS, GLES30.GlRepeat);
            GLES30.GlTexParameteri(GLES30.GlTexture2d, GLES30.GlTextureWrapT, GLES30.GlRepeat);
            // uploaded with no filter (the room draw sets one per draw): the default mipmap min filter would leave it black
            GLES30.GlTexParameteri(GLES30.GlTexture2d, GLES30.GlTextureMinFilter, GLES30.GlNearest);
            GLES30.GlTexParameteri(GLES30.GlTexture2d, GLES30.GlTextureMagFilter, GLES30.GlNearest);
            GLES30.GlActiveTexture(GLES30.GlTexture0);
        }
    }

    static int Wrap(int w) => w == 0 ? GLES30.GlClampToEdge : w == 2 ? GLES30.GlMirroredRepeat : GLES30.GlRepeat;
    static int DepthFunc(int f) => f switch
    {
        0 => GLES30.GlNever, 1 => GLES30.GlLess, 2 => GLES30.GlEqual, 3 => GLES30.GlLequal,
        4 => GLES30.GlGreater, 5 => GLES30.GlNotequal, 6 => GLES30.GlGequal, _ => GLES30.GlAlways,
    };
    static int SrcFactor(int f) => f switch
    {
        0 => GLES30.GlZero, 1 => GLES30.GlOne, 2 => GLES30.GlDstColor, 3 => GLES30.GlOneMinusDstColor,
        4 => GLES30.GlSrcAlpha, 5 => GLES30.GlOneMinusSrcAlpha, 6 => GLES30.GlDstAlpha, _ => GLES30.GlOneMinusDstAlpha,
    };
    static int DstFactor(int f) => f switch
    {
        0 => GLES30.GlZero, 1 => GLES30.GlOne, 2 => GLES30.GlSrcColor, 3 => GLES30.GlOneMinusSrcColor,
        4 => GLES30.GlSrcAlpha, 5 => GLES30.GlOneMinusSrcAlpha, 6 => GLES30.GlDstAlpha, _ => GLES30.GlOneMinusDstAlpha,
    };
}
