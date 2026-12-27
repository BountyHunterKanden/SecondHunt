using System;
using MphRead;
using MphRead.Entities;
using MphRead.Formats;
using MphRecomp.Arenas;
using MphRecomp.Arenas.Editor;
using OpenTK.Mathematics;

namespace MphRecomp.App;

// Dev launcher "Solo arena" + "Place pickups" (owner 2026-10-10): place pickups where you want them while you play the
// arena alone; in an Echoes arena also the affinity weapon's crates. The arena's own pickups and crates (and the
// affinity crates the owner picked on the map pictures, docs/PICKUPS.md) are there to keep or delete. The logic and the
// saved file are PickupPlacement's (Core); here the controls and the status line. While placing, the D-pad is the
// editor's (the L2 weapon ring still picks weapons):
//   D-pad left / right  what to place      D-pad up  place it at your feet     Select  place it where you aim
//   D-pad down          delete the pickup or crate nearest you (the status line names it)
// The last choice is "Player spawn" (Mining Plaza, 2026-10-31): D-up / Select put a spawn there facing where you look,
// D-down deletes the nearest spawn; a file with spawns gives a match those and none of the arena's own.
// Before it, "Jump pad" (2026-10-31, the map maker's pads): the first D-up / Select marks the pad, the second marks where it
// lands you (the launch is solved for that, MapPads); D-down deletes the pad nearest you (by the pad or its landing).
// Before those, the modes' elements (owner 2026-11-01, "place all of the different mode elements"): Capture's two team
// bases (octolith + base), Bounty's octolith and drop-off, Nodes' nodes (as many as wanted) and Defender's ring. One of
// each but nodes: placing it again moves it. They show as stand-ins (the solo run plays Battle); a file with any for a
// match's mode gives that match those instead of the room's own. While one mode's choice is picked, the other modes'
// elements are hidden; any other choice shows them all.
// After the affinity crate, in an arena whose import has one (Main Gyro Chamber, owner 2026-12-01), "Cliff Crate": the
// real crate shows see-through where SELECT would put it, turned the way you look (CampaignRenderer.PlacedProps.cs); SELECT
// puts it there, D-up just in front of you (at your feet it would stand in you); it's solid, and D-down deletes the nearest.
// Before the jump pad, "Invisible wall" (owner 2026-12-02, Phendrana Shorelines): the first D-up / Select marks one end on
// the floor, the second the other end; the wall between them stops players only (shots pass), 20 units over the higher end.
// It shows here as a see-through force field (never in a match); D-down deletes the wall nearest you.
// Before the invisible wall, "Max height" (owner 2026-12-25, "make a max height so i can make it so players cant jump above
// where i want"): one for the room, players only. SELECT sets it at the height of the spot you aim at (a wall, a ledge, a
// ceiling), D-up at your head right now (press it mid-jump), D-down clears it. A jump or a pad's throw stops there, head
// first; nobody is pushed down and a floor above it can still be walked on. The blue grid shows it while it's picked.
// (The "Bot paths" HEIGHT LIMIT is the bots' own: it only cuts their path nodes.)
// The last choice, "Off in a mode" (owner 2026-12-03, "a way to remove elements per game mode ... some jump pads in main
// gyro chamber for capture only"): D-up / Select step through the modes (Battle, Survival, Capture, Bounty, Nodes,
// Defender, Prime Hunter; a Teams mode counts as its plain one); D-down switches the nearest jump pad (yours or the
// arena's own, the elevators' pads too), pickup, prop, wall or spawn off in that mode, or back on. While it's picked the
// room shows as that mode's matches will have it: what's off there is hidden and its pads don't launch. Bots route
// without those pads in that mode (ModeNav).
// Before it, "Pad octolith rule" (owner 2026-12-03: "allow me to choose a pads octalith behavior? wether a player is
// refused or not when holding an octolith"): D-down switches the nearest jump pad (yours or the arena's own) between
// "carrier rides" and "too heavy" (a player holding an octolith is only bunted off it, Mining Plaza's rule). Your pads
// start too heavy, the game's pads start ridden; the status line shows the nearest pad's rule.
// After "Off in a mode", in dev builds only, "Bot paths: NO BOTS HERE", "BOTS CAN STAND HERE" and "HEIGHT LIMIT" (owner
// 2026-12-03, "a visualization of where bots think they can go and a way to edit that"): the room's bot graph drawn in the
// arena and the owner's marks for it (PickupPlacer.BotPaths.cs).
// The status line's "you at" is your position (for telling a session where you stand).
// Every change is saved at once to <data>/placements/<room>.json.
//   --es place 1  (with --es solo 1)
internal sealed partial class CampaignRenderer
{
    // <data>/placements (CampaignLaunch.Create)
    public string? PlacementDir { get; set; }

