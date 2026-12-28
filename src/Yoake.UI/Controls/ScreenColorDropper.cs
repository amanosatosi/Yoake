using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using System.Runtime.InteropServices;
using Avalonia.Threading;
using Yoake.Core.Subtitles;
using Yoake.Native;

namespace Yoake.UI.Controls;

public sealed class ScreenColorDropper : Control
{
    private WindowsScreenColor.Sample? _sample,_before;
    private IPointer? _pointer;
    private IScreenColorCapture? _capture;
    private WriteableBitmap? _bitmap;
    private readonly int[] _expanded=new int[56*56];
    private bool _latched,_rearming;
    private int _generation;
    private PixelPoint _anchor;
    private PixelPoint? _navigationLast;
    private Cursor? _eyedropperCursor,_panCursor;
    internal Func<PixelPoint,Vector,KeyModifiers,bool>? NavigateWheel {get;set;}
    internal Func<PixelPoint,PixelPoint,bool>? NavigatePan {get;set;}
    internal Func<int,int,byte,WindowsScreenColor.Sample?>? InAppSampler {get;set;}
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
        Cursor=Avalonia.Input.Cursor.Default;

    }
    public void Begin(IPointer pointer,PixelPoint? anchor=null)
    {
        if(IsSampling)return;
        _before=_sample;_pointer=pointer;_latched=anchor is null;_rearming=false;++_generation;
        if(anchor is {} p)_anchor=p;
        pointer.Capture(this);
        if(!ReferenceEquals(pointer.Captured,this)){Fail(new InvalidOperationException("Could not capture mouse for screen sampling."));return;}
        Focus();
        try
        {
            Cursor=_eyedropperCursor??=CreateEyedropperCursor();SamplingChanged?.Invoke(true);
            _capture=ScreenColorCapture.Create(InAppSampler);
            if(anchor is {} screen)_sample=_capture.SampleAt(screen.X,screen.Y,Transparency);
            else _sample=_capture.SampleAtCursor(Transparency);
            UpdateBitmap();
        }
        catch(Exception error){Fail(error);}
    }
    private void Sample(PixelPoint position,bool force=false)
    {
        if(!IsSampling||_capture is null)return;
        if(!force&&_sample is {} old&&old.X==position.X&&old.Y==position.Y)return;
        try{_sample=_capture.SampleAt(position.X,position.Y,Transparency);UpdateBitmap();}
        catch(Exception e){Fail(e);}
    }
    private void UpdateBitmap()
    {
        if(_sample is {} sample)
        {
            _bitmap??=new WriteableBitmap(new PixelSize(56,56),new Vector(96,96),PixelFormat.Bgra8888,AlphaFormat.Opaque);
            using var buffer=_bitmap.Lock();
            // Expand each source pixel into an 8x8 square without filtering.
            // Paint the reusable bitmap once, rather than 49 separate brushes.
            for(var y=0;y<7;y++)
            {
                for(var x=0;x<7;x++)
                {
                    var c=sample.Pixels[y*7+x];
                    Array.Fill(_expanded,unchecked((int)0xFF000000)|(c.Red<<16)|(c.Green<<8)|c.Blue,y*8*56+x*8,8);
                }
                for(var dy=1;dy<8;dy++)Array.Copy(_expanded,y*8*56,_expanded,(y*8+dy)*56,56);
            }
            if(buffer.RowBytes==56*4)Marshal.Copy(_expanded,0,buffer.Address,_expanded.Length);
            else for(var y=0;y<56;y++)Marshal.Copy(_expanded,y*56,buffer.Address+y*buffer.RowBytes,56);
        }
        InvalidateVisual();
    }
    private void Fail(Exception error){Cancel();SamplingFailed?.Invoke(error);}
    private void End(bool retain)
    {
        var pointer=_pointer;if(pointer is null)return;
        _pointer=null;_latched=false;_rearming=false;_navigationLast=null;++_generation;
        Cursor=Avalonia.Input.Cursor.Default;
        _capture?.Dispose();_capture=null;
        if(!retain)_sample=_before;
        _before=null;
        if(ReferenceEquals(pointer.Captured,this))pointer.Capture(null);
        SamplingChanged?.Invoke(false);UpdateBitmap();
    }
    public void Cancel()=>End(false);
    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Black,new Rect(Bounds.Size));
        if(_sample is not null)
        {
            if(_bitmap is not null)context.DrawImage(_bitmap,new Rect(1,1,56,56));
            context.DrawRectangle(null,new Pen(Brushes.Black,3),new Rect(25,25,8,8));context.DrawRectangle(null,new Pen(Brushes.White,1),new Rect(25,25,8,8));
        }
        context.DrawRectangle(null,new Pen(IsSampling?Brushes.Yellow:Brushes.Gray,1),new Rect(0.5,0.5,57,57));
    }
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        base.OnPointerPressed(e);
        if(IsSampling&&e.GetCurrentPoint(this).Properties.IsMiddleButtonPressed)
        {
            var panPoint=this.PointToScreen(e.GetPosition(this));
            if(NavigatePan?.Invoke(panPoint,panPoint)==true){_navigationLast=panPoint;Cursor=_panCursor??=new Cursor(StandardCursorType.SizeAll);e.Handled=true;return;}
        }
        if(e.GetCurrentPoint(this).Properties.IsRightButtonPressed){Cancel();e.Handled=true;return;}
        if(!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)return;
        if(IsSampling){e.Handled=true;return;}
        var p=e.GetPosition(this);if(_sample is {} sample&&p.X>=1&&p.Y>=1&&p.X<57&&p.Y<57)ColorPicked?.Invoke(sample.Pixels[Math.Clamp((int)((p.Y-1)/8),0,6)*7+Math.Clamp((int)((p.X-1)/8),0,6)] with{Transparency=Transparency});e.Handled=true;
    }
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        base.OnPointerMoved(e);if(!IsSampling||!ReferenceEquals(e.Pointer,_pointer))return;
        var p=this.PointToScreen(e.GetPosition(this));
        if(_navigationLast is {} last&&e.GetCurrentPoint(this).Properties.IsMiddleButtonPressed)
        {
            NavigatePan?.Invoke(last,p);_navigationLast=p;RefreshAfterNavigation(p);e.Handled=true;return;
        }
        Sample(p);
    }
    protected override void OnPointerWheelChanged(PointerWheelEventArgs e)
    {
        base.OnPointerWheelChanged(e);
        if(!IsSampling)return;
        var p=this.PointToScreen(e.GetPosition(this));
        if(NavigateWheel?.Invoke(p,e.Delta,e.KeyModifiers)==true){RefreshAfterNavigation(p);e.Handled=true;}
    }
    private void RefreshAfterNavigation(PixelPoint point)
    {
        var generation=_generation;
        Dispatcher.UIThread.Post(()=>{if(generation==_generation&&IsSampling)Sample(point,true);},DispatcherPriority.Background);
    }
    private static Cursor CreateEyedropperCursor()
    {
        // 32-pixel pipette, dark outline and light body. Tip is the hotspot.
        using var bitmap=new WriteableBitmap(new PixelSize(32,32),new Vector(96,96),PixelFormat.Bgra8888,AlphaFormat.Premul);
        var pixels=new int[32*32];
        double Distance(double x,double y,double ax,double ay,double bx,double by)
        {
            var dx=bx-ax;var dy=by-ay;
            var t=Math.Clamp(((x-ax)*dx+(y-ay)*dy)/(dx*dx+dy*dy),0,1);
            return Math.Sqrt(Math.Pow(x-ax-t*dx,2)+Math.Pow(y-ay-t*dy,2));
        }
        for(var y=0;y<32;y++)for(var x=0;x<32;x++)
        {
            var tube=Distance(x,y,3,28,21,10);
            var bulb=Distance(x,y,19,12,26,5);
            if(tube<=3.4||bulb<=5.4)pixels[y*32+x]=unchecked((int)0xff181818);
            if(tube<=1.9||bulb<=3.8)pixels[y*32+x]=unchecked((int)0xfff4f4f4);
        }
        using(var buffer=bitmap.Lock())for(var y=0;y<32;y++)Marshal.Copy(pixels,y*32,buffer.Address+y*buffer.RowBytes,32);
        return new Cursor(bitmap,new PixelPoint(3,28));
    }
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
        if(IsSampling&&_navigationLast is not null&&e.InitialPressMouseButton==MouseButton.Middle){_navigationLast=null;Cursor=_eyedropperCursor;e.Handled=true;return;}
        if(!IsSampling||!ReferenceEquals(e.Pointer,_pointer)||e.InitialPressMouseButton!=MouseButton.Left)return;
        e.Handled=true;
        var p=this.PointToScreen(e.GetPosition(this));
        try{_sample=_capture!.SampleAt(p.X,p.Y,Transparency);UpdateBitmap();}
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
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e){Cancel();_bitmap?.Dispose();_bitmap=null;_eyedropperCursor?.Dispose();_eyedropperCursor=null;_panCursor?.Dispose();_panCursor=null;base.OnDetachedFromVisualTree(e);}
}
