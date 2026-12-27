using System;
using System.Collections.Generic;
using MphRead;
using MphRead.Entities;
using OpenTK.Mathematics;

namespace MphRecomp.Campaign
{
    // The menus' arena backdrop (LOOK > MENUS "menu background" ARENA, owner 2026-11-20): a multiplayer arena with no
    // players in a headless scene of its own, its room, pickups and animated parts running, seen from a fixed camera
    // (MenuBackdropShots). The App's CampaignRenderer draws it under the front end's menus with no sound (its host
    // seams are left unset while it steps). One MphRead scene at a time: it is disposed before a match or campaign starts.
    public sealed partial class CampaignHost
    {
        public bool IsMenuBackdrop { get; private set; }
        public bool IsHudPreview { get; private set; } // (the main-menu CUSTOMIZE HUD's view: StartMenuBackdrop's hudHunter)
        public static string LoadTimes = ""; // (where a backdrop's load time goes, logged by the App)

        static System.Threading.Tasks.Task<CampaignHost>? _menuBackdropLoad;

        // The backdrop's scene built on a worker (owner 11-21: "everything is just sitting waiting to be handed off"): a
        // headless scene makes no GL calls (Scene.Headless: textures decoded into HostTextures, meshes registered), so
        // the whole room load runs off the GL thread from the menus' first frame, the startup screens or not. MphRead is
        // one scene at a time: the App keeps the menus off MphRead while it runs (they only show the startup and title
        // pages meanwhile) and anything else that builds a scene waits for it first (WaitMenuBackdrop). Silent: the
        // room's music and sound seams are unset while it loads (the menus drive their own audio, not through them).
        // (hudHunter: the main-menu CUSTOMIZE HUD's view, StartMenuBackdrop)
        public static System.Threading.Tasks.Task<CampaignHost> BeginMenuBackdrop(string arena, int viewWidth, int viewHeight,
            Hunter? hudHunter = null)
        {
            WaitMenuBackdrop();
            long begun = System.Diagnostics.Stopwatch.GetTimestamp();
            // holiday mode's sky map and ground snow made beside the room load, on another worker (HolidaySnow.PrepareEarly):
            // the worker's Prepare only takes them
            MphRecomp.Holiday.HolidaySnow.PrepareEarly(MphRead.Metadata.GetRoomByName(arena).Item1);
            var load = System.Threading.Tasks.Task.Factory.StartNew(() =>
            {
                _workerWaitMs = System.Diagnostics.Stopwatch.GetElapsedTime(begun).TotalMilliseconds;
                BackdropStep($"{arena}: started");
                var (music, roomMusic) = (MusicPlayer.Host, MphRead.Music.RoomHost);
                MusicPlayer.Host = SilentMusicHost.Instance; // (silent: no host isn't silence, SilentMusicHost.cs)
                MphRead.Music.RoomHost = null;
                try { return StartMenuBackdrop(arena, viewWidth, viewHeight, hudHunter); }
                finally
                {
                    MusicPlayer.Host = music;
                    MphRead.Music.RoomHost = roomMusic;
                }
            }, System.Threading.CancellationToken.None, System.Threading.Tasks.TaskCreationOptions.LongRunning,
                System.Threading.Tasks.TaskScheduler.Default);
            _menuBackdropLoad = load;
            return load;
        }

        // StartHudView on a worker, as BeginMenuBackdrop (silent: the music seams unset while it loads; MphRead is one
        // scene at a time, so WaitMenuBackdrop waits for it too)
        public static System.Threading.Tasks.Task<CampaignHost> BeginHudView(Hunter hunter, int viewWidth, int viewHeight,
            GameMode mode = GameMode.Battle)
        {
            WaitMenuBackdrop();
            var load = System.Threading.Tasks.Task.Factory.StartNew(() =>
            {
                var (music, roomMusic) = (MusicPlayer.Host, MphRead.Music.RoomHost);
                MusicPlayer.Host = SilentMusicHost.Instance; // (silent: no host isn't silence, SilentMusicHost.cs)
                MphRead.Music.RoomHost = null;
                try { return StartHudView(hunter, viewWidth, viewHeight, mode); }
                finally
                {
                    MusicPlayer.Host = music;
                    MphRead.Music.RoomHost = roomMusic;
                }
            }, System.Threading.CancellationToken.None, System.Threading.Tasks.TaskCreationOptions.LongRunning,
                System.Threading.Tasks.TaskScheduler.Default);
            _menuBackdropLoad = load;
            return load;
        }

