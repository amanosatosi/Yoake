using Yoake.Core.Settings;
using Yoake.Core.Subtitles;

namespace Yoake.Core.Tests;

public sealed class AssGridTextTests
{
    [Fact] public void ProjectionsPreserveEscapesComplexTextUnknownTagsAndIncompleteBlocks()
    {
        const string source=@"{\future(opaque)\distort(0,0,1,1)}日本語 é 👩‍👩‍👧‍👦 \{literal\} <漢|かん>\N{\b1}မြန်မာ{incomplete";
        Assert.Equal(source,AssGridText.Project(source,GridTagDisplayMode.Full));
        Assert.Equal(@"☀日本語 é 👩‍👩‍👧‍👦 \{literal\} <漢|かん>\N☀မြန်မာ{incomplete",AssGridText.Project(source,GridTagDisplayMode.Simplified));
        Assert.Equal(@"日本語 é 👩‍👩‍👧‍👦 \{literal\} <漢|かん>\Nမြန်မာ{incomplete",AssGridText.Project(source,GridTagDisplayMode.Hidden));
        Assert.Equal("☀☀end",AssGridText.Project("{}{comment}end",GridTagDisplayMode.Simplified));
        Assert.Throws<ArgumentException>(()=>AssGridText.Project(source,(GridTagDisplayMode)77));
    }
    [Fact]
    public void OptionalGridLineBreaksAndNativeMotionProjectionKeepStructuralTagsIntact()
    {
        const string source = @"{\future(\N)}日本語{[toshiban motion track helper][toshiban native motion v2]\t(0,40,\pos(~+2,~+3))}\Nမြန်မာ";
        Assert.Equal("{\\future(\n)}日本語{motion tracking}\nမြန်မာ",
            AssGridText.Project(source, GridTagDisplayMode.Full, showLineBreaks: true, compactMotion: true));
        Assert.Equal("☀日本語{motion tracking}\nမြန်မာ",
            AssGridText.Project(source, GridTagDisplayMode.Simplified, showLineBreaks: true, compactMotion: true));
        Assert.Equal("日本語\nမြန်မာ", AssGridText.Project(source, GridTagDisplayMode.Hidden, showLineBreaks: true));
        Assert.Equal(@"a\\Nb", AssGridText.Project(@"a\\Nb", GridTagDisplayMode.Hidden, showLineBreaks: true));
        Assert.Equal(source, AssGridText.Project(source, GridTagDisplayMode.Full));
    }
    [Fact] public void ModePersistenceRecoversDamagedMemberWithoutLosingOtherPreferences()
    {
        var root=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString());Directory.CreateDirectory(root);
        try
        {
            var store=new SettingsStore(Path.Combine(root,"settings.json"));
            Assert.Equal(GridTagDisplayMode.Simplified,new AppSettings().Normalize().GridTagDisplay);
            store.Save(new AppSettings{GridTagDisplay=GridTagDisplayMode.Hidden,GridShowLineBreaks=true});
            Assert.Equal(GridTagDisplayMode.Hidden,store.Load().GridTagDisplay);
            Assert.True(store.Load().GridShowLineBreaks);
            foreach(var value in new[]{"99","null","\"bad\"","{}"})
            {
                File.WriteAllText(store.Path,"{\"gridTagDisplay\":"+value+",\"toolbarVisible\":false,\"viewMode\":2}");
                var settings=store.Load();Assert.Equal(GridTagDisplayMode.Simplified,settings.GridTagDisplay);
                Assert.False(settings.ToolbarVisible);Assert.Equal(WorkspaceViewMode.Video,settings.ViewMode);
            }
        }
        finally{Directory.Delete(root,true);}
    }
}
