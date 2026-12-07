using System;
using System.Collections.Generic;
using MphRead;
using MphRecomp.Config;

namespace MphRecomp.App;

// UNDO / REDO (owner 2026-11-30: "an undo and redo function to both" editors). One step per finished change, as a design
// editor counts them: a whole drag, a whole pinch, a SIZE / OPACITY slide, a held MOVE arrow or D-pad run, a style pick,
// HIDE, RESET, a HUD SETTINGS change, a reticle change. A change counts once the input has been still for HistSettle
// seconds and nothing is held (so a held arrow's 40 pixel steps are one step, not 40). Each step keeps the whole state
// (every hunter's profiles + the helmet / visor percents), so an undo also brings back what another hunter's page changed.
// Kept while the editor is open (a hunter or mode switch keeps it, a TRY IT run too: Spot); SAVE doesn't clear it;
// leaving drops it.
internal sealed partial class HudEditor
{
    const int HistMax = 100;
    const double HistSettle = 0.35;

    internal readonly record struct HistState(HudProfiles Profiles, int Helmet, int Visor);

    readonly List<HistState> _undo = new(), _redo = new();
    HistState _histNow;
    string _histPrint = "";
    bool _histStarted, _histDirty;
    double _histTouchedAt;

    string HistKey() => _layout.Profiles.Fingerprint() + "|" + ScreenPercent(HudLayout.Helmet) + "|" + ScreenPercent(HudLayout.Visor);

    HistState HistTake() => new(_layout.Profiles.Copy(), ScreenPercent(HudLayout.Helmet), ScreenPercent(HudLayout.Visor));

    // any input: a change may follow (the state is only compared once the input settles: the fingerprint isn't free)
    void Touched()
    {
        _histDirty = true;
        _histTouchedAt = _clock.Elapsed.TotalSeconds;
    }

    // each frame (Draw): a settled change becomes one undo step
    void HistoryStep(double now)
    {
        if (!_histStarted)
        {
            _histStarted = true;
            _histNow = HistTake();
            _histPrint = HistKey();
        }
        if (!_histDirty) return;
        bool held = _drag is Drag.Pending or Drag.Element or Drag.Resize or Drag.Size or Drag.Opacity
            || (_drag == Drag.Button && NudgeDir(_button) != null) || _pinching || now - _stickAt < 0.3;
        if (held || now - _histTouchedAt < HistSettle) return;
        HistFlush();
    }

    // the state now against the last step: a new step if it changed (UNDO / REDO flush first, so a change made a moment
    // ago is what they undo)
    void HistFlush()
    {
        _histDirty = false;
        if (!_histStarted) return;
        string key = HistKey();
        if (key == _histPrint) return;
        _undo.Add(_histNow);
        if (_undo.Count > HistMax) _undo.RemoveAt(0);
        _redo.Clear();
        _histNow = HistTake();
        _histPrint = key;
    }

    bool CanUndo => _undo.Count > 0 || (_histDirty && _histStarted);
    bool CanRedo => _redo.Count > 0;

    void Undo()
    {
        HistFlush();
        if (_undo.Count == 0)
        {
            Toast("NOTHING TO UNDO");
            return;
        }
        _redo.Add(_histNow);
        HistState back = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        HistRestore(back);
        Toast("UNDONE");
    }

    void Redo()
    {
        HistFlush();
        if (_redo.Count == 0)
        {
            Toast("NOTHING TO REDO");
            return;
        }
        _undo.Add(_histNow);
        HistState on = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        HistRestore(on);
        Toast("REDONE");
    }

    // (the kept copy stays untouched: the HUD gets a copy of it)
    void HistRestore(HistState s)
    {
        _drag = Drag.None;
        _layout.Profiles = s.Profiles.Copy();
        ScreenEdit(HudLayout.Helmet, s.Helmet);
        ScreenEdit(HudLayout.Visor, s.Visor);
        _layout.Resolve();
        SyncScreenParts();
        _histNow = s;
        _histPrint = HistKey();
        _histDirty = false;
        _exitArmedUntil = 0;
    }

    // dev test (MPH_DEV_MENUHUD=undo:<id>): nudge 5 right, then undo, then redo, logging the part's top left each time
    void DevUndoTest(string id)
    {
        _selected = id;
        float Left() => _layout.Drawn(id).Left;
        float a = Left();
        for (int i = 0; i < 5; i++) Nudge(1, 0, 1);
        Touched();
        float b = Left();
        Undo();
        float c = Left();
        Redo();
        float d = Left();
        Undo();
        float e = Left();
        Log.Info("MPHHud", $"dev undo {id}: start {a:0.##}, moved {b:0.##}, undo {c:0.##}, redo {d:0.##}, undo {e:0.##} (steps {_undo.Count}/{_redo.Count})");
    }
}
