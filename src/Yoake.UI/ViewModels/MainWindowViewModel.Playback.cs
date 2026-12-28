using System.Diagnostics;
using Yoake.Core.Audio;
using Yoake.Core.Commands;
using Yoake.Core.Media;
using Yoake.Core.Subtitles;
using Yoake.Native;

namespace Yoake.UI.ViewModels;

public sealed partial class MainWindowViewModel
{
    private readonly object _subtitleRendererGate = new();
    private MangetsuSubtitleRenderer? _subtitleRenderer;
    private long _subtitleRevision;
    private string? _subtitleRendererSource;
    private bool _clockUpdateFromPlayback;

    private CancellationTokenSource? _playbackCancellation;
    private WindowsWaveOutStream? _audioPlayer;
    private long _playbackGeneration;
    private bool _isPlaying;

    public bool IsPlaying
    {
        get => _isPlaying;
        private set
        {
            if (_isPlaying == value)
                return;
            _isPlaying = value;
            OnPropertyChanged();
            OnPropertyChanged(nameof(PlayPauseText));OnPropertyChanged(nameof(IsVideoPlaying));
            _registry.NotifyStateChanged();
        }
    }

    public bool IsVideoPlaying => IsPlaying&&ActiveAudioPlayback is null&&_media?.HasVideo==true;
    public string PlayPauseText => IsVideoPlaying ? "Pause" : "Play";
    public bool CanPlayMedia => _media is { HasVideo: true } or { HasAudio: true };

    public async Task TogglePlaybackAsync()
    {
        if (IsVideoPlaying)
        {
            StopPlayback();
            return;
        }

        await StartPlaybackAsync();
    }

    private double? _activeVideoPlaybackEnd;
    private bool _isLineVideoPlayback;
    public double? ActiveVideoPlaybackEndSeconds=>_activeVideoPlaybackEnd;
    private void SetVideoPlaybackEnd(double? end)
    {if(_activeVideoPlaybackEnd==end)return;_activeVideoPlaybackEnd=end;OnPropertyChanged(nameof(ActiveVideoPlaybackEndSeconds));}
    public Task StartPlaybackAsync(double? endSeconds = null)=>RunPlaybackAsync(endSeconds??(_media?.HasVideo==true?VideoDurationSeconds:null),null,CommandIds.VideoPlay);

    private Task StartLinePlaybackAsync(double startSeconds,double endSeconds)=>RunPlaybackAsync(endSeconds,null,CommandIds.VideoPlay,true,startSeconds);

