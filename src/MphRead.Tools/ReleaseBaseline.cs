// The rows RECOMP SETTINGS showed in a PUBLIC build of a past release, with the last release that showed each.
// -releasegatestest fails when a public build stops showing one of them (owner 2026-12-10: "nothing regresses or goes
// back unless i specifically say to do so"), unless ReleaseGatesTest.Renamed or .PulledByOwner covers it.
// The LastRelease rows come from "-releasegatestest labels" (a public build on the PC's ROM tree, default settings), run
// on the release's source right after it is tagged: docs/RELEASE.md section 5, check 0. The older rows are the ones that
// left public builds in earlier releases, found by comparing every source/ tag (2026-12-10). Not covered: rows that only
// show with a controller, gyro or touch screen attached, and 0.3.8's LOOK INVERT / RESET TO DEFAULTS (now INVERT Y / X
// and one reset per section, checked by hand 2026-12-10).
namespace MphRead
{
    public static class ReleaseBaseline
    {
        public const string LastRelease = "v0.6.2-beta";
        public static readonly (string Label, string LastPublicIn)[] EverPublicRows =
        {
            ("menu\nart", "v0.6.2-beta"),
            ("arena\nbackground", "v0.6.2-beta"),
            ("second hunt\nlogo", "v0.6.2-beta"),
            ("holiday\nmode", "v0.6.2-beta"),
            ("death", "v0.6.2-beta"),
            ("vanilla\norbs", "v0.6.2-beta"),
            ("line\nart", "v0.6.2-beta"),
            ("texture\nfilter", "v0.6.2-beta"),
            ("sfx\nvolume", "v0.6.2-beta"),
            ("music\nvolume", "v0.6.2-beta"),
            ("voice\nvolume", "v0.6.2-beta"),
            ("music\nquality", "v0.6.2-beta"),
            ("match\nmusic", "v0.6.2-beta"),
            ("menu\nmusic", "v0.6.2-beta"),
            ("music\npicker", "v0.6.2-beta"),
            ("import\ngames", "v0.6.2-beta"),
            ("samus\nsuit", "v0.6.2-beta"),
            ("camera", "v0.6.2-beta"),
            ("camera\nside", "v0.6.2-beta"),
            ("match\ncamera", "v0.6.2-beta"),
            ("map\nlook", "v0.6.2-beta"),
            ("logbook\nscans", "v0.6.2-beta"),
            ("alt form\nhop", "v0.6.2-beta"),
            ("import/export\nds save", "v0.6.2-beta"),
            ("customize\nhud", "v0.6.2-beta"),
            ("campaign\nradar", "v0.6.2-beta"),
            ("radar\npickups", "v0.6.2-beta"),
            ("hud\nsway", "v0.6.2-beta"),
            ("screen\nshake", "v0.6.2-beta"),
            ("shot\nindicator", "v0.6.2-beta"),
            ("field of\nview", "v0.6.2-beta"),
            ("aim\nview", "v0.6.2-beta"),
            ("controls", "v0.6.2-beta"),
            ("rumble", "v0.6.2-beta"),
            ("gyro\naim", "v0.6.2-beta"),
            ("gyro\nspeed", "v0.6.2-beta"),
            ("reset\ngyro speed", "v0.6.2-beta"),
            ("gyro\naxis", "v0.6.2-beta"),
            ("gyro y\nspeed", "v0.6.2-beta"),
            ("invert gyro\npitch", "v0.6.2-beta"),
            ("invert gyro\nyaw", "v0.6.2-beta"),
            ("gyro\ndeadband", "v0.6.2-beta"),
            ("gyro\nsmoothing", "v0.6.2-beta"),
            ("gyro\nacceleration", "v0.6.2-beta"),
            ("imperialist\ngyro speed", "v0.6.2-beta"),
            ("auto imp\ngyro", "v0.6.2-beta"),
            ("touch\ncontrols", "v0.6.2-beta"),
            ("touch\naim", "v0.6.2-beta"),
            ("touch aim\nspeed", "v0.6.2-beta"),
            ("touch aim\ny speed", "v0.6.2-beta"),
            ("imperialist\ntouch speed", "v0.6.2-beta"),
            ("auto imp\ntouch", "v0.6.2-beta"),
            ("touch invert\ny", "v0.6.2-beta"),
            ("touch invert\nx", "v0.6.2-beta"),
            ("aim while\nfiring", "v0.6.2-beta"),
            ("record\nreplays", "v0.6.2-beta"),
            ("prepare\nreplays", "v0.6.2-beta"),
            ("unlocks", "v0.6.2-beta"),
            ("show ip\naddress", "v0.6.2-beta"),
            ("show\nname", "v0.6.2-beta"),
            ("show friend\ncode", "v0.6.2-beta"),
            ("credits", "v0.6.2-beta"),
            ("crash\nlog", "v0.6.2-beta"),
            ("share\nlog", "v0.6.2-beta"),
            ("friend\nreplays", "v0.6.2-beta"),
            ("update\nalerts", "v0.6.2-beta"),
            ("skip boot\nlogos", "v0.6.2-beta"),
            ("updates", "v0.6.2-beta"),
            ("song\nlist", "v0.5.1-beta"),
            ("map\nmode", "v0.4.5-beta"),
            ("menu\nscreens", "v0.3.8-beta"),
            ("smooth\nmenus", "v0.3.8-beta"),
            ("music", "v0.2.2-beta"),
        };
    }
}
