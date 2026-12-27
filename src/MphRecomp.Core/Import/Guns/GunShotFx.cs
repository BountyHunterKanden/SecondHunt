using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using MphRecomp.Arenas;
using MphRecomp.Import.Retro;
using MphRecomp.Import.Retro3;

namespace MphRecomp.Import.Guns
{
    // The Power Beam's shots of a Prime cannon (recipe "look" 2; Prime 1: 3; Corruption: 4), from the player's own disc, into <suit>/shot/:
    //   shot.cfg     "game mp1" / "game mp2" / "game mp3", then
    //                "role <role> <type> <id>": shot (WPSC PowerBeam), chargeshot (WPSC PowerBall), smoke
    //                (ShotSmoke, out of the muzzle after a run of shots)
    //                "added <id>": a model whose own material adds its light (Corruption), whatever its particle says
    //                "sound <role> <volume> <pitch> <spread> <loop start> <fade ms>" (cents, samples; the fade once let go): fire, chargefire, hit,
    //                chargehit, and charge, the held charge's loop
    //   <id>.wpsc / .crsc / .dpsc / .swhc / .part    as the disc has them; <id>.png their textures; <id>.fxm their model
    //                particles' models (GunFx's); <role>.wav the sounds
    // Every id is 32 bits (Corruption's folded, Part.Fold). Core PrimeShotFx reads them, the app plays them
    // (CampaignRenderer.PrimeShotFx.cs).
    public static class GunShotFx
    {
        public const string Dir = "shot", Cfg = "shot.cfg";

        public static readonly (string Tag, string Type)[] ShotParts =
        {
            ("APSM", "PART"), ("APS2", "PART"), ("ASW1", "SWHC"), ("ASW2", "SWHC"), ("ASW3", "SWHC"), ("COLR", "CRSC"),
        };

        // DFLG bit 3: a part Echoes shows only through the Echo Visor, which MPH hasn't
        public static bool EchoVisorOnly(Part p) => p.Echoes && p["DFLG"] is Part.Elem f && (f.I & 8) != 0;

        sealed record Sound(string Role, short[] Pcm, int Rate, float Volume, int Pitch, int Spread, int LoopStart, int FadeMs = 0);

        // the games' own numbers for the sounds, at full volume in both (the 74 the games give them is a pan, a little right)
        static readonly (string Role, uint Id)[] PrimeSounds = { ("fire", 0xC6), ("chargefire", 0xC3), ("hit", 0xC7), ("chargehit", 0xB9), ("charge", 0xC2) };
        static readonly (string Role, uint Id)[] EchoesSounds = { ("fire", 0xC6), ("chargefire", 0xC3), ("hit", 0xC7), ("chargehit", 0xB9), ("charge", 0xC2) };

        // Prime 1 / Echoes (rules "mp1" / "mp2"): audio is the disc's AudioGrp.pak (its table of game sound ids, and the
        // Weapons group)
        public static void Export(Pak pak, Pak? audio, string rules, string gunDir, Action<string> say)
        {
            var sounds = new List<Sound>();
            if (audio != null)
            {
                (string Role, uint Id)[] want = rules == "mp1" ? PrimeSounds : EchoesSounds;
                uint table = audio.Order.FirstOrDefault(x => audio.TypeOf(x) == "ATBL");
                short[] lookup = table != 0 ? MusyX.Lookup(audio.Get(table)) : Array.Empty<short>();
                var left = want.Select(w => (w.Role, Sfx: MusyX.Translate(lookup, w.Id))).Where(w => w.Sfx >= 0).ToList();
                foreach (uint g in audio.Order)
                {
                    if (left.Count == 0) break;
                    if (audio.TypeOf(g) != "AGSC") continue;
                    Agsc a;
                    try { a = Agsc.Parse(audio.Get(g)); }
                    catch (ArgumentOutOfRangeException) { continue; }
                    foreach ((string role, int sfx) in left.ToArray())
                    {
                        if (!a.Sounds.ContainsKey((ushort)sfx) || a.Render((ushort)sfx) is not { } r) continue;
                        // (a held sound: all that leads into its loop, then one turn of it)
                        bool held = role == "charge" && r.Loop.Length > 0;
                        short[] pcm = held ? r.Pcm.Concat(r.Lead).Concat(r.Loop).ToArray() : r.Pcm;
                        if (pcm.Length == 0) continue;
                        sounds.Add(new Sound(role, pcm, r.Rate, 1, 0, 0, held ? r.Pcm.Length + r.Lead.Length : 0, held ? r.ReleaseMs : 0));
                        left.Remove((role, sfx));
                    }
                }
                if (left.Count > 0) say($"gun shots: no sound for {string.Join(", ", left.Select(l => l.Role))}");
            }
            Export(rules, pak.Name, (n, t) => pak.Names.FirstOrDefault(x => x.Value.Name == n && x.Value.Type == t).Key,
                id => pak.Contains(id) ? pak.TypeOf(id) : null, pak.Get, (id, dir) => GunFx.Model(pak.Get, id, dir, say) is uint tex ? (tex, false) : null, sounds, gunDir, say);
        }

