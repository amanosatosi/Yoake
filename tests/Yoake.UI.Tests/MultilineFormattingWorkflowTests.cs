using Xunit;
using Yoake.Core.Commands;
using Yoake.Core.Subtitles;
using Yoake.UI.Services;

namespace Yoake.UI.Tests;

public sealed partial class EditorWorkflowTests
{
    private string OpenMultilineFormatting()
    {
        var path=Path.Combine(_root,"multiline-format.ass");
        File.WriteAllText(path,"[Script Info]\n[Events]\nFormat: "+string.Join(',',AssDocument.EventFormat)+",Unknown\n"+
            "Comment: 2,0:00:00.00,0:00:00.00,Default,,0,0,0,mangetsu-style,{\\future(keep)}opaque,style-extra\n"+
            "Comment: 3,0:00:00.00,0:00:00.00,Default,HARU,0,0,0,mangetsu-colorcoding,{\\future(color)}actor,actor-extra\n"+
            "Dialogue: 4,0:00:07.00,0:00:08.00,Default,HARU,1,2,3,{uketsugu},{\\future(inherit)}base,inherit-extra\n"+
            "Dialogue: 5,0:00:01.00,0:00:03.00,Default,HARU,4,5,6,,{\\future(a)}日本語 é မြန်မာ,first-extra\n"+
            "Dialogue: 6,0:00:03.00,0:00:05.00,Default,B,7,8,9,,{\\b1\\future(b)}abc 日本,second-extra\n"+
            "Dialogue: 7,0:00:05.00,0:00:06.00,Default,C,0,0,0,,x,short-extra\n"+
            "Dialogue: 8,0:00:06.00,0:00:07.00,Default,D,0,0,0,,ordinary {uketsugu} text,text-extra\n");
        Assert.True(_model.OpenSubtitle(path));_model.SelectedEvent=_model.Events[3];_model.SetSelectedEvents(_model.Events);
        var start=_model.Draft!.Text.IndexOf("日本語",StringComparison.Ordinal);
        _model.TextSelectionStart=start;_model.TextSelectionEnd=_model.TextCursor=start+3;
        return _model.ActiveEditor!.Document.Serialize();
    }
    [Theory]
    [InlineData(CommandIds.FormatBold)]
    [InlineData(CommandIds.FormatItalic)]
    [InlineData(CommandIds.FormatUnderline)]
    [InlineData(CommandIds.FormatStrikeout)]
    [InlineData(CommandIds.FormatReset)]
    [InlineData(CommandIds.FormatFont)]
    [InlineData(CommandIds.FormatPrimary)]
    [InlineData(CommandIds.FormatSecondary)]
    [InlineData(CommandIds.FormatOutline)]
    [InlineData(CommandIds.FormatShadow)]
    public async Task FormattingAppliesToAllSelectedOrdinaryLinesInOneUndo(string command)
    {
        var before=OpenMultilineFormatting();var rows=_model.Events.ToArray();var originals=rows.Select(row=>row.Text).ToArray();
        var fields=rows.Select(row=>row.FieldNames.Select(row.Get).ToArray()).ToArray();
        _dialogs.FontDialog=_=>Task.FromResult<FontChoice?>(new("Subtitle 日本語","31"));
        _dialogs.ColorDialog=_=>Task.FromResult<AssColor?>(new(17,34,51,68));
        await Command(command);
        for(var i=0;i<3;i++)Assert.Equal(fields[i],rows[i].FieldNames.Select(rows[i].Get));
        for(var i=3;i<rows.Length;i++)
        {
            Assert.NotEqual(originals[i],rows[i].Text);
            for(var field=0;field<fields[i].Length;field++)if(rows[i].FieldNames[field]!="Text")Assert.Equal(fields[i][field],rows[i].Get(rows[i].FieldNames[field]));
        }
        Assert.Contains(@"\future(a)",rows[3].Text);Assert.Contains(@"\future(b)",rows[4].Text);Assert.Equal(AssTextOperations.PlainTextForSorting(originals[6]),AssTextOperations.PlainTextForSorting(rows[6].Text));
        Assert.Equal("日本語",_model.Draft!.Text[_model.TextSelectionStart.._model.TextSelectionEnd]);
        var after=_model.ActiveEditor!.Document.Serialize();await Command(CommandIds.EditUndo);
        Assert.Equal(before,_model.ActiveEditor.Document.Serialize());await Command(CommandIds.EditRedo);Assert.Equal(after,_model.ActiveEditor.Document.Serialize());
        Assert.Equal(rows,_model.SelectedEvents);
    }
    [Fact]
    public async Task EditBoxLayerAndMarginsApplyOnlyChangedFieldsToSelectedRows()
    {
        var before=OpenMultilineFormatting();var rows=_model.Events.ToArray();var text=rows.Select(line=>line.Text).ToArray();var actors=rows.Select(line=>line.Actor).ToArray();
        _model.Draft!.Layer="-3";_model.Draft.MarginL="42";
        Assert.All(rows.Skip(3),line=>Assert.Equal("-3",line.DisplayLayer));
        await Command(CommandIds.EditCommit);
        Assert.All(rows.Skip(3),line=>{Assert.Equal("-3",line.Layer);Assert.Equal("42",line.MarginL);});
        Assert.Equal(text,rows.Select(line=>line.Text));Assert.Equal(actors,rows.Select(line=>line.Actor));
        Assert.Equal("2",rows[0].Layer);Assert.Equal("4",rows[2].Layer);
        await Command(CommandIds.EditUndo);Assert.Equal(before,_model.ActiveEditor!.Document.Serialize());
    }
    [Fact] public async Task DialogSelectionChangeCannotRedirectBulkFormatting()
    {
        var before=OpenMultilineFormatting();var undo=_model.ActiveEditor!.Undo.NextUndoName;
        var answer=new TaskCompletionSource<FontChoice?>();_dialogs.FontDialog=_=>answer.Task;
        var task=_model.Registry.InvokeAsync(CommandIds.FormatFont,new(_model.ActiveDocumentId));
        _model.SetSelectedEvents([_model.SelectedEvent!]);answer.SetResult(new("Other font","40"));
        Assert.True(await task);Assert.Equal(before,_model.ActiveEditor.Document.Serialize());Assert.Equal(undo,_model.ActiveEditor.Undo.NextUndoName);
    }
    [Fact]
    public async Task SameValueStyleAndRevertedLayerStillPropagateToSelectedRows()
    {
        var before = OpenMultilineFormatting();
        var rows = _model.Events.ToArray();
        _model.ActiveEditor!.SetField(rows[4], "Style", "Alt", "Prep");
        _model.ActiveEditor.SetField(rows[5], "Layer", "9", "Prep");
        _model.SelectedEvent = rows[3];
        _model.SetSelectedEvents(rows.Skip(3));

        // Choosing active line's existing Style ("Default") must still update rows[4].
        _model.TouchDraftField("Style");
        // Editing Layer 5 -> 6 -> 5 must still update rows[5] to 5.
        _model.Draft!.Layer = "6";
        _model.Draft.Layer = "5";
        await Command(CommandIds.EditCommit);

        Assert.All(rows.Skip(3), line => Assert.Equal("Default", line.Style));
        Assert.All(rows.Skip(3), line => Assert.Equal("5", line.Layer));
        await Command(CommandIds.EditUndo);
        Assert.Equal("Alt", rows[4].Style);
        Assert.Equal("9", rows[5].Layer);
        Assert.NotEqual(before, _model.ActiveEditor.Document.Serialize());
    }
    [Fact]
    public async Task TimingSetStartAndEndApplyToAllSelectedRowsInOneUndo()
    {
        var before = OpenMultilineFormatting();
        var rows = _model.Events.ToArray();
        _model.CurrentTimeSeconds = 2.0;
        await Command(CommandIds.TimingSetStart);
        Assert.All(rows.Skip(3), line => Assert.Equal("0:00:02.00", line.Start));
        Assert.Equal("0:00:00.00", rows[0].Start);
        await Command(CommandIds.EditUndo);
        Assert.Equal(before, _model.ActiveEditor!.Document.Serialize());

        _model.CurrentTimeSeconds = 9.0;
        await Command(CommandIds.TimingSetEnd);
        Assert.All(rows.Skip(3), line => Assert.Equal("0:00:09.00", line.End));
        Assert.Equal("0:00:00.00", rows[0].End);
        await Command(CommandIds.EditUndo);
        Assert.Equal(before, _model.ActiveEditor.Document.Serialize());
    }
    [Fact]
    public async Task InlineBracketsAndMangetsuAlignmentApplyToAllSelectedRows()
    {
        var before = OpenMultilineFormatting();
        var rows = _model.Events.ToArray();
        await Command("edit/mangetsu/alignment/cycle");
        Assert.All(rows.Skip(3), line => Assert.Contains(@"\ta", line.Text));
        Assert.DoesNotContain(@"\ta", rows[0].Text);
        await Command(CommandIds.EditUndo);
        Assert.Equal(before, _model.ActiveEditor!.Document.Serialize());

        var bracket = AssInlineInsertion.Brackets[0];
        await Command("text/insert/brackets/" + bracket.Id);
        Assert.All(rows.Skip(3), line => Assert.Contains(bracket.Left, line.Text));
        Assert.DoesNotContain(bracket.Left, rows[0].Text);
        await Command(CommandIds.EditUndo);
        Assert.Equal(before, _model.ActiveEditor.Document.Serialize());
    }
    [Fact]
    public void MotionTrackingFrameRangeMatchesExactStartAndEndBoundariesWithoutExtraFrames()
    {
        // 24 fps (41.667ms per frame): frames 0..23
        var times = Enumerable.Range(0, 24).Select(f => f / 24.0).ToArray();
        var timing = new Yoake.Core.Media.FrameTiming(times, 24);
        // Subtitle snapped to frames 5..10 (Start midpoint between 4 & 5, End midpoint between 10 & 11)
        var startMs = timing.SubtitleBoundary(5, Yoake.Core.Media.FrameTimeKind.Start);
        var endMs = timing.SubtitleBoundary(10, Yoake.Core.Media.FrameTimeKind.End);
        var (first, last) = Yoake.UI.ViewModels.MotionTrackingSession.ComputeFrameRange(timing, times.Length, startMs, endMs);
        Assert.Equal(5, first);
        Assert.Equal(10, last);
    }

