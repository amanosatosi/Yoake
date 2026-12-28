using System.ComponentModel;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Yoake.Core.Media;
using Yoake.UI.ViewModels;

namespace Yoake.UI.Controls;

public sealed class VideoFrameSlider : Control
{
    public static readonly StyledProperty<MainWindowViewModel?> ModelProperty=AvaloniaProperty.Register<VideoFrameSlider,MainWindowViewModel?>(nameof(Model));
    public MainWindowViewModel? Model{get=>GetValue(ModelProperty);set=>SetValue(ModelProperty,value);}
    private bool _drag,_resume;
    private IPointer? _capture;
    public int RenderedKeyframeMarks {get;private set;}
    public int KeyframeCount=>Model?.Keyframes.Count??0;
    public VideoFrameSlider(){Focusable=true;MinHeight=25;ToolTip.SetTip(this,"Seek by frame · Shift+click: nearest keyframe · Wheel: frames · Shift+wheel: keyframes");}
    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs e)
    {
        base.OnPropertyChanged(e);if(e.Property==ModelProperty){if(e.OldValue is MainWindowViewModel old)old.PropertyChanged-=Changed;if(Model is {} model)model.PropertyChanged+=Changed;}InvalidateVisual();
    }
    private void Changed(object? sender,PropertyChangedEventArgs e){if(e.PropertyName is nameof(MainWindowViewModel.Events) or nameof(MainWindowViewModel.VideoSourcePath))CancelInput();InvalidateVisual();}
    private double X(int frame)=>5+frame/(double)Math.Max(1,(Model?.FrameTimes.Count??1)-1)*Math.Max(1,Bounds.Width-10);
    public int FrameAt(double x,bool snap)
    {
        var frame=(int)Math.Round(Math.Clamp((x-5)/Math.Max(1,Bounds.Width-10),0,1)*Math.Max(0,(Model?.FrameTimes.Count??1)-1));
        return snap?FrameNavigation.NearestKeyframe(Model?.Keyframes??Array.Empty<int>(),frame):frame;
    }
    public override void Render(DrawingContext context)
    {
        context.FillRectangle(Brushes.Transparent,new Rect(Bounds.Size));
        IBrush Resource(string key,IBrush fallback)=>this.TryFindResource(key,ActualThemeVariant,out var value)&&value is IBrush brush?brush:fallback;
        var accent=Resource("TabAccentBrush",Brushes.Orange);
        var border=Resource("DividerBrush",Brushes.Gray);
        var track=Resource("AppBackgroundBrush",Brushes.Black);
        var foreground=Resource("IconForegroundBrush",Brushes.White);
        var width=Math.Max(1,Bounds.Width-10);
        var top=9d;var bottom=Math.Max(top+2,Bounds.Height-7);
        context.DrawRectangle(track,new Pen(border,1),new Rect(5,top,width,bottom-top));
        RenderedKeyframeMarks=0;
        if(Model is not {} model||model.FrameTimes.Count==0)return;
        var scale=TopLevel.GetTopLevel(this)?.RenderScaling??1;
        var pixels=new HashSet<int>();var mark=new Pen(foreground,1/scale);
        if(model.VideoSliderKeyframes)foreach(var key in model.Keyframes)
        {
            var pixel=(int)Math.Floor(X(key)*scale);
            if(!pixels.Add(pixel))continue;
            var x=(pixel+.5)/scale;RenderedKeyframeMarks++;
            using(context.PushOpacity(.43))context.DrawLine(mark,new(x,2),new(x,top-1));
        }
        var cursor=X(model.CurrentFrame);
        var pointer=new StreamGeometry();
        using(var g=pointer.Open()){g.BeginFigure(new(cursor,top-3),true);g.LineTo(new(cursor-4,top+2));g.LineTo(new(cursor-4,bottom+4));g.LineTo(new(cursor+4,bottom+4));g.LineTo(new(cursor+4,top+2));g.EndFigure(true);}
        context.DrawGeometry(track,new Pen(accent,1),pointer);
        context.DrawRectangle(accent,null,new Rect(cursor-3,bottom,6,3));
        if(IsFocused)context.DrawRectangle(null,new Pen(border,1),new Rect(Bounds.Size).Deflate(1));
    }
    private void Seek(double x,KeyModifiers modifiers){if(Model is {} model)_=model.Registry.InvokeAsync("video/seek/frame",new(),FrameAt(x,modifiers.HasFlag(KeyModifiers.Shift)));}
    protected override void OnPointerPressed(PointerPressedEventArgs e){base.OnPointerPressed(e);if(!e.GetCurrentPoint(this).Properties.IsLeftButtonPressed)return;Focus();_resume=Model?.IsPlaying==true;Model?.StopPlayback();_drag=true;_capture=e.Pointer;e.Pointer.Capture(this);Seek(e.GetPosition(this).X,e.KeyModifiers);e.Handled=true;}
    protected override void OnPointerMoved(PointerEventArgs e){base.OnPointerMoved(e);if(_drag)Seek(e.GetPosition(this).X,e.KeyModifiers);}
    protected override void OnPointerReleased(PointerReleasedEventArgs e){base.OnPointerReleased(e);if(!_drag)return;var resume=_resume;CancelInput();if(resume&&Model is {} model)_=model.Registry.InvokeAsync("video/play",new());e.Handled=true;}
    public void CancelInput(){_drag=false;_resume=false;var pointer=_capture;_capture=null;pointer?.Capture(null);}
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e){base.OnPointerCaptureLost(e);_drag=false;_resume=false;_capture=null;}
    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e){CancelInput();base.OnDetachedFromVisualTree(e);}
    protected override void OnPointerWheelChanged(PointerWheelEventArgs e){base.OnPointerWheelChanged(e);if(Model is not {} model)return;var next=e.Delta.Y<0;_=model.Registry.InvokeAsync(e.KeyModifiers.HasFlag(KeyModifiers.Shift)?next?"video/frame/next-keyframe":"video/frame/previous-keyframe":next?"video/frame/next":"video/frame/previous",new());e.Handled=true;}
}
