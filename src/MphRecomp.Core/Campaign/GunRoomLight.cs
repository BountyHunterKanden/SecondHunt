using MphRead;
using OpenTK.Mathematics;

namespace MphRecomp.Campaign
{
    // The room's light on an imported Prime cannon: Prime lights its gun with the area's own ambient and lights through the
    // material's GX colour channel, so the hull AND the shine over it take them. Here the channel takes the two lights
    // MphRead lights the player with (PlayerEntity.HostLights: the room's, eased towards the light volumes it walks
    // through), brought to the level Prime's rooms light its cannon at. That level matters: the shine's strength hardly
    // follows the light (0.27 + 0.27 x light), so under MPH's far brighter lights the hull drowned it. Luma, middle of
    // each set: Prime's areas (every area light list on the disc, 2219 spots) ambient 0.095, the four strongest lights
    // 0.356 together; MPH's 114 rooms 1.105 for the two lights together (-guntest roomlight prints ours). One factor for
    // every room, so a bright room still beats a dark one, and the ambient never under the middle of Prime's. GxShader
    // wants the directions in camera space, towards the light.
    // Prime 2's and 3's cannons take their own games' levels, measured the same way (2026-12-26). Echoes: lights 0.437; most of
    // its rooms have no ambient light at all (its middle is 0, drawn as black), so the ambient here is the mean, 0.045.
    // Corruption: ambient 0.061, lights 0.809.
    public sealed class GunRoomLight
    {
        // the cannon's game: "mp1" (and any other), "mp2", "mp3"
        public string Game = "mp1";
        public Vector3 Ambient;
        public int Count = 2; // 3 with the charge's own light (Charge)
        public readonly float[] Dir = new float[12], Col = new float[12];
        // Prime's rooms are dim on the screen as well, so a cannon lit to Prime's level is too dark for MPH's rooms: there its
        // finished picture is raised by how much brighter those rooms look (median luma of the ground by the player, in the app,
        // 0-255: eleven MPH arenas 78; nine of Retro's own rooms 48.5, and Prime 1's three alone the same). In a room that is
        // Retro's own it stays as it is. The whole picture, so hull, shine and lights keep Prime's balance.
        public const float MphPicture = 78f / 48.5f;
        // Corruption's lights are over twice Prime 1's, and there is no room of its own here to measure the picture by: as it is.
        public static float Exposure(string? room, string game = "mp1")
            => game == "mp3" || room != null && Arenas.EchoesArena.IsEchoesRoom(room) ? 1 : MphPicture;

        const float MphRoom = 1.105f, Colour = 0.85f;
        (float Ambient, float Lights) Level => Game switch { "mp2" => (0.045f, 0.437f), "mp3" => (0.061f, 0.809f), _ => (0.095f, 0.356f) };
        float _facing;

        static float Luma(Vector3 c) => c.X * 0.299f + c.Y * 0.587f + c.Z * 0.114f;
        static Vector3 Soft(Vector3 c) => Vector3.Lerp(new Vector3(Luma(c)), c, Colour);

        public void Set(LightInfo l, in Matrix4 view)
        {
            Vector3 c0 = Soft(l.Light1Color), c1 = Soft(l.Light2Color);
            (float floor, float lights) = Level;
            _facing = lights / MphRoom;
            Ambient = (c0 + c1) * (floor / MphRoom);
            float have = Luma(Ambient);
            if (have < floor) Ambient = have > 0.02f * (floor / 0.095f) ? Ambient * (floor / have) : new Vector3(floor);
            Put(0, l.Light1Vector, c0, view);
            Put(1, l.Light2Vector, c1, view);
            Count = 2;
        }

        // the charge effect's own light on the gun (Prime's "GunLite"), a third light over the room's two: a point light, placed
        // by GunPrograms.GunVert's uGunPt; its colour already times the charge
        public void Charge(Vector3 colour)
        {
            if (colour == Vector3.Zero) return;
            (Dir[6], Dir[7], Dir[8]) = (0, 0, 1);
            (Col[6], Col[7], Col[8]) = (colour.X, colour.Y, colour.Z);
            Count = 3;
        }

        void Put(int i, Vector3 travels, Vector3 c, in Matrix4 view)
        {
            Vector3 d = Vector3.TransformVector(-travels, view);
            if (d.LengthSquared > 1e-6f) d.Normalize(); else c = Vector3.Zero;
            (Dir[i * 3], Dir[i * 3 + 1], Dir[i * 3 + 2]) = (d.X, d.Y, d.Z);
            (Col[i * 3], Col[i * 3 + 1], Col[i * 3 + 2]) = (c.X * _facing, c.Y * _facing, c.Z * _facing);
        }
    }
}
