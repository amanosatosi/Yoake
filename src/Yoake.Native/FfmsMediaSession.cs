using Yoake.Core.Audio;
using Yoake.Core.Media;
using System.Runtime.InteropServices;

namespace Yoake.Native;

public sealed record MediaInfo(
    string Path,
    int Width,
    int Height,
    int FrameCount,
    double FramesPerSecond,
    double DurationSeconds,
    int SampleRate,
    int Channels,
    long AudioSamples);

public sealed record DecodedVideoFrame(int Width, int Height, int Stride, byte[] Pixels);

[Flags]
public enum MediaTracks { Video = 1, Audio = 2, Both = Video | Audio }

public sealed unsafe partial class FfmsMediaSession : IVideoProvider
{
    private const int VideoTrackType = 0;
    private const int AudioTrackType = 1;
    private const int IndexTrack = 1;
    private const int IndexErrorHandlingClearTrack = 1;
    private const int SeekNormal = 1;
    private const int DelayTimeZero = -2;
    private const int ResizerBicubic = 0x0004;
    private const int SampleFormatFloat = 3;
    private const int ErrorBufferSize = 2048;

    private static readonly object InitGate = new();
    private static bool _initialized;

    private readonly object _videoGate = new();
    private readonly object _audioGate = new();
    private nint _videoSource;
    private nint _audioSource;
    private bool? _syntheticNoise;
    private bool _disposed;
    private double[] _frameTimes = [];
    private int[] _keyframes=[];
    private sealed record EffectiveTiming(VideoTimecodeMap Map,MediaInfo Info);
    private EffectiveTiming? _externalTiming;
    public IReadOnlyList<double> FrameTimes=>Volatile.Read(ref _externalTiming)?.Map.FrameTimes??_frameTimes;
    public void SetExternalTimecodes(VideoTimecodeMap? map)
    {
        lock(_videoGate)
        {
            ThrowIfDisposed();
            if(map is not null&&(!HasVideo||map.FrameTimes.Count!=_providerInfo.FrameCount))throw new ArgumentException("Timecodes must be prepared for this video's frame count.");
            var duration=map is null?0:Math.Max(map.DurationSeconds,HasAudio&&_providerInfo.SampleRate>0?_providerInfo.AudioSamples/(double)_providerInfo.SampleRate:0);
            Volatile.Write(ref _externalTiming,map is null?null:new(map,_providerInfo with{DurationSeconds=duration}));
        }
    }
    private IReadOnlyList<int>? _externalKeyframes;
    public IReadOnlyList<int> Keyframes=>Volatile.Read(ref _externalKeyframes)??_keyframes;
    // Managed metadata override only. Decoder handles, clocks and native
    // indexing survive loading/closing an external keyframe list.
    public void SetExternalKeyframes(IReadOnlyList<int>? keyframes)
    {
        IReadOnlyList<int>? snapshot=null;
        if(keyframes is not null)
        {
            var previous=-1;
            foreach(var frame in keyframes)
            {if(frame<0||frame<=previous)throw new ArgumentException("Keyframes must be ordered, unique and non-negative.");previous=frame;}
            snapshot=Array.AsReadOnly(keyframes.Where(frame=>frame<Info.FrameCount).ToArray());
        }
        Volatile.Write(ref _externalKeyframes,snapshot);
    }

    private FfmsMediaSession(string path, nint videoSource, nint audioSource, MediaInfo info)
    {
        SourcePath = path;
        _videoSource = videoSource;
        _audioSource = audioSource;
        _providerInfo = info;
    }

