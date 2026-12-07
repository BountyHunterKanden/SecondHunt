namespace MphRead.Entities
{
    // recomp: the Guardian as a multiplayer pick (SecondHunt issue 16, 2026-12-03). The game has it as hunter 7 with its
    // own model, clips and PlayerValues (its alt-form values too, close to Samus's ball with its own tuning) and loads
    // Samus's morph ball for it (Metadata.HunterModels), but never lets it switch forms (TrySwitchForms: "todo: playable
    // Guardian"). Host-guarded: off unless the match host turns it on (MatchStart), so the campaign's Guardians and
    // replays recorded before it stay as they were.
    public partial class PlayerEntity
    {
        public static bool HostGuardianAltForm { get; set; }

        // a Guardian that can't morph: the campaign's, or a match's before HostGuardianAltForm (vanilla); the alt-form
        // gates (TrySwitchForms, PlayerAi's alt-form nodes, the tunnel roll) all ask this
        public bool GuardianNoAlt => Hunter == Hunter.Guardian && !(HostGuardianAltForm && GameState.Multiplayer);
    }
}
