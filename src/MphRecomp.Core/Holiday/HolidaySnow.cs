using System;
using System.Collections.Generic;
using MphRead;
using MphRead.Effects;
using MphRead.Entities;
using MphRead.Formats;
using MphRead.Formats.Collision;
using MphRecomp.Arenas;
using MphRecomp.Render;
using OpenTK.Mathematics;

namespace MphRecomp.Holiday
{
    // HOLIDAY MODE's snow (owner 2026-11-20), built the way Phendrana Shorelines' snow works (docs/HOLIDAY_SNOW.md; our
    // own code and flake, nothing of Prime's). This side works out, once per room, where snow may fall; the app draws
    // the flakes (MphRecomp.App CampaignRenderer.HolidaySnow.cs: a field of stateless flakes round the camera, one draw).
    //
    // The sky map, one rule for all the snow (owner 2026-11-21: "maps that are fully inside and dont have sky visible SHOULD
    // NEVER have snow. maps that are outside but have several inside areas should never have snow falling through
    // ceiling", one universal rule, no per-map patches). The room's floor plan in SkyCell x SkyCell cells; each cell gets
    // the highest point of the room's drawn geometry over ANY part of it (every triangle clipped to the cell), and whether
    // that top surface is seen from above. Snow is only ever where it sees the sky: over a cell whose top is seen from
    // above (a floor, a roof's top), and above that top. So:
    //   - under a ceiling (drawn facing down, seen only from under it) no snow at any height, flat or sloped. The old map
    //     took one height at each 1.5-unit cell's middle, and under a sloped or curved ceiling flakes showed in the band
    //     below the ceiling's high side, then vanished on falling past the middle's height (Data Shrine, owner
    //     2026-11-21: "falling through a ceiling, realizing it shouldnt be there, then disappears")
    //   - over nothing (out in space past Head Shot's arms) or past the room's walls, none; but the empty gap between two
    //     separate outdoor areas (Spires' two islands) snows, as you fly across it (FindGaps, owner 2026-12-23)
    //   - a room with no cell open to the sky (all indoors) gets no snow at all, falling or on the ground, and its bells
    //     play everywhere (HolidayBells)
    // Built whole when the room loads. The ground snow (HolidayGround) and the bells (HolidayBells) ask this same map.
    //
    // The ground snow and breath also use the drawn roofs below, the ground snow reaching DriftReach in under ledges
    // (where real snow would pile up) and deeper in corners.
    public static class HolidaySnow
    {
        public const float SkyCell = 0.5f; // MPH units
        public const short NoRoof = short.MinValue;
        const int MaxCells = 4_000_000; // a room bigger than this many cells gets coarser ones
        const float Tie = 0.05f; // two tops this close are one height: the cell is open only if both are seen from above
        const float MinSky = 4; // sq units: a smaller patch of open cells is a seam or a frame's top, not sky

        // the room's sky map, row-major in X then Z
        public sealed class RoofMap
        {
            public int RoomId;
            public float X0, Z0, Cell = SkyCell;
            public int W, H;
            // per cell: the highest drawn point over any part of it (x 8; NoRoof: nothing there at all), and whether that
            // top surface is seen from above
            public short[] Top = Array.Empty<short>();
            public bool[] Open = Array.Empty<bool>();
            public int OpenCells;
            // the empty space between two outdoor areas of the room (FindGaps; empty when the room has none): snow falls
            // through it at any height, though nothing is drawn there
            public bool[] Gap = Array.Empty<bool>();
            public int GapCells;
            // the lava and acid the ground snow keeps off (HolidayGround.Hazards): their tops, and how far under each a
            // floor is still in it
            public List<(Vector3 A, Vector3 B, Vector3 C, float Deep)> Hazards = new();

            // some of the room is open to the sky (none: an indoor room, no snow anywhere)
            public bool AnyOpen => OpenCells > 0;

            public int CellAt(Vector3 at)
            {
                int x = (int)MathF.Floor((at.X - X0) / Cell), z = (int)MathF.Floor((at.Z - Z0) / Cell);
                return x < 0 || z < 0 || x >= W || z >= H ? -1 : z * W + x;
            }

            // snow may be here: over a cell open to the sky, and above everything in that cell
            public bool SeesSky(Vector3 at)
            {
                int i = CellAt(at);
                return i >= 0 && Open[i] && at.Y * 8 >= Top[i];
            }

            // a flake may be here: where the sky is seen, or in the gap between two outdoor areas. The falling snow and the
            // bells ask this; the ground snow asks SeesSky, so a gap changes nothing it lays down
            public bool SnowsAt(Vector3 at)
            {
                int i = CellAt(at);
                return i >= 0 && (Open[i] && at.Y * 8 >= Top[i] || Gap.Length > 0 && Gap[i]);
            }

            // the edge of the room's solid middle: the outermost ring (a unit wide, round the map's middle) with something
            // drawn over every cell, a cell and a unit past it. Head Shot: its cone roof's rim (~57), not its arms' ends
            // (~115) nor the gaps by its tower (30-40)
            public float FarRadius
            {
                get
                {
                    if (_far < 0)
                    {
                        float cx = X0 + W * Cell / 2, cz = Z0 + H * Cell / 2;
                        int rings = (int)(MathF.Sqrt(W * W + H * H) * Cell / 2) + 2;
                        var drawn = new int[rings];
                        var voids = new int[rings];
                        for (int z = 0; z < H; z++)
                        {
                            for (int x = 0; x < W; x++)
                            {
                                float dx = X0 + (x + 0.5f) * Cell - cx, dz = Z0 + (z + 0.5f) * Cell - cz;
                                int r = Math.Min(rings - 1, (int)MathF.Sqrt(dx * dx + dz * dz));
                                if (Top[z * W + x] == NoRoof) voids[r]++; else drawn[r]++;
                            }
                        }
                        int solid = 0;
                        for (int r = 0; r < rings; r++)
                        {
                            if (drawn[r] > 0 && voids[r] == 0) solid = r;
                        }
                        _far = solid + 1 + Cell + 1;
                    }
                    return _far;
                }
            }
            float _far = -1;

            // far out in space: nothing drawn over or under here, past the room's solid middle (FarRadius)
            public bool FarOut(Vector3 at)
            {
                int i = CellAt(at);
                if (i >= 0 && Top[i] != NoRoof) return false;
                float dx = at.X - (X0 + W * Cell / 2), dz = at.Z - (Z0 + H * Cell / 2);
                return dx * dx + dz * dz > FarRadius * FarRadius;
            }

            // the column here is open to the sky (its top seen from above), at whatever height
            public bool OpenAt(Vector3 at)
            {
                int i = CellAt(at);
                return i >= 0 && Open[i];
            }
        }

        public static bool Enabled { get; private set; }
        // the current room's map (null: none yet, or holiday mode off); swapped whole, read by the app's draw
        // (kept in _map while holiday mode is off, so switching it back on in the same room finds it: Main Quarry, owner 2026-12-04)
        public static RoofMap? Map => Enabled ? _map : null;
        static RoofMap? _map;
        // the arenas no flakes fall in, their ground snow kept (owner 2026-12-01, Head Shot: "there is still snowfall
        // seemingly exactly where there was before and shouldnt be": out in space, its only open sky is a thin ring round
        // the tower's top and slits by its arms, where nothing is drawn over). Only these
        static readonly HashSet<string> NoFall = new() { "Head Shot" };
        // of those, the ones that snow far out in space instead, past everything drawn (owner 2026-12-05, walk #11, Head
        // Shot: "i wonder if we can have snow in the distance where the 'roof' of that round cone shape that arcs above the
        // map is not", then "Add it"): never inside the arena or its tower's gap. Only these
        static readonly HashSet<string> FarOnly = new() { "Head Shot" };
        // the rooms the owner calls indoors though a drawn sky shows through a gap in them: no snow at all, falling or on the
        // ground, as a room that sees no sky (owner 2026-12-07, Helm Room: "just git rid of it all in helm room", after the
        // light well was roofed and patches by its window and jump pads stayed; owner 2026-12-07 in the Oubliette landing,
        // relayed by: "lets do no snow at all in oubliette": the campaign's Oubliette rooms 89-92). Only these, by
        // in-game name or internal name; owner 2026-12-07 "yes" to the multiplayer Oubliette too: "Gorea Prison" (room 118, by
        // its internal name, as its in-game name "Oubliette" is the campaign's too)
        static readonly HashSet<string> Indoors = new() { "Helm Room", "Gorea_Land", "Gorea_Peek", "Gorea_b1", "Gorea_b2", "Gorea Prison" };
        static bool OwnerIndoors(int roomId)
        {
            try
            {
                RoomMetadata? meta = Metadata.GetRoomById(roomId, noThrow: true);
                return meta != null && (meta.InGameName is string name && Indoors.Contains(name) || Indoors.Contains(meta.Name));
            }
            catch
            {
                return false;
            }
        }
        public static bool FallsFarOnly(int roomId)
        {
            try
            {
                return Metadata.GetRoomById(roomId, noThrow: true)?.InGameName is string arena && FarOnly.Contains(arena);
            }
            catch (ArgumentOutOfRangeException)
            {
                return false;
            }
        }