        // Corruption's: the gun shot's sounds by id, and the charged shot's ball (a model) in the disc's common pak
        static readonly (string Role, ulong Id)[] CorruptionSounds =
        {
            ("fire", 0xafcdc0a218109da4), ("chargefire", 0x4aef07f7abc5ba78), ("hit", 0xe94609ab463d57de), ("chargehit", 0x06fcbc6ebb632b6c),
            ("charge", 0xd1e3c2bd53e3ec68),
        };

        // paks: SamGunFx.pak first, then where the rest is (Metroid1.pak, InGameAudio.pak)
        public static void Export(Pak3Set paks, string gunDir, Action<string> say)
        {
            var full = new Dictionary<uint, ulong>();
            var clash = new HashSet<uint>();
            foreach (Pak3 pk in paks.Paks)
            {
                foreach (ulong id in pk.Order)
                {
                    if (!full.TryAdd(Part.Fold(id), id) && full[Part.Fold(id)] != id) clash.Add(Part.Fold(id));
                }
            }
            ulong Full(uint id) => clash.Contains(id) ? throw new InvalidDataException($"{id:x8}: two Corruption ids fold to it") : full[id];
            var sounds = new List<Sound>();
            foreach ((string role, ulong id) in CorruptionSounds)
            {
                if (paks.TypeOf(id) != "CAUD") { say($"gun shots: no {role} sound"); continue; }
                Caud3 c = Caud3.Load(paks.Get(id));
                (ulong csmp, float volume, int pitch, int spread) = c.Entries[0];
                (short[] pcm, int rate, bool _, int loopStart) = Caud3.Decode(paks.Get(csmp));
                sounds.Add(new Sound(role, pcm, rate, volume, pitch, spread, loopStart, role == "charge" ? c.FadeOuts[0] : 0));
            }
            Pak3 first = paks.Paks[0];
            Export("mp3", first.Name, (n, t) => first.Names.FirstOrDefault(x => x.Value.Name == n && x.Value.Type == t).Key is var id and not 0 ? Part.Fold(id) : 0,
                id => full.ContainsKey(id) ? paks.TypeOf(Full(id)) : null, id => paks.Get(Full(id)), (id, dir) => Model3(paks.Get(Full(id)), id, dir, say), sounds, gunDir, say);
        }

        static void Export(string rules, string pakName, Func<string, string, uint> named, Func<uint, string?> typeOf, Func<uint, byte[]> get,
            Func<uint, string, (uint Texture, bool Added)?> model, List<Sound> sounds, string gunDir, Action<string> say)
        {
            bool mp3 = rules == "mp3", echoes = rules == "mp2";
            string dir = Path.Combine(gunDir, Dir);
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
            Directory.CreateDirectory(dir);
            var cfg = new StringBuilder($"game {rules}\n");
            var todo = new Queue<uint>();
            foreach ((string role, string name, string type) in new[] { ("shot", "PowerBeam", "WPSC"), ("chargeshot", "PowerBall", "WPSC"), ("smoke", "ShotSmoke", "PART") })
            {
                uint id = named(name, type);
                if (id == 0) { say($"gun shots: no {name} in {pakName}"); continue; }
                cfg.Append($"role {role} {type} {id:x8}\n");
                todo.Enqueue(id);
            }
            var done = new HashSet<uint>();
            var textures = new SortedSet<uint>();
            var missing = new List<uint>();
            int files = 0, models = 0;
            while (todo.Count > 0)
            {
                uint id = todo.Dequeue();
                if (id is 0 or UInt32.MaxValue || !done.Add(id)) continue;
                if (typeOf(id) is not string type) { missing.Add(id); continue; }
                if (type == "CMDL")
                {
                    if (model(id, dir) is not (uint tex, bool added)) continue;
                    textures.Add(tex);
                    if (added) cfg.Append($"added {id:x8}\n");
                    models++;
                    continue;
                }
                byte[] b = get(id);
                if (!mp3 && type == "WPSC") b = AsUsa(b, echoes);
                if (!mp3 && !echoes && type == "DPSC") b = AsUsaMark(b);
                IEnumerable<(string Type, uint Id)> deps;
                switch (type)
                {
                    case "WPSC":
                    {
                        Wpsc w = Wpsc.Load(b, mp3, echoes);
                        deps = ShotParts.Select(p => (p.Type, w.AssetId(p.Tag))).Concat(new[] { "B1TX", "B2TX", "TTEX" }.Select(t => ("TXTR", w.AssetId(t))));
                        break;
                    }
                    case "PART":
                    {
                        Part p = Part.Load(b, mp3, echoes);
                        if (EchoVisorOnly(p)) continue;
                        deps = p.Dependencies();
                        break;
                    }
                    case "SWHC":
                        deps = new[] { ("TXTR", Part.Swoosh.Load(b, mp3).Texture) };
                        break;
                    case "CRSC":
                    {
                        // what a plain wall gets: its effect and its mark; Corruption's also what a living thing gets
                        Crsc c = Crsc.Load(b, mp3);
                        deps = new[] { ("PART", c.DefaultEffect), ("DPSC", c.DefaultDecal), ("PART", mp3 ? c.BodyEffect : 0) };
                        break;
                    }
                    case "DPSC":
                        deps = Part.Dpsc.Load(b, mp3).Dependencies().Where(d => d.Type == "TXTR");
                        break;
                    default:
                        say($"gun shots: {type} {id:x8} not used");
                        continue;
                }
                File.WriteAllBytes(Path.Combine(dir, $"{id:x8}.{type.ToLowerInvariant()}"), b);
                files++;
                foreach ((string t, uint dep) in deps)
                {
                    if (dep is 0 or UInt32.MaxValue) continue;
                    if (t == "TXTR") textures.Add(dep);
                    else todo.Enqueue(dep);
                }
            }
            foreach (Sound s in sounds)
            {
                MusyX.WriteWav(Path.Combine(dir, s.Role + ".wav"), s.Pcm, s.Rate);
                cfg.Append(FormattableString.Invariant($"sound {s.Role} {s.Volume:R} {s.Pitch} {s.Spread} {s.LoopStart} {s.FadeMs}\n"));
            }
            var notes = new List<string>();
            int pngs = textures.Count(t => Prime1Fx.Png(typeOf(t) != null ? get(t) : null, t, dir, notes));
            foreach (string n in notes) say(n);
            File.WriteAllText(Path.Combine(dir, Cfg), cfg.ToString());
            say($"gun shots: {files} files, {models} models, {pngs} of {textures.Count} textures, {sounds.Count} sounds"
                + (missing.Count > 0 ? $"; not found: {string.Join(" ", missing.Select(m => m.ToString("x8")))}" : ""));
        }

