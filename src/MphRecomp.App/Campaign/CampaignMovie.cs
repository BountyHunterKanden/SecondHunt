using System;
using MphRead;
using MphRecomp.Config;
using MphRecomp.Media;

using OpenTK.Windowing.GraphicsLibraryFramework;

namespace MphRecomp.App;

// In-game cutscenes: planet landings and take-offs, boss intros and defeats, the octolith, Gorea, the endings. With
// Scene.HostPlaysMovies on, MphRead leaves each movie "playing" instead of skipping it; this plays it with MoviePlayer
// + MoviePresenter while the sim is held (the game is paused during movies anyway, and no stray input reaches it), then
// SkipMovie hands back to MphRead, which runs the movie's own after-fade and after-action (room load, the ship, the
// end of the game) -- a chained second movie arrives as a new HostMovieSerial.
// Pad: A / B / R2 skip, Y cycles the two-screen layout (side by side / top screen / stacked); the
// choice is kept in RecompSettings.CutsceneLayout and the ship's films (CampaignShip.cs) and the menus' movies
// (FrontendRenderer.DrawMovie) share it and take Y too (GitHub issue #25; owner 2026-12-26). A one-screen film ignores Y.
// --es movies off: skip them as before (quick testing).
internal sealed partial class CampaignRenderer
{
    MoviePlayer? _movie;
    MoviePresenter? _moviePresenter;
    int _movieSerial;
    // the scene _movieSerial counts in: every session (a landing, the cockpit view) is a new Scene whose HostMovieSerial
    // starts again at 0, so a second landing's movie #1 would otherwise look already shown and never play (black screen)
    Scene? _movieScene;
    bool _movieHolds;
    // the clock isn't running (paused, or the pause menu is open): the sound waits too
    bool _movieFrozen;
    bool _mPrevSkip = true, _mPrevY = true;
    MoviePresenter.Layout? _movieLayoutNow;
    MoviePresenter.Layout MovieLayout => _movieLayoutNow ??= MoviePresenter.LayoutOf(RecompSettings.Load(SettingsPath).CutsceneLayout);

    void SetMovieLayout(MoviePresenter.Layout layout)
    {
        _movieLayoutNow = layout;
        try
        {
            RecompSettings settings = RecompSettings.Load(SettingsPath);
            settings.CutsceneLayout = MoviePresenter.NameOf(layout);
            settings.Save(SettingsPath);
        }
        catch (Exception ex)
        {
            Log.Warn("MPHCampaign", "cutscene layout not saved: " + ex.Message);
        }
    }

    public static void ConfigureMovies(LaunchArgs args)
    {
        Scene.HostPlaysMovies = args.Get("movies") != "off";
    }

    // true while a movie is on screen and not yet finished: the step loop leaves the sim alone
    bool MovieHoldsSim => _movieHolds;
    bool MovieShowing => _movie != null;

