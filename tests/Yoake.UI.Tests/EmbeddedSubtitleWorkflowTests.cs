using Xunit;
using Yoake.Core.Commands;
using Yoake.Core.Subtitles;
using Yoake.UI.ViewModels;

namespace Yoake.UI.Tests;

public sealed partial class EditorWorkflowTests
{
    [Fact]
    public async Task EmbeddedSubtitleImportReusesCleanTabAndHasIndependentSaveDestination()
    {
        var originalId=_model.ActiveDocumentId;
        var fixture=Path.Combine(_root,"episode.mkv");File.Copy(Path.Combine(AppContext.BaseDirectory,"Fixtures","Matroska","episode.mkv"),fixture);var bytes=File.ReadAllBytes(fixture);
        await Command("subtitle/open/video",new OpenEmbeddedSubtitlesRequest(fixture,2,false));
        Assert.Equal(originalId,_model.ActiveDocumentId);Assert.Single(_workspace.Documents);Assert.Equal(0,_dialogs.EmbeddedPrompts);
        Assert.Equal("episode.ass",_workspace.ActiveDocument!.Title);Assert.Equal("episode.ass",_model.SuggestedSubtitleFileName);
        Assert.Null(_workspace.ActiveDocument!.Path);Assert.True(_workspace.ActiveDocument.IsDirty);
        Assert.Equal(Path.GetFullPath(fixture),_model.ActiveEditor!.Document.GetSectionValue("[Aegisub Project Garbage]","Video File"));
        Assert.Equal(2,_model.Events.Count);Assert.False(_model.ActiveEditor.Undo.CanUndo);
        _model.Draft!.Text+=" မြန်မာ";await Command(CommandIds.EditCommit);await Command(CommandIds.EditUndo);Assert.True(_workspace.ActiveDocument.IsDirty);
        Assert.False(_model.SaveActiveSubtitle(fixture));Assert.Equal(bytes,File.ReadAllBytes(fixture));
        var output=Path.Combine(_root,"extracted.ass");Assert.True(_model.SaveActiveSubtitle(output));Assert.False(_workspace.ActiveDocument.IsDirty);
        Assert.Equal(_model.ActiveEditor.Document.Serialize(),AssDocument.Load(output).Serialize());Assert.Equal(bytes,File.ReadAllBytes(fixture));
    }
    [Fact]
    public async Task DirtyEmbeddedReplacementOffersCancelNewWindowAndDiscard()
    {
        _model.Draft!.Start="unfinished";var draft=_model.Draft;var editor=_model.ActiveEditor;var id=_model.ActiveDocumentId;
        var request=new OpenEmbeddedSubtitlesRequest(Path.Combine(AppContext.BaseDirectory,"Fixtures","Matroska","episode.mkv"),2,false);
        await Command("subtitle/open/video",request);Assert.Same(draft,_model.Draft);Assert.Same(editor,_model.ActiveEditor);
        _dialogs.EmbeddedChoice=Yoake.UI.Services.EmbeddedOpenChoice.NewWindow;
        await Command("subtitle/open/video",request);Assert.Equal(request,_dialogs.NewWindowRequest);
        Assert.Same(draft,_model.Draft);Assert.Equal("unfinished",draft.Start);Assert.Same(editor,_model.ActiveEditor);
        _dialogs.EmbeddedChoice=Yoake.UI.Services.EmbeddedOpenChoice.Discard;
        await Command("subtitle/open/video",request);Assert.Equal(id,_model.ActiveDocumentId);Assert.Single(_workspace.Documents);
        Assert.NotSame(editor,_model.ActiveEditor);Assert.Equal(2,_model.Events.Count);Assert.Equal(3,_dialogs.EmbeddedPrompts);
    }
    [Fact]
    public void SaveAsCannotOverwriteReferencedMediaAfterReopeningWithoutNativeProviders()
    {
        var media=Path.Combine(_root,"episode.mkv");byte[] original=[1,2,3,4];File.WriteAllBytes(media,original);
        var subtitle=Path.Combine(_root,"project.ass");File.WriteAllText(subtitle,AssDocument.CreateEmpty().Serialize()+"[Aegisub Project Garbage]\r\nVideo File: ?script/episode.mkv\r\nAudio File: ?script/project.ass\r\n");
        Assert.True(_model.OpenSubtitle(subtitle));var before=_model.ActiveEditor!.Document.Serialize();
        Assert.False(_model.SaveActiveSubtitle(media));Assert.Equal(original,File.ReadAllBytes(media));Assert.Equal(before,_model.ActiveEditor.Document.Serialize());Assert.Equal(subtitle,_workspace.ActiveDocument!.Path);
        Assert.True(_model.SaveActiveSubtitle(subtitle));Assert.Equal(before,File.ReadAllText(subtitle));
    }
    [Fact]
    public async Task InvalidContainerOrTrackDoesNotReplaceExistingDocumentOrDraft()
    {
        var id=_model.ActiveDocumentId;var editor=_model.ActiveEditor;var draft=_model.Draft;var count=_workspace.Documents.Count;
        var fixture=Path.Combine(AppContext.BaseDirectory,"Fixtures","Matroska","episode.mkv");
        Assert.False(await _model.Registry.InvokeAsync("subtitle/open/video",new(id),new OpenEmbeddedSubtitlesRequest(fixture,999,false)));
        var malformed=Path.Combine(_root,"malformed.mkv");File.WriteAllBytes(malformed,[0x1A,0x45,0xDF,0xA3,0x8F]);
        Assert.False(await _model.Registry.InvokeAsync("subtitle/open/video",new(id),new OpenEmbeddedSubtitlesRequest(malformed,1,false)));
        using var cancellation=new CancellationTokenSource();cancellation.Cancel();
        await _model.Registry.InvokeAsync("subtitle/open/video",new(id),new OpenEmbeddedSubtitlesRequest(fixture,2,false),cancellation.Token);
        Assert.Equal(id,_model.ActiveDocumentId);Assert.Same(editor,_model.ActiveEditor);Assert.Same(draft,_model.Draft);Assert.Equal(count,_workspace.Documents.Count);Assert.False(_model.OpeningSubtitle);
    }
}
