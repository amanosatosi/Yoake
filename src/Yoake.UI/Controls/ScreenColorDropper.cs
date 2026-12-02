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
    private WindowsScreenColor.CaptureSession? _capture;
    private WriteableBitmap? _bitmap;
    private readonly int[] _expanded=new int[56*56];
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

    }
    public void Begin(IPointer pointer,PixelPoint? anchor=null)
    {
        if(IsSampling)return;
        _before=_sample;_pointer=pointer;_latched=anchor is null;_rearming=false;++_generation;
        if(anchor is {} p)_anchor=p;
        pointer.Capture(this);
        if(!ReferenceEquals(pointer.Captured,this)){Fail(new InvalidOperationException("Could not capture mouse for screen sampling."));return;}
        Focus();SamplingChanged?.Invoke(true);
        try
        {
            _capture=new WindowsScreenColor.CaptureSession();
            if(anchor is {} screen)_sample=_capture.SampleAt(screen.X,screen.Y,Transparency);
            else _sample=_capture.SampleAtCursor(Transparency);
            UpdateBitmap();
        }
        catch(Exception error){Fail(error);}
    }
    private void Sample(PixelPoint position)
    {
        if(!IsSampling||_capture is null)return;
        if(_sample is {} old&&old.X==position.X&&old.Y==position.Y)return;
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
        _pointer=null;_latched=false;_rearming=false;++_generation;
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
    protected override void OnPointerMoved(PointerEventArgs e){base.OnPointerMoved(e);if(IsSampling&&ReferenceEquals(e.Pointer,_pointer))Sample(this.PointToScreen(e.GetPosition(this)));}
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        base.OnPointerReleased(e);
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
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e){Cancel();_bitmap?.Dispose();_bitmap=null;base.OnDetachedFromVisualTree(e);}
}
