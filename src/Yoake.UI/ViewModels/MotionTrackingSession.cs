using System.ComponentModel;
using System.Diagnostics;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Yoake.Core.Media;
using Yoake.Native;

namespace Yoake.UI.ViewModels;

// A modal authoring session, holding a lease on the existing video resource.
// Working points are transient; only Apply can mutate a subtitle document.
public sealed class MotionTrackingSession : INotifyPropertyChanged
{
    private readonly DocumentMedia _lease;
    private readonly IVideoProvider _provider;
    private readonly CancellationTokenSource _lifetime;
    private CancellationTokenSource? _work;
    private Task _pending = Task.CompletedTask;
    private sealed class Channel
    {
        public readonly SortedDictionary<int, TrackingPoint> Raw = [], Points = [];
        public readonly SortedSet<int> Marks = [], Anchors = [];
        public TrackingRegion Region;
        public MotionModel Model;
        public Channel(TrackingRegion region) => Region=region;
    }
    private readonly Channel _subtitle, _clip;
    private Channel Active => TrackClip ? _clip : _subtitle;
    private SortedDictionary<int, TrackingPoint> _points => Active.Points;
    private SortedDictionary<int, TrackingPoint> _raw => Active.Raw;
    public IReadOnlyList<int> HandoffMarks => Active.Marks.ToArray();
    public bool HasMarker => _raw.ContainsKey(CurrentFrame);
    public IReadOnlyList<TrackingPoint> MarkerPoints => _raw.Values.ToArray();
    public MotionCleanup Cleanup { get; set; }
    public double NoiseThreshold { get; set; }=.5;
    public int MainVideoReference { get; }
    public bool ClipAvailable { get; set; }
    public bool CanRevert { get; set; }
    public string ChannelStatus => $"Main track: {Describe(_subtitle)}; clip track: {Describe(_clip)}";
    private string Describe(Channel channel) => channel.Points.Count==0?"not available":Complete(channel)?"ready":$"{channel.Points.Count} frames";
    private bool Complete(Channel channel) => channel.Points.Count>=2 && channel.Points.ContainsKey(MainVideoReference) &&
        Enumerable.Range(FirstFrame,LastFrame-FirstFrame+1).All(f=>channel.Points.TryGetValue(f,out var p)&&p.IsUsable);
    public bool ChannelComplete(bool clip)=>Complete(clip?_clip:_subtitle);
    public bool ChannelHasData(bool clip)=>(clip?_clip:_subtitle).Points.Count>0;
    public MotionModel ChannelModel(bool clip)=>(clip?_clip:_subtitle).Model;
    public TrackingPoint[] Output(bool clip)
    {
        var channel=clip?_clip:_subtitle;
        return MotionHandoff.Clean(channel.Points.Values.ToArray(),channel.Marks.Concat(channel.Anchors).Append(MainVideoReference),Cleanup,NoiseThreshold);
    }
    public string ExportData()=>MotionHandoff.Export(Output(TrackClip),FirstFrame,Width,Height,
        (FrameTimes.Count-1)/Math.Max(.001,FrameTimes[^1]-FrameTimes[0]));
    public void MarkHandoff(bool add)
    {
        if(Busy)return;
        if(add)Active.Marks.Add(CurrentFrame);else Active.Marks.Remove(CurrentFrame);
        Notify();
    }
    public void DeleteMarker()
    {
        if(Busy||!_raw.ContainsKey(CurrentFrame))return;
        _raw.Remove(CurrentFrame);
        _points.Remove(CurrentFrame);
        Active.Anchors.Remove(CurrentFrame);
        Status="Marker removed on current frame.";
        Notify();
    }
    public void SwitchChannel(bool clip)
    {
        if(Busy||clip&&!ClipAvailable)return;
        TrackClip=clip;Notify();
    }
    public void Clear(bool both=false)
    {
        if(Busy)return;
        void ClearChannel(Channel channel){channel.Points.Clear();channel.Raw.Clear();channel.Marks.Clear();channel.Anchors.Clear();}
        ClearChannel(Active);
        if(both){ClearChannel(_subtitle);ClearChannel(_clip);TrackClip=false;_subtitle.Model=_clip.Model=MotionModel.Position;}
        Status="Select Subtitle or clip, place a tracker square, then press Track Motion.";Notify();
    }
    private bool _closed;
    public IReadOnlyList<double> FrameTimes { get; }
    public int FirstFrame { get; }
    public int LastFrame { get; }
    public int CurrentFrame { get; private set; }
    public int ReferenceFrame { get; private set; }
    public int Width => _provider.SourceInfo.Width;
    public int Height => _provider.SourceInfo.Height;
    public double AspectRatio => _provider.DisplayAspectRatio > 0 ? _provider.DisplayAspectRatio : Width / (double)Height;
    public TrackingRegion Region { get => Active.Region; private set => Active.Region=value; }
    public bool Viewable { get; set; }
    public double Threshold{get;set;}=.75;
    public bool Normalize{get;set;}=true;
    public MotionModel Model { get => Active.Model; set => Active.Model=value; }
    public bool TrackClip { get; private set; }
    public bool ApplyX { get; set; } = true;
    public bool ApplyY { get; set; } = true;
    public bool ApplyScale { get; set; } = true;
    public bool ApplyRotation { get; set; } = true;
    public bool Optimize { get; set; }
    public bool Busy { get; private set; }
    public string Status { get; private set; } = @"Select Subtitle or \clip, place a tracker square, then press Track Motion.";
    public WriteableBitmap? Preview { get; private set; }
    public IReadOnlyList<TrackingPoint> Points => _points.Values.ToArray();
    public TrackingPoint? CurrentPoint => _raw.TryGetValue(CurrentFrame, out var point) ? point : null;
    public bool CanApply => !Busy && (Complete(_subtitle)||ClipAvailable&&Complete(_clip)) && (!ChannelHasData(false)||Complete(_subtitle)) && (!ChannelHasData(true)||ClipAvailable&&Complete(_clip));
    public event PropertyChangedEventHandler? PropertyChanged;
    public static (int FirstFrame, int LastFrame) ComputeFrameRange(FrameTiming timing, int frameCount, long startMs, long endMs)
    {
        var maxFrame = Math.Max(0, frameCount - 1);
        var first = Math.Clamp(timing.FrameAtMilliseconds(startMs, FrameTimeKind.Start), 0, maxFrame);
        var last = Math.Clamp(timing.FrameAtMilliseconds(endMs, FrameTimeKind.End), 0, maxFrame);
        if (last < first) (first, last) = (last, first);
        return (first, last);
    }
    public MotionTrackingSession(DocumentMedia media, IReadOnlyList<double> times, int current, long start, long end, CancellationToken parent, FrameTiming? frameTiming = null)
    {
        _lease = media.WithAudio(null); _provider = _lease.VideoProvider!;
        _lifetime = CancellationTokenSource.CreateLinkedTokenSource(parent); FrameTimes = times.ToArray();
        var timing = frameTiming ?? new FrameTiming(FrameTimes, 24);
        (FirstFrame, LastFrame) = ComputeFrameRange(timing, FrameTimes.Count, start, end);
        MainVideoReference=current;
        CurrentFrame = ReferenceFrame = Math.Clamp(current, FirstFrame, LastFrame);
        var w = Math.Min(80, Math.Min(Width,Height));
        var initial = new TrackingRegion(Width / 2d, Height / 2d, w, w, Math.Max(w, 200), Math.Max(w, 200));
        _subtitle=new(initial);_clip=new(initial);
    }
    public Task NavigateAsync(int frame) => RunAsync(async token =>
    {
        CurrentFrame = Math.Clamp(frame, FirstFrame, LastFrame);
        var image = await Task.Run(() => { token.ThrowIfCancellationRequested(); return _provider.GetFrame(CurrentFrame); }, token);
        token.ThrowIfCancellationRequested(); Publish(image); Notify();
    });
    public void SetPendingRegion(TrackingRegion region)
    {
        if(Busy)return;region.Validate(Width,Height);Region=region;Notify();
    }
    public void SetRegion(TrackingRegion region)
    {
        if (Busy) return; region.Validate(Width, Height); Region = region;
        var marker=new TrackingPoint(CurrentFrame,region.X,region.Y,1,1,region.Rotation,MotionTrackState.Tracked);
        _raw[CurrentFrame]=marker;
        if(!_points.TryGetValue(CurrentFrame,out var existing))
            _points[CurrentFrame]=marker;
        else if(!existing.IsUsable)_points[CurrentFrame]=existing with {Confidence=1,State=MotionTrackState.Tracked};
        Active.Anchors.Add(CurrentFrame);
        Status = "Pattern set. Track either direction; an existing handoff keeps its accumulated motion."; Notify();
    }
    public void Reset()
    {
        if (Busy) return;
        ReferenceFrame = CurrentFrame;
        var point = CurrentPoint;
        if (point is {} p) Region = Region with { X = p.X, Y = p.Y, Rotation = p.Rotation };
        Clear();
        if(point is not null){_raw[CurrentFrame]=new(CurrentFrame,Region.X,Region.Y,1,1,Region.Rotation,MotionTrackState.Tracked);_points[CurrentFrame]=_raw[CurrentFrame];Active.Anchors.Add(CurrentFrame);}
        Status = "Reference set. Draw or adjust the pattern, then track forward and backward."; Notify();
    }
    public Task PlayAsync()=>RunAsync(async token=>
    {
        var first=CurrentFrame>=LastFrame?FirstFrame:CurrentFrame;
        for(int frame=first;frame<=LastFrame;frame++)
        {
            token.ThrowIfCancellationRequested();var index=frame;var image=await Task.Run(()=>_provider.GetFrame(index),token);
            token.ThrowIfCancellationRequested();CurrentFrame=frame;Publish(image);Notify();
            if(frame<LastFrame)await Task.Delay(TimeSpan.FromSeconds(Math.Clamp(FrameTimes[frame+1]-FrameTimes[frame],.001,1)),token);
        }
    });
    public Task TrackBothAsync()=>RunAsync(async token=>
    {
        var anchor=CurrentFrame;
        await TrackCoreAsync(1,false,token);token.ThrowIfCancellationRequested();CurrentFrame=anchor;
        await TrackCoreAsync(-1,false,token);token.ThrowIfCancellationRequested();
        var image=await Task.Run(()=>_provider.GetFrame(anchor),token);
        token.ThrowIfCancellationRequested();CurrentFrame=anchor;Publish(image);Notify();
    });
    public Task TrackAsync(int direction, bool singleFrame = false) => RunAsync(token=>TrackCoreAsync(direction,singleFrame,token));
    private async Task TrackCoreAsync(int direction,bool singleFrame,CancellationToken token)
    {
        direction = Math.Sign(direction); if (direction == 0) return;
        var first = CurrentFrame;
        if(CurrentPoint is not {} point){Status="Place a tracker square before tracking.";Notify();return;}
        var target=MotionHandoff.Target(first,direction>0?LastFrame:FirstFrame,Active.Marks);
        if(singleFrame)target=direction>0?Math.Min(target,first+1):Math.Max(target,first-1);
        if(target==first)return;
        var region = Region with { X = point.X, Y = point.Y, Rotation = point.Rotation };
        region.Validate(Width, Height);
        var viewable = Viewable;var threshold=Threshold;var normalize=Normalize;
        // Retain the opposite section; replace stale samples in this direction.
        foreach (var frame in _points.Keys.Where(f => direction > 0 ? f > first && f <= target : f < first && f >= target).ToArray())
        { _points.Remove(frame);_raw.Remove(frame); }
        var initial = point;
        var accumulated=_points.TryGetValue(first,out var stitched)?stitched:initial;
        _points[first] = accumulated;_raw[first]=initial;Active.Anchors.Add(first);Active.Anchors.RemoveWhere(f=>direction>0?f>first&&f<target:f<first&&f>target);
        await Task.Run(async () =>
        {
            token.ThrowIfCancellationRequested();
            var image = _provider.GetFrame(first);
            var previous = initial;
            var model = Model;
            var elapsed = Stopwatch.StartNew();
            for (var frame = first + direction; direction>0?frame<=target:frame>=target; frame += direction)
            {
                token.ThrowIfCancellationRequested(); var nextImage = _provider.GetFrame(frame); token.ThrowIfCancellationRequested();
                var tracked = OpenCvMotionTracker.Track(image, nextImage, region, previous, frame, model, threshold, token,normalize);
                image = nextImage;
                var lost = !tracked.IsUsable;
                var show = singleFrame || viewable || elapsed.ElapsedMilliseconds >= 120 || lost || frame == target;
                var captured = image;
                await Dispatcher.UIThread.InvokeAsync(() =>
                {
                    if (token.IsCancellationRequested || _closed) return;
                    _raw[tracked.Frame]=tracked;
                    _points[tracked.Frame] = MotionHandoff.Stitch(tracked,initial,accumulated);
                    if (show)
                    {
                        CurrentFrame = tracked.Frame; Publish(captured);
                        Status = lost ? $"Tracking lost at frame {tracked.Frame} ({tracked.Confidence:P0}). Correct the pattern here and restart." : $"Frame {tracked.Frame} · {tracked.State} · confidence {tracked.Confidence:P0} · {_points.Count} points";
                        Notify();
                    }
                });
                if (lost) break;
                previous = tracked;
                if (show) elapsed.Restart();
                if (singleFrame) break;
                if (viewable) await Task.Delay(40, token);
            }
        }, token);
        if(CurrentFrame==target&&Active.Marks.Contains(target))Status="Handoff reached. Place a new tracker square here to continue.";
        Notify();
    }
    private Task RunAsync(Func<CancellationToken, Task> operation)
    {
        if (Busy || _closed) return Task.CompletedTask;
        _pending = RunCoreAsync(operation); return _pending;
    }
    private async Task RunCoreAsync(Func<CancellationToken, Task> operation)
    {
        using var work = CancellationTokenSource.CreateLinkedTokenSource(_lifetime.Token); _work = work; Busy = true; Notify();
        try { await operation(work.Token); }
        catch (OperationCanceledException) when (work.IsCancellationRequested) { Status = "Stopped. Retained points can be inspected; correct a frame and restart to continue."; }
        catch (Exception error) { Status = error.Message; throw; }
        finally { _work = null; Busy = false; Notify(); }
    }
    public void Stop() => _work?.Cancel();
    public Task ApplyAsync(Func<CancellationToken, Task> prepareAndPublish) => RunAsync(prepareAndPublish);
    public async Task CloseAsync()
    {
        if (_closed) return; _closed = true; _lifetime.Cancel();
        try { await _pending; }
        catch (Exception) { /* The command registry reports the original operation failure. */ }
        finally { Preview?.Dispose(); Preview = null; await Task.Run(_lease.Dispose); _lifetime.Dispose(); }
    }
    private void Publish(DecodedVideoFrame frame)
    {
        if (_closed) return;
        var old = Preview; Preview = MainWindowViewModel.CreateBitmap(frame); old?.Dispose();
    }
    private void Notify() => PropertyChanged?.Invoke(this, new(null));
}
