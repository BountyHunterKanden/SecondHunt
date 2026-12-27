using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using MphRecomp.Arenas;
using MphRecomp.Import.Retro;
using MphRecomp.Import.Retro3;

namespace MphRecomp.Import.Guns
{
    // The Power Beam's own muzzle flash and charge glow for a Prime cannon (recipe "look"), from the player's disc
    // (each game's SamGunFx.pak, beside the gun's pak), into <suit>/fx/:
    //   fx.cfg       "game mp2" / "game mp3" first (none: Prime 1), then
    //                "<role> <part id>" per effect: muzzle (PowerMuzzle), aux (PowerAuxMuzzle), charge (PowerCharge),
    //                beams (Power2nd_1: the shafts of light out of the cannon while it charges; recipe "look" 2).
    //                Echoes has no aux; Corruption's shafts are PowerChargePost and its charged shot has a flash of its
    //                own (chargeflash)
    //   <id>.part    each particle system they use, as the disc has it
    //   <id>.png     their textures, and their models'
    //   <id>.fxm     their model particles' models: "MPHFXM1", texture id, vertex count, then x y z u v per vertex
    //                (Retro's axes; v turned for the upside-down stored textures). On the disc each is one texture times
    //                the particle's colour (PMCL), nothing else
    // Core PrimeGunEffects plays them.
    public static class GunFx
    {
        public const string Dir = "fx", Cfg = "fx.cfg", ModelMagic = "MPHFXM1";
        public static readonly (string Role, string Name)[] Roles = { ("muzzle", "PowerMuzzle"), ("aux", "PowerAuxMuzzle"), ("charge", "PowerCharge"), ("beams", "Power2nd_1") };
        static readonly (string Role, string Name)[] EchoesRoles = { ("muzzle", "PowerMuzzle"), ("charge", "PowerCharge"), ("beams", "Power2nd_1") };
        static readonly (string Role, string Name)[] CorruptionRoles =
        {
            ("muzzle", "PowerMuzzleFlash"), ("chargeflash", "PowerChargeMuzzleFlash"), ("charge", "PowerCharge"), ("beams", "PowerChargePost"),
        };

        // Prime 1 / Echoes (rules "mp1" / "mp2")
        public static void Export(Pak pak, string rules, string gunDir, Action<string> say) =>
            Export(rules, pak.Name, n => pak.Names.FirstOrDefault(x => x.Value.Name == n && x.Value.Type == "PART").Key,
                id => pak.Contains(id) ? pak.TypeOf(id) : null, pak.Get, gunDir, say);

        // Corruption: its 64-bit ids folded to 32 bits (Part.Fold), as HyperFx's
        public static void Export(Pak3 pak, string gunDir, Action<string> say)
        {
            var full = new Dictionary<uint, ulong>();
            var clash = new HashSet<uint>();
            foreach (ulong id in pak.Order)
            {
                if (!full.TryAdd(Part.Fold(id), id) && full[Part.Fold(id)] != id) clash.Add(Part.Fold(id));
            }
            ulong Full(uint id) => clash.Contains(id) ? throw new InvalidDataException($"{id:x8}: two Corruption ids fold to it") : full[id];
            Export("mp3", pak.Name, n => pak.Names.FirstOrDefault(x => x.Value.Name == n && x.Value.Type == "PART").Key is var id and not 0 ? Part.Fold(id) : 0,
                id => full.ContainsKey(id) ? pak.TypeOf(Full(id)) : null, id => pak.Get(Full(id)), gunDir, say);
        }

        static void Export(string rules, string pakName, Func<string, uint> named, Func<uint, string?> typeOf, Func<uint, byte[]> get, string gunDir, Action<string> say)
        {
            bool mp3 = rules == "mp3", echoes = rules == "mp2";
            string dir = Path.Combine(gunDir, Dir);
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.CreateDirectory(dir);
            var cfg = new StringBuilder(rules == "mp1" ? "" : $"game {rules}\n");
            var todo = new Queue<uint>();
            foreach ((string role, string name) in mp3 ? CorruptionRoles : echoes ? EchoesRoles : Roles)
            {
                uint id = named(name);
                if (id == 0) { say($"gun effects: no {name} in {pakName}"); continue; }
                cfg.Append($"{role} {id:x8}\n");
                todo.Enqueue(id);
            }
            var done = new HashSet<uint>();
            var textures = new SortedSet<uint>();
            var missing = new List<uint>();
            int parts = 0, models = 0;
            while (todo.Count > 0)
            {
                uint id = todo.Dequeue();
                if (!done.Add(id)) continue;
                if (typeOf(id) is not string type) { missing.Add(id); continue; }
                if (type == "PART")
                {
                    byte[] b = get(id);
                    File.WriteAllBytes(Path.Combine(dir, $"{id:x8}.part"), b);
                    parts++;
                    foreach ((string t, uint dep) in Part.Load(b, mp3, echoes).Dependencies())
                    {
                        if (dep is 0 or UInt32.MaxValue) continue;
                        if (t == "TXTR") textures.Add(dep);
                        else todo.Enqueue(dep);
                    }
                }
                else if (type == "ELSC")
                {
                    byte[] b = get(id);
                    File.WriteAllBytes(Path.Combine(dir, $"{id:x8}.elsc"), b);
                    foreach ((string t, uint dep) in Elsc.Load(b, mp3).Dependencies())
                    {
                        if (dep is 0 or UInt32.MaxValue) continue;
                        if (t == "TXTR") textures.Add(dep);
                        else todo.Enqueue(dep);
                    }
                }
                else if (!mp3 && type == "CMDL" && Model(get, id, dir, say) is uint tex)
                {
                    textures.Add(tex);
                    models++;
                }
                else say($"gun effects: {type} {id:x8} not used");
            }
            var notes = new List<string>();
            int pngs = textures.Count(t => Prime1Fx.Png(typeOf(t) != null ? get(t) : null, t, dir, notes));
            foreach (string n in notes) say(n);
            File.WriteAllText(Path.Combine(dir, Cfg), cfg.ToString());
            say($"gun effects: {parts} systems, {models} models, {pngs} of {textures.Count} textures"
                + (missing.Count > 0 ? $"; not in {pakName}: {string.Join(" ", missing.Select(m => m.ToString("x8")))}" : ""));
        }

        // a model particle's model: its texture's id, or null when it isn't one texture times a colour
        internal static uint? Model(Func<uint, byte[]> get, uint id, string dir, Action<string> say)
        {
            Cmdl m = Cmdl.Load(get, id);
            if (m.Materials.Length != 1 || m.Materials[0].TexIds.Length != 1)
            {
                say($"gun effects: model {id:x8} has {m.Materials.Length} materials: not used");
                return null;
            }
            uint tex = m.Materials[0].TexIds[0];
            WriteModel(m.Positions, m.Uv0, m.Triangles, tex, id, dir);
            return tex;
        }

        internal static void WriteModel(float[] positions, float[] uv, Cmdl.Corner[] triangles, uint tex, uint id, string dir)
        {
            using var w = new BinaryWriter(File.Create(Path.Combine(dir, $"{id:x8}.fxm")));
            w.Write(Encoding.ASCII.GetBytes(ModelMagic));
            w.Write(tex);
            w.Write(triangles.Length);
            foreach (Cmdl.Corner c in triangles)
            {
                for (int i = 0; i < 3; i++) w.Write(positions[c.P * 3 + i]);
                w.Write(c.T0 >= 0 ? uv[c.T0 * 2] : 0f);
                w.Write(c.T0 >= 0 ? 1 - uv[c.T0 * 2 + 1] : 0f);
            }
        }
    }
}
