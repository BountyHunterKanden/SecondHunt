using System;
using System.Collections.Generic;
using System.Linq;
using MphRecomp.Arenas.Editor;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// Q6 DECALS + TEXTURE NUDGE (docs/MAP_EDITOR.md 10b): ' (apostrophe) sticks the paint texture on the aimed face as a decal
// (a picture laid a hair off the face: stripes, grates, signs; drawn only, it never changes how the map plays), the size
// chosen in SIZES > Decal size, upright on a wall, on a floor or ceiling turned to read from the camera. A decal is an object:
// pick it with Select (a new one is picked at once) to change its picture, size and turn, drag it to another face, X deletes
// it. Alt+arrows shift the aimed block face's texture a texel (Alt+Shift: 8), Alt+, / Alt+. turn it a quarter, Alt+Home puts
// it back (BlockWorld.UvCell; blocks only, a shape takes its texture whole).
public sealed partial class MapEditorScreen
{
    public const int DecalMax = 128;
    static readonly float[] DecalSizes = { 0.5f, 1, 2, 3, 4, 6, 8 };
    int _decalSize = 2;
    Vector3 _hitNormal = Vector3.UnitY;   // the aimed face's normal (Pick / PickShape)
    static readonly Vector3 DecalCol = new(1, 0.6f, 0.9f);

    public string PaintTextureName => PaintName;   // the menu's decal row

    static string DecalSizeName(float w) => $"{w:0.#} units wide";

    string DecalTexName(MapMarker m)
    {
        TextureLibrary.Entry? e = _textures?.Get(m.Tex);
        return e == null ? $"missing ({m.Tex})" : $"{e.Category} / {e.Name} ({e.Id})";
    }

    // the decal's height for a width, keeping the picture's shape
    static float DecalHeight(TextureLibrary.Entry e, float w) => Math.Clamp(w * e.Height / e.Width, DecalMesher.MinSize, DecalMesher.MaxSize);

    // turns the decal to face n, its top up a wall (or slope), on a floor or ceiling away from the camera, snapped to quarters
    void FaceDecal(MapMarker m, Vector3 n)
    {
        n.Normalize();
        (m.Yaw, m.Pitch) = DecalMesher.Facing(n);
        m.Roll = 0;
        Quaternion turn = ShapeMesher.Turn(m);
        Vector3 top = Vector3.Transform(Vector3.UnitY, turn), right = Vector3.Transform(Vector3.UnitX, turn);
        Vector3 want = MathF.Abs(n.Y) < 0.7f ? Vector3.UnitY : Forward;
        want -= n * Vector3.Dot(want, n);
        if (want.LengthSquared < 1e-4f) return;
        float roll = MathF.Atan2(-Vector3.Dot(want, right), Vector3.Dot(want, top));
        float quarter = MathF.PI / 2;
        roll = MathF.Round(roll / quarter) * quarter;
        m.Roll = (roll % MathF.Tau + MathF.Tau) % MathF.Tau;
    }

    void PlaceDecal()
    {
        if (_doc.Markers.Count(m => m.Kind == MapMarker.Decal) >= DecalMax)
        {
            Say($"that's the most decals a map can have ({DecalMax}); X deletes one");
            return;
        }
        if (_textures == null)
        {
            Say("decals need textures (import the game first)");
            return;
        }
        TextureLibrary.Entry? e = _textures.Get(_paintTex);
        if (e == null)
        {
            Say("a decal sticks the paint texture: pick one first (PAINT > Texture; the Decals set has stripes, grates and signs)", 6);
            return;
        }
        if (!_hasSel)
        {
            Say("decals: aim at a floor, wall or ceiling and press '");
            return;
        }
        float w = DecalSizes[_decalSize];
        var mk = new MapMarker { Kind = MapMarker.Decal, X = Spot.X, Y = Spot.Y, Z = Spot.Z, SX = w, SY = DecalHeight(e, w), Tex = e.Id };
        FaceDecal(mk, _hitNormal);
        (byte[]? before, long v) = BeginEdit(false);
        _doc.Markers.Add(mk);
        _markerVersion++;
        EndEdit(before, v, false, "place a decal");
        _picked = mk;
        _pickedIndex = _doc.Markers.IndexOf(mk);
        Say($"decal placed: {e.Name}, {mk.SX:0.##} x {mk.SY:0.##} (its panel sizes and turns it; drag it to move it)", 6);
    }

