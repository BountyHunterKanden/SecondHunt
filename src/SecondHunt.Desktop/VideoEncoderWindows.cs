using System.Runtime.InteropServices;
using MphRecomp.App;
using MphRecomp.App.Platform;

namespace SecondHunt.Desktop;

// R7 VIDEO EXPORT on Windows (MphRecomp.App VideoEncoder.cs, MatchReplay.Export.cs): an MP4 made by Media Foundation's
// sink writer, the system's own H.264 + AAC encoders (no codec library shipped). Pictures go in as NV12 (from the
// shared I420), sound as PCM16 stereo; the sink writer encodes and muxes. A GPU encoder is tried first (fast), the
// software one if that won't take the format. Raw COM through the vtables (the interfaces are long; only a few slots
// are used). Saved in <data>/Videos (DesktopPaths.Root), or a dev run's own path. Windows only (left out on Linux:
// SecondHunt.Desktop.csproj), set in DesktopPlatform.Install.
internal sealed unsafe class VideoEncoderWindows : IVideoEncoder
{
    public static string Folder => Path.Combine(DesktopPaths.Root, "Videos");

    readonly VideoExportSpec _spec;
    readonly string _path;
    IntPtr _writer;
    int _videoStream, _audioStream;
    long _videoFrames, _audioFrames;
    bool _finished;
    readonly byte[] _nv12;

    public static IVideoEncoder Create(VideoExportSpec spec)
    {
        string path = spec.OutputPath ?? Path.Combine(Folder, spec.FileName);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Startup();
        try
        {
            return new VideoEncoderWindows(spec, path, hardware: true);
        }
        catch (Exception ex)
        {
            Log.Warn("MPHReplay", "video export: the GPU encoder wouldn't start (" + ex.Message + "); using the software one");
            TryDelete(path);
            return new VideoEncoderWindows(spec, path, hardware: false);
        }
    }

    static bool s_started;
    static readonly object s_startLock = new();

    static void Startup()
    {
        CoInitializeEx(IntPtr.Zero, 0 /* COINIT_MULTITHREADED */); // (S_FALSE or a different mode: fine, COM is up)
        lock (s_startLock)
        {
            if (s_started) return;
            Check(MFStartup(0x00020070 /* MF_VERSION */, 0), "MFStartup");
            s_started = true;
        }
    }

