using System;
using System.Collections.Generic;
using System.IO;
using MphRecomp.Arenas.Editor;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// E7b the scale figure (docs/MAP_EDITOR.md section 6): VIEW "Samus for scale" stands Samus (her idle pose, from the
// player's import) on the aimed floor facing the camera; with "Import a mesh" chosen, the aimed floor shows the file's box
// at the chosen scale and turn, Samus beside it, and the hint says how big it would stand. No import: her outline instead.
public sealed partial class MapEditorScreen
{
    bool _figure;
    readonly Dictionary<string, (DateTime Time, Vector3 Lo, Vector3 Hi, int Pieces, string? Error)> _meshBounds = new();

    public bool ShowFigure => _figure;

    public void ToggleFigure()
    {
        _figure = !_figure;
        Say(_figure ? "Samus for scale: she stands on the aimed floor, facing you" : "Samus for scale off");
    }

    bool MeshTool => ClickTool.StartsWith("import a mesh", StringComparison.Ordinal);
    bool FloorAim => _hasSel && _selAxis == 1 && _selSide == 1 && _selShape == null;

    // the chosen mesh file's box (unscaled), read once per change of the file
    (Vector3 Lo, Vector3 Hi, int Pieces, string? Error)? MeshBounds(out string name)
    {
        name = "";
        List<string> files = MeshFiles();
        if (files.Count == 0) return null;
        string file = files[Math.Clamp(_meshFile, 0, files.Count - 1)];
        name = Path.GetFileName(file);
        DateTime time;
        try { time = File.GetLastWriteTimeUtc(file); }
        catch (Exception) { return null; }
        if (_meshBounds.TryGetValue(file, out var b) && b.Time == time) return (b.Lo, b.Hi, b.Pieces, b.Error);
        Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
        int count = 0;
        string? error = null;
        try
        {
            foreach (MeshImport.Piece p in MeshImport.Load(file))
            {
                lo = Vector3.ComponentMin(lo, p.Min);
                hi = Vector3.ComponentMax(hi, p.Max);
                count++;
            }
            if (count == 0) error = "nothing in it";
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or FormatException
            or System.Text.Json.JsonException or System.Xml.XmlException)
        {
            error = ex.Message;
        }
        if (error != null) lo = hi = Vector3.Zero;
        _meshBounds[file] = (time, lo, hi, count, error);
        return (lo, hi, count, error);
    }

    // where the import would go (PlaceMesh's sums): the turn, the scale and the spot its box's bottom middle lands on
    (float Yaw, float Scale, Vector3 At, Vector3 Lo, Vector3 Hi)? MeshPreview()
    {
        if (!MeshTool || !FloorAim || MeshBounds(out _) is not { Error: null } b) return null;
        float scale = MeshScales[_meshScale];
        float yaw = MathF.Round(_yaw / (MathF.PI / 4)) * (MathF.PI / 4);
        yaw = (yaw % MathF.Tau + MathF.Tau) % MathF.Tau;
        Vector3 foot = new((b.Lo.X + b.Hi.X) / 2, b.Lo.Y, (b.Lo.Z + b.Hi.Z) / 2);
        Vector3 at = _hitPoint - Vector3.Transform(foot * scale, Quaternion.FromAxisAngle(Vector3.UnitY, yaw));
        return (yaw, scale, at, b.Lo, b.Hi);
    }

    // Samus's spot and turn this frame; null = not shown
    (Vector3 At, float Yaw)? FigureSpot()
    {
        Vector3 f = Forward;
        float face = MathF.Atan2(-f.X, -f.Z);
        if (MeshPreview() is { } m)
        {
            // beside the box, on its +X side, a step clear of it
            var q = Quaternion.FromAxisAngle(Vector3.UnitY, m.Yaw);
            Vector3 side = new(m.Hi.X * m.Scale + 1, m.Lo.Y * m.Scale, (m.Lo.Z + m.Hi.Z) / 2 * m.Scale);
            return (m.At + Vector3.Transform(side, q), face);
        }
        if (_figure && FloorAim) return (_hitPoint, face);
        return null;
    }

    // DrawElements: Samus through the element shader (false = nothing to draw, or no import: FigureLines draws her outline)
    bool DrawFigure(Matrix4 viewProjection, bool blended)
    {
        if (FigureSpot() is not { } spot || MapElements.Figure() is not MapElements.Piece p || ElementBuffers(p) is not ElementGl gl) return false;
        var m = new MapMarker { Kind = MapMarker.Element, X = spot.At.X, Y = spot.At.Y, Z = spot.At.Z, Yaw = spot.Yaw };
        GLES30.GlBindVertexArray(gl.Vao);
        GLES30.GlUniformMatrix4fv(_uMvp, 1, false, Floats(MapElements.Transform(p, m) * viewProjection), 0);
        foreach ((int tex, int first, int count, int pass) in gl.Batches)
        {
            if ((pass > 0) != blended) continue;
            if (blended) GLES30.GlBlendFunc(GLES30.GlSrcAlpha, pass == 2 ? GLES30.GlOne : GLES30.GlOneMinusSrcAlpha);
            GLES30.GlUniform1f(_uAlpha, blended ? 0.999f : 1);
            GLES30.GlUniform1f(_uTextured, tex != 0 && !_showSurf ? 1 : 0);
            if (tex != 0) GLES30.GlBindTexture(GLES30.GlTexture2d, tex);
            GLES30.GlDrawArrays(GLES30.GlTriangles, first, count);
        }
        return true;
    }

    void FigureLines(List<float> lines)
    {
        if (MeshPreview() is { } m)
        {
            var q = Quaternion.FromAxisAngle(Vector3.UnitY, m.Yaw);
            Vector3 Corner(int i) => m.At + Vector3.Transform(new Vector3(
                (i & 1) == 0 ? m.Lo.X : m.Hi.X, (i & 2) == 0 ? m.Lo.Y : m.Hi.Y, (i & 4) == 0 ? m.Lo.Z : m.Hi.Z) * m.Scale, q);
            var col = new Vector3(0.35f, 0.8f, 1);
            for (int i = 0; i < 8; i++)
            {
                for (int bit = 1; bit < 8; bit <<= 1)
                {
                    if ((i & bit) == 0) Line(lines, Corner(i), Corner(i | bit), col);
                }
            }
        }
        // no import to draw her from: her outline
        if (FigureSpot() is { } spot && MapElements.Figure() == null)
        {
            var half = new Vector3(0.45f, 0, 0.45f);
            CubeLines(lines, spot.At - half, spot.At + half + new Vector3(0, MapElements.FigureHeight, 0), new Vector3(1, 0.75f, 0.3f));
        }
    }

    string? MeshHint
    {
        get
        {
            if (!MeshTool || !FloorAim || MeshBounds(out string name) is not { } b) return null;
            if (b.Error != null) return $"IMPORT A MESH:   can't read {name}: {b.Error}";
            Vector3 size = (b.Hi - b.Lo) * MeshScales[_meshScale];
            return $"IMPORT A MESH (blue box):   Ctrl+\\ places {name}: {b.Pieces} pieces, {size.X:0.#} x {size.Y:0.#} x {size.Z:0.#} "
                + $"({size.Y / MapElements.FigureHeight:0.#} Samus heights tall; Samus stands beside it)   EDIT > IMPORTED MESHES: Mesh scale";
        }
    }
}
