using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Avalonia.VisualTree;
using Avalonia.Controls.Presenters;
using System.Collections.Specialized;
using System.ComponentModel;
using Yoake.Core.Commands;
using Yoake.Core.Hotkeys;
using Yoake.Core.Logging;
using Yoake.Core.Subtitles;
using Yoake.UI.Services;
using Yoake.UI.ViewModels;
using Yoake.UI.Controls;

namespace Yoake.UI;

public partial class MainWindow : Window, IEditorDialogs
{
    private bool _closingAllowed, _closingPending, _selectionSync, _lineStyleCancelled;
    private long _textSelectionGeneration;
    private MainWindowViewModel? _model;
    private bool _videoRegionShown = true;
    private GridLength _videoWidth = new(6, GridUnitType.Star), _textWidth = new(7, GridUnitType.Star);
    private bool _videoSplitterOverride;
    private bool _compactSubtitleLayout;
    private double _uiColumnScale=1;
    private Guid? _revealedDocumentTab;
    private GridLength _mediaWorkspaceHeight = new(3, GridUnitType.Star);
    private GridLength _subtitleWorkspaceHeight = new(300);
    private Key _fastActorModifier;
    private Guid? _fastActorModifierDocument;
    private AssEvent? _fastActorModifierLine;
    private static readonly FilePickerFileType SubtitleFiles=new("ASS/SSA subtitles"){Patterns=["*.ass","*.ssa"]};
    private static readonly FilePickerFileType MediaFiles=new("Video/audio"){Patterns=["*.mkv","*.mp4","*.webm","*.avi","*.mov","*.m2ts","*.ts","*.mp3","*.flac","*.wav","*.m4a","*.ogg","*.opus"]};
    static MainWindow()
    {
        // Class handlers run before the instance handlers installed by
        // Avalonia's AccessKeyHandler, including on the Alt-release event.
        KeyDownEvent.AddClassHandler<MainWindow>((window,args)=>window.TrackMenuAltDown(args),RoutingStrategies.Tunnel,handledEventsToo:true);
        KeyUpEvent.AddClassHandler<MainWindow>((window,args)=>window.TrackMenuAltUp(args),RoutingStrategies.Tunnel,handledEventsToo:true);
    }

    public MainWindow()
    {
        InitializeComponent();
        if(OperatingSystem.IsWindows()&&Environment.GetEnvironmentVariable("YOAKE_NATIVE_VIDEO")=="1"&&VideoCanvasHost.Child is Grid canvas)
        {
            _nativeVideoProbe=new NativeVideoProbe();
            canvas.Children.Add(_nativeVideoProbe);
        }
        StartupDiagnostics.Checkpoint("MainWindow XAML initialized");
        if(OperatingSystem.IsWindows()){WindowDecorations=Avalonia.Controls.WindowDecorations.Full;ExtendClientAreaToDecorationsHint=true;ExtendClientAreaTitleBarHeightHint=36;}
        StartupDiagnostics.Checkpoint("MainWindow native decorations configured");
        SubtitleRows.LayoutUpdated+=(_,_)=>{ApplyRowWidths();UpdateGridTrailingSpace();};
        SubtitleRows.PropertyChanged+=(_,e)=>{if(e.Property==ItemsControl.ItemsSourceProperty)Dispatcher.UIThread.Post(SyncSelection);};
        SubtitleRows.AddHandler(PointerPressedEvent,GridDoubleClick,RoutingStrategies.Bubble,handledEventsToo:true);
        SubtitleRows.AddHandler(PointerPressedEvent,GridDragPressed,RoutingStrategies.Tunnel,handledEventsToo:true);
        SubtitleRows.AddHandler(PointerMovedEvent,GridDragMoved,RoutingStrategies.Tunnel,handledEventsToo:true);
        SubtitleRows.AddHandler(PointerReleasedEvent,GridDragReleased,RoutingStrategies.Tunnel,handledEventsToo:true);
        SubtitleRows.AddHandler(PointerCaptureLostEvent,GridDragCaptureLost,RoutingStrategies.Bubble,handledEventsToo:true);
        SubtitleRows.AddHandler(PointerWheelChangedEvent,GridWheelChanged,RoutingStrategies.Tunnel,handledEventsToo:false);
        LineStyle.DropDownOpened+=(_,_)=>_lineStyleCancelled=false;
        LineStyle.AddHandler(KeyDownEvent,(_,args)=>{if(args.Key==Key.Escape&&LineStyle.IsDropDownOpen)_lineStyleCancelled=true;},RoutingStrategies.Tunnel);
        LineStyle.DropDownClosed+=(_,_)=>{if(!_lineStyleCancelled&&LineStyle.SelectedItem is string)_model?.TouchDraftField("Style");_lineStyleCancelled=false;};
        ConfigureVideoReadouts();
        _mediaProgressTimer.Tick += (_, _) => _model?.RefreshMediaLoadingProgress();
        DataContextChanged+=(_,_)=>AttachModel();
        AddHandler(KeyDownEvent,HandleKey,RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent,HandleFastActorKeyUp,RoutingStrategies.Tunnel);
        AddHandler(KeyUpEvent,HandleAlignmentKeyUp,RoutingStrategies.Tunnel);
        AddHandler(PointerPressedEvent,(_,_)=>CancelAlignmentPicker(),RoutingStrategies.Tunnel);
        RegisterFileDropHost(this);
        Opened+=(_,_)=>{UpdateChrome();UpdateEmbeddedVideoHost();};
        Loaded+=(_,_)=>SyncSelection();
        Loaded+=StartAutomation;
        LayoutUpdated+=(_,_)=>{UpdateUiFontLayout();UpdateEditorMinimumHeight();UpdateChrome();};
        ScalingChanged+=(_,_)=>Dispatcher.UIThread.Post(()=>{UpdateChrome();RefreshVideoScaling();});
        PropertyChanged+=(_,e)=>{if(e.Property==WindowStateProperty)Dispatcher.UIThread.Post(UpdateChrome);};
        TemporalTextColumn.SizeChanged+=(_,_)=>ClampAudioBounds();
        UpperWorkspace.SizeChanged+=(_,_)=>UpdateEmbeddedVideoHost();
        SizeChanged+=(_,_)=>UpdateEmbeddedVideoHost();
        WorkspaceSplitter.AddHandler(PointerPressedEvent,(_,_)=>_embeddedZoomRequest++,RoutingStrategies.Tunnel);
        WorkspaceSplitter.KeyDown+=(_,_)=>_embeddedZoomRequest++;
        WorkspaceSplitter.AddHandler(PointerReleasedEvent,(_,_)=>RememberPanePlacement(false),RoutingStrategies.Bubble,handledEventsToo:true);
        WorkspaceSplitter.KeyUp+=(_,_)=>RememberPanePlacement(false);
        VideoRegion.SizeChanged+=(_,_)=>UpdateEmbeddedVideoHost();
        VideoSplitter.AddHandler(PointerPressedEvent,(_,_)=>{_videoSplitterOverride=true;_embeddedZoomRequest++;},RoutingStrategies.Tunnel);
        VideoSplitter.AddHandler(PointerReleasedEvent,(_,_)=>{_videoSplitterOverride=true;UpdateEmbeddedVideoHost();},RoutingStrategies.Bubble);
        VideoSplitter.KeyDown+=(_,_)=>_embeddedZoomRequest++;
        VideoSplitter.KeyUp+=(_,_)=>{_videoSplitterOverride=true;UpdateEmbeddedVideoHost();RememberPanePlacement(true);};
        VideoSplitter.AddHandler(PointerReleasedEvent,(_,_)=>RememberPanePlacement(true),RoutingStrategies.Bubble,handledEventsToo:true);
        ConfigureMetadataDropDown(LineActor,ActorDropDown,true);
        ConfigureMetadataDropDown(LineEffect,EffectDropDown,false);
        FastActorToggle.Click+=(_,_)=>Dispatcher.UIThread.Post(()=>{if(_model?.FastActorEnabled==true)LineActor.Focus();UpdateFastActorPopup();});
        FastActorPlayback.ItemsSource=new[]{"Video","Audio","Off"};
        FastActorMode.ItemsSource=new[]{"Nanashi","Normal"};
        FastActorMode.SelectionChanged+=(_,_)=>{if(_model?.FastActorEnabled==true && FastActorMode.SelectedItem is string value && value!=_model.FastActorMode)_model.Actions["actor/fast/mode"].Execute(value);};
        FastActorPlayback.SelectionChanged+=(_,_)=>{if(_model?.FastActorEnabled==true && FastActorPlayback.SelectedItem is string value && value!=_model.FastActorPlayback)_model.Actions["actor/fast/playback"].Execute(value);};
        LineActor.AddHandler(GotFocusEvent,(_,_)=>Dispatcher.UIThread.Post(UpdateFastActorPopup),RoutingStrategies.Bubble);
        LineActor.AddHandler(LostFocusEvent,(_,_)=>{ClearFastActorModifier();Dispatcher.UIThread.Post(UpdateFastActorPopup);},RoutingStrategies.Bubble);
        FastActorList.AddHandler(GotFocusEvent,(_,_)=>Dispatcher.UIThread.Post(UpdateFastActorPopup),RoutingStrategies.Bubble);
        FastActorList.AddHandler(LostFocusEvent,(_,_)=>Dispatcher.UIThread.Post(UpdateFastActorPopup),RoutingStrategies.Bubble);
        FastActorPlayback.AddHandler(GotFocusEvent,(_,_)=>Dispatcher.UIThread.Post(UpdateFastActorPopup),RoutingStrategies.Bubble);
        FastActorPlayback.AddHandler(LostFocusEvent,(_,_)=>Dispatcher.UIThread.Post(UpdateFastActorPopup),RoutingStrategies.Bubble);
        FastActorMode.AddHandler(GotFocusEvent,(_,_)=>Dispatcher.UIThread.Post(UpdateFastActorPopup),RoutingStrategies.Bubble);
        FastActorMode.AddHandler(LostFocusEvent,(_,_)=>Dispatcher.UIThread.Post(UpdateFastActorPopup),RoutingStrategies.Bubble);
        FastActorList.SelectionChanged+=(_,_)=>
        {
            if(_model?.FastActorEnabled==true && FastActorList.SelectedIndex>=0 && FastActorList.SelectedIndex!=_model.FastActorSelectedIndex)
                _model.Actions["actor/fast/select"].Execute(FastActorList.SelectedIndex);
        };
        FastActorList.DoubleTapped+=(_,_)=>{if(_model?.FastActorEnabled==true && FastActorList.SelectedIndex>=0){_model.Actions["actor/fast/accept"].Execute(null);LineActor.Focus();}};
        FastActorList.AddHandler(KeyDownEvent,async(_,args)=>
        {
            if(_model?.FastActorEnabled!=true || args.KeyModifiers!=Avalonia.Input.KeyModifiers.None || args.Key is not (Key.Up or Key.Down or Key.Enter))return;
            args.Handled=true;await _model.Registry.InvokeAsync(args.Key==Key.Enter?"actor/fast/accept":"actor/fast/step",new(_model.ActiveDocumentId),args.Key==Key.Up?-1:1);LineActor.Focus();
        },RoutingStrategies.Tunnel);
        AudioSplitter.AddHandler(PointerReleasedEvent,(_,_)=>{if(_model is not null)_model.AudioDisplayHeight=TemporalTextColumn.RowDefinitions[0].ActualHeight;},RoutingStrategies.Tunnel);
        AudioSplitter.KeyUp+=(_,_)=>{if(_model is not null)_model.AudioDisplayHeight=TemporalTextColumn.RowDefinitions[0].ActualHeight;};
        TitleTabStrip.SizeChanged+=(_,_)=>UpdateTabLimit();
        foreach(var editor in new[]{SubtitleText,LargeSubtitleText})
        {
            editor.GotFocus+=(_,_)=>{_lastTextEditor=editor;RememberTextSelection();};
            editor.PropertyChanged+=(_,e)=>
            {
                if(ReferenceEquals(ActiveTextEditor,editor)&&!editor.IsProjecting&&(e.Property==TextBox.CaretIndexProperty||
                    e.Property==TextBox.SelectionStartProperty||e.Property==TextBox.SelectionEndProperty))RememberTextSelection();
            };
            editor.SourceSelectionChanged+=()=>{if(ReferenceEquals(ActiveTextEditor,editor))RememberTextSelection();};
        }
        ConfigureGridContextStrip();
        Closing+=HandleClosing;
        Deactivated+=VideoHostDeactivated;
        Deactivated+=(_,_)=>{ClearFastActorModifier();CancelAlignmentPicker();_alignmentRightAlt=false;CancelMenuAltTap();};
        Closed+=(_,_)=>{_mediaProgressTimer.Stop();MoveVideoHost(false);if(_nativeVideoProbe is {} probe)probe.Model=null;AudioDisplay.Model=null;_model?.Dispose();};
    }
    private AssTextBox? _lastTextEditor;
    private AssTextBox ActiveTextEditor => _model?.ShowOriginal==true&&ReferenceEquals(_lastTextEditor,LargeSubtitleText)?LargeSubtitleText:SubtitleText;
    private void RefreshHorizontalAlignmentGlyph()
    {
        var alignment=_model?.HorizontalTextAlignment??5;
        SubtitleAlignmentGlyph.Data=Geometry.Parse(alignment switch
        {
            4=>"M3,4 H21 V6 H3 Z M3,9 H13 V11 H3 Z M3,14 H21 V16 H3 Z M3,19 H13 V21 H3 Z",
            6=>"M3,4 H21 V6 H3 Z M11,9 H21 V11 H11 Z M3,14 H21 V16 H3 Z M11,19 H21 V21 H11 Z",
            _=>"M3,4 H21 V6 H3 Z M7,9 H17 V11 H7 Z M3,14 H21 V16 H3 Z M7,19 H17 V21 H7 Z"
        });
        ToolTip.SetTip(SubtitleAlignmentButton,"Text alignment: "+(alignment==4?"Left":alignment==5?"Middle":"Right")+" · click to cycle");
    }
    private void ConfigureGridContextStrip()
    {
        if(SubtitleRows.ContextMenu is not {} menu)return;
        var strip=new MenuItem{StaysOpenOnClick=true};
        menu.Items.Insert(0,new Separator());menu.Items.Insert(0,strip);
        menu.Opened+=(_,_)=> 
        {
            if(_model is not {} model)return;
            strip.Header=ContextIconStrip.Build(menu,[
                ContextIconStrip.Command("Cut lines",Yoake.UI.Icons.IconGeometries.Cut,model.Actions["grid/cut"],"Cut"),
                ContextIconStrip.Command("Copy lines",Yoake.UI.Icons.IconGeometries.Copy,model.Actions["grid/copy"],"Copy"),
                ContextIconStrip.Command("Paste lines",Yoake.UI.Icons.IconGeometries.Paste,model.Actions["grid/paste"],"Paste"),
                ContextIconStrip.Command("Delete selected",Yoake.UI.Icons.IconGeometries.Delete,model.Actions["grid/delete"],"Delete"),
                ContextIconStrip.Command("Styles Manager",Yoake.UI.Icons.IconGeometries.StylesManager,model.Actions["styles/manage"],"StylesManager")
            ]);
        };
    }
    private void ToggleActiveMotionBlock(int sourceStart)=>ActiveTextEditor.ToggleMotionBlock(sourceStart);
    private void RememberTextSelection()
    {
        if (_model is not { } model) return;
        _textSelectionGeneration++;
        model.TextCursor = ActiveTextEditor.SourceIndex(ActiveTextEditor.CaretIndex);
        model.TextSelectionStart = ActiveTextEditor.SourceIndex(ActiveTextEditor.SelectionStart);
        model.TextSelectionEnd = ActiveTextEditor.SourceIndex(ActiveTextEditor.SelectionEnd);
    }