    bool _placing, _prevPlaceSelect;
    PickupPlacement? _placer;
    int _placerRoom = -1, _placeIndex;
    string _placeNote = "";
    Vector3? _padStart; // a jump pad waiting for its landing spot
    Vector3? _wallStart; // an invisible wall waiting for its other end
    string? _offShown;   // the mode ShowOff last showed (null: everything)

    // ConfigureSolo: a solo run with the editor on
    void ConfigurePlacer(LaunchArgs args)
    {
        _placing = args.Get("place") is "1" or "botpaths";
        // place=botpaths (dev, PC checks): start on the Bot paths view (PickupPlacer.BotPaths.cs)
        _placeStartBotPaths = args.Get("place") == "botpaths";
    }

    // the choices: every placeable pickup, then (Echoes arenas) the affinity crate, the prop, the modes' elements, the max
    // height, an invisible wall, a jump pad, then a player spawn
    int PlaceChoices => BotStart + (BotPathsOffered ? 3 : 0);   // (Bot paths: no bots here, bots can stand here, height limit)
    // the three "Bot paths" choices come last (PickupPlacer.BotPaths.cs); the six before them are counted back from here
    int BotStart => ModeStart + Modes.Length + 6;
    int ModeStart => PropIndex + (CanPlaceProp ? 1 : 0);
    int PropIndex => PickupPlacement.Placeable.Length + (_placer?.CanPlaceCrate == true ? 1 : 0);
    bool CanPlaceProp => _placer?.CanPlaceProp(PlacedProps.CliffCrate) == true;
    bool PlacingProp => CanPlaceProp && _placeIndex == PropIndex;
    static readonly (string Kind, int Team)[] Modes =
    {
        (ModeKinds.Capture, 0), (ModeKinds.Capture, 1), (ModeKinds.Octolith, 0), (ModeKinds.Drop, 0),
        (ModeKinds.Node, 0), (ModeKinds.Defend, 0),
    };
    (string Kind, int Team)? PlacingMode => _placeIndex >= ModeStart && _placeIndex < ModeStart + Modes.Length
        ? Modes[_placeIndex - ModeStart] : null;
    bool PlacingCrate => _placer?.CanPlaceCrate == true && _placeIndex == PickupPlacement.Placeable.Length;
    bool PlacingMaxHeight => _placeIndex == BotStart - 6;
    bool PlacingWall => _placeIndex == BotStart - 5;
    bool PlacingPad => _placeIndex == BotStart - 4;
    bool PlacingSpawn => _placeIndex == BotStart - 3;
    bool PlacingCarry => _placeIndex == BotStart - 2;
    bool PlacingOff => _placeIndex == BotStart - 1;
    int _offMode = 2; // "Off in a mode": PickupPlacement.OffModes, Capture first (the owner's first use)
    string OffMode => PickupPlacement.OffModes[_offMode];

