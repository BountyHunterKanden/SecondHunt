using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using MphRecomp.Config;
using MphRecomp.Mods;

namespace MphRecomp.Frontend
{
    // What the menus read from the player's folder as they load, read on workers from the moment the app makes the front end
    // (App FrontendRenderer), before the screen is there to load them on: the installed mods, the suits and the import list. On the Odin the
    // load spent 130-150 ms of its 600 on the mods and the suits (the first mod.json costs ~50 on its own). RecompMenus takes
    // each when something first needs it, and FrontendSession.Load takes those two before it returns. Nothing here changes a file or a
    // setting, so a head start nobody takes is harmless.
    public sealed class MenuHeadStart
    {
        public string? SettingsPath { get; }
        public string? ModsDir { get; }
        public Task<ModManager>? Mods { get; }
        public Task<RecompMenus.SuitLists> Suits { get; }
        public Task<Import.ImportService>? Imports { get; }

        private MenuHeadStart(string? settingsPath, string? modsDir)
        {
            SettingsPath = settingsPath;
            ModsDir = modsDir;
            // the game's tables (rooms, sounds, effects), filled in the first time anything asks: the font and the arena list both do
            Task.Run(static () => System.Runtime.CompilerServices.RuntimeHelpers.RunClassConstructor(typeof(MphRead.Metadata).TypeHandle));
            Task recipes = Task.Run(MphRecomp.Import.ImportedContent.WarmUp); // the recipes the menus' lists read
            if (modsDir != null)
            {
                Mods = Task.Run(() =>
                {
                    var manager = new ModManager();
                    manager.Discover(modsDir);
                    return manager;
                });
            }
            // (after the recipes: a suit is listed by its import's recipe, and waiting for them would hold a worker)
            Suits = recipes.ContinueWith(_ => RecompMenus.ReadSuits(settingsPath), TaskScheduler.Default);
            if (Path.GetDirectoryName(settingsPath) is { Length: > 0 } root)
            {
                Task.Run(() => MphRecomp.Arenas.EchoesArena.ReadAhead(root)); // (Load's ImportRoot)
                Imports = recipes.ContinueWith(done =>
                {
                    Import.ImportService service = ImportGames.MakeService(root);
                    _ = service.Games; // (what's imported: the menus ask in their first frames, and the first time is slow)
                    return service;
                }, TaskScheduler.Default);
            }
            if (settingsPath != null && !s_licenseRead) Task.Run(() => HunterLicense.WarmUp(Path.GetDirectoryName(settingsPath)));
            s_licenseRead = true;
        }

        private static bool s_licenseRead; // (only its first time is slow)

        public static MenuHeadStart Begin(string? settingsPath, string? modsDir) => new(settingsPath, modsDir);
    }
}