    private async Task RunPlaybackAsync(double? endSeconds,AudioPlaybackPlan? range,string commandId,bool linePlayback=false,double? lineStart=null)
    {
        var session = _media;
        var audio = session?.AudioProvider;
        if (session is null || (!session.HasVideo && !session.HasAudio) || _disposed)
        {
            MediaStatus = "Open playable media first.";
            return;
        }

        var playbackInfo = session.Info; var hadVideo = range is null&&session.HasVideo;
        var speed=range is null&&hadVideo?_videoPlaybackSpeed:1d;
        StopPlayback(refreshPreview:false);
        if(range is null)
        {
            CancelDelayedPreview();
            if(lineStart is {} first)SetPlaybackTime(first);
            else if(CurrentTimeSeconds >= (endSeconds??MediaDurationSeconds) - 0.001)SetPlaybackTime(0);
        }
        var start = range?.StartSeconds??CurrentTimeSeconds;
        var generation = Interlocked.Increment(ref _playbackGeneration);
        var cancellation = new CancellationTokenSource();
        _playbackCancellation = cancellation;
        var token = cancellation.Token;
        _audioPlaybackLine=range is not null?SelectedEvent:null;
        ActiveAudioPlayback=range;SetVideoPlaybackEnd(range is null&&hadVideo?endSeconds:null);
        _isLineVideoPlayback = linePlayback;
        IsPlaying = true;
        if(range is not null)SetAudioPlaybackPosition(start);

        WindowsWaveOutStream? player = null;
        Task? audioTask = null;
        Task? videoTask = null;
        long audioClockBits = BitConverter.DoubleToInt64Bits(start);
        var stopwatch = Stopwatch.StartNew();
        double? afterAudioAnchor=null;var afterAudioElapsed=0d;

        try
        {
            // Publish the activity on the owner dispatcher before opening output.
            // An immediate Stop can cancel startup without acquiring a device.
            await Task.Yield();
            token.ThrowIfCancellationRequested();
            // A line preview starts with the selected line's first frame,
            // before the audio clock can advance past it.
            if(linePlayback&&hadVideo)
            {
                // A completed request may have been superseded or failed.
                // Do not start audio against a previous line's composite.
                var expectedFrame=FrameNavigation.AtTime(FrameTimes,start);
                for(var attempt=0;attempt<3;attempt++)
                {
                    await RefreshVideoFrameAsync(start,token);
                    token.ThrowIfCancellationRequested();
                    if(generation!=Volatile.Read(ref _playbackGeneration)||!ReferenceEquals(session,_media))return;
                    if(PresentedVideoFrameIndex==expectedFrame&&DisplayedPreviewRevision==PreviewRevision)break;
                }
                if(PresentedVideoFrameIndex!=expectedFrame||DisplayedPreviewRevision!=PreviewRevision)
                    throw new InvalidOperationException("Could not present the current line's first frame.");
            }
            stopwatch.Restart();
            if (audio is not null)
            {
                player = new WindowsWaveOutStream();
                player.SetVolume(PlaybackVolume,PlaybackMuted);
                if(range is not null)player.SetEndFrame(ActiveAudioPlayback?.EndFrame??range.EndFrame);
                else if(endSeconds is {} end)player.SetEndFrame(AudioPlaybackPlan.FrameAtSeconds(end,playbackInfo.SampleRate,playbackInfo.AudioSamples));
                _audioPlayer = player;
                audioTask = Task.Run(
                    () => player.PlayAsync(
                        audio!,
                        start,
                        seconds => Interlocked.Exchange(
                            ref audioClockBits,
                            BitConverter.DoubleToInt64Bits(seconds)),
                        token,range,speed),
                    token);
            }

            // The media clock chooses frames; don't add a frame period to
            // the decode/composite cost or decode the same frame repeatedly.
            async Task PresentVideoAsync(double seconds)
            {
                if(token.IsCancellationRequested||generation!=Volatile.Read(ref _playbackGeneration)||_media?.HasVideo!=true)return;
                var frame=FrameNavigation.AtTime(FrameTimes,seconds);
                if(PresentedVideoFrameIndex==frame&&DisplayedPreviewRevision==PreviewRevision)return;
                await RefreshVideoFrameAsync(seconds,token);
            }

            while (!token.IsCancellationRequested &&
                   generation == Volatile.Read(ref _playbackGeneration) &&
                   (range is null ? ReferenceEquals(session, _media) : ReferenceEquals(audio, _media?.AudioProvider)))
            {
                if (afterAudioAnchor is null&&audioTask is { IsCompleted: true })
                {
                    await audioTask;
                    token.ThrowIfCancellationRequested();
                    if(generation!=Volatile.Read(ref _playbackGeneration))return;
                    var audioEnd=BitConverter.Int64BitsToDouble(Interlocked.Read(ref audioClockBits));
                    if(range is not null||!hadVideo)
                    {
                        if(range is not null)SetAudioPlaybackPosition(audioEnd);
                        else SetPlaybackTime(audioEnd);
                        break;
                    }
                    // Continue the same central clock silently after audio EOF.
                    // In particular, starting video beyond audio EOF must not
                    // stop immediately or rewind to the shorter audio endpoint.
                    afterAudioAnchor=Math.Max(start,audioEnd);afterAudioElapsed=stopwatch.Elapsed.TotalSeconds;
                }

                var seconds = afterAudioAnchor is {} anchor?anchor+(stopwatch.Elapsed.TotalSeconds-afterAudioElapsed)*speed:
                    audio is not null?BitConverter.Int64BitsToDouble(Interlocked.Read(ref audioClockBits)):
                    start + stopwatch.Elapsed.TotalSeconds*speed;

                var stopAt=ActiveAudioPlayback?.EndSeconds??endSeconds;
                if(stopAt is {} endAt&&seconds>=endAt)
                {
                    player?.Stop();
                    var final=linePlayback&&hadVideo&&FrameTimes.Count>0
                        ?FrameTimes[FrameNavigation.BeforeTime(FrameTimes,endAt)]:endAt;
                    if(range is not null)SetAudioPlaybackPosition(final);else SetPlaybackTime(final);
                    if(videoTask is not null){await videoTask;videoTask=null;}
                    if(linePlayback)await PresentVideoAsync(final);
                    break;
                }

                if (MediaDurationSeconds > 0 && seconds >= MediaDurationSeconds)
                {
                    seconds = MediaDurationSeconds;
                    if(range is not null)SetAudioPlaybackPosition(seconds);else SetPlaybackTime(seconds);
                    if(videoTask is not null){await videoTask;videoTask=null;}
                    if(hadVideo)await PresentVideoAsync(seconds);
                    break;
                }

                if(range is not null)SetAudioPlaybackPosition(seconds);else SetPlaybackTime(seconds);
                // Keep clock polling independent of native decode/composite.
                // One render in flight; sample the latest clock when it finishes
                // instead of accumulating a queue or adding a fixed post-render delay.
                if(videoTask?.IsCompleted==true){await videoTask;videoTask=null;}
                if(hadVideo&&videoTask is null)
                {
                    var target=FrameNavigation.AtTime(FrameTimes,seconds);
                    if(PresentedVideoFrameIndex!=target||DisplayedPreviewRevision!=PreviewRevision)
                        videoTask=PresentVideoAsync(seconds);
                }
                if(videoTask is { IsCompleted:false })await Task.WhenAny(videoTask,Task.Delay(5,token));
                else await Task.Delay(5,token);
            }

            if (audioTask is not null && !token.IsCancellationRequested)
                await audioTask;
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            if (!_disposed && generation == Volatile.Read(ref _playbackGeneration))
            {MediaStatus = $"Playback failed: {exception.Message}";_registry.ReportFailure(commandId,exception);}
        }
        finally
        {
            player?.Stop();
            if(videoTask is not null)
            {
                try{await videoTask;}catch(OperationCanceledException){}
                catch(Exception){/* Reported by the frame request or playback handler. */}
            }
            // Observe the decoder/output task before releasing its native state,
            // including a stop which happens before the worker opens the device.
            if(audioTask is not null)
            {
                try{await audioTask;}
                catch(OperationCanceledException){}
                catch(Exception){/* Already reported above, or belongs to canceled playback. */}
            }
            player?.Dispose();
            if (ReferenceEquals(_audioPlayer, player))
                _audioPlayer = null;

            if (ReferenceEquals(_playbackCancellation, cancellation))
            {
                _playbackCancellation = null;
                cancellation.Dispose();
            }

            if (!_disposed && generation == Volatile.Read(ref _playbackGeneration))
            {
                _audioPlaybackLine=null;ActiveAudioPlayback=null;AudioPlaybackPositionSeconds=null;SetVideoPlaybackEnd(null);_isLineVideoPlayback=false;IsPlaying=false;
                // An edit can invalidate the last in-flight composite. Retry
                // the final frame using the latest revision after playback ends.
                EnsureStoppedPreview();
            }
        }
    }