    string PlaceChoiceLabel()
    {
        if (PlacingBotPaths) return BotPathsLabel(); // PickupPlacer.BotPaths.cs
        if (PlacingCarry) return "Pad octolith rule: does a player holding an octolith ride the pad, or is too heavy (bunted off)?";
        if (PlacingOff) return $"Off in a mode: {OffMode.ToUpperInvariant()} ({_placer?.OffCount(OffMode) ?? 0} off in it; the room shows as {OffMode} has it)";
        if (PlacingPad) return _padStart is Vector3 ps
            ? $"Jump pad: now mark WHERE IT LANDS (pad at {ps.X:0.0}, {ps.Y:0.0}, {ps.Z:0.0})"
            : $"Jump pad ({_placer?.PadCount ?? 0} placed): mark the pad first";
        if (PlacingMaxHeight) return _placer?.MaxHeight is float top
            ? $"Max height: {top:0.0}, the blue grid (no player's head rises past it)" : "Max height: none set (players only)";
        if (PlacingWall) return _wallStart is Vector3 ws
            ? $"Invisible wall: now mark ITS OTHER END (first end at {ws.X:0.0}, {ws.Y:0.0}, {ws.Z:0.0})"
            : $"Invisible wall ({_placer?.WallCount ?? 0} placed; stops players, not shots): mark one end";
        if (PlacingSpawn) return $"Player spawn ({_placer?.SpawnCount ?? 0}/{PickupPlacement.SpawnsWanted} placed)";
        if (PlacingMode is var (kind, team))
        {
            int count = _placer?.ModeCount(kind, team) ?? 0;
            return ModeKinds.Single(kind)
                ? $"{ModeKinds.Label(kind, team)} ({(count > 0 ? "placed: places again = move" : "not placed")})"
                : $"{ModeKinds.Label(kind, team)} ({count} placed)";
        }
        if (PlacingCrate) return "Affinity crate";
        if (PlacingProp) return $"{PlacedProps.CliffCrate} ({_placer?.PropCount ?? 0} placed; the see-through crate shows where SELECT puts it)";
        ItemType t = PickupPlacement.Placeable[_placeIndex % PickupPlacement.Placeable.Length];
        return $"{PickupPlacement.Label(t)} (respawn {PickupPlacement.RespawnSeconds(t)} s)";
    }

