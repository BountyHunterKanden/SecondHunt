using System;
using System.Collections.Concurrent;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using MphRecomp.Import;
using MphRecomp.Import.Disc;
using MphRecomp.Import.Switch;

// IMPORT GAMES' imported extras (owner 2026-10-08: "do the disc banners and renders"): a picked GameCube disc's own
// banner -- the 96 x 32 picture the GameCube's menu shows for it, opening.bnr on the disc -- shown in place of the game's
// name on its card and in its page's "your disc" box. Read once a pick, on a worker (an .rvz is decompressed to get at
// it), and kept as <root>/import/banner_<pick>.png; a disc with none is remembered as banner_<pick>.none2, so it isn't opened
// again. A Wii disc's banner is a small scene, put together by Import/Disc/WiiBanner (owner 2026-12-25: Corruption, the
// trilogy, Brawl and Prime 4 get the same title cards). Nothing here is needed for the pages' own look.
namespace MphRecomp.Frontend
{
    public static class ImportBanners
    {
        public const int Width = 96, Height = 32;

        // per pick token: the PNG's path, "" = none, absent = not looked at yet; a token being read is in s_reading
        private static readonly ConcurrentDictionary<string, string> s_known = new();
        private static readonly ConcurrentDictionary<string, bool> s_reading = new();
        // the picks whose banner is behind a key the player hasn't given yet
        private static readonly ConcurrentDictionary<string, bool> s_locked = new();

        // a JPEG file's pixels (R in the low byte), for a Switch game's icon: the app's own decoder; null = none here
        public static Func<string, (int[] Pixels, int Width, int Height)?>? DecodeImage { get; set; }

        // the banner PNG for this game's card: its pick's, or else the last one the card had (the trilogy's disc picked for
        // Prime 1, or no pick any more, doesn't take a card's banner away); null = none yet
        public static string? For(string? root, ImportPicked? pick, string gameId, ImportGames import)
        {
            if (root == null) return null;
            string last = Path.Combine(root, "import", "banner_last_" + gameId + ".png");
            if (OfPick(root, pick, gameId, import) is not string own) return s_last.GetOrAdd(last, File.Exists) ? last : null;
            if (s_lastFrom.TryGetValue(last, out string? from) && from == own) return own;
            s_lastFrom[last] = own;
            try
            {
                File.Copy(own, last, overwrite: true);
                s_last[last] = true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine("import banner: not remembered (" + ex.Message + ")");
            }
            return own;
        }

        // per card's "last" PNG: whether there is one, and which pick's it was copied from this run
        private static readonly ConcurrentDictionary<string, bool> s_last = new();
        private static readonly ConcurrentDictionary<string, string> s_lastFrom = new();

        // the pick's own banner, or null (none, or not read yet: the first call starts the read)
        private static string? OfPick(string? root, ImportPicked? pick, string gameId, ImportGames import)
        {
            if (root == null || pick == null || pick.Folder) return null;
            if (!s_known.TryGetValue(pick.Token, out string? known))
            {
                string png = CachePath(root, pick.Token, ".png"), none = CachePath(root, pick.Token, None);
                if (File.Exists(png)) s_known[pick.Token] = known = png;
                else if (File.Exists(none)) s_known[pick.Token] = known = "";
                else
                {
                    if (s_reading.TryAdd(pick.Token, true))
                    {
                        WiiCommonKeys? wii = import.LoadWiiKey();
                        SwitchKeys? keys = import.LoadSwitchKeys();
                        Task.Run(() =>
                        {
                            try
                            {
                                s_known[pick.Token] = Read(pick, png, none, Path.ChangeExtension(png, null) + SamusEnd, wii, keys) ? png : "";
                            }
                            finally
                            {
                                s_reading.TryRemove(pick.Token, out _);
                            }
                        });
                    }
                    return null;
                }
            }
            // the trilogy's disc picked for one of its games: "Metroid Prime Trilogy" isn't that game's name
            if (gameId != ImportGames.TrilogyId && known.Length > 0 && Trilogy(root, pick) != null) return null;
            return known.Length > 0 ? known : null;
        }

        // the Samus on the trilogy disc's own icon: what a trilogy disc is told by (its card stacks the games' own Samuses
        // instead, owner 2026-12-25); null for any other disc, or before For has read it
        public static string? Trilogy(string? root, ImportPicked? pick)
        {
            if (root == null || pick == null || !s_known.TryGetValue(pick.Token, out string? png) || png.Length == 0) return null;
            return s_samus.GetOrAdd(png, p => File.Exists(Path.ChangeExtension(p, null) + SamusEnd) ? Path.ChangeExtension(p, null) + SamusEnd : "") is { Length: > 0 } found ? found : null;
        }

        private static readonly ConcurrentDictionary<string, string> s_samus = new();
        private const string SamusEnd = "_samus.png";

        // what the picks with no banner are remembered by (".none" was before the Wii banners were read: looked at again)
        private const string None = ".none2";

        // something was picked or imported: the picks that needed a key are tried again
        public static void Forget()
        {
            foreach (string token in s_locked.Keys)
            {
                s_locked.TryRemove(token, out _);
                s_known.TryRemove(token, out _);
            }
        }

