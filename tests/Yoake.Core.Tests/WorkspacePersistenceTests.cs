using Yoake.Core.Settings;
using Yoake.Core.Media;

namespace Yoake.Core.Tests;

public sealed class WorkspacePersistenceTests
{
    [Fact]
    public void RoundTripPreservesOrderedTabsNormalBoundsAndDocumentView()
    {
        var directory=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var a=Path.Combine(directory,"a.ass");var b=Path.Combine(directory,"b.ass");
            File.WriteAllText(a,"a");File.WriteAllText(b,"b");
            var view=new DocumentViewState(a,DocumentViewState.Stamp(a),42,40,5,2,5,123,0.5,new(),2,17,-9,true,80,12);
            var store=new WorkspacePersistenceStore(Path.Combine(directory,"workspace.json"));
            store.Save(new WorkspacePersistence
            {
                MainWindow=new(1200,800,-1900,40,true),DetachedVideo=new(640,480,20,30),
                OpenTabs=[b,a,b],ActiveTab=a,TimingByFrames=true,Panes=new(310,450,540),Documents=[view]
            });
            var loaded=store.Load();
            Assert.Equal(new[]{b,a},loaded.OpenTabs);
            Assert.Equal(a,loaded.ActiveTab);
            Assert.Equal(new WindowPlacement(1200,800,-1900,40,true),loaded.MainWindow);
            Assert.Equal(new WorkspacePaneState(310,450,540),loaded.Panes);
            Assert.True(loaded.TimingByFrames);Assert.Equal(view,loaded.Find(a));
            File.SetLastWriteTimeUtc(a,DateTime.UtcNow.AddDays(-2));
            Assert.Null(loaded.Find(a));
        }
        finally { Directory.Delete(directory,true); }
    }

    [Fact]
    public void InvalidBoundsAndMissingTabsAreNormalized()
    {
        var invalid=new WorkspacePersistence {MainWindow=new(double.NaN,-5,100001,20,true),
            OpenTabs=["relative.ass", ""],ActiveTab="relative.ass",Panes=new(-50,double.NaN,400)}.Normalize();
        Assert.Equal(new WindowPlacement(1440,900,null,null,true),invalid.MainWindow);
        Assert.Empty(invalid.OpenTabs);Assert.Null(invalid.ActiveTab);
        Assert.Equal(new WorkspacePaneState(null,null,400),invalid.Panes);
    }

    [Fact]
    public void RestoreContentKeepsPanAndZoomWithoutDependingOnPriorLayout()
    {
        var view=new VideoViewState();
        view.RestoreContent(2,10,-8);
        Assert.Equal(2,view.ContentZoom);Assert.Equal(10,view.PanX);Assert.Equal(-8,view.PanY);
        var layout=view.Layout(640,360,1,720,16d/9);
        Assert.Equal(1280,layout.Width,5);
        Assert.Equal(-310,layout.X,5);
    }
}