    public string SourcePath { get; }
    public string DecoderName => _syntheticNoise is not null ? "Yoake synthetic audio" : "FFMS2 / FFmpeg";
    public bool IsDummy => false;
    public double DisplayAspectRatio { get; private set; }
    public MediaInfo SourceInfo => _providerInfo;
    private double _videoDurationSeconds;
    // A video command ends at video EOF even when an independent audio span
    // contributes a longer combined timeline duration. External VFR maps own
    // their video's endpoint without changing the audio sample domain.
    public double VideoDurationSeconds=>HasVideo?(Volatile.Read(ref _externalTiming)?.Map.DurationSeconds??_videoDurationSeconds):0;
    private MediaInfo _providerInfo;
    public MediaInfo Info=>Volatile.Read(ref _externalTiming)?.Info??_providerInfo;
    public bool HasVideo => _videoSource != 0;
    public bool HasAudio => !_disposed && (_audioSource != 0 || _syntheticNoise is not null);
    internal static FfmsMediaSession OpenSyntheticAudio(string path)
    {
        if(!SyntheticAudio.TryParse(path,out var noise))throw new ArgumentException("Unknown synthetic audio source.",nameof(path));
        return new FfmsMediaSession(path,0,0,new(path,0,0,0,0,SyntheticAudio.DurationSeconds,SyntheticAudio.SampleRate,1,SyntheticAudio.SampleCount)){_syntheticNoise=noise};
    }

    public IReadOnlyList<AudioTrackInfo> AudioTracks { get; private set; } = Array.Empty<AudioTrackInfo>();
    public int? AudioTrackIndex { get; private set; }

    public static FfmsMediaSession Open(string path, CancellationToken cancellationToken = default, MediaTracks tracks = MediaTracks.Both, int? audioTrackIndex = null, Action<string, double?>? progress = null)
    {
        if (tracks is not (MediaTracks.Video or MediaTracks.Audio or MediaTracks.Both)) throw new ArgumentOutOfRangeException(nameof(tracks));
        if (audioTrackIndex is < 0 || (audioTrackIndex is not null && !tracks.HasFlag(MediaTracks.Audio))) throw new ArgumentOutOfRangeException(nameof(audioTrackIndex));
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        path = System.IO.Path.GetFullPath(path);
        if (!File.Exists(path))
            throw new FileNotFoundException("Media file does not exist.", path);

        cancellationToken.ThrowIfCancellationRequested();
        EnsureInitialized();
        progress?.Invoke("Opening media", null);

        byte* errorBuffer = stackalloc byte[ErrorBufferSize];
        var error = CreateErrorInfo(errorBuffer);
        var indexer = Native.FFMS_CreateIndexer(path, &error);
        if (indexer == 0)
            throw CreateException("FFMS_CreateIndexer", errorBuffer);

        IReadOnlyList<AudioTrackInfo> audioTracks;
        try
        {
            var discovered = new List<AudioTrackInfo>();
            for (var i = 0; i < Native.FFMS_GetNumTracksI(indexer); i++)
                if (Native.FFMS_GetTrackTypeI(indexer, i) == AudioTrackType)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var channels = Native.Yoake_GetAudioTrackMetadata(indexer, (uint)i, out var language, out var title);
                    discovered.Add(new(i, Marshal.PtrToStringUTF8(Native.FFMS_GetCodecNameI(indexer, i)), channels > 0 ? channels : null,
                        Marshal.PtrToStringUTF8(language), Marshal.PtrToStringUTF8(title)));
                }
            audioTracks = discovered.AsReadOnly();
            if (audioTrackIndex is { } requested && !audioTracks.Any(track => track.Index == requested))
                throw new ArgumentException("The selected stream is not an audio track in this file.", nameof(audioTrackIndex));
            Native.FFMS_TrackTypeIndexSettings(indexer, VideoTrackType, IndexTrack, 0);
            Native.FFMS_TrackTypeIndexSettings(indexer, AudioTrackType, tracks.HasFlag(MediaTracks.Audio) && audioTrackIndex is null ? IndexTrack : 0, 0);
            if (audioTrackIndex is { } selected) Native.FFMS_TrackIndexSettings(indexer, selected, IndexTrack, 0);
        }
        catch { Native.FFMS_CancelIndexing(indexer); throw; }
        ResetError(ref error, errorBuffer);
        var cancellationHandle = GCHandle.Alloc(new IndexProgressState(cancellationToken, progress));
        nint index;
        try
        {
            Native.FFMS_SetProgressCallback(indexer, &IndexProgress, GCHandle.ToIntPtr(cancellationHandle));
            index = Native.FFMS_DoIndexing2(indexer, IndexErrorHandlingClearTrack, &error);
        }
        finally { cancellationHandle.Free(); }
        if (index == 0) { cancellationToken.ThrowIfCancellationRequested(); throw CreateException("FFMS_DoIndexing2", errorBuffer); }

