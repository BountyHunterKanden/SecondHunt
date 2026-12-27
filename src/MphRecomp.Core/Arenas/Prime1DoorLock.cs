using System;
using System.Collections.Generic;
using System.Linq;
using MphRecomp.Import.Retro;

namespace MphRecomp.Arenas
{
    // Prime 1's own door lock on every sealed door of a Prime room arena (owner 2026-12-01: "all prime maps with
    // doors that dont currently have locks need in-game locks from the game imported from like how we did in mining plaza").
    // As Mining Plaza puts Echoes' Door Lock actor at each locked door's transform, a Prime room puts Prime's "Actor Door
    // Lock" (model 6e5d6796, a still actor) where Prime places it on its own locked doors: the door's position and scale, its
    // turn plus 0.493 degrees about Z (Phendrana Shorelines' door 00020043 / lock 00020164; Mine Security Station's
    // 000702dd / 00070522 and 0007064e / 0007055b). Drawn only: the doors are already sealed by their shields' boxes.
    // Rooms whose pak lacks the model (Monitor Station's Metroid6.pak) borrow it and its textures from the disc's
    // Metroid3.pak (the recipe's lockPak).
    public static class Prime1DoorLock
    {
        public const uint Cmdl = 0x6e5d6796;
        const float TurnZ = 0.493f;

        // the lock's transform from its door's (position, rotation in degrees, scale)
        public static float[] Xf(float[] door)
        {
            float[] x = (float[])door.Clone();
            x[5] += TurnZ;
            return x;
        }

        // lend the lock's model and textures to a pak that lacks them
        public static void Borrow(Pak pak, Pak? from, List<string> notes, string room)
        {
            if (pak.Contains(Cmdl))
            {
                // USA Rev 2 already has the lock in Monitor Station's own pak: the same note as the USA disc's import, so
                // every disc writes the same arena.json (owner 2026-12-11: one output per item whatever the disc)
                if (from != null && from.Contains(Cmdl))
                {
                    int n = Import.Retro.Cmdl.Load(from.Get, Cmdl).Materials.SelectMany(m => m.TexIds).Distinct().Count();
                    notes.Add($"{room}: door lock model {Cmdl:x8} and {n} textures borrowed from {from.Name}");
                }
                return;
            }
            if (from == null || !from.Contains(Cmdl))
            {
                notes.Add($"{room}: Prime's door lock model {Cmdl:x8} is not in the pak and no lockPak has it; doors drawn without locks");
                return;
            }
            pak.Borrow(from, Cmdl);
            uint[] tex = Import.Retro.Cmdl.Load(from.Get, Cmdl).Materials.SelectMany(m => m.TexIds).Distinct().ToArray();
            foreach (uint t in tex) pak.Borrow(from, t);
            notes.Add($"{room}: door lock model {Cmdl:x8} and {tex.Length} textures borrowed from {from.Name}");
        }
    }
}
