using Xunit;
using Yoake.Core.Commands;
using Yoake.Core.Subtitles;

namespace Yoake.UI.Tests;

public sealed partial class EditorWorkflowTests
{
    [Fact]
    public async Task ColorCommandEditsSelectedTransformAndRawValueWithoutAddingStaticPaint()
    {
        const string before = @"{\t(0,300,\c&H112233&\future(x))}日本語";
        var line = _model.SelectedEvent!;
        _model.Draft!.Text = before;
        await Command(CommandIds.EditCommit);
        var caret = before.IndexOf("112233", StringComparison.Ordinal);
        _model.TextSelectionStart = _model.TextSelectionEnd = caret;
        _dialogs.ColorDialog = _ => Task.FromResult<AssColor?>(new(255, 0, 0, 0));
        await Command(CommandIds.FormatPrimary);
        Assert.Equal(@"{\t(0,300,\c&H0000FF&\future(x)\1a&H00&)}日本語", line.Text);
        await Command(CommandIds.EditUndo);
        Assert.Equal(before, line.Text);
        _model.TextSelectionStart = before.IndexOf("&H112233&", StringComparison.Ordinal);
        _model.TextSelectionEnd = _model.TextSelectionStart + 9;
        await Command("edit/color/insert_value");
        Assert.Equal(@"{\t(0,300,\c&H0000FF&\future(x))}日本語", line.Text);
    }

    [Fact]
    public async Task GradientApplyUsesItsOwnDocumentAndOneUndoWhileDismissLeavesSource()
    {
        const string before = @"{\1grd(0,&H00&,&HFF&)\1grds20\future(keep)}日本語 မြန်မာ";
        var line = _model.SelectedEvent!;
        _model.Draft!.Text = before;
        await Command(CommandIds.EditCommit);
        _model.TextSelectionStart = _model.TextSelectionEnd = before.Length;
        _dialogs.GradientDialog = (request, _) =>
        {
            var working = AssGradientEditing.SetSlide(request.Source, "grds", "42");
            Assert.Contains(@"\grds42\1grd", request.Preview(working.Text));
            Assert.Equal(before, line.Text);
            Assert.True(request.Apply(working));
            return Task.CompletedTask;
        };
        await Command("edit/mangetsu/gradient");
        Assert.Contains(@"\grds42\1grd", line.Text);
        Assert.Contains(@"\1grds20\future(keep)", line.Text);
        await Command(CommandIds.EditUndo);
        Assert.Equal(before, line.Text);
        _dialogs.GradientDialog = (request, _) => Task.CompletedTask;
        await Command("edit/mangetsu/gradient");
        Assert.Equal(before, line.Text);
    }
}
