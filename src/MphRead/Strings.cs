using System;
using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;

namespace MphRead.Text
{
    public static class Strings
    {
        private static readonly ConcurrentDictionary<(string Root, Language Language, string Table), IReadOnlyList<StringTableEntry>> _cache = new();

        public static void ClearCache() => _cache.Clear();

        public static IReadOnlyList<StringTableEntry> ReadStringTable(string name) =>
            ReadStringTable(Paths.FileSystem, Scene.Language, name);

        private static IReadOnlyList<StringTableEntry> ReadStringTable(string root, Language language, string name) =>
            _cache.GetOrAdd((root, language, name), static key => LoadStringTable(key.Root, key.Language, key.Table));

        private static IReadOnlyList<StringTableEntry> LoadStringTable(string root, Language language, string name)
        {
            var entries = new List<StringTableEntry>();
            string filename = name == StringTables.ScanLog && Paths.MphKey == Ver.AMHK0 ? StringTables.ScanLogSorted : name;
            string path = Paths.Combine(root, GetFolder(language), filename);
            var bytes = new ReadOnlySpan<byte>(Read.ReadFileBytes(path));
            uint count = Read.SpanReadUint(bytes, 0);
            // ScanLog has an 8-byte header and 8 bytes between the last entry and first string,
            // which are related to parsing max string length and not necessary for us to use
            int offset = name == StringTables.ScanLog ? 8 : 4;
            foreach (RawStringTableEntry entry in Read.DoOffsets<RawStringTableEntry>(bytes, offset, count))
            {
                // A76E has invalid offsets on some entries
                // todo?: are those not supposed to be parsed? (e.g. boost)
                if (entry.Offset < bytes.Length)
                {
                    string value = Read.ReadStringTable(bytes, entry.Offset, entry.Length);
                    value = value.Replace("$", "");
                    char prefix = '\0';
                    if (name == StringTables.GameMessages)
                    {
                        prefix = value[0];
                        value = value[1..];
                    }
                    string value1 = value;
                    string value2 = "";
                    int slashCount = value.Count(c => c == '\\');
                    if (slashCount == 1)
                    {
                        string[] split = value.Split('\\');
                        value1 = split[0];
                        value2 = split[1];
                    }
                    entries.Add(new StringTableEntry(entry, prefix, value1, value2));
                }
            }
            if (Paths.IsMphEurope && name == StringTables.ScanLog && language != Language.English)
            {
                var metadata = ReadStringTable(root, Language.English, name).ToDictionary(e => e.Id);
                for (int i = 0; i < entries.Count; i++)
                {
                    var e = entries[i];
                    if (metadata.TryGetValue(e.Id, out var original)
                        && (original.Category != e.Category || original.Speed != e.Speed))
                        entries[i] = new StringTableEntry(e.Id, e.Prefix, e.Value1, e.Value2, original.Speed, original.Category);
                }
            }
            return entries;
        }

        public static string GetHudMessage(int id)
        {
            return GetHudMessage((uint)id);
        }

        public static string GetHudMessage(uint id)
        {
            if (id >= 1 && id <= 11)
            {
                return GetMessage('H', id, StringTables.HudMsgsCommon);
            }
            if (id >= 101 && id <= 122)
            {
                return GetMessage('H', id, StringTables.HudMessagesSP);
            }
            if (id >= 201 && id <= 257)
            {
                return GetMessage('H', id, StringTables.HudMessagesMP);
            }
            if (id >= 301 && id <= 305)
            {
                return GetMessage('W', id - 300, StringTables.HudMessagesMP);
            }
            return " ";
        }

        public static string GetDisplayMessage(char type, int id, string table) => GetEntry(type, id, table)?.String1 ?? " ";

        public static string GetMessage(char type, int id, string table)
        {
            return GetMessage(type, (uint)id, table);
        }

        public static string GetMessage(char type, uint id, string table)
        {
            StringTableEntry? entry = GetEntry(type, id, table);
            return entry?.Value1 ?? " ";
        }