    VideoEncoderWindows(VideoExportSpec spec, string path, bool hardware)
    {
        _spec = spec;
        _path = path;
        _nv12 = new byte[spec.Width * spec.Height * 3 / 2];
        IntPtr attrs = IntPtr.Zero, videoOut = IntPtr.Zero, videoIn = IntPtr.Zero, audioOut = IntPtr.Zero, audioIn = IntPtr.Zero;
        try
        {
            Check(MFCreateAttributes(out attrs, 2), "MFCreateAttributes");
            SetU32(attrs, MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS, hardware ? 1u : 0u);
            Check(MFCreateSinkWriterFromURL(path, IntPtr.Zero, attrs, out _writer), "MFCreateSinkWriterFromURL");

            ulong size = ((ulong)(uint)spec.Width << 32) | (uint)spec.Height;
            ulong rate = ((ulong)(uint)spec.Fps << 32) | 1;
            videoOut = NewType();
            SetGuid(videoOut, MF_MT_MAJOR_TYPE, MFMediaType_Video);
            SetGuid(videoOut, MF_MT_SUBTYPE, MFVideoFormat_H264);
            SetU32(videoOut, MF_MT_AVG_BITRATE, (uint)spec.VideoBitrate);
            SetU32(videoOut, MF_MT_INTERLACE_MODE, 2 /* progressive */);
            SetU32(videoOut, MF_MT_MPEG2_PROFILE, 100 /* eAVEncH264VProfile_High */);
            SetU64(videoOut, MF_MT_FRAME_SIZE, size);
            SetU64(videoOut, MF_MT_FRAME_RATE, rate);
            SetU64(videoOut, MF_MT_PIXEL_ASPECT_RATIO, (1UL << 32) | 1);
            _videoStream = AddStream(videoOut, "video");

            videoIn = NewType();
            SetGuid(videoIn, MF_MT_MAJOR_TYPE, MFMediaType_Video);
            SetGuid(videoIn, MF_MT_SUBTYPE, MFVideoFormat_NV12);
            SetU32(videoIn, MF_MT_INTERLACE_MODE, 2);
            SetU64(videoIn, MF_MT_FRAME_SIZE, size);
            SetU64(videoIn, MF_MT_FRAME_RATE, rate);
            SetU64(videoIn, MF_MT_PIXEL_ASPECT_RATIO, (1UL << 32) | 1);
            SetU32(videoIn, MF_MT_DEFAULT_STRIDE, (uint)spec.Width);
            Check(SetInput(_videoStream, videoIn), "SetInputMediaType video");

            audioOut = NewType();
            SetGuid(audioOut, MF_MT_MAJOR_TYPE, MFMediaType_Audio);
            SetGuid(audioOut, MF_MT_SUBTYPE, MFAudioFormat_AAC);
            SetU32(audioOut, MF_MT_AUDIO_BITS_PER_SAMPLE, 16);
            SetU32(audioOut, MF_MT_AUDIO_SAMPLES_PER_SECOND, (uint)spec.AudioRate);
            SetU32(audioOut, MF_MT_AUDIO_NUM_CHANNELS, 2);
            SetU32(audioOut, MF_MT_AUDIO_AVG_BYTES_PER_SECOND, 24000); // 192 kbps (the AAC encoder takes 12000/16000/20000/24000)
            _audioStream = AddStream(audioOut, "audio");

            audioIn = NewType();
            SetGuid(audioIn, MF_MT_MAJOR_TYPE, MFMediaType_Audio);
            SetGuid(audioIn, MF_MT_SUBTYPE, MFAudioFormat_PCM);
            SetU32(audioIn, MF_MT_AUDIO_BITS_PER_SAMPLE, 16);
            SetU32(audioIn, MF_MT_AUDIO_SAMPLES_PER_SECOND, (uint)spec.AudioRate);
            SetU32(audioIn, MF_MT_AUDIO_NUM_CHANNELS, 2);
            SetU32(audioIn, MF_MT_AUDIO_BLOCK_ALIGNMENT, 4);
            SetU32(audioIn, MF_MT_AUDIO_AVG_BYTES_PER_SECOND, (uint)spec.AudioRate * 4);
            SetU32(audioIn, MF_MT_ALL_SAMPLES_INDEPENDENT, 1);
            Check(SetInput(_audioStream, audioIn), "SetInputMediaType audio");

            Check(((delegate* unmanaged[Stdcall]<IntPtr, int>)VTable(_writer, 5))(_writer), "BeginWriting");
            Log.Info("MPHReplay", $"video export: Media Foundation sink writer {(hardware ? "(GPU encoder allowed)" : "(software encoder)")} -> {path}");
        }
        catch
        {
            Release(ref _writer);
            throw;
        }
        finally
        {
            Release(ref attrs);
            Release(ref videoOut);
            Release(ref videoIn);
            Release(ref audioOut);
            Release(ref audioIn);
        }
    }

