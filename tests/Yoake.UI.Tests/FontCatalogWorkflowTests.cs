using Xunit;
using Yoake.Core.Commands;
using Yoake.Core.Subtitles;
using Yoake.UI.Fonts;
using Yoake.UI.Services;

namespace Yoake.UI.Tests;

public sealed partial class EditorWorkflowTests
{
    [Fact]
    public async Task UnreadableAttachmentsDoNotBlockFamilyDiscoveryOrEscapeTheActiveScript()
    {
        var catalog = new FontCatalogService(_root);
        var editor = new SubtitleEditor(AssDocument.Parse("[Script Info]\nScriptType: v4.00+\n"));
        var broken = PreparedAssAttachment.Create(AssAttachmentKind.Font, "broken.ttf", [0x74, 0x74, 0x63, 0x66]);
        editor.ImportAttachments([broken], editor.Document.Revision);
        var withAttachment = await catalog.GetFamiliesAsync(editor.Document, CancellationToken.None);
        var unrelated = await catalog.GetFamiliesAsync(null, CancellationToken.None);
        Assert.Equal(unrelated.Select(f => f.Name), withAttachment.Select(f => f.Name));
        Assert.Contains("broken_0.ttf", editor.Document.Serialize());
    }

    [Fact]
    public async Task CommittedFontOverrideUpdatesUsageWhilePreservingExactFamilyAndUndo()
    {
        _dialogs.FontDialog = _ => Task.FromResult<FontChoice?>(new("Exact ASS Family", "31"));
        await Command(CommandIds.GridInsertAfter);
        _model.Draft!.Text = "Dialogue";
        await Command(CommandIds.EditCommit);
        _model.TextSelectionStart = 0;
        _model.TextSelectionEnd = "Dialogue".Length;
        var original = _model.ActiveEditor!.Document.Serialize();
        await Command(CommandIds.FormatFont);
        Assert.Contains(@"\fnExact ASS Family", _model.ActiveEditor.Document.Serialize());
        Assert.Equal(1, (await _model.FontCatalog.GetOrganizationAsync()).Usage["Exact ASS Family"].Count);
        await Command(CommandIds.EditUndo);
        Assert.Equal(original, _model.ActiveEditor.Document.Serialize());
    }
}
