using System.Collections.Generic;

namespace MphRead
{
    // recomp (owner 2026-11-15, wave 2: the custom HUD editor): which recorded HUD items belong to which HUD element
    // (energy, ammo, the reticle...), so a host can move, size, fade or hide each one (MphRecomp.App/Hud). PlayerHud
    // tags its draws with HostHudTag; a tag runs until the next one or a null. Only records item ranges: nothing in
    // the simulation reads them, and a host that never sets HostHudElementsOn records none.
    public partial class Scene
    {
        public struct HostHudElementRange
        {
            public int Start; // first HUD item (GetHudItem)
            public int End;   // one past the last
            public string Id;
        }

        public static bool HostHudElementsOn { get; set; }

        // the main-menu HUD editor's view (MphRecomp CampaignHost.StartHudView, owner 2026-11-29: "our editor ... needs to be
        // able to edit elements specific to other game modes"): a scene with no room, so no nodes, octoliths or pickups.
        // While set, PlayerHud draws each mode part that would need them (control points, the octolith, the prime hunter's
        // crown, double damage, cloak, the clock) with stand-in values, so the editor can show and pick them. Display only,
        // and only that scene sets it.
        public bool HostHudStandIn { get; set; }

        // that view's ALT FORM side (owner 2026-12-26: "should there be a second alt form view for hud editing maybe"; the bombs
        // and the Trooper's drone dials show only in alt form, so the editor never had them): PlayerHud draws the alt form's
        // parts for the standing player. HostHudAltShown: the HUD recorded last was that side
        public bool HostHudStandInAlt { get; set; }
        public bool HostHudAltShown { get; set; }

        private readonly List<HostHudElementRange> _hudElementRanges = new();
        private string? _hudElementOpen;
        private int _hudElementStart;

        public int HudElementRangeCount => _hudElementRanges.Count;
        public HostHudElementRange GetHudElementRange(int index) => _hudElementRanges[index];

        // RecordHud's start: a new step's HUD
        private void HostHudElementsReset()
        {
            _hudElementRanges.Clear();
            _hudElementOpen = null;
        }

        // the items recorded from here on belong to element `id` (null: to none)
        public void HostHudTag(string? id)
        {
            if (!HostHudElementsOn)
            {
                return;
            }
            if (_hudElementOpen != null && _hudItemCount > _hudElementStart)
            {
                _hudElementRanges.Add(new HostHudElementRange { Start = _hudElementStart, End = _hudItemCount, Id = _hudElementOpen });
            }
            _hudElementOpen = id;
            _hudElementStart = _hudItemCount;
        }
    }
}
