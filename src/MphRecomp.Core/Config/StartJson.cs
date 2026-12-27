using System.Collections.Generic;
using System.Text.Json.Serialization;
using MphRecomp.Arenas;
using MphRecomp.Mods;

namespace MphRecomp.Config
{
    // The JSON read while the app starts, with its readers made at build time: the shipped placements, the imported arenas'
    // arena.json and the mods' mod.json. The library otherwise works each type out and builds its readers as the first file
    // comes in, 35-60 ms a type on the Odin, with the menus waiting. Same library, same rules, same results
    [JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
    [JsonSerializable(typeof(EchoesArena.Info), TypeInfoPropertyName = "ArenaInfo")]
    [JsonSerializable(typeof(MiningPlazaCrates.CrateSpot), TypeInfoPropertyName = "SandCrateSpot")]
    [JsonSerializable(typeof(List<MiningPlazaCrates.CrateSpot>), TypeInfoPropertyName = "ListSandCrateSpot")] // (two types of one name)
    [JsonSerializable(typeof(PickupPlacement.FileData), TypeInfoPropertyName = "Placement")]
    [JsonSerializable(typeof(ModManifest))]
    internal sealed partial class StartJson : JsonSerializerContext
    {
    }
}