        // a backdrop scene being built finishes first (a match, campaign or other scene about to start; the menus leaving
        // the title). Its result stays with whoever started it
        public static void WaitMenuBackdrop()
        {
            var load = _menuBackdropLoad;
            if (load == null) return;
            // (waits as long as it takes; every 2 s it says which step the worker is on: the public 0.6.2 quit from the
            // campaign that left the menus black, Odin 2026-12-12, gave no clue where its build stopped)
            var waited = System.Diagnostics.Stopwatch.StartNew();
            try
            {
                while (!load.Wait(2000))
                {
                    double stepS = System.Diagnostics.Stopwatch.GetElapsedTime(System.Threading.Interlocked.Read(ref _backdropStepAt)).TotalSeconds;
                    Console.WriteLine($"menu backdrop: still waiting for its build after {waited.Elapsed.TotalSeconds:0} s; its worker is at \"{_backdropStep}\" for {stepS:0.0} s"
                        + $" (music: Loading {MusicPlayer.Loading}, StopLoading {MusicPlayer.StopLoading}, Host {MusicPlayer.Host?.GetType().Name ?? "none"}, RoomHost {MphRead.Music.RoomHost?.GetType().Name ?? "none"})"
                        + (waited.Elapsed.TotalSeconds < 3 && MusicPlayer.HostLoadingTrace is string trace ? $"; Loading last {trace}" : ""));
                }
            }
            catch (AggregateException) { } // (its owner sees the failure)
            if (_menuBackdropLoad == load) _menuBackdropLoad = null;
        }

        public static bool MenuBackdropLoading => _menuBackdropLoad is { IsCompleted: false };

        static double _workerWaitMs; // BeginMenuBackdrop: how long its worker took to start (LoadTimes)

        // the step the backdrop's worker is on (WaitMenuBackdrop says it while it waits)
        static volatile string _backdropStep = "not started";
        static long _backdropStepAt = System.Diagnostics.Stopwatch.GetTimestamp();

        static void BackdropStep(string what)
        {
            _backdropStep = what;
            System.Threading.Interlocked.Exchange(ref _backdropStepAt, System.Diagnostics.Stopwatch.GetTimestamp());
        }

        // hudHunter: the main-menu CUSTOMIZE HUD's view (owner 2026-11-23; the App's MenuHudPreview.cs): that hunter alone
        // in the arena, standing at a spawn with no input, its HUD drawn, so the HUD editor has a real HUD to edit from the
        // menus. Not a match: no bots, no rules, no replay, nothing saved but the HUD's own settings
        public static CampaignHost StartMenuBackdrop(string arena, int viewWidth, int viewHeight, Hunter? hudHunter = null)
        {
            var setup = System.Diagnostics.Stopwatch.StartNew();
            BackdropStep($"{arena}: setup");
            PlayerEntity.HostFirstHunt = false;
            PlayerEntity.HostNoLocalSeat = false;
            PlayerEntity.HostHoldMainSpawn = false;
            Scene.Headless = true;
            Scene.CollectDrawItems = true;
            BackdropStep($"{arena}: setup, Music.Init");
            MphRead.Music.Init(); // the room's music setup needs the tables (Start); nothing plays: no host is set
            BackdropStep($"{arena}: setup, after Music.Init");
            Menu.SaveSlot = 0;
            PlayerEntity.MaxPlayers = PlayerEntity.VanillaMaxPlayers; // (a match may have set 8: P8)
            // a match's arena extras stay out of the picture: no crates, breakables, turret, Echoes moves, UA or placed pickups
            MphRecomp.Arenas.EchoesCrates.Enabled = false;
            MphRecomp.Arenas.EchoesBreakables.Enabled = false;
            MphRecomp.Arenas.EchoesBreakables.Mirror = false;
            MphRecomp.Arenas.EchoesTurret.Enabled = false;
            MphRecomp.Arenas.EchoesTurret.Mirror = false;
            MphRecomp.Arenas.EchoesMovement.Enabled = false;
            MphRecomp.Arenas.EchoesAmmo.Enabled = false;
            MphRecomp.Arenas.PlacedPickups.Enabled = false;
            MphRecomp.Arenas.PlacedPickups.CratesEnabled = false;
            MphRecomp.Arenas.PlacedPickups.BaseEnabled = false;
            long beforeScene = setup.ElapsedMilliseconds;
            BackdropStep($"{arena}: new scene");
            var scene = new Scene(new Vector2i(viewWidth, viewHeight), null!, null!, _ => { }, () => { });
            var host = new CampaignHost(scene) { IsMenuBackdrop = true, IsHudPreview = hudHunter != null };
            MphRecomp.Holiday.HolidayBells.MenuScene(scene); // no sleigh bells in the menus (owner 2026-12-10)
            BackdropStep($"{arena}: room (AddRoom)");
            long madeScene = setup.ElapsedMilliseconds;
            var sw = System.Diagnostics.Stopwatch.StartNew();
            if (hudHunter is Hunter hunter)
            {
                // the HUD preview: one seat, this device's (its model, effects and HUD), the room's one-player layer
                PlayerEntity.MainPlayerIndex = 0;
                PlayerEntity.NetClient = false;
                System.Array.Clear(GameState.HiddenNames);
                scene.AddPlayer(hunter);
                scene.AddRoom(arena, GameMode.Battle, playerCount: 1);
            }
            else
            {
                // no seats: the room's four-player layer (its pickups, jump pads and lights), the camera roams
                SceneSetup.HostNoHunterResources = true; // nobody plays: no hunter models (most of the load)
                try { scene.AddRoom(arena, GameMode.Battle, playerCount: 4); }
                finally { SceneSetup.HostNoHunterResources = false; }
            }
            long room = sw.ElapsedMilliseconds;
            BackdropStep($"{arena}: scene (OnLoad)");
            scene.OnLoad();
            // no match clock: the room loads as a Battle, whose clock (GameState.Setup: 7:00, or the last match's time
            // limit) ran out behind the menus and ended the "match", so the room stopped stepping (map frozen, holiday
            // bells off) while it kept drawing (owner 2026-12-10: "the sligh bells were playing but then stopped and the
            // menu map froze"). A real match's GameState.Setup sets its own clock again
            GameState.MatchTime = -1;
            long loaded = sw.ElapsedMilliseconds;
            BackdropStep($"{arena}: holiday snow (Prepare)");
            // holiday mode's sky map and ground snow here on the worker, not in the menus' first frame (HolidaySnow.Prepare)
            MphRecomp.Holiday.HolidaySnow.Prepare(scene);
            // its snow cover's vertices decoded on another worker meanwhile: the menus' first draw only uploads them
            MphRecomp.Holiday.HolidayGround.DecodeCoverAhead(scene);
            BackdropStep($"{arena}: done");
            double wait = _workerWaitMs;
            _workerWaitMs = 0;
            LoadTimes = $"start {wait:0} ms, setup {beforeScene} ms, new scene {madeScene - beforeScene} ms, room {room} ms, scene {loaded - room} ms, holiday snow {sw.ElapsedMilliseconds - loaded} ms";
            return host;
        }