    public async Task SeekPlaybackAsync(double seconds,bool resumePlayback=true)
    {
        // A seek in the video pane must not turn an audio audition into AV playback.
        var audioAudition=ActiveAudioPlayback is not null;
        var resume = resumePlayback&&IsVideoPlaying;var session=_media;var document=_activeId;
        if(!audioAudition)StopPlayback(refreshPreview:false);
        var generation=Volatile.Read(ref _playbackGeneration);

        // Keep gesture cancellation and the central timeline notifications,
        // but do not let the property setter enqueue a second render.
        _explicitSeekUpdatesTime=true;
        try { CurrentTimeSeconds=seconds; }
        finally { _explicitSeekUpdatesTime=false; }
        if (_media?.HasVideo == true)
            await RefreshVideoFrameAsync(CurrentTimeSeconds);

        if (resume&&!_disposed&&_activeId==document&&ReferenceEquals(session,_media)&&generation==Volatile.Read(ref _playbackGeneration))
            await StartPlaybackAsync();
    }

    public void StopPlayback()=>StopPlayback(refreshPreview:true);
    private void StopPlayback(bool refreshPreview)
    {
        var wasPlaying=IsPlaying;
        Interlocked.Increment(ref _playbackGeneration);
        var cancellation = Interlocked.Exchange(ref _playbackCancellation, null);
        try
        {
            cancellation?.Cancel();
        }
        finally
        {
            cancellation?.Dispose();
        }

        var player = Interlocked.Exchange(ref _audioPlayer, null);
        player?.Stop();
        _audioPlaybackLine=null;ActiveAudioPlayback=null;AudioPlaybackPositionSeconds=null;SetVideoPlaybackEnd(null);_isLineVideoPlayback=false;
        IsPlaying = false;
        if(wasPlaying&&refreshPreview)EnsureStoppedPreview();
    }

