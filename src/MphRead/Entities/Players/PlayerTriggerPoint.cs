using OpenTK.Mathematics;

namespace MphRead.Entities
{
    // recomp (campaign, Discord 12-15): where a room's trigger and area volumes meet the player. Vanilla tests the player's
    // origin, and its campaign only had Samus, whose morph ball's centre IS her origin (AltColYPos 0). The other hunters'
    // alt forms sit on an origin below their centre (Trace 0.75, Noxus 0.5, Weavel 0.4, Kanden 0.15), so they rolled UNDER
    // volumes that start a little above the floor: the Stronghold Voids' escape countdown (base y 2.0, floor ~1.6) never
    // started. The centre puts them where Samus is. Matches (and their replays), bots and the biped keep the origin.
    public partial class PlayerEntity
    {
        public static bool TriggerPointOff; // (dev, tools: as before 12-23)

        public Vector3 TriggerPoint => IsAltForm && !IsBot && !TriggerPointOff && GameState.Mode == GameMode.SinglePlayer
            ? Position.AddY(Fixed.ToFloat(Values.AltColYPos)) : Position;
    }
}