    // BuildInput, every sim step (between steps, so the room's entities can change): true while the D-pad is the editor's
    bool PlacerStep(PadState pad, bool dpadHeld, bool pressUp, bool pressDown, bool pressLeft, bool pressRight)
    {
        if (!_placing || !_solo || _host == null) return false;
        bool select = pad[PadButton.Select];
        bool pressSelect = select && !_prevPlaceSelect;
        _prevPlaceSelect = select;
        if (_placer == null || _placerRoom != _host.RoomId)
        {
            if (MphRead.GameState.TransitionState != TransitionState.None) return dpadHeld;
            _placer = new PickupPlacement(_host.Scene, _host.RoomId, PlacementDir);
            _placerRoom = _host.RoomId;
            _placeIndex = _placeStartBotPaths && BotPathsOffered ? BotStart : 0;
            _placeNote = _placer.LastError ?? $"{_placer.PlacedCount} placed, {_placer.DeletedCount} deleted so far";
            Log.Info("MPHPlace", $"editor on in room {_host.RoomId}: {_placeNote}; file {_placer.Path}");
            _statusCountdown = 0;
        }
        PickupPlacement placer = _placer;
        PlayerEntity p = _host.Player;
        int n = PlaceChoices;
        bool changed = false;
        if (pressLeft) _placeIndex = (_placeIndex + n - 1) % n;
        if (pressRight) _placeIndex = (_placeIndex + 1) % n;
        if (!PlacingPad) _padStart = null;
        if (!PlacingWall) _wallStart = null;
        // placing one mode's elements hides the other modes' (owner 2026-11-01); any other choice shows them all
        placer.ShowMode(PlacingMode is var (shown, _) ? ModeKinds.Mode(shown) : null);
        if (PlacingOff && (pressUp || pressSelect))
        {
            _offMode = (_offMode + 1) % PickupPlacement.OffModes.Length;
            _placeNote = $"switching off in {OffMode} now";
            pressUp = pressSelect = false;
        }
        if (PlacingCarry && (pressUp || pressSelect))
        {
            _placeNote = "D-DOWN switches the nearest pad's rule";
            pressUp = pressSelect = false;
        }
        // "Off in a mode": the room as that mode has it; any other choice shows everything
        string? offShown = PlacingOff ? OffMode : null;
        if (offShown != _offShown)
        {
            _offShown = offShown;
            placer.ShowOff(offShown);
        }
        // the prop's live preview: where the aim meets the floor, turned the way you look
        float propYaw = PlacedProps.Yaw(p.NetAimVector);
        _propPreview = PlacingProp && placer.Prop(PlacedProps.CliffCrate) is { } preview
            && placer.SpotAtAim(p.CameraInfo.Position, p.NetAimVector, out _) is Vector3 aimed ? (preview, aimed, propYaw) : null;
        // the "Bot paths" choices (PickupPlacer.BotPaths.cs): their own controls
        if (PlacingBotPaths)
        {
            changed = BotPathsStep(placer, p, pressUp, pressSelect, pressDown);
            if (pressUp || pressSelect || pressDown) _statusCountdown = 0;
            pressUp = pressSelect = pressDown = false;
        }
        if (PlacingMaxHeight)
        {
            changed = MaxHeightStep(placer, p, pressUp, pressSelect, pressDown);
            if (pressUp || pressSelect || pressDown) _statusCountdown = 0;
            pressUp = pressSelect = pressDown = false;
        }
        if (pressUp || pressSelect)
        {
            Vector3? at = pressUp && PlacingProp ? PropInFront(placer, p, propYaw)
                : pressUp ? placer.SpotAtFeet(p) : placer.SpotAtAim(p.CameraInfo.Position, p.NetAimVector, out _);
            if (at is not Vector3 spot)
            {
                _placeNote = "your aim reaches no floor: nothing placed";
            }
            else if (PlacingWall && _wallStart is not Vector3)
            {
                _wallStart = spot;
                _placeNote = $"wall end marked at ({spot.X:0.0}, {spot.Y:0.0}, {spot.Z:0.0}): now mark its other end";
            }
            else if (PlacingWall && _wallStart is Vector3 from)
            {
                if (placer.AddWall(from, spot) != null)
                {
                    _wallStart = null;
                    changed = true;
                    _placeNote = $"placed wall {placer.WallCount}: ({from.X:0.0}, {from.Y:0.0}, {from.Z:0.0}) -> ({spot.X:0.0}, {spot.Y:0.0}, {spot.Z:0.0})";
                }
                else
                {
                    _placeNote = "the two ends are too close: mark the other end farther away, or D-DOWN to drop the mark";
                }
            }
            else if (PlacingPad && _padStart is not Vector3)
            {
                _padStart = spot;
                _placeNote = $"pad marked at ({spot.X:0.0}, {spot.Y:0.0}, {spot.Z:0.0}): now mark where it lands";
            }
            else if (PlacingPad && _padStart is Vector3 start)
            {
                if (placer.AddJumpPad(start, spot, out MapPads.Launch launch) != null)
                {
                    _padStart = null;
                    changed = true;
                    _placeNote = $"placed jump pad {placer.PadCount}: ({start.X:0.0}, {start.Y:0.0}, {start.Z:0.0}) -> "
                        + $"({spot.X:0.0}, {spot.Y:0.0}, {spot.Z:0.0}), speed {launch.Vector.Length:0.00}"
                        + (launch.Blocked ? " (something overhead blocks every arc)" : "");
                }
                else
                {
                    _placeNote = $"too far for a pad (needs speed {launch.Vector.Length:0.00}, max {MapPads.MaxSpeed:0.0}): "
                        + "mark a nearer landing, or D-DOWN to drop the pad";
                }
            }
            else
            {
                string what = PlacingSpawn ? $"spawn {placer.SpawnCount + 1}" : PlacingProp ? PlacedProps.CliffCrate : PlaceChoiceLabel();
                if (PlacingMode is var (kind, team)) placer.AddMode(kind, team, spot);
                else if (PlacingSpawn) placer.AddSpawn(spot, p.NetAimVector);
                else if (PlacingCrate) placer.AddAffinityCrate(spot);
                else if (PlacingProp) placer.AddProp(PlacedProps.CliffCrate, spot, propYaw);
                else placer.AddItem(PickupPlacement.Placeable[_placeIndex], spot);
                changed = true;
                _placeNote = $"placed {what} at ({spot.X:0.0}, {spot.Y:0.0}, {spot.Z:0.0})";
            }
        }
        if (pressDown && PlacingPad && _padStart != null)
        {
            _padStart = null;
            _placeNote = "pad mark dropped";
        }
        else if (pressDown && PlacingWall && _wallStart != null)
        {
            _wallStart = null;
            _placeNote = "wall mark dropped";
        }
        else if (pressDown && PlacingCarry)
        {
            if (placer.NearestAnyPad(p.Position) is PickupPlacement.Target t && t.Entity is JumpPadEntity carryPad)
            {
                bool rides = placer.ToggleCarry(carryPad);
                changed = true;
                _placeNote = $"{t.Label}: {(rides ? "an octolith carrier RIDES it" : "an octolith carrier is TOO HEAVY (bunted off)")}";
            }
            else
            {
                _placeNote = "no jump pad within reach";
            }
        }
        else if (pressDown && PlacingOff)
        {
            if (placer.NearestOffable(p.Position) is PickupPlacement.Target t)
            {
                bool off = placer.ToggleOff(t.Entity, OffMode);
                changed = true;
                _placeNote = $"{t.Label}: {(off ? "OFF" : "back ON")} in {OffMode}";
            }
            else
            {
                _placeNote = "nothing within reach to switch";
            }
        }
        else if (pressDown)
        {
            if (NearestFor(placer, p.Position) is PickupPlacement.Target t)
            {
                placer.Delete(t.Entity);
                changed = true;
                _placeNote = "deleted " + t.Label;
            }
            else
            {
                _placeNote = "nothing within reach to delete";
            }
        }
        if (changed)
        {
            _placeNote += placer.Save() ? "  (saved)" : "  " + placer.LastError;
            Log.Info("MPHPlace", _placeNote);
        }
        if (pressLeft || pressRight || pressUp || pressDown || pressSelect) _statusCountdown = 0;
        return dpadHeld;
    }

