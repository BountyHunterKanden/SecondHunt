using System;
using System.Collections.Generic;
using System.IO;
using MphRecomp.Import.Retro;

namespace MphRecomp.Import.Retro3
{
    // Metroid Prime 3's SAND resource: how a character goes from one animation to another. The older games keep this
    // table inside the ANCS (Ancs.AnimSet); in Corruption the CHAR only names a SAND, in front of its state table.
    // Layout, big endian (read from the disc's files and checked against how the game's own loader steps through them):
    //   u16 0; u32 pairs { u8, u64 from ANIM, u64 to ANIM, change }; u32 single { u8, u64 ANIM, change }; default change;
    //   u32 additive { u64 ANIM, f32 in, f32 out }; f32, f32 their default; then the clips' events (not read here)
    //   change: u32 type; 0 a clip of its own { u32 0, u64 ANIM, u32, name, f32, u32 }, 1 / 2 / 4 a blend { u32, f32
    //   seconds, u32, u8 space, u8 the outgoing clip keeps running, u8, u32 flags, type 4 one more u8 }, 3 a cut
    public sealed class Sand3
    {
        // Kind as in Ancs.AnimSet: 0 Own is played between the two, 1 blend, 2 phase blend, 3 cut, Ancs.HeldBlend
        public readonly record struct Change(uint Kind, float Seconds, ulong Own);

        public readonly List<(ulong From, ulong To, Change Change)> Pairs = new();
        // a change into this animation from any without a listed pair (taken as the older games' table has it)
        public readonly List<(ulong To, Change Change)> Into = new();
        public Change Default = new(3, 0, 0);

        // the SAND a CHAR names, or null
        public static ulong? IdIn(byte[] character, Func<ulong, string?> typeOf)
        {
            for (int o = 0; o + 12 <= character.Length; o++)
            {
                if (character[o + 8] == 'P' && character[o + 9] == 'A' && character[o + 10] == 'S' && character[o + 11] == '4'
                    && Pak3.U64(character, o) is ulong id && typeOf(id) == "SAND") return id;
            }
            return null;
        }

        // InvalidDataException when the bytes aren't laid out as above
        public static Sand3 Parse(byte[] b)
        {
            var s = new Sand3();
            int o = 0;
            void Need(int n)
            {
                if (n < 0 || o + (long)n > b.Length) throw new InvalidDataException($"SAND ends inside a record at {o:x}");
            }
            byte U8() { Need(1); return b[o++]; }
            uint U32() { Need(4); uint v = Be.U32(b, o); o += 4; return v; }
            ulong U64() { Need(8); ulong v = Pak3.U64(b, o); o += 8; return v; }
            float F32() { Need(4); float v = Be.F32(b, o); o += 4; return v; }
            Change Read()
            {
                uint type = U32();
                switch (type)
                {
                case 0:
                    {
                        uint what = U32();
                        if (what != 0) throw new InvalidDataException($"SAND: a change through animation type {what} at {o - 4:x}");
                        ulong anim = U64();
                        U32();
                        while (U8() != 0) { }
                        F32(); U32();
                        return new Change(0, 0, anim);
                    }
                case 1 or 2 or 4:
                    {
                        U32();
                        float seconds = F32();
                        U32(); U8();
                        bool runs = U8() != 0;
                        U8(); U32();
                        if (type == 4) U8();
                        if (!(seconds >= 0 && seconds < 60)) throw new InvalidDataException($"SAND: a blend of {seconds} s before {o:x}");
                        return new Change(!runs ? Ancs.HeldBlend : type == 2 ? 2u : 1u, seconds, 0);
                    }
                case 3:
                    return new Change(3, 0, 0);
                }
                throw new InvalidDataException($"SAND: change type {type} at {o - 4:x}");
            }
            Need(2);
            if (Be.U16(b, 0) != 0) throw new InvalidDataException($"SAND version {Be.U16(b, 0)}");
            o = 2;
            for (uint i = 0, n = U32(); i < n; i++)
            {
                U8();
                ulong from = U64(), to = U64();
                s.Pairs.Add((from, to, Read()));
            }
            for (uint i = 0, n = U32(); i < n; i++)
            {
                U8();
                ulong to = U64();
                s.Into.Add((to, Read()));
            }
            s.Default = Read();
            return s;
        }
    }
}
