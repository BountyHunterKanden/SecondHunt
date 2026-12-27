using System;
using System.Collections.Generic;
using System.Linq;

namespace MphRecomp.PrimeMusic
{
    // The songs a player can pick for matches and the menus (docs/PRIME_MUSIC.md): every Prime song imported from the
    // user's own discs (TrackCatalog), less the ones hidden in RECOMP SETTINGS. A choice is "" (the game's own music),
    // "shuffle" (another shown song each time) or a song's id ("tracks:MP1PhendranaDrifts"); a song no longer imported
    // reads as "".
    public static class MusicLibrary
    {
        public const string Shuffle = "shuffle";
        // the picker's ALL tab's shuffle (owner 2026-12-10: "shuffle under all should shuffle all"): every imported song,
        // ticked or not. (An older build reads it as an unknown song: the game's own music.)
        public const string ShuffleAll = "shuffle-all";
        public static bool IsShuffle(string? choice) => choice == Shuffle || choice == ShuffleAll;

        // the game names the lists show
        public static string GameName(string game) => game switch
        {
            "mp1" => "PRIME",
            "mp2" => "ECHOES",
            "mp3" => "CORRUPTION",
            "mph" => "HUNTERS",
            _ => game.ToUpperInvariant(),
        };

        // the Prime songs are in the next release (owner 2026-10-29: "gate everything except music"), sorted and named by
        // MusicCatalog
        public static bool On => true;

        // every song the lists know: MPH's own (HuntersMusic), then the Prime recipes (TrackCatalog.All stays the recipes
        // alone: the import pages list it)
        static readonly Lazy<IReadOnlyList<Track>> s_all = new(() => HuntersMusic.All.Concat(TrackCatalog.All).ToList());
        public static IReadOnlyList<Track> All
        {
            get
            {
                return s_all.Value;
            }
        }

        // every imported song, in the menus' order (game, area, MusicCatalog's list)
        public static List<Track> Imported(string? importRoot)
        {
            return importRoot == null || !On ? new List<Track>() : MusicCatalog.Sorted(All.Where(t => TrackCatalog.Usable(importRoot, t)));
        }

        // the imported songs the player keeps in the lists and shuffles
        public static List<Track> Shown(string? importRoot, ICollection<string>? hidden) =>
            Imported(importRoot).Where(t => !Off(hidden, t.Id)).ToList();

        // is a song unticked in one of SONG LIST's two lists (RecompSettings.HiddenSongs / MenuHiddenSongs)
        public static bool Off(ICollection<string>? hidden, string id)
        {
            return hidden != null && hidden.Contains(id);
        }

        // a song unticked or ticked in one of them. Never a repeat in it: a group switch used to add a song already hidden
        // again, and one Remove then left it hidden (owner 2026-10-29, "toggling the all ... breaks the rest of the
        // checkmarks"); a repeat saved by that build is cleared by the RemoveAll
        public static void SetOff(List<string> hidden, string id, bool off)
        {
            hidden.RemoveAll(x => x == id);
            if (off) hidden.Add(id);
        }

        // MATCH MUSIC / MENU MUSIC's picker tabs (RecompMenus.AllTab; owner 2026-12-10: "tabs you could switch between when
        // you clicked that row ... the all tab shows all songs for you to pick from, regardless of your playlist"):
        // false = PLAYLIST, true = ALL; PLAYLIST each time the picker opens. The rows, shuffle and SONG LIST don't change.
        public static bool MatchAll { get; set; }
        public static bool MenuAll { get; set; }

        // the songs the picker lists: the playlist's, or on ALL every imported one
        public static List<Track> Selectable(string? importRoot, ICollection<string>? hidden, bool all) =>
            all ? Imported(importRoot) : Shown(importRoot, hidden);

