# Windows cartridge support

The importer reads the DS game code at 0x0C, revision at 0x1E, header CRC16 at 0x15E and used ROM size at 0x80. It computes a SHA-1 over the complete file. Europe 1.1 uses its retail fingerprint. For compatibility, the two USA revisions also accept previously usable dumps with a valid header and enough data to cover the used ROM size. Extraction reads the cartridge's own directory, allocation and overlay tables.

| Windows profile | Revision | Retail SHA-1 | Verified CRC32 |
| --- | --- | --- | --- |
| AMHE0 (USA) | 0 | 90164D1AC127EE5F9815EA4AE7DE798C7B5FC629 | 7FE4554A |
| AMHE1 (USA) | 1 | A8679D4F8DCB445CBE946A424241EF44901B0CAF | Untested |
| AMHP1 (Europe) | 1 | BDCD1DEA293E24C98D4C481430E90D21198985A5 | 8DC4D756 |

The retail fingerprints are recorded in the [No-Intro Nintendo DS catalog](https://raw.githubusercontent.com/libretro/libretro-database/master/metadat/no-intro/Nintendo%20-%20Nintendo%20DS.dat).

## USA 1.0 and Europe 1.1 resource comparison

| Resource | USA 1.0 | Europe 1.1 |
| --- | ---: | ---: |
| Filename table ROM offset | 0x163000 | 0x163C00 |
| Allocation table ROM offset | 0x173000 | 0x174200 |
| Named filesystem entries (files) | 2,761 | 2,828 |
| Main front-end string IDs | 728 | 629 |
| HUD font model in decompressed ARM9 | 0xC76D4 | 0xC7FFC |
| Glyph advance widths in decompressed ARM9 | 0xBF9B0 | 0xC02AC |
| Files written by the app importer | 3,468 | 3,535 |

Both images contain 104 archives. Only the `localSamus` archive differs, including its map overlay. The extracted HUD font model matches across these revisions. MphRead's revision table in `Utility/Extract.cs` supplies the font metrics, glyph data and sound offsets. The 83 files in the movies directory match byte for byte and contain no separate per-language video or subtitle files.

For Europe, the front end uses the `en-gb`, `es`, `de`, `fr` and `it` versions of `metroidhunters_text`. The ten gameplay tables use `stringTables`, `stringTables_sp`, `stringTables_gr`, `stringTables_fr` and `stringTables_it` respectively. Each language has 332 scan entries. Scan identity and progress use the original IDs even where the French table has a different category for an entry. Some Spanish and German descriptions exceed the old dialogue buffer of 512 characters.

## Run the regression checks

With the .NET 9 SDK, run the commands below from the repository root. Supply the path to your own ROM and the game directory inside its Windows data folder. The cartridge test changes an in-memory copy. The language test creates temporary settings and a campaign save.

```powershell
dotnet run --project src/MphRead.Tools -- -romcheck "C:\Games\your-cartridge.nds"
dotnet run --project src/MphRead.Tools -- -languagecheck "C:\Games\SecondHunt-Europe\game"
```
