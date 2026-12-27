using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using OpenTK.Mathematics;

namespace MphRecomp.Arenas
{
    // The placer's "Bot paths" marks (owner 2026-12-03: "i feel like part of this might be a misunderstanding of where
    // players should be able to walk run or stand ... where i can see a visualization of where bots think they can go and a
    // way to edit that"). The owner marks, the sessions never do (owner 11-21: "i didnt want you deciding where pads were").
    // Two kinds, saved in the room's placement file (PickupPlacement.FileData):
    // - NoBots: a spot and a radius no bot should go to or through. As the room loads (ModeNav.Apply, from the SHIPPED file,
    //   the same on every device), the bot nodes inside are cut: no route leads into one any more, routes that passed one are
    //   found again, and a route whose goal was one goes to the nearest node left (as BuildSets does for a node a room state
    //   lacks). A bot that ends up on one still walks off it. No re-import.
    // - BotStands: a spot a bot can stand on. At import (EchoesArena Nav -> ArenaNav.Build) the human scan's footing rule is
    //   skipped around it and the spot itself is a node the thinning keeps; whether the graph reaches it is still the scan's
    //   (a spot no way reaches is left out, and the placer shows its mark as not in the graph). A shipped file with any
    //   changes the arena recipe's SHA-1 (StampRecipe), so the IMPORT GAMES card shows the arena stale.
    // - BotCeiling (owner 2026-12-04: "no one goes higher than here ... you have been trying to route bots far above the
    //   highest navigable point in the map"): one height per room; every bot node above it is cut as the room loads, the
    //   same way as a no-bot mark's (ModeNav). Players aren't limited. No re-import.
    public static class BotMarks
    {
        // a no-bot mark's first radius, how much placing inside one grows it, and its largest
        public const float NoBotRadius = 2.5f, NoBotGrow = 2f, NoBotMaxRadius = 14f;
        // how far above or below its mark a node still counts as inside (marks sit on the floor; a level above or below
        // is another floor)
        public const float NoBotRise = 2f;
        // the floor around a stand mark kept whatever its footing (ArenaNav.Build)
        public const float StandKeep = 1.5f;
        // the height limit sits this far above the floor it's set on (a node stands on its floor, give or take a step)
        public const float CeilingRise = 1f;

        // the room's bot height limit (owner 2026-12-04 "no one goes higher than here"), or null
        public static float? Ceiling(PickupPlacement.FileData? file) => file?.BotCeiling;

        // a node at p above the height limit
        public static bool Above(float? ceiling, Vector3 p) => ceiling is float c && p.Y > c;

        static Vector3 V(float[] v) => v is { Length: 3 } ? new Vector3(v[0], v[1], v[2]) : Vector3.Zero;

        public static List<(Vector3 Pos, float Radius)> NoBots(PickupPlacement.FileData file) =>
            (file.NoBots ?? new()).Where(m => m.Pos is { Length: 3 } && m.Radius > 0).Select(m => (V(m.Pos), m.Radius)).ToList();

        public static List<Vector3> Stands(PickupPlacement.FileData? file) =>
            (file?.BotStands ?? new()).Where(s => s is { Length: 3 }).Select(V).ToList();

        // a node at p inside one of the marks
        public static bool Inside(IReadOnlyList<(Vector3 Pos, float Radius)> marks, Vector3 p)
        {
            foreach ((Vector3 at, float r) in marks)
            {
                if ((p.Xz - at.Xz).LengthSquared <= r * r && MathF.Abs(p.Y - at.Y) <= NoBotRise) return true;
            }
            return false;
        }