    // Avalonia's DragEnter, DragOver and Drop events are Bubble-only.
    // Register on each top-level host, including the detached video window.
    private void RegisterFileDropHost(Window host)
    {
        DragDrop.SetAllowDrop(host,true);
        host.AddHandler(DragDrop.DragEnterEvent,HandleFileDragOver,RoutingStrategies.Bubble,handledEventsToo:true);
        host.AddHandler(DragDrop.DragOverEvent,HandleFileDragOver,RoutingStrategies.Bubble,handledEventsToo:true);
        host.AddHandler(DragDrop.DropEvent,HandleFileDrop,RoutingStrategies.Bubble,handledEventsToo:true);
    }
    private void UnregisterFileDropHost(Window host)
    {
        host.RemoveHandler(DragDrop.DragEnterEvent,HandleFileDragOver);
        host.RemoveHandler(DragDrop.DragOverEvent,HandleFileDragOver);
        host.RemoveHandler(DragDrop.DropEvent,HandleFileDrop);
        DragDrop.SetAllowDrop(host,false);
    }
    private static string[]? DropPaths(DragEventArgs e)
    {
        // Leave ordinary text drags to the text controls. Copy paths before
        // returning from the event: the platform owns the transfer lifetime.
        if(!e.DataTransfer.Formats.Contains(DataFormat.File))return null;
        return (e.DataTransfer.TryGetFiles() ?? [])
            .Select(item=>item.Path is { IsAbsoluteUri:true,IsFile:true } uri ? uri.LocalPath : "")
            .ToArray();
    }

    public Task<bool> FileDropCompletion {get;private set;}=Task.FromResult(true);
    private void HandleFileDragOver(object? sender,DragEventArgs e)
    {
        var paths=DropPaths(e);
        if(paths is null)return;
        e.DragEffects=FileDropCompletion.IsCompleted && _model is {OpeningSubtitle:false}
            && paths.Length>0 && paths.All(FileDropPlanner.IsCandidate)
            ? e.DragEffects & DragDropEffects.Copy : DragDropEffects.None;
        e.Handled=true;
    }
    private void HandleFileDrop(object? sender,DragEventArgs e)
    {
        var paths=DropPaths(e);
        if(paths is null)return;
        e.Handled=true;
        if(ColorNavigationActive||!FileDropCompletion.IsCompleted || _model is not {OpeningSubtitle:false} model ||
            paths.Length==0 || !paths.All(FileDropPlanner.IsCandidate))
        {e.DragEffects=DragDropEffects.None;return;}
        e.DragEffects &= DragDropEffects.Copy;
        if(e.DragEffects==DragDropEffects.None)return;
        FileDropCompletion=OpenDroppedFilesAsync(model,paths);
    }
    private async Task<bool> OpenDroppedFilesAsync(MainWindowViewModel model,string[] paths)
    {
        try
        {
            if(!FileDropPlanner.TryBuild(paths,out var files,out var error))
            {await ShowDropErrorAsync(error);return false;}
            var lastSubtitle=files.LastOrDefault(file=>file.Type==DroppedFileType.Subtitle);
            var explicitVideo=files.Any(file=>file.Type==DroppedFileType.Video);
            var owner=model.ActiveDocumentId;
            foreach(var file in files)
            {
                // Do not redirect the rest of a batch to a different tab if
                // the user switches documents while an asynchronous open runs.
                if(!ReferenceEquals(_model,model)||model.ActiveDocumentId!=owner)return false;
                var context=new CommandContext(owner);
                var ok=file.Type switch
                {
                    DroppedFileType.Subtitle=>await model.OpenDroppedSubtitleAsync(file.Path,
                        openAssociatedMedia:!(explicitVideo&&ReferenceEquals(file,lastSubtitle))),
                    DroppedFileType.Video=>await model.OpenMediaAsync(file.Path),
                    DroppedFileType.Audio=>await model.OpenAudioAsync(file.Path),
                    DroppedFileType.Timecodes=>await model.Registry.InvokeAsync("timecode/open",context,file.Path),
                    DroppedFileType.Keyframes=>await model.Registry.InvokeAsync("keyframe/open",context,file.Path),
                    _=>false
                };
                if(!ok){await ShowDropErrorAsync("Could not open dropped file: "+Path.GetFileName(file.Path));return false;}
                if(file.Type==DroppedFileType.Subtitle)
                {
                    // Opening a subtitle intentionally activates its tab.
                    if(!string.Equals(model.ActiveSubtitlePath,file.Path,StringComparison.OrdinalIgnoreCase))return false;
                    owner=model.ActiveDocumentId;
                }
                else if(model.ActiveDocumentId!=owner)return false;
                if(file.Type==DroppedFileType.Video && lastSubtitle is not null)
                    await model.RestoreProjectVideoAsync(owner);
            }
            return true;
        }
        catch(Exception ex){await ShowDropErrorAsync(ex.Message);return false;}
    }
    private async Task ShowDropErrorAsync(string message)
        => await AskAsync("File drop",message,["OK"]);