    // the script's decalat=x;y;z;nx;ny;nz;w;h;tex: a decal at x y z facing n, w x h (h 0 = the picture's shape), tex = texture id
    public void AddDecal(Vector3 at, Vector3 n, float w, float h, int tex)
    {
        TextureLibrary.Entry? e = _textures?.Get(tex);
        if (h <= 0) h = e != null ? DecalHeight(e, w) : w;
        var mk = new MapMarker { Kind = MapMarker.Decal, X = at.X, Y = at.Y, Z = at.Z, SX = w, SY = h, Tex = tex };
        FaceDecal(mk, n);
        (byte[]? before, long v) = BeginEdit(false);
        _doc.Markers.Add(mk);
        _markerVersion++;
        EndEdit(before, v, false, "place a decal");
        Say(e == null ? $"decal placed (texture {tex} isn't loaded: a yellow patch)" : $"decal placed: {e.Name}");
    }

    // the decal the aim ray hits first (before t = wall)
    (MapMarker? M, float T) DecalUnder(Vector3 o, Vector3 d, float wall)
    {
        MapMarker? best = null;
        float bestT = wall;
        foreach (MapMarker m in _doc.Markers)
        {
            if (m.Kind != MapMarker.Decal) continue;
            Vector3[] c = DecalMesher.Corners(m);
            foreach (float t in new[] { Intersect(o, d, c[0], c[3], c[2]), Intersect(o, d, c[0], c[2], c[1]) })
            {
                if (t > 0 && t < bestT)
                {
                    best = m;
                    bestT = t;
                }
            }
        }
        return (best, bestT);
    }

    // the held drag: the decal follows the aim over any face (turned again when the face points another way)
    void DragDecal(MapMarker m)
    {
        if (!_hasSel) return;
        Vector3 p = Spot;   // Object snap
        bool turn = Vector3.Dot(DecalMesher.Normal(m), _hitNormal.Normalized()) < 0.99f;
        if (!turn && (p - MarkerPos(m)).LengthSquared < 1e-6f) return;
        (m.X, m.Y, m.Z) = (p.X, p.Y, p.Z);
        if (turn) FaceDecal(m, _hitNormal);
        _markerVersion++;
    }

    // the picked panel's rows for a decal (PickedProps)
    void DecalProps(List<PropRow> rows, MapMarker m)
    {
        rows.Add(new("Picture", DecalTexName(m), PropKind.Step));
        rows.Add(new("Use the paint texture", PaintName, PropKind.Button));
        rows.Add(new("Width", $"{m.SX:0.##}", PropKind.Step));
        rows.Add(new("Height", $"{m.SY:0.##}", PropKind.Step));
        rows.Add(new("Turn", Degrees(m.Roll), PropKind.Step));
        rows.Add(new("Fit the picture's shape", "height from the width", PropKind.Button));
    }

    // a < > on a decal's row; false = not a decal row
    bool StepDecal(MapMarker m, string label, int dir)
    {
        switch (label)
        {
        case "Picture":
        {
            if (_textures == null || _textures.Browse.Count == 0) return true;
            // every library texture in browse order (the Decals set first), the height kept to the new picture's shape
            List<int> ids = _textures.Browse.Where(e => e.Category == TextureLibrary.Category.Decals)
                .Concat(_textures.Browse.Where(e => e.Category != TextureLibrary.Category.Decals)).Select(e => e.Id).ToList();
            int k = ids.IndexOf(m.Tex);
            m.Tex = ids[((k < 0 ? 0 : k) + dir + ids.Count) % ids.Count];
            if (_textures.Get(m.Tex) is { } e) m.SY = DecalHeight(e, m.SX);
            return true;
        }
        case "Width":
        {
            float w = Math.Clamp(StepShapeSize(m.SX, dir), DecalMesher.MinSize, DecalMesher.MaxSize);
            m.SY = Math.Clamp(m.SY * w / m.SX, DecalMesher.MinSize, DecalMesher.MaxSize);   // it grows as a whole
            m.SX = w;
            return true;
        }
        case "Height": m.SY = Math.Clamp(StepShapeSize(m.SY, dir), DecalMesher.MinSize, DecalMesher.MaxSize); return true;
        case "Turn": m.Roll = StepAngle(m.Roll, dir); return true;
        }
        return false;
    }