        public static bool FallsIn(int roomId)
        {
            try
            {
                return !(Metadata.GetRoomById(roomId, noThrow: true)?.InGameName is string arena && NoFall.Contains(arena));
            }
            catch (ArgumentOutOfRangeException)
            {
                return true; // an imported arena or a made map: not a room of the game's own
            }
        }

        const float CellXZ = 2f; // the drawn roofs' buckets (ground snow, breath)
        const float SkyRay = 300f; // how far up a ray looks for a roof
        static Scene? _scene;
        static int _roomId = -1;
        // the room's drawn roof triangles (anything not upright), by 2x2 column, and each once
        static readonly Dictionary<(int, int), List<(Vector3 A, Vector3 B, Vector3 C)>> _roofs = new();
        static readonly List<(Vector3, Vector3, Vector3)> _drawn = new();
        static readonly List<sbyte> _drawnFacing = new(); // _drawn's: 1 seen from above, -1 only from below, 0 both
        static readonly List<Vector3> _drawnSky = new(); // the corners of the room's sky shapes (DrawnTris)
        static readonly List<(Vector3 Lo, Vector3 Hi)> _drawnWalls = new(); // the drawn walls' boxes (DrawnTris; CloseWells)
        static bool _roofsBuilt;
        const float SkyTriangle = 60f; // a triangle wider than this is the sky dome
        const float SkyReach = 30f; // how far past the room's collision a sky shape reaches

        // HOLIDAY MODE: "on", "off" or "auto" (December 1 to January 6)
        public static void Apply(string? mode)
        {
            Enabled = IsOn(mode);
            if (Enabled) HolidayPresentModels.Preload(); // Limoki's present models read on a worker, ready before a match
            Scene.HostCosmeticFrame = Frame;
            Scene.HostCosmeticAfter = HolidayBreath.After;
            RoomEntity.HostTransitionLoadStart = PrepareCrossing; // a door's room load: its snow made beside it
            RoomEntity.HostTransitionLoadWait = WaitCrossing; // and done before the room swaps in
        }

        // what Apply would set, without setting it (the menus' backdrop picks its arena before it applies the settings)
        public static bool IsOn(string? mode)
        {
            DateTime now = DateTime.Now;
            bool season = now.Month == 12 || (now.Month == 1 && now.Day <= 6);
            bool on = mode == "on" || (mode == "auto" && season);
            return on;
        }


        static void Frame(Scene scene)
        {
            // a door crossing under way: the room already has the incoming room's id and model (SetUpRoom on the load's
            // worker) though the swap hasn't drawn it yet. Its snow is made beside the load (PrepareCrossing, from the load's
            // start) and taken in the swap's frame, never made here: Ready built the sky map on this thread mid-crossing, or
            // Prepare waited here for the worker, a hitch on each snowy room's entry (owner 2026-12-07: "we need to make sure
            // all rooms load smoothly and instantly with snow like the menu maps")
            if (GameState.TransitionState != TransitionState.None && scene.Room is RoomEntity { LoaderDoor: not null }
                && scene.RoomId != _roomId)
            {
                return;
            }
            if ((scene != _scene || scene.RoomId != _roomId) && _early != null && _earlyRoom == scene.RoomId && !_earlyForMenus)
            {
                Prepare(scene); // a crossing's sky map and ground snow, made beside its load (PrepareCrossing)
            }
            if (!Ready(scene))
            {
                return;
            }
            HolidayGround.Frame(scene);
            // (breath anywhere on a map with open sky somewhere, indoor parts too; none on a fully indoor map: owner 2026-11-30)
            HolidayBreath.Frame(scene, Map?.AnyOpen == true);
        }

        // a room's snow made ready before its first frame, off the GL thread (the menus' arena backdrop, built on a worker:
        // CampaignHost.StartMenuBackdrop): the sky map and the ground snow, so the first frame finds them done (Frame
        // skips a room already built). An arena's ground snow not built ahead yet (HolidayGround.Prebuild, every room
        // again after an update) froze the menus' first frame back from a game 1.4 s (Main Gyro Chamber, Odin 2026-11-21)
        public static void Prepare(Scene scene)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var task = _early;
            _early = null;
            _earlyForMenus = false;
            Early? early = null;
            if (task != null)
            {
                try { early = task.Result; } // (still going: it's further along than starting over)
                catch (AggregateException) { }
            }
            long waited = sw.ElapsedMilliseconds;
            if (early != null && (early.RoomId != scene.RoomId || !Enabled))
            {
                early = null;
            }
            if (early != null)
            {
                Adopt(scene, early);
                Console.WriteLine($"Holiday snow: room {early.RoomId}'s sky map and ground snow made beside its load (map {early.MapMs} ms,"
                    + $" ground {early.GroundMs} ms), waited {waited} ms for them");
            }
            if (Ready(scene))
            {
                HolidayGround.Frame(scene, early?.Ground);
            }
            if (early != null && Environment.GetEnvironmentVariable("MPH_HOLIDAY_EARLY_CHECK") == "1")
            {
                CheckEarly(scene, early);
            }
        }

        // ---- the menus' backdrop: its snow made beside its room load (owner 2026-11-22: "can we get back to instant loading
        // on initial game load and match quit while keeping snowfall") ----
        // Prepare built the sky map from the loaded room (113 ms on the Odin's Fault Line) and then the ground snow, after the
        // room load, on the backdrop worker's own time: the menus' cold start and the way back from a game waited for it.
        // Started with the backdrop's load (CampaignHost.BeginMenuBackdrop), this makes both from the room's own copies
        // (HolidayGround.SkyMap, as the background build does) on another worker, so Prepare only takes them.

        sealed record Early(int RoomId, RoofMap Map, List<(Vector3 A, Vector3 B, Vector3 C)> Tris, List<sbyte> Facing,
            List<Vector3> Sky, List<(Vector3 A, Vector3 B, Vector3 C)> Ceiling, HolidayGround.Early? Ground, long MapMs, long GroundMs);
        static volatile System.Threading.Tasks.Task<Early?>? _early; // (a door crossing's is started on its load's worker)

        // before the backdrop's worker loads meta's room (Battle, 4 players: StartMenuBackdrop's layers)
        public static void PrepareEarly(RoomMetadata? meta)
        {
            // begun as the game's pause menu opened (PrepareAhead): it's further along than starting over
            if (meta != null && _early != null && _earlyForMenus && _earlyRoom == meta.Id && Enabled)
            {
                // (its ground snow read went with it: its MakeEarly takes that read, so reading again here only did the
                // same 70-84 ms of work twice beside the backdrop's load, Monitor Station on the Odin)
                return;
            }
            _early = null;
            _earlyForMenus = false;
            if (!Enabled || meta == null || Environment.GetEnvironmentVariable("MPH_HOLIDAY_EARLY") == "0") // (0: the old way, timing tests)
            {
                return;
            }
            int mask = SceneSetup.GetNodeLayer(GameMode.Battle, meta.NodeLayer, 4);
            // its ground snow's cache file read meanwhile, by the background build's index (MakeEarly takes it when it's
            // the file its own key names)
            HolidayGround.ReadAheadOnce(meta);
            StartEarly(meta, mask);
        }

        // ---- the game's pause menu opened: the menus' next backdrop's snow made while it's up ----
        // Back from a game the backdrop's build starts at QUIT's YES and the menus' first frame comes ~0.4 s later; a big
        // outdoor room's sky map alone is more than that (Alinos Landfall 711-766 ms, Headshot ~275 on the Odin), so the
        // menus' first frame waited for it (490 ms of work, 2026-12-12). It needs no MphRead scene (the room's own
        // copies, as a door crossing's is made beside a running game), so it starts when the pause opens
        // (MenuArenaBackdrop.ReadAhead, with the ground snow's cache read) and PrepareEarly keeps it at YES. Never taken by
        // the game's own rooms (Frame, PrepareCrossing, WaitCrossing skip it); the pause closing drops it (DropAhead)
        static volatile bool _earlyForMenus;

