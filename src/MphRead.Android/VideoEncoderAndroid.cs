using System;
using System.Collections.Generic;
using System.IO;
using Android.Content;
using Android.Media;
using Android.Provider;
using Android.Runtime;
using MphRecomp.App.Platform;

namespace MphRecomp.App;

// R7 VIDEO EXPORT on Android (VideoEncoder.cs, MatchReplay.Export.cs): the system's own H.264 and AAC encoders
// (MediaCodec, buffer input) and MP4 writer (MediaMuxer), no codec library shipped. Pictures go in through the
// encoder's input Image (any YUV 4:2:0 layout it asks for: planes, row and pixel strides), sound as PCM16 stereo. The
// file is made in the app's cache, then put in the gallery's Movies/SecondHunt through MediaStore (Android 10+, no
// permission); Android 8-9: the app's own Movies/SecondHunt (Android/data/<app>/files/Movies), as screenshots do
// (AndroidScreenshots.cs). One worker thread uses it (the export's).
internal sealed unsafe class VideoEncoderAndroid : IVideoEncoder
{
    const string Folder = "SecondHunt";
    const int ColorFormatYuv420Flexible = 0x7F420888;
    const long TimeoutUs = 10_000;

    readonly Context _context;
    readonly VideoExportSpec _spec;
    readonly string _temp;
    MediaCodec? _video, _audio;
    MediaMuxer? _muxer;
    int _videoTrack = -1, _audioTrack = -1;
    bool _muxing, _finished;
    long _videoFrames, _audioFrames;
    readonly List<(bool Video, byte[] Data, long Pts, MediaCodecBufferFlags Flags)> _early = new();
    readonly MediaCodec.BufferInfo _info = new();
    byte[] _pcmBytes = Array.Empty<byte>();

    public static IVideoEncoder Create(Context context, VideoExportSpec spec) => new VideoEncoderAndroid(context, spec);

    VideoEncoderAndroid(Context context, VideoExportSpec spec)
    {
        _context = context;
        _spec = spec;
        _temp = Path.Combine(context.CacheDir!.AbsolutePath, "export_" + spec.FileName);
        try
        {
            File.Delete(_temp);
            MediaFormat vf = MediaFormat.CreateVideoFormat(MediaFormat.MimetypeVideoAvc, spec.Width, spec.Height);
            vf.SetInteger(MediaFormat.KeyColorFormat, ColorFormatYuv420Flexible);
            vf.SetInteger(MediaFormat.KeyBitRate, spec.VideoBitrate);
            vf.SetInteger(MediaFormat.KeyFrameRate, spec.Fps);
            vf.SetInteger(MediaFormat.KeyIFrameInterval, 1);
            _video = MediaCodec.CreateEncoderByType(MediaFormat.MimetypeVideoAvc);
            _video.Configure(vf, null, null, MediaCodecConfigFlags.Encode);
            MediaFormat af = MediaFormat.CreateAudioFormat(MediaFormat.MimetypeAudioAac, spec.AudioRate, 2);
            af.SetInteger(MediaFormat.KeyAacProfile, (int)MediaCodecProfileType.Aacobjectlc);
            af.SetInteger(MediaFormat.KeyBitRate, spec.AudioBitrate);
            af.SetInteger(MediaFormat.KeyMaxInputSize, 16384);
            _audio = MediaCodec.CreateEncoderByType(MediaFormat.MimetypeAudioAac);
            _audio.Configure(af, null, null, MediaCodecConfigFlags.Encode);
            _muxer = new MediaMuxer(_temp, MuxerOutputType.Mpeg4);
            _video.Start();
            _audio.Start();
            MphRecomp.App.Platform.Log.Info("MPHReplay", $"video export: MediaCodec {_video.Name} + {_audio.Name}, {spec.Width}x{spec.Height}");
        }
        catch
        {
            ReleaseAll();
            File.Delete(_temp);
            throw;
        }
    }

