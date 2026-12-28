using System.Windows.Input;
using Yoake.Core.Commands;
using Yoake.Core.Hotkeys;
using Yoake.Core.Subtitles;
using Yoake.Core.Undo;
using Yoake.UI.Commands;

namespace Yoake.UI.ViewModels;

public sealed partial class MainWindowViewModel
{
    public ICommand NewDocumentCommand => Actions[CommandIds.SubtitleNew];
    public ICommand UndoCommand => Actions[CommandIds.EditUndo];
    public ICommand RedoCommand => Actions[CommandIds.EditRedo];
    public ICommand ThemeCycleCommand => Actions[CommandIds.ViewThemeCycle];
    public ICommand PositionToolCommand => Actions[CommandIds.VideoToolPosition];
    public ICommand ClipToolCommand => Actions[CommandIds.VideoToolClip];
    public IReadOnlyList<double> GridColumnWidthOverrides=>_settings.GridColumnWidthOverrides??new double[10];
    public IReadOnlyList<double> GridColumnWidths=>_settings.CompactGridColumnWidths??new[]{_settings.GridColumnWidths[0],36,_settings.GridColumnWidths[3],_settings.GridColumnWidths[4],_settings.GridColumnWidths[5],_settings.GridColumnWidths[6],_settings.GridColumnWidths[7]};
    public double AudioWindowSeconds {get=>_activeId is {} id&&_documents.TryGetValue(id,out var state)?state.AudioSpan:_settings.AudioWindowSeconds??20;set=>InvokeAudioSetting("audio/display/zoom",value);}
    public event EventHandler? AudioZoomChanged;
    private IUndoTransaction? _gesture;
    private SubtitleEditor? _gestureEditor;
    private AssEvent? _gestureLine;
    private string _gestureText = "";
    private long _gestureStart, _gestureEnd;
    private bool _inverseClip;
    public bool InverseClip {get=>_inverseClip;set=>SetField(ref _inverseClip,value);}
    public sealed record TimingGestureUpdate(int Part,double Delta);
    public sealed record PositionGestureUpdate(double X,double Y);
    public sealed record ClipGestureUpdate(int PointIndex,AssPoint Point,AssPoint Anchor);
    // Gesture commands are deliberately synchronous; pointer capture cannot
    // await mutations or permit deferred work to outlive its transaction.
    private void InvokeGesture(string id,object? parameter=null)
    {
        var result=_registry.InvokeAsync(id,CurrentContext(),parameter);
        if(!result.IsCompleted)throw new InvalidOperationException("Gesture command must complete synchronously.");
        result.GetAwaiter().GetResult();
    }
    public bool BeginGesture(string name){InvokeGesture(CommandIds.GestureBegin,name);return _gesture is not null;}
    public void UpdateTimingGesture(int part,double delta)=>InvokeGesture(CommandIds.GestureTiming,new TimingGestureUpdate(part,delta));
    public void UpdatePositionGesture(double x,double y)=>InvokeGesture(CommandIds.GesturePosition,new PositionGestureUpdate(x,y));
    public void UpdateClipGesture(int index,AssPoint point,AssPoint anchor)=>InvokeGesture(CommandIds.GestureClip,new ClipGestureUpdate(index,point,anchor));
    public void EndGesture()=>InvokeGesture(CommandIds.GestureCommit);
    public void CancelGesture()=>InvokeGesture(CommandIds.GestureCancel);
    private bool BeginGestureCore(string name)
    {
        CancelGesture(); if (!CommitDraft() || ActiveEditor is null || SelectedEvent is null) return false;
        _gestureEditor=ActiveEditor; _gestureLine=SelectedEvent; _gestureText=SelectedEvent.Text;
        _gestureStart=SelectedEvent.StartMilliseconds??0; _gestureEnd=SelectedEvent.EndMilliseconds??_gestureStart;
        _visualBaseline=VisibleVisualLines().ToArray();
        _gesture=_gestureEditor.Undo.BeginTransaction(name); if(IsDrawingGesture)OnPropertyChanged(nameof(IsDrawingGesture)); return true;
    }
    private void UpdateTimingGestureCore(int part, double deltaSeconds)
    {
        if (_gesture is null || _gestureEditor is null || _gestureLine is null) return;
        var delta=(long)Math.Round(deltaSeconds*1000/10)*10;
        var start=part==1 ? _gestureStart : Math.Max(0,_gestureStart+delta);
        var end=part==0 ? _gestureEnd : Math.Max(start,_gestureEnd+delta);
        if (part==2 && _gestureStart+delta<0) end=_gestureEnd-_gestureStart;
        start=Math.Min(start,end); _gestureEditor.SetTiming(_gestureLine,start,end);GestureChanged();
    }
    private void UpdatePositionGestureCore(double x,double y)
    {
        if (_gesture is null || _gestureEditor is null || _gestureLine is null || _gestureLine.IsVisualLocked) return;
        _gestureEditor.SetField(_gestureLine,"Text",AssVisualTags.SetPosition(_gestureText,new(x,y)),"Position subtitle");GestureChanged();
    }
    private void UpdateClipGestureCore(int pointIndex,AssPoint point,AssPoint anchor)
    {
        if (_gesture is null || _gestureEditor is null || _gestureLine is null || _gestureLine.IsVisualLocked) return;
        var text=pointIndex==-2 ? AssVisualTags.TranslateClip(_gestureText,new(point.X-anchor.X,point.Y-anchor.Y)) : pointIndex>=0 ? AssVisualTags.MoveClipPoint(_gestureText,pointIndex,point) : AssVisualTags.SetRectangle(_gestureText,InverseClip,anchor,point);
        _gestureEditor.SetField(_gestureLine,"Text",text,"Edit subtitle clip");GestureChanged();
    }
    private void GestureChanged(){InvalidateSubtitlePreview(true);OnPropertyChanged(nameof(PreviewRevision));UpdateAudioPlaybackEnd();}
    private void EndGestureCore() { var gesture=_gesture; _gesture=null; try { gesture?.Commit(); } finally { gesture?.Dispose(); _visualBaseline=[]; ReloadDraft(); OnPropertyChanged(nameof(IsDrawingGesture)); GestureEnded?.Invoke(this,EventArgs.Empty); } }
    private void CancelGestureCore() { FinishDialogTimeChange();FinishKaraokeGesture(false);FinishAudioTimingGesture(false);var gesture=_gesture; _gesture=null; gesture?.Dispose(); _visualBaseline=[]; if(gesture is not null){ReloadDraft();OnPropertyChanged(nameof(IsDrawingGesture));GestureEnded?.Invoke(this,EventArgs.Empty);} }
    public (double Width,double Height) ScriptSize => (int.TryParse(_activeSubtitleDocument?.GetScriptInfo("PlayResX"),out var w)&&w>0?w:384,int.TryParse(_activeSubtitleDocument?.GetScriptInfo("PlayResY"),out var h)&&h>0?h:288);
    private AssEvent[] Selection() => SelectedEvents.Where(Events.Contains).DefaultIfEmpty(SelectedEvent).OfType<AssEvent>()
        .Where(line => !_hiddenStyleEvents.Contains(line) && FoldHeaderFor(line) is null).Distinct().ToArray();
    private void Select(AssEvent? line) { SetSelectedEvents(line is null?Array.Empty<AssEvent>():new[]{line}); SelectedEvent=line; }
    private void Navigate(int delta)
    {
        if(!CommitDraft())return;
        var rows=GridEvents;
        if(rows.Count==0)return;
        var selected=SelectedEvent;
        var index=selected is null?-1:GridIndexOf(selected);
        if(index<0&&selected is not null)index=GridPosition(selected.Number)-(delta>0?1:0);
        Select(rows[Math.Clamp(index+delta,0,rows.Count-1)]);
    }
    private void RunEdit(Action<SubtitleEditor> edit)
    {
        if(!CommitDraft() || ActiveEditor is null)return; CancelGesture();
        var history=ActiveEditor.Undo;var revision=history.HistoryRevision;
        IsSynchronizingSelection=true;
        try{edit(ActiveEditor);}finally{IsSynchronizingSelection=false;}
        if(SelectedEvent is not null && !Events.Contains(SelectedEvent))Select(GridEvents.FirstOrDefault());
        SetSelectedEvents(SelectedEvents.Where(Events.Contains).ToArray());
        ReloadDraft(); OnPropertyChanged(nameof(SelectedEvent)); OnPropertyChanged(nameof(ActorNames));
        history.RefreshLatestContext(revision);
    }
    private sealed record HistoryLocation(AssEvent? Active, AssEvent[] Selection, int Row, int Caret, int Start, int End);
    private HistoryLocation CaptureHistoryLocation() => new(SelectedEvent, SelectedEvents.ToArray(),
        SelectedEvent is {} active ? GridPosition(active.Number) : 0, TextCursor, TextSelectionStart, TextSelectionEnd);