        // a song's name in the menus, in their lower case (their small capitals): "chozo ruins theme", "thardus fight"
        // (a song made from another disc's own mix says so: "bryyo (europe mix)", TrackCatalog.Label)
        public static string ShortTitle(Track t) =>
            TrackCatalog.Label(MatchMusic.ImportRoot, t) is string mix ? $"{MusicCatalog.Of(t).Label} ({mix.ToLowerInvariant()})" : MusicCatalog.Of(t).Label;

        // a lettered or numbered song's last letter ("chozo ruins, outside b" -> "b", "chykka fight 2" -> "2"), else ""
        public static string Letter(Track t)
        {
            string title = ShortTitle(t);
            int at = title.LastIndexOf(' ');
            return at > 0 && at == title.Length - 2 ? title[^1..] : "";
        }

        // the pickers' name
        public static string PickerTitle(Track t) => ShortTitle(t);

        public static Track? Find(string id) =>
            id.StartsWith(TrackCatalog.Kind + ":", StringComparison.Ordinal) ? TrackCatalog.Find(id[(TrackCatalog.Kind.Length + 1)..])
            : id.StartsWith(HuntersMusic.Kind + ":", StringComparison.Ordinal) ? HuntersMusic.Find(id[(HuntersMusic.Kind.Length + 1)..]) : null;

        // the song a choice plays, or null for the game's own music; a shuffle avoids the last song when it can
        public static Track? Resolve(string? choice, string? importRoot, ICollection<string>? hidden, string? last, Random rng)
        {
            if (String.IsNullOrEmpty(choice) || importRoot == null || !On) return null;
            if (IsShuffle(choice))
            {
                List<Track> shown = choice == ShuffleAll ? Imported(importRoot) : Shown(importRoot, hidden);
                if (shown.Count > 1) shown.RemoveAll(t => t.Id == last);
                return shown.Count == 0 ? null : shown[rng.Next(shown.Count)];
            }
            Track? t = Find(choice);
            return t != null && TrackCatalog.Usable(importRoot, t) ? t : null;
        }
    }

    // A match's music (docs/PRIME_MUSIC.md): MphRead's room-music hook (Music.IRoomMusicHost) in front of Echoes' arena
    // music, so the song the player picked plays in any arena, MPH's own or Echoes'. Outside matches, and with the
    // arena's own music chosen, the room goes on to Echoes' host or MPH's tables as before.
    public sealed class MatchMusic : MphRead.Music.IRoomMusicHost
    {
        // the player's choice for the next match ("" / "shuffle" / a song id), the hidden songs and the import root,
        // set by the app's audio set-up from RECOMP SETTINGS
        public static string Choice { get; set; } = "";
        public static ICollection<string>? Hidden { get; set; }
        public static string? ImportRoot { get; set; }

        static readonly Random s_rng = new();
        static string? s_last;   // the last shuffled song, so the next match plays another

        // The next match's song picked and its files read (up to ~10 MB) on the worker that builds the match during START's
        // lead-in, not on the match's first frame. The app hands it over with Choice; the match's first room music takes
        // it if it was picked from the same choice, playlist and last song, else the song is picked there as before.
        public sealed record Opened(string Choice, string? Root, string[] Hidden, string? Last, Track Song, IMusicStream? Stream)
        {
            internal bool Fits(string choice, string? root, ICollection<string>? hidden) =>
                choice == Choice && root == Root && Last == s_last && Hidden.SequenceEqual(hidden ?? Array.Empty<string>());
        }
        public static Opened? Ahead { get; set; }

        public static Opened? OpenAhead(string choice, ICollection<string>? hidden, string? root)
        {
            string? last = s_last;
            if (MusicLibrary.Resolve(choice, root, hidden, last, s_rng) is not Track song) return null;
            IMusicStream? stream = null;
            if (!song.Hunters)
            {
                try
                {
                    stream = TrackCatalog.Open(root!, song);
                }
                catch (Exception)
                {
                    // (Play opens it again and says why it won't)
                }
            }
            return new Opened(choice, root, (hidden ?? Array.Empty<string>()).ToArray(), last, song, stream);
        }