        nint videoSource = 0;
        nint audioSource = 0;
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Invoke("Preparing media decoders", null);
            ResetError(ref error, errorBuffer);
            var videoTrack = Native.FFMS_GetFirstIndexedTrackOfType(index, VideoTrackType, &error);
            ResetError(ref error, errorBuffer);
            var audioTrack = audioTrackIndex ?? Native.FFMS_GetFirstIndexedTrackOfType(index, AudioTrackType, &error);

            if (videoTrack >= 0 && tracks.HasFlag(MediaTracks.Video))
            {
                ResetError(ref error, errorBuffer);
                videoSource = Native.FFMS_CreateVideoSource(path, videoTrack, index, 0, SeekNormal, &error);
                if (videoSource == 0)
                    throw CreateException("FFMS_CreateVideoSource", errorBuffer);
            }

            if (audioTrack >= 0 && tracks.HasFlag(MediaTracks.Audio))
            {
                ResetError(ref error, errorBuffer);
                var delayMode = videoTrack >= 0 ? videoTrack : DelayTimeZero;
                audioSource = Native.FFMS_CreateAudioSource(path, audioTrack, index, delayMode, &error);
                if (audioSource == 0)
                    throw CreateException("FFMS_CreateAudioSource", errorBuffer);
            }

            if (videoSource == 0 && audioSource == 0)
                throw new InvalidOperationException("FFMS2 found no indexed video or audio tracks in the selected file.");

            var width = 0;
            var height = 0;
            var frameCount = 0;
            var fps = 0d;
            var videoDuration = 0d;
            var sar = 1d;

            if (videoSource != 0)
            {
                var properties = (FfmsVideoPropertiesPrefix*)Native.FFMS_GetVideoProperties(videoSource);
                if (properties == null)
                    throw new InvalidOperationException("FFMS_GetVideoProperties returned null.");
                frameCount = properties->NumFrames;
                if (properties->SARNum > 0 && properties->SARDen > 0) sar = properties->SARNum / (double)properties->SARDen;
                fps = properties->FPSDenominator != 0
                    ? (double)properties->FPSNumerator / properties->FPSDenominator
                    : 0d;
                if (fps > 0)
                    videoDuration = frameCount / fps;

                ResetError(ref error, errorBuffer);
                var firstFramePointer = Native.FFMS_GetFrame(videoSource, 0, &error);
                if (firstFramePointer == 0)
                    throw CreateException("FFMS_GetFrame(0)", errorBuffer);
                var firstFrame = (FfmsFramePrefix*)firstFramePointer;
                width = firstFrame->EncodedWidth;
                height = firstFrame->EncodedHeight;
                if (width <= 0 || height <= 0)
                    throw new InvalidOperationException($"FFMS2 returned invalid frame dimensions {width}x{height}.");

                var bgra = Native.FFMS_GetPixFmt("bgra");
                if (bgra < 0)
                    throw new InvalidOperationException("FFMS2 could not resolve the BGRA output pixel format.");
                int* targetFormats = stackalloc int[2];
                targetFormats[0] = bgra;
                targetFormats[1] = -1;
                ResetError(ref error, errorBuffer);
                if (Native.FFMS_SetOutputFormatV2(videoSource, targetFormats, width, height, ResizerBicubic, &error) != 0)
                    throw CreateException("FFMS_SetOutputFormatV2(bgra)", errorBuffer);
            }

            var sampleRate = 0;
            var channels = 0;
            long audioSamples = 0;
            var audioDuration = 0d;