        public static StringTableEntry? GetEntry(char type, int id, string table)
        {
            return GetEntry(type, (uint)id, table);
        }

        public static StringTableEntry? GetEntry(char type, uint id, string table)
        {
            string fullId = $"{type}{id:000}";
            IReadOnlyList<StringTableEntry> list = ReadStringTable(table);
            for (int i = 0; i < list.Count; i++)
            {
                StringTableEntry entry = list[i];
                if (entry.Id == fullId)
                {
                    return entry;
                }
            }
            return null;
        }

        private static readonly FrozenDictionary<char, int> _categoryMap = Frozen.Create<char, int>(
        [
            new('L', 0),
            new('l', 0),
            new('B', 1),
            new('b', 1),
            new('O', 2),
            new('o', 2),
            new('E', 3),
            new('e', 3),
            new('X', 4),
            new('x', 4)
        ]);

        public static readonly StringTableEntry EmptyScanEntry = new StringTableEntry(
            id: "000",
            prefix: '\0',
            value1: "INVALID LOG ENTRY",
            value2: "This object has no entry in the log book.",
            speed: 0,
            category: 'S'
        );

        public static StringTableEntry? GetScanEntry(int scanId)
        {
            return GetEntry('L', (uint)scanId, StringTables.ScanLog);
        }

        public static int GetScanEntryCategory(int scanId)
        {
            StringTableEntry? entry = GetEntry('L', (uint)scanId, StringTables.ScanLog);
            if (entry == null)
            {
                return 0;
            }
            if (_categoryMap.TryGetValue(entry.Category, out int result))
            {
                return result;
            }
            return 5;
        }

        public static float GetScanEntryTime(int scanId)
        {
            StringTableEntry? entry = GetEntry('L', (uint)scanId, StringTables.ScanLog);
            if (entry == null)
            {
                return 60 / 30f;
            }
            return 10 * (entry.Speed & 7) / 30f;
        }

        public static string MenuSuffix(Language language, bool europe, bool downloadPlay = false) => language switch
        {
            Language.French => "fr",
            Language.German => "de",
            Language.Italian => "it",
            Language.Japanese => "jp",
            Language.Spanish => "es",
            _ => europe && !downloadPlay ? "en-gb" : "en"
        };

        private static string GetFolder(Language language) => language switch
        {
            Language.French => "stringTables_fr",
            Language.German => "stringTables_gr",
            Language.Italian => "stringTables_it",
            Language.Japanese => "stringTables_jp",
            Language.Spanish => "stringTables_sp",
            _ => "stringTables"
        };

        public static IReadOnlyList<string> ReadTextFile(bool downloadPlay = false)
        {
            string suffix = MenuSuffix(Scene.Language, Paths.IsMphEurope, downloadPlay);
            string prefix = downloadPlay ? "single_" : "";
            string name = $"{prefix}metroidhunters_text_{suffix}.bin";
            string path = Paths.Combine(Paths.FileSystem, "frontend", name);
            var bytes = new ReadOnlySpan<byte>(Read.ReadFileBytes(path));
            // in practice the entries are always tightly packed in order, but we'll read them through the offsets anyway
            int offset = 0;
            var list = new List<uint>();
            while (true)
            {
                uint item = Read.SpanReadUint(bytes, ref offset);
                if (item == 0)
                {
                    break;
                }
                list.Add(item);
            }
            var strings = new List<string>();
            foreach (uint item in list)
            {
                TextFileEntry entry = Read.DoOffset<TextFileEntry>(bytes, item);
                Debug.Assert(entry.Offset1 == entry.Offset2);
                Debug.Assert(entry.Length1 == entry.Length2);
                string text = Read.ReadStringTable(bytes, entry.Offset1, entry.Length1);
                while (text.Length != entry.Length1)
                {
                    text += '\0';
                }
                strings.Add(text);
            }
            return strings;
        }