        readonly IMusicOutput _out;
        readonly MphRead.Music.IRoomMusicHost? _inner;
        readonly Action<string>? _log;
        int _room = -1;
        Track? _playing;

        MatchMusic(IMusicOutput output, MphRead.Music.IRoomMusicHost? inner, Action<string>? log)
        {
            _out = output;
            _inner = inner;
            _log = log;
        }

        // after ArenaMusic.Attach: wraps whatever room host is there
        public static void Attach(IMusicOutput output, Action<string>? log = null)
        {
            MphRead.Music.RoomHost = new MatchMusic(output, MphRead.Music.RoomHost is MatchMusic m ? m._inner : MphRead.Music.RoomHost, log);
        }

        public bool PlayRoom(int roomId, int track)
        {
            if (MphRead.GameState.Multiplayer)
            {
                // the mode's music changes (Capture, Defender: tracks 1 and 2) keep the song playing
                if (roomId == _room && _playing != null) return true;
                (Opened? ahead, Ahead) = (Ahead, null);
                if (ahead != null && !ahead.Fits(Choice, ImportRoot, Hidden)) ahead = null;
                Track? song = ahead?.Song ?? MusicLibrary.Resolve(Choice, ImportRoot, Hidden, s_last, s_rng)
                    ?? RoomSong(roomId);
                if (song != null && Play(song, ahead: ahead?.Stream))
                {
                    _room = roomId;
                    if (MusicLibrary.IsShuffle(Choice)) s_last = song.Id;
                    return true;
                }
            }
            if (_playing != null) Stop(0);
            return _inner?.PlayRoom(roomId, track) == true;
        }


        // with the arena's own music chosen: a room that brings its own song (EchoesArena.Def.Music, the Main Quarry's
        // Mines track) plays it when it's imported, else the room's host as before
        static Track? RoomSong(int roomId)
        {
            if (!String.IsNullOrEmpty(Choice) || ImportRoot == null || !MusicLibrary.On) return null;
            if (MphRecomp.Arenas.EchoesArena.All.FirstOrDefault(d => d.Id == roomId)?.Music is not string id) return null;
            Track? t = MusicLibrary.Find(id);
            return t != null && TrackCatalog.Usable(ImportRoot, t) ? t : null;
        }

        bool Play(Track song, float fade = 0, IMusicStream? ahead = null)
        {
            try
            {
                if (song.Hunters)
                {
                    // MPH's own: MphRead's music plays it (its PlaySeq stops the room host first, so _playing is set after)
                    if (_playing is { Hunters: false }) _out.Stop(0);
                    HuntersMusic.PlayInGame(song);
                    _playing = song;
                    _log?.Invoke($"match music: {song.Title} (HUNTERS, {song.Id})");
                    return true;
                }
                IMusicStream stream = ahead ?? TrackCatalog.Open(ImportRoot!, song);
                _out.Start(stream, song.Gain, fadeIn: 0.01f, delay: 0, oldFadeOut: fade, repeat: true);
                _playing = song;
                _log?.Invoke($"match music: {song.Title} ({MusicLibrary.GameName(song.Game)}, {song.Id})");
                return true;
            }
            catch (Exception ex)
            {
                _log?.Invoke($"match music: {song.Id} won't open ({ex.Message}); the arena's own plays");
                return false;
            }
        }

        public void Stop(float fadeTime)
        {
            if (_playing != null)
            {
                if (!_playing.Hunters) _out.Stop(fadeTime);
                _playing = null;
                _room = -1;
            }
            _inner?.Stop(fadeTime);
        }

        // the last-minute tempo-up: a picked Prime song carries on as it is (an MPH one speeds up in MphRead's player, as vanilla)
        public void Tempo(ushort tempo, float time)
        {
            if (_playing == null) _inner?.Tempo(tempo, time);
        }
    }
}
