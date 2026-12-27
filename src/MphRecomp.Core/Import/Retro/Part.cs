using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace MphRecomp.Import.Retro
{
    // A Retro particle generator (PART, "GPSM": Metroid Prime 1 / Echoes): a list of 4-character properties, each an
    // element tree (int / real / vector / colour / mod-vector / emitter / texture elements, every node a 4-character
    // class id and its children), read the way the game reads it: Metaforce's CParticleDataFactory (a reverse-engineered Prime 1
    // engine, https://github.com/AxioDL/metaforce, MIT License, Copyright (c) Metaforce Contributors). Only parsed here;
    // Core Campaign/RetroParticles.cs runs it.
    // Corruption (mp3: true; docs/MP3_HYPER_EFFECTS_FORMATS.md, from our own survey of the disc): the same grammar with
    // 64-bit asset ids (kept as Fold(id) so everything downstream stays 32-bit), 20-byte KSSM entries, a few new
    // properties (PBDM blend mode replaces AAPH) and elements (KEYF, KPIN, GTCP, RNDV, CFDL, colour MULT/ADD_/SUB_, VRTC,
    // SPHV, TEXP); a property it does not name is read as whichever kind parses (its value unused). Added for the Dark
    // Samus Hyper Mode thread, 2026-10-12.
    public sealed class Part
    {
        // a Corruption 64-bit id as the 32-bit one we key by (all ones stays "none")
        public static uint Fold(ulong id) => id == UInt64.MaxValue ? UInt32.MaxValue : (uint)(id ^ (id >> 32));
        public static ulong U64(byte[] b, int o) => System.Buffers.Binary.BinaryPrimitives.ReadUInt64BigEndian(b.AsSpan(o, 8));

        public const uint Magic = 0x4750534D;   // "GPSM"

        // what an element evaluates to
        public enum Cat : byte { Int, Real, Vector, Color, ModVector, Emitter, Texture, Bool, Asset }

        public sealed class Elem
        {
            public Cat Cat;
            public string Kind = "";        // "CNST", "RAND", ... (Bool: "BOOL"; Asset: the referenced type)
            public float F;                 // Real CNST
            public int I;                   // Int CNST
            public bool B;                  // Bool
            public uint Id;                 // Texture / Asset: the resource id (0 = none)
            public Elem?[] Kids = Array.Empty<Elem?>();
            // KEYE / KEYP: values (1, 3 or 4 floats per key; ints as floats), percent keys, loop + its range
            public float[]? Keys;
            public bool Percent, Loop;
            public int LoopStart, LoopEnd;
            // KEYF (Corruption): the driver value at the first key (F: keys per driver unit)
            public float KeyStart;
            // ISWT of an ADVn that reads its own PAPn (last frame's value plus a step: the Grenchler's 543f0fa7, its debris'
            // turn): run frame by frame back to its first value whatever the library's rules (RetroParticles EvalReal)
            public bool ReadsItself;
            public Elem? Kid(int i) => i < Kids.Length ? Kids[i] : null;
            public override string ToString() => Kind;
        }

        // KSSM: systems spawned at given frames of this one
        public readonly record struct Spawn(int Frame, uint Part);

        public readonly Dictionary<string, Elem?> Props = new(StringComparer.Ordinal);
        public readonly List<Spawn> Spawns = new();
        public int SpawnEndFrame;
        public bool Echoes { get; internal set; }  // read from Echoes (RetroParticleSystem keys its KEYE by it)
        public bool Mp3 { get; internal set; }     // read from Corruption

        public Elem? this[string tag] => Props.TryGetValue(tag, out Elem? e) ? e : null;
        public bool Flag(string tag) => this[tag]?.B ?? false;

        // the resources this one needs: textures, child systems (PART / SWHC / ELSC), particle models
        public IEnumerable<(string Type, uint Id)> Dependencies()
        {
            var seen = new HashSet<(string, uint)>();
            foreach (Elem? e in Props.Values)
            {
                foreach ((string t, uint id) in Assets(e))
                {
                    if (id != 0 && id != UInt32.MaxValue && seen.Add((t, id))) yield return (t, id);
                }
            }
            foreach (Spawn s in Spawns)
            {
                if (s.Part != 0 && s.Part != UInt32.MaxValue && seen.Add(("PART", s.Part))) yield return ("PART", s.Part);
            }
        }

        static IEnumerable<(string, uint)> Assets(Elem? e)
        {
            if (e == null) yield break;
            if (e.Cat == Cat.Texture && e.Id != 0) yield return ("TXTR", e.Id);
            if (e.Cat == Cat.Asset && e.Id != 0) yield return (e.Kind, e.Id);
            foreach (Elem? k in e.Kids)
            {
                foreach ((string, uint) x in Assets(k)) yield return x;
            }
        }

        // echoes: Echoes' (32-bit ids like Prime 1, with most of Corruption's newer properties and elements already, and its
        // ellipsoid emitter ELPS); added for the Shooting Gallery turret's effects, 2026-10-16
        public static Part Load(byte[] b, bool mp3 = false, bool echoes = false)
        {
            var r = new Reader(b) { Mp3 = mp3, Echoes = echoes };
            bool ext = mp3 || echoes;
            if (r.U32() != Magic) throw new InvalidDataException("not a particle generator (GPSM)");
            var p = new Part { Echoes = echoes, Mp3 = mp3 };
            while (true)
            {
                string tag = r.Tag();
                if (tag == "_END") break;
                if (tag == "KSSM")
                {
                    if (r.Tag() == "CNST")
                    {
                        r.U32(); r.U32();
                        p.SpawnEndFrame = r.I32();
                        r.U32();
                        int frames = r.I32();
                        for (int i = 0; i < frames; i++)
                        {
                            int frame = r.I32(), n = r.I32();
                            for (int j = 0; j < n; j++)
                            {
                                uint id = r.Id();
                                r.Skip(12);     // MP1: 3 u32; Corruption: "PART" + 2 u32 after its wider id
                                p.Spawns.Add(new Spawn(frame, id));
                            }
                        }
                    }
                    continue;
                }
                p.Props[tag] = tag switch
                {
                    "PSIV" or "PSOV" or "ILOC" or "IVEC" or "POFS" or "PMOP" or "PMRT" or "PMSC" or "SSPO" or "SEPO" or "LOFF"
                        or "LDIR" => r.Vector(),
                    "PSVM" or "VEL1" or "VEL2" or "VEL3" or "VEL4" => r.Mod(),
                    "VAV1" or "VAV2" or "VAV3" when mp3 || echoes => r.Vector(),
                    "DFLG" when echoes => r.Flags(),
                    "PSTS" or "GRTE" or "SIZE" or "ROTA" or "LENG" or "WIDT" or "LINT" or "LFOR" or "LSLA" or "ADV1" or "ADV2"
                        or "ADV3" or "ADV4" or "ADV5" or "ADV6" or "ADV7" or "ADV8" => r.Real(),
                    "PSLT" or "PSWT" or "MBSP" or "MAXP" or "LTME" or "SEED" or "NCSY" or "CSSD" or "NDSY" or "PISY" or "SISY"
                        or "SSSD" or "SESD" or "LTYP" or "LFOT" => r.Int(),
                    "LIT_" or "ORNT" or "RSOP" or "AAPH" or "ZBUF" or "SORT" or "MBLR" or "VMD1" or "VMD2" or "VMD3" or "VMD4"
                        or "CIND" or "PMAB" or "PMUS" or "PMOO" or "LINE" or "FXLL" or "OPTS" => r.Bool(),
                    "EMTR" => r.Emitter(),
                    "COLR" or "PMCL" or "LCLR" => r.Color(),
                    "TEXR" or "TIND" => r.Texture(),
                    "PMDL" => r.Asset("CMDL"),
                    "ICTS" or "IDTS" or "IITS" => r.Asset("PART"),
                    "SSWH" => r.Asset("SWHC"),
                    "SELC" => r.Asset("ELSC"),
                    // Corruption's own
                    "PBDM" or "MBDM" or "XTAD" or "ALSC" when ext => r.Int(),
                    "ISVF" or "SVEO" when ext => r.Real(),
                    "STOP" or "RDOP" or "INDM" or "VGD1" or "VGD2" or "VGD3" or "VGD4" or "VMPC" or "DBPS" when ext => r.Bool(),
                    "PMOV" when ext => r.Vector(),
                    _ when ext => r.Any(tag),
                    _ => throw new InvalidDataException($"particle property {tag} at {r.O - 4:x} is not known"),
                };
            }
            for (char n = '1'; n <= '8'; n++)
            {
                if (p["ADV" + n] is Elem { Kind: "ISWT" } adv) adv.ReadsItself = Reads(adv, "PAP" + n);
            }
            return p;
        }

        static bool Reads(Elem e, string kind)
        {
            if (e.Kind == kind) return true;
            foreach (Elem? k in e.Kids) if (k != null && Reads(k, kind)) return true;
            return false;
        }

        // A swoosh (SWHC, "SWSH"): a ribbon trailing the system that owns it (a PART's SSWH), read like a PART: Metaforce's
        // CParticleSwooshDataFactory (same element grammar). Only parsed here; the Pirate Blaster's shot draws it (app
        // CampaignRenderer.BlasterFx.cs). Added for the Pirate Blaster thread, 2026-10-10.
        public sealed class Swoosh
        {
            public const uint Magic = 0x53575348;   // "SWSH"
            public readonly Dictionary<string, Elem?> Props = new(StringComparer.Ordinal);
            public Elem? this[string tag] => Props.TryGetValue(tag, out Elem? e) ? e : null;
            public bool Flag(string tag) => this[tag]?.B ?? false;

            public static Swoosh Load(byte[] b, bool mp3 = false)
            {
                var r = new Reader(b) { Mp3 = mp3 };
                if (r.U32() != Magic) throw new InvalidDataException("not a swoosh (SWSH)");
                var w = new Swoosh();
                while (true)
                {
                    string tag = r.Tag();
                    if (tag == "_END") break;
                    w.Props[tag] = tag switch
                    {
                        "PSLT" or "LENG" or "SIDE" or "SPLN" or "TSPN" => r.Int(),
                        "TIME" or "LRAD" or "RRAD" or "IROT" or "ROTM" => r.Real(),
                        "COLR" => r.Color(),
                        "POFS" or "IVEL" or "NPOS" => r.Vector(),
                        "VELM" or "VLM2" => r.Mod(),
                        "TEXR" => r.Texture(),
                        "LLRD" or "CROS" or "VLS1" or "VLS2" or "SROT" or "WIRE" or "TEXW" or "AALP" or "ZBUF" or "ORNT" or "CRND"
                            => r.Bool(),
                        "SBDM" when mp3 => r.Int(),
                        "YROT" when mp3 => r.Real(),
                        "CLTX" when mp3 => r.Bool(),
                        _ when mp3 => r.Any(tag),
                        _ => throw new InvalidDataException($"swoosh property {tag} at {r.O - 4:x} is not known"),
                    };
                }
                return w;
            }

            public uint Texture => this["TEXR"]?.Id ?? 0;
        }

        // A decal (DPSC, "DPSM"): what a shot leaves on the wall it hits (a CRSC's DDCL), read like a PART: PrimeDecomp's
        // CDecalDataFactory (same element grammar). Two quads (1 / 2: texture, colour, size, rotation, offset, life,
        // additive) and an optional model (DM*). Prime's CDecal draws a quad +-SZE in the hit's XZ plane (+Y = the
        // surface normal), its rotation (degrees about +Y) taken once, colour and size by the decal's age. Quad(n) gives
        // that quad as a one-particle PMUS system, so RetroParticles runs and draws it. Added for the Hyper Beam's wall
        // mark (Corruption ba67a110), 2026-11-13.
        public sealed class Dpsc
        {
            public const uint Magic = 0x4450534D;   // "DPSM"
            public readonly Dictionary<string, Elem?> Props = new(StringComparer.Ordinal);
            public Elem? this[string tag] => Props.TryGetValue(tag, out Elem? e) ? e : null;

            public static Dpsc Load(byte[] b, bool mp3 = false)
            {
                var r = new Reader(b) { Mp3 = mp3 };
                if (r.U32() != Magic) throw new InvalidDataException("not a decal (DPSM)");
                var d = new Dpsc();
                while (true)
                {
                    string tag = r.Tag();
                    if (tag == "_END") break;
                    d.Props[tag] = tag switch
                    {
                        "1LFT" or "2LFT" or "DLFT" => r.Int(),
                        "1SZE" or "1ROT" or "2SZE" or "2ROT" => r.Real(),
                        "1OFF" or "2OFF" or "DMOP" or "DMRT" or "DMSC" => r.Vector(),
                        "1CLR" or "2CLR" or "DMCL" => r.Color(),
                        "1TEX" or "2TEX" => r.Texture(),
                        "1ADD" or "2ADD" or "DMAB" or "DMOO" => r.Bool(),
                        "DMDL" => r.Asset("CMDL"),
                        _ when mp3 => r.Any(tag),
                        _ => throw new InvalidDataException($"decal property {tag} at {r.O - 4:x} is not known"),
                    };
                }
                return d;
            }

            public IEnumerable<(string Type, uint Id)> Dependencies()
            {
                foreach (string t in new[] { "1TEX", "2TEX" })
                {
                    if (this[t] is Elem e && e.Id is not (0 or UInt32.MaxValue)) yield return ("TXTR", e.Id);
                }
                if (this["DMDL"] is Elem m && m.Id is not (0 or UInt32.MaxValue)) yield return ("CMDL", m.Id);
            }

            // quad n (1 or 2) as a PMUS system: one particle at the effect origin for nLFT frames, a square of nTEX scaled
            // 2 * nSZE across (PMUS corners are +-0.5), turned nROT about +Y, coloured nCLR; null when it has no texture
            // (echoes: run by Echoes' rules, RetroParticles.EchoesFull)
            // (prime1: by Prime 1's; neither: Corruption's. whole: its cannon's marks, see below)
            public Part? Quad(int n, bool echoes = false, bool prime1 = false, bool whole = false)
            {
                if (this[$"{n}TEX"] is not Elem tex || tex.Id is 0 or UInt32.MaxValue) return null;
                static Elem R(float f) => new() { Cat = Cat.Real, Kind = "CNST", F = f };
                static Elem I(int i) => new() { Cat = Cat.Int, Kind = "CNST", I = i };
                // nSZE is the square's whole width in Prime 1 and Echoes (their CDecal halves it before it sets the corners), and in
                // Corruption (rs5mp3_p.dol 0x80494844, 0x804939a8, corners 0x80493d68). The shipped Hyper Beam mark stays at the
                // +-nSZE it has always had; Corruption's cannon asks for the whole width
                float across = echoes || prime1 || whole ? 1 : 2;
                Elem size = this[$"{n}SZE"] is Elem s ? new Elem { Cat = Cat.Real, Kind = "MULT", Kids = new Elem?[] { s, R(across) } } : R(across);
                var p = new Part { Mp3 = !echoes && !prime1, Echoes = echoes };
                p.Props["PMUS"] = new Elem { Cat = Cat.Bool, Kind = "BOOL", B = true };
                // a decal draws only its quads (CDecal), never the system's sprite (RDOP's default would add a SIZE 0.1
                // billboard of nTEX, alpha-blended: quad 1's opaque-black glow showed as a dark square mid-mark)
                p.Props["RDOP"] = new Elem { Cat = Cat.Bool, Kind = "BOOL", B = false };
                p.Props["PMAB"] = new Elem { Cat = Cat.Bool, Kind = "BOOL", B = this[$"{n}ADD"]?.B ?? false };
                p.Props["TEXR"] = tex;
                p.Props["PMCL"] = this[$"{n}CLR"];
                p.Props["PMSC"] = new Elem { Cat = Cat.Vector, Kind = "CNST", Kids = new Elem?[] { size, R(1), size } };
                p.Props["PMRT"] = new Elem { Cat = Cat.Vector, Kind = "CNST", Kids = new Elem?[] { R(0), this[$"{n}ROT"] ?? R(0), R(0) } };
                p.Props["PMOP"] = this[$"{n}OFF"];
                p.Props["LTME"] = this[$"{n}LFT"] ?? I(1);
                p.Props["MAXP"] = I(1);
                p.Props["GRTE"] = R(1);
                p.Props["PSLT"] = I(1);
                return p;
            }
        }

        internal sealed class Reader
        {
            readonly byte[] _b;
            public int O;
            public bool Mp3;    // Corruption: 64-bit ids and its extra elements
            public bool Echoes; // Echoes: 32-bit ids, the extra elements
            bool Ext => Mp3 || Echoes;
            public Reader(byte[] b) { _b = b; }
            public uint Id()
            {
                if (!Mp3) return U32();
                ulong v = U64(_b, O);
                O += 8;
                return Fold(v);
            }
            public uint U32() { uint v = Be.U32(_b, O); O += 4; return v; }
            public int I32() { int v = Be.I32(_b, O); O += 4; return v; }
            public float F32() { float v = Be.F32(_b, O); O += 4; return v; }
            public void Skip(int n) => O += n;
            public string Tag() { string v = Encoding.Latin1.GetString(_b, O, 4); O += 4; return v; }

            static Elem E(Cat c, string k, params Elem?[] kids) => new() { Cat = c, Kind = k, Kids = kids };

            Elem Keys(Cat c, string k, int width)
            {
                var e = new Elem { Cat = c, Kind = k };
                e.Percent = U32() != 0;
                U32();
                e.Loop = _b[O] != 0; O += 2;
                e.LoopEnd = I32();
                e.LoopStart = I32();
                int n = I32();
                e.Keys = new float[n * width];
                for (int i = 0; i < e.Keys.Length; i++) e.Keys[i] = c == Cat.Int ? I32() : F32();
                return e;
            }

            // KEYF (Corruption): keys looked up by a driver element's value: a header (26 bytes: mode 2, 0, loop byte, a
            // byte, key count, loop start, the driver value at key 0, keys per driver unit), the key count again, the
            // keys (int32 in an int slot, else floats; a vector's 3 per key), then the driver (a real element)
            Elem KeyF(Cat c, int width = 1)
            {
                int st = O, hl = 0x16;
                for (int h = 0x14; h <= 0x22; h += 2)
                {
                    int n0 = Be.I32(_b, st + h), end = st + h + 4 + 4 * n0 * width;
                    if (n0 > 0 && n0 < 5000 && end + 4 <= _b.Length && IsTag(end))
                    {
                        hl = h;
                        break;
                    }
                }
                var e = new Elem { Cat = c, Kind = "KEYF", F = Be.F32(_b, st + hl - 4) };
                bool mp3 = Mp3 && hl == 0x1a;
                if (mp3)
                {
                    e.Loop = _b[st + 8] != 0;
                    e.LoopStart = Be.I32(_b, st + hl - 12);
                    e.KeyStart = Be.F32(_b, st + hl - 8);
                }
                O = st + hl;
                int n = I32();
                e.Keys = new float[n * width];
                for (int i = 0; i < e.Keys.Length; i++) e.Keys[i] = mp3 && c == Cat.Int ? I32() : F32();
                e.Kids = new[] { Real() };
                return e;
            }

            public bool IsTag(int at)
            {
                if (at + 4 > _b.Length) return false;
                for (int i = 0; i < 4; i++)
                {
                    byte ch = _b[at + i];
                    if (!(ch is >= (byte)'A' and <= (byte)'Z' || ch is >= (byte)'0' and <= (byte)'9' || ch == (byte)'_')) return false;
                }
                return true;
            }

            // a property this reader does not name (Corruption): the first kind that parses and lands on the next tag
            public Elem? Any(string tag)
            {
                int save = O;
                foreach (Func<Elem?> f in new Func<Elem?>[] { Bool, Int, Real, Vector, Color, Mod, Emitter, Texture })
                {
                    O = save;
                    try
                    {
                        Elem? v = f();
                        if (IsTag(O)) return v;
                    }
                    catch (Exception x) when (x is InvalidDataException or ArgumentOutOfRangeException or IndexOutOfRangeException)
                    {
                    }
                }
                throw new InvalidDataException($"property {tag} at {save - 4:x} is not known");
            }

            // Echoes' DFLG: CNST, a kind and its byte count, then the bits (BITF: 4 bytes)
            public Elem Flags()
            {
                Tag();
                string k = Tag();
                int n = I32();
                if (k == "BITF" && n == 4) return new Elem { Cat = Cat.Int, Kind = "CNST", I = I32() };
                O += Math.Max(0, n);
                return new Elem { Cat = Cat.Int, Kind = "CNST" };
            }

            public Elem? Bool()
            {
                Tag();
                var e = new Elem { Cat = Cat.Bool, Kind = "BOOL", B = _b[O] != 0 };
                O++;
                return e;
            }

            public Elem? Int()
            {
                string k = Tag();
                switch (k)
                {
                    case "NONE": return null;
                    case "CNST": return new Elem { Cat = Cat.Int, Kind = k, I = I32() };
                    case "KEYE": case "KEYP": return Keys(Cat.Int, k, 1);
                    case "TSCL": return E(Cat.Int, k, Real());
                    case "DETH": case "ADD_": case "MULT": case "MODU": case "RAND": case "IRND": case "SUB_":
                        return E(Cat.Int, k, Int(), Int());
                    case "CHAN": case "CLMP": case "SPAH": return E(Cat.Int, k, Int(), Int(), Int());
                    case "PULS": return E(Cat.Int, k, Int(), Int(), Int(), Int());
                    case "IMPL": case "ILPT": return E(Cat.Int, k, Int());
                    case "RTOI": return E(Cat.Int, k, Real(), Real());
                    case "GTCP": case "GAPC": case "GEMT": return E(Cat.Int, k);
                    case "KEYF" when Ext: return KeyF(Cat.Int);
                }
                throw new InvalidDataException($"int element {k} at {O - 4:x} is not known");
            }

            public Elem? Real()
            {
                string k = Tag();
                switch (k)
                {
                    case "NONE": return null;
                    case "CNST": return new Elem { Cat = Cat.Real, Kind = k, F = F32() };
                    case "KEYE": case "KEYP": return Keys(Cat.Real, k, 1);
                    case "SCAL": case "RLPT": return E(Cat.Real, k, Real());
                    case "SINE": case "CLMP": return E(Cat.Real, k, Real(), Real(), Real());
                    case "ADD_": case "MULT": case "RAND": case "IRND": case "LFTW": case "ISWT": case "SUB_":
                        return E(Cat.Real, k, Real(), Real());
                    case "DOTP": return E(Cat.Real, k, Vector(), Vector());
                    case "CHAN": return E(Cat.Real, k, Real(), Real(), Int());
                    case "PULS": return E(Cat.Real, k, Int(), Int(), Real(), Real());
                    case "PRLW": case "PSLL": case "PAP1": case "PAP2": case "PAP3": case "PAP4": case "PAP5": case "PAP6":
                    case "PAP7": case "PAP8": return E(Cat.Real, k);
                    case "VXTR": case "VYTR": case "VZTR": case "VMAG": return E(Cat.Real, k, Vector());
                    case "CLTN": case "CEQL": return E(Cat.Real, k, Real(), Real(), Real(), Real());
                    case "CRNG": return E(Cat.Real, k, Real(), Real(), Real(), Real(), Real());
                    case "CEXT": return E(Cat.Real, k, Int());
                    case "ITRL": return E(Cat.Real, k, Int(), Real());
                    case "GTCR": case "GTCG": case "GTCB": case "GTCA": return E(Cat.Real, k, Color());
                    case "KEYF" when Ext: return KeyF(Cat.Real);
                    case "KPIN" when Ext: return E(Cat.Real, k, Real());
                    case "GTCP" when Ext: return E(Cat.Real, k);
                    case "OCSP" when Ext: return E(Cat.Real, k, Int()); // up and down over n frames each (RetroParticles.EvalReal)
                    case "TOCS" when Ext: return E(Cat.Real, k, Bool(), Int(), Int(), Int());   // Echoes, in a Splinter effect: shape read from the disc, meaning not known
                }
                throw new InvalidDataException($"real element {k} at {O - 4:x} is not known");
            }

            public Elem? Vector()
            {
                string k = Tag();
                switch (k)
                {
                    case "NONE": return null;
                    case "CNST": return E(Cat.Vector, k, Real(), Real(), Real());
                    case "KEYE": case "KEYP": return Keys(Cat.Vector, k, 3);
                    case "ANGC": return E(Cat.Vector, k, Real(), Real(), Real(), Real(), Real());
                    case "CONE": return E(Cat.Vector, k, Vector(), Real());
                    case "CIRC": return E(Cat.Vector, k, Vector(), Vector(), Real(), Real(), Real());
                    case "CCLU": return E(Cat.Vector, k, Vector(), Vector(), Int(), Real());
                    case "ADD_": case "MULT": case "SUB_": return E(Cat.Vector, k, Vector(), Vector());
                    case "CHAN": return E(Cat.Vector, k, Vector(), Vector(), Int());
                    case "PULS": return E(Cat.Vector, k, Int(), Int(), Vector(), Vector());
                    case "RTOV": return E(Cat.Vector, k, Real());
                    case "PLOC": case "PLCO": case "PVEL": case "PSOF": case "PSOU": case "PSOR": case "PSTR": return E(Cat.Vector, k);
                    case "CTVC": return E(Cat.Vector, k, Color());
                    // Corruption, of the bolt being born: where its start emitter put it, and that start's velocity made 1 long
                    // (rs5mp3_p.dol 0x803e46d8 / 0x803e4660; PowerChargePost's arc 842a6a45, FEMT), no arguments
                    case "PITR" or "PINV" when Mp3: return E(Cat.Vector, k);
                    case "RNDV" when Ext: return E(Cat.Vector, k, Real());
                    case "PNCV" when Ext: return E(Cat.Vector, k);   // Echoes, no arguments (Splinter PMOV, under PMOO false)
                    case "NORM" when Ext: return E(Cat.Vector, k, Vector());   // Echoes: the vector's direction, one long
                    // Echoes: a vector kept from the particle's birth (the two slots key its Y, Z beside X on the element)
                    case "KPIN" when Ext: return E(Cat.Vector, k, Vector(), new Elem { Cat = Cat.Real, Kind = "SLOT" }, new Elem { Cat = Cat.Real, Kind = "SLOT" });
                    // Echoes: the particle's own vector parameter n (VAVn), no arguments (PowerCharge's f033703c: COLR = VRTC(PAP1, ...))
                    case "PAP1" or "PAP2" or "PAP3" or "PAP4" or "PAP5" or "PAP6" or "PAP7" or "PAP8" when Ext: return E(Cat.Vector, k);
                    case "KEYF" when Ext: return KeyF(Cat.Vector, 3);
                }
                throw new InvalidDataException($"vector element {k} at {O - 4:x} is not known");
            }

            public Elem? Color()
            {
                string k = Tag();
                switch (k)
                {
                    case "NONE": return null;
                    case "CNST": return E(Cat.Color, k, Real(), Real(), Real(), Real());
                    case "KEYE": case "KEYP": return Keys(Cat.Color, k, 4);
                    case "FADE": return E(Cat.Color, k, Color(), Color(), Real());
                    case "CFDE": return E(Cat.Color, k, Color(), Color(), Real(), Real());
                    case "CHAN": return E(Cat.Color, k, Color(), Color(), Int());
                    case "PULS": return E(Cat.Color, k, Int(), Int(), Color(), Color());
                    case "PCOL": return E(Cat.Color, k);
                    case "CFDL" or "MULT" or "ADD_" or "SUB_" when Ext: return E(Cat.Color, k, Color(), Color());
                    case "VRTC" when Ext: return E(Cat.Color, k, Vector(), Real());
                    case "MDAO" when Ext: return E(Cat.Color, k, Color(), Real());   // Echoes: a colour with its alpha scaled
                    // Echoes: the colour at birth, kept per particle (the three slots key its G, B, A beside R on the element)
                    case "KPIN" when Ext: return E(Cat.Color, k, Color(), new Elem { Cat = Cat.Real, Kind = "SLOT" }, new Elem { Cat = Cat.Real, Kind = "SLOT" }, new Elem { Cat = Cat.Real, Kind = "SLOT" });
                }
                throw new InvalidDataException($"colour element {k} at {O - 4:x} is not known");
            }

            public Elem? Mod()
            {
                string k = Tag();
                switch (k)
                {
                    case "NONE": return null;
                    case "CNST": return E(Cat.ModVector, k, Real(), Real(), Real());
                    case "GRAV": case "SPOS": return E(Cat.ModVector, k, Vector());
                    case "WIND": return E(Cat.ModVector, k, Vector(), Real());
                    case "EXPL": return E(Cat.ModVector, k, Real(), Real());
                    case "CHAN": return E(Cat.ModVector, k, Mod(), Mod(), Int());
                    case "PULS": return E(Cat.ModVector, k, Int(), Int(), Mod(), Mod());
                    case "IMPL": case "LMPL": case "EMPL": return E(Cat.ModVector, k, Vector(), Real(), Real(), Real(), Bool());
                    case "SWRL": return E(Cat.ModVector, k, Vector(), Vector(), Real(), Real());
                    case "BNCE": return E(Cat.ModVector, k, Vector(), Vector(), Real(), Real(), Bool());
                    case "SPHV" when Ext: return E(Cat.ModVector, k, Vector(), Real(), Mod());
                    case "SWLC" when Ext: return E(Cat.ModVector, k, Real(), Real()); // Corruption: a room's own pull (none on a cannon's hit)
                }
                throw new InvalidDataException($"mod-vector element {k} at {O - 4:x} is not known");
            }

            public Elem? Emitter()
            {
                string k = Tag();
                switch (k)
                {
                    case "NONE": return null;
                    case "SETR":
                    {
                        // ILOC <vector> IVEC <vector>, read as the simple emitter
                        Elem? pos = null, vel = null;
                        if (Tag() == "ILOC")
                        {
                            pos = Vector();
                            if (Tag() == "IVEC") vel = Vector();
                        }
                        return E(Cat.Emitter, "SEMR", pos, vel);
                    }
                    case "SEMR": return E(Cat.Emitter, k, Vector(), Vector());
                    case "SPHE": return E(Cat.Emitter, k, Vector(), Real(), Real());
                    case "ASPH": return E(Cat.Emitter, k, Vector(), Real(), Real(), Real(), Real(), Real(), Real());
                    // Echoes' ellipsoid emitter: centre, radii (per axis), a third vector, speed, a flag (read off the turret's
                    // explosion 934afcf0; RetroParticles runs it as a point in the ellipsoid, out from the centre at the speed)
                    case "ELPS" when Ext: return E(Cat.Emitter, k, Vector(), Vector(), Vector(), Real(), Bool());
                }
                throw new InvalidDataException($"emitter element {k} at {O - 4:x} is not known");
            }

            public Elem? Texture()
            {
                string k = Tag();
                if (k == "NONE") return null;
                uint id = Tag() != "NONE" ? Id() : 0;
                if (k == "CNST") return new Elem { Cat = Cat.Texture, Kind = k, Id = id };
                if (k == "TEXP" && Ext)
                {
                    // an atlas frame picked by a real: tile width, height (ints), the frame (real)
                    var e = new Elem { Cat = Cat.Texture, Kind = k, Id = id };
                    e.Kids = new[] { Int(), Int(), Real() };
                    return e;
                }
                if (k == "ATEX")
                {
                    var e = new Elem { Cat = Cat.Texture, Kind = k, Id = id };
                    e.Kids = new[] { Int(), Int(), Int(), Int(), Int(), Bool() };   // tile w, h, stride w, h, cycle frames, loop
                    return e;
                }
                throw new InvalidDataException($"texture element {k} at {O - 8:x} is not known");
            }

            public Elem? Asset(string type)
            {
                if (Tag() == "NONE") return null;
                return new Elem { Cat = Cat.Asset, Kind = type, Id = Id() };
            }
        }
    }

    // A Retro collision response table (CRSC, "CRSM"): the effects and sounds a weapon's hit plays per surface. Prime 1:
    // tagged entries, each "CNST" + an id (particle effects: PART, decals: DPSC, sounds: a sound id) until "_END". Only
    // the default effect (DEFS), its sound (DSFX) and its decal (DDCL) are used for now.
    public sealed class Crsc
    {
        public readonly Dictionary<string, uint> Ids = new(StringComparer.Ordinal);
        public uint DefaultEffect => Ids.TryGetValue("DEFS", out uint v) ? v : 0;
        public uint DefaultSound => Ids.TryGetValue("DSFX", out uint v) ? v : UInt32.MaxValue;
        public uint DefaultDecal => Ids.TryGetValue("DDCL", out uint v) ? v : 0;  // a DPSC (Part.Dpsc)
        public uint BodyEffect => Ids.TryGetValue("CRTS", out uint v) ? v : 0;    // a living thing's (Corruption)

        public static Crsc Load(byte[] b, bool mp3 = false)
        {
            if (Encoding.Latin1.GetString(b, 0, 4) != "CRSM") throw new InvalidDataException("not a collision response table (CRSM)");
            var c = new Crsc();
            int o = 4;
            while (o + 4 <= b.Length)
            {
                string tag = Encoding.Latin1.GetString(b, o, 4); o += 4;
                if (tag == "_END") break;
                string kind = Encoding.Latin1.GetString(b, o, 4); o += 4;
                if (kind == "NONE") continue;
                if (mp3)
                {
                    c.Ids[tag] = Part.Fold(Part.U64(b, o)); // Corruption: 64-bit ids (its sounds are CAUD ids)
                    o += 8;
                }
                else
                {
                    c.Ids[tag] = Be.U32(b, o);
                    o += 4;
                }
            }
            return c;
        }
    }
}