        private static readonly IReadOnlyList<string> _nonAscii = new string[]
        {
            "€", " ", "‚", "ƒ", "„", "…", "†", "‡", "ˆ", "‰", "Š", "‹", "Œ", " ", "Ž", " ", " ", "‘", "’", "“", "”", "•", "–", "—", "˜", "™",
            "š", "›", "œ", " ", "ž", "Ÿ", " ", "¡", "¢", "£", "¤", "¥", "¦", "§", "¨", "©", "ª", "«", "¬", "–", "®", "¯", "°", "±", "²", "³",
            "´", "µ", "¶", "·", "¸", "¹", "º", "»", "¼", "½", "¾", "¿", "À", "Á", "Â", "Ã", "Ä", "Å", "Æ", "Ç", "È", "É", "Ê", "Ë", "Ì", "Í",
            "Î", "Ï", "Ð", "Ñ", "Ò", "Ó", "Ô", "Õ", "Ö", "×", "Ø", "Ù", "Ú", "Û", "Ü", "Ý", "Þ", "ß", "à", "á", "â", "ã", "ä", "å", "æ", "ç",
            "è", "é", "ê", "ë", "ì", "í", "î", "ï", "ð", "ñ", "ò", "ó", "ô", "õ", "ö", "÷", "ø", "ù", "ú", "û", "ü", "ý", "þ", "ÿ", " ",
            "ぁ", "あ", "ぃ", "い", "ぅ", "う", "ぇ", "え", "ぉ", "お", "か", "が", "き", "ぎ", "く", "ぐ", "け", "げ", "こ", "ご", "さ", "ざ",
            "し", "じ", "す", "ず", "せ", "ぜ", "そ", "ぞ", "た", "だ", "ち", "ぢ", "っ", "つ", "づ", "て", "で", "と", "ど", "な", "に", "ぬ",
            "ね", "の", "は", "ば", "ぱ", "ひ", "び", "ぴ", "ふ", "ぶ", "ぷ", "へ", "べ", "ぺ", "ほ", "ぼ", "ぽ", "ま", "み", "む", "め", "も",
            "ゃ", "や", "ゅ", "ゆ", "ょ", "よ", "ら", "り", "る", "れ", "ろ", "ゎ", "わ", "ゐ", "ゑ", "を", "ん", "ァ", "ア", "ィ", "イ", "ゥ",
            "ウ", "ェ", "エ", "ォ", "オ", "カ", "ガ", "キ", "ギ", "ク", "グ", "ケ", "ゲ", "コ", "ゴ", "サ", "ザ", "シ", "ジ", "ス", "ズ", "セ",
            "ゼ", "ソ", "ゾ", "タ", "ダ", "チ", "ヂ", "ッ", "ツ", "ヅ", "テ", "デ", "ト", "ド", "ナ", "ニ", "ヌ", "ネ", "ノ", "ハ", "バ", "パ",
            "ヒ", "ビ", "ピ", "フ", "ブ", "プ", "ヘ", "ベ", "ペ", "ホ", "ボ", "ポ", "マ", "ミ", "ム", "メ", "モ", "ャ", "ヤ", "ュ", "ユ", "ョ",
            "ヨ", "ラ", "リ", "ル", "レ", "ロ", "ヮ", "ワ", "ヰ", "ヱ", "ヲ", "ン", "ヴ", "ヵ", "ㇰ", " ", " ", " ", " ", " ", " ", " ",
            "、", "。", "'", "・", "・", ":", ";", "?", "!", "゛", "゜", "´", "`", "¨", "^", "‾", "_", " ", " ", "ゝ", "ゞ", " ", " ",
            "々", " ", " ", "–", "—", "−", "／", "＼", "˜", " ", "|", "…", " ", "'", "'", "\"", "\"", "(", ")", "(", ")", "[", "]", "{", "}",
            "<", ">", " ", " ", "「", "」", " ", " ", " ", " ", "+", "-", "±", "×", "÷", "=", " ", " ", " ", " ", " ", "∞", "∴", " ", " ",
            "°", "ᐟ", "ᐥ ", " ", " ", " ", " ", " ", " ", " ", " ", " ", " ", " ", " ", " ", " ", " ", " ", " ", " ", " ", " ",
            " ", " ", " ", " ", " ", " ", " ", " ", " ", " ", " ", " ", " ", " ", " "
        };