        public static void PrepareAhead(RoomMetadata? meta)
        {
            if (!Enabled || meta == null || Environment.GetEnvironmentVariable("MPH_HOLIDAY_EARLY") == "0"
                || (_early != null && _earlyForMenus && _earlyRoom == meta.Id))
            {
                return;
            }
            int mask = SceneSetup.GetNodeLayer(GameMode.Battle, meta.NodeLayer, 4); // (StartMenuBackdrop's layers, as PrepareEarly)
            HolidayGround.ReadAheadOnce(meta);
            _earlyForMenus = true; // (before it's there: the game's Frame never sees it unmarked)
            StartEarly(meta, mask);
        }

        public static void DropAhead()
        {
            if (!_earlyForMenus) return;
            _early = null;
            _earlyForMenus = false;
        }

        // ---- a campaign door crossing: the same, beside the incoming room's load ----
        // Ready built the sky map on the game thread in the crossing's last frame: Helm Room's was 115 ms of a 162 ms frame on
        // the Odin (owner 2026-12-03: "just had a hitch and frame drop when loading helm room"). Started when the crossing
        // has put the incoming room in (CampaignRenderer.PredecodeIncomingRoom, ~150 ms before that frame), in the layers the
        // crossing loads it in (RoomEntity's SetUpRoom call: nodeLayerMask 0), and Frame takes it as Prepare does
        public static void PrepareCrossing(RoomMetadata? meta)
        {
            if (!Enabled || meta == null || (_early != null && _earlyRoom == meta.Id && !_earlyForMenus)
                || Environment.GetEnvironmentVariable("MPH_HOLIDAY_EARLY") == "0")
            {
                return;
            }
            int mask = SceneSetup.GetNodeLayer(GameState.Mode, meta.NodeLayer, Features.MaxRoomDetail ? 2 : 0);
            _earlyForMenus = false;
            StartEarly(meta, mask);
        }

        static volatile int _earlyRoom = -1;

        // the door's room load, on its worker before the room swaps in: the snow PrepareCrossing started is done first, so
        // the swap's frame only takes it (the door stays shut that much longer, as for the room's own load)
        static void WaitCrossing(System.Threading.CancellationToken token)
        {
            var task = _early;
            if (task == null || task.IsCompleted || _earlyForMenus)
            {
                return;
            }
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (!task.IsCompleted && !token.IsCancellationRequested)
            {
                task.Wait(10);
            }
            Console.WriteLine($"Holiday snow: the door's room load waited {sw.ElapsedMilliseconds} ms more for room {_earlyRoom}'s snow");
        }