        // ImportRecipe.Parse: an arena recipe's SHA-1 with the shipped file's stand marks and the arena's own pads it makes
        // too heavy for an octolith carrier folded in (EchoesArena's Nav gives the carrier routes round those: an import from
        // before them sends carriers to a pad that only bunts them, owner's Echoes marks 2026-12-25). Unchanged when it has
        // neither, so every import made before stays current
        public static string StampRecipe(string recipeName, string sha1)
        {
            EchoesArena.Def? def = EchoesArena.All.FirstOrDefault(d => string.Equals(d.Key, recipeName, StringComparison.Ordinal));
            if (def == null || !PlacedPickups.Files.TryGetValue(def.Id, out PickupPlacement.FileData? file)) return sha1;
            List<Vector3> stands = Stands(file);
            List<Vector3> heavy = (file.HeavyPads ?? new()).Where(h => h is { Length: 3 }).Select(V).ToList();
            if (stands.Count == 0 && heavy.Count == 0) return sha1;
            var sb = new StringBuilder(sha1);
            void Fold(string what, List<Vector3> spots)
            {
                if (spots.Count == 0) return;
                sb.Append(what);
                foreach (Vector3 s in spots)
                {
                    sb.Append('|').Append(s.X.ToString("0.00", CultureInfo.InvariantCulture)).Append(',')
                        .Append(s.Y.ToString("0.00", CultureInfo.InvariantCulture)).Append(',')
                        .Append(s.Z.ToString("0.00", CultureInfo.InvariantCulture));
                }
            }
            Fold("|botstands", stands);
            Fold("|heavypads", heavy);
            return Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(sb.ToString()))).ToLowerInvariant();
        }
    }

    public sealed partial class PickupPlacement
    {
        public sealed class NoBotData
        {
            public float[] Pos { get; set; } = new float[3];    // on the floor
            public float Radius { get; set; } = BotMarks.NoBotRadius;
        }

        public int NoBotCount => _data.NoBots?.Count ?? 0;
        public int BotStandCount => _data.BotStands?.Count ?? 0;
        public FileData Data => _data;

        // a no-bot mark here: inside one already, that one grows instead (up to NoBotMaxRadius); returns its radius
        public float AddNoBot(Vector3 floor)
        {
            _data.NoBots ??= new();
            foreach (NoBotData m in _data.NoBots)
            {
                var at = new Vector3(m.Pos[0], m.Pos[1], m.Pos[2]);
                if ((floor.Xz - at.Xz).LengthSquared <= m.Radius * m.Radius && MathF.Abs(floor.Y - at.Y) <= BotMarks.NoBotRise)
                {
                    m.Radius = MathF.Min(BotMarks.NoBotMaxRadius, m.Radius + BotMarks.NoBotGrow);
                    return m.Radius;
                }
            }
            _data.NoBots.Add(new NoBotData { Pos = new[] { floor.X, floor.Y, floor.Z } });
            return BotMarks.NoBotRadius;
        }

        public void AddBotStand(Vector3 floor)
        {
            _data.BotStands ??= new();
            _data.BotStands.Add(new[] { floor.X, floor.Y, floor.Z });
        }

        // the nearest mark within reach (DeleteReach; a no-bot mark also anywhere inside it): which kind, its index, how far
        public (bool Stand, int Index, float Distance)? NearestBotMark(Vector3 p)
        {
            (bool, int, float)? best = null;
            float bestD = float.MaxValue;
            for (int i = 0; i < NoBotCount; i++)
            {
                NoBotData m = _data.NoBots![i];
                float d = (p - new Vector3(m.Pos[0], m.Pos[1], m.Pos[2])).Length;
                float reach = MathF.Max(DeleteReach, m.Radius);
                if (d <= reach && d < bestD) { bestD = d; best = (false, i, d); }
            }
            for (int i = 0; i < BotStandCount; i++)
            {
                float[] s = _data.BotStands![i];
                float d = (p - new Vector3(s[0], s[1], s[2])).Length;
                if (d <= DeleteReach && d < bestD) { bestD = d; best = (true, i, d); }
            }
            return best;
        }

        public float? BotCeiling => _data.BotCeiling;

        // the height limit on this floor (replaces the room's last one); returns it
        public float SetBotCeiling(float floorY)
        {
            _data.BotCeiling = MathF.Round(floorY + BotMarks.CeilingRise, 2);
            return _data.BotCeiling.Value;
        }

        public void ClearBotCeiling() => _data.BotCeiling = null;

        public void DeleteBotMark(bool stand, int index)
        {
            if (stand && index < BotStandCount) _data.BotStands!.RemoveAt(index);
            else if (!stand && index < NoBotCount) _data.NoBots!.RemoveAt(index);
            // (an emptied list is left out of the file again, so a file whose marks are all gone keeps its old bytes)
            if (_data.BotStands?.Count == 0) _data.BotStands = null;
            if (_data.NoBots?.Count == 0) _data.NoBots = null;
        }
    }
}
