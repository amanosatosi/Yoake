using Xunit;
using Yoake.Core.Commands;
using Yoake.Core.Settings;

namespace Yoake.UI.Tests;

public sealed partial class EditorWorkflowTests
{
    [Fact]
    public async Task EditorModesAreExclusiveAndPersistWithoutEditingAss()
    {
        await Command(CommandIds.GridInsertAfter);
        _model.Draft!.Text=@"{\b1}Hello\NWorld{\b0}";
        await Command(CommandIds.EditCommit);
        var original=_model.ActiveEditor!.Document.Serialize();
        var undo=_model.ActiveEditor.Undo.NextUndoName;
        foreach(var (mode,breaks,fold) in new[]{("Raw",false,false),("Balanced",true,false),("Simplified",true,true)})
        {
            await Command("edit/display-mode",mode);
            Assert.Equal(mode,_model.EditorDisplayMode);
            Assert.Equal(breaks,_model.BetterView);
            Assert.Equal(fold,_model.FoldEditorTags);
            var saved=new SettingsStore(Path.Combine(_root,"settings.json")).Load();
            Assert.Equal(breaks,saved.BetterView);
            Assert.Equal(fold,saved.FoldEditorTags);
            Assert.Equal(original,_model.ActiveEditor.Document.Serialize());
            Assert.Equal(undo,_model.ActiveEditor.Undo.NextUndoName);
        }
    }

    [Fact]
    public async Task StyleWindowSizeIsSavedInSettings()
    {
        await Command("styles/window-size",new double[]{1100,620});
        Assert.Equal(new double[]{1100,620},_model.StyleWindowSize);
        Assert.Equal(new double[]{1100,620},new SettingsStore(Path.Combine(_root,"settings.json")).Load().StyleWindowSize);
    }
}
