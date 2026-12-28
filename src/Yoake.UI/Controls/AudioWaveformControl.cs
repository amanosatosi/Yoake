using Yoake.Core.Audio;
using Yoake.Core.Settings;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using System.ComponentModel;
using Yoake.Core.Commands;
using Yoake.Core.Subtitles;
using Yoake.UI.ViewModels;

namespace Yoake.UI.Controls;

public sealed class AudioWaveformControl : Control
{
    public static readonly StyledProperty<WaveformData?> SamplesProperty=AvaloniaProperty.Register<AudioWaveformControl,WaveformData?>(nameof(Samples));
    public static readonly StyledProperty<IBrush?> StrokeProperty=AvaloniaProperty.Register<AudioWaveformControl,IBrush?>(nameof(Stroke));
    public static readonly StyledProperty<MainWindowViewModel?> ModelProperty=AvaloniaProperty.Register<AudioWaveformControl,MainWindowViewModel?>(nameof(Model));
    public WaveformData? Samples { get=>GetValue(SamplesProperty);set=>SetValue(SamplesProperty,value); }
    public IBrush? Stroke { get=>GetValue(StrokeProperty);set=>SetValue(StrokeProperty,value); }
    public MainWindowViewModel? Model { get=>GetValue(ModelProperty);set=>SetValue(ModelProperty,value); }
    public static readonly StyledProperty<double> ViewportStartProperty=AvaloniaProperty.Register<AudioWaveformControl,double>(nameof(ViewportStart),0,defaultBindingMode:Avalonia.Data.BindingMode.TwoWay);
    public static readonly StyledProperty<double> VisibleSecondsProperty=AvaloniaProperty.Register<AudioWaveformControl,double>(nameof(VisibleSeconds),20);
    public static readonly StyledProperty<double> MaximumPanProperty=AvaloniaProperty.Register<AudioWaveformControl,double>(nameof(MaximumPan));
    public double ViewportStart{get=>GetValue(ViewportStartProperty);set=>SetCurrentValue(ViewportStartProperty,value);}
    public double VisibleSeconds{get=>GetValue(VisibleSecondsProperty);set=>SetCurrentValue(VisibleSecondsProperty,value);}
    public double MaximumPan{get=>GetValue(MaximumPanProperty);private set=>SetValue(MaximumPanProperty,value);}
    private WaveformData? _detail;
    private (WaveformData Samples,double Start,double Span,double Width,double Height,double Gain)? _waveKey;
    private StreamGeometry? _waveGeometry;
    private (double Start,double Span,double Width)? _rulerKey;
    private StreamGeometry? _rulerGeometry;
    private readonly List<(FormattedText Text,Point Position)> _rulerLabels=[];
    private static readonly IBrush RulerBrush=new SolidColorBrush(Color.FromRgb(89,145,220));
    private static readonly Pen RulerPen=new(RulerBrush,1);
    private readonly HashSet<int> _boundaryPixels=[];
    private double _pointerTime;
    private bool _newRangeDrag;
    private AudioClipInterval? _dragRange;
    private double? _hoverTime;
    private int _part;
    private bool _drag;
    private bool _karaokeDrag;
    private bool _dialogTimeDrag;
    private IPointer? _timingPointer;
    private AssEvent? _lastLine;
    private Guid? _lastDocument;private bool _restoringDocument;
    private WriteableBitmap? _spectrum,_primarySpectrum;
    public const double RulerHeight=18;
    public static Color StartBoundaryColor=>Color.FromRgb(245,173,98);
    public static Color EndBoundaryColor=>Color.FromRgb(0,100,255);
    private CancellationTokenSource? _analysis;

