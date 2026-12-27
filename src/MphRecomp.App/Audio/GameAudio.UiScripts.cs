namespace MphRecomp.App;

// The menus' sound scripts on the mixer's own clock. A button press is not one sample but a run of short notes (BEGIN GAME:
// 12 of them, 17 to 33 ms apart; the confirm: 4). The screen's steps used to start each note, so a note waited for the next
// picture and the run was only as even as the pictures were, and a start's own work (the room load's collection, the queue
// going deep for it: GameAudio.Ahead.cs) opened a gap in the middle of it. Stepped here, by the samples the mixer has
// written, the notes are right to a mixer chunk (4 ms) whatever the screen, a collection or the queue does, and the first
// one starts with the next chunk instead of the next picture. The game's own scripts stay on the game's steps.
internal sealed partial class GameSfxPlayer
{
    float _uiScriptRate = 30; // inside PlayUi: Instance.ScriptRate

    static bool MixerSteps(Instance inst) => inst.Ui && inst.Script != null;

    // under _lock, before a chunk is mixed (menuOnly: as MixVoices, the game's own wait)
    void StepUiScripts(int frames, bool menuOnly)
    {
        float time = (float)frames / _mixRate;
        for (int i = 0; i < _instances.Count; i++)
        {
            Instance inst = _instances[i];
            // (a removed one leaves the list in Update, with the rest)
            if (inst.Removed || !MixerSteps(inst) || (menuOnly && !inst.Menu)) continue;
            UpdateScript(inst, time);
        }
    }
}
