using System;
using System.Collections.Generic;
using MphRead;
using MphRecomp.Arenas.Editor;
using MphRecomp.Render;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// The sky (owner 2026-11-06: "can we get skyboxes added to the map maker"; vanilla skies, read from the player's own files).
// THE SKY menu picks one of MapSkies' rooms; the editor bakes just that room's sky nodes and draws them behind the blocks
// (first, no depth, unlit, like the room colour they replace), moved onto the map's middle the way PLAY does (RoomEntity).
public sealed partial class MapEditorScreen
{
    int _skyBuilt = -1, _skyVao, _skyVbo, _skyMeshedVersion = -1;
    readonly List<(int Tex, int First, int Count, bool Blend)> _skyBatches = new();
    readonly List<int> _skyTextures = new();
    Vector3 _skyMin, _skyMax, _skyOffset;
    float _skyFar = 1000;

    void SkyChanged()
    {
        _settingsDirty = true;
        MapSkies.Sky sky = MapSkies.Get(_doc.Sky);
        Say(sky.Nodes.Length == 0 ? "sky: NONE (the plain colour)"
            : MapSkies.TryBounds(sky, out _, out _) ? $"sky: {sky.Name}" : $"sky: {sky.Name} (needs the game imported first)");
    }

    // a new GL context (back from PLAY): the sky's buffers and textures went with the old one
    void SkyContextLost()
    {
        _skyBuilt = -1;
        _skyVao = _skyVbo = 0;
        _skyTextures.Clear();
        _skyBatches.Clear();
    }

    void BuildSky()
    {
        _skyBuilt = _doc.Sky;
        _skyMeshedVersion = -1;
        _skyBatches.Clear();
        if (_skyTextures.Count > 0) GLES30.GlDeleteTextures(_skyTextures.Count, _skyTextures.ToArray(), 0);
        _skyTextures.Clear();
        MapSkies.Sky sky = MapSkies.Get(_doc.Sky);
        if (!MapSkies.TryBounds(sky, out _skyMin, out _skyMax)) return;
        List<GeometryBaker.Batch> baked;
        try
        {
            // only the sky's nodes (and what hangs under them) on, for the bake; the room model is shared, so put it back
            Model model = Read.GetRoomModelInstance(sky.Room).Model;
            bool[] was = new bool[model.Nodes.Count];
            for (int i = 0; i < was.Length; i++) { was[i] = model.Nodes[i].Enabled; model.Nodes[i].Enabled = false; }
            for (int i = 0; i < was.Length; i++)
            {
                if (Array.IndexOf(sky.Nodes, model.Nodes[i].Name) >= 0) EnableTree(model, i);
            }
            baked = GeometryBaker.Bake(model, new float[3], out _, skipDisabledNodes: true);
            for (int i = 0; i < was.Length; i++) model.Nodes[i].Enabled = was[i];
        }
        catch (Exception ex)
        {
            Console.WriteLine($"Map maker sky {sky.Room}: {ex.Message}");
            return;
        }
        // to the editor's corners (position, colour, texture coordinate); solid layers first, see-through ones over them
        var data = new List<float>();
        foreach (bool blendPass in new[] { false, true })
        {
            foreach (GeometryBaker.Batch b in baked)
            {
                bool blend = b.Pixels != null && Array.Exists(b.Pixels, p => (uint)p >> 24 < 255);
                if (blend != blendPass || b.Verts.Count == 0) continue;
                int first = data.Count / Stride;
                for (int v = 0; v + GeometryBaker.StrideWorld <= b.Verts.Count; v += GeometryBaker.StrideWorld)
                {
                    data.Add(b.Verts[v]); data.Add(b.Verts[v + 1]); data.Add(b.Verts[v + 2]);
                    data.Add(b.Verts[v + 8]); data.Add(b.Verts[v + 9]); data.Add(b.Verts[v + 10]);
                    data.Add(b.Verts[v + 6]); data.Add(b.Verts[v + 7]);
                }
                int tex = 0;
                if (b.Pixels != null && b.W > 0 && b.H > 0)
                {
                    var rgba = new byte[b.Pixels.Length * 4];
                    Buffer.BlockCopy(b.Pixels, 0, rgba, 0, rgba.Length);   // ColorRgba.ToUint: red in the low byte
                    var ids = new int[1];
                    GLES30.GlGenTextures(1, ids, 0);
                    tex = ids[0];
                    _skyTextures.Add(tex);
                    GLES30.GlBindTexture(GLES30.GlTexture2d, tex);
                    GLES30.GlPixelStorei(GLES30.GlUnpackAlignment, 1);
                    GLES30.GlTexImage2D(GLES30.GlTexture2d, 0, GLES30.GlRgba, b.W, b.H, 0, GLES30.GlRgba, GLES30.GlUnsignedByte, rgba);
                    GLES30.GlTexParameteri(GLES30.GlTexture2d, GLES30.GlTextureWrapS, GLES30.GlRepeat);
                    GLES30.GlTexParameteri(GLES30.GlTexture2d, GLES30.GlTextureWrapT, GLES30.GlRepeat);
                    GLES30.GlTexParameteri(GLES30.GlTexture2d, GLES30.GlTextureMinFilter, GLES30.GlNearest);
                    GLES30.GlTexParameteri(GLES30.GlTexture2d, GLES30.GlTextureMagFilter, GLES30.GlNearest);
                }
                _skyBatches.Add((tex, first, data.Count / Stride - first, blend));
            }
        }
        if (_skyVao == 0)
        {
            var ids = new int[1];
            GLES30.GlGenVertexArrays(1, ids, 0); _skyVao = ids[0];
            GLES30.GlGenBuffers(1, ids, 0); _skyVbo = ids[0];
            GLES30.GlBindVertexArray(_skyVao);
            GLES30.GlBindBuffer(GLES30.GlArrayBuffer, _skyVbo);
            GLES30.GlEnableVertexAttribArray(0);
            GLES30.GlVertexAttribPointer(0, 3, GLES30.GlFloat, false, Stride * 4, 0);
            GLES30.GlEnableVertexAttribArray(1);
            GLES30.GlVertexAttribPointer(1, 3, GLES30.GlFloat, false, Stride * 4, 12);
            GLES30.GlEnableVertexAttribArray(2);
            GLES30.GlVertexAttribPointer(2, 2, GLES30.GlFloat, false, Stride * 4, 24);
        }
        float[] arr = data.ToArray();
        GLES30.GlBindVertexArray(_skyVao);
        GLES30.GlBindBuffer(GLES30.GlArrayBuffer, _skyVbo);
        GLES30.GlBufferData(GLES30.GlArrayBuffer, arr.Length * 4, arr, GLES30.GlStaticDraw);
        GLES30.GlBindVertexArray(0);
    }