        // a Corruption model particle's model, when it is one glowing texture (a single INCA pass): its texture's id
        // Retro's later discs carry flags of their own on the Power Beam's charged shot: the Trilogy adds FC60, SPS2 and SPS1 to
        // Prime 1's (the USA disc has no such properties), and it and the Japanese Echoes turn on FC60 in Echoes' (off on the
        // USA disc). Nothing here reads them; the shot is written as the USA disc has it, so every disc makes the same cannon
        // (OutputPrints)
        static byte[] AsUsa(byte[] b, bool echoes)
        {
            var o = new List<byte>(b);
            foreach (string tag in echoes ? new[] { "FC60" } : new[] { "FC60", "SPS2", "SPS1" })
            {
                int at = CollectionsMarshal.AsSpan(o).IndexOf(Encoding.ASCII.GetBytes(tag + "CNST"));
                if (at < 0 || at + 9 > o.Count) continue;
                if (echoes) o[at + 8] = 0;
                else o.RemoveRange(at, 9);
            }
            if (o.Count == b.Length) return o.ToArray();
            // a resource ends in FF up to a whole 32 bytes
            while (o.Count > 0 && o[^1] == 0xFF) o.RemoveAt(o.Count - 1);
            while (o.Count % 32 != 0) o.Add(0xFF);
            return o.ToArray();
        }

        // (and the Trilogy's wall mark of that shot turns by 0 to 360 degrees at random where the USA disc's turns by -360 to 360:
        // the same marks, written as the USA disc has them)
        static byte[] AsUsaMark(byte[] b)
        {
            b = (byte[])b.Clone();
            foreach (string tag in new[] { "1ROT", "2ROT" })
            {
                int at = b.AsSpan().IndexOf(Encoding.ASCII.GetBytes(tag + "IRNDCNST\0\0\0\0CNST\u0043"));
                if (at >= 0 && b[at + 21] == 0xB4) (b[at + 12], b[at + 13]) = (0xC3, 0xB4);
            }
            return b;
        }

        static (uint, bool)? Model3(byte[] b, uint id, string dir, Action<string> say)
        {
            Cmdl3 m = Cmdl3.Load(b);
            if (m.Materials.Length != 1 || m.Materials[0].Passes.Count != 1 || m.Materials[0].Passes[0].Tex == UInt64.MaxValue)
            {
                say($"gun shots: model {id:x8} is not one texture: not used");
                return null;
            }
            uint tex = Part.Fold(m.Materials[0].Passes[0].Tex);
            GunFx.WriteModel(m.Positions, m.Uv0, m.Triangles, tex, id, dir);
            // (material flag 0x20, light added to what is behind: over the whole disc no material has it with a base colour
            // unless it is a see-through one, 0x8)
            return (tex, (m.Materials[0].Flags & 0x28) == 0x20);
        }
    }
}
