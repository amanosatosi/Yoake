using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using Yoake.Core.Subtitles;
using Yoake.UI.ViewModels;

namespace Yoake.UI.VisualTools;

public readonly record struct VisualPointer(Point Screen,AssPoint Script,KeyModifiers Modifiers,int ClickCount=0)
{
    public bool Shift=>Modifiers.HasFlag(KeyModifiers.Shift);
    public bool Ctrl=>Modifiers.HasFlag(KeyModifiers.Control);
    public bool Alt=>Modifiers.HasFlag(KeyModifiers.Alt);
}
public sealed class VisualToolContext(MainWindowViewModel model,Rect video,IReadOnlyList<VisualLine> lines)
{
    public MainWindowViewModel Model {get;}=model;
    public Rect Video {get;}=video;
    public IReadOnlyList<VisualLine> Lines {get;}=lines;
    public VisualLine? Active=>Lines.FirstOrDefault(l=>l.Active);
    private readonly Yoake.Core.Media.VideoPresentation _transform=new(video.X,video.Y,video.Width,video.Height);
    private readonly (double Width,double Height) _scriptSize=model.ScriptSize;
    public Point Screen(AssPoint point){var mapped=_transform.FromScript(point,_scriptSize.Width,_scriptSize.Height);return new(mapped.X,mapped.Y);}
    public AssPoint Script(Point point)=>_transform.ToScript(point.X,point.Y,_scriptSize.Width,_scriptSize.Height);
    public bool Near(AssPoint point,Point pointer,double? radius=null)=>Distance(Screen(point),pointer)<=(radius??(Model.VisualHandleSize/2d+5));
    public static double Distance(Point a,Point b)=>Math.Sqrt((a.X-b.X)*(a.X-b.X)+(a.Y-b.Y)*(a.Y-b.Y));
    public double ScriptDistance(double dip)=>dip*Model.ScriptSize.Width/Math.Max(1,Video.Width);
    public bool Begin(string name){if(Active is null)return false;Model.StopPlayback();return Model.BeginGesture(name);}
    public void Apply(Func<VisualLine,string> edit)=>Model.UpdateVisualGesture(edit);
}
public interface IVisualTool
{
    void Render(VisualCanvas canvas);
    bool Press(VisualToolContext context,VisualPointer pointer);
    void Move(VisualToolContext context,VisualPointer pointer);
    void Release(VisualToolContext context,VisualPointer pointer);
    void Cancel();
    StandardCursorType Cursor(VisualToolContext? context,VisualPointer pointer);
}
public abstract class VisualTool : IVisualTool
{
    protected VisualPointer Anchor;
    protected VisualLine? Initial;
    public abstract void Render(VisualCanvas canvas);
    public abstract bool Press(VisualToolContext context,VisualPointer pointer);
    public abstract void Move(VisualToolContext context,VisualPointer pointer);
    public virtual void Release(VisualToolContext context,VisualPointer pointer){Move(context,pointer);}
    public virtual void Cancel(){Initial=null;}
    public virtual StandardCursorType Cursor(VisualToolContext? context,VisualPointer pointer)=>StandardCursorType.Cross;
    protected bool Begin(VisualToolContext context,VisualPointer pointer,string name){var initial=context.Active;if(!context.Begin(name))return false;Anchor=pointer;Initial=initial;return true;}
    protected AssPoint Delta(VisualPointer pointer)=>pointer.Shift?VisualGeometry.Axis(VisualGeometry.Subtract(pointer.Script,Anchor.Script)):VisualGeometry.Subtract(pointer.Script,Anchor.Script);
}
public enum HandleShape {Square,Circle,Triangle}
public sealed class VisualCanvas(DrawingContext drawing,VisualToolContext context,VisualPointer pointer,bool inside)
{
    private static readonly Pen Outline=new(Brushes.Black,3);
    public VisualToolContext Context {get;}=context;
    public VisualPointer Pointer {get;}=pointer;
    public bool Inside {get;}=inside;
    public IBrush Primary {get;init;}=Brushes.Orange;
    public IBrush Detail {get;init;}=Brushes.DeepSkyBlue;
    public IBrush Warning {get;init;}=Brushes.IndianRed;
    public IBrush Shade {get;init;}=new SolidColorBrush(Color.FromArgb(105,0,0,0));
    public int HandleCount {get;private set;}
    public Point Screen(AssPoint p)=>Context.Screen(p);
    public void Line(AssPoint a,AssPoint b,IBrush? color=null,bool dashed=false)=>ScreenLine(Screen(a),Screen(b),color,dashed);
    public void ScreenLine(Point a,Point b,IBrush? color=null,bool dashed=false)
    {
        drawing.DrawLine(Outline,a,b);drawing.DrawLine(new Pen(color??Primary,1.25,dashed?DashStyle.Dash:null),a,b);
    }
    public void Handle(AssPoint p,HandleShape shape=HandleShape.Square,bool selected=false,bool primary=true)
    {
        HandleCount++;var point=Screen(p);var hover=Context.Near(p,Pointer.Screen);var brush=hover?Warning:selected?Warning:primary?Primary:Detail;
        var size = Context.Model.VisualHandleSize;
        var half = size * .5;
        if(shape==HandleShape.Circle){drawing.DrawEllipse(Brushes.Black,new Pen(brush,1.5),point,half,half);return;}
        if(shape==HandleShape.Triangle)
        {
            var tip = half * 1.25;
            var path=new StreamGeometry();using(var g=path.Open()){g.BeginFigure(point+new Vector(0,-tip),true);g.LineTo(point+new Vector(tip,half));g.LineTo(point+new Vector(-tip,half));g.EndFigure(true);}drawing.DrawGeometry(Brushes.Black,new Pen(brush,1.5),path);return;
        }
        drawing.DrawRectangle(Brushes.Black,new Pen(brush,1.5),new Rect(point-new Vector(half,half),new Size(size,size)));
    }
    // Position tools have a separate visual language; vector and other
    // geometry tools keep their existing compact editing handles.
    public double PositionHandleRadius=>Context.Model.VisualHandleSize*.75+3;
    public void PositionHandle(AssPoint p,HandleShape shape,bool selected=false)
    {
        HandleCount++;
        var point=Screen(p);var half=Context.Model.VisualHandleSize*.75;
        var fill=Inside&&Context.Near(p,Pointer.Screen,PositionHandleRadius)?Brushes.LightGoldenrodYellow:selected?Warning:Primary;
        Geometry geometry;
        (Point A,Point B)[] arms;
        if(shape==HandleShape.Triangle)
        {
            var path=new StreamGeometry();
            using(var g=path.Open())
            {
                g.BeginFigure(point+new Vector(-half*1.5,-half),true);
                g.LineTo(point+new Vector(half*1.5,-half));
                g.LineTo(point+new Vector(0,half*5/3));g.EndFigure(true);
            }
            geometry=path;
            arms=[(point,point+new Vector(0,-half*8/3)),
                  (point,point+new Vector(-half*7/3,half*4/3)),
                  (point,point+new Vector(half*7/3,half*4/3))];
        }
        else
        {
            var bounds=new Rect(point-new Vector(half,half),new Size(2*half,2*half));
            geometry=shape==HandleShape.Circle?new EllipseGeometry(bounds):new RectangleGeometry(bounds);
            arms=[(point-new Vector(half*2,0),point+new Vector(half*2,0)),
                  (point-new Vector(0,half*2),point+new Vector(0,half*2))];
        }
        using(drawing.PushOpacity(.3))drawing.DrawGeometry(fill,null,geometry);
        drawing.DrawGeometry(null,Outline,geometry);
        foreach(var (a,b) in arms)drawing.DrawLine(Outline,a,b);
        var pen=new Pen(Primary,1);
        drawing.DrawGeometry(null,pen,geometry);
        foreach(var (a,b) in arms)drawing.DrawLine(pen,a,b);
    }
    public void PositionIndicator(AssPoint p)
    {
        HandleCount++;
        var half=Context.Model.VisualHandleSize*.375;
        drawing.DrawEllipse(null,Outline,Screen(p),half,half);
        drawing.DrawEllipse(null,new Pen(Detail,1),Screen(p),half,half);
    }
    public void PositionConnector(AssPoint a,AssPoint b,bool arrow)
    {
        var start=Screen(a);var end=Screen(b);var d=new Vector(end.X-start.X,end.Y-start.Y);
        var gap=Context.Model.VisualHandleSize*.75+4;
        var head=arrow?10d:0d;
        if(d.Length<=2*gap+head)return;
        d/=d.Length;start+=d*gap;end-=d*gap;
        var shaftEnd=end-d*head;
        ScreenLine(start,shaftEnd,arrow?Primary:Detail,!arrow);
        if(!arrow)return;
        var normal=new Vector(-d.Y,d.X)*4;
        var path=new StreamGeometry();
        using(var g=path.Open())
        {
            g.BeginFigure(end,true);g.LineTo(shaftEnd+normal);g.LineTo(shaftEnd-normal);g.EndFigure(true);
        }
        drawing.DrawGeometry(Primary,new Pen(Brushes.Black,1),path);
    }
    public void Ring(AssPoint origin,double radius)
    {
        var point=Screen(origin);drawing.DrawEllipse(null,Outline,point,radius,radius);drawing.DrawEllipse(null,new Pen(Primary,1.25),point,radius,radius);
    }
    public void Arrow(AssPoint a,AssPoint b)
    {
        Line(a,b);var start=Screen(a);var end=Screen(b);var d=new Vector(end.X-start.X,end.Y-start.Y);if(d.Length<12)return;d/=d.Length;var perp=new Vector(-d.Y,d.X);
        ScreenLine(end,end-d*9+perp*4);ScreenLine(end,end-d*9-perp*4);
    }
    public void Label(string text,Point point)
    {
        var label=new FormattedText(text,System.Globalization.CultureInfo.InvariantCulture,FlowDirection.LeftToRight,Typeface.Default,11,Brushes.White);
        var area=Context.Video;point=new(Math.Clamp(point.X,area.Left,Math.Max(area.Left,area.Right-label.Width-6)),Math.Clamp(point.Y,area.Top,Math.Max(area.Top,area.Bottom-label.Height-4)));
        drawing.FillRectangle(Brushes.Black,new Rect(point-new Vector(2,1),new Size(label.Width+4,label.Height+2)));drawing.DrawText(label,point);
    }
    public void Rectangle(AssPoint a,AssPoint b,bool inverse,bool shade=true)
    {
        var rect=new Rect(Screen(a),Screen(b));if(shade)ShadeGeometry(new RectangleGeometry(rect),inverse);
        drawing.DrawRectangle(null,Outline,rect);drawing.DrawRectangle(null,new Pen(Primary,1.25),rect);
    }
    public void ShadeGeometry(Geometry geometry,bool inverse)=>drawing.DrawGeometry(Shade,null,inverse?geometry:new CombinedGeometry(GeometryCombineMode.Exclude,new RectangleGeometry(Context.Video),geometry));
    public void Path(Geometry geometry,IBrush? color=null){drawing.DrawGeometry(null,Outline,geometry);drawing.DrawGeometry(null,new Pen(color??Primary,1.25),geometry);}
}