    private void ApplyHistory(bool redo)
    {
        var history=_undo;
        var previous=CaptureHistoryLocation();
        var suppress=_suppressSelectionSeek;
        var syncing=IsSynchronizingSelection;
        IsSynchronizingSelection=true;
        _suppressSelectionSeek=true;
        try
        {
            if(!(redo?history.Redo():history.Undo()))return;
            var location=history.RestoredContext as HistoryLocation ?? previous;
            AssEvent? Visible(AssEvent? row)
            {
                if(row is null||!Events.Contains(row))return null;
                var visible=FoldHeaderFor(row)??row;
                return GridIndexOf(visible)>=0?visible:null;
            }
            var active=Visible(location.Active)??GridEvents.ElementAtOrDefault(Math.Clamp(location.Row,0,Math.Max(0,GridEvents.Count-1)));
            // Semantic selections can include hidden metadata and folded rows.
            // Only the active row must be visible; the grid adapter filters its
            // own visual selection without discarding these document identities.
            var selection=location.Selection.Where(Events.Contains).Distinct().ToArray();
            SelectedEvent=active;
            SetSelectedEvents(selection.Length>0||active is null||location.Selection.Length==0?selection:[active]);
            ReloadDraft();
            if(active is not null&&ReferenceEquals(active,location.Active))
            {
                var length=Draft?.Text.Length??0;
                TextCursor=Math.Clamp(location.Caret,0,length);
                TextSelectionStart=Math.Clamp(location.Start,0,length);
                TextSelectionEnd=Math.Clamp(location.End,0,length);
                SearchSelectionApplied?.Invoke(this,EventArgs.Empty);
            }
            OnPropertyChanged(nameof(SelectedEvent));OnPropertyChanged(nameof(StyleNames));OnPropertyChanged(nameof(ActorNames));
        }
        finally{IsSynchronizingSelection=syncing;_suppressSelectionSeek=suppress;}
    }
    private void RegisterEditorCommands()
    {
        RegisterViewCommands();
        void R(string id,string label,Func<CommandInvocation,ValueTask> action,Func<bool>? available=null,Func<string>? display=null,Func<bool>? isChecked=null)
        {
            _registry.Register(new AppCommand(new(id,label,label,id.Split('/')[0]),(i,_)=>action(i),_=>available?.Invoke()??true,
                isChecked is null?null:_=>isChecked(),display is null?null:_=>display()));
            Actions[id]=new RegistryCommand(_registry,id,CurrentContext,hotkeys:()=>HotkeyProfile);
        }
        void S(string id,string label,Action action,Func<bool>? available=null,Func<string>? display=null,Func<bool>? isChecked=null)=>R(id,label,_=>{action();return ValueTask.CompletedTask;},available,display,isChecked);
        R("styles/layout","Remember style list proportions",i=>
        {
            if(i.Parameter is double[] weights&&weights.Length==3&&weights.All(w=>double.IsFinite(w)&&w>0))
            {_settings=(_settings with{StylePaneWeights=(double[])weights.Clone()}).Normalize();_settingsStore.Save(_settings);}
            return ValueTask.CompletedTask;
        });
        R("styles/window-size","Remember Style Manager window size",i=>
        {
            if(i.Parameter is double[] size&&size.Length==2&&size.All(v=>double.IsFinite(v)&&v>0))
            {_settings=(_settings with{StyleWindowSize=(double[])size.Clone()}).Normalize();_settingsStore.Save(_settings);}
            return ValueTask.CompletedTask;
        });
        bool HasLine()=>HasSelectedEvent && !HasGesture;
        foreach(var setting in new[]{"audio/volume","audio/mute","audio/display/height","audio/display/intensity","audio/display/zoom","audio/volume/link"})
        {var id=setting;R(id,id,i=>{SaveAudioSetting(id,i.Parameter);return ValueTask.CompletedTask;});}
        S(CommandIds.TextHardNewline,"Insert ASS hard newline",()=>InsertNewline(@"\N"),HasLine);
        S(CommandIds.TextSoftNewline,"Insert ASS soft newline",()=>InsertNewline(@"\n"),HasLine);
        S(CommandIds.FormatBold,"Bold",()=>ToggleFormat("b"),HasLine);
        S(CommandIds.FormatItalic,"Italic",()=>ToggleFormat("i"),HasLine);
        S(CommandIds.FormatUnderline,"Underline",()=>ToggleFormat("u"),HasLine);
        S(CommandIds.FormatStrikeout,"Strikeout",()=>ToggleFormat("s"),HasLine);
        RegisterFormattingDialogCommands();
        S(CommandIds.FormatReset,"Reset to line style",()=>FormatText("Reset formatting",(text,start,end,style)=>AssFormatting.Reset(text,start,end,style,ResolveFormatStyle),true),HasLine);
        R(CommandIds.EditComment,"Comment / Uncomment Lines",invocation=>{if(invocation.Parameter is bool desired)RunEdit(e=>{var rows=CaptureBatchTargets(SelectedEvent!).Where(line=>line.IsComment!=desired).ToArray();if(rows.Length>0)e.ToggleComment(rows);});return ValueTask.CompletedTask;},HasLine);

        void GestureStep(Action action){try{action();}catch{CancelGestureCore();throw;}}
        R(CommandIds.GestureBegin,"Begin editor gesture",i=>{BeginGestureCore(i.Parameter as string??"Edit subtitle");return ValueTask.CompletedTask;});
        R(CommandIds.GestureTiming,"Drag subtitle timing",i=>{if(i.Parameter is TimingGestureUpdate p)GestureStep(()=>UpdateTimingGestureCore(p.Part,p.Delta));return ValueTask.CompletedTask;});
        R(CommandIds.GesturePosition,"Drag subtitle position",i=>{if(i.Parameter is PositionGestureUpdate p)GestureStep(()=>UpdatePositionGestureCore(p.X,p.Y));return ValueTask.CompletedTask;});
        R(CommandIds.GestureClip,"Drag subtitle clip",i=>{if(i.Parameter is ClipGestureUpdate p)GestureStep(()=>UpdateClipGestureCore(p.PointIndex,p.Point,p.Anchor));return ValueTask.CompletedTask;});
        R("video/visual/update","Update visual typesetting gesture",i=>{if(i.Parameter is Func<VisualLine,string> edit)GestureStep(()=>UpdateVisualGestureCore(edit));return ValueTask.CompletedTask;});
        S(CommandIds.GestureCommit,"Commit editor gesture",EndGestureCore);
        S(CommandIds.GestureCancel,"Cancel editor gesture",CancelGestureCore);
        R(CommandIds.GridColumnWidths,"Resize subtitle columns",i=>
        {
            if(i.Parameter is double[] automatic&&automatic.Length==10&&automatic.All(w=>double.IsFinite(w)&&(w==0||w>=24&&w<=600)))
            {_settings=_settings with{GridColumnWidthOverrides=(double[])automatic.Clone()};_settingsStore.Save(_settings);}
            else if(i.Parameter is double[] widths&&widths.Length==7&&widths.All(w=>double.IsFinite(w)&&w>=24&&w<=600))
            {_settings=_settings with{CompactGridColumnWidths=(double[])widths.Clone()};_settingsStore.Save(_settings);}
            return ValueTask.CompletedTask;
        });
        S(CommandIds.SubtitleNew,"New",CreateNewDocument);
        R(CommandIds.SubtitleOpen,"Open…",async i=>{var path=i.Parameter as string ?? (Dialogs is null?null:await Dialogs.OpenSubtitleAsync()); if(path is not null)await OpenSubtitleForUserAsync(path);});
        S("subtitle/cancel-open","Cancel opening",CancelSubtitleOpen,()=>OpeningSubtitle);
        R(CommandIds.SubtitleSave,"Save",async _=>{await SaveAsync();});
        R(CommandIds.SubtitleSaveAs,"Save As…",async _=>{await SaveAsync(true);});
        R(CommandIds.SubtitleClose,"Close tab",async i=>{if(i.Parameter is Guid id)await CloseDocumentAsync(id);else if(_activeId is {} active)await CloseDocumentAsync(active);});
        R(CommandIds.SubtitleRevert,"Reload from disk…",async _=>{if(!CommitDraft() || ActiveSubtitlePath is not {} path || Dialogs is null || !await Dialogs.ConfirmRevertAsync())return; var codePage=ActiveEditor?.Document.EncodingCodePage??65001;var doc=SubtitleEncodings.IsUnicode(codePage)?AssDocument.Load(path):AssDocument.Load(path,SubtitleEncodings.Get(codePage)); var session=_workspace.ActiveDocument!; var state=_documents[session.Id]; Attach(session,doc); var replacement=_documents[session.Id]; replacement.Media=state.Media; replacement.VideoAspect=state.VideoAspect;replacement.VideoView=state.VideoView;replacement.VideoProviderRevision=state.VideoProviderRevision; state.FrameExtraction?.Cancel(); replacement.Waveform=state.Waveform; replacement.Time=state.Time; state.VideoLoading?.Cancel();state.AudioLoading?.Cancel();state.Loading?.Cancel(); _activeId=null; SynchronizeActiveDocument();},()=>ActiveSubtitlePath is not null);
        R(CommandIds.WorkspaceActivateTab,"Activate tab",i=>{CancelGesture();if(i.Parameter is Guid id && CommitDraft())_workspace.Activate(id);return ValueTask.CompletedTask;});
        S(CommandIds.EditUndo,"Undo",()=>{var wasGesture=HasGesture;CancelGesture();if(wasGesture)return; if(Draft?.IsChanged==true){ReloadDraft();return;} ApplyHistory(false);},()=>Draft?.IsChanged==true || _undo.CanUndo || HasGesture,
            ()=>_gesture is not null?"Undo gesture":Draft?.IsChanged==true?"Undo draft":_undo.NextUndoName is {} name?"Undo "+name:"Nothing to undo");
        S(CommandIds.EditRedo,"Redo",()=>{CancelGesture(); if(CommitDraft())ApplyHistory(true);},()=>_undo.CanRedo,
            ()=>_undo.NextRedoName is {} name?"Redo "+name:"Nothing to redo");
        S(CommandIds.EditCommit,"Commit line",()=>CommitDraft(),HasLine);
        S(CommandIds.EditCommitNext,"Commit and next",CommitEditingNext,HasLine);
        S(CommandIds.EditCancel,"Cancel edit / gesture",()=>{CancelGesture(); ReloadDraft();});
        S(CommandIds.GridLineNext,"Next subtitle",()=>Navigate(1));
        S(CommandIds.GridLinePrevious,"Previous subtitle",()=>Navigate(-1));
        S(CommandIds.GridInsertBefore,"Insert before",()=>RunEdit(e=>Select(e.Insert(SelectedEvent,false,(long)(CurrentTimeSeconds*1000)))));
        S(CommandIds.GridInsertAfter,"Insert after",()=>RunEdit(e=>Select(e.Insert(SelectedEvent,true,SelectedEvent?.EndMilliseconds??(long)(CurrentTimeSeconds*1000)))));
        foreach(var after in new[]{false,true})
        {
            var id=after?"subtitle/insert/after/videotime":"subtitle/insert/before/videotime";
            _registry.Register(new AppCommand(new(id,after?"Insert after at video time":"Insert before at video time","Insert a subtitle at the current video frame","Subtitle"),
                (_,token)=>{token.ThrowIfCancellationRequested();RunEdit(e=>Select(e.InsertAtVideoTime(SelectedEvent!,after,ActiveFrameTiming().SubtitleBoundary(CurrentFrame,Yoake.Core.Media.FrameTimeKind.Start),_settings.AudioDefaultDuration??3000)));return ValueTask.CompletedTask;},
                context=>_activeId is { } active && (context.DocumentId is null||context.DocumentId==active) && HasLine() && _media?.HasVideo==true && CanShiftByFrames && FrameTimes.Count>0));
            Actions[id]=new RegistryCommand(_registry,id,CurrentContext,hotkeys:()=>HotkeyProfile);
        }
        S(CommandIds.GridDuplicate,"Duplicate",()=>RunEdit(e=>{var copies=e.Duplicate(Selection()); SelectCopies(copies);}),HasLine);
        S(CommandIds.GridDelete,"Delete selected",()=>RunEdit(e=>{var index=SelectedEvent is null?0:GridPosition(SelectedEvent.Number); e.Delete(Selection());Select(GridEvents.ElementAtOrDefault(Math.Min(index,GridEvents.Count-1)));}),HasLine);
        S(CommandIds.GridToggleComment,"Comment / Uncomment Lines",()=>RunEdit(e=>e.ToggleComment(Selection())),HasLine);
        R(CommandIds.GridInvertComment, "Invert Comment Flags", invocation =>
        {
            if (invocation.Context.DocumentId is null || invocation.Context.DocumentId == _activeId)
                RunEdit(editor => editor.InvertCommentFlags(Selection()));
            return ValueTask.CompletedTask;
        }, HasLine);
        S(CommandIds.GridSplit,"Split at cursor",()=>RunEdit(e=>Select(e.Split(SelectedEvent!,TextCursor))),HasLine);
        S(CommandIds.GridJoin,"Join selected lines",()=>RunEdit(e=>e.Join(Selection())),HasLine);
        S(CommandIds.GridMoveUp,"Move up",()=>RunEdit(e=>e.Move(Selection(),-1)),HasLine);
        S(CommandIds.GridMoveDown,"Move down",()=>RunEdit(e=>e.Move(Selection(),1)),HasLine);
        S(CommandIds.GridSelectAll,"Select all",()=>SetSelectedEvents(GridEvents));
        R(CommandIds.GridCopy,"Copy lines",async _=>{if(CommitDraft()&&Dialogs is not null&&ActiveEditor is {} e)await Dialogs.WriteClipboardAsync(e.Copy(Selection()));},HasLine);
        R(CommandIds.GridCut,"Cut lines",async _=>{if(CommitDraft()&&Dialogs is not null&&ActiveEditor is {} e){await Dialogs.WriteClipboardAsync(e.Copy(Selection()));RunEdit(editor=>editor.Delete(Selection()));}},HasLine);
        R(CommandIds.GridPaste,"Paste lines",async _=>{if(Dialogs is not null&&await Dialogs.ReadClipboardAsync() is {} text)RunEdit(e=>{var copies=e.Paste(text,SelectedEvent);if(copies.Count>0)SelectCopies(copies);});});
        R(CommandIds.MediaOpen,"Open video/audio…",async _=>{var path=Dialogs is null?null:await Dialogs.OpenMediaAsync();if(path is not null)await OpenMediaAsync(path);});
        // Playback is a continuing activity; registry invocation completes once started.
        RegisterVideoNavigationCommands();
        S(CommandIds.TimingSetStart,"Set start to current time",()=>RunEdit(e=>{var time=(long)(CurrentTimeSeconds*1000);using var update=e.BeginUpdate();using var t=e.Undo.BeginTransaction("Set line start");foreach(var line in CaptureBatchTargets(SelectedEvent!))e.SetTiming(line,time,Math.Max(time,line.EndMilliseconds??0));t.Commit();}),HasLine);
        S(CommandIds.TimingSetEnd,"Set end to current time",()=>RunEdit(e=>{var time=(long)(CurrentTimeSeconds*1000);using var update=e.BeginUpdate();using var t=e.Undo.BeginTransaction("Set line end");foreach(var line in CaptureBatchTargets(SelectedEvent!))e.SetTiming(line,Math.Min(time,line.StartMilliseconds??0),time);t.Commit();}),HasLine);
        R(CommandIds.StylesManage,"Styles Manager…",async _=>{if(CommitDraft()&&Dialogs is not null&&ActiveEditor is {} editor){await Dialogs.ShowStylesAsync(editor);OnPropertyChanged(nameof(StyleNames));ReloadDraft();}});
        R(CommandIds.ScriptInfoEdit,"Script Info…",async _=>{if(CommitDraft()&&Dialogs is not null&&ActiveEditor is {} editor)await Dialogs.ShowScriptInfoAsync(editor);});
        R(CommandIds.EditFind,"Find / Replace…",async _=>{if(CommitDraft()&&Dialogs is not null)await Dialogs.ShowFindAsync(this);});
        S(CommandIds.AudioZoomIn,"Zoom audio in",()=>AudioWindowSeconds=Math.Max(0.02,AudioWindowSeconds/2));
        S(CommandIds.AudioZoomOut,"Zoom audio out",()=>AudioWindowSeconds=Math.Min(3600,AudioWindowSeconds*2));
        RegisterVisualToolCommands();
        S("video/position/toggle-move","Toggle position / movement",ToggleVisualMove,HasLine);
        S("video/clip/invert","Invert selected clips",InvertVisualClip,HasLine);
        S(CommandIds.ViewThemeCycle,"Cycle theme",()=>{_settings=_settings with{Theme=_theme.Next()};_settingsStore.Save(_settings);});

    }
    private static string? FindSiblingMedia(string subtitlePath)
    {
        var directory=Path.GetDirectoryName(subtitlePath)??"";
        var stem=Path.Combine(directory,Path.GetFileNameWithoutExtension(subtitlePath));
        return new[]{".mkv",".mp4",".webm",".m2ts",".ts",".avi",".mov"}.Select(ext=>stem+ext).FirstOrDefault(File.Exists);
    }
    private Task StepFrameAsync(int delta)
    {
        var times=FrameTimes;
        if(times.Count==0)return Task.CompletedTask;
        var current=CurrentFrame;
        var target=(int)Math.Clamp((long)current+delta,0,times.Count-1);
        if(target==current){if(IsVideoPlaying)StopPlayback();return Task.CompletedTask;}
        return SeekPlaybackAsync(times[target],resumePlayback:false);
    }
    public event EventHandler? SearchSelectionApplied;
    public void SelectSearchResult(SubtitleSearchMatch match,IEnumerable<AssEvent>? scope=null)
    {
        if(!Events.Contains(match.Line))throw new InvalidOperationException("Search result belongs to another document.");
        if(scope is null)Select(match.Line);
        else{SetSelectedEvents(scope.Where(Events.Contains));SelectedEvent=match.Line;}
        if(match.FieldName!="Text")return;
        TextSelectionStart=match.Index;TextSelectionEnd=match.Index+match.Length;TextCursor=TextSelectionEnd;
        SearchSelectionApplied?.Invoke(this,EventArgs.Empty);
    }
}
