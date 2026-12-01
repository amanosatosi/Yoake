using Yoake.Core.Subtitles;

namespace Yoake.Core.Tests;

public sealed class LineFoldTests
{
    private static SubtitleEditor Editor(int count)
    {
        var editor = new SubtitleEditor(AssDocument.CreateEmpty());
        for (var index=0; index<count; index++) editor.Insert(null, false).Text = $"日本語 မြန်မာ {index}";
        return editor;
    }

    [Fact]
    public void ReadsAndWritesAegisubRecordsWithoutChangingDialogueOrUnrelatedData()
    {
        var source = AssDocument.CreateEmpty().Serialize() +
            "Dialogue: 0,0:00:00.00,0:00:01.00,Default,,0,0,0,,{=001=7}日本語\n" +
            "Dialogue: 0,0:00:00.00,0:00:01.00,Default,,0,0,0,,မြန်မာ\n" +
            "Dialogue: 0,0:00:00.00,0:00:01.00,Default,,0,0,0,,{=8}End\n" +
            "[Aegisub Extradata]\nData: 1,future,eopaque#2Cpayload\nData: 7,_aegi_folddata,e0;1;19\nData: 8,_aegi_folddata,e1;1;19\n";
        var document=AssDocument.Parse(source);
        var editor=new SubtitleEditor(document);
        Assert.Equal(source,document.Serialize());
        var fold=Assert.Single(document.LineFolds.Folds);
        Assert.Equal(19,fold.Id);
        Assert.Equal("日本語",fold.First.Text);
        Assert.Equal("End",fold.Last.Text);
        Assert.Same(fold.First,document.LineFolds.CollapsedAncestor(document.Events[1]));
        Assert.Equal(3,AssDocument.Parse(document.SerializeFramePreview(null,null,600)).Events.Count);
        editor.ChangeFolds([fold],false);
        Assert.Null(document.LineFolds.CollapsedAncestor(document.Events[1]));
        Assert.Contains("{=001=",document.Serialize());
        Assert.Contains("Data: 1,future,eopaque#2Cpayload",document.Serialize());
        Assert.Contains("_aegi_folddata,e0;0;19",document.Serialize());
        Assert.True(editor.Undo.Undo()); Assert.Equal(source,document.Serialize());
        Assert.True(editor.Undo.Redo());
        Assert.False(Assert.Single(AssDocument.Parse(document.Serialize()).LineFolds.Folds).IsCollapsed);
    }

    [Fact]
    public void NestedFoldsRetainInnerStateAcrossOuterExpansionAndSorting()
    {
        var editor=Editor(9);
        var events=editor.Document.Events.ToArray();
        editor.CreateFold(events[1],events[7],collapsed:false);
        editor.CreateFold(events[2],events[5]);
        Assert.False(editor.CanCreateFold(events[3],events[6]));
        Assert.False(editor.CanCreateFold(events[0],events[4]));
        Assert.Same(events[2],editor.Document.LineFolds.CollapsedAncestor(events[5]));
        editor.ChangeFolds([editor.Document.LineFolds.For(events[1])!],true);
        Assert.Same(events[1],editor.Document.LineFolds.CollapsedAncestor(events[5]));
        editor.ChangeFolds([editor.Document.LineFolds.For(events[1])!],false);
        Assert.Same(events[2],editor.Document.LineFolds.CollapsedAncestor(events[5]));
        events[3].Text="Z"; events[4].Text="A";
        editor.ApplySort(editor.CaptureSort(SubtitleSortKey.Text).Calculate());
        Assert.Same(events[4],editor.Document.Events[3]);
        Assert.Same(events[3],editor.Document.Events[4]);
        Assert.Equal(2,editor.Document.LineFolds.Folds.Count);
        editor.Delete([events[2]]);
        Assert.Single(editor.Document.LineFolds.Folds);
        Assert.True(editor.Undo.Undo()); Assert.Equal(2,editor.Document.LineFolds.Folds.Count);
    }

    [Fact]
    public void ClipboardAndDuplicateRemapBothEndpointsAndDiscardPartialFoldMarkers()
    {
        var editor=Editor(4);
        var lines=editor.Document.Events.ToArray();
        editor.CreateFold(lines[0],lines[3]);
        var first=Assert.Single(editor.Document.LineFolds.Folds);
        var copied=editor.Copy(lines);
        var pasted=editor.Paste(copied,null);
        Assert.Equal(2,editor.Document.LineFolds.Folds.Count);
        Assert.NotEqual(first.Id,editor.Document.LineFolds.For(pasted[0])!.Id);
        Assert.Same(pasted[3],editor.Document.LineFolds.For(pasted[0])!.Last);
        var partial=editor.Paste(editor.Copy([lines[0]]),null);
        Assert.Null(editor.Document.LineFolds.For(partial[0]));
        var duplicate=editor.Duplicate(pasted);
        Assert.Equal(3,editor.Document.LineFolds.Folds.Count);
        Assert.Same(duplicate[3],editor.Document.LineFolds.For(duplicate[0])!.Last);
        var destination=Editor(1);
        destination.Paste(copied,null);
        Assert.Single(destination.Document.LineFolds.Folds);
        Assert.Equal(5,destination.Document.Events.Count);
    }
}
