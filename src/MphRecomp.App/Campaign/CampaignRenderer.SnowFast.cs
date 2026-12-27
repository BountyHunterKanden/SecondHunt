using OpenTK.Mathematics;

namespace MphRecomp.App;

// The falling snow's flakes, cheaper on the CPU (12-11 perf review: Phendrana Shorelines' snow took 1.3-1.8 ms of the
// Odin's GL thread a frame and HOLIDAY MODE's ~1.0-1.4 ms in every room, most of it on flakes nobody sees). Both loops
// (DrawPrime1Snow, DrawHolidaySnow) projected four corners for every flake in the half space ahead of the camera, after
// a roof / sky-map lookup. Now a flake's centre is projected once; one that lies whole outside the screen is dropped
// before the lookup (the GPU clipped it away anyway, so the picture is the same), and a kept one's corners are the
// centre plus or minus the two corner offsets projected once a frame (the projection is linear). perfoff snowfast:
// the loops as before.
internal sealed partial class CampaignRenderer
{
    Vector4 _snCx, _snCy;
    float _snMx, _snMy, _snMw;

    // this frame's corner offsets (ax, ay: half a flake along the camera's right and up) in clip space
    void SnowAxes(in Matrix4 vp, Vector3 ax, Vector3 ay)
    {
        var hx = new Vector4(ax, 0);
        var hy = new Vector4(ay, 0);
        Vector4.TransformRow(in hx, in vp, out _snCx);
        Vector4.TransformRow(in hy, in vp, out _snCy);
        _snMx = System.MathF.Abs(_snCx.X) + System.MathF.Abs(_snCy.X);
        _snMy = System.MathF.Abs(_snCx.Y) + System.MathF.Abs(_snCy.Y);
        _snMw = System.MathF.Abs(_snCx.W) + System.MathF.Abs(_snCy.W);
    }

    // the flake's centre in clip space; false: all four corners are past one side of the screen
    bool SnowInView(in Matrix4 vp, Vector3 at, out Vector4 c)
    {
        c = FxClip(vp, at);
        float w = c.W + _snMw;
        return !(c.X - _snMx > w || c.X + _snMx < -w || c.Y - _snMy > w || c.Y + _snMy < -w);
    }

    // its two triangles, as Quad writes them (top left, top right, bottom left; bottom left, top right, bottom right)
    void SnowQuad(ref int n, Vector4 c, float alpha)
    {
        if ((n + 6) * 10 > _fxVerts.Length) System.Array.Resize(ref _fxVerts, _fxVerts.Length * 2);
        var col = new Vector4(1, 1, 1, alpha);
        Vector4 tl = c - _snCx + _snCy, tr = c + _snCx + _snCy, bl = c - _snCx - _snCy, br = c + _snCx - _snCy;
        VertAt(ref n, tl, (0, 0), col); VertAt(ref n, tr, (1, 0), col); VertAt(ref n, bl, (0, 1), col);
        VertAt(ref n, bl, (0, 1), col); VertAt(ref n, tr, (1, 0), col); VertAt(ref n, br, (1, 1), col);
    }
}