    private void EnsureStoppedPreview()
    {
        if(_disposed||IsPlaying||_media?.HasVideo!=true)return;
        if(PresentedVideoFrameIndex==FrameNavigation.AtTime(FrameTimes,CurrentTimeSeconds)&&DisplayedPreviewRevision==PreviewRevision)return;
        QueueStoppedPreview();
    }

    private void SetPlaybackTime(double seconds)
    {
        _clockUpdateFromPlayback = true;
        try
        {
            CurrentTimeSeconds = seconds;
        }
        finally
        {
            _clockUpdateFromPlayback = false;
        }


    }

    private string? CompositeSubtitles(
        DecodedVideoFrame frame,
        double seconds,
        string? assText,
        long revision,
        string? perspectiveMarker,
        out AssPerspectiveLayout? layout)
    {
        layout = null;
        if (string.IsNullOrEmpty(assText))
            return null;

        try
        {
            AssPerspectiveLayout? result = null;
            RenderFrameSubtitles(frame, seconds, assText, revision, FrameImageKind.Full, perspectiveMarker,
                perspectiveMarker is null ? null : value => result = value, opaquePreview:true);
            layout = result;
            return null;
        }
        catch (Exception exception)
        {
            return exception.Message;
        }
    }

    private CancellationTokenSource? _previewDelay;
    private Guid? _previewOwner;
    private void InvalidateSubtitlePreview(bool refreshCurrentFrame)
    {
        if (_activeId is { } id && _documents.TryGetValue(id, out var state)) state.FrameExtraction?.Cancel();
        Interlocked.Increment(ref _subtitleRevision);
        RefreshGridFrameHighlight();
        if(refreshCurrentFrame&&!IsVideoPlaying&&_media?.HasVideo==true)QueueStoppedPreview();
        else CancelDelayedPreview();
    }
    private void CancelDelayedPreview()
    {
        // The pump owns disposal in its finally block.
        var pending=_previewDelay;_previewDelay=null;pending?.Cancel();
    }
    private void QueueStoppedPreview()
    {
        // Coalesce edits; the playback loop owns requests while playing.
        if(_previewDelay is { IsCancellationRequested:false }&&_previewOwner==_activeId)return;
        CancelDelayedPreview();
        var cancellation=new CancellationTokenSource();_previewDelay=cancellation;_previewOwner=_activeId;
        _=RefreshPreviewAfterDelayAsync(cancellation,_activeId);
    }
    private async Task RefreshPreviewAfterDelayAsync(CancellationTokenSource cancellation,Guid? owner)
    {
        var token=cancellation.Token;
        try
        {
            while(!token.IsCancellationRequested&&!_disposed&&_activeId==owner&&!IsVideoPlaying&&_media?.HasVideo==true)
            {
                await Task.Delay(16,token);
                if(token.IsCancellationRequested||_disposed||_activeId!=owner||IsVideoPlaying||_media?.HasVideo!=true)return;
                var requested=Volatile.Read(ref _subtitleRevision);
                var target=FrameNavigation.AtTime(FrameTimes,CurrentTimeSeconds);
                if(PresentedVideoFrameIndex==target&&DisplayedPreviewRevision==requested)return;
                await RefreshVideoFrameAsync(CurrentTimeSeconds,token,true);
                if(requested==Volatile.Read(ref _subtitleRevision))return;
            }
        }
        catch(OperationCanceledException)when(token.IsCancellationRequested){}
        finally
        {
            if(ReferenceEquals(_previewDelay,cancellation))_previewDelay=null;
            cancellation.Dispose();
        }
    }

    private void DisposeSubtitleRenderer()
    {
        _=Task.Run(()=>
        {
            lock(_subtitleRendererGate)
            {
                _subtitleRenderer?.Dispose();_subtitleRenderer=null;_subtitleRendererSource=null;
            }
        });
    }
}
