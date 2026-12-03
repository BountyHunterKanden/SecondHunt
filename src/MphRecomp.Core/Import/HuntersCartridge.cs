using System;
using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using MphRead;

namespace MphRecomp.Import
{
    public static class HuntersCartridge
    {
        public static string Describe(string key) => key switch
        {
            Ver.AMHE0 => "USA 1.0",
            Ver.AMHE1 => "USA 1.1",
            Ver.AMHP1 => "Europe 1.1",
            _ => key
        };

        // No-Intro's retail cartridge fingerprints. A trimmed/alternate USA dump previously
        // accepted by this importer can still use its checked header and revision.
        private static string? KnownRevision(string sha1) => sha1 switch
        {
            "90164D1AC127EE5F9815EA4AE7DE798C7B5FC629" => Ver.AMHE0,
            "A8679D4F8DCB445CBE946A424241EF44901B0CAF" => Ver.AMHE1,
            "BDCD1DEA293E24C98D4C481430E90D21198985A5" => Ver.AMHP1,
            _ => null
        };

        public static string? Inspect(Stream rom, out string key, out string checksum, bool allowEurope = true)
        {
            key = "";
            checksum = "";
            Span<byte> header = stackalloc byte[0x160];
            if (rom.Length < header.Length) return "The file is too small to contain a DS header.";
            rom.Position = 0;
            rom.ReadExactly(header);
            string code = Encoding.ASCII.GetString(header.Slice(0x0C, 4));
            byte revision = header[0x1E];
            key = code + revision;
            if (key is not (Ver.AMHE0 or Ver.AMHE1) && !(allowEurope && key == Ver.AMHP1))
            {
                string cartridge = code switch
                {
                    "AMHE" => $"Metroid Prime Hunters (USA), revision {revision}",
                    "AMHP" => $"Metroid Prime Hunters (Europe), revision {revision}",
                    "AMHJ" => "Metroid Prime Hunters (Japan)",
                    "AMHK" => "Metroid Prime Hunters (Korea)",
                    "A76E" => "the USA kiosk demo",
                    "AMFE" or "AMFP" => "Metroid Prime Hunters: First Hunt",
                    _ => "an unrecognized cartridge"
                };
                string supported = allowEurope ? "USA 1.0/1.1 or Europe 1.1" : "USA 1.0/1.1";
                return $"This file is {cartridge}. Please choose Metroid Prime Hunters ({supported}).";
            }
            ushort crc = 0xFFFF;
            foreach (byte value in header[..0x15E])
            {
                crc ^= value;
                for (int bit = 0; bit < 8; bit++)
                    crc = (ushort)((crc >> 1) ^ ((crc & 1) == 1 ? 0xA001 : 0));
            }
            if (crc != BinaryPrimitives.ReadUInt16LittleEndian(header[0x15E..]))
                return "The ROM header checksum is invalid.";
            if (rom.Length < BinaryPrimitives.ReadUInt32LittleEndian(header[0x80..]))
                return "The ROM is truncated. Please select a complete dump.";
            rom.Position = 0;
            checksum = Convert.ToHexString(SHA1.HashData(rom));
            string? known = KnownRevision(checksum);
            if ((known != null || key == Ver.AMHP1) && known != key)
                return "The cartridge checksum does not match the region and revision in its header.";
            return null;
        }
    }
}
