using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace MphRecomp.Online
{
    // A custom map's public copy (.shmap, docs/MAP_EDITOR.md 9.1) as anything that keeps one checks it: the game
    // (MapPublish.Load, which then reads the faces and builds the room) and our server's map list (9.3 L1, SecondHunt.Server
    // HubMaps.cs, which never builds it). Here in Online/ because the server compiles only these files; MapPublish signs
    // and verifies with the same code, so the two can't disagree about what a valid copy is.
    //   signature.json  the creator's public key (SubjectPublicKeyInfo, base64) and an ECDSA P-256 signature over every other
    //                   entry's name and SHA-256 (Message)
    //   public.json     MapPublish.Info: the facts below are read from it here
    public static class MapCopyCheck
    {
        // 9.3 S1 (a server reads players' files): at most this many bytes unpacked from one copy, all entries together (a
        // full map at MapCompiler.TriangleHardLimit unpacks to about 70 MB), and at most this many entries
        public const long MaxUnpackedBytes = 160L << 20;
        public const int MaxEntries = 4096;

        // the map's name on the network: SHMAP_ + the first 12 hex digits of the file's SHA-256 (MapShare.Token)
        public static string Token(ReadOnlySpan<byte> bytes) => MapBlockNames.TokenPrefix + Convert.ToHexString(SHA256.HashData(bytes))[..12];

        // the creator key's fingerprint (public.json Creator)
        public static string KeyId(byte[] spki) => Convert.ToHexString(SHA256.HashData(spki))[..16].ToLowerInvariant();

        // what the signature covers: each entry's name and SHA-256, in the signature's order
        public static byte[] Message(IEnumerable<(string Name, byte[] Data)> entries)
        {
            var sb = new StringBuilder();
            foreach ((string name, byte[] data) in entries) sb.Append(name).Append('\n').Append(Convert.ToHexString(SHA256.HashData(data))).Append('\n');
            return Encoding.UTF8.GetBytes(sb.ToString());
        }

        public sealed class SignatureFile
        {
            public string Key { get; set; } = "";         // SubjectPublicKeyInfo, base64
            public string Value { get; set; } = "";       // over Message(entries)
            public List<string> Entries { get; set; } = new();
        }

        // a public copy's entries (name, bytes) once its signature checks out, and the signing key; InvalidDataException when
        // it has no public.json, too many entries or unpacks past the cap (checked against the sizes the zip says before
        // anything is read, then held to while reading), or wasn't signed as it is
        public static (List<(string Name, byte[] Data)> Entries, byte[] Key) ReadSigned(ZipArchive zip)
        {
            if (zip.Entries.Count > MaxEntries) throw new InvalidDataException($"{zip.Entries.Count} entries, more than a public map has");
            long unpacked = 0;
            byte[] Entry(string name)
            {
                ZipArchiveEntry e = zip.GetEntry(name) ?? throw new InvalidDataException($"no {name}");
                // (one buffer of the size the zip says, never a growing one)
                if (e.Length < 0 || unpacked + e.Length > MaxUnpackedBytes) throw new InvalidDataException($"unpacks past {MaxUnpackedBytes >> 20} MB");
                unpacked += e.Length;
                byte[] data = new byte[e.Length];
                using Stream s = e.Open();
                int at = 0, n;
                while (at < data.Length && (n = s.Read(data, at, data.Length - at)) > 0) at += n;
                if (at != data.Length || s.ReadByte() >= 0) throw new InvalidDataException($"{name} isn't the size the file says");
                return data;
            }
            if (zip.GetEntry("public.json") == null) throw new InvalidDataException("not a public map (no public.json)");
            SignatureFile sig = JsonSerializer.Deserialize<SignatureFile>(Entry("signature.json")) ?? throw new InvalidDataException("empty signature.json");
            var names = zip.Entries.Select(e => e.FullName).Where(n => n != "signature.json" && !n.EndsWith('/')).ToHashSet();
            if (sig.Entries == null || !names.SetEquals(sig.Entries)) throw new InvalidDataException("the signature doesn't cover the file's entries (changed after publishing)");
            var entries = sig.Entries.Select(n => (n, Entry(n))).ToList();
            byte[] spki = Convert.FromBase64String(sig.Key);
            using (var key = ECDsa.Create())
            {
                key.ImportSubjectPublicKeyInfo(spki, out _);
                if (!key.VerifyData(Message(entries), Convert.FromBase64String(sig.Value), HashAlgorithmName.SHA256))
                    throw new InvalidDataException("the signature doesn't match (changed after publishing)");
            }
            return (entries, spki);
        }

        // what the map list keeps and shows of a copy (public.json's names; MapPublish.Info is the full form)
        public sealed class Facts
        {
            public string Token = "", MapId = "", Creator = "", Title = "", Author = "";
            public int MapVersion, Format, SettingsVersion;
            public bool AllowRemix, HasRights;
            public string? RightsSource, Pack;
            public List<string> Credits = new(), Licence = new(), Modes = new();
        }

        public const int MaxMapIdLength = 64, MaxLines = 64, MaxLineLength = 400;

        // a public copy's bytes checked as the map list takes them: its token, its signature, and public.json's facts (the
        // creator id must be the signing key's). Anything a damaged or hostile file throws comes out as InvalidDataException
        public static Facts Check(byte[] bytes)
        {
            try
            {
                using var zip = new ZipArchive(new MemoryStream(bytes, writable: false), ZipArchiveMode.Read);
                (List<(string Name, byte[] Data)> entries, byte[] spki) = ReadSigned(zip);
                using JsonDocument doc = JsonDocument.Parse(entries.First(e => e.Name == "public.json").Data);
                JsonElement root = doc.RootElement;
                if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException("public.json isn't an object");
                var f = new Facts
                {
                    Token = Token(bytes),
                    Format = Int(root, "Format"),
                    MapId = Str(root, "MapId"),
                    MapVersion = Int(root, "MapVersion"),
                    Creator = Str(root, "Creator"),
                    AllowRemix = root.TryGetProperty("AllowRemix", out JsonElement r) && r.ValueKind == JsonValueKind.True,
                    HasRights = root.TryGetProperty("Rights", out JsonElement rt) && rt.ValueKind == JsonValueKind.String,
                    RightsSource = root.TryGetProperty("RightsSource", out JsonElement rs) && rs.ValueKind == JsonValueKind.String ? Cut(rs.GetString()) : null,
                    Pack = root.TryGetProperty("Pack", out JsonElement p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null,
                    Credits = Lines(root, "Credits"),
                    Licence = Lines(root, "Licence"),
                };
                if (Str(root, "Kind") != "map") throw new InvalidDataException("not a map");
                if (f.Creator != KeyId(spki)) throw new InvalidDataException("the creator id doesn't match the signing key");
                if (f.MapId.Length == 0 || f.MapId.Length > MaxMapIdLength || !f.MapId.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
                    throw new InvalidDataException("no usable map id");
                if (f.MapVersion < 1) throw new InvalidDataException("no map version");
                if (f.Pack != null && !IsPackHash(f.Pack)) throw new InvalidDataException("the texture pack's hash isn't one");
                if (root.TryGetProperty("Settings", out JsonElement s) && s.ValueKind == JsonValueKind.Object)
                {
                    f.Title = Cut(Str(s, "Name")) ?? "";
                    f.Author = Cut(Str(s, "Author")) ?? "";
                    f.SettingsVersion = Int(s, "Version");
                    f.Modes = Lines(s, "Modes");
                }
                else throw new InvalidDataException("public.json: no settings");
                return f;
            }
            catch (Exception ex) when (ex is not InvalidDataException && ex is JsonException or FormatException or CryptographicException
                or ArgumentException or IOException or InvalidOperationException or NotSupportedException or OverflowException
                or IndexOutOfRangeException or NullReferenceException or EndOfStreamException)
            {
                throw new InvalidDataException($"not a readable public map ({ex.GetType().Name}: {ex.Message})", ex);
            }
        }

        public static bool IsPackHash(string? h) => h is { Length: 64 } && h.All(c => c is >= '0' and <= '9' or >= 'a' and <= 'f');

        // a texture pack (MapTexturePack: "SHTP", version, deflated body) as far as the map list checks one without reading
        // its pictures: the magic and the cap. The game reads it whole (MapTexturePack.Read) before it keeps it
        public static readonly byte[] PackMagic = "SHTP"u8.ToArray();
        public static string PackHash(ReadOnlySpan<byte> bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

        static string Str(JsonElement e, string name) => e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
        static int Int(JsonElement e, string name) => e.TryGetProperty(name, out JsonElement v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int i) ? i : 0;
        static string? Cut(string? s)
        {
            if (s == null) return null;
            s = new string(s.Where(c => !char.IsControl(c)).ToArray()).Trim();
            return s.Length > MaxLineLength ? s[..MaxLineLength] : s;
        }
        static List<string> Lines(JsonElement e, string name)
        {
            var list = new List<string>();
            if (!e.TryGetProperty(name, out JsonElement v) || v.ValueKind != JsonValueKind.Array) return list;
            foreach (JsonElement x in v.EnumerateArray())
            {
                if (list.Count >= MaxLines) break;
                if (x.ValueKind == JsonValueKind.String && Cut(x.GetString()) is { Length: > 0 } line) list.Add(line);
            }
            return list;
        }
    }
}
