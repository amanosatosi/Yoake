using Yoake.Core.Media;
using Yoake.Core.Settings;
using Yoake.Core.Workspace;

namespace Yoake.UI.ViewModels;

public sealed partial class MainWindowViewModel
{
    private WorkspacePersistenceStore _workspaceStore = null!;
    private WorkspacePersistence _workspacePersistence = new();
    private bool _restoringWorkspace;
    // Secondary processes must not overwrite the primary window’s tab list.
    public bool IndependentWindow {get;set;}

    public WindowPlacement? MainWindowPlacement => _workspacePersistence.MainWindow;
    public WindowPlacement? DetachedVideoPlacement => _workspacePersistence.DetachedVideo;
    public WorkspacePaneState SavedWorkspacePanes => _workspacePersistence.Panes;

    private void InitializeWorkspacePersistence()
    {
        _workspaceStore = new(Path.Combine(_paths.User, "workspace.json"));
        _workspacePersistence = _workspaceStore.Load(error => _registry.ReportFailure("workspace/restore", error));
        _timingByFrames = _workspacePersistence.TimingByFrames;
    }

    private void SaveWorkspacePersistence()
    {
        if(IndependentWindow)return;
        try { _workspaceStore.Save(_workspacePersistence); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or System.Text.Json.JsonException)
        { _registry.ReportFailure("workspace/save", error); }
    }

    public void RememberMainWindowPlacement(WindowPlacement value)
    {
        _workspacePersistence = _workspacePersistence with { MainWindow = value.Normalize() };
        SaveWorkspacePersistence();
    }

    public void RememberDetachedVideoPlacement(WindowPlacement value)
    {
        _workspacePersistence = _workspacePersistence with { DetachedVideo = value.Normalize() };
        SaveWorkspacePersistence();
    }

    public void RememberWorkspacePanes(WorkspacePaneState value)
    {
        _workspacePersistence = _workspacePersistence with { Panes = value.Normalize() };
        SaveWorkspacePersistence();
    }

    private void RememberTimingMode(bool frames)
    {
        _workspacePersistence = _workspacePersistence with { TimingByFrames = frames };
        SaveWorkspacePersistence();
    }

    private void CaptureActiveDocumentView()
    {
        if (_activeId is not {} owner || !_documents.TryGetValue(owner,out var state) ||
            !ReferenceEquals(_activeSubtitleDocument,state.Editor.Document) ||
            _workspace.Documents.FirstOrDefault(s=>s.Id==owner)?.Path is not {} path) return;
        // Do not snapshot the initial half-restored media or an abandoned
        // provisional document when the user switches tabs during indexing.
        if (state.PendingLocalView is not null || state.Loading is not null ||
            state.VideoLoading is not null || state.AudioLoading is not null) return;
        var stamp=DocumentViewState.Stamp(path);
        if(stamp==0)return;
        var row=Math.Max(0,state.Editor.Document.Events.IndexOf(SelectedEvent!));
        var scroll=Dialogs?.GetSubtitleGridScrollRow()??state.GridScrollRow;
        state.GridScrollRow=scroll; state.HasProjectScroll=true;
        var view=state.VideoView;
        var video=state.Media?.HasVideo==true;
        var old=_workspacePersistence.Find(path);
        // When linked media was declined or unavailable, retain its existing
        // saved view instead of replacing it with an empty host's defaults.
        var snapshot=new DocumentViewState(path,stamp,row,scroll,TextCursor,TextSelectionStart,TextSelectionEnd,
            video?CurrentFrame:old?.VideoFrame,video?view.EffectiveWindowZoom:old?.VideoZoom,
            video?state.VideoAspect:old?.Aspect,video?view.ContentZoom:old?.ContentZoom??1,
            video?view.PanX:old?.PanX??0,video?view.PanY:old?.PanY??0,
            video?view.Detached:old?.Detached??false,
            state.Media?.HasAudio==true?state.AudioStart:old?.AudioStart??state.AudioStart,
            state.Media?.HasAudio==true?state.AudioSpan:old?.AudioSpan??state.AudioSpan);
        _workspacePersistence=_workspacePersistence.Remember(snapshot);
    }

    private void RestoreLocalDocumentView(string path,DocumentState state)
    {
        if(_workspacePersistence.Find(path) is not {} saved)return;
        var events=state.Editor.Document.Events;
        if(events.Count>0)
        {
            state.Selected=events[Math.Clamp(saved.ActiveRow,0,events.Count-1)];
            state.GridScrollRow=Math.Clamp(saved.ScrollRow,0,events.Count-1);
            state.HasProjectScroll=true;
            _textPositions.Remove(state.Selected);
            _textPositions.Add(state.Selected,new(saved.Caret,saved.SelectionStart,saved.SelectionEnd));
        }
        state.PendingLocalView=saved;
        var project=state.PendingProjectView??new SubtitleProjectView(null,null,null,null,null);
        state.PendingProjectView=project with
        {
            VideoPosition=saved.VideoFrame??project.VideoPosition,
            VideoZoom=saved.VideoZoom??project.VideoZoom,
            Aspect=saved.Aspect??project.Aspect
        };
        state.AudioStart=saved.AudioStart;state.AudioSpan=saved.AudioSpan;
    }

    private void RestoreLocalMediaView(Guid owner)
    {
        if (_activeId!=owner || !_documents.TryGetValue(owner,out var state) ||
            state.PendingLocalView is not {} saved) return;
        state.PendingLocalView=null;
        if(state.Media?.HasAudio==true)
        {
            state.AudioSpan=saved.AudioSpan;
            state.AudioStart=Math.Clamp(saved.AudioStart,0,Math.Max(0,MediaDurationSeconds-state.AudioSpan));
            OnPropertyChanged(nameof(AudioWindowSeconds));OnPropertyChanged(nameof(AudioHorizontalZoom));
            OnPropertyChanged(nameof(AudioViewport));
        }
        if(state.Media?.HasVideo==true)
        {
            if(!_settings.ForceDefaultVideoZoom)state.VideoView.RestoreContent(saved.ContentZoom,saved.PanX,saved.PanY);
            state.VideoView.Detached=saved.Detached;
            NotifyVideoPresentation();
        }
    }

    private void RememberClosedWorkspace(DocumentSession[] sessions,DocumentSession? active)
    {
        var paths=sessions.Select(s=>s.Path).OfType<string>().Where(File.Exists).ToArray();
        _workspacePersistence=(_workspacePersistence with {OpenTabs=paths,ActiveTab=active?.Path}).Normalize();
        SaveWorkspacePersistence();
    }

    private async Task<bool> RestoreWorkspaceTabsAsync()
    {
        if (_restoringWorkspace) return false;
        _restoringWorkspace=true;
        var saved=_workspacePersistence;
        try
        {
            var opened=false;
            foreach(var path in saved.OpenTabs)
            {
                if(_disposed || OpeningSubtitle || !File.Exists(path)) continue;
                if(await OpenSubtitleForUserAsync(path))opened=true;
                else break; // cancel or failed open must not start another job
            }
            if (opened && !_disposed && saved.ActiveTab is {} active &&
                _workspace.Documents.FirstOrDefault(s=>string.Equals(s.Path,active,StringComparison.OrdinalIgnoreCase)) is {} tab)
                _workspace.Activate(tab.Id);
            return opened;
        }
        finally { _restoringWorkspace=false; }
    }
}
