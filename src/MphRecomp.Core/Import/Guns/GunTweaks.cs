using System;
using System.Collections.Generic;
using MphRecomp.Import.Retro;

namespace MphRecomp.Import.Guns
{
    // The game's own numbers for placing and lowering the first-person gun, read from the user's disc: where the gun sits
    // in the camera's space (Retro axes: X right, Y forward, Z up), the lowering time / idle time / lowered angle, how
    // far it reaches out on a lock, and the game's field of view. Prime 1 keeps them in Tweaks.pak (the "PlayerGun" and
    // "Game" tweaks), Echoes in Standard.ntwk (its TweakPlayerGun and TweakGame instances). Null when the source doesn't
    // give all of them in a sane range: the gun is then imported without its game rules.
    public sealed record GunTweaks(double X, double Y, double Z, double HolsterTime, double NotFiringTime, double HolsterAngle, double Extend, double Fov)
    {
        bool Sane => !(Double.IsNaN(X + Y + Z + HolsterTime + NotFiringTime + HolsterAngle + Extend + Fov)
            || Math.Abs(X) > 1000 || Math.Abs(Y) > 1000 || Math.Abs(Z) > 1000 || Math.Abs(NotFiringTime) > 1000 || Math.Abs(HolsterAngle) > 1000
            || Math.Abs(Extend) > 1000 || Fov < 20 || Fov > 120 || HolsterTime <= 0 || HolsterTime > 1000);

        // Prime 1. CTweakPlayerGun: 18 floats, then the gun position; CTweakGame: two strings, then the field of view
        public static GunTweaks? FromPrime(Pak tweaks, out string why)
        {
            byte[]? Tweak(string name)
            {
                foreach (KeyValuePair<uint, (string Type, string Name)> kv in tweaks.Names)
                {
                    if (kv.Value.Name == name && kv.Value.Type == "CTWK") return tweaks.Get(kv.Key);
                }
                return null;
            }
            byte[]? pg = Tweak("PlayerGun"), game = Tweak("Game");
            if (pg == null || game == null || pg.Length < 21 * 4) { why = "the tweak pak has no PlayerGun / Game tweak"; return null; }
            double G(int i) => Be.F32(pg, 4 * i);
            int o = 0;
            for (int k = 0; k < 2; k++)
            {
                while (o < game.Length && game[o] != 0) o++;
                o++;
            }
            if (o + 4 > game.Length) { why = "the Game tweak is too short"; return null; }
            var t = new GunTweaks(G(18), G(19), G(20), G(14), G(15), G(16), G(17), Be.F32(game, o));
            why = t.Sane ? "" : "the gun tweak values are out of range";
            return t.Sane ? t : null;
        }

        // Echoes. "NTWK", a version byte, a count, then instances: a four-letter type, a size, an id, a link count (12
        // bytes a link), and the instance's properties as script objects keep theirs: id FFFFFFFF, a size, a property
        // count, then each property = id, size, data (a group's data is again a count and properties)
        const uint PlayerGun = 0x54575047 /* TWPG */, Game = 0x5457474D /* TWGM */;
        const uint Holstering = 0x6B6BDC47, HolsterTimeId = 0x7EE98EBB, NotFiringTimeId = 0xEC515CD5, HolsteredAngleId = 0x0448573F;
        const uint Position = 0x87882CB0, ExtendId = 0x1547D77B, PosX = 0xA1677D4E, PosY = 0x6A3BAEEB, PosZ = 0xECAFDC45;
        const uint FieldOfView = 0xFC93CEB8;

        public static GunTweaks? FromEchoes(byte[] b, out string why)
        {
            why = "the tweak file isn't an Echoes one";
            if (b.Length < 9 || Be.U32(b, 0) != 0x4E54574B /* NTWK */) return null;
            (int From, int To)? gun = null, game = null;
            int o = 9;
            for (uint k = 0, n = Be.U32(b, 5); k < n && o + 6 <= b.Length; k++)
            {
                uint type = Be.U32(b, o);
                int end = o + 6 + Be.U16(b, o + 4);
                if (end > b.Length) return null;
                int p = o + 6 + 4;
                if (p + 2 > end) return null;
                p += 2 + 12 * Be.U16(b, p);
                if (p + 6 <= end && Be.U32(b, p) == 0xFFFFFFFF && p + 6 + Be.U16(b, p + 4) <= end)
                {
                    (int, int) body = (p + 6, p + 6 + Be.U16(b, p + 4));
                    if (type == PlayerGun) gun ??= body;
                    else if (type == Game) game ??= body;
                }
                o = end;
            }
            why = "the tweak file has no player gun / game tweak";
            if (gun is not { } g || game is not { } gm) return null;
            // the property `id` of a group: where its data starts and ends
            (int From, int To)? Prop((int From, int To) group, uint id)
            {
                if (group.From + 2 > group.To) return null;
                int p = group.From + 2;
                for (int i = 0, n = Be.U16(b, group.From); i < n && p + 6 <= group.To; i++)
                {
                    int size = Be.U16(b, p + 4);
                    if (p + 6 + size > group.To) return null;
                    if (Be.U32(b, p) == id) return (p + 6, p + 6 + size);
                    p += 6 + size;
                }
                return null;
            }
            double F((int From, int To)? group, uint id) =>
                group is { } gr && Prop(gr, id) is { } v && v.To - v.From == 4 ? Be.F32(b, v.From) : Double.NaN;
            (int, int)? hol = Prop(g, Holstering), pos = Prop(g, Position);
            var t = new GunTweaks(F(pos, PosX), F(pos, PosY), F(pos, PosZ), F(hol, HolsterTimeId), F(hol, NotFiringTimeId), F(hol, HolsteredAngleId),
                F(pos, ExtendId), F(gm, FieldOfView));
            why = t.Sane ? "" : "the gun tweak values are missing or out of range";
            return t.Sane ? t : null;
        }
    }
}
