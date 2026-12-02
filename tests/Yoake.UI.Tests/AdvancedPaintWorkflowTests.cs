using Xunit;
using Yoake.Core.Commands;
using Yoake.Core.Subtitles;

namespace Yoake.UI.Tests;

public sealed partial class EditorWorkflowTests
{
    [Fact]
    public async Task LiveColorCancelPreservesPendingDraftAndRedo()
    {
        const string source = @"{\1c&HFFFFFF&}日本語\Nမြန်မာ";
        var line = _model.SelectedEvent!;
        var editor = _model.ActiveEditor!;
        _model.Draft!.Text = source;
        await Command(CommandIds.EditCommit);
        editor.SetField(line, "Effect", "redo", "Existing redo");
        await Command(CommandIds.EditUndo);
        var draft = _model.Draft!;
        draft.Text += " pending";
        draft.Actor = "pending actor";
        var original = draft.Text;
        var before = editor.Document.Serialize();
        _model.TextSelectionStart = _model.TextSelectionEnd = _model.TextCursor = source.IndexOf("日本語", StringComparison.Ordinal);
        var caret = _model.TextCursor;
        _dialogs.LiveColorDialog = (request, _) =>
        {
            request.Preview(new(255, 0, 0, 0));
            Assert.Contains(@"\1c&H0000FF&", draft.Text);
            request.Preview(new(0, 255, 0, 32));
            Assert.Equal(1, draft.Text.Split(@"\1c", StringSplitOptions.None).Length - 1);
            Assert.Contains(@"\1c&H00FF00&", line.DisplayText);
            Assert.Contains(@"\1a&H20&", _model.PreviewSource());
            Assert.Equal(before, editor.Document.Serialize());
            Assert.Equal("Existing redo", editor.Undo.NextRedoName);
            return Task.FromResult<AssColor?>(null);
        };
        await Command(CommandIds.FormatPrimary);
        Assert.Same(draft, _model.Draft);
        Assert.Equal(original, draft.Text);
        Assert.Equal("pending actor", draft.Actor);
        Assert.Equal(caret, _model.TextCursor);
        Assert.Equal(caret, _model.TextSelectionStart);
        Assert.Equal(caret, _model.TextSelectionEnd);
        Assert.Equal(before, editor.Document.Serialize());
        Assert.Equal("Existing redo", editor.Undo.NextRedoName);
    }

    [Fact]
    public async Task RawColorApplyMovesTheCancellationCheckpointAndReplacesItsValueInPlace()
    {
        var line = _model.SelectedEvent!;
        _model.Draft!.Text = "日本語";
        await Command(CommandIds.EditCommit);
        _model.TextSelectionStart = _model.TextSelectionEnd = _model.TextCursor = 3;
        _dialogs.GradientDialog = (request, _) =>
        {
            var red = new AssColor(255, 0, 0, 0);
            var current = AssTransformColors.InsertValue(request.Source.Text, 3, 3, red);
            Assert.True(request.StartWithRawColor);
            request.PreviewEdit!(current);
            Assert.Equal("日本語&H0000FF&", _model.Draft!.Text);
            Assert.Equal("日本語", line.Text);
            Assert.True(request.Apply(current));
            request.PreviewEdit(AssTransformColors.InsertValue(current.Text, 3, current.SelectionEnd, new(0, 255, 0, 0)));
            Assert.Equal("日本語&H00FF00&", _model.Draft!.Text);
            Assert.Equal("日本語&H0000FF&", line.Text);
            return Task.CompletedTask;
        };
        await Command("edit/color/control_center");
        Assert.Equal("日本語&H0000FF&", _model.Draft!.Text);
        await Command(CommandIds.EditUndo);
        Assert.Equal("日本語", line.Text);
        await Command(CommandIds.EditRedo);
        Assert.Equal("日本語&H0000FF&", line.Text);
    }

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
            request.PreviewEdit!(working);
            Assert.Equal(working.Text, line.DisplayText);
            Assert.Equal(working.Text, _model.Draft!.Text);
            Assert.True(request.Apply(working));
            var transient = AssGradientEditing.SetSlide(working, "grds", "51");
            request.PreviewEdit(transient);
            Assert.Equal(transient.Text, _model.Draft!.Text);
            request.RestorePreview!();
            Assert.Equal(working.Text, _model.Draft.Text);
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
