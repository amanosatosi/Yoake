using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using Yoake.Core.Subtitles;
using Yoake.UI.ViewModels;

namespace Yoake.UI.VisualTools;

public sealed class CrosshairTool : VisualTool
{
    private VisualPointer? _pending;
    public override void Render(VisualCanvas c)
    {
        if(!c.Inside)return;var p=c.Pointer.Screen;var area=c.Context.Video;
        c.ScreenLine(new(area.Left,p.Y),new(area.Right,p.Y),Brushes.White);c.ScreenLine(new(p.X,area.Top),new(p.X,area.Bottom),Brushes.White);
        c.Label(FormattableString.Invariant($"{c.Pointer.Script.X:0.##}, {c.Pointer.Script.Y:0.##}"),p+new Vector(p.X>area.Center.X?-95:8,p.Y>area.Center.Y?-22:8));
    }
    public override bool Press(VisualToolContext c,VisualPointer p)
    {
        if(c.Active is not {} active)return false;
        if(p.ClickCount==2)
        {
            _pending=null;
            if(!Begin(c,p,"Quick position selection"))return false;
            var delta=VisualGeometry.Subtract(p.Script,active.Position);
            c.Apply(l=>AssVisualTags.ShiftPosition(l.Text,l.DefaultPosition,delta));
            c.Model.EndGesture();return false;
        }
        // Capture a potential drag without committing a draft or creating
        // history for an ordinary click.
        _pending=p;
        return true;
    }
    public override void Move(VisualToolContext c,VisualPointer p)
    {
        if(Initial is null)
        {
            if(_pending is not {} press||VisualToolContext.Distance(press.Screen,p.Screen)<3)return;
            _pending=null;
            if(!Begin(c,press,"Quick position drag"))return;
        }
        var delta=Delta(p);
        c.Apply(l=>delta==default?l.Text:AssVisualTags.ShiftPosition(l.Text,l.DefaultPosition,delta));
    }
    public override void Cancel(){_pending=null;base.Cancel();}
}

public sealed class PositionTool : VisualTool
{
    private int _feature;
    private AssPoint? _rectangleEnd;
    private (AssEvent Line,string Text,AssPoint Point,AssPoint Position,double Time,int Provider)? _sample;

    public bool HasPendingSample=>_sample is not null;

    public bool CancelSample()
    {
        var pending = _sample is not null;
        _sample = null;
        return pending;
    }

