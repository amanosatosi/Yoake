using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Yoake.Core.Subtitles;
using Yoake.Native;

namespace Yoake.UI.Controls;

public sealed class ScreenColorDropper : Control
{
    private WindowsScreenColor.Sample? _sample,_before;
    private IPointer? _pointer;
    private readonly DispatcherTimer _timer=new(){Interval=TimeSpan.FromMilliseconds(32)};
    private bool _latched,_rearming;
    private int _generation;
    private PixelPoint _anchor;
    public IReadOnlyList<AssColor>? SampledPixels=>_sample?.Pixels;
    public event Action<bool>? SamplingChanged;
    public byte Transparency {get;set;}
    public bool IsSampling=>_pointer is not null;
    public AssColor? SampledColor=>_sample?.Center;
    public event Action<AssColor>? ColorPicked;
    public event Action<Exception>? SamplingFailed;
    public ScreenColorDropper()
    {
        Name="ScreenMagnifier";Width=58;Height=58;Focusable=true;ClipToBounds=true;
        ToolTip.SetTip(this,"Click any pixel in the frozen magnifier to choose its exact RGB.");
        Cursor=new Cursor(StandardCursorType.Cross);
        _timer.Tick+=(_,_)=>Sample();
    }
    public void Begin(IPointer pointer,PixelPoint? anchor=null)
    {
        if(IsSampling)return;
        _before=_sample;_pointer=pointer;_latched=anchor is null;_rearming=false;++_generation;
        if(anchor is {} p)_anchor=p;
        pointer.Capture(this);
        if(!ReferenceEquals(pointer.Captured,this)){Fail(new InvalidOperationException("Could not capture mouse for screen sampling."));return;}
        Focus();SamplingChanged?.Invoke(true);Sample();if(IsSampling)_timer.Start();
    }
    private void Sample()
    {
        if(!IsSampling)return;
        try{_sample=WindowsScreenColor.SampleAtCursor(Transparency);InvalidateVisual();}
        catch(Exception e){Fail(e);}
    }
    private void Fail(Exception error){Cancel();SamplingFailed?.Invoke(error);}
    private void End(bool retain)
    {
        var pointer=_pointer;if(pointer is null)return;
        _pointer=null;_latched=false;_rearming=false;++_generation;_timer.Stop();
        if(!retain)_sample=_before;
        _before=null;
        if(ReferenceEquals(pointer.Captured,this))pointer.Capture(null);
        SamplingChanged?.Invoke(false);InvalidateVisual();
    }
    public void Cancel()=>End(false);
    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Black,new Rect(Bounds.Size));
        if(_sample is {} sample)
        {
            for(var y=0;y<7;y++)for(var x=0;x<7;x++){var c=sample.Pixels[y*7+x];context.FillRectangle(new SolidColorBrush(Color.FromRgb(c.Red,c.Green,c.Blue)),new Rect(1+x*8,1+y*8,8,8));}
            context.DrawRectangle(null,new Pen(Brushes.Black,3),new Rect(25,25,8,8));context.DrawRectangle(null,new Pen(Brushes.White,1),new Rect(25,25,8,8));
        }
        else{var hint=new FormattedText("7 × 7",System.Globalization.CultureInfo.InvariantCulture,FlowDirection.LeftToRight,Typeface.Default,11,Brushes.White);context.DrawText(hint,new Point(12,20));}
        context.DrawRectangle(null,new Pen(IsSampling?Brushes.Yellow:Brushes.Gray,1),new Rect(0.5,0.5,57,57));
    }
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if(e.GetCurrentPoint(this).Properties.IsRightButtonPressed){Cancel();e.Handled=true;return;}
        if(!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)return;
        if(IsSampling){e.Handled=true;return;}
        var p=e.GetPosition(this);if(_sample is {} sample&&p.X>=1&&p.Y>=1&&p.X<57&&p.Y<57)ColorPicked?.Invoke(sample.Pixels[Math.Clamp((int)((p.Y-1)/8),0,6)*7+Math.Clamp((int)((p.X-1)/8),0,6)] with{Transparency=Transparency});e.Handled=true;
    }
    protected override void OnPointerMoved(PointerEventArgs e){base.OnPointerMoved(e);if(IsSampling)Sample();}
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if(!IsSampling||!ReferenceEquals(e.Pointer,_pointer)||e.InitialPressMouseButton!=MouseButton.Left)return;
        e.Handled=true;
        var p=this.PointToScreen(e.GetPosition(this));
        try{_sample=WindowsScreenColor.SampleAt(p.X,p.Y,Transparency);InvalidateVisual();}
        catch(Exception error){Fail(error);return;}
        // Releasing freezes the magnified neighborhood. Only a subsequent
        // click inside the grid changes the color, just as in Aegisub.
        if(_latched||Math.Abs(p.X-_anchor.X)+Math.Abs(p.Y-_anchor.Y)>7){End(true);return;}
        _latched=true;
        // Avalonia 12 MouseDevice clears capture after the routed button-up.
        // Re-arm after the cleanup; unexpected losses still cancel.
        _rearming=true;var pointer=_pointer;var generation=_generation;
        Dispatcher.UIThread.Post(()=>
        {
            if(generation!=_generation||!ReferenceEquals(pointer,_pointer)||pointer is null)return;
            _rearming=false;
            if(!ReferenceEquals(pointer.Captured,this))pointer.Capture(this);
            if(!ReferenceEquals(pointer.Captured,this))Fail(new InvalidOperationException("Could not resume screen sampling."));
        },DispatcherPriority.Input);
    }
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e){base.OnPointerCaptureLost(e);if(IsSampling&&ReferenceEquals(e.Pointer,_pointer)&&!_rearming)Cancel();}
    protected override void OnKeyDown(KeyEventArgs e){base.OnKeyDown(e);if(e.Key==Key.Escape&&IsSampling){Cancel();e.Handled=true;}}
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e){Cancel();base.OnDetachedFromVisualTree(e);}
}
