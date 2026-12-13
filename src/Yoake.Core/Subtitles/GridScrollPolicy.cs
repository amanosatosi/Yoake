namespace Yoake.Core.Subtitles;

public static class GridScrollPolicy
{
    // A real last row can occupy the first visible position; no phantom rows.
    public static double TrailingSpace(double viewport,double lastRowHeight)
        => double.IsFinite(viewport)&&double.IsFinite(lastRowHeight)&&lastRowHeight>0
            ? Math.Max(0,viewport-lastRowHeight):0;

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
