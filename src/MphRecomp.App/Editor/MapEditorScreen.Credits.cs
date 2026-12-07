using System.Collections.Generic;
using System.Linq;
using MphRecomp.Arenas.Editor;

namespace MphRecomp.App;

// Map maker survey batch 3 (docs/MAP_EDITOR.md 10d): credits on publish. The public copy carries MapPublish.CreditsFor:
// the maker's own lines (typed here, FILE & PLAY > PUBLISH), then one line per imported file still in the map (with the
// file's own copyright / author when it has one: glTF asset.copyright, Collada contributor, a Quake worldspawn author),
// the game rooms its elements come from, and the maps it remixes.
public sealed partial class MapEditorScreen
{
    public const int CreditMax = 8, CreditChars = 80;

    public List<string> Credits => MapPublish.CreditsFor(_doc);

    public int OwnCredits => _doc.Credits?.Count ?? 0;

    // the PUBLISH rows: the typed line, or how many credits the public copy will carry
    public string CreditSummary
    {
        get
        {
            List<string> all = Credits;
            int own = OwnCredits;
            return all.Count == 0 ? "none yet" : $"{all.Count} line{(all.Count == 1 ? "" : "s")} ({own} yours, {all.Count - own} automatic)";
        }
    }

    public string CreditTypedValue => Typing == "credit" ? _typed + "_" : OwnCredits >= CreditMax ? $"full ({CreditMax} lines)" : "click + type";

    public string LastCredit => _doc.Credits is { Count: > 0 } c ? c[^1] : "(none)";

    public void StartCredit()
    {
        if (OwnCredits >= CreditMax)
        {
            Say($"the map takes {CreditMax} credit lines of your own: remove one first", 5);
            return;
        }
        StartTyping("credit", keep: false);
    }

    void AddCredit(string text)
    {
        text = text.Trim();
        if (text.Length == 0)
        {
            Say("credit not added (empty)");
            return;
        }
        _doc.Credits ??= new List<string>();
        if (_doc.Credits.Count >= CreditMax || _doc.Credits.Contains(text))
        {
            Say(_doc.Credits.Contains(text) ? "that credit is already there" : $"the map takes {CreditMax} credit lines of your own", 5);
            return;
        }
        _doc.Credits.Add(text);
        _settingsDirty = true;
        Say($"credit added: \"{text}\" (the public copy carries {Credits.Count} lines)", 6);
    }

    public void RemoveLastCredit()
    {
        if (_doc.Credits is not { Count: > 0 } c)
        {
            Say("no credit lines of your own (the automatic ones follow the imports and game rooms in the map)", 6);
            return;
        }
        string gone = c[^1];
        c.RemoveAt(c.Count - 1);
        if (c.Count == 0) _doc.Credits = null;
        _settingsDirty = true;
        Say($"credit removed: \"{gone}\"");
    }

    // the whole list in the status line (and the log), as the public copy will carry it
    public void ShowCredits()
    {
        List<string> all = Credits;
        Log.Info("MapMaker", $"credits ({all.Count}): {string.Join(" | ", all)}");
        Say(all.Count == 0 ? "no credits yet: add a line of your own; imports and game rooms add theirs" : "credits: " + string.Join(" | ", all.Take(6))
            + (all.Count > 6 ? $" | {all.Count - 6} more in the log" : ""), 12);
    }
}