    // once per rendered frame, after the sim steps (seconds = 0 while paused)
    void MovieUpdate(double seconds)
    {
        if (_movieHolds)
        {
            // the sim is held: don't bank the time (the step loop would fast-forward it at 4 steps a frame afterwards)
            _accum = 0;
        }
        if (_landing != null && _host == null && _movie != null)
        {
            MovieStep(seconds); // a first landing's film, its room still loading (CampaignRenderer.Landing.cs)
            return;
        }
        if (_host == null || _error != null)
        {
            StopMovie();
            _movieScene = null;
            return;
        }
        Scene scene = _host.Scene;
        if (scene != _movieScene)
        {
            _movieScene = scene;
            _movieSerial = 0;
            StopMovie();
        }
        if (scene.MoviePlaying && scene.HostMovieSerial != _movieSerial)
        {
            _movieSerial = scene.HostMovieSerial;
            bool ahead = _movie != null && _movieAhead == scene.HostMovie; // the landing's film, playing since LAND
            _movieAhead = Movie.None;
            if (!ahead) StopMovie();
            try
            {
                if (ahead)
                {
                    _movieHolds = true;
                    Log.Info("MPHCampaign", $"movie {scene.HostMovie}: at {_movie!.Position:0.00} s, its room loaded under it");
                }
                else
                {
                _movie = MoviePlayer.Open(scene.HostMovie);
                _movieHolds = true;
                _mPrevSkip = _mPrevY = true; // a button still held from gameplay doesn't skip it
                Log.Info("MPHCampaign", $"movie {scene.HostMovie}");
                }
            }
            catch (Exception ex)
            {
                Log.Warn("MPHCampaign", $"movie {scene.HostMovie} unavailable ({ex.Message}): skipped");
                scene.SkipMovie();
                return;
            }
        }
        if (_movie == null)
        {
            return;
        }
        MovieStep(seconds);
        if (_movieHolds && _movie.Finished)
        {
            if (_movie.Error != null)
            {
                Log.Warn("MPHCampaign", $"movie {scene.HostMovie}: {_movie.Error}");
            }
            Log.Info("MPHCampaign", $"movie {scene.HostMovie} {(_movie.Skipped ? "skipped" : "ended")} at frame "
                + $"{_movie.FrameIndex + 1}/{_movie.FrameCount}, {_movie.Position:0.00} of {_movie.Duration:0.00} s");
            // the sim runs again: MphRead fades out and runs the after-action; the last frame stays up meanwhile
            _movieHolds = false;
            scene.SkipMovie();
        }
        // (a landing's film handed over: the scene asks for it in its first step)
        if (!_movieHolds && !scene.MoviePlaying && (_movieAhead == Movie.None || _host.Frame > 2))
        {
            _movieAhead = Movie.None;
            StopMovie();
        }
    }

    // the film's own frame: its buttons (skip, the layout) and its clock
    void MovieStep(double seconds)
    {
        // paused / pause menu open (the renderer passes 0): no skip or layout input -- the menu's own A ("Resume")
        // mustn't skip the movie -- and a button still held when it closes needs a release first
        _movieFrozen = seconds <= 0 && _movie!.Started;
        if (_movieFrozen)
        {
            _mPrevSkip = _mPrevY = true;
        }
        else
        {
            PadState pad = Pad;
            // (a PC's Enter / Space / Backspace / a click, and Y: CampaignRenderer.PcKeys.cs)
            bool skip = pad[PadButton.A] || pad[PadButton.B] || pad[PadButton.R2] || pad.R2 >= 0.5f || KeyConfirm || KeyHeld(Keys.Backspace) || ClickHeld;
            bool y = pad[PadButton.Y] || KeyHeld(Keys.Y);
            if ((_movieHolds || _movieAhead != Movie.None) && skip && !_mPrevSkip)
            {
                _movie!.Skip();
            }
            if (y && !_mPrevY && _movie!.DualScreen) // (a one-screen film has no layout: Y does nothing)
            {
                SetMovieLayout(MoviePresenter.Next(MovieLayout));
            }
            _mPrevSkip = skip;
            _mPrevY = y;
        }
        _movie!.Update(seconds);
    }

    void MovieDraw()
    {
        _moviePresenter ??= new MoviePresenter();
        _moviePresenter.DualLayout = MovieLayout;
        _moviePresenter.Draw(_movie!, _width, _height, paused: _movieFrozen);
    }

    string MovieStatus() => _movie == null || !_movieHolds && _movieAhead == Movie.None ? ""
        : $"{(_movieAhead != Movie.None ? _movieAhead : _host?.Scene.HostMovie)}  A skip   Y layout ({MovieLayout})";

    void StopMovie()
    {
        _moviePresenter?.Stop();
        _movie?.Dispose();
        _movie = null;
        _movieHolds = false;
    }

    // the GL context was recreated: the presenter's textures/program are gone
    void ResetMovieGl()
    {
        _moviePresenter?.Stop();
        _moviePresenter = null;
    }
}
