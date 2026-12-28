using Xunit;
using Yoake.Core.Commands;

namespace Yoake.UI.Tests;

public sealed partial class EditorWorkflowTests
{
    [Fact]
    public async Task SaveClearsDirtyAndUndoRestoresSavedState()
    {
        await Command(CommandIds.GridInsertAfter);
        _model.Draft!.Text="Saved subtitle";
        await Command(CommandIds.EditCommit);
        Assert.True(_workspace.ActiveDocument!.IsDirty);
        Assert.True(_model.SaveActiveSubtitle(Path.Combine(_root,"saved.ass")));
        Assert.False(_workspace.ActiveDocument.IsDirty);
        _model.Draft!.Text="Changed subtitle";
        await Command(CommandIds.EditCommit);
        Assert.True(_workspace.ActiveDocument.IsDirty);
        await Command(CommandIds.EditUndo);
        Assert.False(_workspace.ActiveDocument.IsDirty);
        await Command(CommandIds.EditRedo);
        Assert.True(_workspace.ActiveDocument.IsDirty);
    }
}