        public static int WesternGlyph(char character)
        {
            if (character <= 255) return character;
            for (int i = 0; i < 32; i++)
                if (_nonAscii[i][0] == character) return 128 + i;
            return character;
        }

        public static string ReplaceNonAscii(string value)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < value.Length; i++)
            {
                char c = value[i];
                if ((c & 0xA0) == 0xA0)
                {
                    return "<kanji>";
                }
                if ((c & 0x80) == 0)
                {
                    sb.Append(c);
                }
                else
                {
                    int index = value[++i] & 0x3F | ((c & 0x1F) << 6);
                    if (index >= 128 && index - 128 < _nonAscii.Count)
                    {
                        sb.Append(_nonAscii[index - 128]);
                    }
                    else
                    {
                        sb.Append((char)index);
                    }
                }
            }
            return sb.ToString();
        }
    }

    public static class StringTables
    {
        public static readonly string GameMessages = "GameMessages.bin";
        public static readonly string HudMessagesMP = "HudMessagesMP.bin";
        public static readonly string HudMessagesSP = "HudMessagesSP.bin";
        public static readonly string HudMsgsCommon = "HudMsgsCommon.bin";
        public static readonly string LocationNames = "LocationNames.bin";
        public static readonly string MBBanner = "MBBanner.bin";
        public static readonly string ScanLog = "ScanLog.bin";
        public static readonly string ScanLogSorted = "ScanLogSorted.bin";
        public static readonly string ShipInSpace = "ShipInSpace.bin";
        public static readonly string ShipOnGround = "ShipOnGround.bin";
        public static readonly string WeaponNames = "WeaponNames.bin";

        public static IEnumerable<string> All { get; } = new List<string>()
        {
            GameMessages, HudMessagesMP, HudMessagesSP, HudMsgsCommon, LocationNames,
            MBBanner, ScanLog, ShipInSpace, ShipOnGround, WeaponNames
        };
    }

    public class Font
    {
        public static Font Normal { get; } = new Font();
        public static Font Kanji { get; } = new Font();

        public IReadOnlyList<int> Widths { get; private set; } = null!;
        public IReadOnlyList<int> Offsets { get; private set; } = null!;
        public IReadOnlyList<byte> CharacterData { get; private set; } = null!;
        public int MinCharacter { get; private set; }

        public void SetData(byte[] widths, byte[] offsets, byte[] chars, int minChar, bool packed = true)
        {
            int[] widthData = new int[widths.Length];
            for (int i = 0; i < widths.Length; i++)
            {
                widthData[i] = widths[i];
            }
            Widths = widthData;
            int[] offsetData = new int[offsets.Length];
            for (int i = 0; i < offsets.Length; i++)
            {
                offsetData[i] = (sbyte)offsets[i];
            }
            Offsets = offsetData;
            if (packed)
            {
                Debug.Assert(chars.Length > 0 && chars.Length % 2 == 0);
                byte[] charData = new byte[chars.Length * 2];
                for (int i = 0; i < chars.Length; i++)
                {
                    byte data = chars[i];
                    charData[i * 2] = (byte)(data & 0xF);
                    charData[i * 2 + 1] = (byte)(data >> 4);
                }
                CharacterData = charData;
            }
            else
            {
                // this code path is hypothetically for the "1D" version of character data,
                // which is more easily parsed out of the 1bit kanji font files, but which
                // would require some tweaking to DoTexture() in the HUD object which expects "2D"
                CharacterData = chars;
            }
            MinCharacter = minChar;
        }
    }
}
