using Yoake.Core.Subtitles;
using Yoake.Core.Settings;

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
    public void CachePreferenceHasBoundedDefault()
    {
        Assert.Equal(64,new EditorPreferences().VideoFrameCacheMiB);
        Assert.Equal(0,(new EditorPreferences{VideoFrameCacheMiB=-1}).Normalize().VideoFrameCacheMiB);
        Assert.Equal(1024,(new EditorPreferences{VideoFrameCacheMiB=9999}).Normalize().VideoFrameCacheMiB);
    }
}