        private static string CachePath(string root, string token, string ext)
        {
            byte[] hash = SHA1.HashData(Encoding.UTF8.GetBytes(token));
            return Path.Combine(root, "import", "banner_" + Convert.ToHexString(hash, 0, 8).ToLowerInvariant() + ext);
        }

        // true = the PNG was written; false = no banner (marked .none2, unless the disc couldn't be read at all this time)
        private static bool Read(ImportPicked pick, string png, string none, string samusPng, WiiCommonKeys? wii, SwitchKeys? keys)
        {
            (byte[] Rgba, int W, int H)? banner = null, samus = null;
            try
            {
                using Stream? s = ImportHost.Open(pick.Token);
                if (s == null) return false;
                if (SwitchGame.Detect(s) != SwitchFileFormat.Unknown)
                {
                    if (keys == null) throw new SwitchKeyRequiredException("no switch keys yet");
                    banner = SwitchBanner(SwitchGame.Icon(s, keys), png + ".jpg");
                }
                else
                {
                    using IFileSource disc = DiscImage.Open(s, wii);
                    if (disc.Contains("opening.bnr"))
                    {
                        byte[] bnr = disc.ReadFile("opening.bnr");
                        if (Decode(bnr) is byte[] cube) banner = (cube, Width, Height);
                        else if (WiiBanner.Decode(bnr, disc.GameId) is byte[] made) banner = (made, WiiBanner.Width, WiiBanner.Height);
                        if (disc.GameId.StartsWith("R3M", StringComparison.Ordinal)) samus = WiiBanner.IconPicture(bnr, "samus.tpl");
                    }
                }
            }
            catch (Exception ex) when (ex is WiiKeyRequiredException or SwitchKeyRequiredException)
            {
                s_locked[pick.Token] = true;
                return false;
            }
            catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or NotSupportedException
                or ArgumentException or IndexOutOfRangeException)
            {
                Console.Error.WriteLine("import banner: " + pick.Name + " unreadable (" + ex.Message + ")");
                return false;
            }
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(png)!);
                File.Delete(Path.ChangeExtension(png, ".none"));
                if (banner is not var (rgba, w, h))
                {
                    File.WriteAllBytes(none, Array.Empty<byte>());
                    return false;
                }
                if (samus is var (sp, sw, sh)) PngOut.Write(samusPng, sp, sw, sh);
                // (whole before it has its name: the card looks for the file meanwhile)
                PngOut.Write(png + ".tmp", rgba, w, h);
                File.Move(png + ".tmp", png, overwrite: true);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Console.Error.WriteLine("import banner: not cached (" + ex.Message + ")");
                return false;
            }
        }

        // a Switch game has no banner; its home menu icon has the game's logo on it, and that part is the card's
        // (temp: where the JPEG goes for the app's decoder, which reads files)
        public static (byte[], int, int)? SwitchBanner(byte[]? icon, string temp)
        {
            if (icon == null || DecodeImage == null) return null;
            (int[] Pixels, int Width, int Height)? read;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(temp)!);
                File.WriteAllBytes(temp, icon);
                read = DecodeImage(temp);
            }
            finally
            {
                File.Delete(temp);
            }
            if (read is not var (px, w, h) || w != h) return null;
            int x0 = (int)(w * IconX), y0 = (int)(h * IconY), cw = (int)(w * IconW), ch = cw / 3;
            var rgba = new byte[cw * ch * 4];
            for (int y = 0; y < ch; y++) Buffer.BlockCopy(px, ((y0 + y) * w + x0) * 4, rgba, y * cw * 4, cw * 4);
            return (rgba, cw, ch);
        }

        // Prime 4's logo on its icon (parts of its side)
        private const float IconX = 0.14f, IconY = 0.645f, IconW = 0.73f;

        // opening.bnr ("BNR1" / "BNR2"): the picture at 0x20, 96 x 32 RGB5A3 in 4 x 4 tiles; null for anything else
        public static byte[]? Decode(byte[] bnr)
        {
            if (bnr.Length < 0x20 + Width * Height * 2) return null;
            string magic = Encoding.ASCII.GetString(bnr, 0, 4);
            if (magic != "BNR1" && magic != "BNR2") return null;
            var rgba = new byte[Width * Height * 4];
            int at = 0x20;
            for (int ty = 0; ty < Height; ty += 4)
            {
                for (int tx = 0; tx < Width; tx += 4)
                {
                    for (int y = ty; y < ty + 4; y++)
                    {
                        for (int x = tx; x < tx + 4; x++, at += 2)
                        {
                            int v = bnr[at] << 8 | bnr[at + 1], o = (y * Width + x) * 4;
                            if ((v & 0x8000) != 0)
                            {
                                rgba[o] = Five(v >> 10);
                                rgba[o + 1] = Five(v >> 5);
                                rgba[o + 2] = Five(v);
                                rgba[o + 3] = 255;
                            }
                            else
                            {
                                int a = v >> 12 & 7;
                                rgba[o] = (byte)((v >> 8 & 15) * 17);
                                rgba[o + 1] = (byte)((v >> 4 & 15) * 17);
                                rgba[o + 2] = (byte)((v & 15) * 17);
                                rgba[o + 3] = (byte)(a << 5 | a << 2 | a >> 1);
                            }
                        }
                    }
                }
            }
            return rgba;
        }

        private static byte Five(int v) => (byte)((v & 31) << 3 | (v & 31) >> 2);
    }
}
