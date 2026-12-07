using OpenTK.Mathematics;

namespace MphRead
{
    // recomp: the campaign host's third-person view. A world offset from the main player's camera that MphRead draws
    // from -- view matrix, camera position (billboards, sky) and the culling frustum -- while the player's own camera,
    // aim and logic stay first person. Zero (the default) changes nothing.
    public partial class Scene
    {
        public Vector3 HostCameraOffset { get; set; }

        // recomp (12-01, owner's Head Shot replay: "the morph tunnels are for some reason hidden and covered up"): the eye of
        // the seat a render-only camera (HostView) watches from behind, or null. The force-field ("pmag") doorways fade by
        // their distance from the eye and the draw walk stops at an opaque one; measured from a camera pulled back behind
        // the eye they stayed opaque at a tunnel mouth the hunter stood in (owner 2026-11-12: nothing culled because the
        // view sits farther back). RoomEntity.HostPortalEye; HostCameraOffset's camera uses the eye by itself
        public Vector3? HostPortalEye { get; set; }
    }
}
