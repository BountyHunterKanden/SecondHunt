using System;
using System.Collections.Generic;
using System.Linq;
using MphRecomp.Arenas.Editor;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// Lighting (owner 2026-10-30: "lighting objects from campaign and lighting in general as a tool"). O puts a light 1.5 units
// off the aimed face in the chosen colour and reach (Shift+O: the next colour); X deletes it. The LIGHTING menu sets the
// room light, the sun, its colour and direction. The light is baked into the corners' colours (MapLighting), here and in
// the compiled arena, and each placed light also goes into the arena as a LIGHT SOURCE entity.
public sealed partial class MapEditorScreen
{
    int _lightColor, _lightRadius = Array.IndexOf(MapLighting.Radii, MapLighting.DefaultRadius);
    int _lightKey;
    int _lightType, _lightCone = Array.IndexOf(MapLighting.Cones, MapLighting.DefaultCone);   // what O places next (LIGHTING menu)
    const int LightMax = 32;

    // a room light / sun change: saved with the map (like lava damage, not undoable), relit next frame
    void LightChanged(string what)
    {
        _settingsDirty = true;
        Say(what);
    }

    // relight when the light changed but the blocks didn't (a light placed, deleted or undone; a LIGHTING setting)
    void CheckLight()
    {
        if (MapLighting.From(_doc).Key() == _lightKey) return;
        _meshedVersion = int.MinValue;
        Remesh();
    }

    void PlaceLight()
    {
        if (!_hasSel)
        {
            Say("lights: aim at a floor, wall or ceiling and press O");
            return;
        }
        if (_doc.Markers.Count(m => m.Kind == MapMarker.Light) >= LightMax)
        {
            Say($"that's the most lights a map can have ({LightMax}); X deletes one");
            return;
        }
        var n = Vector3.Zero;
        n[_selAxis] = _selSide == 1 ? 1 : -1;
        Vector3 p = Spot + n * 1.5f;   // Object snap
        if (_doc.Markers.Any(m => m.Kind == MapMarker.Light && (MarkerPos(m) - p).Length < 1))
        {
            Say("there's a light there already (X deletes it)");
            return;
        }
        // a spot shines away from the wall or ceiling it was put on (one on a floor would light only the sky: it shines the
        // way the camera looks, a little down); a sun light the way the camera looks, half way down
        (float yaw, float pitch) = _lightType == MapLighting.SunType ? (_yaw, -50 * MathF.PI / 180)
            : n.Y > 0.7f ? (_yaw, -20 * MathF.PI / 180) : MapLighting.AimOf(n, _yaw);
        (byte[]? before, long v) = BeginEdit(false);
        _doc.Markers.Add(new MapMarker
        {
            Kind = MapMarker.Light, ItemType = _lightColor, Radius = MapLighting.Radii[_lightRadius], X = p.X, Y = p.Y, Z = p.Z,
            LightType = _lightType, Yaw = _lightType == MapLighting.PointType ? 0 : yaw, Pitch = _lightType == MapLighting.PointType ? 0 : pitch,
            Cone = _lightType == MapLighting.SpotType ? MapLighting.Cones[_lightCone] : 0,
        });
        _markerVersion++;
        EndEdit(before, v, false, "place a light");
        string kind = MapLighting.Types[_lightType].ToLowerInvariant();
        string name = _lightType == MapLighting.SunType
            ? $"{MapLighting.Colors[_lightColor].Name} directional light placed (lights the whole map from one way: pick it to aim it)"
            : $"{MapLighting.Colors[_lightColor].Name} {kind} light placed (reaches {MapLighting.Radii[_lightRadius]:0} units"
              + (_lightType == MapLighting.SpotType ? ", pick it to aim it)" : ")");
        Say(_doc.RoomLight <= 1 ? $"{name} - lights show best in a dim room: LIGHTING > Room light" : name, 5);
    }

    // a click while aiming a light: it shines at the aimed point (a sun light: that way, from wherever it hangs)
    void AimLightAt(MapMarker m)
    {
        if (!_hasSel)
        {
            Say("aim at a floor, wall or ceiling and click: the light shines at it");
            return;
        }
        Vector3 to = _hitPoint - MarkerPos(m);
        if (to.Length < 0.3f)
        {
            Say("that's where the light is: click something further off");
            return;
        }
        (byte[]? before, long v) = BeginEdit(false);
        (m.Yaw, m.Pitch) = MapLighting.AimOf(to, m.Yaw);
        if (MapLighting.TypeOf(m) == MapLighting.PointType) m.LightType = MapLighting.SpotType;   // aiming a point light makes it a spot
        _markerVersion++;
        EndEdit(before, v, false, "aim a light");
        Say($"the light shines {Facing(m.Yaw)}, {AimTilt(m.Pitch)} (click again to re-aim, Esc = done)");
    }

    // a light shining along the camera's look
    void AimLightLikeCamera(MapMarker m)
    {
        m.Yaw = (_yaw % MathF.Tau + MathF.Tau) % MathF.Tau;
        m.Pitch = _pitch;
        if (MapLighting.TypeOf(m) == MapLighting.PointType) m.LightType = MapLighting.SpotType;
    }

    static string AimTilt(float pitch)
    {
        int deg = (int)MathF.Round(pitch * 180 / MathF.PI);
        return deg == 0 ? "level" : deg <= -89 ? "straight down" : deg >= 89 ? "straight up" : deg < 0 ? $"{-deg} deg down" : $"{deg} deg up";
    }

    // a light: a small star in its colour, and a thin line back to the face it hangs off; a spot or sun light: a line the
    // way it shines (a sun's with an arrow head)
    void LightMarkLines(List<float> lines, MapMarker m)
    {
        Vector3 p = MarkerPos(m), c = MapLighting.ColorOf(m.ItemType);
        const float s = 0.35f, d = 0.25f;
        int type = MapLighting.TypeOf(m);
        if (type != MapLighting.PointType)
        {
            Vector3 dir = Vector3.Normalize(MapLighting.DirOf(m)), tip = p + dir * (type == MapLighting.SunType ? 1.6f : 1.1f);
            Line(lines, p, tip, c);
            if (type == MapLighting.SunType)
            {
                Vector3 side = Vector3.Normalize(Vector3.Cross(dir, MathF.Abs(dir.Y) > 0.9f ? Vector3.UnitX : Vector3.UnitY)) * 0.25f;
                Line(lines, tip, tip - dir * 0.4f + side, c);
                Line(lines, tip, tip - dir * 0.4f - side, c);
            }
        }
        Line(lines, p - Vector3.UnitX * s, p + Vector3.UnitX * s, c);
        Line(lines, p - Vector3.UnitY * s, p + Vector3.UnitY * s, c);
        Line(lines, p - Vector3.UnitZ * s, p + Vector3.UnitZ * s, c);
        Line(lines, p + new Vector3(-d, -d, -d), p + new Vector3(d, d, d), c);
        Line(lines, p + new Vector3(-d, -d, d), p + new Vector3(d, d, -d), c);
        Line(lines, p + new Vector3(d, -d, -d), p + new Vector3(-d, d, d), c);
        Line(lines, p + new Vector3(d, -d, d), p + new Vector3(-d, d, -d), c);
    }
}