    [Fact]
    public void ImeCompositionGuardSuppressesEnterDuringAndImmediatelyAfterPreeditCommit()
    {
        var guard = new ImeCompositionGuard(graceMilliseconds: 80);

        Assert.False(guard.ShouldSuppressEnter(null, 100));
        guard.ObservePreedit("にほんご", 200);
        Assert.True(guard.ShouldSuppressEnter("にほんご", 210));
        // IME clears preedit right as confirming Enter arrives
        Assert.True(guard.ShouldSuppressEnter(null, 215));
        Assert.True(guard.ShouldSuppressEnter(null, 260));
        // Next intentional Enter after grace window passes through
        Assert.False(guard.ShouldSuppressEnter(null, 320));
    }

    [Fact]
    public void ScreenColorCaptureSupportsNonWindowsAndUsesFallbackSampler()
    {
        Assert.True(Yoake.Native.ScreenColorCapture.IsSupported);
        var expected = new Yoake.Core.Subtitles.AssColor(0xF5, 0xAD, 0x62, 0x20);
        var grid = Enumerable.Repeat(expected, 49).ToArray();
        using var capture = Yoake.Native.ScreenColorCapture.Create((x, y, t) =>
            new Yoake.Native.WindowsScreenColor.Sample(x, y, grid));

        // On-screen coordinates return real desktop pixels on Windows/X11/macOS or fallback on headless runners.
        var onScreen = capture.SampleAt(100, 200, 0x20);
        Assert.Equal(49, onScreen.Pixels.Count);
        Assert.Equal(0x20, onScreen.Center.Transparency);

        // Off-screen coordinates fail native monitor lookup on Windows, verifying the fallback sampler on every OS.
        var offScreen = capture.SampleAt(-1_000_000, -1_000_000, 0x20);
        Assert.Equal(49, offScreen.Pixels.Count);
        Assert.Equal(expected, offScreen.Center);
    }
}
