using System;
using MphRead;
using MphRead.Formats.Sound;
using SoundFlow.Enums;

namespace MphRecomp.Campaign
{
    // The music seam for a scene built or stepped where nothing may sound: the menus' arena backdrop, the HUD view, a
    // lobby's match prebuild. MphRead's Music.* still runs (Music.Init in the room's setup, the room's music start), and
    // this answers it: a load is ready at once, play and stop do nothing.
    //
    // Unsetting MusicPlayer.Host for this, as these builds did until 2026-12-12, isn't silence: with no host, MusicPlayer
    // takes MphRead's desktop path (its own MiniAudio device). On Android that path's loader first waits for
    // MusicPlayer.StopLoading to clear, a flag only that loader clears, while Music.Stop sets it whenever a song is
    // stopped mid-load under the real host. A campaign that had done that left it set, so the backdrop worker's
    // Music.Init waited in MusicPlayer.WaitForLoad for good: the menus black behind a quit from the campaign, music
    // still playing (public 0.6.2, owner 2026-12-12; reproduced on the Odin with the dev quittest)
    public sealed class SilentMusicHost : MusicPlayer.IHost
    {
        public static readonly SilentMusicHost Instance = new();

        SilentMusicHost() { }

        public void Load(SeqId seqId, ushort tracks, float volume, Action loaded)
        {
            Tracks = tracks;
            Volume = volume;
            loaded();
        }

        public void Play(float volume) => Volume = volume;
        public void Pause() { }
        public void Stop() { }
        public PlaybackState State => PlaybackState.Stopped;
        public float Volume { get; set; } = 1;
        public ushort Tracks { get; set; }
        public ushort Tempo { get; set; }
        public NCSFCommon.Track? GetTrack(int index) => null;
    }
}