    // IMFSinkWriter::AddStream (slot 3): the new stream's index
    int AddStream(IntPtr type, string what)
    {
        int index = 0;
        Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int*, int>)VTable(_writer, 3))(_writer, type, &index), "AddStream " + what);
        return index;
    }

    int SetInput(int stream, IntPtr type)
        => ((delegate* unmanaged[Stdcall]<IntPtr, int, IntPtr, IntPtr, int>)VTable(_writer, 4))(_writer, stream, type, IntPtr.Zero);

    public void WriteVideo(byte[] i420)
    {
        int w = _spec.Width, h = _spec.Height, cw = w / 2, ch = h / 2;
        // I420 -> NV12: the same Y, then U and V interleaved
        Buffer.BlockCopy(i420, 0, _nv12, 0, w * h);
        int u = w * h, v = u + cw * ch, dst = w * h;
        for (int i = 0; i < cw * ch; i++)
        {
            _nv12[dst + i * 2] = i420[u + i];
            _nv12[dst + i * 2 + 1] = i420[v + i];
        }
        long t0 = _videoFrames * 10_000_000L / _spec.Fps, t1 = (_videoFrames + 1) * 10_000_000L / _spec.Fps;
        WriteSample(_videoStream, _nv12, _nv12.Length, t0, t1 - t0);
        _videoFrames++;
    }

    public void WriteAudio(short[] pcm, int frames)
    {
        if (frames <= 0) return;
        int bytes = frames * 4;
        long t0 = _audioFrames * 10_000_000L / _spec.AudioRate, t1 = (_audioFrames + frames) * 10_000_000L / _spec.AudioRate;
        fixed (short* p = pcm) WriteSample(_audioStream, new ReadOnlySpan<byte>(p, bytes), t0, t1 - t0);
        _audioFrames += frames;
    }

    void WriteSample(int stream, byte[] data, int length, long time, long duration)
        => WriteSample(stream, new ReadOnlySpan<byte>(data, 0, length), time, duration);

    void WriteSample(int stream, ReadOnlySpan<byte> data, long time, long duration)
    {
        IntPtr buffer = IntPtr.Zero, sample = IntPtr.Zero;
        try
        {
            Check(MFCreateMemoryBuffer(data.Length, out buffer), "MFCreateMemoryBuffer");
            byte* dst;
            int max, cur;
            Check(((delegate* unmanaged[Stdcall]<IntPtr, byte**, int*, int*, int>)VTable(buffer, 3))(buffer, &dst, &max, &cur), "Lock");
            data.CopyTo(new Span<byte>(dst, data.Length));
            ((delegate* unmanaged[Stdcall]<IntPtr, int>)VTable(buffer, 4))(buffer);
            Check(((delegate* unmanaged[Stdcall]<IntPtr, int, int>)VTable(buffer, 6))(buffer, data.Length), "SetCurrentLength");
            Check(MFCreateSample(out sample), "MFCreateSample");
            Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)VTable(sample, 42))(sample, buffer), "AddBuffer");
            Check(((delegate* unmanaged[Stdcall]<IntPtr, long, int>)VTable(sample, 36))(sample, time), "SetSampleTime");
            Check(((delegate* unmanaged[Stdcall]<IntPtr, long, int>)VTable(sample, 38))(sample, duration), "SetSampleDuration");
            Check(((delegate* unmanaged[Stdcall]<IntPtr, int, IntPtr, int>)VTable(_writer, 6))(_writer, stream, sample), "WriteSample");
        }
        finally
        {
            Release(ref sample);
            Release(ref buffer);
        }
    }

    public string Finish()
    {
        Check(((delegate* unmanaged[Stdcall]<IntPtr, int>)VTable(_writer, 11))(_writer), "Finalize");
        _finished = true;
        Release(ref _writer);
        return _path;
    }

    public void Dispose()
    {
        Release(ref _writer);
        if (!_finished) TryDelete(_path); // cancelled or failed: no half-made file left
    }

    static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path)) File.Delete(path);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    // ---- COM plumbing

    static IntPtr VTable(IntPtr obj, int slot) => (*(IntPtr**)obj)[slot];

    static void Release(ref IntPtr obj)
    {
        if (obj == IntPtr.Zero) return;
        ((delegate* unmanaged[Stdcall]<IntPtr, uint>)VTable(obj, 2))(obj);
        obj = IntPtr.Zero;
    }

    static IntPtr NewType()
    {
        Check(MFCreateMediaType(out IntPtr t), "MFCreateMediaType");
        return t;
    }

    // IMFAttributes: SetUINT32 21, SetUINT64 22, SetGUID 24
    static void SetU32(IntPtr attrs, Guid key, uint value)
        => Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint, int>)VTable(attrs, 21))(attrs, &key, value), "SetUINT32");

    static void SetU64(IntPtr attrs, Guid key, ulong value)
        => Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, ulong, int>)VTable(attrs, 22))(attrs, &key, value), "SetUINT64");

    static void SetGuid(IntPtr attrs, Guid key, Guid value)
        => Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, Guid*, int>)VTable(attrs, 24))(attrs, &key, &value), "SetGUID");

    static void Check(int hr, string what)
    {
        if (hr < 0) throw new IOException($"{what} failed (0x{hr:X8})");
    }

    static Guid Fourcc(uint code) => new(code, 0x0000, 0x0010, 0x80, 0x00, 0x00, 0xAA, 0x00, 0x38, 0x9B, 0x71);

    static readonly Guid MF_MT_MAJOR_TYPE = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    static readonly Guid MF_MT_SUBTYPE = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    static readonly Guid MFMediaType_Video = new("73646976-0000-0010-8000-00AA00389B71");
    static readonly Guid MFMediaType_Audio = new("73647561-0000-0010-8000-00AA00389B71");
    static readonly Guid MFVideoFormat_H264 = Fourcc(0x34363248); // 'H264'
    static readonly Guid MFVideoFormat_NV12 = Fourcc(0x3231564E); // 'NV12'
    static readonly Guid MFAudioFormat_AAC = Fourcc(0x1610);
    static readonly Guid MFAudioFormat_PCM = Fourcc(0x0001);
    static readonly Guid MF_MT_AVG_BITRATE = new("20332624-fb0d-4d9e-bd0d-cbf6786c102e");
    static readonly Guid MF_MT_INTERLACE_MODE = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
    static readonly Guid MF_MT_FRAME_SIZE = new("1652c33d-d6b2-4012-b834-72030849a37d");
    static readonly Guid MF_MT_FRAME_RATE = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
    static readonly Guid MF_MT_PIXEL_ASPECT_RATIO = new("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
    static readonly Guid MF_MT_DEFAULT_STRIDE = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
    static readonly Guid MF_MT_MPEG2_PROFILE = new("ad76a80b-2d5c-4e0b-b375-64e520137036");
    static readonly Guid MF_MT_AUDIO_NUM_CHANNELS = new("37e48bf5-645e-4c5b-89de-ada9e29b696a");
    static readonly Guid MF_MT_AUDIO_SAMPLES_PER_SECOND = new("5faeeae7-0290-4c31-9e8a-c534f68d9dba");
    static readonly Guid MF_MT_AUDIO_BITS_PER_SAMPLE = new("f2deb57f-40fa-4764-aa33-ed4f2d1ff669");
    static readonly Guid MF_MT_AUDIO_AVG_BYTES_PER_SECOND = new("1aab75c8-cfef-451c-ab95-ac034b8e1731");
    static readonly Guid MF_MT_AUDIO_BLOCK_ALIGNMENT = new("322de230-9eeb-43bd-ab7a-ff412251541d");
    static readonly Guid MF_MT_ALL_SAMPLES_INDEPENDENT = new("c9173739-5e56-461c-b713-46fb995cb95f");
    static readonly Guid MF_READWRITE_ENABLE_HARDWARE_TRANSFORMS = new("a634a91c-822b-41b9-a494-4de4643612b0");

    [DllImport("ole32.dll")] static extern int CoInitializeEx(IntPtr reserved, int coInit);
    [DllImport("mfplat.dll")] static extern int MFStartup(int version, int flags);
    [DllImport("mfplat.dll")] static extern int MFCreateAttributes(out IntPtr attributes, int initialSize);
    [DllImport("mfplat.dll")] static extern int MFCreateMediaType(out IntPtr type);
    [DllImport("mfplat.dll")] static extern int MFCreateSample(out IntPtr sample);
    [DllImport("mfplat.dll")] static extern int MFCreateMemoryBuffer(int maxLength, out IntPtr buffer);
    [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)]
    static extern int MFCreateSinkWriterFromURL(string url, IntPtr byteStream, IntPtr attributes, out IntPtr sinkWriter);
}
