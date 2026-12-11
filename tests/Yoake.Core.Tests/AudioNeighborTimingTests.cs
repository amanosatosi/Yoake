using Yoake.Core.Audio;
using Yoake.Core.Settings;
using Yoake.Core.Subtitles;

namespace Yoake.Core.Tests;

public sealed class AudioNeighborTimingTests
{
    private static AssEvent[] Rows()=>AssDocument.Parse("[Events]\nFormat: "+string.Join(',',AssDocument.EventFormat)+"\n"+
        "Dialogue: 0,0:00:00.00,0:00:01.00,Default,,0,0,0,,First\n"+
        "Comment: 0,0:00:01.00,0:00:02.00,Default,,0,0,0,,Previous\n"+
        "Dialogue: 0,0:00:02.00,0:00:03.00,Default,,0,0,0,,Active\n"+
        "Dialogue: 0,0:00:03.00,0:00:04.00,Default,,0,0,0,,Next\n").Events.ToArray();

    [Fact] public void DefaultsMatchToshiBanAndExplicitPreferencesSurvive()
    {
        var defaults=new AppSettings().Normalize();
        Assert.Equal(AudioInactiveLineMode.All,defaults.AudioInactiveLines);
        Assert.False(defaults.AudioInactiveComments==true);
        Assert.True(defaults.AudioSnap==true);Assert.Equal(8,defaults.AudioSnapDistance);Assert.Equal(8,defaults.AudioMarkerSensitivity);
        Assert.False((new AppSettings{AudioSnap=false}).Normalize().AudioSnap==true);
        var explicitSettings=new AppSettings{AudioInactiveLines=AudioInactiveLineMode.Previous,AudioInactiveComments=true}.Normalize();
        Assert.Equal(AudioInactiveLineMode.Previous,explicitSettings.AudioInactiveLines);
        Assert.True(explicitSettings.AudioInactiveComments==true);
    }

    [Fact] public void PreviousAndNextModesUseCommentFilterAndExcludeAlreadySelectedRows()
    {
        var rows=Rows();var active=rows[2];var selected=new HashSet<AssEvent>{active};
        Assert.Equal(new[]{rows[1]},AudioNeighborTiming.Inactive(rows,active,selected,AudioInactiveLineMode.Previous,true));
        Assert.Equal(new[]{rows[0]},AudioNeighborTiming.Inactive(rows,active,selected,AudioInactiveLineMode.Previous,false));
        Assert.Equal(new[]{rows[1],rows[3]},AudioNeighborTiming.Inactive(rows,active,selected,AudioInactiveLineMode.PreviousAndNext,true));
        Assert.Empty(AudioNeighborTiming.Inactive(rows,active,selected,AudioInactiveLineMode.None,true));
        selected.Add(rows[1]);
        Assert.Empty(AudioNeighborTiming.Inactive(rows,active,selected,AudioInactiveLineMode.Previous,true));
        Assert.Equal(new[]{rows[0],rows[3]},AudioNeighborTiming.Inactive(rows,active,selected,AudioInactiveLineMode.All,true));
    }

    [Fact] public void VisibleRegionsHaveReleaseStylePriorityWithoutStacking()
    {
        AudioNeighborRange[] input=[new(0,400,AudioNeighborStyle.Inactive),new(100,500,AudioNeighborStyle.Inactive),
            new(200,600,AudioNeighborStyle.Selected),new(300,450,AudioNeighborStyle.Primary)];
        Assert.Equal(new AudioNeighborRange[]{new(50,200,AudioNeighborStyle.Inactive),new(200,300,AudioNeighborStyle.Selected),
            new(300,450,AudioNeighborStyle.Primary),new(450,550,AudioNeighborStyle.Selected)},
            AudioNeighborTiming.VisibleRanges(input,50,550));
    }
}