    // the "Max height" choice: true when the file changed
    bool MaxHeightStep(PickupPlacement placer, PlayerEntity p, bool pressUp, bool pressSelect, bool pressDown)
    {
        if (pressUp || pressSelect)
        {
            float? y = pressUp ? p.Position.Y + p.BodyTop : placer.AimHit(p.CameraInfo.Position, p.NetAimVector)?.Y;
            if (y is not float top)
            {
                _placeNote = "your aim reaches nothing: no max height set";
                return false;
            }
            placer.SetMaxHeight(top);
            int pads = placer.PadsOverMaxHeight(p.BodyTop);
            _placeNote = $"max height {top:0.0}" + (pads > 0 ? $"; {pads} placed jump pad{(pads == 1 ? " lands" : "s land")} above it and will fall short" : "");
            return true;
        }
        if (!pressDown) return false;
        if (placer.MaxHeight == null)
        {
            _placeNote = "no max height to clear";
            return false;
        }
        placer.SetMaxHeight(null);
        _placeNote = "max height cleared";
        return true;
    }

    // DrawSkins (MatchSkins.cs): the max height's grid, only while it's picked
    void DrawMaxHeight(Scene scene, SuitPass pass)
    {
        if (pass != SuitPass.Additive || !_placing || !PlacingMaxHeight || _host == null || scene != _host.Scene
            || _placer?.MaxHeight is not float top || !FxGl()) return;
        int n = 0;
        BotLimitSheet(ref n, scene.ViewMatrix * scene.PerspectiveMatrix, scene.CameraPosition, top,
            new Vector4(0.1f, 0.5f, 1f, 0.12f), new Vector4(0.2f, 0.65f, 1f, 0.7f));
        BotFlush(n);
    }

