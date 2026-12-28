using Yoake.Core.Audio;
using Yoake.Core.Media;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows.Input;
using Avalonia;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using Yoake.Core.Commands;
using Yoake.Core.Jobs;
using Yoake.Core.Hotkeys;
using Yoake.Core.Settings;
using Yoake.Core.Subtitles;
using Yoake.Core.Undo;
using Yoake.Core.Workspace;
using Yoake.Native;
using Yoake.UI.Commands;
using Yoake.UI.Services;

namespace Yoake.UI.ViewModels;

public sealed partial class MainWindowViewModel : INotifyPropertyChanged, IDisposable
{
    private sealed class DocumentState(SubtitleEditor editor)
    {
        public SubtitleEditor Editor { get; } = editor;
        public string? PlaceholderBaseline;
        public PendingAudioTiming AudioTiming {get;}=new(editor);
        public bool KaraokeEnabled;
        public Dictionary<AssEvent,KaraokeEntry> Karaoke = [];
        public string KaraokeStatus="";
        public string VisualTool="Crosshair",VectorMode="Select";
        public string CurvedTextMode = "Arc";
        public string PositionMode="Endpoints",ScaleMode="Drag",RotateZMode="Ring",ShiftMode="All",DrawingMode="Select",DrawingPreset="No preset",NumericVisualTag="bord",VisualTagOperation="Adjust";
        public FastActorState FastActor = new();
        public bool ShowMotionData;
        public bool HasOpenedVideo;
        public VideoAspect VideoAspect = new();
        public VideoViewState VideoView = new();
        public int VideoProviderRevision;
        public CancellationTokenSource? FrameExtraction;
        public string[] StyleNames=editor.Document.Styles.Select(s=>s.Name).ToArray();
        public DocumentMedia? Media;
        public bool MediaLinksChanged, TimecodeLinkChanged, KeyframeLinkChanged;
        public FrameTiming? FrameTiming;
        public FrameTiming? ProviderFrameTiming;
        public ExternalTimecodes? ExternalTimecodes;
        public string? TimecodePath;
        public CancellationTokenSource? TimecodeLoading;
        public IReadOnlyList<int>? ExternalKeyframes;
        public string? KeyframePath;
        public CancellationTokenSource? KeyframeLoading;
        public WaveformData? Waveform;
        public double Time;
        public AssEvent? Selected;
        public int GridScrollRow;
        public bool HasProjectScroll;
        public SubtitleProjectView? PendingProjectView;
        public DocumentViewState? PendingLocalView;
        public AssEvent? OriginalLine;
        public string OriginalText="";
        public RecoveryLease RecoveryLease = new();
        public CancellationTokenSource? RecoveryWriting;
        public long RecoverySequence, DraftRevision;
        public string? LastRecoveryStamp;
        public EventEditDraft? RetainedDraft;
        public bool UnsavedSource;
        public string? RecoveryProvenance;
        public string? ImportedContainerPath;
        public CancellationTokenSource? AttachmentWork;
        public RecoveryLease AttachmentLease=new();
        public string AttachmentStatus="";
        public CancellationTokenSource? FontWork;
        public RecoveryLease FontLease=new();
        public Yoake.Core.Fonts.FontCollectionReport? FontReport;
        public Yoake.Core.Fonts.FontCollectionOutput? FontOutput;
        public long FontReportRevision=-1,FontReportDraftRevision=-1;
        public bool FontReportUnused;
        public List<string> FontLog=[];
        public string FontStatus="";
        public double FontProgress;
        public CancellationTokenSource? Loading;
        public CancellationTokenSource? VideoLoading, AudioLoading;
        public int MediaDraftPauses;
        public CancellationTokenSource? Editing;
        public SubtitleSearchToolState Search=new(new());
        public string SelectionStatus="";
        public CancellationTokenSource? SelectionCancellation;
        public CancellationTokenSource? AudioExport;
        public CancellationTokenSource AudioAnalysis = new();
        public double AudioStart,AudioSpan=20;
    }
    private readonly CommandRegistry _registry;
    private readonly WorkspaceManager _workspace;
    private readonly UndoManager _emptyUndo = new();
    private UndoManager _undo => ActiveEditor?.Undo ?? _emptyUndo;
    private readonly IThemeService _theme;
    private readonly SettingsStore _settingsStore;
    private readonly ApplicationPaths _paths;
    private readonly BackgroundJobService _jobs = new();
    private readonly Dictionary<Guid, DocumentState> _documents = [];
    private readonly SemaphoreSlim _videoRequestGate = new(1, 1);
    private AppSettings _settings;
    private Guid? _activeId;
    private AssDocument? _activeSubtitleDocument;
    private AssEvent? _selectedEvent;
    private DocumentMedia? _media;
    private WriteableBitmap? _videoFrame;
    private (Guid? Document, IVideoProvider Provider, int Index, double Seconds)? _successfulPreviewFrame;
    private WaveformData? _waveformSamples;
    private string _activeVisualTool = "Crosshair";
    private string _subtitleStatus = "Ready";
    private string _mediaStatus = "Open video/audio";
    private double _mediaDurationSeconds, _currentTimeSeconds;
    private long _seekGeneration;
    private long _previewSourceRevision=-1;
    private string? _previewSource;
    public long DisplayedPreviewRevision{get;private set;}
    public string? PreviewSource()
    {
        var revision=PreviewRevision;if(_previewSourceRevision==revision)return _previewSource;
        try{_previewSource=_activeSubtitleDocument?.SerializePreview(SelectedEvent,AudioPreviewValues(),_livePaint?.OtherText,BatchPreviewValues());}
        catch(ArgumentException){_previewSource=_activeSubtitleDocument?.Serialize();}
        _previewSourceRevision=revision;return _previewSource;
    }
    private byte[]? _decodedPixels;
    // The cache is owned by the serialized video request gate. Only raw
    // pixels enter it; the compositor writes into a separate working buffer.
    private readonly RawVideoFrameCache _rawVideoCache = new();
    private CancellationTokenSource? _queuedVideoRequest;
    private bool _explicitSeekUpdatesTime;
    private long _previewDecodeCount, _previewCacheHitCount;
    public long PreviewDecodeCount => Interlocked.Read(ref _previewDecodeCount);
    public long PreviewCacheHitCount => Interlocked.Read(ref _previewCacheHitCount);
    public int? PresentedVideoFrameIndex => _successfulPreviewFrame is {} frame &&
        frame.Document==_activeId && ReferenceEquals(frame.Provider,_media?.VideoProvider) ? frame.Index : null;
    public event EventHandler? FrameReady;
    private bool _disposed;
    private EventEditDraft? _draft;
    private readonly EventEditDraft _emptyDraft=new(AssDocument.CreateEmpty().NewEvent());
    public EventEditDraft EditorDraft=>Draft??_emptyDraft;
    public string EventEditorText
    {
        get=>IsDrawingGesture?VisualText:EditorDraft.Text;
        set{if(!IsDrawingGesture)EditorDraft.Text=value;}
    }
    public string VisualText=>_gesture is not null?SelectedEvent?.Text??"":Draft?.Text??"";
    private CancellationTokenSource? _editBurstDelay;
    public IEditorDialogs? Dialogs { get; set; }
    public SubtitleEditor? ActiveEditor => _activeId is { } id && _documents.TryGetValue(id,out var state) ? state.Editor : null;
    public Guid? ActiveDocumentId => _activeId;
    public CommandRegistry Registry => _registry;
    public (double Start,double Span) AudioViewport=>_activeId is {} id&&_documents.TryGetValue(id,out var state)?(state.AudioStart,state.AudioSpan):(0,20);
    public void RememberAudioViewport(double start,double span){if(_activeId is {} id&&_documents.TryGetValue(id,out var state)){state.AudioStart=start;state.AudioSpan=span;}}
    public HotkeyProfile HotkeyProfile { get; private set; } = null!;
    public HotkeyResolver Hotkeys => HotkeyProfile.Resolver;
    public ObservableCollection<DocumentTabViewModel> Tabs { get; } = [];
    public Dictionary<string,RegistryCommand> Actions { get; } = [];
    public IReadOnlyList<string> RecentFiles => _settings.RecentFiles;
    private readonly EventSelection _selection=[];
    public IList<AssEvent> SelectedEvents=>_selection;
    public void SetSelectedEvents(IEnumerable<AssEvent> lines) { _selection.Replace(lines); if (_draft is { IsChanged: false }) _draft.BatchTargets = null; OnPropertyChanged(nameof(SelectedEvents));_registry.NotifyStateChanged(); if (_automationCatalog is not null) ScheduleAutomationValidation(); }
    public bool IsSynchronizingSelection { get; private set; }
    public int TextCursor {get=>_textCursor;set{if(_textCursor==value)return;_textCursor=value;_registry.NotifyStateChanged();}}
    public EventEditDraft? Draft
    {
        get => _draft;
        private set
        {
            if (_draft is not null) { _draft.PropertyChanged -= DraftChanged; ClearBatchPreview(_draft); }
            SetField(ref _draft,value);OnPropertyChanged(nameof(EditorDraft));OnPropertyChanged(nameof(EventEditorText)); UpdateCharacterCounter();
            ConfigureTimingDraft();
            if (_draft is not null) _draft.PropertyChanged += DraftChanged;
            RefreshFormatting();
        }
    }
    private void DraftChanged(object? sender,PropertyChangedEventArgs e)
    {
        if(e.PropertyName==nameof(EventEditDraft.Text))OnPropertyChanged(nameof(EventEditorText));
        if (e.PropertyName is nameof(EventEditDraft.Text) or nameof(EventEditDraft.Start) or nameof(EventEditDraft.End)) UpdateCharacterCounter();
        if(e.PropertyName is nameof(EventEditDraft.TimingStart) or nameof(EventEditDraft.TimingEnd) or nameof(EventEditDraft.TimingDuration))return;
        if(e.PropertyName is nameof(EventEditDraft.Start) or nameof(EventEditDraft.End))OnPropertyChanged(nameof(RelativeTimingDisplay));
        if(_publishingAudioTiming)return;
        if(e.PropertyName is nameof(EventEditDraft.IsChanged) or nameof(EventEditDraft.Duration))return;
        if(e.PropertyName==nameof(EventEditDraft.Actor))FastActorDraftChanged();
        if(_activeId is {} recoveryId&&_documents.TryGetValue(recoveryId,out var recoveryState))recoveryState.DraftRevision++;
        if(_activeId is {} fontOwner)CancelFontWork(fontOwner);
        InvalidateResamplePreview(_activeId);
        if((e.PropertyName is nameof(EventEditDraft.Start) or nameof(EventEditDraft.End))&&SelectedEvent is {} timed)AudioTiming?.Clear(timed);
        if(_activeId is {} editingId&&_documents.TryGetValue(editingId,out var editingState))editingState.Editing?.Cancel();
        if(Draft is {} changedDraft)
        {
            changedDraft.BatchTargets ??= CaptureBatchTargets(changedDraft.Line);
            try{SelectedEvent?.ShowDraft(Draft.Values);UpdateBatchPreview(changedDraft);}catch(ArgumentException){/* Invalid metadata remains editable, never saved. */}
        }
        if(e.PropertyName is nameof(EventEditDraft.Layer) or nameof(EventEditDraft.Style) or nameof(EventEditDraft.Actor) or nameof(EventEditDraft.Effect) or nameof(EventEditDraft.MarginL) or nameof(EventEditDraft.MarginR) or nameof(EventEditDraft.MarginV) or nameof(EventEditDraft.Start) or nameof(EventEditDraft.End))GridColumnContentChanged?.Invoke();
        InvalidateSubtitlePreview(true);OnPropertyChanged(nameof(PreviewRevision));
        _editBurstDelay?.Cancel();_editBurstDelay?.Dispose();_editBurstDelay=null;
        if(_activeId is not {} draftOwner||!_documents.TryGetValue(draftOwner,out var draftState)||draftState.MediaDraftPauses==0&&!draftState.KaraokeEnabled)
        {var delay=new CancellationTokenSource();_editBurstDelay=delay;_=FinalizeBurstAsync(delay.Token);}
        if (_workspace.ActiveDocument is {} session) session.IsDirty=(ActiveEditor?.IsDirty??false)||(Draft?.IsChanged??false)||(_documents.GetValueOrDefault(session.Id)?.Karaoke.Values.Any(e=>e.Plan.Changed)??false)||(_documents.GetValueOrDefault(session.Id)?.UnsavedSource??false);
        _registry.NotifyStateChanged();
        if(e.PropertyName is nameof(EventEditDraft.Text) or nameof(EventEditDraft.Style))RefreshFormatting();
        KaraokeDraftChanged();
        if(e.PropertyName is nameof(EventEditDraft.Start) or nameof(EventEditDraft.End))UpdateAudioPlaybackEnd();
    }
    private async Task FinalizeBurstAsync(CancellationToken token)
    {
        try{await Task.Delay(900,token);Avalonia.Threading.Dispatcher.UIThread.Post(()=>{if(!token.IsCancellationRequested&&!_disposed&&!IsKaraokeMode)CommitDraft();});}catch(OperationCanceledException){}
    }
    public event Action? GridColumnContentChanged;
    public IReadOnlyList<AssEvent> Events => _activeSubtitleDocument?.Events ?? (IReadOnlyList<AssEvent>)Array.Empty<AssEvent>();
    public IReadOnlyList<string> StyleNames => _activeId is {} id&&_documents.TryGetValue(id,out var state)?state.StyleNames:[];
    // A deleted style remains a valid reference in ASS. Keep the selected
    // line's literal name visible without pretending the definition exists.
    public IReadOnlyList<string> LineStyleChoices=>SelectedEvent?.Style is {} name&&!StyleNames.Contains(name)
        ?[..StyleNames,name]:StyleNames;
    // Toshi-ban lists dialogue actors case-insensitively; retain Yoake's
    // useful Mangetsu actor declarations but omit internal applied-style targets.
    public IReadOnlyList<string> ActorNames => Events.Where(line=>!line.IsComment||MangetsuMetadata.Kind(line)==MangetsuMetadataKind.Actor)
        .Where(line=>MangetsuMetadata.Kind(line)!=MangetsuMetadataKind.Actor||!MangetsuMetadata.IsAppliedStylesTarget(line.Actor))
        .Select(line=>line.Actor.Trim()).Where(s=>s.Length>0)
        .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase).ToArray();
    public IReadOnlyList<string> EffectNames => Events.Select(line=>line.Effect).Where(s=>s.Length>0)
        .Distinct(StringComparer.Ordinal).Order(StringComparer.CurrentCulture).ToArray();
    public void RefreshMetadataChoices(bool actor)=>OnPropertyChanged(actor?nameof(ActorNames):nameof(EffectNames));
    public AssEvent? SelectedEvent
    {
        get => _selectedEvent;
        set
        {
            if (ReferenceEquals(_selectedEvent,value)) return;
            CancelGesture();
            if (!CommitDraft()) { OnPropertyChanged(); return; }
            // Audition playback owns its originally requested interval, not
            // the editor selection. Ordinary synchronized video may still seek.
            if(IsVideoPlaying&&!_suppressSelectionSeek&&VideoAutoSeek)
                StopPlayback(refreshPreview:false);
            _audioPlaybackLine=null; // freeze dynamic audio endpoint on navigation
            if(_selectedEvent is {} previousLine&&Events.Contains(previousLine))AudioTiming?.Clear(previousLine);
            OnPropertyChanged(nameof(HasPendingAudioTiming));
            var previousActor=_selectedEvent?.Actor;
            _selectedEvent?.ShowDraft(null);_selectedEvent=value; _activeSubtitleDocument?.UpdateCurrentEvent(value); ReloadDraft();EnsureKaraokeSafe();NotifyKaraoke();
            // A programmatic jump outside the bulk selection must select its
            // destination. Moving the current row inside that selection keeps it.
            if(value is null)SetSelectedEvents([]);
            else if(!SelectedEvents.Contains(value))SetSelectedEvents([value]);
            if(!IsSynchronizingSelection)FastActorLineChanged(previousActor);
            OnPropertyChanged(); OnPropertyChanged(nameof(HasSelectedEvent));OnPropertyChanged(nameof(SelectedIsComment));
            if (!_suppressSelectionSeek&&value?.StartMilliseconds is { } start &&
                (_media?.HasVideo==true ? VideoAutoSeek&&!IsVideoPlaying : !IsPlaying))
            {
                // A subtitle can start between frames. The containing frame's
                // timestamp precedes the line, so seek to its first visible frame.
                var times=FrameTimes;
                CurrentTimeSeconds=times.Count>0&&CanShiftByFrames
                    ? times[Math.Clamp(ActiveFrameTiming().FrameAtMilliseconds(start,FrameTimeKind.Start),0,times.Count-1)]
                    : start/1000d;
            }
            _registry.NotifyStateChanged();
            UpdateAudioPlaybackEnd();
        }
    }
    public bool HasSelectedEvent => SelectedEvent is not null;
    public bool SelectedIsComment=>SelectedEvent?.IsComment??false;
    public string? ActiveSubtitlePath => _workspace.ActiveDocument?.Path;
    public string SuggestedSubtitleFileName => _workspace.ActiveDocument?.Title is { Length:>0 } title ? (Path.HasExtension(title) ? title : title+".ass") : "subtitle.ass";
    public string SubtitleStatus
    {
        get => _subtitleStatus;
        private set
        {
            if (_subtitleStatus == value) return;
            SetField(ref _subtitleStatus, value);
            OnPropertyChanged(nameof(SubtitleStatusDetails));
            OnPropertyChanged(nameof(SubtitleStatusReadout));
        }
    }
    public string MediaStatus { get=>_mediaStatus; private set=>SetField(ref _mediaStatus,value); }
    public string ActiveVisualTool { get=>VisualState?.VisualTool??_activeVisualTool; private set{if(VisualState is {} state)state.VisualTool=value;SetField(ref _activeVisualTool,value);OnPropertyChanged();OnPropertyChanged(nameof(IsPositionTool));OnPropertyChanged(nameof(IsClipTool));} }
    public bool IsPositionTool=>ActiveVisualTool=="Position";
    public bool IsClipTool=>ActiveVisualTool=="Clip";
    public long PreviewRevision => Volatile.Read(ref _subtitleRevision);
    public string TimeDisplay => AssTime.Format((long)(CurrentTimeSeconds*1000));
    public string DurationDisplay => AssTime.Format((long)(MediaDurationSeconds*1000));
    public WriteableBitmap? VideoFrame
    {
        get=>_videoFrame;
        private set { if(value is null)_successfulPreviewFrame=null; if (ReferenceEquals(_videoFrame,value)) return; var old=_videoFrame; _videoFrame=value; OnPropertyChanged(); old?.Dispose(); }
    }
    public WaveformData? WaveformSamples { get=>_waveformSamples; private set=>SetField(ref _waveformSamples,value); }
    public bool HasAudio => _media?.HasAudio == true;
    public double MediaDurationSeconds { get=>_mediaDurationSeconds; private set { SetField(ref _mediaDurationSeconds,Math.Max(0,value)); OnPropertyChanged(nameof(DurationDisplay)); } }
    public double CurrentTimeSeconds
    {
        get=>_currentTimeSeconds;
        set
        {
            var time=MediaDurationSeconds>0 ? Math.Clamp(value,0,MediaDurationSeconds) : Math.Max(0,value);
            if (!double.IsFinite(time) || Math.Abs(_currentTimeSeconds-time)<0.00001) return;
            if(!_clockUpdateFromPlayback)CancelGesture();
            if (_activeId is { } frameOwner && _documents.TryGetValue(frameOwner, out var frameState) &&
                FrameNavigation.AtTime(FrameTimes,time)!=FrameNavigation.AtTime(FrameTimes,_currentTimeSeconds)) frameState.FrameExtraction?.Cancel();
            _currentTimeSeconds=time; OnPropertyChanged(); OnPropertyChanged(nameof(TimeDisplay));OnPropertyChanged(nameof(FramePositionDisplay));OnPropertyChanged(nameof(RelativeTimingDisplay));
            // Video highlighting follows the frame actually published below, not the audio clock.
            if(_media?.HasVideo!=true)RefreshGridFrameHighlight();
            if (!_clockUpdateFromPlayback && !_explicitSeekUpdatesTime && _media?.HasVideo==true) _=RefreshVideoFrameAsync(time);
        }
    }
    public MainWindowViewModel(CommandRegistry registry, WorkspaceManager workspace, UndoManager undo, IThemeService theme,
        SettingsStore settingsStore, AppSettings settings, ApplicationPaths? paths = null)
    {
        _registry=registry; _workspace=workspace; _theme=theme; _settingsStore=settingsStore; _settings=settings.Normalize();
        _paths = paths ?? ApplicationPaths.ForProfile(AppContext.BaseDirectory, Path.GetDirectoryName(Path.GetFullPath(settingsStore.Path))!);
        InitializeWorkspacePersistence();
        FontCatalog = new(_paths.User, _paths.Local);
        InitializeHotkeyCommands();
        RegisterApplicationCommands();
        RegisterUiFontCommands();
        RegisterEditorCommands();
        RegisterInlineInsertionCommands();
        RegisterAlignmentCommands();
        RegisterFastActorCommands();
        RegisterAssistantCommands();
        RegisterKanjiTimingCommands();
        RegisterEncodingCommands();
        RegisterEmbeddedSubtitleCommands();
        RegisterMangetsuMetadataCommands();
        RegisterLineFoldCommands();
        RegisterGridCommands();
        RegisterLineCommands();
        RegisterVideoOptions();
        RegisterSearchCommands();
        RegisterTimingCommands();
        RegisterPostprocessCommands();
        RegisterKeyframeCommands();
        RegisterTimecodeCommands();
        RegisterAudioPresentationCommands();
        RegisterSelectionCommands();
        RegisterAudioExportCommands();
        RegisterAudioPlaybackCommands();
        RegisterAudioTimingCommands();
        RegisterKaraokeCommands();
        RegisterAutomaticKaraokeCommands();
        RegisterDrawingCommands();
        RegisterMediaOwnershipCommands();
        RegisterVideoUtilityCommands();
        RegisterVideoPresentationCommands();
        RegisterFrameImageCommands();
        InitializeRecovery();
        RegisterAttachmentCommands();
        RegisterResampleCommands();
        RegisterFontCollectorCommands();
        RegisterMotionTrackingCommands();
        InitializeAutomationCommands();
        _registry.CommandFailed+=(_,e)=>SubtitleStatus=e.Exception.Message;
        _workspace.Changed+=OnWorkspaceChanged;
        CreateNewDocument();
    }
    public bool CommitDraft()
    {
        _cancelInlineFontNavigation?.Invoke();
        if (_livePaint?.HasPreview == true) _livePaint.AbandonPreview();
        if(HasGesture){SubtitleStatus="Finish or cancel the current gesture first.";return false;}
        if (Draft?.IsChanged!=true || SelectedEvent is null || ActiveEditor is null) return true;
        if(IsKaraokeMode&&KaraokePlan?.Changed==true){SubtitleStatus="Commit or cancel the karaoke plan before publishing this edit draft.";return false;}
        try { CommitEditBoxDraft(ActiveEditor,Draft); ReloadDraft(); return true; }
        catch(Exception e) { SubtitleStatus=e.Message; return false; }
    }
    private void ReloadDraft()
    {
        _editBurstDelay?.Cancel();_editBurstDelay?.Dispose();_editBurstDelay=null;
        OnPropertyChanged(nameof(LineStyleChoices));
        SelectedEvent?.ShowDraft(null);Draft=SelectedEvent is {} line?new EventEditDraft(line):null;
        RestoreTextPosition();
        RefreshOriginalText();
        if(!_publishingKaraoke)EnsureKaraokeSafe();NotifyKaraoke(false);UpdateAudioPlaybackEnd();
        if(AssVisualTags.Clip(Draft?.Text??"") is {} clip)InverseClip=clip.Inverse;
        InvalidateSubtitlePreview(true);OnPropertyChanged(nameof(PreviewRevision));OnPropertyChanged(nameof(SelectedIsComment));
        if(_workspace.ActiveDocument is {} session)session.IsDirty=(ActiveEditor?.IsDirty??false)||(_documents.GetValueOrDefault(session.Id)?.Karaoke.Values.Any(e=>e.Plan.Changed)??false)||(_documents.GetValueOrDefault(session.Id)?.UnsavedSource??false);
    }
    private void CreateNewDocument()
    {
        CancelGesture();
        if (!CommitDraft()) return;
        var document = CreateConfiguredDocument(out var warning);
        var session=_workspace.CreateUntitled(); Attach(session,document);
        _documents[session.Id].PlaceholderBaseline=_documents[session.Id].Editor.Document.Serialize();
        SynchronizeActiveDocument(); SubtitleStatus=warning ?? "New ASS document";
    }
    private void Attach(DocumentSession session, AssDocument document)
    {
        if(_documents.TryGetValue(session.Id,out var previous)){CancelAttachmentWork(session.Id);CancelFontWork(session.Id);InvalidateRecovery(session.Id);previous.AudioExport?.Cancel();}
        var state=new DocumentState(new SubtitleEditor(document)){AudioSpan=AudioWindowSeconds,Search=new(_settings.SearchPreferences??new())}; _documents[session.Id]=state;
        state.Editor.Undo.SetHistoryLimit(UserPreferences.UndoLimit);
        state.Editor.Undo.CaptureContext = () => _activeId==session.Id && ReferenceEquals(ActiveEditor,state.Editor) ? CaptureHistoryLocation() : null;
        if(session.Path is not null)
        {
            var view=SubtitleProjectView.Read(document);
            state.PendingProjectView=view;
            if(view.ActiveLine is {} row && document.Events.Count>0)
                state.Selected=document.Events[Math.Clamp(row,0,document.Events.Count-1)];
            if(view.ScrollPosition is {} scroll){state.GridScrollRow=Math.Clamp(scroll,0,Math.Max(0,document.Events.Count-1));state.HasProjectScroll=true;}
            else if(view.ActiveLine is {} active){state.GridScrollRow=Math.Clamp(active,0,Math.Max(0,document.Events.Count-1));}
            RestoreLocalDocumentView(session.Path, state);
        }
        if(previous is null)session.PropertyChanged+=(_,args)=>{if(args.PropertyName is nameof(DocumentSession.Path) or nameof(DocumentSession.Title)){InvalidateRecovery(session.Id);CancelFontWork(session.Id);}};
        var gridOrderChanged = false;
        ((System.Collections.Specialized.INotifyCollectionChanged)document.Events).CollectionChanged += (_, _) => gridOrderChanged = true;
        document.Changed+=(_,_)=> { CancelFontWork(session.Id);if(!_publishingAttachments)CancelAttachmentWork(session.Id);state.AudioTiming.Reconcile();ReconcileKaraoke(state);state.Editing?.Cancel();session.IsDirty=true; ScheduleDocumentAutomationSync(session.Id); if (_activeId==session.Id && ReferenceEquals(_activeSubtitleDocument, document)) { RefreshMetadataVisibility(gridOrderChanged && _hiddenStyleEvents.Count > 0); GridColumnContentChanged?.Invoke();if(!_publishingAudioTiming)FinishAudioTimingGesture(false);InvalidateSubtitlePreview(true); OnPropertyChanged(nameof(PreviewRevision));UpdateAudioPlaybackEnd();OnPropertyChanged(nameof(HasPendingAudioTiming)); ScheduleAutomationValidation(); } gridOrderChanged = false; };
        state.Editor.Undo.Changed+=(_,_)=>
        {
            session.IsDirty=state.Editor.IsDirty||state.UnsavedSource||state.Karaoke.Values.Any(e=>e.Plan.Changed)||(_activeId==session.Id&&Draft?.IsChanged==true);
            var names=document.Styles.Select(s=>s.Name).ToArray();var namesChanged=!names.SequenceEqual(state.StyleNames);
            if(namesChanged)state.StyleNames=names;
            if(_activeId==session.Id&&ReferenceEquals(_activeSubtitleDocument,document))
            {
                // Refresh choices before the draft binding selects the renamed
                // style. Otherwise ComboBox retains an absent/blank selection.
                if(namesChanged)OnPropertyChanged(nameof(StyleNames));
                if(!_publishingAudioTiming&&!_publishingPasteOver&&!_publishingAttachments&&!_publishingKaraoke&&!_publishingResample&&
                    !(state.KaraokeEnabled&&state.Karaoke.Values.Any(p=>p.Plan.Changed)&&Draft?.IsChanged==true))ReloadDraft();_registry.NotifyStateChanged();
            }
        };
        state.Editor.MarkSaved();
        ScheduleDocumentAutomationSync(session.Id);
    }
    public bool OpenSubtitle(string path,System.Text.Encoding? encoding=null)
    {
        CancelGesture();
        if (!CommitDraft()) return false;
        try
        {
            var full=Path.GetFullPath(path); var existing=_workspace.Documents.FirstOrDefault(s=>string.Equals(s.Path,full,StringComparison.OrdinalIgnoreCase));
            if (existing is not null) { _workspace.Activate(existing.Id); return true; }
            var doc=encoding is null?AssDocument.Load(full):AssDocument.Load(full,encoding); OpenLoadedSubtitle(full,doc,_activeId); Remember(full); SubtitleStatus=$"Loaded {doc.Events.Count} events"; return true;
        }
        catch(Exception e) { SubtitleStatus=$"Open failed: {e.Message}"; return false; }
    }
    private DocumentSession OpenLoadedSubtitle(string full,AssDocument document,Guid? originatingTab)
    {
        var session=_workspace.ActiveDocument;
        if(session is not null && session.Id==originatingTab && session.Path is null && !session.IsDirty &&
           _documents.TryGetValue(session.Id,out var state) && !state.Editor.IsDirty &&
           !state.Editor.Undo.CanUndo && !state.Editor.Undo.CanRedo && Draft?.IsChanged!=true &&
           !state.UnsavedSource && state.Media is null && state.ExternalTimecodes is null && state.ExternalKeyframes is null &&
           state.Loading is null && state.VideoLoading is null && state.AudioLoading is null &&
           state.TimecodeLoading is null && state.KeyframeLoading is null && state.Editing is null &&
           !state.Karaoke.Values.Any(k=>k.Plan.Changed) &&
           state.PlaceholderBaseline is { } baseline && state.Editor.Document.Serialize()==baseline)
        {
            // Reuse only a genuinely untouched placeholder; preserve edited,
            // recovered, media-bearing and undoable untitled documents.
            state.Search.Cancellation?.Cancel();state.AudioAnalysis.Cancel();state.AudioAnalysis.Dispose();
            CloseAutomationDocument(session.Id);
            session.Path=full;session.Title=Path.GetFileName(full);
            Attach(session,document);SynchronizeActiveDocument();return session;
        }
        session=_workspace.Open(full);Attach(session,document);SynchronizeActiveDocument();return session;
    }
    private bool _openingSubtitle;
    private CancellationTokenSource? _subtitleOpenCancellation;
    private Guid? _subtitleOpenMediaDocument;
    public bool OpeningSubtitle { get => _openingSubtitle; private set { SetField(ref _openingSubtitle, value); OnPropertyChanged(nameof(OpeningSubtitleOverlayVisible)); _registry.NotifyStateChanged(); } }
    public bool OpeningSubtitleOverlayVisible => OpeningSubtitle && !MediaLoadingVisible;
    public string OpeningSubtitleText { get; private set; } = "Opening subtitle…";
    // Shell invocations own a new tab; in-app Video > Open still attaches to
    // the current document. Never route an external video through ASS parsing.
    public async Task<bool> OpenExternalFileAsync(string path)
    {
        var full=Path.GetFullPath(path);
        var extension=Path.GetExtension(full).ToLowerInvariant();
        if(extension is ".ass" or ".ssa" or ".srt")return await OpenDroppedSubtitleAsync(full);
        if(extension is not (".mkv" or ".mp4" or ".webm" or ".avi" or ".mov" or ".m4v" or ".ts"))
        {SubtitleStatus="Unsupported external file: "+Path.GetFileName(full);return false;}
        if(!File.Exists(full)){SubtitleStatus="File not found: "+full;return false;}
        var existing=_workspace.Documents.FirstOrDefault(session=>_documents.TryGetValue(session.Id,out var state)&&
            state.Media?.VideoSourcePath is {} video&&SameMediaPath(video,full));
        if(existing is not null)
        {
            await Registry.InvokeAsync(CommandIds.WorkspaceActivateTab,new(_activeId),existing.Id);
            return _activeId==existing.Id;
        }
        var previous=_activeId;
        await Registry.InvokeAsync(CommandIds.SubtitleNew,new(previous));
        if(_activeId is not {} id||id==previous)return false;
        if(!await OpenMediaAsync(full))return false;
        if(_workspace.Documents.FirstOrDefault(s=>s.Id==id) is {} owner && owner.Path is null)
            owner.Title=Path.GetFileName(full);
        return true;
    }
    public Task<bool> OpenDroppedSubtitleAsync(string path,bool openAssociatedMedia=true)
        => OpenSubtitleForUserAsync(path,openAssociatedMedia:openAssociatedMedia);
    private async Task<bool> OpenSubtitleForUserAsync(string path,System.Text.Encoding? encoding=null,bool openAssociatedMedia=true)
    {
        if (OpeningSubtitle) return false;
        CancelGesture();
        if (!CommitDraft()) return false;
        var originatingTab=_activeId;
        OpeningSubtitleText = $"Opening {Path.GetFileName(path)}…";
        OnPropertyChanged(nameof(OpeningSubtitleText)); OpeningSubtitle = true;
        using var cancellation = new CancellationTokenSource(); _subtitleOpenCancellation = cancellation;
        try
        {
            var full = Path.GetFullPath(path);
            var existing = _workspace.Documents.FirstOrDefault(s => string.Equals(s.Path, full, StringComparison.OrdinalIgnoreCase));
            if (existing is not null) { _workspace.Activate(existing.Id); return true; }
            var doc = await Task.Run(() => encoding is null?AssDocument.Load(full):AssDocument.Load(full,encoding), cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            if (_disposed) return false;
            // A second route may have opened the same file while parsing.
            existing = _workspace.Documents.FirstOrDefault(s => string.Equals(s.Path, full, StringComparison.OrdinalIgnoreCase));
            if (existing is not null) { _workspace.Activate(existing.Id); return true; }
            var session = OpenLoadedSubtitle(full, doc, originatingTab);
            Remember(full); SubtitleStatus = $"Loaded {doc.Events.Count} events";
            if (openAssociatedMedia && _media is null)
            {
                _subtitleOpenMediaDocument = session.Id;
                await OpenAssociatedMediaAsync(full,session.Id,cancellation.Token);
                cancellation.Token.ThrowIfCancellationRequested();
            }
            await RestoreProjectVideoAsync(session.Id);
            RestoreLocalMediaView(session.Id);
            cancellation.Token.ThrowIfCancellationRequested();
            if(_activeId==session.Id)OnPropertyChanged(nameof(ProjectScrollRow));
            return true;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { SubtitleStatus = "Opening canceled."; return false; }
        catch (Exception e) { SubtitleStatus = $"Open failed: {e.Message}"; _registry.ReportFailure(CommandIds.SubtitleOpen, e); return false; }
        finally { _subtitleOpenMediaDocument=null; if (ReferenceEquals(_subtitleOpenCancellation,cancellation)) _subtitleOpenCancellation=null; OpeningSubtitle = false; }
    }
    private void CancelSubtitleOpen()
    {
        _subtitleOpenCancellation?.Cancel();
        if (_subtitleOpenMediaDocument is { } id && _documents.TryGetValue(id,out var state)) { state.Loading?.Cancel(); state.AudioLoading?.Cancel(); }
    }
    private void Remember(string path)
    {
        _settings=_settings with { RecentFiles=new[] {path}.Concat(_settings.RecentFiles.Where(p=>!p.Equals(path,StringComparison.OrdinalIgnoreCase))).Take(UserPreferences.RecentFilesLimit).ToArray() };
        _settingsStore.Save(_settings); OnPropertyChanged(nameof(RecentFiles));
    }
    public bool SaveActiveSubtitle(string path,bool utf8=false)
    {
        CancelGesture();
        if (!CommitDraft() || ActiveEditor is null || _workspace.ActiveDocument is not { } session) return false;
        _automationReferenceSaves.Add(session.Id);
        try
        {
            var full = Path.GetFullPath(path);
            if (_workspace.Documents.Any(s => s.Id != session.Id && string.Equals(s.Path, full, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidOperationException("This path is already open in another tab.");
            if(_workspace.Documents.Any(owner=>_documents.TryGetValue(owner.Id,out var state)&&
                (new[] { state.ImportedContainerPath,state.Media?.VideoSourcePath,state.Media?.AudioSourcePath,state.TimecodePath,state.KeyframePath }.Any(media=>media is not null&&SameMediaPath(full,media))||
                 ProjectAssetReferences(state.Editor.Document,owner.Path).Any(media=>(owner.Path is null||!SameMediaPath(media,owner.Path))&&SameMediaPath(full,media)&&File.Exists(media)))))
                throw new InvalidOperationException("Choose an ASS destination other than an opened media file, subtitle container or linked project asset.");
            var references = RebaseLocalAutomationReferences(session.Id, full);
            using (var transaction = ActiveEditor.Undo.BeginTransaction("Update project references for Save As"))
            {
                if (references != LocalAutomationReferences(ActiveEditor.Document))
                    ActiveEditor.SetProjectProperties(new Dictionary<string, string> { ["Automation Scripts"] = references });
                var mediaState = _documents[session.Id];
                var mediaProperties = new Dictionary<string,string>();
                if (mediaState.MediaLinksChanged || mediaState.Media is not null)
                    foreach (var pair in SubtitleMediaLinks.Capture(mediaState.Media?.VideoSourcePath,
                        mediaState.Media?.AudioSourcePath,mediaState.Media?.AudioProvider?.AudioTrackIndex)) mediaProperties[pair.Key] = pair.Value;
                if (mediaState.TimecodeLinkChanged || mediaState.TimecodePath is not null) mediaProperties["Timecodes File"] = mediaState.TimecodePath ?? "";
                if (mediaState.KeyframeLinkChanged || mediaState.KeyframePath is not null) mediaProperties["Keyframes File"] = mediaState.KeyframePath ?? "";
                var row=Math.Max(0,Events.ToList().IndexOf(SelectedEvent!));
                var scroll=Dialogs?.GetSubtitleGridScrollRow()??mediaState.GridScrollRow;
                var hasVideo=mediaState.Media?.HasVideo==true;
                var view=SubtitleProjectView.Read(ActiveEditor.Document);
                if(UserPreferences.SaveProjectView && (hasVideo||row!=0||scroll!=0||view.ActiveLine is not null||view.ScrollPosition is not null))
                    foreach(var pair in SubtitleProjectView.Capture(row,scroll,hasVideo?CurrentFrame:null,
                        hasVideo?VideoWindowZoom:null,hasVideo?VideoAspect:null,VideoAspectRatio))mediaProperties[pair.Key]=pair.Value;
                ActiveEditor.SetProjectProperties(mediaProperties);
                BackupBeforeSave(full);
                if(utf8)ActiveEditor.Document.SaveUtf8(full);else ActiveEditor.Document.Save(full);
                session.Path = full; session.Title = Path.GetFileName(full);
                transaction.Commit();
            }
            InvalidateRecovery(session.Id);_documents[session.Id].UnsavedSource=false;_documents[session.Id].MediaLinksChanged=false;_documents[session.Id].TimecodeLinkChanged=false;_documents[session.Id].KeyframeLinkChanged=false;
            ActiveEditor.MarkSaved(); Remember(full); CaptureActiveDocumentView(); SaveWorkspacePersistence();
            session.IsDirty=ActiveEditor.IsDirty||Draft?.IsChanged==true||_documents[session.Id].Karaoke.Values.Any(e=>e.Plan.Changed)||_documents[session.Id].UnsavedSource;
            SubtitleStatus = $"Saved {session.Title}";
            OnPropertyChanged(nameof(ActiveSubtitlePath)); return true;
        }
        catch(Exception e) { SubtitleStatus=$"Save failed: {e.Message}"; return false; }
        finally { _automationReferenceSaves.Remove(session.Id); ScheduleDocumentAutomationSync(session.Id); }
    }
    private async Task<bool> SaveAsync(bool saveAs=false)
    {
        var path=saveAs ? null : ActiveSubtitlePath;
        path ??= Dialogs is null ? null : await Dialogs.SaveSubtitleAsync(SuggestedSubtitleFileName);
        return path is not null && SaveActiveSubtitle(path);
    }
    public async Task<bool> CloseDocumentAsync(Guid id)
    {
        if (!_documents.TryGetValue(id,out var state)) return true;
        var previous=_workspace.ActiveDocumentId;
        var closingActive=previous==id;
        if(closingActive){CancelGesture();if(!CommitDraft())return false;}
        try
        {
            if(state.Editor.IsDirty||state.UnsavedSource||(!closingActive&&state.RetainedDraft?.IsChanged==true)||state.Karaoke.Values.Any(e=>e.Plan.Changed)||HasDrawingDraft?.Invoke(id)==true)
            {
                var title=_workspace.Documents.First(s=>s.Id==id).Title;
                var choice=Dialogs is null ? UnsavedChoice.Cancel : await Dialogs.ConfirmUnsavedAsync(title);
                if(choice==UnsavedChoice.Cancel)return false;
                if(choice==UnsavedChoice.Save)
                {
                    if(HasDrawingDraft?.Invoke(id)==true){SubtitleStatus="Apply or revert the drawing workspace drafts before saving and closing this document.";return false;}
                    if(state.Karaoke.Values.Any(e=>e.Plan.Changed)){SubtitleStatus="Commit or cancel pending karaoke slots before saving and closing this document.";return false;}
                    if(!closingActive){CancelGesture();if(!CommitDraft()||!_workspace.Activate(id))return false;}
                    if(!await SaveAsync())return false;
                }
            }
            if (_activeId == id) CaptureActiveDocumentView();
            SaveWorkspacePersistence();
            InvalidateRecovery(id);
            CancelAttachmentWork(id);
            if(_workspace.ActiveDocumentId==id){CancelGesture();StopPlayback();}
            CancelFontWork(id);state.FrameExtraction?.Cancel(); ResetAudioAnalysis(state); state.AudioExport?.Cancel();state.Editing?.Cancel();state.TimecodeLoading?.Cancel();state.KeyframeLoading?.Cancel();state.VideoLoading?.Cancel();state.AudioLoading?.Cancel();state.Loading?.Cancel(); state.Loading?.Dispose();
            var media=state.Media; state.Media=null; if (media is not null) _=Task.Run(media.Dispose);
            SearchWindowCloseRequested?.Invoke(this,new(id));
            DrawingDocumentClosed?.Invoke(id);
            CloseAutomationDocument(id); _documents.Remove(id); _workspace.Close(id);
            if(_workspace.Documents.Count==0)CreateNewDocument();
            return true;
        }
        finally
        {
            // Saving a background tab may temporarily activate that document.
            if(!closingActive&&previous is {} owner&&_workspace.ActiveDocumentId!=owner)_workspace.Activate(owner);
        }
    }
    public async Task<bool> CloseWindowAsync()
    {
        var sessions = _workspace.Documents.ToArray();
        var active = _workspace.ActiveDocument;
        CaptureActiveDocumentView();
        foreach (var session in sessions) if (!await CloseDocumentAsync(session.Id)) return false;
        RememberClosedWorkspace(sessions, active);
        return true;
    }
    private void OnWorkspaceChanged(object? sender,EventArgs e) { SynchronizeTabs(); SynchronizeActiveDocument(); ScheduleAutomationValidation(); OnPropertyChanged(nameof(AutomationScripts)); OnPropertyChanged(nameof(AutomationMacros)); }
    private void SynchronizeActiveDocument()
    {
        var id=_workspace.ActiveDocumentId;
        if (id==_activeId && ActiveEditor is not null && ReferenceEquals(_activeSubtitleDocument,ActiveEditor.Document)) return;
        IsSynchronizingSelection=true;
        try
        {
            CaptureActiveDocumentView();
            CancelGesture(); CancelVisualBounds(); StopPlayback(); Interlocked.Increment(ref _seekGeneration);
            if (_activeId is { } old && _documents.TryGetValue(old,out var previous)&&ReferenceEquals(previous.Editor.Document,_activeSubtitleDocument)) { CancelAttachmentWork(old);CancelFontWork(old);previous.RetainedDraft=Draft?.IsChanged==true?Draft:null;previous.Search.Cancellation?.Cancel();previous.Time=CurrentTimeSeconds; previous.Selected=SelectedEvent; }
            _activeId=id;
            RefreshMediaLoadingProgress();
            var state=id is { } key && _documents.TryGetValue(key,out var found) ? found : null;
            _activeSubtitleDocument=state?.Editor.Document; _media=state?.Media;
            RefreshMetadataVisibility(orderChanged: true, notify: false);
            OnPropertyChanged(nameof(GridEvents));
            ReconcileWorkspaceView();
            NotifyVisualToolState(); NotifyVideoPresentation(); OnPropertyChanged(nameof(VideoAspectRatio)); OnPropertyChanged(nameof(ShowVideoOverscan)); _videoPointer=null;
            _selectedEvent=state?.Selected is { } restored && (!_hiddenStyleEvents.Contains(restored) || state.RetainedDraft?.IsChanged == true)
                ? (FoldHeaderFor(restored) ?? restored) : GridEvents.FirstOrDefault(); SetSelectedEvents(_selectedEvent is null?Array.Empty<AssEvent>():new[]{_selectedEvent});
            NotifyFastActor();
            OnPropertyChanged(nameof(ShowMotionData));
            OnPropertyChanged(nameof(GridCompactMotion));
            OnPropertyChanged(nameof(ExpandMotionData));
            _activeSubtitleDocument?.UpdateCurrentEvent(_selectedEvent); ReloadDraft();
            if(state?.RetainedDraft is {} retained&&ReferenceEquals(retained.Line,_selectedEvent)){Draft=retained;PresentRecoveredDraft();}
            EnsureKaraokeSafe();NotifyKaraoke();
            VideoFrame=null; WaveformSamples=state?.Waveform; MediaDurationSeconds=_media?.Info.DurationSeconds ?? 0;
            _currentTimeSeconds=state?.Time ?? 0;
            foreach(var name in new[]{nameof(VideoSourcePath),nameof(AudioSourcePath),nameof(AudioTracks),nameof(AudioTrackIndex),nameof(HasEditOperation),nameof(SelectionStatus),nameof(HasAudioExportOperation),nameof(Events),nameof(SelectedEvent),nameof(HasSelectedEvent),nameof(StyleNames),nameof(ActorNames),nameof(EffectNames),nameof(ActiveSubtitlePath),nameof(SuggestedSubtitleFileName),nameof(CurrentTimeSeconds),nameof(TimeDisplay),nameof(CanPlayMedia),nameof(FramePositionDisplay),nameof(RelativeTimingDisplay),nameof(FrameTimes),nameof(Keyframes),nameof(ExternalKeyframePath),nameof(HasKeyframeOperation),nameof(ExternalTimecodePath),nameof(HasTimecodeOperation),nameof(CanShiftByFrames),nameof(AudioHorizontalZoom),nameof(AudioWindowSeconds),nameof(IsKaraokeMode),nameof(ShowKaraoke),nameof(KaraokeSlots),nameof(KaraokeStatus),nameof(KaraokeTag)}) OnPropertyChanged(name);
            MediaStatus=_media?.SourcePath ?? "Open video/audio"; InvalidateSubtitlePreview(true); _registry.NotifyStateChanged();
            OnPropertyChanged(nameof(ProjectScrollRow));
        }
        finally{IsSynchronizingSelection=false;}
    }
    public async Task<bool> OpenMediaAsync(string path,int? audioTrackIndex=null,CancellationToken parent=default)
    {
        if (_activeId is not { } id || !_documents.TryGetValue(id,out var state)) return false;
        CancelGesture(); StopPlayback(); state.FrameExtraction?.Cancel(); ResetAudioAnalysis(state); state.AudioExport?.Cancel();state.Editing?.Cancel();state.TimecodeLoading?.Cancel();state.KeyframeLoading?.Cancel();state.VideoLoading?.Cancel();state.AudioLoading?.Cancel();state.Loading?.Cancel(); state.Loading?.Dispose(); var cts=CancellationTokenSource.CreateLinkedTokenSource(parent); state.Loading=cts; var token=cts.Token;
        MediaStatus=$"FFMS2 indexing {Path.GetFileName(path)}窶ｦ";
        DocumentMedia? opened=null;FrameTiming? frameTiming=null;Exception? boundaryError=null;
        var loading=BeginMediaLoading(id,cts,Path.GetFileName(path));
        try
        {
            var external=state.ExternalTimecodes;
            var job=_jobs.Run("Open media",async ct=> { opened=await Task.Run(()=>DocumentMedia.Open(path,ct,audioTrackIndex:audioTrackIndex,progress:loading.Report),ct);loading.Report("Preparing media timing",null);if(opened.HasVideo){try{frameTiming=new(opened.FrameTimes,opened.Info.FramesPerSecond,ct);}catch(Exception exception)when(exception is ArgumentException or OverflowException){boundaryError=exception;}if(external is not null)opened.SetExternalTimecodes(external.ForVideoMap(opened.Info.FrameCount,ct));} },token); await job.Completion;
            token.ThrowIfCancellationRequested();
            if(boundaryError is not null)_registry.ReportFailure("media/frame-boundaries",boundaryError);
            if (_disposed || !_documents.TryGetValue(id,out var owner) || !ReferenceEquals(owner,state)) { opened?.Dispose(); return false; }
            if(_activeId==id){CancelGesture();CancelVisualBounds();}
            opened!.SetExternalKeyframes(state.ExternalKeyframes);
            var old=state.Media; state.Media=opened;state.MediaLinksChanged=true;state.ProviderFrameTiming=frameTiming;state.FrameTiming=state.ExternalTimecodes?.Timing??frameTiming; opened=null; state.Time=0; state.Waveform=null; if (old is not null) _=Task.Run(old.Dispose);
            state.VideoProviderRevision++;state.VideoView.ResetContent();state.VideoAspect=InitialVideoAspect(state.Media.VideoProvider); _videoPointer=null;
            var media=state.Media.AudioProvider;
            // Native indexing is complete. Audio analysis now belongs to the
            // published audio resource, not to future video replacements.
            state.Loading=null;if(media is not null)state.AudioLoading=cts;
            if(state.Media.HasVideo)RememberMedia(path,true);if(media is not null)RememberMedia(path,false);
            if (_activeId==id) { _media=state.Media;NotifyVideoPresentation();OnPropertyChanged(nameof(VideoAspectRatio));if(!_media!.HasVideo)VideoFrame=null; ReconcileWorkspaceView(); OnPropertyChanged(nameof(HasAudio)); MediaDurationSeconds=_media.Info.DurationSeconds; CurrentTimeSeconds=0; WaveformSamples=state.Waveform; OnPropertyChanged(nameof(VideoSourcePath));OnPropertyChanged(nameof(AudioSourcePath));OnPropertyChanged(nameof(AudioTracks));OnPropertyChanged(nameof(AudioTrackIndex));OnPropertyChanged(nameof(CanPlayMedia));OnPropertyChanged(nameof(FrameTimes));OnPropertyChanged(nameof(Keyframes));OnPropertyChanged(nameof(FramePositionDisplay)); MediaStatus=Path.GetFileName(path); await RefreshVideoFrameAsync(0); }
            _registry.NotifyStateChanged();
            if (_activeId == id && state.Media.HasVideo)
                await ReconcileVideoResolutionAsync(id, state, token);
            if(media is null)return true;
            loading.Report("Building audio waveform",null);
            WaveformData? peaks=null;
            var analysis=_jobs.Run("Audio peaks",ct=> { peaks=media.BuildWaveform(cancellationToken:ct); return Task.CompletedTask; },token); await analysis.Completion;
            token.ThrowIfCancellationRequested(); if(!ReferenceEquals(state.Media?.AudioProvider,media))return false;state.Waveform=peaks;
            if (_activeId==id && ReferenceEquals(_media?.AudioProvider,media)) WaveformSamples=peaks;
            return true;
        }
        catch(OperationCanceledException) { opened?.Dispose(); return false; }
        catch(Exception e) { opened?.Dispose(); if (_activeId==id) MediaStatus=e.Message; return false; }
        finally {EndMediaLoading(cts);if(ReferenceEquals(state.Loading,cts))state.Loading=null;if(ReferenceEquals(state.AudioLoading,cts))state.AudioLoading=null;cts.Dispose();OnPropertyChanged(nameof(CanShiftByFrames));_registry.NotifyStateChanged();}
    }
    private async Task RefreshVideoFrameAsync(double seconds,CancellationToken cancellationToken=default,bool allowGestureProgress=false)
    {
        var session=_media; if (session?.HasVideo!=true || _disposed || cancellationToken.IsCancellationRequested) return;
        var owner=_activeId;var provider=session.VideoProvider!;
        var generation=Interlocked.Increment(ref _seekGeneration);
        var revision=Volatile.Read(ref _subtitleRevision);
        var progressiveGesture=allowGestureProgress?_gesture:null;
        var editingLine=SelectedEvent;var frameLocal=allowGestureProgress&&!IsVideoPlaying;
        var cacheBudget=(long)UserPreferences.VideoFrameCacheMiB*1024*1024;
        // Sequential playback misses decode directly into the reusable working
        // buffer. Keep paused/seek cache entries and use existing hits.
        var retainCacheMiss=!IsVideoPlaying;
        // One running render, at most one waiting request. Do not cancel the
        // native decoder mid-call; cancel only obsolete waiters, then fence
        // their completed results with the existing generation checks.
        using var queued=CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var previous=_queuedVideoRequest;
        _queuedVideoRequest=queued;
        previous?.Cancel();
        var waitToken=queued.Token;
        try
        {
            await _videoRequestGate.WaitAsync(waitToken);
            if(ReferenceEquals(_queuedVideoRequest,queued))_queuedVideoRequest=null;
            try
            {
            if(waitToken.IsCancellationRequested || _disposed || generation!=Volatile.Read(ref _seekGeneration) ||
                revision!=Volatile.Read(ref _subtitleRevision) || !ReferenceEquals(session,_media))return;
            var times=session.FrameTimes;
            var index=FrameNavigation.AtTime(times,seconds);var frameTime=times[index];
            string? subtitleText;
            var marker = IsPerspectiveTool && !IsVideoPlaying && editingLine is { IsComment: false, IsVisualLocked: false } ? _perspectiveMarker : null;
            if((frameLocal || marker is not null)&&Draft?.BatchTargets?.Length is not >1)
            {
                try
                {
                    var draft = AudioPreviewValues();
                    if (marker is not null)
                    {
                        var measured = draft is null ? new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                            : new Dictionary<string, string>(draft, StringComparer.OrdinalIgnoreCase);
                        var text = measured.GetValueOrDefault("Text", editingLine!.Text);
                        measured["Text"] = text + marker;
                        draft = measured;
                    }
                    subtitleText = _activeSubtitleDocument?.SerializeFramePreview(editingLine, draft, (long)Math.Round(Math.Max(0,frameTime)*1000));
                }
                catch(ArgumentException){subtitleText=PreviewSource();marker=null;}
            }
            else subtitleText=PreviewSource();
                var result=await Task.Run(()=>
                {
                    var frame=_rawVideoCache.GetFrame(provider,index,cacheBudget,_decodedPixels,out var hit,retainCacheMiss);
                    _decodedPixels=frame.Pixels;
                    if(hit)Interlocked.Increment(ref _previewCacheHitCount);
                    else Interlocked.Increment(ref _previewDecodeCount);
                    // A newer seek during a slow decode need not composite
                    // obsolete pixels. Raw pixels remain useful in the cache.
                    if(cancellationToken.IsCancellationRequested || generation!=Volatile.Read(ref _seekGeneration))
                        return (Frame:frame,Error:(string?)null,Perspective:(AssPerspectiveLayout?)null);
                    var error = CompositeSubtitles(frame, frameTime, subtitleText, revision, marker, out var perspective);
                    return (Frame: frame, Error: error, Perspective: perspective);
                });
                // During one ongoing gesture, display completed frames even if a
                // newer pointer sample arrived while rendering. The serial pump
                // follows with the latest state. Seeks, document/media changes,
                // cancellation and a different/finished gesture remain fenced.
                if (cancellationToken.IsCancellationRequested || _disposed || generation!=Volatile.Read(ref _seekGeneration) ||
                    !ReferenceEquals(session,_media) || revision!=Volatile.Read(ref _subtitleRevision)&&
                    !(progressiveGesture is not null&&ReferenceEquals(progressiveGesture,_gesture)&&
                        ReferenceEquals(editingLine,SelectedEvent)&&index==FrameNavigation.AtTime(session.FrameTimes,CurrentTimeSeconds))) return;
                if(result.Error is not null)
                {
                    MediaStatus="Subtitle preview failed: "+result.Error;
                    // An unsuccessful composite is not a new subtitle frame.
                    // During an edit at the same timestamp keep the last good
                    // pixels rather than flashing the whole subtitle layer off.
                    // Never retain a frame from another video, tab or timestamp.
                    if(VideoFrame is not null&&_successfulPreviewFrame is {} good&&
                        good.Document==owner&&ReferenceEquals(good.Provider,provider)&&good.Index==index&&good.Seconds==frameTime)return;
                }
                var frame=result.Frame;
                if(VideoFrame is not {} bitmap||bitmap.PixelSize.Width!=frame.Width||bitmap.PixelSize.Height!=frame.Height)VideoFrame=CreateBitmap(frame,opaque:true);
                else CopyFrameToBitmap(frame,bitmap);
                if(result.Error is null)
                {
                    _successfulPreviewFrame=(owner,provider,index,frameTime);
                    if(MediaStatus.StartsWith("Subtitle preview failed:",StringComparison.Ordinal))MediaStatus=VideoSourcePath??"Ready";
                }
                else _successfulPreviewFrame=null;
                DisplayedPreviewRevision=result.Error is null?revision:-1;
                if (marker is not null && IsPerspectiveTool && ReferenceEquals(editingLine, SelectedEvent))
                    PublishPerspectiveLayout(editingLine!, index, revision, frame.Width, frame.Height, result.Perspective);
                RefreshGridFrameHighlight();
                OnPropertyChanged(nameof(DisplayedPreviewRevision));FrameReady?.Invoke(this,EventArgs.Empty);
            }
            finally { _videoRequestGate.Release(); }
        }
        catch(OperationCanceledException)when(waitToken.IsCancellationRequested){}
        catch(Exception e) { if (!_disposed && generation==Volatile.Read(ref _seekGeneration)) MediaStatus=e.Message; }
        finally { if(ReferenceEquals(_queuedVideoRequest,queued))_queuedVideoRequest=null; }
    }
    internal static WriteableBitmap CreateBitmap(DecodedVideoFrame frame,bool opaque=false)
    {
        var bitmap=new WriteableBitmap(new PixelSize(frame.Width,frame.Height),new Vector(96,96),PixelFormat.Bgra8888,opaque?AlphaFormat.Opaque:AlphaFormat.Unpremul);
        CopyFrameToBitmap(frame,bitmap);return bitmap;
    }
    private static void CopyFrameToBitmap(DecodedVideoFrame frame,WriteableBitmap bitmap)
    {
        using var buffer=bitmap.Lock();
        var rowBytes=checked(frame.Width*4);
        if(frame.Stride==rowBytes&&buffer.RowBytes==rowBytes)
            Marshal.Copy(frame.Pixels,0,buffer.Address,checked(rowBytes*frame.Height));
        else for(var y=0;y<frame.Height;y++)
            Marshal.Copy(frame.Pixels,y*frame.Stride,buffer.Address+y*buffer.RowBytes,rowBytes);
    }
    private CommandContext CurrentContext()=>new(_activeId,"Default");
    private void SynchronizeTabs()
    {
        var sessions=_workspace.Documents; var ids=sessions.Select(s=>s.Id).ToHashSet();
        for(var i=Tabs.Count-1;i>=0;i--) if (!ids.Contains(Tabs[i].Id)) { Tabs[i].Dispose(); Tabs.RemoveAt(i); }
        for(var i=0;i<sessions.Count;i++) if (!Tabs.Any(t=>t.Id==sessions[i].Id)) { var session=sessions[i]; Tabs.Insert(i,new DocumentTabViewModel(session,false,new RegistryCommand(_registry,CommandIds.WorkspaceActivateTab,CurrentContext,session.Id),new RegistryCommand(_registry,CommandIds.SubtitleClose,CurrentContext,session.Id))); }
        foreach(var tab in Tabs) tab.SetActive(tab.Id==_workspace.ActiveDocumentId);
    }
    public void Dispose()
    {
        MotionTracking?.Stop();
        _recoveryTimer.Stop();foreach(var id in _documents.Keys){CancelAttachmentWork(id);InvalidateRecovery(id);}
        if (!_disposed) DisposeAutomation();
        if (_disposed) return; CancelSubtitleOpen(); CancelVisualBounds();_boundsCancellation?.Dispose();_=Task.Run(_geometryProvider.Dispose); _editBurstDelay?.Cancel();_editBurstDelay?.Dispose();CancelGesture(); _previewDelay?.Cancel();_previewDelay?.Dispose();_previewDelay=null;_spectrumCache.Clear(); _disposed=true; StopPlayback(); foreach(var state in _documents.Values){state.AudioExport?.Cancel();state.TimecodeLoading?.Cancel();state.KeyframeLoading?.Cancel();} _jobs.CancelAll(); Interlocked.Increment(ref _seekGeneration); _workspace.Changed-=OnWorkspaceChanged;
        foreach(var state in _documents.Values) { state.FontLease.Invalidate();state.FontWork?.Cancel();state.FrameExtraction?.Cancel(); state.AudioAnalysis.Cancel();state.AudioAnalysis.Dispose(); state.Editing?.Cancel();state.VideoLoading?.Cancel();state.AudioLoading?.Cancel();state.Loading?.Cancel(); state.Loading?.Dispose(); if (state.Media is {} media) _=Task.Run(media.Dispose); }
        foreach(var tab in Tabs) tab.Dispose(); Tabs.Clear(); DisposeSubtitleRenderer(); VideoFrame=null;
    }
    private void SetField<T>(ref T field,T value,[CallerMemberName]string? name=null) { if(EqualityComparer<T>.Default.Equals(field,value))return; field=value; OnPropertyChanged(name); }
    private void RefreshGridFrameHighlight()
    {
        if(_activeSubtitleDocument is not {} document)return;
        var selected=SelectedEvent;
        var effective=selected is null?null:PrimaryAudioRange;
        var preview=effective is not null?selected:null;
        var start=effective?.StartMilliseconds;var end=effective?.EndMilliseconds;
        if(_media?.HasVideo==true)
        {
            // Do not jump the highlight ahead of the decoded and composited image.
            if(PresentedVideoFrameIndex is not {} frame)return;
            if(CanShiftByFrames){document.UpdateActiveFrame(frame,ActiveFrameTiming(),preview,start,end);return;}
            if(frame>=0&&frame<FrameTimes.Count)
                document.UpdateActiveTime((long)Math.Round(Math.Max(0,FrameTimes[frame])*1000),preview,start,end);
            return;
        }
        document.UpdateActiveTime((long)Math.Round(Math.Max(0,CurrentTimeSeconds)*1000),preview,start,end);
    }
    private void OnPropertyChanged([CallerMemberName]string? name=null)
    {
        PropertyChanged?.Invoke(this,new PropertyChangedEventArgs(name));
        if(name is nameof(FramePositionDisplay) or nameof(Keyframes))PropertyChanged?.Invoke(this,new(nameof(IsCurrentVideoKeyframe)));
        if(name is nameof(RelativeTimingDisplay) or nameof(FramePositionDisplay) or nameof(SelectedEvent) or nameof(Draft))
        {
            PropertyChanged?.Invoke(this,new(nameof(VideoStartOffsetDisplay)));
            PropertyChanged?.Invoke(this,new(nameof(VideoEndOffsetDisplay)));
        }
        if(name is nameof(CanShiftByFrames) or nameof(FrameTimes)){ConfigureTimingDraft();PropertyChanged?.Invoke(this,new(nameof(TimingByFrames)));RefreshGridFrameHighlight();}
    }
    public event PropertyChangedEventHandler? PropertyChanged;
}
