using System;
using System.Collections.Generic;
using MphRead;
using MphRead.Formats;
using OpenTK.Mathematics;

namespace MphRecomp.Arenas.Editor
{
    // map version 9: the map's sky (docs/MAP_EDITOR.md, THE SKY). Hunters' skies are no special system: they're big textured
    // shapes inside each room's own model, fixed in the world. A map picks one of those by name; the editor and PLAY read
    // the room from the player's own imported files (like block textures) and draw only these nodes, moved onto the map.
    // Nothing of the sky is copied into the map or shipped. NONE = the plain clear colour.
    public static class MapSkies
    {
        public readonly record struct Sky(string Name, string Room, string[] Nodes);

        public static readonly Sky[] All =
        {
            new("NONE", "", Array.Empty<string>()),
            new("HARVESTER", "MP2 HARVESTER", new[] { "sky6", "sky7", "sky8", "sky10", "sun2", "sun3" }),
            // Combat Hall: skyLayer0 / skyLayer3 and skyLayer01 / skyLayer04 are the same layers twice (RoomEntity's node pairs)
            new("COMBAT HALL", "MP3 PROVING GROUND", new[] { "skyLayer0", "skyLayer01" }),
            new("ELDER PASSAGE", "MP4 HIGHGROUND - EXPANDED", new[] { "skyLayer1", "skyLayer2", "skyLayer3", "skyLayer02", "skyLayer03", "skyLayer04" }),
            new("COMPRESSION CHAMBER", "MP5 FUEL SLUICE", new[] { "pPlane1", "sun2", "sun3" }),
            new("HEAD SHOT", "MP6 HEADSHOT", new[] { "pCylinder4", "pCylinder5", "sun2", "sun3" }),
            new("WEAPONS COMPLEX", "MP8 FIRE CONTROL", new[] { "pPlane1", "pPlane2", "pPlane3", "pPlane4", "pPlane4_1", "sky_1", "sky_2",
                "sun2", "sun3", "sun4", "sun5", "sun6", "sun7", "sun8", "sun9" }),
            new("INCUBATION VAULT", "MP10 OVERLOAD", new[] { "sky", "sky1" }),
            new("SIC TRANSIT", "MP12 SIC TRANSIT", new[] { "skymain", "skymain1", "skyC", "skyC1" }),
            new("FUEL STACK", "MP13 ACCELERATOR", new[] { "pPlane1", "pPlane3", "pPlane4", "pPlane5", "pPlane6",
                "sun2", "sun3", "sun4", "sun5", "sun6", "sun7", "sun8", "sun9" }),
            new("OUTER REACH", "MP14 OUTER REACH", new[] { "new_space:pCylinder4" }),
            new("FAULT LINE", "CTF1 FAULT LINE - EXPANDED", new[] { "mainSky", "mainSky1", "octoSky", "octoSky1", "chasmSky", "chasmSky1" }),
            new("TRANSFER LOCK", "AD1 TRANSFER LOCK BT", new[] { "startSky", "goalSky" }),
            new("COUNCIL CHAMBER", "AD2 MAGMA VENTS", new[] { "sky1", "sky2", "skyLayer1", "skyLayer02" }),
            new("ALINOS GATEWAY", "UNIT1_LAND", new[] { "skyLayer1", "skyLayer3" }),
            new("CELESTIAL GATEWAY", "UNIT2_LAND", new[] { "space1" }),
            new("VDO GATEWAY", "UNIT3_LAND", new[] { "pPlane1", "pPlane3", "sun2", "sun3" }),
            new("ARCTERRA GATEWAY", "UNIT4_LAND", new[] { "sky_main", "sky_main1" }),
        };

        public static Sky Get(int index) => All[Math.Clamp(index, 0, All.Length - 1)];

        // the sky's box in its own room (world units), from the named nodes' bounds; false when it's NONE or the room can't
        // be read (no import yet)
        public static bool TryBounds(Sky sky, out Vector3 min, out Vector3 max)
        {
            min = new Vector3(float.MaxValue);
            max = new Vector3(float.MinValue);
            if (sky.Nodes.Length == 0) return false;
            try
            {
                foreach (Node node in Read.GetRoomModelInstance(sky.Room).Model.Nodes)
                {
                    if (node.MeshCount == 0 || Array.IndexOf(sky.Nodes, node.Name) < 0) continue;
                    min = Vector3.ComponentMin(min, node.MinBounds);
                    max = Vector3.ComponentMax(max, node.MaxBounds);
                }
            }
            catch (Exception)
            {
                return false;
            }
            return min.X <= max.X;
        }

        // the move that puts the sky's middle over the map's middle (across); heights stay as in its room, so a horizon stays
        // a horizon, except that a sky whose bottom is above the map's lowest point comes down to it: vanilla walls hide the
        // strip under a sky's edge, an open map would show the plain colour there
        public static Vector3 Offset(Vector3 skyMin, Vector3 skyMax, Vector3 mapMin, Vector3 mapMax)
        {
            Vector3 sky = (skyMin + skyMax) / 2, map = (mapMin + mapMax) / 2;
            return new Vector3(map.X - sky.X, MathF.Min(0, mapMin.Y - skyMin.Y), map.Z - sky.Z);
        }

        // how far the camera has to see for the whole sky to draw from anywhere on the map
        public static float FarClip(Vector3 skyMin, Vector3 skyMax, Vector3 mapMin, Vector3 mapMax) =>
            (skyMax - skyMin).Length / 2 + (mapMax - mapMin).Length / 2 + 50;
    }
}
