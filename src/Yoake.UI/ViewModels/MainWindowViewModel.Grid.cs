using Yoake.Core.Commands;
using Yoake.Core.Subtitles;
using Yoake.Core.Settings;
using Yoake.UI.Commands;

namespace Yoake.UI.ViewModels;

public sealed partial class MainWindowViewModel
{
    public sealed record MotionBlockRequest(int Start,string Source);
    public event Action<int>? MotionBlockToggleRequested;
    public bool HasEditOperation=>_activeId is {} id&&_documents.TryGetValue(id,out var state)&&state.Editing is not null;
    public GridTagDisplayMode GridTagDisplay=>_settings.GridTagDisplay??GridTagDisplayMode.Simplified;
    public bool GridShowLineBreaks => _settings.GridShowLineBreaks;
    public bool GridCompactMotion => BetterView && CompactMotionData && !ShowMotionData;
    public bool FoldEditorTags => BetterView && _settings.FoldEditorTags;
    public bool BetterView=>_settings.BetterView??true;
    public string[] EditorDisplayModes { get; } = ["Raw","Balanced","Simplified"];
    public string EditorDisplayMode
    {
        get => !BetterView ? "Raw" : FoldEditorTags ? "Simplified" : "Balanced";
        set { if (value is "Raw" or "Balanced" or "Simplified" && value != EditorDisplayMode) Actions["edit/display-mode"].Execute(value); }
    }
    public double[]? StyleWindowSize => _settings.StyleWindowSize;
    private void SetEditorDisplayMode(string mode)
    {
        _settings=_settings with { BetterView=mode!="Raw", FoldEditorTags=mode=="Simplified" };
        OnPropertyChanged(nameof(BetterView)); OnPropertyChanged(nameof(FoldEditorTags)); OnPropertyChanged(nameof(EditorDisplayMode)); OnPropertyChanged(nameof(GridCompactMotion));
        _settingsStore.Save(_settings); _registry.NotifyStateChanged();
    }
    public bool ShowMotionData=>_activeId is {} id&&_documents.TryGetValue(id,out var state)&&state.ShowMotionData;
    private void RegisterGridCommands()
    {
        bool Applies(CommandContext context)=>context.DocumentId is null||context.DocumentId==_activeId;
        _registry.Register(new(new("edit/display-mode","Editor display mode","Raw, Balanced or Simplified","Edit"),
            (i,_)=>{if(i.Parameter is string mode && EditorDisplayModes.Contains(mode))SetEditorDisplayMode(mode);return ValueTask.CompletedTask;}));
        Actions["edit/display-mode"]=new RegistryCommand(_registry,"edit/display-mode",CurrentContext,hotkeys:()=>HotkeyProfile);
        _registry.Register(new(new("edit/better-view","Better View","Show line breaks and compact motion data in the edit box","Edit"),
            (_,_)=>{SetEditorDisplayMode(BetterView?"Raw":"Balanced");return ValueTask.CompletedTask;},isChecked:_=>BetterView));
        Actions["edit/better-view"]=new RegistryCommand(_registry,"edit/better-view",CurrentContext,hotkeys:()=>HotkeyProfile);
        const string foldTags = "edit/fold-ass-tags";
        _registry.Register(new(new(foldTags, "Fold ASS Tags", "Show compact override markers in the subtitle edit box", "Edit"),
            (_, _) =>
            {
                SetEditorDisplayMode(FoldEditorTags?"Balanced":"Simplified");
                return ValueTask.CompletedTask;
            }, isChecked: _ => FoldEditorTags));
        Actions[foldTags] = new RegistryCommand(_registry, foldTags, CurrentContext, hotkeys: () => HotkeyProfile);
        _registry.Register(new(new("edit/show-motion-data","Show motion data","Show the full motion tracking tags in the edit box","Edit"),
            (_,_)=>{if(_activeId is {} id&&_documents.TryGetValue(id,out var state)){state.ShowMotionData=!state.ShowMotionData;OnPropertyChanged(nameof(ShowMotionData));OnPropertyChanged(nameof(ExpandMotionData));OnPropertyChanged(nameof(GridCompactMotion));_registry.NotifyStateChanged();}return ValueTask.CompletedTask;},context=>Applies(context)&&BetterView&&CompactMotionData&&_activeId is not null,isChecked:_=>ShowMotionData));
        const string lineBreaks = "grid/display/line-breaks";
        _registry.Register(new(new(lineBreaks, "Show Grid Line Breaks", "Display ASS hard breaks in subtitle grid cells", "Grid"),
            (_, _) =>
            {
                _settings = _settings with { GridShowLineBreaks = !GridShowLineBreaks };
                _settingsStore.Save(_settings);
                OnPropertyChanged(nameof(GridShowLineBreaks));
                return ValueTask.CompletedTask;
            }, isChecked: _ => GridShowLineBreaks));
        Actions[lineBreaks] = new RegistryCommand(_registry, lineBreaks, CurrentContext, hotkeys: () => HotkeyProfile);
        Actions["edit/show-motion-data"]=new RegistryCommand(_registry,"edit/show-motion-data",CurrentContext,hotkeys:()=>HotkeyProfile);
        bool CurrentMotionBlock(MotionBlockRequest request) => Draft?.Text is { } text && request.Start>=0 &&
            request.Start<=text.Length-request.Source.Length && text.AsSpan(request.Start,request.Source.Length).SequenceEqual(request.Source.AsSpan());
        _registry.Register(new(new("edit/motion-block/toggle","Show or collapse motion tracking","Toggle the selected motion block","Edit"),
            (i,_)=>{if(i.Parameter is MotionBlockRequest block&&CurrentMotionBlock(block))MotionBlockToggleRequested?.Invoke(block.Start);return ValueTask.CompletedTask;},
            context=>Applies(context)&&BetterView&&SelectedEvent is not null));
        Actions["edit/motion-block/toggle"]=new RegistryCommand(_registry,"edit/motion-block/toggle",CurrentContext,hotkeys:()=>HotkeyProfile);
        _registry.Register(new(new("edit/motion-block/copy","Copy motion tracking tags","Copy this motion block","Edit"),
            async (i,_)=>{if(i.Parameter is MotionBlockRequest block&&CurrentMotionBlock(block)&&Dialogs is not null)await Dialogs.WriteClipboardAsync(block.Source);},
            context=>Applies(context)&&BetterView&&SelectedEvent is not null));
        Actions["edit/motion-block/copy"]=new RegistryCommand(_registry,"edit/motion-block/copy",CurrentContext,hotkeys:()=>HotkeyProfile);
        foreach(var (id,label,mode) in new[]{("grid/tags/show","Full tags",GridTagDisplayMode.Full),
            ("grid/tags/simplify","Simplified tags",GridTagDisplayMode.Simplified),("grid/tags/hide","Hide tags",GridTagDisplayMode.Hidden)})
        {
            _registry.Register(new(new(id,label,"Subtitle grid tag display: "+label,"Grid"),
                (_,_)=>{SetGridTagDisplay(mode);return ValueTask.CompletedTask;},isChecked:_=>GridTagDisplay==mode));
            Actions[id]=new RegistryCommand(_registry,id,CurrentContext,hotkeys:()=>HotkeyProfile);
        }
        _registry.Register(new(new("grid/tag/cycle_hiding","Cycle tag display","Cycle full, simplified and hidden grid tags","Grid"),
            (_,_)=>{SetGridTagDisplay((GridTagDisplayMode)(((int)GridTagDisplay+1)%3));return ValueTask.CompletedTask;}));
        Actions["grid/tag/cycle_hiding"]=new RegistryCommand(_registry,"grid/tag/cycle_hiding",CurrentContext,hotkeys:()=>HotkeyProfile);
        foreach(var key in Enum.GetValues<SubtitleSortKey>())
        foreach(var selected in new[]{false,true})
        {
            var sortKey=key;var selectedOnly=selected;
            var id="grid/sort/"+(key==SubtitleSortKey.TextStripped?"text_stripped":key.ToString().ToLowerInvariant())+(selected?"/selected":"");
            _registry.Register(new(new(id,"Sort "+(selected?"selected":"all")+" by "+key.ToString().ToLowerInvariant(),"Stable sort of "+(selected?"each selected block":"all subtitle lines"),"Grid"),
                async(_,token)=>await SortLinesAsync(sortKey,selectedOnly,token),context=>Applies(context)&&_gesture is null&&(selectedOnly?Selection().Length:Events.Count)>=2));
            Actions[id]=new RegistryCommand(_registry,id,CurrentContext,hotkeys:()=>HotkeyProfile);
        }
        _registry.Register(new(new("grid/swap","Swap selected lines","Swap exactly two selected subtitle lines","Grid"),
            (_,_)=>{RunEdit(editor=>editor.SwapLines(Selection()));return ValueTask.CompletedTask;},context=>Applies(context)&&_gesture is null&&Selection().Length==2));
        Actions["grid/swap"]=new RegistryCommand(_registry,"grid/swap",CurrentContext,hotkeys:()=>HotkeyProfile);
        _registry.Register(new(new("editor/cancel-operation","Cancel operation","Cancel the current document's background editing operation","Edit"),
            (_,_)=>{if(_activeId is {} id&&_documents.TryGetValue(id,out var state))state.Editing?.Cancel();return ValueTask.CompletedTask;},context=>Applies(context)&&HasEditOperation));
        Actions["editor/cancel-operation"]=new RegistryCommand(_registry,"editor/cancel-operation",CurrentContext,hotkeys:()=>HotkeyProfile);
    }
    private void SetGridTagDisplay(GridTagDisplayMode mode)
    {
        if(GridTagDisplay==mode)return;
        _settings=_settings with{GridTagDisplay=mode};OnPropertyChanged(nameof(GridTagDisplay));_settingsStore.Save(_settings);
    }
    private async Task SortLinesAsync(SubtitleSortKey key,bool selected,CancellationToken parent)
    {
        if(_activeId is not {} id||!_documents.TryGetValue(id,out var state)||!CommitDraft())return;
        state.Editing?.Cancel();var cancellation=CancellationTokenSource.CreateLinkedTokenSource(parent);state.Editing=cancellation;
        OnPropertyChanged(nameof(HasEditOperation));_registry.NotifyStateChanged();
        var editor=state.Editor;SubtitleSortOrder? order=null;
        try
        {
            var snapshot=editor.CaptureSort(key,selected?Selection():null);
            SubtitleStatus="Sorting subtitles…";
            var job=_jobs.Run("Sort subtitles",token=>{order=snapshot.Calculate(token);return Task.CompletedTask;},cancellation.Token);
            await job.Completion;cancellation.Token.ThrowIfCancellationRequested();
            if(_disposed||!_documents.TryGetValue(id,out var live)||!ReferenceEquals(live,state))return;
            if(_activeId==id)RunEdit(active=>active.ApplySort(order!));else editor.ApplySort(order!);
            if(_activeId==id)SubtitleStatus="Subtitles sorted.";
        }
        catch(OperationCanceledException)when(cancellation.IsCancellationRequested)
        {
            if(parent.IsCancellationRequested)throw;
            if(!_disposed&&_activeId==id&&ReferenceEquals(state.Editing,cancellation))SubtitleStatus="Sort canceled.";
        }
        finally
        {
            if(ReferenceEquals(state.Editing,cancellation))state.Editing=null;cancellation.Dispose();
            OnPropertyChanged(nameof(HasEditOperation));_registry.NotifyStateChanged();
        }
    }
}