    private bool Track(VisualToolContext context,VisualPointer pointer)
    {
        if (context.Active is not {} line) return false;
        if (_sample is not {} sample || !ReferenceEquals(sample.Line,line.Line) ||
            sample.Provider != context.Model.VideoProviderRevision || sample.Text != line.Text)
        {
            _sample = (line.Line,line.Text,pointer.Script,line.Position,line.RelativeTime,context.Model.VideoProviderRevision);
            return false;
        }
        if (sample.Time == line.RelativeTime) return false;
        CancelSample();
        if (!Begin(context,pointer,"Track movement between frames")) return false;
        var destination = VisualGeometry.Add(sample.Position,VisualGeometry.Subtract(pointer.Script,sample.Point));
        var movement = sample.Time < line.RelativeTime
            ? new AssMove(sample.Position,destination,sample.Time,line.RelativeTime)
            : new AssMove(destination,sample.Position,line.RelativeTime,sample.Time);
        context.Apply(l => ReferenceEquals(l.Line,line.Line) ? AssVisualTags.SetTrackedMove(l.Text,movement) : l.Text);
        context.Model.EndGesture();
        return false;
    }
    private static IEnumerable<(int Id,AssPoint Point)> Features(VisualLine l)
    {
        yield return(0,AssVisualTags.Move(l.Text)?.Start??l.Position);
        if(AssVisualTags.Move(l.Text) is {} move)yield return(1,move.End);
        if(AssVisualTags.Origin(l.Text) is {} origin)yield return(2,origin);
    }
    public override void Render(VisualCanvas c)
    {
        if(c.Context.Model.PositionMode=="Two frames" && _sample is {} sample &&
            c.Context.Active is {} active && ReferenceEquals(active.Line,sample.Line) && active.Text==sample.Text)
        {
            c.PositionHandle(sample.Point,HandleShape.Square,true);
            if(c.Inside)c.PositionConnector(sample.Point,c.Pointer.Script,true);
        }
        if(_rectangleEnd is {} end)c.Rectangle(Anchor.Script,end,false,false);
        foreach(var l in c.Context.Lines)
        {
            if(AssVisualTags.Move(l.Text) is {} move)
            {
                c.PositionConnector(move.Start,move.End,true);
                if(!c.Context.Near(move.Start,c.Screen(l.Position),c.PositionHandleRadius)&&
                   !c.Context.Near(move.End,c.Screen(l.Position),c.PositionHandleRadius))
                    c.PositionIndicator(l.Position);
            }
            if(AssVisualTags.Origin(l.Text) is {} origin)c.PositionConnector(l.Position,origin,false);
            foreach(var f in Features(l))
                c.PositionHandle(f.Point,f.Id==2?HandleShape.Triangle:f.Id==1?HandleShape.Circle:HandleShape.Square,
                    l.Active&&(Initial is not null?f.Id==_feature:f.Id==0));
        }
    }
    public override bool Press(VisualToolContext c,VisualPointer p)
    {
        if(c.Model.PositionMode=="Two frames")return Track(c,p);
        if(c.Model.PositionMode=="Rectangle")return Begin(c,p,"Place subtitle at rectangle alignment");
        if(c.Model.PositionMode=="Origin"){_feature=2;return Begin(c,p,"Move subtitle origins");}
        if(p.ClickCount==2)return new CrosshairTool().Press(c,p);
        _feature=p.Alt?2:-1;
        if(!p.Alt)foreach(var l in c.Lines.OrderByDescending(l=>l.Active))foreach(var f in Features(l).Reverse())if(c.Near(f.Point,p.Screen,c.Model.VisualHandleSize*.75+3))
        {
            _feature=f.Id;
            if(!ReferenceEquals(l.Line,c.Model.SelectedEvent))
            {
                if(!c.Model.SelectVisualLine(l.Line))return false;
                c=new(c.Model,c.Video,c.Model.VisibleVisualLines(true));
            }
            goto found;
        }
        found:
        if(_feature<0)return false;return Begin(c,p,_feature==2?"Move subtitle origins":"Position / movement endpoints");
    }
    public override void Move(VisualToolContext c,VisualPointer p)
    {
        if(Initial is not {} initial)return;
        if(c.Model.PositionMode=="Rectangle")
        {
            _rectangleEnd=p.Script;
            var box=new AssBox(Math.Min(p.Script.X,Anchor.Script.X),Math.Min(p.Script.Y,Anchor.Script.Y),
                Math.Abs(p.Script.X-Anchor.Script.X),Math.Abs(p.Script.Y-Anchor.Script.Y));
            if(VisualToolContext.Distance(p.Screen,Anchor.Screen)<2){c.Apply(l=>l.Text);return;}
            var point=box.Map(new(((initial.Alignment-1)%3)/2d,(2-(initial.Alignment-1)/3)/2d));
            var shift=VisualGeometry.Subtract(point,initial.Position);
            c.Apply(l=>AssVisualTags.ShiftPosition(l.Text,l.DefaultPosition,shift));
            return;
        }
        var delta=Delta(p);var feature=_feature;
        if(c.Model.PositionMode is "Horizontal" or "Vertical")
        {
            var full=VisualGeometry.Subtract(p.Script,Anchor.Script);
            delta=c.Model.PositionMode=="Horizontal"?new(full.X,0):new(0,full.Y);
        }
        c.Apply(l=>delta==default?l.Text:feature==2?AssVisualTags.SetOrigin(l.Text,VisualGeometry.Add(l.Origin,delta)):
            AssVisualTags.Move(l.Text) is not null?AssVisualTags.MoveEndpoint(l.Text,feature,delta,l.RelativeTime,l.Duration):
            feature==0?AssVisualTags.SetPosition(l.Text,VisualGeometry.Add(l.Position,delta)):l.Text);
    }
    public override void Cancel()
    {
        base.Cancel();
        _rectangleEnd=null;
    }
    public override StandardCursorType Cursor(VisualToolContext? c,VisualPointer p)=>StandardCursorType.SizeAll;
}