    // the picked decal's Button rows; false = not a decal button
    bool PressDecal(MapMarker m, string label)
    {
        if (m.Kind != MapMarker.Decal || label is not ("Use the paint texture" or "Fit the picture's shape")) return false;
        TextureLibrary.Entry? e = _textures?.Get(label == "Use the paint texture" ? _paintTex : m.Tex);
        if (e == null)
        {
            Say(label == "Use the paint texture" ? "the paint texture is auto or the checker: pick a real one first" : "that decal's picture isn't loaded");
            return true;
        }
        (byte[]? before, long v) = BeginEdit(false);
        m.Tex = e.Id;
        m.SY = DecalHeight(e, m.SX);
        _markerVersion++;
        EndEdit(before, v, false, "decal picture");
        Say($"the decal shows {e.Name}");
        return true;
    }

    // its outline, a little out from the face
    static void DecalBoxLines(List<float> lines, MapMarker m, Vector3 c, float grow)
    {
        Vector3[] k = DecalMesher.Corners(m);
        Vector3 mid = (k[0] + k[2]) / 2, n = DecalMesher.Normal(m) * 0.02f;
        for (int i = 0; i < 4; i++)
        {
            Vector3 a = k[i] + (k[i] - mid).Normalized() * grow + n, b = k[(i + 1) % 4] + (k[(i + 1) % 4] - mid).Normalized() * grow + n;
            Line(lines, a, b, c);
        }
    }

    // a decal's place in the remesh key (ShapeKey)
    static void DecalKey(ref HashCode h, MapMarker m)
    {
        h.Add(m.X); h.Add(m.Y); h.Add(m.Z); h.Add(m.Yaw); h.Add(m.Pitch); h.Add(m.Roll); h.Add(m.SX); h.Add(m.SY); h.Add(m.Tex);
    }

    // ---- texture nudge on block faces ----

    // Alt+arrows: shift (du, dv texels); Alt+, / Alt+.: turn a quarter; Alt+Home: put back. The aimed face of the grid cell.
    void NudgeFace(int du, int dv, int turn, bool reset)
    {
        if (_hasSel && _selShape?.IsSolid == true)
        {
            NudgeSolidFace(du, dv, turn, reset);   // B4: a free solid's face has its own nudge (Solid.cs)
            return;
        }
        if (!_hasSel || _selShape != null)
        {
            Say(_selShape != null ? "a shape takes its texture whole: nudge block faces or a free solid's faces" : "aim at a block face to nudge its texture");
            return;
        }
        int g = Grids[_gridIndex];
        int su = 0, sv = 0, q = 0;
        bool got = false;
        (byte[]? before, long v) = BeginEdit(false);
        bool ok = _world.UvCell(_selCell, g, _selAxis, _selSide, (uv, f) =>
        {
            if (reset) uv[f * 3] = uv[f * 3 + 1] = uv[f * 3 + 2] = 0;
            else
            {
                uv[f * 3] = (byte)(uv[f * 3] + du);
                uv[f * 3 + 1] = (byte)(uv[f * 3 + 1] + dv);
                uv[f * 3 + 2] = (byte)((uv[f * 3 + 2] + turn) & 3);
            }
            if (got) return;
            got = true;
            (su, sv, q) = ((sbyte)uv[f * 3], (sbyte)uv[f * 3 + 1], uv[f * 3 + 2] & 3);
        });
        EndEdit(before, v, false, reset ? "texture nudge reset" : "texture nudge");
        if (!ok)
        {
            Say("no block face there");
            return;
        }
        Remesh();
        Say(reset ? "this face: its texture is back in place"
            : $"this face: texture shifted {su}, {sv} texels, turned {q * 90} deg   (Alt+arrows shift, Alt+, / . turn, Alt+Home resets)", 5);
    }
}
