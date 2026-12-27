using System;
using System.IO;
using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;

namespace MphRecomp.Online
{
    // The player's online identity (docs/ONLINE_PLAY.md section 4): a random 16-byte seed, made on the first online
    // connect and kept beside the Hunter License. The seed gives an ECDSA P-256 key pair; the public key gives the friend
    // code. No password or email: logging in is signing the server's challenge. The seed doubles as the backup/transfer
    // code, so another device (or Windows <-> Android) can be the same player.
    public sealed class OnlineIdentity
    {
        public const string FileName = "online_identity.json";
        public const int SeedBytes = 16;

        private readonly byte[] _seed;
        private readonly ECParameters _key;

        // 65 bytes: 0x04, X, Y (the uncompressed point)
        public byte[] PublicKey { get; }
        public string FriendCode { get; }
        public string BackupCode => BackupCodes.Encode(_seed);

        private OnlineIdentity(byte[] seed)
        {
            _seed = seed;
            var d = P256.ScalarFromSeed(seed);
            (byte[] x, byte[] y) = P256.MultiplyBase(d);
            _key = new ECParameters
            {
                Curve = ECCurve.NamedCurves.nistP256,
                D = P256.Bytes(d),
                Q = new ECPoint { X = x, Y = y },
            };
            PublicKey = new byte[65];
            PublicKey[0] = 4;
            x.CopyTo(PublicKey, 1);
            y.CopyTo(PublicKey, 33);
            FriendCode = FriendCodes.FromKey(PublicKey);
        }

        // a 32-byte key for one use, derived from the seed (HKDF-SHA256, the label as its info), so the seed itself never
        // leaves this class (CLOUD SAVE's seal: Online/CloudSave.cs)
        public byte[] DeriveKey(string label)
            => HKDF.DeriveKey(HashAlgorithmName.SHA256, _seed, 32, info: System.Text.Encoding.UTF8.GetBytes(label));

        public static OnlineIdentity Create() => new OnlineIdentity(RandomNumberGenerator.GetBytes(SeedBytes));

        public static OnlineIdentity? FromBackupCode(string? code)
            => BackupCodes.TryDecode(code, out byte[] seed) ? new OnlineIdentity(seed) : null;

        // true once the platform's ECDSA failed to take the private key (Wine: NTE_NOT_SUPPORTED), or set by tests: then
        // every login is signed by the managed P-256 code instead
        public static bool ManagedSign { get; set; }

        public byte[] Sign(byte[] data)
        {
            if (!ManagedSign)
            {
                try
                {
                    using var key = ECDsa.Create(_key);
                    return key.SignData(data, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
                }
                catch (Exception ex) when (ex is CryptographicException or PlatformNotSupportedException)
                {
                    Console.Error.WriteLine($"online identity: platform ECDSA failed ({ex.Message}), signing in managed code");
                    ManagedSign = true;
                }
            }
            return P256.Sign(new BigInteger(_key.D, isUnsigned: true, isBigEndian: true), data);
        }

        public static bool Verify(byte[] publicKey, byte[] data, byte[] signature)
        {
            if (publicKey.Length != 65 || publicKey[0] != 4 || signature.Length != 64)
            {
                return false;
            }
            try
            {
                using var key = ECDsa.Create(new ECParameters
                {
                    Curve = ECCurve.NamedCurves.nistP256,
                    Q = new ECPoint { X = publicKey[1..33], Y = publicKey[33..] },
                });
                return key.VerifyData(data, signature, HashAlgorithmName.SHA256,
                    DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
            }
            catch (CryptographicException)
            {
                return false; // not a point on the curve
            }
        }

        private sealed class Stored
        {
            public string Seed { get; set; } = "";
            // (ForLan: a key for signing LAN results, not yet an online identity; left out of the file when false)
            [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
            public bool LanOnly { get; set; }
        }

        // the key derivation is a managed P-256 multiply (~0.1 s on the Odin), and the settings page loads the identity on
        // every entry for the friend code: a hitch under the button's sound (2026-10-26, garbled ONLINE SETTINGS press).
        // The identity is immutable, so one per seed is kept.
        private static readonly System.Collections.Generic.Dictionary<string, OnlineIdentity> s_bySeed = new();

        private static OnlineIdentity FromSeedCached(byte[] seed)
        {
            string key = Convert.ToBase64String(seed);
            lock (s_bySeed)
            {
                if (s_bySeed.TryGetValue(key, out OnlineIdentity? known)) return known;
            }
            var id = new OnlineIdentity(seed);
            lock (s_bySeed) s_bySeed[key] = id;
            return id;
        }

        // fills the cache off the UI thread (the menus call this when the online pages are built)
        public static void Preload(string? dir)
        {
            System.Threading.Tasks.Task.Run(() => Load(dir));
        }

        public static OnlineIdentity? Load(string? dir) => Read(dir, lanToo: false);

        // (server 0.13.6, signed results: docs/PROFILE_SYNC.md §19) a hunter who has never been online still signs a LAN
        // match's result: a key made for that and kept in the same file, marked LanOnly. Load doesn't see it (everything that
        // asks "went online?" stays as it was: the friend code, cloud save, RESTORE keeping the license); the first online
        // connect (LoadOrCreate) takes it as the online identity, so the LAN results it signed count for that hunter
        public static OnlineIdentity ForLan(string? dir)
        {
            OnlineIdentity? id = Read(dir, lanToo: true);
            if (id == null)
            {
                id = Create();
                id.Save(dir, lanOnly: true);
            }
            return id;
        }

        // the identity's file holds a LAN-only key (ForLan), not an online one
        public static bool IsLanOnly(string? dir) => Load(dir) == null && Read(dir, lanToo: true) != null;

        private static OnlineIdentity? Read(string? dir, bool lanToo)
        {
            string? path = dir == null ? null : Path.Combine(dir, FileName);
            try
            {
                if (path != null && File.Exists(path))
                {
                    var stored = JsonSerializer.Deserialize<Stored>(File.ReadAllText(path));
                    if (stored?.LanOnly == true && !lanToo) return null;
                    byte[] seed = Convert.FromBase64String(stored?.Seed ?? "");
                    if (seed.Length == SeedBytes)
                    {
                        return FromSeedCached(seed);
                    }
                }
            }
            catch (Exception ex) when (ex is IOException or JsonException or FormatException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"online identity: {path}: {ex.Message}");
            }
            return null;
        }

        // the saved identity, or a new one saved now (the first online connect, as vanilla made the friend code). A LAN-only
        // key (ForLan) becomes the online identity here
        public static OnlineIdentity LoadOrCreate(string? dir)
        {
            OnlineIdentity? id = Load(dir);
            if (id == null)
            {
                id = Read(dir, lanToo: true) ?? Create();
                id.Save(dir);
            }
            return id;
        }

        public void Save(string? dir) => Save(dir, lanOnly: false);

        private void Save(string? dir, bool lanOnly)
        {
            if (dir == null)
            {
                return;
            }
            try
            {
                Directory.CreateDirectory(dir);
                string path = Path.Combine(dir, FileName);
                string tmp = path + ".tmp";
                File.WriteAllText(tmp, JsonSerializer.Serialize(new Stored { Seed = Convert.ToBase64String(_seed), LanOnly = lanOnly }));
                File.Move(tmp, path, overwrite: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine($"online identity: not saved: {ex.Message}");
            }
        }
    }
}