    // D-up with the prop: on the floor just in front of you, clear of you (its half depth, your width and a little more)
    static Vector3? PropInFront(PickupPlacement placer, PlayerEntity p, float yaw)
    {
        PlacedProps.PropModel? m = placer.Prop(PlacedProps.CliffCrate);
        float depth = m == null ? 1f : System.MathF.Max(m.Max[2] - m.Min[2], m.Max[0] - m.Min[0]) / 2;
        var ahead = new Vector3(System.MathF.Sin(yaw), 0, System.MathF.Cos(yaw));
        return placer.FloorBelow(p.Position.AddY(0.5f) + ahead * (depth + 1.2f), 4f);
    }

    PickupPlacement.Target? NearestFor(PickupPlacement placer, Vector3 at) =>
        PlacingOff ? placer.NearestOffable(at)
        : PlacingCarry ? placer.NearestAnyPad(at)
        : PlacingMode is var (kind, team) ? placer.NearestMode(at, kind, team)
        : PlacingSpawn ? placer.NearestSpawn(at) : PlacingPad ? placer.NearestPad(at) : PlacingWall ? placer.NearestWall(at) : placer.Nearest(at);

    // SoloStatusLine: what's picked, the controls, what D-pad down would delete, and the last change
    string PlacerStatusLine()
    {
        if (!_placing) return "";
        if (_placer == null || _host == null) return "\nPLACE PICKUPS: loading...";
        Vector3 at = _host.Player.Position;
        string near = NearestFor(_placer, at) is PickupPlacement.Target t ? $"{t.Label} {t.Distance:0.0}" : "nothing near";
        string facing = PlacingSpawn ? " (facing where you look)" : PlacingProp ? " (in front of you)" : "";
        if (PlacingOff && NearestFor(_placer, at) is PickupPlacement.Target o) near += $", now {(_placer.IsOff(o.Entity, OffMode) ? "OFF" : "on")}";
        if (PlacingCarry && NearestFor(_placer, at) is PickupPlacement.Target c && c.Entity is JumpPadEntity cp)
            near += _placer.CarrierRides(cp) ? ", carrier rides" : ", carrier too heavy";
        string controls = PlacingBotPaths ? BotPathsControls(at)
            : PlacingMaxHeight ? $"\nSELECT: at the spot you aim at{(_placer.AimHit(_host.Player.CameraInfo.Position, _host.Player.NetAimVector) is Vector3 hit ? $" ({hit.Y:0.0})" : "")}"
                + $"   D-UP: at your head now, mid-jump too ({at.Y + _host.Player.BodyTop:0.0})   D-DOWN: clear it"
            : PlacingCarry ? $"\nD-DOWN: switch the nearest pad: carrier rides / too heavy ({near})"
            : PlacingOff ? $"\nD-UP / SELECT: next mode   D-DOWN: switch the nearest off/on in {OffMode} ({near})"
            : $"\nD-UP: at your feet{facing}   SELECT: where you aim   D-DOWN: delete nearest ({near})";
        return $"\nPLACE: {PlaceChoiceLabel()}   D-pad L/R: change"
            + controls
            + $"\n{_placer.PlacedCount} placed, {_placer.DeletedCount} deleted, {_placer.SpawnCount} spawns, {_placer.PadCount} pads, {_placer.PropCount} props, {_placer.WallCount} walls   modes: "
            + $"CTF {_placer.ModeCount(ModeKinds.Capture)}/2, bounty {_placer.ModeCount(ModeKinds.Octolith) + _placer.ModeCount(ModeKinds.Drop)}/2, "
            + $"nodes {_placer.ModeCount(ModeKinds.Node)}, defender {_placer.ModeCount(ModeKinds.Defend)}/1   last: {_placeNote}"
            + $"\nyou at ({at.X:0.0}, {at.Y:0.0}, {at.Z:0.0})";
    }
}
