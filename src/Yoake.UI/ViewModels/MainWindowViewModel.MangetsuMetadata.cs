using Yoake.Core.Subtitles;
using Yoake.UI.Commands;

namespace Yoake.UI.ViewModels;

public sealed record MangetsuMetadataEdit(Guid Owner,long Revision,MangetsuMetadataKind Kind,string Target,string Text,bool Remove=false);
public sealed partial class MainWindowViewModel
{
    private HashSet<AssEvent> _hiddenStyleEvents = [];
    private IReadOnlyList<AssEvent>? _visibleGridEvents;
    private LineFoldIndex? _gridFoldIndex;
    public bool ShowMangetsuMetadata => _settings.ShowMangetsuMetadata;
    public IReadOnlyList<AssEvent> GridEvents => _visibleGridEvents ?? Events;
    private bool HasHiddenMetadataDraft => Draft?.IsChanged == true && SelectedEvent is { } selected && _hiddenStyleEvents.Contains(selected);

    // Grid indices are a view coordinate. ASS project row state continues to
    // use source order so it survives a visibility change and round-trips.
    internal int GridPosition(int sourceNumber)
    {
        var rows = GridEvents;
        var first = 0;
        var last = rows.Count;
        while (first < last)
        {
            var middle = first + (last - first) / 2;
            if (rows[middle].Number < sourceNumber) first = middle + 1;
            else last = middle;
        }
        return first;
    }

    internal int GridIndexOf(AssEvent line)
    {
        var position = GridPosition(line.Number);
        return position < GridEvents.Count && ReferenceEquals(GridEvents[position], line) ? position : -1;
    }

    private void RefreshMetadataVisibility(bool orderChanged = false, bool notify = true)
    {
        HashSet<AssEvent> hidden = !ShowMangetsuMetadata && _activeSubtitleDocument is { } document ? MangetsuMetadata.HiddenStyleEvents(document) : [];
        var folds = _activeSubtitleDocument?.LineFolds;
        if (!orderChanged && ReferenceEquals(_gridFoldIndex, folds) && _hiddenStyleEvents.SetEquals(hidden)) return;
        _hiddenStyleEvents = hidden;
        _gridFoldIndex = folds;
        var wasProjected = _visibleGridEvents is not null;
        _visibleGridEvents = hidden.Count == 0 && folds?.Folds.Any(fold => fold.IsCollapsed) != true ? null :
            Events.Where(line => !hidden.Contains(line) && FoldHeaderFor(line) is null).ToArray();
        if (!notify || !wasProjected && _visibleGridEvents is null) return;
        var synchronizing = IsSynchronizingSelection;
        IsSynchronizingSelection = true;
        try { OnPropertyChanged(nameof(GridEvents)); }
        finally { IsSynchronizingSelection = synchronizing; }
    }

    private AssEvent? FoldHeaderFor(AssEvent line) => _gridFoldIndex?.CollapsedAncestor(line) is { } header &&
        !_hiddenStyleEvents.Contains(header) ? header : null;

    private void UpdateMetadataVisibility()
    {
        RefreshMetadataVisibility();
        if (SelectedEvent is { } selected && _hiddenStyleEvents.Contains(selected) && Draft?.IsChanged != true)
        {
            var old = _suppressSelectionSeek;
            var synchronizing = IsSynchronizingSelection;
            _suppressSelectionSeek = true;
            IsSynchronizingSelection = true;
            try { Select(GridEvents.FirstOrDefault(line => line.Number > selected.Number) ?? GridEvents.LastOrDefault()); }
            finally { _suppressSelectionSeek = old; IsSynchronizingSelection = synchronizing; }
        }
        if (VisualState is { } state) state.Search.Match = null;
        OnPropertyChanged(nameof(ShowMangetsuMetadata));
    }

    private void RegisterMangetsuMetadataCommands()
    {
        const string show = "grid/display/mangetsu-metadata";
        _registry.Register(new(new(show, "Show Mangetsu Metadata", "Show the initial Mangetsu style declarations in the grid", "View"), (_, _) =>
        {
            _settings = _settings with { ShowMangetsuMetadata = !ShowMangetsuMetadata };
            UpdateMetadataVisibility();
            _settingsStore.Save(_settings);
            _registry.NotifyStateChanged();
            return ValueTask.CompletedTask;
        }, context => _activeId is not null && !HasGesture && !HasEditOperation && (context.DocumentId is null || context.DocumentId == _activeId),
            isChecked: _ => ShowMangetsuMetadata));
        Actions[show] = new RegistryCommand(_registry, show, CurrentContext, hotkeys: () => HotkeyProfile);
        _registry.Register(new(new("mangetsu/metadata","Mangetsu Metadata…","Edit style-extension and actor defaults","Tools"),async (_,token)=>
        { if(Dialogs is not null&&_activeId is {} id&&CommitDraft())await Dialogs.ShowMangetsuMetadataAsync(this,id,token); },context=>_activeId is not null&&!HasGesture&&(context.DocumentId is null||context.DocumentId==_activeId)));
        Actions["mangetsu/metadata"]=new RegistryCommand(_registry,"mangetsu/metadata",CurrentContext,hotkeys:()=>HotkeyProfile);
        _registry.Register(new(new("mangetsu/metadata/apply","Apply Mangetsu metadata","Change renderer metadata in one undo step","Tools"),(invocation,token)=>
        {
            token.ThrowIfCancellationRequested();
            if(invocation.Parameter is not MangetsuMetadataEdit edit||edit.Owner!=_activeId||ActiveEditor is not {} editor||editor.Document.Revision!=edit.Revision||Draft?.IsChanged==true)
                throw new InvalidOperationException("The document changed. Reload metadata before applying.");
            if(edit.Remove)editor.RemoveMangetsuMetadata(edit.Kind,edit.Target);else editor.SetMangetsuMetadata(edit.Kind,edit.Target,edit.Text);
            ReloadDraft();if(edit.Kind==MangetsuMetadataKind.Actor)OnPropertyChanged(nameof(ActorNames));return ValueTask.CompletedTask;
        },context=>_activeId is not null&&!HasGesture&&(context.DocumentId is null||context.DocumentId==_activeId)));
    }
}