    public void WriteVideo(byte[] i420)
    {
        MediaCodec codec = _video!;
        int index;
        while ((index = codec.DequeueInputBuffer(TimeoutUs)) < 0) Drain(codec, video: true, eos: false);
        int w = _spec.Width, h = _spec.Height, cw = w / 2, ch = h / 2;
        using (Image image = codec.GetInputImage(index) ?? throw new IOException("the encoder gave no input picture"))
        {
            Image.Plane[] planes = image.GetPlanes()!;
            CopyPlane(planes[0], i420, 0, w, h);
            CopyPlane(planes[1], i420, w * h, cw, ch);
            CopyPlane(planes[2], i420, w * h + cw * ch, cw, ch);
        }
        long pts = _videoFrames * 1_000_000L / _spec.Fps;
        codec.QueueInputBuffer(index, 0, w * h * 3 / 2, pts, 0);
        _videoFrames++;
        Drain(codec, video: true, eos: false);
    }

    // one plane of the I420 picture into the encoder's, at its strides (NV12 / NV21 / planar alike)
    static void CopyPlane(Image.Plane plane, byte[] src, int offset, int w, int h)
    {
        Java.Nio.ByteBuffer buffer = plane.Buffer!;
        byte* dst = (byte*)JNIEnv.GetDirectBufferAddress(buffer.Handle);
        if (dst == null) throw new IOException("the encoder's picture isn't in direct memory");
        dst += buffer.Position();
        int row = plane.RowStride, px = plane.PixelStride;
        fixed (byte* s = src)
        {
            for (int y = 0; y < h; y++)
            {
                byte* d = dst + (long)y * row;
                byte* r = s + offset + y * w;
                if (px == 1)
                {
                    Buffer.MemoryCopy(r, d, w, w);
                }
                else
                {
                    for (int x = 0; x < w; x++) d[x * px] = r[x];
                }
            }
        }
    }

    public void WriteAudio(short[] pcm, int frames)
    {
        if (frames <= 0) return;
        MediaCodec codec = _audio!;
        int bytes = frames * 4;
        if (_pcmBytes.Length < bytes) _pcmBytes = new byte[bytes];
        Buffer.BlockCopy(pcm, 0, _pcmBytes, 0, bytes);
        int done = 0;
        while (done < bytes)
        {
            int index;
            while ((index = codec.DequeueInputBuffer(TimeoutUs)) < 0) Drain(codec, video: false, eos: false);
            Java.Nio.ByteBuffer input = codec.GetInputBuffer(index)!;
            input.Clear();
            int n = Math.Min(bytes - done, input.Capacity()) & ~3;
            input.Put(_pcmBytes, done, n);
            long pts = _audioFrames * 1_000_000L / _spec.AudioRate;
            codec.QueueInputBuffer(index, 0, n, pts, 0);
            _audioFrames += n / 4;
            done += n;
        }
        Drain(codec, video: false, eos: false);
    }

    // the encoder's output into the muxer (held until both tracks' formats are known: the muxer starts then)
    void Drain(MediaCodec codec, bool video, bool eos)
    {
        while (true)
        {
            int index = codec.DequeueOutputBuffer(_info, eos ? TimeoutUs : 0);
            if (index == (int)MediaCodecInfoState.TryAgainLater)
            {
                if (!eos) return;
                continue;
            }
            if (index == (int)MediaCodecInfoState.OutputFormatChanged)
            {
                int track = _muxer!.AddTrack(codec.OutputFormat);
                if (video) _videoTrack = track; else _audioTrack = track;
                if (_videoTrack >= 0 && _audioTrack >= 0 && !_muxing)
                {
                    _muxer.Start();
                    _muxing = true;
                    foreach (var e in _early)
                    {
                        var info = new MediaCodec.BufferInfo();
                        info.Set(0, e.Data.Length, e.Pts, e.Flags);
                        _muxer.WriteSampleData(e.Video ? _videoTrack : _audioTrack, Java.Nio.ByteBuffer.Wrap(e.Data)!, info);
                    }
                    _early.Clear();
                }
                continue;
            }
            if (index < 0) continue;
            Java.Nio.ByteBuffer output = codec.GetOutputBuffer(index)!;
            bool config = (_info.Flags & MediaCodecBufferFlags.CodecConfig) != 0;
            if (_info.Size > 0 && !config)
            {
                output.Position(_info.Offset);
                output.Limit(_info.Offset + _info.Size);
                if (_muxing)
                {
                    _muxer!.WriteSampleData(video ? _videoTrack : _audioTrack, output, _info);
                }
                else
                {
                    var data = new byte[_info.Size];
                    output.Get(data);
                    _early.Add((video, data, _info.PresentationTimeUs, _info.Flags));
                }
            }
            codec.ReleaseOutputBuffer(index, false);
            if ((_info.Flags & MediaCodecBufferFlags.EndOfStream) != 0) return;
        }
    }