    public bool Spectrogram=>Model?.IsAudioSpectrum==true;
    public bool SpectrumTileReady=>_spectrum is not null;
    public AudioWaveformControl()
    {
        Focusable=true;ClipToBounds=true;LostFocus+=(_,_)=>Cancel();
        ResourcesChanged+=(_,_)=>InvalidateVisual();
        ActualThemeVariantChanged+=(_,_)=>InvalidateVisual();
    }
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if(change.Property==ModelProperty)
        {
            _waveKey=null;_waveGeometry=null;
            if(change.OldValue is MainWindowViewModel old){old.PropertyChanged-=ModelChanged;old.AudioZoomChanged-=ZoomChanged;old.GestureEnded-=TimingGestureEnded;}
            if(Model is {} model){model.PropertyChanged+=ModelChanged;model.AudioZoomChanged+=ZoomChanged;model.GestureEnded+=TimingGestureEnded;_lastDocument=model.ActiveDocumentId;_lastLine=model.SelectedEvent;}
            else
            {
                // Closing the native window must detach observers and stop pending
                // audio reads before MainWindowViewModel releases its media providers.
                _analysis?.Cancel();_analysis?.Dispose();_analysis=null;
                _detail=null;_spectrum?.Dispose();_spectrum=null;_primarySpectrum?.Dispose();_primarySpectrum=null;
                _lastDocument=null;_lastLine=null;
            }
        }
        if(change.Property==BoundsProperty)Model?.ReportAudioViewportWidth(Bounds.Width);
        if(change.Property==SamplesProperty||change.Property==ViewportStartProperty||change.Property==VisibleSecondsProperty||change.Property==BoundsProperty)
        {MaximumPan=Math.Max(0,(Model?.MediaDurationSeconds??0)-VisibleSeconds);if(ViewportStart>MaximumPan)ViewportStart=MaximumPan;RequestSpectrum();}
        if(change.Property==ViewportStartProperty||change.Property==VisibleSecondsProperty)Model?.RememberAudioViewport(ViewportStart,VisibleSeconds);
        InvalidateVisual();
    }
    private void ModelChanged(object? sender,PropertyChangedEventArgs e)
    {
        if(Model is not {} model)return;
        if(e.PropertyName==nameof(MainWindowViewModel.HasAudio))
        { _analysis?.Cancel(); _detail=null; _spectrum?.Dispose(); _spectrum=null;_primarySpectrum?.Dispose();_primarySpectrum=null; RequestSpectrum(); }
        if(_lastDocument!=model.ActiveDocumentId){ContextMenu?.Close();_lastDocument=model.ActiveDocumentId;_restoringDocument=true;}
        if(!model.ShowKaraoke||!model.ShowAudio)ContextMenu?.Close();
        if(e.PropertyName==nameof(MainWindowViewModel.IsAudioSpectrum)){_spectrum?.Dispose();_spectrum=null;_primarySpectrum?.Dispose();_primarySpectrum=null;RequestSpectrum();}
        if(e.PropertyName==nameof(MainWindowViewModel.AudioViewport)){var viewport=model.AudioViewport;VisibleSeconds=viewport.Span;ViewportStart=viewport.Start;}
        if(e.PropertyName is nameof(MainWindowViewModel.AudioIntensity) or nameof(MainWindowViewModel.SpectrumQuality) or nameof(MainWindowViewModel.SpectrumFrequency))RequestSpectrum();
        if(e.PropertyName==nameof(MainWindowViewModel.CanPlayMedia)){var viewport=model.AudioViewport;_spectrum?.Dispose();_spectrum=null;_primarySpectrum?.Dispose();_primarySpectrum=null;VisibleSeconds=viewport.Span;ViewportStart=viewport.Start;_lastLine=model.SelectedEvent;_restoringDocument=false;RequestSpectrum();}
        // SelectedEvent is published after ReloadDraft and karaoke selection
        // synchronization. Earlier notifications (e.g. LineStyleChoices)
        // already expose the new row but still have the previous timing draft.
        // Do not consume the selection change until its timing is coherent.
        if(e.PropertyName==nameof(MainWindowViewModel.SelectedEvent)&&!_restoringDocument&&!ReferenceEquals(_lastLine,model.SelectedEvent))
        {
            _lastLine=model.SelectedEvent;
            ContextMenu?.Close();
            if(model.AudioAutoScroll)model.Actions["audio/go_to"].Execute(null);
        }
        // Video position is a passive marker. Only audio playback may
        // follow its cursor, and only when the explicit lock option is on.
        // Do not move the coordinate system under a captured timing pointer.
        if(e.PropertyName==nameof(MainWindowViewModel.AudioPlaybackPositionSeconds)&&
            model.AudioPlaybackPositionSeconds is {} cursor&&model.AudioLockScroll&&!_drag&&!model.HasGesture)
        {
            var edge=VisibleSeconds/20;
            if(cursor<ViewportStart+edge)ViewportStart=Math.Clamp(cursor-edge,0,MaximumPan);
            else if(cursor>ViewportStart+VisibleSeconds-edge)ViewportStart=Math.Clamp(cursor-VisibleSeconds+edge,0,MaximumPan);
        }
        // A video clock tick also raises several formatted readouts. Those
        // aren't waveform state; avoid scheduling full redraws for each.
        var property=e.PropertyName;
        if(string.IsNullOrEmpty(property)||property.StartsWith("Audio",StringComparison.Ordinal)||
            property.StartsWith("Karaoke",StringComparison.Ordinal)||
            property is nameof(MainWindowViewModel.HasAudio) or nameof(MainWindowViewModel.CanPlayMedia)
                or nameof(MainWindowViewModel.IsAudioSpectrum) or nameof(MainWindowViewModel.SelectedEvent)
                or nameof(MainWindowViewModel.SelectedEvents) or nameof(MainWindowViewModel.Events)
                or nameof(MainWindowViewModel.PrimaryAudioRange) or nameof(MainWindowViewModel.PreviewRevision)
                or nameof(MainWindowViewModel.DialogTimePreview) or nameof(MainWindowViewModel.ActiveAudioPlayback)
                or nameof(MainWindowViewModel.FrameTimes) or nameof(MainWindowViewModel.Keyframes)
                or nameof(MainWindowViewModel.CurrentVideoDetails) or nameof(MainWindowViewModel.ActiveDocumentId)
                or nameof(MainWindowViewModel.ShowKaraoke) or nameof(MainWindowViewModel.ShowAudio)
                or nameof(MainWindowViewModel.VideoSourcePath) ||
            property==nameof(MainWindowViewModel.CurrentTimeSeconds)&&
                (model.AudioVideoPosition||model.AudioCurrentFrameRange||model.AudioPreviousFrameRange))
            InvalidateVisual();
    }
    private double? _zoomAnchor;
    private void TimingGestureEnded(object? sender,EventArgs args)
    {if(!_drag)return;_drag=false;_dialogTimeDrag=false;_karaokeDrag=false;var pointer=_timingPointer;_timingPointer=null;pointer?.Capture(null);InvalidateVisual();}
    private void ZoomChanged(object? sender,EventArgs e)
    {
        if(Model is not {} model)return;
        var oldSpan=VisibleSeconds;var oldStart=ViewportStart;
        var anchor=_zoomAnchor??(model.CurrentTimeSeconds>=oldStart&&model.CurrentTimeSeconds<=oldStart+oldSpan?model.CurrentTimeSeconds:oldStart+oldSpan/2);
        var span=model.AudioWindowSeconds;var start=AudioViewportMath.AnchoredStart(oldStart,oldSpan,span,anchor,model.MediaDurationSeconds);
        VisibleSeconds=span;ViewportStart=start;RequestSpectrum();InvalidateVisual();
    }
    private double X(double seconds)=>(seconds-ViewportStart)/VisibleSeconds*Bounds.Width;
    private double Time(double x)=>Math.Max(0,ViewportStart+x/Math.Max(1,Bounds.Width)*VisibleSeconds);
    public override void Render(DrawingContext context)
    {
        base.Render(context);var model=Model;if(model is null||Bounds.Width<=1||Bounds.Height<=1)return;
        IBrush ColorResource(string key, Color fallback) => this.TryFindResource(key, ActualThemeVariant, out var value) &&
            value is IBrush brush ? brush : new SolidColorBrush(fallback);
        var area=new Rect(0,RulerHeight,Bounds.Width,Math.Max(0,Bounds.Height-RulerHeight));if(area.Height<1)return;
        context.FillRectangle(Brushes.Black,area);
        using(var plot=context.PushClip(area))
        {
        if(Spectrogram&&_spectrum is not null)
        {
            context.DrawImage(_spectrum,new Rect(_spectrum.Size),area);
            if(_primarySpectrum is not null&&model.PrimaryAudioRange is {} selectedSpectrum)
            {
                var l=Math.Clamp(X(selectedSpectrum.StartMilliseconds/1000d),0,Bounds.Width);var r=Math.Clamp(X(selectedSpectrum.EndMilliseconds/1000d),0,Bounds.Width);
                if(r>l){using var selectedClip=context.PushClip(new Rect(l,RulerHeight,r-l,area.Height));context.DrawImage(_primarySpectrum,new Rect(_primarySpectrum.Size),area);}
            }
        }
        else if((_detail??Samples) is {Count:>0} samples && model.MediaDurationSeconds>0)
        {
            var gain=model.AudioIntensity;
            var key=(samples,ViewportStart,VisibleSeconds,Bounds.Width,area.Height,(double)gain);
            if(_waveKey!=key||_waveGeometry is null)
            {
                var geometry=new StreamGeometry();var mid=RulerHeight+area.Height/2;
                using(var path=geometry.Open())
                    for(var x=0;x<(int)Bounds.Width;x++)
                    {
                        var envelope=samples.Range(Time(x),Time(x+1));
                        path.BeginFigure(new(x+0.5,mid-Math.Clamp(envelope.Maximum*gain,-1,1)*(area.Height/2-3)),false);
                        path.LineTo(new(x+0.5,mid-Math.Clamp(envelope.Minimum*gain,-1,1)*(area.Height/2-3)));
                        path.EndFigure(false);
                    }
                _waveGeometry=geometry;_waveKey=key;
            }
            context.DrawGeometry(null,new Pen(ColorResource("AudioWaveformBrush",Colors.LimeGreen),1),_waveGeometry);
        }
        if (model.FrameTimes.Count > 0 && model.CurrentVideoDetails is not null)
        {
            var frame = model.CurrentFrame;
            if (model.AudioPreviousFrameRange && frame > 0)
                FrameRange(model.FrameTimes[frame-1], model.FrameTimes[frame], "AudioPreviousFrameBrush", Color.FromArgb(40,73,144,133));
            if (model.AudioCurrentFrameRange)
            {
                var end = frame + 1 < model.FrameTimes.Count ? model.FrameTimes[frame+1] :
                    model.FrameTimes[frame] + (frame > 0 ? model.FrameTimes[frame] - model.FrameTimes[frame-1] : 1d / 24);
                FrameRange(model.FrameTimes[frame], end, "AudioCurrentFrameBrush", Color.FromArgb(48,74,149,222));
            }
        }
        void FrameRange(double start, double end, string key, Color fallback)
        {
            var left = Math.Clamp(X(start),0,Bounds.Width);
            var right = Math.Clamp(X(end),0,Bounds.Width);
            if (right > left) context.FillRectangle(ColorResource(key,fallback), new Rect(left,RulerHeight,right-left,area.Height));
        }
        var inactiveBrush=ColorResource("AudioInactiveBoundaryBrush",Color.FromRgb(190,190,190));
        var neighbor=new Pen(inactiveBrush,model.AudioBoundaryThickness);
        var selectedRows=model.SelectedEvents.ToHashSet();
        var inactive=AudioNeighborTiming.Inactive(model.Events,model.SelectedEvent,selectedRows,model.AudioInactiveLines,model.AudioInactiveComments).ToArray();
        var otherSelected=selectedRows.Where(row=>!ReferenceEquals(row,model.SelectedEvent)).ToArray();
        IEnumerable<AudioNeighborRange> TimingRegions()
        {
            foreach(var line in inactive)if(line.StartMilliseconds is {} start&&line.EndMilliseconds is {} end)yield return new(start,end,AudioNeighborStyle.Inactive);
            foreach(var line in otherSelected)if(line.StartMilliseconds is {} start&&line.EndMilliseconds is {} end)yield return new(start,end,AudioNeighborStyle.Selected);
            if(model.PrimaryAudioRange is {} primary)yield return new(primary.StartMilliseconds,primary.EndMilliseconds,AudioNeighborStyle.Primary);
        }
        foreach(var range in AudioNeighborTiming.VisibleRanges(TimingRegions(),(long)Math.Floor(ViewportStart*1000),(long)Math.Ceiling((ViewportStart+VisibleSeconds)*1000)))
        {
            if(range.Style==AudioNeighborStyle.Primary)continue;
            var l=Math.Clamp(X(range.Start/1000d),0,Bounds.Width);var r=Math.Clamp(X(range.End/1000d),0,Bounds.Width);
            var brush=range.Style==AudioNeighborStyle.Selected?ColorResource("AudioSelectedRangeBrush",Color.FromArgb(128,82,107,213)):ColorResource("AudioInactiveRangeBrush",Color.FromArgb(80,63,70,83));
            if(r>l)context.FillRectangle(brush,new Rect(l,RulerHeight,r-l,area.Height));
        }
        _boundaryPixels.Clear();
        if(model.AudioSecondsBoundaries&&Bounds.Width/VisibleSeconds>=4)
        {
            var secondsPen=new Pen(ColorResource("AudioSecondBoundaryBrush",Color.FromArgb(60,130,145,175)),1);
            for(var second=Math.Ceiling(ViewportStart);second<=ViewportStart+VisibleSeconds;second++)
            {var x=X(second);context.DrawLine(secondsPen,new(x,RulerHeight),new(x,Bounds.Height));}
        }
        foreach(var line in inactive.Concat(otherSelected))
        {
            void Boundary(long? boundary,bool start)
            {
                if(boundary is not {} ms)return;
                var x=X(ms/1000d);if(x<0||x>Bounds.Width)return;
                if(_boundaryPixels.Add((int)x))context.DrawLine(neighbor,new(x,RulerHeight),new(x,Bounds.Height));
                var direction=start?1:-1;
                context.DrawGeometry(inactiveBrush,null,Geometry.Parse(FormattableString.Invariant($"M{x},{RulerHeight} L{x+direction*6},{RulerHeight} L{x},{RulerHeight+6} Z M{x},{Bounds.Height} L{x+direction*6},{Bounds.Height} L{x},{Bounds.Height-6} Z")));
            }
            Boundary(line.StartMilliseconds,true);Boundary(line.EndMilliseconds,false);
        }
        if(model.ActiveAudioPlayback is {} preview)
        {
            var left=X(preview.StartSeconds);var right=X(preview.EndSeconds);
            if(right>left)context.FillRectangle(new SolidColorBrush(Color.FromArgb(30,240,190,70)),new Rect(left,0,right-left,Bounds.Height));
        }
        if(model.ShowKaraoke&&model.KaraokePlan is {} karaoke)
        {
            var lineLeft=Math.Clamp(X(karaoke.Start/1000d),0,Bounds.Width);
            var lineRight=Math.Clamp(X(karaoke.End/1000d),0,Bounds.Width);
            var dim=ColorResource("AudioOutsideLineBrush",Color.FromArgb(135,0,0,0));
            if(lineLeft>0)context.FillRectangle(dim,new Rect(0,RulerHeight,lineLeft,area.Height));
            if(lineRight<Bounds.Width)context.FillRectangle(dim,new Rect(lineRight,RulerHeight,Bounds.Width-lineRight,area.Height));
            foreach(var slot in karaoke.Slots.Where(s=>s.Assigned||s.Index==karaoke.AssignedCount))
            {
                var left=X(slot.Start/1000d);var right=X(slot.End/1000d);
                if(right>left)context.FillRectangle(ColorResource(slot.Current?"AudioKaraokeActiveBrush":slot.Assigned?"AudioKaraokeAssignedBrush":"AudioKaraokePendingBrush",slot.Current?Color.FromArgb(80,65,34,103):slot.Assigned?Color.FromArgb(35,75,170,220):Color.FromArgb(60,80,80,80)),new Rect(left,0,right-left,Bounds.Height));
                var label=new FormattedText(slot.Text.Length==0?"rest":slot.Text,System.Globalization.CultureInfo.CurrentCulture,FlowDirection.LeftToRight,new Typeface(new FontFamily(model.AudioLabelFont)),model.AudioLabelSize,slot.Current?Brushes.Gold:Brushes.White);
                if(right-left>label.Width+4)context.DrawText(label,new(left+2,RulerHeight+2));
            }
            var syllablePen = new Pen(ColorResource("AudioSyllableBoundaryBrush",Colors.Gold),1);
            foreach(var boundary in karaoke.Boundaries){var x=X(boundary/1000d);context.DrawLine(syllablePen,new(x,0),new(x,Bounds.Height));}
        }
        if((model.ShowKaraoke&&model.KaraokePlan is {} linePlan?new Yoake.Core.Audio.AudioClipInterval(linePlan.Start,linePlan.End):model.PrimaryAudioRange) is {} selected)
        {
            var left=X(selected.StartMilliseconds/1000d);var right=X(selected.EndMilliseconds/1000d);
            if(!model.ShowKaraoke&&right>left&&(!Spectrogram||_primarySpectrum is null))context.FillRectangle(new SolidColorBrush(Color.FromArgb(48,65,34,103)),new Rect(left,RulerHeight,right-left,area.Height));
            DrawBoundary(left,true);DrawBoundary(right,false);
            void DrawBoundary(double x,bool start)
            {
                var brush=start?ColorResource("AudioStartBoundaryBrush",StartBoundaryColor):ColorResource("AudioEndBoundaryBrush",EndBoundaryColor);var direction=start?1:-1;
                context.DrawLine(new Pen(brush,model.AudioBoundaryThickness),new(x,RulerHeight),new(x,Bounds.Height));
                context.DrawGeometry(brush,null,Geometry.Parse(FormattableString.Invariant($"M{x},{RulerHeight} L{x+direction*6},{RulerHeight} L{x},{RulerHeight+6} Z M{x},{Bounds.Height} L{x+direction*6},{Bounds.Height} L{x},{Bounds.Height-6} Z")));
            }
        }
        if (model.DialogTimePreview is { } timing)
        {
            var left = X(Math.Min(timing.Press, timing.Release) / 1000d);
            var right = X(Math.Max(timing.Press, timing.Release) / 1000d);
            var color = timing.Plan is null ? Color.FromArgb(90, 242, 104, 91) : Color.FromArgb(110, 255, 197, 61);
            if (right > left) context.FillRectangle(new SolidColorBrush(color), new Rect(left, RulerHeight, right - left, area.Height));
            var boundary = new Pen(timing.Plan is null ? Brushes.Salmon : Brushes.Gold);
            var cursor = X(timing.Release / 1000d);
            context.DrawLine(boundary, new Point(cursor, RulerHeight), new Point(cursor, Bounds.Height));
        }
        if(model.ShowKaraoke?model.AudioKaraokeKeyframes:model.AudioDialogueKeyframes)
        foreach(var key in model.Keyframes)
            if(key>=0&&key<model.FrameTimes.Count)
            {
                var x=X(model.FrameTimes[key]);if(x>=0&&x<=Bounds.Width)context.DrawLine(new Pen(Brushes.Magenta,1),new(x,RulerHeight),new(x,Bounds.Height));
            }
        if(model.AudioVideoPosition&&model.CurrentVideoDetails is not null)
        {
            var video=X(model.CurrentTimeSeconds);
            if(video>=0&&video<=Bounds.Width)context.DrawLine(new Pen(ColorResource("AudioPlaybackCursorBrush",Colors.White),1),new(video,RulerHeight),new(video,Bounds.Height));
        }
        if(model.AudioPlaybackPositionSeconds is {} audioSeconds)
        {
            var cursor=X(audioSeconds);
            if(cursor>=0&&cursor<=Bounds.Width)context.DrawLine(new Pen(ColorResource("AudioPlaybackCursorBrush",Colors.White),1),new(cursor,RulerHeight),new(cursor,Bounds.Height));
        }
        if(model.AudioPlaybackPositionSeconds is null&&model.AudioCursorTime&&_hoverTime is {} hover)
        {
            var x=X(hover);if(x>=0&&x<=Bounds.Width)
            {
                context.DrawLine(new Pen(Brushes.LightGray,1),new(x,RulerHeight),new(x,Bounds.Height));
                var label=new FormattedText(AssTime.Format((long)Math.Round(hover*1000)),System.Globalization.CultureInfo.InvariantCulture,FlowDirection.LeftToRight,Typeface.Default,11,Brushes.White);
                var left=Math.Clamp(x+4,0,Math.Max(0,Bounds.Width-label.Width-6));
                context.FillRectangle(new SolidColorBrush(Color.FromArgb(210,16,16,22)),new Rect(left,RulerHeight+2,label.Width+6,label.Height+4));
                context.DrawText(label,new Point(left+3,RulerHeight+4));
            }
        }
        }
        context.FillRectangle(new SolidColorBrush(Color.FromRgb(8,4,13)),new Rect(0,0,Bounds.Width,RulerHeight));
        var rulerKey=(ViewportStart,VisibleSeconds,Bounds.Width);
        if(_rulerKey!=rulerKey||_rulerGeometry is null)
        {
        _rulerLabels.Clear();
        var geometry=new StreamGeometry();
        using(var path=geometry.Open())
        {
        void Line(Point from,Point to){path.BeginFigure(from,false);path.LineTo(to);path.EndFigure(false);}
        Line(new Point(0,RulerHeight-1),new Point(Bounds.Width,RulerHeight-1));
        // Keep complete time labels readable as the audio pane is resized.
        // Prefer familiar 1/2/5 intervals and avoid drawing overlapping labels.
        var target=Math.Max(0.01,VisibleSeconds*35/Bounds.Width);
        var magnitude=Math.Pow(10,Math.Floor(Math.Log10(target)));
        var fraction=target/magnitude;
        var step=magnitude*(fraction<=1?1:fraction<=2?2:fraction<=5?5:10);
        var minor=step/5;var lastLabelRight=-1d;
        for(var t=Math.Ceiling(ViewportStart/minor)*minor;t<ViewportStart+VisibleSeconds;t+=minor)
        {
            var x=X(t);var major=Math.Abs(t/step-Math.Round(t/step))<.001;
            Line(new(x,RulerHeight-(major?7:3)),new(x,RulerHeight));
            if(!major)continue;
            var ms=(long)Math.Round(t*1000);var ts=TimeSpan.FromMilliseconds(ms);
            var full=lastLabelRight<0||Math.Abs(t-Math.Round(t))<.001;
            var text=full?ts.ToString(step>=1?@"h\:mm\:ss":@"h\:mm\:ss\.f",System.Globalization.CultureInfo.InvariantCulture):ts.ToString(step<.1?@"ss\.ff":@"ss\.f",System.Globalization.CultureInfo.InvariantCulture);
            var label=new FormattedText(text,System.Globalization.CultureInfo.InvariantCulture,FlowDirection.LeftToRight,Typeface.Default,10,RulerBrush);
            if(x+2>=lastLabelRight&&x+2+label.Width<=Bounds.Width){_rulerLabels.Add((label,new Point(x+2,0)));lastLabelRight=x+label.Width+5;}
        }
        }
        _rulerGeometry=geometry;_rulerKey=rulerKey;
        }
        context.DrawGeometry(null,RulerPen,_rulerGeometry);
        foreach(var (text,position) in _rulerLabels)context.DrawText(text,position);
    }
    private static IEnumerable<AssEvent> InactiveLines(MainWindowViewModel model)
    {
        var selected=model.SelectedEvents.ToHashSet();
        return AudioNeighborTiming.Inactive(model.Events,model.SelectedEvent,selected,model.AudioInactiveLines,model.AudioInactiveComments)
            .Concat(selected.Where(row=>!ReferenceEquals(row,model.SelectedEvent)));
    }
    protected override void OnPointerEntered(PointerEventArgs e)
    {
        base.OnPointerEntered(e);
        if(Model?.AudioAutoFocus==true)Focus();
    }
    protected override void OnPointerExited(PointerEventArgs e)
    {
        base.OnPointerExited(e);_hoverTime=null;InvalidateVisual();
    }
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);Focus();if(Model is not {} model)return;
        var point=e.GetCurrentPoint(this);
        if(model.ShowKaraoke)
        {
            if(!point.Properties.IsLeftButtonPressed&&!point.Properties.IsRightButtonPressed)return;
            var ms=(long)Math.Round(Time(point.Position.X)*1000);var sensitivity=(long)Math.Ceiling(model.AudioMarkerSensitivity/Math.Max(1,Bounds.Width)*VisibleSeconds*1000);
            if(model.BeginKaraokePointer(new(ms,sensitivity,point.Properties.IsRightButtonPressed,e.KeyModifiers.HasFlag(KeyModifiers.Control))))
            {_drag=true;_karaokeDrag=true;_timingPointer=e.Pointer;e.Pointer.Capture(this);}
            if(point.Properties.IsRightButtonPressed&&e.KeyModifiers.HasFlag(KeyModifiers.Control)&&model.KaraokePlan is not null)
            {
                ContextMenu?.Close();var menu=new ContextMenu();menu.ItemsSource=MainWindowViewModel.KaraokeTags.Select(tag=>new MenuItem{Header="Use \\"+tag+" and commit",Command=model.Actions["karaoke/tag/commit"],CommandParameter=new KaraokeTagRequest(tag,true)}).ToArray();ContextMenu=menu;menu.Open(this);
            }
            e.Handled=true;return;
        }
        var leftClick=point.Properties.IsLeftButtonPressed;var rightClick=point.Properties.IsRightButtonPressed;
        if(!leftClick&&!rightClick)return;
        _newRangeDrag=false;
        _pointerTime=Time(point.Position.X);_dragRange= model.PrimaryAudioRange;
        if (leftClick && e.KeyModifiers == KeyModifiers.Shift && model.DialogTimeChangerEnabled)
        {
            if (model.BeginDialogTimeChange(DialogTimeAt(model, point.Position.X)))
            {
                _drag = _dialogTimeDrag = true;
                _timingPointer = e.Pointer;
                e.Pointer.Capture(this);
            }
            e.Handled = true;
            return;
        }
        var line=model.SelectedEvent;var range=model.PrimaryAudioRange;var start=(range?.StartMilliseconds??0)/1000d;var end=(range?.EndMilliseconds??0)/1000d;
        var nearStart=Math.Abs(X(start)-point.Position.X)<=model.AudioMarkerSensitivity;var nearEnd=Math.Abs(X(end)-point.Position.X)<=model.AudioMarkerSensitivity;
        var rangeMoveModifier = model.AudioRangeMoveGesture switch
        {
            Yoake.Core.Settings.AudioRangeMoveModifier.Alt => KeyModifiers.Alt,
            Yoake.Core.Settings.AudioRangeMoveModifier.ControlShift => KeyModifiers.Control | KeyModifiers.Shift,
            Yoake.Core.Settings.AudioRangeMoveModifier.AltShift => KeyModifiers.Alt | KeyModifiers.Shift,
            _ => KeyModifiers.Control
        };
        var moveRange = leftClick && e.KeyModifiers == rangeMoveModifier && _pointerTime >= start && _pointerTime <= end;
        var plain=e.KeyModifiers==KeyModifiers.None;
        if(line is not null&&range is not null&&(nearStart||nearEnd||moveRange||plain))
        {
            AudioMarkerPress? press=null;
            if(moveRange)_part=2;
            else if(rightClick)
            {
                _part=1;press=new(1,Snap(model,_pointerTime,e.KeyModifiers,1));
            }
            else if(nearStart||nearEnd)
            {
                _part=nearStart&&(!nearEnd||Math.Abs(_pointerTime-start)<=Math.Abs(_pointerTime-end))?0:1;
                if(_part==0&&plain)press=new(0,Snap(model,_pointerTime,e.KeyModifiers,0));
            }
            else
            {
                // An ordinary click sets START immediately. Dragging from
                // that click can then establish a new END, as in Aegisub.
                // Keep the optional nearest-marker workflow when enabled.
                if(model.AudioDragNearestMarker)
                {
                    _part=Math.Abs(_pointerTime-start)<=Math.Abs(_pointerTime-end)?0:1;
                    press=new(_part,Snap(model,_pointerTime,e.KeyModifiers,_part));
                }
                else
                {
                    _part=1;_newRangeDrag=true;press=new(0,Snap(model,_pointerTime,e.KeyModifiers,0));
                }
            }
            if(model.BeginAudioTimingGesture(press))
            {
                _dragRange=model.PrimaryAudioRange;
                _drag=true;_timingPointer=e.Pointer;e.Pointer.Capture(this);
            }
        }
        else if(leftClick&&!plain)_=model.Registry.InvokeAsync(CommandIds.VideoSeek,new(),AssTime.Format((long)(_pointerTime*1000)));
        e.Handled=true;
    }
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);_hoverTime=Time(e.GetPosition(this).X);if(!_drag){if(Model?.AudioCursorTime==true)InvalidateVisual();return;}
        try
        {
            if(Model is {} model)
            {
                var time=Time(e.GetPosition(this).X);
                if(_karaokeDrag)model.MoveKaraokePointer((long)Math.Round(time*1000));
                else if(_dialogTimeDrag)model.UpdateDialogTimeChange(DialogTimeAt(model, e.GetPosition(this).X));
                else if(_dragRange is {} range&&_part!=2)
                {
                    var original=(_part==0?range.StartMilliseconds:range.EndMilliseconds)/1000d;
                    var target=Snap(model,_newRangeDrag?time:original+time-_pointerTime,e.KeyModifiers,_part);
                    model.UpdateAudioTimingGesture(_part,target-original);
                }
                else if(_dragRange is {} movedRange&&_part==2)
                {
                    var start=movedRange.StartMilliseconds/1000d;var end=movedRange.EndMilliseconds/1000d;
                    var delta=Math.Max(-start,time-_pointerTime);
                    if(SnappingEnabled(model,e.KeyModifiers))
                    {
                        var correction=AudioViewportMath.SnapRangeShift(start+delta,end+delta,SnapTolerance(model),SnapCandidates(model,2));
                        delta=Math.Max(-start,delta+correction);
                    }
                    model.UpdateAudioTimingGesture(_part,delta);
                }
                else model.UpdateAudioTimingGesture(_part,time-_pointerTime);
            }
            InvalidateVisual();
        }
        catch(Exception exception){Model?.Registry.ReportFailure("timing/drag",exception);Cancel();}
    }
    private long DialogTimeAt(MainWindowViewModel model, double x)
    {
        if (model.PrimaryAudioRange is { } range)
        {
            var fromStart = Math.Abs(X(range.StartMilliseconds / 1000d) - x);
            var fromEnd = Math.Abs(X(range.EndMilliseconds / 1000d) - x);
            if (Math.Min(fromStart, fromEnd) <= model.AudioMarkerSensitivity)
                return fromStart <= fromEnd ? range.StartMilliseconds : range.EndMilliseconds;
        }
        return (long)Math.Round(Time(x) * 100) * 10;
    }
    private static bool SnappingEnabled(MainWindowViewModel model,KeyModifiers modifiers)=>
        model.AudioSnap!=modifiers.HasFlag(KeyModifiers.Shift)&&model.AudioSnapDistance>0;
    private double SnapTolerance(MainWindowViewModel model)=>model.AudioSnapDistance*VisibleSeconds/Math.Max(1,Bounds.Width);
    private static IEnumerable<double> SnapCandidates(MainWindowViewModel model,int part)
    {
        var selected=model.SelectedEvents.ToHashSet();
        foreach(var line in AudioNeighborTiming.Inactive(model.Events,model.SelectedEvent,selected,model.AudioInactiveLines,model.AudioInactiveComments))
        {
            if(line.StartMilliseconds is {} start)yield return start/1000d;
            if(line.EndMilliseconds is {} end)yield return end/1000d;
        }
        if(part!=2)
        {
            foreach(var line in selected)
            {
                if(ReferenceEquals(line,model.SelectedEvent))continue;
                if(line.StartMilliseconds is {} start)yield return start/1000d;
                if(line.EndMilliseconds is {} end)yield return end/1000d;
            }
            if(model.PrimaryAudioRange is {} active)
                yield return (part==0?active.EndMilliseconds:active.StartMilliseconds)/1000d;
        }
        if(model.AudioDialogueKeyframes)
            foreach(var key in model.Keyframes)if(key>=0&&key<model.FrameTimes.Count)yield return model.FrameTimes[key];
        if(model.AudioVideoPosition&&model.CurrentVideoDetails is not null)
            yield return model.CurrentTimeSeconds;
    }
    private double Snap(MainWindowViewModel model,double target,KeyModifiers modifiers,int part)
        =>SnappingEnabled(model,modifiers)?AudioViewportMath.SnapTime(target,SnapTolerance(model),SnapCandidates(model,part)):target;
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if (!_drag || !ReferenceEquals(_timingPointer, e.Pointer)) return;
        _drag = false;
        _timingPointer = null;
        try
        {
            if (_karaokeDrag) Model?.EndKaraokePointer();
            else if (_dialogTimeDrag && Model is { } model) model.EndDialogTimeChange(DialogTimeAt(model, e.GetPosition(this).X));
            else Model?.EndAudioTimingGesture();
        }
        finally
        {
            _karaokeDrag = _dialogTimeDrag = false;
            e.Pointer.Capture(null);
            e.Handled = true;
            InvalidateVisual();
        }
    }
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e){base.OnPointerCaptureLost(e);Cancel();}
    private void Cancel(){if(_drag){_drag=false;_karaokeDrag=false;_dialogTimeDrag=false;var pointer=_timingPointer;_timingPointer=null;Model?.CancelGesture();pointer?.Capture(null);InvalidateVisual();}}
    protected override void OnKeyDown(KeyEventArgs e){base.OnKeyDown(e);if(e.Key==Key.Escape&&_drag){Cancel();e.Handled=true;}}
    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if(_drag){e.Handled=true;return;}
        if(e.KeyModifiers.HasFlag(KeyModifiers.Shift)&&Model is {} amplitudeModel)amplitudeModel.AudioAmplitude+=e.Delta.Y*3;
        else if(Model is {} model&&(e.KeyModifiers.HasFlag(KeyModifiers.Control)!=model.AudioWheelZoom))
        {
            _zoomAnchor=Time(e.GetPosition(this).X);try{model.AudioWindowSeconds=Math.Clamp(VisibleSeconds*Math.Pow(1.25,-e.Delta.Y),0.02,3600);}finally{_zoomAnchor=null;}
        }
        else ViewportStart=Math.Clamp(ViewportStart+(e.Delta.X-e.Delta.Y)*VisibleSeconds/10,0,Math.Max(0,(Model?.MediaDurationSeconds??0)-VisibleSeconds));
        RequestSpectrum();InvalidateVisual();e.Handled=true;
    }
    private async void RequestSpectrum()
    {
        _analysis?.Cancel();_analysis?.Dispose();_analysis=null;
        _waveKey=null;_waveGeometry=null;
        _detail=null;if(Model is not { HasAudio:true } model)return;
        // Supply a visible-range tile while the long-file overview is still
        // building. Once available, use the overview unless finer detail is needed.
        if(!Spectrogram&&Samples is not null&&VisibleSeconds/Math.Max(1,Bounds.Width)>=Samples.StepSeconds)return;
        var cancellation=new CancellationTokenSource();_analysis=cancellation;
        try {
            await Task.Delay(25,cancellation.Token);
            if(!Spectrogram){var detail=await model.CreateWaveformViewportAsync(ViewportStart,VisibleSeconds,(int)Math.Clamp(Bounds.Width,1,4096),cancellation.Token);if(!cancellation.IsCancellationRequested){_detail=detail;InvalidateVisual();}return;}
            var start=ViewportStart;var span=VisibleSeconds;
            var bitmap=await model.CreateSpectrumAsync(start,span,cancellation.Token);WriteableBitmap? primary=null;
            try
            {
                primary=await model.CreateSpectrumAsync(start,span,cancellation.Token,true);
                if(cancellation.IsCancellationRequested)return;
                var old=_spectrum;var oldPrimary=_primarySpectrum;_spectrum=bitmap;_primarySpectrum=primary;bitmap=null;primary=null;old?.Dispose();oldPrimary?.Dispose();InvalidateVisual();
            }
            finally{bitmap?.Dispose();primary?.Dispose();} }
        catch(OperationCanceledException) { }
        catch(Exception e){if(!cancellation.IsCancellationRequested)model.Registry.ReportFailure("audio/spectrogram",e);}
    }
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e){Cancel();_analysis?.Cancel();_spectrum?.Dispose();_spectrum=null;_primarySpectrum?.Dispose();_primarySpectrum=null;base.OnDetachedFromVisualTree(e);}
}