    private readonly DispatcherTimer _mediaProgressTimer = new() { Interval = TimeSpan.FromMilliseconds(100) };
    private NativeVideoProbe? _nativeVideoProbe;
    private void UpdateMediaProgressTimer()
    {
        if (_model?.MediaLoadingActive == true) _mediaProgressTimer.Start();
        else _mediaProgressTimer.Stop();
    }
    private void CancelMediaLoadingClick(object? sender, RoutedEventArgs e) => _model?.CancelVisibleMediaLoading();
    private void AttachModel()
    {
        CloseDecorationFlyout();
        DetachDrawingWorkspace();
        if(_model is not null){MoveVideoHost(false);_model.MotionBlockToggleRequested-=ToggleActiveMotionBlock;_model.VideoWindowZoomRequested-=ResizeDetachedVideo;_model.VideoSeekFocusRequested-=SeekFocusRequested;_model.FrameReady-=FrameReady;_model.TextFormattingApplied-=FormattingApplied;_model.SearchSelectionApplied-=SearchSelectionApplied;_model.PropertyChanged-=ModelChanged;_model.GridColumnContentChanged-=QueueGridColumnLayout;_model.WindowCloseRequested-=CloseRequested;if(_model.SelectedEvents is INotifyCollectionChanged old)old.CollectionChanged-=SelectionChanged;}
        SubtitleText.CloseFontWheel(accept: false, restore: false);
        LargeSubtitleText.CloseFontWheel(accept:false,restore:false);
        _model=DataContext as MainWindowViewModel;
        UpdateMediaProgressTimer();
        SubtitleText.LoadInlineFonts = _model is { } model ? model.LoadInlineFontsAsync : null;
        SubtitleText.BeginFontNavigation = _model is { } fontModel ? fontModel.BeginInlineFontNavigation : null;
        SubtitleText.CommitAtomicEdit = _model is { } editModel ? editModel.CommitInlineTextEdit : null;
        LargeSubtitleText.LoadInlineFonts=SubtitleText.LoadInlineFonts;
        LargeSubtitleText.BeginFontNavigation=SubtitleText.BeginFontNavigation;
        LargeSubtitleText.CommitAtomicEdit=SubtitleText.CommitAtomicEdit;
        if(_nativeVideoProbe is {} probe)probe.Model=_model;
        UpdateOriginalTextLayout();
        RefreshHorizontalAlignmentGlyph();
        RefreshJapaneseBrackets();
        _automationMenuInitialized=false;
        RefreshRecentKeyframes();
        RefreshRecentMedia();
        RefreshRecentTimecodes();
        if(_model is not null){_model.Dialogs=this;_model.MotionBlockToggleRequested+=ToggleActiveMotionBlock;_model.VideoWindowZoomRequested+=ResizeDetachedVideo;_model.VideoSeekFocusRequested+=SeekFocusRequested;_model.FrameReady+=FrameReady;_model.TextFormattingApplied+=FormattingApplied;_model.SearchSelectionApplied+=SearchSelectionApplied;
            _model.GridColumnContentChanged+=QueueGridColumnLayout;
            QueueGridColumnLayout();
            UpdateWorkspaceView();UpdateEmbeddedVideoHost();
            _model.PropertyChanged+=ModelChanged;_model.WindowCloseRequested+=CloseRequested;if(_model.SelectedEvents is INotifyCollectionChanged collection)collection.CollectionChanged+=SelectionChanged;
            Dispatcher.UIThread.Post(SyncSelection);
            AttachDrawingWorkspace(_model);
            RefreshAutomationMenu(); StartupDiagnostics.Checkpoint("MainWindow model attached; grid layout queued");}
    }
    private void ApplyRowWidths()
    {
        foreach(var row in SubtitleRows.GetVisualDescendants().OfType<Grid>().Where(g=>g.Tag as string=="SubtitleRow"))
        {
            for(var i=0;i<GridMetadataColumnCount;i++)
                if(row.ColumnDefinitions[i].Width!=ColumnHeader.ColumnDefinitions[i].Width)row.ColumnDefinitions[i].Width=ColumnHeader.ColumnDefinitions[i].Width;
            foreach(var child in row.Children)
                if(Grid.GetColumnSpan(child)==1&&Grid.GetColumn(child)<GridMetadataColumnCount)
                    child.IsVisible=ColumnHeader.ColumnDefinitions[Grid.GetColumn(child)].Width.Value>0;
        }
    }
    private void FormattingApplied(object? sender,EventArgs args)
    {
        _textSelectionGeneration++;
        if(_model is null)return;var start=ActiveTextEditor.DisplayIndex(_model.TextSelectionStart);var end=ActiveTextEditor.DisplayIndex(_model.TextSelectionEnd);var cursor=ActiveTextEditor.DisplayIndex(_model.TextCursor);ActiveTextEditor.Focus();ActiveTextEditor.CaretIndex=cursor;ActiveTextEditor.SelectionStart=start;ActiveTextEditor.SelectionEnd=end;
    }
    private void SearchSelectionApplied(object? sender,EventArgs args)
    {
        if(_model is not {} model)return;
        var document=model.ActiveDocumentId;var line=model.SelectedEvent;var start=model.TextSelectionStart;var end=model.TextSelectionEnd;var caret=model.TextCursor;
        var generation=++_textSelectionGeneration;
        Dispatcher.UIThread.Post(()=>
        {
            if(generation!=_textSelectionGeneration||!ReferenceEquals(_model,model)||model.ActiveDocumentId!=document||!ReferenceEquals(model.SelectedEvent,line))return;
            // Apply after the new draft binding, retaining focus in the modeless
            // search window or the control which issued Find Next.
            ActiveTextEditor.RestoreSourceSelection(caret, start, end);
        });
    }
    private WeakReference<Control>? _previousVideoFocus;
    private void SeekFocusRequested(object? sender,VideoSeekFocusEventArgs args)
    {
        if(args.Toggle&&VideoSeekBar.IsKeyboardFocusWithin)
        {
            if(_previousVideoFocus?.TryGetTarget(out var previous)==true&&previous.IsEffectivelyVisible&&previous.IsEffectivelyEnabled)
                previous.Focus();
            return;
        }
        if(args.Toggle&&FocusManager?.GetFocusedElement() is Control focused)
            _previousVideoFocus=new(focused);
        if(_model?.ShowVideo!=true&&DetachedVideoWindow is null)_model?.Actions[CommandIds.ViewVideo].Execute(null);
        VideoSeekBar.Focus();
    }
    public Task<VideoJumpRequest?> ShowVideoJumpAsync(MainWindowViewModel model)=>new VideoJumpWindow(model).ShowDialog<VideoJumpRequest?>(this);
    public async Task ShowMotionTrackingAsync(MainWindowViewModel model, CancellationToken token)
    {
        var dialog = new MotionTrackingWindow(model);
        using var cancel = token.Register(() => Dispatcher.UIThread.Post(() => { if (dialog.IsVisible) dialog.Close(); }));
        await dialog.ShowDialog(this);
    }
    public async Task ShowShiftTimesAsync(MainWindowViewModel model)=>await new ShiftTimesWindow(model).ShowDialog(this);
    public async Task ShowAudioTimingOptionsAsync(MainWindowViewModel model)=>await new AudioTimingOptionsWindow(model).ShowDialog(this);
    public async Task ShowSelectLinesAsync(MainWindowViewModel model)=>await new SelectLinesWindow(model).ShowDialog(this);
    public async Task<AssColor?> ChooseColorAsync(AssColor color,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();var dialog=new AssColorDialog(color,_model?.RecentColorsPath);
        using var registration=token.Register(()=>Dispatcher.UIThread.Post(()=>dialog.Close((AssColor?)null)));
        return await dialog.ShowForNavigationAsync(this,this);
    }
    public async Task<AssColor?> ChooseLiveColorAsync(ColorEditorRequest request, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var recent = _model?.RecentColorsPath ?? Path.Combine(Yoake.Core.Settings.ApplicationPaths.ForCurrentProcess().User,
            "recent-colors.txt");
        async Task<bool> Gradient(Window owner, AssColor initial, bool corners)
        {
            if (request.BeginGradient?.Invoke() is not { } publish) return false;
            var format = corners ? AssGradientFormat.VSFilterMod : AssGradientFormat.Mangetsu;
            GradientPaintChoice? Convert(StyleGradientSelection? selection) =>
                selection is { } paint ? new(format, paint.Color, paint.Alpha) : null;
            var picker = new StyleGradientPicker(initial, request.Rgb?.Format == format ? request.Rgb.Arguments : null,
                request.Alpha?.Format == format ? request.Alpha.Arguments : null, corners, recent,
                selection => publish(Convert(selection), false));
            using var cancelGradient = token.Register(() => Dispatcher.UIThread.Post(() => { if (picker.IsVisible) picker.Close(null); }));
            var accepted = false;
            try
            {
                var gradient = await picker.ShowForNavigationAsync(owner,this);
                token.ThrowIfCancellationRequested();
                return accepted = gradient is not null && publish(Convert(gradient), true);
            }
            finally { if (!accepted) publish(null, false); }
        }
        var dialog = new AssColorDialog(request.Initial, recent, request.BeginGradient is null ? null : Gradient, previewColor: request.Preview);
        using var registration = token.Register(() => Dispatcher.UIThread.Post(() => { if (dialog.IsVisible) dialog.Close(); }));
        return await dialog.ShowForNavigationAsync(this,this);
    }
    public async Task<FontChoice?> ChooseFontAsync(string family,string size,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();
        var dialog=new Window{Name="SubtitleFontDialog",Title="Subtitle font",Width=510,SizeToContent=SizeToContent.Height,WindowStartupLocation=WindowStartupLocation.CenterOwner,ShowInTaskbar=false};
        var names=new NameScope();NameScope.SetNameScope(dialog,names);
        var panel=new StackPanel{Margin=new Thickness(12),Spacing=6};var picker=new FontPicker{Name=MainWindowViewModel.SubtitleFontPickerContext,FontName=family,
            Catalog=_model?.FontCatalog??Fonts.FontCatalogService.Default,Document=_model?.ActiveEditor?.Document,
            ReportCatalogFailure=error=>_model?.Registry.ReportFailure("font_manager/picker",error)};panel.Children.Add(picker);
        var number=new NumericUpDown{Name="SubtitleFontSize",Minimum=0.1m,Maximum=10000,Increment=1,Value=decimal.TryParse(size,System.Globalization.NumberStyles.Float,System.Globalization.CultureInfo.InvariantCulture,out var value)?value:60};
        panel.Children.Add(new TextBlock{Text="Size"});panel.Children.Add(number);
        var sample=new TextBlock{Text="AaBb 0123 日本語 မြန်မာ",TextWrapping=TextWrapping.Wrap,HorizontalAlignment=Avalonia.Layout.HorizontalAlignment.Center};
        void UpdateSample(){try{sample.FontFamily=new FontFamily(string.IsNullOrWhiteSpace(picker.FontName)?"Default":picker.FontName);sample.FontSize=(double)Math.Clamp(number.Value??60,8,96);}catch(ArgumentException){}}
        picker.ValueChanged+=(_,_)=>UpdateSample();number.ValueChanged+=(_,_)=>UpdateSample();UpdateSample();
        panel.Children.Add(new Border{Child=sample,MinHeight=100,Padding=new Thickness(8),BorderBrush=Brushes.Gray,BorderThickness=new Thickness(1)});
        var buttons=new StackPanel{Orientation=Avalonia.Layout.Orientation.Horizontal,HorizontalAlignment=Avalonia.Layout.HorizontalAlignment.Right,Spacing=6};
        var apply=new Button{Name="ApplySubtitleFont",Content="OK",IsDefault=true,MinWidth=75};apply.Click+=(_,_)=>dialog.Close(new FontChoice(picker.FontName,(number.Value??60).ToString(System.Globalization.CultureInfo.InvariantCulture)));buttons.Children.Add(apply);
        var cancel=new Button{Content="Cancel",IsCancel=true,MinWidth=75};cancel.Click+=(_,_)=>dialog.Close();buttons.Children.Add(cancel);panel.Children.Add(buttons);dialog.Content=panel;
        names.Register(picker.Name!,picker);names.Register(number.Name!,number);names.Register(apply.Name!,apply);names.Complete();
        using var registration=token.Register(()=>Dispatcher.UIThread.Post(()=>dialog.Close((FontChoice?)null)));
        return await dialog.ShowDialog<FontChoice?>(this);
    }
    private void UpdateAudioBounds()
    {
        if(_model is null)return;
        if(!_model.ShowAudio)return;
        TemporalTextColumn.RowDefinitions[0].Height=new GridLength(_model.AudioDisplayHeight);ClampAudioBounds();
    }
    private void UpdateWorkspaceView()
    {
        if (_model is null) return;
        // Aegisub sizes the editor to its content when neither embedded video
        // nor audio is shown, giving the rest of the window to subtitle rows.
        // Preserve each mode's splitter position across transitions.
        if (UpperWorkspace.Parent is Grid workspace)
        {
            var compact = !_model.ShowEmbeddedVideo && !_model.ShowAudio;
            var upper = workspace.RowDefinitions[2];
            if (compact != _compactSubtitleLayout)
            {
                if (compact) { _mediaWorkspaceHeight=upper.Height; upper.MinHeight=280; upper.Height=_subtitleWorkspaceHeight; }
                else { _subtitleWorkspaceHeight=upper.Height; upper.MinHeight=444; upper.Height=_mediaWorkspaceHeight; }
                _compactSubtitleLayout=compact;
            }
        }
        var columns = UpperWorkspace.ColumnDefinitions;
        if (_videoRegionShown != _model.ShowEmbeddedVideo)
        {
            if (!_model.ShowEmbeddedVideo)
            {
                _videoWidth = columns[0].Width;
                _textWidth = columns[2].Width;
            }
            columns[0].MinWidth = _model.ShowEmbeddedVideo ? 340 : 0;
            columns[0].Width = _model.ShowEmbeddedVideo ? _videoWidth : new GridLength(0);
            columns[1].Width = new GridLength(_model.ShowEmbeddedVideo ? 4 : 0);
            columns[2].Width = _model.ShowEmbeddedVideo ? _textWidth : new GridLength(1, GridUnitType.Star);
            _videoRegionShown = _model.ShowEmbeddedVideo;
            _videoSplitterOverride = false;
        }
        var rows = TemporalTextColumn.RowDefinitions;
        rows[0].MinHeight = _model.ShowAudio ? 160 : 0;
        rows[0].Height = new GridLength(_model.ShowAudio ? _model.AudioDisplayHeight : 0);
        rows[1].Height = new GridLength(_model.ShowAudio ? 4 : 0);
        rows[2].Height = new GridLength(1, GridUnitType.Star);
        ClampAudioBounds();
        UpdateEmbeddedVideoHost();
    }
    private void ClampAudioBounds()
    {
        if (_model?.ShowAudio != true) return;
        var available=TemporalTextColumn.Bounds.Height;if(available<=0)return;
        var maximum=Math.Max(160,available-TemporalTextColumn.RowDefinitions[2].MinHeight-4);
        var row=TemporalTextColumn.RowDefinitions[0];
        var height=row.Height.IsAbsolute?row.Height.Value:row.ActualHeight;
        var clamped=Math.Clamp(height,160,maximum);if(Math.Abs(height-clamped)>0.1)row.Height=new GridLength(clamped);
    }
    private void FrameReady(object? sender,EventArgs e)=>VideoImage.InvalidateVisual();
    private void RefreshRecentTimecodes()
    {
        RecentTimecodesMenu.Items.Clear();
        var entries=_model?.RecentTimecodeItems??[];RecentTimecodesMenu.IsEnabled=entries.Count>0;
        foreach(var entry in entries)
        {
            var separator=entry.Path.LastIndexOfAny(['\\','/']);
            var label=separator>=0?entry.Path[(separator+1)..]+" · "+entry.Path[..separator]:entry.Path;
            var item=new MenuItem{Header=new TextBlock{Text=label,TextTrimming=Avalonia.Media.TextTrimming.CharacterEllipsis,MaxWidth=420},Command=entry.Command,InputGesture=entry.Command.InputGesture};
            ToolTip.SetTip(item,entry.Path);
            entry.Command.PropertyChanged+=(_,args)=>{if(args.PropertyName==nameof(Yoake.UI.Commands.RegistryCommand.InputGesture))item.InputGesture=entry.Command.InputGesture;};
            RecentTimecodesMenu.Items.Add(item);
        }
    }
    private void RefreshRecentKeyframes()
    {
        // Presentation only. Every entry invokes keyframe/open with its fixed
        // path through the shared semantic command adapter.
        RecentKeyframesMenu.Items.Clear();
        var entries=_model?.RecentKeyframeItems??[];RecentKeyframesMenu.IsEnabled=entries.Count>0;
        foreach(var entry in entries)
        {
            var separator=entry.Path.LastIndexOfAny(['\\','/']);
            var label=separator>=0?entry.Path[(separator+1)..]+" · "+entry.Path[..separator]:entry.Path;
            var item=new MenuItem{Header=new TextBlock{Text=label,TextTrimming=Avalonia.Media.TextTrimming.CharacterEllipsis,MaxWidth=420},Command=entry.Command,InputGesture=entry.Command.InputGesture};
            ToolTip.SetTip(item,entry.Path);
            entry.Command.PropertyChanged+=(_,args)=>{if(args.PropertyName==nameof(Yoake.UI.Commands.RegistryCommand.InputGesture))item.InputGesture=entry.Command.InputGesture;};
            RecentKeyframesMenu.Items.Add(item);
        }
    }
    private void RefreshRecentMedia()
    {
        foreach(var (menu,entries) in new[]{(RecentVideoMenu,_model?.RecentVideoItems??[]),(RecentAudioMenu,_model?.RecentAudioItems??[])})
        {
            menu.Items.Clear();menu.IsEnabled=entries.Count>0;
            foreach(var entry in entries)
            {
                var item=new MenuItem{Header=new TextBlock{Text=Path.GetFileName(entry.Path)+" · "+Path.GetDirectoryName(entry.Path),TextTrimming=Avalonia.Media.TextTrimming.CharacterEllipsis,MaxWidth=420},Command=entry.Command,InputGesture=entry.Command.InputGesture};
                ToolTip.SetTip(item,entry.Path);
                entry.Command.PropertyChanged+=(_,args)=>{if(args.PropertyName==nameof(Yoake.UI.Commands.RegistryCommand.InputGesture))item.InputGesture=entry.Command.InputGesture;};
                menu.Items.Add(item);
            }
        }
    }
    private void ModelChanged(object? sender,PropertyChangedEventArgs e)
    {
        if(e.PropertyName==nameof(MainWindowViewModel.MediaLoadingActive)) UpdateMediaProgressTimer();
        if(e.PropertyName is nameof(MainWindowViewModel.SelectedEvent) or nameof(MainWindowViewModel.ActiveDocumentId))CancelAlignmentPicker();
        if(e.PropertyName==nameof(MainWindowViewModel.Events)){RevealActiveDocumentTab();QueueGridColumnLayout();}
        if(e.PropertyName==nameof(MainWindowViewModel.GridEvents))
        {
            ClearGridDrag();QueueGridColumnLayout();Dispatcher.UIThread.Post(SyncSelection);
        }
        if(e.PropertyName is nameof(MainWindowViewModel.UiFontFamily) or nameof(MainWindowViewModel.UiFontSize))QueueGridColumnLayout();
        if(e.PropertyName==nameof(MainWindowViewModel.FastActorEnabled))Dispatcher.UIThread.Post(UpdateFastActorPopup);
        if(e.PropertyName is nameof(MainWindowViewModel.RecentVideoItems) or nameof(MainWindowViewModel.RecentAudioItems))Dispatcher.UIThread.Post(RefreshRecentMedia);
        if(e.PropertyName==nameof(MainWindowViewModel.AutomationMacros))RefreshAutomationMenu();
        if(e.PropertyName==nameof(MainWindowViewModel.RecentKeyframeItems))Dispatcher.UIThread.Post(RefreshRecentKeyframes);
        if(e.PropertyName==nameof(MainWindowViewModel.RecentTimecodeItems))Dispatcher.UIThread.Post(RefreshRecentTimecodes);
        if(e.PropertyName==nameof(MainWindowViewModel.ShowOriginal))UpdateOriginalTextLayout();
        if(e.PropertyName==nameof(MainWindowViewModel.HorizontalTextAlignment))RefreshHorizontalAlignmentGlyph();
        if(e.PropertyName==nameof(MainWindowViewModel.AudioDisplayHeight))UpdateAudioBounds();
        if(e.PropertyName==nameof(MainWindowViewModel.ViewMode)){VisualOverlay.CancelInput();_model?.NotifyVideoPresentation();UpdateWorkspaceView();}
        if(e.PropertyName is nameof(MainWindowViewModel.IsVideoDetached) or nameof(MainWindowViewModel.VideoSourcePath))SynchronizeVideoHost();
        if(e.PropertyName is nameof(MainWindowViewModel.VideoAspectRatio) or nameof(MainWindowViewModel.VideoSourcePath))UpdateEmbeddedVideoHost();
        if(e.PropertyName==nameof(MainWindowViewModel.SelectedEvent))
        {
            SubtitleText.ResetMotionExpansions();LargeSubtitleText.ResetMotionExpansions();
            QueueActiveRowScroll();
        }
        if(e.PropertyName==nameof(MainWindowViewModel.ProjectScrollRow))QueueProjectScroll();
    }
    private long _gridScrollGeneration;
    private void QueueActiveRowScroll()
    {
        var model=_model;var owner=model?.ActiveDocumentId;var line=model?.SelectedEvent;
        var generation=++_gridScrollGeneration;
        Dispatcher.UIThread.Post(()=>
        {
            if(generation!=_gridScrollGeneration||model is null||!ReferenceEquals(_model,model)||model.ActiveDocumentId!=owner||
                line is null||!ReferenceEquals(line,model.SelectedEvent))return;
            SyncSelection();
            SubtitleRows.UpdateLayout();
            if(UpdateGridTrailingSpace())SubtitleRows.UpdateLayout();
            var scroll=SubtitleGridScroll();var height=SubtitleGridRowHeight();var index=model.GridIndexOf(line);
            if(index<0||scroll is null||height<=0)return;
            if(!model.GridShowLineBreaks)
            {
                var offset=GridScrollPolicy.TargetOffset(scroll.Offset.Y,scroll.Viewport.Height,scroll.Extent.Height,height,index);
                if(Math.Abs(offset-scroll.Offset.Y)>.01)scroll.Offset=new Vector(scroll.Offset.X,offset);
            }
            else
            {
                // Wrapped rows have unequal heights. Avoid index*height
                // approximations; use one real container reveal instead.
                var item=SubtitleRows.GetVisualDescendants().OfType<ListBoxItem>()
                    .FirstOrDefault(row=>ReferenceEquals(row.DataContext,line));
                if(item?.TranslatePoint(new Point(0,0),scroll) is {} top&&top.Y>=0&&top.Y+item.Bounds.Height<=scroll.Viewport.Height)
                    return;
                SubtitleRows.ScrollIntoView(line);
            }
        },DispatcherPriority.Background);
    }
    private ScrollViewer? SubtitleGridScroll()=>SubtitleRows.GetVisualDescendants().OfType<ScrollViewer>().FirstOrDefault();
    private double SubtitleGridRowHeight()=>SubtitleRows.GetVisualDescendants().OfType<ListBoxItem>()
        .Select(item=>item.Bounds.Height).FirstOrDefault(height=>height>0);
    public int? GetSubtitleGridScrollRow()
    {
        var height=SubtitleGridRowHeight();var scroll=SubtitleGridScroll();
        if(scroll is null||height<=0||_model?.GridEvents is not {Count:>0} rows)return null;
        var index=(int)Math.Clamp(Math.Floor(scroll.Offset.Y/height+.001),0,rows.Count-1);
        return rows[index].Number-1;
    }
    private void QueueProjectScroll()
    {
        var model=_model;var owner=model?.ActiveDocumentId;var row=model?.ProjectScrollRow;
        if(row is null)return;
        var generation=++_gridScrollGeneration;
        Dispatcher.UIThread.Post(()=>
        {
            if(generation!=_gridScrollGeneration||!ReferenceEquals(_model,model)||model?.ActiveDocumentId!=owner)return;
            SyncSelection();SubtitleRows.UpdateLayout();
            if(UpdateGridTrailingSpace())SubtitleRows.UpdateLayout();
            var height=SubtitleGridRowHeight();var scroll=SubtitleGridScroll();
            if(scroll is not null&&height>0)
                scroll.Offset=new Vector(scroll.Offset.X,Math.Clamp(model!.GridPosition(row.Value+1)*height,0,Math.Max(0,scroll.Extent.Height-scroll.Viewport.Height)));
        },DispatcherPriority.Background);
    }
    private void SelectionChanged(object? sender,NotifyCollectionChangedEventArgs e) { if(!_selectionSync)SyncSelection(); }
    private void SyncSelection()
    {
        if(_model is null||_selectionSync||SubtitleRows.SelectedItems is null||!ReferenceEquals(SubtitleRows.ItemsSource,_model.GridEvents))return;
        var current=SubtitleRows.SelectedItems.OfType<AssEvent>().ToArray();
        if(current.Length==_model.SelectedEvents.Count&&current.ToHashSet().SetEquals(_model.SelectedEvents))return;
        _selectionSync=true;
        try{SubtitleRows.SelectedItems=_model.SelectedEvents.Where(line=>_model.GridIndexOf(line)>=0).ToList();}
        finally{_selectionSync=false;}
    }
    private void GridSelectionChanged(object? sender,SelectionChangedEventArgs e)
    {
        if(_model is null||_model.IsSynchronizingSelection||_selectionSync||SubtitleRows.SelectedItems is null||!ReferenceEquals(SubtitleRows.ItemsSource,_model.GridEvents))return;
        _selectionSync=true;
        try
        {
            // Changing the active row can update the model selection and trigger
            // binding/layout callbacks. Preserve the grid's complete selection
            // before that transition rather than reading a potentially changed list.
            var selected=SubtitleRows.SelectedItems.OfType<AssEvent>().ToArray();
            var next=e.AddedItems.OfType<AssEvent>().LastOrDefault()??selected.FirstOrDefault();
            _model.SelectedEvent=next;
            if(_model.SelectedEvent!=next){Dispatcher.UIThread.Post(SyncSelection);return;}
            _model.SetSelectedEvents(selected);
        }
        finally{_selectionSync=false;}
    }
    private IPointer? _gridDragPointer;
    private AssEvent? _gridDragAnchor;
    private Guid? _gridDragDocument;
    private Point _gridDragOrigin;
    private int _gridDragEnd=-1;
    private bool _gridDragging;
    private Point _gridDragPosition;
    private DispatcherTimer? _gridDragScrollTimer;
    private void GridDragScrollTick()
    {
        if(!_gridDragging||_model is not {} model||model.ActiveDocumentId!=_gridDragDocument||_gridDragAnchor is not {} anchor||SubtitleGridScroll() is not {} scroll){ClearGridDrag();return;}
        var origin=scroll.TranslatePoint(default,SubtitleRows)?.Y??0;
        var height=scroll.Viewport.Height;
        var outside=_gridDragPosition.Y<origin?_gridDragPosition.Y-origin:_gridDragPosition.Y>origin+height?_gridDragPosition.Y-origin-height:0;
        if(outside==0)return;
        var rowHeight=Math.Max(1,SubtitleGridRowHeight());
        var offset=Math.Clamp(scroll.Offset.Y+Math.Sign(outside)*rowHeight*Math.Clamp(Math.Abs(outside)/24,1,12),0,Math.Max(0,scroll.Extent.Height-height));
        scroll.Offset=new Vector(scroll.Offset.X,offset);
        SubtitleRows.UpdateLayout();
        ExtendGridDrag(model,anchor,_gridDragPosition);
    }
    private async void FoldToggleClick(object? sender, RoutedEventArgs e)
    {
        if (_model is { } model && sender is Button { DataContext: AssEvent line } && model.GridIndexOf(line) >= 0)
            await model.Registry.InvokeAsync("grid/fold/toggle", new(model.ActiveDocumentId), line);
    }