            if (audioSource != 0)
            {
                var options = Native.FFMS_CreateResampleOptions(audioSource);
                if (options == null)
                    throw new InvalidOperationException("FFMS_CreateResampleOptions returned null.");
                try
                {
                    options->SampleFormat = SampleFormatFloat;
                    ResetError(ref error, errorBuffer);
                    if (Native.FFMS_SetOutputFormatA(audioSource, options, &error) != 0)
                        throw CreateException("FFMS_SetOutputFormatA(float)", errorBuffer);
                }
                finally
                {
                    Native.FFMS_DestroyResampleOptions(options);
                }

                var audioProperties = (FfmsAudioProperties*)Native.FFMS_GetAudioProperties(audioSource);
                if (audioProperties == null)
                    throw new InvalidOperationException("FFMS_GetAudioProperties returned null.");
                sampleRate = audioProperties->SampleRate;
                channels = audioProperties->Channels;
                audioSamples = audioProperties->NumSamples;
                if (sampleRate > 0)
                    audioDuration = (double)audioSamples / sampleRate;
            }

            var duration = Math.Max(videoDuration, audioDuration);
            var info = new MediaInfo(path, width, height, frameCount, fps, duration, sampleRate, channels, audioSamples);
            var session = new FfmsMediaSession(path, videoSource, audioSource, info){_videoDurationSeconds=videoDuration,DisplayAspectRatio=height>0?width*sar/height:0};
            if (videoSource != 0)
            {
                var track = Native.FFMS_GetTrackFromVideo(videoSource);
                var timeBase = (FfmsTimeBase*)Native.FFMS_GetTimeBase(track);
                if (timeBase == null || timeBase->Den == 0) throw new InvalidOperationException("Invalid FFMS2 time base.");
                session._frameTimes = new double[frameCount];
                List<int> keyframes=[];
                for (var i = 0; i < frameCount; i++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var frameInfo = (FfmsFrameInfo*)Native.FFMS_GetFrameInfo(track, i);
                    if (frameInfo == null) throw new InvalidOperationException("Missing FFMS2 frame timestamp.");
                    if(frameInfo->KeyFrame!=0)keyframes.Add(i);
                    session._frameTimes[i] = (double)frameInfo->PTS * timeBase->Num / timeBase->Den / 1000d;
                }
                session._keyframes=keyframes.ToArray();
            }
            if(session._frameTimes.Length>0)
            {
                var last=session._frameTimes[^1];
                var frameDuration=session._frameTimes.Length>1?last-session._frameTimes[^2]:fps>0?1/fps:0;
                session._videoDurationSeconds=last+Math.Max(0,frameDuration);
                session._providerInfo=info with{DurationSeconds=Math.Max(audioDuration,session._videoDurationSeconds)};
            }
            session.AudioTracks = audioTracks;
            session.AudioTrackIndex = audioSource != 0 ? audioTrack : null;
            return session;
        }
        catch
        {
            if (videoSource != 0)
                Native.FFMS_DestroyVideoSource(videoSource);
            if (audioSource != 0)
                Native.FFMS_DestroyAudioSource(audioSource);
            throw;
        }
        finally
        {
            Native.FFMS_DestroyIndex(index);
        }
    }

    // Transfer handles opened against one index without reopening either track.
    // The source is left empty and can be disposed immediately. Allocation is
    // completed before either handle changes owner.
    internal (FfmsMediaSession? Video, FfmsMediaSession? Audio) SeparateResources()
    {
        lock (_videoGate) lock (_audioGate)
        {
            ThrowIfDisposed();
            FfmsMediaSession? video = _videoSource == 0 ? null : new(SourcePath, _videoSource, 0,
                _providerInfo with { SampleRate = 0, Channels = 0, AudioSamples = 0, DurationSeconds = _videoDurationSeconds })
            { _frameTimes = _frameTimes, _keyframes = _keyframes, _videoDurationSeconds = _videoDurationSeconds, DisplayAspectRatio = DisplayAspectRatio };
            FfmsMediaSession? audio = _audioSource == 0 ? null : new(SourcePath, 0, _audioSource,
                _providerInfo with { Width = 0, Height = 0, FrameCount = 0, FramesPerSecond = 0,
                    DurationSeconds = _providerInfo.SampleRate > 0 ? _providerInfo.AudioSamples / (double)_providerInfo.SampleRate : 0 })
            { AudioTracks = AudioTracks, AudioTrackIndex = AudioTrackIndex };
            _videoSource = _audioSource = 0;
            return (video, audio);
        }
    }

    public DecodedVideoFrame GetFrameAtTime(double seconds, byte[]? destinationPixels = null)
        => GetFrameCore(null, seconds, destinationPixels);

    public DecodedVideoFrame GetFrame(int frame, byte[]? destinationPixels = null)
        => GetFrameCore(frame, 0, destinationPixels);

    private DecodedVideoFrame GetFrameCore(int? frameIndex, double seconds, byte[]? destinationPixels)
    {
        lock (_videoGate)
        {
            ThrowIfDisposed();
            if (_videoSource == 0)
                throw new InvalidOperationException("The opened media has no video track.");

            byte* errorBuffer = stackalloc byte[ErrorBufferSize];
            var error = CreateErrorInfo(errorBuffer);
            var time = Info.DurationSeconds > 0 ? Math.Clamp(seconds, 0, Info.DurationSeconds) : Math.Max(0, seconds);
            var timing=Volatile.Read(ref _externalTiming);
            if (frameIndex is { } requested && (requested < 0 || requested >= _providerInfo.FrameCount)) throw new ArgumentOutOfRangeException(nameof(frameIndex));
            var framePointer = frameIndex is { } index ? Native.FFMS_GetFrame(_videoSource, index, &error) : timing is null?Native.FFMS_GetFrameByTime(_videoSource,time,&error)
                :Native.FFMS_GetFrame(_videoSource,FrameNavigation.AtTime(timing.Map.FrameTimes,time),&error);
            if (framePointer == 0)
                throw CreateException($"FFMS_GetFrameByTime({time:0.###})", errorBuffer);

            var frame = (FfmsFramePrefix*)framePointer;
            var width = frame->ScaledWidth > 0 ? frame->ScaledWidth : frame->EncodedWidth;
            var height = frame->ScaledHeight > 0 ? frame->ScaledHeight : frame->EncodedHeight;
            var sourceStride = frame->LineSize0;
            var source = frame->Data0;
            if (source == null || width <= 0 || height <= 0 || sourceStride == 0)
                throw new InvalidOperationException("FFMS2 returned an incomplete BGRA frame.");

            var destinationStride = checked(width * 4);
            var length=checked(destinationStride*height);
            var pixels=destinationPixels is not null&&destinationPixels.Length==length?destinationPixels:GC.AllocateUninitializedArray<byte>(length);
            for (var y = 0; y < height; y++)
            {
                var sourceRow = source + y * sourceStride;
                var destinationRow = pixels.AsSpan(y * destinationStride, destinationStride);
                new ReadOnlySpan<byte>(sourceRow, destinationStride).CopyTo(destinationRow);
            }
            return new DecodedVideoFrame(width, height, destinationStride, pixels);
        }
    }

    // A bounded signed overview (<= 2M envelopes) plus a cached pyramid.
    // Fine zoom requests viewport analysis below the overview resolution.
    public WaveformData BuildWaveform(CancellationToken cancellationToken = default)
    {
        if(_syntheticNoise is not null)return BuildEnvelope(0,Info.AudioSamples,Info.SampleRate,cancellationToken);
        var step=Math.Max(Math.Max(1,Info.SampleRate/1000),(int)Math.Ceiling(Info.AudioSamples/2000000d));
        return BuildEnvelope(0,Info.AudioSamples,step,cancellationToken);
    }
    public WaveformData BuildWaveformViewport(double start,double duration,int columns,CancellationToken token)
    {
        var first=TimeToAudioFrame(start);var count=Math.Min(Info.AudioSamples-first,(long)Math.Ceiling(duration*Info.SampleRate));
        var step=(int)Math.Max(1,Math.Ceiling(count/(double)Math.Clamp(columns,1,4096)));
        return BuildEnvelope(first,count,step,token);
    }
    private WaveformData BuildEnvelope(long first,long frames,int step,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();if(!HasAudio||Info.SampleRate<=0)return new([],1);
        var count=checked((int)((frames+step-1)/step));var peaks=new WaveformEnvelope[count];
        if(_syntheticNoise is {} noise && (!noise || step>=256))
        {
            if(noise)Array.Fill(peaks,new WaveformEnvelope(-SyntheticAudio.NoiseAmplitude,SyntheticAudio.NoiseAmplitude));
            return new(peaks,step/(double)Info.SampleRate,first/(double)Info.SampleRate,token);
        }
        Array.Fill(peaks,new WaveformEnvelope(1,-1));
        for(long start=first;start<first+frames;)
        {
            token.ThrowIfCancellationRequested();var audio=ReadAudioFrames(start,(int)Math.Min(Info.SampleRate,first+frames-start));if(audio.FrameCount==0)break;
            for(var f=0;f<audio.FrameCount;f++)
            {
                var index=(int)((start-first+f)/step);var envelope=WaveformEnvelope.FromSamples(audio.Samples.AsSpan(f*Info.Channels,Info.Channels));
                peaks[index]=WaveformEnvelope.Merge(peaks[index],envelope);
            }
            start+=audio.FrameCount;
        }
        return new(peaks,step/(double)Info.SampleRate,first/(double)Info.SampleRate,token);
    }
    public double AdjacentFrameTime(double seconds, int direction)
    {
        var times=FrameTimes;if(times.Count==0)return 0;
        return times[Math.Clamp(FrameNavigation.AtTime(times,seconds)+Math.Sign(direction),0,times.Count-1)];
    }
    private sealed class IndexProgressState(CancellationToken token, Action<string, double?>? report)
    {
        public CancellationToken Token { get; } = token;
        private int _lastPercent = -2;
        public void Report(long current, long total)
        {
            var percent = total > 0 ? (int)Math.Clamp(100d * current / total, 0, 100) : -1;
            if (percent == _lastPercent) return;
            _lastPercent = percent;
            report?.Invoke("FFMS2 indexing", percent < 0 ? null : percent);
        }
    }
    [UnmanagedCallersOnly]
    private static int IndexProgress(long current, long total, nint state)
    {
        // Never let a managed exception cross the native callback boundary.
        if (GCHandle.FromIntPtr(state).Target is not IndexProgressState progress) return 1;
        if (progress.Token.IsCancellationRequested) return 1;
        try { progress.Report(current, total); } catch { /* Reporting is optional. */ }
        return progress.Token.IsCancellationRequested ? 1 : 0;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct FfmsTimeBase { public long Num; public long Den; }
    [StructLayout(LayoutKind.Sequential)]
    private struct FfmsFrameInfo { public long PTS; public int RepeatPict; public int KeyFrame; public long OriginalPTS; }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        lock (_videoGate)
        {
            if (_videoSource != 0)
            {
                Native.FFMS_DestroyVideoSource(_videoSource);
                _videoSource = 0;
            }
        }
        lock (_audioGate)
        {
            if (_audioSource != 0)
            {
                Native.FFMS_DestroyAudioSource(_audioSource);
                _audioSource = 0;
            }
        }
    }

    private static void EnsureInitialized()
    {
        if (_initialized)
            return;
        lock (InitGate)
        {
            if (_initialized)
                return;
            Native.FFMS_Init(0, 0);
            _initialized = true;
        }
    }

    private void ThrowIfDisposed()
        => ObjectDisposedException.ThrowIf(_disposed, this);

    private static FfmsErrorInfo CreateErrorInfo(byte* buffer)
    {
        buffer[0] = 0;
        return new FfmsErrorInfo { BufferSize = ErrorBufferSize, Buffer = buffer };
    }

    private static void ResetError(ref FfmsErrorInfo error, byte* buffer)
    {
        error.ErrorType = 0;
        error.SubType = 0;
        error.BufferSize = ErrorBufferSize;
        error.Buffer = buffer;
        buffer[0] = 0;
    }

    private static Exception CreateException(string operation, byte* errorBuffer)
    {
        var length = 0;
        while (length < ErrorBufferSize && errorBuffer[length] != 0)
            length++;
        var message = length == 0
            ? "FFMS2 did not provide an error message."
            : System.Text.Encoding.UTF8.GetString(new ReadOnlySpan<byte>(errorBuffer, length));
        return new InvalidOperationException($"{operation} failed: {message}");
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FfmsErrorInfo
    {
        public int ErrorType;
        public int SubType;
        public int BufferSize;
        public byte* Buffer;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FfmsVideoPropertiesPrefix
    {
        public int FPSDenominator;
        public int FPSNumerator;
        public int RFFDenominator;
        public int RFFNumerator;
        public int NumFrames;
        public int SARNum, SARDen;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FfmsAudioProperties
    {
        public int SampleFormat;
        public int SampleRate;
        public int BitsPerSample;
        public int Channels;
        public long ChannelLayout;
        public long NumSamples;
        public double FirstTime;
        public double LastTime;
        public double LastEndTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FfmsResampleOptions
    {
        public long ChannelLayout;
        public int SampleFormat;
        public int SampleRate;
        public int MixingCoefficientType;
        public double CenterMixLevel;
        public double SurroundMixLevel;
        public double LFEMixLevel;
        public int Normalize;
        public int ForceResample;
        public int ResampleFilterSize;
        public int ResamplePhaseShift;
        public int LinearInterpolation;
        public double CutoffFrequencyRatio;
        public int MatrixedStereoEncoding;
        public int FilterType;
        public int KaiserBeta;
        public int DitherMethod;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FfmsFramePrefix
    {
        public byte* Data0;
        public byte* Data1;
        public byte* Data2;
        public byte* Data3;
        public int LineSize0;
        public int LineSize1;
        public int LineSize2;
        public int LineSize3;
        public int EncodedWidth;
        public int EncodedHeight;
        public int EncodedPixelFormat;
        public int ScaledWidth;
        public int ScaledHeight;
        public int ConvertedPixelFormat;
    }

    private static partial class Native
    {
        private const string Library = "ffms2.dll";
        [LibraryImport(Library)] internal static partial void FFMS_SetProgressCallback(nint indexer, delegate* unmanaged<long, long, nint, int> callback, nint state);
        [LibraryImport(Library)] internal static partial nint FFMS_GetTrackFromVideo(nint source);
        [LibraryImport(Library)] internal static partial nint FFMS_GetTimeBase(nint track);
        [LibraryImport(Library)] internal static partial nint FFMS_GetFrameInfo(nint track, int frame);


        [LibraryImport(Library, EntryPoint = "FFMS_Init")]
        internal static partial void FFMS_Init(int unused, int unused2);

        [LibraryImport(Library, EntryPoint = "FFMS_CreateIndexer", StringMarshalling = StringMarshalling.Utf8)]
        internal static partial nint FFMS_CreateIndexer(string sourceFile, FfmsErrorInfo* errorInfo);

        [LibraryImport(Library)] internal static partial int FFMS_GetNumTracksI(nint indexer);
        [LibraryImport(Library)] internal static partial int FFMS_GetTrackTypeI(nint indexer, int track);
        [LibraryImport(Library)] internal static partial nint FFMS_GetCodecNameI(nint indexer, int track);
        [LibraryImport(Library)] internal static partial int Yoake_GetAudioTrackMetadata(nint indexer, uint track, out nint language, out nint title);
        [LibraryImport(Library)] internal static partial void FFMS_TrackIndexSettings(nint indexer, int track, int index, int unused);
        [LibraryImport(Library)] internal static partial void FFMS_CancelIndexing(nint indexer);

        [LibraryImport(Library, EntryPoint = "FFMS_TrackTypeIndexSettings")]
        internal static partial void FFMS_TrackTypeIndexSettings(nint indexer, int trackType, int index, int unused);

        [LibraryImport(Library, EntryPoint = "FFMS_DoIndexing2")]
        internal static partial nint FFMS_DoIndexing2(nint indexer, int errorHandling, FfmsErrorInfo* errorInfo);

        [LibraryImport(Library, EntryPoint = "FFMS_GetFirstIndexedTrackOfType")]
        internal static partial int FFMS_GetFirstIndexedTrackOfType(nint index, int trackType, FfmsErrorInfo* errorInfo);

        [LibraryImport(Library, EntryPoint = "FFMS_CreateVideoSource", StringMarshalling = StringMarshalling.Utf8)]
        internal static partial nint FFMS_CreateVideoSource(string sourceFile, int track, nint index, int threads, int seekMode, FfmsErrorInfo* errorInfo);

        [LibraryImport(Library, EntryPoint = "FFMS_CreateAudioSource", StringMarshalling = StringMarshalling.Utf8)]
        internal static partial nint FFMS_CreateAudioSource(string sourceFile, int track, nint index, int delayMode, FfmsErrorInfo* errorInfo);

        [LibraryImport(Library, EntryPoint = "FFMS_DestroyIndex")]
        internal static partial void FFMS_DestroyIndex(nint index);

        [LibraryImport(Library, EntryPoint = "FFMS_DestroyVideoSource")]
        internal static partial void FFMS_DestroyVideoSource(nint videoSource);

        [LibraryImport(Library, EntryPoint = "FFMS_DestroyAudioSource")]
        internal static partial void FFMS_DestroyAudioSource(nint audioSource);

        [LibraryImport(Library, EntryPoint = "FFMS_GetVideoProperties")]
        internal static partial nint FFMS_GetVideoProperties(nint videoSource);

        [LibraryImport(Library, EntryPoint = "FFMS_GetAudioProperties")]
        internal static partial nint FFMS_GetAudioProperties(nint audioSource);

        [LibraryImport(Library, EntryPoint = "FFMS_GetFrame")]
        internal static partial nint FFMS_GetFrame(nint videoSource, int frame, FfmsErrorInfo* errorInfo);

        [LibraryImport(Library, EntryPoint = "FFMS_GetFrameByTime")]
        internal static partial nint FFMS_GetFrameByTime(nint videoSource, double time, FfmsErrorInfo* errorInfo);

        [LibraryImport(Library, EntryPoint = "FFMS_GetPixFmt", StringMarshalling = StringMarshalling.Utf8)]
        internal static partial int FFMS_GetPixFmt(string name);

        [LibraryImport(Library, EntryPoint = "FFMS_SetOutputFormatV2")]
        internal static partial int FFMS_SetOutputFormatV2(nint videoSource, int* targetFormats, int width, int height, int resizer, FfmsErrorInfo* errorInfo);

        [LibraryImport(Library, EntryPoint = "FFMS_CreateResampleOptions")]
        internal static partial FfmsResampleOptions* FFMS_CreateResampleOptions(nint audioSource);

        [LibraryImport(Library, EntryPoint = "FFMS_SetOutputFormatA")]
        internal static partial int FFMS_SetOutputFormatA(nint audioSource, FfmsResampleOptions* options, FfmsErrorInfo* errorInfo);

        [LibraryImport(Library, EntryPoint = "FFMS_DestroyResampleOptions")]
        internal static partial void FFMS_DestroyResampleOptions(FfmsResampleOptions* options);

        [LibraryImport(Library, EntryPoint = "FFMS_GetAudio")]
        internal static partial int FFMS_GetAudio(nint audioSource, float* buffer, long start, long count, FfmsErrorInfo* errorInfo);
    }
}
