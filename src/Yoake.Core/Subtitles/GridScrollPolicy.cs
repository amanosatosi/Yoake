namespace Yoake.Core.Subtitles;

public static class GridScrollPolicy
{
    public const int LinesPerWheelNotch = 3;

    // A real last row can occupy the first visible position; no phantom rows.
    public static double TrailingSpace(double viewport,double lastRowHeight)
        => double.IsFinite(viewport)&&double.IsFinite(lastRowHeight)&&lastRowHeight>0
            ? Math.Max(0,viewport-lastRowHeight):0;

    // Aegisub scrolls 3 subtitle rows per mouse wheel notch (or one page minus
    // two rows when Shift is held).
    public static double WheelOffset(double offset,double viewport,double extent,double rowHeight,double deltaY,bool shiftHeld=false)
    {
        if(rowHeight<=0||viewport<=0||deltaY==0||!double.IsFinite(offset+viewport+extent+rowHeight+deltaY))return offset;
        var lines=shiftHeld?Math.Max(1,Math.Floor(viewport/rowHeight)-2):LinesPerWheelNotch;
        var target=offset-deltaY*lines*rowHeight;
        return Math.Clamp(target,0,Math.Max(0,extent-viewport));
    }

    // Aegisub's one-row upper margin and two-row lookahead. Calculate a
    // single destination from the current viewport; no intermediate scroll.
    public static double TargetOffset(double offset,double viewport,double extent,double rowHeight,int row)
    {
        if(rowHeight<=0||viewport<=0||row<0||!double.IsFinite(offset+viewport+extent+rowHeight))return offset;
        var visible=Math.Max(1,(int)Math.Floor(viewport/rowHeight));
        var top=(int)Math.Floor(offset/rowHeight+.001);
        var before=visible>=3?1:0;
        var after=Math.Min(2,Math.Max(0,visible-before-1));
        var target=offset;
        if(row<top+before)target=(row-before)*rowHeight;
        else if(row>top+visible-after-1)target=(row-visible+after+1)*rowHeight;
        return Math.Clamp(target,0,Math.Max(0,extent-viewport));
    }
}
