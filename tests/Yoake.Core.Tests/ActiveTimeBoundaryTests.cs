using Yoake.Core.Subtitles;
using Yoake.Core.Settings;
using Yoake.Core.Media;

namespace Yoake.Core.Tests;

public sealed class ActiveTimeBoundaryTests
{
    [Fact]
    public void ForwardBackwardAndEditedBoundariesMatchHalfOpenTiming()
    {
        var doc=AssDocument.Parse("""
[Events]
Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text
Dialogue: 0,0:00:01.00,0:00:02.00,Default,,0,0,0,,A
Dialogue: 0,0:00:01.50,0:00:03.00,Default,,0,0,0,,B
Comment: 0,0:00:00.00,0:00:09.00,Default,,0,0,0,,C
Dialogue: 0,0:00:02.00,0:00:02.00,Default,,0,0,0,,D
""");
        void Check(long time)
        {
            doc.UpdateActiveTime(time);
            Assert.All(doc.Events,line=>Assert.Equal(!line.IsComment&&line.StartMilliseconds is {} start&&
                line.EndMilliseconds is {} end&&time>=start&&time<end,line.IsActive));
        }
        foreach(var time in new long[]{0,1000,1499,1500,1999,2000,2999,3000,1500,0,2000})Check(time);
        doc.Events[0].End="0:00:04.00";Check(2000);Assert.True(doc.Events[0].IsActive);
        doc.Events[0].Start="0:00:05.00";Check(2000);Assert.False(doc.Events[0].IsActive);
    }

    [Fact]
    public void VfrHighlightFollowsFramesAndPendingTimingWithoutChangingSource()
    {
        var doc=AssDocument.Parse("""
[Events]
Format: Layer, Start, End, Style, Name, MarginL, MarginR, MarginV, Effect, Text
Dialogue: 0,0:00:00.04,0:00:00.10,Default,,0,0,0,,A
Dialogue: 0,0:00:00.10,0:00:00.20,Default,,0,0,0,,B
Comment: 0,0:00:00.00,0:00:00.20,Default,,0,0,0,,C
""");
        var map=new FrameTiming(new double[]{0,.0396,.078,.1,.17,.21},25);
        var source=doc.Serialize();
        foreach(var frame in new[]{0,1,2,3,4,5,2,1,0})
        {
            doc.UpdateActiveFrame(frame,map);
            Assert.All(doc.Events,line=>Assert.Equal(!line.IsComment&&
                map.FrameAtMilliseconds(line.StartMilliseconds!.Value,FrameTimeKind.Start)<=frame&&
                map.FrameAtMilliseconds(line.EndMilliseconds!.Value,FrameTimeKind.End)>=frame,line.IsActive));
        }
        var first=doc.Events[0];
        doc.UpdateActiveFrame(4,map,first,100,200);Assert.True(first.IsActive);
        doc.UpdateActiveFrame(4,map);Assert.False(first.IsActive);
        doc.UpdateActiveFrame(4,map,first,100,200);
        doc.UpdateActiveFrame(1,map,doc.Events[1],100,200);Assert.True(first.IsActive);
        Assert.Equal(source,doc.Serialize());
        doc.UpdateActiveTime(100);Assert.False(first.IsActive);Assert.True(doc.Events[1].IsActive);
    }

    [Theory]
    [InlineData(0,120,1000,20,3,0)]
    [InlineData(0,120,1000,20,4,20)]
    [InlineData(20,120,1000,20,5,40)]
    [InlineData(80,120,1000,20,4,60)]
    [InlineData(0,120,200,20,9,80)]
    [InlineData(0,20,200,20,3,60)]
    public void ScrollDestinationKeepsContextInOneMove(double offset,double viewport,double extent,double rowHeight,int row,double expected)
        =>Assert.Equal(expected,GridScrollPolicy.TargetOffset(offset,viewport,extent,rowHeight,row));

    [Fact]
    public void CachePreferenceHasBoundedDefault()
    {
        Assert.Equal(64,new EditorPreferences().VideoFrameCacheMiB);
        Assert.Equal(0,(new EditorPreferences{VideoFrameCacheMiB=-1}).Normalize().VideoFrameCacheMiB);
        Assert.Equal(1024,(new EditorPreferences{VideoFrameCacheMiB=9999}).Normalize().VideoFrameCacheMiB);
    }
}