    private void GridDragPressed(object? sender,PointerPressedEventArgs e)
    {
        ClearGridDrag();
        if(e.Pointer.Type!=PointerType.Mouse||e.ClickCount!=1||e.KeyModifiers!=Avalonia.Input.KeyModifiers.None||
            !e.GetCurrentPoint(SubtitleRows).Properties.IsLeftButtonPressed||_model is not {} model||e.Source is not Visual source)return;
        if(source is Button { Classes: var classes } && classes.Contains("fold-toggle") ||
            source.GetVisualAncestors().OfType<Button>().Any(button => button.Classes.Contains("fold-toggle")))return;
        var item=source as ListBoxItem??source.GetVisualAncestors().OfType<ListBoxItem>().FirstOrDefault();
        if(item?.DataContext is not AssEvent line||!model.Events.Contains(line))return;
        if (model.GridFocusOnClick) item.Focus(NavigationMethod.Pointer);
        _gridDragPointer=e.Pointer;_gridDragAnchor=line;_gridDragDocument=model.ActiveDocumentId;
        _gridDragOrigin=e.GetPosition(SubtitleRows);
    }
    private void GridDragMoved(object? sender,PointerEventArgs e)
    {
        if(!ReferenceEquals(e.Pointer,_gridDragPointer)||_model is not {} model||_gridDragAnchor is not {} anchor)return;
        if(!e.GetCurrentPoint(SubtitleRows).Properties.IsLeftButtonPressed||model.ActiveDocumentId!=_gridDragDocument||
            !ReferenceEquals(SubtitleRows.ItemsSource,model.GridEvents)){ClearGridDrag();return;}
        var point=e.GetPosition(SubtitleRows);
        if(!_gridDragging)
        {
            if(Math.Abs(point.Y-_gridDragOrigin.Y)<3&&Math.Abs(point.X-_gridDragOrigin.X)<3)return;
            model.SelectedEvent=anchor;
            if(!ReferenceEquals(model.SelectedEvent,anchor)){ClearGridDrag();return;}
            _gridDragging=true;e.Pointer.Capture(SubtitleRows);
            if(_gridDragScrollTimer is null){_gridDragScrollTimer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(50)};_gridDragScrollTimer.Tick+=(_,_)=>GridDragScrollTick();}
            _gridDragScrollTimer.Start();
        }
        e.Handled=true;
        _gridDragPosition=point;ExtendGridDrag(model,anchor,point);
    }
    private void ExtendGridDrag(MainWindowViewModel model,AssEvent anchor,Point point)
    {
        var start=model.GridIndexOf(anchor);
        if(start<0){ClearGridDrag();return;}
        // Hit-test realized rows by vertical position, even when the pointer
        // is captured by the list rather than the original item.
        var rows=SubtitleRows.GetVisualDescendants().OfType<ListBoxItem>()
            .Where(row=>row.DataContext is AssEvent)
            .Select(row=>(Row:row,Position:row.TranslatePoint(default,SubtitleRows)))
            .Where(row=>row.Position.HasValue&&row.Row.Bounds.Height>0)
            .OrderBy(row=>row.Position!.Value.Y).ToArray();
        if(rows.Length==0)return;
        var hit=rows.FirstOrDefault(row=>point.Y<row.Position!.Value.Y+row.Row.Bounds.Height);
        var target=(AssEvent)(hit.Row??rows[^1].Row).DataContext!;
        var end=model.GridIndexOf(target);
        if(end<0||end==_gridDragEnd)return;
        _gridDragEnd=end;
        model.SetSelectedEvents(model.GridEvents.Skip(Math.Min(start,end)).Take(Math.Abs(end-start)+1));
    }
    private void GridDragReleased(object? sender,PointerReleasedEventArgs e)
    {
        if(!ReferenceEquals(e.Pointer,_gridDragPointer))return;
        if(_gridDragging)e.Handled=true;
        ClearGridDrag();
    }
    private void GridDragCaptureLost(object? sender,PointerCaptureLostEventArgs e)
    {
        if(_gridDragging&&ReferenceEquals(e.Pointer,_gridDragPointer)&&!ReferenceEquals(e.Pointer.Captured,SubtitleRows))ClearGridDrag();
    }
    private void GridWheelChanged(object? sender,PointerWheelEventArgs e)
    {
        if(e.Delta.Y==0||e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Control)||SubtitleGridScroll() is not {} scroll)return;
        var height=SubtitleGridRowHeight();
        if(height<=0)return;
        var target=GridScrollPolicy.WheelOffset(scroll.Offset.Y,scroll.Viewport.Height,scroll.Extent.Height,height,e.Delta.Y,e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Shift));
        scroll.Offset=new Vector(scroll.Offset.X,target);
        e.Handled=true;
    }
    private void ClearGridDrag()
    {
        _gridDragScrollTimer?.Stop();
        var pointer=_gridDragPointer;var captured=_gridDragging;
        _gridDragPointer=null;_gridDragAnchor=null;_gridDragging=false;_gridDragEnd=-1;
        if(captured&&ReferenceEquals(pointer?.Captured,SubtitleRows))pointer!.Capture(null);
    }
    private async void GridDoubleClick(object? sender,PointerPressedEventArgs e)
    {
        if(e.ClickCount!=2||!e.GetCurrentPoint(SubtitleRows).Properties.IsLeftButtonPressed||_model is not {} model||e.Source is not Visual source)return;
        var item=source as ListBoxItem ?? source.GetVisualAncestors().OfType<ListBoxItem>().FirstOrDefault();
        if(item?.DataContext is not AssEvent line||!model.Events.Contains(line))return;
        model.SelectedEvent=line;
        if(!ReferenceEquals(model.SelectedEvent,line))return;
        await model.Registry.InvokeAsync(CommandIds.TimingJumpStart,new(model.ActiveDocumentId));
    }
    private async void HandleKey(object? sender,KeyEventArgs e)
    {
        if(ColorNavigationActive){e.Handled=true;return;}
        TrackFastActorModifier(e);
        if(_model is null||e.Handled)return;
        if(e.Key==Key.RightAlt)_alignmentRightAlt=true;
        if(e.Key==Key.Escape&&AlignmentShortcutPopup.IsOpen){CancelAlignmentPicker();e.Handled=true;return;}
        var control=e.Source as Control;var context=HotkeyContext.Default;
        var ancestors=control is null?Array.Empty<Control>():control.GetVisualAncestors().OfType<Control>().Prepend(control).ToArray();
        if(e.Key is Key.Enter or Key.Escape && ancestors.Any(input=>input is VideoZoomControl))return;
        // Captured edit gestures and point/box selections own cancellation.
        // An idle overlay routes Escape normally through the Video context.
        if(e.Key==Key.Escape&&control is VisualOverlayControl {HasTransientInput:true} or VisualOverlayControl {HasPendingPositionSample:true})return;
        if(e.Key==Key.Escape&&_model.IsKaraokeMode&&_model.HasGesture&&ancestors.Contains(AudioRegion))return;
        var nowMs = System.Diagnostics.Stopwatch.GetTimestamp() * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        string? activePreedit = null;
        foreach(var input in ancestors)
        {
            if(input is TextBox or AutoCompleteBox)
            {
                var pre = input.GetVisualDescendants().OfType<TextPresenter>().Select(p=>p.PreeditText).FirstOrDefault(t=>!string.IsNullOrEmpty(t));
                if(!string.IsNullOrEmpty(pre)) { activePreedit = pre; break; }
            }
        }
        if(activePreedit is null && ActiveTextEditor.IsKeyboardFocusWithin)
            activePreedit = ActiveTextEditor.GetVisualDescendants().OfType<TextPresenter>().Select(p=>p.PreeditText).FirstOrDefault(t=>!string.IsNullOrEmpty(t));
        if(e.Key == Key.Enter && e.KeyModifiers == Avalonia.Input.KeyModifiers.None && _imeGuard.ShouldSuppressEnter(activePreedit, nowMs))
            return;
        _imeGuard.ObservePreedit(activePreedit, nowMs);
        if(!string.IsNullOrEmpty(activePreedit)) return;
        foreach(var input in ancestors)
        {
            if(e.Key==Key.Enter&&(input is AutoCompleteBox {IsDropDownOpen:true}||input is ComboBox {IsDropDownOpen:true}))return;
        }
        if(ancestors.Contains(ActiveTextEditor) && ActiveTextEditor.TryHandleInlineFontKey(e))return;
        if((e.Key==Key.F4&&e.KeyModifiers==Avalonia.Input.KeyModifiers.None||
            e.Key==Key.Down&&e.KeyModifiers==Avalonia.Input.KeyModifiers.Alt)&&
            (LineActor.IsKeyboardFocusWithin||LineEffect.IsKeyboardFocusWithin))
        {
            if(LineActor.IsKeyboardFocusWithin&&_model.FastActorEnabled)return;
            ToggleMetadataDropDown(LineActor.IsKeyboardFocusWithin?LineActor:LineEffect);
            e.Handled=true;return;
        }
        if(_model.FastActorEnabled && (LineActor.IsKeyboardFocusWithin||FastActorList.IsKeyboardFocusWithin) && e.KeyModifiers==Avalonia.Input.KeyModifiers.None && e.Key is Key.Up or Key.Down or Key.Enter)
        {
            if(LineActor.GetVisualDescendants().OfType<TextPresenter>().Any(p=>!string.IsNullOrEmpty(p.PreeditText)))return;
            LineActor.IsDropDownOpen=false;e.Handled=true;
            await _model.Registry.InvokeAsync(e.Key==Key.Enter?"actor/fast/accept":"actor/fast/step",new(_model.ActiveDocumentId),e.Key==Key.Up?-1:1);
            LineActor.Focus();return;
        }
        // A focused semantic button owns ordinary Enter. Treating it as the
        // editor's commit/next shortcut prevents keyboard activation of the
        // Original actions (and other authoring toolbar controls).
        if(e.Key==Key.Enter&&e.KeyModifiers==Avalonia.Input.KeyModifiers.None&&ancestors.Any(input=>input is Button))return;
        foreach(var current in ancestors)
        {
            if(current==SubtitleRows){context=HotkeyContext.SubtitleGrid;break;}
            if(current==EventEditorRegion){context=HotkeyContext.SubtitleEdit;break;}
            if(current==AudioRegion||current==AudioHost){context=HotkeyContext.Audio;break;}
            if(current==VideoRegion){context=HotkeyContext.Video;break;}
        }
        // Focus is authoritative across template/presenter boundaries.
        if(ActiveTextEditor.IsKeyboardFocusWithin)context=HotkeyContext.SubtitleEdit;
        if(ActiveTextEditor.IsKeyboardFocusWithin&&ActiveTextEditor.GetVisualDescendants().OfType<TextPresenter>().Any(p=>!string.IsNullOrEmpty(p.PreeditText)))return;
        var modifiers=Yoake.Core.Hotkeys.KeyModifiers.None;
        if(e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Control))modifiers|=Yoake.Core.Hotkeys.KeyModifiers.Control;
        if(e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Shift))modifiers|=Yoake.Core.Hotkeys.KeyModifiers.Shift;
        if(e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Alt))modifiers|=Yoake.Core.Hotkeys.KeyModifiers.Alt;
        if(e.KeyModifiers.HasFlag(Avalonia.Input.KeyModifiers.Meta))modifiers|=Yoake.Core.Hotkeys.KeyModifiers.Meta;
        // Enter in Actor/Effect commits and advances like the text editor (when dropdown is closed).
        var gesture=new HotkeyGesture(Yoake.UI.Commands.EditorKeyNames.FromEvent(e),modifiers);
        var insideDrawing = _drawingWorkspace is { IsVisible: true } drawing && ancestors.Contains(drawing);
        if (insideDrawing)
        {
            var inField = ancestors.Any(input => input is TextBox or AutoCompleteBox or NumericUpDown or ComboBox);
            var scoped = _model.Hotkeys.Resolve(gesture, [HotkeyContext.Drawing], globalTimingOverrides: false);
            if ((!inField || e.Key == Key.Escape) && scoped?.CommandId is { } drawingCommand &&
                drawingCommand.StartsWith("drawing/", StringComparison.Ordinal))
            {
                e.Handled = true;
                await _model.Registry.InvokeAsync(drawingCommand, new(_model.ActiveDocumentId, FocusContext: HotkeyContext.Drawing.ToString()));
            }
            return;
        }
        var binding=_model.Hotkeys.Resolve(gesture,[HotkeyContext.Default,context],_model.GlobalTimingHotkeys);
        var alignmentArrow=binding?.CommandId.StartsWith("subtitle/alignment/picker/",StringComparison.Ordinal)==true;
        var alignmentShortcut=alignmentArrow||binding?.CommandId.StartsWith("subtitle/set_alignment/an",StringComparison.Ordinal)==true;
        if(alignmentShortcut&&_alignmentRightAlt)return;
        if(binding is not null&&!(alignmentShortcut&&ActiveTextEditor.IsKeyboardFocusWithin)&&
            !HotkeyInputPolicy.MayRoute(binding,gesture,ancestors.Any(input=>input is TextBox or AutoCompleteBox),ActiveTextEditor.IsKeyboardFocusWithin))return;
        var commandId=e.Key==Key.Escape&&_model.HasGesture?CommandIds.EditCancel:binding?.CommandId;
        if(commandId is null)return;
        if(commandId is CommandIds.TextHardNewline or CommandIds.TextSoftNewline)
        {
            if(!ActiveTextEditor.IsKeyboardFocusWithin)return;
            if(commandId == CommandIds.TextHardNewline && e.Key == Key.Enter &&
                e.KeyModifiers == Avalonia.Input.KeyModifiers.Shift && _model.ShiftEnterSoftBreak)
                commandId = CommandIds.TextSoftNewline;
        }
        if(commandId==CommandIds.EditCommitNext && context==HotkeyContext.SubtitleEdit && !ActiveTextEditor.IsKeyboardFocusWithin && !LineActor.IsKeyboardFocusWithin && !LineEffect.IsKeyboardFocusWithin)commandId=CommandIds.EditCommit;
        _model.TextCursor=ActiveTextEditor.SourceIndex(ActiveTextEditor.CaretIndex);
        _model.TextSelectionStart=ActiveTextEditor.SourceIndex(ActiveTextEditor.SelectionStart);_model.TextSelectionEnd=ActiveTextEditor.SourceIndex(ActiveTextEditor.SelectionEnd);
        if(!alignmentArrow)CancelAlignmentPicker();
        e.Handled=true;
        await _model.Registry.InvokeAsync(commandId,new(_model.ActiveDocumentId,FocusContext:context.ToString()),alignmentArrow?modifiers:null);
    }
    private void ClearFastActorModifier(){_fastActorModifier=Key.None;_fastActorModifierDocument=null;_fastActorModifierLine=null;}
    private readonly ImeCompositionGuard _imeGuard = new();
    private bool ActorHasPreedit()=>LineActor.GetVisualDescendants().OfType<TextPresenter>().Any(p=>!string.IsNullOrEmpty(p.PreeditText));
    private void TrackFastActorModifier(KeyEventArgs e)
    {
        if(_model?.FastActorEnabled!=true||_model.FastActorMode!="Nanashi"||!LineActor.IsKeyboardFocusWithin||ActorHasPreedit()) {ClearFastActorModifier();return;}
        var control=e.Key is Key.LeftCtrl or Key.RightCtrl;
        var alt=e.Key is Key.LeftAlt or Key.RightAlt;
        var expected=control?Avalonia.Input.KeyModifiers.Control:alt?Avalonia.Input.KeyModifiers.Alt:Avalonia.Input.KeyModifiers.None;
        if(expected==Avalonia.Input.KeyModifiers.None || (e.KeyModifiers & ~expected)!=0){ClearFastActorModifier();return;}
        if(_fastActorModifier!=Key.None && _fastActorModifier!=e.Key){ClearFastActorModifier();return;}
        _fastActorModifier=e.Key;_fastActorModifierDocument=_model.ActiveDocumentId;_fastActorModifierLine=_model.SelectedEvent;
    }
    private async void HandleFastActorKeyUp(object? sender,KeyEventArgs e)
    {
        var key=_fastActorModifier;var document=_fastActorModifierDocument;var line=_fastActorModifierLine;
        ClearFastActorModifier();
        if(key==Key.None||e.Key!=key||_model?.FastActorEnabled!=true||_model.FastActorMode!="Nanashi"||!LineActor.IsKeyboardFocusWithin||ActorHasPreedit()||_model.ActiveDocumentId!=document||!ReferenceEquals(_model.SelectedEvent,line))return;
        var expected=key is Key.LeftCtrl or Key.RightCtrl?Avalonia.Input.KeyModifiers.Control:Avalonia.Input.KeyModifiers.Alt;
        if((e.KeyModifiers & ~expected)!=0)return;
        e.Handled=true;
        await _model.Registry.InvokeAsync(expected==Avalonia.Input.KeyModifiers.Control?"actor/fast/accept":"actor/fast/previous",new(document));
        LineActor.Focus();
    }
    private void UpdateFastActorPopup()
    {
        var enabled=_model?.FastActorEnabled==true;
        FastActorToggle.Content=enabled?">>":">";
        LineActor.MinimumPrefixLength=enabled?int.MaxValue:1;
        if(enabled){LineActor.IsDropDownOpen=false;LineActor.FilterMode=AutoCompleteFilterMode.StartsWith;}
        FastActorPopup.IsOpen=enabled&&(LineActor.IsKeyboardFocusWithin||FastActorList.IsKeyboardFocusWithin||FastActorPlayback.IsKeyboardFocusWithin||FastActorPlayback.IsDropDownOpen||FastActorMode.IsKeyboardFocusWithin||FastActorMode.IsDropDownOpen);
    }
    private async void HandleClosing(object? sender,WindowClosingEventArgs e)
    {
        if(ColorNavigationActive){e.Cancel=true;return;}
        if(_closingAllowed||_model is null)return;e.Cancel=true;if(_closingPending)return;_closingPending=true;
        try{await _model.Registry.InvokeAsync(CommandIds.AppExit,new(_model.ActiveDocumentId));}
        catch(Exception exception){_model.Registry.ReportFailure("window/close",exception);}
        finally{_closingPending=false;}
    }
    private void CloseRequested(object? sender,EventArgs args)
    {
        if(!Dispatcher.UIThread.CheckAccess()){Dispatcher.UIThread.Post(()=>CloseRequested(sender,args));return;}
        if(_model is {} model && _mainPlacementTracker is {} tracker)model.RememberMainWindowPlacement(tracker.Snapshot());
        _closingAllowed=true;Close();
    }
    public bool RedundantCaptionHidden {get;private set;}
    private void UpdateUiFontLayout()
    {
        var size=Application.Current is {} app&&app.Resources.TryGetResource("YoakeUiFontSize",null,out var value)&&value is double fontSize?fontSize:12;
        var scale=size/12;if(Math.Abs(scale-_uiColumnScale)<0.001)return;
        _uiColumnScale=scale;
        QueueGridColumnLayout();
    }
    private void UpdateChrome()
    {
        if(!OperatingSystem.IsWindows())return;
        var titleHeight=Math.Max(36,TitleTabStrip.Bounds.Height);
        if(Math.Abs(ExtendClientAreaTitleBarHeightHint-titleHeight)>0.5)ExtendClientAreaTitleBarHeightHint=titleHeight;
        // Avalonia 12's extended client area uses a decoration overlay. Its
        // title text paints ABOVE our tabs; hiding Win32 NC text alone cannot
        // fix that. Keep the framework caption buttons and their platform roles.
        var root=this.GetVisualAncestors().LastOrDefault()??this;
        var parts=root.GetVisualDescendants().OfType<Control>().ToArray();
        if(parts.FirstOrDefault(c=>c.Name=="PART_TitleTextPanel") is {} title)
        {title.IsVisible=false;RedundantCaptionHidden=true;}
        // Yoake uses standard Windows minimize/maximize/close, not the
        // optional Avalonia fullscreen caption action.
        if(parts.FirstOrDefault(c=>c.Name=="PART_FullScreenButton") is {} fullscreen)
            fullscreen.IsVisible=false;
        var buttons=parts.FirstOrDefault(c=>c.Name=="PART_OverlayPanel");
        // The title strip is taller than Fluent's default 30-DIP caption
        // buttons. Match the existing framework buttons to the strip so the
        // top of a maximized window remains clickable, without replacing
        // their caption roles or native window behavior.
        if(buttons is Panel panel && panel.Bounds.Height>0)
            foreach(var button in panel.Children.OfType<Button>())
                if(Math.Abs(button.Height-panel.Bounds.Height)>0.1 || double.IsNaN(button.Height))button.Height=panel.Bounds.Height;
        double inset=0;
        if(TryGetPlatformHandle() is {} handle)
            inset=Yoake.Native.WindowsChrome.CaptionWidth(handle.Handle,RenderScaling);
        if(buttons is {IsVisible:true}&&buttons.Bounds.Width>0&&buttons.TranslatePoint(default,this) is {} top)
            inset=Math.Max(inset,Math.Max(0,ClientSize.Width-top.X));
        var padding=new Thickness(0,0,inset,0);
        if(TitleTabStrip.Padding!=padding)TitleTabStrip.Padding=padding;
        UpdateTabLimit();
    }
    // Keep the + outside the scrolling region, with room for the caption
    // buttons and a small draggable title-bar gap even when many tabs exist.
    private void UpdateTabLimit()=>TabScroll.MaxWidth=Math.Max(0,TitleTabStrip.Bounds.Width-TitleTabStrip.Padding.Right-110);
    private void RevealActiveDocumentTab()
    {
        var id=_model?.ActiveDocumentId;
        if(id is null||id==_revealedDocumentTab)return;
        _revealedDocumentTab=id;
        Dispatcher.UIThread.Post(()=>
        {
            if(_model?.ActiveDocumentId!=id)return;
            TabScroll.UpdateLayout();
            var button=DocumentTabs.GetVisualDescendants().OfType<Button>()
                .FirstOrDefault(b=>b.Name=="ActivateDocumentTab"&&b.DataContext is DocumentTabViewModel tab&&tab.Id==id);
            if(button is null||button.TranslatePoint(default,TabScroll) is not {} point)return;
            var offset=TabScroll.Offset;
            var left=point.X-3;
            var right=point.X+button.Bounds.Width+42;
            var width=TabScroll.Viewport.Width;
            var target=left<0?offset.X+left:right>width?offset.X+right-width:offset.X;
            TabScroll.Offset=new Vector(Math.Clamp(target,0,Math.Max(0,TabScroll.Extent.Width-width)),offset.Y);
        },DispatcherPriority.Background);
    }

    private async void RecentFileClick(object? sender,RoutedEventArgs e){if(_model is not null&&sender is Control{DataContext:string path})await _model.Registry.InvokeAsync(CommandIds.SubtitleOpen,new(),path);}
    private static string? LocalPath(IStorageItem item)=>item.Path is{IsAbsoluteUri:true,IsFile:true} uri?uri.LocalPath:null;
    public async Task<string?> OpenSubtitleAsync()
    {
        var files=await StorageProvider.OpenFilePickerAsync(new(){Title="Open subtitle",AllowMultiple=false,FileTypeFilter=[SubtitleFiles,FilePickerFileTypes.All]});return files.Count>0?LocalPath(files[0]):null;
    }
    public async Task<string?> OpenMediaAsync()
    {
        var files=await StorageProvider.OpenFilePickerAsync(new(){Title="Open video/audio",AllowMultiple=false,FileTypeFilter=[MediaFiles,FilePickerFileTypes.All]});return files.Count>0?LocalPath(files[0]):null;
    }
    public Task<string?> OpenVideoAsync()=>OpenMediaTrackPickerAsync(true);
    public Task<string?> OpenAudioAsync()=>OpenMediaTrackPickerAsync(false);
    private async Task<string?> OpenMediaTrackPickerAsync(bool video)
    {
        var types=new FilePickerFileType(video?"Video":"Audio"){Patterns=video?["*.avi","*.mkv","*.mp4","*.mov","*.webm","*.wmv","*.mpeg","*.mpg","*.m2ts","*.ts","*.y4m"]:["*.wav","*.flac","*.mp3","*.aac","*.m4a","*.opus","*.ogg","*.mkv","*.mp4","*.avi"]};
        var files=await StorageProvider.OpenFilePickerAsync(new(){Title=video?"Open video":"Open audio",AllowMultiple=false,FileTypeFilter=[types,FilePickerFileTypes.All]});return files.Count>0?LocalPath(files[0]):null;
    }
    public async Task<string?> OpenKeyframesAsync()
    {
        var types=new FilePickerFileType("Keyframe lists and encoder logs"){Patterns=["*.txt","*.pass","*.stats","*.log"]};
        var files=await StorageProvider.OpenFilePickerAsync(new(){Title="Open keyframes",AllowMultiple=false,FileTypeFilter=[types,FilePickerFileTypes.All]});return files.Count>0?LocalPath(files[0]):null;
    }
    public async Task<string?> OpenTimecodesAsync()
    {
        var types=new FilePickerFileType("Timecodes v1/v2"){Patterns=["*.txt","*.tc","*.timecodes"]};
        var files=await StorageProvider.OpenFilePickerAsync(new(){Title="Open timecodes",AllowMultiple=false,FileTypeFilter=[types,FilePickerFileTypes.All]});return files.Count>0?LocalPath(files[0]):null;
    }
    public async Task<string?> SaveTimecodesAsync(string suggestedName)
    {
        var file=await StorageProvider.SaveFilePickerAsync(new(){Title="Save timecodes",SuggestedFileName=suggestedName,DefaultExtension="txt",ShowOverwritePrompt=true,FileTypeChoices=[new FilePickerFileType("Timecodes v2"){Patterns=["*.txt"]}]});return file is null?null:LocalPath(file);
    }
    public async Task<string?> SaveKeyframesAsync(string suggestedName)
    {
        var file=await StorageProvider.SaveFilePickerAsync(new(){Title="Save keyframes",SuggestedFileName=suggestedName,DefaultExtension="txt",ShowOverwritePrompt=true,FileTypeChoices=[new FilePickerFileType("Keyframe list"){Patterns=["*.txt"]}]});return file is null?null:LocalPath(file);
    }
    public async Task<string?> SaveSubtitleAsync(string suggestedName)
    {
        var file=await StorageProvider.SaveFilePickerAsync(new(){Title="Save subtitle",SuggestedFileName=suggestedName,DefaultExtension="ass",ShowOverwritePrompt=true,FileTypeChoices=[SubtitleFiles]});return file is null?null:LocalPath(file);
    }
    public async Task<string?> SaveAudioClipAsync(string suggestedName)
    {
        var file=await StorageProvider.SaveFilePickerAsync(new(){Title="Save selected-line audio clip",SuggestedFileName=suggestedName,DefaultExtension="wav",ShowOverwritePrompt=true,FileTypeChoices=[new FilePickerFileType("PCM audio"){Patterns=["*.wav"]}]});return file is null?null:LocalPath(file);
    }
    public async Task<UnsavedChoice> ConfirmUnsavedAsync(string title)
    {
        var result=await AskAsync("Unsaved changes",$"Save changes to {title}?",["Save","Discard","Cancel"]);return result==0?UnsavedChoice.Save:result==1?UnsavedChoice.Discard:UnsavedChoice.Cancel;
    }
    public async Task<EmbeddedOpenChoice> ConfirmEmbeddedReplaceAsync(string title)
    {
        var choice=await AskAsync("Unsaved changes",$"Save changes to {title} before opening the embedded subtitles?",["Save","Don’t Save","Open in New Window","Cancel"]);
        return choice switch {0=>EmbeddedOpenChoice.Save,1=>EmbeddedOpenChoice.Discard,2=>EmbeddedOpenChoice.NewWindow,_=>EmbeddedOpenChoice.Cancel};
    }
    public Task OpenEmbeddedInNewWindowAsync(OpenEmbeddedSubtitlesRequest request)
    {
        var exe=Environment.ProcessPath??throw new InvalidOperationException("Yoake executable unavailable.");
        var start=new System.Diagnostics.ProcessStartInfo(exe){UseShellExecute=false};
        if(Path.GetFileNameWithoutExtension(exe).Equals("dotnet",StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(System.Reflection.Assembly.GetEntryAssembly()!.Location);
        start.ArgumentList.Add("--new-window");start.ArgumentList.Add("--embedded-video");start.ArgumentList.Add(Path.GetFullPath(request.Path));
        start.ArgumentList.Add(request.TrackNumber!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if(!request.LoadMedia)start.ArgumentList.Add("--embedded-no-media");
        using var process=System.Diagnostics.Process.Start(start)??throw new InvalidOperationException("Could not start a new Yoake window.");
        return Task.CompletedTask;
    }
    public async Task<bool> ConfirmRevertAsync()=>await AskAsync("Reload subtitle","Discard edits and reload the file from disk?",["Reload","Cancel"])==0;
    public async Task<bool> ConfirmLinkedFilesAsync(IReadOnlyList<string> paths, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var names = paths.Select(path => path.StartsWith("?dummy:", StringComparison.OrdinalIgnoreCase) ? "Dummy video" : Path.GetFileName(path));
        var result = await AskAsync("Load linked files", "Open these files with this subtitle?\n\n" + string.Join("\n", names), ["Open", "Skip"]);
        token.ThrowIfCancellationRequested();
        return result == 0;
    }
    public async Task<int> ChooseVideoResolutionAsync(string title, string message, string[] choices, int initial, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var dialog = new Window { Title = title, Width = 460, SizeToContent = SizeToContent.Height, CanResize = false, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var panel = new StackPanel { Margin = new Thickness(18), Spacing = 10 };
        panel.Children.Add(new TextBlock { Text = message, TextWrapping = Avalonia.Media.TextWrapping.Wrap });
        var selected = Math.Clamp(initial, 0, choices.Length - 1);
        for (var i = 0; i < choices.Length; i++)
        {
            var index = i;
            var radio = new RadioButton { Content = choices[i], GroupName = "VideoResolutionChoice", IsChecked = i == selected };
            radio.IsCheckedChanged += (_, _) => { if (radio.IsChecked == true) selected = index; };
            panel.Children.Add(radio);
        }
        var buttons = new StackPanel { Orientation = Avalonia.Layout.Orientation.Horizontal, Spacing = 8, HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Right };
        var ok = new Button { Content = "OK", IsDefault = true };
        var cancel = new Button { Content = "Cancel", IsCancel = true };
        ok.Click += (_, _) => dialog.Close(selected);
        cancel.Click += (_, _) => dialog.Close(-1);
        buttons.Children.Add(ok); buttons.Children.Add(cancel); panel.Children.Add(buttons);
        dialog.Content = panel;
        using var registration = token.Register(() => Avalonia.Threading.Dispatcher.UIThread.Post(() => { if (dialog.IsVisible) dialog.Close(-1); }));
        var result = await dialog.ShowDialog<int?>(this) ?? -1;
        token.ThrowIfCancellationRequested();
        return result;
    }
    public async Task<bool> ConfirmVideoResolutionAsync(string title, string message, string accept, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var result = await AskAsync(title, message, [accept, "Keep current resolution"]);
        token.ThrowIfCancellationRequested();
        return result == 0;
    }
    public async Task ShowRecoveryAsync(MainWindowViewModel model,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();var dialog=new RecoveryWindow(model);
        using var registration=token.Register(()=>Avalonia.Threading.Dispatcher.UIThread.Post(()=>{if(dialog.IsVisible)dialog.Close();}));
        await dialog.ShowDialog(this);
    }
    public async Task ShowAttachmentsAsync(MainWindowViewModel model,Guid id,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();var dialog=new AttachmentsWindow(model,id);
        using var registration=token.Register(()=>Dispatcher.UIThread.Post(()=>{if(dialog.IsVisible)dialog.Close();}));
        await dialog.ShowDialog(this);
    }
    public async Task ShowResampleAsync(MainWindowViewModel model,Guid id,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();var dialog=new ResampleWindow(model,id);
        using var registration=token.Register(()=>Dispatcher.UIThread.Post(()=>{if(dialog.IsVisible)dialog.Close();}));
        await dialog.ShowDialog(this);
    }
    public async Task ShowFontManagerAsync(Fonts.FontCatalogService catalog, AssDocument? document, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var manager = new Fonts.FontManagerWindow(catalog, document);
        using var registration = token.Register(() => Dispatcher.UIThread.Post(() => { if (manager.IsVisible) manager.Close(); }));
        await manager.ShowDialog(this);
    }

    public async Task ShowFontCollectorAsync(MainWindowViewModel model,Guid id,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();var dialog=new FontCollectorWindow(model,id);
        using var registration=token.Register(()=>Dispatcher.UIThread.Post(()=>{if(dialog.IsVisible)dialog.Close();}));
        await dialog.ShowDialog(this);
    }
    public async Task<bool> ConfirmAttachmentOverwriteAsync(string path,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();var dialog=new Window{Name="AttachmentOverwriteDialog",Title="Replace extracted file?",Width=480,SizeToContent=SizeToContent.Height,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        var names=new NameScope();NameScope.SetNameScope(dialog,names);var panel=new StackPanel{Margin=new Thickness(12),Spacing=8};dialog.Content=panel;
        panel.Children.Add(new TextBlock{Text="Replace the existing file?\n"+path,TextWrapping=Avalonia.Media.TextWrapping.Wrap});
        var row=new StackPanel{Orientation=Avalonia.Layout.Orientation.Horizontal,Spacing=8};panel.Children.Add(row);
        var cancel=new Button{Name="AttachmentOverwriteCancel",Content="Keep existing",IsDefault=true,IsCancel=true};var replace=new Button{Name="AttachmentOverwriteConfirm",Content="Replace"};row.Children.Add(cancel);row.Children.Add(replace);
        names.Register(cancel.Name!,cancel);names.Register(replace.Name!,replace);names.Complete();cancel.Click+=(_,_)=>dialog.Close(false);replace.Click+=(_,_)=>dialog.Close(true);
        using var registration=token.Register(()=>Dispatcher.UIThread.Post(()=>{if(dialog.IsVisible)dialog.Close(false);}));
        return await dialog.ShowDialog<bool>(this);
    }
    public async Task<bool> ConfirmRecoveryDiscardAsync(string name,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var answer=await AskAsync("Discard recovery version",$"Permanently discard {name}? This may be the only recoverable copy.",["Cancel","Discard"]);
        token.ThrowIfCancellationRequested();return answer==1;
    }
    private async Task<int> AskAsync(string title,string message,string[] choices)
    {
        var dialog=new Window{Title=title,Width=440,SizeToContent=SizeToContent.Height,CanResize=false,WindowStartupLocation=WindowStartupLocation.CenterOwner};
        var panel=new StackPanel{Margin=new Thickness(18),Spacing=14};panel.Children.Add(new TextBlock{Text=message,TextWrapping=Avalonia.Media.TextWrapping.Wrap});
        var buttons=new StackPanel{Orientation=Avalonia.Layout.Orientation.Horizontal,Spacing=8,HorizontalAlignment=Avalonia.Layout.HorizontalAlignment.Right};
        for(var i=0;i<choices.Length;i++){var index=i;var button=new Button{Content=choices[i],IsDefault=i==0,IsCancel=i==choices.Length-1};button.Click+=(_,_)=>dialog.Close(index);buttons.Children.Add(button);}
        panel.Children.Add(buttons);dialog.Content=panel;return await dialog.ShowDialog<int?>(this) ?? -1;
    }
    public async Task<string?> ReadClipboardAsync()
    {
        if(Clipboard is null)return null;
        using var data=await Clipboard.TryGetDataAsync();
        return data is null?null:await data.TryGetTextAsync();
    }
    public async Task WriteClipboardAsync(string text){var clipboard=Clipboard??throw new InvalidOperationException("Clipboard is unavailable.");var data=new DataTransfer();data.Add(DataTransferItem.CreateText(text));await clipboard.SetDataAsync(data);await clipboard.FlushAsync();}
    public async Task WriteFrameClipboardAsync(Yoake.Native.DecodedVideoFrame image, Func<bool> isCurrent, CancellationToken token)
    {
        var clipboard = Clipboard ?? throw new InvalidOperationException("Image clipboard is unavailable.");
        var bitmap = await Task.Run(() => MainWindowViewModel.CreateBitmap(image), token);
        var data = new FrameClipboardTransfer(bitmap, isCurrent, token); var transferred=false;
        try
        {
            token.ThrowIfCancellationRequested();
            if (!isCurrent()) throw new OperationCanceledException("The video frame changed before copying.");
            await clipboard.SetDataAsync(data); transferred=true;
            token.ThrowIfCancellationRequested();
            if (!isCurrent()) throw new OperationCanceledException("The video frame changed during clipboard retries.");
            await clipboard.FlushAsync();
            token.ThrowIfCancellationRequested();
            if (!isCurrent()) throw new OperationCanceledException("The video frame changed before clipboard rendering.");
            data.Accept();
        }
        finally { if (!transferred) data.Dispose(); }
        // Successful SetData transfers ownership to Avalonia. In particular, a
        // failed Flush must leave a usable delayed-rendering bitmap until the
        // platform disposes the transfer, rather than a disposed image payload.
    }
    public Task<Yoake.Core.Media.DummyVideoOptions?> ShowDummyVideoAsync(Yoake.Core.Media.DummyVideoOptions initial) => new DummyVideoWindow(initial,e=>_model?.Registry.ReportFailure("video/dummy-color",e)).ShowDialog<Yoake.Core.Media.DummyVideoOptions?>(this);
    public Task<string?> ShowCustomAspectAsync(double current) => new VideoAspectWindow(current).ShowDialog<string?>(this);
    public async Task ShowVideoDetailsAsync(VideoDetails details) => await new VideoDetailsWindow(details).ShowDialog(this);
    public async Task<PasteOverFields?> ShowPasteOverAsync(PasteOverFields initial,CancellationToken token=default)
    {
        token.ThrowIfCancellationRequested();var dialog=new PasteOverWindow(initial);
        using var cancel=token.Register(()=>Dispatcher.UIThread.Post(()=>{if(dialog.IsVisible)dialog.Close(null);}));
        return await dialog.ShowDialog<PasteOverFields?>(this);
    }
    public Task ShowStylesAsync(SubtitleEditor editor)=>new StylesWindow(editor,_model?.StyleLibraryPath, _model?.SelectedEvent,_model?.StyleSplitWeights,weights=>{if(_model is {} model)_=model.Registry.InvokeAsync("styles/layout",new(),weights);}, _model?.FontCatalog,
        family=>{if(_model is {} model)_=model.RecordFontUseAsync(family);},_model?.StyleWindowSize,size=>{if(_model is {} model)_=model.Registry.InvokeAsync("styles/window-size",new(),size);}).ShowDialog(this);
    public Task ShowScriptInfoAsync(SubtitleEditor editor)=>new ScriptInfoWindow(editor).ShowDialog(this);
    public Task ShowFindAsync(MainWindowViewModel model)=>ShowFindAsync(model,false);
    public Task ShowFindAsync(MainWindowViewModel model,bool focusReplacement)
    {
        var existing=OwnedWindows.OfType<FindWindow>().FirstOrDefault(window=>window.DocumentId==model.ActiveDocumentId);
        if(existing is not null)existing.FocusSearch(focusReplacement);
        else new FindWindow(model,focusReplacement).Show(this);
        return Task.CompletedTask;
    }
}
