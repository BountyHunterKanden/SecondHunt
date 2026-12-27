using System;
using System.Diagnostics;
using System.Threading.Tasks;
using MphRead;
using MphRecomp.Campaign;
using MphRecomp.Media;
using MphRecomp.Save;

namespace MphRecomp.App;

// A planet's first landing: LAND SHIP plays the landing film at once and the room loads on a worker under it, as a
// revisit's cockpit room does (PreloadCockpitView, CampaignShip.cs). Loaded first, the room held the planet select still
// for the whole load before its film began. The game is the same either way: MphRead starts this film itself, before
// anything in the room moves (Scene._playingLandingMovie), so the room the worker made does its first step when it's handed
// over, asks for the film, and CampaignMovie.cs gives it the one already playing.
// Nothing else runs MphRead meanwhile: the deep space view is gone, Render has no scene, the music waits (ShipInput).
internal sealed partial class CampaignRenderer
{
    // the room loading on the worker, and the size it was started for
    Task<CampaignHost>? _landing;
    int _landingWidth, _landingHeight;
    string _landingRoom = "";
    // the film playing before its scene asked for it (Movie.None: none)
    Movie _movieAhead = Movie.None;

    // false: the room first, then its film (no films, or no film file). A mod hears the load's events on the worker, in the
    // same order, as in a revisit's load; its own per-frame work waits meanwhile (OnDrawFrame's PollMods)
    bool LandUnderFilm(PlanetInfo planet)
    {
        if (!Scene.HostPlaysMovies || _shipStory == null) return false;
        Movie film = ShipNavigation.LandingMovie(_shipPlanet);
        MoviePlayer player;
        try
        {
            player = MoviePlayer.Open(film);
        }
        catch (Exception ex)
        {
            Log.Warn("MPHCampaign", $"movie {film} unavailable: {ex.Message}");
            return false;
        }
        CloseShip(); // (as LaunchSession: the ship's screens and the deep space view are done)
        _paused = false;
        _statusCountdown = 0;
        GameState.BoardedDuringEscape = false;
        StopMovie();
        _movie = player;
        _movieAhead = film;
        _mPrevSkip = _mPrevY = true; // LAND's own press doesn't skip it
        StorySave save = CampaignSaves.Clone(_shipStory);
        Hunter hunter = _hunter;
        string? character = _character;
        int width = _landingWidth = _width, height = _landingHeight = _height, recolor = CampaignRecolor;
        string room = _landingRoom = planet.LandingRoom;
        _shipPage = ShipPage.Landing;
        Log.Info("MPHCampaign", $"land: movie {film}, {room} loads under it");
        _landing = Task.Run(() =>
        {
            var sw = Stopwatch.StartNew();
            CampaignHost host = CampaignHost.Start(room, save: save, hunter: hunter, collectDrawItems: true,
                viewWidth: width, viewHeight: height, character: character, recolor: recolor);
            long load = sw.ElapsedMilliseconds;
            // holiday mode's sky map and ground snow here too, as a match's worker makes them (CampaignRenderer.Prebuild.cs)
            MphRecomp.Holiday.HolidaySnow.Prepare(host.Scene);
            Log.Info("MPHCampaign", $"land: {room} loaded under its film in {load} ms (+{sw.ElapsedMilliseconds - load} ms holiday snow)");
            return host;
        });
        return true;
    }

    // ShipInput, once a frame while the film plays: the room is in, so the game takes over under the film
    void StepLanding()
    {
        if (_landing is not Task<CampaignHost> landing)
        {
            _shipPage = ShipPage.Closed;
            return;
        }
        if (!landing.IsCompleted) return;
        _landing = null;
        _shipPage = ShipPage.Closed;
        if (landing.IsCompletedSuccessfully)
        {
            CampaignHost host = landing.Result;
            if (_width != _landingWidth || _height != _landingHeight) host.Scene.Size = new OpenTK.Mathematics.Vector2i(_width, _height);
            _movieScene = host.Scene; // (MovieUpdate: this scene's film is the one on screen)
            _movieSerial = 0;
            _host = host;
            Log.Info("MPHCampaign", $"launched {_landingRoom} as {_hunter}");
            return;
        }
        Log.Warn("MPHCampaign", "land: the load under the film failed, loading here: " + landing.Exception);
        _movieAhead = Movie.None;
        StopMovie();
        LaunchSession(_landingRoom, CampaignSaves.Clone(_shipStory!));
    }

    // the screen closes with a room still loading, a first landing's or a revisit's (PreloadCockpitView): MphRead runs one
    // scene at a time, so the load ends first (a failed one doesn't throw here: Drop logs it)
    void WaitForWorkerRoom()
    {
        if (_landing != null) Task.WaitAny(_landing);
        if (_cockpitPreload != null) Task.WaitAny(_cockpitPreload);
    }

    // and its room goes, once the mods are off
    void DropLanding()
    {
        _movieAhead = Movie.None;
        Drop(_landing);
        Drop(_cockpitPreload);
        _landing = _cockpitPreload = null;
    }

    static void Drop(Task<CampaignHost>? load)
    {
        if (load == null) return;
        try
        {
            load.GetAwaiter().GetResult().Dispose();
        }
        catch (Exception ex)
        {
            Log.Warn("MPHCampaign", "land: the load dropped: " + ex.Message);
        }
    }
}