    static void EnableTree(Model model, int index)
    {
        Node node = model.Nodes[index];
        node.Enabled = true;
        for (int i = node.ChildIndex; i != -1; i = model.Nodes[i].NextIndex) EnableTree(model, i);
    }

    // the map's middle moves as it's built: the sky follows (as the compiled arena's offset would put it)
    void PlaceSky()
    {
        if (_skyMeshedVersion == _meshedVersion) return;
        _skyMeshedVersion = _meshedVersion;
        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
        foreach (BlockMesher.Tri t in _drawTris)
        {
            min = Vector3.ComponentMin(min, Vector3.ComponentMin(t.A, Vector3.ComponentMin(t.B, t.C)));
            max = Vector3.ComponentMax(max, Vector3.ComponentMax(t.A, Vector3.ComponentMax(t.B, t.C)));
        }
        if (min.X > max.X) min = max = Vector3.Zero;
        _skyOffset = MapSkies.Offset(_skyMin, _skyMax, min, max);
        _skyFar = MathF.Max(1000, MapSkies.FarClip(_skyMin, _skyMax, min, max));
    }

    // drawn first, without depth, so every block and marker goes over it
    void DrawSky(Matrix4 viewProjection)
    {
        if (_skyBuilt != _doc.Sky) BuildSky();
        if (_skyBatches.Count == 0) { _skyFar = 1000; return; }
        PlaceSky();
        GLES30.GlDisable(GLES30.GlDepthTest);
        GLES30.GlDepthMask(false);
        GLES30.GlBindVertexArray(_skyVao);
        GLES30.GlUniformMatrix4fv(_uMvp, 1, false, Floats(Matrix4.CreateTranslation(_skyOffset) * viewProjection), 0);
        GLES30.GlUniform2f(_uScroll, 0, 0);
        foreach ((int tex, int first, int count, bool blend) in _skyBatches)
        {
            if (blend)
            {
                GLES30.GlEnable(GLES30.GlBlend);
                GLES30.GlBlendFunc(GLES30.GlSrcAlpha, GLES30.GlOneMinusSrcAlpha);
            }
            GLES30.GlUniform1f(_uAlpha, blend ? 0.999f : 1);
            GLES30.GlUniform1f(_uTextured, tex != 0 ? 1 : 0);
            if (tex != 0) GLES30.GlBindTexture(GLES30.GlTexture2d, tex);
            GLES30.GlDrawArrays(GLES30.GlTriangles, first, count);
        }
        GLES30.GlDisable(GLES30.GlBlend);
        GLES30.GlUniform1f(_uAlpha, 1);
        GLES30.GlEnable(GLES30.GlDepthTest);
        GLES30.GlDepthMask(true);
    }
}
