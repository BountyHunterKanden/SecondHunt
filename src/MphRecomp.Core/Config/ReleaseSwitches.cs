namespace MphRecomp.Config
{
    // Features in the dev tree that a public build leaves out, for the ones whose code lives where MphRead.Tools'
    // -releasegatestest can't reach it (the App project). Each is read by the feature's own code. 0.6.0-beta prep, 2026-12-03:
    // the owner's OUT list for the Wave 1b carve-out.
    public static class ReleaseSwitches
    {
        // the refresh-locked game clock (App FramePacing.cs): every build since the owner's 2026-12-06 "Yes, all three" (public
        // 0.5.3's real clock showed each 60 Hz step for 1 or 3 refreshes at 120 Hz: an 8-bot Mining Plaza judder). Smooth
        // frames and the Android top-refresh ask stay dev only (issue 13, paused 2026-12-03): a public build asks as 0.5.3 did
        // and only reads the refresh it gets (DisplayRefresh.Ask askMode false)
        public static bool PacedClock => true;

        // replay clips + theater, issue 18 (2026-12-03, not yet owner-tested): CLIP / SAVE CLIP and the DIRECTOR row on the
        // replay bar (App MatchReplay.cs, MatchReplay.Director.cs)
        public static bool ReplayClips => !RecompSettings.PublicBuild;

        // R7 video export (2026-12-03, owner's gallery check open): EXPORT on the replay bar and the DIRECTOR row
        // (App MatchReplay.Export.cs)
        public static bool ReplayExport => !RecompSettings.PublicBuild;

        // Guardians playable in multiplayer, issue 16 (2026-12-03, not yet owner-tested): the GUARDIAN seat and bot, and
        // the campaign's GUARDIAN SKINS row (a public build plays a Guardian seat as Samus, as EXTRA CHARACTERS off does)
        public static bool GuardiansInMatches => !RecompSettings.PublicBuild;
    }
}
