using System.Threading.Tasks;

namespace MphRecomp.App.Platform;

// R7 VIDEO EXPORT (docs/REPLAY_MODE.md; owner 2026-12-03 "add video export for clips next"): a replay or clip played
// on a fixed clock and saved as an MP4 (H.264 + AAC) through the system's own encoders, never a shipped codec library:
// Media Foundation's sink writer on Windows (SecondHunt.Desktop VideoEncoderWindows.cs), MediaCodec + MediaMuxer on
// Android (MphRead.Android VideoEncoderAndroid.cs). Linux has no encoder here, so its replay bar has no EXPORT
// (AppPlatform.VideoEncoder stays null). The game side: CampaignRenderer's MatchReplay.Export.cs.

// what to make: the picture's size (even), its frame rate, the sound's rate (stereo), bit rates; FileName is what the
// player sees (SecondHunt_<time>.mp4), OutputPath a dev run's exact file (Tools -videoexporttest), else the platform's
// own videos folder
public sealed record VideoExportSpec(int Width, int Height, int Fps, int AudioRate, int VideoBitrate, int AudioBitrate,
    string FileName, string? OutputPath);

// one export, used from one worker thread: pictures and sound in order from time 0. Dispose without Finish = cancelled
// (the half-written file is deleted).
public interface IVideoEncoder : System.IDisposable
{
    // one picture as I420 (Y Width x Height, then U and V at half size each), rows top first; picture i shows at i / Fps
    void WriteVideo(byte[] i420);
    // interleaved stereo PCM16 at AudioRate, carrying on from the last
    void WriteAudio(short[] pcm, int frames);
    // closes the file: where it went (shown to the player); throws if it couldn't be made
    string Finish();
}

// glReadPixels' RGBA (rows bottom first) to I420 (rows top first), BT.709 limited range (what players assume for HD
// video), a 2x2 block's colour averaged for its chroma. Rows in parallel: 1080p is ~2M pixels a picture.
public static class Yuv420
{
    public static int Size(int w, int h) => w * h + 2 * (w / 2) * (h / 2);

    public static void FromRgbaBottomUp(byte[] rgba, int w, int h, byte[] i420)
    {
        int cw = w / 2, ch = h / 2;
        int uBase = w * h, vBase = uBase + cw * ch;
        Parallel.For(0, ch, cy =>
        {
            for (int half = 0; half < 2; half++)
            {
                int y = cy * 2 + half;
                int src = (h - 1 - y) * w * 4, dst = y * w;
                for (int x = 0; x < w; x++, src += 4)
                {
                    int r = rgba[src], g = rgba[src + 1], b = rgba[src + 2];
                    i420[dst + x] = (byte)(((47 * r + 157 * g + 16 * b + 128) >> 8) + 16);
                }
            }
            int top = (h - 1 - cy * 2) * w * 4, below = top - w * 4;
            int cDst = cy * cw;
            for (int cx = 0; cx < cw; cx++)
            {
                int a = top + cx * 8, c = below + cx * 8;
                int r = rgba[a] + rgba[a + 4] + rgba[c] + rgba[c + 4];
                int g = rgba[a + 1] + rgba[a + 5] + rgba[c + 1] + rgba[c + 5];
                int b = rgba[a + 2] + rgba[a + 6] + rgba[c + 2] + rgba[c + 6];
                // (sums of 4: the coefficients' >> 8 becomes >> 10)
                i420[uBase + cDst + cx] = (byte)System.Math.Clamp(((-26 * r - 87 * g + 112 * b + 512) >> 10) + 128, 16, 240);
                i420[vBase + cDst + cx] = (byte)System.Math.Clamp(((112 * r - 102 * g - 10 * b + 512) >> 10) + 128, 16, 240);
            }
        });
    }
}