        static void StartEarly(RoomMetadata meta, int mask)
        {
            _earlyRoom = meta.Id;
            _early = System.Threading.Tasks.Task.Run(() =>
            {
                try
                {
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    RoofMap map = HolidayGround.SkyMap(meta, mask, out Model room, out var glass, out var ceiling,
                        out var tris, out var facing, out var sky);
                    long mapMs = sw.ElapsedMilliseconds;
                    HolidayGround.Early? ground = HolidayGround.MakeEarly(room, meta, glass, ceiling, map);
                    return new Early(meta.Id, map, tris, facing, sky, ceiling, ground, mapMs, sw.ElapsedMilliseconds - mapMs);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"Holiday snow: {meta.Name}'s snow not made beside its load ({ex.Message})");
                    return null;
                }
            });
        }

        // Ready's roofs and sky map from what PrepareEarly made
        static void Adopt(Scene scene, Early early)
        {
            _scene = scene;
            _roomId = scene.RoomId;
            _roofs.Clear();
            _drawn.Clear();
            _drawnFacing.Clear();
            _drawnSky.Clear();
            _drawnWalls.Clear();
            _drawn.AddRange(early.Tris);
            _drawnFacing.AddRange(early.Facing);
            _drawnSky.AddRange(early.Sky);
            AddRoofs();
            CeilingFill.Clear();
            CeilingFill.AddRange(early.Ceiling);
            _map = early.Map;
            _roofsBuilt = true;
        }

        // MPH_HOLIDAY_EARLY_CHECK=1 (PC tests): the sky map made the old way from the loaded room, compared with the early one
        static void CheckEarly(Scene scene, Early early)
        {
            RoofMap mine = early.Map;
            var keep = (new List<(Vector3, Vector3, Vector3)>(_drawn), new List<(Vector3, Vector3, Vector3)>(CeilingFill));
            _roofs.Clear();
            _drawn.Clear();
            _drawnFacing.Clear();
            _drawnSky.Clear();
            _drawnWalls.Clear();
            BuildRoofs(scene);
            RoofMap theirs = BuildMap(scene);
            bool same = mine.X0 == theirs.X0 && mine.Z0 == theirs.Z0 && mine.W == theirs.W && mine.H == theirs.H
                && mine.OpenCells == theirs.OpenCells && mine.Top.AsSpan().SequenceEqual(theirs.Top) && mine.Open.AsSpan().SequenceEqual(theirs.Open)
                && _drawn.Count == keep.Item1.Count && CeilingFill.Count == keep.Item2.Count;
            Console.WriteLine($"Holiday snow early check: room {scene.RoomId} sky map {(same ? "MATCHES" : "DIFFERS FROM")} the loaded room's"
                + $" ({_drawn.Count} / {keep.Item1.Count} drawn triangles, {CeilingFill.Count} / {keep.Item2.Count} ceiling)");
            _map = mine; // (the early one stays in use)
        }

        // the room's roofs and sky map, once per room; false while holiday mode is off
        static bool Ready(Scene scene)
        {
            if (scene != _scene || scene.RoomId != _roomId)
            {
                _scene = scene;
                _roomId = scene.RoomId;
                _roofs.Clear();
                _drawn.Clear();
                _drawnFacing.Clear();
                _drawnSky.Clear();
                _drawnWalls.Clear();
                _roofsBuilt = false;
                _map = null;
            }
            if (!Enabled)
            {
                return false;
            }
            if (!_roofsBuilt)
            {
                _roofsBuilt = true;
                BuildRoofs(scene);
                _map = BuildMap(scene);
            }
            return true;
        }

        // a slow wind the whole snowfall sways with (units a second; a few seconds a gust)
        public static Vector2 Wind(float t)
        {
            return new Vector2(0.55f * MathF.Sin(t * MathF.Tau / 8.5f) + 0.2f * MathF.Sin(t * MathF.Tau / 3.3f + 1.1f),
                0.4f * MathF.Sin(t * MathF.Tau / 11.7f + 2.3f) + 0.15f * MathF.Sin(t * MathF.Tau / 4.1f));
        }

        // the sky map from the room's drawn geometry (DrawnTris). Not its collision: MPH arenas have invisible collision
        // caps over open sky (Fault Line's whole play area), which would close the sky everywhere; the collision only
        // fills in ceilings the drawn room leaves out (FillCeilings)
        static RoofMap BuildMap(Scene scene)
        {
            MphCollisionInfo? info = null;
            Vector3 shift = Vector3.Zero;
            if (scene.Room is RoomEntity room && room.RoomCollision.Count > 0 && room.RoomCollision[0].Info is MphCollisionInfo i)
            {
                info = i;
                shift = room.RoomCollision[0].Translation;
            }
            CeilingFill.Clear();
            RoomMetadata? meta = (scene.Room as RoomEntity)?.Meta;
            RoofMap map = BuildMap(scene.RoomId, _drawn, _drawnFacing, DrawsSky(meta, _drawnSky, info, shift), CeilingSource(meta, info), shift,
                CeilingFill, _drawnWalls);
            map.Hazards = HolidayGround.Hazards(scene.RoomId, info, shift);
            return map;
        }

        // the collision FillCeilings may close undrawn ceilings from: an MPH room's (its glass panes aren't drawn, Incubation
        // Vault), none for an imported arena. Its stand-in is its whole render mesh but the blended triangles, and those
        // come back as its glass (ReadGlass), so everything it draws is already in the map: a collision ceiling over its
        // drawn top is an invisible lid over open air. Shooting Gallery's lid at its rim (y ~20) closed its whole outdoor
        // bowl, and no snow fell or lay there (owner 2026-11-21: "it looks like now it thinks there is a ceiling over the big
        // outdoor area")
        internal static MphCollisionInfo? CeilingSource(RoomMetadata? meta, MphCollisionInfo? info)
        {
            return meta != null && EchoesArena.IsEchoesRoom(meta.Name) ? null : info;
        }

        // whether the room draws a sky of its own to see: a node with sky-sized triangles (wider than SkyTriangle) reaching
        // more than SkyReach past the room's collision, as every MPH arena's sky does (MapSkies lists them by name; this
        // goes by shape, so it needs no list). A room without one shows black void past its undrawn ceilings, not sky, and
        // gets no snow at all (owner 2026-11-21: "maps that are fully inside and dont have sky visible SHOULD NEVER have
        // snow"; Sanctorus's open patches were void). An imported arena's stand-in carries no sky: its HD mesh draws its
        // own, so that decides (HdDrawsSky; Main Gyro Chamber and Pipeline draw none, and their stand-ins' small ceiling
        // holes read as open sky once imported arenas lost the collision ceiling fill, CeilingSource). A map maker map's
        // sky is another room's (HostSkyRoom): it goes by the sky map alone. sky: the corners of the room's sky shapes
        // (DrawnTris)
        internal static bool DrawsSky(RoomMetadata? meta, List<Vector3> sky, MphCollisionInfo? info, Vector3 shift)
        {
            if (meta != null && EchoesArena.IsEchoesRoom(meta.Name))
            {
                return HdDrawsSky(meta.Name);
            }
            bool borrowedSky = false;
            borrowedSky = meta != null && meta.HostSkyRoom != null;
            if (info == null || info.Points.Count == 0 || borrowedSky)
            {
                return true;
            }
            Vector3 lo = new Vector3(float.MaxValue), hi = new Vector3(float.MinValue);
            foreach (Vector3 p in info.Points)
            {
                lo = Vector3.ComponentMin(lo, p + shift);
                hi = Vector3.ComponentMax(hi, p + shift);
            }
            foreach (Vector3 p in sky)
            {
                if (p.Y > hi.Y + SkyReach || p.X < lo.X - SkyReach || p.X > hi.X + SkyReach
                    || p.Z < lo.Z - SkyReach || p.Z > hi.Z + SkyReach)
                {
                    return true;
                }
            }
            return false;
        }

        // the same from plain inputs, for HolidayGround.Prebuild's background build (no scene): the drawn triangles and
        // which way each is seen (DrawnTris), whether the room draws a sky (DrawsSky) and its collision; the ceiling cells
        // it closes go in fill
        internal static RoofMap BuildMap(int roomId, List<(Vector3 A, Vector3 B, Vector3 C)> tris, List<sbyte> facing,
            bool drawsSky, MphCollisionInfo? info, Vector3 shift, List<(Vector3 A, Vector3 B, Vector3 C)> fill,
            List<(Vector3 Lo, Vector3 Hi)>? walls = null)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            var map = new RoofMap { RoomId = roomId };
            if (tris.Count == 0)
            {
                return map;
            }
            Vector3 lo = new Vector3(float.MaxValue), hi = new Vector3(float.MinValue);
            foreach ((Vector3 a, Vector3 b, Vector3 c) in tris)
            {
                lo = Vector3.ComponentMin(lo, Vector3.ComponentMin(a, Vector3.ComponentMin(b, c)));
                hi = Vector3.ComponentMax(hi, Vector3.ComponentMax(a, Vector3.ComponentMax(b, c)));
            }
            float cell = SkyCell;
            while ((hi.X - lo.X) / cell * ((hi.Z - lo.Z) / cell) > MaxCells)
            {
                cell *= 1.25f;
            }
            int w = Math.Max(1, (int)MathF.Ceiling((hi.X - lo.X) / cell)), h = Math.Max(1, (int)MathF.Ceiling((hi.Z - lo.Z) / cell));
            map.X0 = lo.X;
            map.Z0 = lo.Z;
            map.Cell = cell;
            map.W = w;
            map.H = h;
            var top = new float[w * h];
            Array.Fill(top, float.NegativeInfinity);
            map.Open = new bool[w * h];
            Raster(tris, facing, map, top, map.Open);
            int stray = DropStrays(map);
            map.Top = new short[w * h];
            int covered = 0;
            for (int i = 0; i < w * h; i++)
            {
                if (float.IsNegativeInfinity(top[i]))
                {
                    map.Top[i] = NoRoof;
                    continue;
                }
                map.Top[i] = (short)Math.Clamp(MathF.Ceiling(top[i] * 8), short.MinValue + 1, short.MaxValue);
                covered++;
            }
            int filled = 0, wells = 0;
            bool ownerIndoors = OwnerIndoors(roomId);
            if (drawsSky && !ownerIndoors)
            {
                filled = info == null ? 0 : FillCeilings(info, shift, map, fill, tris, facing);
                stray += DropStrays(map); // the panes' own slivers
                wells = walls == null ? 0 : CloseWells(map, walls, fill);
            }
            else
            {
                Array.Clear(map.Open); // no sky to see (or indoors per the owner): every hole in its roof is void
            }
            for (int i = 0; i < w * h; i++)
            {
                if (map.Open[i]) map.OpenCells++;
            }
            if (map.AnyOpen && FallsIn(roomId))
            {
                FindGaps(map);
            }
            Console.WriteLine($"Holiday snow sky map: room {roomId}, {w}x{h} cells of {cell:0.00} from ({lo.X:0.0}, {lo.Z:0.0}), "
                + $"{covered} with a surface, {map.OpenCells} open to the sky ({map.OpenCells * cell * cell:0} sq units)"
                + $"{(ownerIndoors ? ", indoors per the owner" : drawsSky ? "" : ", draws no sky")}{(map.AnyOpen ? "" : ", none: indoors, no snow")}, {stray} stray, {filled} closed by the ceiling, "
                + $"{(wells > 0 ? $"{wells} in light wells, " : "")}"
                + $"{(map.GapCells > 0 ? $"{map.GapCells} in the gaps between its areas ({map.GapCells * cell * cell:0} sq units), " : "")}{tris.Count} triangles, "
                + $"{sw.ElapsedMilliseconds} ms");
            return map;
        }

        const float MinArea = 500; // sq units of open sky an area needs before the gap beside it counts (Spires' islands ~2000
                                   // and ~2800; a mountain drawn past Alinos Gateway, scenery, 314)

        // the empty space between two outdoor areas that nothing drawn joins: the void a jump pad throws you across. Echoes'
        // Spires is two islands ~93 units apart, and a flake is drawn to ~34, so the snow stopped as you left one and
        // came back as you landed on the other (owner 2026-12-23: "when you take a bounce pad its not snowing as you fly
        // over"). An area is drawn cells that touch, with MinArea of them open to the sky; a gap is the empty cells straight
        // between two different areas along X or Z. A room in one piece has none, so a hole inside a room stays empty
        static void FindGaps(RoofMap map)
        {
            int w = map.W, h = map.H;
            short[] top = map.Top;
            // the drawn cells as runs along X, joined to the runs they touch in the row before
            var runs = new List<(int Start, int End)>(); // cell numbers, End not in it
            var parent = new List<int>();
            var openIn = new List<int>();
            int Root(int r)
            {
                while (parent[r] != r) r = parent[r] = parent[parent[r]];
                return r;
            }
            int before = 0;
            for (int z = 0; z < h; z++)
            {
                int row = z * w, first = runs.Count, prev = before;
                for (int x = 0; x < w;)
                {
                    if (top[row + x] == NoRoof)
                    {
                        x++;
                        continue;
                    }
                    int from = x, opened = 0;
                    for (; x < w && top[row + x] != NoRoof; x++)
                    {
                        if (map.Open[row + x]) opened++;
                    }
                    int me = runs.Count;
                    runs.Add((row + from, row + x));
                    parent.Add(me);
                    openIn.Add(opened);
                    while (prev < first && runs[prev].End + w < row + from) prev++; // (touching at a corner is touching)
                    for (int k = prev; k < first && runs[k].Start + w <= row + x; k++)
                    {
                        int a = Root(k), b = Root(me);
                        if (a == b) continue;
                        parent[b] = a;
                        openIn[a] += openIn[b];
                    }
                }
                before = first;
            }
            int need = (int)MathF.Ceiling(MinArea / (map.Cell * map.Cell)), areas = 0;
            for (int r = 0; r < runs.Count; r++)
            {
                if (parent[r] == r && openIn[r] >= need) areas++;
            }
            if (areas < 2)
            {
                return;
            }
            // each cell's area (0: nothing drawn, or a piece too small to be one)
            var area = new int[w * h];
            for (int r = 0; r < runs.Count; r++)
            {
                int root = Root(r);
                if (openIn[root] >= need) Array.Fill(area, root + 1, runs[r].Start, runs[r].End - runs[r].Start);
            }
            var gap = new bool[w * h];
            void Line(int start, int step, int count)
            {
                int last = 0, lastAt = -1;
                for (int k = 0; k < count; k++)
                {
                    int a = area[start + k * step];
                    if (a == 0) continue;
                    if (last != 0 && a != last)
                    {
                        for (int m = lastAt + 1; m < k; m++)
                        {
                            if (top[start + m * step] == NoRoof) gap[start + m * step] = true;
                        }
                    }
                    last = a;
                    lastAt = k;
                }
            }
            for (int z = 0; z < h; z++) Line(z * w, 1, w);
            for (int x = 0; x < w; x++) Line(x, w, h);
            foreach (bool g in gap)
            {
                if (g) map.GapCells++;
            }
            if (map.GapCells > 0) map.Gap = gap;
        }

        // every triangle onto every cell it covers any part of: its highest point there (the triangle clipped to the cell; a
        // flat piece's highest point is a corner) and whether it is seen from above (facing: 1 from above, -1 only from
        // below, 0 both). Where two tops tie (a roof's edge meeting a ceiling's), the cell is open only if both are
        static void Raster(List<(Vector3 A, Vector3 B, Vector3 C)> tris, List<sbyte>? facing, RoofMap map, float[] top, bool[] open)
        {
            float cell = map.Cell;
            int w = map.W, h = map.H;
            var p = new Vector3[8];
            var q = new Vector3[8];
            for (int t = 0; t < tris.Count; t++)
            {
                (Vector3 a, Vector3 b, Vector3 c) = tris[t];
                bool up = facing == null || facing[t] >= 0;
                int i0 = Math.Max(0, (int)MathF.Floor((MathF.Min(a.X, MathF.Min(b.X, c.X)) - map.X0) / cell));
                int i1 = Math.Min(w - 1, (int)MathF.Floor((MathF.Max(a.X, MathF.Max(b.X, c.X)) - map.X0) / cell));
                int j0 = Math.Max(0, (int)MathF.Floor((MathF.Min(a.Z, MathF.Min(b.Z, c.Z)) - map.Z0) / cell));
                int j1 = Math.Min(h - 1, (int)MathF.Floor((MathF.Max(a.Z, MathF.Max(b.Z, c.Z)) - map.Z0) / cell));
                for (int j = j0; j <= j1; j++)
                {
                    float cz = map.Z0 + j * cell;
                    for (int i = i0; i <= i1; i++)
                    {
                        float cx = map.X0 + i * cell;
                        p[0] = a;
                        p[1] = b;
                        p[2] = c;
                        int n = Clip(p, 3, q, true, cx, 1);
                        n = Clip(q, n, p, true, cx + cell, -1);
                        n = Clip(p, n, q, false, cz, 1);
                        n = Clip(q, n, p, false, cz + cell, -1);
                        if (n == 0)
                        {
                            continue;
                        }
                        float y = p[0].Y;
                        for (int k = 1; k < n; k++)
                        {
                            y = MathF.Max(y, p[k].Y);
                        }
                        int at = j * w + i;
                        if (y > top[at] + Tie)
                        {
                            top[at] = y;
                            open[at] = up;
                        }
                        else if (y >= top[at] - Tie)
                        {
                            top[at] = MathF.Max(top[at], y);
                            open[at] &= up;
                        }
                    }
                }
            }
        }

        // open cells that are not sky: a thin seam between two ceiling meshes, a door frame's top inside the wall, a ledge
        // poking up between a ceiling's panels (Data Shrine, Processor Core, Ice Hive, Stasis Bunker each showed a few). An
        // open cell stays only if it sits in a patch at least two cells wide every way (an opening: cells whose 3x3 block
        // is all open, grown back by one) and that patch holds MinSky; the cells dropped are returned
        static int DropStrays(RoofMap map)
        {
            int w = map.W, h = map.H;
            bool[] open = map.Open;
            var core = new bool[w * h];
            for (int z = 1; z + 1 < h; z++)
            {
                for (int x = 1; x + 1 < w; x++)
                {
                    bool all = true;
                    for (int dz = -1; dz <= 1 && all; dz++)
                    {
                        for (int dx = -1; dx <= 1 && all; dx++)
                        {
                            all = open[(z + dz) * w + x + dx];
                        }
                    }
                    core[z * w + x] = all;
                }
            }
            var keep = new bool[w * h];
            for (int z = 0; z < h; z++)
            {
                for (int x = 0; x < w; x++)
                {
                    if (!open[z * w + x])
                    {
                        continue;
                    }
                    for (int dz = -1; dz <= 1 && !keep[z * w + x]; dz++)
                    {
                        for (int dx = -1; dx <= 1; dx++)
                        {
                            int nx = x + dx, nz = z + dz;
                            if (nx >= 0 && nz >= 0 && nx < w && nz < h && core[nz * w + nx])
                            {
                                keep[z * w + x] = true;
                                break;
                            }
                        }
                    }
                }
            }
            int minCells = (int)MathF.Ceiling(MinSky / (map.Cell * map.Cell));
            var seen = new bool[w * h];
            var patch = new List<int>();
            var stack = new Stack<int>();
            for (int start = 0; start < w * h; start++)
            {
                if (!keep[start] || seen[start])
                {
                    continue;
                }
                patch.Clear();
                seen[start] = true;
                stack.Push(start);
                while (stack.Count > 0)
                {
                    int i = stack.Pop();
                    patch.Add(i);
                    int x = i % w, z = i / w;
                    for (int d = 0; d < 4; d++)
                    {
                        int nx = x + (d == 0 ? 1 : d == 1 ? -1 : 0), nz = z + (d == 2 ? 1 : d == 3 ? -1 : 0);
                        int n = nz * w + nx;
                        if (nx >= 0 && nz >= 0 && nx < w && nz < h && keep[n] && !seen[n])
                        {
                            seen[n] = true;
                            stack.Push(n);
                        }
                    }
                }
                if (patch.Count < minCells)
                {
                    foreach (int i in patch) keep[i] = false;
                }
            }
            int dropped = 0;
            for (int i = 0; i < w * h; i++)
            {
                if (open[i] && !keep[i])
                {
                    open[i] = false;
                    dropped++;
                }
            }
            return dropped;
        }

        // the polygon's part on one side of x (or z) = bound (side 1: above it, -1: below), into dst; its corner count
        static int Clip(Vector3[] src, int n, Vector3[] dst, bool alongX, float bound, int side)
        {
            int m = 0;
            for (int k = 0; k < n; k++)
            {
                Vector3 a = src[k], b = src[(k + 1) % n];
                float da = side * ((alongX ? a.X : a.Z) - bound), db = side * ((alongX ? b.X : b.Z) - bound);
                if (da >= 0)
                {
                    dst[m++] = a;
                }
                if (da >= 0 != db >= 0)
                {
                    dst[m++] = a + (b - a) * (da / (da - db));
                }
            }
            return m;
        }

        const float CeilingMatch = 1.5f; // how near a hole's collision ceiling must sit to the drawn roof round it

        // the room's ceiling where it isn't drawn: cells whose collision tops the drawn room by more than CeilingMatch, in a
        // patch the drawn roof closes round at that same height, get the collision's height as their top. Incubation Vault's
        // glass ceiling is drawn only as its frame and strips (the panes are the sky seen through), but its collision is
        // whole, so snow fell through the panes into the room (owner 2026-11-20). The patch must be closed in: Fault
        // Line's invisible cap over its open play area meets the room's edge, not a drawn roof, and stays open. The panes
        // are glass to the sky: snow falls onto them, not past them. Their triangles also shelter the ground snow
        // (CeilingFill)
        // A pane also needs drawn see-through glass round it at the ceiling's height (a translucent room mesh, facing +-2 from
        // DrawnTris). Incubation Vault's panes are framed by _mpu_s02TopGlass (translucent, at the ceiling's 16.9), so they
        // read as glass. Weapons Complex's four shafts (room 101/68, lid at y 19.1, x +-34 z +-2) are framed by plain
        // ceiling with the shaft walls going on up past the lid, and nothing drawn over them in any layer (no hidden mesh,
        // no object): the game shows open space there, and snow must fall down them (owner 2026-12-01: "the gap in weapons
        // complex just visually appears as space and not glass"). The same holds for Celestial Gateway's skylight and Elder
        // Passage's shafts. tris, facing: the drawn triangles and which way each is seen (DrawnTris)
        static int FillCeilings(MphCollisionInfo info, Vector3 shift, RoofMap map, List<(Vector3 A, Vector3 B, Vector3 C)> fill,
            List<(Vector3 A, Vector3 B, Vector3 C)> tris, List<sbyte> facing)
        {
            var col = new List<(Vector3 A, Vector3 B, Vector3 C)>();
            foreach (CollisionData data in info.Data)
            {
                if (MathF.Abs(info.Planes[data.PlaneIndex].Y) < 0.2f)
                {
                    continue; // a wall
                }
                Vector3 p0 = info.Points[info.PointIndices[data.PointStartIndex]] + shift;
                for (int q = 1; q + 1 < data.PointIndexCount; q++)
                {
                    col.Add((p0, info.Points[info.PointIndices[data.PointStartIndex + q]] + shift,
                        info.Points[info.PointIndices[data.PointStartIndex + q + 1]] + shift));
                }
            }
            if (col.Count == 0)
            {
                return 0;
            }
            int w = map.W, h = map.H;
            float cell = map.Cell;
            var ceiling = new float[w * h];
            Array.Fill(ceiling, float.NegativeInfinity);
            Raster(col, null, map, ceiling, new bool[w * h]);
            // where the room draws see-through glass, and its height there
            var glassTris = new List<(Vector3 A, Vector3 B, Vector3 C)>();
            for (int t = 0; t < tris.Count && t < facing.Count; t++)
            {
                if (facing[t] == 2 || facing[t] == -2) glassTris.Add(tris[t]);
            }
            var glassTop = new float[w * h];
            Array.Fill(glassTop, float.NegativeInfinity);
            if (glassTris.Count > 0) Raster(glassTris, null, map, glassTop, new bool[w * h]);
            var hole = new bool[w * h];
            for (int i = 0; i < w * h; i++)
            {
                short r = map.Top[i];
                hole[i] = !float.IsNegativeInfinity(ceiling[i]) && (r == NoRoof || ceiling[i] - r / 8f > CeilingMatch);
            }
            // each patch of holes: closed when it doesn't reach the map's edge and at least half its edge is drawn roof at the
            // ceiling's height (the rest may step down to a lower roof, Incubation Vault's ends, or up to a strut)
            var seen = new bool[w * h];
            var filledAt = new bool[w * h];
            var patch = new List<int>();
            var stack = new Stack<int>();
            int filled = 0;
            for (int start = 0; start < w * h; start++)
            {
                if (!hole[start] || seen[start])
                {
                    continue;
                }
                patch.Clear();
                seen[start] = true;
                stack.Push(start);
                int match = 0, edge = 0, matchOpen = 0, framed = 0;
                bool open = false;
                while (stack.Count > 0)
                {
                    int i = stack.Pop();
                    patch.Add(i);
                    int x = i % w, z = i / w;
                    for (int d = 0; d < 4; d++)
                    {
                        int nx = x + (d == 0 ? 1 : d == 1 ? -1 : 0), nz = z + (d == 2 ? 1 : d == 3 ? -1 : 0);
                        if (nx < 0 || nz < 0 || nx >= w || nz >= h)
                        {
                            open = true;
                            continue;
                        }
                        int n = nz * w + nx;
                        if (hole[n])
                        {
                            if (!seen[n])
                            {
                                seen[n] = true;
                                stack.Push(n);
                            }
                            continue;
                        }
                        edge++;
                        short r = map.Top[n];
                        if (r != NoRoof && MathF.Abs(r / 8f - ceiling[i]) <= CeilingMatch)
                        {
                            match++;
                            if (map.Open[n]) matchOpen++;
                        }
                        if (!float.IsNegativeInfinity(glassTop[n]) && MathF.Abs(glassTop[n] - ceiling[i]) <= CeilingMatch)
                        {
                            framed++;
                        }
                    }
                }
                // and the roof round it at that height is a ceiling (seen from below): a pane's frame. Where it is mostly the
                // top of a wall or a floor (seen from above), the patch is open air under an invisible lid at the rim's
                // height: the campaign Weapons Complex courtyard (lid at y 31, rim 154 of 154 seen from above) and every
                // imported arena's lid. The panes this is for (Incubation Vault; once also Celestial Gateway, Weapons Complex's
                // shafts, Elder Passage) have none of their rim seen from above (owner 2026-11-21, Shooting Gallery)
                if (open || match * 2 < edge || matchOpen * 4 >= match || framed == 0)
                {
                    continue;
                }
                foreach (int i in patch)
                {
                    map.Top[i] = (short)Math.Clamp(MathF.Ceiling(ceiling[i] * 8), short.MinValue + 1, short.MaxValue);
                    map.Open[i] = true;
                    filledAt[i] = true;
                    Shelter(i);
                    filled++;
                }
            }
            // the drawn strips, struts and frame between the filled panes (at the ceiling or over it): the ground snow's own
            // look-up may pass beside a strip, so they shelter at the ceiling too
            for (int i = 0; i < w * h; i++)
            {
                if (filledAt[i] || hole[i] || float.IsNegativeInfinity(ceiling[i]) || map.Top[i] == NoRoof
                    || map.Top[i] / 8f < ceiling[i] - CeilingMatch)
                {
                    continue;
                }
                int x = i % w, z = i / w;
                bool near = false;
                for (int dz = -1; dz <= 1 && !near; dz++)
                {
                    for (int dx = -1; dx <= 1 && !near; dx++)
                    {
                        int nx = x + dx, nz = z + dz;
                        near = nx >= 0 && nz >= 0 && nx < w && nz < h && filledAt[nz * w + nx];
                    }
                }
                if (near) Shelter(i);
            }
            return filled;

            void Shelter(int i)
            {
                float x0 = map.X0 + i % w * cell, z0 = map.Z0 + i / w * cell, y = ceiling[i];
                var a = new Vector3(x0, y, z0);
                var b = new Vector3(x0 + cell, y, z0);
                var c = new Vector3(x0 + cell, y, z0 + cell);
                var e = new Vector3(x0, y, z0 + cell);
                fill.Add((a, b, c));
                fill.Add((a, c, e));
            }
        }

        const float WellRim = 0.9f;  // how much of a light well's rim must be ceiling
        const float WellDeep = 1f;   // how far its walls rise past the ceiling, in widths of the hole (its narrow side)

        // light wells: an open patch that is a hole in the drawn ceiling (WellRim of its rim is ceiling seen from below, over
        // the patch's own top, and it doesn't reach the map's edge) whose drawn walls rise on from that ceiling, unbroken, on
        // every side by at least WellDeep times its narrow width is roofed: its cells close at the walls' top and shelter the
        // ground under them (fill). Looking up such a shaft shows its walls and only a sliver of sky straight up, and the
        // owner looked up Helm Room's (6 over a 5-wide hole, lit at its top) and saw "solid ceiling" (2026-12-03). Weapons
        // Complex's shaft halves rise 2.2 over 3 (0.74) and read as open space (owner 2026-12-01), so they stay open, and so
        // does every other room's hole (Compression Chamber 0.74, Alimbic Gardens 0.72, Subterranean 0.66, Council Chamber
        // 0.60, Echo Hall 0.51; Fuel Stack's small holes beside a tall wall have no walls round them). The walls are the
        // drawn upright triangles' boxes (DrawnTris); the cells it closed are returned
        static int CloseWells(RoofMap map, List<(Vector3 Lo, Vector3 Hi)> walls, List<(Vector3 A, Vector3 B, Vector3 C)> fill)
        {
            int w = map.W, h = map.H;
            float cell = map.Cell;
            var seen = new bool[w * h];
            var patch = new List<int>();
            var stack = new Stack<int>();
            var rimY = new List<float>();
            var near = new List<(Vector3 Lo, Vector3 Hi)>();
            int closed = 0;
            for (int start = 0; start < w * h; start++)
            {
                if (!map.Open[start] || seen[start])
                {
                    continue;
                }
                patch.Clear();
                rimY.Clear();
                seen[start] = true;
                stack.Push(start);
                bool edge = false;
                int rim = 0;
                float top = float.MinValue;
                int x0 = w, x1 = 0, z0 = h, z1 = 0;
                var rimCells = new List<int>();
                while (stack.Count > 0)
                {
                    int i = stack.Pop();
                    patch.Add(i);
                    int x = i % w, z = i / w;
                    x0 = Math.Min(x0, x);
                    x1 = Math.Max(x1, x);
                    z0 = Math.Min(z0, z);
                    z1 = Math.Max(z1, z);
                    top = MathF.Max(top, map.Top[i] / 8f);
                    for (int d = 0; d < 4; d++)
                    {
                        int nx = x + (d == 0 ? 1 : d == 1 ? -1 : 0), nz = z + (d == 2 ? 1 : d == 3 ? -1 : 0);
                        if (nx < 0 || nz < 0 || nx >= w || nz >= h)
                        {
                            edge = true;
                            continue;
                        }
                        int n = nz * w + nx;
                        if (map.Open[n])
                        {
                            if (!seen[n])
                            {
                                seen[n] = true;
                                stack.Push(n);
                            }
                            continue;
                        }
                        rim++;
                        rimCells.Add(n);
                    }
                }
                if (edge || rim == 0)
                {
                    continue;
                }
                foreach (int n in rimCells)
                {
                    if (map.Top[n] != NoRoof && map.Top[n] / 8f > top + 1)
                    {
                        rimY.Add(map.Top[n] / 8f);
                    }
                }
                if (rimY.Count < rim * WellRim)
                {
                    continue; // not a hole in a ceiling
                }
                rimY.Sort();
                float ceiling = rimY[rimY.Count / 2];
                float bx0 = map.X0 + x0 * cell, bx1 = map.X0 + (x1 + 1) * cell;
                float bz0 = map.Z0 + z0 * cell, bz1 = map.Z0 + (z1 + 1) * cell;
                float narrow = MathF.Min(bx1 - bx0, bz1 - bz0);
                // each side's walls, risen on from the ceiling without a gap: the lowest side is the well's top
                float wellTop = float.MaxValue;
                for (int side = 0; side < 4 && wellTop - ceiling >= WellDeep * narrow; side++)
                {
                    bool alongZ = side < 2; // the x = bx0 / bx1 sides run along z
                    float at = side switch { 0 => bx0, 1 => bx1, 2 => bz0, _ => bz1 };
                    near.Clear();
                    foreach ((Vector3 lo, Vector3 hi) in walls)
                    {
                        float a0 = alongZ ? lo.X : lo.Z, a1 = alongZ ? hi.X : hi.Z; // across the side
                        float s0 = alongZ ? lo.Z : lo.X, s1 = alongZ ? hi.Z : hi.X; // along it
                        float span0 = alongZ ? bz0 : bx0, span1 = alongZ ? bz1 : bx1;
                        if (a1 < at - cell || a0 > at + cell || s1 < span0 || s0 > span1 || hi.Y <= ceiling)
                        {
                            continue;
                        }
                        near.Add((lo, hi));
                    }
                    float reach = ceiling;
                    for (bool grew = true; grew;)
                    {
                        grew = false;
                        foreach ((Vector3 lo, Vector3 hi) in near)
                        {
                            if (lo.Y <= reach + 0.3f && hi.Y > reach)
                            {
                                reach = hi.Y;
                                grew = true;
                            }
                        }
                    }
                    wellTop = MathF.Min(wellTop, reach);
                }
                if (wellTop - ceiling < WellDeep * narrow)
                {
                    continue;
                }
                short shut = (short)Math.Clamp(MathF.Ceiling(wellTop * 8), short.MinValue + 1, short.MaxValue);
                foreach (int i in patch)
                {
                    map.Top[i] = Math.Max(map.Top[i], shut);
                    map.Open[i] = false;
                    float cx = map.X0 + i % w * cell, cz = map.Z0 + i / w * cell;
                    var a = new Vector3(cx, wellTop, cz);
                    var b = new Vector3(cx + cell, wellTop, cz);
                    var c = new Vector3(cx + cell, wellTop, cz + cell);
                    var e = new Vector3(cx, wellTop, cz + cell);
                    fill.Add((a, b, c));
                    fill.Add((a, c, e));
                    closed++;
                }
                Console.WriteLine(FormattableString.Invariant(
                    $"Holiday snow sky map: room {map.RoomId} light well at ({(bx0 + bx1) / 2:0.0}, {(bz0 + bz1) / 2:0.0}), {patch.Count * cell * cell:0.0} sq, ceiling {ceiling:0.0}, walls to {wellTop:0.0} over a {narrow:0.0} hole: roofed"));
            }
            return closed;
        }

        // the current room's ceiling cells FillCeilings closed, as triangles (two a cell): cover for the ground snow
        internal static readonly List<(Vector3 A, Vector3 B, Vector3 C)> CeilingFill = new();

        static void BuildRoofs(Scene scene)
        {
            if (scene.Room == null || scene.Room.GetModels().Count == 0)
            {
                return;
            }
            _drawn.AddRange(DrawnTris(scene.Room.GetModels()[0].Model, HdGlass(scene), _drawnFacing, _drawnSky, _drawnWalls));
            AddRoofs();
        }

        // _drawn into _roofs, by 2x2 column
        static void AddRoofs()
        {
            foreach ((Vector3 a, Vector3 b, Vector3 c) in _drawn)
            {
                Vector3 min = Vector3.ComponentMin(a, Vector3.ComponentMin(b, c));
                Vector3 max = Vector3.ComponentMax(a, Vector3.ComponentMax(b, c));
                for (int cx = (int)MathF.Floor(min.X / CellXZ); cx <= (int)MathF.Floor(max.X / CellXZ); cx++)
                {
                    for (int cz = (int)MathF.Floor(min.Z / CellXZ); cz <= (int)MathF.Floor(max.Z / CellXZ); cz++)
                    {
                        if (!_roofs.TryGetValue((cx, cz), out var list))
                        {
                            _roofs[(cx, cz)] = list = new List<(Vector3, Vector3, Vector3)>();
                        }
                        list.Add((a, b, c));
                    }
                }
            }
        }

        // the room's drawn triangles that can roof something (no walls, slivers or sky), with its glass; any thread. With
        // facing, which way each is seen: 1 from above, -1 only from below (a ceiling: the material culls the other face;
        // the display list's triangles wind counter-clockwise to the front), 0 from both (glass, open to the sky above it).
        // A double-sided surface goes by its winding: Data Shrine's tube and room ceilings are double-sided but wound to
        // face down into the room, and counting them open let snow fall inside (owner 2026-11-21). With sky, the corners of
        // every node on (its sky nodes too) with a triangle wider than SkyTriangle on some axis: the room's sky shapes
        // (DrawsSky). With walls, the box of every drawn upright triangle (no sky): the light wells' sides (CloseWells)
        internal static List<(Vector3 A, Vector3 B, Vector3 C)> DrawnTris(Model model, List<(Vector3 A, Vector3 B, Vector3 C)> glass,
            List<sbyte>? facing = null, List<Vector3>? sky = null, List<(Vector3 Lo, Vector3 Hi)>? walls = null)
        {
            var drawn = new List<(Vector3 A, Vector3 B, Vector3 C)>();
            // room space times the model's scale (what AnimateNodes puts in node.Animation, room nodes untransformed). Not
            // node.Animation itself: that is only set when the room draws, and an imported arena hides its stand-in room
            // behind the HD mesh, so it stayed unscaled (Main Quarry's roof map came out 2x2 cells, owner 2026-11-20)
            Matrix4 toWorld = Matrix4.CreateScale(model.Scale);
            // (seeThrough: a room mesh in a translucent material, Incubation Vault's _mpu_s02TopGlass; its facing is 2 or -2,
            // read by FillCeilings: only a gap that drawn glass frames is a pane)
            void Add(Vector3 a, Vector3 b, Vector3 c, CullingMode cull, bool isGlass = false, bool seeThrough = false)
            {
                Vector3 min = Vector3.ComponentMin(a, Vector3.ComponentMin(b, c));
                Vector3 max = Vector3.ComponentMax(a, Vector3.ComponentMax(b, c));
                Vector3 n = Vector3.Cross(b - a, c - a);
                if (n.LengthSquared < 1e-8f || max.X - min.X > SkyTriangle || max.Z - min.Z > SkyTriangle)
                {
                    return; // a sliver or the sky
                }
                if (MathF.Abs(n.Normalized().Y) < 0.2f)
                {
                    if (!isGlass && max.Y - min.Y <= SkyTriangle) walls?.Add((min, max)); // a wall
                    return;
                }
                drawn.Add((a, b, c));
                // the front face is seen when the back is culled (Back), the back when the front is (Front)
                facing?.Add(isGlass ? (sbyte)0
                    : (sbyte)(((n.Y > 0) == (cull != CullingMode.Front) ? 1 : -1) * (seeThrough ? 2 : 1)));
            }
            foreach (Node node in model.Nodes)
            {
                bool isDrawn = Drawn(model, node);
                if (!isDrawn && (sky == null || node.MeshCount == 0 || !node.Enabled || !model.NodeParentsEnabled(node)))
                {
                    continue;
                }
                Vector3 lo = new Vector3(float.MaxValue), hi = new Vector3(float.MinValue);
                bool skySized = false;
                int start = node.MeshId / 2;
                for (int k = 0; k < node.MeshCount; k++)
                {
                    Mesh mesh = model.Meshes[start + k];
                    if (!mesh.Visible)
                    {
                        continue;
                    }
                    CullingMode cull = model.Materials[mesh.MaterialId].Culling;
                    bool seeThrough = model.Materials[mesh.MaterialId].RenderMode == RenderMode.Translucent;
                    float[] v = DsDisplayList.Decode(model, mesh, isRoom: true);
                    int stride = DsDisplayList.Stride;
                    for (int o = 0; o + 3 * stride <= v.Length; o += 3 * stride)
                    {
                        Vector3 a = Vector3.TransformPosition(new Vector3(v[o], v[o + 1], v[o + 2]), toWorld);
                        Vector3 b = Vector3.TransformPosition(new Vector3(v[o + stride], v[o + stride + 1], v[o + stride + 2]), toWorld);
                        Vector3 c = Vector3.TransformPosition(new Vector3(v[o + 2 * stride], v[o + 2 * stride + 1], v[o + 2 * stride + 2]),
                            toWorld);
                        if (sky != null)
                        {
                            Vector3 min = Vector3.ComponentMin(a, Vector3.ComponentMin(b, c));
                            Vector3 max = Vector3.ComponentMax(a, Vector3.ComponentMax(b, c));
                            Vector3 size = max - min;
                            skySized |= MathF.Max(size.X, MathF.Max(size.Y, size.Z)) > SkyTriangle;
                            lo = Vector3.ComponentMin(lo, min);
                            hi = Vector3.ComponentMax(hi, max);
                        }
                        if (isDrawn)
                        {
                            Add(a, b, c, cull, seeThrough: seeThrough);
                        }
                    }
                }
                if (skySized)
                {
                    sky!.Add(lo);
                    sky.Add(hi);
                }
            }
            // an imported arena's glass: its stand-in leaves blended surfaces out, so the booth's glass roof let the snow
            // fall through it (owner 2026-11-20 point 5); the HD mesh's own glass instead
            foreach ((Vector3 a, Vector3 b, Vector3 c) in glass)
            {
                Add(a, b, c, CullingMode.Neither, isGlass: true);
            }
            return drawn;
        }

        // a room node the game draws: on in the room's layer (FilterNodes) with its parents. An MPH room's single-player
        // door blockers and frames are switched off in multiplayer but still hold triangles, and they roofed the holo
        // doorways once the builders scaled every node (owner 2026-11-20 point 6: no snow through the holo doors)
        internal static bool Drawn(Model model, Node node)
        {
            return node.MeshCount > 0 && node.Enabled && model.NodeParentsEnabled(node)
                && !node.Name.Contains("sky", StringComparison.OrdinalIgnoreCase);
        }

        static string? _glassRoom;
        static List<(Vector3 A, Vector3 B, Vector3 C)> _glass = new();

        // an imported arena's blended (glass) triangles in world units, from its HD mesh (ArenaHdWriter: pass 1); none for
        // an MPH room. Read once per room, shared by the roofs and the ground snow
        internal static List<(Vector3 A, Vector3 B, Vector3 C)> HdGlass(Scene scene)
        {
            string? name = scene.Room?.Meta?.Name;
            if (name == _glassRoom)
            {
                return _glass;
            }
            _glassRoom = name;
            _glass = ReadGlass(name);
            return _glass;
        }

        // the same, read fresh (any thread)
        internal static List<(Vector3 A, Vector3 B, Vector3 C)> ReadGlass(string? name)
        {
            var glass = new List<(Vector3 A, Vector3 B, Vector3 C)>();
            try
            {
                if (name == null || !EchoesArena.IsEchoesRoom(name) || EchoesArena.HdDir(name) is not string dir
                    || !System.IO.File.Exists(System.IO.Path.Combine(dir, "arena.bin")))
                {
                    return glass;
                }
                using var r = new System.IO.BinaryReader(System.IO.File.OpenRead(System.IO.Path.Combine(dir, "arena.bin")));
                if (System.Text.Encoding.ASCII.GetString(r.ReadBytes(8)) != "MPHARN1\0")
                {
                    return glass;
                }
                int floats = r.ReadInt32(), count = r.ReadInt32(), batches = r.ReadInt32();
                var runs = new List<(int Start, int Count)>();
                for (int i = 0; i < batches; i++)
                {
                    int mat = r.ReadInt32(), start = r.ReadInt32(), n = r.ReadInt32(), pass = r.ReadInt32();
                    if (pass == 1) runs.Add((start, n));
                }
                var v = new float[(long)count * floats];
                byte[] bytes = r.ReadBytes(v.Length * 4);
                Buffer.BlockCopy(bytes, 0, v, 0, bytes.Length);
                Vector3 P(int i) => new Vector3(v[i * floats], v[i * floats + 1], v[i * floats + 2]);
                foreach ((int start, int n) in runs)
                {
                    for (int i = start; i + 2 < start + n && i + 2 < count; i += 3)
                    {
                        glass.Add((P(i), P(i + 1), P(i + 2)));
                    }
                }
                Console.WriteLine($"Holiday snow: {name} glass, {glass.Count} triangles from its HD mesh");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Holiday snow: {name} glass unread ({ex.Message})");
            }
            return glass;
        }


        static readonly Dictionary<string, bool> _hdSky = new();

        // whether an imported arena's HD mesh draws a sky (any ArenaHdWriter.SkyPass batch; only the batch table is read),
        // once per arena (any thread). An unreadable mesh counts as drawing one, so the sky map alone decides as before
        internal static bool HdDrawsSky(string name)
        {
            string? path = EchoesArena.HdDir(name) is string dir ? System.IO.Path.Combine(dir, "arena.bin") : null;
            string key = path == null || !System.IO.File.Exists(path) ? name
                : $"{path}|{System.IO.File.GetLastWriteTimeUtc(path).Ticks}";   // a re-import is read again
            lock (_hdSky)
            {
                if (_hdSky.TryGetValue(key, out bool known))
                {
                    return known;
                }
            }
            bool draws = true;
            try
            {
                if (path != null && System.IO.File.Exists(path))
                {
                    using var r = new System.IO.BinaryReader(System.IO.File.OpenRead(path));
                    if (System.Text.Encoding.ASCII.GetString(r.ReadBytes(8)) == "MPHARN1\0")
                    {
                        r.ReadInt32();
                        r.ReadInt32();
                        int batches = r.ReadInt32();
                        draws = false;
                        for (int i = 0; i < batches && !draws; i++)
                        {
                            r.ReadInt32();
                            r.ReadInt32();
                            int n = r.ReadInt32(), pass = r.ReadInt32();
                            draws = pass == ArenaHdWriter.SkyPass && n > 0;
                        }
                        Console.WriteLine($"Holiday snow: {name} {(draws ? "draws a sky" : "draws no sky, indoors")} (its HD mesh)");
                    }
                }
            }
            catch (Exception ex)
            {
                draws = true;
                Console.WriteLine($"Holiday snow: {name} sky unread ({ex.Message})");
            }
            lock (_hdSky)
            {
                _hdSky[key] = draws;
            }
            return draws;
        }

        // a drawn roof anywhere above p (the falling snow's old test; unused since the breath went by the whole map)
        static bool RoofAbove(Vector3 p)
        {
            if (_roofs.TryGetValue(((int)MathF.Floor(p.X / CellXZ), (int)MathF.Floor(p.Z / CellXZ)), out var roofs))
            {
                foreach (var (a, b, c) in roofs)
                {
                    if (HitsUp(p, a, b, c))
                    {
                        return true;
                    }
                }
            }
            return false;
        }

        // a ray straight up from p meets triangle abc (either side) within SkyRay
        static bool HitsUp(Vector3 p, Vector3 a, Vector3 b, Vector3 c)
        {
            // barycentric test in XZ, then the height there
            float d = (b.Z - c.Z) * (a.X - c.X) + (c.X - b.X) * (a.Z - c.Z);
            if (MathF.Abs(d) < 1e-6f)
            {
                return false;
            }
            float u = ((b.Z - c.Z) * (p.X - c.X) + (c.X - b.X) * (p.Z - c.Z)) / d;
            float w = ((c.Z - a.Z) * (p.X - c.X) + (a.X - c.X) * (p.Z - c.Z)) / d;
            if (u < 0 || w < 0 || u + w > 1)
            {
                return false;
            }
            float y = u * a.Y + w * b.Y + (1 - u - w) * c.Y;
            return y > p.Y && y < p.Y + SkyRay;
        }
    }
}