    void EndStream(MediaCodec codec, bool video, long pts)
    {
        int index;
        while ((index = codec.DequeueInputBuffer(TimeoutUs)) < 0) Drain(codec, video, eos: false);
        codec.QueueInputBuffer(index, 0, 0, pts, MediaCodecBufferFlags.EndOfStream);
        Drain(codec, video, eos: true);
    }

    public string Finish()
    {
        EndStream(_video!, video: true, _videoFrames * 1_000_000L / _spec.Fps);
        EndStream(_audio!, video: false, _audioFrames * 1_000_000L / _spec.AudioRate);
        if (!_muxing) throw new IOException("the encoder made nothing");
        _muxer!.Stop();
        ReleaseAll();
        string where = Publish();
        _finished = true;
        File.Delete(_temp);
        return where;
    }

    // the made file where the player finds videos (or a dev run's own path): where it went
    string Publish()
    {
        if (_spec.OutputPath != null)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_spec.OutputPath)!);
            CopyOut(_spec.OutputPath);
            return _spec.OutputPath;
        }
        if (!OperatingSystem.IsAndroidVersionAtLeast(29))
        {
            string dir = Path.Combine(_context.GetExternalFilesDir(Android.OS.Environment.DirectoryMovies)?.AbsolutePath
                ?? _context.FilesDir!.AbsolutePath, Folder);
            Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, _spec.FileName);
            CopyOut(path);
            return path;
        }
        ContentResolver resolver = _context.ContentResolver!;
        var values = new ContentValues();
        values.Put(MediaStore.IMediaColumns.DisplayName, _spec.FileName);
        values.Put(MediaStore.IMediaColumns.MimeType, "video/mp4");
        values.Put(MediaStore.IMediaColumns.RelativePath, Android.OS.Environment.DirectoryMovies + "/" + Folder);
        values.Put(MediaStore.IMediaColumns.IsPending, 1);
        Android.Net.Uri uri = resolver.Insert(MediaStore.Video.Media.ExternalContentUri!, values)
            ?? throw new IOException("the gallery didn't take it");
        try
        {
            using (System.IO.Stream os = resolver.OpenOutputStream(uri) ?? throw new IOException("it can't be written"))
            using (FileStream fs = File.OpenRead(_temp))
            {
                fs.CopyTo(os);
            }
            var done = new ContentValues();
            done.Put(MediaStore.IMediaColumns.IsPending, 0);
            resolver.Update(uri, done, null, null);
        }
        catch
        {
            try { resolver.Delete(uri, null, null); } catch (Java.Lang.Exception) { }
            throw;
        }
        return Android.OS.Environment.DirectoryMovies + "/" + Folder + "/" + _spec.FileName;
    }

    // a new file with the folder's usual access (File.Copy kept the muxer's private 0600 mode: unreadable to the gallery and
    // to adb, Odin 12-03)
    void CopyOut(string path)
    {
        using FileStream src = File.OpenRead(_temp);
        using FileStream dst = new(path, FileMode.Create, FileAccess.Write);
        src.CopyTo(dst);
    }

    void ReleaseAll()
    {
        foreach (MediaCodec? c in new[] { _video, _audio })
        {
            if (c == null) continue;
            try { c.Stop(); } catch (Java.Lang.Exception) { }
            try { c.Release(); } catch (Java.Lang.Exception) { }
        }
        _video = _audio = null;
        if (_muxer != null)
        {
            try { _muxer.Release(); } catch (Java.Lang.Exception) { }
            _muxer = null;
        }
    }

    public void Dispose()
    {
        if (_finished) return;
        ReleaseAll(); // cancelled or failed: nothing kept
        try { File.Delete(_temp); } catch (IOException) { }
    }
}