        // The main-menu CUSTOMIZE HUD's view with no map (owner 2026-11-29: "no loading maps just have these elements on a
        // blank screen with the menu in the background blurred"; and "i just got a game over like it was a real match while
        // editing"): one hunter in a scene with no room (as Frontend/DeepSpaceView.cs has no room), its HUD recorded each
        // step. No room means no match rules (Scene.OnUpdateFrame skips them: no clock, no GAME OVER), no room music and
        // no sound; only the hunter's own models and the HUD's resources load. The App draws only its HUD
        // (CampaignRenderer.MenuBackdrop.cs) over the blurred menus. One MphRead scene at a time, as the backdrop.
        // mode: the editor's MODE pick (owner 2026-11-29: "our editor ... needs to be able to edit elements specific to other
        // game modes"): that mode's HUD, its parts with stand-in values where they'd need the room's nodes or octoliths
        // (Scene.HostHudStandIn), still with no match rules
        public static CampaignHost StartHudView(Hunter hunter, int viewWidth, int viewHeight, GameMode mode = GameMode.Battle)
        {
            var setup = System.Diagnostics.Stopwatch.StartNew();
            PlayerEntity.HostFirstHunt = false;
            PlayerEntity.HostNoLocalSeat = false;
            PlayerEntity.HostHoldMainSpawn = false;
            Scene.Headless = true;
            Scene.CollectDrawItems = true;
            Menu.SaveSlot = 0;
            PlayerEntity.MaxPlayers = PlayerEntity.VanillaMaxPlayers;
            var scene = new Scene(new Vector2i(viewWidth, viewHeight), null!, null!, _ => { }, () => { });
            var host = new CampaignHost(scene) { IsMenuBackdrop = true, IsHudPreview = true };
            MphRecomp.Holiday.HolidayBells.MenuScene(scene); // no sleigh bells in the menus (owner 2026-12-10)
            PlayerEntity.MainPlayerIndex = 0;
            PlayerEntity.NetClient = false;
            System.Array.Clear(GameState.HiddenNames);
            GameState.Mode = mode; // (AddPlayer and the HUD read the mode: that match's HUD)
            PlayerEntity.HostHideScore = false; // (static: TRY CONTROLS leaves it on until the next match, and it hid POINTS here)
            scene.AddPlayer(hunter);
            long made = setup.ElapsedMilliseconds;
            SceneSetup.HostLoadHudView(scene, hunter, mode);
            long loaded = setup.ElapsedMilliseconds;
            scene.HostStartWithoutRoom();
            scene.OnLoad();
            // standing at the origin, full energy, its starting weapon: as a match spawn has it (the HUD's start state)
            PlayerEntity player = PlayerEntity.Main;
            player.Spawn(Vector3.Zero, -Vector3.UnitZ, Vector3.UnitY, MphRead.Formats.Culling.NodeRef.None, respawn: false);
            LoadTimes = $"no room: scene {made} ms, {hunter}'s resources {loaded - made} ms, init {setup.ElapsedMilliseconds - loaded} ms";
            return host;
        }

        // one 60 Hz step of the room alone (no input, no players)
        public void StepBackdrop() => Scene.OnUpdateFrame();

        // the arena's player spawn points (position, facing), in entity order: the backdrop's fallback cameras
        public List<(Vector3 Position, Vector3 Facing)> SpawnPoints()
        {
            var spawns = new List<(Vector3, Vector3)>();
            foreach (EntityBase entity in Scene.Entities)
            {
                if (entity is PlayerSpawnEntity spawn)
                {
                    Vector3 facing = spawn.FacingVector;
                    if (spawn.FacingFlipped) facing = -facing;
                    spawns.Add((spawn.Position, facing));
                }
            }
            return spawns;
        }
    }
}
