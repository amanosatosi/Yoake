using Yoake.Core.Audio;
using Yoake.Core.Subtitles;

namespace Yoake.Core.Tests;

public sealed class DialogTimeChangeTests
{
    [Theory]
    [InlineData(1000, 1400, DialogTimeChangeKind.TrimStart, 1400, 2000)]
    [InlineData(2000, 1600, DialogTimeChangeKind.TrimEnd, 1000, 1600)]
    [InlineData(1300, 1500, DialogTimeChangeKind.Split, 1000, 1300)]
    [InlineData(1700, 2400, DialogTimeChangeKind.NextBoundary, 1000, 2400)]
    [InlineData(2400, 1700, DialogTimeChangeKind.NextBoundary, 1000, 1700)]
    [InlineData(1200, 500, DialogTimeChangeKind.PreviousBoundary, 500, 2000)]
    [InlineData(500, 1200, DialogTimeChangeKind.PreviousBoundary, 1200, 2000)]
    public void PlansTrimsSplitsAndBothDirectionsOfDirectBoundaries(long start, long end, DialogTimeChangeKind kind,
        long resultingStart, long resultingEnd)
    {
        var result = DialogTimeChange.Plan(new(1000, 2000), new(2000, 3000), new(0, 1000), start, end);
        Assert.NotNull(result);
        Assert.Equal(kind, result.Value.Kind);
        Assert.Equal(new AudioClipInterval(resultingStart, resultingEnd), result.Value.Active);
    }

    [Theory]
    [InlineData(1000, 1910)]
    [InlineData(1099, 1800)]
    [InlineData(1200, 1910)]
    [InlineData(1400, 1402)]
    [InlineData(1300, 3200)]
    [InlineData(1400, 2910)]
    public void RejectsShortResultsAndOutOfScopeRanges(long press, long release) =>
        Assert.Null(DialogTimeChange.Plan(new(1000, 2000), new(2000, 3000), null, press, release));

    [Fact]
    public void DuplicateSplitRetainsCompleteAssFieldsInOneUndo()
    {
        const string source = "[Events]\nFormat: Start, End, Style, Name, Effect, Text\n" +
            "Dialogue: 0:00:01.00,0:00:02.00,Default,Actor,LOCK,{\\ta8\\future(unknown)}日本語\\Nမြန်မာ\n" +
            "Dialogue: 0:00:02.00,0:00:03.00,Default,,fx,next\n";
        var editor = new SubtitleEditor(AssDocument.Parse(source));
        var row = editor.Document.Events[0];
        var result = editor.ApplyDialogTimeChange(row, 1300, 1700)!.Value;
        var split = Assert.IsType<AssEvent>(result.Other);
        Assert.Same(split, editor.Document.Events[1]);
        Assert.Equal(row.Text, split.Text);
        Assert.Equal(row.Actor, split.Actor);
        Assert.Equal(row.Effect, split.Effect);
        Assert.Equal(1300, row.EndMilliseconds);
        Assert.Equal(1700, split.StartMilliseconds);
        Assert.Equal(new AudioClipInterval(1000, 2000), result.Change.Preview);
        var changed = editor.Document.Serialize();
        Assert.True(editor.Undo.Undo());
        Assert.Equal(source, editor.Document.Serialize());
        Assert.False(editor.Undo.CanUndo);
        Assert.True(editor.Undo.Redo());
        Assert.Equal(changed, editor.Document.Serialize());
    }
}
